#!/usr/bin/env python3
"""
Sync manual trades from cTrader into AgentFxTrading database.
Queries cTrader history via probe algo, filters manual trades (label is empty),
and inserts any missing trades into positions table with bot_id = 'manual'.
"""
import os
import re
import sys
import json
import logging
import subprocess
from datetime import datetime
from pathlib import Path

# Add project root to path
PROJECT_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(PROJECT_ROOT))

from app.accounts import parse_dashboard_accounts_env
from app.db import get_db_connection
from dotenv import load_dotenv

load_dotenv(PROJECT_ROOT / ".env", override=False)

logging.basicConfig(level=logging.INFO, format="%(asctime)s [%(levelname)s] %(message)s")
logger = logging.getLogger("SyncManualTrades")

PROBE_ALGO_PATH = Path("/root/cAlgo/Sources/Robots/probe.algo")
CTID_PWD_PATH = Path("/root/ctrader_data/ctid_pwd")
CTID_EMAIL = "senior1206@gmail.com"


def _live_account() -> tuple[str, str]:
    """(account_number, account_id) of the configured live account, from DASHBOARD_ACCOUNTS."""
    for acc in parse_dashboard_accounts_env():
        if acc["account_type"] == "live":
            return acc["account_number"], acc["account_id"]
    raise RuntimeError("No live account configured in DASHBOARD_ACCOUNTS")


def ensure_probe_algo():
    if PROBE_ALGO_PATH.exists():
        return True
    logger.info("Probe algo not found, attempting to build...")
    csproj = Path("/root/orb_bt/probe/Probe/Probe.csproj")
    if not csproj.exists():
        logger.error(f"Probe csproj not found at {csproj}")
        return False
    res = subprocess.run([
        "docker", "run", "--rm",
        "-v", f"{PROJECT_ROOT}:/workspace",
        "-v", "/root:/root",
        "ghcr.io/spotware/ctrader-console:latest",
        "build", str(csproj)
    ], capture_output=True, text=True)
    return PROBE_ALGO_PATH.exists()


def run_probe_and_collect_trades():
    if not ensure_probe_algo():
        raise RuntimeError("probe.algo could not be found or built")

    account_number, _ = _live_account()
    cmd = [
        "docker", "run", "--rm",
        "-v", f"{PROJECT_ROOT}:/workspace",
        "-v", "/root:/root",
        "ghcr.io/spotware/ctrader-console:latest",
        "run", str(PROBE_ALGO_PATH),
        f"--ctid={CTID_EMAIL}",
        f"--pwd-file={CTID_PWD_PATH}",
        f"--account={account_number}",
        "--symbol=USDJPY",
        "--period=m15",
        "--full-access",
        "--exit-on-stop"
    ]
    logger.info("Running cTrader probe to extract history...")
    res = subprocess.run(cmd, capture_output=True, text=True, timeout=120)
    output = res.stdout + res.stderr

    trades = []
    for line in output.splitlines():
        if "MANUAL_TRADE|" in line or "EXACT_TRADE|" in line:
            parts_str = line.split("|", 1)[1] if line.startswith("Info |") or line.startswith("0") else line
            idx = parts_str.find("pid=")
            if idx == -1:
                continue
            raw_kv = parts_str[idx:].split("|")
            trade_data = {}
            for kv in raw_kv:
                if "=" in kv:
                    k, v = kv.split("=", 1)
                    trade_data[k.strip()] = v.strip()
            if trade_data.get("pid"):
                trades.append(trade_data)
    logger.info(f"Collected {len(trades)} trades from cTrader History")
    return trades


