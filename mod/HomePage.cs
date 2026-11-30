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
