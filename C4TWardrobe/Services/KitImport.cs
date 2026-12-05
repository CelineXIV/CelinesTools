using System;
using System.IO;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal static class KitImport
{
    public const string ExportFile = "KitC4T.wardrobe-export.json";

    private static string? ConfigRoot(IDalamudPluginInterface pi) => pi.ConfigFile.DirectoryName;

    public static Configuration? Load(IDalamudPluginInterface pi, IPluginLog log)
    {
        if (ConfigRoot(pi) is not { } root)
        {
            return null;
        }

        foreach (var name in new[] { ExportFile, "KitC4T.json" })
        {
            var path = Path.Combine(root, name);
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                var json = JObject.Parse(File.ReadAllText(path));
                if (json["WardrobePieces"] == null && json["Profiles"] == null && json["OutfitRules"] == null && json["LookParts"] == null)
                {
                    continue;
                }

                foreach (var type in json.Descendants().OfType<JProperty>().Where(p => p.Name == "$type").ToList())
                {
                    type.Remove();
                }

                var config = json.ToObject<Configuration>();
                if (config != null)
                {
                    config.ImportedFromKit = false;
                    log.Information("[C4T Wardrobe] Daten aus KitC4T übernommen (" + name + ").");
                    return config;
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[C4T Wardrobe] KitC4T-Daten konnten nicht gelesen werden: " + name);
            }
        }

        return null;
    }

    public static void CopyFiles(IDalamudPluginInterface pi, IPluginLog log)
    {
        if (ConfigRoot(pi) is not { } root)
        {
            return;
        }

        var source = Path.Combine(root, "KitC4T");
        var target = pi.ConfigDirectory.FullName;
        foreach (var folder in new[] { "GlamourerPreviews", "design-backups" })
        {
            var from = Path.Combine(source, folder);
            var to = Path.Combine(target, folder);
            if (!Directory.Exists(from))
            {
                continue;
            }

            try
            {
                Copy(from, to);
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[C4T Wardrobe] Bilder aus KitC4T konnten nicht kopiert werden.");
            }
        }
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            var dest = Path.Combine(to, Path.GetFileName(file));
            if (!File.Exists(dest))
            {
                File.Copy(file, dest);
            }
        }

        foreach (var dir in Directory.EnumerateDirectories(from))
        {
            Copy(dir, Path.Combine(to, Path.GetFileName(dir)));
        }
    }
}
