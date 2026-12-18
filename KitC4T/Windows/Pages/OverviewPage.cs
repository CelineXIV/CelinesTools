using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace KitC4T.Windows.Pages;

internal sealed class OverviewPage
{
    private readonly Plugin plugin;
    private readonly Action<ToolkitPage> navigate;

    public OverviewPage(Plugin plugin, Action<ToolkitPage> navigate)
    {
        this.plugin = plugin;
        this.navigate = navigate;
    }

    public void Draw()
    {
        var config = plugin.Configuration;
        UiKit.PageHeader(FontAwesomeIcon.Home, Loc.T("Overview.Title"), Loc.T("Overview.Intro"));
        if (Dalamud.Interface.Components.ImGuiComponents.IconButtonWithText(FontAwesomeIcon.InfoCircle, Loc.T("Changelog.Open")))
        {
            plugin.ShowChangelog();
        }

        UiKit.Section(Loc.T("Overview.Features"));
        Feature(FontAwesomeIcon.ListOl, "Overview.FeatureCommandTool", ToolkitPage.CommandTool, null);
        Feature(FontAwesomeIcon.Bolt, "Overview.FeatureQuickBar", ToolkitPage.QuickBar, config.QuickBarEnabled);
        Feature(FontAwesomeIcon.Users, "Overview.FeatureGroupPoseCountdown", ToolkitPage.GroupPoseCountdown, config.GroupPoseCountdownEnabled);
        Feature(FontAwesomeIcon.Image, "Overview.FeaturePreviewManager", ToolkitPage.PreviewManager, config.ShowPreviewInPenumbra);
        Feature(FontAwesomeIcon.Running, "Overview.FeatureSlidecast", ToolkitPage.Slidecast, config.SlidecastEnabled);
        Feature(FontAwesomeIcon.Crosshairs, "Overview.FeatureTargetRadar", ToolkitPage.TargetRadar, config.TargetRadarEnabled);
        Feature(FontAwesomeIcon.Video, "Overview.FeatureCamera", ToolkitPage.Camera, config.CameraEnabled);
        Feature(FontAwesomeIcon.Gamepad, "Overview.FeatureControl", ToolkitPage.Control, config.LegacyTurnEnabled || config.CombatLegacyEnabled);
        Feature(FontAwesomeIcon.TachometerAlt, "Overview.FeatureFpsPing", ToolkitPage.FpsPing, config.FpsPingEnabled);
        Feature(FontAwesomeIcon.Handshake, "Overview.FeatureAutoAcceptTrade", ToolkitPage.AutoAcceptTrade, config.AutoAcceptTradeEnabled);
        Feature(FontAwesomeIcon.Music, "Overview.FeatureOrchestrion", ToolkitPage.Orchestrion, config.MuteOrchestrion);
        Feature(FontAwesomeIcon.Headphones, "Overview.FeatureNowPlaying", ToolkitPage.NowPlaying, config.NowPlayingEnabled);
        Feature(FontAwesomeIcon.ShoppingCart, "Overview.FeatureShoppingList", ToolkitPage.ShoppingList, null);
        Feature(FontAwesomeIcon.Building, "Overview.FeatureHousingTracker", ToolkitPage.HousingTracker, null);

        UiKit.Section(Loc.T("Design.Header"));
        var labels = new[] { Loc.T("Design.Standard"), Loc.T("Design.C4tBlue"), Loc.T("Design.C4tPurple") };
        var index = (int)config.Design;
        ImGui.SetNextItemWidth(200f * UiKit.Scale);
        if (ImGui.Combo(Loc.T("Design.Label"), ref index, labels, labels.Length))
        {
            config.Design = (KitDesign)index;
            plugin.SaveConfiguration();
        }

        using (ImRaii.Disabled(config.Design == KitDesign.Standard))
        {
            var watermark = config.ShowWatermark;
            if (UiKit.Toggle(Loc.T("Design.Watermark") + "##watermark", ref watermark))
            {
                config.ShowWatermark = watermark;
                plugin.SaveConfiguration();
            }
        }

        UiKit.Hint(Loc.T("Design.Hint"));
        ImGui.Spacing();
        ImGui.TextDisabled("KitC4T " + typeof(Plugin).Assembly.GetName().Version?.ToString(3) + "  ·  /kitc4t");
    }

    private void Feature(FontAwesomeIcon icon, string key, ToolkitPage page, bool? active)
    {
        var scale = UiKit.Scale;
        var text = Loc.T(key);
        var colon = text.IndexOf(':');
        var name = colon > 0 ? text[..colon] : text;
        var description = colon > 0 ? text[(colon + 1)..].Trim() : string.Empty;

        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetTextLineHeight() * 2f + 10f * scale;
        if (ImGui.Selectable("##feature" + page, false, ImGuiSelectableFlags.None, new Vector2(width, height)))
        {
            navigate(page);
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconText = icon.ToIconString();
            var size = ImGui.CalcTextSize(iconText);
            var slot = 28f * scale;
            drawList.AddText(pos + new Vector2((slot - size.X) / 2f + 4f * scale, (height - size.Y) / 2f), ImGui.GetColorU32(hovered ? UiKit.Accent : UiKit.Muted), iconText);
        }

        var x = pos.X + 40f * scale;
        drawList.AddText(new Vector2(x, pos.Y + 4f * scale), ImGui.GetColorU32(ImGuiCol.Text), name);
        var nameWidth = ImGui.CalcTextSize(name).X;
        if (active == true)
        {
            var badge = Loc.T("Overview.Active");
            var badgeSize = ImGui.CalcTextSize(badge);
            var badgePos = new Vector2(x + nameWidth + 10f * scale, pos.Y + 4f * scale);
            drawList.AddRectFilled(badgePos - new Vector2(5f, 1f) * scale, badgePos + badgeSize + new Vector2(5f, 1f) * scale, ImGui.GetColorU32(UiKit.Good with { W = 0.18f }), 4f * scale);
            drawList.AddText(badgePos, ImGui.GetColorU32(UiKit.Good), badge);
        }

        var clip = new Vector4(x, pos.Y, pos.X + width - 8f * scale, pos.Y + height);
        drawList.PushClipRect(new Vector2(clip.X, clip.Y), new Vector2(clip.Z, clip.W), true);
        drawList.AddText(new Vector2(x, pos.Y + 6f * scale + ImGui.GetTextLineHeight()), ImGui.GetColorU32(UiKit.Muted), description);
        drawList.PopClipRect();
    }
}
