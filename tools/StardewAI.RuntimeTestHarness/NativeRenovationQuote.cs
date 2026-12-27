using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeRenovationQuote
{
    // The shop returns its charge. Only the region click applies the signed price.
    public static bool Matches(TrainingExecutionRequest request, string id, string roomId, int price,
        int money, bool purchased)
    {
        var refund = price < 0 && purchased;
        var balance = price < 0 && !refund ? money : (long)money - price;
        return id == request.RenovationId && roomId == request.RenovationRoomId &&
            price == request.Price && money == request.ExpectedMoneyBefore && money >= price &&
            request.RenovationFirstPurchaseMailId == "FirstPurchase_" + roomId &&
            purchased == request.RenovationFirstPurchaseMailBefore && refund == request.RenovationRefundEligible &&
            (price >= 0 || purchased) == request.ExpectedRenovationFirstPurchaseMailAfter &&
            balance == request.ExpectedMoneyAfter;
    }
}
