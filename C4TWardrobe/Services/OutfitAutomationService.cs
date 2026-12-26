using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal enum OutfitTrigger
{
    Login,
    JobChange,
    ZoneChange,
    Manual,
    Gpose,
    Condition,
    State,
}

internal enum ZoneKind
{
    City,
    Field,
    Housing,
    HousingIndoor,
    GoldSaucer,
    Duty,
    Pvp,
    Island,
}

internal sealed class OutfitAutomationService : IDisposable
{
    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IDataManager data;
    private readonly GlamourerIpcService glamourer;
    private readonly IPluginLog log;
    private OutfitTrigger? pending;
    private long pendingAt;
    private long pendingUntil;
    private long nextConditionCheck;
    private bool wasGposing;
    private long gposeAt;
    private readonly Dictionary<Guid, bool> conditionState = new();
    private List<(uint Id, string Name, uint Icon)>? weathers;

    public OutfitAutomationService(Plugin plugin, IFramework framework, IClientState clientState, IObjectTable objectTable, IDataManager data, GlamourerIpcService glamourer, IPluginLog log)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.data = data;
        this.glamourer = glamourer;
        this.log = log;
        if (!plugin.Configuration.HousingSplit)
        {
            plugin.Configuration.HousingSplit = true;
            foreach (var rule in plugin.Configuration.OutfitRules)
            {
                rule.ZoneKinds = rule.ZoneKinds.Select(k => k >= 3 ? k + 1 : k).ToList();
                if (rule.ZoneKinds.Contains(2))
                {
                    rule.ZoneKinds.Add(3);
                }
            }

            plugin.SaveConfiguration();
        }

        if (!plugin.Configuration.RulePrioritiesSet)
        {
            plugin.Configuration.RulePrioritiesSet = true;
            for (var i = 0; i < plugin.Configuration.OutfitRules.Count; i++)
            {
                plugin.Configuration.OutfitRules[i].Priority = i + 1;
            }

            plugin.SaveConfiguration();
        }

