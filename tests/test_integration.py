import sys
from pathlib import Path
from unittest.mock import AsyncMock, patch
from fastapi.testclient import TestClient
import uuid

root = Path(__file__).resolve().parent.parent
if str(root) not in sys.path:
    sys.path.insert(0, str(root))

from app.server import app as fastapi_app
import app.server
from app.accounts import get_account_registry

client = TestClient(fastapi_app)

def test_judas_sweep_gated():
    payload = {
        "request_id": "test_req_001",
        "bot_id": "cbot-xauusd-judas",
        "symbol": "XAUUSD",
        "timeframe": "Minute15",
        "ask": 2900.50,
        "bid": 2900.20,
        "bars": [
            {"time": "2026-09-01T07:00:00Z", "open": 2895.0, "high": 2901.0, "low": 2894.0, "close": 2900.0, "volume": 150.0}
        ],
        "strategy": {
            "tema1": 2898.0,
            "tema2": 2895.0,
            "rsi": 55.0,
            "adx": 20.0,
            "atr": 15.0,
            "recent_high": 2910.0,
            "recent_low": 2880.0,
            "asian_high": 2905.0,
            "asian_low": 2885.0,
            "asian_range_pips": 200.0,
            "killzone_session": "London Open Killzone",
            "bias_direction": "NONE",
            "traditional_signal": "NONE",
            "signal_window_bars": 0
        },
        "account_number": "123456",
        "account_type": "demo",
        "account_label": "ICMarkets-Demo",
        "account_balance": 10000.0,
        "account_equity": 10000.0
    }
    res = client.post("/trade", json=payload)
    assert res.status_code == 200
    data = res.json()
    assert data["action"] == "HOLD"
    assert data["request_id"] == "test_req_001"
    assert data["bot_id"] == "cbot-xauusd-judas"
    assert data["symbol"] == "XAUUSD"

def test_telemetry_tick():
    payload = {
        "bot_id": "cbot-xauusd-judas",
        "account_number": "123456",
        "symbol": "XAUUSD",
        "bid": 2901.0,
        "ask": 2901.3,
        "equity": 10250.0,
        "balance": 10000.0
    }
    res = client.post("/api/tick", json=payload)
    assert res.status_code == 200
    assert res.json()["status"] == "ok"

    # Post with 0.0 balance (as from a disconnected cBot) - must not zero out account balance
    zero_payload = dict(payload, balance=0.0, equity=0.0)
    res_zero = client.post("/api/tick", json=zero_payload)
    assert res_zero.status_code == 200
    reg = get_account_registry()
    acc = next(a for a in reg.list_accounts(include_unconfigured=True) if a["account_number"] == "123456")
    assert acc["last_balance"] == 10000.0
    assert acc["last_equity"] == 10250.0

def test_telemetry_tick_broadcasts_equity(monkeypatch):
    """Equity/balance ride the telemetry tick so the KPI card moves without a trade event.

    A manual BTCUSD position on the weekend moves Account.Equity while no bot opens or closes
    anything; waiting for the next summary broadcast left the card frozen.
    """
    captured = {}

    async def fake_broadcast_tick(**kwargs):
        captured.update(kwargs)

    monkeypatch.setattr(app.server, "broadcast_tick", fake_broadcast_tick)

    reg = get_account_registry()
    reg.upsert_configured_account("live-555001", "555001", "live", "Test Live")

    res = client.post("/api/tick", json={
        "bot_id": "cbot-live-hub",
        "account_number": "555001",
        "account_type": "live",
        "symbol": "XAUUSD",
        "bid": 4000.0,
        "ask": 4000.3,
        "equity": 12345.67,
        "balance": 12000.0,
    })
    assert res.status_code == 200
    assert captured["equity"] == 12345.67
    assert captured["balance"] == 12000.0
    assert captured["account_type"] == "live"
    assert captured["scope_equity"]["live"] >= 12345.67
    assert captured["scope_equity"]["all"] >= 12345.67


def test_portfolio_reports():
    open_payload = {
        "bot_id": "cbot-xauusd-judas",
        "action": "open",
        "symbol": "XAUUSD",
        "side": "BUY",
        "volume": 0.05,
        "entry_price": 2900.5,
        "sl_pips": 200.0,
        "tp_pips": 400.0,
        "account_number": "123456",
        "account_balance": 10000.0,
        "account_equity": 10000.0
    }
    res_open = client.post("/portfolio/report", json=open_payload)
    assert res_open.status_code == 200
    assert res_open.json()["status"] == "success"

    close_payload = {
        "bot_id": "cbot-xauusd-judas",
        "action": "close",
        "symbol": "XAUUSD",
        "exit_price": 2904.5,
        "pnl": 200.0,
        "account_number": "123456",
        "account_balance": 10200.0,
        "account_equity": 10200.0
    }
    res_close = client.post("/portfolio/report", json=close_payload)
    assert res_close.status_code == 200
    assert res_close.json()["status"] == "success"

