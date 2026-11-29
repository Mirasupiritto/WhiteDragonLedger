using System.Linq;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    internal static class HomeRoute
    {
        internal const string Location = "ai_emporium_deepseek_home";
        internal static bool Loaded => ModLoader.Mods?.Any(m => m?.Manifest?.ID == "ai.emporium" &&
            m.IsEnabled && m.Instance != null && string.IsNullOrEmpty(m.LoadError)) == true;
        internal static bool Enabled => InventorySorting.HomeCompatEnabled && Loaded;

        internal static JObject Read()
        {
            var window = CustomUIManager.Instance?.GetWindow("ds_home_return_choice");
            bool open = window?.IsVisible == true;
            var tablet = NegociationUIManager.Instance;
            var frame = tablet?.IsOpen == true ? tablet.uiObject.GetComponent<NegotiationTabletFrame>() : null;
            bool pending = NegociationUIManager.IsTradeLocked() || BargainUIManager.Instance?.IsOpen == true ||
                (tablet?.IsOpen == true && (frame == null || frame.confirmRoot?.activeInHierarchy == true));
            var location = ModHelper.GetAfterhourLocation(Location);
            bool eligible = location != null && location.IsAvailable() && MapUIManager.Instance.Current?.Id != Location;
            var view = new JObject { ["available"] = open && !pending, ["eligible"] = eligible, ["menu_open"] = open,
                ["reason"] = pending ? "trade_pending" : open ? "route_choice" : eligible ? "return_to_check" : "home_unavailable" };
            if (open)
            {
                view["window_id"] = window.root.GetInstanceID();
                view["targets"] = new JArray(new[] { "home", "store", "cancel" }.Where(id =>
                    NativeButton.Enabled(window.Get("ds_return_" + id)?.button)));
            }
            return view;
        }

        internal static string Choose(string target, JObject receipt)
        {
            if (!Enabled) return Loaded ? "compat_disabled" : "mod_not_loaded";
            var view = Read();
            if ((string)view["reason"] == "trade_pending") return "trade_pending";
            if (!(view["targets"] is JArray targets) || !targets.Values<string>().Contains(target)) return "route_unavailable";
            CustomUIManager.Instance.GetWindow("ds_home_return_choice").Get("ds_return_" + target).button.onClick.Invoke();
            receipt["next_tool"] = target == "cancel" ? "explore" : "wait_for_scene";
            if (target == "home") { receipt["destination"] = Location; receipt["after_arrival"] = "home"; }
            return target == "cancel" ? "cancelled" : "return_requested";
        }

        internal static string Return(MapUIManager map, bool abandon, JObject receipt)
        {
            var view = Read();
            if ((string)view["reason"] == "trade_pending") return "trade_pending";
            if (!(bool)view["menu_open"])
            {
                var confirm = GenericConfirmationUIManager.Instance;
                if (confirm?.panel?.activeInHierarchy == true) return "confirmation_pending";
                int count = EmporiumEntry.Instance.afterhourInventory.childItems.Count;
                string warning = map.Current.GetLeaveWarning() ?? LocHelper.GetLocalizedMechanic("afterhour_items_lost_warning");
                map.Return();
                if (abandon && confirm?.panel?.activeInHierarchy == true &&
                    confirm.bodyTMP.text == warning && confirm.confirmButtonTMP.text == LocHelper.GetLocalizedMechanic("afterhour_confirm_leave"))
                {
                    receipt["abandoned_ground_count"] = count;
                    confirm.ConfirmButtonPressed();
                }
            }
            if ((bool)Read()["menu_open"])
            {
                receipt["next_tool"] = "explore";
                return "route_choice";
            }
            return "return_requested";
        }
    }
}
