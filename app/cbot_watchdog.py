import asyncio
import calendar
import datetime
import json
import logging
import os
import re
import sys
import time
from pathlib import Path
from typing import Dict, List, Optional, Any
from app.docker_manager import docker_manager
from app.market_hours import NEW_YORK_TZ, is_fx_weekend
from app.portfolio import get_portfolio_manager

logger = logging.getLogger("AgentFxTrading.Watchdog")

# ---------------------------------------------------------------------------
# Bar-feed freshness
#
# A TMS/ORB bot pushes one snapshot per closed bar for as long as its own session
# window is open. On 2026-09-14 a broker reconnect re-published the bar series, every
# cBot's OnBarClosed returned early, and 8 bots stopped reporting for 3.5 hours while
# their containers stayed up, logged in, and looked healthy to the login-based checks
# below. record_bot_snapshot() is called by the API server on every snapshot; the loop
# then restarts a bot whose session is open, whose feed was alive, and which has since
# gone quiet for longer than a full bar cycle.
# ---------------------------------------------------------------------------

DEFAULT_STALE_FEED_SECONDS = 2400  # 40 min: > one M15 bar + LLM latency, < two bars
# Three or more bots losing the broker connection in one cycle is an outage, not three
# independent bot faults. Restarting containers then only churns them during maintenance.
MASS_OUTAGE_MIN_BOTS = 3
MAX_OUTAGE_SUPPRESSION_CYCLES = 5  # cycles of skipping restarts during suspected total broker outage
BROKER_CONNECTIVITY_MARKERS = (
    "login retr",
    "reconnect loop",
    "continuous login",
    "connection error",
    "connection has been lost",
)
PERIOD_STALE_FEED_SECONDS: Dict[str, int] = {
    "m1": 300,      # 5 min
    "m5": 900,      # 15 min
    "m15": 2400,    # 40 min (> 1 M15 bar, < 2 bars)
    "m30": 4200,    # 70 min
    "h1": 7200,     # 120 min (> 1 H1 bar, < 2 bars)
    "h4": 21600,    # 360 min
}


_snapshot_seen_at: Dict[str, float] = {}


def record_bot_snapshot(bot_key: str) -> None:
    """Stamp a snapshot received from `bot_key` ("<account_id>/<bot_id>")."""
    _snapshot_seen_at[bot_key] = time.time()


def reset_snapshot_telemetry() -> None:
    """Forget every recorded snapshot and tick (used by tests)."""
    _snapshot_seen_at.clear()
    _tick_seen_at.clear()
    _tick_run_since.clear()
    _bar_seen.clear()
    _bar_advanced_at.clear()


def last_snapshot_for(bot_id: str) -> Optional[float]:
    """Newest snapshot timestamp for `bot_id`, whichever account reported it.

    Keys are normally "<account_id>/<bot_id>", but a bot without an account in its payload
    (MTF) records a synthetic scope. Accept a bare id as well so both shapes match.
    """
    hits = [
        t for key, t in _snapshot_seen_at.items()
        if key == bot_id or key.endswith(f"/{bot_id}")
    ]
    return max(hits) if hits else None


# ---------------------------------------------------------------------------
# Bar heartbeat for all-day bots (FlowRSI, Judas)
#
# They have no session window and call /trade only when a setup or a filter allows it: a Judas
# bot sat silent 5-7 h on 2026-09-23, and FlowRSI skips the call on news, a wide spread or a
# tripped circuit breaker. Their tick frames carry `last_bar` instead - the last bar the bot
# handled - so a bot whose ticks keep flowing while that stops advancing has a stalled bar
# pipeline. Ticks stop when the market does, so a closed market never looks stalled.
# Keyed by bot_id alone: the /ws/cbot frames carry no account.
# ---------------------------------------------------------------------------

TICK_GAP_SECONDS = 300  # a longer gap ends the tick run: market closed, or the bot was down

_tick_seen_at: Dict[str, float] = {}
_tick_run_since: Dict[str, float] = {}
_bar_seen: Dict[str, str] = {}
_bar_advanced_at: Dict[str, float] = {}


