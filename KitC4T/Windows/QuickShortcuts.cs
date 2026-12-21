using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using KitC4T.Services;

namespace KitC4T.Windows;

internal static class QuickShortcuts
{
    public sealed record Shortcut(string Key, FontAwesomeIcon Icon, string Command, Action<Plugin> Run, Func<Plugin, bool>? Available = null, Func<Plugin, FontAwesomeIcon>? IconFor = null);

    public static bool IsAvailable(Shortcut shortcut, Plugin plugin) => shortcut.Available?.Invoke(plugin) ?? true;

    public static QuickBarShortcutStyle? Style(Shortcut shortcut, Plugin plugin) =>
        plugin.Configuration.QuickBarShortcutStyles.TryGetValue(shortcut.Key, out var style) ? style : null;

    public static bool IsOff(Shortcut shortcut, Plugin plugin) => shortcut.IconFor != null && shortcut.IconFor(plugin) != shortcut.Icon;

    public static FontAwesomeIcon CurrentIcon(Shortcut shortcut, Plugin plugin) =>
        Style(shortcut, plugin)?.Icon ?? shortcut.IconFor?.Invoke(plugin) ?? shortcut.Icon;

    public static string DisplayLabel(Shortcut shortcut, Plugin plugin) =>
        Style(shortcut, plugin) is { } style && style.Label.Trim().Length > 0 ? style.Label.Trim() : Label(shortcut);

    private static void ToggleTargetRadarOverlay(Plugin plugin)
    {
        plugin.Configuration.TargetRadarOverlayVisible = !plugin.Configuration.TargetRadarOverlayVisible;
        plugin.SaveConfiguration();
    }

    public static readonly IReadOnlyList<Shortcut> All = new List<Shortcut>
    {
        new("KitC4T", FontAwesomeIcon.Toolbox, "/kitc4t", p => p.ToggleMainUi()),
        new("HousingTracker", FontAwesomeIcon.Building, string.Empty, p => p.OpenMainPage(ToolkitPage.HousingTracker)),
        new("ShoppingList", FontAwesomeIcon.ShoppingCart, string.Empty, p => p.OpenMainPage(ToolkitPage.ShoppingList)),
        new("Freecam", FontAwesomeIcon.Video, "/freecam", p => p.Camera.ToggleFreecam()),
        new("TargetRadar", FontAwesomeIcon.Crosshairs, string.Empty, p => p.OpenMainPage(ToolkitPage.TargetRadar)),
        new("TargetRadarToggle", FontAwesomeIcon.Eye, string.Empty, ToggleTargetRadarOverlay, p => p.Configuration.TargetRadarEnabled,
            p => p.Configuration.TargetRadarOverlayVisible ? FontAwesomeIcon.Eye : FontAwesomeIcon.EyeSlash),
        new("NowPlaying", FontAwesomeIcon.Headphones, string.Empty, p => p.SetNowPlayingEnabled(!p.Configuration.NowPlayingEnabled)),
        new("C4TWardrobe", FontAwesomeIcon.Tshirt, "/c4twardrobe", p => p.RunCommand("/c4twardrobe"), p => p.IsPluginLoaded("C4TWardrobe")),
    };

    public static string Label(Shortcut shortcut) => Loc.T("Shortcut." + shortcut.Key);

    public static string KeyOf(Shortcut shortcut) => "s:" + shortcut.Key;

    public static string KeyOf(QuickBarCustomButton button) => "c:" + button.Id;

    public static Shortcut? FindShortcut(string key) =>
        key.StartsWith("s:", StringComparison.Ordinal) ? All.FirstOrDefault(s => s.Key == key[2..]) : null;

    public static QuickBarCustomButton? FindCustom(Configuration config, string key) =>
        key.StartsWith("c:", StringComparison.Ordinal) ? config.QuickBarCustomButtons.Find(b => KeyOf(b) == key) : null;