def test_tms_orb_backward_compatibility():
    tms_payload = {
        "bot_id": "cbot-eurusd",
        "symbol": "EURUSD",
        "timeframe": "Minute15",
        "ask": 1.08505,
        "bid": 1.08500,
        "bars": [
            {"ha_color": "green", "tdi_green": 55.0, "tdi_red": 50.0, "stoch_k": 65.0, "stoch_d": 60.0}
        ],
        "tms": {
            "bias": "BULLISH",
            "bars_since_cross": 1,
            "cross_up": True,
            "price_above_ema": True,
            "long_entry": True
        },
        "orb": {
            "or_high": 1.08450,
            "or_low": 1.08350,
            "or_mid": 1.08400,
            "or_width": 10.0,
            "or_complete": True,
            "breakout_direction": "up",
            "breakout_price": 1.08480,
            "breakout_distance_pips": 5.5,
            "bars_since_breakout": 1,
            "in_entry_window": True,
            "is_decisive": True
        },
        "account_number": "999999",
        "account_balance": 5000.0,
        "account_equity": 5000.0
    }
    with patch.object(app.server.llm_client, 'chat', new=AsyncMock(return_value='{"action": "BUY", "volume_lots": 0.05, "sl_pips": 15, "tp_pips": 30, "reason": "Confirmed TMS Bullish & ORB breakout"}')):
        res_tms = client.post("/trade", json=tms_payload)
        assert res_tms.status_code == 200
        assert res_tms.json()["action"] == "BUY"

def test_judas_sweep_llm_active_entry():
    # Unique bot/account per run keeps the one-sweep-per-session dedupe gate deterministic:
    # other tests (test_portfolio_reports) already registered same-day BUY rows for the
    # shared demo bot, which now legitimately blocks repeat entries.
    from app.accounts import get_account_registry

    unique = uuid.uuid4().hex[:10]
    bot_id = f"cbot-{unique}-judas"
    acct_number = f"100{uuid.uuid4().int % 1000000000}"
    account_id = get_account_registry().upsert_from_bot(
        account_number=acct_number, account_type="demo", label="Test-Demo",
        balance=10000.0, equity=10000.0,
    )

    judas_active_payload = {
        "request_id": "test_req_002",
        "bot_id": bot_id,
        "symbol": "XAUUSD",
        "timeframe": "Minute15",
        "ask": 2900.50,
        "bid": 2900.20,
        "bars": [
            {"time": "2026-09-01T07:00:00Z", "open": 2884.0, "high": 2900.5, "low": 2883.0, "close": 2900.0, "volume": 250.0}
        ],
        "strategy": {
            "tema1": 2895.0,
            "tema2": 2890.0,
            "rsi": 58.0,
            "adx": 25.0,
            "atr": 18.0,
            "recent_high": 2915.0,
            "recent_low": 2880.0,
            "asian_high": 2905.0,
            "asian_low": 2885.0,
            "asian_range_pips": 200.0,
            "killzone_session": "London Open Killzone",
            "bias_direction": "BUY",
            "traditional_signal": "JUDAS_SWEEP_BUY",
            "signal_window_bars": 1
        },
        "account_number": acct_number,
        "account_type": "demo",
        "account_label": "Test-Demo",
        "account_balance": 10000.0,
        "account_equity": 10000.0
    }
    with patch.object(app.server.llm_client, 'chat', new=AsyncMock(return_value='{"action": "BUY", "volume_lots": 0.0, "sl_pips": 200, "tp_pips": 450, "new_sl_price": 2880.5, "new_tp_price": 2905.0, "confidence": 88.5, "reason": "Bullish Judas Sweep validated with Pinbar rejection at Asian Low"}')):
        res_judas = client.post("/trade", json=judas_active_payload)
        assert res_judas.status_code == 200
        data = res_judas.json()
        assert data["action"] == "BUY"
        assert data["confidence"] == 88.5
        assert data["request_id"] == "test_req_002"
        assert data["new_sl_price"] == 2880.5

        # One-sweep dedupe: after a same-day BUY fill is registered, the identical
        # Asian Low sweep must be gated to HOLD instead of re-entering.
        assert app.server.portfolio_manager.register_position(
            bot_id=bot_id, symbol="XAUUSD", side="Buy", volume=0.1,
            entry_price=2886.5, sl_pips=200.0, tp_pips=450.0, account_id=account_id,
        ) is True
        res_second = client.post("/trade", json=judas_active_payload)
        assert res_second.status_code == 200
        data_second = res_second.json()
        assert data_second["action"] == "HOLD"
        assert "already traded" in data_second["reason"]

def test_judas_sweep_low_confidence_blocked():
    payload = {
        "request_id": "test_low_conf_001",
        "bot_id": "cbot-gbpjpy-judas",
        "symbol": "GBPJPY",
        "timeframe": "Minute15",
        "ask": 210.74,
        "bid": 210.70,
        "bars": [
            {"time": "2026-09-07T14:45:00Z", "open": 210.80, "high": 210.85, "low": 210.50, "close": 210.73, "volume": 100.0}
        ],
        "strategy": {
            "tema1": 210.60,
            "tema2": 210.50,
            "rsi": 45.0,
            "adx": 20.0,
            "atr": 15.0,
            "recent_high": 211.20,
            "recent_low": 210.35,
            "asian_high": 211.20,
            "asian_low": 210.60,
            "asian_range_pips": 60.0,
            "killzone_session": "London Open Killzone",
            "bias_direction": "BUY",
            "traditional_signal": "JUDAS_SWEEP_BUY",
            "signal_window_bars": 1
        },
        "account_number": "test_conf_acc",
        "account_type": "demo",
        "account_label": "Test-Conf",
        "account_balance": 10000.0,
        "account_equity": 10000.0
    }
    # LLM returns BUY but with 65.0% confidence (< 75.0% threshold)
    with patch("app.news_service.is_news_blackout_active", new=AsyncMock(return_value=(False, "", 0))), \
         patch.object(app.server.llm_client, 'chat', new=AsyncMock(return_value='{"action": "BUY", "volume_lots": 0.02, "sl_pips": 39.0, "tp_pips": 46.0, "confidence": 65.0, "reason": "Judas sweep with low confidence"}')):
        res = client.post("/trade", json=payload)
        assert res.status_code == 200
        data = res.json()
        # Should be converted to HOLD by server-side Guardrail
        assert data["action"] == "HOLD"
        assert "Confidence 65.0% < 75.0% threshold" in data["reason"]

