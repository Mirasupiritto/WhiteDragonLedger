using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private readonly CommandMailbox journeyMailbox = new CommandMailbox();
        private JObject journeyView;
        private string journeyToken;
        private float nextJourneyPoll;

        private string RefreshNightOffer(JObject receipt, string status)
        {
            journeyView = NightShopView();
            journeyToken = Guid.NewGuid().ToString("N");
            receipt["view_token"] = journeyToken;
            receipt["view"] = journeyView.DeepClone();
            return status;
        }

        private bool CheckJourney()
        {
            if (sceneSession == null || Time.realtimeSinceStartup < nextJourneyPoll) return false;
            nextJourneyPoll = Time.realtimeSinceStartup + .15f;
            return journeyMailbox.Process("journey", sceneSession, PlayerStore.HasInstance ? PlayerStore.Instance.saveSlotId : slot, ActOnJourney);
        }

        private string ActOnJourney(JObject request, JObject receipt)
        {
            if ((long)request["expires_ms"] < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return "expired";
            receipt["session"] = sceneSession;
            receipt["revision"] = sceneRevision;
            if (IsSetupScene(sceneStatus)) receipt["slot"] = JValue.CreateNull();
            if ((string)request["generation"] != sceneSession || (int)request["revision"] != sceneRevision) return "scene_changed";
            string tool = (string)request["tool"];
            string action = (string)request["action"];
            if (tool == "feedback_box" && action == "read" && sceneStatus == "ready" && currentLocation == ShopScene)
                return ReadFeedbackBox((bool?)request["full"] == true, receipt);
            bool choosing = tool == "specializations" && sceneStatus == SpecializationPicker && NewGameSpecializationUI.IsOpen;
            bool perks = tool == "starting_perks" && sceneStatus == PerkPicker && NewGamePerksUI.IsOpen;
            bool difficulty = tool == "starting_difficulty" && sceneStatus == DifficultyPicker && NewGameDifficultyUI.IsOpen;
            var unavailable = ResolveJourneyView(tool, request, receipt, choosing, perks, difficulty, out var view, out var card, out var night);
            if (unavailable != null) return unavailable;

            if (action == "read")
            {
                string status = ReadJourney(view, request, receipt);
                if (tool != "night_shop" || (bool?)request["include_descriptions"] != true) return status;
                receipt["view"] = DescribeNightOffers(view);
                return "observed";
            }
            if (journeyToken == null || (string)request["view_token"] != journeyToken || !JToken.DeepEquals(view, journeyView))
            {
                if (tool == "home")
                {
                    bool samePage = JToken.DeepEquals(view, journeyView);
                    journeyToken = null;
                    homeQuoteToken = null;
                    if (action == "confirm" && samePage) return RequireHomePreview(receipt);
                }
                if (tool != "night_shop") return "view_changed";
                return RefreshNightOffer(receipt, "offer_changed");
            }
            journeyToken = null;
            if (difficulty) return StartingDifficulty.Select(action, (string)request["difficulty_id"], receipt);
            if (perks)
                return ActOnStartingPerks(action, view, request, receipt);
            if (choosing) return Specializations.Choose(action, (string)request["scenario_id"], receipt);
            if (Interactable.isPaused || Time.timeScale <= 0f) return "paused";
            if (tool == "home") return ActAtHome(action, request, receipt);
            if (tool == "night_shop")
                return ActOnNightShop(action, request, receipt);
            if (card != null)
                return ActOnScratchCard(card, action, view, request, receipt);
            if (night != null)
                return ExploreLocation(night, request, receipt);
            if (tool == "travel_menu")
                return ActOnTravelMenu(action, request, receipt);
            return ActInShop(action, view, request, receipt);
        }

        private string ResolveJourneyView(string tool, JObject request, JObject receipt, bool choosing, bool perks, bool difficulty,
            out JObject view, out GameItem card, out NightInventory night)
        {
            view = null;
            card = null;
            night = null;
            if (tool == "scratch_card" && sceneStatus == "ready" && currentLocation == ShopScene)
            {
                if (!itemsById.TryGetValue((int)request["item_id"], out card) ||
                    card.GetUniqueID() != (int)request["save_id"] || !card.IsTag("SCRATCHER_TAG") ||
                    card.parentInventory != EmporiumEntry.Instance.invElement || !GeneralHelper.IsItemOwned(card))
                    return "card_unavailable";
                if (ScratcherUIManager.Instance == null) return "panel_unavailable";
                view = ScratchCard.View(card, (int)request["item_id"]);
            }
            else if (tool == "home")
            {
                if (!HomeRoute.Loaded) return "mod_not_loaded";
                if (!HomeRoute.Enabled) return "compat_disabled";
                if (sceneStatus != "ready" || MapUIManager.Instance?.Current?.Id != HomeRoute.Location) return "not_at_home";
                var page = HomeUI.Read();
                view = page.View;
                if ((string)request["action"] == "read" && page.HoverHint != null)
                    receipt["hover_hint"] = page.HoverHint;
            }
            else if (difficulty)
            {
                if (!StartingDifficulty.Supported) return "unsupported_layout";
                view = StartingDifficulty.View();
            }
            else if (perks)
            {
                if (!StartingPerks.Supported) return "unsupported_layout";
                view = StartingPerks.View();
            }
            else if (choosing)
                view = Specializations.View();
            else if (tool == "shop_activity" && sceneStatus == "ready" && currentLocation == ShopScene)
                view = ShopActivityView();
            else if (tool == "travel_menu" && sceneStatus == Picker && TransitUI.IsOpen)
            {
                TransitCardView first = null;
                view = TravelOptions.Read(ref first, null);
                if ((string)view["status"] != "visible") return "unsupported_layout";
            }
            else if (tool == "night_shop" && sceneStatus == "ready" && MapUIManager.Instance.Current?.Id == currentLocation &&
                MapUIManager.Instance.Current.ShowsStoreCounters)
                view = NightShopView();
            else if (tool == "explore" && sceneStatus == "ready" && MapUIManager.Instance.Current?.Id == currentLocation)
            {
                night = new NightInventory();
                view = night.View;
            }
            else return "unavailable_in_scene";
            return null;
        }

        private string ReadJourney(JObject view, JObject request, JObject receipt)
        {
            // Each observation authorizes at most one action, even if the native UI changes asynchronously.
            if (journeyToken == null || !JToken.DeepEquals(view, journeyView)) journeyToken = Guid.NewGuid().ToString("N");
            journeyView = (JObject)view.DeepClone();
            receipt["view_token"] = journeyToken;
            if ((string)request["view_token"] == journeyToken) return "unchanged";
            receipt["view"] = view.DeepClone();
            return "observed";
        }

        private string homeQuoteTarget, homeQuoteToken;

        private static string RequireHomePreview(JObject receipt)
        {
            receipt["reason"] = "use_view_token_from_preview";
            receipt["next_action"] = "preview";
            return "preview_required";
        }

        private string ActAtHome(string action, JObject request, JObject receipt)
        {
            var page = HomeUI.Read();
            if (!JToken.DeepEquals(page.View, journeyView)) return "view_changed";
            string target = (string)request["target"];
            if (action == "preview")
            {
                var quote = page.Quote(target);
                if (quote == null) return "action_unavailable";
                homeQuoteTarget = target;
                homeQuoteToken = journeyToken = Guid.NewGuid().ToString("N");
                receipt["view_token"] = journeyToken;
                receipt["preview"] = quote;
                return "previewed";
            }
            if (action == "confirm" && (homeQuoteTarget != target || homeQuoteToken != (string)request["view_token"]))
                return RequireHomePreview(receipt);
            homeQuoteToken = homeQuoteTarget = null;
            if (action == "move_storage") return MoveHomeStorage(page, request, receipt);
            string result = page.Act(action, action == "leave" ? "leave" : (string)request["target"]);
            var meal = HomeMeal.Read();
            if (!JToken.DeepEquals(meal, page.View["meal"])) receipt["meal"] = meal;
            receipt["next_tool"] = MapUIManager.Instance.IsInTransit ? "wait_for_scene" : "home";
            return result;
        }

        private string ActOnStartingPerks(string action, JObject view, JObject request, JObject receipt)
        {
            string status = StartingPerks.Act(action, (string)request["perk_id"], view, receipt);
            if (NewGamePerksUI.IsOpen)
            {
                journeyView = StartingPerks.View();
                journeyToken = Guid.NewGuid().ToString("N");
                receipt["view_token"] = journeyToken;
                receipt["state"] = journeyView["state"].DeepClone();
            }
            return status;
        }

        private string ActOnNightShop(string action, JObject request, JObject receipt)
        {
            return RefreshNightOffer(receipt, action == "buy" ? BuyNightOffer(request, receipt) : "unknown_action");
        }

        private string ActOnScratchCard(GameItem card, string action, JObject view, JObject request, JObject receipt)
        {
            string result = ScratchCard.Act(card, action, (int?)request["position"], view, receipt);
            if (result == "opened" || result == "already_open" || result == "revealed" || result == "closed" || result == "already_closed")
            {
                journeyView = ScratchCard.View(card, (int)request["item_id"]);
                journeyToken = Guid.NewGuid().ToString("N");
                receipt["view_token"] = journeyToken;
            }
            return result;
        }

        private string ExploreLocation(NightInventory night, JObject request, JObject receipt)
        {
            string result = ActOutside(night, request, receipt);
            var map = MapUIManager.Instance;
            if (result != "return_requested" && sceneStatus == "ready" && !map.IsInTransit && map.Current?.Id == currentLocation)
            {
                journeyView = new NightInventory().View;
                journeyToken = Guid.NewGuid().ToString("N");
                receipt["view_token"] = journeyToken;
                receipt["view"] = journeyView.DeepClone();
            }
            return result;
        }

        private string ActOnTravelMenu(string action, JObject request, JObject receipt)
        {
            string result = TravelOptions.Act(action, (string)request["location_id"], receipt);
            if (result == "departure_requested" && sceneStatus == Picker && MapUIManager.Instance.IsInTransit)
                StartTravel((string)receipt["destination"]);
            else if ((result == "selection_submitted" || result == "page_requested") && sceneStatus == Picker && TransitUI.IsOpen)
            {
                var updated = TravelOptions.Read(ref firstTravelCard, travelOptions);
                if ((string)updated["status"] == "visible")
                {
                    if (updated != travelOptions)
                    {
                        travelOptions = updated;
                        PublishScene(Picker);
                        receipt["revision"] = sceneRevision;
                    }
                    journeyView = updated;
                    journeyToken = Guid.NewGuid().ToString("N");
                    receipt["view_token"] = journeyToken;
                    receipt["view"] = journeyView.DeepClone();
                }
            }
            return result;
        }

    }
}
