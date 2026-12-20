using System.Collections.Generic;

namespace StardewAI.Core.Infrastructure;

internal static class RecurringCraftInputs
{
    // 1.6.15 runtime dependency graph joined to Data/Objects. Follow exact
    // item -> crafting_recipe -> single object output for fertilizer (-19),
    // bait (-21), tackle (-22) and seeds (-74). Distinct output IDs per input;
    // exclude category matchers, random choices, cooking and durable equipment.
    // This is use diversity, not a claim that a recipe is learned or scheduled.
    private static readonly Dictionary<(string Item, int Category), string[]> Outputs = new()
    {
        [("(O)114", 0)] = ["499"],
        [("(O)16", -81)] = ["495"],
        [("(O)18", -81)] = ["495"],
        [("(O)20", -81)] = ["495"],
        [("(O)22", -81)] = ["495"],
        [("(O)292", -74)] = ["MysticTreeSeed"],
        [("(O)309", -74)] = ["MysticTreeSeed"],
        [("(O)310", -74)] = ["MysticTreeSeed"],
        [("(O)311", -74)] = ["MysticTreeSeed"],
        [("(O)330", -16)] = ["371", "885", "920"],
        [("(O)334", -15)] = ["691", "694", "877"],
        [("(O)335", -15)] = ["686", "687", "691", "703", "SonarBobber"],
        [("(O)336", -15)] = ["691", "693"],
        [("(O)337", -15)] = ["919"],
        [("(O)338", -15)] = ["SonarBobber"],
        [("(O)388", -16)] = ["251", "695"],
        [("(O)390", -16)] = ["370", "371", "805", "920"],
        [("(O)396", -79)] = ["496"],
        [("(O)398", -79)] = ["496"],
        [("(O)402", -80)] = ["496"],
        [("(O)404", -81)] = ["497"],
        [("(O)406", -79)] = ["497"],
        [("(O)408", -81)] = ["497"],
        [("(O)410", -79)] = ["497"],
        [("(O)412", -81)] = ["498"],
        [("(O)414", -79)] = ["498"],
        [("(O)416", -81)] = ["498"],
        [("(O)418", -80)] = ["498"],
        [("(O)428", -26)] = ["687"],
        [("(O)684", -28)] = ["685", "774", "908"],
        [("(O)685", -21)] = ["DeluxeBait"],
        [("(O)709", -16)] = ["695"],
        [("(O)725", -27)] = ["466"],
        [("(O)726", -27)] = ["465"],
        [("(O)766", -28)] = ["695", "774"],
        [("(O)768", -28)] = ["877", "918"],
        [("(O)770", -74)] = ["885"],
        [("(O)771", -16)] = ["251", "774", "805", "920"],
        [("(O)881", -15)] = ["466", "918", "ChallengeBait"],
        [("(O)909", -15)] = ["908", "918"],
        [("(O)92", -81)] = ["368", "369", "694", "877", "885", "919"],
        [("(O)Moss", -16)] = ["465", "ChallengeBait", "DeluxeBait"],
    };

    internal static int OutputCount(string version, string qualifiedItemId, int? category) =>
        version == "1.6.15" && category is int value && Outputs.TryGetValue((qualifiedItemId, value), out var outputs)
            ? outputs.Length : 0;
}
