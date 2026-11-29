using System.Linq;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private string ReadOfferDescriptions(JObject request, JObject receipt)
        {
            var view = CounterView();
            var rows = view["offer"]?["items"] as JArray;
            if (rows == null || !JToken.DeepEquals(request["item_ids"], new JArray(rows.Select(r => (int)r["id"]))) ||
                (string)request["offer_token"] != (string)view["offer_token"]) return "offer_changed";
            var descriptions = new JObject();
            foreach (var row in rows)
            {
                int id = (int)row["id"];
                AddDescription(descriptions, id.ToString(), itemsById[id]);
            }
            receipt["descriptions"] = descriptions;
            return "observed";
        }

        private static JObject DescribeNightOffers(JObject view)
        {
            // Decorate the returned copy so an optional read preserves the purchase token.
            var detailed = (JObject)view.DeepClone();
            var offers = NightOffers().ToDictionary(item => item.GetUniqueID());
            foreach (JObject row in detailed["offers"])
                AddDescription(row, "description", offers[(int)row["item_id"]]);
            return detailed;
        }

        private static void AddDescription(JObject destination, string key, GameItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.shortDescription))
                destination[key] = item.shortDescription.Trim();
        }
    }
}
