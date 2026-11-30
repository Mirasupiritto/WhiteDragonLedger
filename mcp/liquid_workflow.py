"""Batch liquid operations over the existing scanner and water menus."""
import time
from uuid import uuid4
from pydantic import BaseModel, Field


class PourPair(BaseModel):
    source_id: int = Field(gt=0, strict=True)
    target_id: int = Field(gt=0, strict=True)


class StopWhen(BaseModel):
    component: str = Field(min_length=1)
    at_most_ml: float = Field(ge=0, allow_inf_nan=False)


from chem_workflow import _use_scanner
from flow import Flow
import ledger


def equipment(folder, database, flow, scanner_id):
    stock = ledger.lookup(folder, database, owned=True)
    items = {item["id"]: item for item in stock.get("items", [])}
    if stock["status"] != "observed":
        return items, None, stock["status"]
    if stock.get("generation", flow.generation) != flow.generation:
        return items, None, "stale_observation"
    scanner = next((i for i in items.values() if i["kind"] == "chem_scanner"
                    and (scanner_id is None or scanner_id == i["id"])
                    and i["area"] in {"inventory", "showcase"}), None)
    return items, scanner, None if scanner else "missing_chemical_scanner"


def scan_one(flow, scanner, target):
    ok, reply, flow.rev = _use_scanner(flow.folder, scanner["id"], target, flow.generation, flow.rev)
    if not ok or not isinstance(reply.get("scan"), dict):
        return None, reply.get("reason") or (reply["status"] if not ok else "scan_missing")
    return reply["scan"], None


def pour(flow, source, target, ids, check=None, wait=30):
    deadline = time.monotonic() + wait
    args = dict(source_id=source, target_id=target, observe_ids=ids)
    while True:
        preview = flow.command("water_use", mode="preview", read_id=uuid4().hex, **args)
        plan = preview.get("plan", {})
        volumes = preview.get("vessels", {})
        if preview["status"] == "preview" and not volumes:
            return preview, "vessel_observation_unavailable"
        reason = check(volumes) if check and volumes else None
        if reason or preview["status"] != "preview" or plan.get("operation") != "pour":
            return preview, reason or preview.get("reason") or (
                "not_a_pour" if preview["status"] == "preview" else preview["status"])
        reply = flow.command("water_use", mode="apply", use_token=preview["use_token"], **args)
        if reply["status"] == "transferred":
            if "filter" in plan:
                reply["filter"] = plan["filter"]
            return reply, None
        if reply["status"] != "water_plan_changed" or reply.get("reason") != "reaction_in_progress":
            return reply, reply.get("reason") or reply["status"]
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return reply, "reaction_timeout"
        time.sleep(min(1, remaining))
        if time.monotonic() >= deadline:
            return reply, "reaction_timeout"


