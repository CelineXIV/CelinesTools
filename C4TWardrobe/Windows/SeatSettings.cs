using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;

namespace C4TWardrobe.Windows;

internal static class SeatSettings
{
    private static readonly VirtualKey[] Ignored =
    {
        VirtualKey.LBUTTON, VirtualKey.RBUTTON, VirtualKey.MBUTTON, VirtualKey.XBUTTON1, VirtualKey.XBUTTON2,
        VirtualKey.CONTROL, VirtualKey.SHIFT, VirtualKey.MENU, VirtualKey.LCONTROL, VirtualKey.RCONTROL,
        VirtualKey.LSHIFT, VirtualKey.RSHIFT, VirtualKey.LMENU, VirtualKey.RMENU, VirtualKey.LWIN, VirtualKey.RWIN,
    };

    public static void Draw(Plugin plugin)
    {
        var config = plugin.Configuration;
        var seats = plugin.Seats;
        UiKit.Section(Loc.T("Seat.Header"));

        var enabled = config.SeatPromptEnabled;
        if (UiKit.Toggle(Loc.T("Seat.Enabled") + "##seatEnabled", ref enabled))
        {
            config.SeatPromptEnabled = enabled;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("Seat.EnabledHint"));
        if (!enabled)
        {
            seats.Capturing = false;
            return;
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Seat.Key"));
        ImGui.SameLine();
        var current = SeatService.KeyName((VirtualKey)config.SeatPromptKey, (SeatModifier)config.SeatPromptModifier);
        if (seats.Capturing)
        {
            ImGui.Button(Loc.T("Seat.KeyWaiting") + "##seatKey");
            Capture(plugin);
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("Seat.KeyCancel") + "##seatKeyCancel"))
            {
                seats.Capturing = false;
            }
        }
        else if (ImGui.Button(current + "##seatKey"))
        {
            seats.Capturing = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Seat.KeyTooltip"));
        }

        ImGui.Spacing();
        DrawActionCombo(plugin, Loc.T("Seat.ActionChair"), "seatChair", ChairMarkerObjectType.Chair, config.SeatChairAction, v => config.SeatChairAction = v);
        DrawActionCombo(plugin, Loc.T("Seat.ActionBed"), "seatBed", ChairMarkerObjectType.Bed, config.SeatBedAction, v => config.SeatBedAction = v);
        UiKit.Hint(Loc.T("Seat.ActionHint"));
        ImGui.Spacing();

        var swallow = config.SeatPromptSwallowKey;
        if (UiKit.Toggle(Loc.T("Seat.Swallow") + "##seatSwallow", ref swallow, Loc.T("Seat.SwallowTooltip")))
        {
            config.SeatPromptSwallowKey = swallow;
            plugin.SaveConfiguration();
        }

        var doorsOn = config.SeatPromptDoors;
        if (UiKit.Toggle(Loc.T("Seat.Doors") + "##seatDoors", ref doorsOn, Loc.T("Seat.DoorsTooltip")))
        {
            config.SeatPromptDoors = doorsOn;
            plugin.SaveConfiguration();
        }

        if (doorsOn)
        {
            var confirm = config.SeatPromptAutoConfirm;
            if (UiKit.Toggle(Loc.T("Seat.AutoConfirm") + "##seatConfirm", ref confirm, Loc.T("Seat.AutoConfirmTooltip")))
            {
                config.SeatPromptAutoConfirm = confirm;
                plugin.SaveConfiguration();
            }
        }

        var walls = config.SeatPromptHideBehindWalls;
        if (UiKit.Toggle(Loc.T("Seat.Walls") + "##seatWalls", ref walls, Loc.T("Seat.WallsTooltip")))
        {
            config.SeatPromptHideBehindWalls = walls;
            plugin.SaveConfiguration();
        }

        var nearby = config.SeatPromptShowNearby;
        if (UiKit.Toggle(Loc.T("Seat.Nearby") + "##seatNearby", ref nearby, Loc.T("Seat.NearbyTooltip")))
        {
            config.SeatPromptShowNearby = nearby;
            plugin.SaveConfiguration();
        }

        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var size = config.SeatPromptScale;
        if (ImGui.SliderFloat(Loc.T("Seat.Scale") + "##seatScale", ref size, 0.6f, 1.8f, "%.1fx"))
        {
            config.SeatPromptScale = size;
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted(Loc.T("Seat.UseHeader", SeatService.KeyName((VirtualKey)config.SeatPromptKey, (SeatModifier)config.SeatPromptModifier)));
        UiKit.Hint(Loc.T("Seat.UseHint"));
        UseToggle(plugin, "Seat.UseNpcs", "seatNpcs", () => config.SeatPromptNpcs, v => config.SeatPromptNpcs = v);
        UseToggle(plugin, "Seat.UseMarket", "seatMarket", () => config.SeatPromptMarket, v => config.SeatPromptMarket = v);
        UseToggle(plugin, "Seat.UseBell", "seatBell", () => config.SeatPromptBell, v => config.SeatPromptBell = v);
        UseToggle(plugin, "Seat.UseShard", "seatShard", () => config.SeatPromptShard, v => config.SeatPromptShard = v);
        UseToggle(plugin, "Seat.UsePlacard", "seatPlacard", () => config.SeatPromptPlacard, v => config.SeatPromptPlacard = v);
    }

