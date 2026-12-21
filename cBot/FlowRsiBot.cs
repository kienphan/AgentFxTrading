using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using cAlgo.API;
using cAlgo.API.Collections;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    public enum FlowRsiDailyTrendMode
    {
        Off = 0,
        PriceVsMa = 1,
        MaCross = 2
    }

    public enum FlowRsiDailyMaType
    {
        Ema = 0,
        Sma = 1,
        Wma = 2
    }

    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.FullAccess)]
    public class FlowRSI : Robot
    {
        #region Enums
        public enum StopLossType
        {
            Technical_Swing,
            ATR_Multiplier,
            Fixed_Pips
        }

        public enum TakeProfitType
        {
            Technical_Liquidity,
            Risk_Reward_Ratio,
            Fixed_Pips
        }

        public enum BreakEvenTriggerMode
        {
            Risk_Reward_Ratio,
            Fixed_Pips
        }
        #endregion

        #region Parameters

        #region General & Licensing
        [Parameter("Bot ID", Group = "General", DefaultValue = "FlowRSI")]
        public string BotId { get; set; }

        [Parameter("Account Identifier", Group = "General", DefaultValue = "FlowRSI-Standard")]
        public string AccountLabel { get; set; }

        [Parameter("Show Detailed Logs", Group = "General", DefaultValue = true)]
        public bool ShowLogs { get; set; }
        #endregion

        #region Nested RSI Strategy
        [Parameter("Fast RSI Period", Group = "Nested RSI Engine", DefaultValue = 7, MinValue = 2, MaxValue = 50)]
        public int FastRsiPeriod { get; set; }

        [Parameter("Slow RSI Period", Group = "Nested RSI Engine", DefaultValue = 14, MinValue = 5, MaxValue = 100)]
        public int SlowRsiPeriod { get; set; }

        [Parameter("RSI Cross Lookback Bars", Group = "Nested RSI Engine", DefaultValue = 3, MinValue = 1, MaxValue = 10)]
        public int RsiCrossLookbackBars { get; set; }

        [Parameter("Bullish Cross Min (Oversold Floor)", Group = "Nested RSI Engine", DefaultValue = 25.0, MinValue = 10.0, MaxValue = 45.0)]
        public double RsiBullishCrossMin { get; set; }

        [Parameter("Bullish Cross Max (Rebound Ceiling)", Group = "Nested RSI Engine", DefaultValue = 50.0, MinValue = 35.0, MaxValue = 55.0)]
        public double RsiBullishCrossMax { get; set; }

        [Parameter("Bearish Cross Min (Exhaustion Floor)", Group = "Nested RSI Engine", DefaultValue = 50.0, MinValue = 45.0, MaxValue = 65.0)]
        public double RsiBearishCrossMin { get; set; }

        [Parameter("Bearish Cross Max (Overbought Ceiling)", Group = "Nested RSI Engine", DefaultValue = 75.0, MinValue = 55.0, MaxValue = 90.0)]
        public double RsiBearishCrossMax { get; set; }
        #endregion

        #region SMC / ICT Engine
        [Parameter("Enable SMC Structural Filter", Group = "SMC & ICT Market Structure", DefaultValue = true)]
        public bool EnableSmcFilter { get; set; }

        [Parameter("Swing Lookback (Fractal Period)", Group = "SMC & ICT Market Structure", DefaultValue = 5, MinValue = 2, MaxValue = 20)]
        public int SwingLookback { get; set; }

        [Parameter("Enable FVG Imbalance Detection", Group = "SMC & ICT Market Structure", DefaultValue = true)]
        public bool EnableFvgDetection { get; set; }

        [Parameter("Min FVG Size (pips)", Group = "SMC & ICT Market Structure", DefaultValue = 2.0, MinValue = 0.5)]
        public double FvgMinPips { get; set; }

        [Parameter("Enable Premium/Discount Filter", Group = "SMC & ICT Market Structure", DefaultValue = true)]
        public bool EnablePremiumDiscountFilter { get; set; }

        [Parameter("Equilibrium Threshold (50%)", Group = "SMC & ICT Market Structure", DefaultValue = 0.5, MinValue = 0.3, MaxValue = 0.7)]
        public double EquilibriumThreshold { get; set; }

        [Parameter("Enable Liquidity Sweep Filter", Group = "SMC & ICT Market Structure", DefaultValue = true)]
        public bool EnableLiquiditySweepFilter { get; set; }
        #endregion

        #region Macro TMS Trend Filter
        [Parameter("Enable Macro TMS Filter", Group = "Macro TMS Trend Filter", DefaultValue = true)]
        public bool EnableMacroTmsFilter { get; set; }

        [Parameter("Macro TimeFrame", Group = "Macro TMS Trend Filter", DefaultValue = "Hour")]
        public TimeFrame MacroTimeFrame { get; set; }

        [Parameter("Min TDI Flip Separation", Group = "Macro TMS Trend Filter", DefaultValue = 1.0, MinValue = 0.0)]
        public double MinTdiFlipSeparation { get; set; }

        [Parameter("Min Bars Between Flips", Group = "Macro TMS Trend Filter", DefaultValue = 2, MinValue = 1)]
        public int MinBarsBetweenFlips { get; set; }

        // A cross-lock is held until the opposite cross is confirmed, however long that takes: on
        // 2026-09-23 GBPUSD, EURUSD, AUDUSD and XAUUSD stayed BULLISH for 31-48 H1 bars while they
        // fell. An older lock gives way to the macro EMA trend. Keep the default equal to the
        // server's MACRO_LOCK_MAX_AGE_BARS, which ignores older locks at its own gate.
        [Parameter("Max Lock Age (macro bars, 0=off)", Group = "Macro TMS Trend Filter", DefaultValue = 24, MinValue = 0)]
        public int MaxMacroLockAgeBars { get; set; }

        [Parameter("Macro EMA Period (stale lock)", Group = "Macro TMS Trend Filter", DefaultValue = 50, MinValue = 2)]
        public int MacroEmaPeriod { get; set; }

        // Keep these equal to AiAgentBot's TMS settings. The server shares one cross-lock per
        // symbol and macro timeframe between both bots: a FlowRSI bot whose own lock is not yet
        // confirmed gates on the session bot's, which is only valid if both compute it alike.
        [Parameter("Macro RSI Period", Group = "Macro TMS Trend Filter", DefaultValue = 6, MinValue = 1)]
        public int MacroRsiPeriod { get; set; }

        [Parameter("Macro Red (Signal) Period", Group = "Macro TMS Trend Filter", DefaultValue = 6, MinValue = 1)]
        public int MacroRedPeriod { get; set; }

        [Parameter("Macro Stoch %K Period", Group = "Macro TMS Trend Filter", DefaultValue = 6, MinValue = 1)]
        public int MacroStochKPeriod { get; set; }

        [Parameter("Macro Stoch %D Period", Group = "Macro TMS Trend Filter", DefaultValue = 6, MinValue = 1)]
        public int MacroStochDPeriod { get; set; }

        [Parameter("Macro Stoch Slowing", Group = "Macro TMS Trend Filter", DefaultValue = 4, MinValue = 1)]
        public int MacroStochSlowing { get; set; }
        #endregion

        #region Daily Trend Filter (RE2)
        [Parameter("Daily Trend Filter", Group = "Daily Trend Filter (RE2)", DefaultValue = FlowRsiDailyTrendMode.Off)]
        public FlowRsiDailyTrendMode DailyTrendFilterMode { get; set; }

        [Parameter("Trend MA TimeFrame", Group = "Daily Trend Filter (RE2)", DefaultValue = "Daily")]
        public TimeFrame TrendMaTimeFrame { get; set; }

        [Parameter("Daily MA Type", Group = "Daily Trend Filter (RE2)", DefaultValue = FlowRsiDailyMaType.Ema)]
        public FlowRsiDailyMaType DailyMaType { get; set; }

        [Parameter("Daily MA Fast Length", Group = "Daily Trend Filter (RE2)", DefaultValue = 20, MinValue = 1, MaxValue = 400)]
        public int DailyMaFastLength { get; set; }

        [Parameter("Daily MA Slow Length", Group = "Daily Trend Filter (RE2)", DefaultValue = 20, MinValue = 1, MaxValue = 400)]
        public int DailyMaSlowLength { get; set; }

        [Parameter("Daily Trend Buffer (pips)", Group = "Daily Trend Filter (RE2)", DefaultValue = 0.0, MinValue = 0.0)]
        public double DailyTrendBufferPips { get; set; }
        #endregion

        #region Risk Management Engine
        [Parameter("Risk per Trade (% Equity)", Group = "Risk Management", DefaultValue = 0.5, MinValue = 0.01, MaxValue = 10.0, Step = 0.1)]
        public double RiskPercentage { get; set; }

        [Parameter("Max Dollar Risk Per Trade ($)", Group = "Risk Management", DefaultValue = 50.0, MinValue = 5.0)]
        public double MaxRiskPerTradeMoney { get; set; }

        // The broker minimum lot can risk a multiple of RiskPercentage while staying under the
        // dollar cap: US30 0.1 lot at 1387.6p risked 0.84% of equity against 0.5% (2026-09-24).
        [Parameter("Max Min-Lot Risk (x target, 0=off)", Group = "Risk Management", DefaultValue = 1.5, MinValue = 0, Step = 0.1)]
        public double MaxMinLotRiskMultiple { get; set; }
        [Parameter("Fixed Lots (0=dynamic)", Group = "Risk Management", DefaultValue = 0.0, MinValue = 0.0, Step = 0.01)]
        public double FixedLots { get; set; }

        [Parameter("Max Allowed Lots (0=unlimited)", Group = "Risk Management", DefaultValue = 0.0, MinValue = 0.0, Step = 0.01)]
        public double MaxAllowedLots { get; set; }


        [Parameter("Stop Loss Mode", Group = "Risk Management", DefaultValue = StopLossType.Technical_Swing)]
        public StopLossType SlMode { get; set; }

        [Parameter("Take Profit Mode", Group = "Risk Management", DefaultValue = TakeProfitType.Risk_Reward_Ratio)]
        public TakeProfitType TpMode { get; set; }

        [Parameter("ATR Period", Group = "Risk Management", DefaultValue = 14, MinValue = 5)]
        public int AtrPeriod { get; set; }

        [Parameter("ATR SL Multiplier", Group = "Risk Management", DefaultValue = 1.5, MinValue = 0.5)]
        public double AtrSlMultiplier { get; set; }

        [Parameter("ATR TP Multiplier", Group = "Risk Management", DefaultValue = 3.0, MinValue = 1.0)]
        public double AtrTpMultiplier { get; set; }

        [Parameter("Target Risk-to-Reward Ratio", Group = "Risk Management", DefaultValue = 1.5, MinValue = 1.0)]
        public double TargetRiskReward { get; set; }
        [Parameter("Min SL Floor (pips)", Group = "Risk Management", DefaultValue = 15.0, MinValue = 5.0)]
        public double MinSlFloorPips { get; set; }

        [Parameter("Fixed SL Distance (pips)", Group = "Risk Management", DefaultValue = 30.0, MinValue = 5.0)]
        public double FixedSlPips { get; set; }

        [Parameter("Fixed TP Distance (pips)", Group = "Risk Management", DefaultValue = 60.0, MinValue = 10.0)]
        public double FixedTpPips { get; set; }

        [Parameter("Max Allowed Spread (pips)", Group = "Risk Management", DefaultValue = 30.0, MinValue = 0.5)]
        public double MaxSpreadPips { get; set; }

        [Parameter("Max Positions Allowed", Group = "Risk Management", DefaultValue = 1, MinValue = 1, MaxValue = 5)]
        public int MaxPositionsAllowed { get; set; }

        [Parameter("Enable High-Watermark Circuit Breaker", Group = "Risk Management", DefaultValue = false)]
        public bool EnableHighWatermarkCut { get; set; }

        [Parameter("Max Daily Drawdown Threshold (%)", Group = "Risk Management", DefaultValue = 5.0, MinValue = 1.0)]
        public double HighWatermarkCutThreshold { get; set; }
        #endregion

        #region Position Protection (Anti-Drawdown & True Zero-Loss BE)
        [Parameter("Enable True Break-Even", Group = "Position Protection", DefaultValue = false)]
        public bool EnableBreakEven { get; set; }

        [Parameter("Break-Even Trigger Mode", Group = "Position Protection", DefaultValue = BreakEvenTriggerMode.Risk_Reward_Ratio)]
        public BreakEvenTriggerMode BeMode { get; set; }

[Parameter("Break-Even Trigger (R:R)", Group = "Position Protection", DefaultValue = 1.0, MinValue = 0.5)]
        public double BreakEvenTriggerRr { get; set; }

        [Parameter("Break-Even Trigger (pips)", Group = "Position Protection", DefaultValue = 20.0, MinValue = 5.0)]
        public double BreakEvenTriggerPips { get; set; }

        [Parameter("Min Break-Even Distance (pips)", Group = "Position Protection", DefaultValue = 10.0, MinValue = 1.0)]
        public double MinBreakEvenPips { get; set; }

        [Parameter("Zero-Loss Safety Buffer (pips)", Group = "Position Protection", DefaultValue = 0.5, MinValue = 0.1)]
        public double BreakEvenExtraPips { get; set; }

        [Parameter("Enable Gated Trailing Stop", Group = "Position Protection", DefaultValue = true)]
        public bool EnableTrailingStop { get; set; }

        // Must stay BELOW TargetRiskReward (1.5): with TpMode = Risk_Reward_Ratio the take
        // profit sits at that ratio, and lower still once the spread on the stop is paid, so
        // a trigger at the old 1.8 could never be reached before the trade closed at TP.
        [Parameter("Trailing Stop Trigger (R:R)", Group = "Position Protection", DefaultValue = 1.2, MinValue = 0.5)]
        public double TrailingStopTriggerRr { get; set; }

        [Parameter("Trailing Stop Distance (pips)", Group = "Position Protection", DefaultValue = 25.0, MinValue = 5.0)]
        public double TrailingStopDistancePips { get; set; }

        [Parameter("Enable Partial Close at TP1/BE", Group = "Position Protection", DefaultValue = true)]
        public bool EnablePartialClose { get; set; }

        [Parameter("Partial Close Ratio (0-1)", Group = "Position Protection", DefaultValue = 0.5, MinValue = 0.0, MaxValue = 1.0)]
        public double PartialCloseRatio { get; set; }

        [Parameter("Remove TP on Trailing (Let Runners Run)", Group = "Position Protection", DefaultValue = true)]
        public bool RemoveTpOnTrailing { get; set; }
        #endregion

        #region Gemini AI Agent Bridge
        [Parameter("Enable AI Gate Mode", Group = "AI Agent Integration", DefaultValue = true)]
        public bool UseAiGateMode { get; set; }

        // Fail-closed by default: when the AI hub is unreachable, in cooldown or erroring,
        // the gate is what it claims to be and no order is placed. Turn this on only to
        // deliberately run technical-only entries while the hub is down.
        [Parameter("Allow Technical Fallback On AI Failure", Group = "AI Agent Integration", DefaultValue = false)]
        public bool AllowTechnicalFallbackOnAiFailure { get; set; }

        [Parameter("Agent API URL", Group = "AI Agent Integration", DefaultValue = "http://127.0.0.1:8000/trade")]
        public string ApiUrl { get; set; }

        [Parameter("Telemetry Endpoint", Group = "AI Agent Integration", DefaultValue = "http://127.0.0.1:8000/api/tick")]
        public string AiTelemetryUrl { get; set; }

        [Parameter("Portfolio Report Endpoint", Group = "AI Agent Integration", DefaultValue = "http://127.0.0.1:8000/portfolio/report")]
        public string AiReportUrl { get; set; }

        // Dashboard commands (Close, Close & Stop, Pause) are polled from /api/cbot/commands.
        // 0 turns them off.
        [Parameter("Command Poll (ms, 0=off)", Group = "AI Agent Integration", DefaultValue = 2000, MinValue = 0)]
        public int CommandPollMs { get; set; }
        [Parameter("AI Minimum Confidence (%)", Group = "AI Agent Integration", DefaultValue = 75.0, MinValue = 50.0, MaxValue = 100.0)]
        public double AiConfidenceThreshold { get; set; }
        #endregion

        #region ForexFactory News Filter
        [Parameter("Enable News Filter", Group = "News Filter", DefaultValue = true)]
        public bool EnableNewsFilter { get; set; }

        [Parameter("Minutes Before News", Group = "News Filter", DefaultValue = 30, MinValue = 5)]
        public int MinsBeforeNews { get; set; }

        [Parameter("Minutes After News", Group = "News Filter", DefaultValue = 30, MinValue = 5)]
        public int MinsAfterNews { get; set; }

        [Parameter("Filter High Impact News", Group = "News Filter", DefaultValue = true)]
        public bool FilterHighImpact { get; set; }

        [Parameter("Filter Medium Impact News", Group = "News Filter", DefaultValue = false)]
        public bool FilterMediumImpact { get; set; }

        [Parameter("Target News Currencies (Empty = Auto)", Group = "News Filter", DefaultValue = "")]
        public string TargetNewsCurrencies { get; set; }
        #endregion

        #region Telegram Alerts
        [Parameter("Enable Telegram Alerts", Group = "Telegram Integration", DefaultValue = false)]
        public bool EnableTelegramAlerts { get; set; }

        [Parameter("Telegram Bot Token", Group = "Telegram Integration", DefaultValue = "")]
        public string TelegramBotToken { get; set; }

        [Parameter("Telegram Chat ID", Group = "Telegram Integration", DefaultValue = "")]
        public string TelegramChatId { get; set; }

        [Parameter("Send Chart Screenshot", Group = "Telegram Integration", DefaultValue = false)]
        public bool SendChartScreenshot { get; set; }

        [Parameter("Send AI ADJUST Alerts", Group = "Telegram Integration", DefaultValue = true)]
        public bool SendAiAdjustAlerts { get; set; }
        #endregion

        #endregion

        #region State Variables & Indicator References
        private readonly bool Unlimited_License = true; // CS0162 compliant
        private volatile bool _isStopped = false;
        private RelativeStrengthIndex _fastRsi;
        private RelativeStrengthIndex _slowRsi;
        private AverageTrueRange _atr;

        // Macro TMS Filter (Ported from AiAgentBot.cs)
        private Bars _macroBars;
        private ExponentialMovingAverage _macroEma;
        private TmsSignals _macroTmsCache;
        private DateTime _macroTmsCacheBucket = DateTime.MinValue;
        private string _lastConfirmedMacroBias;          // null until the first confirmed cross
        private DateTime _lastMacroFlipBarTime = DateTime.MinValue;
        private string _lastMacroCrossDir = "none";
        private DateTime _lastMacroCrossBarTime = DateTime.MinValue;
        private DateTime _lockedMacroCrossBarTime = DateTime.MinValue; // the cross behind the confirmed bias

        // Daily / HTF Trend Filter (RE2 port, closed HTF bars only)
        private Bars _dailyBars;
        private int _dailyCacheCount = -1;
        private DateTime _dailyCacheDay = DateTime.MinValue;
        private int _dailyCacheLastIdx = -1;
        private double? _dailyMaFast;
        private double? _dailyMaSlow;

        // uvicorn closes an idle keep-alive connection after 5 s, while .NET keeps it pooled for a
        // minute and can reuse it just as the server closes it: "Connection reset by peer" on
        // /trade and a lost position report on 2026-09-24. Retire idle connections first.
        private readonly HttpClient _httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(4) })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        // AI Agent Safety Guard (aligned with Asian Range Judas Sweep AI Bot reference pattern)
        private int _isAgentQuerying = 0;
        private int _consecutiveAiFailures = 0;
        private DateTime _aiCooldownUntil = DateTime.MinValue;

        private readonly HashSet<int> _breakevenApplied = new HashSet<int>();
        private readonly HashSet<int> _partialCloseApplied = new HashSet<int>();
        private readonly Dictionary<int, double> _initialSlDistances = new Dictionary<int, double>();
        // RestoreInitialSlDistances runs until the server has answered once. A restart while the
        // server was busy timed out the only attempt and left the position on the fallback R.
        private volatile bool _slRestoreDone;
        private int _slRestoreInFlight;
        private DateTime _nextSlRestoreAttempt = DateTime.MinValue;
        private const int SlRestoreRetrySeconds = 30;

        private double _highWatermarkEquity;
        private bool _circuitBreakerTriggered;
        private DateTime _lastCircuitBreakerResetDate = DateTime.MinValue;
        private DateTime _lastTickTelemetryTime = DateTime.MinValue;
        // When OnBarClosed last handled a bar, sent with every tick as the watchdog's bar
        // heartbeat (/trade is no signal: news, spread and the circuit breaker skip it).
        private DateTime _lastBarHandled = DateTime.MinValue;
        private DateTime _lastNewsFetchTime = DateTime.MinValue;
        private DateTime _nextAllowedDirectFetchTime = DateTime.MinValue;
        private readonly List<NewsEvent> _newsEvents = new List<NewsEvent>();

        private struct NewsEvent
        {
            public DateTime UtcTime;
            public string Currency;
            public string Impact;
            public string Title;
        }

        public class AgentDecision
        {
            public string request_id { get; set; }
            public string bot_id { get; set; }
            public string symbol { get; set; }
            public string timeframe { get; set; }
            public string action { get; set; } // BUY, SELL, HOLD, ADJUST, CLOSE_ALL
            public double? volume_lots { get; set; }
            public double? sl_pips { get; set; }
            public double? tp_pips { get; set; }
            public double? new_sl_price { get; set; }
            public double? new_tp_price { get; set; }
            public string reason { get; set; }
            public double confidence { get; set; }
        }

        public class StrategyData
        {
            public double tema1 { get; set; }
            public double tema2 { get; set; }
            public double rsi { get; set; }
            public double adx { get; set; }
            public double atr { get; set; }
            public double recent_high { get; set; }
            public double recent_low { get; set; }
            public string bias_direction { get; set; }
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

        public class TmsSignals
        {
            public string bias { get; set; } = "NEUTRAL";
            public int bars_since_cross { get; set; } = 0;
            public string cross_direction { get; set; } = "none";
            public double rsi { get; set; } = 50.0;
            public double tdi_red { get; set; } = 50.0;
            public string tdi_level { get; set; } = "neutral";
            // "cross_lock", or "ema" when the lock was stale (or not yet confirmed) and bias is the macro EMA trend.
            public string bias_source { get; set; } = "cross_lock";
        }

        public class MarketSnapshot
        {
            public string request_id { get; set; }
            public string bot_id { get; set; }
            public string symbol { get; set; }
            public string timeframe { get; set; }
            public string tms_timeframe { get; set; }
            public double ask { get; set; }
            public double bid { get; set; }
            public double current_bid { get; set; }
            public double current_ask { get; set; }
            public double spread_pips { get; set; }
            public double pip_size { get; set; }
            public double pip_value { get; set; }
            public int digits { get; set; }
            public string account_number { get; set; }
            public string account_type { get; set; }
            public string account_label { get; set; }
            public double account_balance { get; set; }
            public string account_currency { get; set; }
            public double account_equity { get; set; }
            public double account_margin { get; set; }
            public double fast_rsi { get; set; }
            public double slow_rsi { get; set; }
            public string rsi_cross_signal { get; set; } // Bullish_Cross, Bearish_Cross, None
            public bool in_fvg_zone { get; set; }
            public string fvg_type { get; set; }
            public bool is_discount { get; set; }
            public bool is_premium { get; set; }
            public bool liquidity_swept { get; set; }
            public string swept_liquidity_type { get; set; }
            public double technical_sl_price { get; set; }
            public double technical_tp_price { get; set; }
            public double technical_risk_reward { get; set; }
            public string candidate_action { get; set; }
            public StrategyData strategy { get; set; }
            public PositionInfo position { get; set; }
            public List<ActivePosition> active_positions { get; set; } = new List<ActivePosition>();
            public List<HistoricalTrade> recent_history { get; set; } = new List<HistoricalTrade>();
            public List<BarInfo> bars { get; set; } = new List<BarInfo>();
            public TmsSignals tms { get; set; }
        }

        public class ActivePositionInfo
        {
            public int id { get; set; }
            public string symbol { get; set; }
            public string trade_type { get; set; }
            public double volume { get; set; }
            public double volume_lots { get; set; }
            public double entry_price { get; set; }
            public double sl { get; set; }
            public double tp { get; set; }
            public double? stop_loss { get; set; }
            public double? take_profit { get; set; }
            public string entry_time { get; set; }
            public double net_profit { get; set; }
            public double pnl_pips { get; set; }
            public double duration_minutes { get; set; }
        }

        public class BarInfo
        {
            public string time { get; set; }
            public double open { get; set; }
            public double high { get; set; }
            public double low { get; set; }
            public double close { get; set; }
            public double volume { get; set; }
        }
        #endregion

        #region cTrader Lifecycle
        // Deposit currency ("JPY", "USD"), read once on the cBot thread and sent with every
        // account report so the dashboard shows money in the account's own currency.
        private string _accountCurrency;

        protected override void OnStart()
        {
            _accountCurrency = Account.Asset?.Name;
            Print($"[FlowRSI] Initializing cBot '{BotId}' on {SymbolName} ({TimeFrame})");

            try
            {
                if (Unlimited_License)
                {
                    Print($"[FlowRSI] Commercial Unlimited License verified for Account #{Account.Number}.");
                }

                // 1. Initialize Indicators
                _fastRsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, FastRsiPeriod);
                _slowRsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, SlowRsiPeriod);
                _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Simple);

                if (EnableMacroTmsFilter)
                {
                    _macroBars = MarketData.GetBars(MacroTimeFrame);
                    _macroEma = Indicators.ExponentialMovingAverage(_macroBars.ClosePrices, MacroEmaPeriod);
                    Print($"[FlowRSI] Initialized Macro TMS on {MacroTimeFrame} for Symbol {SymbolName}.");
                }

                if (DailyTrendFilterMode != FlowRsiDailyTrendMode.Off)
                {
                    _dailyBars = MarketData.GetBars(TrendMaTimeFrame);
                    Print($"[FlowRSI] Initialized Daily Trend Filter: {DailyTrendFilterMode} on {TrendMaTimeFrame} ({DailyMaType} {DailyMaFastLength}/{DailyMaSlowLength}, buf={DailyTrendBufferPips:F1}p)");
                }

                // 2. Initialize Equity High-Watermark
                _highWatermarkEquity = Account.Equity;
                RestoreBotState();

                // 3. Initialize News Filter
                if (EnableNewsFilter && RunningMode == RunningMode.RealTime)
                {
                    Task.Run(FetchForexFactoryNewsAsync);
                }

                // 4. Register Position Events for Centralized Telegram & Portfolio Tracking
                Positions.Closed += OnPositionClosed;
                Positions.Opened += OnPositionOpened;
                StartCommandPoll();

                // Account equity must keep reporting when the chart has no ticks: a manual
                // crypto position moves Account.Equity while the FX session is closed, and the
                // dashboard's equity KPI reads it from this telemetry stream. Timer fires
                // independently of market data (same pattern as SnakeBot's heartbeat).
                if (RunningMode == RunningMode.RealTime)
                    Timer.Start(TimeSpan.FromSeconds(10));

                // Sync manual positions already open on the account at startup
                SyncManualPositionsOnStart();

                // 5. Test Notification
                if (EnableTelegramAlerts && RunningMode == RunningMode.RealTime)
                {
                    _ = SendTelegramMessageAsync($"🚀 <b>[FlowRSI cBot Started]</b>\nSymbol: <b>{SymbolName}</b>\nTimeFrame: <b>{TimeFrame}</b>\nEquity: <b>${Account.Equity:F2}</b>\nAI Gate Mode: <b>{UseAiGateMode}</b>");
                }

                Print($"[FlowRSI] Initialized Successfully! FastRSI({FastRsiPeriod}), SlowRSI({SlowRsiPeriod}), SMC Filter: {EnableSmcFilter}");

                // 6. Recover initial SL distances for positions that survived the restart
                RestoreInitialSlDistancesIfDue();

                // 7. Dispatch initial boot snapshot to AI Server
                if (UseAiGateMode && RunningMode == RunningMode.RealTime)
                {
                    var activePositions = GetBotPositions();
                    bool hasOpenPos = activePositions.Count > 0;

                    // Only dispatch when a position is already open: that path sends a
                    // MANAGE_ONLY snapshot and cannot enter. While flat, EvaluateStrategySignals
                    // would build an ENTRY candidate from the bar still FORMING at start-up
                    // (index = Count-1 is only the closed bar inside OnBarClosed), so a mid-bar
                    // cross that reverses by the close could be confirmed into a real trade on
                    // every restart. Entry evaluation resumes at the next bar close.
                    if (hasOpenPos)
                    {
                        EvaluateStrategySignals(hasOpenPos);
                    }
                    else
                    {
                        Print("[FlowRSI] Boot snapshot skipped: flat at start-up and the current bar is still forming. Entry evaluation resumes at the next bar close.");
                    }
                }
            }
            catch (Exception ex)
            {
                Print($"[FlowRSI Error on OnStart] {ex.Message}");
            }
        }

        protected override void OnTick()
        {
            try
            {
                // Manage Open Positions on every tick (Breakeven & Gated Trailing Stop)
                ManageExits();

                // High-Watermark Drawdown Circuit Breaker check
                CheckCircuitBreaker();

                // Stream Live Tick Telemetry to Web Hub. The throttle lives inside
                // SendLiveTickTelemetry so the forced calls share one clock: stamping it here as
                // well meant every periodic send measured its own fresh timestamp, read ~0 s
                // against the 10 s interval and returned. Nothing but an open/close/modify ever
                // reached the server, so the dashboard's P&L cell fell back to the bar snapshot.
                SendLiveTickTelemetry();
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[OnTick Error] {ex.Message}");
            }
        }

        protected override void OnTimer()
        {
            if (RunningMode != RunningMode.RealTime) return;
            SendLiveTickTelemetry(force: true);
        }

        protected override void OnBarClosed()
        {
            try
            {
                // Check if news window active
                if (IsNewsSuspensionActive(out string newsReason))
                {
                    if (ShowLogs) Print($"[FlowRSI] Market entry suspended due to High-Impact News event window: {newsReason}");
                    MarkBarHandled();
                    return;
                }

                // Check Circuit Breaker
                if (_circuitBreakerTriggered)
                {
                    if (ShowLogs) Print("[FlowRSI] Circuit breaker active. Entries blocked.");
                    MarkBarHandled();
                    return;
                }

                // Check active bot positions
                var activePositions = GetBotPositions();
                bool hasOpenPos = activePositions.Count > 0;

                // Max Spread Check
                double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
                if (spreadPips > MaxSpreadPips)
                {
                    if (ShowLogs) Print($"[FlowRSI] Spread {spreadPips:F1} pips exceeds max allowed {MaxSpreadPips:F1} pips.");
                    MarkBarHandled();
                    return;
                }

                // Evaluate SMC Market Structure & Nested RSI Crossing (coordinates single-flight AI snapshot)
                EvaluateStrategySignals(hasOpenPos);
                MarkBarHandled();
            }
            catch (Exception ex)
            {
                Print($"[OnBarClosed Error] {ex.Message}");
            }
        }

        /// <summary>Index of the bar that has just closed. Inside OnBarClosed that is normally the
        /// last bar, but on 2026-09-23 the first call after a restart saw the bar that had just
        /// opened there instead (17:45 close: 17:45 on 14 of 15 bots). A bar whose full span has
        /// not yet elapsed on the server clock is still forming, so the closed one is the bar
        /// before it.</summary>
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

        private void MarkBarHandled()
        {
            // Server.Time, not the last bar's open time: inside OnBarClosed that is sometimes the
            // bar that just opened, so the open time repeated across two bars (2026-09-23).
            _lastBarHandled = Server.Time;
        }

        protected override void OnStop()
        {
            _isStopped = true;
            StopCommandPoll();
            Positions.Closed -= OnPositionClosed;
            Positions.Opened -= OnPositionOpened;
            Print($"[FlowRSI] cBot stopped on {SymbolName}.");
            _httpClient?.Dispose();
        }
        #endregion

        #region SMC / ICT Structure & Nested RSI Signal Analysis
        private void EvaluateStrategySignals(bool hasOpenPos)
        {
            // The bar that closed: the last bar is sometimes already the next one (ClosedBarIndex).
            int index = ClosedBarIndex();
            if (index < 20) return;

            double fastRsiCurr = _fastRsi.Result[index];
            double slowRsiCurr = _slowRsi.Result[index];

            int lookback = Math.Max(1, RsiCrossLookbackBars);
            int startBar = Math.Max(1, index - lookback + 1);

            // 1. Nested RSI Crossing Detection over lookback window
            bool bullishRsiCross = false;
            bool bearishRsiCross = false;

            for (int k = startBar; k <= index; k++)
            {
                double fPrev = _fastRsi.Result[k - 1];
                double fCurr = _fastRsi.Result[k];
                double sPrev = _slowRsi.Result[k - 1];
                double sCurr = _slowRsi.Result[k];

                // Bullish Golden Cross: Fast crossed Slow from oversold/rebound zone (Slow RSI in [RsiBullishCrossMin, RsiBullishCrossMax])
                if (fPrev <= sPrev && fCurr > sCurr && sCurr >= RsiBullishCrossMin && sCurr <= RsiBullishCrossMax)
                {
                    bullishRsiCross = true;
                }

                // Bearish Death Cross: Fast crossed Slow from overbought/exhaustion zone (Slow RSI in [RsiBearishCrossMin, RsiBearishCrossMax])
                if (fPrev >= sPrev && fCurr < sCurr && sCurr >= RsiBearishCrossMin && sCurr <= RsiBearishCrossMax)
                {
                    bearishRsiCross = true;
                }
            }

            // Confirm momentum direction on current bar
            if (bullishRsiCross && fastRsiCurr <= slowRsiCurr) bullishRsiCross = false;
            if (bearishRsiCross && fastRsiCurr >= slowRsiCurr) bearishRsiCross = false;

            string rsiCrossSignal = bullishRsiCross ? "Bullish_Cross" : (bearishRsiCross ? "Bearish_Cross" : "None");

            // 2. SMC Structural Analysis: Swing High / Low (Fractals)
            double recentSwingHigh = GetRecentSwingHigh(index, SwingLookback);
            double recentSwingLow = GetRecentSwingLow(index, SwingLookback);
            double range = recentSwingHigh - recentSwingLow;
            double currentClose = Bars.ClosePrices[index];

            bool isDiscount = range > 0 && currentClose <= (recentSwingLow + range * EquilibriumThreshold);
            bool isPremium = range > 0 && currentClose >= (recentSwingLow + range * (1.0 - EquilibriumThreshold));

            // 3. FVG Imbalance Detection (3-candle pattern: Bar i-2 vs Bar i)
            bool inBullishFvg = false;
            bool inBearishFvg = false;
            if (EnableFvgDetection)
            {
                // Bullish FVG: Bar i-2 High < Bar i Low
                double fvgGapBull = Bars.LowPrices[index] - Bars.HighPrices[index - 2];
                if (fvgGapBull >= (FvgMinPips * Symbol.PipSize) && currentClose >= Bars.HighPrices[index - 2])
                    inBullishFvg = true;

                // Bearish FVG: Bar i-2 Low > Bar i High
                double fvgGapBear = Bars.LowPrices[index - 2] - Bars.HighPrices[index];
                if (fvgGapBear >= (FvgMinPips * Symbol.PipSize) && currentClose <= Bars.LowPrices[index - 2])
                    inBearishFvg = true;
            }

            // 4. Liquidity Sweep Detection across lookback window
            bool sweptSsl = false; // Swept Sell-Side Liquidity (below swing low and closed back above)
            bool sweptBsl = false; // Swept Buy-Side Liquidity (above swing high and closed back below)
            if (EnableLiquiditySweepFilter)
            {
                for (int k = startBar; k <= index; k++)
                {
                    if (Bars.LowPrices[k] < recentSwingLow && Bars.ClosePrices[k] > recentSwingLow)
                        sweptSsl = true;

                    if (Bars.HighPrices[k] > recentSwingHigh && Bars.ClosePrices[k] < recentSwingHigh)
                        sweptBsl = true;
                }
            }

            // 5. Synthesize Technical Candidate Entry
            bool buyCandidate = bullishRsiCross;
            bool sellCandidate = bearishRsiCross;

            if (EnableSmcFilter)
            {
                buyCandidate = buyCandidate && (isDiscount || inBullishFvg || sweptSsl);
                sellCandidate = sellCandidate && (isPremium || inBearishFvg || sweptBsl);
            }

            // 4.5. Macro TMS Cross-Lock Directional Filter (H1 Trend is King)
            TmsSignals macroTms = null;
            if (EnableMacroTmsFilter)
            {
                macroTms = CalculateMacroTmsSignals();
                if (macroTms != null && macroTms.bias != "NEUTRAL")
                {
                    if (buyCandidate && macroTms.bias == "BEARISH")
                    {
                        if (ShowLogs) Print($"[TMS Filter] BUY candidate cancelled: Macro ({MacroTimeFrame}) bias is BEARISH (source={macroTms.bias_source}, lock age={macroTms.bars_since_cross} bars). Counter-trend entry blocked.");
                        buyCandidate = false;
                    }
                    if (sellCandidate && macroTms.bias == "BULLISH")
                    {
                        if (ShowLogs) Print($"[TMS Filter] SELL candidate cancelled: Macro ({MacroTimeFrame}) bias is BULLISH (source={macroTms.bias_source}, lock age={macroTms.bars_since_cross} bars). Counter-trend entry blocked.");
                        sellCandidate = false;
                    }
                }
            }

            if (DailyTrendFilterMode != FlowRsiDailyTrendMode.Off)
            {
                RefreshDailyTrendContext(Server.Time.Date, Bars.OpenTimes[index] + BarSpan());
                double buf = DailyTrendBufferPips * Symbol.PipSize;
                bool dailyUp = false;
                bool dailyDown = false;
                if (DailyTrendFilterMode == FlowRsiDailyTrendMode.PriceVsMa)
                {
                    if (_dailyMaFast.HasValue)
                    {
                        dailyUp = currentClose > _dailyMaFast.Value + buf;
                        dailyDown = currentClose < _dailyMaFast.Value - buf;
                    }
                }
                else if (DailyTrendFilterMode == FlowRsiDailyTrendMode.MaCross)
                {
                    if (_dailyMaFast.HasValue && _dailyMaSlow.HasValue)
                    {
                        dailyUp = _dailyMaFast.Value > _dailyMaSlow.Value + buf;
                        dailyDown = _dailyMaFast.Value < _dailyMaSlow.Value - buf;
                    }
                }
                if (buyCandidate && !dailyUp)
                {
                    if (ShowLogs) Print($"[Daily Filter] BUY cancelled ({DailyTrendFilterMode}): close={currentClose:F5}, fast={_dailyMaFast:F5}, slow={_dailyMaSlow:F5}");
                    buyCandidate = false;
                }
                if (sellCandidate && !dailyDown)
                {
                    if (ShowLogs) Print($"[Daily Filter] SELL cancelled ({DailyTrendFilterMode}): close={currentClose:F5}, fast={_dailyMaFast:F5}, slow={_dailyMaSlow:F5}");
                    sellCandidate = false;
                }
            }

            string candidateAction = "NONE";
            string signalReason = "None";
            double currentAtr = _atr.Result[index];
            double technicalSL = 0.0;
            double technicalTP = 0.0;
            double calculatedRr = TargetRiskReward;

            if (buyCandidate || sellCandidate)
            {
                candidateAction = buyCandidate ? "BUY" : "SELL";
                string tmsTag = macroTms != null ? $", TMS:{macroTms.bias}({macroTms.bias_source},{macroTms.bars_since_cross}b)" : "";
                string dailyTag = DailyTrendFilterMode != FlowRsiDailyTrendMode.Off
                    ? $", Daily:{DailyTrendFilterMode}({TrendMaTimeFrame.Name} {DailyMaType}{DailyMaFastLength}{(DailyTrendFilterMode == FlowRsiDailyTrendMode.MaCross ? "/" + DailyMaSlowLength : "")})"
                    : "";
                signalReason = $"NestedRSI-SMC ({rsiCrossSignal}, FVG:{(inBullishFvg || inBearishFvg)}, Sweep:{(sweptSsl || sweptBsl)}, Disc:{isDiscount}/Prem:{isPremium}{tmsTag}{dailyTag})";

                // 6. Calculate Technical SL and TP targets
                double effectiveMinSl = MinSlFloorPips > 0 ? MinSlFloorPips : 15.0;

                // Enforce ATR-based breathing room: at least 1.0 * ATR
                double atrInPips = currentAtr / Symbol.PipSize;
                effectiveMinSl = Math.Max(effectiveMinSl, atrInPips * 1.0);

                if (buyCandidate)
                {
                    double structuralSl = (recentSwingLow > 0 && recentSwingLow < Symbol.Bid) 
                        ? (recentSwingLow - 0.5 * currentAtr) 
                        : (Symbol.Bid - AtrSlMultiplier * currentAtr);

                    if (SlMode == StopLossType.ATR_Multiplier)
                        technicalSL = Symbol.Bid - AtrSlMultiplier * currentAtr;
                    else if (SlMode == StopLossType.Fixed_Pips)
                        technicalSL = Symbol.Bid - FixedSlPips * Symbol.PipSize;
                    else
                        technicalSL = structuralSl;

                    // Enforce calibrated minimum SL breathing room
                    double slDistance = Symbol.Bid - technicalSL;
                    if ((slDistance / Symbol.PipSize) < effectiveMinSl)
                    {
                        technicalSL = Symbol.Bid - (effectiveMinSl * Symbol.PipSize);
                        slDistance = Symbol.Bid - technicalSL;
                    }

                    double tpDistance = slDistance * TargetRiskReward;
                    technicalTP = Symbol.Ask + tpDistance;

                    // Technical liquidity mode can extend TP further, but NEVER compress it below target RR
                    if (TpMode == TakeProfitType.Technical_Liquidity && recentSwingHigh > Symbol.Ask)
                    {
                        double liquidityTpDistance = recentSwingHigh - Symbol.Ask;
                        if (liquidityTpDistance >= tpDistance)
                            technicalTP = recentSwingHigh;
                    }
                }
                else
                {
                    double structuralSl = (recentSwingHigh > 0 && recentSwingHigh > Symbol.Ask)
                        ? (recentSwingHigh + 0.5 * currentAtr)
                        : (Symbol.Ask + AtrSlMultiplier * currentAtr);

                    if (SlMode == StopLossType.ATR_Multiplier)
                        technicalSL = Symbol.Ask + AtrSlMultiplier * currentAtr;
                    else if (SlMode == StopLossType.Fixed_Pips)
                        technicalSL = Symbol.Ask + FixedSlPips * Symbol.PipSize;
                    else
                        technicalSL = structuralSl;

                    // Enforce calibrated minimum SL breathing room
                    double slDistance = technicalSL - Symbol.Ask;
                    if ((slDistance / Symbol.PipSize) < effectiveMinSl)
                    {
                        technicalSL = Symbol.Ask + (effectiveMinSl * Symbol.PipSize);
                        slDistance = technicalSL - Symbol.Ask;
                    }

                    double tpDistance = slDistance * TargetRiskReward;
                    technicalTP = Symbol.Bid - tpDistance;

                    // Technical liquidity mode can extend TP further, but NEVER compress it below target RR
                    if (TpMode == TakeProfitType.Technical_Liquidity && recentSwingLow > 0 && recentSwingLow < Symbol.Bid)
                    {
                        double liquidityTpDistance = Symbol.Bid - recentSwingLow;
                        if (liquidityTpDistance >= tpDistance)
                            technicalTP = recentSwingLow;
                    }
                }
                double riskDistPips = Math.Abs(Symbol.Bid - technicalSL) / Symbol.PipSize;
                double rewardDistPips = Math.Abs(technicalTP - Symbol.Bid) / Symbol.PipSize;
                calculatedRr = riskDistPips > 0 ? (rewardDistPips / riskDistPips) : TargetRiskReward;
            }

            // 7. Single-Flight Coordinated AI Snapshot Dispatch (Judas Pattern)
            bool shouldCallAi = (UseAiGateMode && RunningMode == RunningMode.RealTime);

            if (shouldCallAi)
            {
                string contextDir = hasOpenPos ? "MANAGE_ONLY" : candidateAction;
                _ = SendStateToAgentAsync(contextDir, technicalSL, technicalTP, signalReason, rsiCrossSignal, inBullishFvg || inBearishFvg, inBullishFvg ? "Bullish_FVG" : (inBearishFvg ? "Bearish_FVG" : "None"), isDiscount, isPremium, sweptSsl || sweptBsl, sweptSsl ? "SSL_Swept" : (sweptBsl ? "BSL_Swept" : "None"), calculatedRr);
            }
            else if (!UseAiGateMode && !hasOpenPos && (candidateAction == "BUY" || candidateAction == "SELL"))
            {
                // Direct Technical Execution (Backtesting or standalone mode)
                ExecuteTechnicalOrder(candidateAction, technicalSL, technicalTP, signalReason);
            }
        }

        private double GetRecentSwingHigh(int currentIndex, int lookback)
        {
            double maxHigh = 0.0;
            int start = Math.Max(0, currentIndex - lookback * 3);
            for (int i = start; i < currentIndex; i++)
            {
                if (Bars.HighPrices[i] > maxHigh)
                    maxHigh = Bars.HighPrices[i];
            }
            return maxHigh;
        }

        private double GetRecentSwingLow(int currentIndex, int lookback)
        {
            double minLow = double.MaxValue;
            int start = Math.Max(0, currentIndex - lookback * 3);
            for (int i = start; i < currentIndex; i++)
            {
                if (Bars.LowPrices[i] < minLow)
                    minLow = Bars.LowPrices[i];
            }
            return minLow == double.MaxValue ? 0.0 : minLow;
        }

        private TmsSignals CalculateMacroTmsSignals()
        {
            if (_macroBars == null || _macroBars.Count < MacroRsiPeriod + MacroRedPeriod + 35)
            {
                return new TmsSignals { bias = "NEUTRAL", tdi_level = "neutral" };
            }

            int count = _macroBars.Count;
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
            int rsiPeriod = MacroRsiPeriod;
            int redPeriod = MacroRedPeriod;
            int stochKPeriod = MacroStochKPeriod;
            int stochDPeriod = MacroStochDPeriod;
            int stochSlowing = MacroStochSlowing;

            double[] rsi = new double[lookback];
            double avgGain = 0, avgLoss = 0;
            for (int k = 0; k < lookback; k++)
            {
                if (k == 0) { rsi[k] = 50; continue; }
                double delta = haClose[k] - haClose[k - 1];
                double gain = Math.Max(delta, 0);
                double loss = Math.Max(-delta, 0);

                if (k <= rsiPeriod)
                {
                    avgGain += gain;
                    avgLoss += loss;
                    if (k == rsiPeriod)
                    {
                        avgGain /= rsiPeriod;
                        avgLoss /= rsiPeriod;
                        rsi[k] = avgLoss == 0 ? 100 : 100 - (100 / (1 + avgGain / avgLoss));
                    }
                    else
                    {
                        rsi[k] = 50;
                    }
                }
                else
                {
                    avgGain = (avgGain * (rsiPeriod - 1) + gain) / rsiPeriod;
                    avgLoss = (avgLoss * (rsiPeriod - 1) + loss) / rsiPeriod;
                    rsi[k] = avgLoss == 0 ? 100 : 100 - (100 / (1 + avgGain / avgLoss));
                }
            }

            // 3. Calculate TDI Red Line (SMA of RSI over redPeriod)
            double[] red = new double[lookback];
            for (int k = 0; k < lookback; k++)
            {
                if (k < redPeriod)
                {
                    red[k] = rsi[k];
                }
                else
                {
                    double sum = 0;
                    for (int j = k - redPeriod + 1; j <= k; j++) sum += rsi[j];
                    red[k] = sum / redPeriod;
                }
            }

            // 4. Calculate Stochastic on Macro Bars
            double[] stochK = new double[lookback];
            double[] stochD = new double[lookback];
            double[] rawK = new double[lookback];

            for (int k = 0; k < lookback; k++)
            {
                double lowest = double.MaxValue, highest = double.MinValue;
                for (int j = k - stochKPeriod + 1; j <= k; j++)
                {
                    if (j < 0) continue;
                    if (haLow[j] < lowest) lowest = haLow[j];
                    if (haHigh[j] > highest) highest = haHigh[j];
                }
                rawK[k] = highest > lowest ? 100 * (haClose[k] - lowest) / (highest - lowest) : 50;

                if (k >= stochSlowing - 1)
                {
                    double sum = 0;
                    for (int j = k - stochSlowing + 1; j <= k; j++) sum += rawK[j];
                    stochK[k] = sum / stochSlowing;
                }
                else stochK[k] = 50;

                if (k >= stochSlowing + stochDPeriod - 2)
                {
                    double sum = 0;
                    for (int j = k - stochDPeriod + 1; j <= k; j++) sum += stochK[j];
                    stochD[k] = sum / stochDPeriod;
                }
                else stochD[k] = 50;
            }

            // Use the last CLOSED H1 bar only (the final element is the forming bar).
            int last = lookback - 2;
            int prev = lookback - 3;
            if (prev < 1)
            {
                return new TmsSignals { bias = "NEUTRAL", tdi_level = "neutral" };
            }

            double g = rsi[last];
            double r = red[last];

            DateTime closedMacroTime = _macroBars[count - 2].OpenTime;

            // ---- Cross-lock bias (dnse-kash port) ----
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

            string candidateBias = _lastMacroCrossDir == "up" ? "BULLISH"
                                 : _lastMacroCrossDir == "down" ? "BEARISH"
                                 : "NEUTRAL";

            // ---- Bias hysteresis: no directional flip without separation + lockout ----
            string bias;
            bool separationOk = Math.Abs(g - r) >= MinTdiFlipSeparation;
            bool lockoutOk = _lastMacroFlipBarTime == DateTime.MinValue
                             || MacroBarsSince(_lastMacroFlipBarTime) >= MinBarsBetweenFlips;

            if (candidateBias == "NEUTRAL")
            {
                bias = _lastConfirmedMacroBias ?? "NEUTRAL";
            }
            else if (candidateBias == _lastConfirmedMacroBias)
            {
                bias = candidateBias;
                _lockedMacroCrossBarTime = _lastMacroCrossBarTime;
            }
            else if (_lastConfirmedMacroBias == null || (separationOk && lockoutOk))
            {
                bias = candidateBias;
                _lastConfirmedMacroBias = candidateBias;
                _lastMacroFlipBarTime = closedMacroTime;
                _lockedMacroCrossBarTime = _lastMacroCrossBarTime;
            }
            else
            {
                bias = _lastConfirmedMacroBias; // premature flip ignored
            }

            // Describe the cross behind the bias actually held, not a newer one whose flip was
            // just ignored, so bias, cross_direction and bars_since_cross always agree.
            string macroCrossDir = bias == "BULLISH" ? "up" : bias == "BEARISH" ? "down" : "none";
            int macroBarsSinceCross = _lockedMacroCrossBarTime != DateTime.MinValue
                ? MacroBarsSince(_lockedMacroCrossBarTime)
                : 999;

            // A lock older than MaxMacroLockAgeBars, or none confirmed yet, says nothing about the
            // trend now: the macro EMA does. The hysteresis state above keeps tracking the lock.
            string biasSource = "cross_lock";
            if (bias == "NEUTRAL" || (MaxMacroLockAgeBars > 0 && macroBarsSinceCross > MaxMacroLockAgeBars))
            {
                bias = MacroEmaBias(count - 2);
                biasSource = "ema";
            }

            string tdiLevel = "neutral";
            if (g < 32) tdiLevel = "oversold";
            else if (g > 68) tdiLevel = "overbought";

            _macroTmsCache = new TmsSignals
            {
                bias = bias,
                bars_since_cross = macroBarsSinceCross,
                cross_direction = macroCrossDir,
                rsi = Math.Round(g, 2),
                tdi_red = Math.Round(r, 2),
                tdi_level = tdiLevel,
                bias_source = biasSource
            };
            SaveBotState(now: true);   // written only when the bias lock (or breaker) changed
            _macroTmsCacheBucket = bucket;

            return _macroTmsCache;
        }

        // Closed macro bars from the bar opened at barTime up to the last closed one. Counted on
        // the series rather than in hours: TotalHours only equals a bar count on H1, and even
        // there it counts every weekend gap as bars.
        private int MacroBarsSince(DateTime barTime)
        {
            int idx = _macroBars.OpenTimes.GetIndexByExactTime(barTime);
            return idx < 0 ? 999 : Math.Max(0, (_macroBars.Count - 2) - idx);
        }

        private const int MacroEmaSlopeBars = 3;

        // Trend of the macro bar at idx: its close beyond the EMA, and the EMA sloping the same
        // way over MacroEmaSlopeBars bars. NEUTRAL when they disagree or the EMA is not ready.
        private string MacroEmaBias(int idx)
        {
            if (_macroEma == null || idx - MacroEmaSlopeBars < 0) return "NEUTRAL";
            double ema = _macroEma.Result[idx];
            double emaBefore = _macroEma.Result[idx - MacroEmaSlopeBars];
            double close = _macroBars.ClosePrices[idx];
            if (double.IsNaN(ema) || double.IsNaN(emaBefore)) return "NEUTRAL";
            if (close > ema && ema > emaBefore) return "BULLISH";
            if (close < ema && ema < emaBefore) return "BEARISH";
            return "NEUTRAL";
        }

        private void RefreshDailyTrendContext(DateTime currentDayUtc, DateTime h1BarCloseUtc)
        {
            var bars = _dailyBars ?? MarketData.GetBars(TrendMaTimeFrame);
            _dailyBars = bars;
            if (bars == null || bars.Count < 2)
            {
                _dailyMaFast = null;
                _dailyMaSlow = null;
                return;
            }

            if (TrendMaTimeFrame == TimeFrame.Daily)
            {
                if (_dailyCacheCount == bars.Count && _dailyCacheDay == currentDayUtc)
                    return;

                var closes = new List<double>();
                for (int i = bars.Count - 2; i >= 0; i--)      // skip the forming bar
                {
                    DateTime t = bars.OpenTimes[i];
                    if (currentDayUtc != DateTime.MinValue && t.Date >= currentDayUtc) continue;
                    closes.Add(bars.ClosePrices[i]);
                }
                closes.Reverse();

                _dailyMaFast = ComputeDailyMa(closes, DailyMaFastLength);
                _dailyMaSlow = ComputeDailyMa(closes, DailyMaSlowLength);
                _dailyCacheCount = bars.Count;
                _dailyCacheDay = currentDayUtc;
                return;
            }

            TimeSpan htfSpan = TrendMaTimeFrame == TimeFrame.Hour4
                ? TimeSpan.FromHours(4)
                : InferBarSpan(bars);

            int lastClosedIdx = -1;
            for (int i = bars.Count - 1; i >= 0; i--)
            {
                if (bars.OpenTimes[i] + htfSpan <= h1BarCloseUtc)
                {
                    lastClosedIdx = i;
                    break;
                }
            }
            if (lastClosedIdx < 0)
            {
                _dailyMaFast = null;
                _dailyMaSlow = null;
                return;
            }
            if (_dailyCacheCount == bars.Count && _dailyCacheLastIdx == lastClosedIdx)
                return;

            int start = Math.Max(0, lastClosedIdx - 399);
            var htfCloses = new List<double>(lastClosedIdx - start + 1);
            for (int i = start; i <= lastClosedIdx; i++)
                htfCloses.Add(bars.ClosePrices[i]);

            _dailyMaFast = ComputeDailyMa(htfCloses, DailyMaFastLength);
            _dailyMaSlow = ComputeDailyMa(htfCloses, DailyMaSlowLength);
            _dailyCacheCount = bars.Count;
            _dailyCacheLastIdx = lastClosedIdx;
        }

        private TimeSpan InferBarSpan(Bars bars)
        {
            var span = TimeSpan.MaxValue;
            for (int i = Math.Max(1, bars.Count - 50); i < bars.Count; i++)
            {
                var gap = bars.OpenTimes[i] - bars.OpenTimes[i - 1];
                if (gap > TimeSpan.Zero && gap < span) span = gap;
            }
            return span == TimeSpan.MaxValue ? TimeSpan.FromHours(4) : span;
        }

        private double? ComputeDailyMa(List<double> values, int length)
        {
            if (values == null || length < 1 || values.Count < length) return null;
            switch (DailyMaType)
            {
                case FlowRsiDailyMaType.Sma:
                {
                    double sum = 0.0;
                    for (int i = values.Count - length; i < values.Count; i++) sum += values[i];
                    return sum / length;
                }
                case FlowRsiDailyMaType.Wma:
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
                    ema /= length;                                   // Pine seeds the EMA with the SMA
                    for (int i = length; i < values.Count; i++)
                        ema = (values[i] - ema) * alpha + ema;
                    return ema;
                }
            }
        }
        #endregion

        #region AI Agent Communication & Decision Execution (Judas Architecture)
        private async Task SendStateToAgentAsync(
            string allowedDirection,
            double technicalSL,
            double technicalTP,
            string signalReason,
            string rsiCrossSignal,
            bool inFvgZone,
            string fvgType,
            bool isDiscount,
            bool isPremium,
            bool liquiditySwept,
            string sweptLiquidityType,
            double technicalRr)
        {
            if (RunningMode != RunningMode.RealTime) return;
            if (Interlocked.CompareExchange(ref _isAgentQuerying, 1, 0) != 0)
            {
                if (ShowLogs) Print("[AI Agent] Previous evaluation still in-flight. Skipping overlapping AI query this bar.");
                return;
            }

            try
            {
                // Check Safety Guard Cooldown
                if (DateTime.UtcNow < _aiCooldownUntil)
                {
                    BeginInvokeOnMainThread(() =>
                    {
                        if (ShowLogs) Print($"[AI Agent Safety Guard] Cooldown active until {_aiCooldownUntil:HH:mm:ss} UTC. Direct AI query skipped.");
                        if (allowedDirection == "BUY" || allowedDirection == "SELL")
                        {
                            if (AllowTechnicalFallbackOnAiFailure)
                            {
                                Print($"[AI Gate Fallback] ⚠️ Technical fallback ENABLED - entering {allowedDirection} with NO AI approval (cooldown active).");
                                ExecuteTechnicalOrder(allowedDirection, technicalSL, technicalTP, signalReason);
                            }
                            else
                            {
                                Print($"[AI Gate Fail-Closed] {allowedDirection} candidate skipped: AI cooldown active until {_aiCooldownUntil:HH:mm:ss} UTC.");
                            }
                        }
                    });
                    return;
                }

                // ── 1. Synchronously pre-capture all cTrader COM/API objects on Main Thread ──
                // The bar that closed: inside OnBarClosed the last bar is sometimes already the next
                // one, a single tick old (ClosedBarIndex). Describe the bar the signal was taken on.
                int index = ClosedBarIndex();
                int maxBars = Math.Min(35, index + 1);
                var barList = new List<BarInfo>();
                for (int i = 0; i < maxBars; i++)
                {
                    int idx = index - i;
                    barList.Add(new BarInfo
                    {
                        time = Bars.OpenTimes[idx].ToString("o"),
                        open = Bars.OpenPrices[idx],
                        high = Bars.HighPrices[idx],
                        low = Bars.LowPrices[idx],
                        close = Bars.ClosePrices[idx],
                        volume = Bars.TickVolumes[idx]
                    });
                }

                double fastRsiCurr = _fastRsi != null && _fastRsi.Result.Count > 1 ? _fastRsi.Result[index] : 50.0;
                double slowRsiCurr = _slowRsi != null && _slowRsi.Result.Count > 1 ? _slowRsi.Result[index] : 50.0;
                double currentAtr = _atr != null && _atr.Result.Count > 1 ? _atr.Result[index] : (Symbol.Spread * 3);
                double recentSwingHigh = GetRecentSwingHigh(index, SwingLookback);
                double recentSwingLow = GetRecentSwingLow(index, SwingLookback);

                var activePositionsList = new List<ActivePosition>();
                var botPositions = GetBotPositions();
                foreach (var p in botPositions)
                {
                    activePositionsList.Add(new ActivePosition
                    {
                        id = p.Id,
                        symbol = p.SymbolName,
                        trade_type = p.TradeType.ToString(),
                        volume = Math.Round(p.VolumeInUnits / Symbol.LotSize, 2),
                        entry_price = p.EntryPrice,
                        sl = p.StopLoss ?? 0.0,
                        tp = p.TakeProfit ?? 0.0,
                        entry_time = p.EntryTime.ToString("yyyy-MM-dd HH:mm:ss")
                    });
                }

                var recentHistoryList = new List<HistoricalTrade>();
                var recentCutoff = Server.Time.AddDays(-1);
                foreach (var hist in History.Where(h => (h.Label == BotId || h.Comment == BotId) && h.SymbolName == SymbolName && h.ClosingTime >= recentCutoff)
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

                PositionInfo primaryPos = null;
                if (botPositions.Count > 0)
                {
                    var p = botPositions[0];
                    primaryPos = new PositionInfo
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
                        duration_minutes = (Server.TimeInUtc - p.EntryTime).TotalMinutes
                    };
                }

                string currentRequestId = Guid.NewGuid().ToString("N");
                var macroTms = EnableMacroTmsFilter ? CalculateMacroTmsSignals() : null;

                var snapshot = new MarketSnapshot
                {
                    tms = macroTms,
                    tms_timeframe = MacroTimeFrame.Name,
                    request_id = currentRequestId,
                    bot_id = BotId,
                    symbol = SymbolName,
                    timeframe = TimeFrame.ToString(),
                    ask = Symbol.Ask,
                    bid = Symbol.Bid,
                    current_bid = Symbol.Bid,
                    current_ask = Symbol.Ask,
                    spread_pips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize,
                    pip_size = Symbol.PipSize,
                    pip_value = Symbol.PipValue,
                    digits = Symbol.Digits,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "Live" : "Demo",
                    account_label = AccountLabel,
                    account_balance = Math.Round(Account.Balance, 2),
                    account_currency = _accountCurrency,
                    account_equity = Math.Round(DashboardEquity(), 2),
                    account_margin = Math.Round(Account.Margin, 2),
                    fast_rsi = Math.Round(fastRsiCurr, 2),
                    slow_rsi = Math.Round(slowRsiCurr, 2),
                    rsi_cross_signal = rsiCrossSignal,
                    in_fvg_zone = inFvgZone,
                    fvg_type = fvgType,
                    is_discount = isDiscount,
                    is_premium = isPremium,
                    liquidity_swept = liquiditySwept,
                    swept_liquidity_type = sweptLiquidityType,
                    technical_sl_price = Math.Round(technicalSL, Symbol.Digits),
                    technical_tp_price = Math.Round(technicalTP, Symbol.Digits),
                    technical_risk_reward = Math.Round(technicalRr, 2),
                    candidate_action = allowedDirection,
                    bars = barList,
                    strategy = new StrategyData
                    {
                        tema1 = Math.Round(technicalSL, Symbol.Digits),
                        tema2 = Math.Round(technicalTP, Symbol.Digits),
                        rsi = Math.Round(slowRsiCurr, 2),
                        adx = 25.0,
                        atr = Math.Round(currentAtr, Symbol.Digits),
                        recent_high = Math.Round(recentSwingHigh, Symbol.Digits),
                        recent_low = Math.Round(recentSwingLow, Symbol.Digits),
                        bias_direction = (macroTms != null && !string.IsNullOrEmpty(macroTms.bias) && macroTms.bias != "NEUTRAL") ? macroTms.bias : allowedDirection
                    },
                    position = primaryPos,
                    active_positions = activePositionsList,
                    recent_history = recentHistoryList
                };

                // ── 2. Serialize JSON string on Main Thread before async dispatch ──
                string jsonPayload = JsonSerializer.Serialize(snapshot);

                // ── 3. Dispatch safe network query ──
                await AskAgentAsync(jsonPayload, currentRequestId, allowedDirection, technicalSL, technicalTP, signalReason);
            }
            catch (Exception ex)
            {
                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[SendStateToAgentAsync Error] {ex.Message}");
                });
            }
            finally
            {
                Interlocked.Exchange(ref _isAgentQuerying, 0);
            }
        }

        private async Task AskAgentAsync(string jsonPayload, string expectedRequestId, string allowedDirection, double fallbackSL, double fallbackTP, string reason)
        {
            try
            {
                if (_httpClient == null) return;
                string localTargetUrl = ApiUrl;
                if (string.IsNullOrWhiteSpace(localTargetUrl) || !localTargetUrl.EndsWith("/trade", StringComparison.OrdinalIgnoreCase))
                {
                    var baseUri = !string.IsNullOrWhiteSpace(ApiUrl) ? ApiUrl.Replace("/trade", "").TrimEnd('/') : "http://127.0.0.1:8000";
                    localTargetUrl = $"{baseUri}/trade";
                }

                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[AI Agent] Sending market snapshot for {SymbolName} ({TimeFrame}) [Req: {expectedRequestId.Substring(0, 8)}...] to {localTargetUrl}...");
                });

                HttpResponseMessage response;
                try
                {
                    response = await _httpClient.PostAsync(localTargetUrl, new StringContent(jsonPayload, Encoding.UTF8, "application/json"));
                }
                catch (HttpRequestException sendErr)
                {
                    // Failed before any response (4x on 2026-09-23, ~0.3 s in, never reaching the
                    // server): most likely a pooled keep-alive socket the server had just closed.
                    // The bot acts only on a response it receives, so one retry cannot double an
                    // entry. Timeouts are TaskCanceledException and are not retried.
                    string cause = sendErr.InnerException != null ? $"{sendErr.Message} ({sendErr.InnerException.Message})" : sendErr.Message;
                    BeginInvokeOnMainThread(() =>
                    {
                        if (ShowLogs) Print($"[AI Agent Retry] {cause}. Retrying once.");
                    });
                    response = await _httpClient.PostAsync(localTargetUrl, new StringContent(jsonPayload, Encoding.UTF8, "application/json"));
                }

                if (!response.IsSuccessStatusCode)
                {
                    string httpErr = $"HTTP {(int)response.StatusCode} {response.StatusCode} from {localTargetUrl}";
                    BeginInvokeOnMainThread(() =>
                    {
                        if (ShowLogs) Print($"[AI Hub HTTP Error] {response.StatusCode} from {localTargetUrl}");
                        HandleAiFailure(httpErr);
                        if (allowedDirection == "BUY" || allowedDirection == "SELL")
                        {
                            if (AllowTechnicalFallbackOnAiFailure)
                            {
                                Print($"[AI Gate Fallback] ⚠️ Technical fallback ENABLED - entering {allowedDirection} with NO AI approval ({httpErr}).");
                                ExecuteTechnicalOrder(allowedDirection, fallbackSL, fallbackTP, reason);
                            }
                            else
                            {
                                Print($"[AI Gate Fail-Closed] {allowedDirection} candidate skipped: {httpErr}.");
                            }
                        }
                    });
                    return;
                }

                string responseText = await response.Content.ReadAsStringAsync();
                var jsonOptions = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    NumberHandling = JsonNumberHandling.AllowReadingFromString
                };
                var decision = JsonSerializer.Deserialize<AgentDecision>(responseText, jsonOptions);

                if (decision != null)
                {
                    _consecutiveAiFailures = 0;
                    BeginInvokeOnMainThread(() =>
                    {
                        ExecuteDecision(decision, expectedRequestId, allowedDirection, fallbackSL, fallbackTP, reason);
                    });
                }
                else
                {
                    BeginInvokeOnMainThread(() =>
                    {
                        HandleAiFailure("Failed to deserialize AgentDecision from AI Hub");
                    });
                }
            }
            catch (Exception ex)
            {
                string exErr = ex.InnerException != null ? $"{ex.Message} ({ex.InnerException.Message})" : ex.Message;
                BeginInvokeOnMainThread(() =>
                {
                    if (ShowLogs) Print($"[AI Agent Bridge Error] {exErr}");
                    HandleAiFailure(exErr);
                    if (allowedDirection == "BUY" || allowedDirection == "SELL")
                    {
                        if (AllowTechnicalFallbackOnAiFailure)
                        {
                            Print($"[AI Gate Fallback] ⚠️ Technical fallback ENABLED - entering {allowedDirection} with NO AI approval ({exErr}).");
                            ExecuteTechnicalOrder(allowedDirection, fallbackSL, fallbackTP, reason);
                        }
                        else
                        {
                            Print($"[AI Gate Fail-Closed] {allowedDirection} candidate skipped: AI bridge error ({exErr}).");
                        }
                    }
                });
            }
        }

        private void HandleAiFailure(string errorMessage)
        {
            _consecutiveAiFailures++;
            if (ShowLogs) Print($"[AI Agent Warning] AI query failed ({_consecutiveAiFailures}/3): {errorMessage}");

            if (_consecutiveAiFailures >= 3)
            {
                _aiCooldownUntil = DateTime.UtcNow.AddMinutes(15);
                Print($"[AI Agent Safety Guard] 🚨 3 consecutive AI failures reached! Pausing AI evaluation for 15 minutes until {_aiCooldownUntil:HH:mm:ss} UTC.");
                if (EnableTelegramAlerts && RunningMode == RunningMode.RealTime)
                {
                    _ = SendTelegramMessageAsync($"🚨 <b>[FlowRSI AI Agent Safety Guard]</b>\nAI Hub encountered 3 consecutive failures!\nEvaluation suspended for 15 minutes until <b>{_aiCooldownUntil:HH:mm:ss} UTC</b>.\n<i>Last error: {errorMessage}</i>");
                }
            }
        }

        private void ExecuteDecision(AgentDecision decision, string expectedRequestId, string allowedDirection, double fallbackSL, double fallbackTP, string reason)
        {
            try
            {
                if (decision == null) return;

                // 1. Cross-Ticker & Cross-Instance Verification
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

                // 3. Timeframe Verification
                if (!string.IsNullOrEmpty(decision.timeframe))
                {
                    bool tfMatch = string.Equals(decision.timeframe, TimeFrame.Name, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(decision.timeframe, TimeFrame.ToString(), StringComparison.OrdinalIgnoreCase);
                    if (!tfMatch)
                    {
                        Print($"[Security Alert] Timeframe mismatch! Expected '{TimeFrame}', but received '{decision.timeframe}'. Action DISCARDED!");
                        return;
                    }
                }

                // 4. Bot ID Verification
                if (!string.IsNullOrEmpty(decision.bot_id) && !string.IsNullOrEmpty(BotId) && !string.Equals(decision.bot_id, BotId, StringComparison.OrdinalIgnoreCase))
                {
                    Print($"[Security Alert] BotID mismatch! Expected '{BotId}', but received '{decision.bot_id}'. Action DISCARDED!");
                    return;
                }

                string action = (decision.action ?? "").Trim().ToUpperInvariant();
                if (ShowLogs) Print($"[AI Decision] Action: {action} | Conf: {decision.confidence:F1}% | Reason: {decision.reason}");

                if (action == "HOLD" || action == "NO_ACTION" || action == "NOACTION")
                {
                    return;
                }

                if (action == "CLOSE_ALL")
                {
                    foreach (var pos in GetBotPositions())
                    {
                        CloseWithReason(pos, $"AI Close: {decision.reason}");
                    }
                    Print($"[AI Emergency Exit] Closed all positions. Reason: {decision.reason}");
                    if (EnableTelegramAlerts && RunningMode == RunningMode.RealTime)
                    {
                        _ = SendTelegramMessageAsync($"🚨 <b>[FlowRSI AI Agent] CLOSE_ALL Executed</b>\nReason: {decision.reason}\nConfidence: {decision.confidence:F1}%");
                    }
                    return;
                }

                // Handle AI ADJUST
                if (action == "ADJUST")
                {
                    var openPositions = GetBotPositions();
                    if (openPositions.Count > 0)
                    {
                        foreach (var pos in openPositions)
                        {
                            double? targetSL = decision.new_sl_price;
                            double? targetTP = decision.new_tp_price;

                            if ((!targetSL.HasValue || targetSL.Value <= 0) && decision.sl_pips.HasValue && decision.sl_pips.Value > 0)
                            {
                                double slPrice = pos.TradeType == TradeType.Buy
                                    ? Symbol.Bid - decision.sl_pips.Value * Symbol.PipSize
                                    : Symbol.Ask + decision.sl_pips.Value * Symbol.PipSize;
                                targetSL = Math.Round(slPrice, Symbol.Digits);
                            }

                            if ((!targetTP.HasValue || targetTP.Value <= 0) && decision.tp_pips.HasValue && decision.tp_pips.Value > 0)
                            {
                                double tpPrice = pos.TradeType == TradeType.Buy
                                    ? Symbol.Ask + decision.tp_pips.Value * Symbol.PipSize
                                    : Symbol.Bid - decision.tp_pips.Value * Symbol.PipSize;
                                targetTP = Math.Round(tpPrice, Symbol.Digits);
                            }


                            // Strict One-Way Profit Ratchet: Only accept AI proposed SL if it improves/protects profit more than current SL
                            if (targetSL.HasValue && pos.StopLoss.HasValue)
                            {
                                if (pos.TradeType == TradeType.Buy && targetSL.Value < pos.StopLoss.Value)
                                {
                                    if (ShowLogs) Print($"[AI ADJUST Discarded SL] Proposed SL ({targetSL.Value:F2}) is <= current SL ({pos.StopLoss.Value:F2}) on BUY #{pos.Id}. Retaining existing SL.");
                                    targetSL = pos.StopLoss;
                                }
                                else if (pos.TradeType == TradeType.Sell && targetSL.Value > pos.StopLoss.Value)
                                {
                                    if (ShowLogs) Print($"[AI ADJUST Discarded SL] Proposed SL ({targetSL.Value:F2}) is >= current SL ({pos.StopLoss.Value:F2}) on SELL #{pos.Id}. Retaining existing SL.");
                                    targetSL = pos.StopLoss;
                                }
                            }

                            if (targetSL.HasValue || targetTP.HasValue)
                            {
                                SafeModifyPosition(pos, targetSL, targetTP, pos.HasTrailingStop, source: $"AI ADJUST ({decision.reason})");
                            }
                        }

                        if (SendAiAdjustAlerts && EnableTelegramAlerts && RunningMode == RunningMode.RealTime)
                        {
                            string slStr = decision.new_sl_price.HasValue && decision.new_sl_price.Value > 0 ? $"{decision.new_sl_price.Value:F2}" : $"{decision.sl_pips ?? 0:F0} pips";
                            string tpStr = decision.new_tp_price.HasValue && decision.new_tp_price.Value > 0 ? $"{decision.new_tp_price.Value:F2}" : $"{decision.tp_pips ?? 0:F0} pips";
                            _ = SendTelegramMessageAsync($"⚙️ <b>[FlowRSI AI Agent] ADJUST Evaluated</b>\n• Target SL: <b>{slStr}</b> | TP: <b>{tpStr}</b>\n• Positions: {openPositions.Count}\n• Reason: <i>{decision.reason}</i>");
                        }
                    }
                    return;
                }

                // If allowedDirection was MANAGE_ONLY, do NOT allow BUY or SELL
                if (allowedDirection == "MANAGE_ONLY")
                {
                    if (action == "BUY" || action == "SELL")
                    {
                        if (ShowLogs) Print($"[AI Position Eval] Received {action} during open position evaluation. Ignored (no new entries in management mode).");
                    }
                    return;
                }

                // The snapshot asked about one specific direction. An answer against it means
                // the decision was formed on a different setup than the one sent, and the
                // SL/TP we are holding belong to the opposite side of the market - which then
                // hits the wrong-side stop path in ExecuteTechnicalOrder. Refuse it.
                if ((allowedDirection == "BUY" || allowedDirection == "SELL") &&
                    (action == "BUY" || action == "SELL") &&
                    action != allowedDirection)
                {
                    Print($"[Security Alert] AI returned {action} against a {allowedDirection} candidate on {SymbolName}. Entry refused (SL/TP were computed for {allowedDirection}). Reason: {decision.reason}");
                    return;
                }

                // Handle BUY / SELL
                if (action == "BUY" || action == "SELL")
                {
                    if (decision.confidence < AiConfidenceThreshold)
                    {
                        if (ShowLogs) Print($"[AI Gate Rejected] Decision {action} confidence ({decision.confidence:F1}%) < threshold ({AiConfidenceThreshold}%).");
                        return;
                    }

                    // Check active positions limit
                    if (GetBotPositions().Count >= MaxPositionsAllowed)
                    {
                        if (ShowLogs) Print($"[AI Entry Blocked] Max positions limit ({MaxPositionsAllowed}) reached.");
                        return;
                    }

                    // News filter guard
                    if (IsNewsSuspensionActive(out string newsReason))
                    {
                        if (ShowLogs) Print($"[AI Entry Blocked] Market entry suspended due to High-Impact News event window: {newsReason}");
                        return;
                    }

                    // Circuit breaker guard
                    if (_circuitBreakerTriggered)
                    {
                        if (ShowLogs) Print("[AI Entry Blocked] Circuit breaker active. Entries blocked.");
                        return;
                    }

                    // AI confirms entry: compute 100% internal risk sizing (AI has 0% volume authority)
                    double finalSL = decision.new_sl_price.HasValue && decision.new_sl_price.Value > 0 ? decision.new_sl_price.Value : fallbackSL;
                    double finalTP = decision.new_tp_price.HasValue && decision.new_tp_price.Value > 0 ? decision.new_tp_price.Value : fallbackTP;

                    ExecuteTechnicalOrder(action, finalSL, finalTP, $"AI Confirmed ({decision.confidence:F0}%) - {decision.reason}");
                }
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ExecuteDecision Error] {ex.Message}");
            }
        }
        #endregion

        #region Order Execution & Dynamic Risk Management
        private void ExecuteTechnicalOrder(string action, double slPrice, double tpPrice, string reason)
        {
            TradeType tradeType = action == "BUY" ? TradeType.Buy : TradeType.Sell;
            double currentPrice = tradeType == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
            double slDistancePips = Math.Abs(currentPrice - slPrice) / Symbol.PipSize;

            double effectiveMinSl = MinSlFloorPips > 0 ? MinSlFloorPips : 15.0;

            if (slDistancePips < effectiveMinSl)
            {
                slDistancePips = effectiveMinSl;
                if (tradeType == TradeType.Buy)
                    slPrice = Symbol.Bid - (effectiveMinSl * Symbol.PipSize);
                else
                    slPrice = Symbol.Ask + (effectiveMinSl * Symbol.PipSize);

                // Re-adjust TP if needed to preserve target RR
                double minTpDistance = effectiveMinSl * TargetRiskReward * Symbol.PipSize;
                if (tradeType == TradeType.Buy && (tpPrice - Symbol.Ask) < minTpDistance)
                    tpPrice = Symbol.Ask + minTpDistance;
                else if (tradeType == TradeType.Sell && (Symbol.Bid - tpPrice) < minTpDistance)
                    tpPrice = Symbol.Bid - minTpDistance;
            }

            // Dynamic Volume Calculation (100% computed by cBot Risk Engine)
            double targetUnits = CalculateDynamicVolumeInUnits(slDistancePips);

            // Pre-flight broker boundary checks
            double minStopBuffer = Math.Max(Symbol.Spread * 3, Symbol.TickSize * 10);

            // A stop on the WRONG SIDE of the market is not a boundary problem: it means the
            // direction and the stop disagree. slDistancePips is measured with Math.Abs, so
            // such a stop still produced a LARGE distance and sized the volume accordingly,
            // and the clamp below then cut the stop to ~3x spread. Refuse the order instead.
            if ((tradeType == TradeType.Buy && slPrice >= Symbol.Bid) ||
                (tradeType == TradeType.Sell && slPrice <= Symbol.Ask))
            {
                Print($"[Security Alert] Order REJECTED: {tradeType} with stop {slPrice:F5} on the wrong side of market (Bid {Symbol.Bid:F5} / Ask {Symbol.Ask:F5}). Reason: {reason}");
                return;
            }

            if (tradeType == TradeType.Buy && slPrice >= (Symbol.Bid - minStopBuffer))
                slPrice = Symbol.Bid - minStopBuffer - (Symbol.PipSize * 2);
            else if (tradeType == TradeType.Sell && slPrice <= (Symbol.Ask + minStopBuffer))
                slPrice = Symbol.Ask + minStopBuffer + (Symbol.PipSize * 2);

            // The clamp above can pull the stop closer than the distance targetUnits was
            // sized for, which multiplies the intended dollar risk. Re-size to the final stop.
            double clampedSlDistancePips = Math.Abs(currentPrice - slPrice) / Symbol.PipSize;
            if (Math.Abs(clampedSlDistancePips - slDistancePips) > 0.01)
            {
                if (ShowLogs) Print($"[Pre-flight Resize] Boundary check moved the stop: {slDistancePips:F1}p -> {clampedSlDistancePips:F1}p. Re-sizing volume to hold risk constant.");
                slDistancePips = clampedSlDistancePips;
                targetUnits = CalculateDynamicVolumeInUnits(slDistancePips);
            }

            // ExecuteMarketOrder(..., label, stopLossPips, takeProfitPips, comment) takes DISTANCES IN PIPS,
            // not absolute prices. Convert from the final SL/TP levels relative to the entry side
            // (Buy fills at Ask, Sell at Bid) so the broker places them exactly where we log them.
            double entryRefPrice = tradeType == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
            double slPips = Math.Abs(entryRefPrice - slPrice) / Symbol.PipSize;
            double tpPips = Math.Abs(tpPrice - entryRefPrice) / Symbol.PipSize;

            if (targetUnits <= 0)
            {
                if (ShowLogs) Print($"[Order Skipped] Risk engine refused a volume for {tradeType} {SymbolName} at {slDistancePips:F1}p. Reason: {reason}");
                return;
            }

            if (DashboardPauseBlocks($"{tradeType} entry")) return;
            var result = ExecuteMarketOrder(tradeType, SymbolName, targetUnits, BotId, slPips, tpPips, BotId);

            if (result.IsSuccessful)
            {
                _initialSlDistances[result.Position.Id] = Math.Abs(result.Position.EntryPrice - slPrice);
                Print($"[Order Executed] {tradeType} {targetUnits / Symbol.LotSize:F2} lots #{result.Position.Id} at {result.Position.EntryPrice:F5} | SL: {slPrice:F5}, TP: {tpPrice:F5} | Reason: {reason}");

                // Centralized Portfolio Hub Report (Triggers Telegram notification via server)
                ReportPositionOpen(result.Position, slDistancePips, Math.Abs(result.Position.EntryPrice - tpPrice) / Symbol.PipSize, reason);

                if (EnableTelegramAlerts && RunningMode == RunningMode.RealTime)
                {
                    string msg = $"🎯 <b>[FlowRSI Signal Executed]</b>\n• Lệnh: <b>{tradeType}</b>\n• Khối lượng: <b>{targetUnits / Symbol.LotSize:F2} lots</b>\n• Giá vào: <code>{result.Position.EntryPrice:F5}</code>\n• Stop Loss: <code>{slPrice:F5}</code>\n• Take Profit: <code>{tpPrice:F5}</code>\n• Lý do: <i>{reason}</i>\n• Tài khoản: <code>{Account.Number}</code> | Equity: <b>${Account.Equity:F2}</b>";
                    SendTelegramWithOptionalScreenshot(msg, SendChartScreenshot);
                }

                SendLiveTickTelemetry(force: true);
            }
            else
            {
                Print($"[Order Execution Failed] {tradeType} rejected: {result.Error}");
            }
        }

        private double CalculateDynamicVolumeInUnits(double slPips)
        {
            if (FixedLots > 0)
            {
                double fixedUnits = Symbol.NormalizeVolumeInUnits(FixedLots * Symbol.LotSize, RoundingMode.Down);
                if (MaxAllowedLots > 0)
                {
                    double maxFixedUnits = Symbol.NormalizeVolumeInUnits(MaxAllowedLots * Symbol.LotSize, RoundingMode.Down);
                    if (fixedUnits > maxFixedUnits) fixedUnits = maxFixedUnits;
                }
                if (fixedUnits < Symbol.VolumeInUnitsMin) fixedUnits = Symbol.VolumeInUnitsMin;
                if (fixedUnits > Symbol.VolumeInUnitsMax) fixedUnits = Symbol.VolumeInUnitsMax;

                double finalFixedRisk = fixedUnits * slPips * (Symbol.PipValue > 0 ? Symbol.PipValue : 1.0);
                if (finalFixedRisk > MaxRiskPerTradeMoney + 1e-6)
                {
                    Print($"[Guardrail] Entry REFUSED: Fixed {fixedUnits / Symbol.LotSize:F2} lots at {slPips:F1}p risks ${finalFixedRisk:F2}, over MaxRiskPerTradeMoney (${MaxRiskPerTradeMoney:F2}).");
                    return 0;
                }
                return fixedUnits;
            }

            double equityRiskAmount = Account.Equity * (RiskPercentage / 100.0);
            double effectiveRiskAmount = Math.Min(equityRiskAmount, MaxRiskPerTradeMoney);

            double pipValue = Symbol.PipValue > 0 ? Symbol.PipValue : 1.0;
            double targetUnits = effectiveRiskAmount / (slPips * pipValue);

            double normalizedUnits = Symbol.NormalizeVolumeInUnits(targetUnits, RoundingMode.Down);
            if (MaxAllowedLots > 0)
            {
                double maxUnits = Symbol.NormalizeVolumeInUnits(MaxAllowedLots * Symbol.LotSize, RoundingMode.Down);
                if (normalizedUnits > maxUnits) normalizedUnits = maxUnits;
            }
            if (normalizedUnits < Symbol.VolumeInUnitsMin) normalizedUnits = Symbol.VolumeInUnitsMin;
            if (normalizedUnits > Symbol.VolumeInUnitsMax) normalizedUnits = Symbol.VolumeInUnitsMax;
            // small account trading a large-minimum instrument (US30, BTC, indices) with a wide
            // technical stop. Refuse rather than place an order that breaks MaxRiskPerTradeMoney.
            double finalRisk = normalizedUnits * slPips * pipValue;
            if (finalRisk > MaxRiskPerTradeMoney + 1e-6)
            {
                Print($"[Guardrail] Entry REFUSED: broker minimum {normalizedUnits / Symbol.LotSize:F2} lots at {slPips:F1}p risks ${finalRisk:F2}, over MaxRiskPerTradeMoney (${MaxRiskPerTradeMoney:F2}).");
                return 0;
            }

            // Under the dollar cap the clamped minimum can still be far above the RiskPercentage target.
            if (MaxMinLotRiskMultiple > 0 && effectiveRiskAmount > 0 && finalRisk > effectiveRiskAmount * MaxMinLotRiskMultiple)
            {
                Print($"[Guardrail] Entry REFUSED: {normalizedUnits / Symbol.LotSize:F2} lots at {slPips:F1}p risks ${finalRisk:F2}, {finalRisk / effectiveRiskAmount:F1}x the ${effectiveRiskAmount:F2} target (max {MaxMinLotRiskMultiple:F1}x).");
                return 0;
            }

            return normalizedUnits;
        }
        #endregion

        #region Position Exit Management & SafeModifyPosition Engine
        private void ManageExits()
        {
            foreach (var pos in GetBotPositions())
            {
                double pnlPips = (pos.TradeType == TradeType.Buy ? (Symbol.Bid - pos.EntryPrice) : (pos.EntryPrice - Symbol.Ask)) / Symbol.PipSize;
                double initialSlDist;
                if (_initialSlDistances.ContainsKey(pos.Id))
                {
                    initialSlDist = _initialSlDistances[pos.Id] / Symbol.PipSize;
                }
                else
                {
                    // No recorded distance (restart, and the server lookup found no match or has
                    // not answered yet - it is retried until it does). The CURRENT stop is the
                    // initial risk only while it is still on the losing side of entry. At
                    // break-even it is ~0.5p, which would inflate currentRr ~50x and fire the
                    // trailing stop on the first tick. Trailed past entry it is locked profit
                    // that grows with every move, and the trail distance below grew with it:
                    // AUDJPY #675464477 after the 2026-09-24 06:25 restart had its stop rising
                    // at half the pace of price. Floor it at the same minimum the entry sizing
                    // uses so R stays bounded.
                    RestoreInitialSlDistancesIfDue();

                    bool stopOnRiskSide = pos.StopLoss.HasValue && (pos.TradeType == TradeType.Buy
                        ? pos.StopLoss.Value < pos.EntryPrice
                        : pos.StopLoss.Value > pos.EntryPrice);
                    double measured = !pos.StopLoss.HasValue
                        ? 20.0
                        : (stopOnRiskSide ? Math.Abs(pos.EntryPrice - pos.StopLoss.Value) / Symbol.PipSize : 0.0);

                    double effectiveMinSl = MinSlFloorPips > 0 ? MinSlFloorPips : 15.0;

                    initialSlDist = Math.Max(measured, effectiveMinSl);
                }

                if (initialSlDist <= 0) initialSlDist = 20.0;

                double currentRr = pnlPips / initialSlDist;
                bool isBeAchieved = IsBreakEvenAchieved(pos);

                // ── 1. True Zero-Loss Break-Even Move ──
                if (EnableBreakEven && !isBeAchieved)
                {
                    double minRequiredPips = MinBreakEvenPips > 0 ? MinBreakEvenPips : 10.0;

                    // Enforce minimum 1:1 R:R floor: positions need room to run, not get closed prematurely.
                    double effectiveBeTriggerRr = Math.Max(1.0, BreakEvenTriggerRr);
                    bool beTriggered = BeMode == BreakEvenTriggerMode.Risk_Reward_Ratio 
                        ? (currentRr >= effectiveBeTriggerRr && pnlPips >= minRequiredPips) 
                        : (pnlPips >= Math.Max(BreakEvenTriggerPips, minRequiredPips) && currentRr >= 1.0);
                    if (beTriggered)
                    {
                        double zeroLossSL = GetZeroLossStopLossPrice(pos, extraBufferPips: BreakEvenExtraPips);
                        bool shouldMove = pos.TradeType == TradeType.Buy 
                            ? (!pos.StopLoss.HasValue || zeroLossSL > pos.StopLoss.Value)
                            : (!pos.StopLoss.HasValue || zeroLossSL < pos.StopLoss.Value);

                        if (shouldMove)
                        {
                            var res = SafeModifyPosition(pos, zeroLossSL, pos.TakeProfit, source: "BreakEven Move");
                            if (res != null && res.IsSuccessful)
                            {
                                _breakevenApplied.Add(pos.Id);

                                // Partial close at BE / TP1 if configured
                                if (EnablePartialClose && PartialCloseRatio > 0 && PartialCloseRatio < 1.0 && !_partialCloseApplied.Contains(pos.Id))
                                {
                                    double volToClose = Symbol.NormalizeVolumeInUnits(pos.VolumeInUnits * PartialCloseRatio);
                                    if (volToClose >= Symbol.VolumeInUnitsMin && (pos.VolumeInUnits - volToClose) >= Symbol.VolumeInUnitsMin)
                                    {
                                        double pnlBeforePartial = pos.NetProfit;
                                        var partialRes = ClosePosition(pos, volToClose);
                                        if (partialRes != null && partialRes.IsSuccessful)
                                        {
                                            _partialCloseApplied.Add(pos.Id);
                                            double realizedPnl = pnlBeforePartial - pos.NetProfit;
                                            try
                                            {
                                                var partialHist = History.LastOrDefault(h => h.PositionId == pos.Id);
                                                if (partialHist != null) realizedPnl = partialHist.NetProfit;
                                            }
                                            catch { }
                                            Print($"[Partial Close] #{pos.Id} locked in profits on {volToClose / Symbol.LotSize:F2} lots (+${realizedPnl:F2}). Remaining {pos.VolumeInUnits / Symbol.LotSize:F2} lots converted to runner.");
                                            ReportPartialClose(pos, volToClose / Symbol.LotSize, realizedPnl, "Partial close at TP1/BE");
                                        }
                                        else if (ShowLogs)
                                        {
                                            Print($"[Partial Close Failed] #{pos.Id}: {partialRes?.Error}");
                                        }
                                    }
                                }
                                Print($"[BreakEven Achieved] #{pos.Id} SL -> {zeroLossSL:F5} (EstNet@SL=${CalculateEstimatedNetProfitAtSL(pos, zeroLossSL):F2})");
                            }
                        }
                    }
                }

                // ── 2. Gated Trailing Stop (Activates ONLY when profit >= TrailingStopTriggerRr) ──
                // CRITICAL FIX: Decouple from isBeAchieved!
                // At 1.0R, Break-Even moves SL to Entry + buffer to secure Zero-Loss.
                // The position MUST be granted breathing room to run and ride the trend above 1.0R.
                //
                // The trigger is clamped against THIS position's take profit first. With
                // TpMode = Risk_Reward_Ratio the target sits at TargetRiskReward, and lower once
                // the spread on the stop is paid (the ETHUSD entry of 2026-09-22 reported
                // 2891.3p / 4239.9p = 1.47R; BTCUSD 1.40R). A trigger at or above that is
                // unreachable -- the trade closes at TP before currentRr ever arrives -- which
                // silently turned every TrailingStopDistancePips in the preset table into dead
                // config. Arm partway to the target instead, still clear of the 1.0R BE move.
                const double armFractionOfTp = 0.8;
                double effectiveTrailTriggerRr = Math.Max(1.0, TrailingStopTriggerRr);
                if (pos.TakeProfit.HasValue && initialSlDist > 0)
                {
                    double tpRr = Math.Abs(pos.TakeProfit.Value - pos.EntryPrice) / Symbol.PipSize / initialSlDist;
                    if (tpRr > 0 && effectiveTrailTriggerRr >= tpRr)
                        effectiveTrailTriggerRr = Math.Max(1.0, tpRr * armFractionOfTp);
                }

                if (EnableTrailingStop && currentRr >= effectiveTrailTriggerRr)
                {
                    double minTrailDistPips = TrailingStopDistancePips;


                    // Tiered Trailing: Normal trailing gives breathing room (120% of initial SL distance).
                    // Tier 2 (currentRr >= 2.5R): Tighten to 80% of initial SL distance to lock in profits.
                    double trailMultiplier = currentRr >= 2.5 ? 0.8 : 1.2;
                    double effectiveTrailDistPips = Math.Max(minTrailDistPips, initialSlDist * trailMultiplier);

                    // Trail in steps, not on every tick. Without a step the stop chased each tick a
                    // pip at a time: ETHUSD #674939909 on 2026-09-23 sent seven modifies in three
                    // seconds, the last rejected with InvalidStopLossTakeProfit as price reached TP.
                    const double trailStepFraction = 0.1;
                    double trailStepPrice = Math.Max(1.0, effectiveTrailDistPips * trailStepFraction) * Symbol.PipSize;

                    double candidateTrailSL;
                    // Option B: Only remove Take Profit if partial close has already locked in profits.
                    // If the position is 0.01 lot (indivisible), retain the fixed Take Profit (e.g. 1.5R) to guarantee taking profits.
                    bool shouldRemoveTp = RemoveTpOnTrailing && _partialCloseApplied.Contains(pos.Id);
                    double? targetTp = shouldRemoveTp ? null : pos.TakeProfit;

                    if (pos.TradeType == TradeType.Buy)
                    {
                        candidateTrailSL = Symbol.Bid - (effectiveTrailDistPips * Symbol.PipSize);
                        candidateTrailSL = GetZeroLossStopLossPrice(pos, candidateTrailSL, extraBufferPips: BreakEvenExtraPips);
                        if ((!pos.StopLoss.HasValue || candidateTrailSL >= pos.StopLoss.Value + trailStepPrice || (shouldRemoveTp && pos.TakeProfit.HasValue)) && candidateTrailSL < Symbol.Bid)
                        {
                            SafeModifyPosition(pos, candidateTrailSL, targetTp, source: "Trailing Stop", removeTp: shouldRemoveTp);
                        }
                    }
                    else
                    {
                        candidateTrailSL = Symbol.Ask + (effectiveTrailDistPips * Symbol.PipSize);
                        candidateTrailSL = GetZeroLossStopLossPrice(pos, candidateTrailSL, extraBufferPips: BreakEvenExtraPips);
                        if ((!pos.StopLoss.HasValue || candidateTrailSL <= pos.StopLoss.Value - trailStepPrice || (shouldRemoveTp && pos.TakeProfit.HasValue)) && candidateTrailSL > Symbol.Ask)
                        {
                            SafeModifyPosition(pos, candidateTrailSL, targetTp, source: "Trailing Stop", removeTp: shouldRemoveTp);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Calculates the estimated Net Profit/Loss ($) if the position closes at slPrice,
        /// including full round-trip commission and accumulated negative swap fees.
        /// Matches the estimated PnL shown by cTrader UI when dragging Stop Loss.
        /// </summary>
        public double CalculateEstimatedNetProfitAtSL(Position pos, double slPrice)
        {
            if (pos == null) return 0.0;

            double pipsDiff = pos.TradeType == TradeType.Buy
                ? (slPrice - pos.EntryPrice) / Symbol.PipSize
                : (pos.EntryPrice - slPrice) / Symbol.PipSize;

            double pipMonetaryValue = pos.VolumeInUnits * Symbol.PipValue;
            if (pipMonetaryValue <= 0) pipMonetaryValue = 1.0;

            double grossProfitAtSL = pipsDiff * pipMonetaryValue;
            double totalCommission = Math.Abs(pos.Commissions) * 2.0;
            double negativeSwap = pos.Swap < 0 ? Math.Abs(pos.Swap) : 0.0;
            double totalFees = totalCommission + negativeSwap;

            return grossProfitAtSL - totalFees;
        }

        /// <summary>
        /// Finds the minimum Stop Loss price required so that Estimated Net Profit >= 0 (Zero-Loss).
        /// If candidateSL results in estimatedNetProfit < 0, shifts candidateSL towards profit until >= 0.
        /// </summary>
        public double GetZeroLossStopLossPrice(Position pos, double? candidateSL = null, double extraBufferPips = 0.5)
        {
            if (pos == null) return 0.0;

            double totalCommission = Math.Abs(pos.Commissions) * 2.0;
            double negativeSwap = pos.Swap < 0 ? Math.Abs(pos.Swap) : 0.0;
            double totalFees = totalCommission + negativeSwap;

            double pipMonetaryValue = pos.VolumeInUnits * Symbol.PipValue;
            if (pipMonetaryValue <= 0) pipMonetaryValue = 1.0;

            double feePips = totalFees / pipMonetaryValue;
            double safeBufferPips = feePips + Math.Max(0.0, extraBufferPips);

            double zeroLossPrice = pos.TradeType == TradeType.Buy
                ? pos.EntryPrice + safeBufferPips * Symbol.PipSize
                : pos.EntryPrice - safeBufferPips * Symbol.PipSize;

            if (!candidateSL.HasValue)
                return zeroLossPrice;

            if (pos.TradeType == TradeType.Buy)
                return candidateSL.Value < zeroLossPrice ? zeroLossPrice : candidateSL.Value;
            else
                return candidateSL.Value > zeroLossPrice ? zeroLossPrice : candidateSL.Value;
        }

        private bool IsBreakEvenAchieved(Position pos)
        {
            if (pos == null) return false;
            if (_breakevenApplied.Contains(pos.Id)) return true;

            // Self-healing check across bot restarts
            if (pos.StopLoss.HasValue && CalculateEstimatedNetProfitAtSL(pos, pos.StopLoss.Value) >= 0)
            {
                _breakevenApplied.Add(pos.Id);
                return true;
            }
            return false;
        }

        private TradeResult SafeModifyPosition(Position pos, double? targetSL, double? targetTP, bool? hasTrailingStop = null, string source = "", bool removeTp = false)
        {
            if (pos == null) return null;

            double currentBid = Symbol.Bid;
            double currentAsk = Symbol.Ask;
            double minStopBuffer = Math.Max(Symbol.Spread * 3, Symbol.TickSize * 10);
            bool isModifyingSL = targetSL.HasValue && (!pos.StopLoss.HasValue || Math.Abs(targetSL.Value - pos.StopLoss.Value) > 0.00001);

            // ── Scenario 2 (True Break-Even First-Move & Zero-Loss Ratchet - strictly for BreakEven Move) ──
            if (isModifyingSL && targetSL.HasValue && source == "BreakEven Move")
            {
                bool isBeAchieved = IsBreakEvenAchieved(pos);
                if (!isBeAchieved)
                {
                    double zeroLossSL = GetZeroLossStopLossPrice(pos, targetSL.Value, extraBufferPips: BreakEvenExtraPips);
                    if (pos.TradeType == TradeType.Buy && targetSL.Value < zeroLossSL)
                    {
                        if (ShowLogs) Print($"[SafeModify Zero-Loss Shift] Target SL {targetSL.Value:F5} shifted to Zero-Loss BE: {zeroLossSL:F5} (EstNet@SL=${CalculateEstimatedNetProfitAtSL(pos, zeroLossSL):F2})");
                        targetSL = zeroLossSL;
                    }
                    else if (pos.TradeType == TradeType.Sell && targetSL.Value > zeroLossSL)
                    {
                        if (ShowLogs) Print($"[SafeModify Zero-Loss Shift] Target SL {targetSL.Value:F5} shifted to Zero-Loss BE: {zeroLossSL:F5} (EstNet@SL=${CalculateEstimatedNetProfitAtSL(pos, zeroLossSL):F2})");
                        targetSL = zeroLossSL;
                    }
                }
            }

            // Strict One-Way Profit Ratchet: Never loosen Stop Loss (protects against risk expansion)
            double? finalSL = targetSL ?? pos.StopLoss;
            if (targetSL.HasValue && pos.StopLoss.HasValue)
            {
                if (pos.TradeType == TradeType.Buy && targetSL.Value < pos.StopLoss.Value)
                    finalSL = pos.StopLoss.Value;
                else if (pos.TradeType == TradeType.Sell && targetSL.Value > pos.StopLoss.Value)
                    finalSL = pos.StopLoss.Value;
            }

            double? finalTP = removeTp ? null : (targetTP ?? pos.TakeProfit);
            bool finalHasTrailingStop = hasTrailingStop ?? pos.HasTrailingStop;

            // Broker Pre-flight minStopBuffer validation (Never forcibly close winning trades at market!)
            if (pos.TradeType == TradeType.Sell)
            {
                if (finalSL.HasValue && finalSL.Value <= (currentAsk + minStopBuffer))
                {
                    if (ShowLogs) Print($"[SafeModify Pre-flight] SELL #{pos.Id}: Candidate SL {finalSL.Value:F5} too close to Ask {currentAsk:F5} (buffer {minStopBuffer:F5}). Retaining existing SL.");
                    finalSL = pos.StopLoss;
                }
                if (!removeTp)
                {
                    if (finalTP.HasValue && finalTP.Value >= (currentBid - minStopBuffer)) finalTP = pos.TakeProfit;
                    if (finalSL.HasValue && finalTP.HasValue && finalSL.Value <= finalTP.Value) finalTP = pos.TakeProfit;
                }
            }
            else if (pos.TradeType == TradeType.Buy)
            {
                if (finalSL.HasValue && finalSL.Value >= (currentBid - minStopBuffer))
                {
                    if (ShowLogs) Print($"[SafeModify Pre-flight] BUY #{pos.Id}: Candidate SL {finalSL.Value:F5} too close to Bid {currentBid:F5} (buffer {minStopBuffer:F5}). Retaining existing SL.");
                    finalSL = pos.StopLoss;
                }
                if (!removeTp)
                {
                    if (finalTP.HasValue && finalTP.Value <= (currentAsk + minStopBuffer)) finalTP = pos.TakeProfit;
                    if (finalSL.HasValue && finalTP.HasValue && finalSL.Value >= finalTP.Value) finalTP = pos.TakeProfit;
                }
            }

            // Scenario 9 (Anti-Spam Filter)
            double threshold = 0.5 * Symbol.PipSize;
            bool slChanged = (finalSL.HasValue != pos.StopLoss.HasValue) ||
                             (finalSL.HasValue && pos.StopLoss.HasValue && Math.Abs(finalSL.Value - pos.StopLoss.Value) > threshold);
            bool tpChanged = (finalTP.HasValue != pos.TakeProfit.HasValue) ||
                             (finalTP.HasValue && pos.TakeProfit.HasValue && Math.Abs(finalTP.Value - pos.TakeProfit.Value) > threshold);
            bool trailingChanged = (finalHasTrailingStop != pos.HasTrailingStop);

            if (!slChanged && !tpChanged && !trailingChanged)
                return null;

            try
            {
#pragma warning disable CS0618
                var res = ModifyPosition(pos, finalSL, finalTP, finalHasTrailingStop);
#pragma warning restore CS0618

                if (res != null && res.IsSuccessful)
                {
                    if (finalSL.HasValue && CalculateEstimatedNetProfitAtSL(pos, finalSL.Value) >= 0)
                    {
                        _breakevenApplied.Add(pos.Id);
                    }
                    string tpDisplay = finalTP.HasValue ? finalTP.Value.ToString("F5") : "NONE (Runner)";
                    if (ShowLogs) Print($"[{source}] Position #{pos.Id} modified successfully -> SL: {finalSL:F5}, TP: {tpDisplay}");
                    SendLiveTickTelemetry(force: true);
                }
                return res;
            }
            catch (Exception modEx)
            {
                if (ShowLogs) Print($"[SafeModify Error] {source} for #{pos.Id}: {modEx.Message}");
                return null;
            }
        }
        #endregion

        #region Circuit Breaker & Helpers
        private void CheckCircuitBreaker()
        {
            if (!EnableHighWatermarkCut)
            {
                _circuitBreakerTriggered = false;
                return;
            }

            DateTime currentDate = Server.Time.Date;
            if (currentDate > _lastCircuitBreakerResetDate)
            {
                _lastCircuitBreakerResetDate = currentDate;
                _highWatermarkEquity = Account.Equity;
                _circuitBreakerTriggered = false;
                SaveBotState(now: true);
            }

            if (Account.Equity > _highWatermarkEquity)
            {
                _highWatermarkEquity = Account.Equity;
                SaveBotState(now: false);
            }

            double currentDrawdownPercent = ((_highWatermarkEquity - Account.Equity) / _highWatermarkEquity) * 100.0;
            if (currentDrawdownPercent >= HighWatermarkCutThreshold && !_circuitBreakerTriggered)
            {
                _circuitBreakerTriggered = true;
                SaveBotState(now: true);
                Print($"[Circuit Breaker Triggered] Max Drawdown reached {currentDrawdownPercent:F2}% (Threshold: {HighWatermarkCutThreshold:F1}%). Halving risk & closing open positions.");
                foreach (var pos in GetBotPositions())
                {
                    CloseWithReason(pos, "Circuit Breaker");
                }
                if (EnableTelegramAlerts && RunningMode == RunningMode.RealTime)
                {
                    _ = SendTelegramMessageAsync($"🚨 <b>[FlowRSI Circuit Breaker Triggered]</b>\nMax Drawdown reached <b>{currentDrawdownPercent:F2}%</b>. Closed open positions to protect capital.");
                }
            }
        }

        #region State across restarts
        // A restart used to forget the macro bias lock (the first bias after a start was taken
        // without the separation and lockout a flip needs) and the day's circuit breaker (its
        // high-watermark restarted at the current equity and a triggered breaker let entries
        // back in). Both live in a small state file. Live only: a backtest never touches it.

        private class BotStateDoc
        {
            public string MacroTimeFrame { get; set; }
            public string ConfirmedBias { get; set; }
            public DateTime FlipBarTime { get; set; }
            public string CrossDir { get; set; }
            public DateTime CrossBarTime { get; set; }
            public DateTime LockedCrossBarTime { get; set; }
            public DateTime CircuitBreakerDate { get; set; }
            public double HighWatermarkEquity { get; set; }
            public bool CircuitBreakerTriggered { get; set; }
        }

        private BotStateDoc CurrentBotState() => new BotStateDoc
        {
            MacroTimeFrame = MacroTimeFrame.Name,
            ConfirmedBias = _lastConfirmedMacroBias,
            FlipBarTime = _lastMacroFlipBarTime,
            CrossDir = _lastMacroCrossDir,
            CrossBarTime = _lastMacroCrossBarTime,
            LockedCrossBarTime = _lockedMacroCrossBarTime,
            CircuitBreakerDate = _lastCircuitBreakerResetDate,
            HighWatermarkEquity = _highWatermarkEquity,
            CircuitBreakerTriggered = _circuitBreakerTriggered,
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
            if (saved == null) return;
            if (saved.MacroTimeFrame == MacroTimeFrame.Name && !string.IsNullOrEmpty(saved.ConfirmedBias))
            {
                _lastConfirmedMacroBias = saved.ConfirmedBias;
                _lastMacroFlipBarTime = saved.FlipBarTime;
                _lastMacroCrossDir = saved.CrossDir ?? "none";
                _lastMacroCrossBarTime = saved.CrossBarTime;
                _lockedMacroCrossBarTime = saved.LockedCrossBarTime;
                Print($"[State] Macro bias lock restored: {saved.ConfirmedBias} (last flip {saved.FlipBarTime:yyyy-MM-dd HH:mm})");
            }
            // The breaker is per day: yesterday's high-watermark and trigger mean nothing today.
            if (EnableHighWatermarkCut && saved.CircuitBreakerDate == Server.Time.Date)
            {
                _lastCircuitBreakerResetDate = saved.CircuitBreakerDate;
                _highWatermarkEquity = Math.Max(saved.HighWatermarkEquity, Account.Equity);
                _circuitBreakerTriggered = saved.CircuitBreakerTriggered;
                Print($"[State] Circuit breaker restored: high-watermark {_highWatermarkEquity:F2}, " +
                      $"{(_circuitBreakerTriggered ? "TRIGGERED, entries blocked for the day" : "not triggered")}");
            }
        }

        #endregion

        private List<Position> GetBotPositions()
        {
            return Positions.FindAll(BotId, SymbolName).ToList();
        }
        #endregion

        #region ForexFactory News Filter
        private bool IsCurrencyAffected(string newsCountry)
        {
            if (string.IsNullOrWhiteSpace(newsCountry)) return false;
            string country = newsCountry.Trim().ToUpperInvariant();

            // 1. Manual user override if specified
            if (!string.IsNullOrWhiteSpace(TargetNewsCurrencies))
            {
                var customCurrs = TargetNewsCurrencies.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var c in customCurrs)
                {
                    if (string.Equals(c.Trim(), country, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }

            string sym = SymbolName.Trim().ToUpperInvariant();

            // 2. Direct Forex & Cross match (e.g. EUR, USD, GBP, JPY, AUD, CAD, CHF, NZD in EURUSD, GBPJPY, etc.)
            if (sym.Contains(country)) return true;

            // 3. Metals (Gold / Silver)
            if ((sym.Contains("XAU") || sym.Contains("GOLD") || sym.Contains("XAG") || sym.Contains("SILVER")) && country == "USD")
                return true;

            // 4. US Indices
            if ((sym.Contains("US30") || sym.Contains("DJ30") || sym.Contains("DOW") ||
                 sym.Contains("USTEC") || sym.Contains("NAS100") || sym.Contains("US100") || sym.Contains("NDX") || sym.Contains("NASDAQ") ||
                 sym.Contains("US500") || sym.Contains("SPX500") || sym.Contains("SP500")) && country == "USD")
                return true;

            // 5. European Indices
            if ((sym.Contains("DE40") || sym.Contains("GER40") || sym.Contains("GER30") || sym.Contains("DAX") ||
                 sym.Contains("F40") || sym.Contains("FRA40") || sym.Contains("CAC40") || sym.Contains("STOXX")) && country == "EUR")
                return true;

            // 6. UK Indices
            if ((sym.Contains("UK100") || sym.Contains("FTSE")) && country == "GBP")
                return true;

            // 7. Japan Indices
            if ((sym.Contains("JP225") || sym.Contains("JPN225") || sym.Contains("NIKKEI")) && country == "JPY")
                return true;

            // 8. Australia Indices
            if ((sym.Contains("AUS200") || sym.Contains("ASX200")) && country == "AUD")
                return true;

            // 9. Hong Kong / China
            if ((sym.Contains("HK50") || sym.Contains("HSI")) && (country == "HKD" || country == "CNY" || country == "USD"))
                return true;

            // 10. Commodities (Crude Oil)
            if ((sym.Contains("OIL") || sym.Contains("WTI") || sym.Contains("BRENT") || sym.Contains("XTI") || sym.Contains("XBR")) && (country == "USD" || country == "CAD"))
                return true;

            // 11. Crypto
            if ((sym.Contains("BTC") || sym.Contains("ETH") || sym.Contains("SOL")) && country == "USD")
                return true;

            return false;
        }

        private bool IsNewsSuspensionActive()
        {
            return IsNewsSuspensionActive(out _);
        }

        private bool IsNewsSuspensionActive(out string activeNewsReason)
        {
            activeNewsReason = string.Empty;
            if (!EnableNewsFilter || RunningMode != RunningMode.RealTime) return false;

            DateTime nowUtc = DateTime.UtcNow;
            lock (_newsEvents)
            {
                foreach (var ev in _newsEvents)
                {
                    if (!IsCurrencyAffected(ev.Currency)) continue;

                    if (nowUtc >= ev.UtcTime.AddMinutes(-MinsBeforeNews) && nowUtc <= ev.UtcTime.AddMinutes(MinsAfterNews))
                    {
                        activeNewsReason = $"[{ev.Currency}] {ev.Title} ({ev.UtcTime:HH:mm} UTC)";
                        return true;
                    }
                }
            }
            return false;
        }

        private async Task FetchForexFactoryNewsAsync()
        {
            if (RunningMode != RunningMode.RealTime) return;

            while (!_isStopped)
            {
                try
                {
                    // 1. Primary: Query Centralized Local News Hub (127.0.0.1:8000/api/news/raw)
                    string hubBase = !string.IsNullOrWhiteSpace(ApiUrl) ? ApiUrl.TrimEnd('/') : "http://127.0.0.1:8000";
                    if (hubBase.EndsWith("/trade", StringComparison.OrdinalIgnoreCase))
                    {
                        hubBase = hubBase.Substring(0, hubBase.Length - 6);
                    }
                    string hubUrl = $"{hubBase}/api/news/raw?range=thisweek";

                    bool fetchedFromHub = false;
                    try
                    {
                        using (var hubReq = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, hubUrl))
                        {
                            hubReq.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                            hubReq.Headers.Add("Accept", "application/json");

                            var hubResp = await _httpClient.SendAsync(hubReq);
                            if (hubResp.IsSuccessStatusCode)
                            {
                                string hubJson = await hubResp.Content.ReadAsStringAsync();
                                ParseNewsEventsFromJson(hubJson);
                                _lastNewsFetchTime = DateTime.UtcNow;
                                fetchedFromHub = true;
                                if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter] Loaded {_newsEvents.Count} high/medium events from Centralized News Hub."));
                            }
                        }
                    }
                    catch (Exception hubEx)
                    {
                        if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Hub Unavailable] {hubEx.Message}. Falling back to direct ForexFactory..."));
                    }

                    // 2. Direct ForexFactory Fallback with Rate-Limit (429) Protection
                    if (!fetchedFromHub)
                    {
                        if (DateTime.UtcNow < _nextAllowedDirectFetchTime)
                        {
                            if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter Rate-Limit Guard] Skipping direct fetch until {_nextAllowedDirectFetchTime:HH:mm:ss} UTC (429 backoff)."));
                        }
                        else
                        {
                            // Small random jitter (500ms - 2500ms)
                            await Task.Delay(new Random().Next(500, 2500));

                            string jsonUrl = "https://nfs.faireconomy.media/ff_calendar_thisweek.json";
                            string xmlUrl = "https://nfs.faireconomy.media/ff_calendar_thisweek.xml";

                            bool jsonSuccess = false;
                            try
                            {
                                using (var req = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, jsonUrl))
                                {
                                    req.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
                                    req.Headers.Add("Accept", "application/json");

                                    var resp = await _httpClient.SendAsync(req);
                                    if (resp.IsSuccessStatusCode)
                                    {
                                        string json = await resp.Content.ReadAsStringAsync();
                                        ParseNewsEventsFromJson(json);
                                        _lastNewsFetchTime = DateTime.UtcNow;
                                        jsonSuccess = true;
                                        if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter] Loaded {_newsEvents.Count} high/medium events via Direct JSON."));
                                    }
                                    else if ((int)resp.StatusCode == 429 || (int)resp.StatusCode == 403)
                                    {
                                        _nextAllowedDirectFetchTime = DateTime.UtcNow.AddMinutes(15);
                                        _lastNewsFetchTime = DateTime.UtcNow;
                                        if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter WARNING] ForexFactory returned HTTP {(int)resp.StatusCode}. Rate-limit backoff activated for 15 minutes."));
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter JSON Error] {ex.Message}. Falling back to XML..."));
                            }

                            // Fallback XML
                            if (!jsonSuccess && DateTime.UtcNow >= _nextAllowedDirectFetchTime)
                            {
                                try
                                {
#pragma warning disable SYSLIB0014
                                    var xmlReq = (HttpWebRequest)WebRequest.Create(xmlUrl);
                                    xmlReq.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36";
                                    xmlReq.Accept = "application/xml";
                                    xmlReq.Timeout = 10000;

                                    using (var resp = await xmlReq.GetResponseAsync())
                                    using (var stream = resp.GetResponseStream())
                                    using (var reader = new StreamReader(stream))
                                    {
                                        string xmlContent = await reader.ReadToEndAsync();
                                        ParseNewsEventsFromXml(xmlContent);
                                        _lastNewsFetchTime = DateTime.UtcNow;
                                        if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter] Loaded {_newsEvents.Count} high/medium events via Direct XML."));
                                    }
#pragma warning restore SYSLIB0014
                                }
                                catch (WebException webEx)
                                {
                                    if (webEx.Response is HttpWebResponse httpResp && ((int)httpResp.StatusCode == 429 || (int)httpResp.StatusCode == 403))
                                    {
                                        _nextAllowedDirectFetchTime = DateTime.UtcNow.AddMinutes(15);
                                        if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter WARNING] ForexFactory XML returned HTTP {(int)httpResp.StatusCode}. Backoff activated for 15 minutes."));
                                    }
                                    _lastNewsFetchTime = DateTime.UtcNow;
                                }
                                catch (Exception xmlEx)
                                {
                                    if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter XML Failed] {xmlEx.Message}"));
                                    _lastNewsFetchTime = DateTime.UtcNow;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[News Filter Error] {ex.Message}"));
                }

                // Poll news every 15 minutes (alleviates server load & rate-limiting)
                await Task.Delay(TimeSpan.FromMinutes(15));
            }
        }

        private void ParseNewsEventsFromJson(string json)
        {
            using (var doc = JsonDocument.Parse(json))
            {
                lock (_newsEvents)
                {
                    _newsEvents.Clear();
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string impact = el.GetProperty("impact").GetString() ?? "";
                        bool isHigh = impact.Equals("High", StringComparison.OrdinalIgnoreCase);
                        bool isMed = impact.Equals("Medium", StringComparison.OrdinalIgnoreCase);

                        if ((FilterHighImpact && isHigh) || (FilterMediumImpact && isMed))
                        {
                            string dateStr = el.GetProperty("date").GetString() ?? "";
                            if (DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var eventTime))
                            {
                                _newsEvents.Add(new NewsEvent
                                {
                                    UtcTime = eventTime,
                                    Currency = el.GetProperty("country").GetString() ?? "",
                                    Impact = impact,
                                    Title = el.GetProperty("title").GetString() ?? ""
                                });
                            }
                        }
                    }
                }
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

        private void ParseNewsEventsFromXml(string xml)
        {
            if (_easternTz == null)
            {
                Print("[News Filter WARNING] US Eastern time zone unavailable; ForexFactory XML times cannot be converted to UTC. XML fallback skipped (hub/JSON paths unaffected).");
                return;
            }

            var xdoc = XDocument.Parse(xml);
            lock (_newsEvents)
            {
                _newsEvents.Clear();
                foreach (var item in xdoc.Descendants("event"))
                {
                    string impact = item.Element("impact")?.Value ?? "";
                    bool isHigh = impact.Equals("High", StringComparison.OrdinalIgnoreCase);
                    bool isMed = impact.Equals("Medium", StringComparison.OrdinalIgnoreCase);

                    if ((FilterHighImpact && isHigh) || (FilterMediumImpact && isMed))
                    {
                        string dateStr = item.Element("date")?.Value ?? "";
                        string timeStr = item.Element("time")?.Value ?? "";
                        // Parse as wall-clock Eastern (no offset in the feed), then convert.
                        if (DateTime.TryParse($"{dateStr} {timeStr}", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEastern))
                        {
                            var parsed = TimeZoneInfo.ConvertTimeToUtc(
                                DateTime.SpecifyKind(parsedEastern, DateTimeKind.Unspecified), _easternTz);
                            _newsEvents.Add(new NewsEvent
                            {
                                UtcTime = parsed,
                                Currency = item.Element("country")?.Value ?? "",
                                Impact = impact,
                                Title = item.Element("title")?.Value ?? ""
                            });
                        }
                    }
                }
            }
        }
        #endregion

        #region Telegram Alerts & Dashboard Telemetry
        private void SendTelegramWithOptionalScreenshot(string message, bool captureScreenshot)
        {
            if (!EnableTelegramAlerts || RunningMode != RunningMode.RealTime) return;

            if (captureScreenshot)
            {
                // Chart API is only safe to touch on the main thread. Positions.Closed and other
                // event handlers are not guaranteed to run there, so the capture is explicitly
                // marshaled via BeginInvokeOnMainThread regardless of the calling thread.
                BeginInvokeOnMainThread(() =>
                {
                    byte[] shot = null;
                    try { if (Chart != null) shot = Chart.TakeChartshot(); } catch { shot = null; }
                    _ = SendTelegramMessageAsync(message, shot);
                });
            }
            else
            {
                _ = SendTelegramMessageAsync(message, null);
            }
        }

        private async Task SendTelegramMessageAsync(string message, byte[] screenshotData = null)
        {
            if (!EnableTelegramAlerts || string.IsNullOrWhiteSpace(TelegramBotToken) || string.IsNullOrWhiteSpace(TelegramChatId) || RunningMode != RunningMode.RealTime)
                return;

            try
            {
                if (screenshotData != null)
                {
                    using (var form = new MultipartFormDataContent())
                    {
                        form.Add(new StringContent(TelegramChatId), "chat_id");
                        form.Add(new StringContent(message), "caption");
                        form.Add(new StringContent("HTML"), "parse_mode");

                        var imageContent = new ByteArrayContent(screenshotData);
                        imageContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                        form.Add(imageContent, "photo", "chartshot.png");

                        string photoUrl = $"https://api.telegram.org/bot{TelegramBotToken}/sendPhoto";
                        await _httpClient.PostAsync(photoUrl, form);
                        return;
                    }
                }

                string url = $"https://api.telegram.org/bot{TelegramBotToken}/sendMessage";
                var payload = new
                {
                    chat_id = TelegramChatId,
                    text = message,
                    parse_mode = "HTML"
                };

                var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                await _httpClient.PostAsync(url, content);
            }
            catch (Exception ex)
            {
                if (ShowLogs) BeginInvokeOnMainThread(() => Print($"[Telegram Error] {ex.Message}"));
            }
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

        // Why this bot closed a position, for OnPositionClosed: cTrader itself only says "Closed".
        private readonly Dictionary<int, string> _closeReasons = new Dictionary<int, string>();

        private TradeResult CloseWithReason(Position pos, string reason)
        {
            _closeReasons[pos.Id] = reason;
            return ClosePosition(pos);
        }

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
            {
                targets = own.Where(p => p.Id == cmd.position_id).ToList();
                if (targets.Count == 0 && cmd.position_id.HasValue)
                {
                    var manualPos = Positions.FirstOrDefault(p => p.Id == cmd.position_id.Value);
                    if (manualPos != null) targets.Add(manualPos);
                }
            }
            else
            {
                PostCommandResult(baseUrl, cmd.id, "failed", $"unknown action '{cmd.action}'", 0, 0);
                return;
            }

            if (cmd.action == "close_position" && targets.Count == 0)
            {
                Print($"[Dashboard] Close #{cmd.position_id}: not among open positions on this account");
                PostCommandResult(baseUrl, cmd.id, "failed", $"position {cmd.position_id} not found among open positions", 0, 0);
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
            if (!force && (DateTime.UtcNow - _lastTickTelemetryTime).TotalSeconds < 10.0) return;
            _lastTickTelemetryTime = DateTime.UtcNow;

            try
            {
                var posList = new List<object>();
                foreach (var p in Positions.FindAll(BotId, SymbolName))
                {
                    posList.Add(new
                    {
                        id = p.Id,
                        bot_id = BotId,
                        symbol = p.SymbolName,
                        side = p.TradeType.ToString(),
                        volume = p.VolumeInUnits / Symbol.LotSize,
                        entry_price = p.EntryPrice,
                        current_price = p.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask,
                        net_profit = p.NetProfit,
                        pips = p.Pips,
                        sl_price = p.StopLoss,
                        tp_price = p.TakeProfit,
                        sl_pnl = p.StopLoss.HasValue ? (double?)Math.Round(CalculateEstimatedNetProfitAtSL(p, p.StopLoss.Value), 2) : null,
                        tp_pnl = p.TakeProfit.HasValue ? (double?)Math.Round(CalculateEstimatedNetProfitAtSL(p, p.TakeProfit.Value), 2) : null,
                        label = p.Label
                    });
                }
                // Manual positions are account-wide, not chart-wide: include every symbol so a
                // BTCUSD trade keeps reporting its quote and P&L while the FX chart is closed.
                foreach (var p in Positions)
                {
                    if (!string.IsNullOrEmpty(p.Label) && p.Label != "manual") continue;
                    var manualSymbol = Symbols.GetSymbol(p.SymbolName);
                    double manualBid = manualSymbol != null ? manualSymbol.Bid : 0.0;
                    double manualAsk = manualSymbol != null ? manualSymbol.Ask : 0.0;
                    double manualLotSize = manualSymbol != null && manualSymbol.LotSize > 0
                        ? manualSymbol.LotSize
                        : (Symbol.LotSize > 0 ? Symbol.LotSize : 100.0);
                    bool sameChartSymbol = p.SymbolName == SymbolName;
                    posList.Add(new
                    {
                        id = p.Id,
                        bot_id = "manual",
                        symbol = p.SymbolName,
                        side = p.TradeType.ToString(),
                        volume = p.VolumeInUnits / manualLotSize,
                        entry_price = p.EntryPrice,
                        current_price = p.TradeType == TradeType.Buy ? manualBid : manualAsk,
                        bid = manualBid,
                        ask = manualAsk,
                        net_profit = p.NetProfit,
                        pips = p.Pips,
                        sl_price = p.StopLoss,
                        tp_price = p.TakeProfit,
                        sl_pnl = sameChartSymbol && p.StopLoss.HasValue ? (double?)Math.Round(CalculateEstimatedNetProfitAtSL(p, p.StopLoss.Value), 2) : null,
                        tp_pnl = sameChartSymbol && p.TakeProfit.HasValue ? (double?)Math.Round(CalculateEstimatedNetProfitAtSL(p, p.TakeProfit.Value), 2) : null,
                        label = "manual"
                    });
                }

                var telemetry = new
                {
                    bot_id = BotId,
                    account_number = Account.Number.ToString(),
                    symbol = SymbolName,
                    bid = Symbol.Bid,
                    ask = Symbol.Ask,
                    equity = DashboardEquity(),
                    balance = Account.Balance,
                    positions = posList,
                    // The manual loop above walks every account position, not only this chart's
                    // symbol: the list is the account's complete manual-position snapshot. The
                    // server closes a tracked manual row that is absent from it (closed while
                    // this bot was down, so Positions.Closed never fired).
                    manual_positions_complete = true,
                    last_bar = _lastBarHandled == DateTime.MinValue ? null : _lastBarHandled.ToString("yyyy-MM-ddTHH:mm:ss")
                };

                string tickUrl = !string.IsNullOrEmpty(AiTelemetryUrl) ? AiTelemetryUrl : ApiUrl.Replace("/trade", "/api/tick");
                var json = JsonSerializer.Serialize(telemetry);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                Task.Run(async () =>
                {
                    try
                    {
                        await _httpClient.PostAsync(tickUrl, content);
                    }
                    catch { }
                });
            }
            catch
            {
                // ignore background telemetry failures
            }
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
            BeginInvokeOnMainThread(() =>
            {
                try
                {
                    var pos = args.Position;
                    if (pos == null) return;
                    bool isOwn = (pos.Label == BotId || pos.Comment == BotId) && pos.SymbolName == SymbolName;
                    bool isManual = string.IsNullOrEmpty(pos.Label) || pos.Label == "manual";

                    if (!isOwn && !isManual) return;

                    // The live spread when this handler happens to run is not the price the
                    // position closed at: a stop swept by a spike that snaps back would be
                    // reported at a price that never traded. Prefer the booked deal.
                    double exitPrice = pos.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask;
                    if (args.Reason == PositionCloseReason.TakeProfit && pos.TakeProfit.HasValue)
                        exitPrice = pos.TakeProfit.Value;
                    else if (args.Reason == PositionCloseReason.StopLoss && pos.StopLoss.HasValue)
                        exitPrice = pos.StopLoss.Value;

                    double? bookedExit = FinalClosingPrice(pos);
                    if (bookedExit.HasValue)
                        exitPrice = bookedExit.Value;

                    double pnl = pos.NetProfit;
                    string reason = args.Reason.ToString();
                    string botReason;
                    bool hasBotReason = _closeReasons.TryGetValue(pos.Id, out botReason);
                    _closeReasons.Remove(pos.Id);

                    if (isManual)
                    {
                        reason = hasBotReason ? botReason : "Manual close on cTrader";
                        ReportManualPositionClosed(pos, pnl, reason, exitPrice);
                        SendLiveTickTelemetry(force: true);
                        return;
                    }

                    if (args.Reason == PositionCloseReason.StopLoss)
                    {
                        if (pnl > 0.5)
                            reason = "StopLoss (Trailing Profit-Lock)";
                        else if (IsBreakEvenAchieved(pos) && pnl >= -0.5)
                            reason = "StopLoss (Break-Even Zero-Loss)";
                        else
                        {
                            var holdingSeconds = (DateTime.UtcNow - pos.EntryTime.ToUniversalTime()).TotalSeconds;
                            reason = holdingSeconds < 180 ? "StopLoss (Initial Spike Sweep)" : "StopLoss (Initial Structural Reversal)";
                        }
                    }
                    else if (args.Reason == PositionCloseReason.TakeProfit)
                    {
                        reason = "TakeProfit (Target Hit)";
                    }
                    else if (args.Reason == PositionCloseReason.Closed)
                    {
                        // Every close this bot makes records its reason (CloseWithReason), so one
                        // without a reason came from outside: usually the user in cTrader.
                        reason = hasBotReason ? botReason : "Closed outside the bot (cTrader)";
                    }

                    ReportPositionClosed(pos, pnl, reason, exitPrice, pos.Pips);

                    if (EnableTelegramAlerts && RunningMode == RunningMode.RealTime)
                    {
                        string emoji = pnl >= 0 ? "🟢" : "🔴";
                        string msg = $"🏁 <b>[FlowRSI Position Closed]</b>\n• Lệnh: <b>{pos.TradeType}</b> #{pos.Id}\n• PnL: <b>{emoji} ${pnl:F2}</b> ({pos.Pips:+0.0;-0.0;0.0} pips)\n• Lý do: <code>{reason}</code>\n• Tài khoản: <code>{Account.Number}</code> | Equity: <b>${Account.Equity:F2}</b>";
                        SendTelegramWithOptionalScreenshot(msg, SendChartScreenshot);
                    }

                    SendLiveTickTelemetry(force: true);
                }
                catch (Exception ex)
                {
                    if (ShowLogs) Print($"[OnPositionClosed Error] {ex.Message}");
                }
            });
        }

        private void OnPositionOpened(PositionOpenedEventArgs args)
        {
            BeginInvokeOnMainThread(() =>
            {
                try
                {
                    var pos = args.Position;
                    if (pos == null) return;
                    bool isManual = string.IsNullOrEmpty(pos.Label) || pos.Label == "manual";
                    if (isManual)
                    {
                        ReportManualPositionOpen(pos);
                        SendLiveTickTelemetry(force: true);
                    }
                }
                catch (Exception ex)
                {
                    if (ShowLogs) Print($"[OnPositionOpened Error] {ex.Message}");
                }
            });
        }

        private void SyncManualPositionsOnStart()
        {
            if (RunningMode != RunningMode.RealTime) return;
            try
            {
                foreach (var pos in Positions)
                {
                    if (string.IsNullOrEmpty(pos.Label) || pos.Label == "manual")
                    {
                        ReportManualPositionOpen(pos);
                    }
                }
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[SyncManualPositionsOnStart Error] {ex.Message}");
            }
        }

        private void ReportManualPositionOpen(Position pos)
        {
            if (RunningMode != RunningMode.RealTime || _httpClient == null || pos == null) return;
            try
            {
                int posId = pos.Id;
                string posSymbol = pos.SymbolName;
                string posSide = pos.TradeType.ToString();
                var sym = Symbols.GetSymbol(posSymbol) ?? Symbol;
                double posLots = sym.LotSize > 0 ? pos.VolumeInUnits / sym.LotSize : pos.VolumeInUnits / 100.0;
                double entryPrice = pos.EntryPrice;
                double? slPrice = pos.StopLoss;
                double? tpPrice = pos.TakeProfit;
                string entryTimeStr = pos.EntryTime.ToUniversalTime().ToString("o");

                var report = new
                {
                    ctrader_id = posId,
                    bot_id = "manual",
                    action = "open",
                    symbol = posSymbol,
                    side = posSide,
                    volume = posLots,
                    entry_price = entryPrice,
                    sl_price = slPrice,
                    tp_price = tpPrice,
                    sl_pips = (double?)null,
                    tp_pips = (double?)null,
                    reason = "Manual open on cTrader",
                    entry_indicators = "{}",
                    entry_time = entryTimeStr,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = Account.BrokerName,
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                var reportUrl = !string.IsNullOrWhiteSpace(AiReportUrl)
                    ? AiReportUrl.Trim()
                    : ApiUrl.Replace("/trade", "/portfolio/report");

                Task.Run(async () =>
                {
                    string error = await PostReportAsync(reportUrl, json);
                    if (error == null && ShowLogs)
                        Print($"[Portfolio Hub] Reported manual position open: #{posId} {posSide} {posSymbol} {posLots:F2}L");
                });
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ReportManualPositionOpen Error] {ex.Message}");
            }
        }

        private void ReportManualPositionClosed(Position pos, double pnl, string reason, double exitPrice)
        {
            if (RunningMode != RunningMode.RealTime || _httpClient == null || pos == null) return;
            try
            {
                int posId = pos.Id;
                string posSymbol = pos.SymbolName;
                string posSide = pos.TradeType.ToString();
                var sym = Symbols.GetSymbol(posSymbol) ?? Symbol;
                double posLots = sym.LotSize > 0 ? pos.VolumeInUnits / sym.LotSize : pos.VolumeInUnits / 100.0;
                double entryPrice = pos.EntryPrice;

                var report = new
                {
                    ctrader_id = posId,
                    bot_id = "manual",
                    action = "close",
                    symbol = posSymbol,
                    side = posSide,
                    volume = posLots,
                    entry_price = entryPrice,
                    exit_price = exitPrice,
                    sl_price = pos.StopLoss,
                    tp_price = pos.TakeProfit,
                    pnl = pnl,
                    net_pnl = pnl,
                    gross_pnl = pos.GrossProfit,
                    pips = pos.Pips,
                    reason = reason,
                    close_reason = reason,
                    exit_reason = reason,
                    exit_time = DateTime.UtcNow.ToString("o"),
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = Account.BrokerName,
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                var reportUrl = !string.IsNullOrWhiteSpace(AiReportUrl)
                    ? AiReportUrl.Trim()
                    : ApiUrl.Replace("/trade", "/portfolio/report");

                Task.Run(async () =>
                {
                    string error = await PostReportAsync(reportUrl, json);
                    if (error == null && ShowLogs)
                        Print($"[Portfolio Hub] Reported manual position closed: #{posId} {posSide} {posSymbol} PnL: ${pnl:F2}");
                });
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ReportManualPositionClosed Error] {ex.Message}");
            }
        }

        private void ReportPositionOpen(Position position, double slPips, double tpPips, string reason = "")
        {
            if (RunningMode != RunningMode.RealTime || _httpClient == null || position == null) return;
            try
            {
                // Synchronously pre-capture all values on the Main Thread
                int posId = position.Id;
                string posSymbol = position.SymbolName;
                string posSide = position.TradeType.ToString();
                double posLots = position.VolumeInUnits / Symbol.LotSize;
                double entryPrice = position.EntryPrice;
                double? slPrice = position.StopLoss;
                double? tpPrice = position.TakeProfit;
                string entryTimeStr = position.EntryTime.ToUniversalTime().ToString("o");

                string accNum = Account.Number.ToString();
                string accType = Account.IsLive ? "live" : "demo";
                string accLabel = Account.BrokerName;
                double accBalance = Account.Balance;
                double accEquity = DashboardEquity();

                var indObj = new
                {
                    fast_rsi = _fastRsi != null && _fastRsi.Result.Count > 0 ? Math.Round(_fastRsi.Result.Last(1), 2) : 0.0,
                    slow_rsi = _slowRsi != null && _slowRsi.Result.Count > 0 ? Math.Round(_slowRsi.Result.Last(1), 2) : 0.0,
                    atr = _atr != null && _atr.Result.Count > 0 ? Math.Round(_atr.Result.Last(1), 4) : 0.0,
                    spread = Math.Round(Symbol.Spread / Symbol.PipSize, 1)
                };
                string indJson = JsonSerializer.Serialize(indObj);

                var report = new
                {
                    ctrader_id = posId,
                    bot_id = BotId,
                    action = "open",
                    symbol = posSymbol,
                    side = posSide,
                    volume = posLots,
                    entry_price = entryPrice,
                    sl_price = slPrice,
                    tp_price = tpPrice,
                    sl_pips = Math.Round(slPips, 1),
                    tp_pips = Math.Round(tpPips, 1),
                    reason = string.IsNullOrWhiteSpace(reason) ? "Technical / AI Entry" : reason,
                    entry_indicators = indJson,
                    entry_time = entryTimeStr,
                    account_number = accNum,
                    account_type = accType,
                    account_label = accLabel,
                    account_balance = accBalance,
                    account_currency = _accountCurrency,
                    account_equity = accEquity
                };

                var json = JsonSerializer.Serialize(report);
                var reportUrl = !string.IsNullOrWhiteSpace(AiReportUrl)
                    ? AiReportUrl.Trim()
                    : ApiUrl.Replace("/trade", "/portfolio/report");

                Task.Run(async () =>
                {
                    string error = await PostReportAsync(reportUrl, json);
                    if (error == null && !ShowLogs) return;
                    BeginInvokeOnMainThread(() =>
                    {
                        if (error == null)
                            Print($"[Portfolio Hub] Reported position open: #{posId} {posSide} {posSymbol}");
                        else
                            Print($"[Portfolio Hub] Failed to report position open: #{posId} {posSide} {posSymbol}: {error}");
                    });
                });
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ReportPositionOpen Error] {ex.Message}");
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

        // _initialSlDistances lives in RAM and is lost on restart. The server already holds
        // the stop distance reported at entry, so recover it rather than re-deriving R from
        // whatever stop the position carries now - which for a position already at break-even
        // is near zero and inflates currentRr by an order of magnitude.
        //
        // Starts a lookup unless one is running, the server has already answered, or the last
        // attempt failed less than SlRestoreRetrySeconds ago. Called from OnStart and, while a
        // position has no recorded distance, from ManageExits.
        private void RestoreInitialSlDistancesIfDue()
        {
            if (_slRestoreDone || RunningMode != RunningMode.RealTime) return;
            if (DateTime.UtcNow < _nextSlRestoreAttempt) return;
            if (Interlocked.CompareExchange(ref _slRestoreInFlight, 1, 0) != 0) return;
            _ = RestoreInitialSlDistances();
        }

        private void ScheduleSlRestoreRetry(string reason)
        {
            _nextSlRestoreAttempt = DateTime.UtcNow.AddSeconds(SlRestoreRetrySeconds);
            if (ShowLogs) Print($"[RestoreInitialSlDistances Error] {reason} Retrying in {SlRestoreRetrySeconds} s while a position has no recorded stop distance.");
        }

        private async Task RestoreInitialSlDistances()
        {
            try
            {
                var baseUri = !string.IsNullOrWhiteSpace(AiReportUrl)
                    ? AiReportUrl.Replace("/portfolio/report", "").TrimEnd('/')
                    : ApiUrl.Replace("/trade", "").TrimEnd('/');
                string url = $"{baseUri}/portfolio/open-positions?bot_id={Uri.EscapeDataString(BotId)}&account_number={Account.Number}";

                var response = await _httpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    ScheduleSlRestoreRetry($"HTTP {(int)response.StatusCode}.");
                    return;
                }
                string body = await response.Content.ReadAsStringAsync();
                // Answered: a position without a matching row stays on the floored fallback.
                _slRestoreDone = true;

                BeginInvokeOnMainThread(() =>
                {
                    try
                    {
                        using (var doc = JsonDocument.Parse(body))
                        {
                            if (!doc.RootElement.TryGetProperty("positions", out var rows)) return;

                            int restored = 0;
                            foreach (var pos in GetBotPositions())
                            {
                                foreach (var row in rows.EnumerateArray())
                                {
                                    string rowSymbol = row.TryGetProperty("symbol", out var sym) ? sym.GetString() : null;
                                    string rowSide = row.TryGetProperty("side", out var sd) ? sd.GetString() : null;
                                    if (!string.Equals(rowSymbol, pos.SymbolName, StringComparison.OrdinalIgnoreCase)) continue;
                                    if (!string.Equals(rowSide, pos.TradeType.ToString(), StringComparison.OrdinalIgnoreCase)) continue;

                                    // Match on entry price so this stays correct if MaxPositionsAllowed > 1.
                                    if (!row.TryGetProperty("entry_price", out var ep) || ep.ValueKind != JsonValueKind.Number) continue;
                                    if (Math.Abs(ep.GetDouble() - pos.EntryPrice) > Symbol.PipSize) continue;

                                    if (!row.TryGetProperty("sl_pips", out var sp) || sp.ValueKind != JsonValueKind.Number) continue;
                                    double slPipsRestored = sp.GetDouble();
                                    if (slPipsRestored <= 0) continue;

                                    _initialSlDistances[pos.Id] = slPipsRestored * Symbol.PipSize;
                                    restored++;
                                    break;
                                }
                            }

                            if (restored > 0) Print($"[FlowRSI] Restored initial SL distance for {restored} open position(s) after restart.");
                        }
                    }
                    catch (Exception ex)
                    {
                        if (ShowLogs) Print($"[RestoreInitialSlDistances Parse Error] {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                ScheduleSlRestoreRetry(ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _slRestoreInFlight, 0);
            }
        }

        // Positions.Closed does NOT fire on a partial close, so nothing else reports it.
        // Without this the profit taken at break-even never reaches the DB: the row keeps
        // its original volume and the final close only carries the remainder's P&L.
        private void ReportPartialClose(Position position, double closedLots, double realizedPnl, string reason = "")
        {
            if (RunningMode != RunningMode.RealTime || _httpClient == null || position == null) return;
            try
            {
                int posId = position.Id;
                string posSymbol = position.SymbolName;
                string posSide = position.TradeType.ToString();
                double remainingLots = position.VolumeInUnits / Symbol.LotSize;

                var report = new
                {
                    ctrader_id = posId,
                    bot_id = BotId,
                    action = "partial_close",
                    symbol = posSymbol,
                    side = posSide,
                    closed_volume = Math.Round(closedLots, 2),
                    remaining_volume = Math.Round(remainingLots, 2),
                    realized_pnl = Math.Round(realizedPnl, 2),
                    reason = string.IsNullOrWhiteSpace(reason) ? "Partial close at Break-Even" : reason,
                    account_number = Account.Number.ToString(),
                    account_type = Account.IsLive ? "live" : "demo",
                    account_label = Account.BrokerName,
                    account_balance = Account.Balance,
                    account_currency = _accountCurrency,
                    account_equity = DashboardEquity()
                };

                var json = JsonSerializer.Serialize(report);
                var reportUrl = !string.IsNullOrWhiteSpace(AiReportUrl)
                    ? AiReportUrl.Trim()
                    : ApiUrl.Replace("/trade", "/portfolio/report");

                Task.Run(async () =>
                {
                    string error = await PostReportAsync(reportUrl, json);
                    if (error == null && !ShowLogs) return;
                    BeginInvokeOnMainThread(() =>
                    {
                        if (error == null)
                            Print($"[Portfolio Hub] Reported partial close: #{posId} {closedLots:F2} lots for {realizedPnl:F2}, {remainingLots:F2} lots remaining");
                        else
                            Print($"[Portfolio Hub] Failed to report partial close: #{posId} {closedLots:F2} lots for {realizedPnl:F2}: {error}");
                    });
                });
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ReportPartialClose Error] {ex.Message}");
            }
        }

        private void ReportPositionClosed(Position position, double pnl, string reason = "", double? exitPrice = null, double? pips = null)
        {
            if (RunningMode != RunningMode.RealTime || _httpClient == null || position == null) return;
            try
            {
                // Synchronously pre-capture all values on the Main Thread
                int posId = position.Id;
                string posSymbol = position.SymbolName;
                string posSide = position.TradeType.ToString();
                double posLots = position.VolumeInUnits / Symbol.LotSize;
                double entryPrice = position.EntryPrice;
                double resolvedExitPrice = exitPrice ?? (position.TradeType == TradeType.Buy ? Symbol.Bid : Symbol.Ask);
                double resolvedPips = pips ?? position.Pips;
                double? slPrice = position.StopLoss;
                double? tpPrice = position.TakeProfit;
                string entryTimeStr = position.EntryTime.ToUniversalTime().ToString("o");
                string exitTimeStr = DateTime.UtcNow.ToString("o");
                // The stop distance at entry, so a row the server has to rebuild (open report lost)
                // keeps its risk for the leaderboard. 0 when this run never knew it.
                double initialSlDistance;
                double initialSlPips = _initialSlDistances.TryGetValue(posId, out initialSlDistance)
                    ? Math.Round(initialSlDistance / Symbol.PipSize, 1)
                    : 0.0;

                string accNum = Account.Number.ToString();
                string accType = Account.IsLive ? "live" : "demo";
                string accLabel = Account.BrokerName;
                double accBalance = Account.Balance;
                double accEquity = DashboardEquity();

                var report = new
                {
                    ctrader_id = posId,
                    bot_id = BotId,
                    action = "close",
                    symbol = posSymbol,
                    side = posSide,
                    volume = posLots,
                    entry_price = entryPrice,
                    exit_price = resolvedExitPrice,
                    sl_price = slPrice,
                    tp_price = tpPrice,
                    sl_pips = initialSlPips,
                    pnl = pnl,
                    pips = Math.Round(resolvedPips, 1),
                    reason = string.IsNullOrWhiteSpace(reason) ? "Closed" : reason,
                    entry_time = entryTimeStr,
                    exit_time = exitTimeStr,
                    account_number = accNum,
                    account_type = accType,
                    account_label = accLabel,
                    account_balance = accBalance,
                    account_currency = _accountCurrency,
                    account_equity = accEquity
                };

                var json = JsonSerializer.Serialize(report);
                var reportUrl = !string.IsNullOrWhiteSpace(AiReportUrl)
                    ? AiReportUrl.Trim()
                    : ApiUrl.Replace("/trade", "/portfolio/report");

                Task.Run(async () =>
                {
                    string error = await PostReportAsync(reportUrl, json);
                    if (error == null && !ShowLogs) return;
                    BeginInvokeOnMainThread(() =>
                    {
                        if (error == null)
                            Print($"[Portfolio Hub] Reported position closed: #{posId} {posSide} PnL: {pnl:F2}");
                        else
                            Print($"[Portfolio Hub] Failed to report position closed: #{posId} {posSide} PnL: {pnl:F2}: {error}");
                    });
                });
            }
            catch (Exception ex)
            {
                if (ShowLogs) Print($"[ReportPositionClosed Error] {ex.Message}");
            }
        }
        #endregion
    }
}