def component_ul(scan):
    return {row["id"]: row["ul"] for row in scan["components"]}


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

    @server.tool()
    def pour_batch(pairs: list[PourPair], generation: str, revision: int) -> dict:
        """Preview and apply ordered container pours. Reports confirmed pairs, filter losses and vessel volumes.
        A changing reaction plan is retried for up to 30 seconds. Use water_use for faucet or drain."""
        if not pairs or any(p.source_id == p.target_id for p in pairs):
            raise ValueError("Provide distinct source and target IDs for every pour")
        ids = list(dict.fromkeys(i for p in pairs for i in (p.source_id, p.target_id)))
        flow = Flow(folder, generation, revision)
        completed = []
        vessels = {}
        for pair in pairs:
            reply, error = pour(flow, pair.source_id, pair.target_id, ids)
            vessels = reply.get("vessels", vessels)
            if error:
                return flow.stop("pour", error, pair=pair.model_dump(), completed=completed,
                                 completed_count=len(completed), vessels=vessels, next_tool="water_use")
            result = dict(pair.model_dump(), source_change_ul=reply["source_change_ul"],
                          target_change_ul=reply["target_change_ul"])
            if "filter" in reply:
                result["filter"] = reply["filter"]
            completed.append(result)
        return {"status":"completed", "completed":completed, "completed_count":len(completed),
                "vessels":vessels, "revision":flow.rev}

    @server.tool()
    def titrate(reagent_id: int, dropper_id: int, target_id: int, doses: int, generation: str,
                revision: int, wait_seconds: float = 60, stop_when: StopWhen | None = None) -> dict:
        """Add up to doses full droppers. Wait for two equal scans one second apart after each dose.
        Set wait_seconds per reaction (default 60 seconds, maximum 120).
        stop_when uses a component ID and at_most_ml. Inspect completed doses and loaded dropper on failure."""
        ids = [reagent_id, dropper_id, target_id]
        if min(ids) < 1 or len(set(ids)) != 3 or doses < 1 or not 0 < wait_seconds <= 120:
            raise ValueError("Use three distinct positive IDs, positive doses and 0 < wait_seconds <= 120")
        flow = Flow(folder, generation, revision)
        items, scanner, error = equipment(folder, database, flow, None)
        history = []
        state = {}
        last = None

        def stopped(step, reason, tool):
            return flow.stop(step, reason, doses=history, vessels=state, scan=last, next_tool=tool)

        if error:
            return stopped("locate_scanner", error, "query_inventory")
        last, error = scan_one(flow, scanner, target_id)
        if error:
            return stopped("initial_scan", error, "item_menu")
        before = component_ul(last)

        def met(values):
            return stop_when and values.get(stop_when.component, 0) <= stop_when.at_most_ml * 1000

        def validate_fill(vessels):
            reagent, dropper, target = [vessels.get(str(i), {}) for i in ids]
            if not reagent or not target:
                return "vessel_unavailable"
            if not dropper.get("dropper"):
                return "dropper_unavailable"
            if dropper["ul"]:
                return "dropper_occupied"
            size = dropper["capacity_ul"]
            if reagent.get("ul", 0) < size:
                return "insufficient_reagent"
            if target.get("capacity_ul", 0) - target.get("ul", 0) < size:
                return "target_full"

        def validate_dose(vessels):
            dropper = vessels.get(str(dropper_id), {})
            target = vessels.get(str(target_id), {})
            if not dropper.get("dropper") or not target:
                return "vessel_unavailable"
            if dropper["ul"] != dropper["capacity_ul"]:
                return "dropper_volume_changed"
            if target["capacity_ul"] - target["ul"] < dropper["ul"]:
                return "target_full"

        for index in range(doses):
            if met(before):
                break
            for step, source, dest, guard in (("fill_dropper", reagent_id, dropper_id, validate_fill),
                                               ("dose_target", dropper_id, target_id, validate_dose)):
                reply, error = pour(flow, source, dest, ids, guard, wait_seconds)
                state = reply.get("vessels", state)
                if error:
                    return stopped(step, error, "water_use")
                dropper = state[str(dropper_id)]
                if dropper["ul"] != (dropper["capacity_ul"] if step == "fill_dropper" else 0):
                    return stopped(step, "partial_transfer", "water_use")
            dose = {"dose": index + 1}
            history.append(dose)
            deadline = time.monotonic() + wait_seconds
            previous = None
            while True:
                reading, error = scan_one(flow, scanner, target_id)
                if error:
                    return stopped("reaction_scan", error, "scan")
                last = reading
                current = component_ul(last)
                dose["delta_ul"] = {k: current.get(k, 0) - before.get(k, 0) for k in sorted(current.keys() | before.keys())
                                    if current.get(k, 0) != before.get(k, 0)}
                remaining = deadline - time.monotonic()
                if remaining < 0:
                    return stopped("wait_reaction", "reaction_timeout", "scan")
                if previous == current:
                    break
                if remaining < 1:
                    return stopped("wait_reaction", "reaction_timeout", "scan")
                previous = current
                time.sleep(1)
            before = current
        return {"status": "completed", "doses": history, "scan": last, "revision": flow.rev,
                "reason": "stop_when_met" if met(before) else "doses_complete"}
