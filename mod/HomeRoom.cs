using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace WhiteDragon.Ledger
{
    internal static class HomeRoom
    {
        // Points in the room artwork's 1920 by 1080 coordinate system. The mod's live
        // raycast filter decides which points actually accept a click on this visit.
        private static readonly (string room, string id, int x, int y)[] Points = {
            ("desk","person",1090,555), ("desk","note",685,680), ("desk","ledger",535,665),
            ("desk","box",1570,310), ("desk","shelf",1610,580), ("bed","bed",1000,800),
            ("bed","mat",890,1000), ("kitchen","pot",615,666), ("kitchen","basin",920,680),
            ("kitchen","kitchen_bin",1600,800), ("entrance","door",380,600),
            ("entrance","slippers",708,822), ("entrance","contract",1410,650), ("entrance","mainlamp",1015,550), ("entrance","dinner",1240,650)
        };
        private static readonly string[] Rooms = { "desk", "bed", "kitchen", "entrance" };

        internal static void Read(HomePage page)
        {
            var canvas = RenderHandler.current?.windowUICanvas;
            foreach (var id in new[] { "DeepSeekHomeBuild", "DeepSeekHomeNews", "DeepSeekHomeAnnexEntry", "AnnexBags", "AnnexReturn" })
            {
                var gateway = GameObject.Find(id)?.GetComponent<Button>();
                if (NativeButton.Enabled(gateway))
                    page.Add(id, "act", gateway.GetComponentInChildren<TMP_Text>()?.text, true, gateway.onClick.Invoke);
            }
            var nav = canvas?.transform.Find("DeepSeekRoomNavigation");
            if (nav == null || !nav.gameObject.activeInHierarchy) return;
            page.View["room_heading"] = nav.Find("RoomHeading/Text")?.GetComponent<TMP_Text>()?.text;
            string room = null;
            foreach (string direction in new[] { "Left", "Right" })
            {
                var turn = nav.Find("RoomTurn" + direction);
                var button = turn?.GetComponent<Button>();
                string label = turn?.Find("Destination")?.GetComponent<TMP_Text>()?.text;
                if (!NativeButton.Enabled(button) || string.IsNullOrEmpty(label)) continue;
                int dest = System.Array.FindIndex(Rooms, r => HomeUI.Matches(label, "room.destination." + r));
                string id = dest < 0 ? direction.ToLowerInvariant() : Rooms[dest];
                if (dest >= 0) room = Rooms[(dest + (direction == "Right" ? 3 : 1)) % 4];
                page.Add(id, "go", label, true, button.onClick.Invoke);
            }
            page.View["room"] = room;
            page.Add("leave", "leave", LocHelper.GetLocalizedUI("afterhour_return_action"), true, MapUIManager.Instance.Return);
            var surface = canvas.transform.Find("DeepSeekRoomInteraction");
            var background = GameObject.Find("DeepSeekHomeStage")?.GetComponent<SpriteRenderer>();
            if (surface == null || !surface.gameObject.activeInHierarchy || background == null || Camera.main == null) return;
            var bounds = background.bounds;
            var tooltip = surface.Find("ObjectName/Text")?.GetComponent<TMP_Text>();
            if (tooltip != null && tooltip.isActiveAndEnabled && !string.IsNullOrWhiteSpace(tooltip.text))
                AddPoint(page, surface, "hovered", tooltip.text, Input.mousePosition);
            foreach (var spot in Points.Where(p => p.room == room))
            {
                var world = new Vector3(Mathf.Lerp(bounds.min.x, bounds.max.x, spot.x / 1920f),
                    Mathf.Lerp(bounds.max.y, bounds.min.y, spot.y / 1080f), bounds.center.z);
                Vector2 screen = Camera.main.WorldToScreenPoint(world);
                AddPoint(page, surface, spot.id, spot.id, screen);
            }
        }

        private static void AddPoint(HomePage page, Transform surface, string id, string label, Vector2 screen)
        {
            var pointer = new PointerEventData(EventSystem.current) { position = screen, button = PointerEventData.InputButton.Left };
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(pointer, hits);
            if (hits.Count == 0 || hits[0].gameObject != surface.gameObject) return;
            page.Add(id, "act", label, true, () =>
                ExecuteEvents.Execute(surface.gameObject, pointer, ExecuteEvents.pointerClickHandler));
        }
    }
}
