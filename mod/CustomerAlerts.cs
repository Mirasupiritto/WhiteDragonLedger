using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private JObject visitCustomerAlert;
        private string lastAlertCustomer;
        private JObject lastVisibleAlert;
        private int lastVisibleWindow;
        private float customerAlertPollAfter;

        private bool CustomerAlertsEnabled => visitId != null && InventorySorting.ItemDetailsCompatEnabled && FindItemDetailsMod() != null;

        private bool DescribePendingCustomerAlert(JObject receipt)
        {
            if (!CustomerAlertsEnabled || Time.time >= customerAlertPollAfter) return false;
            receipt["customer_alert_pending"] = true;
            if (Time.timeScale == 0f || Interactable.isPaused)
            {
                receipt["reason"] = "game_paused";
                receipt["retry_when"] = "game_resumed";
            }
            return true;
        }

        private JObject ObserveCustomerAlert()
        {
            if (CustomerAlertsEnabled)
            {
                var alert = ItemDetailsCustomerAlerts.Read(merchant.displayName, out int windowId);
                bool newlyVisible = alert != null && (windowId != lastVisibleWindow || !JToken.DeepEquals(alert, lastVisibleAlert));
                lastAlertCustomer = merchant.displayName;
                lastVisibleWindow = windowId;
                lastVisibleAlert = alert;
                if (newlyVisible)
                {
                    visitCustomerAlert = (JObject)alert.DeepClone();
                    visitCustomerAlert["visit"] = visitId;
                }
                if (visitCustomerAlert != null) return visitCustomerAlert;
            }
            else
            {
                visitCustomerAlert = null;
                // During a vacant counter keep the outgoing snapshot until we observe its window close.
                if (lastVisibleAlert != null && (!InventorySorting.ItemDetailsCompatEnabled ||
                    ItemDetailsCustomerAlerts.Read(lastAlertCustomer, out _) == null)) lastVisibleAlert = null;
            }

            if (visitId == null || merchant == null || !PlayerStore.Instance.isClientArrived) return null;
            bool wanted = merchant.isWanted && !merchant.isStealthWanted;
            bool augmented = merchant.isAug;
            if (!wanted && !augmented) return null;
            return new JObject { ["source"]="native", ["visit"]=visitId, ["wanted"]=wanted, ["augmented"]=augmented,
                ["title"]=wanted && augmented ? "通緝犯 · 改造體顧客" : wanted ? "通緝犯" : "改造體顧客",
                ["lines"]=new JArray(merchant.displayName) };
        }
    }
}
