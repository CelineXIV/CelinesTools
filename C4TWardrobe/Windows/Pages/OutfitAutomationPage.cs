using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows.Pages;

internal sealed class OutfitAutomationPage
{
    private readonly Plugin plugin;
    private Dictionary<Guid, (string DisplayName, string FullPath, uint DisplayColor, bool ShownInQdb)> designs = new();
    private long designsAt;
    private List<(uint Id, string Abbreviation, string Name, int Kind)>? jobs;
    private string designSearch = string.Empty;
    private string? status;
    private bool openAutomationConfirm;
    private readonly HashSet<Guid> expanded = new();

    public OutfitAutomationPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    private static float S => ImGuiHelpers.GlobalScale;

    public void Draw()
    {
        var config = plugin.Configuration;
        var service = plugin.OutfitAutomation;
        UiKit.Hint(Loc.T("Automation.Description"));

        var enabled = config.OutfitAutomationEnabled;
        if (UiKit.Toggle(Loc.T("Automation.Enable") + "##autoEnable", ref enabled))
        {
            config.OutfitAutomationEnabled = enabled;
            plugin.SaveConfiguration();
        }

        DrawGlamourerAutomation();

        if (Environment.TickCount64 - designsAt > 5000)
        {
            designsAt = Environment.TickCount64;
            designs = plugin.GlamourerIpc.GetDesignList() ?? designs;
        }

        jobs ??= service.Jobs();

        using var disabled = ImRaii.Disabled(!enabled);
        UiKit.Section(Loc.T("Automation.RulesHeader"));
        UiKit.Hint(Loc.T("Automation.RulesHint"));
        if (service.LastAction.Length > 0)
        {
            ImGui.TextColored(UiKit.Good, Loc.T("Automation.Last", service.LastAction));
        }

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Automation.AddRule")))
        {
            var me = service.CurrentCharacter();
            var created = new OutfitRule
            {
                Name = Loc.T("Automation.NewRule", config.OutfitRules.Count + 1),
                CharacterName = me?.Name ?? string.Empty,
                CharacterWorld = me?.World ?? 0,
            };
            config.OutfitRules.Add(created);
            expanded.Add(created.Id);
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FileImport, Loc.T("Automation.Import")))
        {
            try
            {
                var count = service.ImportFromGlamourer();
                status = Loc.T("Automation.Imported", count);
            }
            catch (Exception ex)
            {
                status = ex.Message;
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.ImportTooltip"));
        }

        if (config.OutfitRules.Count > 1)
        {
            ImGui.SameLine();
            var allOpen = config.OutfitRules.All(r => expanded.Contains(r.Id));
            if (ImGuiComponents.IconButtonWithText(allOpen ? FontAwesomeIcon.CompressAlt : FontAwesomeIcon.ExpandAlt, Loc.T(allOpen ? "Automation.CollapseAll" : "Automation.ExpandAll")))
            {
                if (allOpen)
                {
                    expanded.Clear();
                }
                else
                {
                    expanded.UnionWith(config.OutfitRules.Select(r => r.Id));
                }
            }
        }

        if (status != null)
        {
            ImGui.TextColored(UiKit.Accent, status);
        }

        ImGui.Spacing();
        OutfitRule? remove = null;
        var move = (Index: -1, Delta: 0);
        for (var i = 0; i < config.OutfitRules.Count; i++)
        {
            var rule = config.OutfitRules[i];
            using var id = ImRaii.PushId(rule.Id.ToString());
            var action = DrawRule(rule, i, config.OutfitRules.Count);
            if (action == -100)
            {
                remove = rule;
            }
            else if (action != 0)
            {
                move = (i, action);
            }

            ImGui.Spacing();
        }

        if (remove != null)
        {
            config.OutfitRules.Remove(remove);
            plugin.SaveConfiguration();
        }
        else if (move.Index >= 0)
        {
            var target = move.Index + move.Delta;
            if (target >= 0 && target < config.OutfitRules.Count)
            {
                (config.OutfitRules[move.Index], config.OutfitRules[target]) = (config.OutfitRules[target], config.OutfitRules[move.Index]);
                plugin.SaveConfiguration();
            }
        }

        if (config.OutfitRules.Count == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.Magic, Loc.T("Automation.EmptyTitle"), Loc.T("Automation.EmptyText"), null, null);
        }
    }

    private void DrawGlamourerAutomation()
    {
        var glamourer = plugin.GlamourerConfig.AutomationEnabled;
        if (glamourer == true)
        {
            UiKit.Callout(FontAwesomeIcon.ExclamationTriangle, UiKit.Warn, Loc.T("Automation.GlamourerActive"));
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.PowerOff, Loc.T("Automation.GlamourerDisable")))
            {
                openAutomationConfirm = true;
            }
        }
        else if (glamourer == false)
        {
            UiKit.Hint(Loc.T("Automation.GlamourerOff"));
            if (ImGui.SmallButton(Loc.T("Automation.GlamourerEnable")))
            {
                status = plugin.GlamourerConfig.SetAutomationEnabled(true) ?? Loc.T("Automation.GlamourerChanged");
            }
        }

        if (openAutomationConfirm)
        {
            openAutomationConfirm = false;
            ImGui.OpenPopup("##glamAutoConfirm");
        }

        ImGui.SetNextWindowSize(new Vector2(420f * S, 0f));
        using var popup = ImRaii.Popup("##glamAutoConfirm");
        if (!popup)
        {
            return;
        }

        ImGui.TextColored(UiKit.Warn, Loc.T("GlamourerMods.ConfirmTitle"));
        ImGui.Separator();
        ImGui.TextWrapped(Loc.T("Automation.GlamourerConfirm"));
        ImGui.Spacing();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Check, Loc.T("GlamourerMods.ConfirmYes")))
        {
            status = plugin.GlamourerConfig.SetAutomationEnabled(false) ?? Loc.T("Automation.GlamourerChanged");
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Times, Loc.T("GlamourerMods.ConfirmNo")))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private int DrawRule(OutfitRule rule, int index, int count)
    {
        var result = 0;
        var service = plugin.OutfitAutomation;
        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);
        ImGui.Indent(10f * S);
        ImGui.Dummy(new Vector2(0f, 4f * S));

        var open = expanded.Contains(rule.Id);
        if (ImGuiComponents.IconButton(open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight))
        {
            if (!expanded.Remove(rule.Id))
            {
                expanded.Add(rule.Id);
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T(open ? "Automation.Collapse" : "Automation.Expand"));
        }

        ImGui.SameLine();
        var on = rule.Enabled;
        if (ImGui.Checkbox("##ruleOn", ref on))
        {
            rule.Enabled = on;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Min(260f * S, width * 0.4f));
        var name = rule.Name;
        if (ImGui.InputText("##ruleName", ref name, 60))
        {
            rule.Name = name;
            plugin.SaveConfiguration();
        }

        var buttons = ImGui.GetFrameHeight() * 4f + ImGui.GetStyle().ItemSpacing.X * 4f + 10f * S;
        ImGui.SameLine(width - buttons);
        using (ImRaii.Disabled(index == 0))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowUp))
            {
                result = -1;
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(index == count - 1))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowDown))
            {
                result = 1;
            }
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Play))
        {
            service.Run(OutfitTrigger.Manual, rule);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.TestTooltip"));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.TrashAlt))
        {
            result = -100;
        }

        if (!open)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X);
            ImGui.TextDisabled(Summary(rule));
        }
        else
        {
            DrawRuleBody(rule);
        }

        ImGui.Dummy(new Vector2(0f, 4f * S));
        ImGui.Unindent(10f * S);
        var end = new Vector2(start.X + width, ImGui.GetCursorScreenPos().Y);
        drawList.ChannelsSetCurrent(0);
        var active = rule.Enabled && plugin.Configuration.OutfitAutomationEnabled;
        drawList.AddRectFilled(start, end, ImGui.GetColorU32(UiKit.Accent with { W = active ? 0.07f : 0.03f }), 10f * S);
        drawList.AddRect(start, end, ImGui.GetColorU32(UiKit.Accent with { W = active ? 0.45f : 0.15f }), 10f * S);
        drawList.ChannelsMerge();
        return result;
    }

    private string Summary(OutfitRule rule)
    {
        var parts = new List<string>();
        var triggers = new List<string>();
        if (rule.OnLogin)
        {
            triggers.Add(Loc.T("Automation.Trigger.Login"));
        }

        if (rule.OnJobChange)
        {
            triggers.Add(Loc.T("Automation.Trigger.JobChange"));
        }

        if (rule.OnZoneChange)
        {
            triggers.Add(Loc.T("Automation.Trigger.ZoneChange"));
        }

        if (rule.OnGpose)
        {
            triggers.Add(Loc.T("Automation.Trigger.Gpose"));
        }

        parts.Add(triggers.Count > 0 ? string.Join(", ", triggers) : Loc.T("Automation.Trigger.Manual"));
        if (rule.ZoneKinds.Count > 0)
        {
            parts.Add(string.Join(", ", rule.ZoneKinds.Select(k => Loc.T("Automation.ZoneKind." + (ZoneKind)k))));
        }

        if (rule.Appearance is { } look && plugin.Configuration.Profiles.Find(p => p.Id == look) is { } profile)
        {
            parts.Add(Loc.T("Automation.SummaryLook", profile.Name));
        }

        if (rule.Designs.Count > 0)
        {
            parts.Add(Loc.T("Automation.SummaryOutfit", designs.TryGetValue(rule.Designs[0], out var design) ? design.DisplayName : "?"));
        }

        return string.Join("  ·  ", parts);
    }

    private void DrawRuleBody(OutfitRule rule)
    {
        Label(FontAwesomeIcon.User, Loc.T("Automation.Character"));
        DrawCharacterCombo(rule);

        Label(FontAwesomeIcon.Bolt, Loc.T("Automation.When"));
        var changed = Chip(Loc.T("Automation.Trigger.Login"), ref rule.OnLoginField);
        ImGui.SameLine();
        changed |= Chip(Loc.T("Automation.Trigger.JobChange"), ref rule.OnJobChangeField);
        ImGui.SameLine();
        changed |= Chip(Loc.T("Automation.Trigger.ZoneChange"), ref rule.OnZoneChangeField);
        UiKit.SameLineIfFits(ImGui.CalcTextSize(Loc.T("Automation.Trigger.Gpose")).X + 40f * S);
        changed |= Chip(Loc.T("Automation.Trigger.Gpose"), ref rule.OnGposeField);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.GposeTooltip"));
        }

        if (changed)
        {
            plugin.SaveConfiguration();
        }

        Label(FontAwesomeIcon.Clock, Loc.T("Automation.Time"));
        DrawTime(rule);

        Label(FontAwesomeIcon.CloudSun, Loc.T("Automation.Weather"));
        DrawWeatherPicker(rule);

        Label(FontAwesomeIcon.MapMarkedAlt, Loc.T("Automation.Zone"));
        DrawZoneKinds(rule);

        if (OutfitAutomationService.HasCondition(rule))
        {
            ImGui.SetCursorPosX(150f * S + 10f * S);
            UiKit.Hint(Loc.T("Automation.ConditionHint"));
        }

        Label(FontAwesomeIcon.Briefcase, Loc.T("Automation.Jobs"));
        DrawJobPicker(rule);

        Label(FontAwesomeIcon.UserAlt, Loc.T("Automation.Appearance"));
        DrawAppearance(rule);

        Label(FontAwesomeIcon.Tshirt, Loc.T("Automation.Outfit"));
        DrawOutfit(rule);
    }

    private void DrawTime(OutfitRule rule)
    {
        var use = rule.UseTime;
        if (ImGui.Checkbox("##useTime", ref use))
        {
            rule.UseTime = use;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!rule.UseTime))
        {
            var from = rule.FromHour;
            ImGui.SetNextItemWidth(90f * S);
            if (ImGui.SliderInt("##fromHour", ref from, 0, 23, "%02d:00"))
            {
                rule.FromHour = from;
                plugin.SaveConfiguration();
            }

            ImGui.SameLine();
            ImGui.TextUnformatted("–");
            ImGui.SameLine();
            var to = rule.ToHour;
            ImGui.SetNextItemWidth(90f * S);
            if (ImGui.SliderInt("##toHour", ref to, 0, 23, "%02d:00"))
            {
                rule.ToHour = to;
                plugin.SaveConfiguration();
            }
        }

        ImGui.SameLine();
        var hour = OutfitAutomationService.EorzeaHour();
        var inside = rule.UseTime && OutfitAutomationService.HourInRange(hour, rule.FromHour, rule.ToHour);
        ImGui.TextColored(inside ? UiKit.Good : UiKit.Muted, Loc.T("Automation.TimeNow", hour.ToString("00")));
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.TimeTooltip"));
        }
    }

    private void DrawWeatherPicker(OutfitRule rule)
    {
        var service = plugin.OutfitAutomation;
        var preview = rule.Weathers.Count == 0 ? Loc.T("Automation.AnyWeather") : string.Join(", ", rule.Weathers.Select(service.WeatherName));
        ImGui.SetNextItemWidth(MathF.Min(280f * S, ImGui.GetContentRegionAvail().X - 140f * S));
        using (var combo = ImRaii.Combo("##ruleWeather", preview, ImGuiComboFlags.HeightLarge))
        {
            if (combo)
            {
                if (ImGui.Selectable(Loc.T("Automation.AnyWeather"), rule.Weathers.Count == 0, ImGuiSelectableFlags.DontClosePopups))
                {
                    rule.Weathers.Clear();
                    plugin.SaveConfiguration();
                }

                ImGui.Separator();
                foreach (var (weatherId, weatherName, icon) in service.Weathers())
                {
                    if (plugin.GameIcon(icon) is { } texture)
                    {
                        ImGui.Image(texture, new System.Numerics.Vector2(ImGui.GetFrameHeight()));
                        ImGui.SameLine();
                    }

                    var has = rule.Weathers.Contains(weatherId);
                    if (ImGui.Checkbox(weatherName + "##w" + weatherId, ref has))
                    {
                        if (has)
                        {
                            rule.Weathers.Add(weatherId);
                        }
                        else
                        {
                            rule.Weathers.Remove(weatherId);
                        }

                        plugin.SaveConfiguration();
                    }
                }
            }
        }

        ImGui.SameLine();
        ImGui.TextDisabled(Loc.T("Automation.WeatherNow", service.WeatherName(service.CurrentWeather())));
    }

    private void DrawZoneKinds(OutfitRule rule)
    {
        var startX = ImGui.GetCursorPosX();
        var changed = false;
        var first = true;
        foreach (ZoneKind kind in Enum.GetValues(typeof(ZoneKind)))
        {
            var label = Loc.T("Automation.ZoneKind." + kind);
            if (!first)
            {
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(label).X + 40f * S)
                {
                    ImGui.NewLine();
                    ImGui.SetCursorPosX(startX);
                }
            }

            first = false;
            var on = rule.ZoneKinds.Contains((int)kind);
            if (Chip(label, ref on))
            {
                if (on)
                {
                    rule.ZoneKinds.Add((int)kind);
                }
                else
                {
                    rule.ZoneKinds.Remove((int)kind);
                }

                changed = true;
            }
        }

        if (changed)
        {
            plugin.SaveConfiguration();
        }

        ImGui.SetCursorPosX(startX);
        ImGui.TextDisabled(rule.ZoneKinds.Count == 0 ? Loc.T("Automation.AnyZone") : Loc.T("Automation.ZoneNow", Loc.T("Automation.ZoneKind." + plugin.OutfitAutomation.CurrentZoneKind())));
        if (rule.ZoneKinds.Contains((int)ZoneKind.HousingIndoor))
        {
            ImGui.SetCursorPosX(startX);
            DrawHouses(rule);
        }
    }

    private void DrawHouses(OutfitRule rule)
    {
        var automation = plugin.OutfitAutomation;
        var startX = ImGui.GetCursorPosX();
        ImGui.Spacing();
        ImGui.TextDisabled(Loc.T("Automation.HouseHeader"));
        var labels = new[] { Loc.T("Automation.HouseAny"), Loc.T("Automation.HouseOwn"), Loc.T("Automation.HouseSaved"), Loc.T("Automation.HouseForeign") };
        for (var i = 0; i < labels.Length; i++)
        {
            if (i > 0)
            {
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(labels[i]).X + 40f * S)
                {
                    ImGui.NewLine();
                    ImGui.SetCursorPosX(startX);
                }
            }

            var on = rule.HouseScope == i;
            using var houseId = ImRaii.PushId("house" + i);
            if (Chip(labels[i], ref on) && rule.HouseScope != i)
            {
                rule.HouseScope = i;
                plugin.SaveConfiguration();
            }
        }

        ImGui.SetCursorPosX(startX);
        var current = automation.CurrentHouse();
        if (current is { } here)
        {
            var own = automation.IsOwnHouse(here);
            ImGui.TextDisabled(Loc.T(own ? "Automation.HouseNowOwn" : "Automation.HouseNowForeign", automation.HouseName(here.Id)));
        }
        else
        {
            ImGui.TextDisabled(Loc.T("Automation.HouseNowNone"));
        }

        if (rule.HouseScope != OutfitAutomationService.HouseSaved)
        {
            return;
        }

        foreach (var house in rule.Houses.ToList())
        {
            ImGui.SetCursorPosX(startX);
            using var id = ImRaii.PushId("h" + house.Id);
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                rule.Houses.Remove(house);
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Automation.HouseRemove"));
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var isHere = current is { } c && OutfitAutomationService.SameHouse(c.Id, house.Id);
            if (isHere)
            {
                ImGui.TextColored(UiKit.Good, house.Name);
            }
            else
            {
                ImGui.TextUnformatted(house.Name);
            }
        }

        ImGui.SetCursorPosX(startX);
        var canAdd = current is { } add && rule.Houses.All(h => !OutfitAutomationService.SameHouse(h.Id, add.Id));
        using (ImRaii.Disabled(!canAdd))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Automation.HouseAddCurrent")) && current is { } adding)
            {
                rule.Houses.Add(new SavedHouse { Id = adding.Id, Name = automation.HouseName(adding.Id) });
                plugin.SaveConfiguration();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(current == null ? Loc.T("Automation.HouseAddOutside") : Loc.T("Automation.HouseAddTooltip"));
        }
    }

    private static void Label(FontAwesomeIcon icon, string text)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Accent, icon.ToIconString());
        }

        ImGui.SameLine(34f * S);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        ImGui.SameLine(150f * S);
    }

    private static bool Chip(string label, ref bool value)
    {
        var size = new Vector2(ImGui.CalcTextSize(label).X + 34f * S, ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##chip" + label, size);
        if (clicked)
        {
            value = !value;
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var anim = Motion.Towards("autochip" + label + pos.Y, value, 14f);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.08f + 0.35f * anim + (hovered ? 0.08f : 0f) }), size.Y / 2f);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.3f + 0.6f * anim }), size.Y / 2f);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = (value ? FontAwesomeIcon.Check : FontAwesomeIcon.Times).ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph) * 0.8f;
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.8f, pos + new Vector2(10f * S, (size.Y - glyphSize.Y) / 2f), ImGui.GetColorU32(value ? UiKit.Accent : UiKit.Muted), glyph);
        }

        drawList.AddText(pos + new Vector2(26f * S, (size.Y - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(value ? ImGuiCol.Text : ImGuiCol.TextDisabled), label);
        return clicked;
    }

    private void DrawCharacterCombo(OutfitRule rule)
    {
        var service = plugin.OutfitAutomation;
        string Display(string name, uint world) => name.Length == 0 ? Loc.T("Automation.AllCharacters") : world == 0 ? name : name + " @ " + service.WorldName(world);
        ImGui.SetNextItemWidth(MathF.Min(280f * S, ImGui.GetContentRegionAvail().X));
        using var combo = ImRaii.Combo("##ruleChar", Display(rule.CharacterName, rule.CharacterWorld));
        if (!combo)
        {
            return;
        }

        var options = new List<(string Name, uint World)> { (string.Empty, 0) };
        if (service.CurrentCharacter() is { } me)
        {
            options.Add(me);
        }

        foreach (var other in plugin.Configuration.OutfitRules)
        {
            options.Add((other.CharacterName, other.CharacterWorld));
        }

        foreach (var (name, world) in options.Distinct())
        {
            if (ImGui.Selectable(Display(name, world) + "##" + name + world, name == rule.CharacterName && world == rule.CharacterWorld))
            {
                rule.CharacterName = name;
                rule.CharacterWorld = world;
                plugin.SaveConfiguration();
            }
        }
    }

    private void DrawJobPicker(OutfitRule rule)
    {
        var list = jobs ?? new List<(uint, string, string, int)>();
        var preview = rule.Jobs.Count == 0
            ? Loc.T("Automation.AllJobs")
            : string.Join(", ", list.Where(j => rule.Jobs.Contains(j.Id)).Select(j => j.Abbreviation));
        ImGui.SetNextItemWidth(MathF.Min(280f * S, ImGui.GetContentRegionAvail().X));
        using var combo = ImRaii.Combo("##ruleJobs", preview, ImGuiComboFlags.HeightLarge);
        if (!combo)
        {
            return;
        }

        if (ImGui.Selectable(Loc.T("Automation.AllJobs"), rule.Jobs.Count == 0, ImGuiSelectableFlags.DontClosePopups))
        {
            rule.Jobs.Clear();
            plugin.SaveConfiguration();
        }

        var lastKind = -1;
        foreach (var job in list)
        {
            if (job.Kind != lastKind)
            {
                lastKind = job.Kind;
                ImGui.Separator();
                ImGui.TextDisabled(Loc.T("Automation.JobKind" + job.Kind));
            }

            var has = rule.Jobs.Contains(job.Id);
            if (ImGui.Checkbox(job.Abbreviation + "  " + job.Name + "##job" + job.Id, ref has))
            {
                if (has)
                {
                    rule.Jobs.Add(job.Id);
                }
                else
                {
                    rule.Jobs.Remove(job.Id);
                }

                plugin.SaveConfiguration();
            }
        }
    }

    private void DrawAppearance(OutfitRule rule)
    {
        var looks = plugin.Configuration.Profiles;
        var current = rule.Appearance is { } id ? looks.Find(p => p.Id == id) : null;
        var preview = rule.Appearance == null ? Loc.T("Automation.Unchanged") : current?.Name ?? Loc.T("Automation.DesignMissing");
        ImGui.SetNextItemWidth(MathF.Min(280f * S, ImGui.GetContentRegionAvail().X));
        using var combo = ImRaii.Combo("##ruleLook", preview);
        if (!combo)
        {
            return;
        }

        if (ImGui.Selectable(Loc.T("Automation.Unchanged"), rule.Appearance == null))
        {
            rule.Appearance = null;
            plugin.SaveConfiguration();
        }

        foreach (var look in looks)
        {
            if (ImGui.Selectable(look.Name + "##look" + look.Id, rule.Appearance == look.Id))
            {
                rule.Appearance = look.Id;
                plugin.SaveConfiguration();
            }
        }
    }

    private void DrawOutfit(OutfitRule rule)
    {
        var chosen = rule.Designs.Count > 0 ? rule.Designs[0] : (Guid?)null;
        var preview = chosen == null ? Loc.T("Automation.Unchanged") : designs.TryGetValue(chosen.Value, out var info) ? info.DisplayName : Loc.T("Automation.DesignMissing");
        if (rule.Designs.Count > 1)
        {
            preview += "  (+" + (rule.Designs.Count - 1) + ")";
        }

        ImGui.SetNextItemWidth(MathF.Min(280f * S, ImGui.GetContentRegionAvail().X));
        using var combo = ImRaii.Combo("##ruleOutfit", preview, ImGuiComboFlags.HeightLarge);
        if (!combo)
        {
            return;
        }

        if (ImGui.IsWindowAppearing())
        {
            designSearch = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##designSearch", Loc.T("Wardrobe.Search"), ref designSearch, 80);
        if (ImGui.Selectable(Loc.T("Automation.Unchanged"), chosen == null))
        {
            rule.Designs.Clear();
            plugin.SaveConfiguration();
        }

        foreach (var (guid, design) in designs.OrderBy(d => d.Value.FullPath, StringComparer.OrdinalIgnoreCase))
        {
            if (FolderMigration.Renamed(design.FullPath).StartsWith(DesignBuilder.BaseFolder + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (designSearch.Length > 0 && !design.FullPath.Contains(designSearch, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ImGui.Selectable(design.DisplayName + "##" + guid, chosen == guid))
            {
                rule.Designs.Clear();
                rule.Designs.Add(guid);
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(design.FullPath);
            }
        }
    }
}
