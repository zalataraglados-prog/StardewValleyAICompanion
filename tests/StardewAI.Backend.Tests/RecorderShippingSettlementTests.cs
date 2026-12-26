using System.Text.Json;
using StardewAI.DemonstrationRecorder;
using Stack = StardewAI.DemonstrationRecorder.WorldChangeFacts.Stack;
using Row = StardewAI.DemonstrationRecorder.ShippingSettlementFacts.Row;

namespace StardewAI.Backend.Tests;

public sealed class RecorderShippingSettlementTests
{
    private const int Total = 5;
    private static readonly Stack Bar = new("(O)335", 0, 1);
    private static readonly Stack Crop = new("(O)188", 0, 1);

    // Match the native private field shapes, including duplicate references in
    // the detail categories and the summary populated by parseItems.
    private sealed class Menu
    {
        private readonly List<List<Stack>> categoryItems = [[], [], [], [], [], []];
        private readonly List<int> categoryTotals = [0, 0, 0, 0, 0, 0];
        private readonly Dictionary<Stack, int> itemValues = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Stack, int> singleItemValues = new(ReferenceEqualityComparer.Instance);

        public Menu Add(int category, Stack item, int? price, int? unit)
        {
            categoryItems[category].Add(item);
            categoryItems[Total].Add(item);
            if (price.HasValue)
            {
                itemValues.Add(item, price.Value);
                categoryTotals[category] += price.Value;
                categoryTotals[Total] += price.Value;
            }
            if (unit.HasValue) singleItemValues.Add(item, unit.Value);
            return this;
        }
    }

    [Fact]
    public async Task StillOpenPageIsRecordedOncePerSessionButHasOneSettlementIdentity()
    {
        var root = Directory.CreateTempSubdirectory("recorder-reopen-");
        try
        {
            var menu = new Menu().Add(3, Bar, 120, 120);
            var counts = new List<int>();
            var ids = new List<string>();
            var repeats = new List<bool>();
            var samePriceOtherPage = new Menu().Add(3, Bar, 120, 120);
            foreach (var page in new Menu?[] { menu, menu, menu, null, samePriceOtherPage })
            {
                var recording = new RecordingSession(root.FullName, "fixture", "synthetic");
                for (int tick = 0; tick < 3; tick++)
                {
                    var settlement = facts.ReadOnce<Menu, Stack>(recording, page, Total, static item => item);
                    if (settlement is not null)
                        recording.Enqueue("shipping_settlement_observed", new { game_tick = tick, settlement });
                }
                await recording.FinalizeAsync("operator_stop");
                var events = File.ReadLines(recording.EventPath)
                    .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
                    .Where(row => row.GetProperty("event_type").GetString() == "shipping_settlement_observed")
                    .ToArray();
                counts.Add(events.Length);
                foreach (var row in events)
                {
                    var summary = row.GetProperty("payload").GetProperty("settlement");
                    ids.Add(summary.GetProperty("page_id").GetString()!);
                    repeats.Add(summary.GetProperty("previously_observed").GetBoolean());
                    Assert.Equal(120, summary.GetProperty("rows")[0].GetProperty("total_price").GetInt32());
                }
            }
            Assert.Equal(new[] { 1, 1, 1, 0, 1 }, counts);
            Assert.Equal(new[] { false, true, true, false }, repeats);
            Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));
            Assert.Single(ids.Take(3).Distinct());
            Assert.NotEqual(ids[0], ids[3]);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private readonly ShippingSettlementFacts facts = new();
    private readonly object sessionKey = new();
    private ShippingSettlementFacts.Summary? Read(Menu? menu) =>
        facts.ReadOnce<Menu, Stack>(sessionKey, menu, Total, static item => item);

    [Fact]
    public void EqualTotalsAndItemCountsKeepDifferentNativeQualityRowsWithoutCountingTheSummaryTwice()
    {
        var silver = Crop with { quality = 1, stack = 2 };
        var gold = Crop with { quality = 2 };
        var first = Read(new Menu().Add(0, silver, 100, 50).Add(3, Bar, 120, 120))!;
        var second = Read(new Menu().Add(0, Crop, 40, 40).Add(0, gold, 60, 60).Add(3, Bar, 120, 120))!;
        Assert.Equal(220, first.total_price);
        Assert.Equal(220, second.total_price);
        Assert.True(first.summary_items_readable);
        Assert.Equal(new Row[] { new(silver, 100, 50), new(Bar, 120, 120) }, first.rows);
        Assert.Equal(new Row[] { new(Crop, 40, 40), new(gold, 60, 60), new(Bar, 120, 120) }, second.rows);
    }

