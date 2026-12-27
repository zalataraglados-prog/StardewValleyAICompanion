using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeJojaConfirmation
{
    public static bool BalanceMatches(TrainingExecutionRequest request, int money) =>
        request.Price is > 0 && money >= request.Price && request.ExpectedMoneyBefore == money &&
        request.ExpectedMoneyAfter == money - request.Price;

    public static bool OfferMatches(object mart, Delegate? answer, bool membership) =>
        answer is not null && ReferenceEquals(mart, answer.Target) &&
        answer.Method.Name == (membership ? "signUpForJoja" : "viewJojaNote");

    // JojaCDMenu iterates every hit, charging by the component name rather than its list index.
    public static bool ProjectMatches(TrainingExecutionRequest request, int price, IEnumerable<string> hits)
    {
        using var selected = hits.GetEnumerator();
        return price == request.Price && selected.MoveNext() && int.TryParse(selected.Current, out var button) &&
            button == request.ButtonNumber && !selected.MoveNext();
    }
}
