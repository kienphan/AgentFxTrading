"""The Daily P&L chart buckets closed trades by Vietnam-time day, not by UTC date.

The positions table stores UTC timestamps (some with a '+00' suffix), while everything the
dashboard shows — trade times, the leaderboard's calendar filters, the "today" figures — uses
GMT+7. A trade closed at 06:00 Vietnam on the 23rd carries a 22nd-UTC date; bucketing it by
DATE() would drop it from yesterday's bar. These tests pin the boundary.
"""
from datetime import date

from app.dashboard import _vn_date, _vn_day_bounds


def test_vn_date_splits_at_vn_midnight_not_utc():
    assert _vn_date("2026-11-22 16:59:59") == "2026-11-22"  # 23:59:59 VN on the 22nd
    assert _vn_date("2026-11-22 17:00:00") == "2026-11-23"  # 00:00:00 VN on the 23rd


def test_vn_date_accepts_offset_and_fractional_timestamp():
    assert _vn_date("2026-11-22 23:02:00.625947+00") == "2026-11-23"


def test_vn_date_ignores_unusable_values():
    assert _vn_date(None) is None
    assert _vn_date("not-a-time") is None


def test_vn_day_bounds_span_17_utc_to_17_utc():
    assert _vn_day_bounds(date(2026, 11, 24)) == (
        "2026-11-23 17:00:00",
        "2026-11-24 17:00:00",
    )
