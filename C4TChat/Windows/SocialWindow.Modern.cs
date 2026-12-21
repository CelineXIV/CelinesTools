using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TChat.Windows;

internal sealed unsafe partial class SocialWindow
{
    private void DrawModernTabStrip(Configuration config)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var tabs = new (SocialTab Tab, FontAwesomeIcon Icon, string Label)[]
        {
            (SocialTab.Party, FontAwesomeIcon.Users, Loc.T("Social.TabParty")),
            (SocialTab.Friends, FontAwesomeIcon.UserFriends, Loc.T("Social.TabFriends")),
            (SocialTab.Search, FontAwesomeIcon.Search, Loc.T("Social.TabSearch")),
        };

        var height = ImGui.GetFrameHeight() + (2f * scale);
        var inner = 3f * scale;
        var gap = 2f * scale;
        var total = 0f;
        foreach (var (_, icon, label) in tabs)
        {
            total += ChatWindow.StripTabWidth(label, 0, false, icon) + (8f * scale);
        }

        total += gap * (tabs.Length - 1);
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(total + (inner * 2f), height + (inner * 2f));
        ImGui.GetWindowDrawList().AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.045f)), (max.Y - min.Y) / 2f);
        ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)), (max.Y - min.Y) / 2f);

        ImGui.SetCursorScreenPos(min + new Vector2(inner, inner));
        using (ImRaii.PushStyle(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.5f, 0.5f)))
        {
            for (var i = 0; i < tabs.Length; i++)
            {
                var (tab, icon, label) = tabs[i];
                if (i > 0)
                {
                    ImGui.SameLine(0f, gap);
                }

                var selected = activeTab == tab;
                var size = new Vector2(ChatWindow.StripTabWidth(label, 0, false, icon) + (8f * scale), height);
                if (ChatWindow.DrawStripTab(label, "##stripTab" + tab, selected, size, 0, false, null, null, config, icon) && !selected)
                {
                    SwitchTab(tab);
                }
            }
        }

        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, min.Y + inner + ((height - ImGui.GetFrameHeight()) / 2f)));
        DrawViewOptions(config);
        ImGui.SetCursorScreenPos(new Vector2(min.X, max.Y));
        ImGui.Dummy(new Vector2(1f, 4f * scale));
    }

    private bool DrawModernSection(string text, int count, Vector4 color, bool foldable, bool collapsed)
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (ImGui.GetCursorPosY() > 1f)
        {
            ImGui.Dummy(new Vector2(1f, 8f * scale));
        }

        var fontSize = ImGui.GetFontSize() * 0.82f;
        var label = (foldable ? (collapsed ? "\u25b8 " : "\u25be ") : string.Empty) + text.ToUpperInvariant();
        var labelSize = ImGui.CalcTextSize(label) * 0.82f;
        var countText = count.ToString();
        var countSize = ImGui.CalcTextSize(countText) * 0.82f;
        var width = ImGui.GetContentRegionAvail().X;
        var height = MathF.Max(labelSize.Y, countSize.Y) + (6f * scale);
        var pos = ImGui.GetCursorScreenPos();

        var clicked = false;
        if (foldable)
        {
            clicked = ImGui.InvisibleButton("##section" + text, new Vector2(width, height));
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
        }
        else
        {
            ImGui.Dummy(new Vector2(width, height));
        }

        var drawList = ImGui.GetWindowDrawList();
        var textPos = pos + new Vector2(4f * scale, (height - labelSize.Y) / 2f);
        drawList.AddText(ImGui.GetFont(), fontSize, textPos, ImGui.GetColorU32(color with { W = MathF.Min(1f, color.W) * 0.95f }), label);

        var pillPad = new Vector2(6f, 1f) * scale;
        var pillMin = new Vector2(textPos.X + labelSize.X + (8f * scale), pos.Y + ((height - countSize.Y) / 2f) - pillPad.Y);
        var pillMax = pillMin + countSize + (pillPad * 2f);
        drawList.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(color with { W = 0.18f }), (pillMax.Y - pillMin.Y) / 2f);
        drawList.AddText(ImGui.GetFont(), fontSize, pillMin + pillPad, ImGui.GetColorU32(color with { W = 1f }), countText);
        return clicked;
    }

    private bool ToolbarIcon(string id, FontAwesomeIcon icon, Vector4? color)
    {
        if (ModernStyle.On(plugin.Configuration))
        {
            return ChatWindow.DrawFlatIconButton(id, icon, color, ImGui.GetFrameHeight(), 0.8f);
        }

        using (ImRaii.PushColor(ImGuiCol.Text, color ?? Vector4.Zero, color != null))
        {
            return ImGuiComponents.IconButton(id, icon);
        }
    }
}
