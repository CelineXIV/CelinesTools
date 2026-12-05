using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows;

internal static class GlamourerModsSetting
{
    private static string? error;
    private static bool openConfirm;

    private static float S => ImGuiHelpers.GlobalScale;

    public static bool NeedsHint(Plugin plugin) => plugin.Configuration.GlamourerModsHint && plugin.GlamourerConfig.AlwaysApplyAssociatedMods == false;

    public static void DrawHint(Plugin plugin, string id)
    {
        if (!NeedsHint(plugin))
        {
            return;
        }

        using var pushId = ImRaii.PushId(id);
        UiKit.Callout(FontAwesomeIcon.ExclamationTriangle, UiKit.Warn, Loc.T("GlamourerMods.Hint"));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Check, Loc.T("GlamourerMods.Enable")))
        {
            openConfirm = true;
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.EyeSlash, Loc.T("GlamourerMods.Dismiss")))
        {
            plugin.Configuration.GlamourerModsHint = false;
            plugin.SaveConfiguration();
        }

        DrawConfirm(plugin);
    }

    public static void DrawSetting(Plugin plugin)
    {
        var state = plugin.GlamourerConfig.AlwaysApplyAssociatedMods;
        if (state == null)
        {
            UiKit.Hint(Loc.T("GlamourerMods.NoFile"));
            return;
        }

        var value = state.Value;
        if (UiKit.Toggle(Loc.T("GlamourerMods.Toggle") + "##glamAssoc", ref value))
        {
            if (value)
            {
                openConfirm = true;
            }
            else
            {
                error = plugin.GlamourerConfig.SetAlwaysApplyAssociatedMods(false);
            }
        }

        UiKit.Hint(Loc.T("GlamourerMods.ToggleHint"));
        if (plugin.GlamourerConfig.RestartPending)
        {
            UiKit.Callout(FontAwesomeIcon.Redo, UiKit.Warn, Loc.T("GlamourerMods.Restart"));
        }

        if (error != null)
        {
            ImGui.TextColored(UiKit.Bad, error);
        }

        var hint = plugin.Configuration.GlamourerModsHint;
        if (ImGui.Checkbox(Loc.T("GlamourerMods.ShowHint") + "##glamAssocHint", ref hint))
        {
            plugin.Configuration.GlamourerModsHint = hint;
            plugin.SaveConfiguration();
        }

        DrawConfirm(plugin);
    }

    private static void DrawConfirm(Plugin plugin)
    {
        if (openConfirm)
        {
            openConfirm = false;
            ImGui.OpenPopup("##glamAssocConfirm");
        }

        ImGui.SetNextWindowSize(new Vector2(420f * S, 0f));
        using var popup = ImRaii.Popup("##glamAssocConfirm");
        if (!popup)
        {
            return;
        }

        ImGui.TextColored(UiKit.Warn, Loc.T("GlamourerMods.ConfirmTitle"));
        ImGui.Separator();
        ImGui.TextWrapped(Loc.T("GlamourerMods.ConfirmText"));
        ImGui.Spacing();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Check, Loc.T("GlamourerMods.ConfirmYes")))
        {
            error = plugin.GlamourerConfig.SetAlwaysApplyAssociatedMods(true);
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Times, Loc.T("GlamourerMods.ConfirmNo")))
        {
            ImGui.CloseCurrentPopup();
        }
    }
}
