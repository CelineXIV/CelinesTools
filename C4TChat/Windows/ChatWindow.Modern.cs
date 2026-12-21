using System;
using System.Collections.Generic;
using System.Numerics;
using C4TChat.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TChat.Windows;

internal sealed partial class ChatWindow
{
    private readonly Dictionary<long, Vector2> bubbleSizeCache = new();
    private float messengerToolbarWidth;
    private Vector2 capsuleMin;
    private Vector2 capsuleMax;
    private bool capsuleValid;
    private bool suppressDiscordAvatar;
    private readonly List<(float Top, float Bottom, bool Important)> sidebarUnreadItems = new();
    private readonly List<(Vector2 Min, Vector2 Max)> overflowPillRects = new();

    private sealed class EndChildScope : IDisposable
    {
        public static readonly EndChildScope Instance = new();

        public void Dispose() => ImGui.EndChild();
    }

    private static float ModernWindowRounding => 14f * ImGuiHelpers.GlobalScale;

    private float SidebarWidth(Configuration config, float windowWidth)
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (config.ModernSidebarCollapsed)
        {
            return MathF.Round(52f * scale);
        }

        var widest = ImGui.CalcTextSize("C4T Chat").X + (40f * scale);
        foreach (var tab in config.ChatTabs)
        {
            widest = MathF.Max(widest, ImGui.CalcTextSize(tab.Name).X);
        }

