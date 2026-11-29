using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private static JObject InjuryView()
        {
            var health = PlayerStore.Instance?.healthData;
            int woundState = health?.woundState ?? 0;
            bool stable = health?.isWoundStable ?? true;
            bool fresh = health?.isWoundedFresh ?? false;
            bool serious = woundState > 0 && HealthData.IsSeriouslyWounded();
            string severity = woundState <= 0 ? "none" : serious ? "major" : "minor";
            string name = severity == "none" ? "無傷勢" : severity == "major" ? "重傷" : "輕傷";
            string effect;
            if (severity == "none")
                effect = "無負面效果";
            else if (severity == "major")
                effect = "重傷無法夜間出門" + (fresh ? "且本次外出無法繼續拾荒" : "") +
                    (stable ? "；傷勢已穩定（睡覺每晚恢復，降至輕傷後可恢復夜間行動）"
                            : "；傷勢未穩定（過夜有 10% 機率惡化，可用繃帶止血穩定）");
            else
                effect = (fresh ? "本次外出受傷，今夜無法繼續在垃圾場拾荒" : "輕傷可夜間出門拾荒") +
                    (stable ? "；傷勢已穩定（睡覺每晚恢復）"
                            : "；傷勢未穩定（過夜有 10% 機率惡化為重傷，可用繃帶止血穩定）");
            return new JObject {
                ["severity"] = severity, ["name"] = name, ["effect"] = effect,
                ["wound_state"] = woundState, ["serious"] = serious, ["stable"] = stable, ["fresh"] = fresh
            };
        }

        private static string ScavengeBlockedReason()
        {
            if (PlayerStore.Instance?.healthData?.isWoundedFresh == true) return "injured";
            if (ScavHelper.GetMaxScavAttempts() <= 0) return "no_attempts";
            if (ScavHelper.GetScavTimeLeft() <= 0) return "out_of_time";
            if (MapUIManager.Instance != null && MapUIManager.Instance.IsInTransit) return "searching";
            return "unavailable";
        }

        private static string VisibleNotification()
        {
            var notifier = ReputationUIManager.Instance;
            if (notifier == null || notifier.reputationNotifier == null || !notifier.reputationNotifier.activeInHierarchy)
                return null;
            string text = notifier.reputationNotifierTMP?.text;
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        // Native game IDs are scoped to this observed trip. No night item enters the shop ID map.
        private sealed class NightInventory
        {
            public readonly JObject View = new JObject();
            public readonly Dictionary<string, GameInventory> Slots = new Dictionary<string, GameInventory>();
            public GameItem Bag;
            public bool Inline;

            public NightInventory()
            {
                var shop = EmporiumEntry.Instance;
                bool visible = shop.afterhourWindow != null && shop.afterhourWindow.IsVisible();
                View["location"] = MapUIManager.Instance.Current.Id;
                if (HomeRoute.Enabled) View["home_route"] = HomeRoute.Read();
                View["inventory_visible"] = visible;
                View["can_move"] = visible && !shop.afterhourWindow.isLocked && PlayerStore.Instance.lockAllInventoryFlag == 0;
                View["can_return"] = shop.afterhourInventory.childItems.Count == 0;
                View["can_return_abandoning_ground"] = !MapUIManager.Instance.IsInTransit;
                View["injury"] = InjuryView();
                if (VisibleNotification() is string notice) View["notification"] = notice;
                if ((string)View["location"] == "dumping_ground")
                {
                    bool canScavenge = ScavHelper.CanScavenge();
                    View["can_scavenge"] = canScavenge;
                    View["scav_time_left"] = ScavHelper.GetScavTimeLeft();
                    View["minor_wound_chance"] = ScavHelper.GetMinorWoundChance();
                    View["major_wound_chance"] = ScavHelper.GetMajorWoundChance();
                    if (!canScavenge) View["scavenge_blocked_reason"] = ScavengeBlockedReason();
                }
                if (!visible) return;
                Slots.Add("ground", shop.afterhourInventory);
                Slots.Add("left", shop.afterhourPocketSlotInvLeft);
                Slots.Add("right", shop.afterhourPocketSlotInvRight);
                var equipment = shop.afterhourPocketSlotInvBackpack;
                Slots.Add("backpack", equipment);
                Bag = equipment.childItems.FirstOrDefault(i => i.contentWindow != null && GeneralHelper.IsItemOwned(i) && !GeneralHelper.IsDisplayOnly(i));
                if (Bag != null)
                {
                    var window = Bag.contentWindow;
                    Inline = equipment.stealUI && window.childElement != null && equipment.children.Any(n => n == window.childElement);
                    View["bag_id"] = Bag.GetUniqueID();
                    View["bag_display"] = Inline ? "inline" : window.IsVisible() ? "window" : "closed";
                    if ((Inline || window.IsVisible()) && !GeneralHelper.IsItemLocked(Bag) && (Inline || !window.isLocked))
                        WalkVisible(window.childElement, "bag", null, null, (element, path, role, label) =>
                        {
                            if (element is GameInventory slot) Slots.Add(path, slot);
                        });
                }
                var slots = new JObject();
                var capacities = new JObject();
                foreach (var entry in Slots)
                {
                    slots[entry.Key] = new JArray(entry.Value.childItems.Where(i => !GeneralHelper.IsDisplayOnly(i)).Select(i =>
                    {
                        var itemRow = new JObject { ["id"] = i.GetUniqueID(), ["name"] = i.GetDisplayName(true),
                            ["kind"] = i.identifier, ["quantity"] = i.unitCount };
                        AddGeometryFields(i, itemRow);
                        return itemRow;
                    }));
                    if (InventoryCapacity(entry.Value) is JObject cap)
                    {
                        if (entry.Key == "left" || entry.Key == "right") cap["accepts"] = "one_item_any_size";
                        capacities[entry.Key] = cap;
                    }
                }
                View["slots"] = slots;
                if (capacities.Count > 0) View["capacities"] = capacities;
            }
        }

        private static List<GameItem> NightOffers()
        {
            var shop = EmporiumEntry.Instance;
            var items = new List<GameItem>();
            if (shop.frontInvWindow.IsVisible()) items.AddRange(shop.frontInvinvElement.childItems);
            if (shop.backInvWindow.IsVisible()) items.AddRange(shop.backInvinvElement.childItems);
            return items.Where(i => !GeneralHelper.IsItemOwned(i) && !GeneralHelper.IsDisplayOnly(i)).ToList();
        }

        private static JObject NightShopView()
        {
            int cash = PlayerStore.Instance.playerCash;
            return new JObject { ["location"] = MapUIManager.Instance.Current.Id, ["cash"] = cash,
                ["offers"] = new JArray(NightOffers().Select(item => NightOfferRow(item, cash))) };
        }

        private static JObject NightOfferRow(GameItem item, int cash)
        {
            long price = item.GetNegociatedValue();
            var row = new JObject {
                ["item_id"] = item.GetUniqueID(), ["name"] = item.GetDisplayName(true), ["kind"] = item.identifier,
                ["stock"] = item.unitCount, ["price"] = price, ["can_afford"] = cash >= price,
                ["price_source"] = item.parentInventory == EmporiumEntry.Instance.backInvinvElement ? "table_quote" : "before_weighing"
            };
            AddMerchandiseFields(item, row);
            return row;
        }

        private static string BuyNightOffer(JObject request, JObject receipt)
        {
            var shop = EmporiumEntry.Instance;
            var store = PlayerStore.Instance;
            var client = store.currentClientInstance?.GetClientBlueprint();
            if (client == null || client.isBusinessComplete || client.isRegularSellDisable ||
                !client.IsClientSelling() || NegociationUIManager.IsTradeLocked() || store.lockAllFlag != 0 ||
                store.lockAllInventoryFlag != 0 || MapUIManager.Instance.IsInTransit) return "trade_unavailable";
            var item = NightOffers().FirstOrDefault(i => i.GetUniqueID() == (int)request["item_id"]);
            long price = (long)request["price"];
            if (item == null || price < 0 || price != item.GetNegociatedValue()) return "offer_changed";
            int before = store.playerCash;
            if (price > before) return "insufficient_cash";
            var night = new NightInventory();
            if ((bool?)night.View["can_move"] != true || GeneralHelper.IsItemLocked(item) || !item.MayRemove())
                return "transfer_blocked";
            if (item.parentInventory != shop.backInvinvElement)
            {
                if (!GraphUtils.CanAccept(shop.backInvinvElement, item)) return "counter_unavailable";
                int units = item.unitCount;
                ModHelper.MoveItemToBackCounter(item);
                if (item.parentInventory != shop.backInvinvElement || item.unitCount != units ||
                    item.GetNegociatedValue() != price) return "offer_changed";
            }
            string kind = item.identifier;
            int quantity = item.unitCount;
            var counts = night.Slots.ToDictionary(k => k.Key, k => KindQuantity(k.Value, kind));
            NegociationUIManager.Instance.BuyMultipleItem(new List<GameItem> { item });
            receipt["cash_after"] = store.playerCash;
            receipt["cash_paid"] = before - store.playerCash;
            receipt["item_id"] = (int)request["item_id"];
            if ((long)receipt["cash_paid"] != price || !GeneralHelper.IsItemOwned(item)) return "purchase_unconfirmed";
            if (item.parentInventory == shop.backInvinvElement)
            {
                foreach (string slot in new[] { "left", "right", "ground" })
                {
                    if (!GraphUtils.CanAccept(night.Slots[slot], item)) continue;
                    GraphUtils.TryAcceptOnce(night.Slots[slot], item);
                    if (item.parentInventory != shop.backInvinvElement) break;
                }
            }
            foreach (var slot in night.Slots)
                if (KindQuantity(slot.Value, kind) - counts[slot.Key] == quantity)
                {
                    receipt["actual_area"] = slot.Key;
                    if (slot.Value.childItems.Contains(item)) AddGeometryFields(item, receipt);
                    return "purchased";
                }
            if (item.parentInventory == shop.backInvinvElement) receipt["actual_area"] = "back";
            return "purchase_unconfirmed";
        }

        private string ActOutside(NightInventory night, JObject request, JObject receipt)
        {
            string action = (string)request["action"];
            if (PlayerStore.Instance.lockAllFlag != 0) return "locked";
            var map = MapUIManager.Instance;
            if (action == "route") return HomeRoute.Choose((string)request["target"], receipt);
            if (action == "return")
                return ReturnFromLocation(night, map, request, receipt);
            if (action == "scavenge")
                return ScavengeLocation(night, map, receipt);
            if (!(bool)night.View["can_move"]) return "inventory_unavailable";
            int id = (int)request["item_id"];
            if (action == "open_bag" || action == "close_bag")
                return SetOutsideBagOpen(night, action, id, receipt);
            if (action != "move") return "unknown_action";
            return MoveOutsideItem(night, id, request, receipt);
        }

        private string ReturnFromLocation(NightInventory night, MapUIManager map, JObject request, JObject receipt)
        {
            bool abandonGround = (bool?)request["abandon_ground"] == true;
            if (!(bool)night.View["can_return"] && !abandonGround) return "collect_ground_first";
            if (HomeRoute.Enabled) return HomeRoute.Return(map, abandonGround && !(bool)night.View["can_return"], receipt);
            if (abandonGround && !(bool)night.View["can_return"])
            {
                receipt["abandoned_ground_count"] = EmporiumEntry.Instance.afterhourInventory.childItems.Count;
                map.ReturnNow();
            }
            else
            {
                map.Return();
            }
            return "return_requested";
        }

        private string ScavengeLocation(NightInventory night, MapUIManager map, JObject receipt)
        {
            if ((bool?)night.View["can_scavenge"] != true)
            {
                if (night.View["scavenge_blocked_reason"] != null)
                    receipt["scavenge_blocked_reason"] = night.View["scavenge_blocked_reason"].DeepClone();
                receipt["injury"] = night.View["injury"].DeepClone();
                return "scavenge_unavailable";
            }
            int woundBefore = PlayerStore.Instance?.healthData?.woundState ?? 0;
            bool freshBefore = PlayerStore.Instance?.healthData?.isWoundedFresh ?? false;
            map.ScavengeButtonClick();
            receipt["scav_time_left_before"] = night.View["scav_time_left"];
            if (map.Current?.Id == "dumping_ground")
            {
                receipt["scav_time_left_after"] = ScavHelper.GetScavTimeLeft();
                if (!ScavHelper.CanScavenge()) receipt["scavenge_blocked_reason"] = ScavengeBlockedReason();
            }
            var afterInjury = InjuryView();
            receipt["injury"] = afterInjury;
            int woundAfter = (int)afterInjury["wound_state"];
            bool freshAfter = (bool)afterInjury["fresh"];
            if (woundAfter > woundBefore)
                receipt["scavenge_outcome"] = (bool)afterInjury["serious"] ? "major_wound" : "minor_wound";
            else if (freshAfter && !freshBefore)
                receipt["scavenge_outcome"] = "injured";
            else
                receipt["scavenge_outcome"] = "completed";
            if (VisibleNotification() is string notice) receipt["notification"] = notice;
            if (ResponseInventory() != null) ObserveDecision("response_required", receipt);
            var confirm = GenericConfirmationUIManager.Instance;
            if (confirm != null && confirm.panel != null && confirm.panel.activeInHierarchy)
                receipt["confirmation"] = new JObject {
                    ["message"] = confirm.bodyTMP?.text,
                    ["confirm_label"] = confirm.confirmButtonTMP?.text,
                    ["cancel_label"] = confirm.cancelButtonTMP?.text
                };
            return "scavenge_requested";
        }

        private string SetOutsideBagOpen(NightInventory night, string action, int id, JObject receipt)
        {
            var bag = night.Bag;
            if (bag == null || bag.GetUniqueID() != id || GeneralHelper.IsItemLocked(bag)) return "bag_unavailable";
            if (night.Inline) return "inline_bag";
            if (bag.contentWindow.isLocked) return "locked";
            bool open = action == "open_bag";
            if (open == bag.contentWindow.IsVisible()) return "already_in_state";
            if (open)
            {
                if (ItemMouseDoubleClickHandler.current == null) return "bag_unavailable";
                ItemMouseDoubleClickHandler.current.OpenContentAction(bag, (Vector2)Input.mousePosition);
            }
            else bag.CloseContentWindow();
            receipt["bag_id"] = id;
            return bag.contentWindow.IsVisible() == open ? (open ? "opened" : "closed") : "unconfirmed";
        }

        private string MoveOutsideItem(NightInventory night, int id, JObject request, JObject receipt)
        {
            string from = (string)request["source"], to = (string)request["target"];
            if (!night.Slots.TryGetValue(from, out var origin) || !night.Slots.TryGetValue(to, out var target) || origin == target)
                return "slot_unavailable";
            var item = origin.childItems.FirstOrDefault(i => i.GetUniqueID() == id && !GeneralHelper.IsDisplayOnly(i));
            if (item == null || !GeneralHelper.IsItemOwned(item) || GeneralHelper.IsItemLocked(item) || !item.MayRemove() ||
                origin.IsRemoveLocked() || target.IsInsertLocked() || (item == night.Bag && to.StartsWith("bag")))
                return "transfer_blocked";
            if (!GraphUtils.CanAccept(target, item))
            {
                if (!IsSpaceFailure(target, item))
                {
                    if (to == "bag" || to.StartsWith("bag/"))
                    {
                        receipt["reason"] = "bag_rejects_kind";
                        AttachSpaceFailure(item, target, receipt);
                    }
                    return "transfer_blocked";
                }
                receipt["source"] = from;
                receipt["target"] = to;
                receipt["item_id"] = id;
                receipt["reason"] = "no_space";
                AttachSpaceFailure(item, target, receipt);
                return "no_space";
            }
            receipt["source"] = from;
            receipt["target"] = to;
            receipt["item_id"] = id;
            string moveStatus = TransferAndMeasure(item, origin, target, receipt, false);
            if (moveStatus == "not_moved" && IsSpaceFailure(target, item))
            {
                receipt["reason"] = "no_space";
                AttachSpaceFailure(item, target, receipt);
                return "no_space";
            }
            return moveStatus;
        }
    }
}
