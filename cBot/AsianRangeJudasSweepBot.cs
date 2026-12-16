using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    public enum AiConnectionMode
    {
        Direct_OpenRouter_DashScope,
        Local_Python_Server
    }

    public enum BreakEvenTriggerMode
    {
        Risk_Reward_Ratio,
        Fixed_Pips
    }

    public enum AntiFomoToleranceMode
    {
        Dynamic_ATR_Percent,
        Fixed_Pips
    }
    public enum JudasDstRule
    {
        Auto,   // Auto: London follows Europe DST, New York follows US DST
        None,   // Manual/Fixed UTC hours
        Europe, // Always follows Europe DST (BST)
        US      // Always follows US DST (EDT)
    }

    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.FullAccess)]
    public class Asian_Range_Judas_Sweep_AI_Bot : Robot
    {
        [Parameter("SmartBot Template \nCreator: Nguyen van Cong\nTelegram:+84979404641\nEmail:nvcong89@live.com", DefaultValue = "Asian Range Judas Sweep AI Bot +84979404641")]
        public string Message { get; set; }

        #region Initial Setting
        [Parameter("Label", Group = "Initial Setting", DefaultValue = "Asian Range Judas Sweep AI Bot")]
        public string label { get; set; }

        #region AI Agent Parameters
        [Parameter("Direct AI Cloud API (OpenRouter/Qwen) ?", Group = "AI Agent Settings", DefaultValue = false)]
        public bool UseDirectAiApi { get; set; }

        public AiConnectionMode AiMode => UseDirectAiApi ? AiConnectionMode.Direct_OpenRouter_DashScope : AiConnectionMode.Local_Python_Server;

        [Parameter("Bot ID", Group = "AI Agent Settings", DefaultValue = "Asian Range Judas Sweep AI Bot")]
        public string BotId { get; set; }

        [Parameter("AI Endpoint URL", Group = "AI Agent Settings", DefaultValue = "https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions")]
        public string ApiUrl { get; set; }

        [Parameter("AI API Key (Bearer Token)", Group = "AI Agent Settings", DefaultValue = "")]
        public string AiApiKey { get; set; }

        [Parameter("AI Model Name", Group = "AI Agent Settings", DefaultValue = "qwen3.7-flash")]
        public string AiModelName { get; set; }

        [Parameter("AI Min Confidence (%)", Group = "AI Agent Settings", DefaultValue = 70.0, MinValue = 0.0, MaxValue = 100.0)]
        public double AiConfidenceThreshold { get; set; }

        [Parameter("AI Timeout (Seconds)", Group = "AI Agent Settings", DefaultValue = 300, MinValue = 5, MaxValue = 600)]
        public int aiTimeoutSeconds { get; set; }

        [Parameter("Enable Dashboard Telemetry", Group = "AI Agent Settings", DefaultValue = true)]
        public bool EnableDashboardTelemetry { get; set; }
        [Parameter("Dashboard Server URL", Group = "AI Agent Settings", DefaultValue = "http://127.0.0.1:8000")]
        public string DashboardServerUrl { get; set; }

        // Live tick stream over the cBot WebSocket (/ws/cbot): one small message per interval with
        // bid/ask plus the broker's P&L while a position is open. The HTTP /api/tick route costs
        // ~86 ms of server CPU per call against ~1.6 ms here, which is why periodic HTTP ticks were
        // previously switched off entirely. 0 disables the stream.
        [Parameter("Tick Stream (ms, 0=off)", Group = "AI Agent Settings", DefaultValue = 1000, MinValue = 0)]
        public int TickStreamMs { get; set; }

        // Dashboard commands (Close, Close & Stop, Pause) are polled from /api/cbot/commands.
        // 0 turns them off.
        [Parameter("Command Poll (ms, 0=off)", Group = "AI Agent Settings", DefaultValue = 2000, MinValue = 0)]
        public int CommandPollMs { get; set; }
        [Parameter("Account Label (optional)", Group = "AI Agent Settings", DefaultValue = "")]
        public string AccountLabel { get; set; }

        [Parameter("AI Gate Mode (Pre-filter: EMA cross â†’ AI entry)", Group = "AI Agent Settings", DefaultValue = true)]
        public bool UseAiGateMode { get; set; }
        [Parameter("Enable Indicator (EMA) Close in AI Mode ?", Group = "AI Agent Settings", DefaultValue = false)]
        public bool enableIndicatorCloseInAiMode { get; set; }


        [Parameter("AI SL Minimum Floor (pips, 0=disabled)", Group = "AI Agent Settings", DefaultValue = 200.0, MinValue = 0)]
        public double AiSlMinFloorPips { get; set; }
        #endregion

        [Parameter("Calculate on Bar Closed: ", Group = "Initial Setting", DefaultValue = true)]
        public bool _calculateOnBarClosed { get; set; }

        [Parameter("TradeType - BUY :", Group = "Initial Setting", DefaultValue = true)]
        public bool enableTradeTypeBuy { get; set; }

        [Parameter("TradeType - SELL : ", Group = "Initial Setting", DefaultValue = true)]
        public bool enableTradeTypeSELL { get; set; }

        [Parameter("Reverse Condition : ", Group = "Initial Setting", DefaultValue = false)]
        public bool reverseCondition { get; set; }

        [Parameter("Maximum number of orders allowed to be opened: ", Group = "Initial Setting", DefaultValue = 1)]
        public int maxPermittedOrder { get; set; }

        [Parameter("Show signal on Chart ? ", Group = "Initial Setting", DefaultValue = false)]
        public bool showSignal { get; set; }

        [Parameter("Show Indicator on Chart ? ", Group = "Initial Setting", DefaultValue = false)]
        public bool showIndicator { get; set; }

        [Parameter("Block reopening after manual close until close signal ? ", Group = "Initial Setting", DefaultValue = true)]
        public bool blockReopenUntilCloseSignal { get; set; }
        #endregion

        #region Strategy Parameters (Asian Range & Judas Sweep)
        [Parameter("Asian Session Start (UTC Hour)", Group = "Asian Range & Judas Sweep", DefaultValue = 0, MinValue = 0, MaxValue = 23)]
        public int asianStartHour { get; set; }

        [Parameter("Asian Session End (UTC Hour)", Group = "Asian Range & Judas Sweep", DefaultValue = 6, MinValue = 0, MaxValue = 23)]
        public int asianEndHour { get; set; }

        [Parameter("Min Asian Range (Pips)", Group = "Asian Range & Judas Sweep", DefaultValue = 50.0, MinValue = 5.0, MaxValue = 500000.0)]
        public double minAsianRangePips { get; set; }

        [Parameter("Max Asian Range (Pips)", Group = "Asian Range & Judas Sweep", DefaultValue = 350.0, MinValue = 20.0, MaxValue = 1000000.0)]
        public double maxAsianRangePips { get; set; }

        [Parameter("London Killzone Start (UTC Hour)", Group = "Asian Range & Judas Sweep", DefaultValue = 7, MinValue = 0, MaxValue = 23)]
        public int londonStartHour { get; set; }

        [Parameter("London Killzone End (UTC Hour)", Group = "Asian Range & Judas Sweep", DefaultValue = 10, MinValue = 0, MaxValue = 23)]
        public int londonEndHour { get; set; }

        [Parameter("NY Killzone Start (UTC Hour)", Group = "Asian Range & Judas Sweep", DefaultValue = 12, MinValue = 0, MaxValue = 23)]
        public int nyStartHour { get; set; }

        [Parameter("NY Killzone End (UTC Hour)", Group = "Asian Range & Judas Sweep", DefaultValue = 16, MinValue = 0, MaxValue = 23)]
        public int nyEndHour { get; set; }
        [Parameter("DST Rule (Auto-adjust Summer/Winter)", Group = "Asian Range & Judas Sweep", DefaultValue = JudasDstRule.Auto)]
        public JudasDstRule dstRule { get; set; }

        [Parameter("Judas Sweep Buffer (Pips)", Group = "Asian Range & Judas Sweep", DefaultValue = 15.0, MinValue = 1.0, MaxValue = 50000.0)]
        public double sweepBufferPips { get; set; }

        [Parameter("Draw Asian Range Visuals", Group = "Asian Range & Judas Sweep", DefaultValue = true)]
        public bool drawAsianRangeVisuals { get; set; }

        [Parameter("Max Entry Extension (% of Asian Range)", Group = "Asian Range & Judas Sweep", DefaultValue = 25.0, MinValue = 0.0, MaxValue = 100.0)]
        public double maxEntryExtensionRangePct { get; set; }
        [Parameter("Require Rejection Wick (Pinbar)?", Group = "Asian Range & Judas Sweep", DefaultValue = true)]
        public bool requireRejectionWick { get; set; }

        [Parameter("Min Rejection Wick Ratio", Group = "Asian Range & Judas Sweep", DefaultValue = 0.35, MinValue = 0.1, MaxValue = 0.9, Step = 0.05)]
        public double minRejectionWickRatio { get; set; }

        [Parameter("Fast EMA Period", Group = "Strategy Indicators", DefaultValue = 9, MinValue = 1, MaxValue = 200)]
        public int fastEmaPeriod { get; set; }

        [Parameter("Slow EMA Period", Group = "Strategy Indicators", DefaultValue = 21, MinValue = 1, MaxValue = 500)]
        public int slowEmaPeriod { get; set; }

        [Parameter("Enable RSI Filter", Group = "Strategy Indicators", DefaultValue = false)]
        public bool enableRsiFilter { get; set; }

        [Parameter("RSI Period", Group = "Strategy Indicators", DefaultValue = 14, MinValue = 1, MaxValue = 100)]
        public int periodRSI { get; set; }

        [Parameter("RSI Overbought Level (Max for Buy)", Group = "Strategy Indicators", DefaultValue = 70.0, MinValue = 1.0, MaxValue = 100.0)]
        public double rsiOverbought { get; set; }

        [Parameter("RSI Oversold Level (Min for Sell)", Group = "Strategy Indicators", DefaultValue = 30.0, MinValue = 1.0, MaxValue = 100.0)]
        public double rsiOversold { get; set; }
        #endregion

        #region News Filter Parameters
        [Parameter("Enable Auto News Filter ?", Group = "News Filter", DefaultValue = true)]
        public bool enableNewsFilter { get; set; }

        [Parameter("Pause Before High News (Mins)", Group = "News Filter", DefaultValue = 30, MinValue = 5)]
        public int pauseBeforeNewsMins { get; set; }

        [Parameter("Pause After High News (Mins)", Group = "News Filter", DefaultValue = 30, MinValue = 5)]
        public int pauseAfterNewsMins { get; set; }

        [Parameter("Filter High Impact News Only", Group = "News Filter", DefaultValue = true)]
        public bool highImpactOnly { get; set; }

        [Parameter("Close Open Positions Before High News ?", Group = "News Filter", DefaultValue = false)]
        public bool closePositionsBeforeNews { get; set; }
        #endregion

        #region Setting Stop Loss and Take Profit
        private string _lastAgentReason = "";

        [Parameter("Enable StopLoss & TakeProfit to % ?", DefaultValue = true, Group = "Setting Stop Loss and Take Profit")]
        public bool SLTPpercentage { get; set; }

        [Parameter("Take Profit [%]", DefaultValue = 3.0, Group = "Setting Stop Loss and Take Profit", MinValue = 0.001)]
        public double takeprofitPercentage { get; set; }

        [Parameter("Stop Loss [%]", DefaultValue = 1.5, Group = "Setting Stop Loss and Take Profit", MinValue = 0.001)]
        public double stoplossPercentage { get; set; }

        [Parameter("Take Profit [pips]", DefaultValue = 300, Group = "Setting Stop Loss and Take Profit")]
        public double takeprofitPip { get; set; }

        [Parameter("Stop Loss [pips]", DefaultValue = 150, Group = "Setting Stop Loss and Take Profit")]
        public double stoplossPip { get; set; }
        #endregion

        #region Setting Trading Volume
        [Parameter("[Lots] Maximum allowed Volume per order", Group = "Setting Trading Volume", DefaultValue = 10)]
        public double maxVol { get; set; }

        [Parameter("Enable fixed Volume ?", Group = "Setting Trading Volume", DefaultValue = false)]
        public bool enableFixedVol { get; set; }

        [Parameter("[Lots] Fixed Volume: ", Group = "Setting Trading Volume", DefaultValue = 0.01)]
        public double _fixedVolLots { get; set; }

        [Parameter("Enable Volume by % risk of account ?", Group = "Setting Trading Volume", DefaultValue = true)]
        public bool _voltoAccount { get; set; }

        [Parameter("[%] Risk of account", Group = "Setting Trading Volume", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 100, Step = 0.1)]
        public double riskFactor { get; set; }
        #endregion

        #region High-Watermark Equity Drawdown Protection (Circuit Breaker)
        [Parameter("Enable High-Watermark Equity Protection ?", Group = "Equity Protection (Circuit Breaker)", DefaultValue = false)]
        public bool enableEquityProtection { get; set; }

        [Parameter("Max Equity Drawdown Threshold (%)", Group = "Equity Protection (Circuit Breaker)", DefaultValue = 15.0, MinValue = 1.0, MaxValue = 80.0)]
        public double maxEquityDDPercent { get; set; }

        [Parameter("Risk Factor Reduction Ratio", Group = "Equity Protection (Circuit Breaker)", DefaultValue = 0.5, MinValue = 0.1, MaxValue = 1.0)]
        public double ddRiskReductionRatio { get; set; }
        #endregion

        #region Setting Trailing Stop Loss (TSL)
        [Parameter("Enable Trailing Stop", Group = "Setting Trailing Stop Loss (TSL)", DefaultValue = false)]
        public bool enableTrailingStop { get; set; }

        [Parameter("Trigger point of TSL (pips)", Group = "Setting Trailing Stop Loss (TSL)", DefaultValue = 300)]
        public double TrailingStopTrigger { get; set; }

        [Parameter("Distance of TSL (pips)", Group = "Setting Trailing Stop Loss (TSL)", DefaultValue = 150)]
        public double TrailingStopStep { get; set; }
        #endregion

        #region Setting Break Even Parameters
        [Parameter("Enable Moving Stoploss to break even price? ", Group = "Setting Break Even", DefaultValue = false)]
        public bool enableBreakEvenPrice { get; set; }

        [Parameter("Break Even Trigger Mode", Group = "Setting Break Even", DefaultValue = BreakEvenTriggerMode.Risk_Reward_Ratio)]
        public BreakEvenTriggerMode breakEvenMode { get; set; }

        [Parameter("Trigger Point (R:R Ratio)", Group = "Setting Break Even", DefaultValue = 1.5, MinValue = 0.3, MaxValue = 10.0, Step = 0.1)]
        public double breakEvenRrTrigger { get; set; }

        [Parameter("Trigger point of break even [pips]", Group = "Setting Break Even", DefaultValue = 250)]
        public double breakEvenTrigger { get; set; }

        [Parameter("Break Even Extra Buffer (pips)", Group = "Setting Break Even", DefaultValue = 2.0, MinValue = 0.0)]
        public double breakEvenExtraPips { get; set; }

        [Parameter("Enable Trailing Stop ? ", Group = "Setting Break Even", DefaultValue = false)]
        public bool enableTrailingStopFromBreakEven { get; set; }
        #endregion

        #region Anti-FOMO & Candle Wick Retracement Parameters
        [Parameter("Enable Wick Retracement Hunting?", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = true)]
        public bool enableWickRetracementHunting { get; set; }

        [Parameter("Tolerance Mode", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = AntiFomoToleranceMode.Dynamic_ATR_Percent)]
        public AntiFomoToleranceMode antiFomoToleranceMode { get; set; }

        [Parameter("Slippage Tolerance (% of ATR)", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = 10.0, MinValue = 1.0, MaxValue = 50.0, Step = 0.5)]
        public double slippageToleranceAtrPercent { get; set; }

        [Parameter("Pullback Target Buffer (% of ATR)", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = 5.0, MinValue = 0.0, MaxValue = 30.0, Step = 0.5)]
        public double pullbackBufferAtrPercent { get; set; }

        [Parameter("Fixed Slippage (pips - fallback)", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = 5.0, MinValue = 0.5, MaxValue = 100.0, Step = 0.5)]
        public double slippageTolerancePips { get; set; }

        [Parameter("Fixed Pullback Buffer (pips - fallback)", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = 2.0, MinValue = 0.0, MaxValue = 50.0, Step = 0.5)]
        public double pullbackBufferPips { get; set; }

        [Parameter("Max Staging Wait (minutes)", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = 8, MinValue = 1, MaxValue = 60)]
        public int maxStagingWaitMinutes { get; set; }

        [Parameter("Cancel If TP Reached (%)", Group = "Anti-FOMO & Candle Wick Retracement", DefaultValue = 50.0, MinValue = 10.0, MaxValue = 90.0, Step = 5.0)]
        public double cancelIfTpReachedPercent { get; set; }
        #endregion

        #region Setting DCA Parameters
        [Parameter("Enable DCA mode ?", Group = "Setting DCA", DefaultValue = false)]
        public bool dcaEnable { get; set; }

        [Parameter("Set SL,TP to first order ?", Group = "Setting DCA", DefaultValue = true)]
        public bool setSLTPtoFirsOrder { get; set; }

        [Parameter("Enable Averaging down ?", Group = "Setting DCA", DefaultValue = true)]
        public bool dcaDown { get; set; }

        [Parameter("Enable Averaging up ?", Group = "Setting DCA", DefaultValue = false)]
        public bool dcaUp { get; set; }

        [Parameter("Only close a deal when hit stoploss or takeprofit ?", Group = "Setting DCA", DefaultValue = false)]
        public bool dca_closeDealbySLTP { get; set; }

        [Parameter("DCA with fixed volume?", Group = "Setting DCA", DefaultValue = false)]
        public bool dcaEnableFixVol { get; set; }

        [Parameter("DCA with increment volume?", Group = "Setting DCA", DefaultValue = false)]
        public bool dcaEnableIncreaseVol { get; set; }

        [Parameter("DCA with double Volume?", Group = "Setting DCA", DefaultValue = true)]
        public bool dcaEnableDoubleVol { get; set; }

        [Parameter("Price range for DCA [pips]", Group = "Setting DCA", DefaultValue = 200)]
        public double dca_Distance { get; set; }

        [Parameter("Consider condition of Bot's strategy ?", Group = "Setting DCA", DefaultValue = false)]
        public bool dcaEnableBotCondition { get; set; }

        [Parameter("Close single order when profit reaches threshold?", Group = "Setting DCA", DefaultValue = false)]
        public bool dca_enableProfittoClose_singleOrder { get; set; }

        [Parameter("Profit threshold to close single order [usd]", Group = "Setting DCA", DefaultValue = 10)]
        public double dca_profittoClose_singleOder { get; set; }

        [Parameter("Close all orders when profit reaches threshold?", Group = "Setting DCA", DefaultValue = false)]
        public bool dca_enableProfittoClose { get; set; }

        [Parameter("Profit threshold to close all orders [usd]", Group = "Setting DCA", DefaultValue = 100)]
        public double profittoClose { get; set; }

        [Parameter("Close when profit pulls back from peak?", Group = "Setting DCA", DefaultValue = true)]
        public bool dcaPullBackToClose { get; set; }

        [Parameter("Pullback distance [pips]", Group = "Setting DCA", DefaultValue = 300)]
        public double dcaPullBackPips { get; set; }

        [Parameter("Enable profit percentage to close all ?", Group = "Setting DCA", DefaultValue = true)]
        public bool dcaProfitPercentageToCloseAll { get; set; }

        [Parameter("Profit percentage to close all [%]", Group = "Setting DCA", DefaultValue = 100)]
        public double dcaProfitPercent { get; set; }
        #endregion

        #region Telegram Integration
        [Parameter("Enable Telegram Alerts", Group = "Telegram Integration", DefaultValue = true)]
        public bool enableTelegramAlerts { get; set; }

        [Parameter("Telegram Bot Token", Group = "Telegram Integration", DefaultValue = "")]
        public string telegramBotToken { get; set; }

        [Parameter("Telegram Chat ID", Group = "Telegram Integration", DefaultValue = "")]
        public string telegramChatId { get; set; }

        [Parameter("Send Chart Screenshot on Signal", Group = "Telegram Integration", DefaultValue = false)]
        public bool sendChartScreenshot { get; set; }
        #endregion

        #region UI & Info Panel
        [Parameter("Show Info Panel on Chart", Group = "UI & Info Panel", DefaultValue = true)]
        public bool showInfoPanel { get; set; }

        [Parameter("Local Time UTC Offset (Hours)", Group = "UI & Info Panel", DefaultValue = 7, MinValue = -12, MaxValue = 14)]
        public double customUTCOffset { get; set; }
        #endregion

        #region In-Code Expiry & Licensing
        private readonly DateTime ExpiryDate = new DateTime(2026, 12, 30);
        private readonly DateTime StartDate = new DateTime(2024, 1, 1);
        private readonly bool Unlimited_License = true;
        private bool _isExpired = false;
        #endregion

        #region Fields
        private bool _waitingForCloseSignalBuy = false;
        private bool _waitingForCloseSignalSell = false;

        private bool TPhitBuy = false;
        private bool TPhitSell = false;

        private bool _buyCondition = false;
        private bool _sellCondition = false;
        private bool _closeBuyCondition = false;
        private bool _closeSellCondition = false;

        private DateTime _lastStopLossTime;
        private bool _isWaiting = false;

        private double _asianHigh = 0;
        private double _asianLow = 0;
        private double _asianRangePips = 0;
        private DateTime _asianSessionDate = DateTime.MinValue;
        private bool _highSwept = false;
        private bool _lowSwept = false;
        private string _activeKillzone = "Outside Killzones";
        // One-sweep-per-Asian-boundary-per-session bookkeeping (repeat liquidity grab prevention)
        private bool _sessionBuyTaken = false;
        private bool _sessionSellTaken = false;
        // Structural invalidation: Asian boundary broken by a decisive close (breakout day)
        private bool _asianLowBroken = false;
        private bool _asianHighBroken = false;
        private DateTime _lastStructCheckBarTime = DateTime.MinValue;

        private MovingAverage fastEma;
        private MovingAverage slowEma;
        private RelativeStrengthIndex rsi;
        private AverageTrueRange atr;

        private Bars _h1Bars;
        private Bars _h4Bars;
        private MovingAverage _h1FastEma;
        private MovingAverage _h1SlowEma;
        private RelativeStrengthIndex _h1Rsi;
        private MovingAverage _h4FastEma;
        private MovingAverage _h4SlowEma;
        private RelativeStrengthIndex _h4Rsi;

        private double takeprofit;
        private double stoploss;
        private double _calculatedVol = 0.01;

        private double _peakEquity = 0;
        private double _currentDrawdownPercent = 0;
        private bool _isCircuitBreakerActive = false;

        private Dictionary<int, bool> _movedToBreakEven = new Dictionary<int, bool>();
        private enum StagedActionState { None, Armed_Buy, Armed_Sell }
        private StagedActionState _stagedState = StagedActionState.None;
        private AgentDecision _stagedDecision = null;
        private DateTime _stagedBarOpenTime = DateTime.MinValue;
        private DateTime _stagedExpiryTime = DateTime.MinValue;
        private double _stagedTargetPullbackPrice = 0.0;
        private double _stagedVolumeUnits = 0.0;
        private double _stagedSlPips = 0.0;
        private double _stagedTpPips = 0.0;

        private Position dcaStartPosition = null;
        private Position dcaEndPosition_down = null;
        private Position dcaEndPosition_up = null;
        private DateTime dcalastEntryTime;

        public class NewsEvent
        {
            public string Title { get; set; }
            public string Country { get; set; }
            public DateTime Date { get; set; }
            public string Impact { get; set; }
        }

        private readonly List<NewsEvent> _newsEvents = new List<NewsEvent>();
        private DateTime _lastNewsFetchTime = DateTime.MinValue;
        private DateTime _lastNewsFetchAttempt = DateTime.MinValue;
        #endregion

        #region AI Agent Fields
        private HttpClient _httpClient;
        private int _consecutiveAiFailures = 0;
        private DateTime _aiCooldownUntil = DateTime.MinValue;
        // Pre-filter gate state
        private string _allowedAiDirection = "NONE"; // "BUY", "SELL", "MANAGE_ONLY", "NONE"
        private string _traditionalSignal   = "NONE"; // "EMA_CROSS_BUY", "EMA_CROSS_SELL", "NONE"
        private int    _barsSinceCross      = 0;      // bars elapsed since last EMA cross
        private int    _lastCrossBarIndex   = -1;     // bar index of most recent cross
        private DateTime _lastCrossBarTime  = DateTime.MinValue; // open time of that cross bar (an index taken in an older series is not reusable)
        private const  int CrossSignalWindowBars = 3; // a sweep signal stays actionable for this many bars

        // ---- Live tick stream (/ws/cbot) ----
        // OnTick only fills in a frame; a background task owns the socket so trade management
        // never waits on the network.
        private CancellationTokenSource _tickStreamCts;
        private readonly object _tickFrameLock = new object();
        private double _tickFrameBid, _tickFrameAsk, _tickFramePnl, _tickFramePips;
        private double? _tickFrameSl, _tickFrameTp, _tickFrameSlPnl, _tickFrameTpPnl;
        private bool _tickFrameHasPnl;
        private long _tickFrameStamp;
        private DateTime _lastTickFrameAt = DateTime.MinValue;
        // When OnBarClosed last handled a bar, carried on every tick frame as the watchdog's
        // bar heartbeat (the bot calls /trade only on a fresh sweep, so that is none).
        private DateTime _lastBarHandled = DateTime.MinValue;
        private string _tickFrameLastBar;
        #endregion

        #region Robot Events
        // Deposit currency ("JPY", "USD"), read once on the cBot thread and sent with every
        // account report so the dashboard shows money in the account's own currency.
        private string _accountCurrency;

        protected override void OnStart()
        {
            _accountCurrency = Account.Asset?.Name;
            try { InitializeLicense(); } catch (Exception ex) { Print($"[License Init Warning] {ex.Message}"); }
            if (_isExpired) return;

            try { InitializeNewsFilter(); } catch (Exception ex) { Print($"[News Init Warning] {ex.Message}"); }
            try { InitializeRiskManagement(); } catch (Exception ex) { Print($"[Risk Init Warning] {ex.Message}"); }
            try { InitializeStrategyIndicators(); } catch (Exception ex) { Print($"[Indicators Init Warning] {ex.Message}"); }
            try { InitializeUI(); } catch (Exception ex) { Print($"[UI Init Warning] {ex.Message}"); }
            try { InitializeAsianSession(); } catch (Exception ex) { Print($"[Asian Range Init Warning] {ex.Message}"); }
            try { RestoreAfterRestart(); } catch (Exception ex) { Print($"[State] Restore after restart failed: {ex.Message}"); }
            GetAdjustedKillzoneHours(Server.Time, out int lStart, out int lEnd, out int nyStart, out int nyEnd);
            bool isEurDst = IsEuropeDst(Server.Time);
            bool isUsDst = IsUsDst(Server.Time);
            Print($"[DST Time Sync] Rule: {dstRule} | Europe: {(isEurDst ? "Summer (BST)" : "Winter (GMT)")} -> London KZ: {lStart:D2}:00 - {lEnd:D2}:00 UTC | US: {(isUsDst ? "Summer (EDT)" : "Winter (EST)")} -> NY KZ: {nyStart:D2}:30 - {nyEnd:D2}:00 UTC");


            // uvicorn closes an idle keep-alive connection after 5 s, while .NET keeps it pooled for a
            // minute and can reuse it just as the server closes it: a lost position report on
            // 2026-09-24. Retire idle connections first.
            _httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(4) });
            _httpClient.Timeout = TimeSpan.FromSeconds(aiTimeoutSeconds > 0 ? aiTimeoutSeconds : 300);
            Print($"cBot Agent Template HTTP calls ENABLED in mode: {RunningMode} | AI Mode: {AiMode}");

            Positions.Closed += OnPositionsClosed;
            Positions.Opened += OnPositionsOpened;

            _lastStopLossTime = DateTime.MinValue;
            _isWaiting = false;
            _consecutiveAiFailures = 0;
            _aiCooldownUntil = DateTime.MinValue;

            if (AiMode == AiConnectionMode.Direct_OpenRouter_DashScope)
            {
                LogApiKeyResolution();
            }

            Print(label + " Started successfully. Bot is running...");

            StartTickStream();
            StartCommandPoll();

            _ = SendStateToAgentAsync();
        }

        protected override void OnBarClosed()
        {
            try
            {
                if (_isExpired)
                {
                    MarkBarHandled();  // idle on purpose; a restart cannot fix an expired licence
                    return;
                }

                CheckNewsEvents();

                // The bar that closed: the last bar is sometimes already the next one here
                // (see ClosedBarIndex), and every read below is about the closed bar.
                int closedIdx = ClosedBarIndex();

                // Track Asian session range & golden killzones.
                // Sample the bar that closed, by its OpenTime, NOT Server.Time: Server.Time is
                // the tick that CLOSED the bar, one bar-width later. Using it dropped the
                // 05:45-06:00 bar from the session and folded the 23:45-00:00 bar of the
                // previous day in (resetting the range). Matches InitializeAsianSession.
                TrackAsianSession(Bars[closedIdx]);
                bool inKillzone = IsGoldenKillzone(Server.Time, out _activeKillzone);

                // Evaluate Judas Sweep signals (respecting reverseCondition)
                CheckJudasSweep(closedIdx, out bool sweepBuy, out bool sweepSell, out string sweepSignal);
                bool rawBuy  = !reverseCondition ? sweepBuy  : sweepSell;
                bool rawSell = !reverseCondition ? sweepSell : sweepBuy;

                // ── Update pre-filter gate state ───────────────────────────────────
                if (rawBuy && !rawSell)
                {
                    _allowedAiDirection = "BUY";
                    _traditionalSignal  = sweepSignal;
                    _lastCrossBarIndex  = closedIdx;
                    _lastCrossBarTime   = Bars[closedIdx].OpenTime;
                    _barsSinceCross     = 0;
                }
                else if (rawSell && !rawBuy)
                {
                    _allowedAiDirection = "SELL";
                    _traditionalSignal  = sweepSignal;
                    _lastCrossBarIndex  = closedIdx;
                    _lastCrossBarTime   = Bars[closedIdx].OpenTime;
                    _barsSinceCross     = 0;
                }
                else if (_lastCrossBarIndex >= 0)
                {
                    // The bar series can be re-published on a broker reconnect, so an index taken in a
                    // previous series is not reusable: it yielded a negative _barsSinceCross, which passed
                    // the `<= CrossSignalWindowBars` freshness gate below and fed a negative
                    // signal_window_bars to the AI. Re-anchor on the cross bar's open time, and drop the
                    // signal when that bar is no longer in the series.
                    if (_lastCrossBarIndex < Bars.Count && Bars[_lastCrossBarIndex].OpenTime == _lastCrossBarTime)
                    {
                        _barsSinceCross = closedIdx - _lastCrossBarIndex;
                    }
                    else
                    {
                        _lastCrossBarIndex = -1;
                        _barsSinceCross    = CrossSignalWindowBars + 1;
                    }

                    if (_barsSinceCross > CrossSignalWindowBars)
                    {
                        _allowedAiDirection = "NONE";
                        _traditionalSignal  = "NONE";
                    }
                }
                else
                {
                    _allowedAiDirection = "NONE";
                    _traditionalSignal  = "NONE";
                }
                // ───────────────────────────────────────────────────────────────────

                if (UseAiGateMode && _calculateOnBarClosed && enableIndicatorCloseInAiMode)
                {
                    // GATE MODE: Traditional logic handles CLOSE signals only.
                    // AI Agent is the sole authority for new ENTRY decisions.
                    bool rawCloseBuy  = !reverseCondition ? closeBuyCondition()  : closeSellCondition();
                    bool rawCloseSell = !reverseCondition ? closeSellCondition() : closeBuyCondition();

                    if (rawCloseBuy && buyPositions(label).Length > 0)
                    {
                        ClosePositions(label, TradeType.Buy, "Indicator Close Signal");
                        _waitingForCloseSignalBuy = false;
                    }
                    if (rawCloseSell && sellPositions(label).Length > 0)
                    {
                        ClosePositions(label, TradeType.Sell, "Indicator Close Signal");
                        _waitingForCloseSignalSell = false;
                    }
                }
                else if (!UseAiGateMode && _calculateOnBarClosed)
                {
                    // LEGACY MODE: Traditional logic handles everything directly (backward compatible)
                    _buyCondition       = rawBuy;
                    _sellCondition      = rawSell;
                    _closeBuyCondition  = !reverseCondition ? closeBuyCondition()  : closeSellCondition();
                    _closeSellCondition = !reverseCondition ? closeSellCondition() : closeBuyCondition();
                    createOrder();
                    resetConditions();
                }

                ProcessBreakEvenLogic();
                ProcessDCALogic();
                UpdateUIPanel();

                if (_httpClient != null)
                {
                    bool hasOpenPos   = Positions.FindAll(label, SymbolName).Length > 0;
                    // Gate Mode: call AI only when sweep signal is fresh (<=3 bars) AND direction is BUY or SELL, OR when managing open positions
                    bool gateOpen     = UseAiGateMode && _barsSinceCross <= CrossSignalWindowBars && (_allowedAiDirection == "BUY" || _allowedAiDirection == "SELL");
                    bool shouldCallAi = !UseAiGateMode || gateOpen || (UseAiGateMode && hasOpenPos);

                    if (shouldCallAi)
                    {
                        // Pass gate direction; use MANAGE_ONLY when only managing existing positions
                        string contextDir = (UseAiGateMode && hasOpenPos && !gateOpen) ? "MANAGE_ONLY" : _allowedAiDirection;
                        _ = SendStateToAgentAsync(contextDir);
                    }
                }

                MarkBarHandled();
            }
            catch (Exception ex)
            {
                Print($"[CRITICAL ERROR in OnBarClosed] {ex.Message}\n{ex.StackTrace}");
            }
        }

        private void MarkBarHandled()
        {
            // Server.Time, not the last bar's open time: inside OnBarClosed that is sometimes the
            // bar that just opened, so the open time repeated across two bars (2026-09-23).
            _lastBarHandled = Server.Time;
        }

        protected override void OnTick()
        {
            if (_isExpired) return;
            CheckStructuralInvalidation();
            ProcessStagedOrderExecution();


            if (enableTrailingStop) { TrailingStop(); }

            ProcessBreakEvenLogic();
            ProcessDCALogic();

            if (_isWaiting && Server.Time >= _lastStopLossTime.AddSeconds(30))
            {
                _isWaiting = false;
            }

            if (!_calculateOnBarClosed && _isWaiting == false)
            {
                if (!reverseCondition)
                {
                    _buyCondition = buyCondition();
                    _sellCondition = sellCondition();
                    _closeBuyCondition = closeBuyCondition();
                    _closeSellCondition = closeSellCondition();
                }
                else
                {
                    _buyCondition = sellCondition();
                    _sellCondition = buyCondition();
                    _closeBuyCondition = closeSellCondition();
                    _closeSellCondition = closeBuyCondition();
                }

                createOrder();
                resetConditions();
            }

            // Publish the latest prices/P&L for the tick stream (throttled inside)
            PublishTickFrame();
        }

        private void resetConditions()
        {
            _buyCondition = false;
            _sellCondition = false;
            _closeBuyCondition = false;
            _closeSellCondition = false;
        }

        private void resetFlagsforManualClosed()
        {
            _waitingForCloseSignalBuy = false;
            _waitingForCloseSignalSell = false;
            _movedToBreakEven.Clear();
        }

        private void createOrder()
        {
            if (_closeBuyCondition && buyPositions(label).Length > 0)
            {
                ClosePositions(label, TradeType.Buy, "Indicator Close Signal");
                _waitingForCloseSignalBuy = false;
            }

            if (_closeSellCondition && sellPositions(label).Length > 0)
            {
                ClosePositions(label, TradeType.Sell, "Indicator Close Signal");
                _waitingForCloseSignalSell = false;
            }

            if (blockReopenUntilCloseSignal && (_waitingForCloseSignalBuy || _waitingForCloseSignalSell))
            {
                return;
            }

            if (_buyCondition && TPhitBuy == false)
            {
                if (enableTradeTypeBuy && buyPositions(label).Length < maxPermittedOrder)
                {
                    TimeSpan timeDifference = Server.Time - dcalastEntryTime;
                    if (timeDifference.TotalSeconds >= 2 && _isWaiting == false)
                    {
                        if (DashboardPauseBlocks("BUY entry")) return;
                        CalculateSLTP(TradeType.Buy, Symbol.Bid);

                        var result = ExecuteMarketOrder(TradeType.Buy, SymbolName, _calculatedVol, label, stoploss, takeprofit);
                        if (result.IsSuccessful)
                        {
                            dcalastEntryTime = result.Position.EntryTime;
                            _ = SendTelegramAlertAsync($"ðŸš€ <b>[{label}] BUY Position Opened</b>\nSymbol: {SymbolName}\nEntry: {result.Position.EntryPrice}\nSL: {stoploss:F1} pips\nTP: {takeprofit:F1} pips");
                            _ = CaptureAndSendChartScreenshotAsync($"Chart screenshot for BUY entry at {result.Position.EntryPrice}");
                        }
                    }
                }
            }

            if (_sellCondition && TPhitSell == false)
            {
                if (enableTradeTypeSELL && sellPositions(label).Length < maxPermittedOrder)
                {
                    TimeSpan timeDifference = Server.Time - dcalastEntryTime;
                    if (timeDifference.TotalSeconds >= 2 && _isWaiting == false)
                    {
                        if (DashboardPauseBlocks("SELL entry")) return;
                        CalculateSLTP(TradeType.Sell, Symbol.Ask);

                        var result = ExecuteMarketOrder(TradeType.Sell, SymbolName, _calculatedVol, label, stoploss, takeprofit);
                        if (result.IsSuccessful)
                        {
                            dcalastEntryTime = result.Position.EntryTime;
                            _ = SendTelegramAlertAsync($"ðŸš€ <b>[{label}] SELL Position Opened</b>\nSymbol: {SymbolName}\nEntry: {result.Position.EntryPrice}\nSL: {stoploss:F1} pips\nTP: {takeprofit:F1} pips");
                            _ = CaptureAndSendChartScreenshotAsync($"Chart screenshot for SELL entry at {result.Position.EntryPrice}");
                        }
                    }
                }
            }
        }

        private Position[] buyPositions(string label)
        {
            return Positions.FindAll(label, SymbolName, TradeType.Buy);
        }

        private Position[] sellPositions(string label)
        {
            return Positions.FindAll(label, SymbolName, TradeType.Sell);
        }

        private void ClosePositions(string label, TradeType tradeType, string reason)
        {
            foreach (var position in Positions.FindAll(label, SymbolName))
            {
                if (position.TradeType == tradeType)
                {
                    CloseWithReason(position, reason);
                }
            }
        }

        private void OnPositionsOpened(PositionOpenedEventArgs args)
        {
            Position openedPosition = args.Position;
            if (openedPosition.Label == label && _httpClient != null)
            {
                double realSlPips = (openedPosition.StopLoss.HasValue && Symbol.PipSize > 0)
                    ? Math.Round(Math.Abs(openedPosition.EntryPrice - openedPosition.StopLoss.Value) / Symbol.PipSize, 1)
                    : stoplossPip;
                double realTpPips = (openedPosition.TakeProfit.HasValue && Symbol.PipSize > 0)
                    ? Math.Round(Math.Abs(openedPosition.EntryPrice - openedPosition.TakeProfit.Value) / Symbol.PipSize, 1)
                    : takeprofitPip;

                _ = ReportPositionOpen(openedPosition, realSlPips, realTpPips, _lastAgentReason);
                _lastAgentReason = "";
                SendLiveTickTelemetry(force: true);
            }
            dcalastEntryTime = openedPosition.EntryTime;
            resetFlagsforManualClosed();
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
            return ClosePosition(pos);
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

        private void OnPositionsClosed(PositionClosedEventArgs args)
        {
            Position closedPosition = args.Position;
            if (closedPosition.Label != label) return;

            _movedToBreakEven.Remove(closedPosition.Id);
            // No fallback to the label's last History trade: before this position's deal is
            // booked, that is the previous position's exit. The level the broker closed
            // at is the better guess, and the live spread the last resort.
            double exitPrice = closedPosition.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
            if (args.Reason == PositionCloseReason.TakeProfit && closedPosition.TakeProfit.HasValue)
                exitPrice = closedPosition.TakeProfit.Value;
            else if (args.Reason == PositionCloseReason.StopLoss && closedPosition.StopLoss.HasValue)
                exitPrice = closedPosition.StopLoss.Value;
            double? bookedExit = FinalClosingPrice(closedPosition);
            if (bookedExit.HasValue)
                exitPrice = bookedExit.Value;

            if (_httpClient != null)
            {
                _ = ReportPositionClosed(closedPosition, closedPosition.NetProfit, exitPrice, ResolveCloseReason(args));
                SendLiveTickTelemetry(force: true);
            }

            if (enableTelegramAlerts)
            {
                string icon = closedPosition.NetProfit >= 0 ? "ðŸ’°" : "ðŸ”»";
                string sign = closedPosition.NetProfit >= 0 ? "+$" : "-$";
                _ = SendTelegramAlertAsync($"{icon} <b>[{label}] Position Closed ({args.Reason})</b>\nSymbol: {SymbolName}\nSide: {closedPosition.TradeType}\nVolume: {closedPosition.VolumeInUnits / Symbol.LotSize:F2} lots\nNet Profit: <b>{sign}{Math.Abs(closedPosition.NetProfit):F2}</b> ({closedPosition.Pips:F1} pips)\nBalance: ${Account.Balance:F2} | Equity: ${Account.Equity:F2}");
            }

            if (args.Reason == PositionCloseReason.Closed)
            {
                if (closedPosition.TradeType == TradeType.Buy && _closeBuyCondition == false)
                {
                    _waitingForCloseSignalBuy = true;
                }
                else if (closedPosition.TradeType == TradeType.Sell && _closeSellCondition == false)
                {
                    _waitingForCloseSignalSell = true;
                }
                else
                {
                    resetFlagsforManualClosed();
                }
            }

            if (args.Reason == PositionCloseReason.TakeProfit)
            {
                if (closedPosition.TradeType == TradeType.Sell)
                {
                    TPhitBuy = false;
                    TPhitSell = true;
                }
                else
                {
                    TPhitBuy = true;
                    TPhitSell = false;
                }
                resetFlagsforManualClosed();
            }

            if (args.Reason == PositionCloseReason.StopLoss)
            {
                resetFlagsforManualClosed();
                _lastStopLossTime = Server.Time;
                _isWaiting = true;
            }
        }

        protected override void OnStop()
        {
            StopTickStream();
            StopCommandPoll();
            Print(label + " Stopped.");
        }
        #endregion

        #region License Management
        private void InitializeLicense()
        {
            if (Unlimited_License)
            {
                _isExpired = false;
                Print("[License] Running in Unlimited Mode.");
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (now > ExpiryDate || now < StartDate)
            {
                _isExpired = true;
                Print($"[License Error] cBot license expired on {ExpiryDate:yyyy-MM-dd}. Stopping execution.");
                DrawExpiryNoticeOnChart();
                Stop();
            }
            else
            {
                _isExpired = false;
                TimeSpan remaining = ExpiryDate - now;
                Print($"[License Valid] License valid until {ExpiryDate:yyyy-MM-dd}. Remaining days: {remaining.TotalDays:F1}");
            }
        }

        private void DrawExpiryNoticeOnChart()
        {
            if (Chart != null)
            {
                Chart.DrawStaticText("ExpiryNotice", "âŒ BOT LICENSE EXPIRED! Contact Author: +84979404641", VerticalAlignment.Center, HorizontalAlignment.Center, Color.Red);
            }
        }
        #endregion

        #region Strategy Indicators & Signal Conditions (EMA Cross Strategy)
        private void InitializeStrategyIndicators()
        {
            fastEma = Indicators.MovingAverage(Bars.ClosePrices, fastEmaPeriod, MovingAverageType.Exponential);
            slowEma = Indicators.MovingAverage(Bars.ClosePrices, slowEmaPeriod, MovingAverageType.Exponential);
            rsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, periodRSI);
            atr = Indicators.AverageTrueRange(14, MovingAverageType.Exponential);

            try
            {
                _h1Bars = MarketData.GetBars(TimeFrame.Hour);
                if (_h1Bars != null)
                {
                    _h1FastEma = Indicators.MovingAverage(_h1Bars.ClosePrices, 9, MovingAverageType.Exponential);
                    _h1SlowEma = Indicators.MovingAverage(_h1Bars.ClosePrices, 21, MovingAverageType.Exponential);
                    _h1Rsi = Indicators.RelativeStrengthIndex(_h1Bars.ClosePrices, 14);
                }
            }
            catch (Exception ex)
            {
                Print($"[MTF Init Notice] H1 Bars initialization: {ex.Message}");
            }

            try
            {
                _h4Bars = MarketData.GetBars(TimeFrame.Hour4);
                if (_h4Bars != null)
                {
                    _h4FastEma = Indicators.MovingAverage(_h4Bars.ClosePrices, 9, MovingAverageType.Exponential);
                    _h4SlowEma = Indicators.MovingAverage(_h4Bars.ClosePrices, 21, MovingAverageType.Exponential);
                    _h4Rsi = Indicators.RelativeStrengthIndex(_h4Bars.ClosePrices, 14);
                }
            }
            catch (Exception ex)
            {
                Print($"[MTF Init Notice] H4 Bars initialization: {ex.Message}");
            }
        }

        private void InitializeAsianSession()
        {
            try
            {
                if (Bars == null || Bars.Count == 0) return;

                DateTime now = Server.Time;
                DateTime targetDate = now.Date;

                int maxLookback = Math.Min(120, Bars.Count);
                double maxHigh = double.MinValue;
                double minLow = double.MaxValue;
                bool foundAny = false;

                // 1. Scan today's Asian session bars
                for (int i = Bars.Count - 1; i >= Bars.Count - maxLookback; i--)
                {
                    if (i < 0) break;
                    var bar = Bars[i];
                    DateTime barTime = bar.OpenTime;

                    if (barTime.Date == targetDate && barTime.Hour >= asianStartHour && barTime.Hour < asianEndHour)
                    {
                        if (bar.High > maxHigh) maxHigh = bar.High;
                        if (bar.Low < minLow) minLow = bar.Low;
                        foundAny = true;
                    }
                }

                // 2. If before or in early Asian session and no bars today yet, fallback to previous trading day
                if (!foundAny && now.Hour < asianEndHour)
                {
                    DateTime prevDate = targetDate.AddDays(now.DayOfWeek == DayOfWeek.Monday ? -3 : -1);
                    for (int i = Bars.Count - 1; i >= Bars.Count - maxLookback; i--)
                    {
                        if (i < 0) break;
                        var bar = Bars[i];
                        DateTime barTime = bar.OpenTime;

                        if (barTime.Date == prevDate && barTime.Hour >= asianStartHour && barTime.Hour < asianEndHour)
                        {
                            if (bar.High > maxHigh) maxHigh = bar.High;
                            if (bar.Low < minLow) minLow = bar.Low;
                            foundAny = true;
                            targetDate = prevDate;
                        }
                    }
                }

                if (foundAny && maxHigh > double.MinValue && minLow < double.MaxValue)
                {
                    _asianSessionDate = targetDate;
                    _asianHigh = maxHigh;
                    _asianLow = minLow;
                    _asianRangePips = Symbol.PipSize > 0 ? (_asianHigh - _asianLow) / Symbol.PipSize : 0;
                    ResetSessionSweepFlags();
                    Print($"[Asian Range Initialized] Date={targetDate:yyyy-MM-dd} High={_asianHigh:F5} Low={_asianLow:F5} Range={_asianRangePips:F1} pips");
                }
            }
            catch (Exception ex)
            {
                Print($"[Asian Range Init Warning] {ex.Message}");
            }
        }

        // Anti-stop-hunt floor for AI-proposed stops. Shared so every order path applies the
        // same floor: ExecuteDecision clamps here, and the Anti-FOMO sniper path must too -
        // it recomputes slPips against the pulled-back price, which is exactly when the stop
        // ends up closest to market.
        private double GetEffectiveSlFloorPips()
        {
            double currentAtrPips = (atr != null && atr.Result.Count > 0 && Symbol.PipSize > 0)
                ? Math.Round(atr.Result.LastValue / Symbol.PipSize, 0)
                : 0;
            return GetEffectiveSlFloorPips(currentAtrPips);
        }

        private double GetEffectiveSlFloorPips(double currentAtrPips)
        {
            return Math.Max(AiSlMinFloorPips, currentAtrPips > 0 ? Math.Round(currentAtrPips * 0.8, 0) : 0);
        }

        /// <summary>Index of the bar that has just closed. Inside OnBarClosed that is normally the
        /// last bar, but on 2026-09-23 half the bots saw the bar that had just opened there instead
        /// (17:45 close: 17:30 on some, 17:45 on others). A bar whose full span has not yet elapsed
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
        /// holidays only ever widen a gap).</summary>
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

        private void TrackAsianSession(Bar closedBar)
        {
            DateTime date = closedBar.OpenTime.Date;
            int hour = closedBar.OpenTime.Hour;

            if (hour >= asianStartHour && hour < asianEndHour)
            {
                if (_asianSessionDate != date)
                {
                    _asianSessionDate = date;
                    _asianHigh = closedBar.High;
                    _asianLow = closedBar.Low;
                    _highSwept = false;
                    _lowSwept = false;
                    ResetSessionSweepFlags();
                    _asianRangePips = 0;
                }
                else
                {
                    if (closedBar.High > _asianHigh) _asianHigh = closedBar.High;
                    if (closedBar.Low < _asianLow) _asianLow = closedBar.Low;
                }
                _asianRangePips = Symbol.PipSize > 0 ? (_asianHigh - _asianLow) / Symbol.PipSize : 0;
            }

            if (drawAsianRangeVisuals && Chart != null && _asianHigh > 0 && _asianLow > 0)
            {
                Chart.DrawHorizontalLine("AsianHighLine", _asianHigh, Color.Red, 1, LineStyle.Lines);
                Chart.DrawHorizontalLine("AsianLowLine", _asianLow, Color.DodgerBlue, 1, LineStyle.Lines);
            }
        }

        private bool IsSessionSweepSideTaken(TradeType tradeType)
        {
            return tradeType == TradeType.Buy ? _sessionBuyTaken : _sessionSellTaken;
        }

        private void MarkSessionSweepSideTaken(TradeType tradeType)
        {
            if (tradeType == TradeType.Buy) _sessionBuyTaken = true;
            else _sessionSellTaken = true;
            Print($"[Judas Session Sweep] {tradeType} sweep trade recorded for Asian session {_asianSessionDate:yyyy-MM-dd}. Repeat {tradeType} blocked until next session.");
        }

        private void ResetSessionSweepFlags()
        {
            _sessionBuyTaken = false;
            _sessionSellTaken = false;
            _asianLowBroken = false;
            _asianHighBroken = false;
            _lastStructCheckBarTime = DateTime.MinValue;
        }

        private bool IsSweepSideLocked(TradeType tradeType)
        {
            return tradeType == TradeType.Buy ? _asianLowBroken : _asianHighBroken;
        }

        private bool IsEntryTooExtended(TradeType tradeType, out string detail)
        {
            detail = "";
            if (_asianLow <= 0 || _asianHigh <= 0 || _asianHigh <= _asianLow) return false;
            double range = _asianHigh - _asianLow;
            double maxDist = range * (maxEntryExtensionRangePct / 100.0);
            if (maxDist <= 0) return false;
            double dist = tradeType == TradeType.Buy ? (Symbol.Ask - _asianLow) : (_asianHigh - Symbol.Bid);
            if (dist > maxDist)
            {
                string level = tradeType == TradeType.Buy ? "Asian Low" : "Asian High";
                detail = $"{dist / Symbol.PipSize:F0} pips away from {level} > {maxDist / Symbol.PipSize:F0} pips allowed ({maxEntryExtensionRangePct:F0}% of {range / Symbol.PipSize:F0}p range)";
                return true;
            }
            return false;
        }

        private void CheckStructuralInvalidation()
        {
            if (_asianLow <= 0 || _asianHigh <= 0 || Bars.Count < 2) return;

            var closedBar = Bars[Bars.Count - 2];
            if (closedBar.OpenTime == _lastStructCheckBarTime) return;
            _lastStructCheckBarTime = closedBar.OpenTime;
            ApplyStructureBar(closedBar, replay: false);
        }

        /// <summary>One closed bar through the structural lock. `replay`: a bar that closed
        /// while the bot was down, rerun on start - same lock, same exits, no Telegram alert.</summary>
        private void ApplyStructureBar(Bar closedBar, bool replay)
        {
            double buffer = sweepBufferPips * Symbol.PipSize;
            var openPositions = Positions.FindAll(label, SymbolName);

            // Decisive close below Asian Low - buffer => bullish sweep thesis is dead (real breakdown, not a wick).
            if (!_asianLowBroken && closedBar.Close < (_asianLow - buffer))
            {
                _asianLowBroken = true;
                Print($"[Judas Structural Guard] Asian Low {_asianLow:F2} broken by decisive close {closedBar.Close:F2} (< {_asianLow - buffer:F2}). BUY sweep side locked for this session.");
                if (!replay) _ = SendTelegramAlertAsync($"🛑 <b>[Judas Structural Guard]</b>\n{SymbolName}: Asian Low {_asianLow:F2} broken by decisive M15 close ({closedBar.Close:F2}).\nBUY sweep entries locked for the session.");
                foreach (var pos in openPositions)
                {
                    if (pos.TradeType == TradeType.Buy)
                    {
                        Print($"[Judas Structural Guard] Closing BUY #{pos.Id} on Asian Low breakdown (broken sweep). PnL=${pos.NetProfit:F2}");
                        _lastAgentReason = "SweepBreakoutExit";
                        CloseWithReason(pos, "Sweep Invalidated (Asian range broken)");
                    }
                }
            }

            // Decisive close above Asian High + buffer => bearish sweep thesis is dead.
            if (!_asianHighBroken && closedBar.Close > (_asianHigh + buffer))
            {
                _asianHighBroken = true;
                Print($"[Judas Structural Guard] Asian High {_asianHigh:F2} broken by decisive close {closedBar.Close:F2} (> {_asianHigh + buffer:F2}). SELL sweep side locked for this session.");
                if (!replay) _ = SendTelegramAlertAsync($"🛑 <b>[Judas Structural Guard]</b>\n{SymbolName}: Asian High {_asianHigh:F2} broken by decisive M15 close ({closedBar.Close:F2}).\nSELL sweep entries locked for the session.");
                foreach (var pos in openPositions)
                {
                    if (pos.TradeType == TradeType.Sell)
                    {
                        Print($"[Judas Structural Guard] Closing SELL #{pos.Id} on Asian High breakout (broken sweep). PnL=${pos.NetProfit:F2}");
                        _lastAgentReason = "SweepBreakoutExit";
                        CloseWithReason(pos, "Sweep Invalidated (Asian range broken)");
                    }
                }
            }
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

        private bool IsEuropeDst(DateTime timeUtc)
        {
            int y = timeUtc.Year;
            // Europe: Last Sunday of March (1:00 UTC) to Last Sunday of October (1:00 UTC)
            DateTime start = GetLastSunday(y, 3).AddHours(1);
            DateTime end = GetLastSunday(y, 10).AddHours(1);
            return timeUtc >= start && timeUtc < end;
        }

        private bool IsUsDst(DateTime timeUtc)
        {
            int y = timeUtc.Year;
            // US: Second Sunday of March (7:00 UTC) to First Sunday of November (6:00 UTC)
            DateTime start = GetNthSunday(y, 3, 2).AddHours(7);
            DateTime end = GetNthSunday(y, 11, 1).AddHours(6);
            return timeUtc >= start && timeUtc < end;
        }

        private void GetAdjustedKillzoneHours(DateTime timeUtc, out int adjLondonStart, out int adjLondonEnd, out int adjNyStart, out int adjNyEnd)
        {
            adjLondonStart = londonStartHour;
            adjLondonEnd = londonEndHour;
            adjNyStart = nyStartHour;
            adjNyEnd = nyEndHour;

            if (dstRule == JudasDstRule.None) return;

            // Default input hours (london: 7-10 UTC, NY: 12:30-16:00 UTC) represent SUMMER schedule.
            // In Winter (Standard Time), London open moves to 8:00 UTC (+1h), NY open moves to 13:30 UTC (+1h).
            bool europeSummer = (dstRule == JudasDstRule.US) ? IsUsDst(timeUtc) : IsEuropeDst(timeUtc);
            bool usSummer = (dstRule == JudasDstRule.Europe) ? IsEuropeDst(timeUtc) : IsUsDst(timeUtc);

            if (!europeSummer)
            {
                adjLondonStart = (londonStartHour + 1) % 24;
                adjLondonEnd = (londonEndHour + 1) % 24;
            }

            if (!usSummer)
            {
                adjNyStart = (nyStartHour + 1) % 24;
                adjNyEnd = (nyEndHour + 1) % 24;
            }
        }

        private bool IsGoldenKillzone(DateTime timeUtc, out string killzoneName)
        {
            int hour = timeUtc.Hour;
            int min = timeUtc.Minute;

            GetAdjustedKillzoneHours(timeUtc, out int adjLondonStart, out int adjLondonEnd, out int adjNyStart, out int adjNyEnd);

            if (hour >= adjLondonStart && hour < adjLondonEnd)
            {
                killzoneName = "London Open Killzone";
                return true;
            }
            if ((hour == adjNyStart && min >= 30) || (hour > adjNyStart && hour < adjNyEnd))
            {
                killzoneName = "New York Overlap Killzone";
                return true;
            }
            killzoneName = "Outside Killzones";
            return false;
        }

        /// <summary>Judas sweep on bar `barIndex`: the closed bar from OnBarClosed, the forming
        /// bar in tick mode.</summary>
        private void CheckJudasSweep(int barIndex, out bool buySignal, out bool sellSignal, out string signalName)
        {
            buySignal = false;
            sellSignal = false;
            signalName = "NONE";

            if (IsNewsPauseActive(out string activeNews))
            {
                return;
            }
            if (!IsGoldenKillzone(Server.Time, out _)) return;
            if (_asianHigh <= 0 || _asianLow <= 0) return;
            if (_asianRangePips < minAsianRangePips || _asianRangePips > maxAsianRangePips) return;

            var lastBar = Bars[barIndex];
            double sweepBuffer = sweepBufferPips * Symbol.PipSize;

            double totalBarRange = lastBar.High - lastBar.Low;
            double lowerWick = Math.Min(lastBar.Open, lastBar.Close) - lastBar.Low;
            double upperWick = lastBar.High - Math.Max(lastBar.Open, lastBar.Close);

            // SELL Judas Sweep: Bar High spiked above Asian High + buffer, but closed back below Asian High
            if (lastBar.High >= (_asianHigh + sweepBuffer) && lastBar.Close <= _asianHigh)
            {
                bool wickValid = !requireRejectionWick || (totalBarRange > 0 && (upperWick / totalBarRange) >= minRejectionWickRatio);
                if (wickValid && (!enableRsiFilter || rsi == null || rsi.Result[barIndex] > rsiOversold))
                {
                    sellSignal = true;
                    _highSwept = true;
                    signalName = "JUDAS_SWEEP_SELL";
                }
                else if (!wickValid)
                {
                    Print($"[Judas Sweep Filter] BEARISH sweep above Asian High rejected: Upper wick ratio {(totalBarRange > 0 ? upperWick / totalBarRange : 0):P1} < {minRejectionWickRatio:P1}. Potential breakout, not rejection.");
                }
            }
            // BUY Judas Sweep: Bar Low spiked below Asian Low - buffer, but closed back above Asian Low
            else if (lastBar.Low <= (_asianLow - sweepBuffer) && lastBar.Close >= _asianLow)
            {
                bool wickValid = !requireRejectionWick || (totalBarRange > 0 && (lowerWick / totalBarRange) >= minRejectionWickRatio);
                if (wickValid && (!enableRsiFilter || rsi == null || rsi.Result[barIndex] < rsiOverbought))
                {
                    buySignal = true;
                    _lowSwept = true;
                    signalName = "JUDAS_SWEEP_BUY";
                }
                else if (!wickValid)
                {
                    Print($"[Judas Sweep Filter] BULLISH sweep below Asian Low rejected: Lower wick ratio {(totalBarRange > 0 ? lowerWick / totalBarRange : 0):P1} < {minRejectionWickRatio:P1}. Potential breakout, not rejection.");
                }
            }
        }

        private bool buyCondition()
        {
            CheckJudasSweep(Bars.Count - 1, out bool buySignal, out _, out _);
            return buySignal;
        }

        private bool sellCondition()
        {
            CheckJudasSweep(Bars.Count - 1, out _, out bool sellSignal, out _);
            return sellSignal;
        }

        private bool closeBuyCondition()
        {
            try
            {
                if (fastEma == null || slowEma == null || fastEma.Result.Count < 2 || slowEma.Result.Count < 2) return false;
                return Functions.HasCrossedBelow(fastEma.Result, slowEma.Result, 0);
            }
            catch
            {
                return false;
            }
        }

        private bool closeSellCondition()
        {
            try
            {
                if (fastEma == null || slowEma == null || fastEma.Result.Count < 2 || slowEma.Result.Count < 2) return false;
                return Functions.HasCrossedAbove(fastEma.Result, slowEma.Result, 0);
            }
            catch
            {
                return false;
            }
        }
        #endregion

        #region State across restarts
        // A restart used to forget the session: the one-sweep-per-boundary guard and the
        // structural lock started over (a second sweep trade on the same side, or a counter-trend
        // entry after a decisive break, became possible), and the equity high-watermark of the
        // circuit breaker restarted at the current equity. The session comes back from the
        // account (positions, history, closed bars); the high-watermark from a small state file.
        // Live only: a backtest never reads or writes it.

        private class BotStateDoc
        {
            public double PeakEquity { get; set; }
            public bool CircuitBreakerActive { get; set; }
        }

        private BotStateDoc CurrentBotState() => new BotStateDoc
        {
            PeakEquity = _peakEquity,
            CircuitBreakerActive = _isCircuitBreakerActive,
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
            if (!enableEquityProtection) return;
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

        /// <summary>Runs once on start, after InitializeAsianSession.</summary>
        private void RestoreAfterRestart()
        {
            if (RunningMode != RunningMode.RealTime) return;

            var saved = LoadBotState();
            if (enableEquityProtection && saved != null && saved.PeakEquity > 0)
            {
                _peakEquity = Math.Max(_peakEquity, saved.PeakEquity);
                _isCircuitBreakerActive = saved.CircuitBreakerActive;
                Print($"[State] Equity high-watermark restored: {_peakEquity:F2} (circuit breaker {(_isCircuitBreakerActive ? "active" : "off")})");
            }

            if (_asianSessionDate == DateTime.MinValue || _asianLow <= 0 || _asianHigh <= 0) return;

            // One sweep per boundary per session: this session's own entries, open or closed.
            DateTime sessionStart = _asianSessionDate.AddHours(asianStartHour);
            foreach (var pos in Positions.FindAll(label, SymbolName))
            {
                if (pos.EntryTime < sessionStart) continue;
                if (pos.TradeType == TradeType.Buy) _sessionBuyTaken = true; else _sessionSellTaken = true;
            }
            foreach (var deal in History)
            {
                if (deal.Label != label || deal.SymbolName != SymbolName || deal.EntryTime < sessionStart) continue;
                if (deal.TradeType == TradeType.Buy) _sessionBuyTaken = true; else _sessionSellTaken = true;
            }

            // Structural lock: the bars closed since the Asian window ended, through the same rule
            // the live check applies to each closed bar (inside the window the range holds them).
            DateTime asianEnd = _asianSessionDate.AddHours(asianEndHour);
            int first = Bars.Count - 1;
            while (first > 0 && Bars.OpenTimes[first - 1] >= asianEnd) first--;
            for (int i = first; i <= Bars.Count - 2; i++)
                ApplyStructureBar(Bars[i], replay: true);
            if (Bars.Count >= 2) _lastStructCheckBarTime = Bars.OpenTimes[Bars.Count - 2];

            Print($"[State] Session {_asianSessionDate:yyyy-MM-dd} restored: BUY sweep taken {_sessionBuyTaken}, " +
                  $"SELL sweep taken {_sessionSellTaken}, Asian Low broken {_asianLowBroken}, Asian High broken {_asianHighBroken}");
        }

        #endregion

        #region Risk & Money Management
        private void InitializeRiskManagement()
        {
            _peakEquity = Account.Equity;
            _isCircuitBreakerActive = false;
        }

        private void UpdateEquityProtection()
        {
            if (Account.Equity > _peakEquity)
            {
                _peakEquity = Account.Equity;
                SaveBotState(now: false);
            }

            if (_peakEquity > 0)
            {
                _currentDrawdownPercent = ((_peakEquity - Account.Equity) / _peakEquity) * 100.0;
            }
            else
            {
                _currentDrawdownPercent = 0.0;
            }

            if (enableEquityProtection)
            {
                if (!_isCircuitBreakerActive && _currentDrawdownPercent >= maxEquityDDPercent)
                {
                    _isCircuitBreakerActive = true;
                    SaveBotState(now: true);
                    Print($"[Circuit Breaker Triggered] Drawdown reached {_currentDrawdownPercent:F2}% >= {maxEquityDDPercent}%. Reducing Risk Factor by {ddRiskReductionRatio:P0}!");
                    _ = SendTelegramAlertAsync($"âš ï¸ <b>[Circuit Breaker Triggered]</b>\nBot: {label}\nCurrent DD: {_currentDrawdownPercent:F2}%\nThreshold: {maxEquityDDPercent}%\nRisk factor reduced by {ddRiskReductionRatio:P0}.");
                }
                else if (_isCircuitBreakerActive && _currentDrawdownPercent < (maxEquityDDPercent * 0.5))
                {
                    _isCircuitBreakerActive = false;
                    SaveBotState(now: true);
                    Print($"[Circuit Breaker Reset] Drawdown recovered to {_currentDrawdownPercent:F2}%. Restoring normal risk factor.");
                    _ = SendTelegramAlertAsync($"âœ… <b>[Circuit Breaker Reset]</b>\nBot: {label}\nCurrent DD: {_currentDrawdownPercent:F2}%. Normal risk restored.");
                }
            }
        }

        private double GetEffectiveRiskFactor()
        {
            UpdateEquityProtection();
            if (enableEquityProtection && _isCircuitBreakerActive)
            {
                return riskFactor * ddRiskReductionRatio;
            }
            return riskFactor;
        }

        private void CalculateSLTP(TradeType tradeType, double currentPrice)
        {
            if (!SLTPpercentage)
            {
                takeprofit = takeprofitPip;
                stoploss = stoplossPip;
                _calculatedVol = CalculateVolume(stoploss);
            }
            else
            {
                double effectiveRisk = GetEffectiveRiskFactor();
                _calculatedVol = CalculateVolumeFromPercentage(stoplossPercentage, effectiveRisk);

                double slMoney = Account.Equity * (stoplossPercentage / 100.0);
                double tpMoney = Account.Equity * (takeprofitPercentage / 100.0);

                stoploss = (slMoney / _calculatedVol) / Symbol.PipValue;
                takeprofit = (tpMoney / _calculatedVol) / Symbol.PipValue;
            }
        }

        private double CalculateVolume(double slPips)
        {
            if (enableFixedVol)
            {
                return Symbol.NormalizeVolumeInUnits(_fixedVolLots * Symbol.LotSize);
            }

            if (_voltoAccount)
            {
                double effectiveRisk = GetEffectiveRiskFactor();
                double riskAmount = Account.Equity * (effectiveRisk / 100.0);
                double lossPerUnit = slPips * Symbol.PipValue;
                if (lossPerUnit <= 0) lossPerUnit = Symbol.PipValue * 100.0;
                double volUnits = riskAmount / lossPerUnit;
                double normalized = Symbol.NormalizeVolumeInUnits(volUnits);

                double maxUnits = maxVol * Symbol.LotSize;
                if (normalized > maxUnits) normalized = maxUnits;
                if (normalized < Symbol.VolumeInUnitsMin) normalized = Symbol.VolumeInUnitsMin;
                if (normalized > Symbol.VolumeInUnitsMax) normalized = Symbol.VolumeInUnitsMax;

                return normalized;
            }

            return Symbol.NormalizeVolumeInUnits(_fixedVolLots * Symbol.LotSize);
        }

        private double CalculateVolumeFromPercentage(double slPercentage, double riskPercentage)
        {
            if (enableFixedVol)
            {
                return Symbol.NormalizeVolumeInUnits(_fixedVolLots * Symbol.LotSize);
            }

            double riskAmount = Account.Equity * (riskPercentage / 100.0);
            double slPriceDistance = Symbol.Ask * (slPercentage / 100.0);
            double lossPerUnit = (slPriceDistance / Symbol.PipSize) * Symbol.PipValue;
            if (lossPerUnit <= 0) lossPerUnit = Symbol.PipValue * 100.0;

            double targetUnits = riskAmount / lossPerUnit;
            double normalized = Symbol.NormalizeVolumeInUnits(targetUnits);

            double maxUnits = maxVol * Symbol.LotSize;
            if (normalized > maxUnits) normalized = maxUnits;
            if (normalized < Symbol.VolumeInUnitsMin) normalized = Symbol.VolumeInUnitsMin;
            if (normalized > Symbol.VolumeInUnitsMax) normalized = Symbol.VolumeInUnitsMax;

            return normalized;
        }
        #endregion

        #region Trailing Stop & Break Even
        private void TrailingStop()
        {
            var positions = Positions.FindAll(label, SymbolName);
            foreach (var pos in positions)
            {
                double initialSlDistancePips = pos.StopLoss.HasValue 
                    ? Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize 
                    : stoplossPip;
                if (initialSlDistancePips <= 0) initialSlDistancePips = stoplossPip > 0 ? stoplossPip : 100;
                // Trailing stop requires at least 1:1 R:R (1.2R buffer) before activation
                double effectiveTrigger = Math.Max(TrailingStopTrigger, initialSlDistancePips * 1.2);
                double effectiveStep = Math.Max(TrailingStopStep, initialSlDistancePips * 1.0);

                if (pos.TradeType == TradeType.Buy)
                {
                    double distance = (Symbol.Bid - pos.EntryPrice) / Symbol.PipSize;
                    if (distance >= effectiveTrigger)
                    {
                        double newSL = Symbol.Bid - effectiveStep * Symbol.PipSize;
                        if (pos.StopLoss == null || newSL > pos.StopLoss)
                        {
                            SafeModifyPosition(pos, newSL, pos.TakeProfit, source: "TrailingStop");
                        }
                    }
                }
                else if (pos.TradeType == TradeType.Sell)
                {
                    double distance = (pos.EntryPrice - Symbol.Ask) / Symbol.PipSize;
                    if (distance >= effectiveTrigger)
                    {
                        double newSL = Symbol.Ask + effectiveStep * Symbol.PipSize;
                        if (pos.StopLoss == null || newSL < pos.StopLoss)
                        {
                            SafeModifyPosition(pos, newSL, pos.TakeProfit, source: "TrailingStop");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Dynamically calculates the required break-even buffer pips to fully offset broker round-trip commission and swap fees.
        /// Prevents negative net profit when price returns to hit break-even Stop Loss.
        /// </summary>
        private double CalculateTrueBreakEvenBufferPips(Position pos)
        {
            if (pos == null) return breakEvenExtraPips;

            // 1. Estimate total round-trip commission (cTrader ECN/Raw brokers charge half-turn at open and half-turn at close)
            double estimatedCommission = Math.Abs(pos.Commissions) * 2.0;

            // 2. Add accumulated negative swap (overnight financing cost) if any
            double negativeSwap = pos.Swap < 0 ? Math.Abs(pos.Swap) : 0.0;
            double totalFees = estimatedCommission + negativeSwap;

            // 3. Convert fee monetary costs into pips based on position volume in units and pip value
            double pipMoney = pos.VolumeInUnits * Symbol.PipValue;
            double feePips = pipMoney > 0 ? (totalFees / pipMoney) : 0.0;

            // 4. Add safety margin (+0.5 pip) to cover slippage and spread widening during closing execution
            double minSafeBufferPips = feePips + 0.5;

            // 5. Final buffer is the maximum of user's configured buffer and min fee-compensating buffer
            return Math.Max(breakEvenExtraPips, minSafeBufferPips);
        }

        private void ProcessBreakEvenLogic()
        {
            if (!enableBreakEvenPrice) return;

            var positions = Positions.FindAll(label, SymbolName);
            foreach (var pos in positions)
            {
                if (_movedToBreakEven.ContainsKey(pos.Id) && _movedToBreakEven[pos.Id]) continue;

                double pipsGain = 0;
                if (pos.TradeType == TradeType.Buy)
                {
                    pipsGain = (Symbol.Bid - pos.EntryPrice) / Symbol.PipSize;
                }
                else if (pos.TradeType == TradeType.Sell)
                {
                    pipsGain = (pos.EntryPrice - Symbol.Ask) / Symbol.PipSize;
                }

                bool isTriggered = false;
                double initialSlDistancePips = pos.StopLoss.HasValue 
                    ? Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize 
                    : stoplossPip;
                if (initialSlDistancePips <= 0) initialSlDistancePips = stoplossPip > 0 ? stoplossPip : 100;

                if (breakEvenMode == BreakEvenTriggerMode.Risk_Reward_Ratio)
                {
                    double currentRr = pipsGain / initialSlDistancePips;
                    // Enforce minimum 1:1 R:R floor for BE move
                    double effectiveBeRrTrigger = Math.Max(1.0, breakEvenRrTrigger);
                    if (currentRr >= effectiveBeRrTrigger)
                    {
                        isTriggered = true;
                    }
                }
                else // Fixed_Pips
                {
                    // Enforce minimum 1:1 R:R floor even in Fixed_Pips mode
                    double minTriggerPips = Math.Max(breakEvenTrigger, initialSlDistancePips);
                    if (pipsGain >= minTriggerPips)
                    {
                        isTriggered = true;
                    }
                }

                if (isTriggered)
                {
                    double effectiveBufferPips = CalculateTrueBreakEvenBufferPips(pos);
                    double extraBuffer = effectiveBufferPips * Symbol.PipSize;
                    bool enableNativeTs = enableTrailingStopFromBreakEven;

                    if (pos.TradeType == TradeType.Buy)
                    {
                        double newSL = pos.EntryPrice + extraBuffer;
                        if (pos.StopLoss == null || newSL > pos.StopLoss)
                        {
                            var res = SafeModifyPosition(pos, newSL, pos.TakeProfit, hasTrailingStop: enableNativeTs, source: "BreakEven");
                            if (res != null && res.IsSuccessful)
                            {
                                _movedToBreakEven[pos.Id] = true;
                                Print($"[BreakEven] Buy position #{pos.Id} moved SL to break-even ({newSL:F5}, Buffer: +{effectiveBufferPips:F1} pips, NativeTS: {enableNativeTs}). Gain: {pipsGain:F1} pips.");
                            }
                        }
                    }
                    else if (pos.TradeType == TradeType.Sell)
                    {
                        double newSL = pos.EntryPrice - extraBuffer;
                        if (pos.StopLoss == null || newSL < pos.StopLoss)
                        {
                            var res = SafeModifyPosition(pos, newSL, pos.TakeProfit, hasTrailingStop: enableNativeTs, source: "BreakEven");
                            if (res != null && res.IsSuccessful)
                            {
                                _movedToBreakEven[pos.Id] = true;
                                Print($"[BreakEven] Sell position #{pos.Id} moved SL to break-even ({newSL:F5}, Buffer: -{effectiveBufferPips:F1} pips, NativeTS: {enableNativeTs}). Gain: {pipsGain:F1} pips.");
                            }
                        }
                    }
                }
            }
        }
        #endregion

        #region Safe Position Modification & Pre-Flight Validation Engine
        private TradeResult SafeModifyPosition(Position pos, double? targetSL, double? targetTP, bool? hasTrailingStop = null, string source = "")
        {
            if (pos == null) return null;

            double currentBid = Symbol.Bid;
            double currentAsk = Symbol.Ask;
            double minStopBuffer = Math.Max(Symbol.Spread * 3, Symbol.TickSize * 10);

            // Strict One-Way Profit Ratchet: Never loosen Stop Loss
            double? finalSL = targetSL ?? pos.StopLoss;
            if (targetSL.HasValue && pos.StopLoss.HasValue)
            {
                if (pos.TradeType == TradeType.Buy && targetSL.Value < pos.StopLoss.Value)
                {
                    finalSL = pos.StopLoss.Value;
                }
                else if (pos.TradeType == TradeType.Sell && targetSL.Value > pos.StopLoss.Value)
                {
                    finalSL = pos.StopLoss.Value;
                }
            }

            double? finalTP = targetTP ?? pos.TakeProfit;
            bool finalHasTrailingStop = hasTrailingStop ?? pos.HasTrailingStop;

            // ── 1. SELL Position Intelligent Pre-Flight Validation & Auto-Mapping ──
            if (pos.TradeType == TradeType.Sell)
            {
                // A. Smart Auto-Mapping: If proposed TP is at or ABOVE current market (targetTP >= currentBid - minStopBuffer)
                // For a SELL order, TP cannot be placed above market. Geometrically, this is a Positive Trailing Stop Loss!
                if (targetTP.HasValue && targetTP.Value >= (currentBid - minStopBuffer))
                {
                    double proposedTrailingSL = targetTP.Value;
                    Print($"[SafeModify Auto-Mapping] Detected targetTP {targetTP.Value:F2} is >= Market (Bid: {currentBid:F2}) on SELL #{pos.Id}. Re-mapping to Trailing SL to lock profit!");
                    
                    // Preserve original structural TP
                    finalTP = pos.TakeProfit;

                    // If proposed trailing SL is valid above current market (proposedTrailingSL > currentAsk + minStopBuffer)
                    if (proposedTrailingSL > (currentAsk + minStopBuffer))
                    {
                        if (!pos.StopLoss.HasValue || proposedTrailingSL < pos.StopLoss.Value)
                        {
                            finalSL = proposedTrailingSL;
                        }
                    }
                    else
                    {
                        finalSL = pos.StopLoss;
                    }
                }

                // B. Validate Stop Loss Boundary for SELL: SL must be strictly > (currentAsk + minStopBuffer)
                if (finalSL.HasValue && finalSL.Value <= (currentAsk + minStopBuffer))
                {
                    finalSL = pos.StopLoss;
                }

                // C. Validate Take Profit Boundary for SELL: TP must be strictly < (currentBid - minStopBuffer)
                if (finalTP.HasValue && finalTP.Value >= (currentBid - minStopBuffer))
                {
                    finalTP = pos.TakeProfit;
                }

                // D. Ensure SL > TP for SELL
                if (finalSL.HasValue && finalTP.HasValue && finalSL.Value <= finalTP.Value)
                {
                    finalTP = pos.TakeProfit;
                }
            }
            // ── 2. BUY Position Intelligent Pre-Flight Validation & Auto-Mapping ──
            else if (pos.TradeType == TradeType.Buy)
            {
                // A. Smart Auto-Mapping: If proposed TP is at or BELOW current market (targetTP <= currentAsk + minStopBuffer)
                // For a BUY order, TP cannot be placed below market. Geometrically, this is a Positive Trailing Stop Loss!
                if (targetTP.HasValue && targetTP.Value <= (currentAsk + minStopBuffer))
                {
                    double proposedTrailingSL = targetTP.Value;
                    Print($"[SafeModify Auto-Mapping] Detected targetTP {targetTP.Value:F2} is <= Market (Ask: {currentAsk:F2}) on BUY #{pos.Id}. Re-mapping to Trailing SL to lock profit!");
                    
                    // Preserve original structural TP
                    finalTP = pos.TakeProfit;

                    // If proposed trailing SL is valid below current market (proposedTrailingSL < currentBid - minStopBuffer)
                    if (proposedTrailingSL < (currentBid - minStopBuffer))
                    {
                        if (!pos.StopLoss.HasValue || proposedTrailingSL > pos.StopLoss.Value)
                        {
                            finalSL = proposedTrailingSL;
                        }
                    }
                    else
                    {
                        finalSL = pos.StopLoss;
                    }
                }

                // B. Validate Stop Loss Boundary for BUY: SL must be strictly < (currentBid - minStopBuffer)
                if (finalSL.HasValue && finalSL.Value >= (currentBid - minStopBuffer))
                {
                    finalSL = pos.StopLoss;
                }

                // C. Validate Take Profit Boundary for BUY: TP must be strictly > (currentAsk + minStopBuffer)
                if (finalTP.HasValue && finalTP.Value <= (currentAsk + minStopBuffer))
                {
                    finalTP = pos.TakeProfit;
                }

                // D. Ensure SL < TP for BUY
                if (finalSL.HasValue && finalTP.HasValue && finalSL.Value >= finalTP.Value)
                {
                    finalTP = pos.TakeProfit;
                }
            }

            // ── 3. Final Boundary Verification & Submission to Broker ──
            bool slChanged = (finalSL.HasValue && (!pos.StopLoss.HasValue || Math.Abs(finalSL.Value - pos.StopLoss.Value) > (Symbol.PipSize * 0.5)));
            bool tpChanged = (finalTP.HasValue && (!pos.TakeProfit.HasValue || Math.Abs(finalTP.Value - pos.TakeProfit.Value) > (Symbol.PipSize * 0.5)));
            bool tsChanged = (finalHasTrailingStop != pos.HasTrailingStop);

            if (!slChanged && !tpChanged && !tsChanged)
            {
                return null;
            }

            // Pre-flight broker geometric compliance check
            bool isSlSafe = !finalSL.HasValue || (pos.TradeType == TradeType.Buy ? finalSL.Value < (currentBid - minStopBuffer) : finalSL.Value > (currentAsk + minStopBuffer));
            bool isTpSafe = !finalTP.HasValue || (pos.TradeType == TradeType.Buy ? finalTP.Value > (currentAsk + minStopBuffer) : finalTP.Value < (currentBid - minStopBuffer));

            if (!isSlSafe || !isTpSafe)
            {
                Print($"[SafeModify Notice] Position #{pos.Id} modification bypassed (SL: {finalSL}, TP: {finalTP} vs Bid: {currentBid:F2}, Ask: {currentAsk:F2}, Buffer: {minStopBuffer:F2}). Prevented InvalidStopLossTakeProfit broker rejection.");
                return null;
            }

#pragma warning disable CS0618
            var result = ModifyPosition(pos, finalSL, finalTP, finalHasTrailingStop);
#pragma warning restore CS0618
            if (result.IsSuccessful)
            {
                Print($"[{source}] Position #{pos.Id} successfully modified -> SL: {finalSL:F2}, TP: {finalTP:F2}, HasTS: {finalHasTrailingStop}");
            }
            else
            {
                Print($"[{source} Warning] ModifyPosition for #{pos.Id} returned: {result.Error}");
            }
            return result;
        }
        #endregion


        #region DCA Logic
        private void ProcessDCALogic()
        {
            if (!dcaEnable) return;
            findEndDeal();
            checkToCloseDeal();

            var openPos = Positions.FindAll(label, SymbolName);
            if (openPos.Length == 0 || openPos.Length >= maxPermittedOrder) return;

            if (dcaStartPosition == null || dcaEndPosition_down == null || dcaEndPosition_up == null) return;

            if (dcaStartPosition.TradeType == TradeType.Buy)
            {
                if (dcaDown)
                {
                    double newEntryPrice = dcaEndPosition_down.EntryPrice - dca_Distance * Symbol.PipSize;
                    if (Math.Max(Symbol.Ask, Symbol.Bid) <= newEntryPrice)
                    {
                        if (DashboardPauseBlocks("DCA BUY add")) return;
                        double vol = dcaVolumeUnit();
                        var res = ExecuteMarketOrder(TradeType.Buy, SymbolName, vol, label, stoploss, takeprofit);
                        if (res.IsSuccessful) { findEndDeal(); }
                    }
                }
            }
            else if (dcaStartPosition.TradeType == TradeType.Sell)
            {
                if (dcaDown)
                {
                    double newEntryPrice = dcaEndPosition_down.EntryPrice + dca_Distance * Symbol.PipSize;
                    if (Math.Min(Symbol.Ask, Symbol.Bid) >= newEntryPrice)
                    {
                        if (DashboardPauseBlocks("DCA SELL add")) return;
                        double vol = dcaVolumeUnit();
                        var res = ExecuteMarketOrder(TradeType.Sell, SymbolName, vol, label, stoploss, takeprofit);
                        if (res.IsSuccessful) { findEndDeal(); }
                    }
                }
            }
        }

        private void findEndDeal()
        {
            var openPositions = Positions.FindAll(label, SymbolName);
            if (openPositions.Length == 0)
            {
                dcaStartPosition = null;
                dcaEndPosition_down = null;
                dcaEndPosition_up = null;
                return;
            }

            dcaStartPosition = openPositions[0];
            dcaEndPosition_down = openPositions[0];
            dcaEndPosition_up = openPositions[0];

            for (int i = 1; i < openPositions.Length; i++)
            {
                if (openPositions[i].EntryPrice < dcaEndPosition_down.EntryPrice)
                    dcaEndPosition_down = openPositions[i];

                if (openPositions[i].EntryPrice > dcaEndPosition_up.EntryPrice)
                    dcaEndPosition_up = openPositions[i];
            }
        }

        private double dcaVolumeUnit()
        {
            var openPositions = Positions.FindAll(label, SymbolName);
            if (openPositions.Length == 0) return _calculatedVol;

            double lastVol = openPositions[openPositions.Length - 1].VolumeInUnits;
            if (dcaEnableDoubleVol)
            {
                double dVol = lastVol * 2;
                return Symbol.NormalizeVolumeInUnits(dVol > maxVol * Symbol.LotSize ? maxVol * Symbol.LotSize : dVol);
            }
            if (dcaEnableIncreaseVol)
            {
                double incVol = lastVol + (_fixedVolLots * Symbol.LotSize);
                return Symbol.NormalizeVolumeInUnits(incVol > maxVol * Symbol.LotSize ? maxVol * Symbol.LotSize : incVol);
            }
            return lastVol;
        }

        private void checkToCloseDeal()
        {
            var openPositions = Positions.FindAll(label, SymbolName);
            if (openPositions.Length == 0) return;

            double totalNetProfit = openPositions.Sum(p => p.NetProfit);

            if (dca_enableProfittoClose && totalNetProfit >= profittoClose)
            {
                CloseAllPositions("Profit Target ($)");
                return;
            }

            if (dcaProfitPercentageToCloseAll)
            {
                double targetProfit = Account.Equity * (dcaProfitPercent / 100.0);
                if (totalNetProfit >= targetProfit)
                {
                    CloseAllPositions("Profit Target (% equity)");
                    return;
                }
            }
        }

        private void CloseAllPositions(string reason)
        {
            foreach (var pos in Positions.FindAll(label, SymbolName))
            {
                CloseWithReason(pos, reason);
            }
            resetFlagsforManualClosed();
        }
        #endregion

        #region News Filter Logic
        private int _newsFetchInFlight = 0;

        // FetchForexFactoryNews issues synchronous HttpWebRequests (5s dashboard + 10s JSON +
        // 10s XML). Called from OnBarClosed that froze the cBot thread for up to ~25 seconds,
        // stalling break-even, trailing stops, CheckStructuralInvalidation and staged-order
        // execution during the most volatile seconds of the bar. Run it off-thread instead,
        // mirroring FlowRsiBot. _newsEvents is locked because it is now cross-thread.
        private void StartNewsFetch()
        {
            if (Interlocked.CompareExchange(ref _newsFetchInFlight, 1, 0) != 0) return;
            Task.Run(() =>
            {
                try { FetchForexFactoryNews(); }
                catch (Exception ex) { Print($"[News Filter Error] Background fetch failed: {ex.Message}"); }
                finally { Interlocked.Exchange(ref _newsFetchInFlight, 0); }
            });
        }

        private void InitializeNewsFilter()
        {
            if (!enableNewsFilter) return;
            if (RunningMode != RunningMode.RealTime) return;

            StartNewsFetch();
        }

        private void CheckNewsEvents()
        {
            if (!enableNewsFilter || RunningMode != RunningMode.RealTime) return;

            if (DateTime.UtcNow - _lastNewsFetchTime > TimeSpan.FromHours(6) && DateTime.UtcNow - _lastNewsFetchAttempt > TimeSpan.FromMinutes(5))
            {
                StartNewsFetch();
            }

            DateTime now = DateTime.UtcNow;
            // Snapshot under the lock: the background fetch can be rewriting the list.
            List<NewsEvent> newsSnapshot;
            lock (_newsEvents) { newsSnapshot = new List<NewsEvent>(_newsEvents); }
            foreach (var item in newsSnapshot)
            {
                if (highImpactOnly && item.Impact != "High") continue;
                if (!IsCurrencyAffected(item.Country)) continue;

                if (now >= item.Date.AddMinutes(-pauseBeforeNewsMins) && now <= item.Date.AddMinutes(pauseAfterNewsMins))
                {
                    if (closePositionsBeforeNews)
                    {
                        CloseAllPositions($"News Shield ({item.Title})");
                    }
                }
            }
        }
        private bool IsCurrencyAffected(string newsCountry)
        {
            if (string.IsNullOrWhiteSpace(newsCountry)) return false;
            string country = newsCountry.Trim().ToUpperInvariant();
            string sym = SymbolName.Trim().ToUpperInvariant();

            // 1. Direct Forex & Cross match (e.g. EUR, USD, GBP, JPY in EURUSD, GBPJPY)
            if (sym.Contains(country)) return true;

            // 2. Metals (Gold / Silver)
            if ((sym.Contains("XAU") || sym.Contains("GOLD") || sym.Contains("XAG") || sym.Contains("SILVER")) && country == "USD")
                return true;

            // 3. US Indices
            if ((sym.Contains("US30") || sym.Contains("DJ30") || sym.Contains("DOW") ||
                 sym.Contains("USTEC") || sym.Contains("NAS100") || sym.Contains("US100") || sym.Contains("NDX") || sym.Contains("NASDAQ") ||
                 sym.Contains("US500") || sym.Contains("SPX500") || sym.Contains("SP500")) && country == "USD")
                return true;

            // 4. European Indices
            if ((sym.Contains("DE40") || sym.Contains("GER40") || sym.Contains("GER30") || sym.Contains("DAX") ||
                 sym.Contains("F40") || sym.Contains("FRA40") || sym.Contains("CAC40") || sym.Contains("STOXX")) && country == "EUR")
                return true;

            // 5. UK Indices
            if ((sym.Contains("UK100") || sym.Contains("FTSE")) && country == "GBP")
                return true;

            // 6. Japan Indices
            if ((sym.Contains("JP225") || sym.Contains("JPN225") || sym.Contains("NIKKEI")) && country == "JPY")
                return true;

            // 7. Australia Indices
            if ((sym.Contains("AUS200") || sym.Contains("ASX200")) && country == "AUD")
                return true;

            // 8. Hong Kong / China
            if ((sym.Contains("HK50") || sym.Contains("HSI")) && (country == "HKD" || country == "CNY" || country == "USD"))
                return true;

            // 9. Commodities (Crude Oil)
            if ((sym.Contains("OIL") || sym.Contains("WTI") || sym.Contains("BRENT") || sym.Contains("XTI") || sym.Contains("XBR")) && (country == "USD" || country == "CAD"))
                return true;

            // 10. Crypto
            if ((sym.Contains("BTC") || sym.Contains("ETH") || sym.Contains("SOL")) && country == "USD")
                return true;

            return false;
        }

        private bool IsNewsPauseActive(out string activeNewsTitle)
        {
            activeNewsTitle = string.Empty;
            if (!enableNewsFilter || RunningMode != RunningMode.RealTime || _newsEvents == null || _newsEvents.Count == 0)
                return false;

            DateTime now = DateTime.UtcNow;
            foreach (var item in _newsEvents)
            {
                if (highImpactOnly && item.Impact != "High") continue;
                if (!IsCurrencyAffected(item.Country)) continue;

                if (now >= item.Date.AddMinutes(-pauseBeforeNewsMins) && now <= item.Date.AddMinutes(pauseAfterNewsMins))
                {
                    activeNewsTitle = $"[{item.Country}] {item.Title} ({item.Date:HH:mm} UTC)";
                    return true;
                }
            }
            return false;
        }


        private void FetchForexFactoryNews()
        {
            try
            {
                _lastNewsFetchAttempt = DateTime.UtcNow;

                // 1. Prioritize centralized dashboard news service to avoid ForexFactory IP rate-limiting
                if (!string.IsNullOrWhiteSpace(DashboardServerUrl))
                {
                    try
                    {
                        string srvUrl = DashboardServerUrl.TrimEnd('/') + "/api/news/calendar?range=thisweek";
#pragma warning disable SYSLIB0014
                        var srvReq = (HttpWebRequest)WebRequest.Create(srvUrl);
                        srvReq.UserAgent = "cBot-NewsClient/1.0";
                        srvReq.Timeout = 5000;
                        using (var srvRes = (HttpWebResponse)srvReq.GetResponse())
                        using (var srvStream = srvRes.GetResponseStream())
                        using (var srvReader = new StreamReader(srvStream))
                        {
                            string srvJson = srvReader.ReadToEnd();
                            if (ParseServerNewsCalendarJson(srvJson))
                            {
                                _lastNewsFetchTime = DateTime.UtcNow;
                                Print($"[News Filter] Synced {_newsEvents.Count} news events via Central Dashboard Server.");
                                return;
                            }
                        }
#pragma warning restore SYSLIB0014
                    }
                    catch (Exception srvEx)
                    {
                        Print($"[News Filter Notice] Central Dashboard Server sync bypassed ({srvEx.Message}). Trying direct ForexFactory...");
                    }
                }

                // 2. Direct ForexFactory fetch fallback
                string url = "https://nfs.faireconomy.media/ff_calendar_thisweek.json";
#pragma warning disable SYSLIB0014
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                req.Accept = "application/json";
                req.Timeout = 10000;

                using (var res = (HttpWebResponse)req.GetResponse())
                using (var stream = res.GetResponseStream())
                using (var reader = new StreamReader(stream))
                {
                    string json = reader.ReadToEnd();
                    ParseNewsJson(json);
                    _lastNewsFetchTime = DateTime.UtcNow;
                }
#pragma warning restore SYSLIB0014
            }
            catch (Exception ex)
            {
                Print($"[News Filter Error] JSON fetch failed: {ex.Message}. Attempting XML fallback.");
                TryFetchXmlFallback();
            }
        }

        private bool ParseServerNewsCalendarJson(string json)
        {
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    if (!doc.RootElement.TryGetProperty("clusters", out var clustersElem)) return false;
                    var parsedServerEvents = new List<NewsEvent>();
                    foreach (var cluster in clustersElem.EnumerateArray())
                    {
                        if (cluster.TryGetProperty("events", out var eventsElem))
                        {
                            foreach (var element in eventsElem.EnumerateArray())
                            {
                                string title = element.GetProperty("title").GetString();
                                string country = element.GetProperty("country").GetString();
                                string impact = element.GetProperty("impact").GetString();
                                string dateStr = element.GetProperty("date_utc").GetString();

                                if (DateTime.TryParse(dateStr, out DateTime newsDate))
                                {
                                    parsedServerEvents.Add(new NewsEvent
                                    {
                                        Title = title,
                                        Country = country,
                                        Impact = impact,
                                        Date = newsDate.ToUniversalTime()
                                    });
                                }
                            }
                        }
                    }
                    lock (_newsEvents)
                    {
                        _newsEvents.Clear();
                        _newsEvents.AddRange(parsedServerEvents);
                    }
                    return parsedServerEvents.Count > 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private void TryFetchXmlFallback()
        {
            try
            {
                string url = "https://nfs.faireconomy.media/ff_calendar_thisweek.xml";
#pragma warning disable SYSLIB0014
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "Mozilla/5.0";
                req.Timeout = 10000;

                using (var res = (HttpWebResponse)req.GetResponse())
                using (var stream = res.GetResponseStream())
                using (var reader = new StreamReader(stream))
                {
                    string xml = reader.ReadToEnd();
                    ParseNewsXml(xml);

                    // Only treat this as a real refresh if it produced events. CheckNewsEvents
                    // refetches at most every 6 hours, so stamping an empty result would leave
                    // IsNewsPauseActive permanently false for that window - the filter silently off.
                    int loaded;
                    lock (_newsEvents) { loaded = _newsEvents.Count; }
                    if (loaded > 0)
                    {
                        _lastNewsFetchTime = DateTime.UtcNow;
                        Print($"[News Filter] XML fallback loaded {loaded} events.");
                    }
                    else
                    {
                        Print("[News Filter WARNING] XML fallback produced no usable events; NOT stamping the fetch time so the next cycle retries.");
                    }
                }
#pragma warning restore SYSLIB0014
            }
            catch (Exception ex)
            {
                Print($"[News Filter Error] XML fetch fallback failed: {ex.Message}");
            }
        }

        // ForexFactory's XML feed writes US Eastern times with NO offset, so they can only be
        // converted with an explicit zone. Windows and IANA ids are both tried: .NET on Linux
        // resolves IANA natively and Windows ids via ICU, and neither is guaranteed present.
        private static TimeZoneInfo ResolveEasternTimeZone()
        {
            foreach (var id in new[] { "America/New_York", "Eastern Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch { }
            }
            return null;
        }

        private static readonly TimeZoneInfo _easternTz = ResolveEasternTimeZone();

        // Mirrors ParseNewsJson, but the XML feed carries US Eastern wall-clock times with no
        // offset - they must be converted explicitly or every event lands 4-5 hours early.
        private void ParseNewsXml(string xml)
        {
            try
            {
                if (_easternTz == null)
                {
                    Print("[News Filter WARNING] US Eastern time zone unavailable; XML times cannot be converted to UTC. Parse skipped.");
                    return;
                }

                var xdoc = XDocument.Parse(xml);
                var parsedEvents = new List<NewsEvent>();
                foreach (var item in xdoc.Descendants("event"))
                {
                    string dateStr = item.Element("date")?.Value ?? "";
                    string timeStr = item.Element("time")?.Value ?? "";
                    if (!DateTime.TryParse($"{dateStr} {timeStr}", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEastern))
                        continue;

                    parsedEvents.Add(new NewsEvent
                    {
                        Title = item.Element("title")?.Value ?? "",
                        Country = item.Element("country")?.Value ?? "",
                        Impact = item.Element("impact")?.Value ?? "",
                        Date = TimeZoneInfo.ConvertTimeToUtc(
                            DateTime.SpecifyKind(parsedEastern, DateTimeKind.Unspecified), _easternTz)
                    });
                }

                // Swap in only on success, so a malformed feed never empties a good list.
                lock (_newsEvents)
                {
                    _newsEvents.Clear();
                    _newsEvents.AddRange(parsedEvents);
                }
            }
            catch (Exception ex)
            {
                Print($"[News Filter] XML parsing error: {ex.Message}");
            }
        }

        private void ParseNewsJson(string json)
        {
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    lock (_newsEvents)
                    {
                        _newsEvents.Clear();
                        foreach (var element in doc.RootElement.EnumerateArray())
                        {
                            string title = element.GetProperty("title").GetString();
                            string country = element.GetProperty("country").GetString();
                            string impact = element.GetProperty("impact").GetString();
                            string dateStr = element.GetProperty("date").GetString();

                            if (DateTime.TryParse(dateStr, out DateTime newsDate))
                            {
                                _newsEvents.Add(new NewsEvent
                                {
                                    Title = title,
                                    Country = country,
                                    Impact = impact,
                                    Date = newsDate
                                });
                            }
                        }
                    }
                }
                Print($"[News Filter] Loaded {_newsEvents.Count} news events.");
            }
            catch (Exception ex)
            {
                Print($"[News Filter] JSON parsing error: {ex.Message}");
            }
        }
        #endregion

        #region Telegram Alerts
        public async Task SendTelegramAlertAsync(string message)
        {
            if (!enableTelegramAlerts || RunningMode != RunningMode.RealTime || string.IsNullOrWhiteSpace(telegramBotToken) || string.IsNullOrWhiteSpace(telegramChatId))
                return;

            try
            {
                using (var httpClient = new HttpClient())
                {
                    httpClient.Timeout = TimeSpan.FromSeconds(10);
                    string url = $"https://api.telegram.org/bot{telegramBotToken}/sendMessage?chat_id={telegramChatId}&text={Uri.EscapeDataString(message)}&parse_mode=HTML";
                    await httpClient.GetAsync(url);
                }
            }
            catch (Exception ex)
            {
                Print($"[Telegram Error] Failed to send text message: {ex.Message}");
            }
        }

        public async Task CaptureAndSendChartScreenshotAsync(string caption)
        {
            if (!enableTelegramAlerts || !sendChartScreenshot || RunningMode != RunningMode.RealTime || Chart == null) return;

            try
            {
                string tempPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "cTrader_template_screenshot.png");
                var chartshot = Chart.TakeChartshot();

                System.IO.File.WriteAllBytes(tempPath, chartshot);

                using (var httpClient = new HttpClient())
                {
                    httpClient.Timeout = TimeSpan.FromSeconds(15);
                    string url = $"https://api.telegram.org/bot{telegramBotToken}/sendPhoto";

                    using (var form = new MultipartFormDataContent())
                    {
                        form.Add(new StringContent(telegramChatId), "chat_id");
                        form.Add(new StringContent(caption), "caption");
                        form.Add(new StringContent("HTML"), "parse_mode");

                        var imageBytes = System.IO.File.ReadAllBytes(tempPath);
                        var imageContent = new ByteArrayContent(imageBytes);
                        imageContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                        form.Add(imageContent, "photo", System.IO.Path.GetFileName(tempPath));

                        await httpClient.PostAsync(url, form);
                    }
                }

                if (System.IO.File.Exists(tempPath))
                {
                    System.IO.File.Delete(tempPath);
                }
            }
            catch (Exception ex)
            {
                Print($"[Telegram Error] Failed to send chart screenshot: {ex.Message}");
            }
        }
        #endregion

        #region UI Panel Logic
        private void InitializeUI()
        {
            if (!showInfoPanel || Chart == null) return;
            UpdateUIPanel();
        }

        private void UpdateUIPanel()
        {
            if (!showInfoPanel || Chart == null) return;

            UpdateEquityProtection();

            DateTime utcNow = DateTime.UtcNow;
            DateTime localTime = utcNow.AddHours(customUTCOffset);

            string licenseStatus = Unlimited_License ? "Unlimited" : (ExpiryDate.ToString("yyyy-MM-dd"));
            string cbStatus = _isCircuitBreakerActive ? "ðŸ”´ CIRCUIT BREAKER (RISK CUT 50%)" : "ðŸŸ¢ NORMAL";
            double effRisk = GetEffectiveRiskFactor();

            string panelText = $"🤖 Asian Range Judas Sweep AI Bot (SMC)\n" +
                               $"------------------------------------\n" +
                               $"Symbol       : {SymbolName}\n" +
                               $"Time (UTC+{customUTCOffset:F0}) : {localTime:HH:mm:ss}\n" +
                               $"Killzone     : {_activeKillzone}\n" +
                               $"Asian Range  : {_asianHigh:F2} / {_asianLow:F2} ({_asianRangePips:F0} pips)\n" +
                               $"License      : {licenseStatus}\n" +
                               $"Peak Equity  : ${FormatAmount(_peakEquity)}\n" +
                               $"Current DD   : {_currentDrawdownPercent:F1}%\n" +
                               $"Protection   : {cbStatus}\n" +
                               $"Active Risk  : {effRisk:F2}% (Base: {riskFactor}%)\n" +
                               $"DCA Mode     : {(dcaEnable ? "ENABLED" : "DISABLED")}\n" +
                               // Report the trigger that is actually in force. breakEvenMode defaults to
                               // Risk_Reward_Ratio, in which case breakEvenTrigger (pips) is never read -
                               // showing it made the panel advertise a threshold with no effect.
                               $"BreakEven    : {(enableBreakEvenPrice ? (breakEvenMode == BreakEvenTriggerMode.Risk_Reward_Ratio ? $"ON ({breakEvenRrTrigger} R)" : $"ON ({breakEvenTrigger} pips)") : "OFF")}\n" +
                               $"Active Orders: {Positions.FindAll(label, SymbolName).Length}/{maxPermittedOrder}";

            Color textColor = _isCircuitBreakerActive ? Color.OrangeRed : Color.LimeGreen;
            Chart.DrawStaticText("AsianRangeJudasSweepInfoPanel", panelText, VerticalAlignment.Top, HorizontalAlignment.Right, textColor);
        }

        private string FormatAmount(double amount)
        {
            return amount.ToString("N2");
        }
        #endregion

        #region AI Agent Data Models
        public class PositionInfo
        {
            public int id { get; set; }
            public string type { get; set; }
            public double volume { get; set; }
            public double entry_price { get; set; }
            public double current_price { get; set; }
            public double pnl { get; set; }
            // The dashboard prints the P&L in pips next to the money and cannot derive it
            // (no pip size, no FX rate server-side), so the snapshot has to carry it too.
            public double pnl_pips { get; set; }
            public double? sl { get; set; }
            public double? tp { get; set; }
            public double duration_minutes { get; set; }
        }

        public class BarData
        {
            public string time { get; set; }
            public double open { get; set; }
            public double high { get; set; }
            public double low { get; set; }
            public double close { get; set; }
            public double volume { get; set; }
        }

        public class StrategyData
        {
            public double tema1 { get; set; }
            public double tema2 { get; set; }
            public double rsi { get; set; }
            public double adx { get; set; }
            public double atr { get; set; }
            public double recent_high { get; set; }
            public double recent_low  { get; set; }
            // Asian Range & Judas Sweep fields
            public double asian_high { get; set; }
            public double asian_low { get; set; }
            public double asian_range_pips { get; set; }
            // Structural invalidation state (Judas Structural Guard): a decisive M15 close
            // beyond a boundary locks that sweep side for the rest of the Asian session.
            public bool asian_low_broken { get; set; }
            public bool asian_high_broken { get; set; }
            // Exact broker pip scale so the server harmonizes pip<->price without guessing.
            public double pip_size { get; set; }
            public string killzone_session { get; set; } = "NONE";
            // Gate context fields (pre-filter → AI alignment)
            public string bias_direction     { get; set; } = "NONE";
            public string traditional_signal { get; set; } = "NONE";
            public int    signal_window_bars { get; set; } = 0;
        }

        public class ActivePosition
        {
            public int id { get; set; }
            public string symbol { get; set; }
            public string trade_type { get; set; }
            public double volume { get; set; }
            public double entry_price { get; set; }
            public double sl { get; set; }
            public double tp { get; set; }
            public string entry_time { get; set; }
        }

        public class HistoricalTrade
        {
            public int position_id { get; set; }
            public string symbol { get; set; }
            public string trade_type { get; set; }
            public double volume { get; set; }
            public double entry_price { get; set; }
            public double exit_price { get; set; }
            public double pnl { get; set; }
            public string entry_time { get; set; }
            public string exit_time { get; set; }
        }

        public class SwingStructure
        {
            public double last_swing_high { get; set; }
            public string swing_high_type { get; set; }
            public double last_swing_low { get; set; }
            public string swing_low_type { get; set; }
            public double prev_swing_high { get; set; }
            public double prev_swing_low { get; set; }
            public string market_structure { get; set; }
        }

        public class TimeframeContext
        {
            public string timeframe { get; set; }
            public double fast_tema { get; set; }
            public double slow_tema { get; set; }
            public double rsi { get; set; }
            public string trend_bias { get; set; }
            public double high_35 { get; set; }
            public double low_35 { get; set; }
            public double close { get; set; }
            public SwingStructure swing_structure { get; set; }
        }

        public class MultiTimeframeData
        {
            public TimeframeContext current_tf { get; set; }
            public TimeframeContext h1_tf { get; set; }
            public TimeframeContext h4_tf { get; set; }
        }

        public class MarketSnapshot
        {
            public string request_id { get; set; }
            public string bot_id { get; set; }
            public string symbol { get; set; }
            public string timeframe { get; set; }
            public double ask { get; set; }
            public double bid { get; set; }
            public List<BarData> bars { get; set; }
            public StrategyData strategy { get; set; }
            public MultiTimeframeData multi_timeframe { get; set; }
            public PositionInfo position { get; set; }
            public List<ActivePosition> active_positions { get; set; }
            public List<HistoricalTrade> recent_history { get; set; }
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
            public string request_id { get; set; }
            public string bot_id { get; set; }
            public string symbol { get; set; }
            public string timeframe { get; set; }
            public string action { get; set; }
            public double volume_lots { get; set; }
            public double sl_pips { get; set; }
            public double tp_pips { get; set; }
            public double new_sl_price { get; set; }
            public double new_tp_price { get; set; }
            public string reason { get; set; }
            public double confidence { get; set; }
        }
        #endregion

        #region AI Direct Configuration & Auto-Resolution
        private string _resolvedApiKey = "";
        private string _resolvedApiUrl = "";
        private string _resolvedAiModel = "";
        private string _apiKeySource = "";

        private void ResolveAiDirectConfig()
        {
            string defaultUrl = "https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions";
            string defaultModel = "qwen3.7-flash";

            _resolvedApiUrl = defaultUrl;
            _resolvedAiModel = defaultModel;
            _resolvedApiKey = "";
            _apiKeySource = "Not Found";

            var searchList = new List<string>
            {
                "API_key.env",
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "API_key.env"),
                System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "API_key.env"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "API_key.env"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "GitHub", "cTrader-AI-Trading-Hub", "API_key.env"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "GitHub", "Agent_Gemini_Server", "API_key.env"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "API_key.env")
            };

            try
            {
                var curDir = new System.IO.DirectoryInfo(System.IO.Directory.GetCurrentDirectory());
                for (int i = 0; i < 4 && curDir != null; i++)
                {
                    string candidate = System.IO.Path.Combine(curDir.FullName, "API_key.env");
                    if (!searchList.Contains(candidate)) searchList.Add(candidate);
                    curDir = curDir.Parent;
                }
            }
            catch { }

            string[] keyNames = new string[]
            {
                "APIKey",
                "API_KEY",
                "QWEN_API_KEY",
                "DASHSCOPE_API_KEY",
                "OPENROUTER_API_KEY",
                "AI_API_KEY",
                "OPENAI_API_KEY",
                "GEMINI_API_KEY",
                "DEEPSEEK_API_KEY"
            };

            string[] urlNames = new string[]
            {
                "OpenAI_compatible",
                "OPENAI_COMPATIBLE",
                "AI_ENDPOINT_URL",
                "API_URL",
                "OPENAI_BASE_URL",
                "BASE_URL"
            };

            string[] modelNames = new string[]
            {
                "Model",
                "MODEL",
                "AI_MODEL_NAME",
                "QWEN_MODEL"
            };

            foreach (var filePath in searchList)
            {
                try
                {
                    if (System.IO.File.Exists(filePath))
                    {
                        var lines = System.IO.File.ReadAllLines(filePath);
                        foreach (var line in lines)
                        {
                            var trimmed = line.Trim();
                            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith("#")) continue;

                            int eqIdx = trimmed.IndexOf('=');
                            if (eqIdx > 0)
                            {
                                string k = trimmed.Substring(0, eqIdx).Trim();
                                string v = trimmed.Substring(eqIdx + 1).Trim().Trim('"', '\'');

                                if (string.IsNullOrWhiteSpace(v)) continue;

                                if (string.IsNullOrEmpty(_resolvedApiKey))
                                {
                                    foreach (var targetKey in keyNames)
                                    {
                                        if (string.Equals(k, targetKey, StringComparison.OrdinalIgnoreCase))
                                        {
                                            _apiKeySource = $"API_key.env ({targetKey} @ {filePath})";
                                            _resolvedApiKey = v;
                                            break;
                                        }
                                    }
                                }

                                if (urlNames.Any(u => string.Equals(k, u, StringComparison.OrdinalIgnoreCase)))
                                {
                                    string formattedUrl = v.TrimEnd('/');
                                    if (!formattedUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                                    {
                                        formattedUrl += "/chat/completions";
                                    }
                                    _resolvedApiUrl = formattedUrl;
                                }

                                if (modelNames.Any(m => string.Equals(k, m, StringComparison.OrdinalIgnoreCase)))
                                {
                                    _resolvedAiModel = v;
                                }
                            }
                        }

                        if (!string.IsNullOrEmpty(_resolvedApiKey)) break;
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(_resolvedApiKey))
            {
                foreach (var targetKey in keyNames)
                {
                    try
                    {
                        string envVal = Environment.GetEnvironmentVariable(targetKey);
                        if (!string.IsNullOrWhiteSpace(envVal))
                        {
                            _apiKeySource = $"Environment Variable ({targetKey})";
                            _resolvedApiKey = envVal.Trim().Trim('"', '\'');
                            break;
                        }
                    }
                    catch { }
                }
            }

            if (!string.IsNullOrWhiteSpace(AiApiKey))
            {
                _apiKeySource = "cBot UI Parameter";
                _resolvedApiKey = AiApiKey.Trim();
            }

            // ONLY override _resolvedApiUrl from ApiUrl parameter if ApiUrl is an explicit external cloud URL (NOT a local python server /trade endpoint)
            if (!string.IsNullOrWhiteSpace(ApiUrl) && 
                !ApiUrl.Contains("127.0.0.1") && 
                !ApiUrl.Contains("localhost") && 
                !ApiUrl.EndsWith("/trade", StringComparison.OrdinalIgnoreCase) && 
                !string.Equals(ApiUrl, "https://openrouter.ai/api/v1/chat/completions", StringComparison.OrdinalIgnoreCase) && 
                !string.Equals(ApiUrl, defaultUrl, StringComparison.OrdinalIgnoreCase))
            {
                string formattedUrl = ApiUrl.Trim().TrimEnd('/');
                if (!formattedUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                {
                    formattedUrl += "/chat/completions";
                }
                _resolvedApiUrl = formattedUrl;
            }

            if (!string.IsNullOrWhiteSpace(AiModelName) && !string.Equals(AiModelName, "qwen/qwen-2.5-72b-instruct", StringComparison.OrdinalIgnoreCase) && !string.Equals(AiModelName, defaultModel, StringComparison.OrdinalIgnoreCase))
            {
                _resolvedAiModel = AiModelName.Trim();
            }
        }

        private string ResolveApiKey()
        {
            if (string.IsNullOrEmpty(_resolvedApiKey))
            {
                ResolveAiDirectConfig();
            }
            return _resolvedApiKey;
        }

        private string GetMaskedApiKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return "[EMPTY]";
            if (key.Length <= 8) return "***";
            return $"{key.Substring(0, Math.Min(6, key.Length))}***...{key.Substring(Math.Max(0, key.Length - 4))}";
        }

        private void LogApiKeyResolution()
        {
            ResolveAiDirectConfig();
            if (AiMode == AiConnectionMode.Direct_OpenRouter_DashScope)
            {
                if (!string.IsNullOrWhiteSpace(_resolvedApiKey))
                {
                    Print($"[AI Auth] âœ… Direct AI Ready | Model: {_resolvedAiModel} | Endpoint: {_resolvedApiUrl} | Key: \"{GetMaskedApiKey(_resolvedApiKey)}\" | Source: {_apiKeySource}");
                }
                else
                {
                    Print("[AI Auth] âš ï¸ No API Key found in UI parameters, API_key.env, or Environment Variables. Direct AI queries will be blocked until a valid key is provided.");
                }
            }
        }
        #endregion

        #region AI Agent Decision Parser
        private static double ParseJsonDouble(JsonElement root, string propName, double defaultVal = 0)
        {
            if (!root.TryGetProperty(propName, out var prop)) return defaultVal;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d)) return d;
            if (prop.ValueKind == JsonValueKind.String && double.TryParse(prop.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var ds)) return ds;
            return defaultVal;
        }

        private AgentDecision ParseAiDecision(string rawText, string requestId, string sym, string tf)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return null;
            string cleanText = rawText.Trim();

            // 1. Try finding markdown JSON block ```json ... ```
            var match = Regex.Match(cleanText, @"```(?:json)?\s*(\{.*?\})\s*```", RegexOptions.Singleline);
            string jsonStr = match.Success ? match.Groups[1].Value : cleanText;

            // 2. Try finding raw JSON object if markdown block was absent
            if (!match.Success)
            {
                var braceMatch = Regex.Match(cleanText, @"(\{[\s\S]*\})");
                if (braceMatch.Success) jsonStr = braceMatch.Groups[1].Value;
            }

            try
            {
                using (var doc = JsonDocument.Parse(jsonStr))
                {
                    var root = doc.RootElement;
                    string action = root.TryGetProperty("action", out var actProp) ? actProp.GetString() : "HOLD";
                    if (string.IsNullOrWhiteSpace(action)) action = "HOLD";
                    action = action.Trim().ToUpperInvariant();

                    double vol = ParseJsonDouble(root, "volume_lots", 0.01);
                    double sl = ParseJsonDouble(root, "sl_pips", 0);
                    double tp = ParseJsonDouble(root, "tp_pips", 0);
                    double newSl = ParseJsonDouble(root, "new_sl_price", 0);
                    double newTp = ParseJsonDouble(root, "new_tp_price", 0);
                    double conf = ParseJsonDouble(root, "confidence", 80.0);
                    string reason = root.TryGetProperty("reason", out var rProp) ? rProp.GetString() : "Decision generated by AI Agent";

                    return new AgentDecision
                    {
                        request_id = requestId,
                        bot_id = BotId,
                        symbol = sym,
                        timeframe = tf,
                        action = action,
                        volume_lots = vol,
                        sl_pips = sl,
                        tp_pips = tp,
                        new_sl_price = newSl,
                        new_tp_price = newTp,
                        reason = reason,
                        confidence = conf
                    };
                }
            }
            catch (Exception ex)
            {
                Print($"[AI Parse Error] Failed to parse JSON: {ex.Message} | Raw text: {cleanText.Substring(0, Math.Min(120, cleanText.Length))}");
                return null;
            }
        }
        #endregion

        #region AI Agent Communication
        private int _isAgentQuerying = 0;

        private SwingStructure DetectSwingStructure(Bars tfBars)
        {
            if (tfBars == null || tfBars.Count < 10)
            {
                return new SwingStructure
                {
                    last_swing_high = 0,
                    swing_high_type = "N/A",
                    last_swing_low = 0,
                    swing_low_type = "N/A",
                    prev_swing_high = 0,
                    prev_swing_low = 0,
                    market_structure = "SIDEWAYS"
                };
            }

            var swingHighs = new List<double>();
            var swingLows = new List<double>();

            int count = tfBars.Count;
            int lookback = Math.Min(60, count - 3);
            for (int i = 2; i <= lookback; i++)
            {
                int idx = count - 1 - i;
                if (idx < 2) break;

                double high = tfBars.HighPrices[idx];
                if (high > tfBars.HighPrices[idx - 1] && high > tfBars.HighPrices[idx - 2] &&
                    high >= tfBars.HighPrices[idx + 1] && high >= tfBars.HighPrices[idx + 2])
                {
                    if (swingHighs.Count == 0 || Math.Abs(swingHighs[swingHighs.Count - 1] - high) > (Symbol.PipSize * 10))
                    {
                        swingHighs.Add(high);
                    }
                }

                double low = tfBars.LowPrices[idx];
                if (low < tfBars.LowPrices[idx - 1] && low < tfBars.LowPrices[idx - 2] &&
                    low <= tfBars.LowPrices[idx + 1] && low <= tfBars.LowPrices[idx + 2])
                {
                    if (swingLows.Count == 0 || Math.Abs(swingLows[swingLows.Count - 1] - low) > (Symbol.PipSize * 10))
                    {
                        swingLows.Add(low);
                    }
                }

                if (swingHighs.Count >= 2 && swingLows.Count >= 2) break;
            }

            int count20 = Math.Min(20, count);
            double lastSh = swingHighs.Count > 0 ? swingHighs[0] : tfBars.HighPrices.Maximum(count20);
            double prevSh = swingHighs.Count > 1 ? swingHighs[1] : lastSh;
            string shType = lastSh > prevSh ? "HH" : (lastSh < prevSh ? "LH" : "EH");

            double lastSl = swingLows.Count > 0 ? swingLows[0] : tfBars.LowPrices.Minimum(count20);
            double prevSl = swingLows.Count > 1 ? swingLows[1] : lastSl;
            string slType = lastSl > prevSl ? "HL" : (lastSl < prevSl ? "LL" : "EL");

            string structType = "SIDEWAYS";
            if (shType == "HH" && slType == "HL") structType = "BULLISH_HH_HL";
            else if (shType == "LH" && slType == "LL") structType = "BEARISH_LH_LL";
            else if (shType == "HH" && slType == "LL") structType = "EXPANDING_CHOCH";
            else if (shType == "LH" && slType == "HL") structType = "CONTRACTING_RANGE";

            return new SwingStructure
            {
                last_swing_high = Math.Round(lastSh, Symbol.Digits),
                swing_high_type = shType,
                last_swing_low = Math.Round(lastSl, Symbol.Digits),
                swing_low_type = slType,
                prev_swing_high = Math.Round(prevSh, Symbol.Digits),
                prev_swing_low = Math.Round(prevSl, Symbol.Digits),
                market_structure = structType
            };
        }

        private TimeframeContext BuildTimeframeContext(string tfName, Bars tfBars, MovingAverage fastMa, MovingAverage slowMa, RelativeStrengthIndex rsiInd)
        {
            if (tfBars == null || tfBars.Count == 0)
            {
                return new TimeframeContext
                {
                    timeframe = tfName,
                    trend_bias = "NEUTRAL",
                    fast_tema = 0,
                    slow_tema = 0,
                    rsi = 50,
                    high_35 = 0,
                    low_35 = 0,
                    close = 0,
                    swing_structure = new SwingStructure()
                };
            }

            double fVal = fastMa != null && fastMa.Result.Count > 0 ? fastMa.Result.LastValue : tfBars.ClosePrices.LastValue;
            double sVal = slowMa != null && slowMa.Result.Count > 0 ? slowMa.Result.LastValue : tfBars.ClosePrices.LastValue;
            double rVal = rsiInd != null && rsiInd.Result.Count > 0 ? rsiInd.Result.LastValue : 50.0;
            double cVal = tfBars.ClosePrices.LastValue;

            int count35 = Math.Min(35, tfBars.Count);
            double h35 = tfBars.HighPrices.Maximum(count35);
            double l35 = tfBars.LowPrices.Minimum(count35);

            string bias = "NEUTRAL";
            if (fVal > sVal && cVal > sVal) bias = "BULLISH";
            else if (fVal < sVal && cVal < sVal) bias = "BEARISH";
            else bias = "SIDEWAYS";

            var swingStruct = DetectSwingStructure(tfBars);

            return new TimeframeContext
            {
                timeframe = tfName,
                trend_bias = bias,
                fast_tema = Math.Round(fVal, Symbol.Digits),
                slow_tema = Math.Round(sVal, Symbol.Digits),
                rsi = Math.Round(rVal, 1),
                high_35 = Math.Round(h35, Symbol.Digits),
                low_35 = Math.Round(l35, Symbol.Digits),
                close = Math.Round(cVal, Symbol.Digits),
                swing_structure = swingStruct
            };
        }

        private string BuildDualModePrompt(MarketSnapshot snapshot, StrategyData stratData, List<BarData> barList)
        {
            double spreadPips = Math.Round((snapshot.ask - snapshot.bid) / Symbol.PipSize, 1);
            double atrPips = Symbol.PipSize > 0 ? Math.Round(stratData.atr / Symbol.PipSize, 0) : 0;
            int openPosCount = snapshot.active_positions != null ? snapshot.active_positions.Count : 0;
            bool hasOpenPositions = openPosCount > 0 || snapshot.position != null;

            // 1. Format 50 chronological bars (increased from 35 for richer Price Action context)
            int barCount = Math.Min(50, barList.Count);
            var chronologicalBars = barList.Take(barCount).Reverse().ToList();
            var barLines = new List<string>();
            for (int i = 0; i < chronologicalBars.Count; i++)
            {
                var b = chronologicalBars[i];
                int barIdx = -(chronologicalBars.Count - 1 - i);
                barLines.Add($"Bar[{barIdx}]: O={b.open:F2}, H={b.high:F2}, L={b.low:F2}, C={b.close:F2}, V={b.volume:F0}");
            }
            string barsFormatted = string.Join("\n", barLines);

            // 2. Format recent trade history (last 24h, max 5 trades) with Session Performance summary
            string historyFormatted = "No recent trades in the last 24h.";
            if (snapshot.recent_history != null && snapshot.recent_history.Count > 0)
            {
                double totalPnl = snapshot.recent_history.Sum(h => h.pnl);
                int winCount = snapshot.recent_history.Count(h => h.pnl > 0);
                int lossCount = snapshot.recent_history.Count(h => h.pnl < 0);
                string summaryHeader = $"[Session Performance: 24h PnL = {(totalPnl >= 0 ? "+" : "")}${totalPnl:F2} | Wins: {winCount}, Losses: {lossCount}]";

                var histLines = snapshot.recent_history.Select(h =>
                    $"  - {h.trade_type} {h.volume:F2} lots @ {h.entry_price:F2} -> Exit {h.exit_price:F2} | PnL: {(h.pnl >= 0 ? "+" : "")}${h.pnl:F2} | Closed: {h.exit_time}"
                );
                historyFormatted = summaryHeader + "\n" + string.Join("\n", histLines);
            }
            string mtfSummary = "Current Timeframe Only";
            if (snapshot.multi_timeframe != null)
            {
                var cur = snapshot.multi_timeframe.current_tf;
                var h1 = snapshot.multi_timeframe.h1_tf;
                var h4 = snapshot.multi_timeframe.h4_tf;
                var lines = new List<string>();
                foreach (var item in new[] { (cur, $"Current ({cur?.timeframe ?? "M15"})"), (h1, "Higher TF (H1)"), (h4, "Major TF (H4)") })
                {
                    var tfCtx = item.Item1;
                    var label = item.Item2;
                    if (tfCtx != null)
                    {
                        string swStr = "";
                        if (tfCtx.swing_structure != null)
                        {
                            var sw = tfCtx.swing_structure;
                            swStr = $" | Swings: High={sw.last_swing_high} ({sw.swing_high_type ?? "N/A"}), Low={sw.last_swing_low} ({sw.swing_low_type ?? "N/A"}), PrevH={sw.prev_swing_high}, PrevL={sw.prev_swing_low} [Struct: {sw.market_structure ?? "SIDEWAYS"}]";
                        }
                        lines.Add($"- {label}: Bias={tfCtx.trend_bias} | FastMA={tfCtx.fast_tema} | SlowMA={tfCtx.slow_tema} | RSI={tfCtx.rsi:F1}{swStr}");
                    }
                }
                if (lines.Count > 0) mtfSummary = string.Join("\n", lines);
            }

            if (!hasOpenPositions)
            {
                // === NEW ENTRY DISCOVERY MODE ===
                return $@"You are a World-Class Institutional Forex Specialist & Quantitative Trader using SMART MONEY CONCEPTS (SMC) & Asian Range Judas Sweep.

=== NEW ENTRY DISCOVERY MODE ===
The cBot currently HAS NO OPEN POSITIONS. Your mission is to analyze the Asian Range Liquidity Sweep and identify high-probability Sniper entries.

=== 1. MARKET SNAPSHOT ===
- Symbol: {snapshot.symbol} | Timeframe: {snapshot.timeframe}
- Current Market Prices: Ask={snapshot.ask}, Bid={snapshot.bid} | Spread: {spreadPips:F1} pips
- Account: Balance=${snapshot.account_balance:F2} | Equity=${snapshot.account_equity:F2}

=== 2. ASIAN RANGE & JUDAS SWEEP GATE CONTEXT ===
- Asian Session Range (00:00 - 06:00 UTC): High={stratData.asian_high:F2} | Low={stratData.asian_low:F2} | Range={stratData.asian_range_pips:F0} pips
- Active Killzone Window: {stratData.killzone_session}
- Gate Signal Trigger: {stratData.traditional_signal} (Bias: {stratData.bias_direction})
- Bars Since Sweep: {stratData.signal_window_bars} bar(s)
⚠️ CONSTRAINT:
  - Gate=BUY -> Price swept Asian Low & rejected back up. You MAY ONLY suggest 'BUY' or 'HOLD'. NEVER 'SELL'.
  - Gate=SELL -> Price swept Asian High & rejected back down. You MAY ONLY suggest 'SELL' or 'HOLD'. NEVER 'BUY'.
  - Gate=MANAGE_ONLY -> Do NOT open new positions. Only 'ADJUST', 'HOLD', or 'CLOSE_ALL'.
  - Bars Since Sweep > 3 -> Signal is STALE. Strongly prefer 'HOLD'.
  - volume_lots -> Always output 0. Volume is controlled by the cBot risk engine.

=== 3. MULTI-TIMEFRAME SMC SWING STRUCTURE (HH, HL, LH, LL) & BIAS ===
{mtfSummary}

=== 4. TECHNICAL INDICATORS & SWINGS ===
- Fast EMA: {stratData.tema1:F2} | Slow EMA: {stratData.tema2:F2}
- RSI (14): {stratData.rsi:F1} | ATR (14 Volatility): {atrPips:F0} pips ({Math.Round(atrPips * Symbol.PipSize, Symbol.Digits)} price move)
- Major Swing High (BSL / Resistance): {stratData.recent_high:F2}
- Major Swing Low (SSL / Support): {stratData.recent_low:F2}
=== 5. RECENT OHLCV CANDLE SEQUENCE (Last {barCount} bars, chronological) ===
{barsFormatted}

=== 6. RECENT TRADE HISTORY (Last 24h, Max 5 trades) ===
{historyFormatted}

=== 7. SMART MONEY CONCEPTS (SMC) & JUDAS SWEEP RULES ===
1. Judas Swing Reversal: Price fakeouts above Asian High or below Asian Low during London/NY Killzones, sweeps liquidity (BSL/SSL), and rejects back inside range.
2. Entry Confirmation: Validated Order Block, Fair Value Gap (FVG), or pinbar rejection on M15.
3. Technical SL & TP: Place SL safely beyond the sweep extreme spike (min floor {GetEffectiveSlFloorPips(atrPips):F0} pips); TP targeted at opposing Asian Range boundary (Asian Low for SELL, Asian High for BUY) or target liquidity pool. For {snapshot.symbol}, 1 pip = {Symbol.PipSize} price.

=== 8. VALID ACTIONS ===
- BUY: Validated Bullish Judas Sweep (Asian Low fakeout) + Order Block bounce.
- SELL: Validated Bearish Judas Sweep (Asian High fakeout) + Order Block rejection.
- HOLD: Choppy consolidation inside Asian Range, no sweep, or conflicting HTF bias.

Reply strictly with JSON object.";
            }
            else
            {
                // === ACTIVE POSITION MANAGEMENT MODE ===
                var posLines = new List<string>();
                if (snapshot.position != null)
                {
                    posLines.Add($"- Primary Position: {snapshot.position.type} {snapshot.position.volume:F2} lots @ Entry={snapshot.position.entry_price} | CurrentPrice={snapshot.position.current_price} | PnL=${snapshot.position.pnl:F2} | SL={snapshot.position.sl} | TP={snapshot.position.tp} | Duration={snapshot.position.duration_minutes:F1} mins");
                }
                if (snapshot.active_positions != null)
                {
                    foreach (var p in snapshot.active_positions)
                    {
                        posLines.Add($"- Position ID {p.id}: {p.trade_type} {p.volume:F2} lots @ Entry={p.entry_price} | SL={p.sl} | TP={p.tp} | Opened={p.entry_time}");
                    }
                }
                string runningPositionsStr = posLines.Count > 0 ? string.Join("\n", posLines) : "No position details.";

                return $@"You are a World-Class Institutional Forex Specialist & Quantitative Risk Manager using SMART MONEY CONCEPTS (SMC) & Price Action.

=== ACTIVE POSITION MANAGEMENT MODE ===
The cBot currently HAS OPEN POSITIONS in the order book. Your PRIMARY MISSION is to EVALUATE AND MANAGE THESE EXISTING POSITIONS (Protect capital, lock in profits, adjust SL/TP, or exit safely).

=== 1. ACTIVE ORDER BOOK SNAPSHOT ===
- Symbol: {snapshot.symbol} | Timeframe: {snapshot.timeframe}
- Current Market Prices: Ask={snapshot.ask}, Bid={snapshot.bid} | Spread: {spreadPips:F1} pips
- Account: Balance=${snapshot.account_balance:F2} | Equity=${snapshot.account_equity:F2}
- Running Positions:
{runningPositionsStr}

=== 2. TRADITIONAL STRATEGY GATE â€” MANDATORY CONSTRAINT ===
- Gate Direction: {stratData.bias_direction}
- Signal Type: {stratData.traditional_signal}
- Bars Since Cross: {stratData.signal_window_bars} bar(s)
âš ï¸ CONSTRAINT:
  - Gate=MANAGE_ONLY â†’ Focus on managing existing positions. Do NOT open new ones.
  - volume_lots â†’ Always output 0. Volume is controlled by the cBot risk engine.

=== 3. MULTI-TIMEFRAME SMC SWING STRUCTURE (HH, HL, LH, LL) & BIAS ===
{mtfSummary}

=== 4. TECHNICAL INDICATORS & SWINGS ===
- Fast EMA: {stratData.tema1:F2} | Slow EMA: {stratData.tema2:F2}
- RSI (14): {stratData.rsi:F1} | ATR (14 Volatility): {atrPips:F0} pips ({Math.Round(atrPips * Symbol.PipSize, Symbol.Digits)} price move)
- Major Swing High (Resistance): {stratData.recent_high:F2}
- Major Swing Low (Support): {stratData.recent_low:F2}
=== 5. RECENT OHLCV CANDLE SEQUENCE (Last {barCount} bars, chronological) ===
{barsFormatted}

=== 6. POSITION MANAGEMENT EVALUATION RULES ===
1. Trend & Structure Health: Check if current structure still favors the open position.
2. Action Decisions:
   - HOLD: Position healthy and progressing towards TP.
   - ADJUST: Move SL to Break-Even (when in >= 1:1 RR profit) or Trailing Stop behind new Order Block. Specify new_sl_price and/or new_tp_price (or sl_pips/tp_pips).
   - CLOSE_ALL: Emergency exit if major opposing CHoCH reversal occurs against the position.
   - BUY / SELL: Scale-in ONLY if trend is extremely strong with fresh unmitigated Order Block.

Reply strictly with JSON object.";
            }
        }

        private async Task SendStateToAgentAsync(string allowedDirection = "NONE")
        {
            if (RunningMode != RunningMode.RealTime) return;
            if (Interlocked.CompareExchange(ref _isAgentQuerying, 1, 0) != 0) return;

            try
            {
                // Check Safety Guard Cooldown
                if (DateTime.UtcNow < _aiCooldownUntil)
                {
                    Print($"[AI Agent Safety Guard] Cooldown active until {_aiCooldownUntil:HH:mm:ss} UTC. Direct AI query skipped.");
                    return;
                }

                var barList = new List<BarData>();
                int maxBars = Math.Min(50, Bars.Count);
                for (int i = 1; i <= maxBars; i++)
                {
                    int index = Bars.Count - i;
                    barList.Add(new BarData
                    {
                        time = Bars.OpenTimes[index].ToString("o"),
                        open = Bars.OpenPrices[index],
                        high = Bars.HighPrices[index],
                        low = Bars.LowPrices[index],
                        close = Bars.ClosePrices[index],
                        volume = Bars.TickVolumes[index]
                    });
                }

                double recentHigh = Bars.HighPrices.Maximum(35);
                double recentLow = Bars.LowPrices.Minimum(35);

                var stratData = new StrategyData
                {
                    tema1 = fastEma != null && fastEma.Result.Count > 0 ? fastEma.Result.LastValue : 0,
                    tema2 = slowEma != null && slowEma.Result.Count > 0 ? slowEma.Result.LastValue : 0,
                    rsi = rsi != null && rsi.Result.Count > 0 ? rsi.Result.LastValue : 0,
                    adx = 0,
                    atr = (atr != null && atr.Result.Count > 0 && Symbol.PipSize > 0) ? Math.Round(atr.Result.LastValue / Symbol.PipSize, 1) : 0,
                    recent_high = recentHigh,
                    recent_low = recentLow,
                    asian_high = _asianHigh,
                    asian_low = _asianLow,
                    asian_range_pips = _asianRangePips,
                    asian_low_broken = _asianLowBroken,
                    asian_high_broken = _asianHighBroken,
                    pip_size = Symbol.PipSize,
                    killzone_session = _activeKillzone,
                    bias_direction = (!string.IsNullOrEmpty(allowedDirection) && allowedDirection != "NONE") ? allowedDirection : _allowedAiDirection,
                    traditional_signal = _traditionalSignal,
                    signal_window_bars = _barsSinceCross
                };

                var curTfContext = BuildTimeframeContext(TimeFrame.Name, Bars, fastEma, slowEma, rsi);
                var h1TfContext = BuildTimeframeContext("H1", _h1Bars, _h1FastEma, _h1SlowEma, _h1Rsi);
                var h4TfContext = BuildTimeframeContext("H4", _h4Bars, _h4FastEma, _h4SlowEma, _h4Rsi);

                var mtfData = new MultiTimeframeData
                {
                    current_tf = curTfContext,
                    h1_tf = h1TfContext,
                    h4_tf = h4TfContext
                };

                var activePositionsList = new List<ActivePosition>();
                foreach (var pos in Positions.FindAll(label, SymbolName))
                {
                    activePositionsList.Add(new ActivePosition
                    {
                        id = pos.Id,
                        symbol = pos.SymbolName,
                        trade_type = pos.TradeType.ToString(),
                        volume = Math.Round(pos.VolumeInUnits / Symbol.LotSize, 2),
                        entry_price = pos.EntryPrice,
                        sl = pos.StopLoss ?? 0,
                        tp = pos.TakeProfit ?? 0,
                        entry_time = pos.EntryTime.ToString("yyyy-MM-dd HH:mm:ss")
                    });
                }

                var recentHistoryList = new List<HistoricalTrade>();
                var recentTime = Server.Time.AddDays(-1);
                foreach (var hist in History.Where(h => h.Label == label && h.SymbolName == SymbolName && h.ClosingTime >= recentTime)
                                            .OrderByDescending(h => h.ClosingTime)
                                            .Take(5))
                {
                    recentHistoryList.Add(new HistoricalTrade
                    {
                        position_id = hist.PositionId,
                        symbol = hist.SymbolName,
                        trade_type = hist.TradeType.ToString(),
                        volume = Math.Round(hist.VolumeInUnits / Symbol.LotSize, 2),
                        entry_price = hist.EntryPrice,
                        exit_price = hist.ClosingPrice,
                        pnl = hist.NetProfit,
                        entry_time = hist.EntryTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        exit_time = hist.ClosingTime.ToString("yyyy-MM-dd HH:mm:ss")
                    });
                }

                string currentRequestId = Guid.NewGuid().ToString("N");

                var snapshot = new MarketSnapshot
                {
                    request_id = currentRequestId,
                    bot_id = BotId,
                    symbol = SymbolName,
                    timeframe = TimeFrame.Name,
                    ask = Symbol.Ask,
                    bid = Symbol.Bid,
                    bars = barList,
                    strategy = stratData,
                    multi_timeframe = mtfData,
                    active_positions = activePositionsList,
                    recent_history = recentHistoryList,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? Account.BrokerName : $"{Account.BrokerName} ({AccountLabel.Trim()})",
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity(),
                    account_margin = Account.Margin
                };

                var positions = Positions.FindAll(label, SymbolName);
                if (positions.Length > 0)
                {
                    var p = positions[0];
                    snapshot.position = new PositionInfo
                    {
                        id = p.Id,
                        type = p.TradeType.ToString(),
                        volume = p.VolumeInUnits / Symbol.LotSize,
                        entry_price = p.EntryPrice,
                        current_price = p.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask,
                        pnl = p.NetProfit,
                        pnl_pips = Math.Round(p.Pips, 1),
                        sl = p.StopLoss,
                        tp = p.TakeProfit,
                        duration_minutes = (Server.Time - p.EntryTime).TotalMinutes
                    };
                }

                if (AiMode == AiConnectionMode.Direct_OpenRouter_DashScope)
                {
                    await QueryDirectQwenApiAsync(snapshot, stratData, barList, currentRequestId);
                }
                else
                {
                    var json = JsonSerializer.Serialize(snapshot);
                    await AskAgentAsync(json, currentRequestId);
                }
            }
            catch (Exception ex)
            {
                Print($"[Agent Error] Failed to process market state: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _isAgentQuerying, 0);
            }
        }

        private async Task QueryDirectQwenApiAsync(MarketSnapshot snapshot, StrategyData stratData, List<BarData> barList, string expectedRequestId)
        {
            try
            {
                if (_httpClient == null || snapshot == null) return;

                ResolveAiDirectConfig();
                string effectiveKey = _resolvedApiKey;
                if (string.IsNullOrWhiteSpace(effectiveKey))
                {
                    HandleAiFailure("No valid AI API Key found in parameters, API_key.env, or Environment Variables.");
                    return;
                }

                string targetUrl = _resolvedApiUrl;
                string model = _resolvedAiModel;

                Print($"[Qwen AI Direct] Querying {model} via {targetUrl} [Req: {expectedRequestId.Substring(0, 8)}...] (Auth: {_apiKeySource})...");

                string systemPrompt = "You are an elite Algorithmic Trading AI Co-Pilot for cTrader. Analyze the real-time market snapshot and output strictly valid JSON format with keys: \"action\" (\"BUY\"|\"SELL\"|\"HOLD\"|\"ADJUST\"|\"CLOSE_ALL\"), \"volume_lots\" (number), \"sl_pips\" (number), \"tp_pips\" (number), \"new_sl_price\" (number), \"new_tp_price\" (number), \"confidence\" (number between 0 and 100), \"reason\" (concise technical rationale). Output NO markdown explanations outside the JSON object.";

                string userPrompt = BuildDualModePrompt(snapshot, stratData, barList);

                var payloadObj = new
                {
                    model = model,
                    messages = new object[]
                    {
                        new { role = "system", content = systemPrompt },
                        new { role = "user", content = userPrompt }
                    },
                    temperature = 0.2,
                    response_format = new { type = "json_object" }
                };

                string jsonPayload = JsonSerializer.Serialize(payloadObj);
                var request = new HttpRequestMessage(System.Net.Http.HttpMethod.Post, targetUrl)
                {
                    Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
                };

                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", effectiveKey);

                var response = await _httpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    string errContent = await response.Content.ReadAsStringAsync();
                    HandleAiFailure($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {errContent}");
                    return;
                }

                string responseBody = await response.Content.ReadAsStringAsync();
                AgentDecision decision = null;

                using (var doc = JsonDocument.Parse(responseBody))
                {
                    if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
                    {
                        var msg = choices[0].GetProperty("message");
                        if (msg.TryGetProperty("content", out var contentProp))
                        {
                            string contentStr = contentProp.GetString();
                            decision = ParseAiDecision(contentStr, expectedRequestId, snapshot.symbol, snapshot.timeframe);
                        }
                    }
                }

                if (decision != null)
                {
                    _consecutiveAiFailures = 0; // Reset Safety Guard on success

                    // Confidence check
                    if (decision.confidence < AiConfidenceThreshold && (decision.action == "BUY" || decision.action == "SELL"))
                    {
                        Print($"[Qwen AI Notice] Confidence {decision.confidence:F1}% is below threshold {AiConfidenceThreshold:F1}%. Action adjusted to HOLD.");
                        decision.action = "HOLD";
                        decision.reason = $"Confidence {decision.confidence:F1}% < {AiConfidenceThreshold:F1}%. {decision.reason}";
                    }

                    BeginInvokeOnMainThread(() => ExecuteDecision(decision, expectedRequestId));

                    // Async Fire-and-forget Dashboard Telemetry
                    if (EnableDashboardTelemetry && !string.IsNullOrWhiteSpace(DashboardServerUrl))
                    {
                        _ = DispatchDashboardTelemetryAsync(snapshot, decision);
                    }
                }
                else
                {
                    HandleAiFailure("Invalid or empty JSON returned in choices[0].message.content");
                }
            }
            catch (Exception ex)
            {
                HandleAiFailure(ex.Message);
            }
        }

        private void HandleAiFailure(string errorMessage)
        {
            _consecutiveAiFailures++;
            Print($"[AI Agent Warning] Direct AI Query failed ({_consecutiveAiFailures}/3): {errorMessage}");

            if (_consecutiveAiFailures >= 3)
            {
                _aiCooldownUntil = DateTime.UtcNow.AddMinutes(15);
                Print($"[AI Agent Safety Guard] ðŸš¨ 3 consecutive AI failures reached! Pausing AI evaluation for 15 minutes until {_aiCooldownUntil:HH:mm:ss} UTC.");
                _ = SendTelegramAlertAsync($"ðŸš¨ <b>[AI Agent Safety Guard]</b>\nQwen AI API encountered 3 consecutive failures!\nBot evaluation is suspended for 15 minutes until <b>{_aiCooldownUntil:HH:mm:ss} UTC</b>.\n<i>Last error: {errorMessage}</i>");
            }
        }

        private async Task DispatchDashboardTelemetryAsync(MarketSnapshot snapshot, AgentDecision decision)
        {
            try
            {
                if (_httpClient == null || !EnableDashboardTelemetry || string.IsNullOrWhiteSpace(DashboardServerUrl) || snapshot == null) return;
                var baseUri = DashboardServerUrl.TrimEnd('/');
                var url = $"{baseUri}/api/tick";

                var payload = new
                {
                    bot_id = snapshot.bot_id,
                    account_number = snapshot.account_number,
                    account_type = snapshot.account_type,
                    account_label = snapshot.account_label,
                    symbol = snapshot.symbol,
                    bid = snapshot.bid,
                    ask = snapshot.ask,
                    equity = snapshot.account_equity,
                    balance = snapshot.account_balance,
                    decision = decision,
                    snapshot = snapshot
                };

                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                await _httpClient.PostAsync(url, content);
            }
            catch { }
        }

        private async Task AskAgentAsync(string jsonPayload, string expectedRequestId)
        {
            try
            {
                if (_httpClient == null) return;
                string localTargetUrl = ApiUrl;
                if (string.IsNullOrWhiteSpace(localTargetUrl) || !localTargetUrl.EndsWith("/trade", StringComparison.OrdinalIgnoreCase))
                {
                    var baseUri = !string.IsNullOrWhiteSpace(DashboardServerUrl) ? DashboardServerUrl.TrimEnd('/') : "http://127.0.0.1:8000";
                    localTargetUrl = $"{baseUri}/trade";
                }
                Print($"[AI Agent] Sending market snapshot for {SymbolName} ({TimeFrame.Name}) [Req: {expectedRequestId.Substring(0, 8)}...] to {localTargetUrl}...");
                var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                var response = await _httpClient.PostAsync(localTargetUrl, content);

                if (!response.IsSuccessStatusCode)
                {
                    Print($"[Agent HTTP Error] {response.StatusCode} from {localTargetUrl}");
                    HandleAiFailure($"HTTP {(int)response.StatusCode} from {localTargetUrl}");
                    return;
                }

                var resultJson = await response.Content.ReadAsStringAsync();
                var jsonOptions = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    NumberHandling = JsonNumberHandling.AllowReadingFromString
                };
                var decision = JsonSerializer.Deserialize<AgentDecision>(resultJson, jsonOptions);

                if (decision != null)
                {
                    _consecutiveAiFailures = 0;
                    BeginInvokeOnMainThread(() => ExecuteDecision(decision, expectedRequestId));
                }
                else
                {
                    HandleAiFailure("Failed to deserialize AgentDecision from local server");
                }
            }
            catch (Exception ex)
            {
                HandleAiFailure($"Communication failed to {ApiUrl}: {ex.Message}");
            }
        }

        private async Task ReportPositionOpen(Position position, double slPips, double tpPips, string reason = "")
        {
            try
            {
                if (_httpClient == null) return;
                var baseUri = (AiMode == AiConnectionMode.Direct_OpenRouter_DashScope && !string.IsNullOrWhiteSpace(DashboardServerUrl))
                    ? DashboardServerUrl.TrimEnd('/')
                    : ApiUrl.Replace("/trade", "");
                var reportUrl = $"{baseUri}/portfolio/report";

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
                    sl_pips = slPips,
                    tp_pips = tpPips,
                    reason = reason,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? Account.BrokerName : $"{Account.BrokerName} ({AccountLabel.Trim()})",
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                int posId = position.Id;
                string error = await PostReportAsync(reportUrl, json);
                if (error != null)
                    BeginInvokeOnMainThread(() => Print($"[Agent Portfolio] Failed to report position open: #{posId} {SymbolName}: {error}"));
            }
            catch (Exception ex)
            {
                Print($"[Agent Portfolio] Failed to report position open: {ex.Message}");
            }
        }

        private async Task ReportPositionClosed(Position position, double pnl, double exitPrice, string closeReason)
        {
            try
            {
                if (_httpClient == null) return;
                var baseUri = (AiMode == AiConnectionMode.Direct_OpenRouter_DashScope && !string.IsNullOrWhiteSpace(DashboardServerUrl))
                    ? DashboardServerUrl.TrimEnd('/')
                    : ApiUrl.Replace("/trade", "");
                var reportUrl = $"{baseUri}/portfolio/report";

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
                    exit_price = exitPrice,
                    pnl = pnl,
                    close_reason = closeReason,
                    sl_price = position.StopLoss,
                    tp_price = position.TakeProfit,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? Account.BrokerName : $"{Account.BrokerName} ({AccountLabel.Trim()})",
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                int posId = position.Id;
                string error = await PostReportAsync(reportUrl, json);
                if (error != null)
                    BeginInvokeOnMainThread(() => Print($"[Agent Portfolio] Failed to report position closed: #{posId} {SymbolName}, PnL: {pnl:F2}: {error}"));
            }
            catch (Exception ex)
            {
                Print($"[Agent Portfolio] Failed to report position closed: {ex.Message}");
            }
        }

        // /portfolio/report is the server's only record of a trade: on 2026-09-24 two open reports
        // died on a reset keep-alive socket and both trades ran off the books. Retry transport
        // errors and non-2xx answers. The server ignores a replayed open or close (matched on
        // ctrader_id), so retrying after a lost answer cannot book a trade twice.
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

        private DateTime _lastTickTelemetryTime = DateTime.MinValue;

        /// <summary>
        /// Surfaces a decision that died at a cBot guardrail on the dashboard/event feed.
        /// Without this the server log shows an unopposed AI BUY/SELL that never reached the broker.
        /// </summary>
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

        // ==========================================
        // LIVE TICK STREAM (/ws/cbot)
        // ==========================================
        // One small WebSocket message per interval carrying bid/ask and the position's broker P&L,
        // instead of a per-tick HTTP POST that rebuilt the dashboard payload from the database.
        // The socket lives in a background task; OnTick only fills in the latest frame.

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
            // Bar heartbeat for the watchdog: open time of the last bar OnBarClosed handled
            public string last_bar { get; set; }
        }

        private void StartTickStream()
        {
            if (!EnableDashboardTelemetry || TickStreamMs <= 0) return;

            var url = BuildTickStreamUrl();
            if (string.IsNullOrWhiteSpace(url)) return;

            _tickStreamCts = new CancellationTokenSource();
            var token = _tickStreamCts.Token;
            Task.Run(() => TickStreamLoopAsync(url, token), token);
            Print($"[TickStream] Streaming to {url} every {TickStreamMs} ms");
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
            // The dashboard server first, as for the tick stream: this bot's AI endpoint parameter
            // defaults to a cloud LLM, not to our server.
            var baseUrl = !string.IsNullOrWhiteSpace(DashboardServerUrl) ? DashboardServerUrl : ApiUrl;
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
            var own = Positions.FindAll(label, SymbolName);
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
            var baseUrl = !string.IsNullOrWhiteSpace(DashboardServerUrl) ? DashboardServerUrl : ApiUrl;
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
            var positions = Positions.FindAll(label, SymbolName);
            if (positions.Length > 0)
            {
                var pos = positions[0];
                pnl = Math.Round(pos.NetProfit, 2);
                sl = pos.StopLoss;
                tp = pos.TakeProfit;
                slPnl = PnlAtLevel(pos, pos.StopLoss);
                tpPnl = PnlAtLevel(pos, pos.TakeProfit);
                pips = Math.Round(pos.Pips, 1);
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
                _tickFrameLastBar = _lastBarHandled == DateTime.MinValue ? null : _lastBarHandled.ToString("yyyy-MM-ddTHH:mm:ss");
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
                    Print("[TickStream] Connected.");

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
                        string lastBar;
                        lock (_tickFrameLock)
                        {
                            bid = _tickFrameBid; ask = _tickFrameAsk;
                            pnl = _tickFramePnl; pips = _tickFramePips;
                            hasPnl = _tickFrameHasPnl; stamp = _tickFrameStamp;
                            sl = _tickFrameSl; tp = _tickFrameTp;
                            slPnl = _tickFrameSlPnl; tpPnl = _tickFrameTpPnl;
                            lastBar = _tickFrameLastBar;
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
                                tp_pnl = hasPnl ? tpPnl : null,
                                last_bar = lastBar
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
                        // Drain the ack: an unread receive buffer fills up over a trading day and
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
                    Print($"[TickStream] {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    try { ws?.Dispose(); } catch { }
                }

                try { await Task.Delay(5000, token); } catch { break; }
            }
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
            if (_httpClient == null) return;
            if (!force) return; // Periodic tick disabled to eliminate CPU overhead; only send on order events

            try
            {
                // Synchronously capture all cTrader COM/API objects on the Main Thread
                var posList = new List<object>();
                foreach (var p in Positions)
                {
                    posList.Add(new
                    {
                        id = p.Id,
                        side = p.TradeType.ToString(),
                        volume = p.VolumeInUnits / Symbol.LotSize,
                        entry_price = p.EntryPrice,
                        net_profit = p.NetProfit,
                        pips = p.Pips
                    });
                }

                var telemetry = new
                {
                    bot_id = BotId,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = string.IsNullOrWhiteSpace(AccountLabel) ? Account.BrokerName : $"{Account.BrokerName} ({AccountLabel.Trim()})",
                    symbol = SymbolName,
                    bid = Symbol.Bid,
                    ask = Symbol.Ask,
                    equity = DashboardEquity(),
                    balance = Account.Balance,
                    positions = posList
                };

                var baseUri = (AiMode == AiConnectionMode.Direct_OpenRouter_DashScope && !string.IsNullOrWhiteSpace(DashboardServerUrl))
                    ? DashboardServerUrl.TrimEnd('/')
                    : (ApiUrl.Contains("/trade") ? ApiUrl.Replace("/trade", "") : "http://127.0.0.1:8000");
                var tickUrl = $"{baseUri}/api/tick";
                var json = JsonSerializer.Serialize(telemetry);

                // Run only the HTTP network request in the background task
                Task.Run(async () =>
                {
                    try
                    {
                        var content = new StringContent(json, Encoding.UTF8, "application/json");
                        await _httpClient.PostAsync(tickUrl, content);
                    }
                    catch { }
                });
            }
            catch (Exception ex)
            {
                Print($"[Tick Telemetry Error] {ex.Message}");
            }
        }

        private void ExecuteDecision(AgentDecision decision, string expectedRequestId = "")
        {
            try
            {
                if (decision == null) return;

                // 1. Robust Cross-Ticker & Cross-Instance Verification
                if (!string.IsNullOrEmpty(decision.symbol))
                {
                    bool symMatch = string.Equals(decision.symbol, SymbolName, StringComparison.OrdinalIgnoreCase) ||
                                   SymbolName.StartsWith(decision.symbol, StringComparison.OrdinalIgnoreCase) ||
                                   decision.symbol.StartsWith(SymbolName, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(decision.symbol.Replace("/", ""), SymbolName.Replace("/", ""), StringComparison.OrdinalIgnoreCase);
                    if (!symMatch)
                    {
                        Print($"[Security Alert] Symbol mismatch! Expected '{SymbolName}', but received '{decision.symbol}'. Action DISCARDED!");
                        return;
                    }
                }

                // 2. Strict Correlation Request ID Verification
                if (!string.IsNullOrEmpty(expectedRequestId) && !string.IsNullOrEmpty(decision.request_id) && !string.Equals(decision.request_id, expectedRequestId, StringComparison.OrdinalIgnoreCase))
                {
                    Print($"[Security Alert] RequestID mismatch! Expected '{expectedRequestId}', but received '{decision.request_id}'. Action DISCARDED!");
                    return;
                }

                // 3. Robust Timeframe Verification
                if (!string.IsNullOrEmpty(decision.timeframe))
                {
                    bool tfMatch = string.Equals(decision.timeframe, TimeFrame.Name, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(decision.timeframe, TimeFrame.ToString(), StringComparison.OrdinalIgnoreCase) ||
                                   decision.timeframe.Replace(" ", "").Equals(TimeFrame.Name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
                    if (!tfMatch)
                    {
                        Print($"[Security Alert] Timeframe mismatch! Expected '{TimeFrame.Name}', but received '{decision.timeframe}'. Action DISCARDED!");
                        return;
                    }
                }

                // 4. Robust Bot ID Verification
                if (!string.IsNullOrEmpty(decision.bot_id) && !string.IsNullOrEmpty(BotId) && !string.Equals(decision.bot_id, BotId, StringComparison.OrdinalIgnoreCase))
                {
                    Print($"[Security Alert] BotID mismatch! Expected '{BotId}', but received '{decision.bot_id}'. Action DISCARDED!");
                    return;
                }

                string action = (decision.action ?? "").Trim().ToUpperInvariant();
                Print($"[AI Decision] Action: {action} | Symbol: {SymbolName} | Confidence: {decision.confidence:F1}% | Reason: {decision.reason}");
                if ((action == "BUY" || action == "SELL") && IsNewsPauseActive(out string activeNews))
                {
                    Print($"[News Shield] Blocked {action} entry on {SymbolName} due to active High Impact news: {activeNews}");
                    _ = ReportGuardrailBlockedAsync("News Shield", $"{action} entry blocked on {SymbolName}: active high-impact news {activeNews}");
                    return;
                }
                // Confidence Threshold Guardrail for BUY/SELL
                if ((action == "BUY" || action == "SELL") && decision.confidence < AiConfidenceThreshold)
                {
                    Print($"[Guardrail Blocked] Action {action} rejected: Confidence {decision.confidence:F1}% < {AiConfidenceThreshold:F1}% threshold.");
                    _ = ReportGuardrailBlockedAsync("Confidence Threshold", $"{action} rejected: confidence {decision.confidence:F1}% < {AiConfidenceThreshold:F1}% threshold");
                    return;
                }

                // Judas Session Sweep Dedupe: allow only ONE AI trade per Asian boundary per session.
                // Blocks re-entering the same Asian Low/High after it was already swept & traded today.
                if (action == "BUY" || action == "SELL")
                {
                    TradeType candidate = action == "BUY" ? TradeType.Buy : TradeType.Sell;
                    string boundaryName = candidate == TradeType.Buy ? "Asian Low" : "Asian High";
                    if (IsSessionSweepSideTaken(candidate))
                    {
                        Print($"[Judas Session Guard] {action} blocked: {boundaryName} sweep already traded once this Asian session ({_asianSessionDate:yyyy-MM-dd}). One Judas sweep per boundary per session.");
                        _ = SendTelegramAlertAsync($"⚠️ <b>[Judas Session Guard]</b>\n{action} blocked on {SymbolName}: {boundaryName} sweep already traded this Asian session. Repeat sweep of same liquidity level prevented.");
                        _ = ReportGuardrailBlockedAsync("Judas Session Guard", $"{action} blocked: {boundaryName} sweep already traded this Asian session ({_asianSessionDate:yyyy-MM-dd}).");
                        return;
                    }
                    if (IsSweepSideLocked(candidate))
                    {
                        Print($"[Judas Structural Guard] {action} blocked: {boundaryName} was broken by a decisive close this session (breakout day, mean-reversion invalidated).");
                        _ = SendTelegramAlertAsync($"🛑 <b>[Judas Structural Guard]</b>\n{action} blocked on {SymbolName}: {boundaryName} already broken this session. No counter-trend sweep entry.");
                        _ = ReportGuardrailBlockedAsync("Judas Structural Guard", $"{action} blocked: {boundaryName} broken by a decisive M15 close this session (breakout day, mean-reversion invalidated).");
                        return;
                    }
                    if (IsEntryTooExtended(candidate, out string extDetail))
                    {
                        Print($"[Judas Entry Guard] {action} blocked: entry too extended from swept level - {extDetail}. Wait for a pullback closer to {boundaryName}.");
                        _ = SendTelegramAlertAsync($"⚠️ <b>[Judas Entry Guard]</b>\n{action} blocked on {SymbolName}: {extDetail}.\nEntry skipped to avoid chasing the rejection bounce.");
                        _ = ReportGuardrailBlockedAsync("Judas Entry Guard", $"{action} blocked: {extDetail}.");
                        return;
                    }
                }

                if (action == "CLOSE_ALL")
                {
                    Print($"[AI Agent Action] Executing CLOSE_ALL on all positions. Reason: {decision.reason}");
                    CloseAllPositions($"AI Close: {decision.reason}");
                    _ = SendTelegramAlertAsync($"🚨 <b>[AI Agent] CLOSE_ALL Executed</b>\nReason: {decision.reason}\nConfidence: {decision.confidence:F1}%");
                    return;
                }

                if (action == "ADJUST")
                {
                    var openPos = Positions.FindAll(label, SymbolName);
                    if (openPos.Length > 0)
                    {
                        foreach (var pos in openPos)
                        {
                            double? targetSL = null;
                            if (decision.new_sl_price > 0)
                            {
                                targetSL = Math.Round(decision.new_sl_price, Symbol.Digits);
                            }
                            else if (decision.sl_pips > 0)
                            {
                                double slPrice = pos.TradeType == TradeType.Buy 
                                    ? pos.EntryPrice - decision.sl_pips * Symbol.PipSize 
                                    : pos.EntryPrice + decision.sl_pips * Symbol.PipSize;
                                targetSL = Math.Round(slPrice, Symbol.Digits);
                            }

                            double? targetTP = null;
                            if (decision.new_tp_price > 0)
                            {
                                targetTP = Math.Round(decision.new_tp_price, Symbol.Digits);
                            }
                            else if (decision.tp_pips > 0)
                            {
                                double tpPrice = pos.TradeType == TradeType.Buy 
                                    ? pos.EntryPrice + decision.tp_pips * Symbol.PipSize 
                                    : pos.EntryPrice - decision.tp_pips * Symbol.PipSize;
                                targetTP = Math.Round(tpPrice, Symbol.Digits);
                            }

                            // ── AI ADJUST Boundary Guard: never let a bad ADJUST force a Profit-Lock exit ──
                            // Skip the modification (position untouched) when the proposed SL/TP sits on the
                            // wrong side of the market - SafeModifyPosition would otherwise close the position.
                            double minStopBuffer = Math.Max(Symbol.Spread * 3, Symbol.TickSize * 10);
                            bool skipModify = false;
                            string vetoReason = "";

                            if (targetSL.HasValue)
                            {
                                bool invalidSl = pos.TradeType == TradeType.Buy
                                    ? targetSL.Value >= (Symbol.Bid - minStopBuffer)
                                    : targetSL.Value <= (Symbol.Ask + minStopBuffer);
                                if (invalidSl)
                                {
                                    skipModify = true;
                                    vetoReason = $"new SL {targetSL.Value:F2} on invalid side of market (Bid {Symbol.Bid:F2} / Ask {Symbol.Ask:F2}, buffer {minStopBuffer:F2}) for {pos.TradeType}";
                                }
                            }
                            if (!skipModify && targetTP.HasValue)
                            {
                                bool invalidTp = pos.TradeType == TradeType.Buy
                                    ? targetTP.Value <= (Symbol.Ask + minStopBuffer)
                                    : targetTP.Value >= (Symbol.Bid - minStopBuffer);
                                if (invalidTp)
                                {
                                    skipModify = true;
                                    vetoReason = $"new TP {targetTP.Value:F2} on invalid side of market (Bid {Symbol.Bid:F2} / Ask {Symbol.Ask:F2}, buffer {minStopBuffer:F2}) for {pos.TradeType}";
                                }
                            }

                            if (skipModify)
                            {
                                Print($"[AI ADJUST Guard] {pos.TradeType} #{pos.Id} modification SKIPPED: {vetoReason}. Keeping protective SL {pos.StopLoss:F2} / TP {pos.TakeProfit:F2}. Position untouched.");
                            }
                            else if (targetSL.HasValue || targetTP.HasValue)
                            {
                                SafeModifyPosition(pos, targetSL, targetTP, source: "AI Agent ADJUST");
                            }
                        }
                        _ = SendTelegramAlertAsync($"⚙️ <b>[AI Agent] ADJUST Evaluated</b>\nEvaluated SL/TP on {openPos.Length} position(s).\nReason: {decision.reason}");
                    }
                    return;
                }

                if (action == "HOLD")
                {
                    Print($"[AI Agent HOLD] Market in equilibrium or position healthy. Reason: {decision.reason}");
                    return;
                }

                if (action != "BUY" && action != "SELL") return;

                if (Positions.FindAll(label, SymbolName).Length >= maxPermittedOrder)
                {
                    Print($"[AI Agent Notice] Action {action} received, but max permitted orders ({maxPermittedOrder}) reached.");
                    return;
                }

                var tradeType = action == "BUY" ? TradeType.Buy : TradeType.Sell;

                // Calculate SL/TP in Pips from exact structural price if available
                double slPips = 0;
                if (decision.new_sl_price > 0)
                {
                    slPips = tradeType == TradeType.Buy 
                        ? Math.Max(0, Math.Round((Symbol.Ask - decision.new_sl_price) / Symbol.PipSize, 1))
                        : Math.Max(0, Math.Round((decision.new_sl_price - Symbol.Bid) / Symbol.PipSize, 1));
                }
                if (slPips <= 0) slPips = decision.sl_pips;
                if (slPips <= 0) slPips = stoplossPip;

                double tpPips = 0;
                if (decision.new_tp_price > 0)
                {
                    tpPips = tradeType == TradeType.Buy 
                        ? Math.Max(0, Math.Round((decision.new_tp_price - Symbol.Ask) / Symbol.PipSize, 1))
                        : Math.Max(0, Math.Round((Symbol.Bid - decision.new_tp_price) / Symbol.PipSize, 1));
                }
                if (tpPips <= 0) tpPips = decision.tp_pips;
                if (tpPips <= 0) tpPips = takeprofitPip;

                // ── Safety Guard: Dynamic ATR & Minimum SL Floor (Anti-Stop-Hunt) ─────────
                double effectiveMinFloor = GetEffectiveSlFloorPips();
                if (slPips > 0 && slPips < effectiveMinFloor)
                {
                    Print($"[AI Safety Guard] AI suggested SL={slPips:F0} pips is too tight (< ATR Floor {effectiveMinFloor:F0} pips). Clamped to {effectiveMinFloor:F0} pips to prevent stop hunting.");
                    slPips = effectiveMinFloor;
                }

                // ── Volume Authority: Always use internal risk management (ignore AI volume_lots) ─
                // Calculate volume dynamically based on actual AI slPips and account equity risk
                double volume;
                if (enableFixedVol)
                {
                    volume = Symbol.NormalizeVolumeInUnits(_fixedVolLots * Symbol.LotSize);
                }
                else
                {
                    double effectiveRisk = GetEffectiveRiskFactor();
                    double riskAmount = Account.Equity * (effectiveRisk / 100.0);
                    double effectiveSlPips = slPips > 0 ? slPips : stoplossPip;
                    if (effectiveSlPips <= 0) effectiveSlPips = GetEffectiveSlFloorPips();
                    double lossPerUnit = effectiveSlPips * Symbol.PipValue;
                    if (lossPerUnit <= 0) lossPerUnit = Symbol.PipValue * 100.0;
                    double targetUnits = riskAmount / lossPerUnit;
                    volume = Symbol.NormalizeVolumeInUnits(targetUnits);
                    Print($"[AI Risk Sizing] Equity=${Account.Equity:F2} | Risk={effectiveRisk:F1}% (${riskAmount:F2}) | AI SL={effectiveSlPips:F0} pips | PipVal=${Symbol.PipValue:F4} | Loss/Unit=${lossPerUnit:F2} | TargetUnits={targetUnits:F2} => Order Vol: {volume / Symbol.LotSize:F2} Lots ({volume} units)");
                }

                double maxUnits = maxVol * Symbol.LotSize;
                double brokerMinLots = Symbol.VolumeInUnitsMin / Symbol.LotSize;
                if (maxVol > 0 && brokerMinLots > maxVol)
                {
                    Print($"[Guardrail] Blocked: Broker minimum volume ({brokerMinLots:F2} lots) exceeds maxVol ({maxVol:F2} lots). Trade rejected.");
                    _ = ReportGuardrailBlockedAsync("MinLotExceedsMaxVol", $"Broker min {brokerMinLots:F2} lots > maxVol {maxVol:F2} lots");
                    return;
                }
                if (volume > maxUnits) volume = maxUnits;
                if (volume < Symbol.VolumeInUnitsMin) volume = Symbol.VolumeInUnitsMin;
                if (volume > Symbol.VolumeInUnitsMax) volume = Symbol.VolumeInUnitsMax;

                // ── Anti-FOMO & Candle Wick Retracement Evaluation ──────────────────
                double candleOpenPrice = Bars.LastBar.Open;
                double effectiveSlippagePrice;
                double effectivePullbackBufferPrice;
                double currentAtr = (atr != null && atr.Result.Count > 0) ? atr.Result.LastValue : 0;

                if (antiFomoToleranceMode == AntiFomoToleranceMode.Dynamic_ATR_Percent && currentAtr > 0)
                {
                    effectiveSlippagePrice = currentAtr * (slippageToleranceAtrPercent / 100.0);
                    effectivePullbackBufferPrice = currentAtr * (pullbackBufferAtrPercent / 100.0);
                }
                else
                {
                    effectiveSlippagePrice = slippageTolerancePips * Symbol.PipSize;
                    effectivePullbackBufferPrice = pullbackBufferPips * Symbol.PipSize;
                }

                // Safety Floor: Ensure tolerance is never below 1.5x Spread to prevent broker spread noise triggers
                double minSpreadBuffer = Symbol.Spread * 1.5;
                if (effectiveSlippagePrice < minSpreadBuffer)
                    effectiveSlippagePrice = minSpreadBuffer;

                bool isFarFromOpen = false;

                if (enableWickRetracementHunting)
                {
                    if (tradeType == TradeType.Buy)
                    {
                        isFarFromOpen = Symbol.Ask > (candleOpenPrice + effectiveSlippagePrice);
                    }
                    else if (tradeType == TradeType.Sell)
                    {
                        isFarFromOpen = Symbol.Bid < (candleOpenPrice - effectiveSlippagePrice);
                    }
                }

                if (enableWickRetracementHunting && isFarFromOpen)
                {
                    // Arm the staged order and wait for pullback
                    _stagedState = tradeType == TradeType.Buy ? StagedActionState.Armed_Buy : StagedActionState.Armed_Sell;
                    _stagedDecision = decision;
                    _stagedBarOpenTime = Bars.LastBar.OpenTime;
                    _stagedExpiryTime = Server.Time.AddMinutes(maxStagingWaitMinutes);
                    _stagedVolumeUnits = volume;
                    _stagedSlPips = slPips;
                    _stagedTpPips = tpPips;

                    double tolPips = Symbol.PipSize > 0 ? (effectiveSlippagePrice / Symbol.PipSize) : 0;
                    string modeInfo = antiFomoToleranceMode == AntiFomoToleranceMode.Dynamic_ATR_Percent
                        ? $"{slippageToleranceAtrPercent:F1}% ATR ({tolPips:F1} pips)"
                        : $"{tolPips:F1} pips (Fixed)";

                    if (tradeType == TradeType.Buy)
                    {
                        _stagedTargetPullbackPrice = candleOpenPrice + effectivePullbackBufferPrice;
                        double distancePips = Symbol.PipSize > 0 ? ((Symbol.Ask - candleOpenPrice) / Symbol.PipSize) : 0;
                        Print($"[Anti-FOMO Staging] AI BUY received after delay. Market Ask ({Symbol.Ask:F2}) is +{distancePips:F1} pips above Open ({candleOpenPrice:F2}) > Tol: {modeInfo}. Staging order: waiting for pullback <= {_stagedTargetPullbackPrice:F2} (Max wait: {maxStagingWaitMinutes}m)...");
                    }
                    else if (tradeType == TradeType.Sell)
                    {
                        _stagedTargetPullbackPrice = candleOpenPrice - effectivePullbackBufferPrice;
                        double distancePips = Symbol.PipSize > 0 ? ((candleOpenPrice - Symbol.Bid) / Symbol.PipSize) : 0;
                        Print($"[Anti-FOMO Staging] AI SELL received after delay. Market Bid ({Symbol.Bid:F2}) is -{distancePips:F1} pips below Open ({candleOpenPrice:F2}) > Tol: {modeInfo}. Staging order: waiting for pullback >= {_stagedTargetPullbackPrice:F2} (Max wait: {maxStagingWaitMinutes}m)...");
                    }

                    return;
                }

                if (DashboardPauseBlocks($"AI {tradeType} entry")) return;
                _lastAgentReason = decision.reason;
                var result = ExecuteMarketOrder(tradeType, SymbolName, volume, label, slPips > 0 ? slPips : (double?)null, tpPips > 0 ? tpPips : (double?)null);
                if (result.IsSuccessful)
                {
                    MarkSessionSweepSideTaken(tradeType);
                    Print($"[AI Agent SUCCESS] Market order {tradeType} {volume / Symbol.LotSize:F2} lots placed successfully @ {result.Position.EntryPrice}! SL: {slPips} pips, TP: {tpPips} pips.");
                    _ = SendTelegramAlertAsync($"ðŸš€ <b>[AI Agent] {action} Executed</b>\nSymbol: {SymbolName}\nVolume: {volume / Symbol.LotSize:F2} lots | SL: {slPips} pips | TP: {tpPips} pips\nConfidence: {decision.confidence:F1}%\nReason: {decision.reason}");
                }
                else
                {
                    Print($"[AI Agent Order FAILED] Error: {result.Error}");
                }
            }
            catch (Exception ex)
            {
                Print($"[AI Decision Execution Error] {ex.Message}");
            }
        }
        #endregion

        #region Anti-FOMO Staged Order Execution Engine
        private void ProcessStagedOrderExecution()
        {
            if (_stagedState == StagedActionState.None || _stagedDecision == null) return;

            // 0. Session Guard: Exited Golden Killzone
            if (!IsGoldenKillzone(Server.Time, out string currentKz))
            {
                Print($"[Staged Order Guard] Staged {_stagedState} cancelled because market moved outside Golden Killzones ({currentKz}).");
                ResetStagedOrder();
                return;
            }

            // 0.1 News Filter Guard: Entered News Blackout
            if (IsNewsPauseActive(out string newsBlockReason))
            {
                Print($"[Staged Order Guard] Staged {_stagedState} cancelled due to active news blackout: {newsBlockReason}");
                ResetStagedOrder();
                return;
            }

            // 1. Invalidation: Current Bar has closed (prevent trading on next bar with stale intent)
            if (Bars.LastBar.OpenTime != _stagedBarOpenTime)
            {
                Print($"[Anti-FOMO Invalidation] Bar closed without pullback. Staged {_stagedState} cancelled. OpenTime: {_stagedBarOpenTime} -> Current: {Bars.LastBar.OpenTime}");
                ResetStagedOrder();
                return;
            }

            // 2. Invalidation: Timeout exceeded
            if (Server.Time >= _stagedExpiryTime)
            {
                Print($"[Anti-FOMO Invalidation] Staged {_stagedState} expired after {maxStagingWaitMinutes} minutes without pullback.");
                ResetStagedOrder();
                return;
            }

            // 3. Invalidation: Market already moved too far towards TP (>= cancelIfTpReachedPercent)
            if (_stagedDecision.new_tp_price > 0)
            {
                if (_stagedState == StagedActionState.Armed_Buy)
                {
                    double totalTpDistance = _stagedDecision.new_tp_price - Bars.LastBar.Open;
                    if (totalTpDistance > 0)
                    {
                        double currentProgress = (Symbol.Bid - Bars.LastBar.Open) / totalTpDistance;
                        if (currentProgress >= (cancelIfTpReachedPercent / 100.0))
                        {
                            Print($"[Anti-FOMO Invalidation] Price already reached {currentProgress:P0} of TP distance to {_stagedDecision.new_tp_price:F2}. Cancelling Staged BUY to avoid chasing top.");
                            ResetStagedOrder();
                            return;
                        }
                    }
                }
                else if (_stagedState == StagedActionState.Armed_Sell)
                {
                    double totalTpDistance = Bars.LastBar.Open - _stagedDecision.new_tp_price;
                    if (totalTpDistance > 0)
                    {
                        double currentProgress = (Bars.LastBar.Open - Symbol.Ask) / totalTpDistance;
                        if (currentProgress >= (cancelIfTpReachedPercent / 100.0))
                        {
                            Print($"[Anti-FOMO Invalidation] Price already reached {currentProgress:P0} of TP distance to {_stagedDecision.new_tp_price:F2}. Cancelling Staged SELL to avoid chasing bottom.");
                            ResetStagedOrder();
                            return;
                        }
                    }
                }
            }

            // 4. Invalidation: Price breached proposed Stop Loss in reverse (invalidated technical structure)
            if (_stagedDecision.new_sl_price > 0)
            {
                if (_stagedState == StagedActionState.Armed_Buy && Symbol.Bid <= _stagedDecision.new_sl_price)
                {
                    Print($"[Anti-FOMO Invalidation] Price breached proposed SL {_stagedDecision.new_sl_price:F2} during pullback on BUY. Structure invalid, cancelling order.");
                    ResetStagedOrder();
                    return;
                }
                else if (_stagedState == StagedActionState.Armed_Sell && Symbol.Ask >= _stagedDecision.new_sl_price)
                {
                    Print($"[Anti-FOMO Invalidation] Price breached proposed SL {_stagedDecision.new_sl_price:F2} during pullback on SELL. Structure invalid, cancelling order.");
                    ResetStagedOrder();
                    return;
                }
            }

            // 5. Trigger Execution: Check if price has pulled back to or below target discount price
            if (_stagedState == StagedActionState.Armed_Buy)
            {
                if (Symbol.Ask <= _stagedTargetPullbackPrice)
                {
                    Print($"[Anti-FOMO Pullback Triggered] BUY target pullback reached! Ask: {Symbol.Ask:F2} <= Target: {_stagedTargetPullbackPrice:F2} (Open: {Bars.LastBar.Open:F2}). Executing Sniper BUY!");
                    ExecuteStagedMarketOrder(TradeType.Buy);
                }
            }
            else if (_stagedState == StagedActionState.Armed_Sell)
            {
                if (Symbol.Bid >= _stagedTargetPullbackPrice)
                {
                    Print($"[Anti-FOMO Pullback Triggered] SELL target pullback reached! Bid: {Symbol.Bid:F2} >= Target: {_stagedTargetPullbackPrice:F2} (Open: {Bars.LastBar.Open:F2}). Executing Sniper SELL!");
                    ExecuteStagedMarketOrder(TradeType.Sell);
                }
            }
        }

        private void ExecuteStagedMarketOrder(TradeType tradeType)
        {
            if (Positions.FindAll(label, SymbolName).Length >= maxPermittedOrder)
            {
                Print($"[Anti-FOMO Notice] Max permitted orders ({maxPermittedOrder}) reached. Staged order aborted.");
                ResetStagedOrder();
                return;
            }

            // Judas Session Sweep Dedupe re-check before the sniper fires.
            if (IsSessionSweepSideTaken(tradeType))
            {
                Print($"[Judas Session Guard] Staged {tradeType} cancelled: {tradeType} already traded once this Asian session ({_asianSessionDate:yyyy-MM-dd}). One Judas sweep per boundary per session.");
                ResetStagedOrder();
                return;
            }

            if (IsSweepSideLocked(tradeType))
            {
                Print($"[Judas Structural Guard] Staged {tradeType} cancelled: {(tradeType == TradeType.Buy ? "Asian Low" : "Asian High")} broken by a decisive close this session.");
                ResetStagedOrder();
                return;
            }

            if (IsEntryTooExtended(tradeType, out string stagedExtDetail))
            {
                Print($"[Judas Entry Guard] Staged {tradeType} cancelled: {stagedExtDetail}.");
                ResetStagedOrder();
                return;
            }

            double volume = _stagedVolumeUnits;
            double slPips = _stagedSlPips;
            double tpPips = _stagedTpPips;
            var decision = _stagedDecision;

            // Recalculate SL/TP pips relative to actual executed entry price if exact structural prices were provided
            if (decision.new_sl_price > 0)
            {
                slPips = tradeType == TradeType.Buy 
                    ? Math.Max(0, Math.Round((Symbol.Ask - decision.new_sl_price) / Symbol.PipSize, 1))
                    : Math.Max(0, Math.Round((decision.new_sl_price - Symbol.Bid) / Symbol.PipSize, 1));
            }
            if (decision.new_tp_price > 0)
            {
                tpPips = tradeType == TradeType.Buy 
                    ? Math.Max(0, Math.Round((decision.new_tp_price - Symbol.Ask) / Symbol.PipSize, 1))
                    : Math.Max(0, Math.Round((Symbol.Bid - decision.new_tp_price) / Symbol.PipSize, 1));
            }

            // The recompute above measures the stop against the PULLED-BACK price, so it can
            // land far inside the floor ExecuteDecision clamped to at staging time. Re-apply it.
            double stagedFloorPips = GetEffectiveSlFloorPips();
            if (slPips > 0 && slPips < stagedFloorPips)
            {
                Print($"[AI Safety Guard] Staged SL recomputed to {slPips:F0} pips at pullback, below ATR floor {stagedFloorPips:F0}. Clamped to {stagedFloorPips:F0} pips.");
                slPips = stagedFloorPips;
            }

            // Volume is linear in 1/slPips, so a stop that moved since staging leaves the
            // position carrying a different dollar risk than the engine sized it for.
            if (!enableFixedVol && slPips > 0 && _stagedSlPips > 0 && Math.Abs(slPips - _stagedSlPips) > 0.01)
            {
                double rescaled = Symbol.NormalizeVolumeInUnits(_stagedVolumeUnits * (_stagedSlPips / slPips));
                double maxUnitsStaged = maxVol * Symbol.LotSize;
                if (maxVol > 0 && rescaled > maxUnitsStaged) rescaled = maxUnitsStaged;
                if (rescaled < Symbol.VolumeInUnitsMin) rescaled = Symbol.VolumeInUnitsMin;
                if (rescaled > Symbol.VolumeInUnitsMax) rescaled = Symbol.VolumeInUnitsMax;
                Print($"[Anti-FOMO Resize] Staged SL {_stagedSlPips:F0}p -> {slPips:F0}p at execution. Volume {volume / Symbol.LotSize:F2} -> {rescaled / Symbol.LotSize:F2} lots to hold risk constant.");
                volume = rescaled;
            }

            // A pause drops the staged order: resuming later must not fire a stale signal.
            if (DashboardPauseBlocks($"staged {tradeType} entry"))
            {
                ResetStagedOrder();
                return;
            }
            _lastAgentReason = decision.reason;
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, label, slPips > 0 ? slPips : (double?)null, tpPips > 0 ? tpPips : (double?)null);
            if (result.IsSuccessful)
            {
                MarkSessionSweepSideTaken(tradeType);
                Print($"[Anti-FOMO Sniper SUCCESS] Market order {tradeType} {volume / Symbol.LotSize:F2} lots placed @ {result.Position.EntryPrice}! SL: {slPips} pips, TP: {tpPips} pips. Sniped at candle pullback!");
            }
            else
            {
                Print($"[Anti-FOMO Order FAILED] Error: {result.Error}");
            }

            ResetStagedOrder();
        }

        private void ResetStagedOrder()
        {
            _stagedState = StagedActionState.None;
            _stagedDecision = null;
            _stagedBarOpenTime = DateTime.MinValue;
            _stagedExpiryTime = DateTime.MinValue;
            _stagedTargetPullbackPrice = 0.0;
            _stagedVolumeUnits = 0.0;
            _stagedSlPips = 0.0;
            _stagedTpPips = 0.0;
        }
        #endregion
    }
}

