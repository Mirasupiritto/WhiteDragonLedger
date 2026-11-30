using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private JObject waterPlan;
        private string waterUseToken;

        private string WaterArea(GameItem item)
        {
            var location = StockLocation(item);
            if (location == null) return null;
            var parents = (JArray)location["containers"];
            return parents.Count == 0 ? (string)location["area"] : "container/" + (int)parents.Last["owner_id"];
        }

        private static bool CanUseOnItem(GameItem source, GameItem target)
        {
            var native = ItemBehaviourManager.current;
            return native != null && ((source.MayTarget(target) && source.CanTarget(target)) ||
                (native.MayTarget(source,target) && native.CanTarget(source,target)));
        }

        private static void UseOnItem(GameItem source, GameItem target)
        {
            // Same ordering as the native select handler. Registered behaviours can change eligibility.
            ItemBehaviourManager.current.Target(source,target);
            if (source.MayTarget(target) && source.CanTarget(target)) source.Target(target);
        }

        private static string WaterOperation(GameItem source)
        {
            if (source.identifier == "water_test_strip" && source.IsTag("WATER_TESTING_STRIP_TAG") &&
                !source.IsTag(WaterTestHelper.IS_SPENT)) return "test";
            if (source.identifier == "water_tablet" && source.IsTag("WATER_PURIFICATION_TABLET")) return "tablet";
            if (source.identifier == "portable_water_purifier") return "purify";
            if (source.identifier == "water_ration" || source.identifier == "water_ration_small") return "ration";
            return source.IsTag("LIQUID_CONTAINER_TAG") ? "pour" : null;
        }

        private JObject PreviewFilter(GameItem source, GameItem target, GameItem filter)
        {
            int amount = Math.Max(0, Math.Min(WaterHelper.GetFreeCapacity(target), WaterHelper.GetCurrentCapacityUL(source)));
            var shares = WaterHelper.SplitProportionally(WaterHelper.GetLiquidParts(source), amount);
            int charge = DurabilityHelper.GetRealDurability(filter);
            int size = filter.GetTagReadonly("FILTER_SIZE_TAG").GetInt();
            int received = 0;
            var removed = new JArray();
            for (int i = 0; i < shares.Length; i++)
            {
                var liquid = Liquid.Liquids[i];
                int part = shares[i], remaining = part;
                if (filter.identifier == "uv_filter")
                    remaining = liquid.identifier == "microbe" ? 0 : part;
                else if (liquid.identifier != "microbe" && size <= liquid.particleSize && liquid.filterVolumeRemoved > 0)
                {
                    int minimum = (int)(part * liquid.filterMinimumPurity);
                    for (int step = 0; step < 10000 && charge > 0 && remaining > minimum; step++)
                    {
                        remaining = Math.Max(minimum, remaining - liquid.filterVolumeRemoved);
                        charge -= liquid.filterDurabilityUsage;
                    }
                }
                received += remaining;
                if (part > remaining)
                    removed.Add(new JObject { ["id"]=liquid.identifier, ["name"]=liquid.displayName, ["ml"]=(part-remaining)/1000.0 });
            }
            return new JObject { ["id"]=LocalId(filter), ["name"]=filter.GetDisplayName(true), ["removed"]=removed,
                ["target_ml_after"]=(WaterHelper.GetCurrentCapacityUL(target)+received)/1000.0 };
        }

        private static bool IsContainerReacting(GameItem item)
        {
            if (item == null || !item.IsTag("LIQUID_CONTAINER_TAG")) return false;
            var parts = LiquidParts.Read(item);
            bool hasAcid = false, hasBase = false, hasProtein = false, hasPaste = false, hasChlorine = false, hasMicrobe = false, hasAlcohol = false;
            foreach (var part in parts)
            {
                switch (part.Key.identifier)
                {
                    case "acid": hasAcid = true; break;
                    case "base": hasBase = true; break;
                    case "protein": hasProtein = true; break;
                    case "dream_cap_mush":
                    case "nightmare_cap_mush":
                    case "coffee_mush":
                        hasPaste = true; break;
                    case "chlorine": hasChlorine = true; break;
                    case "microbe": hasMicrobe = true; break;
                    case "alcohol": hasAlcohol = true; break;
                }
            }
            return (hasAcid && hasBase) || (hasProtein && (hasAcid || hasBase)) ||
                (hasPaste && item.IsTag("HEATING_TAG")) || ((hasChlorine || hasAlcohol) && hasMicrobe);
        }

        private static JArray ChangedPlanFields(JObject current, JObject previous)
        {
            var changedFields = new JArray();
            if (current == null || previous == null) return changedFields;
            foreach (var prop in current.Properties())
            {
                if (!previous.TryGetValue(prop.Name, out var prevVal) || !JToken.DeepEquals(prop.Value, prevVal))
                    changedFields.Add(prop.Name);
            }
            foreach (var prop in previous.Properties())
            {
                if (current[prop.Name] == null) changedFields.Add(prop.Name);
            }
            return changedFields;
        }

        private string WaterUseAction(JObject request, JObject receipt)
        {
            var status = RunWaterUse(request, receipt);
            if (request["observe_ids"] is JArray ids)
            {
                var vessels = new JObject();
                foreach (int id in ids.Values<int>().Distinct())
                    if (itemsById.TryGetValue(id, out var item) && GeneralHelper.IsItemEffectivelyOwned(item) &&
                        item.IsTag("LIQUID_CONTAINER_TAG"))
                        vessels[id.ToString()] = new JObject { ["area"]=WaterArea(item),
                            ["ul"]=WaterHelper.GetCurrentCapacityUL(item),
                            ["capacity_ul"]=WaterHelper.GetTotalCapacityML(item) * 1000L,
                            ["dropper"]=item.IsTag(WaterHelper.LIQUID_CONTAINER_DROPPER_TAG) };
                receipt["vessels"] = vessels;
            }
            return status;
        }

        private string RunWaterUse(JObject request, JObject receipt)
        {
            string mode = (string)request["mode"];
            if (mode == "preview")
            {
                waterPlan = null;
                return PrepareWaterUse(request, receipt, false, false);
            }
            if (mode == "apply_now") return PrepareWaterUse(request, receipt, true, true);
            if (mode == "apply") return ApplyWaterPreview(request, receipt);
            return "invalid_action";
        }

        private string ApplyWaterPreview(JObject request, JObject receipt)
        {
            if (waterPlan == null || waterUseToken != (string)request["use_token"])
            {
                receipt["reason"] = waterPlan == null ? "no_active_preview" : "stale_use_token";
                return "water_plan_changed";
            }
            return PrepareWaterUse(request, receipt, true, false);
        }

        private string PrepareWaterUse(JObject request, JObject receipt, bool apply, bool applyNow)
        {
            var shop = EmporiumEntry.Instance;
            if (!itemsById.TryGetValue((int)request["source_id"], out var source) || source == null ||
                !GeneralHelper.IsItemEffectivelyOwned(source))
            {
                receipt["reason"] = source == null ? "item_missing" : source == shop.faucet ? "use_faucet_as_target" : "not_owned";
                return "source_unavailable";
            }
            string origin = WaterArea(source);
            string operation = WaterOperation(source);
            if (origin == null || operation == null || GeneralHelper.IsDisplayOnly(source) ||
                GeneralHelper.IsItemLocked(source) || !source.MaySelectSlotItem() || !source.CanSelectSlotItem())
            {
                bool tabletContainer = source.identifier == "water_tablet_container" || source.identifier == "water_test_container";
                receipt["reason"] = source == shop.faucet ? "use_faucet_as_target" : origin == null ? "unknown_location" :
                    tabletContainer ? "open_container_first" : operation == null ? "unsupported_source" : "selection_locked";
                if (tabletContainer)
                {
                    receipt["next_tool"]="inspect_item_window";
                    receipt["arguments"]=new JObject { ["owner_id"]=LocalId(source), ["open_if_closed"]=true };
                    receipt["required_kind"]=source.identifier == "water_test_container" ? "water_test_strip" : "water_tablet";
                    receipt["hint"]="Take one matching item from its slot using transfer_slot_item, then water_use(source_id=item_id, target_id=bottle_id, mode=preview).";
                }
                return "source_unavailable";
            }

            var destination = request["target_id"];
            GameItem target;
            string area;
            bool fixture = destination.Type == JTokenType.String;
            if (fixture)
            {
                area = (string)destination;
                if (operation != "pour") return "target_unavailable";
                if (area == "faucet" && shop.faucetWindow != null && shop.faucetWindow.IsVisible()) target = shop.faucet;
                else if (area == "drain" && shop.drainInvWindow != null && shop.drainInvWindow.IsVisible()) target = shop.drain;
                else return "target_unavailable";
            }
            else
            {
                if (!itemsById.TryGetValue((int)destination, out target) || target == null ||
                    !target.IsTag("LIQUID_CONTAINER_TAG"))
                {
                    if (target?.identifier == "water_test_container" || target?.identifier == "water_tablet_container")
                    {
                        receipt["reason"]="supply_box_is_not_water";
                        receipt["next_tool"]="inspect_item_window";
                        receipt["arguments"]=new JObject { ["owner_id"]=LocalId(target), ["open_if_closed"]=true };
                    }
                    return "target_unavailable";
                }
                area = WaterArea(target);
            }
            if (area == null || target == null || source == target || GeneralHelper.IsDisplayOnly(target) ||
                GeneralHelper.IsItemLocked(target) || (operation == "ration" && target.IsTag("WINE_CONTAINER_TAG")))
                return "target_unavailable";
            bool offered = !fixture && !GeneralHelper.IsItemEffectivelyOwned(target);
            if (offered && (operation != "test" || !source.IsTag("CAN_USE_ON_NON_OWNED_TAG") ||
                CounterStage() != "ready" || !((area == "front" && shop.frontInvWindow.IsVisible()) ||
                    (area == "back" && shop.backInvWindow.IsVisible())))) return "offered_water_unavailable";
            if (operation=="pour" && area!="faucet" && WaterHelper.GetCurrentCapacityUL(source)==0)
            {
                receipt["reason"]="source_empty";
                return "source_unavailable";
            }
            var notice = GenericConfirmationUIManager.Instance;
            if (Interactable.isPaused || (notice?.panel != null && notice.panel.activeInHierarchy) || !CanUseOnItem(source,target))
            {
                receipt["reason"] = Interactable.isPaused ? "paused" : notice?.panel?.activeInHierarchy == true ? "confirmation_open" :
                    !fixture && WaterHelper.GetCurrentCapacityUL(target) == 0 && (operation == "purify" || operation == "test" || operation == "tablet")
                        ? "container_empty" : "native_target_unavailable";
                return "target_blocked";
            }

            var plan = new JObject { ["revision"]=sequence, ["operation"]=operation, ["source_id"]=LocalId(source), ["from"]=origin,
                ["target_id"]=destination, ["target_item_id"]=LocalId(target), ["to"]=area, ["offered"]=offered,
                ["source_units"]=source.unitCount, ["phase"]=phase, ["visit"]=visitId };
            if (operation == "pour") plan["source_ul"] = WaterHelper.GetCurrentCapacityUL(source);
            if (operation == "pour" && !fixture && WaterHelper.GetFilterItem(target) is GameItem filter)
                plan["filter"] = PreviewFilter(source, target, filter);
            if (!fixture) plan["target_ul"] = WaterHelper.GetCurrentCapacityUL(target);
            if (operation == "test") plan["available_strips"] = AvailableStrips();
            bool lowRisk = (operation == "pour" && area == "faucet") || operation == "purify" || operation == "test";
            if (applyNow && !lowRisk)
            {
                receipt["operation"] = operation;
                receipt["reason"] = "requires_preview_and_apply";
                return "preview_required";
            }
            if (!apply)
                return PreviewWaterUse(plan, receipt);
            if (!applyNow && !JToken.DeepEquals(plan, waterPlan))
            {
                receipt["changed_fields"] = ChangedPlanFields(plan, waterPlan);
                if (IsContainerReacting(source) || (!fixture && IsContainerReacting(target)))
                {
                    receipt["reason"] = "reaction_in_progress";
                    receipt["next_action"] = "wait_for_reaction_and_retry";
                }
                return "water_plan_changed";
            }
            return UseWaterPlan(source, target, plan, operation, destination, area, fixture, notice, receipt);
        }

        private string PreviewWaterUse(JObject plan, JObject receipt)
        {
            waterPlan = plan;
            waterUseToken = Guid.NewGuid().ToString("N");
            receipt["plan"] = plan;
            receipt["use_token"] = waterUseToken;
            return "preview";
        }

        private string UseWaterPlan(GameItem source, GameItem target, JObject plan, string operation, JToken destination, string area, bool fixture, GenericConfirmationUIManager notice, JObject receipt)
        {
            waterPlan = null;
            int charge = operation == "purify" ? DurabilityHelper.GetRealDurability(source) : 0;
            receipt["operation"] = operation;
            receipt["source_id"] = plan["source_id"];
            receipt["target_id"] = destination;
            UseOnItem(source,target);
            changed.Add(source);
            if (!fixture) changed.Add(target);
            if (operation == "test")
            {
                receipt["available_strips"] = AvailableStrips();
                if (!source.IsTag(WaterTestHelper.IS_SPENT) ||
                    source.GetTagReadonly(WaterTestHelper.ASSOCIATED_ITEM_ID).GetInt() != target.uniqueId)
                    return "use_unconfirmed";
                var ui = WaterStripUIManager.Instance;
                if (ui != null && ui.currentWaterContainer == target)
                    WaterPanelAction(new JObject { ["mode"]="read" }, receipt);
                return "sample_taken";
            }
            if (operation == "purify")
            {
                if (notice?.panel != null && notice.panel.activeInHierarchy)
                {
                    return PurifierNoticeAction("read",null,receipt);
                }
                int remaining = DurabilityHelper.GetRealDurability(source);
                receipt["charge_remaining"] = remaining;
                receipt["liters_remaining"] = Math.Round(Math.Max(0, remaining) * 0.1, 1);
                int used = charge - remaining;
                receipt["charge_used"] = used;
                if (BottleLabel(target) is string purifiedLabel) receipt["bottle_label"] = purifiedLabel;
                receipt["water_ml"] = WaterHelper.IsEmpty(target) ? 0 : Math.Max(0, WaterHelper.GetCurrentCapacityUL(target)) / 1000;
                return used > 0 ? "purifier_used" : "use_unconfirmed";
            }
            if (!fixture) receipt["target_change_ul"] = WaterHelper.GetCurrentCapacityUL(target) - (int)plan["target_ul"];
            if (operation == "pour")
            {
                int delta = WaterHelper.GetCurrentCapacityUL(source) - (int)plan["source_ul"];
                receipt["source_change_ul"] = delta;
                bool transferred = fixture ? (area == "drain" ? delta < 0 : delta != 0) :
                    delta < 0 && (int)receipt["target_change_ul"] > 0;
                if (transferred && area == "faucet")
                {
                    if (BottleLabel(source) is string filledLabel) receipt["bottle_label"] = filledLabel;
                    receipt["water_ml"] = WaterHelper.IsEmpty(source) ? 0 : Math.Max(0, WaterHelper.GetCurrentCapacityUL(source)) / 1000;
                }
                return transferred ? "transferred" : "use_unconfirmed";
            }
            int units = source.parentInventory == null ? 0 : source.unitCount;
            int spent = (int)plan["source_units"] - units;
            receipt["units_used"] = spent;
            if (operation == "tablet")
            {
                if (spent != 1) return "use_unconfirmed";
                receipt["effect_pending"] = true;
                receipt["effect_pending_reason"] = "chlorine_dissolved_reacts_over_time_requires_retest";
                receipt["effect_pending_detail"] = "Water purification tablet dissolved (+15 ml chlorine). Microbe/contaminant reduction runs over 1-second ticks and overnight simulation, and clears test-strip exposure; retest afterwards to confirm purity.";
                return "tablet_used";
            }
            return spent == 1 && (int)receipt["target_change_ul"] > 0 ? "ration_used" : "use_unconfirmed";
        }
    }
}
