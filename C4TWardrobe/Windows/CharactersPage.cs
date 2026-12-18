using System;
using System.Collections.Generic;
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

internal sealed class CharactersPage
{
    private readonly Plugin plugin;
    private readonly CharacterComposer composer;
    private readonly LookPartsPage parts;
    private Guid? selected;
    private int subTab;
    private int createFor = -1;
    private bool openDelete;
    private List<DetectedArea>? detected;
    private long detectedAt;
    private bool openCopy;
    private string copyName = string.Empty;
    private string? status;
    private bool statusError;
    private Guid? characterFilter;
    private bool noCharacterFilter;
    private Guid? draggedProfile;
    private bool openNewCharacter;
    private string characterName = string.Empty;
    private Guid? renameCharacter;
    private Guid? deleteCharacter;
    private bool openDeleteCharacter;
    private string newTitle = string.Empty;
    private bool newTitlePrefix;
    private Vector3 newTitleColor = Vector3.One;
    private bool newTitleUseColor;
    private List<HonorificTitle>? savedTitles;
    private const string ProfilePayload = "C4TWProfile";

    public CharactersPage(Plugin plugin)
    {
        this.plugin = plugin;
        composer = new CharacterComposer(plugin)
        {
            CreatePart = category =>
            {
                createFor = category;
                parts!.BeginCreate(category);
            },
            Saved = (profile, _) =>
            {
                selected = profile.Id;
                if (characterFilter is { } character && profile.Character == null)
                {
                    profile.Character = character;
                    plugin.SaveConfiguration();
                }
            },
        };
        parts = new LookPartsPage(plugin)
        {
            DrawCurrentPanel = () => DrawCurrent(),
            Created = part =>
            {
                if (composer.Active && createFor == part.Category)
                {
                    composer.Choose(part.Category, part);
                }

                createFor = -1;
            },
        };
    }

    public Func<Guid, IDalamudTextureWrap?> Image { get; init; } = _ => null;

    public Action<Guid> PhotoLook { get; init; } = _ => { };

    public Action<Guid> OpenInGlamourer { get; init; } = _ => { };

    private static float S => ImGuiHelpers.GlobalScale;

    private Configuration Config => plugin.Configuration;

    public void Select(WardrobeProfile? profile)
    {
        selected = profile?.Id;
        subTab = 0;
    }

