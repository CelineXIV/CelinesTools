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

namespace C4TWardrobe.Windows;

internal sealed class LockedModsPage
{
    private readonly Plugin plugin;
    private readonly Action<string, bool> setStatus;
    private readonly string previewRoot;
    private readonly Dictionary<string, (bool? Matches, long At)> defaultCache = new(StringComparer.OrdinalIgnoreCase);
    private Owner? variantOwner;
    private bool openVariantPopup;
    private string variantName = string.Empty;
    private string? selectedDirectory;
    private int? pendingPriority;
    private string? pendingPriorityDirectory;

    public LockedModsPage(Plugin plugin, Action<string, bool> setStatus, string previewRoot)
    {
        this.plugin = plugin;
        this.setStatus = setStatus;
        this.previewRoot = previewRoot;
    }

    private sealed record Owner(FontAwesomeIcon Icon, string Name, List<WardrobeMod> Mods, Func<string, string> SaveVariant);

    private Configuration Config => plugin.Configuration;

    public Action? Close { get; set; }

    private static float S => ImGuiHelpers.GlobalScale;

    private WardrobeService Wardrobe => plugin.Wardrobe;

    public void Draw(float height)
    {
        var startY = ImGui.GetCursorPosY();
        var groups = Wardrobe.LockedModsBySlot();
        var all = groups.SelectMany(g => g.Mods).ToList();

        DrawTopRow(all.Count);
        UiKit.PageHeader(FontAwesomeIcon.Lock, Loc.T("Locked.Header"), Loc.T("Locked.Hint"));

        var remaining = MathF.Max(120f * S, height - (ImGui.GetCursorPosY() - startY));
        if (all.Count == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.LockOpen, Loc.T("Locked.EmptyTitle"), Loc.T("Locked.None"), Loc.T("Locked.Back"), () => Close?.Invoke());
            return;
        }

        if (selectedDirectory == null || !all.Any(m => Same(m.Directory, selectedDirectory)))
        {
            selectedDirectory = all[0].Directory;
        }

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var totalWidth = ImGui.GetContentRegionAvail().X;
        var listWidth = Math.Clamp(totalWidth * 0.42f, 230f * S, 380f * S);
        if (totalWidth - listWidth - spacing < 260f * S)
        {
            listWidth = totalWidth * 0.5f;
        }

        using (var list = ImRaii.Child("##lockedList", new Vector2(listWidth, remaining), true))
        {
            if (list)
            {
                DrawList(groups);
            }
        }

