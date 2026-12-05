using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;

namespace StardewAI.GoalConditionedBootstrap;

public static partial class MoneyRevenueCropSeedAcquisitionProofBuilder
{
    private static ActionQueueItem[] VerifySeedExecutionReceipt(LoadedTransition transition)
    {
        var receipt = transition.Receipt;
        // A fresh mechanical queue keeps the selected purchase, not the original route length.
        if (receipt.Status == "applied" && receipt.StepResults?.Any(step =>
                step.QueueId != transition.Queue.QueueId ||
                step.CompiledCommandStateHash != transition.Queue.StateHash) == true)
        {
            Require(PolicyTrajectoryVersionPins.IsKnownExecutor(transition.Request.ExecutorVersion),
                "Money Revenue crop seed-acquisition executor version is unknown.");
            var native = NativeExecutionActionSourceReader.ReadAppliedNativeWorkQueue(
                transition.QueuePath, transition.BeforePath, transition.ReceiptPath,
                transition.AfterPath, transition.Request.RunId, transition.Request.SelectedCandidateId,
                transition.Request.ExecutorVersion == PolicyTrajectoryVersionPins.ProductExecutor);
            var pins = new Dictionary<string, string>(native.MechanicalContinuationInputs, PathComparer);
            foreach (var frame in native.Actions)
                foreach (var (label, path) in frame.SourcePaths)
                {
                    var hash = frame.SourceSha256[label];
                    Require(!pins.TryGetValue(path, out var previous) || previous == hash,
                        "Money Revenue crop seed-acquisition source alias changed.");
                    pins[path] = hash;
                }
            transition.NativeSourceSha256 = pins;
            return native.Actions.Select(frame => frame.Item).ToArray();
        }

        var reasons = QueueExecutionReceiptValidator.ValidateContinuationSlice(
            transition.Queue, transition.Before, receipt, transition.After,
            transition.ReceiptPath, transition.Request.RunId, transition.Request.ExecutorVersion,
            transition.Request.SelectedCandidateId, transition.Before.StateHash, out var items,
            allowAppliedVerifiedProgress: true);
        Require(reasons.Length == 0,
            "Money Revenue crop support-slice queue receipt rejected: " + string.Join(",", reasons));
        return items;
    }
}
