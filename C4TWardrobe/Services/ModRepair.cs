using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class ModRepair
{
    private readonly Plugin plugin;
    private long nextScan;

    public ModRepair(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public sealed record Problem(string File, string DesignName, string Directory, string ModName, bool Mine);

    public List<Problem> Problems { get; private set; } = new();

    public bool RestartPending { get; private set; }

    public void ScanIfDue(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now < nextScan)
        {
            return;
        }

        nextScan = now + 30000;
        if (!plugin.Wardrobe.PenumbraAvailable)
        {
            Problems = new List<Problem>();
            return;
        }

        var installed = new HashSet<string>(plugin.Wardrobe.GetModList().Keys, StringComparer.OrdinalIgnoreCase);
        if (installed.Count == 0)
        {
            Problems = new List<Problem>();
            return;
        }

        var result = new List<Problem>();
        foreach (var (file, json) in Designs())
        {
            if (json["Mods"] is not JArray mods)
            {
                continue;
            }

            foreach (var mod in mods.OfType<JObject>())
            {
                var directory = (string?)mod["Directory"] ?? string.Empty;
                if (directory.Length > 0 && !installed.Contains(directory))
                {
                    result.Add(new Problem(file, (string?)json["Name"] ?? Path.GetFileNameWithoutExtension(file), directory, (string?)mod["Name"] ?? directory, IsMine(json)));
                }
            }
        }

        Problems = result;
        RebuildOwnDesigns();
    }

    private readonly HashSet<Guid> rebuilt = new();

    private void RebuildOwnDesigns()
    {
        if (Problems.Count == 0)
        {
            return;
        }

        var files = Problems.Select(p => Path.GetFileNameWithoutExtension(p.File)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var any = false;
        foreach (var profile in plugin.Configuration.Profiles.ToList())
        {
            if (profile.BaseLook is not { } look || !files.Contains(look.ToString()) || !rebuilt.Add(look))
            {
                continue;
            }

            if (plugin.Profiles.Rebuild(profile) == null)
            {
                any = true;
            }
        }

        if (any)
        {
            nextScan = 0;
        }
    }

    public (int Fixed, int Removed, List<string> Unresolved) Repair()
    {
        var modList = plugin.Wardrobe.GetModList();
        var installed = new HashSet<string>(modList.Keys, StringComparer.OrdinalIgnoreCase);
        var pieces = plugin.Configuration.WardrobePieces;
        var fixedCount = 0;
        var removed = 0;
        var unresolved = new List<string>();
        var backup = Path.Combine(plugin.PluginConfigDirectory, "design-backups", DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        foreach (var (file, json) in Designs())
        {
            if (json["Mods"] is not JArray mods)
            {
                continue;
            }

            var missing = mods.OfType<JObject>().Where(m => ((string?)m["Directory"] ?? string.Empty) is { Length: > 0 } dir && !installed.Contains(dir)).ToList();
            if (missing.Count == 0)
            {
                continue;
            }

            var used = new HashSet<string>(mods.OfType<JObject>().Select(m => (string?)m["Directory"] ?? string.Empty), StringComparer.OrdinalIgnoreCase);
            var candidates = PieceCandidates(json, pieces, installed, used);
            var mine = IsMine(json);
            var changed = false;
            foreach (var entry in missing)
            {
                var oldDir = (string?)entry["Directory"] ?? string.Empty;
                var oldName = (string?)entry["Name"] ?? oldDir;
                JObject? replacement = null;

                var byName = modList.FirstOrDefault(m => string.Equals(m.Value, oldName, StringComparison.OrdinalIgnoreCase) || string.Equals(m.Key, oldName, StringComparison.OrdinalIgnoreCase));
                if (byName.Key != null && !used.Contains(byName.Key))
                {
                    replacement = (JObject)entry.DeepClone();
                    replacement["Directory"] = byName.Key;
                    replacement["Name"] = byName.Value;
                }
                else if (candidates.Count > 0 && !string.Equals((string?)entry["State"], "Disabled", StringComparison.OrdinalIgnoreCase))
                {
                    var pick = candidates[0];
                    candidates.RemoveAt(0);
                    replacement = plugin.Designs.ModJson(pick);
                }

                if (replacement != null)
                {
                    used.Add((string)replacement["Directory"]!);
                    entry.Replace(replacement);
                    fixedCount++;
                    changed = true;
                }
                else if (mine || string.Equals((string?)entry["State"], "Disabled", StringComparison.OrdinalIgnoreCase))
                {
                    entry.Remove();
                    removed++;
                    changed = true;
                    unresolved.Add(oldName);
                }
                else
                {
                    unresolved.Add(oldName);
                }
            }

            if (!changed)
            {
                continue;
            }

            Directory.CreateDirectory(backup);
            File.Copy(file, Path.Combine(backup, Path.GetFileName(file)), true);
            File.WriteAllText(file, json.ToString(Newtonsoft.Json.Formatting.Indented));
            RestartPending = true;
        }

        ScanIfDue(true);
        return (fixedCount, removed, unresolved.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static List<WardrobeMod> PieceCandidates(JObject json, List<WardrobePiece> pieces, HashSet<string> installed, HashSet<string> used)
    {
        var result = new List<WardrobeMod>();
        if (json["Equipment"] is not JObject equipment)
        {
            return result;
        }

        foreach (var (slot, key) in WardrobeService.Slots)
        {
            if (equipment[key] is not JObject entry || (bool?)entry["Apply"] != true)
            {
                continue;
            }

            var itemId = (ulong?)entry["ItemId"] ?? 0;
            foreach (var piece in pieces.Where(p => p.Slot == slot && p.ItemId == itemId && itemId != 0))
            {
                foreach (var mod in piece.Mods)
                {
                    if (installed.Contains(mod.Directory) && !used.Contains(mod.Directory) && result.All(r => !string.Equals(r.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(mod);
                    }
                }
            }
        }

        return result;
    }

    private static bool IsMine(JObject json) =>
        string.Equals((string?)json["Description"], DesignBuilder.Folder, StringComparison.OrdinalIgnoreCase)
        || string.Equals((string?)json["Description"], FolderMigration.OldFolder, StringComparison.OrdinalIgnoreCase)
        || ((string?)json["FileSystemFolder"] ?? string.Empty).StartsWith(DesignBuilder.Folder, StringComparison.OrdinalIgnoreCase)
        || ((string?)json["FileSystemFolder"] ?? string.Empty).StartsWith(FolderMigration.OldFolder, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<(string File, JObject Json)> Designs()
    {
        var folder = plugin.Designs.DesignFolder();
        if (!Directory.Exists(folder))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            JObject? json;
            try
            {
                json = JObject.Parse(File.ReadAllText(file));
            }
            catch (Exception)
            {
                continue;
            }

            yield return (file, json);
        }
    }
}
