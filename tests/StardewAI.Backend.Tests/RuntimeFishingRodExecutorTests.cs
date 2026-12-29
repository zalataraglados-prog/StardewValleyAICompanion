using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed class RuntimeFishingRodExecutorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void CastRequestBindsProjectedRodRegardlessOfEnchantmentEvidence(bool? efficient)
    {
        const string option = "executor.catch_fish";
        var item = new ActionQueueItem
        {
            OptionId = option, QueueItemId = "cast", NormalizedCommand = new()
            {
                OptionId = option, StateHash = "state", Parameters =
                [
                    new() { Name = "rod_slot_index", Value = "2" },
                    new() { Name = "rod_qualified_item_id", Value = "(T)IridiumRod" }
                ]
            }
        };
        if (efficient.HasValue)
            item.NormalizedCommand.Parameters = [.. item.NormalizedCommand.Parameters,
                new() { Name = "rod_is_efficient", Value = efficient.Value.ToString() }];
        Assert.True(ActionQueueDispatchReadinessService.RequiresFishingCheck(
            option, key => item.NormalizedCommand.Parameters.FirstOrDefault(p => p.Name == key)?.Value));
        var build = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildExecutionRequest", BindingFlags.Static | BindingFlags.NonPublic)!;
        var request = (TrainingExecutionRequest)build.Invoke(null,
            [new LiveTrainingOptions(), JsonSerializer.SerializeToNode(item), "state", "queue", "fishing.catch_fish"])!;
        var wire = JsonSerializer.Deserialize<TrainingExecutionRequest>(JsonSerializer.Serialize(request))!;
        Assert.Equal(2, wire.RodSlotIndex);
        Assert.Equal(efficient, wire.ExpectedRodEfficient);
        Assert.Equal("(T)IridiumRod", wire.ExpectedRodQualifiedItemId);
    }

    [Theory]
    [InlineData("(T)IridiumRod", true)]
    [InlineData(null, false)]
    public async Task LiveDispatchRechecksNamedRodButKeepsLegacySlotOnlyRequests(string? rodId, bool shouldCheck)
    {
        const string option = "executor.catch_fish";
        var item = new ActionQueueItem
        {
            OptionId = option, QueueItemId = "cast", Status = "pending",
            NormalizedCommand = new() { OptionId = option, StateHash = "before",
                Parameters = [new() { Name = "rod_slot_index", Value = "0" }] }
        };
        if (rodId is not null)
            item.NormalizedCommand.Parameters = [.. item.NormalizedCommand.Parameters,
                new() { Name = "rod_qualified_item_id", Value = rodId }];
        var rebound = TeacherPreferenceQueueLoader.RebindQueueItemToState(
            JsonSerializer.SerializeToNode(item)!.AsObject(), "arrived");
        var options = new LiveTrainingOptions { BackendUrl = "http://test" };
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var request = (TrainingExecutionRequest)program.GetMethod("BuildExecutionRequest", flags)!
            .Invoke(null, [options, rebound, "arrived", "queue", "fishing.catch_fish"])!;
        Assert.Equal(rodId, request.ExpectedRodQualifiedItemId);
        Assert.Null(request.ExpectedRodEfficient);

        var handler = new ReadinessHandler();
        using var client = new HttpClient(handler);
        var result = await (Task<JsonObject?>)program.GetMethod("ReadDispatchReadinessAsync", flags)!
            .Invoke(null, [client, options, rebound, "arrived", "queue"])!;
        Assert.Equal(shouldCheck ? 1 : 0, handler.Calls);
        if (shouldCheck)
            Assert.False(result!["ready"]!.GetValue<bool>());
        else
            Assert.Null(result);
    }

    [Theory]
    [InlineData("arrived", true)]
    [InlineData("new_route_length", true)]
    [InlineData("stale", false)]
    [InlineData("another_walk", false)]
    [InlineData("other_candidate", false)]
    [InlineData("rod_slot_index", false)]
    [InlineData("rod_qualified_item_id", false)]
    [InlineData("rod_is_efficient", false)]
    [InlineData("bobber_tile_x", false)]
    [InlineData("cast_direction", false)]
    [InlineData("stand_tile_y", false)]
    [InlineData("location_id", false)]
    [InlineData("duplicate_slot", false)]
    public void ArrivalKeepsTheSelectedCastAndRequiresOneFreshCommand(string change, bool allowed)
    {
        const string candidate = "fishing:attempt:Forest|7|47|28|43|28|3|4";
        const string fishing = "fishing.catch_fish";
        static JsonObject Row(string name, string value) => new() { ["name"] = name, ["value"] = value };
        static JsonObject Item(string option, string hash, params JsonNode[] fields) => new()
        {
            ["option_id"] = option,
            ["normalized_command"] = new JsonObject { ["state_hash"] = hash, ["parameters"] = new JsonArray(fields) }
        };
        var move = Item("executor.move_to_tile", "before", Row("precondition", "candidate_id:" + candidate),
            Row("target_location", "Forest"), Row("target_tile_x", "47"), Row("target_tile_y", "28"));
        var cast = Item("executor.catch_fish", "before", Row("precondition", "candidate_id:" + candidate),
            Row("location_id", "Forest"), Row("stand_tile_x", "47"), Row("stand_tile_y", "28"),
            Row("bobber_tile_x", "43"), Row("bobber_tile_y", "28"), Row("rod_slot_index", "7"),
            Row("rod_qualified_item_id", "(T)BambooPole"), Row("rod_is_efficient", "False"),
            Row("rule_key", "distribution:Forest|7|47|28|43|28|3|4"), Row("cast_direction", "3"),
            Row("cast_distance_tiles", "4"), Row("target_casting_power", "1"), Row("max_cast_requested", "True"),
            Row("route_distance_tiles", "42"));
        var current = cast.DeepClone().AsObject();
        var command = current["normalized_command"]!;
        var rows = command["parameters"]!.AsArray();
        command["state_hash"] = change == "stale" ? "before" : "arrived";
        switch (change)
        {
            case "arrived" or "stale" or "another_walk": break;
            case "new_route_length": rows.Last()!["value"] = "0"; break;
            case "duplicate_slot": rows.Add(Row("rod_slot_index", "7")); break;
            case "other_candidate": rows[0]!["value"] = "candidate_id:other"; break;
            default: rows.Single(x => (string?)x!["name"] == change)!["value"] = "changed"; break;
        }
        JsonObject[] compiled = change == "another_walk" ? [move, current] : [current];
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var filter = typeof(QueueReplanFilter);
        var approach = filter.GetMethod("IsBoundApproach", flags)!;
        Assert.True((bool)approach.Invoke(null, [move, cast, candidate, fishing])!);
        Assert.False((bool)approach.Invoke(null, [move, cast, candidate, "inventory.transfer_item"])!);
        var match = filter.GetMethod("MatchesBoundArrival", flags)!;
        Assert.Equal(allowed, (bool)match.Invoke(null, [cast, compiled, candidate, "arrived", fishing])!);
    }

    private sealed class ReadinessHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, message.Method);
            Assert.EndsWith("/items/cast/dispatch-readiness?stateHash=arrived", message.RequestUri!.PathAndQuery);
            var item = JsonSerializer.Deserialize<ActionQueueItem>(await message.Content!.ReadAsStringAsync(token))!;
            Assert.Equal("arrived", item.NormalizedCommand.StateHash);
            Assert.Contains(item.NormalizedCommand.Parameters,
                p => p.Name == "rod_qualified_item_id" && p.Value == "(T)IridiumRod");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ready":false,"blocking_reasons":["fishing_rod_identity_drifted"]}""")
            };
        }
    }
}
