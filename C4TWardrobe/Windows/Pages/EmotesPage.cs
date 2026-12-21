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

internal sealed class EmotesPage
{
    private const int AllView = -1;
    private const int ChosenView = -2;
    private const int CommandsView = -3;
    private const int ActiveView = -4;
    private const int SeatView = -5;
    private const int CustomBase = -100;
    private static readonly EmoteKind[] Kinds = { EmoteKind.Dance, EmoteKind.Emote, EmoteKind.Idle, EmoteKind.Action, EmoteKind.Pack, EmoteKind.Nsfw, EmoteKind.Other };

    private readonly Plugin plugin;
    private readonly Action<string, bool> setStatus;
    private int view = (int)EmoteKind.Dance;
    private string? sub;
    private string search = string.Empty;
    private string variantSearch = string.Empty;
    private HashSet<string> enabled = new(StringComparer.OrdinalIgnoreCase);
    private long enabledAt;

    public EmotesPage(Plugin plugin, Action<string, bool> setStatus)
    {
        this.plugin = plugin;
        this.setStatus = setStatus;
    }

    private static float S => ImGuiHelpers.GlobalScale;

    private EmoteService Emotes => plugin.Emotes;

    private Configuration Config => plugin.Configuration;

    public void Draw(float height)
    {
        if (!Emotes.Scanned && !Emotes.Scanning)
        {
            Emotes.Scan();
        }

        var now = Environment.TickCount64;
        if (now - enabledAt > 1500)
        {
            enabledAt = now;
            enabled = Emotes.EnabledMods();
        }

        using (var sidebar = ImRaii.Child("##emoteSidebar", new Vector2(190f * S, height), true))
        {
            if (sidebar)
            {
                DrawSidebar();
            }
        }

        ImGui.SameLine();
        if (view == SeatView)
        {
            using var seatChild = ImRaii.Child("##emoteSeat", new Vector2(-1, height), true);
            if (seatChild)
            {
                SeatSettings.Draw(plugin);
            }

            return;
        }

        if (!plugin.Wardrobe.PenumbraAvailable)
        {
            using var none = ImRaii.Child("##emoteNone", new Vector2(-1, height), true);
            UiKit.Hint(Loc.T("Pieces.NeedPenumbra"));
            return;
        }

        if (view == CommandsView)
        {
            using var commandsChild = ImRaii.Child("##emoteCommands", new Vector2(-1, height), true);
            if (commandsChild)
            {
                DrawCommandsView();
            }

            return;
        }

        if (view == ChosenView)
        {
            using var chosen = ImRaii.Child("##emoteChosen", new Vector2(-1, height), true);
            if (chosen)
            {
                DrawChosen();
            }

            return;
        }

        var mods = Emotes.Mods.Where(InView).ToList();
        if (view == (int)EmoteKind.Pack)
        {
            var packs = mods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (sub == null || packs.All(p => p.Directory != sub))
            {
                sub = packs.FirstOrDefault()?.Directory;
            }

            using (var packList = ImRaii.Child("##emotePacks", new Vector2(210f * S, height), true))
            {
                if (packList)
                {
                    DrawPackList(packs);
                }
            }

            ImGui.SameLine();
            using var packView = ImRaii.Child("##emotePack", new Vector2(-1, height), true);
            if (packView)
            {
                if (packs.Find(p => p.Directory == sub) is { } selected)
                {
                    DrawPack(selected);
                }
                else
                {
                    UiKit.Hint(Emotes.Scanning ? Loc.T("Emotes.Scanning") : Loc.T("Emotes.Pack.Empty"));
                }
            }

            return;
        }

        var subs = SubCategories(mods);
        if (sub != null && subs.All(s => s.Emote.Key != sub))
        {
            sub = null;
        }

        using (var subList = ImRaii.Child("##emoteSubs", new Vector2(210f * S, height), true))
        {
            if (subList)
            {
                DrawSubs(mods.Count, subs);
            }
        }

        ImGui.SameLine();
        using var list = ImRaii.Child("##emoteList", new Vector2(-1, height), true);
        if (list)
        {
            DrawMods(mods);
        }
    }

    private List<(EmoteInfo Emote, int Count)> SubCategories(List<EmoteMod> mods)
    {
        var kind = view >= 0 ? (EmoteKind)view : (EmoteKind?)null;
        return mods.SelectMany(m => m.Emotes.Select(e => (Emote: e, Mod: m)))
            .Where(x => kind is not (EmoteKind.Dance or EmoteKind.Idle or EmoteKind.Emote) || x.Emote.Kind == kind)
            .GroupBy(x => x.Emote.Key)
            .Select(g => (g.First().Emote, g.Select(x => x.Mod.Directory).Distinct(StringComparer.OrdinalIgnoreCase).Count()))
            .OrderBy(x => x.Emote.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void DrawSidebar()
    {
        using (ImRaii.Disabled(Emotes.Scanning))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.SyncAlt, Emotes.Scanning ? Loc.T("Emotes.Scanning") : Loc.T("Emotes.Rescan"), null, null, null, new Vector2(-1, 0)))
            {
                plugin.Wardrobe.ClearCache();
                Emotes.Scan();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Emotes.RescanTooltip"));
        }

        var overlay = Config.EmotePoseOverlay;
        if (ImGui.Checkbox(Loc.T("Emotes.Overlay.Toggle"), ref overlay))
        {
            Config.EmotePoseOverlay = overlay;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.Overlay.ToggleTooltip"));
        }

        var seatPrompt = Config.SeatPromptEnabled;
        if (ImGui.Checkbox(Loc.T("Emotes.SeatToggle"), ref seatPrompt))
        {
            Config.SeatPromptEnabled = seatPrompt;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.SeatToggleTooltip"));
        }

        ImGui.Spacing();
        var mods = Emotes.Mods;
        Entry("v" + AllView, view == AllView, FontAwesomeIcon.LayerGroup, 0, Loc.T("Emotes.All"), mods.Count, () => SetView(AllView));
        Entry("v" + ActiveView, view == ActiveView, FontAwesomeIcon.Bolt, 0, Loc.T("Emotes.ActiveView"), mods.Count(IsModded), () => SetView(ActiveView));
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.ActiveViewTooltip"));
        }

        ImGui.Spacing();
        foreach (var kind in Kinds)
        {
            var count = mods.Count(m => Emotes.CustomOf(m) == null && Emotes.KindOf(m) == kind);
            if (count == 0 && kind is EmoteKind.Action or EmoteKind.Other && view != (int)kind)
            {
                continue;
            }

            Entry("v" + (int)kind, view == (int)kind, KindIcon(kind), 0, Loc.T("Emotes.Kind." + kind), count, () => SetView((int)kind));
        }

        DrawCustomCategories(mods);

