using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using KitC4T.Services.ShoppingList;

namespace KitC4T.Windows.Pages;

internal sealed partial class ShoppingListPage
{
    private static readonly long[] TravelSurcharges = { 0, 2_000, 10_000, 50_000 };

    private bool showPlan;
    private ShoppingPlan? plan;
    private int planMode = -1;
    private readonly HashSet<string> planBought = new(StringComparer.OrdinalIgnoreCase);

    private int TravelMode => Math.Clamp(scopeConfig.ShoppingPlanTravelMode, 0, TravelSurcharges.Length - 1);

    private void ResetPlan()
    {
        showPlan = false;
        plan = null;
        planMode = -1;
        planBought.Clear();
    }

    private ShoppingPlan CurrentPlan(List<PricedShoppingListItem> items)
    {
        if (plan == null || planMode != TravelMode)
        {
            planMode = TravelMode;
            plan = ShoppingPlanner.Build(items, TravelSurcharges[planMode]);
        }

        return plan;
    }

    private void DrawPlanBar(List<PricedShoppingListItem> items)
    {
        if (!showPlan)
        {
            if (PillButton("##createPlan", FontAwesomeIcon.Route, Loc.T("ShoppingList.PlanButton"), true, pendingPriceTask == null))
            {
                showPlan = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("ShoppingList.PlanButtonTooltip"));
            }

            ImGui.Spacing();
            return;
        }

        if (PillButton("##planBack", FontAwesomeIcon.ArrowLeft, Loc.T("ShoppingList.PlanBack"), false, true))
        {
            showPlan = false;
        }

