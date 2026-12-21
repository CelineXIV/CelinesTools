using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows;

internal static class DesignEditor
{
    private static string? status;
    private static bool statusError;
    private static long statusUntil;

    public static void Draw(Plugin plugin)
    {
        var config = plugin.Configuration;
        var labels = new[] { Loc.T("Design.Standard"), Loc.T("Design.C4tBlue"), Loc.T("Design.C4tPurple"), Loc.T("Design.C4tCustom") };
        var index = (int)config.Design;
        ImGui.SetNextItemWidth(220f * UiKit.Scale);
        if (ImGui.Combo(Loc.T("Design.Label") + "##design", ref index, labels, labels.Length))
        {
            config.Design = (KitDesign)index;
            plugin.SaveConfiguration();
        }

        if (config.Design == KitDesign.C4TCustom)
        {
            DrawCustomEditor(plugin, config);
        }

        using (ImRaii.Disabled(config.Design == KitDesign.Standard))
        {
            var watermark = config.ShowWatermark;
            if (UiKit.Toggle(Loc.T("Design.Watermark") + "##watermark", ref watermark))
            {
                config.ShowWatermark = watermark;
                plugin.SaveConfiguration();
            }
        }

        DrawCopyFrom(plugin, config);
    }

    private static void DrawCustomEditor(Plugin plugin, Configuration config)
    {
        var scale = UiKit.Scale;
        using var indent = ImRaii.PushIndent(14f * scale, false);
        var entries = new (string Key, Func<Vector4> Get, Action<Vector4> Set)[]
        {
            ("Design.SlotAccent", () => config.C4tCustomAccent, v => config.C4tCustomAccent = v),
            ("Design.SlotSecond", () => config.C4tCustomSecond, v => config.C4tCustomSecond = v),
            ("Design.SlotGlow", () => config.C4tCustomGlow, v => config.C4tCustomGlow = v),
            ("Design.SlotBg", () => config.C4tCustomBg, v => config.C4tCustomBg = v),
            ("Design.SlotLogBg", () => config.C4tCustomLogBg, v => config.C4tCustomLogBg = v),
            ("Design.SlotInput", () => config.C4tCustomInput, v => config.C4tCustomInput = v),
            ("Design.SlotText", () => config.C4tCustomText, v => config.C4tCustomText = v),
            ("Design.SlotMuted", () => config.C4tCustomMuted, v => config.C4tCustomMuted = v),
        };

        var avail = ImGui.GetContentRegionAvail().X;
        var columns = avail >= 420f * scale ? 2 : 1;
        var columnWidth = avail / columns;
        var startX = ImGui.GetCursorPosX();
        const ImGuiColorEditFlags flags = ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha | ImGuiColorEditFlags.PickerHueWheel;
        for (var i = 0; i < entries.Length; i++)
        {
            var (key, get, set) = entries[i];
            if (i % columns != 0)
            {
                ImGui.SameLine(startX + (columnWidth * (i % columns)));
            }

            var color = get();
            var rgb = new Vector3(color.X, color.Y, color.Z);
            if (ImGui.ColorEdit3(Loc.T(key) + "##" + key, ref rgb, flags))
            {
                set(new Vector4(rgb, 1f));
                plugin.SaveConfiguration();
            }
        }

        var corners = config.C4tCustomCorners;
        if (UiKit.Toggle(Loc.T("Design.Corners") + "##corners", ref corners))
        {
            config.C4tCustomCorners = corners;
            plugin.SaveConfiguration();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Design.Logo"));
        ImGui.SameLine();
        var logo = config.C4tCustomBlueLogo ? 1 : 0;
        if (ImGui.RadioButton(Loc.T("Design.LogoPurple") + "##logoPurple", ref logo, 0))
        {
            config.C4tCustomBlueLogo = false;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGui.RadioButton(Loc.T("Design.LogoBlue") + "##logoBlue", ref logo, 1))
        {
            config.C4tCustomBlueLogo = true;
            plugin.SaveConfiguration();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Design.StartFrom"));
        ImGui.SameLine();
        if (ImGui.SmallButton(Loc.T("Design.C4tPurple") + "##fromPurple"))
        {
            C4tTheme.SetCustom(config, C4tTheme.Purple, false);
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGui.SmallButton(Loc.T("Design.C4tBlue") + "##fromBlue"))
        {
            C4tTheme.SetCustom(config, C4tTheme.Blue, true);
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();
    }

    private static void DrawCopyFrom(Plugin plugin, Configuration config)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Design.CopyFrom"));
        foreach (var (internalName, display) in plugin.Themes.Others)
        {
            ImGui.SameLine();
            var available = plugin.Themes.IsAvailable(internalName);
            using (ImRaii.Disabled(!available))
            {
                if (ImGui.Button(display + "##copyFrom" + internalName))
                {
                    if (plugin.Themes.Fetch(internalName) is { } data)
                    {
                        C4tTheme.Apply(config, data);
                        plugin.SaveConfiguration();
                        SetStatus(Loc.T("Design.Copied", display), false);
                    }
                    else
                    {
                        SetStatus(Loc.T("Design.CopyFailed", display), true);
                    }
                }
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(available ? Loc.T("Design.CopyTooltip", display) : Loc.T("Design.NotLoaded", display));
            }
        }

        if (status != null && Environment.TickCount64 < statusUntil)
        {
            UiKit.Status(status, statusError);
        }
    }

    private static void SetStatus(string text, bool error)
    {
        status = text;
        statusError = error;
        statusUntil = Environment.TickCount64 + 5000;
    }
}
