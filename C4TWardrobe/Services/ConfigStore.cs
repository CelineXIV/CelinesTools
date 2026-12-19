using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class ConfigStore
{
    private const string FileName = "daten.json";

    private static readonly JsonSerializerSettings WriteSettings = new()
    {
        TypeNameHandling = TypeNameHandling.Objects,
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        Formatting = Formatting.Indented,
    };

    private readonly IDalamudPluginInterface pi;
    private readonly IPluginLog log;

    public ConfigStore(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.pi = pi;
        this.log = log;
    }

    private string Folder => pi.ConfigDirectory.FullName;

    private string DataPath => Path.Combine(Folder, FileName);

    private string BackupPath => DataPath + ".bak";

    private string TempPath => DataPath + ".tmp";

    public bool SaveBlocked { get; private set; }

    public Configuration Load(out bool migrated)
    {
        migrated = false;
        if (File.Exists(DataPath))
        {
            if (Read(DataPath) is { } config)
            {
                return config;
            }

            log.Error("[C4T Wardrobe] " + FileName + " ist beschädigt oder nicht lesbar, versuche " + FileName + ".bak.");
            Preserve(DataPath);
            if (File.Exists(BackupPath) && Read(BackupPath) is { } backup)
            {
                log.Warning("[C4T Wardrobe] Daten aus " + FileName + ".bak geladen.");
                return backup;
            }

            if (pi.ConfigFile.Exists && Read(pi.ConfigFile.FullName) is { } old)
            {
                log.Warning("[C4T Wardrobe] Daten aus der alten " + pi.ConfigFile.Name + " geladen.");
                return old;
            }

            log.Error("[C4T Wardrobe] Keine lesbaren Daten gefunden. Speichern ist gesperrt, damit nichts überschrieben wird.");
            SaveBlocked = true;
            return new Configuration();
        }

        migrated = true;
        Configuration? legacy = null;
        try
        {
            legacy = pi.GetPluginConfig() as Configuration;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Alte " + pi.ConfigFile.Name + " konnte nicht gelesen werden.");
        }

        return legacy ?? KitImport.Load(pi, log) ?? new Configuration();
    }

    private readonly object writeLock = new();
    private long saveSequence;
    private long writtenSequence;

    public void Save(Configuration config, bool background = false)
    {
        if (SaveBlocked)
        {
            return;
        }

        string json;
        try
        {
            json = JsonConvert.SerializeObject(config, WriteSettings);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[C4T Wardrobe] Daten konnten nicht gespeichert werden.");
            return;
        }

        var sequence = Interlocked.Increment(ref saveSequence);
        if (background)
        {
            Task.Run(() => Write(json, sequence));
        }
        else
        {
            Write(json, sequence);
        }
    }

    private void Write(string json, long sequence)
    {
        lock (writeLock)
        {
            if (sequence < writtenSequence)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(TempPath, json);
                if (File.Exists(DataPath))
                {
                    File.Copy(DataPath, BackupPath, true);
                }

                File.Move(TempPath, DataPath, true);
                writtenSequence = sequence;
            }
            catch (Exception ex)
            {
                log.Error(ex, "[C4T Wardrobe] Daten konnten nicht gespeichert werden.");
            }
        }
    }

    private Configuration? Read(string path)
    {
        try
        {
            var json = JObject.Parse(File.ReadAllText(path));
            foreach (var type in json.Descendants().OfType<JProperty>().Where(p => p.Name == "$type").ToList())
            {
                type.Remove();
            }

            return json.ToObject<Configuration>();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Datei konnte nicht gelesen werden: " + path);
            return null;
        }
    }

    private void Preserve(string path)
    {
        try
        {
            File.Copy(path, path + ".kaputt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Beschädigte Datei konnte nicht gesichert werden.");
        }
    }
}
