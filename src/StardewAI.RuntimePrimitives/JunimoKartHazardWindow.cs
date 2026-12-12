using System;

namespace StardewAI.RuntimePrimitives
{
    public static class JunimoKartHazardWindow
    {
        // Return cart travel, not the initial gap. A moving hazard can enter the
        // lookahead from outside it, or leave before the cart ever reaches it.
        public static float FirstOverlapDistance(
            float playerX, float speed, float lookahead,
            float obstacleX, float velocityX, int localX, int width,
            Func<float, float, bool> overlapsVertically)
        {
            // The controller normally looks 0.75 s ahead, up to twice that
            // on a slow slope. Bound the work even if a cart is stationary.
            for (var tick = 0; tick <= 120; tick++)
            {
                // At the player collision check, later entities still occupy
                // the previous tick's box. Tick zero checks the observed state.
                var seconds = Math.Max(0, tick - 1) / 60f;
                var distance = speed * (tick / 60f);
                if (distance > lookahead)
                    break;

                var x = playerX + distance;
                var left = (int)(obstacleX + velocityX * seconds) + localX;
                // Native bounds truncate the two world positions separately.
                // Edge contact alone has zero area, so keep checking later ticks.
                if ((int)x + 4 > left && (int)x - 4 < left + width &&
                    overlapsVertically(seconds, x))
                    return distance;
            }

            return float.MaxValue;
        }
    }
}
