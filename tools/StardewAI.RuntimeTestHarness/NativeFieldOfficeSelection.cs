namespace StardewAI.RuntimeTestHarness;

internal static class NativeFieldOfficeSelection
{
    // InventoryMenu lifts the original item. ConsumeStack returns it with one less, or null.
    private static bool Matches(object? source, object? item, int? stack, int? expected) =>
        source is not null && (expected == 0
            ? item is null
            : expected > 0 && ReferenceEquals(source, item) && stack == expected);

    public static bool OnCursor(object? source, object? held, int? heldStack, object? slot, int? expected) =>
        slot is null && Matches(source, held, heldStack, expected);

    public static bool Returned(object? source, object? held, object? slot, int? slotStack, int? expected) =>
        held is null && Matches(source, slot, slotStack, expected);

    public static bool FitsExhibit(string qualifiedItemId, int piece) => piece switch
    {
        0 or 2 => qualifiedItemId == "(O)823",
        1 => qualifiedItemId == "(O)824",
        3 => qualifiedItemId == "(O)822",
        4 => qualifiedItemId == "(O)821",
        5 => qualifiedItemId == "(O)820",
        6 or 7 => qualifiedItemId == "(O)826",
        8 => qualifiedItemId == "(O)825",
        9 => qualifiedItemId == "(O)827",
        10 => qualifiedItemId == "(O)828",
        _ => false
    };

    public static bool OwnQuestion(object? expected, object? current, bool scripted, bool callback) =>
        expected is not null && ReferenceEquals(expected, current) && !scripted && !callback;
}
