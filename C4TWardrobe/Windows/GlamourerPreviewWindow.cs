using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows;

internal sealed class GlamourerPreviewWindow : Window
{
    private const string AllKey = "\u0001all";
    private const string FavoritesKey = "\u0001fav";
    private const string RecentKey = "\u0001recent";
    private const string MissingKey = "\u0001missing";
    private const string MineKey = "\u0001mine";
    internal const int MaxRecent = 16;

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly Vector4 FavoriteColor = new(1f, 0.8f, 0.3f, 1f);

    private readonly Plugin plugin;
    private readonly GlamourerIpcService glamourerIpc;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly PreviewTextureCache textureCache;
    private readonly PreviewImageService imageService;
    private readonly FileDialogManager fileDialogManager;
    private readonly GlamourerZoomWindow zoomWindow;
    private readonly string previewRootDirectory;
    private readonly Dictionary<Guid, string?> previewPathCache = new();
    private readonly HashSet<string> openFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly TagFilter filter = new();
    private WornDesignTracker? wornTracker;
    private Pages.OutfitAutomationPage? automationPage;
    private Pages.PluginsPage? pluginsPage;

    private void MovePreviews(Guid from, Guid to)
    {
        try
        {
            var source = Path.Combine(previewRootDirectory, from.ToString());
            var target = Path.Combine(previewRootDirectory, to.ToString());
            if (Directory.Exists(source) && !Directory.Exists(target))
            {
                Directory.Move(source, target);
            }
        }
        catch (Exception)
        {
        }

        previewPathCache.Remove(from);
        galleryCache.Remove(from);
    }

    private Guid? ReplaceDesign(Guid old, Newtonsoft.Json.Linq.JObject json, bool cascade = true)
    {
        var oldPath = designs.TryGetValue(old, out var info) ? info.FullPath : DesignBuilder.BaseFolder + "/" + (string?)json["Name"];
        var slash = oldPath.LastIndexOf('/');
        var name = (string?)json["Name"] ?? "Design";
        var path = slash > 0 ? oldPath[..slash] + "/" + name : name;
        var created = plugin.Designs.AddRaw(json, path);
        if (created is not { } to)
        {
            return null;
        }

        plugin.Designs.Delete(old);
        MovePreviews(old, to);
        plugin.RemapDesign(old, to);
        if (selected == old)
        {
            selected = to;
        }

        if (cascade)
        {
            CascadeLinks(old, to);
        }

        Refresh();
        return to;
    }

