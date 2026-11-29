using System.Linq;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        internal static void AddHomeStorage(HomePage page)
        {
            var windows = WindowsHandler.current?.visibleWindows;
            if (windows == null) return;
            // The unified shelf borrows its real storage grids into a native machinery window.
            var shelf = windows.LastOrDefault(w => w.IsVisible() && HomeUI.MatchesTemplate(w.titleString, "ds.ui.storage.tier_title"));
            if (shelf == null) return;
            page.View["storage"] = new JObject();
            foreach (var window in windows.Where(w => w.IsVisible() && !w.isLocked &&
                (w == shelf || w == EmporiumEntry.Instance.invWindow || w.parentItems.Any(i =>
                    i.contentWindow == w && GeneralHelper.IsItemOwned(i) && !GeneralHelper.IsItemLocked(i)))))
            {
                string owner = "home:" + window.handler.GetInstanceID();
                var grids = new JArray();
                WalkVisible(window.childElement, "grid", null, null, (element, path, role, label) =>
                {
                    if (element is MachineryTabs tabs && window == shelf)
                    {
                        for (int i = 0; i < tabs.count; i++)
                        {
                            int index = i;
                            page.Add("storage_tab:" + index, "act", tabs.GetCaption(index), true, () => tabs.Select(index, true));
                        }
                    }
                    if (!(element is GameGridInventory grid)) return;
                    string area = owner + "/" + path;
                    page.Grids.Add(area, grid);
                    grids.Add(new JObject { ["area"] = area, ["label"] = label, ["capacity"] = InventoryCapacity(grid),
                        ["items"] = new JArray(grid.childItems.Where(i => GeneralHelper.IsItemOwned(i) && !GeneralHelper.IsDisplayOnly(i))
                        .Select(i => new JObject { ["id"] = i.GetUniqueID(), ["kind"] = i.identifier,
                            ["name"] = i.GetDisplayName(true), ["quantity"] = i.unitCount })) });
                });
                page.View["storage"][owner] = new JObject { ["owner_id"] = owner, ["title"] = window.titleString, ["grids"] = grids };
            }
            page.Add("close_storage", "act", shelf.titleString, true, () => { shelf.closeCallback?.Invoke(); if (shelf.IsVisible()) shelf.Hide(); });
        }
    }
}
