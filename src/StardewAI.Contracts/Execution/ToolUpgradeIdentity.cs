using System;

namespace StardewAI.Contracts.Execution;

// ConventionalUpgradeFrom and ShopBuilder.RequireToolId can use either
// spelling. A suffix from another registry is never a tool identity.
public static class ToolUpgradeIdentity
{
    public static bool IsPair(string? itemId, string? qualifiedId) =>
        !string.IsNullOrWhiteSpace(itemId) && !itemId!.StartsWith("(", StringComparison.Ordinal) &&
        qualifiedId == "(T)" + itemId;

    public static bool Matches(string? required, string? itemId, string? qualifiedId) =>
        IsPair(itemId, qualifiedId) && (required == itemId || required == qualifiedId);
}
