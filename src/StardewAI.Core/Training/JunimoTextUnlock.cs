using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

// Reading the invitation and travelling to the tower are successive stages
// of the same unlock. Only the native event can actually grant literacy.
internal static class JunimoTextUnlock
{
    internal const string Invitation = "wizardJunimoNote";

    internal static bool NeedsLetter(SnapshotEnvelope snapshot) => Pending(snapshot, delivered: false);

    internal static bool NeedsVisit(SnapshotEnvelope snapshot) =>
        Pending(snapshot, delivered: true) &&
        TryReadStrictStateFieldValue(snapshot, "quests", "mail_received", out var mail) &&
        mail.ValueKind == JsonValueKind.Array &&
        mail.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.ValueEquals("seenJunimoNote")) &&
        mail.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.ValueEquals(Invitation));

    private static bool Pending(SnapshotEnvelope snapshot, bool delivered) =>
        TryReadStrictStateFieldValue(snapshot, "world_progress", "community_center", out var center) &&
        center.ValueKind == JsonValueKind.Object && ReadNullableBool(center, "joja_membership_received") == false &&
        ReadNullableBool(center, "can_read_junimo_text") != true && ReadNullableBool(center, "completed") != true &&
        center.TryGetProperty("lifecycle", out var life) && life.ValueKind == JsonValueKind.Object &&
        ReadString(life, "projection_status") == "complete_locked_base_1.6.15" &&
        ReadBool(life, "door_unlock_received") && ReadBool(life, "first_junimo_note_seen") &&
        ReadNullableBool(life, "wizard_letter_received") == delivered &&
        ReadNullableBool(life, "all_area_completion_mails_received") == false &&
        ReadNullableBool(life, "can_read_junimo_text_received") == false &&
        life.TryGetProperty("junimo_text_event", out var entry) && entry.ValueKind == JsonValueKind.Object &&
        ReadString(entry, "event_id") == "112" && ReadBool(entry, "asset_locked") &&
        ReadNullableBool(entry, "event_seen") == false && ReadNullableBool(entry, "event_active") == false;
}
