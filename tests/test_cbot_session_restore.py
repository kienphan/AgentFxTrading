"""A restart must not forget what the current session (ORB) or day (OrderFlow) already did.

The session's entry count and flags lived only in memory: a restart in the middle of a session
(deploy, watchdog heal, crash) reset them, so a bot capped at one trade per session could open a
second one, re-enter after a stop, or forget a whipsaw break. Like the other cBot tests these read
the C# source; the build itself is checked with ctrader-console.
"""
import re
from pathlib import Path

import pytest

CBOT = Path(__file__).resolve().parent.parent / "cBot"
ORB_BOTS = {
    # bot file -> (own open positions, the test that a history row is not the bot's)
    "OrbRE2Bot.cs": ("MyPositions()", "!ManagesLabel(deal.Label)"),
    "OrbBot.cs": ("Positions.FindAll(BotId, SymbolName)", "deal.Label != BotId"),
}


def _src(name):
    return (CBOT / name).read_text(encoding="utf-8")


def _method(src, signature):
    """From `signature` to the next member declared at class-member indentation (8 spaces)."""
    start = src.index(signature)
    rest = src[start + len(signature):]
    nxt = re.search(r"\n {8}(private|protected|public|internal) ", rest)
    return src[start: start + len(signature) + (nxt.start() if nxt else len(rest))]


@pytest.mark.parametrize("name", ORB_BOTS)
def test_the_first_session_a_process_rolls_into_is_restored(name):
    src = _src(name)
    rollover = _method(src, "private void RollOverSessionIfNeeded(")
    # The last statement: after every field of the new session has been reset.
    assert "            RestoreSessionState();\n        }\n" in rollover
    body = _method(src, "private void RestoreSessionState()")
    assert "if (_sessionStateRestored) return;" in body
    assert body.index("_sessionStateRestored = true;") < body.index("if (RunningMode != RunningMode.RealTime) return;")


@pytest.mark.parametrize("name", ORB_BOTS)
def test_the_entry_count_comes_from_the_account(name):
    """Open positions plus closed ones in the history, each once, since the session open: right
    even without the state file."""
    own, not_own = ORB_BOTS[name]
    body = _method(_src(name), "private void RestoreSessionState()")
    assert "DateTime open = SessionOpenUtc(_sessionDate);" in body
    assert f"foreach (var p in {own})" in body and "if (p.EntryTime >= open) openIds.Add(p.Id);" in body
    assert "foreach (var deal in History)" in body
    assert f"if (deal.EntryTime < open || {not_own}) continue;" in body
    assert "if (openIds.Contains(deal.PositionId)) continue;" in body
    assert "_tradesFired = Math.Max(openIds.Count + closedIds.Count, saved?.TradesFired ?? 0);" in body


@pytest.mark.parametrize("name", ORB_BOTS)
def test_a_close_the_state_file_does_not_know_counts_as_a_stop(name):
    body = _method(_src(name), "private void RestoreSessionState()")
    assert "bool unseenClose = closedIds.Count > 0 && (!savedAt.HasValue || lastClose > savedAt.Value);" in body
    assert "_blockedAfterStop = (saved?.BlockedAfterStop ?? false) || unseenClose;" in body
    # A file from another session is ignored.
    assert 'doc.SessionDate == _sessionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)' in body


@pytest.mark.parametrize("name", ORB_BOTS)
def test_state_is_saved_on_entry_and_on_every_close(name):
    src = _src(name)
    assert "_tradesFired++;\n                SaveSessionState();" in src
    closed = _method(src, "private void OnPositionClosed(PositionClosedEventArgs args)")
    assert ("if (args.Reason == PositionCloseReason.StopLoss) _blockedAfterStop = true;\n"
            "                    SaveSessionState();") in closed


@pytest.mark.parametrize("name", ORB_BOTS)
def test_the_state_file_is_live_only_and_outlives_the_container(name):
    src = _src(name)
    assert 'private const string SessionStateDir = "/root/ctrader_data/orb_state";' in src
    save = _method(src, "private void SaveSessionState()")
    assert "if (RunningMode != RunningMode.RealTime || _sessionDate == DateTime.MinValue) return;" in save
    # Written to a temp file first: a crash mid-write never leaves half a document.
    assert save.index('string tmp = path + ".tmp";') < save.index("System.IO.File.Move(tmp, path);")


def test_orb_re2_keeps_its_whipsaw_memory():
    src = _src("OrbRE2Bot.cs")
    assert "_brokenHighAt = ParseSavedTime(saved?.BrokenHighAt);" in src
    assert "_brokenLowAt = ParseSavedTime(saved?.BrokenLowAt);" in src
    entry = _method(src, "private void TryEnterOnTick()")
    assert "bool firstBreak = (brokeLong && !_brokenHighAt.HasValue) || (brokeShort && !_brokenLowAt.HasValue);" in entry
    assert "if (firstBreak || (WhipsawWindowMinutes > 0 && (now - _lastSessionSaveAt).TotalSeconds >= 30))" in entry


def test_orb_keeps_a_session_ended_by_a_too_far_breakout():
    src = _src("OrbBot.cs")
    assert "_sessionInvalidated = saved?.SessionInvalidated ?? false;" in src
    distance = _method(src, "private bool PassesBreakoutDistance(")
    assert re.search(r"_sessionInvalidated = true;[^\n]*\n\s*SaveSessionState\(\);", distance)


def test_orderflow_counts_the_days_entries_at_start():
    src = _src("OrderFlowBot.cs")
    start = _method(src, "protected override void OnStart()")
    assert start.index("_tradeDate = Server.Time.Date;") < start.index("_tradesToday = CountEntriesOn(_tradeDate);")
    body = _method(src, "private int CountEntriesOn(DateTime day)")
    assert "if (RunningMode != RunningMode.RealTime) return 0;" in body
    assert "foreach (Position position in Positions.FindAll(BotId, SymbolName))" in body
    assert "if (deal.Label != BotId || deal.EntryTime.Date != day) continue;" in body
    assert "ids.Add(deal.PositionId);" in body and "return ids.Count;" in body
