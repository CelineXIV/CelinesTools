using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace C4TChat.Services;

internal sealed class ProfileService
{
    private const string SharePrefix = "C4TProfile1:";

    internal static readonly HashSet<string> ExcludedProperties = new(StringComparer.Ordinal)
    {
        nameof(Configuration.LastSeenChangelog),
        nameof(Configuration.Version),
        nameof(Configuration.Characters),
        nameof(Configuration.WebClientAuthCode),
        nameof(Configuration.WebClientAuthStore),
        nameof(Configuration.WebClientSessions),
        nameof(Configuration.Snippets),
        nameof(Configuration.HiddenPlayers),
        nameof(Configuration.PlayerNotes),
        nameof(Configuration.Bookmarks),
        nameof(Configuration.FavoritePlayers),
        nameof(Configuration.PlayerBirthdays),
        nameof(Configuration.PlayerAnniversaries),
        nameof(Configuration.LastDateNoticeDay),
        nameof(Configuration.TrustedLinkHosts),
        nameof(Configuration.CustomAvatars),
        nameof(Configuration.CustomAvatarCrops),
        nameof(Configuration.PlayerNicknames),
        nameof(Configuration.WhisperColours),
        nameof(Configuration.WhisperTabBackgroundColours),
        nameof(Configuration.WhisperMediaHidden),
        nameof(Configuration.FriendGroupNames),
        nameof(Configuration.KnownCharacters),
        nameof(Configuration.ToolbarFlatIntroduced),
        nameof(Configuration.SetupMode),
        nameof(Configuration.Profiles),
        nameof(Configuration.ActiveProfileId),
        nameof(Configuration.BaseProfileData),
    };

    private static readonly JsonSerializerSettings ApplySettings = new() { ObjectCreationHandling = ObjectCreationHandling.Replace };

    private readonly Plugin plugin;
    private string? undoData;
    private SetupMode undoMode;
    private Guid? undoProfileId;

    public ProfileService(Plugin plugin)
    {
        this.plugin = plugin;
    }

    private Configuration Config => plugin.Configuration;

    public bool CanUndo => undoData != null;

    public ChatProfile? ActiveProfile =>
        Config.SetupMode == SetupMode.Custom && Config.ActiveProfileId is { } id
            ? Config.Profiles.FirstOrDefault(p => p.Id == id)
            : null;

    public string Capture()
    {
        var json = JObject.FromObject(Config);
        foreach (var name in ExcludedProperties)
        {
            json.Remove(name);
        }

        return json.ToString(Formatting.None);
    }

    public bool HasUnsavedChanges(ChatProfile profile)
    {
        try
        {
            return !JToken.DeepEquals(JObject.Parse(profile.Data), JObject.Parse(Capture()));
        }
        catch (JsonException)
        {
            return true;
        }
    }

    public ChatProfile Create(string name)
    {
        var profile = new ChatProfile
        {
            Name = UniqueName(string.IsNullOrWhiteSpace(name) ? Loc.T("Setup.DefaultProfileName") : name.Trim()),
            Data = Capture(),
            SavedAt = DateTime.Now,
        };
        Config.Profiles.Add(profile);
        plugin.SaveConfiguration();
        return profile;
    }

    public ChatProfile Duplicate(ChatProfile source)
    {
        var data = source == ActiveProfile ? Capture() : source.Data;
        var copy = new ChatProfile
        {
            Name = UniqueName(Loc.T("Setup.CopyName", source.Name)),
            Data = data,
            SavedAt = DateTime.Now,
        };
        Config.Profiles.Insert(Config.Profiles.IndexOf(source) + 1, copy);
        plugin.SaveConfiguration();
        return copy;
    }

    public void Rename(ChatProfile profile, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        profile.Name = name.Trim();
        plugin.SaveConfiguration();
    }

    public void SaveActive()
    {
        if (ActiveProfile is not { } profile)
        {
            return;
        }

        profile.Data = Capture();
        profile.SavedAt = DateTime.Now;
        plugin.SaveConfiguration();
    }

    public void Delete(ChatProfile profile)
    {
        if (profile == ActiveProfile)
        {
            Config.BaseProfileData = Capture();
            Config.SetupMode = ModeOf(Config.Layout);
            Config.ActiveProfileId = null;
        }

        Config.Profiles.Remove(profile);
        if (Config.ActiveProfileId == profile.Id)
        {
            Config.ActiveProfileId = null;
        }

        plugin.SaveConfiguration();
    }

    public void Move(ChatProfile profile, int direction)
    {
        var index = Config.Profiles.IndexOf(profile);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= Config.Profiles.Count)
        {
            return;
        }

