using System.Reflection;
using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class NativeOutputObservationClientTests
{
    [Theory]
    [InlineData("eligible", true)]
    [InlineData("not-product", false)]
    [InlineData("training", false)]
    [InlineData("no-feedback", false)]
    [InlineData("empty", false)]
    [InlineData("control", false)]
    [InlineData("two", false)]
    public void OwnedConnectorObservationIsScoped(string change, bool expected)
    {
        var options = Options();
        options.UseProductExecutor = change != "not-product";
        options.SkipTraining = change != "training";
        options.RequireExecutorFeedback = change != "no-feedback";
        options.UseRuntimeTestHarnessExecutor = true;
        options.TargetExecutionMode = "training_singleplayer";
        var drops = new JsonArray();
        if (change != "empty") drops.Add(new JsonObject { ["pickup_executor_status"] = "covered_by_current_location_debris_pickup" });
        var source = new JsonObject { ["state"] = new JsonObject { ["current_location"] = new JsonObject {
            ["debris"] = new JsonObject { ["status"] = "available", ["value"] = drops } } } };
        var items = new JsonArray(new JsonObject { ["option_id"] = change == "control" ? "executor.wait_ticks" : "executor.traverse_connector" });
        if (change == "two") items.Add(items[0]!.DeepClone());
        var canObserve = typeof(LiveTrainingOptions).Assembly.GetType("StardewAI.LiveTrainingLoop.NativeConnectorExecutionObservation")!
            .GetMethod("CanObserve", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal(expected, canObserve.Invoke(null, [options, source, new JsonObject { ["items"] = items }]));
        var ordinary = Build(options, "executor.traverse_connector");
        Assert.False(ordinary.ActionOriginConnectorPickups);
        Assert.Null(ordinary.ActionOriginObservationScopeId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NeutralConnectorWithoutCollectionStillPinsProductFrame(bool matches)
    {
        var options = Options();
        options.UseProductExecutor = true;
        var owned = (LiveTrainingOptions)typeof(LiveTrainingOptions)
            .GetMethod("WithOwnedSupportingQueueBoundary", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(options, [true])!;
        var execution = Execution();
        execution["option_id"] = "executor.traverse_connector";
        execution.Remove("action_origin_observation");
        using var handler = new SnapshotAnchorHandler(Frame(matches ? "after" : "changed", 101));
        using var http = new HttpClient(handler);
        if (matches) Assert.True((await ReadAnchoredAfter(http, owned, execution)).Fresh);
        else await Assert.ThrowsAsync<InvalidDataException>(() => ReadAnchoredAfter(http, owned, execution));
        Assert.Equal(1, handler.Calls);
    }
}
