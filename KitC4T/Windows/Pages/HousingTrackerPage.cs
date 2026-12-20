using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using KitC4T.Services.HousingTracker;

namespace KitC4T.Windows.Pages;

internal sealed class HousingTrackerPage
{
    private static readonly TimeSpan EntryLength = TimeSpan.FromDays(5);
    private static readonly TimeSpan ResultsLength = TimeSpan.FromDays(4);

    private static readonly Vector4 EntryColor = new(0.35f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 ResultsColor = new(0.45f, 0.7f, 1f, 1f);
    private static readonly Vector4 NeutralColor = new(0.6f, 0.62f, 0.7f, 1f);
    private static readonly Vector4 CardBg = new(1f, 1f, 1f, 0.035f);
    private static readonly Vector4 CardBorder = new(1f, 1f, 1f, 0.08f);

    private readonly Plugin plugin;
    private readonly HousingTrackerService service;

    private HousingTrackerResult? result;
    private Task<HousingTrackerResult?>? pendingTask;
    private CancellationTokenSource? pendingCts;
    private string? statusMessage;
    private bool statusIsError;
    private DateTime? lastUpdated;
    private bool autoLoaded;
    private string? copiedKey;
    private long copiedAt;

    private string? savedSignature;
    private string presetName = string.Empty;

    public HousingTrackerPage(Plugin plugin, HousingTrackerService service)
    {
        this.plugin = plugin;
        this.service = service;
    }

    private static float S => UiKit.Scale;

    private HousingFilterPreset F => plugin.Configuration.HousingFilter;

    private List<string> districts => F.Districts;

    private List<HouseSize> sizes => F.Sizes;

    private bool ownerFc
    {
        get => F.Fc;
        set => F.Fc = value;
    }

    private bool ownerPrivate
    {
        get => F.Private;
        set => F.Private = value;
    }

    private int cycleFilter
    {
        get => F.Cycle;
        set => F.Cycle = value;
    }

    public void Draw()
    {
        PollPendingTask();
        if (!autoLoaded && pendingTask == null && plugin.IsLoggedIn)
        {
            autoLoaded = true;
            StartFetch();
        }

        DrawHeader();

        if (statusMessage != null)
        {
            UiKit.Callout(statusIsError ? FontAwesomeIcon.ExclamationCircle : FontAwesomeIcon.CheckCircle, statusIsError ? UiKit.Bad : UiKit.Good, statusMessage);
        }

        DrawEntries();
        DrawFavorites();

        if (result == null)
        {
            UiKit.Hint(pendingTask != null ? Loc.T("HousingTracker.Fetching") : Loc.T("HousingTracker.NoDataYet"));
            return;
        }

        if (result.Plots.Count == 0)
        {
            UiKit.Callout(FontAwesomeIcon.Home, NeutralColor, Loc.T("HousingTracker.NoPlotsOpen"));
            return;
        }

        var filtered = Filter(result.Plots);
        DrawFilters(result.Plots);
        DrawResultBar(filtered.Count, result.Plots.Count);

        if (filtered.Count == 0)
        {
            ImGui.Spacing();
            UiKit.Hint(Loc.T("HousingTracker.NothingMatches"));
        }
        else if (plugin.Configuration.HousingListView)
        {
            DrawList(filtered);
        }
        else
        {
            DrawGrid(filtered);
        }

        ImGui.Spacing();
        ImGui.Spacing();
        ImGui.TextColored(UiKit.Muted with { W = UiKit.Muted.W * 0.8f }, Loc.T("HousingTracker.Source"));
        PersistFilters();
    }

    private void DrawHeader()
    {
        LotteryPhase? current = null;
        DateTimeOffset? phaseEnd = null;
        if (result != null)
        {
            current = result.Plots.Any(p => p.LottoPhase == LotteryPhase.EntryOpen)
                ? LotteryPhase.EntryOpen
                : result.Plots.Any(p => p.LottoPhase == LotteryPhase.Results) ? LotteryPhase.Results : null;
            var ends = result.Plots.Where(p => p.LottoPhaseUntil != null && (current == null || p.LottoPhase == current)).Select(p => p.LottoPhaseUntil!.Value).ToList();
            if (ends.Count > 0)
            {
                phaseEnd = ends.Max();
                if (current == LotteryPhase.EntryOpen)
                {
                    plugin.Lottery.FillPhaseEnds(phaseEnd.Value);
                }
                else if (current == LotteryPhase.Results)
                {
                    plugin.Lottery.FillPhaseEnds(phaseEnd.Value - ResultsLength);
                }
            }
        }

        var entry = current == LotteryPhase.EntryOpen;
        var color = current == null ? NeutralColor : entry ? EntryColor : ResultsColor;

        Card("header", color, (origin, width) =>
        {
            var drawList = ImGui.GetWindowDrawList();
            var buttonSize = ImGui.GetFrameHeight() * 1.15f;
            var buttonsWidth = buttonSize * 2f + 6f * S;
            float countdownWidth = 0f;
            float countdownHeight = 0f;
            var now = DateTimeOffset.Now;
            var countdownLabel = entry ? Loc.T("HousingTracker.UntilEntryEnds") : Loc.T("HousingTracker.UntilResultsEnds");
            var rightBlock = 0f;
            if (phaseEnd != null)
            {
                (countdownWidth, countdownHeight) = MeasureCountdown(phaseEnd.Value - now);
                rightBlock = MathF.Max(countdownWidth, ImGui.CalcTextSize(countdownLabel).X);
            }

            var textRight = origin.X + width - buttonsWidth - 20f * S - (rightBlock > 0 ? rightBlock + 20f * S : 0f);
            var title = current == null ? Loc.T("Nav.HousingTracker") : entry ? Loc.T("HousingTracker.Phase.EntryOpen") : Loc.T("HousingTracker.Phase.Results");
            float titleHeight;
            using (plugin.NavFont?.Push())
            {
                titleHeight = ImGui.GetTextLineHeight();
                var dot = 4f * S;
                var center = origin + new Vector2(dot * 2f, titleHeight / 2f);
                if (current != null)
                {
                    var pulse = 0.18f + 0.12f * MathF.Sin(Environment.TickCount64 / 450f);
                    drawList.AddCircleFilled(center, dot * 2.2f, ImGui.GetColorU32(color with { W = pulse }));
                    drawList.AddCircleFilled(center, dot, ImGui.GetColorU32(color));
                    ImGui.SetCursorScreenPos(origin + new Vector2(dot * 4f + 8f * S, 0f));
                }

                ImGui.TextColored(current == null ? UiKit.Glow : color, title);
            }

            if (current != null && ImGui.IsItemHovered())
            {
                using (ImRaii.Tooltip())
                using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 24f))
                {
                    ImGui.TextUnformatted(entry ? Loc.T("HousingTracker.PhaseEntryText") : Loc.T("HousingTracker.PhaseResultsText"));
                }
            }

            var parts = new List<string>();
            if (result != null)
            {
                parts.Add(result.WorldName);
                parts.AddRange(new[] { result.DataCenterName, result.RegionName }.Where(v => !string.IsNullOrEmpty(v)).Select(v => v!));
            }
            else
            {
                parts.Add(pendingTask != null ? Loc.T("HousingTracker.Fetching") : Loc.T("HousingTracker.NoDataYet"));
            }

            ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + titleHeight + 2f * S));
            ImGui.TextColored(UiKit.Muted, UiKit.Ellipsize(string.Join("  ·  ", parts), MathF.Max(60f * S, textRight - origin.X)));
            var textBottom = ImGui.GetItemRectMax().Y;

