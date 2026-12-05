using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows;

internal static class ModOptionsEditor
{
    private static readonly Dictionary<string, (IReadOnlyDictionary<string, (string[] Options, int Type)>? Groups, long At)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Expanded = new(StringComparer.OrdinalIgnoreCase);

    private static float S => ImGuiHelpers.GlobalScale;

    private static IReadOnlyDictionary<string, (string[] Options, int Type)>? Groups(WardrobeService service, WardrobeMod mod)
    {
        var now = Environment.TickCount64;
        if (!Cache.TryGetValue(mod.Directory, out var entry) || now - entry.At > 60000)
        {
            entry = (service.AvailableSettings(mod.Directory, mod.Name), now);
            Cache[mod.Directory] = entry;
        }

        return entry.Groups;
    }

    public static bool HasOptions(WardrobeService service, WardrobeMod mod) => Groups(service, mod) is { Count: > 0 };

    public static bool ToggleButton(WardrobeService service, WardrobeMod mod, string scope)
    {
        var key = scope + "|" + mod.Directory;
        var open = Expanded.Contains(key);
        var has = HasOptions(service, mod);
        using (ImRaii.Disabled(!has))
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent, open))
        {
            if (ImGuiComponents.IconButton("##opts" + key, open ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.SlidersH))
            {
                if (!Expanded.Remove(key))
                {
                    Expanded.Add(key);
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(has ? Loc.T("ModOptions.Tooltip") : Loc.T("ModOptions.None"));
        }

        return has && Expanded.Contains(key);
    }

    public static bool Draw(WardrobeService service, WardrobeMod mod)
    {
        var groups = Groups(service, mod);
        if (groups == null || groups.Count == 0)
        {
            return false;
        }

        var changed = false;
        using var indent = ImRaii.PushIndent(14f * S);
        using var id = ImRaii.PushId("modopts" + mod.Directory);
        foreach (var (group, (options, type)) in groups)
        {
            if (options.Length == 0)
            {
                continue;
            }

            if (!mod.Settings.TryGetValue(group, out var chosen))
            {
                chosen = new List<string>();
            }

            ImGui.TextDisabled(UiKit.Ellipsize(group, ImGui.GetContentRegionAvail().X));
            if (type == 0)
            {
                var current = chosen.FirstOrDefault(options.Contains) ?? options[0];
                ImGui.SetNextItemWidth(-1);
                using var combo = ImRaii.Combo("##" + group, current);
                if (!combo)
                {
                    continue;
                }

                foreach (var option in options)
                {
                    if (ImGui.Selectable(option + "##" + group, option == current) && option != current)
                    {
                        mod.Settings[group] = new List<string> { option };
                        changed = true;
                    }
                }

                continue;
            }

            foreach (var option in options)
            {
                var on = chosen.Contains(option);
                if (ImGui.Checkbox(UiKit.Ellipsize(option, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - 8f * S) + "##" + group + "|" + option, ref on))
                {
                    var next = options.Where(o => o == option ? on : chosen.Contains(o)).ToList();
                    mod.Settings[group] = next;
                    chosen = next;
                    changed = true;
                }
            }
        }

        ImGui.Spacing();
        return changed;
    }
}
