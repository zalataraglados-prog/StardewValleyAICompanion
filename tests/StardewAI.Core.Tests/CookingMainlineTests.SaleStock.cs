using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Core.Tests;

public sealed partial class CookingMainlineTests
{
    [Theory]
    [InlineData("player", 1, false)]
    [InlineData("built", 1, false)]
    [InlineData("mini", 1, false)]
    [InlineData("player", 2, true)]
    [InlineData("built", 2, true)]
    [InlineData("mini", 2, true)]
    public void OrdinaryCookingClaimIsRecheckedBeforeSelectionAndFreshCompilation(string storage, int stack, bool free)
    {
        var (snapshot, source) = CookingSaleStockSource(storage, stack);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var original = evaluator.Evaluate(snapshot, [Intent()], true);
        var ranked = new EventCandidateRanker().Rank(new(), original);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var service = new MaterialReservationLedgerService();
        var material = Assert.Single(source.MaterialReservations);
        var upsert = service.Upsert(null, snapshot, new()
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = 0,
            ReservationId = "other-goal", SourceDecisionId = "first", GoalId = "gift", Purpose = "keep-for-gift",
            NodeId = material.NodeId, SlotIndex = material.SlotIndex, QualifiedItemId = material.QualifiedItemId, Quantity = 1
        }, "2026-12-20T00:00:00Z");
        Assert.True(upsert.Accepted, string.Join(",", upsert.Errors));
        var ledger = upsert.Ledger!;
        var candidate = Assert.Single(evaluator.Evaluate(snapshot, [Intent()], true, ledger).Options[0].EventCandidates);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot, ledger).Items);
        Assert.Equal(free, candidate.Available);
        Assert.Equal(free ? "pending" : "blocked", item.Status);
        Assert.Equal(!free, item.BlockingReasons.Contains("cooking_material_reserved_for_other_goal"));
        var old = new ActionQueueCompiler().Compile(plan, snapshot);
        var command = Assert.Single(old.Items);
        Assert.Equal("pending", command.Status);
        var guard = new ActionQueueDispatchReadinessService();
        var readiness = guard.Evaluate(old, command, ledger, snapshot.StateHash, snapshot);
        Assert.Equal(free, readiness.Ready);
        Assert.Equal(free ? "ready" : "blocked", readiness.Status);
        Assert.Equal(item.BlockingReasons, readiness.BlockingReasons);
        var released = service.Cancel(ledger, snapshot, "other-goal", new()
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "gift no longer planned"
        }, "2026-12-20T00:01:00Z");
        Assert.True(released.Accepted, string.Join(",", released.Errors));
        Assert.True(guard.Evaluate(old, command, released.Ledger!, snapshot.StateHash, snapshot).Ready);
        Assert.True(Assert.Single(evaluator.Evaluate(snapshot, [Intent()], true, released.Ledger)
            .Options[0].EventCandidates).Available);
        Assert.Equal(StrategyCommitmentStatuses.Active, Assert.Single(ledger.MaterialReservations).Status);
    }

    [Theory]
    [InlineData("required_count")]
    [InlineData("slot_index")]
    [InlineData("amount")]
    public void SaleStockCookingMalformedNumbersKeepTheStructuredUnavailableResult(string field)
    {
        var (snapshot, ledger) = CookingSaleStockSource("built", stack: 2);
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        var row = player["cooking"]!["value"]!["rows"]![0]!;
        var ingredient = row["ingredient_rows"]![0]!;
        if (field == "required_count") ingredient[field] = "1";
        else ingredient["native_consumption_plan"]![0]![field] = field == "slot_index" ? null : JsonValue.Create(true);
        row["ingredient_rows_json"] = row["ingredient_rows"]!.ToJsonString();
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        ReanchorCooking(snapshot, ledger);
        Assert.Contains("crop_sale_stock_cooking_source_unavailable", CropSaleStockCookingPreflight.Evaluate(snapshot, ledger, CookingRow(snapshot)));
        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, [Intent()], true, ledger).Options).EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("crop_sale_stock_cooking_source_unavailable", candidate.BlockReasons);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("built")]
    [InlineData("mini")]
    public void SaleStockCookingCandidateCannotConsumeReservedNativeIngredient(string storage)
    {
        var (snapshot, ledger) = CookingSaleStockSource(storage);
        var option = Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [Intent()], true, ledger).Options);
        var candidate = Assert.Single(option.EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("crop_sale_stock_cooking_material_reserved", candidate.BlockReasons);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("built")]
    [InlineData("mini")]
    public void SaleStockCookingFreshCompilerUsesOriginalNativeSourceInsteadOfOldCandidate(string storage)
    {
        var (snapshot, ledger) = CookingSaleStockSource(storage);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [Intent()], true);
        var ranked = new EventCandidateRanker().Rank(new(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal("pending", Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items).Status);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot, ledger).Items);
        Assert.Equal("blocked", item.Status);
        Assert.Contains("crop_sale_stock_cooking_material_reserved", item.BlockingReasons);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("built")]
    [InlineData("mini")]
    public void SaleStockCookingFreeNativeUnitsKeepTheOriginalRecipeAndInputs(string storage)
    {
        var (snapshot, ledger) = CookingSaleStockSource(storage, stack: 2);
        var before = JsonSerializer.Serialize(snapshot); var original = JsonSerializer.Serialize(ledger);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [Intent()], true, ledger);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(",", candidate.BlockReasons));
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), availability), snapshot.StateHash);
        Assert.Equal("pending", Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot, ledger).Items).Status);
        Assert.Equal(before, JsonSerializer.Serialize(snapshot)); Assert.Equal(original, JsonSerializer.Serialize(ledger));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void SaleStockCookingAlsoProtectsNativeQiSeasoning(int stack, bool available)
    {
        var (snapshot, ledger) = CookingSaleStockSource("built", stack, seasoningStock: true);
        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, [Intent()], true, ledger).Options).EventCandidates);
        Assert.Equal(available, candidate.Available);
        Assert.Equal(!available, candidate.BlockReasons.Contains("crop_sale_stock_cooking_material_reserved"));
    }

    [Fact]
    public void SaleStockCookingGroupsIngredientAndSeasoningAgainstTheSamePhysicalBudget()
    {
        // Declared overlapping consumption projection, not a claim about a vanilla recipe's ingredients.
        var (snapshot, ledger) = CookingSaleStockSource("built", 2, seasoningStock: true);
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        var row = player["cooking"]!["value"]!["rows"]![0]!;
        var ingredient = row["ingredient_rows"]![0]!;
        ingredient["requirement_id_or_category"] = "917";
        ingredient["native_consumption_plan"]![0]!["source_id"] = "player:1";
        ingredient["native_consumption_plan"]![0]!["slot_index"] = 1;
        ingredient["native_consumption_plan"]![0]!["qualified_item_id"] = "(O)917";
        row["ingredient_rows_json"] = row["ingredient_rows"]!.ToJsonString();
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        ReanchorCooking(snapshot, ledger);
        Assert.Contains("crop_sale_stock_cooking_material_reserved", CropSaleStockCookingPreflight.Evaluate(snapshot, ledger, CookingRow(snapshot)));
    }

    [Theory]
    [InlineData("missing_access")]
    [InlineData("duplicate_access")]
    [InlineData("access_authority")]
    [InlineData("node_authority")]
    [InlineData("locked")]
    [InlineData("location")]
    [InlineData("missing_container")]
    [InlineData("incomplete_plan")]
    [InlineData("stale_ledger")]
    [InlineData("foreign_save")]
    public void SaleStockCookingDoesNotGuessMissingOrForeignNativeMaterialSources(string fault)
    {
        var (snapshot, ledger) = CookingSaleStockSource("mini", 2);
        var farm = JsonNode.Parse(snapshot.State["farm"].GetRawText())!;
        var graph = farm["material_inventory_graph"]!["value"]!;
        var access = graph["access_points"]!.AsArray();
        if (fault == "missing_access") access.Clear();
        if (fault == "duplicate_access") access.Add(access[0]!.DeepClone());
        if (fault == "access_authority") access[0]!["actor_use_authorized"] = false;
        if (fault == "node_authority") graph["inventory_nodes"]![1]!["actor_use_authorized"] = false;
        if (fault == "locked") access[0]!["locked_by_other_player"] = true;
        if (fault == "location") access[0]!["location_id"] = "foreign-home";
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        if (fault is "missing_container" or "incomplete_plan")
        {
            var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
            var row = player["cooking"]!["value"]!["rows"]![0]!;
            if (fault == "missing_container") row["material_container_ids"] = new JsonArray();
            else row["ingredient_rows"]![0]!["native_consumption_plan"]![0]!["amount"] = 0;
            snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        ReanchorCooking(snapshot, ledger);
        if (fault == "stale_ledger") ledger.SourceStateHash = "stale";
        if (fault == "foreign_save") snapshot.SaveId.Value = "foreign";
        Assert.NotEmpty(CropSaleStockCookingPreflight.Evaluate(snapshot, ledger, CookingRow(snapshot)));
        Assert.Empty(CropSaleStockCookingPreflight.Evaluate(snapshot, null, CookingRow(snapshot)));
    }

    [Fact]
    public void SaleStockCookingCannotReplaceTheOriginalNativePlanWithCallerParameters()
    {
        var (snapshot, ledger) = CookingSaleStockSource("built");
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [Intent()], true);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), availability), snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        step.Parameters = step.Parameters.Select(value => value.Name == "ingredient_rows_json" ? P(value.Name, "[]") : value).ToArray();
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot, ledger).Items);
        Assert.Contains("cook_recipe_projection_drifted", item.BlockingReasons);
        Assert.Contains("crop_sale_stock_cooking_material_reserved", item.BlockingReasons);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void SaleStockCookingChecksTheOriginalRecipeBeforeRoutingToAnotherMap(int stack, bool available)
    {
        var (snapshot, ledger) = CookingSaleStockSource("built", stack);
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        player["location_id"]!["value"] = "Town";
        player["energy"] = JsonSerializer.SerializeToNode(new { status = "available", value = 270 });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["time"] = JsonSerializer.SerializeToElement(new { time = new { status = "available", value = 900 } });
        var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!;
        locations["collision_grid"]!["value"]!["location_id"] = "Town";
        locations["route_action_branch_coverage"] = JsonSerializer.SerializeToNode(new { status = "available", value = new { rows = Array.Empty<object>() } });
        locations["route_graph"]!["value"] = JsonNode.Parse("""
            {"edges":[{"kind":"warp","from_location":"Town","from_x":6,"from_y":5,"target_location":"FarmHouse","target_x":4,"target_y":5,"resolved":true}]}
            """);
        locations["route_connectors"] = JsonSerializer.SerializeToNode(new { status = "available", value = JsonSerializer.Deserialize<JsonElement>("""
            {"location_id":"Town","connectors":[{"kind":"warp","tile_x":6,"tile_y":5,"target_location":"FarmHouse","target_x":4,"target_y":5,"resolved":true}]}
            """) });
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        ReanchorCooking(snapshot, ledger);
        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [Intent()], true, ledger).Options).EventCandidates);
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.True(!available || candidate.Available, string.Join(",", candidate.BlockReasons));
        Assert.Equal(available, candidate.Available);
        Assert.Equal(!available, candidate.BlockReasons.Contains("crop_sale_stock_cooking_material_reserved"));
    }

    [Fact]
    public void OrdinaryCookingDispatchDistinguishesTheSameSlotInDifferentInventories()
    {
        // Both physical nodes hold an egg in slot 0; only the player's egg is consumed.
        var (snapshot, fridge) = CookingInputs("player", 1, false);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [Intent()], true);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), snapshot.StateHash, "meal");
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        var held = new MaterialReservationLedgerService().Upsert(null, snapshot, new()
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = 0, ReservationId = "keep-fridge-egg",
            NodeId = fridge, SlotIndex = 0, QualifiedItemId = "(O)176", Quantity = 1,
            GoalId = "other", SourceDecisionId = "other", Purpose = "trade"
        }, snapshot.RealTimestamp);
        Assert.True(held.Accepted, string.Join(",", held.Errors));
        var guard = new ActionQueueDispatchReadinessService();
        var result = guard.Evaluate(queue, item, held.Ledger!, snapshot.StateHash, snapshot);
        Assert.True(result.Ready);
        Assert.Equal("ready", result.Status);
        Assert.False(guard.Evaluate(queue, item, held.Ledger!, snapshot.StateHash).Ready);
        var changed = CookingClone(snapshot);
        changed.State["time"] = JsonSerializer.SerializeToElement(new { time_of_day = new { value = 830, status = "available" } });
        changed.StateHash = SnapshotHash.ComputeStateHash(changed.State);
        Assert.False(guard.Evaluate(queue, item, held.Ledger!, changed.StateHash, changed).Ready);
    }

    [Theory]
    [InlineData("ingredient_rows_json")]
    [InlineData("seasoning_rows_json")]
    [InlineData("material_container_ids_json")]
    [InlineData("cooking_source_id")]
    public void OrdinaryCookingDispatchRejectsDriftEvenWithNoActiveClaims(string field)
    {
        var (snapshot, ledger) = CookingSaleStockSource("mini");
        ledger.MaterialReservations = [];
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [Intent()], true);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot, ledger);
        var item = Assert.Single(queue.Items);
        var guard = new ActionQueueDispatchReadinessService();
        Assert.True(guard.Evaluate(queue, item, ledger, snapshot.StateHash, snapshot).Ready);
        item.NormalizedCommand.Parameters.Single(p => p.Name == field).Value = "[]";
        Assert.False(guard.Evaluate(queue, item, ledger, snapshot.StateHash, snapshot).Ready);
    }

    private static JsonElement CookingRow(SnapshotEnvelope snapshot) => snapshot.State["player"].GetProperty("cooking").GetProperty("value").GetProperty("rows")[0];
    private static void ReanchorCooking(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger)
    { snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State); ledger.SourceStateHash = snapshot.StateHash; }

    private static (SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) CookingSaleStockSource(string storage, int stack = 1,
        bool seasoningStock = false)
    {
        var (snapshot, fridgeId) = CookingInputs(storage, stack, seasoningStock);
        const string producer = "declared-cooking-stock-producer";
        var ledger = new StrategyCommitmentLedger { LedgerId = "declared-cooking-stock", SaveId = snapshot.SaveId.Value, PlayerId = "1",
            SourceStateHash = snapshot.StateHash, MaterialReservations = [new()
            { ReservationId = CropSaleStockReservationContract.ReservationId(producer, 0), SourceDecisionId = producer,
                GoalId = "earn_money", OwnerPlayerId = 1, NodeId = seasoningStock || storage == "player" ? "player:1" : fridgeId,
                SlotIndex = seasoningStock ? 1 : 0, QualifiedItemId = seasoningStock ? "(O)917" : "(O)176", Quantity = 1,
                Status = StrategyCommitmentStatuses.Active,
                Purpose = CropSaleStockReservationContract.TransferablePurpose("declared-crop", "declared-wave",
                    MoneyRevenueCropRetentionAccount.InventoryIdentity(JsonSerializer.SerializeToElement(new
                        { qualified_item_id = seasoningStock ? "(O)917" : "(O)176", quality = 0 })), 0) }] };
        Assert.True(CropSaleStockReservationContract.TryRead(ledger.MaterialReservations[0], out _));
        return (snapshot, ledger);
    }
}
