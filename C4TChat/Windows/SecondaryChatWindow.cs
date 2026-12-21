using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface;
using Dalamud.Game.Text;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using C4TChat.Services;

namespace C4TChat.Windows;

internal sealed class SecondaryChatWindow : Window
{
    private static readonly Vector4 LinkColor = new(0.4f, 0.7f, 1f, 1f);

    private const float BottomToleranceForNewMessagePx = 12f;

    private readonly Plugin plugin;
    private readonly Action onEmpty;
    private Guid activeTabId;
    private string activeWhisperTarget = string.Empty;
    private Vector2 lastKnownPosition;
    private Vector2 lastKnownSize;
    private long lastBoundsChangeTicks;
    private bool boundsSavePending;

    private readonly Dictionary<string, long> lastSeenSequenceByView = new();
    private string lastViewKey = string.Empty;

    private readonly Dictionary<long, float> entryHeightCache = new();
    private readonly Dictionary<long, Vector2> bubbleSizeCache = new();
    private readonly HashSet<long> provisionalHeightSequences = new();

    private readonly Dictionary<long, byte> entryVariantCache = new();
    private float measuredWidth = -1f;
    private float measuredFontSize = -1f;
    private float pendingMeasureWidth = -1f;
    private float pendingMeasureFontSize = -1f;
    private int stableMeasureFrames;
    private bool lastKnownFontAvailable = true;

    private readonly List<ChatLogEntry> viewMatchingLiveEntriesBuffer = new();

    private readonly List<ChatLogEntry> liveEntriesBuffer = new();

    private readonly List<ChatLogEntry> whisperMergedBuffer = new();

    private const long BoundsSaveDebounceMs = 400;

    private bool stickToBottom = true;
    private bool scrollbarHeld;
    private int seenLayoutVersion = -1;

    private string composeText = string.Empty;
    private string? composeError;
    private bool refocusCompose;

    public SecondaryChatWindow(Plugin plugin, Action onEmpty)
        : base(Loc.T("SecondaryChat.Title") + "##secondaryChat")
    {
        this.plugin = plugin;
        this.onEmpty = onEmpty;
        Size = new Vector2(420, 500);
        SizeCondition = ImGuiCond.FirstUseEver;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(260, 180),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        Flags |= ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

        RespectCloseHotkey = false;
    }

    public override void OnClose()
    {
        plugin.IsSecondaryChatInputActive = false;

        if (plugin.IsDisposing || plugin.IsSecondaryWindowHiddenByGameState)
        {
            return;
        }

        plugin.ReturnAllTabsFromSecondaryWindow();
        onEmpty();
    }

    private int c4tColorsPushed;

    private ModernStyle.Pushed modernPushed;
    private float currentOpacity = 1f;

    public override void PreDraw()
    {
        var opacity = IsFocused ? plugin.Configuration.WindowOpacity : plugin.Configuration.UnfocusedWindowOpacity;
        ImGui.SetNextWindowBgAlpha(opacity);
        currentOpacity = opacity;
        WindowLock.Apply(this, plugin.Configuration, WindowLock.Secondary);
        c4tColorsPushed = C4tTheme.PushColors(plugin.Configuration);
        modernPushed = ModernStyle.PushWindow(plugin.Configuration);
    }

    public override void PostDraw()
    {
        ModernStyle.Pop(modernPushed);
        modernPushed = default;
        C4tTheme.PopColors(c4tColorsPushed);
        c4tColorsPushed = 0;
    }

    public override void Draw()
    {
        if (!plugin.Configuration.ShowPerformanceOverlay)
        {
            DrawCore();
            return;
        }

        var start = PerfStats.Start();
        try
        {
            DrawCore();
        }
        finally
        {
            plugin.Perf.SecondaryWindow.Add(PerfStats.ElapsedMs(start));
        }
    }

