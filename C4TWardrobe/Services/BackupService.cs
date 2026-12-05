using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed record BackupEntry(string Path, DateTime Created, long Size, string Reason, int Pieces, int Profiles, int Designs);

internal sealed class BackupService : IDisposable
{
    private const int Keep = 14;
    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private long checkAt;
    private List<BackupEntry>? cache;

    public BackupService(Plugin plugin, IFramework framework, IPluginLog log)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.log = log;
        checkAt = Environment.TickCount64 + 60000;
        framework.Update += Tick;
    }

    public void Dispose() => framework.Update -= Tick;

    public string Folder => Path.Combine(plugin.PluginConfigDirectory, "backups");

    private void Tick(IFramework fw)
    {
        if (checkAt == 0 || Environment.TickCount64 < checkAt)
        {
            return;
        }

        checkAt = Environment.TickCount64 + 60L * 60 * 1000;
        if (!plugin.Configuration.BackupsEnabled)
        {
            return;
        }

        var newest = List().FirstOrDefault();
        if (newest == null || DateTime.Now - newest.Created > TimeSpan.FromHours(20))
        {
            Create(Loc.T("Backup.ReasonAuto"));
        }
    }

    public string? Create(string reason)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, "wardrobe-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
            var designs = OwnDesigns();
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Write(zip, "config.json", JsonConvert.SerializeObject(plugin.Configuration, Formatting.Indented));
                var index = new JObject();
                foreach (var (id, fullPath, json) in designs)
                {
                    Write(zip, "designs/" + id + ".json", json);
                    index[id.ToString()] = fullPath;
                }

                Write(zip, "designs.json", index.ToString());
                Write(zip, "info.json", new JObject
                {
                    ["Reason"] = reason,
                    ["Created"] = DateTime.Now.ToString("O"),
                    ["Pieces"] = plugin.Configuration.WardrobePieces.Count,
                    ["Profiles"] = plugin.Configuration.Profiles.Count,
                    ["Designs"] = designs.Count,
                }.ToString());
            }

            foreach (var old in List(true).Skip(Keep))
            {
                File.Delete(old.Path);
            }

            cache = null;
            return null;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Sicherung fehlgeschlagen.");
            return ex.Message;
        }
    }

    private List<(Guid Id, string FullPath, string Json)> OwnDesigns()
    {
        var result = new List<(Guid, string, string)>();
        if (plugin.GlamourerIpc.GetDesignList() is not { } list)
        {
            return result;
        }

        var folder = plugin.Designs.DesignFolder();
        foreach (var (id, info) in list)
        {
            var path = FolderMigration.Renamed(info.FullPath);
            if (!path.StartsWith(DesignBuilder.Folder + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var file = Path.Combine(folder, id + ".json");
            if (File.Exists(file))
            {
                result.Add((id, info.FullPath, File.ReadAllText(file)));
            }
        }

        return result;
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        using var writer = new StreamWriter(stream);
        writer.Write(text);
    }

    private static string? Read(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry == null)
        {
            return null;
        }

        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    public IReadOnlyList<BackupEntry> List(bool force = false)
    {
        if (cache != null && !force)
        {
            return cache;
        }

        var result = new List<BackupEntry>();
        if (Directory.Exists(Folder))
        {
            foreach (var file in Directory.EnumerateFiles(Folder, "wardrobe-*.zip"))
            {
                try
                {
                    using var zip = ZipFile.OpenRead(file);
                    var info = JObject.Parse(Read(zip, "info.json") ?? "{}");
                    result.Add(new BackupEntry(file, File.GetCreationTime(file), new FileInfo(file).Length, (string?)info["Reason"] ?? string.Empty, (int?)info["Pieces"] ?? 0, (int?)info["Profiles"] ?? 0, (int?)info["Designs"] ?? 0));
                }
                catch (Exception)
                {
                }
            }
        }

        cache = result.OrderByDescending(b => b.Created).ToList();
        return cache;
    }

    public string? Restore(BackupEntry backup)
    {
        try
        {
            Create(Loc.T("Backup.ReasonBeforeRestore"));
            using var zip = ZipFile.OpenRead(backup.Path);
            var config = Read(zip, "config.json");
            if (config == null)
            {
                return Loc.T("Backup.Broken");
            }

            JsonConvert.PopulateObject(config, plugin.Configuration, new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });

            var restored = 0;
            var current = plugin.GlamourerIpc.GetDesignList();
            if (current != null && Read(zip, "designs.json") is { } indexText)
            {
                foreach (var (key, value) in JObject.Parse(indexText))
                {
                    if (!Guid.TryParse(key, out var id) || current.ContainsKey(id) || Read(zip, "designs/" + key + ".json") is not { } json)
                    {
                        continue;
                    }

                    if (plugin.Designs.AddRaw(JObject.Parse(json), FolderMigration.Renamed((string?)value ?? DesignBuilder.Folder)) is { } created)
                    {
                        plugin.WardrobeCare.MovePreviews(id, created);
                        plugin.RemapDesign(id, created);
                        restored++;
                    }
                }
            }

            WardrobePiece.ActiveBody = null;
            plugin.Profiles.SyncActiveBody();
            plugin.SaveConfigurationNow();
            plugin.Profiles.DesignsChanged?.Invoke();
            cache = null;
            return Loc.T("Backup.Restored", restored);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Wiederherstellung fehlgeschlagen.");
            return ex.Message;
        }
    }
}
