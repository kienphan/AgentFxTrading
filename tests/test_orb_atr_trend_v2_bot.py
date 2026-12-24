"""
OrbAtrTrendV2Bot: standalone ORB ATR_Trend_v2 cBot built on OrbRE2Bot and Toby Crabel's
*Day Trading with Short Term Price Patterns and Opening Range Breakout*.

The cBot is compiled by the cTrader console container (and checked with a throwaway dotnet build),
not by pytest, so these tests pin the source contract and repo integration points the same way
tests/test_orb_re2_bot.py and tests/test_orb_bot.py do.
"""
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from app import backtest_command as bc  # noqa: E402

SOURCE = (ROOT / "cBot" / "OrbAtrTrendV2Bot.cs").read_text(encoding="utf-8")
CODE = "\n".join(line for line in SOURCE.splitlines() if not line.lstrip().startswith("//"))


def _idx(needle: str) -> int:
    pos = SOURCE.find(needle)
    assert pos >= 0, needle
    return pos


# --- enums & no closed-bar breakout path --------------------------------------------------

def test_all_atv2_enums_are_declared():
    for enum_decl, members in [
        ("public enum Atv2DstRule", ("None = 0,", "US = 1,", "Europe = 2")),
        ("public enum Atv2Direction", ("Both = 0,", "LongOnly = 1,", "ShortOnly = 2")),
        ("public enum Atv2TriggerMode", ("OrWindow = 0,", "CrabelStretch = 1,", "OpenAtr = 2")),
        ("public enum Atv2TrendMode", ("Off = 0,", "PriceVsMa = 1,", "MaCross = 2,", "OneDaySwing = 3,", "MaAndSwing = 4")),
        ("public enum Atv2MaType", ("Ema = 0,", "Sma = 1,", "Wma = 2")),
        ("public enum Atv2ContractionMode", ("Off = 0,", "BlockAfterExpansion = 1,", "RequireContraction = 2,", "ScaleRiskByRegime = 3")),
        ("public enum Atv2DailyBiasMode", ("Off = 0,", "StrictAlign = 1,", "AllowNeutral = 2")),
        ("public enum Atv2GapBiasMode", ("Off = 0,", "Continuation = 1,", "Fade = 2")),
    ]:
        assert enum_decl in SOURCE, enum_decl
        for member in members:
            assert member in SOURCE, f"{enum_decl} missing {member}"


def test_entry_is_tick_driven_with_no_closed_bar_breakout_path():
    assert "public class OrbAtrTrendV2Bot : Robot" in SOURCE
    assert "protected override void OnTick()" in SOURCE
    assert "TryEnterOnTick();" in SOURCE
    assert "EvaluateBreakout" not in CODE
    assert "closed.Close > _orHigh" not in CODE
    assert "closed.Close < _orLow" not in CODE


# --- closed daily bars only (no look-ahead) -----------------------------------------------

def test_only_closed_daily_bars_feed_every_daily_indicator():
    assert "for (int i = daily.Count - 2; i >= 0; i--)" in SOURCE
    assert "if (_sessionDate != DateTime.MinValue && t.Date >= _sessionDate) continue;" in SOURCE
    body_start = SOURCE.index("private void RefreshDailyContext()")
    body_end = SOURCE.index("private void ComputeOneDaySwing()", body_start)
    body = SOURCE[body_start:body_end]
    for call in (
        "_dailyStretchPrice = stretchSum / stretchN;",
        "_maFast = MovingAverage(_dailyCloses, MaFastLength);",
        "_maSlow = MovingAverage(_dailyCloses, MaSlowLength);",
        "ComputeOneDaySwing();",
        "ComputeRegime();",
        "ComputeDailyBias();",
    ):
        assert call in body, call


def test_crabel_stretch_formula_averages_min_open_to_extreme():
    assert "double upNoise = Math.Abs(_dailyHighs[k] - _dailyOpens[k]);" in SOURCE
    assert "double dnNoise = Math.Abs(_dailyOpens[k] - _dailyLows[k]);" in SOURCE
    assert "stretchSum += Math.Min(upNoise, dnNoise);" in SOURCE
    assert "_dailyStretchPrice = stretchSum / stretchN;" in SOURCE


