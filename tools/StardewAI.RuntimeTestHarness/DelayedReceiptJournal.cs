using System.Text;
using System.Text.Json;

namespace StardewAI.RuntimeTestHarness;

internal static class DelayedReceiptJournal
{
    internal readonly record struct Shipment(string Id, string Nonce, string QualifiedItemId,
        int Before, int Quantity, int? SettledCount);

    // basicShipped is a cumulative item counter, not a receipt-level payment record.
    // Include terminal siblings: a restart must not make their quantities free to claim again.
    internal static (string Status, string Reason) MatchCounter(
        Shipment[] batch, int sourceDay, int today, int observed)
    {
        if ((long)today != (long)sourceDay + 1)
            return ("ambiguous", "settlement_observed_after_more_than_one_day");
        var first = batch.First();
        if (first.Before < 0 || batch.Any(r => r.Before != first.Before || r.Quantity <= 0 ||
                string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Nonce) ||
                string.IsNullOrWhiteSpace(r.QualifiedItemId) || r.QualifiedItemId != first.QualifiedItemId ||
                r.SettledCount.HasValue && r.SettledCount != observed) ||
            batch.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != batch.Length ||
            batch.Select(r => r.Nonce).Distinct(StringComparer.Ordinal).Count() != batch.Length)
            return ("ambiguous", "basicShipped_inconsistent_batch_evidence");

        var delta = (long)observed - first.Before;
        if (delta == 0) return ("failed", "basicShipped_did_not_increment");
        var expected = batch.Sum(r => (long)r.Quantity);
        if (delta != expected) return ("ambiguous", "basicShipped_unexpected_delta:" + delta);
        return ("completed", batch.Length == 1 ? "basicShipped_incremented_by_expected_quantity"
            : "basicShipped_incremented_by_batch_quantity:" + expected);
    }

    internal static bool IsTerminal(string id, string nonce, string status, bool feedbackAppended)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(nonce))
            throw new InvalidDataException("Missing delayed receipt ID or nonce.");
        return status switch
        {
            "pending" when !feedbackAppended => false,
            "completed" or "failed" or "ambiguous" or "timed_out" => true,
            _ => throw new InvalidDataException($"Invalid delayed receipt state for {id}: {status}.")
        };
    }

    // A single writer holds the file across the lookup and append. Existing evidence,
    // including indented JSON written by older builds, is never rewritten.
    internal static void AppendOnce(string path, object row)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(row);
        using var pending = JsonDocument.Parse(payload);
        var key = Identity(pending.RootElement);
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        using var contents = new MemoryStream();
        file.CopyTo(contents);
        ReadOnlySpan<byte> bytes = contents.GetBuffer().AsSpan(0, checked((int)contents.Length));
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        var found = false;
        while (!bytes.IsEmpty)
        {
            if (bytes[0] is 9 or 10 or 13 or 32)
            {
                bytes = bytes[1..];
                continue;
            }
            var reader = new Utf8JsonReader(bytes);
            using var existing = JsonDocument.ParseValue(ref reader);
            if (Identity(existing.RootElement) == key)
            {
                foreach (var property in pending.RootElement.EnumerateObject())
                    if (!existing.RootElement.TryGetProperty(property.Name, out var old) ||
                        old.ValueKind != property.Value.ValueKind || old.ToString() != property.Value.ToString())
                        throw new InvalidDataException($"Conflicting delayed feedback for {key.Receipt}: {property.Name}");
                found = true;
            }
            bytes = bytes[checked((int)reader.BytesConsumed)..];
        }
        if (found) return;
        if (contents.Length > 0 && contents.GetBuffer()[contents.Length - 1] != '\n') file.WriteByte((byte)'\n');
        file.Write(payload);
        file.WriteByte((byte)'\n');
        file.Flush(flushToDisk: true);
    }

    private static (string Run, string Receipt, string Nonce) Identity(JsonElement row)
    {
        string Required(string name) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()! : throw new InvalidDataException($"Delayed feedback missing {name}.");
        return (Required("run_id"), Required("receipt_id"), Required("request_nonce"));
    }
}