    [Fact]
    public void MissingMenuIsNotAZeroSettlementAndTheSameInstanceIsNeverReadTwice()
    {
        Assert.Null(Read(null));
        var menu = new Menu().Add(3, Bar, 120, 120);
        var first = Read(menu)!;
        menu.Add(0, Crop, 40, 40);
        Assert.Null(facts.ReadOnce<Menu, Stack>(sessionKey, menu, Total, _ => throw new InvalidOperationException()));
        Assert.Single(first.rows!);
        Assert.NotNull(Read(new Menu().Add(3, Bar, 120, 120)));
        Assert.Null(Read(menu));
    }

    [Fact]
    public void EqualStacksStaySeparateAndMissingPricesAreNotDerived()
    {
        var summary = Read(new Menu().Add(0, Crop, 40, null).Add(0, Crop with { }, null, 40)
            .Add(0, Crop with { }, 0, 0))!;
        Assert.Equal(new Row[] { new(Crop, 40, null), new(Crop, null, 40), new(Crop, 0, 0) }, summary.rows);
    }

    private sealed class PricesOnly
    {
        public readonly Dictionary<Stack, int> itemValues = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<Stack, int> singleItemValues = new(ReferenceEqualityComparer.Instance);
        public readonly string categoryTotals = "unreadable";
    }

    [Fact]
    public void WithoutSummaryReadEachPriceKeyByInstanceOnceAndKeepTheTotalUnknown()
    {
        var menu = new PricesOnly();
        menu.itemValues.Add(Crop, 40);
        menu.singleItemValues.Add(Crop, 40);
        menu.singleItemValues.Add(Crop with { }, 40);
        var result = facts.ReadOnce<PricesOnly, Stack>(sessionKey, menu, Total, s => s)!;
        Assert.False(result.summary_items_readable);
        Assert.Null(result.total_price);
        Assert.Equal(new Row[] { new(Crop, 40, 40), new(Crop, null, 40) }, result.rows);
        var unreadable = facts.ReadOnce<object, Stack>(sessionKey, new(), Total, s => s)!;
        Assert.Null(unreadable.rows);
        Assert.Null(unreadable.total_price);
        Assert.Empty(Read(new Menu())!.rows!);
    }

    [Fact]
    public async Task SettlementIsDetachedAndDoesNotOverwritePendingOrAssertWalletMovement()
    {
        var root = Directory.CreateTempSubdirectory("recorder-settlement-");
        try
        {
            var session = new RecordingSession(root.FullName, "fixture", "synthetic");
            var pending = new ReceiverFacts().ObserveBin(new(1, false, 1, 1), 1, false,
                [new ReceiverFacts.Shipment(new(2, Bar.qualified_item_id, 0, 1), 120)]);
            session.Enqueue("shipping_bin_observed", new { bin = pending });
            var summary = Read(new Menu().Add(0, Crop with { quality = 1, stack = 2 }, 100, 50).Add(3, Bar, 120, 120));
            session.Enqueue("shipping_settlement_observed", new { settlement = summary });
            await session.FinalizeAsync("fixture");
            var payloads = File.ReadLines(session.EventPath)
                .Select(s => JsonSerializer.Deserialize<JsonElement>(s).GetProperty("payload")).ToArray();
            Assert.Equal(120, payloads[0].GetProperty("bin").GetProperty("pending_settlement_value").GetInt32());
            var page = payloads[1].GetProperty("settlement");
            Assert.Equal(220, page.GetProperty("total_price").GetInt32());
            Assert.Equal(1, page.GetProperty("rows")[0].GetProperty("item").GetProperty("quality").GetInt32());
            Assert.False(page.TryGetProperty("money", out _));
            Assert.Equal(0, payloads[2].GetProperty("snapshot_count").GetInt32());
        }
        finally
        {
            root.Delete(true);
        }
    }
}