        clientState.Login += OnLogin;
        clientState.ClassJobChanged += OnJobChanged;
        clientState.TerritoryChanged += OnTerritoryChanged;
        framework.Update += OnUpdate;
    }

    public string LastAction { get; private set; } = string.Empty;

    public bool ManualActive { get; private set; }

    private OutfitRule? winner;
    private long winnerAt;
    private string? stateWinner;

    private static string? StateKey(OutfitRule? rule) => rule == null ? null : rule.Id + "|" + rule.Appearance + "|" + string.Join(",", rule.Designs);
    private bool stateKnown;
    private List<OutfitRule> triggered = new();
    private long triggeredAt;

    public OutfitRule? StateWinner() => ByPriority(plugin.Configuration.OutfitRules.Where(r => r.Always && HasLook(r) && IsActive(r))).LastOrDefault();

    public void Reevaluate(bool userAction = true)
    {
        if (userAction)
        {
            ManualActive = false;
        }

        nextConditionCheck = Environment.TickCount64 + 700;
        winnerAt = 0;
    }

    public void MarkManual()
    {
        if (plugin.Configuration.ManualOverride && plugin.Configuration.OutfitAutomationEnabled)
        {
            ManualActive = true;
        }
    }

    public void ClearManual() => ManualActive = false;

    public static IEnumerable<OutfitRule> ByPriority(IEnumerable<OutfitRule> rules) => rules.OrderBy(r => r.Priority);

    public bool IsActive(OutfitRule rule) => rule.Enabled && HasTarget(rule) && Identity(rule) && ConditionsMet(rule);

    private static bool HasLook(OutfitRule rule) => rule.Designs.Count > 0 || rule.Appearance != null;

    public OutfitRule? Winner()
    {
        var now = Environment.TickCount64;
        if (now - winnerAt < 1000)
        {
            return winner;
        }

        winnerAt = now;
        var active = plugin.Configuration.OutfitAutomationEnabled && objectTable.LocalPlayer != null
            ? ByPriority(plugin.Configuration.OutfitRules.Where(r => r.Always && HasLook(r) && IsActive(r))).ToList()
            : new List<OutfitRule>();
        winner = active.Count >= 2 ? active[^1] : null;
        return winner;
    }

    public int NextPriority() => plugin.Configuration.OutfitRules.Count == 0 ? 1 : plugin.Configuration.OutfitRules.Max(r => r.Priority) + 1;

    public void Dispose()
    {
        clientState.Login -= OnLogin;
        clientState.ClassJobChanged -= OnJobChanged;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        framework.Update -= OnUpdate;
    }

    public (string Name, uint World)? CurrentCharacter()
    {
        var me = objectTable.LocalPlayer;
        return me == null ? null : (me.Name.TextValue, me.HomeWorld.RowId);
    }

    public string RaceName(uint race, int gender)
    {
        var row = data.GetExcelSheet<Race>().GetRowOrDefault(race);
        return row == null ? race.ToString() : (gender == 1 ? row.Value.Feminine : row.Value.Masculine).ExtractText();
    }

    public string TribeName(uint tribe, int gender)
    {
        var row = data.GetExcelSheet<Tribe>().GetRowOrDefault(tribe);
        return row == null ? tribe.ToString() : (gender == 1 ? row.Value.Feminine : row.Value.Masculine).ExtractText();
    }

    public string WorldName(uint world) => world == 0 ? string.Empty : data.GetExcelSheet<World>().GetRowOrDefault(world)?.Name.ExtractText() ?? world.ToString();

    public List<(uint Id, string Abbreviation, string Name, int Kind)> Jobs()
    {
        var result = new List<(uint, string, string, int)>();
        foreach (var job in data.GetExcelSheet<ClassJob>())
        {
            var abbreviation = job.Abbreviation.ExtractText();
            if (job.RowId == 0 || abbreviation.Length == 0 || (job.JobIndex == 0 && job.DohDolJobIndex < 0))
            {
                continue;
            }

            var kind = job.DohDolJobIndex < 0 ? 0 : job.RowId <= 15 ? 1 : 2;
            result.Add((job.RowId, abbreviation, System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(job.Name.ExtractText()), kind));
        }

        return result.OrderBy(j => j.Item4).ThenBy(j => j.Item2).ToList();
    }

    private void OnLogin() => Queue(OutfitTrigger.Login, 3500);

    private void OnJobChanged(uint classJobId) => Queue(OutfitTrigger.JobChange, 1500);

    private void OnTerritoryChanged(uint territory)
    {
        nextConditionCheck = Environment.TickCount64 + 2500;
        if (pending != OutfitTrigger.Login)
        {
            Queue(OutfitTrigger.ZoneChange, 2500);
        }
    }

    private void Queue(OutfitTrigger trigger, int delay)
    {
        if (!plugin.Configuration.OutfitAutomationEnabled)
        {
            return;
        }

        if (pending == OutfitTrigger.Login && trigger != OutfitTrigger.Login)
        {
            return;
        }

        pending = trigger;
        pendingAt = Environment.TickCount64 + delay;
        pendingUntil = Environment.TickCount64 + 30000;
    }

    private void OnUpdate(IFramework fw)
    {
        if (plugin.Profiles?.RestorePending == true)
        {
            return;
        }

        CheckConditions();
        if (pending is not { } trigger || Environment.TickCount64 < pendingAt)
        {
            return;
        }

        if (objectTable.LocalPlayer == null)
        {
            if (Environment.TickCount64 > pendingUntil)
            {
                pending = null;
            }

            return;
        }

        pending = null;
        Run(trigger);
    }

    public static int EorzeaHour() => (int)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 144 / 7 / 3600000 % 24);

    public unsafe uint CurrentWeather()
    {
        try
        {
            var manager = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
            return manager == null ? 0u : (uint)manager->GetCurrentWeather();
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public ZoneKind CurrentZoneKind()
    {
        var row = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(clientState.TerritoryType);
        if (row is not { } territory)
        {
            return ZoneKind.Field;
        }

        var use = territory.TerritoryIntendedUse.RowId;
        if (use == 13)
        {
            return ZoneKind.Housing;
        }

        if (use == 14)
        {
            return ZoneKind.HousingIndoor;
        }

        if (use is 20 or 23 or 25 or 35 or 44)
        {
            return ZoneKind.GoldSaucer;
        }

        if (use == 49)
        {
            return ZoneKind.Island;
        }

        if (territory.IsPvpZone)
        {
            return ZoneKind.Pvp;
        }

        if (territory.ContentFinderCondition.RowId != 0)
        {
            return ZoneKind.Duty;
        }

        return use is 0 or 2 ? ZoneKind.City : ZoneKind.Field;
    }

    public List<(uint Id, string Name, uint Icon)> Weathers()
    {
        if (weathers != null)
        {
            return weathers;
        }

        var result = new List<(uint, string, uint)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in data.GetExcelSheet<Weather>())
        {
            var name = row.Name.ExtractText();
            if (row.RowId == 0 || name.Length == 0 || row.Icon <= 0 || !seen.Add(name))
            {
                continue;
            }

            result.Add((row.RowId, name, (uint)row.Icon));
        }

        weathers = result.OrderBy(w => w.Item2, StringComparer.OrdinalIgnoreCase).ToList();
        return weathers;
    }

    public string WeatherName(uint id) => data.GetExcelSheet<Weather>().GetRowOrDefault(id)?.Name.ExtractText() ?? id.ToString();

    private HashSet<uint> SameNamedWeathers(IEnumerable<uint> ids)
    {
        var names = ids.Select(WeatherName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new HashSet<uint>(ids);
        foreach (var row in data.GetExcelSheet<Weather>())
        {
            if (names.Contains(row.Name.ExtractText()))
            {
                result.Add(row.RowId);
            }
        }

        return result;
    }

    public static bool HourInRange(int hour, int from, int to) => from == to || (from < to ? hour >= from && hour < to : hour >= from || hour < to);

    public static bool HasCondition(OutfitRule rule) => rule.UseTime || rule.Weathers.Count > 0 || rule.InBed;

    public bool LyingInBed() => plugin.Emotes.CurrentPose() is { Position: EmotePosition.Lying };

    public bool ConditionsMet(OutfitRule rule)
    {
        if (rule.UseTime && !HourInRange(EorzeaHour(), rule.FromHour, rule.ToHour))
        {
            return false;
        }

        if (rule.Weathers.Count > 0 && !SameNamedWeathers(rule.Weathers).Contains(CurrentWeather()))
        {
            return false;
        }

        if (rule.InBed && !LyingInBed())
        {
            return false;
        }

        if (rule.ZoneKinds.Count == 0)
        {
            return true;
        }

        var kind = CurrentZoneKind();
        if (!rule.ZoneKinds.Contains((int)kind))
        {
            return false;
        }

        return kind != ZoneKind.HousingIndoor || HouseMatches(rule);
    }

    public const int HouseAny = 0;
    public const int HouseOwn = 1;
    public const int HouseSaved = 2;
    public const int HouseForeign = 3;

    public bool HouseMatches(OutfitRule rule)
    {
        if (rule.HouseScope == HouseAny)
        {
            return true;
        }

        if (CurrentHouse() is not { } house)
        {
            return false;
        }

        return rule.HouseScope switch
        {
            HouseOwn => IsOwnHouse(house),
            HouseSaved => rule.Houses.Any(h => SameHouse(h.Id, house.Id)),
            HouseForeign => !IsOwnHouse(house),
            _ => true,
        };
    }

    public unsafe FFXIVClientStructs.FFXIV.Client.Game.HouseId? CurrentHouse()
    {
        try
        {
            var manager = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
            if (manager == null || !manager->IsInside())
            {
                return null;
            }

            var id = manager->GetCurrentIndoorHouseId();
            return Valid(id) ? id : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool Valid(FFXIVClientStructs.FFXIV.Client.Game.HouseId id) => id.Id != 0 && id.Id != ulong.MaxValue && id.TerritoryTypeId != 0;

    private static readonly (FFXIVClientStructs.FFXIV.Client.Game.EstateType Type, int Index)[] OwnedTypes =
    {
        (FFXIVClientStructs.FFXIV.Client.Game.EstateType.PersonalEstate, 0),
        (FFXIVClientStructs.FFXIV.Client.Game.EstateType.FreeCompanyEstate, 0),
        (FFXIVClientStructs.FFXIV.Client.Game.EstateType.PersonalChambers, 0),
        (FFXIVClientStructs.FFXIV.Client.Game.EstateType.ApartmentRoom, 0),
        (FFXIVClientStructs.FFXIV.Client.Game.EstateType.SharedEstate, 0),
        (FFXIVClientStructs.FFXIV.Client.Game.EstateType.SharedEstate, 1),
    };

    public bool IsOwnHouse(FFXIVClientStructs.FFXIV.Client.Game.HouseId house)
    {
        foreach (var (type, index) in OwnedTypes)
        {
            try
            {
                var owned = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.GetOwnedHouseId(type, index);
                if (Valid(owned) && SameHouse(owned.Id, house.Id))
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }
        }

        return false;
    }

    public static bool SameHouse(ulong a, ulong b)
    {
        var x = new FFXIVClientStructs.FFXIV.Client.Game.HouseId { Id = a };
        var y = new FFXIVClientStructs.FFXIV.Client.Game.HouseId { Id = b };
        if (x.WorldId != y.WorldId || x.TerritoryTypeId != y.TerritoryTypeId || x.WardIndex != y.WardIndex || x.IsApartment != y.IsApartment)
        {
            return false;
        }

        return x.IsApartment ? x.ApartmentDivision == y.ApartmentDivision && x.RoomNumber == y.RoomNumber : x.PlotIndex == y.PlotIndex;
    }

    public string HouseName(ulong id)
    {
        var house = new FFXIVClientStructs.FFXIV.Client.Game.HouseId { Id = id };
        var district = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(house.TerritoryTypeId)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "?";
        var world = data.GetExcelSheet<World>().GetRowOrDefault(house.WorldId)?.Name.ExtractText() ?? string.Empty;
        var place = house.IsApartment
            ? Loc.T("Automation.HouseApartment", house.WardIndex + 1, house.RoomNumber)
            : Loc.T("Automation.HousePlot", house.WardIndex + 1, house.PlotIndex + 1);
        return district + " · " + place + (world.Length > 0 ? " · " + world : string.Empty);
    }

    private void CheckConditions()
    {
        var now = Environment.TickCount64;
        var config = plugin.Configuration;
        if (!config.OutfitAutomationEnabled || objectTable.LocalPlayer == null)
        {
            wasGposing = false;
            conditionState.Clear();
            return;
        }

        var gposing = clientState.IsGPosing;
        if (gposing && !wasGposing)
        {
            gposeAt = now + 600;
        }

        wasGposing = gposing;
        if (gposeAt != 0 && now >= gposeAt)
        {
            gposeAt = 0;
            if (gposing)
            {
                Run(OutfitTrigger.Gpose);
            }
        }

        if (now < nextConditionCheck || pending != null)
        {
            return;
        }

        nextConditionCheck = now + 2000;
        foreach (var rule in config.OutfitRules)
        {
            if (rule.Always || !HasCondition(rule))
            {
                conditionState.Remove(rule.Id);
                continue;
            }

            var met = rule.Enabled && HasTarget(rule) && Identity(rule) && ConditionsMet(rule);
            var known = conditionState.TryGetValue(rule.Id, out var before);
            conditionState[rule.Id] = met;
            if (known && met && !before)
            {
                Run(OutfitTrigger.Condition, rule);
            }
        }

        var state = StateWinner();
        if (!stateKnown)
        {
            stateKnown = true;
            stateWinner = StateKey(state);
        }
        else if (StateKey(state) != stateWinner)
        {
            stateWinner = StateKey(state);
            if (state != null)
            {
                Run(OutfitTrigger.State, state);
            }
        }
    }

    public bool Identity(OutfitRule rule)
    {
        var me = objectTable.LocalPlayer;
        if (me == null)
        {
            return false;
        }

        if (rule.CharacterName.Length > 0 && (!string.Equals(rule.CharacterName, me.Name.TextValue, StringComparison.OrdinalIgnoreCase) || (rule.CharacterWorld != 0 && rule.CharacterWorld != me.HomeWorld.RowId)))
        {
            return false;
        }

        return rule.Jobs.Count == 0 || rule.Jobs.Contains(me.ClassJob.RowId);
    }

    public static bool HasTarget(OutfitRule rule) => rule.Designs.Count > 0 || rule.Appearance != null || rule.Weapons.Count > 0;

    public bool Matches(OutfitRule rule, OutfitTrigger trigger)
    {
        if (!rule.Enabled || !HasTarget(rule))
        {
            return false;
        }

        var triggered = rule.Always ? trigger is OutfitTrigger.Login or OutfitTrigger.JobChange or OutfitTrigger.Manual : trigger switch
        {
            OutfitTrigger.Login => rule.OnLogin,
            OutfitTrigger.JobChange => rule.OnJobChange,
            OutfitTrigger.ZoneChange => rule.OnZoneChange,
            OutfitTrigger.Gpose => rule.OnGpose,
            OutfitTrigger.Condition => false,
            _ => true,
        };

        if (!triggered || !ConditionsMet(rule))
        {
            return false;
        }

        var me = objectTable.LocalPlayer;
        if (me == null)
        {
            return false;
        }

        if (rule.CharacterName.Length > 0 && (!string.Equals(rule.CharacterName, me.Name.TextValue, StringComparison.OrdinalIgnoreCase) || (rule.CharacterWorld != 0 && rule.CharacterWorld != me.HomeWorld.RowId)))
        {
            return false;
        }

        return rule.Jobs.Count == 0 || rule.Jobs.Contains(me.ClassJob.RowId);
    }

    public void Run(OutfitTrigger trigger, OutfitRule? only = null)
    {
        winnerAt = 0;
        if (trigger is OutfitTrigger.Login or OutfitTrigger.JobChange or OutfitTrigger.Manual)
        {
            ManualActive = false;
        }
        else if (ManualActive && trigger is OutfitTrigger.ZoneChange or OutfitTrigger.Condition or OutfitTrigger.State)
        {
            return;
        }

        if (only == null && trigger is OutfitTrigger.Login or OutfitTrigger.JobChange or OutfitTrigger.Manual)
        {
            stateKnown = true;
            stateWinner = StateKey(StateWinner());
        }

        if (only != null && trigger == OutfitTrigger.Condition && HasLook(only)
            && plugin.Configuration.OutfitRules.Any(r => r != only && HasLook(r) && Outranks(r, only) && IsActive(r)))
        {
            return;
        }

        if (only != null && trigger == OutfitTrigger.State && Environment.TickCount64 - triggeredAt < 10000 && triggered.Any(r => r != only && r.Enabled && HasLook(r) && Outranks(r, only) && IsActive(r)))
        {
            return;
        }

        var rules = only != null ? new List<OutfitRule> { only } : ByPriority(plugin.Configuration.OutfitRules.Where(r => Matches(r, trigger))).ToList();
        if (only == null)
        {
            var top = rules.LastOrDefault(r => r.Always && HasLook(r));
            rules = rules.Where(r => !r.Always || !HasLook(r) || r == top).ToList();
        }

        if (rules.Count == 0)
        {
            return;
        }

        var me = objectTable.LocalPlayer;
        if (me == null)
        {
            return;
        }

        if (trigger != OutfitTrigger.State)
        {
            triggered = rules.Where(r => !r.Always && HasLook(r)).ToList();
            triggeredAt = Environment.TickCount64;
        }

        var applied = new List<string>();
        var look = rules.Select(r => r.Appearance).LastOrDefault(a => a != null) is { } lookId ? plugin.Configuration.Profiles.Find(p => p.Id == lookId) : null;
        if (look != null)
        {
            plugin.Profiles.Wear(look);
            applied.Add(look.Name);
            if (trigger == OutfitTrigger.Gpose && look.BaseLook is { } lookDesign && objectTable[201] is { } gposeLook)
            {
                glamourer.Apply(lookDesign, gposeLook, ApplyFlag.Once | ApplyFlag.Customization);
            }
        }

        var mods = new List<WardrobeMod>();
        var disabled = new List<WardrobeMod>();
        var known = glamourer.GetDesignList();
        Guid? last = null;
        foreach (var guid in rules.SelectMany(r => r.Designs))
        {
            var result = glamourer.Apply(guid, me, ApplyFlagEx.DesignDefault);
            if (trigger == OutfitTrigger.Gpose && objectTable[201] is { } gposeActor)
            {
                glamourer.Apply(guid, gposeActor, ApplyFlagEx.DesignDefault);
            }

            var name = known != null && known.TryGetValue(guid, out var info) ? info.DisplayName : guid.ToString()[..8];
            if (result != GlamourerApiEc.Success)
            {
                log.Warning($"[C4T Wardrobe] Outfit-Automatik: {name} konnte nicht angewendet werden ({result}).");
                continue;
            }

            applied.Add(name);
            last = guid;
            var (designMods, designOff) = plugin.Designs.LoadModStates(guid);
            foreach (var mod in designMods)
            {
                mods.RemoveAll(m => string.Equals(m.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));
                disabled.RemoveAll(m => string.Equals(m.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));
                mods.Add(mod);
            }

            foreach (var off in designOff)
            {
                mods.RemoveAll(m => string.Equals(m.Directory, off.Directory, StringComparison.OrdinalIgnoreCase));
                disabled.RemoveAll(m => string.Equals(m.Directory, off.Directory, StringComparison.OrdinalIgnoreCase));
                disabled.Add(off);
            }
        }

        if (last != null && plugin.Wardrobe.PenumbraAvailable)
        {
            plugin.Wardrobe.ApplyOutfitMods(mods, disabled);
        }

        if (last is { } worn)
        {
            var recent = plugin.Configuration.GlamourerRecent;
            recent.Remove(worn);
            recent.Insert(0, worn);
            if (recent.Count > Windows.GlamourerPreviewWindow.MaxRecent)
            {
                recent.RemoveRange(Windows.GlamourerPreviewWindow.MaxRecent, recent.Count - Windows.GlamourerPreviewWindow.MaxRecent);
            }

            plugin.SaveConfiguration();
        }

        plugin.Weapons.Request(look != null ? 1200 : 900);

        LastAction = $"{DateTime.Now:HH:mm} · {Loc.T("Automation.Trigger." + trigger)} → {string.Join(", ", applied)}";
    }

    private bool Outranks(OutfitRule a, OutfitRule b)
    {
        var list = plugin.Configuration.OutfitRules;
        return a.Priority > b.Priority || (a.Priority == b.Priority && list.IndexOf(a) > list.IndexOf(b));
    }

    public int ImportFromGlamourer()
    {
        var path = plugin.GlamourerConfig.AutomationFilePath;
        if (!File.Exists(path))
        {
            return 0;
        }

        var root = JObject.Parse(File.ReadAllText(path));
        if (root["Data"] is not JArray sets)
        {
            return 0;
        }

        var categories = data.GetExcelSheet<ClassJobCategory>();
        var jobs = Jobs();
        var count = 0;
        var added = new List<OutfitRule>();
        foreach (var set in sets.OfType<JObject>())
        {
            if ((bool?)set["Enabled"] == false || set["Designs"] is not JArray designs)
            {
                continue;
            }

            var identifiers = new List<JObject>();
            if (set["Identifier"] is JObject primary)
            {
                identifiers.Add(primary);
            }

            if (set["SecondaryIdentifiers"] is JArray secondary)
            {
                identifiers.AddRange(secondary.OfType<JObject>());
            }

            var characters = identifiers
                .Where(i => string.Equals((string?)i["Type"], "Player", StringComparison.OrdinalIgnoreCase))
                .Select(i => ((string?)i["PlayerName"] ?? string.Empty, (uint?)i["HomeWorld"] ?? 0))
                .Select(c => (c.Item1, c.Item2 == 65535 ? 0u : c.Item2))
                .Distinct()
                .ToList();
            if (characters.Count == 0)
            {
                characters.Add((string.Empty, 0u));
            }

            var byGroup = new Dictionary<uint, List<Guid>>();
            foreach (var entry in designs.OfType<JObject>())
            {
                if (!Guid.TryParse((string?)entry["Design"], out var guid))
                {
                    continue;
                }

                var group = (uint?)entry["Conditions"]?["JobGroup"] ?? 1;
                if (!byGroup.TryGetValue(group, out var list))
                {
                    byGroup[group] = list = new List<Guid>();
                }

                list.Add(guid);
            }

            foreach (var (name, world) in characters)
            {
                foreach (var (group, guids) in byGroup)
                {
                    var rule = new OutfitRule
                    {
                        Name = ((string?)set["Name"] ?? "Glamourer") + (group > 1 ? " · " + (categories.GetRowOrDefault(group)?.Name.ExtractText() ?? group.ToString()) : string.Empty),
                        CharacterName = name,
                        CharacterWorld = world,
                        OnLogin = true,
                        OnJobChange = true,
                        OnZoneChange = false,
                        Always = true,
                        Designs = guids,
                    };

                    if (group > 1 && categories.GetRowOrDefault(group) is { } category)
                    {
                        foreach (var job in jobs)
                        {
                            var property = typeof(ClassJobCategory).GetProperty(job.Abbreviation);
                            if (property?.GetValue(category) is true)
                            {
                                rule.Jobs.Add(job.Id);
                            }
                        }
                    }

                    added.Add(rule);
                    count++;
                }
            }
        }

        var top = NextPriority();
        for (var i = 0; i < added.Count; i++)
        {
            added[i].Priority = top + added.Count - 1 - i;
            plugin.Configuration.OutfitRules.Add(added[i]);
        }

        plugin.SaveConfiguration();
        return count;
    }
}
