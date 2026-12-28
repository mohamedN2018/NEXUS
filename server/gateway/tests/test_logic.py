"""Decisions of the gateway without a container. Usage: python -m unittest test_logic -v"""
import importlib.machinery
import importlib.util
import json
import os
import sys
import tempfile
import types
import unittest
from unittest import mock

sys.modules.setdefault("fcntl", types.ModuleType("fcntl"))  # Only Linux has it, and nothing here locks.
sys.dont_write_bytecode = True
path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "nexus_gateway.py")
g = importlib.util.module_from_spec(importlib.util.spec_from_loader("g", importlib.machinery.SourceFileLoader("g", path)))
g.__spec__.loader.exec_module(g)
ID = "11111111-1111-1111-1111-111111111111"
KEY, KEY2 = "A" * 43 + "=", "B" * 42 + "A="


def answer(left=100, limit=100, day="2026-12-28", until="2026-12-29", period="day", reset=1, **more):
    return {"accepted": 0, "subnet": "10.86.0.0/24", "devices": [{"id": ID, "key": KEY, "host": 2, "down_mbit": None, "up_mbit": None, "group": "1"}],
            "groups": {"1": {"left": left, "limit": limit, "slow_mbit": None, "start": day, "until": until, "period": period, "reset_day": reset}}, **more}


class LogicTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(self.dir.cleanup)
        with mock.patch.object(g, "DATA", self.dir.name):
            self.store = g.Store()
        self.addCleanup(self.store.db.close)
        self.bytes = 0

    def use(self, day, n):
        self.bytes += n
        with mock.patch.object(g.time, "strftime", return_value=day):
            self.store.count({KEY: (self.bytes, 0)})

    def left(self):
        return self.store.db.execute("select left from allowance").fetchone()[0]

    def test_every_period_begins_anew_while_the_panel_is_away(self):
        self.store.follow(g.checked(answer()))
        for day in ("2026-12-28", "2026-12-29", "2026-12-30", "2027-01-05"):
            self.use(day, 60)
            self.assertEqual((day, self.left()), (day, 40))
        self.use("2027-01-05", 60)
        self.assertEqual(self.store.used_up(), {"1": None})

    def test_the_next_period_is_the_one_of_the_panel(self):
        for period, reset, today, want in (("day", 1, "2026-12-31", "2027-01-01"), ("week", 0, "2026-12-28", "2027-01-03"), ("week", 1, "2026-12-28", "2027-01-04"), ("month", 1, "2026-12-28", "2027-01-01"), ("month", 28, "2027-01-28", "2027-02-28")):
            self.assertEqual(g.next_reset(period, reset, today), want)

    def test_unsent_usage_of_an_earlier_period_does_not_count_again(self):
        self.store.follow(g.checked(answer()))
        self.use("2026-12-27", 95)
        self.store.report()
        self.use("2026-12-28", 10)
        self.store.follow(g.checked(answer()))
        self.assertEqual(self.left(), 90)

    def test_a_failed_change_is_tried_again(self):
        with mock.patch.multiple(g, PANEL="https://panel.test", DATA=self.dir.name), mock.patch.dict(os.environ, NEXUS_PANEL_TOKEN="x" * 30):
            gate = g.Gateway()
        self.addCleanup(gate.store.db.close)
        gate.panel = mock.Mock()
        done = []

        def run(*cmd, stdin=None, check=True):
            if cmd[:2] == ("wg", "syncconf"):
                done.append(KEY in stdin)
                if len(done) == 2:
                    raise RuntimeError("wg was killed")
            return ""
        with mock.patch.object(g, "run", run), mock.patch.object(g, "server_key", return_value="k"), mock.patch.object(g, "log"):
            gate.panel.sync.return_value = g.checked(answer())
            gate.exchange()
            gate.panel.sync.return_value = g.checked(answer(devices=[], groups={}))  # Revoked.
            with self.assertRaises(RuntimeError):
                gate.exchange()
            gate.exchange()
            gate.exchange()
        self.assertEqual(done, [True, False, False])

    def test_wrong_orders_are_refused_as_a_whole(self):
        for wrong in ({"accepted": 1 << 70}, {"accepted": -1}, {"accepted": 1.5}, {"subnet": "10.99.0.0/24"}, answer(left=float("inf")), answer(limit=1 << 70), answer(until="soon"), answer(period="year"), answer(period="week", reset=7),
                      {"devices": answer()["devices"] * 2}, {"devices": [{**answer()["devices"][0], "key": KEY + "\n"}]}, {"devices": [{**answer()["devices"][0], "host": "2; reboot"}]}):
            with self.subTest(wrong=json.dumps(wrong)[:80]), self.assertRaises((ValueError, OverflowError, TypeError)):
                g.checked({**answer(), **wrong})


if __name__ == "__main__":
    unittest.main()
