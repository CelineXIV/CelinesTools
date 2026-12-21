using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using KitC4T.Services.ShoppingList;

namespace KitC4T.Windows.Pages;

internal sealed partial class ShoppingListPage
{
    private static readonly Vector4 CardBg = new(1f, 1f, 1f, 0.035f);
    private static readonly Vector4 CardBorder = new(1f, 1f, 1f, 0.07f);

    private readonly ItemLookupService itemLookup;
    private readonly ShoppingListPricingService pricingService;
    private readonly FileDialogManager fileDialogManager;
    private readonly ITextureProvider textures;
    private readonly Configuration scopeConfig;
    private readonly Action saveConfig;

    private List<ShoppingListEntry> entries = new();
    private List<PricedShoppingListItem>? pricedItems;
    private string? loadedListName;
    private string? statusMessage;
    private bool statusIsError;
    private DateTime? lastUpdated;
    private MarketScope? pricedScope;
    private Task<List<PricedShoppingListItem>>? pendingPriceTask;
    private CancellationTokenSource? pendingCts;
    private string searchFilter = string.Empty;
    private bool onlyMissing;

    public ShoppingListPage(ItemLookupService itemLookup, ShoppingListPricingService pricingService, FileDialogManager fileDialogManager, ITextureProvider textures, Configuration config, Action saveConfig)
    {
        this.itemLookup = itemLookup;
        this.pricingService = pricingService;
        this.fileDialogManager = fileDialogManager;
        this.textures = textures;
        scopeConfig = config;
        this.saveConfig = saveConfig;
    }

    private static float S => UiKit.Scale;

    public void Draw()
    {
        itemLookup.EnsureBuildStarted();
        PollPendingPriceTask();

        UiKit.PageHeader(FontAwesomeIcon.ShoppingCart, Loc.T("Nav.ShoppingList"), Loc.T("ShoppingList.Subtitle"));

        if (statusMessage != null)
        {
            UiKit.Callout(statusIsError ? FontAwesomeIcon.ExclamationCircle : FontAwesomeIcon.CheckCircle, statusIsError ? UiKit.Bad : UiKit.Good, statusMessage);
        }

        if (entries.Count == 0)
        {
            DrawImportHero();
            return;
        }

        DrawListCard();
        DrawPriceBar();

        if (pricedItems == null)
        {
            DrawPreviewTable();
            return;
        }

        DrawSummaryTiles(pricedItems);
        DrawPlanBar(pricedItems);
        if (showPlan)
        {
            DrawPlan(pricedItems);
            return;
        }

        DrawResultsTable(pricedItems);
    }

