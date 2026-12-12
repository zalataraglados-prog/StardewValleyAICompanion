using System;
using System.Collections.Generic;

namespace StardewAI.RuntimePrimitives
{
    // One snapshot per planning pass. All candidate jumps share its samples.
    public sealed class JunimoKartWispPath
    {
        private readonly List<(int Left, int Top)> samples = new List<(int, int)>();
        private readonly int anchorLeft;
        private readonly int anchorTop;
        private float age;

        public JunimoKartWispPath(float age, int anchorLeft, int anchorTop, int currentLeft, int currentTop)
        {
            this.age = age;
            this.anchorLeft = anchorLeft;
            this.anchorTop = anchorTop;
            // The player checks collisions before later entities update. A new
            // wisp may still have zero offset, so trust its observed first box.
            samples.Add((currentLeft, currentTop));
        }

        public (int Left, int Top) TopLeftAtPlayerTick(int tick)
        {
            if (tick < 1)
                throw new ArgumentOutOfRangeException(nameof(tick));

            while (samples.Count < tick)
            {
                age += 1f / 60f;
                var phase = age * 15f;
                var horizontal = 64f * (float)Math.Cos(Radians(phase * 3f));
                var drift = 32f * (float)(Math.Sin(Radians(phase)) - 1.0);
                var bob = 16f * (float)Math.Sin(Radians(phase * 6f));
                // Integer conversion precedes addition to the world anchor.
                samples.Add((anchorLeft + (int)horizontal, anchorTop + (int)(drift + bob)));
            }
            return samples[tick - 1];
        }

        private static float Radians(float degrees) => degrees * (float)Math.PI / 180f;
    }
}
