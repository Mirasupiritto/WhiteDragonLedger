using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine.UI;

namespace WhiteDragon.Ledger
{
    public static partial class ModHelper
    {
        public static AfterhourLocation homeLocation;
        public static AfterhourLocation GetAfterhourLocation(string id) => homeLocation;
    }
    internal static class HomeUI
    {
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
                read["action"] = mode;
                read["target"] = mode;
                read["view_token"] = receipt["view_token"];
                Expect(ActOnJourney(read, receipt) == (mode == "leave" ? "leave_requested" : "action_submitted") &&
                    clicked, "AC2 dispatch " + mode);
                Expect(ActOnJourney(read, receipt) == "view_changed", "AC2 consumed token");
            }
            map.Current = origin;
            CanObserveStore();
            NegociationUIManager.Instance.IsOpen = open;
            ModLoader.Mods.Remove(mod);
            ModHelper.sortConfig.homeEntry.Value = false;
        }
    }
}
