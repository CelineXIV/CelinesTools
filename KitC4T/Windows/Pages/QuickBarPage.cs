using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace KitC4T.Windows.Pages;

internal sealed class QuickBarPage
{
    private readonly Plugin plugin;
    private readonly HashSet<Guid> expanded = new();
    private readonly HashSet<string> expandedShortcuts = new();
    private string pluginFilter = string.Empty;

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

        DrawButtonList(config);

        UiKit.Section(Loc.T("QuickBar.LookHeader"));
        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var scale = config.QuickBarScale;
        if (ImGui.SliderFloat(Loc.T("QuickBar.Scale"), ref scale, 0.6f, 2.5f, "%.2fx"))
        {
            config.QuickBarScale = scale;
            plugin.SaveConfiguration();
        }

        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var spacing = config.QuickBarButtonSpacing;
        if (ImGui.SliderFloat(Loc.T("QuickBar.Spacing"), ref spacing, 0f, 30f, "%.0f px"))
        {
            config.QuickBarButtonSpacing = spacing;
            plugin.SaveConfiguration();
        }

        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var rows = config.QuickBarRows;
        if (ImGui.SliderInt(Loc.T("QuickBar.Rows"), ref rows, 1, 10))
        {
            config.QuickBarRows = rows;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("QuickBar.RowsTooltip"));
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

