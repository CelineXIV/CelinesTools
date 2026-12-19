using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Interface;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed record ModSuggestion(string Directory, string Name, bool Match, int Priority);

internal sealed record DetectedArea(int Category, int? Number, List<WardrobeMod> Mods, LookPart? Saved);

internal sealed record LookCategory(int Id, string Key, FontAwesomeIcon Icon, string[] Customize, string[] Params, string[] ModWords, int IconMenu, string? IconKey, CustomizeData.PaletteKind? Swatch, string? SwatchKey);

internal sealed class LookParts
{
    public const int BodyCategory = 9;

    public const int SkeletonCategory = 10;

    public static readonly LookCategory[] Categories =
    {
        new(BodyCategory, "Body", FontAwesomeIcon.Child, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), -1, null, null, null),
        new(SkeletonCategory, "Skeleton", FontAwesomeIcon.Bone, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), -1, null, null, null),
        new(0, "Hair", FontAwesomeIcon.Cut, new[] { "Hairstyle" }, Array.Empty<string>(), new[] { "hair" }, 6, "Hairstyle", null, null),
        new(1, "Makeup", FontAwesomeIcon.PaintBrush, new[] { "Lipstick", "LipColor", "FacePaint", "FacePaintColor", "FacePaintReversed" }, new[] { "LipDiffuse", "DecalColor", "FacePaintUvMultiplier", "FacePaintUvOffset" }, new[] { "decal", "paint", "makeup", "make-up", "lip" }, 24, "FacePaint", CustomizeData.PaletteKind.Lips, "LipColor"),
        new(2, "Eyes", FontAwesomeIcon.Eye, new[] { "EyeColorLeft", "EyeColorRight", "SmallIris", "EyeShape", "Eyebrows" }, new[] { "LeftEye", "RightEye", "LeftLimbalIntensity", "RightLimbalIntensity" }, new[] { "eye", "iris", "catchlight", "brow" }, -1, null, CustomizeData.PaletteKind.Eyes, "EyeColorRight"),
        new(3, "Face", FontAwesomeIcon.Smile, new[] { "Face", "Nose", "Jaw", "Mouth" }, Array.Empty<string>(), new[] { "face" }, 5, "Face", null, null),
        new(4, "Ears", FontAwesomeIcon.AssistiveListeningSystems, new[] { "TailShape" }, Array.Empty<string>(), new[] { "ear" }, 22, "TailShape", null, null),
        new(5, "Tail", FontAwesomeIcon.Feather, new[] { "TailShape" }, Array.Empty<string>(), new[] { "tail" }, 22, "TailShape", null, null),
        new(6, "Skin", FontAwesomeIcon.Palette, new[] { "SkinColor", "FacialFeature1", "FacialFeature2", "FacialFeature3", "FacialFeature4", "FacialFeature5", "FacialFeature6", "FacialFeature7", "LegacyTattoo", "TattooColor" }, new[] { "SkinDiffuse", "MuscleTone", "FeatureColor" }, new[] { "skin", "tattoo", "scale", "scar", "freckle", "mole" }, -1, null, CustomizeData.PaletteKind.Skin, "SkinColor"),
        new(7, "Nails", FontAwesomeIcon.HandSparkles, Array.Empty<string>(), Array.Empty<string>(), new[] { "nail" }, -1, null, null, null),
        new(8, "Other", FontAwesomeIcon.Magic, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), -1, null, null, null),
    };

    private static readonly Dictionary<string, string[]> OverridingParams = new()
    {
        ["SkinColor"] = new[] { "SkinDiffuse" },
        ["HairColor"] = new[] { "HairDiffuse" },
        ["HighlightsColor"] = new[] { "HairHighlight" },
        ["Highlights"] = new[] { "HairHighlight" },
        ["EyeColorLeft"] = new[] { "LeftEye" },
        ["EyeColorRight"] = new[] { "RightEye" },
        ["TattooColor"] = new[] { "FeatureColor" },
        ["LipColor"] = new[] { "LipDiffuse" },
        ["Lipstick"] = new[] { "LipDiffuse" },
        ["FacePaintColor"] = new[] { "DecalColor" },
    };

    private readonly Plugin plugin;

    public LookParts(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public static LookCategory Category(int id) => Categories.FirstOrDefault(c => c.Id == id) ?? Categories[^1];

    public static string CategoryName(int id) => Loc.T("LookPart.Cat." + Category(id).Key);

    public static bool AppliesTo(LookCategory category, string key, int race) => key != "TailShape"
        || (category.Key == "Ears" ? race == 8 : category.Key == "Tail" && race is 4 or 6 or 7);

    public static int Value(JObject state, string key) => state["Customize"]?[key] is JObject entry ? entry["Value"]?.Value<int>() ?? 0 : 0;

    public LookPart? Capture(int categoryId, string name)
    {
        if (plugin.Wardrobe.CurrentState() is not { } state)
        {
            return null;
        }

        var category = Category(categoryId);
        var race = Value(state, "Race");
        var part = new LookPart
        {
            Name = name,
            Category = categoryId,
            Race = race,
            Clan = Value(state, "Clan"),
            Gender = Value(state, "Gender"),
        };
        Fill(part, state);
        return part;
    }

    public void Fill(LookPart part, JObject state)
    {
        var category = Category(part.Category);
        part.Customize.Clear();
        part.Parameters.Clear();
        foreach (var key in category.Customize.Where(k => AppliesTo(category, k, part.Race)))
        {
            if (state["Customize"]?[key] is JObject entry && entry["Value"] != null)
            {
                part.Customize[key] = entry["Value"]!.Value<int>();
            }
        }

        foreach (var key in category.Params)
        {
            if (state["Parameters"]?[key] is JObject entry && (bool?)entry["Apply"] != false)
            {
                var values = new Dictionary<string, float>();
                foreach (var property in entry.Properties())
                {
                    if (property.Name != "Apply" && property.Value.Type is JTokenType.Float or JTokenType.Integer)
                    {
                        values[property.Name] = property.Value.Value<float>();
                    }
                }

                if (values.Count > 0)
                {
                    part.Parameters[key] = values;
                }
            }
        }
    }

    public static void Overlay(JObject state, LookPart part)
    {
        if (state["Customize"] is not JObject customize)
        {
            customize = new JObject();
            state["Customize"] = customize;
        }

        if (state["Parameters"] is not JObject parameters)
        {
            parameters = new JObject();
            state["Parameters"] = parameters;
        }
        var category = Category(part.Category);
        foreach (var (key, value) in part.Customize)
        {
            if (!category.Customize.Contains(key))
            {
                continue;
            }

            if (customize[key] is not JObject entry)
            {
                entry = new JObject();
                customize[key] = entry;
            }

            entry["Value"] = value;
            entry["Apply"] = true;
            if (OverridingParams.TryGetValue(key, out var overriding))
            {
                foreach (var param in overriding.Where(p => !part.Parameters.ContainsKey(p)))
                {
                    if (parameters[param] is JObject existing)
                    {
                        existing["Apply"] = false;
                    }
                }
            }
        }

        foreach (var param in category.Params)
        {
            if (part.Parameters.TryGetValue(param, out var values))
            {
                var entry = new JObject();
                foreach (var (name, number) in values)
                {
                    entry[name] = number;
                }

                entry["Apply"] = true;
                parameters[param] = entry;
            }
            else if (parameters[param] is JObject existing && part.Customize.Keys.Any(category.Customize.Contains))
            {
                existing["Apply"] = false;
            }
        }
    }

    public static JObject WithoutEquipment(JObject state)
    {
        var preview = (JObject)state.DeepClone();
        preview.Remove("Links");
        preview.Remove("Mods");
        foreach (var section in new[] { "Equipment", "Bonus" })
        {
            if (preview[section] is JObject group)
            {
                foreach (var property in group.Properties())
                {
                    if (property.Value is JObject slot)
                    {
                        slot["Apply"] = false;
                        slot["ApplyStain"] = false;
                    }
                }
            }
        }

        return preview;
    }

    public void SetLook(JObject state)
    {
        var original = (JObject)state.DeepClone();
        var expected = Expected(original);
        ApplyLookNow(original, expected);
        plugin.Framework.RunOnTick(() =>
        {
            if (!Matches(expected))
            {
                ApplyLookNow(original, expected);
            }
        }, TimeSpan.FromMilliseconds(450));
    }

    private static Dictionary<string, int> Expected(JObject state)
    {
        var result = new Dictionary<string, int>();
        if (state["Customize"] is JObject wanted)
        {
            foreach (var property in wanted.Properties())
            {
                if (property.Value is JObject entry && (bool?)entry["Apply"] == true && entry["Value"] is { Type: JTokenType.Integer } value)
                {
                    result[property.Name] = value.Value<int>();
                }
            }
        }

        return result;
    }

    private bool Matches(Dictionary<string, int> expected)
    {
        if (plugin.Wardrobe.CurrentState()?["Customize"] is not JObject now)
        {
            return true;
        }

        return expected.All(e => now[e.Key]?["Value"]?.Value<int>() == e.Value);
    }

    private void ApplyLookNow(JObject original, Dictionary<string, int> expected)
    {
        var wardrobe = plugin.Wardrobe;
        wardrobe.ApplyLookState((JObject)original.DeepClone());
        if (Matches(expected))
        {
            return;
        }

        if (plugin.ObjectTable.LocalPlayer is not { } me)
        {
            return;
        }

        var (temp, _) = plugin.Designs.CreateBase("C4T Wardrobe Preview", (JObject)original.DeepClone(), Array.Empty<WardrobeMod>(), null, true);
        if (temp is not { } id)
        {
            return;
        }

        plugin.GlamourerIpc.Apply(id, me, Glamourer.Api.Enums.ApplyFlag.Customization);
        plugin.Designs.Delete(id);
    }

    private readonly Dictionary<string, int?> modNumberCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool HasModelNumber(int categoryId) => Category(categoryId).Key is "Hair" or "Tail" or "Ears" or "Face";

    public int? CachedModNumber(int categoryId, string directory, string name)
    {
        var key = categoryId + "|" + directory;
        if (!modNumberCache.TryGetValue(key, out var number))
        {
            number = ModNumber(categoryId, directory, name);
            modNumberCache[key] = number;
        }

        return number;
    }

    public bool FixModelNumber(LookPart part)
    {
        var category = Category(part.Category);
        if (!HasModelNumber(part.Category) || category.IconKey is not { } key || part.Mods.Count != 1 || !plugin.Wardrobe.PenumbraAvailable)
        {
            return false;
        }

        if (!part.Customize.TryGetValue(key, out var saved))
        {
            return false;
        }

        var mod = part.Mods[0];
        if (CachedModNumber(part.Category, mod.Directory, mod.Name) is not { } actual || actual == saved)
        {
            return false;
        }

        part.Customize[key] = actual;
        plugin.SaveConfiguration();
        return true;
    }

    public string? Wear(LookPart part)
    {
        var wardrobe = plugin.Wardrobe;
        FixModelNumber(part);
        JObject? look = null;
        if (part.Customize.Count > 0 || part.Parameters.Count > 0)
        {
            if (wardrobe.CurrentState() is not { } state)
            {
                return Loc.T("Pieces.NeedGlamourer");
            }

            if (!originals.ContainsKey(part.Category))
            {
                originals[part.Category] = ((state["Customize"] as JObject)?.DeepClone() as JObject ?? new JObject(), (state["Parameters"] as JObject)?.DeepClone() as JObject ?? new JObject());
            }

            look = WithoutEquipment(state);
            Overlay(look, part);
        }

        var error = WearMods(part);
        if (look != null)
        {
            SetLook(look);
        }

        return error;
    }

    private readonly Dictionary<int, (JObject Customize, JObject Parameters)> originals = new();

    public static bool CanTakeOff(LookPart part) => part.Category != BodyCategory;

    public string? TakeOff(LookPart part)
    {
        if (!CanTakeOff(part))
        {
            return null;
        }

        var wardrobe = plugin.Wardrobe;
        if (wardrobe.PenumbraAvailable)
        {
            var slot = (byte)(WardrobeService.LookSlotBase + part.Category);
            wardrobe.ClearSlotMods(slot, false);
            var enabled = wardrobe.EnabledMods();
            var still = part.Mods.Where(m => enabled.Contains(m.Directory)).ToList();
            if (still.Count > 0)
            {
                wardrobe.ApplySlotMods(slot, Array.Empty<WardrobeMod>(), still, false);
            }
        }

        if (originals.Remove(part.Category, out var original) && wardrobe.CurrentState() is { } state)
        {
            var look = WithoutEquipment(state);
            var category = Category(part.Category);
            if (look["Customize"] is not JObject customize)
            {
                customize = new JObject();
                look["Customize"] = customize;
            }

            if (look["Parameters"] is not JObject parameters)
            {
                parameters = new JObject();
                look["Parameters"] = parameters;
            }

            foreach (var key in category.Customize)
            {
                if (original.Customize[key] is JObject entry)
                {
                    customize[key] = entry.DeepClone();
                }
            }

            var paramKeys = category.Params.Concat(category.Customize.SelectMany(k => OverridingParams.TryGetValue(k, out var p) ? p : Array.Empty<string>())).Distinct();
            foreach (var key in paramKeys)
            {
                if (original.Parameters[key] is JObject entry)
                {
                    parameters[key] = entry.DeepClone();
                }
            }

            SetLook(look);
        }

        if (plugin.Profiles.ActiveBody is { } body && wardrobe.PenumbraAvailable)
        {
            wardrobe.ApplyBody(body.Mods, plugin.Profiles.OtherBodyMods(body));
        }
        else
        {
            wardrobe.RedrawPlayer();
        }

        return null;
    }

    private string? WearMods(LookPart part)
    {
        var wardrobe = plugin.Wardrobe;
        if (!wardrobe.PenumbraAvailable)
        {
            return part.Mods.Count > 0 ? Loc.T("Pieces.NeedPenumbra") : null;
        }

        if (part.Category == BodyCategory)
        {
            return wardrobe.ApplyBody(part.Mods, plugin.Profiles.OtherBodyMods(part));
        }

        var slot = (byte)(WardrobeService.LookSlotBase + part.Category);
        wardrobe.ClearSlotMods(slot, false);
        var rivals = Rivals(part);
        var error = wardrobe.ApplySlotMods(slot, part.Mods, rivals, false);
        if (plugin.Profiles.ActiveBody is { } body)
        {
            wardrobe.ApplyBody(body.Mods, plugin.Profiles.OtherBodyMods(body));
        }
        else
        {
            wardrobe.RedrawPlayer();
        }

        return error;
    }

    public List<WardrobeMod> Rivals(LookPart part)
    {
        if (part.Category == SkeletonCategory && part.Mods.Count > 0 && plugin.Wardrobe.PenumbraAvailable)
        {
            var wardrobe = plugin.Wardrobe;
            var own = new HashSet<string>(part.Mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
            own.UnionWith(plugin.Configuration.BodyParts.SelectMany(b => b.Mods).Select(m => m.Directory));
            var modNames = wardrobe.GetModList();
            return wardrobe.EnabledMods().Where(d => !own.Contains(d) && wardrobe.IsPureSkeleton(d, modNames.GetValueOrDefault(d, d)))
                .Select(d => new WardrobeMod { Directory = d, Name = modNames.GetValueOrDefault(d, d) }).ToList();
        }

        var words = Category(part.Category).ModWords;
        if (part.Category == BodyCategory || part.Mods.Count == 0 || words.Length == 0)
        {
            return new List<WardrobeMod>();
        }

        var keep = plugin.Configuration.BodyParts.SelectMany(b => b.Mods).Select(m => m.Directory).ToList();
        var rivals = plugin.Wardrobe.CustomizationRivals(part.Mods, words, keep);
        if (Category(part.Category).Key == "Makeup")
        {
            var own = new HashSet<string>(part.Mods.Select(m => m.Directory).Concat(keep), StringComparer.OrdinalIgnoreCase);
            own.UnionWith(plugin.Configuration.LookParts.Where(p => p.Category != part.Category).SelectMany(p => p.Mods).Select(m => m.Directory));
            var names = plugin.Wardrobe.GetModList();
            foreach (var owner in MakeupOwners().Where(o => !own.Contains(o) && rivals.All(r => !string.Equals(r.Directory, o, StringComparison.OrdinalIgnoreCase))))
            {
                rivals.Add(new WardrobeMod { Directory = owner, Name = names.GetValueOrDefault(owner, owner) });
            }
        }

        return rivals;
    }

    public const int EarsCategory = 4;

    public const int TailCategory = 5;

    private readonly Dictionary<Guid, (int Count, bool Both)> bothCache = new();

    public bool EarsAndTail(LookPart part)
    {
        if (part.Category is not (EarsCategory or TailCategory) || part.Mods.Count == 0 || !plugin.Wardrobe.PenumbraAvailable)
        {
            return false;
        }

        if (bothCache.TryGetValue(part.Id, out var cached) && cached.Count == part.Mods.Count)
        {
            return cached.Both;
        }

        bool Has(string word, string[] names) => part.Mods.Any(m => names.Any(n => m.Name.Contains(n, StringComparison.OrdinalIgnoreCase))
            || plugin.Wardrobe.CustomizationItems(m.Directory, m.Name).Any(i => i.Contains(word, StringComparison.OrdinalIgnoreCase)));
        var both = Has("ear", new[] { "ears", "ohren", "mimi" }) && Has("tail", new[] { "tail", "schweif" });
        bothCache[part.Id] = (part.Mods.Count, both);
        return both;
    }

    public bool Covers(LookPart part, int categoryId) => part.Category == categoryId
        || (categoryId is EarsCategory or TailCategory && EarsAndTail(part));

    public static bool SingleModel(int categoryId) => Category(categoryId).Key is "Hair" or "Tail" or "Ears" or "Face";

    public static string? RaceCode(JObject state)
    {
        var race = Value(state, "Race");
        var clan = Value(state, "Clan");
        var gender = Value(state, "Gender");
        var male = race switch
        {
            1 => clan == 2 ? 3 : 1,
            2 => 5,
            3 => 11,
            4 => 7,
            5 => 9,
            6 => 13,
            7 => 15,
            8 => 17,
            _ => 0,
        };
        return male == 0 ? null : "c" + (male + (gender == 1 ? 1 : 0)).ToString("00") + "01";
    }

    private static IEnumerable<string> GamePaths(string key, string code, int n) => key switch
    {
        "Hair" => new[] { $"chara/human/{code}/obj/hair/h{n:0000}/model/{code}h{n:0000}_hir.mdl", $"chara/human/{code}/obj/hair/h{n:0000}/material/v0001/mt_{code}h{n:0000}_hir_a.mtrl" },
        "Tail" => new[] { $"chara/human/{code}/obj/tail/t{n:0000}/model/{code}t{n:0000}_til.mdl", $"chara/human/{code}/obj/tail/t{n:0000}/material/v0001/mt_{code}t{n:0000}_a.mtrl" },
        "Ears" => new[] { $"chara/human/{code}/obj/zear/z{n:0000}/model/{code}z{n:0000}_zer.mdl", $"chara/human/{code}/obj/zear/z{n:0000}/material/v0001/mt_{code}z{n:0000}_a.mtrl" },
        "Face" => new[] { $"chara/human/{code}/obj/face/f{n:0000}/model/{code}f{n:0000}_fac.mdl", $"chara/human/{code}/obj/face/f{n + 100:0000}/model/{code}f{n + 100:0000}_fac.mdl" },
        "Makeup" => new[] { $"chara/common/texture/decal_face/_decal_{n}.tex" },
        _ => Array.Empty<string>(),
    };

    private static int MaxNumber(string key) => key switch
    {
        "Hair" => 255,
        "Makeup" => 120,
        _ => 30,
    };

    public List<DetectedArea> DetectCurrent()
    {
        var result = new List<DetectedArea>();
        var wardrobe = plugin.Wardrobe;
        using var batch = wardrobe.Batch();
        if (wardrobe.CurrentState() is not { } state)
        {
            return result;
        }

        var race = Value(state, "Race");
        var worn = WornParts();
        var parts = plugin.Configuration.LookParts;
        var penumbra = wardrobe.PenumbraAvailable;
        var names = penumbra ? wardrobe.GetModList() : new Dictionary<string, string>();
        var enabled = penumbra ? wardrobe.EnabledMods() : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        WardrobeMod Mod(string directory)
        {
            var name = names.GetValueOrDefault(directory, directory);
            return wardrobe.CaptureCurrent(directory, name) ?? new WardrobeMod { Directory = directory, Name = name };
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var areas = new Dictionary<int, DetectedArea>();
        foreach (var category in Categories.OrderBy(c => c.Id is BodyCategory or SkeletonCategory ? 0 : c.IconKey != null ? 1 : 2))
        {
            var mods = new List<WardrobeMod>();
            int? number = null;
            if (category.Id == BodyCategory)
            {
                if (penumbra)
                {
                    mods.AddRange(enabled.Where(d => wardrobe.IsBaseMod(d, names.GetValueOrDefault(d, d)) && !wardrobe.IsPureSkeleton(d, names.GetValueOrDefault(d, d))).OrderBy(d => names.GetValueOrDefault(d, d), StringComparer.OrdinalIgnoreCase).Select(Mod));
                }
            }
            else if (category.Id == SkeletonCategory)
            {
                if (penumbra)
                {
                    mods.AddRange(enabled.Where(d => wardrobe.IsPureSkeleton(d, names.GetValueOrDefault(d, d))).OrderBy(d => names.GetValueOrDefault(d, d), StringComparer.OrdinalIgnoreCase).Select(Mod));
                }
            }
            else if (category.Key == "Makeup")
            {
                number = CurrentNumber(category.Id);
                if (penumbra)
                {
                    mods.AddRange(MakeupOwners().OrderBy(d => names.GetValueOrDefault(d, d), StringComparer.OrdinalIgnoreCase).Select(Mod));
                }
            }
            else if (category.IconKey != null)
            {
                if (category.IconKey == "TailShape" && !AppliesTo(category, "TailShape", race))
                {
                    continue;
                }

                number = CurrentNumber(category.Id);
                if (penumbra && number is { } n && n > 0 && OwnerOf(category.Id, n) is { } owner)
                {
                    mods.Add(Mod(owner));
                }
            }
            else if (penumbra && category.ModWords.Length > 0)
            {
                mods.AddRange(Suggestions(category.Id).Where(m => !used.Contains(m.Directory) && !wardrobe.IsBaseMod(m.Directory, m.Name)).Select(m => Mod(m.Directory)));
            }

            var saved = parts.FirstOrDefault(p => p.Category == category.Id && worn.Contains(p.Id));
            if (saved == null && mods.Count > 0)
            {
                var dirs = mods.Select(m => m.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
                saved = parts.FirstOrDefault(p => p.Category == category.Id && p.Mods.Count == dirs.Count && p.Mods.All(m => dirs.Contains(m.Directory)) && Fits(p, race, Value(state, "Gender")));
            }

            if (mods.Count == 0 && saved == null && (number ?? 0) == 0)
            {
                continue;
            }

            used.UnionWith(mods.Select(m => m.Directory));
            areas[category.Id] = new DetectedArea(category.Id, number, mods, saved);
        }

        result.AddRange(Categories.Where(c => areas.ContainsKey(c.Id)).Select(c => areas[c.Id]));
        return result;
    }

    public static string DetectedName(DetectedArea area) => area.Mods.Count switch
    {
        0 => CategoryName(area.Category) + (area.Number is { } n ? " " + n : string.Empty),
        1 => area.Mods[0].Name,
        _ => area.Mods[0].Name + " +" + (area.Mods.Count - 1),
    };

    public LookPart? SaveDetected(DetectedArea area)
    {
        if (area.Saved != null)
        {
            return area.Saved;
        }

        if (Capture(area.Category, DetectedName(area)) is not { } part)
        {
            return null;
        }

        part.Mods.AddRange(area.Mods.Select(m => new WardrobeMod { Directory = m.Directory, Name = m.Name, Priority = m.Priority, Settings = m.Settings.ToDictionary(e => e.Key, e => e.Value.ToList()) }));
        plugin.Configuration.LookParts.Add(part);
        plugin.SaveConfiguration();
        return part;
    }

    private long relinkAt;

    public void RelinkMissing()
    {
        var now = Environment.TickCount64;
        var wardrobe = plugin.Wardrobe;
        if (now - relinkAt < 10000 || !wardrobe.PenumbraAvailable)
        {
            return;
        }

        relinkAt = now;
        var modList = wardrobe.GetModList();
        if (modList.Count == 0)
        {
            return;
        }

        static string Stem(string directory) => System.Text.RegularExpressions.Regex.Replace(directory, @"\s\(\d+\)$", string.Empty);
        var changed = false;
        foreach (var mod in plugin.Configuration.LookParts.SelectMany(p => p.Mods))
        {
            if (modList.ContainsKey(mod.Directory))
            {
                continue;
            }

            var byName = modList.Where(m => string.Equals(m.Value, mod.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count != 1)
            {
                byName = modList.Where(m => string.Equals(Stem(m.Key), Stem(mod.Directory), StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (byName.Count != 1)
            {
                continue;
            }

            mod.Directory = byName[0].Key;
            mod.Name = byName[0].Value;
            changed = true;
        }

        if (changed)
        {
            bothCache.Clear();
            modNumberCache.Clear();
            plugin.SaveConfiguration();
        }
    }

    public HashSet<Guid> WornParts()
    {
        RelinkMissing();
        var result = new HashSet<Guid>();
        var wardrobe = plugin.Wardrobe;
        if (wardrobe.CurrentState() is not { } state)
        {
            return result;
        }

        var enabled = wardrobe.PenumbraAvailable ? wardrobe.EnabledMods() : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<(int, int), string?>();
        HashSet<string>? makeup = null;
        var race = Value(state, "Race");
        foreach (var part in plugin.Configuration.LookParts)
        {
            var category = Category(part.Category);
            if (part.Category == BodyCategory)
            {
                if (part.Mods.Count > 0 && part.Mods.All(m => enabled.Contains(m.Directory)))
                {
                    result.Add(part.Id);
                }

                continue;
            }

            if (part.Customize.Count > 0 && part.Race != 0 && part.Race != race)
            {
                continue;
            }

            if (category.IconKey != null && part.Customize.TryGetValue(category.IconKey, out var wanted))
            {
                var current = Value(state, category.IconKey);
                if (category.IconKey == "FacePaint")
                {
                    current &= 0x7F;
                    wanted &= 0x7F;
                }

                if (current != wanted)
                {
                    continue;
                }

                if (category.Key == "Makeup")
                {
                    makeup ??= MakeupOwners();
                    if (part.Mods.Count == 0 ? makeup.Count == 0 : part.Mods.Any(m => makeup.Contains(m.Directory)))
                    {
                        result.Add(part.Id);
                    }

                    continue;
                }

                if (!owners.TryGetValue((part.Category, wanted), out var owner))
                {
                    owner = OwnerOf(part.Category, wanted);
                    owners[(part.Category, wanted)] = owner;
                }

                if (part.Mods.Count == 0 ? owner == null : part.Mods.Any(m => string.Equals(m.Directory, owner, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(part.Id);
                }

                continue;
            }

            if (part.Mods.Count == 0 && part.Customize.Count == 0)
            {
                continue;
            }

            if (part.Mods.All(m => enabled.Contains(m.Directory)) && part.Customize.All(v => Value(state, v.Key) == v.Value))
            {
                result.Add(part.Id);
            }
        }

        return result;
    }

    private static IEnumerable<string> FaceTexturePaths(string code, int face)
    {
        foreach (var id in new[] { face, face + 100 })
        {
            var folder = $"chara/human/{code}/obj/face/f{id:0000}";
            var file = $"{code}f{id:0000}";
            yield return $"{folder}/texture/{file}_fac_base.tex";
            yield return $"{folder}/texture/{file}_fac_mask.tex";
            yield return $"{folder}/texture/{file}_fac_norm.tex";
            yield return $"{folder}/texture/--{file}_fac_d.tex";
            yield return $"{folder}/texture/--{file}_fac_m.tex";
            yield return $"{folder}/texture/--{file}_fac_n.tex";
            yield return $"{folder}/material/mt_{file}_fac_a.mtrl";
        }
    }

    private string? Owner(string root, string path)
    {
        var prefix = root.Replace('/', '\\').TrimEnd('\\') + "\\";
        var resolved = plugin.Wardrobe.ResolvePlayerPath(path)?.Replace('/', '\\');
        return resolved != null && resolved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? resolved[prefix.Length..].Split('\\')[0] : null;
    }

    public HashSet<string> MakeupOwners()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wardrobe = plugin.Wardrobe;
        if (!wardrobe.PenumbraAvailable || wardrobe.ModDirectory() is not { } root || wardrobe.CurrentState() is not { } state || RaceCode(state) is not { } code)
        {
            return result;
        }

        var paths = new List<string>();
        var paint = Value(state, "FacePaint") & 0x7F;
        if (paint > 0)
        {
            paths.AddRange(GamePaths("Makeup", code, paint));
        }

        paths.AddRange(FaceTexturePaths(code, Value(state, "Face")));
        var names = wardrobe.GetModList();
        foreach (var path in paths)
        {
            if (Owner(root, path) is { } owner && !wardrobe.IsBaseMod(owner, names.GetValueOrDefault(owner, owner)))
            {
                result.Add(owner);
            }
        }

        return result;
    }

    public string? OwnerOf(int categoryId, int number)
    {
        var wardrobe = plugin.Wardrobe;
        var root = wardrobe.ModDirectory();
        if (root == null || wardrobe.CurrentState() is not { } state || RaceCode(state) is not { } code)
        {
            return null;
        }

        var prefix = root.Replace('/', '\\').TrimEnd('\\') + "\\";
        foreach (var path in GamePaths(Category(categoryId).Key, code, number))
        {
            var resolved = wardrobe.ResolvePlayerPath(path)?.Replace('/', '\\');
            if (resolved != null && resolved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return resolved[prefix.Length..].Split('\\')[0];
            }
        }

        return null;
    }

    public int? ModNumber(int categoryId, string directory, string name)
    {
        var wardrobe = plugin.Wardrobe;
        var category = Category(categoryId);
        var root = wardrobe.ModDirectory();
        if (root != null && wardrobe.CurrentState() is { } state && RaceCode(state) is { } code)
        {
            var modPath = Path.Combine(root, directory).Replace('/', '\\').TrimEnd('\\') + "\\";
            for (var n = 1; n <= MaxNumber(category.Key); n++)
            {
                foreach (var path in GamePaths(category.Key, code, n))
                {
                    var resolved = wardrobe.ResolvePlayerPath(path)?.Replace('/', '\\');
                    if (resolved != null && resolved.StartsWith(modPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return n;
                    }
                }
            }
        }

        var words = category.ModWords;
        var counts = new Dictionary<int, int>();
        foreach (var key in wardrobe.CustomizationItems(directory, name))
        {
            if (!words.Any(w => key.Contains(w, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var match = System.Text.RegularExpressions.Regex.Match(key, @"(\d+)\D*$");
            if (match.Success && int.TryParse(match.Groups[1].Value, out var number) && number is > 0 and < 256)
            {
                counts[number] = counts.GetValueOrDefault(number) + 1;
            }
        }

        return counts.Count == 0 ? null : counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key).First().Key;
    }

    public void PreviewMod(int categoryId, string directory, string name, int? number)
    {
        var wardrobe = plugin.Wardrobe;
        var category = Category(categoryId);
        JObject? look = null;
        if (number is { } value && category.IconKey != null && wardrobe.CurrentState() is { } state)
        {
            look = WithoutEquipment(state);
            if (look["Customize"] is JObject customize)
            {
                if (customize[category.IconKey] is not JObject entry)
                {
                    entry = new JObject();
                    customize[category.IconKey] = entry;
                }

                entry["Value"] = category.IconKey == "FacePaint" ? value | ((entry["Value"]?.Value<int>() ?? 0) & 0x80) : value;
                entry["Apply"] = true;
            }
        }

        if (wardrobe.PenumbraAvailable)
        {
            var temp = new LookPart { Category = categoryId };
            temp.Mods.Add(wardrobe.CaptureCurrent(directory, name) ?? new WardrobeMod { Directory = directory, Name = name });
            WearMods(temp);
        }

        if (look != null)
        {
            SetLook(look);
        }
    }

    public int? CurrentNumber(int categoryId)
    {
        var category = Category(categoryId);
        if (category.IconKey == null || plugin.Wardrobe.CurrentState() is not { } state)
        {
            return null;
        }

        var value = Value(state, category.IconKey);
        return category.IconKey == "FacePaint" ? value & 0x7F : value;
    }

    private static readonly int[] ItemOrder = { 1, 0, 2, 4, 5, 7, 6, 3 };

    public static int? ItemCategory(string item)
    {
        foreach (var id in ItemOrder)
        {
            if (Category(id).ModWords.Any(w => item.Contains(w, StringComparison.OrdinalIgnoreCase)))
            {
                return id;
            }
        }

        return null;
    }

    public int? PrimaryCategory(string directory, string name)
    {
        var counts = new Dictionary<int, int>();
        foreach (var item in plugin.Wardrobe.CustomizationItems(directory, name))
        {
            if (ItemCategory(item) is { } id)
            {
                counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }

        return counts.Count == 0 ? null : counts.OrderByDescending(c => c.Value).ThenBy(c => Array.IndexOf(ItemOrder, c.Key)).First().Key;
    }

    public List<ModSuggestion> Suggestions(int categoryId)
    {
        var wardrobe = plugin.Wardrobe;
        var category = Category(categoryId);
        var words = category.ModWords;
        var result = new List<ModSuggestion>();
        var isBody = categoryId == BodyCategory;
        var isSkeleton = categoryId == SkeletonCategory;
        if ((words.Length == 0 && !isBody && !isSkeleton) || !wardrobe.PenumbraAvailable)
        {
            return result;
        }

        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var body in plugin.Configuration.BodyParts)
        {
            skip.UnionWith(body.Mods.Select(m => m.Directory));
        }

        var number = isBody ? null : CurrentNumber(categoryId);
        var token = number is { } n ? new System.Text.RegularExpressions.Regex(@"(?<!\d)0*" + n + @"(?!\d)") : null;
        var owner = number is { } current ? OwnerOf(categoryId, current) : null;
        var extra = Category(categoryId).Key == "Makeup" ? MakeupOwners() : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = wardrobe.GetModList();
        foreach (var directory in wardrobe.EnabledMods())
        {
            if (skip.Contains(directory))
            {
                continue;
            }

            var name = names.GetValueOrDefault(directory, directory);
            if (isSkeleton)
            {
                if (wardrobe.IsPureSkeleton(directory, name))
                {
                    result.Add(new ModSuggestion(directory, name, true, 0));
                }

                continue;
            }

            if (isBody)
            {
                if (wardrobe.IsBaseMod(directory, name) && !wardrobe.IsPureSkeleton(directory, name))
                {
                    result.Add(new ModSuggestion(directory, name, true, 0));
                }

                continue;
            }

            var owns = (owner != null && string.Equals(owner, directory, StringComparison.OrdinalIgnoreCase)) || extra.Contains(directory);
            var items = wardrobe.CustomizationItems(directory, name).Where(i => words.Any(w => i.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            if ((items.Count == 0 || (category.IconKey == null && PrimaryCategory(directory, name) != categoryId)) && !owns)
            {
                continue;
            }

            var match = owns || (token != null && items.Any(i => token.IsMatch(i)));
            var priority = match ? wardrobe.CaptureCurrent(directory, name)?.Priority ?? 0 : 0;
            result.Add(new ModSuggestion(directory, name, match, priority));
        }

        return result.OrderByDescending(r => r.Match).ThenByDescending(r => r.Priority).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public (uint Icon, uint Color) Visual(LookPart part)
    {
        var category = Category(part.Category);
        uint icon = 0;
        if (category.IconKey != null && part.Customize.TryGetValue(category.IconKey, out var value))
        {
            var masked = category.IconKey == "FacePaint" ? value & 0x7F : value;
            icon = plugin.CustomizeData.Get(part.Race, part.Clan, Math.Max(0, part.Gender), category.IconMenu)?.Options.Find(o => o.Value == masked)?.Icon ?? 0;
        }

        uint color = 0;
        if (category.Swatch is { } kind && category.SwatchKey != null && part.Customize.TryGetValue(category.SwatchKey, out var swatch))
        {
            color = plugin.CustomizeData.Palette(kind, part.Clan, Math.Max(0, part.Gender)).Find(p => p.Value == swatch).Color;
        }

        return (icon, color);
    }

    public bool Fits(LookPart part, int race, int gender) => part.Customize.Count == 0 || part.Race == 0 || (part.Race == race && (part.Gender < 0 || part.Gender == gender));
}
