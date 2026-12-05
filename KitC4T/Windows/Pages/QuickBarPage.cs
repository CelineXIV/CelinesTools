using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace KitC4T.Windows.Pages;

internal sealed class QuickBarPage
{
    private readonly Plugin plugin;

    public QuickBarPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var config = plugin.Configuration;
        UiKit.Hint(Loc.T("QuickBar.Description"));

        var enabled = config.QuickBarEnabled;
        if (UiKit.Toggle(Loc.T("QuickBar.EnableCheckbox") + "##qbEnable", ref enabled))
        {
            plugin.SetQuickBarEnabled(enabled);
        }

        using var disabled = ImRaii.Disabled(!enabled);

        UiKit.Section(Loc.T("QuickBar.ModeHeader"));
        var mode = (int)config.QuickBarMode;
        if (ImGui.RadioButton(Loc.T("QuickBar.ModeDropdown"), ref mode, (int)QuickBarMode.Dropdown))
        {
            config.QuickBarMode = QuickBarMode.Dropdown;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine();
        if (ImGui.RadioButton(Loc.T("QuickBar.ModeButtons"), ref mode, (int)QuickBarMode.Buttons))
        {
            config.QuickBarMode = QuickBarMode.Buttons;
            plugin.SaveConfiguration();
        }

        if (config.QuickBarMode == QuickBarMode.Buttons)
        {
            var vertical = config.QuickBarVertical;
            if (UiKit.Toggle(Loc.T("QuickBar.Vertical") + "##qbVertical", ref vertical))
            {
                config.QuickBarVertical = vertical;
                plugin.SaveConfiguration();
            }

            var pinned = config.Macros.FindAll(m => m.ShowInQuickBar).Count;
            UiKit.Hint(Loc.T("QuickBar.ButtonsHint", pinned));
        }

        UiKit.Section(Loc.T("QuickBar.ShortcutsHeader"));
        UiKit.Hint(Loc.T("QuickBar.ShortcutsHint"));
        foreach (var shortcut in KitC4T.Windows.QuickShortcuts.All)
        {
            if (!KitC4T.Windows.QuickShortcuts.IsAvailable(shortcut, plugin))
            {
                continue;
            }

            var on = config.QuickBarShortcuts.Contains(shortcut.Key);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Accent, shortcut.Icon.ToIconString());
            }

            ImGui.SameLine(32f * UiKit.Scale);
            if (ImGui.Checkbox(KitC4T.Windows.QuickShortcuts.Label(shortcut) + "##qs" + shortcut.Key, ref on))
            {
                if (on)
                {
                    config.QuickBarShortcuts.Add(shortcut.Key);
                }
                else
                {
                    config.QuickBarShortcuts.Remove(shortcut.Key);
                }

                plugin.SaveConfiguration();
            }

            if (shortcut.Command.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextDisabled(shortcut.Command);
            }
        }

        UiKit.Section(Loc.T("QuickBar.LookHeader"));
        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var scale = config.QuickBarScale;
        if (ImGui.SliderFloat(Loc.T("QuickBar.Scale"), ref scale, 0.6f, 2.5f, "%.2fx"))
        {
            config.QuickBarScale = scale;
            plugin.SaveConfiguration();
        }

        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var opacity = config.QuickBarOpacity;
        if (ImGui.SliderFloat(Loc.T("QuickBar.Opacity"), ref opacity, 0.1f, 1f, "%.2f"))
        {
            config.QuickBarOpacity = opacity;
            plugin.SaveConfiguration();
        }

        var locked = config.QuickBarLocked;
        if (UiKit.Toggle(Loc.T("QuickBar.Locked") + "##qbLocked", ref locked))
        {
            config.QuickBarLocked = locked;
            plugin.SaveConfiguration();
        }
    }
}
