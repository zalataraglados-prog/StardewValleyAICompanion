using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeWizardShrine
{
    public static bool Authorized(TrainingExecutionRequest request) =>
        request.CustomizationMode == "wizard_shrine" && request.ConfirmCustomization == true &&
        !string.IsNullOrWhiteSpace(request.CustomizationReason) &&
        request.CustomizationPriceGold == 500 && request.CustomizationMoneyBefore >= 500;

    public static bool CanPay(TrainingExecutionRequest request, int money) =>
        Authorized(request) && money == request.CustomizationMoneyBefore;

    // WizardShrine_Yes charges on opening the editor, not on the final OK.
    public static bool ChargeMatches(TrainingExecutionRequest request, int money) =>
        Authorized(request) && money == request.CustomizationMoneyBefore - request.CustomizationPriceGold;

    public static bool IsOwnQuestion(object? opened, object current, string key, bool callback) =>
        ReferenceEquals(opened, current) && key == "WizardShrine" && !callback;
}