        var actionWidth = ImGui.GetFrameHeight() * 1.25f;
        ImGui.SameLine();
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        ImGui.SetCursorPosX(right - actionWidth);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + ((ImGui.GetTextLineHeight() + (16f * S)) - (ImGui.GetFrameHeight() * 1.15f)) / 2f);
        if (UiKit.IconAction(FontAwesomeIcon.Copy, Loc.T("ShoppingList.PlanCopy"), actionWidth))
        {
            ImGui.SetClipboardText(PlanText(CurrentPlan(items)));
            statusMessage = Loc.T("ShoppingList.PlanCopied");
            statusIsError = false;
        }

        ImGui.Spacing();
    }

    private void DrawPlan(List<PricedShoppingListItem> items)
    {
        DrawTravelPicker();
        var current = CurrentPlan(items);
        if (current.Stops.Count == 0)
        {
            UiKit.Hint(Loc.T("ShoppingList.PlanEmpty"));
            return;
        }

        var summary = Loc.T("ShoppingList.PlanSummary", current.Stops.Count, current.DataCenterCount, FormatGil(current.Total));
        ImGui.TextColored(UiKit.Glow, summary);
        if (current.WorldsSaved > 0)
        {
            ImGui.SameLine(0f, 12f * S);
            ImGui.TextColored(UiKit.Muted, Loc.T("ShoppingList.PlanSaved", current.WorldsSaved, "+" + FormatGil(Math.Max(0, current.Total - current.CheapestTotal))));
        }

        if (current.Missing.Count > 0)
        {
            ImGui.TextColored(UiKit.Warn, Loc.T("ShoppingList.PlanMissing", current.Missing.Count));
            if (ImGui.IsItemHovered())
            {
                using var tooltip = ImRaii.Tooltip();
                foreach (var item in current.Missing.Take(25))
                {
                    ImGui.TextUnformatted(item.Name);
                }

                if (current.Missing.Count > 25)
                {
                    ImGui.TextColored(UiKit.Muted, "...");
                }
            }
        }

        ImGui.Spacing();
        using var child = ImRaii.Child("##shoppingPlanScroll", new Vector2(0f, -1f), false);
        if (!child)
        {
            return;
        }

        string? lastDataCenter = null;
        for (var i = 0; i < current.Stops.Count; i++)
        {
            var stop = current.Stops[i];
            var dataCenter = stop.DataCenter ?? string.Empty;
            if (current.DataCenterCount > 1 && (i == 0 || !string.Equals(lastDataCenter, dataCenter, StringComparison.OrdinalIgnoreCase)))
            {
                DrawDataCenterDivider(dataCenter);
            }

            lastDataCenter = dataCenter;
            DrawStopCard(stop, i + 1);
        }
    }

    private void DrawTravelPicker()
    {
        var labels = new[]
        {
            Loc.T("ShoppingList.PlanTravelCheapest"),
            Loc.T("ShoppingList.PlanTravelLow"),
            Loc.T("ShoppingList.PlanTravelBalanced"),
            Loc.T("ShoppingList.PlanTravelFewest"),
        };

        var segmentedHeight = ImGui.GetTextLineHeight() + 14f * S;
        var rowY = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(rowY + MathF.Max(0f, (segmentedHeight - ImGui.GetTextLineHeight()) / 2f));
        ImGui.TextColored(UiKit.Muted, Loc.T("ShoppingList.PlanTravel"));
        ImGui.SameLine(0f, 10f * S);
        ImGui.SetCursorPosY(rowY);
        var picked = UiKit.Segmented("##planTravel", labels, TravelMode);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(TravelMode == 0
                ? Loc.T("ShoppingList.PlanTravelTooltipCheapest")
                : Loc.T("ShoppingList.PlanTravelTooltip", FormatGil(TravelSurcharges[TravelMode])));
        }

        if (picked >= 0 && picked != TravelMode)
        {
            scopeConfig.ShoppingPlanTravelMode = picked;
            saveConfig();
        }

        ImGui.Spacing();
    }

    private static void DrawDataCenterDivider(string dataCenter)
    {
        var label = Loc.T("ShoppingList.PlanDataCenter", dataCenter.Length > 0 ? dataCenter : "?").ToUpperInvariant();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var size = ImGui.CalcTextSize(label);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddText(start + new Vector2(2f * S, 0f), ImGui.GetColorU32(UiKit.Accent), label);
        var lineY = start.Y + (size.Y / 2f);
        drawList.AddLine(new Vector2(start.X + size.X + 12f * S, lineY), new Vector2(start.X + width, lineY), ImGui.GetColorU32(UiKit.Accent with { W = 0.25f }), 1f * S);
        ImGui.Dummy(new Vector2(width, size.Y + 4f * S));
    }

    private void DrawStopCard(ShoppingPlanStop stop, int number)
    {
        var boughtCount = stop.Lines.Count(l => planBought.Contains(BoughtKey(stop, l)));
        var finished = boughtCount == stop.Lines.Count;
        Card("##planStop" + stop.World, width =>
        {
            var start = ImGui.GetCursorScreenPos();
            var height = ImGui.GetTextLineHeightWithSpacing() * 2f;
            var radius = height / 2f;
            var drawList = ImGui.GetWindowDrawList();
            var circle = start + new Vector2(radius, radius);
            var color = finished ? UiKit.Good : UiKit.Accent;
            drawList.AddCircleFilled(circle, radius, ImGui.GetColorU32(color with { W = 0.15f }));
            if (finished)
            {
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var glyph = FontAwesomeIcon.Check.ToIconString();
                    drawList.AddText(circle - ImGui.CalcTextSize(glyph) / 2f, ImGui.GetColorU32(color), glyph);
                }
            }
            else
            {
                var text = number.ToString();
                drawList.AddText(circle - ImGui.CalcTextSize(text) / 2f, ImGui.GetColorU32(color), text);
            }

            var totalText = FormatGil(stop.Total);
            var totalWidth = ImGui.CalcTextSize(totalText).X;
            var textX = start.X + height + 10f * S;
            var nameWidth = MathF.Max(40f * S, width - height - 10f * S - totalWidth - 16f * S);
            var title = stop.DataCenter != null ? $"{stop.World} ({stop.DataCenter})" : stop.World;
            drawList.AddText(new Vector2(textX, start.Y + 1f * S), ImGui.GetColorU32(finished ? UiKit.Muted : UiKit.Glow), UiKit.Ellipsize(title, nameWidth));
            var sub = Loc.T("ShoppingList.PlanItems", stop.Lines.Count);
            if (boughtCount > 0)
            {
                sub += " · " + Loc.T("ShoppingList.PlanBought", boughtCount, stop.Lines.Count);
            }

            if (stop.IsHome)
            {
                sub += " · " + Loc.T("ShoppingList.PlanHome");
            }

            drawList.AddText(new Vector2(textX, start.Y + ImGui.GetTextLineHeightWithSpacing() + 1f * S), ImGui.GetColorU32(UiKit.Muted), UiKit.Ellipsize(sub, nameWidth));
            drawList.AddText(new Vector2(start.X + width - totalWidth, start.Y + (height - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(finished ? UiKit.Muted : UiKit.Glow), totalText);
            ImGui.Dummy(new Vector2(width, height));
            ImGui.Dummy(new Vector2(width, 2f * S));

            var iconSize = ImGui.GetFrameHeight();
            foreach (var line in stop.Lines)
            {
                DrawPlanLine(stop, line, width, iconSize);
            }
        }, finished ? UiKit.Good : UiKit.Accent);
    }

    private void DrawPlanLine(ShoppingPlanStop stop, ShoppingPlanLine line, float width, float iconSize)
    {
        var key = BoughtKey(stop, line);
        var bought = planBought.Contains(key);
        using var id = ImRaii.PushId(key);
        var rowStart = ImGui.GetCursorPosX();
        if (ImGui.Checkbox("##bought", ref bought))
        {
            if (bought)
            {
                planBought.Add(key);
            }
            else
            {
                planBought.Remove(key);
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("ShoppingList.PlanTickTooltip"));
        }

        ImGui.SameLine(0f, 8f * S);
        DrawItemIcon(line.Item.Icon, iconSize);
        ImGui.SameLine(0f, 8f * S);

        var textColor = bought ? UiKit.Muted : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var quantityText = line.Quantity.ToString("N0") + "x";
        var totalText = FormatGil(line.Total);
        var detail = string.Join(", ", line.Listings.Select(l => Loc.T("ShoppingList.TooltipLine", l.Quantity.ToString("N0"), FormatGil(l.PricePerUnit), string.Empty).TrimEnd(' ', '-')));
        var right = rowStart + width;
        var totalWidth = ImGui.CalcTextSize(totalText).X;
        var quantityWidth = ImGui.CalcTextSize(quantityText).X;
        var nameRoom = MathF.Max(40f * S, right - ImGui.GetCursorPosX() - totalWidth - quantityWidth - 24f * S);

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(bought ? UiKit.Muted : UiKit.Accent, quantityText);
        ImGui.SameLine(0f, 6f * S);
        var nameShown = UiKit.Ellipsize(line.Item.Name, nameRoom);
        ImGui.TextColored(textColor, nameShown);
        var nameHovered = ImGui.IsItemHovered();
        var detailRoom = right - ImGui.GetItemRectMax().X + ImGui.GetWindowPos().X - ImGui.GetScrollX() - totalWidth - 20f * S;
        if (detailRoom > 60f * S)
        {
            ImGui.SameLine(0f, 8f * S);
            ImGui.TextColored(UiKit.Muted, UiKit.Ellipsize(detail, detailRoom));
            nameHovered |= ImGui.IsItemHovered();
        }

        if (nameHovered)
        {
            using var tooltip = ImRaii.Tooltip();
            ImGui.TextColored(UiKit.Accent, line.Item.Name);
            ImGui.TextUnformatted(detail);
            ImGui.Separator();
            ImGui.TextUnformatted(Loc.T("ShoppingList.TooltipCost", FormatGil(line.Cost)));
            ImGui.TextUnformatted(Loc.T("ShoppingList.TooltipTax", FormatGil(line.Tax)));
            ImGui.TextColored(UiKit.Glow, Loc.T("ShoppingList.TooltipTotal", FormatGil(line.Total)));
        }

        ImGui.SameLine();
        ImGui.SetCursorPosX(right - totalWidth);
        ImGui.TextColored(bought ? UiKit.Muted : textColor, totalText);
    }

    private static string BoughtKey(ShoppingPlanStop stop, ShoppingPlanLine line)
    {
        return $"{stop.World}|{line.Item.ItemId}|{line.Item.Name}|{line.Item.Category}";
    }

    private static string PlanText(ShoppingPlan current)
    {
        var builder = new StringBuilder();
        builder.AppendLine(Loc.T("ShoppingList.PlanTextTitle", FormatGil(current.Total)));
        for (var i = 0; i < current.Stops.Count; i++)
        {
            var stop = current.Stops[i];
            builder.AppendLine();
            var title = stop.DataCenter != null ? $"{stop.World} ({stop.DataCenter})" : stop.World;
            builder.AppendLine($"{i + 1}. {title} - {FormatGil(stop.Total)}");
            foreach (var line in stop.Lines)
            {
                var detail = string.Join(", ", line.Listings.Select(l => $"{l.Quantity:N0}x {FormatGil(l.PricePerUnit)}"));
                builder.AppendLine($"   - {line.Quantity:N0}x {line.Item.Name} ({detail})");
            }
        }

        if (current.Missing.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine(Loc.T("ShoppingList.PlanMissing", current.Missing.Count));
            foreach (var item in current.Missing)
            {
                builder.AppendLine($"   - {item.Quantity:N0}x {item.Name}");
            }
        }

        return builder.ToString();
    }
}