def record_bot_tick(bot_id: str, last_bar: Optional[str], now: Optional[float] = None) -> None:
    """Stamp a tick frame from `bot_id`, with the last bar it handled when the bot reports one."""
    now = time.time() if now is None else now
    previous = _tick_seen_at.get(bot_id)
    if previous is None or now - previous > TICK_GAP_SECONDS:
        _tick_run_since[bot_id] = now
    _tick_seen_at[bot_id] = now
    if last_bar and _bar_seen.get(bot_id) != last_bar:
        _bar_seen[bot_id] = last_bar
        _bar_advanced_at[bot_id] = now


def parse_bot_id(run_command: Optional[str]) -> str:
    """The --BotId a bot's docker run command passes, or "" when absent."""
    m = re.search(r'--BotId=("?)([^"\s\\]+)\1', run_command or "")
    return m.group(2) if m else ""

def parse_period(run_command: Optional[str]) -> str:
    """The --period a bot's docker run command passes, or 'm15' when absent."""
    m = re.search(r'--period=("?)([^"\s\\]+)\1', run_command or "")
    return m.group(2).lower() if m else "m15"



def parse_session_params(run_command: Optional[str]) -> Optional[Dict[str, Any]]:
    """Extract the per-bar session window from a bot's docker run command.

    Returns None for bots that run no bar cycle (the Judas sweep bots carry no
    --OrbStartHour/--SessionEndHour) or when the command cannot be parsed.
    Supports both AiAgentBot (--OrbStartHour/--SessionEndHour) and
    OrbBot (--SessionOpenHourWinterUtc/--EodFlattenHourWinterUtc).
    """
    if not run_command:
        return None

    def number(key: str) -> Optional[int]:
        m = re.search(rf'--{key}=("?)(-?\d+)\1', run_command)
        return int(m.group(2)) if m else None

    def text(key: str) -> str:
        m = re.search(rf'--{key}=("?)([^"\s\\]+)\1', run_command)
        return m.group(2) if m else ""

    start_hour = number("OrbStartHour")
    end_hour = number("SessionEndHour")
    start_minute = number("OrbStartMinute") or 0
    end_minute = number("SessionEndMinute") or 0
    session_name = text("SessionName")
    dst_rule = text("SessionDstRule") or "None"

    if start_hour is None or end_hour is None:
        # Check OrbBot parameter format
        start_hour = number("SessionOpenHourWinterUtc")
        end_hour = number("EodFlattenHourWinterUtc")
        start_minute = number("SessionOpenMinute") or 0
        end_minute = number("EodFlattenMinute") or 0
        if not session_name:
            session_name = "ORB"

    if start_hour is None or end_hour is None:
        return None

    return {
        "bot_id": parse_bot_id(run_command),
        "session_name": session_name or "unknown",
        "start_hour": start_hour,
        "start_minute": start_minute,
        "end_hour": end_hour,
        "end_minute": end_minute,
        "dst_rule": dst_rule,
    }

def _nth_sunday(year: int, month: int, n: int) -> datetime.date:
    first = datetime.date(year, month, 1)
    return first + datetime.timedelta(days=(6 - first.weekday()) % 7 + (n - 1) * 7)


def _last_sunday(year: int, month: int) -> datetime.date:
    last = datetime.date(year, month, calendar.monthrange(year, month)[1])
    return last - datetime.timedelta(days=(last.weekday() + 1) % 7)


def _adjusted_hour(now_utc: datetime.datetime, base_hour: int, dst_rule: str) -> int:
    """Port of AiAgentBot.GetAdjustedHour: keep the local open hour, express it in UTC."""
    if dst_rule not in ("US", "Europe") or base_hour == 0:
        return base_hour

    year = now_utc.year
    if dst_rule == "US":
        # 2nd Sunday of March -> 1st Sunday of November
        start = datetime.datetime.combine(_nth_sunday(year, 3, 2), datetime.time(7), tzinfo=datetime.timezone.utc)
        end = datetime.datetime.combine(_nth_sunday(year, 11, 1), datetime.time(6), tzinfo=datetime.timezone.utc)
    else:
        # Last Sunday of March -> last Sunday of October
        start = datetime.datetime.combine(_last_sunday(year, 3), datetime.time(1), tzinfo=datetime.timezone.utc)
        end = datetime.datetime.combine(_last_sunday(year, 10), datetime.time(1), tzinfo=datetime.timezone.utc)

    is_dst = start <= now_utc < end
    return (base_hour - 1) % 24 if is_dst else base_hour