    private void DrawImportHero()
    {
        ImGui.Spacing();
        Card("##shoppingHero", width =>
        {
            var center = ImGui.GetCursorScreenPos().X + width / 2f;
            ImGui.Dummy(new Vector2(width, 6f * S));
            var circleY = ImGui.GetCursorScreenPos().Y + 30f * S;
            var drawList = ImGui.GetWindowDrawList();
            drawList.AddCircleFilled(new Vector2(center, circleY), 30f * S, ImGui.GetColorU32(UiKit.Accent with { W = 0.12f }));
            drawList.AddCircle(new Vector2(center, circleY), 30f * S, ImGui.GetColorU32(UiKit.Accent with { W = 0.35f }), 0, 1.5f * S);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.ShoppingCart.ToIconString();
                var size = ImGui.CalcTextSize(glyph) * 1.6f;
                drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 1.6f, new Vector2(center, circleY) - size / 2f, ImGui.GetColorU32(UiKit.Accent), glyph);
            }

            ImGui.Dummy(new Vector2(width, 68f * S));
            CenteredText(Loc.T("ShoppingList.EmptyTitle"), width, UiKit.Glow);
            ImGui.Spacing();
            var textWidth = MathF.Min(440f * S, width - 20f * S);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - textWidth) / 2f));
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Muted))
            using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + textWidth))
            {
                ImGui.TextWrapped(Loc.T("ShoppingList.EmptyText"));
            }

            ImGui.Dummy(new Vector2(width, 8f * S));
            var fileLabel = Loc.T("ShoppingList.ImportButton");
            var pasteLabel = Loc.T("ShoppingList.PasteButton");
            var fileWidth = PillButtonWidth(FontAwesomeIcon.FileImport, fileLabel);
            var pasteWidth = PillButtonWidth(FontAwesomeIcon.Paste, pasteLabel);
            var gap = 10f * S;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - fileWidth - pasteWidth - gap) / 2f));
            if (PillButton("##heroFile", FontAwesomeIcon.FileImport, fileLabel, true, true))
            {
                OpenImportDialog();
            }

            ImGui.SameLine(0f, gap);
            if (PillButton("##heroPaste", FontAwesomeIcon.Paste, pasteLabel, false, true))
            {
                ImportFromClipboard();
            }

            ImGui.Dummy(new Vector2(width, 10f * S));
            var formats = new[] { Loc.T("ShoppingList.FormatMakePlace"), Loc.T("ShoppingList.FormatTeamcraftText"), Loc.T("ShoppingList.FormatTeamcraftLink") };
            var label = Loc.T("ShoppingList.Formats");
            var tagsWidth = ImGui.CalcTextSize(label).X;
            foreach (var format in formats)
            {
                tagsWidth += ImGui.CalcTextSize(format).X + 16f * S + 6f * S;
            }

            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - tagsWidth) / 2f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Muted, label);
            foreach (var format in formats)
            {
                ImGui.SameLine(0f, 6f * S);
                Tag(format, UiKit.Accent);
            }

            ImGui.Spacing();
            CenteredText(Loc.T("ShoppingList.PoweredBy"), width, UiKit.Muted with { W = UiKit.Muted.W * 0.8f });
            ImGui.Dummy(new Vector2(width, 4f * S));
        });
    }

    private void DrawListCard()
    {
        var itemCount = entries.Count;
        var pieces = entries.Sum(e => (long)e.Quantity);
        Card("##shoppingListCard", width =>
        {
            var start = ImGui.GetCursorScreenPos();
            var height = ImGui.GetTextLineHeightWithSpacing() * 2f;
            var radius = height / 2f;
            var drawList = ImGui.GetWindowDrawList();
            var circle = start + new Vector2(radius, radius);
            drawList.AddCircleFilled(circle, radius, ImGui.GetColorU32(UiKit.Accent with { W = 0.15f }));
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.ClipboardList.ToIconString();
                var size = ImGui.CalcTextSize(glyph);
                drawList.AddText(circle - size / 2f, ImGui.GetColorU32(UiKit.Accent), glyph);
            }

            var actionWidth = ImGui.GetFrameHeight() * 1.25f;
            var actionsWidth = actionWidth * 3f + ImGui.GetStyle().ItemSpacing.X * 2f;
            var textX = start.X + height + 10f * S;
            var textWidth = MathF.Max(40f * S, width - height - 10f * S - actionsWidth - 10f * S);
            drawList.AddText(new Vector2(textX, start.Y + 1f * S), ImGui.GetColorU32(UiKit.Glow), UiKit.Ellipsize(loadedListName ?? Loc.T("Nav.ShoppingList"), textWidth));
            drawList.AddText(new Vector2(textX, start.Y + ImGui.GetTextLineHeightWithSpacing() + 1f * S), ImGui.GetColorU32(UiKit.Muted), UiKit.Ellipsize(Loc.T("ShoppingList.ListSummary", itemCount, pieces.ToString("N0")), textWidth));

            var actionY = start.Y + (height - ImGui.GetFrameHeight() * 1.15f) / 2f;
            ImGui.SetCursorScreenPos(new Vector2(start.X + width - actionsWidth, actionY));
            if (UiKit.IconAction(FontAwesomeIcon.FileImport, Loc.T("ShoppingList.ReplaceFile"), actionWidth))
            {
                OpenImportDialog();
            }

            ImGui.SameLine();
            if (UiKit.IconAction(FontAwesomeIcon.Paste, Loc.T("ShoppingList.ReplacePaste"), actionWidth))
            {
                ImportFromClipboard();
            }

            ImGui.SameLine();
            if (UiKit.IconAction(FontAwesomeIcon.TrashAlt, Loc.T("ShoppingList.ClearButton"), actionWidth, true, UiKit.Bad))
            {
                LoadList(new List<ShoppingListEntry>(), null);
            }

            ImGui.SetCursorScreenPos(start);
            ImGui.Dummy(new Vector2(width, height));
        }, UiKit.Accent);
    }

    private void DrawPriceBar()
    {
        var scopeLabels = new[] { Loc.T("ShoppingList.ScopeWorld"), Loc.T("ShoppingList.ScopeDataCenter"), Loc.T("ShoppingList.ScopeRegion") };
        var fetchBusy = pendingPriceTask != null;
        var lookupReady = itemLookup.IsReady;
        var startX = ImGui.GetCursorPosX();
        var rowY = ImGui.GetCursorPosY();
        var pillHeight = ImGui.GetTextLineHeight() + 16f * S;
        var segmentedHeight = ImGui.GetTextLineHeight() + 14f * S;

        ImGui.SetCursorPosY(rowY + MathF.Max(0f, (pillHeight - segmentedHeight) / 2f));
        var picked = UiKit.Segmented("##shoppingScope", scopeLabels, (int)scopeConfig.ShoppingListScope);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ShoppingList.ScopeTooltip"));
        }

        if (picked >= 0 && picked != (int)scopeConfig.ShoppingListScope)
        {
            scopeConfig.ShoppingListScope = (MarketScope)picked;
            saveConfig();
        }

        var label = !lookupReady ? Loc.T("ShoppingList.LookupLoading")
            : fetchBusy ? Loc.T("ShoppingList.Fetching")
            : pricedItems != null ? Loc.T("ShoppingList.Refresh")
            : Loc.T("ShoppingList.FetchPrices");
        var icon = pricedItems != null ? FontAwesomeIcon.SyncAlt : FontAwesomeIcon.Coins;
        var buttonWidth = PillButtonWidth(icon, label);
        var right = startX + ImGui.GetContentRegionAvail().X;
        ImGui.SameLine();
        var minX = ImGui.GetCursorPosX() + 8f * S;
        ImGui.SetCursorPosY(rowY);
        ImGui.SetCursorPosX(MathF.Max(minX, right - buttonWidth));
        if (PillButton("##fetchPrices", icon, label, true, lookupReady && !fetchBusy, fetchBusy || !lookupReady))
        {
            var cts = new CancellationTokenSource();
            pendingCts = cts;
            pricedScope = scopeConfig.ShoppingListScope;
            pendingPriceTask = pricingService.PriceListAsync(entries, scopeConfig.ShoppingListScope, cts.Token);
        }

        if (pricedItems != null && pricedScope != null && pricedScope != scopeConfig.ShoppingListScope && !fetchBusy)
        {
            ImGui.TextColored(UiKit.Warn, Loc.T("ShoppingList.ScopeChanged"));
        }

        ImGui.Spacing();
    }

    private void DrawSummaryTiles(List<PricedShoppingListItem> items)
    {
        long total = 0;
        long tax = 0;
        var priced = 0;
        var partial = 0;
        foreach (var item in items)
        {
            if (item.Status == PriceStatus.Ok)
            {
                total += item.Total;
                tax += item.Tax;
                priced++;
                if (item.Partial)
                {
                    partial++;
                }
            }
        }

        var missing = items.Count - priced;
        var spacing = 8f * S;
        var avail = ImGui.GetContentRegionAvail().X - spacing * 2f;
        var totalWidth = MathF.Max(avail * 0.5f, ImGui.CalcTextSize(FormatGil(total)).X * 1.5f + 30f * S);
        var sideWidth = (avail - totalWidth) / 2f;
        Tile(totalWidth, Loc.T("ShoppingList.TileTotal"), FormatGil(total), UiKit.Accent, FontAwesomeIcon.Coins, tax > 0 ? Loc.T("ShoppingList.TaxNote", FormatGil(tax)) : null);
        ImGui.SameLine(0f, spacing);
        Tile(sideWidth, Loc.T("ShoppingList.TilePriced"), $"{priced} / {items.Count}", UiKit.Good, FontAwesomeIcon.CheckCircle);
        ImGui.SameLine(0f, spacing);
        Tile(sideWidth, Loc.T("ShoppingList.TileMissing"), missing.ToString(), missing > 0 || partial > 0 ? UiKit.Warn : UiKit.Muted, FontAwesomeIcon.ExclamationTriangle, partial > 0 ? Loc.T("ShoppingList.PartialNote", partial) : null);
        ImGui.Spacing();
    }

    private void DrawToolbar(int missingCount)
    {
        var startX = ImGui.GetCursorPosX();
        var right = startX + ImGui.GetContentRegionAvail().X;
        var segmentedHeight = ImGui.GetTextLineHeight() + 14f * S;
        var rowY = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(rowY + MathF.Max(0f, (segmentedHeight - ImGui.GetFrameHeight()) / 2f));
        ImGui.SetNextItemWidth(UiKit.FieldWidth(240f));
        ImGui.InputTextWithHint("##shoppingListSearch", Loc.T("ShoppingList.SearchHint"), ref searchFilter, 200);
        if (missingCount > 0)
        {
            ImGui.SameLine(0f, 10f * S);
            ImGui.SetCursorPosY(rowY);
            var labels = new[] { Loc.T("ShoppingList.FilterAll"), Loc.T("ShoppingList.FilterMissing", missingCount) };
            var picked = UiKit.Segmented("##shoppingFilter", labels, onlyMissing ? 1 : 0);
            if (picked >= 0)
            {
                onlyMissing = picked == 1;
            }
        }

        if (missingCount >= 0 && lastUpdated is { } time)
        {
            var text = Loc.T("ShoppingList.LastUpdated", time.ToString("t"));
            var width = ImGui.CalcTextSize(text).X;
            ImGui.SameLine();
            if (ImGui.GetCursorPosX() + width + 10f * S <= right)
            {
                ImGui.SetCursorPosX(right - width);
                ImGui.SetCursorPosY(rowY + MathF.Max(0f, (segmentedHeight - ImGui.GetTextLineHeight()) / 2f));
                ImGui.TextColored(UiKit.Muted, text);
            }
            else
            {
                ImGui.NewLine();
            }
        }
    }

    private static float ColumnWidth(float content)
    {
        return content + ImGui.GetStyle().CellPadding.X * 2f + 6f * S;
    }

    private void DrawPreviewTable()
    {
        DrawToolbar(-1);
        ImGui.Spacing();
        UiKit.Hint(Loc.T("ShoppingList.NotPricedYet"));
        var showCategory = entries.Select(e => e.Category).Distinct().Skip(1).Any();
        var categoryWidth = ImGui.CalcTextSize(Loc.T("ShoppingList.ColumnCategory")).X;
        var quantityWidth = ImGui.CalcTextSize(Loc.T("ShoppingList.ColumnQuantity")).X;
        foreach (var entry in entries)
        {
            categoryWidth = MathF.Max(categoryWidth, ImGui.CalcTextSize(entry.Category).X);
            quantityWidth = MathF.Max(quantityWidth, ImGui.CalcTextSize(entry.Quantity.ToString("N0")).X);
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings;
        using var table = ImRaii.Table("##shoppingPreviewV2", showCategory ? 3 : 2, flags, new Vector2(0f, -1f));
        if (!table)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnItem"), ImGuiTableColumnFlags.WidthStretch);
        if (showCategory)
        {
            ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnCategory"), ImGuiTableColumnFlags.WidthFixed, ColumnWidth(categoryWidth));
        }

        ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnQuantity"), ImGuiTableColumnFlags.WidthFixed, ColumnWidth(quantityWidth));
        ImGui.TableHeadersRow();

        foreach (var entry in entries)
        {
            if (searchFilter.Length > 0 && entry.Name.IndexOf(searchFilter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            ImGui.TableNextRow(ImGuiTableRowFlags.None, ImGui.GetFrameHeight() + 4f * S);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(UiKit.Ellipsize(entry.Name, ImGui.GetContentRegionAvail().X));
            if (showCategory)
            {
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Muted, entry.Category);
            }

            ImGui.TableNextColumn();
            RightText(entry.Quantity.ToString("N0"), null);
        }
    }

    private void DrawResultsTable(List<PricedShoppingListItem> items)
    {
        var missingCount = items.Count(IsProblem);
        if (missingCount == 0)
        {
            onlyMissing = false;
        }

        DrawToolbar(missingCount);
        ImGui.Spacing();

        var showCategory = items.Select(i => i.Category).Distinct().Skip(1).Any();
        var tagPad = 16f * S;
        var arrow = ImGui.GetFontSize();
        var categoryWidth = ImGui.CalcTextSize(Loc.T("ShoppingList.ColumnCategory")).X + arrow;
        var quantityWidth = ImGui.CalcTextSize(Loc.T("ShoppingList.ColumnQuantity")).X + arrow;
        var priceWidth = ImGui.CalcTextSize(Loc.T("ShoppingList.ColumnUnitPrice")).X + arrow;
        var worldWidth = ImGui.CalcTextSize(Loc.T("ShoppingList.ColumnWorld")).X + arrow;
        var totalWidth = ImGui.CalcTextSize(Loc.T("ShoppingList.ColumnTotal")).X + arrow;
        foreach (var item in items)
        {
            categoryWidth = MathF.Max(categoryWidth, ImGui.CalcTextSize(item.Category).X);
            quantityWidth = MathF.Max(quantityWidth, ImGui.CalcTextSize(QuantityLabel(item)).X);
            if (item.Status == PriceStatus.Ok)
            {
                priceWidth = MathF.Max(priceWidth, ImGui.CalcTextSize(FormatGil(item.UnitPrice)).X);
                worldWidth = MathF.Max(worldWidth, ImGui.CalcTextSize(WorldLabel(item)).X);
                totalWidth = MathF.Max(totalWidth, ImGui.CalcTextSize(FormatGil(item.Total)).X);
            }
            else
            {
                priceWidth = MathF.Max(priceWidth, ImGui.CalcTextSize(StatusLabel(item.Status).Text).X + tagPad);
            }
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Sortable | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings;
        using var table = ImRaii.Table("##shoppingResultsV2", showCategory ? 6 : 5, flags, new Vector2(0f, -1f));
        if (!table)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnItem"), ImGuiTableColumnFlags.WidthStretch, 0f, 0);
        if (showCategory)
        {
            ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnCategory"), ImGuiTableColumnFlags.WidthFixed, ColumnWidth(categoryWidth), 1);
        }

        ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnQuantity"), ImGuiTableColumnFlags.WidthFixed, ColumnWidth(quantityWidth), 2);
        ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnUnitPrice"), ImGuiTableColumnFlags.WidthFixed, ColumnWidth(priceWidth), 3);
        ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnWorld"), ImGuiTableColumnFlags.WidthFixed, ColumnWidth(worldWidth), 4);
        ImGui.TableSetupColumn(Loc.T("ShoppingList.ColumnTotal"), ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending, ColumnWidth(totalWidth), 5);
        ImGui.TableHeadersRow();

        var sortSpecs = ImGui.TableGetSortSpecs();
        if (!sortSpecs.IsNull && sortSpecs.SpecsCount > 0 && sortSpecs.SpecsDirty)
        {
            SortItems(items, sortSpecs.Specs[0]);
            sortSpecs.SpecsDirty = false;
        }

        var iconSize = ImGui.GetFrameHeight();
        var shown = 0;
        foreach (var item in items)
        {
            if (onlyMissing && !IsProblem(item))
            {
                continue;
            }

            if (searchFilter.Length > 0 && item.Name.IndexOf(searchFilter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            shown++;
            ImGui.TableNextRow(ImGuiTableRowFlags.None, iconSize + 4f * S);
            ImGui.TableNextColumn();
            DrawItemIcon(item.Icon, iconSize);
            ImGui.SameLine(0f, 8f * S);
            ImGui.AlignTextToFramePadding();
            var nameRoom = ImGui.GetContentRegionAvail().X;
            var nameShown = UiKit.Ellipsize(item.Name, nameRoom);
            ImGui.TextUnformatted(nameShown);
            if (nameShown != item.Name && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(item.Name);
            }

            if (showCategory)
            {
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Muted, item.Category);
            }

            ImGui.TableNextColumn();
            RightText(QuantityLabel(item), item.Partial ? UiKit.Warn : null);
            PurchaseTooltip(item);

            ImGui.TableNextColumn();
            if (item.Status == PriceStatus.Ok)
            {
                RightText(FormatGil(item.UnitPrice), null);
                PurchaseTooltip(item);
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(item.WorldName == null ? UiKit.Accent : UiKit.Muted, WorldLabel(item));
                PurchaseTooltip(item);
                ImGui.TableNextColumn();
                RightText(FormatGil(item.Total), item.Partial ? UiKit.Warn : UiKit.Glow);
                PurchaseTooltip(item);
                continue;
            }

            var status = StatusLabel(item.Status);
            Tag(status.Text, status.Color);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Muted, "-");
            ImGui.TableNextColumn();
            RightText("-", UiKit.Muted);
        }

        if (shown == 0)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(UiKit.Muted, Loc.T("ShoppingList.NoMatches"));
        }
    }

    private void DrawItemIcon(ushort icon, float size)
    {
        if (icon != 0 && textures.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrDefault() is { } wrap)
        {
            ImGui.Image(wrap.Handle, new Vector2(size, size));
            return;
        }

        var pos = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(pos, pos + new Vector2(size, size), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)), 4f * S);
        ImGui.Dummy(new Vector2(size, size));
    }

    private void OpenImportDialog()
    {
        fileDialogManager.OpenFileDialog(
            Loc.T("ShoppingList.ImportButton"),
            "Shopping List{.txt}",
            (success, path) =>
            {
                if (!success)
                {
                    return;
                }

                try
                {
                    ImportEntries(ShoppingListParser.Parse(File.ReadAllText(path)), Path.GetFileName(path));
                }
                catch (Exception ex)
                {
                    statusMessage = ex.Message;
                    statusIsError = true;
                }
            });
    }

    private void ImportFromClipboard()
    {
        try
        {
            var text = ImGui.GetClipboardText();
            if (string.IsNullOrWhiteSpace(text))
            {
                statusMessage = Loc.T("ShoppingList.Error.ClipboardEmpty");
                statusIsError = true;
                return;
            }

            ImportEntries(ShoppingListParser.Parse(text), Loc.T("ShoppingList.ClipboardSourceLabel"));
        }
        catch (Exception ex)
        {
            statusMessage = ex.Message;
            statusIsError = true;
        }
    }

    private void ImportEntries(List<ShoppingListEntry> imported, string sourceLabel)
    {
        if (imported.Count == 0)
        {
            statusMessage = Loc.T("ShoppingList.Error.NoItems");
            statusIsError = true;
            return;
        }

        var fromLink = false;
        var resolved = new List<ShoppingListEntry>(imported.Count);
        foreach (var entry in imported)
        {
            if (entry.ItemId is not uint id)
            {
                resolved.Add(entry);
                continue;
            }

            fromLink = true;
            var name = itemLookup.FindById(id)?.Name.ExtractText();
            resolved.Add(new ShoppingListEntry { Category = entry.Category, Name = string.IsNullOrEmpty(name) ? entry.Name : name, ItemId = id, Quantity = entry.Quantity });
        }

        LoadList(resolved, fromLink ? Loc.T("ShoppingList.TeamcraftLinkLabel") : sourceLabel);
    }

    private void LoadList(List<ShoppingListEntry> list, string? name)
    {
        CancelPendingFetch();
        entries = list;
        loadedListName = name;
        pricedItems = null;
        pricedScope = null;
        lastUpdated = null;
        statusMessage = null;
        searchFilter = string.Empty;
        onlyMissing = false;
        ResetPlan();
    }

    private void CancelPendingFetch()
    {
        var task = pendingPriceTask;
        var cts = pendingCts;
        pendingPriceTask = null;
        pendingCts = null;
        if (cts == null)
        {
            return;
        }

        cts.Cancel();
        if (task == null)
        {
            cts.Dispose();
            return;
        }

        task.ContinueWith(t =>
        {
            _ = t.Exception;
            cts.Dispose();
        }, TaskScheduler.Default);
    }

    private void PollPendingPriceTask()
    {
        if (pendingPriceTask is not { IsCompleted: true })
        {
            return;
        }

        var task = pendingPriceTask;
        pendingPriceTask = null;
        pendingCts?.Dispose();
        pendingCts = null;

        if (task.IsFaulted)
        {
            statusMessage = task.Exception?.GetBaseException().Message;
            statusIsError = true;
            return;
        }

        if (task.IsCanceled)
        {
            statusMessage = Loc.T("ShoppingList.Error.TimedOut");
            statusIsError = true;
            return;
        }

        var result = task.Result;
        result.Sort((a, b) => b.Total.CompareTo(a.Total));
        pricedItems = result;
        lastUpdated = DateTime.Now;
        plan = null;
        statusMessage = null;
    }

    private static void SortItems(List<PricedShoppingListItem> items, ImGuiTableColumnSortSpecs spec)
    {
        Comparison<PricedShoppingListItem> comparison = spec.ColumnUserID switch
        {
            0 => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            1 => (a, b) => string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase),
            2 => (a, b) => a.Quantity.CompareTo(b.Quantity),
            3 => (a, b) => a.UnitPrice.CompareTo(b.UnitPrice),
            4 => (a, b) => string.Compare(a.WorldName, b.WorldName, StringComparison.OrdinalIgnoreCase),
            5 => (a, b) => a.Total.CompareTo(b.Total),
            _ => (_, _) => 0,
        };

        items.Sort(comparison);
        if (spec.SortDirection == ImGuiSortDirection.Descending)
        {
            items.Reverse();
        }
    }

    private static void Card(string id, Action<float> content, Vector4? accent = null)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var pad = 12f * S;
        var inset = accent != null ? 4f * S : 0f;
        var drawList = ImGui.GetWindowDrawList();
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(start + new Vector2(pad + inset, pad));
        using (ImRaii.PushId(id))
        {
            ImGui.BeginGroup();
            content(width - pad * 2f - inset);
            ImGui.EndGroup();
        }

        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y + pad);
        drawList.ChannelsSetCurrent(0);
        var rounding = 10f * S;
        drawList.AddRectFilled(start, end, ImGui.GetColorU32(CardBg), rounding);
        drawList.AddRect(start, end, ImGui.GetColorU32(CardBorder), rounding);
        if (accent is { } color)
        {
            drawList.AddRectFilled(start, new Vector2(start.X + 4f * S, end.Y), ImGui.GetColorU32(color), rounding, ImDrawFlags.RoundCornersLeft);
        }

        drawList.ChannelsMerge();
        ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y + 10f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private static string WorldLabel(PricedShoppingListItem item)
    {
        if (item.WorldName == null)
        {
            var worlds = item.Purchases.Select(p => p.WorldName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            return worlds > 1 ? Loc.T("ShoppingList.Worlds", worlds) : "-";
        }

        return item.DataCenterName != null ? $"{item.WorldName} ({item.DataCenterName})" : item.WorldName;
    }

    private static string QuantityLabel(PricedShoppingListItem item)
    {
        return item.Partial ? $"{item.BoughtQuantity:N0} / {item.Quantity:N0}" : item.Quantity.ToString("N0");
    }

    private static bool IsProblem(PricedShoppingListItem item)
    {
        return item.Status != PriceStatus.Ok || item.Partial;
    }

    private static void PurchaseTooltip(PricedShoppingListItem item)
    {
        if (item.Purchases.Count == 0 || !ImGui.IsItemHovered())
        {
            return;
        }

        using var tooltip = ImRaii.Tooltip();
        ImGui.TextColored(UiKit.Accent, item.Name);
        ImGui.TextColored(UiKit.Muted, Loc.T("ShoppingList.TooltipTitle"));
        ImGui.Separator();
        foreach (var purchase in item.Purchases.Take(15))
        {
            var world = purchase.DataCenterName != null ? $"{purchase.WorldName} ({purchase.DataCenterName})" : purchase.WorldName;
            ImGui.TextUnformatted(Loc.T("ShoppingList.TooltipLine", purchase.Quantity.ToString("N0"), FormatGil(purchase.PricePerUnit), world));
        }

        if (item.Purchases.Count > 15)
        {
            ImGui.TextColored(UiKit.Muted, Loc.T("ShoppingList.TooltipMore", item.Purchases.Count - 15));
        }

        ImGui.Separator();
        ImGui.TextUnformatted(Loc.T("ShoppingList.TooltipCost", FormatGil(item.Cost)));
        ImGui.TextUnformatted(Loc.T("ShoppingList.TooltipTax", FormatGil(item.Tax)));
        ImGui.TextColored(UiKit.Glow, Loc.T("ShoppingList.TooltipTotal", FormatGil(item.Total)));
        if (item.Partial)
        {
            ImGui.TextColored(UiKit.Warn, Loc.T("ShoppingList.TooltipPartial", item.BoughtQuantity.ToString("N0"), item.Quantity.ToString("N0")));
        }
        else if (item.BoughtQuantity > item.Quantity)
        {
            ImGui.TextColored(UiKit.Muted, Loc.T("ShoppingList.TooltipExtra", (item.BoughtQuantity - item.Quantity).ToString("N0")));
        }
    }

    private static (string Text, Vector4 Color) StatusLabel(PriceStatus status)
    {
        return status switch
        {
            PriceStatus.NotFound => (Loc.T("ShoppingList.StatusNotFound"), UiKit.Bad),
            PriceStatus.NotTradable => (Loc.T("ShoppingList.StatusNotTradable"), UiKit.Muted),
            PriceStatus.NoListings => (Loc.T("ShoppingList.StatusNoListings"), UiKit.Warn),
            PriceStatus.Error => (Loc.T("ShoppingList.StatusError"), UiKit.Bad),
            _ => ("-", UiKit.Muted),
        };
    }

    private static void Tile(float width, string label, string value, Vector4 color, FontAwesomeIcon icon, string? note = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var lineHeight = ImGui.GetTextLineHeight();
        var valueScale = 1.6f;
        var valueSize = ImGui.GetFontSize() * valueScale;
        var height = 9f * S + lineHeight + 2f * S + valueSize + 9f * S;
        ImGui.Dummy(new Vector2(width, height));
        var drawList = ImGui.GetWindowDrawList();
        var rounding = 10f * S;
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(color with { W = 0.07f }), rounding);
        drawList.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(color with { W = 0.25f }), rounding);
        var x = pos.X + 12f * S;
        var y = pos.Y + 9f * S;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.85f, new Vector2(x, y + 1f * S), ImGui.GetColorU32(color), icon.ToIconString());
        }

        drawList.AddText(new Vector2(x + ImGui.GetFontSize() + 4f * S, y), ImGui.GetColorU32(UiKit.Muted), UiKit.Ellipsize(label.ToUpperInvariant(), width - 40f * S));
        y += lineHeight + 2f * S;
        var available = width - 24f * S;
        if (ImGui.CalcTextSize(value).X * valueScale > available)
        {
            valueScale = MathF.Max(1f, available / MathF.Max(1f, ImGui.CalcTextSize(value).X));
        }

        var valueBaseY = y + (valueSize - ImGui.GetFontSize() * valueScale) / 2f;
        drawList.AddText(ImGui.GetFont(), ImGui.GetFontSize() * valueScale, new Vector2(x, valueBaseY), ImGui.GetColorU32(color == UiKit.Muted ? UiKit.Muted : UiKit.Glow), value);
        if (note != null)
        {
            var noteX = x + ImGui.CalcTextSize(value).X * valueScale + 10f * S;
            var room = pos.X + width - 12f * S - noteX;
            if (room > 30f * S)
            {
                drawList.AddText(new Vector2(noteX, y + valueSize - lineHeight - 2f * S), ImGui.GetColorU32(UiKit.Muted), UiKit.Ellipsize(note, room));
            }
        }
    }

    private static float PillButtonWidth(FontAwesomeIcon icon, string label)
    {
        float glyphWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            glyphWidth = ImGui.CalcTextSize(icon.ToIconString()).X;
        }

        return glyphWidth + 8f * S + ImGui.CalcTextSize(label).X + 36f * S;
    }

    private static bool PillButton(string id, FontAwesomeIcon icon, string label, bool primary, bool enabled, bool busy = false)
    {
        var size = new Vector2(PillButtonWidth(icon, label), ImGui.GetTextLineHeight() + 16f * S);
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size) && enabled;
        var hovered = enabled && ImGui.IsItemHovered();
        var active = enabled && ImGui.IsItemActive();
        var drawList = ImGui.GetWindowDrawList();
        var accent = UiKit.Accent;
        var fill = primary
            ? accent with { W = !enabled ? 0.3f : active ? 1f : hovered ? 0.9f : 0.72f }
            : accent with { W = !enabled ? 0.05f : active ? 0.3f : hovered ? 0.2f : 0.1f };
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(fill), size.Y / 2f);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(accent with { W = primary ? 0.9f : 0.45f }), size.Y / 2f);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var textColor = primary ? new Vector4(1f, 1f, 1f, enabled || busy ? 1f : 0.6f) : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var x = pos.X + 18f * S;
        var midY = pos.Y + size.Y / 2f;
        float glyphWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            glyphWidth = glyphSize.X;
            if (busy)
            {
                var center = new Vector2(x + glyphSize.X / 2f, midY);
                var start = Environment.TickCount64 % 100000 / 1000f * 6f;
                drawList.PathClear();
                drawList.PathArcTo(center, glyphSize.Y * 0.4f, start, start + MathF.PI * 1.4f, 20);
                drawList.PathStroke(ImGui.GetColorU32(textColor), ImDrawFlags.None, 2f * S);
            }
            else
            {
                drawList.AddText(new Vector2(x, midY - glyphSize.Y / 2f), ImGui.GetColorU32(textColor), glyph);
            }
        }

        drawList.AddText(new Vector2(x + glyphWidth + 8f * S, midY - ImGui.GetTextLineHeight() / 2f), ImGui.GetColorU32(textColor), label);
        return clicked;
    }

    private static void Tag(string text, Vector4 color)
    {
        var size = ImGui.CalcTextSize(text);
        var pad = new Vector2(8f, 2f) * S;
        var frame = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var top = pos + new Vector2(0f, (frame - size.Y - pad.Y * 2f) / 2f);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(top, top + size + pad * 2f, ImGui.GetColorU32(color with { W = 0.14f }), (size.Y + pad.Y * 2f) / 2f);
        drawList.AddText(top + pad, ImGui.GetColorU32(color), text);
        ImGui.Dummy(new Vector2(size.X + pad.X * 2f, frame));
    }

    private static void RightText(string text, Vector4? color)
    {
        ImGui.AlignTextToFramePadding();
        var width = ImGui.CalcTextSize(text).X;
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > width)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - width);
        }

        if (color is { } c)
        {
            ImGui.TextColored(c, text);
        }
        else
        {
            ImGui.TextUnformatted(text);
        }
    }

    private static void CenteredText(string text, float width, Vector4 color)
    {
        var size = ImGui.CalcTextSize(text);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - size.X) / 2f));
        ImGui.TextColored(color, text);
    }

    private static string FormatGil(long value)
    {
        return value.ToString("N0") + " Gil";
    }
}
