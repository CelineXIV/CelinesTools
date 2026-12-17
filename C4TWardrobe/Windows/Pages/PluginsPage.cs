using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows.Pages;

internal sealed class PluginsPage
{
    private readonly Plugin plugin;
    private readonly Func<CharactersPage> characters;
    private int selectedPlugin;
    private Guid? expandedTitleSet;
    private Guid? expandedMoodleSet;

    public PluginsPage(Plugin plugin, Func<CharactersPage> characters, Action<string, bool> setStatus)
    {
        this.plugin = plugin;
        this.characters = characters;
    }

    private static float S => ImGuiHelpers.GlobalScale;

    private Configuration Config => plugin.Configuration;

    public void Draw(float height)
    {
        var navWidth = 200f * S;
        using (var nav = ImRaii.Child("##pluginsNav", new Vector2(navWidth, height), true))
        {
            if (nav)
            {
                ImGui.Spacing();
                NavEntry(0, FontAwesomeIcon.Crown, "Honorific", plugin.Honorific.Available);
                NavEntry(1, FontAwesomeIcon.Smile, "Moodles", plugin.Moodles.Available);
                NavEntry(2, FontAwesomeIcon.HandPaper, "Slappy & Grabby", plugin.Wardrobe.SlappyGrabbyAvailable);
            }
        }

        ImGui.SameLine();
        using var content = ImRaii.Child("##pluginsContent", new Vector2(0f, height), true);
        if (!content)
        {
            return;
        }

        C4tTheme.DrawWatermark(plugin);
        if (selectedPlugin == 0)
        {
            DrawHonorific();
        }
        else if (selectedPlugin == 1)
        {
            DrawMoodles();
        }
        else
        {
            DrawSlappyGrabby();
        }
    }

    private void DrawSlappyGrabby()
    {
        UiKit.PageHeader(FontAwesomeIcon.HandPaper, "Slappy & Grabby", Loc.T("Plugins.SgAbout"));
        if (!plugin.Wardrobe.SlappyGrabbyAvailable)
        {
            UiKit.Callout(FontAwesomeIcon.InfoCircle, UiKit.Warn, Loc.T("Plugins.SgMissing"));
        }

        var partial = Config.AllowPartialUndress;
        if (UiKit.Toggle(Loc.T("Plugins.SgPartial") + "##sgPartial", ref partial))
        {
            Config.AllowPartialUndress = partial;
            plugin.SaveConfiguration();
            plugin.Wardrobe.PartialUndress = partial;
            plugin.Wardrobe.RelockSession();
        }

        UiKit.Hint(Loc.T("Plugins.SgPartialHint"));
    }

