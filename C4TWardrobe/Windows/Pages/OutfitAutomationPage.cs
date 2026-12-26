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
    private OutfitRule? winner;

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

        if (enabled)
        {
            var manual = config.ManualOverride;
            if (ImGui.Checkbox(Loc.T("Automation.ManualOverride") + "##manualOverride", ref manual))
            {
                config.ManualOverride = manual;
                if (!manual)
                {
                    service.ClearManual();
                }

                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Automation.ManualOverrideTooltip"));
            }

            if (service.ManualActive)
            {
                UiKit.Callout(FontAwesomeIcon.HandPaper, UiKit.Warn, Loc.T("Automation.ManualActive"));
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Play, Loc.T("Automation.ManualResume")))
                {
                    service.ClearManual();
                    service.Run(OutfitTrigger.Manual, null);
                }
            }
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
                Priority = service.NextPriority(),
                Always = true,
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
        OutfitRule? duplicate = null;
        var move = (Index: -1, Delta: 0);
        var ordered = config.OutfitRules.Select((r, i) => (Rule: r, Index: i)).OrderByDescending(x => x.Rule.Priority).ThenByDescending(x => x.Index).Select(x => x.Rule).ToList();
        winner = service.Winner();
        for (var i = 0; i < ordered.Count; i++)
        {
            var rule = ordered[i];
            using var id = ImRaii.PushId(rule.Id.ToString());
            var action = DrawRule(rule, i, ordered.Count);
            if (action == -100)
            {
                remove = rule;
            }
            else if (action == -200)
            {
                duplicate = rule;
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
        else if (duplicate != null)
        {
            Duplicate(duplicate);
        }
        else if (move.Index >= 0)
        {
            var target = move.Index + move.Delta;
            if (target >= 0 && target < ordered.Count)
            {
                var a = ordered[move.Index];
                var b = ordered[target];
                if (a.Priority != b.Priority)
                {
                    (a.Priority, b.Priority) = (b.Priority, a.Priority);
                }
                else
                {
                    var ia = config.OutfitRules.IndexOf(a);
                    var ib = config.OutfitRules.IndexOf(b);
                    (config.OutfitRules[ia], config.OutfitRules[ib]) = (config.OutfitRules[ib], config.OutfitRules[ia]);
                }

                plugin.SaveConfiguration();
                service.Reevaluate();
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

        ImGui.SetNextWindowSize(new Vector2(470f * S, 0f));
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

    private void Duplicate(OutfitRule source)
    {
        var config = plugin.Configuration;
        var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<OutfitRule>(Newtonsoft.Json.JsonConvert.SerializeObject(source));
        if (copy == null)
        {
            return;
        }

        copy.Id = Guid.NewGuid();
        copy.Name = (source.Name.Length > 0 ? source.Name : Loc.T("Automation.NewRule", config.OutfitRules.Count + 1)) + Loc.T("Automation.CopySuffix");
        foreach (var other in config.OutfitRules.Where(r => r.Priority >= source.Priority))
        {
            other.Priority++;
        }

        copy.Priority = source.Priority - 1;
        var at = config.OutfitRules.IndexOf(source);
        config.OutfitRules.Insert(at < 0 ? config.OutfitRules.Count : at, copy);
        expanded.Add(copy.Id);
        plugin.SaveConfiguration();
        plugin.OutfitAutomation.Reevaluate();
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
            service.Reevaluate();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Min(240f * S, width * 0.35f));
        var name = rule.Name;
        if (ImGui.InputText("##ruleName", ref name, 60))
        {
            rule.Name = name;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        DrawPriority(rule);

        if (winner == rule)
        {
            ImGui.SameLine();
            WinnerBadge();
        }

        float ButtonWidth(FontAwesomeIcon icon)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                return MathF.Max(ImGui.GetFrameHeight(), ImGui.CalcTextSize(icon.ToIconString()).X + ImGui.GetStyle().FramePadding.X * 2f);
            }
        }

        var buttons = ButtonWidth(FontAwesomeIcon.ArrowUp) + ButtonWidth(FontAwesomeIcon.ArrowDown) + ButtonWidth(FontAwesomeIcon.Play) + ButtonWidth(FontAwesomeIcon.Copy) + ButtonWidth(FontAwesomeIcon.TrashAlt)
            + ImGui.GetStyle().ItemSpacing.X * 4f;
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(MathF.Max(ImGui.GetCursorScreenPos().X, start.X + width - buttons - 10f * S), ImGui.GetCursorScreenPos().Y));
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
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Copy))
        {
            result = -200;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.Duplicate"));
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

    private void DrawPriority(OutfitRule rule)
    {
        var ties = rule.Enabled
            ? plugin.Configuration.OutfitRules.Where(r => r != rule && r.Enabled && r.Priority == rule.Priority).Select(r => r.Name).ToList()
            : new List<string>();
        var tie = ties.Count > 0;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(tie ? UiKit.Warn : UiKit.Accent, FontAwesomeIcon.SortAmountUp.ToIconString());
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.PriorityTooltip"));
        }

        ImGui.SameLine(0f, 4f * S);
        ImGui.SetNextItemWidth(92f * S);
        var priority = rule.Priority;
        bool changed;
        using (ImRaii.PushColor(ImGuiCol.FrameBg, UiKit.Warn with { W = 0.28f }, tie))
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn, tie))
        {
            changed = ImGui.InputInt("##rulePriority", ref priority, 1, 5);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(tie ? Loc.T("Automation.PriorityTie", string.Join(", ", ties)) : Loc.T("Automation.PriorityTooltip"));
        }

        if (changed)
        {
            rule.Priority = Math.Clamp(priority, -999, 999);
            plugin.SaveConfiguration();
            plugin.OutfitAutomation.Reevaluate();
        }
    }

    private static void WinnerBadge()
    {
        var text = Loc.T("Automation.Winning");
        var drawList = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        float iconWidth;
        string icon = FontAwesomeIcon.Crown.ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            iconWidth = ImGui.CalcTextSize(icon).X;
        }

        var textSize = ImGui.CalcTextSize(text);
        var height = ImGui.GetFrameHeight();
        var size = new Vector2(iconWidth + textSize.X + 22f * S, height);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Good with { W = 0.18f }), height * 0.5f);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Good with { W = 0.55f }), height * 0.5f);
        var y = pos.Y + (height - textSize.Y) * 0.5f;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            drawList.AddText(new Vector2(pos.X + 9f * S, y), ImGui.GetColorU32(UiKit.Good), icon);
        }

        drawList.AddText(new Vector2(pos.X + 13f * S + iconWidth, y), ImGui.GetColorU32(UiKit.Good), text);
        ImGui.Dummy(size);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.WinningTooltip"));
        }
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

        parts.Add(rule.Always
            ? Loc.T(IsFallback(rule) ? "Automation.AlwaysFallback" : "Automation.Always")
            : triggers.Count > 0 ? string.Join(", ", triggers) : Loc.T("Automation.Trigger.Manual"));
        if (rule.ZoneKinds.Count > 0)
        {
            parts.Add(string.Join(", ", rule.ZoneKinds.Select(k => Loc.T("Automation.ZoneKind." + (ZoneKind)k))));
        }

        if (rule.Appearance is { } look && plugin.Configuration.Profiles.Find(p => p.Id == look) is { } profile)
        {
            parts.Add(Loc.T("Automation.SummaryLook", profile.Name));
        }

        if (rule.Weapons.Count > 0)
        {
            parts.Add(Loc.T("Automation.SummaryWeapons", string.Join(", ", rule.Weapons.Keys.Select(plugin.Weapons.JobAbbreviation).OrderBy(a => a))));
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
        var triggerStart = ImGui.GetCursorPosX();
        var mode = UiKit.SlideToggle("mode" + rule.Id, new[] { (FontAwesomeIcon.Infinity, Loc.T("Automation.Always")), (FontAwesomeIcon.Bolt, Loc.T("Automation.OnTrigger")) }, rule.Always ? 0 : 1);
        if (mode >= 0 && (mode == 0) != rule.Always)
        {
            rule.Always = mode == 0;
            plugin.SaveConfiguration();
            plugin.OutfitAutomation.Reevaluate();
        }

        if (rule.Always)
        {
            ImGui.SetCursorPosX(triggerStart);
            UiKit.Hint(Loc.T(IsFallback(rule) ? "Automation.FallbackHint" : "Automation.AlwaysHint"));
        }
        else
        {
            DrawTriggers(rule, triggerStart);
        }

        Label(FontAwesomeIcon.Clock, Loc.T("Automation.Time"));
        DrawTime(rule);

        Label(FontAwesomeIcon.CloudSun, Loc.T("Automation.Weather"));
        DrawWeatherPicker(rule);

        Label(FontAwesomeIcon.Bed, Loc.T("Automation.Pose"));
        DrawPose(rule);

        Label(FontAwesomeIcon.MapMarkedAlt, Loc.T("Automation.Zone"));
        DrawZoneKinds(rule);

        if (!rule.Always && OutfitAutomationService.HasCondition(rule))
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

        Label(FontAwesomeIcon.Shield, Loc.T("Automation.Weapon"));
        DrawWeapons(rule);
    }

    private static bool IsFallback(OutfitRule rule) => !OutfitAutomationService.HasCondition(rule) && rule.ZoneKinds.Count == 0 && rule.Jobs.Count == 0;

    private void DrawTriggers(OutfitRule rule, float triggerStart)
    {
        ImGui.SetCursorPosX(triggerStart);
        var changed = Chip(Loc.T("Automation.Trigger.Login"), ref rule.OnLoginField, FontAwesomeIcon.SignInAlt);
        ChipNext(Loc.T("Automation.Trigger.JobChange"), triggerStart);
        changed |= Chip(Loc.T("Automation.Trigger.JobChange"), ref rule.OnJobChangeField, FontAwesomeIcon.ExchangeAlt);
        ChipNext(Loc.T("Automation.Trigger.ZoneChange"), triggerStart);
        changed |= Chip(Loc.T("Automation.Trigger.ZoneChange"), ref rule.OnZoneChangeField, FontAwesomeIcon.MapMarkerAlt);
        ChipNext(Loc.T("Automation.Trigger.Gpose"), triggerStart);
        changed |= Chip(Loc.T("Automation.Trigger.Gpose"), ref rule.OnGposeField, FontAwesomeIcon.Camera);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.GposeTooltip"));
        }

        if (changed)
        {
            plugin.SaveConfiguration();
        }
    }

    private string weaponSearch = string.Empty;
    private uint weaponJob;
    private byte weaponStain1;
    private byte weaponStain2;

    private void DrawWeapons(OutfitRule rule)
    {
        var service = plugin.Weapons;
        var job = service.CurrentJob;
        var canTake = service.CanStore(rule, job);
        using (ImRaii.Disabled(!canTake))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Download, Loc.T("Automation.WeaponTake")))
            {
                if (service.FromCurrent() is { } weapon)
                {
                    rule.Weapons[job] = weapon;
                    plugin.SaveConfiguration();
                    service.Request();
                    status = Loc.T("Automation.WeaponTaken", service.JobAbbreviation(job));
                }
                else
                {
                    status = Loc.T("Automation.WeaponNone");
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canTake
                ? Loc.T("Automation.WeaponTakeTooltip", service.JobAbbreviation(job))
                : service.IsCombatJob(job) ? Loc.T("Automation.WeaponJobMissing") : Loc.T("Automation.WeaponNoCombat"));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Search, Loc.T("Automation.WeaponSearch")))
        {
            weaponSearch = string.Empty;
            weaponStain1 = 0;
            weaponStain2 = 0;
            weaponJob = canTake ? job : rule.Jobs.FirstOrDefault(service.IsCombatJob);
            weaponPicked = 0;
            ImGui.OpenPopup("##weaponSearch");
        }

        DrawWeaponSearch(rule);

        foreach (var (jobId, weapon) in rule.Weapons.OrderBy(w => service.JobAbbreviation(w.Key)).ToList())
        {
            using var id = ImRaii.PushId("w" + jobId);
            ImGui.SetCursorPosX(150f * S + 10f * S);
            var size = new Vector2(ImGui.GetFrameHeight());
            if (plugin.GameIcon(service.JobIcon(jobId)) is { } jobIcon)
            {
                ImGui.Image(jobIcon, size);
                ImGui.SameLine();
            }

            var item = service.Item(weapon.ItemId);
            if (item != null && plugin.GameIcon(item.Icon) is { } itemIcon)
            {
                ImGui.Image(itemIcon, size);
                ImGui.SameLine();
            }

            var conflicts = service.Conflicts(weapon);
            var text = service.JobAbbreviation(jobId) + "  ·  " + (item?.Name ?? "?");
            if (weapon.Mods.Count > 0)
            {
                text += "  ·  " + Loc.T("Automation.WeaponMods", weapon.Mods.Count);
            }

            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(conflicts.Count > 0 ? UiKit.Bad : jobId == job ? UiKit.Glow : ImGui.GetStyle().Colors[(int)ImGuiCol.Text], text);
            if (ImGui.IsItemHovered())
            {
                var tip = string.Join("\n", weapon.Mods.Select(m => m.Name));
                if (conflicts.Count > 0)
                {
                    tip = Loc.T("Automation.WeaponConflict", string.Join(", ", conflicts)) + (tip.Length > 0 ? "\n\n" + tip : string.Empty);
                }

                if (tip.Length > 0)
                {
                    ImGui.SetTooltip(tip);
                }
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton("##rmWeapon", FontAwesomeIcon.Times))
            {
                rule.Weapons.Remove(jobId);
                plugin.SaveConfiguration();
                service.Request();
            }
        }

        if (service.LastError is { } error && rule.Weapons.ContainsKey(job))
        {
            ImGui.SetCursorPosX(150f * S + 10f * S);
            ImGui.TextColored(UiKit.Bad, error);
        }
    }

    private uint weaponPicked;
    private readonly HashSet<string> weaponMods = new(StringComparer.OrdinalIgnoreCase);

    private void DrawWeaponSearch(OutfitRule rule)
    {
        var service = plugin.Weapons;
        ImGui.SetNextWindowSize(new Vector2(420f * S, 0f));
        using var popupStyle = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f) * S)
            .Push(ImGuiStyleVar.PopupRounding, 10f * S);
        using var popup = ImRaii.Popup("##weaponSearch");
        if (!popup)
        {
            return;
        }

        popupStyle.Dispose();
        var choices = service.CombatJobs().Where(j => service.CanStore(rule, j.Id)).ToList();
        DrawJobGrid(choices);
        if (weaponJob == 0)
        {
            WeaponEmpty(FontAwesomeIcon.HandPointUp, Loc.T("Automation.WeaponPickJob"));
            return;
        }

        ImGui.Spacing();
        var drawList = ImGui.GetWindowDrawList();
        var fieldStart = ImGui.GetCursorScreenPos();
        var fieldHeight = ImGui.GetFrameHeight() * 1.25f;
        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(34f * S, (fieldHeight - ImGui.GetTextLineHeight()) / 2f))
            .Push(ImGuiStyleVar.FrameRounding, fieldHeight / 2f))
        {
            if (ImGui.IsWindowAppearing())
            {
                ImGui.SetKeyboardFocusHere();
            }

            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##weaponText", Loc.T("Automation.WeaponSearchHint", service.JobName(weaponJob)), ref weaponSearch, 80))
            {
                weaponPicked = 0;
            }
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            drawList.AddText(fieldStart + new Vector2(13f * S, (fieldHeight - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(UiKit.Accent), FontAwesomeIcon.Search.ToIconString());
        }

        ImGui.Spacing();
        var results = service.Search(weaponJob, weaponSearch, 25);
        if (results.Count == 0 && weaponSearch.Trim().Length >= 2)
        {
            WeaponEmpty(FontAwesomeIcon.SearchMinus, Loc.T("Automation.WeaponNothing"));
        }
        else if (results.Count == 0)
        {
            DrawJobWeaponMods();
        }

        var cardHeight = ImGui.GetTextLineHeight() * 2.7f;
        if (results.Count > 0)
        {
            DrawResultList(rule, results, cardHeight);
        }

        if (service.Item(weaponPicked) is not { } picked)
        {
            if (results.Count > 0)
            {
                UiKit.Hint(Loc.T("Automation.WeaponPickHint"));
            }

            return;
        }

        DrawPickedFooter(rule, picked);
    }

    private void DrawResultList(OutfitRule rule, List<WeaponItem> results, float cardHeight)
    {
        var listHeight = MathF.Min(results.Count, 6) * (cardHeight + 4f * S) + 4f * S;
        using (var list = ImRaii.Child("##weaponResults", new Vector2(-1, listHeight), false))
        {
            if (list)
            {
                foreach (var entry in results)
                {
                    if (WeaponCard(entry, cardHeight, weaponPicked == entry.Id))
                    {
                        weaponPicked = entry.Id;
                        weaponStain1 = 0;
                        weaponStain2 = 0;
                        weaponMods.Clear();
                    }

                    if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    {
                        StoreWeapon(rule, entry);
                        ImGui.CloseCurrentPopup();
                        return;
                    }
                }
            }
        }
    }

    private void DrawJobWeaponMods()
    {
        var service = plugin.Weapons;
        if (!plugin.Wardrobe.PenumbraAvailable)
        {
            WeaponEmpty(FontAwesomeIcon.Keyboard, Loc.T("Automation.WeaponTypeMore"));
            return;
        }

        var mods = service.ModsForJob(weaponJob);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.Magic.ToIconString());
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Automation.JobModsHeader", service.JobName(weaponJob)));
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(service.ScanningJobMods ? Loc.T("Automation.WeaponModsScanning", service.JobScanRemaining) : Loc.T("Automation.WeaponModsFound2", mods.Count));
        if (mods.Count == 0)
        {
            WeaponEmpty(FontAwesomeIcon.Keyboard, service.ScanningJobMods ? Loc.T("Automation.WeaponTypeMore") : Loc.T("Automation.JobModsNone"));
            return;
        }

        var cardHeight = ImGui.GetTextLineHeight() * 2.7f;
        var listHeight = MathF.Min(mods.Count, 5) * (cardHeight + 4f * S) + 4f * S;
        using (var list = ImRaii.Child("##jobMods", new Vector2(-1, listHeight), false))
        {
            if (list)
            {
                foreach (var (directory, name, item) in mods)
                {
                    if (ModCard(directory, name, item, cardHeight, weaponPicked == item.Id && weaponMods.Contains(directory)))
                    {
                        weaponPicked = item.Id;
                        weaponStain1 = 0;
                        weaponStain2 = 0;
                        weaponMods.Clear();
                        weaponMods.Add(directory);
                    }
                }
            }
        }

        UiKit.Hint(Loc.T("Automation.JobModsHint"));
    }

    private bool ModCard(string directory, string name, WeaponItem item, float height, bool selected)
    {
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = ImGui.InvisibleButton("##mcard" + directory, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var anim = Motion.Towards("mcard" + directory, selected, 14f);
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.05f + 0.22f * anim + (hovered ? 0.08f : 0f) }), 8f * S);
        if (anim > 0.01f)
        {
            drawList.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.8f * anim }), 8f * S, ImDrawFlags.None, 1.5f * S);
        }

        var iconSize = height - 8f * S;
        var iconMin = pos + new Vector2(4f * S);
        drawList.AddRectFilled(iconMin, iconMin + new Vector2(iconSize), ImGui.GetColorU32(UiKit.Accent with { W = 0.18f }), 6f * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.Cube.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            drawList.AddText(iconMin + (new Vector2(iconSize) - glyphSize) / 2f, ImGui.GetColorU32(UiKit.Glow), glyph);
        }

        var textX = pos.X + iconSize + 14f * S;
        var line = ImGui.GetTextLineHeight();
        var right = pos.X + width - 6f * S;
        UiKit.FitText(drawList, new Vector2(textX, pos.Y + height / 2f - line), right, ImGui.GetColorU32(selected ? UiKit.Glow : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), name);
        var subX = textX;
        if (plugin.GameIcon(item.Icon) is { } icon)
        {
            drawList.AddImage(icon, new Vector2(subX, pos.Y + height / 2f + 1f * S), new Vector2(subX + line, pos.Y + height / 2f + 1f * S + line));
            subX += line + 5f * S;
        }

        UiKit.FitText(drawList, new Vector2(subX, pos.Y + height / 2f + 1f * S), right, ImGui.GetColorU32(UiKit.Muted), Loc.T("Automation.JobModsNeeds", item.Name));
        return clicked;
    }

    private void DrawPickedFooter(OutfitRule rule, WeaponItem picked)
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawWeaponMods(picked);
        var addLabel = Loc.T("Automation.WeaponAdd");
        var addWidth = ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Plus, addLabel);
        if (picked.DyeCount > 0)
        {
            var stains = plugin.Wardrobe.Stains();
            var space = ImGui.GetContentRegionAvail().X - addWidth - ImGui.GetStyle().ItemSpacing.X * 2f;
            var width = picked.DyeCount > 1 ? (space - ImGui.GetStyle().ItemSpacing.X) / 2f : space;
            DyeSwatch(weaponStain1, stains);
            OutfitEditor.StainPick("##ws1", ref weaponStain1, stains, width - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);
            if (picked.DyeCount > 1)
            {
                ImGui.SameLine();
                DyeSwatch(weaponStain2, stains);
                OutfitEditor.StainPick("##ws2", ref weaponStain2, stains, width - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);
            }

            ImGui.SameLine();
        }
        else
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - addWidth);
        }

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, addLabel))
        {
            StoreWeapon(rule, picked);
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawWeaponMods(WeaponItem picked)
    {
        if (!plugin.Wardrobe.PenumbraAvailable)
        {
            return;
        }

        var service = plugin.Weapons;
        var found = service.ModsFor(picked);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.Magic.ToIconString());
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Automation.WeaponModsHeader"));
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(service.ScanningMods ? Loc.T("Automation.WeaponModsScanning", service.ScanRemaining) : found.Count == 0 ? Loc.T("Automation.WeaponModsNone") : Loc.T("Automation.WeaponModsFound", found.Count));
        if (found.Count == 0)
        {
            ImGui.Spacing();
            return;
        }

        var startX = ImGui.GetCursorPosX();
        var first = true;
        foreach (var (directory, name) in found)
        {
            using var id = ImRaii.PushId("wm" + directory);
            if (!first)
            {
                ChipNext(name, startX);
            }

            first = false;
            var on = weaponMods.Contains(directory);
            if (Chip(name, ref on, FontAwesomeIcon.Cube))
            {
                if (on)
                {
                    weaponMods.Add(directory);
                }
                else
                {
                    weaponMods.Remove(directory);
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Automation.WeaponModTooltip"));
            }
        }

        if (weaponMods.Count > 1)
        {
            var chosen = found.Where(f => weaponMods.Contains(f.Directory)).ToList();
            for (var i = 0; i < chosen.Count; i++)
            {
                for (var j = i + 1; j < chosen.Count; j++)
                {
                    var mine = plugin.Wardrobe.ChangedItemNames(chosen[i].Directory, chosen[i].Name);
                    if (mine.Any(plugin.Wardrobe.ChangedItemNames(chosen[j].Directory, chosen[j].Name).Contains))
                    {
                        ImGui.TextColored(UiKit.Bad, Loc.T("Automation.WeaponConflict", chosen[i].Name + " ↔ " + chosen[j].Name));
                    }
                }
            }
        }

        ImGui.Spacing();
    }

    private void StoreWeapon(OutfitRule rule, WeaponItem entry)
    {
        var weapon = new RuleWeapon
        {
            Category = entry.Category,
            ItemId = entry.Id,
            Stain1 = entry.DyeCount > 0 ? weaponStain1 : (byte)0,
            Stain2 = entry.DyeCount > 1 ? weaponStain2 : (byte)0,
        };
        var modNames = plugin.Wardrobe.GetModList();
        foreach (var directory in weaponMods)
        {
            var name = modNames.GetValueOrDefault(directory, directory);
            weapon.Mods.Add(plugin.Wardrobe.CaptureCurrent(directory, name) ?? new WardrobeMod { Directory = directory, Name = name });
        }

        weaponMods.Clear();
        rule.Weapons[weaponJob] = weapon;
        plugin.SaveConfiguration();
        plugin.Weapons.Request();
        status = Loc.T("Automation.WeaponTaken", plugin.Weapons.JobName(weaponJob));
    }

    private void DrawJobGrid(List<(uint Id, string Abbreviation, string Name, int Group)> choices)
    {
        var service = plugin.Weapons;
        var size = 34f * S;
        var gap = 4f * S;
        var drawList = ImGui.GetWindowDrawList();
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var lastGroup = -1;
        var first = true;
        foreach (var job in choices)
        {
            if (!first)
            {
                var extra = job.Group != lastGroup ? 10f * S : 0f;
                ImGui.SameLine(0f, gap + extra);
                if (ImGui.GetCursorScreenPos().X + size > right)
                {
                    ImGui.NewLine();
                }
            }

            first = false;
            lastGroup = job.Group;
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton("##wjob" + job.Id, new Vector2(size)))
            {
                weaponJob = job.Id;
                weaponPicked = 0;
            }

            var hovered = ImGui.IsItemHovered();
            var selected = weaponJob == job.Id;
            var anim = Motion.Towards("wjob" + job.Id, selected, 14f);
            drawList.AddRectFilled(pos, pos + new Vector2(size), ImGui.GetColorU32(UiKit.Accent with { W = 0.08f + 0.3f * anim + (hovered ? 0.12f : 0f) }), 8f * S);
            if (anim > 0.01f)
            {
                drawList.AddRect(pos, pos + new Vector2(size), ImGui.GetColorU32(UiKit.Accent with { W = anim }), 8f * S, ImDrawFlags.None, 2f * S);
            }

            if (plugin.GameIcon(service.JobIcon(job.Id)) is { } icon)
            {
                var inset = 3f * S;
                var tint = selected || hovered ? Vector4.One : new Vector4(1f, 1f, 1f, 0.55f);
                drawList.AddImage(icon, pos + new Vector2(inset), pos + new Vector2(size - inset), Vector2.Zero, Vector2.One, ImGui.GetColorU32(tint));
            }

            if (hovered)
            {
                ImGui.SetTooltip(job.Name);
            }
        }

        if (weaponJob != 0)
        {
            ImGui.Spacing();
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Glow))
            {
                ImGui.TextUnformatted(service.JobName(weaponJob));
            }
        }
    }

    private bool WeaponCard(WeaponItem entry, float height, bool selected)
    {
        var service = plugin.Weapons;
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = ImGui.InvisibleButton("##wcard" + entry.Id, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var anim = Motion.Towards("wcard" + entry.Id, selected, 14f);
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.05f + 0.22f * anim + (hovered ? 0.08f : 0f) }), 8f * S);
        if (anim > 0.01f)
        {
            drawList.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.8f * anim }), 8f * S, ImDrawFlags.None, 1.5f * S);
        }

        var iconSize = height - 8f * S;
        if (plugin.GameIcon(entry.Icon) is { } icon)
        {
            drawList.AddImage(icon, pos + new Vector2(4f * S), pos + new Vector2(4f * S + iconSize));
        }

        var textX = pos.X + iconSize + 14f * S;
        var line = ImGui.GetTextLineHeight();
        var levelText = entry.Level > 0 ? Loc.T("Automation.WeaponLevel", entry.Level) : string.Empty;
        var levelWidth = levelText.Length > 0 ? ImGui.CalcTextSize(levelText).X + 14f * S : 0f;
        var right = pos.X + width - levelWidth - 6f * S;
        UiKit.FitText(drawList, new Vector2(textX, pos.Y + height / 2f - line), right, ImGui.GetColorU32(selected ? UiKit.Glow : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), entry.Name);
        UiKit.FitText(drawList, new Vector2(textX, pos.Y + height / 2f + 1f * S), right, ImGui.GetColorU32(UiKit.Muted), service.CategoryName(entry.Category));
        if (levelText.Length > 0)
        {
            var pillMin = new Vector2(pos.X + width - levelWidth - 4f * S, pos.Y + (height - line - 4f * S) / 2f);
            var pillMax = pillMin + new Vector2(levelWidth - 4f * S, line + 4f * S);
            drawList.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(UiKit.Accent with { W = 0.18f }), (line + 4f * S) / 2f);
            drawList.AddText(pillMin + new Vector2(5f * S, 2f * S), ImGui.GetColorU32(UiKit.Glow), levelText);
        }

        return clicked;
    }

    private static void DyeSwatch(byte stain, List<(byte Id, string Name, uint Color)> stains)
    {
        var size = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var rgb = stains.FirstOrDefault(s => s.Id == stain).Color;
        var center = pos + new Vector2(size / 2f);
        if (stain == 0)
        {
            drawList.AddCircle(center, size * 0.36f, ImGui.GetColorU32(UiKit.Muted), 0, 1.5f * S);
            drawList.AddLine(center + new Vector2(-size * 0.25f, size * 0.25f), center + new Vector2(size * 0.25f, -size * 0.25f), ImGui.GetColorU32(UiKit.Muted), 1.5f * S);
        }
        else
        {
            var color = new Vector4(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
            drawList.AddCircleFilled(center, size * 0.38f, ImGui.GetColorU32(color));
            drawList.AddCircle(center, size * 0.38f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.35f)), 0, 1f * S);
        }

        ImGui.Dummy(new Vector2(size));
        ImGui.SameLine();
    }

    private static void WeaponEmpty(FontAwesomeIcon icon, string text)
    {
        ImGui.Spacing();
        var width = ImGui.GetContentRegionAvail().X;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (width - ImGui.CalcTextSize(glyph).X) / 2f);
            ImGui.TextColored(UiKit.Accent with { W = 0.7f }, glyph);
        }

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - ImGui.CalcTextSize(text).X) / 2f));
        ImGui.TextColored(UiKit.Muted, text);
        ImGui.Spacing();
    }

    private static (int Hour, int Minute) EorzeaTime()
    {
        var minutes = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 144 / 7 / 60000;
        return ((int)(minutes / 60 % 24), (int)(minutes % 60));
    }

    private static FontAwesomeIcon DayIcon(int hour) => hour is >= 6 and < 18 ? FontAwesomeIcon.Sun : FontAwesomeIcon.Moon;

    private static Vector4 DayColor(int hour) => hour is >= 6 and < 18 ? new Vector4(1f, 0.82f, 0.35f, 1f) : new Vector4(0.7f, 0.75f, 1f, 1f);

    private static readonly (string Key, FontAwesomeIcon Icon, int From, int To)[] TimePresets =
    {
        ("Automation.TimeDay", FontAwesomeIcon.Sun, 6, 18),
        ("Automation.TimeNight", FontAwesomeIcon.Moon, 18, 6),
    };

    private readonly HashSet<Guid> customTime = new();

    private void DrawTime(OutfitRule rule)
    {
        var startX = ImGui.GetCursorPosX();
        var (hour, minute) = EorzeaTime();
        var always = !rule.UseTime;
        if (Chip(Loc.T("Automation.TimeAlways"), ref always, FontAwesomeIcon.Infinity))
        {
            rule.UseTime = false;
            customTime.Remove(rule.Id);
            plugin.SaveConfiguration();
        }

        var preset = -1;
        for (var i = 0; i < TimePresets.Length; i++)
        {
            var (key, icon, from, to) = TimePresets[i];
            var label = Loc.T(key) + $"  {from:00}–{to:00}";
            ChipNext(label, startX);
            var on = rule.UseTime && rule.FromHour == from && rule.ToHour == to && !customTime.Contains(rule.Id);
            if (on)
            {
                preset = i;
            }

            if (Chip(label, ref on, icon))
            {
                rule.UseTime = true;
                rule.FromHour = from;
                rule.ToHour = to;
                customTime.Remove(rule.Id);
                plugin.SaveConfiguration();
            }
        }

        var custom = rule.UseTime && preset < 0;
        var customLabel = Loc.T("Automation.TimeCustom");
        ChipNext(customLabel, startX);
        if (Chip(customLabel, ref custom, FontAwesomeIcon.SlidersH))
        {
            rule.UseTime = true;
            customTime.Add(rule.Id);
            plugin.SaveConfiguration();
        }

        ImGui.SetCursorPosX(startX);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(DayColor(hour), DayIcon(hour).ToIconString());
        }

        ImGui.SameLine();
        var inside = rule.UseTime && OutfitAutomationService.HourInRange(hour, rule.FromHour, rule.ToHour);
        var now = Loc.T("Automation.TimeNowFull", $"{hour:00}:{minute:00}");
        if (rule.UseTime)
        {
            now += "  ·  " + Loc.T(inside ? "Automation.TimeActive" : "Automation.TimeInactive");
        }

        ImGui.TextColored(inside ? UiKit.Good : UiKit.Muted, now);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.TimeTooltip"));
        }

        if (!custom)
        {
            return;
        }

        ImGui.SetCursorPosX(startX);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Automation.TimeFrom"));
        ImGui.SameLine();
        HourStepper("##fromHour", rule.FromHour, v => rule.FromHour = v);
        ImGui.SameLine(0f, 12f * S);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Automation.TimeTo"));
        ImGui.SameLine();
        HourStepper("##toHour", rule.ToHour, v => rule.ToHour = v);

        ImGui.SetCursorPosX(startX);
        DrawDayBar(rule, hour, minute);
        ImGui.SetCursorPosX(startX);
        UiKit.Hint(rule.FromHour == rule.ToHour
            ? Loc.T("Automation.TimeAllDay")
            : Loc.T(rule.FromHour < rule.ToHour ? "Automation.TimeSummary" : "Automation.TimeSummaryNight", $"{rule.FromHour:00}:00", $"{rule.ToHour:00}:00"));
    }

    private void HourStepper(string id, int value, Action<int> set)
    {
        using var pushId = ImRaii.PushId(id);
        if (ImGuiComponents.IconButton("##minus", FontAwesomeIcon.ChevronLeft))
        {
            set((value + 23) % 24);
            plugin.SaveConfiguration();
        }

        ImGui.SameLine(0f, 4f * S);
        var width = ImGui.CalcTextSize("00:00").X + 34f * S;
        var pos = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        var drawList = ImGui.GetWindowDrawList();
        ImGui.InvisibleButton("##value", new Vector2(width, height));
        if (ImGui.IsItemHovered())
        {
            var wheel = ImGui.GetIO().MouseWheel;
            if (wheel != 0f)
            {
                set(((value + (wheel > 0 ? 1 : -1)) % 24 + 24) % 24);
                plugin.SaveConfiguration();
            }

            ImGui.SetTooltip(Loc.T("Automation.HourWheel"));
        }

        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.12f }), height / 2f);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = DayIcon(value).ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph) * 0.8f;
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.8f, pos + new Vector2(9f * S, (height - glyphSize.Y) / 2f), ImGui.GetColorU32(DayColor(value)), glyph);
        }

        drawList.AddText(pos + new Vector2(26f * S, (height - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(ImGuiCol.Text), $"{value:00}:00");
        ImGui.SameLine(0f, 4f * S);
        if (ImGuiComponents.IconButton("##plus", FontAwesomeIcon.ChevronRight))
        {
            set((value + 1) % 24);
            plugin.SaveConfiguration();
        }
    }

    private static void DrawDayBar(OutfitRule rule, int hour, int minute)
    {
        var width = MathF.Min(360f * S, ImGui.GetContentRegionAvail().X);
        var height = 8f * S;
        var pos = ImGui.GetCursorScreenPos() + new Vector2(0f, 4f * S);
        var drawList = ImGui.GetWindowDrawList();
        var step = width / 24f;
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), height / 2f);
        for (var h = 0; h < 24; h++)
        {
            if (OutfitAutomationService.HourInRange(h, rule.FromHour, rule.ToHour))
            {
                var min = pos + new Vector2(h * step, 0f);
                drawList.AddRectFilled(min, min + new Vector2(step + 0.5f, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.75f }));
            }
        }

        var x = pos.X + (hour + minute / 60f) * step;
        drawList.AddLine(new Vector2(x, pos.Y - 3f * S), new Vector2(x, pos.Y + height + 3f * S), ImGui.GetColorU32(DayColor(hour)), 2f * S);
        foreach (var mark in new[] { 0, 6, 12, 18 })
        {
            drawList.AddText(new Vector2(pos.X + mark * step, pos.Y + height + 3f * S), ImGui.GetColorU32(UiKit.Muted), mark.ToString("00"));
        }

        ImGui.Dummy(new Vector2(width, height + ImGui.GetTextLineHeight() + 10f * S));
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.DayBarTooltip"));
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

    private void DrawPose(OutfitRule rule)
    {
        var startX = ImGui.GetCursorPosX();
        var any = !rule.InBed;
        if (Chip(Loc.T("Automation.PoseAny"), ref any, FontAwesomeIcon.Infinity))
        {
            rule.InBed = false;
            plugin.SaveConfiguration();
        }

        var label = Loc.T("Automation.PoseInBed");
        ChipNext(label, startX);
        var inBed = rule.InBed;
        if (Chip(label, ref inBed, FontAwesomeIcon.Bed))
        {
            rule.InBed = true;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.PoseInBedTooltip"));
        }

        if (rule.InBed)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(Loc.T(plugin.OutfitAutomation.LyingInBed() ? "Automation.PoseNowInBed" : "Automation.PoseNowUp"));
        }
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
                ChipNext(label, startX);
            }

            first = false;
            var on = rule.ZoneKinds.Contains((int)kind);
            var zoneIcon = kind switch
            {
                ZoneKind.City => FontAwesomeIcon.City,
                ZoneKind.Field => FontAwesomeIcon.Tree,
                ZoneKind.Housing => FontAwesomeIcon.Home,
                ZoneKind.HousingIndoor => FontAwesomeIcon.Couch,
                ZoneKind.GoldSaucer => FontAwesomeIcon.Dice,
                ZoneKind.Duty => FontAwesomeIcon.Dungeon,
                ZoneKind.Pvp => FontAwesomeIcon.FistRaised,
                _ => FontAwesomeIcon.UmbrellaBeach,
            };
            if (Chip(label, ref on, zoneIcon, plugin.OutfitAutomation.CurrentZoneKind() == kind))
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
        if (rule.ZoneKinds.Count == 0 && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.ZoneNow", Loc.T("Automation.ZoneKind." + plugin.OutfitAutomation.CurrentZoneKind())));
        }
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

    private static void ChipNext(string label, float startX)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(label).X + 40f * S)
        {
            ImGui.NewLine();
            ImGui.SetCursorPosX(startX);
        }
    }

    private static bool Chip(string label, ref bool value, FontAwesomeIcon? icon = null, bool here = false)
    {
        var size = new Vector2(ImGui.CalcTextSize(label).X + 38f * S, ImGui.GetFrameHeight() * 1.1f);
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##chip" + label, size);
        if (clicked)
        {
            value = !value;
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var anim = Motion.Towards("autochip" + ImGui.GetID("##chip" + label), value, 14f);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.06f + 0.38f * anim + (hovered ? 0.08f : 0f) }), size.Y / 2f);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.2f + 0.7f * anim }), size.Y / 2f, ImDrawFlags.None, 1f + anim * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = (icon ?? (value ? FontAwesomeIcon.Check : FontAwesomeIcon.Times)).ToIconString();
            var scale = 0.8f;
            var glyphSize = ImGui.CalcTextSize(glyph) * scale;
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * scale, pos + new Vector2(11f * S, (size.Y - glyphSize.Y) / 2f), ImGui.GetColorU32(value ? UiKit.Glow : UiKit.Muted), glyph);
        }

        drawList.AddText(pos + new Vector2(29f * S, (size.Y - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(value ? ImGuiCol.Text : ImGuiCol.TextDisabled), label);
        if (here)
        {
            var dot = new Vector2(pos.X + size.X - 6f * S, pos.Y + 6f * S);
            drawList.AddCircleFilled(dot, 3.5f * S, ImGui.GetColorU32(UiKit.Good));
            if (hovered)
            {
                ImGui.SetTooltip(Loc.T("Automation.YouAreHere"));
            }
        }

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

    private readonly HashSet<Guid> specificJobs = new();
    private readonly Dictionary<Guid, List<uint>> savedJobs = new();

    private void DrawJobPicker(OutfitRule rule)
    {
        var startX = ImGui.GetCursorPosX();
        var specific = rule.Jobs.Count > 0 || specificJobs.Contains(rule.Id);
        var pick = UiKit.SlideToggle("jobs" + rule.Id, new[] { (FontAwesomeIcon.Globe, Loc.T("Automation.AllJobs")), (FontAwesomeIcon.UserCog, Loc.T("Automation.SpecificJobs")) }, specific ? 1 : 0);
        if (pick == 0)
        {
            if (rule.Jobs.Count > 0)
            {
                savedJobs[rule.Id] = rule.Jobs.ToList();
            }

            rule.Jobs.Clear();
            specificJobs.Remove(rule.Id);
            plugin.SaveConfiguration();
        }
        else if (pick == 1)
        {
            specificJobs.Add(rule.Id);
            if (savedJobs.Remove(rule.Id, out var restored))
            {
                rule.Jobs.AddRange(restored);
                plugin.SaveConfiguration();
            }
        }

        var all = !(rule.Jobs.Count > 0 || specificJobs.Contains(rule.Id));
        if (!all)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(rule.Jobs.Count == 0 ? Loc.T("Automation.JobsPickHint") : Loc.T("Automation.JobsChosen", rule.Jobs.Count));
        }

        var reveal = Motion.Towards("jobgrid" + rule.Id, !all, 12f);
        if (reveal < 0.02f)
        {
            return;
        }

        using var fade = ImRaii.PushStyle(ImGuiStyleVar.Alpha, reveal * ImGui.GetStyle().Alpha);
        var combat = plugin.Weapons.CombatJobs().ToDictionary(j => j.Id, j => j.Group);
        var list = (jobs ?? new List<(uint, string, string, int)>())
            .Select(j => (Job: j, Group: j.Kind == 0 ? combat.GetValueOrDefault(j.Id, 3) : 4 + j.Kind))
            .OrderBy(j => j.Group).ThenBy(j => j.Job.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var size = 30f * S;
        var gap = 3f * S;
        var drawList = ImGui.GetWindowDrawList();
        var current = plugin.Weapons.CurrentJob;
        var lastGroup = -1;
        var changed = false;
        ImGui.SetCursorPosX(startX);
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var first = true;
        foreach (var (job, group) in list)
        {
            if (!first)
            {
                var newKind = group != lastGroup && (group >= 5 || lastGroup >= 5);
                ImGui.SameLine(0f, gap + (group != lastGroup ? 9f * S : 0f));
                if (newKind || ImGui.GetCursorScreenPos().X + size > right)
                {
                    ImGui.NewLine();
                    ImGui.SetCursorPosX(startX);
                }
            }

            first = false;
            lastGroup = group;
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton("##rjob" + job.Id, new Vector2(size)))
            {
                if (!rule.Jobs.Remove(job.Id))
                {
                    rule.Jobs.Add(job.Id);
                }

                changed = true;
            }

            var hovered = ImGui.IsItemHovered();
            var selected = rule.Jobs.Contains(job.Id);
            var anim = Motion.Towards("rjob" + rule.Id + job.Id, selected, 14f);
            drawList.AddRectFilled(pos, pos + new Vector2(size), ImGui.GetColorU32(UiKit.Accent with { W = 0.05f + 0.32f * anim + (hovered ? 0.12f : 0f) }), 7f * S);
            if (anim > 0.01f)
            {
                drawList.AddRect(pos, pos + new Vector2(size), ImGui.GetColorU32(UiKit.Accent with { W = anim }), 7f * S, ImDrawFlags.None, 1.5f * S);
            }

            if (plugin.GameIcon(plugin.Weapons.JobIcon(job.Id)) is { } icon)
            {
                var inset = 3f * S;
                var bright = selected || hovered || all;
                drawList.AddImage(icon, pos + new Vector2(inset), pos + new Vector2(size - inset), Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, bright ? 1f : 0.4f)));
            }

            if (job.Id == current)
            {
                drawList.AddCircleFilled(pos + new Vector2(size - 4f * S, 4f * S), 3f * S, ImGui.GetColorU32(UiKit.Good));
            }

            if (hovered)
            {
                ImGui.SetTooltip(job.Name + (job.Id == current ? "  ·  " + Loc.T("Automation.CurrentJob") : string.Empty));
            }
        }

        if (changed)
        {
            plugin.SaveConfiguration();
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
            plugin.OutfitAutomation.Reevaluate(false);
        }

        foreach (var look in looks)
        {
            if (ImGui.Selectable(look.Name + "##look" + look.Id, rule.Appearance == look.Id))
            {
                rule.Appearance = look.Id;
                plugin.SaveConfiguration();
                plugin.OutfitAutomation.Reevaluate(false);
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
        var showAll = plugin.Configuration.AutomationAllDesigns;
        if (ImGui.Checkbox(Loc.T("Automation.ShowAllDesigns"), ref showAll))
        {
            plugin.Configuration.AutomationAllDesigns = showAll;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Automation.ShowAllDesignsTooltip"));
        }

        ImGui.Separator();
        if (ImGui.Selectable(Loc.T("Automation.Unchanged"), chosen == null))
        {
            rule.Designs.Clear();
            plugin.SaveConfiguration();
            plugin.OutfitAutomation.Reevaluate(false);
        }

        foreach (var (guid, design) in designs.OrderBy(d => d.Value.FullPath, StringComparer.OrdinalIgnoreCase))
        {
            if (FolderMigration.Renamed(design.FullPath).StartsWith(DesignBuilder.BaseFolder + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!showAll && guid != chosen && !FolderMigration.Renamed(design.FullPath).StartsWith(DesignBuilder.Folder + "/", StringComparison.OrdinalIgnoreCase))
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
                plugin.OutfitAutomation.Reevaluate(false);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(design.FullPath);
            }
        }
    }
}
