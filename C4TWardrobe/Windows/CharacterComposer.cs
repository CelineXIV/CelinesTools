using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Windows;

internal sealed class CharacterComposer
{
    private readonly Plugin plugin;
    private JObject? baseState;
    private JObject? stateBefore;
    private Guid? editing;
    private WardrobeProfile? editingProfile;
    private string name = string.Empty;
    private readonly Dictionary<int, Guid> chosen = new();
    private bool dirty;
    private long previewAt;
    private string? error;
    private int pickCategory = -1;
    private bool openPicker;
    private BaseLookEditor? baseEditor;
    private string pickSearch = string.Empty;

    public CharacterComposer(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public bool Active => baseState != null;

    public Action<WardrobeProfile, bool>? Saved { get; set; }

    public Action<int>? CreatePart { get; set; }

    private static float S => ImGuiHelpers.GlobalScale;

    private Configuration Config => plugin.Configuration;

    private LookParts Looks => plugin.Looks;

    public bool Open(WardrobeProfile? profile)
    {
        stateBefore = plugin.Wardrobe.CurrentState();
        chosen.Clear();
        error = null;
        editingProfile = profile;
        editing = profile?.BaseLook;
        baseState = profile != null ? plugin.Profiles.BaseState(profile) : null;
        if (baseState == null && stateBefore != null)
        {
            baseState = new JObject
            {
                ["Customize"] = stateBefore["Customize"]?.DeepClone() ?? new JObject(),
                ["Parameters"] = stateBefore["Parameters"]?.DeepClone() ?? new JObject(),
            };
        }

        if (baseState == null)
        {
            return false;
        }

        name = profile?.Name ?? string.Empty;
        if (profile != null)
        {
            foreach (var (category, part) in profile.Parts)
            {
                if (Config.LookParts.Any(p => p.Id == part))
                {
                    chosen[category] = part;
                }
            }
        }

        dirty = profile == null;
        previewAt = Environment.TickCount64;
        return true;
    }

    public void Close(bool restore = true)
    {
        if (restore && stateBefore != null)
        {
            plugin.Wardrobe.ApplyState(stateBefore);
        }

        plugin.Wardrobe.ClearLookParts(false);
        if (plugin.Profiles.Active is { } active)
        {
            plugin.Profiles.ApplyBodyOnly();
            plugin.Profiles.ApplyParts(active);
        }
        else
        {
            plugin.Wardrobe.ClearBody();
        }

        baseState = null;
        stateBefore = null;
        editingProfile = null;
    }

    public void Choose(int category, LookPart part)
    {
        if (!Active)
        {
            return;
        }

        chosen[category] = part.Id;
        Touch();
    }

    private void Touch()
    {
        dirty = true;
        previewAt = Environment.TickCount64 + 150;
    }

    private int Race => LookParts.Value(baseState!, "Race");

    private int Gender => LookParts.Value(baseState!, "Gender");

    private LookPart? Part(int category) => chosen.TryGetValue(category, out var id) ? Config.LookParts.Find(p => p.Id == id) : null;

    private JObject Merged() => plugin.Profiles.Merge(baseState!, chosen);

    private List<WardrobeMod> Mods() => LookParts.Categories.Select(c => Part(c.Id)).Where(p => p != null).SelectMany(p => p!.Mods)
        .GroupBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    private void Preview()
    {
        if (previewAt == 0 || Environment.TickCount64 < previewAt)
        {
            return;
        }

        previewAt = 0;
        var merged = Merged();
        JObject? look = null;
        if (plugin.Wardrobe.CurrentState() is { } current)
        {
            current["Customize"] = merged["Customize"];
            current["Parameters"] = merged["Parameters"];
            look = LookParts.WithoutEquipment(current);
        }

        var wardrobe = plugin.Wardrobe;
        if (!wardrobe.PenumbraAvailable)
        {
            if (look != null)
            {
                Looks.SetLook(look);
            }

            return;
        }

        foreach (var category in LookParts.Categories)
        {
            if (category.Id == LookParts.BodyCategory)
            {
                continue;
            }

            var slot = (byte)(WardrobeService.LookSlotBase + category.Id);
            if (Part(category.Id) is { Mods.Count: > 0 } part)
            {
                wardrobe.ClearSlotMods(slot, false);
                wardrobe.ApplySlotMods(slot, part.Mods, Looks.Rivals(part), false);
            }
            else
            {
                wardrobe.ClearSlotMods(slot, false);
            }
        }

        if (Part(LookParts.BodyCategory) is { } body)
        {
            wardrobe.ApplyBody(body.Mods, plugin.Profiles.OtherBodyMods(body));
        }
        else
        {
            plugin.Profiles.ApplyBodyOnly();
        }

        if (look != null)
        {
            Looks.SetLook(look);
        }
    }

    public void Draw(float height)
    {
        if (baseState == null)
        {
            return;
        }

        if (baseEditor?.Active == true)
        {
            baseEditor.Draw(height);
            return;
        }

        Preview();
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, (editingProfile == null ? Loc.T("Composer.TitleNew") : Loc.T("Composer.Title")).ToUpperInvariant());
        }

