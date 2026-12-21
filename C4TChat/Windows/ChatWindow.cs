using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using C4TChat.Services;

namespace C4TChat.Windows;

internal sealed partial class ChatWindow : Window
{
    private const string GenericDraftKey = "*generic*";
    private const int MaxLiveEntriesConsidered = 600;
    private const string NoviceNetworkDraftKey = "*nn*";
    private const string TabDraftKeyPrefix = "*tab*";
    private const float SplitterHeight = 6f;
    private const float MaxComposeAreaHeight = 400f;

    private const float EmbeddedPreviewHeight = 160f;

    private const float FooterBottomPaddingPx = 6f;

    private const float BottomToleranceForNewMessagePx = 12f;
    private static readonly Vector4 SearchHighlightColor = new(1f, 0.65f, 0.15f, 1f);
    private static readonly Vector4 LinkColor = new(0.4f, 0.7f, 1f, 1f);

    private readonly Plugin plugin;

    private string inputText = string.Empty;
    private string currentDraftKey = string.Empty;
    private string validationMessage = string.Empty;
    private string newSnippetName = string.Empty;
    private string snippetSearchFilter = string.Empty;
    private string channelPickerWhisperInput = string.Empty;
    private string activeWhisperTabTarget = string.Empty;

    private ulong lastRestoredCharacterKey = ulong.MaxValue;
    private bool forceScrollToBottomOnNextViewChange;

    private bool noviceNetworkTabActive;

    private int noviceNetworkUnread;
    private string? pendingTabForceSelect;

    private Guid? pendingFixedTabForceSelect;
    private int selectionStart;
    private int selectionEnd;
    private int cursorPos;

    private int? pendingCursorCharIndex;
    private int? stashedCursorCharIndex;
    private int pinToBottomFramesRemaining;
    private bool stickToBottom = true;
    private bool scrollbarHeld;
    private readonly HashSet<string> viewsLeftAtBottom = new();
    private string cachedInput = string.Empty;
    private int cachedMaxLength = -1;
    private int cachedPrefixBytes = -1;
    private List<string> cachedChunks = new();
    private List<MappedChunk> cachedMappedChunks = new();

    private int historyBrowseIndex = -1;

    private bool pendingSnippetExpand;
    private bool pendingChannelPrefix;
    private (ChatChannel Channel, int Number)? prefixSwitch;
    private SecondaryChatWindow? splitPane;

    internal Vector2 LastWindowPos { get; private set; }

    internal Vector2 LastWindowSize { get; private set; }

    internal long LastDrawTick { get; private set; }
    private bool pendingTab;
    private int completionStart = -1;
    private int completionEnd = -1;
    private List<string> completionCandidates = new();
    private int completionIndex;

    private readonly Dictionary<Guid, int> fixedTabMentionCounts = new();

    private readonly PlayerCard playerCard;

    internal void OpenPlayerCard(ChatLogEntry entry) => playerCard.Open(entry);

    private string newSnippetShortcut = string.Empty;

    private string historyBrowseOriginalDraft = string.Empty;
    private bool splitterDragging;

    private float measuredFooterHeight = 60f;
    private float measuredEmbeddedPreviewHeight;
    private bool pendingSendFromEnter;
    private bool pendingFocusInput;
    private bool composeBoxActive;

    private const long DraftSaveDebounceMs = 800;
    private bool draftSavePending;
    private long draftSaveDueTick;
    private bool pendingAutoTranslatePopup;
    private string autoTranslateSearch = string.Empty;
    private uint? autoTranslateBrowseGroup;

    private Guid activeTabId;

    private long lastSeenSequence;

    private readonly Dictionary<string, long> lastSeenSequenceByView = new();
    private long initialSeenSequence;
    private long nextPreloadSequence = -1;

    private bool lastKnownFontAvailable = true;

    private readonly Dictionary<long, float> entryHeightCache = new();
    private float measuredWidth = -1f;
    private float measuredFontSize = -1f;
    private float pendingMeasureWidth = -1f;
    private float pendingMeasureFontSize = -1f;
    private int stableMeasureFrames;
    private readonly HashSet<long> provisionalHeightSequences = new();

    private readonly Dictionary<long, byte> entryVariantCache = new();

    private readonly List<ChatLogEntry> visibleEntriesBuffer = new();

    private string? noteEditorKey;
    private string noteEditorText = string.Empty;
    private bool openNoteEditor;

    private string? pendingScrollBookmarkKey;

    private long? pendingScrollSequence;
    private int pendingScrollFramesLeft;
    private bool awaySummaryExpanded;

    internal Guid ActiveTabId => activeTabId;

    internal string ActiveWhisperTabTarget => activeWhisperTabTarget;

    internal event Action? ViewChanged;

    private float tabStripScrollX;

    private float tabStripScrollRawTarget;
    private float tabStripContentWidth;

    private readonly List<float> tabStripTabStartOffsets = new();

    private readonly List<ChatLogEntry> viewMatchingLiveEntriesBuffer = new();

    private readonly List<ChatLogEntry> liveEntriesBuffer = new();

    private List<string> historyPopupDates = new();
    private List<string> historyPopupWhisperTargets = new();

    private readonly List<long> previousViewEntrySequences = new();
    private bool unreadTabScrolledLeft;
    private int tabStripFirstRow;
    private int tabStripRowCount = 1;
    private bool tabWrap;
    private int tabWrapRow;
    private float tabWrapX;
    private float tabWrapWidth;
    private int tabWrapVisible = 1;
    private float tabWrapStep;

    private (bool Visible, int Side, Vector2 Offset) PlaceTab(float runningX, float tabWidth, float stripWidth)
    {
        if (!tabWrap)
        {
            var side = runningX + tabWidth <= tabStripScrollX + 0.5f ? -1 : runningX >= tabStripScrollX + stripWidth - 0.5f ? 1 : 0;
            var visible = runningX >= tabStripScrollX - 0.5f && runningX + tabWidth <= tabStripScrollX + stripWidth + 0.5f;
            return (visible, side, new Vector2(runningX - tabStripScrollX, 0f));
        }

        if (tabWrapX > 0f && tabWrapX + tabWidth > tabWrapWidth + 0.5f)
        {
            tabWrapRow++;
            tabWrapX = 0f;
        }

        var row = tabWrapRow;
        var x = tabWrapX;
        tabWrapX += tabWidth + ImGui.GetStyle().ItemSpacing.X;
        var rowSide = row < tabStripFirstRow ? -1 : row >= tabStripFirstRow + tabWrapVisible ? 1 : 0;
        return (rowSide == 0, rowSide, new Vector2(x, (row - tabStripFirstRow) * tabWrapStep));
    }

    private bool unreadTabScrolledRight;
    private List<ChatLogEntry>? loadedHistoryEntries;
    private string? loadedHistoryLabel;
    private string historySearchFilter = string.Empty;
    private string lastViewKey = string.Empty;
    private readonly Dictionary<string, float> viewScrollPositions = new();
    private readonly Dictionary<string, int> whisperUnreadCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, int> fixedTabUnreadCounts = new();

    private readonly HashSet<string> whisperHistoryShownThisSession = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, List<ChatLogEntry>> whisperPreloadedHistory = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Task<List<ChatLogEntry>>> pendingWhisperHistoryLoads = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> whisperHistoryLoadedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> pendingWhisperHistoryStartedAt = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, long> whisperCloseCutoff = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<Guid, long> fixedTabClearCutoff = new();

    private long? noviceNetworkClearCutoff;

    private bool rightClickedOnName;

    private ImGuiWindowFlags baseFlags;

    private int c4tColorsPushed;

    private ModernStyle.Pushed modernPushed;
    private float currentOpacity = 1f;

    private long? newMessagesDividerSequence;
    private bool dividerCheckPending;

    private readonly Dictionary<string, long> bottomSeenSequenceByView = new();
    private int newBelowCountLastFrame;
    private bool showJumpButtonLastFrame;

    private readonly List<ChatLogEntry> currentViewEntries = new();
    private string currentViewLabel = string.Empty;

    private int seenLayoutVersion = -1;

    public ChatWindow(Plugin plugin) : base(WindowTitles.Chat)
    {
        this.plugin = plugin;
        playerCard = new PlayerCard(plugin, OpenWhisperTabWithHistory, e =>
        {
            noteEditorKey = e.SenderKey;
            noteEditorText = plugin.GetPlayerNote(e) ?? string.Empty;
            openNoteEditor = true;
        });
        Position = new Vector2(18, 868);
        PositionCondition = ImGuiCond.FirstUseEver;
        Size = new Vector2(658, 511);
        SizeCondition = ImGuiCond.FirstUseEver;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(400, 220),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        Flags |= ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoTitleBar;

        baseFlags = Flags;

        RespectCloseHotkey = false;

        InhibitAtkCollision = false;

        IsOpen = true;

        var existingEntries = plugin.ChatLog.Snapshot();
        if (existingEntries.Count > 0)
        {
            lastSeenSequence = existingEntries[^1].Sequence;

            initialSeenSequence = lastSeenSequence;
        }
    }

    public override void PreDraw()
    {
        var opacity = IsFocused ? plugin.Configuration.WindowOpacity : plugin.Configuration.UnfocusedWindowOpacity;
        ImGui.SetNextWindowBgAlpha(opacity);
        currentOpacity = opacity;
        c4tColorsPushed = C4tTheme.PushColors(plugin.Configuration);
        modernPushed = ModernStyle.PushWindow(plugin.Configuration);

        var flags = baseFlags;
        if (plugin.Configuration.ChatWindowLockPosition)
        {
            flags |= ImGuiWindowFlags.NoMove;
        }

        if (plugin.Configuration.ChatWindowLockSize)
        {
            flags |= ImGuiWindowFlags.NoResize;
        }

        Flags = flags;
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
        LastWindowPos = ImGui.GetWindowPos();
        LastWindowSize = ImGui.GetWindowSize();
        LastDrawTick = Environment.TickCount64;

        if (!plugin.Configuration.ShowPerformanceOverlay)
        {
            DrawCore();
            C4tTheme.DrawModernCorners(plugin.Configuration, currentOpacity);
            return;
        }

        var start = PerfStats.Start();
        try
        {
            DrawCore();
            C4tTheme.DrawModernCorners(plugin.Configuration, currentOpacity);
        }
        finally
        {
            plugin.Perf.ChatWindow.Add(PerfStats.ElapsedMs(start));
            plugin.Perf.VisibleEntries = visibleEntriesBuffer.Count;
            plugin.Perf.CachedHeights = entryHeightCache.Count;
        }
    }

