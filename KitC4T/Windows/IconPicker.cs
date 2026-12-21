using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace KitC4T.Windows;

internal static class IconPicker
{
    private const int PerRow = 10;
    private const int VisibleRows = 8;

    private static readonly string[] FavoriteNames =
    {
        "Star", "Heart", "Crown", "Gem", "Bolt", "Fire", "Moon", "Sun", "Magic", "HatWizard",
        "Home", "Building", "Store", "Globe", "Map", "MapMarkerAlt", "Flag", "Compass", "Plane", "Ship",
        "Users", "UserFriends", "User", "Comments", "Comment", "Envelope", "Bullhorn", "Bell", "Phone", "Heartbeat",
        "Music", "Headphones", "Microphone", "Guitar", "Camera", "Video", "Film", "Image", "Palette", "PaintBrush",
        "Tshirt", "Glasses", "Gift", "ShoppingCart", "ShoppingBag", "Coins", "PiggyBank", "Tag", "Tags", "Receipt",
        "TheaterMasks", "BookOpen", "Book", "Scroll", "Feather", "PenFancy", "Dice", "DiceD20", "Gamepad", "Trophy",
        "Dragon", "Ghost", "Skull", "Paw", "Cat", "Dog", "Horse", "Crow", "Fish", "Spider",
        "Leaf", "Seedling", "Tree", "WandMagicSparkles", "Snowflake", "Cloud", "Water", "Mountain", "Umbrella", "Rainbow",
        "ShieldAlt", "Khanda", "Hammer", "Wrench", "Toolbox", "Flask", "MortarPestle", "Utensils", "Coffee", "WineGlass",
        "Cog", "Cogs", "SlidersH", "Terminal", "Code", "Keyboard", "Desktop", "Search", "Clock", "Stopwatch",
        "Play", "Pause", "Stop", "Redo", "Sync", "PowerOff", "Lock", "Unlock", "Eye", "EyeSlash",
        "Crosshairs", "Bullseye", "Rocket", "Running", "Walking", "Bed", "Chair", "Couch", "Bath", "DoorOpen",
        "List", "ClipboardList", "Tasks", "CheckSquare", "Calendar", "Bookmark", "Thumbtack", "Link", "PuzzlePiece",
    };

