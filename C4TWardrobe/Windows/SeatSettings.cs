using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;

namespace C4TWardrobe.Windows;

internal static class SeatSettings
{
    public static void Draw(Plugin plugin)
    {
        var config = plugin.Configuration;
        UiKit.Section(Loc.T("Seat.Header"));
        DrawActionCombo(plugin, Loc.T("Seat.ActionChair"), "seatChair", ChairMarkerObjectType.Chair, config.SeatChairAction, v => config.SeatChairAction = v);
        DrawActionCombo(plugin, Loc.T("Seat.ActionBed"), "seatBed", ChairMarkerObjectType.Bed, config.SeatBedAction, v => config.SeatBedAction = v);
        UiKit.Hint(Loc.T("Seat.ActionHint"));
        ImGui.Spacing();
        UiKit.Hint(Loc.T("Seat.MovedToKit"));
    }

    private sealed record ActionOption(string Value, string Label, int Group);

    private static string DefaultValue(ChairMarkerObjectType type) => "emote:" + SeatEmotes.DefaultEmote(type);

    private static List<ActionOption> ActionOptions(Plugin plugin, ChairMarkerObjectType type)
    {
        var options = new List<ActionOption>
        {
            type == ChairMarkerObjectType.Bed
                ? new(DefaultValue(type), "/doze  ·  " + Loc.T("Seat.ActionDoze"), 0)
                : new(DefaultValue(type), "/sit  ·  " + Loc.T("Seat.ActionSit"), 0),
        };

        foreach (var command in plugin.Configuration.EmoteCommands.Where(c => SeatEmotes.Fits(c, type)).OrderBy(c => c.Command, StringComparer.OrdinalIgnoreCase))
        {
            var emoteName = plugin.Emotes.Scanned
                ? plugin.Emotes.Mods.Find(m => string.Equals(m.Directory, command.Directory, StringComparison.OrdinalIgnoreCase))?.Emotes.FirstOrDefault(e => e.Key == command.EmoteKey)?.Name
                : null;
            var detail = emoteName != null ? emoteName + ", " + SeatEmotes.BaseCommandOf(command.EmoteKey) : SeatEmotes.BaseCommandOf(command.EmoteKey);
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
}
