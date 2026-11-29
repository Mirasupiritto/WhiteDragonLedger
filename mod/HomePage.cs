using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    internal sealed class HomePage
    {
        internal readonly JObject View = new JObject { ["location"] = HomeRoute.Location, ["actions"] = new JArray() };
        internal readonly Dictionary<string, GameInventory> Grids = new Dictionary<string, GameInventory>();
        private readonly Dictionary<string, Action> callbacks = new Dictionary<string, Action>();

        internal void Add(string id, string mode, string label, bool available, Action callback)
        {
            ((JArray)View["actions"]).Add(new JObject { ["id"] = id, ["mode"] = mode,
                ["label"] = label, ["available"] = available });
            if (available) callbacks.Add(mode + "/" + id, callback);
        }

        internal string Act(string mode, string id)
        {
            if (!callbacks.TryGetValue(mode + "/" + id, out var callback)) return "action_unavailable";
            callback();
            return mode == "leave" ? "leave_requested" : "action_submitted";
        }
    }
}
