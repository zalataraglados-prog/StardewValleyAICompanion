using System.Security.Cryptography;
using System.Text.Json;
using StardewAI.DemonstrationRecorder;

namespace StardewAI.Backend.Tests;

public sealed class RecorderEventOrderTests
{
    [Fact]
    public async Task ReadySnapshotCanPassBusyInputWithoutInvertingTheFileSequence()
    {
        var session = Start();
        using var resume = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = Task.Run(() => session.Enqueue("input_changed", new HeldInput(entered, resume)));
        session.Track(input);
        try
        {
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                session.Enqueue("snapshot_captured", new { path = "snapshots/a.json" });
            }
            finally
            {
                resume.Set();
                await session.FinalizeAsync("stop");
            }

            var events = Read(session);
            Assert.Equal(new[] { 1, 2, 3 }, events.Select(Sequence));
            Assert.Equal(new[] { "snapshot_captured", "input_changed", "session_completed" },
                events.Select(e => e.GetProperty("event_type").GetString()));
            Assert.Equal("W", events[1].GetProperty("payload").GetProperty("key").GetString());
        }
        finally
        {
            Directory.Delete(session.Root, recursive: true);
        }
    }

    [Fact]
    public async Task FailedPayloadLeavesNoHoleAndQueuedPayloadIsFrozen()
    {
        var session = Start();
        var pressed = new[] { "A" };
        try
        {
            try
            {
                Assert.Throws<NotSupportedException>(() => session.Enqueue("bad", new { type = typeof(int) }));
                session.Enqueue("input_changed", new { pressed });
                pressed[0] = "D";
            }
            finally
            {
                await session.FinalizeAsync("stop");
            }

            var events = Read(session);
            Assert.Equal(new[] { 1, 2 }, events.Select(Sequence));
            Assert.Equal("A", events[0].GetProperty("payload").GetProperty("pressed")[0].GetString());
        }
        finally
        {
            Directory.Delete(session.Root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentProducersDrainBeforeCompletionAndManifestHash()
    {
        var session = Start();
        try
        {
            const int producers = 4, perProducer = 256;
            for (var i = 0; i < producers; i++)
            {
                var start = i * perProducer;
                session.Track(Task.Run(() =>
                {
                    for (var j = 0; j < perProducer; j++)
                        session.Enqueue("input_changed", new { tick = 42, id = start + j });
                }));
            }

            await session.FinalizeAsync("stop");
            var events = Read(session);
            Assert.Equal(Enumerable.Range(1, producers * perProducer + 1), events.Select(Sequence));
            Assert.Equal("session_completed", events[^1].GetProperty("event_type").GetString());
            Assert.Equal(Enumerable.Range(0, producers * perProducer),
                events[..^1].Select(e => e.GetProperty("payload").GetProperty("id").GetInt32()).Order());
            var log = JsonSerializer.Deserialize<JsonElement>(
                File.ReadAllText(Path.Combine(session.Root, "session-manifest.json"))).GetProperty("event_log");
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(session.EventPath))).ToLowerInvariant(),
                log.GetProperty("sha256").GetString());
        }
        finally
        {
            Directory.Delete(session.Root, recursive: true);
        }
    }

    private static RecordingSession Start() => new(Path.GetTempPath(), "test-goal", "order");
    private static JsonElement[] Read(RecordingSession session) =>
        File.ReadLines(session.EventPath).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
    private static int Sequence(JsonElement e) => e.GetProperty("sequence").GetInt32();

    private sealed class HeldInput(TaskCompletionSource entered, ManualResetEventSlim resume)
    {
        public string Key
        {
            get
            {
                entered.TrySetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Snapshot could not enqueue during input capture.");
                return "W";
            }
        }
    }
}