def is_broker_connectivity_reason(reason: str) -> bool:
    """True when a health reason describes the broker link, not a broken cBot instance."""
    text = (reason or "").lower()
    return any(marker in text for marker in BROKER_CONNECTIVITY_MARKERS)


def is_forex_weekend(now_utc: datetime.datetime) -> bool:
    """FX is shut: Friday 17:00 to Sunday 17:00 New York, the dashboard's own weekend.

    In New York time, not fixed UTC hours: in winter the market stays open until 22:00 UTC on
    Friday, and on Sunday it is still shut at 21:30 UTC when the weekend sleep starts the bots
    again, so their login loop until the reopen is not taken for a stuck bot.
    """
    return is_fx_weekend(now_utc)


# ---------------------------------------------------------------------------
# Weekend sleep
#
# While the market is shut, the broker's servers go down for maintenance and every cTrader CLI
# logs back in every few seconds until they return: the weekend of 2026-12-12 logged about 3,300
# login attempts per container (~46,000 for 14 bots) against an account with nothing to trade.
# The watchdog stops the bots after the Friday close and starts the same containers again before
# the Sunday reopen. No cBot closes positions in OnStop: open positions keep their broker-side
# SL/TP and the bots adopt them again on start. The window is in New York time, so it follows
# US DST the way the market's own close and reopen do.
# ---------------------------------------------------------------------------

NEW_YORK = NEW_YORK_TZ
WEEKEND_SLEEP_FROM = datetime.time(17, 10)  # Friday: FX, gold and US indices close at 17:00 NY
WEEKEND_WAKE_AT = datetime.time(16, 30)     # Sunday: FX reopens at 17:00 NY; 30 min to log in
WEEKEND_SLEEP_STATE_PATH = Path(__file__).resolve().parent.parent / "data" / "weekend_sleep.json"
# Crypto trades through the weekend: a bot on one of these symbols is left running.
CRYPTO_SYMBOL_PREFIXES = ("BTC", "ETH", "LTC", "XRP", "SOL", "BCH", "DOGE", "ADA")


def weekend_sleep_key(now_utc: datetime.datetime) -> Optional[str]:
    """The Friday (New York date, ISO) of the weekend sleep window `now_utc` is in, else None."""
    ny = now_utc.astimezone(NEW_YORK)
    weekday, clock = ny.weekday(), ny.time()
    asleep = (
        (weekday == 4 and clock >= WEEKEND_SLEEP_FROM)
        or weekday == 5
        or (weekday == 6 and clock < WEEKEND_WAKE_AT)
    )
    if not asleep:
        return None
    return (ny.date() - datetime.timedelta(days=weekday - 4)).isoformat()


def trades_through_weekend(run_command: Optional[str]) -> bool:
    """True when the bot's --symbol is a crypto pair, which keeps trading on Saturday and Sunday.

    Takes the flag as `--symbol=BTCUSD` or `--symbol BTCUSD`, quoted or not."""
    m = re.search(r'--symbol(?:=|\s+)("?)([^"\s\\]+)\1', run_command or "", re.IGNORECASE)
    return bool(m) and m.group(2).upper().startswith(CRYPTO_SYMBOL_PREFIXES)