# --- triggers & session open capture ------------------------------------------------------

def test_trigger_modes_and_anchor_to_or_work():
    assert "private bool TryComputeTriggers(out double longTrig, out double shortTrig)" in SOURCE
    assert "if (TriggerMode == Atv2TriggerMode.OrWindow)" in SOURCE
    assert "TriggerMode == Atv2TriggerMode.CrabelStretch" in SOURCE
    assert "_dailyStretchPrice * StretchMultiplier" in SOURCE
    assert "_dailyAtrPrice * OpenAtrTriggerMult" in SOURCE
    assert "if (AnchorTriggerToOr)" in SOURCE
    assert "longTrig = _orHigh + dist + buf;" in SOURCE
    assert "shortTrig = _orLow - dist - buf;" in SOURCE
    assert "longTrig = _sessionOpenPrice.Value + dist + buf;" in SOURCE
    assert "shortTrig = _sessionOpenPrice.Value - dist - buf;" in SOURCE


def test_session_open_is_captured_from_bars_with_bid_fallback_and_recomputes_bias():
    start = SOURCE.index("private void EnsureSessionOpenCaptured(DateTime now)")
    end = SOURCE.index("private void CollectOrBar(", start)
    body = SOURCE[start:end]
    assert "if (t.Date == _sessionDate && t >= sessionOpen)" in body
    assert "foundOpen = Bars.OpenPrices[i];" in body
    assert ": Symbol.Bid;" in body
    assert "ComputeDailyBias();" in body
    assert "EnsureSessionOpenCaptured(Server.Time);" in SOURCE


def test_or_window_finalizes_on_tick_and_backfills_after_restart():
    assert "private void TryFinalizeOrFromTick()" in SOURCE
    assert "private void BackfillOrFromHistory()" in SOURCE
    assert "if (!_orHadWindow) BackfillOrFromHistory();" in SOURCE


# --- whipsaw guard (ORBP nullification) ordering ------------------------------------------

def test_whipsaw_break_is_recorded_before_every_gate():
    start = SOURCE.index("private void TryEnterOnTick()")
    end = SOURCE.index("#region Entries", start)
    body = SOURCE[start:end]

    assert "bool whipsawLong = RecentBreak(_brokenLowAt, now);" in body
    assert "bool whipsawShort = RecentBreak(_brokenHighAt, now);" in body
    assert "if (brokeLong) _brokenHighAt = now;" in body
    assert "if (brokeShort) _brokenLowAt = now;" in body

    record_high = body.index("if (brokeLong) _brokenHighAt = now;")
    record_low = body.index("if (brokeShort) _brokenLowAt = now;")
    for gate in (
        "RefreshTrend(price);",
        "if (_dailyAtrPips <= 0)",
        "if (ContractionGateBlocks()) return;",
        "if (PriceTooFarFromMa(price)) return;",
        "if (DailyAtrOutOfBand()) return;",
        "bool biasAllowsLong =",
    ):
        gate_idx = body.index(gate)
        assert record_high < gate_idx and record_low < gate_idx, f"whipsaw must precede {gate}"


# --- Contraction / Expansion regime -------------------------------------------------------

def test_contraction_and_expansion_patterns_are_detected_without_contradiction():
    for pattern in (
        "_isInsideDay =",
        "_isNr4 =",
        "_isNr7 =",
        "_isIdNr4 = _isInsideDay && _isNr4;",
        "_isDoji =",
        "_isDojiNr4 = _isDoji && _isNr4;",
        "_isTwoBarNr =",
        "_isWs4 =",
        "_isWs7 =",
        "DojiBodyMaxRatio * lastRange",
        "if (n >= 21)",
    ):
        assert pattern in SOURCE, pattern

    assert "bool atrContract = !_isWs4 && !_isWs7 && ContractionAtrRatio > 0 && _prevRangeAtrRatio <= ContractionAtrRatio;" in SOURCE
    assert "bool atrExpand = !_isNr4 && !_isNr7 && !_isInsideDay && ExpansionAtrRatio > 0 && _prevRangeAtrRatio >= ExpansionAtrRatio;" in SOURCE
    assert 'if (ContractionMode == Atv2ContractionMode.BlockAfterExpansion && _isExpansion)' in SOURCE
    assert 'if (ContractionMode == Atv2ContractionMode.RequireContraction && !_isContraction)' in SOURCE
    assert "if (ContractionMode != Atv2ContractionMode.ScaleRiskByRegime) return 1.0;" in SOURCE
    assert "if (_isContraction) return ContractionRiskMult;" in SOURCE
    assert "if (_isExpansion) return ExpansionRiskMult;" in SOURCE


