using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KitC4T.Services.ShoppingList;

internal static class ShoppingListParser
{
    private static readonly Regex MakePlaceItemLineRegex = new(@"^(.+):\s*(\d+)\s*$", RegexOptions.Compiled);
    private static readonly Regex TeamcraftItemLineRegex = new(@"^(\d+)\s*x\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex TeamcraftImportLinkRegex = new(@"ffxivteamcraft\.com/import/([A-Za-z0-9+/=_%-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static List<ShoppingListEntry> Parse(string text)
    {
        var link = TeamcraftImportLinkRegex.Match(text);
        if (link.Success)
        {
            return ParseTeamcraftImportLink(link.Groups[1].Value);
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');

        var makePlaceMatches = 0;
        var teamcraftMatches = 0;
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (TeamcraftItemLineRegex.IsMatch(line))
            {
                teamcraftMatches++;
            }
            else if (MakePlaceItemLineRegex.IsMatch(line))
            {
                makePlaceMatches++;
            }
        }

        return teamcraftMatches > makePlaceMatches ? ParseTeamcraft(lines) : ParseMakePlace(lines);
    }

    private static List<ShoppingListEntry> ParseTeamcraftImportLink(string payload)
    {
        string decoded;
        try
        {
            var base64 = Uri.UnescapeDataString(payload).TrimEnd('=').Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return new List<ShoppingListEntry>();
        }

        var quantities = new Dictionary<uint, int>();
        foreach (var part in decoded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = part.Split(',');
            if (fields.Length < 3 || !uint.TryParse(fields[0], out var itemId) || itemId == 0 || !int.TryParse(fields[^1], out var quantity) || quantity <= 0)
            {
                continue;
            }

            quantities[itemId] = quantities.GetValueOrDefault(itemId) + quantity;
        }

        return quantities
            .Select(kv => new ShoppingListEntry { Category = "Teamcraft", Name = "#" + kv.Key, ItemId = kv.Key, Quantity = kv.Value })
            .ToList();
    }

    private static List<ShoppingListEntry> ParseMakePlace(string[] lines)
    {
        var quantities = new Dictionary<(string Category, string Name), int>();
        string? pendingHeaderCandidate = null;
        string? currentCategory = null;
        var skipCategory = false;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Length >= 3 && line.All(c => c == '='))
            {
                currentCategory = pendingHeaderCandidate ?? currentCategory;
                skipCategory = currentCategory != null && currentCategory.Contains("with dye", StringComparison.OrdinalIgnoreCase);
                pendingHeaderCandidate = null;
                continue;
            }

            var match = MakePlaceItemLineRegex.Match(line);
            if (!match.Success)
            {
                pendingHeaderCandidate = line;
                continue;
            }

            pendingHeaderCandidate = null;
            if (skipCategory || currentCategory == null)
            {
                continue;
            }

            var name = match.Groups[1].Value.Trim();
            var quantity = int.Parse(match.Groups[2].Value);
            var key = (currentCategory, name);
            quantities[key] = quantities.GetValueOrDefault(key) + quantity;
        }

        return quantities
            .Select(kv => new ShoppingListEntry { Category = kv.Key.Category, Name = kv.Key.Name, Quantity = kv.Value })
            .ToList();
    }

    private static List<ShoppingListEntry> ParseTeamcraft(string[] lines)
    {
        var quantities = new Dictionary<(string Category, string Name), int>();
        var currentCategory = "Teamcraft";

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var match = TeamcraftItemLineRegex.Match(line);
            if (!match.Success)
            {
                var header = line.TrimEnd(':', ' ').Trim();
                currentCategory = header.Length > 0 ? header : "Teamcraft";
                continue;
            }

            var quantity = int.Parse(match.Groups[1].Value);
            var name = match.Groups[2].Value.Trim();
            var key = (currentCategory, name);
            quantities[key] = quantities.GetValueOrDefault(key) + quantity;
        }

        return quantities
            .Select(kv => new ShoppingListEntry { Category = kv.Key.Category, Name = kv.Key.Name, Quantity = kv.Value })
            .ToList();
    }
}
