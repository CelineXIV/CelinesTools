using System;
using System.Collections.Generic;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;

namespace C4TChat.Services;

internal sealed class GameSoundTakeover : IDisposable
{
    private readonly record struct Pair(string Name, UiConfigOption Toggle, UiConfigOption Type, ChatCategory? Category, int Shell = 0);

    private static readonly Pair[] Pairs =
    {
        new("Tell", UiConfigOption.IsLogTell, UiConfigOption.LogTell, null),
        new("Party", UiConfigOption.IsLogParty, UiConfigOption.LogParty, ChatCategory.Party),
        new("Alliance", UiConfigOption.IsLogAlliance, UiConfigOption.LogAlliance, ChatCategory.Alliance),
        new("Fc", UiConfigOption.IsLogFc, UiConfigOption.LogFc, ChatCategory.FreeCompany),
        new("PvpTeam", UiConfigOption.IsLogPvpTeam, UiConfigOption.LogPvpTeam, ChatCategory.PvpTeam),
        new("Ls1", UiConfigOption.IsLogLs1, UiConfigOption.LogLs1, ChatCategory.Linkshell, 1),
        new("Ls2", UiConfigOption.IsLogLs2, UiConfigOption.LogLs2, ChatCategory.Linkshell, 2),
        new("Ls3", UiConfigOption.IsLogLs3, UiConfigOption.LogLs3, ChatCategory.Linkshell, 3),
        new("Ls4", UiConfigOption.IsLogLs4, UiConfigOption.LogLs4, ChatCategory.Linkshell, 4),
        new("Ls5", UiConfigOption.IsLogLs5, UiConfigOption.LogLs5, ChatCategory.Linkshell, 5),
        new("Ls6", UiConfigOption.IsLogLs6, UiConfigOption.LogLs6, ChatCategory.Linkshell, 6),
        new("Ls7", UiConfigOption.IsLogLs7, UiConfigOption.LogLs7, ChatCategory.Linkshell, 7),
        new("Ls8", UiConfigOption.IsLogLs8, UiConfigOption.LogLs8, ChatCategory.Linkshell, 8),
        new("Beginner", UiConfigOption.IsLogBeginner, UiConfigOption.LogBeginner, ChatCategory.NoviceNetwork),
        new("Cwls1", UiConfigOption.IsLogCwls, UiConfigOption.LogCwls, ChatCategory.CrossWorldLinkshell, 1),
        new("Cwls2", UiConfigOption.IsLogCwls2, UiConfigOption.LogCwls2, ChatCategory.CrossWorldLinkshell, 2),
        new("Cwls3", UiConfigOption.IsLogCwls3, UiConfigOption.LogCwls3, ChatCategory.CrossWorldLinkshell, 3),
        new("Cwls4", UiConfigOption.IsLogCwls4, UiConfigOption.LogCwls4, ChatCategory.CrossWorldLinkshell, 4),
        new("Cwls5", UiConfigOption.IsLogCwls5, UiConfigOption.LogCwls5, ChatCategory.CrossWorldLinkshell, 5),
        new("Cwls6", UiConfigOption.IsLogCwls6, UiConfigOption.LogCwls6, ChatCategory.CrossWorldLinkshell, 6),
        new("Cwls7", UiConfigOption.IsLogCwls7, UiConfigOption.LogCwls7, ChatCategory.CrossWorldLinkshell, 7),
        new("Cwls8", UiConfigOption.IsLogCwls8, UiConfigOption.LogCwls8, ChatCategory.CrossWorldLinkshell, 8),
    };

    private readonly Plugin plugin;
    private readonly IGameConfig gameConfig;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IPluginLog log;
    private readonly IPlayerState playerState;
    private DateTime nextCheck = DateTime.MinValue;
    private ulong activeCharacter;

    public GameSoundTakeover(Plugin plugin, IGameConfig gameConfig, IFramework framework, IClientState clientState, IPlayerState playerState, IPluginLog log)
    {
        this.plugin = plugin;
        this.gameConfig = gameConfig;
        this.framework = framework;
        this.clientState = clientState;
        this.log = log;
        this.playerState = playerState;
        framework.Update += OnUpdate;
        clientState.Logout += OnLogout;
    }