        ImGui.SameLine();
        using (var detail = ImRaii.Child("##lockedDetail", new Vector2(0f, remaining), true))
        {
            if (detail)
            {
                var selected = all.LastOrDefault(m => Same(m.Directory, selectedDirectory));
                if (selected != null)
                {
                    DrawDetail(selected, groups);
                }
            }
        }
    }

    private void DrawTopRow(int count)
    {
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ArrowLeft, Loc.T("Locked.Back")))
        {
            Close?.Invoke();
        }

        if (count == 0)
        {
            return;
        }

        var label = Loc.T("Locked.ReleaseAll");
        var saveAllLabel = Loc.T("Locked.SaveAllDefault");
        var width = ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.LockOpen, label);
        var saveAllWidth = ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Upload, saveAllLabel);
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - width - saveAllWidth - ImGui.GetStyle().ItemSpacing.X);
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Upload, saveAllLabel))
        {
            ImGui.OpenPopup("##saveAllDefault");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Locked.SaveAllDefaultTooltip"));
        }

        using (var confirm = ImRaii.Popup("##saveAllDefault"))
        {
            if (confirm)
            {
                using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 26f))
                {
                    ImGui.TextUnformatted(Loc.T("Locked.SaveAllDefaultConfirm", count));
                }

                ImGui.Spacing();
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Upload, saveAllLabel))
                {
                    string? error = null;
                    foreach (var mod in Wardrobe.LockedMods())
                    {
                        error ??= Wardrobe.WritePenumbraDefault(mod.Directory, mod.Name, mod.Enabled, mod.Priority, mod.Settings);
                    }

                    defaultCache.Clear();
                    setStatus(error ?? Loc.T("Locked.SavedAllDefault"), error != null);
                    ImGui.CloseCurrentPopup();
                }

                ImGui.SameLine();
                if (ImGui.Button(Loc.T("Common.Cancel")))
                {
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        ImGui.SameLine();
        if (UiKit.DangerButton(FontAwesomeIcon.LockOpen, label))
        {
            ImGui.OpenPopup("##releaseAllLocked");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Locked.ReleaseAllTooltip"));
        }

        if (UiKit.ConfirmPopup("##releaseAllLocked", Loc.T("Locked.ReleaseAllConfirm", count), label))
        {
            foreach (var mod in Wardrobe.LockedMods())
            {
                Wardrobe.ReleaseLockedMod(mod.Directory);
            }

            setStatus(Loc.T("Locked.ReleasedAll"), false);
        }
    }

    private void DrawList(List<(byte Slot, List<SessionMod> Mods)> groups)
    {
        foreach (var (slot, mods) in groups)
        {
            DrawGroupHeader(slot);
            foreach (var mod in mods)
            {
                DrawRow(slot, mod);
            }

            ImGui.Spacing();
        }
    }

    private void DrawGroupHeader(byte slot)
    {
        var (icon, title, detail) = Describe(slot);
        ImGui.Spacing();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(UiKit.Accent, icon.ToIconString());
        }

        ImGui.SameLine(0, 6f * S);
        ImGui.TextColored(UiKit.Accent, title.ToUpperInvariant());
        if (!string.IsNullOrEmpty(detail))
        {
            ImGui.SameLine(0, 6f * S);
            ImGui.TextDisabled(UiKit.Ellipsize(detail, ImGui.GetContentRegionAvail().X));
        }
    }

    private void DrawRow(byte slot, SessionMod mod)
    {
        var selected = Same(mod.Directory, selectedDirectory);
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight() * 1.25f;
        var pos = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("##row" + slot + mod.Directory, new Vector2(width, height)))
        {
            selectedDirectory = mod.Directory;
            pendingPriority = null;
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var anim = Motion.Towards("lockedrow" + slot + mod.Directory, selected, 14f);
        var background = UiKit.Accent with { W = (0.2f * anim) + (hovered ? 0.07f : 0f) };
        if (background.W > 0.005f)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(background), 6f * S);
        }

        if (anim > 0.01f)
        {
            drawList.AddRectFilled(pos + new Vector2(0f, 4f * S), new Vector2(pos.X + 3f * S, pos.Y + height - 4f * S), ImGui.GetColorU32(UiKit.Accent with { W = anim }), 2f * S);
        }

        var centerY = pos.Y + (height / 2f);
        var dotColor = mod.Enabled ? UiKit.Good : UiKit.Muted;
        drawList.AddCircleFilled(new Vector2(pos.X + 14f * S, centerY), 4f * S, ImGui.GetColorU32(dotColor));

        var badge = mod.Enabled ? "P " + mod.Priority : Loc.T("Locked.Off");
        var badgeSize = ImGui.CalcTextSize(badge);
        var badgePad = new Vector2(7f * S, 2f * S);
        var badgeMax = new Vector2(pos.X + width - 6f * S, centerY + (badgeSize.Y / 2f) + badgePad.Y);
        var badgeMin = new Vector2(badgeMax.X - badgeSize.X - (badgePad.X * 2f), centerY - (badgeSize.Y / 2f) - badgePad.Y);
        drawList.AddRectFilled(badgeMin, badgeMax, ImGui.GetColorU32((mod.Enabled ? UiKit.Accent : UiKit.Muted) with { W = 0.16f }), 10f * S);
        drawList.AddText(badgeMin + badgePad, ImGui.GetColorU32(mod.Enabled ? ImGuiCol.Text : ImGuiCol.TextDisabled), badge);

        var textX = pos.X + 26f * S;
        var textWidth = badgeMin.X - textX - 8f * S;
        drawList.AddText(new Vector2(textX, centerY - (ImGui.GetTextLineHeight() / 2f)), ImGui.GetColorU32(mod.Enabled ? ImGuiCol.Text : ImGuiCol.TextDisabled), UiKit.Ellipsize(mod.Name, textWidth));

        if (hovered && ImGui.CalcTextSize(mod.Name).X > textWidth)
        {
            ImGui.SetTooltip(mod.Name);
        }
    }

    private void DrawDetail(SessionMod mod, List<(byte Slot, List<SessionMod> Mods)> groups)
    {
        using (plugin.NavFont?.Push())
        {
            using (ImRaii.TextWrapPos(0f))
            {
                ImGui.TextColored(UiKit.Glow, mod.Name);
            }
        }

        if (!Same(mod.Name, mod.Directory))
        {
            ImGui.TextDisabled(UiKit.Ellipsize(mod.Directory, ImGui.GetContentRegionAvail().X));
        }

        var sources = groups.Where(g => g.Mods.Any(m => Same(m.Directory, mod.Directory))).Select(g => Describe(g.Slot)).ToList();
        foreach (var (icon, title, detail) in sources)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.TextColored(UiKit.Muted, icon.ToIconString());
            }

            ImGui.SameLine(0, 6f * S);
            ImGui.TextDisabled(string.IsNullOrEmpty(detail) ? title : title + " · " + detail);
        }

        ImGui.Spacing();
        DrawDefaultStatus(mod);
        DrawSaveMenu(mod, groups);
        UiKit.AccentLine();

        var edit = new WardrobeMod
        {
            Directory = mod.Directory,
            Name = mod.Name,
            Priority = mod.Priority,
            Settings = mod.Settings.ToDictionary(k => k.Key, v => v.Value.ToList()),
        };

        UiKit.Section(Loc.T("Locked.State"));
        var enabled = mod.Enabled;
        if (UiKit.Toggle(Loc.T("Locked.Enabled") + "##lockedEnabled", ref enabled))
        {
            Report(Wardrobe.EditLockedMod(mod.Directory, enabled, mod.Priority, edit.Settings));
        }

        if (!mod.Enabled)
        {
            UiKit.Hint(Loc.T("Locked.OffHint"));
        }

        UiKit.Section(Loc.T("Locked.Priority"));
        DrawPriority(mod, edit);
        UiKit.Hint(Loc.T("Locked.PriorityHint"));

        UiKit.Section(Loc.T("Locked.Options"));
        if (ModOptionsEditor.HasOptions(Wardrobe, edit))
        {
            using (ImRaii.Disabled(!mod.Enabled))
            {
                if (ModOptionsEditor.Draw(Wardrobe, edit))
                {
                    Report(Wardrobe.EditLockedMod(mod.Directory, mod.Enabled, mod.Priority, edit.Settings));
                }
            }
        }
        else
        {
            UiKit.Hint(Loc.T("Locked.NoOptions"));
        }

        UiKit.Section(Loc.T("Locked.LockSection"));
        UiKit.Hint(Loc.T("Locked.ReleaseHint"));
        ImGui.Spacing();
        if (UiKit.DangerButton(FontAwesomeIcon.LockOpen, Loc.T("Locked.Release")))
        {
            Wardrobe.ReleaseLockedMod(mod.Directory);
            setStatus(Loc.T("Locked.Released", mod.Name), false);
            selectedDirectory = null;
        }
    }

    private void DrawPriority(SessionMod mod, WardrobeMod edit)
    {
        var editing = pendingPriority is { } pending && Same(pendingPriorityDirectory, mod.Directory);
        var value = editing ? pendingPriority!.Value : mod.Priority;

        if (ImGuiComponents.IconButton("##prioDown", FontAwesomeIcon.Minus))
        {
            Report(Wardrobe.EditLockedMod(mod.Directory, mod.Enabled, mod.Priority - 1, edit.Settings));
        }

        ImGui.SameLine(0, 4f * S);
        ImGui.SetNextItemWidth(80f * S);
        if (ImGui.InputInt("##prio", ref value, 0, 0))
        {
            pendingPriority = value;
            pendingPriorityDirectory = mod.Directory;
        }

        if (ImGui.IsItemDeactivatedAfterEdit() && pendingPriority is { } committed && Same(pendingPriorityDirectory, mod.Directory))
        {
            pendingPriority = null;
            if (committed != mod.Priority)
            {
                Report(Wardrobe.EditLockedMod(mod.Directory, mod.Enabled, committed, edit.Settings));
            }
        }

        ImGui.SameLine(0, 4f * S);
        if (ImGuiComponents.IconButton("##prioUp", FontAwesomeIcon.Plus))
        {
            Report(Wardrobe.EditLockedMod(mod.Directory, mod.Enabled, mod.Priority + 1, edit.Settings));
        }
    }

    private void DrawDefaultStatus(SessionMod mod)
    {
        var now = Environment.TickCount64;
        if (!defaultCache.TryGetValue(mod.Directory, out var cached) || now - cached.At > 2500)
        {
            cached = (Wardrobe.MatchesPenumbraDefault(mod), now);
            defaultCache[mod.Directory] = cached;
        }

        if (cached.Matches is not { } matches)
        {
            return;
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(matches ? UiKit.Good : UiKit.Warn, (matches ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.ExclamationCircle).ToIconString());
        }

        ImGui.SameLine(0, 6f * S);
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(matches ? UiKit.Good : UiKit.Warn, Loc.T(matches ? "Locked.DefaultMatches" : "Locked.DefaultDiffers"));
        }
    }

    private void DrawSaveMenu(SessionMod mod, List<(byte Slot, List<SessionMod> Mods)> groups)
    {
        var owners = Owners(mod, groups);
        ImGui.Spacing();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Locked.SaveVersion")))
        {
            ImGui.OpenPopup("##saveVersion");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Locked.SaveVersionTooltip"));
        }

        using (var menu = ImRaii.Popup("##saveVersion"))
        {
            if (menu)
            {
                foreach (var owner in owners)
                {
                    ImGui.TextDisabled(owner.Name);
                    if (UiKit.MenuItem(FontAwesomeIcon.Save, Loc.T("Locked.SaveInto", owner.Name)))
                    {
                        Store(owner.Mods, mod);
                        plugin.SaveConfiguration();
                        setStatus(Loc.T("Locked.SavedInto", owner.Name), false);
                    }

                    if (UiKit.MenuItem(FontAwesomeIcon.Copy, Loc.T("Locked.SaveAsVariant", owner.Name)))
                    {
                        variantOwner = owner;
                        variantName = owner.Name + " " + Loc.T("Locked.VariantSuffix");
                        openVariantPopup = true;
                    }

                    ImGui.Separator();
                }

                if (owners.Count == 0)
                {
                    ImGui.TextDisabled(Loc.T("Locked.NoOwner"));
                    ImGui.Separator();
                }

                if (UiKit.MenuItem(FontAwesomeIcon.Upload, Loc.T("Locked.SaveDefault")))
                {
                    Report(Wardrobe.WritePenumbraDefault(mod.Directory, mod.Name, mod.Enabled, mod.Priority, mod.Settings));
                    setStatus(Loc.T("Locked.SavedDefault", mod.Name), false);
                }
            }
        }

        if (openVariantPopup)
        {
            openVariantPopup = false;
            ImGui.OpenPopup("##variantName");
        }

        using var popup = ImRaii.Popup("##variantName");
        if (!popup || variantOwner is not { } target)
        {
            return;
        }

        ImGui.TextUnformatted(Loc.T("Locked.VariantName"));
        ImGui.SetNextItemWidth(280f * S);
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        var enter = ImGui.InputText("##variantNameInput", ref variantName, 120, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.Spacing();
        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(variantName)))
        {
            if ((ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Copy, Loc.T("Locked.CreateVariant")) || enter) && !string.IsNullOrWhiteSpace(variantName))
            {
                var name = target.SaveVariant(variantName.Trim());
                plugin.SaveConfiguration();
                setStatus(Loc.T("Locked.VariantCreated", name), false);
                variantOwner = null;
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("Common.Cancel")))
        {
            variantOwner = null;
            ImGui.CloseCurrentPopup();
        }
    }

    private static void Store(List<WardrobeMod> mods, SessionMod mod)
    {
        var target = mods.FirstOrDefault(m => Same(m.Directory, mod.Directory)) ?? mods.FirstOrDefault(m => Same(m.Name, mod.Name));
        if (target == null)
        {
            mods.Add(new WardrobeMod { Directory = mod.Directory, Name = mod.Name, Priority = mod.Priority, Settings = Copy(mod.Settings) });
            return;
        }

        target.Directory = mod.Directory;
        target.Name = mod.Name;
        target.Priority = mod.Priority;
        target.Settings = Copy(mod.Settings);
    }

    private static Dictionary<string, List<string>> Copy(Dictionary<string, List<string>> settings) => settings.ToDictionary(k => k.Key, v => new List<string>(v.Value));

    private List<Owner> Owners(SessionMod mod, List<(byte Slot, List<SessionMod> Mods)> groups)
    {
        var owners = new List<Owner>();
        foreach (var (slot, mods) in groups)
        {
            var entry = mods.FirstOrDefault(m => Same(m.Directory, mod.Directory));
            if (entry == null || !entry.Enabled)
            {
                continue;
            }

            if (WardrobeService.IsBodySlot(slot) || WardrobeService.IsLookSlot(slot))
            {
                var part = WardrobeService.IsBodySlot(slot)
                    ? plugin.Profiles.ActiveBody
                    : plugin.Profiles.Active is { } profile ? plugin.Profiles.Part(profile, slot - WardrobeService.LookSlotBase) : null;
                if (part != null && owners.All(o => o.Mods != part.Mods))
                {
                    owners.Add(new Owner(LookParts.Category(part.Category).Icon, part.Name, part.Mods, name =>
                    {
                        var copy = new LookPart
                        {
                            Name = name,
                            Category = part.Category,
                            Race = part.Race,
                            Clan = part.Clan,
                            Gender = part.Gender,
                            Customize = new Dictionary<string, int>(part.Customize),
                            Parameters = part.Parameters.ToDictionary(p => p.Key, p => new Dictionary<string, float>(p.Value)),
                            Mods = part.Mods.Select(m => new WardrobeMod { Directory = m.Directory, Name = m.Name, Priority = m.Priority, Settings = Copy(m.Settings) }).ToList(),
                        };
                        Store(copy.Mods, mod);
                        Config.LookParts.Add(copy);
                        return copy.Name;
                    }));
                }

                continue;
            }

            if (Wardrobe.Worn.TryGetValue(slot, out var id) && Config.WardrobePieces.Find(p => p.Id == id) is { } piece && owners.All(o => o.Mods != piece.Mods))
            {
                owners.Add(new Owner(WardrobeTab.SlotIcon(slot), piece.Name, piece.Mods, name =>
                {
                    var copy = WardrobeTab.ClonePiece(piece, name, previewRoot);
                    Store(copy.Mods, mod);
                    Config.WardrobePieces.Add(copy);
                    return copy.Name;
                }));
            }
        }

        return owners;
    }

    private (FontAwesomeIcon Icon, string Title, string? Detail) Describe(byte slot)
    {
        if (WardrobeService.IsOutfitSlot(slot))
        {
            return (FontAwesomeIcon.Tshirt, Loc.T("Locked.Source.Outfit"), null);
        }

        if (WardrobeService.IsBodySlot(slot))
        {
            return (FontAwesomeIcon.Child, Loc.T("Locked.Source.Body"), plugin.Profiles.ActiveBody?.Name);
        }

        if (slot == WeaponService.WeaponSlot)
        {
            return (FontAwesomeIcon.Shield, Loc.T("Automation.Weapon"), null);
        }

        if (slot is EmoteService.EmoteSlot or EmoteService.PreviewSlot)
        {
            return (FontAwesomeIcon.Music, Loc.T("Manager.TabEmotes"), null);
        }

        if (slot == WardrobeService.LookDesignSlot)
        {
            return (FontAwesomeIcon.Palette, Loc.T("Locked.Source.LookDesign"), null);
        }

        if (WardrobeService.IsLookSlot(slot))
        {
            var category = slot - WardrobeService.LookSlotBase;
            var part = plugin.Profiles.Active is { } profile ? plugin.Profiles.Part(profile, category) : null;
            return (LookParts.Category(category).Icon, LookParts.CategoryName(category), part?.Name);
        }

        string? piece = null;
        if (Wardrobe.Worn.TryGetValue(slot, out var id) && Wardrobe.FindPiece?.Invoke(id) is { } found)
        {
            piece = found.Name;
        }

        return (WardrobeTab.SlotIcon(slot), WardrobeTab.SlotName(slot), piece);
    }

    private void Report(string? error)
    {
        defaultCache.Clear();
        if (error != null)
        {
            setStatus(error, true);
        }
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
