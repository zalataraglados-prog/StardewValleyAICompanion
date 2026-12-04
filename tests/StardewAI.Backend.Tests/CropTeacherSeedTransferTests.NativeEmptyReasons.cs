using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedTransferTests
{
    [Theory]
    [InlineData("native_success", true)]
    [InlineData("wrong_primitive", false)]
    [InlineData("wrong_option", false)]
    [InlineData("blocked", false)]
    [InlineData("no_facts", false)]
    [InlineData("null_reasons", false)]
    public async Task OriginalNativeTransferMayReportNoFailureReasonsButStillRequiresVerifiedFacts(string change, bool accepted)
    {
        using var f = new SharedTransferReturnFixture();
        await f.Build();
        var receipt = JsonSerializer.Deserialize<QueueExecutionReceiptEnvelope>(File.ReadAllText(f.Transition.ExecutionReceiptPath), JsonOptions)!;
        var queue = JsonSerializer.Deserialize<ActionQueueEnvelope>(File.ReadAllText(f.Transition.QueuePath), JsonOptions)!;
        var step = Assert.Single(receipt.StepResults);
        step.PrimitiveVerificationReasons = Array.Empty<string>();
        switch (change)
        {
            case "wrong_primitive": step.PrimitiveKind = "move_to_tile"; break;
            case "wrong_option": step.OptionId = "executor.water_crop"; break;
            case "blocked": step.Status = "blocked"; break;
            case "no_facts": step.ChangedFacts = JsonSerializer.SerializeToElement(Array.Empty<object>()); break;
            case "null_reasons": step.PrimitiveVerificationReasons = null!; break;
        }
        var type = typeof(MoneyRevenueCropNativeLifecycleProofBuilder).Assembly.GetType(
            "StardewAI.GoalConditionedBootstrap.QueueExecutionReceiptValidator")!;
        var reasons = (string[])type.GetMethod("Validate", BindingFlags.Static | BindingFlags.Public)!.Invoke(null,
            [queue, f.Files.Before, receipt, f.Files.After, f.Transition.RunId, f.Transition.ExecutorVersion,
                f.Transition.SelectedCandidateId, queue.StateHash, false])!;
        Assert.Equal(accepted, reasons.Length == 0);
        if (!accepted) Assert.Contains("queue_execution_receipt_step_not_verified:0", reasons);
    }
}
