using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using TMPro;

namespace WhiteDragon.Ledger
{
    internal static class ItemDetailsCustomerAlerts
    {
        internal static JObject Read(string name, out int windowId)
        {
            windowId = 0;
            var window = CustomUIManager.Instance?.GetWindow("item_details.customer_alert");
            if (window == null || !window.IsVisible || string.IsNullOrEmpty(name)) return null;
            var title = window.frame?.titleText;
            if (title == null || !title.isActiveAndEnabled) return null;
            var lines = window.ContentRoot.GetComponentsInChildren<TMP_Text>()
                .Where(label => label != title && label.isActiveAndEnabled && !string.IsNullOrWhiteSpace(label.text))
                .Select(label => label.text.Trim()).ToArray();
            // The first body label is the display name, optionally followed by a localized bounty.
            if (lines.Length == 0 || !(lines[0] == name || lines[0].StartsWith(name + " (", StringComparison.Ordinal)
                || lines[0].StartsWith(name + "（", StringComparison.Ordinal))) return null;
            windowId = window.root.GetInstanceID();
            return new JObject { ["source"]="item_details", ["title"]=System.Text.RegularExpressions.Regex.Replace(title.text, "<[^>]*>", "").Trim(),
                ["lines"]=new JArray(lines) };
        }
    }
}
