import asyncio
import json
import os
from pathlib import Path
import tempfile
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mcp"))
from shop_day import trash_contents


class TrashLedger(unittest.TestCase):
    def test_discard_retrieve_midnight_survivor_and_reload(self):
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            folder = Path(temp)
            db = folder / "account.sqlite3"
            first = dict(id=12, name="杯子", kind="cup", quantity=2)
            second = dict(id=15, name="保留物", kind="retained", quantity=1, hazardous=True)

            def replay(gen, version, day, rows, slot=4):
                view = dict(generation=gen, day=day, slot=slot, trash=dict(status="observed",version=version))
                (folder/"head.json").write_text(json.dumps({"generation":gen,"slot":slot}),encoding="utf-8")
                snapshot = dict(generation=gen, version=version, day=day, items=rows)
                (folder/f"trash-{gen}-{version}.json").write_text(json.dumps(snapshot),encoding="utf-8")
                return trash_contents(folder,db,view)

            self.assertEqual(replay("a",1,10,[first])["items"], [first])
            self.assertEqual(replay("a",2,10,[])["items"], [])
            self.assertEqual(replay("a",3,10,[first,second])["items"], [first,second])
            self.assertEqual(replay("a",4,11,[second])["items"], [second])
            self.assertEqual(replay("b",1,10,[])["items"], [])

    def test_manual_trash_delta_reaches_both_registered_tools(self):
        from mcp.server.fastmcp import FastMCP
        import stock_tools
        from shop_day import register_day_tools
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            folder = Path(temp)
            gen = "a" * 32
            server = FastMCP("trash-replay")
            db = folder / "ledger.sqlite"
            register_day_tools(server, folder, db)
            stock_tools.register(server, folder, db)
            waste = dict(id=47, name="核廢料", kind="nuclear_waste", quantity=1)
            def publish(name, data):
                (folder / name).write_text(json.dumps(data), encoding="utf-8")
            def read(name, **args):
                return json.loads(asyncio.run(server.call_tool(name, args))[0].text)
            for version, contents in ((1, []), (2, [dict(waste, hazardous=True)])):
                header = dict(generation=gen, revision=version, phase="OPEN", slot=13, day=26)
                publish("head.json", dict(header, status="observed", desk_protocol=1, load_scans=1))
                area = "inventory" if version == 1 else "trash"
                row = dict(waste, area=area, owned=True)
                event = dict(op="baseline", items=[row]) if version == 1 else dict(op="delta", upsert=[row], remove=[])
                publish(f"{gen}-{version}.json", event)
                publish(f"trash-{gen}-{version}.json", dict(generation=gen, version=version, day=26, items=contents))
                publish(f"desk-{gen}.json", dict(header, counter=dict(cash=0), day_info=dict(calendar={},
                        trash=dict(status="observed", version=version, stacks=len(contents)))))
                stock = read("query_inventory", area="trash", verbose=True)
                status = read("get_shop_status", verbose=True)
                self.assertEqual([i["id"] for i in stock["items"]], [i["id"] for i in contents])
                self.assertEqual(status["trash"]["items"], contents)
                self.assertEqual(status["trash"]["version"], version)

    def test_sleep_waits_for_the_requested_morning_report(self):
        from mcp.server.fastmcp import FastMCP
        from shop_day import register_day_tools
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            folder = Path(temp)
            server = FastMCP("replay")
            register_day_tools(server, folder, folder / "account.sqlite")
            gen = "a" * 32
            morning = dict(slot=7, generation=gen, phase="MORNING", day=3, calendar={"day": 3},
                           trash={"status": "unavailable"}, appeal={"total": 200})
            ready = dict(status="ready", day=3, lines=["-Protection: 2 nights"])
            sequence = [{**morning, "night_report": report} for report in (
                dict(status="ready", day=2, lines=["-Protection: 3 nights"]),
                dict(status="awaiting_report", day=3, lines=[]), ready)]
            with (patch("counter.command", return_value={"slot": 7, "status":"sleep_submitted"}) as submit,
                  patch("shop_day.shop_status", side_effect=sequence) as read,
                  patch("shop_day.time.sleep")):
                result = asyncio.run(server.call_tool("sleep", dict(generation=gen, revision=12, day=2, service_cost=0)))
            reply = json.loads(result[0].text)
            self.assertEqual((reply["status"], reply["night_report"], reply["appeal"]["total"]), ("slept", ready, 200))
            self.assertEqual((submit.call_count, read.call_count), (1, 3))

    def test_shop_status_exposes_night_report_appeal_and_status_summary(self):
        from shop_day import shop_status
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            folder = Path(temp)
            gen = "a" * 32
            (folder / "head.json").write_text(json.dumps({
                "status": "observed", "desk_protocol": 1, "generation": gen, "slot": 4, "revision": 2
            }), encoding="utf-8")
            day_info = {
                "calendar": {"day": 3},
                "trash": {"status": "unavailable"},
                "sleep": {"service_cost": 0, "available": False},
                "night_report": {"lines": ["- 电费已结清。"], "reminders": ["别忘了补充展示柜存货！"]},
                "appeal": {"total": 14, "base": 25, "trash_penalty": 15, "projector_bonus": 4, "garbage_level": 3},
                "status_summary": {
                    "estimated_net_worth": 320, "active_perks": ["thrifty"],
                    "injury": {"severity": "minor", "name": "輕傷", "effect": "可夜間出門拾荒",
                               "wound_state": 2, "serious": False, "stable": True, "fresh": False},
                },
                "nuclear_waste": {"in_shop": 2, "on_counter": 1, "dumped": 3},
            }
            (folder / f"desk-{gen}.json").write_text(json.dumps({
                "generation": gen, "slot": 4, "revision": 2, "phase": "MORNING", "day": 3,
                "counter": {"cash": 120}, "day_info": day_info,
            }), encoding="utf-8")
            status = shop_status(folder)
            self.assertEqual(status["night_report"]["lines"], ["- 电费已结清。"])
            self.assertEqual(status["appeal"]["total"], 14)
            self.assertEqual(status["status_summary"]["estimated_net_worth"], 320)
            self.assertEqual(status["status_summary"]["injury"]["severity"], "minor")
            self.assertEqual(status["nuclear_waste"], {"in_shop": 2, "on_counter": 1, "dumped": 3})

    def test_sleep_timeout_returns_awaiting_report_instead_of_stale_report(self):
        from mcp.server.fastmcp import FastMCP
        from shop_day import register_day_tools
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            folder = Path(temp)
            server = FastMCP("replay")
            register_day_tools(server, folder, folder / "account.sqlite")
            gen = "a" * 32
            pending_view = dict(
                slot=7, generation=gen, phase="MORNING", day=3, calendar={"day": 3},
                trash={"status": "unavailable"},
                night_report=dict(status="awaiting_report", day=3, lines=[]),
            )
            clock = iter([0.0, 20.0])
            with (patch("counter.command", return_value={"slot": 7, "status": "sleep_submitted"}),
                  patch("shop_day.shop_status", return_value=pending_view),
                  patch("shop_day.time", monotonic=lambda: next(clock, 20.0), sleep=lambda _: None)):
                result = asyncio.run(server.call_tool("sleep", dict(generation=gen, revision=12, day=2, service_cost=0)))
            reply = json.loads(result[0].text)
            self.assertEqual(reply["status"], "awaiting_report")
            self.assertEqual(reply["day_after"], 3)
            self.assertEqual(reply["night_report"]["status"], "awaiting_report")

    def test_get_shop_status_section_cache_and_verbose(self):
        from mcp.server.fastmcp import FastMCP
        from shop_day import register_day_tools
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            folder = Path(temp)
            server = FastMCP("replay")
            register_day_tools(server, folder, folder / "account.sqlite")
            gen = "a" * 32
            cal = {"day": 10, "due_day": 14, "amount": 100}
            tr = {"status": "unavailable", "stacks": 0}
            sl = {"service_cost": 0, "available": False}
            sample = dict(status="observed", slot=4, generation=gen, revision=2, phase="OPEN", day=10,
                          cash=120, calendar=cal, trash=tr, sleep=sl, security={"evidence_level":32}, wanted=[{"name":"Odin"}], night_report={"status": "ready", "day": 10})
            with patch("shop_day.shop_status", return_value=sample), patch("shop_day.trash_contents", return_value=tr):
                first = json.loads(asyncio.run(server.call_tool("get_shop_status", {}))[0].text)
                second = json.loads(asyncio.run(server.call_tool("get_shop_status", {}))[0].text)
                full = json.loads(asyncio.run(server.call_tool("get_shop_status", {"verbose": True}))[0].text)
            self.assertEqual(first["calendar"], cal)
            self.assertEqual(first["trash"], tr)
            self.assertEqual(first["sleep"], sl)
            self.assertNotIn("calendar", second)
            self.assertNotIn("trash", second)
            self.assertNotIn("sleep", second)
            self.assertEqual(second["unchanged_sections"], ["calendar", "trash", "sleep", "security"])
            self.assertNotIn("security", second)
            self.assertNotIn("wanted", first)
            self.assertEqual(full["wanted"], sample["wanted"])
            self.assertEqual(full["security"], sample["security"])
            self.assertEqual((full["calendar"], full["trash"], full["sleep"]), (cal, tr, sl))
            updated_tr = {"status": "unavailable", "stacks": 1}
            with patch("shop_day.shop_status", return_value=sample), patch("shop_day.trash_contents", return_value=updated_tr):
                third = json.loads(asyncio.run(server.call_tool("get_shop_status", {}))[0].text)
            self.assertEqual(third["trash"], updated_tr)
            self.assertNotIn("calendar", third)
            self.assertEqual(third["unchanged_sections"], ["calendar", "sleep", "security"])

    def test_health_warnings_remain_visible(self):
        from shop_day import SectionCache
        cache = SectionCache()
        view = dict(status="observed", health={"luck":0})
        cache.filter("g", view)
        self.assertNotIn("health", cache.filter("g", view))
        warning = dict(view, alerts=[{"type":"addiction_withdrawal"}])
        self.assertIn("health", cache.filter("g", warning))
        self.assertIn("alerts", cache.filter("g", warning))

    def test_phone_dial_and_advance_settle_state(self):
        from mcp.server.fastmcp import FastMCP
        import phone_tools
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            folder = Path(temp)
            server = FastMCP("phone-test")
            phone_tools.register(server, folder)
            gen = "a" * 32
            contexts = iter([
                {"status": "observed", "panel_open": True, "display": "8376", "line": "舊通話"},
                {"status": "observed", "panel_open": True, "display": "4615", "connected_to": "戴爾",
                 "line": "你好，要什麼貨？", "can_advance": True, "choices": [], "phone_token": "pt2"},
                {"status": "observed", "panel_open": True, "display": "4615", "line": "第一句", "phone_token": "pt2"},
                {"status": "observed", "panel_open": True, "display": "4615", "line": "第一句", "can_advance": False, "choices": []},
                {"status": "observed", "panel_open": True, "display": "4615", "line": "第二句，請選擇", "can_advance": False,
                 "choices": [{"id": 0, "label": "訂貨", "enabled": True}], "phone_token": "pt3"},
            ])
            with patch("counter.phone_context", side_effect=lambda _f: next(contexts)), \
                 patch("counter.command", side_effect=[
                     {"status": "connected", "number": 4615, "display": "8376", "connected_to": "戴爾", "phone_token": "pt1"},
                     {"status": "advanced", "phone_token": "pt2"},
                 ]), \
                 patch("phone_tools.time.sleep"):
                dial_res = json.loads(asyncio.run(server.call_tool("dial_contact", {
                    "number": 4615, "generation": gen, "revision": 1, "phone_token": "pt0",
                }))[0].text)
                adv_res = json.loads(asyncio.run(server.call_tool("advance_phone_dialogue", {
                    "generation": gen, "revision": 2, "phone_token": "pt2",
                }))[0].text)
            self.assertEqual((dial_res["display"], dial_res["line"], dial_res["phone_token"]), ("4615", "你好，要什麼貨？", "pt2"))
            self.assertEqual((adv_res["line"], adv_res["can_advance"], adv_res["phone_token"]), ("第二句，請選擇", False, "pt3"))
            self.assertEqual(len(adv_res["choices"]), 1)

    def test_visited_clients_persistence_and_day_rollback(self):
        import database
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            db = Path(temp) / "ledger.sqlite"
            database.record_visited_client(db, 13, "seedVisitor", "v1", 10, "original")
            self.assertFalse(database.is_visited_client_known(db, 13, "seedVisitor", "v1", 10, "original"))
            self.assertTrue(database.is_visited_client_known(db, 13, "seedVisitor", "v2", 10, "original"))
            self.assertTrue(database.is_visited_client_known(db, 13, "seedVisitor", "v3", 12, "original"))
            # Reloading to an earlier day than first_day (day 8 < 10) treats as not yet seen.
            self.assertFalse(database.is_visited_client_known(db, 13, "seedVisitor", "v4", 8, "original"))

    def test_same_day_replay_starts_with_first_visit(self):
        import database
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            db = Path(temp) / "ledger.sqlite"
            database.record_visited_client(db, 13, "seedVisitor", "first", 25, "before_reload")
            self.assertFalse(database.is_visited_client_known(db, 13, "seedVisitor", "replayed", 25, "after_reload"))
            database.record_visited_client(db, 13, "seedVisitor", "replayed", 25, "after_reload")
            self.assertFalse(database.is_visited_client_known(db, 13, "seedVisitor", "replayed", 25, "after_reload"))
            self.assertTrue(database.is_visited_client_known(db, 13, "seedVisitor", "second", 25, "after_reload"))

    def test_reused_slot_and_legacy_ledger_do_not_unlock_visitors(self):
        import database
        import sqlite3
        from contextlib import closing
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            db = Path(temp) / "ledger.sqlite"
            with closing(sqlite3.connect(db)) as conn, conn:
                conn.execute("CREATE TABLE visited_clients(slot INTEGER, identifier TEXT, first_visit TEXT, first_day INTEGER, PRIMARY KEY(slot, identifier))")
                conn.execute("INSERT INTO visited_clients VALUES(13,'seedVisitor','old',1)")
            self.assertFalse(database.is_visited_client_known(db, 13, "seedVisitor", "new", 2, "new_game"))
            database.record_visited_client(db, 13, "seedVisitor", "new", 2, "new_game")
            self.assertFalse(database.is_visited_client_known(db, 13, "seedVisitor", "another", 3, "another_game"))
