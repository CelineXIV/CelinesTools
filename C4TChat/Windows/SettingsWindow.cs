using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using C4TChat.Windows.SettingsPages;

namespace C4TChat.Windows;

internal enum SettingsPage
{
    General,
    Sounds,
    Mentions,
    Filter,
    Colors,
    Tabs,
    Rp,
    Display,
    Fonts,
    FileLog,
    WhisperContacts,
    Friends,
    WebClient,
    Backup,
    Info,
    Setup,
}

internal sealed class SettingsWindow : Window
{
    private readonly Plugin plugin;
    private readonly GeneralPage generalPage;
    private readonly SoundsPage soundsPage;
    private readonly MentionsPage mentionsPage;
    private readonly FilterPage filterPage;
    private readonly BackupPage backupPage;
    private readonly ColorsPage colorsPage;
    private readonly TabsPage tabsPage;
    private readonly RpPage rpPage;
    private readonly DisplayPage displayPage;
    private readonly FontsPage fontsPage;
    private readonly FileLogPage fileLogPage;
    private readonly WhisperContactsPage whisperContactsPage;
    private readonly FriendsPage friendsPage;
    private readonly WebClientPage webClientPage;
    private readonly InfoPage infoPage;
    private readonly SetupPage setupPage;
    private SettingsPage currentPage = SettingsPage.Setup;