    private static void UseToggle(Plugin plugin, string key, string id, Func<bool> get, Action<bool> set)
    {
        var value = get();
        if (UiKit.Toggle(Loc.T(key) + "##" + id, ref value))
        {
            set(value);
            plugin.SaveConfiguration();
        }
    }

    private sealed record ActionOption(string Value, string Label, int Group);

    private static string DefaultValue(ChairMarkerObjectType type) => "emote:" + SeatService.DefaultEmote(type);

    private static List<ActionOption> ActionOptions(Plugin plugin, ChairMarkerObjectType type)
    {
        var options = new List<ActionOption>
        {
            type == ChairMarkerObjectType.Bed
                ? new(DefaultValue(type), "/doze  ·  " + Loc.T("Seat.ActionDoze"), 0)
                : new(DefaultValue(type), "/sit  ·  " + Loc.T("Seat.ActionSit"), 0),
        };

        foreach (var command in plugin.Configuration.EmoteCommands.Where(c => SeatService.Fits(c, type)).OrderBy(c => c.Command, StringComparer.OrdinalIgnoreCase))
        {
            var emoteName = plugin.Emotes.Scanned
                ? plugin.Emotes.Mods.Find(m => string.Equals(m.Directory, command.Directory, StringComparison.OrdinalIgnoreCase))?.Emotes.FirstOrDefault(e => e.Key == command.EmoteKey)?.Name
                : null;
            var detail = emoteName != null ? emoteName + ", " + SeatService.BaseCommandOf(command.EmoteKey) : SeatService.BaseCommandOf(command.EmoteKey);
            options.Add(new("cmd:" + command.Command, $"{command.Command}  ·  {command.Name} ({detail})", 1));
        }

        return options;
    }

    private static void DrawActionCombo(Plugin plugin, string label, string id, ChairMarkerObjectType type, string current, Action<string> set)
    {
        var fallback = DefaultValue(type);
        var options = ActionOptions(plugin, type);
        var selected = options.FirstOrDefault(o => o.Value == current);
        var preview = selected?.Label ?? Loc.T("Seat.ActionMissing");
        ImGui.SetNextItemWidth(UiKit.FieldWidth(320f));
        using var combo = ImRaii.Combo(label + "##" + id, preview, ImGuiComboFlags.HeightLarge);
        if (!combo)
        {
            return;
        }

        if (!plugin.Emotes.Scanned && !plugin.Emotes.Scanning)
        {
            plugin.Emotes.Scan();
        }

        var lastGroup = 0;
        foreach (var option in options)
        {
            if (option.Group != lastGroup)
            {
                ImGui.Separator();
                ImGui.TextDisabled(Loc.T(type == ChairMarkerObjectType.Bed ? "Seat.ActionCommandsBed" : "Seat.ActionCommandsChair"));
                lastGroup = option.Group;
            }

            if (ImGui.Selectable(option.Label + "##" + option.Value, option.Value == current))
            {
                set(option.Value);
                plugin.SaveConfiguration();
            }
        }

        if (!options.Any(o => o.Group > 0))
        {
            ImGui.Separator();
            ImGui.TextDisabled(Loc.T("Seat.ActionNoMods"));
        }

        if (selected == null && current != fallback)
        {
            ImGui.Separator();
            if (ImGui.Selectable(Loc.T("Seat.ActionReset") + "##reset"))
            {
                set(fallback);
                plugin.SaveConfiguration();
            }
        }
    }

    private static void Capture(Plugin plugin)
    {
        var keys = plugin.Seats.Keys;
        if (keys[VirtualKey.ESCAPE])
        {
            keys[VirtualKey.ESCAPE] = false;
            plugin.Seats.Capturing = false;
            return;
        }

        foreach (var key in keys.GetValidVirtualKeys())
        {
            if (Ignored.Contains(key) || key == VirtualKey.ESCAPE || !keys[key])
            {
                continue;
            }

            var modifier = keys[VirtualKey.CONTROL] ? SeatModifier.Ctrl
                : keys[VirtualKey.SHIFT] ? SeatModifier.Shift
                : keys[VirtualKey.MENU] ? SeatModifier.Alt
                : SeatModifier.None;
            plugin.Configuration.SeatPromptKey = (int)key;
            plugin.Configuration.SeatPromptModifier = (int)modifier;
            plugin.SaveConfiguration();
            keys[key] = false;
            plugin.Seats.Capturing = false;
            return;
        }
    }
}
