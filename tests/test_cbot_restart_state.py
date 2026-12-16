"""TMS+ORB (AiAgentBot), Judas and FlowRSI must not forget the day or the session on a restart.

What the account can tell (closed trades, open positions, closed bars) is rebuilt from it; what it
cannot (the macro bias lock, the circuit breakers' high-watermarks) goes to a small state file
under /root, which every container mounts. Like the other cBot tests these read the C# source;
the build itself is checked with ctrader-console.
"""
import re
from pathlib import Path

import pytest

CBOT = Path(__file__).resolve().parent.parent / "cBot"
BOTS = ["AiAgentBot.cs", "AsianRangeJudasSweepBot.cs", "FlowRsiBot.cs"]


def _src(name):
    return (CBOT / name).read_text(encoding="utf-8")


def _method(src, signature):
    """From `signature` to the next member declared at class-member indentation (8 spaces)."""
    start = src.index(signature)
    rest = src[start + len(signature):]
    nxt = re.search(r"\n {8}(private|protected|public|internal) ", rest)
    return src[start: start + len(signature) + (nxt.start() if nxt else len(rest))]


# --- the state file -------------------------------------------------------------------------------

@pytest.mark.parametrize("name", BOTS)
def test_the_state_file_is_live_only_and_outlives_the_container(name):
    src = _src(name)
    assert 'private const string BotStateDir = "/root/ctrader_data/bot_state";' in src
    load = _method(src, "private BotStateDoc LoadBotState()")
    assert "if (RunningMode != RunningMode.RealTime) return null;" in load
    save = _method(src, "private void SaveBotState(bool now)")
    assert "if (RunningMode != RunningMode.RealTime) return;" in save
    # Unchanged state is not rewritten; a value that moves often at most once a minute.
    assert "if (json == _lastSavedBotState) return;" in save
    assert "if (!now && (DateTime.UtcNow - _lastBotStateSaveUtc).TotalSeconds < 60) return;" in save
    assert save.index('string tmp = path + ".tmp";') < save.index("System.IO.File.Move(tmp, path);")


@pytest.mark.parametrize("name", ["AiAgentBot.cs", "FlowRsiBot.cs"])
def test_the_macro_bias_lock_survives_a_restart(name):
    src = _src(name)
    assert "SaveBotState(now: true);   // written only when the bias lock" in src
    assert src.index("SaveBotState(now: true);   // written only") < src.index("            _macroTmsCacheBucket = bucket;")
    restore = _method(src, "private void RestoreBotState()")
    assert "_lastConfirmedMacroBias = saved.ConfirmedBias;" in restore
    assert "_lastMacroFlipBarTime = saved.FlipBarTime;" in restore
    # A lock taken on another macro timeframe is not this one.
    assert re.search(r"saved\.MacroTimeFrame [!=]= (TmsTimeFrame|MacroTimeFrame)\.Name", restore)


# --- TMS+ORB ----------------------------------------------------------------------------------------

def test_tms_rebuilds_the_day_from_the_history_on_start():
    src = _src("AiAgentBot.cs")
    start = _method(src, "protected override void OnStart()")
    assert start.index("Positions.Closed += OnPositionClosed;") < start.index("RestoreDayStats();")
    body = _method(src, "private void RestoreDayStats()")
    assert "if (RunningMode != RunningMode.RealTime) return;" in body
    assert 'if (deal.Label != "AI_Agent" || deal.SymbolName != SymbolName) continue;' in body
    assert "if (deal.ClosingTime.Date != today || openIds.Contains(deal.PositionId)) continue;" in body
    # One per position (its final close), in closing order, by the rule OnPositionClosed applies.
    assert "foreach (var deal in finalDeal.Values.OrderBy(d => d.ClosingTime))" in body
    assert "_lossStreak = deal.NetProfit < LossStreakThreshold ? _lossStreak + 1 : 0;" in body
    closed = _method(src, "private void OnPositionClosed(PositionClosedEventArgs args)")
    assert "if (pnl < LossStreakThreshold)" in closed
    assert "_lastClosedTradeDay = Server.Time.DayOfYear;" in body