def active_session_start(params: Dict[str, Any], now_utc: datetime.datetime) -> Optional[datetime.datetime]:
    """UTC start of the session instance open at `now_utc`, or None when outside the window.

    Mirrors AiAgentBot.GetSessionInfo, including the 9h fallback when SessionEndHour is 0.
    """
    start_hour = _adjusted_hour(now_utc, params["start_hour"], params["dst_rule"])
    end_hour = _adjusted_hour(now_utc, params["end_hour"], params["dst_rule"])

    start_minute = params.get("start_minute", 0)
    start_minutes = start_hour * 60 + start_minute
    end_minutes = end_hour * 60 + params["end_minute"]
    if params["end_hour"] == 0:
        end_minutes = start_minutes + 540
    overnight = start_minutes > end_minutes
    now_minutes = now_utc.hour * 60 + now_utc.minute
    if overnight:
        is_active = now_minutes >= start_minutes or now_minutes < end_minutes
    else:
        is_active = start_minutes <= now_minutes < end_minutes
    if not is_active:
        return None

    day = now_utc.date()
    if overnight and now_minutes < end_minutes:
        day -= datetime.timedelta(days=1)
    return datetime.datetime.combine(day, datetime.time(start_hour, start_minute), tzinfo=datetime.timezone.utc)
import time
from typing import Dict, List, Optional, Any
from app.docker_manager import docker_manager
from app.portfolio import get_portfolio_manager

logger = logging.getLogger("AgentFxTrading.Watchdog")

