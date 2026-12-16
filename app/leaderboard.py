"""
Bot Quantitative Performance Leaderboard & Ranking System for AgentFxTrading
=============================================================================
Computes multi-dimensional performance rankings (Composite Quant Score,
Win Rate %, Profit Factor, Net PnL, Tier Badges: Tier S/A/B/C) across all cBots.

Two rankings come out of the same trades:
- the USD ranking scores Net PnL in account currency, so a bot trading bigger lots scores
  higher for the same edge;
- the lot-neutral ranking scores every closed trade over the risk it took (lots x stop
  distance), so position size (often arbitrary on demo accounts) drops out.
Both can be narrowed to a rolling look-back window (LEADERBOARD_PERIODS) or to a custom range of
days (date_range_bounds), and both pull a small sample's score toward the neutral 50
(FULL_SAMPLE_TRADES).
"""

from __future__ import annotations

import datetime
from pathlib import Path
from typing import Dict, Any, List, Optional, Set, Tuple, Union
from app.accounts import FALLBACK_CURRENCY
from app.db import get_db_connection as _get_unified_db
PROJECT_ROOT = Path(__file__).resolve().parent.parent
DB_PATH = PROJECT_ROOT / "portfolio.db"

# Closed trades a score needs before it counts in full. Below that the composite is pulled toward
# the neutral 50 in proportion (3 trades keep 30% of their distance from it): a short run of
# winners has no loss and no drawdown yet, so its PF and Return/DD read as unbounded and score the
# top of both curves; unweighted, three lucky trades would outrank a long, proven record.
FULL_SAMPLE_TRADES = 10

# Points a bot's P&L curve may carry before it is thinned for the dashboard chart (see _downsample):
# enough resolution for a day's trades, small enough to keep the polling payload light.
MAX_CURVE_POINTS = 400

# Rolling look-back windows for the period filter, in days (None = all time). Rolling rather
# than calendar periods: on a Monday morning "this week" would hold almost no trades, and a bot
# whose code just changed should be judged on its last N days whatever the weekday.
LEADERBOARD_PERIODS: Dict[str, Optional[int]] = {
    "1d": 1,
    "1w": 7,
    "1m": 30,
    "6m": 182,
    "1y": 365,
    "all": None,
}

# A custom range is picked as whole days in Vietnam time, the time the dashboard shows. Vietnam
# has no DST, so a fixed offset is exact.
VN_TZ = datetime.timezone(datetime.timedelta(hours=7))
VN_OFFSET_MS = 7 * 3_600_000
DAY_MS = 86_400_000

_DB_TIME_FORMAT = "%Y-%m-%d %H:%M:%S"

# Manual trades carry this bot_id. They have no container to be "running", but the leaderboard
# keeps them: they are the account's own trading record, which the running-bots filter must not
# erase from the P&L statistics.
MANUAL_BOT_ID = "manual"


class InvalidDateRange(ValueError):
    """A custom range with a malformed day, or one that ends before it starts."""


def get_db_connection(db_path: Optional[Union[Path, str]] = None):
    return _get_unified_db(db_path)


def period_start(period: str, now: Optional[datetime.datetime] = None) -> Optional[str]:
    """UTC start of a look-back window, in the positions table's 'YYYY-MM-DD HH:MM:SS' format.

    None for "all" and for an unknown period, which both cover all time.
    """
    days = LEADERBOARD_PERIODS.get(period)
    if days is None:
        return None
    now = now or datetime.datetime.now(datetime.timezone.utc)
    return (now - datetime.timedelta(days=days)).strftime(_DB_TIME_FORMAT)


def _parse_day(value: Optional[str], name: str) -> Optional[datetime.date]:
    if not value:
        return None
    try:
        return datetime.datetime.strptime(value, "%Y-%m-%d").date()
    except (TypeError, ValueError):
        raise InvalidDateRange(f"{name} must be a day as YYYY-MM-DD, got {value!r}") from None


def _vn_midnight_utc(day: datetime.date) -> str:
    """The UTC moment a Vietnam-time day starts, in the positions table's format."""
    try:
        start = datetime.datetime.combine(day, datetime.time(), VN_TZ).astimezone(datetime.timezone.utc)
    except OverflowError:
        raise InvalidDateRange(f"{day.isoformat()} is out of range") from None
    return start.strftime(_DB_TIME_FORMAT)


def date_range_bounds(
    date_from: Optional[str],
    date_to: Optional[str],
    now: Optional[datetime.datetime] = None,
) -> Tuple[Optional[str], Optional[str], bool]:
    """UTC bounds of a range of whole Vietnam-time days, as (start, end, reaches_now).

    Both days are included: ``end`` is the midnight after ``date_to``, itself excluded. A missing
    day leaves that side open (None). ``reaches_now`` is False once the range ended before this
    moment: open positions then stay out, since their floating P&L is today's, not the range's.
    Raises InvalidDateRange on a malformed day or a range that ends before it starts.
    """
    start_day = _parse_day(date_from, "date_from")
    end_day = _parse_day(date_to, "date_to")
    if start_day and end_day and start_day > end_day:
        raise InvalidDateRange("date_from must not be after date_to")
    start = _vn_midnight_utc(start_day) if start_day else None
    if end_day is None:
        return start, None, True
    if end_day == datetime.date.max:
        raise InvalidDateRange(f"{end_day.isoformat()} is out of range")
    end = _vn_midnight_utc(end_day + datetime.timedelta(days=1))
    now = now or datetime.datetime.now(datetime.timezone.utc)
    return start, end, end > now.strftime(_DB_TIME_FORMAT)


