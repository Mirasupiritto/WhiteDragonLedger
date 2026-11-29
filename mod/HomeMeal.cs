using Newtonsoft.Json.Linq;

namespace WhiteDragon.Ledger
{
    internal static class HomeMeal
    {
        internal static bool IsMeal(string kind) => kind == "ai_deepseek_home_meal" || kind == "ai_deepseek_bento";

        internal static JObject Read()
        {
            int day = StoreStation.Instance.dayCounter;
            int table = ModHelper.GetModDataInt("ai.emporium", "ds1_build_home_meal_eaten_day", -1);
            int packed = Value("packed_day", -2);
            if (packed == -2 && Value("eaten_day") != table) packed = Value("eaten_day");
            var result = new JObject {
                ["table_eaten_today"] = table == day, ["packed_eaten_today"] = packed == day,
                ["hot_meal_active"] = Value("buff_day") == day && Value("remaining", 0) > 0 || Value("next_buff_day") == day,
                ["next_day_buff"] = Value("next_buff_day") == day + 1
            };
            if (table == day) result["table_limit_text"] = HomeUI.Localized("ds.meal.already");
            return result;
        }

        private static int Value(string key, int fallback = -1) =>
            ModHelper.GetModDataInt("ai.emporium", "ds1_meal_" + key, fallback);
    }
}
