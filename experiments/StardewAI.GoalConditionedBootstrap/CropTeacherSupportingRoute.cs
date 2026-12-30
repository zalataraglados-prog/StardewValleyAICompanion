using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;

namespace StardewAI.GoalConditionedBootstrap;

// Consumes original route evidence; it neither plans nor executes another action.
public sealed partial class CropTeacherSupportingRoute : ICropTeacherSupportingTransition
{
    private readonly CropTeacherSupportingRebind? rebind;
    private readonly CropTeacherRetainedInputs? inputs;
    private CropTeacherRetainedInputs? connectorFiles;
    private KeyValuePair<string, string>? connectorRequest;
    private readonly CropTeacherSiteNativeTransition? nativeSiteApproach;

    private CropTeacherSupportingRoute(string runRequestPath, string sourcePath, string ledgerPath,
        IReadOnlyCollection<string> commitmentIds, MoneyRevenueCropNativeLifecycleTransitionRequest transition, string stepId,
        string? verifiedHopTarget = null, MoneyRevenueCropPlantingTile? siteApproachTarget = null, string? siteObservationPath = null)
    {
        var paths = new[] { runRequestPath, sourcePath, ledgerPath, transition.QueuePath, transition.BeforeSnapshotPath,
            transition.ExecutionReceiptPath, transition.AfterSnapshotPath }.Concat(siteObservationPath is null ? Array.Empty<string>() : new[] { siteObservationPath }).Select(Path.GetFullPath)
            .Distinct(CropTeacherSeedTransferNativeOutcome.PathComparer).ToArray();
        // Retain only these explicit phase inputs. A fresh validation below also checks CAS blob content.
        using var reads = InvocationReadSession.Start(paths);
        inputs = new(paths);
        var data = CropTeacherSupportingSource.Read(runRequestPath, sourcePath, ledgerPath, commitmentIds, stepId);
        var finalTarget = MoneyRevenueCropNativeLifecycleProofBuilder.SupportingRouteTarget(data.Snapshot, transition.TransitionKind, data.CropLocation);
        var after = MoneyRevenueCropNativeLifecycleProofBuilder.VerifyPreparedRoute(data.Snapshot, transition,
            data.CropLocation, verifiedHopTarget, RetainConnectorCollection);
        SiteApproachTarget = siteApproachTarget;
        if (IsSiteApproach)
            Require(MoneyRevenueCropSeedAcquisitionProofBuilder.ReadInt(after, "player", "tile_x") == siteApproachTarget!.TileX &&
                    MoneyRevenueCropSeedAcquisitionProofBuilder.ReadInt(after, "player", "tile_y") == siteApproachTarget.TileY,
                "Owned site approach did not reach its exact selected stand.");
        RouteTargetReached = !IsSiteApproach && (verifiedHopTarget is null || verifiedHopTarget == finalTarget);
        rebind = new(after, data.Ledger, stepId, ValidateInputsUnchanged, "Crop supporting route");
        AfterSnapshotPath = Path.GetFullPath(transition.AfterSnapshotPath);
        ValidateInputsUnchanged();
    }

    public static CropTeacherSupportingRoute Open(string runRequestPath, string sourcePath, string ledgerPath,
        IReadOnlyCollection<string> commitmentIds, MoneyRevenueCropNativeLifecycleTransitionRequest transition, string stepId) =>
        new(runRequestPath, sourcePath, ledgerPath, commitmentIds, transition, stepId);

    public string AfterSnapshotPath { get; }
    public bool RouteTargetReached { get; }
    public bool IsSiteApproach => SiteApproachTarget is not null;
    public bool UsesNativeActionEffects => nativeSiteApproach is not null;
    public MoneyRevenueCropPlantingTile? SiteApproachTarget { get; }
    public StrategyCommitmentLedger BaseLedger => nativeSiteApproach?.BaseLedger ?? rebind!.BaseLedger;
    public bool NativeCropLifecycleVerified => false;
    public bool FormalProductTrainingAuthorized => false;
    public IReadOnlyDictionary<string, string> InputHashes => nativeSiteApproach?.InputHashes ??
        (connectorRequest is { } blob ? inputs!.ReadHashes().Concat(connectorFiles!.ReadHashes()).Append(blob)
            .ToDictionary(row => row.Key, row => row.Value, CropTeacherSeedTransferNativeOutcome.PathComparer) : inputs!.ReadHashes());

    private void RetainConnectorCollection(VerifiedNativeActionFrame frame)
    {
        var original = inputs!.ReadHashes();
        var extra = frame.SourcePaths.Where(row => row.Key != "request_gzip" && !original.ContainsKey(row.Value))
            .Select(row => row.Value).ToArray();
        connectorFiles = new(extra);
        connectorRequest = new(frame.SourcePaths["request_gzip"], frame.SourceSha256["request_gzip"]);
        var hashes = InputHashes;
        foreach (var (role, path) in frame.SourcePaths)
            Require(hashes[path] == frame.SourceSha256[role], "Connector collection artifact changed during verification.");
    }

    public void ValidateInputsUnchanged()
    {
        if (nativeSiteApproach is not null) nativeSiteApproach.ValidateInputsUnchanged();
        else inputs!.Validate();
        if (connectorRequest is { } blob)
        {
            connectorFiles!.Validate();
            using var fresh = InvocationReadSession.Start(Array.Empty<string>(), enabled: false);
            CropTeacherRetainedInputs.RequireRegularInput(blob.Key);
            Require(CurrentTeacherFrontierSupport.HashFile(blob.Key) == blob.Value,
                "Connector collection original compressed request changed.");
        }
    }
    public ReservationPortfolioCommitRequest RebindRequest => nativeSiteApproach?.RebindRequest ?? rebind!.Request;
    public StrategyCommitmentLedger VerifyRebindReply(ReservationPortfolioCommitResult reply) => nativeSiteApproach is not null
        ? nativeSiteApproach.VerifyRebindReply(reply) : rebind!.VerifyReply(reply);
}