# --- Gann 1-Day Swing & Trend Modes -------------------------------------------------------

def test_one_day_swing_and_ma_and_swing_trend_modes_exist():
    assert "private void ComputeOneDaySwing()" in SOURCE
    assert "if (!higherHigh && !lowerLow) continue;" in SOURCE
    assert "if (TrendFilterMode == Atv2TrendMode.OneDaySwing)" in SOURCE
    assert "_trendUp = liveSwing > 0;" in SOURCE
    assert "_trendDown = liveSwing < 0;" in SOURCE
    assert "_trendUp = maUp && liveSwing > 0;" in SOURCE
    assert "_trendDown = maDown && liveSwing < 0;" in SOURCE


# --- Structural Daily Bias & Diagram B ----------------------------------------------------

def test_daily_bias_components_and_diagram_b_alignment():
    for needle in (
        'parts.Add("BearHook");',
        'parts.Add("BullHook");',
        "private int DetectReversalBar(int k)",
        'parts.Add(rev1 > 0 ? "Spring" : "Upthrust");',
        'parts.Add(rev2 > 0 ? "Spring(D-2)" : "Upthrust(D-2)");',
        "if (GapBiasMode != Atv2GapBiasMode.Off",
        "GapBiasMode == Atv2GapBiasMode.Continuation ? dir * mag : -dir * mag",
        'parts.Add("ID++");',
        'parts.Add("ID--");',
        'parts.Add("Seg1-3OB");',
        'parts.Add("Seg3-1OS");',
        "int minScore = Math.Max(1, BiasMinScore);",
    ):
        assert needle in SOURCE, needle

    assert "DailyBiasMode == Atv2DailyBiasMode.StrictAlign ? _dailyBias > 0 : _dailyBias >= 0" in SOURCE
    assert "DailyBiasMode == Atv2DailyBiasMode.StrictAlign ? _dailyBias < 0 : _dailyBias <= 0" in SOURCE
    assert "if (_trendUp && biasAllowsLong) { TryOpen(TradeType.Buy, longTrig); return; }" in SOURCE
    assert "if (_trendDown && biasAllowsShort) { TryOpen(TradeType.Sell, shortTrig); return; }" in SOURCE


# --- Risk sizing & Crabel exits -----------------------------------------------------------

def test_risk_sizing_scales_by_regime_and_keeps_guardrails():
    assert "double regimeRiskMult = CurrentRegimeRiskMultiplier();" in SOURCE
    assert "double riskAmount = Account.Balance * (RiskPerTradePercent / 100.0) * riskMult;" in SOURCE
    assert "double scaledLots = FixedLots * riskMult;" in SOURCE
    assert "MaxAllowedLots" in SOURCE
    assert SOURCE.count("exceeds MaxDollarRisk") == 2


def test_exits_default_to_right_tail_eod_with_time_be_and_retried_flatten():
    assert '[Parameter("Take Profit (R multiple, 0=off)", Group = "Risk", DefaultValue = 0.0' in SOURCE
    assert '[Parameter("Max Entry Window (minutes, 0=off)", Group = "Session", DefaultValue = 90' in SOURCE
    assert '[Parameter("Time Breakeven (minutes, 0=off)", Group = "Risk", DefaultValue = 60' in SOURCE
    assert '[Parameter("Stall Exit (minutes, 0=off)", Group = "Risk", DefaultValue = 0' in SOURCE
    assert "ManageStallExit(now);" in SOURCE
    assert "ManageTimeBreakeven(now);" in SOURCE

    eval_start = SOURCE.index("private void Evaluate()")
    eval_end = SOURCE.index("private void FlattenAll(", eval_start)
    eval_body = SOURCE[eval_start:eval_end]
    # EOD flatten retry must run BEFORE the fresh-quote check.
    assert eval_body.index('FlattenAll("End of session");') < eval_body.index("if (!HasFreshQuote(now)) return;")
    assert "if (MyPositions().Length == 0) _eodFlattened = true;" in eval_body