    private void NavEntry(int index, FontAwesomeIcon icon, string name, bool installed)
    {
        var selected = selectedPlugin == index;
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight() * 1.6f;
        var pos = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("##plugin" + index, new Vector2(width, height)))
        {
            selectedPlugin = index;
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var anim = Motion.Towards("pluginnav" + index, selected, 14f);
        var background = UiKit.Accent with { W = (0.2f * anim) + (hovered ? 0.07f : 0f) };
        if (background.W > 0.005f)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(background), 6f * S);
        }

        if (anim > 0.01f)
        {
            drawList.AddRectFilled(pos + new Vector2(0f, 5f * S), new Vector2(pos.X + 3f * S, pos.Y + height - 5f * S), ImGui.GetColorU32(UiKit.Accent with { W = anim }), 2f * S);
        }

        var lineHeight = ImGui.GetTextLineHeight();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            drawList.AddText(new Vector2(pos.X + 12f * S, pos.Y + (height - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(selected ? UiKit.Accent : UiKit.Muted), icon.ToIconString());
        }

        var textX = pos.X + 38f * S;
        drawList.AddText(new Vector2(textX, pos.Y + (height / 2f) - lineHeight), ImGui.GetColorU32(ImGuiCol.Text), name);
        drawList.AddText(new Vector2(textX, pos.Y + (height / 2f)), ImGui.GetColorU32(installed ? UiKit.Good : UiKit.Muted), Loc.T(installed ? "Plugins.Installed" : "Plugins.NotInstalled"));
    }

    private void DrawHonorific()
    {
        UiKit.PageHeader(FontAwesomeIcon.Crown, "Honorific", Loc.T("Sets.HonorificAbout"));
        if (!plugin.Honorific.Available)
        {
            UiKit.Callout(FontAwesomeIcon.InfoCircle, UiKit.Warn, Loc.T("Plugins.HonorificMissing"));
        }

        var sets = Config.TitleSets;
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Sets.AddTitleSet")))
        {
            var created = new TitleSet { Name = Loc.T("Sets.NewName", sets.Count + 1) };
            sets.Add(created);
            expandedTitleSet = created.Id;
            plugin.SaveConfiguration();
        }

        DrawActiveLine(plugin.Profiles.TitleSetFor(plugin.Profiles.Active)?.Name);
        UiKit.Hint(Loc.T("Sets.TitleRule"));
        ImGui.Spacing();

        DrawSetList(
            sets,
            set => set.Id,
            set => set.Name,
            (set, name) => set.Name = name,
            set => set.Enabled,
            (set, on) => set.Enabled = on,
            set => set.Profile,
            (set, profile) => set.Profile = profile,
            set => Loc.T("Sets.TitleCount", set.Titles.Count),
            ref expandedTitleSet,
            set => characters().DrawCharacterTitles(set),
            set => plugin.Profiles.TitleSetFor(plugin.Profiles.Active) == set);

        if (sets.Count == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.Crown, Loc.T("Sets.EmptyTitles"), Loc.T("Sets.EmptyTitlesText"), null, null);
        }
    }

    private void DrawMoodles()
    {
        UiKit.PageHeader(FontAwesomeIcon.Smile, "Moodles", Loc.T("Sets.MoodlesAbout"));
        if (!plugin.Moodles.Available)
        {
            UiKit.Callout(FontAwesomeIcon.InfoCircle, UiKit.Warn, Loc.T("Plugins.MoodlesMissing"));
        }

        UiKit.Hint(Loc.T("Sets.MoodlesCreateHint"));
        ImGui.Spacing();

        var sets = Config.MoodleSets;
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Sets.AddMoodleSet")))
        {
            var created = new MoodleSet { Name = Loc.T("Sets.NewName", sets.Count + 1) };
            sets.Add(created);
            expandedMoodleSet = created.Id;
            plugin.SaveConfiguration();
        }

        var activeSets = plugin.Profiles.MoodleSetsFor(plugin.Profiles.Active);
        DrawActiveLine(activeSets.Count > 0 ? string.Join(", ", activeSets.Select(s => s.Name)) : null);
        UiKit.Hint(Loc.T("Sets.MoodleRule"));
        ImGui.Spacing();

        DrawSetList(
            sets,
            set => set.Id,
            set => set.Name,
            (set, name) => set.Name = name,
            set => set.Enabled,
            (set, on) => set.Enabled = on,
            set => set.Profile,
            (set, profile) => set.Profile = profile,
            set => Loc.T("Sets.MoodleCount", set.Moodles.Count + set.Presets.Count),
            ref expandedMoodleSet,
            set => characters().DrawMoodleList(set.Moodles, set.Presets, plugin.Profiles.ReapplyPluginExtras),
            set => activeSets.Contains(set));

        if (sets.Count == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.Smile, Loc.T("Sets.EmptyMoodles"), Loc.T("Sets.EmptyMoodlesText"), null, null);
        }
    }

    private void DrawActiveLine(string? activeName)
    {
        var who = plugin.Profiles.Active?.Name ?? Loc.T("Sets.NoCharacterWorn");
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        if (activeName != null)
        {
            ImGui.TextColored(UiKit.Good, Loc.T("Sets.ActiveNow", activeName, who));
        }
        else
        {
            ImGui.TextDisabled(Loc.T("Sets.NoneActive", who));
        }
    }

    private void DrawSetList<T>(
        List<T> sets,
        Func<T, Guid> idOf,
        Func<T, string> nameOf,
        Action<T, string> setName,
        Func<T, bool> enabledOf,
        Action<T, bool> setEnabled,
        Func<T, Guid?> profileOf,
        Action<T, Guid?> setProfile,
        Func<T, string> summaryOf,
        ref Guid? expanded,
        Action<T> drawBody,
        Func<T, bool> isActive)
        where T : class
    {
        T? remove = null;
        var move = (Index: -1, Delta: 0);
        for (var i = 0; i < sets.Count; i++)
        {
            var set = sets[i];
            using var id = ImRaii.PushId(idOf(set).ToString());
            var drawList = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            drawList.ChannelsSplit(2);
            drawList.ChannelsSetCurrent(1);
            ImGui.Indent(10f * S);
            ImGui.Dummy(new Vector2(0f, 4f * S));

            var open = expanded == idOf(set);
            if (ImGuiComponents.IconButton(open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight))
            {
                expanded = open ? null : idOf(set);
                open = !open;
            }

            ImGui.SameLine();
            var on = enabledOf(set);
            if (ImGui.Checkbox("##setOn", ref on))
            {
                setEnabled(set, on);
                Changed();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Sets.EnabledTooltip"));
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(MathF.Min(220f * S, width * 0.32f));
            var name = nameOf(set);
            if (ImGui.InputText("##setName", ref name, 60))
            {
                setName(set, name);
                plugin.SaveConfiguration();
            }

            ImGui.SameLine();
            DrawAssignCombo(profileOf(set), profile =>
            {
                setProfile(set, profile);
                Changed();
            }, MathF.Min(200f * S, width * 0.28f));

            var buttons = ImGui.GetFrameHeight() * 3f + ImGui.GetStyle().ItemSpacing.X * 3f + 10f * S;
            ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), width - buttons));
            using (ImRaii.Disabled(i == 0))
            {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowUp))
                {
                    move = (i, -1);
                }
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(i == sets.Count - 1))
            {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowDown))
                {
                    move = (i, 1);
                }
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.TrashAlt))
            {
                ImGui.OpenPopup("##deleteSet");
            }

            if (UiKit.ConfirmPopup("##deleteSet", Loc.T("Sets.DeleteConfirm", nameOf(set)), Loc.T("Sets.Delete")))
            {
                remove = set;
            }

            var active = isActive(set);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X);
            var summary = summaryOf(set);
            if (active)
            {
                ImGui.TextColored(UiKit.Good, summary + "  ·  " + Loc.T("Sets.ActiveBadge"));
            }
            else
            {
                ImGui.TextDisabled(summary + (enabledOf(set) ? string.Empty : "  ·  " + Loc.T("Sets.Off")));
            }

            if (open)
            {
                ImGui.Spacing();
                drawBody(set);
            }

            ImGui.Dummy(new Vector2(0f, 4f * S));
            ImGui.Unindent(10f * S);
            var end = new Vector2(start.X + width, ImGui.GetCursorScreenPos().Y);
            drawList.ChannelsSetCurrent(0);
            drawList.AddRectFilled(start, end, ImGui.GetColorU32(UiKit.Accent with { W = active ? 0.08f : 0.03f }), 10f * S);
            drawList.AddRect(start, end, ImGui.GetColorU32(active ? UiKit.Good with { W = 0.55f } : UiKit.Accent with { W = enabledOf(set) ? 0.35f : 0.12f }), 10f * S);
            drawList.ChannelsMerge();
            ImGui.Spacing();
        }

        if (remove != null)
        {
            sets.Remove(remove);
            Changed();
        }
        else if (move.Index >= 0)
        {
            var target = move.Index + move.Delta;
            if (target >= 0 && target < sets.Count)
            {
                (sets[move.Index], sets[target]) = (sets[target], sets[move.Index]);
                Changed();
            }
        }
    }

    private void DrawAssignCombo(Guid? current, Action<Guid?> assign, float width)
    {
        var profile = current is { } id ? Config.Profiles.Find(p => p.Id == id) : null;
        var label = profile != null ? profile.Name : current != null ? Loc.T("Sets.MissingCharacter") : Loc.T("Plugins.General");
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("##setAssign", label))
        {
            if (combo)
            {
                if (ImGui.Selectable(Loc.T("Plugins.General") + "##general", current == null))
                {
                    assign(null);
                }

                if (Config.Profiles.Count > 0)
                {
                    ImGui.Separator();
                }

                foreach (var candidate in Config.Profiles)
                {
                    var text = candidate.Name + (plugin.Profiles.Active == candidate ? "  · " + Loc.T("Plugins.Worn") : string.Empty);
                    if (ImGui.Selectable(text + "##p" + candidate.Id, current == candidate.Id))
                    {
                        assign(candidate.Id);
                    }
                }
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Sets.AssignTooltip"));
        }
    }

    private void Changed()
    {
        plugin.SaveConfiguration();
        plugin.Profiles.ReapplyPluginExtras();
    }
}
