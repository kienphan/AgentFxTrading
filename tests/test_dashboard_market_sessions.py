"""The dashboard's session bar follows summer/winter time.

Session pills and the FX weekend badge follow each market's local DST; Judas killzones follow
the same hours as AsianRangeJudasSweepBot.
"""
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

import pytest

root = Path(__file__).resolve().parent.parent
if str(root) not in sys.path:
    sys.path.insert(0, str(root))

from app.cbot_watchdog import _last_sunday, _nth_sunday  # noqa: E402
from app.dashboard import get_judas_killzone, get_market_sessions_info  # noqa: E402


def utc(*args) -> datetime:
    return datetime(*args, tzinfo=timezone.utc)


@pytest.mark.parametrize("now, active, name, next_in", [
    # Winter (2026-12-15, Tuesday): London 08:00-11:00 UTC, NY 13:30-17:00 UTC
    (utc(2026, 12, 15, 7, 30), False, "Outside Killzones", "London KZ in 0h 30m"),
    (utc(2026, 12, 15, 10, 30), True, "London Open Killzone (08:00-11:00 UTC)", "Active Now"),
    (utc(2026, 12, 15, 11, 0), False, "Outside Killzones", "NY KZ in 2h 30m"),
    (utc(2026, 12, 15, 16, 30), True, "NY Overlap Killzone (13:30-17:00 UTC)", "Active Now"),
    (utc(2026, 12, 15, 17, 0), False, "Outside Killzones", "London KZ in 15h 0m"),
    # Summer (2026-07-14, Tuesday): London 07:00-10:00 UTC, NY 12:30-16:00 UTC
    (utc(2026, 7, 14, 7, 30), True, "London Open Killzone (07:00-10:00 UTC)", "Active Now"),
    (utc(2026, 7, 14, 10, 30), False, "Outside Killzones", "NY KZ in 2h 0m"),
    (utc(2026, 7, 14, 12, 30), True, "NY Overlap Killzone (12:30-16:00 UTC)", "Active Now"),
    (utc(2026, 7, 14, 16, 30), False, "Outside Killzones", "London KZ in 14h 30m"),
    # 2026-03-17: the US is already on summer time, Europe not until 2026-03-29
    (utc(2026, 3, 17, 7, 30), False, "Outside Killzones", "London KZ in 0h 30m"),
    (utc(2026, 3, 17, 12, 45), True, "NY Overlap Killzone (12:30-16:00 UTC)", "Active Now"),
])
def test_killzone_hours_follow_dst(now, active, name, next_in):
    assert get_judas_killzone(now) == {"active": active, "name": name, "next_in": next_in}


@pytest.mark.parametrize("now", [
    utc(2026, 12, 18, 17, 0),   # Friday, after the NY killzone
    utc(2026, 12, 19, 12, 0),   # Saturday
    utc(2026, 12, 20, 7, 0),    # Sunday, 25h before Monday's London open
])
def test_after_friday_the_next_killzone_is_monday_london(now):
    assert get_judas_killzone(now) == {
        "active": False, "name": "Outside Killzones", "next_in": "London KZ Mon 08:00 UTC",
    }


def test_sunday_evening_counts_down_once_monday_london_is_within_a_day():
    assert get_judas_killzone(utc(2026, 12, 20, 9, 0))["next_in"] == "London KZ in 23h 0m"
    assert get_judas_killzone(utc(2026, 12, 20, 22, 30))["next_in"] == "London KZ in 9h 30m"


def test_market_sessions_info_carries_the_killzone():
    info = get_market_sessions_info(utc(2026, 12, 15, 10, 30))
    assert info["killzone"]["active"] is True
    assert info["killzone"]["name"] == "London Open Killzone (08:00-11:00 UTC)"


def _bot_is_golden_killzone(now: datetime) -> bool:
    """AsianRangeJudasSweepBot.IsGoldenKillzone with dstRule=Auto and the default hours."""
    y = now.year
    eu_start = datetime.combine(_last_sunday(y, 3), datetime.min.time(), tzinfo=timezone.utc) + timedelta(hours=1)
    eu_end = datetime.combine(_last_sunday(y, 10), datetime.min.time(), tzinfo=timezone.utc) + timedelta(hours=1)
    us_start = datetime.combine(_nth_sunday(y, 3, 2), datetime.min.time(), tzinfo=timezone.utc) + timedelta(hours=7)
    us_end = datetime.combine(_nth_sunday(y, 11, 1), datetime.min.time(), tzinfo=timezone.utc) + timedelta(hours=6)

    london_start, london_end, ny_start, ny_end = 7, 10, 12, 16
    if not eu_start <= now < eu_end:
        london_start, london_end = london_start + 1, london_end + 1
    if not us_start <= now < us_end:
        ny_start, ny_end = ny_start + 1, ny_end + 1

    hour, minute = now.hour, now.minute
    if london_start <= hour < london_end:
        return True
    return (hour == ny_start and minute >= 30) or ny_start < hour < ny_end


