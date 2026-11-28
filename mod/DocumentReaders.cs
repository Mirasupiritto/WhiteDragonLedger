using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    internal static class PaperBooks
    {
        internal static IEnumerable<PaperUI> Visible()
        {
            return UnityEngine.Object.FindObjectsOfType<PaperUIPanel>(false).Select(p => p.owner)
                .Concat(PaperBookRegistry.All.Select(entry => entry.open))
                .Where(p => p != null && p.IsVisible && p.Root != null).Distinct();
        }

        internal static void AddPageControl(ItemPanelView view, PaperUI paper)
        {
            view.Close = paper.Close;
            view.Controls["page"] = new JObject { ["type"]="choice", ["enabled"]=paper.PageCount > 0,
                ["value"]=paper.CurrentPage, ["choices"]=new JArray(paper.Data.pages.Select(p => p.name)) };
            if (paper.PageCount > 0) view.Actions["page"] = value => {
                if (value?.Type != JTokenType.Integer || (long)value < 0 || (long)value >= paper.PageCount)
                    return "invalid_choice";
                paper.FlipTo((int)value);
                return "applied";
            };
        }
    }

    public sealed partial class InventoryObserver
    {
        // Indices passed to MultiPageUIManager.OpenUI by the original item factories.
        private static readonly Dictionary<string, int> GuideBooks = new Dictionary<string, int> {
            ["fuel_guide"] = 0,
            ["water_guide"] = 1,
            ["hydroponic_guide"] = 2,
            ["chemistry_guide"] = 3,
            ["ribwich_guide"] = 4,
            ["ingot_book"] = 5,
            ["hand_guide"] = 6,
            ["wine_book"] = 7,
        };

        private static bool TryPaperPanel(string kind, out GameObject panel)
        {
            var paper = PaperUIManager.Instance;
            switch (kind)
            {
                case "mentor_contract": panel = paper?.contractPanel; return true;
                case "deed": panel = paper?.deedPanel; return true;
                case "lottery_info": panel = paper?.lotteryInfo; return true;
                case "cigarette_guide": panel = paper?.cigaretteGuidePanel; return true;
                case "stamp_guide": panel = paper?.foodStampGuidePanel; return true;
                case "injector_guide": panel = paper?.injectorGuidePanel; return true;
                case "cigarette_color": panel = paper?.cigaretteColorPanel; return true;
                case "aug_id_guide": panel = paper?.augIdGuide; return true;
                case "wanted_paper": panel = paper?.wantedPanel; return true;
                case "joe_card": panel = paper?.JoeWildBusinessCard; return true;
                case "card_brewer": panel = paper?.cardBrewer; return true;
                case "card_mining": panel = paper?.cardMining; return true;
                case "card_pharma": panel = paper?.cardPharma; return true;
                case "card_chem": panel = paper?.cardChem; return true;
                case "card_rev": panel = paper?.cardRev; return true;
                case "sec_card": panel = paper?.secCardPanel; return true;
                case "codebook": panel = paper?.codeBookPanel; return true;
                case "logo_checker": panel = RepublicLogoUIManager.Instance?.panel; return true;
                default: panel = null; return false;
            }
        }

        private static void ReadPageLines(GameObject root, JArray lines)
        {
            foreach (var label in root.GetComponents<TextMeshProUGUI>())
            {
                if (!label.enabled) continue;
                string text = ReadLocalizedLabel(label);
                if (text.Length > 0) lines.Add(text);
            }
            foreach (Transform child in root.transform)
                if (child.gameObject.activeSelf) ReadPageLines(child.gameObject, lines);
        }

        private static JObject Page(GameObject root, int number)
        {
            var lines = new JArray();
            ReadPageLines(root, lines);
            var page = new JObject { ["page"] = number };
            if (lines.Count > 0) page["lines"] = lines;
            else page["reason"] = "image_only_guide";
            return page;
        }

        private static JObject PagedDocument(GameItem item, JArray pages, string source)
        {
            bool readable = pages.Any(p => p["lines"] != null);
            var document = new JObject { ["title"] = item.GetDisplayName(true), ["source"] = source,
                ["readable"] = readable, ["page_count"] = pages.Count, ["pages"] = pages };
            if (!readable) document["reason"] = pages.Count > 0 ? "image_only_guide" : "missing_pages";
            return document;
        }

        private static JObject ReadItemText(GameItem item)
        {
            var document = new JObject { ["title"] = item.GetDisplayName(true), ["source"] = "item_description" };
            if (!string.IsNullOrWhiteSpace(item.shortDescription)) document["description"] = item.shortDescription;
            if (!string.IsNullOrWhiteSpace(item.longDescription)) document["body"] = item.longDescription;
            if (!string.IsNullOrWhiteSpace(item.flavorText)) document["flavor_text"] = item.flavorText;
            bool readable = document.Count > 2;
            document["readable"] = readable;
            if (!readable) document["reason"] = "no_document_text";
            return document;
        }

        private static JObject ReadGuideOrBook(GameItem item, out string reason)
        {
            reason = null;
            string bookId = item.IsTag(BookHelper.BOOK_ID) ? item.GetTagReadonly(BookHelper.BOOK_ID)?.GetString() : null;
            bool paperPage = TryPaperPanel(item.identifier, out var panel);
            if (GuideBooks.TryGetValue(item.identifier ?? "", out int index) || bookId == StoreBookData.INGOT_BOOK ||
                paperPage)
            {
                if (!item.MayActivateSlotItem() || !item.CanActivateSlotItem())
                {
                    reason = "document_locked";
                    return null;
                }
                if (paperPage && panel == null) { reason = "reader_unavailable"; return null; }
                if (paperPage) return PagedDocument(item, new JArray(Page(panel, 1)), "paper_panel");
                var books = MultiPageUIManager.Instance?.books;
                if (bookId == StoreBookData.INGOT_BOOK) index = GuideBooks["ingot_book"];
                if (books == null || index >= books.Count || books[index] == null)
                {
                    reason = "reader_unavailable";
                    return null;
                }
                var pages = new JArray();
                foreach (Transform page in books[index].transform)
                    pages.Add(Page(page.gameObject, pages.Count + 1));
                return PagedDocument(item, pages, "multi_page_reader");
            }
            if (bookId != null && ReadStoreBookData(bookId) is JObject nativeBook) return nativeBook;
            if (item.IsTag("PERMIT_ITEM_TAG"))
            {
                var types = new JArray();
                int count = item.GetTagReadonly("PERMIT_ITEM_COUNT").GetInt();
                for (int i = 1; i <= count; i++) types.Add(item.GetTagReadonly("PERMIT_ITEM_TAG" + i).GetString());
                return new JObject { ["source"]="permit", ["level"]=item.GetTagReadonly("PERMIT_ITEM_LEVEL").GetInt(), ["types"]=types };
            }
            if (IsBookOrGuide(item) && item.MayActivateSlotItem() && item.CanActivateSlotItem() &&
                ReadPaperBook(item, bookId) is JObject paperBook) return paperBook;
            if (bookId != null) return MissingBookText(item, bookId);
            if (item.GetGameItemType().Contains("DOCUMENT") || IsBookOrGuide(item)) return ReadItemText(item);
            reason = "no_content_window";
            return null;
        }

        private static JObject ReadPaperBook(GameItem item, string bookId)
        {
            var before = new HashSet<PaperUI>(PaperBooks.Visible());
            var registered = PaperBookRegistry.All.Where(entry => before.Contains(entry.open));
            var paper = registered.FirstOrDefault(entry => entry.registeredItemId == item.identifier)?.open ??
                before.FirstOrDefault(p => p.Id == item.identifier || (bookId != null && p.Id == bookId));
            if (paper == null)
            {
                // A registry book may have a mod-qualified UI id and no registered inventory item.
                var matches = registered.Where(entry => entry.bookId == item.identifier ||
                    (bookId != null && entry.bookId == bookId)).Select(entry => entry.open).Distinct().Take(2).ToArray();
                if (matches.Length > 1) return null;
                paper = matches.FirstOrDefault();
            }
            bool temporary = paper == null;
            if (temporary)
            {
                item.ActivateSlotItem();
                paper = PaperBooks.Visible().FirstOrDefault(p => !before.Contains(p));
                if (paper == null) return null;
            }
            int initialPage = paper.CurrentPage;
            try
            {
                var pages = new JArray();
                for (int i = 0; i < paper.PageCount; i++)
                {
                    paper.FlipTo(i);
                    // Read the visible page body, excluding the book's persistent navigation chrome.
                    var lines = new JArray();
                    foreach (Transform child in paper.Content)
                        if (child.gameObject.activeInHierarchy && child.name == "page_" + i)
                            ReadPageLines(child.gameObject, lines);
                    var page = new JObject { ["page"]=i+1, ["name"]=paper.Data.pages[i].name };
                    if (lines.Count > 0) page["lines"] = lines;
                    else page["reason"] = "image_only_guide";
                    pages.Add(page);
                }
                var document = PagedDocument(item, pages, "paper_ui");
                document["paper_id"] = paper.Id;
                document["mod_id"] = paper.ModId;
                return document;
            }
            finally
            {
                if (temporary) paper.Close();
                else paper.FlipTo(initialPage);
            }
        }

        private static JObject TaggedPaper(GameItem item, string title, string body, string signature = null)
        {
            var document = new JObject { ["title"] = item.GetTagReadonly(title).GetString(),
                ["body"] = item.GetTagReadonly(body).GetString(), ["source"] = "item_tags" };
            if (signature != null) document["signature"] = item.GetTagReadonly(signature).GetString();
            bool readable = !string.IsNullOrWhiteSpace((string)document["body"]) || !string.IsNullOrWhiteSpace((string)document["signature"]);
            document["readable"] = readable;
            if (!readable) document["reason"] = "no_document_text";
            return document;
        }
    }
}
