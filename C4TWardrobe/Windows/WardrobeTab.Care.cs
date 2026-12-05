using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows;

internal sealed partial class WardrobeTab
{
    private const string ScanKey = "scan";
    private const string CareKey = "care";
    private const string TrashKey = "trash";
    private const string DragPayload = "C4TWPiece";

    private Guid? draggedPiece;
    private Guid? collectionEdit;
    private string collectionName = string.Empty;
    private bool openCollectionName;
    private Guid? addAfterCreate;
    private bool addSelectionAfterCreate;
    private Guid? collectionToDelete;
    private bool openCollectionDelete;
    private bool openEmptyTrash;
    private List<TrashedPiece> lastTrashed = new();
    private long lastTrashedAt;
    private string? careStatus;

    internal Action? DesignsChanged { get; set; }

    private WardrobeCareService Care => plugin.WardrobeCare;

    private WardrobeCollection? ActiveCollection => drawer.StartsWith("col") && Guid.TryParse(drawer[3..], out var id) ? Config.WardrobeCollections.Find(c => c.Id == id) : null;

    private int CareCount => Care.Issues.Count + plugin.ModRepair.Problems.Select(p => p.File).Distinct().Count();

    private void DrawCollectionDrawers()
    {
        ImGui.Spacing();
        var start = ImGui.GetCursorPos();
        var open = UiKit.Fold(Loc.T("Collections.Header"), ref collectionsOpen);
        var after = ImGui.GetCursorPos();
        ImGui.SetCursorPos(new Vector2(ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight() * 0.8f, start.Y - 2f * S));
        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(3f, 1f) * S))
        {
            if (ImGuiComponents.IconButton("##newCollection", FontAwesomeIcon.Plus))
            {
                BeginCollectionName(null);
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Collections.New"));
        }

        ImGui.SetCursorPos(after);
        if (!open)
        {
            return;
        }

        if (Config.WardrobeCollections.Count == 0)
        {
            UiKit.Hint(Loc.T("Collections.EmptyHint"));
            return;
        }

        foreach (var collection in Config.WardrobeCollections.ToList())
        {
            var key = "col" + collection.Id;
            Entry(key, FontAwesomeIcon.FolderOpen, collection.Name, collection.Pieces.Count(id => Pieces.Any(p => p.Id == id)));
            if (draggedPiece is { } dragged && ImGui.BeginDragDropTarget())
            {
                ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.GetColorU32(UiKit.Accent), 6f * S, ImDrawFlags.None, 2f);
                if (!ImGui.AcceptDragDropPayload(DragPayload).IsNull)
                {
                    var ids = multi.Contains(dragged) ? multi.ToList() : new List<Guid> { dragged };
                    var added = ids.Count(id => AddToCollection(collection, id));
                    draggedPiece = null;
                    SetStatus(Loc.T("Collections.Added", added, collection.Name), false);
                }

                ImGui.EndDragDropTarget();
            }

            using (var ctx = ImRaii.ContextPopupItem("##colCtx" + collection.Id))
            {
                if (ctx)
                {
                    ImGui.TextDisabled(UiKit.Ellipsize(collection.Name, 220f * S));
                    ImGui.Separator();
                    if (UiKit.MenuItem(FontAwesomeIcon.Pen, Loc.T("Collections.Rename")))
                    {
                        BeginCollectionName(collection);
                    }

                    var index = Config.WardrobeCollections.IndexOf(collection);
                    if (UiKit.MenuItem(FontAwesomeIcon.ArrowUp, Loc.T("Collections.MoveUp"), index > 0))
                    {
                        Config.WardrobeCollections.RemoveAt(index);
                        Config.WardrobeCollections.Insert(index - 1, collection);
                        plugin.SaveConfiguration();
                    }

                    if (UiKit.MenuItem(FontAwesomeIcon.ArrowDown, Loc.T("Collections.MoveDown"), index < Config.WardrobeCollections.Count - 1))
                    {
                        Config.WardrobeCollections.RemoveAt(index);
                        Config.WardrobeCollections.Insert(index + 1, collection);
                        plugin.SaveConfiguration();
                    }

                    ImGui.Separator();
                    if (UiKit.MenuItem(FontAwesomeIcon.TrashAlt, Loc.T("Collections.Delete"), color: UiKit.Bad))
                    {
                        collectionToDelete = collection.Id;
                        openCollectionDelete = true;
                    }
                }
            }
        }
    }

    private void DrawToolDrawers()
    {
        var tools = new List<(string Key, FontAwesomeIcon Icon, string Tip, int Count, Vector4 Color)>();
        if (Config.WardrobeScanEnabled)
        {
            tools.Add((ScanKey, FontAwesomeIcon.Lightbulb, Loc.T("Scan.Title"), Care.ScanHits.Count, UiKit.Accent));
        }

        var issues = CareCount;
        tools.Add((CareKey, FontAwesomeIcon.Broom, Loc.T("Care.Title"), issues, issues > 0 ? UiKit.Warn : UiKit.Accent));
        tools.Add((TrashKey, FontAwesomeIcon.TrashRestore, Loc.T("Trash.Title"), Config.WardrobeTrash.Count + Config.DesignTrash.Count, UiKit.Accent));

        ImGui.Spacing();
        ImGui.Spacing();
        var bottom = ImGui.GetWindowHeight() - ImGui.GetStyle().WindowPadding.Y - ImGui.GetFrameHeight() * 1.15f;
        if (ImGui.GetCursorPosY() < bottom)
        {
            ImGui.SetCursorPosY(bottom);
        }

        var width = UiKit.ActionWidth(tools.Count);
        for (var i = 0; i < tools.Count; i++)
        {
            var (key, icon, tip, count, color) = tools[i];
            if (i > 0)
            {
                ImGui.SameLine();
            }

            var pos = ImGui.GetCursorScreenPos();
            if (UiKit.IconAction(icon, tip + (count > 0 ? " (" + count + ")" : string.Empty), width, color: color, active: drawer == key))
            {
                drawer = drawer == key ? AllKey : key;
            }

            if (count > 0)
            {
                var text = count > 99 ? "99+" : count.ToString();
                var size = ImGui.CalcTextSize(text);
                var at = new Vector2(pos.X + width - size.X - 6f * S, pos.Y - 4f * S);
                var drawList = ImGui.GetWindowDrawList();
                drawList.AddRectFilled(at - new Vector2(4f, 1f) * S, at + size + new Vector2(4f, 1f) * S, ImGui.GetColorU32(color with { W = 0.9f }), 8f * S);
                drawList.AddText(at, ImGui.GetColorU32(new Vector4(0.05f, 0.05f, 0.08f, 1f)), text);
            }
        }
    }

    private bool AddToCollection(WardrobeCollection collection, Guid piece)
    {
        if (collection.Pieces.Contains(piece) || Pieces.All(p => p.Id != piece))
        {
            return false;
        }

        collection.Pieces.Add(piece);
        plugin.SaveConfiguration();
        return true;
    }

    private void BeginCollectionName(WardrobeCollection? collection, Guid? addPiece = null, bool addSelection = false)
    {
        collectionEdit = collection?.Id;
        collectionName = collection?.Name ?? string.Empty;
        addAfterCreate = addPiece;
        addSelectionAfterCreate = addSelection;
        openCollectionName = true;
    }

    private void DrawCollectionPopups()
    {
        if (openCollectionName)
        {
            openCollectionName = false;
            ImGui.OpenPopup("##collectionName");
        }

        using (var popup = ImRaii.Popup("##collectionName"))
        {
            if (popup)
            {
                ImGui.TextDisabled((collectionEdit == null ? Loc.T("Collections.New") : Loc.T("Collections.Rename")).ToUpperInvariant());
                if (ImGui.IsWindowAppearing())
                {
                    ImGui.SetKeyboardFocusHere();
                }

                ImGui.SetNextItemWidth(260f * S);
                var enter = ImGui.InputTextWithHint("##colName", Loc.T("Collections.NameHint"), ref collectionName, 60, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
                var valid = !string.IsNullOrWhiteSpace(collectionName);
                using (ImRaii.Disabled(!valid))
                using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
                {
                    if ((ImGui.Button(Loc.T("Common.Save")) || enter) && valid)
                    {
                        var existing = collectionEdit is { } id ? Config.WardrobeCollections.Find(c => c.Id == id) : null;
                        if (existing != null)
                        {
                            existing.Name = collectionName.Trim();
                        }
                        else
                        {
                            existing = new WardrobeCollection { Name = collectionName.Trim() };
                            Config.WardrobeCollections.Add(existing);
                            if (addAfterCreate is { } piece)
                            {
                                AddToCollection(existing, piece);
                            }

                            if (addSelectionAfterCreate)
                            {
                                foreach (var selectedId in multi)
                                {
                                    AddToCollection(existing, selectedId);
                                }
                            }
                        }

                        plugin.SaveConfiguration();
                        ImGui.CloseCurrentPopup();
                    }
                }

                ImGui.SameLine();
                if (ImGui.Button(Loc.T("Common.Cancel")) || ImGui.IsKeyPressed(ImGuiKey.Escape))
                {
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        if (openCollectionDelete)
        {
            openCollectionDelete = false;
            ImGui.OpenPopup("##collectionDelete");
        }

        var target = collectionToDelete is { } deleteId ? Config.WardrobeCollections.Find(c => c.Id == deleteId) : null;
        if (UiKit.ConfirmPopup("##collectionDelete", Loc.T("Collections.DeleteConfirm", target?.Name ?? string.Empty), Loc.T("Collections.Delete")) && target != null)
        {
            Config.WardrobeCollections.Remove(target);
            if (drawer == "col" + target.Id)
            {
                drawer = AllKey;
            }

            collectionToDelete = null;
            plugin.SaveConfiguration();
        }

        if (openEmptyTrash)
        {
            openEmptyTrash = false;
            ImGui.OpenPopup("##emptyTrash");
        }

        if (UiKit.ConfirmPopup("##emptyTrash", Loc.T("Trash.EmptyConfirm"), Loc.T("Trash.Empty")))
        {
            foreach (var entry in Config.WardrobeTrash.ToList())
            {
                Care.Purge(entry);
            }

            foreach (var entry in Config.DesignTrash.ToList())
            {
                Care.PurgeDesign(entry);
            }

            lastTrashed.Clear();
        }
    }

    private void DrawCollectionMenu(IReadOnlyList<WardrobePiece> pieces)
    {
        if (!UiKit.BeginIconMenu(FontAwesomeIcon.FolderOpen, Loc.T("Collections.Menu")))
        {
            return;
        }

        DrawCollectionItems(pieces);
        ImGui.EndMenu();
    }

    private void DrawCollectionItems(IReadOnlyList<WardrobePiece> pieces)
    {
        foreach (var collection in Config.WardrobeCollections)
        {
            var all = pieces.All(p => collection.Pieces.Contains(p.Id));
            var some = !all && pieces.Any(p => collection.Pieces.Contains(p.Id));
            if (UiKit.MenuItem(some ? FontAwesomeIcon.MinusSquare : FontAwesomeIcon.FolderOpen, collection.Name + "##m" + collection.Id, selected: all))
            {
                foreach (var piece in pieces)
                {
                    if (all)
                    {
                        collection.Pieces.Remove(piece.Id);
                    }
                    else
                    {
                        AddToCollection(collection, piece.Id);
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
            BeginCollectionName(null, pieces.Count == 1 ? pieces[0].Id : null, pieces.Count > 1);
        }
    }

    private void DragSource(WardrobePiece piece)
    {
        if (!ImGui.BeginDragDropSource())
        {
            return;
        }

        draggedPiece = piece.Id;
        ImGui.SetDragDropPayload(DragPayload, ReadOnlySpan<byte>.Empty);
        var count = multi.Contains(piece.Id) ? multi.Count : 1;
        ImGui.TextUnformatted(count > 1 ? Loc.T("Collections.DragMany", count) : piece.Name);
        ImGui.TextDisabled(Loc.T("Collections.DragHint"));
        ImGui.EndDragDropSource();
    }

    private void ReorderTarget(WardrobePiece piece, Vector2 min, Vector2 max)
    {
        if (ActiveCollection is not { } collection || draggedPiece is not { } dragged || dragged == piece.Id || !ImGui.BeginDragDropTarget())
        {
            return;
        }

        var before = ImGui.GetMousePos().X < (min.X + max.X) / 2f;
        var x = before ? min.X - 5f * S : max.X + 5f * S;
        ImGui.GetWindowDrawList().AddLine(new Vector2(x, min.Y), new Vector2(x, max.Y), ImGui.GetColorU32(UiKit.Accent), 3f * S);
        if (!ImGui.AcceptDragDropPayload(DragPayload).IsNull)
        {
            collection.Pieces.Remove(dragged);
            var index = collection.Pieces.IndexOf(piece.Id);
            collection.Pieces.Insert(index < 0 ? collection.Pieces.Count : before ? index : index + 1, dragged);
            draggedPiece = null;
            plugin.SaveConfiguration();
        }

        ImGui.EndDragDropTarget();
    }

    private bool BodyMismatch(WardrobePiece piece) => plugin.Profiles.MultipleBodies && plugin.Profiles.ActiveBody != null && !plugin.Profiles.Fits(piece);

    private string BodyNames(WardrobePiece piece) => string.Join(", ", piece.Bodies.Select(id => plugin.Profiles.Body(id)?.Name).Where(n => n != null));

    private void DrawBodyWarning(WardrobePiece piece)
    {
        if (!BodyMismatch(piece) || plugin.Profiles.ActiveBody is not { } body)
        {
            return;
        }

        UiKit.Callout(FontAwesomeIcon.ExclamationTriangle, UiKit.Warn, Loc.T("BodyWarn.Details", body.Name, BodyNames(piece)));
        if (ImGui.SmallButton(Loc.T("BodyWarn.Allow", body.Name)))
        {
            piece.Bodies.Add(body.Id);
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();
    }

    private void Delete(WardrobePiece piece)
    {
        if (service.Worn.TryGetValue(piece.Slot, out var id) && id == piece.Id)
        {
            service.TakeOff(piece.Slot);
        }

        Care.Trash(piece);
        multi.Remove(piece.Id);
        if (selected == piece.Id)
        {
            selected = null;
        }

        lastTrashed = Config.WardrobeTrash.Take(1).ToList();
        lastTrashedAt = Environment.TickCount64;
        SetStatus(Loc.T("Trash.Moved", piece.Name), false);
    }

    private void DrawUndo()
    {
        if (lastTrashed.Count == 0 || Environment.TickCount64 - lastTrashedAt > 10000 || !lastTrashed.All(Config.WardrobeTrash.Contains))
        {
            return;
        }

        ImGui.SameLine(0, 10f * S);
        if (ImGui.SmallButton(Loc.T("Trash.Undo") + "##undoTrash"))
        {
            foreach (var entry in lastTrashed)
            {
                Care.Restore(entry);
                Motion.Flash("pc" + entry.Piece.Id);
            }

            selected = lastTrashed[0].Piece.Id;
            scrollToSelected = true;
            lastTrashed.Clear();
            status = null;
        }
    }

    private bool MatchesSearch(WardrobePiece piece, string search)
    {
        foreach (var term in search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool Has(string? text) => text != null && text.Contains(term, StringComparison.OrdinalIgnoreCase);
            var found = Has(piece.Name)
                || Has(service.ItemName(piece.Slot, piece.ItemId))
                || Has(SlotName(piece.Slot))
                || piece.Mods.Any(m => Has(m.Name) || Has(m.Directory))
                || piece.Tags.Any(Has)
                || piece.Bodies.Any(b => Has(plugin.Profiles.Body(b)?.Name))
                || Care.CollectionsOf(piece.Id).Any(c => Has(c.Name));
            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    private void PanelTitle(string title, string hint)
    {
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, title.ToUpperInvariant());
        }

        UiKit.Hint(hint);
        ImGui.Spacing();
    }

    private static void RowBackground(Vector2 start, float width, Vector4 color)
    {
        var end = new Vector2(start.X + width, ImGui.GetCursorScreenPos().Y);
        var drawList = ImGui.GetWindowDrawList();
        drawList.ChannelsSetCurrent(0);
        drawList.AddRectFilled(start, end, ImGui.GetColorU32(color with { W = 0.06f }), 8f * S);
        drawList.AddRect(start, end, ImGui.GetColorU32(color with { W = 0.25f }), 8f * S);
        drawList.ChannelsMerge();
    }

    private void DrawScanPanel()
    {
        PanelTitle(Loc.T("Scan.Title"), Loc.T("Scan.Hint"));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Sync, Care.Scanning ? Loc.T("Scan.Running") : Loc.T("Scan.Rescan")))
        {
            Care.Rescan();
        }

        UiKit.SameLineIfFits(ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.EyeSlash, Loc.T("Scan.IgnoreAll")));
        using (ImRaii.Disabled(Care.ScanHits.Count == 0))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.EyeSlash, Loc.T("Scan.IgnoreAll")))
            {
                Care.IgnoreScan(Care.ScanHits.Select(h => h.Directory));
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Scan.IgnoreAllTooltip"));
        }

        if (Config.WardrobeScanIgnored.Count > 0)
        {
            UiKit.SameLineIfFits(ImGui.CalcTextSize(Loc.T("Scan.ResetIgnored", Config.WardrobeScanIgnored.Count)).X + 20f * S);
            if (ImGui.SmallButton(Loc.T("Scan.ResetIgnored", Config.WardrobeScanIgnored.Count)))
            {
                Care.ResetIgnored();
            }
        }

        var enabled = Config.WardrobeScanEnabled;
        if (ImGui.Checkbox(Loc.T("Scan.Enabled"), ref enabled))
        {
            Config.WardrobeScanEnabled = enabled;
            plugin.SaveConfiguration();
            if (!enabled)
            {
                drawer = AllKey;
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Scan.EnabledTooltip"));
        }

        ImGui.Spacing();
        if (Care.ScanHits.Count == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.CheckCircle, Loc.T("Scan.EmptyTitle"), Care.Scanning ? Loc.T("Scan.Running") : Loc.T("Scan.EmptyText"), null, null);
            return;
        }

        var width = ImGui.GetContentRegionAvail().X;
        foreach (var hit in Care.ScanHits.ToList())
        {
            using var id = ImRaii.PushId("scan" + hit.Directory);
            var start = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().ChannelsSplit(2);
            ImGui.GetWindowDrawList().ChannelsSetCurrent(1);
            ImGui.Indent(8f * S);
            ImGui.Dummy(new Vector2(0f, 2f * S));
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.PuzzlePiece.ToIconString());
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Ellipsize(hit.Name, width - ImGui.GetFrameHeight() * 2f - 60f * S));
            ImGui.SameLine(width - ImGui.GetFrameHeight() - 4f * S);
            if (ImGuiComponents.IconButton(FontAwesomeIcon.EyeSlash))
            {
                Care.IgnoreScan(new[] { hit.Directory });
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Scan.Ignore"));
            }

            foreach (var (slot, itemId, item) in hit.Items.ToList())
            {
                var label = "+ " + SlotName(slot) + ": " + item;
                UiKit.SameLineIfFits(ImGui.CalcTextSize(label).X + 20f * S);
                if (ImGui.SmallButton(label + "##" + itemId))
                {
                    CreateFromScan(hit, slot, itemId, item);
                }
            }

            if (hit.Items.Count > 1)
            {
                UiKit.SameLineIfFits(ImGui.CalcTextSize(Loc.T("Scan.AddAll")).X + 20f * S);
                using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.5f }))
                {
                    if (ImGui.SmallButton(Loc.T("Scan.AddAll")))
                    {
                        foreach (var (slot, itemId, item) in hit.Items.ToList())
                        {
                            CreateFromScan(hit, slot, itemId, item);
                        }
                    }
                }
            }

            ImGui.Dummy(new Vector2(0f, 2f * S));
            ImGui.Unindent(8f * S);
            RowBackground(start, width, UiKit.Accent);
            ImGui.Spacing();
        }
    }

    private void CreateFromScan(ModScanHit hit, byte slot, uint itemId, string item)
    {
        var piece = new WardrobePiece
        {
            Name = hit.Items.Count > 1 ? item : hit.Name,
            Slot = slot,
            ItemId = itemId,
        };
        piece.Mods.Add(service.CaptureCurrent(hit.Directory, hit.Name) ?? new WardrobeMod { Directory = hit.Directory, Name = hit.Name });
        plugin.Profiles.AssignDefaultBody(piece);
        Pieces.Add(piece);
        hit.Items.RemoveAll(i => i.ItemId == itemId);
        if (hit.Items.Count == 0)
        {
            Care.Linked(hit.Directory);
        }

        selected = piece.Id;
        plugin.SaveConfiguration();
        Motion.Flash("pc" + piece.Id);
        SetStatus(Loc.T("Scan.Created", piece.Name), false);
    }

    private void DrawCarePanel()
    {
        PanelTitle(Loc.T("Care.Title"), Loc.T("Care.Hint"));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Search, Loc.T("Care.CheckConflicts")))
        {
            Care.Check(true);
            careStatus = Loc.T("Care.Checked");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Care.CheckConflictsTooltip"));
        }

        var fixable = Care.Issues.Where(Care.AutoFixable).ToList();
        var designProblems = plugin.ModRepair.Problems;
        UiKit.SameLineIfFits(ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Magic, Loc.T("Care.FixAll", fixable.Count)));
        using (ImRaii.Disabled(fixable.Count == 0 && designProblems.Count == 0))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Magic, Loc.T("Care.FixAll", fixable.Count + designProblems.Select(p => p.File).Distinct().Count())))
            {
                var count = fixable.Count(Care.Fix);
                if (designProblems.Count > 0)
                {
                    var (fixedCount, _, _) = plugin.ModRepair.Repair();
                    count += fixedCount;
                    DesignsChanged?.Invoke();
                }

                careStatus = Loc.T("Care.Fixed", count);
                Care.Check(false);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Care.FixAllTooltip"));
        }

        if (careStatus != null)
        {
            ImGui.TextColored(UiKit.Good, careStatus);
        }

        if (plugin.ModRepair.RestartPending)
        {
            UiKit.Hint(Loc.T("Repair.Restart"));
        }

        ImGui.Spacing();
        if (Care.Issues.Count == 0 && designProblems.Count == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.CheckCircle, Loc.T("Care.CleanTitle"), Care.ConflictsChecked ? Loc.T("Care.CleanText") : Loc.T("Care.CleanTextNoConflicts"), null, null);
            return;
        }

        var width = ImGui.GetContentRegionAvail().X;
        foreach (var group in Care.Issues.GroupBy(i => i.Kind).OrderBy(g => g.Key).ToList())
        {
            UiKit.Section(Loc.T("Care.Kind." + group.Key) + "  (" + group.Count() + ")");
            foreach (var issue in group.ToList())
            {
                DrawIssue(issue, width);
            }
        }

        if (designProblems.Count > 0)
        {
            UiKit.Section(Loc.T("Care.Designs"));
            var names = designProblems.Select(p => p.ModName).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
            ImGui.TextWrapped(Loc.T("Repair.Hint", designProblems.Select(p => p.File).Distinct().Count(), string.Join(", ", names)));
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Wrench, Loc.T("Repair.Button")))
            {
                var (fixedCount, removed, unresolved) = plugin.ModRepair.Repair();
                careStatus = Loc.T("Repair.Done", fixedCount, removed) + (unresolved.Count > 0 ? " " + Loc.T("Repair.Unresolved", string.Join(", ", unresolved)) : string.Empty);
                DesignsChanged?.Invoke();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Repair.Tooltip"));
            }
        }
    }

    private void DrawIssue(WardrobeIssue issue, float width)
    {
        var piece = issue.Piece is { } pieceId ? Pieces.Find(p => p.Id == pieceId) : null;
        var owner = issue.Kind == WardrobeIssueKind.BodyMissingMod ? issue.OtherName ?? string.Empty : piece?.Name ?? "?";
        var text = issue.Kind switch
        {
            WardrobeIssueKind.MissingMod or WardrobeIssueKind.BodyMissingMod => issue.FixDirectory != null
                ? Loc.T("Care.MissingRenamed", issue.ModName, issue.FixName ?? issue.FixDirectory)
                : Loc.T("Care.Missing", issue.ModName),
            WardrobeIssueKind.Duplicate => Loc.T("Care.DuplicateOf", issue.OtherName ?? string.Empty),
            WardrobeIssueKind.Conflict => Loc.T("Care.ConflictText", issue.ModName, issue.OtherName ?? string.Empty, issue.OtherPriority),
            _ => string.Empty,
        };
        var action = issue.Kind switch
        {
            WardrobeIssueKind.MissingMod or WardrobeIssueKind.BodyMissingMod => issue.FixDirectory != null ? Loc.T("Care.Relink") : Loc.T("Care.Unlink"),
            WardrobeIssueKind.Duplicate => Loc.T("Care.RemoveDuplicate"),
            WardrobeIssueKind.Conflict => Loc.T("Care.RaisePriority"),
            _ => string.Empty,
        };

        using var id = ImRaii.PushId(issue.GetHashCode());
        var start = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().ChannelsSplit(2);
        ImGui.GetWindowDrawList().ChannelsSetCurrent(1);
        ImGui.Indent(8f * S);
        ImGui.Dummy(new Vector2(0f, 2f * S));
        var buttonWidth = ImGui.CalcTextSize(action).X + ImGui.GetStyle().FramePadding.X * 2f;
        ImGui.AlignTextToFramePadding();
        if (piece != null)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent))
            {
                if (ImGui.Selectable(Ellipsize(owner, width - buttonWidth - 40f * S) + "##owner", false, ImGuiSelectableFlags.None, new Vector2(ImGui.CalcTextSize(Ellipsize(owner, width - buttonWidth - 40f * S)).X, 0f)))
                {
                    selected = piece.Id;
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Care.ShowPiece"));
            }
        }
        else
        {
            ImGui.TextColored(UiKit.Accent, Ellipsize(owner, width - buttonWidth - 40f * S));
        }

        ImGui.SameLine(width - buttonWidth - 4f * S);
        var clicked = issue.Kind == WardrobeIssueKind.MissingMod && issue.FixDirectory == null || issue.Kind == WardrobeIssueKind.Duplicate
            ? UiKit.DangerButton(FontAwesomeIcon.Times, action)
            : ImGui.Button(action);
        ImGui.TextWrapped(text);
        ImGui.Dummy(new Vector2(0f, 2f * S));
        ImGui.Unindent(8f * S);
        RowBackground(start, width, issue.Kind == WardrobeIssueKind.Conflict ? UiKit.Accent : UiKit.Warn);
        ImGui.Spacing();
        if (clicked && Care.Fix(issue))
        {
            careStatus = Loc.T("Care.Fixed", 1);
        }
    }

    private void DrawTrashPanel()
    {
        PanelTitle(Loc.T("Trash.Title"), Loc.T("Trash.Hint"));
        var total = Config.WardrobeTrash.Count + Config.DesignTrash.Count;
        using (ImRaii.Disabled(total == 0))
        {
            if (UiKit.DangerButton(FontAwesomeIcon.TrashAlt, Loc.T("Trash.Empty")))
            {
                openEmptyTrash = true;
            }
        }

        ImGui.Spacing();
        if (total == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.TrashRestore, Loc.T("Trash.EmptyTitle"), Loc.T("Trash.EmptyText"), null, null);
            return;
        }

        var width = ImGui.GetContentRegionAvail().X;
        if (Config.WardrobeTrash.Count > 0)
        {
            UiKit.Section(Loc.T("Trash.Pieces"));
            foreach (var entry in Config.WardrobeTrash.ToList())
            {
                var piece = entry.Piece;
                var sub = SlotName(piece.Slot) + (piece.ItemId != 0 ? " · " + service.ItemName(piece.Slot, piece.ItemId) : string.Empty);
                switch (TrashRow("p" + piece.Id, SlotIcon(piece.Slot), piece.Name, sub, entry.DeletedAt, width))
                {
                    case 1:
                        Care.Restore(entry);
                        selected = piece.Id;
                        SetStatus(Loc.T("Trash.Restored", piece.Name), false);
                        break;
                    case 2:
                        Care.Purge(entry);
                        break;
                }
            }
        }

        if (Config.DesignTrash.Count > 0)
        {
            UiKit.Section(Loc.T("Trash.Designs"));
            foreach (var entry in Config.DesignTrash.ToList())
            {
                var folder = entry.FullPath.Contains('/') ? entry.FullPath[..entry.FullPath.LastIndexOf('/')] : string.Empty;
                switch (TrashRow("d" + entry.Id, FontAwesomeIcon.Magic, entry.Name, folder, entry.DeletedAt, width))
                {
                    case 1:
                        if (Care.RestoreDesign(entry) != null)
                        {
                            DesignsChanged?.Invoke();
                            SetStatus(Loc.T("Trash.Restored", entry.Name), false);
                        }
                        else
                        {
                            SetStatus(Loc.T("Trash.RestoreFailed"), true);
                        }

                        break;
                    case 2:
                        Care.PurgeDesign(entry);
                        break;
                }
            }
        }
    }

    private int TrashRow(string id, FontAwesomeIcon icon, string name, string sub, DateTime deletedAt, float width)
    {
        using var scope = ImRaii.PushId(id);
        var start = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().ChannelsSplit(2);
        ImGui.GetWindowDrawList().ChannelsSetCurrent(1);
        ImGui.Indent(8f * S);
        ImGui.Dummy(new Vector2(0f, 2f * S));
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Muted, icon.ToIconString());
        }

        var restoreLabel = Loc.T("Trash.Restore");
        var buttons = ImGui.CalcTextSize(restoreLabel).X + ImGui.GetStyle().FramePadding.X * 2f + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X + 8f * S;
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Ellipsize(name, width - buttons - 50f * S));
        ImGui.SameLine(width - buttons);
        var result = 0;
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Good with { W = 0.45f }))
        {
            if (ImGui.Button(restoreLabel))
            {
                result = 1;
            }
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
        {
            result = 2;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Trash.Purge"));
        }

        var days = (int)(DateTime.Now - deletedAt).TotalDays;
        var info = (sub.Length > 0 ? sub + "  ·  " : string.Empty) + Loc.T("Trash.Age", days == 0 ? Loc.T("Stats.Today") : Loc.T("Stats.DaysAgo", days), WardrobeCareService.DaysLeft(deletedAt));
        ImGui.TextDisabled(Ellipsize(info, width - 20f * S));
        ImGui.Dummy(new Vector2(0f, 2f * S));
        ImGui.Unindent(8f * S);
        RowBackground(start, width, UiKit.Muted);
        ImGui.Spacing();
        return result;
    }
}
