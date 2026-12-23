using System;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TChat.Services;

namespace C4TChat.Windows.SettingsPages;

internal sealed class SoundsPage
{
    private readonly Plugin plugin;

    public SoundsPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var config = plugin.Configuration;

        var playSounds = config.PlaySounds;
        if (ImGui.Checkbox(Loc.T("Settings.PlaySounds"), ref playSounds))
        {
            config.PlaySounds = playSounds;
            plugin.SaveConfiguration();
        }

        using var disabled = ImRaii.Disabled(!playSounds);
        var replaceGame = config.ReplaceGameChatSounds;
        if (ImGui.Checkbox(Loc.T("Settings.ReplaceGameSounds"), ref replaceGame))
        {
            config.ReplaceGameChatSounds = replaceGame;
            plugin.SaveConfiguration();
            plugin.GameSounds?.CheckNow();
        }

        using (ImRaii.PushIndent())
        {
            Muted(Loc.T(replaceGame ? "Settings.ReplaceGameSoundsOn" : "Settings.ReplaceGameSoundsOff"));
        }

        Header(Loc.T("Settings.SoundsNotify"));
        if (BeginTable("notify"))
        {
            Row("whisper", Loc.T("Settings.WhisperSound"), config.WhisperSoundEnabled, v => config.WhisperSoundEnabled = v, config.WhisperSoundEffect, v => config.WhisperSoundEffect = v);
            Row("mention", Loc.T("Settings.MentionSound"), config.MentionSoundEnabled, v => config.MentionSoundEnabled = v, config.MentionSoundEffect, v => config.MentionSoundEffect = v, Loc.T("Settings.MentionSoundHint"));
            ImGui.EndTable();
        }

        Header(Loc.T("Settings.ChannelSoundsHeader"));
        Muted(Loc.T("Settings.ChannelSoundsHint"));
        if (BeginTable("channels"))
        {
            foreach (var category in ChannelSoundCategories)
            {
                config.ChannelSounds.TryGetValue(category, out var setting);
                Row(
                    "ch" + category,
                    Loc.T($"Channel.{category}"),
                    setting?.Enabled ?? false,
                    v => GetOrCreate(config.ChannelSounds, category).Enabled = v,
                    setting?.SoundEffect ?? 1,
                    v => GetOrCreate(config.ChannelSounds, category).SoundEffect = v);
            }

            ImGui.EndTable();
        }

        DrawShells(Loc.T("Channel.Linkshell"), "ls", "LS", NativeChannels.GetExistingLinkshells(), state => state.LinkshellSounds);
        DrawShells(Loc.T("Channel.CrossWorldLinkshell"), "cwls", "CWLS", NativeChannels.GetExistingCrossWorldLinkshells(), state => state.CrossWorldLinkshellSounds);
    }

    private void DrawShells(string title, string id, string prefix, List<(int Number, string Name)> existing, Func<CharacterState, Dictionary<int, ChannelSoundSetting>> pick)
    {
        Header(title);
        if (plugin.CurrentCharacterKey == 0)
        {
            Muted(Loc.T("Settings.ShellSoundsLogin"));
            return;
        }

        Muted(Loc.T("Settings.ShellSoundsHint"));
        if (existing.Count == 0)
        {
            Muted(Loc.T("Settings.ShellSoundsNone"));
            return;
        }

        var sounds = pick(plugin.GetCharacterState());
        if (!BeginTable(id))
        {
            return;
        }

        foreach (var (number, name) in existing)
        {
            sounds.TryGetValue(number, out var setting);
            Row(
                id + number,
                $"{prefix} {number}  ·  {name}",
                setting?.Enabled ?? false,
                v => GetOrCreate(sounds, number).Enabled = v,
                setting?.SoundEffect ?? 1,
                v => GetOrCreate(sounds, number).SoundEffect = v);
        }

        ImGui.EndTable();
    }

    private static void Header(string text)
    {
        ImGui.Spacing();
        ImGui.Spacing();
        ImGui.TextUnformatted(text);
        ImGui.Separator();
    }

    private static void Muted(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped(text);
        }
    }

    private static bool BeginTable(string id)
    {
        if (!ImGui.BeginTable("##sounds" + id, 3, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX))
        {
            return false;
        }

        ImGui.TableSetupColumn("##name", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##sound", ImGuiTableColumnFlags.WidthFixed, 200f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("##test", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() + 4f * ImGuiHelpers.GlobalScale);
        return true;
    }

    private void Row(string id, string label, bool enabled, Action<bool> setEnabled, int effect, Action<int> setEffect, string? tooltip = null)
    {
        using var push = ImRaii.PushId(id);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        if (ImGui.Checkbox(label, ref enabled))
        {
            setEnabled(enabled);
            plugin.SaveConfiguration();
        }

        if (tooltip != null && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(tooltip);
        }

        ImGui.TableNextColumn();
        var value = NotifySound.Clamp(effect);
        using (ImRaii.Disabled(!enabled))
        {
            ImGui.SetNextItemWidth(-1);
            using var combo = ImRaii.Combo("##sound", NotifySound.Label(value), ImGuiComboFlags.HeightLarge);
            if (combo)
            {
                for (var i = 1; i <= NotifySound.Max; i++)
                {
                    if (i == NotifySound.WebWhisper)
                    {
                        ImGui.Separator();
                    }

                    if (ImGui.Selectable(NotifySound.Label(i), i == value))
                    {
                        setEffect(i);
                        plugin.SaveConfiguration();
                        NotifySound.Play(i);
                    }

                    if (i == value)
                    {
                        ImGui.SetItemDefaultFocus();
                    }
                }
            }
        }

        ImGui.TableNextColumn();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            if (ImGui.Button(FontAwesomeIcon.Play.ToIconString(), new System.Numerics.Vector2(ImGui.GetFrameHeight(), 0f)))
            {
                NotifySound.Play(value);
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Settings.SoundEffectTest"));
        }
    }

    private static readonly ChatCategory[] ChannelSoundCategories =
    {
        ChatCategory.Say,
        ChatCategory.Party,
        ChatCategory.Yell,
        ChatCategory.Shout,
        ChatCategory.FreeCompany,
        ChatCategory.Alliance,
        ChatCategory.PvpTeam,
        ChatCategory.NoviceNetwork,
    };

    private static ChannelSoundSetting GetOrCreate<TKey>(Dictionary<TKey, ChannelSoundSetting> map, TKey key)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var setting))
        {
            setting = new ChannelSoundSetting();
            map[key] = setting;
        }

        return setting;
    }
}
