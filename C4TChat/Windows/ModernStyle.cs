using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace C4TChat.Windows;

internal static class ModernStyle
{
    public static readonly Vector4 LogBg = Rgb(0x0B, 0x0D, 0x12);

    public static bool Enabled { get; private set; }

    public static bool On(Configuration config) => config.Layout == ChatLayout.Modern;

    public static bool Messenger(Configuration config) => On(config);

    public static bool Minimal(Configuration config) => config.Layout == ChatLayout.Minimal;

    public static bool MinimalEnabled { get; private set; }

    internal readonly record struct Pushed(int Vars, int Colors);

    public static Pushed PushWindow(Configuration config)
    {
        Enabled = On(config);
        MinimalEnabled = Minimal(config);
        var scale = ImGuiHelpers.GlobalScale;
        if (MinimalEnabled)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 6f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(5f, 4f) * scale);
            var minimalColors = C4tTheme.IsActive(config) ? 0 : PushPalette(config.SendAccentColor);
            if (C4tTheme.Active(config) is { } palette)
            {
                ImGui.PushStyleColor(ImGuiCol.Border, palette.Accent with { W = 0.22f });
                minimalColors += 1;
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.WindowBg, Rgb(0x10, 0x11, 0x15));
                ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(1f, 1f, 1f, 0.06f));
                minimalColors += 2;
            }

            return new Pushed(5, minimalColors);
        }

        if (!Enabled)
        {
            return default;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 14f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);

        var colors = C4tTheme.IsActive(config) ? 0 : PushPalette(config.SendAccentColor);
        return new Pushed(4, colors);
    }

    public static void Pop(Pushed pushed)
    {
        if (pushed.Colors > 0)
        {
            ImGui.PopStyleColor(pushed.Colors);
        }

        if (pushed.Vars > 0)
        {
            ImGui.PopStyleVar(pushed.Vars);
        }
    }

    public static float Inset => 7f * ImGuiHelpers.GlobalScale;

    public static readonly Vector4 MinimalLogBg = Rgb(0x0A, 0x0B, 0x0E);

    public static void DrawRowHover(float entryTop, float height)
    {
        if (height <= 1f || !ImGui.IsWindowHovered())
        {
            return;
        }

        var windowPos = ImGui.GetWindowPos();
        var top = windowPos.Y + entryTop - ImGui.GetScrollY();
        var scale = ImGuiHelpers.GlobalScale;
        var min = new Vector2(windowPos.X + (5f * scale), top - (1f * scale));
        var max = new Vector2(windowPos.X + ImGui.GetWindowWidth() - ImGui.GetStyle().ScrollbarSize - (3f * scale), top + height - (1f * scale));
        if (!ImGui.IsMouseHoveringRect(min, max, false))
        {
            return;
        }

        ImGui.GetWindowDrawList().AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.035f)), 6f * scale);
    }

    public static void DrawFocusRing(Vector2 min, Vector2 max, Configuration config, bool active)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var accent = C4tTheme.ActiveMarkerColor(config);
        var rounding = ImGui.GetStyle().FrameRounding;
        var color = active ? accent with { W = 0.75f } : new Vector4(1f, 1f, 1f, 0.07f);
        ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(color), rounding, ImDrawFlags.None, (active ? 1.5f : 1f) * scale);
    }

    public static Vector4 InkOn(Vector4 fill)
    {
        var luminance = (0.299f * fill.X) + (0.587f * fill.Y) + (0.114f * fill.Z);
        return luminance > 0.62f ? new Vector4(0.06f, 0.07f, 0.09f, 1f) : new Vector4(1f, 1f, 1f, 1f);
    }

    private static int PushPalette(Vector4 accent)
    {
        accent = accent with { W = 1f };
        var white = new Vector4(1f, 1f, 1f, 1f);
        var entries = new (ImGuiCol Col, Vector4 Color)[]
        {
            (ImGuiCol.WindowBg, Rgb(0x13, 0x15, 0x1B)),
            (ImGuiCol.PopupBg, Rgb(0x17, 0x1A, 0x21) with { W = 0.98f }),
            (ImGuiCol.Border, white with { W = 0.08f }),
            (ImGuiCol.BorderShadow, Vector4.Zero),
            (ImGuiCol.FrameBg, Rgb(0x1C, 0x20, 0x28)),
            (ImGuiCol.FrameBgHovered, Rgb(0x24, 0x29, 0x33)),
            (ImGuiCol.FrameBgActive, Rgb(0x29, 0x2F, 0x3B)),
            (ImGuiCol.Text, Rgb(0xE4, 0xE7, 0xEE)),
            (ImGuiCol.TextDisabled, Rgb(0x84, 0x8B, 0x9A)),
            (ImGuiCol.Button, white with { W = 0.06f }),
            (ImGuiCol.ButtonHovered, accent with { W = 0.28f }),
            (ImGuiCol.ButtonActive, accent with { W = 0.42f }),
            (ImGuiCol.Header, accent with { W = 0.18f }),
            (ImGuiCol.HeaderHovered, accent with { W = 0.26f }),
            (ImGuiCol.HeaderActive, accent with { W = 0.36f }),
            (ImGuiCol.Separator, white with { W = 0.07f }),
            (ImGuiCol.SeparatorHovered, accent with { W = 0.5f }),
            (ImGuiCol.SeparatorActive, accent with { W = 0.8f }),
            (ImGuiCol.ScrollbarBg, Vector4.Zero),
            (ImGuiCol.ScrollbarGrab, white with { W = 0.10f }),
            (ImGuiCol.ScrollbarGrabHovered, white with { W = 0.18f }),
            (ImGuiCol.ScrollbarGrabActive, accent with { W = 0.6f }),
            (ImGuiCol.CheckMark, Vector4.Lerp(accent, white, 0.25f)),
            (ImGuiCol.SliderGrab, accent with { W = 0.85f }),
            (ImGuiCol.SliderGrabActive, Vector4.Lerp(accent, white, 0.25f)),
            (ImGuiCol.TextSelectedBg, accent with { W = 0.35f }),
            (ImGuiCol.ResizeGrip, white with { W = 0.04f }),
            (ImGuiCol.ResizeGripHovered, accent with { W = 0.35f }),
            (ImGuiCol.ResizeGripActive, accent with { W = 0.6f }),
        };

        foreach (var (col, color) in entries)
        {
            ImGui.PushStyleColor(col, color);
        }

        return entries.Length;
    }

    private static Vector4 Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1f);
}
