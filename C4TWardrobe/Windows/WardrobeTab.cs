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

internal sealed partial class WardrobeTab
{
    private const string AllKey = "all";
    private const string WornKey = "worn";

    private readonly Plugin plugin;
    private readonly WardrobeService service;
    private readonly PreviewTextureCache textureCache;
    private readonly GlamourerZoomWindow zoomWindow;
    private readonly string previewRoot;
    private readonly Dictionary<Guid, string?> previewCache = new();
    private long previewCacheAt;

    private string drawer = AllKey;
    private Guid? selected;
    private string itemSearch = string.Empty;
    private string modSearch = string.Empty;
    private WardrobePiece? conflictPiece;
    private List<KeyValuePair<string, string>> modListCache = new();
    private HashSet<string> enabledCache = new(StringComparer.OrdinalIgnoreCase);
    private bool ignoreFromNowOn;
    private readonly HashSet<Guid> multi = new();
    private readonly TagFilter filter = new();
    private DesignDraft? draft;
    private bool openDraft;
    private bool scrollToSelected;
    private Guid? renameId;
    private string renameText = string.Empty;
    private bool openRename;
    private readonly Dictionary<byte, (WardrobeService.SlotSnapshot Snap, Guid? PieceId)> hiddenWorn = new();

    internal Action<WardrobePiece>? StartOutfitWith { get; set; }

    private sealed class DesignDraft
    {
        public string Name = string.Empty;

        public List<(DesignBuilder.DesignItem Item, string Label, bool Include)> Items = new();

        public List<(WardrobeMod Mod, bool IsBase, bool Include)> Mods = new();

        public string? Error;
    }
    private (ulong ItemId, byte Stain1, byte Stain2)? wornInSlot;
    private string stainSearch = string.Empty;
    private HashSet<string> matchingCache = new(StringComparer.OrdinalIgnoreCase);
    private string? matchingItem;
    private bool openConflict;
    private List<WardrobeConflict> conflicts = new();
    private string? status;
    private bool statusError;
    private long statusAt;

    public WardrobeTab(Plugin plugin, WardrobeService service, PreviewTextureCache textureCache, GlamourerZoomWindow zoomWindow, string previewRoot)
    {
        this.plugin = plugin;
        this.service = service;
        this.textureCache = textureCache;
        this.zoomWindow = zoomWindow;
        this.previewRoot = previewRoot;
        service.FindPiece = id => Pieces.Find(p => p.Id == id);
    }

    private static float S => ImGuiHelpers.GlobalScale;

    private Configuration Config => plugin.Configuration;

    private List<WardrobePiece> Pieces => Config.WardrobePieces;

    public void Draw(string search, float height)
    {
        service.Detect(Pieces);
        Care.StepScan();
        Care.QuickCheckIfDue();
        plugin.ModRepair.ScanIfDue();
        if (Environment.TickCount64 - previewCacheAt > 2000)
        {
            previewCache.Clear();
            previewCacheAt = Environment.TickCount64;
        }

        var detailsWidth = Config.GlamourerShowDetails ? 300f * S : 0f;
        if (Config.GlamourerShowSidebar)
        {
            using (var sidebar = ImRaii.Child("##pieceDrawers", new Vector2(210f * S, height), true))
            {
                if (sidebar)
                {
                    DrawDrawers();
                }
            }

            ImGui.SameLine();
        }
        var gridWidth = ImGui.GetContentRegionAvail().X - (detailsWidth > 0 ? detailsWidth + ImGui.GetStyle().ItemSpacing.X : 0f);
        using (var grid = ImRaii.Child("##pieceGrid", new Vector2(gridWidth, height), false))
        {
            if (grid)
            {
                DrawGrid(search);
            }
        }

        if (detailsWidth > 0)
        {
            ImGui.SameLine();
            using var details = ImRaii.Child("##pieceDetails", new Vector2(detailsWidth, height), true, ImGuiWindowFlags.AlwaysVerticalScrollbar);
            if (details)
            {
                DrawDetails();
            }
        }

        DrawConflictPopup();
        DrawDraftPopup();
        DrawRenamePopup();
        DrawCollectionPopups();
    }

    public void DrawFooter()
    {
        ImGui.TextDisabled(Loc.T("Pieces.FooterHint"));
        if (status != null && Environment.TickCount64 - statusAt < 7000)
        {
            ImGui.SameLine(0, 16f * S);
            ImGui.TextColored(statusError ? UiKit.Bad : UiKit.Good, status);
        }

        DrawUndo();
    }

    private void DrawDrawers()
    {
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Pieces.New"), null, null, null, new Vector2(-1, 0)))
        {
            ImGui.OpenPopup("##newPieceSlot");
        }

        using (var popup = ImRaii.Popup("##newPieceSlot"))
        {
            if (popup)
            {
                ImGui.TextDisabled(Loc.T("Pieces.ChooseSlot"));
                ImGui.Spacing();
                var count = 0;
                foreach (var (slot, _) in WardrobeService.Slots)
                {
                    if (count++ % 3 != 0)
                    {
                        ImGui.SameLine();
                    }

                    if (SlotButton(slot))
                    {
                        var piece = new WardrobePiece { Name = Loc.T("Pieces.NewName"), Slot = slot };
                        plugin.Profiles.AssignDefaultBody(piece);
                        Pieces.Add(piece);
                        selected = piece.Id;
                        drawer = "slot" + slot;
                        plugin.SaveConfiguration();
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
        }

        ImGui.Spacing();
        Entry(AllKey, FontAwesomeIcon.Tshirt, Loc.T("Pieces.All"), Pieces.Count);
        Entry(WornKey, FontAwesomeIcon.UserCheck, Loc.T("Pieces.WornNow"), service.Worn.Count);

        ImGui.Spacing();
        if (UiKit.Fold(Loc.T("Pieces.Slots"), ref slotsOpen))
        {
            foreach (var (slot, _) in WardrobeService.Slots)
            {
                var count = Pieces.Count(p => p.Slot == slot);
                if (count > 0 || drawer == "slot" + slot)
                {
                    Entry("slot" + slot, SlotIcon(slot), SlotName(slot), count);
                }
            }
        }

        DrawCollectionDrawers();
        DrawToolDrawers();
    }

    private bool slotsOpen = true;
    private bool collectionsOpen = true;

    private static bool SlotButton(byte slot)
    {
        var size = new Vector2(96f, 62f) * S;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##slotPick" + slot, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = hovered ? 0.3f : 0.08f }), 8f * S);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = hovered ? 0.9f : 0.3f }), 8f * S);
        float iconHeight;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var icon = SlotIcon(slot).ToIconString();
            var iconSize = ImGui.CalcTextSize(icon);
            iconHeight = iconSize.Y;
            drawList.AddText(new Vector2(pos.X + (size.X - iconSize.X) / 2f, pos.Y + 10f * S), ImGui.GetColorU32(hovered ? UiKit.Accent : UiKit.Muted), icon);
        }

        var label = SlotName(slot);
        var labelSize = ImGui.CalcTextSize(label);
        drawList.AddText(new Vector2(pos.X + (size.X - labelSize.X) / 2f, pos.Y + 14f * S + iconHeight), ImGui.GetColorU32(ImGuiCol.Text), label);
        return clicked;
    }

    private void Entry(string key, FontAwesomeIcon icon, string label, int count, Vector4? countColor = null)
    {
        var active = drawer == key;
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        if (ImGui.InvisibleButton("##drawer" + key, new Vector2(width, height)))
        {
            drawer = key;
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var hover = Motion.Towards("dr" + key, hovered);
        var on = Motion.Towards("dra" + key, active);
        var fill = MathF.Max(hover * 0.12f, on * 0.25f);
        if (fill > 0.005f)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = fill }), 6f * S);
        }

        if (on > 0.01f)
        {
            drawList.AddRectFilled(pos + new Vector2(0f, height * (1f - on) / 2f), pos + new Vector2(3f * S, height * (1f + on) / 2f), ImGui.GetColorU32(UiKit.Accent with { W = on }), 2f * S);
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var text = icon.ToIconString();
            var size = ImGui.CalcTextSize(text);
            drawList.AddText(new Vector2(pos.X + 8f * S, pos.Y + (height - size.Y) / 2f), ImGui.GetColorU32(active ? UiKit.Accent : UiKit.Muted), text);
        }