    private void DrawButtonList(Configuration config)
    {
        UiKit.Section(Loc.T("QuickBar.ShortcutsHeader"));
        UiKit.Hint(Loc.T("QuickBar.ShortcutsHint"));

        var keys = new List<string>();
        foreach (var key in QuickShortcuts.OrderedKeys(config))
        {
            if (QuickShortcuts.FindShortcut(key) is { } s)
            {
                if (QuickShortcuts.IsAvailable(s, plugin))
                {
                    keys.Add(key);
                }
            }
            else if (QuickShortcuts.FindCustom(config, key) != null)
            {
                keys.Add(key);
            }
        }

        string? swapA = null;
        string? swapB = null;
        QuickBarCustomButton? remove = null;
        for (var i = 0; i < keys.Count; i++)
        {
            using var id = ImRaii.PushId(keys[i]);
            var result = RowResult.None;
            if (QuickShortcuts.FindShortcut(keys[i]) is { } shortcut)
            {
                result = DrawShortcutRow(config, shortcut, i, keys.Count);
            }
            else if (QuickShortcuts.FindCustom(config, keys[i]) is { } button)
            {
                result = DrawCustomRow(button, i, keys.Count);
                if (result == RowResult.Delete)
                {
                    remove = button;
                }
            }

            if (result == RowResult.Up || result == RowResult.Down)
            {
                swapA = keys[i];
                swapB = keys[i + (result == RowResult.Up ? -1 : 1)];
            }
        }

        if (swapA != null && swapB != null)
        {
            QuickShortcuts.Swap(config, swapA, swapB);
            plugin.SaveConfiguration();
        }

        if (remove != null)
        {
            expanded.Remove(remove.Id);
            config.QuickBarCustomButtons.Remove(remove);
            config.QuickBarButtonOrder.Remove(QuickShortcuts.KeyOf(remove));
            plugin.SaveConfiguration();
        }

        if (Dalamud.Interface.Components.ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, Loc.T("QuickBar.CustomAdd")))
        {
            var button = new QuickBarCustomButton();
            config.QuickBarCustomButtons.Add(button);
            expanded.Add(button.Id);
            plugin.SaveConfiguration();
        }
    }

    private RowResult DrawShortcutRow(Configuration config, KitC4T.Windows.QuickShortcuts.Shortcut shortcut, int index, int count)
    {
        var result = RowResult.None;
        var style = KitC4T.Windows.QuickShortcuts.Style(shortcut, plugin);
        var icon = style?.Icon ?? shortcut.Icon;
        if (IconPicker.DrawButton("qs" + shortcut.Key, ref icon, style?.IconColor))
        {
            EditStyle(config, shortcut.Key, s => s.Icon = icon == shortcut.Icon ? null : icon);
        }

        var rowHeight = ImGui.GetItemRectSize().Y;
        var actionWidth = ImGui.GetFrameHeight() * 1.15f;
        var actionsWidth = actionWidth * 4f + ImGui.GetStyle().ItemSpacing.X * 3f;
        ImGui.SameLine();
        var rowTop = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(rowTop + (rowHeight - ImGui.GetFrameHeight()) / 2f);
        var on = config.QuickBarShortcuts.Contains(shortcut.Key);
        if (ImGui.Checkbox(KitC4T.Windows.QuickShortcuts.DisplayLabel(shortcut, plugin) + "##on", ref on))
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

        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - actionsWidth);
        ImGui.SetCursorPosY(rowTop + (rowHeight - actionWidth) / 2f);
        var open = expandedShortcuts.Contains(shortcut.Key);
        if (UiKit.IconAction(FontAwesomeIcon.Pen, Loc.T("QuickBar.CustomEdit"), actionWidth, true, null, open))
        {
            if (!expandedShortcuts.Remove(shortcut.Key))
            {
                expandedShortcuts.Add(shortcut.Key);
            }
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.ArrowUp, Loc.T("QuickBar.CustomUp"), actionWidth, index > 0))
        {
            result = RowResult.Up;
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.ArrowDown, Loc.T("QuickBar.CustomDown"), actionWidth, index < count - 1))
        {
            result = RowResult.Down;
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.Undo, Loc.T("QuickBar.ShortcutReset"), actionWidth, style != null && !style.IsDefault))
        {
            config.QuickBarShortcutStyles.Remove(shortcut.Key);
            plugin.SaveConfiguration();
        }

        if (open)
        {
            DrawShortcutEditor(config, shortcut);
        }

        ImGui.Spacing();
        return result;
    }

    private void DrawShortcutEditor(Configuration config, KitC4T.Windows.QuickShortcuts.Shortcut shortcut)
    {
        using var indent = ImRaii.PushIndent(ImGui.GetFrameHeight() * 1.6f + ImGui.GetStyle().ItemSpacing.X);
        var style = KitC4T.Windows.QuickShortcuts.Style(shortcut, plugin);

        var label = style?.Label ?? string.Empty;
        ImGui.SetNextItemWidth(UiKit.FieldWidth(260f));
        if (ImGui.InputTextWithHint(Loc.T("QuickBar.CustomLabel") + "##label", KitC4T.Windows.QuickShortcuts.Label(shortcut), ref label, 64))
        {
            EditStyle(config, shortcut.Key, s => s.Label = label);
        }

        var showLabel = style?.ShowLabel == true;
        if (UiKit.Toggle(Loc.T("QuickBar.CustomShowLabel") + "##showLabel", ref showLabel))
        {
            EditStyle(config, shortcut.Key, s => s.ShowLabel = showLabel);
        }

        var tinted = style?.IconColor != null;
        if (UiKit.Toggle(Loc.T("QuickBar.CustomIconColor") + "##tinted", ref tinted))
        {
            EditStyle(config, shortcut.Key, s => s.IconColor = tinted ? UiKit.Accent : null);
        }

        if (KitC4T.Windows.QuickShortcuts.Style(shortcut, plugin)?.IconColor is { } color)
        {
            ImGui.SameLine();
            if (UiKit.ColorEdit("##iconColor", color, out var picked))
            {
                EditStyle(config, shortcut.Key, s => s.IconColor = picked);
            }
        }

        if (shortcut.IconFor != null)
        {
            UiKit.Hint(Loc.T("QuickBar.ShortcutToggleHint"));
        }

        ImGui.Spacing();
    }

    private void EditStyle(Configuration config, string key, Action<QuickBarShortcutStyle> change)
    {
        if (!config.QuickBarShortcutStyles.TryGetValue(key, out var style))
        {
            style = new QuickBarShortcutStyle();
            config.QuickBarShortcutStyles[key] = style;
        }

        change(style);
        if (style.IsDefault)
        {
            config.QuickBarShortcutStyles.Remove(key);
        }

        plugin.SaveConfiguration();
    }

    private enum RowResult
    {
        None,
        Up,
        Down,
        Delete,
    }

    private RowResult DrawCustomRow(QuickBarCustomButton button, int index, int count)
    {
        var result = RowResult.None;
        var icon = button.Icon;
        if (IconPicker.DrawButton(button.Id.ToString(), ref icon, button.IconColor))
        {
            button.Icon = icon;
            plugin.SaveConfiguration();
        }

        var rowHeight = ImGui.GetItemRectSize().Y;
        var actionWidth = ImGui.GetFrameHeight() * 1.15f;
        var actionsWidth = actionWidth * 4f + ImGui.GetStyle().ItemSpacing.X * 3f;
        ImGui.SameLine();
        var textStart = ImGui.GetCursorPos();
        var textWidth = ImGui.GetContentRegionAvail().X - actionsWidth - ImGui.GetStyle().ItemSpacing.X;
        var available = QuickShortcuts.IsAvailable(button, plugin);
        using (ImRaii.Group())
        {
            ImGui.SetCursorPosY(textStart.Y + (rowHeight - ImGui.GetTextLineHeight() * 2f - ImGui.GetStyle().ItemSpacing.Y) / 2f);
            var title = UiKit.Ellipsize(QuickShortcuts.Title(button, plugin), textWidth);
            if (!button.Enabled || !available)
            {
                ImGui.TextDisabled(title);
            }
            else
            {
                ImGui.TextUnformatted(title);
            }

            var detail = available ? QuickShortcuts.Detail(button, plugin) : Loc.T("QuickBar.CustomUnavailable");
            using (ImRaii.PushColor(ImGuiCol.Text, available ? UiKit.Muted : UiKit.Warn))
            {
                ImGui.TextUnformatted(UiKit.Ellipsize(detail.Length > 0 ? detail : " ", textWidth));
            }
        }

        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - actionsWidth);
        ImGui.SetCursorPosY(textStart.Y + (rowHeight - ImGui.GetFrameHeight() * 1.15f) / 2f);
        var open = expanded.Contains(button.Id);
        if (UiKit.IconAction(FontAwesomeIcon.Pen, Loc.T("QuickBar.CustomEdit"), actionWidth, true, null, open))
        {
            if (!expanded.Remove(button.Id))
            {
                expanded.Add(button.Id);
            }
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.ArrowUp, Loc.T("QuickBar.CustomUp"), actionWidth, index > 0))
        {
            result = RowResult.Up;
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.ArrowDown, Loc.T("QuickBar.CustomDown"), actionWidth, index < count - 1))
        {
            result = RowResult.Down;
        }

        ImGui.SameLine();
        if (UiKit.IconAction(FontAwesomeIcon.TrashAlt, Loc.T("QuickBar.CustomDelete"), actionWidth, true, UiKit.Bad))
        {
            ImGui.OpenPopup("##confirmDelete");
        }

        if (UiKit.ConfirmPopup("##confirmDelete", Loc.T("QuickBar.CustomDeleteConfirm", QuickShortcuts.Title(button, plugin)), Loc.T("QuickBar.CustomDelete")))
        {
            result = RowResult.Delete;
        }

        if (open)
        {
            DrawEditor(button);
        }

        ImGui.Spacing();
        return result;
    }

    private void DrawEditor(QuickBarCustomButton button)
    {
        using var indent = ImRaii.PushIndent(ImGui.GetFrameHeight() * 1.6f + ImGui.GetStyle().ItemSpacing.X);
        var changed = false;

        var label = button.Label;
        ImGui.SetNextItemWidth(UiKit.FieldWidth(260f));
        if (ImGui.InputTextWithHint(Loc.T("QuickBar.CustomLabel") + "##label", Loc.T("QuickBar.CustomLabelHint"), ref label, 64))
        {
            button.Label = label;
            changed = true;
        }

        var actionLabels = new[]
        {
            Loc.T("QuickBar.CustomActionCommand"),
            Loc.T("QuickBar.CustomActionPluginMain"),
            Loc.T("QuickBar.CustomActionPluginConfig"),
            Loc.T("QuickBar.CustomActionMacro"),
        };
        var action = (int)button.Action;
        ImGui.SetNextItemWidth(UiKit.FieldWidth(260f));
        if (ImGui.Combo(Loc.T("QuickBar.CustomAction") + "##action", ref action, actionLabels, actionLabels.Length))
        {
            button.Action = (QuickBarButtonAction)action;
            changed = true;
        }

        switch (button.Action)
        {
            case QuickBarButtonAction.Command:
                var command = button.Command;
                var width = MathF.Min(ImGui.GetContentRegionAvail().X, 420f * UiKit.Scale);
                if (ImGui.InputTextMultiline("##command", ref command, 2000, new Vector2(width, ImGui.GetTextLineHeight() * 4.5f)))
                {
                    button.Command = command;
                    changed = true;
                }

                UiKit.Hint(Loc.T("QuickBar.CustomCommandHint"));
                break;
            case QuickBarButtonAction.PluginMain:
            case QuickBarButtonAction.PluginConfig:
                changed |= DrawPluginCombo(button);
                break;
            case QuickBarButtonAction.Macro:
                changed |= DrawMacroCombo(button);
                break;
        }

        var showLabel = button.ShowLabel;
        if (UiKit.Toggle(Loc.T("QuickBar.CustomShowLabel") + "##showLabel", ref showLabel))
        {
            button.ShowLabel = showLabel;
            changed = true;
        }

        var tinted = button.IconColor != null;
        if (UiKit.Toggle(Loc.T("QuickBar.CustomIconColor") + "##tinted", ref tinted))
        {
            button.IconColor = tinted ? UiKit.Accent : null;
            changed = true;
        }

        if (button.IconColor is { } color)
        {
            ImGui.SameLine();
            if (UiKit.ColorEdit("##iconColor", color, out var picked))
            {
                button.IconColor = picked;
                changed = true;
            }
        }

        var enabled = button.Enabled;
        if (UiKit.Toggle(Loc.T("QuickBar.CustomEnabled") + "##enabled", ref enabled))
        {
            button.Enabled = enabled;
            changed = true;
        }

        if (changed)
        {
            plugin.SaveConfiguration();
        }
    }

    private bool DrawPluginCombo(QuickBarCustomButton button)
    {
        var changed = false;
        var plugins = plugin.LoadedPlugins();
        var current = plugins.FirstOrDefault(p => string.Equals(p.InternalName, button.PluginInternalName, StringComparison.OrdinalIgnoreCase));
        var preview = current?.Name ?? (button.PluginInternalName.Length > 0 ? button.PluginInternalName : Loc.T("QuickBar.CustomPickPlugin"));
        ImGui.SetNextItemWidth(UiKit.FieldWidth(260f));
        using (var combo = ImRaii.Combo(Loc.T("QuickBar.CustomPlugin") + "##plugin", preview, ImGuiComboFlags.HeightLarge))
        {
            if (combo)
            {
                if (ImGui.IsWindowAppearing())
                {
                    pluginFilter = string.Empty;
                    ImGui.SetKeyboardFocusHere();
                }

                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##pluginFilter", Loc.T("QuickBar.FilterHint"), ref pluginFilter, 64);
                foreach (var entry in plugins)
                {
                    if (pluginFilter.Length > 0
                        && entry.Name.IndexOf(pluginFilter, StringComparison.OrdinalIgnoreCase) < 0
                        && entry.InternalName.IndexOf(pluginFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    if (!entry.HasMainUi && !entry.HasConfigUi)
                    {
                        continue;
                    }

                    if (ImGui.Selectable(entry.Name + "##" + entry.InternalName, current == entry))
                    {
                        button.PluginInternalName = entry.InternalName;
                        changed = true;
                    }
                }
            }
        }

        if (current != null)
        {
            var wantConfig = button.Action == QuickBarButtonAction.PluginConfig;
            if (wantConfig ? !current.HasConfigUi : !current.HasMainUi)
            {
                UiKit.Hint(Loc.T(wantConfig ? "QuickBar.CustomNoConfigUi" : "QuickBar.CustomNoMainUi"));
            }
        }

        return changed;
    }

    private bool DrawMacroCombo(QuickBarCustomButton button)
    {
        var changed = false;
        var macros = plugin.Configuration.Macros;
        var current = macros.Find(m => m.Id == button.MacroId);
        ImGui.SetNextItemWidth(UiKit.FieldWidth(260f));
        using (var combo = ImRaii.Combo(Loc.T("QuickBar.CustomMacro") + "##macro", current?.Name ?? Loc.T("QuickBar.SelectHint")))
        {
            if (combo)
            {
                if (macros.Count == 0)
                {
                    ImGui.TextDisabled(Loc.T("QuickBar.NoMacros"));
                }

                foreach (var macro in macros)
                {
                    if (ImGui.Selectable(macro.Name + "##" + macro.Id, macro == current))
                    {
                        button.MacroId = macro.Id;
                        changed = true;
                    }
                }
            }
        }

        return changed;
    }
}
