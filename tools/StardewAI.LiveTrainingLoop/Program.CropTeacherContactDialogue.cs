using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<ManagedCropControl?> TryPrepareManagedContactDialogueAsync(HttpClient http,
        LiveTrainingOptions options, int iteration, CropTeacherManagedSeedOwner owner, SnapshotEnvelope snapshot,
        JsonObject fresh)
    {
        if (!BoundContactDialogue.IsDialogueBox(snapshot) || SafeSpeakerlessDialogueRecovery.HasSafeSpeakerlessDialogue(snapshot))
            return null;
        var artifacts = new CropSeedRuntimeArtifacts(new Dictionary<string, string>());
        var path = owner.CurrentSnapshotPath;
        var before = artifacts.Read<JsonObject>(path);
        if (HasPriorityStoryEventInterrupt(before) || owner.LastAcceptedContact(snapshot.StateHash) is not { } contact)
            return null;

        // The accepted frame is the only compilation authority. A newer live
        // observation can veto the close, never stand in for that frame.
        var observed = fresh.Deserialize<SnapshotEnvelope>(JsonOptions)!;
        var speaker = BoundContactDialogue.Match(contact, snapshot, observed);
        if (speaker is null || HasPriorityStoryEventInterrupt(fresh))
            throw new InvalidDataException("Managed contact dialogue changed or requires player input.");
        artifacts.Pin(owner.CurrentLedgerPath);
        await IngestCropTeacherManagedSnapshotAsync(http, options, path, artifacts, snapshot).ConfigureAwait(false);
        var original = await BuildManagedContactCloseAsync(http, options, iteration, path, before, snapshot.StateHash,
            speaker).ConfigureAwait(false);
        return await PrepareCropTeacherOwnedSelectedInterruptAsync(http, options, iteration, owner, artifacts,
            snapshot, path, before, original, "recovery.stabilize_day", "contact-close").ConfigureAwait(false);
    }

    private static async Task<CropTeacherControlQueueBuildResult> BuildManagedContactCloseAsync(HttpClient http,
        LiveTrainingOptions options, int iteration, string path, JsonObject before, string hash, string speaker)
    {
        var built = await BuildQueueFromDailyPlanAsync(http, options, hash, Array.Empty<JsonObject>(),
            ["recovery.stabilize_day"], [Parameter(BoundContactDialogue.ParameterName, speaker)],
            candidateKindOverride: StageOneMandatoryMenuRecovery.CloseMenuKind,
            candidateIdOverride: "recovery:close_blocking_menu", maxCandidatesOverride: 1, goalIdOverride: "daily.closed_loop")
            .ConfigureAwait(false);
        RequireCompiledQueue(built.Queue, ["executor.close_menu"], 1, "managed_contact_dialogue_close_invalid");
        if (ReadQueueParameterString(ExecutableQueueItems(built.Queue).Single(), BoundContactDialogue.ParameterName) != speaker)
            throw new InvalidDataException("Managed close lost its original dialogue speaker.");
        var prefix = CropTeacherArtifactPrefix(options, iteration, "contact-close");
        var plan = prefix + "-plan.json";
        var ranking = prefix + "-ranking.json";
        await WritePortfolioJournalFileAsync(plan, built.Plan.ToJsonString(JsonOptions)).ConfigureAwait(false);
        await WritePortfolioJournalFileAsync(ranking, built.Ranking.ToJsonString(JsonOptions)).ConfigureAwait(false);
        return StandardResult(built.Queue, plan, ranking, path, before, hash, options, "managed_contact_close");
    }
}
