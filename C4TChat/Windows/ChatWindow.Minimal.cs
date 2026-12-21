using System;
using System.Numerics;
using C4TChat.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TChat.Windows;

internal sealed partial class ChatWindow
{
    private static float MinimalMoreButtonWidth() => ImGui.GetFrameHeight();

    internal static string MessengerStyleName(MessengerStyle style) =>
        style == MessengerStyle.WhatsApp ? Loc.T("Tabs.MessengerWhatsApp") : Loc.T("Tabs.MessengerDiscord");

    private static string MessengerStyleTooltip(MessengerStyle style) =>
        style == MessengerStyle.WhatsApp ? Loc.T("Tabs.MessengerWhatsAppTooltip") : Loc.T("Tabs.MessengerDiscordTooltip");

    internal static bool DrawMessengerViewControls(string id, string label, Configuration config, ref bool enabled, ref MessengerStyle style, bool inMenu)
    {
        var changed = ImGui.Checkbox(label + "##messenger" + id, ref enabled);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.DiscordModeTooltip"));
        }

        var options = new[] { MessengerStyle.Discord, MessengerStyle.WhatsApp };
        if (inMenu)
        {
            using var menu = AccentMenu(Loc.T("Tabs.MessengerStyle") + ": " + MessengerStyleName(style) + "##messengerStyle" + id, config, FontAwesomeIcon.Comments);
            if (menu.Success)
            {
                foreach (var option in options)
                {
                    if (AccentMenuItem(MessengerStyleName(option), enabled && style == option, config))
                    {
                        style = option;
                        enabled = true;
                        changed = true;
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(MessengerStyleTooltip(option));
                    }
                }
            }

            return changed;
        }

        using (ImRaii.PushIndent())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(Loc.T("Tabs.MessengerStyle") + ":");
            foreach (var option in options)
            {
                ImGui.SameLine();
                if (ImGui.RadioButton(MessengerStyleName(option) + "##messengerStyle" + id + option, style == option))
                {
                    style = option;
                    enabled = true;
                    changed = true;
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(MessengerStyleTooltip(option));
                }
            }
        }

        return changed;
    }

    private void DrawMinimalMoreButton(Configuration config, CharacterState state, Vector2 rowOrigin, float rowWidth, float stripHeight)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var width = MinimalMoreButtonWidth();
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(rowOrigin.X + rowWidth - width, rowOrigin.Y));
        var highlight = searchOpen || loadedHistoryEntries != null;
        if (DrawFlatIconButton("##minimalMore", FontAwesomeIcon.EllipsisH, highlight ? SearchHighlightColor : null, width, 0.8f))
        {
            ImGui.OpenPopup("##minimalToolbar");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(loadedHistoryEntries != null ? $"{Loc.T("ChatLog.ExpandToolbar")} ({loadedHistoryLabel})" : Loc.T("ChatLog.ExpandToolbar"));
        }

        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(6f, 6f) * scale)
                   .Push(ImGuiStyleVar.ItemSpacing, new Vector2(4f, 4f) * scale))
        using (var popup = ImRaii.Popup("##minimalToolbar"))
        {
            if (popup.Success)
            {
                DrawLogToolbar(config, state);
            }
        }

        var windowPos = ImGui.GetWindowPos();
        var lineY = rowOrigin.Y + stripHeight;
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(windowPos.X, lineY),
            new Vector2(windowPos.X + ImGui.GetWindowWidth(), lineY),
            ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)),
            1f);
        ImGui.SetCursorScreenPos(new Vector2(rowOrigin.X, lineY + (1f * scale)));
        ImGui.Dummy(Vector2.Zero);
    }

    private static bool DrawMinimalStripTab(string label, string id, bool selected, Vector2 size, int unread, bool important, Vector4? textColor, Vector4? background, Configuration config, FontAwesomeIcon? icon, Vector2 min, Vector2 max, bool hovered, Vector4 accent)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var drawList = ImGui.GetWindowDrawList();
        var style = ImGui.GetStyle();
        if (background is { } custom)
        {
            var inset = new Vector2(0f, MathF.Min(2f * scale, size.Y * 0.12f));
            drawList.AddRectFilled(min + inset, max - inset, ImGui.GetColorU32(custom), 3f * scale);
        }

        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Header, Vector4.Zero)
                   .Push(ImGuiCol.HeaderHovered, Vector4.Zero)
                   .Push(ImGuiCol.HeaderActive, Vector4.Zero))
        {
            clicked = ImGui.Selectable(id, selected, ImGuiSelectableFlags.None, size);
        }

        var text = style.Colors[(int)ImGuiCol.Text];
        var color = selected || hovered ? text : style.Colors[(int)ImGuiCol.TextDisabled];
        if (unread > 0 && !selected)
        {
            color = text with { W = text.W * 0.92f };
            if (textColor != null)
            {
                var pulse = (MathF.Sin(Environment.TickCount64 / 260f) + 1f) * 0.5f;
                color = Vector4.Lerp(color, accent with { W = 1f }, pulse);
            }
        }

        var textSize = ImGui.CalcTextSize(label);
        var x = min.X + (style.FramePadding.X * 1.25f);
        var y = min.Y + ((size.Y - textSize.Y) / 2f);
        var contentStart = x;
        if (icon is { } tabIcon)
        {
            var iconColor = selected ? accent : color;
            TabIconPicker.DrawIcon(drawList, tabIcon, new Vector2(x, y), textSize.Y, ImGui.GetColorU32(iconColor));
            x += TabIconPicker.IconWidth(tabIcon) + StripTabIconGap;
        }

        drawList.AddText(new Vector2(x, y), ImGui.GetColorU32(color), label);
        var contentEnd = x + textSize.X;

        if (unread > 0)
        {
            var badge = UnreadLabel(unread, important);
            var fontSize = ImGui.GetFontSize() * 0.78f;
            var badgeColor = important ? new Vector4(0.95f, 0.68f, 0.12f, 1f) : accent with { W = 1f };
            var badgePos = new Vector2(contentEnd + (4f * scale), y - (1f * scale));
            drawList.AddText(ImGui.GetFont(), fontSize, badgePos, ImGui.GetColorU32(badgeColor), badge);
        }

        var lineHeight = MathF.Max(1f, 2f * scale);
        if (selected)
        {
            drawList.AddRectFilled(
                new Vector2(contentStart, max.Y - lineHeight),
                new Vector2(contentEnd, max.Y),
                ImGui.GetColorU32(accent with { W = 1f }),
                lineHeight / 2f);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(
                new Vector2(contentStart, max.Y - MathF.Max(1f, scale)),
                new Vector2(contentEnd, max.Y),
                ImGui.GetColorU32(text with { W = 0.22f }));
        }

        return clicked;
    }
}
