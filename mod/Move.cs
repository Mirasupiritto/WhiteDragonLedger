using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private float nextCheck;
        private string processedCommand;
        private JObject processedReceipt;

        // Run on the game thread after manual changes have reached the journal.
        private void CheckMove()
        {
            if (Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 0.15f;
            var inbox = "move-" + generation + ".json";
            if (!ModHelper.ModDataFileExists(ModId, inbox)) return;
            var request = ReadInbox(inbox);
            if (request == null) return;
            string command = (string)request["command_id"];
            if (!AlreadyHandled("move", command, generation))
            {
                if (processedCommand != command)
                {
                    processedCommand = command;
                    // Keep an explicit unknown outcome if the native transfer throws.
                    processedReceipt = Receipt(request, "outcome_unknown");
                    try { processedReceipt = ExecuteMove(request); }
                    catch (Exception error) { Debug.LogException(error); }
                }
                StoreCommandReceipt("move", processedReceipt);
            }
            ModHelper.DeleteModDataFile(ModId, inbox);
        }

        private JObject Receipt(JObject request, string status)
        {
            var result = new JObject {
                ["command_id"] = (string)request["command_id"], ["status"] = status,
                ["generation"] = generation, ["slot"] = slot, ["revision"] = sequence,
                ["phase"] = phase, ["load_scans"] = loadScans, ["full_scans"] = fullScans,
                ["item_id"] = (int)request["item_id"], ["from"] = (string)request["source"],
                ["requested_area"] = (string)request["destination"],
                ["expected_revision"] = (int)request["revision"]
            };
            if (request["visit"] != null) result["visit"] = request["visit"];
            if (request["machine_id"] != null) result["machine_id"] = (int)request["machine_id"];
            return result;
        }

        private static bool IsOpenableStorageContainer(GameItem candidate) =>
            candidate != null && (IsSmugglerBayContainer(candidate) || candidate.IsTag("CONTAINER_TAG") || candidate.IsTag("BACKPACK_TAG"));

        private bool TryParseBayArea(string area, out GameItem bay, out GameInventory grid)
        {
            bay = null;
            grid = null;
            if (string.IsNullOrEmpty(area) || !area.StartsWith("bay:") ||
                !int.TryParse(area.Substring(4), out int ownerId) || ownerId <= 0 ||
                !itemsById.TryGetValue(ownerId, out var candidate) ||
                !GeneralHelper.IsItemEffectivelyOwned(candidate) ||
                !IsOpenableStorageContainer(candidate))
                return false;
            var bagGrid = candidate.contentWindow?.childElement as GameGridInventory;
            if (bagGrid == null) return false;
            bay = candidate;
            grid = bagGrid;
            return true;
        }

        private sealed class MoveRoute
        {
            public string Source, Destination;
            public GameItem SourceBay, DestBay, Machine, Item;
            public GameInventory SourceBayGrid, DestBayGrid, Target;
            public GameSlotInventory Container;
            public bool Loading, StockMove, BayMove, HiddenMove, TrashMove;
        }

        private JObject ExecuteMove(JObject request)
        {
            if ((long)request["expires_ms"] < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                return Receipt(request, "expired");
            if ((string)request["generation"] != generation)
                return Receipt(request, "stale_observation");

            int id = (int)request["item_id"];
            var route = ResolveRoute(request);
            var blocked = ValidateSource(request, id, route);
            if (blocked != null) return blocked;
            blocked = CheckDestinationSpace(request, route);
            if (blocked != null) return blocked;
            return PlaceItem(request, route, id);
        }

        private MoveRoute ResolveRoute(JObject request)
        {
            var route = new MoveRoute();
            route.Source = (string)request["source"];
            route.Destination = (string)request["destination"];
            TryParseBayArea(route.Source, out route.SourceBay, out route.SourceBayGrid);
            TryParseBayArea(route.Destination, out route.DestBay, out route.DestBayGrid);
            route.BayMove = route.SourceBay != null || route.DestBay != null;
            route.TrashMove = route.Destination == "trash" || route.Source == "trash";
            route.StockMove=(route.Source=="inventory" && route.Destination=="showcase") || (route.Source=="showcase" && route.Destination=="inventory");
            route.HiddenMove = route.Source == "hidden" || route.Destination == "hidden";
            return route;
        }

        private JObject ValidateSource(JObject request, int id, MoveRoute route)
        {
            if ((route.StockMove || route.BayMove) && request["visit"]!=null && (string)request["visit"]!=visitId)
                return Receipt(request, visitId==null ? "customer_left" : "customer_replaced");
            itemsById.TryGetValue(id, out route.Item);
            bool validArea = route.Source == "inventory" || route.Source == "showcase" || route.Source == "front" || route.Source == "back" || route.Source == "hidden" || route.Source == "trash" || route.SourceBay != null;
            bool allowAlreadyAtDest = route.Destination == "inventory" || route.Destination == "showcase" || route.Destination == "hidden" || route.Destination == "trash" || route.DestBay != null ||
                (route.Destination == "back" && request["visit"] != null && (string)request["visit"] == visitId);
            if (validArea && allowAlreadyAtDest && route.Source != route.Destination && (int)request["revision"] <= sequence &&
                route.Item?.parentInventory != null &&
                (GeneralHelper.IsItemOwned(route.Item) || (route.Source == "front" && route.Destination == "back")) &&
                ((route.DestBayGrid != null && route.Item.parentInventory == route.DestBayGrid) ||
                 (route.Destination == "trash" && IsInTrash(route.Item)) ||
                 (areas.TryGetValue(route.Item.parentInventory, out var current) && current == route.Destination)))
            {
                var settled = Receipt(request, "already_in_destination");
                settled["actual_area"] = route.Destination;
                settled["quantity"] = route.Item.unitCount;
                return settled;
            }
            if ((int)request["revision"] != sequence) return Receipt(request, "stale_observation");
            if (route.Item == null || route.Item.parentInventory == null)
                return Receipt(request, "source_changed");
            if (route.Source == "front" || route.Source == "back" || route.Destination == "front" || route.Destination == "back")
                return MoveCounterStock(request,route.Item,route.Source,route.Destination);
            if (route.Destination == "purifier" && request["machine_id"] != null &&
                itemsById.TryGetValue((int)request["machine_id"], out var portable) && portable?.identifier == "portable_water_purifier" &&
                GeneralHelper.IsItemEffectivelyOwned(portable) && StockLocation(portable) != null)
            {
                var redirect = Receipt(request, "wrong_operation");
                redirect["next_tool"] = "water_use";
                redirect["arguments"] = new JObject { ["source_id"]=LocalId(portable), ["target_id"]=id, ["mode"]="preview" };
                return redirect;
            }
            if (phase != "CLOSED" && phase != "MORNING")
            {
                bool allowedOpenMove = route.StockMove || (route.BayMove && !route.HiddenMove) || (route.TrashMove && !route.HiddenMove) ||
                    (route.HiddenMove && phase == "OPEN" && !PlayerStore.Instance.IsClientPresent());
                if (!allowedOpenMove || phase != "OPEN")
                {
                    if (route.HiddenMove)
                    {
                        var blocked = Receipt(request, "transfer_blocked");
                        blocked["reason"] = phase == "OPEN" && PlayerStore.Instance.IsClientPresent()
                            ? "customer_present" : "hidden_grid_closed_only";
                        return blocked;
                    }
                    return Receipt(request, "shop_open");
                }
                var entry=EmporiumEntry.Instance;
                bool needInv = route.StockMove || route.Source == "inventory" || route.Destination == "inventory";
                bool needShowcase = route.StockMove || route.Source == "showcase" || route.Destination == "showcase";
                if ((needShowcase && !entry.showcaseWindow.IsVisible()) || (needInv && !entry.invWindow.IsVisible()) || Interactable.isPaused)
                {
                    var blocked=Receipt(request,"transfer_blocked");
                    blocked["reason"]=Interactable.isPaused ? "paused" : "stock_window_hidden";
                    return blocked;
                }
            }
            if (route.HiddenMove)
            {
                if (StorePoster.Instance == null || !StorePoster.Instance.isPulled)
                {
                    var blocked = Receipt(request, "transfer_blocked");
                    blocked["reason"] = "poster_down";
                    blocked["next_tool"] = "toggle_poster";
                    return blocked;
                }
            }

            route.Loading = route.Destination == "purifier";
            if (route.Source == "purifier" || route.Loading)
            {
                if (request["machine_id"] == null || (route.Loading ? route.Source != "inventory" && route.Source != "showcase" : route.Destination != "inventory"))
                    return Receipt(request, "invalid_route");
                if (!itemsById.TryGetValue((int)request["machine_id"], out route.Machine) || !purifiers.Contains(route.Machine) ||
                    route.Machine.parentInventory == null || !areas.ContainsKey(route.Machine.parentInventory) ||
                    !GeneralHelper.IsItemOwned(route.Machine)) return Receipt(request, "machine_changed");
                route.Container = MachineHelper.GetBodyStorage(route.Machine, 2) as GameSlotInventory;
                if (route.Container == null) return Receipt(request, "machine_changed");
                if (route.Loading)
                {
                    if (route.Container.childItem == route.Item && route.Item.parentInventory == route.Container)
                    {
                        var settled = Receipt(request, "already_in_destination");
                        settled["actual_area"] = "purifier";
                        settled["quantity"] = route.Item.unitCount;
                        return settled;
                    }
                    if (route.Container.childItem != null) return Receipt(request, "purifier_occupied");
                    if (!areas.TryGetValue(route.Item.parentInventory, out var area) || area != route.Source)
                        return Receipt(request, "source_changed");
                    if (!route.Item.IsTag("LIQUID_CONTAINER_TAG") || route.Item.IsTag("WINE_CONTAINER_TAG"))
                        return Receipt(request, "not_water_bottle");
                }
                else if (route.Container.childItem != route.Item || route.Item.parentInventory != route.Container)
                    return Receipt(request, "source_changed");
            }
            else
            {
                bool validTrashRoute = route.TrashMove && route.Source != route.Destination &&
                    (route.Destination == "trash" ? (route.Source == "inventory" || route.Source == "showcase" || route.Source == "hidden" || route.SourceBay != null) :
                     route.Destination == "inventory");
                bool validHiddenRoute = route.HiddenMove && route.Source != route.Destination &&
                    (route.Source == "hidden"
                        ? (route.Destination == "inventory" || route.Destination == "showcase" || route.Destination == "trash" || route.DestBay != null)
                        : (route.Source == "inventory" || route.Source == "showcase" || route.SourceBay != null));
                bool validBayRoute = route.BayMove && route.Source != route.Destination &&
                    (route.SourceBay != null ? (route.Destination == "inventory" || route.Destination == "showcase" || route.Destination == "hidden" || route.Destination == "trash" || route.DestBay != null) :
                     (route.Source == "inventory" || route.Source == "showcase" || route.Source == "hidden"));
                if (route.Source == route.Destination ||
                    (!validHiddenRoute && !validBayRoute && !validTrashRoute && ((route.Source != "inventory" && route.Source != "showcase") ||
                    (route.Destination != "inventory" && route.Destination != "showcase"))))
                    return Receipt(request, "invalid_route");
                if (route.SourceBayGrid != null)
                {
                    if (route.Item.parentInventory != route.SourceBayGrid)
                        return Receipt(request, "source_changed");
                }
                else if (route.Source == "trash")
                {
                    if (!IsInTrash(route.Item))
                        return Receipt(request, "source_changed");
                }
                else if (!areas.TryGetValue(route.Item.parentInventory, out var actual) || actual != route.Source)
                    return Receipt(request, "source_changed");
            }
            if (!GeneralHelper.IsItemOwned(route.Item)) return Receipt(request, "not_owned");
            return null;
        }

        private JObject CheckDestinationSpace(JObject request, MoveRoute route)
        {
            var shop = EmporiumEntry.Instance;
            if (route.Destination == "trash")
            {
                if (route.Item.IsTag(GeneralHelper.IMPORTANT_TAG))
                {
                    var blocked = Receipt(request, "transfer_blocked");
                    blocked["reason"] = "important_item";
                    return blocked;
                }
                if (route.Item.IsTag(GeneralHelper.HAZARDOUS_WASTE_TAG) || IsHazardousWasteItem(route.Item))
                {
                    var blocked = Receipt(request, "transfer_blocked");
                    blocked["reason"] = "hazardous_waste_cannot_trash";
                    return blocked;
                }
                if (TrashGrid(shop) == null)
                    return Receipt(request, "transfer_blocked");
            }
            route.Target = route.Loading ? (GameInventory)route.Container :
                route.DestBayGrid != null ? route.DestBayGrid :
                route.Destination == "trash" ? TrashGrid(shop) :
                route.Destination == "hidden" ? shop.hiddenElement :
                route.Destination == "showcase" ? shop.showcaseElement : shop.invElement;
            if (route.Item.parentInventory.IsRemoveLocked() || route.Target.IsInsertLocked() || !route.Item.MayRemove())
                return Receipt(request, "locked");

            if ((route.Destination == "showcase" || route.Destination == "hidden" || route.Destination == "trash" || route.DestBayGrid != null) && !GraphUtils.CanAccept(route.Target, route.Item))
            {
                if (route.DestBayGrid != null && !IsSpaceFailure(route.Target, route.Item))
                {
                    var rejected = Receipt(request, "rejected_by_container");
                    rejected["reason"] = "rejected_by_container";
                    rejected["actual_area"] = route.Source;
                    return rejected;
                }
                string fullCode = route.Destination == "showcase" ? "showcase_full" : "no_space";
                var full = Receipt(request, fullCode);
                full["reason"] = route.Destination == "showcase" ? "showcase_full" : route.Destination == "trash" ? "trash_full" : route.DestBayGrid != null ? "bay_full" : "hidden_full";
                full["actual_area"] = route.Source;
                AttachSpaceFailure(route.Item, route.Target, full);
                return full;
            }
            if (!route.Loading && route.Destination == "inventory" && shop.invElement != null && !GraphUtils.CanAccept(shop.invElement, route.Item))
            {
                if (!IsSpaceFailure(shop.invElement, route.Item)) return Receipt(request, "transfer_blocked");
                var full = Receipt(request, "no_space");
                full["reason"] = "inventory_full";
                full["actual_area"] = route.Source;
                AttachSpaceFailure(route.Item, shop.invElement, full);
                return full;
            }
            return null;
        }

        private JObject PlaceItem(JObject request, MoveRoute route, int id)
        {
            // The native placement routine enforces available space and slot rules.
            int quantityBefore = route.Item.unitCount;
            var sourceInv = route.Item.parentInventory;
            int targetBefore = route.TrashMove ? KindQuantity(route.Target, route.Item.identifier) : 0;
            if (route.TrashMove)
            {
                try
                {
                    if (route.Destination == "trash") GraphUtils.TryAcceptOnce(route.Target, route.Item);
                    else ModHelper.MoveItemToInventory(route.Item);
                }
                catch (NullReferenceException error)
                {
                    // SlotMarker patches can throw after accepting. Verify both grids before acknowledging.
                    Debug.LogWarning(error.ToString());
                }
            }
            else if (route.Loading || route.Destination == "hidden" || route.DestBayGrid != null)
            {
                if (!GraphUtils.CanAccept(route.Container ?? route.Target, route.Item)) return Receipt(request, route.Loading ? "slot_rejected" : "no_space");
                GraphUtils.TryAcceptOnce(route.Container ?? route.Target, route.Item);
            }
            else if (route.Destination == "showcase") ModHelper.MoveItemToDisplayCase(route.Item);
            else ModHelper.MoveItemToInventory(route.Item);
            if (route.TrashMove) TrashSummary(StoreStation.Instance.dayCounter);
            changed.Add(route.Item);
            ScanKnownIdentities();
            FlushChanges();
            return ObserveOutcome(request, route, id, sourceInv, quantityBefore, targetBefore);
        }

        private JObject ObserveOutcome(JObject request, MoveRoute route, int id, GameInventory sourceInv, int quantityBefore, int targetBefore)
        {
            var shop = EmporiumEntry.Instance;
            string observed = null;
            bool consumedByTarget = route.TrashMove && route.Item.parentInventory == null &&
                !sourceInv.childItems.Contains(route.Item) && KindQuantity(route.Target, route.Item.identifier) - targetBefore == quantityBefore;
            if (route.DestBayGrid != null && route.Item.parentInventory == route.DestBayGrid) observed = route.Destination;
            else if (route.Destination == "trash" && ((route.Target.childItems.Contains(route.Item) && !sourceInv.childItems.Contains(route.Item)) || consumedByTarget)) observed = "trash";
            else if (route.SourceBayGrid != null && route.Item.parentInventory == route.SourceBayGrid) observed = route.Source;
            else if (route.Source == "trash" && IsInTrash(route.Item)) observed = "trash";
            else if (route.Source == "trash" && (route.Target.childItems.Contains(route.Item) || consumedByTarget)) observed = "inventory";
            else if (route.Item.parentInventory != null) areas.TryGetValue(route.Item.parentInventory, out observed);
            if (route.Container != null && route.Item.parentInventory == route.Container) observed = "purifier";
            bool sourceCleared = route.Container == null || (route.Loading ? route.Container.childItem == route.Item : route.Container.childItem == null);
            bool quantityMatches = route.Item.unitCount == quantityBefore || consumedByTarget;
            string status = sourceCleared && observed == route.Destination && quantityMatches ? "moved" :
                observed == route.Source && route.Item.unitCount == quantityBefore ? "not_moved" : "outcome_unknown";
            var spaceTarget = !route.Loading && route.Destination == "showcase" ? route.Target : !route.Loading && route.Destination == "inventory" ? shop.invElement : null;
            if (status == "not_moved" && spaceTarget != null && !GraphUtils.CanAccept(spaceTarget, route.Item) && IsSpaceFailure(spaceTarget, route.Item))
                status = route.Destination == "showcase" ? "showcase_full" : "no_space";
            var result = Receipt(request, status);
            if (status == "showcase_full" || status == "no_space")
            {
                result["reason"] = route.Destination == "showcase" ? "showcase_full" : "inventory_full";
                AttachSpaceFailure(route.Item, spaceTarget, result);
            }
            if (route.Container != null)
            {
                result["machine_key"] = route.Machine.uniqueId;
                result["bottle_key"] = route.Item.uniqueId;
                result["bottle_id"] = id;
                if (route.Loading)
                {
                    result["slot_bottle_id"] = route.Container.childItem == null ? JValue.CreateNull() : (JToken)LocalId(route.Container.childItem);
                    result["machine"] = route.Machine.GetDisplayName(true);
                }
                else result["source_slot_empty"] = route.Container.childItem == null;
                result["available_strips"] = AvailableStrips();
                nextView = 0;
                RefreshDesk();
            }
            else
            {
                result["name"] = route.Item.GetDisplayName(true);
                result["kind"] = route.Item.identifier;
            }
            if (BottleLabel(route.Item) is string label) result["bottle_label"] = label;
            if (route.SourceBay != null) result["from_container"] = FromContainerJson(route.SourceBay);
            result["actual_area"] = observed;
            result["quantity"] = consumedByTarget ? quantityBefore : route.Item.unitCount;
            AttachReceiptIdentityChanges(result);
            return result;
        }
    }
}
