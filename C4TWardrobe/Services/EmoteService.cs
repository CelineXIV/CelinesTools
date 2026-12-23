using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal enum EmoteKind
{
    Dance = 0,
    Idle = 1,
    Emote = 2,
    Nsfw = 3,
    Other = 4,
    Pack = 5,
    Action = 6,
}

internal sealed record EmoteInfo(string Key, string Name, string? Command, uint Icon, EmoteKind Kind, string? Group = null);

internal sealed record EmoteTarget(EmoteInfo Emote, string? Group, string? Option, string? Path = null, string? Races = null);

internal sealed record EmoteMod(string Directory, string Name, List<EmoteTarget> Targets, EmoteKind Kind)
{
    public IEnumerable<EmoteInfo> Emotes => Targets.Select(t => t.Emote).DistinctBy(e => e.Key);
}

internal enum EmotePosition
{
    Standing = 0,
    Sitting = 1,
    Ground = 2,
    Lying = 3,
    Dance = 4,
    Emote = 5,
}

internal sealed record PackEntry(string Id, string Title, string Section, string? Group, string? Option, List<EmoteTarget> Targets, bool IsList)
{
    public IEnumerable<EmoteInfo> Emotes => Targets.Select(t => t.Emote).DistinctBy(e => e.Key);
}

