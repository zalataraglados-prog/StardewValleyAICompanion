using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

// No payment is ever issued here. This is the in-process part of a retained
// visit: a reopened shop with the same stock keys is still a different menu.
internal sealed class SeedCounterSession
{
    private WeakReference<object>? menu;
    private WeakReference<object>? row;
    private TrainingExecutionRequest? paid;

    private static bool Same(WeakReference<object>? reference, object? current) =>
        reference != null && reference.TryGetTarget(out var target) && ReferenceEquals(target, current);

    internal bool AllowsPayment(TrainingExecutionRequest request, object current, object sale, string shop, int money)
    {
        if (request.OwnedSeedCounter is not { } order) return true;
        if (string.IsNullOrWhiteSpace(order.Marker) || order.RemainingBefore < 1 || order.MoneyBefore != money ||
            request.ExpectedShopId != shop || request.Quantity != 1 || request.ExpectedOutputStack != 1 ||
            request.ExpectedOutputQuality != 0 || request.ExpectedUnitPrice is not > 0 ||
            request.MaxUnitPrice != request.ExpectedUnitPrice || string.IsNullOrWhiteSpace(request.ExpectedStockId) ||
            string.IsNullOrWhiteSpace(request.QualifiedItemId)) return false;

        if (string.IsNullOrEmpty(order.PreviousMarker))
            return !Same(menu, current);
        return Same(menu, current) && Same(row, sale) && paid?.OwnedSeedCounter is { } previous &&
            request.RunId == paid.RunId && order.Marker != previous.Marker && order.PreviousMarker == previous.Marker &&
            previous.RemainingBefore - 1 == order.RemainingBefore && previous.MoneyBefore - paid.ExpectedUnitPrice == money &&
            paid.ExpectedShopId == shop && paid.ExpectedStockId == request.ExpectedStockId &&
            paid.QualifiedItemId == request.QualifiedItemId && paid.ExpectedUnitPrice == request.ExpectedUnitPrice;
    }

    internal void RecordPayment(TrainingExecutionRequest request, object current, object sale)
    {
        menu = new(current);
        row = new(sale);
        paid = request;
    }

    internal bool AllowsClose(TrainingExecutionRequest request, object? current, string? shop) =>
        request.OwnedSeedCounter is null ||
        request.OwnedSeedCounter is { RemainingBefore: 1 } order && Same(menu, current) &&
        paid?.OwnedSeedCounter is { RemainingBefore: 1 } previous && paid.RunId == request.RunId &&
        paid.QueueId == request.QueueId && order.Marker == previous.Marker && request.ExpectedShopId == shop &&
        paid.ExpectedShopId == shop;
}
