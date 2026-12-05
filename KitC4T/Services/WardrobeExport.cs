using System;
using System.IO;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace KitC4T.Services;

internal static class WardrobeExport
{
    private const string ExportFile = "KitC4T.wardrobe-export.json";

    public static void Run(IDalamudPluginInterface pi, IPluginLog log)
    {
        try
        {
            var config = pi.ConfigFile;
            if (config.DirectoryName is not { } root || !config.Exists)
            {
                return;
            }

            var target = Path.Combine(root, ExportFile);
            if (File.Exists(target))
            {
                return;
            }

            var text = File.ReadAllText(config.FullName);
            if (!text.Contains("\"WardrobePieces\"", StringComparison.Ordinal) && !text.Contains("\"OutfitRules\"", StringComparison.Ordinal) && !text.Contains("\"LookParts\"", StringComparison.Ordinal))
            {
                return;
            }

            File.WriteAllText(target, text);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[KitC4T] Kleiderschrank-Daten konnten nicht für C4T Wardrobe gesichert werden.");
        }
    }
}
