using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;

static partial class Program
{
    private readonly record struct DialogueExecutionParameters(
        string ExpectedDialogueKey,
        string DialogueResponseKey,
        string ExpectedShopId)
    {
        internal static DialogueExecutionParameters Read(JsonObject? item) => new(
            ExpectedDialogueKey: ReadQueueParameterString(item, TrainingExecutionParameterBindings.Dialogue.ExpectedDialogueKey),
            DialogueResponseKey: ReadQueueParameterString(item, TrainingExecutionParameterBindings.Dialogue.DialogueResponseKey),
            ExpectedShopId: ReadQueueParameterString(item, TrainingExecutionParameterBindings.Dialogue.ExpectedShopId));

        internal void ApplyTo(TrainingExecutionRequest request)
        {
            if (!string.IsNullOrWhiteSpace(ExpectedDialogueKey))
                request.ExpectedDialogueKey = ExpectedDialogueKey;
            if (!string.IsNullOrWhiteSpace(DialogueResponseKey))
                request.DialogueResponseKey = DialogueResponseKey;
            if (!string.IsNullOrWhiteSpace(ExpectedShopId))
                request.ExpectedShopId = ExpectedShopId;
        }
    }

    private readonly record struct MiningExecutionParameters(
        int? ExpectedMineLevelDelta,
        int? ExpectedMineLevelAfter,
        int? BombSlotIndex,
        string BombQualifiedItemId,
        int? BombRadiusTiles,
        int? EscapeTileX,
        int? EscapeTileY,
        int? ExpectedBombObjectHits,
        int? ExpectedBombMonsterHits)
    {
        internal static MiningExecutionParameters Read(JsonObject? item) => new(
            ExpectedMineLevelDelta: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.ExpectedMineLevelDelta),
            ExpectedMineLevelAfter: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.ExpectedMineLevelAfter),
            BombSlotIndex: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.BombSlotIndex),
            BombQualifiedItemId: ReadQueueParameterString(item, TrainingExecutionParameterBindings.Mining.BombQualifiedItemId),
            BombRadiusTiles: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.BombRadiusTiles),
            EscapeTileX: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.EscapeTileX),
            EscapeTileY: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.EscapeTileY),
            ExpectedBombObjectHits: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.ExpectedBombObjectHits),
            ExpectedBombMonsterHits: ReadQueueParameterInt(item, TrainingExecutionParameterBindings.Mining.ExpectedBombMonsterHits));

        internal void ApplyTo(TrainingExecutionRequest request)
        {
            request.ExpectedMineLevelDelta = ExpectedMineLevelDelta;
            request.ExpectedMineLevelAfter = ExpectedMineLevelAfter;
            request.BombSlotIndex = BombSlotIndex;
            request.BombQualifiedItemId = BombQualifiedItemId;
            request.BombRadiusTiles = BombRadiusTiles;
            request.EscapeTileX = EscapeTileX;
            request.EscapeTileY = EscapeTileY;
            request.ExpectedBombObjectHits = ExpectedBombObjectHits;
            request.ExpectedBombMonsterHits = ExpectedBombMonsterHits;
        }
    }
}