        if (dirty)
        {
            ImGui.SameLine(0, 12f * S);
            ImGui.TextColored(UiKit.Warn, "● " + Loc.T("Outfit.Unsaved"));
        }

        UiKit.Hint(Loc.T("Composer.Hint"));
        ImGui.Spacing();
        ImGui.SetNextItemWidth(MathF.Min(320f * S, ImGui.GetContentRegionAvail().X * 0.5f));
        if (ImGui.InputTextWithHint("##composerName", Loc.T("Composer.NameHint"), ref name, 60))
        {
            dirty = true;
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!dirty || string.IsNullOrWhiteSpace(name)))
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Outfit.Save")))
            {
                Save();
                if (baseState == null)
                {
                    return;
                }
            }
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Times, dirty ? Loc.T("Outfit.Discard") : Loc.T("Outfit.Close")))
        {
            Close();
            return;
        }

        if (error != null)
        {
            ImGui.TextColored(UiKit.Bad, error);
        }

        ImGui.Spacing();
        using var child = ImRaii.Child("##composerRows", new Vector2(-1, -1));
        DrawBaseRow();
        var race = Race;
        foreach (var category in LookParts.Categories)
        {
            if (category.Key == "Ears" && race != 8 && Part(category.Id) == null && !AnyFitting(category.Id))
            {
                continue;
            }

            if (category.Key == "Tail" && race is not (4 or 6 or 7) && Part(category.Id) == null && !AnyFitting(category.Id))
            {
                continue;
            }

            DrawRow(category);
        }

        DrawPicker();
    }

    private void DrawBaseRow()
    {
        using var id = ImRaii.PushId("baseRow");
        var automation = plugin.OutfitAutomation;
        var gender = Gender;
        var width = ImGui.GetContentRegionAvail().X;
        var height = 58f * S;
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.1f }), 8f * S);
        drawList.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.45f }), 8f * S);
        var thumb = height - 10f * S;
        var thumbPos = pos + new Vector2(5f * S);
        drawList.AddRectFilled(thumbPos, thumbPos + new Vector2(thumb), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 6f * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.UserAlt.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            drawList.AddText(thumbPos + (new Vector2(thumb) - glyphSize) / 2f, ImGui.GetColorU32(UiKit.Accent with { W = 0.8f }), glyph);
        }

        var editLabel = Loc.T("Composer.BaseEditShort");
        var takeLabel = Loc.T("Composer.BaseTakeShort");
        var buttons = ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.UserEdit, editLabel) + ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.FileImport, takeLabel) + ImGui.GetStyle().ItemSpacing.X + 10f * S;
        var x = thumbPos.X + thumb + 10f * S;
        var right = pos.X + width - buttons - 8f * S;
        drawList.AddText(new Vector2(x, pos.Y + 7f * S), ImGui.GetColorU32(UiKit.Muted), Loc.T("Composer.BaseRow").ToUpperInvariant());
        var title = automation.RaceName((uint)Race, gender) + " · " + automation.TribeName((uint)LookParts.Value(baseState!, "Clan"), gender) + " · " + Loc.T(gender == 0 ? "Look.Male" : "Look.Female");
        UiKit.FitText(drawList, new Vector2(x, pos.Y + 9f * S + ImGui.GetTextLineHeight()), right, ImGui.GetColorU32(ImGuiCol.Text), title);
        UiKit.FitText(drawList, new Vector2(x, pos.Y + 11f * S + ImGui.GetTextLineHeight() * 2f), right, ImGui.GetColorU32(UiKit.Muted), Loc.T("Composer.BaseRowHint"));

        ImGui.SetCursorScreenPos(new Vector2(pos.X + width - buttons, pos.Y + (height - ImGui.GetFrameHeight()) / 2f));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.UserEdit, editLabel))
        {
            baseEditor ??= new BaseLookEditor(plugin);
            baseEditor.OpenInline(baseState!, result =>
            {
                if (result != null)
                {
                    baseState = new JObject
                    {
                        ["Customize"] = result["Customize"]?.DeepClone() ?? new JObject(),
                        ["Parameters"] = result["Parameters"]?.DeepClone() ?? new JObject(),
                    };
                }

                Touch();
            });
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Composer.BaseTooltip"));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FileImport, takeLabel))
        {
            ImGui.OpenPopup("##baseTake");
        }

        using (var takeMenu = ImRaii.Popup("##baseTake"))
        {
            if (takeMenu)
            {
                ImGui.TextDisabled(Loc.T("Composer.BaseTakeHint").ToUpperInvariant());
                if (UiKit.MenuItem(FontAwesomeIcon.User, Loc.T("Composer.BaseFromCurrent")) && stateBefore != null)
                {
                    baseState = new JObject
                    {
                        ["Customize"] = stateBefore["Customize"]?.DeepClone() ?? new JObject(),
                        ["Parameters"] = stateBefore["Parameters"]?.DeepClone() ?? new JObject(),
                    };
                    Touch();
                }

                foreach (var other in Config.Profiles.Where(p => p != editingProfile && p.BaseLook != null))
                {
                    if (UiKit.MenuItem(FontAwesomeIcon.UserAlt, other.Name + "##take" + other.Id) && plugin.Profiles.BaseState(other) is { } taken)
                    {
                        baseState = taken;
                        Touch();
                    }
                }
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + height + 6f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private HashSet<Guid> worn = new();
    private long wornAt;

    private bool AnyFitting(int category) => Config.LookParts.Any(p => p.Category == category && Looks.Fits(p, Race, Gender));

    private void DrawRow(LookCategory category)
    {
        using var id = ImRaii.PushId("row" + category.Id);
        var part = Part(category.Id);
        var width = ImGui.GetContentRegionAvail().X;
        var height = 58f * S;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##row", new Vector2(width - ImGui.GetFrameHeight() - 8f * S, height));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var h = Motion.Towards("comprow" + category.Id, hovered);
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = 0.04f + 0.08f * h + (part != null ? 0.06f : 0f) }), 8f * S);
        drawList.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = part != null ? 0.45f : 0.12f + 0.3f * h }), 8f * S);

        var thumb = height - 10f * S;
        var thumbPos = pos + new Vector2(5f * S);
        LookPartsPage.DrawThumb(plugin, drawList, part, category, thumbPos, thumb);

        var x = thumbPos.X + thumb + 10f * S;
        var right = pos.X + width - ImGui.GetFrameHeight() - 16f * S;
        drawList.AddText(new Vector2(x, pos.Y + 7f * S), ImGui.GetColorU32(UiKit.Muted), LookParts.CategoryName(category.Id).ToUpperInvariant());
        var title = part?.Name ?? Loc.T("Composer.KeepBase");
        UiKit.FitText(drawList, new Vector2(x, pos.Y + 9f * S + ImGui.GetTextLineHeight()), right, ImGui.GetColorU32(part != null ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] : UiKit.Muted), title);
        if (part is { Mods.Count: > 0 })
        {
            UiKit.FitText(drawList, new Vector2(x, pos.Y + 11f * S + ImGui.GetTextLineHeight() * 2f), right, ImGui.GetColorU32(UiKit.Accent), "Mods: " + string.Join(", ", part.Mods.Select(m => m.Name)));
        }

        if (hovered)
        {
            ImGui.SetTooltip(Loc.T("Composer.RowTooltip"));
        }

        if (clicked)
        {
            pickCategory = category.Id;
            pickSearch = string.Empty;
            openPicker = true;
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X + width - ImGui.GetFrameHeight() - 6f * S, pos.Y + (height - ImGui.GetFrameHeight()) / 2f));
        if (part != null)
        {
            if (ImGuiComponents.IconButton("##clear", FontAwesomeIcon.Times))
            {
                chosen.Remove(category.Id);
                plugin.Wardrobe.ClearSlotMods((byte)(WardrobeService.LookSlotBase + category.Id), false);
                Touch();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Composer.Clear"));
            }
        }
        else
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.ChevronDown.ToIconString();
                var glyphSize = ImGui.CalcTextSize(glyph);
                var at = ImGui.GetCursorScreenPos() + (new Vector2(ImGui.GetFrameHeight()) - glyphSize) / 2f;
                ImGui.GetWindowDrawList().AddText(at, ImGui.GetColorU32(UiKit.Muted with { W = 0.4f + 0.5f * h }), glyph);
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + height + 6f * S));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawPicker()
    {
        if (openPicker)
        {
            openPicker = false;
            ImGui.OpenPopup("##partPicker");
        }

        ImGui.SetNextWindowSize(new Vector2(380f, 420f) * S);
        using var popup = ImRaii.Popup("##partPicker");
        if (!popup || pickCategory < 0)
        {
            return;
        }

        var category = LookParts.Category(pickCategory);
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, LookParts.CategoryName(category.Id).ToUpperInvariant());
        }

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
            wornAt = 0;
        }

        if (Environment.TickCount64 - wornAt > 1500)
        {
            wornAt = Environment.TickCount64;
            worn = Looks.WornParts();
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##pickSearch", Loc.T("LookPart.Search"), ref pickSearch, 60);
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Composer.NewFromCurrent"), null, null, null, new Vector2(-1, 0)))
        {
            CreatePart?.Invoke(category.Id);
            ImGui.CloseCurrentPopup();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Composer.NewFromCurrentTooltip"));
        }

        using var list = ImRaii.Child("##pickList", new Vector2(-1, -1));
        var parts = Config.LookParts.Where(p => p.Category == category.Id && (pickSearch.Length == 0 || p.Name.Contains(pickSearch, StringComparison.OrdinalIgnoreCase))).ToList();
        var race = Race;
        var gender = Gender;
        var fitting = parts.Where(p => Looks.Fits(p, race, gender)).ToList();
        var others = parts.Except(fitting).ToList();
        if (parts.Count == 0)
        {
            UiKit.Hint(Loc.T("Composer.NoParts"));
        }

        foreach (var part in fitting.OrderByDescending(p => worn.Contains(p.Id)).Concat(others))
        {
            using var id = ImRaii.PushId(part.Id.ToString());
            var fits = fitting.Contains(part);
            var pos = ImGui.GetCursorScreenPos();
            var rowHeight = 40f * S;
            var selected = chosen.TryGetValue(category.Id, out var current) && current == part.Id;
            if (ImGui.Selectable("##pick", selected, ImGuiSelectableFlags.None, new Vector2(0f, rowHeight)))
            {
                chosen[category.Id] = part.Id;
                Touch();
                ImGui.CloseCurrentPopup();
            }

            var drawList = ImGui.GetWindowDrawList();
            LookPartsPage.DrawThumb(plugin, drawList, part, category, pos + new Vector2(2f * S), rowHeight - 4f * S);
            var x = pos.X + rowHeight + 8f * S;
            var isWorn = worn.Contains(part.Id);
            var nameRight = pos.X + ImGui.GetContentRegionAvail().X;
            if (isWorn)
            {
                var badge = Loc.T("Wardrobe.Worn");
                var badgeSize = ImGui.CalcTextSize(badge);
                var at = new Vector2(nameRight - badgeSize.X - 14f * S, pos.Y + 3f * S);
                drawList.AddRectFilled(at, at + badgeSize + new Vector2(12f, 2f) * S, ImGui.GetColorU32(UiKit.Good with { W = 0.85f }), 8f * S);
                drawList.AddText(at + new Vector2(6f, 1f) * S, ImGui.GetColorU32(new Vector4(0.05f, 0.1f, 0.05f, 1f)), badge);
                nameRight = at.X - 6f * S;
            }

            UiKit.FitText(drawList, new Vector2(x, pos.Y + 3f * S), nameRight, ImGui.GetColorU32(isWorn ? UiKit.Good : fits ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] : UiKit.Muted), part.Name);
            var sub = (part.Mods.Count > 0 ? "Mods: " + string.Join(", ", part.Mods.Select(m => m.Name)) : Loc.T("LookPart.NoMods"))
                + (fits ? string.Empty : "  ·  " + Loc.T("Composer.OtherRace", plugin.OutfitAutomation.RaceName((uint)part.Race, Math.Max(0, part.Gender))));
            UiKit.FitText(drawList, new Vector2(x, pos.Y + 5f * S + ImGui.GetTextLineHeight()), pos.X + ImGui.GetContentRegionAvail().X, ImGui.GetColorU32(UiKit.Muted), sub);
        }
    }

    private void Save()
    {
        error = null;
        var isNew = editingProfile == null;
        var profile = editingProfile ?? new WardrobeProfile();
        profile.Name = name.Trim();
        var previousParts = new Dictionary<int, Guid>(profile.Parts);
        profile.Parts = new Dictionary<int, Guid>(chosen);
        var failure = plugin.Profiles.Rebuild(profile, (JObject)baseState!.DeepClone());
        if (failure != null)
        {
            profile.Parts = previousParts;
            error = failure;
            return;
        }

        if (isNew)
        {
            Config.Profiles.Add(profile);
        }

        plugin.SaveConfiguration();
        stateBefore = null;
        Close(false);
        plugin.Profiles.Wear(profile);
        plugin.OutfitAutomation.MarkManual();

        Saved?.Invoke(profile, isNew);
    }
}
