using System;

namespace StardewAI.RuntimePrimitives
{
    /// <summary>Distances are relative to the current cart, except for the obstacle exit.</summary>
    public readonly struct JunimoKartApproach
    {
        private readonly float gap;
        private readonly float contact;
        private readonly float step;

        public JunimoKartApproach(float gap, float obstacle, float obstacleExitX,
            float movingContact, float step, float playerX)
        {
            this.gap = gap;
            this.step = step;
            contact = Math.Min(obstacle, movingContact);
            var distance = Math.Min(gap, contact);
            // On a gap, the simulated landing determines rail support. Only a
            // solid obstacle requires the rear of the cart to clear its right edge.
            MinimumLandingX = obstacle == distance ? obstacleExitX : playerX + distance;
        }

        public float MinimumLandingX { get; }

        public bool ShouldPlan(float triggerDistance, bool movingNearby = false)
        {
            // Reserve three simulation ticks or 12 pixels for a bare edge.
            // A nearby obstacle can require an earlier takeoff.
            return contact <= triggerDistance || (movingNearby && gap <= triggerDistance) ||
                gap <= Math.Min(triggerDistance, Math.Max(12f, step * 3f));
        }

        // Keep a track sample in reserve. Allow for the slow start of a jump
        // before a collision, even if the current landing search failed.
        public bool CanRetry => gap > step + 4f && contact > step * 6f + 4f;
    }
}
