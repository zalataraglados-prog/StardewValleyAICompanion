namespace StardewAI.Contracts.Execution;

// Only menus which can be dismissed without making a choice or consuming an item.
public static class NativeMenuClosePolicy
{
    // The calendar uses the same menu class. Never infer acceptance from the menu name.
    public static bool IsAcceptedDailyBoard(bool? dailyQuestBoard, bool? acceptedToday) =>
        dailyQuestBoard == true && acceptedToday == true;

    public static bool IsSafeCloseMenuType(string type) =>
        type is "GameMenu" or "InventoryMenu" or "QuestLog" or "MapPage" or
            "ProfileMenu" or "ShopMenu" or "SpecialOrdersBoard";
}