def test_cycle_gate_giveback_index_vs_forex():
    from app.server import evaluate_cycle_gate, MarketSnapshot, PositionInfo, TmsSignals

    # 1. US30 with MFE = 500p (50 pts, below 1000p threshold), giveback = 250p (50%), HA turned red
    snap_us30_small_mfe = MarketSnapshot(
        symbol="US30",
        timeframe="Minute15",
        ask=52800.0,
        bid=52795.0,
        atr_pips=800.0,
        tms=TmsSignals(bias="BULLISH", exit_long=False, exit_short=False, ha_turned_red=True),
        position=PositionInfo(
            side="BUY",
            entry_price=52750.0,
            volume_lots=0.1,
            mfe_pips=500.0,
            giveback_pips=250.0,
            unrealized_pnl=2.5,
            unrealized_pnl_pips=250.0
        )
    )
    decision = evaluate_cycle_gate(snap_us30_small_mfe)
    # Should NOT trigger CLOSE_ALL because MFE (500p) < activation_mfe (max(1.5*800, 1000) = 1200p)
    assert decision is None

    # 2. US30 with MFE = 1600p (160 pts, >= 1200p activation), giveback = 900p (56.25% >= 55%), HA turned red
    snap_us30_large_mfe = MarketSnapshot(
        symbol="US30",
        timeframe="Minute15",
        ask=52800.0,
        bid=52795.0,
        atr_pips=800.0,
        tms=TmsSignals(bias="BULLISH", exit_long=False, exit_short=False, ha_turned_red=True),
        position=PositionInfo(
            side="BUY",
            entry_price=52700.0,
            volume_lots=0.1,
            mfe_pips=1600.0,
            giveback_pips=900.0,
            unrealized_pnl=7.0,
            unrealized_pnl_pips=700.0
        )
    )
    decision_large = evaluate_cycle_gate(snap_us30_large_mfe)
    # When a position is open, deterministic gates are bypassed to delegate full decision power to AI
    assert decision_large is None
    # 3. EURUSD with MFE = 30p (>= 0.8*30 = 24p), giveback = 13p (43.3% >= 40%), HA turned red
    snap_eurusd = MarketSnapshot(
        symbol="EURUSD",
        timeframe="Minute15",
        ask=1.0850,
        bid=1.0849,
        atr_pips=30.0,
        tms=TmsSignals(bias="BULLISH", exit_long=False, exit_short=False, ha_turned_red=True),
        position=PositionInfo(
            side="BUY",
            entry_price=1.0820,
            volume_lots=0.05,
            mfe_pips=30.0,
            giveback_pips=13.0,
            unrealized_pnl=8.5,
            unrealized_pnl_pips=17.0
        )
    )
    decision_eur = evaluate_cycle_gate(snap_eurusd)
    # Open position is delegated to AI
    assert decision_eur is None
def test_eth_crypto_classification():
    from app.server import evaluate_cycle_gate, MarketSnapshot, TmsSignals, OrbData
    snap_eth = MarketSnapshot(
        symbol="ETHUSD",
        timeframe="Minute15",
        ask=2400.5,
        bid=2400.0,
        atr_pips=1500.0,
        tms=TmsSignals(bias="BULLISH"),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=1200.0,  # $12 breakout on ETH is 1200 pips
            is_decisive=True,
            in_entry_window=True,
            bars_since_breakout=1
        )
    )
    decision = evaluate_cycle_gate(snap_eth)
    # With ETH in crypto, 1200 pips is well within max 35000.0p limit (unlike Forex 60p limit)
    # It should not be blocked by overextension
    if decision is not None:
        assert "Breakout overextended" not in decision.reason

