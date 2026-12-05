using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class WornDesignTracker
{
    private readonly Plugin plugin;
    private readonly Dictionary<Guid, (DateTime Stamp, List<(string Key, ulong ItemId, int? Stain1, int? Stain2)> Items)> cache = new();
    private long nextCheck;
    private long nextCacheCheck;

    public WornDesignTracker(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public bool Available { get; private set; }

    public Guid? Worn { get; private set; }

    public bool Update(IReadOnlyCollection<Guid> known, IReadOnlyList<Guid> recent)
    {
        var now = Environment.TickCount64;
        if (now < nextCheck)
        {
            return false;
        }

        nextCheck = now + 1000;
        var state = plugin.Wardrobe.GlamourerAvailable ? plugin.Wardrobe.CurrentState() : null;
        if (state?["Equipment"] is not JObject equipment)
        {
            Available = false;
            return false;
        }

        Available = true;
        if (now >= nextCacheCheck)
        {
            nextCacheCheck = now + 10000;
            RefreshCache(known);
        }

        Guid? best = null;
        var bestScore = 0;
        var bestRecent = int.MaxValue;
        foreach (var (id, entry) in cache)
        {
            if (!known.Contains(id) || entry.Items.Count == 0)
            {
                continue;
            }

            var match = true;
            foreach (var (key, itemId, stain1, stain2) in entry.Items)
            {
                if (equipment[key] is not JObject current
                    || (ulong)(current["ItemId"]?.Value<long>() ?? 0) != itemId)
                {
                    match = false;
                    break;
                }
            }

            if (!match)
            {
                continue;
            }

            var score = entry.Items.Count;
            var recentIndex = IndexOf(recent, id);
            if (score > bestScore || (score == bestScore && recentIndex < bestRecent))
            {
                best = id;
                bestScore = score;
                bestRecent = recentIndex;
            }
        }

        var changed = best != Worn;
        Worn = best;
        return changed;
    }

    private static int IndexOf(IReadOnlyList<Guid> list, Guid id)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == id)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private void RefreshCache(IReadOnlyCollection<Guid> known)
    {
        var folder = plugin.Designs.DesignFolder();
        foreach (var id in cache.Keys.Where(k => !known.Contains(k)).ToList())
        {
            cache.Remove(id);
        }

        foreach (var id in known)
        {
            var file = Path.Combine(folder, id + ".json");
            try
            {
                var stamp = File.GetLastWriteTimeUtc(file);
                if (cache.TryGetValue(id, out var cached) && cached.Stamp == stamp)
                {
                    continue;
                }

                var items = new List<(string, ulong, int?, int?)>();
                if (File.Exists(file) && JObject.Parse(File.ReadAllText(file))["Equipment"] is JObject equipment)
                {
                    foreach (var (slot, key) in WardrobeService.Slots)
                    {
                        if (slot is 1 or 2 || equipment[key] is not JObject entry || (bool?)entry["Apply"] != true)
                        {
                            continue;
                        }

                        var applyStain = (bool?)entry["ApplyStain"] == true;
                        items.Add((key, (ulong?)entry["ItemId"] ?? 0, applyStain ? (int?)entry["Stain"] ?? 0 : null, applyStain ? (int?)entry["Stain2"] ?? 0 : null));
                    }
                }

                cache[id] = (stamp, items);
            }
            catch (Exception)
            {
                cache[id] = (DateTime.MinValue, new List<(string, ulong, int?, int?)>());
            }
        }
    }
}
