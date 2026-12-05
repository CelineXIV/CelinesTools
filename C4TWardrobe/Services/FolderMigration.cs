using System;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class FolderMigration : IDisposable
{
    public const string OldFolder = "KitC4T";

    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private long nextTry;
    private int attempts;

    public FolderMigration(Plugin plugin, IFramework framework, IPluginLog log)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.log = log;
        nextTry = Environment.TickCount64 + 5000;
        framework.Update += Tick;
    }

    public void Dispose() => framework.Update -= Tick;

    private static bool IsOld(string path) => path.Equals(OldFolder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(OldFolder + "/", StringComparison.OrdinalIgnoreCase);

    public static string Renamed(string path) => IsOld(path) ? DesignBuilder.Folder + path[OldFolder.Length..] : path;

    private void Tick(IFramework fw)
    {
        var config = plugin.Configuration;
        if (config.GlamourerFolderMigrated || Environment.TickCount64 < nextTry)
        {
            return;
        }

        nextTry = Environment.TickCount64 + 10000;
        if (plugin.GlamourerIpc.GetDesignList() is not { } list)
        {
            return;
        }

        if (++attempts > 3)
        {
            config.GlamourerFolderMigrated = true;
            plugin.SaveConfiguration();
            return;
        }

        var folder = plugin.Designs.DesignFolder();
        var failed = 0;
        var moved = 0;
        foreach (var (id, info) in list.Where(d => IsOld(d.Value.FullPath)).ToList())
        {
            try
            {
                var file = Path.Combine(folder, id + ".json");
                if (!File.Exists(file))
                {
                    failed++;
                    continue;
                }

                var json = JObject.Parse(File.ReadAllText(file));
                if (json["Description"] is { Type: JTokenType.String } description && ((string?)description ?? string.Empty).StartsWith(OldFolder, StringComparison.Ordinal))
                {
                    json["Description"] = DesignBuilder.Folder + ((string)description!)[OldFolder.Length..];
                }

                if (json["FileSystemFolder"] is { Type: JTokenType.String } fs)
                {
                    json["FileSystemFolder"] = Renamed((string)fs!);
                }

                if (plugin.Designs.AddRaw(json, Renamed(info.FullPath)) is not { } created)
                {
                    failed++;
                    continue;
                }

                plugin.Designs.Delete(id);
                plugin.WardrobeCare.MovePreviews(id, created);
                plugin.RemapDesign(id, created);
                if (plugin.WornDesign == id)
                {
                    plugin.WornDesign = created;
                }

                moved++;
            }
            catch (Exception ex)
            {
                failed++;
                log.Warning(ex, "[C4T Wardrobe] Design konnte nicht in den neuen Ordner verschoben werden.");
            }
        }

        foreach (var trashed in config.DesignTrash)
        {
            trashed.FullPath = Renamed(trashed.FullPath);
        }

        if (failed == 0)
        {
            config.GlamourerFolderMigrated = true;
        }

        plugin.SaveConfiguration();
        if (moved > 0)
        {
            log.Information($"[C4T Wardrobe] {moved} Designs von \"{OldFolder}\" nach \"{DesignBuilder.Folder}\" verschoben.");
            plugin.Profiles.DesignsChanged?.Invoke();
        }
    }
}