def test_exhaustion_breakout_guard_ustec():
    from app.server import evaluate_cycle_gate, MarketSnapshot, TmsSignals, OrbData, SessionInfo, BarData
    active_ny_session = SessionInfo(session_name="newyork_index", phase="active", is_trading_time=True, minutes_to_end=200)
    mock_ny_bar = [BarData(time="2026-09-16T15:00:00Z", open=29500, high=29520, low=29490, close=29507)]

    # Case 1: USTEC on 2026-09-04 scenario:
    # Breakout distance = 695p, decisive, in entry window, but NO bounce.
    # 695p > max_direct_breakout_dist (min(1.3 x ATR, 700p) = 650p) -> Must be BLOCKED as exhaustion breakout!
    snap_ustec_exhausted = MarketSnapshot(
        symbol="USTEC",
        timeframe="Minute15",
        ask=29507.5,
        bid=29507.3,
        atr_pips=500.0,
        tms=TmsSignals(bias="BEARISH"),
        chart_tms=TmsSignals(bias="BEARISH", tdi_bounce_bear=False, price_below_ema=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="down",
            breakout_distance_pips=695.0,
            is_decisive=True,
            in_entry_window=True,
            bars_since_breakout=0
        ),
        session=active_ny_session,
        bars=mock_ny_bar
    )
    decision1 = evaluate_cycle_gate(snap_ustec_exhausted)
    assert decision1 is not None
    assert decision1.action == "HOLD"
    assert "Breakout candle exhausted" in decision1.reason

    # Case 2: Clean, fresh breakout (200p <= 450p) -> Model 1 allowed (returns None for LLM processing)
    snap_ustec_fresh = MarketSnapshot(
        symbol="USTEC",
        timeframe="Minute15",
        ask=29557.5,
        bid=29557.3,
        atr_pips=500.0,
        tms=TmsSignals(bias="BEARISH"),
        chart_tms=TmsSignals(bias="BEARISH", tdi_bounce_bear=False, price_below_ema=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="down",
            breakout_distance_pips=200.0,
            is_decisive=True,
            in_entry_window=True,
            bars_since_breakout=1
        ),
        session=active_ny_session,
        bars=mock_ny_bar
    )
    decision2 = evaluate_cycle_gate(snap_ustec_fresh)
    assert decision2 is None  # Allowed to proceed to LLM!

    # Case 3: Retest + TDI Bounce (Model 2) with distance = 695p -> Allowed!
    snap_ustec_bounce = MarketSnapshot(
        symbol="USTEC",
        timeframe="Minute15",
        ask=29507.5,
        bid=29507.3,
        atr_pips=500.0,
        tms=TmsSignals(bias="BEARISH"),
        chart_tms=TmsSignals(bias="BEARISH", tdi_bounce_bear=True, price_below_ema=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="down",
            breakout_distance_pips=695.0,
            is_decisive=True,
            in_entry_window=True,
            bars_since_breakout=3
        ),
        session=active_ny_session,
        bars=mock_ny_bar
    )
    decision3 = evaluate_cycle_gate(snap_ustec_bounce)
    assert decision3 is None  # Model 2 Bounce allowed!

    # Case 4: Extreme overextension (> 1600p absolute USTEC ceiling) even with bounce -> Blocked!
    snap_ustec_overextended = MarketSnapshot(
        symbol="USTEC",
        timeframe="Minute15",
        ask=29400.0,
        bid=29399.0,
        atr_pips=500.0,
        tms=TmsSignals(bias="BEARISH"),
        chart_tms=TmsSignals(bias="BEARISH", tdi_bounce_bear=True, price_below_ema=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="down",
            breakout_distance_pips=1750.0,
            is_decisive=True,
            in_entry_window=True,
            bars_since_breakout=3
        ),
        session=active_ny_session,
        bars=mock_ny_bar
    )
    decision4 = evaluate_cycle_gate(snap_ustec_overextended)
    assert decision4 is not None
    assert decision4.action == "HOLD"
    assert "Breakout overextended" in decision4.reason

def test_chart_tms_exit_signal_cycle_gate():
    from app.server import evaluate_cycle_gate, MarketSnapshot, PositionInfo, TmsSignals

    # Holding SELL position, chart_tms signals exit_short=True (e.g. tdi_cross_up)
    snap_pos = MarketSnapshot(
        symbol="USTEC",
        timeframe="Minute15",
        ask=29566.5,
        bid=29566.5,
        position=PositionInfo(
            side="SELL",
            entry_price=29503.4,
            unrealized_pnl=-5.68,
            unrealized_pnl_pips=-631.0,
            mfe_pips=55.0,
            giveback_pips=686.0
        ),
        tms=TmsSignals(bias="BEARISH", exit_short=False),  # Macro TMS doesn't have exit
        chart_tms=TmsSignals(bias="BEARISH", exit_short=True, exit_reason="tdi_cross_up")
    )
    decision = evaluate_cycle_gate(snap_pos)
    # Open position is delegated to AI rather than hard-cut by cycle gate
    assert decision is None
def test_breakout_distance_limits_resolver():
    """Ceilings scale with ATR, are bounded by the per-class caps, and never cross classes."""
    from app.server import (
        resolve_breakout_limits,
        MODEL1_ENTRY_WINDOW_BARS,
        MAX_BARS_SINCE_BREAKOUT_MODEL2,
    )

    # ATR-scaled inside the cap, clamped to the cap once ATR is large
    assert resolve_breakout_limits("USTEC", 200.0) == (260.0, 640.0)
    assert resolve_breakout_limits("USTEC", 5000.0) == (700.0, 2100.0)
    assert resolve_breakout_limits("JP225", 500.0) == (900.0, 1900.0)
    assert resolve_breakout_limits("JP225", None) == (3000.0, 7000.0)
    assert resolve_breakout_limits("HK50", 400.0) == (600.0, 1360.0)
    assert resolve_breakout_limits("HK50", None) == (800.0, 2200.0)
    assert resolve_breakout_limits("US500", 80.0) == (176.0, 304.0)
    assert resolve_breakout_limits("US500", None) == (450.0, 1200.0)
    # Unknown symbol falls back to the Forex majors class - never to an index ceiling
    assert resolve_breakout_limits("EURUSD", 10.0) == (15.0, 34.0)
    assert resolve_breakout_limits("EURGBP", 10.0) == (15.0, 34.0)
    # BTC must be matched by the crypto class, not by the ETH/SOL/XRP class
    assert resolve_breakout_limits("BTCUSD", None) == (37500.0, 130000.0)
    # Model 1 window must stay tighter than the Model 2 (retest) window
    assert MODEL1_ENTRY_WINDOW_BARS < MAX_BARS_SINCE_BREAKOUT_MODEL2
def test_agent_decision_null_coercion():
    """Verify AgentDecision gracefully coerces None/null values to safe numeric defaults."""
    from app.server import AgentDecision
    decision = AgentDecision.model_validate({
        "action": "SELL",
        "volume_lots": None,
        "sl_pips": None,
        "tp_pips": None,
        "new_sl_price": None,
        "new_tp_price": None,
        "confidence": None,
        "reason": "Test null coercion"
    })
    assert decision.action == "SELL"
    assert decision.volume_lots == 0.01
    assert decision.sl_pips == 0.0
    assert decision.tp_pips == 0.0
    assert decision.new_sl_price == 0.0
    assert decision.new_tp_price == 0.0
    assert decision.confidence == 80.0
    assert decision.reason == "Test null coercion"
