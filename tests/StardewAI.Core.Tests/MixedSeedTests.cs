using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Training;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed partial class CandidateOptionAvailabilityEvaluatorTests
{
    private static EventCandidate[] MixedSeedCandidates(string item = "770", string projection = "472",
        bool occupied = false, bool ordinary = false, int stack = 1, bool allows = true, int days = 27, int slot = 5)
    {
        object Field(object value) => new { value, status = "available", source = new { kind = "game_object", path = "test" },
            adapter = "test", read_at_tick = 1, confidence = 1 };
        object Slot(int index, string id, int count) => new { slot_index = index, item_id = id, qualified_item_id = "(O)" + id,
            stack = count, seed_id = id == "770" ? "475" : id };
        object TileSeed(int index, string id) => new { slot_index = index, seed_id = id, hard_rule_allows_planting = allows,
            can_mature_before_season_end_with_paddy_if_eligible = true, days_remaining_in_season = days,
            adjusted_grow_days_with_paddy_if_eligible = 4 };
        var seeds = new List<object> { Slot(5, item, stack) };
        var results = new List<object> { TileSeed(slot, projection) };
        if (ordinary)
        {
            seeds.Add(Slot(6, "472", 3));
            results.Add(TileSeed(6, "472"));
        }
        var snapshot = Snapshot(JsonSerializer.Serialize(new
        {
            player = new { location_id = Field("Farm"), tile_x = Field(4), tile_y = Field(6),
                inventory = Field(seeds), seed_inventory = Field(seeds) },
            current_location = new { planting_context = Field(new { location_id = "Farm", season = "spring",
                hoe_dirt_tiles = new[] { new { tile_x = 5, tile_y = 6, has_crop = occupied, seed_results = results } } }) },
            farm = new { crop_catalog = Field(new[] { "472", "474", "475", "427", "429" }.Select(id =>
                new { seed_id = id, grow_days = id == "474" ? 12 : 6, harvest_item_id = "24",
                    harvest_item_qualified_id = "(O)24", harvest_unit_sale_price = 35 })) },
            locations = new { collision_grid = Field(new { width = 80, height = 65, notable_tiles = Array.Empty<int>() }) },
            menus = new { active_menu = Field(new { is_open = false, type = "none" }) }
        }));
        return new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["executor.plant_seed"], true)
            .Options.Single().EventCandidates;
    }

    [Theory]
    [InlineData("770", "472")]
    [InlineData("770", "770")]
    [InlineData("MixedFlowerSeeds", "427")]
    [InlineData("MixedFlowerSeeds", "MixedFlowerSeeds")]
    public void MixedSeedUsesPhysicalPacketAndNoPromisedHarvest(string item, string projection)
    {
        var candidate = Assert.Single(MixedSeedCandidates(item, projection));
        Assert.True(candidate.Available, string.Join(",", candidate.BlockReasons));
        Assert.Equal("plant:Farm:5,6:" + item, candidate.CandidateId);
        Assert.Equal("(O)" + item, candidate.QualifiedItemId);
        Assert.Equal(1, candidate.Quantity);
        Assert.Equal(5, candidate.SlotIndex);
        Assert.Contains(candidate.Parameters, p => p.Name == "seed_id" && p.Value == item);
        Assert.Contains(candidate.Parameters, p => p.Name == "inventory_slot_index" && p.Value == "5");
        Assert.DoesNotContain(candidate.Parameters, p => p.Name.StartsWith("harvest_"));
        Assert.DoesNotContain("harvest_", candidate.ExpectedEffect);
        Assert.DoesNotContain("adjusted_grow_days=", candidate.ExpectedEffect);
    }

    [Fact]
    public void MixedSeedAndOrdinarySeedWithSameProjectedCropStayDistinct()
    {
        var rows = MixedSeedCandidates(ordinary: true);
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.True(row.Available));
        Assert.Contains(rows, row => row.ItemId == "770" && row.SlotIndex == 5 && row.Quantity == 1);
        Assert.Contains(rows, row => row.ItemId == "472" && row.SlotIndex == 6 && row.Quantity == 3);
    }

    [Fact]
    public void MixedSeedStillNeedsUsableTileStockAndTime()
    {
        Assert.DoesNotContain(MixedSeedCandidates(occupied: true), c => c.Available);
        Assert.DoesNotContain(MixedSeedCandidates(stack: 0), c => c.Available);
        Assert.DoesNotContain(MixedSeedCandidates(allows: false), c => c.Available);
        Assert.DoesNotContain(MixedSeedCandidates(days: 5), c => c.Available);
        Assert.DoesNotContain(MixedSeedCandidates(slot: 7, ordinary: true), c => c.Available && c.SlotIndex == 7);
    }

    [Fact]
    public void MixedSeedSixOpenTilesSpendOnePacketAtMostOnce()
    {
        var packet = Assert.Single(MixedSeedCandidates());
        var choices = Enumerable.Range(0, 6).Select(i => new PolicyEventCandidatePrediction
        {
            CandidateId = $"plant:Farm:{5 + i},6:770", Kind = packet.Kind,
            Rank = i + 1, TimelineStatus = "ready_now", LocationId = "Farm", TileX = 5 + i, TileY = 6,
            ItemId = packet.ItemId, QualifiedItemId = packet.QualifiedItemId, SlotIndex = packet.SlotIndex,
            Quantity = packet.Quantity, ExpectedEffect = packet.ExpectedEffect, EstimatedTicks = 60
        });
        var plan = new DailyPlanCompiler().Compile(choices, "state.1", maxCandidates: 6);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("plant_seed", step.Kind);
        Assert.Contains(step.Parameters, p => p.Name == "inventory_slot_index" && p.Value == "5");
        Assert.Contains(step.Parameters, p => p.Name == "seed_id" && p.Value == "770");
        Assert.DoesNotContain(step.Parameters, p => p.Name.Contains("harvest"));
    }

    [Fact]
    public void MixedSeedCannotSatisfyReservedParsnipRequest()
    {
        var request = new TrainingExecutionRequest { CropSeedPlantingVersion = 1, InventorySlotIndex = 5,
            QualifiedItemId = "(O)770", SeedId = "472", SeedInventoryQuality = 0, ExpectedStackBefore = 1, ExpectedStackAfter = 0 };
        Assert.False(CropSeedPlantingInventoryContract.MatchesNativeSlot(request, 5, "(O)770", "770", "472", 0, 1));
    }

    [Theory]
    [InlineData("770", "spring", false, "472,474,475")]
    [InlineData("770", "summer", false, "487,483,482,484")]
    [InlineData("770", "fall", false, "487,488,489,490")]
    [InlineData("770", "winter", true, "479,833,481,478")]
    [InlineData("MixedFlowerSeeds", "spring", true, "427,429")]
    [InlineData("MixedFlowerSeeds", "fall", false, "431,425")]
    [InlineData("MixedFlowerSeeds", "summer", false, "455,453,431")]
    public void MixedSeedProjectionEnumeratesNativePossibilities(string id, string season, bool island, string outcomes)
    {
        Assert.Equal(outcomes.Split(','), MixedSeedOutcomes.Possible(id, season, island));
    }
}
