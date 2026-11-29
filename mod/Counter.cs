using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private float nextCounterPoll;
        private JObject offerSnapshot;
        private string offerToken, counterVisit;
        private readonly CommandMailbox counterMailbox = new CommandMailbox();
        private readonly JArray openingLines = new JArray();
        private object lastSpokenLine, lastPage;
        private string pageToken;

        private void ObserveOpening()
        {
            if (counterVisit != visitId)
            {
                counterVisit = visitId;
                openingLines.Clear();
                lastSpokenLine = null;
                offerSnapshot = null;
                nextView = 0;
            }
            var dialog = DialogUIManager.Instance;
            if (merchant == null || dialog == null) return;
            var current = dialog.GetCurrentDialog();
            if (current == null || current == lastSpokenLine || dialog.IsLineStillDisplaying(current)) return;
            lastSpokenLine = current;
            var bubble = dialog.clientBubble;
            if (bubble == null || !bubble.gameObject.activeInHierarchy || bubble.textfield == null) return;
            string text = bubble.textfield.text;
            if (!string.IsNullOrWhiteSpace(text) && (openingLines.Count == 0 || (string)openingLines.Last != text))
                openingLines.Add(text);
        }

        private string CounterStage(bool sellingToBuyer = false)
        {
            if (WildNetworkUI.IsOpen) return "wild_network";
            if (ResponseInventory() != null) return "response_required";
            if (phase != "OPEN") return "shop_closed";
            var store = PlayerStore.Instance;
            if (CustomerDeparting(store)) return "customer_departing";
            if (merchant == null) return store.currentClientInstance == null ? "idle" : "arriving";
            if (!store.isClientArrived) return "arriving";
            var dialog = DialogUIManager.Instance;
            if (dialog != null)
            {
                var current = dialog.GetCurrentDialog();
                if (current != null && dialog.IsLineStillDisplaying(current)) return "speaking";
                if (dialog.IsChoice()) return "choice_required";
                if (dialog.isWaitingForManualAdvance) return "advance_required";
                // EndConversation clears the last line after the typewriter has finished.
                if (current != null) return "speaking";
                if (dialog.HasPausedConversation) return "conversation_paused";
            }
            bool appraisal = merchant.clientIntent == StoreClient.ClientIntent.APPRAISAL_SERVICE;
            bool appraisalActive = appraisal && (AppraisalItems().Count > 0 ||
                InspectionUIManager.Instance?.currentInspectingItem?.IsTag("APPRAISAL_ITEM") == true ||
                InspectionUIManager.Instance?.appraisalPanel?.activeInHierarchy == true);
            if (!appraisalActive && (StoreUIManager.Instance.isAboutToStartMainDialog ||
                (merchant.mainDialogue != null && (!merchant.isMainDialogueStarted || dialog == null))))
                return "awaiting_opening";
            if (merchant.isBusinessComplete) return "business_complete";
            if (NegociationUIManager.IsTradeLocked()) return "trade_locked";
            bool dealer = merchant.clientIntent == StoreClient.ClientIntent.INFORMATION_DEALER;
            if (dealer && (!merchant.isIntroduced || dialog == null)) return "awaiting_opening";
            if (appraisal && !appraisalActive && (!merchant.isIntroduced || dialog == null)) return "awaiting_opening";
            if (appraisal) return "appraisal";
            bool barter = IsPagedBarter();
            if (merchant.clientIntent==StoreClient.ClientIntent.BARTER && !barter) return "barter_unsupported";
            if (barter && (!merchant.isIntroduced || dialog == null)) return "awaiting_opening";
            if (!sellingToBuyer && !dealer && !barter && !merchant.IsClientSelling()) return "not_selling";
            var ui = NegociationUIManager.Instance;
            if (ui == null || !ui.IsOpen) return "tablet_closed";
            var frame = UnityEngine.Object.FindObjectOfType<NegotiationTabletFrame>();
            if (frame != null && frame.confirmRoot != null && frame.confirmRoot.activeInHierarchy) return "confirmation_required";
            return barter ? "barter" : dealer ? "information" : "ready";
        }

        private bool CanOpenShop()
        {
            var store = PlayerStore.Instance;
            return store.storeState == PlayerStore.StoreState.MORNING && StoreShutterButton.Instance != null &&
                store.lockShutterButtonFlag <= 0 && !store.isClientBeingArrested && !store.isHandlingShootout && store.CanStartDay();
        }

        private JObject lastDemand;
        private string lastDemandVisit;

        private void AttachDemandHighlights(JObject view)
        {
            if (!InventorySorting.DemandHighlightCompatEnabled) return;
            bool loaded = ModLoader.Mods.Any(mod => mod != null && mod.IsEnabled &&
                string.Equals(mod.Manifest?.ID, "hollow.clientdemandhighlight", StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                view["demand_highlight_status"] = "compat_unavailable";
                return;
            }
            var highlighted = new JArray();
            var shop = EmporiumEntry.Instance;
            if (shop != null)
            {
                foreach (var inv in new[] { shop.invElement, shop.showcaseElement, shop.frontInvinvElement, shop.backInvinvElement })
                {
                    if (inv == null) continue;
                    foreach (var item in inv.childItems)
                    {
                        if (item is GameItemElement element && element.rectTransform != null &&
                            element.rectTransform.GetComponentsInChildren<Transform>(false).Any(t => t != null && string.Equals(t.name, "CDH_Border", StringComparison.Ordinal)))
                            highlighted.Add(LocalId(item));
                    }
                }
            }
            view["highlighted_item_ids"] = highlighted;
        }

        private string ClientRole()
        {
            if (merchant == null) return null;
            if (merchant.barterOffer != null || merchant.clientIntent == StoreClient.ClientIntent.BARTER) return "barter";
            if (merchant.clientIntent == StoreClient.ClientIntent.DIALOGUE) return "dialogue";
            if (merchant.clientIntent == StoreClient.ClientIntent.APPRAISAL_SERVICE) return "appraisal";
            switch (merchant.clientIntent)
            {
                case StoreClient.ClientIntent.INFORMATION_DEALER:
                case StoreClient.ClientIntent.EXPEDITION:
                case StoreClient.ClientIntent.GUNSMITH:
                case StoreClient.ClientIntent.INSPECTION:
                case StoreClient.ClientIntent.LOAN_SHARK:
                case StoreClient.ClientIntent.PROCUREMENT_COLLECT:
                case StoreClient.ClientIntent.PROCUREMENT_OFFER:
                case StoreClient.ClientIntent.RENT:
                    return "service";
            }
            if (merchant.IsClientSelling()) return merchant.IsClientBuying() ? "buyer_seller" : "seller";
            if (merchant.IsClientBuying()) return "buyer";
            return "dialogue";
        }

        private static readonly string[] Protocols =
        {
            "appraisal_protocol", "heat_control_protocol", "machine_wait_protocol",
            "chemist_protocol", "item_panel_protocol", "item_menu_protocol",
            "inventory_sort_protocol", "barter_protocol", "dialogue_protocol",
            "night_bill_protocol", "dismiss_recheck_protocol", "wild_network_protocol",
            "trade_tools_protocol", "sale_resume_protocol", "water_use_protocol",
            "purifier_notice_protocol", "water_panel_protocol", "information_protocol",
            "batch_slot_protocol", "workstation_protocol", "archive_protocol",
            "poster_protocol",
        };

        private JObject CounterView()
        {
            var store = PlayerStore.Instance;
            string stage = CounterStage();
            var view = new JObject { ["stage"] = stage };
            foreach (string protocol in Protocols) view[protocol] = 1;
            view["can_open_shop"] = CanOpenShop();
            view["reception"] = ReceptionView();
            view["cash"] = store.playerCash;
            view["visit"] = visitId;
            view["customer"] = merchant?.displayName;
            view["lines"] = openingLines.DeepClone();
            if (ClientRole() is string clientRole) view["client_role"] = clientRole;
            if (merchant != null && !string.IsNullOrEmpty(merchant.identifier)) view["customer_id"] = merchant.identifier;
            AttachAppraisal(view);
            if (heatRun != null || lastHeat != null) view["heat"] = (heatRun?.Summary ?? lastHeat).DeepClone();
            if (stage=="barter_unsupported")
            {
                view["next_action"]=stage;
                view["reason"]="unsupported_native_barter_offer";
            }
            if (stage == "customer_departing") view["next_action"] = "上一位客人正在離場，等候即可。";
            if (paperCleanup != null && paperCleanup.Any(row => (string)row["status"] != "moved"))
                view["document_cleanup"] = new JArray(paperCleanup.Where(row => (string)row["status"] != "moved"));
            AttachDemand(view, stage);
            view["quote_ready"] = merchant != null && CounterStage(true) == "ready";
            view["quote"] = TableQuote();
            var backTableItems = new JArray();
            foreach (var item in EmporiumEntry.Instance.backInvinvElement.childItems)
                backTableItems.Add(new JObject {
                    ["id"]=LocalId(item), ["kind"]=item.identifier, ["area"]="back",
                    ["owned"]=GeneralHelper.IsItemOwned(item), ["hazardous"]=IsHazardousWasteItem(item)
                });
            if (backTableItems.Count > 0) view["table_items"] = backTableItems;
            ObserveDecision(stage, view);
            if (ObserveCustomerAlert() is JObject customerAlert) view["customer_alert"] = customerAlert.DeepClone();
            else DescribePendingCustomerAlert(view);
            AttachWantedMatch(view);
            AttachPosterMatch(view);
            AttachDemandHighlights(view);
            if (phase == "OPEN") view["waiting"] = store.GetClientInQueueCount();
            if (stage == "information")
                ObserveInformationReceipt(view);
            else
                informationToken = null;
            return AttachOffer(view, stage, store);
        }

        private void AttachAppraisal(JObject view)
        {
            if (merchant?.clientIntent == StoreClient.ClientIntent.APPRAISAL_SERVICE)
            {
                var appraisalView = AppraisalView();
                view["appraisal"] = appraisalView;
                if ((int)appraisalView["remaining_count"] > 0 && view["next_action"] == null)
                {
                    bool allHaveFeatures = ((JArray)appraisalView["items"]).All(row => row["visual_features"] != null);
                    view["next_action"] = allHaveFeatures ? "appraise_from_features" : "player_visual_check";
                }
            }
        }

        private void AttachDemand(JObject view, string stage)
        {
            if (lastDemandVisit != visitId) { lastDemand = null; lastDemandVisit = visitId; }
            if (stage == "ready" || stage == "not_selling" || stage == "tablet_closed" || stage == "confirmation_required")
            {
                var demand = PanelDemand();
                view["demand"] = demand;
                if ((string)demand?["status"] != "panel_closed") lastDemand = (JObject)demand.DeepClone();
            }
            else if (stage == "speaking")
            {
                bool stale = false;
                if (lastDemand != null) { view["demand"] = lastDemand.DeepClone(); stale = true; }
                if (merchant?.barterOffer != null && lastBarterView != null && barterSource == merchant.barterOffer)
                {
                    var cachedBarter = (JObject)lastBarterView.DeepClone();
                    if (barterToken != null) cachedBarter["barter_token"] = barterToken;
                    view["barter"] = cachedBarter;
                    stale = true;
                }
                if (stale) view["stale_during_speech"] = true;
            }
            if (observedVariety && visitId != null && view["demand"]?["max_per_kind"] == null)
                view["visit_variety"] = new JObject { ["source"]="trade_panel", ["status"]="last_visible_for_visit",
                    ["visit"]=visitId, ["max_per_kind"]=1, ["allocation_hint"]=VarietyHint,
                    ["sold_kinds"]=new JArray(merchant.varietyTrackingList.Distinct()) };
        }

        private JObject AttachOffer(JObject view, string stage, PlayerStore store)
        {
            if (stage != "ready") { offerSnapshot = null; return view; }

            var rows = new JArray();
            long sum = 0;
            var offered = EmporiumEntry.Instance.GetAllNonOwnedItem();
            if (offered.Count == 0)
            {
                offerSnapshot = null;
                view["stage"] = "no_goods";
                return view;
            }
            foreach (var item in offered)
            {
                var row = new JObject { ["id"] = LocalId(item), ["name"] = item.GetDisplayName(true),
                    ["kind"] = item.identifier, ["quantity"] = item.unitCount,
                    ["categories"] = new JArray(item.GetGameItemType()), ["price"] = item.GetNegociatedValue() };
                if (IsWaterContainerItem(item))
                {
                    AddWaterContainerFields(item,row);
                    if (BottleLabel(item) is string label) row["bottle_label"] = label;
                    var strip = WaterStripUIManager.Instance;
                    if (strip != null && strip.panel != null && strip.panel.activeInHierarchy && strip.currentWaterContainer == item)
                    {
                        string tested = VisibleText(strip.testedTMP);
                        if (!string.IsNullOrWhiteSpace(tested))
                            stripReadings[item] = new JObject { ["tested"]=tested, ["purity"]=VisibleText(strip.purityTMP) };
                    }
                    if (stripReadings.TryGetValue(item, out var reading)) row["last_strip"] = reading.DeepClone();
                }
                row["reference_price"] = row["price"];
                rows.Add(row);
                sum += (long)row["price"];
            }
            bool wholesale = merchant.isOfferWholesale;
            long total = wholesale ? store.GetWholesalePrice() : sum;
            var offer = new JObject { ["visit"] = visitId, ["items"] = rows, ["wholesale"] = wholesale,
                ["total"] = total,
                ["reference_total"] = sum, ["quoted_total"] = wholesale ? (JToken)total : JValue.CreateNull(),
                ["price_note"] = wholesale ? "整批開價已確認，逐件金額是參考價。" : "貨單金額是參考價，請以上櫃後的報價決定是否成交。" };
            var tableQuote = view["quote"] as JObject;
            if (!wholesale && tableQuote != null && (string)tableQuote["side"] == "buy")
            {
                var stagedRow = rows.FirstOrDefault(row => (int)row["id"] == (int)tableQuote["item_id"]);
                if (stagedRow != null)
                {
                    stagedRow["quoted_price"] = tableQuote["price"];
                    if (rows.Count == 1)
                    {
                        offer["quoted_total"] = tableQuote["price"];
                        offer["price_note"] = "已上櫃，報價來自當前交易平板。";
                    }
                }
            }
            if (!JToken.DeepEquals(offerSnapshot, offer))
            {
                offerToken = Guid.NewGuid().ToString("N");
                offerSnapshot = offer;
            }
            view["offer"] = offer.DeepClone();
            if (!wholesale && (merchant.isRegularSellDisable || (merchant.isMultiBuyDisabled && rows.Count > 1)))
                view["stage"] = "whole_batch_unavailable";
            else view["offer_token"] = offerToken;
            return view;
        }

        private static readonly Dictionary<string, Func<InventoryObserver, JObject, JObject, string>> CounterActions =
            new Dictionary<string, Func<InventoryObserver, JObject, JObject, string>>
        {
            ["item_panel"] = (desk, request, receipt) => desk.ItemPanelAction(request, receipt),
            ["item_menu"] = (desk, request, receipt) => desk.ItemMenuAction(request, receipt),
            ["read_item_details"] = (desk, request, receipt) => desk.ReadItemDetailsAction(request, receipt),
            ["sort_inventory"] = (desk, request, receipt) => desk.SortInventory(receipt),
            ["toggle_poster"] = (desk, request, receipt) => desk.TogglePosterAction(request, receipt),
            ["inspect_window"] = (desk, request, receipt) => desk.WorkstationAction(request, receipt),
            ["transfer_slot"] = (desk, request, receipt) => desk.WorkstationAction(request, receipt),
            ["transfer_slots"] = (desk, request, receipt) => desk.WorkstationAction(request, receipt),
            ["adjust_control"] = (desk, request, receipt) => desk.WorkstationAction(request, receipt),
            ["press_control"] = (desk, request, receipt) => desk.WorkstationAction(request, receipt),
            ["inspect_archive"] = (desk, request, receipt) => desk.WorkstationAction(request, receipt),
            ["close_archive"] = (desk, request, receipt) => desk.WorkstationAction(request, receipt),
            ["visible_windows"] = (desk, request, receipt) => desk.ObserveTradeWindows(receipt),
            ["bargain"] = (desk, request, receipt) => desk.BargainAction(request, receipt),
            ["barter"] = (desk, request, receipt) => desk.ActOnBarter(request, receipt),
            ["appraisal"] = (desk, request, receipt) => desk.AppraisalAction(request, receipt),
            ["appraisal_inspect"] = (desk, request, receipt) => desk.AppraisalInspectAction(request, receipt),
            ["appraisal_assist"] = (desk, request, receipt) => desk.AppraisalAssistAction(request, receipt),
            ["water_use"] = (desk, request, receipt) => desk.WaterUseAction(request, receipt),
            ["water_panel"] = (desk, request, receipt) => desk.WaterPanelAction(request, receipt),
            ["prepare_sleep"] = (desk, request, receipt) => desk.ActOnBill(request, receipt),
            ["night_service"] = (desk, request, receipt) => desk.ActOnBill(request, receipt),
            ["response_choice"] = (desk, request, receipt) => desk.SubmitDecision(request, receipt),
            ["choose_dialogue"] = (desk, request, receipt) => desk.SubmitDecision(request, receipt),
            ["sleep"] = (desk, request, receipt) => desk.SubmitSleep(request, receipt),
            ["phone_keypad"] = (desk, request, receipt) => desk.ActOnPhone(request, receipt),
            ["dial"] = (desk, request, receipt) => desk.ActOnPhone(request, receipt),
            ["phone_choice"] = (desk, request, receipt) => desk.ActOnPhone(request, receipt),
            ["phone_advance"] = (desk, request, receipt) => desk.ActOnPhone(request, receipt),
            ["open_shop"] = (desk, request, receipt) => desk.OpenShop(receipt),
        };

        private string ActAtCounter(JObject request, JObject receipt)
        {
            if ((long)request["expires_ms"] < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return "expired";
            string action = (string)request["action"];
            int requestedRevision = (int)request["revision"];
            bool recheckDismiss = action == "dismiss" && requestedRevision > 0 && requestedRevision < sequence;
            if ((string)request["generation"] != generation || (requestedRevision != sequence && !recheckDismiss))
                return "stale_observation";
            if (action == "heat_control") return HeatAction(request,receipt);
            if (action == "wild_network") return NetworkAction(request, receipt);
            if (WildNetworkUI.IsOpen && action != "visible_windows") return "wild_network_open";
            if (CounterActions.TryGetValue(action ?? string.Empty, out var handle)) return handle(this, request, receipt);
            if (phase != "OPEN") return "shop_closed";
            var store = PlayerStore.Instance;
            if (action == "auto_receive" || action == "close_shop") return ActOnReception(request, receipt);
            if (action == "ring") return RingCounter(store, request, receipt);
            ObserveVisit();
            if (action == "dismiss")
                receipt["revision_rechecked"] = recheckDismiss;
            if (visitId == null || (string)request["visit"] != visitId) return VisitMismatchStatus(receipt);
            if (action == "offer_descriptions") return ReadOfferDescriptions(request, receipt);
            if (action == "pay_info") return PayInformationReceipt(request, receipt);
            if (action == "dismiss") return DismissCustomer(request, receipt);
            if (action=="request_quote") return RequestSupplierQuote(request,receipt);
            string stage = CounterStage();
            if (action == "advance") return AdvanceCounter(stage, request, receipt);
            if (action == "tablet") return OpenCounterTablet(receipt);
            if (action != "buy") return "invalid_action";
            return BuyCounterOffer(store, request, receipt);
        }

        private string OpenShop(JObject receipt)
        {
            if (!CanOpenShop()) return "shutter_unavailable";
            StoreShutterButton.Instance.OnClick();
            var opened = PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN;
            receipt["phase"] = PlayerStore.Instance.storeState.ToString();
            if (opened)
            {
                FileCounterPapers(receipt);
                var rec = ReceptionView();
                receipt["reception"] = rec;
                receipt["reception_token"] = rec["token"];
                receipt["waiting"] = rec["waiting"];
            }
            return opened ? "opened" : "open_unconfirmed";
        }

        private string RingCounter(PlayerStore store, JObject request, JObject receipt)
        {
            string blocked = RingBlocker(store, (int)request["waiting"]);
            if (blocked != null)
            {
                var blockedRec = ReceptionView();
                receipt["reception"] = blockedRec;
                receipt["reception_token"] = blockedRec["token"];
                receipt["waiting"] = blockedRec["waiting"];
                if (visitId != null) receipt["visit"] = visitId;
                if (merchant != null) receipt["customer"] = merchant.displayName;
                if (blocked == "occupied" || blocked == "customer_departing")
                {
                    ObserveVisit();
                    DescribeHandoff(receipt);
                }
                return blocked;
            }
            var bell = UnityEngine.Object.FindObjectOfType<StoreBell>();
            if (bell == null) return "bell_unavailable";
            bell.RingBell();
            ObserveVisit();
            var after = ReceptionView();
            receipt["reception"] = after;
            receipt["reception_token"] = after["token"];
            receipt["waiting"] = after["waiting"];
            receipt["visit"] = visitId;
            receipt["customer"] = merchant?.displayName;
            receipt["stage"] = CounterStage();
            return visitId == null ? "ring_unconfirmed" : "called";
        }

        private string AdvanceCounter(string stage, JObject request, JObject receipt)
        {
            if (stage != "advance_required") return stage;
            if ((string)CounterView()["page"] != (string)request["page"]) return "page_changed";
            DialogUIManager.Instance.OnAdvancePressed();
            receipt["visit"] = visitId;
            receipt["reception_token"] = ReceptionView()["token"];
            return "advanced";
        }

        private string OpenCounterTablet(JObject receipt)
        {
            string stage=CounterStage(true);
            if (stage != "tablet_closed" || NegociationUIManager.Instance == null) return stage;
            if (NativeItemPanels.ActiveKey() is string panel)
            {
                var closedPanels = new JArray();
                foreach (var key in panel.Split(new[]{','}, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!toolOpenedPanels.Contains(key)) continue;
                    var p = NativeItemPanels.Current(key);
                    if (p?.Close == null) continue;
                    p.Close();
                    toolOpenedPanels.Remove(key);
                    closedPanels.Add(key);
                }
                if (closedPanels.Count > 0) receipt["closed_panels"] = closedPanels;
                panel = NativeItemPanels.ActiveKey();
                if (panel != null)
                {
                    receipt["panel"]=panel;
                    receipt["next_tool"]="item_panel";
                    receipt["after_close_next_tool"]="reopen_trade_tablet";
                    receipt["visit"]=visitId;
                    if (merchant != null) receipt["customer"]=merchant.displayName;
                    receipt["stage"]=CounterStage();
                    return "item_panel_open";
                }
            }
            NegociationUIManager.Instance.OpenUI();
            receipt["visit"]=visitId;
            receipt["tablet_open"]=NegociationUIManager.Instance.IsOpen;
            return (bool)receipt["tablet_open"] ? "tablet_requested" : "tablet_unavailable";
        }

        private string BuyCounterOffer(PlayerStore store, JObject request, JObject receipt)
        {
            var view = CounterView();
            if ((string)view["stage"] != "ready") return (string)view["stage"];
            if (view["offer_token"] == null || (string)request["offer_token"] != offerToken) return "offer_changed";
            long total = (long)view["offer"]["total"];
            receipt["reference_total"] = view["offer"]["reference_total"];
            receipt["quoted_total"] = view["offer"]["quoted_total"];
            receipt["quote"] = total;
            receipt["price_source"] = merchant.isOfferWholesale ? "wholesale_quote" : "reference_price";
            receipt["max_total"] = (long)request["max_total"];
            if (total < 0 || total > (long)request["max_total"]) return "over_limit";
            int before = store.playerCash;
            if (total > before) return "insufficient_cash";
            var shop = EmporiumEntry.Instance;
            var items = shop.GetAllNonOwnedItem();
            var ui = NegociationUIManager.Instance;
            var cleared = new JArray();
            if (!merchant.isOfferWholesale && ClearNonOrderBackTable(null, cleared) > 0)
                FlushChanges();
            if (merchant.isOfferWholesale)
                ui.OnWholesaleClick();
            else
            {
                // The native buy-all button operates only on the back counter.
                foreach (var item in items)
                {
                    if (item.parentInventory == shop.backInvinvElement) continue;
                    if (item.parentInventory != shop.frontInvinvElement || !item.MayRemove())
                    {
                        DescribeBlockedTable(receipt, false);
                        return "placement_blocked";
                    }
                    ModHelper.MoveItemToBackCounter(item);
                    if (item.parentInventory != shop.backInvinvElement)
                    {
                        DescribeBlockedTable(receipt, false);
                        return "placement_failed";
                    }
                }
                long stagedTotal = 0;
                foreach (var item in items) stagedTotal += item.GetNegociatedValue();
                var stagedItems = shop.GetAllNonOwnedItem();
                receipt["quote"] = stagedTotal;
                receipt["quoted_total"] = stagedTotal;
                receipt["price_source"] = "table_quote";
                if (stagedTotal != total || stagedItems.Count != items.Count || !items.TrueForAll(stagedItems.Contains) ||
                    !items.TrueForAll(item => item.parentInventory == shop.backInvinvElement) || CounterStage() != "ready")
                    return "offer_changed";
                if (store.playerCash < total) return "insufficient_cash";
                ui.OnBuyAllClick();
            }
            foreach (var item in items)
                if (GeneralHelper.IsItemOwned(item) && !IsHazardousWasteItem(item) &&
                    (item.parentInventory == shop.frontInvinvElement || item.parentInventory == shop.backInvinvElement))
                {
                    pendingPapers.Add(item);
                    papersDirty = true;
                }
            CloseTransactions();
            FileCounterPapers(receipt);
            if (cleared.Count > 0) receipt["cleared_items"] = cleared;
            foreach (var item in items) changed.Add(item);
            FlushChanges();
            receipt["cash_after"] = store.playerCash;
            receipt["paid"] = before - store.playerCash;
            var boughtRows = (JArray)view["offer"]["items"].DeepClone();
            for (int i = 0; i < items.Count && i < boughtRows.Count; i++)
                if (items[i]?.parentInventory != null && areas.TryGetValue(items[i].parentInventory, out var finalArea))
                    ((JObject)boughtRows[i])["actual_area"] = finalArea;
            receipt["items"] = boughtRows;
            receipt["visit"] = visitId;
            receipt["reception_token"] = ReceptionView()["token"];
            return (long)receipt["paid"] == total && items.TrueForAll(GeneralHelper.IsItemOwned) ? "purchased" : "purchase_unconfirmed";
        }

        private void CheckCounter()
        {
            if (Time.realtimeSinceStartup < nextCounterPoll) return;
            nextCounterPoll = Time.realtimeSinceStartup + 0.15f;
            counterMailbox.Process("counter", generation, slot, (request, receipt) =>
            {
                try { return ActAtCounter(request, receipt); }
                finally
                {
                    ScanKnownIdentities();
                    FlushChanges();
                    AttachReceiptIdentityChanges(receipt);
                    receipt["revision"] = sequence;
                    receipt["load_scans"] = loadScans;
                    nextView = 0;
                    RefreshDesk();
                }
            });
        }
    }
}
