using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows;

internal sealed class OutfitEditor
{
    private static readonly byte[] LeftSlots = { 1, 3, 4, 5, 7, 8 };
    private static readonly byte[] RightSlots = { 2, 9, 10, 11, 12, 14 };
    private static readonly byte[] GearSlots = { 3, 4, 5, 7, 8, 9, 10, 11, 12, 14 };

    private readonly Plugin plugin;
    private readonly WardrobeService service;
    private readonly PreviewTextureCache textureCache;
    private readonly string previewRoot;
    private readonly Dictionary<Guid, string?> previewCache = new();

    private Draft? draft;
    private string pieceSearch = string.Empty;
    private byte pickSlot;
    private bool openPicker;
    private bool confirmClose;
    private bool sidePanel;
    private bool showAllSlots;
    private Guid? draggedPiece;
    private const string DragId = "KITC4T_PIECE";
    private bool previewActive;
    private readonly HashSet<byte> previewSlots = new();
    private Dictionary<byte, Guid> wornBefore = new();
    private readonly HashSet<byte> hiddenSlots = new();
    private System.Drawing.Bitmap? pendingShot;
    private string? shotStatus;
    private bool comparing;
    private byte focusedSlot;
    private Dictionary<byte, Guid> compareWornBefore = new();

    public OutfitEditor(Plugin plugin, WardrobeService service, PreviewTextureCache textureCache, string previewRoot)
    {
        this.plugin = plugin;
        this.service = service;
        this.textureCache = textureCache;
        this.previewRoot = previewRoot;
    }

    public event Action<Guid?, Guid?>? Saved;

    private static float S => ImGuiHelpers.GlobalScale;

    public bool Active => draft != null;

    public Action? ToggleCompact { get; set; }

    public float FrameShift { get; set; }

    private float focusedShift;

    public Guid? EditingId => draft?.Original;

    private sealed class Draft
    {
        public Guid? Original;
        public string Name = string.Empty;
        public readonly Dictionary<byte, DesignBuilder.DesignItem> Items = new();
        public readonly List<WardrobeMod> Mods = new();
        public bool Dirty;
        public string? Error;
    }

    public void OpenNew()
    {
        EndPreview();
        hiddenSlots.Clear();
        draft = new Draft { Name = Loc.T("Pieces.DraftName"), Dirty = true };
        pickSlot = 4;
        if (plugin.Configuration.OutfitLivePreview)
        {
            ApplyPreview();
        }
    }

    public void OpenWith(IEnumerable<(DesignBuilder.DesignItem Item, WardrobePiece? Piece)> entries)
    {
        EndPreview();
        hiddenSlots.Clear();
        draft = new Draft { Name = Loc.T("Pieces.DraftName"), Dirty = true };
        pickSlot = 4;
        foreach (var (item, piece) in entries)
        {
            SetSlot(item, piece);
        }

        if (plugin.Configuration.OutfitLivePreview)
        {
            ApplyPreview();
        }
    }

    public bool OpenExisting(Guid id, string displayName)
    {
        var loaded = plugin.Designs.Load(id);
        if (loaded == null)
        {
            return false;
        }

        var next = new Draft { Original = id, Name = displayName };
        foreach (var item in loaded.Items)
        {
            next.Items[item.Slot] = item;
        }

        next.Mods.AddRange(loaded.Mods);
        EndPreview();
        hiddenSlots.Clear();
        draft = next;
        pickSlot = 4;
        if (plugin.Configuration.OutfitLivePreview)
        {
            ApplyPreview();
        }

        return true;
    }

    public void Close()
    {
        focusedSlot = 0;
        plugin.Camera.EndFocus();
        comparing = false;
        EndPreview();
        hiddenSlots.Clear();
        plugin.Screenshots.Cancel();
        pendingShot?.Dispose();
        pendingShot = null;
        shotStatus = null;
        draft = null;
    }

    private void TakeScreenshot()
    {
        shotStatus = null;
        plugin.Screenshots.Request(3, bitmap =>
        {
            if (bitmap == null)
            {
                shotStatus = Loc.T("Outfit.ShotFailed");
                return;
            }

            if (draft?.Original is { } id)
            {
                StoreShot(bitmap, id);
                bitmap.Dispose();
                shotStatus = Loc.T("Outfit.ShotSaved");
            }
            else if (draft != null)
            {
                pendingShot?.Dispose();
                pendingShot = bitmap;
                shotStatus = Loc.T("Outfit.ShotPending");
            }
            else
            {
                bitmap.Dispose();
            }
        });
    }

    private void StoreShot(System.Drawing.Bitmap bitmap, Guid id)
    {
        try
        {
            var folder = Path.Combine(previewRoot, id.ToString());
            Directory.CreateDirectory(folder);
            foreach (var file in Directory.GetFiles(folder, "preview.*"))
            {
                File.Delete(file);
            }

            PreviewImageService.SaveImage(bitmap, folder);
            previewCache.Clear();
        }
        catch (Exception)
        {
            shotStatus = Loc.T("Outfit.ShotFailed");
        }
    }

