using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.LiveTrainingLoop;
using static StardewAI.Backend.Tests.CropTeacherSeedPurchaseSettlementTests;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedTransferTests
{
    [Fact]
    public async Task RequiredToolUsesOriginalManagedPreparationAndRetainsItsDispatchableDecision()
    {
        using var f = new SharedTransferReturnFixture(before =>
        {
            var farm = JsonNode.Parse(before.State["farm"].GetRawText())!;
            var graph = farm["material_inventory_graph"]!["value"]!.Deserialize<MaterialInventoryGraph>(JsonOptions)!;
            var chest = graph.InventoryNodes.First(row => row.InventoryKind == "chest" && row.LocationId == "Farm");
            var slot = chest.Slots.Length == 0 ? 0 : chest.Slots.Max(row => row.SlotIndex) + 1;
            chest.Slots = chest.Slots.Append(new MaterialInventorySlot { SlotIndex = slot, QualifiedItemId = "(T)Hoe",
                RuntimeType = "StardewValley.Tools.Hoe", Stack = 1, MaximumStackSize = 1 }).ToArray();
            farm["material_inventory_graph"]!["value"] = JsonSerializer.SerializeToNode(graph, JsonOptions);
            before.State["farm"] = JsonSerializer.SerializeToElement(farm, JsonOptions);
        });
        using var inputs = new OwnerInputs(f.Files.SourcePath, f.Files.LedgerPath, f.Files.RequestPath);
        using var files = new OwnerFiles(f.Runtime.Options, f.Runtime.Client, f.Files.SourcePath, f.Files.LedgerPath, inputs)
            { RetainArtifacts = true };
        await using var owner = await files.Open();
        var sitePlanPath = Path.Combine(Path.GetDirectoryName(f.Files.SourcePath)!, "missing-hoe-site.json");
        Fixture.Save(sitePlanPath, new MoneyRevenueCropSitePreparationPlan
        {
            PreparationSnapshotPath = owner.CurrentSnapshotPath, PreparationStateHash = f.Files.Before.StateHash,
            Steps = new[] { new MoneyRevenueCropSitePreparationStep(1, 1, "ready_to_till", "blocked", "", "",
                Array.Empty<SmallModelActionParameter>(), "", new[] { "till_soil_required_hoe_missing" }) }
        });
        var before = JsonSerializer.SerializeToNode(f.Files.Before, JsonOptions)!.AsObject();
        var site = InvokeLive<object>("StandardResult", new JsonObject(), sitePlanPath, "", owner.CurrentSnapshotPath,
            before, f.Files.Before.StateHash, f.Runtime.Options, "", "full");
        site.GetType().GetProperty("RequiredToolKind")!.SetValue(site, "hoe");
        var task = InvokeLive<Task>("BuildCropTeacherOwnedToolSupplyAsync", f.Runtime.Client, f.Runtime.Options,
            21, owner, owner.CurrentSnapshotPath, before, site);
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        var operation = (CropTeacherManagedSeedOperation)result.GetType().GetProperty("Operation")!.GetValue(result)!;
        var build = result.GetType().GetProperty("Build")!.GetValue(result)!;
        var plan = JsonSerializer.Deserialize<SmallModelPlanEnvelope>(File.ReadAllText(
            (string)build.GetType().GetProperty("ModelPlanPath")!.GetValue(build)!), JsonOptions)!;
        var ranking = JsonNode.Parse(File.ReadAllText((string)build.GetType().GetProperty("RankingPath")!.GetValue(build)!))!.AsObject();
        var selected = Assert.Single(SelectedQueueDecisionLease.CreateFromPlan(plan, ranking).Candidates);
        Assert.Equal("inventory.transfer_item", selected.OptionId);
        var queue = Assert.IsType<JsonObject>(build.GetType().GetProperty("Queue")!.GetValue(build));
        Assert.Equal("executor.transfer_material", Assert.Single(queue["items"]!.AsArray())!["option_id"]!.GetValue<string>());
        Assert.False(ranking["teacher_preference_label_eligible"]!.GetValue<bool>());
        Assert.Same(operation, owner.Pending);
        var start = Assert.IsType<CropTeacherSharedSourcePreparation>(typeof(CropTeacherManagedSeedOperation)
            .GetProperty("SharedSourceStart", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(operation));
        Assert.True(start.RequiresTransferSettlement);
        Assert.NotNull(result.GetType().GetProperty("SharedSelection")!.GetValue(result));
        Assert.Equal(1, f.Runtime.Handler.Commits);
        Assert.Equal(0, f.Runtime.Handler.Settlements);
    }
}