        Config.Profiles.RemoveAt(index);
        Config.Profiles.Insert(target, profile);
        plugin.SaveConfiguration();
    }

    public void UseDesign(ChatLayout layout)
    {
        var target = ModeOf(layout);
        if (Config.SetupMode == target)
        {
            return;
        }

        RememberUndo();
        StoreLiveState();
        if (Config.SetupMode == SetupMode.Custom && Config.BaseProfileData is { } baseData)
        {
            Apply(baseData);
        }

        Config.Layout = layout;
        Config.SetupMode = target;
        plugin.OnProfileApplied();
    }

    public void Activate(ChatProfile profile)
    {
        if (profile == ActiveProfile)
        {
            return;
        }

        RememberUndo();
        StoreLiveState();
        Apply(profile.Data);
        Config.SetupMode = SetupMode.Custom;
        Config.ActiveProfileId = profile.Id;
        profile.Data = Capture();
        plugin.OnProfileApplied();
    }

    public void Undo()
    {
        if (undoData == null)
        {
            return;
        }

        StoreLiveState();
        Apply(undoData);
        Config.SetupMode = undoMode;
        Config.ActiveProfileId = undoProfileId;
        undoData = null;
        plugin.OnProfileApplied();
    }

    public void SetLayout(ChatLayout layout)
    {
        if (Config.Layout == layout)
        {
            return;
        }

        Config.Layout = layout;
        if (Config.SetupMode != SetupMode.Custom)
        {
            Config.SetupMode = ModeOf(layout);
        }

        plugin.OnProfileApplied();
    }

    public static SetupMode ModeOf(ChatLayout layout) => layout switch
    {
        ChatLayout.Modern => SetupMode.Modern,
        ChatLayout.Minimal => SetupMode.Minimal,
        _ => SetupMode.Classic,
    };

    public void SetColorDesign(ChatDesign design)
    {
        if (Config.Design == design)
        {
            return;
        }

        Config.Design = design;
        plugin.InvalidateChatLayout();
        plugin.SaveConfiguration();
    }

    public string Share(ChatProfile profile)
    {
        var payload = new JObject
        {
            ["Name"] = profile.Name,
            ["Data"] = profile == ActiveProfile ? Capture() : profile.Data,
        };
        return SharePrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.ToString(Formatting.None)));
    }

    public ChatProfile? ImportShared(string text)
    {
        text = text.Trim();
        if (!text.StartsWith(SharePrefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var payload = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(text[SharePrefix.Length..])));
            var data = JObject.Parse(payload.Value<string>("Data") ?? string.Empty);
            foreach (var name in ExcludedProperties)
            {
                data.Remove(name);
            }

            if (data[nameof(Configuration.ChatTabs)] == null)
            {
                return null;
            }

            var profile = new ChatProfile
            {
                Name = UniqueName(payload.Value<string>("Name") is { Length: > 0 } sharedName ? sharedName : Loc.T("Setup.DefaultProfileName")),
                Data = data.ToString(Formatting.None),
                SavedAt = DateTime.Now,
            };
            Config.Profiles.Add(profile);
            plugin.SaveConfiguration();
            return profile;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public static ChatLayout LayoutOf(ChatProfile profile)
    {
        try
        {
            return JObject.Parse(profile.Data)[nameof(Configuration.Layout)]?.ToString() switch
            {
                "1" or "Modern" => ChatLayout.Modern,
                "2" or "Minimal" => ChatLayout.Minimal,
                _ => ChatLayout.Classic,
            };
        }
        catch (JsonException)
        {
            return ChatLayout.Classic;
        }
    }

    public static int TabCountOf(ChatProfile profile)
    {
        try
        {
            return JObject.Parse(profile.Data)[nameof(Configuration.ChatTabs)] is JArray tabs ? tabs.Count : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private void StoreLiveState()
    {
        if (ActiveProfile is { } profile)
        {
            profile.Data = Capture();
            profile.SavedAt = DateTime.Now;
        }
        else
        {
            Config.BaseProfileData = Capture();
        }
    }

    private void RememberUndo()
    {
        undoData = Capture();
        undoMode = Config.SetupMode;
        undoProfileId = Config.ActiveProfileId;
    }

    private void Apply(string data)
    {
        var json = JObject.Parse(data);
        foreach (var name in ExcludedProperties)
        {
            json.Remove(name);
        }

        using var reader = json.CreateReader();
        JsonSerializer.Create(ApplySettings).Populate(reader, Config);
    }

    private string UniqueName(string name)
    {
        var candidate = name;
        var n = 2;
        while (Config.Profiles.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{name} ({n++})";
        }

        return candidate;
    }
}