    private void DrawCaptureRow()
    {
        var shots = plugin.Screenshots;
        if (shots.Pending)
        {
            var pulse = 0.6f + (0.4f * MathF.Sin(Environment.TickCount64 / 150f));
            ImGui.TextColored(UiKit.Accent with { W = pulse }, Loc.T("Outfit.ShotCountdown", Math.Max(1, shots.SecondsLeft)));
            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.T("Outfit.ShotCancel")))
            {
                shots.Cancel();
            }
        }
        else
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.CameraRetro, Loc.T("Outfit.Shot")))
            {
                TakeScreenshot();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Outfit.ShotTooltip"));
            }
        }

        if (previewActive || comparing)
        {
            ImGui.SameLine(0, 10f * S);
            using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Warn with { W = comparing ? 0.75f : 0.35f }))
            {
                ImGuiComponents.IconButtonWithText(FontAwesomeIcon.History, Loc.T("Outfit.Compare"));
            }

            var held = ImGui.IsItemActive();
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Outfit.CompareTooltip"));
            }

            if (held && !comparing)
            {
                comparing = true;
                compareWornBefore = new Dictionary<byte, Guid>(wornBefore);
                EndPreview();
            }
            else if (!held && comparing)
            {
                comparing = false;
                ApplyPreview();
                wornBefore = compareWornBefore;
            }
        }

        UiKit.SameLineIfFits(ImGui.GetFrameHeight() * 2f + 20f * S);
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent, plugin.Configuration.EditorCompact))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Compress))
            {
                ToggleCompact?.Invoke();
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Outfit.CompactTooltip"));
        }

        ImGui.SameLine();
        var fade = plugin.Configuration.EditorFadeAway;
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent, fade))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Ghost))
            {
                plugin.Configuration.EditorFadeAway = !fade;
                plugin.SaveConfiguration();
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Outfit.FadeTooltip"));
        }

        if (shotStatus != null)
        {
            ImGui.SameLine(0, 10f * S);
            ImGui.TextColored(shotStatus == Loc.T("Outfit.ShotFailed") ? UiKit.Bad : UiKit.Good, shotStatus);
        }
    }

    private void ToggleHidden(byte slot)
    {
        if (!hiddenSlots.Remove(slot))
        {
            hiddenSlots.Add(slot);
        }

        if (!previewActive)
        {
            ApplyPreview();
            return;
        }

        if (hiddenSlots.Contains(slot))
        {
            service.ShowEmpty(slot);
            previewSlots.Add(slot);
            service.RedrawPlayer();
        }
        else
        {
            WearSlot(slot);
        }
    }

    private void WearSlot(byte slot)
    {
        if (draft == null || !draft.Items.TryGetValue(slot, out var item))
        {
            return;
        }

        var source = FindPiece(item);
        var temp = new WardrobePiece { Id = source?.Id ?? Guid.NewGuid(), Slot = item.Slot, ItemId = item.ItemId, Stain1 = item.Stain1, Stain2 = item.Stain2, IgnoreConflicts = true };
        if (source != null)
        {
            temp.Mods.AddRange(draft.Mods.Where(m => source.Mods.Any(pm => string.Equals(pm.Directory, m.Directory, StringComparison.OrdinalIgnoreCase))));
        }

        service.Wear(temp, Array.Empty<WardrobeConflict>(), false);
        previewSlots.Add(slot);
    }

    public void EndPreview()
    {
        if (!previewActive)
        {
            return;
        }

        previewActive = false;
        foreach (var slot in previewSlots)
        {
            service.RestoreSlot(slot);
        }

        foreach (var (slot, id) in wornBefore)
        {
            if (previewSlots.Contains(slot) && plugin.Configuration.WardrobePieces.Find(p => p.Id == id) is { } piece)
            {
                service.Wear(piece, Array.Empty<WardrobeConflict>(), false, false);
            }
        }

        foreach (var slot in previewSlots)
        {
            if (itemsBefore.TryGetValue(slot, out var before) && before.ItemId != 0)
            {
                service.SetSlotItem(slot, before.ItemId, before.Stain1, before.Stain2);
            }
        }

        previewSlots.Clear();
        wornBefore.Clear();
        itemsBefore.Clear();
        service.RedrawPlayer();
    }

    private readonly Dictionary<byte, (ulong ItemId, byte Stain1, byte Stain2)> itemsBefore = new();

    private void BeginPreview()
    {
        if (previewActive)
        {
            return;
        }

        previewActive = true;
        wornBefore = new Dictionary<byte, Guid>(service.Worn);
        itemsBefore.Clear();
        foreach (var slot in GearSlots)
        {
            if (service.CurrentItem(slot) is { } now)
            {
                itemsBefore[slot] = now;
            }
        }
        previewSlots.Clear();
    }

    private void ApplyPreview()
    {
        if (draft == null)
        {
            return;
        }

        BeginPreview();
        foreach (var slot in GearSlots)
        {
            if (!draft.Items.ContainsKey(slot) || hiddenSlots.Contains(slot))
            {
                service.ShowEmpty(slot);
                previewSlots.Add(slot);
            }
        }

        if (draft.Items.Count > 0)
        {
            TryOnAll();
        }
        else
        {
            service.RedrawPlayer();
        }
    }

    private void PreviewRemoved(byte slot)
    {
        if (!previewActive || Array.IndexOf(GearSlots, slot) < 0)
        {
            return;
        }

        service.ShowEmpty(slot);
        previewSlots.Add(slot);
        service.RedrawPlayer();
    }

    public void AddPiece(WardrobePiece piece)
    {
        if (draft == null || piece.ItemId == 0)
        {
            return;
        }

        SetSlot(new DesignBuilder.DesignItem(piece.Slot, piece.ItemId, piece.Stain1, piece.Stain2), piece);
        pickSlot = piece.Slot;
        if (plugin.Configuration.OutfitLivePreview)
        {
            ApplyPreview();
        }
    }

    public void DetachFromOriginal()
    {
        if (draft != null)
        {
            draft.Original = null;
            draft.Dirty = true;
        }
    }

    public void Draw(float height)
    {
        UpdateFocus();
        if (draft == null)
        {
            return;
        }

        previewCache.Clear();
        var frameMin = ImGui.GetCursorScreenPos();
        var frameMax = frameMin + new Vector2(ImGui.GetContentRegionAvail().X, height);
        var edit = UiKit.Warn;
        var outer = ImGui.GetWindowDrawList();
        outer.AddRectFilled(frameMin, frameMax, ImGui.GetColorU32(edit with { W = 0.04f }), 10f * S);
        outer.AddRect(frameMin, frameMax, ImGui.GetColorU32(edit with { W = 0.55f }), 10f * S, ImDrawFlags.None, 1.5f);
        var bannerMax = new Vector2(frameMax.X, frameMin.Y + ImGui.GetTextLineHeight() + 10f * S);
        outer.AddRectFilled(frameMin, bannerMax, ImGui.GetColorU32(edit with { W = 0.18f }), 10f * S, ImDrawFlags.RoundCornersTop);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            outer.AddText(frameMin + new Vector2(12f * S, 5f * S), ImGui.GetColorU32(edit), FontAwesomeIcon.PencilAlt.ToIconString());
        }

        outer.AddText(frameMin + new Vector2(34f * S, 5f * S), ImGui.GetColorU32(edit), Loc.T("Outfit.EditMode").ToUpperInvariant());
        ImGui.SetCursorScreenPos(new Vector2(frameMin.X + 12f * S, bannerMax.Y + 10f * S));
        using (var child = ImRaii.Child("##outfitEditor", new Vector2(frameMax.X - frameMin.X - 24f * S, frameMax.Y - bannerMax.Y - 20f * S), false))
        {
            if (child)
            {
                var avail = ImGui.GetContentRegionAvail();
                sidePanel = avail.X >= 540f * S;
                if (sidePanel)
                {
                    var spacing = ImGui.GetStyle().ItemSpacing.X;
                    var panelWidth = MathF.Min(330f * S, avail.X * 0.42f);
                    using (var left = ImRaii.Child("##outfitLeft", new Vector2(avail.X - panelWidth - spacing, avail.Y), false))
                    {
                        if (left)
                        {
                            DrawMain(Loc.T("Outfit.HintSide"));
                        }
                    }

                    ImGui.SameLine();
                    using (ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0f, 0f, 0f, 0.18f)))
                    using (var right = ImRaii.Child("##outfitPanel", new Vector2(panelWidth, avail.Y), true))
                    {
                        if (right.Success && draft != null)
                        {
                            DrawSidePanel();
                        }
                    }
                }
                else
                {
                    DrawMain(Loc.T("Outfit.Hint"));
                    DrawPiecePicker();
                }

                DrawCloseConfirm();
            }
        }

        if (draggedPiece != null && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            draggedPiece = null;
        }
    }

    private void DrawMain(string hint)
    {
        DrawHeader();
        if (draft == null)
        {
            return;
        }

        ImGui.Spacing();
        DrawSlots();
        UiKit.Section(Loc.T("Outfit.ModsHeader"));
        DrawMods();
        ImGui.Spacing();
        UiKit.Hint(hint);
    }

    private void DrawSidePanel()
    {
        var d = draft!;
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, (showAllSlots ? Loc.T("Outfit.AllPieces") : WardrobeTab.SlotName(pickSlot)).ToUpperInvariant());
        }

        UiKit.Hint(Loc.T("Outfit.DragHint"));
        ImGui.Checkbox(Loc.T("Outfit.AllSlots"), ref showAllSlots);
        UiKit.SameLineIfFits(CheckboxWidth(Loc.T("Outfit.LivePreview")));
        var live = plugin.Configuration.OutfitLivePreview;
        if (ImGui.Checkbox(Loc.T("Outfit.LivePreview"), ref live))
        {
            SetLivePreview(live);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Outfit.LivePreviewTooltip"));
        }

        UiKit.SameLineIfFits(CheckboxWidth(Loc.T("Outfit.CameraFocus")));
        DrawFocusToggle();

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##outfitPanelSearch", Loc.T("Pieces.Search"), ref pieceSearch, 60);

        if (!showAllSlots && !previewActive && service.CurrentItem(pickSlot) is { ItemId: not 0 } now)
        {
            ImGui.Spacing();
            ImGui.TextDisabled(Loc.T("Pieces.WearingNow").ToUpperInvariant());
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Good))
            {
                var current = d.Items.TryGetValue(pickSlot, out var chosen) && chosen.ItemId == now.ItemId;
                if (ImGui.Selectable(service.ItemName(pickSlot, now.ItemId) + "##panelWorn", current))
                {
                    SetSlot(new DesignBuilder.DesignItem(pickSlot, now.ItemId, now.Stain1, now.Stain2), null);
                    Motion.Flash("os" + pickSlot);
                }
            }
        }

        if (!showAllSlots)
        {
            ImGui.Spacing();
            DrawGameItemButtons("panel");
            DrawSlotDyes("panel");
        }

        ImGui.Spacing();
        ImGui.TextDisabled(Loc.T("Outfit.FromWardrobe").ToUpperInvariant());
        var pieces = plugin.Configuration.WardrobePieces
            .Where(p => p.ItemId != 0 && (showAllSlots || p.Slot == pickSlot))
            .Where(p => pieceSearch.Length == 0 || p.Name.Contains(pieceSearch, StringComparison.OrdinalIgnoreCase) || service.ItemName(p.Slot, p.ItemId).Contains(pieceSearch, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (pieces.Count == 0)
        {
            UiKit.Hint(Loc.T("Outfit.NoPieces"));
            return;
        }

        using var list = ImRaii.Child("##outfitPanelList", new Vector2(-1, -1), false);
        if (!list)
        {
            return;
        }

        var spacing = 8f * S;
        var avail = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((avail + spacing) / (110f * S + spacing)));
        var cardWidth = (avail - ((columns - 1) * spacing)) / columns;
        var cardHeight = cardWidth * 4f / 3f + ImGui.GetTextLineHeight() + 14f * S;
        for (var i = 0; i < pieces.Count; i++)
        {
            if (i % columns != 0)
            {
                ImGui.SameLine(0, spacing);
            }

            var piece = pieces[i];
            var chosen = d.Items.TryGetValue(piece.Slot, out var item) && FindPiece(item) == piece;
            if (PieceCard(piece, new Vector2(cardWidth, cardHeight), chosen))
            {
                Choose(piece);
            }
        }
    }

    private static float CheckboxWidth(string label) => ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label).X;

    private void DrawSlotDyes(string id)
    {
        var d = draft!;
        if (!d.Items.TryGetValue(pickSlot, out var item) || DesignBuilder.IsNothing(item.ItemId))
        {
            return;
        }

        using var pushId = ImRaii.PushId("dyes" + id);
        ImGui.TextDisabled(Loc.T("Outfit.DyesHeader").ToUpperInvariant());
        var stains = service.Stains();
        var half = MathF.Min(200f * S, (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f);
        var stain1 = item.Stain1;
        var stain2 = item.Stain2;
        var changed = StainPick("##ds1", ref stain1, stains, half);
        ImGui.SameLine();
        changed |= StainPick("##ds2", ref stain2, stains, half);
        if (!changed)
        {
            return;
        }

        d.Items[pickSlot] = item with { Stain1 = stain1, Stain2 = stain2 };
        d.Dirty = true;
        Motion.Flash("os" + pickSlot);
        if (plugin.Configuration.OutfitLivePreview)
        {
            ApplyPreview();
        }
    }

    private string gameItemSearch = string.Empty;
    private byte gameStain1;
    private byte gameStain2;
    private List<(uint Id, string Name, ushort Icon)> gameItems = new();

    private void UseGameItem(DesignBuilder.DesignItem item)
    {
        SetSlot(item, null);
        Motion.Flash("os" + item.Slot);
        if (plugin.Configuration.OutfitLivePreview)
        {
            ApplyPreview();
        }
    }

    private void DrawGameItemButtons(string id)
    {
        using var pushId = ImRaii.PushId(id);
        if (pickSlot is not (1 or 2))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Ban, Loc.T("Outfit.Nothing")))
            {
                UseGameItem(new DesignBuilder.DesignItem(pickSlot, DesignBuilder.NothingItem(pickSlot), 0, 0));
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Outfit.NothingTooltip"));
            }

            ImGui.SameLine();
        }

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Search, Loc.T("Outfit.GameItem")))
        {
            gameItemSearch = string.Empty;
            gameItems = service.ItemsFor(pickSlot);
            ImGui.OpenPopup("##gameItems");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Outfit.GameItemTooltip"));
        }

        ImGui.SetNextWindowSize(new Vector2(420f, 460f) * S);
        using var popup = ImRaii.Popup("##gameItems");
        if (!popup)
        {
            return;
        }

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##gameItemSearch", Loc.T("Pieces.ItemSearch"), ref gameItemSearch, 80);
        var stains = service.Stains();
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        StainPick("##gs1", ref gameStain1, stains, half);
        ImGui.SameLine();
        StainPick("##gs2", ref gameStain2, stains, half);

        using var list = ImRaii.Child("##gameItemList", new Vector2(-1, -1));
        var shown = 0;
        var rowHeight = ImGui.GetTextLineHeight() * 1.6f;
        foreach (var entry in gameItems)
        {
            if (gameItemSearch.Length > 0 && !entry.Name.Contains(gameItemSearch, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (++shown > 300)
            {
                UiKit.Hint(Loc.T("Outfit.GameItemMore"));
                break;
            }

            var start = ImGui.GetCursorScreenPos();
            if (ImGui.Selectable("##gi" + entry.Id, false, ImGuiSelectableFlags.None, new Vector2(0f, rowHeight)))
            {
                UseGameItem(new DesignBuilder.DesignItem(pickSlot, entry.Id, gameStain1, gameStain2));
                ImGui.CloseCurrentPopup();
            }

            var drawList = ImGui.GetWindowDrawList();
            if (plugin.GameIcon(entry.Icon) is { } icon)
            {
                drawList.AddImage(icon, start, start + new Vector2(rowHeight));
            }

            drawList.AddText(start + new Vector2(rowHeight + 6f * S, (rowHeight - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(ImGuiCol.Text), entry.Name);
        }
    }

    internal static bool StainPick(string id, ref byte value, List<(byte Id, string Name, uint Color)> stains, float width)
    {
        var current = value;
        var label = stains.FirstOrDefault(s => s.Id == current).Name ?? "-";
        ImGui.SetNextItemWidth(width);
        using var combo = ImRaii.Combo(id, Loc.T("Outfit.Dye") + ": " + label, ImGuiComboFlags.HeightLarge);
        if (!combo)
        {
            return false;
        }

        var picked = false;

        foreach (var (stainId, name, rgb) in stains)
        {
            var pos = ImGui.GetCursorScreenPos();
            var h = ImGui.GetTextLineHeight();
            if (stainId != 0)
            {
                var color = new Vector4(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
                ImGui.GetWindowDrawList().AddRectFilled(pos + new Vector2(0f, 2f * S), pos + new Vector2(h, h), ImGui.GetColorU32(color), 3f * S);
            }

            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + h + 6f * S);
            if (ImGui.Selectable(name + "##st" + stainId, stainId == value))
            {
                picked = value != stainId;
                value = stainId;
            }
        }

        return picked;
    }

    private void DrawFocusToggle()
    {
        var available = plugin.Camera.FocusAvailable;
        var focus = plugin.Configuration.OutfitCameraFocus && available;
        using (ImRaii.Disabled(!available))
        {
            if (ImGui.Checkbox(Loc.T("Outfit.CameraFocus"), ref focus))
            {
                plugin.Configuration.OutfitCameraFocus = focus;
                plugin.SaveConfiguration();
                focusedSlot = 0;
                if (!focus)
                {
                    plugin.Camera.EndFocus();
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(available ? Loc.T("Outfit.CameraFocusTooltip") : Loc.T("Outfit.CameraFocusUnavailable"));
        }

        if (focus)
        {
            UiKit.SameLineIfFits(ImGui.GetFrameHeight() + ImGui.CalcTextSize(Loc.T("Outfit.MouseControl")).X + 10f * S);
            var mouse = plugin.Configuration.EditorMouseControl;
            if (ImGui.Checkbox(Loc.T("Outfit.MouseControl"), ref mouse))
            {
                plugin.Configuration.EditorMouseControl = mouse;
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Outfit.MouseControlTooltip"));
            }
        }
    }

    private void UpdateFocus()
    {
        if (!plugin.Configuration.OutfitCameraFocus || draft == null || showAllSlots || (pickSlot == focusedSlot && MathF.Abs(FrameShift - focusedShift) < 0.15f))
        {
            return;
        }

        focusedSlot = pickSlot;
        focusedShift = FrameShift;
        if (pickSlot is 1 or 2)
        {
            return;
        }

        plugin.Camera.FocusSlot(pickSlot, FrameShift);
    }

    private void SetLivePreview(bool on)
    {
        plugin.Configuration.OutfitLivePreview = on;
        plugin.SaveConfiguration();
        if (on)
        {
            ApplyPreview();
        }
        else
        {
            EndPreview();
        }
    }

    private void Choose(WardrobePiece piece)
    {
        hiddenSlots.Remove(piece.Slot);
        SetSlot(new DesignBuilder.DesignItem(piece.Slot, piece.ItemId, piece.Stain1, piece.Stain2), piece);
        pickSlot = piece.Slot;
        Motion.Flash("os" + piece.Slot);
        if (!plugin.Configuration.OutfitLivePreview)
        {
            return;
        }

        if (!previewActive)
        {
            ApplyPreview();
            return;
        }

        var temp = new WardrobePiece
        {
            Id = piece.Id,
            Slot = piece.Slot,
            ItemId = piece.ItemId,
            Stain1 = piece.Stain1,
            Stain2 = piece.Stain2,
            IgnoreConflicts = true,
        };
        temp.Mods.AddRange(piece.Mods);
        service.Wear(temp, Array.Empty<WardrobeConflict>(), false);
        previewSlots.Add(piece.Slot);
    }

    private void DrawHeader()
    {
        var d = draft!;
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, (d.Original == null ? Loc.T("Outfit.New") : Loc.T("Outfit.Edit")).ToUpperInvariant());
        }

        if (d.Dirty)
        {
            ImGui.SameLine(0, 12f * S);
            ImGui.TextColored(UiKit.Warn, "● " + Loc.T("Outfit.Unsaved"));
        }

        if (previewActive)
        {
            ImGui.SameLine(0, 12f * S);
            var pulse = 0.65f + (0.35f * MathF.Sin(Environment.TickCount64 / 300f));
            ImGui.TextColored(UiKit.Good with { W = pulse }, "◉ " + Loc.T("Outfit.PreviewActive"));
        }

        ImGui.SetNextItemWidth(MathF.Min(360f * S, ImGui.GetContentRegionAvail().X));
        if (ImGui.InputTextWithHint("##outfitName", Loc.T("Pieces.DraftNameHint"), ref d.Name, 80))
        {
            d.Dirty = true;
        }

        var canSave = (d.Dirty || d.Original != null) && !string.IsNullOrWhiteSpace(d.Name) && d.Items.Count > 0;
        using (ImRaii.Disabled(!canSave))
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, UiKit.Accent with { W = 0.9f }))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Outfit.Save")))
            {
                Save();
            }
        }

        UiKit.SameLineIfFits(ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Magic, Loc.T("Outfit.TryOn")));
        using (ImRaii.Disabled(d.Items.Count == 0))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Magic, Loc.T("Outfit.TryOn")))
            {
                TryOn();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Outfit.TryOnTooltip"));
        }

        UiKit.SameLineIfFits(ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Times, Loc.T("Outfit.Close")));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Times, d.Dirty ? Loc.T("Outfit.Discard") : Loc.T("Outfit.Close")))
        {
            if (d.Dirty && d.Original != null)
            {
                confirmClose = true;
            }
            else
            {
                Close();
                return;
            }
        }

        if (d.Error != null)
        {
            UiKit.Status(d.Error, true);
        }

        DrawCaptureRow();
        if (d.Mods.Count > 0)
        {
            GlamourerModsSetting.DrawHint(plugin, "editorHint");
        }
    }

    private void DrawSlots()
    {
        var spacing = 10f * S;
        var width = (ImGui.GetContentRegionAvail().X - spacing) / 2f;
        var height = ImGui.GetTextLineHeight() * 2f + 26f * S;
        for (var row = 0; row < LeftSlots.Length; row++)
        {
            SlotRow(LeftSlots[row], new Vector2(width, height));
            ImGui.SameLine(0, spacing);
            SlotRow(RightSlots[row], new Vector2(width, height));
            if (row == 0)
            {
                ImGui.Dummy(new Vector2(0, 6f * S));
            }
        }
    }

    private void SlotRow(byte slot, Vector2 size)
    {
        var d = draft!;
        var has = d.Items.TryGetValue(slot, out var item);
        var piece = has ? FindPiece(item!) : null;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##outfitSlot" + slot, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var rounding = 8f * S;
        var accent = has ? piece != null ? UiKit.Good : UiKit.Accent : UiKit.Muted with { W = 0.4f };
        var dragged = draggedPiece is { } dragId ? plugin.Configuration.WardrobePieces.Find(p => p.Id == dragId) : null;
        var fits = dragged != null && dragged.Slot == slot;
        if (dragged != null && ImGui.BeginDragDropTarget())
        {
            if (fits)
            {
                var payload = ImGui.AcceptDragDropPayload(DragId);
                if (!payload.IsNull)
                {
                    Choose(dragged);
                    draggedPiece = null;
                }
            }

            ImGui.EndDragDropTarget();
        }

        var h = Motion.Towards("osh" + slot, hovered);
        var active = Motion.Towards("osa" + slot, sidePanel && pickSlot == slot);
        var invite = Motion.Towards("osd" + slot, fits);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.035f + (0.035f * h))), rounding);
        if (invite > 0.01f)
        {
            var pulse = 0.5f + (0.5f * MathF.Sin(Environment.TickCount64 / 160f));
            drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Good with { W = (0.06f + (0.06f * pulse)) * invite }), rounding);
            drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Good with { W = (0.5f + (0.4f * pulse)) * invite }), rounding, ImDrawFlags.None, 1.5f * S);
        }

        if (active > 0.01f)
        {
            drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.9f * active }), rounding, ImDrawFlags.None, 1.5f * S);
        }

        drawList.AddRectFilled(pos, new Vector2(pos.X + 3f * S, pos.Y + size.Y), ImGui.GetColorU32(accent), rounding, ImDrawFlags.RoundCornersLeft);
        Motion.Glow(drawList, pos, pos + size, rounding, UiKit.Good, Motion.FlashValue("os" + slot));

        var iconSize = size.Y - 14f * S;
        var iconPos = pos + new Vector2(10f * S, 7f * S);
        drawList.AddRectFilled(iconPos, iconPos + new Vector2(iconSize), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.4f)), 6f * S);
        if (piece != null && Texture(piece.Id) is { } own)
        {
            var aspect = (float)own.Width / own.Height;
            var uv0 = aspect > 1f ? new Vector2((1f - 1f / aspect) / 2f, 0f) : new Vector2(0f, (1f - aspect) / 2f);
            drawList.AddImageRounded(own.Handle, iconPos, iconPos + new Vector2(iconSize), uv0, Vector2.One - uv0, 0xFFFFFFFF, 6f * S);
        }
        else if (has && plugin.GameIcon(service.ItemIcon(slot, item!.ItemId)) is { } icon)
        {
            drawList.AddImageRounded(icon, iconPos, iconPos + new Vector2(iconSize), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
        }
        else
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = WardrobeTab.SlotIcon(slot).ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                drawList.AddText(iconPos + (new Vector2(iconSize) - glyphSize) / 2f, ImGui.GetColorU32(UiKit.Muted with { W = 0.5f }), glyph);
            }
        }

        if (has && !DesignBuilder.IsNothing(item!.ItemId))
        {
            var dot = iconPos + new Vector2(iconSize - 5f * S, iconSize - 5f * S);
            foreach (var stainId in new[] { item.Stain2, item.Stain1 })
            {
                if (stainId != 0 && service.Stains().FirstOrDefault(s => s.Id == stainId) is { Id: not 0 } stain)
                {
                    var rgb = stain.Color;
                    drawList.AddCircleFilled(dot, 5f * S, ImGui.GetColorU32(new Vector4(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f)));
                    drawList.AddCircle(dot, 5f * S, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.7f)), 0, 1.2f * S);
                    dot.X -= 9f * S;
                }
            }
        }

        var x = iconPos.X + iconSize + 10f * S;
        var right = pos.X + size.X - 10f * S - (has ? (ImGui.GetFrameHeight() + 6f * S) * 2f : 0f);
        var isHidden = has && hiddenSlots.Contains(slot);
        var y = pos.Y + 8f * S;
        UiKit.FitText(drawList, new Vector2(x, y), right, ImGui.GetColorU32(UiKit.Muted), WardrobeTab.SlotName(slot).ToUpperInvariant());
        y += ImGui.GetTextLineHeight() + 2f * S;
        var title = !has ? Loc.T("Outfit.NotIncluded") : DesignBuilder.IsNothing(item!.ItemId) ? Loc.T("Outfit.Nothing") : piece?.Name ?? service.ItemName(slot, item.ItemId);
        var titleColor = !has || isHidden ? UiKit.Muted : piece != null ? UiKit.Good : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        UiKit.FitText(drawList, new Vector2(x, y), right, ImGui.GetColorU32(titleColor), isHidden ? title + "  (" + Loc.T("Outfit.Hidden") + ")" : title);
        if (isHidden)
        {
            drawList.AddRectFilled(iconPos, iconPos + new Vector2(iconSize), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f)), 6f * S);
        }

        var removeHovered = false;
        var eyeHovered = false;
        if (has)
        {
            var frame = ImGui.GetFrameHeight();
            var buttonMin = new Vector2(pos.X + size.X - 10f * S - frame, pos.Y + (size.Y - frame) / 2f);
            var eyeMin = buttonMin - new Vector2(frame + 6f * S, 0f);
            removeHovered = hovered && ImGui.IsMouseHoveringRect(buttonMin, buttonMin + new Vector2(frame));
            eyeHovered = hovered && ImGui.IsMouseHoveringRect(eyeMin, eyeMin + new Vector2(frame));
            var eyeLift = Motion.Towards("oseye" + slot, eyeHovered, 20f);
            if (eyeLift > 0.01f || isHidden)
            {
                drawList.AddRectFilled(eyeMin, eyeMin + new Vector2(frame), ImGui.GetColorU32(UiKit.Accent with { W = MathF.Max(isHidden ? 0.18f : 0f, 0.22f * eyeLift) }), 6f * S);
            }

            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.Times.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                drawList.AddText(buttonMin + (new Vector2(frame) - glyphSize) / 2f, ImGui.GetColorU32(removeHovered ? UiKit.Bad : UiKit.Muted), glyph);
                var eye = (isHidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye).ToIconString();
                var eyeSize = ImGui.CalcTextSize(eye);
                drawList.AddText(eyeMin + (new Vector2(frame) - eyeSize) / 2f, ImGui.GetColorU32(isHidden ? UiKit.Accent : Motion.Mix(UiKit.Muted, UiKit.Accent, eyeLift)), eye);
            }
        }

        if (hovered && dragged == null)
        {
            ImGui.SetTooltip(removeHovered ? Loc.T("Outfit.RemoveSlot")
                : eyeHovered ? (isHidden ? Loc.T("Outfit.ShowSlot") : Loc.T("Outfit.HideSlot"))
                : sidePanel ? Loc.T("Outfit.SelectSlotTooltip") : Loc.T("Outfit.PickTooltip"));
        }

        if (!clicked)
        {
            return;
        }

        if (removeHovered)
        {
            RemoveSlotWithPreview(slot);
            return;
        }

        if (eyeHovered)
        {
            ToggleHidden(slot);
            return;
        }

        if (pickSlot != slot)
        {
            pieceSearch = string.Empty;
        }

        pickSlot = slot;
        showAllSlots = false;
        if (!sidePanel)
        {
            pieceSearch = string.Empty;
            openPicker = true;
        }
    }

    private void DrawPiecePicker()
    {
        if (openPicker)
        {
            openPicker = false;
            ImGui.OpenPopup("##outfitPicker");
        }

        ImGui.SetNextWindowSize(new Vector2(560f * S, 0f));
        using var popup = ImRaii.Popup("##outfitPicker");
        if (!popup || draft == null)
        {
            return;
        }

        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, WardrobeTab.SlotName(pickSlot).ToUpperInvariant());
        }

        var pieces = plugin.Configuration.WardrobePieces.Where(p => p.Slot == pickSlot && p.ItemId != 0).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (pieces.Count > 6)
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.IsWindowAppearing())
            {
                ImGui.SetKeyboardFocusHere();
            }

            ImGui.InputTextWithHint("##outfitPieceSearch", Loc.T("Pieces.Search"), ref pieceSearch, 60);
        }

        var worn = previewActive ? null : service.CurrentItem(pickSlot);
        if (worn is { ItemId: not 0 } now)
        {
            ImGui.TextDisabled(Loc.T("Pieces.WearingNow").ToUpperInvariant());
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Good))
            {
                if (ImGui.Selectable(service.ItemName(pickSlot, now.ItemId) + "##pickWorn"))
                {
                    SetSlot(new DesignBuilder.DesignItem(pickSlot, now.ItemId, now.Stain1, now.Stain2), null);
                    ImGui.CloseCurrentPopup();
                }
            }

            ImGui.Separator();
        }

        DrawGameItemButtons("popup");
        DrawSlotDyes("popup");
        ImGui.Separator();

        var livePopup = plugin.Configuration.OutfitLivePreview;
        if (ImGui.Checkbox(Loc.T("Outfit.LivePreview") + "##popupLive", ref livePopup))
        {
            SetLivePreview(livePopup);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Outfit.LivePreviewTooltip"));
        }

        ImGui.TextDisabled(Loc.T("Outfit.FromWardrobe").ToUpperInvariant());
        if (pieces.Count == 0)
        {
            UiKit.Hint(Loc.T("Outfit.NoPieces"));
        }

        var visible = pieces.Where(p => pieceSearch.Length == 0 || p.Name.Contains(pieceSearch, StringComparison.OrdinalIgnoreCase)).ToList();
        var cardWidth = 120f * S;
        var cardHeight = cardWidth * 4f / 3f + ImGui.GetTextLineHeight() + 14f * S;
        var spacing = 8f * S;
        var columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing) / (cardWidth + spacing)));
        var rows = (visible.Count + columns - 1) / columns;
        var listHeight = MathF.Min(2.2f * (cardHeight + spacing), rows * (cardHeight + spacing) + 4f * S);
        using (var list = ImRaii.Child("##outfitPieceList", new Vector2(-1, MathF.Max(listHeight, 1f)), false))
        {
            var current = draft.Items.TryGetValue(pickSlot, out var chosen) ? FindPiece(chosen) : null;
            for (var i = 0; i < visible.Count; i++)
            {
                if (i % columns != 0)
                {
                    ImGui.SameLine(0, spacing);
                }

                if (PieceCard(visible[i], new Vector2(cardWidth, cardHeight), visible[i] == current))
                {
                    Choose(visible[i]);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
    }

    private bool PieceCard(WardrobePiece piece, Vector2 size, bool chosen)
    {
        var basePos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##pickCard" + piece.Id, size);
        var hovered = ImGui.IsItemHovered();
        if (ImGui.BeginDragDropSource())
        {
            draggedPiece = piece.Id;
            ImGui.SetDragDropPayload(DragId, ReadOnlySpan<byte>.Empty);
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent))
            {
                ImGui.TextUnformatted(WardrobeTab.SlotName(piece.Slot).ToUpperInvariant());
            }

            ImGui.TextUnformatted(piece.Name);
            ImGui.EndDragDropSource();
        }

        var h = Motion.Towards("opc" + piece.Id, hovered && draggedPiece == null);
        var pos = basePos - new Vector2(0f, 2f * S * h);
        var drawList = ImGui.GetWindowDrawList();
        var imageMax = new Vector2(pos.X + size.X, pos.Y + size.X * 4f / 3f);
        var rounding = 8f * S;
        Motion.Shadow(drawList, pos, pos + size, rounding, h);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.04f + (0.04f * h))), rounding);
        drawList.AddRectFilled(pos, imageMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), rounding, ImDrawFlags.RoundCornersTop);
        if (Texture(piece.Id) is { } texture)
        {
            var box = imageMax - pos;
            var imageAspect = (float)texture.Width / texture.Height;
            var boxAspect = box.X / box.Y;
            Vector2 uv0;
            Vector2 uv1;
            if (imageAspect > boxAspect)
            {
                var visible = boxAspect / imageAspect;
                uv0 = new Vector2((1f - visible) / 2f, 0f);
                uv1 = new Vector2(1f - (1f - visible) / 2f, 1f);
            }
            else
            {
                var visible = imageAspect / boxAspect;
                uv0 = new Vector2(0f, (1f - visible) / 2f);
                uv1 = new Vector2(1f, (1f - visible) / 2f + visible);
            }

            drawList.AddImageRounded(texture.Handle, pos, imageMax, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersTop);
        }
        else if (plugin.GameIcon(service.ItemIcon(piece.Slot, piece.ItemId)) is { } icon)
        {
            var side = MathF.Min(size.X * 0.55f, 64f * S);
            var at = (pos + imageMax) / 2f - new Vector2(side / 2f);
            drawList.AddImageRounded(icon, at, at + new Vector2(side), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
        }

        if (piece.Mods.Count > 0)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var puzzle = FontAwesomeIcon.PuzzlePiece.ToIconString();
                var puzzleSize = ImGui.CalcTextSize(puzzle);
                var badge = new Vector2(pos.X + size.X - puzzleSize.X - 12f * S, pos.Y + 6f * S);
                drawList.AddRectFilled(badge - new Vector2(4f) * S, badge + puzzleSize + new Vector2(4f) * S, ImGui.GetColorU32(UiKit.Accent with { W = 0.8f }), 6f * S);
                drawList.AddText(badge, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), puzzle);
            }
        }

        UiKit.FitText(drawList, new Vector2(pos.X + 8f * S, imageMax.Y + 6f * S), pos.X + size.X - 6f * S, ImGui.GetColorU32(chosen ? UiKit.Good : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), piece.Name);
        var border = Motion.Mix(new Vector4(1f, 1f, 1f, 0.08f), UiKit.Accent with { W = 0.8f }, h);
        if (chosen)
        {
            border = UiKit.Good;
        }

        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(border), rounding, ImDrawFlags.None, chosen ? 2f : 1f + h);
        if (hovered && draggedPiece == null)
        {
            ImGui.SetTooltip(piece.Name + "\n" + service.ItemName(piece.Slot, piece.ItemId) + (piece.Mods.Count > 0 ? "\n" + string.Join("\n", piece.Mods.Select(m => "• " + m.Name)) : string.Empty));
        }

        return clicked;
    }

    private void SetSlot(DesignBuilder.DesignItem item, WardrobePiece? piece)
    {
        var d = draft!;
        RemoveSlot(item.Slot);
        d.Items[item.Slot] = item;
        if (item.Slot is not (1 or 2))
        {
            pickSlot = item.Slot;
        }

        if (piece != null)
        {
            foreach (var mod in piece.Mods)
            {
                if (d.Mods.All(m => !string.Equals(m.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)))
                {
                    d.Mods.Add(new WardrobeMod { Directory = mod.Directory, Name = mod.Name, Priority = mod.Priority, Settings = mod.Settings.ToDictionary(k => k.Key, v => new List<string>(v.Value)) });
                }
            }
        }

        d.Dirty = true;
    }

    private void RemoveSlot(byte slot)
    {
        RemoveSlotData(slot);
    }

    private void RemoveSlotWithPreview(byte slot)
    {
        hiddenSlots.Remove(slot);
        RemoveSlotData(slot);
        PreviewRemoved(slot);
    }

    private void RemoveSlotData(byte slot)
    {
        var d = draft!;
        if (!d.Items.Remove(slot, out var old))
        {
            return;
        }

        if (FindPiece(old) is { } piece)
        {
            var stillUsed = d.Items.Values.Select(FindPiece).Where(p => p != null).SelectMany(p => p!.Mods).Select(m => m.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
            d.Mods.RemoveAll(m => piece.Mods.Any(pm => string.Equals(pm.Directory, m.Directory, StringComparison.OrdinalIgnoreCase)) && !stillUsed.Contains(m.Directory));
        }

        d.Dirty = true;
    }

    private void DrawMods()
    {
        var d = draft!;
        if (d.Mods.Count == 0)
        {
            UiKit.Hint(Loc.T("Pieces.DraftNoMods"));
            return;
        }

        WardrobeMod? remove = null;
        foreach (var mod in d.Mods)
        {
            using var id = ImRaii.PushId(mod.Directory);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.PuzzlePiece.ToIconString());
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(UiKit.Ellipsize(mod.Name, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() * 2f - 18f * S));
            if (ImGui.IsItemHovered())
            {
                var options = mod.Settings.Where(o => o.Value.Count > 0).Select(o => o.Key + ": " + string.Join(", ", o.Value));
                ImGui.SetTooltip(mod.Name + "\n" + string.Join("\n", options));
            }

            ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight() * 2f - ImGui.GetStyle().ItemSpacing.X);
            var expanded = ModOptionsEditor.ToggleButton(service, mod, "outfit");
            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                remove = mod;
            }

            if (expanded && ModOptionsEditor.Draw(service, mod))
            {
                d.Dirty = true;
                if (plugin.Configuration.OutfitLivePreview)
                {
                    ApplyPreview();
                }
            }
        }

        if (remove != null)
        {
            d.Mods.Remove(remove);
            d.Dirty = true;
        }
    }

    private void DrawCloseConfirm()
    {
        if (confirmClose)
        {
            confirmClose = false;
            ImGui.OpenPopup("##outfitDiscard");
        }

        using var popup = ImRaii.Popup("##outfitDiscard");
        if (!popup)
        {
            return;
        }

        ImGui.TextUnformatted(Loc.T("Outfit.DiscardConfirm"));
        ImGui.Spacing();
        if (UiKit.DangerButton(FontAwesomeIcon.Times, Loc.T("Outfit.Discard")))
        {
            Close();
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("Common.Cancel")))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void Save()
    {
        var d = draft!;
        var (id, error) = plugin.Designs.Create(d.Name.Trim(), d.Items.Values.ToList(), d.Mods, null, CompetingMods(), plugin.Configuration.OutfitEmptyAsNothing);
        if (id == null)
        {
            d.Error = error ?? Loc.T("PreviewManager.Error.Generic");
            return;
        }

        var old = d.Original;
        if (old != null && old != id)
        {
            plugin.Designs.Delete(old.Value);
        }

        Saved?.Invoke(old, id);
        d.Original = id;
        d.Dirty = false;
        d.Error = null;
        if (pendingShot != null && id is { } savedId)
        {
            StoreShot(pendingShot, savedId);
            pendingShot.Dispose();
            pendingShot = null;
            shotStatus = Loc.T("Outfit.ShotSaved");
        }
    }

    private List<WardrobeMod> CompetingMods()
    {
        var result = new List<WardrobeMod>();
        if (!plugin.Configuration.OutfitDisableCompeting || draft == null || draft.Mods.Count == 0)
        {
            return result;
        }

        var own = new HashSet<string>(draft.Mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        foreach (var item in draft.Items.Values)
        {
            var source = FindPiece(item);
            if (source == null || source.Mods.Count == 0)
            {
                continue;
            }

            var probe = new WardrobePiece { Id = Guid.NewGuid(), Slot = item.Slot, ItemId = item.ItemId };
            probe.Mods.AddRange(draft.Mods.Where(m => source.Mods.Any(pm => string.Equals(pm.Directory, m.Directory, StringComparison.OrdinalIgnoreCase))));
            foreach (var conflict in service.FindConflicts(probe))
            {
                if (own.Contains(conflict.OtherDirectory) || service.IsBaseMod(conflict.OtherDirectory, conflict.OtherName) || result.Exists(m => string.Equals(m.Directory, conflict.OtherDirectory, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                result.Add(new WardrobeMod { Directory = conflict.OtherDirectory, Name = conflict.OtherName, Priority = conflict.OtherPriority });
            }
        }

        return result;
    }

    private void TryOn() => ApplyPreview();

    private void TryOnAll()
    {
        var d = draft!;
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var temps = new List<WardrobePiece>();
        foreach (var item in d.Items.Values.Where(i => !hiddenSlots.Contains(i.Slot)))
        {
            var source = FindPiece(item);
            var temp = new WardrobePiece { Id = source?.Id ?? Guid.NewGuid(), Slot = item.Slot, ItemId = item.ItemId, Stain1 = item.Stain1, Stain2 = item.Stain2, IgnoreConflicts = true };
            foreach (var mod in d.Mods)
            {
                if (source != null && source.Mods.Any(m => string.Equals(m.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)) && assigned.Add(mod.Directory))
                {
                    temp.Mods.Add(mod);
                }
            }

            temps.Add(temp);
        }

        if (temps.Count > 0)
        {
            temps[0].Mods.AddRange(d.Mods.Where(m => !assigned.Contains(m.Directory)));
        }

        foreach (var temp in temps)
        {
            service.Wear(temp, Array.Empty<WardrobeConflict>(), false);
            previewSlots.Add(temp.Slot);
        }
    }

    private WardrobePiece? FindPiece(DesignBuilder.DesignItem item) =>
        plugin.Configuration.WardrobePieces.Find(p => p.Slot == item.Slot && p.ItemId == item.ItemId && p.Stain1 == item.Stain1 && p.Stain2 == item.Stain2)
        ?? plugin.Configuration.WardrobePieces.Find(p => p.Slot == item.Slot && p.ItemId == item.ItemId);

    private IDalamudTextureWrap? Texture(Guid id)
    {
        if (!previewCache.TryGetValue(id, out var path))
        {
            path = ModPreviewScanner.FindPreviewImage(Path.Combine(previewRoot, id.ToString()));
            previewCache[id] = path;
        }

        var texture = path != null ? textureCache.GetOrLoad(path) : null;
        return texture is { Width: > 0, Height: > 0 } ? texture : null;
    }
}
