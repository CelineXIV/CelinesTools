using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TChat.Windows;

internal sealed partial class ChatWindow
{
    private (Vector2 Min, Vector2 Max) BeginModernSearchInput(Configuration config, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var frameHeight = ImGui.GetFrameHeight();
        var height = frameHeight + (4f * scale);
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(MathF.Max(60f * scale, width), height);
        var rounding = height / 2f;
        var accent = C4tTheme.ActiveMarkerColor(config);
        var drawList = ImGui.GetWindowDrawList();
        var active = searchInputWasActive;

        drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, active ? 0.075f : 0.055f)), rounding);
        drawList.AddRect(min, max, ImGui.GetColorU32(active ? accent with { W = 0.85f } : new Vector4(1f, 1f, 1f, 0.08f)), rounding, ImDrawFlags.None, (active ? 1.5f : 1f) * scale);

        var iconSlot = height;
        var glyph = FontAwesomeIcon.Search.ToIconString();
        var iconScale = 0.8f;
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            glyphSize = ImGui.CalcTextSize(glyph) * iconScale;
        }

        var iconColor = active ? accent with { W = 1f } : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
        drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * iconScale, min + new Vector2((iconSlot - glyphSize.X) / 2f + (2f * scale), (height - glyphSize.Y) / 2f), ImGui.GetColorU32(iconColor), glyph);

        var clearSlot = searchInput.Length > 0 ? height : height * 0.4f;
        ImGui.SetCursorScreenPos(new Vector2(min.X + iconSlot, min.Y + ((height - frameHeight) / 2f)));
        ImGui.SetNextItemWidth(MathF.Max(20f * scale, max.X - min.X - iconSlot - clearSlot));
        return (min, max);
    }

    private void EndModernSearchInput(Vector2 min, Vector2 max, bool detached)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var frameHeight = ImGui.GetFrameHeight();
        var height = max.Y - min.Y;
        var buttonY = min.Y + ((height - frameHeight) / 2f);
        if (searchInput.Length > 0)
        {
            ImGui.SetCursorScreenPos(new Vector2(max.X - height + ((height - frameHeight) / 2f), buttonY));
            if (DrawFlatIconButton("##searchClear", FontAwesomeIcon.Times, null, frameHeight, 0.7f))
            {
                searchInput = string.Empty;
                searchInputDirty = true;
                searchInputChangedAt = DateTime.Now;
                searchFocusInput = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Search.ClearInput"));
            }
        }

        if (!detached)
        {
            ImGui.SetCursorScreenPos(new Vector2(max.X + ImGui.GetStyle().ItemSpacing.X, buttonY));
            if (DrawFlatIconButton("##searchClose", FontAwesomeIcon.ChevronRight, null, frameHeight, 0.8f))
            {
                CloseSearchPanel();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Search.Close"));
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(min.X, max.Y));
        ImGui.Dummy(new Vector2(1f, 2f * scale));
    }

    private static bool SearchIconButton(string id, FontAwesomeIcon icon, Vector4? color, bool modern)
    {
        if (modern)
        {
            return DrawFlatIconButton(id, icon, color, ImGui.GetFrameHeight(), 0.8f);
        }

        using (ImRaii.PushColor(ImGuiCol.Text, color ?? Vector4.Zero, color != null))
        {
            return ImGuiComponents.IconButton(id, icon);
        }
    }

    private static void DrawModernSearchDayLabel(string label, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var text = label.ToUpperInvariant();
        var fontSize = ImGui.GetFontSize() * 0.82f;
        var textSize = ImGui.CalcTextSize(text) * 0.82f;
        var pos = ImGui.GetCursorScreenPos() + new Vector2(2f * scale, 3f * scale);
        var drawList = ImGui.GetWindowDrawList();
        var muted = ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
        drawList.AddText(ImGui.GetFont(), fontSize, pos, ImGui.GetColorU32(muted), text);
        var lineY = pos.Y + (textSize.Y / 2f);
        drawList.AddLine(new Vector2(pos.X + textSize.X + (8f * scale), lineY), new Vector2(pos.X + width - (4f * scale), lineY), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.07f)));
        ImGui.Dummy(new Vector2(width, textSize.Y + (6f * scale)));
    }

    private void DrawModernSearchCollapsedBar(Configuration config, Vector4 accent)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var label = "\u2039  " + Loc.T("Search.BackToResults", searchResults.Count);
        var term = "\"" + searchTerm + "\"";
        var height = ImGui.GetFrameHeight();
        var padX = 12f * scale;
        var labelSize = ImGui.CalcTextSize(label);
        var termSize = ImGui.CalcTextSize(term);
        var width = labelSize.X + termSize.X + (padX * 2f) + (8f * scale) + height;
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(width, height);

        var clicked = ImGui.InvisibleButton("##backToResults", new Vector2(width - height, height));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = hovered ? 0.26f : 0.16f }), height / 2f);
        drawList.AddRect(min, max, ImGui.GetColorU32(accent with { W = 0.45f }), height / 2f, ImDrawFlags.None, 1f * scale);
        var textY = min.Y + ((height - labelSize.Y) / 2f);
        drawList.AddText(new Vector2(min.X + padX, textY), ImGui.GetColorU32(accent with { W = 1f }), label);
        drawList.AddText(new Vector2(min.X + padX + labelSize.X + (8f * scale), textY), ImGui.GetColorU32(ImGuiCol.TextDisabled), term);

        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorScreenPos(new Vector2(max.X - height, min.Y));
        if (DrawFlatIconButton("##closeSearch", FontAwesomeIcon.Times, null, height, 0.7f))
        {
            CloseSearchPanel();
        }

        if (clicked)
        {
            searchCollapsed = false;
        }

        ImGui.Dummy(new Vector2(1f, 2f * scale));
    }
}
