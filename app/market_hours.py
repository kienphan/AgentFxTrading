"""Market hours shared by the dashboard and the cBot watchdog, so both agree on when FX is shut."""

import datetime
from zoneinfo import ZoneInfo

NEW_YORK_TZ = ZoneInfo("America/New_York")

# FX closes Friday 17:00 New York and reopens Sunday 17:00 New York: 21:00 UTC while the
# US is on summer time, 22:00 UTC in winter.
FX_WEEK_EDGE_NY = datetime.time(17, 0)


def is_fx_weekend(now_utc: datetime.datetime) -> bool:
    """True from the Friday 17:00 New York close to the Sunday 17:00 New York reopen."""
    ny = now_utc.astimezone(NEW_YORK_TZ)
    weekday, clock = ny.weekday(), ny.time()
    return (weekday == 4 and clock >= FX_WEEK_EDGE_NY) or weekday == 5 or (weekday == 6 and clock < FX_WEEK_EDGE_NY)
