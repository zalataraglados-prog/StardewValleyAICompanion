using StardewAI.Contracts.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class NativePickupInventoryBoundaryTests
{
    private static WateringWireFixture FirstEquip(bool fromEmpty = false)
    {
        var f = WateringMetadataFixture();
        var calls = f.Receipt.WateringToolMetadataCalls!;
        var equip = calls[0];
        equip.Kind = "equip";
        equip.InventoryHistoryValue = null;
        equip.Equip = new NativeWateringEquipObservation
        {
            SelectedSlotIndex = 1, PreviousEquippedIsNull = fromEmpty,
            PreviousEquippedReferenceId = fromEmpty ? null : Guid.NewGuid().ToString("N"),
            EquippedReferenceId = equip.ItemReferenceId
        };
        foreach (var call in calls) call.FacingDirection = 3;
        calls[1].Direction = 3;
        calls[2].GameTick = calls[1].GameTick;
        return f;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstWateringReplaysObservedEquipEvenWhenTheSetterHookWasNotCalled(bool fromEmpty)
    {
        var f = FirstEquip(fromEmpty);
        var raw = f.Raw();
        Assert.True(f.Read().PersistedToolMetadataVerified);
        Assert.Equal(raw, f.Raw());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WateringReplaysTheActualSetterAfterEquipInTheSameTick(bool value)
    {
        var f = FirstEquip();
        var calls = f.Receipt.WateringToolMetadataCalls!;
        var setter = CloneWatering(calls[0]);
        setter.Kind = "inventory_history";
        setter.Equip = null;
        setter.InventoryHistoryValue = value;
        setter.Ordinal = 2;
        calls[1].Ordinal = 3;
        calls[2].Ordinal = 4;
        f.Receipt.WateringToolMetadataCalls = [calls[0], setter, calls[1], calls[2]];
        if (value) Assert.True(f.Read().PersistedToolMetadataVerified);
        else Assert.Throws<InvalidDataException>(() => f.Read());
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("same-ref")]
    [InlineData("other-slot")]
    [InlineData("other-reference")]
    [InlineData("unknown-previous")]
    [InlineData("contradictory-previous")]
    [InlineData("setter")]
    [InlineData("incomplete")]
    [InlineData("out-of-order")]
    [InlineData("unrelated-call")]
    public void WateringCannotCreditUnprovenEquip(string fault)
    {
        var f = FirstEquip();
        var calls = f.Receipt.WateringToolMetadataCalls!;
        var call = calls[0];
        var equip = call.Equip!;
        switch (fault)
        {
            case "absent": call.Equip = null; break;
            case "same-ref": equip.PreviousEquippedReferenceId = call.ItemReferenceId; break;
            case "other-slot": equip.SelectedSlotIndex++; break;
            case "other-reference": equip.EquippedReferenceId = Guid.NewGuid().ToString("N"); break;
            case "unknown-previous": equip.PreviousEquippedIsNull = null; break;
            case "contradictory-previous": equip.PreviousEquippedIsNull = true; break;
            case "setter": call.InventoryHistoryValue = true; break;
            case "incomplete": call.Completed = false; break;
            case "out-of-order": call.GameTick = calls[1].GameTick + 1; break;
            case "unrelated-call": calls[1].Equip = equip; break;
        }
        Assert.Throws<InvalidDataException>(() => f.Read());
    }
}
