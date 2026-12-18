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

internal sealed class LookPartsPage
{
    private readonly Plugin plugin;
    private int category = -1;
    private Guid? selected;
    private string search = string.Empty;
    private bool openCreate;
    private int createCategory;
    private string createName = string.Empty;
    private string autoName = string.Empty;
    private JObject? createBefore;
    private List<SessionMod>? createBeforeMods;
    private List<(string Directory, string Name, bool Include, bool Match, LookPart? Saved)> createMods = new();
    private bool showOtherMods;
    private int? createNumber;
    private string? status;
    private bool statusError;
    private string modSearch = string.Empty;
    private List<KeyValuePair<string, string>> modList = new();
    private HashSet<string> enabledMods = new(StringComparer.OrdinalIgnoreCase);
    private bool openDelete;
    private HashSet<Guid> worn = new();
    private long wornAt;
    private const int WornCategory = -2;
    private const int NoPhotoCategory = -3;

    public LookPartsPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public Action<LookPart>? Created { get; set; }

    private static float S => ImGuiHelpers.GlobalScale;

    private Configuration Config => plugin.Configuration;

    private LookParts Looks => plugin.Looks;

    public Action? DrawCurrentPanel { get; set; }

    public void ShowCurrent()
    {
        category = WornCategory;
        search = string.Empty;
    }

    public void Focus(LookPart part) => selected = part.Id;

    public void Select(LookPart part)
    {
        selected = part.Id;
        category = part.Category;
    }

    private void Changed(LookPart part)
    {
        plugin.SaveConfiguration();
        plugin.Profiles.PartChanged(part);
    }

    public void BeginCreate(int categoryId)
    {
        createCategory = categoryId;
        createName = string.Empty;
        autoName = string.Empty;
        LoadSuggestions(categoryId);
        openCreate = true;
    }

    private void LoadSuggestions(int categoryId)
    {
        var suggestions = Looks.Suggestions(categoryId);
        var single = LookParts.SingleModel(categoryId);
        var first = true;
        createMods = suggestions.Select(m =>
        {
            var saved = SavedWith(categoryId, m.Directory);
            var include = m.Match && saved == null && (!single || first);
            if (m.Match)
            {
                first = false;
            }

            return (m.Directory, m.Name, include, m.Match, saved);
        }).ToList();
        createNumber = Looks.CurrentNumber(categoryId);
        showOtherMods = !createMods.Any(m => m.Match);
        SuggestName();
        if (CanStep && createMods.All(m => !m.Include) && createMods.Any(m => m.Match && m.Saved != null))
        {
            SelectNext();
        }
    }

    private bool CanStep => LookParts.SingleModel(createCategory) && LookParts.Category(createCategory).IconKey != null;

    private int Unsaved => createMods.Count(m => m.Saved == null && !m.Include);

    private void SelectNext()
    {
        var index = createMods.FindIndex(m => m.Saved == null && !m.Include);
        if (index < 0)
        {
            return;
        }

        Pick(index);
    }

    private void Pick(int index)
    {
        for (var i = 0; i < createMods.Count; i++)
        {
            createMods[i] = createMods[i] with { Include = i == index };
        }

        var entry = createMods[index];
        if (createBefore == null)
        {
            createBefore = plugin.Wardrobe.CurrentState();
            createBeforeMods = plugin.Wardrobe.LookSessionSnapshot();
        }
        var number = Looks.ModNumber(createCategory, entry.Directory, entry.Name);
        Looks.PreviewMod(createCategory, entry.Directory, entry.Name, number);
        if (number != null)
        {
            createNumber = number;
        }

        showOtherMods = showOtherMods || !entry.Match;
        createName = autoName;
        SuggestName();
    }

    private void EndPreview()
    {
        if (createBefore is not { } before)
        {
            return;
        }

        createBefore = null;
        var wardrobe = plugin.Wardrobe;
        wardrobe.ApplyState(before);
        if (createBeforeMods is { } mods)
        {
            createBeforeMods = null;
            wardrobe.RestoreLookSession(mods);
        }
        else if (plugin.Profiles.Active is { } active)
        {
            plugin.Profiles.ApplyParts(active);
        }
        else
        {
            wardrobe.ClearSlotMods((byte)(WardrobeService.LookSlotBase + createCategory));
        }
    }

