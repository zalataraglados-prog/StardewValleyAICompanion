using StardewAI.Contracts.Training;

namespace StardewAI.Core.Tests;

public sealed class FestivalRouteWaitRuntimeSourceGuardTests
{
    [Fact]
    public void RouteWaitUsesBoundedNativeSlicesAndStopsAtKnownOpeningTime()
    {
        var runtime = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.ExecutionCommon.cs"));
        var request = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.LiveTrainingLoop",
            "Program.RuntimeExecutionRequest.cs"));

        Assert.Contains("MaximumBoundedWaitSlices = 3", runtime,
            StringComparison.Ordinal);
        Assert.Contains("waitTicks > 600", runtime,
            StringComparison.Ordinal);
        Assert.Contains("Game1.timeOfDay >= activeWait.WaitUntilTime.Value", runtime,
            StringComparison.Ordinal);
        Assert.Contains("wait_until_time_clock_not_advanced", runtime,
            StringComparison.Ordinal);
        Assert.Equal("route_wait_until_time", TrainingExecutionParameterBindings.RouteWaitUntilTime);
        Assert.Equal("route_wait_max_slices", TrainingExecutionParameterBindings.RouteWaitMaxSlices);
        Assert.Contains("ReadQueueParameterInt(item, TrainingExecutionParameterBindings.RouteWaitUntilTime)", request,
            StringComparison.Ordinal);
        Assert.Contains("ReadQueueParameterInt(item, TrainingExecutionParameterBindings.RouteWaitMaxSlices)", request,
            StringComparison.Ordinal);
        Assert.Contains("executionRequest.WaitUntilTime = waitUntilTime;", request, StringComparison.Ordinal);
        Assert.Contains("executionRequest.WaitMaxSlices = waitMaxSlices;", request, StringComparison.Ordinal);
    }

    private static string FindRepositoryFile(params string[] segments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var path = Path.Combine(
                new[] { directory.FullName }.Concat(segments).ToArray());
            if (File.Exists(path))
                return path;
            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            "Repository file was not found: " + Path.Combine(segments));
    }
}
