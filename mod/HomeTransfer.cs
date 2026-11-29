using System.Linq;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private string MoveHomeStorage(HomePage page, JObject request, JObject receipt)
        {
            if (!page.Grids.TryGetValue((string)request["source"], out var origin) ||
                !page.Grids.TryGetValue((string)request["target"], out var target) || origin == target)
                return "slot_unavailable";
            if (origin.IsRemoveLocked() || target.IsInsertLocked() || PlayerStore.Instance.lockAllInventoryFlag != 0)
                return "transfer_blocked";
            var rows = new JArray();
            receipt["items"] = rows;
            foreach (int id in request["item_ids"].Values<int>())
            {
                var item = origin.childItems.FirstOrDefault(i => i.GetUniqueID() == id);
                var row = new JObject { ["item_id"] = id };
                rows.Add(row);
                string result;
                if (item == null || !GeneralHelper.IsItemOwned(item) || GeneralHelper.IsDisplayOnly(item) ||
                    GeneralHelper.IsItemLocked(item) || !item.MayRemove() || !GraphUtils.CanAccept(target, item))
                    result = "transfer_blocked";
                else result = TransferAndMeasure(item, origin, target, row, false);
                row["status"] = result;
                if (result != "moved") return result;
            }
            return "moved";
        }
    }
}
