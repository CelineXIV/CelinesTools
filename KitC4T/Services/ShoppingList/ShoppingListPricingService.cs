using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace KitC4T.Services.ShoppingList;

public sealed class ShoppingListPricingService
{
    private readonly ItemLookupService itemLookup;
    private readonly UniversalisClient universalisClient;
    private readonly IObjectTable objectTable;

    internal ShoppingListPricingService(ItemLookupService itemLookup, UniversalisClient universalisClient, IObjectTable objectTable)
    {
        this.itemLookup = itemLookup;
        this.universalisClient = universalisClient;
        this.objectTable = objectTable;
    }

    private const int DefaultTaxRate = 5;

    public async Task<List<PricedShoppingListItem>> PriceListAsync(IReadOnlyList<ShoppingListEntry> entries, MarketScope marketScope, CancellationToken cancellationToken)
    {
        var priced = new List<PricedShoppingListItem>(entries.Count);
        var idsToQuery = new List<uint>();
        var queued = new HashSet<uint>();

        foreach (var entry in entries)
        {
            var lookupName = string.Equals(entry.Category, "Dyes", StringComparison.OrdinalIgnoreCase)
                ? entry.Name + " Dye"
                : entry.Name;

            var item = entry.ItemId is uint entryItemId ? itemLookup.FindById(entryItemId) : itemLookup.FindByName(lookupName);
            var priceItem = new PricedShoppingListItem
            {
                Category = entry.Category,
                Name = entry.ItemId != null && item != null ? item.Value.Name.ExtractText() : entry.Name,
                Quantity = entry.Quantity,
            };

            if (item == null)
            {
                priceItem.Status = PriceStatus.NotFound;
            }
            else
            {
                priceItem.ItemId = item.Value.RowId;
                priceItem.Icon = item.Value.Icon;
                if (item.Value.IsUntradable)
                {
                    priceItem.Status = PriceStatus.NotTradable;
                }
                else if (queued.Add(item.Value.RowId))
                {
                    idsToQuery.Add(item.Value.RowId);
                }
            }

            priced.Add(priceItem);
        }

        if (idsToQuery.Count == 0)
        {
            return priced;
        }

        var homeWorld = objectTable.LocalPlayer?.HomeWorld;
        if (homeWorld is not { IsValid: true })
        {
            foreach (var item in priced)
            {
                if (item.Status == PriceStatus.Pending)
                {
                    item.Status = PriceStatus.Error;
                }
            }

            return priced;
        }

        var homeWorldName = homeWorld.Value.Value.Name.ExtractText();

        await universalisClient.EnsureWorldDataLoadedAsync();

        var homeDataCenter = universalisClient.GetDataCenterForWorldName(homeWorldName);
        var scope = marketScope switch
        {
            MarketScope.World => homeWorldName,
            MarketScope.DataCenter => homeDataCenter ?? homeWorldName,
            _ => universalisClient.GetRegionForWorld(homeWorldName) ?? homeWorldName,
        };

        var maxQuantity = priced.Where(p => p.Status == PriceStatus.Pending).Select(p => p.Quantity).DefaultIfEmpty(1).Max();
        var listingsPerItem = Math.Clamp(maxQuantity + 5, 10, 100);
        var listings = await universalisClient.GetListingsAsync(idsToQuery, scope, listingsPerItem, cancellationToken);

        var used = new Dictionary<uint, bool[]>();
        var fills = new List<(PricedShoppingListItem Item, List<MarketListing> Bought)>();
        foreach (var item in priced)
        {
            if (item.Status != PriceStatus.Pending || item.ItemId is not uint id)
            {
                continue;
            }

            if (!listings.TryGetValue(id, out var set) || !set.HasData)
            {
                item.Status = PriceStatus.NoListings;
                continue;
            }

            if (!used.TryGetValue(id, out var taken))
            {
                taken = new bool[set.Listings.Count];
                used[id] = taken;
            }

            var bought = Fill(set.Listings, taken, item.Quantity);
            if (bought.Count == 0)
            {
                item.Status = PriceStatus.NoListings;
                continue;
            }

            item.Candidates = set.Listings;
            fills.Add((item, bought));
        }

        var worlds = fills.SelectMany(f => f.Bought).Select(l => l.WorldName ?? homeWorldName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rateTasks = worlds.ToDictionary(w => w, w => universalisClient.GetTaxRatesAsync(w, cancellationToken), StringComparer.OrdinalIgnoreCase);
        await Task.WhenAll(rateTasks.Values);

        var dataCenters = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var context = new MarketContext
        {
            HomeWorld = homeWorldName,
            HomeDataCenter = homeDataCenter,
            TaxRates = rateTasks.ToDictionary(p => p.Key, p => p.Value.Result, StringComparer.OrdinalIgnoreCase),
            DataCenters = dataCenters,
        };

        foreach (var (item, bought) in fills)
        {
            item.Market = context;
            foreach (var listing in bought)
            {
                var world = listing.WorldName ?? homeWorldName;
                var rate = rateTasks[world].Result.TryGetValue(listing.RetainerCity, out var r) ? r : DefaultTaxRate;
                var cost = listing.PricePerUnit * listing.Quantity;
                var tax = cost * rate / 100;
                var dataCenter = listing.WorldId is uint worldId ? universalisClient.GetDataCenterForWorldId(worldId) : homeDataCenter;
                dataCenters.TryAdd(world, dataCenter);
                item.Purchases.Add(new MarketPurchase(world, dataCenter, listing.Quantity, listing.PricePerUnit, tax));
                item.Cost += cost;
                item.Tax += tax;
                item.BoughtQuantity += listing.Quantity;
            }

            item.Partial = item.BoughtQuantity < item.Quantity;
            item.UnitPrice = item.Total / Math.Max(1, item.BoughtQuantity);
            var distinctWorlds = item.Purchases.Select(p => p.WorldName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (distinctWorlds == 1)
            {
                item.WorldName = item.Purchases[0].WorldName;
                item.DataCenterName = item.Purchases[0].DataCenterName;
            }

            item.Status = PriceStatus.Ok;
        }

        return priced;
    }

    internal static List<MarketListing> Fill(IReadOnlyList<MarketListing> listings, bool[] taken, int needed)
    {
        var bought = new List<MarketListing>();
        var remaining = needed;
        while (remaining > 0)
        {
            var greedy = -1;
            var cover = -1;
            for (var i = 0; i < listings.Count; i++)
            {
                if (taken[i])
                {
                    continue;
                }

                if (greedy < 0)
                {
                    greedy = i;
                }

                if (listings[i].Quantity >= remaining && (cover < 0 || listings[i].PricePerUnit * listings[i].Quantity < listings[cover].PricePerUnit * listings[cover].Quantity))
                {
                    cover = i;
                }
            }

            if (greedy < 0)
            {
                break;
            }

            var pick = greedy;
            if (cover >= 0 && (listings[greedy].Quantity >= remaining || listings[cover].PricePerUnit * listings[cover].Quantity <= listings[greedy].PricePerUnit * remaining))
            {
                pick = cover;
            }

            taken[pick] = true;
            bought.Add(listings[pick]);
            remaining -= listings[pick].Quantity;
        }

        return bought;
    }
}
