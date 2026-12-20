// ORB (Opening Range Breakout) as a single-instrument cBot — no AI, no news, pure rules.
//
// Ported from the dnse-kash reference implementation (src/dnse_kash/bots/orb_bot.py), keeping its
// rule semantics rather than a lookalike:
//
//   OR window   A TIME window starting at the session open: [SessionOpen, SessionOpen +
//               OpeningRangeMinutes), built from CLOSED bars only. It is not a candle body.
//   Breakout    The first CLOSED bar after the window with Close > OR_high + buffer (long) or
//               Close < OR_low - buffer (short). One signal per session (MaxTradesPerSession).
//   OR width    A window narrower than MinOrWidthPips says nothing about the day; the session is
//               SKIPPED rather than traded on noise.
//
// The "previous session's OR" regime (the bias this bot exists to test):
//
//   PrevOrSlEnabled      Anchor the stop at the opposite boundary of the previous session's OR
//                        (LONG -> prevOR_low, SHORT -> prevOR_high). Falls back to StopMode when
//                        that level is missing or on the wrong side of the entry.
//   Freshness            Only the IMMEDIATELY preceding session counts. If it had an OR window but
//                        the range was too narrow, the levels are dropped rather than reused — a
//                        stale level once produced a stop hundreds of pips from the entry. A
//                        session with no OR window at all (weekend, holiday) leaves the previous
//                        reference in place, because the market was simply shut.
//
// What the rules cost was measured on XAUUSD M15 (2023-01 -> 2026-08, 927 sessions, spread $0.20,
// NY-open OR): the previous-OR STOP does cut drawdown roughly in half (-46R -> -17R) but
// also cuts return, and the comparison flips sign with the stop floor. The switch therefore
// defaults to OFF, exactly as in the Python reference; see research/orb_prevday/SUMMARY.md.
// Two guardrails that analysis showed are not optional:
//
//   MinSlPips   The previous-OR stop can land a few cents from the entry when the ranges barely
//               overlap. One such trade (stop $0.34 away on gold) contributed +69R of a headline
//               +71.5R result and made an edgeless variant look profitable. The stop is therefore
//               clamped to MinSlPips, the same idea as AiAgentBot's MinSlAtr guardrail.
//   TakeProfitPips = 0  ORB lives on its right tail. Capping at 1R turned +45R into -82R over the
//               same trades. A take profit is available but defaults to none.
//
// Run one instance per symbol. The bot is timeframe-agnostic but the OR window is defined in wall
// clock minutes, so it needs bars fine enough to resolve it (m5 for a 15-minute OR).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    /// <summary>Which daylight-saving calendar shifts the session clock. Named apart from
    /// AiAgentBot's DstRule so the two sources can be read side by side without ambiguity.</summary>
    public enum OrbDstRule
    {
        None = 0,
        US = 1,
        Europe = 2
    }

    public enum OrbStopMode
    {
        OppositeOrBoundary = 0,
        FixedPips = 1,
        DailyAtr = 2
    }

    public enum OrbDirection
    {
        Both = 0,
        LongOnly = 1,
        ShortOnly = 2
    }

    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.FullAccess)]
    public class OrbBot : Robot
    {
        #region Parameters

        [Parameter("Bot ID", Group = "General", DefaultValue = "ORB")]
        public string BotId { get; set; }

        [Parameter("Account Identifier", Group = "General", DefaultValue = "demo")]
        public string AccountLabel { get; set; }

        [Parameter("Show Detailed Logs", Group = "General", DefaultValue = true)]
        public bool ShowLogs { get; set; }

        [Parameter("Enable Trading", Group = "General", DefaultValue = true)]
        public bool EnableTrading { get; set; }

        // ---- Session -------------------------------------------------------------------------
        // "Winter UTC" means the UTC hour that matches the local open while DST is off; the DstRule
        // pulls it back an hour while DST is on, so the local open stays put.
        [Parameter("Session Open Hour (Winter UTC)", Group = "Session", DefaultValue = 13, MinValue = 0, MaxValue = 23)]
        public int SessionOpenHourWinterUtc { get; set; }

        [Parameter("Session Open Minute", Group = "Session", DefaultValue = 0, MinValue = 0, MaxValue = 59)]
        public int SessionOpenMinute { get; set; }

        [Parameter("DST Rule", Group = "Session", DefaultValue = OrbDstRule.US)]
        public OrbDstRule SessionDstRule { get; set; }

        [Parameter("Opening Range (minutes)", Group = "Session", DefaultValue = 15, MinValue = 1, MaxValue = 240)]
        public int OpeningRangeMinutes { get; set; }

        [Parameter("EOD Flatten Hour (Winter UTC)", Group = "Session", DefaultValue = 21, MinValue = 0, MaxValue = 23)]
        public int EodFlattenHourWinterUtc { get; set; }

        [Parameter("EOD Flatten Minute", Group = "Session", DefaultValue = 0, MinValue = 0, MaxValue = 59)]
        public int EodFlattenMinute { get; set; }

        [Parameter("Trade Direction", Group = "Session", DefaultValue = OrbDirection.Both)]
        public OrbDirection Direction { get; set; }

        [Parameter("Max Trades per Session", Group = "Session", DefaultValue = 1, MinValue = 1, MaxValue = 5)]
        public int MaxTradesPerSession { get; set; }

        [Parameter("Allow Re-entry After Stop", Group = "Session", DefaultValue = false)]
        public bool AllowReentryAfterSl { get; set; }

        // Maximum minutes after session open to accept a breakout entry (0 = off / any time before flatten)
        [Parameter("Max Entry Window (minutes, 0=off)", Group = "Session", DefaultValue = 180, MinValue = 0, MaxValue = 1440)]
        public int MaxEntryWindowMinutes { get; set; } = 180;

        // ---- Opening range -------------------------------------------------------------------
        [Parameter("Min OR Width (pips)", Group = "Opening Range", DefaultValue = 20.0, MinValue = 0.0)]
        public double MinOrWidthPips { get; set; }

        [Parameter("Breakout Buffer (pips)", Group = "Opening Range", DefaultValue = 3.0, MinValue = 0.0)]
        public double BufferPips { get; set; }

        // ---- Previous session's opening range (regime / bias) ---------------------------------
        [Parameter("Prev-Day OR Stop", Group = "Prev-Day OR", DefaultValue = false)]
        public bool PrevDayOrSlEnabled { get; set; }
        // Daily ATR multiplier for DailyAtr stop mode (e.g. 1.0 = 1x yesterday's Daily ATR)
        [Parameter("Daily ATR Multiplier", Group = "Risk", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 10.0, Step = 0.05)]
        public double DailyAtrMultiplier { get; set; }

        [Parameter("Daily ATR Period", Group = "Risk", DefaultValue = 14, MinValue = 1, MaxValue = 100)]
        public int DailyAtrPeriod { get; set; }

        // Take Profit in R multiple (0 = off / use TakeProfitPips)
        [Parameter("Take Profit (R multiple, 0=off)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 20.0, Step = 0.1)]
        public double TakeProfitRMultiple { get; set; }

        // ---- Breakeven ----
        // Breakeven trigger in R multiple (e.g. 1.5 = move SL to entry when profit >= 1.5R; 0 = off)
        [Parameter("Breakeven Trigger (R multiple, 0=off)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 10.0, Step = 0.1)]
        public double BreakevenTriggerR { get; set; }

        // Breakeven buffer/offset in pips past entry to lock in spread/commission
        [Parameter("Breakeven Offset (pips)", Group = "Risk", DefaultValue = 5.0, MinValue = 0.0)]
        public double BreakevenOffsetPips { get; set; }

        // Partial close ratio at Breakeven trigger (e.g. 0.5 = close 50% volume; 0 = off)
        [Parameter("Partial Close at BE (0-1)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 0.9, Step = 0.1)]
        public double PartialCloseRatio { get; set; }

        // ---- Trailing Stop ----
        // Trailing Stop trigger in R multiple (e.g. 2.0 = trail SL once profit >= 2.0R; 0 = off)
        [Parameter("Trail Trigger (R multiple, 0=off)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 10.0, Step = 0.1)]
        public double TrailTriggerR { get; set; }

        // Trailing distance behind market price in R multiple (e.g. 1.0 = trail 1.0R behind current price)
        [Parameter("Trail Distance (R multiple)", Group = "Risk", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 5.0, Step = 0.1)]
        public double TrailDistanceR { get; set; }

        // ---- Breakout quality ----------------------------------------------------------------
        // Refuse to chase a bar that closed far past the boundary. 0 disables the check.
        [Parameter("Max Breakout Distance (pips, 0=off)", Group = "Breakout Quality", DefaultValue = 0.0, MinValue = 0.0)]
        public double MaxBreakoutDistancePips { get; set; }

        // True: one too-far bar kills the whole session (the move already happened).
        // False: skip that bar only and stay armed for a later, in-range breakout.
        [Parameter("Skip Session When Too Far", Group = "Breakout Quality", DefaultValue = false)]
        public bool InvalidateWhenTooFar { get; set; }

        [Parameter("ATR Breakout Filter", Group = "Breakout Quality", DefaultValue = false)]
        public bool AtrBreakoutFilterEnabled { get; set; }

        [Parameter("ATR Period", Group = "Breakout Quality", DefaultValue = 14, MinValue = 1, MaxValue = 100)]
        public int AtrPeriod { get; set; }

        [Parameter("ATR Min Multiple", Group = "Breakout Quality", DefaultValue = 0.35, MinValue = 0.0, MaxValue = 5.0, Step = 0.05)]
        public double AtrMinMultiple { get; set; }

        [Parameter("ATR Min Pips Floor", Group = "Breakout Quality", DefaultValue = 0.0, MinValue = 0.0)]
        public double AtrMinPipsFloor { get; set; }

        // When there are too few bars to compute the ATR: false lets the signal through, true blocks it.
        [Parameter("ATR Require Full Bars", Group = "Breakout Quality", DefaultValue = false)]
        public bool AtrRequireFullBars { get; set; }

        [Parameter("ATR Exclude OR Window Bars", Group = "Breakout Quality", DefaultValue = true)]
        public bool AtrExcludeOrWindowBars { get; set; }

        // ---- Risk ----------------------------------------------------------------------------
        [Parameter("Stop Mode", Group = "Risk", DefaultValue = OrbStopMode.DailyAtr)]
        public OrbStopMode StopMode { get; set; }

        [Parameter("Fixed Stop (pips, FixedPips mode)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0)]
        public double FixedSlPips { get; set; }

        // Floor for every stop. A structural level can land almost on the entry; without this the
        // trade is a coin flip decided by the spread. The default is tuned for XAUUSD, where 300
        // pips = $3.00 ~ one M15 ATR — the floor the study in research/orb_prevday/ used. Re-tune it
        // per instrument: on a 5-digit FX pair 300 pips is an order of magnitude too wide.
        [Parameter("Min Stop (pips)", Group = "Risk", DefaultValue = 300.0, MinValue = 0.0)]
        public double MinSlPips { get; set; }

        [Parameter("Take Profit (pips, 0=none)", Group = "Risk", DefaultValue = 0.0, MinValue = 0.0)]
        public double TakeProfitPips { get; set; }

        [Parameter("Default Stop (pips, FixedPips fallback)", Group = "Risk", DefaultValue = 50.0, MinValue = 1.0)]
        public double DefaultSlPips { get; set; }

        [Parameter("Risk per Trade (% Equity)", Group = "Risk", DefaultValue = 0.2, MinValue = 0.01, MaxValue = 10.0, Step = 0.01)]
        public double RiskPerTradePercent { get; set; }

        [Parameter("Fixed Lots (0=dynamic)", Group = "Risk", DefaultValue = 0.1, MinValue = 0.0, Step = 0.01)]
        public double FixedLots { get; set; }
        [Parameter("Max Lots per Trade", Group = "Risk", DefaultValue = 5.0, MinValue = 0.01)]
        public double MaxAllowedLots { get; set; }

        // The broker's minimum lot may not be able to respect this at the chosen stop; the entry is
        // then refused rather than sized up (same guardrail as FlowRsiBot / TurtleBot / AiAgentBot).
        [Parameter("Max Dollar Risk per Trade ($)", Group = "Risk", DefaultValue = 100.0, MinValue = 1.0)]
        public double MaxDollarRiskPerTrade { get; set; }

        [Parameter("Max Spread (pips)", Group = "Risk", DefaultValue = 50.0, MinValue = 0.1)]
        public double MaxSpreadPips { get; set; }

        // ---- Reporting -----------------------------------------------------------------------
        [Parameter("Agent API URL", Group = "Reporting", DefaultValue = "http://127.0.0.1:8000/trade")]
        public string ApiUrl { get; set; }

        [Parameter("Portfolio Report Endpoint", Group = "Reporting", DefaultValue = "http://127.0.0.1:8000/portfolio/report")]
        public string AiReportUrl { get; set; }

        // A position that closes while the process is down (restart, watchdog heal, crash loop)
        // raises no PositionClosed event, so the server never learns about it and the dashboard
        // keeps showing the trade as open. On start we re-send a close report for every deal the
        // broker booked inside the window; the server dedupes on ctrader_id, so an already
        // reported deal is ignored rather than booked twice. 0 disables the sweep.
        [Parameter("Reconcile Closed Deals (hours, 0=off)", Group = "Reporting", DefaultValue = 24, MinValue = 0, MaxValue = 168)]
        public int ReconcileClosedHours { get; set; }

        // Dashboard commands (Close, Close & Stop, SL/TP, Pause): how often the bot asks the
        // server for them. 0 turns them off.
        [Parameter("Command Poll (ms, 0=off)", Group = "Reporting", DefaultValue = 2000, MinValue = 0)]
        public int CommandPollMs { get; set; }

        #endregion

        #region State

        private const string LongTag = "ORB-L";
        private const string ShortTag = "ORB-S";
        private const double MaxQuoteAgeSeconds = 60;

        // ---- Session -------------------------------------------------------------------------
        private DateTime _sessionDate = DateTime.MinValue;
        private bool _eodFlattened;
        private DateTime _lastFlattenAttemptUtc = DateTime.MinValue;
        private int _flattenAttempts;
        private int _tradesFired;
        private bool _blockedAfterStop;

        // ---- Today's opening range -----------------------------------------------------------
        private double _orHigh = double.MinValue;
        private double _orLow = double.MaxValue;
        private bool _orHadWindow;      // at least one closed bar fell inside the window
        private bool _orFinalized;      // the window has closed and the width was judged
        private bool _orValid;          // ...and the width cleared MinOrWidthPips
        private int _orBarCount;
        private bool _orTooFarLogged;
        private bool _sessionInvalidated;   // a too-far breakout killed the rest of the session

        // ---- Previous session's opening range (regime reference) ------------------------------
        private double _prevOrHigh = double.MinValue;
        private double _prevOrLow = double.MaxValue;
        private bool _prevOrFresh;
        private DateTime _prevOrDate = DateTime.MinValue;
        private Bars _dailyBars;

        // ---- Execution -----------------------------------------------------------------------
        private readonly Dictionary<int, double> _initialSlPips = new Dictionary<int, double>();
        private readonly Dictionary<int, string> _closeReasons = new Dictionary<int, string>();
        private readonly HashSet<int> _breakevenApplied = new HashSet<int>();

        // A transient broker rejection must not cost the session's single entry: the next qualifying
        // bar close can be hours away (or never come). TechnicalError is retried on the tick feed,
        // never blocking the cBot thread, and never more than these attempts.
        private static readonly int[] OrderRetryDelaysSeconds = { 2, 4 };
        private const double MaxOrderRetryLatenessSeconds = 30;
        private bool _orderRetryPending;
        private TradeType _orderRetrySide;
        private int _orderRetryAttempt;
        private DateTime _orderRetryDueUtc;

        private DateTime _lastTickAt = DateTime.MinValue;
        private DateTime _lastTickTelemetryTime = DateTime.MinValue;
        private DateTime _lastBarHandled = DateTime.MinValue;
        private volatile bool _isStopped;

        // uvicorn closes an idle keep-alive connection after 5 s; retire pooled ones before it does
        // (see tests/test_cbot_report_retry.py).
        private readonly HttpClient _httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(4) })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Lifecycle

        // Deposit currency ("JPY", "USD"), read once on the cBot thread and sent with every
        // account report so the dashboard shows money in the account's own currency.
        private string _accountCurrency;

        protected override void OnStart()
        {
            _accountCurrency = Account.Asset?.Name;
            Print($"[ORB] Starting '{BotId}' on {SymbolName} ({TimeFrame}) | OR {OpeningRangeMinutes}m from " +
                  $"{SessionOpenHourWinterUtc:00}:{SessionOpenMinute:00} UTC (winter), EOD flatten " +
                  $"{EodFlattenHourWinterUtc:00}:{EodFlattenMinute:00} UTC | dir {Direction} | " +
                  $"stop {StopMode} (min {MinSlPips:F0} pips) | BE {BreakevenTriggerR:F1}R (partial {PartialCloseRatio:F2}) | " +
                  $"TP {(TakeProfitRMultiple > 0 ? $"{TakeProfitRMultiple:F1}R" : (TakeProfitPips > 0 ? $"{TakeProfitPips:F0}p" : "none"))} | " +
                  $"PrevOR[sl={(PrevDayOrSlEnabled ? "on" : "off")}] | " +
                  (FixedLots > 0 ? $"lots fixed {FixedLots:F2}" : $"risk {RiskPerTradePercent:F2}%/trade"));

            Positions.Closed += OnPositionClosed;
            StartCommandPoll();
            _dailyBars = MarketData.GetBars(TimeFrame.Daily);
            SendAccountSync();
            ReconcileClosedDealsFromHistory();
            Evaluate();
            SendLiveTickTelemetry(force: true);
        }
        protected override void OnTick()
        {
            _lastTickAt = Server.Time;
            TryRetryOrder();
            TryFinalizeOrFromTick();
            Evaluate();
            SendLiveTickTelemetry();
        }

        protected override void OnBarClosed()
        {
            // The OR window and the breakout are both defined on CLOSED bars, so all of the signal
            // logic runs here. OnTick only carries the end-of-day flatten, which must not wait for
            // another bar to close.
            // Inside OnBarClosed the last bar is not reliably the just-closed one: cTrader omits
            // the new bar per its docs, but live it is sometimes already there (2026-09-23).
            // Resolve it by time (see ClosedBarIndex) before touching OHLC.
            var closed = Bars[ClosedBarIndex()];
            _lastBarHandled = closed.OpenTime;
            _lastTickAt = Server.Time;      // a bar closed, so a quote did arrive
            RollOverSessionIfNeeded(closed.OpenTime);
            CollectOrBar(closed);
            EvaluateBreakout(closed);
            SendLiveTickTelemetry(force: true);
        }
        protected override void OnStop()
        {
            _isStopped = true;
            StopCommandPoll();
            Positions.Closed -= OnPositionClosed;
            Print($"[ORB] Stopped on {SymbolName}.");
            _httpClient?.Dispose();
        }

        #endregion

        #region Closed bar

        /// <summary>Index of the bar that has just closed. Inside OnBarClosed the last bar is
        /// normally the one that closed (the newly opened bar is omitted from Bars), but live it
        /// can already be the new forming bar (2026-09-23: 14/15 FlowRSI bots and half the Judas
        /// bots saw the one-tick bar at LastBar). A bar whose full span has not elapsed on the
        /// server clock is still forming, so the closed one is the bar before it.</summary>
        private int ClosedBarIndex()
        {
            int last = Bars.Count - 1;
            if (last > 0 && Bars[last].OpenTime + BarSpan() > Server.Time)
                return last - 1;
            return last;
        }

        private TimeSpan _barSpan = TimeSpan.Zero;

        /// <summary>Bar width, as the smallest gap between recent open times (weekends and
        /// holidays only widen a gap).</summary>
        private TimeSpan BarSpan()
        {
            if (_barSpan > TimeSpan.Zero) return _barSpan;
            var span = TimeSpan.MaxValue;
            for (int i = Math.Max(1, Bars.Count - 50); i < Bars.Count; i++)
            {
                var gap = Bars[i].OpenTime - Bars[i - 1].OpenTime;
                if (gap > TimeSpan.Zero && gap < span) span = gap;
            }
            if (span == TimeSpan.MaxValue) return TimeSpan.FromMinutes(15);
            _barSpan = span;
            return span;
        }

        #endregion

        #region Session clock

        /// <summary>True while the US DST calendar is in force (2nd Sunday of March 07:00 UTC to
        /// 1st Sunday of November 06:00 UTC) — the same boundaries AiAgentBot uses.</summary>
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

        /// <summary>The UTC hour a local open corresponds to: one hour earlier while DST is on, so
        /// the local clock time of the session never moves.</summary>
        private int AdjustedHour(DateTime utc, int winterHour)
        {
            if (SessionDstRule == OrbDstRule.None || winterHour == 0) return winterHour;
            bool isDst = SessionDstRule == OrbDstRule.US ? IsUsDst(utc) : IsEuropeDst(utc);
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

        /// <summary>A tick at most MaxQuoteAgeSeconds old, so Symbol.Bid/Ask are the market's
        /// current prices and not the last quote before a weekend or a holiday.</summary>
        private bool HasFreshQuote(DateTime now) => (now - _lastTickAt).TotalSeconds <= MaxQuoteAgeSeconds;

        #endregion

        #region Opening range

        private void RollOverSessionIfNeeded(DateTime barOpenUtc)
        {
            var date = barOpenUtc.Date;
            if (_sessionDate == date) return;

            if (_sessionDate != DateTime.MinValue) CapturePrevDayOr();

            _sessionDate = date;
            _orHigh = double.MinValue;
            _orLow = double.MaxValue;
            _orHadWindow = false;
            _orFinalized = false;
            _orValid = false;
            _orBarCount = 0;
            _orTooFarLogged = false;
            _sessionInvalidated = false;
            _tradesFired = 0;
            _blockedAfterStop = false;
            _orderRetryPending = false;
            _orderRetryAttempt = 0;
            _eodFlattened = false;
            _lastFlattenAttemptUtc = DateTime.MinValue;
            _flattenAttempts = 0;

            if (ShowLogs) Print($"[ORB] New session {date:yyyy-MM-dd} | " + PrevOrDescription());
            RestoreSessionState();
        }

        /// <summary>
        /// Hands the session that just ended to the D-1 reference. A session that had an OR window
        /// but failed MinOrWidthPips deliberately drops the reference (the levels would be stale);
        /// a session with no window at all — weekend, holiday — keeps the one before it, because
        /// the market never opened and "yesterday" is still the last session that traded.
        /// </summary>
        private void CapturePrevDayOr()
        {
            if (!_orHadWindow)
            {
                if (ShowLogs && _prevOrFresh)
                    Print($"[ORB] Prev-OR kept | session {_sessionDate:yyyy-MM-dd} had no opening range (market shut)");
                return;
            }

            if (_orHigh == double.MinValue || _orLow == double.MaxValue) return;

            if (!_orValid)
            {
                if (_prevOrFresh)
                    Print($"[ORB] Prev-OR dropped | session {_sessionDate:yyyy-MM-dd} opening range under " +
                          $"{MinOrWidthPips:F0} pips -> the D-1 stop is off for the new session");
                _prevOrFresh = false;
                return;
            }

            _prevOrHigh = _orHigh;
            _prevOrLow = _orLow;
            _prevOrDate = _sessionDate;
            _prevOrFresh = true;
            if (ShowLogs)
                Print($"[ORB] Prev-OR captured | session {_prevOrDate:yyyy-MM-dd} " +
                      $"[{_prevOrLow:F5} - {_prevOrHigh:F5}]");
        }

        private string PrevOrDescription() => _prevOrFresh
            ? $"prevOR {_prevOrDate:yyyy-MM-dd} [{_prevOrLow:F5} - {_prevOrHigh:F5}]"
            : "prevOR none";

        /// <summary>Extends today's range with a closed bar inside the window, then judges the
        /// width once the window has passed.</summary>
        private void CollectOrBar(Bar bar)
        {
            if (_orFinalized) return;

            DateTime open = SessionOpenUtc(bar.OpenTime);
            DateTime end = OrWindowEndUtc(open);

            if (bar.OpenTime < open) return;          // the tail of the previous session, not this one
            if (bar.OpenTime >= end) { FinalizeOr(); return; }

            _orHadWindow = true;
            _orBarCount++;
            if (bar.High > _orHigh) _orHigh = bar.High;
            if (bar.Low < _orLow) _orLow = bar.Low;
        }

        /// <summary>
        /// Finalizes the opening range from a TICK as soon as the chart has a closed bar beyond the
        /// window (covers a restart or a missed bar hook). `lastClosed` is resolved through
        /// ClosedBarIndex: depending on the moment, cTrader may or may not already expose the new
        /// forming bar at the end of Bars. Waiting for `lastClosed.OpenTime >= end` is still
        /// bar-safe: every bar inside the window is final by then, and `FinalizeOr` backfills from
        /// Bars if the incremental collection missed the window (cold start).
        /// </summary>
        private void TryFinalizeOrFromTick()
        {
            if (_orFinalized) return;
            if (_sessionDate == DateTime.MinValue) return;
            if (Bars.Count < 2) return;

            DateTime sessionOpen = SessionOpenUtc(Server.Time);
            DateTime end = OrWindowEndUtc(sessionOpen);
            if (Server.Time < end) return;              // window still open

            var lastClosed = Bars[ClosedBarIndex()];
            if (lastClosed.OpenTime < end) return;      // the bar past the window has not closed yet

            FinalizeOr();
        }

        private void FinalizeOr()
        {
            if (_orFinalized) return;
            _orFinalized = true;

            // Rebuild even after collecting some bars: a restart inside the OR window can leave
            // the incremental range missing its first bars.
            _orHadWindow = false;
            _orBarCount = 0;
            _orHigh = double.MinValue;
            _orLow = double.MaxValue;
            BackfillOrFromHistory();

            if (!_orHadWindow || _orHigh == double.MinValue || _orLow == double.MaxValue)
            {
                _orValid = false;
                return;
            }

            double widthPips = (_orHigh - _orLow) / Symbol.PipSize;
            _orValid = widthPips >= MinOrWidthPips;

            if (_orValid)
                Print($"[ORB] Opening range {_sessionDate:yyyy-MM-dd} [{_orLow:F5} - {_orHigh:F5}] " +
                      $"= {widthPips:F1} pips over {_orBarCount} bars");
            else
                Print($"[ORB] Opening range {_sessionDate:yyyy-MM-dd} only {widthPips:F1} pips " +
                      $"(< {MinOrWidthPips:F1}); session skipped");
        }

        /// <summary>
        /// Rebuilds the window from closed bars in history, including bars missed during a restart.
        /// </summary>
        private void BackfillOrFromHistory()
        {
            DateTime open = SessionOpenUtc(_sessionDate);
            DateTime end = OrWindowEndUtc(open);

            for (int i = ClosedBarIndex(); i >= 0; i--)
            {
                DateTime t = Bars.OpenTimes[i];
                if (t >= end) continue;
                if (t < open) break;                 // ordered series: everything older than this
                _orHadWindow = true;
                _orBarCount++;
                if (Bars.HighPrices[i] > _orHigh) _orHigh = Bars.HighPrices[i];
                if (Bars.LowPrices[i] < _orLow) _orLow = Bars.LowPrices[i];
            }
        }

        #endregion

        #region Previous session's opening range

        /// <summary>Both D-1 levels exist and belong to the session immediately before this one.</summary>
        private bool PrevOrReady => _prevOrFresh && _prevOrHigh > double.MinValue && _prevOrLow < double.MaxValue;

        /// <summary>
        /// The stop anchored at the opposite boundary of the previous session's range, or null when
        /// the switch is off, the levels are missing, or the level is on the wrong side of the
        /// entry — in which case the caller falls back to StopMode.
        /// </summary>
        private double? PrevDayOrStopPrice(TradeType side, double entry)
        {
            if (!PrevDayOrSlEnabled || !PrevOrReady) return null;
            double reference = side == TradeType.Buy ? _prevOrLow : _prevOrHigh;
            if (side == TradeType.Buy && reference >= entry) return null;
            if (side == TradeType.Sell && reference <= entry) return null;
            return reference;
        }


        private double GetYesterdayDailyAtrPips()
        {
            try
            {
                var dBars = _dailyBars ?? MarketData.GetBars(TimeFrame.Daily);
                if (dBars == null || dBars.Count < 2) return 0.0;

                int count = Math.Min(dBars.Count - 1, DailyAtrPeriod);
                if (count <= 0) return 0.0;

                double trSum = 0.0;
                int actualCount = 0;
                // Calculate over closed daily bars (1 to count)
                for (int i = 1; i <= count; i++)
                {
                    int idx = dBars.Count - 1 - i;
                    if (idx < 0) break;
                    double h = dBars.HighPrices[idx];
                    double l = dBars.LowPrices[idx];
                    double pc = idx > 0 ? dBars.ClosePrices[idx - 1] : l;
                    double tr = Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
                    trSum += tr;
                    actualCount++;
                }
                if (actualCount <= 0) return 0.0;
                double avgTr = trSum / actualCount;
                return avgTr / Symbol.PipSize;
            }
            catch
            {
                return 0.0;
            }
        }

        #endregion

        #region Breakout

        private void EvaluateBreakout(Bar closed)
        {
            if (!EnableTrading || _isStopped) return;
            if (!_orFinalized || !_orValid) return;
            if (_sessionInvalidated || _eodFlattened) return;
            // The session ends at the flatten: a breakout after it has nothing to hold it.
            if (closed.OpenTime >= EodFlattenUtc(closed.OpenTime)) return;
            DateTime flattenTime = EodFlattenUtc(closed.OpenTime);
            if ((flattenTime - closed.OpenTime).TotalMinutes < 60) return;
            DateTime sessionOpen = SessionOpenUtc(closed.OpenTime);
            if (MaxEntryWindowMinutes > 0 && (closed.OpenTime - sessionOpen).TotalMinutes > MaxEntryWindowMinutes) return;
            if (_tradesFired >= MaxTradesPerSession) return;
            if (_blockedAfterStop && !AllowReentryAfterSl) return;
            if (Positions.FindAll(BotId, SymbolName).Length > 0) return;

            double buffer = BufferPips * Symbol.PipSize;
            bool longConfirm = closed.Close > _orHigh + buffer;
            bool shortConfirm = closed.Close < _orLow - buffer;
            bool allowLong = Direction != OrbDirection.ShortOnly;
            bool allowShort = Direction != OrbDirection.LongOnly;

            if (!((longConfirm && allowLong) || (shortConfirm && allowShort))) return;

            if (!PassesAtrFilter(closed, longConfirm && allowLong, shortConfirm && allowShort)) return;
            if (!PassesBreakoutDistance(closed, longConfirm && allowLong, shortConfirm && allowShort)) return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spreadPips > MaxSpreadPips)
            {
                if (ShowLogs) Print($"[ORB] Spread {spreadPips:F1} pips > {MaxSpreadPips:F1}; signal skipped");
                return;
            }

            // One direction only: a bar cannot close beyond both boundaries, but a narrow OR with a
            // wide buffer could qualify on both sides in a single print.
            if (longConfirm && allowLong) TryOpen(TradeType.Buy, closed.Close);
            else if (shortConfirm && allowShort) TryOpen(TradeType.Sell, closed.Close);
        }
        #endregion

        #region Breakout quality filters

        private double TrueRangeAt(int i)
        {
            double prevClose = Bars.ClosePrices[i - 1];
            double high = Bars.HighPrices[i];
            double low = Bars.LowPrices[i];
            return Math.Max(high - low, Math.Max(Math.Abs(high - prevClose), Math.Abs(low - prevClose)));
        }

        /// <summary>
        /// Wilder's ATR over the closed bars that precede the breakout bar — never including the
        /// forming one, so the threshold cannot move with the bar it is judging. Bars inside the OR
        /// window are optionally excluded: on a quiet open they drag the ATR down and would let
        /// through exactly the breakouts the filter exists to reject.
        /// </summary>
        private double WilderAtrBefore(DateTime confirmOpenUtc, out int sampleCount)
        {
            var indices = new List<int>();
            DateTime orStart = SessionOpenUtc(confirmOpenUtc);
            DateTime orEnd = OrWindowEndUtc(orStart);
            int want = Math.Max(AtrPeriod * 3, 60);

            for (int i = Bars.Count - 2; i >= 1 && indices.Count < want; i--)
            {
                DateTime t = Bars.OpenTimes[i];
                if (t >= confirmOpenUtc) continue;
                if (AtrExcludeOrWindowBars && t >= orStart && t < orEnd) continue;
                indices.Add(i);
            }
            indices.Reverse();
            sampleCount = indices.Count;

            if (indices.Count < AtrPeriod + 1) return 0.0;

            double sum = 0.0;
            for (int k = 1; k <= AtrPeriod; k++) sum += TrueRangeAt(indices[k]);
            double atr = sum / AtrPeriod;
            for (int k = AtrPeriod + 1; k < indices.Count; k++)
                atr = ((AtrPeriod - 1) * atr + TrueRangeAt(indices[k])) / AtrPeriod;
            return atr;
        }

        /// <summary>The breakout must clear the boundary by a meaningful fraction of recent
        /// volatility, not by the buffer alone.</summary>
        private bool PassesAtrFilter(Bar closed, bool longConfirm, bool shortConfirm)
        {
            if (!AtrBreakoutFilterEnabled) return true;

            double atr = WilderAtrBefore(closed.OpenTime, out int samples);
            if (atr <= 0.0)
            {
                if (AtrRequireFullBars)
                {
                    if (ShowLogs)
                        Print($"[ORB] ATR filter blocked: only {samples} prior bars " +
                              $"(needs {AtrPeriod + 1}); ATR Require Full Bars is on");
                    return false;
                }
                if (ShowLogs)
                    Print($"[ORB] ATR filter passed through: only {samples} prior bars (needs {AtrPeriod + 1})");
                return true;
            }

            double threshold = Math.Max(AtrMinMultiple * atr, AtrMinPipsFloor * Symbol.PipSize);
            if (longConfirm)
            {
                double distance = closed.Close - (_orHigh + BufferPips * Symbol.PipSize);
                if (distance < threshold)
                {
                    if (ShowLogs)
                        Print($"[ORB] ATR filter rejected Buy | cleared the boundary by {distance / Symbol.PipSize:F1} pips " +
                              $"(needs {threshold / Symbol.PipSize:F1}; ATR {atr / Symbol.PipSize:F1})");
                    return false;
                }
            }
            else if (shortConfirm)
            {
                double distance = (_orLow - BufferPips * Symbol.PipSize) - closed.Close;
                if (distance < threshold)
                {
                    if (ShowLogs)
                        Print($"[ORB] ATR filter rejected Sell | cleared the boundary by {distance / Symbol.PipSize:F1} pips " +
                              $"(needs {threshold / Symbol.PipSize:F1}; ATR {atr / Symbol.PipSize:F1})");
                    return false;
                }
            }
            return true;
        }

        /// <summary>Refuses to chase a bar that closed far past the boundary.</summary>
        private bool PassesBreakoutDistance(Bar closed, bool longConfirm, bool shortConfirm)
        {
            if (MaxBreakoutDistancePips <= 0) return true;

            double distance = longConfirm
                ? (closed.Close - _orHigh) / Symbol.PipSize
                : (shortConfirm ? (_orLow - closed.Close) / Symbol.PipSize : 0.0);
            if (distance <= MaxBreakoutDistancePips) return true;

            string side = longConfirm ? "Buy" : "Sell";
            string action = InvalidateWhenTooFar ? "session skipped" : "bar skipped, still armed";
            if (!_orTooFarLogged || InvalidateWhenTooFar)
            {
                _orTooFarLogged = true;
                Print($"[ORB] Breakout too far ({side}) | closed {distance:F1} pips past the boundary " +
                      $"(> {MaxBreakoutDistancePips:F1}) — {action}");
            }
            if (InvalidateWhenTooFar)
            {
                _sessionInvalidated = true;   // nothing else may fire today
                SaveSessionState();
            }
            return false;
        }

        #endregion

        #region Entries

        private void TryOpen(TradeType side, double confirmClose)
        {
            double entry = side == TradeType.Buy ? Symbol.Ask : Symbol.Bid;

            double? prevOrStop = PrevDayOrStopPrice(side, entry);
            double slPips;
            if (prevOrStop.HasValue)
                slPips = side == TradeType.Buy
                    ? (entry - prevOrStop.Value) / Symbol.PipSize
                    : (prevOrStop.Value - entry) / Symbol.PipSize;
            else if (StopMode == OrbStopMode.OppositeOrBoundary)
                slPips = side == TradeType.Buy
                    ? (entry - _orLow) / Symbol.PipSize
                    : (_orHigh - entry) / Symbol.PipSize;
            else if (StopMode == OrbStopMode.DailyAtr)
            {
                double dailyAtr = GetYesterdayDailyAtrPips();
                slPips = dailyAtr > 0 ? dailyAtr * DailyAtrMultiplier : DefaultSlPips;
            }
            else
                slPips = FixedSlPips > 0 ? FixedSlPips : DefaultSlPips;

            // The structural stop can land almost on the entry when the two ranges barely overlap.
            // Clamping here is what keeps a single degenerate trade from dominating the record.
            double rawSlPips = slPips;
            slPips = Math.Max(slPips, MinSlPips);
            if (slPips <= 0)
            {
                Print($"[ORB] {side} refused: stop distance is not positive ({slPips:F1} pips)");
                return;
            }

            double volume = VolumeForRisk(slPips, out double dollarRisk, out string refusal);
            if (volume <= 0)
            {
                Print($"[ORB] {side} refused: {refusal}");
                return;
            }

            double? tpPips = TakeProfitPips > 0 ? TakeProfitPips : (double?)null;
            if (TakeProfitRMultiple > 0) tpPips = slPips * TakeProfitRMultiple;
            string comment = side == TradeType.Buy
                ? $"{LongTag} {_sessionDate:yyyy-MM-dd}"
                : $"{ShortTag} {_sessionDate:yyyy-MM-dd}";

            if (DashboardPauseBlocks($"{side} entry")) return;

            var result = ExecuteMarketOrder(side, SymbolName, volume, BotId, slPips, tpPips, comment);
            if (result != null && result.IsSuccessful && result.Position != null)
            {
                _orderRetryPending = false;
                _orderRetryAttempt = 0;
                _tradesFired++;
                SaveSessionState();
                _initialSlPips[result.Position.Id] = slPips;
                Print($"[ORB] Opened #{result.Position.Id} {side} {volume / Symbol.LotSize:F2} lots " +
                      $"{SymbolName} @ {result.Position.EntryPrice} | stop {slPips:F1} pips " +
                      (rawSlPips < slPips ? $"(clamped up from {rawSlPips:F1}) " : "") +
                      (tpPips.HasValue ? $"| tp {tpPips.Value:F1} pips ({(TakeProfitRMultiple > 0 ? $"{TakeProfitRMultiple:F1}R" : "")}) " : "") +
                      $"| risk ${dollarRisk:F2} | OR [{_orLow:F5} - {_orHigh:F5}]" +
                      (prevOrStop.HasValue ? $" | stop at prevOR {prevOrStop.Value:F5}" : ""));

                string reason = prevOrStop.HasValue
                    ? "ORB breakout, stop on the previous session's opening range"
                    : "ORB breakout of the opening range";
                ReportPositionOpen(result.Position, slPips, tpPips, reason);
            }
            else
            {
                Print($"[ORB] {side} order failed: {(result != null ? result.Error.ToString() : "no result")}");
                ScheduleOrderRetry(side, result);
            }
        }

        /// <summary>Retries a TechnicalError a couple of seconds later instead of waiting for the
        /// next qualifying bar close. A lost answer cannot double-book a real position: the retry
        /// is dropped as soon as any position for this bot/symbol exists.</summary>
        private void ScheduleOrderRetry(TradeType side, TradeResult result)
        {
            if (result == null || result.Error != ErrorCode.TechnicalError)
            {
                _orderRetryPending = false;
                _orderRetryAttempt = 0;
                return;
            }

            if (_orderRetryAttempt >= OrderRetryDelaysSeconds.Length)
            {
                _orderRetryPending = false;
                _orderRetryAttempt = 0;
                Print($"[ORB] {side} order failed: TechnicalError after {OrderRetryDelaysSeconds.Length + 1} attempts");
                return;
            }

            int delaySeconds = OrderRetryDelaysSeconds[_orderRetryAttempt];
            _orderRetryAttempt++;
            _orderRetryPending = true;
            _orderRetrySide = side;
            _orderRetryDueUtc = Server.Time.AddSeconds(delaySeconds);
            Print($"[ORB] {side} order failed: TechnicalError; retry {_orderRetryAttempt}/{OrderRetryDelaysSeconds.Length} in {delaySeconds}s");
        }

        private void TryRetryOrder()
        {
            if (!_orderRetryPending || Server.Time < _orderRetryDueUtc) return;
            if ((Server.Time - _orderRetryDueUtc).TotalSeconds > MaxOrderRetryLatenessSeconds)
            {
                // A feed outage must not replay a minutes- or hours-old breakout at today's price.
                DropOrderRetry("quote feed returned too late");
                return;
            }

            if (_isStopped || !EnableTrading || _sessionInvalidated || _eodFlattened)
            {
                DropOrderRetry("session no longer takes entries");
                return;
            }
            if (_tradesFired >= MaxTradesPerSession)
            {
                DropOrderRetry("trade already fired");
                return;
            }
            if (Positions.FindAll(BotId, SymbolName).Length > 0)
            {
                // The broker may have executed the order whose answer was lost. Reporting it from
                // here would need the report payload the open path already has, so leave it.
                DropOrderRetry("position already open");
                return;
            }
            if (!HasFreshQuote(Server.Time)) return;   // wait for the feed, keep the retry pending

            TradeType side = _orderRetrySide;
            _orderRetryPending = false;
            Print($"[ORB] Retrying {side} order after TechnicalError (retry {_orderRetryAttempt}/{OrderRetryDelaysSeconds.Length})");
            TryOpen(side, 0);
        }

        private void DropOrderRetry(string reason)
        {
            if (!_orderRetryPending) return;
            _orderRetryPending = false;
            _orderRetryAttempt = 0;
            Print($"[ORB] {_orderRetrySide} retry dropped: {reason}");
        }

        /// <summary>
        /// Volume risking RiskPerTradePercent of equity at `slPips`, floored at the broker's minimum
        /// and capped at MaxAllowedLots. Returns 0 (with a reason) when even the minimum lot would
        /// risk more than MaxDollarRiskPerTrade — refused rather than sized up.
        /// </summary>
        private double VolumeForRisk(double slPips, out double dollarRisk, out string refusal)
        {
            refusal = null;
            dollarRisk = 0.0;

            double riskAmount = Account.Balance * (RiskPerTradePercent / 100.0);
            double perUnitRisk = slPips * Symbol.PipValue;      // PipValue is per 1 unit of volume
            if (perUnitRisk <= 0)
            {
                refusal = "pip value is not positive";
                return 0.0;
            }

            if (FixedLots > 0)
            {
                double fixedUnits = Symbol.NormalizeVolumeInUnits(FixedLots * Symbol.LotSize, RoundingMode.Down);
                if (fixedUnits < Symbol.VolumeInUnitsMin)
                {
                    refusal = $"fixed lots ({FixedLots:F2}) is below broker minimum ({Symbol.VolumeInUnitsMin / Symbol.LotSize:F2})";
                    return 0.0;
                }
                if (fixedUnits > Symbol.VolumeInUnitsMax)
                    fixedUnits = Symbol.NormalizeVolumeInUnits(Symbol.VolumeInUnitsMax, RoundingMode.Down);

                dollarRisk = fixedUnits * perUnitRisk;
                if (fixedUnits > Symbol.NormalizeVolumeInUnits(MaxAllowedLots * Symbol.LotSize, RoundingMode.Down))
                {
                    refusal = $"fixed lots ({FixedLots:F2}) exceeds Max Lots per Trade ({MaxAllowedLots:F2})";
                    return 0.0;
                }
                if (MaxDollarRiskPerTrade > 0 && dollarRisk > MaxDollarRiskPerTrade)
                {
                    refusal = $"order dollar risk ${dollarRisk:F2} exceeds MaxDollarRisk ${MaxDollarRiskPerTrade:F2}";
                    return 0.0;
                }
                return fixedUnits;
            }

            double units = Symbol.NormalizeVolumeInUnits(riskAmount / perUnitRisk, RoundingMode.Down);
            units = Math.Min(units, Symbol.NormalizeVolumeInUnits(MaxAllowedLots * Symbol.LotSize, RoundingMode.Down));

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

        private void Evaluate()
        {
            if (_isStopped || !EnableTrading) return;
            try
            {
                var now = Server.Time;

                // The EOD flatten must not depend on a fresh quote: a stale feed near the session
                // end is exactly when the close has to be sent, and a transient broker error must
                // be retried instead of leaving the position open.
                if (_sessionDate != DateTime.MinValue && !_eodFlattened && now >= EodFlattenUtc(now))
                {
                    if (now >= _lastFlattenAttemptUtc.AddSeconds(10))
                    {
                        _lastFlattenAttemptUtc = now;
                        _flattenAttempts++;
                        if (FlattenAll("End of session"))
                        {
                            _eodFlattened = true;
                            if (ShowLogs) Print($"[ORB] EOD flatten complete after {_flattenAttempts} attempt(s)");
                        }
                        else if (_flattenAttempts == 1 || _flattenAttempts % 10 == 0)
                        {
                            Print($"[ORB] EOD flatten retry {_flattenAttempts}: {Positions.FindAll(BotId, SymbolName).Length} position(s) still open");
                        }
                    }
                }

                if (!HasFreshQuote(now)) return;

                ManageBreakeven();
                ManageTrailingStop();
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB] Evaluate error: {ex.Message}");
            }
        }

        private bool FlattenAll(string reason)
        {
            bool allClosed = true;
            foreach (var position in Positions.FindAll(BotId, SymbolName))
            {
                var result = CloseWithReason(position, reason);
                if (result == null || !result.IsSuccessful)
                {
                    allClosed = false;
                    Print($"[ORB] Could not flatten #{position.Id}: " +
                          $"{(result != null ? result.Error.ToString() : "no result")}");
                }
            }
            return allClosed;
        }

        private TradeResult CloseWithReason(Position position, string reason)
        {
            _closeReasons[position.Id] = reason;
            return ClosePosition(position);
        }

        private void ManageBreakeven()
        {
            if (BreakevenTriggerR <= 0) return;

            foreach (var pos in Positions.FindAll(BotId, SymbolName))
            {
                if (_breakevenApplied.Contains(pos.Id)) continue;
                if (!_initialSlPips.TryGetValue(pos.Id, out double initialSlPips) || initialSlPips <= 0)
                {
                    if (pos.StopLoss.HasValue)
                    {
                        initialSlPips = Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize;
                        _initialSlPips[pos.Id] = initialSlPips;
                    }
                    else continue;
                }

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
                    Print($"[ORB] Breakeven applied on #{pos.Id} {pos.TradeType} | SL moved to {beSlPrice:F5} (+{BreakevenOffsetPips:F1} pips past entry)");

                    SendLiveTickTelemetry(force: true);
                    // Partial Close at Breakeven (chỉ khi vị thế đủ lớn, nếu đang ở minLot thì giữ nguyên toàn bộ)
                    if (PartialCloseRatio > 0 && PartialCloseRatio < 1.0)
                    {
                        if (pos.VolumeInUnits <= Symbol.VolumeInUnitsMin)
                        {
                            if (ShowLogs)
                                Print($"[ORB] Partial close skipped on #{pos.Id}: volume ({pos.VolumeInUnits / Symbol.LotSize:F2} lots) is at minimum lot ({Symbol.VolumeInUnitsMin / Symbol.LotSize:F2}). Holding full position at BE.");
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

                                    Print($"[ORB] Partial Close on #{pos.Id}: closed {volumeToClose / Symbol.LotSize:F2} lots ({(PartialCloseRatio * 100):F0}%), remaining {remainingVolume / Symbol.LotSize:F2} lots");
                                    ReportPartialClose(pos, volumeToClose / Symbol.LotSize, remainingVolume / Symbol.LotSize, realizedPnl, "Partial close at Breakeven");
                                }
                                else
                                {
                                    Print($"[ORB] Partial Close failed on #{pos.Id}: {partialRes?.Error}");
                                }
                            }
                            else if (ShowLogs)
                            {
                                Print($"[ORB] Partial close skipped on #{pos.Id}: volume ({pos.VolumeInUnits / Symbol.LotSize:F2} lots) cannot be split into valid sub-lots (close={volumeToClose / Symbol.LotSize:F2}, rem={remainingVolume / Symbol.LotSize:F2}, min={Symbol.VolumeInUnitsMin / Symbol.LotSize:F2}). Holding full position at BE.");
                            }
                        }
                    }
                }
            }
        }

        private void ManageTrailingStop()
        {
            if (TrailTriggerR <= 0 || TrailDistanceR <= 0) return;

            foreach (var pos in Positions.FindAll(BotId, SymbolName))
            {
                if (!_initialSlPips.TryGetValue(pos.Id, out double initialSlPips) || initialSlPips <= 0)
                {
                    if (pos.StopLoss.HasValue)
                    {
                        initialSlPips = Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize;
                        _initialSlPips[pos.Id] = initialSlPips;
                    }
                    else continue;
                }

                double profitPips = pos.Pips;
                double triggerPips = initialSlPips * TrailTriggerR;
                if (profitPips < triggerPips) continue;

                double trailDistancePips = initialSlPips * TrailDistanceR;
                double currentPrice = pos.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
                // Ask the broker for the minimum stop distance instead of guessing: a trail that
                // lands inside it is rejected with InvalidStopLossTakeProfit and only succeeds on
                // the next tick, after the market has moved further (USTEC 2026-10-16 19:06 UTC).
                double minStopDistance = MinStopDistancePrice(currentPrice);
                double newSlPrice = pos.TradeType == TradeType.Buy
                    ? currentPrice - Math.Max(trailDistancePips * Symbol.PipSize, minStopDistance)
                    : currentPrice + Math.Max(trailDistancePips * Symbol.PipSize, minStopDistance);
                newSlPrice = Math.Round(newSlPrice, Symbol.Digits);

                bool shouldMove = pos.TradeType == TradeType.Buy
                    ? (pos.StopLoss == null || newSlPrice > pos.StopLoss.Value + Symbol.PipSize)
                    : (pos.StopLoss == null || newSlPrice < pos.StopLoss.Value - Symbol.PipSize);

                if (shouldMove)
                {
                    var res = pos.ModifyStopLossPrice(newSlPrice);
                    if (res == null || !res.IsSuccessful)
                    {
                        // One retry with a tick of extra room covers a feed that moved between the
                        // bid/ask read and the server-side validation.
                        double retryPrice = Math.Round(
                            pos.TradeType == TradeType.Buy
                                ? newSlPrice - Symbol.TickSize
                                : newSlPrice + Symbol.TickSize,
                            Symbol.Digits);
                        res = pos.ModifyStopLossPrice(retryPrice);
                        if (res != null && res.IsSuccessful)
                            newSlPrice = retryPrice;
                    }
                    if (res != null && res.IsSuccessful)
                    {
                        _initialSlPips[pos.Id] = initialSlPips;
                        Print($"[ORB] Trailing Stop updated on #{pos.Id} {pos.TradeType} | SL moved to {newSlPrice:F5} (current price {currentPrice:F5}, trail {trailDistancePips:F1} pips)");
                        SendLiveTickTelemetry(force: true);
                    }
                    else
                    {
                        Print($"[ORB] Trailing Stop rejected on #{pos.Id}: {res?.Error}");
                    }
                }
            }
        }

        /// <summary>Broker's minimum stop distance as a price, in the symbol's own units.</summary>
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
                    if (position == null || position.Label != BotId || position.SymbolName != SymbolName) return;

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

                    string reason;
                    if (args.Reason == PositionCloseReason.StopLoss)
                        reason = $"Stop loss ({initialSl:F1} pips)";
                    else if (args.Reason == PositionCloseReason.TakeProfit)
                    {
                        double tpDisplay = (position.TakeProfit.HasValue && position.EntryPrice > 0)
                            ? Math.Abs(position.TakeProfit.Value - position.EntryPrice) / Symbol.PipSize
                            : (TakeProfitPips > 0 ? TakeProfitPips : 0.0);
                        reason = $"Take profit ({tpDisplay:F1} pips)";
                    }
                    else if (args.Reason == PositionCloseReason.Closed)
                        reason = hasBotReason ? botReason : "Closed outside the bot";
                    else
                        reason = args.Reason.ToString();

                    if (args.Reason == PositionCloseReason.StopLoss) _blockedAfterStop = true;
                    SaveSessionState();

                    Print($"[ORB] Closed #{position.Id} {position.TradeType} {position.Comment}: {reason}, " +
                          $"net {position.NetProfit:F2}");
                    ReportPositionClosed(position, position.NetProfit, reason, exitPrice, position.Pips, initialSl);
                    SendLiveTickTelemetry(force: true);
                }
                catch (Exception ex)
                {
                    if (ShowLogs) Print($"[ORB] OnPositionClosed error: {ex.Message}");
                }
            });
        }

        /// <summary>The price the position's close actually traded at, or null when History has not
        /// booked the deal yet.</summary>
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

        #region Session state across restarts
        // A restart (deploy, watchdog heal, crash) used to forget what the current session had
        // already done: the bot could open a second trade in a session capped at one, re-enter
        // after a stop, or forget that a too-far breakout had ended the session. On the first session it rolls into, the bot now counts the
        // session's entries from the account (open positions plus history) and reloads its flags
        // from a small state file. Live only: a backtest never reads or writes it. /root is
        // mounted into every container, so the file outlives the container.

        private const string SessionStateDir = "/root/ctrader_data/orb_state";
        private bool _sessionStateRestored;

        private class SessionStateDoc
        {
            public string SessionDate { get; set; }
            public string SavedAt { get; set; }
            public int TradesFired { get; set; }
            public bool BlockedAfterStop { get; set; }
            public bool SessionInvalidated { get; set; }
        }

        private string SessionStateFile()
        {
            var name = new StringBuilder();
            foreach (char c in BotId + "_" + SymbolName)
                name.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            return System.IO.Path.Combine(SessionStateDir, name + ".json");
        }

        private static DateTime? ParseSavedTime(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            return DateTime.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime t) ? t : (DateTime?)null;
        }

        private static string FormatSavedTime(DateTime? value) =>
            value.HasValue ? value.Value.ToString("o", CultureInfo.InvariantCulture) : null;

        /// <summary>Called by RollOverSessionIfNeeded. The first session a process rolls into may
        /// have started before the process did; every later one starts while it runs.</summary>
        private void RestoreSessionState()
        {
            if (_sessionStateRestored) return;
            _sessionStateRestored = true;
            if (RunningMode != RunningMode.RealTime) return;

            try
            {
                // This session's entries: own positions opened since the session open, still open
                // or closed (a partial close leaves several history rows for one position).
                DateTime open = SessionOpenUtc(_sessionDate);
                var openIds = new HashSet<int>();
                foreach (var p in Positions.FindAll(BotId, SymbolName))
                    if (p.EntryTime >= open) openIds.Add(p.Id);
                var closedIds = new HashSet<int>();
                DateTime lastClose = DateTime.MinValue;
                foreach (var deal in History)
                {
                    if (deal.EntryTime < open || deal.Label != BotId) continue;
                    if (!string.Equals(deal.SymbolName, SymbolName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (openIds.Contains(deal.PositionId)) continue;
                    closedIds.Add(deal.PositionId);
                    if (deal.ClosingTime > lastClose) lastClose = deal.ClosingTime;
                }

                SessionStateDoc saved = null;
                string path = SessionStateFile();
                if (System.IO.File.Exists(path))
                {
                    var doc = JsonSerializer.Deserialize<SessionStateDoc>(System.IO.File.ReadAllText(path));
                    if (doc != null && doc.SessionDate == _sessionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                        saved = doc;
                }

                _tradesFired = Math.Max(openIds.Count + closedIds.Count, saved?.TradesFired ?? 0);
                // A close the file does not know of (it happened while the bot was down, or there
                // is no file) cannot be told from a stop: it counts as one, so a restart never
                // allows a re-entry the uninterrupted bot would have refused.
                DateTime? savedAt = ParseSavedTime(saved?.SavedAt);
                bool unseenClose = closedIds.Count > 0 && (!savedAt.HasValue || lastClose > savedAt.Value);
                _blockedAfterStop = (saved?.BlockedAfterStop ?? false) || unseenClose;
                _sessionInvalidated = saved?.SessionInvalidated ?? false;
                Print($"[ORB] Session {_sessionDate:yyyy-MM-dd} restored: {_tradesFired} entr{(_tradesFired == 1 ? "y" : "ies")}, " +
                      $"blocked after stop {_blockedAfterStop}, invalidated {_sessionInvalidated} ({(saved != null ? "state file + history" : "history only")})");
            }
            catch (Exception ex)
            {
                Print($"[ORB] Session state not restored: {ex.Message}");
            }
        }

        private void SaveSessionState()
        {
            if (RunningMode != RunningMode.RealTime || _sessionDate == DateTime.MinValue) return;
            try
            {
                var doc = new SessionStateDoc
                {
                    SessionDate = _sessionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    SavedAt = FormatSavedTime(Server.Time),
                    TradesFired = _tradesFired,
                    BlockedAfterStop = _blockedAfterStop,
                    SessionInvalidated = _sessionInvalidated,
                };
                string path = SessionStateFile();
                System.IO.Directory.CreateDirectory(SessionStateDir);
                string tmp = path + ".tmp";
                System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(doc));
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                System.IO.File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                Print($"[ORB] Session state not saved: {ex.Message}");
            }
        }

        #endregion

        #region Dashboard commands (/api/cbot/commands)
        // The dashboard can close this bot's positions (Close, Close & Stop), set SL/TP on an
        // open position and pause its new entries (Pause). The server cannot reach a cBot, so the
        // bot asks every CommandPollMs; the reply carries the pause flag and any pending commands.
        // A command not picked up within 15 s expires on the server and is never handed out, so a
        // bot that restarts later cannot act on a stale close. Ids already run are skipped.

        private const string ManualCloseReason = "Manual close (dashboard)";

        private class DashboardCommand
        {
            public string id { get; set; }
            public string action { get; set; }
            public long? position_id { get; set; }
            public double? sl_price { get; set; }
            public double? tp_price { get; set; }
        }

        private class DashboardCommandPoll
        {
            public bool paused { get; set; }
            public List<DashboardCommand> commands { get; set; }
        }

        private CancellationTokenSource _commandPollCts;
        private HttpClient _commandHttp;
        private volatile bool _dashboardPaused;
        private readonly HashSet<string> _handledCommandIds = new HashSet<string>();
        private DateTime _lastCommandPollErrorAt = DateTime.MinValue;
        private DateTime _lastPauseLogAt = DateTime.MinValue;

        private void StartCommandPoll()
        {
            if (RunningMode != RunningMode.RealTime || CommandPollMs <= 0) return;
            var baseUrl = BuildCommandBaseUrl();
            if (baseUrl == null) return;

            _commandHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            _commandPollCts = new CancellationTokenSource();
            var token = _commandPollCts.Token;
            var http = _commandHttp;
            var pollUrl = $"{baseUrl}/api/cbot/commands?bot_id={Uri.EscapeDataString(BotId)}";
            Task.Run(() => CommandPollLoopAsync(http, baseUrl, pollUrl, token), token);
            Print($"[Dashboard] Polling {pollUrl} every {CommandPollMs} ms");
        }

        private void StopCommandPoll()
        {
            try { _commandPollCts?.Cancel(); } catch { }
            _commandPollCts = null;
        }

        private string BuildCommandBaseUrl()
        {
            var baseUrl = ApiUrl;
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;

            baseUrl = baseUrl.Trim().Trim('"', '\'', '“', '”', '‘', '’', '`');
            const string tradePath = "/trade";
            if (baseUrl.EndsWith(tradePath)) baseUrl = baseUrl.Substring(0, baseUrl.Length - tradePath.Length);
            baseUrl = baseUrl.TrimEnd('/');
            return baseUrl.StartsWith("http://") || baseUrl.StartsWith("https://") ? baseUrl : null;
        }

        private async Task CommandPollLoopAsync(HttpClient http, string baseUrl, string pollUrl, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var response = await http.GetAsync(pollUrl, token);
                    response.EnsureSuccessStatusCode();
                    var body = await response.Content.ReadAsStringAsync();
                    var poll = JsonSerializer.Deserialize<DashboardCommandPoll>(body);
                    if (poll != null)
                    {
                        _dashboardPaused = poll.paused;
                        foreach (var cmd in poll.commands ?? new List<DashboardCommand>())
                        {
                            if (cmd == null || string.IsNullOrEmpty(cmd.id)) continue;
                            bool isNew;
                            lock (_handledCommandIds) { isNew = _handledCommandIds.Add(cmd.id); }
                            if (!isNew) continue;
                            var command = cmd;
                            BeginInvokeOnMainThread(() => ExecuteDashboardCommand(baseUrl, command));
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    // Keep the last known pause flag; say so at most once a minute.
                    if ((DateTime.UtcNow - _lastCommandPollErrorAt).TotalSeconds >= 60)
                    {
                        _lastCommandPollErrorAt = DateTime.UtcNow;
                        Print($"[Dashboard] Command poll failed: {ex.GetType().Name}: {ex.Message}");
                    }
                }

                try { await Task.Delay(CommandPollMs, token); } catch { break; }
            }
            try { http.Dispose(); } catch { }
        }

        /// <summary>Runs on the cBot thread. Closes this bot's positions or sets SL/TP on one of them.</summary>
        private void ExecuteDashboardCommand(string baseUrl, DashboardCommand cmd)
        {
            if (cmd.action == "modify_sl_tp")
            {
                ExecuteSetLevelsCommand(baseUrl, cmd);
                return;
            }
            var own = Positions.FindAll(BotId, SymbolName);
            List<Position> targets;
            if (cmd.action == "close_all")
                targets = own.ToList();
            else if (cmd.action == "close_position")
                targets = own.Where(p => p.Id == cmd.position_id).ToList();
            else
            {
                PostCommandResult(baseUrl, cmd.id, "failed", $"unknown action '{cmd.action}'", 0, 0);
                return;
            }

            if (cmd.action == "close_position" && targets.Count == 0)
            {
                Print($"[Dashboard] Close #{cmd.position_id}: not among this bot's open positions");
                PostCommandResult(baseUrl, cmd.id, "failed", $"position {cmd.position_id} not found among this bot's open positions", 0, 0);
                return;
            }

            int closed = 0;
            var errors = new List<string>();
            foreach (var pos in targets)
            {
                var result = CloseWithReason(pos, ManualCloseReason);
                if (result != null && result.IsSuccessful) closed++;
                else errors.Add($"#{pos.Id} {(result != null ? result.Error.ToString() : "no result")}");
            }

            string message = errors.Count == 0 ? $"closed {closed}" : $"closed {closed}, failed: {string.Join(", ", errors)}";
            Print($"[Dashboard] {cmd.action}: {message}");
            PostCommandResult(baseUrl, cmd.id, errors.Count == 0 ? "done" : "failed", message, closed, errors.Count);
        }

        /// <summary>Runs on the cBot thread. Sets SL/TP on one of this bot's open positions.</summary>
        private void ExecuteSetLevelsCommand(string baseUrl, DashboardCommand cmd)
        {
            if (!cmd.position_id.HasValue)
            {
                PostCommandResult(baseUrl, cmd.id, "failed", "missing position id", 0, 1);
                return;
            }
            if (!cmd.sl_price.HasValue && !cmd.tp_price.HasValue)
            {
                PostCommandResult(baseUrl, cmd.id, "failed", "no SL or TP price supplied", 0, 1);
                return;
            }
            if ((cmd.sl_price.HasValue && cmd.sl_price.Value <= 0) ||
                (cmd.tp_price.HasValue && cmd.tp_price.Value <= 0))
            {
                PostCommandResult(baseUrl, cmd.id, "failed", "SL/TP prices must be positive", 0, 1);
                return;
            }

            // This bot's own positions only: the server sends a position's commands to its owner
            // alone, so who changed a position stays obvious.
            var pos = Positions.FindAll(BotId, SymbolName).FirstOrDefault(p => p.Id == cmd.position_id.Value);
            if (pos == null)
            {
                Print($"[Dashboard] SL/TP #{cmd.position_id}: not among this bot's open positions");
                PostCommandResult(baseUrl, cmd.id, "failed",
                    $"position {cmd.position_id} not found among this bot's open positions", 0, 1);
                return;
            }

            // Checked on the live quote of this bot's symbol, which is the position's.
            bool isBuy = pos.TradeType == TradeType.Buy;
            string sideError = null;
            if (cmd.sl_price.HasValue)
            {
                if (isBuy && cmd.sl_price.Value >= Symbol.Bid)
                    sideError = $"SL {cmd.sl_price.Value} must be below bid {Symbol.Bid}";
                else if (!isBuy && cmd.sl_price.Value <= Symbol.Ask)
                    sideError = $"SL {cmd.sl_price.Value} must be above ask {Symbol.Ask}";
            }
            if (sideError == null && cmd.tp_price.HasValue)
            {
                if (isBuy && cmd.tp_price.Value <= Symbol.Bid)
                    sideError = $"TP {cmd.tp_price.Value} must be above bid {Symbol.Bid}";
                else if (!isBuy && cmd.tp_price.Value >= Symbol.Ask)
                    sideError = $"TP {cmd.tp_price.Value} must be below ask {Symbol.Ask}";
            }
            if (sideError != null)
            {
                PostCommandResult(baseUrl, cmd.id, "failed", sideError, 0, 1);
                return;
            }

            var applied = new List<string>();
            var errors = new List<string>();
            if (cmd.sl_price.HasValue)
            {
                // A no-op Modify returns InvalidRequest at the broker, and the modal submits
                // both prefilled fields even when the operator changed only one.
                if (pos.StopLoss.HasValue && Math.Abs(pos.StopLoss.Value - cmd.sl_price.Value) < 1e-9)
                {
                    // already at this price
                }
                else
                {
                    var slResult = pos.ModifyStopLossPrice(cmd.sl_price.Value);
                    if (slResult != null && slResult.IsSuccessful) applied.Add($"SL={cmd.sl_price.Value}");
                    else errors.Add($"SL {(slResult != null ? slResult.Error.ToString() : "no result")}");
                }
            }
            if (cmd.tp_price.HasValue)
            {
                if (pos.TakeProfit.HasValue && Math.Abs(pos.TakeProfit.Value - cmd.tp_price.Value) < 1e-9)
                {
                    // already at this price
                }
                else
                {
                    var tpResult = pos.ModifyTakeProfitPrice(cmd.tp_price.Value);
                    if (tpResult != null && tpResult.IsSuccessful) applied.Add($"TP={cmd.tp_price.Value}");
                    else errors.Add($"TP {(tpResult != null ? tpResult.Error.ToString() : "no result")}");
                }
            }

            string message = errors.Count == 0
                ? (applied.Count > 0 ? $"#{pos.Id} {string.Join(" ", applied)}" : $"#{pos.Id} unchanged")
                : $"#{pos.Id} set {string.Join(" ", applied)}; failed: {string.Join(", ", errors)}";
            Print($"[Dashboard] modify_sl_tp: {message}");
            PostCommandResult(baseUrl, cmd.id, errors.Count == 0 ? "done" : "failed", message, 0, errors.Count == 0 ? 0 : 1);
        }

        private void PostCommandResult(string baseUrl, string commandId, string status, string message, int closed, int failed)
        {
            var http = _commandHttp;
            if (http == null) return;
            var json = JsonSerializer.Serialize(new { bot_id = BotId, status, message, closed, failed });
            var url = $"{baseUrl}/api/cbot/commands/{Uri.EscapeDataString(commandId)}/result";
            Task.Run(async () =>
            {
                try
                {
                    await http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));
                }
                catch (Exception ex)
                {
                    Print($"[Dashboard] Could not report command {commandId}: {ex.Message}");
                }
            });
        }

        /// <summary>True while the dashboard has paused this bot's new entries (logged once a minute).</summary>
        private bool DashboardPauseBlocks(string what)
        {
            if (!_dashboardPaused) return false;
            if ((DateTime.UtcNow - _lastPauseLogAt).TotalSeconds >= 60)
            {
                _lastPauseLogAt = DateTime.UtcNow;
                Print($"[Dashboard] Paused from the dashboard: {what} skipped");
            }
            return true;
        }

        #endregion

        #region Portfolio reporting

        /// <summary>
        /// Re-sends a close report for deals the broker booked while this cBot was not running.
        /// The server matches on `ctrader_id` and only touches rows still `open`, so replaying a
        /// deal it already knows is a no-op — the sweep is safe to run on every start.
        /// </summary>
        private void ReconcileClosedDealsFromHistory()
        {
            if (ReconcileClosedHours <= 0) return;
            if (RunningMode != RunningMode.RealTime) return;

            try
            {
                var openIds = new HashSet<int>();
                foreach (var p in (Positions.FindAll(BotId, SymbolName))) openIds.Add(p.Id);

                var since = Server.Time.ToUniversalTime().AddHours(-ReconcileClosedHours);
                var seen = new HashSet<int>();
                int sent = 0;

                foreach (var deal in History)
                {
                    if (!string.Equals(deal.SymbolName, SymbolName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (deal.ClosingTime.ToUniversalTime() < since) continue;
                    if (deal.Label != BotId) continue;
                    if (openIds.Contains(deal.PositionId)) continue;   // partial close: position still alive
                    if (!seen.Add(deal.PositionId)) continue;          // one report per position
                    SendCloseReportForDeal(deal);
                    sent++;
                }

                if (sent > 0)
                    Print("[ORB] Reconcile|sent={0}|window_h={1}", sent, ReconcileClosedHours);
            }
            catch (Exception ex)
            {
                Print("[ORB] Reconcile|error|{0}", OneLine(ex.Message));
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
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null)
                        Print("[ORB] Reconcile|failed|pos={0}|{1}", deal.PositionId, error);
                });
            }
            catch (Exception ex)
            {
                Print("[ORB] Reconcile|payload_error|pos={0}|{1}", deal.PositionId, OneLine(ex.Message));
            }
        }

        /// <summary>Collapses a multi-line exception message so one log line stays parseable.</summary>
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
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };
                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () => await PostReportAsync(url, json));
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB] Account sync failed: {ex.Message}");
            }
        }

        private void ReportPositionOpen(Position position, double slPips, double? tpPips, string reason)
        {
            if (RunningMode != RunningMode.RealTime) return;
            try
            {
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
                    tp_pips = tpPips.HasValue ? Math.Round(tpPips.Value, 1) : (TakeProfitPips > 0 ? TakeProfitPips : 0.0),
                    reason = reason,
                    entry_indicators = JsonSerializer.Serialize(new
                    {
                        or_high = _orHigh > double.MinValue ? Math.Round(_orHigh, Symbol.Digits) : 0.0,
                        or_low = _orLow < double.MaxValue ? Math.Round(_orLow, Symbol.Digits) : 0.0,
                        or_width_pips = Math.Round((_orHigh - _orLow) / Symbol.PipSize, 1),
                        prev_or_high = PrevOrReady ? Math.Round(_prevOrHigh, Symbol.Digits) : (double?)null,
                        prev_or_low = PrevOrReady ? Math.Round(_prevOrLow, Symbol.Digits) : (double?)null,
                        prev_or_date = PrevOrReady ? _prevOrDate.ToString("yyyy-MM-dd") : null,
                        prev_or_stop = PrevDayOrSlEnabled,
                        spread = Math.Round((Symbol.Ask - Symbol.Bid) / Symbol.PipSize, 1)
                    }),
                    entry_time = position.EntryTime.ToUniversalTime().ToString("o"),
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null) Print($"[ORB] Failed to report open #{position.Id}: {error}");
                });
                SendLiveTickTelemetry(force: true);
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB] ReportPositionOpen error: {ex.Message}");
            }
        }

        private void ReportPositionClosed(Position position, double pnl, string reason, double exitPrice,
                                          double pips, double initialSlPips)
        {
            if (RunningMode != RunningMode.RealTime) return;
            try
            {
                var report = new
                {
                    ctrader_id = position.Id,
                    bot_id = BotId,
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
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null)
                        Print($"[ORB] Failed to report close #{position.Id} PnL {pnl:F2}: {error}");
                });
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB] ReportPositionClosed error: {ex.Message}");
            }
        }

        private void ReportPartialClose(Position position, double closedLots, double remainingLots, double realizedPnl, string reason)
        {
            if (RunningMode != RunningMode.RealTime || position == null) return;
            try
            {
                var report = new
                {
                    ctrader_id = position.Id,
                    bot_id = BotId,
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
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                string json = JsonSerializer.Serialize(report);
                string url = ReportUrl();
                Task.Run(async () =>
                {
                    string error = await PostReportAsync(url, json);
                    if (error != null)
                        Print($"[ORB] Failed to report partial close #{position.Id}: {error}");
                    else if (ShowLogs)
                        Print($"[ORB] Reported partial close #{position.Id} {closedLots:F2} lots, pnl {realizedPnl:F2}");
                });
                    SendLiveTickTelemetry(force: true);
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ORB] ReportPartialClose error: {ex.Message}");
            }
        }

        // The server ignores a replayed open/close (matched on ctrader_id), so retrying cannot book
        // a trade twice.
        private static readonly int[] ReportRetryDelaysSeconds = { 2, 4, 8, 16 };

        /// <summary>Posts a report, retrying on failure. Returns null once delivered, else the last error.</summary>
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

        /// <summary>Equity as the platform UI shows it: balance plus every open position's net
        /// P&amp;L. Account.Equity intermittently omitted positions on this server (the account
        /// aggregate lagged by their whole P&amp;L over the weekend) while Position.NetProfit was
        /// correct, so the dashboard is fed from the positions themselves.</summary>
        private double DashboardEquity()
        {
            double net = 0.0;
            foreach (var p in Positions) net += p.NetProfit;
            return Account.Balance + net;
        }

        private void SendLiveTickTelemetry(bool force = false)
        {
            if (RunningMode != RunningMode.RealTime) return;
            var positions = Positions.FindAll(BotId, SymbolName);
            double interval = positions.Length > 0 ? 5.0 : 15.0;
            if (!force && (DateTime.UtcNow - _lastTickTelemetryTime).TotalSeconds < interval) return;
            _lastTickTelemetryTime = DateTime.UtcNow;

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
                    bot_id = BotId,
                    account_number = Account.Number.ToString(CultureInfo.InvariantCulture),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = AccountLabel,
                    symbol = SymbolName,
                    bid = Symbol.Bid,
                    ask = Symbol.Ask,
                    equity = DashboardEquity(),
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
                if (ShowLogs) Print($"[ORB] SendLiveTickTelemetry error: {ex.Message}");
            }
        }

        #endregion
    }
}
