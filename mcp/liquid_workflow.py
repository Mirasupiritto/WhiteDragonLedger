"""Batch liquid operations over the existing scanner and water menus."""
from chem_workflow import _use_scanner
from flow import Flow
import ledger


def equipment(folder, database, flow, scanner_id):
    stock = ledger.lookup(folder, database, owned=True)
    items = {item["id"]: item for item in stock.get("items", [])}
    if stock["status"] != "observed":
        return items, None, stock["status"]
    scanner = next((i for i in items.values() if i["kind"] == "chem_scanner"
                    and (scanner_id is None or scanner_id == i["id"])
                    and i["area"] in {"inventory", "showcase"}), None)
    return items, scanner, None if scanner else "missing_chemical_scanner"


def scan_one(flow, scanner, target):
    ok, reply, flow.rev = _use_scanner(flow.folder, scanner["id"], target, flow.generation, flow.rev)
    if not ok or not isinstance(reply.get("scan"), dict):
        return None, reply.get("reason") or (reply["status"] if not ok else "scan_missing")
    return reply["scan"], None


def register(server, folder, database):
    @server.tool()
    def scan(target_ids: list[int], generation: str, revision: int, scanner_id: int | None = None) -> dict:
        """Scan each target in order using an owned chemical scanner. Pass machine-slot vessel IDs directly."""
        if not target_ids or any(i < 1 for i in target_ids):
            raise ValueError("Provide positive target IDs")
        flow = Flow(folder, generation, revision)
        items, scanner, error = equipment(folder, database, flow, scanner_id)
        results = []
        if error:
            return flow.stop("locate_scanner", error, next_tool="query_inventory", results=results)
        for target in target_ids:
            reading, error = scan_one(flow, scanner, target)
            if error:
                return flow.stop("scan", error, target_id=target, location=items.get(target, {}).get("area"),
                                 results=results, next_tool="item_menu")
            results.append({"target_id": target, "scan": reading})
        return {"status": "completed", "results": results, "revision": flow.rev}
