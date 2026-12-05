using System.Text.Json.Nodes;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<ManagedCropControl> BuildCropTeacherOwnedToolSupplyAsync(HttpClient http,
        LiveTrainingOptions options, int iteration, CropTeacherManagedSeedOwner owner,
        string sourcePath, JsonObject before, CropTeacherControlQueueBuildResult site)
    {
        var artifacts = new CropSeedRuntimeArtifacts(new Dictionary<string, string>());
        var snapshot = artifacts.Read<SnapshotEnvelope>(sourcePath);
        var ledger = artifacts.Read<StrategyCommitmentLedger>(owner.CurrentLedgerPath);
        var sitePlan = artifacts.Read<StardewAI.GoalConditionedBootstrap.MoneyRevenueCropSitePreparationPlan>(site.ModelPlanPath);
        artifacts.Pin(site.BeforeSnapshotPath);
        if (CropTeacherRequiredToolSupply.MissingSiteTool(sitePlan) != site.RequiredToolKind ||
            sitePlan.PreparationStateHash != site.StateHash || sitePlan.PreparationSnapshotPath != site.BeforeSnapshotPath)
            throw new InvalidDataException("crop_teacher_tool_supply_site_requirement_drifted");
        var prepared = CropTeacherRequiredToolSupply.SelectTransfer(snapshot, ledger, site.RequiredToolKind);
        await IngestCropTeacherManagedSnapshotAsync(http, options, sourcePath, artifacts, snapshot).ConfigureAwait(false);
        var prefix = CropTeacherArtifactPrefix(options, iteration, "required-tool");
        var planPath = prefix + "-plan.json";
        var rankingPath = prefix + "-ranking.json";
        var ranking = new JsonObject
        {
            ["ranked_event_candidates"] = JsonSerializer.SerializeToNode(new[] { prepared.Candidate }, JsonOptions),
            ["required_tool_kind"] = site.RequiredToolKind,
            ["site_preparation_plan_path"] = site.ModelPlanPath,
            ["teacher_preference_label_eligible"] = false,
            ["formal_product_training_authorized"] = false
        };
        await WriteTypedJsonAsync(planPath, prepared.Plan).ConfigureAwait(false);
        await WriteJsonAsync(rankingPath, ranking).ConfigureAwait(false);
        var lease = SelectedQueueDecisionLease.CreateFromPlan(prepared.Plan, ranking);
        var selection = new CropTeacherDailySelection(ReadSnapshotEnvelopeInt(before, "time", "total_days"),
            prepared.Plan.GoalId, lease, new HashSet<string>(StringComparer.Ordinal), planPath, rankingPath)
            { SourceSnapshotPath = sourcePath };
        var decision = new CropTeacherSharedTransferDecision(sourcePath, planPath, rankingPath, 0, Array.Empty<string>())
            { OriginalLedgerPath = owner.CurrentLedgerPath };
        artifacts.Validate();
        var operation = await owner.AdmitSharedTransferPreparationAsync(decision, prepared.Request,
            Path.Combine(options.SnapshotDir, $"execution-{iteration:D4}.json"),
            Path.Combine(options.SnapshotDir, $"after-snapshot-{iteration:D4}.json"),
            Path.Combine(owner.EvidenceDirectory, $"required-tool-source-{iteration:D4}")).ConfigureAwait(false);
        var source = await owner.PrepareSharedTransferAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (current, output) => CompileCropTeacherSelectedSaleStockAsync(http, options, operation, current, output)).ConfigureAwait(false);
        var queue = artifacts.Read<JsonObject>(source.QueuePath);
        return new(StandardResult(queue, planPath, rankingPath, sourcePath, before,
            snapshot.StateHash, options, interruptKind: "crop_teacher_required_tool_supply", snapshotProfile: "full"), operation)
            { SharedSelection = selection };
    }
}