def test_tms_sends_its_loss_streak_to_the_server():
    """The snapshot had the field but never set it: the server's loss-streak gate and the AI's
    Day Stats always saw 0."""
    assert "                    loss_streak = _lossStreak,\n" in _src("AiAgentBot.cs")


# --- Judas --------------------------------------------------------------------------------------------

def test_judas_restores_the_session_after_the_asian_range():
    src = _src("AsianRangeJudasSweepBot.cs")
    start = _method(src, "protected override void OnStart()")
    assert start.index("InitializeAsianSession();") < start.index("RestoreAfterRestart();")
    body = _method(src, "private void RestoreAfterRestart()")
    assert "if (RunningMode != RunningMode.RealTime) return;" in body
    assert "DateTime sessionStart = _asianSessionDate.AddHours(asianStartHour);" in body
    assert "foreach (var pos in Positions.FindAll(label, SymbolName))" in body
    assert "if (deal.Label != label || deal.SymbolName != SymbolName || deal.EntryTime < sessionStart) continue;" in body
    assert body.count("_sessionBuyTaken = true; else _sessionSellTaken = true;") == 2


def test_judas_replays_the_structural_lock_with_the_live_rule():
    src = _src("AsianRangeJudasSweepBot.cs")
    body = _method(src, "private void RestoreAfterRestart()")
    assert "DateTime asianEnd = _asianSessionDate.AddHours(asianEndHour);" in body
    assert "ApplyStructureBar(Bars[i], replay: true);" in body
    assert "_lastStructCheckBarTime = Bars.OpenTimes[Bars.Count - 2];" in body
    live = _method(src, "private void CheckStructuralInvalidation()")
    assert "ApplyStructureBar(closedBar, replay: false);" in live
    rule = _method(src, "private void ApplyStructureBar(Bar closedBar, bool replay)")
    assert rule.count("if (!replay) _ = SendTelegramAlertAsync(") == 2
    assert rule.count('CloseWithReason(pos, "Sweep Invalidated (Asian range broken)");') == 2


def test_judas_keeps_its_equity_high_watermark():
    src = _src("AsianRangeJudasSweepBot.cs")
    assert "if (!enableEquityProtection) return;" in _method(src, "private void SaveBotState(bool now)")
    protect = _method(src, "private void UpdateEquityProtection()")
    assert "_peakEquity = Account.Equity;\n                SaveBotState(now: false);" in protect
    assert protect.count("SaveBotState(now: true);") == 2
    restore = _method(src, "private void RestoreAfterRestart()")
    assert "_peakEquity = Math.Max(_peakEquity, saved.PeakEquity);" in restore


# --- FlowRSI -------------------------------------------------------------------------------------------

def test_flowrsi_keeps_the_days_circuit_breaker():
    src = _src("FlowRsiBot.cs")
    start = src[src.index("// 2. Initialize Equity High-Watermark"):]
    assert start.index("_highWatermarkEquity = Account.Equity;") < start.index("RestoreBotState();")
    restore = _method(src, "private void RestoreBotState()")
    assert "if (EnableHighWatermarkCut && saved.CircuitBreakerDate == Server.Time.Date)" in restore
    assert "_highWatermarkEquity = Math.Max(saved.HighWatermarkEquity, Account.Equity);" in restore
    assert "_circuitBreakerTriggered = saved.CircuitBreakerTriggered;" in restore
    breaker = _method(src, "private void CheckCircuitBreaker()")
    assert "_circuitBreakerTriggered = true;\n                SaveBotState(now: true);" in breaker
    assert "_highWatermarkEquity = Account.Equity;\n                SaveBotState(now: false);" in breaker
