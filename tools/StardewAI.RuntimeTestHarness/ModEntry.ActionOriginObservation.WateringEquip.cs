using StardewAI.Contracts.Training;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private sealed partial class NativeCollectionObservation
    {
        // Farmer.Update compares these two physical references before doing anything else.
        // Harmony injects the _lastEquippedTool field, not the selected inventory item.
        internal static void WateringEquipPrefix(Farmer __instance, Tool? ____lastEquippedTool,
            out NativeWateringToolMetadataCall? __state)
        {
            __state = null;
            var scope = current;
            if (scope is null || !scope.request.ActionOriginWateringResources || !ReferenceEquals(scope.farmer, __instance))
                return;
            try
            {
                var tool = __instance.CurrentTool;
                if (tool is null || ReferenceEquals(tool, ____lastEquippedTool)) return;
                var slot = __instance.CurrentToolIndex;
                if (slot < 0 || slot >= __instance.Items.Count || !ReferenceEquals(__instance.Items[slot], tool))
                {
                    scope.Reject("watering_equip_selection_not_owned");
                    return;
                }
                __state = RecordWateringMetadataCall(tool, __instance, "equip");
                if (__state is not null)
                    __state.Equip = new()
                    {
                        SelectedSlotIndex = slot,
                        PreviousEquippedIsNull = ____lastEquippedTool is null,
                        PreviousEquippedReferenceId = ____lastEquippedTool is null ? null : ReferenceIds.For(____lastEquippedTool)
                    };
            }
            catch (Exception error)
            {
                scope.Reject("watering_equip_capture_failed:" + error.GetType().Name);
            }
        }

        internal static void WateringEquipPostfix(Farmer __instance, Tool? ____lastEquippedTool,
            bool __runOriginal, NativeWateringToolMetadataCall? __state)
        {
            if (__state is null) return;
            var scope = current;
            if (scope is null || !ReferenceEquals(scope.farmer, __instance)) return;
            try
            {
                if (!__runOriginal || ____lastEquippedTool is null || __state.Equip?.SelectedSlotIndex is not int slot ||
                    slot >= __instance.Items.Count || !ReferenceEquals(__instance.Items[slot], ____lastEquippedTool) ||
                    !ReferenceEquals(scope.capture.Location, __instance.currentLocation) || Game1.ticks != __state.GameTick)
                {
                    scope.Reject("watering_equip_transition_unconfirmed");
                    return;
                }
                __state.Equip.EquippedReferenceId = ReferenceIds.For(____lastEquippedTool);
                __state.Completed = __state.ItemReferenceId == __state.Equip.EquippedReferenceId;
            }
            catch (Exception error)
            {
                scope.Reject("watering_equip_confirmation_failed:" + error.GetType().Name);
            }
        }
    }
}
