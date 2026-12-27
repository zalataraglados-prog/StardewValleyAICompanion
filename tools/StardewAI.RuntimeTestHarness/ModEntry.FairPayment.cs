using Microsoft.Xna.Framework;
using StardewAI.Contracts.Training;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static bool FairPaymentMatches(
        TrainingExecutionRequest request, GameLocation location, StardewValley.Event festival,
        Point stand, Point interaction, string question) =>
        ReferenceEquals(Game1.currentLocation, location) && ReferenceEquals(location.currentEvent, festival) &&
        Game1.eventUp && festival.isFestival && festival.id == "festival_fall16" &&
        Game1.currentMinigame is null && Game1.player.TilePoint == stand && location.afterQuestion is null &&
        NativeFairPayment.Matches(request, question,
            location.getTileIndexAt(interaction.X, interaction.Y, "Buildings", "untitled tile sheet"),
            Game1.player.Money, Game1.player.festivalScore, Game1.player.LuckLevel);
}
