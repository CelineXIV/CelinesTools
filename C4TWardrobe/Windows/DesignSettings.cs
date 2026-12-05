using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows;

internal static class DesignSettings
{
    public static void Draw(Plugin plugin)
    {
        var config = plugin.Configuration;
        var labels = new[] { Loc.T("Design.Standard"), Loc.T("Design.C4tBlue"), Loc.T("Design.C4tPurple") };
        var index = (int)config.Design;
        ImGui.SetNextItemWidth(200f * UiKit.Scale);
        if (ImGui.Combo(Loc.T("Design.Label") + "##design", ref index, labels, labels.Length))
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
    }
}
