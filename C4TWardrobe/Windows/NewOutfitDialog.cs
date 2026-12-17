using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows;

internal sealed class NewOutfitDialog
{
    private readonly Plugin plugin;
    private bool open;
    private int step;
    private List<(WardrobeService.SlotSnapshot Snap, WardrobePiece? Saved)> entries = new();
    private readonly HashSet<byte> save = new();

    public NewOutfitDialog(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public Action? Scratch { get; init; }

    public Action<List<(DesignBuilder.DesignItem Item, WardrobePiece? Piece)>, int>? FromWorn { get; init; }

    private static float S => ImGuiHelpers.GlobalScale;

    public void Open()
    {
        step = 0;
        open = true;
    }

    private void Detect()
    {
        var wardrobe = plugin.Wardrobe;
        var pieces = plugin.Configuration.WardrobePieces;
        entries = wardrobe.Snapshot(true).Where(s => s.ItemId != 0 && s.Slot is not 1 and not 2)
            .Select(s => (s, WardrobeService.FindSaved(pieces, s))).ToList();
        save.Clear();
        foreach (var (snap, saved) in entries.Where(e => e.Saved == null && e.Snap.Mods.Any(m => !m.IsBase)))
        {
            save.Add(snap.Slot);
        }

        step = 1;
    }

    private void Finish()
    {
        var wardrobe = plugin.Wardrobe;
        var result = new List<(DesignBuilder.DesignItem, WardrobePiece?)>();
        var created = 0;
        foreach (var (snap, saved) in entries)
        {
            var piece = saved;
            if (piece == null)
            {
                piece = wardrobe.PieceFromSnapshot(snap);
                if (save.Contains(snap.Slot))
                {
                    plugin.Profiles.AssignDefaultBody(piece);
                    plugin.Configuration.WardrobePieces.Add(piece);
                    created++;
                }
            }

            result.Add((new DesignBuilder.DesignItem(snap.Slot, snap.ItemId, snap.Stain1, snap.Stain2), piece));
        }

        if (created > 0)
        {
            plugin.SaveConfiguration();
            wardrobe.Detect(plugin.Configuration.WardrobePieces, true);
        }

        FromWorn?.Invoke(result, created);
    }

    public void Draw()
    {
        if (open)
        {
            open = false;
            ImGui.OpenPopup("##newOutfit");
        }

        var width = 420f * S;
        ImGui.SetNextWindowSize(new Vector2(width + ImGui.GetStyle().WindowPadding.X * 2f, 0f));
        using var popup = ImRaii.Popup("##newOutfit");
        if (!popup)
        {
            return;
        }

        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("Outfit.NewButton").ToUpperInvariant());
        }

        if (step == 0)
        {
            UiKit.Hint(Loc.T("Chars.NewLookHint"));
            ImGui.Spacing();
            using (ImRaii.Disabled(!plugin.Wardrobe.GlamourerAvailable))
            {
                if (UiKit.ChoiceCard("##noCurrent", FontAwesomeIcon.UserCheck, Loc.T("Outfit.NewCurrent"), Loc.T("Outfit.NewCurrentText"), width))
                {
                    Detect();
                }
            }

            ImGui.Spacing();
            if (UiKit.ChoiceCard("##noScratch", FontAwesomeIcon.Tshirt, Loc.T("Chars.NewLookScratch"), Loc.T("Outfit.NewScratchText"), width))
            {
                ImGui.CloseCurrentPopup();
                Scratch?.Invoke();
            }

            ImGui.Spacing();
            if (ImGui.Button(Loc.T("Common.Cancel"), new Vector2(-1, 0)))
            {
                ImGui.CloseCurrentPopup();
            }

            return;
        }

        UiKit.Hint(Loc.T("Outfit.NewListHint"));
        ImGui.Spacing();
        if (entries.Count == 0)
        {
            UiKit.Hint(Loc.T("Outfit.NewNothingWorn"));
        }

        var listHeight = MathF.Min(entries.Count * (ImGui.GetFrameHeightWithSpacing() + 2f * S) + 8f * S, 320f * S);
        using (var list = ImRaii.Child("##newOutfitList", new Vector2(-1, MathF.Max(listHeight, 1f)), false))
        {
            if (list)
            {
                foreach (var (snap, saved) in entries)
                {
                    using var id = ImRaii.PushId("no" + snap.Slot);
                    var slotName = WardrobeTab.SlotName(snap.Slot);
                    if (saved != null)
                    {
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        {
                            ImGui.AlignTextToFramePadding();
                            ImGui.TextColored(UiKit.Good, FontAwesomeIcon.Check.ToIconString());
                        }

                        ImGui.SameLine();
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(UiKit.Muted, slotName + ":");
                        ImGui.SameLine();
                        ImGui.TextUnformatted(UiKit.Ellipsize(saved.Name, ImGui.GetContentRegionAvail().X));
                        continue;
                    }

                    var include = save.Contains(snap.Slot);
                    var label = slotName + ": " + snap.ItemName;
                    if (ImGui.Checkbox(UiKit.Ellipsize(label, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() * 1.5f) + "##save", ref include))
                    {
                        if (include)
                        {
                            save.Add(snap.Slot);
                        }
                        else
                        {
                            save.Remove(snap.Slot);
                        }
                    }

                    if (ImGui.IsItemHovered())
                    {
                        var mods = snap.Mods.Where(m => !m.IsBase).Select(m => m.Name).ToList();
                        ImGui.SetTooltip(mods.Count > 0 ? Loc.T("Outfit.NewSaveTooltip") + "\n" + string.Join("\n", mods) : Loc.T("Outfit.NewVanillaTooltip"));
                    }
                }
            }
        }

        if (entries.Any(e => e.Saved == null))
        {
            UiKit.Hint(Loc.T("Outfit.NewUnsaved", save.Count));
        }

        ImGui.Spacing();
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (ImGui.Button(Loc.T("Chars.NewLookBack"), new Vector2(half, ImGui.GetFrameHeight() * 1.2f)))
        {
            step = 0;
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(entries.Count == 0))
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, UiKit.Accent with { W = 0.9f }))
        {
            if (ImGui.Button(Loc.T("Chars.NewLookGo") + "##noGo", new Vector2(-1, ImGui.GetFrameHeight() * 1.2f)))
            {
                ImGui.CloseCurrentPopup();
                Finish();
            }
        }
    }
}
