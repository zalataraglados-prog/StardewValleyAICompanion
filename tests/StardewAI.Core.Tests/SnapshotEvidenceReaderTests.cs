using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Tests;

public sealed class SnapshotEvidenceReaderTests
{
    [Theory]
    [InlineData("available", true)]
    [InlineData("derived", true)]
    [InlineData("Available", false)]
    [InlineData("unknown", false)]
    [InlineData(null, false)]
    public void StrictEvidenceNeedsExactReadableStatusAndAnExplicitValue(string? status, bool readable)
    {
        var snapshot = new SnapshotEnvelope();
        snapshot.State["s"] = JsonSerializer.SerializeToElement(new
        {
            zero = new { status, value = 0 },
            explicitNull = new { status, value = (string?)null },
            missing = new { status }
        });

        Assert.Equal(0, SnapshotValueReader.ReadStateFieldValue(snapshot, "s", "zero")!.Value.GetInt32());
        Assert.Equal(readable, SnapshotValueReader.TryReadStrictStateFieldValue(snapshot, "s", "zero", out var zero));
        Assert.Equal(readable, SnapshotValueReader.TryReadStrictStateFieldValue(snapshot, "s", "explicitNull", out var empty));
        Assert.False(SnapshotValueReader.TryReadStrictStateFieldValue(snapshot, "s", "missing", out _));
        Assert.Equal(readable ? JsonValueKind.Number : JsonValueKind.Undefined, zero.ValueKind);
        Assert.Equal(readable ? JsonValueKind.Null : JsonValueKind.Undefined, empty.ValueKind);
    }
}