    private static readonly Dictionary<string, string[]> GermanTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["haus"] = new[] { "home", "house" },
        ["stern"] = new[] { "star" },
        ["herz"] = new[] { "heart" },
        ["krone"] = new[] { "crown" },
        ["kamera"] = new[] { "camera" },
        ["musik"] = new[] { "music" },
        ["einstellung"] = new[] { "cog", "settings", "sliders" },
        ["zahnrad"] = new[] { "cog" },
        ["werkzeug"] = new[] { "tool", "wrench", "hammer" },
        ["geld"] = new[] { "coin", "money" },
        ["gil"] = new[] { "coin", "money" },
        ["katze"] = new[] { "cat" },
        ["hund"] = new[] { "dog" },
        ["pferd"] = new[] { "horse" },
        ["vogel"] = new[] { "bird", "crow", "dove" },
        ["fisch"] = new[] { "fish" },
        ["buch"] = new[] { "book" },
        ["karte"] = new[] { "map" },
        ["nachricht"] = new[] { "comment", "message" },
        ["brief"] = new[] { "envelope", "mail" },
        ["glocke"] = new[] { "bell" },
        ["schild"] = new[] { "shield" },
        ["schwert"] = new[] { "sword", "khanda" },
        ["kleid"] = new[] { "shirt", "tshirt" },
        ["kleidung"] = new[] { "shirt", "tshirt" },
        ["einkauf"] = new[] { "shopping", "cart", "bag" },
        ["würfel"] = new[] { "dice" },
        ["spiel"] = new[] { "gamepad", "game", "dice" },
        ["pokal"] = new[] { "trophy" },
        ["drache"] = new[] { "dragon" },
        ["geist"] = new[] { "ghost" },
        ["mond"] = new[] { "moon" },
        ["sonne"] = new[] { "sun" },
        ["blatt"] = new[] { "leaf" },
        ["baum"] = new[] { "tree" },
        ["feuer"] = new[] { "fire", "flame" },
        ["blitz"] = new[] { "bolt" },
        ["wasser"] = new[] { "water", "tint" },
        ["schnee"] = new[] { "snowflake" },
        ["uhr"] = new[] { "clock", "stopwatch" },
        ["zeit"] = new[] { "clock" },
        ["kalender"] = new[] { "calendar" },
        ["liste"] = new[] { "list" },
        ["suche"] = new[] { "search" },
        ["schloss"] = new[] { "lock" },
        ["auge"] = new[] { "eye" },
        ["bild"] = new[] { "image", "picture" },
        ["farbe"] = new[] { "palette", "paint" },
        ["pinsel"] = new[] { "brush" },
        ["stuhl"] = new[] { "chair" },
        ["bett"] = new[] { "bed" },
        ["tür"] = new[] { "door" },
        ["essen"] = new[] { "utensils", "food" },
        ["kaffee"] = new[] { "coffee" },
        ["wein"] = new[] { "wine" },
        ["geschenk"] = new[] { "gift" },
        ["freund"] = new[] { "user", "friends" },
        ["gruppe"] = new[] { "users", "group" },
        ["spieler"] = new[] { "user" },
        ["welt"] = new[] { "globe" },
        ["flagge"] = new[] { "flag" },
        ["ziel"] = new[] { "crosshairs", "bullseye" },
        ["rakete"] = new[] { "rocket" },
        ["telefon"] = new[] { "phone" },
        ["handy"] = new[] { "mobile", "phone" },
        ["mikrofon"] = new[] { "microphone" },
        ["kopfhörer"] = new[] { "headphones" },
        ["maske"] = new[] { "mask", "theater" },
        ["zauber"] = new[] { "magic", "wizard", "wand" },
        ["trank"] = new[] { "flask" },
        ["schädel"] = new[] { "skull" },
        ["start"] = new[] { "play" },
        ["stopp"] = new[] { "stop" },
    };

    private sealed record Entry(FontAwesomeIcon Icon, string Name, string Haystack, string[] Categories);

    private static List<Entry>? all;
    private static List<Entry>? favorites;
    private static string[] categories = Array.Empty<string>();
    private static string search = string.Empty;
    private static int category;
    private static string cacheKey = "\0";
    private static List<Entry> filtered = new();

    private static void EnsureLoaded()
    {
        if (all != null)
        {
            return;
        }

        IEnumerable<FontAwesomeIcon> icons;
        try
        {
            icons = FontAwesomeHelpers.GetIcons();
        }
        catch
        {
            icons = Enum.GetValues<FontAwesomeIcon>();
        }

        all = new List<Entry>();
        var seen = new HashSet<FontAwesomeIcon>();
        foreach (var icon in icons)
        {
            if ((int)icon == 0 || !seen.Add(icon))
            {
                continue;
            }

            string[] terms;
            string[] cats;
            try
            {
                terms = icon.GetSearchTerms().ToArray();
                cats = icon.GetCategories().ToArray();
            }
            catch
            {
                terms = Array.Empty<string>();
                cats = Array.Empty<string>();
            }

            var name = icon.ToString();
            all.Add(new Entry(icon, name, (name + " " + string.Join(' ', terms)).ToLowerInvariant(), cats));
        }

        all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        var byName = all.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        favorites = new List<Entry>();
        var favSeen = new HashSet<FontAwesomeIcon>();
        foreach (var fav in FavoriteNames)
        {
            if (byName.TryGetValue(fav, out var entry) && favSeen.Add(entry.Icon))
            {
                favorites.Add(entry);
            }
        }

        try
        {
            categories = FontAwesomeHelpers.GetCategories().Where(c => !string.IsNullOrWhiteSpace(c)).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch
        {
            categories = all.SelectMany(e => e.Categories).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    private static List<Entry> Filtered()
    {
        var key = category + "\u0001" + search;
        if (key == cacheKey)
        {
            return filtered;
        }

        cacheKey = key;
        IEnumerable<Entry> source = category switch
        {
            0 when search.Trim().Length == 0 => favorites!,
            0 or 1 => all!,
            _ => all!.Where(e => e.Categories.Contains(categories[category - 2], StringComparer.OrdinalIgnoreCase)),
        };

        var words = search.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0)
        {
            var groups = words.Select(Expand).ToList();
            source = source.Where(e => groups.All(g => g.Any(w => e.Haystack.Contains(w, StringComparison.Ordinal))));
        }

        filtered = source.ToList();
        return filtered;
    }

    private static string[] Expand(string word)
    {
        var list = new List<string> { word };
        foreach (var (german, english) in GermanTerms)
        {
            if (german.StartsWith(word, StringComparison.OrdinalIgnoreCase) || word.StartsWith(german, StringComparison.OrdinalIgnoreCase))
            {
                list.AddRange(english);
            }
        }

        return list.ToArray();
    }

    private static string CategoryLabel(int index) => index switch
    {
        0 => Loc.T("IconPicker.Favorites"),
        1 => Loc.T("IconPicker.All"),
        _ => categories[index - 2],
    };

    public static bool DrawButton(string id, ref FontAwesomeIcon icon, Vector4? color = null)
    {
        var popupId = "##iconPicker" + id;
        var side = ImGui.GetFrameHeight() * 1.6f;
        bool pressed;
        using (ImRaii.PushColor(ImGuiCol.Text, color ?? UiKit.Accent))
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            pressed = ImGui.Button(icon.ToIconString() + "##iconBtn" + id, new Vector2(side));
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("IconPicker.Choose"));
        }

        if (pressed)
        {
            ImGui.OpenPopup(popupId);
        }

        using var popup = ImRaii.Popup(popupId);
        if (!popup.Success)
        {
            return false;
        }

        return DrawGrid(ref icon, color);
    }

    private static bool DrawGrid(ref FontAwesomeIcon icon, Vector4? color)
    {
        EnsureLoaded();
        var style = ImGui.GetStyle();
        var cell = ImGui.GetFrameHeight() * 1.3f;
        var gridWidth = PerRow * cell + (PerRow - 1) * style.ItemSpacing.X + style.ScrollbarSize;

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(gridWidth * 0.6f);
        ImGui.InputTextWithHint("##iconSearch", Loc.T("IconPicker.Search"), ref search, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(gridWidth * 0.4f - style.ItemSpacing.X);
        using (var combo = ImRaii.Combo("##iconCategory", CategoryLabel(category)))
        {
            if (combo)
            {
                for (var i = 0; i < categories.Length + 2; i++)
                {
                    if (i == 2)
                    {
                        ImGui.Separator();
                    }

                    if (ImGui.Selectable(CategoryLabel(i), i == category))
                    {
                        category = i;
                    }
                }
            }
        }

        var list = Filtered();
        var rows = (list.Count + PerRow - 1) / PerRow;
        var rowHeight = cell + style.ItemSpacing.Y;
        var height = VisibleRows * rowHeight;
        var changed = false;

        using (var child = ImRaii.Child("##iconGrid", new Vector2(gridWidth, height), false))
        {
            if (child)
            {
                if (list.Count == 0)
                {
                    ImGui.TextDisabled(Loc.T("IconPicker.None"));
                }

                var first = Math.Max(0, (int)(ImGui.GetScrollY() / rowHeight));
                var last = Math.Min(rows, first + VisibleRows + 2);
                ImGui.SetCursorPosY(first * rowHeight);
                var selectedColor = UiKit.Accent with { W = 0.55f };
                for (var r = first; r < last; r++)
                {
                    for (var c = 0; c < PerRow; c++)
                    {
                        var i = r * PerRow + c;
                        if (i >= list.Count)
                        {
                            break;
                        }

                        if (c > 0)
                        {
                            ImGui.SameLine();
                        }

                        var entry = list[i];
                        bool pressed;
                        using (ImRaii.PushColor(ImGuiCol.Button, selectedColor, entry.Icon == icon))
                        using (ImRaii.PushColor(ImGuiCol.Text, color ?? style.Colors[(int)ImGuiCol.Text], color != null))
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        {
                            pressed = ImGui.Button(entry.Icon.ToIconString() + "##ic" + i, new Vector2(cell));
                        }

                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip(entry.Name);
                        }

                        if (pressed)
                        {
                            icon = entry.Icon;
                            changed = true;
                        }
                    }
                }

                if (rows > 0)
                {
                    ImGui.SetCursorPosY(rows * rowHeight - style.ItemSpacing.Y - 1f);
                    ImGui.Dummy(new Vector2(1f, 1f));
                }
            }
        }

        ImGui.TextDisabled(Loc.T("IconPicker.Count", list.Count));
        if (changed)
        {
            ImGui.CloseCurrentPopup();
        }

        return changed;
    }
}
