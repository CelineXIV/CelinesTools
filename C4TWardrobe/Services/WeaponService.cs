using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed record WeaponItem(uint Id, string Name, ushort Icon, uint Category, byte DyeCount, bool HasOffPart, uint Level, ushort ModelSet, ushort ModelBody);

internal sealed class WeaponService : IDisposable
{
    public const byte WeaponSlot = 0xD8;

    private readonly Plugin plugin;
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Dictionary<uint, HashSet<uint>> categoryJobs = new();
    private Dictionary<uint, List<WeaponItem>>? weaponsByJob;
    private readonly List<WeaponItem> allWeapons = new();
    private readonly HashSet<string> weaponNames = new(StringComparer.OrdinalIgnoreCase);

    private static readonly uint[][] SharedCategories = { new uint[] { 6, 7, 8, 9 }, new uint[] { 10, 98 } };
    private HashSet<uint>? combatJobs;
    private long applyAt;
    private long nextCheck;
    private long graceUntil;
    private long itemsAt;
    private const string EmptyKey = "#";
    private string appliedModKey = string.Empty;
    private RuleWeapon? pendingWeapon;
    private (uint Job, ulong Item) failed;
    private (uint Job, ulong Item) retried;
    private int retries;
    private (uint Job, ulong Item) appliedWeapon;
    private long enforceUntil;

    public WeaponService(Plugin plugin, IDalamudPluginInterface pi, IFramework framework, IClientState clientState, IObjectTable objectTable, IDataManager data, IPluginLog log)
    {
        this.plugin = plugin;
        this.pi = pi;
        this.framework = framework;
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.data = data;
        this.log = log;
        clientState.Login += OnLogin;
        clientState.ClassJobChanged += OnJobChanged;
        clientState.TerritoryChanged += OnTerritoryChanged;
        framework.Update += OnUpdate;
        if (clientState.IsLoggedIn)
        {
            Request(4000);
        }
    }

    private Configuration Config => plugin.Configuration;

    public string? LastError { get; private set; }

    public uint CurrentJob => objectTable.LocalPlayer?.ClassJob.RowId ?? 0;

    public void Dispose()
    {
        clientState.Login -= OnLogin;
        clientState.ClassJobChanged -= OnJobChanged;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        framework.Update -= OnUpdate;
    }

    private void OnLogin()
    {
        appliedModKey = string.Empty;
        appliedWeapon = default;
        Request(4000);
    }

    private void OnJobChanged(uint job) => Request(1500);

    private void OnTerritoryChanged(uint territory)
    {
        failed = default;
        retries = 0;
        graceUntil = Math.Max(graceUntil, Environment.TickCount64 + 2500);
    }

    public void Request(int delay = 0)
    {
        failed = default;
        retries = 0;
        var at = Environment.TickCount64 + delay;
        applyAt = applyAt == 0 ? at : Math.Max(applyAt, at);
        graceUntil = Math.Max(graceUntil, applyAt);
    }

    public bool IsCombatJob(uint job)
    {
        if (combatJobs == null)
        {
            combatJobs = new HashSet<uint>();
            foreach (var row in data.GetExcelSheet<ClassJob>())
            {
                var category = row.ClassJobCategory.RowId;
                if (row.JobIndex > 0 && row.DohDolJobIndex < 0 && (category == 30 || category == 31))
                {
                    combatJobs.Add(row.RowId);
                }
            }
        }

        return combatJobs.Contains(job);
    }

    public uint JobIcon(uint job) => 62100 + job;

    private List<(uint Id, string Abbreviation, string Name, int Group)>? jobList;
    private readonly Dictionary<uint, string> categoryNames = new();

    public IReadOnlyList<(uint Id, string Abbreviation, string Name, int Group)> CombatJobs()
    {
        if (jobList != null)
        {
            return jobList;
        }

        var list = new List<(uint, string, string, int)>();
        foreach (var row in data.GetExcelSheet<ClassJob>())
        {
            if (!IsCombatJob(row.RowId))
            {
                continue;
            }

            var group = row.Role switch
            {
                1 => 0,
                4 => 1,
                2 => 2,
                _ => row.ClassJobCategory.RowId == 31 ? 4 : 3,
            };
            list.Add((row.RowId, row.Abbreviation.ExtractText(), System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(row.Name.ExtractText()), group));
        }

        jobList = list.OrderBy(j => j.Item4).ThenBy(j => j.Item3, StringComparer.CurrentCultureIgnoreCase).ToList();
        return jobList;
    }

