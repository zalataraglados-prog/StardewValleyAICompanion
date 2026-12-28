using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public sealed partial class CropTeacherManagedSeedOwner
{
    internal SeedCounterVisit? ReadSeedCounter(CropTeacherRunStep step, JsonObject before)
    {
        if (step.Stage != CropTeacherRunStageKinds.AcquireSeed) return null;
        var prior = lastAcceptedOperation;
        if (prior is null || prior.IsLifecycle || prior.IsSupportingTransition || prior.StopAccepted ||
            prior.Scopes.Purchase is null || prior.Prepared is null)
            return SeedCounterVisit.Bind(step, before);

        // The last accepted operation is pinned on disk, including on owner
        // recovery. A prepared or dispatched payment alone is never a receipt.
        ValidateState();
        var path = StoredPath(prior.Prepared, "queue_path");
        if (HashFile(path) != Text(prior.Prepared, "queue_sha256"))
            throw new InvalidDataException("Accepted seed counter queue changed.");
        var queue = JsonSerializer.Deserialize<ActionQueueEnvelope>(File.ReadAllText(path), JsonOptions)!;
        return SeedCounterVisit.Bind(step, before, prior.ReadStep(), queue, prior.SupportStepId);
    }
}

internal sealed record SeedCounterVisit(string Shop, string Item, string Stock, int Price, int Balance,
    int Remaining, string PreviousMarker)
{
    private const string RemainingKey = "continuation.seed_counter_remaining";
    private const string BalanceKey = "continuation.seed_counter_balance";
    private const string PreviousKey = "continuation.seed_counter_previous";
    private const string MarkerKey = "continuation.seed_purchase_marker";

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string? Parameter(ActionQueueItem item, string name) =>
        item.NormalizedCommand.Parameters.SingleOrDefault(p => p.Name == name)?.Value;

    internal SmallModelActionParameter[] Parameters() =>
    [
        new() { Name = "continuation.stock_id", Value = Stock },
        new() { Name = RemainingKey, Value = Number(Remaining) },
        new() { Name = BalanceKey, Value = Number(Balance) },
        .. PreviousMarker.Length == 0 ? Array.Empty<SmallModelActionParameter>() :
            new[] { new SmallModelActionParameter { Name = PreviousKey, Value = PreviousMarker } }
    ];

    internal static SeedCounterVisit? Bind(CropTeacherRunStep step, JsonObject before,
        CropTeacherRunStep? prior = null, ActionQueueEnvelope? accepted = null, string? marker = null)
    {
        var current = Quote(step, before);
        if (accepted?.Items is not [{ OptionId: "executor.buy_shop_item" } paid] ||
            Parameter(paid, RemainingKey) is null) return current;

        if (prior is null || current is null || string.IsNullOrWhiteSpace(marker) ||
            prior.CommitmentId != step.CommitmentId || prior.TotalDay != step.TotalDay ||
            prior.SeedQualifiedItemId != step.SeedQualifiedItemId || prior.ShopId != step.ShopId ||
            prior.MaxUnitPrice != step.MaxUnitPrice || prior.RemainingQuantity - 1 != step.RemainingQuantity ||
            Parameter(paid, RemainingKey) != Number(prior.RemainingQuantity) ||
            Parameter(paid, MarkerKey) != marker || !current.SameQuote(paid) ||
            Parameter(paid, BalanceKey) != Number(checked(current.Balance + current.Price)))
            throw new InvalidDataException("Retained seed counter no longer matches the settled order.");
        return current with { PreviousMarker = marker };
    }

    private static SeedCounterVisit? Quote(CropTeacherRunStep step, JsonObject before)
    {
        var menus = before["state"]?["menus"];
        if (menus?["active_menu"]?["status"]?.GetValue<string>() != "available" ||
            menus["active_menu"]?["value"]?["type"]?.GetValue<string>() != "ShopMenu" ||
            menus["active_menu"]?["value"]?["is_open"]?.GetValue<bool>() != true ||
            menus["shop_stock"]?["status"]?.GetValue<string>() != "available" ||
            menus["shop_stock"]?["value"] is not JsonObject shop || shop["shop_id"]?.GetValue<string>() != step.ShopId ||
            shop["currency"]?.GetValue<int>() != 0 || shop["executor_purchase_enabled"]?.GetValue<bool>() != true ||
            shop["read_only"]?.GetValue<bool>() != false || shop["held_item_present"]?.GetValue<bool>() != false ||
            shop["shop_on_purchase_present"]?.GetValue<bool>() != false || shop["safety_timer"]?.GetValue<int>() is not <= 0 ||
            shop["entries"] is not JsonArray rows) return null;
        // Finite synchronized rows are not supported by the executor. Never
        // choose between alternative stock lines on behalf of an old order.
        if (rows.OfType<JsonObject>().Where(r => r["qualified_item_id"]?.GetValue<string>() == step.SeedQualifiedItemId)
                .Take(2).ToArray() is not [var row] || row["synced_key"]?.GetValue<string>() is not { Length: > 0 } key ||
            row["infinite_stock"]?.GetValue<bool>() != true || row["stock"]?.GetValue<int>() != int.MaxValue ||
            row["price"]?.GetValue<int>() is not int price || price > step.MaxUnitPrice ||
            ShopVisitQuote.Balance(JsonSerializer.SerializeToElement(row), step.SeedQualifiedItemId, price) is not int cash ||
            cash != before["state"]?["player"]?["money"]?["value"]?.GetValue<int>() ||
            cash < (long)step.RemainingQuantity * step.MaxUnitPrice)
            return null;
        return new(step.ShopId, step.SeedQualifiedItemId, key, price, cash, step.RemainingQuantity, "");
    }

    private bool SameQuote(ActionQueueItem buy) =>
        Parameter(buy, "expected_shop_id") == Shop && Parameter(buy, "qualified_item_id") == Item &&
        Parameter(buy, "expected_stock_id") == Stock && Parameter(buy, "expected_unit_price") == Number(Price) &&
        Parameter(buy, "quantity") == "1" && Parameter(buy, "expected_output_stack") == "1" &&
        Parameter(buy, "expected_output_quality") == "0";

    internal void ValidateQueue(JsonObject? compiled, string marker)
    {
        var queue = compiled?.Deserialize<ActionQueueEnvelope>(CropTeacherManagedSeedOwner.JsonOptions);
        if (queue is not { Status: "pending", Items: [{ OptionId: "executor.buy_shop_item" } buy, ..] } ||
            !SameQuote(buy) || queue.Items.Length != (Remaining == 1 ? 2 : 1) ||
            Remaining == 1 && queue.Items[1].OptionId != "executor.close_menu" ||
            queue.Items.Any(i => Parameter(i, MarkerKey) != marker || Parameter(i, RemainingKey) != Number(Remaining) ||
                Parameter(i, BalanceKey) != Number(Balance) || (Parameter(i, PreviousKey) ?? "") != PreviousMarker))
            throw new InvalidDataException("Compiled seed counter slice differs from its owned payment.");
    }
}
