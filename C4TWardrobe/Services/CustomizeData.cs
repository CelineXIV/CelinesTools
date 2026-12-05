using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace C4TWardrobe.Services;

internal sealed class CustomizeData
{
    public sealed record Option(int Value, uint Icon, string Label);

    public sealed record Menu(int Customize, int Type, string Name, List<Option> Options, int Min, int Max);

    private readonly IDataManager data;
    private readonly Dictionary<(int Race, int Clan, int Gender), Dictionary<int, Menu>> cache = new();
    private readonly Dictionary<(int Race, int Clan, int Gender, int Face), uint[]> featureCache = new();
    private byte[]? palette;

    public CustomizeData(IDataManager data)
    {
        this.data = data;
    }

    public Menu? Get(int race, int clan, int gender, int customize) => Menus(race, clan, gender).GetValueOrDefault(customize);

    public uint[] FeatureIcons(int race, int clan, int gender, int face)
    {
        if (featureCache.TryGetValue((race, clan, gender, face), out var cached))
        {
            return cached;
        }

        var result = new uint[7];
        try
        {
            var row = Row(race, clan, gender);
            if (row is { } type && face >= 1 && face <= type.FacialFeatureOption.Count)
            {
                var option = type.FacialFeatureOption[face - 1];
                result = new[] { (uint)option.Option1, (uint)option.Option2, (uint)option.Option3, (uint)option.Option4, (uint)option.Option5, (uint)option.Option6, (uint)option.Option7 };
            }
        }
        catch (Exception)
        {
        }

        featureCache[(race, clan, gender, face)] = result;
        return result;
    }

    private CharaMakeType? Row(int race, int clan, int gender)
    {
        foreach (var row in data.GetExcelSheet<CharaMakeType>())
        {
            if (row.Race.RowId == race && row.Tribe.RowId == clan && row.Gender == gender)
            {
                return row;
            }
        }

        return null;
    }

    private Dictionary<int, Menu> Menus(int race, int clan, int gender)
    {
        if (cache.TryGetValue((race, clan, gender), out var cached))
        {
            return cached;
        }

        var result = new Dictionary<int, Menu>();
        try
        {
            if (Row(race, clan, gender) is { } row)
            {
                var customizeSheet = data.GetExcelSheet<CharaMakeCustomize>();
                foreach (var menu in row.CharaMakeStruct)
                {
                    if (menu.SubMenuNum == 0 || result.ContainsKey((int)menu.Customize))
                    {
                        continue;
                    }

                    var name = menu.Menu.ValueNullable?.Text.ExtractText() ?? string.Empty;
                    var count = (int)menu.SubMenuNum;
                    var options = new List<Option>();
                    var customize = (int)menu.Customize;
                    if (customize == 6 && count > 0)
                    {
                        var first = menu.SubMenuParam[0];
                        var start = ((first - 1) / 130 * 130) + 1;
                        var seen = new HashSet<int>();
                        for (var id = start; id < start + 130; id++)
                        {
                            if (customizeSheet.GetRowOrDefault(id) is { } entry && entry.Icon != 0 && entry.FeatureID != 0 && seen.Add(entry.FeatureID))
                            {
                                options.Add(new Option(entry.FeatureID, entry.Icon, "#" + entry.FeatureID));
                            }
                        }

                        options.Sort((a, b) => a.Value.CompareTo(b.Value));
                    }
                    else if (customize == 24)
                    {
                        options.Add(new Option(0, 0, "-"));
                        for (var i = 0; i < count && i < menu.SubMenuParam.Count; i++)
                        {
                            if (customizeSheet.GetRowOrDefault(menu.SubMenuParam[i]) is { } entry && entry.Icon != 0)
                            {
                                options.Add(new Option(entry.FeatureID, entry.Icon, "#" + entry.FeatureID));
                            }
                        }
                    }
                    else if (menu.SubMenuType == 1)
                    {
                        for (var i = 0; i < count && i < menu.SubMenuParam.Count; i++)
                        {
                            options.Add(new Option(i + 1, menu.SubMenuParam[i], "#" + (i + 1)));
                        }
                    }
                    else if (menu.SubMenuType == 0)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            options.Add(new Option(i + 1, 0, "#" + (i + 1)));
                        }
                    }

                    var min = menu.SubMenuType == 5 ? (int)menu.SubMenuParam[2] : 0;
                    var max = menu.SubMenuType == 5 ? (int)menu.SubMenuParam[3] : count;
                    result[customize] = new Menu(customize, menu.SubMenuType, name, options, min, max);
                }
            }
        }
        catch (Exception)
        {
        }

        cache[(race, clan, gender)] = result;
        return result;
    }

    public enum PaletteKind
    {
        Skin,
        Hair,
        Highlights,
        Eyes,
        Feature,
        Lips,
        FacePaint,
    }

    public List<(int Value, uint Color)> Palette(PaletteKind kind, int clan, int gender)
    {
        palette ??= LoadPalette();
        var result = new List<(int, uint)>();
        if (palette.Length == 0)
        {
            return result;
        }

        var groupBase = ((clan * 2) + gender) * 5 + 8;
        var (block, ranges) = kind switch
        {
            PaletteKind.Skin => (groupBase + 3, new[] { (0, 192) }),
            PaletteKind.Hair => (groupBase + 4, new[] { (0, 192) }),
            PaletteKind.Highlights => (1, new[] { (0, 192) }),
            PaletteKind.Eyes => (0, new[] { (0, 192) }),
            PaletteKind.Feature => (3, new[] { (0, 192) }),
            PaletteKind.Lips => (2, new[] { (0, 96), (128, 96) }),
            _ => (4, new[] { (0, 96), (128, 96) }),
        };

        foreach (var (start, length) in ranges)
        {
            for (var i = start; i < start + length; i++)
            {
                var offset = (block * 256 + i) * 4;
                if (offset + 3 >= palette.Length)
                {
                    break;
                }

                var color = (uint)(palette[offset] | (palette[offset + 1] << 8) | (palette[offset + 2] << 16) | (0xFFu << 24));
                result.Add((i, color));
            }
        }

        return result;
    }

    private byte[] LoadPalette()
    {
        try
        {
            return data.GetFile("chara/xls/charamake/human.cmp")?.Data ?? Array.Empty<byte>();
        }
        catch (Exception)
        {
            return Array.Empty<byte>();
        }
    }
}
