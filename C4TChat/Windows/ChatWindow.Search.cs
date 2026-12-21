using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using C4TChat.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TChat.Windows;

internal sealed partial class ChatWindow
{
    private enum SearchRange
    {
        All,
        Today,
        Week,
        Month,
    }

    private bool searchOpen;
    private SearchWindow? searchWindow;
    private bool searchWindowFocusRequest;
    private bool searchNarrowLastFrame;
    private bool searchCollapsed;
    private bool searchFocusInput;
    private bool searchInputWasActive;
    private string searchInput = string.Empty;
    private string searchTerm = string.Empty;
    private string searchFromFilter = string.Empty;
    private string searchFromInput = string.Empty;
    private bool searchThisViewOnly;
    private bool searchNewestFirst = true;
    private SearchRange searchRange = SearchRange.All;
    private DateTime searchInputChangedAt = DateTime.MinValue;
    private bool searchInputDirty;

    private ChatLogService.SearchProgress? fullTextSearchProgress;
    private CancellationTokenSource? fullTextSearchCancel;
    private Task<List<ChatLogEntry>>? fullTextSearchTask;
    private string fullTextSearchTerm = string.Empty;
    private List<ChatLogEntry> searchFileHits = new();
    private string searchFileHitsTerm = string.Empty;

    private readonly List<ChatLogEntry> searchResults = new();
    private string searchResultsSignature = string.Empty;
    private int searchSelected = -1;
    private bool searchScrollToSelected;
    private int searchShowLimit = SearchPageSize;
    private readonly Dictionary<string, float> searchCardHeights = new(StringComparer.Ordinal);
    private float searchCardHeightsWidth;
    private string? exportMessage;

    private string? searchFlashKey;
    private DateTime searchFlashUntil;
    private DateTime? pendingBookmarkScrollDeadline;

    private const int SearchPageSize = 150;
    private const float SearchPanelNarrowThreshold = 560f;

    private string logSearchFilter => searchOpen ? searchTerm : string.Empty;

    private bool SearchDetached => !plugin.Configuration.SearchDocked && searchWindow != null;

    internal void AttachSearchWindow(SearchWindow window) => searchWindow = window;

    internal bool ConsumeSearchWindowFocusRequest()
    {
        var requested = searchWindowFocusRequest;
        searchWindowFocusRequest = false;
        return requested;
    }

    internal void OnSearchWindowClosed()
    {
        if (SearchDetached)
        {
            CloseSearchPanel();
        }
    }

    private void ToggleSearchPanel()
    {
        var showing = SearchDetached ? searchOpen && searchWindow!.IsOpen : searchOpen && !searchCollapsed;
        if (showing && (!SearchDetached || searchWindow!.IsFocused))
        {
            CloseSearchPanel();
            return;
        }

        OpenSearchPanel();
    }

    private void OpenSearchPanel()
    {
        searchOpen = true;
        searchCollapsed = false;
        searchFocusInput = true;
        searchWindowFocusRequest = true;
        if (searchWindow != null)
        {
            searchWindow.IsOpen = SearchDetached;
        }
    }

    private void CloseSearchPanel()
    {
        searchOpen = false;
        searchCollapsed = false;
        fullTextSearchCancel?.Cancel();
        searchFlashKey = null;
        if (searchWindow != null)
        {
            searchWindow.IsOpen = false;
        }
    }

    private void SyncSearchWindow()
    {
        if (searchWindow == null)
        {
            return;
        }

        if (!SearchDetached)
        {
            if (searchWindow.IsOpen)
            {
                searchWindow.IsOpen = false;
            }
        }
        else if (searchOpen && !searchWindow.IsOpen)
        {
            CloseSearchPanel();
        }
    }

    internal void DrawSearchWindowContent(Configuration config)
    {
        ApplyCompletedFullTextSearch();
        UpdateSearchState();
        if (ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false))
        {
            searchFocusInput = true;
        }

