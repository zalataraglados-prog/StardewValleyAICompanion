using System;

namespace StardewAI.RuntimePrimitives
{
    public enum ShipSummaryClosePhase
    {
        WaitReady,
        Press,
        WaitClose
    }

    // One instance per recovery or sleep transaction. The host observes the menu and owns input.
    public sealed class NativeShippingSummaryClose
    {
        private const int CloseTimeoutTicks = 120;
        private const int MaximumRetries = 3;
        private int pressedAt;

        public ShipSummaryClosePhase Phase { get; private set; } = ShipSummaryClosePhase.WaitReady;
        public int Retries { get; private set; }

        // Each observation can advance at most one phase. Retry needs a fresh readiness observation.
        public bool Observe(int elapsedTicks, bool ready)
        {
            switch (Phase)
            {
                case ShipSummaryClosePhase.WaitReady:
                    if (ready)
                        Phase = ShipSummaryClosePhase.Press;
                    break;

                case ShipSummaryClosePhase.Press:
                    break;

                case ShipSummaryClosePhase.WaitClose:
                    if (ready && elapsedTicks - pressedAt > CloseTimeoutTicks)
                    {
                        if (++Retries > MaximumRetries)
                            return false;
                        Phase = ShipSummaryClosePhase.WaitReady;
                    }
                    break;
            }
            return true;
        }

        // Confirm only after the native dispatch returns. Failure is handled by the host.
        public void Pressed(int elapsedTicks)
        {
            if (Phase != ShipSummaryClosePhase.Press)
                throw new InvalidOperationException("Shipping summary input was not requested.");
            pressedAt = elapsedTicks;
            Phase = ShipSummaryClosePhase.WaitClose;
        }
    }
}
