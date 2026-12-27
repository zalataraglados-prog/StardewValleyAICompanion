using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;
using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed class FieldOfficeDonationMainlineTests
{
    [Theory]
    [InlineData("(O)823", 0, 2)]
    [InlineData("(O)823", 2, 1)]
    [InlineData("(O)826", 7, 1)]
    [InlineData("(O)826", 6, 3)]
    public void DuplicateFossilsKeepTheirChosenExhibitAndExactSource(string id, int piece, int stack)
    {
        Assert.True(NativeFieldOfficeSelection.FitsExhibit(id, piece));
        Assert.False(NativeFieldOfficeSelection.FitsExhibit(id == "(O)823" ? "(O)826" : "(O)823", piece));
        var source = new object();
        var other = new object();
        Assert.True(NativeFieldOfficeSelection.OnCursor(source, source, stack, null, stack));
        Assert.False(NativeFieldOfficeSelection.OnCursor(source, other, stack, null, stack));
        Assert.False(NativeFieldOfficeSelection.OnCursor(source, source, stack + 1, null, stack));
        Assert.False(NativeFieldOfficeSelection.OnCursor(source, source, stack, other, stack));
        var remainder = stack == 1 ? null : source;
        Assert.True(NativeFieldOfficeSelection.OnCursor(source, remainder, stack - 1, null, stack - 1));
        Assert.True(NativeFieldOfficeSelection.Returned(source, null, remainder, stack - 1, stack - 1));
        Assert.False(NativeFieldOfficeSelection.Returned(source, null, other, stack - 1, stack - 1));
        Assert.False(NativeFieldOfficeSelection.Returned(source, other, remainder, stack - 1, stack - 1));
    }

    [Fact]
    public void OfficeQuestionsCannotBeReplacedByAnotherPromptOrCallback()
    {
        var question = new object();
        Assert.True(NativeFieldOfficeSelection.OwnQuestion(question, question, false, false));
        Assert.False(NativeFieldOfficeSelection.OwnQuestion(question, new object(), false, false));
        Assert.False(NativeFieldOfficeSelection.OwnQuestion(question, question, true, false));
        Assert.False(NativeFieldOfficeSelection.OwnQuestion(question, question, false, true));
        Assert.False(NativeFieldOfficeSelection.OwnQuestion(null, null, false, false));
    }

    [Fact]
    public void ExactFossilFlowsFromTransparentCandidateToNativeExecutor()
    {
        var snapshot = Snapshot(pieceDonated: false, donatedCount: 5);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "island.field_office_donate" }, true);
        var option = Assert.Single(availability.Options);
        Assert.True(option.EventCandidates.Length == 1,
            "missing=" + string.Join(",", option.MissingStateFactors) +
            "; blocking=" + string.Join(",", option.BlockingReasons));
        var candidate = option.EventCandidates[0];

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("donate_field_office_piece", candidate.Kind);
        Assert.Equal("(O)823", candidate.QualifiedItemId);
        AssertParameter(candidate.Parameters, "target_piece_index", "0");
        AssertParameter(candidate.Parameters, "expected_completes_set", "true");
        AssertParameter(candidate.Parameters, "expected_collected_nut_key", "IslandCenterSkeletonRestored");
        AssertParameter(candidate.Parameters, "uncollected_rewards_after_json",
            "[{\"qualified_item_id\":\"(O)73\",\"stack\":6,\"quality\":0},{\"qualified_item_id\":\"(O)69\",\"stack\":1,\"quality\":0}]");

        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability), snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("donate_field_office_piece", step.Kind);
        Assert.Contains("native_FieldOfficeMenu_inventory_and_exact_holder_click_only", step.SafetyConstraints);

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.donate_field_office_piece", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("donate_field_office_piece", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void FreshCompilerRejectsPieceStateDrift()
    {
        var original = Snapshot(pieceDonated: false, donatedCount: 5);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(original, new[] { "island.field_office_donate" }, true);
        var option = Assert.Single(availability.Options);
        Assert.True(option.EventCandidates.Length == 1,
            "missing=" + string.Join(",", option.MissingStateFactors) +
            "; blocking=" + string.Join(",", option.BlockingReasons));
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability), original.StateHash);
        var drifted = Snapshot(pieceDonated: false, donatedCount: 6);
        plan.StateHash = drifted.StateHash;

        var queue = new ActionQueueCompiler().Compile(plan, drifted);

        Assert.Equal("blocked", queue.Status);
        Assert.Contains("field_office_donation_projection_drifted", Assert.Single(queue.Items).BlockingReasons);
    }

    [Fact]
    public void RollingRouteContinuationLocksInventoryItemAndPieceIdentity()
    {
        var routeItem = JsonNode.Parse("""
        {"option_id":"executor.traverse_connector","normalized_command":{"parameters":[
          {"name":"continuation.option_id","value":"island.field_office_donate"},
          {"name":"continuation.inventory_slot_index","value":"11"},
          {"name":"continuation.qualified_item_id","value":"(O)826"},
          {"name":"continuation.target_piece_index","value":"7"},
          {"name":"continuation.confirm_donation","value":"true"}
        ]}}
        """)!.AsObject();
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(routeItem);
        Assert.Equal("field_office_donation", continuation!["kind"]!.GetValue<string>());

        var ranked = JsonNode.Parse("""
        [{"option_id":"island.field_office_donate","parameters":[
          {"name":"inventory_slot_index","value":"11"},
          {"name":"qualified_item_id","value":"(O)826"},
          {"name":"target_piece_index","value":"7"},
          {"name":"confirm_donation","value":"true"}
        ]},{"option_id":"island.field_office_donate","parameters":[
          {"name":"inventory_slot_index","value":"11"},
          {"name":"qualified_item_id","value":"(O)826"},
          {"name":"target_piece_index","value":"6"},
          {"name":"confirm_donation","value":"true"}
        ]}]
        """)!.AsArray();
        var filtered = QueueReplanFilter.FilterRankedCandidates(ranked, continuation);
        Assert.Single(filtered);

        var terminal = JsonNode.Parse("""
        {"option_id":"executor.donate_field_office_piece","normalized_command":{"parameters":[
          {"name":"inventory_slot_index","value":"11"},
          {"name":"qualified_item_id","value":"(O)826"},
          {"name":"target_piece_index","value":"7"}
        ]}}
        """)!.AsObject();
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
    }

    [Fact]
    public void CapabilityAndRuntimeSourcesOwnOneNativeMutationPath()
    {
        foreach (var optionId in new[] { "island.field_office_donate", "executor.donate_field_office_piece" })
        {
            var capability = OptionCapabilityRegistrySource.GetRequired(optionId);
            Assert.Equal(new[] { "EVD-302" }, capability.ReadEvidenceIds);
            Assert.Equal(new[] { "EVD-302" }, capability.RuntimeEvidenceIds);
            Assert.False(PendingSemanticActionCatalog.TryGet(optionId, out _));
        }
        Assert.False(PendingSemanticActionCatalog.TryGet("island.field_office_survey", out _));

        var runtime = File.ReadAllText(FindRepositoryFile("tools", "StardewAI.RuntimeTestHarness", "ModEntry.FieldOffice.cs"));
        Assert.Contains("FieldOfficeDesk", runtime, StringComparison.Ordinal);
        Assert.Contains("answerDialogue(response)", runtime, StringComparison.Ordinal);
        Assert.Contains("FieldOfficeMenu", runtime, StringComparison.Ordinal);
        Assert.Contains("pieceHolders", runtime, StringComparison.Ordinal);
        Assert.Contains("receiveLeftClick", runtime, StringComparison.Ordinal);
        Assert.Contains("QuestionWaitTicks", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("active.ElapsedTicks < 240", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("piecesDonated[piece] =", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("uncollectedRewards.Add", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("MarkCollectedNut", runtime, StringComparison.Ordinal);
    }

    private static SnapshotEnvelope Snapshot(bool pieceDonated, int donatedCount) =>
        DonationTestSources.FieldOffice(pieceDonated, donatedCount);

    private static void AssertParameter(StardewAI.Contracts.Execution.SmallModelActionParameter[] parameters, string name, string value) =>
        Assert.Contains(parameters, parameter => parameter.Name == name && parameter.Value == value);

    private static string FindRepositoryFile(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException("Repository file not found.", Path.Combine(parts));
    }

}
