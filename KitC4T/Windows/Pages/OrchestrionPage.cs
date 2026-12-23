using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin;
using KitC4T.Services;

namespace KitC4T.Windows.Pages;

internal sealed class OrchestrionPage
{
    private readonly Plugin plugin;

    public OrchestrionPage(Plugin plugin, IDalamudPluginInterface pluginInterface)
    {
        this.plugin = plugin;
    }

    private Configuration Config => plugin.Configuration;

    private OrchestrionMuteService Service => plugin.Orchestrion;

    public void Draw()
    {
        UiKit.PageHeader(FontAwesomeIcon.Music, Loc.T("Nav.Orchestrion"), Loc.T("Orchestrion.Description"));

        if (!Service.PorchLoaded)
        {
            UiKit.Callout(FontAwesomeIcon.ExclamationTriangle, UiKit.Warn, Loc.T("Orchestrion.RequiresPorch"));
        }

        var muted = Config.MuteOrchestrion;
        if (UiKit.Toggle(Loc.T("Orchestrion.MuteCheckbox") + "##porchMute", ref muted))
        {
            Config.MuteOrchestrion = muted;
            Save();
        }

        using (ImRaii.Disabled(!Config.MuteOrchestrion))
        {
            DrawCurrent();
            DrawCategories();
            DrawSituations();
            DrawOverrides();
        }

        UiKit.Section(Loc.T("Orchestrion.TimingHeader"));
        ImGui.SetNextItemWidth(UiKit.FieldWidth(240f));
        var delay = Config.OrchestrionDelayMs;
        if (ImGui.SliderInt(Loc.T("Orchestrion.Delay"), ref delay, 0, 15000, "%d ms"))
        {
            Config.OrchestrionDelayMs = delay;
            plugin.SaveConfiguration();
        }

        UiKit.HelpMarker(Loc.T("Orchestrion.DelayTooltip"));
    }

    private void Save()
    {
        plugin.SaveConfiguration();
        plugin.RefreshOrchestrion();
    }

    private static string CategoryName(string id) => Loc.T("Orchestrion.Cat." + id);

    private void DrawCurrent()
    {
        UiKit.Section(Loc.T("Orchestrion.Current"));
        if (Service.CurrentZone is not { } zone)
        {
            UiKit.Hint(Loc.T("Orchestrion.NoZone"));
            return;
        }

        var (mute, reason) = Service.Evaluate();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(mute ? UiKit.Warn : UiKit.Good, (mute ? FontAwesomeIcon.VolumeMute : FontAwesomeIcon.VolumeUp).ToIconString());
        }

        ImGui.SameLine();
        ImGui.TextUnformatted(zone.Name);
        ImGui.SameLine();
        ImGui.TextColored(UiKit.Muted, "· " + CategoryName(zone.Category));
        UiKit.Hint((mute ? Loc.T("Orchestrion.StateMuted") : Loc.T("Orchestrion.StatePlaying")) + " — " + Loc.T("Orchestrion.Reason." + reason));

