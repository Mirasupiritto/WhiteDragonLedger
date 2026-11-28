using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace WhiteDragon.Ledger
{
    public sealed class ItemPanelLifetime : MonoBehaviour
    {
        internal int Epoch {get; private set;}
        private void OnDisable() { Epoch++; }
    }

    internal static class NativeItemPanels
    {
        // Only roots supplied by native item UIs. Multiple open roots have no unambiguous action target.
        private sealed class Root
        {
            internal string Key, Route;
            internal GameObject Panel;
            internal GameItem Item;
            internal PaperUI Paper;
            internal Root(string key,GameObject panel,string route=null,GameItem item=null)
            { Key=key; Panel=panel; Route=route; Item=item; }
        }

        private static IEnumerable<Root> Roots()
        {
            var custom=CustomUIManager.Instance;
            if (custom!=null)
                foreach (var key in new[] { "intake_hopper","outlet_hopper","storage_coordinator","mind_reprogrammer" })
                    yield return new Root(key,custom.GetWindow(key)?.Rect?.gameObject);
            yield return new Root("feature_labels",LabelerUIManager.Instance?.panel);
            yield return new Root("custom_name",LabelerBlueUIManager.Instance?.panel);
            yield return new Root("plant_analyser",PlantAnalyserUIManager.Instance?.UIPanel,null,PlantAnalyserUIManager.Instance?.currentItem);
            yield return new Root("chemical_finisher",ChemFinisherUIManager.Instance?.UIPanel,null,ChemFinisherUIManager.Instance?.currentItem);
            yield return new Root("chemical_scanner",ChemScannerUIManager.Instance?.panel,null,ChemScannerUIManager.Instance?.currentScannedItem);
            yield return new Root("water_scanner",WaterScannerUIManager.Instance?.panel,null,WaterScannerUIManager.Instance?.currentWaterContainer);
            yield return new Root("security_record",RecordUIManager.Instance?.UIPanel);
            yield return new Root("loan",LoanPanelUIManager.Instance?.panel);
            yield return new Root("exchange_list",ExchangeUIManager.Instance?.panel);
            yield return new Root("newspaper",NewsUIManager.Instance?.uiGameObject);
            yield return new Root("note",HandnoteUIManager.Instance?.panel);
            yield return new Root("pages",MultiPageUIManager.Instance?.panel);
            yield return new Root("paper",PaperUIManager.Instance?.panel);
            foreach (var paper in PaperBooks.Visible())
                yield return new Root(string.IsNullOrEmpty(paper.Id) ? "paper_book" : "paper_book:" + paper.Id,
                    paper.Root) { Paper=paper };
            yield return new Root("inspection",InspectionUIManager.Instance?.panel,null,InspectionUIManager.Instance?.currentInspectingItem);
            yield return new Root("logo_reference",RepublicLogoUIManager.Instance?.panel,"player_visual_check");
            yield return new Root("water_strip",WaterStripUIManager.Instance?.panel,"water_panel");
            yield return new Root("scratch_card",ScratcherUIManager.Instance?.ui,"scratch_card");
        }

        private static ItemPanelLifetime ownedConfirmation;
        private static int confirmationEpoch;

        internal static bool ConfirmationOpen => GenericConfirmationUIManager.Instance?.panel?.activeInHierarchy==true;
        internal static void Reset() => ownedConfirmation=null;

        private static ItemPanelLifetime Lifetime(GameObject panel) =>
            panel.GetComponent<ItemPanelLifetime>() ?? panel.AddComponent<ItemPanelLifetime>();

        internal static void CaptureConfirmation(bool previouslyOpen)
        {
            if (previouslyOpen || !ConfirmationOpen) return;
            ownedConfirmation=Lifetime(GenericConfirmationUIManager.Instance.panel);
            confirmationEpoch=ownedConfirmation.Epoch;
        }

        internal static JObject CustomerAlert(string name, out int windowId)
        {
            windowId = 0;
            var window = CustomUIManager.Instance?.GetWindow("item_details.customer_alert");
            if (window == null || !window.IsVisible || string.IsNullOrEmpty(name)) return null;
            var title = window.frame?.titleText;
            if (title == null || !title.isActiveAndEnabled) return null;
            var lines = window.ContentRoot.GetComponentsInChildren<TMP_Text>()
                .Where(label => label != title && label.isActiveAndEnabled && !string.IsNullOrWhiteSpace(label.text))
                .Select(label => label.text.Trim()).ToArray();
            // The first body label is the display name, optionally followed by a localized bounty.
            if (lines.Length == 0 || !(lines[0] == name || lines[0].StartsWith(name + " (", StringComparison.Ordinal)
                || lines[0].StartsWith(name + "（", StringComparison.Ordinal))) return null;
            windowId = window.root.GetInstanceID();
            return new JObject { ["source"]="item_details", ["title"]=System.Text.RegularExpressions.Regex.Replace(title.text, "<[^>]*>", "").Trim(),
                ["lines"]=new JArray(lines) };
        }

        internal static string ActiveKey()
        {
            if (GenericConfirmationUIManager.Instance?.panel?.activeInHierarchy==true) return "confirmation";
            string keys=string.Join(",",Roots().Where(r=>r.Panel!=null && r.Panel.activeInHierarchy).Select(r=>r.Key));
            return keys.Length==0 ? null : keys;
        }

        internal static ItemPanelView Current(string requested=null)
        {
            List<Root> roots;
            if (ConfirmationOpen)
            {
                var dialog=GenericConfirmationUIManager.Instance.panel;
                if (ownedConfirmation==null || ownedConfirmation.gameObject!=dialog || ownedConfirmation.Epoch!=confirmationEpoch)
                    return new ItemPanelView { Key="confirmation", DelegateTo="player_confirmation" };
                roots=new List<Root> { new Root("confirmation",dialog) };
            }
            else
            {
                var active=Roots().Where(r=>r.Panel!=null && r.Panel.activeInHierarchy).ToList();
                roots=active.Where(r=>!active.Any(other=>other!=r && other.Panel.transform.IsChildOf(r.Panel.transform))).ToList();
            }
            if (roots.Count==0) return null;
            var root=requested==null ? (roots.Count==1 ? roots[0] : null) : roots.FirstOrDefault(r=>r.Key==requested);
            if (root==null) return new ItemPanelView { Key=string.Join(",",roots.Select(r=>r.Key)), DelegateTo="select_panel" };
            if (root.Route!=null) return new ItemPanelView { Key=root.Key, DelegateTo=root.Route };
            var lifetime=Lifetime(root.Panel);
            var view=new ItemPanelView { Key=root.Key,
                Identity=root.Key+"/"+root.Panel.GetInstanceID()+"/"+lifetime.Epoch+"/"+root.Item?.GetUniqueID() };
            if (root.Paper != null) PaperBooks.AddPageControl(view, root.Paper);
            if (root.Key == "inspection") return InspectionPanelView(view, root.Item);
            switch (root.Key)
            {
                case "chemical_scanner": view.Close=ChemScannerUIManager.Instance.Close; break;
                case "chemical_finisher": view.Close=ChemFinisherUIManager.Instance.HideUI; break;
                case "plant_analyser": view.Close=PlantAnalyserUIManager.Instance.HideUI; break;
                case "water_scanner": view.Close=WaterScannerUIManager.Instance.Close; break;
            }
            if (root.Key=="chemical_scanner") view.Scan=ScannerReading();
            if (root.Key!="confirmation") view.Focus=()=>PaperPanelFocusStamp.BumpPanel(root.Panel);
            foreach (var label in root.Panel.GetComponentsInChildren<TMP_Text>())
                if (label.isActiveAndEnabled && !string.IsNullOrWhiteSpace(label.text)) view.Text.Add(label.text.Trim());
            foreach (var label in root.Panel.GetComponentsInChildren<Text>())
                if (label.isActiveAndEnabled && !string.IsNullOrWhiteSpace(label.text)) view.Text.Add(label.text.Trim());
            foreach (var control in root.Panel.GetComponentsInChildren<Selectable>())
                if (control.isActiveAndEnabled) Add(view,control);
            return view;
        }

        private static ItemPanelView InspectionPanelView(ItemPanelView view, GameItem item)
        {
            var ui = InspectionUIManager.Instance;
            string[] ids = null;
            string category = null, condition = null;
            if (item != null && ui?.confrontPanel?.activeInHierarchy == true && ui.appraisalPanel?.activeInHierarchy != true)
            {
                if (item.IsTag("CIGARETTE_TAG"))
                {
                    category = "CATEGORY_GENUINE_CIGARETTE"; condition = "genuineCigarette";
                    ids = new[] { "CIGARETTE_LETTERING_ISSUE", "CIGARETTE_COLOR_ISSUE", "CIGARETTE_SEAL_ISSUE", "CIGARETTE_LOGO_ISSUE", "CIGARETTE_BOX_ISSUE" };
                }
                else if (item.IsTag("FOOD_STAMP_TAG"))
                {
                    category = "CATEGORY_GENUINE_STAMP"; condition = "genuineStamp";
                    ids = new[] { "STAMP_LETTERING_ISSUE", "STAMP_LOGO_ISSUE", "STAMP_SEAL_ISSUE", "STAMP_AMOUNT_ISSUE", "STAMP_CHIP_ISSUE" };
                }
                else if (item.IsTag("INS_INJECTOR_TAG"))
                {
                    category = "CATEGORY_GENUINE_INJECTOR"; condition = "genuineInjector";
                    ids = new[] { "ISSUE_INDICATOR", "ISSUE_LABEL", "ISSUE_SERIAL", "ISSUE_BODY", "ISSUE_COLOR" };
                }
            }
            if (ids == null) { view.DelegateTo = "player_visual_check"; return view; }
            bool genuineClaim = item.FindItemFeatureByCategory(category)?.GetCurrentItemCondition()?.identifier == condition;
            if (!genuineClaim) ids = new[] { "GENUINE" };
            var toggles = new[] { ui.toggle1, ui.toggle2, ui.toggle3, ui.toggle4, ui.toggle5 };
            var visible = new List<Toggle>();
            var issues = new JArray();
            int selected = -1;
            for (int i = 0; i < ids.Length; i++)
            {
                var toggle = toggles[i];
                if (toggle == null || !toggle.gameObject.activeInHierarchy) continue;
                int index = visible.Count;
                visible.Add(toggle);
                if (toggle.isOn) selected = index;
                issues.Add(new JObject { ["index"]=index, ["id"]=ids[i],
                    ["label"]=toggle.GetComponentInChildren<TMP_Text>()?.text, ["selected"]=toggle.isOn });
            }
            bool locked = InspectionUIManager.IsConfrontLocked();
            bool canSubmit = !locked && selected >= 0 && PlayerStore.Instance?.currentClientInstance != null;
            view.Inspection = new JObject { ["item_name"]=item.GetDisplayName(true), ["kind"]=item.identifier,
                ["claim_mode"]=genuineClaim ? "genuine_claim" : "counterfeit_claim",
                ["title"]=System.Text.RegularExpressions.Regex.Replace(ui.confrontTitleTMP?.text ?? "", "<[^>]*>", "").Trim(),
                ["already_confronted"]=item.IsTag("ALREADY_CONFRONTED_TAG"), ["confront_locked"]=locked,
                ["can_confront"]=canSubmit, ["issues"]=issues };
            var button = ui.confrontPanel.GetComponentsInChildren<Button>().FirstOrDefault(b => b.isActiveAndEnabled);
            view.SetConfrontControls(issues, selected, locked, canSubmit, button?.GetComponentInChildren<TMP_Text>()?.text ?? "對質",
                index => { ui.ResetAllConfrontToggle(); visible[index].isOn = true; }, ui.OnConfront);
            view.Close = ui.CloseUI;
            return view;
        }

        private static readonly System.Text.RegularExpressions.Regex Percent =
            new System.Text.RegularExpressions.Regex(@"(\d+(?:\.\d+)?)\s*%");

        // The scanner's last text line (after the bracketed heading and any percentage) is its grade wording.
        private static JObject ScannerLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var lines=text.Split(new[]{'\n'}).Select(l=>l.Trim()).Where(l=>l.Length>0 && !l.StartsWith("[")).ToList();
            var row=new JObject();
            var match=Percent.Match(text);
            if (match.Success) row["percent"]=double.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            var words=lines.LastOrDefault(l=>!Percent.IsMatch(l));
            if (words!=null) row["display"]=words;
            return row.HasValues ? row : null;
        }

        // Same components the native scanner lists: every known liquid part with a positive amount on the item.
        internal static JObject ScannerReading()
        {
            var ui=ChemScannerUIManager.Instance;
            var item=ui?.currentScannedItem;
            if (item==null) return null;
            var parts=LiquidParts.Read(item);
            long total=parts.Sum(p=>(long)p.Value);
            var rows=new JArray();
            foreach (var part in parts)
            {
                int ul=part.Value;
                rows.Add(new JObject { ["id"]=part.Key.identifier, ["name"]=part.Key.displayName, ["ul"]=ul,
                    ["ml"]=Math.Round(ul/1000.0,3), ["percent"]=total==0 ? 0 : Math.Round(ul*100.0/total,2) });
            }
            var scan=new JObject { ["item_name"]=item.GetDisplayName(true), ["kind"]=item.identifier,
                ["total_ml"]=Math.Round(total/1000.0,3), ["components"]=rows };
            if (ScannerLine(ui.testedTMP?.text) is JObject tested) scan["tested"]=tested;
            if (ScannerLine(ui.labelTMP?.text) is JObject label) scan["label"]=label;
            var effects=new JObject { ["narcotic"]=ChemicalFeedbackHelper.IsNarcotic(item),
                ["euphoria_level"]=ChemicalFeedbackHelper.GetEuphoriaLevel(item),
                ["toxic"]=ChemicalFeedbackHelper.IsToxic(item), ["lethal"]=ChemicalFeedbackHelper.IsLethal(item),
                ["synaprest"]=ChemicalFeedbackHelper.IsSynaprest(item), ["birth_control"]=ChemicalFeedbackHelper.IsBirthControl(item) };
            if ((bool)effects["lethal"]) effects["lethal_dose"]=ChemicalFeedbackHelper.GetLethalDose(item);
            scan["effects"]=effects;
            return scan;
        }

        private static bool Reachable(Selectable control)
        {
            var rect=(RectTransform)control.transform;
            var canvas=control.GetComponentInParent<Canvas>();
            if (canvas==null || EventSystem.current==null) return false;
            var point=RectTransformUtility.WorldToScreenPoint(canvas.renderMode==RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera,
                rect.TransformPoint(rect.rect.center));
            var hits=new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current){position=point},hits);
            return hits.Count>0 && hits[0].gameObject.transform.IsChildOf(rect);
        }

        private static void Add(ItemPanelView view,Selectable control)
        {
            var row=new JObject();
            Func<JToken,string> action;
            var caption=control.GetComponentInChildren<TMP_Text>()?.text ?? control.GetComponentInChildren<Text>()?.text;
            row["label"]=string.IsNullOrWhiteSpace(caption) ? control.name : caption;
            if (control is TMP_Dropdown dropdown)
            {
                row["type"]="choice"; row["value"]=dropdown.value;
                row["choices"]=new JArray(dropdown.options.Select(o=>o.text));
                var label=dropdown.GetComponentInParent<LabelerElement>();
                if (label!=null) row["label"]=label.featureName.text;
                action=value=>{
                    if (value?.Type!=JTokenType.Integer || (long)value<0 || (long)value>=dropdown.options.Count) return "invalid_choice";
                    dropdown.value=(int)value; return "applied";
                };
            }
            else if (control is TMP_InputField input && view.Key=="custom_name" && input==LabelerBlueUIManager.Instance.inputField)
            {
                row["type"]="text"; row["value"]=input.text; row["limit"]=input.characterLimit;
                action=value=>{
                    if (value?.Type!=JTokenType.String || (input.characterLimit>0 && ((string)value).Length>input.characterLimit)) return "invalid_text";
                    input.text=(string)value;
                    LabelerBlueUIManager.Instance.OnEditEnd(input.text);
                    return "applied";
                };
            }
            else if (control is TMP_InputField field)
            {
                row["type"]="text"; row["value"]=field.text; row["limit"]=field.characterLimit;
                action=value=>{
                    if (field.readOnly || value?.Type!=JTokenType.String || (field.characterLimit>0 && ((string)value).Length>field.characterLimit))
                        return "invalid_text";
                    field.text=(string)value;
                    field.onEndEdit.Invoke(field.text);
                    return "applied";
                };
            }
            else if (control is Slider slider)
            {
                row["type"]="slider"; row["value"]=slider.value; row["min"]=slider.minValue; row["max"]=slider.maxValue;
                row["whole_numbers"]=slider.wholeNumbers;
                action=value=>{
                    if (value?.Type!=JTokenType.Integer && value?.Type!=JTokenType.Float) return "invalid_value";
                    double number=(double)value;
                    if (!(number>=slider.minValue && number<=slider.maxValue) || (slider.wholeNumbers && Math.Truncate(number)!=number))
                        return "invalid_value";
                    slider.value=(float)number;
                    return "applied";
                };
            }
            else if (control is Toggle toggle)
            {
                row["type"]="toggle"; row["value"]=toggle.isOn;
                action=value=>{ if (value?.Type!=JTokenType.Boolean) return "invalid_value"; toggle.isOn=(bool)value; return "applied"; };
            }
            else if (control is Button button)
            {
                row["type"]="button";
                if (view.Key=="chemical_finisher")
                {
                    var chem=button.GetComponentInParent<ChemFinishElement>();
                    if (chem!=null && !string.IsNullOrEmpty(chem.identifier))
                    {
                        row["recipe_id"]=chem.identifier;
                        var recipe=ChemFinisherRecipe.GetRecipeById(chem.identifier);
                        row["recipe_name"]=recipe?.displayName ?? chem.displayTMP?.text;
                        if (recipe!=null)
                        {
                            row["required_ul"]=recipe.requiredVolume;
                            row["required_ml"]=Math.Round(recipe.requiredVolume/1000.0,3);
                            row["requires_dry"]=recipe.isRequireDry;
                        }
                    }
                }
                action=value=>{ if (value!=null && value.Type!=JTokenType.Null) return "unexpected_value"; button.onClick.Invoke(); return "applied"; };
            }
            else if (control is Scrollbar scroll)
            {
                row["type"]="scroll"; row["value"]=Math.Round(scroll.value,3);
                action=value=>{ if (value?.Type!=JTokenType.Float && value?.Type!=JTokenType.Integer) return "invalid_value";
                    double position=(double)value; if (!(position>=0 && position<=1)) return "invalid_value";
                    scroll.value=(float)position; return "applied"; };
            }
            else return;
            string key=control.GetInstanceID().ToString();
            bool enabled=control.IsInteractable() && !(control is TMP_InputField readOnly && readOnly.readOnly) && Reachable(control);
            row["enabled"]=enabled;
            view.Controls[key]=row;
            if (enabled) view.Actions[key]=action;
        }
    }
}
