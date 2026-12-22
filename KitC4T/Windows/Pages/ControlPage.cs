using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace KitC4T.Windows.Pages;

internal sealed class ControlPage
{
    private readonly Plugin plugin;

    public ControlPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var c = plugin.Configuration;
        UiKit.PageHeader(FontAwesomeIcon.Gamepad, Loc.T("Nav.Control"), Loc.T("Control.Description"));

        var labels = new[] { Loc.T("Control.TabMovement"), Loc.T("Control.TabPrompt") };
        var tab = Math.Clamp(c.ControlPageTab, 0, labels.Length - 1);
        var picked = UiKit.Segmented("##controlTab", labels, tab);
        if (picked >= 0 && picked != tab)
        {
            c.ControlPageTab = picked;
            tab = picked;
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();
        if (tab == 1)
        {
            SeatSettings.Draw(plugin);
            return;
        }

        DrawMovement(c);
    }

    private void DrawMovement(Configuration c)
    {
        UiKit.Section(Loc.T("Control.TabMovement"));
        var enabled = c.LegacyTurnEnabled;
        if (UiKit.Toggle(Loc.T("Control.LegacyTurn") + "##legacyTurn", ref enabled, Loc.T("Control.LegacyTurnTooltip")))
        {
            c.LegacyTurnEnabled = enabled;
            if (enabled)
            {
                c.CombatLegacyEnabled = false;
            }

            plugin.SaveConfiguration();
        }

        if (enabled && !plugin.Camera.LegacyModeActive)
        {
            UiKit.Callout(FontAwesomeIcon.InfoCircle, UiKit.Warn, Loc.T("Control.NotLegacy"));
        }

        var combat = c.CombatLegacyEnabled;
        if (UiKit.Toggle(Loc.T("Control.CombatLegacy") + "##combatLegacy", ref combat, Loc.T("Control.CombatLegacyTooltip")))
        {
            c.CombatLegacyEnabled = combat;
            if (combat)
            {
                c.LegacyTurnEnabled = false;
            }

            plugin.SaveConfiguration();
        }

        if (combat && !plugin.Camera.StandardModeActive)
        {
            UiKit.Callout(FontAwesomeIcon.InfoCircle, UiKit.Warn, Loc.T("Control.NotStandard"));
        }

        UiKit.Hint(Loc.T("Control.OnlyOne"));
    }
}
