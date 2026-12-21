using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace C4TChat.Windows;

internal static class WindowLock
{
    public const string Secondary = "secondary";
    public const string Social = "social";
    public const string Bookmarks = "bookmarks";
    public const string Search = "search";
    public const string Settings = "settings";
    public const string Preview = "preview";

    private static readonly Dictionary<string, (Window Window, TitleBarButton Button)> Attached = new();

    public static bool IsLocked(Configuration config, string key) => config.LockedWindows.Contains(key);

    public static void SetLocked(Plugin plugin, string key, bool locked)
    {
        var config = plugin.Configuration;
        if (locked)
        {
            config.LockedWindows.Add(key);
        }
        else
        {
            config.LockedWindows.Remove(key);
        }

        plugin.SaveConfiguration();
        if (Attached.TryGetValue(key, out var entry))
        {
            Refresh(entry.Window, entry.Button, config, key);
        }
    }

    public static void Attach(Window window, Plugin plugin, string key)
    {
        var button = new TitleBarButton
        {
            Icon = FontAwesomeIcon.Thumbtack,
            IconOffset = new Vector2(2.5f, 1f),
            Priority = 10,
            Click = _ => SetLocked(plugin, key, !IsLocked(plugin.Configuration, key)),
            ShowTooltip = () => ImGui.SetTooltip(IsLocked(plugin.Configuration, key) ? Loc.T("Window.Unlock") : Loc.T("Window.Lock")),
        };
        window.TitleBarButtons.Add(button);
        Attached[key] = (window, button);
        Refresh(window, button, plugin.Configuration, key);
    }

    public static void Apply(Window window, Configuration config, string key)
    {
        window.Flags = IsLocked(config, key) ? window.Flags | ImGuiWindowFlags.NoMove : window.Flags & ~ImGuiWindowFlags.NoMove;
    }

    public static bool DrawCheckbox(Plugin plugin, string key, string id)
    {
        var locked = IsLocked(plugin.Configuration, key);
        if (!ImGui.Checkbox(Loc.T("Window.LockCheckbox") + "##windowLock" + id, ref locked))
        {
            return false;
        }

        SetLocked(plugin, key, locked);
        return true;
    }

    private static void Refresh(Window window, TitleBarButton button, Configuration config, string key)
    {
        Apply(window, config, key);
        button.IconColor = IsLocked(config, key) ? C4tTheme.ActiveMarkerColor(config) with { W = 1f } : null;
    }
}
