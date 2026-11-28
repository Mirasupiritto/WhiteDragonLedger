import json
import os
import sqlite3
from contextlib import closing
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mcp"))
from ledger import lookup


class LedgerReplay(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP"))
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)
        self.db = self.folder / "account.sqlite3"
        self.generation = "a" * 32
        self.bottle = dict(id=7, name="水瓶", kind="water", area="inventory", owned=True, quantity=1)

    def put(self, name, value):
        (self.folder / name).write_text(json.dumps(value), encoding="utf-8")

    def event(self, seq, **value):
        self.put(f"{self.generation}-{seq}.json", value)

    def head(self, seq):
        self.put("head.json", dict(status="observed", slot=3, phase="CLOSED",
            generation=self.generation, revision=seq, full_scans=1, load_scans=1))

    def read(self, **filters):
        return lookup(self.folder, self.db, **filters)

    def test_showcase_meat_categories(self):
        # Slot 13 stock journal, item 141 from the chemist playtest.
        meat = dict(id=141, kind="processed_meat", name="“泥炭”合成肉", area="showcase",
                    categories=["FOOD", "PROCESSED_FOOD"], quantity=1, owned=True)
        self.event(1, op="baseline", items=[meat])
        self.head(1)
        self.assertEqual(self.read(area="showcase")["items"][0]["categories"], meat["categories"])

    def test_queries_and_move(self):
        self.assertEqual(self.read()["status"], "waiting_for_load")
        self.event(1, op="baseline", items=[self.bottle, dict(self.bottle, id=8, owned=False)])
        self.head(1)
        first = self.read(name="水")
        self.assertEqual([x["id"] for x in first["items"]], [7, 8])
        self.assertEqual(self.read(area="showcase")["items"], [])
        self.assertEqual(self.read(owned=True)["applied_records"], 0)
        self.event(2, op="delta", upsert=[], remove=[7])
        self.event(3, op="delta", upsert=[dict(self.bottle, area="showcase")], remove=[])
        self.head(3)
        moved = self.read(area="showcase")
        self.assertEqual(moved["applied_records"], 2)
        self.assertEqual(moved["items"][0]["id"], 7)
        self.assertEqual(len(self.read(area="inventory")["items"]), 1)

    def test_bag_move_updates_one_row_and_unpack_clears_ancestry(self):
        bag = dict(self.bottle, id=22, kind="fanny_pack")
        part = dict(self.bottle, id=650, kind="part")
        packed = dict(part, parent_id=22, container_path=[{"id":22,"name":"腰包"}], access="unpack_first")
        self.event(1, op="baseline", items=[bag,part])
        for rev, row in enumerate([part, packed, dict(packed, area="showcase"), part],1):
            if rev > 1:
                changes = [row, dict(bag, area="showcase")] if rev == 3 else [row]
                self.event(rev, op="delta", upsert=changes, remove=[])
            self.head(rev)
            summary = self.read()
            self.assertEqual(summary["load_scans"],1)
            self.assertEqual(len(summary["items"]),2)
            self.assertEqual(next(r for r in summary["items"] if r["id"]==650), row)
            self.assertEqual(self.read()["applied_records"],0)

    def test_find_stock_includes_dream_dust_in_bay(self):
        from shopdesk import allocation_stock
        dust = dict(id=47, name="夢塵", kind="dream_dust", quantity=1, owned=True, area="bay:22",
                    parent_id=22, container_path=[{"id":22,"name":"走私艙"}], access="direct_sale",
                    purity=61, grade="street_standard")
        self.event(1, op="baseline", items=[dust])
        self.head(1)
        result = allocation_stock(self.folder, self.db, dict(kinds=["dream_dust"], owned=True))
        self.assertEqual(result["items"], [dust])

    def test_label_change_at_same_location(self):
        self.event(1, op="baseline", items=[dict(self.bottle, bottle_label="鐵鏽水")])
        self.head(1)
        self.assertEqual(self.read()["items"][0]["bottle_label"], "鐵鏽水")
        self.event(2, op="delta", upsert=[dict(self.bottle, bottle_label="新瓶貼")], remove=[])
        self.head(2)
        receipt = self.read()
        self.assertEqual(receipt["items"], [dict(self.bottle, bottle_label="新瓶貼")])
        self.assertEqual(receipt["load_scans"], 1)

    def test_pick_by_label_and_batch_ids_across_a_reload(self):
        self.event(1, op="baseline", items=[dict(self.bottle, bottle_label="基础水"),
            dict(self.bottle, id=8, owned=False, bottle_label="基础水")])
        self.head(1)
        pick = self.read(stock_query=dict(bottle_label="基礎水" if os.name=="nt" else "基础水", owned=True))
        self.assertEqual([x["id"] for x in pick["items"]], [7])
        self.assertEqual(pick["load_scans"], 1)
        self.assertEqual(set(pick), {"items","slot","generation","revision","status","load_scans"})
        batch = dict(item_ids=[8, 41, 7, 8], generation=self.generation)
        self.assertEqual(self.read(stock_query=batch)["missing_ids"], [41])
        self.assertEqual([x["id"] for x in self.read(stock_query=batch)["items"]], [8, 7])
        self.assertEqual(self.read(stock_query={"categories":["FOOD"]})["status"], "reload_updated_mod")
        self.event(2, op="delta", remove=[8], upsert=[dict(self.bottle, area="showcase", bottle_label="铁锈水")])
        self.head(2)
        self.assertEqual(self.read(stock_query=batch)["missing_ids"], [8, 41])
        self.assertEqual(self.read(stock_query=dict(bottle_label="基礎水"))["items"], [])
        self.assertEqual(self.read(stock_query=dict(bottle_label="鐵鏽水" if os.name=="nt" else "铁锈水"))["items"][0]["area"], "showcase")
        self.generation = "c"*32
        self.event(1, op="baseline", items=[dict(self.bottle, id=7)])
        self.head(1)
        self.assertEqual(self.read(stock_query=batch)["status"], "stale_generation")

    def test_discover_tags_and_observed_bottle_labels(self):
        catalog = {"FOOD": "食物", "DORMANT": "配件", "MODULE_A": "模组", "MODULE_B": "模组"}
        self.put(self.generation+"-stock-categories.json", catalog)
        self.event(1, op="baseline", items=[
            dict(self.bottle, categories=["MODULE_A","Mod.Custom"], bottle_label="基础水"),
            dict(self.bottle, id=8, categories=["MODULE_B"])])
        self.head(1)
        h = json.loads((self.folder/"head.json").read_text())
        self.put("head.json", dict(h, stock_categories_protocol=1))
        def listing(**query):
            return self.read(stock_query=dict(list_tags=True, **query))
        result = listing()
        self.assertEqual(len(result["categories"]),5)
        self.assertEqual(result["bottle_labels"],["基础水"])
        self.assertEqual([r["code"] for r in listing(search="食品")["categories"]],["FOOD"])
        self.assertEqual(listing(search="配件",in_stock_only=True)["categories"],[])
        self.assertEqual(listing(search="水")["bottle_labels"],["基础水"])
        def pick(**query):
            return self.read(stock_query=query)
        self.assertEqual([i["id"] for i in pick(categories=["模组"])["items"]],[7,8])
        self.assertEqual([i["id"] for i in pick(categories=["mod.custom"])["items"]],[7])
        self.assertEqual(pick(categories=["DORMANT"])["status"],"observed")
        self.assertEqual(pick(exclude_categories=["typo"])["status"],"unknown_categories")
        self.assertEqual(pick(exclude_categories=["ALL_TYPE"])["items"],[])
        self.event(2, op="delta", remove=[7], upsert=[])
        self.put("head.json", dict(h, revision=2, stock_categories_protocol=1))
        self.assertEqual(listing()["bottle_labels"],[])
        self.assertEqual([r["code"] for r in listing(in_stock_only=True)["categories"]],["MODULE_B"])
        self.assertEqual(listing()["load_scans"],1)

    def test_filter_native_categories_and_exclusions(self):
        def row(i, kind, tags, illegal=False):
            return dict(self.bottle, id=i, kind=kind, categories=tags, contraband=illegal)
        self.event(1, op="baseline", items=[row(1,"apple",["FOOD"]),row(2,"cloth",["MATERIAL","HOUSEHOLD_GOOD"]),
            row(3,"tin",["HOUSEHOLD_GOOD"]), row(4,"paper",["DOCUMENT"],True)])
        self.put(self.generation+"-stock-categories.json", {"HOUSEHOLD_GOOD":"生活用品"})
        self.head(1)
        h = json.loads((self.folder/"head.json").read_text())
        self.put("head.json", dict(h, stock_categories_protocol=1))
        def ids(**query):
            return [item["id"] for item in self.read(stock_query=query)["items"]]
        self.assertEqual(ids(categories=["食品","生活用品"], exclude_categories=["材料"]),[1,3])
        self.assertEqual(ids(categories=["MATERIAL"], kinds=["paper"], exclude_kinds=["cloth"]), [4])
        self.assertEqual(ids(exclude_categories=["日用品"]), [1,4])
        self.assertEqual(ids(categories=["ALL_TYPE_EXCEPT_CONTRABAND"]), [1,2,3])
        self.assertEqual(ids(categories=["food"], exclude_categories=["food"]), [])
        self.assertEqual(self.read()["items"][0]["categories"], ["FOOD"])
        with closing(sqlite3.connect(self.db)) as old_client, old_client:
            old_client.execute("UPDATE stock SET categories=NULL WHERE id=2")
        self.assertEqual(ids(categories=["材料"]), [2])
        self.assertEqual(self.read()["load_scans"], 1)

    def test_linked_purifier_and_panel_contraband_filter(self):
        top = dict(self.bottle, categories=["WATER"], contraband=False, trade_contraband=True)
        bottle = dict(top, id=27, area="purifier", machine_id=23, bottle_label="铁锈水",
                      can_take_now=False, trade_contraband=False)
        def publish(n, **event):
            self.event(n, **event)
            self.head(n)
            path = self.folder/"head.json"
            self.put("head.json", dict(json.loads(path.read_text()), trade_panel_protocol=1, stock_categories_protocol=1))
        self.put(self.generation+"-stock-categories.json", {"WATER":"水"})
        publish(1, op="baseline", items=[top], purifier_stock=[bottle])
        def pick(**query):
            return self.read(stock_query=query)["items"]
        linked = pick(categories=["水"], owned=True, exclude_contraband=True)
        self.assertEqual([(i["id"],i["area"],i["machine_id"],i["can_take_now"]) for i in linked],
                         [(27,"purifier",23,False)])
        self.assertEqual([i["id"] for i in self.read()["items"]], [7])
        self.assertEqual(self.read(stock_query=dict(list_tags=True))["bottle_labels"], ["铁锈水"])
        removed = dict(top,id=27,bottle_label="铁锈水",trade_contraband=False)
        publish(2, op="delta", upsert=[removed], remove=[], purifier_stock=[])
        self.assertEqual(pick(area="purifier"),[])
        self.assertEqual(pick(exclude_contraband=True)[0]["area"], "inventory")
        publish(3, op="delta", upsert=[], remove=[27], purifier_stock=[dict(bottle,can_take_now=True)])
        with closing(sqlite3.connect(self.db)) as old, old:
            old.execute("UPDATE checkpoint SET revision=3 WHERE id=1")
        details = self.read(stock_query=dict(item_ids=[27],generation=self.generation))
        self.assertEqual(details["items"][0]["machine_id"],23)
        self.assertTrue(details["items"][0]["can_take_now"])
        self.assertEqual(details["load_scans"],1)
        publish(4, op="delta", upsert=[], remove=[], purifier_stock=[])
        self.assertEqual(pick(exclude_contraband=True),[])

        # S1: stolen & stolen_heat persist in SQLite and are omitted for normal items
        stolen_cig = dict(self.bottle, id=88, kind="hemingway_cigarettes", name="海明威香菸",
                          contraband=False, stolen=True, stolen_heat=45)
        normal_soap = dict(self.bottle, id=89, kind="soap", name="肥皂", contraband=False)
        publish(5, op="delta", upsert=[stolen_cig, normal_soap], remove=[], purifier_stock=[])
        by_id = {row["id"]: row for row in self.read()["items"]}
        self.assertTrue(by_id[88]["stolen"])
        self.assertEqual(by_id[88]["stolen_heat"], 45)
        self.assertNotIn("stolen", by_id[89])
        self.assertNotIn("stolen_heat", by_id[89])
        queried = self.read(stock_query=dict(item_ids=[88, 89], generation=self.generation))["items"]
        self.assertEqual((queried[0]["stolen"], queried[0]["stolen_heat"]), (True, 45))
        self.assertNotIn("stolen", queried[1])

    def test_reload_and_interrupted_publication(self):
        self.event(1, op="baseline", items=[self.bottle])
        self.head(1)
        self.read()
        self.event(2, op="delta", upsert=[], remove=[7])
        self.head(3)
        with self.assertRaises(FileNotFoundError):
            self.read()
        self.head(1)
        self.assertEqual(self.read()["items"], [self.bottle])
        self.generation = "b" * 32
        self.event(1, op="baseline", items=[])
        self.head(1)
        self.assertEqual(self.read()["items"], [])

    def test_item_details_water_containers_purifiers_and_capacities(self):
        self.put(self.generation + "-stock-categories.json", {"WATER": "水", "HOUSEHOLD_GOOD": "日用品"})
        empty_bottle = dict(
            id=31, name="沟渠水", kind="bottle", area="inventory", owned=True, quantity=1,
            categories=["HOUSEHOLD_GOOD"], size={"w": 1, "h": 2}, slot={"x": 0, "y": 1}, rotatable=True,
            water_container=True, water_ml=0, capacity_ml=500, empty=True, contains_water=False, estimated_value=12,
        )
        soap = dict(
            id=32, name="香皂", kind="soap", area="inventory", owned=True, quantity=1,
            categories=["HOUSEHOLD_GOOD"], size={"w": 1, "h": 1}, slot={"x": 1, "y": 1}, rotatable=False,
            estimated_value=15,
        )
        purifier = dict(
            id=33, name="微型淨水器", kind="portable_water_purifier", area="inventory", owned=True, quantity=1,
            categories=["HOUSEHOLD_GOOD"], size={"w": 2, "h": 1}, slot={"x": 2, "y": 0}, rotatable=True,
            charge_remaining=25, charge_max=300, liters_remaining=2.5, estimated_value=120,
        )
        caps = {"inventory": {"w": 24, "h": 10, "free_cells": 235, "largest_free": {"w": 20, "h": 10}},
                "showcase": {"w": 7, "h": 5, "free_cells": 35, "largest_free": {"w": 7, "h": 5}}}
        alcohol = dict(empty_bottle, id=34, name="小瓶酒精", empty=False, water_ml=75, liquid_ml=250,
                       liquid_main={"id":"alcohol","name":"酒精","percent":70})
        self.event(1, op="baseline", items=[empty_bottle, soap, purifier, alcohol], capacities=caps)
        self.put("head.json", dict(
            status="observed", slot=3, phase="CLOSED", generation=self.generation, revision=1,
            full_scans=1, load_scans=1, item_details_protocol=1, stock_categories_protocol=1, trade_panel_protocol=1,
        ))
        inv = self.read(area="inventory")
        self.assertEqual(inv["capacity"], caps["inventory"])
        self.assertEqual(inv["items"][0]["size"], {"w": 1, "h": 2})
        self.assertEqual(inv["items"][0]["slot"], {"x": 0, "y": 1})
        self.assertTrue(inv["items"][0]["rotatable"])
        self.assertTrue(inv["items"][0]["empty"])
        self.assertEqual(inv["items"][0]["water_ml"], 0)
        self.assertEqual(inv["items"][0]["estimated_value"], 12)
        self.assertEqual(inv["items"][2]["liters_remaining"], 2.5)
        water_matches = self.read(stock_query=dict(categories=["WATER"], owned=True))["items"]
        self.assertEqual([i["id"] for i in water_matches], [31])
        self.assertFalse(water_matches[0]["contains_water"])
        mixture = self.read(name="小瓶酒精")["items"][0]
        self.assertEqual((mixture["water_ml"], mixture["liquid_ml"], mixture["liquid_main"]),
                         (75, 250, alcohol["liquid_main"]))
        by_id = self.read(stock_query=dict(item_ids=[33], generation=self.generation))["items"][0]
        self.assertEqual((by_id["charge_remaining"], by_id["liters_remaining"]), (25, 2.5))

    def test_slim_shop_update_cursor_reset_dedup_and_offer_summary(self):
        import scene_server

        last_emitted = {}
        reset_update = {
            "status": "observed", "mode": "baseline", "reason": "cursor_reset",
            "slot": 3, "generation": self.generation, "revision": 5, "cursor": "c5",
            "fields": {"cash": 120, "day": 4, "phase": "OPEN"},
            "items": [{"id": 1, "name": "Soap"}, {"id": 2, "name": "Water"}],
        }
        summary = scene_server._slim_shop_update("item_menu", {"status": "observed"}, reset_update, {}, last_emitted)
        self.assertEqual(summary["mode"], "baseline_summary")
        self.assertEqual(summary["item_count"], 2)
        self.assertEqual(summary["next_tool"], "get_shop_updates")
        self.assertNotIn("items", summary)

        row_a = {"id": 10, "name": "Bottle", "area": "inventory"}
        delta_1 = {"status": "observed", "mode": "delta", "revision": 6, "cursor": "c6", "upsert": [row_a], "remove": [], "fields": {}}
        first = scene_server._slim_shop_update("move_items", {"status": "moved"}, delta_1, {}, last_emitted)
        self.assertEqual(len(first["upsert"]), 1)

        delta_2 = {"status": "observed", "mode": "delta", "revision": 7, "cursor": "c7", "upsert": [dict(row_a)], "remove": [], "fields": {}}
        second = scene_server._slim_shop_update("open_shop", {"status": "opened"}, delta_2, {}, last_emitted)
        self.assertEqual(second["status"], "unchanged")

        offer_rows = [{"id": 20 + i, "name": f"Item {i}"} for i in range(6)]
        delta_3 = {"status": "observed", "mode": "delta", "revision": 8, "cursor": "c8", "upsert": offer_rows, "remove": [], "fields": {}}
        third = scene_server._slim_shop_update(
            "next_customer",
            {"status": "called", "offer": {"summary_only": True, "count": 6}},
            delta_3,
            {"verbose": False},
            last_emitted,
        )
        self.assertNotIn("upsert", third)
        self.assertEqual(third["upsert_summary"], {"count": 6})

    def test_trash_excluded_from_default_queries_and_tags(self):
        caps = {area: {"capacity": 100} for area in ("inventory", "showcase", "front", "back")}
        inv_item = {"id": 101, "name": "清潔劑", "kind": "cleaner", "area": "inventory", "owned": True,
                    "quantity": 1, "size": {"w": 1, "h": 1}, "slot": {"x": 0, "y": 0}, "estimated_value": 10,
                    "categories": ["WATER"], "tags": ["WATER"], "bottle_label": "Pure"}
        trash_item = {"id": 102, "name": "廢棄水瓶", "kind": "junk_bottle", "area": "trash", "owned": True,
                      "quantity": 1, "size": {"w": 1, "h": 1}, "slot": {"x": 0, "y": 0}, "estimated_value": 1,
                      "categories": ["WATER"], "tags": ["WATER"], "bottle_label": "TrashLabel"}
        self.event(1, op="baseline", items=[inv_item, trash_item], capacities=caps)
        self.put("head.json", dict(
            status="observed", slot=3, phase="CLOSED", generation=self.generation, revision=1,
            full_scans=1, load_scans=1, item_details_protocol=1, stock_categories_protocol=1, trade_panel_protocol=1,
        ))
        default_all = self.read()
        self.assertEqual([i["id"] for i in default_all["items"]], [101])
        find_owned = self.read(stock_query=dict(owned=True))
        self.assertEqual([i["id"] for i in find_owned["items"]], [101])
        trash_only = self.read(area="trash")
        self.assertEqual([i["id"] for i in trash_only["items"]], [102])
        by_id = self.read(stock_query=dict(item_ids=[102], generation=self.generation))
        self.assertEqual([i["id"] for i in by_id["items"]], [102])
        import contextlib, sqlite3
        from stock_query import list_tags
        with contextlib.closing(sqlite3.connect(self.db)) as conn:
            tags = list_tags(conn, {}, {}, {}, set(), {})
        self.assertIn("Pure", tags["bottle_labels"])
        self.assertNotIn("TrashLabel", tags["bottle_labels"])


if __name__ == "__main__":
    unittest.main()
