using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal enum WardrobeIssueKind
{
    MissingMod,
    Duplicate,
    Conflict,
    BodyMissingMod,
}

internal sealed record WardrobeIssue(WardrobeIssueKind Kind, Guid? Piece, Guid? Other, string Directory, string ModName, string? FixDirectory, string? FixName, string? OtherName, int OtherPriority);

internal sealed record ModScanHit(string Directory, string Name, List<(byte Slot, uint ItemId, string Item)> Items);

internal sealed class WardrobeCareService : IDisposable
{
    private const int TrashDays = 30;
    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly string previewRoot;
    private Queue<KeyValuePair<string, string>>? scanQueue;
    private List<ModScanHit> scanBuffer = new();
    private long nextScan;
    private long nextQuickCheck;

    public WardrobeCareService(Plugin plugin, IFramework framework, IClientState clientState)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.clientState = clientState;
        previewRoot = Path.Combine(plugin.PluginConfigDirectory, "GlamourerPreviews");
        PurgeOld();
    }

    private Configuration Config => plugin.Configuration;

    public List<ModScanHit> ScanHits { get; private set; } = new();

    public bool Scanning => scanQueue != null;

    public List<WardrobeIssue> Issues { get; private set; } = new();

    public bool ConflictsChecked { get; private set; }

    public void Dispose()
    {
    }

    public IEnumerable<WardrobeCollection> CollectionsOf(Guid piece) => Config.WardrobeCollections.Where(c => c.Pieces.Contains(piece));

    public void Trash(WardrobePiece piece)
    {
        var entry = new TrashedPiece { Piece = piece, DeletedAt = DateTime.Now };
        foreach (var collection in Config.WardrobeCollections)
        {
            if (collection.Pieces.Remove(piece.Id))
            {
                entry.Collections.Add(collection.Id);
            }
        }

        Config.WardrobePieces.Remove(piece);
        Config.WardrobeTrash.Insert(0, entry);
        plugin.SaveConfiguration();
    }

    public void Restore(TrashedPiece entry)
    {
        Config.WardrobeTrash.Remove(entry);
        if (Config.WardrobePieces.All(p => p.Id != entry.Piece.Id))
        {
            Config.WardrobePieces.Add(entry.Piece);
        }

        foreach (var id in entry.Collections)
        {
            if (Config.WardrobeCollections.Find(c => c.Id == id) is { } collection && !collection.Pieces.Contains(entry.Piece.Id))
            {
                collection.Pieces.Add(entry.Piece.Id);
            }
        }

        plugin.SaveConfiguration();
    }

    public void Purge(TrashedPiece entry)
    {
        Config.WardrobeTrash.Remove(entry);
        DeletePreviews(entry.Piece.Id);
        plugin.SaveConfiguration();
    }

    public bool TrashDesign(Guid id, string name, string fullPath)
    {
        var file = Path.Combine(plugin.Designs.DesignFolder(), id + ".json");
        string json;
        try
        {
            json = File.ReadAllText(file);
        }
        catch (Exception)
        {
            return false;
        }

        if (!plugin.Designs.Delete(id))
        {
            return false;
        }

        Config.DesignTrash.Insert(0, new TrashedDesign
        {
            Id = id,
            Name = name,
            FullPath = fullPath,
            Json = json,
            DeletedAt = DateTime.Now,
            Tags = Config.OutfitTags.TryGetValue(id, out var tags) ? new List<string>(tags) : new List<string>(),
            Favorite = Config.GlamourerFavorites.Contains(id),
        });
        plugin.SaveConfiguration();
        return true;
    }

    public Guid? RestoreDesign(TrashedDesign entry)
    {
        JObject json;
        try
        {
            json = JObject.Parse(entry.Json);
        }
        catch (Exception)
        {
            return null;
        }

        if (plugin.Designs.AddRaw(json, entry.FullPath) is not { } created)
        {
            return null;
        }

        Config.DesignTrash.Remove(entry);
        try
        {
            var source = Path.Combine(previewRoot, entry.Id.ToString());
            var target = Path.Combine(previewRoot, created.ToString());
            if (Directory.Exists(source) && !Directory.Exists(target))
            {
                Directory.Move(source, target);
            }
        }
        catch (Exception)
        {
        }

        plugin.RemapDesign(entry.Id, created);
        if (entry.Tags.Count > 0)
        {
            Config.OutfitTags[created] = entry.Tags;
        }

        if (entry.Favorite && !Config.GlamourerFavorites.Contains(created))
        {
            Config.GlamourerFavorites.Add(created);
        }

        plugin.SaveConfiguration();
        return created;
    }

    public void PurgeDesign(TrashedDesign entry)
    {
        Config.DesignTrash.Remove(entry);
        DeletePreviews(entry.Id);
        plugin.SaveConfiguration();
    }

    public void CopyPreviews(Guid from, Guid to)
    {
        try
        {
            var source = Path.Combine(previewRoot, from.ToString());
            var target = Path.Combine(previewRoot, to.ToString());
            if (!Directory.Exists(source))
            {
                return;
            }

            Directory.CreateDirectory(target);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }
        }
        catch (Exception)
        {
        }
    }

    public void MovePreviews(Guid from, Guid to)
    {
        try
        {
            var source = Path.Combine(previewRoot, from.ToString());
            var target = Path.Combine(previewRoot, to.ToString());
            if (Directory.Exists(source) && !Directory.Exists(target))
            {
                Directory.Move(source, target);
            }
        }
        catch (Exception)
        {
        }
    }

    private void PurgeOld()
    {
        var limit = DateTime.Now - TimeSpan.FromDays(TrashDays);
        foreach (var entry in Config.WardrobeTrash.Where(t => t.DeletedAt < limit).ToList())
        {
            Config.WardrobeTrash.Remove(entry);
            DeletePreviews(entry.Piece.Id);
        }

        foreach (var entry in Config.DesignTrash.Where(t => t.DeletedAt < limit).ToList())
        {
            Config.DesignTrash.Remove(entry);
            DeletePreviews(entry.Id);
        }
    }

    public static int DaysLeft(DateTime deletedAt) => Math.Max(0, TrashDays - (int)(DateTime.Now - deletedAt).TotalDays);

    private void DeletePreviews(Guid id)
    {
        try
        {
            var folder = Path.Combine(previewRoot, id.ToString());
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
        catch (Exception)
        {
        }
    }

    private HashSet<string> LinkedDirectories()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in Config.WardrobePieces)
        {
            set.UnionWith(piece.BaseMods.Select(m => m.Directory));
            foreach (var variant in piece.BodyVariants.Values)
            {
                set.UnionWith(variant.Select(m => m.Directory));
            }
        }

        foreach (var body in Config.BodyParts)
        {
            set.UnionWith(body.Mods.Select(m => m.Directory));
        }

        return set;
    }

    public void StepScan()
    {
        var wardrobe = plugin.Wardrobe;
        if (!Config.WardrobeScanEnabled || !wardrobe.PenumbraAvailable)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (scanQueue == null)
        {
            if (now < nextScan)
            {
                return;
            }

            nextScan = now + 600000;
            var linked = LinkedDirectories();
            var ignored = new HashSet<string>(Config.WardrobeScanIgnored, StringComparer.OrdinalIgnoreCase);
            scanQueue = new Queue<KeyValuePair<string, string>>(wardrobe.GetModList().Where(m => !linked.Contains(m.Key) && !ignored.Contains(m.Key)));
            scanBuffer = new List<ModScanHit>();
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (scanQueue.Count > 0 && watch.Elapsed.TotalMilliseconds < 2.5)
        {
            var (directory, name) = scanQueue.Dequeue();
            var items = wardrobe.ChangedItemNames(directory, name);
            if (items.Count == 0 || items.Count > 12 || wardrobe.IsCharacterMod(directory, name))
            {
                continue;
            }

            var hits = new List<(byte, uint, string)>();
            foreach (var item in items)
            {
                if (wardrobe.EquipmentByName(item) is { } found && hits.All(h => h.Item2 != found.Id))
                {
                    hits.Add((found.Slot, found.Id, item));
                }
            }

            if (hits.Count > 0)
            {
                scanBuffer.Add(new ModScanHit(directory, name, hits.OrderBy(h => Array.FindIndex(WardrobeService.Slots, s => s.Slot == h.Item1)).ToList()));
            }
        }

        if (scanQueue.Count == 0)
        {
            ScanHits = scanBuffer.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
            scanQueue = null;
        }
    }

    public void Rescan()
    {
        scanQueue = null;
        nextScan = 0;
        plugin.Wardrobe.ClearCache();
    }

    public void IgnoreScan(IEnumerable<string> directories)
    {
        foreach (var directory in directories.ToList())
        {
            if (!Config.WardrobeScanIgnored.Contains(directory, StringComparer.OrdinalIgnoreCase))
            {
                Config.WardrobeScanIgnored.Add(directory);
            }

            ScanHits.RemoveAll(h => string.Equals(h.Directory, directory, StringComparison.OrdinalIgnoreCase));
        }

        plugin.SaveConfiguration();
    }

    public void ResetIgnored()
    {
        Config.WardrobeScanIgnored.Clear();
        plugin.SaveConfiguration();
        Rescan();
    }

    public void Linked(string directory) => ScanHits.RemoveAll(h => string.Equals(h.Directory, directory, StringComparison.OrdinalIgnoreCase));

    public void QuickCheckIfDue()
    {
        var now = Environment.TickCount64;
        if (now < nextQuickCheck)
        {
            return;
        }

        nextQuickCheck = now + 30000;
        Check(false);
    }

    public void Check(bool withConflicts)
    {
        var wardrobe = plugin.Wardrobe;
        var result = new List<WardrobeIssue>();
        if (wardrobe.PenumbraAvailable)
        {
            var modList = wardrobe.GetModList();
            if (modList.Count > 0)
            {
                var installed = new HashSet<string>(modList.Keys, StringComparer.OrdinalIgnoreCase);
                (string?, string?) Replacement(WardrobeMod mod)
                {
                    var byName = modList.FirstOrDefault(m => string.Equals(m.Value, mod.Name, StringComparison.OrdinalIgnoreCase));
                    return byName.Key != null ? (byName.Key, byName.Value) : (null, null);
                }

                foreach (var piece in Config.WardrobePieces)
                {
                    foreach (var mod in AllMods(piece).Where(m => !installed.Contains(m.Directory)).GroupBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
                    {
                        var (fixDir, fixName) = Replacement(mod);
                        result.Add(new WardrobeIssue(WardrobeIssueKind.MissingMod, piece.Id, null, mod.Directory, mod.Name, fixDir, fixName, null, 0));
                    }
                }

                foreach (var body in Config.BodyParts)
                {
                    foreach (var mod in body.Mods.Where(m => !installed.Contains(m.Directory)))
                    {
                        var (fixDir, fixName) = Replacement(mod);
                        result.Add(new WardrobeIssue(WardrobeIssueKind.BodyMissingMod, body.Id, null, mod.Directory, mod.Name, fixDir, fixName, body.Name, 0));
                    }
                }
            }
        }

        var seen = new Dictionary<string, WardrobePiece>();
        foreach (var piece in Config.WardrobePieces)
        {
            if (piece.ItemId == 0 && piece.BaseMods.Count == 0)
            {
                continue;
            }

            var key = piece.Slot + "|" + piece.ItemId + "|" + piece.Stain1 + "|" + piece.Stain2 + "|" + string.Join(",", piece.BaseMods.Select(m => m.Directory.ToLowerInvariant()).OrderBy(d => d))
                + "|" + string.Join(",", piece.Bodies.OrderBy(b => b));
            if (seen.TryGetValue(key, out var first))
            {
                result.Add(new WardrobeIssue(WardrobeIssueKind.Duplicate, piece.Id, first.Id, string.Empty, string.Empty, null, null, first.Name, 0));
            }
            else
            {
                seen[key] = piece;
            }
        }

        if (withConflicts && wardrobe.PenumbraAvailable)
        {
            foreach (var piece in Config.WardrobePieces.Where(p => p.Mods.Count > 0 && !p.IgnoreConflicts))
            {
                foreach (var conflict in wardrobe.FindConflicts(piece).GroupBy(c => c.Mod.Directory + "|" + c.OtherDirectory).Select(g => g.First()))
                {
                    result.Add(new WardrobeIssue(WardrobeIssueKind.Conflict, piece.Id, null, conflict.Mod.Directory, conflict.Mod.Name, conflict.OtherDirectory, null, conflict.OtherName, conflict.OtherPriority));
                }
            }

            ConflictsChecked = true;
        }
        else if (ConflictsChecked)
        {
            result.AddRange(Issues.Where(i => i.Kind == WardrobeIssueKind.Conflict && Config.WardrobePieces.Any(p => p.Id == i.Piece)));
        }

        Issues = result;
    }

    private static IEnumerable<WardrobeMod> AllMods(WardrobePiece piece) => piece.BaseMods.Concat(piece.BodyVariants.Values.SelectMany(v => v));

    public bool Fix(WardrobeIssue issue)
    {
        switch (issue.Kind)
        {
            case WardrobeIssueKind.MissingMod when Config.WardrobePieces.Find(p => p.Id == issue.Piece) is { } piece:
            {
                var lists = new List<List<WardrobeMod>> { piece.BaseMods };
                lists.AddRange(piece.BodyVariants.Values);
                foreach (var list in lists)
                {
                    if (issue.FixDirectory != null)
                    {
                        foreach (var mod in list.Where(m => string.Equals(m.Directory, issue.Directory, StringComparison.OrdinalIgnoreCase)))
                        {
                            mod.Directory = issue.FixDirectory;
                            mod.Name = issue.FixName ?? mod.Name;
                        }
                    }
                    else
                    {
                        list.RemoveAll(m => string.Equals(m.Directory, issue.Directory, StringComparison.OrdinalIgnoreCase));
                    }
                }

                break;
            }

            case WardrobeIssueKind.BodyMissingMod when Config.BodyParts.Find(b => b.Id == issue.Piece) is { } body:
                if (issue.FixDirectory != null)
                {
                    foreach (var mod in body.Mods.Where(m => string.Equals(m.Directory, issue.Directory, StringComparison.OrdinalIgnoreCase)))
                    {
                        mod.Directory = issue.FixDirectory;
                        mod.Name = issue.FixName ?? mod.Name;
                    }
                }
                else
                {
                    body.Mods.RemoveAll(m => string.Equals(m.Directory, issue.Directory, StringComparison.OrdinalIgnoreCase));
                }

                break;

            case WardrobeIssueKind.Duplicate when Config.WardrobePieces.Find(p => p.Id == issue.Piece) is { } duplicate && Config.WardrobePieces.Find(p => p.Id == issue.Other) is { } keep:
                foreach (var tag in duplicate.Tags.Where(t => !keep.Tags.Contains(t)))
                {
                    keep.Tags.Add(tag);
                }

                foreach (var collection in CollectionsOf(duplicate.Id).ToList())
                {
                    if (!collection.Pieces.Contains(keep.Id))
                    {
                        collection.Pieces.Add(keep.Id);
                    }
                }

                if (plugin.Wardrobe.Worn.TryGetValue(duplicate.Slot, out var worn) && worn == duplicate.Id)
                {
                    plugin.Wardrobe.Worn[duplicate.Slot] = keep.Id;
                }

                Trash(duplicate);
                break;

            case WardrobeIssueKind.Conflict when Config.WardrobePieces.Find(p => p.Id == issue.Piece) is { } piece:
                foreach (var mod in piece.Mods.Where(m => string.Equals(m.Directory, issue.Directory, StringComparison.OrdinalIgnoreCase)))
                {
                    mod.Priority = Math.Max(mod.Priority, issue.OtherPriority + 1);
                }

                break;

            default:
                return false;
        }

        Issues.Remove(issue);
        plugin.SaveConfiguration();
        return true;
    }

    public bool AutoFixable(WardrobeIssue issue) => issue.Kind switch
    {
        WardrobeIssueKind.MissingMod or WardrobeIssueKind.BodyMissingMod => issue.FixDirectory != null,
        _ => true,
    };
}
