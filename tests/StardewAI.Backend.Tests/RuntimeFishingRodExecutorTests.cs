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