    public static List<string> OrderedKeys(Configuration config)
    {
        var known = All.Select(KeyOf).Concat(config.QuickBarCustomButtons.Select(KeyOf)).ToList();
        var knownSet = new HashSet<string>(known);
        var result = new List<string>();
        var seen = new HashSet<string>();
        foreach (var key in config.QuickBarButtonOrder)
        {
            if (knownSet.Contains(key) && seen.Add(key))
            {
                result.Add(key);
            }
        }

        foreach (var key in known)
        {
            if (seen.Add(key))
            {
                result.Add(key);
            }
        }

        return result;
    }

    public static void Swap(Configuration config, string a, string b)
    {
        var order = OrderedKeys(config);
        var ia = order.IndexOf(a);
        var ib = order.IndexOf(b);
        if (ia < 0 || ib < 0)
        {
            return;
        }

        (order[ia], order[ib]) = (order[ib], order[ia]);
        config.QuickBarButtonOrder = order;
    }

    public static List<string> CommandLines(QuickBarCustomButton button) =>
        button.Command
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith('/'))
            .ToList();

    public static bool IsAvailable(QuickBarCustomButton button, Plugin plugin) => button.Action switch
    {
        QuickBarButtonAction.Command => CommandLines(button).Count > 0,
        QuickBarButtonAction.PluginMain or QuickBarButtonAction.PluginConfig =>
            button.PluginInternalName.Length > 0 && plugin.IsPluginLoaded(button.PluginInternalName),
        QuickBarButtonAction.Macro => button.MacroId is { } id && plugin.Configuration.Macros.Exists(m => m.Id == id),
        _ => false,
    };

    public static string Title(QuickBarCustomButton button, Plugin plugin)
    {
        if (button.Label.Trim().Length > 0)
        {
            return button.Label.Trim();
        }

        return button.Action switch
        {
            QuickBarButtonAction.Command => CommandLines(button).FirstOrDefault() ?? Loc.T("QuickBar.CustomUnnamed"),
            QuickBarButtonAction.PluginMain or QuickBarButtonAction.PluginConfig =>
                plugin.LoadedPlugins().FirstOrDefault(p => string.Equals(p.InternalName, button.PluginInternalName, StringComparison.OrdinalIgnoreCase))?.Name
                ?? (button.PluginInternalName.Length > 0 ? button.PluginInternalName : Loc.T("QuickBar.CustomUnnamed")),
            QuickBarButtonAction.Macro => plugin.Configuration.Macros.Find(m => m.Id == button.MacroId)?.Name ?? Loc.T("QuickBar.CustomUnnamed"),
            _ => Loc.T("QuickBar.CustomUnnamed"),
        };
    }

    public static string Detail(QuickBarCustomButton button, Plugin plugin) => button.Action switch
    {
        QuickBarButtonAction.Command => string.Join("  ·  ", CommandLines(button)),
        QuickBarButtonAction.PluginMain => Loc.T("QuickBar.CustomActionPluginMain"),
        QuickBarButtonAction.PluginConfig => Loc.T("QuickBar.CustomActionPluginConfig"),
        QuickBarButtonAction.Macro => Loc.T("QuickBar.CustomActionMacro"),
        _ => string.Empty,
    };

    public static void Run(QuickBarCustomButton button, Plugin plugin)
    {
        switch (button.Action)
        {
            case QuickBarButtonAction.Command:
                var lines = CommandLines(button);
                if (lines.Count == 1)
                {
                    ChatSender.Send(lines[0]);
                }
                else if (lines.Count > 1)
                {
                    var sequence = new MacroSequence { Id = button.Id, Name = Title(button, plugin) };
                    sequence.Commands.AddRange(lines.Select(l => new MacroCommandEntry { Text = l }));
                    plugin.RunMacro(sequence);
                }

                break;
            case QuickBarButtonAction.PluginMain:
            case QuickBarButtonAction.PluginConfig:
                plugin.OpenPluginUi(button.PluginInternalName, button.Action == QuickBarButtonAction.PluginConfig);
                break;
            case QuickBarButtonAction.Macro:
                var macro = plugin.Configuration.Macros.Find(m => m.Id == button.MacroId);
                if (macro == null)
                {
                    break;
                }

                if (plugin.RunningMacroId == macro.Id)
                {
                    plugin.StopMacros();
                }
                else
                {
                    plugin.RunMacro(macro);
                }

                break;
        }
    }
}