internal sealed unsafe class EmoteService : IDisposable
{
    private static readonly Regex SectionList = new(@"\s*animation\s*list.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SectionRange = new(@"\s*\d+\s*-\s*\d+.*$", RegexOptions.Compiled);
    private static readonly Regex LeadingNumber = new(@"^\s*(\d+)", RegexOptions.Compiled);
    private readonly Dictionary<string, List<PackEntry>> packEntries = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex RacePath = new(@"chara/human/(c\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, string> RaceNames = new()
    {
        ["c0101"] = "Hyur ♂", ["c0201"] = "Hyur ♀", ["c0301"] = "Hyur Highlander ♂", ["c0401"] = "Hyur Highlander ♀",
        ["c0501"] = "Elezen ♂", ["c0601"] = "Elezen ♀", ["c0701"] = "Miqo'te ♂", ["c0801"] = "Miqo'te ♀",
        ["c0901"] = "Roegadyn ♂", ["c1001"] = "Roegadyn ♀", ["c1101"] = "Lalafell ♂", ["c1201"] = "Lalafell ♀",
        ["c1301"] = "Au Ra ♂", ["c1401"] = "Au Ra ♀", ["c1501"] = "Hrothgar ♂", ["c1601"] = "Hrothgar ♀",
        ["c1701"] = "Viera ♂", ["c1801"] = "Viera ♀",
    };

    public static string RaceName(string code) => RaceNames.TryGetValue(code, out var name) ? name : code;

    private string? cachedRace;
    private long cachedRaceAt;

    public string? PlayerRace()
    {
        var now = Environment.TickCount64;
        if (now - cachedRaceAt < 2000)
        {
            return cachedRace;
        }

        cachedRaceAt = now;
        cachedRace = null;
        if (plugin.ObjectTable.LocalPlayer is not { } me || me.Customize.Length < 5)
        {
            return null;
        }

        int race = me.Customize[0];
        int female = me.Customize[1] == 1 ? 1 : 0;
        int tribe = me.Customize[4];
        var code = race switch
        {
            1 => tribe == 2 ? 3 : 1,
            2 => 5,
            3 => 11,
            4 => 7,
            5 => 9,
            6 => 13,
            7 => 15,
            8 => 17,
            _ => 0,
        };
        cachedRace = code == 0 ? null : "c" + (code + female).ToString("00") + "01";
        return cachedRace;
    }

    public static bool ForRace(EmoteTarget target, string? race) => race == null || target.Races == null || target.Races.Split(',').Contains(race);

    public List<EmoteTarget> PlayerTargets(IEnumerable<EmoteTarget> targets)
    {
        var race = PlayerRace();
        var list = targets.ToList();
        var mine = list.Where(t => ForRace(t, race)).ToList();
        return mine.Count > 0 ? mine : list;
    }

    private string? PathFor(EmoteTarget target)
    {
        var race = PlayerRace();
        if (target.Path == null || race == null || target.Races == null || !target.Races.Split(',').Contains(race))
        {
            return target.Path;
        }

        return RacePath.Replace(target.Path, "chara/human/" + race + "/");
    }

    private void EnsureFocus(EmoteMod mod, WardrobeMod settings, string emoteKey)
    {
        var focused = PlayerTargets(mod.Targets.Where(t => t.Emote.Key == emoteKey));
        if (focused.Count == 0 || !focused.All(t => t.Option != null)
            || focused.Any(t => t.Group != null && settings.Settings.TryGetValue(t.Group, out var on) && on.Contains(t.Option!)))
        {
            return;
        }

        settings.Settings[focused[0].Group!] = new List<string> { focused[0].Option! };
    }

    public static EmotePosition PositionOf(EmoteInfo emote)
    {
        if (emote.Key.StartsWith("idle-s_pose", StringComparison.Ordinal))
        {
            return EmotePosition.Sitting;
        }

        if (emote.Key.StartsWith("idle-j_pose", StringComparison.Ordinal))
        {
            return EmotePosition.Ground;
        }

        if (emote.Key.StartsWith("idle-l_pose", StringComparison.Ordinal))
        {
            return EmotePosition.Lying;
        }

        if (emote.Kind == EmoteKind.Idle)
        {
            return EmotePosition.Standing;
        }

        return emote.Kind == EmoteKind.Dance ? EmotePosition.Dance : EmotePosition.Emote;
    }

    private static string SectionOf(string group)
    {
        var name = SectionList.Replace(group, string.Empty);
        if (name == group)
        {
            name = SectionRange.Replace(group, string.Empty);
        }

        name = name.Trim(' ', '*', '-', '·');
        return name.Length == 0 ? group : name;
    }

    private static (int Number, string Title) SortKey(PackEntry entry)
    {
        var match = LeadingNumber.Match(entry.Title);
        return (match.Success && int.TryParse(match.Groups[1].Value, out var number) ? number : int.MaxValue, entry.Title);
    }

    public List<PackEntry> PackEntries(EmoteMod mod)
    {
        if (packEntries.TryGetValue(mod.Directory, out var cached))
        {
            return cached;
        }

        var groups = plugin.Wardrobe.AvailableSettings(mod.Directory, mod.Name);
        var result = new List<PackEntry>();
        var baseTargets = mod.Targets.Where(t => t.Group == null || t.Option == null).ToList();
        if (baseTargets.Count > 0)
        {
            result.Add(new PackEntry("base", Loc.T("Emotes.Pack.Base"), Loc.T("Emotes.Pack.SectionBase"), null, null, baseTargets, false));
        }

        foreach (var group in mod.Targets.Where(t => t.Group != null && t.Option != null).GroupBy(t => t.Group!))
        {
            var byOption = group.GroupBy(t => t.Option!).ToList();
            var single = groups != null && groups.TryGetValue(group.Key, out var info) && info.Type == 0;
            if (single && byOption.Count >= 3)
            {
                var section = SectionOf(group.Key);
                foreach (var option in byOption)
                {
                    result.Add(new PackEntry(group.Key + "|" + option.Key, option.Key, section, group.Key, option.Key, option.ToList(), true));
                }
            }
            else
            {
                result.Add(new PackEntry(group.Key, group.Key, Loc.T("Emotes.Pack.SectionSingle"), group.Key, null, group.ToList(), false));
            }
        }

        result = result.OrderBy(e => SortKey(e).Number).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups != null)
        {
            packEntries[mod.Directory] = result;
        }

        return result;
    }

    public WardrobeMod EntryOn(EmoteMod mod, WardrobeMod state, PackEntry entry)
    {
        if (entry.Group == null)
        {
            return Copy(state, mod);
        }

        var groups = plugin.Wardrobe.AvailableSettings(mod.Directory, mod.Name);
        var mine = PlayerTargets(entry.Targets);
        var result = mine.Any(t => OptionOn(state, t)) ? Copy(state, mod) : WithOption(mod, state, mine[0], true, groups);
        var keys = entry.Targets.Select(t => t.Emote.Key).ToHashSet();
        var own = entry.Targets.Where(t => OptionOn(result, t)).Select(t => (t.Group, t.Option)).ToHashSet();
        foreach (var rival in mod.Targets.Where(t => t.Group != null && t.Option != null && keys.Contains(t.Emote.Key) && !own.Contains((t.Group, t.Option))).DistinctBy(t => (t.Group, t.Option)).ToList())
        {
            if (OptionOn(result, rival))
            {
                result = WithOption(mod, result, rival, false, groups);
            }
        }

        return result;
    }

    public WardrobeMod EntryOff(EmoteMod mod, WardrobeMod state, PackEntry entry)
    {
        var result = Copy(state, mod);
        foreach (var target in entry.Targets.Where(t => t.Option != null).DistinctBy(t => t.Option))
        {
            result = WithOption(mod, result, target, false);
        }

        return result;
    }

    public const byte EmoteSlot = 0xD0;

    private static readonly Regex AnimationPath = new(@"bt_common/(?<key>(emote|emote_sp|resident)/[^/]+?)\.pap$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TimelinePath = new(@"^chara/action/(?<key>(emote|emote_sp|facial/pose)/[^/]+?)\.tmb$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EmoteSpVfx = new(@"^vfx/emote_sp/.*?emosp(?<n>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TeleportVfx = new(@"^vfx/common/eff/[^/]*(tlep|dejo|djcas)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly EmoteInfo TeleportInfo = new("act-teleport", "Teleport", null, 111, EmoteKind.Action);
    private static readonly Regex IdlePose = new(@"^emote/(?<kind>pose|s_pose|j_pose|l_pose)(?<n>\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly string[] DanceWords = { "dance", "mambo", "bee's knees", "boogie", "songbird" };
    private static readonly string[] NsfwWords = { "nsfw", "lewd", "nightlife", "gooner", "nsfw", "18+", "erp", "sex", "porn", "pussy", "masturbat", "orgasm", "nude", "naked", "hentai", "fuck", "cum", "horny", "kink", "bdsm", "futa" };

    public static bool IsNsfw(string text) => NsfwWords.Any(w => Regex.IsMatch(text, @"(?<![a-z])" + Regex.Escape(w), RegexOptions.IgnoreCase));

    private readonly Plugin plugin;
    private readonly IDataManager data;
    private Dictionary<string, List<EmoteInfo>>? emotesByKey;
    private Task? scanTask;

    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly ICommandManager commands;
    private readonly HashSet<string> registered = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? gameCommands;
    private EmoteCommand? pendingCommand;
    private long applyAt;

    public EmoteService(Plugin plugin, IDataManager data, IFramework framework, IClientState clientState, ICommandManager commands)
    {
        this.plugin = plugin;
        this.data = data;
        this.framework = framework;
        this.clientState = clientState;
        this.commands = commands;
        clientState.Login += OnLogin;
        framework.Update += OnUpdate;
        foreach (var entry in Config.EmoteCommands)
        {
            Register(entry.Command);
        }

        if (clientState.IsLoggedIn)
        {
            OnLogin();
        }
    }

    public void Dispose()
    {
        EndPreview();
        foreach (var name in registered)
        {
            commands.RemoveHandler(name);
        }

        registered.Clear();
        clientState.Login -= OnLogin;
        framework.Update -= OnUpdate;
    }

    public IReadOnlyList<EmoteCommand> Commands => Config.EmoteCommands;

    public EmoteCommand? CommandFor(string directory) => Config.EmoteCommands.Find(c => c.Option == null && string.Equals(c.Directory, directory, StringComparison.OrdinalIgnoreCase));

    public EmoteCommand? CommandFor(string directory, EmoteTarget target) => Config.EmoteCommands.Find(c => string.Equals(c.Directory, directory, StringComparison.OrdinalIgnoreCase)
        && c.EmoteKey == target.Emote.Key && c.Group == target.Group && c.Option == target.Option);

    public bool IsRegistered(string command) => registered.Contains(command);

    public static string NormalizeCommand(string text)
    {
        text = text.Trim();
        if (text.Length > 0 && text[0] != '/')
        {
            text = "/" + text;
        }

        return text.ToLowerInvariant();
    }

    public string? ValidateCommand(string command, EmoteCommand? own)
    {
        if (command.Length < 2 || !Regex.IsMatch(command, @"^/[a-z0-9_\-äöüß]+$"))
        {
            return Loc.T("Emotes.Cmd.Invalid");
        }

        if (Config.EmoteCommands.Any(c => !ReferenceEquals(c, own) && string.Equals(c.Command, command, StringComparison.OrdinalIgnoreCase)))
        {
            return Loc.T("Emotes.Cmd.Taken");
        }

        if (own != null && string.Equals(own.Command, command, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (commands.Commands.Keys.Any(k => string.Equals(k, command, StringComparison.OrdinalIgnoreCase)) || GameCommands().Contains(command))
        {
            return Loc.T("Emotes.Cmd.Taken");
        }

        return null;
    }

    private HashSet<string> GameCommands()
    {
        if (gameCommands != null)
        {
            return gameCommands;
        }

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in new[] { Dalamud.Game.ClientLanguage.English, Dalamud.Game.ClientLanguage.German, Dalamud.Game.ClientLanguage.French, Dalamud.Game.ClientLanguage.Japanese })
        {
            try
            {
                foreach (var row in data.GetExcelSheet<TextCommand>(language))
                {
                    foreach (var text in new[] { row.Command.ExtractText(), row.ShortCommand.ExtractText(), row.Alias.ExtractText(), row.ShortAlias.ExtractText() })
                    {
                        if (text.Length > 0)
                        {
                            result.Add(text);
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        gameCommands = result;
        return result;
    }

    public string? SetCommand(EmoteMod mod, string text, EmoteInfo emote, WardrobeMod settings, EmoteTarget? target = null)
    {
        var command = NormalizeCommand(text);
        var existing = target != null ? CommandFor(mod.Directory, target) : CommandFor(mod.Directory);
        if (ValidateCommand(command, existing) is { } error)
        {
            return error;
        }

        if (existing != null && !string.Equals(existing.Command, command, StringComparison.OrdinalIgnoreCase))
        {
            Unregister(existing.Command);
        }

        var entry = existing ?? new EmoteCommand();
        entry.Command = command;
        entry.Directory = mod.Directory;
        entry.Name = mod.Name;
        entry.EmoteKey = emote.Key;
        entry.Group = target?.Group;
        entry.Option = target?.Option;
        entry.Settings = new WardrobeMod { Directory = mod.Directory, Name = mod.Name, Priority = settings.Priority, Settings = settings.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) };
        if (existing == null)
        {
            Config.EmoteCommands.Add(entry);
        }

        plugin.SaveConfiguration();
        if (!registered.Contains(command) && !Register(command))
        {
            return Loc.T("Emotes.Cmd.Taken");
        }

        return null;
    }

    public void RemoveCommand(EmoteCommand entry)
    {
        Unregister(entry.Command);
        Config.EmoteCommands.Remove(entry);
        plugin.SaveConfiguration();
    }

    private bool Register(string command)
    {
        if (command.Length < 2 || registered.Contains(command))
        {
            return registered.Contains(command);
        }

        try
        {
            if (commands.AddHandler(command, new Dalamud.Game.Command.CommandInfo(OnEmoteCommand) { HelpMessage = Loc.T("Emotes.Cmd.Help"), ShowInHelp = true }))
            {
                registered.Add(command);
                return true;
            }
        }
        catch (Exception)
        {
        }

        return false;
    }

    private void Unregister(string command)
    {
        if (registered.Remove(command))
        {
            commands.RemoveHandler(command);
        }
    }

    private void OnEmoteCommand(string command, string args)
    {
        var entry = Config.EmoteCommands.Find(c => string.Equals(c.Command, command, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            return;
        }

        if (!Scanned)
        {
            pendingCommand = entry;
            Scan();
            return;
        }

        RunCommand(entry);
    }

    public void Run(EmoteCommand entry)
    {
        if (!Scanned)
        {
            pendingCommand = entry;
            Scan();
            return;
        }

        RunCommand(entry);
    }

    private void RunCommand(EmoteCommand entry)
    {
        var mod = Mods.Find(m => string.Equals(m.Directory, entry.Directory, StringComparison.OrdinalIgnoreCase));
        var emote = mod?.Emotes.FirstOrDefault(e => e.Key == entry.EmoteKey);
        if (mod == null || emote == null)
        {
            plugin.ChatGui.PrintError(Loc.T("Emotes.Cmd.Missing", entry.Command, entry.Name));
            return;
        }

        if (Preview(mod, emote, entry.Settings) is { } error)
        {
            plugin.ChatGui.PrintError(error);
        }
    }

    private void OnLogin()
    {
        if (Config.EmoteChoices.Count > 0)
        {
            applyAt = Environment.TickCount64 + 6000;
        }
    }

    private void OnUpdate(IFramework _)
    {
        if (pendingCommand != null && !Scanning)
        {
            var entry = pendingCommand;
            pendingCommand = null;
            if (Scanned)
            {
                RunCommand(entry);
            }
        }

        UpdatePreview();
        UpdatePose();
        if (applyAt == 0 || Environment.TickCount64 < applyAt || plugin.Profiles?.RestorePending == true)
        {
            return;
        }

        if (!Scanned)
        {
            Scan();
            applyAt = Environment.TickCount64 + 1000;
            return;
        }

        applyAt = 0;
        Apply(false, true);
    }

    public List<EmoteMod> Mods { get; private set; } = new();

    public bool Scanning => scanTask is { IsCompleted: false };

    public bool Scanned { get; private set; }

    private Configuration Config => plugin.Configuration;

    private Dictionary<string, List<EmoteInfo>> Index()
    {
        if (emotesByKey != null)
        {
            return emotesByKey;
        }

        var result = new Dictionary<string, List<EmoteInfo>>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, EmoteInfo>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<(EmoteInfo Info, HashSet<string> Keys)>();
        var english = data.GetExcelSheet<Emote>(Dalamud.Game.ClientLanguage.English);
        foreach (var emote in data.GetExcelSheet<Emote>())
        {
            var name = emote.Name.ExtractText();
            if (name.Length == 0)
            {
                continue;
            }

            var englishName = english.GetRowOrDefault(emote.RowId)?.Name.ExtractText() ?? name;
            var command = emote.TextCommand.ValueNullable?.Command.ExtractText();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var timeline in emote.ActionTimeline)
            {
                if (timeline.RowId == 0 || timeline.ValueNullable is not { } row)
                {
                    continue;
                }

                var key = Normalize(row.Key.ExtractText());
                if (key.Length > 0)
                {
                    keys.Add(key);
                }
            }

            if (keys.Count == 0)
            {
                continue;
            }

            var dance = keys.Any(k => k.Contains("dance", StringComparison.OrdinalIgnoreCase)) || DanceWords.Any(w => englishName.Contains(w, StringComparison.OrdinalIgnoreCase));
            var group = emote.EmoteCategory.ValueNullable?.Name.ExtractText();
            var info = new EmoteInfo("e" + emote.RowId, name, string.IsNullOrEmpty(command) ? null : command, emote.Icon, dance ? EmoteKind.Dance : EmoteKind.Emote, string.IsNullOrEmpty(group) ? null : group);
            if (!byName.TryGetValue(name, out var known) || (known.Command == null && info.Command != null))
            {
                byName[name] = info;
            }

            rows.Add((info, keys));
        }

        foreach (var (row, keys) in rows)
        {
            var info = byName[row.Name];
            foreach (var key in keys)
            {
                if (!result.TryGetValue(key, out var list))
                {
                    list = new List<EmoteInfo>();
                    result[key] = list;
                }

                if (list.All(e => e.Key != info.Key))
                {
                    list.Add(info);
                }
            }
        }

        emotesByKey = result;
        return result;
    }

    private static string Normalize(string key)
    {
        key = key.Trim().ToLowerInvariant();
        var slash = key.LastIndexOf('/');
        var folder = slash >= 0 ? key[..(slash + 1)] : string.Empty;
        var file = slash >= 0 ? key[(slash + 1)..] : key;
        if (file.StartsWith("u_", StringComparison.Ordinal))
        {
            file = file[2..];
        }

        foreach (var suffix in new[] { "_loop", "_start", "_end" })
        {
            if (file.EndsWith(suffix, StringComparison.Ordinal))
            {
                file = file[..^suffix.Length];
                break;
            }
        }

        return folder + file;
    }

    private static EmoteInfo? IdleInfo(string key)
    {
        if (key.Equals("resident/idle", StringComparison.OrdinalIgnoreCase))
        {
            return new EmoteInfo("idle", Loc.T("Emotes.Idle.Default"), "/cpose", 0, EmoteKind.Idle);
        }

        var match = IdlePose.Match(key);
        if (!match.Success)
        {
            return null;
        }

        var number = int.Parse(match.Groups["n"].Value);
        var kind = match.Groups["kind"].Value.ToLowerInvariant();
        var command = kind switch
        {
            "s_pose" => "/sit",
            "j_pose" => "/groundsit",
            "l_pose" => "/doze",
            _ => "/cpose",
        };
        return new EmoteInfo("idle-" + kind + number, Loc.T("Emotes.Idle." + kind, number), command, 0, EmoteKind.Idle);
    }

    public IReadOnlyList<EmoteInfo> Resolve(string gamePath)
    {
        var path = gamePath.Replace('\\', '/');
        if (TeleportVfx.IsMatch(path))
        {
            return new[] { TeleportInfo };
        }

        if (EmoteSpVfx.Match(path) is { Success: true } vfx)
        {
            return Index().TryGetValue("emote_sp/sp" + int.Parse(vfx.Groups["n"].Value).ToString("00"), out var special) ? special : Array.Empty<EmoteInfo>();
        }

        var match = AnimationPath.Match(path);
        if (!match.Success)
        {
            match = TimelinePath.Match(path);
        }

        if (!match.Success)
        {
            return Array.Empty<EmoteInfo>();
        }

        var key = Normalize(match.Groups["key"].Value);
        if (IdleInfo(key) is { } idle)
        {
            return new[] { idle };
        }

        return Index().TryGetValue(key, out var list) ? list : Array.Empty<EmoteInfo>();
    }

    public void Scan()
    {
        if (Scanning || !plugin.Wardrobe.PenumbraAvailable || plugin.Wardrobe.ModDirectory() is not { } root)
        {
            return;
        }

        var modList = plugin.Wardrobe.GetModList();
        Index();
        packEntries.Clear();
        baseEnabled = null;
        scanTask = Task.Run(() =>
        {
            var result = new List<EmoteMod>();
            foreach (var (directory, name) in modList)
            {
                try
                {
                    if (ScanMod(Path.Combine(root, directory), directory, name) is { } mod)
                    {
                        result.Add(mod);
                    }
                }
                catch (Exception)
                {
                }
            }

            Mods = result.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Scanned = true;
        });
    }

    private EmoteMod? ScanMod(string folder, string directory, string name)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        var targets = new List<EmoteTarget>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(file);
            if (!fileName.Equals("default_mod.json", StringComparison.OrdinalIgnoreCase) && !fileName.StartsWith("group_", StringComparison.OrdinalIgnoreCase) && !fileName.Equals("meta.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            JToken json;
            try
            {
                json = JToken.Parse(File.ReadAllText(file));
            }
            catch (Exception)
            {
                continue;
            }

            Walk(json, null, null, targets);
        }

        if (targets.Count == 0)
        {
            return null;
        }

        targets = targets.GroupBy(t => t.Emote.Key + "|" + t.Group + "|" + t.Option).Select(g =>
        {
            var races = g.Select(t => t.Path == null ? null : RacePath.Match(t.Path)).Where(m => m is { Success: true }).Select(m => m!.Groups[1].Value.ToLowerInvariant()).Distinct().ToList();
            var neutral = g.Any(t => t.Path != null && !RacePath.IsMatch(t.Path));
            return g.First() with { Races = neutral || races.Count == 0 ? null : string.Join(",", races) };
        }).ToList();
        var options = targets.Where(t => t.Option != null).Select(t => (t.Group ?? string.Empty) + " " + t.Option).Distinct().ToList();
        var nsfw = IsNsfw(name) || IsNsfw(directory) || (options.Count > 0 && options.Count(IsNsfw) * 4 >= options.Count);
        var kinds = targets.Select(t => t.Emote.Kind).Distinct().ToList();
        var kind = targets.Select(t => t.Emote.Key).Distinct().Count() > 6 ? EmoteKind.Pack
            : nsfw ? EmoteKind.Nsfw
            : kinds.Contains(EmoteKind.Action) ? EmoteKind.Action
            : kinds.Count == 1 ? kinds[0]
            : kinds.Contains(EmoteKind.Dance) ? EmoteKind.Dance
            : kinds.Contains(EmoteKind.Emote) ? EmoteKind.Emote : EmoteKind.Idle;
        return new EmoteMod(directory, name, targets, kind);
    }

    private void Walk(JToken token, string? group, string? option, List<EmoteTarget> targets)
    {
        if (token is JArray array)
        {
            foreach (var child in array)
            {
                Walk(child, group, option, targets);
            }

            return;
        }

        if (token is not JObject obj)
        {
            return;
        }

        if (obj["Options"] is JArray options)
        {
            var groupName = (string?)obj["Name"];
            foreach (var entry in options.OfType<JObject>())
            {
                Walk(entry, groupName, (string?)entry["Name"], targets);
            }

            if (obj["Containers"] is JArray containers)
            {
                foreach (var container in containers)
                {
                    Walk(container, groupName, null, targets);
                }
            }

            return;
        }

        foreach (var section in new[] { "Files", "FileSwaps" })
        {
            if (obj[section] is JObject files)
            {
                foreach (var property in files.Properties())
                {
                    foreach (var emote in Resolve(property.Name))
                    {
                        targets.Add(new EmoteTarget(emote, group, option, property.Name));
                    }
                }
            }
        }

        foreach (var property in obj.Properties())
        {
            if (property.Name is "Files" or "FileSwaps" or "Options")
            {
                continue;
            }

            if (property.Value is JObject or JArray)
            {
                Walk(property.Value, group, option, targets);
            }
        }
    }

    public string? CustomOf(EmoteMod mod) => Config.EmoteCustomAssign.TryGetValue(mod.Directory, out var name) && Config.EmoteCustomCategories.Contains(name) ? name : null;

    public void SetCustom(EmoteMod mod, string? category)
    {
        if (category == null)
        {
            Config.EmoteCustomAssign.Remove(mod.Directory);
        }
        else
        {
            Config.EmoteCustomAssign[mod.Directory] = category;
        }

        plugin.SaveConfiguration();
    }

    public void AddCategory(string name)
    {
        if (name.Length > 0 && !Config.EmoteCustomCategories.Contains(name))
        {
            Config.EmoteCustomCategories.Add(name);
            plugin.SaveConfiguration();
        }
    }

    public void RenameCategory(string from, string to)
    {
        var index = Config.EmoteCustomCategories.IndexOf(from);
        if (index < 0 || to.Length == 0 || Config.EmoteCustomCategories.Contains(to))
        {
            return;
        }

        Config.EmoteCustomCategories[index] = to;
        foreach (var key in Config.EmoteCustomAssign.Where(a => a.Value == from).Select(a => a.Key).ToList())
        {
            Config.EmoteCustomAssign[key] = to;
        }

        plugin.SaveConfiguration();
    }

    public void DeleteCategory(string name)
    {
        Config.EmoteCustomCategories.Remove(name);
        foreach (var key in Config.EmoteCustomAssign.Where(a => a.Value == name).Select(a => a.Key).ToList())
        {
            Config.EmoteCustomAssign.Remove(key);
        }

        plugin.SaveConfiguration();
    }

    public EmoteKind KindOf(EmoteMod mod) => Config.EmoteKindOverrides.TryGetValue(mod.Directory, out var kind) && Enum.IsDefined(typeof(EmoteKind), kind) ? (EmoteKind)kind : mod.Kind;

    public void SetKind(EmoteMod mod, EmoteKind? kind)
    {
        Config.EmoteCustomAssign.Remove(mod.Directory);
        if (kind == null || kind == mod.Kind)
        {
            Config.EmoteKindOverrides.Remove(mod.Directory);
        }
        else
        {
            Config.EmoteKindOverrides[mod.Directory] = (int)kind.Value;
        }

        plugin.SaveConfiguration();
    }

    private HashSet<string>? baseEnabled;
    private long baseEnabledAt;

    public void RefreshEnabled() => baseEnabled = null;

    private HashSet<string> BaseEnabled()
    {
        var now = Environment.TickCount64;
        if (baseEnabled == null || now - baseEnabledAt > 60000)
        {
            baseEnabled = plugin.Wardrobe.BaseEnabledMods() ?? baseEnabled ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            baseEnabledAt = now;
        }

        return baseEnabled;
    }

    public HashSet<string> EnabledMods()
    {
        if (!plugin.Wardrobe.PenumbraAvailable)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var result = new HashSet<string>(BaseEnabled(), StringComparer.OrdinalIgnoreCase);
        result.UnionWith(plugin.Wardrobe.SessionEnabledMods());
        return result;
    }

    public List<EmoteMod> ModsFor(EmoteInfo emote) => Mods.Where(m => m.Targets.Any(t => t.Emote.Key == emote.Key)).ToList();

    public EmoteMod? ActiveFor(EmoteInfo emote, HashSet<string> enabled)
    {
        if (Config.EmoteChoices.TryGetValue(emote.Key, out var choice))
        {
            return choice.Directory.Length == 0 ? null : Mods.Find(m => string.Equals(m.Directory, choice.Directory, StringComparison.OrdinalIgnoreCase));
        }

        return ModsFor(emote).FirstOrDefault(m => enabled.Contains(m.Directory));
    }

    public string? Choose(EmoteInfo emote, EmoteMod? mod, EmoteTarget? target)
    {
        if (mod == null)
        {
            Config.EmoteChoices[emote.Key] = new WardrobeMod { Directory = string.Empty, Name = string.Empty };
        }
        else
        {
            var wardrobe = plugin.Wardrobe;
            var chosen = wardrobe.CaptureCurrent(mod.Directory, mod.Name) ?? new WardrobeMod { Directory = mod.Directory, Name = mod.Name };
            if (target is { Group: { } group, Option: { } option })
            {
                chosen.Settings[group] = new List<string> { option };
            }

            Config.EmoteChoices[emote.Key] = chosen;
        }

        plugin.SaveConfiguration();
        return Apply();
    }

    public string? ChooseMod(EmoteMod mod, IReadOnlyList<EmoteInfo> emotes, WardrobeMod settings, string? focus)
    {
        var chosen = new WardrobeMod { Directory = mod.Directory, Name = mod.Name, Priority = settings.Priority, Settings = settings.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) };
        foreach (var key in focus != null ? new[] { focus } : emotes.Select(e => e.Key).ToArray())
        {
            EnsureFocus(mod, chosen, key);
        }

        foreach (var emote in emotes)
        {
            Config.EmoteChoices[emote.Key] = new WardrobeMod { Directory = chosen.Directory, Name = chosen.Name, Priority = chosen.Priority, Settings = chosen.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) };
        }

        plugin.SaveConfiguration();
        return Apply();
    }

    public string? TakeOff(IEnumerable<EmoteInfo> emotes)
    {
        foreach (var emote in emotes)
        {
            Config.EmoteChoices[emote.Key] = new WardrobeMod { Directory = string.Empty, Name = string.Empty };
        }

        plugin.SaveConfiguration();
        return Apply();
    }

    public string? UpdateSettings(WardrobeMod settings)
    {
        foreach (var choice in Config.EmoteChoices.Values.Where(c => string.Equals(c.Directory, settings.Directory, StringComparison.OrdinalIgnoreCase)))
        {
            if (!ReferenceEquals(choice, settings))
            {
                choice.Settings = settings.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value));
            }
        }

        plugin.SaveConfiguration();
        return Apply();
    }

    private static bool Same(WardrobeMod choice, EmoteMod mod) => string.Equals(choice.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase);

    private static WardrobeMod Copy(WardrobeMod source, EmoteMod mod) => new()
    {
        Directory = mod.Directory,
        Name = mod.Name,
        Priority = source.Priority,
        Settings = source.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)),
    };

    private WardrobeMod Sanitize(WardrobeMod mod)
    {
        var groups = plugin.Wardrobe.AvailableSettings(mod.Directory, mod.Name);
        if (groups == null)
        {
            return mod;
        }

        var settings = new Dictionary<string, List<string>>();
        foreach (var (group, options) in mod.Settings)
        {
            if (!groups.TryGetValue(group, out var info))
            {
                continue;
            }

            var valid = options.Where(o => info.Options.Contains(o)).Distinct().ToList();
            if (info.Type == 0)
            {
                if (valid.Count == 0)
                {
                    continue;
                }

                valid = new List<string> { valid[^1] };
            }

            settings[group] = valid;
        }

        return new WardrobeMod { Directory = mod.Directory, Name = mod.Name, Priority = mod.Priority, Settings = settings };
    }

    public bool PackChosen(EmoteMod mod) => Config.EmoteChoices.Values.Any(c => Same(c, mod));

    public WardrobeMod PackState(EmoteMod mod)
    {
        var source = Config.EmoteChoices.Values.FirstOrDefault(c => Same(c, mod))
            ?? plugin.Wardrobe.CaptureCurrent(mod.Directory, mod.Name)
            ?? new WardrobeMod { Directory = mod.Directory, Name = mod.Name };
        return Copy(source, mod);
    }

    public static bool OptionOn(WardrobeMod state, EmoteTarget target) => target.Group == null || target.Option == null
        || (state.Settings.TryGetValue(target.Group, out var options) && options.Contains(target.Option));

    public bool TargetActive(EmoteMod mod, EmoteTarget target, WardrobeMod state, bool enabledInPenumbra)
    {
        if (!OptionOn(state, target))
        {
            return false;
        }

        if (Config.EmoteChoices.TryGetValue(target.Emote.Key, out var choice))
        {
            return Same(choice, mod);
        }

        return enabledInPenumbra && !PackChosen(mod);
    }

    public WardrobeMod WithOption(EmoteMod mod, WardrobeMod state, EmoteTarget target, bool on) =>
        WithOption(mod, state, target, on, plugin.Wardrobe.AvailableSettings(mod.Directory, mod.Name));

    private WardrobeMod WithOption(EmoteMod mod, WardrobeMod state, EmoteTarget target, bool on, IReadOnlyDictionary<string, (string[] Options, int Type)>? groups)
    {
        var result = Copy(state, mod);
        if (target.Group is not { } group || target.Option is not { } option)
        {
            return result;
        }

        var single = groups != null && groups.TryGetValue(group, out var info) && info.Type == 0;
        var list = result.Settings.TryGetValue(group, out var existing) ? existing : new List<string>();
        if (on)
        {
            if (single)
            {
                list = new List<string> { option };
            }
            else if (!list.Contains(option))
            {
                list.Add(option);
            }
        }
        else
        {
            list.Remove(option);
            if (single && list.Count == 0 && groups != null && groups.TryGetValue(group, out var all))
            {
                var off = all.Options.FirstOrDefault(o => o != option && !mod.Targets.Any(t => t.Group == group && t.Option == o));
                if (off != null)
                {
                    list.Add(off);
                }
            }
        }

        result.Settings[group] = list;
        return result;
    }

    public WardrobeMod ClearTargets(EmoteMod mod, WardrobeMod state)
    {
        var result = Copy(state, mod);
        var groups = plugin.Wardrobe.AvailableSettings(mod.Directory, mod.Name);
        foreach (var group in mod.Targets.Where(t => t.Group != null && t.Option != null).Select(t => t.Group!).Distinct())
        {
            var targetOptions = mod.Targets.Where(t => t.Group == group && t.Option != null).Select(t => t.Option!).ToHashSet();
            var list = result.Settings.TryGetValue(group, out var existing) ? existing.Where(o => !targetOptions.Contains(o)).ToList() : new List<string>();
            if (list.Count == 0 && groups != null && groups.TryGetValue(group, out var info) && info.Type == 0 && info.Options.FirstOrDefault(o => !targetOptions.Contains(o)) is { } off)
            {
                list.Add(off);
            }

            result.Settings[group] = list;
        }

        return result;
    }

    public string? SetPack(EmoteMod mod, WardrobeMod settings, bool enabledInPenumbra)
    {
        var active = mod.Emotes.Where(e => mod.Targets.Any(t => t.Emote.Key == e.Key && OptionOn(settings, t))).Select(e => e.Key).ToHashSet();
        foreach (var emote in mod.Emotes)
        {
            var mine = Config.EmoteChoices.TryGetValue(emote.Key, out var choice) && Same(choice, mod);
            if (active.Contains(emote.Key))
            {
                Config.EmoteChoices[emote.Key] = Copy(settings, mod);
            }
            else if (mine || (choice == null && enabledInPenumbra))
            {
                if (active.Count == 0 && enabledInPenumbra)
                {
                    Config.EmoteChoices[emote.Key] = new WardrobeMod { Directory = string.Empty, Name = string.Empty };
                }
                else
                {
                    Config.EmoteChoices.Remove(emote.Key);
                }
            }
        }

        plugin.SaveConfiguration();
        return Apply();
    }

    public string? PackOff(EmoteMod mod, bool enabledInPenumbra)
    {
        var current = PackState(mod);
        var chosen = PackChosen(mod);
        foreach (var emote in mod.Emotes)
        {
            var has = Config.EmoteChoices.TryGetValue(emote.Key, out var choice);
            var mine = has && Same(choice!, mod);
            var activeHere = mod.Targets.Any(t => t.Emote.Key == emote.Key && OptionOn(current, t));
            if (mine || (!has && !chosen && enabledInPenumbra && activeHere))
            {
                Config.EmoteChoices[emote.Key] = new WardrobeMod { Directory = string.Empty, Name = string.Empty };
            }
        }

        plugin.SaveConfiguration();
        return Apply();
    }

    public void OpenInPenumbra(EmoteMod mod)
    {
        try
        {
            plugin.PluginInterface.GetIpcSubscriber<int, string, string, int>("Penumbra.OpenMainWindow.V5").InvokeFunc(1, mod.Directory, mod.Name);
        }
        catch (Exception)
        {
        }
    }

    public string? Reset(EmoteInfo emote)
    {
        Config.EmoteChoices.Remove(emote.Key);
        plugin.SaveConfiguration();
        return Apply();
    }

    public string? ResetAll()
    {
        Config.EmoteChoices.Clear();
        plugin.SaveConfiguration();
        return Apply();
    }

    private string? lastApplied;
    private HashSet<string> appliedDirs = new(StringComparer.OrdinalIgnoreCase);

    public string? Apply(bool redraw = false, bool force = false, ISet<string>? exclude = null)
    {
        var wardrobe = plugin.Wardrobe;
        if (!wardrobe.PenumbraAvailable)
        {
            return Loc.T("Pieces.NeedPenumbra");
        }

        if (Config.EmoteChoices.Count == 0)
        {
            if (lastApplied != string.Empty || force)
            {
                wardrobe.ClearSlotMods(EmoteSlot, redraw);
                lastApplied = string.Empty;
                appliedDirs.Clear();
            }

            return null;
        }

        var enable = new List<WardrobeMod>();
        foreach (var choice in Config.EmoteChoices.Values.Where(c => c.Directory.Length > 0 && (exclude == null || !exclude.Contains(c.Directory))))
        {
            var existing = enable.Find(m => string.Equals(m.Directory, choice.Directory, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                enable.Add(new WardrobeMod { Directory = choice.Directory, Name = choice.Name, Priority = choice.Priority, Settings = choice.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) });
                continue;
            }

            foreach (var (group, options) in choice.Settings)
            {
                if (!existing.Settings.TryGetValue(group, out var list))
                {
                    existing.Settings[group] = new List<string>(options);
                }
                else
                {
                    list.AddRange(options.Where(o => !list.Contains(o)));
                }
            }
        }

        var keep = new HashSet<string>(enable.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        var disable = new List<WardrobeMod>();
        foreach (var key in Config.EmoteChoices.Keys)
        {
            foreach (var rival in Mods.Where(m => m.Targets.Any(t => t.Emote.Key == key) && !keep.Contains(m.Directory) && BaseEnabled().Contains(m.Directory)))
            {
                if (disable.All(d => !string.Equals(d.Directory, rival.Directory, StringComparison.OrdinalIgnoreCase)))
                {
                    disable.Add(new WardrobeMod { Directory = rival.Directory, Name = rival.Name });
                }
            }
        }

        var sanitized = enable.Select(Sanitize).ToList();
        var signature = string.Join("\n", sanitized.Select(m => m.Directory + "|" + m.Priority + "|" + string.Join(";", m.Settings.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + string.Join(",", s.Value)))))
            + "\n#" + string.Join("\n", disable.Select(d => d.Directory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase));
        if (!force && !redraw && signature == lastApplied)
        {
            return null;
        }

        var error = wardrobe.ApplySlotMods(EmoteSlot, sanitized, disable, redraw);
        lastApplied = error == null ? signature : null;
        appliedDirs = new HashSet<string>(sanitized.Select(m => m.Directory).Concat(disable.Select(d => d.Directory)), StringComparer.OrdinalIgnoreCase);
        return error;
    }

    public const byte PreviewSlot = 0xD1;

    private EmoteInfo? previewEmote;
    private long previewStarted;
    private long previewPlayAt;
    private long previewWaitUntil;
    private int? previewRestorePose;
    private Vector3? previewAnchor;

    private Vector3? PlayerPosition() => plugin.ObjectTable.LocalPlayer?.Position;
    private string? previewPath;
    private bool previewSeen;
    private long previewBusyAt;
    private HashSet<string> previewDirs = new(StringComparer.OrdinalIgnoreCase);

    public string? PreviewDirectory { get; private set; }

    public string? Preview(EmoteMod mod, EmoteInfo emote, WardrobeMod settings)
    {
        var wardrobe = plugin.Wardrobe;
        if (!wardrobe.PenumbraAvailable)
        {
            return Loc.T("Pieces.NeedPenumbra");
        }

        var enable = new WardrobeMod { Directory = mod.Directory, Name = mod.Name, Priority = settings.Priority, Settings = settings.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) };
        EnsureFocus(mod, enable, emote.Key);

        var active = EnabledMods();
        var disable = Mods.Where(m => !string.Equals(m.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase) && m.Targets.Any(t => t.Emote.Key == emote.Key) && active.Contains(m.Directory))
            .Select(m => new WardrobeMod { Directory = m.Directory, Name = m.Name }).ToList();
        var sanitized = Sanitize(enable);
        var layered = CanLayerPreview(mod, emote, disable);
        if (!layered)
        {
            EndPreview(false);
        }

        var enableAll = new List<WardrobeMod>();
        var disableAll = new List<WardrobeMod>(disable);
        if (layered)
        {
            enableAll.AddRange(previewMods.Where(m => !string.Equals(m.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)));
            disableAll.AddRange(previewDisabled.Where(d => disableAll.All(x => !string.Equals(x.Directory, d.Directory, StringComparison.OrdinalIgnoreCase))
                && !string.Equals(d.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)));
        }

        enableAll.Add(sanitized);
        var held = new HashSet<string>(disableAll.Select(d => d.Directory).Where(d => Config.EmoteChoices.Values.Any(c => string.Equals(c.Directory, d, StringComparison.OrdinalIgnoreCase))), StringComparer.OrdinalIgnoreCase);
        previewExcluded = held.Count > 0;
        if (previewExcluded)
        {
            Apply(false, true, held);
        }

        var error = wardrobe.ApplySlotMods(PreviewSlot, enableAll, disableAll, false);
        if (error != null)
        {
            wardrobe.ClearSlotMods(PreviewSlot, false);
            RestoreAfterPreview(disableAll.Select(d => d.Directory).Concat(enableAll.Select(m => m.Directory)));
            previewMods = new List<WardrobeMod>();
            previewDisabled = new List<WardrobeMod>();
            PreviewDirectory = null;
            previewEmote = null;
            return error;
        }

        PreviewDirectory = mod.Directory;
        previewMods = enableAll;
        previewDisabled = disableAll;
        previewDirs = new HashSet<string>(disableAll.Select(d => d.Directory).Concat(enableAll.Select(m => m.Directory)), StringComparer.OrdinalIgnoreCase);
        previewEmote = emote;
        previewStarted = Environment.TickCount64;
        previewPlayAt = previewStarted + 120;
        previewWaitUntil = previewStarted + 4000;
        var mine = PlayerTargets(mod.Targets.Where(t => t.Emote.Key == emote.Key && t.Path != null));
        var pathTarget = mine.FirstOrDefault(t => OptionOn(sanitized, t)) ?? mine.FirstOrDefault();
        previewPath = pathTarget != null ? PathFor(pathTarget) : null;
        previewSeen = false;
        previewBusyAt = 0;
        previewAnchor = null;
        if (!layered)
        {
            previewRestorePose = null;
        }

        if (!layered && emote.Kind == EmoteKind.Idle && PositionOf(emote) == EmotePosition.Standing && CurrentPose() is { Position: EmotePosition.Standing } before)
        {
            previewRestorePose = before.Pose;
        }
        return null;
    }

    private List<WardrobeMod> previewMods = new();
    private List<WardrobeMod> previewDisabled = new();

    private bool CanLayerPreview(EmoteMod mod, EmoteInfo emote, List<WardrobeMod> disable)
    {
        if (PreviewDirectory == null || previewEmote is not { } running || previewPlayAt != 0 || previewMods.Count == 0)
        {
            return false;
        }

        if (running.Key == emote.Key || PositionOf(running) == EmotePosition.Standing || RequiredPose(emote) != null)
        {
            return false;
        }

        if (CurrentPose() is not { } pose || pose.Position == EmotePosition.Standing || pose.Position != PositionOf(running))
        {
            return false;
        }

        if (mod.Targets.Any(t => t.Emote.Key == running.Key))
        {
            return false;
        }

        return previewMods.All(m => disable.All(d => !string.Equals(d.Directory, m.Directory, StringComparison.OrdinalIgnoreCase)));
    }

    private bool PreviewReady()
    {
        if (previewPath == null)
        {
            return true;
        }

        var resolved = plugin.Wardrobe.ResolvePlayerPath(previewPath);
        if (resolved == null)
        {
            return true;
        }

        return !string.Equals(resolved.Replace('\\', '/'), previewPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }

    private void UpdatePreview()
    {
        if (previewEmote is not { } emote)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (previewPlayAt != 0)
        {
            if (now < previewPlayAt)
            {
                return;
            }

            if (now < previewWaitUntil && !PreviewReady())
            {
                previewPlayAt = now + 100;
                return;
            }

            previewPlayAt = 0;
            previewStarted = now;
            previewAnchor = PlayerPosition();
            Play(emote);
            return;
        }

        if (emote.Kind == EmoteKind.Idle && PositionOf(emote) == EmotePosition.Standing)
        {
            var moved = previewAnchor is { } anchor && PlayerPosition() is { } position && Vector3.Distance(anchor, position) > 0.4f;
            if (moved)
            {
                EndPreview();
            }

            return;
        }

        var busy = Busy();
        if (busy)
        {
            previewSeen = true;
            previewBusyAt = now;
        }

        var elapsed = now - previewStarted;
        var limit = emote.Kind == EmoteKind.Idle && PositionOf(emote) == EmotePosition.Standing ? 30000 : 15000;
        if ((previewSeen && !busy && now - previewBusyAt > 2500) || (!previewSeen && elapsed > limit))
        {
            EndPreview();
        }
    }

    public void EndPreview() => EndPreview(true);

    private void EndPreview(bool restore)
    {
        if (PreviewDirectory == null)
        {
            return;
        }

        PreviewDirectory = null;
        if (previewEmote != null && PoseGoal?.Key == previewEmote.Key)
        {
            ClearPoseGoal();
        }

        previewEmote = null;
        previewPlayAt = 0;
        if (restore && previewRestorePose is { } restorePose)
        {
            poseTarget = (EmotePosition.Standing, restorePose, Environment.TickCount64 + 20000, true);
            poseLeft = false;
            poseTries = 0;
            nextPoseAt = Environment.TickCount64 + 400;
        }

        previewRestorePose = null;
        previewMods = new List<WardrobeMod>();
        previewDisabled = new List<WardrobeMod>();
        plugin.Wardrobe.ClearSlotMods(PreviewSlot, false);
        RestoreAfterPreview(previewDirs);
        previewDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private bool previewExcluded;

    private void RestoreAfterPreview(IEnumerable<string> touched)
    {
        var excluded = previewExcluded;
        previewExcluded = false;
        if (Config.EmoteChoices.Count > 0 && (excluded || touched.Any(appliedDirs.Contains)))
        {
            Apply(false, true);
        }
    }

    private ushort CurrentEmote()
    {
        if (plugin.ObjectTable.LocalPlayer is not { } player)
        {
            return 0;
        }

        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        return character == null ? (ushort)0 : character->EmoteController.EmoteId;
    }

    public (EmotePosition Position, int Pose)? CurrentPose()
    {
        if (plugin.ObjectTable.LocalPlayer is not { } player)
        {
            return null;
        }

        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        if (character == null)
        {
            return null;
        }

        var pose = character->EmoteController.CPoseState;
        return character->EmoteController.CurrentPoseType switch
        {
            FFXIVClientStructs.FFXIV.Client.Game.Control.EmoteController.PoseType.Idle => (EmotePosition.Standing, pose),
            FFXIVClientStructs.FFXIV.Client.Game.Control.EmoteController.PoseType.Sit => (EmotePosition.Sitting, pose),
            FFXIVClientStructs.FFXIV.Client.Game.Control.EmoteController.PoseType.GroundSit => (EmotePosition.Ground, pose),
            FFXIVClientStructs.FFXIV.Client.Game.Control.EmoteController.PoseType.Doze => (EmotePosition.Lying, pose),
            _ => null,
        };
    }

    private bool Busy()
    {
        if (CurrentEmote() != 0)
        {
            return true;
        }

        return CurrentPose() is { } pose && pose.Position != EmotePosition.Standing;
    }

    private static readonly Regex PoseKey = new(@"^idle-(?<kind>pose|s_pose|j_pose|l_pose)(?<n>\d+)$", RegexOptions.Compiled);

    public static int? RequiredPose(EmoteInfo emote)
    {
        if (emote.Key == "idle")
        {
            return 0;
        }

        var match = PoseKey.Match(emote.Key);
        if (!match.Success)
        {
            return null;
        }

        return int.Parse(match.Groups["n"].Value);
    }

    public static int DisplayPose(EmotePosition position, int pose) => pose;

    private (EmotePosition Position, int Pose, long Deadline, bool Cycle)? poseTarget;
    private bool poseLeft;
    private long nextPoseAt;
    private int poseTries;
    private Vector3? lastPosePosition;

    public bool PoseTargetActive => poseTarget != null;

    public EmoteInfo? PoseGoal { get; private set; }

    public bool PoseGoalMatched => poseGoalMatchedAt != 0;

    private long poseGoalSince;
    private long poseGoalMatchedAt;
    private bool poseGoalReached;

    public void ClearPoseGoal()
    {
        PoseGoal = null;
        poseTarget = null;
        poseGoalReached = false;
    }

    private void UpdatePoseGoal(long now)
    {
        if (PoseGoal is not { } goal)
        {
            return;
        }

        var current = CurrentPose();
        var target = PositionOf(goal);
        if (poseGoalReached && target != EmotePosition.Standing && current is { } left && left.Position != target)
        {
            ClearPoseGoal();
            return;
        }

        if (!poseGoalReached && now - poseGoalSince > 90000)
        {
            ClearPoseGoal();
            return;
        }

        var matched = current is { } here && here.Position == target && here.Pose == RequiredPose(goal);
        poseGoalMatchedAt = matched ? (poseGoalMatchedAt == 0 ? now : poseGoalMatchedAt) : 0;
        if (matched)
        {
            poseGoalReached = true;
        }
    }

    private void UpdatePose()
    {
        var now = Environment.TickCount64;
        UpdatePoseGoal(now);
        if (poseTarget is not { } target)
        {
            return;
        }

        if (now > target.Deadline || poseTries > 16)
        {
            poseTarget = null;
            return;
        }

        var position = PlayerPosition();
        var still = position is { } p && lastPosePosition is { } last && Vector3.Distance(p, last) < 0.01f;
        lastPosePosition = position;
        if (now < nextPoseAt || !still || CurrentPose() is not { } current || current.Position != target.Position)
        {
            return;
        }

        if (current.Pose != target.Pose)
        {
            poseLeft = true;
        }
        else if (!target.Cycle || poseLeft)
        {
            poseTarget = null;
            return;
        }

        poseTries++;
        nextPoseAt = now + 650;
        Send("/cpose");
    }

    public void SeekPose(EmoteInfo emote)
    {
        if (RequiredPose(emote) is not { } pose)
        {
            return;
        }

        var position = PositionOf(emote);
        poseTarget = (position, pose, Environment.TickCount64 + 15000, position == EmotePosition.Standing);
        poseLeft = false;
        PoseGoal = emote;
        poseGoalSince = Environment.TickCount64;
        poseGoalMatchedAt = 0;
        poseGoalReached = false;
        poseTries = 0;
        nextPoseAt = Environment.TickCount64 + 900;
    }

    public bool Play(EmoteInfo emote)
    {
        if (!plugin.IsLoggedIn)
        {
            return false;
        }

        if (RequiredPose(emote) != null)
        {
            var position = PositionOf(emote);
            var current = CurrentPose();
            SeekPose(emote);
            if (current is { } now && now.Position == position)
            {
                nextPoseAt = Environment.TickCount64;
                return true;
            }

            if (position == EmotePosition.Standing)
            {
                return true;
            }
        }

        return emote.Command is { Length: > 0 } command && Send(command);
    }

    private bool Send(string command)
    {
        var ui = FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance();
        if (ui == null)
        {
            return false;
        }

        var text = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String.FromString(command);
        try
        {
            ui->ProcessChatBoxEntry(text);
        }
        finally
        {
            text->Dtor(true);
        }

        return true;
    }
}
