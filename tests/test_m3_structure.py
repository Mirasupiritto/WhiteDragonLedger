"""Tests for M3: Flow, present_counter, pawnshop_tools facade split, and MCP tool snapshot."""
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mcp"))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import chem_workflow
from flow import Flow, present_counter
import journey
import pawnshop_tools
import scene
import scene_server
import stock_query
import trade_tools


EXPECTED_TOOL_NAMES = {
    # scene
    "get_scene", "get_travel_options", "wait_for_scene",
    # journey
    "scratch_card", "feedback_box", "starting_difficulty", "starting_perks",
    "get_specializations", "choose_specialization", "shop_activity", "travel_menu", "explore", "night_shop", "home",
    # chem_workflow
    "chem_finish", "scan", "titrate", "pour_batch",
    # trade_tools
    "report_client", "bargain", "get_shop_updates", "get_trade_context",
    "wait_for_shop_event", "get_shop_state", "trade_batch", "confirm_trade", "appraisal_inspect", "submit_appraisal",
    # shop_day
    "get_shop_status", "get_trash", "prepare_sleep", "night_service", "sleep",
    # counter_tools
    "advance_dialogue", "choose_dialogue", "response_choice", "get_buyer_context",
    "sell_order", "get_counter", "ring_customer", "next_customer", "finish_customer",
    "request_supplier_quote", "reopen_trade_tablet", "wait_for_opening",
    "barter_offer", "buy_merchant_batch", "pay_info_receipt", "open_shop",
    "dismiss_customer", "set_auto_receive", "close_shop", "wild_network",
    # stock_tools
    "get_shop_ledger", "dismiss_trade_ticket", "query_inventory", "list_stock_tags",
    "find_stock", "get_stock_items", "move_item", "move_items", "sort_inventory",
    "toggle_poster", "query_purchase_lots",
    # workstation_tools
    "item_menu", "item_panel", "inspect_item_window", "inspect_archive",
    "transfer_slot_item", "transfer_slot_items", "adjust_machine_control",
    "press_machine_button", "control_heat", "wait_for_machine",
    # water_tools
    "water_use", "fill_and_purify_bottles", "water_panel", "inspect_purifiers",
    "take_purifier_bottle", "put_purifier_bottle",
    # phone_tools
    "get_phone_contacts", "phone_keypad", "dial_contact",
    "choose_phone_service", "advance_phone_dialogue",
}


class M3StructureTests(unittest.IsolatedAsyncioTestCase):
    async def test_exposed_tool_list_snapshot(self):
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            root = Path(temp)
            db = root / "ledger.sqlite"
            server = scene_server.SceneServer(root)
            scene.register_scene_tools(server, root)
            journey.register(server, root)
            pawnshop_tools.register_pawnshop_tools(server, root, db)
            chem_workflow.register(server, root, db)

            listed = server._tool_manager.list_tools()
            names = {tool.name for tool in listed}
            self.assertEqual(names, EXPECTED_TOOL_NAMES)
            for tool in listed:
                self.assertTrue(tool.description, f"Missing description for {tool.name}")
                self.assertIsInstance(tool.parameters, dict)

    def test_trade_descriptions_expand_large_offer_only_when_requested(self):
        root = Path(".")
        server = scene_server.SceneServer(root)
        trade_tools.register(server, root, root / "ledger.sqlite", appraisal_assist=False)
        get_context = server._tool_manager.get_tool("get_trade_context").fn
        rows = [{"id": n, "name": "貨品", "price": n} for n in range(1, 7)]
        raw = dict(status="observed", slot=13, generation="a" * 32, revision=2, phase="OPEN",
                   counter=dict(stage="ready", visit="v", offer=dict(items=rows)))
        with patch("shopdesk.published", return_value=raw), patch("trade_tools.record_desk_visit"), \
                patch("counter.command", return_value={"status": "observed", "descriptions": {"6": "商品簡介"}}) as command:
            self.assertTrue(get_context()["offer"]["summary_only"])
            command.assert_not_called()
            detailed = get_context(include_descriptions=True)["offer"]["items"]
            self.assertEqual(detailed[-1]["description"], "商品簡介")
            self.assertNotIn("description", detailed[0])
            self.assertNotIn("description", rows[-1])

    def test_home_optional_mod_status_outside_home(self):
        for flags, expected in (
            ({"ai_emporium_loaded": False}, "mod_not_loaded"),
            ({"ai_emporium_loaded": True, "ai_emporium_home_compat": False}, "compat_disabled"),
        ):
            with patch("journey.read_scene", return_value={"status": "ready", "location": "pawnshop", **flags}):
                result = journey.command(Path("."), "home", "read", "", 0, "")
            self.assertEqual(result["status"], expected)

    def test_flow_and_present_counter_and_search_text(self):
        gen = "a" * 32
        flow = Flow(Path("."), gen, 3)
        with patch("counter.command", return_value={"status": "observed", "generation": gen, "revision": 4}):
            res = flow.command("item_menu", item_id=1, mode="read")
        self.assertEqual((res["revision"], flow.rev), (4, 4))
        stopped = flow.stop("step_a", "failed", extra=1)
        self.assertEqual(stopped, {
            "status": "stopped",
            "stopped_at": "step_a",
            "reason": "failed",
            "steps": {},
            "revision": 4,
            "extra": 1,
        })

        view = {
            "status": "observed",
            "generation": gen,
            "some_protocol": 1,
            "reception": {"token": "rt-1"},
            "heat": {"run_id": "r1", "status": "finished"},
        }
        with tempfile.TemporaryDirectory(dir=os.environ.get("LEDGER_TEST_TEMP")) as temp:
            db = Path(temp) / "ledger.sqlite"
            first = present_counter(view, folder=Path("."), database=db,
                                    summarize_offer=lambda x, verbose=False: x, strip=True)
            self.assertEqual(first["reception_token"], "rt-1")
            self.assertNotIn("some_protocol", first)
            self.assertIn("heat", first)

            second = present_counter(view, folder=Path("."), database=db,
                                     summarize_offer=lambda x, verbose=False: x, strip=True)
            self.assertNotIn("heat", second)

        self.assertEqual(stock_query.search_text("ABC"), "abc")
