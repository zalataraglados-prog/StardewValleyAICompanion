using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Objects;
using StardewValley.Tools;
using StardewAI.RuntimePrimitives;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private NativeToolActionDecision PollNativeHeavyHitterAction(
        NativeHeavyHitterActionState state,
        BreakableContainer? container)
    {
        var releasing = state.ButtonHeld;
        if (releasing)
        {
            if (!TryApplySmapiButtonOverride(HeavyHitterInputButton(state.Tool), pressed: false, out var reason))
                return new NativeToolActionDecision(NativeToolActionCommand.Block, reason);
            state.ButtonHeld = false;
        }
        return state.Progress.ObservePulse(ObserveNativeToolAction(), releasing, container is null,
            container is null ? null : ReadBreakableContainerHealth(container));
    }

    private bool TryTickNativeHeavyHitterAction(
        NativeHeavyHitterActionState state,
        Point target,
        out string blockReason)
    {
        blockReason = string.Empty;
        if (!ObserveNativeToolAction().IsIdle)
        {
            return true;
        }

        if (!state.Progress.CanIssueAction())
        {
            blockReason = "swing_budget_exceeded";
            return false;
        }

        SelectTool(state.Tool);
        Game1.player.faceDirection(DirectionTo(Game1.player.TilePoint, target));
        Game1.player.lastClick = new Vector2(
            target.X * Game1.tileSize + Game1.tileSize / 2,
            target.Y * Game1.tileSize + Game1.tileSize / 2);
        if (!TryApplySmapiButtonOverride(HeavyHitterInputButton(state.Tool), pressed: true, out var inputReason))
        {
            blockReason = inputReason;
            return false;
        }

        state.ButtonHeld = true;
        state.Progress.MarkActionIssued();
        return true;
    }

    private void ReleaseNativeHeavyHitterAction(NativeHeavyHitterActionState state)
    {
        if (!state.ButtonHeld)
            return;
        TryApplySmapiButtonOverride(HeavyHitterInputButton(state.Tool), pressed: false, out _);
        state.ButtonHeld = false;
    }

    private void CancelNativeHeavyHitterAction(NativeHeavyHitterActionState state, int restoreSlot)
    {
        ReleaseNativeHeavyHitterAction(state);
        if (!Context.IsWorldReady || !ReferenceEquals(Game1.player.CurrentTool, state.Tool))
            return;
        if (ObserveNativeToolAction().IsIdle)
            RestoreSlot(restoreSlot);
        else
            deferredCombatRestoreSlotIndex ??= restoreSlot;
    }

    private static SButton HeavyHitterInputButton(Tool tool)
    {
        return tool is MeleeWeapon ? SButton.MouseLeft : SButton.C;
    }

    private sealed class NativeHeavyHitterActionState
    {
        public NativeHeavyHitterActionState(Tool tool, int healthBefore, int maxSwings)
        {
            Tool = tool;
            Progress = new NativeHeavyHitterProgress(healthBefore, maxSwings);
        }

        public Tool Tool { get; }
        public NativeHeavyHitterProgress Progress { get; }
        public int MaxSwings => Progress.MaxSwings;
        public int SwingCount => Progress.SwingCount;
        public bool ButtonHeld { get; set; }
        public IReadOnlyList<int> ObservedHealth => Progress.ObservedHealth;

    }
}