    public SettingsWindow(Plugin plugin) : base(WindowTitles.Settings)
    {
        this.plugin = plugin;
        WindowLock.Attach(this, plugin, WindowLock.Settings);
        Size = new Vector2(560, 500);
        SizeCondition = ImGuiCond.FirstUseEver;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 340),
            MaximumSize = new Vector2(10000f, 10000f),
        };

        generalPage = new GeneralPage(plugin);
        soundsPage = new SoundsPage(plugin);
        mentionsPage = new MentionsPage(plugin);
        filterPage = new FilterPage(plugin);
        backupPage = new BackupPage(plugin);
        colorsPage = new ColorsPage(plugin);
        tabsPage = new TabsPage(plugin);
        rpPage = new RpPage(plugin);
        displayPage = new DisplayPage(plugin);
        fontsPage = new FontsPage(plugin);
        fileLogPage = new FileLogPage(plugin);
        whisperContactsPage = new WhisperContactsPage(plugin);
        friendsPage = new FriendsPage(plugin);
        webClientPage = new WebClientPage(plugin);
        infoPage = new InfoPage(plugin);
        setupPage = new SetupPage(plugin);
    }

    private int c4tColorsPushed;

    private bool forceSize;

    public override void PreDraw()
    {
        if (forceSize)
        {
            SizeCondition = ImGuiCond.Always;
        }

        c4tColorsPushed = C4tTheme.PushColors(plugin.Configuration);
    }

    internal void ShowPage(SettingsPage page)
    {
        currentPage = page;
        IsOpen = true;
        BringToFront();
    }

    public override void PostDraw()
    {
        C4tTheme.PopColors(c4tColorsPushed);
        c4tColorsPushed = 0;
    }

    public override void Draw()
    {
        C4tTheme.DrawDecorations(plugin.Configuration, 1f);
        if (forceSize)
        {
            forceSize = false;
            SizeCondition = ImGuiCond.FirstUseEver;
        }
        else if (ImGui.GetWindowSize().X < 400f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale)
        {
            forceSize = true;
        }

        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, 0f)
            .Push(ImGuiStyleVar.FrameRounding, 4f)
            .Push(ImGuiStyleVar.FramePadding, new Vector2(6f, 4f))
            .Push(ImGuiStyleVar.ChildRounding, 6f)
            .Push(ImGuiStyleVar.PopupRounding, 6f)
            .Push(ImGuiStyleVar.ScrollbarRounding, 6f)
            .Push(ImGuiStyleVar.GrabRounding, 4f);

        using (ImRaii.Child("##settingsNav", new Vector2(NavWidth(), 0), true))
        {
            ImGui.SetNextItemWidth(-1f);
            if (focusSearch)
            {
                ImGui.SetKeyboardFocusHere();
                focusSearch = false;
            }

            ImGui.InputTextWithHint("##settingsSearch", Loc.T("Settings.SearchHint"), ref searchQuery, 64);
            ImGui.Spacing();
            DrawNavEntry(Loc.T("Nav.Setup"), FontAwesomeIcon.Magic, SettingsPage.Setup);
            DrawNavEntry(Loc.T("Nav.General"), FontAwesomeIcon.SlidersH, SettingsPage.General);
            DrawNavEntry(Loc.T("Nav.Sounds"), FontAwesomeIcon.VolumeUp, SettingsPage.Sounds);
            DrawNavEntry(Loc.T("Nav.Mentions"), FontAwesomeIcon.At, SettingsPage.Mentions);
            DrawNavEntry(Loc.T("Nav.Filter"), FontAwesomeIcon.Filter, SettingsPage.Filter);
            DrawNavEntry(Loc.T("Nav.Colors"), FontAwesomeIcon.Palette, SettingsPage.Colors);
            DrawNavEntry(Loc.T("Nav.Tabs"), FontAwesomeIcon.FolderOpen, SettingsPage.Tabs);
            DrawNavEntry(Loc.T("Nav.Rp"), FontAwesomeIcon.TheaterMasks, SettingsPage.Rp);
            DrawNavEntry(Loc.T("Nav.Display"), FontAwesomeIcon.Desktop, SettingsPage.Display);
            DrawNavEntry(Loc.T("Nav.Fonts"), FontAwesomeIcon.Font, SettingsPage.Fonts);
            DrawNavEntry(Loc.T("Nav.FileLog"), FontAwesomeIcon.Save, SettingsPage.FileLog);
            DrawNavEntry(Loc.T("Nav.WhisperContacts"), FontAwesomeIcon.UserEdit, SettingsPage.WhisperContacts);
            DrawNavEntry(Loc.T("Nav.Friends"), FontAwesomeIcon.UserFriends, SettingsPage.Friends);
            DrawNavEntry(Loc.T("Nav.WebClient"), FontAwesomeIcon.Wifi, SettingsPage.WebClient);
            DrawNavEntry(Loc.T("Nav.Backup"), FontAwesomeIcon.Archive, SettingsPage.Backup);
            ImGui.Separator();
            DrawNavEntry(Loc.T("Nav.Info"), FontAwesomeIcon.InfoCircle, SettingsPage.Info);
        }

        ImGui.SameLine();

        using (ImRaii.Child("##settingsContent", Vector2.Zero, false))
        {
            if (searchQuery.Trim().Length > 0)
            {
                DrawSearchResults();
            }
            else
            {
                var highlighting = highlightKey != null && Environment.TickCount64 < highlightUntil;
                if (highlighting)
                {
                    highlightDrawn = false;
                    Loc.HighlightKey = highlightKey;
                    Loc.HighlightReached = OnHighlightReached;
                }
                else
                {
                    highlightKey = null;
                }

                try
                {
                    DrawCurrentPage();
                }
                finally
                {
                    Loc.HighlightKey = null;
                    Loc.HighlightReached = null;
                }
            }
        }

        backupPage.DrawDialogs();
    }

    private string searchQuery = string.Empty;
    private bool focusSearch;
    private string? highlightKey;
    private long highlightUntil;
    private bool highlightScroll;
    private bool highlightDrawn;
    private static readonly Regex PlaceholderPattern = new(@"\{\d+[^}]*\}|%[\d.]*[dfs]", RegexOptions.Compiled);

    internal void FocusSearch()
    {
        IsOpen = true;
        focusSearch = true;
        BringToFront();
    }

    private static string CleanLabel(string text) => PlaceholderPattern.Replace(text.Split("##")[0], "...").Replace("......", "...").Trim().TrimEnd(':').Trim();

    private void OnHighlightReached()
    {
        if (highlightDrawn)
        {
            return;
        }

        highlightDrawn = true;
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        if (highlightScroll)
        {
            ImGui.SetScrollHereY(0.3f);
            highlightScroll = false;
        }

        var remaining = Math.Clamp((highlightUntil - Environment.TickCount64) / 2500f, 0f, 1f);
        var pulse = (MathF.Sin(Environment.TickCount64 / 120f) + 1f) * 0.5f;
        var accent = plugin.Configuration.SendAccentColor;
        var pad = new Vector2(4f, 2f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos - pad, pos + new Vector2(width, height) + pad, ImGui.GetColorU32(accent with { W = (0.12f + (0.16f * pulse)) * remaining }), 4f);
        drawList.AddRect(pos - pad, pos + new Vector2(width, height) + pad, ImGui.GetColorU32(accent with { W = (0.5f + (0.5f * pulse)) * remaining }), 4f, ImDrawFlags.None, 1.5f);
    }

    private static readonly (SettingsPage Page, string Key)[] PageKeys =
    {
        (SettingsPage.Setup, "Nav.Setup"), (SettingsPage.General, "Nav.General"), (SettingsPage.Sounds, "Nav.Sounds"), (SettingsPage.Mentions, "Nav.Mentions"),
        (SettingsPage.Filter, "Nav.Filter"), (SettingsPage.Colors, "Nav.Colors"), (SettingsPage.Tabs, "Nav.Tabs"),
        (SettingsPage.Rp, "Nav.Rp"), (SettingsPage.Display, "Nav.Display"), (SettingsPage.Fonts, "Nav.Fonts"),
        (SettingsPage.FileLog, "Nav.FileLog"), (SettingsPage.WhisperContacts, "Nav.WhisperContacts"), (SettingsPage.Friends, "Nav.Friends"),
        (SettingsPage.WebClient, "Nav.WebClient"), (SettingsPage.Backup, "Nav.Backup"), (SettingsPage.Info, "Nav.Info"),
    };

    private static string PageKey(SettingsPage page) => PageKeys.First(p => p.Page == page).Key;

    private string cachedQuery = string.Empty;
    private readonly List<(SettingsPage Page, string Key, string Label, string? Tooltip, bool IsPage)> searchResults = new();

    private void RunSearch(string query)
    {
        cachedQuery = query;
        searchResults.Clear();
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Hit(string haystack) => words.All(w => haystack.Contains(w, StringComparison.Ordinal));

        foreach (var (page, key) in PageKeys)
        {
            if (Hit(Loc.SearchText(key).ToLowerInvariant()))
            {
                searchResults.Add((page, key, Loc.T(key), null, true));
            }
        }

        var seen = new HashSet<string>();
        var labelHits = new List<(SettingsPage, string, string, string?, bool)>();
        var otherHits = new List<(SettingsPage, string, string, string?, bool)>();
        foreach (var entry in SettingsSearchIndex.Entries)
        {
            var label = CleanLabel(Loc.T(entry.Key));
            if (label.Count(char.IsLetter) < 3 || !seen.Add(entry.Page + "|" + label))
            {
                continue;
            }

            var labelText = Loc.SearchText(entry.Key).ToLowerInvariant();
            var tooltip = entry.Tooltip != null ? Loc.T(entry.Tooltip) : null;
            var fullText = labelText + "\n"
                + (entry.Tooltip != null ? Loc.SearchText(entry.Tooltip).ToLowerInvariant() : string.Empty) + "\n"
                + Loc.SearchText(PageKey(entry.Page)).ToLowerInvariant();
            if (Hit(labelText))
            {
                labelHits.Add((entry.Page, entry.Key, label, tooltip, false));
            }
            else if (Hit(fullText))
            {
                otherHits.Add((entry.Page, entry.Key, label, tooltip, false));
            }
        }

        searchResults.AddRange(labelHits);
        searchResults.AddRange(otherHits);
    }

    private void DrawSearchResults()
    {
        var query = searchQuery.Trim();
        if (!string.Equals(query, cachedQuery, StringComparison.Ordinal))
        {
            RunSearch(query);
        }

        if (searchResults.Count == 0)
        {
            ImGui.TextDisabled(Loc.T("Settings.SearchNoResults", query));
            return;
        }

        ImGui.TextDisabled(Loc.T("Settings.SearchResults", searchResults.Count));
        ImGui.Separator();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        for (var i = 0; i < searchResults.Count; i++)
        {
            var (page, key, label, tooltip, isPage) = searchResults[i];
            var pageName = isPage ? Loc.T("Settings.SearchPage") : Loc.T(PageKey(page));
            var pageWidth = ImGui.CalcTextSize(pageName).X;
            var rowStart = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var rowHeight = ImGui.GetFrameHeight();
            if (ImGui.Selectable("##searchResult" + i, false, ImGuiSelectableFlags.None, new Vector2(width, rowHeight)))
            {
                currentPage = page;
                searchQuery = string.Empty;
                cachedQuery = string.Empty;
                if (!isPage)
                {
                    highlightKey = key;
                    highlightUntil = Environment.TickCount64 + 2500;
                    highlightScroll = true;
                }
            }

            if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(tooltip))
            {
                ImGui.SetTooltip(tooltip);
            }

            var drawList = ImGui.GetWindowDrawList();
            var textY = rowStart.Y + ((rowHeight - ImGui.GetTextLineHeight()) / 2f);
            var right = rowStart.X + width - pageWidth - (6f * scale);
            var textX = rowStart.X + (6f * scale);
            var shown = label;
            var maxLabel = right - textX - (12f * scale);
            if (ImGui.CalcTextSize(shown).X > maxLabel)
            {
                while (shown.Length > 1 && ImGui.CalcTextSize(shown + "...").X > maxLabel)
                {
                    shown = shown[..^1];
                }

                shown += "...";
            }

            var labelColour = isPage ? plugin.Configuration.SendAccentColor : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
            drawList.AddText(new Vector2(textX, textY), ImGui.GetColorU32(labelColour), shown);
            drawList.AddText(new Vector2(right, textY), ImGui.GetColorU32(ImGuiCol.TextDisabled), pageName);
        }
    }

    private void DrawCurrentPage()
    {
        {
            switch (currentPage)
            {
                case SettingsPage.Setup:
                    setupPage.Draw();
                    break;
                case SettingsPage.General:
                    generalPage.Draw();
                    break;
                case SettingsPage.Sounds:
                    soundsPage.Draw();
                    break;
                case SettingsPage.Mentions:
                    mentionsPage.Draw();
                    break;
                case SettingsPage.Filter:
                    filterPage.Draw();
                    break;
                case SettingsPage.Backup:
                    backupPage.Draw();
                    break;
                case SettingsPage.Colors:
                    colorsPage.Draw();
                    break;
                case SettingsPage.Tabs:
                    tabsPage.Draw();
                    break;
                case SettingsPage.Rp:
                    rpPage.Draw();
                    break;
                case SettingsPage.Display:
                    displayPage.Draw();
                    break;
                case SettingsPage.Fonts:
                    fontsPage.Draw();
                    break;
                case SettingsPage.FileLog:
                    fileLogPage.Draw();
                    break;
                case SettingsPage.WhisperContacts:
                    whisperContactsPage.Draw();
                    break;
                case SettingsPage.Friends:
                    friendsPage.Draw();
                    break;
                case SettingsPage.WebClient:
                    webClientPage.Draw();
                    break;
                case SettingsPage.Info:
                    infoPage.Draw();
                    break;
            }
        }
    }

    private static readonly string[] NavKeys =
    {
        "Nav.Setup", "Nav.General", "Nav.Sounds", "Nav.Mentions", "Nav.Filter", "Nav.Colors", "Nav.Tabs", "Nav.Rp", "Nav.Display",
        "Nav.Fonts", "Nav.FileLog", "Nav.WhisperContacts", "Nav.WebClient", "Nav.Backup", "Nav.Info",
    };

    private static float NavWidth()
    {
        var widest = 0f;
        foreach (var key in NavKeys)
        {
            widest = MathF.Max(widest, ImGui.CalcTextSize(Loc.T(key)).X);
        }

        float icon;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            icon = ImGui.CalcTextSize(FontAwesomeIcon.UserEdit.ToIconString()).X;
        }

        var style = ImGui.GetStyle();
        var needed = 10f + icon + 8f + widest + 12f + (style.WindowPadding.X * 2f) + style.ScrollbarSize;
        return MathF.Max(140f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, needed);
    }

    private void DrawNavEntry(string label, FontAwesomeIcon icon, SettingsPage page)
    {
        var isSelected = currentPage == page;
        var startPos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var lineHeight = ImGui.GetFrameHeight();

        if (ImGui.Selectable("##nav" + page, isSelected, ImGuiSelectableFlags.None, new Vector2(width, lineHeight)))
        {
            currentPage = page;
        }

        var drawList = ImGui.GetWindowDrawList();
        var textColor = ImGui.GetColorU32(ImGuiCol.Text);

        if (isSelected)
        {
            var accent = plugin.Configuration.SendAccentColor;
            drawList.AddRectFilled(
                startPos,
                startPos + new Vector2(3f, lineHeight),
                ImGui.GetColorU32(accent));
        }

        Vector2 iconSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconText = icon.ToIconString();
            iconSize = ImGui.CalcTextSize(iconText);
            var iconPos = startPos + new Vector2(10f, (lineHeight - iconSize.Y) / 2f);
            drawList.AddText(iconPos, textColor, iconText);
        }

        var textSize = ImGui.CalcTextSize(label);
        var textPos = startPos + new Vector2(10f + iconSize.X + 8f, (lineHeight - textSize.Y) / 2f);
        drawList.AddText(textPos, textColor, label);
    }
}
