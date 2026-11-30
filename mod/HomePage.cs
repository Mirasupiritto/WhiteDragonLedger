using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    internal sealed class HomePage
    {
        internal string HoverHint;
        internal readonly JObject View = new JObject { ["location"] = HomeRoute.Location, ["actions"] = new JArray() };
        internal readonly Dictionary<string, GameInventory> Grids = new Dictionary<string, GameInventory>();
        private readonly Dictionary<string, Action> callbacks = new Dictionary<string, Action>();

        internal void Add(string id, string mode, string label, bool available, Action callback)
        {
            ((JArray)View["actions"]).Add(new JObject { ["id"] = id, ["mode"] = mode,
                ["label"] = label, ["available"] = available });
            if (available) callbacks.Add(mode + "/" + id, callback);
        }

        internal static string ChoicePreviewReason(string title)
        {
            if (HomeUI.Matches(title, "ds.ui.ch1.respond_prompt")) return "ending_choice";
            if (HomeUI.MatchesTemplate(title, "ds.ui.fund.title")) return "household_funds";
            if (HomeUI.MatchesTemplate(title, "ds.ui.repair.3c0efd74c68c", true)) return "housing_upgrade";
            if (HomeUI.Matches(title, "ds.ui.repair.aa69b5ec7e78") ||
                HomeUI.Matches(title, "ds.ui.choice.annex_offer_prompt")) return "housing_terms";
            if (title == "DeepSeek") return null;
            foreach (var key in new[] { "ds.ui.ch1.box_title", "ds.ui.home.leave_prompt",
                "ds.ui.meal.available_title", "ds.ui.meal.empty_title", "ds.ui.repair.8e8ab3f83475",
                "ds.ui.repair.e6e4b718b3af", "ds.ui.repair.1050e4b619d5", "ds.ui.choice.delivery_prompt" })
                if (HomeUI.Matches(title, key)) return null;
            return "unrecognized_choice_page";
        }

        internal JObject Quote(string id)
        {
            if (!callbacks.ContainsKey("preview/" + id)) return null;
            foreach (JObject row in (JArray)View["actions"])
                if ((string)row["mode"] == "preview" && (string)row["id"] == id)
                    return new JObject { ["target"] = id, ["label"] = row["label"], ["title"] = View["title"],
                        ["housing"] = View["housing"], ["visible_terms"] = View["text"] };
            return null;
        }

        internal string Act(string mode, string id)
        {
            if (mode == "preview" || !callbacks.TryGetValue((mode == "confirm" ? "preview" : mode) + "/" + id, out var callback)) return "action_unavailable";
            callback();
            return mode == "leave" ? "leave_requested" : "action_submitted";
        }
    }
}