    public string JobName(uint job) => CombatJobs().FirstOrDefault(j => j.Id == job).Name ?? JobAbbreviation(job);

    public string CategoryName(uint category)
    {
        if (!categoryNames.TryGetValue(category, out var name))
        {
            name = data.GetExcelSheet<ItemUICategory>().GetRowOrDefault(category)?.Name.ExtractText() ?? string.Empty;
            categoryNames[category] = name;
        }

        return name;
    }

    public string JobAbbreviation(uint job) => data.GetExcelSheet<ClassJob>().GetRowOrDefault(job)?.Abbreviation.ExtractText() ?? job.ToString();

    private HashSet<uint> JobsOf(uint category)
    {
        if (categoryJobs.TryGetValue(category, out var cached))
        {
            return cached;
        }

        var set = new HashSet<uint>();
        if (data.GetExcelSheet<ClassJobCategory>().GetRowOrDefault(category) is { } row)
        {
            foreach (var job in data.GetExcelSheet<ClassJob>())
            {
                if (IsCombatJob(job.RowId) && typeof(ClassJobCategory).GetProperty(job.Abbreviation.ExtractText())?.GetValue(row) is true)
                {
                    set.Add(job.RowId);
                }
            }
        }

        categoryJobs[category] = set;
        return set;
    }

    private static WeaponItem ToItem(Item item) => new(item.RowId, item.Name.ExtractText(), item.Icon, item.ItemUICategory.RowId, item.DyeCount, item.ModelSub != 0, item.LevelEquip, (ushort)(item.ModelMain & 0xFFFF), (ushort)((item.ModelMain >> 16) & 0xFFFF));