def sync_trades_to_db(trades):
    if not trades:
        return 0, []

    _, account_id = _live_account()
    conn = get_db_connection()
    try:
        pids = [int(t["pid"]) for t in trades if t.get("pid")]
        cur = conn.execute("SELECT ctrader_id, status, id FROM positions WHERE ctrader_id = ANY(%s)", (pids,))
        existing_rows = {r[0]: {"status": r[1], "id": r[2]} for r in cur.fetchall()}

        inserted_trades = []
        updated_trades = []
        for t in trades:
            pid = int(t["pid"])
            # Case A: Position already in DB
            if pid in existing_rows:
                row_info = existing_rows[pid]
                if row_info["status"] == "open":
                    exit_price = float(t.get("closePrice", 0))
                    exit_time = t.get("closeTime") + "+00"
                    pnl = float(t.get("net", 0))
                    conn.execute("""
                        UPDATE positions
                        SET status = 'closed',
                            exit_price = ?,
                            exit_time = ?,
                            pnl = ?,
                            close_reason = ?
                        WHERE id = ?
                    """, (exit_price, exit_time, pnl, "Manual close on cTrader", row_info["id"]))
                    updated_trades.append({"id": row_info["id"], "pid": pid, "pnl": pnl})
                    logger.info(f"Reconciled open position #{row_info['id']} | PID {pid} -> CLOSED | PnL: ${pnl}")
                continue

            label = t.get("label", "")
            is_manual = not label

            vol_lots = float(t.get("vol", 1)) / 100.0 if float(t.get("vol", 1)) >= 100 else (float(t.get("vol", 1)) * 0.01 if float(t.get("vol", 1)) == 1 else float(t.get("vol", 0.01)))
            # Standard lot conversion: 1 unit Gold = 0.01 lots
            if t.get("sym") == "XAUUSD" and float(t.get("vol", 1)) == 1:
                vol_lots = 0.01
            elif t.get("sym") == "GBPJPY" and float(t.get("vol", 5000)) == 5000:
                vol_lots = 0.05

            record = {
                "bot_id": "manual" if is_manual else label,
                "symbol": t.get("sym", "XAUUSD"),
                "side": t.get("type", "Buy"),
                "volume": vol_lots,
                "entry_price": float(t.get("entryPrice", 0)),
                "sl_pips": None,
                "tp_pips": None,
                "entry_time": t.get("entryTime") + "+00",
                "exit_time": t.get("closeTime") + "+00",
                "exit_price": float(t.get("closePrice", 0)),
                "pnl": float(t.get("net", 0)),
                "status": "closed",
                "account_id": account_id,
                "created_at": t.get("entryTime") + "+00",
                "ctrader_id": pid,
                "sl_price": None,
                "tp_price": None,
                "close_reason": "Manual close on cTrader" if is_manual else "Closed on cTrader (recovered)",
                "initial_volume": vol_lots,
            }

            cur = conn.execute("""
                INSERT INTO positions (
                    bot_id, symbol, side, volume, entry_price, sl_pips, tp_pips,
                    entry_time, exit_time, exit_price, pnl, status, account_id,
                    created_at, ctrader_id, sl_price, tp_price, close_reason, initial_volume
                ) VALUES (
                    ?, ?, ?, ?, ?, ?, ?,
                    ?, ?, ?, ?, ?, ?,
                    ?, ?, ?, ?, ?, ?
                ) RETURNING id
            """, (
                record["bot_id"], record["symbol"], record["side"], record["volume"], record["entry_price"],
                record["sl_pips"], record["tp_pips"], record["entry_time"], record["exit_time"],
                record["exit_price"], record["pnl"], record["status"], record["account_id"],
                record["created_at"], record["ctrader_id"], record["sl_price"], record["tp_price"],
                record["close_reason"], record["initial_volume"]
            ))
            row_id = cur.fetchone()[0]
            existing_rows[pid] = {"status": "closed", "id": row_id}
            inserted_trades.append({**record, "id": row_id})
            logger.info(f"Inserted manual trade row #{row_id} | PID {pid} | {record['symbol']} {record['side']} PnL: ${record['pnl']}")

        conn.commit()
        return len(inserted_trades) + len(updated_trades), inserted_trades + updated_trades
    finally:
        conn.close()


def main():
    logger.info("Starting manual trades synchronization...")
    trades = run_probe_and_collect_trades()
    count, inserted = sync_trades_to_db(trades)
    logger.info(f"Sync complete. New trades inserted: {count}")
    return count


if __name__ == "__main__":
    main()
