using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace KitC4T.Services.ShoppingList;

public readonly record struct MarketListing(long PricePerUnit, int Quantity, string? WorldName, uint? WorldId, int RetainerCity);

public sealed record MarketListingSet(bool HasData, IReadOnlyList<MarketListing> Listings)
{
    public static MarketListingSet Empty { get; } = new(false, Array.Empty<MarketListing>());
}

internal sealed class UniversalisClient : IDisposable
{
    private const int BatchSize = 50;
    private static readonly TimeSpan TaxCacheDuration = TimeSpan.FromMinutes(30);
    private static readonly (string City, int Id)[] RetainerCities =
    {
        ("Limsa Lominsa", 1),
        ("Gridania", 2),
        ("Ul'dah", 3),
        ("Ishgard", 4),
        ("Kugane", 7),
        ("Crystarium", 10),
        ("Old Sharlayan", 12),
        ("Tuliyollal", 14),
    };

    private readonly Dictionary<string, (DateTime Fetched, Dictionary<int, int> Rates)> taxCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient httpClient;
    private readonly IPluginLog log;

    private Dictionary<string, uint> worldIdByName = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<uint, string> dataCenterByWorldId = new();
    private Dictionary<uint, string> regionByWorldId = new();
    private Task? worldDataTask;

