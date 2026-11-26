"""The dashboard's command queue for cBots (app/bot_commands.py).

Each bot polls every 2 s. A command it has not picked up within 15 s expires and is never
handed out afterwards, so a bot that restarts later cannot act on a stale close.
"""
import asyncio

import pytest

from app import bot_commands
from app.bot_commands import CommandNotFound, CommandNotOwned, CommandQueue


class Clock:
    def __init__(self):
        self.now = 1000.0

    def __call__(self):
        return self.now


@pytest.fixture
def clock():
    return Clock()


@pytest.fixture
def queue(clock):
    return CommandQueue(clock=clock)


def test_a_command_is_handed_out_once(queue):
    cmd = queue.enqueue("bot-a", "close_position", 111)
    taken = queue.take_pending("bot-a")
    assert [c.id for c in taken] == [cmd.id]
    assert taken[0].for_bot() == {"id": cmd.id, "action": "close_position", "position_id": 111}
    assert queue.take_pending("bot-a") == []
    assert queue.get(cmd.id).status == "delivered"


def test_a_modify_command_carries_its_levels(queue):
    cmd = queue.enqueue("bot-a", "modify_sl_tp", 111, sl_price=2000.5, tp_price=2050.0, row_id=7)
    taken = queue.take_pending("bot-a")
    assert taken[0].for_bot() == {"id": cmd.id, "action": "modify_sl_tp", "position_id": 111,
                                  "sl_price": 2000.5, "tp_price": 2050.0}
    assert taken[0].row_id == 7                       # server-side DB hint, never sent to the bot
    assert taken[0].for_dashboard()["sl_price"] == 2000.5


def test_a_double_click_with_different_levels_is_a_new_command(queue):
    first = queue.enqueue("bot-a", "modify_sl_tp", 111, sl_price=2000.0, tp_price=None)
    assert queue.enqueue("bot-a", "modify_sl_tp", 111, sl_price=2000.0, tp_price=None).id == first.id
    assert queue.enqueue("bot-a", "modify_sl_tp", 111, sl_price=2001.0, tp_price=None).id != first.id


@pytest.mark.parametrize("kwargs", [
    {"sl_price": None, "tp_price": None},
    {"sl_price": 0, "tp_price": None},
    {"sl_price": None, "tp_price": -1.0},
    {"sl_price": float("nan"), "tp_price": None},
    {"sl_price": float("inf"), "tp_price": None},
])
def test_modify_needs_a_finite_positive_level(queue, kwargs):
    with pytest.raises(ValueError):
        queue.enqueue("bot-a", "modify_sl_tp", 111, **kwargs)


def test_modify_needs_a_position(queue):
    with pytest.raises(ValueError):
        queue.enqueue("bot-a", "modify_sl_tp", None, sl_price=2000.0)


def test_commands_go_only_to_their_bot(queue):
    queue.enqueue("bot-a", "close_all")
    assert queue.take_pending("bot-b") == []
    assert len(queue.take_pending("bot-a")) == 1


def test_an_unpolled_command_expires_and_is_never_delivered(queue, clock):
    cmd = queue.enqueue("bot-a", "close_all")
    clock.now += bot_commands.PENDING_TTL_S + 0.1
    assert queue.get(cmd.id).status == "expired"
    assert queue.take_pending("bot-a") == []      # a bot restarting later must not close anything


def test_a_delivered_command_without_a_result_becomes_unconfirmed(queue, clock):
    cmd = queue.enqueue("bot-a", "close_all")
    queue.take_pending("bot-a")
    clock.now += bot_commands.RESULT_TIMEOUT_S + 0.1
    assert queue.get(cmd.id).status == "unconfirmed"


def test_the_bot_reports_the_result(queue):
    cmd = queue.enqueue("bot-a", "close_all")
    queue.take_pending("bot-a")
    queue.record_result(cmd.id, "bot-a", "done", "closed 2", closed=2, failed=0)
    got = queue.get(cmd.id)
    assert (got.status, got.message, got.closed, got.failed) == ("done", "closed 2", 2, 0)
    assert got.for_dashboard()["status"] == "done"


def test_bad_results_are_refused(queue):
    cmd = queue.enqueue("bot-a", "close_all")
    with pytest.raises(CommandNotOwned):
        queue.record_result(cmd.id, "bot-b", "done")
    with pytest.raises(CommandNotFound):
        queue.record_result("nope", "bot-a", "done")
    with pytest.raises(ValueError):
        queue.record_result(cmd.id, "bot-a", "maybe")


def test_a_double_click_returns_the_same_command(queue):
    first = queue.enqueue("bot-a", "close_position", 111)
    assert queue.enqueue("bot-a", "close_position", 111).id == first.id
    assert queue.enqueue("bot-a", "close_position", 222).id != first.id
    queue.take_pending("bot-a")
    assert queue.enqueue("bot-a", "close_position", 111).id == first.id   # delivered, not finished yet


def test_a_finished_command_can_be_sent_again(queue):
    first = queue.enqueue("bot-a", "close_all")
    queue.take_pending("bot-a")
    queue.record_result(first.id, "bot-a", "failed", "MarketClosed")
    assert queue.enqueue("bot-a", "close_all").id != first.id


def test_finished_commands_are_purged_after_ten_minutes(queue, clock):
    old = queue.enqueue("bot-a", "close_all")
    queue.take_pending("bot-a")
    queue.record_result(old.id, "bot-a", "done")
    clock.now += bot_commands.RETAIN_S + 1
    queue.enqueue("bot-b", "close_all")           # enqueue purges
    assert queue.get(old.id) is None


@pytest.mark.parametrize("action, position_id", [("reboot", None), ("close_position", None)])
def test_invalid_commands_are_refused(queue, action, position_id):
    with pytest.raises(ValueError):
        queue.enqueue("bot-a", action, position_id)


def test_returned_commands_are_copies(queue):
    cmd = queue.enqueue("bot-a", "close_all")
    cmd.status = "done"
    assert queue.get(cmd.id).status == "pending"


def test_the_queue_remembers_when_each_bot_last_polled(queue, clock):
    """Feeds the Bots tab's NOT POLLING badge: a bot that never asks can't be reached."""
    assert queue.seconds_since_poll("bot-a") is None          # not since the service started
    queue.enqueue("bot-a", "close_all")
    assert queue.seconds_since_poll("bot-a") is None          # queuing for a bot is not a poll
    queue.take_pending("bot-a")
    clock.now += 7.5
    assert queue.seconds_since_poll("bot-a") == 7.5
    assert queue.seconds_since_poll("bot-b") is None


def test_wait_for_final_returns_once_the_bot_reports(monkeypatch):
    monkeypatch.setattr(bot_commands, "WAIT_POLL_S", 0.01)
    queue = CommandQueue()
    cmd = queue.enqueue("bot-a", "close_all")

    async def scenario():
        async def bot():
            await asyncio.sleep(0.05)
            queue.take_pending("bot-a")
            queue.record_result(cmd.id, "bot-a", "done", closed=1)

        task = asyncio.create_task(bot())
        final = await bot_commands.wait_for_final(queue, cmd.id, timeout_s=2.0)
        await task
        return final

    final = asyncio.run(scenario())
    assert final.status == "done" and final.closed == 1


def test_wait_for_final_gives_up_at_the_timeout(monkeypatch):
    monkeypatch.setattr(bot_commands, "WAIT_POLL_S", 0.01)
    queue = CommandQueue()
    cmd = queue.enqueue("bot-a", "close_all")
    final = asyncio.run(bot_commands.wait_for_final(queue, cmd.id, timeout_s=0.05))
    assert final.status == "pending"
