// ORB ATR_Trend_v2 — Opening Range / Crabel Stretch breakout with Contraction/Expansion
// regime filter, 1-Day Gann Swing + MA trend gate, and structural Daily Bias (Diagram B).
//
// Built from OrbRE2Bot.cs and Toby Crabel's "Day Trading with Short Term Price Patterns and
// Opening Range Breakout" (1990), adapting the book's empirically sound structural rules to
// FX / Gold / Index CFDs without hard-coding 1970-1989 futures lookup tables:
//
//   Triggers       OrWindow      Tick break at OR_high/OR_low ± TickBufferPips (like RE2).
//                  CrabelStretch Tick break at Anchor ± StretchMultiplier × Stretch(N), where
//                                Stretch(N) = avg(min(|H-O|, |O-L|)) over last N closed D1 bars.
//                  OpenAtr       Tick break at Anchor ± OpenAtrTriggerMult × DailyATR(P).
//                  (Anchor is SessionOpen when AnchorTriggerToOr=false for Early Entry, or
//                   OR_high/OR_low once the OR window closes when AnchorTriggerToOr=true.)
//   Trend filter   Closed daily bars only (no look-ahead):
//                    Off | PriceVsMa | MaCross | OneDaySwing (Gann 1-day swing) | MaAndSwing.
//   Regime gate    Contraction (ID/NR4, NR7, 2-Bar NR, Doji/NR4, NR4, ID, low Range/ATR) vs
//                  Expansion (WS7, WS4, high Range/ATR):
//                    Off | BlockAfterExpansion | RequireContraction | ScaleRiskByRegime.
//   Daily Bias     Structural Crabel score from closed D1 bars + Session Open (Diagram B):
//                    Hook Day (Bear Hook / Bull Hook), Upthrust / Spring reversal,
//                    Session Gap (Continuation for indices / Fade for gold & bonds / Off for FX),
//                    Inside-Day open continuation or 3-Segment exhaustion.
//                  Modes: Off | AllowNeutral (block opposing bias) | StrictAlign (1A/2B only).
//   Whipsaw guard  Crabel ORBP Nullification: opposite boundary break recorded BEFORE any gate
//                  blocks the reverse direction for the session (or WhipsawWindowMinutes).
//   Exits          SL = DailyAtrMultiplier × DailyATR(D-1) floored by MinSlPips,
//                  TP = 0 by default (right-tail EOD flatten), optional R/pip TP,
//                  Time-based Breakeven (Crabel 1-hour rule), optional Stall Exit,
//                  optional BE / partial-close / trailing stop, retried EOD flatten.
//
// Run one instance per symbol on an M15 (or finer, M1/M5 preferred for Stretch/Early Entry) chart.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    /// <summary>Daylight-saving calendar that shifts the session clock.</summary>
    public enum Atv2DstRule
    {
        None = 0,
        US = 1,
        Europe = 2
    }

    public enum Atv2Direction
    {
        Both = 0,
        LongOnly = 1,
        ShortOnly = 2
    }

    /// <summary>Breakout level construction.</summary>
    public enum Atv2TriggerMode
    {
        OrWindow = 0,
        CrabelStretch = 1,
        OpenAtr = 2
    }

    /// <summary>Daily trend filter modes (MA and/or Gann 1-Day Swing).</summary>
    public enum Atv2TrendMode
    {
        Off = 0,
        PriceVsMa = 1,
        MaCross = 2,
        OneDaySwing = 3,
        MaAndSwing = 4
    }

    public enum Atv2MaType
    {
        Ema = 0,
        Sma = 1,
        Wma = 2
    }

    /// <summary>Crabel Contraction/Expansion action.</summary>
    public enum Atv2ContractionMode
    {
        Off = 0,
        BlockAfterExpansion = 1,
        RequireContraction = 2,
        ScaleRiskByRegime = 3
    }

    /// <summary>Crabel Diagram B Daily Bias alignment mode.</summary>
    public enum Atv2DailyBiasMode
    {
        Off = 0,
        StrictAlign = 1,
        AllowNeutral = 2
    }

    /// <summary>Session-open gap interpretation (Continuation for indices, Fade for gold/bonds, Off for FX).</summary>
    public enum Atv2GapBiasMode
    {
        Off = 0,
        Continuation = 1,
        Fade = 2
    }

    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.FullAccess)]
    public class OrbAtrTrendV2Bot : Robot
    {
        #region Parameters

        // ---- General -------------------------------------------------------------------------
        [Parameter("Bot ID", Group = "General", DefaultValue = "ORB-ATV2")]
        public string BotId { get; set; }

        [Parameter("Account Identifier", Group = "General", DefaultValue = "demo")]
        public string AccountLabel { get; set; }

        [Parameter("Show Detailed Logs", Group = "General", DefaultValue = true)]
        public bool ShowLogs { get; set; }

        [Parameter("Enable Trading", Group = "General", DefaultValue = true)]
        public bool EnableTrading { get; set; }

        [Parameter("Adopted Bot IDs (comma separated)", Group = "General", DefaultValue = "")]
        public string AdoptedBotIds { get; set; }

        // ---- Session -------------------------------------------------------------------------
        [Parameter("Session Open Hour (Winter UTC)", Group = "Session", DefaultValue = 13, MinValue = 0, MaxValue = 23)]
        public int SessionOpenHourWinterUtc { get; set; }

        [Parameter("Session Open Minute", Group = "Session", DefaultValue = 0, MinValue = 0, MaxValue = 59)]
        public int SessionOpenMinute { get; set; }

        [Parameter("DST Rule", Group = "Session", DefaultValue = Atv2DstRule.US)]
        public Atv2DstRule SessionDstRule { get; set; }

        [Parameter("Opening Range (minutes)", Group = "Session", DefaultValue = 15, MinValue = 1, MaxValue = 240)]
        public int OpeningRangeMinutes { get; set; }

        [Parameter("EOD Flatten Hour (Winter UTC)", Group = "Session", DefaultValue = 21, MinValue = 0, MaxValue = 23)]
        public int EodFlattenHourWinterUtc { get; set; }

        [Parameter("EOD Flatten Minute", Group = "Session", DefaultValue = 0, MinValue = 0, MaxValue = 59)]
        public int EodFlattenMinute { get; set; }

        [Parameter("Trade Direction", Group = "Session", DefaultValue = Atv2Direction.Both)]
        public Atv2Direction Direction { get; set; }

        [Parameter("Max Trades per Session", Group = "Session", DefaultValue = 1, MinValue = 1, MaxValue = 5)]
        public int MaxTradesPerSession { get; set; }

        [Parameter("Allow Re-entry After Stop", Group = "Session", DefaultValue = false)]
        public bool AllowReentryAfterSl { get; set; }

        // Tighter default than RE2 (90m vs 180m) per Crabel timing decay after the open.
        [Parameter("Max Entry Window (minutes, 0=off)", Group = "Session", DefaultValue = 90, MinValue = 0, MaxValue = 1440)]
        public int MaxEntryWindowMinutes { get; set; } = 90;

        [Parameter("Entry Delay After Anchor (minutes, 0=none)", Group = "Session", DefaultValue = 0, MinValue = 0, MaxValue = 240)]
        public int EntryDelayMinutes { get; set; }

        // ---- Trigger (Opening Range / Stretch / OpenATR) -------------------------------------
        [Parameter("Trigger Mode", Group = "Trigger", DefaultValue = Atv2TriggerMode.OrWindow)]
        public Atv2TriggerMode TriggerMode { get; set; }

        [Parameter("Anchor Stretch/OpenATR to OR", Group = "Trigger", DefaultValue = false)]
        public bool AnchorTriggerToOr { get; set; }

        [Parameter("Min OR Width (pips)", Group = "Trigger", DefaultValue = 20.0, MinValue = 0.0)]
        public double MinOrWidthPips { get; set; }

        [Parameter("Tick Break Buffer (pips)", Group = "Trigger", DefaultValue = 0.5, MinValue = 0.0)]
        public double TickBufferPips { get; set; }

        [Parameter("Stretch Lookback (daily bars)", Group = "Trigger", DefaultValue = 10, MinValue = 2, MaxValue = 60)]
        public int StretchLookbackDays { get; set; }

        [Parameter("Stretch Multiplier", Group = "Trigger", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 5.0, Step = 0.05)]
        public double StretchMultiplier { get; set; }

        [Parameter("Open-ATR Trigger Multiplier", Group = "Trigger", DefaultValue = 0.35, MinValue = 0.05, MaxValue = 3.0, Step = 0.05)]
        public double OpenAtrTriggerMult { get; set; }

        // ---- Trend Filter --------------------------------------------------------------------
        [Parameter("Trend Filter", Group = "Trend Filter", DefaultValue = Atv2TrendMode.PriceVsMa)]
        public Atv2TrendMode TrendFilterMode { get; set; }

        [Parameter("MA Type", Group = "Trend Filter", DefaultValue = Atv2MaType.Ema)]
        public Atv2MaType MaType { get; set; }

        [Parameter("MA Fast Length (daily)", Group = "Trend Filter", DefaultValue = 10, MinValue = 1, MaxValue = 400)]
        public int MaFastLength { get; set; }

        [Parameter("MA Slow Length (daily)", Group = "Trend Filter", DefaultValue = 20, MinValue = 1, MaxValue = 400)]
        public int MaSlowLength { get; set; }

        [Parameter("Trend Buffer (pips)", Group = "Trend Filter", DefaultValue = 0.0, MinValue = 0.0)]
        public double TrendBufferPips { get; set; }

        [Parameter("Max Price-MA Distance (x ATR, 0=off)", Group = "Trend Filter", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 10.0, Step = 0.05)]
        public double MaxMaDistanceAtrMult { get; set; }

        // ---- ATR Band ------------------------------------------------------------------------
        [Parameter("Daily ATR Period", Group = "ATR Band", DefaultValue = 14, MinValue = 2, MaxValue = 100)]
        public int AtrPeriod { get; set; }

        [Parameter("Min Daily ATR (pips, 0=off)", Group = "ATR Band", DefaultValue = 0.0, MinValue = 0.0)]
        public double MinAtrPips { get; set; }

        [Parameter("Max Daily ATR (pips, 0=off)", Group = "ATR Band", DefaultValue = 0.0, MinValue = 0.0)]
        public double MaxAtrPips { get; set; }

        // ---- Contraction / Expansion (Crabel) ------------------------------------------------
        [Parameter("Contraction/Expansion Mode", Group = "Contraction/Expansion", DefaultValue = Atv2ContractionMode.BlockAfterExpansion)]
        public Atv2ContractionMode ContractionMode { get; set; }

        // Crabel Ch. 19: Doji body <= 1/5 (20%) of the prior daily range.
        [Parameter("Doji Body Max Ratio", Group = "Contraction/Expansion", DefaultValue = 0.20, MinValue = 0.05, MaxValue = 0.50, Step = 0.05)]
        public double DojiBodyMaxRatio { get; set; }

        [Parameter("Contraction Range/ATR Max (0=off)", Group = "Contraction/Expansion", DefaultValue = 0.75, MinValue = 0.0, MaxValue = 2.0, Step = 0.05)]
        public double ContractionAtrRatio { get; set; }

        [Parameter("Expansion Range/ATR Min (0=off)", Group = "Contraction/Expansion", DefaultValue = 1.50, MinValue = 0.0, MaxValue = 5.0, Step = 0.05)]
        public double ExpansionAtrRatio { get; set; }

        [Parameter("Contraction Risk Multiplier", Group = "Contraction/Expansion", DefaultValue = 1.25, MinValue = 0.1, MaxValue = 3.0, Step = 0.05)]
        public double ContractionRiskMult { get; set; }

        [Parameter("Expansion Risk Multiplier", Group = "Contraction/Expansion", DefaultValue = 0.50, MinValue = 0.0, MaxValue = 2.0, Step = 0.05)]
        public double ExpansionRiskMult { get; set; }

        // ---- Daily Bias (Crabel Diagram B) ---------------------------------------------------
        [Parameter("Daily Bias Mode", Group = "Daily Bias", DefaultValue = Atv2DailyBiasMode.AllowNeutral)]
        public Atv2DailyBiasMode DailyBiasMode { get; set; }

        // Continuation for index CFDs (US30/USTEC/DE40), Fade for gold/bonds, Off for 24/5 FX.
        [Parameter("Session Gap Bias Mode", Group = "Daily Bias", DefaultValue = Atv2GapBiasMode.Off)]
        public Atv2GapBiasMode GapBiasMode { get; set; }

        [Parameter("Gap Min Size (x ATR)", Group = "Daily Bias", DefaultValue = 0.15, MinValue = 0.01, MaxValue = 2.0, Step = 0.05)]
        public double GapMinAtrMult { get; set; }

        [Parameter("Enable 3-Segment & ID Open Bias", Group = "Daily Bias", DefaultValue = true)]
        public bool EnableSegmentBias { get; set; }

        [Parameter("Bias Min Score", Group = "Daily Bias", DefaultValue = 1, MinValue = 1, MaxValue = 5)]
        public int BiasMinScore { get; set; }

        // ---- Whipsaw (ORBP Nullification) ----------------------------------------------------
        [Parameter("Whipsaw Guard", Group = "Whipsaw", DefaultValue = true)]
        public bool WhipsawGuardEnabled { get; set; }

        [Parameter("Whipsaw Window (minutes, 0=session)", Group = "Whipsaw", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 1440.0)]
        public double WhipsawWindowMinutes { get; set; }

        // ---- Risk ----------------------------------------------------------------------------
        [Parameter("SL Daily ATR Multiplier", Group = "Risk", DefaultValue = 0.5, MinValue = 0.05, MaxValue = 5.0, Step = 0.05)]
        public double DailyAtrMultiplier { get; set; }

        [Parameter("Min Stop (pips)", Group = "Risk", DefaultValue = 10.0, MinValue = 0.0)]
        public double MinSlPips { get; set; }

        // 0 = ride to EOD flatten (ORB lives on its right tail per Crabel & docs/orb.md).
        [Parameter("Take Profit (R multiple, 0=off)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 20.0, Step = 0.1)]
        public double TakeProfitRMultiple { get; set; }

        [Parameter("Take Profit (pips, 0=use R)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0)]
        public double TakeProfitPips { get; set; }

        [Parameter("Default Stop (pips, ATR fallback)", Group = "Risk", DefaultValue = 50.0, MinValue = 1.0)]
        public double DefaultSlPips { get; set; }

        [Parameter("Breakeven Trigger (R multiple, 0=off)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 10.0, Step = 0.1)]
        public double BreakevenTriggerR { get; set; }

        [Parameter("Breakeven Offset (pips)", Group = "Risk", DefaultValue = 2.0, MinValue = 0.0)]
        public double BreakevenOffsetPips { get; set; }

        [Parameter("Partial Close at BE (0-1)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 0.9, Step = 0.1)]
        public double PartialCloseRatio { get; set; }

        [Parameter("Trail Trigger (R multiple, 0=off)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 10.0, Step = 0.1)]
        public double TrailTriggerR { get; set; }

        [Parameter("Trail Distance (R multiple)", Group = "Risk", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 5.0, Step = 0.1)]
        public double TrailDistanceR { get; set; }

        // Crabel Ch. 1: move protective stop to breakeven within ~1 hour if trade shows profit.
        [Parameter("Time Breakeven (minutes, 0=off)", Group = "Risk", DefaultValue = 60, MinValue = 0, MaxValue = 720)]
        public int TimeBreakevenMinutes { get; set; }

        [Parameter("Time Breakeven Min Profit (R)", Group = "Risk", DefaultValue = 0.3, MinValue = 0.0, MaxValue = 5.0, Step = 0.05)]
        public double TimeBreakevenMinR { get; set; }

        [Parameter("Stall Exit (minutes, 0=off)", Group = "Risk", DefaultValue = 0, MinValue = 0, MaxValue = 720)]
        public int StallExitMinutes { get; set; }

        [Parameter("Stall Exit Min Profit (R)", Group = "Risk", DefaultValue = 0.0, MinValue = -2.0, MaxValue = 5.0, Step = 0.05)]
        public double StallExitMinR { get; set; }

        [Parameter("Risk per Trade (% Equity)", Group = "Risk", DefaultValue = 0.2, MinValue = 0.01, MaxValue = 10.0, Step = 0.01)]
        public double RiskPerTradePercent { get; set; }

        [Parameter("Fixed Lots (0=dynamic)", Group = "Risk", DefaultValue = 0.1, MinValue = 0.0, Step = 0.01)]
        public double FixedLots { get; set; }

        [Parameter("Max Lots per Trade", Group = "Risk", DefaultValue = 5.0, MinValue = 0.01)]
        public double MaxAllowedLots { get; set; }

        [Parameter("Max Dollar Risk per Trade ($)", Group = "Risk", DefaultValue = 100.0, MinValue = 1.0)]
        public double MaxDollarRiskPerTrade { get; set; }

        [Parameter("Max Spread (pips)", Group = "Risk", DefaultValue = 50.0, MinValue = 0.1)]
        public double MaxSpreadPips { get; set; }

        // ---- Reporting -----------------------------------------------------------------------
        [Parameter("Agent API URL", Group = "Reporting", DefaultValue = "http://127.0.0.1:8000/trade")]
        public string ApiUrl { get; set; }

        [Parameter("Portfolio Report Endpoint", Group = "Reporting", DefaultValue = "http://127.0.0.1:8000/portfolio/report")]
        public string AiReportUrl { get; set; }

        [Parameter("Reconcile Closed Deals (hours, 0=off)", Group = "Reporting", DefaultValue = 24, MinValue = 0, MaxValue = 168)]
        public int ReconcileClosedHours { get; set; }

        #endregion

        #region State

        private const string LongTag = "ATV2-L";
        private const string ShortTag = "ATV2-S";
        private const double MaxQuoteAgeSeconds = 60;
        private const double FlattenRetrySeconds = 10.0;

        // ---- Session -------------------------------------------------------------------------
        private DateTime _sessionDate = DateTime.MinValue;
        private bool _eodFlattened;
        private DateTime _lastFlattenAttemptAt = DateTime.MinValue;
        private int _tradesFired;
        private bool _blockedAfterStop;
        private double? _sessionOpenPrice;

        // ---- Today's opening range -----------------------------------------------------------
        private double _orHigh = double.MinValue;
        private double _orLow = double.MaxValue;
        private bool _orHadWindow;
        private bool _orFinalized;
        private bool _orValid;
        private int _orBarCount;

        // ---- Whipsaw guard & once-per-session logs -------------------------------------------
        private DateTime? _brokenHighAt;
        private DateTime? _brokenLowAt;
        private bool _whipsawLongLogged;
        private bool _whipsawShortLogged;
        private bool _trendBlockLongLogged;
        private bool _trendBlockShortLogged;
        private bool _biasBlockLongLogged;
        private bool _biasBlockShortLogged;
        private bool _regimeBlockLogged;
        private bool _farMaLogged;
        private bool _atrBandLogged;
        private bool _dailyContextLoggedMissing;
        private bool _stretchMissingLogged;

        // ---- Daily context (closed daily bars only) ------------------------------------------
        private Bars _dailyBars;
        private readonly List<double> _dailyOpens = new List<double>();
        private readonly List<double> _dailyHighs = new List<double>();
        private readonly List<double> _dailyLows = new List<double>();
        private readonly List<double> _dailyCloses = new List<double>();
        private readonly List<double> _dailyRanges = new List<double>();
        private double _dailyAtrPrice;
        private double _dailyAtrPips;
        private double _dailyStretchPrice;
        private double _dailyStretchPips;
        private double _prevDailyClose;
        private double? _maFast;
        private double? _maSlow;

        // ---- Gann 1-Day Swing ----------------------------------------------------------------
        private double? _lastSwingHigh;
        private double? _lastSwingLow;
        private int _closedSwingTrend;
        private int _swingTrend;

        // ---- Contraction / Expansion ---------------------------------------------------------
        private bool _isInsideDay;
        private bool _isNr4;
        private bool _isNr7;
        private bool _isIdNr4;
        private bool _isDoji;
        private bool _isDojiNr4;
        private bool _isTwoBarNr;
        private bool _isWs4;
        private bool _isWs7;
        private bool _isContraction;
        private bool _isExpansion;
        private double _prevRangeAtrRatio = 1.0;
        private string _regimeLabel = "Normal";

        // ---- Structural Daily Bias -----------------------------------------------------------
        private double _sessionGapPips;
        private int _dailyBias;
        private int _dailyBiasScore;
        private string _dailyBiasNote = "NEUTRAL(0)";

        // ---- Trend state for the current tick ------------------------------------------------
        private bool _trendUp;
        private bool _trendDown;
        private string _trendNote = "off";

        // ---- Execution -----------------------------------------------------------------------
        private readonly HashSet<string> _adoptedLabels = new HashSet<string>();
        private readonly Dictionary<int, double> _initialSlPips = new Dictionary<int, double>();
        private readonly Dictionary<int, string> _closeReasons = new Dictionary<int, string>();
        private readonly HashSet<int> _breakevenApplied = new HashSet<int>();
        private readonly Dictionary<int, DateTime> _lastTimeBeRetry = new Dictionary<int, DateTime>();

        private DateTime _lastTickAt = DateTime.MinValue;
        private DateTime _lastTickTelemetryTime = DateTime.MinValue;
        private DateTime _lastBarHandled = DateTime.MinValue;
        private volatile bool _isStopped;

        // uvicorn closes an idle keep-alive connection after 5 s; retire pooled ones before it does.
        private readonly HttpClient _httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(4) })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Lifecycle

        protected override void OnStart()
        {
            Print($"[ORB-ATV2] Starting '{BotId}' on {SymbolName} ({TimeFrame}) | " +
                  $"trigger {TriggerMode} (anchorOr={AnchorTriggerToOr}, stretchN={StretchLookbackDays}x{StretchMultiplier:F2}, openAtr={OpenAtrTriggerMult:F2}) | " +
                  $"OR {OpeningRangeMinutes}m from {SessionOpenHourWinterUtc:00}:{SessionOpenMinute:00} UTC (winter), " +
                  $"EOD flatten {EodFlattenHourWinterUtc:00}:{EodFlattenMinute:00} UTC | window {MaxEntryWindowMinutes}m | dir {Direction} | " +
                  $"trend {TrendFilterMode} ({MaType}{MaFastLength}/{MaSlowLength}, buf {TrendBufferPips:F1}p) | " +
                  $"regime {ContractionMode} | bias {DailyBiasMode} (gap={GapBiasMode}, seg={EnableSegmentBias}, minScore={BiasMinScore}) | " +
                  $"whipsaw {(WhipsawGuardEnabled ? (WhipsawWindowMinutes > 0 ? $"{WhipsawWindowMinutes:F0}m" : "session") : "off")} | " +
                  $"SL {DailyAtrMultiplier:F2}xATR (min {MinSlPips:F0}p) | " +
                  $"TP {(TakeProfitRMultiple > 0 ? $"{TakeProfitRMultiple:F1}R" : (TakeProfitPips > 0 ? $"{TakeProfitPips:F0}p" : "EOD"))} | " +
                  $"timeBE {(TimeBreakevenMinutes > 0 ? $"{TimeBreakevenMinutes}m@{TimeBreakevenMinR:F2}R" : "off")} | " +
                  $"stall {(StallExitMinutes > 0 ? $"{StallExitMinutes}m<{StallExitMinR:F2}R" : "off")} | " +
                  (FixedLots > 0 ? $"lots fixed {FixedLots:F2}" : $"risk {RiskPerTradePercent:F2}%/trade"));

            foreach (var part in (AdoptedBotIds ?? string.Empty).Split(','))
            {
                string label = part.Trim();
                if (label.Length > 0 && label != BotId) _adoptedLabels.Add(label);
            }
            if (_adoptedLabels.Count > 0)
                Print($"[ORB-ATV2] Adopting positions labelled {string.Join(", ", _adoptedLabels)} as '{BotId}'");

            Positions.Closed += OnPositionClosed;
            _dailyBars = MarketData.GetBars(TimeFrame.Daily);
            SendAccountSync();
            ReconcileClosedDealsFromHistory();
            Evaluate();
            SendLiveTickTelemetry(force: true);
        }

        protected override void OnTick()
        {
            _lastTickAt = Server.Time;
            RollOverSessionIfNeeded(Server.Time);
            EnsureSessionOpenCaptured(Server.Time);
            TryFinalizeOrFromTick();
            TryEnterOnTick();
            Evaluate();
            SendLiveTickTelemetry();
        }

        protected override void OnBarClosed()
        {
            var closed = Bars.Last(1);
            _lastBarHandled = closed.OpenTime;
            _lastTickAt = Server.Time;
            RollOverSessionIfNeeded(closed.OpenTime);
            EnsureSessionOpenCaptured(Server.Time);
            CollectOrBar(closed);
            SendLiveTickTelemetry(force: true);
        }

        protected override void OnStop()
        {
            _isStopped = true;
            Positions.Closed -= OnPositionClosed;
            Print($"[ORB-ATV2] Stopped on {SymbolName}.");
            _httpClient?.Dispose();
        }

        #endregion

        #region Session clock

        private bool IsUsDst(DateTime utc)
        {
            DateTime start = NthSunday(utc.Year, 3, 2).AddHours(7);
            DateTime end = NthSunday(utc.Year, 11, 1).AddHours(6);
            return utc >= start && utc < end;
        }

        private bool IsEuropeDst(DateTime utc)
        {
            DateTime start = LastSunday(utc.Year, 3).AddHours(1);
            DateTime end = LastSunday(utc.Year, 10).AddHours(1);
            return utc >= start && utc < end;
        }

        private int AdjustedHour(DateTime utc, int winterHour)
        {
            if (SessionDstRule == Atv2DstRule.None || winterHour == 0) return winterHour;
            bool isDst = SessionDstRule == Atv2DstRule.US ? IsUsDst(utc) : IsEuropeDst(utc);
            int hour = isDst ? winterHour - 1 : winterHour;
            return hour < 0 ? hour + 24 : hour;
        }

        private static DateTime NthSunday(int year, int month, int n)
        {
            var first = new DateTime(year, month, 1);
            int offset = (7 - (int)first.DayOfWeek) % 7;
            return first.AddDays(offset + (n - 1) * 7);
        }

        private static DateTime LastSunday(int year, int month)
        {
            var last = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            return last.AddDays(-(int)last.DayOfWeek);
        }

        private DateTime SessionOpenUtc(DateTime anyTimeInSession)
        {
            int hour = AdjustedHour(anyTimeInSession, SessionOpenHourWinterUtc);
            return anyTimeInSession.Date.AddHours(hour).AddMinutes(SessionOpenMinute);
        }

        private DateTime OrWindowEndUtc(DateTime sessionOpen) => sessionOpen.AddMinutes(OpeningRangeMinutes);

        private DateTime EodFlattenUtc(DateTime anyTimeInSession)
        {
            int hour = AdjustedHour(anyTimeInSession, EodFlattenHourWinterUtc);
            return anyTimeInSession.Date.AddHours(hour).AddMinutes(EodFlattenMinute);
        }

        private bool HasFreshQuote(DateTime now) => (now - _lastTickAt).TotalSeconds <= MaxQuoteAgeSeconds;

        #endregion

        #region Session rollover & opening range

        private void RollOverSessionIfNeeded(DateTime utc)
        {
            var date = utc.Date;
            // The last bar of a day opens on the previous date (23:45 -> 00:00): never roll backwards.
            if (_sessionDate != DateTime.MinValue && date < _sessionDate) return;
            if (_sessionDate == date) return;

            _sessionDate = date;
            _eodFlattened = false;
            _lastFlattenAttemptAt = DateTime.MinValue;
            _tradesFired = 0;
            _blockedAfterStop = false;
            _sessionOpenPrice = null;
            _sessionGapPips = 0.0;

            _orHigh = double.MinValue;
            _orLow = double.MaxValue;
            _orHadWindow = false;
            _orFinalized = false;
            _orValid = false;
            _orBarCount = 0;

            _brokenHighAt = null;
            _brokenLowAt = null;
            _whipsawLongLogged = false;
            _whipsawShortLogged = false;
            _trendBlockLongLogged = false;
            _trendBlockShortLogged = false;
            _biasBlockLongLogged = false;
            _biasBlockShortLogged = false;
            _regimeBlockLogged = false;
            _farMaLogged = false;
            _atrBandLogged = false;
            _dailyContextLoggedMissing = false;
            _stretchMissingLogged = false;

            RefreshDailyContext();

            if (ShowLogs)
                Print($"[ORB-ATV2] New session {date:yyyy-MM-dd} | {DailyContextDescription()}");
        }

        private string DailyContextDescription()
        {
            string trend = TrendFilterMode == Atv2TrendMode.Off
                ? "trend off"
                : (_maFast.HasValue
                    ? $"MA{MaFastLength}={_maFast.Value:F5}" +
                      (MaSlowLength > 0 && _maSlow.HasValue ? $" MA{MaSlowLength}={_maSlow.Value:F5}" : "")
                    : "MA not ready");
            return $"dailyATR={(_dailyAtrPips > 0 ? _dailyAtrPips.ToString("F1") + "p" : "n/a")} | " +
                   $"stretch={(_dailyStretchPips > 0 ? _dailyStretchPips.ToString("F1") + "p" : "n/a")} | " +
                   $"regime={_regimeLabel} (R/ATR={_prevRangeAtrRatio:F2}) | " +
                   $"swing={_closedSwingTrend} | bias={_dailyBiasNote} | {trend}";
        }

        private void EnsureSessionOpenCaptured(DateTime now)
        {
            if (_sessionDate == DateTime.MinValue || _sessionOpenPrice.HasValue) return;
            DateTime sessionOpen = SessionOpenUtc(_sessionDate);
            if (now < sessionOpen) return;

            double? foundOpen = null;
            for (int i = Bars.Count - 1; i >= 0; i--)
            {
                DateTime t = Bars.OpenTimes[i];
                if (t.Date < _sessionDate) break;
                if (t.Date == _sessionDate && t >= sessionOpen)
                    foundOpen = Bars.OpenPrices[i];
            }

            _sessionOpenPrice = foundOpen.HasValue && foundOpen.Value > 0 ? foundOpen.Value : Symbol.Bid;
            ComputeDailyBias();

            if (ShowLogs)
                Print($"[ORB-ATV2] Session open {_sessionDate:yyyy-MM-dd} @ {_sessionOpenPrice.Value:F5} " +
                      $"| gap {_sessionGapPips:F1}p | bias {_dailyBiasNote}");
        }

        private void CollectOrBar(Bar bar)
        {
            if (_orFinalized) return;
            if (_sessionDate != DateTime.MinValue && bar.OpenTime.Date != _sessionDate) return;

            DateTime open = SessionOpenUtc(bar.OpenTime);
            DateTime end = OrWindowEndUtc(open);

            if (bar.OpenTime < open) return;
            if (bar.OpenTime >= end) { FinalizeOr(); return; }

            _orHadWindow = true;
            _orBarCount++;
            if (bar.High > _orHigh) _orHigh = bar.High;
            if (bar.Low < _orLow) _orLow = bar.Low;
        }

        private void TryFinalizeOrFromTick()
        {
            if (_orFinalized) return;
            if (_sessionDate == DateTime.MinValue) return;
            if (Bars.Count < 2) return;

            DateTime sessionOpen = SessionOpenUtc(Server.Time);
            DateTime end = OrWindowEndUtc(sessionOpen);
            if (Server.Time < end) return;

            var lastClosed = Bars.Last(1);
            if (lastClosed.OpenTime < end) return;

            FinalizeOr();
        }

        private void FinalizeOr()
        {
            if (_orFinalized) return;
            _orFinalized = true;

            if (!_orHadWindow) BackfillOrFromHistory();

            if (!_orHadWindow || _orHigh == double.MinValue || _orLow == double.MaxValue)
            {
                _orValid = false;
                return;
            }

            double widthPips = (_orHigh - _orLow) / Symbol.PipSize;
            _orValid = widthPips >= MinOrWidthPips;

            if (_orValid)
                Print($"[ORB-ATV2] Opening range {_sessionDate:yyyy-MM-dd} [{_orLow:F5} - {_orHigh:F5}] " +
                      $"= {widthPips:F1} pips over {_orBarCount} bars");
            else
                Print($"[ORB-ATV2] Opening range {_sessionDate:yyyy-MM-dd} only {widthPips:F1} pips " +
                      $"(< {MinOrWidthPips:F1}); OR skipped");
        }

        private void BackfillOrFromHistory()
        {
            DateTime open = SessionOpenUtc(_sessionDate);
            DateTime end = OrWindowEndUtc(open);

            for (int i = Bars.Count - 2; i >= 0; i--)
            {
                DateTime t = Bars.OpenTimes[i];
                if (t >= end) continue;
                if (t < open) break;
                _orHadWindow = true;
                _orBarCount++;
                if (Bars.HighPrices[i] > _orHigh) _orHigh = Bars.HighPrices[i];
                if (Bars.LowPrices[i] < _orLow) _orLow = Bars.LowPrices[i];
            }
        }

        #endregion

        #region Daily context (ATR, Stretch, MA, 1-Day Swing, Contraction/Expansion, Daily Bias)

        /// <summary>
        /// Rebuilds every daily indicator strictly from CLOSED daily bars (never the forming bar).
        /// </summary>
        private void RefreshDailyContext()
        {
            _dailyOpens.Clear();
            _dailyHighs.Clear();
            _dailyLows.Clear();
            _dailyCloses.Clear();
            _dailyRanges.Clear();
            _dailyAtrPrice = 0.0;
            _dailyAtrPips = 0.0;
            _dailyStretchPrice = 0.0;
            _dailyStretchPips = 0.0;
            _prevDailyClose = 0.0;
            _maFast = null;
            _maSlow = null;
            _lastSwingHigh = null;
            _lastSwingLow = null;
            _closedSwingTrend = 0;
            _swingTrend = 0;
            _isInsideDay = false;
            _isNr4 = false;
            _isNr7 = false;
            _isIdNr4 = false;
            _isDoji = false;
            _isDojiNr4 = false;
            _isTwoBarNr = false;
            _isWs4 = false;
            _isWs7 = false;
            _isContraction = false;
            _isExpansion = false;
            _prevRangeAtrRatio = 1.0;
            _regimeLabel = "Normal";
            _dailyBias = 0;
            _dailyBiasScore = 0;
            _dailyBiasNote = "NEUTRAL(0)";

            var daily = _dailyBars ?? MarketData.GetBars(TimeFrame.Daily);
            _dailyBars = daily;
            if (daily == null || daily.Count < 2) return;

            var indices = new List<int>();
            for (int i = daily.Count - 2; i >= 0; i--)      // skip the forming bar
            {
                DateTime t = daily.OpenTimes[i];
                if (_sessionDate != DateTime.MinValue && t.Date >= _sessionDate) continue;
                indices.Add(i);
            }
            indices.Reverse();
            if (indices.Count == 0) return;

            foreach (int i in indices)
            {
                double o = daily.OpenPrices[i];
                double h = daily.HighPrices[i];
                double l = daily.LowPrices[i];
                double c = daily.ClosePrices[i];
                _dailyOpens.Add(o);
                _dailyHighs.Add(h);
                _dailyLows.Add(l);
                _dailyCloses.Add(c);
                _dailyRanges.Add(h - l);
            }

            int n = _dailyCloses.Count;
            _prevDailyClose = _dailyCloses[n - 1];

            // Simple average of the last `AtrPeriod` daily true ranges (matches OrbRE2Bot).
            int period = Math.Max(2, AtrPeriod);
            if (n >= period)
            {
                double sum = 0.0;
                int count = 0;
                for (int k = n - period; k < n; k++)
                {
                    if (k <= 0) continue;
                    double h = _dailyHighs[k];
                    double l = _dailyLows[k];
                    double pc = _dailyCloses[k - 1];
                    double tr = Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
                    sum += tr;
                    count++;
                }
                if (count > 0 && Symbol.PipSize > 0)
                {
                    _dailyAtrPrice = sum / count;
                    _dailyAtrPips = _dailyAtrPrice / Symbol.PipSize;
                }
            }

            // Crabel Stretch: average over last N closed days of min(|H-O|, |O-L|).
            int stretchN = Math.Max(2, StretchLookbackDays);
            if (n >= stretchN)
            {
                double stretchSum = 0.0;
                for (int k = n - stretchN; k < n; k++)
                {
                    double upNoise = Math.Abs(_dailyHighs[k] - _dailyOpens[k]);
                    double dnNoise = Math.Abs(_dailyOpens[k] - _dailyLows[k]);
                    stretchSum += Math.Min(upNoise, dnNoise);
                }
                if (Symbol.PipSize > 0)
                {
                    _dailyStretchPrice = stretchSum / stretchN;
                    _dailyStretchPips = _dailyStretchPrice / Symbol.PipSize;
                }
            }

            _maFast = MovingAverage(_dailyCloses, MaFastLength);
            _maSlow = MovingAverage(_dailyCloses, MaSlowLength);

            ComputeOneDaySwing();
            _swingTrend = _closedSwingTrend;
            ComputeRegime();
            ComputeDailyBias();

            if (ShowLogs && !_dailyContextLoggedMissing && _dailyAtrPips <= 0)
            {
                _dailyContextLoggedMissing = true;
                Print($"[ORB-ATV2] Daily context incomplete: {n} closed daily bars, " +
                      $"{period} needed for ATR{AtrPeriod}; entries will be refused until it fills");
            }
        }

        private void ComputeOneDaySwing()
        {
            _lastSwingHigh = null;
            _lastSwingLow = null;
            _closedSwingTrend = 0;

            int n = _dailyCloses.Count;
            if (n < 2) return;

            int dir = _dailyCloses[0] >= _dailyOpens[0] ? 1 : -1;
            double legExtreme = dir > 0 ? _dailyHighs[0] : _dailyLows[0];
            double? swingHigh = null;
            double? swingLow = null;
            int trend = 0;

            for (int i = 1; i < n; i++)
            {
                bool higherHigh = _dailyHighs[i] > _dailyHighs[i - 1];
                bool lowerLow = _dailyLows[i] < _dailyLows[i - 1];
                if (!higherHigh && !lowerLow) continue;     // inside bar

                if (higherHigh && lowerLow)                 // outside bar: order by bar close vs open
                {
                    if (_dailyCloses[i] >= _dailyOpens[i])
                    {
                        ApplySwingStepDown(ref dir, ref legExtreme, ref swingHigh, _dailyLows[i]);
                        ApplySwingStepUp(ref dir, ref legExtreme, ref swingLow, _dailyHighs[i]);
                    }
                    else
                    {
                        ApplySwingStepUp(ref dir, ref legExtreme, ref swingLow, _dailyHighs[i]);
                        ApplySwingStepDown(ref dir, ref legExtreme, ref swingHigh, _dailyLows[i]);
                    }
                }
                else if (higherHigh)
                {
                    ApplySwingStepUp(ref dir, ref legExtreme, ref swingLow, _dailyHighs[i]);
                }
                else
                {
                    ApplySwingStepDown(ref dir, ref legExtreme, ref swingHigh, _dailyLows[i]);
                }

                bool brokeHigh = swingHigh.HasValue && _dailyHighs[i] > swingHigh.Value;
                bool brokeLow = swingLow.HasValue && _dailyLows[i] < swingLow.Value;
                if (brokeHigh && !brokeLow) trend = 1;
                else if (brokeLow && !brokeHigh) trend = -1;
                else if (brokeHigh && brokeLow)
                    trend = _dailyCloses[i] >= _dailyOpens[i] ? 1 : -1;
            }

            _lastSwingHigh = swingHigh;
            _lastSwingLow = swingLow;
            _closedSwingTrend = trend;
        }

        private static void ApplySwingStepUp(ref int dir, ref double legExtreme, ref double? swingLow, double high)
        {
            if (dir < 0)
            {
                swingLow = legExtreme;
                dir = 1;
                legExtreme = high;
            }
            else if (high > legExtreme)
            {
                legExtreme = high;
            }
        }

        private static void ApplySwingStepDown(ref int dir, ref double legExtreme, ref double? swingHigh, double low)
        {
            if (dir > 0)
            {
                swingHigh = legExtreme;
                dir = -1;
                legExtreme = low;
            }
            else if (low < legExtreme)
            {
                legExtreme = low;
            }
        }

        private void ComputeRegime()
        {
            int n = _dailyRanges.Count;
            if (n < 1) return;

            int last = n - 1;
            double lastRange = _dailyRanges[last];

            _isInsideDay = n >= 2 && _dailyHighs[last] < _dailyHighs[last - 1] && _dailyLows[last] > _dailyLows[last - 1];
            _isNr4 = n >= 4 && lastRange < _dailyRanges[last - 1] && lastRange < _dailyRanges[last - 2] && lastRange < _dailyRanges[last - 3];
            _isNr7 = n >= 7 && StrictlySmallest(last, 6);
            _isIdNr4 = _isInsideDay && _isNr4;
            _isDoji = lastRange > 0 && Math.Abs(_dailyCloses[last] - _dailyOpens[last]) <= DojiBodyMaxRatio * lastRange;
            _isDojiNr4 = _isDoji && _isNr4;

            _isTwoBarNr = false;
            if (n >= 21)
            {
                double lastTwo = TwoBarRange(last);
                bool smallest = true;
                for (int k = last - 19; k <= last - 1; k++)
                {
                    if (lastTwo >= TwoBarRange(k)) { smallest = false; break; }
                }
                _isTwoBarNr = smallest;
            }

            _isWs4 = n >= 4 && lastRange > _dailyRanges[last - 1] && lastRange > _dailyRanges[last - 2] && lastRange > _dailyRanges[last - 3];
            _isWs7 = n >= 7 && StrictlyLargest(last, 6);

            _prevRangeAtrRatio = (_dailyAtrPrice > 0) ? lastRange / _dailyAtrPrice : 1.0;

            bool atrContract = !_isWs4 && !_isWs7 && ContractionAtrRatio > 0 && _prevRangeAtrRatio <= ContractionAtrRatio;
            bool atrExpand = !_isNr4 && !_isNr7 && !_isInsideDay && ExpansionAtrRatio > 0 && _prevRangeAtrRatio >= ExpansionAtrRatio;

            _isContraction = _isIdNr4 || _isNr7 || _isTwoBarNr || _isDojiNr4 || _isNr4 || _isInsideDay || atrContract;
            _isExpansion = _isWs7 || _isWs4 || atrExpand;

            if (_isIdNr4) _regimeLabel = "ID/NR4";
            else if (_isNr7) _regimeLabel = "NR7";
            else if (_isTwoBarNr) _regimeLabel = "2BarNR";
            else if (_isDojiNr4) _regimeLabel = "Doji/NR4";
            else if (_isNr4) _regimeLabel = "NR4";
            else if (_isInsideDay) _regimeLabel = "ID";
            else if (_isWs7) _regimeLabel = "WS7";
            else if (_isWs4) _regimeLabel = "WS4";
            else if (atrContract) _regimeLabel = "ATR-Contract";
            else if (atrExpand) _regimeLabel = "ATR-Expand";
            else _regimeLabel = "Normal";
        }

        private bool StrictlySmallest(int last, int lookback)
        {
            double r = _dailyRanges[last];
            for (int offset = 1; offset <= lookback; offset++)
                if (r >= _dailyRanges[last - offset]) return false;
            return true;
        }

        private bool StrictlyLargest(int last, int lookback)
        {
            double r = _dailyRanges[last];
            for (int offset = 1; offset <= lookback; offset++)
                if (r <= _dailyRanges[last - offset]) return false;
            return true;
        }

        private double TwoBarRange(int k) =>
            Math.Max(_dailyHighs[k], _dailyHighs[k - 1]) - Math.Min(_dailyLows[k], _dailyLows[k - 1]);

        private void ComputeDailyBias()
        {
            int n = _dailyCloses.Count;
            int hookScore = 0;
            int reversalScore = 0;
            int gapScore = 0;
            int segScore = 0;
            _sessionGapPips = 0.0;
            var parts = new List<string>();

            if (n >= 2)
            {
                int last = n - 1;
                // Crabel Ch. 34-35: Bear Hook (open < prev low, close > prev close, NR) is strongly bearish;
                // Bull Hook (open > prev high, close < prev close, NR) is moderately bullish.
                if (_dailyOpens[last] < _dailyLows[last - 1] && _dailyCloses[last] > _dailyCloses[last - 1] && _dailyRanges[last] < _dailyRanges[last - 1])
                {
                    hookScore = -2;
                    parts.Add("BearHook");
                }
                else if (_dailyOpens[last] > _dailyHighs[last - 1] && _dailyCloses[last] < _dailyCloses[last - 1] && _dailyRanges[last] < _dailyRanges[last - 1])
                {
                    hookScore = 1;
                    parts.Add("BullHook");
                }

                // Crabel Ch. 1 & 33: Upthrust / Spring reversal (weight ±2 on D-1, ±1 on D-2).
                int rev1 = DetectReversalBar(last);
                if (rev1 != 0)
                {
                    reversalScore = rev1 * 2;
                    parts.Add(rev1 > 0 ? "Spring" : "Upthrust");
                }
                else
                {
                    int rev2 = DetectReversalBar(last - 1);
                    if (rev2 != 0)
                    {
                        reversalScore = rev2;
                        parts.Add(rev2 > 0 ? "Spring(D-2)" : "Upthrust(D-2)");
                    }
                }
            }

            // Crabel Ch. 31-32: Session Gap (Continuation for indices, Fade for gold/bonds, Off for 24/5 FX).
            if (GapBiasMode != Atv2GapBiasMode.Off && _sessionOpenPrice.HasValue && _prevDailyClose > 0 && _dailyAtrPrice > 0)
            {
                double gap = _sessionOpenPrice.Value - _prevDailyClose;
                _sessionGapPips = Symbol.PipSize > 0 ? gap / Symbol.PipSize : 0.0;
                double minGap = GapMinAtrMult * _dailyAtrPrice;
                if (Math.Abs(gap) >= minGap)
                {
                    int mag = Math.Abs(gap) >= 2.0 * minGap ? 2 : 1;
                    int dir = gap > 0 ? 1 : -1;
                    gapScore = GapBiasMode == Atv2GapBiasMode.Continuation ? dir * mag : -dir * mag;
                    parts.Add(GapBiasMode == Atv2GapBiasMode.Continuation
                        ? (gap > 0 ? "GapUpCont" : "GapDnCont")
                        : (gap > 0 ? "GapUpFade" : "GapDnFade"));
                }
            }

            // Crabel Ch. 16 (Inside Day open continuation) & Ch. 29-30 (3-Segment exhaustion).
            if (EnableSegmentBias && n >= 1)
            {
                int last = n - 1;
                if (_isInsideDay && _sessionOpenPrice.HasValue && n >= 2)
                {
                    if (_dailyCloses[last] > _dailyCloses[last - 1] && _sessionOpenPrice.Value > _dailyCloses[last])
                    {
                        segScore = 1;
                        parts.Add("ID++");
                    }
                    else if (_dailyCloses[last] < _dailyCloses[last - 1] && _sessionOpenPrice.Value < _dailyCloses[last])
                    {
                        segScore = -1;
                        parts.Add("ID--");
                    }
                }
                else if (_dailyRanges[last] > 0)
                {
                    int openSeg = Segment3(_dailyOpens[last], _dailyLows[last], _dailyRanges[last]);
                    int closeSeg = Segment3(_dailyCloses[last], _dailyLows[last], _dailyRanges[last]);
                    if (openSeg == 1 && closeSeg == 3)
                    {
                        segScore = -1;
                        parts.Add("Seg1-3OB");
                    }
                    else if (openSeg == 3 && closeSeg == 1)
                    {
                        segScore = 1;
                        parts.Add("Seg3-1OS");
                    }
                }
            }

            _dailyBiasScore = hookScore + reversalScore + gapScore + segScore;
            int minScore = Math.Max(1, BiasMinScore);
            _dailyBias = _dailyBiasScore >= minScore ? 1 : (_dailyBiasScore <= -minScore ? -1 : 0);

            string label = _dailyBias > 0 ? "UP" : (_dailyBias < 0 ? "DOWN" : "NEUTRAL");
            _dailyBiasNote = parts.Count > 0
                ? $"{label}(score={_dailyBiasScore:+0;-0;0}: {string.Join(",", parts)})"
                : $"{label}(0)";
        }

        private int DetectReversalBar(int k)
        {
            if (k < 6 || k >= _dailyCloses.Count) return 0;

            double mid = (_dailyHighs[k] + _dailyLows[k]) / 2.0;
            bool expanding = _dailyRanges[k] > _dailyRanges[k - 1];
            if (!expanding) return 0;

            bool closeBelowTwo = _dailyCloses[k] < _dailyCloses[k - 1] && _dailyCloses[k] < _dailyCloses[k - 2];
            bool closeAboveTwo = _dailyCloses[k] > _dailyCloses[k - 1] && _dailyCloses[k] > _dailyCloses[k - 2];

            for (int p = k - 5; p <= k - 2; p++)
            {
                bool isPivotTop = _dailyHighs[p] > _dailyHighs[p - 1] && _dailyHighs[p] > _dailyHighs[p + 1];
                if (isPivotTop &&
                    _dailyHighs[k] > _dailyHighs[p] &&
                    closeBelowTwo &&
                    _dailyCloses[k] < _dailyHighs[p] &&
                    _dailyCloses[k] < _dailyOpens[k] &&
                    _dailyCloses[k] < mid)
                {
                    return -1;      // Upthrust
                }

                bool isPivotBottom = _dailyLows[p] < _dailyLows[p - 1] && _dailyLows[p] < _dailyLows[p + 1];
                if (isPivotBottom &&
                    _dailyLows[k] < _dailyLows[p] &&
                    closeAboveTwo &&
                    _dailyCloses[k] > _dailyLows[p] &&
                    _dailyCloses[k] > _dailyOpens[k] &&
                    _dailyCloses[k] > mid)
                {
                    return 1;       // Spring
                }
            }
            return 0;
        }

        private static int Segment3(double value, double low, double range)
        {
            double pos = (value - low) / range;
            if (pos < 1.0 / 3.0) return 1;
            if (pos > 2.0 / 3.0) return 3;
            return 2;
        }

        private double? MovingAverage(List<double> values, int length)
        {
            if (values == null || length < 1 || values.Count < length) return null;
            switch (MaType)
            {
                case Atv2MaType.Sma:
                {
                    double sum = 0.0;
                    for (int i = values.Count - length; i < values.Count; i++) sum += values[i];
                    return sum / length;
                }
                case Atv2MaType.Wma:
                {
                    double denom = length * (length + 1) / 2.0;
                    double total = 0.0;
                    int start = values.Count - length;
                    for (int i = 0; i < length; i++) total += (i + 1) * values[start + i];
                    return total / denom;
                }
                default:
                {
                    double alpha = 2.0 / (length + 1.0);
                    double ema = 0.0;
                    for (int i = 0; i < length; i++) ema += values[i];
                    ema /= length;                                   // Pine seeds EMA with SMA
                    for (int i = length; i < values.Count; i++)
                        ema = (values[i] - ema) * alpha + ema;
                    return ema;
                }
            }
        }

        private void RefreshTrend(double price)
        {
            int liveSwing = _closedSwingTrend;
            if (_lastSwingHigh.HasValue && price > _lastSwingHigh.Value) liveSwing = 1;
            else if (_lastSwingLow.HasValue && price < _lastSwingLow.Value) liveSwing = -1;
            _swingTrend = liveSwing;

            if (TrendFilterMode == Atv2TrendMode.Off)
            {
                _trendUp = true;
                _trendDown = true;
                _trendNote = "off";
                return;
            }

            double buffer = TrendBufferPips * Symbol.PipSize;

            if (TrendFilterMode == Atv2TrendMode.PriceVsMa)
            {
                if (!_maFast.HasValue)
                {
                    _trendUp = false;
                    _trendDown = false;
                    _trendNote = $"MA{MaFastLength} not ready";
                    return;
                }
                _trendUp = price > _maFast.Value + buffer;
                _trendDown = price < _maFast.Value - buffer;
                _trendNote = $"price={price:F5} ma{MaFastLength}={_maFast.Value:F5}";
                return;
            }

            if (TrendFilterMode == Atv2TrendMode.MaCross)
            {
                if (!_maFast.HasValue || !_maSlow.HasValue)
                {
                    _trendUp = false;
                    _trendDown = false;
                    _trendNote = $"MA{MaFastLength}/{MaSlowLength} not ready";
                    return;
                }
                _trendUp = _maFast.Value > _maSlow.Value + buffer;
                _trendDown = _maFast.Value < _maSlow.Value - buffer;
                _trendNote = $"fast={_maFast.Value:F5} slow={_maSlow.Value:F5}";
                return;
            }

            if (TrendFilterMode == Atv2TrendMode.OneDaySwing)
            {
                _trendUp = liveSwing > 0;
                _trendDown = liveSwing < 0;
                _trendNote = $"swing={liveSwing} (SH={FmtOpt(_lastSwingHigh)}, SL={FmtOpt(_lastSwingLow)})";
                return;
            }

            // MaAndSwing: both MA direction and Gann 1-Day Swing must agree.
            bool maUp = _maFast.HasValue && price > _maFast.Value + buffer;
            bool maDown = _maFast.HasValue && price < _maFast.Value - buffer;
            _trendUp = maUp && liveSwing > 0;
            _trendDown = maDown && liveSwing < 0;
            _trendNote = _maFast.HasValue
                ? $"price={price:F5} ma{MaFastLength}={_maFast.Value:F5} swing={liveSwing}"
                : $"MA{MaFastLength} not ready swing={liveSwing}";
        }

        private static string FmtOpt(double? value) => value.HasValue ? value.Value.ToString("F5") : "n/a";

        private bool ContractionGateBlocks()
        {
            if (ContractionMode == Atv2ContractionMode.BlockAfterExpansion && _isExpansion)
            {
                if (ShowLogs && !_regimeBlockLogged)
                {
                    _regimeBlockLogged = true;
                    Print($"[ORB-ATV2] Entry blocked — expansion regime {_regimeLabel} (R/ATR={_prevRangeAtrRatio:F2})");
                }
                return true;
            }
            if (ContractionMode == Atv2ContractionMode.RequireContraction && !_isContraction)
            {
                if (ShowLogs && !_regimeBlockLogged)
                {
                    _regimeBlockLogged = true;
                    Print($"[ORB-ATV2] Entry blocked — contraction required, current regime is {_regimeLabel} (R/ATR={_prevRangeAtrRatio:F2})");
                }
                return true;
            }
            return false;
        }

        private double CurrentRegimeRiskMultiplier()
        {
            if (ContractionMode != Atv2ContractionMode.ScaleRiskByRegime) return 1.0;
            if (_isContraction) return ContractionRiskMult;
            if (_isExpansion) return ExpansionRiskMult;
            return 1.0;
        }

        private bool PriceTooFarFromMa(double price)
        {
            if (MaxMaDistanceAtrMult <= 0) return false;
            if (!_maFast.HasValue || _dailyAtrPips <= 0) return false;

            double atrPrice = _dailyAtrPips * Symbol.PipSize;
            if (atrPrice <= 0) return false;

            double distance = Math.Abs(price - _maFast.Value);
            double limit = MaxMaDistanceAtrMult * atrPrice;
            if (distance <= limit) return false;

            if (ShowLogs && !_farMaLogged)
            {
                _farMaLogged = true;
                Print($"[ORB-ATV2] Entry blocked — price {price:F5} is {distance / Symbol.PipSize:F1} pips " +
                      $"from MA{MaFastLength} (> {MaxMaDistanceAtrMult:F2}xATR = {limit / Symbol.PipSize:F1} pips); pullback risk");
            }
            return true;
        }

        private bool DailyAtrOutOfBand()
        {
            if (MinAtrPips <= 0 && MaxAtrPips <= 0) return false;
            if (_dailyAtrPips <= 0) return false;

            if (MinAtrPips > 0 && _dailyAtrPips < MinAtrPips)
            {
                if (ShowLogs && !_atrBandLogged)
                {
                    _atrBandLogged = true;
                    Print($"[ORB-ATV2] Entry blocked — daily ATR {_dailyAtrPips:F1} pips < min {MinAtrPips:F1}");
                }
                return true;
            }
            if (MaxAtrPips > 0 && _dailyAtrPips > MaxAtrPips)
            {
                if (ShowLogs && !_atrBandLogged)
                {
                    _atrBandLogged = true;
                    Print($"[ORB-ATV2] Entry blocked — daily ATR {_dailyAtrPips:F1} pips > max {MaxAtrPips:F1}");
                }
                return true;
            }
            return false;
        }

        private bool RecentBreak(DateTime? at, DateTime now)
        {
            if (!at.HasValue) return false;
            if (WhipsawWindowMinutes <= 0) return true;
            return (now - at.Value).TotalSeconds <= WhipsawWindowMinutes * 60.0;
        }

        #endregion

        #region Tick entry (OR / Crabel Stretch / OpenATR)

        private bool TryComputeTriggers(out double longTrig, out double shortTrig)
        {
            double buf = TickBufferPips * Symbol.PipSize;
            if (TriggerMode == Atv2TriggerMode.OrWindow)
            {
                longTrig = _orHigh + buf;
                shortTrig = _orLow - buf;
                return _orFinalized && _orValid;
            }

            double dist = TriggerMode == Atv2TriggerMode.CrabelStretch
                ? _dailyStretchPrice * StretchMultiplier
                : _dailyAtrPrice * OpenAtrTriggerMult;

            if (dist <= 0)
            {
                longTrig = 0.0;
                shortTrig = 0.0;
                if (ShowLogs && !_stretchMissingLogged && TriggerMode == Atv2TriggerMode.CrabelStretch)
                {
                    _stretchMissingLogged = true;
                    Print($"[ORB-ATV2] Entry refused — Stretch({StretchLookbackDays}) not available yet");
                }
                return false;
            }

            if (AnchorTriggerToOr)
            {
                if (!_orFinalized || !_orValid)
                {
                    longTrig = 0.0;
                    shortTrig = 0.0;
                    return false;
                }
                longTrig = _orHigh + dist + buf;
                shortTrig = _orLow - dist - buf;
                return true;
            }

            if (!_sessionOpenPrice.HasValue)
            {
                longTrig = 0.0;
                shortTrig = 0.0;
                return false;
            }
            longTrig = _sessionOpenPrice.Value + dist + buf;
            shortTrig = _sessionOpenPrice.Value - dist - buf;
            return true;
        }

        private void TryEnterOnTick()
        {
            if (!EnableTrading || _isStopped) return;
            if (_eodFlattened) return;
            if (_sessionDate == DateTime.MinValue) return;
            if (!HasFreshQuote(Server.Time)) return;

            var now = Server.Time;
            if (now >= EodFlattenUtc(now)) return;

            DateTime sessionOpen = SessionOpenUtc(now);
            bool usesOrWindow = TriggerMode == Atv2TriggerMode.OrWindow || AnchorTriggerToOr;
            if (usesOrWindow)
            {
                if (!_orFinalized || !_orValid) return;
                DateTime orEnd = OrWindowEndUtc(sessionOpen);
                if (now < orEnd) return;
                if (EntryDelayMinutes > 0 && now < orEnd.AddMinutes(EntryDelayMinutes)) return;
            }
            else
            {
                if (now < sessionOpen) return;
                EnsureSessionOpenCaptured(now);
                if (EntryDelayMinutes > 0 && now < sessionOpen.AddMinutes(EntryDelayMinutes)) return;
            }

            if (MaxEntryWindowMinutes > 0 && (now - sessionOpen).TotalMinutes > MaxEntryWindowMinutes) return;
            if (_tradesFired >= MaxTradesPerSession) return;
            if (_blockedAfterStop && !AllowReentryAfterSl) return;
            if (MyPositions().Length > 0) return;

            if (!TryComputeTriggers(out double longTrig, out double shortTrig)) return;

            double price = Symbol.Bid;
            bool brokeLong = price >= longTrig;
            bool brokeShort = price <= shortTrig;
            if (!brokeLong && !brokeShort) return;

            // Record the break BEFORE any gate (Crabel ORBP Nullification / whipsaw guard).
            bool whipsawLong = RecentBreak(_brokenLowAt, now);
            bool whipsawShort = RecentBreak(_brokenHighAt, now);
            if (brokeLong) _brokenHighAt = now;
            if (brokeShort) _brokenLowAt = now;

            RefreshTrend(price);

            // Gate 1: daily ATR must exist.
            if (_dailyAtrPips <= 0)
            {
                if (ShowLogs && !_dailyContextLoggedMissing)
                {
                    _dailyContextLoggedMissing = true;
                    Print($"[ORB-ATV2] Entry refused — daily ATR{AtrPeriod} not available yet");
                }
                return;
            }

            // Gate 2: Contraction / Expansion regime filter.
            if (ContractionGateBlocks()) return;

            // Gate 3: Anti-extension from fast MA.
            if (PriceTooFarFromMa(price)) return;

            // Gate 4: Daily ATR band.
            if (DailyAtrOutOfBand()) return;

            // Gate 5: Crabel Diagram B Daily Bias matrix.
            bool biasAllowsLong = DailyBiasMode == Atv2DailyBiasMode.Off
                || (DailyBiasMode == Atv2DailyBiasMode.StrictAlign ? _dailyBias > 0 : _dailyBias >= 0);
            bool biasAllowsShort = DailyBiasMode == Atv2DailyBiasMode.Off
                || (DailyBiasMode == Atv2DailyBiasMode.StrictAlign ? _dailyBias < 0 : _dailyBias <= 0);

            bool allowLong = Direction != Atv2Direction.ShortOnly;
            bool allowShort = Direction != Atv2Direction.LongOnly;
            bool blockLong = WhipsawGuardEnabled && whipsawLong;
            bool blockShort = WhipsawGuardEnabled && whipsawShort;

            if (brokeLong && allowLong && !blockLong)
            {
                if (_trendUp && biasAllowsLong) { TryOpen(TradeType.Buy, longTrig); return; }
                if (!_trendUp && !_trendBlockLongLogged)
                {
                    _trendBlockLongLogged = true;
                    Print($"[ORB-ATV2] LONG blocked — price {price:F5} broke {longTrig:F5} " +
                          $"but the trend filter refuses ({_trendNote})");
                }
                else if (_trendUp && !biasAllowsLong && !_biasBlockLongLogged)
                {
                    _biasBlockLongLogged = true;
                    Print($"[ORB-ATV2] LONG blocked — Diagram B bias refuses ({_dailyBiasNote}, mode={DailyBiasMode})");
                }
            }

            if (brokeShort && allowShort && !blockShort)
            {
                if (_trendDown && biasAllowsShort) { TryOpen(TradeType.Sell, shortTrig); return; }
                if (!_trendDown && !_trendBlockShortLogged)
                {
                    _trendBlockShortLogged = true;
                    Print($"[ORB-ATV2] SHORT blocked — price {price:F5} broke {shortTrig:F5} " +
                          $"but the trend filter refuses ({_trendNote})");
                }
                else if (_trendDown && !biasAllowsShort && !_biasBlockShortLogged)
                {
                    _biasBlockShortLogged = true;
                    Print($"[ORB-ATV2] SHORT blocked — Diagram B bias refuses ({_dailyBiasNote}, mode={DailyBiasMode})");
                }
            }

            if (brokeLong && blockLong && !_whipsawLongLogged)
            {
                _whipsawLongLogged = true;
                Print($"[ORB-ATV2] LONG blocked — whipsaw/ORBP nullification: short side pierced at " +
                      $"{_brokenLowAt:HH:mm:ss} (price {price:F5} broke {longTrig:F5})");
            }
            if (brokeShort && blockShort && !_whipsawShortLogged)
            {
                _whipsawShortLogged = true;
                Print($"[ORB-ATV2] SHORT blocked — whipsaw/ORBP nullification: long side pierced at " +
                      $"{_brokenHighAt:HH:mm:ss} (price {price:F5} broke {shortTrig:F5})");
            }
        }

        #endregion

        #region Entries

        private void TryOpen(TradeType side, double triggerLevel)
        {
            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spreadPips > MaxSpreadPips)
            {
                if (ShowLogs) Print($"[ORB-ATV2] Spread {spreadPips:F1} pips > {MaxSpreadPips:F1}; signal skipped");
                return;
            }

            double rawSlPips = _dailyAtrPips > 0
                ? _dailyAtrPips * DailyAtrMultiplier
                : DefaultSlPips;
            double slPips = Math.Max(rawSlPips, MinSlPips);
            if (slPips <= 0)
            {
                Print($"[ORB-ATV2] {side} refused: stop distance is not positive ({slPips:F1} pips)");
                return;
            }

            double regimeRiskMult = CurrentRegimeRiskMultiplier();
            double volume = VolumeForRisk(slPips, regimeRiskMult, out double dollarRisk, out string refusal);
            if (volume <= 0)
            {
                Print($"[ORB-ATV2] {side} refused: {refusal}");
                return;
            }

            double? tpPips = TakeProfitRMultiple > 0
                ? slPips * TakeProfitRMultiple
                : (TakeProfitPips > 0 ? TakeProfitPips : (double?)null);
            string comment = side == TradeType.Buy
                ? $"{LongTag} {_sessionDate:yyyy-MM-dd}"
                : $"{ShortTag} {_sessionDate:yyyy-MM-dd}";

            var result = ExecuteMarketOrder(side, SymbolName, volume, BotId, slPips, tpPips, comment);
            if (result != null && result.IsSuccessful && result.Position != null)
            {
                _tradesFired++;
                _initialSlPips[result.Position.Id] = slPips;
                Print($"[ORB-ATV2] Opened #{result.Position.Id} {side} {volume / Symbol.LotSize:F2} lots " +
                      $"{SymbolName} @ {result.Position.EntryPrice} | trigger {triggerLevel:F5} ({TriggerMode}) | " +
                      $"stop {slPips:F1} pips ({(rawSlPips < slPips ? $"clamped from {rawSlPips:F1}" : $"{DailyAtrMultiplier:F2}xATR")}) " +
                      (tpPips.HasValue ? $"| tp {tpPips.Value:F1} pips " : "| tp EOD ") +
                      $"| risk ${dollarRisk:F2} (mult {regimeRiskMult:F2}x) | spread {spreadPips:F1}p | " +
                      $"regime {_regimeLabel} | bias {_dailyBiasNote} | trend {_trendNote}");

                ReportPositionOpen(result.Position, slPips, tpPips, regimeRiskMult,
                    $"ORB ATR_Trend_v2 {TriggerMode} ({TrendFilterMode}, {_regimeLabel}, {_dailyBiasNote})");
            }
            else
            {
                Print($"[ORB-ATV2] {side} order failed: {(result != null ? result.Error.ToString() : "no result")}");
            }
        }

        private double VolumeForRisk(double slPips, double riskMult, out double dollarRisk, out string refusal)
        {
            refusal = null;
            dollarRisk = 0.0;

            if (riskMult <= 0.0)
            {
                refusal = $"regime risk multiplier is not positive ({riskMult:F2})";
                return 0.0;
            }

            double perUnitRisk = slPips * Symbol.PipValue;
            if (perUnitRisk <= 0)
            {
                refusal = "pip value is not positive";
                return 0.0;
            }

            double maxUnits = Symbol.NormalizeVolumeInUnits(MaxAllowedLots * Symbol.LotSize, RoundingMode.Down);

            if (FixedLots > 0)
            {
                double scaledLots = FixedLots * riskMult;
                double fixedUnits = Symbol.NormalizeVolumeInUnits(scaledLots * Symbol.LotSize, RoundingMode.Down);
                fixedUnits = Math.Min(fixedUnits, maxUnits);
                if (fixedUnits < Symbol.VolumeInUnitsMin)
                {
                    refusal = $"fixed lots ({scaledLots:F2}) is below broker minimum ({Symbol.VolumeInUnitsMin / Symbol.LotSize:F2})";
                    return 0.0;
                }
                if (fixedUnits > Symbol.VolumeInUnitsMax)
                    fixedUnits = Symbol.NormalizeVolumeInUnits(Symbol.VolumeInUnitsMax, RoundingMode.Down);

                dollarRisk = fixedUnits * perUnitRisk;
                if (MaxDollarRiskPerTrade > 0 && dollarRisk > MaxDollarRiskPerTrade * 1.05)
                {
                    refusal = $"order dollar risk ${dollarRisk:F2} exceeds MaxDollarRisk ${MaxDollarRiskPerTrade:F2}";
                    return 0.0;
                }
                return fixedUnits;
            }

            double riskAmount = Account.Balance * (RiskPerTradePercent / 100.0) * riskMult;
            double units = Symbol.NormalizeVolumeInUnits(riskAmount / perUnitRisk, RoundingMode.Down);
            units = Math.Min(units, maxUnits);

            if (units < Symbol.VolumeInUnitsMin)
            {
                double minLotRisk = Symbol.VolumeInUnitsMin * perUnitRisk;
                if (MaxDollarRiskPerTrade > 0 && minLotRisk > MaxDollarRiskPerTrade)
                {
                    refusal = $"minimum lot ({Symbol.VolumeInUnitsMin / Symbol.LotSize:F2}) at a {slPips:F1}-pip " +
                              $"stop risks ${minLotRisk:F2} > Max Dollar Risk ${MaxDollarRiskPerTrade:F2}";
                    return 0.0;
                }
                units = Symbol.VolumeInUnitsMin;
            }

            dollarRisk = units * perUnitRisk;
            if (MaxDollarRiskPerTrade > 0 && dollarRisk > MaxDollarRiskPerTrade * 1.05)
            {
                refusal = $"order dollar risk ${dollarRisk:F2} exceeds MaxDollarRisk ${MaxDollarRiskPerTrade:F2}";
                return 0.0;
            }
            return units;
        }

        #endregion

        #region Exits

        private Position[] MyPositions()
        {
            var mine = Positions.FindAll(BotId, SymbolName).ToList();
            foreach (var label in _adoptedLabels)
            {
                foreach (var p in Positions.FindAll(label, SymbolName))
                    if (!mine.Any(x => x.Id == p.Id)) mine.Add(p);
            }
            return mine.ToArray();
        }

        private bool ManagesLabel(string label) =>
            label == BotId || (!string.IsNullOrEmpty(label) && _adoptedLabels.Contains(label));

        private void Evaluate()
        {
            if (_isStopped || !EnableTrading) return;
            try
            {
                var now = Server.Time;
                // EOD flatten runs BEFORE the fresh-quote check and retries until flat.
                if (_sessionDate != DateTime.MinValue && !_eodFlattened && now >= EodFlattenUtc(now))
                {
                    var open = MyPositions();
                    if (open.Length == 0)
                    {
                        _eodFlattened = true;
                    }
                    else if ((now - _lastFlattenAttemptAt).TotalSeconds >= FlattenRetrySeconds)
                    {
                        _lastFlattenAttemptAt = now;
                        FlattenAll("End of session");
                        if (MyPositions().Length == 0) _eodFlattened = true;
                    }
                }

                if (!HasFreshQuote(now)) return;

                ManageStallExit(now);
                ManageTimeBreakeven(now);
                ManageBreakeven();
                ManageTrailingStop();
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB-ATV2] Evaluate error: {ex.Message}");
            }
        }

        private void FlattenAll(string reason)
        {
            foreach (var position in MyPositions())
            {
                var result = CloseWithReason(position, reason);
                if (result == null || !result.IsSuccessful)
                    Print($"[ORB-ATV2] Could not flatten #{position.Id}: " +
                          $"{(result != null ? result.Error.ToString() : "no result")}");
            }
        }

        private TradeResult CloseWithReason(Position position, string reason)
        {
            _closeReasons[position.Id] = reason;
            return ClosePosition(position);
        }

        private bool EnsureInitialSlPips(Position pos, out double initialSlPips)
        {
            if (_initialSlPips.TryGetValue(pos.Id, out initialSlPips) && initialSlPips > 0)
                return true;
            if (pos.StopLoss.HasValue)
            {
                initialSlPips = Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize;
                _initialSlPips[pos.Id] = initialSlPips;
                return initialSlPips > 0;
            }
            initialSlPips = 0.0;
            return false;
        }

        private void ManageStallExit(DateTime now)
        {
            if (StallExitMinutes <= 0) return;

            foreach (var pos in MyPositions())
            {
                if (!EnsureInitialSlPips(pos, out double initialSlPips)) continue;
                double heldMinutes = (now.ToUniversalTime() - pos.EntryTime.ToUniversalTime()).TotalMinutes;
                if (heldMinutes < StallExitMinutes) continue;

                double currentR = pos.Pips / initialSlPips;
                if (currentR >= StallExitMinR) continue;

                string reason = $"Stall exit ({heldMinutes:F0}m, {currentR:F2}R < {StallExitMinR:F2}R)";
                var res = CloseWithReason(pos, reason);
                if (res != null && res.IsSuccessful)
                    Print($"[ORB-ATV2] Stall Exit closed #{pos.Id} {pos.TradeType}: {reason}");
                else
                    Print($"[ORB-ATV2] Stall Exit failed on #{pos.Id}: {res?.Error}");
            }
        }

        private void ManageTimeBreakeven(DateTime now)
        {
            if (TimeBreakevenMinutes <= 0) return;

            foreach (var pos in MyPositions())
            {
                if (_breakevenApplied.Contains(pos.Id)) continue;
                if (!EnsureInitialSlPips(pos, out double initialSlPips)) continue;

                double heldMinutes = (now.ToUniversalTime() - pos.EntryTime.ToUniversalTime()).TotalMinutes;
                if (heldMinutes < TimeBreakevenMinutes) continue;

                double currentR = pos.Pips / initialSlPips;
                if (currentR < TimeBreakevenMinR) continue;

                if (_lastTimeBeRetry.TryGetValue(pos.Id, out DateTime lastRetry) &&
                    (now - lastRetry).TotalSeconds < FlattenRetrySeconds)
                    continue;

                double beSlPrice = pos.TradeType == TradeType.Buy
                    ? pos.EntryPrice + BreakevenOffsetPips * Symbol.PipSize
                    : pos.EntryPrice - BreakevenOffsetPips * Symbol.PipSize;
                beSlPrice = Math.Round(beSlPrice, Symbol.Digits);

                bool shouldMove = pos.TradeType == TradeType.Buy
                    ? (pos.StopLoss == null || beSlPrice > pos.StopLoss.Value)
                    : (pos.StopLoss == null || beSlPrice < pos.StopLoss.Value);
                if (!shouldMove)
                {
                    _breakevenApplied.Add(pos.Id);
                    continue;
                }

                double currentPrice = pos.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
                double minDist = MinStopDistancePrice(currentPrice);
                bool validSide = pos.TradeType == TradeType.Buy
                    ? currentPrice >= beSlPrice + minDist
                    : currentPrice <= beSlPrice - minDist;
                if (!validSide) continue;

                _lastTimeBeRetry[pos.Id] = now;
                var res = pos.ModifyStopLossPrice(beSlPrice);
                if (res != null && res.IsSuccessful)
                {
                    _breakevenApplied.Add(pos.Id);
                    Print($"[ORB-ATV2] Time Breakeven applied on #{pos.Id} {pos.TradeType} after {heldMinutes:F0}m " +
                          $"({currentR:F2}R) | SL moved to {beSlPrice:F5}");
                    SendLiveTickTelemetry(force: true);
                }
                else
                {
                    Print($"[ORB-ATV2] Time Breakeven rejected on #{pos.Id}: {res?.Error}");
                }
            }
        }

        private void ManageBreakeven()
        {
            if (BreakevenTriggerR <= 0) return;

            foreach (var pos in MyPositions())
            {
                if (_breakevenApplied.Contains(pos.Id)) continue;
                if (!EnsureInitialSlPips(pos, out double initialSlPips)) continue;

                double profitPips = pos.Pips;
                double triggerPips = initialSlPips * BreakevenTriggerR;
                if (profitPips < triggerPips) continue;

                double beSlPrice = pos.TradeType == TradeType.Buy
                    ? pos.EntryPrice + BreakevenOffsetPips * Symbol.PipSize
                    : pos.EntryPrice - BreakevenOffsetPips * Symbol.PipSize;

                bool shouldMove = pos.TradeType == TradeType.Buy
                    ? (pos.StopLoss == null || beSlPrice > pos.StopLoss.Value)
                    : (pos.StopLoss == null || beSlPrice < pos.StopLoss.Value);

                if (!shouldMove)
                {
                    _breakevenApplied.Add(pos.Id);
                    continue;
                }

                var res = pos.ModifyStopLossPrice(beSlPrice);
                if (res != null && res.IsSuccessful)
                {
                    _breakevenApplied.Add(pos.Id);
                    Print($"[ORB-ATV2] Breakeven applied on #{pos.Id} {pos.TradeType} | SL moved to {beSlPrice:F5} " +
                          $"(+{BreakevenOffsetPips:F1} pips past entry)");
                    SendLiveTickTelemetry(force: true);

                    if (PartialCloseRatio > 0 && PartialCloseRatio < 1.0)
                    {
                        if (pos.VolumeInUnits <= Symbol.VolumeInUnitsMin)
                        {
                            if (ShowLogs)
                                Print($"[ORB-ATV2] Partial close skipped on #{pos.Id}: volume is at the broker minimum");
                        }
                        else
                        {
                            double volumeToClose = Symbol.NormalizeVolumeInUnits(pos.VolumeInUnits * PartialCloseRatio, RoundingMode.Down);
                            double remainingVolume = pos.VolumeInUnits - volumeToClose;
                            if (volumeToClose >= Symbol.VolumeInUnitsMin && remainingVolume >= Symbol.VolumeInUnitsMin)
                            {
                                double pnlBeforePartial = pos.NetProfit;
                                var partialRes = pos.ModifyVolume(remainingVolume);
                                if (partialRes != null && partialRes.IsSuccessful)
                                {
                                    double realizedPnl = pnlBeforePartial - pos.NetProfit;
                                    try
                                    {
                                        var partialHist = History.LastOrDefault(h => h.PositionId == pos.Id);
                                        if (partialHist != null) realizedPnl = partialHist.NetProfit;
                                    }
                                    catch { }

                                    Print($"[ORB-ATV2] Partial Close on #{pos.Id}: closed {volumeToClose / Symbol.LotSize:F2} lots " +
                                          $"({(PartialCloseRatio * 100):F0}%), remaining {remainingVolume / Symbol.LotSize:F2} lots");
                                    ReportPartialClose(pos, volumeToClose / Symbol.LotSize, remainingVolume / Symbol.LotSize,
                                        realizedPnl, "Partial close at Breakeven");
                                }
                                else
                                {
                                    Print($"[ORB-ATV2] Partial Close failed on #{pos.Id}: {partialRes?.Error}");
                                }
                            }
                        }
                    }
                }
            }
        }

        private void ManageTrailingStop()
        {
            if (TrailTriggerR <= 0 || TrailDistanceR <= 0) return;

            foreach (var pos in MyPositions())
            {
                if (!EnsureInitialSlPips(pos, out double initialSlPips)) continue;

                double profitPips = pos.Pips;
                double triggerPips = initialSlPips * TrailTriggerR;
                if (profitPips < triggerPips) continue;

                double trailDistancePips = initialSlPips * TrailDistanceR;
                double currentPrice = pos.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
                double minStopDistance = MinStopDistancePrice(currentPrice);
                double newSlPrice = pos.TradeType == TradeType.Buy
                    ? currentPrice - Math.Max(trailDistancePips * Symbol.PipSize, minStopDistance)
                    : currentPrice + Math.Max(trailDistancePips * Symbol.PipSize, minStopDistance);
                newSlPrice = Math.Round(newSlPrice, Symbol.Digits);

                bool shouldMove = pos.TradeType == TradeType.Buy
                    ? (pos.StopLoss == null || newSlPrice > pos.StopLoss.Value + Symbol.PipSize)
                    : (pos.StopLoss == null || newSlPrice < pos.StopLoss.Value - Symbol.PipSize);

                if (!shouldMove) continue;

                var res = pos.ModifyStopLossPrice(newSlPrice);
                if (res == null || !res.IsSuccessful)
                {
                    double retryPrice = Math.Round(
                        pos.TradeType == TradeType.Buy
                            ? newSlPrice - Symbol.TickSize
                            : newSlPrice + Symbol.TickSize,
                        Symbol.Digits);
                    res = pos.ModifyStopLossPrice(retryPrice);
                    if (res != null && res.IsSuccessful) newSlPrice = retryPrice;
                }

                if (res != null && res.IsSuccessful)
                {
                    Print($"[ORB-ATV2] Trailing Stop updated on #{pos.Id} {pos.TradeType} | SL moved to {newSlPrice:F5} " +
                          $"(price {currentPrice:F5}, trail {trailDistancePips:F1} pips)");
                    SendLiveTickTelemetry(force: true);
                }
                else
                {
                    Print($"[ORB-ATV2] Trailing Stop rejected on #{pos.Id}: {res?.Error}");
                }
            }
        }

        private double MinStopDistancePrice(double referencePrice)
        {
            double raw = Symbol.MinStopLossDistance;
            if (raw <= 0) return Symbol.TickSize;
            double price = Symbol.MinDistanceType == SymbolMinDistanceType.Percentage
                ? referencePrice * raw / 100.0
                : raw * Symbol.PipSize;
            return Math.Max(Symbol.TickSize, price);
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            BeginInvokeOnMainThread(() =>
            {
                try
                {
                    var position = args.Position;
                    if (position == null || position.SymbolName != SymbolName) return;
                    if (!ManagesLabel(position.Label)) return;

                    double exitPrice = position.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
                    if (args.Reason == PositionCloseReason.TakeProfit && position.TakeProfit.HasValue)
                        exitPrice = position.TakeProfit.Value;
                    else if (args.Reason == PositionCloseReason.StopLoss && position.StopLoss.HasValue)
                        exitPrice = position.StopLoss.Value;
                    double? bookedExit = FinalClosingPrice(position);
                    if (bookedExit.HasValue) exitPrice = bookedExit.Value;

                    bool hasBotReason = _closeReasons.TryGetValue(position.Id, out string botReason);
                    _closeReasons.Remove(position.Id);
                    double initialSl = _initialSlPips.TryGetValue(position.Id, out double sl) ? sl : 0.0;
                    _initialSlPips.Remove(position.Id);
                    _breakevenApplied.Remove(position.Id);
                    _lastTimeBeRetry.Remove(position.Id);

                    string reason;
                    if (args.Reason == PositionCloseReason.StopLoss)
                        reason = $"Stop loss ({initialSl:F1} pips)";
                    else if (args.Reason == PositionCloseReason.TakeProfit)
                    {
                        double tpDisplay = (position.TakeProfit.HasValue && position.EntryPrice > 0)
                            ? Math.Abs(position.TakeProfit.Value - position.EntryPrice) / Symbol.PipSize
                            : 0.0;
                        reason = $"Take profit ({tpDisplay:F1} pips)";
                    }
                    else if (args.Reason == PositionCloseReason.Closed)
                        reason = hasBotReason ? botReason : "Closed outside the bot";
                    else
                        reason = args.Reason.ToString();

                    if (args.Reason == PositionCloseReason.StopLoss) _blockedAfterStop = true;

                    Print($"[ORB-ATV2] Closed #{position.Id} {position.TradeType} {position.Comment}: {reason}, " +
                          $"net {position.NetProfit:F2}");
                    ReportPositionClosed(position, position.NetProfit, reason, exitPrice, position.Pips, initialSl);
                    SendLiveTickTelemetry(force: true);
                }
                catch (Exception ex)
                {
                    if (ShowLogs) Print($"[ORB-ATV2] OnPositionClosed error: {ex.Message}");
                }
            });
        }

        private double? FinalClosingPrice(Position position)
        {
            try
            {
                var cutoff = Server.Time.AddSeconds(-60);
                double tolerance = Symbol.VolumeInUnitsMin / 2.0;
                var deal = History
                    .Where(h => h.PositionId == position.Id
                                && h.ClosingTime >= cutoff
                                && Math.Abs(h.VolumeInUnits - position.VolumeInUnits) <= tolerance)
                    .OrderByDescending(h => h.ClosingTime)
                    .FirstOrDefault();
                if (deal != null && deal.ClosingPrice > 0) return deal.ClosingPrice;
            }
            catch { }
            return null;
        }

        #endregion

        #region Portfolio reporting

        private void ReconcileClosedDealsFromHistory()
        {
            if (ReconcileClosedHours <= 0) return;
            if (RunningMode != RunningMode.RealTime) return;

            try
            {
                var openIds = new HashSet<int>();
                foreach (var p in MyPositions()) openIds.Add(p.Id);

                var since = Server.Time.ToUniversalTime().AddHours(-ReconcileClosedHours);
                var seen = new HashSet<int>();
                int sent = 0;

                foreach (var deal in History)
                {
                    if (!string.Equals(deal.SymbolName, SymbolName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (deal.ClosingTime.ToUniversalTime() < since) continue;
                    if (!ManagesLabel(deal.Label)) continue;
                    if (openIds.Contains(deal.PositionId)) continue;
                    if (!seen.Add(deal.PositionId)) continue;
                    SendCloseReportForDeal(deal);
                    sent++;
                }

                if (sent > 0)
                    Print("[ORB-ATV2] Reconcile|sent={0}|window_h={1}", sent, ReconcileClosedHours);
            }
            catch (Exception ex)
            {
                Print("[ORB-ATV2] Reconcile|error|{0}", OneLine(ex.Message));
            }
        }

        private void SendCloseReportForDeal(HistoricalTrade deal)
        {
            try
            {
                string owner = string.IsNullOrEmpty(deal.Label) ? BotId : deal.Label;
                double pips = (deal.ClosingPrice - deal.EntryPrice) / Symbol.PipSize;
                if (deal.TradeType == TradeType.Sell) pips = -pips;

                var report = new
                {
                    ctrader_id = deal.PositionId,
                    bot_id = owner,
                    action = "close",
                    symbol = deal.SymbolName,
                    side = deal.TradeType.ToString(),
                    volume = deal.VolumeInUnits / Symbol.LotSize,
                    entry_price = deal.EntryPrice,
                    exit_price = deal.ClosingPrice,
                    sl_price = (double?)null,
                    tp_price = (double?)null,
                    sl_pips = 0.0,
                    pnl = Math.Round(deal.NetProfit, 2),
                    pips = Math.Round(pips, 1),
                    reason = "Reconciled from broker history (bot was down at close)",
                    entry_time = deal.EntryTime.ToUniversalTime().ToString("o"),
                    exit_time = deal.ClosingTime.ToUniversalTime().ToString("o"),
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    account_balance = Account.Balance,
                    account_equity = Account.Equity
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null)
                        Print("[ORB-ATV2] Reconcile|failed|pos={0}|{1}", deal.PositionId, error);
                });
            }
            catch (Exception ex)
            {
                Print("[ORB-ATV2] Reconcile|payload_error|pos={0}|{1}", deal.PositionId, OneLine(ex.Message));
            }
        }

        private static string OneLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Replace("\r", " ").Replace("\n", " ");
        }

        private string ReportUrl() => !string.IsNullOrWhiteSpace(AiReportUrl)
            ? AiReportUrl.Trim()
            : ApiUrl.Replace("/trade", "/portfolio/report");

        private void SendAccountSync()
        {
            if (RunningMode != RunningMode.RealTime) return;
            try
            {
                var report = new
                {
                    bot_id = BotId,
                    action = "sync",
                    symbol = SymbolName,
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    account_balance = Account.Balance,
                    account_equity = Account.Equity
                };
                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () => await PostReportAsync(url, json));
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB-ATV2] Account sync failed: {ex.Message}");
            }
        }

        private void ReportPositionOpen(Position position, double slPips, double? tpPips, double regimeRiskMult, string reason)
        {
            if (RunningMode != RunningMode.RealTime) return;
            try
            {
                double orWidthPips = (_orHigh > double.MinValue && _orLow < double.MaxValue && Symbol.PipSize > 0)
                    ? Math.Round((_orHigh - _orLow) / Symbol.PipSize, 1)
                    : 0.0;

                var report = new
                {
                    ctrader_id = position.Id,
                    bot_id = BotId,
                    action = "open",
                    symbol = position.SymbolName,
                    side = position.TradeType.ToString(),
                    volume = position.VolumeInUnits / Symbol.LotSize,
                    entry_price = position.EntryPrice,
                    sl_price = position.StopLoss,
                    tp_price = position.TakeProfit,
                    sl_pips = Math.Round(slPips, 1),
                    tp_pips = tpPips.HasValue ? Math.Round(tpPips.Value, 1) : 0.0,
                    reason = reason,
                    entry_indicators = JsonSerializer.Serialize(new
                    {
                        trigger_mode = TriggerMode.ToString(),
                        or_high = _orHigh > double.MinValue ? Math.Round(_orHigh, Symbol.Digits) : 0.0,
                        or_low = _orLow < double.MaxValue ? Math.Round(_orLow, Symbol.Digits) : 0.0,
                        or_width_pips = orWidthPips,
                        tick_buffer_pips = TickBufferPips,
                        stretch_pips = Math.Round(_dailyStretchPips, 1),
                        trend_mode = TrendFilterMode.ToString(),
                        trend_up = _trendUp,
                        trend_down = _trendDown,
                        trend_note = _trendNote,
                        swing_trend = _swingTrend,
                        ma_fast = _maFast.HasValue ? Math.Round(_maFast.Value, Symbol.Digits) : (double?)null,
                        ma_slow = _maSlow.HasValue ? Math.Round(_maSlow.Value, Symbol.Digits) : (double?)null,
                        daily_atr_pips = Math.Round(_dailyAtrPips, 1),
                        regime = _regimeLabel,
                        prev_range_atr_ratio = Math.Round(_prevRangeAtrRatio, 2),
                        is_contraction = _isContraction,
                        is_expansion = _isExpansion,
                        daily_bias = _dailyBias,
                        daily_bias_score = _dailyBiasScore,
                        daily_bias_note = _dailyBiasNote,
                        session_gap_pips = Math.Round(_sessionGapPips, 1),
                        regime_risk_mult = Math.Round(regimeRiskMult, 2),
                        whipsaw_guard = WhipsawGuardEnabled,
                        whipsaw_window_minutes = WhipsawWindowMinutes,
                        spread = Math.Round((Symbol.Ask - Symbol.Bid) / Symbol.PipSize, 1)
                    }),
                    entry_time = position.EntryTime.ToUniversalTime().ToString("o"),
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    account_balance = Account.Balance,
                    account_equity = Account.Equity
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null) Print($"[ORB-ATV2] Failed to report open #{position.Id}: {error}");
                });
                SendLiveTickTelemetry(force: true);
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB-ATV2] ReportPositionOpen error: {ex.Message}");
            }
        }

        private void ReportPositionClosed(Position position, double pnl, string reason, double exitPrice,
                                          double pips, double initialSlPips)
        {
            if (RunningMode != RunningMode.RealTime) return;
            try
            {
                string owner = string.IsNullOrEmpty(position.Label) ? BotId : position.Label;
                var report = new
                {
                    ctrader_id = position.Id,
                    bot_id = owner,
                    action = "close",
                    symbol = position.SymbolName,
                    side = position.TradeType.ToString(),
                    volume = position.VolumeInUnits / Symbol.LotSize,
                    entry_price = position.EntryPrice,
                    exit_price = exitPrice,
                    sl_price = position.StopLoss,
                    tp_price = position.TakeProfit,
                    sl_pips = Math.Round(initialSlPips, 1),
                    pnl = pnl,
                    pips = Math.Round(pips, 1),
                    reason = string.IsNullOrWhiteSpace(reason) ? "Closed" : reason,
                    entry_time = position.EntryTime.ToUniversalTime().ToString("o"),
                    exit_time = DateTime.UtcNow.ToString("o"),
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    account_balance = Account.Balance,
                    account_equity = Account.Equity
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null)
                        Print($"[ORB-ATV2] Failed to report close #{position.Id} PnL {pnl:F2}: {error}");
                });
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB-ATV2] ReportPositionClosed error: {ex.Message}");
            }
        }

        private void ReportPartialClose(Position position, double closedLots, double remainingLots,
                                        double realizedPnl, string reason)
        {
            if (RunningMode != RunningMode.RealTime || position == null) return;
            try
            {
                string owner = string.IsNullOrEmpty(position.Label) ? BotId : position.Label;
                var report = new
                {
                    ctrader_id = position.Id,
                    bot_id = owner,
                    action = "partial_close",
                    symbol = position.SymbolName,
                    side = position.TradeType.ToString(),
                    closed_volume = Math.Round(closedLots, 2),
                    remaining_volume = Math.Round(remainingLots, 2),
                    realized_pnl = Math.Round(realizedPnl, 2),
                    reason = string.IsNullOrWhiteSpace(reason) ? "Partial close at Breakeven" : reason,
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    account_balance = Account.Balance,
                    account_equity = Account.Equity
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null)
                        Print($"[ORB-ATV2] Failed to report partial close #{position.Id}: {error}");
                });
                SendLiveTickTelemetry(force: true);
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB-ATV2] ReportPartialClose error: {ex.Message}");
            }
        }

        private static readonly int[] ReportRetryDelaysSeconds = { 2, 4, 8, 16 };

        private async Task<string> PostReportAsync(string url, string json, bool retry = true)
        {
            string lastError = null;
            int maxAttempts = retry ? ReportRetryDelaysSeconds.Length : 0;
            for (int attempt = 0; attempt <= maxAttempts; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(TimeSpan.FromSeconds(ReportRetryDelaysSeconds[attempt - 1]));
                try
                {
                    using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                    using (var response = await _httpClient.PostAsync(url, content))
                    {
                        if (response.IsSuccessStatusCode) return null;
                        lastError = $"HTTP {(int)response.StatusCode}";
                        if (!retry || ((int)response.StatusCode < 500 && (int)response.StatusCode != 408))
                            return lastError;
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.InnerException != null ? $"{ex.Message} ({ex.InnerException.Message})" : ex.Message;
                }
            }
            return $"{lastError} (after {maxAttempts + 1} attempts)";
        }

        private double? PnlAtLevel(Position pos, double? level)
        {
            if (pos == null || !level.HasValue || level.Value <= 0 || Symbol.PipSize <= 0) return null;
            double pips = (pos.TradeType == TradeType.Buy
                ? level.Value - pos.EntryPrice
                : pos.EntryPrice - level.Value) / Symbol.PipSize;
            return Math.Round(pips * Symbol.PipValue * pos.VolumeInUnits - Math.Abs(pos.Commissions) * 2.0 + pos.Swap, 2);
        }

        private string TickUrl()
        {
            if (!string.IsNullOrWhiteSpace(ApiUrl))
            {
                var baseUri = ApiUrl.Trim().TrimEnd('/');
                if (baseUri.EndsWith("/trade"))
                    baseUri = baseUri.Substring(0, baseUri.Length - "/trade".Length);
                return $"{baseUri}/api/tick";
            }
            return "http://127.0.0.1:8000/api/tick";
        }

        private void SendLiveTickTelemetry(bool force = false)
        {
            if (RunningMode != RunningMode.RealTime) return;

            var positions = MyPositions();
            double interval = positions.Length > 0 ? 5.0 : 15.0;
            if (!force && (DateTime.UtcNow - _lastTickTelemetryTime).TotalSeconds < interval) return;
            _lastTickTelemetryTime = DateTime.UtcNow;

            PostTelemetry(BotId, positions.Where(x => string.IsNullOrEmpty(x.Label) || x.Label == BotId).ToArray());
            foreach (var label in _adoptedLabels)
            {
                var adopted = positions.Where(x => x.Label == label).ToArray();
                if (adopted.Length > 0) PostTelemetry(label, adopted);
            }
        }

        private void PostTelemetry(string label, Position[] positions)
        {
            try
            {
                var posList = new List<object>();
                Position firstPos = positions.Length > 0 ? positions[0] : null;
                foreach (var p in positions)
                {
                    posList.Add(new
                    {
                        id = p.Id,
                        symbol = p.SymbolName,
                        side = p.TradeType.ToString(),
                        volume = p.VolumeInUnits / Symbol.LotSize,
                        entry_price = p.EntryPrice,
                        current_price = p.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask,
                        net_profit = Math.Round(p.NetProfit, 2),
                        pips = Math.Round(p.Pips, 1),
                        sl_price = p.StopLoss,
                        tp_price = p.TakeProfit,
                        sl_pnl = PnlAtLevel(p, p.StopLoss),
                        tp_pnl = PnlAtLevel(p, p.TakeProfit),
                        label = p.Label
                    });
                }

                var telemetry = new
                {
                    bot_id = label,
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    symbol = SymbolName,
                    bid = Symbol.Bid,
                    ask = Symbol.Ask,
                    equity = Account.Equity,
                    balance = Account.Balance,
                    pnl = firstPos != null ? (double?)Math.Round(firstPos.NetProfit, 2) : null,
                    pips = firstPos != null ? (double?)Math.Round(firstPos.Pips, 1) : null,
                    sl_price = firstPos?.StopLoss,
                    tp_price = firstPos?.TakeProfit,
                    sl_pnl = firstPos != null ? PnlAtLevel(firstPos, firstPos.StopLoss) : null,
                    tp_pnl = firstPos != null ? PnlAtLevel(firstPos, firstPos.TakeProfit) : null,
                    positions = posList,
                    last_bar = _lastBarHandled == DateTime.MinValue ? null : _lastBarHandled.ToString("yyyy-MM-ddTHH:mm:ss")
                };

                string json = JsonSerializer.Serialize(telemetry);
                string url = TickUrl();
                Task.Run(async () => await PostReportAsync(url, json, retry: false));
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB-ATV2] SendLiveTickTelemetry error: {ex.Message}");
            }
        }

        #endregion
    }
}