def compute_profit_factor(gross_profit: float, gross_loss: float, total_trades: int) -> Optional[float]:
    """Gross profit over gross loss. None means profit with no loss yet, an unbounded PF.

    It used to fall back to the gross profit itself, which tied the value to the money amount:
    three winners worth $0.80 in total read as PF 0.80 and scored as a losing system.
    """
    if gross_loss > 0:
        return round(gross_profit / gross_loss, 2)
    if gross_profit > 0:
        return None
    return 1.0 if total_trades == 0 else 0.0


def _profit_factor_score(profit_factor: Optional[float]) -> float:
    """Non-linear 10-100 curve over PF benchmarks; an unbounded PF (None) scores the top."""
    if profit_factor is None or profit_factor >= 3.0:
        return 100.0
    if profit_factor >= 2.0:
        return 85.0 + (profit_factor - 2.0) * 15.0
    if profit_factor >= 1.2:
        return 70.0 + (profit_factor - 1.2) * 18.75
    if profit_factor >= 1.0:
        return 50.0 + (profit_factor - 1.0) * 100.0
    return max(10.0, profit_factor * 50.0)


def _activity_score(total_trades: int) -> float:
    """Consistency & activity: rewards a statistically meaningful sample, up to 20 trades."""
    return min(100.0, 40.0 + min(total_trades * 3.0, 60.0))


def _sample_weighted(raw_score: float, total_trades: int) -> float:
    """Pull a composite toward the neutral 50 while the sample is under FULL_SAMPLE_TRADES."""
    confidence = min(1.0, total_trades / FULL_SAMPLE_TRADES)
    return 50.0 + (raw_score - 50.0) * confidence


def _classify_tier(composite_score: float, win_rate: float, total_trades: int) -> tuple[str, str, str]:
    """Tier badge, label and color for a composite score."""
    if total_trades == 0:
        # Nothing closed in the window: no evidence either way, so no tier (and ranked last)
        return "UNRATED", "⏳ No trades", "#64748b"
    if (composite_score >= 80.0 and total_trades >= 3) or (win_rate >= 75.0 and total_trades >= 5):
        return "TIER_S", "👑 Tier S (Elite)", "#38bdf8"  # Sky blue / Diamond
    if composite_score >= 68.0:
        return "TIER_A", "🥇 Tier A (Strong)", "#f59e0b"  # Amber / Gold
    if composite_score >= 50.0:
        return "TIER_B", "🥈 Tier B (Moderate)", "#94a3b8"  # Slate / Silver
    return "TIER_C", "⚠️ Tier C (Review)", "#f87171"  # Red / Warning


def calculate_quant_score(
    win_rate: float,
    profit_factor: Optional[float],
    net_pnl: float,
    total_trades: int
) -> tuple[float, str, str, str]:
    """
    Computes Composite Quant Score (0.0 - 100.0) and Tier classification:
    - Win Rate Score (30%): Scaled min(100.0, win_rate * 1.25)
    - Profit Factor Score (30%): Non-linear curve based on PF benchmarks
    - PnL Performance Score (20%): Normalized against baseline
    - Consistency/Activity Score (20%): Rewards statistically significant sample size
    The weighted sum is then pulled toward 50 below FULL_SAMPLE_TRADES closed trades.
    """
    # 1. Win Rate Score (30%)
    score_winrate = min(100.0, max(0.0, win_rate * 1.25))

    # 2. Profit Factor Score (30%)
    score_pf = _profit_factor_score(profit_factor)

    # 3. PnL Performance Score (20%)
    if net_pnl > 0:
        score_pnl = min(100.0, 50.0 + (net_pnl / 100.0) * 50.0)
    else:
        score_pnl = max(10.0, 50.0 - (abs(net_pnl) / 100.0) * 40.0)

    # 4. Consistency & Activity Score (20%)
    score_activity = _activity_score(total_trades)

    composite_score = round(_sample_weighted(
        0.30 * score_winrate + 0.30 * score_pf + 0.20 * score_pnl + 0.20 * score_activity,
        total_trades
    ), 1)
    tier_badge, tier_label, tier_color = _classify_tier(composite_score, win_rate, total_trades)
    return composite_score, tier_badge, tier_label, tier_color


