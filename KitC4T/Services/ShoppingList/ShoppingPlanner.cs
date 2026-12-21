using System;
using System.Collections.Generic;
using System.Linq;

namespace KitC4T.Services.ShoppingList;

public sealed class ShoppingPlanLine
{
    public required PricedShoppingListItem Item { get; init; }

    public List<(int Quantity, long PricePerUnit)> Listings { get; } = new();

    public int Quantity { get; set; }

    public long Cost { get; set; }

    public long Tax { get; set; }

    public long Total => Cost + Tax;
}

public sealed class ShoppingPlanStop
{
    public required string World { get; init; }

    public string? DataCenter { get; init; }

    public bool IsHome { get; init; }

    public List<ShoppingPlanLine> Lines { get; } = new();

    public long Total => Lines.Sum(l => l.Total);
}

public sealed class ShoppingPlan
{
    public List<ShoppingPlanStop> Stops { get; } = new();

    public List<PricedShoppingListItem> Missing { get; } = new();

    public long Total { get; set; }

    public long CheapestTotal { get; set; }

    public int WorldsSaved { get; set; }

    public int DataCenterCount => Stops.Select(s => s.DataCenter ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).Count();
}

public static class ShoppingPlanner
{
    private const int DefaultTaxRate = 5;

    private sealed record Buy(string World, int Quantity, long PricePerUnit, long Tax)
    {
        public long Total => (PricePerUnit * Quantity) + Tax;
    }

    public static ShoppingPlan Build(IReadOnlyList<PricedShoppingListItem> items, long maxExtraPerWorld)
    {
        var plan = new ShoppingPlan();
        var market = items.FirstOrDefault(i => i.Market != null)?.Market;
        foreach (var item in items)
        {
            if (item.Status != PriceStatus.Ok || item.Partial || item.Market == null)
            {
                plan.Missing.Add(item);
            }
        }

        var groups = items
            .Where(i => i.Status == PriceStatus.Ok && i.ItemId != null && i.Market != null && i.Purchases.Count > 0)
            .GroupBy(i => i.ItemId!.Value)
            .Select(g => g.ToList())
            .ToList();
        if (market == null || groups.Count == 0)
        {
            return plan;
        }

        var current = new Dictionary<PricedShoppingListItem, List<Buy>>();
        foreach (var group in groups)
        {
            foreach (var item in group)
            {
                current[item] = item.Purchases.Select(p => new Buy(p.WorldName, p.Quantity, p.PricePerUnit, p.Tax)).ToList();
            }
        }

        plan.CheapestTotal = current.Values.Sum(b => b.Sum(x => x.Total));
        var worlds = new HashSet<string>(current.Values.SelectMany(b => b).Select(b => b.World), StringComparer.OrdinalIgnoreCase);

        while (worlds.Count > 1)
        {
            Dictionary<PricedShoppingListItem, List<Buy>>? best = null;
            string? bestWorld = null;
            var bestExtra = long.MaxValue;
            foreach (var world in worlds)
            {
                if (string.Equals(world, market.HomeWorld, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var allowed = new HashSet<string>(worlds, StringComparer.OrdinalIgnoreCase);
                allowed.Remove(world);
                var replaced = new Dictionary<PricedShoppingListItem, List<Buy>>();
                long extra = 0;
                var possible = true;
                foreach (var group in groups)
                {
                    if (!group.Any(i => current[i].Any(b => string.Equals(b.World, world, StringComparison.OrdinalIgnoreCase))))
                    {
                        continue;
                    }

                    var refill = Refill(group, allowed, market);
                    if (refill == null)
                    {
                        possible = false;
                        break;
                    }

                    foreach (var (item, buys) in refill)
                    {
                        extra += buys.Sum(b => b.Total) - current[item].Sum(b => b.Total);
                        replaced[item] = buys;
                    }
                }

                if (possible && extra <= maxExtraPerWorld && extra < bestExtra)
                {
                    best = replaced;
                    bestWorld = world;
                    bestExtra = extra;
                }
            }

            if (best == null || bestWorld == null)
            {
                break;
            }

            foreach (var (item, buys) in best)
            {
                current[item] = buys;
            }

            worlds.Remove(bestWorld);
            plan.WorldsSaved++;
        }

        var stops = new Dictionary<string, ShoppingPlanStop>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            foreach (var item in group)
            {
                foreach (var byWorld in current[item].GroupBy(b => b.World, StringComparer.OrdinalIgnoreCase))
                {
                    if (!stops.TryGetValue(byWorld.Key, out var stop))
                    {
                        stop = new ShoppingPlanStop
                        {
                            World = byWorld.Key,
                            DataCenter = market.DataCenters.TryGetValue(byWorld.Key, out var dc) ? dc : null,
                            IsHome = string.Equals(byWorld.Key, market.HomeWorld, StringComparison.OrdinalIgnoreCase),
                        };
                        stops[byWorld.Key] = stop;
                    }

                    var line = new ShoppingPlanLine { Item = item };
                    foreach (var buy in byWorld.OrderBy(b => b.PricePerUnit))
                    {
                        line.Listings.Add((buy.Quantity, buy.PricePerUnit));
                        line.Quantity += buy.Quantity;
                        line.Cost += buy.PricePerUnit * buy.Quantity;
                        line.Tax += buy.Tax;
                    }

                    stop.Lines.Add(line);
                }
            }
        }

        foreach (var stop in stops.Values)
        {
            stop.Lines.Sort((a, b) => string.Compare(a.Item.Name, b.Item.Name, StringComparison.OrdinalIgnoreCase));
        }

        var dataCenterOrder = stops.Values
            .GroupBy(s => s.DataCenter ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => string.Equals(g.Key, market.HomeDataCenter ?? string.Empty, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(g => g.Sum(s => s.Lines.Count))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var dataCenter in dataCenterOrder)
        {
            plan.Stops.AddRange(dataCenter
                .OrderBy(s => s.IsHome ? 0 : 1)
                .ThenByDescending(s => s.Lines.Count)
                .ThenBy(s => s.World, StringComparer.OrdinalIgnoreCase));
        }

        plan.Total = plan.Stops.Sum(s => s.Total);
        return plan;
    }

    private static List<(PricedShoppingListItem Item, List<Buy> Buys)>? Refill(List<PricedShoppingListItem> group, HashSet<string> allowed, MarketContext market)
    {
        var candidates = group[0].Candidates;
        var taken = new bool[candidates.Count];
        for (var i = 0; i < candidates.Count; i++)
        {
            taken[i] = !allowed.Contains(candidates[i].WorldName ?? market.HomeWorld);
        }

        var result = new List<(PricedShoppingListItem, List<Buy>)>(group.Count);
        foreach (var item in group)
        {
            var bought = ShoppingListPricingService.Fill(candidates, taken, item.Quantity);
            var quantity = bought.Sum(b => b.Quantity);
            if (quantity < Math.Min(item.Quantity, item.BoughtQuantity))
            {
                return null;
            }

            var buys = new List<Buy>(bought.Count);
            foreach (var listing in bought)
            {
                var world = listing.WorldName ?? market.HomeWorld;
                var rate = market.TaxRates.TryGetValue(world, out var rates) && rates.TryGetValue(listing.RetainerCity, out var r) ? r : DefaultTaxRate;
                var cost = listing.PricePerUnit * listing.Quantity;
                buys.Add(new Buy(world, listing.Quantity, listing.PricePerUnit, cost * rate / 100));
            }

            result.Add((item, buys));
        }

        return result;
    }
}
