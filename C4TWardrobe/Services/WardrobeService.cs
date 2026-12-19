using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class WardrobeService
{
    public const int TempKey = 0x4B495443;
    private string Source => PartialUndress ? "yourself" : "C4T Wardrobe";

    public static readonly (byte Slot, string Key)[] Slots =
    {
        (3, "Head"), (4, "Body"), (5, "Hands"), (7, "Legs"), (8, "Feet"),
        (9, "Ears"), (10, "Neck"), (11, "Wrists"), (12, "RFinger"), (14, "LFinger"),
        (1, "MainHand"), (2, "OffHand"),
    };

    private readonly IDalamudPluginInterface pi;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Dictionary<byte, List<(uint Id, string Name, ushort Icon)>> itemsBySlot = new();
    private readonly Dictionary<string, HashSet<string>> changedItemCache = new();
    private List<(byte Id, string Name, uint Color)>? stains;

    public WardrobeService(IDalamudPluginInterface pi, IDataManager data, IPluginLog log)
    {
        this.pi = pi;
        this.data = data;
        this.log = log;
    }

    public Dictionary<byte, Guid> Worn { get; } = new();

    public const int BaseModItemLimit = 40;

    public sealed record SlotSnapshot(byte Slot, ulong ItemId, byte Stain1, byte Stain2, string ItemName, ushort Icon, List<(string Directory, string Name, bool IsBase)> Mods);

    private long nextSnapshot;
    private List<SlotSnapshot> snapshot = new();

    public static WardrobePiece? FindSaved(IEnumerable<WardrobePiece> pieces, SlotSnapshot snap)
    {
        var active = new HashSet<string>(snap.Mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        var candidates = pieces.Where(p => p.Slot == snap.Slot && p.ItemId == snap.ItemId).ToList();
        return candidates.Where(p => p.Mods.Count > 0 && p.Mods.All(m => active.Contains(m.Directory)))
                   .OrderByDescending(p => p.Mods.Count)
                   .ThenByDescending(p => p.Stain1 == snap.Stain1 && p.Stain2 == snap.Stain2)
                   .FirstOrDefault()
               ?? candidates.FirstOrDefault(p => p.Mods.Count == 0 && p.Stain1 == snap.Stain1 && p.Stain2 == snap.Stain2);
    }

    public WardrobePiece PieceFromSnapshot(SlotSnapshot snap)
    {
        var piece = new WardrobePiece
        {
            Name = snap.ItemName,
            Slot = snap.Slot,
            ItemId = snap.ItemId,
            Stain1 = snap.Stain1,
            Stain2 = snap.Stain2,
        };
        foreach (var mod in snap.Mods.Where(m => !m.IsBase))
        {
            if (CaptureCurrent(mod.Directory, mod.Name) is { } captured)
            {
                piece.Mods.Add(captured);
            }
        }

        return piece;
    }
    public IReadOnlyList<SlotSnapshot> Snapshot(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now < nextSnapshot)
        {
            return snapshot;
        }

        nextSnapshot = now + 2500;
        var result = new List<SlotSnapshot>();
        if (!GlamourerAvailable)
        {
            snapshot = result;
            return result;
        }

        JObject? equipment;
        try
        {
            var (ec, state) = pi.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState").InvokeFunc(0, 0);
            equipment = ec == 0 ? state?["Equipment"] as JObject : null;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Ausrüstung nicht lesbar.");
            equipment = null;
        }

        if (equipment == null)
        {
            snapshot = result;
            return result;
        }

        var enabled = PenumbraAvailable ? EnabledMods() : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = PenumbraAvailable ? GetModList() : new Dictionary<string, string>();
        foreach (var (slot, key) in Slots)
        {
            if (equipment[key] is not JObject entry)
            {
                continue;
            }

            var itemId = (ulong)(entry["ItemId"]?.Value<long>() ?? 0);
            var stain1 = (byte)(entry["Stain"]?.Value<int>() ?? 0);
            var stain2 = (byte)(entry["Stain2"]?.Value<int>() ?? 0);
            var item = itemId is > 0 and < uint.MaxValue - 1024 ? data.GetExcelSheet<Item>().GetRowOrDefault((uint)itemId) : null;
            var itemName = item?.Name.ExtractText() ?? string.Empty;
            var mods = new List<(string, string, bool)>();
            if (itemName.Length > 0)
            {
                foreach (var directory in enabled)
                {
                    var modName = names.GetValueOrDefault(directory, directory);
                    var changed = ChangedItems(directory, modName);
                    if (changed.Contains(itemName))
                    {
                        mods.Add((directory, modName, changed.Count > BaseModItemLimit));
                    }
                }
            }

            mods.Sort((a, b) => a.Item3 == b.Item3 ? string.Compare(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase) : a.Item3 ? 1 : -1);
            result.Add(new SlotSnapshot(slot, item != null ? itemId : 0, stain1, stain2, itemName, item?.Icon ?? 0, mods));
        }

        snapshot = result;
        return result;
    }

    private readonly Dictionary<byte, (ulong ItemId, byte Stain1, byte Stain2)> previousItems = new();
    private readonly HashSet<byte> held = new();
    private long nextDetection;

    public void Detect(IReadOnlyList<WardrobePiece> pieces, bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now < nextDetection)
        {
            return;
        }

        nextDetection = now + 1500;
        if (!GlamourerAvailable)
        {
            return;
        }

        Dictionary<byte, ulong> items;
        try
        {
            var (ec, state) = pi.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState").InvokeFunc(0, 0);
            if (ec != 0 || state?["Equipment"] is not JObject equipment)
            {
                return;
            }

            items = new Dictionary<byte, ulong>();
            foreach (var (slot, key) in Slots)
            {
                if (equipment[key] is JObject entry)
                {
                    items[slot] = (ulong)(entry["ItemId"]?.Value<long>() ?? 0);
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Erkennung: Glamourer-Zustand nicht lesbar.");
            return;
        }

        var enabled = pieces.Any(p => p.Mods.Count > 0) && PenumbraAvailable ? EnabledMods() : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var detected = new Dictionary<byte, Guid>();
        foreach (var piece in pieces)
        {
            var itemMatches = piece.ItemId == 0 || (items.TryGetValue(piece.Slot, out var current) && current == piece.ItemId);
            var modsMatch = piece.Mods.All(m => enabled.Contains(m.Directory));
            if (!itemMatches || !modsMatch || (piece.ItemId == 0 && piece.Mods.Count == 0))
            {
                continue;
            }

            if (!detected.ContainsKey(piece.Slot) || (Worn.TryGetValue(piece.Slot, out var mine) && mine == piece.Id) || (piece.ItemId != 0 && pieces.FirstOrDefault(p => p.Id == detected[piece.Slot])?.ItemId == 0))
            {
                detected[piece.Slot] = piece.Id;
            }
        }

        Worn.Clear();
        foreach (var (slot, id) in detected)
        {
            Worn[slot] = id;
        }
    }

    private readonly Dictionary<byte, List<(string Dir, string Name)>> tempBySlot = new();

    public bool PenumbraAvailable => IsLoaded("Penumbra");

    public bool SlappyGrabbyAvailable => IsLoaded("GrabbySlappy");

    public bool GlamourerAvailable => IsLoaded("Glamourer");

    private bool IsLoaded(string name)
    {
        foreach (var plugin in pi.InstalledPlugins)
        {
            if (plugin.IsLoaded && string.Equals(plugin.InternalName, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private int batchDepth;
    private JObject? batchState;
    private HashSet<string>? batchEnabled;
    private Dictionary<string, string>? batchNames;

    public IDisposable Batch()
    {
        batchDepth++;
        return new BatchScope(this);
    }

    private sealed class BatchScope : IDisposable
    {
        private WardrobeService? owner;

        public BatchScope(WardrobeService owner) => this.owner = owner;

        public void Dispose()
        {
            if (owner == null)
            {
                return;
            }

            if (--owner.batchDepth == 0)
            {
                owner.batchState = null;
                owner.batchEnabled = null;
                owner.batchNames = null;
            }

            owner = null;
        }
    }

    public Dictionary<string, string> GetModList()
    {
        if (batchDepth > 0 && batchNames != null)
        {
            return batchNames;
        }

        Dictionary<string, string> result;
        try
        {
            result = pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList").InvokeFunc();
        }
        catch (Exception)
        {
            result = new Dictionary<string, string>();
        }

        if (batchDepth > 0)
        {
            batchNames = result;
        }

        return result;
    }

    public Guid? PlayerCollection()
    {
        try
        {
            var result = pi.GetIpcSubscriber<int, (bool ObjectValid, bool IndividualSet, (Guid Id, string Name) EffectiveCollection)>("Penumbra.GetCollectionForObject.V5").InvokeFunc(0);
            return result.ObjectValid ? result.EffectiveCollection.Id : null;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Penumbra-Kollektion nicht ermittelbar.");
            return null;
        }
    }

    public WardrobeMod? CaptureCurrent(string directory, string name)
    {
        var collection = PlayerCollection();
        var mod = new WardrobeMod { Directory = directory, Name = name };
        if (collection == null)
        {
            return mod;
        }

        try
        {
            var (ec, settings) = pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>("Penumbra.GetCurrentModSettings.V5")
                .InvokeFunc(collection.Value, directory, name, false);
            if (ec == 0 && settings is { } current)
            {
                mod.Priority = current.Item2;
                mod.Settings = current.Item3.ToDictionary(k => k.Key, v => new List<string>(v.Value));
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Mod-Einstellungen nicht lesbar.");
        }

        return mod;
    }

    public bool? MatchesPenumbraDefault(SessionMod mod)
    {
        if (PlayerCollection() is not { } collection)
        {
            return null;
        }

        try
        {
            var (ec, current) = pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>("Penumbra.GetCurrentModSettings.V5")
                .InvokeFunc(collection, mod.Directory, mod.Name, false);
            if (ec != 0 || current is not { } settings)
            {
                return !mod.Enabled ? true : false;
            }

            if (settings.Item1 != mod.Enabled)
            {
                return false;
            }

            if (!mod.Enabled)
            {
                return true;
            }

            if (settings.Item2 != mod.Priority)
            {
                return false;
            }

            foreach (var (group, wanted) in mod.Settings)
            {
                var have = settings.Item3.TryGetValue(group, out var list) ? list : new List<string>();
                if (!new HashSet<string>(wanted).SetEquals(have))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Penumbra-Standard nicht vergleichbar.");
            return null;
        }
    }

    public string? WritePenumbraDefault(string directory, string name, bool enabled, int priority, IReadOnlyDictionary<string, List<string>> settings)
    {
        if (PlayerCollection() is not { } collection)
        {
            return Loc.T("Default.NoCollection");
        }

        try
        {
            var ec = pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TrySetMod.V5").InvokeFunc(collection, directory, name, enabled);
            if (ec is not (0 or 1))
            {
                return $"{name}: Penumbra {PenumbraError(ec)}";
            }

            if (!enabled)
            {
                return null;
            }

            pi.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.TrySetModPriority.V5").InvokeFunc(collection, directory, name, priority);
            var setSettings = pi.GetIpcSubscriber<Guid, string, string, string, IReadOnlyList<string>, int>("Penumbra.TrySetModSettings.V5");
            string? error = null;
            foreach (var (group, options) in settings)
            {
                var sec = setSettings.InvokeFunc(collection, directory, name, group, options);
                if (sec is not (0 or 1))
                {
                    error ??= $"{name} / {group}: Penumbra {PenumbraError(sec)}";
                }
            }

            return error;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Penumbra-Standard konnte nicht gespeichert werden.");
            return $"{name}: {ex.Message}";
        }
    }

    public List<WardrobeConflict> FindConflicts(WardrobePiece piece)
    {
        var result = new List<WardrobeConflict>();
        var collection = PlayerCollection();
        if (collection == null || piece.Mods.Count == 0 || piece.IgnoreConflicts)
        {
            return result;
        }

        Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Temporary, bool ForceInherit)>? all;
        try
        {
            var (ec, settings) = pi.GetIpcSubscriber<Guid, bool, bool, int, (int Ec, Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Temporary, bool ForceInherit)>? Settings)>("Penumbra.GetAllModSettings")
                .InvokeFunc(collection.Value, false, false, 0);
            all = ec == 0 ? settings : null;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Mod-Liste für Konfliktprüfung nicht lesbar.");
            return result;
        }

        if (all == null)
        {
            return result;
        }

        var ownDirs = new HashSet<string>(piece.Mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        foreach (var worn in Worn.Values)
        {
            if (FindPiece?.Invoke(worn) is { } other)
            {
                foreach (var mod in other.Mods)
                {
                    ownDirs.Add(mod.Directory);
                }
            }
        }

        var names = GetModList();
        var itemName = piece.ItemId != 0 ? ItemName(piece.Slot, piece.ItemId) : null;
        foreach (var mod in piece.Mods)
        {
            var mine = ChangedItems(mod.Directory, mod.Name);
            if (itemName != null)
            {
                mine = mine.Where(i => string.Equals(i, itemName, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            if (mine.Count == 0)
            {
                continue;
            }

            foreach (var (directory, setting) in all)
            {
                if (!setting.Enabled || ownDirs.Contains(directory) || setting.Priority <= mod.Priority)
                {
                    continue;
                }

                var theirs = ChangedItems(directory, names.GetValueOrDefault(directory, directory));
                var shared = mine.Intersect(theirs).Take(3).ToList();
                if (shared.Count > 0)
                {
                    result.Add(new WardrobeConflict(mod, directory, names.GetValueOrDefault(directory, directory), setting.Priority, shared));
                }
            }
        }

        return result;
    }

    public Func<Guid, WardrobePiece?>? FindPiece { get; set; }

    public HashSet<string> ModsForItem(string itemName, IEnumerable<string> enabled)
    {
        var names = GetModList();
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in enabled)
        {
            if (ChangedItems(directory, names.GetValueOrDefault(directory, directory)).Contains(itemName))
            {
                result.Add(directory);
            }
        }

        return result;
    }

    public Func<IEnumerable<string>>? ExtraActiveMods { get; set; }

    public HashSet<string> SessionEnabledMods()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in session.Values.SelectMany(v => v).Where(m => m.Enabled))
        {
            set.Add(mod.Directory);
        }

        return set;
    }

    public HashSet<string>? BaseEnabledMods()
    {
        if (PlayerCollection() is not { } collection)
        {
            return null;
        }

        try
        {
            var (ec, settings) = pi.GetIpcSubscriber<Guid, bool, bool, int, (int Ec, Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Temporary, bool ForceInherit)>? Settings)>("Penumbra.GetAllModSettings")
                .InvokeFunc(collection, false, true, 0);
            if (ec != 0 || settings == null)
            {
                return null;
            }

            return settings.Where(s => s.Value.Enabled).Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Aktive Mods nicht lesbar.");
            return null;
        }
    }

    public HashSet<string> EnabledMods()
    {
        if (batchDepth > 0 && batchEnabled != null)
        {
            return batchEnabled;
        }

        var result = ReadEnabledMods();
        if (batchDepth > 0)
        {
            batchEnabled = result;
        }

        return result;
    }

    private HashSet<string> ReadEnabledMods()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (ExtraActiveMods?.Invoke() is { } extra)
            {
                set.UnionWith(extra);
            }
        }
        catch (Exception)
        {
        }

        foreach (var mods in session.Values)
        {
            foreach (var mod in mods)
            {
                if (mod.Enabled)
                {
                    set.Add(mod.Directory);
                }
            }
        }

        var collection = PlayerCollection();
        if (collection == null)
        {
            return set;
        }

        try
        {
            var (ec, settings) = pi.GetIpcSubscriber<Guid, bool, bool, int, (int Ec, Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Temporary, bool ForceInherit)>? Settings)>("Penumbra.GetAllModSettings")
                .InvokeFunc(collection.Value, false, false, 0);
            if (ec == 0 && settings != null)
            {
                foreach (var (directory, setting) in settings)
                {
                    if (setting.Enabled)
                    {
                        set.Add(directory);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Aktive Mods nicht lesbar.");
        }

        return set;
    }

    private HashSet<string> ChangedItems(string directory, string name)
    {
        if (changedItemCache.TryGetValue(directory, out var cached))
        {
            return cached;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var custom = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        customItemCache[directory] = custom;
        try
        {
            var items = pi.GetIpcSubscriber<string, string, Dictionary<string, object?>>("Penumbra.GetChangedItems.V5").InvokeFunc(directory, name);
            foreach (var key in items.Keys)
            {
                if (key.StartsWith("Customization", StringComparison.OrdinalIgnoreCase))
                {
                    characterMods.Add(directory);
                    custom.Add(key);
                }
                else if (!key.Contains('/'))
                {
                    set.Add(key);
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Geänderte Gegenstände nicht lesbar.");
        }

        changedItemCache[directory] = set;
        return set;
    }

    private readonly HashSet<string> characterMods = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> customItemCache = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> CustomizationItems(string directory, string name)
    {
        if (!customItemCache.TryGetValue(directory, out var set))
        {
            ChangedItems(directory, name);
            set = customItemCache.GetValueOrDefault(directory) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        return set;
    }

    public List<WardrobeMod> CustomizationRivals(IEnumerable<WardrobeMod> own, IReadOnlyCollection<string>? words = null, IEnumerable<string>? keep = null)
    {
        var mine = own.ToList();
        var ownDirs = new HashSet<string>(mine.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        if (keep != null)
        {
            ownDirs.UnionWith(keep);
        }

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mine)
        {
            keys.UnionWith(CustomizationItems(mod.Directory, mod.Name).Where(k => words == null || words.Count == 0 || words.Any(w => k.Contains(w, StringComparison.OrdinalIgnoreCase))));
        }

        var result = new List<WardrobeMod>();
        if (keys.Count == 0)
        {
            return result;
        }

        var names = GetModList();
        foreach (var directory in EnabledMods())
        {
            if (ownDirs.Contains(directory))
            {
                continue;
            }

            var name = names.GetValueOrDefault(directory, directory);
            if (CustomizationItems(directory, name).Overlaps(keys) && !IsBaseMod(directory, name))
            {
                result.Add(new WardrobeMod { Directory = directory, Name = name });
            }
        }

        return result;
    }

    public bool IsBaseMod(string directory, string name) => ChangedItems(directory, name).Count > BaseModItemLimit || IsSkeletonMod(directory);

    private readonly Dictionary<string, (bool Any, bool Pure)> skeletonCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex BaseSkeleton = new(@"(^|/)skeleton/base/b\d{4}/skl_c\d{4}b\d{4}\.(sklb|skp)$|\.pbd$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex AnySkeleton = new(@"\.(sklb|skp|pbd|phyb)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public bool IsPureSkeleton(string directory, string name) => SkeletonInfo(directory).Pure;

    public bool IsSkeletonMod(string directory) => SkeletonInfo(directory).Any;

    private (bool Any, bool Pure) SkeletonInfo(string directory)
    {
        if (skeletonCache.TryGetValue(directory, out var known))
        {
            return known;
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (ModDirectory() is { } root)
            {
                var folder = Path.Combine(root, directory);
                if (Directory.Exists(folder))
                {
                    foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
                    {
                        var json = JToken.Parse(File.ReadAllText(file));
                        foreach (var files in json.SelectTokens("$..Files").OfType<JObject>())
                        {
                            foreach (var property in files.Properties())
                            {
                                paths.Add(property.Name.Replace('\\', '/'));
                            }
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
        }

        var any = paths.Any(p => BaseSkeleton.IsMatch(p));
        var pure = any && paths.Count(p => AnySkeleton.IsMatch(p)) >= paths.Count * 0.8;
        var result = (any, pure);
        skeletonCache[directory] = result;
        return result;
    }

    public IReadOnlyCollection<string> ChangedItemNames(string directory, string name) => ChangedItems(directory, name);

    public string? ResolvePlayerPath(string gamePath)
    {
        try
        {
            return pi.GetIpcSubscriber<string, string>("Penumbra.ResolvePlayerPath").InvokeFunc(gamePath);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? modDirectory;

    public string? ModDirectory()
    {
        if (modDirectory != null)
        {
            return modDirectory;
        }

        try
        {
            modDirectory = pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory").InvokeFunc();
        }
        catch (Exception)
        {
            modDirectory = null;
        }

        return modDirectory;
    }

    public IReadOnlyDictionary<string, (string[] Options, int Type)>? AvailableSettings(string directory, string name)
    {
        try
        {
            var groups = pi.GetIpcSubscriber<string, string, IReadOnlyDictionary<string, (string[], int)>?>("Penumbra.GetAvailableModSettings.V5").InvokeFunc(directory, name);
            return groups?.ToDictionary(g => g.Key, g => (g.Value.Item1, g.Value.Item2));
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Mod-Optionen nicht lesbar.");
            return null;
        }
    }

    private Dictionary<string, (byte Slot, uint Id)>? itemsByName;

    public (byte Slot, uint Id)? EquipmentByName(string name)
    {
        if (itemsByName == null)
        {
            var map = new Dictionary<string, (byte, uint)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (slot, _) in Slots)
            {
                if (slot == 14)
                {
                    continue;
                }

                foreach (var item in ItemsFor(slot))
                {
                    map.TryAdd(item.Name, (slot, item.Id));
                }
            }

            itemsByName = map;
        }

        return itemsByName.TryGetValue(name, out var found) ? found : null;
    }

    public bool IsCharacterMod(string directory, string name)
    {
        var items = ChangedItems(directory, name);
        return characterMods.Contains(directory) || items.Count > BaseModItemLimit;
    }

    public void ClearCache()
    {
        changedItemCache.Clear();
        characterMods.Clear();
        skeletonCache.Clear();
        customItemCache.Clear();
    }

    public JObject? CurrentState()
    {
        if (batchDepth > 0 && batchState != null)
        {
            return batchState;
        }

        try
        {
            var (ec, state) = pi.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState").InvokeFunc(0, 0);
            if (batchDepth > 0 && ec == 0)
            {
                batchState = state;
            }

            return ec == 0 ? state : null;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Glamourer-Zustand nicht lesbar.");
            return null;
        }
    }

    public string? Wear(WardrobePiece piece, IReadOnlyCollection<WardrobeConflict> disableOthers, bool raisePriority, bool setItem = true)
    {
        if (!Worn.ContainsKey(piece.Slot) && !held.Contains(piece.Slot) && CurrentItem(piece.Slot) is { } before)
        {
            previousItems[piece.Slot] = before;
        }

        RemoveMods(piece.Slot);
        Worn.Remove(piece.Slot);
        var applied = new List<(string Dir, string Name)>();
        string? error = null;
        var maxConflict = disableOthers.Count == 0 ? 0 : disableOthers.Max(c => c.OtherPriority);
        foreach (var mod in piece.Mods)
        {
            var priority = raisePriority ? Math.Max(mod.Priority, maxConflict + 1) : mod.Priority;
            var settings = (IReadOnlyDictionary<string, IReadOnlyList<string>>)mod.Settings.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value);
            var ec = SetTemporary(mod.Directory, mod.Name, true, priority, settings, piece.Slot, out var resolved);
            if (ec != 0)
            {
                error ??= $"{mod.Name}: Penumbra {PenumbraError(ec)}";
                continue;
            }

            applied.Add((resolved, mod.Name));
        }

        if (!raisePriority)
        {
            foreach (var conflict in disableOthers)
            {
                if (applied.Any(a => string.Equals(a.Dir, conflict.OtherDirectory, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (SetTemporary(conflict.OtherDirectory, conflict.OtherName, false, conflict.OtherPriority, new Dictionary<string, IReadOnlyList<string>>(), piece.Slot, out var resolved) == 0)
                {
                    applied.Add((resolved, conflict.OtherName));
                }
            }
        }

        tempBySlot[piece.Slot] = applied;
        CommitSession(piece.Slot);
        if (piece.ItemId != 0 && setItem)
        {
            try
            {
                var ec = new Glamourer.Api.IpcSubscribers.SetItem(pi).Invoke(0, (Glamourer.Api.Enums.ApiEquipSlot)piece.Slot, piece.ItemId, new List<byte> { piece.Stain1, piece.Stain2 }, 0, Glamourer.Api.Enums.ApplyFlag.Once | Glamourer.Api.Enums.ApplyFlag.Equipment);
                if (ec != Glamourer.Api.Enums.GlamourerApiEc.Success)
                {
                    log.Debug($"[C4T Wardrobe] Glamourer.SetItem lieferte {ec}.");
                }
            }
            catch (Exception ex)
            {
                return "Glamourer: " + ex.Message;
            }
        }

        Worn[piece.Slot] = piece.Id;
        Redraw();
        return error;
    }

    public void TakeOff(byte slot, bool redraw = true)
    {
        RemoveMods(slot);
        if (Worn.Remove(slot, out var id) && FindPiece?.Invoke(id) is { ItemId: not 0 })
        {
            ClearSlot(slot);
        }

        if (redraw)
        {
            Redraw();
        }
    }

    private const byte OutfitSlot = 0;

    private const byte BodySlot = 0xF0;

    public const byte LookSlotBase = 0xE0;

    public const byte LookDesignSlot = 0xEF;

    public static bool IsLookSlot(byte slot) => slot >= LookSlotBase && slot <= LookDesignSlot;

    public string? ApplyBody(IReadOnlyList<WardrobeMod> enable, IEnumerable<WardrobeMod> disable) => ApplySlotMods(BodySlot, enable, disable);

    public void ClearSlotMods(byte slot, bool redraw = true)
    {
        RemoveMods(slot);
        if (redraw)
        {
            Redraw();
        }
    }

    public void ClearLookParts(bool redraw = true)
    {
        foreach (var slot in tempBySlot.Keys.Where(k => k >= LookSlotBase && k < LookDesignSlot).ToList())
        {
            RemoveMods(slot);
        }

        if (redraw)
        {
            Redraw();
        }
    }

    public string? ApplySlotMods(byte slot, IReadOnlyList<WardrobeMod> enable, IEnumerable<WardrobeMod> disable, bool redraw = true)
    {
        disable = disable.ToList();
        var reused = new HashSet<string>(enable.Select(m => m.Directory).Concat(disable.Select(m => m.Directory)), StringComparer.OrdinalIgnoreCase);
        var kept = RemoveMods(slot, reused);
        try
        {
            return ApplySlotModsCore(slot, enable, disable, redraw, kept);
        }
        finally
        {
            foreach (var (dir, name) in kept)
            {
                if (tempBySlot.Values.Any(other => other.Any(m => string.Equals(m.Dir, dir, StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                Release(dir, name);
            }
        }
    }

    private string? ApplySlotModsCore(byte slot, IReadOnlyList<WardrobeMod> enable, IEnumerable<WardrobeMod> disable, bool redraw, List<(string Dir, string Name)> kept)
    {
        string? error = null;
        var applied = new List<(string Dir, string Name)>();
        var empty = (IReadOnlyDictionary<string, IReadOnlyList<string>>)new Dictionary<string, IReadOnlyList<string>>();
        foreach (var mod in enable)
        {
            var settings = (IReadOnlyDictionary<string, IReadOnlyList<string>>)mod.Settings.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value);
            var ec = SetTemporary(mod.Directory, mod.Name, true, mod.Priority, settings, slot, out var resolved);
            if (ec != 0)
            {
                error ??= $"{mod.Name}: Penumbra {PenumbraError(ec)}";
                continue;
            }

            applied.Add((resolved, mod.Name));
        }

        foreach (var mod in disable)
        {
            if (applied.Any(a => string.Equals(a.Dir, mod.Directory, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (SetTemporary(mod.Directory, mod.Name, false, mod.Priority, empty, slot, out var resolved) == 0)
            {
                applied.Add((resolved, mod.Name));
            }
        }

        kept.RemoveAll(k => applied.Any(a => string.Equals(a.Dir, k.Dir, StringComparison.OrdinalIgnoreCase)));
        if (applied.Count > 0)
        {
            tempBySlot[slot] = applied;
            CommitSession(slot);
        }

        if (redraw)
        {
            Redraw();
        }

        return error;
    }

    public void ClearBody()
    {
        RemoveMods(BodySlot);
        Redraw();
    }

    public string? ApplyOutfitMods(IReadOnlyList<WardrobeMod> mods, IReadOnlyList<WardrobeMod> disable)
    {
        if (disable.Count == 0)
        {
            return ApplyOutfitMods(mods);
        }

        var enabled = new HashSet<string>(mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        return ApplySlotMods(OutfitSlot, mods, disable.Where(d => !enabled.Contains(d.Directory)).ToList());
    }

    public string? ApplyOutfitMods(IReadOnlyList<WardrobeMod> mods)
    {
        RemoveMods(OutfitSlot);
        string? error = null;
        var applied = new List<(string Dir, string Name)>();
        foreach (var mod in mods)
        {
            var settings = (IReadOnlyDictionary<string, IReadOnlyList<string>>)mod.Settings.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value);
            var ec = SetTemporary(mod.Directory, mod.Name, true, mod.Priority, settings, OutfitSlot, out var resolved);
            if (ec != 0)
            {
                error ??= $"{mod.Name}: Penumbra {PenumbraError(ec)}";
                continue;
            }

            applied.Add((resolved, mod.Name));
        }

        if (applied.Count > 0)
        {
            tempBySlot[OutfitSlot] = applied;
            CommitSession(OutfitSlot);
        }

        Redraw();
        return error;
    }

    public void RestoreSlot(byte slot)
    {
        held.Remove(slot);
        RemoveMods(slot);
        Worn.Remove(slot);
        ClearSlot(slot);
    }

    public void ShowEmpty(byte slot)
    {
        if (!Worn.ContainsKey(slot) && !held.Contains(slot) && CurrentItem(slot) is { } before)
        {
            previousItems[slot] = before;
        }

        held.Add(slot);
        RemoveMods(slot);
        Worn.Remove(slot);
        EmptySlot(slot);
    }

    public void RedrawPlayer() => Redraw();

    public void TakeOffSlot(byte slot)
    {
        RemoveMods(slot);
        Worn.Remove(slot);
        ClearSlot(slot);
        Redraw();
    }

    public void TakeOffAll()
    {
        foreach (var slot in Worn.Keys.ToList())
        {
            TakeOff(slot, false);
        }

        Redraw();
    }

    public void ResetMods()
    {
        deferredOff.Clear();
        if (tempBySlot.Count == 0)
        {
            Worn.Clear();
            return;
        }

        foreach (var slot in tempBySlot.Keys.ToList())
        {
            RemoveMods(slot);
        }

        Worn.Clear();
        Redraw();
    }

    private void RemoveMods(byte slot) => RemoveMods(slot, null);

    private List<(string Dir, string Name)> RemoveMods(byte slot, HashSet<string>? reuse)
    {
        var kept = new List<(string Dir, string Name)>();
        pendingSession.Remove(slot);
        deferredOff.Remove(slot);
        if (session.Remove(slot))
        {
            PublishSession();
        }

        if (!tempBySlot.Remove(slot, out var mods))
        {
            return kept;
        }

        foreach (var (dir, name) in mods)
        {
            if (tempBySlot.Values.Any(other => other.Any(m => string.Equals(m.Dir, dir, StringComparison.OrdinalIgnoreCase))))
            {
                if (reuse == null || !reuse.Contains(dir))
                {
                    ReapplyOwner(dir);
                }

                continue;
            }

            if (reuse != null && reuse.Contains(dir))
            {
                kept.Add((dir, name));
                continue;
            }

            Release(dir, name);
        }

        return kept;
    }

    private readonly Dictionary<byte, List<SessionMod>> deferredOff = new();

    private void Release(string dir, string name)
    {
        try
        {
            pi.GetIpcSubscriber<int, string, string, int, int>("Penumbra.RemoveTemporaryModSettingsPlayer.V5").InvokeFunc(0, dir, name, TempKey);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Vorübergehende Mod-Einstellung nicht entfernbar.");
        }

        foreach (var (owner, list) in deferredOff)
        {
            var waiting = list.Find(m => string.Equals(m.Directory, dir, StringComparison.OrdinalIgnoreCase));
            if (waiting == null || EnabledElsewhere(dir))
            {
                continue;
            }

            list.Remove(waiting);
            if (SetTemporaryRaw(waiting.Directory, waiting.Name, false, waiting.Priority, new Dictionary<string, IReadOnlyList<string>>()) != 0)
            {
                return;
            }

            if (!tempBySlot.TryGetValue(owner, out var held))
            {
                tempBySlot[owner] = held = new List<(string Dir, string Name)>();
            }

            held.Add((waiting.Directory, waiting.Name));
            if (!session.TryGetValue(owner, out var entries))
            {
                session[owner] = entries = new List<SessionMod>();
            }

            entries.Add(waiting);
            PublishSession();
            return;
        }
    }

    private void ReapplyOwner(string dir)
    {
        var owners = session.Values.SelectMany(v => v).Where(m => string.Equals(m.Directory, dir, StringComparison.OrdinalIgnoreCase)).ToList();
        var winner = owners.LastOrDefault(m => m.Enabled) ?? owners.LastOrDefault();
        if (winner == null)
        {
            return;
        }

        var settings = (IReadOnlyDictionary<string, IReadOnlyList<string>>)winner.Settings.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value);
        SetTemporaryRaw(winner.Directory, winner.Name, winner.Enabled, winner.Priority, settings);
    }

    private void ClearSlot(byte slot)
    {
        var setItem = new Glamourer.Api.IpcSubscribers.SetItem(pi);
        if (previousItems.Remove(slot, out var previous) && previous.ItemId != 0)
        {
            try
            {
                if (setItem.Invoke(0, (Glamourer.Api.Enums.ApiEquipSlot)slot, previous.ItemId, new List<byte> { previous.Stain1, previous.Stain2 }, 0, Glamourer.Api.Enums.ApplyFlag.Once | Glamourer.Api.Enums.ApplyFlag.Equipment) == Glamourer.Api.Enums.GlamourerApiEc.Success)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                log.Debug(ex, "[C4T Wardrobe] Vorheriger Gegenstand nicht wiederherstellbar.");
            }
        }

        EmptySlot(slot);
    }

    private void EmptySlot(byte slot)
    {
        var setItem = new Glamourer.Api.IpcSubscribers.SetItem(pi);
        var index = slot switch
        {
            3 => 0u,
            4 => 1u,
            5 => 2u,
            7 => 3u,
            8 => 4u,
            9 => 5u,
            10 => 6u,
            11 => 7u,
            12 => 8u,
            14 => 9u,
            _ => uint.MaxValue,
        };
        if (index == uint.MaxValue)
        {
            return;
        }

        var nothingSlot = slot == 14 ? 12u : slot;
        foreach (var candidate in new[] { (ulong)(uint.MaxValue - 128 - nothingSlot), (ulong)(uint.MaxValue - 128 - index), 0UL })
        {
            try
            {
                var ec = setItem.Invoke(0, (Glamourer.Api.Enums.ApiEquipSlot)slot, candidate, new List<byte> { 0, 0 }, 0, Glamourer.Api.Enums.ApplyFlag.Once | Glamourer.Api.Enums.ApplyFlag.Equipment);
                log.Debug($"[C4T Wardrobe] Slot {slot} leeren mit {candidate}: {ec}");
                if (ec == Glamourer.Api.Enums.GlamourerApiEc.Success)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                log.Debug(ex, "[C4T Wardrobe] Slot konnte nicht geleert werden.");
            }
        }
    }

    private readonly Dictionary<byte, List<SessionMod>> session = new();
    private readonly Dictionary<byte, List<SessionMod>> pendingSession = new();
    private bool suppressSession;

    public Action<List<SessionMod>>? SessionChanged { get; set; }

    private void CommitSession(byte slot)
    {
        session[slot] = pendingSession.Remove(slot, out var list) ? list : new List<SessionMod>();
        PublishSession();
    }

    private void PublishSession()
    {
        if (!suppressSession)
        {
            SessionChanged?.Invoke(session.Values.SelectMany(v => v).ToList());
        }
    }

    public int RestoreSession(IReadOnlyList<SessionMod> mods)
    {
        var restored = 0;
        foreach (var group in mods.GroupBy(m => m.Slot))
        {
            RemoveMods(group.Key);
            var applied = new List<(string Dir, string Name)>();
            foreach (var mod in group)
            {
                var settings = (IReadOnlyDictionary<string, IReadOnlyList<string>>)mod.Settings.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value);
                if (SetTemporary(mod.Directory, mod.Name, mod.Enabled, mod.Priority, settings, group.Key, out var resolved) == 0)
                {
                    applied.Add((resolved, mod.Name));
                    restored++;
                }
            }

            if (applied.Count > 0)
            {
                tempBySlot[group.Key] = applied;
                CommitSession(group.Key);
            }
        }

        if (restored > 0)
        {
            Redraw();
        }

        return restored;
    }

    public List<(byte Slot, List<SessionMod> Mods)> LockedModsBySlot() =>
        session.Where(kv => kv.Value.Count > 0)
            .OrderBy(kv => LockedSlotOrder(kv.Key))
            .Select(kv => (kv.Key, kv.Value.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();

    private static int LockedSlotOrder(byte slot)
    {
        if (slot == OutfitSlot)
        {
            return 0;
        }

        var index = Array.FindIndex(Slots, s => s.Slot == slot);
        if (index >= 0)
        {
            return 10 + index;
        }

        return slot == BodySlot ? 100 : 200 + slot;
    }

    public static bool IsOutfitSlot(byte slot) => slot == OutfitSlot;

    public static bool IsBodySlot(byte slot) => slot == BodySlot;

    public bool ShareMods { get; set; } = true;

    public bool PartialUndress { get; set; }

    private int LockKey => ShareMods || PartialUndress ? 0 : TempKey;

    public void RelockSession()
    {
        foreach (var mod in LockedMods())
        {
            try
            {
                pi.GetIpcSubscriber<int, string, string, int, int>("Penumbra.RemoveTemporaryModSettingsPlayer.V5").InvokeFunc(0, mod.Directory, mod.Name, TempKey);
            }
            catch (Exception ex)
            {
                log.Debug(ex, "[C4T Wardrobe] Vorübergehende Mod-Einstellung nicht entfernbar.");
            }

            var settings = (IReadOnlyDictionary<string, IReadOnlyList<string>>)mod.Settings.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value);
            SetTemporaryRaw(mod.Directory, mod.Name, mod.Enabled, mod.Priority, settings);
        }
    }

    public List<SessionMod> LockedMods()
    {
        var result = new List<SessionMod>();
        foreach (var mod in session.Values.SelectMany(v => v))
        {
            var index = result.FindIndex(m => string.Equals(m.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                if (mod.Enabled || !result[index].Enabled)
                {
                    result[index] = mod;
                }
            }
            else
            {
                result.Add(mod);
            }
        }

        return result.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public string? EditLockedMod(string directory, bool enabled, int priority, Dictionary<string, List<string>> settings)
    {
        string? name = null;
        foreach (var mod in session.Values.SelectMany(v => v))
        {
            if (!string.Equals(mod.Directory, directory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            mod.Enabled = enabled;
            mod.Priority = priority;
            mod.Settings = settings.ToDictionary(k => k.Key, v => v.Value.ToList());
            name = mod.Name;
        }

        if (name == null)
        {
            return null;
        }

        var readOnly = (IReadOnlyDictionary<string, IReadOnlyList<string>>)settings.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value);
        var ec = SetTemporaryRaw(directory, name, enabled, priority, readOnly);
        var defaultError = WritePenumbraDefault(directory, name, enabled, priority, settings);
        PublishSession();
        Redraw();
        return ec == 0 ? defaultError : $"{name}: Penumbra {PenumbraError(ec)}";
    }

    public void ReleaseLockedMod(string directory)
    {
        string? name = null;
        foreach (var (slot, list) in session)
        {
            foreach (var mod in list.Where(m => string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase)))
            {
                name ??= mod.Name;
            }

            list.RemoveAll(m => string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var list in tempBySlot.Values)
        {
            foreach (var mod in list.Where(m => string.Equals(m.Dir, directory, StringComparison.OrdinalIgnoreCase)))
            {
                name ??= mod.Name;
            }

            list.RemoveAll(m => string.Equals(m.Dir, directory, StringComparison.OrdinalIgnoreCase));
        }

        if (name == null)
        {
            return;
        }

        try
        {
            pi.GetIpcSubscriber<int, string, string, int, int>("Penumbra.RemoveTemporaryModSettingsPlayer.V5").InvokeFunc(0, directory, name, TempKey);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Vorübergehende Mod-Einstellung nicht entfernbar.");
        }

        PublishSession();
        Redraw();
    }

    private static bool IsLookOrBodySlot(byte slot) => IsLookSlot(slot) || slot == BodySlot;

    public List<SessionMod> LookSessionSnapshot() =>
        session.Where(kv => IsLookOrBodySlot(kv.Key))
            .SelectMany(kv => kv.Value)
            .Select(m => new SessionMod
            {
                Slot = m.Slot,
                Directory = m.Directory,
                Name = m.Name,
                Enabled = m.Enabled,
                Priority = m.Priority,
                Settings = m.Settings.ToDictionary(k => k.Key, v => v.Value.ToList()),
            })
            .ToList();

    public void RestoreLookSession(IReadOnlyList<SessionMod> snapshot)
    {
        foreach (var slot in tempBySlot.Keys.Where(k => IsLookOrBodySlot(k) && snapshot.All(m => m.Slot != k)).ToList())
        {
            RemoveMods(slot);
        }

        if (snapshot.Count == 0 || RestoreSession(snapshot) == 0)
        {
            Redraw();
        }
    }

    public List<SessionMod> OutfitModsSnapshot() => session.TryGetValue(OutfitSlot, out var list) ? list.ToList() : new List<SessionMod>();

    public void RestoreOutfitMods(IReadOnlyList<SessionMod> snapshot)
    {
        if (snapshot.Count == 0)
        {
            RemoveMods(OutfitSlot);
            Redraw();
            return;
        }

        RestoreSession(snapshot);
    }

    public bool ApplyLookState(Newtonsoft.Json.Linq.JObject state)
    {
        try
        {
            var ec = new Glamourer.Api.IpcSubscribers.ApplyState(pi).Invoke(state, 0, 0, Glamourer.Api.Enums.ApplyFlag.Customization);
            if (ec != Glamourer.Api.Enums.GlamourerApiEc.Success)
            {
                log.Information($"[C4T Wardrobe] Glamourer hat das Aussehen nicht übernommen: {ec}");
            }

            return ec == Glamourer.Api.Enums.GlamourerApiEc.Success;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Aussehen konnte nicht gesetzt werden.");
            return false;
        }
    }

    public bool ApplyState(Newtonsoft.Json.Linq.JObject state)
    {
        try
        {
            var ec = new Glamourer.Api.IpcSubscribers.ApplyState(pi).Invoke(state, 0, 0, Glamourer.Api.Enums.ApplyFlag.Once | Glamourer.Api.Enums.ApplyFlag.Equipment | Glamourer.Api.Enums.ApplyFlag.Customization);
            return ec == Glamourer.Api.Enums.GlamourerApiEc.Success;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Glamourer-Zustand konnte nicht wiederhergestellt werden.");
            return false;
        }
    }

    public string? RevertToGame()
    {
        foreach (var slot in tempBySlot.Keys.Where(k => k != BodySlot && !IsLookSlot(k)).ToList())
        {
            RemoveMods(slot);
        }

        Worn.Clear();
        held.Clear();
        previousItems.Clear();
        try
        {
            var ec = new Glamourer.Api.IpcSubscribers.RevertState(pi).Invoke(0, 0, Glamourer.Api.Enums.ApplyFlag.Once | Glamourer.Api.Enums.ApplyFlag.Equipment);
            Redraw();
            return ec == Glamourer.Api.Enums.GlamourerApiEc.Success ? null : "Glamourer: " + ec;
        }
        catch (Exception ex)
        {
            Redraw();
            return "Glamourer: " + ex.Message;
        }
    }

    public void ResetModsKeepSession()
    {
        suppressSession = true;
        try
        {
            ResetMods();
        }
        finally
        {
            suppressSession = false;
        }
    }

    private const int SkippedBecauseEnabledElsewhere = 254;

    private Dictionary<string, string>? resolveModList;
    private long resolveModListAt;

    private (string Directory, string Name) ResolveMod(string directory, string name)
    {
        var now = Environment.TickCount64;
        if (resolveModList == null || now - resolveModListAt > 10000)
        {
            resolveModList = GetModList();
            resolveModListAt = now;
        }

        var mods = resolveModList;
        if (mods.Count == 0 || mods.ContainsKey(directory))
        {
            return (directory, name);
        }

        var wanted = HeliosphereKey(directory);
        if (wanted != null)
        {
            foreach (var (dir, modName) in mods)
            {
                if (HeliosphereKey(dir) == wanted)
                {
                    log.Information($"[C4T Wardrobe] Mod \"{directory}\" fehlt, nutze aktualisierte Version \"{dir}\".");
                    return (dir, modName);
                }
            }
        }

        var sameName = mods.Where(m => string.Equals(m.Value, name, StringComparison.OrdinalIgnoreCase)).Select(m => m.Key).ToList();
        if (sameName.Count == 1)
        {
            log.Information($"[C4T Wardrobe] Mod \"{directory}\" fehlt, nutze \"{sameName[0]}\" mit gleichem Namen.");
            return (sameName[0], name);
        }

        return (directory, name);
    }

    private static string? HeliosphereKey(string directory)
    {
        var match = System.Text.RegularExpressions.Regex.Match(directory, @"^(hs-.+)-\d[^-]*-([^-]+)$");
        return match.Success ? (match.Groups[1].Value + "|" + match.Groups[2].Value).ToLowerInvariant() : null;
    }

    private bool EnabledElsewhere(string directory) =>
        pendingSession.Values.Concat(session.Values).Any(list => list.Any(m => m.Enabled && string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase)));

    private int SetTemporary(string directory, string name, bool enabled, int priority, IReadOnlyDictionary<string, IReadOnlyList<string>> settings, byte? slot = null) =>
        SetTemporary(directory, name, enabled, priority, settings, slot, out _);

    private int SetTemporary(string originalDirectory, string originalName, bool enabled, int priority, IReadOnlyDictionary<string, IReadOnlyList<string>> settings, byte? slot, out string directory)
    {
        var (resolvedDirectory, name) = ResolveMod(originalDirectory, originalName);
        directory = resolvedDirectory;
        var dir = resolvedDirectory;
        if (!enabled && EnabledElsewhere(directory))
        {
            if (slot is { } waitingSlot)
            {
                if (!deferredOff.TryGetValue(waitingSlot, out var waiting))
                {
                    deferredOff[waitingSlot] = waiting = new List<SessionMod>();
                }

                waiting.RemoveAll(m => string.Equals(m.Directory, dir, StringComparison.OrdinalIgnoreCase));
                waiting.Add(new SessionMod { Slot = waitingSlot, Directory = directory, Name = name, Enabled = false, Priority = priority });
            }

            return SkippedBecauseEnabledElsewhere;
        }

        var ec = SetTemporaryRaw(directory, name, enabled, priority, settings);
        if (ec is 4 or 5 && !string.Equals(directory, originalDirectory, StringComparison.OrdinalIgnoreCase))
        {
            settings = FilterToAvailable(directory, name, settings);
            ec = SetTemporaryRaw(directory, name, enabled, priority, settings);
        }

        if (ec == 0 && slot is { } s)
        {
            if (!pendingSession.TryGetValue(s, out var list))
            {
                pendingSession[s] = list = new List<SessionMod>();
            }

            list.RemoveAll(m => string.Equals(m.Directory, dir, StringComparison.OrdinalIgnoreCase));
            list.Add(new SessionMod
            {
                Slot = s,
                Directory = directory,
                Name = name,
                Enabled = enabled,
                Priority = priority,
                Settings = settings.ToDictionary(k => k.Key, v => v.Value.ToList()),
            });
        }

        return ec;
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> FilterToAvailable(string directory, string name, IReadOnlyDictionary<string, IReadOnlyList<string>> settings)
    {
        var available = AvailableSettings(directory, name);
        if (available == null)
        {
            return new Dictionary<string, IReadOnlyList<string>>();
        }

        var result = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (group, options) in settings)
        {
            if (available.TryGetValue(group, out var known))
            {
                result[group] = options.Where(known.Options.Contains).ToList();
            }
        }

        return result;
    }

    private int SetTemporaryRaw(string directory, string name, bool enabled, int priority, IReadOnlyDictionary<string, IReadOnlyList<string>> settings)
    {
        try
        {
            return pi.GetIpcSubscriber<int, string, string, (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>), string, int, int>("Penumbra.SetTemporaryModSettingsPlayer.V5")
                .InvokeFunc(0, directory, name, (false, enabled, priority, settings), Source, LockKey);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Vorübergehende Mod-Einstellung fehlgeschlagen.");
            return 255;
        }
    }

    private void Redraw()
    {
        try
        {
            pi.GetIpcSubscriber<int, int, object>("Penumbra.RedrawObject.V5").InvokeAction(0, 0);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Neuzeichnen fehlgeschlagen.");
        }
    }

    private static string PenumbraError(int ec) => ec switch
    {
        3 => "ModMissing",
        SkippedBecauseEnabledElsewhere => "EnabledElsewhere",
        4 => "OptionGroupMissing",
        5 => "OptionMissing",
        19 => "TemporarySettingDisallowed",
        20 => "TemporarySettingImpossible",
        22 => "CollectionInactive",
        _ => "Error " + ec,
    };

    public void SetSlotItem(byte slot, ulong itemId, byte stain1, byte stain2)
    {
        try
        {
            new Glamourer.Api.IpcSubscribers.SetItem(pi).Invoke(0, (Glamourer.Api.Enums.ApiEquipSlot)slot, itemId, new List<byte> { stain1, stain2 }, 0, Glamourer.Api.Enums.ApplyFlag.Once | Glamourer.Api.Enums.ApplyFlag.Equipment);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Gegenstand nicht wiederherstellbar.");
        }
    }

    public bool ApplyDyes(WardrobePiece piece)
    {
        if (piece.ItemId == 0 || !GlamourerAvailable || CurrentItem(piece.Slot) is not { } now || now.ItemId != piece.ItemId)
        {
            return false;
        }

        try
        {
            var ec = new Glamourer.Api.IpcSubscribers.SetItem(pi).Invoke(0, (Glamourer.Api.Enums.ApiEquipSlot)piece.Slot, piece.ItemId, new List<byte> { piece.Stain1, piece.Stain2 }, 0, Glamourer.Api.Enums.ApplyFlag.Once | Glamourer.Api.Enums.ApplyFlag.Equipment);
            return ec == Glamourer.Api.Enums.GlamourerApiEc.Success;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public (ulong ItemId, byte Stain1, byte Stain2)? CurrentItem(byte slot)
    {
        try
        {
            var (ec, state) = pi.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState").InvokeFunc(0, 0);
            var key = Slots.FirstOrDefault(s => s.Slot == slot).Key;
            if (ec != 0 || state?["Equipment"]?[key] is not JObject entry)
            {
                return null;
            }

            return ((ulong)(entry["ItemId"]?.Value<long>() ?? 0), (byte)(entry["Stain"]?.Value<int>() ?? 0), (byte)(entry["Stain2"]?.Value<int>() ?? 0));
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Glamourer-Zustand nicht lesbar.");
            return null;
        }
    }

    public List<(uint Id, string Name, ushort Icon)> ItemsFor(byte slot)
    {
        if (itemsBySlot.TryGetValue(slot, out var cached))
        {
            return cached;
        }

        var list = new List<(uint, string, ushort)>();
        try
        {
            foreach (var item in data.GetExcelSheet<Item>())
            {
                if (item.EquipSlotCategory.ValueNullable is not { } category || item.Name.IsEmpty)
                {
                    continue;
                }

                var fits = slot switch
                {
                    1 => category.MainHand != 0,
                    2 => category.OffHand != 0,
                    3 => category.Head != 0,
                    4 => category.Body != 0,
                    5 => category.Gloves != 0,
                    7 => category.Legs != 0,
                    8 => category.Feet != 0,
                    9 => category.Ears != 0,
                    10 => category.Neck != 0,
                    11 => category.Wrists != 0,
                    12 or 14 => category.FingerL != 0 || category.FingerR != 0,
                    _ => false,
                };
                if (fits)
                {
                    list.Add((item.RowId, item.Name.ExtractText(), item.Icon));
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Gegenstandsliste nicht lesbar.");
        }

        list.Sort((a, b) => string.Compare(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase));
        itemsBySlot[slot] = list;
        return list;
    }

    public uint ItemIcon(byte slot, ulong itemId)
    {
        foreach (var item in ItemsFor(slot))
        {
            if (item.Id == itemId)
            {
                return item.Icon;
            }
        }

        return 0;
    }

    public string ItemName(byte slot, ulong itemId)
    {
        if (itemId == 0)
        {
            return string.Empty;
        }

        foreach (var item in ItemsFor(slot))
        {
            if (item.Id == itemId)
            {
                return item.Name;
            }
        }

        return "#" + itemId;
    }

    public List<(byte Id, string Name, uint Color)> Stains()
    {
        if (stains != null)
        {
            return stains;
        }

        stains = new List<(byte, string, uint)> { (0, "-", 0) };
        try
        {
            foreach (var stain in data.GetExcelSheet<Stain>())
            {
                var name = stain.Name.ExtractText();
                if (stain.RowId == 0 || stain.RowId > 255 || string.IsNullOrEmpty(name))
                {
                    continue;
                }

                stains.Add(((byte)stain.RowId, name, stain.Color));
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Farbstoffe nicht lesbar.");
        }

        return stains;
    }
}

public sealed record WardrobeConflict(WardrobeMod Mod, string OtherDirectory, string OtherName, int OtherPriority, List<string> SharedItems);
