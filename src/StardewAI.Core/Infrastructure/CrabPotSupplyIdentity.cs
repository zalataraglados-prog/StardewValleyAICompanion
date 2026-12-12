using System.Linq;
using StardewAI.Contracts.Training;

namespace StardewAI.Core.Infrastructure;

// A supply purchase keeps its fishing objective; it is not itself a catch.
public static class CrabPotSupplyIdentity
{
    public const string OptionId = "fishing.collect_crab_pots";
    public const string KindParameter = "continuation.crab_pot_supply_kind";

    public static bool Matches(PolicyEventCandidatePrediction candidate)
    {
        if (candidate.OptionId != OptionId)
            return false;
        var kinds = candidate.Parameters.Where(p => p.Name == KindParameter).Take(2).ToArray();
        return kinds.Length == 1 &&
            Matches(candidate.OptionId, candidate.ShopId, candidate.QualifiedItemId, kinds[0].Value);
    }

    public static bool Matches(string? option, string? shop, string? product, string? kind) =>
        option == OptionId && shop == "FishShop" &&
        (product, kind) is ("(O)685", "bait") or ("(O)710", "crab_pot");
}
