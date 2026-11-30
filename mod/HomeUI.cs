using System.Linq;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteDragon.Ledger
{
    internal static class HomeUI
    {
        internal static string Localized(string key)
        {
            var mod = ModLoader.Mods.First(m => m.Manifest.ID == "ai.emporium");
            var locale = UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale?.Identifier.Code ?? "en";
            foreach (string code in new[] { locale, locale.Split('-')[0], "en" })
                if (mod.Localization.TryGetValue(code, out var dict) &&
                    dict.TryGetValue(key, out var text)) return text;
            return null;
        }

        internal static bool Matches(string text, string key)
        {
            var mod = ModLoader.Mods.First(m => m.Manifest.ID == "ai.emporium");
            return mod.Localization.Values.Any(dict => dict.TryGetValue(key, out var value) && value == text);
        }

        internal static bool MatchesTemplate(string text, string key, bool appendNumber = false)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var mod = ModLoader.Mods.First(m => m.Manifest.ID == "ai.emporium");
            foreach (var dict in mod.Localization.Values)
            {
                if (!dict.TryGetValue(key, out var template)) continue;
                if (appendNumber) template += "{0}";
                var parts = template.Split(new[] { "{0}" }, System.StringSplitOptions.None);
                if (parts.Length == 2 && text.StartsWith(parts[0]) && text.EndsWith(parts[1]) &&
                    text.Length > parts[0].Length + parts[1].Length &&
                    int.TryParse(text.Substring(parts[0].Length, text.Length - parts[0].Length - parts[1].Length), out _)) return true;
            }
            return false;
        }

        internal static HomePage Read()
        {
            var page = new HomePage();
            page.View["meal"] = HomeMeal.Read();
            var window = new[] { "ds_chapter", "ds_choices", "ds_construction", "ds_story_ledger", "ds_night_plan" }
                .Select(id => CustomUIManager.Instance?.GetWindow(id)).Where(w => w?.IsVisible == true)
                .OrderByDescending(w => w.root.transform.GetSiblingIndex()).FirstOrDefault();
            if (window != null)
            {
                page.View["panel"] = window.id;
                page.View["window_id"] = window.root.GetInstanceID();
                string title = window.frame?.titleText?.text ?? "";
                page.View["title"] = title;
                var network = window.root.GetComponent<WildNetworkFrame>();
                // DeepSeekDialogueStyle reparents the text and buttons out of ContentRoot when the room opens.
                var plate = window.root.transform.Find("RoomDialoguePlate");
                var body = network != null ? window.root.transform : plate != null ? plate : window.ContentRoot;
                if (network != null) page.View["housing"] = HomeHousing.Selected(network);
                else if (window.id == "ds_chapter" && HomeHousing.Document(window) is JObject doc) page.View["housing"] = doc;
                page.View["text"] = new JArray(body.GetComponentsInChildren<TMP_Text>()
                    .Where(t => t.isActiveAndEnabled && !string.IsNullOrWhiteSpace(t.text)).Select(t => t.text));
                if (window.id == "ds_chapter")
                {
                    var speaker = plate?.Find("Speaker")?.GetComponent<TMP_Text>();
                    var dialogue = plate == null
                        ? body.GetComponentsInChildren<TMP_Text>().FirstOrDefault(t => t.isActiveAndEnabled &&
                            t.GetComponentInParent<Button>() == null && !string.IsNullOrWhiteSpace(t.text))
                        : plate.Find("Dialogue")?.GetComponent<TMP_Text>();
                    if (!string.IsNullOrWhiteSpace(dialogue?.text))
                        page.View["dialogue"] = new JObject { ["speaker"]=speaker?.text, ["text"]=dialogue.text };
                }
                var buttons = body.GetComponentsInChildren<Button>();
                bool choice = window.id == "ds_choices";
                page.View["story_branch"] = choice;
                page.View["ending_choice"] = choice && Matches(title, "ds.ui.ch1.respond_prompt");
                foreach (var button in buttons)
                {
                    if (button == window.frame?.closeButton) continue;
                    string id = button.name;
                    // Some custom prefabs place the native Button below the named builder element.
                    var parent = button.transform;
                    while (parent != null && parent != window.ContentRoot && !parent.name.StartsWith("button_"))
                        parent = parent.parent;
                    if (parent != null && parent.name.StartsWith("button_")) id = parent.name.Substring(7);
                    else if (button.name.StartsWith("Project_") || button.name.StartsWith("Category_")) id = button.name;
                    else id = "control:" + button.GetInstanceID();
                    string label = button.GetComponentsInChildren<TMP_Text>().FirstOrDefault(t => t.isActiveAndEnabled && !string.IsNullOrWhiteSpace(t.text))?.text;
                    if (string.IsNullOrWhiteSpace(label)) continue;
                    string reason = HomeHousing.PreviewReason(window.id, title, button, network);
                    if (reason != null) page.View["preview_reason"] = reason;
                    page.Add(id, reason != null ? "preview" : choice ? "choose" : "act", label, NativeButton.Enabled(button), button.onClick.Invoke);
                }
                var close = window.frame?.closeButton;
                if (window.closeOnEscape && NativeButton.Enabled(close))
                    page.Add("close_panel", "act", "關閉", true, close.onClick.Invoke);
                return page;
            }
            InventoryObserver.AddHomeStorage(page);
            if (!page.View.ContainsKey("storage")) HomeRoom.Read(page);
            return page;
        }
    }
}