def test_model1_entry_window_matches_the_cbot_parameter_default():
    """MODEL1_ENTRY_WINDOW_BARS and the cBot's MaxBarsAfterBreakout default must agree.

    The prompt quotes the server constant while the cBot computes `in_entry_window` from
    its own parameter, so a drift silently tells the LLM a Model 1 window the bot does not
    use. Both files carry a "keep in sync" comment; this enforces it.
    """
    import re
    from app.server import MODEL1_ENTRY_WINDOW_BARS

    source = (root / "cBot" / "AiAgentBot.cs").read_text(encoding="utf-8")
    match = re.search(
        r'\[Parameter\("Max Bars After Breakout"[^\]]*DefaultValue\s*=\s*(\d+)', source
    )
    assert match, "MaxBarsAfterBreakout parameter declaration not found in cBot/AiAgentBot.cs"
    assert int(match.group(1)) == MODEL1_ENTRY_WINDOW_BARS
def test_format_price_and_prompt_precision():
    from app.server import format_price, build_judas_sweep_user_prompt, MarketSnapshot, BarData, StrategyData
    assert format_price(1.35034, "GBPUSD") == "1.35034"
    assert format_price(1.15786, "EURUSD") == "1.15786"
    assert format_price(215.340, "GBPJPY") == "215.340"
    assert format_price(184.978, "EURJPY") == "184.978"
    assert format_price(4321.72, "XAUUSD") == "4321.72"
    assert format_price(29078.30, "USTEC") == "29078.30"

    snap = MarketSnapshot(
        symbol="GBPUSD",
        timeframe="Minute15",
        ask=1.35036,
        bid=1.35034,
        bars=[BarData(open=1.35034, high=1.35080, low=1.35010, close=1.35070, volume=100.0)],
        strategy=StrategyData(atr=0.0015, asian_high=1.35167, asian_low=1.35006, asian_range_pips=16.0)
    )
    prompt = build_judas_sweep_user_prompt(snap)
    # Bar should contain 5 decimals, not truncated 1.35
    assert "O=1.35034" in prompt
    # ATR should be converted to pips (15.0 pips) rather than 0 pips
    assert "ATR (14 Volatility): 15.0 pips" in prompt

def test_cbot_event_telemetry():
    payload = {
        "bot_id": "eurjpy_m15",
        "account_number": "10101649",
        "event_type": "GUARDRAIL_BLOCKED",
        "message": "[BreakoutOverextended] 64.4p > 60.0p threshold"
    }
    res = client.post("/api/cbot_event", json=payload)
    assert res.status_code == 200
    assert res.json()["status"] == "ok"

def test_judas_gate_forex_asian_range_19p():
    from app.server import evaluate_judas_sweep_gate, MarketSnapshot, StrategyData
    snap_eur = MarketSnapshot(
        symbol="EURUSD",
        timeframe="Minute15",
        ask=1.15927,
        bid=1.15928,
        strategy=StrategyData(
            asian_high=1.15932,
            asian_low=1.15737,
            asian_range_pips=19.0,  # 19 pips on EURUSD should be accepted now (valid: 12-100p)
            killzone_session="New York Overlap Killzone",
            bias_direction="SELL",
            traditional_signal="JUDAS_SWEEP_SELL",
            signal_window_bars=1
        )
    )
    decision = evaluate_judas_sweep_gate(snap_eur)
    # Should NOT be gated as abnormal Asian Range
    if decision is not None:
        assert "Asian Range width abnormal" not in decision.reason

def test_llm_timeout_fallback_position_management():
    from app.server import generate_fallback_decision, MarketSnapshot, PositionInfo, StrategyData

    # 1. Flat position -> HOLD
    flat_snap = MarketSnapshot(
        bot_id="cbot-test",
        symbol="ETHUSD",
        timeframe="Minute15",
        ask=2450.0,
        bid=2448.0,
        request_id="req1"
    )
    fb1 = generate_fallback_decision(flat_snap, "Request timed out.")
    assert fb1.action == "HOLD"
    assert "[SAFETY FALLBACK]" in fb1.reason

    # 2. Position in verified profit -> ADJUST SL to Break-Even
    profit_snap = MarketSnapshot(
        bot_id="cbot-test",
        symbol="ETHUSD",
        timeframe="Minute15",
        ask=2440.0,
        bid=2440.0,
        request_id="req2",
        position=PositionInfo(
            type="Sell",
            volume=0.4,
            entry_price=2460.0,
            current_price=2440.0,
            pnl=8.0,
            sl=2475.0,
            tp=2420.0,
            duration_minutes=30
        )
    )
    fb2 = generate_fallback_decision(profit_snap, "Request timed out.")
    assert fb2.action == "ADJUST"
    assert fb2.new_sl_price == 2460.0
    assert "Moving SL to Break-Even" in fb2.reason

    # 3. Position in drawdown -> Tighten SL behind recent swing high
    drawdown_snap = MarketSnapshot(
        bot_id="cbot-test",
        symbol="ETHUSD",
        timeframe="Minute15",
        ask=2458.0,
        bid=2456.0,
        request_id="req3",
        strategy=StrategyData(
            recent_high=2462.0,
            recent_low=2445.0
        ),
        position=PositionInfo(
            type="Sell",
            volume=0.4,
            entry_price=2454.0,
            current_price=2458.0,
            pnl=-1.6,
            sl=2470.0,
            tp=2440.0,
            duration_minutes=60
        )
    )
    fb3 = generate_fallback_decision(drawdown_snap, "Request timed out.")
    assert fb3.action == "ADJUST"
    assert fb3.new_sl_price == 2462.0
    assert "Tightening SELL SL to recent swing high" in fb3.reason