def calculate_lot_neutral_score(
    win_rate: float,
    profit_factor: Optional[float],
    return_dd: Optional[float],
    net_units: float,
    total_trades: int,
) -> tuple[float, str, str, str]:
    """
    Composite Quant Score (0.0 - 100.0) with position size taken out:
    - Win Rate Score (30%): as in calculate_quant_score
    - Profit Factor Score (30%): same curve, fed a PF computed on size-neutral results
      (see _size_neutral_units)
    - Return/Drawdown Score (20%): replaces Net PnL in USD. Net result over the max drawdown of
      the size-neutral equity curve: a ratio of two figures in the same unit, so neither the
      position size nor the symbol's value per lot survives it. None = no drawdown yet.
    - Consistency/Activity Score (20%): as in calculate_quant_score
    The weighted sum is then pulled toward 50 below FULL_SAMPLE_TRADES closed trades.
    """
    score_winrate = min(100.0, max(0.0, win_rate * 1.25))
    score_pf = _profit_factor_score(profit_factor)

    if return_dd is None:
        # No drawdown yet: all profit, or nothing but break-evens
        score_rdd = 100.0 if net_units > 0 else 50.0
    elif return_dd > 0:
        score_rdd = min(100.0, 50.0 + return_dd * 50.0 / 3.0)  # 3x the drawdown scores the top
    else:
        score_rdd = max(10.0, 50.0 + return_dd * 40.0)

    score_activity = _activity_score(total_trades)

    composite_score = round(_sample_weighted(
        0.30 * score_winrate + 0.30 * score_pf + 0.20 * score_rdd + 0.20 * score_activity,
        total_trades
    ), 1)
    tier_badge, tier_label, tier_color = _classify_tier(composite_score, win_rate, total_trades)
    return composite_score, tier_badge, tier_label, tier_color


def _size_neutral_units(trades: List[Dict[str, Any]]) -> Tuple[str, List[float]]:
    """Each closed trade's result with its position size taken out, in the given order, plus
    the basis used.

    "risk": P&L / (lots x stop distance in pips). The bots size by risk (lots = risk money / stop
    distance), so P&L per lot alone would keep the stop distance in: a wide-stop trade, opened
    on fewer lots, would weigh several times a tight-stop one risking the same money. Over the
    risk it is the trade's R-multiple times the symbol's pip value per lot, a constant for one
    bot's symbol that cancels in every ratio scored here.
    "lot": P&L per lot, the fallback when any trade lacks a stop distance (rows from before the
    bots reported one), so one bot's trades never mix the two units.

    `pnl` on a closed row carries every partial-close slice and `volume` is restored to the
    opening size, so both bases cover the whole trade. A row without a volume cannot be
    normalised and is left out.
    """
    basis, rows = _size_neutral_trade_units(trades)
    return basis, [unit for _, unit in rows]


def _size_neutral_trade_units(trades: List[Dict[str, Any]]) -> Tuple[str, List[Tuple[Dict[str, Any], float]]]:
    """Each trade's result with its position size taken out, paired with the trade, plus the
    basis used (see _size_neutral_units)."""
    sized = [t for t in trades if float(t.get("volume") or 0.0) > 0]
    basis = "risk" if sized and all(float(t.get("sl_pips") or 0.0) > 0 for t in sized) else "lot"
    return basis, [
        (t, float(t.get("pnl") or 0.0)
         / (float(t["volume"]) * (float(t["sl_pips"]) if basis == "risk" else 1.0)))
        for t in sized
    ]


