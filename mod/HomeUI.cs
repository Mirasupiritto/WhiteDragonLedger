using System.Linq;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteDragon.Ledger
{
    internal static class HomeUI
    {
        internal static bool Matches(string text, string key)
        {
            var mod = ModLoader.Mods.First(m => m.Manifest.ID == "ai.emporium");
            return mod.Localization.Values.Any(dict => dict.TryGetValue(key, out var value) && value == text);
        }

        internal static HomePage Read()
        {
            var page = new HomePage();
            var window = new[] { "ds_chapter", "ds_choices", "ds_construction", "ds_story_ledger", "ds_night_plan" }
                .Select(id => CustomUIManager.Instance?.GetWindow(id)).Where(w => w?.IsVisible == true)
                .OrderByDescending(w => w.root.transform.GetSiblingIndex()).FirstOrDefault();
            if (window != null)
            {
                page.View["panel"] = window.id;
                page.View["window_id"] = window.root.GetInstanceID();
                string title = window.frame?.titleText?.text ?? "";
                page.View["title"] = title;
                page.View["text"] = new JArray(window.ContentRoot.GetComponentsInChildren<TMP_Text>()
                    .Where(t => t.isActiveAndEnabled && !string.IsNullOrWhiteSpace(t.text)).Select(t => t.text));
                var buttons = window.ContentRoot.GetComponentsInChildren<Button>();
                bool choice = window.id == "ds_choices";
                page.View["story_branch"] = choice;
                page.View["ending_choice"] = choice && Matches(title, "ds.ui.ch1.respond_prompt");
                foreach (var button in buttons)
                {
                    string id = button.name;
                    // Some custom prefabs place the native Button below the named builder element.
                    var parent = button.transform;
                    while (parent != null && parent != window.ContentRoot && !parent.name.StartsWith("button_"))
                        parent = parent.parent;
                    if (parent != null && parent.name.StartsWith("button_")) id = parent.name.Substring(7);
                    else id = "control:" + button.GetInstanceID();
                    string label = button.GetComponentInChildren<TMP_Text>()?.text;
                    if (!string.IsNullOrWhiteSpace(label))
                        page.Add(id, choice ? "choose" : "act", label, NativeButton.Enabled(button), button.onClick.Invoke);
                }
                return page;
            }
            HomeRoom.Read(page);
            return page;
        }
    }
}
