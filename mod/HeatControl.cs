using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private static string PressTemperatureBatch(GameItem plate, MachineryButton button, int quantity, JObject receipt)
        {
            int step;
            if (button.text == LocHelper.GetLocalizedMechanic("mech_heating_plate_btn_plus")) step = 5;
            else if (button.text == LocHelper.GetLocalizedMechanic("mech_heating_plate_btn_minus")) step = -5;
            else return "batch_unavailable";
            if (quantity < 1 || quantity > 64 || MachineBlender.GetUpgradeCount(plate) < 2) return "batch_unavailable";

            var window = plate.contentWindow;
            int target = plate.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt();
            int pressed = 0;
            receipt["requested"] = quantity;
            while (pressed < quantity)
            {
                int next = Math.Max(26, Math.Min(160, target + step));
                if (next == target) { receipt["reason"] = "temperature_limit"; break; }
                if (plate.contentWindow != window || !window.IsVisible() || window.isLocked || button.isDisabled || !button.Select())
                { receipt["reason"] = "button_unavailable"; break; }
                target = plate.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt();
                if (target != next) { receipt["reason"] = "target_unconfirmed"; break; }
                pressed++;
            }
            receipt["pressed"] = pressed;
            receipt["target_c"] = target;
            return pressed == quantity ? "pressed" : "batch_incomplete";
        }

        private sealed class HeatRun
        {
            public GameItem Plate, Bottle;
            public GameSlotInventory Slot;
            public MachineryRadioList Modes;
            public int Low, High, Target, ExpectedMode;
            public float Started, LastTick;
            public int Seconds;
            public double Peak = double.MinValue, InRange;
            public bool Reached;
            public bool NativeTarget;
            public JObject Summary;
            public double Temperature => Bottle.GetTagReadonly("CONTAINER_TEMP_TAG").GetDouble();
            public int Mode => Plate.GetTagReadonly("HEATING_PLATE_STATE").GetInt();
            public int SetPoint => Plate.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt();

            public bool SetMode(int mode)
            {
                if (Mode != mode)
                {
                    Modes.Select(mode, notify:true);
                    if (Mode != mode) return false;
                }
                ExpectedMode = mode;
                return true;
            }

            // First check reachability on the native five-degree grid before pressing either button.
            public bool ConfigureTarget()
            {
                Target = SetPoint;
                if (Target >= Low && Target <= High) { NativeTarget = true; return true; }
                if (MachineBlender.GetUpgradeCount(Plate) < 2) return Target >= Low;
                int step = Target < Low ? 5 : -5;
                int goal = Target;
                while (step > 0 ? goal < Low : goal > High)
                    goal = Math.Max(26, Math.Min(160, goal + step));
                if (goal < Low) goal = Target; // Use the existing higher setting with low/off control.
                string caption = LocHelper.GetLocalizedMechanic(step > 0 ? "mech_heating_plate_btn_plus" : "mech_heating_plate_btn_minus");
                MachineryButton button = null;
                WalkVisible(Plate.contentWindow.childElement,"content",null,null,(element,path,role,label) =>
                {
                    if (role == "target" && element is MachineryButton b && b.text == caption) button = b;
                });
                while (Target != goal)
                {
                    int next = Math.Max(26, Math.Min(160, Target + step));
                    if (button == null || button.isDisabled || !button.Select() || SetPoint != next) return false;
                    Target = next;
                }
                NativeTarget = Target >= Low && Target <= High;
                return true;
            }
        }

        private HeatRun heatRun;
        private JObject lastHeat;
        private float nextHeatCheck;

        // Let a caller see whether the vessel ever reached the requested range, not just that time ran out.
        private static void HeatStats(HeatRun run)
        {
            if (run.Peak > double.MinValue) run.Summary["peak_c"] = Math.Round(run.Peak, 1);
            run.Summary["reached_range"] = run.Reached;
            run.Summary["in_range_seconds"] = Math.Round(run.InRange, 1);
        }

        private void EndHeat(string reason)
        {
            var run = heatRun;
            if (run == null) return;
            if (run.Mode != run.ExpectedMode) reason = "manual_override";
            bool owned = GeneralHelper.IsItemEffectivelyOwned(run.Plate);
            if (owned && reason != "manual_override" && !run.SetMode(0)) reason = "off_unconfirmed";
            run.Summary["status"] = reason;
            run.Summary["mode_index"] = run.Mode;
            run.Summary["elapsed_seconds"] = (int)(Time.realtimeSinceStartup-run.Started);
            if (run.Slot.childItem == run.Bottle) run.Summary["current_c"] = run.Temperature;
            HeatStats(run);
            if (!run.Reached && reason == "finished") run.Summary["warning"] = "range_not_reached";
            lastHeat = run.Summary;
            heatRun = null;
            nextView = 0;
        }

        private void TickHeat()
        {
            var run = heatRun;
            if (run == null) return;
            if (Time.realtimeSinceStartup < nextHeatCheck) return;
            nextHeatCheck = Time.realtimeSinceStartup + 0.1f;
            if (run.Mode != run.ExpectedMode || run.SetPoint != run.Target) { EndHeat("manual_override"); return; }
            if (!GeneralHelper.IsItemEffectivelyOwned(run.Plate) ||
                (run.Plate.parentInventory != EmporiumEntry.Instance.invElement && run.Plate.parentInventory != EmporiumEntry.Instance.showcaseElement))
            { EndHeat("owner_changed"); return; }
            if (run.Slot.childItem != run.Bottle || WaterHelper.IsEmpty(run.Bottle)) { EndHeat("vessel_changed"); return; }
            if (Time.realtimeSinceStartup-run.Started >= run.Seconds) { EndHeat("finished"); return; }
            double temp = run.Temperature;
            float now = Time.realtimeSinceStartup;
            bool inRange = temp >= run.Low && temp <= run.High;
            if (inRange && run.LastTick > 0) run.InRange += now - run.LastTick;
            run.LastTick = now;
            run.Reached |= inRange;
            run.Peak = Math.Max(run.Peak, temp);
            // Native modes: 0 off, 1 low, 2 high. High closes a large gap; the plate's own target caps it.
            int mode;
            if (run.NativeTarget) mode = temp < run.Low ? 2 : 1;
            else if (temp < run.Low - 10) mode = 2;
            else if (temp < run.Low) mode = 1;
            else if (temp >= (run.Low + run.High) / 2.0) mode = 0;
            else mode = run.ExpectedMode == 0 ? 0 : 1;
            if (!run.SetMode(mode)) EndHeat("control_unavailable");
        }

        private string HeatAction(JObject request, JObject receipt)
        {
            string mode = (string)request["mode"];
            if (mode == "stop" && heatRun != null && (string)heatRun.Summary["run_id"] == (string)request["run_id"])
                EndHeat("stopped");
            if (mode == "status" && heatRun != null && Time.realtimeSinceStartup - heatRun.Started >= heatRun.Seconds)
                EndHeat("finished");
            if (mode == "status" || mode == "stop")
            {
                var summary = heatRun?.Summary ?? lastHeat;
                if (summary == null) return "no_heat_run";
                if (mode == "stop" && (string)summary["run_id"] != (string)request["run_id"]) return "run_changed";
                receipt["heat"] = summary.DeepClone();
                if (heatRun != null)
                {
                    HeatStats(heatRun);
                    receipt["heat"] = heatRun.Summary.DeepClone();
                    if (heatRun.Slot.childItem == heatRun.Bottle) receipt["heat"]["current_c"] = heatRun.Temperature;
                }
                return "observed";
            }
            if (mode != "start") return "invalid_action";
            if (request["run_id"]?.Type == JTokenType.String && (string)request["run_id"] != (string)lastHeat?["run_id"])
                return "run_changed";
            if (heatRun != null) { receipt["heat"] = heatRun.Summary.DeepClone(); return "already_running"; }
            int low = (int)request["min_c"], high = (int)request["max_c"], seconds = (int)request["seconds"];
            if (low < 26 || high > 160 || high < low || seconds < 1) return "invalid_condition";
            if (!itemsById.TryGetValue((int)request["owner_id"],out var plate) || plate.identifier != "heating_plate" ||
                !GeneralHelper.IsItemEffectivelyOwned(plate) || (plate.parentInventory != EmporiumEntry.Instance.invElement &&
                plate.parentInventory != EmporiumEntry.Instance.showcaseElement)) return "owner_unavailable";
            if (plate.contentWindow == null || !plate.contentWindow.IsVisible()) return "window_closed";
            if (plate.contentWindow.isLocked || GeneralHelper.IsItemLocked(plate) || Interactable.isPaused ||
                (phase == "OPEN" && !CanInteractWithStock(plate))) return "locked";
            var slot = MachineHelper.GetBodyStorage(plate,1) as GameSlotInventory;
            var bottle = slot?.childItem;
            if (bottle == null || LocalId(bottle) != (int)request["vessel_id"] || WaterHelper.IsEmpty(bottle)) return "vessel_changed";
            var panels = plate.contentWindow.childElement as MachineryPanelRow;
            var modes = panels?.Panels.FirstOrDefault(p=>p.role=="control")?.content as MachineryRadioList;
            if (modes == null) return "control_unavailable";
            var run = new HeatRun { Plate=plate, Bottle=bottle, Slot=slot, Modes=modes, Low=low, High=high,
                Started=Time.realtimeSinceStartup, Seconds=seconds };
            run.ExpectedMode = run.Mode;
            if (!run.ConfigureTarget()) { receipt["target_c"]=run.SetPoint; return "target_unavailable"; }
            run.Summary = new JObject { ["status"]="running", ["run_id"]=request["command_id"], ["owner_id"]=LocalId(plate),
                ["vessel_id"]=LocalId(bottle), ["min_c"]=low, ["max_c"]=high, ["seconds"]=seconds,
                ["target_c"]=run.Target, ["strategy"]=run.NativeTarget ? "native_target" : "low_off" };
            heatRun = run;
            nextHeatCheck = 0;
            TickHeat();
            receipt["heat"] = (heatRun?.Summary ?? lastHeat).DeepClone();
            return heatRun == null ? (string)lastHeat["status"] : "started";
        }
    }
}
