using System.Text.Json.Serialization;

namespace StardewAI.Contracts.Training;

// Additional constraints only. Spending authority remains the current portfolio marker.
public sealed class OwnedSeedCounterBinding
{
    [JsonPropertyName("marker")]
    public string Marker { get; set; } = string.Empty;

    [JsonPropertyName("previous_marker")]
    public string PreviousMarker { get; set; } = string.Empty;

    [JsonPropertyName("remaining_before")]
    public int RemainingBefore { get; set; }

    [JsonPropertyName("money_before")]
    public int MoneyBefore { get; set; }
}
