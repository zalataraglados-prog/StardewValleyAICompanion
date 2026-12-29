using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;

static partial class Program
{
    private static void
        ApplyStorageRequestFields(
            TrainingExecutionRequest request,
            JsonObject? item)
    {
        // Both commands carry the selected output's storage contract. A craft
        // can already consume materials before the managed receipt is checked.
        if (request.OptionId is not ("executor.place_storage" or "executor.craft_storage_item"))
        {
            return;
        }

        request.NativeStorageBranch =
            ReadQueueParameterString(
                item,
                "native_storage_branch");
        request.SpecialChestType =
            ReadQueueParameterString(
                item,
                "special_chest_type");
        request.ExpectedStorageCapacity =
            ReadQueueParameterInt(
                item,
                "actual_capacity");
        request.StorageRole =
            ReadQueueParameterString(
                item,
                "storage_role");
    }
}
