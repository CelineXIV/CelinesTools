using System;
using System.Collections.Generic;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace KitC4T.Services;

internal sealed record BgmCategory(string Id, string Group, FontAwesomeIcon Icon);

internal sealed record BgmZone(uint Territory, string Name, string Category);

internal static class BgmZones
{
    public static readonly string[] Groups = { "world", "housing", "duties", "raids", "other" };

    public static readonly BgmCategory[] All =
    {
        new("town", "world", FontAwesomeIcon.City),
        new("field", "world", FontAwesomeIcon.Mountain),
        new("inn", "world", FontAwesomeIcon.Bed),
        new("story", "world", FontAwesomeIcon.BookOpen),
        new("goldsaucer", "world", FontAwesomeIcon.Dice),
        new("island", "world", FontAwesomeIcon.Umbrella),
        new("gathering", "world", FontAwesomeIcon.Leaf),
        new("fieldops", "world", FontAwesomeIcon.Compass),
        new("housing.ward", "housing", FontAwesomeIcon.Tree),
        new("housing.house", "housing", FontAwesomeIcon.Home),
        new("housing.apartment", "housing", FontAwesomeIcon.Building),
        new("housing.chambers", "housing", FontAwesomeIcon.DoorClosed),
        new("housing.workshop", "housing", FontAwesomeIcon.Tools),
        new("dungeon", "duties", FontAwesomeIcon.Dungeon),
        new("guildhest", "duties", FontAwesomeIcon.Flag),
        new("trial.normal", "duties", FontAwesomeIcon.Fire),
        new("trial.extreme", "duties", FontAwesomeIcon.FireAlt),
        new("questbattle", "duties", FontAwesomeIcon.User),
        new("deepdungeon", "duties", FontAwesomeIcon.LayerGroup),
        new("treasure", "duties", FontAwesomeIcon.Gem),
        new("vc", "duties", FontAwesomeIcon.Route),
        new("carnivale", "duties", FontAwesomeIcon.TheaterMasks),
        new("pvp", "duties", FontAwesomeIcon.FistRaised),
        new("raid.normal", "raids", FontAwesomeIcon.Shield),
        new("raid.savage", "raids", FontAwesomeIcon.ShieldAlt),
        new("raid.alliance", "raids", FontAwesomeIcon.Users),
        new("raid.chaotic", "raids", FontAwesomeIcon.UsersCog),
        new("raid.ultimate", "raids", FontAwesomeIcon.Skull),
        new("other", "other", FontAwesomeIcon.QuestionCircle),
    };

    private static readonly Dictionary<uint, BgmZone> Cache = new();

    public static BgmZone Describe(IDataManager data, uint territory)
    {
        if (Cache.TryGetValue(territory, out var known))
        {
            return known;
        }

        var zone = Build(data, territory);
        Cache[territory] = zone;
        return zone;
    }

    private static BgmZone Build(IDataManager data, uint territory)
    {
        var local = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory);
        var english = data.GetExcelSheet<TerritoryType>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(territory);
        if (local is not { } row || english is not { } en)
        {
            return new BgmZone(territory, "#" + territory, "other");
        }

        var duty = row.ContentFinderCondition.ValueNullable;
        var dutyEnglish = data.GetExcelSheet<ContentFinderCondition>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(row.ContentFinderCondition.RowId);
        var dutyName = duty?.Name.ExtractText() ?? string.Empty;
        var place = row.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty;
        var name = dutyName.Length > 0 ? char.ToUpperInvariant(dutyName[0]) + dutyName[1..] : place.Length > 0 ? place : "#" + territory;
        var category = Classify(row.TerritoryIntendedUse.RowId, en.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty, row.ContentFinderCondition.RowId == 0 ? null : dutyEnglish);
        return new BgmZone(territory, name, category);
    }

    private static string Classify(uint use, string englishPlace, ContentFinderCondition? duty)
    {
        if (duty is { } cfc && cfc.ContentType.RowId != 0)
        {
            var dutyName = cfc.Name.ExtractText();
            switch (cfc.ContentType.RowId)
            {
                case 2:
                    return "dungeon";
                case 3:
                    return "guildhest";
                case 4:
                    return Has(dutyName, "(Extreme)") || Has(dutyName, "(Unreal)") || Has(dutyName, "Minstrel's Ballad") ? "trial.extreme" : "trial.normal";
                case 5:
                    if (Has(dutyName, "(Savage)"))
                    {
                        return "raid.savage";
                    }

                    return cfc.ContentMemberType.RowId == 4 || use == 8 ? "raid.alliance" : "raid.normal";
                case 6:
                    return "pvp";
                case 7:
                    return "questbattle";
                case 9:
                    return "treasure";
                case 16:
                    return "gathering";
                case 19:
                    return "goldsaucer";
                case 21:
                    return "deepdungeon";
                case 26:
                case 29:
                case 38:
                    return "fieldops";
                case 27:
                    return "carnivale";
                case 28:
                    return "raid.ultimate";
                case 30:
                    return "vc";
                case 37:
                    return "raid.chaotic";
            }
        }

        switch (use)
        {
            case 0:
            case 6:
            case 21:
            case 30:
            case 43:
                return "town";
            case 1:
            case 9:
            case 54:
            case 56:
                return "field";
            case 2:
                return "inn";
            case 3:
                return "dungeon";
            case 4:
            case 57:
            case 58:
                return "vc";
            case 7:
            case 10:
                return "trial.normal";
            case 8:
                return "raid.alliance";
            case 16:
            case 17:
                return "raid.normal";
            case 13:
                return "housing.ward";
            case 14:
                if (Has(englishPlace, "Apartment"))
                {
                    return "housing.apartment";
                }

                if (Has(englishPlace, "Private Chambers"))
                {
                    return "housing.chambers";
                }

                if (Has(englishPlace, "Company Workshop"))
                {
                    return "housing.workshop";
                }

                return "housing.house";
            case 5:
            case 12:
            case 15:
            case 22:
            case 29:
            case 32:
            case 34:
            case 40:
                return "story";
            case 18:
            case 28:
            case 37:
            case 39:
                return "pvp";
            case 20:
            case 23:
            case 25:
            case 35:
            case 44:
            case 50:
            case 51:
            case 59:
            case 64:
            case 65:
                return "goldsaucer";
            case 26:
            case 38:
            case 46:
            case 47:
            case 60:
                return "gathering";
            case 31:
                return "deepdungeon";
            case 33:
                return "treasure";
            case 36:
                return "raid.chaotic";
            case 41:
            case 48:
            case 52:
            case 53:
            case 61:
                return "fieldops";
            case 45:
                return "carnivale";
            case 49:
                return "island";
        }

        return "other";
    }

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
}
