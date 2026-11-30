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

    def test_scan_two_targets(self):
        readings = [{"components": [], "total_ml": n} for n in (2, 7)]
        with patch.object(liquid.ledger, "lookup", return_value={"status":"observed","items":[self.scanner]}), \
                patch.object(liquid, "_use_scanner", side_effect=[
                    (True, {"scan": reading}, rev) for reading, rev in zip(readings, (2, 3))]) as use:
            result = self.tool("scan")([201, 203], "g", 1)
        self.assertEqual(result["results"], [{"target_id": t, "scan": r} for t,r in zip((201,203),readings)])
        self.assertEqual(use.call_args.args[-1], 2)
