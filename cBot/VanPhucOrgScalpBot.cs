// vanphuc-org: M5 New York opening-range breakout with a Kalman momentum gate.
// The three-state Kalman recurrence is adapted from Apollo's MHLAB_xDEL_Core.mqh.
// Experimental: run one instance per symbol and validate on historical ticks and demo first.
using System;
using System.Globalization;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class VanPhucOrgScalpBot : Robot
    {
        [Parameter("Bot ID", Group = "General", DefaultValue = "vanphuc-org")]
        public string BotId { get; set; }
        [Parameter("Enable Trading", Group = "General", DefaultValue = false)]
        public bool EnableTrading { get; set; }
        [Parameter("OR Minutes (multiple of 5)", Group = "Session", DefaultValue = 15, MinValue = 5, MaxValue = 120)]
        public int OrMinutes { get; set; }
        [Parameter("Entry Window After Open (minutes)", Group = "Session", DefaultValue = 120, MinValue = 10, MaxValue = 360)]
        public int EntryWindowMinutes { get; set; }
        [Parameter("Max Hold (minutes)", Group = "Session", DefaultValue = 90, MinValue = 1, MaxValue = 1440)]
        public int MaxHoldMinutes { get; set; }
        [Parameter("Break Buffer (ATR)", Group = "Signal", DefaultValue = 0.05, MinValue = 0)]
        public double BufferAtr { get; set; }
        [Parameter("Max Extension (ATR)", Group = "Signal", DefaultValue = 0.8, MinValue = 0.01)]
        public double MaxExtensionAtr { get; set; }
        [Parameter("Min Momentum Omega", Group = "Signal", DefaultValue = 0.3, MinValue = 0)]
        public double OmegaThreshold { get; set; }
        [Parameter("Max Opposing Acceleration", Group = "Signal", DefaultValue = 0.3, MinValue = 0)]
        public double AlphaFloor { get; set; }
        [Parameter("Kalman Q", Group = "Signal", DefaultValue = 0.01, MinValue = 0.000001)]
        public double KalmanQ { get; set; }
        [Parameter("Kalman R", Group = "Signal", DefaultValue = 1.0, MinValue = 0.000001)]
        public double KalmanR { get; set; }
        [Parameter("ATR Stop Multiplier", Group = "Risk", DefaultValue = 1.5, MinValue = 0.1)]
        public double StopAtr { get; set; }
        [Parameter("Risk (% balance)", Group = "Risk", DefaultValue = 0.2, MinValue = 0.01, MaxValue = 2)]
        public double RiskPercent { get; set; }
        [Parameter("Max Risk ($)", Group = "Risk", DefaultValue = 100, MinValue = 1)]
        public double MaxRisk { get; set; }
        [Parameter("Max Lots", Group = "Risk", DefaultValue = 1.0, MinValue = 0.01)]
        public double MaxLots { get; set; }
        [Parameter("Max Spread (pips)", Group = "Risk", DefaultValue = 20, MinValue = 0.1)]
        public double MaxSpread { get; set; }
        [Parameter("Take Profit (R)", Group = "Exit", DefaultValue = 3.0, MinValue = 0.1)]
        public double TakeProfitR { get; set; }
        [Parameter("BE Trigger (R)", Group = "Exit", DefaultValue = 0.8, MinValue = 0.1)]
        public double BeTriggerR { get; set; }
        [Parameter("BE + N (pips)", Group = "Exit", DefaultValue = 2.0, MinValue = 0)]
        public double BeOffsetPips { get; set; }
        [Parameter("Staircase Start (R)", Group = "Exit", DefaultValue = 1.5, MinValue = 0.1)]
        public double TrailStartR { get; set; }
        [Parameter("Staircase Step (R)", Group = "Exit", DefaultValue = 0.5, MinValue = 0.05)]
        public double TrailStepR { get; set; }

        private DateTime _lastAttemptSession = DateTime.MinValue;
        private bool _valid;
        private const string RiskPrefix = "vorg:";

        protected override void OnStart()
        {
            _valid = TimeFrame == TimeFrame.Minute5 && OrMinutes % 5 == 0 &&
                     EntryWindowMinutes > OrMinutes && TrailStartR >= BeTriggerR &&
                     TakeProfitR > BeTriggerR && Symbol.PipSize > 0 && Symbol.PipValue > 0;
            if (!_valid) Print("[vanphuc-org] Invalid settings: use M5, aligned OR, entry window > OR and TP > BE; trail start >= BE.");
        }

        // NYSE cash open 09:30 New York, including the US daylight-saving transition.
        private static DateTime SessionOpen(DateTime utc)
        {
            var march = new DateTime(utc.Year, 3, 1);
            var november = new DateTime(utc.Year, 11, 1);
            DateTime dstStart = march.AddDays(((int)DayOfWeek.Sunday - (int)march.DayOfWeek + 7) % 7 + 7).AddHours(7);
            DateTime dstEnd = november.AddDays(((int)DayOfWeek.Sunday - (int)november.DayOfWeek + 7) % 7).AddHours(6);
            bool dst = utc >= dstStart && utc < dstEnd;
            return utc.Date.AddHours(dst ? 13 : 14).AddMinutes(30);
        }

        // OnBar includes the new forming bar, so Last(1) is the just-closed bar.
        protected override void OnBar()
        {
            if (!_valid || !EnableTrading || Bars.Count < 52) return;
            var bar = Bars.Last(1);
            DateTime open = SessionOpen(bar.OpenTime);
            DateTime closeTime = bar.OpenTime.AddMinutes(5);
            if (bar.OpenTime < open.AddMinutes(OrMinutes) || closeTime > open.AddMinutes(EntryWindowMinutes) ||
                Server.Time.Date != open.Date || Server.Time > open.AddMinutes(EntryWindowMinutes) ||
                Server.Time < closeTime || Server.Time > closeTime.AddMinutes(1)) return;
            if (_lastAttemptSession == open || Positions.FindAll(BotId, SymbolName).Length != 0) return;
            if (History.Any(h => h.Label == BotId && h.SymbolName == SymbolName && h.EntryTime >= open)) return;
            if ((Symbol.Ask - Symbol.Bid) / Symbol.PipSize > MaxSpread) return;
            if (!TryRange(open, out double high, out double low)) return;
            if (!Momentum(out double atr, out double omega, out double alpha)) return;
            double close = bar.Close, previous = Bars.ClosePrices.Last(2), buffer = BufferAtr * atr;
            bool buy = previous <= high + buffer && close > high + buffer && close - high <= MaxExtensionAtr * atr && omega > OmegaThreshold && alpha > -AlphaFloor;
            bool sell = previous >= low - buffer && close < low - buffer && low - close <= MaxExtensionAtr * atr && omega < -OmegaThreshold && alpha < AlphaFloor;
            if (buy || sell) Open(buy ? TradeType.Buy : TradeType.Sell, atr, open);
        }

        private bool TryRange(DateTime open, out double high, out double low)
        {
            high = double.MinValue; low = double.MaxValue;
            int found = 0, needed = OrMinutes / 5;
            // Require every expected M5 bar, avoiding a partial opening range after restart.
            for (int i = Bars.Count - 2; i >= 0; i--)
            {
                DateTime t = Bars.OpenTimes[i];
                if (t >= open.AddMinutes(OrMinutes)) continue;
                if (t < open) break;
                if (t != open.AddMinutes((needed - 1 - found) * 5)) return false;
                high = Math.Max(high, Bars.HighPrices[i]); low = Math.Min(low, Bars.LowPrices[i]); found++;
            }
            return found == needed && high > low;
        }

        // Replay 500 closed bars like xDEL; never include the currently forming bar.
        private bool Momentum(out double atr, out double omega, out double alpha)
        {
            atr = omega = alpha = 0;
            int last = Bars.Count - 2, first = Math.Max(0, last - 499);
            if (last - first + 1 < 50 || last < 14) return false;
            double[] x = { Bars.ClosePrices[first], 0, 0 };
            double[,] p = { { 1, 0, 0 }, { 0, 0.01, 0 }, { 0, 0, 0.0001 } };
            for (int n = first + 1; n <= last; n++)
            {
                double px = x[0] + x[1] + 0.5 * x[2], pv = x[1] + x[2], pa = x[2];
                double[,] fp = new double[3, 3], pp = new double[3, 3];
                for (int j = 0; j < 3; j++) { fp[0,j] = p[0,j] + p[1,j] + 0.5 * p[2,j]; fp[1,j] = p[1,j] + p[2,j]; fp[2,j] = p[2,j]; }
                for (int i = 0; i < 3; i++) { pp[i,0] = fp[i,0] + fp[i,1] + 0.5 * fp[i,2]; pp[i,1] = fp[i,1] + fp[i,2]; pp[i,2] = fp[i,2]; }
                pp[0,0] += KalmanQ * 0.001; pp[1,1] += KalmanQ * 0.1; pp[2,2] += KalmanQ;
                double s = Math.Max(1e-10, pp[0,0] + KalmanR), innovation = Bars.ClosePrices[n] - px;
                double[] k = { pp[0,0] / s, pp[1,0] / s, pp[2,0] / s };
                x[0] = px + k[0] * innovation; x[1] = pv + k[1] * innovation; x[2] = pa + k[2] * innovation;
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) p[i,j] = pp[i,j] - k[i] * pp[0,j];
            }
            for (int i = last - 13; i <= last; i++)
                atr += Math.Max(Bars.HighPrices[i] - Bars.LowPrices[i], Math.Max(Math.Abs(Bars.HighPrices[i] - Bars.ClosePrices[i-1]), Math.Abs(Bars.LowPrices[i] - Bars.ClosePrices[i-1])));
            atr /= 14;
            if (atr <= 0) return false;
            double sigma = Math.Max(atr / 10, Symbol.TickSize);
            omega = x[1] / sigma; alpha = x[2] / sigma;
            return !double.IsNaN(omega) && !double.IsInfinity(omega) && !double.IsNaN(alpha) && !double.IsInfinity(alpha);
        }

        private void Open(TradeType side, double atr, DateTime session)
        {
            double sl = StopAtr * atr / Symbol.PipSize;
            double risk = Math.Min(Account.Balance * RiskPercent / 100, MaxRisk);
            double units = Symbol.NormalizeVolumeInUnits(Math.Min(risk / (sl * Symbol.PipValue), Math.Min(MaxLots * Symbol.LotSize, Symbol.VolumeInUnitsMax)), RoundingMode.Down);
            if (units < Symbol.VolumeInUnitsMin || units * sl * Symbol.PipValue > MaxRisk) { Print("[vanphuc-org] Risk or minimum volume prevents entry."); return; }
            _lastAttemptSession = session; // avoid duplicate submissions after an ambiguous error
            string comment = RiskPrefix + sl.ToString("R", CultureInfo.InvariantCulture);
            var result = ExecuteMarketOrder(side, SymbolName, units, BotId, sl, sl * TakeProfitR, comment);
            if (result == null || !result.IsSuccessful) Print("[vanphuc-org] Entry failed: {0}", result?.Error);
        }

        protected override void OnTick()
        {
            foreach (var pos in Positions.FindAll(BotId, SymbolName))
            {
                if ((Server.Time - pos.EntryTime).TotalMinutes >= MaxHoldMinutes)
                {
                    var closed = ClosePosition(pos);
                    if (closed == null || !closed.IsSuccessful) Print("[vanphuc-org] Time exit failed: {0}", closed?.Error);
                    continue;
                }
                if (!_valid || pos.Comment == null || !pos.Comment.StartsWith(RiskPrefix) ||
                    !double.TryParse(pos.Comment.Substring(RiskPrefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out double initialPips) || initialPips <= 0) continue;
                double profitR = pos.Pips / initialPips;
                if (profitR < BeTriggerR) continue;
                double lockedPips = LockedPips(profitR, initialPips, BeOffsetPips, TrailStartR, TrailStepR);
                bool buy = pos.TradeType == TradeType.Buy;
                double raw = pos.EntryPrice + (buy ? 1 : -1) * lockedPips * Symbol.PipSize;
                double target = (buy ? Math.Floor(raw / Symbol.TickSize) : Math.Ceiling(raw / Symbol.TickSize)) * Symbol.TickSize;
                double price = buy ? Symbol.Bid : Symbol.Ask;
                double minDistance = Symbol.MinDistanceType == SymbolMinDistanceType.Percentage ? price * Symbol.MinStopLossDistance / 100 : Symbol.MinStopLossDistance * Symbol.PipSize;
                minDistance = Math.Max(Symbol.TickSize, minDistance);
                if ((buy && target > price - minDistance) || (!buy && target < price + minDistance)) continue;
                if (pos.StopLoss.HasValue && (buy ? target <= pos.StopLoss.Value : target >= pos.StopLoss.Value)) continue;
                var result = pos.ModifyStopLossPrice(target);
                if (result == null || !result.IsSuccessful) Print("[vanphuc-org] Stop update failed: {0}", result?.Error);
            }
        }

        private static double LockedPips(double profitR, double initialPips, double offsetPips, double startR, double stepR)
        {
            return offsetPips + (profitR < startR ? 0 : Math.Floor((profitR - startR) / stepR) * stepR * initialPips);
        }
    }
}