    private LookPart? SaveCreate()
    {
        var part = Looks.Capture(createCategory, createName.Trim());
        if (part == null)
        {
            status = Loc.T("Pieces.NeedGlamourer");
            statusError = true;
            return null;
        }

        foreach (var (directory, modName, _, _, _) in createMods.Where(m => m.Include))
        {
            part.Mods.Add(plugin.Wardrobe.CaptureCurrent(directory, modName) ?? new WardrobeMod { Directory = directory, Name = modName });
        }

        if (LookParts.HasModelNumber(part.Category) && LookParts.Category(part.Category).IconKey is { } numberKey && part.Mods.Count == 1
            && Looks.CachedModNumber(part.Category, part.Mods[0].Directory, part.Mods[0].Name) is { } modNumber)
        {
            part.Customize[numberKey] = modNumber;
        }

        Config.LookParts.Add(part);
        plugin.SaveConfiguration();
        selected = part.Id;
        category = part.Category;
        status = Loc.T("LookPart.Created", part.Name);
        statusError = false;
        Created?.Invoke(part);
        return part;
    }

    private LookPart? SavedWith(int categoryId, string directory) => Config.LookParts.FirstOrDefault(p => p.Category == categoryId && p.Mods.Any(m => string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase)));

    private LookPart? Duplicate()
    {
        var picked = createMods.Where(m => m.Include).Select(m => m.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (picked.Count == 0)
        {
            return null;
        }

        return Config.LookParts.FirstOrDefault(p => p.Category == createCategory && p.Mods.Count == picked.Count && p.Mods.All(m => picked.Contains(m.Directory)));
    }

    private void SuggestName()
    {
        if (createName.Length > 0 && createName != autoName)
        {
            return;
        }

        var picked = createMods.Where(m => m.Include).Select(m => m.Name).ToList();
        autoName = picked.Count > 0
            ? string.Join(" + ", picked.Take(2)) + (picked.Count > 2 ? " …" : string.Empty)
            : LookParts.CategoryName(createCategory) + (createNumber is { } number ? " " + number : string.Empty);
        createName = autoName;
    }

    private static readonly string[] ViewFiles = { string.Empty, "side.png", "back.png" };
    private static readonly Dictionary<string, (string? Path, long At)> PhotoCache = new();

    private static string PhotoFolder(Plugin plugin, Guid id) => Path.Combine(plugin.PluginConfigDirectory, "GlamourerPreviews", id.ToString());

    public static string? PhotoPath(Plugin plugin, Guid id, int view)
    {
        var key = id + "|" + view;
        var now = Environment.TickCount64;
        if (PhotoCache.TryGetValue(key, out var cached) && now - cached.At < 3000)
        {
            return cached.Path;
        }

        string? path;
        try
        {
            var folder = PhotoFolder(plugin, id);
            path = view == 0 ? ModPreviewScanner.FindPreviewImage(folder) : Path.Combine(folder, "gallery", ViewFiles[view]);
            if (path != null && !File.Exists(path))
            {
                path = null;
            }
        }
        catch (Exception)
        {
            path = null;
        }

        PhotoCache[key] = (path, now);
        return path;
    }

    private static Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? Photo(Plugin plugin, Guid id, int view)
    {
        var path = PhotoPath(plugin, id, view);
        var texture = path != null ? plugin.PreviewTextureCache.GetOrLoad(path) : null;
        return texture is { Width: > 0, Height: > 0 } ? texture : null;
    }

    private static void DrawFill(ImDrawListPtr drawList, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap texture, Vector2 min, Vector2 max, float rounding)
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

    public static void DrawThumb(Plugin plugin, ImDrawListPtr drawList, LookPart? part, LookCategory category, Vector2 pos, float size)
    {
        drawList.AddRectFilled(pos, pos + new Vector2(size), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 6f * S);
        if (part != null && Photo(plugin, part.Id, 0) is { } photo)
        {
            DrawFill(drawList, photo, pos, pos + new Vector2(size), 6f * S);
            return;
        }

        if (part != null)
        {
            var (icon, color) = plugin.Looks.Visual(part);
            if (icon != 0 && plugin.GameIcon(icon) is { } texture)
            {
                drawList.AddImageRounded(texture, pos + new Vector2(2f * S), pos + new Vector2(size - 2f * S), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 5f * S);
                if (color != 0)
                {
                    var dot = pos + new Vector2(size - 8f * S);
                    drawList.AddCircleFilled(dot, 6f * S, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.8f)));
                    drawList.AddCircleFilled(dot, 5f * S, color);
                }

                return;
            }

            if (color != 0)
            {
                drawList.AddRectFilled(pos + new Vector2(size * 0.2f), pos + new Vector2(size * 0.8f), color, size * 0.3f);
                return;
            }
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = category.Icon.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            drawList.AddText(pos + (new Vector2(size) - glyphSize) / 2f, ImGui.GetColorU32((part != null ? UiKit.Accent : UiKit.Muted) with { W = 0.7f }), glyph);
        }
    }

    public void Draw(float height)
    {
        var now = Environment.TickCount64;
        if (now - wornAt > 1500)
        {
            wornAt = now;
            worn = Looks.WornParts();
        }

        using (var sidebar = ImRaii.Child("##lookCats", new Vector2(200f * S, height), true))
        {
            if (sidebar)
            {
                DrawCategories();
            }
        }

        ImGui.SameLine();
        var detailsWidth = 300f * S;
        using (var grid = ImRaii.Child("##lookGrid", new Vector2(ImGui.GetContentRegionAvail().X - detailsWidth - ImGui.GetStyle().ItemSpacing.X, height), false))
        {
            if (grid)
            {
                DrawGrid();
            }
        }

        ImGui.SameLine();
        using (var details = ImRaii.Child("##lookDetails", new Vector2(detailsWidth, height), true, ImGuiWindowFlags.AlwaysVerticalScrollbar))
        {
            if (details)
            {
                DrawDetails();
            }
        }
    }

    private void DrawCategories()
    {
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("LookPart.New"), null, null, null, new Vector2(-1, 0)))
        {
            BeginCreate(Math.Max(0, category));
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("LookPart.NewTooltip"));
        }

        ImGui.Spacing();
        CategoryEntry(-1, FontAwesomeIcon.LayerGroup, Loc.T("LookPart.All"), Config.LookParts.Count);
        CategoryEntry(WornCategory, FontAwesomeIcon.UserCheck, Loc.T("Pieces.WornNow"), worn.Count(id => Config.LookParts.Any(p => p.Id == id)));
        var noPhoto = Config.LookParts.Count(p => PhotoPath(plugin, p.Id, 0) == null);
        CategoryEntry(NoPhotoCategory, FontAwesomeIcon.CameraRetro, Loc.T("Pieces.NoPhoto"), noPhoto);
        ImGui.Spacing();
        foreach (var entry in LookParts.Categories)
        {
            CategoryEntry(entry.Id, entry.Icon, LookParts.CategoryName(entry.Id), Config.LookParts.Count(p => Looks.Covers(p, entry.Id)));
        }
    }

    private void CategoryEntry(int id, FontAwesomeIcon icon, string label, int count)
    {
        var active = category == id;
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        if (ImGui.InvisibleButton("##cat" + id, new Vector2(width, height)))
        {
            category = id;
        }

        var hovered = ImGui.IsItemHovered();
        if (hovered && id >= 0)
        {
            ImGui.SetTooltip(About(id));
        }

        var drawList = ImGui.GetWindowDrawList();
        var fill = MathF.Max(Motion.Towards("lc" + id, hovered) * 0.12f, Motion.Towards("lca" + id, active) * 0.25f);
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
    }

    private void DrawGrid()
    {
        if (category == WornCategory && DrawCurrentPanel != null)
        {
            DrawCurrentPanel();
            return;
        }

        ImGui.SetNextItemWidth(MathF.Min(260f * S, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##lookSearch", Loc.T("LookPart.Search"), ref search, 60);
        if (status != null)
        {
            ImGui.SameLine();
            ImGui.TextColored(statusError ? UiKit.Bad : UiKit.Good, status);
        }

        ImGui.Spacing();
        var parts = Config.LookParts.Where(p => (category == -1 || (category == WornCategory ? worn.Contains(p.Id) : category == NoPhotoCategory ? PhotoPath(plugin, p.Id, 0) == null : Looks.Covers(p, category)))
            && (search.Length == 0 || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Mods.Any(m => m.Name.Contains(search, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(p => p.Category).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (parts.Count == 0)
        {
            UiKit.EmptyState(FontAwesomeIcon.Cut, Loc.T("LookPart.EmptyTitle"), Loc.T("LookPart.EmptyText"), Loc.T("LookPart.New"), () => BeginCreate(Math.Max(0, category)));
            return;
        }

        var spacing = 10f * S;
        var width = 120f * S;
        var avail = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((avail + spacing) / (width + spacing)));
        width += MathF.Max(0f, MathF.Min((avail - (columns * width + (columns - 1) * spacing)) / columns, 30f * S));
        var size = new Vector2(width, width + ImGui.GetTextLineHeight() * 2f + 14f * S);
        for (var i = 0; i < parts.Count; i++)
        {
            if (i % columns != 0)
            {
                ImGui.SameLine(0, spacing);
            }

            DrawCard(parts[i], size);
        }
    }

    private void DrawCard(LookPart part, Vector2 size)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##part" + part.Id, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var key = "lp" + part.Id;
        var h = Motion.Towards(key, hovered);
        var sel = Motion.Towards(key + "s", selected == part.Id);
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.04f + 0.04f * h)), 10f * S);
        var category = LookParts.Category(part.Category);
        DrawThumb(plugin, drawList, part, category, pos + new Vector2(10f * S), size.X - 20f * S);
        var y = pos.Y + size.X + 2f * S;
        UiKit.FitText(drawList, new Vector2(pos.X + 10f * S, y), pos.X + size.X - 8f * S, ImGui.GetColorU32(ImGuiCol.Text), part.Name);
        var sub = LookParts.CategoryName(part.Category) + (part.Mods.Count > 0 ? "  ·  " + Loc.T("LookPart.ModCount", part.Mods.Count) : string.Empty);
        UiKit.FitText(drawList, new Vector2(pos.X + 10f * S, y + ImGui.GetTextLineHeight() + 2f * S), pos.X + size.X - 8f * S, ImGui.GetColorU32(UiKit.Muted), sub);
        var isWorn = worn.Contains(part.Id);
        if (isWorn)
        {
            var badge = Loc.T("Wardrobe.Worn");
            var badgeSize = ImGui.CalcTextSize(badge);
            var at = new Vector2(pos.X + 14f * S, pos.Y + size.X - 20f * S - badgeSize.Y);
            drawList.AddRectFilled(at, at + badgeSize + new Vector2(12f, 4f) * S, ImGui.GetColorU32(UiKit.Good with { W = 0.85f }), 8f * S);
            drawList.AddText(at + new Vector2(6f, 2f) * S, ImGui.GetColorU32(new Vector4(0.05f, 0.1f, 0.05f, 1f)), badge);
        }

        var border = isWorn ? UiKit.Good with { W = 0.7f } : UiKit.Accent with { W = 0.08f };
        border = Motion.Mix(border, UiKit.Accent with { W = 0.6f }, h);
        border = Motion.Mix(border, UiKit.Accent, sel);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(border), 10f * S, ImDrawFlags.None, 1f + MathF.Max(sel, isWorn ? 1f : 0f));
        Motion.Glow(drawList, pos, pos + size, 10f * S, UiKit.Good, Motion.FlashValue(key));
        if (clicked)
        {
            selected = part.Id;
        }

        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (isWorn && LookParts.CanTakeOff(part))
            {
                TakeOff(part);
            }
            else
            {
                Wear(part);
            }
        }

        if (hovered)
        {
            ImGui.SetTooltip(part.Name + "\n" + Loc.T(isWorn && LookParts.CanTakeOff(part) ? "LookPart.CardHintWorn" : "LookPart.CardHint"));
        }
    }

    private Guid? photoPart;
    private int photoView;
    private JObject? photoState;
    private List<SessionMod>? photoMods;

    public static string About(int category) => Loc.T("LookPart.About." + LookParts.Category(category).Key);

    private string PhotoKey(LookPart part) => Looks.EarsAndTail(part) ? "EarsTail" : LookParts.Category(part.Category).Key;

    private string ViewLabel(LookPart part, int view) => Looks.EarsAndTail(part) ? Loc.T("LookPart.ViewBoth" + view) : ViewLabel(part.Category, view);

    public static string ViewLabel(int category, int view) => LookParts.Category(category).Key switch
    {
        "Face" => Loc.T("LookPart.ViewFace" + view),
        "Makeup" or "Eyes" => Loc.T("LookPart.ViewClose" + view),
        "Tail" => Loc.T("LookPart.ViewTail" + view),
        "Nails" => Loc.T("LookPart.ViewHands" + view),
        _ => Loc.T("LookPart.View" + view),
    };

    private void TakePhotos(LookPart part)
    {
        if (plugin.Screenshots.Pending || plugin.ObjectTable.LocalPlayer == null)
        {
            return;
        }

        photoState = plugin.Wardrobe.CurrentState();
        photoMods = plugin.Wardrobe.LookSessionSnapshot();
        Looks.Wear(part);
        photoPart = part.Id;
        Shot(part, 0);
    }

    private void Shot(LookPart part, int view)
    {
        var (focused, crop) = plugin.Camera.FocusLookPart(PhotoKey(part), view);
        status = Loc.T("LookPart.PhotoStep", ViewLabel(part, view));
        statusError = false;
        plugin.Screenshots.Request(view == 0 ? 2 : 1, bitmap =>
        {
            SavePhoto(part, bitmap, view);
            if (!focused || view == 2)
            {
                FinishPhotos(part, focused);
                return;
            }

            Shot(part, view + 1);
        }, focused ? crop : null);
    }

    private void SavePhoto(LookPart part, System.Drawing.Bitmap? bitmap, int view)
    {
        if (bitmap == null)
        {
            return;
        }

        try
        {
            var folder = PhotoFolder(plugin, part.Id);
            Directory.CreateDirectory(folder);
            if (view == 0)
            {
                PreviewImageService.ReplacePreview(bitmap, folder);
            }
            else
            {
                var gallery = Path.Combine(folder, "gallery");
                Directory.CreateDirectory(gallery);
                var target = Path.Combine(gallery, ViewFiles[view]);
                if (File.Exists(target))
                {
                    File.Delete(target);
                }

                using var copy = new System.Drawing.Bitmap(bitmap);
                copy.Save(target, System.Drawing.Imaging.ImageFormat.Png);
            }

            PhotoCache.Remove(part.Id + "|" + view);
        }
        catch (Exception)
        {
            status = Loc.T("Outfit.ShotFailed");
            statusError = true;
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    private void FinishPhotos(LookPart part, bool focused)
    {
        if (focused)
        {
            plugin.Camera.EndFocus();
        }

        photoPart = null;
        var wardrobe = plugin.Wardrobe;
        if (photoState is { } before)
        {
            photoState = null;
            wardrobe.ApplyState(before);
        }

        if (photoMods is { } mods)
        {
            photoMods = null;
            wardrobe.RestoreLookSession(mods);
        }
        else if (plugin.Profiles.Active is { } active)
        {
            plugin.Profiles.ApplyBodyOnly();
            plugin.Profiles.ApplyParts(active);
        }
        else if (part.Category == LookParts.BodyCategory)
        {
            wardrobe.ClearBody();
        }
        else
        {
            wardrobe.ClearSlotMods((byte)(WardrobeService.LookSlotBase + part.Category));
        }

        for (var view = 0; view < 3; view++)
        {
            PhotoCache.Remove(part.Id + "|" + view);
        }

        photoView = 0;
        Motion.Flash("lp" + part.Id);
        status = Loc.T("LookPart.PhotoDone", part.Name);
        statusError = false;
    }

    private void Wear(LookPart part)
    {
        wornAt = Environment.TickCount64 - 600;
        var error = Looks.Wear(part);
        if (error == null)
        {
            plugin.OutfitAutomation.MarkManual();
        }

        status = error ?? Loc.T("LookPart.Worn", part.Name);
        statusError = error != null;
        Motion.Flash("lp" + part.Id);
    }

    private void TakeOff(LookPart part)
    {
        wornAt = Environment.TickCount64 - 600;
        var error = Looks.TakeOff(part);
        status = error ?? Loc.T("LookPart.TakenOff", part.Name);
        statusError = error != null;
        Motion.Flash("lp" + part.Id);
    }

    private void DrawDetails()
    {
        var part = Config.LookParts.Find(p => p.Id == selected);
        if (part == null)
        {
            UiKit.Hint(Loc.T("LookPart.SelectHint"));
            return;
        }

        var category = LookParts.Category(part.Category);
        if (PhotoPath(plugin, part.Id, 0) != null)
        {
            var width = ImGui.GetContentRegionAvail().X;
            var boxMin = ImGui.GetCursorScreenPos();
            var boxMax = boxMin + new Vector2(width, width);
            ImGui.InvisibleButton("##photoBox", new Vector2(width));
            var boxHovered = ImGui.IsItemHovered();
            var boxClicked = ImGui.IsItemClicked();
            var drawList = ImGui.GetWindowDrawList();
            var views = Enumerable.Range(0, 3).Where(v => PhotoPath(plugin, part.Id, v) != null).ToList();
            if (!views.Contains(photoView))
            {
                photoView = views.Count > 0 ? views[0] : 0;
            }

            drawList.AddRectFilled(boxMin, boxMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 8f * S);
            if (Photo(plugin, part.Id, photoView) is { } shown)
            {
                DrawFill(drawList, shown, boxMin, boxMax, 8f * S);
            }
            else
            {
                var hint = Loc.T("LookPart.NoView");
                drawList.AddText(boxMin + (new Vector2(width) - ImGui.CalcTextSize(hint)) / 2f, ImGui.GetColorU32(UiKit.Muted), hint);
            }

            if (views.Count > 1)
            {
                var label = ViewLabel(part, photoView);
                var labelSize = ImGui.CalcTextSize(label);
                var labelAt = boxMin + new Vector2(8f * S);
                drawList.AddRectFilled(labelAt, labelAt + labelSize + new Vector2(12f, 6f) * S, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f)), 8f * S);
                drawList.AddText(labelAt + new Vector2(6f, 3f) * S, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f)), label);

                var current = views.IndexOf(photoView);
                var dotsWidth = views.Count * 12f * S;
                for (var i = 0; i < views.Count; i++)
                {
                    var center = new Vector2(boxMin.X + (width - dotsWidth) / 2f + 6f * S + i * 12f * S, boxMax.Y - 12f * S);
                    drawList.AddCircleFilled(center, (i == current ? 4f : 3f) * S, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, i == current ? 0.95f : 0.45f)));
                }

                var arrowSize = new Vector2(28f, 40f) * S;
                var midY = boxMin.Y + width / 2f - arrowSize.Y / 2f;
                foreach (var (at, icon, delta) in new[] { (new Vector2(boxMin.X + 6f * S, midY), FontAwesomeIcon.ChevronLeft, -1), (new Vector2(boxMax.X - 6f * S - arrowSize.X, midY), FontAwesomeIcon.ChevronRight, 1) })
                {
                    var over = boxHovered && ImGui.IsMouseHoveringRect(at, at + arrowSize);
                    if (over && boxClicked)
                    {
                        photoView = views[(current + delta + views.Count) % views.Count];
                    }

                    drawList.AddRectFilled(at, at + arrowSize, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, over ? 0.65f : 0.4f)), 8f * S);
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                    {
                        var glyph = icon.ToIconString();
                        var glyphSize = ImGui.CalcTextSize(glyph);
                        drawList.AddText(at + (arrowSize - glyphSize) / 2f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f)), glyph);
                    }
                }
            }
        }
        else
        {
            var thumb = MathF.Min(120f * S, ImGui.GetContentRegionAvail().X);
            var pos = ImGui.GetCursorScreenPos();
            DrawThumb(plugin, ImGui.GetWindowDrawList(), part, category, pos + new Vector2((ImGui.GetContentRegionAvail().X - thumb) / 2f, 0f), thumb);
            ImGui.Dummy(new Vector2(thumb));
        }

        ImGui.Spacing();
        ImGui.SetNextItemWidth(-1);
        var name = part.Name;
        using (plugin.NavFont?.Push())
        {
            if (ImGui.InputTextWithHint("##partName", Loc.T("Pieces.NameHint"), ref name, 60))
            {
                part.Name = name;
                plugin.SaveConfiguration();
            }
        }

        var automation = plugin.OutfitAutomation;
        var madeFor = part.Customize.Count == 0 ? Loc.T("LookPart.AnyRace") : automation.RaceName((uint)part.Race, Math.Max(0, part.Gender)) + " · " + Loc.T(part.Gender == 1 ? "Look.Female" : "Look.Male");
        ImGui.TextDisabled(LookParts.CategoryName(part.Category) + "  ·  " + madeFor);
        if (worn.Contains(part.Id))
        {
            ImGui.TextColored(UiKit.Good, Loc.T("LookPart.IsWorn"));
        }

        var canTakeOff = worn.Contains(part.Id) && LookParts.CanTakeOff(part);
        var wearWidth = canTakeOff ? (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f : -1f;
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, UiKit.Accent with { W = 0.9f }))
        {
            if (ImGui.Button(Loc.T("LookPart.Wear") + "##wearPart", new Vector2(wearWidth, ImGui.GetFrameHeight() * 1.3f)))
            {
                Wear(part);
            }
        }

        if (canTakeOff)
        {
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("Pieces.TakeOff") + "##takeOffPart", new Vector2(-1, ImGui.GetFrameHeight() * 1.3f)))
            {
                TakeOff(part);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("LookPart.TakeOffTooltip"));
            }
        }

        ImGui.Spacing();
        var actionWidth = UiKit.ActionWidth(4);
        var running = photoPart == part.Id;
        if (UiKit.IconAction(FontAwesomeIcon.CameraRetro, running ? Loc.T("LookPart.PhotoRunning") : Loc.T("LookPart.Photo"), actionWidth, !plugin.Screenshots.Pending && plugin.ObjectTable.LocalPlayer != null, active: running))
        {
            TakePhotos(part);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.EyeDropper, Loc.T("LookPart.Recapture"), actionWidth, category.Customize.Length > 0 || category.Params.Length > 0))
        {
            if (plugin.Wardrobe.CurrentState() is { } state)
            {
                part.Race = LookParts.Value(state, "Race");
                part.Clan = LookParts.Value(state, "Clan");
                part.Gender = LookParts.Value(state, "Gender");
                Looks.Fill(part, state);
                Changed(part);
                status = Loc.T("LookPart.Recaptured", part.Name);
                statusError = false;
            }
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.Copy, Loc.T("Pieces.Duplicate"), actionWidth))
        {
            var copy = new LookPart
            {
                Name = part.Name + " " + Loc.T("Pieces.CopySuffix"),
                Category = part.Category,
                Race = part.Race,
                Clan = part.Clan,
                Gender = part.Gender,
                Customize = new Dictionary<string, int>(part.Customize),
                Parameters = part.Parameters.ToDictionary(p => p.Key, p => new Dictionary<string, float>(p.Value)),
                Mods = part.Mods.Select(m => new WardrobeMod { Directory = m.Directory, Name = m.Name, Priority = m.Priority, Settings = m.Settings.ToDictionary(s => s.Key, s => new List<string>(s.Value)) }).ToList(),
            };
            Config.LookParts.Add(copy);
            selected = copy.Id;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.TrashAlt, Loc.T("LookPart.Delete"), actionWidth, color: UiKit.Bad))
        {
            openDelete = true;
        }

        if (openDelete)
        {
            openDelete = false;
            ImGui.OpenPopup("##deletePart");
        }

        if (UiKit.ConfirmPopup("##deletePart", Loc.T("LookPart.DeleteConfirm", part.Name), Loc.T("LookPart.Delete")))
        {
            Config.LookParts.Remove(part);
            try
            {
                var folder = PhotoFolder(plugin, part.Id);
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
            catch (Exception)
            {
            }

            foreach (var profile in Config.Profiles.Where(p => p.Parts.ContainsValue(part.Id)).ToList())
            {
                foreach (var key in profile.Parts.Where(c => c.Value == part.Id).Select(c => c.Key).ToList())
                {
                    profile.Parts.Remove(key);
                }

                plugin.Profiles.Rebuild(profile);
            }

            if (part.Category == LookParts.BodyCategory)
            {
                foreach (var piece in Config.WardrobePieces)
                {
                    piece.Bodies.Remove(part.Id);
                    piece.BodyVariants.Remove(part.Id);
                }

                plugin.Profiles.SyncActiveBody();
            }

            selected = null;
            plugin.SaveConfiguration();
            return;
        }

        if (part.Category == LookParts.BodyCategory)
        {
            ImGui.Spacing();
            UiKit.Hint(Loc.T("LookPart.BodyHint", Config.WardrobePieces.Count(p => p.Bodies.Contains(part.Id))));
        }
        else if (part.Customize.Count > 0)
        {
            ImGui.Spacing();
            UiKit.Hint(Loc.T("LookPart.Values", string.Join(", ", part.Customize.Select(c => FieldName(c.Key) + " " + c.Value))));
        }
        else if (category.Customize.Length > 0)
        {
            ImGui.Spacing();
            UiKit.Hint(Loc.T("LookPart.NoValues"));
        }

        UiKit.Section(Loc.T("Pieces.ModsHeader"));
        UiKit.Hint(Loc.T("LookPart.ModsHint"));
        DrawMods(part);
    }

    private static string FieldName(string key)
    {
        var text = Loc.T("Look.Field." + key);
        return text.StartsWith("Look.Field.", StringComparison.Ordinal) ? key : text;
    }

    private void DrawMods(LookPart part)
    {
        var service = plugin.Wardrobe;
        if (!service.PenumbraAvailable)
        {
            UiKit.Hint(Loc.T("Pieces.NeedPenumbra"));
            return;
        }

        WardrobeMod? remove = null;
        foreach (var mod in part.Mods)
        {
            using var id = ImRaii.PushId(mod.Directory);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.PuzzlePiece.ToIconString());
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(UiKit.Ellipsize(mod.Name, ImGui.GetContentRegionAvail().X - (ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X) * 2f));
            ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight() * 2f - ImGui.GetStyle().ItemSpacing.X);
            var expanded = ModOptionsEditor.ToggleButton(service, mod, "look" + part.Id);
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
                Changed(part);
            }
        }

        if (remove != null)
        {
            part.Mods.Remove(remove);
            Changed(part);
        }

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Link, Loc.T("Pieces.LinkMod"), null, null, null, new Vector2(-1, 0)))
        {
            modSearch = string.Empty;
            var suggested = Looks.Suggestions(part.Category).Select(s => s.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
            modList = service.GetModList().OrderByDescending(m => suggested.Contains(m.Key)).ThenBy(m => m.Value, StringComparer.OrdinalIgnoreCase).ToList();
            enabledMods = suggested;
            ImGui.OpenPopup("##lookLinkMod");
        }

        ImGui.SetNextWindowSize(new Vector2(360f, 400f) * S);
        using var popup = ImRaii.Popup("##lookLinkMod");
        if (!popup)
        {
            return;
        }

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##lookModSearch", Loc.T("Pieces.ModSearch"), ref modSearch, 100);
        UiKit.Hint(Loc.T("LookPart.LinkHint", LookParts.CategoryName(part.Category)));
        using var list = ImRaii.Child("##lookModList", new Vector2(-1, -1));
        foreach (var (directory, modName) in modList)
        {
            if (modSearch.Length > 0 && !modName.Contains(modSearch, StringComparison.OrdinalIgnoreCase) && !directory.Contains(modSearch, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var linked = part.Mods.Any(m => string.Equals(m.Directory, directory, StringComparison.OrdinalIgnoreCase));
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Good, enabledMods.Contains(directory)))
            {
                if (ImGui.Selectable(modName + "##" + directory, linked) && !linked)
                {
                    part.Mods.Add(service.CaptureCurrent(directory, modName) ?? new WardrobeMod { Directory = directory, Name = modName });
                    Changed(part);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
    }

    private void DrawCreateMods(bool match)
    {
        for (var i = 0; i < createMods.Count; i++)
        {
            var entry = createMods[i];
            if (entry.Match != match)
            {
                continue;
            }

            var include = entry.Include;
            var label = UiKit.Ellipsize(entry.Name, entry.Saved != null ? 230f * S : 400f * S);
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Muted, entry.Saved != null && !include))
            {
                if (ImGui.Checkbox(label + "##cm" + i, ref include))
                {
                    if (include && CanStep)
                    {
                        Pick(i);
                    }
                    else
                    {
                        createMods[i] = entry with { Include = include };
                        SuggestName();
                    }
                }
            }

            if (entry.Saved != null)
            {
                ImGui.SameLine();
                ImGui.TextColored(UiKit.Good, UiKit.Ellipsize(Loc.T("LookPart.SavedAs", entry.Saved.Name), ImGui.GetContentRegionAvail().X));
            }
        }
    }

    public void DrawCreatePopup()
    {
        if (openCreate)
        {
            openCreate = false;
            ImGui.OpenPopup("##createLookPart");
        }

        ImGui.SetNextWindowSize(new Vector2(460f * S, 0f));
        using var popup = ImRaii.Popup("##createLookPart");
        if (!popup)
        {
            EndPreview();
            return;
        }

        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("LookPart.New").ToUpperInvariant());
        }

        UiKit.Hint(Loc.T("LookPart.CreateHint"));
        ImGui.Spacing();
        var startX = ImGui.GetCursorPosX();
        for (var i = 0; i < LookParts.Categories.Length; i++)
        {
            var entry = LookParts.Categories[i];
            var label = LookParts.CategoryName(entry.Id);
            if (i > 0)
            {
                UiKit.ChipSameLine(label, startX);
            }

            if (UiKit.Chip(label, createCategory == entry.Id, "cc" + entry.Id, entry.Icon))
            {
                EndPreview();
                createCategory = entry.Id;
                LoadSuggestions(entry.Id);
            }
        }

        ImGui.Spacing();
        UiKit.Callout(LookParts.Category(createCategory).Icon, UiKit.Accent, About(createCategory));

        ImGui.Spacing();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.InputTextWithHint("##createName", Loc.T("LookPart.NameHint"), ref createName, 60);

        UiKit.Section(Loc.T("LookPart.TakeMods"));
        var matches = createMods.Count(m => m.Match);
        if (createMods.Count == 0)
        {
            UiKit.Hint(Loc.T("LookPart.NoSuggestions"));
        }
        else
        {
            var savedMatch = createMods.FirstOrDefault(m => m.Match && m.Saved != null).Saved;
            if (savedMatch != null)
            {
                UiKit.Callout(FontAwesomeIcon.CheckCircle, UiKit.Good, Loc.T("LookPart.AlreadySaved", savedMatch.Name));
                if (ImGui.SmallButton(Loc.T("LookPart.OpenSaved", savedMatch.Name)))
                {
                    Select(savedMatch);
                    ImGui.CloseCurrentPopup();
                }

                ImGui.Spacing();
            }

            if (matches > 0)
            {
                UiKit.Hint(createNumber is { } number ? Loc.T("LookPart.MatchHint", number) : Loc.T("LookPart.SuggestHint"));
                if (matches > 1 && LookParts.SingleModel(createCategory))
                {
                    UiKit.Hint(Loc.T("LookPart.MatchSeveral"));
                }

                DrawCreateMods(true);
            }
            else if (createNumber is { } none)
            {
                UiKit.Hint(Loc.T("LookPart.NoMatch", none));
            }

            var others = createMods.Count - matches;
            if (others > 0)
            {
                ImGui.Spacing();
                if (UiKit.Fold(Loc.T("LookPart.OtherMods"), ref showOtherMods, others))
                {
                    DrawCreateMods(false);
                }
            }
        }

        ImGui.Spacing();
        var duplicate = Duplicate();
        if (duplicate != null)
        {
            ImGui.TextColored(UiKit.Warn, Loc.T("LookPart.Duplicate", duplicate.Name));
        }

        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(createName) || duplicate != null))
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        {
            var stepping = CanStep && Unsaved > 0;
            var buttonWidth = stepping ? (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f : -1f;
            if (ImGui.Button(Loc.T("LookPart.Create"), new Vector2(buttonWidth, ImGui.GetFrameHeight() * 1.2f)))
            {
                SaveCreate();
                ImGui.CloseCurrentPopup();
            }

            if (stepping)
            {
                ImGui.SameLine();
                if (ImGui.Button(Loc.T("LookPart.CreateNext", Unsaved) + "##saveNext", new Vector2(-1, ImGui.GetFrameHeight() * 1.2f)) && SaveCreate() != null)
                {
                    createName = string.Empty;
                    autoName = string.Empty;
                    LoadSuggestions(createCategory);
                    if (createMods.All(m => !m.Include))
                    {
                        SelectNext();
                    }
                }
            }
        }

        if (ImGui.Button(Loc.T("Common.Cancel"), new Vector2(-1, 0)))
        {
            ImGui.CloseCurrentPopup();
        }
    }
}