def _oldest_first(trades: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    """Closed trades in the order they closed.

    Exit times only have second resolution (a close-all stamps several trades with one) and the
    DB returns ties in no fixed order, so the row id breaks them: otherwise the equity curve, its
    drawdown and the score could change from one refresh to the next with no new trade.
    """
    return sorted(trades, key=lambda t: (str(t.get("exit_time") or t.get("entry_time") or ""), t.get("id") or 0))


def _size_neutral_stats(trades: List[Dict[str, Any]]) -> Dict[str, Any]:
    """PF, payoff and Return/DD on size-neutral results for one bot's closed trades, oldest first.

    Win/loss counts are left to the caller: dividing by a positive size keeps every trade's sign,
    so they equal the USD figures.
    """
    basis, units = _size_neutral_units(trades)
    win_units = [u for u in units if u > 0]
    loss_units = [u for u in units if u < 0]
    gross_profit = sum(win_units)
    gross_loss = abs(sum(loss_units))

    # Max drawdown of the equity curve, measured from the running peak (starting at 0)
    equity = peak = max_dd = 0.0
    for u in units:
        equity += u
        peak = max(peak, equity)
        max_dd = max(max_dd, peak - equity)

    if win_units and loss_units:
        payoff: Optional[float] = round((gross_profit / len(win_units)) / (gross_loss / len(loss_units)), 2)
    elif win_units:
        payoff = None  # no loss to compare against
    else:
        payoff = 0.0

    return {
        "basis": basis,
        "profit_factor": compute_profit_factor(gross_profit, gross_loss, len(units)),
        "payoff_ratio": payoff,
        "net_units": round(equity, 2),
        "max_dd_units": round(max_dd, 2),
        "return_dd": round(equity / max_dd, 2) if max_dd > 0 else None,
    }


def _resolve_scope(
    account_id: str,
    account_type: Optional[str],
    period: str,
    date_from: Optional[str],
    date_to: Optional[str],
) -> Tuple[str, Optional[str], str, List[Any], Optional[str], Optional[str], bool]:
    """Normalise the selection every leaderboard query shares.

    Returns (period, account_type, account_filter, params, since, until, include_open): the
    period name after fallback/normalisation, the mode after the "live"/"demo" account_id
    shorthand, the SQL fragment for the account scope (leading " AND ", or ""), its parameters,
    the UTC window bounds and whether open positions belong in the window.
    Raises InvalidDateRange on a malformed custom range.
    """
    if account_type not in ("live", "demo"):
        account_type = account_id if account_id in ("live", "demo") else None
    if period == "custom" or date_from or date_to:
        period = "custom"
        since, until, include_open = date_range_bounds(date_from, date_to)
    else:
        if period not in LEADERBOARD_PERIODS:
            period = "all"
        since, until, include_open = period_start(period), None, True
    filters: List[str] = []
    params: List[Any] = []
    if account_type:
        filters.append("account_id IN (SELECT account_id FROM accounts WHERE account_type = ? AND is_configured = 1)")
        params.append(account_type)
    if account_id and account_id not in ("all", "live", "demo"):
        filters.append("account_id = ?")
        params.append(account_id)
    account_filter = "".join(f" AND {clause}" for clause in filters)
    return period, account_type, account_filter, params, since, until, include_open


def _closed_bounds(params: List[Any], since: Optional[str], until: Optional[str]) -> Tuple[str, List[Any]]:
    """SQL fragment and parameters keeping the trades closed inside the window.

    A closed row without an exit time falls back to its entry time. Spelled out rather than
    COALESCE(exit_time, entry_time) so each branch can use its column's index.
    """
    closed_params = list(params)
    bounds = [(op, value) for op, value in ((">=", since), ("<", until)) if value]
    if not bounds:
        return "", closed_params
    by_exit = " AND ".join(f"exit_time {op} ?" for op, _ in bounds)
    by_entry = " AND ".join(f"entry_time {op} ?" for op, _ in bounds)
    closed_params += [value for _, value in bounds] * 2
    return f" AND (({by_exit}) OR (exit_time IS NULL AND {by_entry}))", closed_params


def _epoch_ms(value: Any) -> Optional[int]:
    """A positions-table UTC timestamp ('YYYY-MM-DD HH:MM:SS') as epoch milliseconds.

    None when the row carries no usable time: the chart then skips that trade rather than
    placing it at an arbitrary moment.
    """
    if not value:
        return None
    text = str(value).strip().replace("T", " ")[:19]
    try:
        parsed = datetime.datetime.strptime(text, _DB_TIME_FORMAT)
    except ValueError:
        return None
    return int(parsed.replace(tzinfo=datetime.timezone.utc).timestamp() * 1000)


def _vn_day_index(ms: int) -> int:
    """The Vietnam-time day a UTC epoch-ms instant falls in, as a day number since the epoch.

    The dashboard's calendar filters count whole Vietnam-time days (GMT+7), so the chart's day
    buckets use the same boundary; Vietnam has no DST, so the fixed offset is exact.
    """
    return (int(ms) + VN_OFFSET_MS) // DAY_MS


def _vn_day_end_ms(day_index: int) -> int:
    """The UTC instant a Vietnam-time day ends (the midnight after it), in epoch ms."""
    return (int(day_index) + 1) * DAY_MS - VN_OFFSET_MS


def _curve_points(
    trades: List[Dict[str, Any]],
    basis: str,
    start_ms: int,
    end_ms: int,
) -> Tuple[str, List[Dict[str, Any]]]:
    """One cumulative point per Vietnam-time day for one bot, oldest first, plus the basis used.

    Trades are summed by the day they closed in, so a busy session becomes a single day step
    instead of a spike per trade. Days without a trade carry the previous total forward and the
    line still ends at the window's end, which keeps every bot comparable over the same days.
    Each point sits at the day's close (the next Vietnam midnight), clamped to ``end_ms`` for a
    day that is still open or cut short by the window.

    "usd" walks the closed P&L in account currency; "lot" walks the size-neutral result (see
    _size_neutral_trade_units), so the line measures the edge rather than the lot size.
    """
    ordered = _oldest_first(trades)
    if basis == "usd":
        used = "usd"
        values: List[Tuple[Dict[str, Any], float]] = [(t, float(t.get("pnl") or 0.0)) for t in ordered]
    else:
        used, values = _size_neutral_trade_units(ordered)

    first_ms: Optional[int] = None
    daily: Dict[int, float] = {}
    for trade, value in values:
        at = _epoch_ms(trade.get("exit_time") or trade.get("entry_time"))
        if at is None:
            continue
        first_ms = at if first_ms is None else min(first_ms, at)
        day = _vn_day_index(at)
        daily[day] = daily.get(day, 0.0) + value

    if first_ms is None:
        return used, []
    # Start at the window's own clock; all time starts at the midnight before the first trade,
    # so the line leaves 0 on a day boundary like every other point
    start = start_ms if start_ms is not None else _vn_day_end_ms(_vn_day_index(first_ms) - 1)
    if start > end_ms:
        return used, []

    points: List[Dict[str, Any]] = [{"t": start, "v": 0.0}]
    cum = 0.0
    for day in range(_vn_day_index(start), _vn_day_index(end_ms) + 1):
        cum += daily.get(day, 0.0)
        at = min(_vn_day_end_ms(day), end_ms)
        if at <= start:
            # The window starts on this day's close: the baseline already sits there
            points[-1] = {"t": at, "v": round(cum, 2)}
        else:
            points.append({"t": at, "v": round(cum, 2)})
    return used, points


def _flat_curve(start_ms: int, end_ms: int) -> List[Dict[str, Any]]:
    """A zero line on the same daily grid as _curve_points, from ``start_ms`` to ``end_ms``.

    Used for the manual comparison when no manual trade closed in the window: the line (and
    its place in the focus picker) stays, so the user's own trading reads as $0 next to the
    bots instead of vanishing from the chart.
    """
    points: List[Dict[str, Any]] = [{"t": int(start_ms), "v": 0.0}]
    for day in range(_vn_day_index(start_ms), _vn_day_index(end_ms) + 1):
        at = min(_vn_day_end_ms(day), int(end_ms))
        if at > points[-1]["t"]:
            points.append({"t": at, "v": 0.0})
    return points


def _downsample(points: List[Dict[str, Any]], limit: int = MAX_CURVE_POINTS) -> List[Dict[str, Any]]:
    """At most `limit` points, evenly spaced, always keeping the first and the last.

    A long-running bot's full trade list would bloat the payload and the canvas; the shape of
    the curve survives the thinning, and the final cumulative value is never lost.
    """
    if limit < 2 or len(points) <= limit:
        return points
    step = (len(points) - 1) / (limit - 1)
    return [points[round(i * step)] for i in range(limit)]


def _rank(rows: List[Dict[str, Any]], tiebreak: str, by_currency: bool = False) -> Optional[Dict[str, Any]]:
    """Sort in place (bots with closed trades first, then score, then `tiebreak`), number the
    ranks, and return the top bot that has closed trades, if any.

    by_currency, for a money ranking whose rows are in different currencies: each currency's
    rows are ranked on their own, one currency after the other. A score and a P&L counted in
    yen do not compare with ones in dollars, so there is no single top bot (None)."""
    rows.sort(key=lambda x: (x["total_trades"] > 0, x["composite_score"], x[tiebreak]), reverse=True)
    if not by_currency:
        for idx, r in enumerate(rows, start=1):
            r["rank"] = idx
        return rows[0] if rows and rows[0]["total_trades"] > 0 else None
    # Stable: each currency keeps the order above; a row with no currency (no trade) goes last
    rows.sort(key=lambda x: (x.get("currency") is None, x.get("currency") or ""))
    ranks: Dict[Optional[str], int] = {}
    for r in rows:
        ranks[r.get("currency")] = ranks.get(r.get("currency"), 0) + 1
        r["rank"] = ranks[r.get("currency")]
    return None


def _account_currencies(conn) -> Dict[str, str]:
    """account_id -> the deposit currency its cBots report (FALLBACK_CURRENCY until one does)."""
    try:
        rows = conn.execute("SELECT account_id, currency FROM accounts").fetchall()
    except Exception:
        return {}
    return {r[0]: (r[1] or FALLBACK_CURRENCY) for r in rows}


def _money_row(bot_id: Any, trades: List[Dict[str, Any]], open_positions: List[Dict[str, Any]],
               currency: Optional[str]) -> Dict[str, Any]:
    """One row of the money ranking: a bot's results, all in `currency`."""
    total_trades = len(trades)
    wins = [t for t in trades if (t.get("pnl") or 0.0) > 0.0]
    losses = [t for t in trades if (t.get("pnl") or 0.0) < 0.0]
    breakevens = [t for t in trades if (t.get("pnl") or 0.0) == 0.0]
    win_rate = round((len(wins) / total_trades * 100.0), 1) if total_trades > 0 else 0.0

    closed_pnl_usd = round(sum(float(t.get("pnl") or 0.0) for t in trades), 2)
    floating_pnl_usd = round(sum(float(p.get("pnl") or 0.0) for p in open_positions), 2)
    total_pnl_usd = round(closed_pnl_usd + floating_pnl_usd, 2)

    gross_profit = sum(float(t.get("pnl") or 0.0) for t in wins)
    gross_loss = abs(sum(float(t.get("pnl") or 0.0) for t in losses))
    profit_factor = compute_profit_factor(gross_profit, gross_loss, total_trades)

    symbols = list(set([t["symbol"] for t in trades if t.get("symbol")]
                       + [p["symbol"] for p in open_positions if p.get("symbol")]))

    # Composite Quant Score & Tier
    score, tier_badge, tier_label, tier_color = calculate_quant_score(
        win_rate=win_rate,
        profit_factor=profit_factor,
        net_pnl=total_pnl_usd,
        total_trades=total_trades
    )
    return {
        "bot_id": bot_id,
        "bot_name": str(bot_id).replace("_", " ").title(),
        "symbols": symbols,
        "symbol_display": ", ".join(sorted(symbols)) if symbols else "N/A",
        "total_trades": total_trades,
        "total_wins": len(wins),
        "total_losses": len(losses),
        "total_breakevens": len(breakevens),
        "win_rate": win_rate,
        "profit_factor": profit_factor,
        "gross_profit": round(gross_profit, 2),
        "gross_loss": round(gross_loss, 2),
        # The *_usd names predate deposit currencies: the amounts are in `currency`
        "currency": currency,
        "closed_pnl_usd": closed_pnl_usd,
        "floating_pnl_usd": floating_pnl_usd,
        "total_pnl_usd": total_pnl_usd,
        "open_positions_count": len(open_positions),
        "composite_score": score,
        "tier_badge": tier_badge,
        "tier_label": tier_label,
        "tier_color": tier_color
    }


def compute_bot_leaderboard(
    account_id: str = "all",
    db_path: Optional[Path] = None,
    account_type: Optional[str] = None,
    period: str = "all",
    date_from: Optional[str] = None,
    date_to: Optional[str] = None,
    bot_ids: Optional[Set[str]] = None,
) -> Dict[str, Any]:
    """
    Analyzes historical trade outcomes and active positions across all cBots
    to compute ranking scores, win rates, profit factors, and tier badges.

    ``account_type`` scopes the ranking to the trading mode ("live" or "demo" = the
    configured accounts of that mode; None = every configured account). ``account_id``
    narrows further to a single account and "all" ranks everything; passing "live" or
    "demo" as the account_id stays supported as shorthand for the type filter.

    ``period`` (a LEADERBOARD_PERIODS key) keeps what happened inside that rolling window: the
    trades closed in it and the positions opened in it that are still open. An older open
    position's floating P&L mostly built up before the window, so it stays out of the window's
    Net PnL and score. ``date_from``/``date_to`` (YYYY-MM-DD, Vietnam time, both included,
    either may be left open) replace it with a custom range, reported as period "custom"; see
    date_range_bounds, which also says when open positions stay out. The result carries the USD
    ranking under "rankings" and the lot-neutral one under "lot_neutral".

    ``bot_ids``, when given, restricts the ranking to those bots: the caller passes the bot ids
    whose container is still running, so a stopped bot's zero-trade row and its history drop
    out of the table (and the P&L chart). Manual trades are the exception: "manual" has no
    container to be running, so it stays whenever it traded in the window, keeping the account's
    own entries in the statistics. None ranks every known bot, the unfiltered shape the tests and
    a Docker-less install use.
    Raises InvalidDateRange on a malformed custom range.
    """
    period, account_type, account_filter, params, since, until, include_open = _resolve_scope(
        account_id, account_type, period, date_from, date_to)
    conn = get_db_connection(db_path)
    try:
        # 1. Fetch closed trades (closed inside the look-back window or range, if any)
        closed_filter, closed_params = _closed_bounds(params, since, until)
        open_filter, open_params = "", list(params)
        if since:
            open_filter = " AND entry_time >= ?"
            open_params.append(since)
        query_closed = f"""
            SELECT id, bot_id, symbol, side, volume, entry_price, exit_price,
                   pnl, sl_pips, entry_time, exit_time, account_id
            FROM positions
            WHERE status = 'closed'{account_filter}{closed_filter}
            ORDER BY exit_time DESC
        """
        cursor = conn.execute(query_closed, tuple(closed_params))
        closed_trades = [dict(r) for r in cursor.fetchall()]

        # 2. Fetch active positions (opened inside the look-back window or range, if any; none
        # for a range that ended before now)
        open_positions: List[Dict[str, Any]] = []
        if include_open:
            query_open = f"""
                SELECT id, bot_id, symbol, side, volume, entry_price,
                       pnl, entry_time, account_id
                FROM positions
                WHERE status = 'open'{account_filter}{open_filter}
                ORDER BY entry_time DESC
            """
            cursor = conn.execute(query_open, tuple(open_params))
            open_positions = [dict(r) for r in cursor.fetchall()]

        # 3. Known bots: the caller's running set when it filters, else every registered bot and
        # traded bot_id (a stopped container keeps its old trades, so it would linger forever)
        if bot_ids is not None:
            known_bots = set(bot_ids)
            if any(str(t["bot_id"]) == MANUAL_BOT_ID for t in closed_trades) or \
                    any(str(p["bot_id"]) == MANUAL_BOT_ID for p in open_positions):
                known_bots.add(MANUAL_BOT_ID)
        else:
            known_bots = set()
            try:
                cfg_cur = conn.execute("SELECT name FROM cbot_configs")
                for r in cfg_cur.fetchall():
                    known_bots.add(r[0])
            except Exception:
                pass

            for t in closed_trades:
                known_bots.add(t["bot_id"])
            for p in open_positions:
                known_bots.add(p["bot_id"])

        bot_rankings: List[Dict[str, Any]] = []
        lot_neutral_rankings: List[Dict[str, Any]] = []
        currency_of = _account_currencies(conn)

        def money_currency(row: Dict[str, Any]) -> str:
            return currency_of.get(row.get("account_id"), FALLBACK_CURRENCY)

        for b_id in sorted(known_bots):
            # Trades for this bot
            b_trades = [t for t in closed_trades if str(t["bot_id"]) == str(b_id)]
            b_open = [p for p in open_positions if str(p["bot_id"]) == str(b_id)]

            # The money ranking: each row in one currency. Yen and dollars do not add up, so a
            # bot whose trades sit on accounts in two currencies (the manual entries of a JPY and
            # a USD account) gets one row per currency. A bot with no trade has no currency yet.
            codes = sorted({money_currency(r) for r in b_trades + b_open})
            if len(codes) <= 1:
                bot_rankings.append(_money_row(b_id, b_trades, b_open, codes[0] if codes else None))
            else:
                for code in codes:
                    bot_rankings.append(_money_row(
                        b_id,
                        [t for t in b_trades if money_currency(t) == code],
                        [p for p in b_open if money_currency(p) == code],
                        code,
                    ))

            # The lot-neutral ranking counts risk units, not money: one row per bot, any currency
            total_trades = len(b_trades)
            total_wins = sum(1 for t in b_trades if (t.get("pnl") or 0.0) > 0.0)
            total_losses = sum(1 for t in b_trades if (t.get("pnl") or 0.0) < 0.0)
            total_breakevens = total_trades - total_wins - total_losses
            win_rate = round((total_wins / total_trades * 100.0), 1) if total_trades > 0 else 0.0
            symbols = list(set([t["symbol"] for t in b_trades if t.get("symbol")] + [p["symbol"] for p in b_open if p.get("symbol")]))
            symbol_display = ", ".join(sorted(symbols)) if symbols else "N/A"
            bot_name_clean = str(b_id).replace("_", " ").title()

            # Lot-neutral view of the same closed trades (open positions carry no final result).
            # The drawdown walks the equity curve, so it needs them oldest first.
            stats = _size_neutral_stats(_oldest_first(b_trades))
            ln_score, ln_badge, ln_label, ln_color = calculate_lot_neutral_score(
                win_rate=win_rate,
                profit_factor=stats["profit_factor"],
                return_dd=stats["return_dd"],
                net_units=stats["net_units"],
                total_trades=total_trades,
            )
            lot_neutral_rankings.append({
                "bot_id": b_id,
                "bot_name": bot_name_clean,
                "symbols": symbols,
                "symbol_display": symbol_display,
                "total_trades": total_trades,
                "total_wins": total_wins,
                "total_losses": total_losses,
                "total_breakevens": total_breakevens,
                "win_rate": win_rate,
                **stats,
                "composite_score": ln_score,
                "tier_badge": ln_badge,
                "tier_label": ln_label,
                "tier_color": ln_color,
            })

        # The ranking's currency: the one its trades are in, or None when they are in several
        # (a JPY and a USD account). A bot with no trade yet takes the ranking's own currency.
        codes = sorted({r["currency"] for r in bot_rankings if r["currency"]})
        currency = codes[0] if len(codes) == 1 else None
        for r in bot_rankings:
            if r["currency"] is None:
                r["currency"] = currency
        mixed = len(codes) > 1

        # Sort Rankings: bots with closed trades first, then composite_score DESC, then the
        # tiebreak DESC (USD: total_pnl_usd, lot-neutral: win_rate). Mixed currencies rank the
        # money table per currency, with one top bot each.
        top_performer = _rank(bot_rankings, "total_pnl_usd", by_currency=mixed)
        top_performers = ([r for r in bot_rankings if r["rank"] == 1 and r["total_trades"] > 0]
                          if mixed else [top_performer] if top_performer else [])
        lot_neutral_top = _rank(lot_neutral_rankings, "win_rate")

        # Fleet Aggregates. Net P&L is summed per currency; the single figure only when there is
        # one currency (None otherwise: yen plus dollars is a number in no unit).
        fleet_total_trades = sum(r["total_trades"] for r in bot_rankings)
        fleet_total_wins = sum(r["total_wins"] for r in bot_rankings)
        fleet_win_rate = round((fleet_total_wins / fleet_total_trades * 100.0), 1) if fleet_total_trades > 0 else 0.0
        fleet_pnl: Dict[str, float] = {}
        for r in bot_rankings:
            if r["currency"]:
                fleet_pnl[r["currency"]] = fleet_pnl.get(r["currency"], 0.0) + r["total_pnl_usd"]
        fleet_pnl_by_currency = [{"currency": code, "total_pnl": round(v, 2)} for code, v in sorted(fleet_pnl.items())]
        fleet_total_pnl_usd = None if mixed else round(sum(r["total_pnl_usd"] for r in bot_rankings), 2)

        return {
            "calculated_at": datetime.datetime.now().isoformat(),
            "account_id": account_id,
            "account_type": account_type,
            "period": period,
            "period_start": since,
            "period_end": until,
            "includes_open_positions": include_open,
            "full_sample_trades": FULL_SAMPLE_TRADES,
            "total_bots": len(lot_neutral_rankings),   # one per bot; a money row may be per currency
            "fleet_total_trades": fleet_total_trades,
            "fleet_win_rate": fleet_win_rate,
            "currency": currency,
            "fleet_total_pnl_usd": fleet_total_pnl_usd,
            "fleet_pnl_by_currency": fleet_pnl_by_currency,
            "top_performer": top_performer,
            "top_performers": top_performers,
            "rankings": bot_rankings,
            "lot_neutral": {
                "top_performer": lot_neutral_top,
                "rankings": lot_neutral_rankings,
            },
        }
    finally:
        conn.close()


def compute_bot_pnl_curves(
    account_id: str = "all",
    db_path: Optional[Path] = None,
    account_type: Optional[str] = None,
    period: str = "1w",
    date_from: Optional[str] = None,
    date_to: Optional[str] = None,
    basis: str = "usd",
    bot_ids: Optional[Set[str]] = None,
) -> Dict[str, Any]:
    """Cumulative closed P&L per bot, one point per Vietnam-time day, over the ranking's window.

    One series per bot with at least one closed trade in the window, each a list of
    {'t': epoch milliseconds, 'v': cumulative result}, oldest first. Trades are summed by the
    day they closed in (GMT+7, the calendar filters' days) and every day of the window carries a
    point, so a bot's line is a daily equity curve that ends on the same day as the others: the
    last close is clamped to the window's end (or to this moment for an open window). ``basis``
    picks the unit: "usd" (the ranking's USD P&L tab) or "lot" (its lot-neutral tab, walking each
    trade over the risk it took, or per lot when a stop distance is missing). The payload's
    ``unit`` says which one the series are actually in, since bots that lack stop distances fall
    back to "lot" while the others walk "risk".

    Series are ordered by final result, best first, matching the ranking table on screen. A
    window that ends before today keeps its open positions out, as the ranking does, so the
    curve stops at the range's last included instant. ``bot_ids``, when given, keeps only those
    bots (the ones whose container is still running), so the chart drops the lines of bots that
    are off; the "manual" line is always present, since manual trades have no container and are
    still part of the account's record — flat at $0 when none closed in the window, so it stays
    comparable. Raises InvalidDateRange on a bad custom range.
    """
    requested = "lot" if basis == "lot" else "usd"
    period, account_type, account_filter, params, since, until, include_open = _resolve_scope(
        account_id, account_type, period, date_from, date_to)
    conn = get_db_connection(db_path)
    try:
        closed_filter, closed_params = _closed_bounds(params, since, until)
        cursor = conn.execute(f"""
            SELECT id, bot_id, symbol, volume, pnl, sl_pips, entry_time, exit_time, account_id
            FROM positions
            WHERE status = 'closed'{account_filter}{closed_filter}
            ORDER BY exit_time DESC
        """, tuple(closed_params))
        closed_trades = [dict(r) for r in cursor.fetchall()]
        currency_of = _account_currencies(conn)
    finally:
        conn.close()

    by_bot: Dict[str, List[Dict[str, Any]]] = {}
    for trade in closed_trades:
        by_bot.setdefault(str(trade["bot_id"]), []).append(trade)
    if bot_ids is not None:
        by_bot = {bot_id: trades for bot_id, trades in by_bot.items()
                  if bot_id in bot_ids or bot_id == MANUAL_BOT_ID}

    now_ms = int(datetime.datetime.now(datetime.timezone.utc).timestamp() * 1000)
    start_ms = _epoch_ms(since) if since else None
    until_ms = _epoch_ms(until) if until else None
    # A range that ended keeps its last included instant; an open one runs to this moment, so
    # every bot's daily line stops on the same day instead of on its own last trade
    end_ms = min(until_ms - 1, now_ms) if until_ms else now_ms
    series: List[Dict[str, Any]] = []
    units = set()
    for bot_id, all_trades in by_bot.items():
        # Money lines are in their account's currency: a bot trading on a JPY and a USD account
        # gets a line for each. Lot-neutral lines count risk units, so one line per bot.
        if requested == "usd":
            by_code: Dict[Optional[str], List[Dict[str, Any]]] = {}
            for trade in all_trades:
                by_code.setdefault(currency_of.get(trade.get("account_id"), FALLBACK_CURRENCY), []).append(trade)
        else:
            by_code = {None: all_trades}
        for code, bot_trades in sorted(by_code.items(), key=lambda kv: kv[0] or ""):
            used, points = _curve_points(bot_trades, requested, start_ms, end_ms)
            if requested != "usd":
                units.add(used)
            series.append({
                "bot_id": bot_id,
                "bot_name": str(bot_id).replace("_", " ").title(),
                "currency": code,
                "total_trades": len(bot_trades),
                "net": points[-1]["v"] if points else 0.0,
                "basis": used,
                "points": _downsample(points),
            })
    # The currencies of the money lines: several when the scope's accounts are in different
    # ones, and the chart then gives each currency its own axis
    currencies = sorted({s["currency"] for s in series if s["currency"]})

    # Manual is always on the chart when a running-bot filter is active: it has no container,
    # and a window where no manual trade closed still gets a flat $0 line, so the user's own
    # trading stays comparable with the bots instead of vanishing for that period.
    if bot_ids is not None and MANUAL_BOT_ID not in by_bot and by_bot:
        manual_start = start_ms
        if manual_start is None:
            first_ms: Optional[int] = None
            for trades in by_bot.values():
                for trade in trades:
                    at = _epoch_ms(trade.get("exit_time") or trade.get("entry_time"))
                    if at is not None:
                        first_ms = at if first_ms is None else min(first_ms, at)
            if first_ms is not None:
                manual_start = _vn_day_end_ms(_vn_day_index(first_ms) - 1)
        if manual_start is not None and manual_start <= end_ms:
            series.append({
                "bot_id": MANUAL_BOT_ID,
                "bot_name": "Manual",
                # A flat zero: drawn against the first currency's axis when there are several
                "currency": (currencies[0] if currencies else None) if requested == "usd" else None,
                "total_trades": 0,
                "net": 0.0,
                "basis": requested,
                "points": _downsample(_flat_curve(manual_start, end_ms)),
            })

    series.sort(key=lambda s: (-s["net"], s["bot_id"]))
    unit = requested if requested == "usd" else ("risk" if units == {"risk"} else "lot")

    return {
        "calculated_at": datetime.datetime.now().isoformat(),
        "account_id": account_id,
        "account_type": account_type,
        "period": period,
        "period_start": since,
        "period_end": until,
        "includes_open_positions": include_open,
        "basis": requested,
        "unit": unit,
        "currency": currencies[0] if len(currencies) == 1 else None,
        "currencies": currencies,
        "granularity": "day",
        "total_trades": sum(len(trades) for trades in by_bot.values()),
        "total_bots": len(series),
        "series": series,
    }
