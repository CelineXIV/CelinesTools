using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using KitC4T.Services;

namespace KitC4T.Windows;

internal sealed class QuickBarWindow : Window
{
    private const ImGuiWindowFlags BaseFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize
        | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBackground;

    private readonly Plugin plugin;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private string filter = string.Empty;
    private int styleCount;
    private int colorCount;

    public QuickBarWindow(Plugin plugin, IDalamudPluginInterface pluginInterface, IClientState clientState, ICondition condition)
        : base("##KitC4TQuickBar", BaseFlags)
    {
        this.plugin = plugin;
        this.pluginInterface = pluginInterface;
        this.clientState = clientState;
        this.condition = condition;
        ShowCloseButton = false;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
    }

    public override bool DrawConditions()
    {
        return clientState.IsLoggedIn
            && !clientState.IsGPosing
            && !condition[ConditionFlag.BetweenAreas]
            && !condition[ConditionFlag.BetweenAreas51]
            && !condition[ConditionFlag.CreatingCharacter]
            && !condition[ConditionFlag.WatchingCutscene]
            && !condition[ConditionFlag.WatchingCutscene78]
            && !condition[ConditionFlag.OccupiedInCutSceneEvent];
    }

    public override void PreDraw()
    {
        var config = plugin.Configuration;
        Flags = config.QuickBarLocked ? BaseFlags | ImGuiWindowFlags.NoMove : BaseFlags;
        ImGui.PushFont(UiBuilder.DefaultFont);
        var scale = (Math.Clamp(config.QuickBarScale, 0.6f, 2.5f) * ScreenFit.ContentScale);
        var style = ImGui.GetStyle();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(4f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(Math.Clamp(config.QuickBarButtonSpacing, 0f, 30f)) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, style.FramePadding * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        styleCount = 6;

        var opacity = Math.Clamp(config.QuickBarOpacity, 0.1f, 1f);
        var accent = C4tTheme.Active(config)?.Accent ?? new Vector4(0.35f, 0.35f, 0.35f, 1f);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.06f, 0.05f, 0.08f, opacity));
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.04f, 0.03f, 0.06f, opacity));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, accent with { W = Math.Min(1f, opacity + 0.2f) * 0.6f });
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, accent with { W = 0.8f });
        ImGui.PushStyleColor(ImGuiCol.Border, accent with { W = 0.45f * opacity });
        colorCount = 5;
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        styleCount++;
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor(colorCount);
        ImGui.PopStyleVar(styleCount);
        ImGui.PopFont();
    }

    public override void Draw()
    {
        var config = plugin.Configuration;
        ImGui.SetWindowFontScale((Math.Clamp(config.QuickBarScale, 0.6f, 2.5f) * ScreenFit.ContentScale) / 1.2f);
        if (config.QuickBarMode == QuickBarMode.Buttons)
        {
            DrawButtons(config);
        }
        else
        {
            DrawDropdown(config);
        }
    }

    private int DrawShortcuts(Configuration config, bool startWithSameLine)
    {
        var visible = new List<string>();
        foreach (var key in QuickShortcuts.OrderedKeys(config))
        {
            if (QuickShortcuts.FindShortcut(key) is { } s)
            {
                if (config.QuickBarShortcuts.Contains(s.Key) && QuickShortcuts.IsAvailable(s, plugin))
                {
                    visible.Add(key);
                }
            }
            else if (QuickShortcuts.FindCustom(config, key) is { } b && b.Enabled && QuickShortcuts.IsAvailable(b, plugin))
            {
                visible.Add(key);
            }
        }

        if (visible.Count == 0)
        {
            return 0;
        }

        var rows = Math.Clamp(config.QuickBarRows, 1, Math.Min(10, visible.Count));
        var perRow = (visible.Count + rows - 1) / rows;
        rows = (visible.Count + perRow - 1) / perRow;
        for (var i = 0; i < visible.Count; i++)
        {
            if (i % perRow != 0 || (i == 0 && startWithSameLine && rows == 1))
            {
                ImGui.SameLine();
            }

            var key = visible[i];
            if (QuickShortcuts.FindShortcut(key) is { } shortcut)
            {
                DrawShortcut(shortcut);
            }
            else if (QuickShortcuts.FindCustom(config, key) is { } button)
            {
                DrawCustomButton(button);
            }
        }

        return rows;
    }

    private void DrawShortcut(QuickShortcuts.Shortcut shortcut)
    {
        var style = QuickShortcuts.Style(shortcut, plugin);
        var label = QuickShortcuts.DisplayLabel(shortcut, plugin);
        var showLabel = style?.ShowLabel == true;
        var dimmed = style?.Icon != null && QuickShortcuts.IsOff(shortcut, plugin);
        var pressed = DrawIconButton("##qs" + shortcut.Key, QuickShortcuts.CurrentIcon(shortcut, plugin), style?.IconColor, showLabel ? label : null, false, dimmed);

        if (ImGui.IsItemHovered())
        {
            var tip = (showLabel ? string.Empty : label) + (shortcut.Command.Length > 0 ? (showLabel ? string.Empty : "  ·  ") + shortcut.Command : string.Empty);
            if (tip.Length > 0)
            {
                ImGui.SetTooltip(tip);
            }
        }

        if (pressed)
        {
            shortcut.Run(plugin);
        }
    }

    private bool DrawIconButton(string id, FontAwesomeIcon icon, Vector4? color, string? label, bool running, bool dimmed)
    {
        var padding = ImGui.GetStyle().FramePadding;
        var height = ImGui.GetFrameHeight();
        var glyph = icon.ToIconString();
        Vector2 glyphSize;
        using (pluginInterface.UiBuilder.IconFontHandle.Push())
        {
            glyphSize = ImGui.CalcTextSize(glyph);
        }

        var labelSize = label != null ? ImGui.CalcTextSize(label) : Vector2.Zero;
        var gap = label != null ? padding.X * 0.8f : 0f;
        var width = MathF.Max(height, glyphSize.X + gap + labelSize.X + padding.X * 2f);

        var pos = ImGui.GetCursorScreenPos();
        bool pressed;
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Good with { W = 0.45f }, running))
        {
            pressed = ImGui.Button(id, new Vector2(width, height));
        }

        var drawList = ImGui.GetWindowDrawList();
        var alpha = dimmed ? 0.4f : 1f;
        var text = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var textColor = ImGui.GetColorU32(text with { W = text.W * alpha });
        var iconColor = color is { } tint ? ImGui.GetColorU32(tint with { W = tint.W * alpha }) : textColor;
        var contentWidth = glyphSize.X + gap + labelSize.X;
        var x = pos.X + (width - contentWidth) / 2f;
        using (pluginInterface.UiBuilder.IconFontHandle.Push())
        {
            drawList.AddText(new Vector2(x, pos.Y + (height - glyphSize.Y) / 2f), iconColor, glyph);
        }

        if (label != null)
        {
            drawList.AddText(new Vector2(x + glyphSize.X + gap, pos.Y + (height - labelSize.Y) / 2f), textColor, label);
        }

        return pressed;
    }

    private void DrawCustomButton(QuickBarCustomButton button)
    {
        var title = QuickShortcuts.Title(button, plugin);
        var running = plugin.RunningMacroId is { } runningId
            && (runningId == button.Id || (button.Action == QuickBarButtonAction.Macro && runningId == button.MacroId));
        var pressed = DrawIconButton("##qc" + button.Id, button.Icon, button.IconColor, button.ShowLabel ? title : null, running, false);

        if (ImGui.IsItemHovered())
        {
            var detail = QuickShortcuts.Detail(button, plugin);
            var tip = button.ShowLabel ? detail : title + (detail.Length > 0 ? "  ·  " + detail : string.Empty);
            if (running)
            {
                tip = Loc.T("QuickBar.ClickToStop");
            }

            if (tip.Length > 0)
            {
                ImGui.SetTooltip(tip);
            }
        }

        if (pressed)
        {
            if (running)
            {
                plugin.StopMacros();
            }
            else
            {
                QuickShortcuts.Run(button, plugin);
            }
        }
    }

    private void DrawButtons(Configuration config)
    {
        var iconRows = DrawShortcuts(config, false);
        var any = iconRows > 0;
        var newLineAfterIcons = iconRows > 1;
        var vertical = config.QuickBarVertical;
        var columnWidth = 0f;
        if (config.QuickBarVertical)
        {
            foreach (var macro in config.Macros)
            {
                if (macro.ShowInQuickBar)
                {
                    columnWidth = MathF.Max(columnWidth, ImGui.CalcTextSize(macro.Name).X);
                }
            }

            columnWidth += ImGui.GetStyle().FramePadding.X * 2f;
        }

        foreach (var macro in config.Macros)
        {
            if (!macro.ShowInQuickBar)
            {
                continue;
            }

            if (any && !vertical && !newLineAfterIcons)
            {
                ImGui.SameLine();
            }

            newLineAfterIcons = false;
            any = true;
            var running = plugin.RunningMacroId == macro.Id;
            using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Good with { W = 0.45f }, running))
            {
                if (ImGui.Button(macro.Name + "##qb" + macro.Id, config.QuickBarVertical ? new Vector2(columnWidth, 0) : Vector2.Zero))
                {
                    if (running)
                    {
                        plugin.StopMacros();
                    }
                    else
                    {
                        plugin.RunMacro(macro);
                    }
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(running ? Loc.T("QuickBar.ClickToStop") : Loc.T("QuickBar.ClickToRun"));
                }
            }
        }

        if (!any)
        {
            ImGui.TextDisabled(Loc.T("QuickBar.NoPinned"));
        }
    }

    private void DrawDropdown(Configuration config)
    {
        var macros = config.Macros;
        var selected = macros.Find(m => m.Id == config.QuickBarSelectedMacroId);
        var frameHeight = ImGui.GetFrameHeight();

        ImGui.SetNextItemWidth(180f * (Math.Clamp(config.QuickBarScale, 0.6f, 2.5f) * ScreenFit.ContentScale));
        using (var combo = ImRaii.Combo("##quickBarMacro", selected?.Name ?? Loc.T("QuickBar.SelectHint")))
        {
            if (combo)
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##quickBarFilter", Loc.T("QuickBar.FilterHint"), ref filter, 100);
                ImGui.Separator();

                if (macros.Count == 0)
                {
                    ImGui.TextDisabled(Loc.T("QuickBar.NoMacros"));
                }

                foreach (var macro in macros)
                {
                    if (!string.IsNullOrWhiteSpace(filter) && macro.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    if (ImGui.Selectable(macro.Name + "##sel" + macro.Id, macro == selected))
                    {
                        config.QuickBarSelectedMacroId = macro.Id;
                        plugin.SaveConfiguration();
                    }
                }
            }
        }

        ImGui.SameLine();
        var running = selected != null && plugin.RunningMacroId == selected.Id;
        using (ImRaii.Disabled(selected == null))
        {
            bool pressed;
            using (pluginInterface.UiBuilder.IconFontHandle.Push())
            {
                var iconText = (running ? FontAwesomeIcon.StopCircle : FontAwesomeIcon.PlayCircle).ToIconString();
                var iconSize = ImGui.CalcTextSize(iconText);
                var padding = ImGui.GetStyle().FramePadding;
                var side = MathF.Max(frameHeight, MathF.Max(iconSize.X, iconSize.Y) + padding.Y * 2f);
                pressed = ImGui.Button(iconText, new Vector2(side));
            }

            if (pressed && selected != null)
            {
                if (running)
                {
                    plugin.StopMacros();
                }
                else
                {
                    plugin.RunMacro(selected);
                }
            }
        }

        DrawShortcuts(config, true);
    }
}
