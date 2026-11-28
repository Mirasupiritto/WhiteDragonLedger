using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WhiteDragon.Ledger
{
    public sealed partial class InventoryObserver
    {
        private JObject visitCustomerAlert;
        private int? lastCustomerAlertWindow;
        private float customerAlertPollAfter;

        private bool CustomerAlertsEnabled => visitId != null && InventorySorting.ItemDetailsCompatEnabled && FindItemDetailsMod() != null;

        private JObject ObserveCustomerAlert()
        {
            if (CustomerAlertsEnabled)
            {
                if (visitCustomerAlert != null) return visitCustomerAlert;
                var alert = ItemDetailsCustomerAlerts.Read(merchant.displayName, out int windowId);
                if (alert != null && windowId != lastCustomerAlertWindow)
                {
                    lastCustomerAlertWindow = windowId;
                    alert["visit"] = visitId;
                    return visitCustomerAlert = alert;
                }
            }
            else visitCustomerAlert = null;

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