    private Dictionary<uint, List<WeaponItem>> WeaponsByJob()
    {
        if (weaponsByJob != null)
        {
            return weaponsByJob;
        }

        weaponsByJob = new Dictionary<uint, List<WeaponItem>>();
        try
        {
            foreach (var item in data.GetExcelSheet<Item>())
            {
                if (item.EquipSlotCategory.ValueNullable is not { MainHand: not 0 } || item.Name.IsEmpty)
                {
                    continue;
                }

                var entry = ToItem(item);
                allWeapons.Add(entry);
                weaponNames.Add(entry.Name);
                foreach (var job in JobsOf(item.ClassJobCategory.RowId))
                {
                    if (!weaponsByJob.TryGetValue(job, out var list))
                    {
                        weaponsByJob[job] = list = new List<WeaponItem>();
                    }

                    list.Add(entry);
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Waffenliste nicht lesbar.");
        }

        return weaponsByJob;
    }

    public List<WeaponItem> Candidates(uint job)
    {
        if (!WeaponsByJob().TryGetValue(job, out var list))
        {
            return new List<WeaponItem>();
        }

        var shared = SharedCategories.Where(g => list.Any(i => g.Contains(i.Category))).SelectMany(g => g).ToHashSet();
        return shared.Count == 0
            ? list
            : list.Concat(allWeapons.Where(i => shared.Contains(i.Category))).GroupBy(i => i.Id).Select(g => g.First()).ToList();
    }

    public List<WeaponItem> Search(uint job, string text, int max)
    {
        if (text.Trim().Length < 2)
        {
            return new List<WeaponItem>();
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var candidates = Candidates(job);

        return candidates.Where(i => words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(i => i.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(i => i.Level)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(max)
            .ToList();
    }

    public WeaponItem? Item(ulong id)
    {
        if (id is 0 or > uint.MaxValue - 1024 || data.GetExcelSheet<Item>().GetRowOrDefault((uint)id) is not { } item)
        {
            return null;
        }

        return ToItem(item);
    }

    private bool IsWeaponMod(string directory, string name)
    {
        WeaponsByJob();
        var count = plugin.Wardrobe.ChangedItemNames(directory, name).Count(weaponNames.Contains);
        return (count is > 0 and <= WardrobeService.BaseModItemLimit) || ModelsOf(directory).Count is > 0 and <= 40;
    }

    private static readonly System.Text.RegularExpressions.Regex WeaponPath = new(@"chara/weapon/w(\d{4})/obj/body/b(\d{4})/", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private readonly Dictionary<string, HashSet<(ushort Set, ushort Body)>> modModels = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<(ushort Set, ushort Body)> ModelsOf(string directory)
    {
        if (modModels.TryGetValue(directory, out var cached))
        {
            return cached;
        }

        var set = new HashSet<(ushort, ushort)>();
        try
        {
            if (plugin.Wardrobe.ModDirectory() is { } root && System.IO.Directory.Exists(System.IO.Path.Combine(root, directory)))
            {
                foreach (var file in System.IO.Directory.EnumerateFiles(System.IO.Path.Combine(root, directory), "*.json", System.IO.SearchOption.TopDirectoryOnly))
                {
                    var text = System.IO.File.ReadAllText(file).Replace('\\', '/');
                    foreach (System.Text.RegularExpressions.Match match in WeaponPath.Matches(text))
                    {
                        set.Add((ushort.Parse(match.Groups[1].Value), ushort.Parse(match.Groups[2].Value)));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Mod-Dateien nicht lesbar.");
        }

        modModels[directory] = set;
        return set;
    }

    private bool ModChanges(string directory, string name, WeaponItem item)
        => plugin.Wardrobe.ChangedItemNames(directory, name).Contains(item.Name) || ModelsOf(directory).Contains((item.ModelSet, item.ModelBody));

    public bool CanStore(OutfitRule rule, uint job) => IsCombatJob(job) && (rule.Jobs.Count == 0 || rule.Jobs.Contains(job));

    public RuleWeapon? Resolve(uint job, out OutfitRule? source)
    {
        source = null;
        if (job == 0 || !Config.OutfitAutomationEnabled)
        {
            return null;
        }

        RuleWeapon? result = null;
        foreach (var rule in OutfitAutomationService.ByPriority(Config.OutfitRules))
        {
            if (rule.Enabled && rule.Weapons.TryGetValue(job, out var weapon) && weapon.ItemId > 0
                && plugin.OutfitAutomation.Identity(rule) && plugin.OutfitAutomation.ConditionsMet(rule))
            {
                result = weapon;
                source = rule;
            }
        }

        return result;
    }

    public List<string> Conflicts(RuleWeapon weapon)
    {
        var result = new List<string>();
        var mods = weapon.Mods;
        if (!plugin.Wardrobe.PenumbraAvailable || mods.Count < 2)
        {
            return result;
        }

        for (var i = 0; i < mods.Count; i++)
        {
            var mine = plugin.Wardrobe.ChangedItemNames(mods[i].Directory, mods[i].Name);
            for (var j = i + 1; j < mods.Count; j++)
            {
                if (mine.Any(plugin.Wardrobe.ChangedItemNames(mods[j].Directory, mods[j].Name).Contains))
                {
                    result.Add($"{mods[i].Name} ↔ {mods[j].Name}");
                }
            }
        }

        return result;
    }

    public RuleWeapon? FromCurrent()
    {
        var snapshot = plugin.Wardrobe.Snapshot(true);
        if (snapshot.FirstOrDefault(s => s.Slot == 1) is not { ItemId: > 0 } main || Item(main.ItemId) is not { } item)
        {
            return null;
        }

        var weapon = new RuleWeapon { Category = item.Category, ItemId = main.ItemId, Stain1 = main.Stain1, Stain2 = main.Stain2 };
        var mods = main.Mods.Where(m => IsWeaponMod(m.Directory, m.Name)).ToList();
        if (!item.HasOffPart && snapshot.FirstOrDefault(s => s.Slot == 2) is { ItemId: > 0 } off && off.ItemId != main.ItemId)
        {
            weapon.OffItemId = off.ItemId;
            weapon.OffStain1 = off.Stain1;
            weapon.OffStain2 = off.Stain2;
            mods.AddRange(off.Mods.Where(m => IsWeaponMod(m.Directory, m.Name)));
        }

        foreach (var (directory, name, _) in mods.GroupBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
        {
            if (plugin.Wardrobe.CaptureCurrent(directory, name) is { } mod)
            {
                weapon.Mods.Add(mod);
            }
        }

        return weapon;
    }

    private readonly Queue<KeyValuePair<string, string>> modScan = new();
    private readonly List<(string Directory, string Name)> modScanResult = new();
    private string modScanItem = string.Empty;

    private readonly Queue<KeyValuePair<string, string>> jobScan = new();
    private readonly List<(string Directory, string Name, WeaponItem Item)> jobScanResult = new();
    private uint jobScanJob;
    private Dictionary<string, WeaponItem>? jobScanItems;

    public bool ScanningJobMods => jobScan.Count > 0;

    public int JobScanRemaining => jobScan.Count;

    public IReadOnlyList<(string Directory, string Name, WeaponItem Item)> ModsForJob(uint job)
    {
        if (jobScanJob != job || jobScanItems == null)
        {
            jobScanJob = job;
            jobScanResult.Clear();
            jobScan.Clear();
            jobScanItems = new Dictionary<string, WeaponItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Candidates(job))
            {
                jobScanItems.TryAdd(item.Name, item);
            }

            if (plugin.Wardrobe.PenumbraAvailable)
            {
                foreach (var entry in plugin.Wardrobe.GetModList().OrderBy(m => m.Value, StringComparer.OrdinalIgnoreCase))
                {
                    jobScan.Enqueue(entry);
                }
            }
        }

        var budget = Environment.TickCount64 + 4;
        while (jobScan.Count > 0 && Environment.TickCount64 <= budget)
        {
            var (directory, name) = jobScan.Dequeue();
            var changed = plugin.Wardrobe.ChangedItemNames(directory, name);
            if (!IsWeaponMod(directory, name))
            {
                continue;
            }

            WeaponItem? match = null;
            foreach (var itemName in changed)
            {
                if (jobScanItems.TryGetValue(itemName, out var item) && (match == null || item.Level < match.Level))
                {
                    match = item;
                }
            }

            if (match == null)
            {
                var models = ModelsOf(directory);
                foreach (var item in jobScanItems.Values)
                {
                    if (models.Contains((item.ModelSet, item.ModelBody)) && (match == null || item.Level < match.Level))
                    {
                        match = item;
                    }
                }
            }

            if (match != null)
            {
                jobScanResult.Add((directory, name, match));
            }
        }

        return jobScanResult;
    }

    public bool ScanningMods => modScan.Count > 0;

    public int ScanRemaining => modScan.Count;

    public IReadOnlyList<(string Directory, string Name)> ModsFor(WeaponItem item)
    {
        var itemName = item.Name;
        if (!string.Equals(modScanItem, itemName, StringComparison.Ordinal))
        {
            modScanItem = itemName;
            modScanResult.Clear();
            modScan.Clear();
            if (plugin.Wardrobe.PenumbraAvailable && itemName.Length > 0)
            {
                foreach (var entry in plugin.Wardrobe.GetModList().OrderBy(m => m.Value, StringComparer.OrdinalIgnoreCase))
                {
                    modScan.Enqueue(entry);
                }
            }
        }

        var budget = Environment.TickCount64 + 4;
        while (modScan.Count > 0 && Environment.TickCount64 <= budget)
        {
            var (directory, name) = modScan.Dequeue();
            if (ModChanges(directory, name, item) && IsWeaponMod(directory, name))
            {
                modScanResult.Add((directory, name));
            }
        }

        return modScanResult;
    }

    private (List<WardrobeMod> Enable, List<WardrobeMod> Disable, string Key) ModPlan(RuleWeapon? weapon)
    {
        var enable = weapon?.Mods ?? new List<WardrobeMod>();
        var enabledDirs = new HashSet<string>(enable.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        var disable = Config.OutfitAutomationEnabled
            ? Config.OutfitRules.Where(r => r.Enabled).SelectMany(r => r.Weapons.Values).SelectMany(w => w.Mods)
                .Where(m => !enabledDirs.Contains(m.Directory))
                .GroupBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList()
            : new List<WardrobeMod>();
        var key = string.Join("|", enable.Select(m => m.Directory + ":" + m.Priority + ":" + string.Join(",", m.Settings.Select(s => s.Key + "=" + string.Join("+", s.Value)))))
            + "#" + string.Join("|", disable.Select(m => m.Directory));
        return (enable, disable, key);
    }

    private bool ModsChanged(string key)
    {
        if (key == appliedModKey)
        {
            return false;
        }

        if (key == EmptyKey && !plugin.Wardrobe.LockedModsBySlot().Any(g => g.Slot == WeaponSlot))
        {
            appliedModKey = key;
            return false;
        }

        return true;
    }

    private void OnUpdate(IFramework fw)
    {
        var now = Environment.TickCount64;
        if (plugin.Profiles?.RestorePending == true)
        {
            return;
        }

        if (pendingWeapon != null && now >= itemsAt)
        {
            var weapon = pendingWeapon;
            pendingWeapon = null;
            SetItems(weapon);
        }

        if (applyAt != 0 && now >= applyAt)
        {
            applyAt = 0;
            Apply();
            return;
        }

        if (now < nextCheck)
        {
            return;
        }

        nextCheck = now + 2000;
        if (now < graceUntil || pendingWeapon != null || objectTable.LocalPlayer == null || plugin.OutfitAutomation.ManualActive)
        {
            return;
        }

        var job = CurrentJob;
        var desired = Resolve(job, out _);
        if (plugin.Wardrobe.PenumbraAvailable && ModsChanged(ModPlan(desired).Key))
        {
            Apply();
            return;
        }

        if (desired == null || failed == (job, desired.ItemId) || !plugin.Wardrobe.GlamourerAvailable)
        {
            return;
        }

        if (appliedWeapon != (job, desired.ItemId))
        {
            Apply();
            return;
        }

        if (now > enforceUntil)
        {
            return;
        }

        if (plugin.Wardrobe.CurrentState()?["Equipment"]?["MainHand"] is not JObject main || (ulong)(main["ItemId"]?.Value<long>() ?? 0) == desired.ItemId)
        {
            retries = 0;
            return;
        }

        if (retried != (job, desired.ItemId))
        {
            retried = (job, desired.ItemId);
            retries = 0;
        }

        if (++retries > 3)
        {
            failed = (job, desired.ItemId);
            return;
        }

        Apply();
    }

    public void Apply()
    {
        LastError = null;
        if (objectTable.LocalPlayer == null || plugin.OutfitAutomation.ManualActive)
        {
            return;
        }

        var weapon = Resolve(CurrentJob, out _);
        graceUntil = Environment.TickCount64 + 3500;
        var redrew = false;
        if (plugin.Wardrobe.PenumbraAvailable)
        {
            var (enable, disable, key) = ModPlan(weapon);
            if (ModsChanged(key))
            {
                appliedModKey = key;
                if (enable.Count == 0 && disable.Count == 0)
                {
                    plugin.Wardrobe.ClearSlotMods(WeaponSlot);
                }
                else
                {
                    LastError = plugin.Wardrobe.ApplySlotMods(WeaponSlot, enable, disable);
                }

                redrew = true;
            }
        }

        if (weapon == null || !plugin.Wardrobe.GlamourerAvailable)
        {
            return;
        }

        pendingWeapon = weapon;
        itemsAt = Environment.TickCount64 + (redrew ? 700 : 0);
    }

    private void SetItems(RuleWeapon weapon)
    {
        var job = CurrentJob;
        try
        {
            var setItem = new Glamourer.Api.IpcSubscribers.SetItem(pi);
            var flags = ApplyFlag.Once | ApplyFlag.Equipment;
            var ec = setItem.Invoke(0, ApiEquipSlot.MainHand, weapon.ItemId, new List<byte> { weapon.Stain1, weapon.Stain2 }, 0, flags);
            if (ec != GlamourerApiEc.Success)
            {
                failed = (job, weapon.ItemId);
                LastError = Loc.T("Automation.WeaponFailed", ec);
                log.Debug($"[C4T Wardrobe] Waffe: SetItem lieferte {ec}.");
                return;
            }

            if (Item(weapon.ItemId) is { HasOffPart: true })
            {
                setItem.Invoke(0, ApiEquipSlot.OffHand, weapon.ItemId, new List<byte> { weapon.Stain1, weapon.Stain2 }, 0, flags);
            }
            else if (weapon.OffItemId != 0)
            {
                setItem.Invoke(0, ApiEquipSlot.OffHand, weapon.OffItemId, new List<byte> { weapon.OffStain1, weapon.OffStain2 }, 0, flags);
            }

            graceUntil = Environment.TickCount64 + 2500;
            appliedWeapon = (job, weapon.ItemId);
            enforceUntil = Environment.TickCount64 + 6000;
        }
        catch (Exception ex)
        {
            failed = (job, weapon.ItemId);
            LastError = ex.Message;
            log.Debug(ex, "[C4T Wardrobe] Waffe nicht setzbar.");
        }
    }
}
