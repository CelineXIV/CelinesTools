using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows;

internal static class Motion
{
    private static readonly Dictionary<string, float> Values = new();
    private static readonly Dictionary<string, long> Flashes = new();

    public static float Towards(string key, bool on, float speed = 14f)
    {
        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        Values.TryGetValue(key, out var value);
        var target = on ? 1f : 0f;
        value += (target - value) * (1f - MathF.Exp(-speed * dt));
        if (MathF.Abs(target - value) < 0.003f)
        {
            value = target;
        }

        Values[key] = value;
        return value;
    }

    public static void Flash(string key) => Flashes[key] = Environment.TickCount64;

    public static float FlashValue(string key, float durationMs = 900f)
    {
        if (!Flashes.TryGetValue(key, out var at))
        {
            return 0f;
        }

        var t = (Environment.TickCount64 - at) / durationMs;
        if (t >= 1f)
        {
            Flashes.Remove(key);
            return 0f;
        }

        return 1f - EaseOut(t);
    }

    public static float EaseOut(float t) => 1f - MathF.Pow(1f - Math.Clamp(t, 0f, 1f), 3f);

    public static Vector4 Mix(Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, Math.Clamp(t, 0f, 1f));

    public static void Shadow(ImDrawListPtr drawList, Vector2 min, Vector2 max, float rounding, float strength)
    {
        if (strength <= 0.01f)
        {
            return;
        }

        var s = ImGuiHelpers.GlobalScale;
        for (var i = 1; i <= 3; i++)
        {
            var grow = new Vector2(i * 2f * s);
            drawList.AddRectFilled(min - grow + new Vector2(0f, 3f * s), max + grow + new Vector2(0f, 3f * s), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.09f * strength)), rounding + (i * 2f * s));
        }
    }

    public static void Glow(ImDrawListPtr drawList, Vector2 min, Vector2 max, float rounding, Vector4 color, float strength)
    {
        if (strength <= 0.01f)
        {
            return;
        }

        var s = ImGuiHelpers.GlobalScale;
        for (var i = 0; i < 3; i++)
        {
            var grow = new Vector2((1f + (i * 2.5f)) * s * (0.6f + (0.4f * strength)));
            drawList.AddRect(min - grow, max + grow, ImGui.GetColorU32(color with { W = color.W * strength * (0.8f - (i * 0.25f)) }), rounding + grow.X, ImDrawFlags.None, 2f * s);
        }
    }

    public static bool IconBubble(ImDrawListPtr drawList, string id, FontAwesomeIcon icon, Vector2 center, float radius, Vector4 color, float alpha, bool parentHovered, out bool hovered)
    {
        hovered = parentHovered && alpha > 0.5f && Vector2.Distance(ImGui.GetMousePos(), center) <= radius;
        var lift = Towards(id, hovered, 20f);
        if (alpha <= 0.01f)
        {
            return false;
        }

        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, (0.55f + (0.2f * lift)) * alpha)));
        drawList.AddCircle(center, radius, ImGui.GetColorU32(color with { W = (0.35f + (0.55f * lift)) * alpha }), 0, 1.2f * ImGuiHelpers.GlobalScale);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var size = ImGui.CalcTextSize(glyph) * 0.85f;
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.85f, center - (size / 2f), ImGui.GetColorU32(Mix(new Vector4(1f, 1f, 1f, 0.85f), color, lift) with { W = alpha }), glyph);
        }

        return hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
    }
}
