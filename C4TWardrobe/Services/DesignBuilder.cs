using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class DesignBuilder
{
    private readonly IDalamudPluginInterface pi;
    private readonly IPluginLog log;

    public DesignBuilder(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.pi = pi;
        this.log = log;
    }

    public const string Folder = "C4T Wardrobe";

    public sealed record DesignItem(byte Slot, ulong ItemId, byte Stain1, byte Stain2);

    public sealed record LoadedDesign(string Name, List<DesignItem> Items, List<WardrobeMod> Mods, Guid? BaseLook);

    public (List<WardrobeMod> Enabled, List<WardrobeMod> Disabled) LoadModStates(Guid id)
    {
        var enabled = Load(id)?.Mods ?? new List<WardrobeMod>();
        var disabled = new List<WardrobeMod>();
        try
        {
            var file = Path.Combine(DesignFolder(), id + ".json");
            if (File.Exists(file) && JObject.Parse(File.ReadAllText(file))["Mods"] is JArray list)
            {
                foreach (var mod in list.OfType<JObject>())
                {
                    if (string.Equals((string?)mod["State"], "Disabled", StringComparison.OrdinalIgnoreCase) || (bool?)mod["Enabled"] == false)
                    {
                        disabled.Add(new WardrobeMod { Directory = (string?)mod["Directory"] ?? string.Empty, Name = (string?)mod["Name"] ?? string.Empty, Priority = (int?)mod["Priority"] ?? 0 });
                    }
                }
            }
        }
        catch (Exception)
        {
        }

        return (enabled, disabled);
    }

    public LoadedDesign? Load(Guid id)
    {
        try
        {
            var file = Path.Combine(DesignFolder(), id + ".json");
            if (!File.Exists(file))
            {
                return null;
            }

            var json = JObject.Parse(File.ReadAllText(file));
            var name = (string?)json["Name"] ?? string.Empty;
            var items = new List<DesignItem>();
            if (json["Equipment"] is JObject equipment)
            {
                foreach (var (slot, key) in WardrobeService.Slots)
                {
                    if (equipment[key] is JObject entry && (bool?)entry["Apply"] == true)
                    {
                        items.Add(new DesignItem(slot, (ulong?)entry["ItemId"] ?? 0, (byte?)entry["Stain"] ?? 0, (byte?)entry["Stain2"] ?? 0));
                    }
                }
            }

            var mods = new List<WardrobeMod>();
            if (json["Mods"] is JArray list)
            {
                foreach (var mod in list.OfType<JObject>())
                {
                    var state = (string?)mod["State"];
                    if ((state != null && !string.Equals(state, "Enabled", StringComparison.OrdinalIgnoreCase)) || (bool?)mod["Enabled"] == false)
                    {
                        continue;
                    }

                    var settings = new Dictionary<string, List<string>>();
                    if (mod["Settings"] is JArray groups)
                    {
                        foreach (var group in groups.OfType<JObject>())
                        {
                            var chosen = (group["Options"] as JArray)?.OfType<JObject>()
                                .Where(o => string.Equals((string?)o["State"], "Enabled", StringComparison.OrdinalIgnoreCase))
                                .Select(o => (string?)o["Name"] ?? string.Empty).ToList() ?? new List<string>();
                            settings[(string?)group["Name"] ?? string.Empty] = chosen;
                        }
                    }

                    mods.Add(new WardrobeMod
                    {
                        Name = (string?)mod["Name"] ?? string.Empty,
                        Directory = (string?)mod["Directory"] ?? string.Empty,
                        Priority = (int?)mod["Priority"] ?? 0,
                        Settings = settings,
                    });
                }
            }

            Guid? baseLook = null;
            if (json["Links"]?["Before"] is JArray before && before.OfType<JObject>().FirstOrDefault() is { } first && Guid.TryParse((string?)first["Design"], out var linked))
            {
                baseLook = linked;
            }

            return new LoadedDesign(name, items, mods, baseLook);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Design konnte nicht gelesen werden.");
            return null;
        }
    }

    public bool Delete(Guid id)
    {
        try
        {
            return new Glamourer.Api.IpcSubscribers.DeleteDesign(pi).Invoke(id) == Glamourer.Api.Enums.GlamourerApiEc.Success;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Design konnte nicht gelöscht werden.");
            return false;
        }
    }

    internal string DesignFolder() => Path.Combine(pi.ConfigDirectory.Parent?.FullName ?? string.Empty, "Glamourer", "designs");

    public const string BaseFolder = Folder + "/Charaktere";

    public const string LegacyBaseFolder = Folder + "/Basis";

    public const byte LinkAll = 0x1F;

    public (Guid? Id, string? Error) CreateBase(string name, JObject state, IReadOnlyList<WardrobeMod> mods, IReadOnlyList<WardrobeMod>? disable = null, bool keepApply = false)
    {
        try
        {
            var design = Template();
            Prepare(design, name);
            if (design["Equipment"] is JObject equipment)
            {
                foreach (var property in equipment.Properties())
                {
                    if (property.Value is JObject entry)
                    {
                        DisableApply(entry);
                    }
                }
            }

            if (design["Bonus"] is JObject bonus)
            {
                foreach (var property in bonus.Properties())
                {
                    if (property.Value is JObject entry)
                    {
                        DisableApply(entry);
                    }
                }
            }

            foreach (var section in new[] { "Customize", "Parameters" })
            {
                if (state[section] is JObject source)
                {
                    var copy = (JObject)source.DeepClone();
                    foreach (var property in copy.Properties())
                    {
                        if (property.Value is JObject entry && (!keepApply || entry["Apply"] == null))
                        {
                            entry["Apply"] = true;
                        }
                    }

                    design[section] = copy;
                }
            }

            mods = ResolveMods(mods);
            disable = disable != null ? ResolveMods(disable) : null;
            var baseMods = new JArray(mods.Select(m => ModEntry(m, ModRoot())));
            foreach (var off in disable ?? Array.Empty<WardrobeMod>())
            {
                if (mods.Any(m => string.Equals(m.Directory, off.Directory, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                baseMods.Add(new JObject
                {
                    ["Name"] = off.Name,
                    ["Directory"] = off.Directory,
                    ["Version"] = 1,
                    ["State"] = "Disabled",
                    ["Priority"] = off.Priority,
                    ["Settings"] = new JArray(),
                });
            }

            design["Mods"] = baseMods;
            design["Description"] = "C4T Wardrobe Charakter";
            var fullName = BaseFolder + "/" + name;
            var ec = new Glamourer.Api.IpcSubscribers.AddDesign(pi).Invoke(design.ToString(Newtonsoft.Json.Formatting.None), fullName, out var created);
            return ec == Glamourer.Api.Enums.GlamourerApiEc.Success ? (created, null) : (null, "Glamourer: " + ec);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Basis-Look konnte nicht erstellt werden.");
            return (null, ex.Message);
        }
    }

    private static void Prepare(JObject design, string name)
    {
        design["Identifier"] = Guid.NewGuid().ToString();
        design["Name"] = name;
        design["CreationDate"] = DateTimeOffset.UtcNow.ToString("O");
        design["LastEdit"] = DateTimeOffset.UtcNow.ToString("O");
        design["WriteProtected"] = false;
        design["QuickDesign"] = true;
        design["ResetTemporarySettings"] = false;
        design.Remove("Links");
        design.Remove("FileSystemFolder");
        design["Materials"] = new JObject();
    }

    public static readonly byte[] GearSlots = { 3, 4, 5, 7, 8, 9, 10, 11, 12, 14 };

    public static ulong NothingItem(byte slot) => uint.MaxValue - 128u - (slot == 14 ? 12u : slot);

    public static bool IsNothing(ulong itemId) => itemId >= uint.MaxValue - 1024u;

    public (Guid? Id, string? Error) Create(string name, IReadOnlyList<DesignItem> items, IReadOnlyList<WardrobeMod> mods, Guid? baseLook = null, IReadOnlyList<WardrobeMod>? disable = null, bool fillEmpty = false)
    {
        try
        {
            var design = Template();
            design["Identifier"] = Guid.NewGuid().ToString();
            design["Name"] = name;
            design["Description"] = Folder;
            design["CreationDate"] = DateTimeOffset.UtcNow.ToString("O");
            design["LastEdit"] = DateTimeOffset.UtcNow.ToString("O");
            design["FileSystemFolder"] = Folder;
            design["WriteProtected"] = false;
            design["QuickDesign"] = true;
            design["ResetTemporarySettings"] = false;
            design.Remove("Links");
            design["Materials"] = new JObject();

            if (design["Equipment"] is not JObject equipment)
            {
                equipment = new JObject();
                design["Equipment"] = equipment;
            }
            foreach (var property in equipment.Properties().ToList())
            {
                if (property.Value is JObject entry)
                {
                    DisableApply(entry);
                }
            }

            foreach (var item in items)
            {
                var key = WardrobeService.Slots.FirstOrDefault(s => s.Slot == item.Slot).Key;
                if (key == null)
                {
                    continue;
                }

                equipment[key] = new JObject
                {
                    ["ItemId"] = item.ItemId,
                    ["Stain"] = item.Stain1,
                    ["Stain2"] = item.Stain2,
                    ["Crest"] = false,
                    ["Apply"] = true,
                    ["ApplyStain"] = true,
                    ["ApplyCrest"] = false,
                };
            }

            if (fillEmpty)
            {
                foreach (var slot in GearSlots)
                {
                    if (items.Any(i => i.Slot == slot))
                    {
                        continue;
                    }

                    var key = WardrobeService.Slots.FirstOrDefault(s => s.Slot == slot).Key;
                    if (key == null)
                    {
                        continue;
                    }

                    equipment[key] = new JObject
                    {
                        ["ItemId"] = NothingItem(slot),
                        ["Stain"] = 0,
                        ["Stain2"] = 0,
                        ["Crest"] = false,
                        ["Apply"] = true,
                        ["ApplyStain"] = true,
                        ["ApplyCrest"] = false,
                    };
                }
            }

            foreach (var section in new[] { "Customize", "Bonus", "Parameters" })
            {
                if (design[section] is JObject block)
                {
                    foreach (var property in block.Properties())
                    {
                        if (property.Value is JObject entry)
                        {
                            DisableApply(entry);
                        }
                    }
                }
            }

            var modRoot = ModRoot();
            mods = ResolveMods(mods);
            disable = disable != null ? ResolveMods(disable) : null;
            var modEntries = new JArray(mods.Select(m => ModEntry(m, modRoot)));
            foreach (var off in disable ?? Array.Empty<WardrobeMod>())
            {
                modEntries.Add(new JObject
                {
                    ["Name"] = off.Name,
                    ["Directory"] = off.Directory,
                    ["Version"] = 1,
                    ["State"] = "Disabled",
                    ["Priority"] = off.Priority,
                    ["Settings"] = new JArray(),
                });
            }

            design["Mods"] = modEntries;
            if (baseLook is { } link)
            {
                design["Links"] = new JObject
                {
                    ["Before"] = new JArray(new JObject { ["Design"] = link.ToString(), ["Type"] = LinkAll }),
                    ["After"] = new JArray(),
                };
            }

            var fullName = name.StartsWith(Folder + "/", StringComparison.OrdinalIgnoreCase) ? name : Folder + "/" + name;
            var ec = new Glamourer.Api.IpcSubscribers.AddDesign(pi).Invoke(design.ToString(Newtonsoft.Json.Formatting.None), fullName, out var created);
            return ec == Glamourer.Api.Enums.GlamourerApiEc.Success ? (created, null) : (null, "Glamourer: " + ec);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Design konnte nicht erstellt werden.");
            return (null, ex.Message);
        }
    }

    private static void DisableApply(JObject entry)
    {
        foreach (var flag in new[] { "Apply", "ApplyStain", "ApplyCrest" })
        {
            if (entry.ContainsKey(flag))
            {
                entry[flag] = false;
            }
        }
    }

    private JObject Template()
    {
        try
        {
            var folder = DesignFolder();
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.json").Take(20))
                {
                    try
                    {
                        if (JObject.Parse(File.ReadAllText(file)) is { } parsed && parsed["Equipment"] is JObject)
                        {
                            return parsed;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Keine Design-Vorlage gefunden.");
        }

        return new JObject
        {
            ["FileVersion"] = 3,
            ["Equipment"] = new JObject(),
            ["Customize"] = new JObject(),
            ["Mods"] = new JArray(),
        };
    }

    private string? ModRoot()
    {
        try
        {
            return pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory").InvokeFunc();
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal JObject ModJson(WardrobeMod mod) => ModEntry(mod, ModRoot());

    private List<WardrobeMod> ResolveMods(IEnumerable<WardrobeMod> mods)
    {
        Dictionary<string, string> modList;
        try
        {
            modList = pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList").InvokeFunc();
        }
        catch (Exception)
        {
            return mods.ToList();
        }

        if (modList.Count == 0)
        {
            return mods.ToList();
        }

        var installed = new Dictionary<string, string>(modList, StringComparer.OrdinalIgnoreCase);
        static string Stem(string directory) => System.Text.RegularExpressions.Regex.Replace(directory, @"\s\(\d+\)$", string.Empty);
        var result = new List<WardrobeMod>();
        foreach (var mod in mods)
        {
            var current = mod;
            if (!installed.ContainsKey(mod.Directory))
            {
                var matches = installed.Where(m => string.Equals(m.Value, mod.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count != 1)
                {
                    matches = installed.Where(m => string.Equals(Stem(m.Key), Stem(mod.Directory), StringComparison.OrdinalIgnoreCase)).ToList();
                }

                if (matches.Count != 1)
                {
                    continue;
                }

                current = new WardrobeMod { Directory = matches[0].Key, Name = matches[0].Value, Priority = mod.Priority, Settings = mod.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) };
            }

            if (result.All(r => !string.Equals(r.Directory, current.Directory, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(current);
            }
        }

        return result;
    }

    public Guid? Duplicate(Guid id, string name, string folder)
    {
        try
        {
            var file = Path.Combine(DesignFolder(), id + ".json");
            if (!File.Exists(file))
            {
                return null;
            }

            var json = JObject.Parse(File.ReadAllText(file));
            json["Name"] = name;
            json["CreationDate"] = DateTimeOffset.UtcNow.ToString("O");
            return AddRaw(json, folder.Length > 0 ? folder + "/" + name : name);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Design konnte nicht kopiert werden.");
            return null;
        }
    }

    public Guid? AddRaw(JObject json, string fullPath)
    {
        try
        {
            json["Identifier"] = Guid.NewGuid().ToString();
            json["LastEdit"] = DateTimeOffset.UtcNow.ToString("O");
            var ec = new Glamourer.Api.IpcSubscribers.AddDesign(pi).Invoke(json.ToString(Newtonsoft.Json.Formatting.None), fullPath, out var created);
            return ec == Glamourer.Api.Enums.GlamourerApiEc.Success ? created : null;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Design konnte nicht gespeichert werden.");
            return null;
        }
    }

    private JObject ModEntry(WardrobeMod mod, string? modRoot)
    {
        var settings = new JArray();
        foreach (var group in ReadGroups(modRoot, mod.Directory))
        {
            var chosen = mod.Settings.TryGetValue(group.Name, out var list) ? list : new List<string>();
            var options = new JArray();
            foreach (var option in group.Options)
            {
                var entry = new JObject();
                if (option.Id != null)
                {
                    entry["Identifier"] = option.Id;
                }

                entry["Name"] = option.Name;
                entry["State"] = chosen.Contains(option.Name) ? "Enabled" : "Disabled";
                options.Add(entry);
            }

            var groupEntry = new JObject();
            if (group.Id != null)
            {
                groupEntry["Identifier"] = group.Id;
            }

            groupEntry["Name"] = group.Name;
            groupEntry["Options"] = options;
            settings.Add(groupEntry);
        }

        return new JObject
        {
            ["Name"] = mod.Name,
            ["Directory"] = mod.Directory,
            ["Version"] = 1,
            ["State"] = "Enabled",
            ["Priority"] = mod.Priority,
            ["Settings"] = settings,
        };
    }

    private sealed record Group(string? Id, string Name, List<(string? Id, string Name)> Options);

    private List<Group> ReadGroups(string? modRoot, string directory)
    {
        var groups = new List<Group>();
        if (string.IsNullOrEmpty(modRoot))
        {
            return groups;
        }

        try
        {
            var folder = Path.Combine(modRoot, directory);
            var meta = Path.Combine(folder, "meta.json");
            if (File.Exists(meta) && JObject.Parse(File.ReadAllText(meta))["Groups"] is JArray metaGroups)
            {
                foreach (var group in metaGroups.OfType<JObject>())
                {
                    groups.Add(ParseGroup(group));
                }
            }

            if (groups.Count == 0 && Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "group_*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    groups.Add(ParseGroup(JObject.Parse(File.ReadAllText(file))));
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, $"[C4T Wardrobe] Optionen von {directory} nicht lesbar.");
        }

        return groups;
    }

    private static Group ParseGroup(JObject group)
    {
        var options = new List<(string?, string)>();
        if (group["Options"] is JArray list)
        {
            foreach (var option in list.OfType<JObject>())
            {
                options.Add(((string?)option["Id"] ?? (string?)option["Identifier"], (string?)option["Name"] ?? string.Empty));
            }
        }

        return new Group((string?)group["Id"] ?? (string?)group["Identifier"], (string?)group["Name"] ?? string.Empty, options);
    }
}