    private void CascadeLinks(Guid old, Guid to)
    {
        var folder = plugin.Designs.DesignFolder();
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : Array.Empty<string>())
        {
            try
            {
                var other = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(file));
                var changed = false;
                foreach (var side in new[] { "Before", "After" })
                {
                    if (other["Links"]?[side] is Newtonsoft.Json.Linq.JArray links)
                    {
                        foreach (var link in links.OfType<Newtonsoft.Json.Linq.JObject>())
                        {
                            if (Guid.TryParse((string?)link["Design"], out var linked) && linked == old)
                            {
                                link["Design"] = to.ToString();
                                changed = true;
                            }
                        }
                    }
                }

                if (changed && Guid.TryParse((string?)other["Identifier"], out var otherId))
                {
                    ReplaceDesign(otherId, other, false);
                }
            }
            catch (Exception)
            {
            }
        }
    }

    private CharactersPage? charactersPage;
    private readonly Dictionary<Guid, (long At, HashSet<int> Colors)> designColors = new();

    private Dictionary<Guid, (string DisplayName, string FullPath, uint DisplayColor, bool ShownInQdb)> designs = new();
    private GlamourerOrganization organization = new(new Dictionary<string, uint>(), new Dictionary<string, uint>());
    private bool glamourerAvailable;
    private Guid? selected;
    private string drawer = MineKey;
    private OutfitEditor? editor;
    private string searchFilter = string.Empty;
    private string urlInput = string.Empty;
    private string? statusMessage;
    private bool statusIsError;
    private long statusAt;
    private Task<(bool Success, string? Error)>? pendingUrlTask;
    private Guid? pendingUrlDesign;
    private DateTime lastRefresh = DateTime.MinValue;
    private int themeColors;
    private WardrobeTab? wardrobeTab;

    public GlamourerPreviewWindow(Plugin plugin, IDalamudPluginInterface pluginInterface, GlamourerIpcService glamourerIpc, IObjectTable objectTable, ITargetManager targetManager, PreviewTextureCache textureCache, PreviewImageService imageService, FileDialogManager fileDialogManager, GlamourerZoomWindow zoomWindow)
        : base(Loc.T("Wardrobe.Title") + "##C4TWardrobeGlamourerPreview")
    {
        this.plugin = plugin;
        this.glamourerIpc = glamourerIpc;
        this.objectTable = objectTable;
        this.targetManager = targetManager;
        this.textureCache = textureCache;
        this.imageService = imageService;
        this.fileDialogManager = fileDialogManager;
        this.zoomWindow = zoomWindow;
        previewRootDirectory = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "GlamourerPreviews");

        Size = new Vector2(980, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(620, 380), MaximumSize = new Vector2(5000, 5000) };
    }

    private static float S => ImGuiHelpers.GlobalScale;

    private Configuration Config => plugin.Configuration;

    public override void OnClose()
    {
        editor?.EndPreview();
        plugin.Camera.EndFocus();
    }

    private bool mouseInside = true;
    private float fadeAlpha = 1f;
    private int layoutFrames;
    private Vector2? savedPos;
    private Vector2? savedSize;

    public override void PreDraw()
    {
        themeColors = C4tTheme.PushColors(Config);
        var fading = editor?.Active == true && Config.EditorFadeAway && !mouseInside && !plugin.Screenshots.Pending;
        var target = fading ? 0.22f : 1f;
        fadeAlpha += (target - fadeAlpha) * MathF.Min(1f, ImGui.GetIO().DeltaTime * 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, Math.Clamp(fadeAlpha, 0.05f, 1f));
        if (layoutFrames > 0)
        {
            layoutFrames--;
            if (layoutFrames == 0)
            {
                Position = null;
                Size = null;
                SizeCondition = ImGuiCond.FirstUseEver;
            }
        }
    }

    public override void PostDraw()
    {
        ImGui.PopStyleVar();
        C4tTheme.PopColors(themeColors);
    }

    private void ToggleCompact()
    {
        var viewport = ImGui.GetMainViewport();
        Config.EditorCompact = !Config.EditorCompact;
        plugin.SaveConfiguration();
        if (Config.EditorCompact)
        {
            var width = MathF.Max(660f * S, viewport.Size.X * 0.36f);
            Size = new Vector2(width, viewport.Size.Y * 0.86f) / S;
            Position = new Vector2(viewport.Pos.X + viewport.Size.X - width - 20f * S, viewport.Pos.Y + viewport.Size.Y * 0.07f);
        }
        else
        {
            Size = (savedSize ?? new Vector2(980f, 620f) * S) / S;
            Position = savedPos;
        }

        SizeCondition = ImGuiCond.Always;
        PositionCondition = ImGuiCond.Always;
        layoutFrames = 2;
    }

    private void UpdateFrameShift()
    {
        if (editor == null)
        {
            return;
        }

        var viewport = ImGui.GetMainViewport();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        if (!Config.EditorCompact)
        {
            savedPos = pos;
            savedSize = size;
        }

        var left = pos.X - viewport.Pos.X;
        var right = viewport.Pos.X + viewport.Size.X - (pos.X + size.X);
        var free = MathF.Max(left, right);
        if (free < viewport.Size.X * 0.2f)
        {
            editor.FrameShift = 0f;
            return;
        }

        var screenCenter = viewport.Pos.X + viewport.Size.X / 2f;
        var clearance = viewport.Size.X * 0.14f;
        float center;
        if (left >= right)
        {
            var edge = pos.X;
            center = MathF.Min(screenCenter, edge - clearance);
            center = MathF.Max(center, viewport.Pos.X + left / 2f);
        }
        else
        {
            var edge = pos.X + size.X;
            center = MathF.Max(screenCenter, edge + clearance);
            center = MathF.Min(center, edge + right / 2f);
        }

        editor.FrameShift = Math.Clamp((center - screenCenter) / (viewport.Size.X / 2f), -0.8f, 0.8f);
    }

    public override void Draw()
    {
        mouseInside = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByPopup | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            || ImGui.IsAnyItemActive() || ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopupId);
        UpdateFrameShift();
        RefreshIfDue();
        PollPendingUrlTask();
        C4tTheme.DrawDecorations(Config, 1f);

        using var rounding = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 6f * S)
            .Push(ImGuiStyleVar.ChildRounding, 8f * S)
            .Push(ImGuiStyleVar.PopupRounding, 6f * S)
            .Push(ImGuiStyleVar.FramePadding, new Vector2(8f, 5f) * S);

        if (!glamourerAvailable)
        {
            UiKit.Callout(FontAwesomeIcon.ExclamationTriangle, UiKit.Bad, Loc.T("GlamourerPreview.NotFound"));
            return;
        }

        DrawToolbar();
        ImGui.Spacing();
        DrawDesignDeletePopup();
        if (lockedPageOpen)
        {
            lockedPage ??= new LockedModsPage(plugin, SetStatus, previewRootDirectory) { Close = () => lockedPageOpen = false };
            lockedPage.Draw(ImGui.GetContentRegionAvail().Y - (ImGui.GetTextLineHeightWithSpacing() + 6f * S));
            DrawStatusOnly();
            return;
        }
        if (Config.GlamourerTab is 0 or 1)
        {
            var clothing = UiKit.SlideToggle("clothingSub", new[] { (FontAwesomeIcon.Tshirt, Loc.T("Manager.TabDesigns")), (FontAwesomeIcon.Socks, Loc.T("Manager.SubPieces")) }, Config.GlamourerTab);
            if (clothing >= 0)
            {
                Config.GlamourerTab = clothing;
                lastClothingTab = clothing;
                plugin.SaveConfiguration();
            }
            ImGui.Spacing();
        }

        var footer = ImGui.GetTextLineHeightWithSpacing() + 6f * S;
        if (Config.GlamourerTab == 3)
        {
            Characters().Draw(ImGui.GetContentRegionAvail().Y - footer);

            DrawStatusOnly();
            return;
        }

        if (Config.GlamourerTab == 5)
        {
            emotesPage ??= new Pages.EmotesPage(plugin, SetStatus);
            emotesPage.Draw(ImGui.GetContentRegionAvail().Y - footer);
            DrawStatusOnly();
            return;
        }

        if (Config.GlamourerTab == 4)
        {
            pluginsPage ??= new Pages.PluginsPage(plugin, Characters, SetStatus);
            pluginsPage.Draw(ImGui.GetContentRegionAvail().Y - footer);
            DrawStatusOnly();
            return;
        }

        if (Config.GlamourerTab == 2)
        {
            automationPage ??= new Pages.OutfitAutomationPage(plugin);
            using var automation = ImRaii.Child("##automationTab", new Vector2(-1, -1), true);
            if (automation)
            {
                automationPage.Draw();
            }

            return;
        }

        if (Config.GlamourerTab == 1)
        {
            wardrobeTab ??= new WardrobeTab(plugin, plugin.Wardrobe, textureCache, zoomWindow, previewRootDirectory)
            {
                DesignsChanged = Refresh,
                StartOutfitWith = piece =>
                {
                    Config.GlamourerTab = 0;
                    plugin.SaveConfiguration();
                    editor ??= CreateEditor();
                    editor.OpenNew();
                    editor.AddPiece(piece);
                    selected = null;
                },
            };
            wardrobeTab.Draw(searchFilter, ImGui.GetContentRegionAvail().Y - footer);
            wardrobeTab.DrawFooter();
            return;
        }

        editor ??= CreateEditor();
        NewOutfit().Draw();
        var detailsWidth = Config.GlamourerShowDetails && !editor.Active ? 300f * S : 0f;
        var height = ImGui.GetContentRegionAvail().Y - footer;

        if (Config.GlamourerShowSidebar && !(Config.EditorCompact && editor.Active))
        {
            using (var sidebar = ImRaii.Child("##wardrobeDrawers", new Vector2(210f * S, height), true))
            {
                if (sidebar)
                {
                    DrawDrawers();
                }
            }

            ImGui.SameLine();
        }
        var gridWidth = ImGui.GetContentRegionAvail().X - (detailsWidth > 0 ? detailsWidth + ImGui.GetStyle().ItemSpacing.X : 0f);
        using (var grid = ImRaii.Child("##wardrobeGrid", new Vector2(gridWidth, height), false))
        {
            if (grid)
            {
                C4tTheme.DrawWatermark(plugin);
                if (editor.Active)
                {
                    editor.Draw(ImGui.GetContentRegionAvail().Y);
                }
                else
                {
                    DrawGrid();
                }
            }
        }

        if (detailsWidth > 0)
        {
            ImGui.SameLine();
            using var details = ImRaii.Child("##wardrobeDetails", new Vector2(detailsWidth, height), true, ImGuiWindowFlags.AlwaysVerticalScrollbar);
            if (details)
            {
                DrawDetails();
            }
        }

        DrawFooter();
    }

    private CharactersPage Characters()
    {
        plugin.Profiles.DesignsChanged ??= Refresh;
        return charactersPage ??= new CharactersPage(plugin)
        {
            Image = guid => CurrentImage(guid) is { } path && textureCache.GetOrLoad(path) is { Width: > 0, Height: > 0 } texture ? texture : null,
            PhotoLook = StartOutfitPhotos,
            OpenInGlamourer = guid => glamourerIpc.OpenInGlamourer(guid),
            OpenPlugins = () =>
            {
                Config.GlamourerTab = 4;
                plugin.SaveConfiguration();
            },
        };
    }

    private void DrawStatusOnly()
    {
        if (statusMessage != null && Environment.TickCount64 - statusAt < 6000)
        {
            ImGui.TextColored(statusIsError ? UiKit.Bad : UiKit.Good, statusMessage);
        }
    }

    private Guid? designToDelete;
    private bool openDesignDelete;

    private void DrawDesignDeletePopup()
    {
        if (openDesignDelete)
        {
            openDesignDelete = false;
            ImGui.OpenPopup("##deleteDesignCtx");
        }

        var name = designToDelete is { } id && designs.TryGetValue(id, out var d) ? d.DisplayName : string.Empty;
        if (UiKit.ConfirmPopup("##deleteDesignCtx", Loc.T("Outfit.DeleteConfirm", name), Loc.T("Outfit.Delete")) && designToDelete is { } target)
        {
            DeleteDesign(target);
            designToDelete = null;
        }
    }

    private void DuplicateDesign(Guid guid)
    {
        if (!designs.TryGetValue(guid, out var info))
        {
            return;
        }

        var slash = info.FullPath.LastIndexOf('/');
        var folder = slash > 0 ? info.FullPath[..slash] : string.Empty;
        var name = info.DisplayName + " " + Loc.T("Pieces.CopySuffix");
        if (plugin.Designs.Duplicate(guid, name, folder) is not { } id)
        {
            SetStatus(Loc.T("Outfit.DuplicateFailed"), true);
            return;
        }

        plugin.WardrobeCare.CopyPreviews(guid, id);
        if (Config.OutfitTags.TryGetValue(guid, out var tags))
        {
            Config.OutfitTags[id] = tags.ToList();
            plugin.SaveConfiguration();
        }

        Refresh();
        selected = id;
        SetStatus(Loc.T("Pieces.Duplicated", name), false);
    }

    private void AskDeleteDesign(Guid guid)
    {
        if (ImGui.GetIO().KeyCtrl)
        {
            DeleteDesign(guid);
            return;
        }

        designToDelete = guid;
        openDesignDelete = true;
    }

    private int lastClothingTab;

    private void DrawToolbar()
    {
        using (plugin.HeadingFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("Wardrobe.Title"));
        }

        var tabLabels = new[] { Loc.T("Manager.TabWardrobe"), Loc.T("Manager.TabCharacters"), Loc.T("Manager.TabEmotes"), Loc.T("Manager.TabAutomation"), Loc.T("Manager.TabPlugins") };
        FitSameLine(16f * S, tabLabels.Sum(l => ImGui.CalcTextSize(l).X + 52f * S));
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4f * S);
        if (Config.GlamourerTab is 0 or 1)
        {
            lastClothingTab = Config.GlamourerTab;
        }

        var activeIndex = Config.GlamourerTab switch { 3 => 1, 5 => 2, 2 => 3, 4 => 4, _ => 0 };
        var tabIcons = new[] { FontAwesomeIcon.Tshirt, FontAwesomeIcon.UserAlt, FontAwesomeIcon.TheaterMasks, FontAwesomeIcon.Magic, FontAwesomeIcon.Plug };
        var picked = UiKit.SlideToggle("managerTab", tabLabels.Select((l, i) => (tabIcons[i], l)).ToArray(), activeIndex);
        if (picked >= 0)
        {
            Config.GlamourerTab = picked switch { 1 => 3, 2 => 5, 3 => 2, 4 => 4, _ => lastClothingTab };
            lockedPageOpen = false;
            plugin.SaveConfiguration();
        }

        if (Config.GlamourerTab is 0 or 1)
        {
            FitSameLine(14f * S, 160f * S);
            ImGui.SetNextItemWidth(MathF.Max(150f * S, MathF.Min(260f * S, ImGui.GetContentRegionAvail().X * 0.3f)));
            ImGui.InputTextWithHint("##wardrobeSearch", Config.GlamourerTab == 1 ? Loc.T("Pieces.Search") : Loc.T("Wardrobe.Search"), ref searchFilter, 200);
        }

        ToolbarRight();
    }

    private void ToolbarRight()
    {
        var right = ImGui.GetWindowContentRegionMax().X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var viewLabel = Loc.T("View.Button");
        float IconTextWidth(FontAwesomeIcon icon, string text) => ImGuiComponents.GetIconButtonWithTextWidth(icon, text);
        var showView = Config.GlamourerTab is 0 or 1;
        float IconWidth(FontAwesomeIcon icon)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                return MathF.Max(ImGui.GetFrameHeight(), ImGui.CalcTextSize(icon.ToIconString()).X + ImGui.GetStyle().FramePadding.X * 2f);
            }
        }

        var lockedCount = plugin.Wardrobe.LockedMods().Count;
        var showLocked = lockedCount > 0 || lockedPageOpen;

        var lockedLabel = lockedCount.ToString();
        var buttons = IconWidth(FontAwesomeIcon.Cog) + IconWidth(FontAwesomeIcon.UndoAlt) + spacing + (showLocked ? spacing + IconTextWidth(FontAwesomeIcon.Lock, lockedLabel) : 0f) + (showView ? spacing + IconTextWidth(FontAwesomeIcon.SlidersH, viewLabel) : 0f) + 2f * S;
        ImGui.SameLine();
        if (ImGui.GetCursorPosX() + 12f * S > right - buttons)
        {
            ImGui.NewLine();
        }

        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), right - buttons));
        if (showLocked)
        {
            using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.35f }, lockedPageOpen))
            {
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Lock, lockedLabel + "##lockedMods"))
                {
                    lockedPageOpen = !lockedPageOpen;
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Locked.Tooltip"));
            }

            ImGui.SameLine();
        }

        if (ImGuiComponents.IconButton("##designMenu", FontAwesomeIcon.Cog))
        {
            ImGui.OpenPopup("##designPopup");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Design.Button"));
        }

        using (var designPopup = ImRaii.Popup("##designPopup"))
        {
            if (designPopup)
            {
                ImGui.TextDisabled(Loc.T("Design.Header").ToUpperInvariant());
                DesignSettings.Draw(plugin);
                ImGui.Separator();
                if (UiKit.MenuItem(FontAwesomeIcon.SlidersH, Loc.T("Design.AllSettings")))
                {
                    plugin.ToggleSettings();
                }
            }
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton("##vanilla", FontAwesomeIcon.UndoAlt))
        {
            var error = plugin.Wardrobe.RevertToGame();
            SetStatus(error ?? Loc.T("Wardrobe.VanillaDone"), error != null);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Wardrobe.VanillaTooltip"));
        }

        if (!showView)
        {
            return;
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.SlidersH, viewLabel))
        {
            ImGui.OpenPopup("##viewMenu");
        }

        DrawViewMenu();
    }

    private bool lockedPageOpen;
    private LockedModsPage? lockedPage;

    private void DrawViewMenu()
    {
        using var popup = ImRaii.Popup("##viewMenu");
        if (!popup)
        {
            return;
        }

        ImGui.TextDisabled(Loc.T("View.CardSize").ToUpperInvariant());
        ImGui.SetNextItemWidth(220f * S);
        var cardSize = Config.GlamourerCardSize;
        if (ImGui.SliderFloat("##wardrobeSize", ref cardSize, 100f, 260f, string.Empty))
        {
            Config.GlamourerCardSize = cardSize;
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();
        var sidebar = Config.GlamourerShowSidebar;
        if (ImGui.Checkbox(Loc.T("View.Sidebar"), ref sidebar))
        {
            Config.GlamourerShowSidebar = sidebar;
            plugin.SaveConfiguration();
        }

        var details = Config.GlamourerShowDetails;
        if (ImGui.Checkbox(Loc.T("View.Details"), ref details))
        {
            Config.GlamourerShowDetails = details;
            plugin.SaveConfiguration();
        }

        var crop = Config.GlamourerCropImages;
        if (ImGui.Checkbox(Loc.T("View.Crop"), ref crop))
        {
            Config.GlamourerCropImages = crop;
            plugin.SaveConfiguration();
        }

        if (Config.GlamourerTab != 0)
        {
            return;
        }

        ImGui.Separator();
        ImGui.TextDisabled(Loc.T("View.Sort").ToUpperInvariant());
        var sort = Config.GlamourerSort;
        if (ImGui.RadioButton(Loc.T("Wardrobe.SortName"), sort == 0))
        {
            Config.GlamourerSort = 0;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGui.RadioButton(Loc.T("Wardrobe.SortRecent"), sort == 1))
        {
            Config.GlamourerSort = 1;
            plugin.SaveConfiguration();
        }

        ImGui.Separator();
        var showAll = Config.GlamourerShowAllDesigns;
        if (ImGui.Checkbox(Loc.T("Wardrobe.ShowAllDesigns"), ref showAll))
        {
            Config.GlamourerShowAllDesigns = showAll;
            plugin.SaveConfiguration();
            if (!showAll && drawer != MineKey && drawer != AllKey && drawer != FavoritesKey && drawer != RecentKey && drawer != MissingKey)
            {
                drawer = MineKey;
            }

            Refresh();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Wardrobe.ShowAllDesignsTooltip"));
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Sync, Loc.T("GlamourerPreview.Refresh")))
        {
            Refresh();
        }
    }

    private static void FitSameLine(float spacing, float width)
    {
        ImGui.SameLine(0, spacing);
        if (ImGui.GetContentRegionAvail().X < width)
        {
            ImGui.NewLine();
        }
    }

    private void DrawDrawers()
    {
        var favorites = Config.GlamourerFavorites.Count(designs.ContainsKey);
        var recent = Config.GlamourerRecent.Count(designs.ContainsKey);
        var missing = designs.Keys.Count(g => GetPreviewPath(g) == null);

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("Outfit.NewButton"), null, null, null, new Vector2(-1, 0)))
        {
            NewOutfit().Open();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Outfit.NewTooltip"));
        }

        ImGui.Spacing();
        DrawerEntry(MineKey, FontAwesomeIcon.Magic, Loc.T("Outfit.Mine"), designs.Values.Count(d => IsMine(d.FullPath)), UiKit.Accent);
        DrawerEntry(AllKey, FontAwesomeIcon.Tshirt, Loc.T("Wardrobe.All"), designs.Count, null);
        DrawerEntry(FavoritesKey, FontAwesomeIcon.Star, Loc.T("Wardrobe.Favorites"), favorites, FavoriteColor);
        DrawerEntry(RecentKey, FontAwesomeIcon.History, Loc.T("Wardrobe.Recent"), recent, null);
        DrawerEntry(MissingKey, FontAwesomeIcon.Image, Loc.T("Wardrobe.NoImage"), missing, null);

        if (Config.GlamourerShowAllDesigns)
        {
            ImGui.Spacing();
            ImGui.TextDisabled(Loc.T("Wardrobe.Folders").ToUpperInvariant());
            ImGui.Spacing();
            DrawFolderLevel(BuildFolders(), string.Empty, 0);
        }
    }

    private void DrawerEntry(string key, FontAwesomeIcon icon, string label, int count, Vector4? iconColor, int depth = 0, bool? expandable = null, bool expanded = false)
    {
        var active = drawer == key;
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        var clicked = ImGui.InvisibleButton("##drawer" + key, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var hover = Motion.Towards("gd" + key, hovered);
        var on = Motion.Towards("gda" + key, active);
        var fill = MathF.Max(hover * 0.12f, on * 0.25f);
        if (fill > 0.005f)
        {
            drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(UiKit.Accent with { W = fill }), 6f * S);
        }

        if (on > 0.01f)
        {
            drawList.AddRectFilled(pos + new Vector2(0f, height * (1f - on) / 2f), pos + new Vector2(3f * S, height * (1f + on) / 2f), ImGui.GetColorU32(UiKit.Accent with { W = on }), 2f * S);
        }

        var x = pos.X + 8f * S + depth * 12f * S;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            if (expandable == true)
            {
                var chevron = (expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight).ToIconString();
                var chevronSize = ImGui.CalcTextSize(chevron);
                drawList.AddText(new Vector2(x, pos.Y + (height - chevronSize.Y) / 2f), ImGui.GetColorU32(UiKit.Muted), chevron);
            }

            x += expandable != null ? 14f * S : 0f;
            var text = icon.ToIconString();
            var size = ImGui.CalcTextSize(text);
            drawList.AddText(new Vector2(x, pos.Y + (height - size.Y) / 2f), ImGui.GetColorU32(iconColor ?? (active ? UiKit.Accent : UiKit.Muted)), text);
            x += 20f * S;
        }

        var countText = count.ToString();
        var countWidth = ImGui.CalcTextSize(countText).X;
        var textY = pos.Y + (height - ImGui.GetTextLineHeight()) / 2f;
        UiKit.FitText(drawList, new Vector2(x, textY), pos.X + width - countWidth - 14f * S, ImGui.GetColorU32(ImGuiCol.Text), label);
        if (hovered && ImGui.CalcTextSize(label).X > pos.X + width - countWidth - 14f * S - x)
        {
            ImGui.SetTooltip(label);
        }
        drawList.AddText(new Vector2(pos.X + width - countWidth - 8f * S, textY), ImGui.GetColorU32(UiKit.Muted), countText);

        if (clicked)
        {
            if (expandable == true && ImGui.GetMousePos().X < pos.X + 8f * S + depth * 12f * S + 14f * S)
            {
                ToggleFolder(key);
            }
            else
            {
                drawer = key;
                if (expandable == true && !expanded)
                {
                    openFolders.Add(key);
                }
            }
        }
    }

    private void ToggleFolder(string path)
    {
        if (!openFolders.Remove(path))
        {
            openFolders.Add(path);
        }
    }

    private sealed class FolderNode
    {
        public SortedDictionary<string, FolderNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int Count { get; set; }
    }

    private FolderNode BuildFolders()
    {
        var root = new FolderNode();
        foreach (var design in designs.Values.Where(d => !IsBase(d.FullPath)))
        {
            var segments = design.FullPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var node = root;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                if (!node.Children.TryGetValue(segments[i], out var child))
                {
                    child = new FolderNode();
                    node.Children[segments[i]] = child;
                }

                child.Count++;
                node = child;
            }
        }

        return root;
    }

    private void DrawFolderLevel(FolderNode node, string prefix, int depth)
    {
        foreach (var (name, child) in node.Children)
        {
            var path = prefix + name;
            var color = organization.FolderColors.TryGetValue(path, out var folderColor) ? ImGui.ColorConvertU32ToFloat4(folderColor) : (Vector4?)null;
            var open = openFolders.Contains(path);
            var hasChildren = child.Children.Count > 0;
            DrawerEntry(path, open && hasChildren ? FontAwesomeIcon.FolderOpen : FontAwesomeIcon.Folder, name, child.Count, color ?? new Vector4(1f, 0.85f, 0.45f, 1f), depth, hasChildren, open);
            if (open && hasChildren)
            {
                DrawFolderLevel(child, path + "/", depth + 1);
            }
        }
    }

    private bool imageSectionOpen;
    private TrashedDesign? lastTrashedDesign;
    private long lastTrashedDesignAt;

    private void DeleteDesign(Guid guid)
    {
        var info = designs.TryGetValue(guid, out var known) ? known : default;
        if (!plugin.WardrobeCare.TrashDesign(guid, info.DisplayName ?? guid.ToString(), info.FullPath ?? string.Empty))
        {
            SetStatus(Loc.T("Outfit.DeleteFailed"), true);
            return;
        }

        lastTrashedDesign = Config.DesignTrash.FirstOrDefault();
        lastTrashedDesignAt = Environment.TickCount64;

        Config.GlamourerFavorites.Remove(guid);
        Config.GlamourerRecent.Remove(guid);
        Config.OutfitTags.Remove(guid);
        plugin.SaveConfiguration();
        if (editor?.EditingId == guid)
        {
            editor.Close();
        }

        selected = null;
        Refresh();
        SetStatus(Loc.T("Trash.Moved", info.DisplayName ?? string.Empty), false);
    }

    private static bool IsBase(string fullPath)
    {
        fullPath = FolderMigration.Renamed(fullPath);
        return fullPath.StartsWith(DesignBuilder.BaseFolder + "/", StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(DesignBuilder.LegacyBaseFolder + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMine(string fullPath) => FolderMigration.Renamed(fullPath).StartsWith(DesignBuilder.Folder + "/", StringComparison.OrdinalIgnoreCase) && !IsBase(fullPath);

    private NewOutfitDialog? newOutfit;
    private Pages.EmotesPage? emotesPage;

    private NewOutfitDialog NewOutfit() => newOutfit ??= new NewOutfitDialog(plugin)
    {
        Scratch = () =>
        {
            editor ??= CreateEditor();
            editor.OpenNew();
            selected = null;
        },
        FromWorn = (entries, created) =>
        {
            editor ??= CreateEditor();
            editor.OpenWith(entries);
            selected = null;
            if (created > 0)
            {
                SetStatus(Loc.T("Outfit.NewCreated", created), false);
            }
        },
    };

    private OutfitEditor CreateEditor()
    {
        var created = new OutfitEditor(plugin, plugin.Wardrobe, textureCache, previewRootDirectory) { ToggleCompact = ToggleCompact };
        created.Saved += (oldId, newId) =>
        {
            if (oldId is { } from && newId is { } to && from != to)
            {
                MovePreviews(from, to);
                plugin.RemapDesign(from, to);
                CascadeLinks(from, to);
            }

            selected = newId;
            drawer = MineKey;
            Refresh();
            SetStatus(Loc.T("Outfit.Saved"), false);
        };
        return created;
    }

    private List<Guid> VisibleDesigns()
    {
        IEnumerable<Guid> query = drawer switch
        {
            AllKey => designs.Keys,
            FavoritesKey => Config.GlamourerFavorites.Where(designs.ContainsKey),
            RecentKey => Config.GlamourerRecent.Where(designs.ContainsKey),
            MissingKey => designs.Keys.Where(g => GetPreviewPath(g) == null),
            MineKey => designs.Where(d => IsMine(d.Value.FullPath)).Select(d => d.Key),
            _ => designs.Where(d => d.Value.FullPath.StartsWith(drawer + "/", StringComparison.OrdinalIgnoreCase)).Select(d => d.Key),
        };

        query = query.Where(g => !IsBase(designs[g].FullPath));
        if (!string.IsNullOrWhiteSpace(searchFilter))
        {
            query = designs.Keys.Where(g => !IsBase(designs[g].FullPath)).Where(g => designs[g].DisplayName.Contains(searchFilter, StringComparison.OrdinalIgnoreCase)
                || designs[g].FullPath.Contains(searchFilter, StringComparison.OrdinalIgnoreCase)
                || TagsOf(g).Any(t => t.Contains(searchFilter, StringComparison.OrdinalIgnoreCase)));
        }

        if (filter.Active)
        {
            query = query.Where(g => filter.Matches(TagsOf(g), () => DesignColors(g)));
        }

        if (drawer == RecentKey && string.IsNullOrWhiteSpace(searchFilter))
        {
            return query.ToList();
        }

        if (Config.GlamourerSort == 1)
        {
            return query.OrderBy(g =>
            {
                var index = Config.GlamourerRecent.IndexOf(g);
                return index < 0 ? int.MaxValue : index;
            }).ThenBy(g => designs[g].DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        return query.OrderBy(g => designs[g].DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private IReadOnlyCollection<string> TagsOf(Guid guid) => Config.OutfitTags.TryGetValue(guid, out var tags) ? tags : Array.Empty<string>();

    private IEnumerable<string> KnownTags() => Config.OutfitTags.Values.SelectMany(t => t).Concat(Config.WardrobePieces.SelectMany(p => p.Tags));

    private HashSet<int> DesignColors(Guid guid)
    {
        var now = Environment.TickCount64;
        if (designColors.TryGetValue(guid, out var cached) && now - cached.At < 30000)
        {
            return cached.Colors;
        }

        var design = plugin.Designs.Load(guid);
        var colors = design == null
            ? new HashSet<int>()
            : TagFilter.ColorsOf(design.Items.SelectMany(i => new[] { i.Stain1, i.Stain2 }), plugin.Wardrobe.Stains());
        designColors[guid] = (now, colors);
        return colors;
    }

    private string? repairStatus;

    private void DrawRepairHint()
    {
        var repair = plugin.ModRepair;
        repair.ScanIfDue();
        if (repair.Problems.Count > 0)
        {
            var names = repair.Problems.Select(p => p.ModName).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
            var designsCount = repair.Problems.Select(p => p.File).Distinct().Count();
            UiKit.Callout(FontAwesomeIcon.Unlink, UiKit.Warn, Loc.T("Repair.Hint", designsCount, string.Join(", ", names)));
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Wrench, Loc.T("Repair.Button")))
            {
                var (fixedCount, removed, unresolved) = repair.Repair();
                repairStatus = Loc.T("Repair.Done", fixedCount, removed) + (unresolved.Count > 0 ? " " + Loc.T("Repair.Unresolved", string.Join(", ", unresolved)) : string.Empty);
                Refresh();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Repair.Tooltip"));
            }

            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.T("Repair.Rescan")))
            {
                repair.ScanIfDue(true);
            }
        }

        if (repairStatus != null)
        {
            ImGui.TextColored(UiKit.Good, repairStatus);
        }

        if (repair.RestartPending)
        {
            UiKit.Hint(Loc.T("Repair.Restart"));
        }
    }

    private void DrawGrid()
    {
        DrawRepairHint();
        filter.Draw("designs", Config.OutfitTags.Where(t => designs.ContainsKey(t.Key)).SelectMany(t => t.Value));
        ImGui.Spacing();
        var visible = VisibleDesigns();
        if (visible.Count == 0)
        {
            var emptyIcon = drawer == FavoritesKey ? FontAwesomeIcon.Star : drawer == RecentKey ? FontAwesomeIcon.History : drawer == MineKey ? FontAwesomeIcon.Tshirt : FontAwesomeIcon.Search;
            var emptyText = drawer == MineKey ? Loc.T("Outfit.NoneYet") : drawer == FavoritesKey ? Loc.T("Wardrobe.NoFavorites") : drawer == RecentKey ? Loc.T("Wardrobe.NoRecent") : Loc.T("GlamourerPreview.Grid.Empty");
            UiKit.EmptyState(emptyIcon, Loc.T("Wardrobe.EmptyTitle"), emptyText, drawer == MineKey ? Loc.T("Outfit.NewButton") : null, drawer == MineKey ? () =>
            {
                NewOutfit().Open();
            } : null);
            return;
        }

        var spacing = 10f * S;
        var width = Math.Clamp(Config.GlamourerCardSize, 100f, 260f) * S;
        var imageHeight = width * 4f / 3f;
        var nameHeight = ImGui.GetTextLineHeight() * 2f + 14f * S;
        var cardSize = new Vector2(width, imageHeight + nameHeight);
        var avail = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((avail + spacing) / (width + spacing)));
        var extra = (avail - (columns * width + (columns - 1) * spacing)) / columns;
        cardSize.X += MathF.Max(0f, MathF.Min(extra, 40f * S));
        imageHeight = cardSize.X * 4f / 3f;
        cardSize.Y = imageHeight + nameHeight;
        ImGui.Dummy(new Vector2(1f, 3f * S));

        for (var index = 0; index < visible.Count; index++)
        {
            if (index % columns != 0)
            {
                ImGui.SameLine(0, spacing);
            }
            else if (index > 0)
            {
                ImGui.Dummy(new Vector2(0, MathF.Max(0f, spacing - ImGui.GetStyle().ItemSpacing.Y * 2f)));
            }

            DrawCard(visible[index], cardSize, imageHeight);
        }
    }

    private void DrawCard(Guid guid, Vector2 size, float imageHeight)
    {
        var design = designs[guid];
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + size;
        var clicked = ImGui.InvisibleButton("##card" + guid, size);
        if (!ImGui.IsItemVisible())
        {
            return;
        }

        var hovered = ImGui.IsItemHovered();
        var doubleClicked = hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
        DrawApplyContextMenu(guid);
        var anim = "ds" + guid;
        var h = Motion.Towards(anim, hovered);
        var sel = Motion.Towards(anim + "s", selected == guid);
        pos -= new Vector2(0f, 3f * S * h);
        max = pos + size;

        var drawList = ImGui.GetWindowDrawList();
        var rounding = 10f * S;
        var isSelected = selected == guid;
        var isFavorite = Config.GlamourerFavorites.Contains(guid);
        var isWorn = wornTracker is { Available: true } tracker ? tracker.Worn == guid : Config.GlamourerRecent.Count > 0 && Config.GlamourerRecent[0] == guid;
        var accent = UiKit.Accent;
        var imageMax = new Vector2(max.X, pos.Y + imageHeight);

        Motion.Shadow(drawList, pos, max, rounding, h);
        drawList.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.04f + (0.04f * h))), rounding);
        drawList.AddRectFilled(pos, imageMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), rounding, ImDrawFlags.RoundCornersTop);

        var texture = CurrentImage(guid) is { } path ? textureCache.GetOrLoad(path) : null;
        if (texture != null && texture.Width > 0 && texture.Height > 0)
        {
            DrawImage(drawList, texture, pos, imageMax, rounding);
        }
        else
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var icon = FontAwesomeIcon.Tshirt.ToIconString();
                var iconScale = 2.4f;
                var iconSize = ImGui.CalcTextSize(icon) * iconScale;
                var center = (pos + imageMax) / 2f;
                drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * iconScale, center - iconSize / 2f - new Vector2(0f, 10f * S), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.12f)), icon);
            }

            var hint = Loc.T("Wardrobe.NoImageShort");
            var hintSize = ImGui.CalcTextSize(hint);
            drawList.AddText(new Vector2((pos.X + max.X - hintSize.X) / 2f, (pos.Y + imageMax.Y) / 2f + 18f * S), ImGui.GetColorU32(UiKit.Muted), hint);
        }

        var galleryCount = Gallery(guid).Count;
        Rect? prevRect = null;
        Rect? nextRect = null;
        if (galleryCount > 1)
        {
            var current = ((galleryIndex.GetValueOrDefault(guid) % galleryCount) + galleryCount) % galleryCount;
            var dotY = pos.Y + 12f * S;
            var dotsWidth = galleryCount * 10f * S;
            for (var i = 0; i < galleryCount; i++)
            {
                var center = new Vector2(pos.X + (size.X - dotsWidth) / 2f + 5f * S + i * 10f * S, dotY);
                drawList.AddCircleFilled(center, (i == current ? 3.5f : 2.5f) * S, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, i == current ? 0.95f : 0.45f)));
            }

            if (h > 0.01f)
            {
                var arrowSize = new Vector2(24f, 34f) * S;
                var midY = pos.Y + imageHeight / 2f - arrowSize.Y / 2f;
                prevRect = new Rect(new Vector2(pos.X + 4f * S, midY), new Vector2(pos.X + 4f * S, midY) + arrowSize);
                nextRect = new Rect(new Vector2(max.X - 4f * S - arrowSize.X, midY), new Vector2(max.X - 4f * S, midY + arrowSize.Y));
                foreach (var (rect, icon) in new[] { (prevRect.Value, FontAwesomeIcon.ChevronLeft), (nextRect.Value, FontAwesomeIcon.ChevronRight) })
                {
                    var over = hovered && ImGui.IsMouseHoveringRect(rect.Min, rect.Max);
                    drawList.AddRectFilled(rect.Min, rect.Max, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, (over ? 0.65f : 0.4f) * h)), 8f * S);
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                    {
                        var glyph = icon.ToIconString();
                        var glyphSize = ImGui.CalcTextSize(glyph);
                        drawList.AddText((rect.Min + rect.Max - glyphSize) / 2f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, h)), glyph);
                    }
                }
            }
        }

        if (photoDesign == guid)
        {
            var label = Loc.T(photoStep == 2 ? "Outfit.PhotoBackShort" : "Outfit.PhotoFrontShort");
            var labelSize = ImGui.CalcTextSize(label);
            var center = (pos + imageMax) / 2f;
            drawList.AddRectFilled(center - labelSize / 2f - new Vector2(10f, 6f) * S, center + labelSize / 2f + new Vector2(10f, 6f) * S, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.7f)), 10f * S);
            drawList.AddText(center - labelSize / 2f, ImGui.GetColorU32(accent), label);
        }

        var gradientTop = imageMax.Y - 40f * S;
        drawList.AddRectFilledMultiColor(new Vector2(pos.X, gradientTop), imageMax, 0, 0, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f)), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f)));

        var starRect = (Min: new Vector2(max.X - 30f * S, pos.Y + 6f * S), Max: new Vector2(max.X - 6f * S, pos.Y + 30f * S));
        var starHovered = hovered && ImGui.IsMouseHoveringRect(starRect.Min, starRect.Max);
        var starAlpha = isFavorite ? 1f : h;
        var starPop = Motion.Towards(anim + "star", starHovered, 20f);
        if (starAlpha > 0.01f)
        {
            drawList.AddRectFilled(starRect.Min, starRect.Max, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, (0.45f + (0.25f * starPop)) * starAlpha)), 12f * S);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var star = FontAwesomeIcon.Star.ToIconString();
                var starScale = 1f + (0.15f * starPop);
                var starSize = ImGui.CalcTextSize(star) * starScale;
                var starColor = isFavorite ? FavoriteColor : new Vector4(1f, 1f, 1f, 0.5f + (0.4f * starPop));
                drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * starScale, (starRect.Min + starRect.Max - starSize) / 2f, ImGui.GetColorU32(starColor with { W = starColor.W * starAlpha }), star);
            }
        }

        Rect? wearRect = null;
        if (h > 0.01f)
        {
            var label = Loc.T("Wardrobe.Wear");
            var labelSize = ImGui.CalcTextSize(label);
            var buttonSize = new Vector2(MathF.Min(size.X - 20f * S, labelSize.X + 44f * S), labelSize.Y + 12f * S);
            var buttonMin = new Vector2(pos.X + (size.X - buttonSize.X) / 2f, imageMax.Y - buttonSize.Y - 10f * S + ((1f - h) * 8f * S));
            wearRect = hovered && h > 0.5f ? new Rect(buttonMin, buttonMin + buttonSize) : null;
            var wearHovered = wearRect != null && ImGui.IsMouseHoveringRect(buttonMin, buttonMin + buttonSize);
            var push = Motion.Towards(anim + "w", wearHovered, 20f);
            drawList.AddRectFilled(buttonMin, buttonMin + buttonSize, ImGui.GetColorU32(accent with { W = (0.8f + (0.2f * push)) * h }), buttonSize.Y / 2f);
            float iconWidth;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var icon = FontAwesomeIcon.Magic.ToIconString();
                var iconSize = ImGui.CalcTextSize(icon);
                iconWidth = iconSize.X;
                var startX = buttonMin.X + (buttonSize.X - iconWidth - 8f * S - labelSize.X) / 2f;
                drawList.AddText(new Vector2(startX, buttonMin.Y + (buttonSize.Y - iconSize.Y) / 2f), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, h)), icon);
            }

            var labelX = buttonMin.X + (buttonSize.X - iconWidth - 8f * S - labelSize.X) / 2f + iconWidth + 8f * S;
            drawList.AddText(new Vector2(labelX, buttonMin.Y + 6f * S), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, h)), label);
        }

        var x = pos.X + 10f * S;
        var y = imageMax.Y + 7f * S;
        drawList.AddCircleFilled(new Vector2(x + 3f * S, y + ImGui.GetTextLineHeight() / 2f), 3.5f * S, design.DisplayColor);
        UiKit.FitText(drawList, new Vector2(x + 12f * S, y), max.X - 8f * S, ImGui.GetColorU32(ImGuiCol.Text), design.DisplayName);
        var secondLine = new Vector2(x + 12f * S, y + ImGui.GetTextLineHeight() + 2f * S);
        if (isWorn)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var check = FontAwesomeIcon.CheckCircle.ToIconString();
                var checkSize = ImGui.CalcTextSize(check) * 0.85f;
                drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.85f, secondLine + new Vector2(0f, (ImGui.GetTextLineHeight() - checkSize.Y) / 2f), ImGui.GetColorU32(UiKit.Good), check);
                secondLine.X += checkSize.X + 5f * S;
            }

            UiKit.FitText(drawList, secondLine, max.X - 8f * S, ImGui.GetColorU32(UiKit.Good), Loc.T("Wardrobe.Worn"));
        }
        else
        {
            var folder = FolderOf(design.FullPath);
            if (folder.Length > 0)
            {
                UiKit.FitText(drawList, secondLine, max.X - 8f * S, ImGui.GetColorU32(UiKit.Muted), folder);
            }
        }

        var border = Motion.Mix(isWorn ? UiKit.Good with { W = 0.55f } : new Vector4(1f, 1f, 1f, 0.07f), accent with { W = 0.7f }, h);
        border = Motion.Mix(border, accent, sel);
        drawList.AddRect(pos, max, ImGui.GetColorU32(border), rounding, ImDrawFlags.None, 1f + sel);
        Motion.Glow(drawList, pos, max, rounding, UiKit.Good, Motion.FlashValue(anim));
        _ = isSelected;

        if (clicked)
        {
            if (prevRect is { } prev && ImGui.IsMouseHoveringRect(prev.Min, prev.Max))
            {
                StepGallery(guid, -1);
            }
            else if (nextRect is { } next && ImGui.IsMouseHoveringRect(next.Min, next.Max))
            {
                StepGallery(guid, 1);
            }
            else if (starHovered)
            {
                ToggleFavorite(guid);
            }
            else if (wearRect is { } wear && ImGui.IsMouseHoveringRect(wear.Min, wear.Max))
            {
                Wear(guid, ModifierFlags());
            }
            else
            {
                selected = guid;
            }
        }
        else if (doubleClicked && !starHovered)
        {
            Wear(guid, ModifierFlags());
        }

        if (hovered && !ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopupId))
        {
            ImGui.SetTooltip(starHovered ? (isFavorite ? Loc.T("Wardrobe.Unfavorite") : Loc.T("Wardrobe.Favorite")) : design.DisplayName + "\n" + Loc.T("Wardrobe.CardHint"));
        }
    }

    private readonly record struct Rect(Vector2 Min, Vector2 Max);

    private void DrawImage(ImDrawListPtr drawList, IDalamudTextureWrap texture, Vector2 min, Vector2 max, float rounding)
    {
        var box = max - min;
        var imageAspect = (float)texture.Width / texture.Height;
        var boxAspect = box.X / box.Y;
        if (Config.GlamourerCropImages)
        {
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
                uv0 = new Vector2(0f, (1f - visible) / 4f);
                uv1 = new Vector2(1f, (1f - visible) / 4f + visible);
            }

            drawList.AddImageRounded(texture.Handle, min, max, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersTop);
            return;
        }

        var scale = MathF.Min(box.X / texture.Width, box.Y / texture.Height);
        var size = new Vector2(texture.Width * scale, texture.Height * scale);
        var at = min + (box - size) / 2f;
        drawList.AddImage(texture.Handle, at, at + size);
    }

    private void DrawDetails()
    {
        if (selected is not { } guid || !designs.TryGetValue(guid, out var design))
        {
            ImGui.Spacing();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.TextDisabled(FontAwesomeIcon.HandPointer.ToIconString());
            }

            UiKit.Hint(Loc.T("Wardrobe.SelectHint"));
            return;
        }

        var width = ImGui.GetContentRegionAvail().X;
        var imageHeight = width * 4f / 3f;
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var imageClicked = ImGui.InvisibleButton("##detailImage", new Vector2(width, imageHeight));
        var imageHovered = ImGui.IsItemHovered();
        drawList.AddRectFilled(pos, pos + new Vector2(width, imageHeight), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 8f * S);
        var texture = CurrentImage(guid) is { } path ? textureCache.GetOrLoad(path) : null;
        if (texture != null && texture.Width > 0 && texture.Height > 0)
        {
            var scale = MathF.Min(width / texture.Width, imageHeight / texture.Height);
            var size = new Vector2(texture.Width * scale, texture.Height * scale);
            var at = pos + (new Vector2(width, imageHeight) - size) / 2f;
            drawList.AddImageRounded(texture.Handle, at, at + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * S);
        }
        else
        {
            var hint = Loc.T("Wardrobe.AddImageHint");
            var hintSize = ImGui.CalcTextSize(hint);
            drawList.AddText(pos + new Vector2((width - hintSize.X) / 2f, imageHeight / 2f), ImGui.GetColorU32(UiKit.Muted), hint);
        }

        var galleryCount = Gallery(guid).Count;
        var arrowClicked = false;
        if (galleryCount > 1)
        {
            var current = ((galleryIndex.GetValueOrDefault(guid) % galleryCount) + galleryCount) % galleryCount;
            var dotsWidth = galleryCount * 12f * S;
            for (var i = 0; i < galleryCount; i++)
            {
                var center = new Vector2(pos.X + (width - dotsWidth) / 2f + 6f * S + i * 12f * S, pos.Y + imageHeight - 12f * S);
                drawList.AddCircleFilled(center, (i == current ? 4f : 3f) * S, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, i == current ? 0.95f : 0.45f)));
            }

            var arrowSize = new Vector2(28f, 40f) * S;
            var midY = pos.Y + imageHeight / 2f - arrowSize.Y / 2f;
            foreach (var (at, icon, delta) in new[] { (new Vector2(pos.X + 6f * S, midY), FontAwesomeIcon.ChevronLeft, -1), (new Vector2(pos.X + width - 6f * S - arrowSize.X, midY), FontAwesomeIcon.ChevronRight, 1) })
            {
                var over = imageHovered && ImGui.IsMouseHoveringRect(at, at + arrowSize);
                if (over && imageClicked)
                {
                    StepGallery(guid, delta);
                    arrowClicked = true;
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

        if (imageHovered)
        {
            drawList.AddRect(pos, pos + new Vector2(width, imageHeight), ImGui.GetColorU32(UiKit.Accent), 8f * S, ImDrawFlags.None, 1.5f);
            ImGui.SetTooltip(Loc.T("Wardrobe.ZoomHint"));
        }

        if (imageClicked && !arrowClicked)
        {
            zoomWindow.Open(guid, design.DisplayName);
        }

        ImGui.Spacing();
        using (plugin.NavFont?.Push())
        {
            ImGui.TextWrapped(design.DisplayName);
        }

        var folder = FolderOf(design.FullPath);
        if (folder.Length > 0)
        {
            ImGui.TextDisabled(folder);
        }

        ImGui.Spacing();
        var isFavorite = Config.GlamourerFavorites.Contains(guid);
        var isMine = IsMine(design.FullPath);
        var menuWidth = ImGui.GetFrameHeight() * 1.3f;
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, UiKit.Accent with { W = 0.9f }))
        {
            if (ImGui.Button(Loc.T("Wardrobe.Wear") + "##wearAll", new Vector2(ImGui.GetContentRegionAvail().X - menuWidth - ImGui.GetStyle().ItemSpacing.X, ImGui.GetFrameHeight() * 1.3f)))
            {
                Wear(guid, ApplyFlagEx.DesignDefault);
            }

            {
                ImGui.SameLine();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    if (ImGui.Button(FontAwesomeIcon.CaretDown.ToIconString() + "##wearMore", new Vector2(menuWidth, ImGui.GetFrameHeight() * 1.3f)))
                    {
                        ImGui.OpenPopup("##wearMenu");
                    }
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Loc.T("Wardrobe.WearPartly"));
                }
            }
        }

        using (var wearMenu = ImRaii.Popup("##wearMenu"))
        {
            if (wearMenu)
            {
                if (UiKit.MenuItem(FontAwesomeIcon.Tshirt, Loc.T("Wardrobe.OnlyEquipment")))
                {
                    Wear(guid, ApplyFlag.Once | ApplyFlag.Equipment);
                }

                if (UiKit.MenuItem(FontAwesomeIcon.UserAlt, Loc.T("Wardrobe.OnlyAppearance")))
                {
                    Wear(guid, ApplyFlag.Once | ApplyFlag.Customization);
                }
            }
        }

        ImGui.Spacing();
        var actions = isMine ? 6 : 5;
        var actionWidth = UiKit.ActionWidth(actions);
        if (UiKit.IconAction(FontAwesomeIcon.Star, isFavorite ? Loc.T("Wardrobe.Unfavorite") : Loc.T("Wardrobe.Favorite"), actionWidth, color: FavoriteColor, active: isFavorite))
        {
            ToggleFavorite(guid);
        }

        ImGui.SameLine();
        var editTip = isMine ? Loc.T("Outfit.EditButton") : Loc.T("Outfit.CopyButton");
        if (UiKit.IconAction(isMine ? FontAwesomeIcon.Edit : FontAwesomeIcon.Copy, editTip, actionWidth))
        {
            if (editor?.OpenExisting(guid, design.DisplayName) != true)
            {
                SetStatus(Loc.T("Outfit.LoadFailed"), true);
            }
            else if (!isMine)
            {
                editor.DetachFromOriginal();
            }
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.Clone, Loc.T("Outfit.Duplicate"), actionWidth))
        {
            DuplicateDesign(guid);
        }

        ImGui.SameLine();
        var running = photoDesign == guid;
        if (UiKit.IconAction(FontAwesomeIcon.CameraRetro, running ? Loc.T(photoStep == 2 ? "Outfit.PhotoBackShort" : "Outfit.PhotoFrontShort") : Loc.T("Outfit.PhotoMode"), actionWidth, !plugin.Screenshots.Pending && objectTable.LocalPlayer != null, active: running))
        {
            StartOutfitPhotos(guid);
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.ExternalLinkAlt, Loc.T("GlamourerPreview.OpenInGlamourer"), actionWidth))
        {
            glamourerIpc.OpenInGlamourer(guid);
        }

        if (isMine)
        {
            ImGui.SameLine();
            if (UiKit.IconAction(FontAwesomeIcon.TrashAlt, Loc.T("Outfit.Delete"), actionWidth, color: UiKit.Bad))
            {
                AskDeleteDesign(guid);
            }
        }

        ImGui.Spacing();
        if (!UiKit.Fold(Loc.T("Wardrobe.ImageHeader"), ref imageSectionOpen))
        {
            return;
        }

        using (ImRaii.Disabled(!PreviewImageService.IsImageInClipboard()))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Paste, Loc.T("Wardrobe.Paste")))
            {
                SaveImage(guid, folderPath => imageService.TrySaveFromClipboard(folderPath, out var error) ? null : error ?? string.Empty);
            }
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FolderOpen, Loc.T("Wardrobe.File")))
        {
            var target = guid;
            fileDialogManager.OpenFileDialog(Loc.T("PreviewManager.Browse"), "Image Files{.png,.jpg,.jpeg,.webp,.bmp,.gif}", (success, file) =>
            {
                if (success)
                {
                    SaveImage(target, folderPath => imageService.TrySaveFromFile(file, folderPath, out var error) ? null : error ?? string.Empty);
                }
            });
        }

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);
        ImGui.InputTextWithHint("##wardrobeUrl", Loc.T("Wardrobe.UrlHint"), ref urlInput, 512);
        ImGui.SameLine();
        using (ImRaii.Disabled(pendingUrlTask != null || string.IsNullOrWhiteSpace(urlInput)))
        {
            if (ImGuiComponents.IconButton(pendingUrlTask != null ? FontAwesomeIcon.Spinner : FontAwesomeIcon.CloudDownloadAlt))
            {
                var folderPath = Path.Combine(previewRootDirectory, guid.ToString());
                Directory.CreateDirectory(folderPath);
                pendingUrlDesign = guid;
                pendingUrlTask = imageService.SaveFromUrlAsync(urlInput.Trim(), folderPath);
            }
        }
    }

    private void DrawFooter()
    {
        var visible = VisibleDesigns().Count;
        ImGui.TextDisabled(visible == designs.Count ? Loc.T("GlamourerPreview.TotalCount", designs.Count) : Loc.T("GlamourerPreview.FilteredCount", visible, designs.Count));
        ImGui.SameLine();
        ImGui.TextDisabled("·  " + Loc.T("Wardrobe.FooterHint"));
        if (statusMessage != null && Environment.TickCount64 - statusAt < 6000)
        {
            ImGui.SameLine(0, 16f * S);
            ImGui.TextColored(statusIsError ? UiKit.Bad : UiKit.Good, statusMessage);
        }

        if (lastTrashedDesign != null && Environment.TickCount64 - lastTrashedDesignAt < 10000 && Config.DesignTrash.Contains(lastTrashedDesign))
        {
            ImGui.SameLine(0, 10f * S);
            if (ImGui.SmallButton(Loc.T("Trash.Undo") + "##undoDesign"))
            {
                var restored = plugin.WardrobeCare.RestoreDesign(lastTrashedDesign);
                lastTrashedDesign = null;
                Refresh();
                if (restored is { } id)
                {
                    selected = id;
                    SetStatus(Loc.T("Trash.Restored", designs.TryGetValue(id, out var d) ? d.DisplayName : string.Empty), false);
                }
                else
                {
                    SetStatus(Loc.T("Trash.RestoreFailed"), true);
                }
            }
        }
    }

    private void DrawApplyContextMenu(Guid guid)
    {
        if (!ImGui.BeginPopupContextItem("##wardrobeContext" + guid))
        {
            return;
        }

        DrawContextItems(guid);
        ImGui.EndPopup();
    }

    private void DrawContextItems(Guid guid)
    {
        if (designs.TryGetValue(guid, out var info))
        {
            ImGui.TextDisabled(UiKit.Ellipsize(info.DisplayName, 260f * S));
            ImGui.Separator();
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Magic, Loc.T("GlamourerPreview.Context.ApplySelfAll")))
        {
            Apply(guid, objectTable.LocalPlayer, ApplyFlagEx.DesignDefault);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Tshirt, Loc.T("GlamourerPreview.Context.ApplySelfEquipment")))
        {
            Apply(guid, objectTable.LocalPlayer, ApplyFlag.Once | ApplyFlag.Equipment);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.UserAlt, Loc.T("GlamourerPreview.Context.ApplySelfCustomization")))
        {
            Apply(guid, objectTable.LocalPlayer, ApplyFlag.Once | ApplyFlag.Customization);
        }

        ImGui.Separator();
        var isFavorite = Config.GlamourerFavorites.Contains(guid);
        if (UiKit.MenuItem(FontAwesomeIcon.Star, isFavorite ? Loc.T("Wardrobe.Unfavorite") : Loc.T("Wardrobe.Favorite"), color: isFavorite ? FavoriteColor : null))
        {
            ToggleFavorite(guid);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Image, Loc.T("Wardrobe.SetImage")))
        {
            zoomWindow.Open(guid, designs[guid].DisplayName);
        }

        if (info.FullPath != null && UiKit.MenuItem(FontAwesomeIcon.CameraRetro, Loc.T("Outfit.PhotoMode"), !plugin.Screenshots.Pending && objectTable.LocalPlayer != null))
        {
            StartOutfitPhotos(guid);
        }

        var tags = Config.OutfitTags.TryGetValue(guid, out var existing) ? existing : new List<string>();
        if (filter.DrawTagMenu(tags, KnownTags()))
        {
            if (tags.Count > 0)
            {
                Config.OutfitTags[guid] = tags;
            }
            else
            {
                Config.OutfitTags.Remove(guid);
            }

            plugin.SaveConfiguration();
        }

        var mine = info.FullPath != null && IsMine(info.FullPath);
        if (UiKit.MenuItem(mine ? FontAwesomeIcon.Edit : FontAwesomeIcon.Copy, mine ? Loc.T("Outfit.EditButton") : Loc.T("Outfit.CopyButton")))
        {
            if (editor?.OpenExisting(guid, info.DisplayName) == true)
            {
                if (!mine)
                {
                    editor.DetachFromOriginal();
                }

                selected = guid;
            }
            else
            {
                SetStatus(Loc.T("Outfit.LoadFailed"), true);
            }
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Clone, Loc.T("Outfit.Duplicate")))
        {
            DuplicateDesign(guid);
        }

        if (UiKit.MenuItem(FontAwesomeIcon.ExternalLinkAlt, Loc.T("GlamourerPreview.OpenInGlamourer")))
        {
            glamourerIpc.OpenInGlamourer(guid);
        }

        if (mine)
        {
            ImGui.Separator();
            if (UiKit.MenuItem(FontAwesomeIcon.TrashAlt, Loc.T("Outfit.Delete"), color: UiKit.Bad))
            {
                AskDeleteDesign(guid);
            }
        }
    }

    private void Wear(Guid guid, ApplyFlag flags)
    {
        var actor = objectTable.LocalPlayer;
        if (actor == null)
        {
            SetStatus(Loc.T("Wardrobe.NoTarget"), true);
            return;
        }

        Apply(guid, actor, flags);
    }

    private void Apply(Guid guid, IGameObject? actor, ApplyFlag flags)
    {
        var result = glamourerIpc.Apply(guid, actor, flags);
        if (result == GlamourerApiEc.Success)
        {
            Motion.Flash("ds" + guid);
            string? modError = null;
            if (actor != null && actor.Address == objectTable.LocalPlayer?.Address && flags.HasFlag(ApplyFlag.Equipment) && plugin.Wardrobe.PenumbraAvailable)
            {
                var (mods, disabled) = plugin.Designs.LoadModStates(guid);
                modError = plugin.Wardrobe.ApplyOutfitMods(mods, disabled);
            }

            if (actor != null && actor.Address == objectTable.LocalPlayer?.Address && flags.HasFlag(ApplyFlag.Equipment))
            {
                plugin.Weapons.Request(900);
                plugin.OutfitAutomation.MarkManual();
            }

            SetStatus(Loc.T("Wardrobe.Worn.Status", designs.TryGetValue(guid, out var design) ? design.DisplayName : string.Empty), false);
            if (actor != null && actor.Address == objectTable.LocalPlayer?.Address)
            {
                var recent = Config.GlamourerRecent;
                recent.Remove(guid);
                recent.Insert(0, guid);
                if (recent.Count > MaxRecent)
                {
                    recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
                }

                plugin.SaveConfiguration();
            }

            if (modError != null)
            {
                SetStatus(modError, true);
            }
        }
        else
        {
            SetStatus(Loc.T("GlamourerPreview.ApplyError", result), true);
        }
    }

    private void ToggleFavorite(Guid guid)
    {
        if (!Config.GlamourerFavorites.Remove(guid))
        {
            Config.GlamourerFavorites.Add(guid);
        }

        plugin.SaveConfiguration();
    }

    private static ApplyFlag ModifierFlags()
    {
        var io = ImGui.GetIO();
        return io.KeyCtrl
            ? ApplyFlag.Once | ApplyFlag.Equipment
            : io.KeyShift
                ? ApplyFlag.Once | ApplyFlag.Customization
                : ApplyFlagEx.DesignDefault;
    }

    private void SaveImage(Guid guid, Func<string, string?> save)
    {
        var folderPath = Path.Combine(previewRootDirectory, guid.ToString());
        Directory.CreateDirectory(folderPath);
        var error = save(folderPath);
        previewPathCache.Remove(guid);
        if (error == null)
        {
            SetStatus(Loc.T("GlamourerPreview.Saved"), false);
        }
        else
        {
            SetStatus(string.IsNullOrEmpty(error) ? Loc.T("PreviewManager.Error.Generic") : error, true);
        }
    }

    private void SetStatus(string message, bool error)
    {
        statusMessage = message;
        statusIsError = error;
        statusAt = Environment.TickCount64;
    }

    private void PollPendingUrlTask()
    {
        if (pendingUrlTask is not { IsCompleted: true })
        {
            return;
        }

        var task = pendingUrlTask;
        pendingUrlTask = null;
        if (pendingUrlDesign is { } guid)
        {
            previewPathCache.Remove(guid);
        }

        var (success, error) = task.IsCompletedSuccessfully ? task.Result : (false, task.Exception?.GetBaseException().Message);
        if (success)
        {
            urlInput = string.Empty;
            SetStatus(Loc.T("GlamourerPreview.Saved"), false);
        }
        else
        {
            SetStatus(string.IsNullOrEmpty(error) ? Loc.T("PreviewManager.Error.Generic") : error, true);
        }
    }

    private static string FolderOf(string fullPath)
    {
        var slash = fullPath.LastIndexOf('/');
        return slash > 0 ? fullPath[..slash].Replace("/", " › ") : string.Empty;
    }

    private readonly Dictionary<Guid, (long At, List<string> Paths)> galleryCache = new();
    private readonly Dictionary<Guid, int> galleryIndex = new();
    private Guid? photoDesign;
    private int photoStep;
    private Newtonsoft.Json.Linq.JObject? photoStateBefore;
    private List<SessionMod> photoModsBefore = new();

    private List<string> Gallery(Guid guid)
    {
        var now = Environment.TickCount64;
        if (galleryCache.TryGetValue(guid, out var cached) && now - cached.At < 3000)
        {
            return cached.Paths;
        }

        var result = new List<string>();
        if (GetPreviewPath(guid) is { } main)
        {
            result.Add(main);
        }

        var folder = Path.Combine(previewRootDirectory, guid.ToString(), "gallery");
        if (Directory.Exists(folder))
        {
            result.AddRange(Directory.GetFiles(folder, "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        }

        galleryCache[guid] = (now, result);
        return result;
    }

    private string? CurrentImage(Guid guid)
    {
        var gallery = Gallery(guid);
        if (gallery.Count == 0)
        {
            return null;
        }

        var index = galleryIndex.GetValueOrDefault(guid);
        return gallery[((index % gallery.Count) + gallery.Count) % gallery.Count];
    }

    private void StepGallery(Guid guid, int delta) => galleryIndex[guid] = galleryIndex.GetValueOrDefault(guid) + delta;

    private void StartOutfitPhotos(Guid guid)
    {
        if (plugin.Screenshots.Pending || objectTable.LocalPlayer == null)
        {
            return;
        }

        photoStateBefore = Config.PhotoRestoreOutfit ? plugin.Wardrobe.CurrentState() : null;
        photoModsBefore = plugin.Wardrobe.OutfitModsSnapshot();
        photoCharacter = Config.Profiles.Find(p => p.BaseLook == guid);
        if (photoCharacter != null)
        {
            plugin.Profiles.ShowCharacter(photoCharacter);
        }
        else
        {
            Apply(guid, objectTable.LocalPlayer, ApplyFlagEx.DesignDefault);
        }
        photoDesign = guid;
        photoStep = 1;
        var focused = plugin.Camera.FocusFullBody(false);
        SetStatus(Loc.T("Outfit.PhotoFront"), false);
        plugin.Screenshots.Request(3, front =>
        {
            SavePhoto(guid, front, false);
            if (!focused)
            {
                FinishPhotos(guid, false);
                return;
            }

            photoStep = 2;
            plugin.Camera.FocusFullBody(true);
            SetStatus(Loc.T("Outfit.PhotoBack"), false);
            plugin.Screenshots.Request(2, back =>
            {
                SavePhoto(guid, back, true);
                FinishPhotos(guid, true);
            }, 0.95f);
        }, focused ? 0.95f : null);
    }

    private void SavePhoto(Guid guid, System.Drawing.Bitmap? bitmap, bool back)
    {
        if (bitmap == null)
        {
            return;
        }

        try
        {
            var folder = Path.Combine(previewRootDirectory, guid.ToString());
            if (back)
            {
                var gallery = Path.Combine(folder, "gallery");
                Directory.CreateDirectory(gallery);
                var target = Path.Combine(gallery, "back.png");
                if (File.Exists(target))
                {
                    File.Delete(target);
                }

                using var copy = new System.Drawing.Bitmap(bitmap);
                copy.Save(target, System.Drawing.Imaging.ImageFormat.Png);
            }
            else
            {
                PreviewImageService.ReplacePreview(bitmap, folder);
            }
        }
        catch (Exception)
        {
            SetStatus(Loc.T("Outfit.ShotFailed"), true);
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    private WardrobeProfile? photoCharacter;

    private void FinishPhotos(Guid guid, bool focused)
    {
        if (focused)
        {
            plugin.Camera.EndFocus();
        }

        photoDesign = null;
        photoStep = 0;
        if (photoCharacter != null)
        {
            photoCharacter = null;
            photoStateBefore = null;
            plugin.Profiles.RestoreActive();
        }
        else if (photoStateBefore is { } before)
        {
            photoStateBefore = null;
            if (plugin.Wardrobe.ApplyState(before))
            {
                plugin.Wardrobe.RestoreOutfitMods(photoModsBefore);
            }
        }

        previewPathCache.Remove(guid);
        galleryCache.Remove(guid);
        galleryIndex[guid] = 0;
        Motion.Flash("ds" + guid);
        SetStatus(Loc.T("Outfit.PhotoDone"), false);
    }

    private string? GetPreviewPath(Guid guid)
    {
        if (!previewPathCache.TryGetValue(guid, out var path))
        {
            path = ModPreviewScanner.FindPreviewImage(Path.Combine(previewRootDirectory, guid.ToString()));
            previewPathCache[guid] = path;
        }

        return path;
    }

    private void RefreshIfDue()
    {
        if (DateTime.UtcNow - lastRefresh >= RefreshInterval)
        {
            Refresh();
        }

        TrackWorn();
    }

    private void TrackWorn()
    {
        wornTracker ??= new WornDesignTracker(plugin);
        var changed = wornTracker.Update(designs.Keys, Config.GlamourerRecent);
        if (wornTracker.Available)
        {
            plugin.WornDesign = wornTracker.Worn;
        }

        if (!changed || wornTracker.Worn is not { } worn)
        {
            return;
        }

        var recent = Config.GlamourerRecent;
        if (recent.Count > 0 && recent[0] == worn)
        {
            return;
        }

        recent.Remove(worn);
        recent.Insert(0, worn);
        if (recent.Count > MaxRecent)
        {
            recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
        }

        plugin.SaveConfiguration();
    }

    private void Refresh()
    {
        var result = glamourerIpc.GetDesignList();
        glamourerAvailable = result != null;
        if (result != null && !Config.GlamourerShowAllDesigns)
        {
            result = result.Where(d => IsMine(d.Value.FullPath) || IsBase(d.Value.FullPath)).ToDictionary(d => d.Key, d => d.Value);
        }

        designs = result ?? designs;
        if (result != null)
        {
            organization = glamourerIpc.GetOrganization();
        }

        lastRefresh = DateTime.UtcNow;
        if (selected is { } guid && !designs.ContainsKey(guid))
        {
            selected = null;
        }

        previewPathCache.Clear();
    }
}
