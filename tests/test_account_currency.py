"""Money on the dashboard is shown in the account's own currency.

The cBots report the deposit currency (Account.Asset.Name) as `account_currency`; the account
registry keeps it, the dashboard picks the currency of the scope on screen, and format_money /
formatMoney write amounts in it.
"""
import json
from datetime import datetime, timezone
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

root = Path(__file__).resolve().parent.parent
if str(root) not in sys.path:
    sys.path.insert(0, str(root))

from app.accounts import (FALLBACK_CURRENCY, AccountRegistry, normalize_currency, scope_currency,
                          scope_money_by_currency)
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
    {"account_id": "live-main", "account_type": "live", "currency": "USD", "last_balance": 5000.0},
    {"account_id": "demo-jp", "account_type": "demo", "currency": "JPY", "last_balance": 175735.0},
    # Just added on Setup Instances: no bot has reported it yet
    {"account_id": "demo-new", "account_type": "demo", "currency": None, "last_balance": 0.0},
]
# A bot built before it sent account_currency: reported, in the fallback currency
OLD_BOT = {"account_id": "demo-old", "account_type": "demo", "currency": None, "last_balance": 900.0}


@pytest.mark.parametrize("scope, accounts, code", [
    ("live-main", ACCOUNTS, "USD"),
    ("demo-jp", ACCOUNTS, "JPY"),
    ("demo-new", ACCOUNTS, FALLBACK_CURRENCY),        # not reported yet
    ("nope", ACCOUNTS, FALLBACK_CURRENCY),
    ("live", ACCOUNTS, "USD"),
    ("demo", ACCOUNTS, "JPY"),                         # the unreported account does not count
    ("demo", ACCOUNTS + [OLD_BOT], None),              # JPY + USD fallback: mixed
    ("demo", ACCOUNTS[2:], FALLBACK_CURRENCY),         # nothing reported in the scope yet
    ("all", ACCOUNTS[:1], "USD"),
    ("all", ACCOUNTS, None),
    ("demo", [], FALLBACK_CURRENCY),
])
def test_scope_currency(scope, accounts, code):
    assert scope_currency(accounts, scope) == code


def test_scope_money_is_summed_per_currency():
    accounts = ACCOUNTS + [
        {"account_id": "demo-us", "account_type": "demo", "currency": "USD",
         "last_balance": 1000.0, "last_equity": 990.0},
        {"account_id": "demo-us2", "account_type": "demo", "currency": "USD",
         "last_balance": 500.0, "last_equity": 510.0},
    ]
    accounts[1] = {**accounts[1], "last_equity": 176000.0}
    assert scope_money_by_currency(accounts, "demo") == [
        {"currency": "JPY", "balance": 175735.0, "equity": 176000.0},
        {"currency": "USD", "balance": 1500.0, "equity": 1500.0},
    ]
    assert [m["currency"] for m in scope_money_by_currency(accounts, "all")] == ["JPY", "USD"]
    assert scope_money_by_currency(accounts, "live") == [{"currency": "USD", "balance": 5000.0, "equity": 0.0}]


def test_scope_money_lists_a_reported_currency_with_no_balance_yet():
    """A bot that has reported the currency but not a balance yet still gets its line (at 0)."""
    accounts = [ACCOUNTS[1], {"account_id": "demo-us", "account_type": "demo", "currency": "USD", "last_balance": 0}]
    assert scope_money_by_currency(accounts, "demo") == [
        {"currency": "JPY", "balance": 175735.0, "equity": 0.0},
        {"currency": "USD", "balance": 0.0, "equity": 0.0},
    ]


@pytest.fixture
def mixed_db(tmp_path, monkeypatch):
    """A JPY demo and a USD demo account, each with closed trades in its own currency."""
    import app.dashboard as dashboard_module
    from app.db import get_db_connection

    from app.portfolio import PortfolioManager

    path = str(tmp_path / "mixed.db")
    PortfolioManager(db_path=path)  # the real positions schema
    registry = AccountRegistry(path)
    registry.upsert_configured_account("demo-10145449", "10145449", "demo", "demo")
    registry.upsert_configured_account("demo-10148314", "10148314", "demo", "demo-2")
    registry.upsert_from_bot("10145449", "demo", None, 175735.0, 176100.0, currency="JPY")
    registry.upsert_from_bot("10148314", "demo", None, 1000.0, 1003.5, currency="USD")
    conn = get_db_connection(path)
    today = datetime.now(timezone.utc).date().isoformat()
    for acc, pnl, day in (("demo-10145449", 1200.0, today), ("demo-10145449", -300.0, "2026-12-01"),
                          ("demo-10148314", 4.5, today), ("demo-10148314", -2.25, "2026-12-01")):
        conn.execute(
            "INSERT INTO positions (bot_id, symbol, side, volume, entry_price, entry_time, exit_time, exit_price, pnl, status, account_id)"
            " VALUES ('b', 'USDJPY', 'BUY', 0.1, 1.0, ?, ?, 1.0, ?, 'closed', ?)",
            (f"{day} 01:00:00", f"{day} 02:00:00", pnl, acc))
    conn.commit()
    conn.close()
    monkeypatch.setattr(dashboard_module, "get_db", lambda: get_db_connection(path))
    monkeypatch.setattr(dashboard_module, "get_account_registry", lambda: registry)
    return dashboard_module