        var wanted = widest + (ImGui.GetTextLineHeight() * 1.35f) + (60f * scale);
        return MathF.Round(Math.Clamp(wanted, 130f * scale, MathF.Min(210f * scale, windowWidth * 0.4f)));
    }

    private void DrawSidebar(Configuration config, CharacterState state, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var windowPos = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var drawList = ImGui.GetWindowDrawList();
        var collapsed = config.ModernSidebarCollapsed;

        var sidebarBg = C4tTheme.Active(config)?.LogBg ?? new Vector4(0.047f, 0.055f, 0.075f, 1f);
        drawList.AddRectFilled(
            windowPos,
            windowPos + new Vector2(width, windowSize.Y),
            ImGui.GetColorU32(sidebarBg with { W = Math.Clamp(currentOpacity + 0.08f, 0.2f, 1f) }),
            ModernWindowRounding,
            ImDrawFlags.RoundCornersLeft);
        drawList.AddLine(windowPos + new Vector2(width, 0f), windowPos + new Vector2(width, windowSize.Y), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.05f)));

        ImGui.SetCursorScreenPos(windowPos);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(collapsed ? 6f : 8f, 10f) * scale)
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(4f, 3f) * scale);
        using var sidebar = ImRaii.Child("##modernSidebar", new Vector2(width, windowSize.Y), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground);
        if (!sidebar.Success)
        {
            return;
        }

        DrawSidebarHeader(config, collapsed);
        ImGui.Dummy(new Vector2(1f, 4f * scale));

        var bottomHeight = ImGui.GetFrameHeight() + (8f * scale);
        using (var list = ImRaii.Child("##modernSidebarList", new Vector2(-1f, -bottomHeight), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground))
        {
            if (list.Success)
            {
                DrawSidebarEntries(config, state, collapsed);
            }
        }

        var accent = C4tTheme.ActiveMarkerColor(config);
        var buttonSize = ImGui.GetFrameHeight();
        if (collapsed)
        {
            ImGui.SetCursorPosX(MathF.Max(0f, (ImGui.GetWindowWidth() - buttonSize) / 2f));
        }

        if (DrawFlatIconButton("##sidebarSettings", FontAwesomeIcon.Cog, null, buttonSize, 0.8f))
        {
            plugin.ToggleSettingsWindow();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.Settings"));
        }

        if (!collapsed)
        {
            ImGui.SameLine();
            if (DrawFlatIconButton("##sidebarSetup", FontAwesomeIcon.Magic, accent, buttonSize, 0.8f))
            {
                plugin.OpenSettingsPage(SettingsPage.Setup);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Nav.Setup"));
            }
        }
    }

    private void DrawSidebarHeader(Configuration config, bool collapsed)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var buttonSize = ImGui.GetFrameHeight();
        var start = ImGui.GetCursorScreenPos();
        var accent = C4tTheme.ActiveMarkerColor(config);
        if (collapsed)
        {
            ImGui.SetCursorPosX(MathF.Max(0f, (ImGui.GetWindowWidth() - buttonSize) / 2f));
            if (DrawFlatIconButton("##sidebarExpand", FontAwesomeIcon.Bars, null, buttonSize, 0.8f))
            {
                config.ModernSidebarCollapsed = false;
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Modern.ExpandSidebar"));
            }

            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var lineHeight = ImGui.GetTextLineHeight();
        var y = start.Y + ((buttonSize - lineHeight) / 2f);
        var dot = new Vector2(start.X + (5f * scale), y + (lineHeight / 2f));
        drawList.AddCircleFilled(dot, 4f * scale, ImGui.GetColorU32(accent));
        drawList.AddCircle(dot, 7f * scale, ImGui.GetColorU32(accent with { W = 0.35f }), 0, 1.5f * scale);
        drawList.AddText(new Vector2(start.X + (17f * scale), y), ImGui.GetColorU32(ImGuiCol.Text), "C4T Chat");

        ImGui.SetCursorScreenPos(new Vector2(start.X + ImGui.GetContentRegionAvail().X - buttonSize, start.Y));
        if (DrawFlatIconButton("##sidebarCollapse", FontAwesomeIcon.AngleDoubleLeft, null, buttonSize, 0.75f))
        {
            config.ModernSidebarCollapsed = true;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Modern.CollapseSidebar"));
        }
    }

    private void DrawSidebarSection(string label, bool collapsed)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Dummy(new Vector2(1f, 4f * scale));
        if (collapsed)
        {
            var min = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            ImGui.GetWindowDrawList().AddLine(min + new Vector2(width * 0.25f, 0f), min + new Vector2(width * 0.75f, 0f), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.1f)), 1f * scale);
            ImGui.Dummy(new Vector2(1f, 4f * scale));
            return;
        }

        var pos = ImGui.GetCursorScreenPos() + new Vector2(6f * scale, 0f);
        var fontSize = ImGui.GetFontSize() * 0.78f;
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), fontSize, pos, ImGui.GetColorU32(ImGuiCol.TextDisabled), label.ToUpperInvariant());
        ImGui.Dummy(new Vector2(1f, fontSize + (3f * scale)));
    }

    private void DrawSidebarEntries(Configuration config, CharacterState state, bool collapsed)
    {
        string? closedTarget = null;
        sidebarUnreadItems.Clear();
        DrawSidebarSection(Loc.T("Modern.Channels"), collapsed);

        foreach (var tab in config.ChatTabs.ToArray())
        {
            if (plugin.IsTabInSecondaryWindow(tab.Id))
            {
                continue;
            }

            var unread = fixedTabUnreadCounts.GetValueOrDefault(tab.Id);
            var important = fixedTabMentionCounts.GetValueOrDefault(tab.Id) > 0;
            var isSelected = string.IsNullOrEmpty(activeWhisperTabTarget) && !noviceNetworkTabActive && activeTabId == tab.Id;
            var clicked = DrawSidebarItem("##sbTab" + tab.Id, tab.Name, tab.Icon ?? FontAwesomeIcon.Hashtag, null, isSelected, unread, important, null, tab.BackgroundColor ?? (config.TabStripBackgroundColorEnabled ? config.TabStripBackgroundColor : (Vector4?)null), collapsed, false, out _);

            if (!tab.PositionLocked)
            {
                TabDragHelper.HandleHoverAndTearOff(tab.Id.ToString(), tab.Name, dropPos =>
                {
                    if (!plugin.HasSecondaryWindow)
                    {
                        plugin.MoveTabToSecondaryWindow(tab.Id, dropPos);
                    }
                });
                if (TabDragHelper.DrawReorderTarget(tab.Id.ToString(), out var insertBefore, true) is { } droppedTabIdStr
                    && Guid.TryParse(droppedTabIdStr, out var droppedTabId))
                {
                    plugin.MoveTabToMainWindow(droppedTabId);
                    var draggedIndex = config.ChatTabs.FindIndex(t => t.Id == droppedTabId);
                    if (draggedIndex >= 0)
                    {
                        var draggedTab = config.ChatTabs[draggedIndex];
                        config.ChatTabs.RemoveAt(draggedIndex);
                        var targetIndex = config.ChatTabs.IndexOf(tab);
                        config.ChatTabs.Insert(insertBefore ? targetIndex : targetIndex + 1, draggedTab);
                        plugin.SaveConfiguration();
                    }
                }
            }

            if (clicked && loadedHistoryEntries != null)
            {
                ReturnToLive();
            }

            if (clicked && !isSelected)
            {
                SwitchToFixedTab(config, state, tab);
                fixedTabUnreadCounts.Remove(tab.Id);
                fixedTabMentionCounts.Remove(tab.Id);
            }

            DrawFixedTabQuickEdit(tab);
        }

        if (NoviceNetworkService.IsConnected)
        {
            var clicked = DrawSidebarItem("##sbNovice", Loc.T("Channel.NoviceNetwork"), FontAwesomeIcon.Seedling, null, noviceNetworkTabActive, noviceNetworkUnread, false, null, null, collapsed, false, out _);
            if (clicked && !noviceNetworkTabActive)
            {
                EnterNoviceNetworkView(state);
                noviceNetworkUnread = 0;
            }
        }
        else if (noviceNetworkTabActive)
        {
            noviceNetworkTabActive = false;
            noviceNetworkUnread = 0;
            ViewChanged?.Invoke();
        }

        var whispers = state.RecentWhisperTargets.ToArray();
        var anyWhisper = false;
        foreach (var targetName in whispers)
        {
            if (plugin.IsWhisperInSecondaryWindow(targetName))
            {
                continue;
            }

            if (!anyWhisper)
            {
                DrawSidebarSection(Loc.T("Modern.Whispers"), collapsed);
                anyWhisper = true;
            }

            var unread = whisperUnreadCounts.GetValueOrDefault(targetName);
            var isSelected = activeWhisperTabTarget == targetName;
            var blinking = unread > 0 && config.BlinkUnreadWhisperTabs;
            var bg = config.WhisperTabBackgroundColours.TryGetValue(targetName, out var customBg) ? customBg : config.TabStripBackgroundColorEnabled ? config.TabStripBackgroundColor : (Vector4?)null;
            var clicked = DrawSidebarItem("##sbWhisper" + targetName, FirstName(targetName), FontAwesomeIcon.CommentDots, targetName, isSelected, unread, false, blinking ? BlinkColor() : null, bg, collapsed, true, out var closeClicked);

            var locked = state.LockedWhisperTargets.Contains(targetName);
            if (!locked)
            {
                TabDragHelper.HandleHoverAndTearOff(targetName, FirstName(targetName), dropPos =>
                {
                    if (!plugin.HasSecondaryWindow)
                    {
                        plugin.MoveWhisperToSecondaryWindow(targetName, dropPos);
                    }
                });
                if (TabDragHelper.DrawReorderTarget(targetName, out var insertBefore, true) is { } droppedTargetName
                    && !Guid.TryParse(droppedTargetName, out _))
                {
                    plugin.MoveWhisperToMainWindow(droppedTargetName);
                    var draggedIndex = state.RecentWhisperTargets.IndexOf(droppedTargetName);
                    if (draggedIndex >= 0)
                    {
                        state.RecentWhisperTargets.RemoveAt(draggedIndex);
                        var targetIndex = state.RecentWhisperTargets.IndexOf(targetName);
                        state.RecentWhisperTargets.Insert(insertBefore ? targetIndex : targetIndex + 1, droppedTargetName);
                        plugin.SaveConfiguration();
                    }
                }
            }

            if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
            {
                closedTarget = targetName;
            }

            if (closeClicked)
            {
                closedTarget = targetName;
            }
            else
            {
                if (clicked && loadedHistoryEntries != null)
                {
                    ReturnToLive();
                }

                if (clicked && !isSelected)
                {
                    EnterWhisperView(config, state, targetName);
                    whisperUnreadCounts.Remove(targetName);
                    plugin.SaveConfiguration();
                }
            }

            if (DrawWhisperTabQuickEdit(state, targetName))
            {
                closedTarget = targetName;
            }
        }

        pendingTabForceSelect = null;
        pendingFixedTabForceSelect = null;

        DrawSidebarOverflowHints(config, collapsed);

        if (closedTarget != null)
        {
            CloseWhisperTab(config, state, closedTarget);
        }
    }

    private void DrawSidebarOverflowHints(Configuration config, bool collapsed)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var scrollY = ImGui.GetScrollY();
        var maxScroll = ImGui.GetScrollMaxY();
        var windowPos = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var viewTop = scrollY;
        var viewBottom = scrollY + windowSize.Y;
        var drawList = ImGui.GetWindowDrawList();
        drawList.PushClipRect(windowPos, windowPos + windowSize, false);
        overflowPillRects.Clear();

        var bg = (C4tTheme.Active(config)?.LogBg ?? new Vector4(0.047f, 0.055f, 0.075f, 1f)) with { W = 1f };
        var fade = 18f * scale;
        if (scrollY > 0.5f)
        {
            drawList.AddRectFilledMultiColor(windowPos, windowPos + new Vector2(windowSize.X, fade), ImGui.GetColorU32(bg with { W = 0.9f }), ImGui.GetColorU32(bg with { W = 0.9f }), ImGui.GetColorU32(bg with { W = 0f }), ImGui.GetColorU32(bg with { W = 0f }));
        }

        if (scrollY < maxScroll - 0.5f)
        {
            var bottomStart = windowPos + new Vector2(0f, windowSize.Y - fade);
            drawList.AddRectFilledMultiColor(bottomStart, windowPos + windowSize, ImGui.GetColorU32(bg with { W = 0f }), ImGui.GetColorU32(bg with { W = 0f }), ImGui.GetColorU32(bg with { W = 0.9f }), ImGui.GetColorU32(bg with { W = 0.9f }));
        }

        var above = 0;
        var below = 0;
        var aboveImportant = false;
        var belowImportant = false;
        float? firstAbove = null;
        float? firstBelow = null;
        foreach (var (top, bottom, important) in sidebarUnreadItems)
        {
            if (bottom <= viewTop + (2f * scale))
            {
                above++;
                aboveImportant |= important;
                firstAbove = firstAbove is { } a ? MathF.Max(a, top) : top;
            }
            else if (top >= viewBottom - (2f * scale))
            {
                below++;
                belowImportant |= important;
                firstBelow = firstBelow is { } b ? MathF.Min(b, top) : top;
            }
        }

        if (above > 0 && firstAbove is { } targetAbove
            && DrawOverflowPill(config, collapsed, true, above, aboveImportant, windowPos, windowSize))
        {
            ImGui.SetScrollY(MathF.Max(0f, targetAbove - (8f * scale)));
        }

        if (below > 0 && firstBelow is { } targetBelow
            && DrawOverflowPill(config, collapsed, false, below, belowImportant, windowPos, windowSize))
        {
            ImGui.SetScrollY(MathF.Min(maxScroll, targetBelow - windowSize.Y + ImGui.GetFrameHeight() * 1.5f));
        }

        drawList.PopClipRect();
    }

    private bool DrawOverflowPill(Configuration config, bool collapsed, bool up, int count, bool important, Vector2 windowPos, Vector2 windowSize)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var drawList = ImGui.GetWindowDrawList();
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        var fill = important ? new Vector4(0.95f, 0.68f, 0.12f, 1f) : accent;
        var ink = ModernStyle.InkOn(fill);
        var arrow = (up ? FontAwesomeIcon.ArrowUp : FontAwesomeIcon.ArrowDown).ToIconString();
        var text = collapsed ? count.ToString() : Loc.T("Modern.MoreUnread", count);
        var fontSize = ImGui.GetFontSize() * 0.8f;
        var textSize = ImGui.CalcTextSize(text) * 0.8f;
        Vector2 arrowSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            arrowSize = ImGui.CalcTextSize(arrow) * 0.7f;
        }

        var pad = new Vector2(7f, 3f) * scale;
        var gap = 4f * scale;
        var size = new Vector2(arrowSize.X + gap + textSize.X + (pad.X * 2f), MathF.Max(arrowSize.Y, textSize.Y) + (pad.Y * 2f));
        size.X = MathF.Min(size.X, windowSize.X - (4f * scale));
        var x = windowPos.X + ((windowSize.X - size.X) / 2f);
        var y = up ? windowPos.Y + (3f * scale) : windowPos.Y + windowSize.Y - size.Y - (3f * scale);
        var min = new Vector2(x, y);
        var max = min + size;
        overflowPillRects.Add((min, max));
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max);
        var pulse = (MathF.Sin(Environment.TickCount64 / 300f) + 1f) * 0.5f;
        drawList.AddRectFilled(min - new Vector2(2f, 2f) * scale, max + new Vector2(2f, 2f) * scale, ImGui.GetColorU32(fill with { W = 0.15f + (0.2f * pulse) }), (size.Y / 2f) + (2f * scale));
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(hovered ? Vector4.Lerp(fill, Vector4.One, 0.15f) : fill), size.Y / 2f);
        drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.7f, new Vector2(min.X + pad.X, min.Y + ((size.Y - arrowSize.Y) / 2f)), ImGui.GetColorU32(ink), arrow);
        drawList.AddText(ImGui.GetFont(), fontSize, new Vector2(min.X + pad.X + arrowSize.X + gap, min.Y + ((size.Y - textSize.Y) / 2f)), ImGui.GetColorU32(ink), text);

        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(Loc.T("Modern.MoreUnreadTooltip"));
            return ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        }

        return false;
    }

    private bool DrawSidebarItem(string id, string label, FontAwesomeIcon icon, string? avatarName, bool selected, int unread, bool important, Vector4? blinkColor, Vector4? background, bool collapsed, bool closable, out bool closeClicked)
    {
        closeClicked = false;
        var scale = ImGuiHelpers.GlobalScale;
        var config = plugin.Configuration;
        var drawList = ImGui.GetWindowDrawList();
        var height = MathF.Round(ImGui.GetFrameHeight() * 1.12f);
        var width = ImGui.GetContentRegionAvail().X;
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(width, height);
        var localTop = ImGui.GetCursorPosY();
        if (unread > 0 && !selected)
        {
            sidebarUnreadItems.Add((localTop, localTop + height, important || blinkColor != null));
        }

        var clicked = ImGui.InvisibleButton(id, new Vector2(width, height));
        var overPill = false;
        foreach (var (pillMin, pillMax) in overflowPillRects)
        {
            overPill |= ImGui.IsMouseHoveringRect(pillMin, pillMax);
        }

        clicked &= !overPill;
        var hovered = ImGui.IsItemHovered() && !overPill;
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        var rounding = 8f * scale;
        var lineHeight = ImGui.GetTextLineHeight();

        if (background is { } bg)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(bg with { W = bg.W * 0.55f }), rounding);
        }

        if (selected)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = 0.2f }), rounding);
            drawList.AddRectFilled(new Vector2(min.X, min.Y + (height * 0.24f)), new Vector2(min.X + (3f * scale), max.Y - (height * 0.24f)), ImGui.GetColorU32(accent), 2f * scale);
        }
        else if (unread > 0 && blinkColor != null)
        {
            var pulse = (MathF.Sin(Environment.TickCount64 / 260f) + 1f) * 0.5f;
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = 0.08f + (0.18f * pulse) }), rounding);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.05f)), rounding);
        }

        var style = ImGui.GetStyle();
        var textColor = blinkColor ?? (selected || hovered || unread > 0
            ? style.Colors[(int)ImGuiCol.Text]
            : Vector4.Lerp(style.Colors[(int)ImGuiCol.TextDisabled], style.Colors[(int)ImGuiCol.Text], 0.35f));
        var iconColor = selected ? accent : textColor;
        var iconSlot = lineHeight * 1.35f;
        var iconX = collapsed ? min.X + ((width - iconSlot) / 2f) : min.X + (10f * scale);
        var iconCenter = new Vector2(iconX + (iconSlot / 2f), min.Y + (height / 2f));

        if (avatarName != null)
        {
            var radius = lineHeight * 0.62f;
            var color = ChannelDisplay.WhisperColor(avatarName, config);
            drawList.AddCircleFilled(iconCenter, radius, ImGui.GetColorU32(color with { W = selected ? 0.55f : 0.32f }));
            var initial = label.Length > 0 ? label[..1].ToUpperInvariant() : "?";
            var initialSize = ImGui.CalcTextSize(initial) * 0.85f;
            drawList.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 0.85f, iconCenter - (initialSize / 2f), ImGui.GetColorU32(Vector4.One), initial);
        }
        else
        {
            var glyphWidth = TabIconPicker.IconWidth(icon);
            TabIconPicker.DrawIcon(drawList, icon, new Vector2(iconCenter.X - (glyphWidth / 2f), min.Y + ((height - lineHeight) / 2f)), lineHeight, ImGui.GetColorU32(iconColor));
        }

        var closeHovered = false;
        if (collapsed)
        {
            if (unread > 0)
            {
                var dotPos = new Vector2(iconX + iconSlot, min.Y + (height * 0.22f));
                drawList.AddCircleFilled(dotPos, 4.5f * scale, ImGui.GetColorU32(important ? new Vector4(0.95f, 0.68f, 0.12f, 1f) : accent));
            }

            if (hovered && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                ImGui.SetTooltip(avatarName ?? label);
            }
        }
        else
        {
            var right = max.X - (8f * scale);
            if (closable && hovered)
            {
                var closeSize = lineHeight;
                var closeMin = new Vector2(right - closeSize, min.Y + ((height - closeSize) / 2f));
                var closeMax = closeMin + new Vector2(closeSize, closeSize);
                closeHovered = ImGui.IsMouseHoveringRect(closeMin, closeMax);
                if (closeHovered)
                {
                    drawList.AddRectFilled(closeMin, closeMax, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.1f)), closeSize / 2f);
                }

                var glyph = FontAwesomeIcon.Times.ToIconString();
                var glyphSize = ImGui.GetFontSize() * 0.7f;
                Vector2 glyphDim;
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    glyphDim = ImGui.CalcTextSize(glyph) * 0.7f;
                }

                drawList.AddText(UiBuilder.IconFont, glyphSize, closeMin + ((new Vector2(closeSize, closeSize) - glyphDim) / 2f), ImGui.GetColorU32(textColor with { W = closeHovered ? 1f : 0.6f }), glyph);
                right = closeMin.X - (4f * scale);
            }
            else if (unread > 0)
            {
                var text = UnreadLabel(unread, important);
                var fontSize = ImGui.GetFontSize() * 0.82f;
                var textSize = ImGui.CalcTextSize(text) * 0.82f;
                var pillMax = new Vector2(right, min.Y + ((height + textSize.Y) / 2f) + (1f * scale));
                var pillMin = new Vector2(right - textSize.X - (10f * scale), pillMax.Y - textSize.Y - (2f * scale));
                var fill = important ? new Vector4(0.95f, 0.68f, 0.12f, 1f) : accent;
                drawList.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(fill), (pillMax.Y - pillMin.Y) / 2f);
                drawList.AddText(ImGui.GetFont(), fontSize, new Vector2(pillMin.X + (5f * scale), pillMin.Y + (1f * scale)), ImGui.GetColorU32(ModernStyle.InkOn(fill)), text);
                right = pillMin.X - (4f * scale);
            }

            var textX = iconX + iconSlot + (8f * scale);
            drawList.AddText(new Vector2(textX, min.Y + ((height - lineHeight) / 2f)), ImGui.GetColorU32(textColor), FitText(label, right - textX));

            if (avatarName != null && hovered && !closeHovered && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                ImGui.SetTooltip(avatarName);
            }
        }

        if (clicked && closeHovered)
        {
            closeClicked = true;
            return false;
        }

        return clicked;
    }

    private (FontAwesomeIcon Icon, string Title, string? Subtitle) CurrentViewTitle(Configuration config)
    {
        if (!string.IsNullOrEmpty(activeWhisperTabTarget))
        {
            var parts = activeWhisperTabTarget.Split('@');
            return (FontAwesomeIcon.CommentDots, parts[0], parts.Length > 1 ? "@" + parts[1] : null);
        }

        if (noviceNetworkTabActive)
        {
            return (FontAwesomeIcon.Seedling, Loc.T("Channel.NoviceNetwork"), null);
        }

        var tab = GetActiveFixedTab(config);
        return (tab?.Icon ?? FontAwesomeIcon.Hashtag, tab?.Name ?? string.Empty, null);
    }

    private void DrawMessengerHeader(Configuration config, CharacterState state)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var drawList = ImGui.GetWindowDrawList();
        var rowHeight = ImGui.GetFrameHeight();
        var start = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail().X;
        var lineHeight = ImGui.GetTextLineHeight();
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        var (icon, title, subtitle) = CurrentViewTitle(config);

        var y = start.Y + ((rowHeight - lineHeight) / 2f);
        var x = MathF.Max(start.X, ImGui.GetWindowPos().X + ModernStyle.Inset + (12f * scale));
        TabIconPicker.DrawIcon(drawList, icon, new Vector2(x, y), lineHeight, ImGui.GetColorU32(accent));
        x += TabIconPicker.IconWidth(icon) + (8f * scale);
        var titleColor = ImGui.GetColorU32(ImGuiCol.Text);
        drawList.AddText(new Vector2(x, y), titleColor, title);
        drawList.AddText(new Vector2(x + 0.6f, y), titleColor, title);
        x += ImGui.CalcTextSize(title).X + (6f * scale);
        if (subtitle != null)
        {
            drawList.AddText(new Vector2(x, y), ImGui.GetColorU32(ImGuiCol.TextDisabled), subtitle);
            x += ImGui.CalcTextSize(subtitle).X + (6f * scale);
        }

        var expanded = config.ChatToolbarExpanded;
        var toggleWidth = StripNavButtonWidth();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var toolbarWidth = expanded ? messengerToolbarWidth : 0f;
        var rightEdge = start.X + avail - (6f * scale);
        var fitsInline = rightEdge - toggleWidth - toolbarWidth - spacing > x;

        ImGui.SetCursorScreenPos(new Vector2(rightEdge - toggleWidth, start.Y));
        if (DrawStripNavButton("##messengerToolbarToggle", expanded ? FontAwesomeIcon.ChevronRight : FontAwesomeIcon.EllipsisH))
        {
            config.ChatToolbarExpanded = !expanded;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(expanded ? Loc.T("ChatLog.CollapseToolbar") : Loc.T("ChatLog.ExpandToolbar"));
        }

        var nextY = start.Y + rowHeight;
        if (expanded)
        {
            if (fitsInline)
            {
                ImGui.SetCursorScreenPos(new Vector2(rightEdge - toggleWidth - spacing - toolbarWidth, start.Y));
            }
            else
            {
                ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + rowHeight + (4f * scale)));
                nextY = start.Y + (rowHeight * 2f) + (4f * scale);
            }

            using (ImRaii.Group())
            {
                DrawLogToolbar(config, state);
            }

            messengerToolbarWidth = ImGui.GetItemRectSize().X;
        }

        ImGui.SetCursorScreenPos(new Vector2(start.X, nextY));
        ImGui.Dummy(new Vector2(1f, 3f * scale));
    }

    private void DrawComposeCapsuleBackground(Configuration config)
    {
        if (!capsuleValid)
        {
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var drawList = ImGui.GetWindowDrawList();
        if (ModernStyle.MinimalEnabled)
        {
            var accentLine = C4tTheme.ActiveMarkerColor(config);
            var minimalRounding = 3f * scale;
            drawList.AddRectFilled(capsuleMin, capsuleMax, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, composeBoxActive ? 0.05f : 0.035f)), minimalRounding);
            if (composeBoxActive)
            {
                var lineHeight = MathF.Max(1f, 1.5f * scale);
                drawList.AddRectFilled(new Vector2(capsuleMin.X, capsuleMax.Y - lineHeight), capsuleMax, ImGui.GetColorU32(accentLine with { W = 0.9f }), minimalRounding, ImDrawFlags.RoundCornersBottom);
            }

            return;
        }

        var fill = ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg];
        var rounding = MathF.Min((capsuleMax.Y - capsuleMin.Y) / 2f, 8f * scale);
        const float alpha = 0.95f;
        var windowPos = ImGui.GetWindowPos();
        drawList.PushClipRect(windowPos, windowPos + ImGui.GetWindowSize(), false);
        drawList.AddRectFilled(capsuleMin, capsuleMax, ImGui.GetColorU32(fill with { W = alpha }), rounding);
        var accent = C4tTheme.ActiveMarkerColor(config);
        var idleBorder = C4tTheme.IsActive(config) ? ImGui.GetStyle().Colors[(int)ImGuiCol.Border] : new Vector4(1f, 1f, 1f, 0.07f);
        drawList.AddRect(capsuleMin, capsuleMax, ImGui.GetColorU32(composeBoxActive ? accent with { W = 0.85f } : idleBorder), rounding, ImDrawFlags.None, (composeBoxActive ? 1.5f : 1f) * scale);
        drawList.PopClipRect();
    }

    private void StoreComposeCapsule(Vector2 min, Vector2 max)
    {
        var pad = new Vector2(0f, ModernStyle.MinimalEnabled ? 0f : 3f) * ImGuiHelpers.GlobalScale;
        capsuleMin = min - pad;
        capsuleMax = max + pad;
        capsuleValid = true;
    }

    private static void DrawBubbleBackground(Vector2 min, Vector2 size, bool own, Vector4 channelColor, Configuration config)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var drawList = ImGui.GetWindowDrawList();
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        var max = min + size;
        var rounding = 12f * scale;
        var corners = own
            ? ImDrawFlags.RoundCornersTopLeft | ImDrawFlags.RoundCornersTopRight | ImDrawFlags.RoundCornersBottomLeft
            : ImDrawFlags.RoundCornersTopLeft | ImDrawFlags.RoundCornersTopRight | ImDrawFlags.RoundCornersBottomRight;
        var fill = own ? accent with { W = 0.26f } : new Vector4(1f, 1f, 1f, 0.055f);
        var border = own ? accent with { W = 0.45f } : channelColor with { W = 0.4f };
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(fill), rounding, corners);
        drawList.AddRect(min, max, ImGui.GetColorU32(border), rounding, corners, 1f * scale);
    }

    private void DrawBubbleEntry(ChatLogEntry entry, Configuration config, string mentionTerm, float availableWidth, bool showingWhisper, bool showTimestamp, int repeatCount, bool continuation, bool trailingSpacing, bool showMedia, bool discord, Dictionary<long, Vector2> bubbleSizeCache)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var own = IsSelfAuthored(entry);
        var pad = new Vector2(11f, 6f) * scale;
        var maxWidth = MathF.Max(140f * scale, MathF.Floor(availableWidth * 0.8f));
        var contentWidth = maxWidth - (pad.X * 2f);
        var known = bubbleSizeCache.TryGetValue(entry.Sequence, out var cachedSize);
        var wrapped = !known || cachedSize.Y > 0.5f;
        var estimatedWidth = wrapped ? maxWidth - ImGui.GetStyle().ScrollbarSize : MathF.Min(cachedSize.X, maxWidth);
        var offset = own ? MathF.Max(0f, availableWidth - estimatedWidth) : 0f;
        var start = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);

        var startY = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(startY + pad.Y);
        ImGui.Indent(offset + pad.X);
        suppressDiscordAvatar = true;
        try
        {
            using (ImRaii.Group())
            {
                DrawLogEntry(entry, config, mentionTerm, contentWidth, showingWhisper, showTimestamp, repeatCount, continuation, false, discord);
                if (showMedia)
                {
                    DrawImagePreviews(entry, contentWidth, discord);
                }

                if (showMedia && config.VideoCards)
                {
                    DrawLinkCards(entry, contentWidth, discord);
                }
            }
        }
        finally
        {
            suppressDiscordAvatar = false;
        }

        var contentSize = ImGui.GetItemRectSize();
        ImGui.Unindent(offset + pad.X);
        var bubbleHeight = contentSize.Y + (pad.Y * 2f);
        var bubbleWidth = MathF.Min(maxWidth, contentSize.X + (pad.X * 2f));
        var effectiveWrap = contentWidth - ImGui.GetStyle().ScrollbarSize - 6f;
        var nowWrapped = contentSize.X >= effectiveWrap - (6f * scale);
        bubbleSizeCache[entry.Sequence] = new Vector2(bubbleWidth, nowWrapped ? 1f : 0f);
        drawList.ChannelsSetCurrent(0);
        var bubbleX = start.X + offset;
        var drawWidth = own ? availableWidth - offset : (wrapped || nowWrapped ? MathF.Max(bubbleWidth, maxWidth - ImGui.GetStyle().ScrollbarSize) : bubbleWidth);
        DrawBubbleBackground(new Vector2(bubbleX, start.Y), new Vector2(drawWidth, bubbleHeight), own, ChannelDisplay.Color(entry.ChatType, config), config);
        drawList.ChannelsMerge();
        ImGui.Dummy(new Vector2(1f, MathF.Max(0f, pad.Y + (3f * scale) - ImGui.GetStyle().ItemSpacing.Y)));
        if (trailingSpacing)
        {
            AddMessageGap(config);
            ImGui.Dummy(new Vector2(1f, 2f * scale));
        }
    }
}
