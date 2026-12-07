"""Manual positions closed while their FlowRSI bot was down (spec 2026-12-07).

The bot learns about closes through cTrader's Positions.Closed event. If the position closes
while the bot is stopped, that event never fires and no close report reaches the server; the
dashboard kept showing the row in Active Positions indefinitely. FlowRSI telemetry carries a
complete account-wide manual snapshot, so a tracked row absent from it is reconciled against
the broker's own deal history.
"""

import asyncio

import pytest
from fastapi.testclient import TestClient

import app.server as server
import scripts.sync_manual_trades as sync_script
from app import server as _server_module  # noqa: F401  (import side effects)
from app.portfolio import get_portfolio_manager
from app.server import app

client = TestClient(app)
ACCOUNT = "live-777123"
ACCOUNT_NUMBER = "777123"


@pytest.fixture(autouse=True)
def reset_reconcile_state(monkeypatch):
    monkeypatch.setattr(server, "_manual_reconcile_inflight", False)
    monkeypatch.setattr(server, "_manual_reconcile_last_attempt", 0.0)
    monkeypatch.setattr(server, "_manual_reconcile_tasks", set())
    yield


@pytest.fixture
def cleanup_positions():
    yield
    conn = get_portfolio_manager()._get_conn()
    try:
        conn.execute("DELETE FROM positions WHERE account_id = ?", (ACCOUNT,))
        conn.commit()
    finally:
        conn.close()


def _open_manual(ctrader_id):
    pm = get_portfolio_manager()
    assert pm.register_position(
        bot_id="manual", symbol="BTCUSD", side="Buy", volume=0.01,
        entry_price=43645.78, sl_pips=None, tp_pips=None,
        account_id=ACCOUNT, ctrader_id=ctrader_id,
    )


def _tick(bot_id, positions, **extra):
    payload = {
        "bot_id": bot_id,
        "account_number": ACCOUNT_NUMBER,
        "account_type": "live",
        "symbol": "XAUUSD",
        "bid": 4000.0,
        "ask": 4000.3,
        "positions": positions,
    }
    payload.update(extra)
    return client.post("/api/tick", json=payload)


# --- portfolio query ---------------------------------------------------------------------------

def test_open_manual_ids_skip_closed_and_unlinked_rows(cleanup_positions):
    _open_manual(443099150)
    _open_manual(443099151)
    _open_manual(443099152)
    pm = get_portfolio_manager()
    conn = pm._get_conn()
    try:
        conn.execute("UPDATE positions SET status = 'closed' WHERE account_id = ? AND ctrader_id = ?",
                     (ACCOUNT, 443099151))
        conn.execute("UPDATE positions SET ctrader_id = NULL WHERE account_id = ? AND ctrader_id = ?",
                     (ACCOUNT, 443099152))
        conn.commit()
    finally:
        conn.close()

    assert pm.get_open_manual_ctrader_ids(ACCOUNT) == {443099150}


# --- telemetry wiring --------------------------------------------------------------------------

class _FakeTask:
    def add_done_callback(self, callback):
        pass


def _schedule(monkeypatch, positions):
    """Run the missing-row check, capturing (and closing) any reconciliation coroutine."""
    scheduled = []
    monkeypatch.setattr(
        server.asyncio, "create_task",
        lambda coro: scheduled.append(coro) or _FakeTask(),
    )
    missing = server._reconcile_missing_manual_positions(ACCOUNT, positions)
    for coro in scheduled:
        coro.close()
    return missing, scheduled


def test_flowrsi_tick_requests_reconciliation(monkeypatch, cleanup_positions):
    _open_manual(443099150)
    calls = []
    monkeypatch.setattr(
        server, "_reconcile_missing_manual_positions",
        lambda account_id, positions: calls.append((account_id, positions)),
    )

    assert _tick("FlowRSI-XAUUSD-H1", []).status_code == 200

    assert calls == [(ACCOUNT, [])]


def test_reconciliation_is_scheduled_when_a_tracked_row_is_missing(monkeypatch, cleanup_positions):
    _open_manual(443099150)

    missing, scheduled = _schedule(monkeypatch, [])

    assert missing == {443099150}
    assert len(scheduled) == 1


def test_reconciliation_is_not_scheduled_when_the_row_is_reported(monkeypatch, cleanup_positions):
    _open_manual(443099150)

    missing, scheduled = _schedule(monkeypatch, [{"bot_id": "manual", "id": 443099150}])

    assert missing == set()
    assert scheduled == []


def test_partial_bot_snapshot_is_not_treated_as_an_account_manual_snapshot(monkeypatch, cleanup_positions):
    _open_manual(443099150)
    calls = []
    monkeypatch.setattr(
        server, "_reconcile_missing_manual_positions",
        lambda account_id, positions: calls.append((account_id, positions)),
    )

    assert _tick("cbot-us30-orb-re2", []).status_code == 200

    assert calls == []


def test_explicit_complete_flag_marks_any_bot_as_authoritative(monkeypatch, cleanup_positions):
    _open_manual(443099150)
    calls = []
    monkeypatch.setattr(
        server, "_reconcile_missing_manual_positions",
        lambda account_id, positions: calls.append((account_id, positions)),
    )

    assert _tick("cbot-live-hub", [], manual_positions_complete=True).status_code == 200

    assert calls == [(ACCOUNT, [])]


def test_reconciliation_sends_only_the_missing_positions_carried_by_history(monkeypatch):
    sent = {}
    monkeypatch.setattr(
        sync_script, "run_probe_and_collect_trades",
        lambda: [
            {"pid": "443099150", "sym": "BTCUSD", "net": "33.81"},
            {"pid": "443099151", "sym": "XAUUSD", "net": "1.00"},
        ],
    )

    def fake_sync(trades):
        sent["trades"] = trades
        return len(trades), []

    monkeypatch.setattr(sync_script, "sync_trades_to_db", fake_sync)

    async def fake_broadcast(account_id=None):
        sent["broadcast_account"] = account_id

    monkeypatch.setattr(server, "broadcast_update", fake_broadcast)

    asyncio.run(server._run_manual_position_reconciliation(ACCOUNT, {443099150}))

    assert [t["pid"] for t in sent["trades"]] == ["443099150"]
    assert sent["broadcast_account"] == ACCOUNT
    assert server._manual_reconcile_inflight is False