    internal void NotifyViewChanged() => ViewChanged?.Invoke();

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
        if (stickToBottom)
        {
            pinToBottomFramesRemaining = Math.Max(pinToBottomFramesRemaining, 3);
        }
    }

    internal void RequestComposeFocus() => pendingFocusInput = true;

    internal void OnProfileApplied()
    {
        var config = plugin.Configuration;
        if (string.IsNullOrEmpty(activeWhisperTabTarget) && !noviceNetworkTabActive && config.ChatTabs.Count > 0 && config.ChatTabs.Find(t => t.Id == activeTabId) == null)
        {
            activeTabId = config.ChatTabs[0].Id;
            pendingFixedTabForceSelect = activeTabId;
            LoadChannelSelection(config.ChatTabs[0], plugin.GetCharacterState());
            lastViewKey = string.Empty;
            ViewChanged?.Invoke();
        }

        tabStripScrollX = 0f;
        tabStripScrollRawTarget = 0f;
        tabStripFirstRow = 0;
    }

    private void DrawCore()
    {
        C4tTheme.DrawDecorations(plugin.Configuration, currentOpacity);
        plugin.TestMessages.Tick();

        if (plugin.LayoutVersion != seenLayoutVersion)
        {
            seenLayoutVersion = plugin.LayoutVersion;
            entryHeightCache.Clear();
            entryVariantCache.Clear();
            provisionalHeightSequences.Clear();
        }

        ApplyCompletedWhisperHistoryLoads();
        ApplyCompletedFullTextSearch();

        var justActivatedThisFrame = plugin.ConsumePendingChatActivation();
        if (justActivatedThisFrame)
        {
            pendingFocusInput = true;

            if (plugin.ConsumePendingPreviewCursorTarget() is { } previewCursorTarget)
            {
                stashedCursorCharIndex = previewCursorTarget;
            }
        }

        using var chatFontScope = plugin.PushChatFont();

        var fontAvailableNow = plugin.IsChatFontAvailable;
        if (fontAvailableNow != lastKnownFontAvailable)
        {
            lastKnownFontAvailable = fontAvailableNow;

            if (fontAvailableNow && provisionalHeightSequences.Count > 0)
            {
                foreach (var seq in provisionalHeightSequences)
                {
                    entryHeightCache.Remove(seq);
                }

                provisionalHeightSequences.Clear();
            }
        }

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
        var messenger = ModernStyle.Messenger(config);
        var state = plugin.GetCharacterState();

        if (plugin.CurrentCharacterKey != lastRestoredCharacterKey)
        {
            lastRestoredCharacterKey = plugin.CurrentCharacterKey;
            RestoreLastActiveView(config, state);
        }

        if (focusInputDelayFrames > 0 && --focusInputDelayFrames == 0)
        {
            pendingFocusInput = true;
        }

        if (plugin.PendingWhisperTarget is { } pendingTarget)
        {
            EnterWhisperView(config, state, pendingTarget);
            plugin.PendingWhisperTarget = null;
        }

        SyncDraft(state);

        if (config.ReplyHotkeyEnabled
            && ImGui.GetIO().KeyCtrl
            && ImGui.IsKeyPressed(ImGuiKey.R, false)
            && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
        {
            if (plugin.ReplyToLastWhisper())
            {
                pendingFocusInput = true;
            }
        }

        if (plugin.PendingChatPrefillText is { } prefillText)
        {
            plugin.PendingChatPrefillText = null;
            InsertChatPrefillText(state, prefillText);
        }

        if (!string.IsNullOrEmpty(activeWhisperTabTarget))
        {
            state.LastChannel = ChatChannel.Whisper;
            state.LastWhisperTarget = activeWhisperTabTarget;

            whisperUnreadCounts.Remove(activeWhisperTabTarget);
        }
        else if (!noviceNetworkTabActive)
        {
            fixedTabUnreadCounts.Remove(activeTabId);
            fixedTabMentionCounts.Remove(activeTabId);
        }

        IDisposable? messengerMain = null;
        if (messenger)
        {
            var rootPos = ImGui.GetWindowPos();
            var rootSize = ImGui.GetWindowSize();
            var sidebarWidth = SidebarWidth(config, rootSize.X);
            DrawSidebar(config, state, sidebarWidth);
            ImGui.SetCursorScreenPos(rootPos + new Vector2(sidebarWidth, 0f));
            using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f) * ImGuiHelpers.GlobalScale))
            {
                ImGui.BeginChild("##messengerMain", new Vector2(rootSize.X - sidebarWidth, rootSize.Y), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground);
                messengerMain = EndChildScope.Instance;
            }

            DrawMessengerHeader(config, state);
            if (state.LastChannel == ChatChannel.Whisper && string.IsNullOrEmpty(activeWhisperTabTarget))
            {
                DrawWhisperTarget(state);
            }

            DrawWhisperBanner(config, state);
        }
        else
        {
            if (state.LastChannel == ChatChannel.Whisper && string.IsNullOrEmpty(activeWhisperTabTarget))
            {
                DrawWhisperTarget(state);
            }

            DrawLogTabBar(config, state);
            DrawWhisperBanner(config, state);

            if (config.ChatToolbarExpanded && !minimal)
            {
                DrawLogToolbar(config, state);
            }
        }

        using var messengerScope = messengerMain;

        var mappedChunks = GetMappedChunks(inputText, config.MaxMessageLength, plugin.GetChannelPrefixBytes(state));
        var chunks = cachedChunks;
        plugin.CurrentPreviewChunks = chunks;
        plugin.CurrentPreviewMappedChunks = mappedChunks;

        var minInputBoxHeight = ImGui.GetFrameHeight();

        var previewReserve = config.PreviewPosition == PreviewPosition.Inside ? measuredEmbeddedPreviewHeight : 0f;
        var minComposeAreaHeight = minInputBoxHeight + measuredFooterHeight + previewReserve;

        var composeAreaHeight = Math.Clamp(config.ComposeAreaHeight, minComposeAreaHeight, MathF.Max(minComposeAreaHeight, MaxComposeAreaHeight));
        var inputBoxHeight = Math.Max(minInputBoxHeight, composeAreaHeight - measuredFooterHeight - previewReserve);

        DrawAwaySummary(config);
        HandleSearchHotkeys();
        DrawSearchCollapsedBar(config);

        if (modern)
        {
            ImGui.Dummy(new Vector2(1f, 1f * ImGuiHelpers.GlobalScale));
        }

        var windowPos = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var logTop = ImGui.GetCursorScreenPos().Y;
        var inset = modern ? ModernStyle.Inset : 0f;
        var composeReserve = modern ? MathF.Round(5f * ImGuiHelpers.GlobalScale) : minimal ? MathF.Round(1f * ImGuiHelpers.GlobalScale) : 0f;
        var searchVisible = searchOpen && !searchCollapsed && !SearchDetached;
        searchNarrowLastFrame = SearchPanelNarrow(windowSize.X);
        var searchReplacesLog = searchVisible && searchNarrowLastFrame;
        var searchWidth = searchVisible && !searchReplacesLog ? SearchPanelWidth(windowSize.X) : 0f;
        var splitTab = searchVisible ? null : SplitViewTab(config, windowSize.X);
        var mainLogWidth = splitTab != null
            ? MathF.Round(windowSize.X * Math.Clamp(config.SplitViewRatio, 0.25f, 0.75f))
            : windowSize.X - searchWidth;
        mainLogWidth -= inset * (splitTab == null && searchWidth <= 0f ? 2f : 1f);
        ImGui.PushClipRect(windowPos, windowPos + windowSize, false);
        ImGui.SetCursorScreenPos(new Vector2(windowPos.X + inset, logTop));
        if (searchReplacesLog)
        {
            DrawSearchPanel(config, new Vector2(windowSize.X - (inset * 2f), -(composeAreaHeight + SplitterHeight + composeReserve)));
        }
        else
        using (ImRaii.PushColor(ImGuiCol.ChildBg, C4tTheme.LogBackground(config)))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, (minimal ? new Vector2(8f, 3f) : new Vector2(16f, 6f)) * ImGuiHelpers.GlobalScale)
                   .Push(ImGuiStyleVar.ChildBorderSize, 0f))
        using (ImRaii.Child("##chatLogScroll", new Vector2(mainLogWidth, -(composeAreaHeight + SplitterHeight + composeReserve)), true, ImGuiWindowFlags.AlwaysVerticalScrollbar))
        {
            ImGui.SetScrollX(0f);
            C4tTheme.DrawWatermark(plugin);

            var wantedInset = (minimal ? 8f : 16f) * ImGuiHelpers.GlobalScale;
            var actualInset = ImGui.GetCursorScreenPos().X - ImGui.GetWindowPos().X;
            var extraInset = MathF.Max(0f, wantedInset - actualInset);
            if (extraInset > 0f)
            {
                ImGui.Indent(extraInset);
            }

            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, config.LineSpacing), config.LineSpacing >= 0f))
            {
                EnsureActiveViewInMainWindow(config, state);
                DrawChatLogEntries(config, state, composeAreaHeight, inputBoxHeight);
            }

            if (extraInset > 0f)
            {
                ImGui.Unindent(extraInset);
            }
        }

        if (splitTab != null)
        {
            DrawSplitPane(config, splitTab, windowSize.X - mainLogWidth - (inset * 2f));
        }
        else if (searchVisible && !searchReplacesLog)
        {
            var logHeight = ImGui.GetItemRectSize().Y;
            if (modern)
            {
                var paneGap = 6f * ImGuiHelpers.GlobalScale;
                ImGui.SameLine(0f, paneGap);
                DrawSearchPanel(config, new Vector2(MathF.Max(40f, searchWidth - paneGap - inset), logHeight));
            }
            else
            {
                ImGui.SameLine(0f, 0f);
                var paneStart = ImGui.GetCursorScreenPos();
                DrawSearchPanel(config, new Vector2(searchWidth, logHeight));
                ImGui.GetWindowDrawList().AddLine(paneStart, paneStart + new Vector2(0f, logHeight), ImGui.GetColorU32(ImGuiCol.Separator), 1.5f * ImGuiHelpers.GlobalScale);
            }
        }

        var logBottom = ImGui.GetItemRectMax().Y;
        if (minimal)
        {
            ImGui.GetWindowDrawList().AddLine(new Vector2(windowPos.X, logBottom), new Vector2(windowPos.X + windowSize.X, logBottom), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)));
        }
        else if (!modern)
        {
            var edgeLine = ImGui.GetColorU32(ImGuiCol.Separator, 0.8f);
            ImGui.GetWindowDrawList().AddLine(new Vector2(windowPos.X, logTop), new Vector2(windowPos.X + windowSize.X, logTop), edgeLine);
            ImGui.GetWindowDrawList().AddLine(new Vector2(windowPos.X, logBottom), new Vector2(windowPos.X + windowSize.X, logBottom), edgeLine);
        }

        ImGui.PopClipRect();

        DrawPlayerNoteEditor();
        playerCard.Draw();

        DrawSplitter(config, minComposeAreaHeight);

        if (config.PreviewPosition == PreviewPosition.Inside && plugin.IsPreviewVisible)
        {
            var previewTop = ImGui.GetCursorScreenPos().Y;
            DrawEmbeddedPreview(config, mappedChunks);
            measuredEmbeddedPreviewHeight = MathF.Ceiling(Math.Max(0f, ImGui.GetCursorScreenPos().Y - previewTop));
        }
        else
        {
            measuredEmbeddedPreviewHeight = 0f;
        }

        if (composeBoxActive && ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            ImGuiP.ClearActiveID();
        }

        var capsule = modern || minimal;
        using var composeRounding = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, (modern ? 10f : minimal ? 3f : 5f) * ImGuiHelpers.GlobalScale);
        var capsuleFrame = ImRaii.PushColor(ImGuiCol.FrameBg, Vector4.Zero, capsule)
            .Push(ImGuiCol.FrameBgHovered, new Vector4(1f, 1f, 1f, minimal ? 0.025f : 0.04f), capsule)
            .Push(ImGuiCol.FrameBgActive, Vector4.Zero, capsule);
        var capsuleBorder = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f, capsule);
        var composeRowStart = ImGui.GetCursorScreenPos();
        var composeScale = ImGuiHelpers.GlobalScale;
        var composeInset = minimal ? 5f * composeScale : inset;
        var composeLeft = windowPos.X + composeInset;
        var composeRight = windowPos.X + windowSize.X - composeInset;
        var composePadX = (minimal ? 1f : 6f) * composeScale;
        var composeGap = (minimal ? 2f : 4f) * composeScale;
        if (capsule)
        {
            StoreComposeCapsule(new Vector2(composeLeft, composeRowStart.Y), new Vector2(composeRight, composeRowStart.Y + inputBoxHeight));
            DrawComposeCapsuleBackground(config);
            ImGui.SetCursorScreenPos(new Vector2(composeLeft + composePadX, composeRowStart.Y + MathF.Max(0f, (inputBoxHeight - ImGui.GetFrameHeight()) / 2f)));
        }

        DrawChannelPickerButton(config, state);
        if (capsule)
        {
            var pickerRight = ImGui.GetItemRectMax().X;
            ImGui.SetCursorScreenPos(new Vector2(pickerRight + composeGap, composeRowStart.Y));
            var dividerX = pickerRight + (composeGap / 2f);
            var dividerInset = MathF.Min(inputBoxHeight * 0.25f, 6f * composeScale);
            ImGui.GetWindowDrawList().AddLine(
                new Vector2(dividerX, composeRowStart.Y + dividerInset),
                new Vector2(dividerX, composeRowStart.Y + inputBoxHeight - dividerInset),
                ImGui.GetColorU32(ImGuiCol.Separator),
                1f * composeScale);
        }
        else
        {
            ImGui.SameLine();
        }

        if (pendingFocusInput)
        {
            ImGui.SetWindowFocus();
            ImGui.SetKeyboardFocusHere();
            pendingFocusInput = false;
        }

        var sendingMultiMessage = plugin.IsSending && plugin.SendTotal > 1;

        var sendButtonWidth = capsule ? ImGui.GetFrameHeight() : ImGui.GetFrameHeight() * 1.25f;
        var composeInputSize = capsule
            ? new Vector2(MathF.Max(40f * composeScale, composeRight - composePadX - sendButtonWidth - composeGap - ImGui.GetCursorScreenPos().X), inputBoxHeight)
            : new Vector2(-(sendButtonWidth + ImGui.GetStyle().ItemSpacing.X), inputBoxHeight);
        ImGui.SetNextItemWidth(-1);
        const ImGuiInputTextFlags composeFlags = ImGuiInputTextFlags.CallbackAlways | ImGuiInputTextFlags.CallbackCharFilter | ImGuiInputTextFlags.AllowTabInput;
        var commandTint = GetCommandTint(config);
        float inputBoxBottom;
        using (ImRaii.Disabled(sendingMultiMessage))
        using (ImRaii.PushColor(ImGuiCol.Text, commandTint))
        {
            if (ImGui.InputTextMultiline("##composeText", ref inputText, 4000, composeInputSize, composeFlags, TrackTextState))
            {
                state.Drafts[currentDraftKey] = inputText;
                draftSavePending = true;
                draftSaveDueTick = Environment.TickCount64 + DraftSaveDebounceMs;
            }

            inputBoxBottom = ImGui.GetItemRectMax().Y;
        }

        if (prefixSwitch is { } switchTo)
        {
            prefixSwitch = null;
            ApplyChannelPrefix(config, state, switchTo.Channel, switchTo.Number);
        }

        var inputMin = ImGui.GetItemRectMin();
        var inputMax = ImGui.GetItemRectMax();

        if (draftSavePending && (ImGui.IsItemDeactivated() || Environment.TickCount64 >= draftSaveDueTick))
        {
            FlushPendingDraftSave();
        }

        composeBoxActive = ImGui.IsItemActive();
        plugin.IsChatInputActive = composeBoxActive;
        if (inputText.Length == 0 && !composeBoxActive)
        {
            ImGui.GetWindowDrawList().AddText(
                inputMin + ImGui.GetStyle().FramePadding,
                ImGui.GetColorU32(ImGuiCol.TextDisabled),
                ComposePlaceholder(state));
        }

        var afterInput = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(capsule
            ? new Vector2(composeRight - composePadX - sendButtonWidth, inputMin.Y + MathF.Max(0f, (inputMax.Y - inputMin.Y - ImGui.GetFrameHeight()) / 2f))
            : new Vector2(inputMax.X + ImGui.GetStyle().ItemSpacing.X, inputMin.Y));
        if (DrawSendButton(config, sendButtonWidth, sendingMultiMessage || string.IsNullOrWhiteSpace(inputText)))
        {
            TrySend(state);
        }

        capsuleFrame.Dispose();
        capsuleBorder.Dispose();
        ImGui.SetCursorScreenPos(afterInput);

        if (composeBoxActive && stashedCursorCharIndex is { } stashedIndex)
        {
            stashedCursorCharIndex = null;
            pendingCursorCharIndex = stashedIndex;
        }

        if (pendingAutoTranslatePopup)
        {
            pendingAutoTranslatePopup = false;
            plugin.EnsureAutoTranslateLoaded();

            autoTranslateSearch = GetWordAtCursor();
            autoTranslateBrowseGroup = null;
            ImGui.OpenPopup("##autoTranslatePopup");
        }

        DrawAutoTranslatePopup(state);

        if (pendingSendFromEnter)
        {
            pendingSendFromEnter = false;

            if (!justActivatedThisFrame)
            {
                TrySend(state);
            }
        }

        HandleSendHotkey(state, config);

        DrawComposeStatusRow(config, state, chunks);

        if (!string.IsNullOrEmpty(validationMessage))
        {
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), validationMessage);
        }

        measuredFooterHeight = MathF.Ceiling(Math.Max(0f, ImGui.GetCursorScreenPos().Y - inputBoxBottom) + FooterBottomPaddingPx);

        DrawSendingOverlay();
    }

    private ChatTab? SplitViewTab(Configuration config, float windowWidth)
    {
        if (!config.SplitViewEnabled || config.SplitViewTabId is not { } id || windowWidth < 420f * ImGuiHelpers.GlobalScale)
        {
            return null;
        }

        var tab = config.ChatTabs.Find(t => t.Id == id);
        if (tab == null)
        {
            return null;
        }

        var showingFixedTab = string.IsNullOrEmpty(activeWhisperTabTarget) && !noviceNetworkTabActive && loadedHistoryEntries == null;
        return showingFixedTab && activeTabId == id ? null : tab;
    }

    private void DrawSplitPane(Configuration config, ChatTab tab, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var height = ImGui.GetItemRectSize().Y;
        ImGui.SameLine(0f, 0f);
        splitPane ??= new SecondaryChatWindow(plugin, () => { });
        splitPane.DrawEmbeddedPane(config, tab, new Vector2(width, height));
        fixedTabUnreadCounts.Remove(tab.Id);

        var paneMin = ImGui.GetItemRectMin();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddLine(paneMin, paneMin + new Vector2(0f, height), ImGui.GetColorU32(ImGuiCol.Separator), 1.5f * scale);

        var label = tab.Name;
        var labelSize = ImGui.CalcTextSize(label);
        var pad = new Vector2(6f, 2f) * scale;
        var labelPos = new Vector2(paneMin.X + width - labelSize.X - (24f * scale), paneMin.Y + (4f * scale));
        drawList.AddRectFilled(labelPos - pad, labelPos + labelSize + pad, ImGui.GetColorU32(ImGuiCol.WindowBg, 0.85f), 4f * scale);
        drawList.AddText(labelPos, ImGui.GetColorU32(C4tTheme.ActiveMarkerColor(config)), label);
    }

    private void DrawSplitter(Configuration config, float minComposeAreaHeight)
    {
        var splitterAccent = C4tTheme.ActiveMarkerColor(config);
        using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero)
                   .Push(ImGuiCol.ButtonHovered, splitterAccent with { W = 0.25f })
                   .Push(ImGuiCol.ButtonActive, splitterAccent with { W = 0.45f }))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f))
        {
            ImGui.Button("##chatSplitter", new Vector2(-1, SplitterHeight));
        }

        if (ImGui.IsItemActive())
        {
            splitterDragging = true;
            config.ComposeAreaHeight = Math.Clamp(config.ComposeAreaHeight - ImGui.GetIO().MouseDelta.Y, minComposeAreaHeight, MathF.Max(minComposeAreaHeight, MaxComposeAreaHeight));
        }
        else if (splitterDragging)
        {
            splitterDragging = false;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        }
    }

    private void DrawChannelPickerButton(Configuration config, CharacterState state)
    {
        var tag = ChannelShortTag(state);
        var chevron = FontAwesomeIcon.ChevronDown.ToIconString();
        var style = ImGui.GetStyle();
        Vector2 chevronSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            chevronSize = ImGui.CalcTextSize(chevron) * 0.7f;
        }

        var tagSize = ImGui.CalcTextSize(tag);
        var size = new Vector2(tagSize.X + chevronSize.X + (style.FramePadding.X * 2f) + 6f, ImGui.GetFrameHeight());
        var min = ImGui.GetCursorScreenPos();
        bool pressed;
        var minimalPicker = ModernStyle.MinimalEnabled;
        using (ImRaii.PushColor(ImGuiCol.Button, minimalPicker ? Vector4.Zero : style.Colors[(int)ImGuiCol.FrameBg])
                   .Push(ImGuiCol.ButtonHovered, minimalPicker ? new Vector4(1f, 1f, 1f, 0.06f) : style.Colors[(int)ImGuiCol.FrameBgHovered])
                   .Push(ImGuiCol.ButtonActive, minimalPicker ? new Vector4(1f, 1f, 1f, 0.1f) : style.Colors[(int)ImGuiCol.FrameBgActive]))
        {
            pressed = ImGui.Button("##channelPickerButton", size);
        }

        var channelColor = GetActiveChannelColor(config, state);
        var drawList = ImGui.GetWindowDrawList();
        var textY = min.Y + ((size.Y - tagSize.Y) / 2f);
        drawList.AddText(new Vector2(min.X + style.FramePadding.X, textY), ImGui.GetColorU32(channelColor), tag);
        drawList.AddText(
            UiBuilder.IconFont,
            ImGui.GetFontSize() * 0.7f,
            new Vector2(min.X + style.FramePadding.X + tagSize.X + 6f, min.Y + ((size.Y - chevronSize.Y) / 2f)),
            ImGui.GetColorU32(channelColor with { W = 0.8f }),
            chevron);

        if (pressed)
        {
            ImGui.OpenPopup("##channelPicker");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(CurrentChannelLabel(state));
        }

        using var popup = ImRaii.Popup("##channelPicker");
        if (popup.Success)
        {
            DrawWhisperChannelMenu(state);
            DrawChannelOption(config, state, ChatChannel.Say, Loc.T("Channel.Say"));
            DrawChannelOption(config, state, ChatChannel.Party, Loc.T("Channel.Party"));
            DrawChannelOption(config, state, ChatChannel.Alliance, Loc.T("Channel.Alliance"));
            DrawChannelOption(config, state, ChatChannel.Yell, Loc.T("Channel.Yell"));
            DrawChannelOption(config, state, ChatChannel.Shout, Loc.T("Channel.Shout"));
            DrawChannelOption(config, state, ChatChannel.FreeCompany, Loc.T("Channel.FreeCompany"));
            DrawChannelOption(config, state, ChatChannel.PvpTeam, Loc.T("Channel.PvpTeam"));
            DrawChannelOption(config, state, ChatChannel.NoviceNetwork, Loc.T("Channel.NoviceNetwork"));

            var cwls = NativeChannels.GetExistingCrossWorldLinkshells();
            if (cwls.Count > 0)
            {
                ImGui.Separator();
                foreach (var (number, name) in cwls)
                {
                    DrawNumberedChannelOption(config, state, ChatChannel.CrossWorldLinkshell, number, $"{Loc.T("Channel.CrossWorldLinkshell")} [{number}]: {name}");
                }
            }

            var linkshells = NativeChannels.GetExistingLinkshells();
            if (linkshells.Count > 0)
            {
                ImGui.Separator();
                foreach (var (number, name) in linkshells)
                {
                    DrawNumberedChannelOption(config, state, ChatChannel.Linkshell, number, $"{Loc.T("Channel.Linkshell")} [{number}]: {name}");
                }
            }
        }
    }

    private void DrawWhisperChannelMenu(CharacterState state)
    {
        using var menu = AccentMenu(Loc.T("Channel.Whisper"), plugin.Configuration, icon: FontAwesomeIcon.CommentDots);
        if (!menu.Success)
        {
            return;
        }

        ImGui.SetNextItemWidth(200);
        if (ImGui.InputTextWithHint("##channelPickerWhisperTarget", Loc.T("Whisper.TargetHint"), ref channelPickerWhisperInput, 100, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            TryOpenWhisperFromChannelPicker();
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("Whisper.Open")))
        {
            TryOpenWhisperFromChannelPicker();
        }

        var partyMembers = plugin.GetPartyMemberNames();
        if (partyMembers.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextDisabled(Loc.T("Whisper.SuggestionsParty"));
            foreach (var name in partyMembers)
            {
                if (ImGui.Selectable(name + "##channelPickerWhisperParty"))
                {
                    plugin.OpenWhisperTab(name);
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        var recents = state.RecentWhisperTargets;
        if (recents.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextDisabled(Loc.T("Whisper.SuggestionsRecent"));
            foreach (var name in recents)
            {
                if (ImGui.Selectable(name + "##channelPickerWhisperRecent"))
                {
                    plugin.OpenWhisperTab(name);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
    }

    private void TryOpenWhisperFromChannelPicker()
    {
        var target = channelPickerWhisperInput.Trim();
        if (target.Length == 0)
        {
            return;
        }

        plugin.OpenWhisperTab(target);
        channelPickerWhisperInput = string.Empty;
        ImGui.CloseCurrentPopup();
    }

    private void DrawChannelOption(Configuration config, CharacterState state, ChatChannel channel, string label)
    {
        if (ImGui.Selectable(label + "##chan" + channel, state.LastChannel == channel))
        {
            SelectChannel(config, state, channel);
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawNumberedChannelOption(Configuration config, CharacterState state, ChatChannel channel, int number, string label)
    {
        var isSelected = state.LastChannel == channel
            && (channel == ChatChannel.Linkshell ? state.LinkshellNumber : state.CrossWorldLinkshellNumber) == number;
        if (ImGui.Selectable(label + "##chan" + channel + number, isSelected))
        {
            if (channel == ChatChannel.Linkshell)
            {
                state.LinkshellNumber = number;
            }
            else
            {
                state.CrossWorldLinkshellNumber = number;
            }

            SelectChannel(config, state, channel);
            ImGui.CloseCurrentPopup();
        }
    }

    internal void SelectChannel(Configuration config, CharacterState state, ChatChannel channel)
    {
        if (channel == ChatChannel.Whisper && !string.IsNullOrEmpty(state.LastWhisperTarget))
        {
            EnterWhisperView(config, state, state.LastWhisperTarget);
        }
        else
        {
            state.LastChannel = channel;
        }

        plugin.SaveConfiguration();
        ViewChanged?.Invoke();
    }

    private bool DrawToolbarIconButton(FontAwesomeIcon icon, Vector4? colorOverride = null)
    {
        var config = plugin.Configuration;
        if (config.ToolbarIconPack == ToolbarIconPack.Flat)
        {
            var flatColor = colorOverride ?? (config.ToolbarUseCustomIconColor ? config.ToolbarIconColor : (Vector4?)null);
            return DrawFlatIconButton("##flat" + (int)icon + "_" + (int)ImGui.GetCursorPosX(), icon, flatColor, ImGui.GetFrameHeight(), 0.85f);
        }

        if (config.ToolbarIconPack == ToolbarIconPack.Classic)
        {
            if (colorOverride is { } classicColor)
            {
                using var color = ImRaii.PushColor(ImGuiCol.Text, classicColor);
                return ImGuiComponents.IconButton(icon);
            }

            return ImGuiComponents.IconButton(icon);
        }

        var iconColor = colorOverride
            ?? (config.ToolbarUseCustomIconColor ? config.ToolbarIconColor : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);

        return GlassIconButton.Draw(icon, config.ToolbarIconPack, config.ToolbarIconBackgroundColor, iconColor);
    }

    private void DrawLogToolbar(Configuration config, CharacterState state)
    {
        if (DrawToolbarIconButton(FontAwesomeIcon.Search, searchOpen ? SearchHighlightColor : null))
        {
            ToggleSearchPanel();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ChatLog.SearchButtonTooltip"));
        }

        var showingWhisperForHistory = !string.IsNullOrEmpty(activeWhisperTabTarget);

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.CalendarAlt))
        {
            if (showingWhisperForHistory)
            {
                RefreshWhisperHistoryForTarget(activeWhisperTabTarget);
            }
            else
            {
                historyPopupDates = plugin.ChatLog.GetAvailableLogDates();
                historyPopupWhisperTargets = plugin.ChatLog.GetWhisperLogTargets();
                ImGui.OpenPopup("##historyDatesPopup");
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(showingWhisperForHistory ? Loc.T("ChatLog.LoadWhisperHistory") : Loc.T("ChatLog.LoadHistory"));
        }

        DrawHistoryDatesPopup();

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.Bookmark))
        {
            plugin.ToggleBookmarksWindow();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Bookmarks.Title"));
        }

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.FolderOpen))
        {
            try
            {
                System.IO.Directory.CreateDirectory(plugin.ChatLog.LogsFolderPath);
                Process.Start(new ProcessStartInfo(plugin.ChatLog.LogsFolderPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                plugin.Log.Warning(ex, "[C4TChat] Konnte den Log-Ordner nicht oeffnen.");
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ChatLog.OpenFolder"));
        }

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.Eraser))
        {
            ImGui.OpenPopup("##confirmClearTab");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.Clear"));
        }

        DrawClearTabConfirmationPopup(config);

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.EyeSlash))
        {
            plugin.HideChatWindow();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.HideChat"));
        }

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.Cog))
        {
            plugin.ToggleSettingsWindow();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.Settings"));
        }

        ImGui.SameLine();
        var lockPosition = plugin.Configuration.ChatWindowLockPosition;
        var lockSize = plugin.Configuration.ChatWindowLockSize;
        var anyLocked = lockPosition || lockSize;
        if (DrawToolbarIconButton(anyLocked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen))
        {
            ImGui.OpenPopup("##windowLockMenu");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.WindowLock"));
        }

        using (var lockPopup = ImRaii.Popup("##windowLockMenu"))
        {
            if (lockPopup.Success)
            {
                if (ImGui.Checkbox(Loc.T("Compose.WindowLockPosition"), ref lockPosition))
                {
                    plugin.Configuration.ChatWindowLockPosition = lockPosition;
                    plugin.SaveConfiguration();
                }

                if (ImGui.Checkbox(Loc.T("Compose.WindowLockSize"), ref lockSize))
                {
                    plugin.Configuration.ChatWindowLockSize = lockSize;
                    plugin.SaveConfiguration();
                }
            }
        }

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.WindowRestore))
        {
            plugin.TogglePreviewWindow();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.OpenPreviewWindow"));
        }

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.Wifi))
        {
            ImGui.OpenPopup("##noviceNetworkMenu");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("NoviceNetwork.MenuTooltip"));
        }

        using (var noviceNetworkPopup = ImRaii.Popup("##noviceNetworkMenu"))
        {
            if (noviceNetworkPopup.Success)
            {
                if (MenuItem(Loc.T("NoviceNetwork.Join"), config, icon: FontAwesomeIcon.SignInAlt))
                {
                    NoviceNetworkService.Connect(plugin.Log);
                }

                if (MenuItem(Loc.T("NoviceNetwork.Leave"), config, icon: FontAwesomeIcon.SignOutAlt))
                {
                    NoviceNetworkService.Disconnect(plugin.Log);
                }
            }
        }

        ImGui.SameLine();
        if (DrawToolbarIconButton(FontAwesomeIcon.Users))
        {
            NoviceNetworkService.OpenNativeMemberList(plugin.Log);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("NoviceNetwork.OpenList"));
        }

        ImGui.SameLine();
        DrawRpActionsMenu(state);

        if (loadedHistoryEntries != null)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"({loadedHistoryLabel})");
            ImGui.SameLine();
            if (DrawToolbarIconButton(FontAwesomeIcon.Bolt))
            {
                ReturnToLive();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("ChatLog.BackToLive"));
            }
        }
    }

    private string ExportCurrentView()
    {
        try
        {
            if (currentViewEntries.Count == 0)
            {
                return Loc.T("ChatLog.ExportEmpty");
            }

            var folder = System.IO.Path.Combine(plugin.ChatLog.LogsFolderPath, "Exports");
            System.IO.Directory.CreateDirectory(folder);

            var safeLabel = currentViewLabel;
            foreach (var invalid in System.IO.Path.GetInvalidFileNameChars())
            {
                safeLabel = safeLabel.Replace(invalid, '_');
            }

            var path = System.IO.Path.Combine(folder, $"{safeLabel}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt");
            var builder = new StringBuilder();
            foreach (var entry in currentViewEntries)
            {
                var sender = entry.SenderWorld != null ? $"{entry.Sender}@{entry.SenderWorld}" : entry.Sender;
                var direction = entry.ChatType == XivChatType.TellOutgoing ? ">> " : string.Empty;
                builder.Append('[').Append(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")).Append("] ")
                    .Append(ChannelDisplay.Tag(entry.ChatType)).Append(' ')
                    .Append(direction).Append(sender).Append(": ")
                    .Append(entry.Text.Replace('\r', ' ').Replace('\n', ' '))
                    .AppendLine();
            }

            System.IO.File.WriteAllText(path, builder.ToString());
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return Loc.T("ChatLog.ExportDone", currentViewEntries.Count);
        }
        catch (Exception ex)
        {
            plugin.Log.Warning(ex, "[C4TChat] Export fehlgeschlagen.");
            return Loc.T("ChatLog.ExportFailed");
        }
    }

    private void DrawHistoryDatesPopup()
    {
        using var popup = ImRaii.Popup("##historyDatesPopup");
        if (!popup.Success)
        {
            return;
        }

        var dates = historyPopupDates;
        var whisperTargets = historyPopupWhisperTargets;
        if (dates.Count == 0 && whisperTargets.Count == 0)
        {
            ImGui.TextDisabled(Loc.T("ChatLog.NoHistoryFiles"));
            return;
        }

        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##historyDateSearch", Loc.T("ChatLog.HistorySearchHint"), ref historySearchFilter, 40);

        using var dateList = ImRaii.Child("##historyDateList", new Vector2(220, 260), true);

        var anyDateShown = false;
        foreach (var date in dates)
        {
            if (historySearchFilter.Length > 0 && date.IndexOf(historySearchFilter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            if (!anyDateShown)
            {
                ImGui.TextDisabled(Loc.T("ChatLog.HistoryDatesHeader"));
                anyDateShown = true;
            }

            if (ImGui.Selectable(date))
            {
                var dayEntries = plugin.ChatLog.LoadHistoryFile(date);

                foreach (var dayEntry in dayEntries)
                {
                    dayEntry.Sequence = nextPreloadSequence--;
                }

                loadedHistoryEntries = dayEntries;
                loadedHistoryLabel = date;
                ImGui.CloseCurrentPopup();
            }
        }

        var anyWhisperShown = false;
        foreach (var target in whisperTargets)
        {
            if (historySearchFilter.Length > 0 && target.IndexOf(historySearchFilter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            if (!anyWhisperShown)
            {
                if (anyDateShown)
                {
                    ImGui.Separator();
                }

                ImGui.TextDisabled(Loc.T("ChatLog.HistoryWhispersHeader"));
                anyWhisperShown = true;
            }

            if (ImGui.Selectable(target + "##histWhisper" + target))
            {
                OpenWhisperTabWithHistory(target);
                ImGui.CloseCurrentPopup();
            }
        }

        if (!anyDateShown && !anyWhisperShown)
        {
            ImGui.TextDisabled(Loc.T("ChatLog.NoHistoryFiles"));
        }
    }

    private void DrawClearTabConfirmationPopup(Configuration config)
    {
        using var modal = ImRaii.PopupModal("##confirmClearTab", ImGuiWindowFlags.AlwaysAutoResize);
        if (!modal.Success)
        {
            return;
        }

        var showingWhisper = !string.IsNullOrEmpty(activeWhisperTabTarget);
        var activeTab = showingWhisper || noviceNetworkTabActive ? null : GetActiveFixedTab(config);
        var tabLabel = showingWhisper
            ? activeWhisperTabTarget
            : noviceNetworkTabActive
                ? Loc.T("Channel.NoviceNetwork")
                : activeTab?.Name ?? string.Empty;

        ImGui.TextUnformatted(Loc.T("ChatLog.ClearTabConfirm", tabLabel));

        if (ImGui.Button(Loc.T("ChatLog.ClearTabConfirmYes")))
        {
            var entries = plugin.ChatLog.Snapshot();
            var cutoff = entries.Count > 0 ? entries[^1].Sequence : 0;

            if (showingWhisper)
            {
                whisperCloseCutoff[activeWhisperTabTarget] = cutoff;
            }
            else if (noviceNetworkTabActive)
            {
                noviceNetworkClearCutoff = cutoff;
            }
            else if (activeTab != null)
            {
                fixedTabClearCutoff[activeTab.Id] = cutoff;
            }

            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("ChatLog.ClearTabConfirmCancel")))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawChatLogEntries(Configuration config, CharacterState state, float composeAreaHeight, float inputBoxHeight)
    {
        var viewingHistory = loadedHistoryEntries != null;

        plugin.ChatLog.CopyEntriesTo(liveEntriesBuffer);
        var liveEntries = liveEntriesBuffer;

        List<ChatLogEntry>? whisperPreload = null;
        if (!viewingHistory && !string.IsNullOrEmpty(activeWhisperTabTarget))
        {
            ReloadWhisperHistoryIfEvicted(activeWhisperTabTarget);
            whisperPreloadedHistory.TryGetValue(activeWhisperTabTarget, out whisperPreload);
        }

        var viewKey = viewingHistory
            ? $"H:{loadedHistoryLabel}"
            : !string.IsNullOrEmpty(activeWhisperTabTarget)
                ? $"W:{activeWhisperTabTarget}"
                : noviceNetworkTabActive
                    ? "NN"
                    : $"T:{activeTabId}";
        var viewChanged = viewKey != lastViewKey;
        if (viewChanged && lastViewKey.Length > 0)
        {
            viewScrollPositions[lastViewKey] = ImGui.GetScrollY();
            if (stickToBottom)
            {
                viewsLeftAtBottom.Add(lastViewKey);
            }
            else
            {
                viewsLeftAtBottom.Remove(lastViewKey);
            }
        }

        lastViewKey = viewKey;

        if (viewChanged)
        {
            newMessagesDividerSequence = config.ShowNewMessagesDivider && !viewingHistory
                ? lastSeenSequenceByView.GetValueOrDefault(viewKey, initialSeenSequence)
                : null;
            dividerCheckPending = newMessagesDividerSequence != null;
            showJumpButtonLastFrame = false;
            newBelowCountLastFrame = 0;
        }

        if (pendingScrollSequence != null && --pendingScrollFramesLeft <= 0)
        {
            pendingScrollSequence = null;
        }

        currentViewEntries.Clear();
        currentViewLabel = viewingHistory
            ? loadedHistoryLabel ?? "history"
            : !string.IsNullOrEmpty(activeWhisperTabTarget)
                ? activeWhisperTabTarget
                : noviceNetworkTabActive ? "NoviceNetwork" : GetActiveFixedTab(config)?.Name ?? "chat";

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

        var userScrolling = ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)
            && (io.MouseWheel != 0f || ImGui.IsMouseDown(ImGuiMouseButton.Left));
        if (userScrolling || ImGui.IsWindowFocused() && (ImGui.IsKeyDown(ImGuiKey.PageUp) || ImGui.IsKeyDown(ImGuiKey.UpArrow) || ImGui.IsKeyDown(ImGuiKey.Home)))
        {
            stickToBottom = nearBottomBeforeDraw;
        }

        if (scrollbarHeld)
        {
            stickToBottom = false;
            pinToBottomFramesRemaining = 0;
        }
        var mentionTerm = config.MentionHighlightText ? plugin.MentionTerms : string.Empty;

        var availableWidth = ImGui.GetContentRegionAvail().X;
        RevalidateHeightCache(availableWidth, ImGui.GetFontSize());

        var showingWhisper = !string.IsNullOrEmpty(activeWhisperTabTarget);
        var showingNoviceNetwork = !showingWhisper && noviceNetworkTabActive;
        var activeTab = showingWhisper || showingNoviceNetwork ? null : GetActiveFixedTab(config);

        var discord = showingWhisper ? config.DiscordModeWhispers : activeTab?.DiscordMode == true;
        var bubbles = discord && (showingWhisper ? config.WhisperMessengerStyle : activeTab?.MessengerStyle) == MessengerStyle.WhatsApp;
        var showMedia = config.ImageLinkPreviews
            && (showingWhisper ? !config.WhisperMediaHidden.Contains(activeWhisperTabTarget) : activeTab?.ShowMedia ?? true);
        var grouping = config.GroupConsecutiveMessages || discord;

        var hasNewEntries = false;
        var hasNewOwnMessageInView = false;

        var viewSeenBefore = lastSeenSequenceByView.GetValueOrDefault(viewKey, initialSeenSequence);
        var viewSeenMax = viewSeenBefore;

        bool MatchesActiveView(ChatLogEntry entry)
        {
            if (plugin.IsFilteredOut(entry))
            {
                return false;
            }

            if (showingWhisper)
            {
                return MatchesWhisperTarget(entry, activeWhisperTabTarget);
            }

            if (showingNoviceNetwork)
            {
                return IsNoviceNetworkMessage(entry.ChatType)
                    && (noviceNetworkClearCutoff is not { } nnClearCutoff || entry.Sequence > nnClearCutoff);
            }

            if (activeTab != null)
            {
                return activeTab.Matches(entry.ChatType)
                    && (!fixedTabClearCutoff.TryGetValue(activeTab.Id, out var clearCutoff) || entry.Sequence > clearCutoff);
            }

            return false;
        }

        if (!viewingHistory)
        {
            for (var i = liveEntries.Count - 1; i >= 0; i--)
            {
                var entry = liveEntries[i];
                if (entry.Sequence <= lastSeenSequence)
                {
                    break;
                }

                TrackUnreadForNewEntry(config, state, entry, showingWhisper, showingNoviceNetwork, activeTab?.Id);
            }
        }

        var canBackfill = !viewingHistory && !showingWhisper;
        PrepareBackfill(viewKey, canBackfill && !viewChanged, nearBottomBeforeDraw, MatchesActiveView);

        var maxLiveEntriesConsidered = MaxLiveEntriesConsidered + backfillExtraLive;
        var reachedOldestLive = true;
        viewMatchingLiveEntriesBuffer.Clear();
        for (var i = liveEntries.Count - 1; i >= 0; i--)
        {
            if (viewMatchingLiveEntriesBuffer.Count >= maxLiveEntriesConsidered)
            {
                reachedOldestLive = false;
                break;
            }

            var entry = liveEntries[i];
            if (MatchesActiveView(entry))
            {
                viewMatchingLiveEntriesBuffer.Add(entry);
            }
        }

        viewMatchingLiveEntriesBuffer.Reverse();
        if (reachedOldestLive && backfillOlder.Count > 0)
        {
            viewMatchingLiveEntriesBuffer.InsertRange(0, backfillOlder);
        }

        var heightLostFromViewShrink = 0f;
        var trackViewShrink = !viewChanged && whisperPreload == null && loadedHistoryEntries == null;
        if (trackViewShrink && previousViewEntrySequences.Count > 0)
        {
            var currentFirstSequence = viewMatchingLiveEntriesBuffer.Count > 0 ? viewMatchingLiveEntriesBuffer[0].Sequence : long.MaxValue;
            foreach (var droppedSequence in previousViewEntrySequences)
            {
                if (droppedSequence >= currentFirstSequence)
                {
                    break;
                }

                if (entryHeightCache.TryGetValue(droppedSequence, out var lostHeight))
                {
                    heightLostFromViewShrink += lostHeight;
                }
            }
        }

        previousViewEntrySequences.Clear();
        if (trackViewShrink)
        {
            for (var i = 0; i < viewMatchingLiveEntriesBuffer.Count; i++)
            {
                previousViewEntrySequences.Add(viewMatchingLiveEntriesBuffer[i].Sequence);
            }
        }

        IReadOnlyList<ChatLogEntry> entries = loadedHistoryEntries ?? viewMatchingLiveEntriesBuffer;

        var showTimestamps = activeTab?.ShowTimestamps ?? true;
        var bottomSeen = bottomSeenSequenceByView.GetValueOrDefault(viewKey, viewSeenBefore);
        var newBelowCount = 0;
        var dividerDrawn = false;
        DateTime? previousDate = null;

        var jumpButtonClicked = false;
        var jumpButtonMin = Vector2.Zero;
        var jumpButtonMax = Vector2.Zero;
        var jumpButtonLabel = string.Empty;
        var showJumpButton = showJumpButtonLastFrame || viewingHistory;
        if (showJumpButton)
        {
            jumpButtonLabel = viewingHistory
                ? Loc.T("ChatLog.HistoryBackToLive", loadedHistoryLabel ?? string.Empty)
                : newBelowCountLastFrame > 0
                    ? Loc.T("ChatLog.JumpToNewMessages", newBelowCountLastFrame)
                    : Loc.T("ChatLog.JumpToBottom");
            var labelSize = ImGui.CalcTextSize(jumpButtonLabel);
            var buttonSize = labelSize + new Vector2(24f, 10f);
            var windowPos = ImGui.GetWindowPos();
            var windowSize = ImGui.GetWindowSize();
            jumpButtonMin = new Vector2(windowPos.X + ((windowSize.X - buttonSize.X) / 2f), windowPos.Y + windowSize.Y - buttonSize.Y - 10f);
            jumpButtonMax = jumpButtonMin + buttonSize;

            var restore = ImGui.GetCursorPos();
            ImGui.SetCursorScreenPos(jumpButtonMin);
            jumpButtonClicked = ImGui.InvisibleButton("##jumpToBottom", buttonSize);
            ImGui.SetCursorPos(restore);
        }

        ChatLogEntry? lastShownEntry = null;

        bool PassesFilters(ChatLogEntry entry)
        {
            if (plugin.IsFilteredOut(entry))
            {
                return false;
            }

            return true;
        }

        void TrackEntry(ChatLogEntry entry)
        {
            currentViewEntries.Add(entry);

            if (!viewingHistory && entry.Sequence > bottomSeen)
            {
                newBelowCount++;
            }

            if (!viewingHistory && entry.Sequence > viewSeenMax)
            {
                viewSeenMax = entry.Sequence;
            }

            if (!viewingHistory && entry.Sequence > viewSeenBefore)
            {
                hasNewEntries = true;

                if (IsSelfAuthored(entry))
                {
                    hasNewOwnMessageInView = true;
                }
            }
        }

        void ProcessEntry(ChatLogEntry entry, ChatLogEntry runFirst, int repeatCount, bool trailingSpacing)
        {
            TrackEntry(entry);

            var markerDrawn = false;

            var date = entry.Timestamp.Date;
            if (config.ShowDateSeparators && (previousDate is { } previous ? previous != date : date != DateTime.Today))
            {
                DrawCenteredMarker(date.ToString(Loc.T("ChatLog.DateSeparatorFormat"), Loc.Culture), ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], availableWidth);
                markerDrawn = true;
            }

            previousDate = date;

            if (!dividerDrawn && newMessagesDividerSequence is { } dividerSeq && entry.Sequence > dividerSeq && entry.Sequence > 0 && !IsSelfAuthored(entry))
            {
                DrawCenteredMarker(Loc.T("ChatLog.NewMessagesDivider"), C4tTheme.Active(config)?.Second ?? new Vector4(1f, 0.4f, 0.4f, 1f), availableWidth);
                dividerDrawn = true;
                markerDrawn = true;
            }

            var continuation = grouping
                && !markerDrawn
                && lastShownEntry != null
                && MessageGrouping.Continues(lastShownEntry, runFirst);
            lastShownEntry = entry;
            var variant = MessageGrouping.Variant(continuation, trailingSpacing, repeatCount, discord, bubbles);

            if (pendingScrollSequence == entry.Sequence && !viewChanged)
            {
                ImGui.SetScrollHereY(0.3f);
                pendingScrollSequence = null;
                pinToBottomFramesRemaining = 0;
                stickToBottom = false;
            }

            if (pendingScrollBookmarkKey != null && !viewChanged && entry.BookmarkKey == pendingScrollBookmarkKey)
            {
                ImGui.SetScrollHereY(0.3f);
                pendingScrollBookmarkKey = null;
                pinToBottomFramesRemaining = 0;
                stickToBottom = false;
            }

            var hadCache = entryHeightCache.TryGetValue(entry.Sequence, out var cachedHeight)
                && entryVariantCache.TryGetValue(entry.Sequence, out var cachedVariant)
                && cachedVariant == variant;
            if (hadCache)
            {
                var beforeDummy = ImGui.GetCursorPos();
                ImGui.Dummy(new Vector2(availableWidth, MathF.Max(1f, cachedHeight - ImGui.GetStyle().ItemSpacing.Y)));

                if (!ImGui.IsItemVisible())
                {
                    return;
                }

                ImGui.SetCursorPos(beforeDummy);
            }

            var entryTop = ImGui.GetCursorPosY();
            if (bubbles)
            {
                DrawBubbleEntry(entry, config, mentionTerm, availableWidth, showingWhisper, showTimestamps, repeatCount, continuation, trailingSpacing, showMedia, discord, bubbleSizeCache);
            }
            else
            {
                if (hadCache && ModernStyle.Enabled)
                {
                    ModernStyle.DrawRowHover(entryTop, cachedHeight);
                }

                DrawLogEntry(entry, config, mentionTerm, availableWidth, showingWhisper, showTimestamps, repeatCount, continuation, trailingSpacing, discord);
                if (showMedia)
                {
                    DrawImagePreviews(entry, availableWidth, discord);
                }

                if (showMedia && config.VideoCards)
                {
                    DrawLinkCards(entry, availableWidth, discord);
                }
            }

            var newHeight = ImGui.GetCursorPosY() - entryTop;
            if (searchFlashKey != null && entry.BookmarkKey == searchFlashKey)
            {
                DrawSearchFlash(entryTop, newHeight);
            }

            if (!plugin.IsChatFontAvailable)
            {
                provisionalHeightSequences.Add(entry.Sequence);

                if (hadCache)
                {
                    ImGui.SetCursorPosY(entryTop + cachedHeight);
                    return;
                }
            }

            entryHeightCache[entry.Sequence] = newHeight;
            entryVariantCache[entry.Sequence] = variant;
        }

        visibleEntriesBuffer.Clear();
        if (whisperPreload != null)
        {
            foreach (var entry in MergeWhisperHistory(whisperPreload, entries))
            {
                if (PassesFilters(entry))
                {
                    visibleEntriesBuffer.Add(entry);
                }
            }
        }
        else
        {
            foreach (var entry in entries)
            {
                if (PassesFilters(entry))
                {
                    visibleEntriesBuffer.Add(entry);
                }
            }
        }

        var visibleCount = visibleEntriesBuffer.Count;
        var hiddenPrefixCount = 0;
        if (!viewChanged
            && loadedHistoryEntries == null
            && whisperPreload == null
            && lastFirstVisibleViewKey == viewKey
            && lastFirstVisibleSequence is { } previousFirst
            && visibleCount > 1
            && visibleEntriesBuffer[0].Sequence != previousFirst)
        {
            for (var k = 1; k < visibleCount; k++)
            {
                if (visibleEntriesBuffer[k].Sequence == previousFirst)
                {
                    hiddenPrefixCount = k;
                    break;
                }
            }
        }

        lastFirstVisibleSequence = visibleCount > 0 ? visibleEntriesBuffer[0].Sequence : null;
        lastFirstVisibleViewKey = viewKey;

        if (heightLostFromViewShrink > 0f)
        {
            ShiftLogFrame(-heightLostFromViewShrink);
        }

        var hidingPrefix = hiddenPrefixCount > 0;
        var hiddenStartY = ImGui.GetCursorPosY();
        if (hidingPrefix)
        {
            var clipAt = ImGui.GetCursorScreenPos();
            ImGui.PushClipRect(clipAt, clipAt, false);
        }

        for (var i = 0; i < visibleCount; i++)
        {
            if (hidingPrefix && i >= hiddenPrefixCount)
            {
                ImGui.PopClipRect();
                hidingPrefix = false;
                ShiftLogFrame(ImGui.GetCursorPosY() - hiddenStartY);
            }

            var last = i;
            if (config.CollapseRepeatedMessages)
            {
                while (last + 1 < visibleCount && MessageGrouping.IsRepeat(visibleEntriesBuffer[last], visibleEntriesBuffer[last + 1]))
                {
                    last++;
                }
            }

            for (var k = i; k < last; k++)
            {
                TrackEntry(visibleEntriesBuffer[k]);
            }

            var shown = visibleEntriesBuffer[last];

            if (pendingScrollSequence is { } wanted && !viewChanged)
            {
                for (var k = i; k <= last; k++)
                {
                    if (visibleEntriesBuffer[k].Sequence == wanted)
                    {
                        pendingScrollSequence = shown.Sequence;
                        break;
                    }
                }
            }

            var groupsWithNext = grouping
                && last + 1 < visibleCount
                && MessageGrouping.Continues(shown, visibleEntriesBuffer[last + 1]);
            ProcessEntry(shown, visibleEntriesBuffer[i], last - i + 1, !groupsWithNext);
            i = last;
        }

        if (hidingPrefix)
        {
            ImGui.PopClipRect();
            ShiftLogFrame(ImGui.GetCursorPosY() - hiddenStartY);
        }

        if (entryVariantCache.Count > 20000)
        {
            entryVariantCache.Clear();
        }

        if (viewChanged)
        {
            if (forceScrollToBottomOnNextViewChange || config.ScrollToBottomOnTabSwitch || viewsLeftAtBottom.Contains(viewKey) || !viewScrollPositions.TryGetValue(viewKey, out var savedScrollY))
            {
                forceScrollToBottomOnNextViewChange = false;
                ImGui.SetScrollHereY(1f);

                pinToBottomFramesRemaining = 5;
                stickToBottom = !viewingHistory;
            }
            else
            {
                ImGui.SetScrollY(savedScrollY);
                pinToBottomFramesRemaining = 0;
                stickToBottom = false;
            }
        }
        else if (pinToBottomFramesRemaining > 0)
        {
            pinToBottomFramesRemaining--;
            ImGui.SetScrollHereY(1f);
        }
        else if (heightLostFromViewShrink > 0f && !nearBottomBeforeDraw)
        {
        }
        else if (hasNewOwnMessageInView || (!viewingHistory && !scrollbarHeld && hasNewEntries && (nearBottomBeforeDraw || stickToBottom)))
        {
            ImGui.SetScrollHereY(1f);
            stickToBottom = !viewingHistory;
        }
        else if (!viewingHistory && stickToBottom && plugin.IsChatFontAvailable && ImGui.GetScrollMaxY() - ImGui.GetScrollY() > 2f)
        {
            ImGui.SetScrollY(ImGui.GetScrollMaxY());
        }

        if (!viewingHistory && liveEntries.Count > 0)
        {
            lastSeenSequence = liveEntries[^1].Sequence;
        }

        if (!viewingHistory)
        {
            lastSeenSequenceByView[viewKey] = viewSeenMax;
        }

        if (dividerCheckPending)
        {
            dividerCheckPending = false;
            if (!dividerDrawn)
            {
                newMessagesDividerSequence = null;
            }
        }

        var distanceFromBottom = ImGui.GetScrollMaxY() - ImGui.GetScrollY();
        if (viewingHistory || nearBottomBeforeDraw)
        {
            bottomSeenSequenceByView[viewKey] = viewSeenMax;
            newBelowCount = 0;
        }

        if (canBackfill
            && !viewChanged
            && !stickToBottom
            && !scrollbarHeld
            && !ImGui.IsMouseDown(ImGuiMouseButton.Left)
            && visibleCount > 0
            && ImGui.GetScrollMaxY() > 0f
            && ImGui.GetScrollY() < ImGui.GetWindowHeight() * 0.6f)
        {
            RequestBackfill(viewKey, reachedOldestLive, visibleEntriesBuffer[0].Timestamp);
        }

        if (canBackfill)
        {
            DrawBackfillHint();
        }

        if (jumpButtonClicked && viewingHistory)
        {
            ReturnToLive();
        }
        else if (jumpButtonClicked)
        {
            ImGui.SetScrollY(ImGui.GetScrollMaxY());
            pinToBottomFramesRemaining = 3;
            stickToBottom = true;
        }

        if (showJumpButton)
        {
            DrawJumpButton(jumpButtonMin, jumpButtonMax, jumpButtonLabel, config);
        }

        showJumpButtonLastFrame = !jumpButtonClicked && distanceFromBottom > ImGui.GetTextLineHeightWithSpacing() * 4f;
        newBelowCountLastFrame = newBelowCount;
    }

    private static void DrawJumpButton(Vector2 min, Vector2 max, string label, Configuration config)
    {
        var accent = C4tTheme.Active(config)?.Accent ?? ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive];
        var hovered = ImGui.IsMouseHoveringRect(min, max);
        var drawList = ImGui.GetWindowDrawList();
        drawList.PushClipRect(ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize(), false);
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(accent.X, accent.Y, accent.Z, hovered ? 1f : 0.85f)), (max.Y - min.Y) / 2f);
        var textSize = ImGui.CalcTextSize(label);
        drawList.AddText(min + ((max - min - textSize) / 2f), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), label);
        drawList.PopClipRect();

        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
    }

    internal bool OpenBookmark(ChatBookmark bookmark)
    {
        var date = bookmark.Timestamp.ToString("yyyy-MM-dd");
        var dayEntries = plugin.ChatLog.LoadHistoryFile(date);
        var key = bookmark.Key;
        if (!dayEntries.Exists(e => e.BookmarkKey == key))
        {
            return false;
        }

        foreach (var dayEntry in dayEntries)
        {
            dayEntry.Sequence = nextPreloadSequence--;
        }

        loadedHistoryEntries = dayEntries;
        loadedHistoryLabel = date;
        pendingScrollBookmarkKey = key;
        IsOpen = true;
        return true;
    }

    internal static Vector4? RelationNameColor(int relation, ChatLogEntry entry, string displayName, Configuration config)
    {
        if (relation == 0 || (entry.ChatType == XivChatType.TellIncoming && config.WhisperColours.ContainsKey(displayName)))
        {
            return null;
        }

        return RelationColor(relation, config);
    }

    private static Vector4 RelationColor(int relation, Configuration config) => relation switch
    {
        Plugin.RelationFavorite => config.FavoriteNameColor,
        Plugin.RelationFriend => config.FriendNameColor,
        _ => config.FcMemberNameColor,
    };

    internal static float DrawRelationIcon(int relation, Configuration config)
    {
        var icon = relation switch
        {
            Plugin.RelationFavorite => FontAwesomeIcon.Heart,
            Plugin.RelationFriend => FontAwesomeIcon.UserFriends,
            _ => FontAwesomeIcon.ShieldAlt,
        };
        var text = icon.ToIconString();
        var lineHeight = ImGui.GetTextLineHeight();
        var iconSize = MathF.Round(lineHeight * 0.65f);

        Vector2 measured;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            measured = ImGui.CalcTextSize(text) * (iconSize / ImGui.GetFontSize());
        }

        var pos = ImGui.GetCursorScreenPos();
        var boxSize = new Vector2(measured.X, lineHeight);
        ImGui.Dummy(boxSize);
        var hovered = ImGui.IsItemHovered();
        ImGui.GetWindowDrawList().AddText(
            UiBuilder.IconFont,
            iconSize,
            new Vector2(pos.X, pos.Y + ((lineHeight - measured.Y) / 2f)),
            ImGui.GetColorU32(RelationColor(relation, config)),
            text);

        if (hovered)
        {
            ImGui.SetTooltip(Loc.T(relation switch
            {
                Plugin.RelationFavorite => "Relation.Favorite",
                Plugin.RelationFriend => "Relation.Friend",
                _ => "Relation.FcMember",
            }));
        }

        ImGui.SameLine(0, 4f);
        return boxSize.X + 4f;
    }

    private const float DiscordAvatarGap = 10f;

    private void DrawImagePreviews(ChatLogEntry entry, float availableWidth, bool discord)
    {
        var urls = plugin.ImagePreviews.ImageUrls(entry);
        if (urls.Length == 0)
        {
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var indent = discord && !suppressDiscordAvatar ? DiscordAvatarSize() + (DiscordAvatarGap * scale) : 0f;
        var maxSize = new Vector2(MathF.Min(260f * scale, availableWidth - indent), 170f * scale);
        foreach (var url in urls)
        {
            var wrap = plugin.ImagePreviews.Get(url, out var state);
            if (indent > 0f)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
            }

            if (wrap == null)
            {
                if (state == Services.ImagePreviewService.PreviewState.Loading)
                {
                    ImGui.TextDisabled(Loc.T("ImagePreview.Loading"));
                }

                continue;
            }

            var fit = MathF.Min(1f, MathF.Min(maxSize.X / wrap.Width, maxSize.Y / wrap.Height));
            var size = new Vector2(wrap.Width, wrap.Height) * fit;
            var min = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##img" + entry.Sequence + url.GetHashCode(), size);
            ImGui.GetWindowDrawList().AddImageRounded(wrap.Handle, min, min + size, Vector2.Zero, Vector2.One, ImGui.GetColorU32(Vector4.One), 6f * scale);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(Loc.T("ImagePreview.ClickToEnlarge"));
            }

            if (ImGui.IsItemClicked())
            {
                plugin.OpenImagePreview(url);
            }
        }
    }

    private static readonly Vector4 YouTubeColor = new(1f, 0.2f, 0.25f, 1f);
    private static readonly Vector4 TwitchColor = new(0.62f, 0.4f, 1f, 1f);
    private static readonly Vector4 SpotifyColor = new(0.11f, 0.84f, 0.38f, 1f);

    private void DrawLinkCards(ChatLogEntry entry, float availableWidth, bool discord)
    {
        var urls = plugin.LinkCards.CardUrls(entry);
        if (urls.Length == 0)
        {
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var indent = discord && !suppressDiscordAvatar ? DiscordAvatarSize() + (DiscordAvatarGap * scale) : 0f;
        var width = MathF.Min(380f * scale, availableWidth - indent);
        if (width < 140f * scale)
        {
            return;
        }

        var style = ImGui.GetStyle();
        var lineHeight = ImGui.GetTextLineHeight();
        var pad = 8f * scale;
        var height = MathF.Max(72f * scale, (lineHeight * 3f) + (pad * 2f) + (4f * scale));
        foreach (var url in urls)
        {
            var card = plugin.LinkCards.Get(url, out var loading);
            if (indent > 0f)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
            }

            if (card == null)
            {
                if (loading)
                {
                    ImGui.TextDisabled(Loc.T("LinkCard.Loading"));
                }

                continue;
            }

            var brand = card.Provider switch
            {
                Services.LinkCardService.Provider.YouTube => YouTubeColor,
                Services.LinkCardService.Provider.Spotify => SpotifyColor,
                _ => TwitchColor,
            };
            var min = ImGui.GetCursorScreenPos();
            var max = min + new Vector2(width, height);
            ImGui.InvisibleButton("##card" + entry.Sequence + url.GetHashCode(), new Vector2(width, height));
            var hovered = ImGui.IsItemHovered();
            var clicked = ImGui.IsItemClicked();
            var drawList = ImGui.GetWindowDrawList();
            var rounding = 8f * scale;
            var bg = style.Colors[(int)ImGuiCol.FrameBg];
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(bg with { W = MathF.Max(bg.W, 0.55f) }), rounding);
            drawList.AddRectFilled(min, new Vector2(min.X + (3f * scale), max.Y), ImGui.GetColorU32(brand), rounding, ImDrawFlags.RoundCornersLeft);
            if (hovered)
            {
                drawList.AddRect(min, max, ImGui.GetColorU32(brand with { W = 0.75f }), rounding, ImDrawFlags.None, 1.5f * scale);
            }

            var thumbH = height - (pad * 2f);
            var thumbW = thumbH * 16f / 9f;
            var thumbMin = new Vector2(min.X + pad + (3f * scale), min.Y + pad);
            var wrap = card.ThumbnailUrl != null ? plugin.ImagePreviews.Get(card.ThumbnailUrl, out _) : null;
            if (wrap != null && wrap.Height > 0)
            {
                var imageAspect = wrap.Width / (float)wrap.Height;
                if (MathF.Abs(imageAspect - 1f) < 0.15f)
                {
                    thumbW = thumbH;
                }

                var boxAspect = thumbW / thumbH;
                var uv0 = Vector2.Zero;
                var uv1 = Vector2.One;
                if (imageAspect > boxAspect)
                {
                    var keep = boxAspect / imageAspect;
                    uv0.X = (1f - keep) / 2f;
                    uv1.X = 1f - uv0.X;
                }
                else if (imageAspect < boxAspect)
                {
                    var keep = imageAspect / boxAspect;
                    uv0.Y = (1f - keep) / 2f;
                    uv1.Y = 1f - uv0.Y;
                }

                var thumbMax = thumbMin + new Vector2(thumbW, thumbH);
                drawList.AddImageRounded(wrap.Handle, thumbMin, thumbMax, uv0, uv1, ImGui.GetColorU32(Vector4.One), 6f * scale);
                if (card.Provider != Services.LinkCardService.Provider.Twitch)
                {
                    var center = (thumbMin + thumbMax) / 2f;
                    var radius = 11f * scale;
                    var circle = card.Provider == Services.LinkCardService.Provider.Spotify
                        ? SpotifyColor with { W = hovered ? 1f : 0.85f }
                        : new Vector4(0f, 0f, 0f, hovered ? 0.8f : 0.6f);
                    drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(circle));
                    var tri = radius * 0.45f;
                    drawList.AddTriangleFilled(
                        center + new Vector2(-tri * 0.7f, -tri),
                        center + new Vector2(-tri * 0.7f, tri),
                        center + new Vector2(tri, 0f),
                        ImGui.GetColorU32(Vector4.One));
                }
            }
            else
            {
                drawList.AddRectFilled(thumbMin, thumbMin + new Vector2(thumbW, thumbH), ImGui.GetColorU32(brand with { W = 0.18f }), 6f * scale);
            }

            var textX = thumbMin.X + thumbW + (10f * scale);
            var textWidth = max.X - pad - textX;
            var provider = card.Provider.ToString();
            var header = string.IsNullOrEmpty(card.Author) ? provider : provider + " \u00b7 " + card.Author;
            var y = min.Y + pad;
            drawList.AddText(new Vector2(textX, y), ImGui.GetColorU32(brand), FitText(header, textWidth));
            y += lineHeight + (3f * scale);
            foreach (var line in WrapTwoLines(card.Title, textWidth))
            {
                drawList.AddText(new Vector2(textX, y), ImGui.GetColorU32(ImGuiCol.Text), line);
                y += lineHeight;
            }

            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                var hint = card.AppUri != null && SpotifyInstalled() ? Loc.T("LinkCard.OpenSpotify") : Loc.T("LinkCard.Open");
                ImGui.SetTooltip(card.Title + "\n" + hint);
            }

            if (clicked)
            {
                if (card.AppUri != null && SpotifyInstalled())
                {
                    OpenUrl(card.AppUri, plugin);
                }
                else
                {
                    plugin.RequestOpenUrl(url);
                }
            }
        }
    }

    private bool DrawMediaCheckbox(string id, ref bool value)
    {
        var globalOn = plugin.Configuration.ImageLinkPreviews;
        bool changed;
        using (ImRaii.Disabled(!globalOn))
        {
            changed = ImGui.Checkbox(Loc.T("Tabs.ShowMedia") + id, ref value);
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T(globalOn ? "Tabs.ShowMediaTooltip" : "Tabs.ShowMediaDisabled"));
        }

        return changed;
    }

    private static bool? spotifyInstalled;

    private static bool SpotifyInstalled()
    {
        if (spotifyInstalled is { } known)
        {
            return known;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"spotify\shell\open\command");
            spotifyInstalled = key != null;
        }
        catch (Exception)
        {
            spotifyInstalled = false;
        }

        return spotifyInstalled.Value;
    }

    private static string FitText(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
        {
            return text;
        }

        var end = text.Length;
        while (end > 1 && ImGui.CalcTextSize(text[..end] + "\u2026").X > width)
        {
            end--;
        }

        return text[..end].TrimEnd() + "\u2026";
    }

    private static List<string> WrapTwoLines(string text, float width)
    {
        var lines = new List<string>(2);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;
        var index = 0;
        while (index < words.Length)
        {
            var candidate = current.Length == 0 ? words[index] : current + " " + words[index];
            if (ImGui.CalcTextSize(candidate).X <= width || current.Length == 0)
            {
                current = candidate;
                index++;
                continue;
            }

            lines.Add(FitText(current, width));
            current = string.Empty;
            if (lines.Count == 1)
            {
                continue;
            }

            break;
        }

        if (lines.Count < 2 && current.Length > 0)
        {
            lines.Add(FitText(index < words.Length ? current + "\u2026" : current, width));
        }
        else if (lines.Count == 2 && index < words.Length)
        {
            lines[1] = FitText(lines[1] + " " + string.Join(' ', words[index..]), width);
        }

        return lines;
    }

    private static float DiscordAvatarSize() => MathF.Round((ImGui.GetTextLineHeight() * 2f) + ImGui.GetStyle().ItemSpacing.Y);

    private void DrawDiscordEntryBody(
        ChatLogEntry entry,
        Configuration config,
        string mentionTerm,
        float availableWidth,
        bool showTimestamp,
        int repeatCount,
        bool continuation,
        Vector4 channelColor,
        bool allowRpFormatting,
        out Vector4 senderColor,
        out bool nameHovered,
        out string whisperTarget,
        out Vector2 nameRectMin,
        out Vector2 nameRectMax)
    {
        nameHovered = false;
        whisperTarget = string.Empty;
        nameRectMin = Vector2.Zero;
        nameRectMax = Vector2.Zero;

        var isOutgoingTell = entry.ChatType == XivChatType.TellOutgoing;
        var self = IsSelfAuthored(entry);
        var hasSender = !string.IsNullOrEmpty(entry.Sender);
        var displayName = entry.SenderWorld != null ? $"{entry.Sender}@{entry.SenderWorld}" : entry.Sender;
        var relation = hasSender && !isOutgoingTell ? plugin.GetRelation(entry) : 0;

        senderColor = isOutgoingTell
            ? config.SendAccentColor
            : logSearchFilter.Length > 0 && entry.Sender.Contains(logSearchFilter, StringComparison.OrdinalIgnoreCase)
                ? SearchHighlightColor
                : RelationNameColor(relation, entry, displayName, config)
                    ?? (entry.ChatType == XivChatType.TellIncoming
                        ? ChannelDisplay.WhisperColor(displayName, config)
                        : channelColor);

        var nickname = hasSender && !isOutgoingTell ? plugin.GetNickname(entry) : null;
        var authorName = isOutgoingTell
            ? plugin.OwnCharacterName
            : hasSender
                ? nickname ?? entry.Sender
                : ChannelDisplay.CategoryOf(entry.ChatType) is { } category
                    ? ChannelDisplay.CategoryName(category)
                    : ChannelDisplay.DisplayTag(entry.ChatType).Trim();

        var avatarSize = suppressDiscordAvatar ? 0f : DiscordAvatarSize();
        var gutter = suppressDiscordAvatar ? 0f : avatarSize + (DiscordAvatarGap * ImGuiHelpers.GlobalScale);
        var rowStart = ImGui.GetCursorScreenPos();

        if (!continuation && !suppressDiscordAvatar)
        {
            DrawDiscordAvatar(entry, config, rowStart, avatarSize, self, hasSender, senderColor, authorName);
        }

        ImGui.Indent(gutter);
        var initialWidthUsed = 0f;

        if (!continuation)
        {
            if (relation != 0 && config.ShowRelationIcons)
            {
                DrawRelationIcon(relation, config);
            }

            ImGui.TextColored(senderColor, authorName);
            if (!self && entry.IsRealPlayer && hasSender)
            {
                nameHovered = ImGui.IsItemHovered();
                var nameClicked = ImGui.IsItemClicked();
                nameRectMin = ImGui.GetItemRectMin();
                nameRectMax = ImGui.GetItemRectMax();
                whisperTarget = displayName;

                if (nameHovered && nameClicked && ImGui.GetIO().KeyCtrl)
                {
                    OpenWhisperTabWithHistory(whisperTarget);
                }
                else if (nameHovered && nameClicked && config.PlayerCardOnClick)
                {
                    playerCard.Open(entry);
                }
            }

            if (!isOutgoingTell && plugin.ShowWorldFor(entry) && nickname == null)
            {
                ImGui.SameLine(0, 2f);
                ImGui.TextDisabled("@" + entry.SenderWorld);
            }

            ImGui.SameLine(0, 8f * ImGuiHelpers.GlobalScale);
            DrawChannelBadge(ChannelDisplay.DisplayTag(entry.ChatType).Trim().Trim('[', ']'), channelColor);

            if (showTimestamp)
            {
                ImGui.SameLine(0, 8f * ImGuiHelpers.GlobalScale);
                ImGui.TextDisabled(DiscordTimeLabel(entry.Timestamp));
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(entry.Timestamp.ToString(Loc.T("ChatLog.TimestampTooltipFormat"), Loc.Culture));
                }
            }

            if (repeatCount > 1)
            {
                ImGui.SameLine(0, 8f * ImGuiHelpers.GlobalScale);
                ImGui.TextDisabled("\u00d7" + repeatCount);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Loc.T("ChatLog.RepeatedTooltip", repeatCount));
                }
            }
        }
        else if (repeatCount > 1)
        {
            var badge = "\u00d7" + repeatCount + " ";
            ImGui.TextDisabled(badge);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("ChatLog.RepeatedTooltip", repeatCount));
            }

            ImGui.SameLine(0, 0);
            initialWidthUsed = ImGui.CalcTextSize(badge).X;
        }

        ColoredTextRenderer.DrawForEntry(
            entry,
            channelColor,
            config.EmoteTextColor,
            config.OocTextColor,
            config.MentionColor,
            LinkColor,
            MathF.Max(60f, availableWidth - gutter),
            mentionTerm,
            initialWidthUsed,
            logSearchFilter,
            SearchHighlightColor,
            target =>
            {
                if (target.Url != null)
                {
                    plugin.RequestOpenUrl(target.Url);
                }
                else if (target.Payload != null && entry.Payloads != null)
                {
                    plugin.HandleChatLinkClicked(target.Payload, entry.Payloads);
                }
            },
            target =>
            {
                if (target.Payload != null)
                {
                    plugin.OnChatLinkHovered(target.Payload);
                }
            },
            allowRpFormatting: allowRpFormatting);

        ImGui.Unindent(gutter);

        if (!continuation)
        {
            var used = ImGui.GetCursorScreenPos().Y - rowStart.Y;
            if (used < avatarSize)
            {
                ImGui.Dummy(new Vector2(1f, avatarSize - used));
            }
        }
    }

    private void DrawDiscordAvatar(ChatLogEntry entry, Configuration config, Vector2 pos, float size, bool self, bool hasSender, Vector4 color, string authorName)
    {
        var drawList = ImGui.GetWindowDrawList();
        var max = pos + new Vector2(size, size);
        var center = pos + new Vector2(size / 2f, size / 2f);
        var isPlayer = self || (hasSender && entry.IsRealPlayer);

        ImTextureID? texture = null;
        var uv0 = Vector2.Zero;
        var uv1 = Vector2.One;
        if (isPlayer)
        {
            var name = self ? plugin.OwnCharacterName : entry.Sender;
            var world = self ? plugin.OwnHomeWorld : plugin.ResolveWorld(entry);
            var key = world != null ? name + "@" + world : name;
            config.CustomAvatars.TryGetValue(key, out var customFile);
            texture = plugin.Avatars.Get(key, customFile, config.LodestoneAvatars, name, world, out _);
            (uv0, uv1) = plugin.AvatarUv(key, customFile);
        }

        if (texture is { } handle)
        {
            drawList.AddImageRounded(handle, pos, max, uv0, uv1, ImGui.GetColorU32(Vector4.One), size / 2f);
        }
        else
        {
            drawList.AddCircleFilled(center, size / 2f, ImGui.GetColorU32(new Vector4(color.X, color.Y, color.Z, 0.28f)));
            if (isPlayer)
            {
                var initial = authorName.Length > 0 ? authorName[..1].ToUpperInvariant() : "?";
                var textSize = ImGui.CalcTextSize(initial);
                drawList.AddText(center - (textSize / 2f), ImGui.GetColorU32(color), initial);
            }
            else
            {
                var icon = FontAwesomeIcon.InfoCircle.ToIconString();
                var iconSize = size * 0.5f;
                Vector2 measured;
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    measured = ImGui.CalcTextSize(icon) * (iconSize / ImGui.GetFontSize());
                }

                drawList.AddText(UiBuilder.IconFont, iconSize, center - (measured / 2f), ImGui.GetColorU32(color), icon);
            }
        }

        if (isPlayer && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max))
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (self)
            {
                ImGui.SetTooltip(Loc.T("Settings.OwnAvatarClickHint"));
            }

            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (self)
                {
                    plugin.OpenSettingsPage(SettingsPage.General);
                }
                else
                {
                    playerCard.Open(entry);
                }
            }
        }
    }

    private static void DrawChannelBadge(string text, Vector4 color)
    {
        if (text.Length == 0)
        {
            return;
        }

        var padding = new Vector2(5f, 1f) * ImGuiHelpers.GlobalScale;
        var textSize = ImGui.CalcTextSize(text);
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(textSize.X + (padding.X * 2f), textSize.Y));
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(
            new Vector2(pos.X, pos.Y - padding.Y),
            new Vector2(pos.X + textSize.X + (padding.X * 2f), pos.Y + textSize.Y + padding.Y),
            ImGui.GetColorU32(new Vector4(color.X, color.Y, color.Z, 0.18f)),
            4f * ImGuiHelpers.GlobalScale);
        drawList.AddText(new Vector2(pos.X + padding.X, pos.Y), ImGui.GetColorU32(color), text);
    }

    private static string DiscordTimeLabel(DateTime timestamp)
    {
        var date = timestamp.Date;
        if (date == DateTime.Today)
        {
            return timestamp.ToString("HH:mm");
        }

        return date == DateTime.Today.AddDays(-1)
            ? Loc.T("ChatLog.YesterdayAt", timestamp.ToString("HH:mm"))
            : timestamp.ToString(Loc.T("ChatLog.DiscordDateFormat"), Loc.Culture);
    }

    private void DrawPlayerMenuItems(ChatLogEntry entry, Configuration config)
    {
        if (MenuItem(Loc.T("ChatLog.InvitePartyAction"), config, icon: FontAwesomeIcon.UserPlus))
        {
            plugin.InviteToParty(entry.Sender, entry.SenderWorld, entry.ContentId);
        }

        if (MenuItem(Loc.T("ChatLog.TargetAction"), config, icon: FontAwesomeIcon.Crosshairs))
        {
            plugin.TargetPlayer(entry.Sender, entry.SenderWorld);
        }

        if (MenuItem(Loc.T("ChatLog.AdventurerPlateAction"), config, icon: FontAwesomeIcon.AddressCard))
        {
            plugin.OpenAdventurerPlate(entry.Sender, entry.SenderWorld, entry.ContentId);
        }

        if (config.EstateTeleportContextMenuEnabled && plugin.IsFriend(entry.Sender, entry.SenderWorld)
            && MenuItem(Loc.T("ChatLog.EstateTeleportAction"), config, icon: FontAwesomeIcon.Home))
        {
            plugin.TriggerEstateTeleport(entry.Sender, entry.SenderWorld);
        }

        if (MenuItem(Loc.T("ChatLog.InviteNoviceNetworkAction"), config, icon: FontAwesomeIcon.Seedling))
        {
            plugin.InviteToNoviceNetwork(entry.Sender, entry.SenderWorld);
        }

        ImGui.Separator();

        if (MenuItem(Loc.T(plugin.IsFavorite(entry) ? "ChatLog.RemoveFavorite" : "ChatLog.AddFavorite"), plugin.Configuration, icon: FontAwesomeIcon.Heart))
        {
            plugin.ToggleFavorite(entry);
        }

        if (MenuItem(Loc.T(plugin.GetPlayerNote(entry) != null ? "ChatLog.EditNoteAction" : "ChatLog.AddNoteAction"), plugin.Configuration, icon: FontAwesomeIcon.StickyNote))
        {
            noteEditorKey = entry.SenderKey;
            noteEditorText = plugin.GetPlayerNote(entry) ?? string.Empty;
            openNoteEditor = true;
        }
    }

    private void DrawBlockMenuItems(ChatLogEntry entry)
    {
        if (MenuItem(Loc.T("ChatLog.HideInChatAction"), plugin.Configuration, icon: FontAwesomeIcon.EyeSlash))
        {
            plugin.HidePlayer(entry);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ChatLog.HideInChatTooltip"));
        }

        if (MenuItem(Loc.T("ChatLog.AddToBlacklistAction"), plugin.Configuration, icon: FontAwesomeIcon.Ban))
        {
            plugin.AddToBlacklist(entry.Sender, entry.SenderWorld);
        }

        using (ImRaii.Disabled(entry.AccountId == 0))
        {
            if (MenuItem(Loc.T("ChatLog.AddToMuteListAction"), plugin.Configuration, icon: FontAwesomeIcon.VolumeMute))
            {
                plugin.AddToMuteList(entry.Sender, entry.SenderWorld, entry.ContentId, entry.AccountId);
            }
        }

        if (entry.AccountId == 0 && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ChatLog.AddToMuteListUnavailable"));
        }
    }

    private void DrawMessageMenuItems(ChatLogEntry entry, bool includeReply)
    {
        if (includeReply && Plugin.CanReplyIn(entry.ChatType) && MenuItem(Loc.T("ChatLog.ReplyAction"), plugin.Configuration, icon: FontAwesomeIcon.Reply))
        {
            plugin.ReplyTo(entry);
        }

        if (MenuItem(Loc.T("ChatLog.CopyMessage"), plugin.Configuration, icon: FontAwesomeIcon.Copy))
        {
            ImGui.SetClipboardText($"{entry.Sender}: {entry.Text}");
        }

        if (MenuItem(Loc.T(plugin.IsBookmarked(entry) ? "ChatLog.RemoveBookmark" : "ChatLog.AddBookmark"), plugin.Configuration, icon: FontAwesomeIcon.Bookmark))
        {
            plugin.ToggleBookmark(entry);
        }

        if (MenuItem(Loc.T("ChatLog.ShowBookmarks"), plugin.Configuration, icon: FontAwesomeIcon.Bookmark))
        {
            plugin.ToggleBookmarksWindow();
        }

        DrawItemLinkMenus(entry);
    }

    private void DrawItemLinkMenus(ChatLogEntry entry)
    {
        if (entry.Payloads == null)
        {
            return;
        }

        var shown = 0;
        var seen = new HashSet<uint>();
        for (var i = 0; i < entry.Payloads.Count && shown < 3; i++)
        {
            if (entry.Payloads[i] is not Dalamud.Game.Text.SeStringHandling.Payloads.ItemPayload item || !seen.Add(item.ItemId))
            {
                continue;
            }

            var name = ItemLinkName(entry.Payloads, i, item);
            shown++;
            var flat = plugin.Configuration.FlatContextMenu;
            if (shown == 1 && !flat)
            {
                ImGui.Separator();
            }

            if (flat)
            {
                DrawMenuSectionHeader(Loc.T("ChatLog.ItemMenu", SafeLabel(name)), FontAwesomeIcon.Box, plugin.Configuration);
                using var itemId = ImRaii.PushId("itemActions" + i);
                DrawItemActions(entry, item, name);
                continue;
            }

            using var itemMenu = AccentMenu(Loc.T("ChatLog.ItemMenu", SafeLabel(name)) + "##item" + i, plugin.Configuration, icon: FontAwesomeIcon.Box);
            if (itemMenu.Success)
            {
                DrawItemActions(entry, item, name);
            }
        }
    }

    private void DrawItemActions(ChatLogEntry entry, Dalamud.Game.Text.SeStringHandling.Payloads.ItemPayload item, string name)
    {
        if (MenuItem(Loc.T("ChatLog.ItemRelink"), plugin.Configuration, icon: FontAwesomeIcon.Link))
        {
            var state = plugin.GetCharacterState();
            InsertMarkerAtCursor(state, MessageMarkerEncoder.BuildItemMarker(name, item.ItemId, item.Kind) + " ");
            pendingFocusInput = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ChatLog.ItemRelinkTooltip"));
        }

        ImGui.Separator();

        if (MenuItem(Loc.T("ChatLog.ItemFind"), plugin.Configuration, icon: FontAwesomeIcon.Search))
        {
            plugin.HandleChatLinkClicked(item, entry.Payloads!);
        }

        if (MenuItem(Loc.T("ChatLog.ItemUniversalis"), plugin.Configuration, icon: FontAwesomeIcon.ChartLine))
        {
            OpenUrl("https://universalis.app/market/" + item.ItemId, plugin);
        }

        if (MenuItem(Loc.T("ChatLog.ItemGarland"), plugin.Configuration, icon: FontAwesomeIcon.Book))
        {
            OpenUrl("https://www.garlandtools.org/db/#item/" + item.ItemId, plugin);
        }

        if (MenuItem(Loc.T("ChatLog.ItemCopyName"), plugin.Configuration, icon: FontAwesomeIcon.Clipboard))
        {
            ImGui.SetClipboardText(name);
        }
    }

    private static string ItemLinkName(List<Dalamud.Game.Text.SeStringHandling.Payload> payloads, int index, Dalamud.Game.Text.SeStringHandling.Payloads.ItemPayload item)
    {
        if (!string.IsNullOrWhiteSpace(item.DisplayName))
        {
            return CleanItemName(item.DisplayName);
        }

        var builder = new StringBuilder();
        for (var j = index + 1; j < payloads.Count; j++)
        {
            if (payloads[j] is Dalamud.Game.Text.SeStringHandling.Payloads.RawPayload raw && raw.Equals(Dalamud.Game.Text.SeStringHandling.Payloads.RawPayload.LinkTerminator))
            {
                break;
            }

            if (payloads[j] is Dalamud.Game.Text.SeStringHandling.Payloads.TextPayload text)
            {
                builder.Append(text.Text);
            }
        }

        var name = CleanItemName(builder.ToString());
        return name.Length > 0 ? name : "#" + item.ItemId;
    }

    private static string CleanItemName(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is < '\uE000' or > '\uF8FF')
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Trim();
    }

    private void QuoteMessage(ChatLogEntry entry)
    {
        var name = string.IsNullOrEmpty(entry.Sender) ? string.Empty : FirstName(entry.Sender) + ": ";
        InsertTextAtCursor($"\u00bb {name}\"{PreviewLine(entry.Text, 60)}\" ");
    }

    private void ReturnToLive()
    {
        loadedHistoryEntries = null;
        loadedHistoryLabel = null;
        forceScrollToBottomOnNextViewChange = true;
    }

    internal void JumpToEntry(ChatLogEntry entry)
    {
        var config = plugin.Configuration;
        var state = plugin.GetCharacterState();
        loadedHistoryEntries = null;
        loadedHistoryLabel = null;
        IsOpen = true;

        if (entry.ChatType is XivChatType.TellIncoming or XivChatType.TellOutgoing)
        {
            OpenWhisperTabWithHistory(entry.SenderKey);
        }
        else
        {
            var tab = config.ChatTabs.Find(t => !plugin.IsTabInSecondaryWindow(t.Id) && t.Matches(entry.ChatType));
            if (tab == null)
            {
                return;
            }

            if (!string.IsNullOrEmpty(activeWhisperTabTarget) || noviceNetworkTabActive || activeTabId != tab.Id)
            {
                SwitchToFixedTab(config, state, tab);
            }
        }

        pendingScrollSequence = entry.Sequence;
        pendingScrollFramesLeft = 30;
    }

    private void DrawAwaySummary(Configuration config)
    {
        if (plugin.Away.Summary is not { } summary)
        {
            return;
        }

        var whispers = 0;
        var mentions = 0;
        foreach (var entry in summary.Entries)
        {
            if (entry.NotifyKind == 1)
            {
                whispers++;
            }
            else
            {
                mentions++;
            }
        }

        var accent = C4tTheme.Active(config)?.Second ?? new Vector4(1f, 0.8f, 0.3f, 1f);
        var minutes = Math.Max(1, (int)Math.Round((summary.End - summary.Start).TotalMinutes));

        using var id = ImRaii.PushId("awaySummary");
        if (ImGuiComponents.IconButton(awaySummaryExpanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown))
        {
            awaySummaryExpanded = !awaySummaryExpanded;
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(accent, Loc.T("Away.Summary", minutes, whispers, mentions));
        if (ImGui.IsItemClicked())
        {
            awaySummaryExpanded = !awaySummaryExpanded;
        }

        ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight()));
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
        {
            plugin.Away.Dismiss();
            awaySummaryExpanded = false;
            return;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Away.Dismiss"));
        }

        if (!awaySummaryExpanded)
        {
            return;
        }

        var listHeight = MathF.Min(summary.Entries.Count, 8) * ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y * 2f;
        using var child = ImRaii.Child("##awayList", new Vector2(-1, listHeight), true);
        if (!child.Success)
        {
            return;
        }

        var seenWhisperSenders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = summary.Entries.Count - 1; i >= 0; i--)
        {
            var entry = summary.Entries[i];
            string label;
            if (entry.NotifyKind == 1)
            {
                if (!seenWhisperSenders.Add(entry.SenderKey))
                {
                    continue;
                }

                var count = summary.Entries.FindAll(e => e.NotifyKind == 1 && string.Equals(e.SenderKey, entry.SenderKey, StringComparison.OrdinalIgnoreCase)).Count;
                label = Loc.T("Away.WhisperLine", entry.Timestamp.ToString("HH:mm"), FirstName(entry.Sender), count, PreviewLine(entry.Text, 50));
            }
            else
            {
                label = Loc.T("Away.MentionLine", entry.Timestamp.ToString("HH:mm"), ChannelDisplay.DisplayTag(entry.ChatType), FirstName(entry.Sender), PreviewLine(entry.Text, 50));
            }

            if (ImGui.Selectable(SafeLabel(label) + "##away" + i))
            {
                JumpToEntry(entry);
            }
        }
    }

    internal static void AddMessageGap(Configuration config)
    {
        if (config.MessageSpacing < 0f)
        {
            ImGui.Spacing();
        }
        else if (config.MessageSpacing > 0f)
        {
            ImGui.Dummy(new Vector2(0f, config.MessageSpacing));
        }
    }

    private void DrawPlayerNoteEditor()
    {
        if (openNoteEditor)
        {
            ImGui.OpenPopup("##playerNoteEditor");
            openNoteEditor = false;
        }

        using var popup = ImRaii.Popup("##playerNoteEditor");
        if (!popup.Success || noteEditorKey == null)
        {
            return;
        }

        ImGui.TextUnformatted(Loc.T("ChatLog.NoteFor", noteEditorKey));
        ImGui.InputTextMultiline("##playerNoteText", ref noteEditorText, 500, new Vector2(320f, 90f));

        if (ImGui.Button(Loc.T("Common.Save")))
        {
            plugin.SetPlayerNote(noteEditorKey, noteEditorText);
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("ChatLog.DeleteNote")))
        {
            plugin.SetPlayerNote(noteEditorKey, string.Empty);
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("Common.Cancel")))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    internal static void DrawCenteredMarker(string text, Vector4 color, float availableWidth)
    {
        var textSize = ImGui.CalcTextSize(text);
        var pos = ImGui.GetCursorScreenPos();
        var width = MathF.Max(textSize.X, availableWidth - ImGui.GetStyle().ScrollbarSize - 6f);
        var y = pos.Y + (textSize.Y / 2f);
        var textX = pos.X + ((width - textSize.X) / 2f);
        var drawList = ImGui.GetWindowDrawList();
        var lineColor = ImGui.GetColorU32(new Vector4(color.X, color.Y, color.Z, color.W * 0.5f));
        drawList.AddLine(new Vector2(pos.X, y), new Vector2(textX - 8f, y), lineColor);
        drawList.AddLine(new Vector2(textX + textSize.X + 8f, y), new Vector2(pos.X + width, y), lineColor);
        drawList.AddText(new Vector2(textX, pos.Y), ImGui.GetColorU32(color), text);
        ImGui.Dummy(new Vector2(width, textSize.Y));
    }

    private bool IsSelfAuthored(ChatLogEntry entry) =>
        entry.ChatType == XivChatType.TellOutgoing
        || string.Equals(entry.Sender, plugin.OwnCharacterName, StringComparison.OrdinalIgnoreCase);

    private void TrackUnreadForNewEntry(Configuration config, CharacterState state, ChatLogEntry entry, bool showingWhisper, bool showingNoviceNetwork, Guid? activeFixedTabId)
    {
        if (IsSelfAuthored(entry) || plugin.IsFilteredOut(entry))
        {
            return;
        }

        foreach (var tab in config.ChatTabs)
        {
            if (!showingWhisper && tab.Id == activeFixedTabId)
            {
                continue;
            }

            if (!tab.Matches(entry.ChatType) || tab.NotifyMode == TabNotifyMode.Never)
            {
                continue;
            }

            var important = entry.NotifyKind == 1 || (entry.NotifyKind == 2 && config.MentionTabBadge);
            if (tab.NotifyMode == TabNotifyMode.MentionsOnly && !important)
            {
                continue;
            }

            fixedTabUnreadCounts[tab.Id] = fixedTabUnreadCounts.GetValueOrDefault(tab.Id) + 1;
            if (important)
            {
                fixedTabMentionCounts[tab.Id] = fixedTabMentionCounts.GetValueOrDefault(tab.Id) + 1;
            }
        }

        if (!showingNoviceNetwork && IsNoviceNetworkMessage(entry.ChatType))
        {
            noviceNetworkUnread++;
        }

        if (entry.ChatType == XivChatType.TellIncoming)
        {
            TrackIncomingWhisper(state, entry);
        }
    }

    private static bool IsNoviceNetworkMessage(XivChatType type) =>
        type is XivChatType.NoviceNetwork or XivChatType.NoviceNetworkSystem;

    private void TrackIncomingWhisper(CharacterState state, ChatLogEntry entry)
    {
        var senderIdentity = entry.SenderWorld != null ? $"{entry.Sender}@{entry.SenderWorld}" : entry.Sender;

        if (plugin.IsFilteredOut(entry))
        {
            return;
        }

        var tabKey = plugin.RememberWhisperTarget(state, senderIdentity);

        if (!IsViewingWhisperTarget(tabKey, entry.Sender) && !state.MutedWhisperTargets.Contains(tabKey))
        {
            whisperUnreadCounts[tabKey] = whisperUnreadCounts.GetValueOrDefault(tabKey) + 1;
            plugin.NotifyWhisper(tabKey, entry.Sender, entry.Text);
            ShowWhisperBanner(tabKey, entry.Sender, entry.Text);
        }
    }

    private bool IsViewingWhisperTarget(string tabKey, string senderNameOnly)
    {
        if (string.IsNullOrEmpty(activeWhisperTabTarget))
        {
            return false;
        }

        if (string.Equals(activeWhisperTabTarget, tabKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(activeWhisperTabTarget.Split('@')[0], senderNameOnly, StringComparison.OrdinalIgnoreCase);
    }

    private void DrawLogEntry(ChatLogEntry entry, Configuration config, string mentionTerm, float availableWidth, bool showingWhisper, bool showTimestamp = true, int repeatCount = 1, bool continuation = false, bool trailingSpacing = true, bool discord = false)
    {
        using var id = ImRaii.PushId((int)entry.Sequence);

        var prefixSize = Vector2.Zero;
        var channelColor = ChannelDisplay.Color(entry.ChatType, config);
        var allowRpFormatting = config.AllowsRpFormatting(entry.ChatType);
        var nameHovered = false;
        var whisperTarget = string.Empty;
        var nameRectMin = Vector2.Zero;
        var nameRectMax = Vector2.Zero;
        Vector4 senderColor;
        var isOutgoingTell = entry.ChatType == XivChatType.TellOutgoing;

        using (ImRaii.Group())
        {
            if (discord)
            {
                DrawDiscordEntryBody(entry, config, mentionTerm, availableWidth, showTimestamp, repeatCount, continuation, channelColor, allowRpFormatting, out senderColor, out nameHovered, out whisperTarget, out nameRectMin, out nameRectMax);
            }
            else
            {
                if (showTimestamp)
                {
                    var timestamp = entry.Timestamp.ToString("HH:mm") + " ";
                    ImGui.TextColored(config.TimestampColor, timestamp);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(entry.Timestamp.ToString(Loc.T("ChatLog.TimestampTooltipFormat"), Loc.Culture));
                    }

                    ImGui.SameLine(0, 0);
                    prefixSize += ImGui.CalcTextSize(timestamp);
                }

                var displayName = entry.SenderWorld != null ? $"{entry.Sender}@{entry.SenderWorld}" : entry.Sender;

                if (continuation)
                {
                    var indent = ImGui.GetFontSize() * 1.2f;
                    ImGui.Dummy(new Vector2(indent, 1f));
                    ImGui.SameLine(0, 0);
                    prefixSize.X += indent;
                }
                else
                {
                    var tag = ChannelDisplay.DisplayTag(entry.ChatType) + " ";
                    ImGui.TextColored(channelColor, tag);
                    ImGui.SameLine(0, 0);
                    prefixSize += ImGui.CalcTextSize(tag);

                    if (!isOutgoingTell && config.ShowSenderStatusIcons)
                    {
                        prefixSize.X += StatusIconRenderer.Draw(plugin, entry);
                    }
                }

                if (repeatCount > 1)
                {
                    var badge = "\u00d7" + repeatCount + " ";
                    ImGui.TextColored(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], badge);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(Loc.T("ChatLog.RepeatedTooltip", repeatCount));
                    }

                    ImGui.SameLine(0, 0);
                    prefixSize += ImGui.CalcTextSize(badge);
                }

                var rawName = isOutgoingTell && showingWhisper
                    ? plugin.OwnCharacterName
                    : (!isOutgoingTell ? plugin.GetNickname(entry) : null) ?? plugin.DisplaySenderName(entry);

                var namePart = continuation || string.IsNullOrEmpty(rawName) || entry.ChatType == XivChatType.StandardEmote ? string.Empty : rawName + (entry.ChatType == XivChatType.CustomEmote ? " " : ": ");

                var relation = namePart.Length > 0 ? plugin.GetRelation(entry) : 0;
                senderColor = isOutgoingTell
                    ? config.SendAccentColor
                    : logSearchFilter.Length > 0 && entry.Sender.Contains(logSearchFilter, StringComparison.OrdinalIgnoreCase)
                        ? SearchHighlightColor
                        : RelationNameColor(relation, entry, displayName, config)
                            ?? (entry.ChatType == XivChatType.TellIncoming
                                ? ChannelDisplay.WhisperColor(displayName, config)
                                : channelColor);
                if (relation != 0 && config.ShowRelationIcons)
                {
                    prefixSize.X += DrawRelationIcon(relation, config);
                }

                if (namePart.Length > 0)
                {
                    ImGui.TextColored(senderColor, namePart);
                }

                if (!IsSelfAuthored(entry) && entry.IsRealPlayer && namePart.Length > 0)
                {
                    nameHovered = ImGui.IsItemHovered();
                    var nameClicked = ImGui.IsItemClicked();
                    nameRectMin = ImGui.GetItemRectMin();
                    nameRectMax = ImGui.GetItemRectMax();
                    whisperTarget = entry.SenderWorld != null ? $"{entry.Sender}@{entry.SenderWorld}" : entry.Sender;

                    if (nameHovered && nameClicked && ImGui.GetIO().KeyCtrl)
                    {
                        OpenWhisperTabWithHistory(whisperTarget);
                    }
                    else if (nameHovered && nameClicked && config.PlayerCardOnClick)
                    {
                        playerCard.Open(entry);
                    }
                }

                var namePartSize = ImGui.CalcTextSize(namePart);

                ImGui.SameLine(0, 0);
                ColoredTextRenderer.DrawForEntry(
                    entry,
                    channelColor,
                    config.EmoteTextColor,
                    config.OocTextColor,
                    config.MentionColor,
                    LinkColor,
                    availableWidth,
                    mentionTerm,
                    prefixSize.X + namePartSize.X,
                    logSearchFilter,
                    SearchHighlightColor,
                    target =>
                    {
                        if (target.Url != null)
                        {
                            plugin.RequestOpenUrl(target.Url);
                        }
                        else if (target.Payload != null && entry.Payloads != null)
                        {
                            plugin.HandleChatLinkClicked(target.Payload, entry.Payloads);
                        }
                    },
                    target =>
                    {
                        if (target.Payload != null)
                        {
                            plugin.OnChatLinkHovered(target.Payload);
                        }
                    },
                    allowRpFormatting: allowRpFormatting);
            }

            if (trailingSpacing)
            {
                AddMessageGap(config);
                if (discord)
                {
                    ImGui.Dummy(new Vector2(1f, 4f * ImGuiHelpers.GlobalScale));
                }
            }
        }

        if (plugin.IsBookmarked(entry))
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var accent = C4tTheme.Active(config)?.Second ?? new Vector4(1f, 0.8f, 0.25f, 1f);
            ImGui.GetWindowDrawList().AddRectFilled(new Vector2(min.X - 5f, min.Y), new Vector2(min.X - 2f, max.Y), ImGui.GetColorU32(accent), 1.5f);
        }

        if (ImGui.IsItemHovered())
        {
            if (discord)
            {
                var rowMin = ImGui.GetItemRectMin();
                var drawList = ImGui.GetWindowDrawList();
                if (!ModernStyle.Enabled)
                {
                    drawList.AddRectFilled(rowMin - new Vector2(4f, 1f), ImGui.GetItemRectMax() + new Vector2(4f, 1f), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.05f)), 4f);
                }
                if (continuation && showTimestamp)
                {
                    drawList.AddText(rowMin + new Vector2(1f, 0f), ImGui.GetColorU32(ImGuiCol.TextDisabled), entry.Timestamp.ToString("HH:mm"));
                }
            }
            else if (!ModernStyle.Enabled)
            {
                var min = ImGui.GetItemRectMin() - new Vector2(4f, 2f);
                var max = ImGui.GetItemRectMax() + new Vector2(4f, 2f);
                ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.35f)), 3f, ImDrawFlags.None, 1.3f);
            }
        }

        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            rightClickedOnName = nameHovered || (continuation && !IsSelfAuthored(entry) && entry.IsRealPlayer);
            if (continuation)
            {
                whisperTarget = displayNameForMenu(entry);
            }
        }

        static string displayNameForMenu(ChatLogEntry e) => e.SenderWorld != null ? $"{e.Sender}@{e.SenderWorld}" : e.Sender;

        using (var entryContextPopup = ImRaii.ContextPopupItem("##logEntryContext"))
        {
            if (entryContextPopup.Success)
            {
            if (!isOutgoingTell && rightClickedOnName)
            {
                ImGui.TextDisabled(plugin.GetNickname(entry) is { } nick ? $"{nick} ({whisperTarget})" : whisperTarget);
                ImGui.Separator();

                if (MenuItem(Loc.T("ChatLog.WhisperAction"), config, icon: FontAwesomeIcon.CommentDots))
                {
                    OpenWhisperTabWithHistory(whisperTarget);
                }

                if (Plugin.CanReplyIn(entry.ChatType) && MenuItem(Loc.T("ChatLog.ReplyAction"), config, icon: FontAwesomeIcon.Reply))
                {
                    plugin.ReplyTo(entry);
                }

                if (MenuItem(Loc.T("ChatLog.PlayerCardAction"), config, icon: FontAwesomeIcon.IdCard))
                {
                    playerCard.Open(entry);
                }

                if (config.FlatContextMenu)
                {
                    DrawMenuSectionHeader(Loc.T("ChatLog.PlayerMenu"), FontAwesomeIcon.User, config);
                    DrawPlayerMenuItems(entry, config);
                    DrawMenuSectionHeader(Loc.T("ChatLog.BlockFunctionsMenu"), FontAwesomeIcon.ShieldAlt, config);
                    DrawBlockMenuItems(entry);
                    if (MenuItem(Loc.T("Report.Action"), config, icon: FontAwesomeIcon.Flag))
                    {
                        plugin.OpenReport(entry.Sender, entry.SenderWorld, entry.Text);
                    }

                    DrawMenuSectionHeader(Loc.T("ChatLog.MessageMenu"), FontAwesomeIcon.CommentAlt, config);
                    DrawMessageMenuItems(entry, includeReply: false);
                }
                else
                {
                    using (var playerMenu = AccentMenu(Loc.T("ChatLog.PlayerMenu"), plugin.Configuration, icon: FontAwesomeIcon.User))
                    {
                        if (playerMenu.Success)
                        {
                            DrawPlayerMenuItems(entry, config);
                        }
                    }

                    using (var blockMenu = AccentMenu(Loc.T("ChatLog.BlockFunctionsMenu"), plugin.Configuration, icon: FontAwesomeIcon.ShieldAlt))
                    {
                        if (blockMenu.Success)
                        {
                            DrawBlockMenuItems(entry);
                            if (MenuItem(Loc.T("Report.Action"), config, icon: FontAwesomeIcon.Flag))
                            {
                                plugin.OpenReport(entry.Sender, entry.SenderWorld, entry.Text);
                            }
                        }
                    }

                    ImGui.Separator();
                    using (var messageMenu = AccentMenu(Loc.T("ChatLog.MessageMenu"), plugin.Configuration, icon: FontAwesomeIcon.CommentAlt))
                    {
                        if (messageMenu.Success)
                        {
                            DrawMessageMenuItems(entry, includeReply: false);
                        }
                    }
                }
            }
            else
            {
                DrawMessageMenuItems(entry, includeReply: true);
            }
            }
        }

        if (nameHovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var note = plugin.GetPlayerNote(entry);
            var hint = Loc.T(config.PlayerCardOnClick ? "ChatLog.ClickForCard" : "ChatLog.ClickToWhisper");
            var tooltip = note != null ? note + "\n\n" + hint : hint;
            if (plugin.GetNickname(entry) != null)
            {
                tooltip = (entry.SenderWorld != null ? $"{entry.Sender}@{entry.SenderWorld}" : entry.Sender) + "\n\n" + tooltip;
            }

            ImGui.SetTooltip(tooltip);

            var underlineY = nameRectMax.Y - 1f;
            ImGui.GetWindowDrawList().AddLine(
                new Vector2(nameRectMin.X, underlineY),
                new Vector2(nameRectMax.X, underlineY),
                ImGui.GetColorU32(senderColor));
        }
    }

    internal void FlushPendingDraftSave()
    {
        if (!draftSavePending)
        {
            return;
        }

        draftSavePending = false;
        plugin.SaveConfiguration();
    }

    private void SyncDraft(CharacterState state)
    {
        var key = !string.IsNullOrEmpty(activeWhisperTabTarget)
            ? state.LastChannel == ChatChannel.Whisper ? activeWhisperTabTarget : GenericDraftKey
            : noviceNetworkTabActive
                ? NoviceNetworkDraftKey
                : activeTabId != Guid.Empty ? TabDraftKeyPrefix + activeTabId : GenericDraftKey;

        if (key == currentDraftKey)
        {
            return;
        }

        if (!string.IsNullOrEmpty(currentDraftKey))
        {
            state.Drafts[currentDraftKey] = inputText;
        }

        inputText = state.Drafts.TryGetValue(key, out var draft) ? draft : string.Empty;
        currentDraftKey = key;

        cursorPos = selectionStart = selectionEnd = inputText.Length;

        historyBrowseIndex = -1;
    }

    private Vector4? GetCommandTint(Configuration config)
    {
        var trimmed = inputText.TrimStart();
        if (!trimmed.StartsWith('/'))
        {
            return null;
        }

        var command = trimmed.Split(' ', '\n')[0];
        return plugin.IsValidCommand(command) ? config.ValidCommandColor : config.InvalidCommandColor;
    }

    private int TrackTextState(ref ImGuiInputTextCallbackData data)
    {
        try
        {
            return TrackTextStateUnsafe(ref data);
        }
        catch (Exception ex)
        {
            plugin.Log.Error(ex, "[C4TChat] Fehler im Eingabefeld-Callback.");
            return 0;
        }
    }

    private unsafe int TrackTextStateUnsafe(ref ImGuiInputTextCallbackData data)
    {
        if (data.EventFlag == ImGuiInputTextFlags.CallbackCharFilter)
        {
            if (data.EventChar == '\n'
                && plugin.Configuration.SendOnEnter
                && !ImGui.GetIO().KeyShift
                && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter)))
            {
                pendingSendFromEnter = true;
                return 1;
            }

            if (data.EventChar == '\t')
            {
                if (ImGui.IsKeyPressed(ImGuiKey.Tab))
                {
                    pendingTab = true;
                    return 1;
                }

                data.EventChar = ' ';
            }

            if (data.EventChar == ' ' && plugin.Configuration.SnippetShortcutsEnabled)
            {
                pendingSnippetExpand = true;
            }

            if (data.EventChar == ' ' && plugin.Configuration.ChannelPrefixSwitch)
            {
                pendingChannelPrefix = true;
            }

            return 0;
        }

        if (pendingSnippetExpand)
        {
            pendingSnippetExpand = false;
            TryExpandSnippetBeforeCursor(ref data, FindSnippetByShortcut);
        }

        if (pendingChannelPrefix)
        {
            pendingChannelPrefix = false;
            TrySwitchChannelPrefix(ref data);
        }

        if (pendingTab)
        {
            pendingTab = false;
            if (!TryCompleteName(ref data))
            {
                pendingAutoTranslatePopup = true;
            }

            return 0;
        }

        if (completionStart >= 0 && data.CursorPos != completionEnd)
        {
            completionStart = -1;
        }

        if (data.CursorPos == 0 && ImGui.IsKeyPressed(ImGuiKey.UpArrow))
        {
            HandleHistoryRecall(ref data, up: true);
            return 0;
        }

        if (data.CursorPos == data.BufTextLen && ImGui.IsKeyPressed(ImGuiKey.DownArrow))
        {
            HandleHistoryRecall(ref data, up: false);
            return 0;
        }

        if (pendingCursorCharIndex is { } targetCharIndex)
        {
            pendingCursorCharIndex = null;
            var clampedIndex = Math.Clamp(targetCharIndex, 0, inputText.Length);
            var byteOffset = Encoding.UTF8.GetByteCount(inputText[..clampedIndex]);
            data.CursorPos = byteOffset;
            data.SelectionStart = byteOffset;
            data.SelectionEnd = byteOffset;
            cursorPos = clampedIndex;
            selectionStart = clampedIndex;
            selectionEnd = clampedIndex;
            return 0;
        }

        selectionStart = ByteOffsetToCharIndex(data, data.SelectionStart);
        selectionEnd = ByteOffsetToCharIndex(data, data.SelectionEnd);
        cursorPos = ByteOffsetToCharIndex(data, data.CursorPos);
        return 0;
    }

    private unsafe void TrySwitchChannelPrefix(ref ImGuiInputTextCallbackData data)
    {
        if (!string.IsNullOrEmpty(activeWhisperTabTarget) || noviceNetworkTabActive)
        {
            return;
        }

        var cursorBytes = Math.Clamp(data.CursorPos, 0, data.BufTextLen);
        if (cursorBytes < 3)
        {
            return;
        }

        var before = Encoding.UTF8.GetString(data.Buf, cursorBytes);
        if (before[0] != '/' || before[^1] != ' ' || before.IndexOf(' ') != before.Length - 1)
        {
            return;
        }

        if (ParseChannelPrefix(before[1..^1].ToLowerInvariant()) is not { } target)
        {
            return;
        }

        if (target.Channel == ChatChannel.Whisper && string.IsNullOrEmpty(plugin.LastIncomingWhisperFrom))
        {
            return;
        }

        data.DeleteChars(0, cursorBytes);
        data.SelectionStart = data.CursorPos;
        data.SelectionEnd = data.CursorPos;
        prefixSwitch = target;
    }

    private static (ChatChannel Channel, int Number)? ParseChannelPrefix(string command)
    {
        switch (command)
        {
            case "s":
            case "say":
                return (ChatChannel.Say, 0);
            case "p":
            case "party":
                return (ChatChannel.Party, 0);
            case "a":
            case "alliance":
                return (ChatChannel.Alliance, 0);
            case "fc":
            case "freecompany":
                return (ChatChannel.FreeCompany, 0);
            case "sh":
            case "shout":
                return (ChatChannel.Shout, 0);
            case "y":
            case "yell":
                return (ChatChannel.Yell, 0);
            case "pvpteam":
                return (ChatChannel.PvpTeam, 0);
            case "r":
            case "reply":
                return (ChatChannel.Whisper, 0);
        }

        foreach (var (prefix, channel) in new[]
                 {
                     ("cwlinkshell", ChatChannel.CrossWorldLinkshell), ("cwl", ChatChannel.CrossWorldLinkshell),
                     ("linkshell", ChatChannel.Linkshell), ("l", ChatChannel.Linkshell),
                 })
        {
            if (command.Length == prefix.Length + 1 && command.StartsWith(prefix, StringComparison.Ordinal)
                && command[^1] is >= '1' and <= '8')
            {
                return (channel, command[^1] - '0');
            }
        }

        return null;
    }

    private void ApplyChannelPrefix(Configuration config, CharacterState state, ChatChannel channel, int number)
    {
        if (channel == ChatChannel.Whisper)
        {
            if (plugin.LastIncomingWhisperFrom is { Length: > 0 } replyTo)
            {
                plugin.OpenWhisperTab(replyTo);
                pendingFocusInput = true;
            }

            return;
        }

        if (channel == ChatChannel.Linkshell)
        {
            state.LinkshellNumber = number;
        }
        else if (channel == ChatChannel.CrossWorldLinkshell)
        {
            state.CrossWorldLinkshellNumber = number;
        }

        SelectChannel(config, state, channel);
        SaveChannelSelection(config.ChatTabs.Find(t => t.Id == activeTabId), state);
    }

    private List<string> RecallHistory()
    {
        var result = new List<string>();
        var perChannel = plugin.Configuration.SentHistoryPerChannel;
        var current = Plugin.ChannelKey(plugin.GetCharacterState());
        foreach (var item in plugin.SentHistory)
        {
            if (perChannel && item.Channel.Length > 0 && item.Channel != current)
            {
                continue;
            }

            if (!result.Contains(item.Text))
            {
                result.Add(item.Text);
            }
        }

        return result;
    }

    private unsafe void HandleHistoryRecall(ref ImGuiInputTextCallbackData data, bool up)
    {
        var history = RecallHistory();
        if (history.Count == 0)
        {
            return;
        }

        if (up)
        {
            if (historyBrowseIndex == -1)
            {
                historyBrowseOriginalDraft = inputText;
            }

            if (historyBrowseIndex < history.Count - 1)
            {
                historyBrowseIndex++;
            }
        }
        else
        {
            if (historyBrowseIndex == -1)
            {
                return;
            }

            historyBrowseIndex--;
        }

        var replacement = historyBrowseIndex == -1 ? historyBrowseOriginalDraft : history[historyBrowseIndex];

        data.DeleteChars(0, data.BufTextLen);
        data.InsertChars(0, replacement);
    }

    private static unsafe int ByteOffsetToCharIndex(ImGuiInputTextCallbackData data, int byteOffset)
    {
        var length = Math.Clamp(byteOffset, 0, data.BufTextLen);
        return Encoding.UTF8.GetCharCount(data.Buf, length);
    }

    private void DrawAutoTranslatePopup(CharacterState state)
    {
        using var popup = ImRaii.Popup("##autoTranslatePopup");
        if (!popup.Success)
        {
            return;
        }

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(250);
        ImGui.InputTextWithHint("##autoTranslateSearch", Loc.T("Compose.AutoTranslateSearchHint"), ref autoTranslateSearch, 100);

        ImGui.Separator();
        using var list = ImRaii.Child("##autoTranslateList", new Vector2(300, 300));

        if (autoTranslateSearch.Length > 0)
        {
            var results = plugin.AutoTranslate.Search(autoTranslateSearch);
            if (results.Count == 0)
            {
                ImGui.TextDisabled(Loc.T("Compose.AutoTranslateNoResults"));
            }

            foreach (var entry in results)
            {
                if (ImGui.Selectable(entry.Text + "##at" + entry.Group + "_" + entry.Key))
                {
                    InsertAutoTranslateEntry(state, entry);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        else if (autoTranslateBrowseGroup is { } browseGroup)
        {
            if (MenuItem(Loc.T("Compose.AutoTranslateBack"), plugin.Configuration, icon: FontAwesomeIcon.ArrowLeft))
            {
                autoTranslateBrowseGroup = null;
            }

            ImGui.Separator();

            foreach (var entry in plugin.AutoTranslate.GetEntries(browseGroup))
            {
                if (ImGui.Selectable(entry.Text + "##at" + entry.Group + "_" + entry.Key))
                {
                    InsertAutoTranslateEntry(state, entry);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        else if (plugin.AutoTranslate.LoadError is { } loadError)
        {
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), Loc.T("Compose.AutoTranslateLoadError"));
            ImGui.TextWrapped(loadError);
        }
        else if (!plugin.AutoTranslate.IsLoaded)
        {
            ImGui.TextDisabled(Loc.T("Compose.AutoTranslateLoading"));
        }
        else
        {
            foreach (var group in plugin.AutoTranslate.GetGroups())
            {
                if (ImGui.Selectable(plugin.AutoTranslate.GetGroupTitle(group) + "##atg" + group))
                {
                    autoTranslateBrowseGroup = group;
                }
            }
        }
    }

    private void InsertAutoTranslateEntry(CharacterState state, AutoTranslateService.Entry entry)
    {
        InsertMarkerAtCursor(state, MessageMarkerEncoder.BuildAutoTranslateMarker(entry));
    }

    private void InsertChatPrefillText(CharacterState state, string text)
    {
        if (text.StartsWith('/') && TryParseTellTarget(text, out var tellTarget))
        {
            if (!string.IsNullOrEmpty(currentDraftKey))
            {
                state.Drafts[currentDraftKey] = inputText;
            }

            var targetEnd = text.IndexOf(tellTarget, StringComparison.Ordinal) + tellTarget.Length;
            var rest = targetEnd < text.Length ? text[targetEnd..].Trim() : string.Empty;
            var resolvedTarget = plugin.RememberWhisperTarget(state, tellTarget);
            plugin.OpenWhisperTab(resolvedTarget);
            inputText = rest.Length > 0 ? rest : state.Drafts.GetValueOrDefault(resolvedTarget) ?? string.Empty;
            currentDraftKey = resolvedTarget;
            cursorPos = selectionStart = selectionEnd = inputText.Length;
            pendingFocusInput = true;
        }
        else if (text.StartsWith('/'))
        {
            inputText = text;
        }
        else if (!inputText.Contains(text, StringComparison.Ordinal))
        {
            inputText += text;
        }

        state.Drafts[currentDraftKey] = inputText;
        plugin.SaveConfiguration();
    }

    private static bool TryParseTellTarget(string text, out string target)
    {
        target = string.Empty;
        const string prefix = "/tell ";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = text[prefix.Length..].TrimStart();
        if (rest.Length == 0)
        {
            return false;
        }

        var atIndex = rest.IndexOf('@');
        if (atIndex < 0)
        {
            return false;
        }

        var endIndex = rest.IndexOf(' ', atIndex);
        target = endIndex > 0 ? rest[..endIndex] : rest.TrimEnd();

        return target.Contains('@');
    }

    private void InsertMarkerAtCursor(CharacterState state, string marker)
    {
        var pos = Math.Clamp(cursorPos, 0, inputText.Length);
        inputText = inputText[..pos] + marker + inputText[pos..];

        state.Drafts[currentDraftKey] = inputText;
        plugin.SaveConfiguration();
    }

    private void HandleSendHotkey(CharacterState state, Configuration config)
    {
        if (config.SendOnEnter)
        {
            return;
        }

        if (!ImGui.IsItemFocused())
        {
            return;
        }

        var ctrlEnter = ImGui.GetIO().KeyCtrl && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));
        if (ctrlEnter)
        {
            TrySend(state);
        }
    }

    private List<string> GetChunks(string text, int maxLength, int prefixBytes)
    {
        GetMappedChunks(text, maxLength, prefixBytes);
        return cachedChunks;
    }

    private List<MappedChunk> GetMappedChunks(string text, int maxLength, int prefixBytes)
    {
        if (text != cachedInput || maxLength != cachedMaxLength || prefixBytes != cachedPrefixBytes)
        {
            cachedInput = text;
            cachedMaxLength = maxLength;
            cachedPrefixBytes = prefixBytes;
            cachedMappedChunks = MessageSplitter.BuildMappedMessages(text, maxLength, prefixBytes);
            cachedChunks = cachedMappedChunks.Select(c => c.Text).ToList();
        }

        return cachedMappedChunks;
    }

    private void TrySend(CharacterState state)
    {
        inputText = ExpandSnippetShortcuts(inputText);
        var trimmedInput = inputText.TrimStart();
        if (trimmedInput.StartsWith('/'))
        {
            if (!plugin.IsLoggedIn)
            {
                validationMessage = Loc.T("Compose.NotLoggedIn");
                return;
            }

            if (!plugin.SendRawCommand(trimmedInput))
            {
                validationMessage = Loc.T("Compose.CommandTooLong", MessageSplitter.MaxChatLineBytes);
                return;
            }

            ClearComposeAfterSend(state);
            return;
        }

        var chunks = GetChunks(inputText, plugin.Configuration.MaxMessageLength, plugin.GetChannelPrefixBytes(state));

        if (chunks.Count > 0 && !plugin.IsLoggedIn)
        {
            validationMessage = Loc.T("Compose.NotLoggedIn");
            return;
        }

        if (chunks.Count == 0)
        {
            validationMessage = string.Empty;
            ImGuiP.ClearActiveID();

            if (plugin.IsGPosing)
            {
                plugin.CloseGposeChatWindow();
            }

            return;
        }

        if (state.LastChannel == ChatChannel.Whisper && string.IsNullOrWhiteSpace(state.LastWhisperTarget))
        {
            validationMessage = Loc.T("Compose.WhisperTargetMissing");
            return;
        }

        if (state.LastChannel == ChatChannel.Whisper && plugin.IsOwnCharacterTarget(state.LastWhisperTarget))
        {
            validationMessage = Loc.T("Compose.WhisperTargetSelf");
            return;
        }

        validationMessage = string.Empty;
        plugin.SendChunks(chunks, inputText);
        ClearComposeAfterSend(state);
    }

    private void ClearComposeAfterSend(CharacterState state)
    {
        validationMessage = string.Empty;
        inputText = string.Empty;
        state.Drafts[currentDraftKey] = string.Empty;
        plugin.SaveConfiguration();
        historyBrowseIndex = -1;
        cursorPos = selectionStart = selectionEnd = 0;

        ImGuiP.ClearActiveID();

        if (plugin.Configuration.KeepInputFocusAfterSend)
        {
            pendingFocusInput = true;
        }
    }

    internal static string ChannelShortTag(CharacterState state) => state.LastChannel switch
    {
        ChatChannel.Say => "[S]",
        ChatChannel.Party => "[P]",
        ChatChannel.Whisper => string.IsNullOrEmpty(state.LastWhisperTarget) ? "[T]" : "[T] " + FirstName(state.LastWhisperTarget),
        ChatChannel.Yell => "[Y]",
        ChatChannel.Shout => "[Sh]",
        ChatChannel.FreeCompany => "[FC]",
        ChatChannel.Alliance => "[A]",
        ChatChannel.PvpTeam => "[PT]",
        ChatChannel.NoviceNetwork => "[NN]",
        ChatChannel.Linkshell => "[LS" + state.LinkshellNumber + "]",
        ChatChannel.CrossWorldLinkshell => "[CWLS" + state.CrossWorldLinkshellNumber + "]",
        _ => "[" + state.LastChannel + "]",
    };

    private static string ComposePlaceholder(CharacterState state) => Loc.T("Compose.Placeholder", CurrentChannelLabel(state));

    internal static string ShortTag(ChatChannel channel, int linkshell, int crossWorldLinkshell, string whisperTarget) => channel switch
    {
        ChatChannel.Say => "[S]",
        ChatChannel.Party => "[P]",
        ChatChannel.Whisper => string.IsNullOrEmpty(whisperTarget) ? "[T]" : "[T] " + FirstName(whisperTarget),
        ChatChannel.Yell => "[Y]",
        ChatChannel.Shout => "[Sh]",
        ChatChannel.FreeCompany => "[FC]",
        ChatChannel.Alliance => "[A]",
        ChatChannel.PvpTeam => "[PT]",
        ChatChannel.NoviceNetwork => "[NN]",
        ChatChannel.Linkshell => "[LS" + linkshell + "]",
        ChatChannel.CrossWorldLinkshell => "[CWLS" + crossWorldLinkshell + "]",
        _ => "[" + channel + "]",
    };

    internal static Vector4 ChannelColorFor(Configuration config, ChatChannel channel, int linkshell, int crossWorldLinkshell) => channel switch
    {
        ChatChannel.Linkshell => ChannelDisplay.LinkshellColor(linkshell, config),
        ChatChannel.CrossWorldLinkshell => ChannelDisplay.CrossWorldLinkshellColor(crossWorldLinkshell, config),
        _ => ChannelDisplay.Color(CategoryForChannel(channel), config),
    };

    internal static bool DrawChannelTagButton(string id, string tag, Vector4 color)
    {
        var chevron = FontAwesomeIcon.ChevronDown.ToIconString();
        var style = ImGui.GetStyle();
        Vector2 chevronSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            chevronSize = ImGui.CalcTextSize(chevron) * 0.7f;
        }

        var tagSize = ImGui.CalcTextSize(tag);
        var size = new Vector2(tagSize.X + chevronSize.X + (style.FramePadding.X * 2f) + 6f, ImGui.GetFrameHeight());
        var min = ImGui.GetCursorScreenPos();
        bool pressed;
        using (ImRaii.PushColor(ImGuiCol.Button, style.Colors[(int)ImGuiCol.FrameBg])
                   .Push(ImGuiCol.ButtonHovered, style.Colors[(int)ImGuiCol.FrameBgHovered])
                   .Push(ImGuiCol.ButtonActive, style.Colors[(int)ImGuiCol.FrameBgActive]))
        {
            pressed = ImGui.Button(id, size);
        }

        var drawList = ImGui.GetWindowDrawList();
        drawList.AddText(new Vector2(min.X + style.FramePadding.X, min.Y + ((size.Y - tagSize.Y) / 2f)), ImGui.GetColorU32(color), tag);
        drawList.AddText(
            UiBuilder.IconFont,
            ImGui.GetFontSize() * 0.7f,
            new Vector2(min.X + style.FramePadding.X + tagSize.X + 6f, min.Y + ((size.Y - chevronSize.Y) / 2f)),
            ImGui.GetColorU32(color with { W = 0.8f }),
            chevron);
        return pressed;
    }

    internal static bool DrawSendButton(Configuration config, float width, bool disabled)
    {
        var size = new Vector2(width, ImGui.GetFrameHeight());
        var min = ImGui.GetCursorScreenPos();
        var accent = C4tTheme.ActiveMarkerColor(config);
        var modern = ModernStyle.On(config);
        var minimal = ModernStyle.Minimal(config);
        bool pressed;
        if (minimal)
        {
            using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero)
                       .Push(ImGuiCol.ButtonHovered, disabled ? Vector4.Zero : accent with { W = 0.16f })
                       .Push(ImGuiCol.ButtonActive, disabled ? Vector4.Zero : accent with { W = 0.28f }))
            using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 3f * ImGuiHelpers.GlobalScale)
                       .Push(ImGuiStyleVar.FrameBorderSize, 0f))
            {
                pressed = ImGui.Button("##sendButton", size) && !disabled;
            }
        }
        else if (modern)
        {
            var solid = accent with { W = 1f };
            using (ImRaii.PushColor(ImGuiCol.Button, disabled ? accent with { W = 0.14f } : solid with { W = 0.88f })
                       .Push(ImGuiCol.ButtonHovered, disabled ? accent with { W = 0.18f } : Vector4.Lerp(solid, Vector4.One, 0.12f))
                       .Push(ImGuiCol.ButtonActive, disabled ? accent with { W = 0.18f } : Vector4.Lerp(solid, Vector4.Zero with { W = 1f }, 0.15f)))
            using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, size.Y * 0.5f)
                       .Push(ImGuiStyleVar.FrameBorderSize, 0f))
            {
                pressed = ImGui.Button("##sendButton", size) && !disabled;
            }
        }
        else
        {
            using (ImRaii.PushColor(ImGuiCol.Button, accent with { W = 0.12f })
                       .Push(ImGuiCol.ButtonHovered, accent with { W = disabled ? 0.18f : 0.32f })
                       .Push(ImGuiCol.ButtonActive, accent with { W = disabled ? 0.18f : 0.5f }))
            {
                pressed = ImGui.Button("##sendButton", size) && !disabled;
            }
        }

        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetTooltip(Loc.T("Compose.SendTooltip"));
            if (!disabled)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
        }

        var icon = FontAwesomeIcon.PaperPlane.ToIconString();
        var fontSize = ImGui.GetFontSize() * 0.9f;
        Vector2 iconSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            iconSize = ImGui.CalcTextSize(icon) * 0.9f;
        }

        var color = minimal
            ? disabled ? ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled] with { W = 0.5f } : hovered ? Vector4.Lerp(accent, Vector4.One, 0.3f) : accent
            : modern
            ? disabled ? accent with { W = 0.45f } : ModernStyle.InkOn(accent)
            : disabled ? accent with { W = 0.4f } : hovered ? Vector4.Lerp(accent, Vector4.One, 0.35f) : accent;
        var nudge = hovered && !disabled ? new Vector2(1f, -1f) * ImGuiHelpers.GlobalScale : Vector2.Zero;
        ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, fontSize, min + ((size - iconSize) / 2f) + nudge, ImGui.GetColorU32(color), icon);
        return pressed;
    }

    private void DrawComposeStatusRow(Configuration config, CharacterState state, List<string> chunks)
    {
        if (chunks.Count < 2)
        {
            return;
        }

        var countText = Loc.T("Compose.MessageCount", chunks.Count);
        var countWidth = ImGui.CalcTextSize(countText).X;
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > countWidth)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - countWidth);
        }

        ImGui.TextDisabled(countText);
    }

    private void DrawSendingOverlay()
    {
        if (!(plugin.IsSending && plugin.SendTotal > 1))
        {
            return;
        }

        var windowPos = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var drawList = ImGui.GetForegroundDrawList();
        drawList.AddRectFilled(windowPos, windowPos + windowSize, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.6f)));

        var done = plugin.SendTotal - plugin.SendRemaining;
        var fraction = Math.Clamp(plugin.SendTotal > 0 ? (float)done / plugin.SendTotal : 0f, 0f, 1f);
        var progressText = Loc.T("Compose.Sending", done, plugin.SendTotal);
        var cancelLabel = Loc.T("Compose.Cancel");
        var textColor = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f));

        var barWidth = Math.Clamp(windowSize.X - 80f, 80f, 280f);
        var barHeight = ImGui.GetFrameHeight();
        var cancelTextSize = ImGui.CalcTextSize(cancelLabel);
        var cancelSize = new Vector2(cancelTextSize.X + 28f, barHeight);
        const float rowSpacing = 10f;
        var blockSize = new Vector2(MathF.Max(barWidth, cancelSize.X), barHeight + rowSpacing + cancelSize.Y);
        var blockPos = windowPos + (windowSize - blockSize) * 0.5f;

        var barPos = new Vector2(blockPos.X + (blockSize.X - barWidth) * 0.5f, blockPos.Y);
        drawList.AddRectFilled(barPos, barPos + new Vector2(barWidth, barHeight), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.14f)), 4f);
        if (fraction > 0f)
        {
            drawList.AddRectFilled(barPos, barPos + new Vector2(barWidth * fraction, barHeight), ImGui.GetColorU32(new Vector4(0.16f, 0.45f, 0.24f, 1f)), 4f);
        }

        var progressTextSize = ImGui.CalcTextSize(progressText);
        drawList.AddText(barPos + (new Vector2(barWidth, barHeight) - progressTextSize) * 0.5f, textColor, progressText);

        var cancelPos = new Vector2(blockPos.X + (blockSize.X - cancelSize.X) * 0.5f, barPos.Y + barHeight + rowSpacing);
        var cancelHovered = ImGui.IsMouseHoveringRect(cancelPos, cancelPos + cancelSize);
        var cancelColor = cancelHovered
            ? (ImGui.IsMouseDown(ImGuiMouseButton.Left) ? new Vector4(0.78f, 0.26f, 0.26f, 1f) : new Vector4(0.68f, 0.22f, 0.22f, 1f))
            : new Vector4(0.55f, 0.18f, 0.18f, 1f);
        drawList.AddRectFilled(cancelPos, cancelPos + cancelSize, ImGui.GetColorU32(cancelColor), 4f);
        drawList.AddText(cancelPos + (cancelSize - cancelTextSize) * 0.5f, textColor, cancelLabel);

        if (cancelHovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                plugin.CancelSending();
            }
        }
    }

    internal static Vector4 GetActiveChannelColor(Configuration config, CharacterState state) => state.LastChannel switch
    {
        ChatChannel.Linkshell => ChannelDisplay.LinkshellColor(state.LinkshellNumber, config),
        ChatChannel.CrossWorldLinkshell => ChannelDisplay.CrossWorldLinkshellColor(state.CrossWorldLinkshellNumber, config),
        _ => ChannelDisplay.Color(CategoryForChannel(state.LastChannel), config),
    };

    private void DrawEmbeddedPreview(Configuration config, List<MappedChunk> chunks)
    {
        if (chunks.Count == 0)
        {
            return;
        }

        ImGui.Separator();

        using var scrollArea = ImRaii.Child("##embeddedPreviewScroll", new Vector2(-1, EmbeddedPreviewHeight), true, ImGuiWindowFlags.AlwaysVerticalScrollbar);
        var availableWidth = ImGui.GetContentRegionAvail().X;
        for (var i = 0; i < chunks.Count; i++)
        {
            PreviewRenderer.DrawMappedChunk(chunks[i], config, availableWidth, sourceIndex =>
            {
                pendingCursorCharIndex = sourceIndex;
                pendingFocusInput = true;
            }, i * 10000);
            ImGui.TextDisabled(Loc.T("Compose.CharCount", chunks[i].Text.Length, config.MaxMessageLength));
            if (i < chunks.Count - 1)
            {
                ImGui.Separator();
            }
        }
    }

    private void DrawRpActionsMenu(CharacterState state)
    {
        if (DrawToolbarIconButton(FontAwesomeIcon.Magic))
        {
            ImGui.OpenPopup("##rpActionsMenu");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.RpActionsTooltip"));
        }

        using var popup = ImRaii.Popup("##rpActionsMenu");
        if (!popup.Success)
        {
            return;
        }

        if (MenuItem(Loc.T("Compose.WrapEmote"), plugin.Configuration, icon: FontAwesomeIcon.TheaterMasks))
        {
            WrapSelection("*", "*");
            ImGui.CloseCurrentPopup();
        }

        if (MenuItem(Loc.T("Compose.WrapOoc"), plugin.Configuration, icon: FontAwesomeIcon.Comments))
        {
            WrapSelection("((", "))");
            ImGui.CloseCurrentPopup();
        }

        if (MenuItem(Loc.T("Compose.AutoTranslate"), plugin.Configuration, icon: FontAwesomeIcon.Language))
        {
            pendingAutoTranslatePopup = true;
            ImGui.CloseCurrentPopup();
        }

        if (MenuItem(Loc.T("Compose.InsertMapFlag"), plugin.Configuration, icon: FontAwesomeIcon.MapMarkedAlt))
        {
            if (plugin.HasCurrentMapFlag())
            {
                InsertChatPrefillText(state, "<flag>");
            }

            ImGui.CloseCurrentPopup();
        }

        ImGui.Separator();

        using (var snippetsMenu = AccentMenu(Loc.T("Compose.Snippets"), plugin.Configuration, icon: FontAwesomeIcon.FileAlt))
        {
            if (snippetsMenu.Success)
            {
                DrawSnippetsMenuContent();
            }
        }

        using (var historyMenu = AccentMenu(Loc.T("Compose.History"), plugin.Configuration, icon: FontAwesomeIcon.History))
        {
            if (historyMenu.Success)
            {
                DrawHistoryMenuContent();
            }
        }

        ImGui.Separator();

        if (MenuItem(Loc.T("Compose.Copy"), plugin.Configuration, icon: FontAwesomeIcon.Copy))
        {
            ImGui.SetClipboardText(inputText);
            ImGui.CloseCurrentPopup();
        }
    }

    private string GetWordAtCursor()
    {
        var start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, inputText.Length);
        var end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, inputText.Length);

        if (start != end)
        {
            return inputText.Substring(start, end - start);
        }

        var pos = Math.Clamp(cursorPos, 0, inputText.Length);

        var wordStart = pos;
        while (wordStart > 0 && !char.IsWhiteSpace(inputText[wordStart - 1]))
        {
            wordStart--;
        }

        var wordEnd = pos;
        while (wordEnd < inputText.Length && !char.IsWhiteSpace(inputText[wordEnd]))
        {
            wordEnd++;
        }

        return wordStart < wordEnd ? inputText[wordStart..wordEnd] : string.Empty;
    }

    private void WrapSelection(string open, string close)
    {
        var start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, inputText.Length);
        var end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, inputText.Length);

        if (start != end)
        {
            var selected = inputText.Substring(start, end - start);
            inputText = inputText[..start] + open + selected + close + inputText[end..];
            pendingCursorCharIndex = start + open.Length + selected.Length + close.Length;
        }
        else
        {
            var pos = Math.Clamp(cursorPos, 0, inputText.Length);
            inputText = inputText[..pos] + open + close + inputText[pos..];
            pendingCursorCharIndex = pos + open.Length;
        }

        pendingFocusInput = true;

        plugin.GetCharacterState().Drafts[currentDraftKey] = inputText;
        plugin.SaveConfiguration();
    }

    private void DrawSnippetsMenuContent()
    {
        var snippets = plugin.GetCharacterState().Snippets;

        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##snippetSearch", Loc.T("Compose.SnippetSearchHint"), ref snippetSearchFilter, 100);

        if (snippets.Count == 0)
        {
            ImGui.TextDisabled(Loc.T("Compose.NoSnippets"));
        }

        var removeIndex = -1;
        Snippet? picked = null;
        for (var i = 0; i < snippets.Count; i++)
        {
            if (snippetSearchFilter.Length > 0 && snippets[i].Name.IndexOf(snippetSearchFilter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            using var id = ImRaii.PushId(i);

            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                removeIndex = i;
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(70);
            var shortcut = snippets[i].Shortcut;
            if (ImGui.InputTextWithHint("##shortcut", Loc.T("Compose.SnippetShortcutHint"), ref shortcut, 20))
            {
                snippets[i].Shortcut = NormalizeShortcut(shortcut);
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Compose.SnippetShortcutTooltip"));
            }

            ImGui.SameLine();
            if (ImGui.Selectable(SafeLabel(snippets[i].Name)))
            {
                picked = snippets[i];
            }
        }

        if (removeIndex >= 0)
        {
            snippets.RemoveAt(removeIndex);
            plugin.SaveConfiguration();
        }
        else if (picked != null)
        {
            InsertTextAtCursor(picked.Text);
            ImGui.CloseCurrentPopup();
        }

        ImGui.Separator();
        ImGui.SetNextItemWidth(150);
        ImGui.InputText(Loc.T("Compose.SnippetNameLabel"), ref newSnippetName, 60);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        ImGui.InputTextWithHint("##newShortcut", Loc.T("Compose.SnippetShortcutHint"), ref newSnippetShortcut, 20);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.SnippetShortcutTooltip"));
        }

        ImGui.SameLine();
        var canSave = !string.IsNullOrWhiteSpace(newSnippetName) && !string.IsNullOrWhiteSpace(inputText);
        using (ImRaii.Disabled(!canSave))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Compose.SaveSnippet")))
            {
                snippets.Add(new Snippet { Name = newSnippetName, Text = inputText, Shortcut = NormalizeShortcut(newSnippetShortcut) });
                plugin.SaveConfiguration();
                newSnippetName = string.Empty;
                newSnippetShortcut = string.Empty;
            }
        }

        var enabled = plugin.Configuration.SnippetShortcutsEnabled;
        if (ImGui.Checkbox(Loc.T("Compose.SnippetShortcutsEnabled"), ref enabled))
        {
            plugin.Configuration.SnippetShortcutsEnabled = enabled;
            plugin.SaveConfiguration();
        }
    }

    private static string NormalizeShortcut(string value) => value.Trim().TrimStart(':').Replace(" ", string.Empty);

    private Snippet? FindSnippetByShortcut(string code)
    {
        if (code.Length == 0)
        {
            return null;
        }

        foreach (var snippet in plugin.GetCharacterState().Snippets)
        {
            if (snippet.Shortcut.Length > 0 && string.Equals(snippet.Shortcut, code, StringComparison.OrdinalIgnoreCase))
            {
                return snippet;
            }
        }

        return null;
    }

    private string ExpandSnippetShortcuts(string text)
    {
        if (!plugin.Configuration.SnippetShortcutsEnabled || !text.Contains(':'))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var atWordStart = i == 0 || char.IsWhiteSpace(text[i - 1]);
            if (atWordStart && text[i] == ':')
            {
                var end = i + 1;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }

                if (FindSnippetByShortcut(text[(i + 1)..end]) is { } snippet)
                {
                    builder.Append(snippet.Text);
                    i = end;
                    continue;
                }
            }

            builder.Append(text[i]);
            i++;
        }

        return builder.ToString();
    }

    private unsafe bool TryCompleteName(ref ImGuiInputTextCallbackData data)
    {
        var cursorBytes = Math.Clamp(data.CursorPos, 0, data.BufTextLen);
        var before = Encoding.UTF8.GetString(data.Buf, cursorBytes);

        if (completionStart >= 0 && cursorBytes == completionEnd && completionCandidates.Count > 1)
        {
            completionIndex = (completionIndex + 1) % completionCandidates.Count;
            ReplaceCompletion(ref data, completionStart, completionEnd - completionStart, completionCandidates[completionIndex]);
            return true;
        }

        var start = before.Length;
        while (start > 0 && (char.IsLetter(before[start - 1]) || before[start - 1] is '\'' or '-'))
        {
            start--;
        }

        var prefix = before[start..];
        if (prefix.Length < 2)
        {
            return false;
        }

        var candidates = plugin.GetNameCandidates()
            .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || n.Split(' ').Skip(1).Any(part => part.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (candidates.Count == 0)
        {
            return false;
        }

        completionCandidates = candidates;
        completionIndex = 0;
        completionStart = Encoding.UTF8.GetByteCount(before[..start]);
        ReplaceCompletion(ref data, completionStart, cursorBytes - completionStart, candidates[0]);
        return true;
    }

    private unsafe void ReplaceCompletion(ref ImGuiInputTextCallbackData data, int byteStart, int byteLength, string name)
    {
        data.DeleteChars(byteStart, byteLength);
        data.InsertChars(byteStart, name);
        completionEnd = byteStart + Encoding.UTF8.GetByteCount(name);
        data.CursorPos = completionEnd;
        data.SelectionStart = completionEnd;
        data.SelectionEnd = completionEnd;
    }

    private static unsafe void TryExpandSnippetBeforeCursor(ref ImGuiInputTextCallbackData data, Func<string, Snippet?> find)
    {
        var cursorBytes = Math.Clamp(data.CursorPos, 0, data.BufTextLen);
        if (cursorBytes < 3)
        {
            return;
        }

        var before = Encoding.UTF8.GetString(data.Buf, cursorBytes);
        if (before.Length < 3 || before[^1] != ' ')
        {
            return;
        }

        var start = before.Length - 2;
        while (start > 0 && !char.IsWhiteSpace(before[start - 1]))
        {
            start--;
        }

        var word = before[start..^1];
        if (word.Length < 2 || word[0] != ':' || find(word[1..]) is not { } snippet)
        {
            return;
        }

        var byteStart = Encoding.UTF8.GetByteCount(before[..start]);
        var byteLength = Encoding.UTF8.GetByteCount(word) + 1;
        data.DeleteChars(byteStart, byteLength);
        data.InsertChars(byteStart, snippet.Text + " ");
        data.SelectionStart = data.CursorPos;
        data.SelectionEnd = data.CursorPos;
    }

    private void DrawHistoryMenuContent()
    {
        var config = plugin.Configuration;
        var perChannel = config.SentHistoryPerChannel;
        if (ImGui.Checkbox(Loc.T("Compose.HistoryPerChannel"), ref perChannel))
        {
            config.SentHistoryPerChannel = perChannel;
            historyBrowseIndex = -1;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Compose.HistoryPerChannelTooltip"));
        }

        ImGui.Separator();

        var history = plugin.SentHistory;
        if (history.Count == 0)
        {
            ImGui.TextDisabled(Loc.T("Compose.NoHistory"));
        }

        var current = Plugin.ChannelKey(plugin.GetCharacterState());
        for (var i = 0; i < history.Count; i++)
        {
            var item = history[i];
            var text = item.Text;
            if (perChannel && item.Channel.Length > 0 && item.Channel != current)
            {
                continue;
            }

            using var id = ImRaii.PushId(i);
            var channelLabel = item.Channel.Length == 0 ? string.Empty : "[" + HistoryChannelLabel(item.Channel) + "] ";
            if (ImGui.Selectable(SafeLabel(channelLabel + PreviewLine(text, 50))))
            {
                inputText = text;
                plugin.GetCharacterState().Drafts[currentDraftKey] = inputText;
                plugin.SaveConfiguration();
                cursorPos = selectionStart = selectionEnd = inputText.Length;
                ImGui.CloseCurrentPopup();
            }
        }
    }

    private static string HistoryChannelLabel(string channelKey)
    {
        var colon = channelKey.IndexOf(':');
        if (colon < 0)
        {
            return channelKey;
        }

        var kind = channelKey[..colon];
        var rest = channelKey[(colon + 1)..];
        return kind switch
        {
            "Linkshell" => "LS" + rest,
            "CrossWorldLinkshell" => "CWLS" + rest,
            "Whisper" => FirstName(rest),
            _ => channelKey,
        };
    }

    private void InsertTextAtCursor(string text)
    {
        var pos = Math.Clamp(cursorPos, 0, inputText.Length);
        var before = inputText[..pos];
        var after = inputText[pos..];

        var insert = text;
        if (before.Length > 0 && !char.IsWhiteSpace(before[^1]))
        {
            insert = " " + insert;
        }

        if (after.Length > 0 && !char.IsWhiteSpace(after[0]))
        {
            insert += " ";
        }

        inputText = before + insert + after;
        plugin.GetCharacterState().Drafts[currentDraftKey] = inputText;
        plugin.SaveConfiguration();

        pendingCursorCharIndex = pos + insert.Length;
        pendingFocusInput = true;
    }

    private static string PreviewLine(string text, int maxChars)
    {
        var line = text.Replace("\r\n", " / ").Replace('\n', ' ').Replace('\r', ' ');
        if (line.Length <= maxChars)
        {
            return line;
        }

        var cut = char.IsHighSurrogate(line[maxChars - 1]) ? maxChars - 1 : maxChars;
        return line[..cut] + "...";
    }

    private static string SafeLabel(string text)
    {
        while (text.Contains("##", StringComparison.Ordinal))
        {
            text = text.Replace("##", "# #", StringComparison.Ordinal);
        }

        return text;
    }

    private static void DrawActiveWhisperIndicator(Configuration config, string target, int messageCount)
    {
        var color = ChannelDisplay.WhisperColor(target, config);

        var lineHeight = MathF.Max(ImGui.GetTextLineHeight(), ImGui.GetFrameHeight()) + 2f;
        using var indicatorColor = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(color.X, color.Y, color.Z, 0.16f))
            .Push(ImGuiCol.Border, new Vector4(color.X, color.Y, color.Z, 0.75f));
        using var indicatorRounding = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 4f);
        using var indicatorChild = ImRaii.Child("##activeWhisperIndicator", new Vector2(-1, lineHeight), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);

        var contentHeight = ImGui.GetContentRegionAvail().Y;
        var rowStartY = ImGui.GetCursorPosY();

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconText = FontAwesomeIcon.EnvelopeOpen.ToIconString();
            var iconHeight = ImGui.CalcTextSize(iconText).Y;
            ImGui.SetCursorPosY(rowStartY + (contentHeight - iconHeight) / 2f);
            ImGui.TextColored(color, iconText);
        }

        ImGui.SameLine();

        var countText = Loc.T("Compose.MessageCount", messageCount);
        var countWidth = ImGui.CalcTextSize(countText).X;
        var availableWidth = MathF.Max(0f, ImGui.GetContentRegionAvail().X - countWidth - ImGui.GetStyle().ItemSpacing.X);
        var displayTarget = target;
        var fullText = Loc.T("Whisper.ActiveIndicator", displayTarget);
        if (ImGui.CalcTextSize(fullText).X > availableWidth)
        {
            for (var len = target.Length - 1; len > 0; len--)
            {
                var candidate = target[..len] + "...";
                var candidateText = Loc.T("Whisper.ActiveIndicator", candidate);
                if (ImGui.CalcTextSize(candidateText).X <= availableWidth)
                {
                    displayTarget = candidate;
                    fullText = candidateText;
                    break;
                }
            }
        }

        var textHeight = ImGui.CalcTextSize(fullText).Y;
        ImGui.SetCursorPosY(rowStartY + (contentHeight - textHeight) / 2f);
        ImGui.TextColored(color, fullText);
        if (displayTarget != target && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Whisper.ActiveIndicator", target));
        }

        ImGui.SameLine();
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > countWidth)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - countWidth);
        }

        ImGui.SetCursorPosY(rowStartY + (contentHeight - ImGui.CalcTextSize(countText).Y) / 2f);
        ImGui.TextDisabled(countText);
    }

    private void DrawWhisperTarget(CharacterState state)
    {
        var currentTargetName = plugin.GetCurrentTargetPlayerName();
        using (ImRaii.Disabled(currentTargetName == null))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Crosshairs) && currentTargetName != null)
            {
                plugin.OpenWhisperTab(currentTargetName);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Whisper.UseTarget"));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Users))
        {
            ImGui.OpenPopup("##whisperSuggestions");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Whisper.Suggestions"));
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        var target = state.LastWhisperTarget;
        if (ImGui.InputTextWithHint("##whisperTargetInput", Loc.T("Whisper.TargetHint"), ref target, 100))
        {
            state.LastWhisperTarget = target;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Whisper.TargetLabel"));
        }

        using var suggestionsPopup = ImRaii.Popup("##whisperSuggestions");
        if (suggestionsPopup.Success)
        {
            var partyMembers = plugin.GetPartyMemberNames();
            var recents = state.RecentWhisperTargets;

            if (partyMembers.Count == 0 && recents.Count == 0)
            {
                ImGui.TextDisabled(Loc.T("Whisper.NoSuggestions"));
            }

            string? picked = null;
            if (partyMembers.Count > 0)
            {
                ImGui.TextDisabled(Loc.T("Whisper.SuggestionsParty"));
                using var partyId = ImRaii.PushId("party");
                foreach (var name in partyMembers)
                {
                    if (ImGui.Selectable(name))
                    {
                        picked = name;
                    }
                }
            }

            if (recents.Count > 0)
            {
                ImGui.TextDisabled(Loc.T("Whisper.SuggestionsRecent"));
                using var recentId = ImRaii.PushId("recent");
                foreach (var name in recents)
                {
                    if (ImGui.Selectable(name))
                    {
                        picked = name;
                    }
                }
            }

            if (picked != null)
            {
                plugin.OpenWhisperTab(picked);
                ImGui.CloseCurrentPopup();
            }
        }
    }

    private static Vector4 BlinkColor()
    {
        var pulse = (MathF.Sin(Environment.TickCount64 / 250f) + 1f) * 0.5f;
        var normal = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        return Vector4.Lerp(normal, SearchHighlightColor, pulse);
    }

    private const float TabStripWheelStepPx = 60f;

    private float SnapScrollToTabBoundary(float value)
    {
        var snapped = 0f;
        foreach (var offset in tabStripTabStartOffsets)
        {
            if (offset > value + 0.5f)
            {
                break;
            }

            snapped = offset;
        }

        return snapped;
    }

    private float NextTabBoundaryAfter(float value)
    {
        foreach (var offset in tabStripTabStartOffsets)
        {
            if (offset > value + 0.5f)
            {
                return offset;
            }
        }

        return value;
    }

    private float PrevTabBoundaryBefore(float value)
    {
        var result = 0f;
        foreach (var offset in tabStripTabStartOffsets)
        {
            if (offset >= value - 0.5f)
            {
                break;
            }

            result = offset;
        }

        return result;
    }

    private void DrawLogTabBar(Configuration config, CharacterState state)
    {
        var rowHeight = ImGui.GetFrameHeight();
        var rowOrigin = ImGui.GetCursorScreenPos();
        var rowWidth = ImGui.GetContentRegionAvail().X;
        var minimal = ModernStyle.MinimalEnabled;
        if (!minimal)
        {
            ImGui.GetWindowDrawList().AddRectFilled(
                rowOrigin,
                rowOrigin + new Vector2(rowWidth, rowHeight),
                ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, config.TabStripBackgroundOpacity * 0.35f)));

            C4tTheme.DrawLogoItem(plugin);

            var toolbarExpanded = config.ChatToolbarExpanded;
            if (DrawStripNavButton("##toolbarToggle", toolbarExpanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown))
            {
                config.ChatToolbarExpanded = !toolbarExpanded;
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(toolbarExpanded ? Loc.T("ChatLog.CollapseToolbar") : Loc.T("ChatLog.ExpandToolbar"));
            }

            ImGui.SameLine();
        }

        var arrowSize = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var moreWidth = minimal ? MinimalMoreButtonWidth() + spacing : 0f;
        var showNav = !minimal || config.TabStripWrap
            ? true
            : tabStripContentWidth - spacing > ImGui.GetContentRegionAvail().X - moreWidth + 0.5f;
        if (!showNav)
        {
            tabStripScrollRawTarget = 0f;
        }

        var stripWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X - moreWidth - (showNav ? (StripNavButtonWidth() + spacing) * 2f : 0f) - (minimal ? 0f : spacing));
        tabWrap = config.TabStripWrap;
        tabWrapRow = 0;
        tabWrapX = 0f;
        tabWrapWidth = stripWidth;
        tabWrapStep = arrowSize + MathF.Max(2f, ImGui.GetStyle().ItemSpacing.Y * 0.5f);
        tabWrapVisible = tabWrap ? Math.Clamp(tabStripRowCount, 1, Math.Max(1, config.TabStripMaxRows)) : 1;
        tabStripFirstRow = tabWrap ? Math.Clamp(tabStripFirstRow, 0, Math.Max(0, tabStripRowCount - tabWrapVisible)) : 0;
        var stripHeight = tabWrapVisible * arrowSize + (tabWrapVisible - 1) * (tabWrapStep - arrowSize);
        if (tabWrapVisible > 1 && !minimal)
        {
            ImGui.GetWindowDrawList().AddRectFilled(
                rowOrigin + new Vector2(0f, rowHeight),
                rowOrigin + new Vector2(rowWidth, stripHeight),
                ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, config.TabStripBackgroundOpacity * 0.35f)));
        }

        var lastTabStart = tabStripTabStartOffsets.Count > 0 ? tabStripTabStartOffsets[^1] : 0f;
        var maxScroll = MathF.Max(MathF.Max(0f, tabStripContentWidth - stripWidth), lastTabStart);
        tabStripScrollRawTarget = Math.Clamp(tabStripScrollRawTarget, 0f, maxScroll);
        tabStripScrollX = SnapScrollToTabBoundary(tabStripScrollRawTarget);

        if (showNav)
        using (ImRaii.Disabled(tabWrap ? tabStripFirstRow <= 0 : tabStripScrollX <= 0f))
        {
            if (DrawStripNavButton("##tabsLeft", tabWrap ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronLeft, unreadTabScrolledLeft ? SearchHighlightColor : null))
            {
                if (tabWrap)
                {
                    tabStripFirstRow = Math.Max(0, tabStripFirstRow - 1);
                }
                else
                {
                    tabStripScrollX = PrevTabBoundaryBefore(tabStripScrollX);
                    tabStripScrollRawTarget = tabStripScrollX;
                }
            }

            if (unreadTabScrolledLeft && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("ChatLog.UnreadTabScrolledOffScreen"));
            }
        }

        if (showNav)
        {
            ImGui.SameLine();
        }

        var stripMin = ImGui.GetCursorScreenPos();
        var tabsStripChild = ImRaii.Child("##logTabsStrip", new Vector2(stripWidth, stripHeight), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);

        if (TabDragHelper.DrawDropZone(stripWidth, stripHeight) is { } droppedOnMain)
        {
            if (Guid.TryParse(droppedOnMain, out var droppedTabId))
            {
                plugin.MoveTabToMainWindow(droppedTabId);
            }
            else
            {
                plugin.MoveWhisperToMainWindow(droppedOnMain);
            }
        }

        var tabsStripTextAlign = ImRaii.PushStyle(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.5f, 0.5f));

        var basePos = ImGui.GetCursorPos();
        var runningX = 0f;
        string? closedTarget = null;
        float? forceScrollTabStart = null;
        float? forceScrollTabEnd = null;
        int? forceRow = null;

        tabStripTabStartOffsets.Clear();
        var unreadOffScreenLeft = false;
        var unreadOffScreenRight = false;

        foreach (var tab in config.ChatTabs.ToArray())
        {
            if (plugin.IsTabInSecondaryWindow(tab.Id))
            {
                continue;
            }

            var fixedUnread = fixedTabUnreadCounts.GetValueOrDefault(tab.Id);
            var fixedImportant = fixedTabMentionCounts.GetValueOrDefault(tab.Id) > 0;
            var tabWidth = StripTabWidth(tab.Name, fixedUnread, fixedImportant, tab.Icon);
            tabStripTabStartOffsets.Add(runningX);
            var place = PlaceTab(runningX, tabWidth, stripWidth);

            if (tab.Id == pendingFixedTabForceSelect)
            {
                forceScrollTabStart = runningX;
                forceScrollTabEnd = runningX + tabWidth;
                forceRow = tabWrapRow;
            }

            if (fixedUnread > 0)
            {
                unreadOffScreenLeft |= place.Side < 0;
                unreadOffScreenRight |= place.Side > 0;
            }

            if (place.Visible)
            {
                var isSelected = string.IsNullOrEmpty(activeWhisperTabTarget) && !noviceNetworkTabActive && activeTabId == tab.Id;
                var tabSize = new Vector2(tabWidth, arrowSize);

                ImGui.SetCursorPos(basePos + place.Offset);
                var clicked = DrawStripTab(
                    tab.Name,
                    "##tab" + tab.Id,
                    isSelected,
                    tabSize,
                    fixedUnread,
                    fixedImportant,
                    null,
                    tab.BackgroundColor ?? (config.TabStripBackgroundColorEnabled ? config.TabStripBackgroundColor : (Vector4?)null),
                    config,
                    tab.Icon);

                if (!tab.PositionLocked)
                {
                    TabDragHelper.HandleHoverAndTearOff(tab.Id.ToString(), tab.Name, dropPos =>
                    {
                        if (!plugin.HasSecondaryWindow)
                        {
                            plugin.MoveTabToSecondaryWindow(tab.Id, dropPos);
                        }
                    });
                    if (TabDragHelper.DrawReorderTarget(tab.Id.ToString(), out var insertBefore) is { } droppedTabIdStr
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

            runningX += tabWidth + spacing;
        }

        if (NoviceNetworkService.IsConnected)
        {
            var noviceLabel = Loc.T("Channel.NoviceNetwork");
            var noviceTabWidth = StripTabWidth(noviceLabel, noviceNetworkUnread, false, FontAwesomeIcon.Seedling);
            tabStripTabStartOffsets.Add(runningX);
            var place = PlaceTab(runningX, noviceTabWidth, stripWidth);

            if (noviceNetworkUnread > 0)
            {
                unreadOffScreenLeft |= place.Side < 0;
                unreadOffScreenRight |= place.Side > 0;
            }

            if (place.Visible)
            {
                var isSelected = noviceNetworkTabActive;
                var tabSize = new Vector2(noviceTabWidth, arrowSize);

                ImGui.SetCursorPos(basePos + place.Offset);
                var clicked = DrawStripTab(noviceLabel, "##noviceNetworkTab", isSelected, tabSize, noviceNetworkUnread, false, null, null, config, FontAwesomeIcon.Seedling);

                if (clicked && !isSelected)
                {
                    EnterNoviceNetworkView(state);
                    noviceNetworkUnread = 0;
                }
            }

            runningX += noviceTabWidth + spacing;
        }
        else if (noviceNetworkTabActive)
        {
            noviceNetworkTabActive = false;
            noviceNetworkUnread = 0;
            ViewChanged?.Invoke();
        }

        foreach (var targetName in state.RecentWhisperTargets.ToArray())
        {
            if (plugin.IsWhisperInSecondaryWindow(targetName))
            {
                continue;
            }

            var whisperText = FirstName(targetName);
            var whisperUnread = whisperUnreadCounts.GetValueOrDefault(targetName);
            var tabWidth = StripTabWidth(whisperText, whisperUnread, false, FontAwesomeIcon.CommentDots);
            tabStripTabStartOffsets.Add(runningX);
            var place = PlaceTab(runningX, tabWidth, stripWidth);

            if (targetName == pendingTabForceSelect)
            {
                forceScrollTabStart = runningX;
                forceScrollTabEnd = runningX + tabWidth;
                forceRow = tabWrapRow;
            }

            if (whisperUnread > 0)
            {
                unreadOffScreenLeft |= place.Side < 0;
                unreadOffScreenRight |= place.Side > 0;
            }

            if (place.Visible)
            {
                var isSelected = activeWhisperTabTarget == targetName;
                var tabSize = new Vector2(tabWidth, arrowSize);

                ImGui.SetCursorPos(basePos + place.Offset);
                var whisperBg = config.WhisperTabBackgroundColours.TryGetValue(targetName, out var customBg)
                    ? customBg
                    : config.TabStripBackgroundColorEnabled ? config.TabStripBackgroundColor : (Vector4?)null;
                var blinking = whisperUnread > 0 && config.BlinkUnreadWhisperTabs;
                var clicked = DrawStripTab(whisperText, "##whisper" + targetName, isSelected, tabSize, whisperUnread, false, blinking ? BlinkColor() : null, whisperBg, config, FontAwesomeIcon.CommentDots);

                var locked = state.LockedWhisperTargets.Contains(targetName);
                if (!locked)
                {
                    TabDragHelper.HandleHoverAndTearOff(targetName, whisperText, dropPos =>
                    {
                        if (!plugin.HasSecondaryWindow)
                        {
                            plugin.MoveWhisperToSecondaryWindow(targetName, dropPos);
                        }
                    });
                    if (TabDragHelper.DrawReorderTarget(targetName, out var insertBefore) is { } droppedTargetName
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

                if (ImGui.IsItemHovered() && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                {
                    ImGui.SetTooltip(targetName);
                }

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

                if (DrawWhisperTabQuickEdit(state, targetName))
                {
                    closedTarget = targetName;
                }
            }

            runningX += tabWidth + spacing;
        }

        tabStripRowCount = tabWrap ? tabWrapRow + 1 : 1;
        if (tabWrap && forceRow is { } wantedRow && (wantedRow < tabStripFirstRow || wantedRow >= tabStripFirstRow + tabWrapVisible))
        {
            tabStripFirstRow = Math.Max(0, wantedRow - tabWrapVisible + 1);
        }

        if (!tabWrap && forceScrollTabStart is { } scrollStart && forceScrollTabEnd is { } scrollEnd
            && (scrollStart < tabStripScrollX || scrollEnd > tabStripScrollX + stripWidth))
        {
            tabStripScrollX = scrollStart;
            tabStripScrollRawTarget = tabStripScrollX;
        }

        tabStripContentWidth = runningX;
        unreadTabScrolledLeft = unreadOffScreenLeft;
        unreadTabScrolledRight = unreadOffScreenRight;

        var wheelMaxScroll = MathF.Max(MathF.Max(0f, tabStripContentWidth - stripWidth), tabStripTabStartOffsets.Count > 0 ? tabStripTabStartOffsets[^1] : 0f);

        if (tabWrap && config.TabStripWheelScrollEnabled && ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel is var rowWheel && rowWheel != 0f)
        {
            tabStripFirstRow = Math.Clamp(tabStripFirstRow - Math.Sign(rowWheel), 0, Math.Max(0, tabStripRowCount - tabWrapVisible));
        }
        else if (config.TabStripWheelScrollEnabled && showNav && ImGui.IsWindowHovered())
        {
            var wheel = ImGui.GetIO().MouseWheel;
            if (wheel != 0f)
            {
                tabStripScrollRawTarget = Math.Clamp(tabStripScrollRawTarget - wheel * TabStripWheelStepPx, 0f, wheelMaxScroll);
                tabStripScrollX = SnapScrollToTabBoundary(tabStripScrollRawTarget);
            }
        }

        tabsStripTextAlign.Dispose();
        tabsStripChild.Dispose();

        if (!tabWrap)
        {
            DrawStripEdgeFades(stripMin, new Vector2(stripWidth, arrowSize), tabStripScrollX > 0.5f, tabStripScrollX < wheelMaxScroll - 0.5f);
        }

        if (showNav)
        {
        ImGui.SameLine();
        using (ImRaii.Disabled(tabWrap ? tabStripFirstRow + tabWrapVisible >= tabStripRowCount : tabStripScrollX >= wheelMaxScroll))
        {
            if (DrawStripNavButton("##tabsRight", tabWrap ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, unreadTabScrolledRight ? SearchHighlightColor : null))
            {
                if (tabWrap)
                {
                    tabStripFirstRow = Math.Min(Math.Max(0, tabStripRowCount - tabWrapVisible), tabStripFirstRow + 1);
                }
                else
                {
                    tabStripScrollX = MathF.Min(wheelMaxScroll, NextTabBoundaryAfter(tabStripScrollX));
                    tabStripScrollRawTarget = tabStripScrollX;
                }
            }

            if (unreadTabScrolledRight && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("ChatLog.UnreadTabScrolledOffScreen"));
            }
        }
        }

        if (minimal)
        {
            DrawMinimalMoreButton(config, state, rowOrigin, rowWidth, stripHeight);
        }

        pendingTabForceSelect = null;
        pendingFixedTabForceSelect = null;

        if (closedTarget != null)
        {
            CloseWhisperTab(config, state, closedTarget);
        }
    }

    internal int WhisperUnreadFor(string fullName, string name) =>
        whisperUnreadCounts.GetValueOrDefault(fullName)
        + (string.Equals(fullName, name, StringComparison.OrdinalIgnoreCase) ? 0 : whisperUnreadCounts.GetValueOrDefault(name));

    internal void CloseWhisperTab(Configuration config, CharacterState state, string target)
    {
        state.RecentWhisperTargets.Remove(target);
        whisperUnreadCounts.Remove(target);

        if (activeWhisperTabTarget == target)
        {
            if (config.ChatTabs.Count > 0)
            {
                SwitchToFixedTab(config, state, config.ChatTabs[0]);
            }
            else
            {
                activeWhisperTabTarget = string.Empty;
                activeTabId = Guid.Empty;
            }
        }

        plugin.SaveConfiguration();
        ViewChanged?.Invoke();
    }

    private const float StripTabBadgeGap = 6f;

    private static string UnreadLabel(int count, bool important) =>
        (important ? "@" : string.Empty) + (count > 99 ? "99+" : count.ToString());

    private static float UnreadPillWidth(int count, bool important) =>
        ImGui.CalcTextSize(UnreadLabel(count, important)).X * 0.85f + 10f;

    internal static float StripTabWidth(string label, int unread, bool important, FontAwesomeIcon? icon = null)
    {
        var width = ImGui.CalcTextSize(label).X + (ImGui.GetStyle().FramePadding.X * 2.5f);
        if (icon != null)
        {
            width += TabIconPicker.IconWidth(icon) + StripTabIconGap;
        }

        if (unread > 0)
        {
            width += UnreadPillWidth(unread, important) + StripTabBadgeGap;
        }

        return width;
    }

    private const float StripTabIconGap = 6f;

    private static string IconGutter(string label, FontAwesomeIcon? icon) =>
        icon == null ? label : new string(' ', (int)MathF.Ceiling(ImGui.GetFontSize() * 1.45f / MathF.Max(1f, ImGui.CalcTextSize(" ").X))) + label;

    private static void DrawMenuIcon(FontAwesomeIcon? icon, Vector2 min, Vector2 max, Vector4 color)
    {
        if (icon is not { } glyph)
        {
            return;
        }

        var text = glyph.ToIconString();
        var size = ImGui.GetFontSize() * 0.9f;
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            glyphSize = ImGui.CalcTextSize(text) * (size / ImGui.GetFontSize());
        }

        var slot = ImGui.GetFontSize() * 1.2f;
        var pos = new Vector2(min.X + ((slot - glyphSize.X) / 2f), min.Y + ((max.Y - min.Y - glyphSize.Y) / 2f));
        ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, size, pos, ImGui.GetColorU32(color), text);
    }

    internal static void DrawMenuSectionHeader(string label, FontAwesomeIcon icon, Configuration config)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Separator();
        var accent = C4tTheme.ActiveMarkerColor(config);
        var min = ImGui.GetCursorScreenPos();
        var height = ImGui.GetTextLineHeight();
        using (ImRaii.PushColor(ImGuiCol.Text, accent with { W = 0.85f }))
        {
            ImGui.TextUnformatted(IconGutter(label.ToUpperInvariant(), icon));
        }

        DrawMenuIcon(icon, min, min + new Vector2(0f, height), accent with { W = 0.85f });
        ImGui.Dummy(new Vector2(1f, 1f * scale));
    }

    internal static ImRaii.MenuDisposable AccentMenu(string label, Configuration config, FontAwesomeIcon? icon = null)
    {
        var accent = C4tTheme.ActiveMarkerColor(config);
        var drawList = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight());
        ImRaii.MenuDisposable menu;
        using (ImRaii.PushColor(ImGuiCol.HeaderHovered, accent with { W = 0.16f })
                   .Push(ImGuiCol.HeaderActive, accent with { W = 0.3f })
                   .Push(ImGuiCol.Header, accent with { W = 0.16f }))
        {
            menu = ImRaii.Menu(IconGutter(label, icon));
        }

        DrawMenuIcon(icon, min, max, accent);

        var pad = new Vector2(3f, 1f + (ImGui.GetStyle().ItemSpacing.Y / 2f)) * ImGuiHelpers.GlobalScale;
        if (menu.Success || ImGui.IsMouseHoveringRect(min - pad, max + pad))
        {
            drawList.AddRect(min - pad, max + pad, ImGui.GetColorU32(accent with { W = 0.85f }), 4f * ImGuiHelpers.GlobalScale, ImDrawFlags.None, 1.5f * ImGuiHelpers.GlobalScale);
        }

        return menu;
    }

    internal static bool AccentMenuItem(string label, bool check, Configuration config)
    {
        var accent = C4tTheme.ActiveMarkerColor(config);
        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.HeaderHovered, accent with { W = 0.16f })
                   .Push(ImGuiCol.HeaderActive, accent with { W = 0.3f }))
        {
            clicked = ImGui.MenuItem(label, string.Empty, check);
        }

        if (ImGui.IsItemHovered())
        {
            var pad = new Vector2(3f, 1f) * ImGuiHelpers.GlobalScale;
            ImGui.GetWindowDrawList().AddRect(
                ImGui.GetItemRectMin() - pad,
                ImGui.GetItemRectMax() + pad,
                ImGui.GetColorU32(accent with { W = 0.85f }),
                4f * ImGuiHelpers.GlobalScale,
                ImDrawFlags.None,
                1.5f * ImGuiHelpers.GlobalScale);
        }

        return clicked;
    }

    internal static bool MenuItem(string label, Configuration config, Vector4? textColor = null, bool selected = false, FontAwesomeIcon? icon = null)
    {
        var accent = C4tTheme.ActiveMarkerColor(config);
        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.HeaderHovered, accent with { W = 0.16f })
                   .Push(ImGuiCol.HeaderActive, accent with { W = 0.3f })
                   .Push(ImGuiCol.Header, accent with { W = 0.12f }))
        using (ImRaii.PushColor(ImGuiCol.Text, textColor ?? Vector4.Zero, textColor != null))
        {
            clicked = ImGui.Selectable(IconGutter(label, icon), selected);
        }

        DrawMenuIcon(icon, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), textColor ?? accent);

        if (ImGui.IsItemHovered())
        {
            var pad = new Vector2(3f, 1f) * ImGuiHelpers.GlobalScale;
            ImGui.GetWindowDrawList().AddRect(
                ImGui.GetItemRectMin() - pad,
                ImGui.GetItemRectMax() + pad,
                ImGui.GetColorU32(accent with { W = 0.85f }),
                4f * ImGuiHelpers.GlobalScale,
                ImDrawFlags.None,
                1.5f * ImGuiHelpers.GlobalScale);
        }

        return clicked;
    }

    private void DrawStripEdgeFades(Vector2 min, Vector2 size, bool left, bool right)
    {
        if (!left && !right)
        {
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var fadeWidth = 22f * ImGuiHelpers.GlobalScale;
        var bg = ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg] with { W = Math.Clamp(currentOpacity, 0.35f, 1f) };
        var solid = ImGui.GetColorU32(bg);
        var clear = ImGui.GetColorU32(bg with { W = 0f });
        if (left)
        {
            drawList.AddRectFilledMultiColor(min, min + new Vector2(fadeWidth, size.Y), solid, clear, clear, solid);
        }

        if (right)
        {
            var start = new Vector2(min.X + size.X - fadeWidth, min.Y);
            drawList.AddRectFilledMultiColor(start, min + size, clear, solid, solid, clear);
        }
    }

    private static float StripNavButtonWidth() => ImGui.GetFrameHeight() * 0.9f;

    private static bool DrawStripNavButton(string id, FontAwesomeIcon icon, Vector4? color = null) =>
        DrawFlatIconButton(id, icon, color, StripNavButtonWidth(), 0.75f);

    internal static bool DrawFlatIconButton(string id, FontAwesomeIcon icon, Vector4? color, float width, float iconScale)
    {
        var size = new Vector2(width, ImGui.GetFrameHeight());
        var min = ImGui.GetCursorScreenPos();
        bool pressed;
        using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero)
                   .Push(ImGuiCol.ButtonHovered, new Vector4(1f, 1f, 1f, 0.08f))
                   .Push(ImGuiCol.ButtonActive, new Vector4(1f, 1f, 1f, 0.14f)))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, ModernStyle.Enabled ? size.Y * 0.5f : (ModernStyle.MinimalEnabled ? 3f : 6f) * ImGuiHelpers.GlobalScale)
                   .Push(ImGuiStyleVar.FrameBorderSize, 0f))
        {
            pressed = ImGui.Button(id, size);
        }

        var hovered = ImGui.IsItemHovered();
        var style = ImGui.GetStyle();
        var baseColor = color ?? style.Colors[(int)ImGuiCol.Text];
        var iconColor = hovered ? baseColor : baseColor with { W = baseColor.W * (color != null ? 0.9f : 0.62f) };
        var glyph = icon.ToIconString();
        var fontSize = ImGui.GetFontSize() * iconScale;
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            glyphSize = ImGui.CalcTextSize(glyph) * iconScale;
        }

        ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, fontSize, min + ((size - glyphSize) / 2f), ImGui.GetColorU32(iconColor), glyph);
        return pressed;
    }

    internal static bool DrawStripTab(string label, string id, bool selected, Vector2 size, int unread, bool important, Vector4? textColor, Vector4? background, Configuration config, FontAwesomeIcon? icon = null)
    {
        var drawList = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max);
        var accent = C4tTheme.ActiveMarkerColor(config);
        var modern = ModernStyle.On(config);
        if (ModernStyle.Minimal(config))
        {
            return DrawMinimalStripTab(label, id, selected, size, unread, important, textColor, background, config, icon, min, max, hovered, accent);
        }

        var rounding = 5f * ImGuiHelpers.GlobalScale;
        var corners = ImDrawFlags.RoundCornersTop;
        var shapeMin = min;
        var shapeMax = max;
        if (modern)
        {
            var shrink = MathF.Min(2f * ImGuiHelpers.GlobalScale, size.Y * 0.1f);
            shapeMin = min + new Vector2(0f, shrink);
            shapeMax = max - new Vector2(0f, shrink);
            rounding = (shapeMax.Y - shapeMin.Y) * 0.5f;
            corners = ImDrawFlags.RoundCornersAll;
        }

        if (background is { } custom)
        {
            drawList.AddRectFilled(shapeMin, shapeMax, ImGui.GetColorU32(custom), rounding, corners);
        }

        if (unread > 0 && !selected && textColor != null)
        {
            var pulse = (MathF.Sin(Environment.TickCount64 / 260f) + 1f) * 0.5f;
            drawList.AddRectFilled(shapeMin, shapeMax, ImGui.GetColorU32(accent with { W = 0.10f + (0.22f * pulse) }), rounding, corners);
            drawList.AddRect(shapeMin, shapeMax, ImGui.GetColorU32(accent with { W = 0.35f + (0.6f * pulse) }), rounding, corners, 1.5f * ImGuiHelpers.GlobalScale);
        }

        if (selected && modern)
        {
            drawList.AddRectFilled(shapeMin, shapeMax, ImGui.GetColorU32(accent with { W = 0.26f }), rounding, corners);
            drawList.AddRect(shapeMin, shapeMax, ImGui.GetColorU32(accent with { W = 0.55f }), rounding, corners, 1f * ImGuiHelpers.GlobalScale);
        }
        else if (selected)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = 0.22f }), rounding, ImDrawFlags.RoundCornersTop);
            drawList.AddRectFilled(new Vector2(min.X, max.Y - (2f * ImGuiHelpers.GlobalScale)), max, ImGui.GetColorU32(accent));
        }
        else if (hovered)
        {
            drawList.AddRectFilled(shapeMin, shapeMax, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, modern ? 0.07f : 0.06f)), rounding, corners);
        }

        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Header, Vector4.Zero)
                   .Push(ImGuiCol.HeaderHovered, Vector4.Zero)
                   .Push(ImGuiCol.HeaderActive, new Vector4(1f, 1f, 1f, 0.04f)))
        {
            clicked = ImGui.Selectable(id, selected, ImGuiSelectableFlags.None, size);
        }

        var style = ImGui.GetStyle();
        var color = textColor ?? (selected || hovered ? style.Colors[(int)ImGuiCol.Text] : style.Colors[(int)ImGuiCol.TextDisabled]);
        var textSize = ImGui.CalcTextSize(label);
        var x = min.X + (style.FramePadding.X * 1.25f);
        var y = min.Y + ((size.Y - textSize.Y) / 2f);
        if (icon is { } tabIcon)
        {
            var iconColor = selected ? C4tTheme.ActiveMarkerColor(config) : color;
            TabIconPicker.DrawIcon(drawList, tabIcon, new Vector2(x, y), textSize.Y, ImGui.GetColorU32(iconColor));
            x += TabIconPicker.IconWidth(tabIcon) + StripTabIconGap;
        }

        drawList.AddText(new Vector2(x, y), ImGui.GetColorU32(color), label);

        if (unread > 0)
        {
            var text = UnreadLabel(unread, important);
            var fontSize = ImGui.GetFontSize() * 0.85f;
            var pillTextSize = ImGui.CalcTextSize(text) * 0.85f;
            var pillMin = new Vector2(x + textSize.X + StripTabBadgeGap, min.Y + ((size.Y - pillTextSize.Y - 2f) / 2f));
            var pillMax = pillMin + new Vector2(UnreadPillWidth(unread, important), pillTextSize.Y + 2f);
            var fill = important ? new Vector4(0.95f, 0.68f, 0.12f, 1f) : accent;
            var ink = important || C4tTheme.IsActive(config) ? new Vector4(0.08f, 0.04f, 0.1f, 1f) : new Vector4(1f, 1f, 1f, 1f);
            drawList.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(fill), (pillMax.Y - pillMin.Y) / 2f);
            drawList.AddText(ImGui.GetFont(), fontSize, new Vector2(pillMin.X + 5f, pillMin.Y + 1f), ImGui.GetColorU32(ink), text);
        }

        return clicked;
    }

    internal static void DrawTabBackgroundFill(Vector4? color, Vector2 size)
    {
        if (color is not { } fill)
        {
            return;
        }

        var min = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(min, min + size, ImGui.GetColorU32(fill), ImGui.GetStyle().FrameRounding);
    }

    private const float ActiveTabUnderlineThickness = 2.5f;

    internal static void DrawActiveTabUnderline(bool isSelected, Configuration config)
    {
        if (!isSelected)
        {
            return;
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddRectFilled(
            new Vector2(min.X, max.Y - ActiveTabUnderlineThickness),
            new Vector2(max.X, max.Y),
            ImGui.GetColorU32(C4tTheme.ActiveMarkerColor(config)));
    }

    internal static void OpenUrl(string url, Plugin plugin)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            plugin.Log.Warning(ex, $"[C4TChat] Konnte Link nicht oeffnen: {url}");
        }
    }

    internal void SwitchToFixedTab(Configuration config, CharacterState state, ChatTab newTab)
    {
        if (string.IsNullOrEmpty(activeWhisperTabTarget))
        {
            SaveChannelSelection(config.ChatTabs.Find(t => t.Id == activeTabId), state);
        }

        activeTabId = newTab.Id;
        activeWhisperTabTarget = string.Empty;

        noviceNetworkTabActive = false;

        LoadChannelSelection(newTab, state);
        SaveLastActiveView(state, tabId: newTab.Id);
        ViewChanged?.Invoke();
    }

    private void SaveLastActiveView(CharacterState state, Guid? tabId = null, string? whisperTarget = null, bool noviceNetwork = false)
    {
        state.LastActiveTabId = tabId;
        state.LastActiveWhisperTarget = whisperTarget;
        state.LastActiveNoviceNetwork = noviceNetwork;
        plugin.SaveConfiguration();
    }

    private void RestoreLastActiveView(Configuration config, CharacterState state)
    {
        forceScrollToBottomOnNextViewChange = true;

        lastViewKey = string.Empty;

        if (!string.IsNullOrEmpty(state.LastActiveWhisperTarget))
        {
            var target = plugin.RememberWhisperTarget(state, state.LastActiveWhisperTarget);
            activeTabId = Guid.Empty;
            activeWhisperTabTarget = target;
            pendingTabForceSelect = target;
            noviceNetworkTabActive = false;
            PreloadWhisperHistoryForFirstView(target);
            ViewChanged?.Invoke();
            return;
        }

        if (state.LastActiveNoviceNetwork && NoviceNetworkService.IsConnected)
        {
            activeTabId = Guid.Empty;
            activeWhisperTabTarget = string.Empty;
            noviceNetworkTabActive = true;
            ViewChanged?.Invoke();
            return;
        }

        if (state.LastActiveTabId is { } tabId && config.ChatTabs.Find(t => t.Id == tabId) is { } tab)
        {
            activeTabId = tab.Id;
            activeWhisperTabTarget = string.Empty;
            noviceNetworkTabActive = false;
            pendingFixedTabForceSelect = tab.Id;
            LoadChannelSelection(tab, state);
            ViewChanged?.Invoke();
        }
    }

    private static void SaveChannelSelection(ChatTab? tab, CharacterState state)
    {
        if (tab == null)
        {
            return;
        }

        tab.LastChannel = state.LastChannel;
        tab.LinkshellNumber = state.LinkshellNumber;
        tab.CrossWorldLinkshellNumber = state.CrossWorldLinkshellNumber;
        tab.LastWhisperTarget = state.LastWhisperTarget;
    }

    private static void LoadChannelSelection(ChatTab tab, CharacterState state)
    {
        state.LastChannel = tab.LastChannel;
        state.LinkshellNumber = tab.LinkshellNumber;
        state.CrossWorldLinkshellNumber = tab.CrossWorldLinkshellNumber;
        state.LastWhisperTarget = tab.LastWhisperTarget;
    }

    private string? bannerTabKey;
    private string bannerSender = string.Empty;
    private string bannerText = string.Empty;
    private bool bannerVisible;
    private long bannerShownAt;

    internal void ShowWhisperBanner(string? tabKey, string sender, string text)
    {
        if (!plugin.Configuration.WhisperBannerEnabled && tabKey != null)
        {
            return;
        }

        bannerTabKey = tabKey;
        bannerSender = sender;
        bannerText = text.ReplaceLineEndings(" ");
        bannerVisible = true;
        bannerShownAt = Environment.TickCount64;
    }

    private void DrawWhisperBanner(Configuration config, CharacterState state)
    {
        if (!bannerVisible)
        {
            return;
        }

        if (bannerTabKey != null && (activeWhisperTabTarget == bannerTabKey || whisperUnreadCounts.GetValueOrDefault(bannerTabKey) == 0))
        {
            bannerVisible = false;
            return;
        }

        if (bannerTabKey == null && Environment.TickCount64 - bannerShownAt > 8000)
        {
            bannerVisible = false;
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var accent = C4tTheme.ActiveMarkerColor(config);
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetTextLineHeight() + (8f * scale);
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(width, height);
        var age = (Environment.TickCount64 - bannerShownAt) / 1000f;
        var pulse = age < 4f ? (MathF.Sin(age * 6f) + 1f) * 0.5f : 0.35f;
        var drawList = ImGui.GetWindowDrawList();
        var rounding = 5f * scale;
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = 0.16f + (0.14f * pulse) }), rounding);
        drawList.AddRect(min, max, ImGui.GetColorU32(accent with { W = 0.55f + (0.45f * pulse) }), rounding, ImDrawFlags.None, 1.5f * scale);
        drawList.AddRectFilled(min, new Vector2(min.X + (3f * scale), max.Y), ImGui.GetColorU32(accent), rounding, ImDrawFlags.RoundCornersLeft);

        var closeSize = height;
        var clicked = ImGui.InvisibleButton("##whisperBanner", new Vector2(MathF.Max(1f, width - closeSize), height));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.05f)), rounding);
        }

        var textY = min.Y + ((height - ImGui.GetTextLineHeight()) / 2f);
        var x = min.X + (10f * scale);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.CommentDots.ToIconString();
            drawList.AddText(new Vector2(x, textY), ImGui.GetColorU32(accent), glyph);
            x += ImGui.CalcTextSize(glyph).X + (7f * scale);
        }

        var title = Loc.T("WhisperBanner.From", bannerSender);
        drawList.AddText(new Vector2(x, textY), ImGui.GetColorU32(accent), title);
        x += ImGui.CalcTextSize(title).X + (8f * scale);
        var available = max.X - closeSize - x - (6f * scale);
        if (available > 20f * scale)
        {
            var preview = bannerText;
            if (ImGui.CalcTextSize(preview).X > available)
            {
                while (preview.Length > 1 && ImGui.CalcTextSize(preview + "...").X > available)
                {
                    preview = preview[..^1];
                }

                preview += "...";
            }

            drawList.AddText(new Vector2(x, textY), ImGui.GetColorU32(ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), preview);
        }

        if (hovered)
        {
            ImGui.SetTooltip(Loc.T("WhisperBanner.Open"));
        }

        if (clicked)
        {
            bannerVisible = false;
            if (bannerTabKey != null)
            {
                EnterWhisperView(config, state, bannerTabKey);
                whisperUnreadCounts.Remove(bannerTabKey);
                plugin.SaveConfiguration();
            }
        }

        ImGui.SameLine(0f, 0f);
        var closeMin = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("##whisperBannerClose", new Vector2(closeSize, height)))
        {
            bannerVisible = false;
        }

        var closeHovered = ImGui.IsItemHovered();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.Times.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            drawList.AddText(closeMin + ((new Vector2(closeSize, height) - glyphSize) / 2f), ImGui.GetColorU32(closeHovered ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]), glyph);
        }

        ImGui.Dummy(new Vector2(0f, 2f * scale));
    }

    internal void EnterWhisperView(Configuration config, CharacterState state, string target)
    {
        if (string.IsNullOrEmpty(activeWhisperTabTarget))
        {
            SaveChannelSelection(config.ChatTabs.Find(t => t.Id == activeTabId), state);
        }

        var resolvedTarget = plugin.RememberWhisperTarget(state, target);

        state.LastWhisperTarget = resolvedTarget;
        state.LastChannel = ChatChannel.Whisper;
        activeWhisperTabTarget = resolvedTarget;
        pendingTabForceSelect = resolvedTarget;

        PreloadWhisperHistoryForFirstView(resolvedTarget);

        noviceNetworkTabActive = false;

        SaveLastActiveView(state, whisperTarget: resolvedTarget);
        ViewChanged?.Invoke();
    }

    internal void EnterNoviceNetworkView(CharacterState state)
    {
        activeWhisperTabTarget = string.Empty;
        noviceNetworkTabActive = true;
        SaveLastActiveView(state, noviceNetwork: true);
        ViewChanged?.Invoke();
    }

    private void DrawFixedTabQuickEdit(ChatTab tab)
    {
        using var popup = ImRaii.ContextPopupItem("##tabQuickEdit" + tab.Id);
        if (!popup.Success)
        {
            return;
        }

        DrawFixedTabQuickEditItems(tab);
    }

    private void DrawWindowLockCheckbox(bool secondary, string id)
    {
        if (secondary)
        {
            WindowLock.DrawCheckbox(plugin, WindowLock.Secondary, id);
        }
        else
        {
            var lockPosition = plugin.Configuration.ChatWindowLockPosition;
            if (ImGui.Checkbox(Loc.T("Window.LockCheckbox") + "##windowLock" + id, ref lockPosition))
            {
                plugin.Configuration.ChatWindowLockPosition = lockPosition;
                plugin.SaveConfiguration();
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Window.LockTooltip"));
        }
    }

    internal void DrawFixedTabQuickEditItems(ChatTab tab)
    {
        ImGui.SetNextItemWidth(160);
        var name = tab.Name;
        if (ImGui.InputText(Loc.T("Tabs.NameLabel") + "##rename" + tab.Id, ref name, 60))
        {
            tab.Name = name;
            plugin.SaveConfiguration();
        }

        TabIconPicker.DrawMenu(tab, plugin);

        var locked = tab.PositionLocked;
        if (ImGui.Checkbox(Loc.T("Tabs.PositionLocked") + "##lock" + tab.Id, ref locked))
        {
            tab.PositionLocked = locked;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.PositionLockedTooltip"));
        }

        DrawWindowLockCheckbox(plugin.IsTabInSecondaryWindow(tab.Id), "tab" + tab.Id);

        if (plugin.Configuration.SplitViewEnabled)
        {
            var isSplit = plugin.Configuration.SplitViewTabId == tab.Id;
            if (ImGui.Checkbox(Loc.T("Split.ShowRight") + "##split" + tab.Id, ref isSplit))
            {
                plugin.Configuration.SplitViewTabId = isSplit ? tab.Id : null;
                plugin.SaveConfiguration();
            }
        }

        DrawTabNotifyModeCombo(tab);

        DrawTabChannelMenu(tab);

        var showTimestamps = tab.ShowTimestamps;
        if (ImGui.Checkbox(Loc.T("Tabs.ShowTimestamps") + "##timestamps" + tab.Id, ref showTimestamps))
        {
            tab.ShowTimestamps = showTimestamps;
            plugin.InvalidateChatLayout();
            plugin.SaveConfiguration();
        }

        var discordMode = tab.DiscordMode;
        var messengerStyle = tab.MessengerStyle;
        if (DrawMessengerViewControls(tab.Id.ToString(), Loc.T("Tabs.DiscordMode"), plugin.Configuration, ref discordMode, ref messengerStyle, true))
        {
            tab.DiscordMode = discordMode;
            tab.MessengerStyle = messengerStyle;
            plugin.InvalidateChatLayout();
            plugin.SaveConfiguration();
        }

        var showMedia = tab.ShowMedia;
        if (DrawMediaCheckbox("##media" + tab.Id, ref showMedia))
        {
            tab.ShowMedia = showMedia;
            plugin.InvalidateChatLayout();
            plugin.SaveConfiguration();
        }

        var group = plugin.Configuration.GroupConsecutiveMessages;
        if (ImGui.Checkbox(Loc.T("Tabs.GroupMessages") + "##group" + tab.Id, ref group))
        {
            plugin.Configuration.GroupConsecutiveMessages = group;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.GroupMessagesTooltip"));
        }

        var tabBg = tab.BackgroundColor ?? plugin.Configuration.TabStripBackgroundColor;
        ImGui.SetNextItemWidth(160);
        if (ImGui.ColorEdit4(Loc.T("Tabs.BackgroundColorLabel") + "##tabBg" + tab.Id, ref tabBg))
        {
            tab.BackgroundColor = tabBg;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.UndoAlt))
        {
            tab.BackgroundColor = null;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Settings.ColorsResetRow"));
        }
    }

    internal void DrawTabNotifyModeCombo(ChatTab tab)
    {
        ImGui.SetNextItemWidth(160);
        using (var combo = ImRaii.Combo(Loc.T("Tabs.NotifyMode") + "##notify" + tab.Id, NotifyModeName(tab.NotifyMode)))
        {
            if (combo.Success)
            {
                foreach (var mode in new[] { TabNotifyMode.All, TabNotifyMode.MentionsOnly, TabNotifyMode.Never })
                {
                    if (ImGui.Selectable(NotifyModeName(mode), tab.NotifyMode == mode))
                    {
                        tab.NotifyMode = mode;
                        fixedTabUnreadCounts.Remove(tab.Id);
                        fixedTabMentionCounts.Remove(tab.Id);
                        plugin.SaveConfiguration();
                    }
                }
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.NotifyModeTooltip"));
        }
    }

    internal static string NotifyModeName(TabNotifyMode mode) => mode switch
    {
        TabNotifyMode.MentionsOnly => Loc.T("Tabs.NotifyMentions"),
        TabNotifyMode.Never => Loc.T("Tabs.NotifyNever"),
        _ => Loc.T("Tabs.NotifyAll"),
    };

    private void DrawTabChannelMenu(ChatTab tab)
    {
        using var menu = AccentMenu(Loc.T("Tabs.ChannelsMenu", tab.IncludedChannels.Count) + "##channels" + tab.Id, plugin.Configuration, icon: FontAwesomeIcon.ListUl);
        if (!menu.Success)
        {
            return;
        }

        foreach (var group in ChannelDisplay.AllGroups)
        {
            using var groupMenu = AccentMenu(ChannelDisplay.GroupName(group) + "##group" + group, plugin.Configuration);
            if (!groupMenu.Success)
            {
                continue;
            }

            foreach (var category in ChannelDisplay.AllCategories)
            {
                if (ChannelDisplay.GroupOf(category) != group)
                {
                    continue;
                }

                var included = tab.IncludedChannels.Contains(category);
                bool toggled;
                using (ImRaii.PushColor(ImGuiCol.Text, ChannelDisplay.Color(category, plugin.Configuration)))
                {
                    toggled = AccentMenuItem(ChannelDisplay.CategoryName(category) + "##menuCat" + category, included, plugin.Configuration);
                }

                if (toggled)
                {
                    if (included)
                    {
                        tab.IncludedChannels.Remove(category);
                    }
                    else
                    {
                        tab.IncludedChannels.Add(category);
                    }

                    plugin.SaveConfiguration();
                }

                if (category == ChatCategory.Linkshell && tab.IncludedChannels.Contains(category))
                {
                    DrawLinkshellMenuItems(NativeChannels.AllSlots(NativeChannels.GetExistingLinkshells()), tab.IncludedLinkshellNumbers, "LS");
                }
                else if (category == ChatCategory.CrossWorldLinkshell && tab.IncludedChannels.Contains(category))
                {
                    DrawLinkshellMenuItems(NativeChannels.AllSlots(NativeChannels.GetExistingCrossWorldLinkshells()), tab.IncludedCrossWorldLinkshellNumbers, "CW");
                }
            }
        }

        ImGui.Separator();
        if (AccentMenuItem(Loc.T("Tabs.ChannelsMoreSettings"), false, plugin.Configuration))
        {
            plugin.OpenSettingsPage(SettingsPage.Tabs);
        }
    }

    private void DrawLinkshellMenuItems(List<(int Number, string Name)> slots, HashSet<int> included, string prefix)
    {
        using var indent = ImRaii.PushIndent();
        foreach (var (number, name) in slots)
        {
            var label = name.Length > 0 ? $"{prefix}{number}: {name}" : $"{prefix}{number}";
            var isChecked = included.Count == 0 || included.Contains(number);
            if (AccentMenuItem(label + "##menu" + prefix + number, isChecked, plugin.Configuration))
            {
                if (included.Count == 0)
                {
                    foreach (var (existing, _) in slots)
                    {
                        included.Add(existing);
                    }
                }

                if (isChecked)
                {
                    included.Remove(number);
                }
                else
                {
                    included.Add(number);
                }

                plugin.SaveConfiguration();
            }
        }
    }

    private ChatLogEntry? LastIncomingWhisper(string name, string? world)
    {
        var entries = plugin.ChatLog.Snapshot();
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            if (e.ChatType == XivChatType.TellIncoming && string.Equals(e.Sender, name, StringComparison.OrdinalIgnoreCase)
                && (world == null || e.SenderWorld == null || string.Equals(e.SenderWorld, world, StringComparison.OrdinalIgnoreCase)))
            {
                return e;
            }
        }

        return null;
    }

    private bool DrawWhisperTabQuickEdit(CharacterState state, string targetName)
    {
        using var popup = ImRaii.ContextPopupItem("##whisperTabQuickEdit" + targetName);
        if (!popup.Success)
        {
            return false;
        }

        return DrawWhisperTabQuickEditItems(state, targetName);
    }

    internal bool DrawWhisperTabQuickEditItems(CharacterState state, string targetName)
    {
        var closeRequested = false;
        if (MenuItem(Loc.T("Tabs.CloseConversation") + "##closeWhisper" + targetName, plugin.Configuration, icon: FontAwesomeIcon.Times))
        {
            closeRequested = true;
            ImGui.CloseCurrentPopup();
        }

        ImGui.Separator();
        var at = targetName.IndexOf('@');
        var playerName = at > 0 ? targetName[..at] : targetName;
        string? playerWorld = at > 0 ? targetName[(at + 1)..] : null;
        if (LastIncomingWhisper(playerName, playerWorld) is { } lastEntry)
        {
            DrawPlayerMenuItems(lastEntry, plugin.Configuration);
            ImGui.Separator();
        }

        if (MenuItem(Loc.T("ChatLog.AddToBlacklistAction") + "##blistWhisper" + targetName, plugin.Configuration, icon: FontAwesomeIcon.Ban))
        {
            plugin.AddToBlacklist(playerName, playerWorld);
        }

        if (MenuItem(Loc.T("Report.Action") + "##reportWhisper" + targetName, plugin.Configuration, icon: FontAwesomeIcon.Flag))
        {
            plugin.OpenReport(playerName, playerWorld, LastIncomingWhisper(playerName, playerWorld)?.Text);
        }

        ImGui.Separator();

        DrawWindowLockCheckbox(plugin.IsWhisperInSecondaryWindow(targetName), "whisper" + targetName);
        var locked = state.LockedWhisperTargets.Contains(targetName);
        if (ImGui.Checkbox(Loc.T("Tabs.PositionLocked") + "##lockWhisper" + targetName, ref locked))
        {
            if (locked)
            {
                state.LockedWhisperTargets.Add(targetName);
            }
            else
            {
                state.LockedWhisperTargets.Remove(targetName);
            }

            plugin.SaveConfiguration();
        }

        var muted = state.MutedWhisperTargets.Contains(targetName);
        if (ImGui.Checkbox(Loc.T("Tabs.Muted") + "##muteWhisper" + targetName, ref muted))
        {
            if (muted)
            {
                state.MutedWhisperTargets.Add(targetName);
            }
            else
            {
                state.MutedWhisperTargets.Remove(targetName);
            }

            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.MutedTooltip"));
        }

        var config = plugin.Configuration;

        var discordWhispers = config.DiscordModeWhispers;
        var whisperStyle = config.WhisperMessengerStyle;
        if (DrawMessengerViewControls("whisper" + targetName, Loc.T("Tabs.DiscordModeWhispers"), config, ref discordWhispers, ref whisperStyle, true))
        {
            config.DiscordModeWhispers = discordWhispers;
            config.WhisperMessengerStyle = whisperStyle;
            plugin.InvalidateChatLayout();
            plugin.SaveConfiguration();
        }

        var whisperMedia = !config.WhisperMediaHidden.Contains(targetName);
        if (DrawMediaCheckbox("##mediaWhisper" + targetName, ref whisperMedia))
        {
            if (whisperMedia)
            {
                config.WhisperMediaHidden.Remove(targetName);
            }
            else
            {
                config.WhisperMediaHidden.Add(targetName);
            }

            plugin.InvalidateChatLayout();
            plugin.SaveConfiguration();
        }

        var color = ChannelDisplay.WhisperColor(targetName, config);
        ImGui.SetNextItemWidth(160);
        if (ImGui.ColorEdit4(Loc.T("Tabs.WhisperColorLabel") + "##whisperColor" + targetName, ref color))
        {
            config.WhisperColours[targetName] = color;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton("resetWhisperColor" + targetName, FontAwesomeIcon.UndoAlt))
        {
            config.WhisperColours.Remove(targetName);
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Settings.ColorsResetRow"));
        }

        var tabBg = config.WhisperTabBackgroundColours.TryGetValue(targetName, out var customBg) ? customBg : config.TabStripBackgroundColor;
        ImGui.SetNextItemWidth(160);
        if (ImGui.ColorEdit4(Loc.T("Tabs.BackgroundColorLabel") + "##whisperTabBg" + targetName, ref tabBg))
        {
            config.WhisperTabBackgroundColours[targetName] = tabBg;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton("resetWhisperTabBg" + targetName, FontAwesomeIcon.UndoAlt))
        {
            config.WhisperTabBackgroundColours.Remove(targetName);
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Settings.ColorsResetRow"));
        }

        return closeRequested;
    }

    internal static void DrawUnreadBadge(int count, bool important = false)
    {
        if (count <= 0)
        {
            return;
        }

        var label = (important ? "@" : string.Empty) + (count > 99 ? "99+" : count.ToString());
        var textSize = ImGui.CalcTextSize(label);
        var radius = MathF.Max(7f, (textSize.X / 2f) + 3f);

        var max = ImGui.GetItemRectMax();
        var min = ImGui.GetItemRectMin();

        var center = new Vector2(max.X - radius * 0.6f, min.Y + radius);

        var drawList = ImGui.GetWindowDrawList();
        var fill = important ? new Vector4(0.95f, 0.68f, 0.12f, 1f) : new Vector4(0.85f, 0.15f, 0.15f, 1f);
        var textColor = important ? new Vector4(0.12f, 0.08f, 0f, 1f) : new Vector4(1f, 1f, 1f, 1f);
        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(fill));
        drawList.AddText(center - (textSize / 2f), ImGui.GetColorU32(textColor), label);
    }

    internal ChatTab? GetActiveFixedTab(Configuration config)
    {
        if (config.ChatTabs.Count == 0)
        {
            return null;
        }

        return config.ChatTabs.Find(t => t.Id == activeTabId) ?? config.ChatTabs[0];
    }

    private void RefreshWhisperHistoryForTarget(string target)
    {
        whisperHistoryShownThisSession.Remove(target);
        PreloadWhisperHistoryForFirstView(target);
    }

    private void PreloadWhisperHistoryForFirstView(string target)
    {
        if (!whisperHistoryShownThisSession.Add(target))
        {
            return;
        }

        StartWhisperHistoryLoad(target);
    }

    private void StartWhisperHistoryLoad(string target)
    {
        pendingWhisperHistoryStartedAt[target] = DateTime.Now;
        pendingWhisperHistoryLoads[target] = Task.Run(() => plugin.ChatLog.LoadWhisperHistory(target));
    }

    private void ReloadWhisperHistoryIfEvicted(string target)
    {
        if (pendingWhisperHistoryLoads.ContainsKey(target)
            || !whisperHistoryLoadedAt.TryGetValue(target, out var loadedAt)
            || plugin.ChatLog.LastEvictedWhisperAt <= loadedAt)
        {
            return;
        }

        StartWhisperHistoryLoad(target);
    }

    private void ApplyCompletedWhisperHistoryLoads()
    {
        if (pendingWhisperHistoryLoads.Count == 0)
        {
            return;
        }

        List<string>? finished = null;
        foreach (var (target, task) in pendingWhisperHistoryLoads)
        {
            if (!task.IsCompleted)
            {
                continue;
            }

            finished ??= new List<string>();
            finished.Add(target);

            if (task.IsCompletedSuccessfully)
            {
                if (pendingWhisperHistoryStartedAt.TryGetValue(target, out var startedAt))
                {
                    whisperHistoryLoadedAt[target] = startedAt;
                }

                ApplyWhisperHistoryLoadResult(target, task.Result);
            }
            else
            {
                plugin.Log.Warning(task.Exception, $"[C4TChat] Konnte Whisper-Historie fuer '{target}' nicht im Hintergrund laden.");
            }
        }

        if (finished == null)
        {
            return;
        }

        foreach (var target in finished)
        {
            pendingWhisperHistoryLoads.Remove(target);
            pendingWhisperHistoryStartedAt.Remove(target);
        }
    }

    private void ApplyWhisperHistoryLoadResult(string target, List<ChatLogEntry> fileEntries)
    {
        if (fileEntries.Count == 0)
        {
            return;
        }

        foreach (var fileEntry in fileEntries)
        {
            fileEntry.Sequence = nextPreloadSequence--;
        }

        whisperPreloadedHistory[target] = fileEntries;
    }

    internal static IEnumerable<ChatLogEntry> MergeWhisperHistory(IReadOnlyList<ChatLogEntry> history, IReadOnlyList<ChatLogEntry> live)
    {
        if (live.Count == 0)
        {
            return history;
        }

        var boundary = TruncateToSeconds(live[0].Timestamp);
        HashSet<(XivChatType, string, string?, string)>? boundaryKeys = null;
        var older = new List<ChatLogEntry>(history.Count);
        foreach (var entry in history)
        {
            if (entry.Timestamp < boundary)
            {
                older.Add(entry);
                continue;
            }

            if (entry.Timestamp > boundary)
            {
                break;
            }

            if (boundaryKeys == null)
            {
                boundaryKeys = new HashSet<(XivChatType, string, string?, string)>();
                foreach (var liveEntry in live)
                {
                    if (TruncateToSeconds(liveEntry.Timestamp) != boundary)
                    {
                        break;
                    }

                    boundaryKeys.Add((liveEntry.ChatType, liveEntry.Sender, liveEntry.SenderWorld, liveEntry.Text));
                }
            }

            if (!boundaryKeys.Contains((entry.ChatType, entry.Sender, entry.SenderWorld, entry.Text)))
            {
                older.Add(entry);
            }
        }

        return MergeByTimestamp(older, live);
    }

    private static DateTime TruncateToSeconds(DateTime value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, value.Kind);

    internal void DrawExternalEntry(ChatLogEntry entry, Configuration config, float availableWidth, bool showingWhisper, bool showTimestamp, int repeatCount, bool continuation, bool trailingSpacing, bool discord, bool showMedia, Dictionary<long, Vector2>? bubbleCache = null)
    {
        var mentionTerm = config.MentionHighlightText ? plugin.MentionTerms : string.Empty;
        if (bubbleCache != null)
        {
            DrawBubbleEntry(entry, config, mentionTerm, availableWidth, showingWhisper, showTimestamp, repeatCount, continuation, trailingSpacing, showMedia, discord, bubbleCache);
            return;
        }

        DrawLogEntry(entry, config, mentionTerm, availableWidth, showingWhisper, showTimestamp, repeatCount, continuation, trailingSpacing, discord);
        if (showMedia)
        {
            DrawImagePreviews(entry, availableWidth, discord);
        }

        if (showMedia && config.VideoCards)
        {
            DrawLinkCards(entry, availableWidth, discord);
        }
    }

    internal List<ChatLogEntry>? WhisperHistoryFor(string target)
    {
        PreloadWhisperHistoryForFirstView(target);
        ReloadWhisperHistoryIfEvicted(target);
        ApplyCompletedWhisperHistoryLoads();
        return whisperPreloadedHistory.TryGetValue(target, out var history) ? history : null;
    }

    private void EnsureActiveViewInMainWindow(Configuration config, CharacterState state)
    {
        if (noviceNetworkTabActive)
        {
            return;
        }

        var hidden = !string.IsNullOrEmpty(activeWhisperTabTarget)
            ? plugin.IsWhisperInSecondaryWindow(activeWhisperTabTarget)
            : activeTabId != Guid.Empty && plugin.IsTabInSecondaryWindow(activeTabId);
        if (!hidden)
        {
            return;
        }

        if (config.ChatTabs.Find(t => !plugin.IsTabInSecondaryWindow(t.Id)) is { } tab)
        {
            SwitchToFixedTab(config, state, tab);
            pendingFixedTabForceSelect = tab.Id;
            return;
        }

        if (state.RecentWhisperTargets.Find(t => !plugin.IsWhisperInSecondaryWindow(t)) is { } target)
        {
            EnterWhisperView(config, state, target);
        }
    }

    internal static IEnumerable<ChatLogEntry> MergeByTimestamp(IReadOnlyList<ChatLogEntry> a, IReadOnlyList<ChatLogEntry> b)
    {
        var i = 0;
        var j = 0;
        while (i < a.Count && j < b.Count)
        {
            yield return a[i].Timestamp <= b[j].Timestamp ? a[i++] : b[j++];
        }

        while (i < a.Count)
        {
            yield return a[i++];
        }

        while (j < b.Count)
        {
            yield return b[j++];
        }
    }

    private int focusInputDelayFrames;

    private void OpenWhisperTabWithHistory(string target)
    {
        plugin.OpenWhisperTab(target);
        focusInputDelayFrames = 2;
        RefreshWhisperHistoryForTarget(target);
    }

    internal void RenameWhisperTargetInMemory(string oldTarget, string newTarget)
    {
        if (whisperUnreadCounts.Remove(oldTarget, out var unread))
        {
            whisperUnreadCounts[newTarget] = unread;
        }

        if (whisperCloseCutoff.Remove(oldTarget, out var cutoff))
        {
            whisperCloseCutoff[newTarget] = cutoff;
        }

        if (whisperHistoryShownThisSession.Remove(oldTarget))
        {
            whisperHistoryShownThisSession.Add(newTarget);
        }

        if (whisperPreloadedHistory.Remove(oldTarget, out var preloaded))
        {
            whisperPreloadedHistory[newTarget] = preloaded;
        }

        if (pendingWhisperHistoryLoads.Remove(oldTarget, out var pendingLoad))
        {
            pendingWhisperHistoryLoads[newTarget] = pendingLoad;
        }

        if (pendingWhisperHistoryStartedAt.Remove(oldTarget, out var pendingStarted))
        {
            pendingWhisperHistoryStartedAt[newTarget] = pendingStarted;
        }

        if (whisperHistoryLoadedAt.Remove(oldTarget, out var loadedAt))
        {
            whisperHistoryLoadedAt[newTarget] = loadedAt;
        }

        if (string.Equals(activeWhisperTabTarget, oldTarget, StringComparison.OrdinalIgnoreCase))
        {
            activeWhisperTabTarget = newTarget;
        }

        if (loadedHistoryEntries != null && string.Equals(loadedHistoryLabel, oldTarget, StringComparison.OrdinalIgnoreCase))
        {
            loadedHistoryEntries = null;
            loadedHistoryLabel = null;
        }
    }

    internal bool MatchesWhisperTarget(ChatLogEntry entry, string target)
    {
        if (!MatchesWhisperTargetIgnoringCutoff(entry, target))
        {
            return false;
        }

        if (whisperCloseCutoff.TryGetValue(target, out var cutoff) && entry.Sequence <= cutoff)
        {
            return false;
        }

        return true;
    }

    internal static bool MatchesWhisperTargetIgnoringCutoff(ChatLogEntry entry, string target)
    {
        var atIndex = target.IndexOf('@');
        var targetNameOnly = atIndex >= 0 ? target.AsSpan(0, atIndex) : target.AsSpan();

        if (entry.ChatType == XivChatType.ErrorMessage)
        {
            return entry.RelatedWhisperTarget != null
                && targetNameOnly.Equals(entry.RelatedWhisperTarget, StringComparison.OrdinalIgnoreCase);
        }

        return entry.ChatType is XivChatType.TellIncoming or XivChatType.TellOutgoing
            && targetNameOnly.Equals(entry.Sender, StringComparison.OrdinalIgnoreCase);
    }

    internal static string CurrentChannelLabel(CharacterState state) => state.LastChannel switch
    {
        ChatChannel.Say => Loc.T("Channel.Say"),
        ChatChannel.Party => Loc.T("Channel.Party"),
        ChatChannel.Whisper => string.IsNullOrEmpty(state.LastWhisperTarget)
            ? Loc.T("Channel.Whisper")
            : Loc.T("Channel.WhisperWithTarget", FirstName(state.LastWhisperTarget)),
        ChatChannel.Yell => Loc.T("Channel.Yell"),
        ChatChannel.Shout => Loc.T("Channel.Shout"),
        ChatChannel.FreeCompany => Loc.T("Channel.FreeCompany"),
        ChatChannel.Alliance => Loc.T("Channel.Alliance"),
        ChatChannel.PvpTeam => Loc.T("Channel.PvpTeam"),
        ChatChannel.NoviceNetwork => Loc.T("Channel.NoviceNetwork"),
        ChatChannel.Linkshell => FormatNumberedChannelLabel(Loc.T("Channel.Linkshell"), state.LinkshellNumber, NativeChannels.GetExistingLinkshells()),
        ChatChannel.CrossWorldLinkshell => FormatNumberedChannelLabel(Loc.T("Channel.CrossWorldLinkshell"), state.CrossWorldLinkshellNumber, NativeChannels.GetExistingCrossWorldLinkshells()),
        _ => state.LastChannel.ToString(),
    };

    private static string FormatNumberedChannelLabel(string baseName, int number, List<(int Number, string Name)> existing)
    {
        var match = existing.Find(e => e.Number == number);
        return match.Name != null ? $"{baseName} [{number}]: {match.Name}" : $"{baseName} [{number}]";
    }

    internal static string FirstName(string targetName)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            return targetName;
        }

        var atIndex = targetName.IndexOf('@');
        var namePart = atIndex >= 0 ? targetName[..atIndex] : targetName;
        var spaceIndex = namePart.IndexOf(' ');
        return spaceIndex >= 0 ? namePart[..spaceIndex] : namePart;
    }

    internal static ChatCategory CategoryForChannel(ChatChannel channel) => channel switch
    {
        ChatChannel.Say => ChatCategory.Say,
        ChatChannel.Party => ChatCategory.Party,
        ChatChannel.Whisper => ChatCategory.Whisper,
        ChatChannel.Yell => ChatCategory.Yell,
        ChatChannel.Shout => ChatCategory.Shout,
        ChatChannel.FreeCompany => ChatCategory.FreeCompany,
        ChatChannel.Linkshell => ChatCategory.Linkshell,
        ChatChannel.CrossWorldLinkshell => ChatCategory.CrossWorldLinkshell,
        ChatChannel.Alliance => ChatCategory.Alliance,
        ChatChannel.PvpTeam => ChatCategory.PvpTeam,
        ChatChannel.NoviceNetwork => ChatCategory.NoviceNetwork,
        _ => ChatCategory.Say,
    };
}
