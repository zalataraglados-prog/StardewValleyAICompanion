using System.Collections.Generic;

namespace StardewAI.RuntimePrimitives
{
    public sealed class NativeHeavyHitterProgress
    {
        private readonly List<int> observedHealth = new List<int>();
        private bool nativeStartObserved;
        private int unacknowledgedPulses;

        public NativeHeavyHitterProgress(int healthBefore, int maxSwings)
        {
            MaxSwings = maxSwings;
            observedHealth.Add(healthBefore);
        }

        public int MaxSwings { get; }
        public int SwingCount { get; private set; }
        public bool ActionIssued { get; private set; }
        public IReadOnlyList<int> ObservedHealth => observedHealth;

        public bool CanIssueAction()
        {
            return !ActionIssued && SwingCount < MaxSwings;
        }

        public void MarkActionIssued()
        {
            if (CanIssueAction())
            {
                ActionIssued = true;
                nativeStartObserved = false;
            }
        }

        // A pulse may be ignored on map entry. Impact, on the other hand, can
        // remove the container several frames before native movement is released.
        public NativeToolActionDecision ObservePulse(
            NativeToolActionObservation player, bool releasingButton, bool targetRemoved, int? health)
        {
            if (!ActionIssued)
                return new NativeToolActionDecision(NativeToolActionCommand.Block, "target_removed_before_native_action");

            nativeStartObserved |= player.UsingTool || player.PauseForSingleAnimation ||
                targetRemoved || (health.HasValue && health.Value < observedHealth[observedHealth.Count - 1]);
            if (releasingButton || !player.IsIdle)
                return new NativeToolActionDecision(NativeToolActionCommand.None);

            if (!nativeStartObserved)
            {
                ActionIssued = false;
                // Keep missed input bounded without charging it as a real swing.
                return ++unacknowledgedPulses >= 30
                    ? new NativeToolActionDecision(NativeToolActionCommand.Block, "native_tool_action_did_not_start")
                    : new NativeToolActionDecision(NativeToolActionCommand.None);
            }

            unacknowledgedPulses = 0;
            if (targetRemoved)
                RecordRemoval();
            else
                RecordCompletedSwing(health);
            return new NativeToolActionDecision(NativeToolActionCommand.CycleCompleted);
        }

        public void RecordCompletedSwing(int? remainingHealth)
        {
            if (!ActionIssued)
            {
                return;
            }

            SwingCount++;
            ActionIssued = false;
            RecordHealth(remainingHealth);
        }

        public void RecordRemoval()
        {
            RecordCompletedSwing(0);
            RecordHealth(0);
        }

        private void RecordHealth(int? health)
        {
            if (health.HasValue && (observedHealth.Count == 0 || observedHealth[observedHealth.Count - 1] != health.Value))
            {
                observedHealth.Add(health.Value);
            }
        }
    }
}