def test_summary_of_a_mixed_scope_splits_money_per_currency(mixed_db):
    summary = mixed_db.get_portfolio_summary("demo")
    assert summary["currency"] is None
    assert summary["money_by_currency"] == [
        {"currency": "JPY", "balance": 175735.0, "equity": 176100.0, "daily_pnl": 1200.0, "total_pnl": 900.0},
        {"currency": "USD", "balance": 1000.0, "equity": 1003.5, "daily_pnl": 4.5, "total_pnl": 2.25},
    ]


def test_summary_of_one_account_keeps_a_single_figure(mixed_db):
    summary = mixed_db.get_portfolio_summary("demo-10148314")
    assert summary["currency"] == "USD"
    assert summary["money_by_currency"] is None
    assert summary["account_balance"] == 1000.0
    assert summary["total_pnl"] == 2.25


def test_dashboard_page_renders_one_line_per_currency(mixed_db):
    """First paint of a mixed scope: ¥ and $ on their own lines, never their sum."""
    from fastapi.testclient import TestClient
    from app.server import app
    html = TestClient(app).get("/demo/dashboard").text
    assert 'id="account-balance" class="kpi-value kpi-value--split kpi-value--mono"' in html
    assert '<span class="kpi-ccy-line">¥175,735</span><span class="kpi-ccy-line">$1,000.00</span>' in html
    assert '<span class="kpi-ccy-line kpi-value--profit">+¥1,200</span>' in html
    assert '<span class="kpi-ccy-line kpi-value--profit">+$4.50</span>' in html
    assert "176,735" not in html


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


@pytest.mark.skipif(shutil.which("node") is None, reason="node is not installed")
def test_render_money_kpi_js_splits_a_mixed_scope(tmp_path):
    """Live updates draw a mixed scope's KPI one line per currency, and a single scope as one figure."""
    src = DASHBOARD.read_text(encoding="utf-8")
    fns = "\n".join(_js_function(src, name) for name in ("formatMoney", "renderMoneyKpi", "pnlClass", "escapeHtml"))
    script = tmp_path / "kpi.js"
    script.write_text(
        "var displayCurrency = null;\n" + fns + """
function el(cls) {
    return {className: cls, innerHTML: '', textContent: '',
            classList: {contains(c) { return this.owner.className.split(' ').includes(c); }}};
}
const bal = el('kpi-value kpi-value--mono'); bal.classList.owner = bal;
const pnl = el('kpi-value kpi-value--profit'); pnl.classList.owner = pnl;
const lines = [{currency: 'JPY', balance: 175735.2, daily_pnl: -300},
               {currency: 'USD', balance: 1000, daily_pnl: 4.5}];
const out = [];
renderMoneyKpi(bal, 176735.2, lines, 'balance');
out.push(bal.className, bal.innerHTML);
renderMoneyKpi(pnl, -295.5, lines, 'daily_pnl', {signed: true});
out.push(pnl.className, pnl.innerHTML);
displayCurrency = 'JPY';
renderMoneyKpi(bal, 175735.2, [lines[0]], 'balance');
out.push(bal.className, bal.textContent);
renderMoneyKpi(pnl, 1200, null, 'daily_pnl', {signed: true});
out.push(pnl.className, pnl.textContent);
console.log(JSON.stringify(out));
""", encoding="utf-8")
    run = subprocess.run([shutil.which("node"), str(script)], capture_output=True, text=True, timeout=30)
    assert run.returncode == 0, run.stderr
    assert json.loads(run.stdout) == [
        "kpi-value kpi-value--split kpi-value--mono",
        '<span class="kpi-ccy-line">¥175,735</span><span class="kpi-ccy-line">$1,000.00</span>',
        "kpi-value kpi-value--split",
        '<span class="kpi-ccy-line kpi-value--loss">-¥300</span>'
        '<span class="kpi-ccy-line kpi-value--profit">+$4.50</span>',
        # Back to one currency: one figure (in a page, textContent drops the lines)
        "kpi-value kpi-value--mono", "¥175,735",
        "kpi-value kpi-value--profit", "+¥1,200",
    ]


def test_dashboard_has_no_hardcoded_dollar_amounts():
    html = DASHBOARD.read_text(encoding="utf-8")
    for pattern in ("$${", "'$' +", '"$0.00"', "'$0.00'", "${{ "):
        assert pattern not in html, f"hardcoded dollar sign left in the dashboard: {pattern!r}"