class CbotWatchdog:
    """
    Automatic Health Monitor & Self-Healing Watchdog for cTrader cBot containers.
    Detects unrecovered broker disconnection and login failure loops,
    automatically restarting affected containers with rate-limiting and backoff.
    """

    def __init__(
        self,
        check_interval_seconds: int = 60,
        cooldown_seconds: int = 120,
        max_restarts_in_window: int = 3,
        window_seconds: int = 600,
        backoff_cooldown_seconds: int = 300,
        stale_feed_seconds: int = DEFAULT_STALE_FEED_SECONDS,
        weekend_sleep_state: Optional[Path] = None
    ):
        self.check_interval_seconds = check_interval_seconds
        self.cooldown_seconds = cooldown_seconds
        self.max_restarts_in_window = max_restarts_in_window
        self.window_seconds = window_seconds
        self.backoff_cooldown_seconds = backoff_cooldown_seconds
        self.stale_feed_seconds = stale_feed_seconds
        # Where the weekend sleep remembers the containers it stopped; None turns the sleep off.
        self.weekend_sleep_state = weekend_sleep_state
        self._sleep_state: Optional[Dict[str, Any]] = None

        # Per-bot restart timestamps: bot_name -> list of float timestamps
        self._restart_history: Dict[str, List[float]] = {}
        # Stall episode already healed: bot_name -> session start (session bots) or the bar the
        # bot was stuck on (all-day bots)
        self._stale_healed: Dict[str, Any] = {}
        # Recent healing events (max 50)
        self._recent_events: List[Dict[str, Any]] = []
        self._is_running = False
        self._last_check_time: Optional[float] = None
        # Health verdict from the latest cycle: bot_name -> check_cbot_health() result. /api/bots
        # serves this instead of re-reading every container's logs on each 10 s dashboard poll.
        self._last_health: Dict[str, Dict[str, Any]] = {}
        self._broker_outage_cycles: int = 0

    def _now_gmt7_str(self) -> str:
        dt = datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(hours=7)
        return dt.strftime("%Y-%m-%d %H:%M:%S")

    def _can_restart(self, name: str) -> tuple[bool, str]:
        now = time.time()
        history = self._restart_history.get(name, [])
        # Prune older than window_seconds
        history = [t for t in history if now - t <= self.window_seconds]
        self._restart_history[name] = history

        if not history:
            return True, "OK"

        last_restart = history[-1]
        elapsed_since_last = now - last_restart

        if len(history) >= self.max_restarts_in_window:
            if elapsed_since_last < self.backoff_cooldown_seconds:
                remaining = int(self.backoff_cooldown_seconds - elapsed_since_last)
                return False, f"Backoff active ({len(history)} restarts in 10m). Wait {remaining}s"
        elif elapsed_since_last < self.cooldown_seconds:
            remaining = int(self.cooldown_seconds - elapsed_since_last)
            return False, f"Cooldown active. Wait {remaining}s"

        return True, "OK"

    def _record_restart(self, name: str, reason: str, success: bool, message: str):
        now = time.time()
        if name not in self._restart_history:
            self._restart_history[name] = []
        self._restart_history[name].append(now)
        self._record_event(name, reason, success, message)

    def _record_event(self, name: str, reason: str, success: bool, message: str):
        event = {
            "timestamp": self._now_gmt7_str(),
            "bot_name": name,
            "reason": reason,
            "success": success,
            "message": message
        }
        self._recent_events.insert(0, event)
        if len(self._recent_events) > 50:
            self._recent_events.pop()

    def check_and_heal(self, now_utc: Optional[datetime.datetime] = None) -> List[Dict[str, Any]]:
        """
        Inspect all configured cBots and auto-heal any stuck containers.
        Returns list of actions taken.
        """
        self._last_check_time = time.time()
        actions = []

        if not docker_manager.is_available:
            return actions

        pm = get_portfolio_manager()
        configs = pm.get_cbot_configs()
        if now_utc is None:
            now_utc = datetime.datetime.now(datetime.timezone.utc)
        weekend = is_forex_weekend(now_utc)
        # Before the health checks: a container it stops reads as exited below, so it is not healed.
        self._weekend_sleep(configs, now_utc)

        fresh_health: Dict[str, Dict[str, Any]] = {}
        for config in configs:
            name = config["name"]
            try:
                fresh_health[name] = docker_manager.check_cbot_health(name)
            except Exception as e:
                logger.error(f"[CBOT WATCHDOG] Error checking bot '{name}': {e}")

        # Broker maintenance (weekend close, cTrader deploy) takes every bot down at once.
        # Restarting each container turns one outage into a restart storm; the bots reconnect
        # by themselves once the broker is back.
        connectivity = [
            name for name, health in fresh_health.items()
            if health.get("stuck") and is_broker_connectivity_reason(health.get("reason", ""))
        ]
        healthy_running = [
            name for name, health in fresh_health.items()
            if health.get("status") == "running" and health.get("healthy") and not health.get("stuck")
        ]
        # A mass outage is only suspected if multiple bots disconnect AND no running bots
        # are healthy. If other bots are healthy, the broker is reachable and individual
        # bot reconnect/login errors must be auto-healed.
        is_mass_disconnect = len(connectivity) >= MASS_OUTAGE_MIN_BOTS and len(healthy_running) == 0

        if is_mass_disconnect:
            self._broker_outage_cycles += 1
            if self._broker_outage_cycles <= MAX_OUTAGE_SUPPRESSION_CYCLES:
                broker_outage = True
                logger.warning(
                    f"[CBOT WATCHDOG] Broker connectivity outage suspected "
                    f"({len(connectivity)} bots: {', '.join(sorted(connectivity))}, "
                    f"0 healthy bots, cycle {self._broker_outage_cycles}/{MAX_OUTAGE_SUPPRESSION_CYCLES}). "
                    f"Skipping restarts this cycle."
                )
            else:
                broker_outage = False
                logger.warning(
                    f"[CBOT WATCHDOG] Broker connectivity outage persisted for {self._broker_outage_cycles} cycles "
                    f"(>{MAX_OUTAGE_SUPPRESSION_CYCLES}m). Allowing rate-limited auto-healing restarts."
                )
        else:
            self._broker_outage_cycles = 0
            broker_outage = False
        for config in configs:
            name = config["name"]
            try:
                health = fresh_health.get(name)
                if not health or health.get("status") != "running":
                    continue

                reason = health.get("reason", "")
                # Only heal running containers that are stuck. A weekend reconnect loop is
                # the market being closed, not a bot that needs a new process.
                if health.get("stuck"):
                    if is_broker_connectivity_reason(reason) and (weekend or broker_outage):
                        logger.info(
                            f"[CBOT WATCHDOG] Leaving '{name}' alone: {reason} "
                            f"({'weekend' if weekend else 'broker outage'})."
                        )
                        continue
                    self._restart_bot(name, reason, actions)
                    continue

                if broker_outage:
                    continue
                feed_reason = self._stale_feed_reason(name, config.get("run_command"), now_utc)
                if feed_reason:
                    self._restart_bot(name, feed_reason, actions)

            except Exception as e:
                logger.error(f"[CBOT WATCHDOG] Error checking bot '{name}': {e}")

        self._last_health = fresh_health   # whole-dict swap: readers on request threads never see a partial cycle
        return actions

    def last_health(self, name: str) -> Optional[Dict[str, Any]]:
        """check_cbot_health() result for `name` from the latest cycle, or None before the first one."""
        return self._last_health.get(name)

    def _load_sleep_state(self) -> Dict[str, Any]:
        if self._sleep_state is None:
            self._sleep_state = {}
            if self.weekend_sleep_state is not None:
                try:
                    self._sleep_state = json.loads(Path(self.weekend_sleep_state).read_text())
                except FileNotFoundError:
                    pass
                except Exception as e:
                    logger.error(f"[CBOT WATCHDOG] Unreadable weekend sleep state {self.weekend_sleep_state}: {e}")
        return self._sleep_state

    def _save_sleep_state(self, state: Dict[str, Any]) -> None:
        self._sleep_state = state
        path = Path(self.weekend_sleep_state)
        try:
            path.parent.mkdir(parents=True, exist_ok=True)
            tmp = path.with_suffix(".tmp")
            tmp.write_text(json.dumps(state, indent=2))
            tmp.replace(path)
        except Exception as e:
            logger.error(f"[CBOT WATCHDOG] Could not save weekend sleep state {path}: {e}")

    def _weekend_sleep(self, configs: List[Dict[str, Any]], now_utc: datetime.datetime) -> None:
        """Stop the bots for the market's weekend and start them again before the reopen.

        The state file names the containers the watchdog stopped, so a service restart
        mid-weekend neither stops a bot someone started by hand nor forgets to start the others.
        A stop or start that fails is retried next cycle. The file is written before the first
        stop and after each one, so a restart part-way through the stops loses none of them.
        """
        if self.weekend_sleep_state is None:
            return

        key = weekend_sleep_key(now_utc)
        state = self._load_sleep_state()
        by_name = {config["name"]: config for config in configs}
        stopped: List[str] = list(state.get("stopped", []))
        pending: List[str] = list(state.get("pending", []))

        if key:
            if state.get("weekend") != key:
                running = docker_manager.running_container_names()
                pending = sorted(
                    name for name, config in by_name.items()
                    if name in running and not trades_through_weekend(config.get("run_command"))
                )
                logger.info(
                    f"[CBOT WATCHDOG] Market closed for the weekend: stopping {len(pending)} bot(s) "
                    f"until Sunday {WEEKEND_WAKE_AT:%H:%M} New York time."
                )
                # The plan goes to disk before the first stop. After a restart the running
                # containers no longer include the ones already stopped, so the plan, not
                # them, says which bots are still to stop.
                self._save_sleep_state({"weekend": key, "stopped": list(stopped), "pending": list(pending)})
            for name in list(pending):
                result = docker_manager.stop_container(name)
                message = result.get("message", "")
                if result.get("success"):
                    pending.remove(name)
                    if name not in stopped:
                        stopped.append(name)
                    logger.info(f"[CBOT WATCHDOG] Weekend sleep: stopped '{name}'.")
                    self._record_event(name, "Weekend sleep: market closed", True, message)
                elif "not found" in message.lower():
                    pending.remove(name)   # removed meanwhile: nothing to start on Sunday
                else:
                    logger.error(f"[CBOT WATCHDOG] Weekend sleep: could not stop '{name}': {message}")
                    continue   # stays pending: retried next cycle
                # Saved after every stop, not once at the end: a restart between two stops must
                # still find this bot among the ones to start on Sunday.
                self._save_sleep_state({"weekend": key, "stopped": list(stopped), "pending": list(pending)})
            return

        if stopped or pending:
            still_stopped = []
            # A bot whose stop kept failing is started as well if it is down by now (the stop
            # went through late, or it exited on its own): nothing else brings it back.
            for name in stopped + [name for name in pending if name not in stopped]:
                config = by_name.get(name)
                if config is None:
                    logger.info(f"[CBOT WATCHDOG] Weekend wake: '{name}' has no config any more, not starting it.")
                    continue
                if docker_manager.get_container_status(name).get("status") == "running":
                    continue   # someone started it already
                result = docker_manager.start_container(name, config.get("run_command") or "")
                message = result.get("message", "")
                if result.get("success"):
                    logger.info(f"[CBOT WATCHDOG] Weekend wake: started '{name}'.")
                else:
                    still_stopped.append(name)
                    logger.error(f"[CBOT WATCHDOG] Weekend wake: could not start '{name}': {message}")
                self._record_event(name, "Weekend wake: market reopening", bool(result.get("success")), message)
            self._save_sleep_state({"weekend": state.get("weekend"), "stopped": still_stopped, "pending": []})

    def _restart_bot(self, name: str, reason: str, actions: List[Dict[str, Any]]) -> None:
        """Restart `name` unless rate-limited, then record the healing event."""
        can_restart, limit_reason = self._can_restart(name)

        if not can_restart:
            logger.warning(
                f"[CBOT WATCHDOG] Bot '{name}' is stalled ({reason}) "
                f"but restart rate-limited: {limit_reason}"
            )
            return

        logger.warning(
            f"[CBOT WATCHDOG] Auto-healing bot '{name}' -> "
            f"Reason: {reason}. Triggering restart..."
        )

        res = docker_manager.restart_container(name, timeout=15)
        success = res.get("success", False)
        msg = res.get("message", "")

        if success:
            logger.info(
                f"[CBOT WATCHDOG] Bot '{name}' successfully restarted and recovered."
            )
        else:
            logger.error(
                f"[CBOT WATCHDOG] Failed to restart bot '{name}': {msg}"
            )

        self._record_restart(name, reason, success, msg)
        actions.append({
            "name": name,
            "reason": reason,
            "success": success,
            "message": msg
        })

    def _stale_feed_reason(
        self,
        name: str,
        run_command: Optional[str],
        now_utc: Optional[datetime.datetime] = None
    ) -> Optional[str]:
        """Reason when a running bot stopped pushing bar snapshots mid-session, else None.

        A cBot pushes a snapshot per closed bar only while its own session window is
        open, so silence only means something inside that window and outside the FX
        weekend. A per-session latch keeps a broker holiday (everyone legitimately
        silent) from turning into a restart loop. Bots without a session window are
        judged by their bar heartbeat instead (_bar_stall_reason).
        """
        if now_utc is None:
            now_utc = datetime.datetime.now(datetime.timezone.utc)

        params = parse_session_params(run_command)
        if params is None:
            return self._bar_stall_reason(name, run_command, now_utc)
        if not params["bot_id"]:
            return None

        if is_forex_weekend(now_utc):
            return None

        session_start = active_session_start(params, now_utc)
        if session_start is None:
            return None

        last_seen = last_snapshot_for(params["bot_id"])
        if last_seen is None:
            return None

        silence = now_utc.timestamp() - last_seen
        if silence <= self.stale_feed_seconds:
            return None

        if self._stale_healed.get(name) == session_start:
            return None
        self._stale_healed[name] = session_start

        return (
            f"No bar snapshot for {silence / 60:.0f} min during the "
            f"'{params['session_name']}' session (bar cycle is M15)"
        )

    def _bar_stall_reason(self, name: str, run_command: Optional[str],
                          now_utc: datetime.datetime) -> Optional[str]:
        """Reason when an all-day bot keeps streaming ticks but handles no bar, else None.

        The clock starts at the later of the last bar advance and the start of the current
        tick run, so the first bar after a market reopen gets its full allowance. Latched on
        the bar the bot is stuck on: a restarted bot still warming up is not restarted again.
        """
        bot_id = parse_bot_id(run_command)
        if not bot_id or bot_id not in _bar_seen:
            return None
        # FlowRSI also sends a tick frame from OnTimer every 10 s, so ticks keep "flowing" after
        # the Friday close: on 2026-12-11 that restarted it two hours into the weekend.
        if is_forex_weekend(now_utc):
            return None

        now = now_utc.timestamp()
        if now - _tick_seen_at[bot_id] > TICK_GAP_SECONDS:
            return None

        period = parse_period(run_command)
        stale_limit = PERIOD_STALE_FEED_SECONDS.get(period, self.stale_feed_seconds)
        silence = now - max(_bar_advanced_at[bot_id], _tick_run_since[bot_id])
        if silence <= stale_limit:
            return None

        stuck_on = _bar_seen[bot_id]
        if self._stale_healed.get(name) == stuck_on:
            return None
        self._stale_healed[name] = stuck_on

        return (
            f"Ticks streaming for {silence / 60:.0f} min but no bar handled since {stuck_on} "
            f"(bar cycle is {period.upper()})"
        )

    async def run_loop(self):
        """Background monitoring loop."""
        self._is_running = True
        logger.info(
            f"[CBOT WATCHDOG] Started cBot Watchdog service "
            f"(interval={self.check_interval_seconds}s, cooldown={self.cooldown_seconds}s)"
        )

        while self._is_running:
            try:
                # Run inspection in thread to avoid blocking event loop on docker IO
                await asyncio.to_thread(self.check_and_heal)
            except asyncio.CancelledError:
                break
            except Exception as e:
                logger.error(f"[CBOT WATCHDOG] Unexpected error in loop: {e}")

            try:
                await asyncio.sleep(self.check_interval_seconds)
            except asyncio.CancelledError:
                break

        logger.info("[CBOT WATCHDOG] cBot Watchdog service stopped.")

    def stop(self):
        self._is_running = False

    def get_status(self) -> Dict[str, Any]:
        """Status summary for dashboard API."""
        return {
            "is_running": self._is_running,
            "check_interval_seconds": self.check_interval_seconds,
            "stale_feed_seconds": self.stale_feed_seconds,
            # Age of the last snapshot per bot, so the detector is observable from the dashboard.
            "feed_telemetry": {
                key: round(time.time() - seen_at, 1) for key, seen_at in _snapshot_seen_at.items()
            },
            # All-day bots: the last bar each one handled, how long ago it advanced, last tick age.
            "bar_telemetry": {
                bot_id: {
                    "last_bar": last_bar,
                    "bar_age": round(time.time() - _bar_advanced_at[bot_id], 1),
                    "tick_age": round(time.time() - _tick_seen_at[bot_id], 1),
                }
                for bot_id, last_bar in _bar_seen.items()
            },
            "last_check": datetime.datetime.fromtimestamp(
                self._last_check_time, tz=datetime.timezone.utc
            ).astimezone(datetime.timezone(datetime.timedelta(hours=7))).strftime("%Y-%m-%d %H:%M:%S")
            if self._last_check_time else None,
            "recent_events": self._recent_events[:10],
            "total_healed_events": len(self._recent_events),
            "weekend_sleep": self._sleep_status(),
        }

    def _sleep_status(self) -> Dict[str, Any]:
        state = self._load_sleep_state()
        return {
            "enabled": self.weekend_sleep_state is not None,
            "asleep": weekend_sleep_key(datetime.datetime.now(datetime.timezone.utc)) is not None,
            "window": f"Fri {WEEKEND_SLEEP_FROM:%H:%M} - Sun {WEEKEND_WAKE_AT:%H:%M} America/New_York",
            "stopped": state.get("stopped", []),
            "pending": state.get("pending", []),
        }


def _weekend_sleep_enabled() -> bool:
    # Never under pytest: a test that runs the app's lifespan would stop the machine's real bots.
    if "pytest" in sys.modules:
        return False
    return os.getenv("WEEKEND_SLEEP", "true").strip().lower() not in ("0", "false", "no", "off")


cbot_watchdog = CbotWatchdog(
    weekend_sleep_state=WEEKEND_SLEEP_STATE_PATH if _weekend_sleep_enabled() else None
)
