using System.Reflection;
using System.Runtime.CompilerServices;

namespace StardewAI.DemonstrationRecorder;

internal sealed class ShippingSettlementFacts
{
    internal sealed record Row(WorldChangeFacts.Stack? item, int? total_price, int? unit_price);
    internal sealed record Summary(int? total_price, bool summary_items_readable, Row[]? rows,
        string page_id, bool previously_observed);

    // The page can outlive every session that saw it. Neither weak key is
    // retained, and page identity never depends on the date or the proceeds.
    private sealed class Page
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public ConditionalWeakTable<object, object> Sessions { get; } = new();
    }

    private readonly ConditionalWeakTable<object, Page> pages = new();

    internal Summary? ReadOnce<TMenu, TItem>(object session, TMenu? menu, int totalCategory,
        Func<TItem, WorldChangeFacts.Stack> read) where TMenu : class where TItem : class
    {
        if (menu is null) return null;
        var previouslyObserved = pages.TryGetValue(menu, out var page);
        page ??= pages.GetOrCreateValue(menu);
        if (page.Sessions.TryGetValue(session, out _)) return null;
        page.Sessions.Add(session, new object());

        T? Field<T>(string name) where T : class
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            try
            {
                return typeof(TMenu).GetField(name, flags)?.GetValue(menu) as T;
            }
            catch (FieldAccessException) { return null; }
        }

        // ShippingMenu.parseItems appends every category to total_category. Read
        // that list once, not both copies. The two price maps refer to those items.
        var items = Field<List<List<TItem>>>("categoryItems")?.ElementAtOrDefault(totalCategory);
        var totals = Field<List<int>>("categoryTotals");
        int? total = totals is not null && (uint)totalCategory < (uint)totals.Count ? totals[totalCategory] : null;
        var lines = Field<Dictionary<TItem, int>>("itemValues");
        var units = Field<Dictionary<TItem, int>>("singleItemValues");
        if (items is null && lines is null && units is null)
            return new(total, false, null, page.Id, previouslyObserved);

        // If the summary list is unavailable, preserve only independently observed
        // price-map entries. Two equal stacks can still be distinct menu rows.
        var entries = items ?? Enumerable.Empty<TItem>();
        if (items is null)
            entries = (lines?.Keys.AsEnumerable() ?? Enumerable.Empty<TItem>())
                .Union<TItem>(units?.Keys.AsEnumerable() ?? Enumerable.Empty<TItem>(), ReferenceEqualityComparer.Instance);

        var rows = new List<Row>();
        foreach (var item in entries)
        {
            if (item is null)
            {
                rows.Add(new(null, null, null));
                continue;
            }
            rows.Add(new(read(item),
                lines is not null && lines.TryGetValue(item, out int price) ? price : null,
                units is not null && units.TryGetValue(item, out int unit) ? unit : null));
        }
        return new(total, items is not null, rows.ToArray(), page.Id, previouslyObserved);
    }
}
