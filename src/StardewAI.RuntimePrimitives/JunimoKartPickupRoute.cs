using System;

namespace StardewAI.RuntimePrimitives
{
    /// <summary>One forecast per path. The bits refer to the same active pickup snapshot for all candidates.</summary>
    public struct JunimoKartPickupRoute
    {
        private ulong touched;
        public int Coins { get; private set; }
        public int Fruits { get; private set; }

        public void Observe(int index, bool fruit, int left, int top, int right, int bottom,
            float cartX, float cartY)
        {
            if ((uint)index >= 64)
                throw new ArgumentOutOfRangeException(nameof(index));
            var bit = 1UL << index;
            var x = (int)cartX;
            var y = (int)cartY;
            if ((touched & bit) != 0 || x + 4 <= left || x - 4 >= right || y <= top || y - 12 >= bottom)
                return;
            touched |= bit;
            if (fruit) Fruits++;
            else Coins++;
        }

        // One of each fruit spawns per course. Completion value is conditional on finishing,
        // never a score receipt. Only the game awards points.
        public int Value(int alreadyCollected)
        {
            var completesSet = alreadyCollected < 3 && alreadyCollected + Fruits >= 3;
            return Coins * 30 + Fruits * 1000 + (completesSet ? 5000 : 0);
        }

        public static bool CanRetryEdge(float gap, float contact, bool grounded, float grace, float speed)
        {
            // Native input decrements grace before consuming a press. Leave two
            // ticks plus a margin for the final attempt. Never wait for a rock.
            return gap <= 12f && contact > Math.Max(24f, speed * 0.25f) &&
                (grounded || grace > 2.5f / 60f);
        }

        public static bool MayPrefer(float runway, float safest, bool optional, int gain)
        {
            // Optional detours need two full tiles after landing. For a forced
            // crossing protect short shelves and allow at most one tile of slack.
            if (optional)
                return gain > 0 && runway >= 32f;
            return runway >= Math.Max(Math.Min(safest, 32f), safest - 16f);
        }
    }
}