        var y = pos.Y + (height - ImGui.GetTextLineHeight()) / 2f;
        UiKit.FitText(drawList, new Vector2(pos.X + 30f * S, y), pos.X + width - ImGui.CalcTextSize(count.ToString()).X - 14f * S, ImGui.GetColorU32(ImGuiCol.Text), label);
        var countText = count.ToString();
        drawList.AddText(new Vector2(pos.X + width - ImGui.CalcTextSize(countText).X - 8f * S, y), ImGui.GetColorU32(countColor ?? UiKit.Muted), countText);
    }

    private byte? SlotOfDrawer() => drawer.StartsWith("slot") && byte.TryParse(drawer[4..], out var slot) ? slot : null;

    private void DrawGrid(string search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            switch (drawer)
            {
                case WornKey:
                    DrawWornPanel();
                    return;
                case ScanKey:
                    DrawScanPanel();
                    return;
                case CareKey:
                    DrawCarePanel();
                    return;
                case TrashKey:
                    DrawTrashPanel();
                    return;
            }
        }

        var collection = ActiveCollection;
        if (drawer.StartsWith("col") && collection == null)
        {
            drawer = AllKey;
        }

        IEnumerable<WardrobePiece> query = drawer switch
        {
            AllKey or ScanKey or CareKey or TrashKey => Pieces,
            WornKey => Pieces.Where(p => service.Worn.TryGetValue(p.Slot, out var id) && id == p.Id),
            _ when collection != null => collection.Pieces.Select(id => Pieces.Find(p => p.Id == id)).Where(p => p != null).Select(p => p!),
            _ => Pieces.Where(p => p.Slot == SlotOfDrawer()),
        };

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = Pieces.Where(p => MatchesSearch(p, search));
        }

        if (filter.Active)
        {
            var stains = service.Stains();
            query = query.Where(p => filter.Matches(TagsWithBodies(p), () => TagFilter.ColorsOf(new[] { p.Stain1, p.Stain2 }, stains)));
        }

        if (BodyFilterActive)
        {
            query = query.Where(plugin.Profiles.Fits);
        }

        var list = collection != null && string.IsNullOrWhiteSpace(search) ? query.ToList() : SortPieces(query);
        multi.RemoveWhere(id => Pieces.All(p => p.Id != id));
        DrawSortRow(collection != null && string.IsNullOrWhiteSpace(search));
        filter.Draw("pieces", Pieces.SelectMany(p => p.Tags).Concat(Config.BodyParts.Select(b => b.Name)));
        if (multi.Count > 0)
        {
            DrawSelectionBar();
        }

        ImGui.Spacing();
        if (list.Count == 0)
        {
            if (collection != null && collection.Pieces.Count == 0)
            {
                UiKit.EmptyState(FontAwesomeIcon.FolderOpen, Loc.T("Collections.EmptyTitle"), Loc.T("Collections.EmptyText"), null, null);
            }
            else if (Pieces.Count == 0)
            {
                UiKit.EmptyState(FontAwesomeIcon.Tshirt, Loc.T("Pieces.EmptyTitle"), Loc.T("Pieces.EmptyIntro"), Loc.T("Pieces.ShowWorn"), () => drawer = WornKey);
            }
            else
            {
                UiKit.EmptyState(FontAwesomeIcon.Search, Loc.T("Pieces.EmptyFilterTitle"), Loc.T("GlamourerPreview.Grid.Empty"), null, null);
            }

            return;
        }

        var spacing = 10f * S;
        var width = Math.Clamp(Config.GlamourerCardSize, 100f, 260f) * S;
        var avail = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((avail + spacing) / (width + spacing)));
        width += MathF.Max(0f, MathF.Min((avail - (columns * width + (columns - 1) * spacing)) / columns, 40f * S));
        var imageHeight = width * 4f / 3f;
        var size = new Vector2(width, imageHeight + ImGui.GetTextLineHeight() * 2f + 14f * S);
        ImGui.Dummy(new Vector2(1f, 3f * S));
        for (var i = 0; i < list.Count; i++)
        {
            if (i % columns != 0)
            {
                ImGui.SameLine(0, spacing);
            }
            else if (i > 0)
            {
                ImGui.Dummy(new Vector2(0, MathF.Max(0f, spacing - ImGui.GetStyle().ItemSpacing.Y * 2f)));
            }

            DrawCard(list[i], size, imageHeight);
        }
    }

    private void DrawCard(WardrobePiece piece, Vector2 size, float imageHeight)
    {
        var basePos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##piece" + piece.Id, size);
        DragSource(piece);
        ReorderTarget(piece, basePos, basePos + size);
        if (scrollToSelected && selected == piece.Id)
        {
            ImGui.SetScrollHereY(0.5f);
            scrollToSelected = false;
        }

        if (!ImGui.IsItemVisible())
        {
            return;
        }

        var hovered = ImGui.IsItemHovered();
        var ctxId = "##pieceCtx" + piece.Id;
        using (var ctx = ImRaii.ContextPopupItem(ctxId))
        {
            if (ctx)
            {
                DrawPieceMenu(piece);
            }
        }

        var key = "pc" + piece.Id;
        var h = Motion.Towards(key, hovered);
        var sel = Motion.Towards(key + "s", selected == piece.Id);
        var pos = basePos - new Vector2(0f, 3f * S * h);
        var max = pos + size;
        var imageMax = new Vector2(max.X, pos.Y + imageHeight);
        var drawList = ImGui.GetWindowDrawList();
        var rounding = 10f * S;
        var worn = service.Worn.TryGetValue(piece.Slot, out var wornId) && wornId == piece.Id;
        var accent = UiKit.Accent;
        var white = new Vector4(1f, 1f, 1f, 1f);

        Motion.Shadow(drawList, pos, max, rounding, h);
        drawList.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.04f + (0.04f * h))), rounding);
        drawList.AddRectFilled(pos, imageMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), rounding, ImDrawFlags.RoundCornersTop);
        if (Texture(piece.Id) is { } texture)
        {
            DrawImage(drawList, texture, pos, imageMax, rounding);
        }
        else if (piece.ItemId != 0 && plugin.GameIcon(service.ItemIcon(piece.Slot, piece.ItemId)) is { } gameIcon)
        {
            var side = MathF.Min(size.X * 0.5f, 64f * S) * (1f + (0.06f * h));
            var at = ((pos + imageMax) / 2f) - new Vector2(side / 2f);
            drawList.AddImageRounded(gameIcon, at, at + new Vector2(side), Vector2.Zero, Vector2.One, ImGui.GetColorU32(white with { W = 0.85f + (0.15f * h) }), 8f * S);
        }
        else
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var icon = SlotIcon(piece.Slot).ToIconString();
                var scale = 2.4f;
                var iconSize = ImGui.CalcTextSize(icon) * scale;
                drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * scale, (pos + imageMax - iconSize) / 2f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.12f + (0.08f * h))), icon);
            }
        }

        if (h > 0.01f)
        {
            drawList.AddRectFilledMultiColor(new Vector2(pos.X, imageMax.Y - 46f * S), imageMax, 0, 0, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f * h)), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f * h)));
        }

        var infoAlpha = 1f - (0.85f * h);
        var slotLabel = SlotName(piece.Slot);
        var slotSize = ImGui.CalcTextSize(slotLabel);
        var slotPos = pos + new Vector2(8f, 8f) * S;
        drawList.AddRectFilled(slotPos, slotPos + slotSize + new Vector2(12f, 4f) * S, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.6f * infoAlpha)), 8f * S);
        drawList.AddText(slotPos + new Vector2(6f, 2f) * S, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.9f * infoAlpha)), slotLabel);

        if (piece.Mods.Count > 0 && infoAlpha > 0.02f)
        {
            var modText = piece.Mods.Count.ToString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var icon = FontAwesomeIcon.PuzzlePiece.ToIconString();
                var iconSize = ImGui.CalcTextSize(icon);
                var badgeMin = new Vector2(max.X - iconSize.X - ImGui.CalcTextSize(modText).X - 22f * S, pos.Y + 8f * S);
                var badgeMax = new Vector2(max.X - 8f * S, pos.Y + 8f * S + iconSize.Y + 4f * S);
                drawList.AddRectFilled(badgeMin, badgeMax, ImGui.GetColorU32(accent with { W = 0.75f * infoAlpha }), 8f * S);
                drawList.AddText(badgeMin + new Vector2(6f, 2f) * S, ImGui.GetColorU32(white with { W = infoAlpha }), icon);
                ImGui.PopFont();
                drawList.AddText(new Vector2(badgeMin.X + 6f * S + iconSize.X + 4f * S, badgeMin.Y + 2f * S), ImGui.GetColorU32(white with { W = infoAlpha }), modText);
                ImGui.PushFont(UiBuilder.IconFont);
            }
        }

        if (worn)
        {
            var badge = Loc.T("Wardrobe.Worn");
            var badgeSize = ImGui.CalcTextSize(badge);
            var at = new Vector2(pos.X + 8f * S, imageMax.Y - badgeSize.Y - 12f * S);
            drawList.AddRectFilled(at, at + badgeSize + new Vector2(14f, 6f) * S, ImGui.GetColorU32(UiKit.Good with { W = 0.85f }), 10f * S);
            drawList.AddText(at + new Vector2(7f, 3f) * S, ImGui.GetColorU32(new Vector4(0.05f, 0.1f, 0.05f, 1f)), badge);
        }

        var mismatch = BodyMismatch(piece);
        if (mismatch && infoAlpha > 0.02f)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var warn = FontAwesomeIcon.ExclamationTriangle.ToIconString();
                var warnSize = ImGui.CalcTextSize(warn);
                var at = new Vector2(max.X - warnSize.X - 14f * S, imageMax.Y - warnSize.Y - 14f * S);
                drawList.AddRectFilled(at - new Vector2(5f * S), at + warnSize + new Vector2(5f * S), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.65f * infoAlpha)), 6f * S);
                drawList.AddText(at, ImGui.GetColorU32(UiKit.Warn with { W = infoAlpha }), warn);
            }
        }

        var buttonHovered = false;
        if (h > 0.01f)
        {
            var label = worn ? Loc.T("Pieces.TakeOff") : Loc.T("Pieces.TryOn");
            var labelSize = ImGui.CalcTextSize(label);
            var buttonSize = new Vector2(labelSize.X + 28f * S, labelSize.Y + 12f * S);
            var buttonMin = new Vector2(max.X - buttonSize.X - 8f * S, imageMax.Y - buttonSize.Y - 8f * S + ((1f - h) * 8f * S));
            buttonHovered = hovered && h > 0.5f && ImGui.IsMouseHoveringRect(buttonMin, buttonMin + buttonSize);
            var push = Motion.Towards(key + "w", buttonHovered, 20f);
            var color = worn ? UiKit.Bad : accent;
            drawList.AddRectFilled(buttonMin, buttonMin + buttonSize, ImGui.GetColorU32(color with { W = (0.8f + (0.2f * push)) * h }), buttonSize.Y / 2f);
            drawList.AddText(buttonMin + new Vector2(14f, 6f) * S, ImGui.GetColorU32(white with { W = h }), label);
        }

        var radius = 11f * S;
        var bubbleY = pos.Y + 8f * S + radius;
        var bubbleX = max.X - 8f * S - radius;
        Motion.IconBubble(drawList, key + "more", FontAwesomeIcon.EllipsisH, new Vector2(bubbleX, bubbleY), radius, accent, h, hovered, out var moreHovered);
        Motion.IconBubble(drawList, key + "ren", FontAwesomeIcon.Pen, new Vector2(bubbleX - (2f * radius) - 6f * S, bubbleY), radius, accent, h, hovered, out var renameHovered);
        Motion.IconBubble(drawList, key + "img", FontAwesomeIcon.Image, new Vector2(bubbleX - (4f * radius) - 12f * S, bubbleY), radius, accent, h, hovered, out var imageHovered);
        var bubbleHovered = moreHovered || renameHovered || imageHovered;

        var flash = Motion.FlashValue(key);
        Motion.Glow(drawList, pos, max, rounding, UiKit.Good, flash);

        var x = pos.X + 10f * S;
        var y = imageMax.Y + 7f * S;
        UiKit.FitText(drawList, new Vector2(x, y), max.X - 8f * S, ImGui.GetColorU32(ImGuiCol.Text), piece.Name);
        var sub = piece.ItemId != 0 ? service.ItemName(piece.Slot, piece.ItemId) : Loc.T("Pieces.NoItem");
        UiKit.FitText(drawList, new Vector2(x, y + ImGui.GetTextLineHeight() + 2f * S), max.X - 8f * S, ImGui.GetColorU32(UiKit.Muted), sub);

        var border = worn ? UiKit.Good with { W = 0.7f } : new Vector4(1f, 1f, 1f, 0.07f);
        border = Motion.Mix(border, accent with { W = 0.7f }, h);
        border = Motion.Mix(border, accent, sel);
        drawList.AddRect(pos, max, ImGui.GetColorU32(border), rounding, ImDrawFlags.None, 1f + MathF.Max(sel, worn ? 1f : 0f));

        if (multi.Contains(piece.Id))
        {
            drawList.AddRect(pos - new Vector2(2f * S), max + new Vector2(2f * S), ImGui.GetColorU32(UiKit.Warn), rounding + 2f * S, ImDrawFlags.None, 2f);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var check = FontAwesomeIcon.CheckCircle.ToIconString();
                drawList.AddText(new Vector2(pos.X + 8f * S, imageMax.Y - ImGui.CalcTextSize(check).Y - 8f * S - (worn ? ImGui.GetTextLineHeight() + 10f * S : 0f)), ImGui.GetColorU32(UiKit.Warn), check);
            }
        }

        if (clicked)
        {
            if (ImGui.GetIO().KeyCtrl)
            {
                if (!multi.Remove(piece.Id))
                {
                    multi.Add(piece.Id);
                }
            }
            else if (moreHovered)
            {
                selected = piece.Id;
                ImGui.OpenPopup(ctxId);
            }
            else if (renameHovered)
            {
                selected = piece.Id;
                BeginRename(piece);
            }
            else if (imageHovered)
            {
                selected = piece.Id;
                zoomWindow.Open(piece.Id, piece.Name);
            }
            else if (buttonHovered)
            {
                ToggleWear(piece);
            }
            else
            {
                selected = piece.Id;
            }
        }
        else if (hovered && !bubbleHovered && !buttonHovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            ToggleWear(piece);
        }

        if (hovered && !ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopupId))
        {
            var tip = moreHovered ? Loc.T("Pieces.More")
                : renameHovered ? Loc.T("Pieces.Rename")
                : imageHovered ? Loc.T("Wardrobe.SetImage")
                : piece.Name + (piece.Mods.Count > 0 ? "\n" + string.Join("\n", piece.Mods.Select(m => "• " + m.Name)) : string.Empty)
                    + (mismatch && plugin.Profiles.ActiveBody is { } activeBody ? "\n\n" + Loc.T("BodyWarn.Tooltip", activeBody.Name, BodyNames(piece)) : string.Empty)
                    + "\n\n" + Loc.T("Pieces.FooterHint");
            ImGui.SetTooltip(tip);
        }
    }

    private void DrawPieceMenu(WardrobePiece piece)
    {
        var worn = service.Worn.TryGetValue(piece.Slot, out var wornId) && wornId == piece.Id;
        ImGui.TextDisabled(UiKit.Ellipsize(piece.Name, 240f * S));
        ImGui.Separator();
        if (UiKit.MenuItem(worn ? FontAwesomeIcon.Undo : FontAwesomeIcon.Magic, worn ? Loc.T("Pieces.TakeOff") : Loc.T("Pieces.TryOn")))
        {
            ToggleWear(piece);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Pen, Loc.T("Pieces.Rename")))
        {
            BeginRename(piece);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Image, Loc.T("Wardrobe.SetImage")))
        {
            zoomWindow.Open(piece.Id, piece.Name);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.CameraRetro, Loc.T("Pieces.Photo"), !plugin.Screenshots.Pending))
        {
            TakePhoto(piece);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Tshirt, Loc.T("Pieces.NewOutfitWith"), piece.ItemId != 0 && StartOutfitWith != null))
        {
            StartOutfitWith?.Invoke(piece);
        }

        var marked = multi.Contains(piece.Id);
        if (UiKit.MenuItem(marked ? FontAwesomeIcon.MinusSquare : FontAwesomeIcon.CheckSquare, marked ? Loc.T("Pieces.Unmark") : Loc.T("Pieces.Mark")))
        {
            if (!multi.Remove(piece.Id))
            {
                multi.Add(piece.Id);
            }
        }

        if (filter.DrawTagMenu(piece.Tags, KnownTags()))
        {
            plugin.SaveConfiguration();
        }

        DrawCollectionMenu(new[] { piece });

        if (UiKit.MenuItem(FontAwesomeIcon.Copy, Loc.T("Pieces.Duplicate")))
        {
            Duplicate(piece);
        }

        ImGui.Separator();
        if (UiKit.MenuItem(FontAwesomeIcon.TrashAlt, Loc.T("Pieces.Delete"), color: UiKit.Bad))
        {
            Delete(piece);
        }
    }

    private IEnumerable<string> KnownTags() => Pieces.SelectMany(p => p.Tags).Concat(Config.OutfitTags.Values.SelectMany(t => t));

    private Guid? photoPiece;

    private void TakePhoto(WardrobePiece piece)
    {
        if (plugin.Screenshots.Pending)
        {
            return;
        }

        var wasWorn = service.Worn.TryGetValue(piece.Slot, out var wornId) && wornId == piece.Id;
        if (!wasWorn)
        {
            service.Wear(piece, Array.Empty<WardrobeConflict>(), false);
        }

        var focused = piece.Slot is not (1 or 2) && plugin.Camera.FocusSlot(piece.Slot);
        photoPiece = piece.Id;
        SetStatus(Loc.T("Pieces.PhotoCountdown"), false);
        plugin.Screenshots.Request(2, bitmap =>
        {
            photoPiece = null;
            if (focused)
            {
                plugin.Camera.EndFocus();
            }

            if (!wasWorn)
            {
                service.TakeOff(piece.Slot);
            }

            if (bitmap == null)
            {
                SetStatus(Loc.T("Outfit.ShotFailed"), true);
                return;
            }

            try
            {
                PreviewImageService.ReplacePreview(bitmap, Path.Combine(previewRoot, piece.Id.ToString()));
                previewCache.Remove(piece.Id);
                Motion.Flash("pc" + piece.Id);
                SetStatus(Loc.T("Pieces.PhotoSaved", piece.Name), false);
            }
            catch (Exception)
            {
                SetStatus(Loc.T("Outfit.ShotFailed"), true);
            }
            finally
            {
                bitmap.Dispose();
            }
        }, focused ? 0.8f : null);
    }

    private void BeginRename(WardrobePiece piece)
    {
        renameId = piece.Id;
        renameText = piece.Name;
        openRename = true;
    }

    private void DrawRenamePopup()
    {
        if (openRename)
        {
            openRename = false;
            ImGui.OpenPopup("##renamePiece");
        }

        using var popup = ImRaii.Popup("##renamePiece");
        if (!popup)
        {
            return;
        }

        var piece = Pieces.Find(p => p.Id == renameId);
        if (piece == null)
        {
            ImGui.CloseCurrentPopup();
            return;
        }

        ImGui.TextDisabled(Loc.T("Pieces.Rename").ToUpperInvariant());
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(280f * S);
        var enter = ImGui.InputText("##renameText", ref renameText, 80, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        var valid = !string.IsNullOrWhiteSpace(renameText);
        using (ImRaii.Disabled(!valid))
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        {
            if ((ImGui.Button(Loc.T("Common.Save")) || enter) && valid)
            {
                piece.Name = renameText.Trim();
                plugin.SaveConfiguration();
                Motion.Flash("pc" + piece.Id);
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button(Loc.T("Common.Cancel")) || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void Duplicate(WardrobePiece piece)
    {
        var copy = new WardrobePiece
        {
            Name = piece.Name + " " + Loc.T("Pieces.CopySuffix"),
            Slot = piece.Slot,
            ItemId = piece.ItemId,
            Stain1 = piece.Stain1,
            Stain2 = piece.Stain2,
            IgnoreConflicts = piece.IgnoreConflicts,
            Tags = new List<string>(piece.Tags),
            Bodies = new List<Guid>(piece.Bodies),
            Mods = piece.Mods.Select(m => new WardrobeMod
            {
                Directory = m.Directory,
                Name = m.Name,
                Priority = m.Priority,
                Settings = m.Settings.ToDictionary(k => k.Key, v => new List<string>(v.Value)),
            }).ToList(),
        };

        try
        {
            var source = Path.Combine(previewRoot, piece.Id.ToString());
            if (Directory.Exists(source))
            {
                var target = Path.Combine(previewRoot, copy.Id.ToString());
                Directory.CreateDirectory(target);
                foreach (var file in Directory.GetFiles(source))
                {
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
                }
            }
        }
        catch (Exception)
        {
        }

        Pieces.Add(copy);
        selected = copy.Id;
        scrollToSelected = true;
        plugin.SaveConfiguration();
        Motion.Flash("pc" + copy.Id);
        SetStatus(Loc.T("Pieces.Duplicated", copy.Name), false);
    }

    private List<WardrobePiece> SortPieces(IEnumerable<WardrobePiece> query)
    {
        var order = new Dictionary<Guid, int>();
        for (var i = 0; i < Pieces.Count; i++)
        {
            order[Pieces[i].Id] = i;
        }

        var slotOrder = WardrobeService.Slots.Select((s, i) => (s.Slot, i)).ToDictionary(x => x.Slot, x => x.i);
        return (Config.WardrobePieceSort switch
        {
            1 => query.OrderByDescending(p => order.GetValueOrDefault(p.Id)),
            2 => query.OrderBy(p => slotOrder.GetValueOrDefault(p.Slot)).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            3 => query.OrderByDescending(p => p.Mods.Count > 0).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        }).ToList();
    }

    private void DrawSortRow(bool manual)
    {
        if (manual)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(Loc.T("Collections.ManualOrder"));
        }
        else
        {
            var sorts = new[] { Loc.T("Pieces.SortName"), Loc.T("Pieces.SortRecent"), Loc.T("Pieces.SortSlot"), Loc.T("Pieces.SortMods") };
            var sort = Math.Clamp(Config.WardrobePieceSort, 0, sorts.Length - 1);
            ImGui.SetNextItemWidth(170f * S);
            if (ImGui.Combo("##pieceSort", ref sort, sorts, sorts.Length))
            {
                Config.WardrobePieceSort = sort;
                plugin.SaveConfiguration();
            }
        }

        if (plugin.Profiles.MultipleBodies && plugin.Profiles.ActiveBody is { } body)
        {
            ImGui.SameLine(0, 12f * S);
            var only = Config.ProfileFilterPieces;
            if (ImGui.Checkbox(Loc.T("Profiles.OnlyFitting", body.Name), ref only))
            {
                Config.ProfileFilterPieces = only;
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Profiles.OnlyFittingTooltip"));
            }
        }

        if (multi.Count == 0)
        {
            ImGui.SameLine(0, 12f * S);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(UiKit.Ellipsize(Loc.T("Pieces.MultiHint"), ImGui.GetContentRegionAvail().X));
        }
    }

    private bool BodyFilterActive => Config.ProfileFilterPieces && plugin.Profiles.MultipleBodies && plugin.Profiles.ActiveBody != null;

    private List<string> TagsWithBodies(WardrobePiece piece)
    {
        var result = new List<string>(piece.Tags);
        if (piece.Bodies.Count == 0)
        {
            result.AddRange(Config.BodyParts.Select(b => b.Name));
            return result;
        }

        foreach (var id in piece.Bodies)
        {
            if (plugin.Profiles.Body(id) is { } body)
            {
                result.Add(body.Name);
            }
        }

        return result;
    }

    private void DrawVariantControls(WardrobePiece piece)
    {
        if (plugin.Profiles.ActiveBody is not { } body)
        {
            if (piece.BodyVariants.Count > 0)
            {
                UiKit.Hint(Loc.T("Profiles.VariantsExist", piece.BodyVariants.Count));
            }

            return;
        }

        if (piece.BodyVariants.ContainsKey(body.Id))
        {
            ImGui.TextColored(UiKit.Accent, Loc.T("Profiles.VariantActive", body.Name));
            if (ImGui.SmallButton(Loc.T("Profiles.VariantRemove")))
            {
                piece.BodyVariants.Remove(body.Id);
                plugin.SaveConfiguration();
            }
        }
        else
        {
            ImGui.TextDisabled(Loc.T("Profiles.VariantDefault"));
            if (ImGui.SmallButton(Loc.T("Profiles.VariantCreate", body.Name)))
            {
                piece.BodyVariants[body.Id] = piece.BaseMods.Select(m => new WardrobeMod
                {
                    Directory = m.Directory,
                    Name = m.Name,
                    Priority = m.Priority,
                    Settings = m.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)),
                }).ToList();
                plugin.SaveConfiguration();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Profiles.VariantTooltip"));
            }
        }

        ImGui.Spacing();
    }

    private void DrawWornPanel()
    {
        if (!service.GlamourerAvailable)
        {
            UiKit.Callout(FontAwesomeIcon.ExclamationTriangle, UiKit.Warn, Loc.T("Pieces.NeedGlamourer"));
            return;
        }

        var slots = service.Snapshot();
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("Pieces.PanelTitle").ToUpperInvariant());
        }

        UiKit.Hint(Loc.T("Pieces.PanelHint"));
        ImGui.Spacing();

        var spacing = 10f * S;
        var columnWidth = (ImGui.GetContentRegionAvail().X - spacing) / 2f;
        var height = ImGui.GetTextLineHeight() * 2f + 26f * S;
        var left = new byte[] { 1, 3, 4, 5, 7, 8 };
        var right = new byte[] { 2, 9, 10, 11, 12, 14 };
        var unsaved = new List<WardrobeService.SlotSnapshot>();
        for (var row = 0; row < left.Length; row++)
        {
            foreach (var (column, slot) in new[] { (0, left[row]), (1, right[row]) })
            {
                if (column == 1)
                {
                    ImGui.SameLine(0, spacing);
                }

                var snap = slots.FirstOrDefault(s => s.Slot == slot);
                if (hiddenWorn.TryGetValue(slot, out var hidden))
                {
                    if (HiddenTile(slot, hidden.Snap, new Vector2(columnWidth, height)))
                    {
                        Unhide(slot);
                    }

                    continue;
                }

                if (SlotTile(slot, snap, new Vector2(columnWidth, height)) && snap != null)
                {
                    QuickSave(snap);
                }

                if (snap is { ItemId: not 0 } && FindSaved(snap) == null)
                {
                    unsaved.Add(snap);
                }
            }

            if (row == 0)
            {
                ImGui.Dummy(new Vector2(0, 6f * S));
            }
        }

        ImGui.Spacing();
        using (ImRaii.Disabled(unsaved.Count == 0))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Pieces.SaveAll", unsaved.Count)))
            {
                foreach (var snap in unsaved)
                {
                    QuickSave(snap);
                }

                SetStatus(Loc.T("Pieces.SavedAll", unsaved.Count), false);
            }
        }

        UiKit.SameLineIfFits(ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Magic, Loc.T("Pieces.SaveAsDesign")));
        using (ImRaii.Disabled(slots.All(x => x.ItemId == 0)))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Magic, Loc.T("Pieces.SaveAsDesign")))
            {
                StartDraftFromWorn(slots);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Pieces.SaveAsDesignTooltip"));
        }

        UiKit.SameLineIfFits(ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Times, Loc.T("Pieces.TakeOffAllSlots")));
        var occupied = slots.Where(x => x.ItemId != 0 && x.Slot is not 1 and not 2).ToList();
        using (ImRaii.Disabled(occupied.Count == 0))
        {
            if (UiKit.DangerButton(FontAwesomeIcon.Times, Loc.T("Pieces.TakeOffAllSlots")))
            {
                foreach (var snap in occupied)
                {
                    service.TakeOffSlot(snap.Slot);
                }

                hiddenWorn.Clear();

                service.Snapshot(true);
                service.Detect(Pieces, true);
            }
        }

        UiKit.SameLineIfFits(ImGui.GetFrameHeight());
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Sync))
        {
            service.ClearCache();
            service.Snapshot(true);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Pieces.PanelRefresh"));
        }
    }

    private WardrobePiece? FindSaved(WardrobeService.SlotSnapshot snap)
    {
        var active = new HashSet<string>(snap.Mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        var candidates = Pieces.Where(p => p.Slot == snap.Slot && p.ItemId == snap.ItemId).ToList();
        return candidates.Where(p => p.Mods.Count > 0 && p.Mods.All(m => active.Contains(m.Directory)))
                   .OrderByDescending(p => p.Mods.Count)
                   .ThenByDescending(p => p.Stain1 == snap.Stain1 && p.Stain2 == snap.Stain2)
                   .FirstOrDefault()
               ?? candidates.FirstOrDefault(p => p.Mods.Count == 0 && p.Stain1 == snap.Stain1 && p.Stain2 == snap.Stain2);
    }

    private bool SlotTile(byte slot, WardrobeService.SlotSnapshot? snap, Vector2 size)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##slotTile" + slot, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var empty = snap is not { ItemId: not 0 };
        var saved = empty ? null : FindSaved(snap!);
        var rounding = 8f * S;
        var accent = saved != null ? UiKit.Good : UiKit.Accent;
        var tileHover = Motion.Towards("wt" + slot + "h", hovered && !empty);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.035f + (0.035f * tileHover))), rounding);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(accent with { W = 0.45f * tileHover }), rounding);
        drawList.AddRectFilled(pos, new Vector2(pos.X + 3f * S, pos.Y + size.Y), ImGui.GetColorU32(empty ? UiKit.Muted with { W = 0.4f } : accent), rounding, ImDrawFlags.RoundCornersLeft);
        Motion.Glow(drawList, pos, pos + size, rounding, UiKit.Good, Motion.FlashValue("wt" + slot));

        var iconSize = size.Y - 14f * S;
        var iconPos = pos + new Vector2(10f * S, 7f * S);
        drawList.AddRectFilled(iconPos, iconPos + new Vector2(iconSize), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.4f)), 6f * S);
        if (saved != null && Texture(saved.Id) is { } own)
        {
            var aspect = (float)own.Width / own.Height;
            var uv0 = aspect > 1f ? new Vector2((1f - 1f / aspect) / 2f, 0f) : new Vector2(0f, (1f - aspect) / 2f);
            var uv1 = Vector2.One - uv0;
            drawList.AddImageRounded(own.Handle, iconPos, iconPos + new Vector2(iconSize), uv0, uv1, 0xFFFFFFFF, 6f * S);
        }
        else if (!empty && plugin.GameIcon(snap!.Icon) is { } icon)
        {
            drawList.AddImageRounded(icon, iconPos, iconPos + new Vector2(iconSize), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
        }
        else
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = SlotIcon(slot).ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                drawList.AddText(iconPos + (new Vector2(iconSize) - glyphSize) / 2f, ImGui.GetColorU32(UiKit.Muted with { W = 0.5f }), glyph);
            }
        }

        if (!empty)
        {
            var dotY = iconPos.Y + iconSize - 6f * S;
            var dotX = iconPos.X + iconSize - 6f * S;
            foreach (var stainId in new[] { snap!.Stain2, snap.Stain1 })
            {
                if (stainId == 0)
                {
                    continue;
                }

                var rgb = service.Stains().FirstOrDefault(s => s.Id == stainId).Color;
                var color = new Vector4(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
                drawList.AddCircleFilled(new Vector2(dotX, dotY), 5f * S, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.8f)));
                drawList.AddCircleFilled(new Vector2(dotX, dotY), 4f * S, ImGui.GetColorU32(color));
                dotX -= 11f * S;
            }
        }

        var x = iconPos.X + iconSize + 10f * S;
        var right = pos.X + size.X - 10f * S;
        var buttonWidth = ImGui.GetFrameHeight();
        var textRight = right - (empty ? 0f : buttonWidth * 3f + 18f * S);
        var y = pos.Y + 8f * S;
        var header = SlotName(slot).ToUpperInvariant();
        if (saved != null && !string.Equals(saved.Name, snap!.ItemName, StringComparison.OrdinalIgnoreCase))
        {
            header += "  ·  " + snap.ItemName;
        }

        UiKit.FitText(drawList, new Vector2(x, y), textRight, ImGui.GetColorU32(UiKit.Muted), header);
        y += ImGui.GetTextLineHeight() + 2f * S;
        var title = empty ? Loc.T("Pieces.SlotEmpty") : saved?.Name ?? snap!.ItemName;
        UiKit.FitText(drawList, new Vector2(x, y), textRight, ImGui.GetColorU32(empty ? UiKit.Muted : saved != null ? UiKit.Good : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), title);

        if (!empty)
        {
            var piece = snap!.Mods.Where(m => !m.IsBase).ToList();
            var badge = saved != null ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.PlusCircle;
            var buttonMin = new Vector2(right - buttonWidth, pos.Y + (size.Y - buttonWidth) / 2f);
            var buttonHovered = hovered && ImGui.IsMouseHoveringRect(buttonMin, buttonMin + new Vector2(buttonWidth));
            var offMin = buttonMin - new Vector2(buttonWidth + 6f * S, 0f);
            var offHovered = hovered && ImGui.IsMouseHoveringRect(offMin, offMin + new Vector2(buttonWidth));
            var eyeMin = offMin - new Vector2(buttonWidth + 6f * S, 0f);
            var eyeHovered = hovered && ImGui.IsMouseHoveringRect(eyeMin, eyeMin + new Vector2(buttonWidth));
            if (offHovered || buttonHovered || eyeHovered)
            {
                var hoverMin = offHovered ? offMin : eyeHovered ? eyeMin : buttonMin;
                drawList.AddRectFilled(hoverMin, hoverMin + new Vector2(buttonWidth), ImGui.GetColorU32((offHovered ? UiKit.Bad : UiKit.Accent) with { W = 0.2f }), 6f * S);
            }

            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = badge.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                drawList.AddText(buttonMin + (new Vector2(buttonWidth) - glyphSize) / 2f, ImGui.GetColorU32(saved != null ? UiKit.Good : buttonHovered ? UiKit.Accent : UiKit.Muted), glyph);
                var off = FontAwesomeIcon.Times.ToIconString();
                var offSize = ImGui.CalcTextSize(off);
                drawList.AddText(offMin + (new Vector2(buttonWidth) - offSize) / 2f, ImGui.GetColorU32(offHovered ? UiKit.Bad : UiKit.Muted), off);
                var eye = FontAwesomeIcon.Eye.ToIconString();
                var eyeSize = ImGui.CalcTextSize(eye);
                drawList.AddText(eyeMin + (new Vector2(buttonWidth) - eyeSize) / 2f, ImGui.GetColorU32(eyeHovered ? UiKit.Accent : UiKit.Muted), eye);
                if (piece.Count > 0)
                {
                    var puzzle = FontAwesomeIcon.PuzzlePiece.ToIconString();
                    drawList.AddText(new Vector2(eyeMin.X - 6f * S - ImGui.CalcTextSize(puzzle).X, pos.Y + 8f * S), ImGui.GetColorU32(UiKit.Accent), puzzle);
                }
            }

            if (offHovered)
            {
                ImGui.SetTooltip(Loc.T("Pieces.TakeOffSlot"));
            }
            else if (eyeHovered)
            {
                ImGui.SetTooltip(Loc.T("Pieces.HideWorn"));
            }
            else if (hovered)
            {
                var tip = SlotName(slot) + ": " + snap.ItemName;
                var mods = snap.Mods.Where(m => !m.IsBase).Select(m => "• " + m.Name).ToList();
                var bases = snap.Mods.Where(m => m.IsBase).Select(m => "• " + m.Name).ToList();
                if (mods.Count > 0)
                {
                    tip += "\n\n" + Loc.T("Pieces.PanelMods") + "\n" + string.Join("\n", mods);
                }

                if (bases.Count > 0)
                {
                    tip += "\n\n" + Loc.T("Pieces.PanelBaseMods") + "\n" + string.Join("\n", bases);
                }

                tip += "\n\n" + (saved != null ? Loc.T("Pieces.PanelSaved", saved.Name) : Loc.T("Pieces.PanelSaveHint"));
                ImGui.SetTooltip(tip);
            }

            if (clicked && eyeHovered)
            {
                Hide(slot, snap);
                return false;
            }

            if (clicked && offHovered)
            {
                service.TakeOffSlot(slot);
                service.Snapshot(true);
                service.Detect(Pieces, true);
                return false;
            }

            if (clicked && saved != null)
            {
                selected = saved.Id;
            }

            return clicked && saved == null;
        }

        return false;
    }

    private void Hide(byte slot, WardrobeService.SlotSnapshot snap)
    {
        Guid? pieceId = service.Worn.TryGetValue(slot, out var id) ? id : null;
        hiddenWorn[slot] = (snap, pieceId);
        service.ShowEmpty(slot);
        service.RedrawPlayer();
        service.Snapshot(true);
    }

    private void Unhide(byte slot)
    {
        if (!hiddenWorn.Remove(slot, out var hidden))
        {
            return;
        }

        service.RestoreSlot(slot);
        if (hidden.PieceId is { } id && Pieces.Find(p => p.Id == id) is { } piece)
        {
            service.Wear(piece, Array.Empty<WardrobeConflict>(), false, false);
        }
        else
        {
            service.RedrawPlayer();
        }

        if (hidden.Snap.ItemId != 0)
        {
            service.SetSlotItem(slot, hidden.Snap.ItemId, hidden.Snap.Stain1, hidden.Snap.Stain2);
        }

        service.Snapshot(true);
        service.Detect(Pieces, true);
        Motion.Flash("wt" + slot);
    }

    private bool HiddenTile(byte slot, WardrobeService.SlotSnapshot snap, Vector2 size)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##hiddenTile" + slot, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var rounding = 8f * S;
        var h = Motion.Towards("wt" + slot + "h", hovered);
        var pulse = 0.5f + (0.5f * MathF.Sin(Environment.TickCount64 / 400f));
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.04f + (0.04f * h) }), rounding);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.25f + (0.2f * pulse) }), rounding, ImDrawFlags.None, 1f);
        drawList.AddRectFilled(pos, new Vector2(pos.X + 3f * S, pos.Y + size.Y), ImGui.GetColorU32(UiKit.Accent with { W = 0.5f }), rounding, ImDrawFlags.RoundCornersLeft);

        var iconSize = size.Y - 14f * S;
        var iconPos = pos + new Vector2(10f * S, 7f * S);
        drawList.AddRectFilled(iconPos, iconPos + new Vector2(iconSize), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.4f)), 6f * S);
        if (plugin.GameIcon(snap.Icon) is { } icon)
        {
            drawList.AddImageRounded(icon, iconPos, iconPos + new Vector2(iconSize), Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.35f)), 6f * S);
        }

        var buttonWidth = ImGui.GetFrameHeight();
        var right = pos.X + size.X - 10f * S;
        var x = iconPos.X + iconSize + 10f * S;
        var y = pos.Y + 8f * S;
        UiKit.FitText(drawList, new Vector2(x, y), right - buttonWidth - 8f * S, ImGui.GetColorU32(UiKit.Muted), SlotName(slot).ToUpperInvariant() + "  ·  " + Loc.T("Outfit.Hidden"));
        UiKit.FitText(drawList, new Vector2(x, y + ImGui.GetTextLineHeight() + 2f * S), right - buttonWidth - 8f * S, ImGui.GetColorU32(UiKit.Muted), snap.ItemName);

        var eyeMin = new Vector2(right - buttonWidth, pos.Y + (size.Y - buttonWidth) / 2f);
        drawList.AddRectFilled(eyeMin, eyeMin + new Vector2(buttonWidth), ImGui.GetColorU32(UiKit.Accent with { W = 0.18f + (0.15f * h) }), 6f * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.EyeSlash.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            drawList.AddText(eyeMin + (new Vector2(buttonWidth) - glyphSize) / 2f, ImGui.GetColorU32(UiKit.Accent), glyph);
        }

        if (hovered)
        {
            ImGui.SetTooltip(Loc.T("Pieces.UnhideWorn"));
        }

        return clicked;
    }

    private void QuickSave(WardrobeService.SlotSnapshot snap)
    {
        if (snap.ItemId == 0 || FindSaved(snap) != null)
        {
            return;
        }

        var piece = new WardrobePiece
        {
            Name = snap.ItemName,
            Slot = snap.Slot,
            ItemId = snap.ItemId,
            Stain1 = snap.Stain1,
            Stain2 = snap.Stain2,
        };
        foreach (var mod in snap.Mods.Where(m => !m.IsBase))
        {
            if (service.CaptureCurrent(mod.Directory, mod.Name) is { } captured)
            {
                piece.Mods.Add(captured);
            }
        }

        plugin.Profiles.AssignDefaultBody(piece);
        Pieces.Add(piece);
        selected = piece.Id;
        plugin.SaveConfiguration();
        Motion.Flash("wt" + snap.Slot);
        Motion.Flash("pc" + piece.Id);
        SetStatus(Loc.T("Pieces.QuickSaved", piece.Name), false);
    }

    private void ToggleWear(WardrobePiece piece)
    {
        if (service.Worn.TryGetValue(piece.Slot, out var id) && id == piece.Id)
        {
            service.TakeOff(piece.Slot);
            service.Detect(Pieces, true);
            SetStatus(Loc.T("Pieces.TookOff", piece.Name), false);
            return;
        }

        if (!service.PenumbraAvailable && piece.Mods.Count > 0)
        {
            SetStatus(Loc.T("Pieces.NeedPenumbra"), true);
            return;
        }

        var found = service.FindConflicts(piece);
        if (found.Count > 0)
        {
            conflictPiece = piece;
            conflicts = found;
            ignoreFromNowOn = false;
            openConflict = true;
            return;
        }

        Wear(piece, Array.Empty<WardrobeConflict>(), false);
    }

    private void Wear(WardrobePiece piece, IReadOnlyCollection<WardrobeConflict> handle, bool raise)
    {
        var error = service.Wear(piece, handle, raise);
        service.Detect(Pieces, true);
        if (error == null && BodyMismatch(piece) && plugin.Profiles.ActiveBody is { } body)
        {
            SetStatus(Loc.T("BodyWarn.Worn", piece.Name, body.Name), true);
            return;
        }

        SetStatus(error ?? Loc.T("Pieces.Wearing", piece.Name), error != null);
        if (error == null)
        {
            Motion.Flash("pc" + piece.Id);
        }
    }

    private void DrawSelectionBar()
    {
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight() + 12f * S;
        ImGui.GetWindowDrawList().AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Warn with { W = 0.12f }), 8f * S);
        ImGui.SetCursorScreenPos(pos + new Vector2(10f * S, 6f * S));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiKit.Warn, Loc.T("Pieces.Selected", multi.Count));
        ImGui.SameLine(0, 14f * S);
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Magic))
        {
            StartDraftFromPieces(Pieces.Where(p => multi.Contains(p.Id)).ToList());
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Pieces.SelectionDesign"));
        }

        if (Config.BodyParts.Count > 0)
        {
            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Child))
            {
                ImGui.OpenPopup("##multiBody");
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Profiles.BodyMenu"));
            }
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.FolderOpen))
        {
            ImGui.OpenPopup("##multiCollection");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Collections.Menu"));
        }

        using (var colPopup = ImRaii.Popup("##multiCollection"))
        {
            if (colPopup)
            {
                var selection = Pieces.Where(p => multi.Contains(p.Id)).ToList();
                ImGui.TextDisabled(Loc.T("Pieces.Selected", selection.Count));
                ImGui.Separator();
                foreach (var col in Config.WardrobeCollections)
                {
                    var all = selection.All(p => col.Pieces.Contains(p.Id));
                    if (UiKit.MenuItem(FontAwesomeIcon.FolderOpen, col.Name + "##mc" + col.Id, selected: all))
                    {
                        foreach (var p in selection)
                        {
                            if (all)
                            {
                                col.Pieces.Remove(p.Id);
                            }
                            else
                            {
                                AddToCollection(col, p.Id);
                            }
                        }

                        plugin.SaveConfiguration();
                    }
                }

                if (Config.WardrobeCollections.Count > 0)
                {
                    ImGui.Separator();
                }

                if (UiKit.MenuItem(FontAwesomeIcon.FolderPlus, Loc.T("Collections.NewWith")))
                {
                    BeginCollectionName(null, null, true);
                }
            }
        }

        ImGui.SameLine();
        var openMod = ImGuiComponents.IconButton(FontAwesomeIcon.Link);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Pieces.LinkMod"));
        }

        if (openMod)
        {
            multiModSearch = string.Empty;
            multiModList = service.GetModList().OrderBy(m => m.Value, StringComparer.OrdinalIgnoreCase).ToList();
            multiModEnabled = service.EnabledMods();
            ImGui.OpenPopup("##multiMod");
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton("##multiTrash", FontAwesomeIcon.TrashAlt))
        {
            var selection = Pieces.Where(p => multi.Contains(p.Id)).ToList();
            foreach (var p in selection)
            {
                Delete(p);
            }

            lastTrashed = Config.WardrobeTrash.Take(selection.Count).ToList();
            SetStatus(Loc.T("Trash.MovedMany", selection.Count), false);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Trash.DeleteSelected"));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
        {
            multi.Clear();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Pieces.SelectionClear"));
        }

        DrawMultiBodyPopup();
        DrawMultiModPopup();
        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + height + 4f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private string multiModSearch = string.Empty;
    private List<KeyValuePair<string, string>> multiModList = new();
    private HashSet<string> multiModEnabled = new(StringComparer.OrdinalIgnoreCase);

    private void DrawMultiBodyPopup()
    {
        using var popup = ImRaii.Popup("##multiBody");
        if (!popup)
        {
            return;
        }

        var selection = Pieces.Where(p => multi.Contains(p.Id)).ToList();
        ImGui.TextDisabled(Loc.T("Pieces.Selected", selection.Count));
        ImGui.Separator();
        if (UiKit.MenuItem(FontAwesomeIcon.Users, Loc.T("Profiles.AllBodies"), selected: selection.All(p => p.Bodies.Count == 0)))
        {
            selection.ForEach(p => p.Bodies.Clear());
            plugin.SaveConfiguration();
            SetStatus(Loc.T("Pieces.MultiBodySet", selection.Count, Loc.T("Profiles.AllBodies")), false);
        }

        ImGui.Separator();
        foreach (var body in Config.BodyParts)
        {
            var all = selection.All(p => p.Bodies.Contains(body.Id));
            var some = !all && selection.Any(p => p.Bodies.Contains(body.Id));
            if (UiKit.MenuItem(some ? FontAwesomeIcon.MinusSquare : FontAwesomeIcon.Child, body.Name + "##" + body.Id, selected: all))
            {
                foreach (var piece in selection)
                {
                    if (all)
                    {
                        piece.Bodies.Remove(body.Id);
                    }
                    else if (!piece.Bodies.Contains(body.Id))
                    {
                        piece.Bodies.Add(body.Id);
                    }
                }

                plugin.SaveConfiguration();
                SetStatus(Loc.T(all ? "Pieces.MultiBodyRemoved" : "Pieces.MultiBodySet", selection.Count, body.Name), false);
            }
        }
    }

    private void DrawMultiModPopup()
    {
        ImGui.SetNextWindowSize(new Vector2(360f * S, 400f * S));
        using var popup = ImRaii.Popup("##multiMod");
        if (!popup)
        {
            return;
        }

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        var selection = Pieces.Where(p => multi.Contains(p.Id)).ToList();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##multiModSearch", Loc.T("Pieces.ModSearch"), ref multiModSearch, 100);
        UiKit.Hint(Loc.T("Pieces.MultiModHint", selection.Count));
        using var list = ImRaii.Child("##multiModList", new Vector2(-1, -1));
        foreach (var group in new[] { true, false })
        {
            foreach (var (directory, name) in multiModList)
            {
                if (multiModEnabled.Contains(directory) != group)
                {
                    continue;
                }

                if (multiModSearch.Length > 0 && !name.Contains(multiModSearch, StringComparison.OrdinalIgnoreCase) && !directory.Contains(multiModSearch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var linkedAll = selection.All(p => p.Mods.Any(m => string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase)));
                using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Good, group))
                {
                    if (!ImGui.Selectable(name + "##" + directory, linkedAll) || linkedAll)
                    {
                        continue;
                    }
                }

                var captured = service.CaptureCurrent(directory, name) ?? new WardrobeMod { Directory = directory, Name = name };
                var added = 0;
                foreach (var piece in selection)
                {
                    if (piece.Mods.Any(m => string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    piece.Mods.Add(new WardrobeMod
                    {
                        Directory = captured.Directory,
                        Name = captured.Name,
                        Priority = captured.Priority,
                        Settings = captured.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)),
                    });
                    added++;
                }

                plugin.SaveConfiguration();
                SetStatus(Loc.T("Pieces.MultiModAdded", name, added), false);
                ImGui.CloseCurrentPopup();
            }
        }
    }

    private void StartDraftFromPieces(List<WardrobePiece> pieces)
    {
        var next = new DesignDraft { Name = Loc.T("Pieces.DraftName") };
        foreach (var piece in pieces.Where(p => p.ItemId != 0).GroupBy(p => p.Slot).Select(g => g.First()))
        {
            next.Items.Add((new DesignBuilder.DesignItem(piece.Slot, piece.ItemId, piece.Stain1, piece.Stain2), SlotName(piece.Slot) + ": " + piece.Name, true));
        }

        foreach (var mod in pieces.SelectMany(p => p.Mods))
        {
            if (next.Mods.All(m => !string.Equals(m.Mod.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)))
            {
                next.Mods.Add((mod, false, true));
            }
        }

        draft = next;
        openDraft = true;
    }

    private void StartDraftFromWorn(IReadOnlyList<WardrobeService.SlotSnapshot> slots)
    {
        var next = new DesignDraft { Name = Loc.T("Pieces.DraftName") };
        foreach (var snap in slots.Where(x => x.ItemId != 0))
        {
            var saved = FindSaved(snap);
            var label = SlotName(snap.Slot) + ": " + (saved?.Name ?? snap.ItemName);
            next.Items.Add((new DesignBuilder.DesignItem(snap.Slot, snap.ItemId, snap.Stain1, snap.Stain2), label, snap.Slot is not 1 and not 2));
            var mods = saved != null && saved.Mods.Count > 0
                ? saved.Mods.Select(m => (m, false))
                : snap.Mods.Select(m => (service.CaptureCurrent(m.Directory, m.Name) ?? new WardrobeMod { Directory = m.Directory, Name = m.Name }, m.IsBase));
            foreach (var (mod, isBase) in mods)
            {
                if (next.Mods.All(m => !string.Equals(m.Mod.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)))
                {
                    next.Mods.Add((mod, isBase, true));
                }
            }
        }

        next.Mods = next.Mods.OrderBy(m => m.IsBase).ThenBy(m => m.Mod.Name, StringComparer.OrdinalIgnoreCase).ToList();
        draft = next;
        openDraft = true;
    }

    private void DrawDraftPopup()
    {
        if (openDraft)
        {
            openDraft = false;
            ImGui.OpenPopup("##designDraft");
        }

        ImGui.SetNextWindowSize(new Vector2(480f * S, 0f));
        using var popup = ImRaii.Popup("##designDraft");
        if (!popup || draft == null)
        {
            return;
        }

        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("Pieces.SaveAsDesign").ToUpperInvariant());
        }

        UiKit.Hint(Loc.T("Pieces.DraftHint"));
        ImGui.Spacing();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.InputTextWithHint("##draftName", Loc.T("Pieces.DraftNameHint"), ref draft.Name, 80);

        UiKit.Section(Loc.T("Pieces.DraftItems"));
        for (var i = 0; i < draft.Items.Count; i++)
        {
            var entry = draft.Items[i];
            var include = entry.Include;
            if (ImGui.Checkbox(UiKit.Ellipsize(entry.Label, 420f * S) + "##di" + i, ref include))
            {
                draft.Items[i] = entry with { Include = include };
            }
        }

        UiKit.Section(Loc.T("Pieces.DraftMods"));
        if (draft.Mods.Count == 0)
        {
            UiKit.Hint(Loc.T("Pieces.DraftNoMods"));
        }

        for (var i = 0; i < draft.Mods.Count; i++)
        {
            var entry = draft.Mods[i];
            var include = entry.Include;
            var label = UiKit.Ellipsize(entry.Mod.Name, 380f * S) + (entry.IsBase ? "  (" + Loc.T("Pieces.BaseMod") + ")" : string.Empty);
            if (ImGui.Checkbox(label + "##dm" + i, ref include))
            {
                draft.Mods[i] = entry with { Include = include };
            }

            if (ImGui.IsItemHovered())
            {
                var options = entry.Mod.Settings.Where(o => o.Value.Count > 0).Select(o => o.Key + ": " + string.Join(", ", o.Value));
                ImGui.SetTooltip(entry.Mod.Name + "\n" + string.Join("\n", options));
            }
        }

        ImGui.Spacing();
        if (draft.Error != null)
        {
            UiKit.Status(draft.Error, true);
        }

        var canSave = !string.IsNullOrWhiteSpace(draft.Name) && draft.Items.Any(i => i.Include);
        using (ImRaii.Disabled(!canSave))
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        {
            if (ImGui.Button(Loc.T("Pieces.DraftCreate"), new Vector2(-1, ImGui.GetFrameHeight() * 1.2f)))
            {
                var (id, error) = plugin.Designs.Create(draft.Name.Trim(), draft.Items.Where(i => i.Include).Select(i => i.Item).ToList(), draft.Mods.Where(m => m.Include).Select(m => m.Mod).ToList(), null);
                if (id != null)
                {
                    SetStatus(Loc.T("Pieces.DraftCreated", draft.Name.Trim()), false);
                    multi.Clear();
                    draft = null;
                    ImGui.CloseCurrentPopup();
                    return;
                }

                draft.Error = error ?? Loc.T("PreviewManager.Error.Generic");
            }
        }

        if (ImGui.Button(Loc.T("Common.Cancel"), new Vector2(-1, 0)))
        {
            draft = null;
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawConflictPopup()
    {
        if (openConflict)
        {
            openConflict = false;
            ImGui.OpenPopup("##pieceConflict");
        }

        ImGui.SetNextWindowSize(new Vector2(460f * S, 0f));
        using var popup = ImRaii.Popup("##pieceConflict");
        if (!popup || conflictPiece == null)
        {
            return;
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(UiKit.Warn, FontAwesomeIcon.ExclamationTriangle.ToIconString());
        }

        ImGui.SameLine();
        ImGui.TextColored(UiKit.Warn, Loc.T("Pieces.ConflictTitle"));
        ImGui.Spacing();
        using (ImRaii.TextWrapPos(0f))
        {
            foreach (var conflict in conflicts)
            {
                ImGui.Bullet();
                ImGui.TextWrapped(Loc.T("Pieces.ConflictLine", conflict.OtherName, conflict.Mod.Name, string.Join(", ", conflict.SharedItems), conflict.OtherPriority));
            }
        }

        ImGui.Spacing();
        var piece = conflictPiece;
        ImGui.Checkbox(Loc.T("Pieces.ConflictNeverAsk"), ref ignoreFromNowOn);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Pieces.ConflictNeverAskTooltip"));
        }
        ImGui.Spacing();
        if (ImGui.Button(Loc.T("Pieces.ConflictDisable"), new Vector2(-1, 0)))
        {
            Wear(piece, conflicts, false);
            ImGui.CloseCurrentPopup();
        }

        if (ImGui.Button(Loc.T("Pieces.ConflictPriority"), new Vector2(-1, 0)))
        {
            Wear(piece, conflicts, true);
            ImGui.CloseCurrentPopup();
        }

        if (ImGui.Button(Loc.T("Pieces.ConflictIgnore"), new Vector2(-1, 0)))
        {
            piece.IgnoreConflicts = ignoreFromNowOn;
            plugin.SaveConfiguration();
            Wear(piece, Array.Empty<WardrobeConflict>(), false);
            ImGui.CloseCurrentPopup();
        }

        if (ImGui.Button(Loc.T("Common.Cancel"), new Vector2(-1, 0)))
        {
            ImGui.CloseCurrentPopup();
        }

        UiKit.Hint(Loc.T("Pieces.ConflictHint"));
    }

    private void DrawDetails()
    {
        var piece = Pieces.Find(p => p.Id == selected);
        if (piece == null)
        {
            UiKit.Hint(Loc.T("Pieces.SelectHint"));
            ImGui.Spacing();
            UiKit.Hint(Loc.T("Pieces.SaveHint"));
            return;
        }

        var width = ImGui.GetContentRegionAvail().X;
        var imageSize = new Vector2(width, width * 0.75f);
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        if (ImGui.InvisibleButton("##pieceImage", imageSize))
        {
            zoomWindow.Open(piece.Id, piece.Name);
        }

        var hovered = ImGui.IsItemHovered();
        drawList.AddRectFilled(pos, pos + imageSize, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 8f * S);
        if (Texture(piece.Id) is { } texture)
        {
            var scale = MathF.Min(imageSize.X / texture.Width, imageSize.Y / texture.Height);
            var size = new Vector2(texture.Width * scale, texture.Height * scale);
            var at = pos + (imageSize - size) / 2f;
            drawList.AddImageRounded(texture.Handle, at, at + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
        }
        else
        {
            var hint = Loc.T("Wardrobe.AddImageHint");
            var hintSize = ImGui.CalcTextSize(hint);
            drawList.AddText(pos + (imageSize - hintSize) / 2f, ImGui.GetColorU32(UiKit.Muted), hint);
        }

        if (hovered)
        {
            drawList.AddRect(pos, pos + imageSize, ImGui.GetColorU32(UiKit.Accent), 8f * S, ImDrawFlags.None, 1.5f);
            ImGui.SetTooltip(Loc.T("Pieces.ImageTooltip"));
            previewCache.Remove(piece.Id);
        }

        ImGui.Spacing();
        ImGui.SetNextItemWidth(-1);
        var name = piece.Name;
        using (plugin.NavFont?.Push())
        {
            if (ImGui.InputTextWithHint("##pieceName", Loc.T("Pieces.NameHint"), ref name, 80))
            {
                piece.Name = name;
                plugin.SaveConfiguration();
            }
        }

        var worn = service.Worn.TryGetValue(piece.Slot, out var wornId) && wornId == piece.Id;
        using (ImRaii.PushColor(ImGuiCol.Button, (worn ? UiKit.Bad : UiKit.Accent) with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, (worn ? UiKit.Bad : UiKit.Accent) with { W = 0.9f }))
        {
            if (ImGui.Button((worn ? Loc.T("Pieces.TakeOff") : Loc.T("Pieces.TryOn")) + "##pieceWear", new Vector2(-1, ImGui.GetFrameHeight() * 1.3f)))
            {
                ToggleWear(piece);
            }
        }

        ImGui.Spacing();
        var actionWidth = UiKit.ActionWidth(5);
        if (UiKit.IconAction(FontAwesomeIcon.CameraRetro, photoPiece == piece.Id ? Loc.T("Pieces.PhotoRunning") : Loc.T("Pieces.PhotoTooltip"), actionWidth, !plugin.Screenshots.Pending, active: photoPiece == piece.Id))
        {
            TakePhoto(piece);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.FolderOpen, Loc.T("Collections.Menu"), actionWidth, active: Care.CollectionsOf(piece.Id).Any()))
        {
            ImGui.OpenPopup("##pieceCollections");
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.Magic, Loc.T("Pieces.NewOutfitWith"), actionWidth, piece.ItemId != 0 && StartOutfitWith != null))
        {
            StartOutfitWith?.Invoke(piece);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.Copy, Loc.T("Pieces.Duplicate"), actionWidth))
        {
            Duplicate(piece);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.TrashAlt, Loc.T("Trash.DeleteTooltip"), actionWidth, color: UiKit.Bad))
        {
            Delete(piece);
            return;
        }

        using (var popup = ImRaii.Popup("##pieceCollections"))
        {
            if (popup)
            {
                DrawCollectionItems(new[] { piece });
            }
        }

        var inCollections = Care.CollectionsOf(piece.Id).Select(c => c.Name).ToList();
        if (inCollections.Count > 0)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.TextColored(UiKit.Muted, FontAwesomeIcon.FolderOpen.ToIconString());
            }

            ImGui.SameLine();
            ImGui.TextDisabled(Ellipsize(string.Join(", ", inCollections), ImGui.GetContentRegionAvail().X));
        }

        DrawBodyChips(piece);
        DrawBodyWarning(piece);

        ImGui.Spacing();
        if (UiKit.Fold(Loc.T("Pieces.ItemHeader"), ref itemOpen))
        {
            DrawSlotCombo(piece);
            DrawItemPicker(piece);
            DrawStains(piece);
        }

        ImGui.Spacing();
        if (UiKit.Fold(Loc.T("Pieces.ModsHeader"), ref modsOpen, piece.Mods.Count))
        {
            DrawVariantControls(piece);
            DrawMods(piece);
        }
    }

    private bool itemOpen = true;
    private bool modsOpen = true;

    private void DrawBodyChips(WardrobePiece piece)
    {
        if (Config.BodyParts.Count == 0)
        {
            return;
        }

        ImGui.Spacing();
        ImGui.TextDisabled(Loc.T("Pieces.FitsBodies").ToUpperInvariant());
        var startX = ImGui.GetCursorPosX();
        if (UiKit.Chip(Loc.T("Profiles.AllBodies"), piece.Bodies.Count == 0, "pb-all" + piece.Id))
        {
            piece.Bodies.Clear();
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Pieces.FitsAllTooltip"));
        }

        foreach (var body in Config.BodyParts)
        {
            UiKit.ChipSameLine(body.Name, startX);
            if (UiKit.Chip(body.Name, piece.Bodies.Contains(body.Id), "pb" + body.Id + piece.Id, FontAwesomeIcon.Child))
            {
                if (!piece.Bodies.Remove(body.Id))
                {
                    piece.Bodies.Add(body.Id);
                }

                plugin.SaveConfiguration();
            }
        }
    }

    private void DrawSlotCombo(WardrobePiece piece)
    {
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##pieceSlot", SlotName(piece.Slot));
        if (!combo)
        {
            return;
        }

        foreach (var (slot, _) in WardrobeService.Slots)
        {
            if (ImGui.Selectable(SlotName(slot), slot == piece.Slot))
            {
                if (service.Worn.TryGetValue(piece.Slot, out var id) && id == piece.Id)
                {
                    service.TakeOff(piece.Slot);
                }

                piece.Slot = slot;
                piece.ItemId = 0;
                plugin.SaveConfiguration();
            }
        }
    }

    private void DrawItemPicker(WardrobePiece piece)
    {
        var current = piece.ItemId != 0 ? service.ItemName(piece.Slot, piece.ItemId) : Loc.T("Pieces.NoItemPick");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);
        using (var combo = ImRaii.Combo("##pieceItem", current, ImGuiComboFlags.HeightLarge))
        {
            if (combo)
            {
                if (ImGui.IsWindowAppearing())
                {
                    itemSearch = string.Empty;
                    ImGui.SetKeyboardFocusHere();
                    wornInSlot = service.GlamourerAvailable ? service.CurrentItem(piece.Slot) : null;
                }

                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##itemSearch", Loc.T("Pieces.ItemSearch"), ref itemSearch, 80);
                if (wornInSlot is { ItemId: not 0 } worn && itemSearch.Length == 0)
                {
                    ImGui.TextDisabled(Loc.T("Pieces.WearingNow").ToUpperInvariant());
                    using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Good))
                    {
                        if (ImGui.Selectable(service.ItemName(piece.Slot, worn.ItemId) + "##wornNow", piece.ItemId == worn.ItemId))
                        {
                            piece.ItemId = worn.ItemId;
                            piece.Stain1 = worn.Stain1;
                            piece.Stain2 = worn.Stain2;
                            if (piece.Name == Loc.T("Pieces.NewName"))
                            {
                                piece.Name = service.ItemName(piece.Slot, worn.ItemId);
                            }

                            plugin.SaveConfiguration();
                        }
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(Loc.T("Pieces.WearingNowTooltip"));
                    }

                    ImGui.Separator();
                }
                if (ImGui.Selectable(Loc.T("Pieces.NoItemPick"), piece.ItemId == 0))
                {
                    piece.ItemId = 0;
                    plugin.SaveConfiguration();
                }

                var shown = 0;
                foreach (var item in service.ItemsFor(piece.Slot))
                {
                    if (itemSearch.Length > 0 && !item.Name.Contains(itemSearch, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (++shown > 150)
                    {
                        ImGui.TextDisabled(Loc.T("Pieces.MoreItems"));
                        break;
                    }

                    if (ImGui.Selectable(item.Name + "##item" + item.Id, item.Id == piece.ItemId))
                    {
                        piece.ItemId = item.Id;
                        if (piece.Name == Loc.T("Pieces.NewName"))
                        {
                            piece.Name = item.Name;
                        }

                        plugin.SaveConfiguration();
                    }
                }
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!service.GlamourerAvailable))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.EyeDropper))
            {
                if (service.CurrentItem(piece.Slot) is { } now && now.ItemId != 0)
                {
                    piece.ItemId = now.ItemId;
                    piece.Stain1 = now.Stain1;
                    piece.Stain2 = now.Stain2;
                    if (piece.Name == Loc.T("Pieces.NewName"))
                    {
                        piece.Name = service.ItemName(piece.Slot, piece.ItemId);
                    }

                    plugin.SaveConfiguration();
                }
                else
                {
                    SetStatus(Loc.T("Pieces.NothingWorn"), true);
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Pieces.TakeCurrent"));
        }
    }

    private void DrawStains(WardrobePiece piece)
    {
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        StainCombo(piece, 1, piece.Stain1, half, v =>
        {
            piece.Stain1 = v;
            service.ApplyDyes(piece);
        });
        ImGui.SameLine();
        StainCombo(piece, 2, piece.Stain2, half, v =>
        {
            piece.Stain2 = v;
            service.ApplyDyes(piece);
        });
    }

    private void StainCombo(WardrobePiece piece, int channel, byte value, float width, Action<byte> set)
    {
        var id = "##stain" + channel;
        var stains = service.Stains();
        var current = stains.FirstOrDefault(s => s.Id == value);
        ImGui.SetNextItemWidth(width);
        using var combo = ImRaii.Combo(id, value == 0 ? Loc.T("Pieces.NoDye") : current.Name, ImGuiComboFlags.HeightLarge);
        if (!combo)
        {
            return;
        }

        if (ImGui.IsWindowAppearing())
        {
            wornInSlot = service.GlamourerAvailable ? service.CurrentItem(piece.Slot) : null;
            stainSearch = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##stainSearch", Loc.T("Pieces.DyeSearch"), ref stainSearch, 40);

        if (wornInSlot is { } worn)
        {
            var wornStain = channel == 1 ? worn.Stain1 : worn.Stain2;
            var match = stains.FirstOrDefault(s => s.Id == wornStain);
            ImGui.TextDisabled(Loc.T("Pieces.WearingNow").ToUpperInvariant());
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Good))
            {
                if (StainRow(match.Id, match.Id == 0 ? Loc.T("Pieces.NoDye") : match.Name, match.Color, id + "worn", value == wornStain))
                {
                    set(wornStain);
                    plugin.SaveConfiguration();
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Pieces.WornDyeTooltip"));
            }

            ImGui.Separator();
        }

        foreach (var stain in stains.Where(st => stainSearch.Length == 0 || (st.Id == 0 ? Loc.T("Pieces.NoDye") : st.Name).Contains(stainSearch, StringComparison.OrdinalIgnoreCase)))
        {
            if (StainRow(stain.Id, stain.Id == 0 ? Loc.T("Pieces.NoDye") : stain.Name, stain.Color, id + stain.Id, stain.Id == value))
            {
                set(stain.Id);
                plugin.SaveConfiguration();
            }
        }
    }

    private static bool StainRow(byte stainId, string name, uint rgb, string id, bool selectedRow)
    {
        if (stainId != 0)
        {
            var color = new Vector4(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
            var pos = ImGui.GetCursorScreenPos();
            var h = ImGui.GetTextLineHeight();
            ImGui.GetWindowDrawList().AddRectFilled(pos + new Vector2(0f, 2f * S), pos + new Vector2(h, h), ImGui.GetColorU32(color), 3f * S);
        }

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetTextLineHeight() + 6f * S);
        return ImGui.Selectable(name + id, selectedRow);
    }

    private List<(WardrobeMod Mod, int Count, string With)> ModSuggestions(WardrobePiece piece)
    {
        var result = new Dictionary<string, (WardrobeMod Mod, int Count, string With)>(StringComparer.OrdinalIgnoreCase);
        if (piece.Mods.Count == 0)
        {
            return new List<(WardrobeMod, int, string)>();
        }

        var mine = new HashSet<string>(piece.Mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
        foreach (var other in Pieces)
        {
            if (other.Id == piece.Id)
            {
                continue;
            }

            var shared = other.Mods.FirstOrDefault(m => mine.Contains(m.Directory));
            if (shared == null)
            {
                continue;
            }

            foreach (var mod in other.Mods)
            {
                if (mine.Contains(mod.Directory))
                {
                    continue;
                }

                result[mod.Directory] = result.TryGetValue(mod.Directory, out var entry)
                    ? (entry.Mod, entry.Count + 1, entry.With)
                    : (mod, 1, shared.Name);
            }
        }

        return result.Values.OrderByDescending(r => r.Count).ThenBy(r => r.Mod.Name, StringComparer.OrdinalIgnoreCase).Take(4).ToList();
    }

    private void DrawModSuggestions(WardrobePiece piece)
    {
        var suggestions = ModSuggestions(piece);
        if (suggestions.Count == 0)
        {
            return;
        }

        ImGui.Spacing();
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn))
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextUnformatted(FontAwesomeIcon.Lightbulb.ToIconString());
        }

        ImGui.SameLine();
        ImGui.TextWrapped(Loc.T("Pieces.SuggestHeader"));
        foreach (var (mod, count, with) in suggestions)
        {
            using var id = ImRaii.PushId("sugg" + mod.Directory);
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Plus))
            {
                piece.Mods.Add(new WardrobeMod
                {
                    Directory = mod.Directory,
                    Name = mod.Name,
                    Priority = mod.Priority,
                    Settings = mod.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)),
                });
                plugin.SaveConfiguration();
                SetStatus(Loc.T("Pieces.SuggestAdded", mod.Name), false);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Pieces.SuggestTooltip", mod.Name, with, count));
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Ellipsize(mod.Name, ImGui.GetContentRegionAvail().X - 50f * S));
            ImGui.SameLine();
            ImGui.TextDisabled("×" + count);
        }

        ImGui.Spacing();
    }

    private void DrawMods(WardrobePiece piece)
    {
        if (!service.PenumbraAvailable)
        {
            UiKit.Hint(Loc.T("Pieces.NeedPenumbra"));
            return;
        }

        WardrobeMod? remove = null;
        foreach (var mod in piece.Mods)
        {
            using var id = ImRaii.PushId(mod.Directory);
            var rowStart = ImGui.GetCursorPosX();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.PuzzlePiece.ToIconString());
            }

            ImGui.SameLine();
            var nameWidth = ImGui.GetContentRegionAvail().X - (ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X) * 2f;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Ellipsize(mod.Name, nameWidth));
            if (ImGui.IsItemHovered())
            {
                var options = mod.Settings.Where(o => o.Value.Count > 0).Select(o => o.Key + ": " + string.Join(", ", o.Value)).ToList();
                ImGui.SetTooltip(mod.Name + (options.Count > 0 ? "\n\n" + string.Join("\n", options) : string.Empty) + "\n\n" + Loc.T("Pieces.ModRowHint"));
            }

            if (ImGui.BeginPopupContextItem("##modRow"))
            {
                if (ImGui.MenuItem(Loc.T("Pieces.RecaptureMod")) && service.CaptureCurrent(mod.Directory, mod.Name) is { } fresh)
                {
                    mod.Settings = fresh.Settings;
                    mod.Priority = fresh.Priority;
                    plugin.SaveConfiguration();
                    SetStatus(Loc.T("Pieces.Recaptured", mod.Name), false);
                }

                ImGui.EndPopup();
            }

            ImGui.SameLine(rowStart + ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight() * 2f - ImGui.GetStyle().ItemSpacing.X - ImGui.GetCursorStartPos().X);
            var expanded = ModOptionsEditor.ToggleButton(service, mod, piece.Id.ToString());
            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                remove = mod;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Pieces.RemoveMod"));
            }

            if (expanded && ModOptionsEditor.Draw(service, mod))
            {
                plugin.SaveConfiguration();
                if (service.Worn.TryGetValue(piece.Slot, out var wornNow) && wornNow == piece.Id)
                {
                    service.Wear(piece, Array.Empty<WardrobeConflict>(), false, false);
                }
            }
        }

        if (remove != null)
        {
            piece.Mods.Remove(remove);
            plugin.SaveConfiguration();
        }

        DrawModSuggestions(piece);

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Link, Loc.T("Pieces.LinkMod"), null, null, null, new Vector2(-1, 0)))
        {
            modSearch = string.Empty;
            ImGui.OpenPopup("##linkMod");
        }

        ImGui.SetNextWindowSize(new Vector2(360f * S, 400f * S));
        using var popup = ImRaii.Popup("##linkMod");
        if (!popup)
        {
            return;
        }

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
            modListCache = service.GetModList().OrderBy(m => m.Value, StringComparer.OrdinalIgnoreCase).ToList();
            enabledCache = service.EnabledMods();
            var itemId = piece.ItemId != 0 ? piece.ItemId : service.GlamourerAvailable ? service.CurrentItem(piece.Slot)?.ItemId ?? 0 : 0;
            matchingItem = itemId != 0 ? service.ItemName(piece.Slot, itemId) : null;
            matchingCache = matchingItem != null ? service.ModsForItem(matchingItem, enabledCache) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##modSearch", Loc.T("Pieces.ModSearch"), ref modSearch, 100);
        UiKit.Hint(Loc.T("Pieces.LinkHint"));
        using var list = ImRaii.Child("##modList", new Vector2(-1, -1), false);
        var lastGroup = -1;
        for (var group = 0; group < 3; group++)
        {
            foreach (var (directory, modName) in modListCache)
            {
                var kind = matchingCache.Contains(directory) ? 0 : enabledCache.Contains(directory) ? 1 : 2;
                if (kind != group)
                {
                    continue;
                }

                if (modSearch.Length > 0 && !modName.Contains(modSearch, StringComparison.OrdinalIgnoreCase) && !directory.Contains(modSearch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (lastGroup != group)
                {
                    if (lastGroup >= 0)
                    {
                        ImGui.Spacing();
                    }

                    lastGroup = group;
                    ImGui.TextDisabled((group == 0 ? Loc.T("Pieces.ModsForItem", matchingItem ?? string.Empty) : group == 1 ? Loc.T("Pieces.ActiveMods") : Loc.T("Pieces.OtherMods")).ToUpperInvariant());
                }

                var linked = piece.Mods.Any(m => string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase));
                var pass = group == 0;
                using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Good, pass))
                {
                    if (ImGui.Selectable(modName + "##" + directory, linked) && !linked && service.CaptureCurrent(directory, modName) is { } mod)
                    {
                        piece.Mods.Add(mod);
                        Care.Linked(directory);
                        plugin.SaveConfiguration();
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
        }
    }

    private static string Ellipsize(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
        {
            return text;
        }

        var cut = text.Length;
        while (cut > 0 && ImGui.CalcTextSize(text[..cut] + "…").X > width)
        {
            cut--;
        }

        return text[..cut].TrimEnd() + "…";
    }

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

    private void DrawImage(ImDrawListPtr drawList, IDalamudTextureWrap texture, Vector2 min, Vector2 max, float rounding)
    {
        var box = max - min;
        if (Config.GlamourerCropImages)
        {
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

            drawList.AddImageRounded(texture.Handle, min, max, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersTop);
            return;
        }

        var scale = MathF.Min(box.X / texture.Width, box.Y / texture.Height);
        var size = new Vector2(texture.Width * scale, texture.Height * scale);
        var at = min + (box - size) / 2f;
        drawList.AddImage(texture.Handle, at, at + size);
    }

    private void SetStatus(string text, bool error)
    {
        status = text;
        statusError = error;
        statusAt = Environment.TickCount64;
    }

    public static string SlotName(byte slot) => Loc.T("Slot." + WardrobeService.Slots.FirstOrDefault(s => s.Slot == slot).Key);

    internal static FontAwesomeIcon SlotIcon(byte slot) => slot switch
    {
        3 => FontAwesomeIcon.HatCowboy,
        4 => FontAwesomeIcon.Tshirt,
        5 => FontAwesomeIcon.Mitten,
        7 => FontAwesomeIcon.Socks,
        8 => FontAwesomeIcon.ShoePrints,
        9 => FontAwesomeIcon.Gem,
        10 => FontAwesomeIcon.Gem,
        11 => FontAwesomeIcon.Ring,
        12 or 14 => FontAwesomeIcon.Ring,
        _ => FontAwesomeIcon.Khanda,
    };
}