def test_relaxed_overextension_and_dynamic_retest():
    from app.server import evaluate_cycle_gate, MarketSnapshot, TmsSignals, OrbData

    # 1. JPY Cross direct entry with 30p breakout (exceeds old 25p limit, within new 35p limit)
    snap_jpy_direct = MarketSnapshot(
        symbol="GBPJPY",
        timeframe="Minute15",
        ask=210.50,
        bid=210.48,
        atr_pips=28.0,
        tms=TmsSignals(bias="BEARISH"),
        chart_tms=TmsSignals(bias="BEARISH", tdi_bounce_bear=False, price_below_ema=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="down",
            breakout_distance_pips=30.0,
            is_decisive=True,
            in_entry_window=True,
            bars_since_breakout=1
        )
    )
    decision_jpy = evaluate_cycle_gate(snap_jpy_direct)
    assert decision_jpy is None  # Allowed under relaxed 35p threshold!

    # 2. Gold direct entry with 500p breakout (exceeds old 400p limit, within new 600p limit)
    snap_gold_direct = MarketSnapshot(
        symbol="XAUUSD",
        timeframe="Minute15",
        ask=2910.0,
        bid=2909.5,
        atr_pips=400.0,
        tms=TmsSignals(bias="BULLISH"),
        chart_tms=TmsSignals(bias="BULLISH", tdi_bounce_bull=False, price_above_ema=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=500.0,
            is_decisive=True,
            in_entry_window=True,
            bars_since_breakout=2
        )
    )
    decision_gold = evaluate_cycle_gate(snap_gold_direct)
    assert decision_gold is None  # Allowed under relaxed 600p threshold!

    # 3. Dynamic EMA Retest Continuation: tdi_bounce_bull is False, but price held EMA5,
    # green slope > 0, green value >= 48, not red HA -> Model 2 allowed!
    snap_dynamic_retest = MarketSnapshot(
        symbol="EURUSD",
        timeframe="Minute15",
        ask=1.0920,
        bid=1.0918,
        atr_pips=15.0,
        tms=TmsSignals(bias="BULLISH"),
        chart_tms=TmsSignals(
            bias="BULLISH",
            tdi_bounce_bull=False,
            price_above_ema=True,
            green_tf_slope=0.35,
            green_tf_value=55.0,
            ha_turned_red=False,
            stoch_bull=True
        ),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=25.0,  # > direct max 20p
            is_decisive=True,
            in_entry_window=False,
            bars_since_breakout=7  # aged breakout within 12 bars
        )
    )
    decision_retest = evaluate_cycle_gate(snap_dynamic_retest)
    assert decision_retest is None  # Dynamic EMA Retest Continuation allowed!

    # 4. Breakout at 11 bars (within expanded 12 bars limit) with bounce -> Allowed!
    snap_aged_11 = MarketSnapshot(
        symbol="EURUSD",
        timeframe="Minute15",
        ask=1.0925,
        bid=1.0923,
        atr_pips=15.0,
        tms=TmsSignals(bias="BULLISH"),
        chart_tms=TmsSignals(
            bias="BULLISH",
            tdi_bounce_bull=True,
            price_above_ema=True
        ),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=25.0,
            is_decisive=True,
            in_entry_window=False,
            bars_since_breakout=11  # old code banned > 10, new code allows <= 12
        )
    )
    decision_aged = evaluate_cycle_gate(snap_aged_11)
    assert decision_aged is None  # Allowed at 11 bars!


def test_nyse_open_buffer_active_and_inactive():
    from app.server import evaluate_cycle_gate, MarketSnapshot, TmsSignals, OrbData, SessionInfo, BarData

    # 1. At 13:20 UTC (9:20 AM NY): inside buffer -> must be gated to HOLD
    snap_in_buffer = MarketSnapshot(
        bot_id="cbot-xauusd",
        symbol="XAUUSD",
        timeframe="Minute15",
        ask=2910.0,
        bid=2909.5,
        bars=[BarData(time="2026-09-08 13:20:00")],
        session=SessionInfo(session_name="newyork", phase="active", is_trading_time=True),
        tms=TmsSignals(bias="BULLISH", bars_since_cross=1, cross_up=True, price_above_ema=True, long_entry=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=300.0,
            in_entry_window=True,
            is_decisive=True,
            bars_since_breakout=1
        )
    )
    decision_buffered = evaluate_cycle_gate(snap_in_buffer)
    assert decision_buffered is not None
    assert decision_buffered.action == "HOLD"
    assert "NYSE Cash Open Buffer" in decision_buffered.reason

    # 2. At 13:45 UTC (9:45 AM NY): outside buffer -> should pass buffer gate
    snap_outside_buffer = MarketSnapshot(
        bot_id="cbot-xauusd",
        symbol="XAUUSD",
        timeframe="Minute15",
        ask=2910.0,
        bid=2909.5,
        bars=[BarData(time="2026-09-08 13:45:00")],
        session=SessionInfo(session_name="newyork", phase="active", is_trading_time=True),
        tms=TmsSignals(bias="BULLISH", bars_since_cross=1, cross_up=True, price_above_ema=True, long_entry=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=300.0,
            in_entry_window=True,
            is_decisive=True,
            bars_since_breakout=2
        )
    )
    decision_outside = evaluate_cycle_gate(snap_outside_buffer)
    assert decision_outside is None