        ImGui.Spacing();
        var current = Config.OrchestrionZoneOverrides.TryGetValue(zone.Territory, out var zoneMute) ? (zoneMute ? 2 : 1) : 0;
        var picked = UiKit.Segmented("##porchZone", new[] { Loc.T("Orchestrion.ZoneFollow"), Loc.T("Orchestrion.ZoneHear"), Loc.T("Orchestrion.ZoneMute") }, current);
        if (picked >= 0 && picked != current)
        {
            if (picked == 0)
            {
                Config.OrchestrionZoneOverrides.Remove(zone.Territory);
            }
            else
            {
                Config.OrchestrionZoneOverrides[zone.Territory] = picked == 2;
            }

            Save();
        }
    }

    private void DrawCategories()
    {
        UiKit.Section(Loc.T("Orchestrion.Where"));
        UiKit.Hint(Loc.T("Orchestrion.WhereHint"));
        foreach (var group in BgmZones.Groups)
        {
            var categories = BgmZones.All.Where(c => c.Group == group).ToArray();
            ImGui.Spacing();
            ImGui.TextColored(UiKit.Muted, Loc.T("Orchestrion.Group." + group));
            if (categories.Length > 1)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton(Loc.T("Orchestrion.All") + "##all" + group))
                {
                    foreach (var category in categories)
                    {
                        Config.OrchestrionHearCategories.Add(category.Id);
                    }

                    Save();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton(Loc.T("Orchestrion.None") + "##none" + group))
                {
                    foreach (var category in categories)
                    {
                        Config.OrchestrionHearCategories.Remove(category.Id);
                    }

                    Save();
                }
            }

            var startX = ImGui.GetCursorPosX();
            for (var i = 0; i < categories.Length; i++)
            {
                var category = categories[i];
                var label = CategoryName(category.Id);
                if (i > 0)
                {
                    UiKit.ChipSameLine(label, startX);
                }

                var on = Config.OrchestrionHearCategories.Contains(category.Id);
                if (UiKit.Chip(label, on, "porch" + category.Id, on ? FontAwesomeIcon.VolumeUp : category.Icon))
                {
                    if (on)
                    {
                        Config.OrchestrionHearCategories.Remove(category.Id);
                    }
                    else
                    {
                        Config.OrchestrionHearCategories.Add(category.Id);
                    }

                    Save();
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Loc.T("Orchestrion.CatTip." + category.Id));
                }
            }
        }
    }

    private void DrawSituations()
    {
        UiKit.Section(Loc.T("Orchestrion.Situations"));
        UiKit.Hint(Loc.T("Orchestrion.SituationsHint"));
        var labels = new[] { Loc.T("Orchestrion.ModeZone"), Loc.T("Orchestrion.ModeHear"), Loc.T("Orchestrion.ModeMute") };
        Situation("combat", labels, Config.OrchestrionCombatMode, v => Config.OrchestrionCombatMode = v);
        Situation("cutscene", labels, Config.OrchestrionCutsceneMode, v => Config.OrchestrionCutsceneMode = v);
        Situation("perform", labels, Config.OrchestrionPerformMode, v => Config.OrchestrionPerformMode = v);
    }

    private void Situation(string id, string[] labels, int value, System.Action<int> set)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Orchestrion.Situation." + id));
        ImGui.SameLine(UiKit.Scale * 190f);
        var picked = UiKit.Segmented("##porchSit" + id, labels, value);
        if (picked >= 0 && picked != value)
        {
            set(picked);
            Save();
        }
    }

    private void DrawOverrides()
    {
        UiKit.Section(Loc.T("Orchestrion.Overrides") + (Config.OrchestrionZoneOverrides.Count > 0 ? "  " + Config.OrchestrionZoneOverrides.Count : string.Empty));
        if (Config.OrchestrionZoneOverrides.Count == 0)
        {
            UiKit.Hint(Loc.T("Orchestrion.OverridesEmpty"));
            return;
        }

        uint? remove = null;
        foreach (var (territory, zoneMute) in Config.OrchestrionZoneOverrides.OrderBy(o => Service.Describe(o.Key).Name).ToList())
        {
            var zone = Service.Describe(territory);
            using var id = ImRaii.PushId((int)territory);
            if (UiKit.IconAction(FontAwesomeIcon.Trash, Loc.T("Orchestrion.OverrideRemove"), ImGui.GetFrameHeight() * 1.15f))
            {
                remove = territory;
            }

            ImGui.SameLine();
            var current = zoneMute ? 1 : 0;
            var picked = UiKit.Segmented("##ov", new[] { Loc.T("Orchestrion.ZoneHear"), Loc.T("Orchestrion.ZoneMute") }, current);
            if (picked >= 0 && picked != current)
            {
                Config.OrchestrionZoneOverrides[territory] = picked == 1;
                Save();
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(zone.Name);
            ImGui.SameLine();
            ImGui.TextColored(UiKit.Muted, "· " + CategoryName(zone.Category));
        }

        if (remove is { } gone)
        {
            Config.OrchestrionZoneOverrides.Remove(gone);
            Save();
        }
    }
}
