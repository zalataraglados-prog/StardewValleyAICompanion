using System.Globalization;
using System.Xml.Linq;

namespace StardewAI.GoalConditionedBootstrap;

public static partial class NativeOutputObservationBoundary
{
    private static bool PickupStackMatches(PendingPickupAdmission admission, NativeObservedInventoryPayloadSlot slot, XElement resident)
    {
        if (admission.Item.RuntimeType != slot.RuntimeType || admission.Item.QualifiedItemId != slot.QualifiedItemId ||
            admission.Item.Quality != slot.Quality) return false;
        // Item.canStackWith on the pinned vanilla Object compares name and orderData,
        // not arbitrary modData or the whole serialized unit. Resident metadata survives.
        return ItemXmlValue(admission.Xml, "name") == ItemXmlValue(resident, "name") &&
            XNode.DeepEquals(PickupOptionalScalar(admission.Xml, "orderData"), PickupOptionalScalar(resident, "orderData"));
    }

    private static void ApplyPickupReceiveFlags(XElement resident, PendingPickupAdmission admission, int quantity,
        Dictionary<string, uint>? counters)
    {
        var incoming = admission.Xml;
        Require(bool.TryParse(ItemXmlValue(incoming, "hasBeenInInventory"), out var received),
            "pickup input lacks its original receive-history flag");
        if (received) return;
        var flag = PickupOptionalScalar(incoming, "setFlagOnPickup");
        Require(flag is null || flag.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))?.Value == "true",
            "pickup with a non-null mail flag requires its explicit receive-side-effect settlement");
        var history = resident.Elements("hasBeenInInventory").ToArray();
        Require(history.Length == 1 && !history[0].HasElements && bool.TryParse(history[0].Value, out _),
            "pickup resident receive-history flag is unavailable");
        history[0].Value = "true";
        if (counters is null) return;

        // Farmer.addItemToInventory calls OnItemReceived for each positive allocation.
        // Stone counts calls, not units. The ore counters use countAdded.
        var stat = admission.Item.QualifiedItemId switch
        {
            "(O)390" => "stoneGathered",
            "(O)378" => "copperFound",
            "(O)380" => "ironFound",
            "(O)384" => "goldFound",
            "(O)386" => "iridiumFound",
            _ => null
        };
        if (stat is not null)
            counters[stat] = checked(counters.GetValueOrDefault(stat) + (stat == "stoneGathered" ? 1u : (uint)quantity));
    }

    private static XElement? PickupOptionalScalar(XElement root, string name)
    {
        var fields = root.Elements(name).ToArray();
        Require(fields.Length <= 1 && fields.All(field => !field.HasElements), "pickup XML scalar repeats or is nested: " + name);
        return fields.SingleOrDefault();
    }

    private static void SetPickupXmlStack(XElement root, int count)
    {
        _ = ItemXmlValue(root, "stack");
        root.Element("stack")!.Value = count.ToString(CultureInfo.InvariantCulture);
    }
}
