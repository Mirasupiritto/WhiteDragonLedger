import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mcp"))
import liquid_workflow as liquid
from scene_server import SceneServer


class LiquidTests(unittest.TestCase):
    def setUp(self):
        self.server = SceneServer(Path("."))
        liquid.register(self.server, Path("."), Path("unused"))
        self.scanner = {"id": 13, "kind": "chem_scanner", "area": "inventory"}

    def tool(self, name):
        return self.server._tool_manager.get_tool(name).fn

    def test_filtered_batch(self):
        loss = {"removed":[{"id":"protein","ml":0.5}]}
        calls = []
        def command(flow, action, **args):
            calls.append(args["mode"])
            if args["mode"] == "preview":
                plan = {"operation":"pour"}
                if args["target_id"] == 3:
                    plan["filter"] = loss
                return {"status":"preview","use_token":"p","plan":plan,"vessels":{"3":{"ul":0}}}
            return {"status":"transferred","source_change_ul":-1000,"target_change_ul":500,
                    "vessels":{"3":{"ul":500}}}
        with patch.object(liquid.Flow,"command",command):
            result = self.tool("pour_batch")([liquid.PourPair(source_id=1,target_id=i) for i in (2,3)],"g",1)
        self.assertEqual(result["completed_count"], 2)
        self.assertEqual(result["completed"][1]["filter"]["removed"], loss["removed"])
        self.assertEqual(result["vessels"]["3"]["ul"], 500)
        self.assertEqual(calls, ["preview","apply"] * 2)

    def test_occupied_dropper_stops_before_apply(self):
        state = {"1":{"ul":5000}, "2":{"dropper":True,"ul":10,"capacity_ul":1000},
                 "3":{"ul":2000,"capacity_ul":5000}}
        preview = {"status":"preview","use_token":"p","vessels":state,"plan":{"operation":"pour"}}
        with patch.object(liquid, "equipment", return_value=({},self.scanner,None)), \
                patch.object(liquid, "scan_one", return_value=({"components":[]},None)), \
                patch.object(liquid.Flow, "command", return_value=preview) as command:
            result = self.tool("titrate")(1,2,3,2,"g",1)
        self.assertEqual((result["stopped_at"], result["reason"]), ("fill_dropper","dropper_occupied"))
        self.assertEqual(result["vessels"], state)
        self.assertEqual(command.call_count, 1)

    def test_titrate_stops_after_first_dose(self):
        def reading(n):
            return {"components":[{"id":"protein","ul":n}]}, None
        full = {"ul":1000, "capacity_ul":1000}
        empty = dict(full, ul=0)
        with patch.object(liquid, "equipment", return_value=({},self.scanner,None)), \
                patch.object(liquid, "scan_one", side_effect=[reading(2000),reading(500),reading(500)]), \
                patch.object(liquid.time, "sleep"), patch.object(liquid, "pour", side_effect=[
                    ({"vessels":{"2":full}},None), ({"vessels":{"2":empty}},None)]) as pour:
            result = self.tool("titrate")(1,2,3,2,"g",1,stop_when=liquid.StopWhen(component="protein", at_most_ml=1))
        self.assertEqual(result["doses"], [{"dose":1,"delta_ul":{"protein":-1500}}])
        self.assertEqual(result["reason"], "stop_when_met")
        self.assertEqual(pour.call_count, 2)

    def test_titrate_slow_reaction(self):
        for args, deadline, stable_after, expected in [
            ({}, 60, 45, "completed"),
            ({}, 60, 90, "stopped"),
            ({"wait_seconds": 120}, 120, 90, "completed"),
            ({"wait_seconds": 120}, 120, 150, "stopped"),
        ]:
            with self.subTest(args=args, stable_after=stable_after):
                elapsed = 0

                def sleep(seconds):
                    nonlocal elapsed
                    elapsed += seconds

                def scan(*_):
                    volume = 5000 - min(elapsed, stable_after)
                    return {"components": [{"id": "base", "ul": volume}]}, None

                replies = [({"vessels": {"2": {"ul": n, "capacity_ul": 5000}}}, None) for n in (5000, 0)]
                with (patch.object(liquid, "equipment", return_value=({}, self.scanner, None)),
                      patch.object(liquid, "pour", side_effect=replies),
                      patch.object(liquid, "scan_one", side_effect=scan),
                      patch.object(liquid.time, "monotonic", side_effect=lambda: elapsed),
                      patch.object(liquid.time, "sleep", side_effect=sleep)):
                    result = self.tool("titrate")(1, 2, 3, 1, "g", 1, **args)
                self.assertEqual(result["status"], expected)
                self.assertEqual(elapsed, min(deadline, stable_after + 1))
                if expected == "stopped":
                    self.assertEqual(result["reason"], "reaction_timeout")

        with self.assertRaisesRegex(ValueError, "120"):
            self.tool("titrate")(1, 2, 3, 1, "g", 1, wait_seconds=121)

    def test_scan_two_targets(self):
        readings = [{"components": [], "total_ml": n} for n in (2, 7)]
        with patch.object(liquid.ledger, "lookup", return_value={"status":"observed","items":[self.scanner]}), \
                patch.object(liquid, "_use_scanner", side_effect=[
                    (True, {"scan": reading}, rev) for reading, rev in zip(readings, (2, 3))]) as use:
            result = self.tool("scan")([201, 203], "g", 1)
        self.assertEqual(result["results"], [{"target_id": t, "scan": r} for t,r in zip((201,203),readings)])
        self.assertEqual(use.call_args.args[-1], 2)