def test_us_index_premarket_cash_open_buffer():
    from app.server import evaluate_cycle_gate, MarketSnapshot, TmsSignals, OrbData, SessionInfo, BarData

    # 1. At 13:00 UTC (9:00 AM NY - premarket): US30 must be gated to HOLD
    snap_premarket = MarketSnapshot(
        bot_id="cbot-us30",
        symbol="US30",
        timeframe="Minute15",
        ask=52300.0,
        bid=52298.0,
        bars=[BarData(time="2026-09-08 13:00:00")],
        session=SessionInfo(session_name="newyork_index", phase="active", is_trading_time=True),
        tms=TmsSignals(bias="BULLISH", bars_since_cross=1, cross_up=True, price_above_ema=True, long_entry=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=150.0,
            in_entry_window=True,
            is_decisive=True,
            bars_since_breakout=1
        )
    )
    dec_premarket = evaluate_cycle_gate(snap_premarket)
    assert dec_premarket is not None
    assert dec_premarket.action == "HOLD"
    assert "US Index Pre-market / Cash Open Buffer active" in dec_premarket.reason

    # 2. At 13:30 UTC (9:30 AM NY - exact cash open): still in opening range buffer -> HOLD
    snap_cash_open = MarketSnapshot(
        bot_id="cbot-us30",
        symbol="US30",
        timeframe="Minute15",
        ask=52300.0,
        bid=52298.0,
        bars=[BarData(time="2026-09-08 13:30:00")],
        session=SessionInfo(session_name="newyork_index", phase="active", is_trading_time=True),
        tms=TmsSignals(bias="BULLISH", bars_since_cross=1, cross_up=True, price_above_ema=True, long_entry=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=150.0,
            in_entry_window=True,
            is_decisive=True,
            bars_since_breakout=1
        )
    )
    dec_cash_open = evaluate_cycle_gate(snap_cash_open)
    assert dec_cash_open is not None
    assert dec_cash_open.action == "HOLD"
    assert "US Index Pre-market / Cash Open Buffer active" in dec_cash_open.reason

    # 3. At 13:45 UTC (9:45 AM NY - first cash open M15 candle closed): outside buffer -> passes!
    snap_open_complete = MarketSnapshot(
        bot_id="cbot-us30",
        symbol="US30",
        timeframe="Minute15",
        ask=52300.0,
        bid=52298.0,
        bars=[BarData(time="2026-09-08 13:45:00")],
        session=SessionInfo(session_name="newyork_index", phase="active", is_trading_time=True),
        tms=TmsSignals(bias="BULLISH", bars_since_cross=1, cross_up=True, price_above_ema=True, long_entry=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=150.0,
            in_entry_window=True,
            is_decisive=True,
            bars_since_breakout=1
        )
    )
    dec_open_complete = evaluate_cycle_gate(snap_open_complete)
    assert dec_open_complete is None


def test_gold_min_decisive_breakout_gate():
    from app.server import evaluate_cycle_gate, MarketSnapshot, TmsSignals, OrbData, SessionInfo, BarData

    # Breakout distance 80 pips (< 150.0 threshold for Gold) -> Gated to HOLD
    snap_small_breakout = MarketSnapshot(
        bot_id="cbot-xauusd",
        symbol="XAUUSD",
        timeframe="Minute15",
        ask=2910.0,
        bid=2909.5,
        bars=[BarData(time="2026-09-08 14:00:00")],
        session=SessionInfo(session_name="newyork", phase="active", is_trading_time=True),
        tms=TmsSignals(bias="BULLISH", bars_since_cross=1, cross_up=True, price_above_ema=True, long_entry=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=80.0,
            in_entry_window=True,
            is_decisive=True,
            bars_since_breakout=1
        )
    )
    decision = evaluate_cycle_gate(snap_small_breakout)
    assert decision is not None
    assert decision.action == "HOLD"
    assert "Gold breakout not decisive" in decision.reason

    # Breakout distance 180 pips (>= 150.0 threshold for Gold) -> Passes gate
    snap_decisive = MarketSnapshot(
        bot_id="cbot-xauusd",
        symbol="XAUUSD",
        timeframe="Minute15",
        ask=2910.0,
        bid=2909.5,
        bars=[BarData(time="2026-09-08 14:00:00")],
        session=SessionInfo(session_name="newyork", phase="active", is_trading_time=True),
        tms=TmsSignals(bias="BULLISH", bars_since_cross=1, cross_up=True, price_above_ema=True, long_entry=True),
        orb=OrbData(
            or_complete=True,
            breakout_direction="up",
            breakout_distance_pips=180.0,
            in_entry_window=True,
            is_decisive=True,
            bars_since_breakout=1
        )
    )
    assert evaluate_cycle_gate(snap_decisive) is None


