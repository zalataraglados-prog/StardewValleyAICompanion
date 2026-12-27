using System.Text.Json;
using StardewAI.RuntimePrimitives;
using StardewAI.Contracts.Training;

namespace StardewAI.Core.Tests;

public sealed partial class NativeShippingSourceGuardTests
{
    [Fact]
    public void SleepExecutorHasShipSummaryClosePhaseEnum()
    {
        Assert.Equal(new[] { "WaitReady", "Press", "WaitClose" }, Enum.GetNames<ShipSummaryClosePhase>());
        Assert.Contains("ShipSummaryClosePhase", RuntimeHarnessSource, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuUsesTickStateMachine()
    {
        var source = RuntimeHarnessSource;
        var summarySlice = Slice(source, "private void TickShipSummaryClosePhase", "private void ApplyShipSummaryInput");
        Assert.Contains("sleep.SummaryClose.Observe(sleep.ElapsedTicks,", summarySlice, StringComparison.Ordinal);
        Assert.Contains("sleep.SummaryClose.Phase != ShipSummaryClosePhase.Press", summarySlice, StringComparison.Ordinal);
        var close = new NativeShippingSummaryClose();
        Assert.Equal(ShipSummaryClosePhase.WaitReady, close.Phase);
        Assert.True(close.Observe(0, false));
        Assert.Equal(ShipSummaryClosePhase.WaitReady, close.Phase);
        Assert.Throws<InvalidOperationException>(() => close.Pressed(0));
        Assert.True(close.Observe(1, true));
        Assert.True(close.Observe(2, false));
        Assert.Equal(ShipSummaryClosePhase.Press, close.Phase);
        close.Pressed(3);
        Assert.Equal(ShipSummaryClosePhase.WaitClose, close.Phase);
        Assert.Throws<InvalidOperationException>(() => close.Pressed(3));
    }

    [Fact]
    public void SummaryTimeoutNeedsReadyMenuAndThreeRetriesWithFreshTicks()
    {
        var close = new NativeShippingSummaryClose();
        var independent = new NativeShippingSummaryClose();
        for (var retry = 0; retry <= 3; retry++)
        {
            var tick = 100 + retry * 150;
            Assert.Equal(ShipSummaryClosePhase.WaitReady, close.Phase);
            Assert.True(close.Observe(tick, true));
            Assert.Equal(ShipSummaryClosePhase.Press, close.Phase);
            close.Pressed(tick);
            Assert.True(close.Observe(tick + 120, true));
            Assert.Equal(ShipSummaryClosePhase.WaitClose, close.Phase);
            Assert.Equal(retry < 3, close.Observe(tick + 121, true));
            Assert.Equal(retry + 1, close.Retries);
        }
        Assert.Equal(ShipSummaryClosePhase.WaitClose, close.Phase);
        Assert.Equal(0, independent.Retries);
        Assert.True(independent.Observe(20, true));
        independent.Pressed(21);
        Assert.True(independent.Observe(900, false));
        Assert.Equal(ShipSummaryClosePhase.WaitClose, independent.Phase);
        Assert.Equal(0, independent.Retries);
    }

    [Fact]
    public void SleepExecutorShippingMenuChecksCanReceiveInputAndCurrentPage()
    {
        var source = RuntimeHarnessSource;
        var summarySlice = Slice(source, "private void TickShipSummaryClosePhase", "private void ApplyShipSummaryInput");
        Assert.Contains("CanReceiveInput", summarySlice, StringComparison.Ordinal);
        Assert.Contains("currentPage", summarySlice, StringComparison.Ordinal);
        Assert.Contains("CanReceiveInput() && shippingMenu.currentPage == -1", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetMethod", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetField", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetProperty", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("BindingFlags", summarySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuUsesNativeMenuButtonWithoutCursorMovement()
    {
        var source = RuntimeHarnessSource;
        var inputSlice = Slice(source, "private void ApplyShipSummaryInput", "private void CompleteSleep");
        Assert.Contains("DispatchNativeShippingSummaryClose(shippingMenu);", inputSlice, StringComparison.Ordinal);
        Assert.Contains("shippingMenu.receiveKeyPress(Microsoft.Xna.Framework.Input.Keys.Escape);", source, StringComparison.Ordinal);
        Assert.Contains("is not ShippingMenu", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.setMousePosition", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.getMouseX", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.getMouseY", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetProperty", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetField", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetMethod", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("BindingFlags", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetType().Name", inputSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuDefersPressUntilNativeMenuIsReady()
    {
        var source = RuntimeHarnessSource;
        var summarySlice = Slice(source, "private void TickShipSummaryClosePhase", "private void ApplyShipSummaryInput");
        Assert.Contains("shippingMenu.CanReceiveInput()", summarySlice, StringComparison.Ordinal);
        Assert.Contains("shippingMenu.currentPage == -1", summarySlice, StringComparison.Ordinal);
        Assert.Contains("sleep.SummaryClose.Observe(sleep.ElapsedTicks, shippingMenu.CanReceiveInput() && shippingMenu.currentPage == -1)", summarySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuHasNoPhysicalCursorDependency()
    {
        var source = RuntimeHarnessSource;
        var inputSlice = Slice(source, "private void ApplyShipSummaryInput", "private void CompleteSleep");
        Assert.DoesNotContain("shipping_summary_cursor_position_mismatch", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("SummaryPositionTarget", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("setMousePosition", inputSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuHasOneNativeDispatchPhase()
    {
        var source = RuntimeHarnessSource;
        var inputSlice = Slice(source, "private void ApplyShipSummaryInput", "private void CompleteSleep");
        Assert.Contains("ShipSummaryClosePhase.Press", inputSlice, StringComparison.Ordinal);
        Assert.Contains("sleep.SummaryClose.Pressed(sleep.ElapsedTicks);", inputSlice, StringComparison.Ordinal);
        Assert.True(inputSlice.IndexOf("DispatchNativeShippingSummaryClose(", StringComparison.Ordinal) <
            inputSlice.IndexOf("sleep.SummaryClose.Pressed(", StringComparison.Ordinal));
        Assert.Contains("DispatchNativeShippingSummaryClose(shippingMenu);", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("TryApplySmapiButtonOverride", inputSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuUsesEscapeNotMouseButtons()
    {
        var source = RuntimeHarnessSource;
        var inputSlice = Slice(source, "private void ApplyShipSummaryInput", "private void CompleteSleep");
        Assert.Contains("DispatchNativeShippingSummaryClose(shippingMenu);", inputSlice, StringComparison.Ordinal);
        Assert.Contains("Microsoft.Xna.Framework.Input.Keys.Escape", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SButton.MouseLeft", inputSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("SButton.MouseRight", inputSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuHasNoProhibitedClosureCalls()
    {
        var source = RuntimeHarnessSource;
        var summarySlice = Slice(source, "private void TickShipSummaryClosePhase", "private void CompleteSleep");
        Assert.DoesNotContain("receiveLeftClick", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("okClicked", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("exitThisMenu", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.activeClickableMenu = null", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetProperty", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetField", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetMethod", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("BindingFlags", summarySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetType().Name", summarySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuUsesDirectTypedAccessNotReflection()
    {
        var source = RuntimeHarnessSource;
        var summarySlice = Slice(source, "private void TickShipSummaryClosePhase", "private void CompleteSleep");
        Assert.Contains("ShippingMenu shippingMenu", summarySlice, StringComparison.Ordinal);
        Assert.Contains("shippingMenu.CanReceiveInput()", summarySlice, StringComparison.Ordinal);
        Assert.Contains("shippingMenu.currentPage", summarySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuCompletionOnlyAfterMenuNull()
    {
        var source = RuntimeHarnessSource;
        Assert.Contains("menu is null", source, StringComparison.Ordinal);
        Assert.Contains("\"post_sleep_menu_closed\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorShippingMenuDoesNotInstallAButtonOverride()
    {
        var source = RuntimeHarnessSource;
        var summarySlice = Slice(source, "private void ApplyShipSummaryInput", "private void CompleteSleep");
        Assert.DoesNotContain("TryApplySmapiButtonOverride", summarySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorOnUpdateTickingHasShipSummaryInputDispatch()
    {
        var source = RuntimeHarnessSource;
        var tickingSlice = Slice(source, "private void OnExecutorUpdateTicking", "private void StartTileMove");
        Assert.Contains("ApplyShipSummaryInput", tickingSlice, StringComparison.Ordinal);
        Assert.Contains("WaitForPostSleepStable", tickingSlice, StringComparison.Ordinal);
        Assert.Contains("is ShippingMenu", tickingSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ShippingMenu\"", tickingSlice, StringComparison.Ordinal);
        Assert.Contains("shipping_summary_input_dispatch_exception", tickingSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorNonShippingMenuPostSleepFailsClosed()
    {
        var source = RuntimeHarnessSource;
        Assert.Contains("menu is SaveGameMenu || Game1.game1.IsSaving || SaveGame.IsProcessing", source, StringComparison.Ordinal);
        Assert.Contains("native_save_not_completed", source, StringComparison.Ordinal);
        Assert.Contains("PostSleepWaitTicks > 1800", source, StringComparison.Ordinal);
        Assert.Contains("post_sleep_menu_not_closed", source, StringComparison.Ordinal);
        Assert.Contains("PostSleepWaitTicks", source, StringComparison.Ordinal);
        Assert.Contains("PostSleepWaitTicks > 600", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorAdvancesOnlySafePostSleepSystemDialogueThroughNativeInput()
    {
        var source = RuntimeHarnessSource;
        var dialogueSlice = Slice(source, "private void TickPostSleepDialogue", "private void TickShipSummaryClosePhase");
        Assert.Contains("CanAdvancePostSleepDialogue", source, StringComparison.Ordinal);
        Assert.Contains("!dialogue.isQuestion", dialogueSlice, StringComparison.Ordinal);
        Assert.Contains("dialogue.responses is null || dialogue.responses.Length == 0", dialogueSlice, StringComparison.Ordinal);
        Assert.Contains("!Game1.eventUp", dialogueSlice, StringComparison.Ordinal);
        Assert.Contains("dialogue.characterDialogue is null", dialogueSlice, StringComparison.Ordinal);
        Assert.Contains("TryApplySmapiLeftButtonOverride", dialogueSlice, StringComparison.Ordinal);
        Assert.Contains("PostSleepDialoguePhase.Press", dialogueSlice, StringComparison.Ordinal);
        Assert.Contains("PostSleepDialoguePhase.Release", dialogueSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("receiveLeftClick", dialogueSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.activeClickableMenu = null", dialogueSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("exitThisMenu", dialogueSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorHandsOffNewDayStoryEventWithoutConsumingItsDialogue()
    {
        var source = RuntimeHarnessSource;
        var entry = RuntimeHarnessSources.LoadFile("ModEntry.cs");
        var tickSlice = Slice(
            source,
            "private void TickSleep",
            "private bool TickSleepMoveToStand");
        var handoffSlice = Slice(
            source,
            "private static bool IsPostSleepStoryEventHandoff",
            "private bool TrySettlePostSleepReceipts");

        Assert.Contains(
            "IsPostSleepStoryEventHandoff(sleep, postSleepDialogue)",
            tickSlice,
            StringComparison.Ordinal);
        Assert.Contains(
            "post_sleep_story_event_handoff",
            tickSlice,
            StringComparison.Ordinal);
        Assert.Contains("Game1.CurrentEvent is not null", handoffSlice, StringComparison.Ordinal);
        Assert.Contains("Game1.eventUp", handoffSlice, StringComparison.Ordinal);
        Assert.Contains("!dialogue.isQuestion", handoffSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("TryApplySmapi", handoffSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("skipEvent", handoffSlice, StringComparison.Ordinal);
        Assert.Contains("!sleep.SawNativeSaveCommit", tickSlice, StringComparison.Ordinal);
        Assert.Contains(
            "native_save_not_completed_before_story_event_handoff",
            tickSlice,
            StringComparison.Ordinal);
        Assert.Contains(
            "helper.Events.GameLoop.Saved += OnNativeSaveCommitted",
            entry,
            StringComparison.Ordinal);
        Assert.Contains(
            "private void OnNativeSaveCommitted",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorCompleteSleepAndBlockedSleepReleaseLeftButton()
    {
        var source = RuntimeHarnessSource;
        Assert.Contains("private void CompleteSleep(ActiveSleep sleep", source, StringComparison.Ordinal);
        Assert.Contains("private void CompleteBlockedSleep(ActiveSleep sleep", source, StringComparison.Ordinal);
        var completeSlice = Slice(source, "private void CompleteSleep(ActiveSleep sleep", "private void CompleteBlockedSleep(ActiveSleep sleep");
        Assert.Contains("ReleaseSmapiLeftButtonOverride()", completeSlice, StringComparison.Ordinal);
        var blockedSlice = Slice(source, "private void CompleteBlockedSleep(ActiveSleep sleep", "private static TrainingExecutionResult CompletedSleep");
        Assert.Contains("ReleaseSmapiLeftButtonOverride()", blockedSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void StandaloneShippingSummaryRecoveryUsesNativeInputAndNeverDirectClosure()
    {
        var source = RuntimeHarnessSource;
        var recoverySlice = Slice(
            source,
            "private void StartShippingSummaryClose",
            "private static TrainingExecutionResult ShippingSummaryCloseResult");

        Assert.Contains("active.SummaryClose.Observe(active.ElapsedTicks, shippingMenu.CanReceiveInput() && shippingMenu.currentPage == -1)", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("active.SummaryClose.Phase != ShipSummaryClosePhase.Press", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("active.SummaryClose.Phase == ShipSummaryClosePhase.Press", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("active.SummaryClose.Pressed(active.ElapsedTicks);", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(Game1.activeClickableMenu, active.InitialMenu)", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("shippingMenu.CanReceiveInput()", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("shippingMenu.currentPage == -1", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("DispatchNativeShippingSummaryClose(shippingMenu);", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("shippingMenu.receiveKeyPress(Microsoft.Xna.Framework.Input.Keys.Escape);", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.setMousePosition", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.getMouseX", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.getMouseY", recoverySlice, StringComparison.Ordinal);
        Assert.Contains("shipping_summary_close_not_observed_after_retries", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.exitActiveMenu", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.activeClickableMenu = null", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("receiveLeftClick", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetMethod", recoverySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("GetField", recoverySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void TransparentMenuAdapterPublishesTypedShippingSummaryState()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "MenuReadAdapter.cs"));
        var shippingSlice = Slice(source, "private static object ReadShippingMenuState", "private static object ReadLevelUpMenuState");

        Assert.Contains("kind = \"shipping_summary\"", shippingSlice, StringComparison.Ordinal);
        Assert.Contains("menu.CanReceiveInput()", shippingSlice, StringComparison.Ordinal);
        Assert.Contains("menu.currentPage", shippingSlice, StringComparison.Ordinal);
        Assert.Contains("menu.okButton", shippingSlice, StringComparison.Ordinal);
        Assert.Contains("ready_for_native_ok", shippingSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("Reflection", shippingSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SettlementHelperIsCalledFromBothDayStartedAndPostSleep()
    {
        var source = RuntimeHarnessSource;
        var dayStartedSlice = Slice(source, "private void OnDayStartedForShippingReceipts", "private void ReconcileShippingReceipts");
        Assert.Contains("TrySettleActiveRunPendingShippingReceipts()", dayStartedSlice, StringComparison.Ordinal);

        var tickSleepSlice = Slice(source, "private void TickSleep", "private bool TickSleepMoveToStand");
        Assert.Contains("TrySettlePostSleepReceipts(sleep)", tickSleepSlice, StringComparison.Ordinal);

        var settlementSlice = Slice(
            source,
            "private bool TrySettlePostSleepReceipts",
            "private void TickShipSummaryClosePhase");
        Assert.Contains("TrySettleActiveRunPendingShippingReceipts()", settlementSlice, StringComparison.Ordinal);

        var calls = CountOccurrences(source, "TrySettleActiveRunPendingShippingReceipts()");
        Assert.True(calls >= 2, $"Expected >=2 calls to TrySettleActiveRunPendingShippingReceipts, found {calls}");
    }

    [Fact]
    public void PostSleepSettlementOccursAfterMenuNullAndBeforeCompleteSleep()
    {
        var source = RuntimeHarnessSource;
        var tickSleepSlice = Slice(source, "private void TickSleep", "private bool TickSleepMoveToStand");

        var menuNullIdx = tickSleepSlice.IndexOf("menu is null", StringComparison.Ordinal);
        var settlementIdx = tickSleepSlice.IndexOf("TrySettlePostSleepReceipts", StringComparison.Ordinal);
        var completeSleepIdx = tickSleepSlice.IndexOf("CompleteSleep(sleep, \"verified\"", StringComparison.Ordinal);

        Assert.True(menuNullIdx >= 0, "menu is null check not found in TickSleep");
        Assert.True(settlementIdx >= 0, "TrySettlePostSleepReceipts call not found in TickSleep");
        Assert.True(completeSleepIdx >= 0, "CompleteSleep call not found in TickSleep");
        Assert.True(menuNullIdx < settlementIdx,
            $"menu is null (pos {menuNullIdx}) must appear before TrySettlePostSleepReceipts (pos {settlementIdx})");
        Assert.True(settlementIdx < completeSleepIdx,
            $"TrySettlePostSleepReceipts (pos {settlementIdx}) must appear before CompleteSleep (pos {completeSleepIdx})");

        var settlementSlice = Slice(
            source,
            "private bool TrySettlePostSleepReceipts",
            "private void TickShipSummaryClosePhase");
        var blockedSleepIdx = settlementSlice.IndexOf("CompleteBlockedSleep(", StringComparison.Ordinal);
        var settlementThrewIdx = settlementSlice.IndexOf("post_sleep_receipt_settlement_threw", StringComparison.Ordinal);
        var returnFalseIdx = settlementSlice.IndexOf("return false;", StringComparison.Ordinal);

        Assert.True(blockedSleepIdx >= 0, "CompleteBlockedSleep call not found in settlement failure path");
        Assert.True(settlementThrewIdx > blockedSleepIdx,
            "Settlement failure reason must be passed to CompleteBlockedSleep");
        Assert.True(returnFalseIdx > settlementThrewIdx,
            "Settlement failure path must return false after blocking sleep");
    }

    [Fact]
    public void SmokeScriptNeverWritesReceiptStatusMutation()
    {
        var script = ShippingSmokeSource;
        Assert.DoesNotContain("AtomicWriteReceipt", script, StringComparison.Ordinal);
        Assert.DoesNotContain("WriteAllText", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Out-File", script, StringComparison.Ordinal);
        Assert.DoesNotContain("$receipt.status =", script, StringComparison.Ordinal);
        Assert.DoesNotContain("$receipt.Status =", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Set-Content -LiteralPath $receiptPath", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Set-Content -Path $receiptPath", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ShipExecutorSettlementHelperExistsWithExactName()
    {
        var source = RuntimeHarnessSource;
        Assert.Contains("private void TrySettleActiveRunPendingShippingReceipts", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepExecutorActiveSleepHasSummaryPhaseFields()
    {
        var source = RuntimeHarnessSource;
        var sleepClassSlice = Slice(source, "private sealed class ActiveSleep", "private enum PostSleepDialoguePhase");
        var recoverySlice = Slice(source, "private sealed class ActiveShippingSummaryClose", "private sealed class ActiveShipInventoryToBin");
        const string instance = "public NativeShippingSummaryClose SummaryClose { get; } = new();";
        Assert.Contains(instance, sleepClassSlice, StringComparison.Ordinal);
        Assert.Contains(instance, recoverySlice, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string source, string value)
    {
        int count = 0;
        int idx = 0;
        while ((idx = source.IndexOf(value, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += value.Length;
        }
        return count;
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var startIdx = source.IndexOf(startMarker, StringComparison.Ordinal);
        if (startIdx < 0) return string.Empty;
        var endIdx = source.IndexOf(endMarker, startIdx + startMarker.Length, StringComparison.Ordinal);
        if (endIdx < 0) return source.Substring(startIdx);
        return source.Substring(startIdx, endIdx - startIdx);
    }

    private static string FindRepositoryFile(params string[] parts)
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var dir = new DirectoryInfo(baseDir);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "StardewValleyAICompanion.sln")))
            dir = dir.Parent;
        if (dir == null) throw new InvalidOperationException("Cannot find repository root from " + baseDir);
        return Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
    }}
