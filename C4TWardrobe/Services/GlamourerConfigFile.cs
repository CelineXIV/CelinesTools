using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Plugin;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class GlamourerConfigFile
{
    public const string AssociatedModsKey = "AlwaysApplyAssociatedMods";
    public const string AutomationKey = "EnableAutoDesigns";
    private readonly IDalamudPluginInterface pi;
    private readonly Dictionary<string, bool?> cached = new();
    private long nextRead;

    public GlamourerConfigFile(IDalamudPluginInterface pi)
    {
        this.pi = pi;
    }

    public bool RestartPending { get; private set; }

    private string FilePath => Path.Combine(pi.ConfigDirectory.Parent?.FullName ?? string.Empty, "Glamourer.json");

    public string AutomationFilePath => Path.Combine(pi.ConfigDirectory.Parent?.FullName ?? string.Empty, "Glamourer", "automation.json");

    public bool? AlwaysApplyAssociatedMods => Get(AssociatedModsKey);

    public bool? AutomationEnabled => Get(AutomationKey);

    public string? SetAlwaysApplyAssociatedMods(bool value) => Set(AssociatedModsKey, value);

    public string? SetAutomationEnabled(bool value) => Set(AutomationKey, value);

    public bool? Get(string key)
    {
        var now = Environment.TickCount64;
        if (now >= nextRead)
        {
            nextRead = now + 5000;
            var json = Read();
            if (json != null)
            {
                foreach (var name in new[] { AssociatedModsKey, AutomationKey })
                {
                    cached[name] = json[name]?.Value<bool>();
                }
            }
        }

        return cached.GetValueOrDefault(key);
    }

    public string? Set(string key, bool value)
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path))
            {
                return Loc.T("GlamourerMods.NoFile");
            }

            var text = File.ReadAllText(path);
            var json = JObject.Parse(text);
            File.WriteAllText(path + ".kitc4t.bak", text);
            json[key] = value;
            File.WriteAllText(path, json.ToString(Newtonsoft.Json.Formatting.Indented));
            cached[key] = value;
            RestartPending = true;
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private JObject? Read()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return JObject.Parse(reader.ReadToEnd());
        }
        catch (Exception)
        {
            return null;
        }
    }
}
