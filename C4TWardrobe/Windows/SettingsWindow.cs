using System.Numerics;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using C4TWardrobe.Windows.Pages;

namespace C4TWardrobe.Windows;

internal sealed class SettingsWindow : Window
{
    private readonly GlamourerPreviewPage page;
    private readonly Plugin plugin;
    private int themeColors;

    public SettingsWindow(Plugin plugin)
        : base(Loc.T("Settings.Title") + "##C4TWardrobeSettings")
    {
        this.plugin = plugin;
        page = new GlamourerPreviewPage(plugin);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 360), MaximumSize = new Vector2(1200, 1400) };
        Size = new Vector2(560, 640);
        SizeCondition = Dalamud.Bindings.ImGui.ImGuiCond.FirstUseEver;
    }

    public override void PreDraw() => themeColors = C4tTheme.PushColors(plugin.Configuration);

    public override void PostDraw() => C4tTheme.PopColors(themeColors);

    public override void Draw()
    {
        C4tTheme.DrawDecorations(plugin.Configuration, 1f);
        page.Draw();
    }
}
