namespace StardewAI.RuntimeTestHarness;

internal static class NativeMuseumDonation
{
    public static bool OwnsMenu(object museum, Delegate? highlight, Delegate? exit, bool held) =>
        held && BelongsTo(highlight, museum, "isItemSuitableForDonation") &&
        BelongsTo(exit, museum, "OnDonationMenuClosed");

    private static bool BelongsTo(Delegate? callback, object owner, string method) =>
        callback is not null && ReferenceEquals(callback.Target, owner) &&
        callback.Method.Name == method && callback.GetInvocationList().Length == 1;

    // ConsumeStack returns null for the last piece, otherwise the original stack.
    public static bool MatchesSlot(object source, object? current, int? stack, int remaining) =>
        remaining == 0 ? current is null :
        remaining > 0 && ReferenceEquals(source, current) && stack == remaining;

    public static bool MatchesPiece(object? picked, object? held, int? count, int? quality, int expectedQuality) =>
        picked is not null && ReferenceEquals(picked, held) && count == 1 && quality == expectedQuality;
}