# --- Adopted labels, reporting, reconciliation, RealTime guards ---------------------------

def test_adopted_labels_and_reporting_contract():
    assert "private Position[] MyPositions()" in SOURCE
    start = SOURCE.index("private Position[] MyPositions()")
    body = SOURCE[SOURCE.index("{", start):]
    body = body[:body.index("\n        }\n")]
    assert "MyPositions()" not in body
    assert "if (RunningMode != RunningMode.RealTime) return;" in SOURCE
    assert SOURCE.count("if (RunningMode != RunningMode.RealTime) return;") == 5
    assert "if (RunningMode != RunningMode.RealTime || position == null) return;" in SOURCE
    assert "ReconcileClosedDealsFromHistory();" in SOURCE

    for key in (
        "trigger_mode = TriggerMode.ToString()",
        "stretch_pips = Math.Round(_dailyStretchPips, 1)",
        "trend_mode = TrendFilterMode.ToString()",
        "swing_trend = _swingTrend",
        "daily_atr_pips = Math.Round(_dailyAtrPips, 1)",
        "regime = _regimeLabel",
        "prev_range_atr_ratio = Math.Round(_prevRangeAtrRatio, 2)",
        "is_contraction = _isContraction",
        "is_expansion = _isExpansion",
        "daily_bias = _dailyBias",
        "daily_bias_score = _dailyBiasScore",
        "daily_bias_note = _dailyBiasNote",
        "session_gap_pips = Math.Round(_sessionGapPips, 1)",
        "regime_risk_mult = Math.Round(regimeRiskMult, 2)",
        "whipsaw_guard = WhipsawGuardEnabled",
    ):
        assert key in SOURCE, key


# --- Repo integration points --------------------------------------------------------------

def test_backtest_command_registers_orb_atr_v2():
    assert bc.STRATEGY_BY_ALGO["OrbAtrTrendV2Bot.algo"] == "orb_atr_v2"
    assert "orb_atr_v2" in bc.SUPPORTED_STRATEGIES
    assert bc.LOCKED_PARAMS["orb_atr_v2"] == {
        "ApiUrl": bc.DISABLED_URL,
        "AiReportUrl": bc.DISABLED_URL,
    }


def test_install_script_and_docker_manager_include_atv2():
    install_sh = (ROOT / "scripts" / "install.sh").read_text(encoding="utf-8")
    assert "OrbAtrTrendV2Bot" in install_sh

    dm = (ROOT / "app" / "docker_manager.py").read_text(encoding="utf-8")
    assert '"[orb-atv2] starting" in l_low' in dm
    assert '"[orb-atv2] stopped on" in l_low' in dm


def test_dashboard_orb_v2_badge_takes_precedence_over_plain_orb():
    template = (ROOT / "templates" / "dashboard.html").read_text(encoding="utf-8")
    css = (ROOT / "static" / "css" / "dashboard.css").read_text(encoding="utf-8")

    assert "bot-badge--atv2" in css
    assert template.count("{% set is_atv2 = 'atv2' in b_lower or 'atr_trend' in b_lower %}") == 2

    orb_branches = [i for i in range(len(template)) if template.startswith("{% elif is_orb %}", i)]
    assert len(orb_branches) == 2
    for pos in orb_branches:
        preceding = template[max(0, pos - 400):pos]
        assert "{% elif is_re2 %}" in preceding and "ORB-RE2" in preceding
        assert "{% elif is_atv2 %}" in preceding and "OrbATV2" in preceding
        assert preceding.index("{% elif is_re2 %}") < preceding.index("{% elif is_atv2 %}")

    assert "const isAtv2=bl.includes('atv2')||bl.includes('atr_trend');" in template
    assert ": isAtv2 ? 'bot-badge--atv2' :" in template
    assert ": isAtv2 ? 'OrbATV2' :" in template