    public int SuppressedCount { get; private set; }

    public void CheckNow() => nextCheck = DateTime.MinValue;

    private bool Wanted => plugin.Configuration.ReplaceGameChatSounds && plugin.Configuration.PlaySounds;

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        if (now < nextCheck)
        {
            return;
        }

        nextCheck = now.AddSeconds(2);
        if (!clientState.IsLoggedIn || playerState.ContentId == 0)
        {
            return;
        }

        try
        {
            var cid = playerState.ContentId;
            activeCharacter = cid;
            if (Wanted)
            {
                Suppress(cid);
            }
            else
            {
                Restore(cid, true);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Game sound takeover failed");
        }
    }

    private void Suppress(ulong cid)
    {
        var config = plugin.Configuration;
        var key = cid.ToString();
        config.SavedGameChatSounds.TryGetValue(key, out var saved);
        var changed = false;
        var count = 0;

        foreach (var pair in Pairs)
        {
            if (!gameConfig.TryGet(pair.Toggle, out bool on))
            {
                continue;
            }

            if (on)
            {
                gameConfig.TryGet(pair.Type, out uint type);
                saved ??= new Dictionary<string, uint>();
                if (!saved.ContainsKey(pair.Name))
                {
                    Import(config, pair, (int)Math.Clamp(type + 1, 1, 16));
                }

                saved[pair.Name] = type;
                gameConfig.Set(pair.Toggle, false);
                changed = true;
            }

            if (saved != null && saved.ContainsKey(pair.Name))
            {
                count++;
            }
        }

        SuppressedCount = count;
        if (changed && saved != null)
        {
            config.SavedGameChatSounds[key] = saved;
            plugin.SaveConfiguration();
        }
    }

    private void Import(Configuration config, Pair pair, int effect)
    {
        if (pair.Shell > 0)
        {
            var state = plugin.GetCharacterState();
            var shells = pair.Category == ChatCategory.CrossWorldLinkshell ? state.CrossWorldLinkshellSounds : state.LinkshellSounds;
            if (!shells.TryGetValue(pair.Shell, out var shellSetting))
            {
                shellSetting = new ChannelSoundSetting();
                shells[pair.Shell] = shellSetting;
            }

            if (!shellSetting.Enabled)
            {
                shellSetting.Enabled = true;
                shellSetting.SoundEffect = effect;
            }

            return;
        }

        if (pair.Category is not { } cat)
        {
            if (!config.WhisperSoundEnabled)
            {
                config.WhisperSoundEnabled = true;
                config.WhisperSoundEffect = effect;
            }

            return;
        }

        if (!config.ChannelSounds.TryGetValue(cat, out var setting))
        {
            setting = new ChannelSoundSetting();
            config.ChannelSounds[cat] = setting;
        }

        if (!setting.Enabled)
        {
            setting.Enabled = true;
            setting.SoundEffect = effect;
        }
    }

    private void Restore(ulong cid, bool forget)
    {
        var config = plugin.Configuration;
        var key = cid.ToString();
        SuppressedCount = 0;
        if (!config.SavedGameChatSounds.TryGetValue(key, out var saved) || saved.Count == 0)
        {
            return;
        }

        foreach (var pair in Pairs)
        {
            if (saved.TryGetValue(pair.Name, out var type))
            {
                gameConfig.Set(pair.Type, type);
                gameConfig.Set(pair.Toggle, true);
            }
        }

        if (forget)
        {
            config.SavedGameChatSounds.Remove(key);
            plugin.SaveConfiguration();
        }
    }

    private void OnLogout(int type, int code)
    {
        try
        {
            if (activeCharacter != 0)
            {
                Restore(activeCharacter, false);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Game sound restore on logout failed");
        }

        activeCharacter = 0;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        clientState.Logout -= OnLogout;
        try
        {
            if (activeCharacter != 0 && clientState.IsLoggedIn)
            {
                Restore(activeCharacter, false);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Game sound restore on unload failed");
        }
    }
}
