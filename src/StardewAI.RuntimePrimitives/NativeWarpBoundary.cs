using System;

namespace StardewAI.RuntimePrimitives
{
    // A completed event can still have a pending exit warp, even on the same map.
    public readonly struct NativeWarpBoundary
    {
        public NativeWarpBoundary(bool eventOver, bool hasLocationRequest, bool isWarping)
        {
            IsPending = eventOver || hasLocationRequest || isWarping;
        }

        public bool IsPending { get; }

        public bool CanConfirmExit(bool eventSeen, bool markEventSeen, bool eventUp) =>
            !IsPending && (eventSeen || (!markEventSeen && !eventUp));

        public string? MovementBlock(string? source, string? current)
        {
            if (IsPending)
                return "movement_location_transition_pending";
            if (string.IsNullOrWhiteSpace(current))
                return "movement_current_location_unavailable";
            // Older relative requests have no map binding. When present, the
            // binding names the map containing the tile, never the arrival map.
            if (!string.IsNullOrWhiteSpace(source) && !string.Equals(source, current, StringComparison.Ordinal))
                return "movement_source_location_changed";
            return null;
        }
    }
}
