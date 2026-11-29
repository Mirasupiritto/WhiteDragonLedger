using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    public partial class PlayerStore
    {
        public int lockAllFlag, lockAllInventoryFlag, lockStorePhysicalFlag, visitLeftTonight=1;
        public bool isAfterhoursIntroduced=true;
        public bool IsClientPresent() => currentClientInstance!=null;
    }
    public partial class AfterhourLocation { public string GetLeaveWarning() => null; public bool IsAvailable() => true; public bool ShowsStoreCounters => Id == "dr_jackson"; }
    public partial class NegociationUIManager
    {
        public void BuyMultipleItem(List<GameItem> items)
        {
            foreach (var item in items)
            {
                PlayerStore.Instance.playerCash -= item.price;
                item.owned = true;
                item.To(EmporiumEntry.Instance.afterhourInventory);
            }
        }
    }
    public partial class MapUIManager
    {
        public bool packing;
        public bool IsShowingGoOutsideConfirm() => packing;
        public void OnGoOutsideConfirm(){packing=false;}
        public void CloseUI(){TransitUI.IsOpen=false;}
        public int returnNowCalls;
        public Action onReturn;
        public void Return(){if (onReturn != null) onReturn(); else IsInTransit=true;}
        public void ReturnNow(){returnNowCalls++; IsInTransit=true;}
        public int attempts;
        public void ScavengeButtonClick(){attempts++;}
    }
    public class StoreDoor { public void OnClick(){MapUIManager.Instance.packing=true;} }
    public class Shotgun
    {
        public Window gameObject=new Window();
        public bool CanPickup()=>true;
        public void OnClick(){StoreUIManager.Instance.isShootingMode=true;}
    }
    public class AdvCalendarUIManager
    {
        public static AdvCalendarUIManager Instance=new AdvCalendarUIManager();
        public Window UIPanel = new Window();
        public TMPro.TextMeshProUGUI storeAttractivenessTMP = new TMPro.TextMeshProUGUI();
        public void CloseUI(){UIPanel.activeInHierarchy=false;}
    }
    public partial class StoreUIManager
    {
        public bool isShootingMode,isShot;
        public Window shootingUI = new Window();
        public bool CanShoot()=>!isShot;
        public void Shoot(){isShot=true;}
        public void ExitShootingMode(){isShootingMode=false;}
    }
    public partial class EmporiumEntry
    {
        public PixelWindow afterhourWindow = new PixelWindow();
        public GameGridInventory afterhourInventory = new GameGridInventory(12, 9);
        public GameSlotInventory afterhourPocketSlotInvLeft=new GameSlotInventory(),afterhourPocketSlotInvRight=new GameSlotInventory(),
            afterhourPocketSlotInvBackpack=new GameSlotInventory();
    }
    public partial class GameSlotInventory
    {
        public bool stealUI;
        public List<PixelElement> children=new List<PixelElement>();
    }
    public partial class GameItem { public void CloseContentWindow(){contentWindow.Hide();} }
    public static class ScavHelper
    {
        public static int maxAttempts = 2;
        public static int GetMaxScavAttempts() => maxAttempts;
        public static bool CanScavenge() => (PlayerStore.Instance?.healthData?.isWoundedFresh != true) && GetScavTimeLeft() > 0;
        public static int GetScavTimeLeft() => Math.Max(0, maxAttempts - MapUIManager.Instance.attempts);
        public static float GetMinorWoundChance()=>.1f;
        public static float GetMajorWoundChance()=>.02f;
    }
    public sealed partial class InventoryObserver
    {
        private JObject JourneyRequest(string tool)
        {
            return new JObject { ["tool"]=tool, ["action"]="read", ["generation"]=sceneSession, ["revision"]=sceneRevision,
                ["expires_ms"]=DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds() };
        }

        private void ReplayNightOfferDetails()
        {
            var shop = EmporiumEntry.Instance;
            var empty = new GameItem { uniqueId = 9820, identifier = "energy_credit", price = 10 };
            var full = new GameItem { uniqueId = 9821, identifier = "energy_credit", price = 110 };
            foreach (var cell in new[] { empty, full })
            {
                cell.owned = false;
                cell.waterTags.Add(PowerHelper.POWER_SOURCE_ITEM_ENERGY);
                cell.waterTags.Add(PowerHelper.POWER_SOURCE_ITEM_MAX_ENERGY);
                cell.scratchTagReader = tag => new GameItem {
                    associatedId = tag == PowerHelper.POWER_SOURCE_ITEM_MAX_ENERGY || cell == full ? 100 : 0
                };
                cell.To(shop.frontInvinvElement);
            }
            var receipt = new JObject();
            Expect(ActOnJourney(JourneyRequest("night_shop"), receipt) == "observed", "AD read night offers");
            var offers = (JArray)receipt["view"]["offers"];
            var depleted = offers.Single(row => (int)row["item_id"] == empty.uniqueId);
            var charged = offers.Single(row => (int)row["item_id"] == full.uniqueId);
            Expect((int)depleted["price"] == 10 && (int)depleted["charge_remaining"] == 0 &&
                (int)depleted["charge_max"] == 100 && (int)charged["price"] == 110 &&
                (int)charged["charge_remaining"] == 100 && (int)charged["charge_max"] == 100,
                "AD distinguish depleted and full energy credits by their actual charge");
            Expect(depleted["estimated_value"] != null && depleted["liters_remaining"] == null &&
                depleted["empty"] == null && depleted["purity"] == null && depleted["counterfeit"] == null,
                "AD omit inapplicable night offer fields");
            empty.shortDescription = "能源電池";
            var detailRequest = JourneyRequest("night_shop");
            detailRequest["view_token"] = receipt["view_token"];
            detailRequest["include_descriptions"] = true;
            var detailReceipt = new JObject();
            Expect(ActOnJourney(detailRequest,detailReceipt) == "observed" &&
                (string)detailReceipt["view"]["offers"].Single(r => (int)r["item_id"] == empty.uniqueId)["description"] == "能源電池" &&
                depleted["description"] == null && JToken.DeepEquals(receipt["view_token"], detailReceipt["view_token"]),
                "night shop optional descriptions preserve buy token and default view");
            var stamp = new GameItem { identifier = "stamp" };
            stamp.waterTags.Add("FOOD_STAMP_TAG");
            stamp.waterLabel = new ItemFeature { label = new ItemCondition { identifier = "counterfeitStamp" } };
            Expect(NightOfferRow(stamp, 0)["counterfeit"] == null, "AD unrevealed stamp keeps its identity hidden");
            stamp.waterLabel.exposed = true;
            Expect((bool)NightOfferRow(stamp, 0)["counterfeit"], "AD identified counterfeit stamp");
            var purifier = new GameItem { identifier = "portable_water_purifier", charge = 25, maxCharge = 300 };
            var purifierRow = NightOfferRow(purifier, 0);
            Expect((int)purifierRow["charge_remaining"] == 25 && (double)purifierRow["liters_remaining"] == 2.5,
                "AD purifier reports remaining treatment volume");
            System.Console.WriteLine("Night shop details replay passed: 0/100 vs 100/100 kJ, purifier life and exposed counterfeit.");
            empty.To(null);
            full.To(null);
        }

        private void ReplayJourney()
        {
            var map=MapUIManager.Instance;
            var shop=EmporiumEntry.Instance;
            var desk=StoreUIManager.Instance;
            var report=AdvCalendarUIManager.Instance;
            var person=PlayerStore.Instance;
            var originalPhase=person.storeState;
            var originalClient=person.currentClientInstance;
            person.currentClientInstance=new StoreClientInstance();
            report.UIPanel.activeInHierarchy=true;
            var r=JourneyRequest("shop_activity");
            var receipt=new JObject();
            Expect(ActOnJourney(r,receipt)=="observed" && (bool)receipt["view"]["report_open"],"visible report");
            r["view_token"]=receipt["view_token"];r["action"]="close_report";
            Expect(ActOnJourney(r,receipt)=="close_requested" && !report.UIPanel.activeInHierarchy,"close native report");
            desk.isShootingMode=true;desk.shootingUI.activeInHierarchy=true;
            r["action"]="read";ActOnJourney(r,receipt);
            r["action"]="fire";r["view_token"]=receipt["view_token"];r["visit"]=visitId;
            Expect(ActOnJourney(r,receipt)=="fire_unavailable" && !desk.isShot,"no firing without explicit confirmation");
            r["action"]="read";ActOnJourney(r,receipt);
            r["action"]="fire";r["view_token"]=receipt["view_token"];r["confirm_fire"]=true;
            person.currentClientInstance=new StoreClientInstance();
            Expect(ActOnJourney(r,receipt)=="view_changed" && !desk.isShot,"changed visit invalidates command");
            desk.isShootingMode=false;
            person.currentClientInstance=null;
            person.storeState=PlayerStore.StoreState.CLOSED;
            PhoneUIManager.Instance.CloseUI();
            foreach (var item in shop.backInvinvElement.childItems.ToArray()) item.To(shop.invElement);
            r=JourneyRequest("shop_activity");ActOnJourney(r,receipt);
            r["view_token"]=receipt["view_token"];r["action"]="door";
            Expect(ActOnJourney(r,receipt)=="door_requested" && map.packing && receipt["response_choices"]==null,"closed store opens native confirmation");
            r=JourneyRequest("shop_activity");ActOnJourney(r,receipt);
            r["view_token"]=receipt["view_token"];r["action"]="confirm_packing";
            var realBag = new GameItem { uniqueId = 9798, identifier = "waist_bag", name = "腰包",
                contentWindow = new PixelWindow { childElement = new GameGridInventory(3, 3) } };
            realBag.waterTags.Add("BACKPACK_TAG");
            realBag.To(shop.invElement);
            var noBagChoice = new GameItem { uniqueId = 9799, identifier = "plastic_bag", name = "No backpack" };
            var bagChoice = new GameItem { uniqueId = 9800, identifier = "", name = "已选背包：腰包" };
            shop.responseWindow = new PixelWindow { visible=true };
            shop.responseInventory = new GameInventory();
            noBagChoice.To(shop.responseInventory);
            bagChoice.To(shop.responseInventory);
            var packReceipt = new JObject();
            Expect(ActOnJourney(r,packReceipt)=="packing_requested" && !map.packing &&
                (string)packReceipt["page"]!=null && ((JArray)packReceipt["response_choices"]).Count==2 &&
                !(bool)packReceipt["response_choices"][0]["has_backpack"] &&
                (bool)packReceipt["response_choices"][1]["has_backpack"] &&
                (int)packReceipt["response_choices"][1]["capacity"]["w"]==3 &&
                (int)packReceipt["response_choices"][1]["capacity"]["h"]==3 &&
                (int)packReceipt["response_choices"][1]["capacity"]["free_cells"]==9,
                "confirm packing attaches immediate bag choices with backpack capacities");
            var forest=new TransitCardView {location=AfterhourLocation.Get("forest"),available=true};
            bagChoice.onTestActivate = () => {
                shop.responseWindow.visible = false;
                TransitUI.Show(0, false, forest);
            };
            var chooseBag = new JObject {
                ["generation"]=generation, ["revision"]=sequence, ["expires_ms"]=r["expires_ms"],
                ["visit"]="departed-visitor", ["action"]="response_choice",
                ["page"]=packReceipt["page"], ["choice_id"]=packReceipt["response_choices"][1]["id"]
            };
            var chosen = new JObject();
            Expect(ActAtCounter(chooseBag,chosen)=="customer_left" && bagChoice.responseClicks==0, "reject a departed visitor's page");
            chooseBag["visit"] = JValue.CreateNull();
            chooseBag["page"] = "old-page";
            Expect(ActAtCounter(chooseBag,chosen)=="page_changed" && bagChoice.responseClicks==0, "reject stale bag page");
            chooseBag["page"] = packReceipt["page"];
            Expect(ActAtCounter(chooseBag,chosen)=="choice_submitted" && bagChoice.responseClicks==1 &&
                noBagChoice.responseClicks==0 && (int)chosen["selected"]["backpack_id"]==LocalId(realBag) && TransitUI.IsOpen,
                "select waist bag with null visit and open destination selection");
            Expect(ActAtCounter(chooseBag,chosen)=="page_changed" && bagChoice.responseClicks==1, "closed bag page cannot activate twice");
            shop.responseWindow = null; shop.responseInventory = null;
            realBag.To(null);
            CanObserveStore();r=JourneyRequest("travel_menu");ActOnJourney(r,receipt);
            r["view_token"]=receipt["view_token"];r["action"]="select";r["location_id"]="forest";
            forest.available=false;
            Expect(ActOnJourney(r,receipt)=="view_changed","availability changes without a page switch");
            forest.available=true;r["action"]="read";ActOnJourney(r,receipt);
            r["action"]="select";r["view_token"]=receipt["view_token"];
            var selectReceipt = new JObject();
            Expect(ActOnJourney(r,selectReceipt)=="selection_submitted" &&
                (string)selectReceipt["view"]["selected_id"]=="forest" &&
                (string)selectReceipt["view_token"]!=null,"select returns chainable view_token and view");
            // CanObserveStore does not invalidate the revision/token minted by select
            CanObserveStore();
            r=JourneyRequest("travel_menu");
            r["revision"]=selectReceipt["revision"];
            r["view_token"]=selectReceipt["view_token"];r["action"]="depart";r["location_id"]="forest";
            int departures=0;TransitUI.Root.frame.travelButton.onClick=()=>departures++;
            Expect(ActOnJourney(r,receipt)=="departure_requested" && departures==1 && (string)receipt["destination"]=="forest" &&
                (string)receipt["destination_title"]==forest.location.GetTitle(),"depart directly using select receipt token");
            Expect(ActOnJourney(r,receipt)=="view_changed" && departures==1,"no second departure");
            // Also verify one-step depart without prior select on an unselected available card
            TransitUI.Show(0,false,forest);
            CanObserveStore();r=JourneyRequest("travel_menu");ActOnJourney(r,receipt);
            r["view_token"]=receipt["view_token"];r["action"]="depart";r["location_id"]="forest";
            Expect(ActOnJourney(r,receipt)=="departure_requested" && departures==2 &&
                (string)receipt["destination"]=="forest","one-step select+depart on unselected available card");
            TransitUI.IsOpen=false;
            map.Current=AfterhourLocation.Get("dr_jackson");
            CanObserveStore();
            bool wasFrontVisible = shop.frontInvWindow.visible, wasBackVisible = shop.backInvWindow.visible;
            shop.frontInvWindow.visible = shop.backInvWindow.visible = shop.afterhourWindow.visible = true;
            var nightOriginalClient = person.currentClientInstance;
            person.currentClientInstance = new StoreClientInstance();
            person.currentClientInstance.client.clientIntent = StoreClient.ClientIntent.MERCHANT;
            int originalCash = person.playerCash;
            person.playerCash = 287;
            var offer = Item(9810, "smuggler_bay", 288);
            offer.owned = false;
            offer.To(shop.frontInvinvElement);
            ReplayHomeRoute();
            ReplayNightOfferDetails();
            r=JourneyRequest("night_shop");
            Expect(ActOnJourney(r,receipt) == "observed" && ((JArray)receipt["view"]["offers"]).Any(row =>
                (int)row["item_id"] == offer.GetUniqueID() && (int)row["price"] == 288 && !(bool)row["can_afford"]),
                "Y3 visible night offer quotes whole stack");
            r["action"]="buy"; r["item_id"]=offer.GetUniqueID(); r["price"]=288; r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt) == "insufficient_cash" && !offer.owned, "Y3 insufficient cash keeps stock");
            person.playerCash=400; offer.price=289; r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt) == "offer_changed" && person.playerCash==400, "Y3 changed price requires fresh token");
            r["price"]=289; r["view_token"]=receipt["view_token"];
            // The merchant's native scale callback can add markup after the shelf quote.
            ModHelper.blockBackPlacement = candidate => { candidate.price=290; return false; };
            Expect(ActOnJourney(r,receipt) == "offer_changed" && person.playerCash==400 && !offer.owned &&
                offer.parentInventory==shop.backInvinvElement, "Y3 scale markup leaves item unpurchased for confirmation");
            ModHelper.blockBackPlacement = null;
            r["price"]=290; r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt) == "purchased" && (int)receipt["cash_paid"]==290 &&
                (int)receipt["cash_after"]==110 && (string)receipt["actual_area"]=="ground", "Y3 night purchase confirms cash and landing");
            shop.frontInvWindow.visible=wasFrontVisible; shop.backInvWindow.visible=wasBackVisible;
            offer.To(null); person.playerCash=originalCash; person.currentClientInstance=nightOriginalClient;
            map.Current=AfterhourLocation.Get("dumping_ground");
            CanObserveStore();shop.afterhourWindow.visible=true;
            var loot=new GameItem {uniqueId=9801,identifier="scrap",
                shape=new GridShape(2, 1), modifiedShape=new GridShape(2, 1) { minX=1, minY=2 }};
            loot.To(shop.afterhourInventory);
            var bagGrid = new GameGridInventory(6, 6);
            var bag=new GameItem {uniqueId=9802,identifier="bag",contentWindow=new PixelWindow { childElement=bagGrid }};
            bag.To(shop.afterhourPocketSlotInvBackpack);
            r=JourneyRequest("explore");ActOnJourney(r,receipt);
            Expect((int)receipt["view"]["slots"]["ground"][0]["size"]["w"] == 2 &&
                (int)receipt["view"]["slots"]["ground"][0]["slot"]["x"] == 1 &&
                (bool)receipt["view"]["slots"]["ground"][0]["rotatable"] &&
                (int)receipt["view"]["capacities"]["ground"]["w"] == 12 &&
                (int)receipt["view"]["capacities"]["ground"]["free_cells"] == 106 &&
                (int)receipt["view"]["capacities"]["left"]["free_cells"] == 1,
                "explore view attaches item geometry and slot/ground capacities");
            Expect(!(bool)receipt["view"]["can_return"] && (bool)receipt["view"]["can_return_abandoning_ground"],"ground blocks default return but allows abandon");
            r["action"]="return";r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="collect_ground_first" && !map.IsInTransit,"protect ground loot");
            r["action"]="return";r["abandon_ground"]=true;r["view_token"]=receipt["view_token"];
            var abandonReceipt=new JObject();
            Expect(ActOnJourney(r,abandonReceipt)=="return_requested" && map.IsInTransit && map.returnNowCalls==1 &&
                (int)abandonReceipt["abandoned_ground_count"]==1,"abandon ground items on explicit return");
            map.IsInTransit=false;
            r.Remove("abandon_ground");
            r["action"]="read";ActOnJourney(r,receipt);
            r["action"]="open_bag";r["item_id"]=9802;r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="opened","native backpack open");
            Expect((string)receipt["view"]["bag_display"]=="window","open bag returns updated view");
            bagGrid.replayFull = true;
            r["action"]="move";r["source"]="ground";r["target"]="bag";r["item_id"]=9801;r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="no_space" && (int)receipt["item_size"]["w"]==2 &&
                (int)receipt["target_capacity"]["w"]==6,"full night bag returns no_space with geometry");
            bagGrid.replayFull = false;
            var bay = Item(2095, "smuggler_bay", 288);
            bay.shape = new GridShape(3, 3); bay.modifiedShape = new GridShape(3, 3);
            bay.To(shop.afterhourInventory);
            bagGrid.mayInventoryAddItemFunc = (candidate, inv) => candidate != bay;
            r["action"]="read"; ActOnJourney(r,receipt);
            r["action"]="move"; r["item_id"]=2095; r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="transfer_blocked" && (string)receipt["reason"]=="bag_rejects_kind",
                "Y4 bag reports native filter rejection");
            r["target"]="left"; r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="moved" && bay.parentInventory==shop.afterhourPocketSlotInvLeft &&
                (string)receipt["view"]["capacities"]["left"]["accepts"]=="one_item_any_size", "Y4 hand accepts 3x3 bay");
            bay.To(null);
            bagGrid.mayInventoryAddItemFunc = null;
            r["action"]="read";ActOnJourney(r,receipt);
            r["action"]="move";r["source"]="ground";r["target"]="bag";r["item_id"]=9801;r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="moved" && (int)receipt["observed_quantity"]==1 && !changed.Contains(loot),"night transfer outside shop ledger");
            Expect((int)receipt["view"]["slots"]["bag"][0]["id"]==9801 && ((JArray)receipt["view"]["slots"]["ground"]).Count==0,"move returns current slots");
            shop.afterhourPocketSlotInvBackpack.stealUI=true;
            shop.afterhourPocketSlotInvBackpack.children.Add(bag.contentWindow.childElement);
            bag.contentWindow.Hide();r["action"]="read";ActOnJourney(r,receipt);
            Expect((string)receipt["view"]["bag_display"]=="inline","native inline slots");
            r["action"]="move";r["source"]="bag";r["target"]="left";r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="moved" && loot.parentInventory==shop.afterhourPocketSlotInvLeft,"inline bag to pocket");
            r["action"]="read";ActOnJourney(r,receipt);
            r["action"]="scavenge";r["view_token"]=receipt["view_token"];
            string id=Guid.NewGuid().ToString("N");
            r["command_id"]=id;
            string inbox="journey-"+sceneSession+".json";
            Write(inbox,r);nextJourneyPoll=0;CheckJourney();
            Write(inbox,r);nextJourneyPoll=0;CheckJourney();
            Expect(map.attempts==1 && ModHelper.ModDataFileExists(ModId,"receipt-"+id+".json"),"repeat envelope spends one night attempt");
            receipt=JObject.Parse(ModHelper.ReadModDataFileText(ModId,"receipt-"+id+".json"));
            Expect(receipt["view"]["slots"]!=null && (string)receipt["view_token"]!=null,"scavenge returns chainable view");
            Expect((string)receipt["view"]["injury"]["severity"]=="none" && (string)receipt["scavenge_outcome"]=="completed",
                "healthy scavenge exposes none injury");
            // Simulate wound during next scavenge
            var prevAttempts = map.attempts;
            var prevOnScav = MapUIManager.Instance;
            ScavHelper.maxAttempts = 3;
            person.healthData.woundState = 2;
            person.healthData.isWoundedFresh = true;
            person.healthData.isWoundStable = false;
            ReputationUIManager.Instance.reputationNotifier.activeInHierarchy = true;
            ReputationUIManager.Instance.reputationNotifierTMP.text = "你在搜尋時割傷了手臂";
            r["action"]="read"; ActOnJourney(r,receipt);
            Expect(!(bool)receipt["view"]["can_scavenge"] && (string)receipt["view"]["scavenge_blocked_reason"]=="injured" &&
                (string)receipt["view"]["injury"]["severity"]=="minor" && (string)receipt["view"]["notification"]=="你在搜尋時割傷了手臂",
                "injured dumping ground reports injury details and blocked reason");
            r["action"]="scavenge"; r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="scavenge_unavailable" && (string)receipt["scavenge_blocked_reason"]=="injured" &&
                (string)receipt["injury"]["severity"]=="minor","scavenge refusal includes injury and blocked reason");
            person.healthData.isWoundedFresh = false;
            person.healthData.woundState = 6;
            ScavHelper.maxAttempts = 0;
            ReputationUIManager.Instance.reputationNotifier.activeInHierarchy = false;
            r["action"]="read"; ActOnJourney(r,receipt);
            Expect((string)receipt["view"]["scavenge_blocked_reason"]=="no_attempts" &&
                (string)receipt["view"]["injury"]["severity"]=="major" && (bool)receipt["view"]["injury"]["serious"],
                "zero attempts and major injury status reported");
            ScavHelper.maxAttempts = 2;
            map.attempts = 2;
            r["action"]="read"; ActOnJourney(r,receipt);
            Expect((string)receipt["view"]["scavenge_blocked_reason"]=="out_of_time", "exhausted attempts report out_of_time");
            person.healthData = new HealthData();
            map.attempts = prevAttempts;
            r["action"]="read"; ActOnJourney(r,receipt);
            r["action"]="return";r["view_token"]=receipt["view_token"];
            Expect(ActOnJourney(r,receipt)=="return_requested" && map.IsInTransit,"return once ground empty");
            Console.WriteLine("Journey replay passed: door, packing, report, visit identity, destination, bag slots, scavenging, replay and return.");
            person.storeState=originalPhase;person.currentClientInstance=originalClient;ObserveVisit();
            map.IsInTransit=false;map.Current=null;MarkSceneReady(ShopScene,"當鋪");
        }
    }
}
