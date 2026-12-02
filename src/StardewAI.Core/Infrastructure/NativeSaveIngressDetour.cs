namespace StardewAI.Core.Infrastructure;

public sealed record NativeSaveIngressDetour(string Origin, string Waypoint)
{
    public const string OriginParameter = "control_plane.native_save_ingress_origin";
    public const string WaypointParameter = "control_plane.native_save_ingress_waypoint";
}