            var blockHeight = MathF.Max(textBottom - origin.Y, countdownHeight + ImGui.GetTextLineHeight());
            if (phaseEnd != null)
            {
                var right = origin.X + width - buttonsWidth - 20f * S;
                var top = origin.Y + (blockHeight - countdownHeight - ImGui.GetTextLineHeight()) / 2f;
                DrawCountdown(drawList, new Vector2(right - countdownWidth, top), phaseEnd.Value - now, ImGui.GetColorU32(ImGuiCol.Text));
                var labelSize = ImGui.CalcTextSize(countdownLabel);
                drawList.AddText(new Vector2(right - labelSize.X, top + countdownHeight), ImGui.GetColorU32(UiKit.Muted), countdownLabel);
                if (ImGui.IsMouseHoveringRect(new Vector2(right - MathF.Max(countdownWidth, labelSize.X), top), new Vector2(right, top + countdownHeight + labelSize.Y)))
                {
                    var second = phaseEnd.Value + (entry ? ResultsLength : EntryLength);
                    using (ImRaii.Tooltip())
                    {
                        ImGui.TextUnformatted(phaseEnd.Value.LocalDateTime.ToString("dddd, dd.MM. HH:mm", Loc.Culture));
                        ImGui.TextColored(UiKit.Muted, (entry ? Loc.T("HousingTracker.UntilResultsEndAfter") : Loc.T("HousingTracker.UntilNextEntryEnds")) + ": " + FormatSpan(second - now));
                    }
                }
            }

            var buttonY = origin.Y + (blockHeight - buttonSize) / 2f;
            ImGui.SetCursorScreenPos(new Vector2(origin.X + width - buttonsWidth, buttonY));
            var busy = pendingTask != null;
            var refreshTip = busy
                ? Loc.T("HousingTracker.Fetching")
                : lastUpdated is { } updated ? Loc.T("HousingTracker.FetchButton") + "  (" + Loc.T("HousingTracker.UpdatedAgo", Ago(DateTime.Now - updated)) + ")" : Loc.T("HousingTracker.FetchButton");
            if (UiKit.IconAction(busy ? FontAwesomeIcon.Spinner : FontAwesomeIcon.SyncAlt, refreshTip, buttonSize, !busy))
            {
                StartFetch();
            }

            ImGui.SameLine(0f, 6f * S);
            if (UiKit.IconAction(FontAwesomeIcon.Cog, Loc.T("HousingTracker.Settings"), buttonSize))
            {
                ImGui.OpenPopup("##housingSettings");
            }

            DrawSettingsPopup();

