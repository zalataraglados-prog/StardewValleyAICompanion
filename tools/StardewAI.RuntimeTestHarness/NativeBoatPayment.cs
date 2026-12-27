namespace StardewAI.RuntimeTestHarness;

internal static class NativeBoatPayment
{
    // Same order and fixed ticket contract as the boat access projection.
    public static string? NextAction(bool machine, bool hull, bool anchor, bool fixedReceived, bool fixedPending)
    {
        if (fixedReceived || fixedPending)
            return fixedReceived && machine && hull && anchor ? "WillyBoatTicket" : null;
        if (!machine)
            return "WillyBoatDonateBatteries";
        if (!hull)
            return "WillyBoatDonateHardwood";
        return !anchor ? "WillyBoatDonateIridium" : null;
    }

    public static bool CanPay(int price, int before, int now) =>
        price == 1000 && now == before && now >= price;

    public static bool CanDonate(int required, int before, int now,
        (int Slot, int Stack, int Quality)[] initial, (int Slot, int Stack, int Quality)[] current) =>
        required > 0 && now == before && now >= required && current.SequenceEqual(initial) &&
        current.All(row => row.Slot >= 0 && row.Stack > 0) && current.Sum(row => row.Stack) == now;
}