def test_matches_the_bot_every_15_minutes_for_two_years():
    now = utc(2026, 1, 1)
    while now < utc(2028, 1, 1):
        if now.weekday() < 5:  # the bot has no bars to act on over the weekend
            assert get_judas_killzone(now)["active"] == _bot_is_golden_killzone(now), now
        now += timedelta(minutes=15)


# --- session pills and the FX weekend badge -------------------------------------------------

def _active(now: datetime) -> dict:
    return {k: v["active"] for k, v in get_market_sessions_info(now)["sessions"].items()}


def test_session_hours_in_winter():
    hours = {k: v["hours"] for k, v in get_market_sessions_info(utc(2026, 12, 15, 10, 0))["sessions"].items()}
    assert hours == {
        "sydney": "20:00-05:00 UTC",   # AEDT, Sydney's summer
        "tokyo": "00:00-09:00 UTC",
        "london": "08:00-17:00 UTC",
        "new_york": "13:00-22:00 UTC",
    }


def test_session_hours_in_summer_match_the_old_fixed_utc_hours():
    hours = {k: v["hours"] for k, v in get_market_sessions_info(utc(2026, 7, 14, 10, 0))["sessions"].items()}
    assert hours == {
        "sydney": "21:00-06:00 UTC",
        "tokyo": "00:00-09:00 UTC",
        "london": "07:00-16:00 UTC",
        "new_york": "12:00-21:00 UTC",
    }


@pytest.mark.parametrize("now, expected", [
    # Winter Tuesday 2026-12-15
    (utc(2026, 12, 15, 5, 30), {"sydney": False, "tokyo": True, "london": False, "new_york": False}),
    (utc(2026, 12, 15, 7, 30), {"sydney": False, "tokyo": True, "london": False, "new_york": False}),
    (utc(2026, 12, 15, 16, 30), {"sydney": False, "tokyo": False, "london": True, "new_york": True}),
    (utc(2026, 12, 15, 20, 30), {"sydney": True, "tokyo": False, "london": False, "new_york": True}),
    (utc(2026, 12, 15, 22, 0), {"sydney": True, "tokyo": False, "london": False, "new_york": False}),
    # Summer Tuesday 2026-07-14
    (utc(2026, 7, 14, 7, 30), {"sydney": False, "tokyo": True, "london": True, "new_york": False}),
    (utc(2026, 7, 14, 20, 30), {"sydney": False, "tokyo": False, "london": False, "new_york": True}),
    (utc(2026, 7, 14, 21, 0), {"sydney": True, "tokyo": False, "london": False, "new_york": False}),
])
def test_sessions_open_on_local_hours(now, expected):
    assert _active(now) == expected


def test_summer_weekdays_are_unchanged_from_the_old_fixed_utc_hours():
    # Mid-July: Europe and the US on summer time, Sydney on standard time, which is what
    # the old fixed hours assumed.
    now = utc(2026, 7, 14)
    while now < utc(2026, 7, 17):  # Tuesday to Thursday
        t = now.hour + now.minute / 60.0
        assert _active(now) == {
            "sydney": t >= 21.0 or t < 6.0,
            "tokyo": t < 9.0,
            "london": 7.0 <= t < 16.0,
            "new_york": 12.0 <= t < 21.0,
        }, now
        now += timedelta(minutes=15)


@pytest.mark.parametrize("now, weekend", [
    # Winter: FX closes Friday 22:00 UTC and reopens Sunday 22:00 UTC (17:00 New York)
    (utc(2026, 12, 18, 21, 30), False),
    (utc(2026, 12, 18, 22, 0), True),
    (utc(2026, 12, 20, 21, 30), True),
    (utc(2026, 12, 20, 22, 0), False),
    # Summer: 21:00 UTC both ways
    (utc(2026, 7, 17, 20, 59), False),
    (utc(2026, 7, 17, 21, 0), True),
    (utc(2026, 7, 19, 20, 59), True),
    (utc(2026, 7, 19, 21, 0), False),
])
def test_fx_weekend_follows_new_york_17_00(now, weekend):
    info = get_market_sessions_info(now)
    assert info["is_forex_weekend"] is weekend
    assert info["forex_status"] == ("CLOSED (Weekend)" if weekend else "OPEN")


def test_friday_evening_in_winter_new_york_is_still_open():
    assert _active(utc(2026, 12, 18, 21, 30))["new_york"] is True


def test_sydney_stays_shut_until_the_sunday_reopen():
    assert _active(utc(2026, 12, 18, 20, 30))["sydney"] is False  # Saturday morning in Sydney
    assert _active(utc(2026, 12, 20, 3, 0))["sydney"] is False    # Sunday in Sydney
    assert _active(utc(2026, 12, 20, 21, 30))["sydney"] is False  # Monday in Sydney, FX still shut
    assert _active(utc(2026, 12, 20, 22, 0))["sydney"] is True    # FX reopens