def test_judas_locked_sweep_side_never_reaches_the_llm():
    """
    Reproduces 2026-09-14 14:46: the cBot's Judas Structural Guard had locked the BUY side
    (Asian Low broken by a decisive M15 close) yet the server logged a confident BUY that
    the cBot silently discarded. The gate must answer HOLD without spending an LLM call.
    """
    from app.accounts import get_account_registry

    acct = f"100{uuid.uuid4().int % 1000000000}"
    get_account_registry().upsert_from_bot(
        account_number=acct, account_type="demo", label="Test-Demo",
        balance=10000.0, equity=10000.0,
    )
    payload = {
        "request_id": f"test_locked_{uuid.uuid4().hex[:8]}",
        "bot_id": f"cbot-{uuid.uuid4().hex[:10]}-judas",
        "symbol": "USTEC",
        "timeframe": "Minute15",
        "ask": 28975.30,
        "bid": 28975.00,
        "bars": [{"time": "2026-09-14T14:45:00Z", "open": 28960.0, "high": 28980.0,
                  "low": 28950.0, "close": 28975.0, "volume": 1200.0}],
        "strategy": {
            "tema1": 28950.0, "tema2": 28900.0, "rsi": 55.0, "adx": 20.0, "atr": 90.0,
            "recent_high": 29100.0, "recent_low": 28958.0,
            "asian_high": 29064.50, "asian_low": 28971.40, "asian_range_pips": 931.0,
            "asian_low_broken": True, "asian_high_broken": False, "pip_size": 0.1,
            "killzone_session": "NY Open Killzone",
            "bias_direction": "BUY", "traditional_signal": "JUDAS_SWEEP_BUY",
            "signal_window_bars": 1,
        },
        "account_number": acct, "account_type": "demo", "account_label": "Test-Demo",
        "account_balance": 10000.0, "account_equity": 10000.0,
    }
    llm = AsyncMock(return_value='{"action": "BUY", "volume_lots": 0.0, "sl_pips": 0, "tp_pips": 0, "confidence": 78.0, "reason": "JUDAS_SWEEP_BUY at Asian Low"}')
    with patch.object(app.server.llm_client, "chat", new=llm):
        data = client.post("/trade", json=payload).json()
    assert data["action"] == "HOLD"
    assert "broken by a decisive M15 close" in data["reason"]
    assert llm.call_count == 0, "a locked sweep side must not consume an LLM call"

def test_judas_harmonized_pips_use_the_cbot_pip_size():
    """Index pip scale: USTEC prices are ~10^5 apart from the FX 0.0001 assumption."""
    from app.accounts import get_account_registry

    acct = f"100{uuid.uuid4().int % 1000000000}"
    get_account_registry().upsert_from_bot(
        account_number=acct, account_type="demo", label="Test-Demo",
        balance=10000.0, equity=10000.0,
    )
    payload = {
        "request_id": f"test_pip_{uuid.uuid4().hex[:8]}",
        "bot_id": f"cbot-{uuid.uuid4().hex[:10]}-judas",
        "symbol": "USTEC",
        "timeframe": "Minute15",
        "ask": 28975.30,
        "bid": 28975.00,
        "bars": [{"time": "2026-09-14T14:45:00Z", "open": 28960.0, "high": 28980.0,
                  "low": 28950.0, "close": 28975.0, "volume": 1200.0}],
        "strategy": {
            "tema1": 28950.0, "tema2": 28900.0, "rsi": 55.0, "adx": 20.0, "atr": 90.0,
            "recent_high": 29100.0, "recent_low": 28958.0,
            "asian_high": 29064.50, "asian_low": 28971.40, "asian_range_pips": 931.0,
            "pip_size": 0.1,
            "killzone_session": "NY Open Killzone",
            "bias_direction": "BUY", "traditional_signal": "JUDAS_SWEEP_BUY",
            "signal_window_bars": 1,
        },
        "account_number": acct, "account_type": "demo", "account_label": "Test-Demo",
        "account_balance": 10000.0, "account_equity": 10000.0,
    }
    # 250.0 USTEC points of SL at PipSize 0.1 is 2500 pips; the FX scale logged 2,516,000p.
    llm = AsyncMock(return_value='{"action": "BUY", "volume_lots": 0.0, "sl_pips": 0, "tp_pips": 0, "new_sl_price": 28725.30, "new_tp_price": 29064.50, "confidence": 85.0, "reason": "JUDAS_SWEEP_BUY"}')
    with patch.object(app.server.llm_client, "chat", new=llm):
        data = client.post("/trade", json=payload).json()
    assert data["action"] == "BUY"
    assert abs(data["sl_pips"] - 2500.0) < 1.0, data["sl_pips"]
    assert abs(data["tp_pips"] - 892.0) < 1.0, data["tp_pips"]

def test_logging_isolation_flag():
    from app.server import is_running_under_test
    assert is_running_under_test() is True

def cleanup_test_data():
    import sqlite3
    try:
        conn = sqlite3.connect(root / 'portfolio.db', timeout=5.0)
        c = conn.cursor()
        c.execute("DELETE FROM positions WHERE account_id IN ('demo-123456', 'demo-999999')")
        c.execute("DELETE FROM accounts WHERE account_id IN ('demo-123456', 'demo-999999')")
        conn.commit()
        conn.close()
    except Exception:
        pass

if __name__ == "__main__":
    try:
        test_judas_sweep_gated()
        print("✓ test_judas_sweep_gated PASSED")
        test_telemetry_tick()
        print("✓ test_telemetry_tick PASSED")
        test_portfolio_reports()
        print("✓ test_portfolio_reports PASSED")
        test_tms_orb_backward_compatibility()
        print("✓ test_tms_orb_backward_compatibility PASSED")
        test_judas_sweep_llm_active_entry()
        print("✓ test_judas_sweep_llm_active_entry PASSED")
        test_cycle_gate_giveback_index_vs_forex()
        print("✓ test_cycle_gate_giveback_index_vs_forex PASSED")
        test_eth_crypto_classification()
        print("✓ test_eth_crypto_classification PASSED")
        test_format_price_and_prompt_precision()
        print("✓ test_format_price_and_prompt_precision PASSED")
        test_cbot_event_telemetry()
        print("✓ test_cbot_event_telemetry PASSED")
        test_judas_gate_forex_asian_range_19p()
        print("✓ test_judas_gate_forex_asian_range_19p PASSED")
        test_llm_timeout_fallback_position_management()
        print("✓ test_llm_timeout_fallback_position_management PASSED")
        print("\n>>> ALL TESTS PASSED SUCCESSFULLY! <<<")
    finally:
        cleanup_test_data()
