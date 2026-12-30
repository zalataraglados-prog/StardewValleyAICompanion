using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed class SocialGateWorkReviewTests
{
    private const string Day = "1:spring:3";

    private static JsonObject Frame(string hash, long tick) => JsonSerializer.SerializeToNode(new
    {
        save_id = new { value = "save" }, player_id = new { value = "player" },
        game_tick = tick, state_hash = hash,
        state = new { time = new { year = new { value = 1 }, season = new { value = "spring" }, day = new { value = 3 } } }
    })!.AsObject();

    private static (JsonObject Queue, JsonObject Receipt) Work(string source, string result, string candidate, bool managed)
    {
        var actions = new[] { "executor.move_to_tile", "executor.clear_obstacle" };
        var queue = JsonSerializer.SerializeToNode(new
        {
            queue_id = "queue", state_hash = source,
            items = actions.Select((option, i) => new { option_id = option, queue_item_id = $"item-{i}" })
        })!.AsObject();
        var receipt = JsonSerializer.SerializeToNode(new
        {
            status = "applied", after_state_hash = result, after_game_tick = 100,
            selected_queue_candidate_completed = true,
            step_results = actions.Select((option, i) => new
            {
                status = "applied", primitive_verification_status = "verified", after_snapshot_fresh = true,
                queue_id = "queue", option_id = option, queue_item_id = $"item-{i}",
                before_state_hash = i == 0 ? source : "stand", after_state_hash = i == 0 ? "stand" : result,
                effective_selected_candidate_id = candidate, compiled_command_state_hash = source,
                selected_queue_candidate_completed = i == 1
            })
        })!.AsObject();
        if (managed)
        {
            receipt["schema_version"] = "queue_execution_receipt.v1";
            receipt["queue_id"] = "queue";
            receipt["source_state_hash"] = source;
            receipt["selected_candidate_id"] = candidate;
            receipt["success"] = true;
            receipt["selected_candidate_completed"] = true;
            receipt["queue_progress_verified"] = true;
            receipt["after_snapshot_fresh"] = true;
        }
        return (queue, receipt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyVerifiedWorkCanRenewTheNextFreshComparison(bool managed)
    {
        var gate = new SocialGateWorkReview();
        var before = Frame("origin", 30);
        Assert.True(gate.CanCompare(Day, 1, before, 820, managed ? "origin" : null));
        for (var i = 1; i <= 3; i++)
        {
            var source = before["state_hash"]!.ToString();
            var result = $"done-{i}";
            var candidate = $"work-{i}";
            var now = 810 + i * 10;
            var (queue, receipt) = Work(source, result, candidate, managed);
            receipt["after_game_tick"] = 100 * i;
            var after = Frame(result, 100 * i);
            var head = managed ? result : null;
            gate.Select(Day, i, source, candidate, managed);
            Assert.False(gate.CanCompare(Day, i + 1, after, now + 10, head));
            gate.Observe(i, before, now, queue, receipt, managed);
            if (managed) gate.Restore(Day, source, candidate);
            Assert.False(gate.CanCompare(Day, i + 1, after, now, head));
            Assert.False(gate.CanCompare(Day, i + 2, after, now + 10, head));
            Assert.False(gate.CanCompare(Day, i + 1, before, now + 10, managed ? source : null));
            Assert.True(gate.CanCompare(Day, i + 1, after, now + 10, head));
            before = after;
        }
        gate.Restore(Day, "origin", "other");
        Assert.False(gate.CanCompare(Day, 4, before, 850, "done-3"));
        Assert.True(gate.CanCompare("1:spring:4", 4, before, 600));
        Assert.False(gate.CanCompare("", 4, before, 850));
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("unverified")]
    [InlineData("failed")]
    [InlineData("stale")]
    [InlineData("wrong-queue")]
    [InlineData("wrong-job")]
    [InlineData("wrong-source")]
    [InlineData("different-player")]
    [InlineData("missed-acceptance")]
    [InlineData("retry")]
    [InlineData("retry-dispatch")]
    [InlineData("different-lease")]
    [InlineData("recompiled")]
    [InlineData("broken-chain")]
    [InlineData("no-change")]
    [InlineData("move-only")]
    [InlineData("continuation")]
    public void NoProgressOrUnrelatedReceiptLeavesTheDailyGuardClosed(string fault)
    {
        var gate = new SocialGateWorkReview();
        var (queue, receipt) = Work("before", "after", "job", true);
        var terminal = receipt["step_results"]![1]!;
        var after = Frame("after", 100);
        gate.Select(Day, 1, "before", "job", true);
        switch (fault)
        {
            case "partial": receipt["step_results"]!.AsArray().RemoveAt(1); break;
            case "unverified": terminal["primitive_verification_status"] = "unknown"; break;
            case "failed": receipt["success"] = false; break;
            case "stale": receipt["step_results"]![0]!["after_snapshot_fresh"] = false; break;
            case "wrong-queue": terminal["queue_id"] = "other"; break;
            case "wrong-job": terminal["effective_selected_candidate_id"] = "other"; break;
            case "wrong-source": terminal["compiled_command_state_hash"] = "other"; break;
            case "retry-dispatch": receipt["dispatch_gate_replan_count"] = 1; break;
            case "different-player": after["player_id"]!["value"] = "other"; break;
            case "recompiled": terminal["queue_replan_applied"] = true; break;
            case "broken-chain": terminal["before_state_hash"] = "unrelated"; break;
            case "no-change": terminal["after_state_hash"] = "stand"; receipt["after_state_hash"] = "stand"; break;
            case "move-only": terminal["option_id"] = "executor.move_to_tile"; queue["items"]![1]!["option_id"] = "executor.move_to_tile"; break;
            case "continuation": receipt["objective_continuation"] = new JsonObject(); break;
        }
        if (fault != "missed-acceptance")
            gate.Observe(fault == "retry" ? 2 : 1, Frame("before", 1), 820, queue, receipt, true);
        gate.Restore(Day, "before", fault == "different-lease" ? "other" : "job");
        Assert.False(gate.CanCompare(Day, 2, after, 830, receipt["after_state_hash"]!.ToString()));
    }

    [Theory]
    [InlineData("terrain", true)]
    [InlineData("money", false)]
    [InlineData("invalid-speed", false)]
    [InlineData("missing", false)]
    [InlineData("unrelated", false)]
    public void SameTickRefreshNeedsTheAcceptedWorkFrame(string change, bool expected)
    {
        JsonObject Observed(int buff, int gold, int speed)
        {
            var frame = Frame("", 100);
            frame["in_game_time"] = new JsonObject { ["value"] = 830 };
            frame["state"]!["player"] = JsonSerializer.SerializeToNode(new
            {
                money = new { value = gold },
                movement_timing_context = new
                {
                    status = "available", read_at_tick = 100,
                    value = new
                    {
                        projection_status = "exact_current_player_native_cardinal_movement_context",
                        riding_horse_now = false, base_speed_now = 5, added_speed_now = 0,
                        temporary_speed_buff_now = buff, current_native_on_foot_speed_scalar = speed
                    }
                }
            });
            frame["state_hash"] = SnapshotHash.ComputeStateHash(frame.Deserialize<SnapshotEnvelope>()!.State);
            return frame;
        }

        var accepted = Observed(0, 20, 5);
        var fresh = Observed(-1, change == "money" ? 21 : 20, change == "invalid-speed" ? 5 : 4);
        var end = accepted["state_hash"]!.ToString();
        Assert.NotEqual(end, fresh["state_hash"]!.ToString());
        var gate = new SocialGateWorkReview();
        var (queue, receipt) = Work("origin", end, "work", managed: false);
        var path = Path.GetTempFileName();
        try
        {
            if (change != "missing")
            {
                File.WriteAllText(path, (change == "unrelated" ? fresh : accepted).ToJsonString());
                receipt["after_snapshot_path"] = path;
            }
            gate.Select(Day, 1, "origin", "work", managed: false);
            gate.Observe(1, Frame("origin", 30), 820, queue, receipt, managed: false);
            Assert.Equal(expected, gate.CanCompare(Day, 2, fresh, 830));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
