using System;
using System.Collections.Generic;
using Dalamud.Interface;

namespace KitC4T.Windows;

internal static class QuickShortcuts
{
    public sealed record Shortcut(string Key, FontAwesomeIcon Icon, string Command, Action<Plugin> Run, Func<Plugin, bool>? Available = null);

    public static bool IsAvailable(Shortcut shortcut, Plugin plugin) => shortcut.Available?.Invoke(plugin) ?? true;

    public static readonly IReadOnlyList<Shortcut> All = new List<Shortcut>
    {
        new("KitC4T", FontAwesomeIcon.Toolbox, "/kitc4t", p => p.ToggleMainUi()),
        new("HousingTracker", FontAwesomeIcon.Building, string.Empty, p => p.OpenMainPage(ToolkitPage.HousingTracker)),
        new("ShoppingList", FontAwesomeIcon.ShoppingCart, string.Empty, p => p.OpenMainPage(ToolkitPage.ShoppingList)),
        new("Freecam", FontAwesomeIcon.Video, "/freecam", p => p.Camera.ToggleFreecam()),
        new("TargetRadar", FontAwesomeIcon.Crosshairs, string.Empty, p => p.OpenMainPage(ToolkitPage.TargetRadar)),
        new("NowPlaying", FontAwesomeIcon.Headphones, string.Empty, p => p.SetNowPlayingEnabled(!p.Configuration.NowPlayingEnabled)),
        new("C4TWardrobe", FontAwesomeIcon.Tshirt, "/c4twardrobe", p => p.RunCommand("/c4twardrobe"), p => p.IsPluginLoaded("C4TWardrobe")),
    };

    public static string Label(Shortcut shortcut) => Loc.T("Shortcut." + shortcut.Key);
}
