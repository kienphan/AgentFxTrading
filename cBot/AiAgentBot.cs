using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    public enum DstRule
    {
        None,
        Europe, // London: Lùi 1h từ Chủ Nhật cuối tháng 3 đến Chủ Nhật cuối tháng 10
        US      // New York: Lùi 1h từ Chủ Nhật thứ 2 tháng 3 đến Chủ Nhật đầu tháng 11
    }

    [Robot(AccessRights = AccessRights.FullAccess, TimeZone = TimeZones.UTC)]
    public class AiAgentBot : Robot
    {
        #region Parameters
        [Parameter("Bot ID", Group = "API", DefaultValue = "bot1")]
        public string BotId { get; set; }

        [Parameter("Agent API URL", Group = "API", DefaultValue = "http://127.0.0.1:8000/trade")]
        public string ApiUrl { get; set; }

        [Parameter("Account Label (optional)", Group = "API", DefaultValue = "")]
        public string AccountLabel { get; set; }

        // Live tick stream to the dashboard over the cBot WebSocket (/ws/cbot): one small message
        // per interval carrying bid/ask plus the broker's own P&L while a position is open. Replaces
        // the per-tick HTTP POST, which cost ~86 ms of server CPU per call against ~1.6 ms here.
        // 0 disables the stream.
        [Parameter("Tick Stream (ms, 0=off)", Group = "API", DefaultValue = 1000, MinValue = 0)]
        public int TickStreamMs { get; set; }

        // Dashboard commands (Close, Close & Stop, Pause) are polled from /api/cbot/commands.
        // 0 turns them off.
        [Parameter("Command Poll (ms, 0=off)", Group = "API", DefaultValue = 2000, MinValue = 0)]
        public int CommandPollMs { get; set; }

        // ---- TMS Multi-Timeframe ----
        [Parameter("TMS Timeframe (Macro)", Group = "TMS", DefaultValue = "Hour")]
        public TimeFrame TmsTimeFrame { get; set; }

        [Parameter("RSI Period", Group = "TMS", DefaultValue = 6, MinValue = 1)]
        public int RsiPeriod { get; set; }

        [Parameter("Red (Signal) Period", Group = "TMS", DefaultValue = 6, MinValue = 1)]
        public int RedPeriod { get; set; }

        // ---- Stochastic ----
        [Parameter("%K Period", Group = "Stochastic", DefaultValue = 6, MinValue = 1)]
        public int StochKPeriod { get; set; }

        [Parameter("%D Period", Group = "Stochastic", DefaultValue = 6, MinValue = 1)]
        public int StochDPeriod { get; set; }

        [Parameter("Slowing", Group = "Stochastic", DefaultValue = 4, MinValue = 1)]
        public int StochSlowing { get; set; }

        // ---- Entry Filters ----
        [Parameter("Max Bars After Cross", Group = "Entry", DefaultValue = 5, MinValue = 1)]
        public int MaxBarsAfterCross { get; set; }

        [Parameter("Min TDI Separation to Flip Bias (pts)", Group = "TMS", DefaultValue = 1.0, MinValue = 0, Step = 0.1)]
        public double MinTdiFlipSeparation { get; set; }

        [Parameter("Min Closed H1 Bars Between Bias Flips", Group = "TMS", DefaultValue = 2, MinValue = 0)]
        public int MinBarsBetweenFlips { get; set; }

        // ---- TDI Bounce Trade (dnse-kash) ----
        [Parameter("Enable Bounce Trade", Group = "TMS", DefaultValue = true)]
        public bool BounceTradeEnabled { get; set; }

        [Parameter("Bounce Distance Threshold", Group = "TMS", DefaultValue = 1.5, MinValue = 0.1)]
        public double BounceDistanceThreshold { get; set; }

        [Parameter("Min Angle Delta (0=off)", Group = "Entry", DefaultValue = 0.0, MinValue = 0, Step = 0.05)]
        public double MinAngleDelta { get; set; }
        // ---- Trend Filters ----
        [Parameter("Trend EMA Period", Group = "Entry", DefaultValue = 5, MinValue = 1)]
        public int EmaPeriod { get; set; }


        [Parameter("Min Decisive Breakout (pips)", Group = "Entry", DefaultValue = 10.0, MinValue = 0, Step = 0.5)]
        public double MinDecisiveBreakoutPips { get; set; }

        // ---- Exit ----
        [Parameter("Flat Threshold", Group = "Exit", DefaultValue = 0.01, MinValue = 0.001)]
        public double FlatThreshold { get; set; }

        [Parameter("Checkmark Threshold", Group = "Exit", DefaultValue = 0.0, MinValue = 0)]
        public double CheckMarkThreshold { get; set; }

        [Parameter("Breakeven Trigger (x ATR)", Group = "Exit", DefaultValue = 1.5, MinValue = 0, Step = 0.1)]
        public double BreakevenTriggerAtr { get; set; }

        [Parameter("Breakeven Offset (x ATR)", Group = "Exit", DefaultValue = 0.1, MinValue = 0, Step = 0.05)]
        public double BreakevenOffsetAtr { get; set; }

        [Parameter("Trail Trigger (x ATR)", Group = "Exit", DefaultValue = 2.0, MinValue = 0, Step = 0.1)]
        public double TrailTriggerAtr { get; set; }

        [Parameter("Trail Distance (x ATR)", Group = "Exit", DefaultValue = 1.2, MinValue = 0.1, Step = 0.1)]
        public double TrailDistanceAtr { get; set; }

        // Tier 2 is reached at Tier2TriggerAtr x ATR, at Tier2TriggerPips, or at 65% of the TP,
        // whichever comes first. It tightens the trail and the MFE giveback lock below.
        [Parameter("Tier 2 Trigger (x ATR, 0=off)", Group = "Exit", DefaultValue = 2.0, MinValue = 0, Step = 0.1)]
        public double Tier2TriggerAtr { get; set; }

        [Parameter("Tier 2 Trigger (pips, 0=off)", Group = "Exit", DefaultValue = 0, MinValue = 0, Step = 10)]
        public double Tier2TriggerPips { get; set; }

        [Parameter("Tier 2 Trail Distance (x ATR)", Group = "Exit", DefaultValue = 0.6, MinValue = 0.1, Step = 0.1)]
        public double Tier2TrailDistanceAtr { get; set; }
        // ---- ORB ----
        [Parameter("ORB Start Hour (Winter UTC)", Group = "ORB", DefaultValue = 13)]
        public int OrbStartHour { get; set; }

        [Parameter("ORB Start Minute", Group = "ORB", DefaultValue = 0, MinValue = 0, MaxValue = 59)]
        public int OrbStartMinute { get; set; }

        [Parameter("ORB Opening Range (minutes)", Group = "ORB", DefaultValue = 15, MinValue = 1)]
        public int OrbOpeningRangeMinutes { get; set; }

        [Parameter("Min OR Width (pips)", Group = "ORB", DefaultValue = 20.0, MinValue = 0, Step = 1.0)]
        public double MinOrWidthPips { get; set; }

        [Parameter("ORB Buffer (pips)", Group = "ORB", DefaultValue = 3.0, MinValue = 0, Step = 0.5)]
        public double OrbBufferPips { get; set; }
        // Keep in sync with MODEL1_ENTRY_WINDOW_BARS in app/server.py
        [Parameter("Max Bars After Breakout", Group = "ORB", DefaultValue = 8, MinValue = 1)]
        public int MaxBarsAfterBreakout { get; set; }
        // ---- Session / EOD ----
        [Parameter("DST Rule (Auto-adjust UTC)", Group = "Session", DefaultValue = DstRule.US)]
        public DstRule SessionDstRule { get; set; }

        [Parameter("Session End Hour (Winter UTC, 0=off)", Group = "Session", DefaultValue = 21, MinValue = 0)]
        public int SessionEndHour { get; set; }

        [Parameter("Session End Minute", Group = "Session", DefaultValue = 0, MinValue = 0)]
        public int SessionEndMinute { get; set; }

        [Parameter("Session Name", Group = "Session", DefaultValue = "newyork")]
        public string SessionName { get; set; }
        // ---- Risk Management (Dynamic Sizing & ATR) ----
        [Parameter("Use ATR for SL/TP", Group = "Risk Management", DefaultValue = true)]
        public bool UseAtr { get; set; }

        [Parameter("ATR Period", Group = "Risk Management", DefaultValue = 14, MinValue = 1)]
        public int AtrPeriod { get; set; }

        [Parameter("ATR SL Multiplier", Group = "Risk Management", DefaultValue = 1.5, MinValue = 0.1, Step = 0.1)]
        public double AtrSlMultiplier { get; set; }

        [Parameter("ATR TP Multiplier", Group = "Risk Management", DefaultValue = 2.0, MinValue = 0.1, Step = 0.1)]
        public double AtrTpMultiplier { get; set; }

        [Parameter("Fixed Lots (0=dynamic)", Group = "Risk Management", DefaultValue = 0.0, MinValue = 0.0, Step = 0.01)]
        public double FixedLots { get; set; }

        [Parameter("Risk per Trade (%)", Group = "Risk Management", DefaultValue = 0.2, MinValue = 0.01, MaxValue = 10.0, Step = 0.1)]
        public double RiskPerTradePercent { get; set; }

        [Parameter("Partial Close at BE (0-1)", Group = "Risk Management", DefaultValue = 0.5, MinValue = 0, MaxValue = 1.0, Step = 0.1)]
        public double PartialCloseRatio { get; set; }

        [Parameter("Use OR Boundary SL", Group = "Risk Management", DefaultValue = true)]
        public bool UseOrBoundarySl { get; set; }

        [Parameter("Min SL Multiplier (x ATR)", Group = "Guardrails", DefaultValue = 0.8, MinValue = 0.1, Step = 0.1)]
        public double MinSlAtr { get; set; }

        [Parameter("Max SL Multiplier (x ATR)", Group = "Guardrails", DefaultValue = 3.0, MinValue = 0.5, Step = 0.1)]
        public double MaxSlAtr { get; set; }

        [Parameter("Min TP Multiplier (x ATR)", Group = "Guardrails", DefaultValue = 1.0, MinValue = 0.1, Step = 0.1)]
        public double MinTpAtr { get; set; }

        [Parameter("Max TP Multiplier (x ATR)", Group = "Guardrails", DefaultValue = 6.0, MinValue = 0.5, Step = 0.5)]
        public double MaxTpAtr { get; set; }

        [Parameter("Max Giveback (x ATR, 0=off)", Group = "Guardrails", DefaultValue = 0.6, MinValue = 0, Step = 0.1)]
        public double MaxGivebackAtr { get; set; }

        [Parameter("Max Giveback % of MFE (0-1, 0=off)", Group = "Guardrails", DefaultValue = 0.40, MinValue = 0, MaxValue = 1.0, Step = 0.05)]
        public double MaxGivebackMfeRatio { get; set; }

        [Parameter("Tier 2 Giveback % of MFE (0-1, 0=off)", Group = "Guardrails", DefaultValue = 0.30, MinValue = 0, MaxValue = 1.0, Step = 0.05)]
        public double Tier2GivebackMfeRatio { get; set; }

        // Normal M15 noise pullbacks must not strangle a trade that has barely started;
        // Break-Even and the trailing stop cover it until then.
        [Parameter("Giveback Arm Min Profit (pips)", Group = "Guardrails", DefaultValue = 14.0, MinValue = 0, Step = 1.0)]
        public double GivebackArmMinPips { get; set; }

        [Parameter("AI Break-Even Min Profit (pips)", Group = "Guardrails", DefaultValue = 20.0, MinValue = 0, Step = 1.0)]
        public double MinAdjustBeProfitPips { get; set; }

        // Keep the absolute breakout ceiling aligned with the per-class caps in
        // app/server.py BREAKOUT_DISTANCE_LIMITS (absolute ATR x = 3.2 - 3.6).
        [Parameter("Max Breakout Dist (x ATR, 0=off)", Group = "Guardrails", DefaultValue = 3.5, MinValue = 0, Step = 0.1)]
        public double MaxBreakoutDistanceAtr { get; set; }

        [Parameter("Max Dollar Risk Per Trade ($)", Group = "Guardrails", DefaultValue = 12.0, MinValue = 1.0, Step = 1.0)]
        public double MaxDollarRiskPerTrade { get; set; }

        // The broker minimum lot can risk a multiple of RiskPerTradePercent on an index with a
        // wide stop: USTEC 0.1 lot at 1190p risked 0.72% of balance against 0.2% (2026-09-24).
        [Parameter("Max Min-Lot Risk (x target, 0=off)", Group = "Guardrails", DefaultValue = 1.5, MinValue = 0, Step = 0.1)]
        public double MaxMinLotRiskMultiple { get; set; }

        [Parameter("Max SL Pips (0=auto)", Group = "Guardrails", DefaultValue = 0, MinValue = 0, Step = 10)]
        public double MaxAbsoluteSlPips { get; set; }
        [Parameter("Max Allowed Lots (0=unlimited)", Group = "Guardrails", DefaultValue = 0.20, MinValue = 0, Step = 0.01)]
        public double MaxAllowedLots { get; set; }


        [Parameter("Max Loss Streak", Group = "Guardrails", DefaultValue = 3, MinValue = 0)]
        public int MaxLossStreak { get; set; }

        [Parameter("Loss Streak Threshold ($)", Group = "Guardrails", DefaultValue = -50.0, MinValue = -10000, Step = 5)]
        public double LossStreakThreshold { get; set; }

        [Parameter("Bias Flip Exit", Group = "Guardrails", DefaultValue = true)]
        public bool BiasFlipExit { get; set; }

        // ---- Post-TP Gate (Anti-FOMO/Anti-Chase) ----
        [Parameter("Enable Post-TP Gate", Group = "Guardrails", DefaultValue = true)]
        public bool EnablePostTpGate { get; set; }

        [Parameter("Pullback Release (x ATR)", Group = "Guardrails", DefaultValue = 0.5, MinValue = 0.1, Step = 0.1)]
        public double PostTpPullbackAtr { get; set; }

        [Parameter("Trend TP Disabled", Group = "Guardrails", DefaultValue = true)]
        public bool TrendTpDisabled { get; set; }
        [Parameter("Show Logs", Group = "General", DefaultValue = true)]
        public bool ShowLogs { get; set; }
        #endregion

        #region Fields
        private HttpClient _httpClient;

        // ---- Live tick stream (/ws/cbot) ----
        // OnTick only writes a frame (cheap, cBot thread); a background task owns the socket so
        // trade management never waits on the network.
        private CancellationTokenSource _tickStreamCts;
        private readonly object _tickFrameLock = new object();
        private double _tickFrameBid, _tickFrameAsk, _tickFramePnl, _tickFramePips;
        private double? _tickFrameSl, _tickFrameTp, _tickFrameSlPnl, _tickFrameTpPnl;
        private bool _tickFrameHasPnl;
        private long _tickFrameStamp;
        private DateTime _lastTickFrameAt = DateTime.MinValue;

        // ---- Data Models ----
        public class BarData
        {
            public string ha_color { get; set; }
            public double tdi_green { get; set; }
            public double tdi_red { get; set; }
            public double stoch_k { get; set; }
            public double stoch_d { get; set; }
        }

        public class TmsSignals
        {
            public string bias { get; set; }
            public bool price_above_ema { get; set; }
            public bool price_below_ema { get; set; }
            public int bars_since_cross { get; set; }
            public string cross_direction { get; set; }
            public bool cross_up { get; set; }
            public bool cross_down { get; set; }
            public bool ha_turned_green { get; set; }
            public bool ha_turned_red { get; set; }
            public bool stoch_bull { get; set; }
            public bool stoch_bear { get; set; }
            public bool angle_ok_long { get; set; }
            public bool angle_ok_short { get; set; }
            public bool within_window { get; set; }
            public bool long_entry { get; set; }
            public bool short_entry { get; set; }
            public bool exit_long { get; set; }
            public bool exit_short { get; set; }
            public string exit_reason { get; set; }
            public string tdi_level { get; set; }
            // TF Green State (current chart TF momentum)
            public double green_tf_value { get; set; }
            public double green_tf_slope { get; set; }  // positive = rising, negative = falling
            // TDI Bounce Detection (dnse-kash)
            public bool tdi_bounce_bull { get; set; }
            public bool tdi_bounce_bear { get; set; }
            // Post-TP Gate State
            public bool post_tp_gate_active { get; set; }
            public string post_tp_gate_side { get; set; }
        }

        public class OrbData
        {
            public double or_high { get; set; }
            public double or_low { get; set; }
            public double or_mid { get; set; }
            public double or_width { get; set; }
            public bool or_complete { get; set; }
            public string breakout_direction { get; set; }
            public double breakout_price { get; set; }
            public double breakout_distance_pips { get; set; }
            public int bars_since_breakout { get; set; }
            public bool in_entry_window { get; set; }
            public bool is_decisive { get; set; }
            public string price_position { get; set; }
        }

        public class MarketRegimeInfo
        {
            public string regime { get; set; }  // "forming", "trending", "choppy", "mixed"
            public double? er_session { get; set; }
            public double? er_recent { get; set; }
            public int or_flips { get; set; }
        }

        public class PositionInfo
        {
            public string side { get; set; }
            public double entry_price { get; set; }
            public double unrealized_pnl { get; set; }
            public double unrealized_pnl_pips { get; set; }
            public double mfe_pips { get; set; }
            public double giveback_pips { get; set; }
            public double sl_price { get; set; }
            public double tp_price { get; set; }
            public int bars_held { get; set; }
        }
        public class SessionInfo
        {
            public string session_name { get; set; }
            public string phase { get; set; }  // "pre", "active", "ending", "closed"
            public int minutes_to_end { get; set; }
            public bool is_trading_time { get; set; }
        }

        public class MarketSnapshot
        {
            public string bot_id { get; set; }
            public string symbol { get; set; }
            public string timeframe { get; set; }
            public string tms_timeframe { get; set; }
            public double ask { get; set; }
            public double bid { get; set; }
            public double atr_pips { get; set; }
            public List<BarData> bars { get; set; }
            public TmsSignals tms { get; set; }        // Macro TMS Bias (H1/H4)
            public TmsSignals chart_tms { get; set; }  // Chart Execution TMS (M15/M5)
            public OrbData orb { get; set; }
            public MarketRegimeInfo market { get; set; }
            public PositionInfo position { get; set; }
            public SessionInfo session { get; set; }
            public int loss_streak { get; set; }
            public double day_pnl { get; set; }
            public int trades_today { get; set; }
            
            public string account_number { get; set; }
            public string account_type { get; set; }
            public string account_label { get; set; }
            public double account_balance { get; set; }
            public string account_currency { get; set; }
            public double account_equity { get; set; }
            public double account_margin { get; set; }
        }

        public class AgentDecision
        {
            public string action { get; set; }  // BUY, SELL, CLOSE_ALL, HOLD, ADJUST
            public double volume_lots { get; set; }
            public double sl_pips { get; set; }
            public double tp_pips { get; set; }
            public double new_sl_pips { get; set; }  // for ADJUST action
            public double new_sl_price { get; set; }
            public double new_tp_price { get; set; }
            public string reason { get; set; }
        }

        private Bars _macroBars;

        // ---- Macro TMS bias stabilisation (closed H1 bars only) ----
        private TmsSignals _macroTmsCache;
        private DateTime _macroTmsCacheBucket = DateTime.MinValue;
        private string _lastConfirmedMacroBias;          // cross-lock bias; null = chua co cross nao
        private DateTime _lastMacroFlipBarTime = DateTime.MinValue;
        // Cross-lock source bar (absolute H1 time) so the age survives scan-window rollover
        private string _lastMacroCrossDir;
        private DateTime _lastMacroCrossBarTime = DateTime.MinValue;

        // ---- Indicator Storage ----
        private IndicatorDataSeries _haOpen, _haHigh, _haLow, _haClose;
        private AverageTrueRange _atr;
        private ExponentialMovingAverage _ema;
        private IndicatorDataSeries _rsiSeries, _redSeries;
        private IndicatorDataSeries _rawK, _kSeries, _dSeries;
        private double _avgGain, _avgLoss, _gainSum, _lossSum;
        private int _lastProcessedIndex = -1;
        private DateTime _lastProcessedBarTime = DateTime.MinValue;

        // ---- TMS Signal Tracking ----
        private int _lastCrossBar = -1;
        private int _lastCrossDir = 0;

        // ---- ORB State ----
        private double _orHigh = double.MinValue;
        private double _orLow = double.MaxValue;
        private bool _orComplete;
        private string _breakoutDir;
        private double _breakoutPrice;
        private int _breakoutBar = -1;
        private string _lastOrbDate;

        // ---- Loss Streak Tracking ----
        private int _lossStreak = 0;
        private int _lastClosedTradeDay = -1;

        // ---- Post-TP Gate State ----
        private bool _postTpGateActive = false;
        private string _postTpGateSide = null;
        private double _postTpExtremePrice = 0;
        private double _dayPnl = 0;
        private int _tradesToday = 0;

        // ---- Position Memory (MFE tracking) ----
        private Dictionary<int, double> _positionMfe = new Dictionary<int, double>();
        private Dictionary<int, int> _positionEntryBar = new Dictionary<int, int>();
        private Dictionary<int, double> _positionInitialRiskPips = new Dictionary<int, double>();

        private HashSet<int> _breakevenApplied = new HashSet<int>();
        // ---- Giveback / Post-TP Gate tuning ----
        // Arming floors and the minimum captured move; see CheckMaxGiveback() / OnPositionClosed().
        private const double GivebackArmAtrFraction = 0.4;
        private const double GivebackArmRiskFraction = 0.5;
        private const double GivebackArmPeakAtr = 1.5;
        private const double Tier2TpFraction = 0.65;
        private const double PostTpGateMinExitAtr = 0.5;
        #endregion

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

        private object GetAccountPayload()
        {

            return new
            {
                account_number = Account.Number.ToString(),
                account_type = Account.IsLive ? "live" : "demo",
                account_label = string.IsNullOrWhiteSpace(AccountLabel) ? null : AccountLabel.Trim(),
                account_balance = Account.Balance,
                account_currency = _accountCurrency,
                account_equity = DashboardEquity()
            };
        }

        // Deposit currency ("JPY", "USD"), read once on the cBot thread and sent with every
        // account report so the dashboard shows money in the account's own currency.
        private string _accountCurrency;

        protected override void OnStart()
        {
            _accountCurrency = Account.Asset?.Name;
            if (!string.IsNullOrWhiteSpace(BotId))
            {
                BotId = BotId.Trim().Trim('"', '\'', '“', '”', '‘', '’', '`');
                if (BotId.Contains(" --"))
                    BotId = BotId.Substring(0, BotId.IndexOf(" --")).Trim();
            }
            if (!string.IsNullOrWhiteSpace(ApiUrl))
            {
                ApiUrl = ApiUrl.Trim().Trim('"', '\'', '“', '”', '‘', '’', '`');
            }
            if (!string.IsNullOrWhiteSpace(AccountLabel))
            {
                AccountLabel = AccountLabel.Trim().Trim('"', '\'', '“', '”', '‘', '’', '`');
            }

            // uvicorn closes an idle keep-alive connection after 5 s, while .NET keeps it pooled for a
            // minute and can reuse it just as the server closes it: a lost position report on
            // 2026-09-24. Retire idle connections first.
            _httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(4) });
            _httpClient.Timeout = TimeSpan.FromSeconds(180);
            _macroBars = MarketData.GetBars(TmsTimeFrame);

            _haOpen = CreateDataSeries();
            _haHigh = CreateDataSeries();
            _haLow = CreateDataSeries();
            _haClose = CreateDataSeries();

            _rsiSeries = CreateDataSeries();
            _redSeries = CreateDataSeries();
            _rawK = CreateDataSeries();
            _kSeries = CreateDataSeries();
            _dSeries = CreateDataSeries();

            Positions.Closed += OnPositionClosed;
            RestoreDayStats();
            RestoreBotState();

            // Sync account balance & equity to server immediately on start
            _ = SendAccountHeartbeatAsync();

            if (ShowLogs) Print($"AiAgentBot started | TF={TimeFrame.Name} | Session={SessionName}");
            _ema = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaPeriod);
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Simple);

            StartTickStream();
            StartCommandPoll();
        }
        protected override void OnStop()
        {
            StopTickStream();
            StopCommandPoll();
        }
        protected override void OnTick()
        {
            // Update MFE for all open positions every tick
            UpdatePositionMemory();

            // Auto exit management (breakeven + trailing)
            ManageExits();

            // Max giveback guard
            CheckMaxGiveback();

            // Session end close
            CheckSessionEnd();

            // Publish the latest prices/P&L for the tick stream (throttled inside)
            PublishTickFrame();
        }

        /// <summary>Index of the bar that has just closed. Inside OnBarClosed the last bar is
        /// normally the one that closed (the newly opened bar is omitted from Bars), but live it
        /// can already be the new forming bar (2026-09-23). A bar whose full span has not elapsed
        /// on the server clock is still forming, so the closed one is the bar before it.</summary>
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

        protected override void OnBarClosed()
        {
            try
            {
                int index = ClosedBarIndex();
                if (index < 0) return;

                // A broker reconnect can re-publish the bar series: it may come back shorter, or as a
                // rolling window whose Count stops growing. An absolute index then no longer points at
                // the bar that was processed last, and the old `index <= _lastProcessedIndex` guard
                // returned silently for the rest of the session (2026-09-14: every TMS bot froze after
                // the Sunday reconnect while its container stayed healthy and logged in). Anchor "the
                // last processed bar" on the bar's open time instead of on a numeric index.
                var newestBarTime = Bars[index].OpenTime;
                if (_lastProcessedIndex >= 0 && newestBarTime == _lastProcessedBarTime) return;

                int replayFrom = _lastProcessedIndex + 1;
                if (replayFrom > index)
                {
                    // Re-published / shorter series: rebuild the indicator state from bar 0, exactly the
                    // path a fresh start takes. This is what lets a wedged bot recover on the next bar.
                    if (ShowLogs) Print($"[BarSeries] Series re-published (Count={Bars.Count}, lastProcessed={_lastProcessedIndex}). Rebuilding indicators from bar 0.");
                    replayFrom = 0;
                }

                for (int i = replayFrom; i <= index; i++)
                {
                    UpdateHeikinAshi(i);
                    UpdateTdi(i);
                    UpdateStoch(i);
                    UpdateOrb(i);
                }
                _lastProcessedIndex = index;
                _lastProcessedBarTime = newestBarTime;

                if (index < 2) return;

                UpdateLossStreak();
                var session = GetSessionInfo();

                // Cross tracking must run on EVERY closed bar, in session or not:
                // GetTmsSignals is the only writer of _lastCrossBar/_lastCrossDir. Gating it
                // behind the Cost Gate made the bot blind to crosses before the open (TDI
                // cross up at 12:45 for a 13:00 NY session), so the first bars of the session
                // ran on yesterday's direction and the snapshot reported the wrong bias.
                // This is pure arithmetic over cached bars - only the HTTP send needs gating.
                var chartTms = GetTmsSignals(index);

                // Cost Gate: Nếu không có vị thế mở và ngoài phiên (hoặc phiên sắp kết thúc), không cần gửi request
                if (GetBotPositions().Length == 0 && (!session.is_trading_time || session.phase == "closed" || session.phase == "ending"))
                {
                    return;
                }

                var macroTms = GetMacroTmsSignals();
                
                CheckPostTpGateRelease(macroTms, chartTms);

                // Pre-fill Gate state into Macro TMS to pass to AI Server
                macroTms.post_tp_gate_active = _postTpGateActive;
                macroTms.post_tp_gate_side = _postTpGateSide;

                double currentAtrVal = _atr != null && !double.IsNaN(_atr.Result.LastValue) && _atr.Result.LastValue > 0 ? _atr.Result.LastValue : 10 * Symbol.PipSize;
                double atrInPipsVal = currentAtrVal / Symbol.PipSize;

                var snapshot = new MarketSnapshot
                {
                    bot_id = BotId,
                    symbol = SymbolName,
                    timeframe = TimeFrame.Name,
                    tms_timeframe = TmsTimeFrame.Name,
                    ask = Symbol.Ask,
                    bid = Symbol.Bid,
                    atr_pips = Math.Round(atrInPipsVal, 1),
                    day_pnl = Math.Round(_dayPnl, 2),
                    trades_today = _tradesToday,
                    loss_streak = _lossStreak,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? null : AccountLabel.Trim(),
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity(),
                    account_margin = Account.Margin,
                    bars = new List<BarData>
                    {
                        GetBarData(index),
                        GetBarData(index - 1),
                        GetBarData(index - 2)
                    },
                    tms = macroTms,
                    chart_tms = chartTms,
                    orb = GetOrbData(index),
                    market = GetMarketRegime(index),
                    position = GetPositionInfo(index),
                    session = GetSessionInfo()
                };

                string jsonPayload = JsonSerializer.Serialize(snapshot);
                _ = AskAgentAsync(jsonPayload);
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[Error in OnBarClosed] {ex.Message}");
            }
        }

        private BarData GetBarData(int idx)
        {
            bool isGreen = _haClose[idx] > _haOpen[idx];
            return new BarData
            {
                ha_color = isGreen ? "Green" : "Red",
                tdi_green = double.IsNaN(_rsiSeries[idx]) ? 50 : Math.Round(_rsiSeries[idx], 2),
                tdi_red = double.IsNaN(_redSeries[idx]) ? 50 : Math.Round(_redSeries[idx], 2),
                stoch_k = double.IsNaN(_kSeries[idx]) ? 50 : Math.Round(_kSeries[idx], 2),
                stoch_d = double.IsNaN(_dSeries[idx]) ? 50 : Math.Round(_dSeries[idx], 2)
            };
        }

        // ==========================================
        // TMS SIGNAL COMPUTATION
        // ==========================================

        private TmsSignals GetTmsSignals(int i)
        {
            // EMA 5 Filter
            double emaValue = _ema.Result[i];
            double currentPrice = Bars.ClosePrices[i];
            bool aboveEma = currentPrice > emaValue && _haClose[i] > emaValue;
            bool belowEma = currentPrice < emaValue && _haClose[i] < emaValue;

            double g = _rsiSeries[i];
            double g1 = _rsiSeries[i - 1];
            double g2 = i >= 2 ? _rsiSeries[i - 2] : g1;
            double r = _redSeries[i];
            double r1 = _redSeries[i - 1];
            double k = _kSeries[i];
            double d = _dSeries[i];

            if (double.IsNaN(g) || double.IsNaN(r))
            {

                return new TmsSignals { bias = "NEUTRAL", tdi_level = "neutral", green_tf_value = 50, green_tf_slope = 0 };
            }

            // HA color changes
            bool haGreen = _haClose[i] > _haOpen[i];
            bool haGreenP1 = _haClose[i - 1] > _haOpen[i - 1];
            bool haGreenP2 = i >= 2 ? (_haClose[i - 2] > _haOpen[i - 2]) : haGreenP1;
            bool haTurnedGreen = (haGreen && !haGreenP1) || (haGreenP1 && !haGreenP2);
            bool haTurnedRed = (!haGreen && haGreenP1) || (!haGreenP1 && haGreenP2);

            // TDI cross detection
            bool crossUp = g1 <= r1 && g > r;
            bool crossDn = g1 >= r1 && g < r;

            if (crossUp) { _lastCrossBar = i; _lastCrossDir = 1; }
            else if (crossDn) { _lastCrossBar = i; _lastCrossDir = -1; }
            
            int barsSinceCross = _lastCrossBar >= 0 ? i - _lastCrossBar : 999;
            
            bool stochBull = k > d;
            bool stochBear = k < d;
            
            bool angleOkLong = IsGoodAngle(g, g1, g2, isLong: true);
            bool angleOkShort = IsGoodAngle(g, g1, g2, isLong: false);
            
            bool withinWindow = barsSinceCross >= 1 && barsSinceCross <= MaxBarsAfterCross;
            
            bool longEntry = _lastCrossDir == 1 && withinWindow && haTurnedGreen && stochBull && angleOkLong && aboveEma;
            bool shortEntry = _lastCrossDir == -1 && withinWindow && haTurnedRed && stochBear && angleOkShort && belowEma;


            bool exitLong, exitShort;
            string exitReason;
            CheckExit(g, g1, g2, r, r1, aboveEma, belowEma, haGreen, haTurnedRed, haTurnedGreen, out exitLong, out exitShort, out exitReason);
            string tdiLevel = "neutral";
            if (g < 32) tdiLevel = "oversold";
            else if (g > 68) tdiLevel = "overbought";

            string bias = _lastCrossDir == 1 ? "BULLISH" : _lastCrossDir == -1 ? "BEARISH" : "NEUTRAL";
            string crossDir = _lastCrossDir == 1 ? "up" : _lastCrossDir == -1 ? "down" : null;

            // TF Green State: current value + slope (momentum direction)
            double greenTfValue = Math.Round(g, 2);
            double greenTfSlope = Math.Round(g - g1, 3);
            // TDI Bounce Detection (dnse-kash): Green approached Red then bounced back along original trend with price structure validation
            double distCurr = Math.Abs(g - r);
            double distPrev = Math.Abs(g1 - r1);
            bool bounceBull = BounceTradeEnabled && (g > r) && (g > g1) && (distPrev <= BounceDistanceThreshold) && (distCurr > distPrev) && aboveEma && !haTurnedRed;
            bool bounceBear = BounceTradeEnabled && (g < r) && (g < g1) && (distPrev <= BounceDistanceThreshold) && (distCurr > distPrev) && belowEma && !haTurnedGreen;

            return new TmsSignals
            {
                bias = bias,
                bars_since_cross = barsSinceCross,
                cross_direction = crossDir,
                cross_up = crossUp,
                cross_down = crossDn,
                ha_turned_green = haTurnedGreen,
                price_above_ema = aboveEma,
                price_below_ema = belowEma,
                ha_turned_red = haTurnedRed,
                stoch_bull = stochBull,
                stoch_bear = stochBear,
                angle_ok_long = angleOkLong,
                angle_ok_short = angleOkShort,
                within_window = withinWindow,
                long_entry = longEntry,
                short_entry = shortEntry,
                exit_long = exitLong,
                exit_short = exitShort,
                exit_reason = exitReason,
                tdi_level = tdiLevel,
                green_tf_value = greenTfValue,
                green_tf_slope = greenTfSlope,
                tdi_bounce_bull = bounceBull,
                tdi_bounce_bear = bounceBear
            };
        }

        // ==========================================
        // MACRO TMS (H1 / H4 / Multi-Timeframe)
        // ==========================================

        private TmsSignals GetMacroTmsSignals()
        {
            if (_macroBars == null || _macroBars.Count < RsiPeriod + RedPeriod + 35)
            {
                return new TmsSignals { bias = "NEUTRAL", tdi_level = "neutral", green_tf_value = 50, green_tf_slope = 0 };
            }

            int count = _macroBars.Count;

            // Recompute only when a new H1 bucket starts (i.e. a bar just closed); the forming
            // H1 bar is never used for the bias, so it cannot whip-saw within the hour.
            DateTime bucket = _macroBars[count - 1].OpenTime;
            if (_macroTmsCache != null && bucket == _macroTmsCacheBucket)
            {
                return _macroTmsCache;
            }
            int lookback = Math.Min(count, 120);
            int startIdx = count - lookback;

            // 1. Calculate Heikin Ashi on Macro Bars
            double[] haOpen = new double[lookback];
            double[] haClose = new double[lookback];
            double[] haHigh = new double[lookback];
            double[] haLow = new double[lookback];

            for (int k = 0; k < lookback; k++)
            {
                int bIdx = startIdx + k;
                if (k == 0)
                {
                    haOpen[k] = (_macroBars[bIdx].Open + _macroBars[bIdx].Close) / 2.0;
                }
                else
                {
                    haOpen[k] = (haOpen[k - 1] + haClose[k - 1]) / 2.0;
                }

                haClose[k] = (_macroBars[bIdx].Open + _macroBars[bIdx].High + _macroBars[bIdx].Low + _macroBars[bIdx].Close) / 4.0;
                haHigh[k] = Math.Max(_macroBars[bIdx].High, Math.Max(haOpen[k], haClose[k]));
                haLow[k] = Math.Min(_macroBars[bIdx].Low, Math.Min(haOpen[k], haClose[k]));
            }

            // 2. Calculate RSI on Heikin Ashi Closes
            double[] rsi = new double[lookback];
            double avgGain = 0, avgLoss = 0;
            for (int k = 0; k < lookback; k++)
            {
                if (k == 0) { rsi[k] = 50; continue; }
                double delta = haClose[k] - haClose[k - 1];
                double gain = Math.Max(delta, 0);
                double loss = Math.Max(-delta, 0);

                if (k <= RsiPeriod)
                {
                    avgGain += gain;
                    avgLoss += loss;
                    if (k == RsiPeriod)
                    {
                        avgGain /= RsiPeriod;
                        avgLoss /= RsiPeriod;
                        rsi[k] = avgLoss == 0 ? 100 : 100 - (100 / (1 + avgGain / avgLoss));
                    }
                    else
                    {
                        rsi[k] = 50;
                    }
                }
                else
                {
                    avgGain = (avgGain * (RsiPeriod - 1) + gain) / RsiPeriod;
                    avgLoss = (avgLoss * (RsiPeriod - 1) + loss) / RsiPeriod;
                    rsi[k] = avgLoss == 0 ? 100 : 100 - (100 / (1 + avgGain / avgLoss));
                }
            }

            // 3. Calculate TDI Red Line (SMA of RSI over RedPeriod)
            double[] red = new double[lookback];
            for (int k = 0; k < lookback; k++)
            {
                if (k < RedPeriod)
                {
                    red[k] = rsi[k];
                }
                else
                {
                    double sum = 0;
                    for (int j = k - RedPeriod + 1; j <= k; j++) sum += rsi[j];
                    red[k] = sum / RedPeriod;
                }
            }

            // 4. Calculate Stochastic on Macro Bars
            double[] stochK = new double[lookback];
            double[] stochD = new double[lookback];
            double[] rawK = new double[lookback];

            for (int k = 0; k < lookback; k++)
            {
                double lowest = double.MaxValue, highest = double.MinValue;
                for (int j = k - StochKPeriod + 1; j <= k; j++)
                {
                    if (j < 0) continue;
                    if (haLow[j] < lowest) lowest = haLow[j];
                    if (haHigh[j] > highest) highest = haHigh[j];
                }
                rawK[k] = highest > lowest ? 100 * (haClose[k] - lowest) / (highest - lowest) : 50;

                if (k >= StochSlowing - 1)
                {
                    double sum = 0;
                    for (int j = k - StochSlowing + 1; j <= k; j++) sum += rawK[j];
                    stochK[k] = sum / StochSlowing;
                }
                else stochK[k] = 50;

                if (k >= StochSlowing + StochDPeriod - 2)
                {
                    double sum = 0;
                    for (int j = k - StochDPeriod + 1; j <= k; j++) sum += stochK[j];
                    stochD[k] = sum / StochDPeriod;
                }
                else stochD[k] = 50;
            }

            // Use the last CLOSED H1 bar only (the final element is the forming bar).
            int last = lookback - 2;
            int prev = lookback - 3;
            if (prev < 1)
            {
                return new TmsSignals { bias = "NEUTRAL", tdi_level = "neutral", green_tf_value = 50, green_tf_slope = 0 };
            }

            double g = rsi[last];
            double g1 = rsi[prev];
            double g2 = last >= 2 ? rsi[last - 2] : g1;
            double r = red[last];
            double r1 = red[prev];

            bool haGreen = haClose[last] > haOpen[last];
            bool haGreenP1 = haClose[prev] > haOpen[prev];
            bool haTurnedGreen = haGreen && !haGreenP1;
            bool haTurnedRed = !haGreen && haGreenP1;

            bool stochBull = stochK[last] > stochD[last];
            bool stochBear = stochK[last] < stochD[last];

            DateTime closedMacroTime = _macroBars[count - 2].OpenTime;

            // ---- Cross-lock bias (dnse-kash port) ----
            // Bias = the MOST RECENT CONFIRMED TDI cross (Green/Red cross confirmed on the same
            // bar by Heikin-Ashi direction + Stochastic) and is HELD until the next confirmed
            // reverse cross. There is no "lines intertwined" NEUTRAL bias: NEUTRAL is reported
            // only while no confirmed cross exists at all (insufficient history).
            for (int k = last; k >= 1; k--)
            {
                bool crossUp = rsi[k - 1] <= red[k - 1] && rsi[k] > red[k];
                bool crossDn = rsi[k - 1] >= red[k - 1] && rsi[k] < red[k];
                if (crossUp && haClose[k] > haOpen[k] && stochK[k] > stochD[k])
                {
                    _lastMacroCrossDir = "up";
                    _lastMacroCrossBarTime = _macroBars[startIdx + k].OpenTime;
                    break;
                }
                if (crossDn && haClose[k] < haOpen[k] && stochK[k] < stochD[k])
                {
                    _lastMacroCrossDir = "down";
                    _lastMacroCrossBarTime = _macroBars[startIdx + k].OpenTime;
                    break;
                }
            }

            // Age is measured against the locked cross bar, so it stays exact once the cross
            // scrolls out of the scan window (the bias is still held).
            int macroBarsSinceCross = _lastMacroCrossBarTime != DateTime.MinValue
                ? Math.Max(0, (int)Math.Round((closedMacroTime - _lastMacroCrossBarTime).TotalHours))
                : 999;
            string macroCrossDir = _lastMacroCrossDir;

            string bias = macroCrossDir == "up" ? "BULLISH"
                        : macroCrossDir == "down" ? "BEARISH"
                        : "NEUTRAL";

            // ---- Bias hysteresis: no directional flip without separation + lockout ----
            string candidateBias = bias;
            bool separationOk = Math.Abs(g - r) >= MinTdiFlipSeparation;
            bool lockoutOk = _lastMacroFlipBarTime == DateTime.MinValue
                             || (closedMacroTime - _lastMacroFlipBarTime).TotalHours >= MinBarsBetweenFlips;

            if (candidateBias == "NEUTRAL")
            {
                // No confirmed cross in the window: hold the locked bias instead of inventing a
                // NEUTRAL state - the cross lock is held until the next confirmed reverse cross.
                bias = _lastConfirmedMacroBias ?? "NEUTRAL";
            }
            else if (candidateBias == _lastConfirmedMacroBias)
            {
                // unchanged
            }
            else if (_lastConfirmedMacroBias == null || (separationOk && lockoutOk))
            {
                _lastConfirmedMacroBias = candidateBias;
                _lastMacroFlipBarTime = closedMacroTime;
            }
            else
            {
                bias = _lastConfirmedMacroBias; // premature flip ignored
                if (ShowLogs)
                {
                    Print($"[TMS Hysteresis] {candidateBias} flip ignored (|G-R|={Math.Abs(g - r):F2} vs min {MinTdiFlipSeparation:F1}, " +
                          $"last flip {(_lastMacroFlipBarTime == DateTime.MinValue ? "n/a" : _lastMacroFlipBarTime.ToString("MM-dd HH:mm"))}, " +
                          $"lockout {MinBarsBetweenFlips}h) - holding {bias}");
                }
            }

            bool crossUpNow = g1 <= r1 && g > r;
            bool crossDnNow = g1 >= r1 && g < r;

            string tdiLevel = "neutral";
            if (g < 32) tdiLevel = "oversold";
            else if (g > 68) tdiLevel = "overbought";
            // Macro TDI Bounce Detection
            double macroDistCurr = Math.Abs(g - r);
            double macroDistPrev = Math.Abs(g1 - r1);
            bool macroBounceBull = BounceTradeEnabled && (g > r) && (g > g1) && (macroDistPrev <= BounceDistanceThreshold) && (macroDistCurr > macroDistPrev) && !haTurnedRed;
            bool macroBounceBear = BounceTradeEnabled && (g < r) && (g < g1) && (macroDistPrev <= BounceDistanceThreshold) && (macroDistCurr > macroDistPrev) && !haTurnedGreen;

            // Macro Exit signals (H1 timeframe confirmed structural reversal)
            bool macroExitLong = false;
            bool macroExitShort = false;
            string macroExitReason = "";
            if (crossDnNow || (bias == "BEARISH" && haTurnedRed))
            {
                macroExitLong = true;
                macroExitReason = crossDnNow ? "macro_tdi_cross_down" : "macro_bias_bearish";
            }
            if (crossUpNow || (bias == "BULLISH" && haTurnedGreen))
            {
                macroExitShort = true;
                macroExitReason = crossUpNow ? "macro_tdi_cross_up" : "macro_bias_bullish";
            }

            var signals = new TmsSignals
            {
                bias = bias,
                bars_since_cross = macroBarsSinceCross,
                cross_direction = macroCrossDir,
                cross_up = crossUpNow,
                cross_down = crossDnNow,
                ha_turned_green = haTurnedGreen,
                ha_turned_red = haTurnedRed,
                stoch_bull = stochBull,
                stoch_bear = stochBear,
                angle_ok_long = IsGoodAngle(g, g1, g2, isLong: true),
                angle_ok_short = IsGoodAngle(g, g1, g2, isLong: false),
                within_window = macroBarsSinceCross >= 0 && macroBarsSinceCross <= MaxBarsAfterCross,
                long_entry = bias == "BULLISH" && haGreen && stochBull,
                short_entry = bias == "BEARISH" && !haGreen && stochBear,
                exit_long = macroExitLong,
                exit_short = macroExitShort,
                exit_reason = macroExitReason,
                tdi_level = tdiLevel,
                green_tf_value = Math.Round(g, 2),
                green_tf_slope = Math.Round(g - g1, 3),
                tdi_bounce_bull = macroBounceBull,
                tdi_bounce_bear = macroBounceBear
            };

            _macroTmsCache = signals;
            SaveBotState(now: true);   // written only when the bias lock changed
            _macroTmsCacheBucket = bucket;
            return signals;
        }

        // ==========================================
        // ORB LOGIC
        // ==========================================

        private void UpdateOrb(int index)
        {
            var barTime = Bars[index].OpenTime; // Note: cAlgo Bars.OpenTime is usually in the broker's time zone or UTC depending on platform settings. Assuming UTC.
            string currentDate = barTime.ToString("yyyy-MM-dd");

            if (_lastOrbDate != currentDate)
            {
                _orHigh = double.MinValue;
                _orLow = double.MaxValue;
                _orComplete = false;
                _breakoutDir = null;
                _breakoutPrice = 0;
                _breakoutBar = -1;
                _lastOrbDate = currentDate;
            }

            // Tự động điều chỉnh giờ mở cửa theo DST (Mùa hè/Mùa đông)
            int adjustedStartHour = GetAdjustedHour(barTime, OrbStartHour, SessionDstRule);

            int barHour = barTime.Hour;
            int barMinute = barTime.Minute;
            int barTotalMinutes = barHour * 60 + barMinute;
            int orStartMinutes = adjustedStartHour * 60 + OrbStartMinute;
            int orEndMinutes = orStartMinutes + OrbOpeningRangeMinutes;

            if (barTotalMinutes >= orStartMinutes && barTotalMinutes < orEndMinutes)
            {
                if (Bars[index].High > _orHigh) _orHigh = Bars[index].High;
                if (Bars[index].Low < _orLow) _orLow = Bars[index].Low;
            }

            // Check if OR window has passed
            if (barTotalMinutes >= orEndMinutes && !_orComplete && _orHigh > double.MinValue)
            {
                double orWidthPips = (_orHigh - _orLow) / Symbol.PipSize;
                if (orWidthPips >= MinOrWidthPips)
                    _orComplete = true;
            }

            if (_orComplete && _orHigh > double.MinValue)
            {
                double buffer = OrbBufferPips * Symbol.PipSize;
                double currentClose = Bars[index].Close;

                if (currentClose > _orHigh + buffer)
                {
                    if (_breakoutDir != "up")
                    {
                        _breakoutDir = "up";
                        _breakoutPrice = currentClose;
                        _breakoutBar = index;
                        if (ShowLogs) Print($"[ORB] Breakout UP detected at {currentClose:F5} (Bar #{index})");
                    }
                }
                else if (currentClose < _orLow - buffer)
                {
                    if (_breakoutDir != "down")
                    {
                        _breakoutDir = "down";
                        _breakoutPrice = currentClose;
                        _breakoutBar = index;
                        if (ShowLogs) Print($"[ORB] Breakout DOWN detected at {currentClose:F5} (Bar #{index})");
                    }
                }
            }
        }
        private bool IsGoodAngle(double g, double g1, double g2, bool isLong)
        {
            if (MinAngleDelta <= 0) return true;
            if (isLong) return (g - g2) >= MinAngleDelta;
            else return (g2 - g) >= MinAngleDelta;
        }

        private void CheckExit(double g, double g1, double g2, double r, double r1, bool aboveEma, bool belowEma, bool haGreen, bool haTurnedRed, bool haTurnedGreen, out bool exitLong, out bool exitShort, out string reason)
        {
            // Valid Long Exit Conditions:
            // 1. Decisive TDI Cross down below Red line
            bool crossDn = (g1 >= r1 && g < r) || (g < r && (r - g) >= 0.5);
            // 2. Severe Overbought Reversal confirmation:
            //    Green was in extreme overbought (>= 68) and has dropped significantly below 60 while losing EMA5 or HA turned red
            bool overboughtExit = (g1 >= 68 || g2 >= 68) && g < 60 && (g1 - g >= 3.0) && (!aboveEma || haTurnedRed);
            // 3. Loss of Momentum below EMA: TDI Green below Red line AND price dropped below EMA5 with red candle
            bool lostMomentumLong = g < r && !aboveEma && (haTurnedRed || !haGreen);

            exitLong = crossDn || overboughtExit || lostMomentumLong;

            // Valid Short Exit Conditions:
            // 1. Decisive TDI Cross up above Red line
            bool crossUp = (g1 <= r1 && g > r) || (g > r && (g - r) >= 0.5);
            // 2. Severe Oversold Reversal confirmation:
            //    Green was in extreme oversold (<= 32) and has risen significantly above 40 while reclaiming EMA5 or HA turned green
            bool oversoldExit = (g1 <= 32 || g2 <= 32) && g > 40 && (g - g1 >= 3.0) && (!belowEma || haTurnedGreen);
            // 3. Loss of Momentum above EMA: TDI Green above Red line AND price rose above EMA5 with green candle
            bool lostMomentumShort = g > r && !belowEma && (haTurnedGreen || haGreen);

            exitShort = crossUp || oversoldExit || lostMomentumShort;

            reason = "";
            if (exitLong)
            {
                if (crossDn) reason = "tdi_cross_down";
                else if (overboughtExit) reason = "overbought_reversal";
                else if (lostMomentumLong) reason = "lost_momentum_below_ema";
            }
            else if (exitShort)
            {
                if (crossUp) reason = "tdi_cross_up";
                else if (oversoldExit) reason = "oversold_reversal";
                else if (lostMomentumShort) reason = "lost_momentum_above_ema";
            }
        }


        private OrbData GetOrbData(int index)
        {
            int barsSince = _breakoutBar >= 0 ? index - _breakoutBar : 0;
            double currentPrice = (Symbol.Ask + Symbol.Bid) / 2.0;
            double buffer = OrbBufferPips * Symbol.PipSize;

            // Breakout distance in pips
            double breakoutDistPips = 0;
            if (_breakoutDir == "up" && _orHigh > double.MinValue)
                breakoutDistPips = (currentPrice - _orHigh) / Symbol.PipSize;
            else if (_breakoutDir == "down" && _orLow < double.MaxValue)
                breakoutDistPips = (_orLow - currentPrice) / Symbol.PipSize;

            // Breakout is dead if price has re-entered the range: distance <= 0.
            // A failed breakout must not keep blocking entries for hours nor mislead the LLM
            // (negative distance would otherwise read as a massive breakout via the bounce bypass).
            string breakoutDirection = _breakoutDir;
            if (breakoutDistPips <= 0)
            {
                breakoutDirection = null;
                breakoutDistPips = 0;
            }

            bool isDecisive = breakoutDistPips >= MinDecisiveBreakoutPips;

            string pricePos = "inside";
            if (_orHigh > double.MinValue)
            {
                if (currentPrice > _orHigh + buffer) pricePos = "above";
                else if (currentPrice < _orLow - buffer) pricePos = "below";
            }

            return new OrbData
            {
                or_high = _orHigh > double.MinValue ? Math.Round(_orHigh, Symbol.Digits) : 0,
                or_low = _orLow < double.MaxValue ? Math.Round(_orLow, Symbol.Digits) : 0,
                or_mid = (_orHigh > double.MinValue && _orLow < double.MaxValue) ? Math.Round((_orHigh + _orLow) / 2, Symbol.Digits) : 0,
                or_width = (_orHigh > double.MinValue && _orLow < double.MaxValue) ? Math.Round(_orHigh - _orLow, Symbol.Digits) : 0,
                or_complete = _orComplete,
                breakout_direction = breakoutDirection,
                breakout_price = _breakoutPrice > 0 ? Math.Round(_breakoutPrice, Symbol.Digits) : 0,
                breakout_distance_pips = Math.Round(breakoutDistPips, 1),
                bars_since_breakout = barsSince,
                in_entry_window = barsSince >= 0 && barsSince <= MaxBarsAfterBreakout,
                is_decisive = isDecisive,
                price_position = pricePos
            };
        }


        private MarketRegimeInfo GetMarketRegime(int currentIndex)
        {
            var now = Server.TimeInUtc;
            int adjustedStartHour = GetAdjustedHour(now, OrbStartHour, SessionDstRule);
            DateTime sessionStartTime = now.Date.AddHours(adjustedStartHour).AddMinutes(OrbStartMinute);
            
            // Handle overnight session start if needed
            if (now < sessionStartTime && adjustedStartHour > 12)
            {
                sessionStartTime = sessionStartTime.AddDays(-1);
            }

            var sessionCloses = new List<double>();
            for (int i = 0; i <= currentIndex; i++)
            {
                if (Bars[i].OpenTime >= sessionStartTime)
                {
                    sessionCloses.Add(Bars[i].Close);
                }
            }

            if (sessionCloses.Count < 6)
            {
                return new MarketRegimeInfo
                {
                    regime = "forming",
                    er_session = null,
                    er_recent = null,
                    or_flips = 0
                };
            }

            // Kaufman Efficiency Ratio (ER)
            double Er(List<double> seq)
            {
                if (seq.Count < 2) return 0.0;
                double net = Math.Abs(seq[seq.Count - 1] - seq[0]);
                double path = 0;
                for (int j = 1; j < seq.Count; j++)
                {
                    path += Math.Abs(seq[j] - seq[j - 1]);
                }
                return path > 1e-7 ? Math.Round(net / path, 3) : 0.0;
            }

            double erSession = Er(sessionCloses);

            // Recent ER (last 12 bars = 1 hour on M5)
            int recentCount = Math.Min(12, sessionCloses.Count);
            var recentCloses = sessionCloses.GetRange(sessionCloses.Count - recentCount, recentCount);
            double erRecent = Er(recentCloses);

            // Count OR Flips (Failed breakouts closing back inside OR)
            int flips = 0;
            if (_orHigh > double.MinValue && _orLow < double.MaxValue)
            {
                string zone = null;
                foreach (var close in sessionCloses)
                {
                    string z = close > _orHigh ? "A" : (close < _orLow ? "B" : "I"); // Above, Below, Inside
                    if ((zone == "A" || zone == "B") && z == "I")
                    {
                        flips++;
                    }
                    if (z != "I")
                    {
                        zone = z;
                    }
                }
            }

            string regime = "mixed";
            if (erSession >= 0.35 || (erRecent >= 0.45 && flips <= 3))
            {
                regime = "trending";
            }
            else if (flips >= 5)
            {
                regime = "choppy";
            }
            else
            {
                regime = "mixed";
            }

            return new MarketRegimeInfo
            {
                regime = regime,
                er_session = erSession,
                er_recent = erRecent,
                or_flips = flips
            };
        }

        // ==========================================
        // POSITION MEMORY (MFE / Giveback)
        // ==========================================
        #region State across restarts
        // A restart used to start the day at 0 trades, 0 P&L and no loss streak (lifting the
        // MaxLossStreak guard for the rest of the day, and showing the AI a clean day), and to
        // forget the macro bias lock (the first bias after a start was taken without the
        // separation and lockout a flip needs). The day comes back from the account history, the
        // lock from a small state file. Live only: a backtest never reads or writes it.

        private class BotStateDoc
        {
            public string MacroTimeFrame { get; set; }
            public string ConfirmedBias { get; set; }
            public DateTime FlipBarTime { get; set; }
            public string CrossDir { get; set; }
            public DateTime CrossBarTime { get; set; }
        }

        private BotStateDoc CurrentBotState() => new BotStateDoc
        {
            MacroTimeFrame = TmsTimeFrame.Name,
            ConfirmedBias = _lastConfirmedMacroBias,
            FlipBarTime = _lastMacroFlipBarTime,
            CrossDir = _lastMacroCrossDir,
            CrossBarTime = _lastMacroCrossBarTime,
        };

        private const string BotStateDir = "/root/ctrader_data/bot_state";
        private string _lastSavedBotState;
        private DateTime _lastBotStateSaveUtc = DateTime.MinValue;
        private bool _botStateSaveErrorLogged;

        private string BotStateFile()
        {
            string name = new string((BotId + "_" + SymbolName)
                .Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_').ToArray());
            return System.IO.Path.Combine(BotStateDir, name + ".json");
        }

        /// <summary>The state the previous process left, or null (none, unreadable, or a backtest).</summary>
        private BotStateDoc LoadBotState()
        {
            if (RunningMode != RunningMode.RealTime) return null;
            string path = BotStateFile();
            try
            {
                if (!System.IO.File.Exists(path)) return null;
                return JsonSerializer.Deserialize<BotStateDoc>(System.IO.File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Print($"[State] Ignoring unreadable {path}: {ex.Message}");
                return null;
            }
        }

        /// <summary>Writes the state when it changed. `now` false (a value that moves often, such
        /// as an equity high-watermark) writes at most once a minute.</summary>
        private void SaveBotState(bool now)
        {
            if (RunningMode != RunningMode.RealTime) return;
            if (!now && (DateTime.UtcNow - _lastBotStateSaveUtc).TotalSeconds < 60) return;
            try
            {
                string json = JsonSerializer.Serialize(CurrentBotState());
                if (json == _lastSavedBotState) return;
                string path = BotStateFile();
                System.IO.Directory.CreateDirectory(BotStateDir);
                string tmp = path + ".tmp";
                System.IO.File.WriteAllText(tmp, json);
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                System.IO.File.Move(tmp, path);
                _lastSavedBotState = json;
                _lastBotStateSaveUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                if (_botStateSaveErrorLogged) return;
                _botStateSaveErrorLogged = true;
                Print($"[State] Could not save {BotStateFile()}: {ex.Message}");
            }
        }

        private void RestoreBotState()
        {
            var saved = LoadBotState();
            if (saved == null || saved.MacroTimeFrame != TmsTimeFrame.Name || string.IsNullOrEmpty(saved.ConfirmedBias)) return;
            _lastConfirmedMacroBias = saved.ConfirmedBias;
            _lastMacroFlipBarTime = saved.FlipBarTime;
            _lastMacroCrossDir = saved.CrossDir;
            _lastMacroCrossBarTime = saved.CrossBarTime;
            Print($"[State] Macro bias lock restored: {saved.ConfirmedBias} (last flip {saved.FlipBarTime:yyyy-MM-dd HH:mm}, " +
                  $"cross {saved.CrossDir ?? "none"} at {saved.CrossBarTime:yyyy-MM-dd HH:mm})");
        }

        /// <summary>Today's closed trades from the account history, counted as OnPositionClosed
        /// counts them: one per position, at its final close, in closing order.</summary>
        private void RestoreDayStats()
        {
            if (RunningMode != RunningMode.RealTime) return;
            try
            {
                DateTime today = Server.Time.Date;
                var openIds = new HashSet<int>(GetBotPositions().Select(p => p.Id));
                var finalDeal = new Dictionary<int, HistoricalTrade>();
                foreach (var deal in History)
                {
                    if (deal.Label != "AI_Agent" || deal.SymbolName != SymbolName) continue;
                    if (deal.ClosingTime.Date != today || openIds.Contains(deal.PositionId)) continue;
                    if (!finalDeal.TryGetValue(deal.PositionId, out var seen) || deal.ClosingTime > seen.ClosingTime)
                        finalDeal[deal.PositionId] = deal;
                }
                foreach (var deal in finalDeal.Values.OrderBy(d => d.ClosingTime))
                {
                    _dayPnl += deal.NetProfit;
                    _tradesToday++;
                    _lossStreak = deal.NetProfit < LossStreakThreshold ? _lossStreak + 1 : 0;
                }
                _lastClosedTradeDay = Server.Time.DayOfYear;
                if (_tradesToday > 0)
                    Print($"[State] Day restored from history: {_tradesToday} closed trade(s), P&L {_dayPnl:F2}, loss streak {_lossStreak}");
            }
            catch (Exception ex)
            {
                Print($"[State] Day stats not restored: {ex.Message}");
            }
        }

        #endregion

        private Position[] GetBotPositions()
        {
            return Positions.FindAll("AI_Agent", SymbolName);
        }

        private void UpdatePositionMemory()
        {
            var botPositions = GetBotPositions();

            // Clean up closed positions
            var closedIds = new List<int>();
            foreach (var kvp in _positionMfe)
            {
                bool found = false;
                foreach (var pos in botPositions)
                {
                    if (pos.Id == kvp.Key) { found = true; break; }
                }
                if (!found) closedIds.Add(kvp.Key);
            }
            foreach (var id in closedIds)
            {
                _positionMfe.Remove(id);
                _positionEntryBar.Remove(id);
                _positionInitialRiskPips.Remove(id);
                _breakevenApplied.Remove(id);
            }

            // Update MFE for open positions
            foreach (var pos in botPositions)
            {
                double pnlPips = GetPnlPips(pos);
                if (!_positionMfe.ContainsKey(pos.Id))
                {
                    _positionMfe[pos.Id] = pnlPips;
                    _positionEntryBar[pos.Id] = Bars.Count - 1;
                    double initRisk = 0;
                    if (pos.StopLoss != null && pos.StopLoss.Value > 0)
                    {
                        initRisk = Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize;
                    }
                    _positionInitialRiskPips[pos.Id] = initRisk;
                }
                else if (pnlPips > _positionMfe[pos.Id])
                {
                    _positionMfe[pos.Id] = pnlPips;
                }
            }
        }

        private double GetPnlPips(Position pos)
        {
            if (pos.TradeType == TradeType.Buy)
                return (Symbol.Bid - pos.EntryPrice) / Symbol.PipSize;
            else
                return (pos.EntryPrice - Symbol.Ask) / Symbol.PipSize;
        }
        private double GetAtrPips()
        {
            double currentAtr = _atr != null && !double.IsNaN(_atr.Result.LastValue) && _atr.Result.LastValue > 0
                ? _atr.Result.LastValue
                : 10 * Symbol.PipSize;
            return currentAtr / Symbol.PipSize;
        }

        private PositionInfo GetPositionInfo(int index)
        {
            var botPositions = GetBotPositions();
            if (botPositions.Length == 0) return null;

            var pos = botPositions[0];
            double pnlPips = GetPnlPips(pos);
            double mfe = _positionMfe.ContainsKey(pos.Id) ? _positionMfe[pos.Id] : 0;
            double giveback = Math.Max(0, mfe - pnlPips);
            int barsHeld = _positionEntryBar.ContainsKey(pos.Id) ? index - _positionEntryBar[pos.Id] : 0;

            return new PositionInfo
            {
                side = pos.TradeType == TradeType.Buy ? "BUY" : "SELL",
                entry_price = pos.EntryPrice,
                unrealized_pnl = Math.Round(pos.NetProfit, 2),
                unrealized_pnl_pips = Math.Round(pnlPips, 1),
                mfe_pips = Math.Round(mfe, 1),
                giveback_pips = Math.Round(giveback, 1),
                sl_price = pos.StopLoss ?? 0,
                tp_price = pos.TakeProfit ?? 0,
                bars_held = barsHeld
            };
        }

        // ==========================================
        // EXIT MANAGEMENT (Breakeven + Trailing via ATR)
        // ==========================================

        private void ManageExits()
        {
            double currentAtr = _atr != null && !double.IsNaN(_atr.Result.LastValue) && _atr.Result.LastValue > 0 
                ? _atr.Result.LastValue 
                : 10 * Symbol.PipSize;
            double atrInPips = currentAtr / Symbol.PipSize;

            double beTriggerPips = BreakevenTriggerAtr * atrInPips;
            double beOffsetPips = BreakevenOffsetAtr * atrInPips;
            double trailTriggerPips = TrailTriggerAtr * atrInPips;
            double trailDistancePips = TrailDistanceAtr * atrInPips;

            foreach (var pos in GetBotPositions())
            {
                double pnlPips = GetPnlPips(pos);
                double initialRisk = _positionInitialRiskPips.ContainsKey(pos.Id) && _positionInitialRiskPips[pos.Id] > 0
                    ? _positionInitialRiskPips[pos.Id]
                    : ((pos.StopLoss != null && pos.StopLoss.Value > 0) ? Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize : 0);
                if (initialRisk <= 0)
                {
                    initialRisk = (AtrSlMultiplier > 0 ? AtrSlMultiplier : 1.5) * atrInPips;
                }

                // Minimum 1:1 R:R floor for Breakeven:
                // Orders must be allowed to breathe ("gồng lâu hơn, R:R cần tối thiểu 1:1").
                // Breakeven moves SL only when profit >= trigger ATR AND profit >= 1:1 initial risk.
                double effectiveBeTriggerPips = Math.Max(beTriggerPips, initialRisk);

                // Breakeven: move SL to entry + offset when profit >= trigger
                if (BreakevenTriggerAtr > 0 && pnlPips >= effectiveBeTriggerPips && !_breakevenApplied.Contains(pos.Id))
                {
                    double beSl = pos.EntryPrice + (pos.TradeType == TradeType.Buy ? 1 : -1) * beOffsetPips * Symbol.PipSize;

                    bool shouldMove = pos.TradeType == TradeType.Buy
                        ? (pos.StopLoss == null || beSl > pos.StopLoss.Value)
                        : (pos.StopLoss == null || beSl < pos.StopLoss.Value);

                    if (shouldMove)
                    {
                        // The broker really does reject stops this close to market
                        // (InvalidStopLossTakeProfit). _breakevenApplied gates re-entry, so
                        // marking it before confirming would halve the position while leaving
                        // the original full-risk stop in place, permanently.
                        var beResult = pos.ModifyStopLossPrice(beSl);
                        if (beResult == null || !beResult.IsSuccessful)
                        {
                            if (ShowLogs) Print($"[BE Failed] Pos#{pos.Id} stop move to {beSl:F5} rejected: {beResult?.Error}. Will retry next tick; position left intact.");
                            continue;
                        }
                        _breakevenApplied.Add(pos.Id);
                        // Partial Close at Breakeven
                        if (PartialCloseRatio > 0 && PartialCloseRatio < 1.0)
                        {
                            double volumeToClose = Symbol.NormalizeVolumeInUnits(pos.VolumeInUnits * PartialCloseRatio);
                            double remainingVolume = pos.VolumeInUnits - volumeToClose;
                            if (volumeToClose >= Symbol.VolumeInUnitsMin && remainingVolume >= Symbol.VolumeInUnitsMin)
                            {
                                double pnlBeforePartial = pos.NetProfit;
                                var partialRes = pos.ModifyVolume(remainingVolume);
                                if (partialRes != null && partialRes.IsSuccessful)
                                {
                                    // Prefer the booked deal - it carries commission and swap, which is what
                                    // "realised P&L" has to mean for the DB. History is not always populated the
                                    // instant the call returns, so fall back to the NetProfit delta, i.e. the
                                    // unrealised P&L the closed slice was carrying.
                                    double realizedPnl = pnlBeforePartial - pos.NetProfit;
                                    try
                                    {
                                        var partialHist = History.LastOrDefault(h => h.PositionId == pos.Id);
                                        if (partialHist != null) realizedPnl = partialHist.NetProfit;
                                    }
                                    catch { }
                                    if (ShowLogs) Print($"[Partial Close] Pos#{pos.Id} closed {volumeToClose / Symbol.LotSize} lots at TP1 (BE), remaining {remainingVolume / Symbol.LotSize} lots");
                                    _ = ReportPartialClose(pos.Id, volumeToClose / Symbol.LotSize, remainingVolume / Symbol.LotSize, realizedPnl);
                                }
                                else if (ShowLogs)
                                {
                                    Print($"[Partial Close Failed] Pos#{pos.Id}: {partialRes?.Error}");
                                }
                            }
                            else if (ShowLogs)
                            {
                                Print($"[Partial Close Skipped] Pos#{pos.Id} volume ({pos.VolumeInUnits / Symbol.LotSize} lots) too small for partial close (remaining {remainingVolume / Symbol.LotSize} < min {Symbol.VolumeInUnitsMin / Symbol.LotSize}). Holding full position with BE SL.");
                            }
                        }
                        if (ShowLogs) Print($"[BE] Pos#{pos.Id} SL → {beSl:F5} (pnl={pnlPips:F1}p, trigger={effectiveBeTriggerPips:F1}p)");
                    }
                }

                // Trailing: trail SL when profit >= trail trigger
                // Position must hold and breathe: ensure trailing stop triggers only after achieving at least 1:1 R:R (1.2R buffer)
                double effectiveTrailTriggerPips = Math.Max(trailTriggerPips, initialRisk * 1.2);
                if (TrailTriggerAtr > 0 && pnlPips >= effectiveTrailTriggerPips && pos.StopLoss != null)
                {
                    double totalTpPips = 0;
                    if (pos.TakeProfit != null)
                    {
                        totalTpPips = Math.Abs(pos.TakeProfit.Value - pos.EntryPrice) / Symbol.PipSize;
                    }

                    // Tier 2 Trailing Stop: once the profit is large (see IsTier2Reached), tighten the
                    // trail from TrailDistanceAtr to Tier2TrailDistanceAtr so a big winner does not
                    // hand too much back.
                    bool isTier2Trailing = IsTier2Reached(pnlPips, atrInPips, totalTpPips);
                    double effectiveTrailDistanceAtr = isTier2Trailing
                        ? Math.Min(TrailDistanceAtr, Tier2TrailDistanceAtr)
                        : TrailDistanceAtr;

                    double effectiveTrailDistancePips = effectiveTrailDistanceAtr * atrInPips;
                    // The broker holds the stop rounded to Symbol.Digits. An unrounded candidate
                    // (10712.73643 vs 10712.74) re-sent the stop already in place and got
                    // InvalidRequest, and chasing every tick sent a modify per tick. Round first,
                    // then move only when the stop gains a tenth of the trail distance.
                    double minTrailStep = Math.Max(Symbol.TickSize, 0.1 * effectiveTrailDistancePips * Symbol.PipSize);
                    double trailSl;
                    if (pos.TradeType == TradeType.Buy)
                    {
                        trailSl = Math.Round(Symbol.Bid - effectiveTrailDistancePips * Symbol.PipSize, Symbol.Digits);
                        if (trailSl - pos.StopLoss.Value >= minTrailStep && trailSl < Symbol.Bid)
                            ApplyTrailingStop(pos, trailSl, isTier2Trailing, effectiveTrailDistancePips, pnlPips);
                    }
                    else
                    {
                        trailSl = Math.Round(Symbol.Ask + effectiveTrailDistancePips * Symbol.PipSize, Symbol.Digits);
                        if (pos.StopLoss.Value - trailSl >= minTrailStep && trailSl > Symbol.Ask)
                            ApplyTrailingStop(pos, trailSl, isTier2Trailing, effectiveTrailDistancePips, pnlPips);
                    }
                }
            }
        }

        private void ApplyTrailingStop(Position pos, double trailSl, bool isTier2Trailing, double trailDistancePips, double pnlPips)
        {
            var result = pos.ModifyStopLossPrice(trailSl);
            if (result == null || !result.IsSuccessful)
            {
                if (ShowLogs) Print($"[Trailing Failed] Pos#{pos.Id} stop move to {trailSl:F5} rejected: {result?.Error}. Existing stop kept.");
                return;
            }
            if (isTier2Trailing && ShowLogs)
                Print($"[Trailing Tier 2] Pos#{pos.Id} tightened SL → {trailSl:F5} (dist={trailDistancePips:F1}p / pnl={pnlPips:F1}p)");
        }

        private void CheckMaxGiveback()
        {
            double atrInPips = GetAtrPips();
            double maxGivebackPips = MaxGivebackAtr > 0 ? MaxGivebackAtr * atrInPips : double.MaxValue;

            foreach (var pos in GetBotPositions())
            {
                if (!_positionMfe.ContainsKey(pos.Id)) continue;
                double mfe = _positionMfe[pos.Id];
                
                // Giveback protection arms once the trade has reached meaningful profit.
                // Arm only after the peak has cleared the Break-Even trigger AND half of the initial risk.
                // Crucially, use the cached INITIAL risk; using dynamic pos.StopLoss caused the risk floor
                // to collapse to near-zero as soon as Break-Even moved SL to entry + 0.7p.
                double activationThreshold = GivebackArmAtrFraction * atrInPips;
                if (BreakevenTriggerAtr > 0)
                {
                    activationThreshold = Math.Max(activationThreshold, BreakevenTriggerAtr * atrInPips);
                }
                
                double initialRisk = _positionInitialRiskPips.ContainsKey(pos.Id) && _positionInitialRiskPips[pos.Id] > 0
                    ? _positionInitialRiskPips[pos.Id]
                    : ((pos.StopLoss != null && pos.StopLoss.Value > 0) ? Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize : 0);
                if (initialRisk > 0)
                {
                    activationThreshold = Math.Max(activationThreshold, initialRisk * GivebackArmRiskFraction);
                }

                // Arm Giveback ONLY after the trade has reached meaningful profit.
                activationThreshold = Math.Max(activationThreshold, Math.Max(GivebackArmMinPips, GivebackArmPeakAtr * atrInPips));

                if (mfe < activationThreshold) continue;

                double pnlPips = GetPnlPips(pos);
                double giveback = mfe - pnlPips;

                // 1. Percentage-based MFE Giveback Guard.
                // Tier 1 (Normal profit): Allow at least 45% giveback (locks in at least 55% of peak profit)
                // to grant breathing room for normal price retracements.
                // Tier 2 (Large profit, see IsTier2Reached): tighten the allowed giveback to
                // Tier2GivebackMfeRatio to lock in most of the peak gain.
                double effectiveMfeRatio = MaxGivebackMfeRatio > 0 ? Math.Max(MaxGivebackMfeRatio, 0.45) : 0;

                double totalTpPips = 0;
                if (pos.TakeProfit != null)
                {
                    totalTpPips = Math.Abs(pos.TakeProfit.Value - pos.EntryPrice) / Symbol.PipSize;
                }

                bool isTier2Giveback = IsTier2Reached(mfe, atrInPips, totalTpPips);
                if (isTier2Giveback)
                {
                    effectiveMfeRatio = Tier2GivebackMfeRatio;
                }

                if (effectiveMfeRatio > 0 && giveback >= (mfe * effectiveMfeRatio))
                {
                    string tierLabel = isTier2Giveback ? "Tier 2" : "Tier 1";
                    CloseWithReason(pos, $"Giveback Lock ({tierLabel}, {effectiveMfeRatio:P0} of MFE)");
                    if (ShowLogs) Print($"[Giveback % {tierLabel}] Pos#{pos.Id} locked profit: gave back {giveback:F1}p (>= {effectiveMfeRatio:P0} of peak MFE {mfe:F1}p, now={pnlPips:F1}p)");
                    continue;
                }

                // 2. ATR-based Giveback Guard
                if (MaxGivebackAtr > 0 && giveback >= maxGivebackPips)
                {
                    CloseWithReason(pos, "Giveback Lock (ATR)");
                    if (ShowLogs) Print($"[Giveback ATR] Pos#{pos.Id} closed: gave back {giveback:F1}p (Max={maxGivebackPips:F1}p) from peak profit MFE={mfe:F1}p (now={pnlPips:F1}p)");
                }
            }
        }

        /// <summary>
        /// Tier 2 = a large profit: Tier2TriggerAtr x ATR, Tier2TriggerPips, or Tier2TpFraction of the
        /// take profit, whichever is reached first. Shared by the trailing stop and the giveback lock.
        /// </summary>
        private bool IsTier2Reached(double profitPips, double atrInPips, double totalTpPips)
        {
            return (Tier2TriggerAtr > 0 && profitPips >= Tier2TriggerAtr * atrInPips)
                || (Tier2TriggerPips > 0 && profitPips >= Tier2TriggerPips)
                || (totalTpPips > 0 && profitPips >= Tier2TpFraction * totalTpPips);
        }

        private SessionInfo GetSessionInfo()
        {
            var now = Server.TimeInUtc;  // Use explicit UTC
            int nowMinutes = now.Hour * 60 + now.Minute;

            int adjustedStartHour = GetAdjustedHour(now, OrbStartHour, SessionDstRule);
            int adjustedEndHour = GetAdjustedHour(now, SessionEndHour, SessionDstRule);

            int sessionStart = adjustedStartHour * 60 + OrbStartMinute;
            int sessionEnd = adjustedEndHour * 60 + SessionEndMinute;

            // If session end is 0, use a default 9-hour session from start
            if (SessionEndHour == 0) sessionEnd = sessionStart + 540;

            // Handle overnight session crossing midnight
            bool isOvernight = sessionStart > sessionEnd;
            bool isActive;
            
            if (isOvernight)
                isActive = nowMinutes >= sessionStart || nowMinutes < sessionEnd;
            else
                isActive = nowMinutes >= sessionStart && nowMinutes < sessionEnd;

            int minutesToEnd = isActive ? (isOvernight && nowMinutes >= sessionStart ? (1440 - nowMinutes + sessionEnd) : sessionEnd - nowMinutes) : 0;
            bool isEnding = isActive && minutesToEnd <= 15;

            string phase;
            if (!isActive && (isOvernight ? (nowMinutes >= sessionEnd && nowMinutes < sessionStart) : nowMinutes < sessionStart)) phase = "pre";
            else if (isActive && !isEnding) phase = "active";
            else if (isEnding) phase = "ending";
            else phase = "closed";

            return new SessionInfo
            {
                session_name = SessionName,
                phase = phase,
                minutes_to_end = Math.Max(0, minutesToEnd),
                is_trading_time = isActive
            };
        }

        private void CheckSessionEnd()
        {
            if (SessionEndHour == 0) return;
            var botPositions = GetBotPositions();
            if (botPositions.Length == 0) return;

            var session = GetSessionInfo();
            
            // EOD Force-Flatten (Safety net theo mô hình dnse-kash): Đóng toàn bộ lệnh khi phiên kết thúc
            if (!session.is_trading_time)
            {
                foreach (var pos in botPositions)
                {
                    var result = CloseWithReason(pos, "Session End (EOD flatten)");
                    if (result == null || !result.IsSuccessful)
                    {
                        Print($"[EOD Force-Flatten] Could not close Pos#{pos.Id}: " +
                              $"{(result != null ? result.Error.ToString() : "no result")}; will retry");
                    }
                    else if (ShowLogs)
                    {
                        Print($"[EOD Force-Flatten] Pos#{pos.Id} closed outside trading session (phase={session.phase}, UTC={Server.TimeInUtc:HH:mm:ss})");
                    }
                }
            }
        }

        // ==========================================
        // LOSS STREAK TRACKING
        // ==========================================

        private void UpdateLossStreak()
        {
            int today = Server.Time.DayOfYear;
            if (_lastClosedTradeDay != today && _lastClosedTradeDay != -1)
            {
                _lossStreak = 0;
                _dayPnl = 0;
                _tradesToday = 0;
            }
            _lastClosedTradeDay = today;
        }

        // ==========================================
        // CLOSE REASON + P&L AT SL/TP (dashboard reporting)
        // ==========================================
        // cTrader's own reason wins for broker-side exits (StopLoss, TakeProfit, StopOut). A plain
        // "Closed" means this bot (or a human) closed it, so the rule that called the close is
        // recorded here just before the call and reported instead.
        private readonly Dictionary<int, string> _closeReasons = new Dictionary<int, string>();

        private TradeResult CloseWithReason(Position pos, string reason)
        {
            _closeReasons[pos.Id] = reason;
            return pos.Close();
        }

        private string ResolveCloseReason(PositionClosedEventArgs args)
        {
            var pos = args.Position;
            string botReason;
            bool hasBotReason = _closeReasons.TryGetValue(pos.Id, out botReason);
            _closeReasons.Remove(pos.Id);

            switch (args.Reason)
            {
                case PositionCloseReason.TakeProfit:
                    return "Take Profit";
                case PositionCloseReason.StopLoss:
                    // A stop at or beyond entry was moved there by break-even / trailing.
                    bool lockedIn = pos.StopLoss.HasValue && (pos.TradeType == TradeType.Buy
                        ? pos.StopLoss.Value >= pos.EntryPrice
                        : pos.StopLoss.Value <= pos.EntryPrice);
                    return lockedIn ? "Stop Loss (Trailing / Break-Even)" : "Stop Loss";
                case PositionCloseReason.StopOut:
                    return "Stop Out (margin)";
                default:
                    return hasBotReason ? botReason : "Closed (manual / external)";
            }
        }

        /// <summary>The position's net P&L if it closed at `level`: the gross move at cTrader's own
        /// pip value, less the round-trip commission, plus swap so far (same fee model as
        /// FlowRsiBot.CalculateEstimatedNetProfitAtSL).</summary>
        private double? PnlAtLevel(Position pos, double? level)
        {
            if (!level.HasValue || level.Value <= 0 || Symbol.PipSize <= 0) return null;
            double pips = (pos.TradeType == TradeType.Buy
                ? level.Value - pos.EntryPrice
                : pos.EntryPrice - level.Value) / Symbol.PipSize;
            return Math.Round(pips * Symbol.PipValue * pos.VolumeInUnits - Math.Abs(pos.Commissions) * 2.0 + pos.Swap, 2);
        }

        /// <summary>The price the position's final close traded at, or null when History has not
        /// booked that deal yet. History holds one deal per close, so a position that was partially
        /// closed has several: the first is the partial, not the exit (GBPJPY #674942756 on
        /// 2026-09-23 reported 210.09, the Break-Even partial, for a stop hit at 209.92). The final
        /// deal is the one that just closed the remaining volume.</summary>
        private double? FinalClosingPrice(Position pos)
        {
            try
            {
                var cutoff = Server.Time.AddSeconds(-60);
                double tolerance = Symbol.VolumeInUnitsMin / 2.0;
                var deal = History
                    .Where(h => h.PositionId == pos.Id
                                && h.ClosingTime >= cutoff
                                && Math.Abs(h.VolumeInUnits - pos.VolumeInUnits) <= tolerance)
                    .OrderByDescending(h => h.ClosingTime)
                    .FirstOrDefault();
                if (deal != null && deal.ClosingPrice > 0)
                    return deal.ClosingPrice;
            }
            catch { }
            return null;
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            if (args.Position.SymbolName != SymbolName || args.Position.Label != "AI_Agent")
                return;
            double pnl = args.Position.NetProfit;
            _dayPnl += pnl;
            _tradesToday++;

            if (pnl < LossStreakThreshold)
            {
                _lossStreak++;
                if (ShowLogs) Print($"[Loss] Streak: {_lossStreak} | PnL: {pnl:F2}");
            }
            else
            {
                _lossStreak = 0;
            }

            
            // The live spread when this handler runs is not the price the position closed at:
            // a stop swept by a spike that snaps back would be reported at a price that never
            // traded, corrupting every pip/RR statistic built on exit_price. Prefer the booked
            // deal, falling back to the spread when History has not caught up yet.
            double exitPrice = args.Position.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
            if (args.Reason == PositionCloseReason.TakeProfit && args.Position.TakeProfit.HasValue)
                exitPrice = args.Position.TakeProfit.Value;
            else if (args.Reason == PositionCloseReason.StopLoss && args.Position.StopLoss.HasValue)
                exitPrice = args.Position.StopLoss.Value;
            double? bookedExit = FinalClosingPrice(args.Position);
            if (bookedExit.HasValue)
                exitPrice = bookedExit.Value;

            // Arm Post-TP Gate only when the exit captured a real move. A scratch exit inside the
            // tick-noise band (GBPUSD 2026-09-11: +0.6p net on a 14p-risk trade) must not lock the
            // side out for the next 45 minutes.
            double exitPips = (args.Position.TradeType == TradeType.Buy
                ? exitPrice - args.Position.EntryPrice
                : args.Position.EntryPrice - exitPrice) / Symbol.PipSize;
            if (EnablePostTpGate && pnl > 0 && exitPips >= PostTpGateMinExitAtr * GetAtrPips())
            {
                _postTpGateActive = true;
                _postTpGateSide = args.Position.TradeType == TradeType.Buy ? "BUY" : "SELL";
                _postTpExtremePrice = args.Position.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
                if (ShowLogs) Print($"[Post-TP Gate] ARMED blocking {_postTpGateSide} entries.");
            }
            else if (EnablePostTpGate && pnl > 0)
            {
                if (ShowLogs) Print($"[Post-TP Gate] Not armed: exit captured only {exitPips:F1}p (< {PostTpGateMinExitAtr * GetAtrPips():F1}p). Scratch exit does not lock the side.");
            }

            // Report to portfolio manager
            _ = ReportPositionClosed(args.Position, pnl, exitPrice, ResolveCloseReason(args));
        }

        // ==========================================
        // HTTP & EXECUTION
        // ==========================================

        private async Task AskAgentAsync(string jsonPayload)
        {
            try
            {
                var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                var response = await _httpClient.PostAsync(ApiUrl, content);

                if (!response.IsSuccessStatusCode)
                {
                    Print($"[HTTP Error] {response.StatusCode}");
                    return;
                }

                var resultJson = await response.Content.ReadAsStringAsync();
                var decision = JsonSerializer.Deserialize<AgentDecision>(resultJson);

                BeginInvokeOnMainThread(() => ExecuteDecision(decision));
            }
            catch (Exception ex)
            {
                BeginInvokeOnMainThread(() =>
                {
                    Print($"[Error] {ex.Message}");
                });
            }
        }

        private void CheckPostTpGateRelease(TmsSignals macroTms, TmsSignals chartTms)
        {
            if (!_postTpGateActive) return;
            
            bool released = false;
            string reason = "";

            // 1. Update Extreme Price
            if (_postTpGateSide == "BUY" && Symbol.Bid > _postTpExtremePrice)
            {
                _postTpExtremePrice = Symbol.Bid;
            }
            else if (_postTpGateSide == "SELL" && Symbol.Ask < _postTpExtremePrice)
            {
                _postTpExtremePrice = Symbol.Ask;
            }

            // 2. Bias Flip Release
            if ((_postTpGateSide == "BUY" && macroTms.bias == "BEARISH") ||
                (_postTpGateSide == "SELL" && macroTms.bias == "BULLISH"))
            {
                released = true;
                reason = "bias_flip";
            }
            
            // 3. Pullback Release
            if (!released)
            {
                double currentAtr = _atr != null && !double.IsNaN(_atr.Result.LastValue) && _atr.Result.LastValue > 0 
                    ? _atr.Result.LastValue 
                    : 10 * Symbol.PipSize;
                double atrInPips = currentAtr / Symbol.PipSize;
                double pullbackThresholdPips = PostTpPullbackAtr * atrInPips;

                double pullbackDistance = 0;
                if (_postTpGateSide == "BUY") pullbackDistance = (_postTpExtremePrice - Symbol.Bid) / Symbol.PipSize;
                if (_postTpGateSide == "SELL") pullbackDistance = (Symbol.Ask - _postTpExtremePrice) / Symbol.PipSize;

                if (pullbackDistance >= pullbackThresholdPips)
                {
                    released = true;
                    reason = "pullback";
                }
            }

            // 4. OR Touch Release
            if (!released && _orComplete)
            {
                if (_postTpGateSide == "BUY" && Symbol.Bid <= _orHigh)
                {
                    released = true;
                    reason = "or_touch";
                }
                else if (_postTpGateSide == "SELL" && Symbol.Ask >= _orLow)
                {
                    released = true;
                    reason = "or_touch";
                }
            }

            // 5. TDI Bounce Release (ONLY with minimal pullback)
            if (!released)
            {
                double currentAtr = _atr != null && !double.IsNaN(_atr.Result.LastValue) && _atr.Result.LastValue > 0 
                    ? _atr.Result.LastValue 
                    : 10 * Symbol.PipSize;
                double atrInPips = currentAtr / Symbol.PipSize;
                double minPullbackPips = 0.3 * atrInPips;
                
                double pullbackDistance = 0;
                if (_postTpGateSide == "BUY") pullbackDistance = (_postTpExtremePrice - Symbol.Bid) / Symbol.PipSize;
                if (_postTpGateSide == "SELL") pullbackDistance = (Symbol.Ask - _postTpExtremePrice) / Symbol.PipSize;

                if (pullbackDistance >= minPullbackPips)
                {
                    if (_postTpGateSide == "BUY" && (chartTms.tdi_bounce_bull || macroTms.tdi_bounce_bull))
                    {
                        released = true;
                        reason = "tdi_bounce_with_pullback";
                    }
                    else if (_postTpGateSide == "SELL" && (chartTms.tdi_bounce_bear || macroTms.tdi_bounce_bear))
                    {
                        released = true;
                        reason = "tdi_bounce_with_pullback";
                    }
                }
            }
            if (released)
            {
                _postTpGateActive = false;
                _postTpGateSide = null;
                if (ShowLogs) Print($"[Post-TP Gate] RELEASED via {reason}. Ready for entries.");
            }
        }

        private async Task ReportGuardrailBlockedAsync(string guardrailName, string details)
        {
            try
            {
                if (_httpClient == null || string.IsNullOrWhiteSpace(ApiUrl)) return;
                var payload = new
                {
                    bot_id = BotId,
                    account_number = Account.Number.ToString(),
                    event_type = "GUARDRAIL_BLOCKED",
                    message = $"[{guardrailName}] {details}"
                };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                string eventUrl = ApiUrl.Replace("/trade", "/api/cbot_event");
                await _httpClient.PostAsync(eventUrl, content);
            }
            catch { }
        }

        private async Task ReportPositionOpen(Position position, double slPips, double tpPips)
        {
            try
            {
                var reportUrl = ApiUrl.Replace("/trade", "/portfolio/report");
                var report = new
                {
                    ctrader_id = position.Id,
                    bot_id = BotId,
                    action = "open",
                    symbol = SymbolName,
                    side = position.TradeType.ToString(),
                    volume = position.VolumeInUnits / Symbol.LotSize,
                    entry_price = position.EntryPrice,
                    sl_price = position.StopLoss,
                    tp_price = position.TakeProfit,
                    sl_pips = Math.Round(slPips, 1),
                    tp_pips = Math.Round(tpPips, 1),
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? null : AccountLabel.Trim(),
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                int posId = position.Id;
                string error = await PostReportAsync(reportUrl, json);

                BeginInvokeOnMainThread(() =>
                {
                    if (error != null)
                        Print($"[Portfolio] Failed to report position open: #{posId} {position.TradeType} {SymbolName}: {error}");
                    else if (ShowLogs)
                        Print($"[Portfolio] Reported position open: {position.TradeType} {SymbolName}");
                });
            }
            catch (Exception ex)
            {
                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[Portfolio] Failed to report position open: {ex.Message}");
                });
            }
        }

        // Positions.Closed does NOT fire on a partial close. With PartialCloseRatio = 0.5
        // that silently dropped half the winning leg of every winning trade from the DB.
        private async Task ReportPartialClose(int positionId, double closedLots, double remainingLots, double realizedPnl)
        {
            try
            {
                var reportUrl = ApiUrl.Replace("/trade", "/portfolio/report");
                var report = new
                {
                    ctrader_id = positionId,
                    bot_id = BotId,
                    action = "partial_close",
                    symbol = SymbolName,
                    closed_volume = Math.Round(closedLots, 2),
                    remaining_volume = Math.Round(remainingLots, 2),
                    realized_pnl = Math.Round(realizedPnl, 2),
                    reason = "Partial close at Break-Even",
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? null : AccountLabel.Trim(),
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                string error = await PostReportAsync(reportUrl, json);

                BeginInvokeOnMainThread(() =>
                {
                    if (error != null)
                        Print($"[Portfolio] Failed to report partial close: #{positionId} {SymbolName} {closedLots:F2} lots for {realizedPnl:F2}: {error}");
                    else if (ShowLogs)
                        Print($"[Portfolio] Reported partial close: {SymbolName} {closedLots:F2} lots for {realizedPnl:F2}, {remainingLots:F2} lots remaining");
                });
            }
            catch (Exception ex)
            {
                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[Portfolio] Failed to report partial close: {ex.Message}");
                });
            }
        }

        private async Task ReportPositionClosed(Position position, double pnl, double exitPrice, string closeReason)
        {
            try
            {
                var reportUrl = ApiUrl.Replace("/trade", "/portfolio/report");
                double initialRiskPips;
                _positionInitialRiskPips.TryGetValue(position.Id, out initialRiskPips);
                var report = new
                {
                    ctrader_id = position.Id,
                    bot_id = BotId,
                    action = "close",
                    symbol = SymbolName,
                    // The position as opened, so the server can book it if its open report was lost.
                    side = position.TradeType.ToString(),
                    volume = position.VolumeInUnits / Symbol.LotSize,
                    entry_price = position.EntryPrice,
                    entry_time = position.EntryTime.ToUniversalTime().ToString("o"),
                    sl_pips = Math.Round(initialRiskPips, 1),
                    exit_price = exitPrice,
                    pnl = pnl,
                    close_reason = closeReason,
                    sl_price = position.StopLoss,
                    tp_price = position.TakeProfit,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? null : AccountLabel.Trim(),
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                int posId = position.Id;
                string error = await PostReportAsync(reportUrl, json);

                BeginInvokeOnMainThread(() =>
                {
                    if (error != null)
                        Print($"[Portfolio] Failed to report position closed: #{posId} {position.TradeType} {SymbolName}, PnL: {pnl:F2}: {error}");
                    else if (ShowLogs)
                        Print($"[Portfolio] Reported position closed: {position.TradeType} {SymbolName}, PnL: {pnl:F2}");
                });
            }
            catch (Exception ex)
            {
                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[Portfolio] Failed to report position closed: {ex.Message}");
                });
            }
        }

        // /portfolio/report is the server's only record of a trade: on 2026-09-24 two open reports
        // died on a reset keep-alive socket and both trades ran off the books. Retry transport
        // errors and non-2xx answers. The server ignores a replayed open, partial close or close
        // (matched on ctrader_id), so retrying after a lost answer cannot book a trade twice.
        private static readonly int[] ReportRetryDelaysSeconds = { 2, 4, 8, 16 };

        /// <summary>Posts a report, retrying on failure. Returns null once delivered, else the last error.</summary>
        private async Task<string> PostReportAsync(string url, string json)
        {
            string lastError = null;
            for (int attempt = 0; attempt <= ReportRetryDelaysSeconds.Length; attempt++)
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
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.InnerException != null ? $"{ex.Message} ({ex.InnerException.Message})" : ex.Message;
                }
            }
            return $"{lastError} (after {ReportRetryDelaysSeconds.Length + 1} attempts)";
        }

        private async Task SendAccountHeartbeatAsync()
        {
            try
            {
                var reportUrl = ApiUrl.Replace("/trade", "/portfolio/report");
                var report = new
                {
                    bot_id = BotId,
                    action = "ping",
                    symbol = SymbolName,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? null : AccountLabel.Trim(),
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                await _httpClient.PostAsync(reportUrl, content);
                
                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[Portfolio] Account synced on start: {Account.Number} (Balance: {Account.Balance})");
                });
            }
            catch (Exception ex)
            {
                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[Portfolio] Account sync on start notice: {ex.Message}");
                });
            }
        }

        private void ExecuteDecision(AgentDecision decision)
        {
            if (ShowLogs)
                Print($"Agent: {decision.action} | {decision.reason}");

            // Guardrail: block entry if loss streak exceeded
            if (_lossStreak >= MaxLossStreak && MaxLossStreak > 0 &&
                (decision.action == "BUY" || decision.action == "SELL"))
            {
                if (ShowLogs) Print($"[Guardrail] Blocked: loss streak={_lossStreak}");
                _ = ReportGuardrailBlockedAsync("LossStreak", $"loss streak={_lossStreak}");
                return;
            }

            // Guardrail: block entry if not in trading session or session is ending (EOD buffer)
            var session = GetSessionInfo();
            if ((!session.is_trading_time || session.phase == "ending" || session.phase == "closed") &&
                (decision.action == "BUY" || decision.action == "SELL"))
            {
                if (ShowLogs) Print($"[Guardrail] Blocked entry: session={session.phase} (minutes_to_end={session.minutes_to_end})");
                _ = ReportGuardrailBlockedAsync("SessionPhase", $"session={session.phase} (minutes_to_end={session.minutes_to_end})");
                return;
            }

            // Guardrail: bias alignment check
            var botPositions = GetBotPositions();
            if (BiasFlipExit && botPositions.Length > 0)
            {
                var pos = botPositions[0];
                string bias = GetMacroTmsSignals().bias;
                bool againstBias = (pos.TradeType == TradeType.Buy && bias == "BEARISH") ||
                                   (pos.TradeType == TradeType.Sell && bias == "BULLISH");
                if (againstBias && decision.action == "HOLD")
                {
                    CloseWithReason(pos, $"Bias Flip Exit ({bias})");
                    if (ShowLogs) Print($"[BiasFlip] Pos#{pos.Id} closed: bias flipped to {bias}");
                    return;
                }
            }

            // CLOSE_ALL
            if (decision.action == "CLOSE_ALL")
            {
                foreach (var pos in GetBotPositions()) CloseWithReason(pos, $"AI Close: {decision.reason}");
                return;
            }

            // ADJUST: Move SL / TP
            if (decision.action == "ADJUST")
            {
                var positions = GetBotPositions();
                foreach (var pos in positions)
                {
                    double? targetSL = null;
                    if (decision.new_sl_price > 0)
                    {
                        targetSL = Math.Round(decision.new_sl_price, Symbol.Digits);
                    }
                    else if (decision.new_sl_pips > 0 || decision.sl_pips > 0)
                    {
                        double pips = decision.new_sl_pips > 0 ? decision.new_sl_pips : decision.sl_pips;
                        double slPrice = pos.TradeType == TradeType.Buy
                            ? pos.EntryPrice - pips * Symbol.PipSize
                            : pos.EntryPrice + pips * Symbol.PipSize;
                        targetSL = Math.Round(slPrice, Symbol.Digits);
                    }

                    if (targetSL.HasValue)
                    {
                        // Anti-Premature Break-Even Guardrail
                        double minBeProfitPips = MinAdjustBeProfitPips;

                        double currentProfitPips = pos.TradeType == TradeType.Buy 
                            ? (Symbol.Bid - pos.EntryPrice) / Symbol.PipSize 
                            : (pos.EntryPrice - Symbol.Ask) / Symbol.PipSize;

                        if (Math.Abs(targetSL.Value - pos.EntryPrice) <= (Symbol.PipSize * 30) && currentProfitPips < minBeProfitPips)
                        {
                            if (ShowLogs) Print($"[Anti-Premature BE Guard] Blocked premature Break-Even SL ({targetSL.Value}) for {SymbolName} #{pos.Id}. Profit ({currentProfitPips:F1}p) < threshold ({minBeProfitPips:F0}p). Keeping current SL ({pos.StopLoss}).");
                            continue;
                        }

                        // Strict One-Way Risk Ratchet: an ADJUST may pull the stop toward profit,
                        // never away from it. Without this an LLM "give the trade room to breathe"
                        // ADJUST widens the stop past the dollar risk the entry was sized for,
                        // voiding MaxDollarRiskPerTrade and every volume guardrail computed at entry.
                        // Mirrors FlowRsiBot's ratchet and AsianRangeJudasSweepBot.SafeModifyPosition.
                        if (pos.StopLoss.HasValue &&
                            ((pos.TradeType == TradeType.Buy && targetSL.Value < pos.StopLoss.Value) ||
                             (pos.TradeType == TradeType.Sell && targetSL.Value > pos.StopLoss.Value)))
                        {
                            if (ShowLogs) Print($"[ADJUST Ratchet] Rejected widening SL ({targetSL.Value}) for {SymbolName} #{pos.Id}: current SL ({pos.StopLoss.Value}) is tighter. Reason given: {decision.reason}");
                            continue;
                        }

                        double minBuffer = Math.Max(Symbol.Spread * 1.2, Symbol.PipSize * 5);
                        bool valid = pos.TradeType == TradeType.Buy 
                            ? targetSL.Value < (Symbol.Bid - minBuffer) 
                            : targetSL.Value > (Symbol.Ask + minBuffer);

                        if (valid)
                        {
                            pos.ModifyStopLossPrice(targetSL.Value);
                            if (ShowLogs) Print($"[ADJUST] Pos#{pos.Id} SL updated -> {targetSL.Value}. Reason: {decision.reason}");
                        }
                    }
                }
                return;
            }

            // Pre-execution Post-TP Gate Block
            if (_postTpGateActive && (decision.action == "BUY" || decision.action == "SELL"))
            {
                if (decision.action == _postTpGateSide)
                {
                    if (ShowLogs) Print($"[Guardrail] Blocked: Post-TP Gate is ACTIVE blocking {_postTpGateSide}. Waiting for Pullback / Bounce.");
                    _ = ReportGuardrailBlockedAsync("PostTpGate", $"Post-TP Gate is ACTIVE blocking {_postTpGateSide}");
                    return;
                }
            }

            if (decision.action == "HOLD" || decision.action == "NONE") return;

            // Entry
            if (GetBotPositions().Length > 0) return;
            if (decision.action != "BUY" && decision.action != "SELL") return;
            double currentPrice = (decision.action == "BUY") ? Symbol.Ask : Symbol.Bid;
            double atrValue = _atr != null && !double.IsNaN(_atr.Result.LastValue) && _atr.Result.LastValue > 0 
                ? _atr.Result.LastValue 
                : (decision.sl_pips > 0 ? decision.sl_pips * Symbol.PipSize / 1.5 : 10 * Symbol.PipSize);
            double atrInPips = atrValue / Symbol.PipSize;

            // Anti-Overextension Guardrail
            var orb = GetOrbData(ClosedBarIndex());
            if (MaxBreakoutDistanceAtr > 0 && orb != null && orb.breakout_distance_pips > MaxBreakoutDistanceAtr * atrInPips)
            {
                if (ShowLogs) Print($"[Guardrail] Blocked: Breakout overextended ({orb.breakout_distance_pips:F1}p > {MaxBreakoutDistanceAtr * atrInPips:F1}p threshold)");
                _ = ReportGuardrailBlockedAsync("BreakoutOverextended", $"{orb.breakout_distance_pips:F1}p > {MaxBreakoutDistanceAtr * atrInPips:F1}p threshold");
                return;
            }

            double slPips = decision.sl_pips;
            double tpPips = decision.tp_pips;

            if (UseAtr)
            {
                slPips = atrInPips * AtrSlMultiplier;
                tpPips = atrInPips * AtrTpMultiplier;
            }

            // Apply ATR-based Guardrails to SL/TP
            double minSlPips = MinSlAtr * atrInPips;
            double maxSlPips = MaxSlAtr * atrInPips;
            double minTpPips = MinTpAtr * atrInPips;
            double maxTpPips = MaxTpAtr * atrInPips;

            slPips = Math.Max(minSlPips, Math.Min(maxSlPips, slPips));

            // Hybrid Structural OR Stop Loss with STRICT CLAMPING
            if (UseOrBoundarySl)
            {
                double bufferPips = OrbBufferPips;
                if (decision.action == "BUY" && _orLow < double.MaxValue)
                {
                    double orSlPips = ((currentPrice - _orLow) / Symbol.PipSize) + bufferPips;
                    if (orSlPips > 0)
                    {
                        slPips = Math.Max(slPips, Math.Min(maxSlPips, orSlPips));
                    }
                }
                else if (decision.action == "SELL" && _orHigh > double.MinValue)
                {
                    double orSlPips = ((_orHigh - currentPrice) / Symbol.PipSize) + bufferPips;
                    if (orSlPips > 0)
                    {
                        slPips = Math.Max(slPips, Math.Min(maxSlPips, orSlPips));
                    }
                }
            }

            // Ensure slPips never exceeds maxSlPips
            slPips = Math.Min(slPips, maxSlPips);

            // Absolute SL Cap if configured
            if (MaxAbsoluteSlPips > 0)
            {
                slPips = Math.Min(slPips, MaxAbsoluteSlPips);
            }

            // Hard Guardrail 1: Broker minimum contract size vs MaxAllowedLots
            double brokerMinLots = Symbol.VolumeInUnitsMin / Symbol.LotSize;
            double effectiveMaxLots = MaxAllowedLots;
            if (effectiveMaxLots > 0 && effectiveMaxLots < brokerMinLots && Math.Abs(effectiveMaxLots - 0.20) < 0.001)
            {
                if (ShowLogs) Print($"[Guardrail Calibration] Broker min volume ({brokerMinLots:F2} lots) exceeds default MaxAllowedLots (0.20 lots). Auto-adapting effective MaxAllowedLots to {brokerMinLots:F2} lots (strictly guarded by MaxDollarRiskPerTrade ${MaxDollarRiskPerTrade:F2}).");
                effectiveMaxLots = brokerMinLots;
            }

            if (effectiveMaxLots > 0 && brokerMinLots > effectiveMaxLots)
            {
                if (ShowLogs) Print($"[Guardrail] Blocked: Broker minimum volume ({brokerMinLots:F2} lots) exceeds MaxAllowedLots ({effectiveMaxLots:F2} lots). Account cannot safely trade this instrument.");
                _ = ReportGuardrailBlockedAsync("MinLotExceedsCap", $"Broker min volume {brokerMinLots:F2} lots > MaxAllowedLots {effectiveMaxLots:F2} lots");
                return;
            }

            // Hard Guardrail 2: Dollar risk of broker's minimum volume at technical SL
            double minVolDollarRisk = Symbol.VolumeInUnitsMin * slPips * Symbol.PipValue;
            if (MaxDollarRiskPerTrade > 0 && minVolDollarRisk > MaxDollarRiskPerTrade)
            {
                // Dynamic SL Adaptation: If a wide structural OR stop loss exceeds MaxDollarRiskPerTrade,
                // clamp slPips to the max affordable SL as long as it remains technically viable (>= minSlPips).
                double perUnitPipCost = Symbol.VolumeInUnitsMin * Symbol.PipValue;
                double maxAffordableSlPips = perUnitPipCost > 0 ? (MaxDollarRiskPerTrade / perUnitPipCost) : 0;
                if (maxAffordableSlPips >= minSlPips)
                {
                    if (ShowLogs) Print($"[Dynamic Risk Adaptation] Clamped wide structural SL from {slPips:F1}p to {maxAffordableSlPips:F1}p so min volume ({brokerMinLots:F2} lots) strictly respects MaxDollarRisk (${MaxDollarRiskPerTrade:F2}). SL remains viable (>= minSl {minSlPips:F1}p).");
                    slPips = maxAffordableSlPips;
                    minVolDollarRisk = Symbol.VolumeInUnitsMin * slPips * Symbol.PipValue;
                }
                else
                {
                    if (ShowLogs) Print($"[Guardrail] Blocked: Broker minimum volume ({brokerMinLots:F2} lots) at technical SL ({slPips:F1}p) incurs ${minVolDollarRisk:F2} risk, exceeding MaxDollarRisk ${MaxDollarRiskPerTrade:F2} and min viable SL ({minSlPips:F1}p). Trade rejected to prevent oversized contract risk.");
                    _ = ReportGuardrailBlockedAsync("MinVolumeExceedsDollarRisk", $"Min vol {brokerMinLots:F2} lots at {slPips:F1}p SL incurs ${minVolDollarRisk:F2} > max ${MaxDollarRiskPerTrade:F2} (min viable SL: {minSlPips:F1}p)");
                    return;
                }
            }

            // Scale TP to maintain favorable Risk:Reward ratio relative to SL
            double targetRrRatio = (AtrTpMultiplier > 0 && AtrSlMultiplier > 0) ? (AtrTpMultiplier / AtrSlMultiplier) : 1.5;
            tpPips = Math.Max(minTpPips, Math.Max(tpPips, slPips * targetRrRatio));
            double volume;
            double finalDollarRisk;
            if (FixedLots > 0)
            {
                volume = Symbol.NormalizeVolumeInUnits(FixedLots * Symbol.LotSize, RoundingMode.Down);
                if (volume < Symbol.VolumeInUnitsMin) volume = Symbol.VolumeInUnitsMin;
                if (volume > Symbol.VolumeInUnitsMax) volume = Symbol.VolumeInUnitsMax;

                if (effectiveMaxLots > 0)
                {
                    double maxUnits = Symbol.NormalizeVolumeInUnits(effectiveMaxLots * Symbol.LotSize, RoundingMode.Down);
                    if (volume > maxUnits)
                    {
                        if (ShowLogs) Print($"[Guardrail] Blocked: FixedLots {FixedLots:F2} ({volume / Symbol.LotSize:F2} lots) exceeds MaxAllowedLots {effectiveMaxLots:F2}.");
                        _ = ReportGuardrailBlockedAsync("FixedLotsExceedsCap", $"Fixed {volume / Symbol.LotSize:F2} lots > MaxAllowedLots {effectiveMaxLots:F2}");
                        return;
                    }
                }

                finalDollarRisk = volume * slPips * Symbol.PipValue;
                if (MaxDollarRiskPerTrade > 0 && finalDollarRisk > MaxDollarRiskPerTrade * 1.05)
                {
                    if (ShowLogs) Print($"[Guardrail] Blocked: Fixed {volume / Symbol.LotSize:F2} lots risks ${finalDollarRisk:F2} > MaxDollarRisk ${MaxDollarRiskPerTrade:F2}.");
                    _ = ReportGuardrailBlockedAsync("ExceedsMaxDollarRisk", $"Fixed order risk ${finalDollarRisk:F2} > max ${MaxDollarRiskPerTrade:F2}");
                    return;
                }
            }
            else
            {
                double riskAmount = Account.Balance * (RiskPerTradePercent / 100.0);
                
                // Volume = Risk / (SL * PipValue)
                // Symbol.PipValue is the value of 1 pip for 1 unit of volume.
                double volumeInUnits = riskAmount / (slPips * Symbol.PipValue);
                
                volume = Symbol.NormalizeVolumeInUnits(volumeInUnits, RoundingMode.Down);
                if (volume < Symbol.VolumeInUnitsMin) volume = Symbol.VolumeInUnitsMin;

                // Cap volume at effectiveMaxLots if configured
                if (effectiveMaxLots > 0 && (volume / Symbol.LotSize) > effectiveMaxLots)
                {
                    volume = Symbol.NormalizeVolumeInUnits(effectiveMaxLots * Symbol.LotSize, RoundingMode.Down);
                    if (volume < Symbol.VolumeInUnitsMin)
                    {
                        if (ShowLogs) Print($"[Guardrail] Blocked: Capping to MaxAllowedLots ({effectiveMaxLots:F2} lots) falls below broker minimum ({brokerMinLots:F2} lots).");
                        _ = ReportGuardrailBlockedAsync("BelowMinLotAfterCap", $"Capping at {effectiveMaxLots:F2} lots falls below broker min {brokerMinLots:F2} lots");
                        return;
                    }
                }

                if (volume > Symbol.VolumeInUnitsMax) volume = Symbol.VolumeInUnitsMax;

                // Final sanity check: order dollar risk
                finalDollarRisk = volume * slPips * Symbol.PipValue;
                if (MaxDollarRiskPerTrade > 0 && finalDollarRisk > MaxDollarRiskPerTrade * 1.05)
                {
                    if (ShowLogs) Print($"[Guardrail] Blocked: Order dollar risk ${finalDollarRisk:F2} exceeds MaxDollarRisk ${MaxDollarRiskPerTrade:F2}.");
                    _ = ReportGuardrailBlockedAsync("ExceedsMaxDollarRisk", $"Order risk ${finalDollarRisk:F2} > max ${MaxDollarRiskPerTrade:F2}");
                    return;
                }

                // The clamp up to the broker minimum ignores RiskPerTradePercent, and the dollar cap
                // above is far looser than the % target on a small account.
                if (MaxMinLotRiskMultiple > 0 && riskAmount > 0 && finalDollarRisk > riskAmount * MaxMinLotRiskMultiple)
                {
                    string detail = $"{volume / Symbol.LotSize:F2} lots at {slPips:F1}p risks ${finalDollarRisk:F2} = {finalDollarRisk / riskAmount:F1}x the {RiskPerTradePercent:F2}% target ${riskAmount:F2} (max {MaxMinLotRiskMultiple:F1}x)";
                    if (ShowLogs) Print($"[Guardrail] Blocked: {detail}");
                    _ = ReportGuardrailBlockedAsync("MinLotExceedsRiskPct", detail);
                    return;
                }
            }

            var tradeType = decision.action == "BUY" ? TradeType.Buy : TradeType.Sell;

            // Guardrail: don't enter against ORB breakout direction
            if (_breakoutDir != null)
            {
                if (tradeType == TradeType.Buy && _breakoutDir == "down")
                {
                    if (ShowLogs) Print("[Guardrail] Blocked: BUY against ORB down breakout");
                    _ = ReportGuardrailBlockedAsync("OpposingOrbBreakout", "BUY against ORB down breakout");
                    return;
                }
                if (tradeType == TradeType.Sell && _breakoutDir == "up")
                {
                    if (ShowLogs) Print("[Guardrail] Blocked: SELL against ORB up breakout");
                    _ = ReportGuardrailBlockedAsync("OpposingOrbBreakout", "SELL against ORB up breakout");
                    return;
                }
            }

            // Trend TP Disabled: In trending regime, remove fixed TP to let Trailing SL and Giveback floor ride the trend
            double? effectiveTpPips = tpPips;
            var regime = GetMarketRegime(ClosedBarIndex());
            if (TrendTpDisabled && regime.regime == "trending")
            {
                effectiveTpPips = null;
                if (ShowLogs) Print($"[Trend Mode] Market is TRENDING (ER_session={regime.er_session:F2}, ER_recent={regime.er_recent:F2}, flips={regime.or_flips}) -> Fixed TP removed, letting trade run with Trailing SL!");
            }

            if (DashboardPauseBlocks($"{tradeType} entry")) return;
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, "AI_Agent", slPips, effectiveTpPips);
            if (result != null && result.IsSuccessful)
            {
                if (ShowLogs)
                    Print($"[Entry] {tradeType} {volume} units | SL={slPips}p TP={tpPips}p");
                
                // Report position to portfolio manager
                _ = ReportPositionOpen(result.Position, slPips, tpPips);
            }
        }

        // ==========================================
        // INDICATOR CALCULATIONS
        // ==========================================

        private void UpdateHeikinAshi(int i)
        {
            if (i == 0)
                _haOpen[i] = (Bars.OpenPrices[0] + Bars.ClosePrices[0]) / 2;
            else
                _haOpen[i] = (_haOpen[i - 1] + _haClose[i - 1]) / 2;

            _haClose[i] = (Bars.OpenPrices[i] + Bars.HighPrices[i] + Bars.LowPrices[i] + Bars.ClosePrices[i]) / 4;
            _haHigh[i] = Math.Max(Bars.HighPrices[i], Math.Max(_haOpen[i], _haClose[i]));
            _haLow[i] = Math.Min(Bars.LowPrices[i], Math.Min(_haOpen[i], _haClose[i]));
        }

        private void UpdateTdi(int index)
        {
            double close = _haClose[index];
            if (index == 0)
            {
                _gainSum = _lossSum = _avgGain = _avgLoss = 0;
                _rsiSeries[index] = double.NaN;
                _redSeries[index] = double.NaN;
                return;
            }

            double delta = close - _haClose[index - 1];
            double gain = Math.Max(delta, 0);
            double loss = Math.Max(-delta, 0);

            if (index <= RsiPeriod)
            {
                _gainSum += gain;
                _lossSum += loss;
                if (index < RsiPeriod)
                    _rsiSeries[index] = double.NaN;
                else
                {
                    _avgGain = _gainSum / RsiPeriod;
                    _avgLoss = _lossSum / RsiPeriod;
                    _rsiSeries[index] = RsiFromAvg();
                }
            }
            else
            {
                _avgGain = (_avgGain * (RsiPeriod - 1) + gain) / RsiPeriod;
                _avgLoss = (_avgLoss * (RsiPeriod - 1) + loss) / RsiPeriod;
                _rsiSeries[index] = RsiFromAvg();
            }

            int warmup = RsiPeriod + RedPeriod - 1;
            if (!double.IsNaN(_rsiSeries[index]) && index >= warmup)
            {
                double sum = 0;
                for (int j = index - RedPeriod + 1; j <= index; j++)
                    sum += _rsiSeries[j];
                _redSeries[index] = sum / RedPeriod;
            }
            else
            {
                _redSeries[index] = double.NaN;
            }
        }

        private double RsiFromAvg()
        {
            if (_avgLoss == 0) return 100;
            return 100 - 100 / (1 + _avgGain / _avgLoss);
        }

        private void UpdateStoch(int index)
        {
            double lowest = double.MaxValue, highest = double.MinValue;
            for (int i = index - StochKPeriod + 1; i <= index; i++)
            {
                if (i < 0) continue;
                if (_haLow[i] < lowest) lowest = _haLow[i];
                if (_haHigh[i] > highest) highest = _haHigh[i];
            }

            _rawK[index] = highest > lowest ? 100 * (_haClose[index] - lowest) / (highest - lowest) : 50;

            if (index >= StochSlowing - 1)
            {
                double sum = 0;
                for (int i = index - StochSlowing + 1; i <= index; i++) sum += _rawK[i];
                _kSeries[index] = sum / StochSlowing;
            }
            else _kSeries[index] = double.NaN;

            int dWarmup = StochSlowing + StochDPeriod - 2;
            if (index >= dWarmup)
            {
                double sum = 0;
                for (int i = index - StochDPeriod + 1; i <= index; i++) sum += _kSeries[i];
                _dSeries[index] = sum / StochDPeriod;
            }
            else _dSeries[index] = double.NaN;
        }

        // ==========================================
        // DST (Daylight Saving Time) HELPERS
        // ==========================================

        // ==========================================
        // LIVE TICK STREAM (/ws/cbot)
        // ==========================================
        // The dashboard needs bid/ask and the broker's own P&L between bar closes. Sending that
        // over the cBot WebSocket costs ~1.6 ms of server CPU per message, against ~86 ms for the
        // HTTP /api/tick route (which rebuilt the positions payload for three account scopes from
        // the database on every call). The socket lives in a background task; OnTick only fills in
        // the latest frame.

        private class TickStreamMessage
        {
            public string type { get; set; }
            public string bot_id { get; set; }
            public string symbol { get; set; }
            public double bid { get; set; }
            public double ask { get; set; }
            public double? pnl { get; set; }
            public double? pips { get; set; }
            // SL/TP prices and the P&L at each; sent only with a position (null = no level)
            public double? sl { get; set; }
            public double? tp { get; set; }
            public double? sl_pnl { get; set; }
            public double? tp_pnl { get; set; }
        }

        private void StartTickStream()
        {
            if (TickStreamMs <= 0) return;

            var url = BuildTickStreamUrl();
            if (string.IsNullOrWhiteSpace(url)) return;

            _tickStreamCts = new CancellationTokenSource();
            var token = _tickStreamCts.Token;
            Task.Run(() => TickStreamLoopAsync(url, token), token);
            if (ShowLogs) Print($"[TickStream] Streaming to {url} every {TickStreamMs} ms");
        }

        private void StopTickStream()
        {
            try { _tickStreamCts?.Cancel(); } catch { }
            _tickStreamCts = null;
        }

        // ==========================================
        // DASHBOARD COMMANDS (/api/cbot/commands)
        // ==========================================
        // The dashboard can close this bot's positions (Close, Close & Stop) and pause its new
        // entries (Pause). The server cannot reach a cBot, so the bot asks every CommandPollMs;
        // the reply carries the pause flag and any pending commands. A command not picked up
        // within 15 s expires on the server and is never handed out, so a bot that restarts later
        // cannot act on a stale close. Ids already run are skipped.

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

        /// <summary>Runs on the cBot thread. Closes this bot's positions or sets SL/TP on any account position.</summary>
        private void ExecuteDashboardCommand(string baseUrl, DashboardCommand cmd)
        {
            if (cmd.action == "modify_sl_tp")
            {
                ExecuteSetLevelsCommand(baseUrl, cmd);
                return;
            }
            var own = GetBotPositions();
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

        /// <summary>Runs on the cBot thread. Sets SL/TP on one open position on this account.</summary>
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

            // Positions is the whole account, not only this bot's: a bot that is still running
            // can apply levels for a position opened by an older build that does not poll.
            var pos = Positions.FirstOrDefault(p => p.Id == cmd.position_id.Value);
            if (pos == null)
            {
                Print($"[Dashboard] SL/TP #{cmd.position_id}: not among open positions on this account");
                PostCommandResult(baseUrl, cmd.id, "failed",
                    $"position {cmd.position_id} not found among open positions on this account", 0, 1);
                return;
            }

            // Own-symbol levels are checked on the live quote; for another symbol the broker is
            // the authority, since this bot only streams its chart symbol.
            if (pos.SymbolName == SymbolName)
            {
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

        private string BuildTickStreamUrl()
        {
            var baseUrl = ApiUrl;
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;

            baseUrl = baseUrl.Trim().Trim('"', '\'', '“', '”', '‘', '’', '`');
            const string tradePath = "/trade";
            if (baseUrl.EndsWith(tradePath)) baseUrl = baseUrl.Substring(0, baseUrl.Length - tradePath.Length);
            baseUrl = baseUrl.TrimEnd('/');

            if (baseUrl.StartsWith("https://")) return "wss://" + baseUrl.Substring(8) + "/ws/cbot";
            if (baseUrl.StartsWith("http://")) return "ws://" + baseUrl.Substring(7) + "/ws/cbot";
            return null;
        }

        /// <summary>Sample prices and the position's broker P&L on the cBot thread (throttled).</summary>
        private void PublishTickFrame()
        {
            if (_tickStreamCts == null) return;

            var now = DateTime.UtcNow;
            if ((now - _lastTickFrameAt).TotalMilliseconds < TickStreamMs) return;
            _lastTickFrameAt = now;

            double pnl = 0, pips = 0;
            double? sl = null, tp = null, slPnl = null, tpPnl = null;
            bool hasPnl = false;
            var positions = GetBotPositions();
            if (positions.Length > 0)
            {
                var pos = positions[0];
                pnl = Math.Round(pos.NetProfit, 2);
                sl = pos.StopLoss;
                tp = pos.TakeProfit;
                slPnl = PnlAtLevel(pos, pos.StopLoss);
                tpPnl = PnlAtLevel(pos, pos.TakeProfit);
                pips = Math.Round(GetPnlPips(pos), 1);
                hasPnl = true;
            }

            lock (_tickFrameLock)
            {
                _tickFrameBid = Symbol.Bid;
                _tickFrameAsk = Symbol.Ask;
                _tickFramePnl = pnl;
                _tickFramePips = pips;
                _tickFrameHasPnl = hasPnl;
                _tickFrameSl = sl; _tickFrameTp = tp;
                _tickFrameSlPnl = slPnl; _tickFrameTpPnl = tpPnl;
                _tickFrameStamp++;
            }
        }

        private async Task TickStreamLoopAsync(string url, CancellationToken token)
        {
            var uri = new Uri(url);
            var ackBuffer = new byte[512];

            while (!token.IsCancellationRequested)
            {
                ClientWebSocket ws = null;
                try
                {
                    ws = new ClientWebSocket();
                    await ws.ConnectAsync(uri, token);
                    if (ShowLogs) Print("[TickStream] Connected.");

                    long sentStamp = -1;
                    DateTime lastSendTime = DateTime.UtcNow;
                    while (!token.IsCancellationRequested)
                    {
                        // Poll for a freshly captured frame instead of sleeping a whole interval:
                        // PublishTickFrame already throttles the sampling, and with two independent
                        // one-second clocks the send was skipped whenever the wake-up landed just before
                        // the next frame (delivering ~0.65 Hz instead of 1 Hz).
                        await Task.Delay(Math.Min(250, TickStreamMs), token);

                        double bid, ask, pnl, pips;
                        double? sl, tp, slPnl, tpPnl;
                        bool hasPnl;
                        long stamp;
                        lock (_tickFrameLock)
                        {
                            bid = _tickFrameBid; ask = _tickFrameAsk;
                            pnl = _tickFramePnl; pips = _tickFramePips;
                            hasPnl = _tickFrameHasPnl; stamp = _tickFrameStamp;
                            sl = _tickFrameSl; tp = _tickFrameTp;
                            slPnl = _tickFrameSlPnl; tpPnl = _tickFrameTpPnl;
                        }

                        bool isNewTick = (stamp != sentStamp && (bid > 0 || ask > 0));
                        bool isHeartbeatDue = (DateTime.UtcNow - lastSendTime).TotalSeconds >= 15.0;
                        if (!isNewTick && !isHeartbeatDue) continue;

                        string json;
                        if (isNewTick)
                        {
                            json = JsonSerializer.Serialize(new TickStreamMessage
                            {
                                type = "tick",
                                bot_id = BotId,
                                symbol = SymbolName,
                                bid = bid,
                                ask = ask,
                                pnl = hasPnl ? (double?)pnl : null,
                                pips = hasPnl ? (double?)pips : null,
                                sl = hasPnl ? sl : null,
                                tp = hasPnl ? tp : null,
                                sl_pnl = hasPnl ? slPnl : null,
                                tp_pnl = hasPnl ? tpPnl : null
                            });
                            sentStamp = stamp;
                        }
                        else
                        {
                            json = JsonSerializer.Serialize(new
                            {
                                type = "ping",
                                bot_id = BotId
                            });
                        }

                        var payload = Encoding.UTF8.GetBytes(json);
                        await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, token);
                        lastSendTime = DateTime.UtcNow;
                        // then stalls the server's sends.
                        while (true)
                        {
                            var received = await ws.ReceiveAsync(new ArraySegment<byte>(ackBuffer), token);
                            if (received.MessageType == WebSocketMessageType.Close)
                            {
                                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, token);
                                break;
                            }
                            if (received.EndOfMessage) break;
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    if (ShowLogs) Print($"[TickStream] {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    try { ws?.Dispose(); } catch { }
                }

                try { await Task.Delay(5000, token); } catch { break; }
            }
        }

        private int GetAdjustedHour(DateTime timeUtc, int baseHour, DstRule rule)
        {
            if (rule == DstRule.None || baseHour == 0) return baseHour;

            bool isDst = false;
            int y = timeUtc.Year;

            if (rule == DstRule.US)
            {
                // US: Từ Chủ nhật thứ 2 của tháng 3 đến Chủ nhật đầu tiên của tháng 11
                DateTime start = GetNthSunday(y, 3, 2).AddHours(7); // 2:00 AM EST = 7:00 AM UTC
                DateTime end = GetNthSunday(y, 11, 1).AddHours(6);  // 2:00 AM EDT = 6:00 AM UTC
                isDst = timeUtc >= start && timeUtc < end;
            }
            else if (rule == DstRule.Europe)
            {
                // Europe: Từ Chủ nhật cuối cùng của tháng 3 đến Chủ nhật cuối cùng của tháng 10
                DateTime start = GetLastSunday(y, 3).AddHours(1); // 1:00 AM UTC
                DateTime end = GetLastSunday(y, 10).AddHours(1);  // 1:00 AM UTC
                isDst = timeUtc >= start && timeUtc < end;
            }

            // Vào mùa hè (DST), giờ địa phương tiến lên 1 tiếng.
            // Để giữ nguyên giờ mở cửa địa phương (vd 8:00 AM London), giờ UTC phải LÙI lại 1 tiếng (thành 7:00 AM UTC).
            int adjustedHour = isDst ? baseHour - 1 : baseHour;
            
            // Handle negative hour (cross midnight backwards)
            if (adjustedHour < 0) adjustedHour += 24;
            
            return adjustedHour;
        }

        private DateTime GetNthSunday(int year, int month, int n)
        {
            DateTime firstDay = new DateTime(year, month, 1);
            int offset = (7 - (int)firstDay.DayOfWeek) % 7;
            return firstDay.AddDays(offset + (n - 1) * 7);
        }

        private DateTime GetLastSunday(int year, int month)
        {
            DateTime lastDay = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            int offset = (int)lastDay.DayOfWeek;
            return lastDay.AddDays(-offset);
        }
    }
}
