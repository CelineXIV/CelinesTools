using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class HonorificService : IDisposable
{
    private readonly Plugin plugin;
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IPluginLog log;
    private List<HonorificTitle> active = new();
    private int seconds;
    private int index;
    private long nextSwitch;
    private bool assigned;
    private long availableAt;
    private bool available;
    private long reapplyAt;

    public HonorificService(Plugin plugin, IDalamudPluginInterface pi, IFramework framework, IClientState clientState, IObjectTable objectTable, IPluginLog log)
    {
        this.plugin = plugin;
        this.pi = pi;
        this.framework = framework;
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.log = log;
        framework.Update += Tick;
        clientState.Login += OnLogin;
        try
        {
            pi.GetIpcSubscriber<object>("Honorific.Ready").Subscribe(OnReady);
        }
        catch (Exception)
        {
        }

        reapplyAt = Environment.TickCount64 + 4000;
        MoveTitles();
    }

    private void MoveTitles()
    {
        var config = plugin.Configuration;
        if (config.TitlesOnCharacters)
        {
            return;
        }

        config.TitlesOnCharacters = true;
        foreach (var profile in config.Profiles.Where(p => p.Titles.Count > 0))
        {
            var owner = OwnerOf(profile);
            if (owner == null)
            {
                owner = new WardrobeCharacter { Name = profile.Name };
                config.Characters.Add(owner);
                profile.Character = owner.Id;
            }

            if (owner.Titles.Count == 0)
            {
                owner.Titles.AddRange(profile.Titles);
                owner.TitleSeconds = profile.TitleSeconds;
                owner.TitleRandom = profile.TitleRandom;
                owner.TitleRotate = profile.TitleRotate;
                owner.TitleActive = profile.TitleActive;
            }

            profile.Titles.Clear();
        }

        plugin.SaveConfiguration();
    }

    public void Dispose()
    {
        framework.Update -= Tick;
        clientState.Login -= OnLogin;
        try
        {
            pi.GetIpcSubscriber<object>("Honorific.Ready").Unsubscribe(OnReady);
        }
        catch (Exception)
        {
        }

        Clear();
    }

    public bool Available
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - availableAt > 3000)
            {
                availableAt = now;
                try
                {
                    var (major, _) = pi.GetIpcSubscriber<(uint, uint)>("Honorific.ApiVersion").InvokeFunc();
                    available = major == 3;
                }
                catch (Exception)
                {
                    available = false;
                }
            }

            return available;
        }
    }

    public string? CurrentTitle => assigned && active.Count > 0 ? active[index % active.Count].Title : null;

    private void OnLogin() => reapplyAt = Environment.TickCount64 + 4000;

    private void OnReady() => reapplyAt = Environment.TickCount64 + 1500;

    public WardrobeCharacter? OwnerOf(WardrobeProfile? profile) => profile?.Character is { } id ? plugin.Configuration.Characters.Find(c => c.Id == id) : null;

    public void Apply(WardrobeProfile? profile) => Apply(OwnerOf(profile));

    public void Apply(WardrobeCharacter? owner)
    {
        var profile = owner;
        var titles = owner?.Titles.Where(t => !string.IsNullOrWhiteSpace(t.Title)).ToList() ?? new List<HonorificTitle>();
        if (titles.Count == 0)
        {
            active = new List<HonorificTitle>();
            Clear();
            return;
        }

        if (!profile!.TitleRotate && titles.Count > 1)
        {
            titles = new List<HonorificTitle> { titles[Math.Clamp(profile.TitleActive, 0, titles.Count - 1)] };
        }

        active = titles;
        seconds = Math.Max(3, profile.TitleSeconds);
        index = profile.TitleRandom && titles.Count > 1 ? Random.Shared.Next(titles.Count) : 0;
        Send(active[index]);
        nextSwitch = Environment.TickCount64 + seconds * 1000L;
    }

    public void Clear()
    {
        if (!assigned)
        {
            return;
        }

        assigned = false;
        try
        {
            pi.GetIpcSubscriber<int, object>("Honorific.ClearCharacterTitle").InvokeAction(0);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Honorific-Titel konnte nicht entfernt werden.");
        }
    }

    private void Send(HonorificTitle title)
    {
        if (objectTable.LocalPlayer == null || !Available)
        {
            return;
        }

        try
        {
            var json = JsonConvert.SerializeObject(new
            {
                title.Title,
                title.IsPrefix,
                IsOriginal = false,
                title.Color,
                title.Glow,
                title.Color3,
                title.GradientColourSet,
                title.GradientAnimationStyle,
            });
            pi.GetIpcSubscriber<int, string, object>("Honorific.SetCharacterTitle").InvokeAction(0, json);
            assigned = true;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Honorific-Titel konnte nicht gesetzt werden.");
        }
    }

    private void Tick(IFramework fw)
    {
        var now = Environment.TickCount64;
        if (reapplyAt != 0 && now >= reapplyAt && objectTable.LocalPlayer != null)
        {
            reapplyAt = 0;
            if (OwnerOf(plugin.Profiles.Active) is { Titles.Count: > 0 } owner)
            {
                Apply(owner);
            }
        }

        if (active.Count < 2 || now < nextSwitch || objectTable.LocalPlayer == null)
        {
            return;
        }

        nextSwitch = now + seconds * 1000L;
        var profileRandom = OwnerOf(plugin.Profiles.Active)?.TitleRandom == true;
        if (profileRandom && active.Count > 2)
        {
            var next = index;
            while (next == index)
            {
                next = Random.Shared.Next(active.Count);
            }

            index = next;
        }
        else
        {
            index = (index + 1) % active.Count;
        }

        Send(active[index]);
    }

    private bool supporter;
    private long supporterAt;

    public bool IsSupporter()
    {
        var now = Environment.TickCount64;
        if (now - supporterAt < 5000)
        {
            return supporter;
        }

        supporterAt = now;
        try
        {
            var path = Path.Combine(pi.ConfigFile.DirectoryName ?? string.Empty, "Honorific.json");
            supporter = File.Exists(path) && (bool?)JObject.Parse(File.ReadAllText(path))["IsSupporter"] == true;
        }
        catch (Exception)
        {
            supporter = false;
        }

        return supporter;
    }

    public List<HonorificTitle> SavedTitles()
    {
        var result = new List<HonorificTitle>();
        if (objectTable.LocalPlayer is not { } me)
        {
            return result;
        }

        var name = me.Name.TextValue;
        var world = me.HomeWorld.RowId;
        try
        {
            var path = Path.Combine(pi.ConfigFile.DirectoryName ?? string.Empty, "Honorific.json");
            if (File.Exists(path))
            {
                var json = JObject.Parse(File.ReadAllText(path));
                if (json["WorldCharacterDictionary"]?[world.ToString()]?[name] is JObject character)
                {
                    var custom = character["CustomTitles"] as JArray ?? character["CustomTitles"]?["$values"] as JArray;
                    foreach (var token in new[] { character["DefaultTitle"] }.Concat(custom?.Children() ?? Enumerable.Empty<JToken>()))
                    {
                        if (token is JObject entry && ((string?)entry["Title"])?.Trim() is { Length: > 0 } text && (bool?)entry["IsOriginal"] != true)
                        {
                            result.Add(new HonorificTitle
                            {
                                Title = text,
                                IsPrefix = (bool?)entry["IsPrefix"] ?? false,
                                Color = ReadVector(entry["Color"]),
                                Glow = ReadVector(entry["Glow"]),
                                Color3 = ReadVector(entry["Color3"]),
                                GradientColourSet = (int?)entry["GradientColourSet"],
                                GradientAnimationStyle = entry["GradientAnimationStyle"] is { Type: JTokenType.Integer } style ? (int)style : null,
                            });
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Honorific-Titel konnten nicht gelesen werden.");
        }

        return result.GroupBy(t => (t.Title, t.IsPrefix)).Select(g => g.First()).ToList();
    }

    private static Vector3? ReadVector(JToken? token) => token is JObject v && v["X"] != null
        ? new Vector3((float?)v["X"] ?? 0f, (float?)v["Y"] ?? 0f, (float?)v["Z"] ?? 0f)
        : null;
}
