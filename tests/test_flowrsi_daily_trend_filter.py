"""Tests for FlowRsiBot's RE2-style Daily/HTF trend filter (PriceVsMa / MaCross)."""
import re
from pathlib import Path

from app.backtest_param_help import FLOWRSI_HELP

ROOT = Path(__file__).resolve().parent.parent
FLOWRSI = (ROOT / "cBot" / "FlowRsiBot.cs").read_text(encoding="utf-8")

DAILY_KEYS = (
    "DailyTrendFilterMode",
    "TrendMaTimeFrame",
    "DailyMaType",
    "DailyMaFastLength",
    "DailyMaSlowLength",
    "DailyTrendBufferPips",
)


def _method_body(src: str, signature: str) -> str:
    start = src.index(signature)
    brace = src.index("{", start)
    depth = 0
    for i in range(brace, len(src)):
        if src[i] == "{":
            depth += 1
        elif src[i] == "}":
            depth -= 1
            if depth == 0:
                return src[brace:i + 1]
    raise AssertionError(f"unclosed method: {signature}")


def test_daily_trend_filter_parameters_and_backward_compatible_defaults():
    for key in DAILY_KEYS:
        assert f"public " in FLOWRSI and f" {key} {{ get; set; }}" in FLOWRSI, key
    assert "DefaultValue = FlowRsiDailyTrendMode.Off" in FLOWRSI
    assert 'DefaultValue = "Daily"' in FLOWRSI
    assert re.search(r'\[Parameter\("Daily MA Fast Length",[^\]]*DefaultValue = 20', FLOWRSI)
    assert "enum FlowRsiDailyTrendMode" in FLOWRSI
    assert "enum FlowRsiDailyMaType" in FLOWRSI


def test_daily_trend_filter_uses_closed_bars_only():
    body = _method_body(
        FLOWRSI,
        "private void RefreshDailyTrendContext(DateTime currentDayUtc, DateTime h1BarCloseUtc)",
    )
    # Daily branch: skips the forming bar and anything from the current UTC day onward.
    assert "for (int i = bars.Count - 2; i >= 0; i--)" in body
    assert "if (currentDayUtc != DateTime.MinValue && t.Date >= currentDayUtc) continue;" in body
    # Intraday HTF branch (e.g. Hour4): only picks HTF bars whose close <= signal bar close.
    assert "bars.OpenTimes[i] + htfSpan <= h1BarCloseUtc" in body
    assert "lastClosedIdx" in body


def test_onstart_and_signal_evaluation_wire_daily_trend_filter():
    on_start = _method_body(FLOWRSI, "protected override void OnStart()")
    assert "MarketData.GetBars(TrendMaTimeFrame)" in on_start
    assert "Initialized Daily Trend Filter:" in on_start

    eval_sig = _method_body(FLOWRSI, "private void EvaluateStrategySignals(bool hasOpenPos)")
    assert "RefreshDailyTrendContext(Server.Time.Date, Bars.OpenTimes[index] + BarSpan());" in eval_sig
    assert "DailyTrendFilterMode == FlowRsiDailyTrendMode.PriceVsMa" in eval_sig
    assert "DailyTrendFilterMode == FlowRsiDailyTrendMode.MaCross" in eval_sig
    assert "if (buyCandidate && !dailyUp)" in eval_sig
    assert "if (sellCandidate && !dailyDown)" in eval_sig
    assert "dailyTag" in eval_sig


def test_daily_trend_filter_help_entries_present():
    for key in DAILY_KEYS:
        text = FLOWRSI_HELP.get(key)
        assert text and text == text.strip() and len(text) >= 60, key
