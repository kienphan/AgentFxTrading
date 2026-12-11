"""Money on the dashboard is shown in the account's own currency.

The cBots report the deposit currency (Account.Asset.Name) as `account_currency`; the account
registry keeps it, the dashboard picks the currency of the scope on screen, and format_money /
formatMoney write amounts in it.
"""
import json
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

root = Path(__file__).resolve().parent.parent
if str(root) not in sys.path:
    sys.path.insert(0, str(root))

from app.accounts import FALLBACK_CURRENCY, AccountRegistry, normalize_currency, scope_currency
from app.dashboard import format_money

DASHBOARD = root / "templates" / "dashboard.html"


@pytest.fixture
def registry(tmp_path):
    return AccountRegistry(str(tmp_path / "accounts_currency.db"))


@pytest.mark.parametrize("raw, code", [
    ("JPY", "JPY"), (" jpy ", "JPY"), ("usd", "USD"),
    (None, None), ("", None), ("YEN", "YEN"), ("JP", None), ("JPY1", None), ("¥", None), (42, None),
])
def test_normalize_currency(raw, code):
    assert normalize_currency(raw) == code


def test_bot_reported_currency_is_stored_and_kept(registry):
    acc_id = registry.upsert_from_bot("10145449", "demo", "demo", 151832.34, 205755.25, currency="jpy")
    assert registry.list_accounts(include_unconfigured=True)[0]["currency"] == "JPY"

    # A bot built before it sent the currency must not wipe the stored one
    registry.upsert_from_bot("10145449", "demo", "demo", 151900.0, 205800.0)
    row = registry.list_accounts(include_unconfigured=True)[0]
    assert row["account_id"] == acc_id
    assert row["currency"] == "JPY"
    assert row["last_balance"] == 151900.0


def test_configured_account_learns_its_currency_from_the_bot(registry):
    registry.upsert_configured_account("demo-mac", "10145449", "demo", "Demo Mac")
    assert registry.list_accounts()[0]["currency"] is None
    registry.upsert_from_bot("10145449", "demo", None, 151832.34, 205755.25, currency="JPY")
    assert registry.list_accounts()[0]["currency"] == "JPY"


def test_schema_migration_is_idempotent(tmp_path):
    path = str(tmp_path / "twice.db")
    AccountRegistry(path).upsert_from_bot("1", "live", None, 10.0, 10.0, currency="USD")
    assert AccountRegistry(path).list_accounts(include_unconfigured=True)[0]["currency"] == "USD"


ACCOUNTS = [
    {"account_id": "live-main", "account_type": "live", "currency": "USD"},
    {"account_id": "demo-jp", "account_type": "demo", "currency": "JPY"},
    {"account_id": "demo-old", "account_type": "demo", "currency": None},
]


@pytest.mark.parametrize("scope, accounts, code", [
    ("live-main", ACCOUNTS, "USD"),
    ("demo-jp", ACCOUNTS, "JPY"),
    ("demo-old", ACCOUNTS, FALLBACK_CURRENCY),        # not reported yet
    ("nope", ACCOUNTS, FALLBACK_CURRENCY),
    ("live", ACCOUNTS, "USD"),
    ("demo", ACCOUNTS, None),                          # JPY + USD fallback: mixed
    ("demo", ACCOUNTS[:2], "JPY"),
    ("all", ACCOUNTS[:1], "USD"),
    ("all", ACCOUNTS, None),
    ("demo", [], FALLBACK_CURRENCY),
])
def test_scope_currency(scope, accounts, code):
    assert scope_currency(accounts, scope) == code


@pytest.mark.parametrize("args, text", [
    ((151832.34, "JPY"), "¥151,832"),
    ((-1234.5, "JPY"), "-¥1,235"),
    ((12.3, "USD"), "$12.30"),
    ((-5, "USD"), "-$5.00"),
    ((151832.34, "USD"), "$151,832.34"),
    ((10, "USD", True), "+$10.00"),
    ((0.4, "JPY", True), "¥0"),
    ((-0.004, "USD"), "$0.00"),
    ((3.5, None), "3.50"),
    ((7, "CHF"), "CHF 7.00"),
    ((None, "JPY"), "¥0"),
    (("bad", "EUR"), "€0.00"),
])
def test_format_money(args, text):
    assert format_money(*args) == text


def _js_function(src, name):
    start = src.index(f"function {name}(")
    depth = 0
    for i in range(src.index("{", start), len(src)):
        depth += {"{": 1, "}": -1}.get(src[i], 0)
        if depth == 0:
            return src[start:i + 1]
    raise AssertionError(f"unbalanced braces in {name}")


@pytest.mark.skipif(shutil.which("node") is None, reason="node is not installed")
def test_format_money_js_matches_the_server(tmp_path):
    """The page's formatMoney writes what format_money rendered on first paint."""
    fn = _js_function(DASHBOARD.read_text(encoding="utf-8"), "formatMoney")
    cases = [[151832.34, "JPY", False], [-1234.5, "JPY", False], [12.3, "USD", False],
             [-5, "USD", False], [151832.34, "USD", False], [10, "USD", True], [0.4, "JPY", True],
             [-0.004, "USD", False], [3.5, None, False], [7, "CHF", False]]
    script = tmp_path / "money.js"
    script.write_text(
        fn + "\nconst cases = " + json.dumps(cases) + ";\n"
        "const out = cases.map(([v, c, s]) => formatMoney(v, {currency: c, signed: s}));\n"
        "var displayCurrency = 'JPY';\n"
        "out.push(formatMoney(1500.4), formatMoney(-2500, {compact: true}), formatMoney(40, {compact: true}));\n"
        "console.log(JSON.stringify(out));\n",
        encoding="utf-8")
    run = subprocess.run([shutil.which("node"), str(script)], capture_output=True, text=True, timeout=30)
    assert run.returncode == 0, run.stderr
    out = json.loads(run.stdout)
    assert out[:len(cases)] == [format_money(v, c, s) for v, c, s in cases]
    assert out[len(cases):] == ["¥1,500", "-¥2.5k", "¥40"]


def test_dashboard_has_no_hardcoded_dollar_amounts():
    html = DASHBOARD.read_text(encoding="utf-8")
    for pattern in ("$${", "'$' +", '"$0.00"', "'$0.00'", "${{ "):
        assert pattern not in html, f"hardcoded dollar sign left in the dashboard: {pattern!r}"