    public void Draw(float height)
    {
        parts.DrawCreatePopup();
        DrawNewLookPopup();
        if (composer.Active)
        {
            using var host = ImRaii.Child("##composerHost", new Vector2(-1, height), true);
            if (host)
            {
                composer.Draw(ImGui.GetContentRegionAvail().Y);
            }

            return;
        }

        var start = ImGui.GetCursorPosY();
        var clicked = UiKit.SlideToggle("charSub", new[] { (FontAwesomeIcon.UserAlt, Loc.T("Chars.SubCharacters")), (FontAwesomeIcon.PuzzlePiece, Loc.T("Chars.SubParts")) }, subTab);
        if (clicked >= 0)
        {
            subTab = clicked;
        }

        if (subTab == 0)
        {
            ImGui.SameLine();
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Accent, Config.CharacterSidebar))
            {
                if (ImGuiComponents.IconButton("##charSidebar", FontAwesomeIcon.Columns))
                {
                    Config.CharacterSidebar = !Config.CharacterSidebar;
                    plugin.SaveConfiguration();
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T(Config.CharacterSidebar ? "Chars.SidebarHide" : "Chars.SidebarShow"));
            }
        }

        ImGui.Spacing();
        height -= ImGui.GetCursorPosY() - start;
        if (subTab == 1)
        {
            parts.Draw(height);
            return;
        }

        selected ??= plugin.Profiles.Active?.Id ?? Config.Profiles.FirstOrDefault()?.Id;
        if (characterFilter is { } filter && Config.Characters.All(c => c.Id != filter))
        {
            characterFilter = null;
        }

        if (Config.CharacterSidebar)
        {
            using (var sidebar = ImRaii.Child("##charSidebarChild", new Vector2(190f * S, height), true))
            {
                if (sidebar)
                {
                    DrawSidebar();
                }
            }

            ImGui.SameLine();
        }

        var detailsWidth = 320f * S;
        using (var grid = ImRaii.Child("##charGrid", new Vector2(ImGui.GetContentRegionAvail().X - detailsWidth - ImGui.GetStyle().ItemSpacing.X, height), false))
        {
            if (grid)
            {
                DrawGrid();
            }
        }

        ImGui.SameLine();
        using var details = ImRaii.Child("##charDetails", new Vector2(detailsWidth, height), true, ImGuiWindowFlags.AlwaysVerticalScrollbar);
        if (details)
        {
            DrawDetails();
        }
    }

    private void DrawGrid()
    {
        var spacing = 10f * S;
        var width = Math.Clamp(Config.GlamourerCardSize, 100f, 260f) * S;
        var avail = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((avail + spacing) / (width + spacing)));
        width += MathF.Max(0f, MathF.Min((avail - (columns * width + (columns - 1) * spacing)) / columns, 40f * S));
        var imageHeight = width * 4f / 3f;
        var size = new Vector2(width, imageHeight + ImGui.GetTextLineHeight() * 2f + 14f * S);
        var index = 0;
        foreach (var profile in Config.Profiles.Where(Visible).ToList())
        {
            if (index++ % columns != 0)
            {
                ImGui.SameLine(0, spacing);
            }

            DrawCard(profile, size, imageHeight);
        }

        if (index % columns != 0)
        {
            ImGui.SameLine(0, spacing);
        }

        if (NewCard(size, imageHeight))
        {
            newLookStep = 0;
            openNewLook = true;
        }
    }

    private bool openNewLook;
    private int newLookStep;
    private List<DetectedArea> newLookAreas = new();
    private readonly HashSet<int> newLookSave = new();

    private void StartFromCurrent()
    {
        plugin.Wardrobe.ClearCache();
        newLookAreas = plugin.Looks.DetectCurrent();
        newLookSave.Clear();
        foreach (var area in newLookAreas.Where(a => a.Saved == null && a.Mods.Count > 0))
        {
            newLookSave.Add(area.Category);
        }

        newLookStep = 1;
    }

    private void FinishFromCurrent()
    {
        var chosen = new List<LookPart>();
        var created = 0;
        foreach (var area in newLookAreas)
        {
            if (area.Saved is { } saved)
            {
                chosen.Add(saved);
            }
            else if (newLookSave.Contains(area.Category) && plugin.Looks.SaveDetected(area) is { } part)
            {
                chosen.Add(part);
                created++;
            }
        }

        detected = null;
        if (!composer.Open(null))
        {
            status = Loc.T("Pieces.NeedGlamourer");
            statusError = true;
            return;
        }

        foreach (var part in chosen)
        {
            composer.Choose(part.Category, part);
        }

        status = created > 0 ? Loc.T("Chars.NewLookCreated", created) : null;
        statusError = false;
    }

    private void DrawNewLookPopup()
    {
        if (openNewLook)
        {
            openNewLook = false;
            ImGui.OpenPopup("##newLook");
        }

        var width = 420f * S;
        ImGui.SetNextWindowSize(new Vector2(width + ImGui.GetStyle().WindowPadding.X * 2f, 0f));
        using var popup = ImRaii.Popup("##newLook");
        if (!popup)
        {
            return;
        }

        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("Chars.New").ToUpperInvariant());
        }

        if (newLookStep == 0)
        {
            UiKit.Hint(Loc.T("Chars.NewLookHint"));
            ImGui.Spacing();
            using (ImRaii.Disabled(!plugin.Wardrobe.GlamourerAvailable))
            {
                if (UiKit.ChoiceCard("##nlCurrent", FontAwesomeIcon.UserCheck, Loc.T("Chars.NewLookCurrent"), Loc.T("Chars.NewLookCurrentText"), width))
                {
                    StartFromCurrent();
                }
            }

            ImGui.Spacing();
            if (UiKit.ChoiceCard("##nlScratch", FontAwesomeIcon.PuzzlePiece, Loc.T("Chars.NewLookScratch"), Loc.T("Chars.NewLookScratchText"), width))
            {
                ImGui.CloseCurrentPopup();
                composer.Open(null);
            }

            ImGui.Spacing();
            if (ImGui.Button(Loc.T("Common.Cancel"), new Vector2(-1, 0)))
            {
                ImGui.CloseCurrentPopup();
            }

            return;
        }

        UiKit.Hint(Loc.T("Chars.NewLookListHint"));
        ImGui.Spacing();
        if (newLookAreas.Count == 0)
        {
            UiKit.Hint(Loc.T("Chars.CurrentEmpty"));
        }

        using (var list = ImRaii.Child("##newLookList", new Vector2(-1, MathF.Min(newLookAreas.Count * (ImGui.GetFrameHeightWithSpacing() + 2f * S) + 8f * S, 320f * S)), false))
        {
            if (list)
            {
                foreach (var area in newLookAreas)
                {
                    using var id = ImRaii.PushId("nla" + area.Category);
                    var categoryName = LookParts.CategoryName(area.Category);
                    if (area.Saved is { } saved)
                    {
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        {
                            ImGui.AlignTextToFramePadding();
                            ImGui.TextColored(UiKit.Good, FontAwesomeIcon.Check.ToIconString());
                        }

                        ImGui.SameLine();
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(UiKit.Muted, categoryName + ":");
                        ImGui.SameLine();
                        ImGui.TextUnformatted(UiKit.Ellipsize(saved.Name, ImGui.GetContentRegionAvail().X));
                        continue;
                    }

                    var include = newLookSave.Contains(area.Category);
                    var label = categoryName + ": " + LookParts.DetectedName(area);
                    if (ImGui.Checkbox(UiKit.Ellipsize(label, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() * 1.5f) + "##save", ref include))
                    {
                        if (include)
                        {
                            newLookSave.Add(area.Category);
                        }
                        else
                        {
                            newLookSave.Remove(area.Category);
                        }
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(area.Mods.Count > 0 ? Loc.T("Chars.NewLookSaveTooltip") + "\n" + string.Join("\n", area.Mods.Select(m => m.Name)) : Loc.T("Chars.NewLookVanillaTooltip"));
                    }
                }
            }
        }

        var unsaved = newLookAreas.Count(a => a.Saved == null);
        if (unsaved > 0)
        {
            UiKit.Hint(Loc.T("Chars.NewLookUnsaved", newLookSave.Count));
        }

        ImGui.Spacing();
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (ImGui.Button(Loc.T("Chars.NewLookBack"), new Vector2(half, ImGui.GetFrameHeight() * 1.2f)))
        {
            newLookStep = 0;
        }

        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, UiKit.Accent with { W = 0.9f }))
        {
            if (ImGui.Button(Loc.T("Chars.NewLookGo") + "##nlGo", new Vector2(-1, ImGui.GetFrameHeight() * 1.2f)))
            {
                ImGui.CloseCurrentPopup();
                FinishFromCurrent();
            }
        }
    }

    private void DrawCard(WardrobeProfile profile, Vector2 size, float imageHeight)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##char" + profile.Id, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var key = "chc" + profile.Id;
        var h = Motion.Towards(key, hovered);
        var sel = Motion.Towards(key + "s", selected == profile.Id);
        var active = plugin.Profiles.Active == profile;
        var max = pos + size;
        var imageMax = new Vector2(max.X, pos.Y + imageHeight);
        Motion.Shadow(drawList, pos, max, 10f * S, h);
        drawList.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.04f + 0.04f * h)), 10f * S);
        drawList.AddRectFilled(pos, imageMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 10f * S, ImDrawFlags.RoundCornersTop);
        if (profile.BaseLook is { } look && Image(look) is { } texture)
        {
            DrawCropped(drawList, texture, pos, imageMax, 10f * S);
        }
        else
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.UserAlt.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph) * 2.4f;
                drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 2.4f, (pos + imageMax - glyphSize) / 2f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.15f)), glyph);
            }
        }

        if (active)
        {
            var badge = Loc.T("Wardrobe.Worn");
            var badgeSize = ImGui.CalcTextSize(badge);
            var at = new Vector2(pos.X + 8f * S, imageMax.Y - badgeSize.Y - 12f * S);
            drawList.AddRectFilled(at, at + badgeSize + new Vector2(14f, 6f) * S, ImGui.GetColorU32(UiKit.Good with { W = 0.85f }), 10f * S);
            drawList.AddText(at + new Vector2(7f, 3f) * S, ImGui.GetColorU32(new Vector4(0.05f, 0.1f, 0.05f, 1f)), badge);
        }

        var x = pos.X + 10f * S;
        var y = imageMax.Y + 7f * S;
        UiKit.FitText(drawList, new Vector2(x, y), max.X - 8f * S, ImGui.GetColorU32(ImGuiCol.Text), profile.Name);
        var body = plugin.Profiles.BodyOf(profile)?.Name;
        var sub = (body != null ? body + "  ·  " : string.Empty) + Loc.T("Chars.PartCount", profile.Parts.Count(p => p.Key != LookParts.BodyCategory));
        UiKit.FitText(drawList, new Vector2(x, y + ImGui.GetTextLineHeight() + 2f * S), max.X - 8f * S, ImGui.GetColorU32(UiKit.Muted), sub);
        var border = active ? UiKit.Good with { W = 0.7f } : new Vector4(1f, 1f, 1f, 0.07f);
        border = Motion.Mix(border, UiKit.Accent with { W = 0.7f }, h);
        border = Motion.Mix(border, UiKit.Accent, sel);
        drawList.AddRect(pos, max, ImGui.GetColorU32(border), 10f * S, ImDrawFlags.None, 1f + MathF.Max(sel, active ? 1f : 0f));
        if (ImGui.BeginDragDropSource())
        {
            draggedProfile = profile.Id;
            ImGui.SetDragDropPayload(ProfilePayload, ReadOnlySpan<byte>.Empty);
            ImGui.TextUnformatted(profile.Name);
            ImGui.TextDisabled(Loc.T("Chars.DragHint"));
            ImGui.EndDragDropSource();
        }

        if (clicked)
        {
            selected = profile.Id;
        }

        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            plugin.Profiles.Wear(profile);
            plugin.OutfitAutomation.MarkManual();
        }

        if (hovered)
        {
            ImGui.SetTooltip(profile.Name + "\n" + Loc.T("Chars.CardHint"));
        }
    }

    private bool NewCard(Vector2 size, float imageHeight)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##newChar", size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var h = Motion.Towards("chnew", hovered);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.03f + 0.08f * h }), 10f * S);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = 0.25f + 0.45f * h }), 10f * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.Plus.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph) * 2f;
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 2f, new Vector2(pos.X + (size.X - glyphSize.X) / 2f, pos.Y + (imageHeight - glyphSize.Y) / 2f), ImGui.GetColorU32(UiKit.Accent with { W = 0.6f + 0.4f * h }), glyph);
        }

        var label = Loc.T("Chars.New");
        UiKit.FitText(drawList, new Vector2(pos.X + 10f * S, pos.Y + imageHeight + 7f * S), pos.X + size.X - 8f * S, ImGui.GetColorU32(UiKit.Accent), label);
        UiKit.FitText(drawList, new Vector2(pos.X + 10f * S, pos.Y + imageHeight + 9f * S + ImGui.GetTextLineHeight()), pos.X + size.X - 8f * S, ImGui.GetColorU32(UiKit.Muted), Loc.T("Chars.NewSub"));
        if (hovered)
        {
            ImGui.SetTooltip(Loc.T("Chars.NewTooltip"));
        }

        return clicked;
    }

    private static void DrawCropped(ImDrawListPtr drawList, IDalamudTextureWrap texture, Vector2 min, Vector2 max, float rounding)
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

        drawList.AddImageRounded(texture.Handle, min, max, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersTop);
    }

    private void DrawDetails()
    {
        var profile = Config.Profiles.Find(p => p.Id == selected);
        if (profile == null)
        {
            UiKit.Hint(Config.Profiles.Count == 0 ? Loc.T("Chars.EmptyText") : Loc.T("Chars.SelectHint"));
            return;
        }

        var profiles = plugin.Profiles;
        var active = profiles.Active == profile;
        var width = ImGui.GetContentRegionAvail().X;
        var imageHeight = width * 4f / 3f;
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(width, imageHeight));
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + new Vector2(width, imageHeight), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 8f * S);
        if (profile.BaseLook is { } look && Image(look) is { } texture)
        {
            var scale = MathF.Min(width / texture.Width, imageHeight / texture.Height);
            var size = new Vector2(texture.Width * scale, texture.Height * scale);
            var at = pos + (new Vector2(width, imageHeight) - size) / 2f;
            drawList.AddImageRounded(texture.Handle, at, at + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
        }
        else
        {
            var hint = Loc.T("Chars.NoPicture");
            var hintSize = ImGui.CalcTextSize(hint);
            drawList.AddText(pos + new Vector2((width - hintSize.X) / 2f, imageHeight / 2f), ImGui.GetColorU32(UiKit.Muted), hint);
        }

        ImGui.Spacing();
        using (plugin.NavFont?.Push())
        {
            ImGui.TextWrapped(profile.Name);
        }

        if (active && profiles.LastError is { } error)
        {
            ImGui.TextColored(UiKit.Bad, error);
        }

        UiKit.Status(status, statusError);

        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, UiKit.Accent with { W = 0.9f }))
        {
            if (ImGui.Button(Loc.T("Wardrobe.Wear") + "##wearLook", new Vector2(-1, ImGui.GetFrameHeight() * 1.3f)))
            {
                profiles.Wear(profile);
                plugin.OutfitAutomation.MarkManual();
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Chars.WearTooltip"));
        }

        ImGui.Spacing();
        var hasDesign = profile.BaseLook != null;
        var actionWidth = UiKit.ActionWidth(5);
        if (UiKit.IconAction(FontAwesomeIcon.PuzzlePiece, Loc.T("Chars.ComposeEdit"), actionWidth))
        {
            composer.Open(profile);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.Copy, Loc.T("Chars.Duplicate"), actionWidth, plugin.Wardrobe.GlamourerAvailable))
        {
            var (copy, copyError) = profiles.Duplicate(profile, profile.Name + " " + Loc.T("Pieces.CopySuffix"));
            if (copy != null)
            {
                selected = copy.Id;
            }

            status = copyError ?? Loc.T("Pieces.Duplicated", copy?.Name ?? string.Empty);
            statusError = copyError != null;
            return;
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.CameraRetro, Loc.T("Chars.LookPhoto"), actionWidth, hasDesign && !plugin.Screenshots.Pending))
        {
            PhotoLook(profile.BaseLook!.Value);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.ExternalLinkAlt, Loc.T("GlamourerPreview.OpenInGlamourer"), actionWidth, hasDesign))
        {
            OpenInGlamourer(profile.BaseLook!.Value);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.TrashAlt, Loc.T("Chars.Delete"), actionWidth, color: UiKit.Bad))
        {
            openDelete = true;
        }

        DrawCharacterCombo(profile);
        DrawCustomizePlus(profile);
        DrawPluginsHint(profile);

        UiKit.Section(Loc.T("Chars.PartsHeader"));
        var any = false;
        foreach (var category in LookParts.Categories)
        {
            if (profiles.Part(profile, category.Id) is not { } part)
            {
                continue;
            }

            any = true;
            using var id = ImRaii.PushId("pp" + category.Id);
            var rowPos = ImGui.GetCursorScreenPos();
            var rowHeight = 36f * S;
            if (ImGui.Selectable("##partRow", false, ImGuiSelectableFlags.None, new Vector2(0f, rowHeight)))
            {
                subTab = 1;
                parts.Select(part);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Chars.OpenPart"));
            }

            var rowList = ImGui.GetWindowDrawList();
            LookPartsPage.DrawThumb(plugin, rowList, part, category, rowPos + new Vector2(2f * S), rowHeight - 4f * S);
            var x = rowPos.X + rowHeight + 6f * S;
            rowList.AddText(new Vector2(x, rowPos.Y + 1f * S), ImGui.GetColorU32(UiKit.Muted), LookParts.CategoryName(category.Id));
            UiKit.FitText(rowList, new Vector2(x, rowPos.Y + 3f * S + ImGui.GetTextLineHeight()), rowPos.X + ImGui.GetContentRegionAvail().X, ImGui.GetColorU32(ImGuiCol.Text), part.Name);
        }

        if (!any)
        {
            UiKit.Hint(Loc.T("Chars.NoParts"));
        }

        if (openDelete)
        {
            openDelete = false;
            ImGui.OpenPopup("##deleteChar");
        }

        if (UiKit.ConfirmPopup("##deleteChar", Loc.T("Chars.DeleteConfirm", profile.Name), Loc.T("Chars.Delete")))
        {
            profiles.Forget(profile);

            if (profile.BaseLook is { } design)
            {
                plugin.WardrobeCare.TrashDesign(design, profile.Name, DesignBuilder.BaseFolder + "/" + profile.Name);
            }

            Config.Profiles.Remove(profile);
            selected = Config.Profiles.FirstOrDefault()?.Id;
            plugin.SaveConfiguration();
            plugin.Profiles.DesignsChanged?.Invoke();
        }
    }

    private void DrawCurrent()
    {
        var now = Environment.TickCount64;
        if (detected == null || now - detectedAt > 4000)
        {
            detected = plugin.Looks.DetectCurrent();
            detectedAt = now;
        }

        var wardrobe = plugin.Wardrobe;
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("Chars.CurrentTitle").ToUpperInvariant());
        }

        UiKit.Hint(Loc.T("Chars.CurrentHint"));
        var refreshWidth = ImGui.GetFrameHeight() * 1.3f;
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, UiKit.Accent with { W = 0.9f }))
        using (ImRaii.Disabled(!wardrobe.GlamourerAvailable))
        {
            if (ImGui.Button(Loc.T("Chars.CopyCharacter") + "##copyChar", new Vector2(ImGui.GetContentRegionAvail().X - refreshWidth - ImGui.GetStyle().ItemSpacing.X, ImGui.GetFrameHeight() * 1.3f)))
            {
                copyName = plugin.ObjectTable.LocalPlayer?.Name.TextValue ?? Loc.T("Chars.New");
                openCopy = true;
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Chars.CopyCharacterTooltip"));
        }

        ImGui.SameLine();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            if (ImGui.Button(FontAwesomeIcon.SyncAlt.ToIconString() + "##detect", new Vector2(refreshWidth, ImGui.GetFrameHeight() * 1.3f)))
            {
                wardrobe.ClearCache();
                detected = plugin.Looks.DetectCurrent();
                detectedAt = Environment.TickCount64;
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Chars.CurrentRefresh"));
        }

        UiKit.Status(status, statusError);
        DrawCopyPopup();
        if (detected == null)
        {
            detected = plugin.Looks.DetectCurrent();
            detectedAt = Environment.TickCount64;
        }

        ImGui.Spacing();
        using var list = ImRaii.Child("##currentList", new Vector2(-1, -1));
        if (!list)
        {
            return;
        }

        if (!wardrobe.GlamourerAvailable)
        {
            UiKit.Hint(Loc.T("Pieces.NeedGlamourer"));
            return;
        }

        if (detected.Count == 0)
        {
            UiKit.Hint(Loc.T("Chars.CurrentEmpty"));
            return;
        }

        foreach (var area in detected.ToList())
        {
            DrawDetected(area);
        }
    }

    private void DrawDetected(DetectedArea area)
    {
        using var id = ImRaii.PushId("cur" + area.Category);
        var category = LookParts.Category(area.Category);
        var width = ImGui.GetContentRegionAvail().X;
        var rowHeight = 46f * S;
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var saved = area.Saved;
        var tint = saved != null ? UiKit.Good : area.Mods.Count > 0 ? UiKit.Accent : UiKit.Muted;
        drawList.AddRectFilled(pos, pos + new Vector2(width, rowHeight), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.035f)), 8f * S);
        drawList.AddRectFilled(pos, pos + new Vector2(3f * S, rowHeight), ImGui.GetColorU32(tint with { W = 0.8f }), 8f * S, ImDrawFlags.RoundCornersLeft);
        var thumb = rowHeight - 8f * S;
        var thumbPos = pos + new Vector2(8f * S, 4f * S);
        if (saved != null)
        {
            LookPartsPage.DrawThumb(plugin, drawList, saved, category, thumbPos, thumb);
        }
        else
        {
            drawList.AddRectFilled(thumbPos, thumbPos + new Vector2(thumb), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.3f)), 6f * S);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = category.Icon.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                drawList.AddText(thumbPos + (new Vector2(thumb) - glyphSize) / 2f, ImGui.GetColorU32(tint with { W = 0.8f }), glyph);
            }
        }

        var detail = new List<string>();
        if (area.Number is { } number && area.Category != LookParts.BodyCategory)
        {
            detail.Add(Loc.T("Chars.CurrentNumber", number));
        }

        detail.Add(area.Mods.Count == 0 ? Loc.T("Chars.CurrentVanilla") : string.Join(", ", area.Mods.Select(m => m.Name)));
        var button = saved != null ? Loc.T("Chars.CurrentOpen") : Loc.T("Chars.CurrentSave");
        var buttonWidth = ImGui.CalcTextSize(button).X + ImGui.GetStyle().FramePadding.X * 2f;
        var canSave = saved != null || area.Mods.Count > 0 || (area.Number ?? 0) > 0;
        var right = pos.X + width - (canSave ? buttonWidth + 16f * S : 8f * S);
        var x = thumbPos.X + thumb + 10f * S;
        var title = LookParts.CategoryName(area.Category) + (saved != null ? "  ·  " + Loc.T("Chars.CurrentSavedAs", saved.Name) : "  ·  " + Loc.T("Chars.CurrentUnsaved"));
        UiKit.FitText(drawList, new Vector2(x, pos.Y + 5f * S), right, ImGui.GetColorU32(saved != null ? UiKit.Good : UiKit.Muted), title);
        UiKit.FitText(drawList, new Vector2(x, pos.Y + 8f * S + ImGui.GetTextLineHeight()), right, ImGui.GetColorU32(ImGuiCol.Text), string.Join("  ·  ", detail));
        ImGui.SetCursorScreenPos(pos);
        ImGui.InvisibleButton("##row", new Vector2(MathF.Max(1f, right - pos.X), rowHeight));
        if (ImGui.IsItemHovered() && area.Mods.Count > 0)
        {
            ImGui.SetTooltip(string.Join("\n", area.Mods.Select(m => m.Name + (plugin.Wardrobe.IsSkeletonMod(m.Directory) ? "  (" + Loc.T("Chars.CurrentSkeleton") + ")" : string.Empty))));
        }

        if (canSave)
        {
            ImGui.SetCursorScreenPos(new Vector2(pos.X + width - buttonWidth - 8f * S, pos.Y + (rowHeight - ImGui.GetFrameHeight()) / 2f));
            if (ImGui.Button(button))
            {
                var part = saved ?? plugin.Looks.SaveDetected(area);
                if (part != null)
                {
                    if (saved == null)
                    {
                        status = Loc.T("LookPart.Created", part.Name);
                        statusError = false;
                        detected = null;
                    }
                    else
                    {
                        parts.Focus(part);
                    }
                }
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + rowHeight + 5f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawCopyPopup()
    {
        if (openCopy)
        {
            openCopy = false;
            ImGui.OpenPopup("##copyCharacter");
        }

        using var popup = ImRaii.Popup("##copyCharacter");
        if (!popup)
        {
            return;
        }

        ImGui.TextDisabled(Loc.T("Chars.CopyName").ToUpperInvariant());
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(280f * S);
        var enter = ImGui.InputText("##copyName", ref copyName, 60, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        var missing = detected?.Count(a => a.Saved == null && a.Mods.Count > 0) ?? 0;
        using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + 280f * S))
        {
            ImGui.TextDisabled(missing > 0 ? Loc.T("Chars.CopyCreates", missing) : Loc.T("Chars.CopyNoNew"));
        }

        using (ImRaii.Disabled(copyName.Trim().Length == 0))
        {
            if (ImGui.Button(Loc.T("Chars.CopyConfirm"), new Vector2(280f * S, 0f)) || (enter && copyName.Trim().Length > 0))
            {
                var (profile, error) = plugin.Profiles.CopyCurrent(copyName.Trim());
                status = error ?? Loc.T("Chars.Copied", copyName.Trim());
                statusError = error != null;
                detected = null;
                if (profile != null)
                {
                    selected = profile.Id;
                    subTab = 0;
                }

                ImGui.CloseCurrentPopup();
            }
        }
    }

    private bool Visible(WardrobeProfile profile) =>
        noCharacterFilter ? profile.Character == null || Config.Characters.All(c => c.Id != profile.Character)
        : characterFilter is not { } filter || profile.Character == filter;

    private void DrawSidebar()
    {
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Chars.NewCharacter"), new Vector2(-1, 0)))
        {
            characterName = plugin.ObjectTable.LocalPlayer?.Name.TextValue ?? string.Empty;
            renameCharacter = null;
            openNewCharacter = true;
        }

        ImGui.Spacing();
        SidebarEntry("##all", FontAwesomeIcon.LayerGroup, Loc.T("Chars.AllCharacters"), Config.Profiles.Count, characterFilter == null && !noCharacterFilter, null, () =>
        {
            characterFilter = null;
            noCharacterFilter = false;
        });

        if (Config.Characters.Count > 0)
        {
            UiKit.Section(Loc.T("Chars.CharactersHeader"));
        }

        foreach (var character in Config.Characters.ToList())
        {
            var count = Config.Profiles.Count(p => p.Character == character.Id);
            SidebarEntry("##c" + character.Id, FontAwesomeIcon.UserCircle, character.Name, count, characterFilter == character.Id, character, () =>
            {
                characterFilter = character.Id;
                noCharacterFilter = false;
            });
        }

        var loose = Config.Profiles.Count(p => p.Character == null || Config.Characters.All(c => c.Id != p.Character));
        if (Config.Characters.Count > 0 && loose > 0)
        {
            ImGui.Spacing();
            SidebarEntry("##none", FontAwesomeIcon.QuestionCircle, Loc.T("Chars.NoCharacter"), loose, noCharacterFilter, null, () =>
            {
                characterFilter = null;
                noCharacterFilter = true;
            });
        }

        if (Config.Characters.Count == 0)
        {
            ImGui.Spacing();
            UiKit.Hint(Loc.T("Chars.SidebarHint"));
        }

        DrawCharacterPopups();
    }

    private void SidebarEntry(string id, FontAwesomeIcon icon, string label, int count, bool active, WardrobeCharacter? character, Action select)
    {
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        if (ImGui.InvisibleButton(id, new Vector2(width, height)))
        {
            select();
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var fill = MathF.Max(Motion.Towards("cs" + id, hovered) * 0.12f, Motion.Towards("csa" + id, active) * 0.25f);
        var dropping = false;
        if (character != null && draggedProfile is { } dragged && ImGui.BeginDragDropTarget())
        {
            dropping = true;
            if (!ImGui.AcceptDragDropPayload(ProfilePayload).IsNull && Config.Profiles.Find(p => p.Id == dragged) is { } profile)
            {
                profile.Character = character.Id;
                draggedProfile = null;
                plugin.SaveConfiguration();
                status = Loc.T("Chars.Assigned", profile.Name, character.Name);
                statusError = false;
            }

            ImGui.EndDragDropTarget();
        }

        if (dropping)
        {
            fill = 0.35f;
        }

        if (fill > 0.005f)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = fill }), 6f * S);
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var text = icon.ToIconString();
            var size = ImGui.CalcTextSize(text);
            drawList.AddText(new Vector2(pos.X + 8f * S, pos.Y + (height - size.Y) / 2f), ImGui.GetColorU32(active ? UiKit.Accent : UiKit.Muted), text);
        }

        var y = pos.Y + (height - ImGui.GetTextLineHeight()) / 2f;
        var countText = count.ToString();
        UiKit.FitText(drawList, new Vector2(pos.X + 32f * S, y), pos.X + width - ImGui.CalcTextSize(countText).X - 14f * S, ImGui.GetColorU32(ImGuiCol.Text), label);
        drawList.AddText(new Vector2(pos.X + width - ImGui.CalcTextSize(countText).X - 8f * S, y), ImGui.GetColorU32(UiKit.Muted), countText);

        if (character == null)
        {
            return;
        }

        if (hovered && draggedProfile == null)
        {
            ImGui.SetTooltip(Loc.T("Chars.CharacterTooltip"));
        }

        using var popup = ImRaii.ContextPopupItem("##charCtx" + character.Id);
        if (!popup)
        {
            return;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Pen, Loc.T("Chars.RenameCharacter")))
        {
            characterName = character.Name;
            renameCharacter = character.Id;
            openNewCharacter = true;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.TrashAlt, Loc.T("Chars.DeleteCharacter"), color: UiKit.Bad))
        {
            deleteCharacter = character.Id;
            openDeleteCharacter = true;
        }
    }

    private void DrawCharacterPopups()
    {
        if (openNewCharacter)
        {
            openNewCharacter = false;
            ImGui.OpenPopup("##newCharacter");
        }

        using (var popup = ImRaii.Popup("##newCharacter"))
        {
            if (popup)
            {
                ImGui.TextDisabled(Loc.T(renameCharacter == null ? "Chars.NewCharacter" : "Chars.RenameCharacter").ToUpperInvariant());
                if (ImGui.IsWindowAppearing())
                {
                    ImGui.SetKeyboardFocusHere();
                }

                ImGui.SetNextItemWidth(240f * S);
                var enter = ImGui.InputTextWithHint("##charName", Loc.T("Chars.CharacterNameHint"), ref characterName, 60, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
                using (ImRaii.Disabled(characterName.Trim().Length == 0))
                {
                    if ((ImGui.Button(Loc.T("Common.Save"), new Vector2(240f * S, 0f)) || enter) && characterName.Trim().Length > 0)
                    {
                        if (renameCharacter is { } rename && Config.Characters.Find(c => c.Id == rename) is { } existing)
                        {
                            existing.Name = characterName.Trim();
                        }
                        else
                        {
                            var created = new WardrobeCharacter { Name = characterName.Trim() };
                            Config.Characters.Add(created);
                            characterFilter = created.Id;
                            noCharacterFilter = false;
                        }

                        plugin.SaveConfiguration();
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
        }

        if (openDeleteCharacter)
        {
            openDeleteCharacter = false;
            ImGui.OpenPopup("##deleteCharacter");
        }

        var target = Config.Characters.Find(c => c.Id == deleteCharacter);
        if (UiKit.ConfirmPopup("##deleteCharacter", Loc.T("Chars.DeleteCharacterConfirm", target?.Name ?? string.Empty), Loc.T("Chars.DeleteCharacter")) && target != null)
        {
            foreach (var profile in Config.Profiles.Where(p => p.Character == target.Id))
            {
                profile.Character = null;
            }

            Config.Characters.Remove(target);
            plugin.SaveConfiguration();
        }
    }

    private void DrawCharacterCombo(WardrobeProfile profile)
    {
        if (Config.Characters.Count == 0)
        {
            return;
        }

        ImGui.Spacing();
        var current = Config.Characters.Find(c => c.Id == profile.Character);
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##profileCharacter", current?.Name ?? Loc.T("Chars.NoCharacter"));
        if (!combo)
        {
            return;
        }

        if (ImGui.Selectable(Loc.T("Chars.NoCharacter"), current == null))
        {
            profile.Character = null;
            plugin.SaveConfiguration();
        }

        foreach (var character in Config.Characters)
        {
            if (ImGui.Selectable(character.Name + "##pc" + character.Id, current == character))
            {
                profile.Character = character.Id;
                plugin.SaveConfiguration();
            }
        }
    }

    public Action? OpenPlugins { get; set; }

    private void DrawPluginsHint(WardrobeProfile profile)
    {
        if (!plugin.Honorific.Available && !plugin.Moodles.Available)
        {
            return;
        }

        var titleSet = plugin.Profiles.TitleSetFor(profile)?.Name ?? "–";
        var moodleSets = plugin.Profiles.MoodleSetsFor(profile);
        ImGui.Spacing();
        UiKit.Hint(Loc.T("Plugins.CharHint", titleSet, moodleSets.Count > 0 ? string.Join(", ", moodleSets.Select(m => m.Name)) : "–"));
        if (OpenPlugins != null && ImGuiComponents.IconButtonWithText(FontAwesomeIcon.PuzzlePiece, Loc.T("Plugins.OpenFromChar")))
        {
            OpenPlugins();
        }
    }

    private string customizeSearch = string.Empty;
    private string moodleSearch = string.Empty;

    internal void DrawMoodleList(List<Guid> moodleIds, List<Guid> presetIds, Action onChanged)
    {
        var moodles = plugin.Moodles;
        if (!moodles.Available)
        {
            UiKit.Hint(Loc.T("Moodles.NotRunning"));
        }

        var known = moodles.Moodles();
        var knownPresets = moodles.Presets();
        var changed = false;
        var iconSize = ImGui.GetFrameHeight();
        foreach (var presetId in presetIds.ToList())
        {
            using var id = ImRaii.PushId("mp" + presetId);
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                presetIds.Remove(presetId);
                changed = true;
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.LayerGroup.ToIconString());
            }

            ImGui.SameLine();
            var preset = knownPresets.FirstOrDefault(p => p.Id == presetId);
            ImGui.TextUnformatted(preset?.Path ?? Loc.T("Moodles.Missing"));
        }

        foreach (var moodleId in moodleIds.ToList())
        {
            using var id = ImRaii.PushId("m" + moodleId);
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                moodleIds.Remove(moodleId);
                changed = true;
            }

            ImGui.SameLine();
            var moodle = known.FirstOrDefault(m => m.Id == moodleId);
            if (moodle != null && plugin.GameIcon(moodle.Icon) is { } icon)
            {
                ImGui.Image(icon, new Vector2(iconSize * 0.75f, iconSize));
                ImGui.SameLine();
            }

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(moodle?.Title ?? Loc.T("Moodles.Missing"));
            if (moodle != null && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(moodle.Path);
            }
        }

        if (moodleIds.Count == 0 && presetIds.Count == 0)
        {
            UiKit.Hint(Loc.T("Moodles.Empty"));
        }

        using (ImRaii.Disabled(!moodles.Available))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Moodles.Add")))
            {
                moodleSearch = string.Empty;
                moodles.Moodles(true);
                ImGui.OpenPopup("##addMoodle");
            }
        }

        ImGui.SetNextWindowSizeConstraints(new Vector2(280f * S, 0f), new Vector2(420f * S, 420f * S));
        using (var popup = ImRaii.Popup("##addMoodle"))
        {
            if (popup)
            {
                if (ImGui.IsWindowAppearing())
                {
                    ImGui.SetKeyboardFocusHere();
                }

                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##moodleSearch", Loc.T("Moodles.Search"), ref moodleSearch, 60);
                var presetMatches = knownPresets.Where(p => !presetIds.Contains(p.Id) && (moodleSearch.Length == 0 || p.Path.Contains(moodleSearch, StringComparison.OrdinalIgnoreCase))).ToList();
                if (presetMatches.Count > 0)
                {
                    ImGui.TextDisabled(Loc.T("Moodles.Presets").ToUpperInvariant());
                    foreach (var preset in presetMatches)
                    {
                        if (ImGui.Selectable(preset.Path + "##p" + preset.Id))
                        {
                            presetIds.Add(preset.Id);
                            changed = true;
                        }
                    }

                    ImGui.Separator();
                }

                ImGui.TextDisabled(Loc.T("Moodles.Single").ToUpperInvariant());
                foreach (var moodle in known.Where(m => !moodleIds.Contains(m.Id) && (moodleSearch.Length == 0 || m.Path.Contains(moodleSearch, StringComparison.OrdinalIgnoreCase) || m.Title.Contains(moodleSearch, StringComparison.OrdinalIgnoreCase))))
                {
                    var start = ImGui.GetCursorPosX();
                    if (plugin.GameIcon(moodle.Icon) is { } icon)
                    {
                        ImGui.Image(icon, new Vector2(ImGui.GetTextLineHeight() * 0.75f, ImGui.GetTextLineHeight()));
                        ImGui.SameLine();
                    }
                    else
                    {
                        ImGui.SetCursorPosX(start + ImGui.GetTextLineHeight() * 0.75f + ImGui.GetStyle().ItemSpacing.X);
                    }

                    if (ImGui.Selectable(moodle.Path + "##m" + moodle.Id))
                    {
                        moodleIds.Add(moodle.Id);
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            plugin.SaveConfiguration();
            onChanged();
        }
    }

    private void DrawCustomizePlus(WardrobeProfile profile)
    {
        var cplus = plugin.CustomizePlus;
        if (!cplus.Available && profile.CustomizeProfile == null)
        {
            return;
        }

        UiKit.Section(Loc.T("CPlus.Header"));
        if (!cplus.Available)
        {
            UiKit.Hint(Loc.T("CPlus.NotRunning"));
        }

        var list = cplus.Profiles();
        var current = profile.CustomizeProfile is { } id ? list.FirstOrDefault(p => p.Id == id) : null;
        var preview = profile.CustomizeProfile == null ? Loc.T("CPlus.None") : current?.Path ?? Loc.T("CPlus.MissingShort");
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##cplus", preview, ImGuiComboFlags.HeightLarge))
        {
            if (combo)
            {
                if (ImGui.IsWindowAppearing())
                {
                    customizeSearch = string.Empty;
                    cplus.Profiles(true);
                    ImGui.SetKeyboardFocusHere();
                }

                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##cplusSearch", Loc.T("CPlus.Search"), ref customizeSearch, 60);
                if (ImGui.Selectable(Loc.T("CPlus.None"), profile.CustomizeProfile == null))
                {
                    profile.CustomizeProfile = null;
                    Changed();
                }

                foreach (var entry in list.Where(p => customizeSearch.Length == 0 || p.Path.Contains(customizeSearch, StringComparison.OrdinalIgnoreCase)))
                {
                    if (ImGui.Selectable(entry.Path + "##cp" + entry.Id, entry.Id == profile.CustomizeProfile))
                    {
                        profile.CustomizeProfile = entry.Id;
                        Changed();
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(Loc.T(entry.Enabled ? "CPlus.EnabledThere" : "CPlus.DisabledThere"));
                    }
                }
            }
        }

        if (profile.CustomizeProfile != null && current == null && cplus.Available)
        {
            ImGui.TextColored(UiKit.Warn, Loc.T("CPlus.Missing"));
        }

        UiKit.Hint(Loc.T(profile.CustomizeProfile == null ? "CPlus.NoneHint" : "CPlus.Hint"));

        void Changed()
        {
            plugin.SaveConfiguration();
            if (plugin.Profiles.Active == profile)
            {
                cplus.Apply(profile);
            }
        }
    }

    private static Vector4 TitleColor(HonorificTitle title) => title.Color is { } c ? new Vector4(c, 1f) : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];

    private int editingTitle = -1;
    private Guid editingTitleOf;

    private static readonly string[] GradientSets =
    {
        "Pride Rainbow", "Transgender", "Lesbian", "Bisexual", "Black & White", "Black & Red", "Black & Blue", "Black & Yellow",
        "Black & Green", "Black & Pink", "Black & Cyan", "Cherry Blossom", "Golden", "Pastel Rainbow", "Dark Rainbow", "Non-binary",
    };

    internal void DrawCharacterTitles(WardrobeCharacter owner)
    {
        var honorific = plugin.Honorific;
        if (!honorific.Available)
        {
            UiKit.Hint(Loc.T("Title.NoHonorific"));
        }

        if (editingTitleOf != owner.Id)
        {
            editingTitleOf = owner.Id;
            editingTitle = -1;
        }

        var changed = false;
        var rotate = owner.TitleRotate && owner.Titles.Count > 1;
        var activeIndex = Math.Clamp(owner.TitleActive, 0, Math.Max(0, owner.Titles.Count - 1));
        var remove = -1;
        var copy = -1;
        for (var i = 0; i < owner.Titles.Count; i++)
        {
            var title = owner.Titles[i];
            using var id = ImRaii.PushId("title" + i);
            var used = rotate || i == activeIndex;
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var rowHeight = ImGui.GetFrameHeight() + 6f * S;
            var buttons = ImGui.GetFrameHeight() * 3f + ImGui.GetStyle().ItemSpacing.X * 3f;
            if (ImGui.InvisibleButton("##row", new Vector2(MathF.Max(1f, width - buttons), rowHeight)))
            {
                editingTitle = editingTitle == i ? -1 : i;
            }

            var hovered = ImGui.IsItemHovered();
            var drawList = ImGui.GetWindowDrawList();
            var open = editingTitle == i;
            drawList.AddRectFilled(pos, pos + new Vector2(width, rowHeight), ImGui.GetColorU32(UiKit.Accent with { W = open ? 0.16f : hovered ? 0.1f : 0.05f }), 6f * S);
            var text = (title.IsPrefix ? "《" + title.Title + "》 " + Loc.T("Title.NamePlaceholder") : Loc.T("Title.NamePlaceholder") + " 《" + title.Title + "》");
            var textPos = pos + new Vector2(8f * S, (rowHeight - ImGui.GetTextLineHeight()) / 2f);
            if (title.Glow is { } glow && title.GradientColourSet == null)
            {
                var glowColor = ImGui.GetColorU32(new Vector4(glow, 0.55f));
                foreach (var offset in new[] { new Vector2(-1f, 0f), new Vector2(1f, 0f), new Vector2(0f, -1f), new Vector2(0f, 1f) })
                {
                    drawList.AddText(textPos + offset * S, glowColor, text);
                }
            }

            UiKit.FitText(drawList, textPos, pos.X + width - buttons - 8f * S, ImGui.GetColorU32(used ? TitleColor(title) : TitleColor(title) with { W = 0.45f }), text);
            if (hovered)
            {
                ImGui.SetTooltip(Loc.T("Title.EditTooltip") + (title.GradientColourSet is { } set ? "\n" + Loc.T("Title.GradientNow", GradientName(set)) : string.Empty));
            }

            ImGui.SameLine(width - buttons + ImGui.GetStyle().ItemSpacing.X);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3f * S);
            using (ImRaii.Disabled(rotate))
            {
                using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Warn, !rotate && i == activeIndex))
                {
                    if (ImGuiComponents.IconButton(FontAwesomeIcon.Star))
                    {
                        owner.TitleActive = i;
                        changed = true;
                    }
                }
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(Loc.T(rotate ? "Title.StarRotating" : i == activeIndex ? "Title.StarActive" : "Title.StarSet"));
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Copy))
            {
                copy = i;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Title.Copy"));
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times))
            {
                remove = i;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Title.Remove"));
            }

            ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + rowHeight + 3f * S));
            ImGui.Dummy(Vector2.Zero);
            if (open)
            {
                changed |= DrawTitleEditor(title);
            }
        }

        if (copy >= 0)
        {
            owner.Titles.Insert(copy + 1, Clone(owner.Titles[copy]));
            editingTitle = copy + 1;
            changed = true;
        }
        else if (remove >= 0)
        {
            owner.Titles.RemoveAt(remove);
            editingTitle = -1;
            if (owner.TitleActive >= owner.Titles.Count)
            {
                owner.TitleActive = Math.Max(0, owner.Titles.Count - 1);
            }

            changed = true;
        }

        if (owner.Titles.Count == 0)
        {
            UiKit.Hint(Loc.T("Title.Empty"));
        }

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Title.Add")))
        {
            savedTitles = honorific.SavedTitles();
            newTitle = string.Empty;
            ImGui.OpenPopup("##addTitle");
        }

        using (var popup = ImRaii.Popup("##addTitle"))
        {
            if (popup)
            {
                if (DrawAddTitle(owner))
                {
                    changed = true;
                    editingTitle = -1;
                }
            }
        }

        if (owner.Titles.Count > 1)
        {
            ImGui.Spacing();
            var rotateOn = owner.TitleRotate;
            if (UiKit.Toggle(Loc.T("Title.Rotate") + "##titleRotate", ref rotateOn))
            {
                owner.TitleRotate = rotateOn;
                changed = true;
            }

            if (owner.TitleRotate)
            {
                ImGui.SetNextItemWidth(-1);
                var seconds = owner.TitleSeconds;
                if (ImGui.SliderInt("##titleSeconds", ref seconds, 3, 600, Loc.T("Title.Seconds")))
                {
                    owner.TitleSeconds = seconds;
                    changed = true;
                }

                var random = owner.TitleRandom;
                if (ImGui.Checkbox(Loc.T("Title.Random"), ref random))
                {
                    owner.TitleRandom = random;
                    changed = true;
                }
            }
            else
            {
                UiKit.Hint(Loc.T("Title.RotateOffHint"));
            }
        }

        if (changed)
        {
            plugin.SaveConfiguration();
            plugin.Profiles.ReapplyPluginExtras();
        }
    }

    private static string GradientName(int set) => set == -1 ? Loc.T("Title.TwoColours") : set >= 0 && set < GradientSets.Length ? GradientSets[set] : "?";

    private bool DrawTitleEditor(HonorificTitle title)
    {
        var changed = false;
        ImGui.Indent(8f * S);
        var text = title.Title;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##titleText", Loc.T("Title.NewHint"), ref text, 32))
        {
            title.Title = text;
            changed = true;
        }

        if (UiKit.Chip(Loc.T("Title.Prefix"), title.IsPrefix, "tprefix"))
        {
            title.IsPrefix = true;
            changed = true;
        }

        ImGui.SameLine();
        if (UiKit.Chip(Loc.T("Title.Suffix"), !title.IsPrefix, "tsuffix"))
        {
            title.IsPrefix = false;
            changed = true;
        }

        changed |= OptionalColor(Loc.T("Title.Color"), "tcolor", title.Color, v => title.Color = v);

        var supporter = plugin.Honorific.IsSupporter();
        var mode = title.GradientColourSet is { } set ? (set == -1 ? 2 : 3) : title.Glow != null ? 1 : 0;
        var modeLabels = new[] { Loc.T("Title.GlowNone"), Loc.T("Title.GlowSolid"), Loc.T("Title.TwoColours"), Loc.T("Title.GlowPreset") };
        ImGui.TextDisabled(Loc.T("Title.Glow"));
        for (var m = 0; m < modeLabels.Length; m++)
        {
            if (m >= 2 && !supporter && mode != m)
            {
                continue;
            }

            if (m > 0)
            {
                ImGui.SameLine();
            }

            if (UiKit.Chip(modeLabels[m], mode == m, "tglow" + m) && mode != m)
            {
                switch (m)
                {
                    case 0:
                        title.Glow = null;
                        title.GradientColourSet = null;
                        title.GradientAnimationStyle = null;
                        break;
                    case 1:
                        title.Glow ??= new Vector3(1f, 1f, 1f);
                        title.GradientColourSet = null;
                        title.GradientAnimationStyle = null;
                        break;
                    case 2:
                        title.GradientColourSet = -1;
                        title.Glow ??= new Vector3(1f, 0f, 0f);
                        title.Color3 ??= new Vector3(0f, 1f, 0f);
                        title.GradientAnimationStyle ??= 1;
                        break;
                    default:
                        title.GradientColourSet = 0;
                        title.GradientAnimationStyle ??= 1;
                        break;
                }

                mode = m;
                changed = true;
            }
        }

        if (mode == 1 && title.Glow is { } glow)
        {
            var value = glow;
            if (ImGui.ColorEdit3(Loc.T("Title.GlowColor") + "##tglowc", ref value, ImGuiColorEditFlags.NoInputs))
            {
                title.Glow = value;
                changed = true;
            }
        }

        if (mode == 2)
        {
            var first = title.Glow ?? new Vector3(1f, 0f, 0f);
            if (ImGui.ColorEdit3("##tg1", ref first, ImGuiColorEditFlags.NoInputs))
            {
                title.Glow = first;
                changed = true;
            }

            ImGui.SameLine();
            var second = title.Color3 ?? new Vector3(0f, 1f, 0f);
            if (ImGui.ColorEdit3(Loc.T("Title.TwoColoursPick") + "##tg2", ref second, ImGuiColorEditFlags.NoInputs))
            {
                title.Color3 = second;
                changed = true;
            }
        }

        if (mode == 3)
        {
            ImGui.SetNextItemWidth(-1);
            using (var combo = ImRaii.Combo("##tpreset", GradientName(title.GradientColourSet ?? 0)))
            {
                if (combo)
                {
                    for (var i = 0; i < GradientSets.Length; i++)
                    {
                        if (ImGui.Selectable(GradientSets[i], title.GradientColourSet == i))
                        {
                            title.GradientColourSet = i;
                            changed = true;
                        }
                    }
                }
            }
        }

        if (mode >= 2)
        {
            var animations = new[] { (1, Loc.T("Title.AnimWave")), (0, Loc.T("Title.AnimPulse")), (2, Loc.T("Title.AnimStatic")) };
            ImGui.TextDisabled(Loc.T("Title.Animation"));
            var firstChip = true;
            foreach (var (value, label) in animations)
            {
                if (!firstChip)
                {
                    ImGui.SameLine();
                }

                firstChip = false;
                if (UiKit.Chip(label, (title.GradientAnimationStyle ?? 2) == value, "tanim" + value))
                {
                    title.GradientAnimationStyle = value;
                    changed = true;
                }
            }
        }

        if (!supporter)
        {
            UiKit.Hint(Loc.T("Title.SupporterHint"));
        }

        ImGui.Unindent(8f * S);
        ImGui.Spacing();
        return changed;
    }

    private static bool OptionalColor(string label, string id, Vector3? current, Action<Vector3?> set)
    {
        var on = current != null;
        var changed = false;
        if (ImGui.Checkbox(label + "##" + id + "on", ref on))
        {
            set(on ? Vector3.One : null);
            changed = true;
        }

        if (on)
        {
            ImGui.SameLine();
            var value = current ?? Vector3.One;
            if (ImGui.ColorEdit3("##" + id, ref value, ImGuiColorEditFlags.NoInputs))
            {
                set(value);
                changed = true;
            }
        }

        return changed;
    }

    private bool DrawAddTitle(WardrobeCharacter owner)
    {
        var added = false;
        var saved = savedTitles ?? new List<HonorificTitle>();
        if (saved.Count > 0)
        {
            ImGui.TextDisabled(Loc.T("Title.FromHonorific").ToUpperInvariant());
            foreach (var title in saved)
            {
                var already = owner.Titles.Any(t => t.Title == title.Title && t.IsPrefix == title.IsPrefix);
                using (ImRaii.PushColor(ImGuiCol.Text, TitleColor(title)))
                {
                    if (ImGui.Selectable("《" + title.Title + "》" + (title.IsPrefix ? "  (" + Loc.T("Title.Prefix") + ")" : string.Empty) + "##st" + saved.IndexOf(title), already, already ? ImGuiSelectableFlags.Disabled : ImGuiSelectableFlags.None))
                    {
                        owner.Titles.Add(new HonorificTitle
                        {
                            Title = title.Title,
                            IsPrefix = title.IsPrefix,
                            Color = title.Color,
                            Glow = title.Glow,
                            Color3 = title.Color3,
                            GradientColourSet = title.GradientColourSet,
                            GradientAnimationStyle = title.GradientAnimationStyle,
                        });
                        added = true;
                    }
                }
            }

            ImGui.Separator();
        }

        var others = Config.Characters.Where(c => c.Id != owner.Id && c.Titles.Count > 0).ToList();
        if (others.Count > 0)
        {
            ImGui.TextDisabled(Loc.T("Title.FromCharacters").ToUpperInvariant());
            foreach (var other in others)
            {
                using var menu = ImRaii.Menu(other.Name + "##oc" + other.Id);
                if (!menu)
                {
                    continue;
                }

                if (ImGui.MenuItem(Loc.T("Title.CopyAll")))
                {
                    foreach (var title in other.Titles.Where(t => owner.Titles.All(o => o.Title != t.Title || o.IsPrefix != t.IsPrefix)))
                    {
                        owner.Titles.Add(Clone(title));
                    }

                    added = true;
                }

                ImGui.Separator();
                foreach (var title in other.Titles)
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, TitleColor(title)))
                    {
                        if (ImGui.MenuItem("《" + title.Title + "》##ot" + other.Titles.IndexOf(title)))
                        {
                            owner.Titles.Add(Clone(title));
                            added = true;
                        }
                    }
                }
            }

            ImGui.Separator();
        }

        ImGui.TextDisabled(Loc.T("Title.New").ToUpperInvariant());
        ImGui.SetNextItemWidth(260f * S);
        var enter = ImGui.InputTextWithHint("##newTitle", Loc.T("Title.NewHint"), ref newTitle, 32, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.Checkbox(Loc.T("Title.Prefix"), ref newTitlePrefix);
        ImGui.SameLine();
        ImGui.Checkbox(Loc.T("Title.Color") + "##useColor", ref newTitleUseColor);
        if (newTitleUseColor)
        {
            ImGui.SameLine();
            ImGui.ColorEdit3("##titleColor", ref newTitleColor, ImGuiColorEditFlags.NoInputs);
        }

        using (ImRaii.Disabled(newTitle.Trim().Length == 0))
        {
            if ((ImGui.Button(Loc.T("Title.AddNew"), new Vector2(260f * S, 0f)) || enter) && newTitle.Trim().Length > 0)
            {
                owner.Titles.Add(new HonorificTitle { Title = newTitle.Trim(), IsPrefix = newTitlePrefix, Color = newTitleUseColor ? newTitleColor : null });
                newTitle = string.Empty;
                added = true;
            }
        }

        return added;
    }

    private static HonorificTitle Clone(HonorificTitle title) => new()
    {
        Title = title.Title,
        IsPrefix = title.IsPrefix,
        Color = title.Color,
        Glow = title.Glow,
        Color3 = title.Color3,
        GradientColourSet = title.GradientColourSet,
        GradientAnimationStyle = title.GradientAnimationStyle,
    };
}