        DrawSearchHeader(config);
        DrawSearchResultList(config);
    }

    private void HandleSearchHotkeys()
    {
        var io = ImGui.GetIO();
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false) && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
        {
            OpenSearchPanel();
        }

        SyncSearchWindow();

        if (pendingBookmarkScrollDeadline is { } deadline && DateTime.Now > deadline)
        {
            pendingScrollBookmarkKey = null;
            pendingBookmarkScrollDeadline = null;
        }

        if (searchFlashKey != null && DateTime.Now > searchFlashUntil)
        {
            searchFlashKey = null;
        }
    }

    private bool SearchPanelNarrow(float windowWidth) => windowWidth < SearchPanelNarrowThreshold * ImGuiHelpers.GlobalScale;

    private float SearchPanelWidth(float windowWidth)
    {
        var scale = ImGuiHelpers.GlobalScale;
        return MathF.Round(Math.Clamp(windowWidth * 0.4f, 260f * scale, 440f * scale));
    }

    private void DrawSearchCollapsedBar(Configuration config)
    {
        if (!searchOpen || !searchCollapsed || SearchDetached)
        {
            return;
        }

        using var id = ImRaii.PushId("searchCollapsedBar");
        var accent = C4tTheme.ActiveMarkerColor(config);
        if (ModernStyle.On(config))
        {
            DrawModernSearchCollapsedBar(config, accent);
            return;
        }

        using (ImRaii.PushColor(ImGuiCol.Text, accent))
        {
            if (ImGui.SmallButton("‹ " + Loc.T("Search.BackToResults", searchResults.Count)))
            {
                searchCollapsed = false;
            }
        }

        ImGui.SameLine();
        ImGui.TextDisabled("\"" + searchTerm + "\"");
        ImGui.SameLine();
        if (ImGui.SmallButton("×##closeSearch"))
        {
            CloseSearchPanel();
        }
    }

    private void DrawSearchFlash(float entryTop, float height)
    {
        var remaining = (float)(searchFlashUntil - DateTime.Now).TotalSeconds;
        var alpha = Math.Clamp(remaining / 1.2f, 0f, 1f) * 0.22f;
        if (alpha <= 0f)
        {
            return;
        }

        var windowPos = ImGui.GetWindowPos();
        var top = windowPos.Y + entryTop - ImGui.GetScrollY();
        var accent = C4tTheme.ActiveMarkerColor(plugin.Configuration);
        var min = new Vector2(windowPos.X + 2f, top - 1f);
        var max = new Vector2(windowPos.X + ImGui.GetWindowWidth() - ImGui.GetStyle().ScrollbarSize - 2f, top + height - 1f);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = alpha }), 4f * ImGuiHelpers.GlobalScale);
        drawList.AddRectFilled(min, new Vector2(min.X + (3f * ImGuiHelpers.GlobalScale), max.Y), ImGui.GetColorU32(accent with { W = MathF.Min(1f, alpha * 4f) }));
    }

    private void DrawSearchPanel(Configuration config, Vector2 size)
    {
        var scale = ImGuiHelpers.GlobalScale;
        UpdateSearchState();

        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, C4tTheme.LogBackground(config));
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, (ModernStyle.On(config) ? new Vector2(12f, 10f) : new Vector2(10f, 8f)) * scale)
            .Push(ImGuiStyleVar.ChildBorderSize, 0f);
        using var child = ImRaii.Child("##searchPanel", size, true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!child.Success)
        {
            return;
        }

        DrawSearchHeader(config);
        DrawSearchResultList(config);
    }

    private void DrawSearchHeader(Configuration config)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();
        var closeWidth = ImGui.GetFrameHeight();

        if (searchFocusInput)
        {
            ImGui.SetKeyboardFocusHere();
            searchFocusInput = false;
        }

        var detached = SearchDetached;
        var modern = ModernStyle.On(config);
        var capsuleMin = Vector2.Zero;
        var capsuleMax = Vector2.Zero;
        if (modern)
        {
            var inputWidth = detached ? ImGui.GetContentRegionAvail().X : ImGui.GetContentRegionAvail().X - closeWidth - style.ItemSpacing.X;
            (capsuleMin, capsuleMax) = BeginModernSearchInput(config, inputWidth);
            using (ImRaii.PushColor(ImGuiCol.FrameBg, Vector4.Zero)
                       .Push(ImGuiCol.FrameBgHovered, Vector4.Zero)
                       .Push(ImGuiCol.FrameBgActive, Vector4.Zero))
            using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f))
            {
                if (ImGui.InputTextWithHint("##searchPanelInput", Loc.T("Search.Hint"), ref searchInput, 200))
                {
                    searchInputDirty = true;
                    searchInputChangedAt = DateTime.Now;
                }
            }
        }
        else
        {
            ImGui.SetNextItemWidth(detached ? -1 : ImGui.GetContentRegionAvail().X - closeWidth - style.ItemSpacing.X);
            using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 6f * scale))
            {
                if (ImGui.InputTextWithHint("##searchPanelInput", Loc.T("Search.Hint"), ref searchInput, 200))
                {
                    searchInputDirty = true;
                    searchInputChangedAt = DateTime.Now;
                }
            }
        }

        var inputActive = ImGui.IsItemActive();
        searchInputWasActive = inputActive;
        if ((inputActive || ImGui.IsItemDeactivated()) && ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            CloseSearchPanel();
            return;
        }

        if (inputActive)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow))
            {
                searchSelected = Math.Min(searchSelected + 1, Math.Min(searchResults.Count, searchShowLimit) - 1);
                searchScrollToSelected = true;
            }
            else if (ImGui.IsKeyPressed(ImGuiKey.UpArrow))
            {
                searchSelected = Math.Max(searchSelected - 1, 0);
                searchScrollToSelected = true;
            }
            else if (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter))
            {
                CommitSearchInput();
                if (searchSelected >= 0 && searchSelected < searchResults.Count)
                {
                    JumpToSearchHit(searchResults[searchSelected]);
                }
                else
                {
                    searchFocusInput = true;
                }
            }
        }

        if (modern)
        {
            EndModernSearchInput(capsuleMin, capsuleMax, detached);
        }
        else if (!detached)
        {
            ImGui.SameLine();
            if (ImGuiComponents.IconButton("##searchClose", FontAwesomeIcon.Times))
            {
                CloseSearchPanel();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Search.Close"));
            }
        }

        var countLabel = searchTerm.Length < 2 && searchFromFilter.Length == 0
            ? Loc.T("Search.TypeToSearch")
            : Loc.T("Search.ResultCount", searchResults.Count);
        ImGui.AlignTextToFramePadding();
        if (modern)
        {
            ImGui.TextDisabled(countLabel);
        }
        else
        {
            ImGui.TextUnformatted(countLabel);
        }

        var sortIcon = searchNewestFirst ? FontAwesomeIcon.SortAmountDown : FontAwesomeIcon.SortAmountUp;
        var buttonsWidth = (ImGui.GetFrameHeight() * 3f) + (style.ItemSpacing.X * 2f);
        ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - buttonsWidth));

        var filtersActive = searchThisViewOnly || searchRange != SearchRange.All || searchFromFilter.Length > 0;
        if (SearchIconButton("##searchFilter", FontAwesomeIcon.Filter, filtersActive ? C4tTheme.ActiveMarkerColor(config) : null, modern))
        {
            searchFromInput = searchFromFilter;
            ImGui.OpenPopup("##searchFilterPopup");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Search.Filter"));
        }

        ImGui.SameLine();
        if (SearchIconButton("##searchSort", sortIcon, null, modern))
        {
            searchNewestFirst = !searchNewestFirst;
            searchResultsSignature = string.Empty;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T(searchNewestFirst ? "Search.SortNewest" : "Search.SortOldest"));
        }

        ImGui.SameLine();
        if (SearchIconButton("##searchMore", FontAwesomeIcon.EllipsisV, null, modern))
        {
            exportMessage = null;
            ImGui.OpenPopup("##searchMorePopup");
        }

        DrawSearchFilterPopup();
        DrawSearchMorePopup();

        if (fullTextSearchTask != null)
        {
            var progress = fullTextSearchProgress;
            ImGui.TextDisabled(progress is { FilesTotal: > 0 }
                ? Loc.T("Search.ScanningLogs", progress.FilesDone, progress.FilesTotal)
                : Loc.T("ChatLog.FullTextSearchRunning"));
        }

        if (modern)
        {
            ImGui.Dummy(new Vector2(1f, 2f * scale));
        }
        else
        {
            ImGui.Separator();
        }
    }

    private void DrawSearchFilterPopup()
    {
        using var popup = ImRaii.Popup("##searchFilterPopup");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextDisabled(Loc.T("Search.ScopeHeader"));
        if (ImGui.RadioButton(Loc.T("Search.ScopeAll"), !searchThisViewOnly))
        {
            searchThisViewOnly = false;
            searchResultsSignature = string.Empty;
        }

        if (ImGui.RadioButton(Loc.T("Search.ScopeView"), searchThisViewOnly))
        {
            searchThisViewOnly = true;
            searchResultsSignature = string.Empty;
        }

        ImGui.Spacing();
        ImGui.TextDisabled(Loc.T("Search.RangeHeader"));
        foreach (var range in new[] { SearchRange.All, SearchRange.Today, SearchRange.Week, SearchRange.Month })
        {
            if (ImGui.RadioButton(Loc.T("Search.Range" + range), searchRange == range))
            {
                searchRange = range;
                searchResultsSignature = string.Empty;
            }
        }

        ImGui.Spacing();
        ImGui.TextDisabled(Loc.T("Search.FromHeader"));
        ImGui.SetNextItemWidth(200f * ImGuiHelpers.GlobalScale);
        if (ImGui.InputTextWithHint("##searchFrom", Loc.T("Search.FromHint"), ref searchFromInput, 60))
        {
            searchFromFilter = searchFromInput.Trim();
            searchResultsSignature = string.Empty;
            searchInputDirty = true;
            searchInputChangedAt = DateTime.Now;
        }

        ImGui.Spacing();
        if (ImGui.SmallButton(Loc.T("Search.ResetFilters")))
        {
            searchThisViewOnly = false;
            searchRange = SearchRange.All;
            searchFromFilter = string.Empty;
            searchFromInput = string.Empty;
            searchResultsSignature = string.Empty;
            searchInputDirty = true;
            searchInputChangedAt = DateTime.Now;
        }
    }

    private void DrawSearchMorePopup()
    {
        using var popup = ImRaii.Popup("##searchMorePopup");
        if (!popup.Success)
        {
            return;
        }

        var docked = plugin.Configuration.SearchDocked;
        if (ImGui.Checkbox(Loc.T("Search.DockInChat"), ref docked))
        {
            plugin.Configuration.SearchDocked = docked;
            plugin.SaveConfiguration();
            OpenSearchPanel();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Search.DockInChatTooltip"));
        }

        ImGui.Separator();
        if (ImGui.Selectable(Loc.T("ChatLog.ExportView"), false, ImGuiSelectableFlags.DontClosePopups))
        {
            exportMessage = ExportCurrentView();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ChatLog.ExportViewTooltip"));
        }

        if (exportMessage != null)
        {
            ImGui.TextDisabled(exportMessage);
        }
    }

    private void CommitSearchInput()
    {
        searchInputDirty = false;
        var term = searchInput.Trim();
        var from = searchFromFilter;
        foreach (var prefix in new[] { "von:", "from:" })
        {
            var index = term.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            var end = term.IndexOf(' ', index + prefix.Length);
            var name = end < 0 ? term[(index + prefix.Length)..] : term[(index + prefix.Length)..end];
            from = name.Trim();
            term = (term[..index] + (end < 0 ? string.Empty : term[end..])).Trim();
        }

        if (term == searchTerm && from == searchFromFilter)
        {
            return;
        }

        searchTerm = term;
        searchFromFilter = from;
        searchSelected = -1;
        searchShowLimit = SearchPageSize;
        searchResultsSignature = string.Empty;

        var fileTerm = term.Length >= 2 ? term : from;
        if (fileTerm.Length >= 2 && fileTerm != searchFileHitsTerm)
        {
            StartFullTextSearch(fileTerm);
        }
        else if (fileTerm.Length < 2)
        {
            fullTextSearchCancel?.Cancel();
            searchFileHits = new List<ChatLogEntry>();
            searchFileHitsTerm = string.Empty;
        }
    }

    private void StartFullTextSearch(string term)
    {
        fullTextSearchTerm = term;
        fullTextSearchCancel?.Cancel();
        fullTextSearchCancel?.Dispose();
        fullTextSearchCancel = new CancellationTokenSource();
        var progress = new ChatLogService.SearchProgress();
        fullTextSearchProgress = progress;
        var token = fullTextSearchCancel.Token;
        fullTextSearchTask = Task.Run(() => plugin.ChatLog.SearchAllLogs(term, 3000, progress, token));
    }

    private void ApplyCompletedFullTextSearch()
    {
        if (fullTextSearchTask is not { IsCompleted: true } task)
        {
            return;
        }

        fullTextSearchTask = null;
        if (!task.IsCompletedSuccessfully)
        {
            plugin.Log.Warning(task.Exception, "[C4TChat] Suche in den Log-Dateien fehlgeschlagen.");
            return;
        }

        searchFileHits = task.Result;
        searchFileHitsTerm = fullTextSearchTerm;
        searchResultsSignature = string.Empty;
    }

    private void UpdateSearchState()
    {
        if (searchInputDirty && (DateTime.Now - searchInputChangedAt).TotalMilliseconds > 250)
        {
            CommitSearchInput();
        }

        var live = plugin.ChatLog.Entries;
        var lastSequence = live.Count > 0 ? live[^1].Sequence : 0;
        var signature = string.Join(
            "|",
            searchTerm,
            searchFromFilter,
            searchThisViewOnly,
            searchThisViewOnly ? activeWhisperTabTarget + ":" + activeTabId + ":" + noviceNetworkTabActive : string.Empty,
            searchRange,
            searchNewestFirst,
            searchFileHits.Count,
            searchFileHitsTerm,
            lastSequence,
            DateTime.Today.Ticks);
        if (signature == searchResultsSignature)
        {
            return;
        }

        searchResultsSignature = signature;
        RebuildSearchResults();
    }

    private bool SearchHitMatches(ChatLogEntry entry, string term, string from, DateTime? since, Func<ChatLogEntry, bool>? viewFilter)
    {
        if (since is { } minDate && entry.Timestamp < minDate)
        {
            return false;
        }

        if (from.Length > 0
            && entry.Sender.IndexOf(from, StringComparison.OrdinalIgnoreCase) < 0
            && (plugin.GetNickname(entry) is not { } nick || nick.IndexOf(from, StringComparison.OrdinalIgnoreCase) < 0))
        {
            return false;
        }

        if (term.Length > 0
            && entry.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0
            && entry.Sender.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        return viewFilter == null || viewFilter(entry);
    }

    private void RebuildSearchResults()
    {
        searchResults.Clear();
        var term = searchTerm;
        var from = searchFromFilter;
        if (term.Length < 2 && from.Length < 2)
        {
            return;
        }

        DateTime? since = searchRange switch
        {
            SearchRange.Today => DateTime.Today,
            SearchRange.Week => DateTime.Today.AddDays(-6),
            SearchRange.Month => DateTime.Today.AddDays(-29),
            _ => null,
        };

        Func<ChatLogEntry, bool>? viewFilter = null;
        if (searchThisViewOnly)
        {
            var config = plugin.Configuration;
            if (!string.IsNullOrEmpty(activeWhisperTabTarget))
            {
                var target = activeWhisperTabTarget;
                viewFilter = e => MatchesWhisperTarget(e, target);
            }
            else if (noviceNetworkTabActive)
            {
                viewFilter = e => IsNoviceNetworkMessage(e.ChatType);
            }
            else if (GetActiveFixedTab(config) is { } tab)
            {
                viewFilter = e => tab.Matches(e.ChatType);
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in plugin.ChatLog.Snapshot())
        {
            if (plugin.IsFilteredOut(entry) || !SearchHitMatches(entry, term, from, since, viewFilter))
            {
                continue;
            }

            if (seen.Add(entry.BookmarkKey))
            {
                searchResults.Add(entry);
            }
        }

        foreach (var entry in searchFileHits)
        {
            if (plugin.IsFilteredOut(entry) || !SearchHitMatches(entry, term, from, since, viewFilter))
            {
                continue;
            }

            if (seen.Add(entry.BookmarkKey))
            {
                searchResults.Add(entry);
            }
        }

        if (searchNewestFirst)
        {
            searchResults.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
        }
        else
        {
            searchResults.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
        }

        if (searchSelected >= searchResults.Count)
        {
            searchSelected = searchResults.Count - 1;
        }
    }

    private void DrawSearchResultList(Configuration config)
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var listChild = ImRaii.Child("##searchResultList", new Vector2(-1, -1), false);
        if (!listChild.Success)
        {
            return;
        }

        if (searchResults.Count == 0)
        {
            if (searchTerm.Length >= 2 || searchFromFilter.Length >= 2)
            {
                ImGui.Spacing();
                ImGui.TextDisabled(fullTextSearchTask != null ? Loc.T("ChatLog.FullTextSearchRunning") : Loc.T("Search.NoResults"));
            }
            else
            {
                ImGui.Spacing();
                ImGui.PushTextWrapPos();
                ImGui.TextDisabled(Loc.T("Search.EmptyHint"));
                ImGui.PopTextWrapPos();
            }

            return;
        }

        var width = ImGui.GetContentRegionAvail().X;
        if (MathF.Abs(width - searchCardHeightsWidth) > 0.5f)
        {
            searchCardHeights.Clear();
            searchCardHeightsWidth = width;
        }

        var count = Math.Min(searchResults.Count, searchShowLimit);
        var scrollTop = ImGui.GetScrollY();
        var viewBottom = scrollTop + ImGui.GetWindowHeight();
        DateTime? lastDay = null;
        for (var i = 0; i < count; i++)
        {
            var entry = searchResults[i];
            var day = entry.Timestamp.Date;
            if (lastDay != day)
            {
                lastDay = day;
                if (i > 0)
                {
                    ImGui.Spacing();
                }

                if (ModernStyle.On(config))
                {
                    DrawModernSearchDayLabel(SearchDayLabel(day), width);
                }
                else
                {
                    ImGui.TextDisabled(SearchDayLabel(day));
                }
            }

            var top = ImGui.GetCursorPosY();
            var key = entry.BookmarkKey;
            var selected = i == searchSelected;
            if (searchScrollToSelected && selected)
            {
                ImGui.SetScrollHereY(0.4f);
                searchScrollToSelected = false;
            }

            if (searchCardHeights.TryGetValue(key, out var cached) && (top + cached < scrollTop || top > viewBottom))
            {
                ImGui.Dummy(new Vector2(width, MathF.Max(1f, cached - ImGui.GetStyle().ItemSpacing.Y)));
                continue;
            }

            DrawSearchCard(config, entry, i, width, selected);
            searchCardHeights[key] = ImGui.GetCursorPosY() - top;
        }

        if (searchResults.Count > count)
        {
            ImGui.Spacing();
            if (ImGui.Button(Loc.T("Search.ShowMore", searchResults.Count - count), new Vector2(width, 0)))
            {
                searchShowLimit += SearchPageSize;
            }
        }

        ImGui.Dummy(new Vector2(1f, 4f * scale));
    }

    private string SearchDayLabel(DateTime day)
    {
        if (day == DateTime.Today)
        {
            return Loc.T("Search.Today");
        }

        if (day == DateTime.Today.AddDays(-1))
        {
            return Loc.T("Search.Yesterday");
        }

        return day.ToString("D", Loc.Culture);
    }

    private void DrawSearchCard(Configuration config, ChatLogEntry entry, int index, float width, bool selected)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();
        var drawList = ImGui.GetWindowDrawList();
        var padding = new Vector2(8f, 6f) * scale;
        var avatarSize = MathF.Round(ImGui.GetTextLineHeight() * 2f);
        var start = ImGui.GetCursorScreenPos();
        var accent = C4tTheme.ActiveMarkerColor(config);

        using var id = ImRaii.PushId(index);
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);

        var self = IsSelfAuthored(entry);
        var hasSender = !string.IsNullOrEmpty(entry.Sender);
        var channelColor = ChannelDisplay.Color(entry.ChatType, config);
        var displayName = entry.SenderWorld != null ? $"{entry.Sender}@{entry.SenderWorld}" : entry.Sender;
        var isOutgoingTell = entry.ChatType == XivChatType.TellOutgoing;
        var relation = hasSender && !isOutgoingTell ? plugin.GetRelation(entry) : 0;
        var nameColor = isOutgoingTell
            ? config.SendAccentColor
            : RelationNameColor(relation, entry, displayName, config)
                ?? (entry.ChatType == XivChatType.TellIncoming ? ChannelDisplay.WhisperColor(displayName, config) : channelColor);
        var name = hasSender ? plugin.GetNickname(entry) ?? plugin.DisplaySenderName(entry) : Loc.T("Search.SystemMessage");

        DrawSearchAvatar(entry, start + padding, avatarSize, self, hasSender, nameColor, name);

        var textLeft = padding.X + avatarSize + (8f * scale);
        var textWidth = MathF.Max(40f, width - textLeft - padding.X);
        ImGui.SetCursorScreenPos(start + new Vector2(textLeft, padding.Y));
        using (ImRaii.Group())
        {
            ImGui.TextColored(nameColor, SafeLabel(name));
            ImGui.SameLine();
            var tag = ChannelDisplay.DisplayTag(entry.ChatType);
            ImGui.TextColored(channelColor with { W = 0.9f }, tag);
            ImGui.SameLine();
            ImGui.TextDisabled(entry.Timestamp.Date == DateTime.Today
                ? entry.Timestamp.ToString("HH:mm")
                : entry.Timestamp.ToString("g", Loc.Culture));

            ColoredTextRenderer.Draw(
                SearchSnippet(entry.Text, searchTerm),
                ImGui.GetStyle().Colors[(int)ImGuiCol.Text],
                config.EmoteTextColor,
                config.OocTextColor,
                config.MentionColor,
                LinkColor,
                textWidth,
                string.Empty,
                0f,
                searchTerm,
                SearchHighlightColor);
        }

        var contentBottom = ImGui.GetItemRectMax().Y;
        var end = new Vector2(start.X + width, MathF.Max(contentBottom, start.Y + avatarSize + padding.Y) + padding.Y);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, end);

        drawList.ChannelsSetCurrent(0);
        if (ModernStyle.On(config))
        {
            var cardRounding = 10f * scale;
            var fill = selected ? accent with { W = 0.16f } : hovered ? accent with { W = 0.09f } : new Vector4(1f, 1f, 1f, 0.03f);
            drawList.AddRectFilled(start, end, ImGui.GetColorU32(fill), cardRounding);
            if (selected)
            {
                drawList.AddRectFilled(start + new Vector2(0f, cardRounding * 0.6f), new Vector2(start.X + (3f * scale), end.Y - (cardRounding * 0.6f)), ImGui.GetColorU32(accent with { W = 1f }), 1.5f * scale);
            }
        }
        else
        {
        var bgBase = ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg];
        var bg = hovered || selected
            ? new Vector4(MathF.Min(1f, bgBase.X + 0.06f), MathF.Min(1f, bgBase.Y + 0.06f), MathF.Min(1f, bgBase.Z + 0.08f), MathF.Max(bgBase.W, 0.75f))
            : bgBase with { W = MathF.Max(bgBase.W * 0.8f, 0.45f) };
        drawList.AddRectFilled(start, end, ImGui.GetColorU32(bg), 6f * scale);
        if (selected || hovered)
        {
            drawList.AddRect(start, end, ImGui.GetColorU32(accent with { W = selected ? 0.9f : 0.45f }), 6f * scale, ImDrawFlags.None, 1.2f * scale);
        }
        }

        drawList.ChannelsMerge();

        ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y));
        ImGui.Dummy(new Vector2(width, style.ItemSpacing.Y * 0.5f));

        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                searchSelected = index;
                JumpToSearchHit(entry);
            }
        }
    }

    private static string SearchSnippet(string text, string term)
    {
        const int maxLength = 280;
        if (text.Length <= maxLength)
        {
            return text;
        }

        var hit = term.Length > 0 ? text.IndexOf(term, StringComparison.OrdinalIgnoreCase) : -1;
        var start = hit < 0 ? 0 : Math.Max(0, hit - 80);
        var length = Math.Min(maxLength, text.Length - start);
        var snippet = text.Substring(start, length);
        return (start > 0 ? "…" : string.Empty) + snippet + (start + length < text.Length ? "…" : string.Empty);
    }

    private void DrawSearchAvatar(ChatLogEntry entry, Vector2 pos, float size, bool self, bool hasSender, Vector4 color, string authorName)
    {
        var config = plugin.Configuration;
        var drawList = ImGui.GetWindowDrawList();
        var max = pos + new Vector2(size, size);
        var center = pos + new Vector2(size / 2f, size / 2f);
        var isPlayer = self || (hasSender && entry.IsRealPlayer);

        if (isPlayer)
        {
            var name = self ? plugin.OwnCharacterName : entry.Sender;
            var world = self ? plugin.OwnHomeWorld : plugin.ResolveWorld(entry);
            var key = world != null ? name + "@" + world : name;
            config.CustomAvatars.TryGetValue(key, out var customFile);
            if (plugin.Avatars.Get(key, customFile, config.LodestoneAvatars, name, world, out _) is { } handle)
            {
                var (uv0, uv1) = plugin.AvatarUv(key, customFile);
                drawList.AddImageRounded(handle, pos, max, uv0, uv1, ImGui.GetColorU32(Vector4.One), size / 2f);
                return;
            }
        }

        drawList.AddCircleFilled(center, size / 2f, ImGui.GetColorU32(new Vector4(color.X, color.Y, color.Z, 0.28f)));
        if (isPlayer)
        {
            var initial = authorName.Length > 0 ? authorName[..1].ToUpperInvariant() : "?";
            var textSize = ImGui.CalcTextSize(initial);
            drawList.AddText(center - (textSize / 2f), ImGui.GetColorU32(color), initial);
            return;
        }

        var icon = FontAwesomeIcon.InfoCircle.ToIconString();
        var iconSize = size * 0.5f;
        Vector2 measured;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            measured = ImGui.CalcTextSize(icon) * (iconSize / ImGui.GetFontSize());
        }

        drawList.AddText(UiBuilder.IconFont, iconSize, center - (measured / 2f), ImGui.GetColorU32(color), icon);
    }

    private bool IsWithinLiveView(ChatLogEntry target, Func<ChatLogEntry, bool> matches)
    {
        var live = plugin.ChatLog.Entries;
        var newer = 0;
        for (var i = live.Count - 1; i >= 0; i--)
        {
            var entry = live[i];
            if (ReferenceEquals(entry, target))
            {
                return true;
            }

            if (matches(entry) && !plugin.IsFilteredOut(entry) && ++newer >= MaxLiveEntriesConsidered - 1)
            {
                return false;
            }
        }

        return false;
    }

    private void JumpToSearchHit(ChatLogEntry hit)
    {
        var key = hit.BookmarkKey;
        searchFlashKey = key;
        searchFlashUntil = DateTime.Now.AddSeconds(2.2);

        if (!SearchDetached && searchNarrowLastFrame)
        {
            searchCollapsed = true;
        }

        IsOpen = true;

        ChatLogEntry? live = null;
        foreach (var entry in plugin.ChatLog.Snapshot())
        {
            if (entry.BookmarkKey == key)
            {
                live = entry;
                break;
            }
        }

        var config = plugin.Configuration;
        if (live != null && live.ChatType is not (XivChatType.TellIncoming or XivChatType.TellOutgoing))
        {
            var tab = config.ChatTabs.Find(t => !plugin.IsTabInSecondaryWindow(t.Id) && t.Matches(live.ChatType));
            if (tab != null
                && (!fixedTabClearCutoff.TryGetValue(tab.Id, out var clearCutoff) || live.Sequence > clearCutoff)
                && IsWithinLiveView(live, e => tab.Matches(e.ChatType)))
            {
                JumpToEntry(live);
                return;
            }
        }

        if (hit.ChatType is XivChatType.TellIncoming or XivChatType.TellOutgoing)
        {
            loadedHistoryEntries = null;
            loadedHistoryLabel = null;
            OpenWhisperTabWithHistory(hit.SenderKey);
            pendingScrollBookmarkKey = key;
            pendingBookmarkScrollDeadline = DateTime.Now.AddSeconds(5);
            return;
        }

        var date = hit.Timestamp.ToString("yyyy-MM-dd");
        var dayEntries = plugin.ChatLog.LoadHistoryFile(date);
        if (!dayEntries.Exists(e => e.BookmarkKey == key))
        {
            return;
        }

        foreach (var dayEntry in dayEntries)
        {
            dayEntry.Sequence = nextPreloadSequence--;
        }

        loadedHistoryEntries = dayEntries;
        loadedHistoryLabel = date;
        pendingScrollBookmarkKey = key;
        pendingBookmarkScrollDeadline = DateTime.Now.AddSeconds(5);
    }
}
