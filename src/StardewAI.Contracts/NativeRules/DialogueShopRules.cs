using System;

namespace StardewAI.Contracts.NativeRules;

/// <summary>Vanilla 1.6.15 action aliases and case-sensitive dialogue responses.</summary>
public sealed class DialogueShopRules
{
    private static readonly DialogueShopRules[] Shops =
    {
        new("Blacksmith", "Clint", "Blacksmith", "Shop"),
        new("Carpenter", "Robin", "carpenter", "Shop"),
        new("AnimalShop", "Marnie", "Marnie", "Supplies", "Marnie"),
        new("AdventureShop", "Marlon", "adventureGuild", "Shop", "AdventureGuild", allowsDirectOpen: true)
    };

    private DialogueShopRules(string shopId, string ownerNpc, string dialogueKey, string responseKey,
        string? alias = null, bool allowsDirectOpen = false)
    {
        ShopId = shopId;
        OwnerNpc = ownerNpc;
        DialogueKey = dialogueKey;
        ResponseKey = responseKey;
        Alias = alias;
        AllowsDirectOpen = allowsDirectOpen;
    }

    private string? Alias { get; }
    public string ShopId { get; }
    public string OwnerNpc { get; }
    public string DialogueKey { get; }
    public string ResponseKey { get; }
    public bool AllowsDirectOpen { get; }

    public static DialogueShopRules? ForAction(string? action)
    {
        foreach (var shop in Shops)
            if (shop.ShopId.Equals(action, StringComparison.OrdinalIgnoreCase) ||
                shop.Alias?.Equals(action, StringComparison.OrdinalIgnoreCase) == true)
                return shop;
        return null;
    }

    public string ResolveTarget(string? requestedShopId) =>
        string.IsNullOrWhiteSpace(requestedShopId) ? ShopId : requestedShopId!;

    public static bool OpensExpectedShop(string? dialogueKey, string? responseKey, string? expectedShopId)
    {
        foreach (var shop in Shops)
            if (shop.DialogueKey == dialogueKey && shop.ResponseKey == responseKey &&
                shop.ShopId.Equals(shop.ResolveTarget(expectedShopId), StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
