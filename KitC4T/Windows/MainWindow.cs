using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using KitC4T.Windows.Pages;

namespace KitC4T.Windows;

internal enum ToolkitPage
{
    Overview,
    CommandTool,
    QuickBar,
    Orchestrion,
    PreviewManager,
    ShoppingList,
    HousingTracker,
    Slidecast,
    AutoAcceptTrade,
    GroupPoseCountdown,
    FpsPing,
    NowPlaying,
    TargetRadar,
    Camera,
    Control,
}

internal sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private readonly OverviewPage overviewPage;
    private readonly CommandToolPage commandToolPage;
    private readonly OrchestrionPage orchestrionPage;
    private readonly PreviewManagerPage previewManagerPage;
    private readonly ShoppingListPage shoppingListPage;
    private readonly HousingTrackerPage housingTrackerPage;

    private readonly SlidecastPage slidecastPage;
    private readonly AutoAcceptTradePage autoAcceptTradePage;
    private readonly GroupPoseCountdownPage groupPoseCountdownPage;
    private readonly FpsPingPage fpsPingPage;
    private readonly NowPlayingPage nowPlayingPage;
    private readonly TargetRadarPage targetRadarPage;
    private readonly CameraPage cameraPage;
    private readonly ControlPage controlPage;
    private readonly IClientState clientState;
    private ToolkitPage currentPage = ToolkitPage.Overview;
    private bool draggingNavSplitter;
    private ToolkitPage lastPage = ToolkitPage.Overview;

    public MainWindow(Plugin plugin, IClientState clientState) : base("KitC4T##MainWindow")
    {
        this.plugin = plugin;
        this.clientState = clientState;
        Size = new Vector2(820, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(560, 360), MaximumSize = new Vector2(4000, 4000) };

        overviewPage = new OverviewPage(plugin, page => currentPage = page);
        commandToolPage = new CommandToolPage(plugin);
        orchestrionPage = new OrchestrionPage(plugin, plugin.PluginInterface);
        previewManagerPage = new PreviewManagerPage(plugin, plugin.ModPreviewScanner, plugin.PreviewImageService, plugin.PreviewTextureCache, plugin.FileDialogManager);
        shoppingListPage = new ShoppingListPage(plugin.ItemLookupService, plugin.ShoppingListPricingService, plugin.FileDialogManager, plugin.TextureProvider, plugin.Configuration, plugin.SaveConfiguration);
        housingTrackerPage = new HousingTrackerPage(plugin, plugin.HousingTrackerService);

        slidecastPage = new SlidecastPage(plugin);
        autoAcceptTradePage = new AutoAcceptTradePage(plugin);
        groupPoseCountdownPage = new GroupPoseCountdownPage(plugin);
        fpsPingPage = new FpsPingPage(plugin);
        nowPlayingPage = new NowPlayingPage(plugin);
        targetRadarPage = new TargetRadarPage(plugin);
        cameraPage = new CameraPage(plugin);
        controlPage = new ControlPage(plugin);
    }

    public override bool DrawConditions() => !clientState.IsGPosing;

    private int themeColors;

    public override void PreDraw() => themeColors = C4tTheme.PushColors(plugin.Configuration);

    public override void PostDraw() => C4tTheme.PopColors(themeColors);

    public override void Draw()
    {
        C4tTheme.DrawDecorations(plugin.Configuration, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 6f);

        ImGui.BeginChild("##toolkitNav", new Vector2(plugin.Configuration.ToolkitNavWidth, 0), true);
        DrawBrand();
        var c = plugin.Configuration;
        DrawNavEntry(Loc.T("Nav.Overview"), FontAwesomeIcon.Home, ToolkitPage.Overview, null);
        DrawNavGroup(Loc.T("Nav.GroupMacros"));
        DrawNavEntry(Loc.T("Nav.CommandTool"), FontAwesomeIcon.Bolt, ToolkitPage.CommandTool, plugin.MacroRunning || c.QuickBarEnabled ? true : null);
        DrawNavEntry(Loc.T("Nav.GroupPoseCountdown"), FontAwesomeIcon.Users, ToolkitPage.GroupPoseCountdown, c.GroupPoseCountdownEnabled);
        DrawNavGroup(Loc.T("Nav.GroupLooks"));

        DrawNavEntry(Loc.T("Nav.PreviewManager"), FontAwesomeIcon.Image, ToolkitPage.PreviewManager, c.ShowPreviewInPenumbra);
        DrawNavGroup(Loc.T("Nav.GroupGameplay"));
        DrawNavEntry(Loc.T("Nav.Slidecast"), FontAwesomeIcon.Running, ToolkitPage.Slidecast, c.SlidecastEnabled);
        DrawNavEntry(Loc.T("Nav.TargetRadar"), FontAwesomeIcon.Crosshairs, ToolkitPage.TargetRadar, c.TargetRadarEnabled);
        DrawNavEntry(Loc.T("Nav.Camera"), FontAwesomeIcon.Video, ToolkitPage.Camera, c.CameraEnabled);
        DrawNavEntry(Loc.T("Nav.Control"), FontAwesomeIcon.Gamepad, ToolkitPage.Control, c.LegacyTurnEnabled || c.CombatLegacyEnabled);
        DrawNavEntry(Loc.T("Nav.FpsPing"), FontAwesomeIcon.TachometerAlt, ToolkitPage.FpsPing, c.FpsPingEnabled);
        DrawNavEntry(Loc.T("Nav.AutoAcceptTrade"), FontAwesomeIcon.Handshake, ToolkitPage.AutoAcceptTrade, c.AutoAcceptTradeEnabled);
        DrawNavEntry(Loc.T("Nav.Orchestrion"), FontAwesomeIcon.Music, ToolkitPage.Orchestrion, c.MuteOrchestrion);
        DrawNavEntry(Loc.T("Nav.NowPlaying"), FontAwesomeIcon.Headphones, ToolkitPage.NowPlaying, c.NowPlayingEnabled);
        DrawNavGroup(Loc.T("Nav.GroupHousing"));
        DrawNavEntry(Loc.T("Nav.ShoppingList"), FontAwesomeIcon.ShoppingCart, ToolkitPage.ShoppingList, null);
        DrawNavEntry(Loc.T("Nav.HousingTracker"), FontAwesomeIcon.Building, ToolkitPage.HousingTracker, null);
        ImGui.EndChild();

        ImGui.SameLine(0, 2);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, C4tTheme.Marker(plugin.Configuration) with { W = 0.35f });
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, C4tTheme.Marker(plugin.Configuration) with { W = 0.6f });
        ImGui.Button("##toolkitNavSplitter", new Vector2(4, -1));
        ImGui.PopStyleColor(3);
        if (ImGui.IsItemActive())
        {
            plugin.Configuration.ToolkitNavWidth = Math.Clamp(plugin.Configuration.ToolkitNavWidth + ImGui.GetIO().MouseDelta.X, 140f, 320f);
            draggingNavSplitter = true;
        }
        else if (draggingNavSplitter)
        {
            draggingNavSplitter = false;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        }

        ImGui.SameLine(0, 2);

        ImGui.BeginChild("##toolkitContent", Vector2.Zero, false);
        if (lastPage != currentPage)
        {
            ImGui.SetScrollY(0f);
            lastPage = currentPage;
        }

        C4tTheme.DrawWatermark(plugin);
        switch (currentPage)
        {
            case ToolkitPage.Overview:
                overviewPage.Draw();
                break;
            case ToolkitPage.CommandTool:
                commandToolPage.Draw();
                break;
            case ToolkitPage.QuickBar:
                currentPage = ToolkitPage.CommandTool;
                commandToolPage.ShowQuickBar();
                commandToolPage.Draw();
                break;
            case ToolkitPage.Orchestrion:
                orchestrionPage.Draw();
                break;
            case ToolkitPage.PreviewManager:
                previewManagerPage.Draw();
                break;
            case ToolkitPage.ShoppingList:
                shoppingListPage.Draw();
                break;
            case ToolkitPage.HousingTracker:
                housingTrackerPage.Draw();
                break;
            case ToolkitPage.Slidecast:
                slidecastPage.Draw();
                break;
            case ToolkitPage.AutoAcceptTrade:
                autoAcceptTradePage.Draw();
                break;
            case ToolkitPage.GroupPoseCountdown:
                groupPoseCountdownPage.Draw();
                break;
            case ToolkitPage.Control:
                controlPage.Draw();
                break;
            case ToolkitPage.Camera:
                cameraPage.Draw();
                break;
            case ToolkitPage.TargetRadar:
                targetRadarPage.Draw();
                break;
            case ToolkitPage.FpsPing:
                fpsPingPage.Draw();
                break;
            case ToolkitPage.NowPlaying:
                nowPlayingPage.Draw();
                break;
        }
        ImGui.EndChild();

        ImGui.PopStyleVar(3);
    }

    private void DrawBrand()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var palette = C4tTheme.Active(plugin.Configuration);
        var side = 40f * scale;
        if (plugin.GetAssetTexture("images", "icon.png") is { } icon)
        {
            ImGui.Image(icon, new Vector2(side, side));
            ImGui.SameLine(0, 8f * scale);
        }

        var top = ImGui.GetCursorPosY();
        ImGui.BeginGroup();
        using (plugin.HeadingFont?.Push())
        {
            ImGui.TextColored(palette?.Glow ?? ImGui.GetStyle().Colors[(int)ImGuiCol.Text], "KitC4T");
        }

        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4f * scale);
        ImGui.TextDisabled(Loc.T("Nav.Tagline"));
        ImGui.EndGroup();
        ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), top + side + 4f * scale));
        ImGui.Separator();
        ImGui.Spacing();
    }

    private void DrawNavGroup(string label)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Dummy(new Vector2(0, 4f * scale));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
        ImGui.TextDisabled(label.ToUpperInvariant());
    }

    public void OpenPage(ToolkitPage page)
    {
        if (IsOpen && currentPage == page)
        {
            IsOpen = false;
            return;
        }

        currentPage = page;
        IsOpen = true;
    }

    private void DrawNavEntry(string label, FontAwesomeIcon icon, ToolkitPage page, bool? active)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var isSelected = currentPage == page;
        var startPos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var lineHeight = ImGui.GetFrameHeight() + 4f * scale;

        if (ImGui.Selectable("##nav" + page, isSelected, ImGuiSelectableFlags.None, new Vector2(width, lineHeight)))
        {
            currentPage = page;
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var marker = C4tTheme.Marker(plugin.Configuration);
        var textColor = ImGui.GetColorU32(ImGuiCol.Text);
        if (isSelected)
        {
            drawList.AddRectFilled(startPos, startPos + new Vector2(3f * scale, lineHeight), ImGui.GetColorU32(marker), 2f * scale);
        }

        ImGui.PushFont(UiBuilder.IconFont);
        var iconText = icon.ToIconString();
        var iconSize = ImGui.CalcTextSize(iconText);
        var iconSlot = 18f * scale;
        var iconPos = startPos + new Vector2(10f * scale + (iconSlot - iconSize.X) / 2f, (lineHeight - iconSize.Y) / 2f);
        drawList.AddText(iconPos, isSelected || hovered ? ImGui.GetColorU32(marker) : ImGui.GetColorU32(ImGuiCol.TextDisabled), iconText);
        ImGui.PopFont();

        using (plugin.NavFont?.Push())
        {
            var textSize = ImGui.CalcTextSize(label);
            var textPos = startPos + new Vector2(10f * scale + iconSlot + 8f * scale, (lineHeight - textSize.Y) / 2f);
            drawList.AddText(textPos, textColor, label);
        }

        if (active == true)
        {
            var dot = 3.5f * scale;
            drawList.AddCircleFilled(new Vector2(startPos.X + width - 10f * scale, startPos.Y + lineHeight / 2f), dot, ImGui.GetColorU32(UiKit.Good));
        }
    }
}
