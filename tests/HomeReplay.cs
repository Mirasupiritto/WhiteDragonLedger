using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine.UI;

namespace WhiteDragon.Ledger
{
    public static partial class ModHelper
    {
        public static Dictionary<string,int> mealData = new Dictionary<string,int>();
        public static int GetModDataInt(string mod, string key, int fallback) =>
            mealData.TryGetValue(key, out var v) ? v : fallback;
        public static AfterhourLocation homeLocation;
        public static AfterhourLocation GetAfterhourLocation(string id) => homeLocation;
    }
    internal static class HomeUI
    {
        internal static string Localized(string key) => "今日已用餐";
        internal static bool Matches(string title, string key) => title == key;
        internal static bool MatchesTemplate(string title, string key, bool appendNumber = false) => title == key;
        internal static HomePage Read() => page;
        internal static HomePage page = new HomePage();
    }
    public class ReplayHomeRoot { public int GetInstanceID() => GetHashCode(); }
    public class ReplayHomeElement { public Button button = new Button(); }
    public class ReplayHomeWindow
    {
        public ReplayHomeRoot root = new ReplayHomeRoot();
        public bool IsVisible;
        public Dictionary<string, ReplayHomeElement> buttons = new Dictionary<string, ReplayHomeElement>();
        public ReplayHomeElement Get(string id) => buttons.TryGetValue(id, out var value) ? value : null;
    }
    public class CustomUIManager
    {
        public static CustomUIManager Instance = new CustomUIManager();
        public ReplayHomeWindow route;
        public ReplayHomeWindow GetWindow(string id) => id == "ds_home_return_choice" ? route : null;
    }
    public sealed partial class InventoryObserver
    {
        private void ReplayHomeRoute()
        {
            InventorySorting.Configure(ModId);
            ModHelper.sortConfig.homeEntry.Value = true;
            Expect(!HomeRoute.Enabled, "AC1 absent optional mod");
            var mod = new LoadedMod { IsEnabled = true, Manifest = new ModManifest { ID = "ai.emporium" } };
            ModLoader.Mods.Add(mod);
            Expect(HomeRoute.Enabled && !(bool)HomeRoute.Read()["eligible"], "AC1 unavailable home");
            var request = JourneyRequest("explore");
            var receipt = new JObject();
            bool open = NegociationUIManager.Instance.IsOpen;
            NegociationUIManager.Instance.IsOpen = true;
            BargainUIManager.Instance.IsOpen = true;
            ActOnJourney(request, receipt);
            request["action"] = "return";
            request["view_token"] = receipt["view_token"];
            Expect(ActOnJourney(request, receipt) == "trade_pending", "AC1 pending negotiation prevents return");
            BargainUIManager.Instance.IsOpen = false;
            NegociationUIManager.Instance.IsOpen = false;
            bool pressed = false;
            var window = CustomUIManager.Instance.route = new ReplayHomeWindow { IsVisible = true };
            window.buttons["ds_return_home"] = new ReplayHomeElement();
            window.IsVisible = false;
            MapUIManager.Instance.onReturn = () => window.IsVisible = true;
            request = JourneyRequest("explore");
            ActOnJourney(request, receipt);
            request["action"] = "return";
            request["view_token"] = receipt["view_token"];
            Expect(ActOnJourney(request, receipt) == "route_choice" && (bool)receipt["view"]["home_route"]["available"],
                "AC1 native Return opens destination choice");
            MapUIManager.Instance.onReturn = null;
            window.buttons["ds_return_home"].button.onClick = () => pressed = true;
            request = JourneyRequest("explore");
            ActOnJourney(request, receipt);
            request["view_token"] = receipt["view_token"];
            request["action"] = "route";
            request["target"] = "home";
            Expect(ActOnJourney(request, receipt) == "return_requested" && pressed &&
                (string)receipt["destination"] == HomeRoute.Location, "AC1 chooses visible home button");
            CustomUIManager.Instance.route = null;
            var map = MapUIManager.Instance;
            var origin = map.Current;
            map.Current = AfterhourLocation.Get(HomeRoute.Location);
            CanObserveStore();
            foreach (var mode in new[] { "go", "act", "choose", "leave" })
            {
                bool clicked = false;
                HomeUI.page = new HomePage();
                HomeUI.page.Add(mode, mode, "visible", true, () => clicked = true);
                var read = JourneyRequest("home");
                Expect(ActOnJourney(read, receipt) == "observed", "AC2 read " + mode);
                if (mode == "act") HomeUI.page.HoverHint = "桌上的便条";
                read["action"] = mode;
                read["target"] = mode;
                read["view_token"] = receipt["view_token"];
                Expect(ActOnJourney(read, receipt) == (mode == "leave" ? "leave_requested" : "action_submitted") &&
                    clicked, "AC2 dispatch " + mode);
                Expect(ActOnJourney(read, receipt) == "view_changed", "AC2 consumed token");
            }
            foreach (var title in new[] { "DeepSeek", "ds.ui.repair.e6e4b718b3af", "ds.ui.repair.8e8ab3f83475" })
            {
                bool chosen = false;
                HomeUI.page = new HomePage();
                string mode = HomePage.ChoicePreviewReason(title) == null ? "choose" : "preview";
                HomeUI.page.Add("0", mode, title, true, () => chosen = true);
                var story = JourneyRequest("home");
                ActOnJourney(story, receipt);
                story["action"] = "choose";
                story["target"] = "0";
                story["view_token"] = receipt["view_token"];
                Expect(ActOnJourney(story, receipt) == "action_submitted" && chosen, "AE2 ordinary choices: " + title);
            }
            foreach (var title in new[] { "ds.ui.fund.title", "ds.ui.ch1.respond_prompt", "ds.ui.repair.aa69b5ec7e78", "ds.ui.repair.3c0efd74c68c", "unknown" })
                Expect(HomePage.ChoicePreviewReason(title) != null, "AE2 guarded choices: " + title);
            int payments = 0;
            HomeUI.page = new HomePage();
            HomeUI.page.Add("offer", "preview", "250", true, () => payments++);
            var quote = JourneyRequest("home");
            ActOnJourney(quote, receipt);
            quote["action"] = "confirm";
            quote["target"] = "offer";
            quote["view_token"] = receipt["view_token"];
            Expect(ActOnJourney(quote, receipt) == "preview_required" && payments == 0, "AC4 no direct confirmation");
            quote["action"] = "read"; quote.Remove("view_token"); ActOnJourney(quote, receipt);
            quote["action"] = "preview"; quote["view_token"] = receipt["view_token"];
            Expect(ActOnJourney(quote, receipt) == "previewed" && payments == 0, "AC4 preview is read only");
            quote["action"] = "confirm";
            Expect(ActOnJourney(quote, receipt) == "preview_required" && (string)receipt["reason"] == "use_view_token_from_preview" && payments == 0,
                "AE2 read token cannot confirm a preview");
            quote["action"] = "read"; quote.Remove("view_token"); ActOnJourney(quote, receipt);
            quote["action"] = "preview"; quote["view_token"] = receipt["view_token"]; ActOnJourney(quote, receipt);
            quote["action"] = "confirm"; quote["view_token"] = receipt["view_token"];
            HomeUI.page.View["title"] = "changed";
            Expect(ActOnJourney(quote, receipt) == "view_changed" && payments == 0, "AC4 changed terms");
            quote["action"] = "read"; quote.Remove("view_token"); ActOnJourney(quote, receipt);
            quote["action"] = "preview"; quote["view_token"] = receipt["view_token"]; ActOnJourney(quote, receipt);
            quote["action"] = "confirm"; quote["view_token"] = receipt["view_token"];
            Expect(ActOnJourney(quote, receipt) == "action_submitted" && payments == 1, "AC4 confirm same offer once");
            Expect(!(bool)HomeMeal.Read()["table_eaten_today"], "AC3 before table meal");
            ModHelper.mealData["ds1_build_home_meal_eaten_day"] = StoreStation.Instance.dayCounter;
            ModHelper.mealData["ds1_meal_next_buff_day"] = StoreStation.Instance.dayCounter + 1;
            Expect((bool)HomeMeal.Read()["table_eaten_today"] && (bool)HomeMeal.Read()["next_day_buff"] &&
                !(bool)HomeMeal.Read()["packed_eaten_today"], "AC3 table serving records tomorrow separately from packed food");
            ModHelper.mealData["ds1_meal_packed_day"] = StoreStation.Instance.dayCounter;
            Expect((bool)HomeMeal.Read()["packed_eaten_today"], "AC3 second packed meal reports native daily limit");
            var from = new GameGridInventory(4,4);
            var to = new GameGridInventory(4,4);
            HomeUI.page = new HomePage();
            HomeUI.page.Grids.Add("home:1/grid", from);
            HomeUI.page.Grids.Add("home:2/grid", to);
            var stock = Item(9807, "test_stock", 5);
            stock.To(from);
            var move = JourneyRequest("home");
            ActOnJourney(move, receipt);
            move["action"] = "move_storage";
            move["source"] = "home:1/grid";
            move["target"] = "home:2/grid";
            move["item_ids"] = new JArray(stock.GetUniqueID());
            move["view_token"] = receipt["view_token"];
            Expect(ActOnJourney(move, receipt) == "moved" && stock.parentInventory == to, "AC3 observed grid transfer");
            stock.To(null);
            ModHelper.mealData.Clear();
            map.Current = origin;
            CanObserveStore();
            NegociationUIManager.Instance.IsOpen = open;
            ModLoader.Mods.Remove(mod);
            ModHelper.sortConfig.homeEntry.Value = false;
            System.Console.WriteLine("AI Emporium home replay passed: optional mod, route, room actions, meal, storage and price confirmation.");
        }
    }
}