            var barY = origin.Y + blockHeight + 10f * S;
            if (phaseEnd != null)
            {
                var length = entry ? EntryLength : ResultsLength;
                var progress = Math.Clamp((float)(1.0 - (phaseEnd.Value - now).TotalSeconds / length.TotalSeconds), 0f, 1f);
                var barHeight = 4f * S;
                drawList.AddRectFilled(new Vector2(origin.X, barY), new Vector2(origin.X + width, barY + barHeight), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)), barHeight / 2f);
                drawList.AddRectFilled(new Vector2(origin.X, barY), new Vector2(origin.X + width * progress, barY + barHeight), ImGui.GetColorU32(color with { W = 0.8f }), barHeight / 2f);
                barY += barHeight;
            }
            else
            {
                barY -= 10f * S;
            }

            ImGui.SetCursorScreenPos(new Vector2(origin.X, barY));
            ImGui.Dummy(new Vector2(width, 0f));
        });
    }

    private void DrawSettingsPopup()
    {
        using var popup = ImRaii.Popup("##housingSettings");
        if (!popup)
        {
            return;
        }

        var config = plugin.Configuration;
        var detect = config.HousingDetectEntries;
        if (UiKit.Toggle(Loc.T("Settings.HousingDetect") + "##housingDetect", ref detect))
        {
            config.HousingDetectEntries = detect;
            plugin.SaveConfiguration();
        }

        var remind = config.HousingEntryReminders;
        if (UiKit.Toggle(Loc.T("Settings.HousingReminders") + "##housingRemind", ref remind))
        {
            config.HousingEntryReminders = remind;
            plugin.SaveConfiguration();
        }
    }

    private void DrawEntries()
    {
        var entries = plugin.Configuration.HousingEntries;
        if (entries.Count == 0)
        {
            return;
        }

        Card("entries", UiKit.Warn, (origin, width) =>
        {
            ListTitle(FontAwesomeIcon.Ticket, UiKit.Warn, Loc.T("HousingEntries.Title"), entries.Count, plugin.Configuration.HousingDetectEntries ? Loc.T("HousingEntries.Hint") : Loc.T("HousingEntries.HintManual"));
            HousingLotteryEntry? remove = null;
            var now = DateTimeOffset.Now;
            foreach (var entry in entries)
            {
                using var id = ImRaii.PushId("e" + entry.World + entry.District + entry.Ward + "-" + entry.Plot);
                var tags = new List<(string, Vector4)>();
                if (FindPlot(entry.World, entry.District, entry.Ward, entry.Plot) is { } entryPlot)
                {
                    tags.Add(Chance(entryPlot, true));
                }

                tags.Add(EntryStatus(entry, now));
                if (PlaceRow(origin, width, entry.World, entry.District, entry.Ward, entry.Plot, tags, null, Loc.T("HousingEntries.Remove")))
                {
                    remove = entry;
                }
            }

            if (remove != null)
            {
                plugin.Lottery.Remove(remove);
            }
        });
    }

    private void DrawFavorites()
    {
        var favorites = plugin.Configuration.HousingFavorites;
        if (favorites.Count == 0)
        {
            return;
        }

        Card("favorites", UiKit.Accent, (origin, width) =>
        {
            ListTitle(FontAwesomeIcon.Star, UiKit.Accent, Loc.T("HousingFavorites.Title"), favorites.Count, Loc.T("HousingFavorites.Hint"));
            HousingFavorite? remove = null;
            foreach (var favorite in favorites)
            {
                using var id = ImRaii.PushId("f" + favorite.World + favorite.District + favorite.Ward + "-" + favorite.Plot);
                var plot = FindPlot(favorite.World, favorite.District, favorite.Ward, favorite.Plot);
                var entered = plugin.Lottery.IsEntered(favorite.World, favorite.District, favorite.Ward, favorite.Plot);
                string status;
                Vector4 statusColor;
                if (plot != null)
                {
                    (status, statusColor) = Chance(plot, entered);
                }
                else if (entered)
                {
                    (status, statusColor) = (Loc.T("HousingFavorites.Entered"), UiKit.Warn);
                }
                else if (result != null && string.Equals(result.WorldName, favorite.World, StringComparison.OrdinalIgnoreCase))
                {
                    (status, statusColor) = (Loc.T("HousingFavorites.Gone"), UiKit.Muted);
                }
                else
                {
                    (status, statusColor) = (FormatPrice(favorite.Price), UiKit.Muted);
                }

                var price = plot != null ? FormatPrice(plot.Price) : null;
                var favoriteTags = new List<(string, Vector4)> { (status, statusColor) };
                if (entered && plot != null && plot.LottoPhase != LotteryPhase.EntryOpen)
                {
                    favoriteTags.Add((Loc.T("HousingFavorites.Entered"), UiKit.Warn));
                }

                if (PlaceRow(origin, width, favorite.World, favorite.District, favorite.Ward, favorite.Plot, favoriteTags, price, Loc.T("HousingFavorites.RemoveTip")))
                {
                    remove = favorite;
                }
            }

            if (remove != null)
            {
                favorites.Remove(remove);
                plugin.SaveConfiguration();
            }
        });
    }

    private static void ListTitle(FontAwesomeIcon icon, Vector4 color, string title, int count, string help)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(color, icon.ToIconString());
        }

        ImGui.SameLine(0f, 8f * S);
        ImGui.TextColored(color, title.ToUpperInvariant());
        ImGui.SameLine(0f, 6f * S);
        ImGui.TextColored(UiKit.Muted, count.ToString());
        UiKit.HelpMarker(help);
        ImGui.Spacing();
    }

    private bool PlaceRow(Vector2 origin, float width, string world, string district, int ward, int plot, IReadOnlyList<(string Text, Vector4 Color)> tags, string? price, string removeTooltip)
    {
        var actionSize = ImGui.GetFrameHeight();
        var actionsWidth = actionSize * 3f + 4f * S * 2f;
        var line = ImGui.GetTextLineHeight();
        var tagHeight = line + 4f * S;
        var rowY = ImGui.GetCursorScreenPos().Y;
        var rowHeight = MathF.Max(actionSize * 1.15f, line + 4f * S + tagHeight);
        var drawList = ImGui.GetWindowDrawList();
        var dot = 4f * S;
        var textX = origin.X + dot * 2f + 10f * S;
        var contentRight = origin.X + width - actionsWidth - 12f * S;
        drawList.AddCircleFilled(new Vector2(origin.X + dot, rowY + line / 2f), dot, ImGui.GetColorU32(DistrictColor(district)));

        var address = LotteryTracker.Address(district, ward, plot);
        var addressShown = UiKit.Ellipsize(address, MathF.Max(40f * S, contentRight - textX));
        drawList.AddText(new Vector2(textX, rowY), ImGui.GetColorU32(ImGuiCol.Text), addressShown);
        var worldX = textX + ImGui.CalcTextSize(addressShown).X + 8f * S;
        if (worldX + ImGui.CalcTextSize(world).X < contentRight)
        {
            drawList.AddText(new Vector2(worldX, rowY), ImGui.GetColorU32(UiKit.Muted), world);
        }

        var x = textX;
        var tagY = rowY + line + 4f * S;
        foreach (var (status, statusColor) in tags)
        {
            var statusWidth = ImGui.CalcTextSize(status).X + 16f * S;
            if (x + statusWidth > contentRight)
            {
                break;
            }

            drawList.AddRectFilled(new Vector2(x, tagY), new Vector2(x + statusWidth, tagY + tagHeight), ImGui.GetColorU32(statusColor with { W = 0.14f }), tagHeight / 2f);
            drawList.AddText(new Vector2(x + 8f * S, tagY + 2f * S), ImGui.GetColorU32(statusColor), status);
            x += statusWidth + 6f * S;
        }

        if (price != null && x + ImGui.CalcTextSize(price).X <= contentRight)
        {
            drawList.AddText(new Vector2(x + 4f * S, tagY + 2f * S), ImGui.GetColorU32(UiKit.Glow), price);
        }

        ImGui.SetCursorScreenPos(new Vector2(origin.X + width - actionsWidth, rowY + (rowHeight - actionSize * 1.15f) / 2f));
        if (UiKit.IconAction(FontAwesomeIcon.Route, plugin.Lifestream.Available ? Loc.T("HousingTracker.TravelTooltip") : Loc.T("HousingEntries.NeedsLifestream"), actionSize, plugin.Lifestream.Available && !plugin.Lifestream.Busy, EntryColor)
            && !plugin.Lifestream.GoToPlot(world, district, ward + 1, plot + 1))
        {
            statusMessage = Loc.T("HousingTracker.TravelFailed");
            statusIsError = true;
        }

        ImGui.SameLine(0f, 4f * S);
        if (UiKit.IconAction(FontAwesomeIcon.MapMarkerAlt, Loc.T("HousingTracker.MapTooltip"), actionSize, plugin.PlotLocator.CanLocate(district, plot)))
        {
            plugin.PlotLocator.Open(district, plot);
        }

        ImGui.SameLine(0f, 4f * S);
        var removed = UiKit.IconAction(FontAwesomeIcon.Times, removeTooltip, actionSize, true, UiKit.Bad);
        ImGui.SetCursorScreenPos(new Vector2(origin.X, rowY + rowHeight + 8f * S));
        ImGui.Dummy(new Vector2(width, 0f));
        return removed;
    }

    private HousingPlotRow? FindPlot(string world, string district, int ward, int plot)
    {
        if (result == null || !string.Equals(result.WorldName, world, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return result.Plots.FirstOrDefault(p => p.WardNumber == ward && p.PlotNumber == plot && string.Equals(p.DistrictName, district, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsFavorite(HousingPlotRow plot) =>
        result != null && plugin.Configuration.HousingFavorites.Exists(f => f.Matches(result.WorldName, plot.DistrictName, plot.WardNumber, plot.PlotNumber));

    private void ToggleFavorite(HousingPlotRow plot)
    {
        if (result == null)
        {
            return;
        }

        var favorites = plugin.Configuration.HousingFavorites;
        if (favorites.RemoveAll(f => f.Matches(result.WorldName, plot.DistrictName, plot.WardNumber, plot.PlotNumber)) == 0)
        {
            favorites.Add(new HousingFavorite { World = result.WorldName, District = plot.DistrictName, Ward = plot.WardNumber, Plot = plot.PlotNumber, Price = plot.Price });
        }

        plugin.SaveConfiguration();
    }

    private void DrawFilters(List<HousingPlotRow> plots)
    {
        var left = ImGui.GetCursorScreenPos().X + 1f * S;
        var right = left + ImGui.GetContentRegionAvail().X - 2f * S;
        ImGui.SetCursorScreenPos(new Vector2(left, ImGui.GetCursorScreenPos().Y));
        var first = true;
        foreach (var district in plots.Select(p => p.DistrictName).Distinct().OrderBy(DistrictOrder))
        {
            var count = plots.Count(p => p.DistrictName == district);
            if (!first)
            {
                ImGui.SameLine(0, 6f * S);
                if (ImGui.GetCursorScreenPos().X + DistrictChipWidth(district, count) > right)
                {
                    ImGui.NewLine();
                    ImGui.SetCursorScreenPos(new Vector2(left, ImGui.GetCursorScreenPos().Y));
                }
            }

            first = false;
            if (DistrictChip(district, count, districts.Contains(district)))
            {
                Toggle(districts, district);
            }
        }

        ImGui.Dummy(new Vector2(0f, 2f * S));
        var open = plots.Count(p => p.LottoPhase == LotteryPhase.EntryOpen);
        var groups = new (string Tooltip, (string Label, string? Count, bool Active, Action OnClick)[] Items)[]
        {
            (Loc.T("HousingTracker.SizeFilterLabel"), new (string, string?, bool, Action)[]
            {
                (Loc.T("HousingTracker.Size.Small"), null, sizes.Contains(HouseSize.Small), () => Toggle(sizes, HouseSize.Small)),
                (Loc.T("HousingTracker.Size.Medium"), null, sizes.Contains(HouseSize.Medium), () => Toggle(sizes, HouseSize.Medium)),
                (Loc.T("HousingTracker.Size.Large"), null, sizes.Contains(HouseSize.Large), () => Toggle(sizes, HouseSize.Large)),
            }),
            (Loc.T("HousingTracker.AvailableTo"), new (string, string?, bool, Action)[]
            {
                (Loc.T("HousingTracker.OwnerFcShort"), null, ownerFc, () => ownerFc = !ownerFc),
                (Loc.T("HousingTracker.OwnerPrivate"), null, ownerPrivate, () => ownerPrivate = !ownerPrivate),
            }),
            (Loc.T("HousingTracker.LotteryLabel"), new (string, string?, bool, Action)[]
            {
                (Loc.T("HousingTracker.FilterAll"), plots.Count.ToString(), cycleFilter == 0, () => cycleFilter = 0),
                (Loc.T("HousingTracker.ThisCycle"), open.ToString(), cycleFilter == 1, () => cycleFilter = 1),
                (Loc.T("HousingTracker.NextCycle"), (plots.Count - open).ToString(), cycleFilter == 2, () => cycleFilter = 2),
            }),
        };

        var x = left;
        var y = ImGui.GetCursorScreenPos().Y;
        var rowBottom = y;
        foreach (var (tooltip, items) in groups)
        {
            var groupWidth = SegmentWidth(items);
            if (x > left && x + groupWidth > right)
            {
                x = left;
                y = rowBottom + 6f * S;
            }

            var bottom = SegmentGroup(new Vector2(x, y), tooltip, items);
            x += groupWidth + 10f * S;
            rowBottom = MathF.Max(rowBottom, bottom);
        }

        ImGui.SetCursorScreenPos(new Vector2(left, rowBottom + 10f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawResultBar(int shown, int total)
    {
        var left = ImGui.GetCursorScreenPos().X + 1f * S;
        var width = ImGui.GetContentRegionAvail().X - 2f * S;
        var y = ImGui.GetCursorScreenPos().Y;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddLine(new Vector2(left, y), new Vector2(left + width, y), ImGui.GetColorU32(CardBorder));
        y += 8f * S;

        ImGui.SetCursorScreenPos(new Vector2(left, y));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiKit.Muted, Loc.T("HousingTracker.ShownCount", shown, total));
        if (HasFilters())
        {
            ImGui.SameLine(0f, 10f * S);
            if (LinkButton(FontAwesomeIcon.Times, Loc.T("HousingTracker.Clear")))
            {
                ClearFilters();
            }
        }

        var actionSize = ImGui.GetFrameHeight();
        var sortWidth = MathF.Min(170f * S, width * 0.35f);
        var rightBlock = actionSize + 6f * S + sortWidth + 10f * S + actionSize * 2f + 2f * S;
        ImGui.SameLine();
        var startX = MathF.Max(ImGui.GetCursorScreenPos().X + 10f * S, left + width - rightBlock);
        ImGui.SetCursorScreenPos(new Vector2(startX, y));

        if (UiKit.IconAction(FontAwesomeIcon.Bookmark, Loc.T("HousingTracker.Presets"), actionSize, true, null, plugin.Configuration.HousingFilterPresets.Any(p => p.Signature() == F.Signature())))
        {
            presetName = string.Empty;
            ImGui.OpenPopup("##housingPresets");
        }

        DrawPresetsPopup();

        ImGui.SameLine(0f, 6f * S);
        ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, y + (actionSize * 1.15f - ImGui.GetFrameHeight()) / 2f));
        ImGui.SetNextItemWidth(sortWidth);
        var sortLabels = new[] { Loc.T("HousingTracker.SortLocation"), Loc.T("HousingTracker.SortPriceUp"), Loc.T("HousingTracker.SortPriceDown"), Loc.T("HousingTracker.SortTickets"), Loc.T("HousingTracker.SortSize") };
        var sort = F.Sort;
        if (ImGui.Combo("##housingSort", ref sort, sortLabels, sortLabels.Length))
        {
            F.Sort = sort;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("HousingTracker.SortLabel"));
        }

        ImGui.SameLine(0f, 10f * S);
        ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, y));
        var list = plugin.Configuration.HousingListView;
        if (UiKit.IconAction(FontAwesomeIcon.ThLarge, Loc.T("HousingTracker.ViewTiles"), actionSize, true, null, !list))
        {
            SetListView(false);
        }

        ImGui.SameLine(0f, 2f * S);
        if (UiKit.IconAction(FontAwesomeIcon.List, Loc.T("HousingTracker.ViewList"), actionSize, true, null, list))
        {
            SetListView(true);
        }

        ImGui.SetCursorScreenPos(new Vector2(left, y + actionSize * 1.15f + 10f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawPresetsPopup()
    {
        using var popup = ImRaii.Popup("##housingPresets");
        if (!popup)
        {
            return;
        }

        var presets = plugin.Configuration.HousingFilterPresets;
        var current = F.Signature();
        var removeIndex = -1;
        ImGui.TextColored(UiKit.Muted, Loc.T("HousingTracker.Presets").ToUpperInvariant());
        for (var i = 0; i < presets.Count; i++)
        {
            using var id = ImRaii.PushId("preset" + i);
            if (UiKit.MenuItem(FontAwesomeIcon.Filter, presets[i].Name, true, null, null, presets[i].Signature() == current))
            {
                plugin.Configuration.HousingFilter = presets[i].Copy(string.Empty);
                plugin.SaveConfiguration();
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Bad))
            {
                if (ImGui.SmallButton("×"))
                {
                    removeIndex = i;
                }
            }
        }

        if (removeIndex >= 0)
        {
            presets.RemoveAt(removeIndex);
            plugin.SaveConfiguration();
        }

        if (presets.Count > 0)
        {
            ImGui.Separator();
        }

        ImGui.TextUnformatted(Loc.T("HousingTracker.SavePreset"));
        ImGui.SetNextItemWidth(200f * S);
        var enter = ImGui.InputTextWithHint("##presetName", Loc.T("HousingTracker.PresetNameHint"), ref presetName, 40, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(presetName)))
        {
            if ((ImGui.Button(Loc.T("HousingTracker.Save")) || enter) && !string.IsNullOrWhiteSpace(presetName))
            {
                presets.RemoveAll(p => string.Equals(p.Name, presetName.Trim(), StringComparison.OrdinalIgnoreCase));
                presets.Add(F.Copy(presetName.Trim()));
                plugin.SaveConfiguration();
                presetName = string.Empty;
            }
        }
    }

    private void DrawGrid(List<HousingPlotRow> plots)
    {
        var spacing = 10f * S;
        var minWidth = 290f * S;
        var avail = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((avail + spacing) / (minWidth + spacing)));
        var cardWidth = (avail - spacing * (columns - 1)) / columns;
        float nav;
        using (plugin.NavFont?.Push())
        {
            nav = ImGui.GetTextLineHeight();
        }

        var pad = 12f * S;
        var cardHeight = pad + ImGui.GetTextLineHeight() + 6f * S + nav + 8f * S + ImGui.GetFrameHeight() + pad;
        var startX = ImGui.GetCursorScreenPos().X;
        var y = ImGui.GetCursorScreenPos().Y;
        for (var i = 0; i < plots.Count; i++)
        {
            var column = i % columns;
            if (column == 0 && i > 0)
            {
                y += cardHeight + spacing;
            }

            ImGui.SetCursorScreenPos(new Vector2(startX + column * (cardWidth + spacing), y));
            DrawPlotCard(plots[i], new Vector2(cardWidth, cardHeight), pad, nav);
        }

        ImGui.SetCursorScreenPos(new Vector2(startX, y + cardHeight + spacing));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawPlotCard(HousingPlotRow plot, Vector2 size, float pad, float nav)
    {
        var key = $"{plot.DistrictName}-{plot.WardNumber}-{plot.PlotNumber}";
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + size;
        var clicked = ImGui.InvisibleButton("##plot" + key, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var district = DistrictColor(plot.DistrictName);
        var entered = result != null && plugin.Lottery.IsEntered(result.WorldName, plot.DistrictName, plot.WardNumber, plot.PlotNumber);
        var favorite = IsFavorite(plot);
        var rounding = 10f * S;
        var line = ImGui.GetTextLineHeight();

        var actionSize = ImGui.GetFrameHeight();
        var actions = new List<(FontAwesomeIcon Icon, string Tooltip, Vector4 Color, bool Active, Action OnClick)>
        {
            (FontAwesomeIcon.Star, favorite ? Loc.T("HousingFavorites.RemoveTip") : Loc.T("HousingFavorites.Add"), UiKit.Accent, favorite, () => ToggleFavorite(plot)),
            (FontAwesomeIcon.Ticket, entered ? Loc.T("HousingEntries.UnmarkTooltip") : Loc.T("HousingEntries.MarkTooltip"), UiKit.Warn, entered, () => ToggleEntry(plot)),
        };
        if (result != null && plugin.Lifestream.Available)
        {
            actions.Add((FontAwesomeIcon.Route, plugin.Lifestream.Busy ? Loc.T("HousingTracker.TravelBusy") : Loc.T("HousingTracker.TravelTooltip"), EntryColor, false, () => Travel(plot)));
        }

        if (plugin.PlotLocator.CanLocate(plot.DistrictName, plot.PlotNumber))
        {
            actions.Add((FontAwesomeIcon.MapMarkerAlt, Loc.T("HousingTracker.MapTooltip"), UiKit.Accent, false, () => plugin.PlotLocator.Open(plot.DistrictName, plot.PlotNumber)));
        }

        var actionY = max.Y - pad - actionSize;
        var actionX = max.X - pad - actions.Count * actionSize - (actions.Count - 1) * 4f * S;
        var hoveredAction = -1;
        for (var i = 0; i < actions.Count; i++)
        {
            var min = new Vector2(actionX + i * (actionSize + 4f * S), actionY);
            if (hovered && ImGui.IsMouseHoveringRect(min, min + new Vector2(actionSize, actionSize)))
            {
                hoveredAction = i;
            }
        }

        if (clicked)
        {
            if (hoveredAction >= 0)
            {
                actions[hoveredAction].OnClick();
            }
            else
            {
                ImGui.SetClipboardText($"{plot.DistrictName} {Loc.T("HousingTracker.ColumnWard")} {plot.WardNumber + 1}, {Loc.T("HousingTracker.ColumnPlot")} {plot.PlotNumber + 1}");
                copiedKey = key;
                copiedAt = Environment.TickCount64;
            }
        }

        drawList.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, hovered ? 0.055f : 0.03f)), rounding);
        drawList.AddRectFilledMultiColor(pos, new Vector2(pos.X + size.X * 0.6f, max.Y), ImGui.GetColorU32(district with { W = 0.13f }), ImGui.GetColorU32(district with { W = 0f }), ImGui.GetColorU32(district with { W = 0f }), ImGui.GetColorU32(district with { W = 0.05f }));

        var x = pos.X + pad + 4f * S;
        var right = max.X - pad;
        var y = pos.Y + pad;

        var nameX = x;
        foreach (var (show, glyphIcon, glyphColor) in new[] { (entered, FontAwesomeIcon.Ticket, UiKit.Warn), (favorite, FontAwesomeIcon.Star, UiKit.Accent) })
        {
            if (!show)
            {
                continue;
            }

            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = glyphIcon.ToIconString();
                drawList.AddText(new Vector2(nameX, y + (line - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(glyphColor), glyph);
                nameX += ImGui.CalcTextSize(glyph).X + 6f * S;
            }
        }

        var badge = SizeLabel(plot.Size);
        var badgeSize = ImGui.CalcTextSize(badge);
        var badgeMin = new Vector2(right - badgeSize.X - 14f * S, y - 1f * S);
        var badgeMax = new Vector2(right, y + line + 1f * S);
        drawList.AddRectFilled(badgeMin, badgeMax, ImGui.GetColorU32(district with { W = 0.16f }), (badgeMax.Y - badgeMin.Y) / 2f);
        drawList.AddText(new Vector2(badgeMin.X + 7f * S, y), ImGui.GetColorU32(district), badge);
        var ownerX = badgeMin.X - 8f * S;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            foreach (var ownerIcon in OwnerIcons(plot))
            {
                var glyph = ownerIcon.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                ownerX -= glyphSize.X;
                drawList.AddText(new Vector2(ownerX, y + (line - glyphSize.Y) / 2f), ImGui.GetColorU32(UiKit.Muted), glyph);
                ownerX -= 6f * S;
            }
        }

        drawList.AddText(new Vector2(nameX, y), ImGui.GetColorU32(district), UiKit.Ellipsize(plot.DistrictName, MathF.Max(20f * S, ownerX - nameX - 8f * S)));
        y += line + 6f * S;

        var location = $"{Loc.T("HousingTracker.WardShort")} {plot.WardNumber + 1}  ·  {Loc.T("HousingTracker.PlotShort")} {plot.PlotNumber + 1}";
        var price = FormatPrice(plot.Price);
        using (plugin.NavFont?.Push())
        {
            var priceWidth = ImGui.CalcTextSize(price).X;
            drawList.AddText(new Vector2(right - priceWidth, y), ImGui.GetColorU32(UiKit.Glow), price);
            drawList.AddText(new Vector2(x, y), ImGui.GetColorU32(ImGuiCol.Text), UiKit.Ellipsize(location, MathF.Max(20f * S, right - priceWidth - x - 10f * S)));
        }

        var copied = copiedKey == key && Environment.TickCount64 - copiedAt < 1500;
        var (info, infoColor) = copied ? (Loc.T("HousingTracker.Copied"), UiKit.Good) : plot.LottoPhase == LotteryPhase.EntryOpen ? Interest(plot) : Cycle(plot);
        var infoY = actionY + (actionSize - line) / 2f;
        drawList.AddCircleFilled(new Vector2(x + 3f * S, infoY + line / 2f), 3f * S, ImGui.GetColorU32(infoColor));
        drawList.AddText(new Vector2(x + 12f * S, infoY), ImGui.GetColorU32(infoColor), UiKit.Ellipsize(info, MathF.Max(20f * S, actionX - x - 20f * S)));

        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            var min = new Vector2(actionX + i * (actionSize + 4f * S), actionY);
            var amax = min + new Vector2(actionSize, actionSize);
            var isHovered = hoveredAction == i;
            var fill = action.Active ? action.Color with { W = isHovered ? 0.95f : 0.8f } : action.Color with { W = isHovered ? 0.25f : 0.08f };
            var activeInk = action.Icon == FontAwesomeIcon.Star ? new Vector4(1f, 1f, 1f, 1f) : new Vector4(0.1f, 0.07f, 0.02f, 1f);
            drawList.AddRectFilled(min, amax, ImGui.GetColorU32(fill), 6f * S);
            drawList.AddRect(min, amax, ImGui.GetColorU32(action.Color with { W = isHovered || action.Active ? 0.8f : 0.3f }), 6f * S);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = action.Icon.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                var ink = action.Active ? activeInk : isHovered ? action.Color : ImGui.GetStyle().Colors[(int)ImGuiCol.Text] with { W = 0.85f };
                drawList.AddText(min + (new Vector2(actionSize, actionSize) - glyphSize) / 2f, ImGui.GetColorU32(ink), glyph);
            }
        }

        var border = entered ? UiKit.Warn with { W = 0.85f } : favorite ? UiKit.Accent with { W = 0.75f } : hovered ? district with { W = 0.55f } : CardBorder;
        drawList.AddRect(pos, max, ImGui.GetColorU32(border), rounding, ImDrawFlags.None, entered || favorite ? 1.5f * S : 1f);
        drawList.AddRectFilled(pos, new Vector2(pos.X + 3f * S, max.Y), ImGui.GetColorU32(district), rounding, ImDrawFlags.RoundCornersLeft);

        if (hoveredAction >= 0)
        {
            ImGui.SetTooltip(actions[hoveredAction].Tooltip);
        }
        else if (hovered)
        {
            var tip = $"{plot.DistrictName}, {Loc.T("HousingTracker.ColumnWard")} {plot.WardNumber + 1}, {Loc.T("HousingTracker.ColumnPlot")} {plot.PlotNumber + 1}\n{plot.Price:N0} Gil  ·  {OwnerLabel(plot)}";
            if (plot.LottoPhaseUntil is { } end)
            {
                tip += "\n" + Loc.T("HousingTracker.PhaseUntil", end.LocalDateTime.ToString("g", Loc.Culture));
            }

            ImGui.SetTooltip(tip + "\n\n" + Loc.T("HousingTracker.ClickToCopy"));
        }
    }

    private void DrawList(List<HousingPlotRow> plots)
    {
        var actionCount = 2 + (plugin.Lifestream.Available ? 1 : 0) + 1;
        var actionSize = ImGui.GetFrameHeight();
        var districtWidth = ImGui.CalcTextSize(Loc.T("HousingTracker.ColumnDistrict")).X;
        var locationWidth = ImGui.CalcTextSize(Loc.T("HousingTracker.LocationLabel")).X;
        var sizeWidth = ImGui.CalcTextSize(Loc.T("HousingTracker.ColumnSize")).X;
        var ownerWidth = ImGui.CalcTextSize(Loc.T("HousingTracker.AvailableTo")).X;
        var priceWidth = ImGui.CalcTextSize(Loc.T("HousingTracker.ColumnPrice")).X;
        foreach (var plot in plots)
        {
            districtWidth = MathF.Max(districtWidth, ImGui.CalcTextSize(plot.DistrictName).X + 16f * S);
            locationWidth = MathF.Max(locationWidth, ImGui.CalcTextSize(ListLocation(plot)).X);
            sizeWidth = MathF.Max(sizeWidth, ImGui.CalcTextSize(SizeLabel(plot.Size)).X);
            ownerWidth = MathF.Max(ownerWidth, ImGui.CalcTextSize(OwnerShort(plot)).X);
            priceWidth = MathF.Max(priceWidth, ImGui.CalcTextSize(FormatPrice(plot.Price)).X);
        }

        float Column(float content) => content + ImGui.GetStyle().CellPadding.X * 2f + 8f * S;

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings;
        using var table = ImRaii.Table("##housingListV2", 7, flags);
        if (!table)
        {
            return;
        }

        ImGui.TableSetupColumn(Loc.T("HousingTracker.ColumnDistrict"), ImGuiTableColumnFlags.WidthFixed, Column(districtWidth));
        ImGui.TableSetupColumn(Loc.T("HousingTracker.LocationLabel"), ImGuiTableColumnFlags.WidthFixed, Column(locationWidth));
        ImGui.TableSetupColumn(Loc.T("HousingTracker.ColumnSize"), ImGuiTableColumnFlags.WidthFixed, Column(sizeWidth));
        ImGui.TableSetupColumn(Loc.T("HousingTracker.AvailableTo"), ImGuiTableColumnFlags.WidthFixed, Column(ownerWidth));
        ImGui.TableSetupColumn(Loc.T("HousingTracker.ColumnPrice"), ImGuiTableColumnFlags.WidthFixed, Column(priceWidth));
        ImGui.TableSetupColumn(Loc.T("HousingTracker.InterestLabel"), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(string.Empty, ImGuiTableColumnFlags.WidthFixed, actionCount * actionSize + (actionCount - 1) * 4f * S + 4f * S);
        ImGui.TableHeadersRow();

        foreach (var plot in plots)
        {
            var key = $"{plot.DistrictName}-{plot.WardNumber}-{plot.PlotNumber}";
            using var id = ImRaii.PushId(key);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, actionSize * 1.15f + 4f * S);
            ImGui.TableNextColumn();
            var entered = result != null && plugin.Lottery.IsEntered(result.WorldName, plot.DistrictName, plot.WardNumber, plot.PlotNumber);
            var start = ImGui.GetCursorScreenPos();
            var copied = copiedKey == key && Environment.TickCount64 - copiedAt < 1500;
            ImGui.AlignTextToFramePadding();
            if (ImGui.Selectable("##row", copied, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap, new Vector2(0f, actionSize * 1.15f)))
            {
                ImGui.SetClipboardText($"{plot.DistrictName} {Loc.T("HousingTracker.ColumnWard")} {plot.WardNumber + 1}, {Loc.T("HousingTracker.ColumnPlot")} {plot.PlotNumber + 1}");
                copiedKey = key;
                copiedAt = Environment.TickCount64;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(copied ? Loc.T("HousingTracker.Copied") : Loc.T("HousingTracker.ClickToCopy"));
            }

            var rowMid = start.Y + actionSize * 1.15f / 2f;
            var textY = rowMid - ImGui.GetTextLineHeight() / 2f;
            var drawList = ImGui.GetWindowDrawList();
            var dot = 4f * S;
            drawList.AddCircleFilled(new Vector2(start.X + dot, rowMid), dot, ImGui.GetColorU32(DistrictColor(plot.DistrictName)));
            var favoriteRow = IsFavorite(plot);
            drawList.AddText(new Vector2(start.X + dot * 2f + 8f * S, textY), ImGui.GetColorU32(entered ? UiKit.Warn : favoriteRow ? UiKit.Accent : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), plot.DistrictName);

            void Cell(string text, Vector4 color, bool alignRight = false)
            {
                ImGui.TableNextColumn();
                var cell = ImGui.GetCursorScreenPos();
                var textX = cell.X;
                if (alignRight)
                {
                    textX += MathF.Max(0f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X);
                }

                ImGui.GetWindowDrawList().AddText(new Vector2(textX, textY), ImGui.GetColorU32(color), text);
            }

            var textColor = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
            Cell(ListLocation(plot), textColor);
            Cell(SizeLabel(plot.Size), textColor);
            Cell(OwnerShort(plot), UiKit.Muted);
            Cell(FormatPrice(plot.Price), UiKit.Glow, true);
            var (info, infoColor) = plot.LottoPhase == LotteryPhase.EntryOpen ? Interest(plot) : Cycle(plot);
            Cell(info, infoColor);

            ImGui.TableNextColumn();
            ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, start.Y));
            var favorite = IsFavorite(plot);
            if (UiKit.IconAction(FontAwesomeIcon.Star, favorite ? Loc.T("HousingFavorites.RemoveTip") : Loc.T("HousingFavorites.Add"), actionSize, true, UiKit.Accent, favorite))
            {
                ToggleFavorite(plot);
            }

            ImGui.SameLine(0f, 4f * S);
            if (UiKit.IconAction(FontAwesomeIcon.Ticket, entered ? Loc.T("HousingEntries.UnmarkTooltip") : Loc.T("HousingEntries.MarkTooltip"), actionSize, true, UiKit.Warn, entered))
            {
                ToggleEntry(plot);
            }

            if (plugin.Lifestream.Available)
            {
                ImGui.SameLine(0f, 4f * S);
                if (UiKit.IconAction(FontAwesomeIcon.Route, Loc.T("HousingTracker.TravelTooltip"), actionSize, !plugin.Lifestream.Busy, EntryColor))
                {
                    Travel(plot);
                }
            }

            ImGui.SameLine(0f, 4f * S);
            var canMap = plugin.PlotLocator.CanLocate(plot.DistrictName, plot.PlotNumber);
            if (UiKit.IconAction(FontAwesomeIcon.MapMarkerAlt, Loc.T("HousingTracker.MapTooltip"), actionSize, canMap))
            {
                plugin.PlotLocator.Open(plot.DistrictName, plot.PlotNumber);
            }
        }
    }

    private static string ListLocation(HousingPlotRow plot) =>
        $"{Loc.T("HousingTracker.WardShort")} {plot.WardNumber + 1}  ·  {Loc.T("HousingTracker.PlotShort")} {plot.PlotNumber + 1}";

    private void ToggleEntry(HousingPlotRow plot)
    {
        if (result == null)
        {
            return;
        }

        plugin.Lottery.Toggle(result.WorldName, plot.DistrictName, plot.WardNumber, plot.PlotNumber, plot.Price, plot.LottoPhase == LotteryPhase.EntryOpen ? plot.LottoPhaseUntil : null);
    }

    private void PersistFilters()
    {
        var signature = F.Signature();
        if (savedSignature == null)
        {
            savedSignature = signature;
            return;
        }

        if (signature != savedSignature)
        {
            savedSignature = signature;
            plugin.SaveConfiguration();
        }
    }

    private void SetListView(bool list)
    {
        plugin.Configuration.HousingListView = list;
        plugin.SaveConfiguration();
    }

    private static string OwnerShort(HousingPlotRow plot)
    {
        var fc = plot.PurchaseSystem.HasFlag(PurchaseSystem.FreeCompany);
        var individual = plot.PurchaseSystem.HasFlag(PurchaseSystem.Individual);
        return fc && individual ? Loc.T("HousingTracker.OwnerFcShort") + " / " + Loc.T("HousingTracker.OwnerPrivate") : fc ? Loc.T("HousingTracker.OwnerFcShort") : Loc.T("HousingTracker.OwnerPrivate");
    }

    private void Card(string id, Vector4? accent, Action<Vector2, float> content)
    {
        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var pad = 14f * S;
        var inset = accent != null ? 4f * S : 0f;
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(start + new Vector2(pad + inset, pad));
        using (ImRaii.PushId(id))
        {
            ImGui.BeginGroup();
            content(ImGui.GetCursorScreenPos(), width - pad * 2f - inset);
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

    private static (string Text, Vector4 Color) EntryStatus(HousingLotteryEntry entry, DateTimeOffset now)
    {
        if (entry.EntryPhaseEnd is not { } entryEnd)
        {
            return (Loc.T("HousingEntries.StatusEntry"), EntryColor);
        }

        var resultsEnd = entryEnd + ResultsLength;
        if (now < entryEnd)
        {
            return (Loc.T("HousingEntries.StatusWaiting", entryEnd.LocalDateTime.ToString("ddd HH:mm", Loc.Culture)), EntryColor);
        }

        if (now < resultsEnd)
        {
            return (Loc.T("HousingEntries.StatusCollect", Ago(resultsEnd - now), resultsEnd.LocalDateTime.ToString("ddd HH:mm", Loc.Culture)), UiKit.Warn);
        }

        return (Loc.T("HousingEntries.StatusExpired"), UiKit.Muted);
    }

    private List<(string Value, string Unit)> CountdownParts(TimeSpan left)
    {
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        var parts = new List<(string Value, string Unit)>();
        if (left.TotalDays >= 1)
        {
            parts.Add((((int)left.TotalDays).ToString(), Loc.T("HousingTracker.UnitDay")));
        }

        parts.Add((left.Hours.ToString(), "h"));
        parts.Add((left.Minutes.ToString("00"), "m"));
        return parts;
    }

    private (float Width, float Height) MeasureCountdown(TimeSpan left)
    {
        var parts = CountdownParts(left);
        var width = 0f;
        float height;
        using (plugin.HeadingFont?.Push())
        {
            height = ImGui.GetTextLineHeight();
            foreach (var part in parts)
            {
                width += ImGui.CalcTextSize(part.Value).X;
            }
        }

        foreach (var part in parts)
        {
            width += 2f * S + ImGui.CalcTextSize(part.Unit).X;
        }

        width += 8f * S * (parts.Count - 1);
        return (width, height);
    }

    private void DrawCountdown(ImDrawListPtr drawList, Vector2 at, TimeSpan left, uint color)
    {
        var parts = CountdownParts(left);
        var x = at.X;
        float height;
        using (plugin.HeadingFont?.Push())
        {
            height = ImGui.GetTextLineHeight();
        }

        foreach (var part in parts)
        {
            using (plugin.HeadingFont?.Push())
            {
                drawList.AddText(new Vector2(x, at.Y), color, part.Value);
                x += ImGui.CalcTextSize(part.Value).X;
            }

            x += 2f * S;
            drawList.AddText(new Vector2(x, at.Y + height - ImGui.GetTextLineHeight() - 3f * S), ImGui.GetColorU32(UiKit.Muted), part.Unit);
            x += ImGui.CalcTextSize(part.Unit).X + 8f * S;
        }
    }

    private static string FormatSpan(TimeSpan left)
    {
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        return left.TotalDays >= 1
            ? $"{(int)left.TotalDays}{Loc.T("HousingTracker.UnitDay")} {left.Hours}h {left.Minutes:00}m"
            : $"{left.Hours}h {left.Minutes:00}m";
    }

    private static bool LinkButton(FontAwesomeIcon icon, string label)
    {
        float glyphWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            glyphWidth = ImGui.CalcTextSize(icon.ToIconString()).X;
        }

        var size = new Vector2(glyphWidth + 6f * S + ImGui.CalcTextSize(label).X, ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##link" + label, size);
        var color = ImGui.IsItemHovered() ? UiKit.Accent : UiKit.Accent with { W = 0.75f };
        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var drawList = ImGui.GetWindowDrawList();
        var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.8f, new Vector2(pos.X, textY + 2f * S), ImGui.GetColorU32(color), icon.ToIconString());
        }

        drawList.AddText(new Vector2(pos.X + glyphWidth + 6f * S, textY), ImGui.GetColorU32(color), label);
        return clicked;
    }

    private static float SegmentItemWidth(string label, string? count)
    {
        return ImGui.CalcTextSize(label).X + (count != null ? 6f * S + ImGui.CalcTextSize(count).X : 0f) + 24f * S;
    }

    private static float SegmentWidth((string Label, string? Count, bool Active, Action OnClick)[] items)
    {
        return items.Sum(i => SegmentItemWidth(i.Label, i.Count)) + 6f * S;
    }

    private static float SegmentGroup(Vector2 at, string tooltip, (string Label, string? Count, bool Active, Action OnClick)[] items)
    {
        var drawList = ImGui.GetWindowDrawList();
        var padding = new Vector2(12f, 5f) * S;
        var height = ImGui.GetTextLineHeight() + padding.Y * 2f;
        var widths = items.Select(i => SegmentItemWidth(i.Label, i.Count)).ToArray();
        var total = widths.Sum() + 6f * S;
        var boxMax = at + new Vector2(total, height + 6f * S);
        drawList.AddRectFilled(at, boxMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.25f)), (height + 6f * S) / 2f);
        drawList.AddRect(at, boxMax, ImGui.GetColorU32(CardBorder), (height + 6f * S) / 2f);
        var x = at.X + 3f * S;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var min = new Vector2(x, at.Y + 3f * S);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton("##seg" + tooltip + i, new Vector2(widths[i], height)))
            {
                item.OnClick();
            }

            var hovered = ImGui.IsItemHovered();
            if (hovered)
            {
                ImGui.SetTooltip(tooltip);
            }

            if (item.Active || hovered)
            {
                drawList.AddRectFilled(min, min + new Vector2(widths[i], height), ImGui.GetColorU32(item.Active ? UiKit.Accent with { W = 0.4f } : new Vector4(1f, 1f, 1f, 0.06f)), height / 2f);
            }

            drawList.AddText(min + padding, ImGui.GetColorU32(item.Active ? ImGuiCol.Text : ImGuiCol.TextDisabled), item.Label);
            if (item.Count != null)
            {
                drawList.AddText(min + padding + new Vector2(ImGui.CalcTextSize(item.Label).X + 6f * S, 0f), ImGui.GetColorU32(UiKit.Muted with { W = UiKit.Muted.W * (item.Active ? 1f : 0.7f) }), item.Count);
            }

            x += widths[i];
        }

        return boxMax.Y;
    }

    private static float DistrictChipWidth(string district, int count)
    {
        return 24f * S + 8f * S + 8f * S + 8f * S + ImGui.CalcTextSize(district).X + ImGui.CalcTextSize(count.ToString()).X;
    }

    private static bool DistrictChip(string district, int count, bool active)
    {
        var color = DistrictColor(district);
        var countText = count.ToString();
        var padding = new Vector2(12f, 5f) * S;
        var dot = 4f * S;
        var labelSize = ImGui.CalcTextSize(district);
        var countSize = ImGui.CalcTextSize(countText);
        var size = new Vector2(padding.X * 2f + dot * 2f + 8f * S + labelSize.X + 8f * S + countSize.X, labelSize.Y + padding.Y * 2f);
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##district" + district, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var rounding = size.Y / 2f;
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(color with { W = active ? 0.3f : hovered ? 0.14f : 0.06f }), rounding);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(color with { W = active ? 0.9f : 0.35f }), rounding, ImDrawFlags.None, active ? 1.5f : 1f);
        drawList.AddCircleFilled(pos + new Vector2(padding.X + dot, size.Y / 2f), dot, ImGui.GetColorU32(color));
        var textX = pos.X + padding.X + dot * 2f + 8f * S;
        drawList.AddText(new Vector2(textX, pos.Y + padding.Y), ImGui.GetColorU32(ImGuiCol.Text), district);
        drawList.AddText(new Vector2(textX + labelSize.X + 8f * S, pos.Y + padding.Y), ImGui.GetColorU32(UiKit.Muted), countText);
        return clicked;
    }

    private void Travel(HousingPlotRow plot)
    {
        if (result == null || plugin.Lifestream.Busy)
        {
            return;
        }

        if (!plugin.Lifestream.GoToPlot(result.WorldName, plot.DistrictName, plot.WardNumber + 1, plot.PlotNumber + 1))
        {
            statusMessage = Loc.T("HousingTracker.TravelFailed");
            statusIsError = true;
        }
    }

    private static (string Text, Vector4 Color) Interest(HousingPlotRow plot)
    {
        var text = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var entries = plot.LottoEntries ?? 0;
        switch (plot.LottoPhase)
        {
            case LotteryPhase.EntryOpen:
                var label = Loc.T("HousingTracker.TicketsShort", entries, entries + 1);
                return entries switch
                {
                    0 => (label, EntryColor),
                    < 10 => (label, text),
                    < 30 => (label, UiKit.Warn),
                    _ => (label, UiKit.Bad),
                };
            case LotteryPhase.Results when entries > 0:
                return (Loc.T("HousingTracker.Tickets", entries), ResultsColor);
            default:
                return ("-", UiKit.Muted);
        }
    }

    private static (string Text, Vector4 Color) Chance(HousingPlotRow plot, bool entered)
    {
        if (!entered || plot.LottoPhase != LotteryPhase.EntryOpen)
        {
            return plot.LottoPhase is LotteryPhase.EntryOpen or LotteryPhase.Results ? Interest(plot) : Cycle(plot);
        }

        var entries = plot.LottoEntries ?? 0;
        var label = Loc.T("HousingTracker.TicketsMine", entries, Math.Max(1, entries));
        return entries switch
        {
            <= 1 => (label, EntryColor),
            < 10 => (label, ImGui.GetStyle().Colors[(int)ImGuiCol.Text]),
            < 30 => (label, UiKit.Warn),
            _ => (label, UiKit.Bad),
        };
    }

    private static (string Text, Vector4 Color) Cycle(HousingPlotRow plot)
    {
        return plot.LottoPhase switch
        {
            LotteryPhase.EntryOpen => (Loc.T("HousingTracker.ThisCycle"), EntryColor),
            LotteryPhase.Results => (Loc.T("HousingTracker.InResults"), ResultsColor),
            _ => (Loc.T("HousingTracker.NextCycle"), ResultsColor),
        };
    }

    private List<HousingPlotRow> Filter(List<HousingPlotRow> plots)
    {
        IEnumerable<HousingPlotRow> query = plots
            .Where(p => districts.Count == 0 || districts.Contains(p.DistrictName))
            .Where(p => sizes.Count == 0 || sizes.Contains(p.Size))
            .Where(p => (!ownerFc && !ownerPrivate)
                || (ownerFc && p.PurchaseSystem.HasFlag(PurchaseSystem.FreeCompany))
                || (ownerPrivate && p.PurchaseSystem.HasFlag(PurchaseSystem.Individual)))
            .Where(p => cycleFilter switch
            {
                1 => p.LottoPhase == LotteryPhase.EntryOpen,
                2 => p.LottoPhase != LotteryPhase.EntryOpen,
                _ => true,
            });

        query = F.Sort switch
        {
            1 => query.OrderBy(p => p.Price),
            2 => query.OrderByDescending(p => p.Price),
            3 => query.OrderBy(p => p.LottoEntries ?? 0),
            4 => query.OrderByDescending(p => p.Size).ThenBy(p => p.Price),
            _ => query.OrderBy(p => DistrictOrder(p.DistrictName)).ThenBy(p => p.WardNumber).ThenBy(p => p.PlotNumber),
        };

        return query.ToList();
    }

    private bool HasFilters() => districts.Count > 0 || sizes.Count > 0 || ownerFc || ownerPrivate || cycleFilter != 0;

    private void ClearFilters()
    {
        districts.Clear();
        sizes.Clear();
        ownerFc = false;
        ownerPrivate = false;
        cycleFilter = 0;
    }

    private static void Toggle<T>(ICollection<T> set, T value)
    {
        if (!set.Remove(value))
        {
            set.Add(value);
        }
    }

    private static int DistrictOrder(string name)
    {
        if (name.Contains("Mist", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (name.Contains("Lavender", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (name.Contains("Goblet", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (name.Contains("Shirogane", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        return name.Contains("Empyreum", StringComparison.OrdinalIgnoreCase) ? 4 : 5;
    }

    private static Vector4 DistrictColor(string name) => DistrictOrder(name) switch
    {
        0 => new Vector4(0.3f, 0.6f, 0.95f, 1f),
        1 => new Vector4(0.45f, 0.8f, 0.4f, 1f),
        2 => new Vector4(0.95f, 0.65f, 0.3f, 1f),
        3 => new Vector4(0.95f, 0.4f, 0.5f, 1f),
        4 => new Vector4(0.72f, 0.8f, 0.95f, 1f),
        _ => NeutralColor,
    };

    private static List<FontAwesomeIcon> OwnerIcons(HousingPlotRow plot)
    {
        var icons = new List<FontAwesomeIcon>(2);
        if (plot.PurchaseSystem.HasFlag(PurchaseSystem.FreeCompany))
        {
            icons.Add(FontAwesomeIcon.Users);
        }

        if (plot.PurchaseSystem.HasFlag(PurchaseSystem.Individual))
        {
            icons.Add(FontAwesomeIcon.User);
        }

        return icons;
    }

    private static string OwnerLabel(HousingPlotRow plot)
    {
        var fc = plot.PurchaseSystem.HasFlag(PurchaseSystem.FreeCompany);
        var individual = plot.PurchaseSystem.HasFlag(PurchaseSystem.Individual);
        return fc && individual ? Loc.T("HousingTracker.OwnerBoth") : fc ? Loc.T("HousingTracker.OwnerFc") : Loc.T("HousingTracker.OwnerPrivate");
    }

    private static string SizeLabel(HouseSize size) => size switch
    {
        HouseSize.Small => Loc.T("HousingTracker.Size.Small"),
        HouseSize.Medium => Loc.T("HousingTracker.Size.Medium"),
        _ => Loc.T("HousingTracker.Size.Large"),
    };

    private static string FormatPrice(long price) => price >= 1_000_000
        ? (price / 1_000_000d).ToString("0.##", Loc.Culture) + " " + Loc.T("HousingTracker.Million")
        : price.ToString("N0", Loc.Culture);

    private static string Ago(TimeSpan span)
    {
        if (span.TotalMinutes < 1)
        {
            return Loc.T("HousingTracker.JustNow");
        }

        if (span.TotalHours < 1)
        {
            return $"{(int)span.TotalMinutes} min";
        }

        if (span.TotalDays < 1)
        {
            return $"{(int)span.TotalHours} h {span.Minutes} min";
        }

        return $"{(int)span.TotalDays} {Loc.T("HousingTracker.UnitDay")} {span.Hours} h";
    }

    private void StartFetch()
    {
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        pendingCts = cts;
        pendingTask = service.FetchAsync(cts.Token);
        statusMessage = null;
    }

    private void PollPendingTask()
    {
        if (pendingTask is not { IsCompleted: true })
        {
            return;
        }

        var task = pendingTask;
        pendingTask = null;
        pendingCts?.Dispose();
        pendingCts = null;

        if (task.IsFaulted)
        {
            statusMessage = Loc.T("HousingTracker.Error.FetchFailed");
            statusIsError = true;
            return;
        }

        if (task.IsCanceled)
        {
            statusMessage = Loc.T("HousingTracker.Error.TimedOut");
            statusIsError = true;
            return;
        }

        if (task.Result == null)
        {
            statusMessage = Loc.T("HousingTracker.Error.NoHomeWorld");
            statusIsError = true;
            return;
        }

        result = task.Result;
        lastUpdated = DateTime.Now;
        statusMessage = null;
    }
}