    private void DrawCore()
    {
        C4tTheme.DrawDecorations(plugin.Configuration, currentOpacity);

        using var chatFontScope = plugin.PushChatFont();

        SyncHeightCaches();
        var config = plugin.Configuration;
        var modern = ModernStyle.On(config);
        var minimal = ModernStyle.Minimal(config);
        var uiScale = ImGuiHelpers.GlobalScale;

        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, 0f)
            .Push(ImGuiStyleVar.FrameRounding, modern ? 7f : minimal ? 3f : 4f)
            .Push(ImGuiStyleVar.FramePadding, modern ? new Vector2(8f, 5f) : minimal ? new Vector2(5f, 2f) * uiScale : new Vector2(6f, 4f))
            .Push(ImGuiStyleVar.ChildRounding, modern ? 10f : minimal ? 0f : 6f)
            .Push(ImGuiStyleVar.PopupRounding, modern ? 10f : 6f)
            .Push(ImGuiStyleVar.ScrollbarRounding, modern ? 10f : 6f)
            .Push(ImGuiStyleVar.GrabRounding, modern ? 7f : minimal ? 3f : 4f)
            .Push(ImGuiStyleVar.TabRounding, modern ? 7f : 4f)
            .Push(ImGuiStyleVar.ScrollbarSize, (modern ? 10f : 6f) * uiScale, modern || minimal)
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 3f) * uiScale, minimal)
            .Push(ImGuiStyleVar.WindowPadding, new Vector2(8f, 7f) * uiScale, minimal)
            .Push(ImGuiStyleVar.FrameBorderSize, 0f, minimal);

        var state = plugin.GetCharacterState();

        DrawTabBar(config, state);

        if (!IsOpen)
        {
            plugin.IsSecondaryChatInputActive = false;
            return;
        }

        var composeHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y + (composeError != null ? ImGui.GetTextLineHeightWithSpacing() : 0f);
        var windowPos = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var logTop = ImGui.GetCursorScreenPos().Y;
        var inset = modern ? ModernStyle.Inset : 0f;
        ImGui.PushClipRect(windowPos, windowPos + windowSize, false);
        ImGui.SetCursorScreenPos(new Vector2(windowPos.X + inset, logTop));
        using (ImRaii.PushColor(ImGuiCol.ChildBg, C4tTheme.LogBackground(config)))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, (minimal ? new Vector2(8f, 3f) : new Vector2(16f, 6f)) * ImGuiHelpers.GlobalScale)
                   .Push(ImGuiStyleVar.ChildBorderSize, 0f))
        using (ImRaii.Child("##secondaryChatLog", new Vector2(windowSize.X - (inset * 2f), -composeHeight), true, ImGuiWindowFlags.AlwaysVerticalScrollbar))
        {
            ImGui.SetScrollX(0f);
            C4tTheme.DrawWatermark(plugin);

            var wantedInset = (minimal ? 8f : 16f) * ImGuiHelpers.GlobalScale;
            var extraInset = MathF.Max(0f, wantedInset - (ImGui.GetCursorScreenPos().X - ImGui.GetWindowPos().X));
            if (extraInset > 0f)
            {
                ImGui.Indent(extraInset);
            }

            var availableWidth = ImGui.GetContentRegionAvail().X;
            RevalidateHeightCache(availableWidth, ImGui.GetFontSize());
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, config.LineSpacing), config.LineSpacing >= 0f))
            {
                DrawFilteredEntries(config, availableWidth);
            }

            if (extraInset > 0f)
            {
                ImGui.Unindent(extraInset);
            }
        }

        var logBottom = ImGui.GetItemRectMax().Y;
        if (minimal)
        {
            var hairline = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f));
            ImGui.GetWindowDrawList().AddLine(new Vector2(windowPos.X, logTop), new Vector2(windowPos.X + windowSize.X, logTop), hairline);
            ImGui.GetWindowDrawList().AddLine(new Vector2(windowPos.X, logBottom), new Vector2(windowPos.X + windowSize.X, logBottom), hairline);
        }
        else if (!modern)
        {
            var edgeLine = ImGui.GetColorU32(ImGuiCol.Separator, 0.8f);
            ImGui.GetWindowDrawList().AddLine(new Vector2(windowPos.X, logTop), new Vector2(windowPos.X + windowSize.X, logTop), edgeLine);
            ImGui.GetWindowDrawList().AddLine(new Vector2(windowPos.X, logBottom), new Vector2(windowPos.X + windowSize.X, logBottom), edgeLine);
        }

        ImGui.PopClipRect();
        ImGui.Dummy(new Vector2(1f, 2f * ImGuiHelpers.GlobalScale));

        DrawCompose(config);
        TrackWindowBounds();
    }

    private void SyncHeightCaches()
    {
        var fontAvailableNow = plugin.IsChatFontAvailable;
        if (fontAvailableNow && !lastKnownFontAvailable && provisionalHeightSequences.Count > 0)
        {
            foreach (var seq in provisionalHeightSequences)
            {
                entryHeightCache.Remove(seq);
            }

            provisionalHeightSequences.Clear();
        }

        lastKnownFontAvailable = fontAvailableNow;

        if (plugin.LayoutVersion != seenLayoutVersion)
        {
            seenLayoutVersion = plugin.LayoutVersion;
            entryHeightCache.Clear();
            entryVariantCache.Clear();
            provisionalHeightSequences.Clear();
        }
    }

    internal void DrawEmbeddedPane(Configuration config, ChatTab tab, Vector2 size)
    {
        SyncHeightCaches();
        activeTabId = tab.Id;
        activeWhisperTarget = string.Empty;

        using (ImRaii.PushColor(ImGuiCol.ChildBg, C4tTheme.LogBackground(config)))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(16f, 6f) * ImGuiHelpers.GlobalScale)
                   .Push(ImGuiStyleVar.ChildBorderSize, 0f))
        using (ImRaii.Child("##splitPaneLog", size, true, ImGuiWindowFlags.AlwaysVerticalScrollbar))
        {
            ImGui.SetScrollX(0f);
            var wantedInset = 16f * ImGuiHelpers.GlobalScale;
            var extraInset = MathF.Max(0f, wantedInset - (ImGui.GetCursorScreenPos().X - ImGui.GetWindowPos().X));
            if (extraInset > 0f)
            {
                ImGui.Indent(extraInset);
            }

            var availableWidth = ImGui.GetContentRegionAvail().X;
            RevalidateHeightCache(availableWidth, ImGui.GetFontSize());
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, config.LineSpacing), config.LineSpacing >= 0f))
            {
                DrawFilteredEntries(config, availableWidth);
            }

            if (extraInset > 0f)
            {
                ImGui.Unindent(extraInset);
            }
        }
    }

    private void TrackWindowBounds()
    {
        var position = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();

        if (position != lastKnownPosition || size != lastKnownSize)
        {
            lastKnownPosition = position;
            lastKnownSize = size;
            lastBoundsChangeTicks = Environment.TickCount64;
            boundsSavePending = true;
            return;
        }

        if (boundsSavePending && Environment.TickCount64 - lastBoundsChangeTicks >= BoundsSaveDebounceMs)
        {
            boundsSavePending = false;
            plugin.SaveSecondaryWindowBounds(lastKnownPosition, lastKnownSize);
        }
    }

    private void DrawTabBar(Configuration config, CharacterState state)
    {
        var myTabs = config.ChatTabs.FindAll(t => plugin.IsTabInSecondaryWindow(t.Id));
        var myWhispers = state.RecentWhisperTargets.FindAll(plugin.IsWhisperInSecondaryWindow);

        if (myTabs.Count == 0 && myWhispers.Count == 0)
        {
            IsOpen = false;
            onEmpty();
            return;
        }

        var lineHeight = ImGui.GetFrameHeight();

        var tabBarOrigin = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(
            tabBarOrigin,
            tabBarOrigin + new Vector2(ImGui.GetContentRegionAvail().X, lineHeight),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, config.TabStripBackgroundOpacity * 0.35f)));

        string? closeWhisper = null;
        using (ImRaii.Child("##secondaryTabStrip", new Vector2(-1, lineHeight), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (TabDragHelper.DrawDropZone(ImGui.GetContentRegionAvail().X, lineHeight) is { } droppedHere)
            {
                if (Guid.TryParse(droppedHere, out var droppedTabId))
                {
                    plugin.MoveTabToSecondaryWindow(droppedTabId);
                }
                else
                {
                    plugin.MoveWhisperToSecondaryWindow(droppedHere);
                }
            }

            using (ImRaii.PushStyle(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.5f, 0.5f)))
            {
                foreach (var tab in myTabs)
                {
                    using var id = ImRaii.PushId(tab.Id.ToString());

                    var isSelected = string.IsNullOrEmpty(activeWhisperTarget) && activeTabId == tab.Id;
                    var tabWidth = ChatWindow.StripTabWidth(tab.Name, 0, false, tab.Icon);
                    var tabSize = new Vector2(tabWidth, lineHeight);

                    var clicked = ChatWindow.DrawStripTab(
                        tab.Name,
                        "##secTab",
                        isSelected,
                        tabSize,
                        0,
                        false,
                        null,
                        tab.BackgroundColor ?? (config.TabStripBackgroundColorEnabled ? config.TabStripBackgroundColor : (Vector4?)null),
                        config,
                        tab.Icon);
                    using (var tabPopup = ImRaii.ContextPopupItem("##secTabQuickEdit"))
                    {
                        if (tabPopup.Success)
                        {
                            DrawReturnToMainItem(() => plugin.MoveTabToMainWindow(tab.Id));
                            plugin.ChatWindowInstance.DrawFixedTabQuickEditItems(tab);
                        }
                    }

                    TabDragHelper.HandleHoverAndTearOff(tab.Id.ToString(), tab.Name, _ => { });

                    if (TabDragHelper.DrawReorderTarget(tab.Id.ToString(), out var insertBefore) is { } droppedTabIdStr
                        && Guid.TryParse(droppedTabIdStr, out var droppedTabId2))
                    {
                        plugin.MoveTabToSecondaryWindow(droppedTabId2);

                        var draggedIndex = config.ChatTabs.FindIndex(t => t.Id == droppedTabId2);
                        if (draggedIndex >= 0)
                        {
                            var draggedTab = config.ChatTabs[draggedIndex];
                            config.ChatTabs.RemoveAt(draggedIndex);
                            var targetIndex = config.ChatTabs.IndexOf(tab);
                            config.ChatTabs.Insert(insertBefore ? targetIndex : targetIndex + 1, draggedTab);
                            plugin.SaveConfiguration();
                        }
                    }

                    if (clicked && !isSelected)
                    {
                        activeTabId = tab.Id;
                        activeWhisperTarget = string.Empty;
                    }

                    ImGui.SameLine();
                }

                foreach (var target in myWhispers)
                {
                    using var id = ImRaii.PushId(target);

                    var isSelected = activeWhisperTarget == target;
                    var label = ChatWindow.FirstName(target);
                    var tabWidth = ChatWindow.StripTabWidth(label, 0, false, FontAwesomeIcon.CommentDots);
                    var tabSize = new Vector2(tabWidth, lineHeight);

                    var whisperBg = config.WhisperTabBackgroundColours.TryGetValue(target, out var customBg)
                        ? customBg
                        : config.TabStripBackgroundColorEnabled ? config.TabStripBackgroundColor : (Vector4?)null;
                    var clicked = ChatWindow.DrawStripTab(label, "##secWhisper", isSelected, tabSize, 0, false, null, whisperBg, config, FontAwesomeIcon.CommentDots);
                    using (var whisperPopup = ImRaii.ContextPopupItem("##secWhisperQuickEdit"))
                    {
                        if (whisperPopup.Success)
                        {
                            DrawReturnToMainItem(() => plugin.MoveWhisperToMainWindow(target));
                            if (plugin.ChatWindowInstance.DrawWhisperTabQuickEditItems(state, target))
                            {
                                closeWhisper = target;
                            }
                        }
                    }

                    TabDragHelper.HandleHoverAndTearOff(target, label, _ => { });

                    if (TabDragHelper.DrawReorderTarget(target, out var insertWhisperBefore) is { } droppedTargetName
                        && !Guid.TryParse(droppedTargetName, out _))
                    {
                        plugin.MoveWhisperToSecondaryWindow(droppedTargetName);

                        var draggedIndex = state.RecentWhisperTargets.IndexOf(droppedTargetName);
                        if (draggedIndex >= 0)
                        {
                            state.RecentWhisperTargets.RemoveAt(draggedIndex);
                            var targetIndex = state.RecentWhisperTargets.IndexOf(target);
                            state.RecentWhisperTargets.Insert(insertWhisperBefore ? targetIndex : targetIndex + 1, droppedTargetName);
                            plugin.SaveConfiguration();
                        }
                    }

                    if (ImGui.IsItemHovered())
                    {
                        if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
                        {
                            plugin.MoveWhisperToMainWindow(target);
                        }
                        else if (!ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                        {
                            ImGui.SetTooltip(target);
                        }
                    }

                    if (clicked && !isSelected)
                    {
                        activeTabId = Guid.Empty;
                        activeWhisperTarget = target;
                    }

                    ImGui.SameLine();
                }
            }

            var dragHandleWidth = ImGui.GetContentRegionAvail().X;
            if (dragHandleWidth > 1f)
            {
                ImGui.InvisibleButton("##secondaryDragHandle", new Vector2(dragHandleWidth, lineHeight));
                if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                {
                    ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta);
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                }
            }
        }

        if (closeWhisper != null)
        {
            plugin.MoveWhisperToMainWindow(closeWhisper);
            plugin.ChatWindowInstance.CloseWhisperTab(config, state, closeWhisper);
            myWhispers.Remove(closeWhisper);
        }

        var stillHaveActiveTab = activeTabId != Guid.Empty && myTabs.Exists(t => t.Id == activeTabId);
        var stillHaveActiveWhisper = activeWhisperTarget.Length > 0 && myWhispers.Contains(activeWhisperTarget);
        if (!stillHaveActiveTab && !stillHaveActiveWhisper)
        {
            if (myTabs.Count > 0)
            {
                activeTabId = myTabs[0].Id;
                activeWhisperTarget = string.Empty;
            }
            else
            {
                activeTabId = Guid.Empty;
                activeWhisperTarget = myWhispers[0];
            }
        }
    }

    private static void DrawReturnToMainItem(Action onReturn)
    {
        if (ImGui.Selectable(Loc.T("Tabs.ReturnToMainWindow")))
        {
            onReturn();
            ImGui.CloseCurrentPopup();
        }

        ImGui.Separator();
    }

    private void DrawFilteredEntries(Configuration config, float availableWidth)
    {
        var showingWhisper = activeWhisperTarget.Length > 0;
        var tab = showingWhisper ? null : config.ChatTabs.Find(t => t.Id == activeTabId);

        if (!showingWhisper && tab == null)
        {
            return;
        }

        var viewKey = showingWhisper ? $"W:{activeWhisperTarget}" : $"T:{activeTabId}";
        var viewChanged = viewKey != lastViewKey;
        lastViewKey = viewKey;

        var nearBottomBeforeDraw = ImGui.GetScrollMaxY() - ImGui.GetScrollY() <= BottomToleranceForNewMessagePx;
        var io = ImGui.GetIO();
        var scrollbarLeft = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - ImGui.GetStyle().ScrollbarSize;
        var clickOrigin = io.MouseClickedPos[0];
        var logRectTop = ImGui.GetWindowPos().Y;
        var logRectBottom = logRectTop + ImGui.GetWindowSize().Y;
        scrollbarHeld = ImGui.IsMouseDown(ImGuiMouseButton.Left)
            && ImGui.GetScrollMaxY() > 0f
            && clickOrigin.X >= scrollbarLeft
            && clickOrigin.X <= ImGui.GetWindowPos().X + ImGui.GetWindowSize().X
            && clickOrigin.Y >= logRectTop
            && clickOrigin.Y <= logRectBottom;

        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && (io.MouseWheel != 0f || ImGui.IsMouseDown(ImGuiMouseButton.Left)))
        {
            stickToBottom = nearBottomBeforeDraw;
        }

        if (scrollbarHeld)
        {
            stickToBottom = false;
        }

        var hasNewEntries = false;
        var hasNewOwnMessageInView = false;

        var viewSeenBefore = lastSeenSequenceByView.GetValueOrDefault(viewKey, 0L);
        var viewSeenMax = viewSeenBefore;

        plugin.ChatLog.CopyEntriesTo(liveEntriesBuffer);
        var liveEntries = liveEntriesBuffer;

        const int maxLiveEntriesConsidered = 600;
        viewMatchingLiveEntriesBuffer.Clear();
        for (var i = liveEntries.Count - 1; i >= 0 && viewMatchingLiveEntriesBuffer.Count < maxLiveEntriesConsidered; i--)
        {
            var entry = liveEntries[i];
            if ((showingWhisper ? MatchesWhisper(entry, activeWhisperTarget) : tab!.Matches(entry.ChatType)) && !plugin.IsFilteredOut(entry))
            {
                viewMatchingLiveEntriesBuffer.Add(entry);
            }
        }

        viewMatchingLiveEntriesBuffer.Reverse();
        var entries = viewMatchingLiveEntriesBuffer;
        if (showingWhisper && plugin.ChatWindowInstance.WhisperHistoryFor(activeWhisperTarget) is { Count: > 0 } history)
        {
            whisperMergedBuffer.Clear();
            whisperMergedBuffer.AddRange(ChatWindow.MergeWhisperHistory(history, viewMatchingLiveEntriesBuffer));
            entries = whisperMergedBuffer;
        }
        var showTimestamps = tab?.ShowTimestamps ?? true;
        var discord = showingWhisper ? config.DiscordModeWhispers : tab!.DiscordMode;
        var bubbles = discord && (showingWhisper ? config.WhisperMessengerStyle : tab!.MessengerStyle) == MessengerStyle.WhatsApp;
        var showMedia = config.ImageLinkPreviews
            && (showingWhisper ? !config.WhisperMediaHidden.Contains(activeWhisperTarget) : tab!.ShowMedia);
        var grouping = config.GroupConsecutiveMessages || discord;
        DateTime? previousDate = null;

        ChatLogEntry? lastShownEntry = null;

        for (var i = 0; i < entries.Count; i++)
        {
            var last = i;
            if (config.CollapseRepeatedMessages)
            {
                while (last + 1 < entries.Count && MessageGrouping.IsRepeat(entries[last], entries[last + 1]))
                {
                    last++;
                }
            }

            for (var k = i; k <= last; k++)
            {
                var tracked = entries[k];
                if (tracked.Sequence > viewSeenMax)
                {
                    viewSeenMax = tracked.Sequence;
                }

                if (tracked.Sequence > viewSeenBefore)
                {
                    hasNewEntries = true;

                    if (IsSelfAuthored(tracked))
                    {
                        hasNewOwnMessageInView = true;
                    }
                }
            }

            var runFirst = entries[i];
            var entry = entries[last];
            var repeatCount = last - i + 1;
            var trailingSpacing = !(grouping && last + 1 < entries.Count && MessageGrouping.Continues(entry, entries[last + 1]));
            i = last;

            var markerDrawn = false;
            var date = entry.Timestamp.Date;
            if (config.ShowDateSeparators && (previousDate is { } previous ? previous != date : date != DateTime.Today))
            {
                ChatWindow.DrawCenteredMarker(date.ToString(Loc.T("ChatLog.DateSeparatorFormat"), Loc.Culture), ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], availableWidth);
                markerDrawn = true;
            }

            previousDate = date;

            var continuation = grouping && !markerDrawn && lastShownEntry != null && MessageGrouping.Continues(lastShownEntry, runFirst);
            lastShownEntry = entry;
            var variant = MessageGrouping.Variant(continuation, trailingSpacing, repeatCount, discord, bubbles);

            var hadCache = entryHeightCache.TryGetValue(entry.Sequence, out var cachedHeight)
                && entryVariantCache.TryGetValue(entry.Sequence, out var cachedVariant)
                && cachedVariant == variant;
            if (hadCache)
            {
                var beforeDummy = ImGui.GetCursorPos();
                ImGui.Dummy(new Vector2(availableWidth, MathF.Max(1f, cachedHeight - ImGui.GetStyle().ItemSpacing.Y)));

                if (!ImGui.IsItemVisible())
                {
                    continue;
                }

                ImGui.SetCursorPos(beforeDummy);
            }

            var entryTop = ImGui.GetCursorPosY();
            if (hadCache && ModernStyle.Enabled && !bubbles)
            {
                ModernStyle.DrawRowHover(entryTop, cachedHeight);
            }

            plugin.ChatWindowInstance.DrawExternalEntry(entry, config, availableWidth, showingWhisper, showTimestamps, repeatCount, continuation, trailingSpacing, discord, showMedia, bubbles ? bubbleSizeCache : null);
            var newHeight = ImGui.GetCursorPosY() - entryTop;

            if (!plugin.IsChatFontAvailable)
            {
                provisionalHeightSequences.Add(entry.Sequence);

                if (hadCache)
                {
                    ImGui.SetCursorPosY(entryTop + cachedHeight);
                    continue;
                }
            }

            entryHeightCache[entry.Sequence] = newHeight;
            entryVariantCache[entry.Sequence] = variant;
        }

        if (entryVariantCache.Count > 20000)
        {
            entryVariantCache.Clear();
        }

        if (viewChanged || hasNewOwnMessageInView || (hasNewEntries && !scrollbarHeld && (nearBottomBeforeDraw || stickToBottom)))
        {
            ImGui.SetScrollHereY(1f);
            stickToBottom = true;
        }
        else if (stickToBottom && plugin.IsChatFontAvailable && ImGui.GetScrollMaxY() - ImGui.GetScrollY() > 2f)
        {
            ImGui.SetScrollY(ImGui.GetScrollMaxY());
        }

        lastSeenSequenceByView[viewKey] = viewSeenMax;
    }

    private bool IsSelfAuthored(ChatLogEntry entry) =>
        entry.ChatType == XivChatType.TellOutgoing
        || string.Equals(entry.Sender, plugin.OwnCharacterName, StringComparison.OrdinalIgnoreCase);

    private void DrawCompose(Configuration config)
    {
        var showingWhisper = activeWhisperTarget.Length > 0;
        var tab = showingWhisper ? null : config.ChatTabs.Find(t => t.Id == activeTabId);

        string channelLabel;
        if (showingWhisper)
        {
            channelLabel = Loc.T("Channel.WhisperWithTarget", ChatWindow.FirstName(activeWhisperTarget));
        }
        else if (tab != null)
        {
            channelLabel = ChannelLabel(tab.LastChannel, tab.LinkshellNumber, tab.CrossWorldLinkshellNumber);
        }
        else
        {
            plugin.IsSecondaryChatInputActive = false;
            return;
        }

        var modernCompose = ModernStyle.On(config);
        var minimalCompose = ModernStyle.Minimal(config);
        using var composeRounding = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, (modernCompose ? 10f : minimalCompose ? 3f : 5f) * ImGuiHelpers.GlobalScale);
        using var minimalFrame = ImRaii.PushColor(ImGuiCol.FrameBg, new Vector4(1f, 1f, 1f, 0.035f), minimalCompose)
            .Push(ImGuiCol.FrameBgHovered, new Vector4(1f, 1f, 1f, 0.05f), minimalCompose)
            .Push(ImGuiCol.FrameBgActive, new Vector4(1f, 1f, 1f, 0.06f), minimalCompose);
        var tag = showingWhisper
            ? ChatWindow.ShortTag(ChatChannel.Whisper, 1, 1, activeWhisperTarget)
            : ChatWindow.ShortTag(tab!.LastChannel, tab.LinkshellNumber, tab.CrossWorldLinkshellNumber, string.Empty);
        var tagColor = showingWhisper
            ? ChatWindow.ChannelColorFor(config, ChatChannel.Whisper, 1, 1)
            : ChatWindow.ChannelColorFor(config, tab!.LastChannel, tab.LinkshellNumber, tab.CrossWorldLinkshellNumber);
        if (ChatWindow.DrawChannelTagButton("##secCompChannel", tag, tagColor) && !showingWhisper)
        {
            ImGui.OpenPopup("##secComposeChannelPicker");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(channelLabel);
        }

        ImGui.SameLine();
        if (!showingWhisper)
        {
            DrawChannelPicker(tab!);
        }

        if (refocusCompose)
        {
            ImGui.SetKeyboardFocusHere();
            refocusCompose = false;
        }

        var sendWidth = ImGui.GetFrameHeight() * 1.25f;
        ImGui.SetNextItemWidth(-(sendWidth + ImGui.GetStyle().ItemSpacing.X));
        var submitted = ImGui.InputTextWithHint("##secondaryCompose", Loc.T("Compose.Placeholder", channelLabel), ref composeText, 2000, ImGuiInputTextFlags.EnterReturnsTrue);
        plugin.IsSecondaryChatInputActive = ImGui.IsItemActive();
        if (modernCompose)
        {
            ModernStyle.DrawFocusRing(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), config, ImGui.IsItemActive());
        }
        ImGui.SameLine();
        if (ChatWindow.DrawSendButton(config, sendWidth, string.IsNullOrWhiteSpace(composeText)))
        {
            submitted = true;
        }

        if (submitted)
        {
            var text = composeText;
            var error = showingWhisper
                ? plugin.SendToChannel(ChatChannel.Whisper, 1, 1, activeWhisperTarget, text)
                : plugin.SendToChannel(tab!.LastChannel == ChatChannel.Whisper ? ChatChannel.Say : tab.LastChannel, tab.LinkshellNumber, tab.CrossWorldLinkshellNumber, string.Empty, text);
            composeError = error;
            if (error == null)
            {
                composeText = string.Empty;
            }

            refocusCompose = true;
        }

        if (composeError != null)
        {
            ImGui.TextColored(new Vector4(1f, 0.45f, 0.45f, 1f), composeError);
        }
    }

    private static readonly (ChatChannel Channel, string LocKey)[] PickableChannels =
    {
        (ChatChannel.Say, "Channel.Say"),
        (ChatChannel.Party, "Channel.Party"),
        (ChatChannel.Alliance, "Channel.Alliance"),
        (ChatChannel.FreeCompany, "Channel.FreeCompany"),
        (ChatChannel.Yell, "Channel.Yell"),
        (ChatChannel.Shout, "Channel.Shout"),
        (ChatChannel.PvpTeam, "Channel.PvpTeam"),
        (ChatChannel.NoviceNetwork, "Channel.NoviceNetwork"),
    };

    private void DrawChannelPicker(ChatTab tab)
    {
        using var popup = ImRaii.Popup("##secComposeChannelPicker");
        if (!popup.Success)
        {
            return;
        }

        foreach (var (channel, key) in PickableChannels)
        {
            if (ImGui.Selectable(Loc.T(key) + "##secPick" + channel, tab.LastChannel == channel))
            {
                tab.LastChannel = channel;
                plugin.SaveConfiguration();
            }
        }

        ImGui.Separator();
        for (var number = 1; number <= 8; number++)
        {
            var label = ChannelLabel(ChatChannel.Linkshell, number, 1);
            if (ImGui.Selectable(label + "##secPickLs" + number, tab.LastChannel == ChatChannel.Linkshell && tab.LinkshellNumber == number))
            {
                tab.LastChannel = ChatChannel.Linkshell;
                tab.LinkshellNumber = number;
                plugin.SaveConfiguration();
            }
        }

        ImGui.Separator();
        for (var number = 1; number <= 8; number++)
        {
            var label = ChannelLabel(ChatChannel.CrossWorldLinkshell, 1, number);
            if (ImGui.Selectable(label + "##secPickCwls" + number, tab.LastChannel == ChatChannel.CrossWorldLinkshell && tab.CrossWorldLinkshellNumber == number))
            {
                tab.LastChannel = ChatChannel.CrossWorldLinkshell;
                tab.CrossWorldLinkshellNumber = number;
                plugin.SaveConfiguration();
            }
        }
    }

    private static string ChannelLabel(ChatChannel channel, int linkshellNumber, int crossWorldLinkshellNumber)
    {
        foreach (var (pickable, key) in PickableChannels)
        {
            if (pickable == channel)
            {
                return Loc.T(key);
            }
        }

        return channel switch
        {
            ChatChannel.Linkshell => NumberedLabel(Loc.T("Channel.Linkshell"), linkshellNumber, NativeChannels.GetExistingLinkshells()),
            ChatChannel.CrossWorldLinkshell => NumberedLabel(Loc.T("Channel.CrossWorldLinkshell"), crossWorldLinkshellNumber, NativeChannels.GetExistingCrossWorldLinkshells()),
            _ => Loc.T("Channel.Say"),
        };
    }

    private static string NumberedLabel(string baseName, int number, List<(int Number, string Name)> existing)
    {
        var match = existing.Find(e => e.Number == number);
        return match.Name != null ? $"{baseName} [{number}]: {match.Name}" : $"{baseName} [{number}]";
    }

    private static bool MatchesWhisper(ChatLogEntry entry, string target) =>
        ChatWindow.MatchesWhisperTargetIgnoringCutoff(entry, target);

    private void RevalidateHeightCache(float width, float fontSize)
    {
        if (measuredWidth < 0f)
        {
            measuredWidth = width;
            measuredFontSize = fontSize;
            return;
        }

        if (MathF.Abs(width - measuredWidth) <= 0.5f && MathF.Abs(fontSize - measuredFontSize) <= 0.01f)
        {
            stableMeasureFrames = 0;
            return;
        }

        if (MathF.Abs(width - pendingMeasureWidth) > 0.5f || MathF.Abs(fontSize - pendingMeasureFontSize) > 0.01f)
        {
            pendingMeasureWidth = width;
            pendingMeasureFontSize = fontSize;
            stableMeasureFrames = 0;
            return;
        }

        if (++stableMeasureFrames < 8)
        {
            return;
        }

        entryHeightCache.Clear();
        entryVariantCache.Clear();
        provisionalHeightSequences.Clear();
        measuredWidth = width;
        measuredFontSize = fontSize;
        stableMeasureFrames = 0;
    }
}
