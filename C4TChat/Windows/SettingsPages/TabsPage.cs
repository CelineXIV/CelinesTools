using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using C4TChat.Services;

namespace C4TChat.Windows.SettingsPages;

internal sealed class TabsPage
{
    private readonly Plugin plugin;
    private string categorySearch = string.Empty;

    public TabsPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var config = plugin.Configuration;

        DrawTabStripBehaviorSection(config);
        DrawSplitViewSection(config);

        ImGui.Separator();
        ImGui.TextUnformatted(Loc.T("Tabs.ChannelsHeader"));
        ImGui.TextWrapped(Loc.T("Tabs.Description"));
        ImGui.Spacing();

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Tabs.AddButton")))
        {
            config.ChatTabs.Add(new ChatTab { Name = Loc.T("Tabs.NewTabDefaultName") });
            plugin.SaveConfiguration();
        }

        ImGui.SetNextItemWidth(250);
        ImGui.InputTextWithHint("##categorySearch", Loc.T("Tabs.SearchHint"), ref categorySearch, 60);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.SearchTooltip"));
        }

        ImGui.Spacing();
        ImGui.Separator();

        ChatTab? toRemove = null;
        var searching = !string.IsNullOrWhiteSpace(categorySearch);

        var anyCategoryMatches = searching && HasAnyMatchingCategory(categorySearch);

        for (var i = 0; i < config.ChatTabs.Count; i++)
        {
            var tab = config.ChatTabs[i];
            using var id = ImRaii.PushId(tab.Id.ToString());

            if (anyCategoryMatches)
            {
                ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            }

            var open = ImGui.TreeNodeEx(
                "##tabNode",
                ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.FramePadding,
                TabHeaderLabel(tab));

            ImGui.SetItemAllowOverlap();

            DrawTabToolbar(config, tab, i, out var removed);
            if (removed)
            {
                toRemove = tab;
            }

            if (open)
            {
                using (ImRaii.PushIndent())
                {
                    DrawTabDetails(tab, searching ? categorySearch : string.Empty);
                }

                ImGui.TreePop();
            }

            ImGui.Spacing();
        }

        if (toRemove != null)
        {
            config.ChatTabs.Remove(toRemove);
            plugin.SaveConfiguration();
        }
    }

    private void DrawSplitViewSection(Configuration config)
    {
        ImGui.Separator();
        ImGui.TextUnformatted(Loc.T("Split.Header"));
        var enabled = config.SplitViewEnabled;
        if (ImGui.Checkbox(Loc.T("Split.Enable"), ref enabled))
        {
            config.SplitViewEnabled = enabled;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Split.EnableTooltip"));
        }

        if (!enabled)
        {
            return;
        }

        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var current = config.ChatTabs.Find(t => t.Id == config.SplitViewTabId);
        ImGui.SetNextItemWidth(180f * scale);
        using (var combo = ImRaii.Combo(Loc.T("Split.Tab"), current?.Name ?? Loc.T("Split.None")))
        {
            if (combo.Success)
            {
                foreach (var tab in config.ChatTabs)
                {
                    if (ImGui.Selectable(tab.Name + "##splitTab" + tab.Id, current == tab))
                    {
                        config.SplitViewTabId = tab.Id;
                        plugin.SaveConfiguration();
                    }
                }
            }
        }

        ImGui.SetNextItemWidth(180f * scale);
        var ratio = config.SplitViewRatio * 100f;
        if (ImGui.SliderFloat(Loc.T("Split.Ratio"), ref ratio, 25f, 75f, "%.0f %%"))
        {
            config.SplitViewRatio = ratio / 100f;
            plugin.SaveConfiguration();
        }

        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped(Loc.T("Split.Hint"));
        }
    }

    private void DrawTabStripBehaviorSection(Configuration config)
    {
        ImGui.TextUnformatted(Loc.T("Settings.TabsHeader"));

        var tabWrap = config.TabStripWrap;
        if (ImGui.Checkbox(Loc.T("Settings.TabStripWrap"), ref tabWrap))
        {
            config.TabStripWrap = tabWrap;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Settings.TabStripWrapTooltip"));
        }

        if (config.TabStripWrap)
        {
            ImGui.Indent();
            ImGui.SetNextItemWidth(160f * ImGuiHelpers.GlobalScale);
            var rows = config.TabStripMaxRows;
            if (ImGui.SliderInt(Loc.T("Settings.TabStripMaxRows"), ref rows, 2, 5))
            {
                config.TabStripMaxRows = rows;
                plugin.SaveConfiguration();
            }

            ImGui.Unindent();
        }

        var tabWheelScroll = config.TabStripWheelScrollEnabled;
        if (ImGui.Checkbox(Loc.T("Settings.TabStripWheelScroll"), ref tabWheelScroll))
        {
            config.TabStripWheelScrollEnabled = tabWheelScroll;
            plugin.SaveConfiguration();
        }

        var tabBgEnabled = config.TabStripBackgroundColorEnabled;
        if (ImGui.Checkbox(Loc.T("Settings.TabStripBackgroundEnabled"), ref tabBgEnabled))
        {
            config.TabStripBackgroundColorEnabled = tabBgEnabled;
            plugin.SaveConfiguration();
        }

        var blinkWhisperTabs = config.BlinkUnreadWhisperTabs;
        if (ImGui.Checkbox(Loc.T("Settings.BlinkUnreadWhisperTabs"), ref blinkWhisperTabs))
        {
            config.BlinkUnreadWhisperTabs = blinkWhisperTabs;
            plugin.SaveConfiguration();
        }

        var scrollToBottomOnTabSwitch = config.ScrollToBottomOnTabSwitch;
        if (ImGui.Checkbox(Loc.T("Settings.ScrollToBottomOnTabSwitch"), ref scrollToBottomOnTabSwitch))
        {
            config.ScrollToBottomOnTabSwitch = scrollToBottomOnTabSwitch;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Settings.ScrollToBottomOnTabSwitchTooltip"));
        }

        using (ImRaii.Disabled(!tabBgEnabled))
        using (ImRaii.PushIndent())
        {
            var tabBgColor = config.TabStripBackgroundColor;
            if (ImGui.ColorEdit4(Loc.T("Settings.TabStripBackgroundColor"), ref tabBgColor))
            {
                config.TabStripBackgroundColor = tabBgColor;
                plugin.SaveConfiguration();
            }
        }
    }

    private static bool HasAnyMatchingCategory(string search)
    {
        foreach (var category in ChannelDisplay.AllCategories)
        {
            if (ChannelDisplay.CategoryMatchesSearch(category, search))
            {
                return true;
            }
        }

        return false;
    }

    private static string TabHeaderLabel(ChatTab tab)
    {
        var count = tab.IncludedChannels.Count;
        return $"{tab.Name} ({count} {Loc.T("Tabs.MessageCountSuffix")})";
    }

    private void DrawTabToolbar(Configuration config, ChatTab tab, int index, out bool removed)
    {
        removed = false;

        ImGui.SameLine();
        using (ImRaii.Disabled(index == 0))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowUp))
            {
                (config.ChatTabs[index - 1], config.ChatTabs[index]) = (config.ChatTabs[index], config.ChatTabs[index - 1]);
                plugin.SaveConfiguration();
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.MoveUp"));
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(index == config.ChatTabs.Count - 1))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowDown))
            {
                (config.ChatTabs[index + 1], config.ChatTabs[index]) = (config.ChatTabs[index], config.ChatTabs[index + 1]);
                plugin.SaveConfiguration();
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.MoveDown"));
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!tab.Removable))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.TrashAlt))
            {
                removed = true;
            }
        }

        if (!tab.Removable && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tabs.CannotRemoveDefault"));
        }
    }

    private void DrawTabDetails(ChatTab tab, string search)
    {
        ImGui.SetNextItemWidth(250);
        var name = tab.Name;
        if (ImGui.InputText(Loc.T("Tabs.NameLabel"), ref name, 60))
        {
            tab.Name = name;
            plugin.SaveConfiguration();
        }

        plugin.ChatWindowInstance.DrawTabNotifyModeCombo(tab);

        TabIconPicker.DrawButton(tab, plugin);

        var discordMode = tab.DiscordMode;
        var messengerStyle = tab.MessengerStyle;
        if (ChatWindow.DrawMessengerViewControls("settings" + tab.Id, Loc.T("Tabs.DiscordMode"), plugin.Configuration, ref discordMode, ref messengerStyle, false))
        {
            tab.DiscordMode = discordMode;
            tab.MessengerStyle = messengerStyle;
            plugin.InvalidateChatLayout();
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();

        var searching = !string.IsNullOrWhiteSpace(search);

        foreach (var group in ChannelDisplay.AllGroups)
        {
            var gridCategories = new List<ChatCategory>();
            foreach (var category in ChannelDisplay.AllCategories)
            {
                if (ChannelDisplay.GroupOf(category) == group
                    && category is not (ChatCategory.Linkshell or ChatCategory.CrossWorldLinkshell)
                    && ChannelDisplay.CategoryMatchesSearch(category, search))
                {
                    gridCategories.Add(category);
                }
            }

            if (searching && gridCategories.Count == 0)
            {
                continue;
            }

            using var groupId = ImRaii.PushId("group" + group);

            if (ImGuiComponents.IconButton(FontAwesomeIcon.Check))
            {
                foreach (var category in gridCategories)
                {
                    tab.IncludedChannels.Add(category);
                }

                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Tabs.SelectAllInGroup"));
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                foreach (var category in gridCategories)
                {
                    tab.IncludedChannels.Remove(category);
                }

                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Tabs.DeselectAllInGroup"));
            }

            ImGui.SameLine();
            if (searching)
            {
                ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            }

            var flags = group == ChatCategoryGroup.Standard ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
            var groupOpen = ImGui.CollapsingHeader(ChannelDisplay.GroupName(group), flags);

            if (!groupOpen)
            {
                continue;
            }

            for (var i = 0; i < gridCategories.Count; i++)
            {
                var category = gridCategories[i];
                var included = tab.IncludedChannels.Contains(category);

                bool toggled;
                using (ImRaii.PushColor(ImGuiCol.Text, ChannelDisplay.Color(category, plugin.Configuration)))
                {
                    toggled = ImGui.Checkbox(ChannelDisplay.CategoryName(category) + "##cat" + category, ref included);
                }

                if (toggled)
                {
                    if (included)
                    {
                        tab.IncludedChannels.Add(category);
                    }
                    else
                    {
                        tab.IncludedChannels.Remove(category);
                    }

                    plugin.SaveConfiguration();
                }

                if (CategoryTooltip(category) is { } tooltip && ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(tooltip);
                }

                if ((i + 1) % 3 != 0 && i < gridCategories.Count - 1)
                {
                    ImGui.SameLine();
                }
            }

            if (group == ChatCategoryGroup.Standard && !searching)
            {
                ImGui.Spacing();
                DrawLinkshellSection(tab, ChatCategory.Linkshell, NativeChannels.AllSlots(NativeChannels.GetExistingLinkshells()), tab.IncludedLinkshellNumbers, "LS");
                ImGui.Spacing();
                DrawLinkshellSection(tab, ChatCategory.CrossWorldLinkshell, NativeChannels.AllSlots(NativeChannels.GetExistingCrossWorldLinkshells()), tab.IncludedCrossWorldLinkshellNumbers, "CW");
            }
        }
    }

    private static string? CategoryTooltip(ChatCategory category) => category switch
    {
        ChatCategory.Notice => Loc.T("Channel.NoticeTooltip"),
        ChatCategory.Urgent => Loc.T("Channel.UrgentTooltip"),
        ChatCategory.Debug => Loc.T("Channel.DebugTooltip"),
        ChatCategory.SystemError => Loc.T("Channel.SystemErrorTooltip"),
        ChatCategory.AmbientBattle => Loc.T("Channel.AmbientBattleTooltip"),
        _ => null,
    };

    private void DrawLinkshellSection(ChatTab tab, ChatCategory category, List<(int Number, string Name)> slots, HashSet<int> included, string prefix)
    {
        var categoryIncluded = tab.IncludedChannels.Contains(category);
        if (ImGui.Checkbox(ChannelDisplay.CategoryName(category) + "##cat" + category, ref categoryIncluded))
        {
            if (categoryIncluded)
            {
                tab.IncludedChannels.Add(category);
            }
            else
            {
                tab.IncludedChannels.Remove(category);
            }

            plugin.SaveConfiguration();
        }

        if (!categoryIncluded)
        {
            return;
        }

        using var indent = ImRaii.PushIndent();
        foreach (var (number, name) in slots)
        {
            var label = name.Length > 0 ? $"{prefix}{number}: {name}" : $"{prefix}{number}";
            var isChecked = included.Count == 0 || included.Contains(number);
            if (ImGui.Checkbox(label + "##" + prefix + number, ref isChecked))
            {
                if (included.Count == 0)
                {
                    foreach (var (existingNumber, _) in slots)
                    {
                        included.Add(existingNumber);
                    }
                }

                if (isChecked)
                {
                    included.Add(number);
                }
                else
                {
                    included.Remove(number);
                }

                plugin.SaveConfiguration();
            }
        }
    }
}
