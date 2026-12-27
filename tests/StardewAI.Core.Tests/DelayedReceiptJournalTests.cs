using System.Text;
using System.Text.Json;
using static StardewAI.RuntimeTestHarness.DelayedReceiptJournal;

namespace StardewAI.Core.Tests;

public sealed class DelayedReceiptJournalTests
{
    private static readonly Shipment First = new("ship_a", "a", "(O)335", 10, 1, null);
    private static readonly Shipment Second = First with { Id = "ship_b", Nonce = "b" };

    [Theory]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("ambiguous")]
    [InlineData("timed_out")]
    public void TerminalReceiptsRemainTerminalAcrossBothFeedbackWriteBoundaries(string status)
    {
        Assert.True(IsTerminal("ticket", "nonce", status, false));
        Assert.True(IsTerminal("ticket", "nonce", status, true));
        Assert.False(IsTerminal("ticket", "nonce", "pending", false));
    }

    [Fact]
    public void IncompleteIdentityOrInconsistentStateCannotBeReconciled()
    {
        Assert.Throws<InvalidDataException>(() => IsTerminal("", "nonce", "completed", false));
        Assert.Throws<InvalidDataException>(() => IsTerminal("ticket", "", "pending", false));
        Assert.Throws<InvalidDataException>(() => IsTerminal("ticket", "nonce", "pending", true));
        Assert.Throws<InvalidDataException>(() => IsTerminal("ticket", "nonce", "unknown", false));
    }

    [Theory]
    [InlineData(9, "ambiguous")]
    [InlineData(10, "failed")]
    [InlineData(11, "ambiguous")]
    [InlineData(12, "completed")]
    [InlineData(13, "ambiguous")]
    public void CounterIsSharedAcrossNoncesIncludingAlreadySettledSiblings(int count, string expected)
    {
        Assert.Equal(expected, MatchCounter([First, Second], 10, 11, count).Status);
        Assert.Equal(expected, MatchCounter([Second, First with { SettledCount = count }], 10, 11, count).Status);
    }

    [Fact]
    public void OnlyTheExactQuantityOnTheNextDayCanMatch()
    {
        Assert.Equal("completed", MatchCounter([First], 10, 11, 11).Status);
        var two = Second with { Quantity = 2 };
        Assert.Equal("completed", MatchCounter([First, two], 10, 11, 13).Status);
        Assert.Equal("ambiguous", MatchCounter([First, two], 10, 11, 12).Status);
        Assert.Equal("ambiguous", MatchCounter([First, two], 10, 12, 13).Status);
    }

    [Fact]
    public void ConflictingEvidenceNeverClaimsAnIncrement()
    {
        foreach (var bad in new[]
                 {
                     Second with { Before = 11 }, Second with { SettledCount = 11 },
                     Second with { Id = First.Id }, Second with { Nonce = First.Nonce },
                     Second with { QualifiedItemId = "(O)336" }, Second with { Nonce = "" },
                     Second with { Quantity = 0 }
                 })
            Assert.Equal("ambiguous", MatchCounter([First, bad], 10, 11, 12).Status);
    }

    private static object Feedback(string run, string nonce, string status = "completed") =>
        new { run_id = run, receipt_id = "receipt", request_nonce = nonce, settlement_status = status,
            settled_at = "original\nstamp", settled_friendship = (int?)null };

    [Fact]
    public void RestartAfterAppendPreservesOtherRunsAndNoncesAsIndividualJsonLines()
    {
        WithJournal(path =>
        {
            var first = Feedback("run", "one");
            AppendOnce(path, first);
            AppendOnce(path, Feedback("run", "two"));
            AppendOnce(path, Feedback("another", "one"));
            AppendOnce(path, first);
            var keys = File.ReadAllLines(path).Select(line =>
            {
                using var row = JsonDocument.Parse(line);
                return row.RootElement.GetProperty("run_id").GetString() + ":" +
                    row.RootElement.GetProperty("request_nonce").GetString();
            });
            Assert.Equal(new[] { "run:one", "run:two", "another:one" }, keys);
        });
    }

    [Fact]
    public void LegacyIndentedFeedbackRemainsByteExactAcrossRecoveryAndNewAppends()
    {
        WithJournal(path =>
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            var first = Feedback("run", "one");
            var second = Feedback("run", "two");
            File.WriteAllText(path, JsonSerializer.Serialize(first, options) + "\r\n" +
                JsonSerializer.Serialize(second, options), Encoding.UTF8);
            var before = File.ReadAllBytes(path);
            AppendOnce(path, second);
            Assert.Equal(before, File.ReadAllBytes(path));
            var third = Feedback("run", "three");
            AppendOnce(path, third);
            AppendOnce(path, first);
            AppendOnce(path, third);
            var suffix = Encoding.UTF8.GetBytes("\n" + JsonSerializer.Serialize(third) + "\n");
            Assert.Equal(before.Concat(suffix), File.ReadAllBytes(path));
        });
    }

    [Fact]
    public void DamagedTailOrConflictingFeedbackCannotBeSilentlySkippedOrRewritten()
    {
        WithJournal(path =>
        {
            var row = Feedback("run", "one");
            AppendOnce(path, row);
            var original = File.ReadAllBytes(path);
            Assert.Throws<InvalidDataException>(() => AppendOnce(path, Feedback("run", "one", "failed")));
            Assert.Equal(original, File.ReadAllBytes(path));
            File.AppendAllText(path, "{\"receipt_id\":");
            var damaged = File.ReadAllBytes(path);
            Assert.ThrowsAny<JsonException>(() => AppendOnce(path, row));
            Assert.ThrowsAny<JsonException>(() => AppendOnce(path, Feedback("run", "two")));
            Assert.Equal(damaged, File.ReadAllBytes(path));
        });
    }

    private static void WithJournal(Action<string> test)
    {
        var path = Path.GetTempFileName();
        try { test(path); }
        finally { File.Delete(path); }
    }
}