        ImGui.Spacing();
        Entry("v" + ChosenView, view == ChosenView, FontAwesomeIcon.CheckCircle, 0, Loc.T("Emotes.Chosen"), Config.EmoteChoices.Count, () => SetView(ChosenView));
        Entry("v" + CommandsView, view == CommandsView, FontAwesomeIcon.Terminal, 0, Loc.T("Emotes.Cmd.Title"), Config.EmoteCommands.Count, () => SetView(CommandsView));
        Entry("v" + SeatView, view == SeatView, FontAwesomeIcon.Chair, 0, Loc.T("Emotes.SeatView"), -1, () => SetView(SeatView));
    }

    private void SetView(int next)
    {
        if (view != next)
        {
            view = next;
            sub = null;
        }
    }

    private void Entry(string id, bool active, FontAwesomeIcon icon, uint iconId, string label, int count, Action select)
    {
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        if (ImGui.InvisibleButton("##emoteEntry" + id, new Vector2(width, height)))
        {
            select();
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var fill = MathF.Max(Motion.Towards("ee" + id, hovered) * 0.12f, Motion.Towards("eea" + id, active) * 0.25f);
        if (fill > 0.005f)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = fill }), 6f * S);
        }

        if (iconId != 0 && plugin.GameIcon(iconId) is { } texture)
        {
            drawList.AddImageRounded(texture, pos + new Vector2(6f * S, 2f * S), pos + new Vector2(6f * S + height - 4f * S, height - 2f * S), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 4f * S);
        }
        else
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var text = icon.ToIconString();
                var size = ImGui.CalcTextSize(text);
                drawList.AddText(new Vector2(pos.X + 8f * S + (18f * S - size.X) / 2f, pos.Y + (height - size.Y) / 2f), ImGui.GetColorU32(active ? UiKit.Accent : UiKit.Muted), text);
            }
        }

        var y = pos.Y + (height - ImGui.GetTextLineHeight()) / 2f;
        var countText = count < 0 ? string.Empty : count.ToString();
        UiKit.FitText(drawList, new Vector2(pos.X + 34f * S, y), pos.X + width - ImGui.CalcTextSize(countText).X - 14f * S, ImGui.GetColorU32(active ? ImGuiCol.Text : ImGuiCol.TextDisabled), label);
        drawList.AddText(new Vector2(pos.X + width - ImGui.CalcTextSize(countText).X - 8f * S, y), ImGui.GetColorU32(UiKit.Muted), countText);
    }

    private void DrawSubs(int total, List<(EmoteInfo Emote, int Count)> subs)
    {
        Entry("sAll", sub == null, FontAwesomeIcon.LayerGroup, 0, Loc.T("Emotes.All"), total, () => sub = null);
        ImGui.Spacing();
        var grouped = view == (int)EmoteKind.Idle
            ? subs.OrderBy(s => (int)EmoteService.PositionOf(s.Emote)).ThenBy(s => EmoteService.RequiredPose(s.Emote) ?? 0).ToList()
            : view == (int)EmoteKind.Emote ? subs.OrderBy(s => s.Emote.Group == null ? 1 : 0).ThenBy(s => s.Emote.Group, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Emote.Name, StringComparer.OrdinalIgnoreCase).ToList()
            : null;
        string? lastHeader = null;
        foreach (var (emote, count) in grouped ?? subs)
        {
            if (grouped != null)
            {
                var header = view == (int)EmoteKind.Idle ? Loc.T("Emotes.Pos." + EmoteService.PositionOf(emote)) : emote.Group ?? Loc.T("Emotes.GroupOther");
                if (header != lastHeader)
                {
                    lastHeader = header;
                    ImGui.Spacing();
                    ImGui.TextDisabled(header.ToUpperInvariant());
                }
            }

            Entry("s" + emote.Key, sub == emote.Key, emote.Kind == EmoteKind.Idle ? PositionIcon(EmoteService.PositionOf(emote)) : FontAwesomeIcon.Smile, emote.Icon, ShortName(emote), count, () => sub = emote.Key);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(emote.Name + (emote.Command != null && emote.Command != "/cpose" ? "\n" + emote.Command : string.Empty));
            }
        }
    }

    private void DrawMods(List<EmoteMod> mods)
    {
        ImGui.SetNextItemWidth(MathF.Min(280f * S, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##emoteSearch", Loc.T("Emotes.Search"), ref search, 80);
        if (Emotes.Scanning)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(Loc.T("Emotes.Scanning"));
        }

        ImGui.SameLine(0, 14f * S);
        FavoritesToggle();
        Legend();
        ImGui.Spacing();
        DrawCommandHits();
        var shown = mods.Where(m => (sub == null || m.Targets.Any(t => t.Emote.Key == sub)) && Matches(m) && (!onlyFavorites || IsFavorite(m.Directory)) && (!onlyCommands || HasCommand(m)))
            .OrderByDescending(m => IsFavorite(m.Directory)).ThenByDescending(InUse).ThenByDescending(m => enabled.Contains(m.Directory)).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (shown.Count == 0)
        {
            UiKit.Hint(Emotes.Scanning ? Loc.T("Emotes.Scanning") : Loc.T("Emotes.Empty"));
            return;
        }

        using var rows = ImRaii.Child("##emoteRows", new Vector2(-1, -1), false);
        if (!rows)
        {
            return;
        }

        foreach (var mod in shown)
        {
            DrawRow(mod);
        }
    }

    private void Legend()
    {
        var items = new[]
        {
            (true, UiKit.Good, Loc.T("Emotes.StateChosen"), Loc.T("Emotes.StateChosenTooltip")),
            (true, UiKit.Accent, Loc.T("Emotes.StateOn"), Loc.T("Emotes.StateOnTooltip")),
            (false, UiKit.Muted, Loc.T("Emotes.StateOff"), Loc.T("Emotes.StateOffTooltip")),
        };
        foreach (var (on, color, label, tooltip) in items)
        {
            ImGui.SameLine(0, 14f * S);
            var height = ImGui.GetFrameHeight();
            DrawSwitch(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos() + new Vector2(0f, height * 0.2f), new Vector2(height * 1.1f, height * 0.6f), on ? 1f : 0f, color);
            ImGui.Dummy(new Vector2(height * 1.1f, height));
            ImGui.SameLine(0, 5f * S);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(on ? color : UiKit.Muted, label);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(tooltip);
            }
        }
    }

    private static void DrawSwitch(ImDrawListPtr drawList, Vector2 pos, Vector2 size, float on, Vector4 color)
    {
        var radius = size.Y / 2f;
        var track = Motion.Mix(new Vector4(1f, 1f, 1f, 0.12f), color with { W = 0.85f }, on);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(track), radius);
        var knobX = pos.X + radius + (size.X - size.Y) * on;
        drawList.AddCircleFilled(new Vector2(knobX, pos.Y + radius), radius - 2.5f * S, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f)), 20);
    }

    private bool Switch(bool on, Vector4 color, Vector2 size)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##switch", size);
        var hovered = ImGui.IsItemHovered();
        var anim = Motion.Towards("esw" + ImGui.GetID("##switch"), on, 14f);
        var trackSize = new Vector2(size.X - 6f * S, size.Y * 0.62f);
        var trackPos = pos + new Vector2(3f * S, (size.Y - trackSize.Y) / 2f);
        DrawSwitch(ImGui.GetWindowDrawList(), trackPos, trackSize, anim, hovered ? color with { W = 1f } : color);
        if (hovered)
        {
            ImGui.GetWindowDrawList().AddRect(trackPos - new Vector2(1f * S), trackPos + trackSize + new Vector2(1f * S), ImGui.GetColorU32(color with { W = 0.6f }), trackSize.Y / 2f + 1f * S);
        }

        return clicked;
    }

    private bool Matches(EmoteMod mod) => search.Length == 0
        || mod.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Config.EmoteCommands.Any(c => string.Equals(c.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase) && c.Command.Contains(search, StringComparison.OrdinalIgnoreCase))
        || mod.Targets.Any(t => t.Emote.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || (t.Emote.Command?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) || (t.Option?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));

    private bool InUse(EmoteMod mod) => Config.EmoteChoices.Values.Any(c => string.Equals(c.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));

    private List<EmoteTarget> Relevant(EmoteMod mod) => mod.Targets.Where(t => sub == null || t.Emote.Key == sub)
        .OrderBy(t => t.Emote.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Option, StringComparer.OrdinalIgnoreCase).ToList();

    private void DrawRow(EmoteMod mod)
    {
        using var id = ImRaii.PushId(mod.Directory);
        var targets = Relevant(mod);
        if (targets.Count == 0)
        {
            return;
        }

        var kind = Emotes.KindOf(mod);
        var keys = targets.Select(t => t.Emote.Key).Distinct().ToList();
        var inUse = keys.Any(k => Config.EmoteChoices.TryGetValue(k, out var c) && string.Equals(c.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));
        var isOn = !inUse && enabled.Contains(mod.Directory) && keys.Any(k => !Config.EmoteChoices.ContainsKey(k));
        var playing = inUse || isOn;
        var chosenTarget = targets.FirstOrDefault(t => IsChosen(mod, t));
        var emote = chosenTarget?.Emote ?? targets[0].Emote;

        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var rowHeight = 46f * S;
        var drawList = ImGui.GetWindowDrawList();
        var hovered = ImGui.IsMouseHoveringRect(pos, pos + new Vector2(width, rowHeight)) && ImGui.IsWindowHovered();
        var h = Motion.Towards("er" + mod.Directory, hovered);
        drawList.AddRectFilled(pos, pos + new Vector2(width, rowHeight), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.03f + 0.03f * h)), 8f * S);
        if (inUse || isOn)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(3f * S, rowHeight), ImGui.GetColorU32((inUse ? UiKit.Good : UiKit.Accent) with { W = 0.8f }), 8f * S, ImDrawFlags.RoundCornersLeft);
        }

        var iconSize = rowHeight - 12f * S;
        var iconPos = pos + new Vector2(10f * S, 6f * S);
        if (emote.Icon != 0 && plugin.GameIcon(emote.Icon) is { } icon)
        {
            drawList.AddImageRounded(icon, iconPos, iconPos + new Vector2(iconSize), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
        }
        else
        {
            drawList.AddRectFilled(iconPos, iconPos + new Vector2(iconSize), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.3f)), 6f * S);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = KindIcon(kind).ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                drawList.AddText(iconPos + (new Vector2(iconSize) - glyphSize) / 2f, ImGui.GetColorU32(UiKit.Muted), glyph);
            }
        }

        var buttonSize = ImGui.GetFrameHeight();
        var useWidth = buttonSize * 1.6f;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var controlsWidth = useWidth + IconButtonsWidth() + spacing * 4f + 10f * S;
        var ownCommand = Emotes.CommandFor(mod.Directory);
        var textX = iconPos.X + iconSize + 10f * S;
        var textRight = pos.X + width - controlsWidth - 8f * S;
        var nameX = textX + Star(mod.Directory, new Vector2(textX, pos.Y + 6f * S));
        UiKit.FitText(drawList, new Vector2(nameX, pos.Y + 6f * S), textRight, ImGui.GetColorU32(ImGuiCol.Text), mod.Name);

        var emoteNames = targets.Select(t => t.Emote.Name).Distinct().ToList();
        var subtitle = emoteNames.Count == 1
            ? emoteNames[0] + (emote.Command != null ? "  " + emote.Command : string.Empty)
            : Loc.T("Emotes.CardMany", emoteNames.Count);
        var subtitleY = pos.Y + 8f * S + ImGui.GetTextLineHeight();
        if (ownCommand != null)
        {
            var badge = ownCommand.Command;
            var badgeSize = ImGui.CalcTextSize(badge) + new Vector2(10f * S, 0f);
            if (textX + badgeSize.X < textRight)
            {
                drawList.AddRectFilled(new Vector2(textX, subtitleY - 1f * S), new Vector2(textX + badgeSize.X, subtitleY + badgeSize.Y + 1f * S), ImGui.GetColorU32(UiKit.Warn with { W = 0.18f }), 4f * S);
                drawList.AddText(new Vector2(textX + 5f * S, subtitleY), ImGui.GetColorU32(UiKit.Warn), badge);
                textX += badgeSize.X + 6f * S;
            }
        }

        UiKit.FitText(drawList, new Vector2(textX, subtitleY), textRight, ImGui.GetColorU32(UiKit.Muted), subtitle);

        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y));
        ImGui.InvisibleButton("##rowHit", new Vector2(MathF.Max(1f, textRight - pos.X), rowHeight));
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(mod.Name + "\n" + Loc.T("Emotes.RowHint"));
        }

        if (ImGui.BeginPopupContextItem("##emoteKindMenu"))
        {
            DrawKindMenu(mod);
            ImGui.EndPopup();
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X + width - controlsWidth, pos.Y + (rowHeight - buttonSize) / 2f));
        if (Switch(playing, inUse ? UiKit.Good : UiKit.Accent, new Vector2(useWidth, buttonSize)))
        {
            if (playing)
            {
                var off = mod.Emotes.Where(e => keys.Contains(e.Key)).ToList();
                drafts.Remove(mod.Directory);
                Report(Emotes.TakeOff(off), Loc.T("Emotes.TakenOff", mod.Name));
            }
            else
            {
                Use(mod, Draft(mod));
            }
        }

        if (ImGui.IsItemHovered())
        {
            var names = sub != null ? emote.Name : string.Join(", ", emoteNames.Take(4));
            ImGui.SetTooltip(inUse ? Loc.T("Emotes.SwitchActive", names) : isOn ? Loc.T("Emotes.SwitchPenumbra", names) : Loc.T("Emotes.SwitchOff", names));
        }

        ImGui.SameLine();
        var draft = Draft(mod);
        var open = ModOptionsEditor.ToggleButton(plugin.Wardrobe, draft, "emote");
        ImGui.SameLine();
        if (ImGuiComponents.IconButton("##penumbra", FontAwesomeIcon.ExternalLinkAlt))
        {
            Emotes.OpenInPenumbra(mod);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.OpenPenumbra"));
        }

        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn, ownCommand != null))
        {
            if (ImGuiComponents.IconButton("##command", FontAwesomeIcon.Terminal))
            {
                OpenCommandPopup(mod, ownCommand, emote);
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(ownCommand != null ? Loc.T("Emotes.Cmd.TooltipSet", ownCommand.Command) : Loc.T("Emotes.Cmd.Tooltip"));
        }

        DrawCommandPopup(mod);
        ImGui.SameLine();
        var previewing = string.Equals(Emotes.PreviewDirectory, mod.Directory, StringComparison.OrdinalIgnoreCase);
        using (ImRaii.Disabled(emote.Command == null))
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn, previewing))
        {
            if (ImGuiComponents.IconButton("##play", previewing ? FontAwesomeIcon.Eye : FontAwesomeIcon.Play))
            {
                if (playing)
                {
                    Emotes.Play(emote);
                }
                else if (Emotes.Preview(mod, emote, Draft(mod)) is { } error)
                {
                    Report(error, string.Empty);
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(emote.Command == null ? Loc.T("Emotes.NoPlay") : previewing ? Loc.T("Emotes.Previewing") : playing ? Loc.T("Emotes.Play", emote.Command) : Loc.T("Emotes.PreviewPlay", emote.Command));
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + rowHeight + 5f * S));
        ImGui.Dummy(Vector2.Zero);
        if (open)
        {
            if (!inUse)
            {
                UiKit.Hint(Loc.T("Emotes.OptionsHint"));
            }

            if (ModOptionsEditor.Draw(plugin.Wardrobe, draft))
            {
                if (inUse)
                {
                    Report(Emotes.UpdateSettings(draft), Loc.T("Emotes.OptionsSaved", mod.Name));
                }
                else
                {
                    Use(mod, draft);
                }
            }

            ImGui.Spacing();
        }
    }

    private readonly Dictionary<string, (WardrobeMod State, long At)> packStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> packOpen = new(StringComparer.OrdinalIgnoreCase);
    private bool packOnlyActive;

    private WardrobeMod PackState(EmoteMod mod)
    {
        var now = Environment.TickCount64;
        if (!packStates.TryGetValue(mod.Directory, out var entry) || now - entry.At > 2000)
        {
            entry = (Emotes.PackState(mod), now);
            packStates[mod.Directory] = entry;
        }

        return entry.State;
    }

    private WardrobeMod PackBase(EmoteMod mod)
    {
        var state = PackState(mod);
        return Emotes.PackChosen(mod) || enabled.Contains(mod.Directory) ? state : Emotes.ClearTargets(mod, state);
    }

    private static FontAwesomeIcon PackIcon(EmoteMod mod) => EmoteService.IsNsfw(mod.Name) || EmoteService.IsNsfw(mod.Directory) ? FontAwesomeIcon.Fire : FontAwesomeIcon.BoxOpen;

    private void DrawPackList(List<EmoteMod> packs)
    {
        if (packs.Count == 0)
        {
            UiKit.Hint(Loc.T("Emotes.Pack.Empty"));
            return;
        }

        foreach (var pack in packs)
        {
            Entry("p" + pack.Directory, sub == pack.Directory, PackIcon(pack), 0, pack.Name, pack.Emotes.Count(), () => sub = pack.Directory);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(pack.Name);
            }

            if (ImGui.BeginPopupContextItem("##packKind" + pack.Directory))
            {
                DrawKindMenu(pack);
                ImGui.EndPopup();
            }
        }
    }

    private static readonly EmotePosition[] Positions = { EmotePosition.Standing, EmotePosition.Sitting, EmotePosition.Ground, EmotePosition.Lying, EmotePosition.Dance, EmotePosition.Emote };
    private readonly Dictionary<string, (string? Path, long At)> photoCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (IReadOnlyDictionary<string, (string[] Options, int Type)>? Groups, long At)> settingsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> entryOpen = new(StringComparer.OrdinalIgnoreCase);
    private int packPosition = -1;
    private WardrobeMod? commandSettings;
    private (EmotePosition Position, int Pose)? currentPose;
    private string? poseFocus;

    private static FontAwesomeIcon PositionIcon(EmotePosition position) => position switch
    {
        EmotePosition.Standing => FontAwesomeIcon.Male,
        EmotePosition.Sitting => FontAwesomeIcon.Chair,
        EmotePosition.Ground => FontAwesomeIcon.Couch,
        EmotePosition.Lying => FontAwesomeIcon.Bed,
        EmotePosition.Dance => FontAwesomeIcon.Music,
        _ => FontAwesomeIcon.Smile,
    };

    private static Vector4 PositionColor(EmotePosition position) => position switch
    {
        EmotePosition.Standing => new Vector4(0.55f, 0.78f, 1f, 1f),
        EmotePosition.Sitting => new Vector4(1f, 0.68f, 0.38f, 1f),
        EmotePosition.Ground => new Vector4(0.98f, 0.86f, 0.42f, 1f),
        EmotePosition.Lying => new Vector4(0.76f, 0.6f, 1f, 1f),
        EmotePosition.Dance => new Vector4(1f, 0.55f, 0.8f, 1f),
        _ => new Vector4(0.6f, 0.9f, 0.75f, 1f),
    };

    private IReadOnlyDictionary<string, (string[] Options, int Type)>? GroupSettings(EmoteMod mod)
    {
        var now = Environment.TickCount64;
        if (!settingsCache.TryGetValue(mod.Directory, out var entry) || now - entry.At > 60000)
        {
            entry = (plugin.Wardrobe.AvailableSettings(mod.Directory, mod.Name), now);
            settingsCache[mod.Directory] = entry;
        }

        return entry.Groups;
    }

    private string PhotoFolder(EmoteMod mod, PackEntry entry)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(mod.Directory + "|" + entry.Id)))[..20];
        return System.IO.Path.Combine(plugin.PluginConfigDirectory, "EmotePhotos", hash);
    }

    private Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? EntryPhoto(EmoteMod mod, PackEntry entry)
    {
        var folder = PhotoFolder(mod, entry);
        var now = Environment.TickCount64;
        if (!photoCache.TryGetValue(folder, out var cached) || now - cached.At > 3000)
        {
            string? path = null;
            try
            {
                if (System.IO.Directory.Exists(folder))
                {
                    path = ModPreviewScanner.FindPreviewImage(folder);
                }
            }
            catch (Exception)
            {
            }

            cached = (path, now);
            photoCache[folder] = cached;
        }

        var texture = cached.Path != null ? plugin.PreviewTextureCache.GetOrLoad(cached.Path) : null;
        return texture is { Width: > 0, Height: > 0 } ? texture : null;
    }

    private void TakePhoto(EmoteMod mod, PackEntry entry, EmoteInfo? emote = null)
    {
        if (plugin.Screenshots.Pending || plugin.ObjectTable.LocalPlayer == null)
        {
            return;
        }

        emote ??= entry.Emotes.FirstOrDefault(e => e.Command != null);
        if (emote?.Command == null)
        {
            setStatus(Loc.T("Emotes.NoPlay"), true);
            return;
        }

        if (Emotes.Preview(mod, emote, Emotes.EntryOn(mod, PackBase(mod), entry)) is { } error)
        {
            Report(error, string.Empty);
            return;
        }

        var folder = PhotoFolder(mod, entry);
        setStatus(Loc.T("Emotes.Photo.Wait"), false);
        plugin.Screenshots.Request(4, bitmap =>
        {
            if (bitmap == null)
            {
                setStatus(Loc.T("Outfit.ShotFailed"), true);
                return;
            }

            try
            {
                PreviewImageService.ReplacePreview(bitmap, folder);
                photoCache.Remove(folder);
                setStatus(Loc.T("Emotes.Photo.Saved", entry.Title), false);
            }
            catch (Exception)
            {
                setStatus(Loc.T("Outfit.ShotFailed"), true);
            }
            finally
            {
                bitmap.Dispose();
            }
        });
    }

    private void DeletePhoto(EmoteMod mod, PackEntry entry)
    {
        var folder = PhotoFolder(mod, entry);
        try
        {
            if (System.IO.Directory.Exists(folder))
            {
                System.IO.Directory.Delete(folder, true);
            }
        }
        catch (Exception)
        {
        }

        photoCache.Remove(folder);
    }

    private bool onlyFavorites;

    private static string ShortName(EmoteInfo emote)
    {
        if (emote.Kind != EmoteKind.Idle)
        {
            return emote.Name;
        }

        var position = Loc.T("Emotes.Pos." + EmoteService.PositionOf(emote));
        return emote.Key == "idle" ? Loc.T("Emotes.Pose.Default", position) : EmoteService.RequiredPose(emote) is { } pose ? Loc.T("Emotes.Pose.Short", pose, position) : emote.Name;
    }

    private static string EntryKey(EmoteMod mod, PackEntry entry) => mod.Directory + "|" + entry.Id;

    private bool IsFavorite(string key) => Config.EmoteFavorites.Contains(key, StringComparer.OrdinalIgnoreCase);

    private void ToggleFavorite(string key)
    {
        if (Config.EmoteFavorites.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            Config.EmoteFavorites.Add(key);
        }

        plugin.SaveConfiguration();
    }

    private bool onlyCommands;

    private bool HasCommand(EmoteMod mod) => Config.EmoteCommands.Any(c => string.Equals(c.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));

    private bool HasCommand(EmoteMod mod, PackEntry entry) => Config.EmoteCommands.Any(c => string.Equals(c.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)
        && entry.Targets.Any(t => t.Emote.Key == c.EmoteKey && t.Group == c.Group && t.Option == c.Option));

    private void FavoritesToggle()
    {
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn, onlyFavorites))
        {
            ImGui.Checkbox(Loc.T("Emotes.Fav.Only"), ref onlyFavorites);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.Fav.OnlyTooltip"));
        }

        ImGui.SameLine(0, 14f * S);
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn, onlyCommands))
        {
            ImGui.Checkbox(Loc.T("Emotes.Cmd.Only"), ref onlyCommands);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.Cmd.OnlyTooltip"));
        }
    }

    private string commandSearch = string.Empty;

    private void DrawCommandsView()
    {
        UiKit.Hint(Loc.T("Emotes.Cmd.ViewHint"));
        ImGui.SetNextItemWidth(MathF.Min(300f * S, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##commandSearch", Loc.T("Emotes.Cmd.Search"), ref commandSearch, 80);
        ImGui.Spacing();
        if (Config.EmoteCommands.Count == 0)
        {
            UiKit.Hint(Loc.T("Emotes.Cmd.None"));
            return;
        }

        var emotes = Emotes.Mods.SelectMany(m => m.Emotes).DistinctBy(e => e.Key).ToDictionary(e => e.Key);
        var query = commandSearch.Trim();
        var list = Config.EmoteCommands
            .Where(c => query.Length == 0 || c.Command.Contains(query, StringComparison.OrdinalIgnoreCase) || c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (c.Option?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) || (emotes.GetValueOrDefault(c.EmoteKey)?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(c => c.Command, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var command in list)
        {
            DrawCommandCard(command, emotes.GetValueOrDefault(command.EmoteKey));
        }
    }

    private void DrawCommandCard(EmoteCommand command, EmoteInfo? emote)
    {
        using var id = ImRaii.PushId("card" + command.Command);
        var mod = Emotes.Mods.Find(m => string.Equals(m.Directory, command.Directory, StringComparison.OrdinalIgnoreCase));
        var registered = Emotes.IsRegistered(command.Command);
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = 50f * S;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.035f)), 8f * S);
        drawList.AddRectFilled(pos, pos + new Vector2(3f * S, height), ImGui.GetColorU32((registered ? UiKit.Warn : UiKit.Bad) with { W = 0.85f }), 8f * S, ImDrawFlags.RoundCornersLeft);

        var badge = command.Command;
        var badgeSize = ImGui.CalcTextSize(badge) + new Vector2(12f * S, 6f * S);
        var badgePos = pos + new Vector2(12f * S, (height - badgeSize.Y) / 2f);
        drawList.AddRectFilled(badgePos, badgePos + badgeSize, ImGui.GetColorU32((registered ? UiKit.Warn : UiKit.Bad) with { W = 0.18f }), 5f * S);
        drawList.AddText(badgePos + new Vector2(6f * S, 3f * S), ImGui.GetColorU32(registered ? UiKit.Warn : UiKit.Bad), badge);

        var buttons = IconWidth(FontAwesomeIcon.Play) + IconWidth(FontAwesomeIcon.Search) + IconWidth(FontAwesomeIcon.Trash) + ImGui.GetStyle().ItemSpacing.X * 3f + 10f * S;
        var x = MathF.Max(badgePos.X + badgeSize.X + 12f * S, pos.X + 150f * S);
        var right = pos.X + width - buttons - 8f * S;
        var title = command.Option ?? command.Name;
        UiKit.FitText(drawList, new Vector2(x, pos.Y + 7f * S), right, ImGui.GetColorU32(mod == null ? ImGuiCol.TextDisabled : ImGuiCol.Text), title);
        var line2Y = pos.Y + 11f * S + ImGui.GetTextLineHeight();
        if (emote != null)
        {
            var position = EmoteService.PositionOf(emote);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                drawList.AddText(new Vector2(x, line2Y), ImGui.GetColorU32(PositionColor(position)), PositionIcon(position).ToIconString());
            }

            x += 20f * S;
        }

        var detail = (emote?.Name ?? command.EmoteKey) + (command.Option != null ? "  ·  " + command.Name : string.Empty) + (mod == null ? "  ·  " + Loc.T("Emotes.Cmd.ModMissing") : string.Empty);
        UiKit.FitText(drawList, new Vector2(x, line2Y), right, ImGui.GetColorU32(UiKit.Muted), detail);

        ImGui.SetCursorScreenPos(new Vector2(pos.X + width - buttons, pos.Y + (height - ImGui.GetFrameHeight()) / 2f));
        using (ImRaii.Disabled(mod == null))
        {
            if (ImGuiComponents.IconButton("##run", FontAwesomeIcon.Play))
            {
                Emotes.Run(command);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Emotes.Hit.Run", command.Command));
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(mod == null))
        {
            if (ImGuiComponents.IconButton("##show", FontAwesomeIcon.Search))
            {
                JumpTo(command);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Emotes.Hit.Show"));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton("##remove", FontAwesomeIcon.Trash))
        {
            Emotes.RemoveCommand(command);
            Report(null, Loc.T("Emotes.Cmd.Removed", command.Command));
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(registered ? Loc.T("Emotes.Cmd.Remove") : Loc.T("Emotes.Cmd.NotRegistered"));
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + height + 5f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private float Star(string key, Vector2 at)
    {
        var size = ImGui.GetTextLineHeight();
        var favorite = IsFavorite(key);
        var restore = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(at);
        if (ImGui.InvisibleButton("##star", new Vector2(size)))
        {
            ToggleFavorite(key);
            favorite = !favorite;
        }

        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetTooltip(favorite ? Loc.T("Emotes.Fav.Remove") : Loc.T("Emotes.Fav.Add"));
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.Star.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            var scale = size / MathF.Max(glyphSize.Y, 1f) * 0.85f;
            var color = favorite ? UiKit.Warn : UiKit.Muted with { W = hovered ? 0.9f : 0.3f };
            ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, ImGui.GetFontSize() * scale, at + (new Vector2(size) - glyphSize * scale) / 2f, ImGui.GetColorU32(color), glyph);
        }

        ImGui.SetCursorScreenPos(restore);
        return size + 5f * S;
    }

    private void DrawCommandHits()
    {
        var query = search.Trim();
        if (query.Length < 2 || query[0] != '/')
        {
            return;
        }

        var hits = Config.EmoteCommands.Where(c => c.Command.Contains(query, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Command, StringComparer.OrdinalIgnoreCase).ToList();
        if (hits.Count == 0)
        {
            return;
        }

        var emotes = Emotes.Mods.SelectMany(m => m.Emotes).DistinctBy(e => e.Key).ToDictionary(e => e.Key);
        foreach (var hit in hits)
        {
            using var id = ImRaii.PushId("hit" + hit.Command);
            var emoteName = emotes.GetValueOrDefault(hit.EmoteKey)?.Name ?? hit.EmoteKey;
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Warn, hit.Command);
            ImGui.SameLine();
            ImGui.TextDisabled("→");
            ImGui.SameLine();
            var detail = (hit.Option ?? hit.Name) + "  ·  " + emoteName + (hit.Option != null ? "  ·  " + hit.Name : string.Empty);
            var buttons = IconWidth(FontAwesomeIcon.Play) + IconWidth(FontAwesomeIcon.Search) + ImGui.GetStyle().ItemSpacing.X * 2f;
            UiKit.FitText(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos() + new Vector2(0f, ImGui.GetStyle().FramePadding.Y), ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - buttons - 6f * S, ImGui.GetColorU32(ImGuiCol.Text), detail);
            ImGui.SameLine(ImGui.GetContentRegionMax().X - buttons + ImGui.GetStyle().ItemSpacing.X);
            if (ImGuiComponents.IconButton("##hitPlay", FontAwesomeIcon.Play))
            {
                Emotes.Run(hit);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Emotes.Hit.Run", hit.Command));
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton("##hitShow", FontAwesomeIcon.Search))
            {
                JumpTo(hit);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Emotes.Hit.Show"));
            }
        }

        ImGui.Separator();
        ImGui.Spacing();
    }

    private void JumpTo(EmoteCommand command)
    {
        if (Emotes.Mods.Find(m => string.Equals(m.Directory, command.Directory, StringComparison.OrdinalIgnoreCase)) is not { } mod)
        {
            return;
        }

        var kind = Emotes.KindOf(mod);
        view = (int)kind;
        packPosition = -1;
        if (kind == EmoteKind.Pack)
        {
            sub = mod.Directory;
            search = command.Option ?? command.Group ?? string.Empty;
        }
        else
        {
            sub = mod.Targets.Any(t => t.Emote.Key == command.EmoteKey) ? command.EmoteKey : null;
            search = mod.Name;
        }
    }

    private bool EntryActive(EmoteMod mod, PackEntry entry, WardrobeMod state, bool penumbra) => entry.Targets.Any(t => Emotes.TargetActive(mod, t, state, penumbra));

    private bool EntryMatches(EmoteMod mod, PackEntry entry)
    {
        if (packPosition >= 0 && !entry.Emotes.Any(e => (int)EmoteService.PositionOf(e) == packPosition))
        {
            return false;
        }

        if (search.Length == 0)
        {
            return true;
        }

        if (Config.EmoteCommands.Any(c => string.Equals(c.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase) && c.Command.Contains(search, StringComparison.OrdinalIgnoreCase)
            && entry.Targets.Any(t => t.Emote.Key == c.EmoteKey && t.Group == c.Group && t.Option == c.Option)))
        {
            return true;
        }

        if (entry.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || entry.Section.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (entry.Group?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || entry.Emotes.Any(e => e.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || (e.Command?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            return true;
        }

        return !entry.IsList && entry.Group != null && GroupSettings(mod) is { } groups && groups.TryGetValue(entry.Group, out var info)
            && info.Options.Any(o => o.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    private bool Chip(string id, FontAwesomeIcon icon, string label, bool active, Vector4 color)
    {
        var padding = 8f * S;
        string glyph;
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            glyph = icon.ToIconString();
            glyphSize = ImGui.CalcTextSize(glyph);
        }

        var textSize = ImGui.CalcTextSize(label);
        var height = ImGui.GetFrameHeight();
        var width = padding * 2f + glyphSize.X + 6f * S + textSize.X;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var fill = active ? 0.28f : hovered ? 0.14f : 0.06f;
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32((active ? color : new Vector4(1f, 1f, 1f, 1f)) with { W = fill }), height / 2f);
        if (active)
        {
            drawList.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(color with { W = 0.7f }), height / 2f);
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            drawList.AddText(new Vector2(pos.X + padding, pos.Y + (height - glyphSize.Y) / 2f), ImGui.GetColorU32(color), glyph);
        }

        drawList.AddText(new Vector2(pos.X + padding + glyphSize.X + 6f * S, pos.Y + (height - textSize.Y) / 2f), ImGui.GetColorU32(active ? ImGuiCol.Text : ImGuiCol.TextDisabled), label);
        return clicked;
    }

    private void DrawPack(EmoteMod mod)
    {
        using var id = ImRaii.PushId("pack" + mod.Directory);
        currentPose = Emotes.CurrentPose();
        var state = PackState(mod);
        var penumbra = enabled.Contains(mod.Directory);
        var chosen = Emotes.PackChosen(mod);
        var entries = Emotes.PackEntries(mod);
        var activeEntries = entries.Count(e => e.Group != null && EntryActive(mod, e, state, penumbra));
        var playing = mod.Targets.Any(t => Emotes.TargetActive(mod, t, state, penumbra));
        var color = chosen ? UiKit.Good : UiKit.Accent;

        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var cardHeight = 62f * S;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + new Vector2(width, cardHeight), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.05f)), 10f * S);
        if (playing)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(4f * S, cardHeight), ImGui.GetColorU32(color with { W = 0.85f }), 10f * S, ImDrawFlags.RoundCornersLeft);
        }

        var iconSize = cardHeight - 16f * S;
        var iconPos = pos + new Vector2(12f * S, 8f * S);
        drawList.AddRectFilled(iconPos, iconPos + new Vector2(iconSize), ImGui.GetColorU32((playing ? color : UiKit.Muted) with { W = 0.18f }), 8f * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = PackIcon(mod).ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            drawList.AddText(iconPos + (new Vector2(iconSize) - glyphSize) / 2f, ImGui.GetColorU32(playing ? color : UiKit.Muted), glyph);
        }

        var buttonSize = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var switchWidth = buttonSize * 1.6f;
        var controls = switchWidth + IconWidth(FontAwesomeIcon.SlidersH, FontAwesomeIcon.ChevronUp) + IconWidth(FontAwesomeIcon.ExternalLinkAlt) + spacing * 2f + 12f * S;
        var textX = iconPos.X + iconSize + 12f * S;
        var textRight = pos.X + width - controls - 8f * S;
        UiKit.FitText(drawList, new Vector2(textX, pos.Y + 11f * S), textRight, ImGui.GetColorU32(ImGuiCol.Text), mod.Name);
        var summary = Loc.T("Emotes.Pack.Summary", entries.Count(e => e.Group != null), entries.Select(e => e.Section).Distinct().Count(), activeEntries);
        UiKit.FitText(drawList, new Vector2(textX, pos.Y + 15f * S + ImGui.GetTextLineHeight()), textRight, ImGui.GetColorU32(playing ? color : UiKit.Muted), summary);

        ImGui.SetCursorScreenPos(new Vector2(pos.X + width - controls, pos.Y + (cardHeight - buttonSize) / 2f));
        if (Switch(playing, color, new Vector2(switchWidth, buttonSize)))
        {
            if (playing)
            {
                PackReport(Emotes.PackOff(mod, penumbra), Loc.T("Emotes.TakenOff", mod.Name));
            }
            else if (!mod.Targets.Any(t => EmoteService.OptionOn(state, t)))
            {
                setStatus(Loc.T("Emotes.Pack.PickFirst"), true);
            }
            else
            {
                PackReport(Emotes.SetPack(mod, state, penumbra), Loc.T("Emotes.Pack.On", mod.Name));
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(playing ? Loc.T("Emotes.Pack.SwitchOn") : Loc.T("Emotes.Pack.SwitchOff"));
        }

        ImGui.SameLine();
        var optionsOpen = ModOptionsEditor.ToggleButton(plugin.Wardrobe, state, "pack");
        ImGui.SameLine();
        if (ImGuiComponents.IconButton("##penumbra", FontAwesomeIcon.ExternalLinkAlt))
        {
            Emotes.OpenInPenumbra(mod);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.OpenPenumbra"));
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + cardHeight + 6f * S));
        ImGui.Dummy(Vector2.Zero);
        if (optionsOpen)
        {
            UiKit.Hint(Loc.T("Emotes.Pack.OptionsHint"));
            if (ModOptionsEditor.Draw(plugin.Wardrobe, state))
            {
                PackReport(Emotes.SetPack(mod, state, penumbra), Loc.T("Emotes.OptionsSaved", mod.Name));
            }
        }

        ImGui.SetNextItemWidth(MathF.Min(300f * S, ImGui.GetContentRegionAvail().X * 0.6f));
        ImGui.InputTextWithHint("##packSearch", Loc.T("Emotes.Pack.Search"), ref search, 80);
        ImGui.SameLine(0, 14f * S);
        ImGui.Checkbox(Loc.T("Emotes.Pack.OnlyActive"), ref packOnlyActive);
        ImGui.SameLine(0, 14f * S);
        FavoritesToggle();
        if (currentPose is { } pose)
        {
            ImGui.SameLine(0, 18f * S);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(PositionColor(pose.Position), PositionIcon(pose.Position).ToIconString());
            }

            ImGui.SameLine(0, 6f * S);
            ImGui.TextColored(UiKit.Muted, Emotes.PoseTargetActive
                ? Loc.T("Emotes.Pose.Seeking")
                : Loc.T("Emotes.Pose.Current", Loc.T("Emotes.Pos." + pose.Position), EmoteService.DisplayPose(pose.Position, pose.Pose)));
        }

        var present = Positions.Select(p => (Position: p, Count: entries.Count(e => e.Emotes.Any(x => EmoteService.PositionOf(x) == p)))).Where(p => p.Count > 0).ToList();
        if (Chip("##posAll", FontAwesomeIcon.LayerGroup, Loc.T("Emotes.All"), packPosition < 0, UiKit.Accent))
        {
            packPosition = -1;
        }

        foreach (var (position, count) in present)
        {
            var label = Loc.T("Emotes.Pos." + position) + "  " + count;
            if (ImGui.GetContentRegionAvail().X > ImGui.CalcTextSize(label).X + 50f * S)
            {
                ImGui.SameLine(0, 6f * S);
            }

            if (Chip("##pos" + position, PositionIcon(position), label, packPosition == (int)position, PositionColor(position)))
            {
                packPosition = packPosition == (int)position ? -1 : (int)position;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Emotes.Pos." + position + ".Tooltip"));
            }
        }

        ImGui.Spacing();
        using var rows = ImRaii.Child("##packRows", new Vector2(-1, -1), false);
        if (!rows)
        {
            return;
        }

        DrawCommandHits();
        var shown = entries.Where(e => EntryMatches(mod, e) && (!packOnlyActive || EntryActive(mod, e, state, penumbra)) && (!onlyFavorites || IsFavorite(EntryKey(mod, e))) && (!onlyCommands || HasCommand(mod, e))).ToList();
        if (shown.Count == 0)
        {
            UiKit.Hint(Loc.T("Emotes.Empty"));
            return;
        }

        var favorites = shown.Where(e => IsFavorite(EntryKey(mod, e))).ToList();
        if (favorites.Count > 0)
        {
            var favKey = mod.Directory + "|§★";
            var favOpen = !packOpen.Contains(favKey + "|closed");
            if (DrawSectionHeader(favKey, "★  " + Loc.T("Emotes.Fav.Section"), favorites.Count, favorites.Count(e => EntryActive(mod, e, state, penumbra)), favOpen, UiKit.Warn))
            {
                if (!packOpen.Remove(favKey + "|closed"))
                {
                    packOpen.Add(favKey + "|closed");
                }
            }

            if (favOpen)
            {
                using var favId = ImRaii.PushId("favorites");
                foreach (var entry in favorites)
                {
                    DrawEntry(mod, entry, state, penumbra, color);
                }

                ImGui.Spacing();
            }

            if (onlyFavorites)
            {
                return;
            }
        }

        var sections = shown.GroupBy(e => e.Section).ToList();
        var forceOpen = search.Length > 0 || packOnlyActive || onlyCommands || packPosition >= 0 || sections.Count == 1;
        foreach (var section in sections)
        {
            var key = mod.Directory + "|§" + section.Key;
            var list = section.ToList();
            var activeCount = list.Count(e => EntryActive(mod, e, state, penumbra));
            var open = forceOpen || packOpen.Contains(key);
            if (DrawSectionHeader(key, section.Key, list.Count, activeCount, open, color))
            {
                if (!packOpen.Remove(key))
                {
                    packOpen.Add(key);
                }
            }

            if (!open)
            {
                continue;
            }

            foreach (var entry in list)
            {
                DrawEntry(mod, entry, state, penumbra, color);
            }

            ImGui.Spacing();
        }
    }

    private bool DrawSectionHeader(string key, string title, int count, int activeCount, bool open, Vector4 color)
    {
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = 30f * S;
        var clicked = ImGui.InvisibleButton("##section" + key, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var h = Motion.Towards("ps" + key, hovered);
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.05f + 0.04f * h)), 7f * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var chevron = (open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight).ToIconString();
            var size = ImGui.CalcTextSize(chevron);
            drawList.AddText(new Vector2(pos.X + 9f * S, pos.Y + (height - size.Y) / 2f), ImGui.GetColorU32(UiKit.Muted), chevron);
        }

        var y = pos.Y + (height - ImGui.GetTextLineHeight()) / 2f;
        var right = activeCount > 0 ? Loc.T("Emotes.Pack.SectionCount", count, activeCount) : count.ToString();
        var rightWidth = ImGui.CalcTextSize(right).X;
        UiKit.FitText(drawList, new Vector2(pos.X + 28f * S, y), pos.X + width - rightWidth - 20f * S, ImGui.GetColorU32(ImGuiCol.Text), title);
        drawList.AddText(new Vector2(pos.X + width - rightWidth - 10f * S, y), ImGui.GetColorU32(activeCount > 0 ? color : UiKit.Muted), right);
        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + height + 4f * S));
        ImGui.Dummy(Vector2.Zero);
        return clicked;
    }

    private void DrawEntry(EmoteMod mod, PackEntry entry, WardrobeMod state, bool penumbra, Vector4 color)
    {
        using var id = ImRaii.PushId(entry.Id);
        var active = EntryActive(mod, entry, state, penumbra);
        var isBase = entry.Group == null;
        var commandChoices = entry.Targets.Where(t => t.Emote.Command != null).DistinctBy(t => t.Emote.Key)
            .OrderBy(t => (int)EmoteService.PositionOf(t.Emote)).ThenBy(t => EmoteService.RequiredPose(t.Emote) ?? 0).ThenBy(t => t.Emote.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var entryCommands = commandChoices.Select(t => (Target: t, Command: Emotes.CommandFor(mod.Directory, t))).Where(x => x.Command != null).ToList();
        var commandTarget = entryCommands.FirstOrDefault().Target ?? commandChoices.FirstOrDefault();
        var command = entryCommands.FirstOrDefault().Command;
        var commandBadge = entryCommands.Count > 0 ? string.Join("  ", entryCommands.Select(x => x.Command!.Command)) : null;
        var playable = commandChoices.FirstOrDefault()?.Emote;
        var groups = GroupSettings(mod);
        var hasSub = !entry.IsList && entry.Group != null && groups != null && groups.TryGetValue(entry.Group, out var subInfo) && subInfo.Options.Length > 1;
        var openKey = mod.Directory + "|" + entry.Id;

        var indent = 12f * S;
        var start = ImGui.GetCursorScreenPos();
        var pos = start + new Vector2(indent, 0f);
        var width = ImGui.GetContentRegionAvail().X - indent;
        var height = 60f * S;
        var drawList = ImGui.GetWindowDrawList();
        var hovered = ImGui.IsMouseHoveringRect(pos, pos + new Vector2(width, height)) && ImGui.IsWindowHovered();
        var h = Motion.Towards("pe" + openKey, hovered);
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.025f + 0.03f * h)), 8f * S);
        if (active)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(3f * S, height), ImGui.GetColorU32(color with { W = 0.85f }), 8f * S, ImDrawFlags.RoundCornersLeft);
        }

        var thumb = height - 10f * S;
        var thumbPos = pos + new Vector2(8f * S, 5f * S);
        var photo = EntryPhoto(mod, entry);
        ImGui.SetCursorScreenPos(thumbPos);
        var thumbClicked = ImGui.InvisibleButton("##thumb", new Vector2(thumb));
        var thumbHovered = ImGui.IsItemHovered();
        if (photo != null)
        {
            DrawCover(drawList, photo, thumbPos, thumbPos + new Vector2(thumb), 6f * S);
        }
        else
        {
            drawList.AddRectFilled(thumbPos, thumbPos + new Vector2(thumb), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, thumbHovered ? 0.4f : 0.25f)), 6f * S);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.Camera.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                drawList.AddText(thumbPos + (new Vector2(thumb) - glyphSize) / 2f, ImGui.GetColorU32(thumbHovered ? UiKit.Accent : UiKit.Muted with { W = 0.6f }), glyph);
            }
        }

        if (thumbClicked && playable != null)
        {
            poseFocus = openKey;
            TakePhoto(mod, entry);
        }

        if (thumbHovered)
        {
            if (photo != null)
            {
                ImGui.BeginTooltip();
                var big = 260f * S;
                var aspect = (float)photo.Width / photo.Height;
                ImGui.Image(photo.Handle, aspect >= 1f ? new Vector2(big, big / aspect) : new Vector2(big * aspect, big));
                ImGui.TextDisabled(Loc.T("Emotes.Photo.Retake"));
                ImGui.EndTooltip();
            }
            else
            {
                ImGui.SetTooltip(playable != null ? Loc.T("Emotes.Photo.Take") : Loc.T("Emotes.NoPlay"));
            }
        }

        if (photo != null && ImGui.BeginPopupContextItem("##thumbMenu"))
        {
            if (ImGui.Selectable(Loc.T("Emotes.Photo.RetakeMenu")))
            {
                TakePhoto(mod, entry);
            }

            if (ImGui.Selectable(Loc.T("Emotes.Photo.Delete")))
            {
                DeletePhoto(mod, entry);
            }

            ImGui.EndPopup();
        }

        var buttonSize = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var switchWidth = buttonSize * 1.6f;
        var controls = switchWidth + IconWidth(FontAwesomeIcon.Play) + IconWidth(FontAwesomeIcon.Terminal) + (hasSub ? IconWidth(FontAwesomeIcon.SlidersH, FontAwesomeIcon.ChevronUp) + spacing : 0f) + spacing * 2f + 8f * S;
        var x = thumbPos.X + thumb + 10f * S;
        var right = pos.X + width - controls - 8f * S;
        var titleY = pos.Y + 7f * S;
        if (commandBadge != null)
        {
            var badgeSize = ImGui.CalcTextSize(commandBadge) + new Vector2(10f * S, 0f);
            if (x + badgeSize.X < right)
            {
                drawList.AddRectFilled(new Vector2(x, titleY - 1f * S), new Vector2(x + badgeSize.X, titleY + badgeSize.Y + 1f * S), ImGui.GetColorU32(UiKit.Warn with { W = 0.18f }), 4f * S);
                drawList.AddText(new Vector2(x + 5f * S, titleY), ImGui.GetColorU32(UiKit.Warn), commandBadge);
                x += badgeSize.X + 8f * S;
            }
        }

        x += Star(EntryKey(mod, entry), new Vector2(x, titleY));
        UiKit.FitText(drawList, new Vector2(x, titleY), right, ImGui.GetColorU32(active ? ImGuiCol.Text : ImGuiCol.TextDisabled), entry.Title);
        if (ImGui.IsMouseHoveringRect(new Vector2(x, titleY), new Vector2(right, titleY + ImGui.GetTextLineHeight())) && ImGui.IsWindowHovered())
        {
            ImGui.SetTooltip(entry.Title + (entry.Group != null && entry.Group != entry.Title ? "\n" + entry.Group : string.Empty));
        }

        var chipX = thumbPos.X + thumb + 10f * S;
        var chipY = pos.Y + height - ImGui.GetFrameHeight() - 6f * S;
        ImGui.SetCursorScreenPos(new Vector2(chipX, chipY));
        foreach (var emote in entry.Emotes.OrderBy(e => (int)EmoteService.PositionOf(e)).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var position = EmoteService.PositionOf(emote);
            var label = ShortName(emote);
            var required = EmoteService.RequiredPose(emote);
            var here = required != null && poseFocus == openKey && currentPose is { } now && now.Position == position;
            var matched = here && currentPose!.Value.Pose == required;
            if (here && !matched)
            {
                label += "  ·  " + Loc.T("Emotes.Pose.Now", EmoteService.DisplayPose(position, currentPose!.Value.Pose));
            }

            var chipWidth = ImGui.CalcTextSize(label).X + 40f * S;
            if (ImGui.GetCursorScreenPos().X + chipWidth > right)
            {
                break;
            }

            if (Chip("##chip" + emote.Key, matched ? FontAwesomeIcon.CheckCircle : PositionIcon(position), label, here, matched ? UiKit.Good : here ? UiKit.Warn : PositionColor(position)) && emote.Command != null)
            {
                poseFocus = openKey;
                if (active)
                {
                    Emotes.Play(emote);
                }
                else if (Emotes.Preview(mod, emote, Emotes.EntryOn(mod, PackBase(mod), entry)) is { } error)
                {
                    Report(error, string.Empty);
                }
            }

            if (ImGui.IsItemHovered())
            {
                var tip = Loc.T("Emotes.Pos." + position) + ": " + emote.Name + (emote.Command != null && emote.Command != "/cpose" ? "  " + emote.Command : string.Empty);
                if (matched)
                {
                    tip += "\n" + Loc.T("Emotes.Pose.Matched");
                }
                else if (here)
                {
                    tip += "\n" + Loc.T("Emotes.Pose.Wrong", EmoteService.DisplayPose(position, currentPose!.Value.Pose), EmoteService.DisplayPose(position, required!.Value));
                }
                else if (required != null)
                {
                    tip += "\n" + Loc.T("Emotes.Pose.Auto");
                }

                if (entryCommands.Find(x => x.Target.Emote.Key == emote.Key).Command is { } chipCommand)
                {
                    tip += "\n" + Loc.T("Emotes.Cmd.OnPose", chipCommand.Command);
                }

                ImGui.SetTooltip(tip + (emote.Command != null ? "\n" + Loc.T("Emotes.Pos.ClickPlay") : string.Empty));
            }

            ImGui.SameLine(0, 5f * S);
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X + width - controls, pos.Y + (height - buttonSize) / 2f));
        using (ImRaii.Disabled(isBase))
        {
            if (Switch(active, color, new Vector2(switchWidth, buttonSize)) && !isBase)
            {
                var next = active ? Emotes.EntryOff(mod, state, entry) : Emotes.EntryOn(mod, PackBase(mod), entry);
                PackReport(Emotes.SetPack(mod, next, penumbra), active ? Loc.T("Emotes.Pack.EntryOff", entry.Title) : Loc.T("Emotes.Pack.EntryOn", entry.Title));
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(isBase ? Loc.T("Emotes.Pack.BaseTooltip") : active ? Loc.T("Emotes.Pack.EntryOnTooltip") : entry.IsList ? Loc.T("Emotes.Pack.EntryOffListTooltip") : Loc.T("Emotes.Pack.EntryOffTooltip"));
        }

        if (hasSub)
        {
            ImGui.SameLine();
            var subOpen = entryOpen.Contains(openKey);
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent, subOpen))
            {
                if (ImGuiComponents.IconButton("##sub", subOpen ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.SlidersH))
                {
                    if (!entryOpen.Remove(openKey))
                    {
                        entryOpen.Add(openKey);
                    }
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Emotes.Pack.SubTooltip"));
            }
        }

        ImGui.SameLine();
        var previewing = string.Equals(Emotes.PreviewDirectory, mod.Directory, StringComparison.OrdinalIgnoreCase);
        using (ImRaii.Disabled(playable == null))
        {
            if (ImGuiComponents.IconButton("##play", FontAwesomeIcon.Play) && playable != null)
            {
                poseFocus = openKey;
                if (active)
                {
                    Emotes.Play(playable);
                }
                else if (Emotes.Preview(mod, playable, Emotes.EntryOn(mod, PackBase(mod), entry)) is { } error)
                {
                    Report(error, string.Empty);
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(playable == null ? Loc.T("Emotes.NoPlay") : previewing ? Loc.T("Emotes.Previewing") : active ? Loc.T("Emotes.Play", playable.Command!) : Loc.T("Emotes.PreviewPlay", playable.Command!));
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(commandTarget == null))
        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn, command != null))
        {
            if (ImGuiComponents.IconButton("##command", FontAwesomeIcon.Terminal) && commandTarget != null)
            {
                OpenCommandPopup(mod, command, commandTarget.Emote, commandTarget, Emotes.EntryOn(mod, PackBase(mod), entry), commandChoices);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(commandTarget == null ? Loc.T("Emotes.NoPlay") : commandBadge != null ? Loc.T("Emotes.Cmd.TooltipSet", commandBadge) : Loc.T("Emotes.Cmd.Tooltip"));
        }

        DrawCommandPopup(mod);
        ImGui.SetCursorScreenPos(new Vector2(start.X, pos.Y + height + 4f * S));
        ImGui.Dummy(Vector2.Zero);

        if (hasSub && entryOpen.Contains(openKey) && groups != null && groups.TryGetValue(entry.Group!, out var info))
        {
            DrawEntryOptions(mod, entry, info, state, penumbra);
        }
    }

    private void DrawEntryOptions(EmoteMod mod, PackEntry entry, (string[] Options, int Type) info, WardrobeMod state, bool penumbra)
    {
        using var indent = ImRaii.PushIndent(80f * S);
        var group = entry.Group!;
        var edit = Emotes.PackChosen(mod) || penumbra ? state : PackBase(mod);
        var chosen = edit.Settings.TryGetValue(group, out var list) ? list : new List<string>();
        var animated = entry.Targets.Where(t => t.Option != null).Select(t => t.Option!).ToHashSet();
        if (info.Type == 0)
        {
            var current = chosen.FirstOrDefault(info.Options.Contains) ?? info.Options[0];
            ImGui.SetNextItemWidth(MathF.Min(360f * S, ImGui.GetContentRegionAvail().X));
            using var combo = ImRaii.Combo("##subCombo", current);
            if (combo)
            {
                foreach (var option in info.Options)
                {
                    if (ImGui.Selectable(option + (animated.Contains(option) ? "  (Animation)" : string.Empty), option == current) && option != current)
                    {
                        var next = new WardrobeMod { Directory = edit.Directory, Name = edit.Name, Priority = edit.Priority, Settings = edit.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) };
                        next.Settings[group] = new List<string> { option };
                        PackReport(Emotes.SetPack(mod, next, penumbra), Loc.T("Emotes.OptionsSaved", entry.Title));
                    }
                }
            }
        }
        else
        {
            var lineStart = ImGui.GetCursorPosX();
            var avail = ImGui.GetContentRegionAvail().X;
            var used = 0f;
            foreach (var option in info.Options)
            {
                var on = chosen.Contains(option);
                var itemWidth = ImGui.CalcTextSize(option).X + ImGui.GetFrameHeight() + 24f * S;
                if (used > 0f && used + itemWidth < avail)
                {
                    ImGui.SameLine(lineStart + used);
                }
                else
                {
                    used = 0f;
                }

                using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent, animated.Contains(option)))
                {
                    if (ImGui.Checkbox(option + "##sub" + option, ref on))
                    {
                        var next = new WardrobeMod { Directory = edit.Directory, Name = edit.Name, Priority = edit.Priority, Settings = edit.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) };
                        next.Settings[group] = info.Options.Where(o => o == option ? on : chosen.Contains(o)).ToList();
                        PackReport(Emotes.SetPack(mod, next, penumbra), Loc.T("Emotes.OptionsSaved", entry.Title));
                    }
                }

                if (animated.Contains(option) && ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Loc.T("Emotes.Pack.AnimatedOption"));
                }

                used += itemWidth;
            }
        }

        ImGui.Spacing();
    }

    private static void DrawCover(ImDrawListPtr drawList, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap texture, Vector2 min, Vector2 max, float rounding)
    {
        var box = max - min;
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

        drawList.AddImageRounded(texture.Handle, min, max, uv0, uv1, 0xFFFFFFFF, rounding);
    }

    private void PackReport(string? error, string success)
    {
        packStates.Clear();
        Report(error, success);
    }

    private static float IconWidth(params FontAwesomeIcon[] icons)
    {
        var padding = ImGui.GetStyle().FramePadding.X * 2f;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            return MathF.Max(ImGui.GetFrameHeight(), icons.Max(i => ImGui.CalcTextSize(i.ToIconString()).X) + padding);
        }
    }

    private static float IconButtonsWidth() => IconWidth(FontAwesomeIcon.SlidersH, FontAwesomeIcon.ChevronUp)
        + IconWidth(FontAwesomeIcon.ExternalLinkAlt)
        + IconWidth(FontAwesomeIcon.Terminal)
        + IconWidth(FontAwesomeIcon.Play, FontAwesomeIcon.Eye);

    private string commandText = string.Empty;
    private string? commandEmote;
    private string? commandError;

    private EmoteTarget? commandTarget;
    private List<EmoteTarget>? commandTargets;

    private void OpenCommandPopup(EmoteMod mod, EmoteCommand? existing, EmoteInfo emote, EmoteTarget? target = null, WardrobeMod? settings = null, IReadOnlyList<EmoteTarget>? targets = null)
    {
        commandTarget = target;
        commandTargets = targets?.ToList();
        commandSettings = settings;
        var playable = target != null ? new List<EmoteInfo> { target.Emote } : mod.Emotes.Where(e => e.Command != null).ToList();
        commandText = existing?.Command ?? string.Empty;
        commandEmote = existing?.EmoteKey is { } key && playable.Any(e => e.Key == key) ? key
            : playable.Any(e => e.Key == emote.Key) ? emote.Key
            : playable.FirstOrDefault()?.Key;
        commandError = null;
        ImGui.OpenPopup("##commandPopup");
    }

    private void DrawCommandPopup(EmoteMod mod)
    {
        ImGui.SetNextWindowSizeConstraints(new Vector2(320f * S, 0f), new Vector2(460f * S, 600f * S));
        using var popup = ImRaii.Popup("##commandPopup");
        if (!popup)
        {
            return;
        }

        ImGui.TextUnformatted(mod.Name);
        if (commandTarget != null)
        {
            ImGui.TextColored(UiKit.Accent, commandTarget.Option ?? commandTarget.Group ?? Loc.T("Emotes.Pack.Base"));
        }

        UiKit.Hint(Loc.T("Emotes.Cmd.Hint"));
        ImGui.Spacing();
        if (commandTargets is { Count: > 1 } choices)
        {
            string TargetLabel(EmoteTarget t) => t.Emote.Name + (Emotes.CommandFor(mod.Directory, t) is { } assigned ? "   " + assigned.Command : string.Empty);
            var selected = commandTarget ?? choices[0];
            ImGui.TextDisabled(Loc.T("Emotes.Cmd.PickPose"));
            ImGui.SetNextItemWidth(-1);
            using (var combo = ImRaii.Combo("##commandTarget", TargetLabel(selected)))
            {
                if (combo)
                {
                    for (var index = 0; index < choices.Count; index++)
                    {
                        var choice = choices[index];
                        if (ImGui.Selectable(TargetLabel(choice) + "##target" + index, ReferenceEquals(choice, selected)) && !ReferenceEquals(choice, selected))
                        {
                            commandTarget = choice;
                            commandText = Emotes.CommandFor(mod.Directory, choice)?.Command ?? string.Empty;
                            commandEmote = choice.Emote.Key;
                            commandError = null;
                        }
                    }
                }
            }

            ImGui.Spacing();
        }

        var target = commandTarget;
        var existing = target != null ? Emotes.CommandFor(mod.Directory, target) : Emotes.CommandFor(mod.Directory);

        var playable = (target != null ? new List<EmoteInfo> { target.Emote } : mod.Emotes).Where(e => e.Command != null).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (playable.Count == 0)
        {
            UiKit.Hint(Loc.T("Emotes.NoPlay"));
            return;
        }

        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        var submit = ImGui.InputTextWithHint("##commandText", Loc.T("Emotes.Cmd.Placeholder"), ref commandText, 40, ImGuiInputTextFlags.EnterReturnsTrue);
        if (playable.Count > 1)
        {
            var current = playable.Find(e => e.Key == commandEmote) ?? playable[0];
            ImGui.SetNextItemWidth(-1);
            using var combo = ImRaii.Combo("##commandEmote", current.Name + "  " + current.Command);
            if (combo)
            {
                foreach (var emote in playable)
                {
                    if (ImGui.Selectable(emote.Name + "  " + emote.Command, emote.Key == current.Key))
                    {
                        commandEmote = emote.Key;
                    }
                }
            }
        }

        var chosenEmote = playable.Find(e => e.Key == commandEmote) ?? playable[0];
        var normalized = EmoteService.NormalizeCommand(commandText);
        var problem = commandText.Trim().Length == 0 ? null : Emotes.ValidateCommand(normalized, existing);
        if (problem != null || commandError != null)
        {
            ImGui.TextColored(UiKit.Bad, problem ?? commandError!);
        }
        else if (normalized.Length > 1)
        {
            ImGui.TextColored(UiKit.Muted, Loc.T("Emotes.Cmd.Preview", normalized, chosenEmote.Name));
        }

        ImGui.Spacing();
        using (ImRaii.Disabled(problem != null || normalized.Length < 2))
        {
            if ((ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Emotes.Cmd.Save")) || submit) && problem == null && normalized.Length >= 2)
            {
                var settings = commandSettings ?? (target != null ? Emotes.WithOption(mod, PackBase(mod), target, true) : Draft(mod));
                commandError = Emotes.SetCommand(mod, normalized, chosenEmote, settings, target);
                if (commandError == null)
                {
                    Report(null, Loc.T("Emotes.Cmd.Saved", normalized, mod.Name));
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        if (existing != null)
        {
            ImGui.SameLine();
            if (UiKit.DangerButton(FontAwesomeIcon.Trash, Loc.T("Emotes.Cmd.Remove")))
            {
                Emotes.RemoveCommand(existing);
                Report(null, Loc.T("Emotes.Cmd.Removed", existing.Command));
                ImGui.CloseCurrentPopup();
            }
        }
    }

    private readonly Dictionary<string, WardrobeMod> drafts = new(StringComparer.OrdinalIgnoreCase);

    private WardrobeMod Draft(EmoteMod mod)
    {
        if (Config.EmoteChoices.Values.FirstOrDefault(c => string.Equals(c.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase)) is { } chosen)
        {
            return chosen;
        }

        if (!drafts.TryGetValue(mod.Directory, out var draft))
        {
            draft = plugin.Wardrobe.CaptureCurrent(mod.Directory, mod.Name) ?? new WardrobeMod { Directory = mod.Directory, Name = mod.Name };
            drafts[mod.Directory] = draft;
        }

        return draft;
    }

    private void Use(EmoteMod mod, WardrobeMod settings)
    {
        var emotes = sub != null ? mod.Emotes.Where(e => e.Key == sub).ToList() : mod.Emotes.ToList();
        drafts.Remove(mod.Directory);
        Report(Emotes.ChooseMod(mod, emotes, settings, sub), Loc.T("Emotes.Chosen.Status", mod.Name, string.Join(", ", emotes.Select(e => e.Name).Take(3))));
    }

    private static FontAwesomeIcon KindIcon(EmoteKind kind) => kind switch
    {
        EmoteKind.Dance => FontAwesomeIcon.Music,
        EmoteKind.Idle => FontAwesomeIcon.Child,
        EmoteKind.Nsfw => FontAwesomeIcon.Fire,
        EmoteKind.Pack => FontAwesomeIcon.BoxOpen,
        EmoteKind.Action => FontAwesomeIcon.Magic,
        EmoteKind.Other => FontAwesomeIcon.EllipsisH,
        _ => FontAwesomeIcon.Smile,
    };

    private void DrawKindMenu(EmoteMod mod)
    {
        ImGui.TextDisabled(Loc.T("Emotes.MoveTo"));
        foreach (var kind in Kinds)
        {
            if (ImGui.Selectable(Loc.T("Emotes.Kind." + kind), Emotes.KindOf(mod) == kind))
            {
                Emotes.SetKind(mod, kind);
            }
        }

        var custom = Emotes.CustomOf(mod);
        if (Config.EmoteCustomCategories.Count > 0)
        {
            ImGui.Separator();
            foreach (var category in Config.EmoteCustomCategories)
            {
                if (ImGui.Selectable(category + "##custom", custom == category))
                {
                    Emotes.SetCustom(mod, category);
                }
            }
        }

        ImGui.Separator();
        ImGui.SetNextItemWidth(180f * S);
        if (ImGui.InputTextWithHint("##newCategoryMenu", Loc.T("Emotes.Custom.New"), ref newCategory, 40, ImGuiInputTextFlags.EnterReturnsTrue) && newCategory.Trim().Length > 0)
        {
            Emotes.AddCategory(newCategory.Trim());
            Emotes.SetCustom(mod, newCategory.Trim());
            newCategory = string.Empty;
            ImGui.CloseCurrentPopup();
        }

        ImGui.Separator();
        if (ImGui.Selectable(Loc.T("Emotes.KindAuto", Loc.T("Emotes.Kind." + mod.Kind))))
        {
            Emotes.SetKind(mod, null);
        }
    }

    private string newCategory = string.Empty;
    private string renameCategory = string.Empty;

    private bool IsModded(EmoteMod mod) => InUse(mod) || enabled.Contains(mod.Directory);

    private bool InView(EmoteMod mod) => view switch
    {
        AllView => true,
        ActiveView => IsModded(mod),
        <= CustomBase => Emotes.CustomOf(mod) is { } custom && Config.EmoteCustomCategories.IndexOf(custom) == CustomBase - view,
        _ => Emotes.CustomOf(mod) == null && (int)Emotes.KindOf(mod) == view,
    };

    private void DrawCustomCategories(List<EmoteMod> mods)
    {
        var categories = Config.EmoteCustomCategories;
        for (var i = 0; i < categories.Count; i++)
        {
            var category = categories[i];
            var id = CustomBase - i;
            Entry("c" + category, view == id, FontAwesomeIcon.Tag, 0, category, mods.Count(m => Emotes.CustomOf(m) == category), () => SetView(id));
            if (ImGui.BeginPopupContextItem("##customMenu" + category))
            {
                if (ImGui.IsWindowAppearing())
                {
                    renameCategory = category;
                }

                ImGui.SetNextItemWidth(180f * S);
                if (ImGui.InputText("##rename", ref renameCategory, 40, ImGuiInputTextFlags.EnterReturnsTrue) && renameCategory.Trim().Length > 0)
                {
                    Emotes.RenameCategory(category, renameCategory.Trim());
                    ImGui.CloseCurrentPopup();
                }

                if (UiKit.DangerButton(FontAwesomeIcon.Trash, Loc.T("Emotes.Custom.Delete")))
                {
                    Emotes.DeleteCategory(category);
                    if (view <= CustomBase)
                    {
                        SetView(AllView);
                    }

                    ImGui.CloseCurrentPopup();
                }

                ImGui.EndPopup();
            }
        }

        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##newCategory", "+ " + Loc.T("Emotes.Custom.New"), ref newCategory, 40, ImGuiInputTextFlags.EnterReturnsTrue) && newCategory.Trim().Length > 0)
        {
            Emotes.AddCategory(newCategory.Trim());
            SetView(CustomBase - (Config.EmoteCustomCategories.Count - 1));
            newCategory = string.Empty;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Emotes.Custom.NewTooltip"));
        }
    }

    private bool IsChosen(EmoteMod mod, EmoteTarget target)
    {
        if (!Config.EmoteChoices.TryGetValue(target.Emote.Key, out var choice) || !string.Equals(choice.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return target.Group == null || target.Option == null || (choice.Settings.TryGetValue(target.Group, out var options) && options.Contains(target.Option));
    }

    private void DrawChosen()
    {
        UiKit.Hint(Loc.T("Emotes.ChosenHint"));
        ImGui.Spacing();
        if (Config.EmoteChoices.Count == 0)
        {
            UiKit.Hint(Loc.T("Emotes.ChosenEmpty"));
            return;
        }

        var emotes = Emotes.Mods.SelectMany(m => m.Emotes).DistinctBy(e => e.Key).ToDictionary(e => e.Key);
        foreach (var (key, choice) in Config.EmoteChoices.ToList())
        {
            using var id = ImRaii.PushId(key);
            var emote = emotes.GetValueOrDefault(key);
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var rowHeight = 46f * S;
            var drawList = ImGui.GetWindowDrawList();
            drawList.AddRectFilled(pos, pos + new Vector2(width, rowHeight), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.03f)), 8f * S);
            drawList.AddRectFilled(pos, pos + new Vector2(3f * S, rowHeight), ImGui.GetColorU32(UiKit.Good with { W = 0.8f }), 8f * S, ImDrawFlags.RoundCornersLeft);
            var iconSize = rowHeight - 12f * S;
            var iconPos = pos + new Vector2(10f * S, 6f * S);
            if (emote is { Icon: not 0 } && plugin.GameIcon(emote.Icon) is { } icon)
            {
                drawList.AddImageRounded(icon, iconPos, iconPos + new Vector2(iconSize), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
            }

            var resetLabel = Loc.T("Emotes.Reset");
            var controls = ImGui.CalcTextSize(resetLabel).X + ImGui.GetStyle().FramePadding.X * 2f + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X + 10f * S;
            var x = iconPos.X + iconSize + 10f * S;
            UiKit.FitText(drawList, new Vector2(x, pos.Y + 6f * S), pos.X + width - controls - 8f * S, ImGui.GetColorU32(ImGuiCol.Text), (emote?.Name ?? key) + (emote?.Command is { } command ? "  " + command : string.Empty));
            var options = string.Join(", ", choice.Settings.SelectMany(s => s.Value));
            var detail = choice.Directory.Length == 0 ? Loc.T("Emotes.Original") : choice.Name + (options.Length > 0 ? "  ·  " + options : string.Empty);
            UiKit.FitText(drawList, new Vector2(x, pos.Y + 8f * S + ImGui.GetTextLineHeight()), pos.X + width - controls - 8f * S, ImGui.GetColorU32(UiKit.Good), detail);

            ImGui.SetCursorScreenPos(new Vector2(pos.X + width - controls, pos.Y + (rowHeight - ImGui.GetFrameHeight()) / 2f));
            if (ImGui.Button(resetLabel))
            {
                if (emote != null)
                {
                    Report(Emotes.Reset(emote), Loc.T("Emotes.ResetDone", emote.Name));
                }
                else
                {
                    Config.EmoteChoices.Remove(key);
                    plugin.SaveConfiguration();
                    Report(Emotes.Apply(), Loc.T("Emotes.ResetDone", key));
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Emotes.ResetTooltip"));
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(emote?.Command == null))
            {
                if (ImGuiComponents.IconButton("##play", FontAwesomeIcon.Play) && emote != null)
                {
                    Emotes.Play(emote);
                }
            }

            ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + rowHeight + 5f * S));
            ImGui.Dummy(Vector2.Zero);
        }

        ImGui.Spacing();
        if (UiKit.DangerButton(FontAwesomeIcon.Undo, Loc.T("Emotes.ResetAll")))
        {
            Report(Emotes.ResetAll(), Loc.T("Emotes.ResetAllDone"));
        }
    }

    private void Report(string? error, string success)
    {
        enabledAt = 0;
        setStatus(error ?? success, error != null);
    }
}