    public UniversalisClient(IPluginLog log)
    {
        this.log = log;
        httpClient = new HttpClient
        {
            BaseAddress = new Uri("https://universalis.app/"),
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    public async Task EnsureWorldDataLoadedAsync()
    {
        var task = worldDataTask ??= LoadWorldDataAsync();
        try
        {
            await task;
        }
        catch
        {
            if (worldDataTask == task)
            {
                worldDataTask = null;
            }

            throw;
        }
    }

    public string? GetRegionForWorld(string worldName)
    {
        return worldIdByName.TryGetValue(worldName, out var worldId) && regionByWorldId.TryGetValue(worldId, out var region)
            ? region
            : null;
    }

    public string? GetDataCenterForWorldName(string worldName)
    {
        return worldIdByName.TryGetValue(worldName, out var worldId) ? GetDataCenterForWorldId(worldId) : null;
    }

    public string? GetDataCenterForWorldId(uint worldId)
    {
        return dataCenterByWorldId.TryGetValue(worldId, out var dc) ? dc : null;
    }

    public async Task<Dictionary<uint, MarketListingSet>> GetListingsAsync(IReadOnlyList<uint> itemIds, string scopeName, int listingsPerItem, CancellationToken cancellationToken)
    {
        var result = new Dictionary<uint, MarketListingSet>();

        foreach (var chunk in itemIds.Chunk(BatchSize))
        {
            var idsParam = string.Join(",", chunk);
            var prefix = chunk.Length > 1 ? "items." : string.Empty;
            var fields = string.Join(",", new[] { "listings.pricePerUnit", "listings.quantity", "listings.worldName", "listings.worldID", "listings.retainerCity", "itemID" }.Select(f => prefix + f));
            if (chunk.Length > 1)
            {
                fields += ",unresolvedItems";
            }

            var url = $"api/v2/{Uri.EscapeDataString(scopeName)}/{idsParam}?listings={listingsPerItem}&entries=0&fields={fields}";
            var requestedSet = new HashSet<uint>(chunk);

            string json;
            try
            {
                json = await httpClient.GetStringAsync(url, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                log.Warning(ex, $"[KitC4T] Universalis-Abfrage fehlgeschlagen fuer {chunk.Length} Item(s).");
                foreach (var id in requestedSet)
                {
                    result[id] = MarketListingSet.Empty;
                }

                continue;
            }

            if (JsonNode.Parse(json) is JsonObject rootObj)
            {
                if (chunk.Length > 1)
                {
                    if (rootObj.TryGetPropertyValue("items", out var itemsNode) && itemsNode is JsonObject itemsObj)
                    {
                        foreach (var kv in itemsObj)
                        {
                            if (kv.Value is JsonObject itemObj && uint.TryParse(kv.Key, out var itemId))
                            {
                                result[itemId] = ParseListings(itemObj);
                                requestedSet.Remove(itemId);
                            }
                        }
                    }
                }
                else
                {
                    result[chunk[0]] = ParseListings(rootObj);
                    requestedSet.Remove(chunk[0]);
                }
            }

            foreach (var missingId in requestedSet)
            {
                result[missingId] = MarketListingSet.Empty;
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<int, int>> GetTaxRatesAsync(string worldName, CancellationToken cancellationToken)
    {
        lock (taxCache)
        {
            if (taxCache.TryGetValue(worldName, out var cached) && DateTime.UtcNow - cached.Fetched < TaxCacheDuration)
            {
                return cached.Rates;
            }
        }

        var rates = new Dictionary<int, int>();
        try
        {
            var json = await httpClient.GetStringAsync($"api/tax-rates?world={Uri.EscapeDataString(worldName)}", cancellationToken);
            if (JsonNode.Parse(json) is JsonObject obj)
            {
                foreach (var (city, cityId) in RetainerCities)
                {
                    if (obj.TryGetPropertyValue(city, out var rateNode) && rateNode != null)
                    {
                        rates[cityId] = (int)rateNode.GetValue<long>();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            log.Warning(ex, $"[KitC4T] Steuersaetze fuer {worldName} konnten nicht geladen werden.");
            return rates;
        }

        lock (taxCache)
        {
            taxCache[worldName] = (DateTime.UtcNow, rates);
        }

        return rates;
    }

    private static MarketListingSet ParseListings(JsonObject payload)
    {
        if (!payload.TryGetPropertyValue("listings", out var listingsNode) || listingsNode is not JsonArray listings || listings.Count == 0)
        {
            return MarketListingSet.Empty;
        }

        var parsed = new List<MarketListing>(listings.Count);
        foreach (var node in listings)
        {
            if (node is not JsonObject listing
                || !listing.TryGetPropertyValue("pricePerUnit", out var priceNode) || priceNode == null
                || !listing.TryGetPropertyValue("quantity", out var quantityNode) || quantityNode == null)
            {
                continue;
            }

            var quantity = (int)quantityNode.GetValue<long>();
            if (quantity <= 0)
            {
                continue;
            }

            string? worldName = listing.TryGetPropertyValue("worldName", out var worldNameNode) ? worldNameNode?.GetValue<string>() : null;
            uint? worldId = listing.TryGetPropertyValue("worldID", out var worldIdNode) && worldIdNode != null ? (uint)worldIdNode.GetValue<long>() : null;
            var city = listing.TryGetPropertyValue("retainerCity", out var cityNode) && cityNode != null ? (int)cityNode.GetValue<long>() : 0;
            parsed.Add(new MarketListing(priceNode.GetValue<long>(), quantity, worldName, worldId, city));
        }

        parsed.Sort((x, y) => x.PricePerUnit.CompareTo(y.PricePerUnit));
        return new MarketListingSet(parsed.Count > 0, parsed);
    }

    private async Task LoadWorldDataAsync()
    {
        var worldsJson = await httpClient.GetStringAsync("api/v2/worlds");
        var dcJson = await httpClient.GetStringAsync("api/v2/data-centers");

        var idByName = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (JsonNode.Parse(worldsJson) is JsonArray worldsArray)
        {
            foreach (var worldNode in worldsArray)
            {
                if (worldNode is not JsonObject worldObj
                    || !worldObj.TryGetPropertyValue("id", out var idNode) || idNode == null
                    || !worldObj.TryGetPropertyValue("name", out var nameNode) || nameNode == null)
                {
                    continue;
                }

                idByName[nameNode.GetValue<string>()] = (uint)idNode.GetValue<long>();
            }
        }

        var dcByWorld = new Dictionary<uint, string>();
        var regionByWorld = new Dictionary<uint, string>();
        if (JsonNode.Parse(dcJson) is JsonArray dcArray)
        {
            foreach (var dcNode in dcArray)
            {
                if (dcNode is not JsonObject dcObj
                    || !dcObj.TryGetPropertyValue("name", out var dcNameNode) || dcNameNode == null
                    || !dcObj.TryGetPropertyValue("region", out var regionNode) || regionNode == null
                    || !dcObj.TryGetPropertyValue("worlds", out var worldsNode) || worldsNode is not JsonArray worldIdsArray)
                {
                    continue;
                }

                var dcName = dcNameNode.GetValue<string>();
                var region = regionNode.GetValue<string>();
                foreach (var worldIdNode in worldIdsArray)
                {
                    if (worldIdNode == null)
                    {
                        continue;
                    }

                    var worldId = (uint)worldIdNode.GetValue<long>();
                    dcByWorld[worldId] = dcName;
                    regionByWorld[worldId] = region;
                }
            }
        }

        worldIdByName = idByName;
        dataCenterByWorldId = dcByWorld;
        regionByWorldId = regionByWorld;
    }

    public void Dispose()
    {
        httpClient.Dispose();
    }
}
