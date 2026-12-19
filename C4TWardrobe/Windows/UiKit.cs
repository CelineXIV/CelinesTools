using System.Linq;
using System.Collections.Generic;
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows;

internal static class UiKit
{
    public static readonly Vector4 Good = new(0.4f, 0.9f, 0.5f, 1f);
    public static readonly Vector4 Warn = new(1f, 0.8f, 0.3f, 1f);
    public static readonly Vector4 Bad = new(1f, 0.45f, 0.45f, 1f);

    private static Plugin? plugin;

    public static void Init(Plugin owner) => plugin = owner;

    public static float Scale => ImGuiHelpers.GlobalScale;

    public static Vector4 Accent => plugin != null ? C4tTheme.Marker(plugin.Configuration) : new Vector4(0.4f, 0.7f, 1f, 1f);

    public static Vector4 Glow => plugin != null && C4tTheme.Active(plugin.Configuration) is { } p ? p.Glow : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];

    public static Vector4 Muted => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];

    public static void PageHeader(FontAwesomeIcon icon, string title, string? description = null)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(Accent, icon.ToIconString());
        }

        ImGui.SameLine(0, 8f * Scale);
        using (plugin?.HeadingFont?.Push())
        {
            var y = ImGui.GetCursorPosY();
            ImGui.SetCursorPosY(y - 4f * Scale);
            ImGui.TextColored(Glow, title);
        }

        if (!string.IsNullOrEmpty(description))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, Muted))
            {
                ImGui.TextWrapped(description);
            }
        }

        AccentLine();
    }

    public static void Section(string title)
    {
        ImGui.Spacing();
        using (plugin?.NavFont?.Push())
        {
            ImGui.TextColored(Accent, title.ToUpperInvariant());
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var y = (min.Y + max.Y) / 2f;
        if (right > max.X + 12f)
        {
            ImGui.GetWindowDrawList().AddLine(new Vector2(max.X + 8f * Scale, y), new Vector2(right, y), ImGui.GetColorU32(Accent with { W = 0.25f }));
        }

        ImGui.Spacing();
    }

    public static void AccentLine()
    {
        ImGui.Spacing();
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();
        var strong = ImGui.GetColorU32(Accent with { W = 0.7f });
        var faint = ImGui.GetColorU32(Accent with { W = 0f });
        drawList.AddRectFilledMultiColor(pos, pos + new Vector2(width, 2f * Scale), strong, faint, faint, strong);
        ImGui.Dummy(new Vector2(width, 2f * Scale));
        ImGui.Spacing();
    }

    public static bool Toggle(string label, ref bool value, string? tooltip = null)
    {
        var height = ImGui.GetFrameHeight() * 0.85f;
        var width = height * 1.9f;
        var pos = ImGui.GetCursorScreenPos();
        var labelSize = ImGui.CalcTextSize(label.Split("##")[0]);
        var clicked = ImGui.InvisibleButton(label, new Vector2(width + 8f * Scale + labelSize.X, MathF.Max(height, labelSize.Y)));
        if (clicked)
        {
            value = !value;
        }

        var hovered = ImGui.IsItemHovered();
        var disabled = ImGui.GetStyle().Alpha < 0.99f;
        var drawList = ImGui.GetWindowDrawList();
        var trackTop = pos + new Vector2(0f, (ImGui.GetItemRectSize().Y - height) / 2f);
        var track = value ? Accent with { W = hovered ? 1f : 0.85f } : ImGui.GetStyle().Colors[(int)(hovered ? ImGuiCol.FrameBgHovered : ImGuiCol.FrameBg)];
        drawList.AddRectFilled(trackTop, trackTop + new Vector2(width, height), ImGui.GetColorU32(track), height / 2f);
        drawList.AddRect(trackTop, trackTop + new Vector2(width, height), ImGui.GetColorU32(Accent with { W = 0.35f }), height / 2f);
        var radius = height / 2f - 2f * Scale;
        var knobX = value ? trackTop.X + width - height / 2f : trackTop.X + height / 2f;
        drawList.AddCircleFilled(new Vector2(knobX, trackTop.Y + height / 2f), radius, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, disabled ? 0.5f : 1f)));
        var textPos = pos + new Vector2(width + 8f * Scale, (ImGui.GetItemRectSize().Y - labelSize.Y) / 2f);
        drawList.AddText(textPos, ImGui.GetColorU32(ImGuiCol.Text), label.Split("##")[0]);

        if (tooltip != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(tooltip);
        }

        return clicked;
    }

    public static bool ChoiceCard(string id, FontAwesomeIcon icon, string title, string text, float width)
    {
        var pos = ImGui.GetCursorScreenPos();
        var wrap = width - 56f * ImGuiHelpers.GlobalScale;
        var textSize = ImGui.CalcTextSize(text, false, wrap);
        var size = new Vector2(width, MathF.Max(54f * ImGuiHelpers.GlobalScale, textSize.Y + ImGui.GetTextLineHeight() + 22f * ImGuiHelpers.GlobalScale));
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var h = Motion.Towards("nl" + id, hovered);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.05f + 0.12f * h }), 8f * ImGuiHelpers.GlobalScale);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.25f + 0.5f * h }), 8f * ImGuiHelpers.GlobalScale);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            drawList.AddText(new Vector2(pos.X + 14f * ImGuiHelpers.GlobalScale + (22f * ImGuiHelpers.GlobalScale - glyphSize.X) / 2f, pos.Y + (size.Y - glyphSize.Y) / 2f), ImGui.GetColorU32(UiKit.Accent), glyph);
        }

        drawList.AddText(new Vector2(pos.X + 46f * ImGuiHelpers.GlobalScale, pos.Y + 9f * ImGuiHelpers.GlobalScale), ImGui.GetColorU32(ImGuiCol.Text), title);
        drawList.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(pos.X + 46f * ImGuiHelpers.GlobalScale, pos.Y + 13f * ImGuiHelpers.GlobalScale + ImGui.GetTextLineHeight()), ImGui.GetColorU32(UiKit.Muted), text, wrap);
        return clicked;
    }

    public static bool Chip(string label, bool on, string id, FontAwesomeIcon? icon = null)
    {
        var iconWidth = 0f;
        string? glyph = null;
        if (icon is { } value)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                glyph = value.ToIconString();
                iconWidth = ImGui.CalcTextSize(glyph).X + 6f * Scale;
            }
        }

        var size = new Vector2(ImGui.CalcTextSize(label).X + iconWidth + 24f * Scale, ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##chip" + id, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var anim = Motion.Towards("uichip" + ImGui.GetID("##chip" + id), on, 14f);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(Accent with { W = 0.06f + 0.42f * anim + (hovered ? 0.1f : 0f) }), size.Y / 2f);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(Accent with { W = 0.25f + 0.65f * anim }), size.Y / 2f);
        var x = pos.X + 12f * Scale;
        if (glyph != null)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                drawList.AddText(new Vector2(x, pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(on ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] : Muted), glyph);
            }

            x += iconWidth;
        }

        drawList.AddText(new Vector2(x, pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(on ? ImGuiCol.Text : ImGuiCol.TextDisabled), label);
        return clicked;
    }

    public static void ChipSameLine(string nextLabel, float startX)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(nextLabel).X + 50f * Scale)
        {
            ImGui.NewLine();
            ImGui.SetCursorPosX(startX);
        }
    }

    public static bool IconAction(FontAwesomeIcon icon, string tooltip, float width, bool enabled = true, Vector4? color = null, bool active = false)
    {
        var height = ImGui.GetFrameHeight() * 1.15f;
        var pos = ImGui.GetCursorScreenPos();
        using var disabled = ImRaii.Disabled(!enabled);
        var clicked = ImGui.InvisibleButton("##act" + tooltip, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var tint = color ?? Accent;
        var hover = Motion.Towards("act" + ImGui.GetID("##act" + tooltip), hovered && enabled);
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(tint with { W = (active ? 0.3f : 0.07f) + 0.18f * hover }), 8f * Scale);
        drawList.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(tint with { W = 0.15f + 0.4f * hover }), 8f * Scale);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            var alpha = enabled ? 1f : 0.35f;
            drawList.AddText(pos + (new Vector2(width, height) - glyphSize) / 2f, ImGui.GetColorU32((active || hover > 0.5f ? tint : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]) with { W = alpha }), glyph);
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(tooltip);
        }

        return clicked && enabled;
    }

    public static float ActionWidth(int count)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        return MathF.Max(ImGui.GetFrameHeight(), (ImGui.GetContentRegionAvail().X - spacing * (count - 1)) / count);
    }

    public static bool Fold(string title, ref bool open, int? count = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetTextLineHeight() + 6f * Scale;
        var clicked = ImGui.InvisibleButton("##fold" + title, new Vector2(width, height));
        if (clicked)
        {
            open = !open;
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var chevron = (open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight).ToIconString();
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.75f, pos + new Vector2(2f * Scale, 4f * Scale), ImGui.GetColorU32(hovered ? Accent : Muted), chevron);
        }

        var text = title.ToUpperInvariant() + (count is { } n ? "  " + n : string.Empty);
        drawList.AddText(pos + new Vector2(18f * Scale, 3f * Scale), ImGui.GetColorU32(hovered ? Accent : Muted), text);
        return open;
    }

    public static void Hint(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, Muted))
        {
            ImGui.TextWrapped(text);
        }
    }

    public static void Callout(FontAwesomeIcon icon, Vector4 color, string text)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);
        ImGui.Indent(10f * Scale);
        ImGui.Dummy(new Vector2(0f, 2f * Scale));
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(color, icon.ToIconString());
        }

        ImGui.SameLine(0, 8f * Scale);
        using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + width - 40f * Scale))
        {
            ImGui.TextUnformatted(text);
        }

        ImGui.Dummy(new Vector2(0f, 2f * Scale));
        ImGui.Unindent(10f * Scale);
        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y);
        drawList.ChannelsSetCurrent(0);
        drawList.AddRectFilled(start, end, ImGui.GetColorU32(color with { W = 0.08f }), 6f * Scale);
        drawList.AddRectFilled(start, new Vector2(start.X + 3f * Scale, end.Y), ImGui.GetColorU32(color with { W = 0.8f }), 2f * Scale);
        drawList.ChannelsMerge();
        ImGui.Spacing();
    }

    public static void HelpMarker(string text)
    {
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
        {
            using (ImRaii.Tooltip())
            {
                using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 30f))
                {
                    ImGui.TextUnformatted(text);
                }
            }
        }
    }

    public static void Status(string? message, bool error)
    {
        if (message == null)
        {
            return;
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(error ? Bad : Good, (error ? FontAwesomeIcon.ExclamationCircle : FontAwesomeIcon.CheckCircle).ToIconString());
        }

        ImGui.SameLine();
        ImGui.TextColored(error ? Bad : Good, message);
    }

    public static bool ColorEdit(string label, Vector4 current, out Vector4 result)
    {
        result = current;
        return ImGui.ColorEdit4(label, ref result, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.AlphaBar);
    }

    public static string Ellipsize(string text, float width)
    {
        if (width <= 0f)
        {
            return string.Empty;
        }

        if (ImGui.CalcTextSize(text).X <= width)
        {
            return text;
        }

        const string ellipsis = "…";
        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid]).X + ImGui.CalcTextSize(ellipsis).X <= width)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return text[..low].TrimEnd() + ellipsis;
    }

    public static void FitText(ImDrawListPtr drawList, Vector2 at, float right, uint color, string text) =>
        drawList.AddText(at, color, Ellipsize(text, right - at.X));

    public static void SameLineIfFits(float width)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < width)
        {
            ImGui.NewLine();
        }
    }

    public static int Segmented(string id, string[] labels, int active)
    {
        var padding = new Vector2(12f, 5f) * Scale;
        var height = ImGui.GetTextLineHeight() + padding.Y * 2f;
        var widths = new float[labels.Length];
        var total = 4f * Scale;
        for (var i = 0; i < labels.Length; i++)
        {
            widths[i] = ImGui.CalcTextSize(labels[i]).X + padding.X * 2f;
            total += widths[i];
        }

        var start = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var boxMax = start + new Vector2(total, height + 4f * Scale);
        drawList.AddRectFilled(start, boxMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.3f)), (height + 4f * Scale) / 2f);
        drawList.AddRect(start, boxMax, ImGui.GetColorU32(Accent with { W = 0.25f }), (height + 4f * Scale) / 2f);
        var clicked = -1;
        var x = start.X + 2f * Scale;
        for (var i = 0; i < labels.Length; i++)
        {
            var min = new Vector2(x, start.Y + 2f * Scale);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton(id + i, new Vector2(widths[i], height)))
            {
                clicked = i;
            }

            var hovered = ImGui.IsItemHovered();
            if (i == active || hovered)
            {
                drawList.AddRectFilled(min, min + new Vector2(widths[i], height), ImGui.GetColorU32(i == active ? Accent with { W = 0.55f } : Accent with { W = 0.15f }), height / 2f);
            }

            drawList.AddText(min + padding, ImGui.GetColorU32(i == active ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] : Muted), labels[i]);
            x += widths[i];
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(boxMax - start);
        return clicked;
    }

    private static readonly Dictionary<string, float> SlidePositions = new();

    public static int SlideToggle(string id, (FontAwesomeIcon Icon, string Label)[] options, int active)
    {
        var padding = new Vector2(14f, 5f) * Scale;
        var iconGap = 7f * Scale;
        var inner = 3f * Scale;
        var height = ImGui.GetTextLineHeight() + padding.Y * 2f;
        var widths = new float[options.Length];
        float iconWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            iconWidth = options.Max(o => ImGui.CalcTextSize(o.Icon.ToIconString()).X) * 0.85f;
        }

        for (var i = 0; i < options.Length; i++)
        {
            widths[i] = ImGui.CalcTextSize(options[i].Label).X + iconWidth + iconGap + padding.X * 2f;
        }

        var start = ImGui.GetCursorScreenPos();
        var total = widths.Sum() + inner * 2f;
        var outer = height + inner * 2f;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(start, start + new Vector2(total, outer), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.32f)), outer / 2f);
        drawList.AddRect(start, start + new Vector2(total, outer), ImGui.GetColorU32(Accent with { W = 0.22f }), outer / 2f);

        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        var target = (float)Math.Clamp(active, 0, options.Length - 1);
        if (!SlidePositions.TryGetValue(id, out var position))
        {
            position = target;
        }

        position += (target - position) * (1f - MathF.Exp(-16f * dt));
        if (MathF.Abs(target - position) < 0.002f)
        {
            position = target;
        }

        SlidePositions[id] = position;
        var lower = (int)MathF.Floor(position);
        var upper = Math.Min(lower + 1, options.Length - 1);
        var t = position - lower;
        float Offset(int index) => widths.Take(index).Sum();
        var thumbX = start.X + inner + Offset(lower) + (Offset(upper) - Offset(lower)) * t;
        var thumbWidth = widths[lower] + (widths[upper] - widths[lower]) * t;
        var thumbMin = new Vector2(thumbX, start.Y + inner);
        var thumbMax = thumbMin + new Vector2(thumbWidth, height);
        drawList.AddRectFilled(thumbMin, thumbMax, ImGui.GetColorU32(Accent with { W = 0.6f }), height / 2f);
        drawList.AddRectFilledMultiColor(thumbMin + new Vector2(height / 2f, 1f * Scale), new Vector2(thumbMax.X - height / 2f, thumbMin.Y + height / 2f),
            ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.14f)), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.14f)), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0f)), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0f)));
        drawList.AddRect(thumbMin, thumbMax, ImGui.GetColorU32(Accent with { W = 0.9f }), height / 2f);

        var clicked = -1;
        var x = start.X + inner;
        for (var i = 0; i < options.Length; i++)
        {
            var min = new Vector2(x, start.Y + inner);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton(id + "##slide" + i, new Vector2(widths[i], height)) && i != active)
            {
                clicked = i;
            }

            var hovered = ImGui.IsItemHovered();
            var weight = Math.Clamp(1f - MathF.Abs(position - i), 0f, 1f);
            var muted = Muted;
            var text = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
            var color = Vector4.Lerp(hovered ? Vector4.Lerp(muted, text, 0.6f) : muted, text, weight);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = options[i].Icon.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph) * 0.85f;
                drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.85f, min + new Vector2(padding.X + (iconWidth - glyphSize.X) / 2f, (height - glyphSize.Y) / 2f), ImGui.GetColorU32(Vector4.Lerp(color, Glow, weight * 0.6f)), glyph);
            }

            drawList.AddText(min + new Vector2(padding.X + iconWidth + iconGap, padding.Y), ImGui.GetColorU32(color), options[i].Label);
            x += widths[i];
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(total, outer));
        return clicked;
    }

    public static float FieldWidth(float preferred) => MathF.Min(preferred * Scale, MathF.Max(80f * Scale, ImGui.GetContentRegionAvail().X - 160f * Scale));

    public static bool DangerButton(FontAwesomeIcon icon, string label)
    {
        using (ImRaii.PushColor(ImGuiCol.Button, Bad with { W = 0.18f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, Bad with { W = 0.35f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonActive, Bad with { W = 0.5f }))
        {
            return Dalamud.Interface.Components.ImGuiComponents.IconButtonWithText(icon, label);
        }
    }

    public static bool ConfirmPopup(string id, string text, string confirmLabel)
    {
        var confirmed = false;
        using var popup = ImRaii.Popup(id);
        if (!popup)
        {
            return false;
        }

        ImGui.TextUnformatted(text);
        ImGui.Spacing();
        if (DangerButton(FontAwesomeIcon.TrashAlt, confirmLabel))
        {
            confirmed = true;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("Common.Cancel")))
        {
            ImGui.CloseCurrentPopup();
        }

        return confirmed;
    }

    public static bool MenuItem(FontAwesomeIcon icon, string label, bool enabled = true, Vector4? color = null, string? shortcut = null, bool selected = false)
    {
        var font = ImGui.GetFontSize();
        var spaceWidth = MathF.Max(1f, ImGui.CalcTextSize(" ").X);
        var gutter = new string(' ', (int)MathF.Ceiling(font * 1.45f / spaceWidth));
        var tailWidth = shortcut != null ? ImGui.CalcTextSize(shortcut).X + font : font * 1.6f;
        var tail = new string(' ', (int)MathF.Ceiling(tailWidth / spaceWidth));
        var accent = Accent;
        bool clicked;
        using (ImRaii.Disabled(!enabled))
        using (ImRaii.PushColor(ImGuiCol.HeaderHovered, accent with { W = 0.16f })
                   .Push(ImGuiCol.HeaderActive, accent with { W = 0.3f })
                   .Push(ImGuiCol.Header, accent with { W = 0.12f }))
        using (ImRaii.PushColor(ImGuiCol.Text, color ?? accent, color != null || selected))
        {
            clicked = ImGui.Selectable(gutter + label + tail + "##" + label, false);
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var drawList = ImGui.GetWindowDrawList();
        if (enabled && ImGui.IsItemHovered())
        {
            var pad = new Vector2(3f, 1f) * Scale;
            drawList.AddRect(min - pad, max + pad, ImGui.GetColorU32(accent with { W = 0.85f }), 4f * Scale, ImDrawFlags.None, 1.5f * Scale);
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var size = ImGui.CalcTextSize(glyph) * 0.9f;
            var slot = font * 1.2f;
            var tint = (color ?? accent) with { W = enabled ? 1f : 0.35f };
            drawList.AddText(UiBuilder.IconFont, font * 0.9f, new Vector2(min.X + ((slot - size.X) / 2f), min.Y + ((max.Y - min.Y - size.Y) / 2f)), ImGui.GetColorU32(tint), glyph);
            if (selected)
            {
                var check = FontAwesomeIcon.Check.ToIconString();
                var checkSize = ImGui.CalcTextSize(check) * 0.85f;
                drawList.AddText(UiBuilder.IconFont, font * 0.85f, new Vector2(max.X - checkSize.X - 4f * Scale, min.Y + ((max.Y - min.Y - checkSize.Y) / 2f)), ImGui.GetColorU32(accent), check);
            }
        }

        if (!selected && shortcut != null)
        {
            var shortcutSize = ImGui.CalcTextSize(shortcut);
            drawList.AddText(new Vector2(max.X - shortcutSize.X - 4f * Scale, min.Y + ((max.Y - min.Y - shortcutSize.Y) / 2f)), ImGui.GetColorU32(Muted), shortcut);
        }

        return clicked && enabled;
    }

    public static bool BeginIconMenu(FontAwesomeIcon icon, string label)
    {
        var font = ImGui.GetFontSize();
        var spaceWidth = MathF.Max(1f, ImGui.CalcTextSize(" ").X);
        var gutter = new string(' ', (int)MathF.Ceiling(font * 1.45f / spaceWidth));
        bool open;
        using (ImRaii.PushColor(ImGuiCol.HeaderHovered, Accent with { W = 0.16f }).Push(ImGuiCol.Header, Accent with { W = 0.12f }))
        {
            open = ImGui.BeginMenu(gutter + label + "##" + label);
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var size = ImGui.CalcTextSize(glyph) * 0.9f;
            var slot = font * 1.2f;
            ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, font * 0.9f, new Vector2(min.X + ((slot - size.X) / 2f), min.Y + ((max.Y - min.Y - size.Y) / 2f)), ImGui.GetColorU32(Accent), glyph);
        }

        return open;
    }

    public static void EmptyState(FontAwesomeIcon icon, string title, string text, string? buttonLabel, Action? action)
    {
        var avail = ImGui.GetContentRegionAvail();
        var width = MathF.Min(420f * Scale, avail.X - 20f * Scale);
        var startY = ImGui.GetCursorPosY() + MathF.Max(10f * Scale, (avail.Y * 0.25f) - 60f * Scale);
        var drawList = ImGui.GetWindowDrawList();
        var bob = MathF.Sin(Environment.TickCount64 / 600f) * 3f * Scale;
        ImGui.SetCursorPosY(startY);
        var center = new Vector2(ImGui.GetCursorScreenPos().X + (avail.X / 2f), ImGui.GetCursorScreenPos().Y + 34f * Scale + bob);
        drawList.AddCircleFilled(center, 34f * Scale, ImGui.GetColorU32(Accent with { W = 0.12f }));
        drawList.AddCircle(center, 34f * Scale, ImGui.GetColorU32(Accent with { W = 0.35f }), 0, 1.5f * Scale);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var size = ImGui.CalcTextSize(glyph) * 1.8f;
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 1.8f, center - (size / 2f), ImGui.GetColorU32(Accent), glyph);
        }

        ImGui.Dummy(new Vector2(1f, 80f * Scale));
        using (plugin?.NavFont?.Push())
        {
            var titleSize = ImGui.CalcTextSize(title);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail.X - titleSize.X) / 2f));
            ImGui.TextColored(Glow, title);
        }

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail.X - width) / 2f));
        using (ImRaii.PushColor(ImGuiCol.Text, Muted))
        using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + width))
        {
            ImGui.TextWrapped(text);
        }

        if (buttonLabel != null && action != null)
        {
            ImGui.Spacing();
            var buttonWidth = Dalamud.Interface.Components.ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.UserCheck, buttonLabel);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail.X - buttonWidth) / 2f));
            using (ImRaii.PushColor(ImGuiCol.Button, Accent with { W = 0.6f }))
            {
                if (Dalamud.Interface.Components.ImGuiComponents.IconButtonWithText(FontAwesomeIcon.UserCheck, buttonLabel))
                {
                    action();
                }
            }
        }
    }
}
