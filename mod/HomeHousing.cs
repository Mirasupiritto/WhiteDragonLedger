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

        internal static string PreviewReason(string panel, string title, Button button, WildNetworkFrame network)
        {
            if (network != null) return button == network.useButton ? "housing_purchase" : null;
            if (panel == "ds_construction" || panel == "ds_night_plan") return "housing_plan";
            return panel == "ds_choices" ? HomePage.ChoicePreviewReason(title) : null;
        }
    }
}
