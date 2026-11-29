using System.Linq;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine.UI;

namespace WhiteDragon.Ledger
{
    internal static class HomeHousing
    {
        internal static JObject Selected(WildNetworkFrame frame)
        {
            return new JObject { ["name"] = Visible(frame.infoTitle), ["price"] = Visible(frame.usePrice),
                ["progress"] = Visible(frame.infoSubtitle), ["description"] = Visible(frame.infoDescription),
                ["confirmation"] = Visible(frame.infoMessage), ["funds"] = Visible(frame.fundsValue) };
        }

        internal static JObject Document(CustomUIWindow window)
        {
            var lines = window.root.GetComponentsInChildren<TMP_Text>()
                .Where(t => t.isActiveAndEnabled).Select(t => t.text).ToArray();
            var mod = ModLoader.Mods.First(m => m.Manifest.ID == "ai.emporium");
            foreach (var dict in mod.Localization.Values)
            {
                foreach (var pair in dict)
                {
                    bool mortgage = pair.Key.StartsWith("ds1.mort.home.");
                    if (!(mortgage || pair.Key.StartsWith("ds1.deed.home.")) || !lines.Contains(pair.Value)) continue;
                    return new JObject { ["document"] = mortgage ? "mortgage" : "deed", ["text"] = pair.Value,
                        ["next_payment"] = null, ["payment_status"] = "not_displayed" };
                }
            }
            return null;
        }

        private static string Visible(TMP_Text text) => text != null && text.isActiveAndEnabled ? text.text : null;

        internal static bool NeedsPreview(string panel, string title, string id, bool ending,
            Button button, WildNetworkFrame network)
        {
            if (network != null) return button == network.useButton;
            if (panel == "ds_construction" || panel == "ds_night_plan") return true;
            if (panel != "ds_choices") return false;
            // Other options on these verified non-financial pages have their native behavior.
            if (ending) return id == "ds_choice_0" || !id.StartsWith("ds_choice_");
            if (new[] { "ds.ui.meal.available_title", "ds.ui.meal.empty_title", "ds.ui.home.leave_prompt" }
                .Any(key => HomeUI.Matches(title, key))) return false;
            // Choice IDs are reused by contracts, funding, and ordinary story pages.
            // Require the displayed offer again if its callback cannot be distinguished from a purchase.
            return true;
        }
    }
}
