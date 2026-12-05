using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Windows;

internal sealed class BaseLookEditor
{
    private static readonly (string Key, int Index)[] Sliders = { ("Height", 3), ("MuscleMass", 21), ("BustSize", 23) };
    private static readonly (string Key, int Index)[] Lists = { ("Eyebrows", 14), ("EyeShape", 16), ("Nose", 17), ("Jaw", 18), ("Mouth", 19) };

    private static readonly (string Param, bool Alpha)[] ColorParams =
    {
        ("SkinDiffuse", false), ("HairDiffuse", false), ("HairHighlight", false), ("LeftEye", false), ("RightEye", false),
        ("FeatureColor", false), ("LipDiffuse", true), ("DecalColor", true),
    };

    private static readonly string[] PercentParams = { "MuscleTone", "LeftLimbalIntensity", "RightLimbalIntensity" };
    private static readonly string[] ValueParams = { "FacePaintUvMultiplier", "FacePaintUvOffset" };

    private readonly Plugin plugin;
    private JObject? design;
    private bool dirty;
    private long previewAt;
    private string? openPicker;
    private Action<JObject?>? inlineApply;

    public BaseLookEditor(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public bool Active => design != null;

    private static float S => ImGuiHelpers.GlobalScale;

    private CustomizeData Data => plugin.CustomizeData;

    public void OpenInline(JObject state, Action<JObject?> apply)
    {
        design = (JObject)state.DeepClone();
        design["Customize"] ??= new JObject();
        design["Parameters"] ??= new JObject();
        inlineApply = apply;
        dirty = false;
        previewAt = Environment.TickCount64;
    }

    private void Finish(bool apply)
    {
        var callback = inlineApply;
        var result = apply ? design : null;
        inlineApply = null;
        design = null;
        callback?.Invoke(result);
    }

    private JObject Customize => (JObject)design!["Customize"]!;

    private JObject Parameters => (JObject)design!["Parameters"]!;

    private int Get(string key) => Customize[key] is JObject entry ? entry["Value"]?.Value<int>() ?? 0 : 0;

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

    private void Set(string key, int value)
    {
        if (Customize[key] is not JObject entry)
        {
            entry = new JObject();
            Customize[key] = entry;
        }

        entry["Value"] = value;
        entry["Apply"] = true;
        if (OverridingParams.TryGetValue(key, out var parameters))
        {
            foreach (var parameter in parameters)
            {
                if (Parameters[parameter] is JObject param)
                {
                    param["Apply"] = false;
                }
            }
        }

        Touch();
    }

    private void Touch()
    {
        dirty = true;
        previewAt = Environment.TickCount64 + 120;
    }

    private void Preview()
    {
        if (previewAt == 0 || Environment.TickCount64 < previewAt)
        {
            return;
        }

        previewAt = 0;
        if (plugin.Wardrobe.CurrentState() is { } current)
        {
            current["Customize"] = design!["Customize"]!.DeepClone();
            current["Parameters"] = design["Parameters"]!.DeepClone();
            plugin.Looks.SetLook(LookParts.WithoutEquipment(current));
        }
    }

    public void Draw(float height)
    {
        if (design == null)
        {
            return;
        }

        Preview();
        using (plugin.NavFont?.Push())
        {
            ImGui.TextColored(UiKit.Glow, Loc.T("Composer.BaseEditTitle").ToUpperInvariant());
        }

        if (dirty)
        {
            ImGui.SameLine(0, 12f * S);
            ImGui.TextColored(UiKit.Warn, "● " + Loc.T("Outfit.Unsaved"));
        }

        UiKit.Hint(Loc.T("Composer.BaseEditHint"));
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.Accent with { W = 0.7f }))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Check, Loc.T("Composer.BaseEditApply")))
            {
                Finish(true);
                return;
            }
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Times, Loc.T("Common.Cancel")))
        {
            Finish(false);
            return;
        }

        using var child = ImRaii.Child("##lookFields", new Vector2(-1, -1));
        var race = Get("Race");
        var clan = Get("Clan");
        var gender = Get("Gender");

        UiKit.Section(Loc.T("Look.Section.Race"));
        DrawRace(race, clan, gender);

        UiKit.Section(Loc.T("Look.Section.Body"));
        foreach (var (key, index) in Sliders)
        {
            DrawSlider(key, index, race, clan, gender);
        }

        UiKit.Section(Loc.T("Look.Section.Face"));
        IconField("Face", 5, race, clan, gender);
        ImGui.SameLine(0, 20f * S);
        IconField("TailShape", 22, race, clan, gender);
        DrawFeatures(race, clan, gender);
        foreach (var (key, index) in Lists)
        {
            ListField(key, index, race, clan, gender);
        }

        Toggle("SmallIris", 128);
        ImGui.SameLine(0, 20f * S);
        Toggle("Lipstick", 128);

        UiKit.Section(Loc.T("Look.Section.Hair"));
        IconField("Hairstyle", 6, race, clan, gender);
        ColorField("HairColor", CustomizeData.PaletteKind.Hair, clan, gender);
        ImGui.SameLine(0, 20f * S);
        ColorField("HighlightsColor", CustomizeData.PaletteKind.Highlights, clan, gender);
        Toggle("Highlights", 128);

        UiKit.Section(Loc.T("Look.Section.Makeup"));
        ColorField("SkinColor", CustomizeData.PaletteKind.Skin, clan, gender);
        ImGui.SameLine(0, 20f * S);
        ColorField("TattooColor", CustomizeData.PaletteKind.Feature, clan, gender);
        ColorField("EyeColorLeft", CustomizeData.PaletteKind.Eyes, clan, gender);
        ImGui.SameLine(0, 20f * S);
        ColorField("EyeColorRight", CustomizeData.PaletteKind.Eyes, clan, gender);
        ColorField("LipColor", CustomizeData.PaletteKind.Lips, clan, gender);
        ImGui.SameLine(0, 20f * S);
        ColorField("FacePaintColor", CustomizeData.PaletteKind.FacePaint, clan, gender);
        IconField("FacePaint", 24, race, clan, gender);
        ImGui.SameLine(0, 20f * S);
        Toggle("FacePaintReversed", 128);

        UiKit.Section(Loc.T("Look.Section.Advanced"));
        UiKit.Hint(Loc.T("Look.AdvancedHint"));
        DrawAdvanced();
    }

    private void DrawRace(int race, int clan, int gender)
    {
        var automation = plugin.OutfitAutomation;
        var width = MathF.Min(220f * S, ImGui.GetContentRegionAvail().X * 0.5f);
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo(Loc.T("Look.Race"), automation.RaceName((uint)race, gender)))
        {
            if (combo)
            {
                for (var r = 1; r <= 8; r++)
                {
                    if (ImGui.Selectable(automation.RaceName((uint)r, gender) + "##race" + r, r == race))
                    {
                        Set("Race", r);
                        Set("Clan", r * 2 - 1);
                    }
                }
            }
        }

        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo(Loc.T("Look.Clan"), automation.TribeName((uint)clan, gender)))
        {
            if (combo)
            {
                foreach (var c in new[] { race * 2 - 1, race * 2 })
                {
                    if (ImGui.Selectable(automation.TribeName((uint)c, gender) + "##clan" + c, c == clan))
                    {
                        Set("Clan", c);
                    }
                }
            }
        }

        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo(Loc.T("Look.Gender"), Loc.T(gender == 0 ? "Look.Male" : "Look.Female")))
        {
            if (combo)
            {
                if (ImGui.Selectable(Loc.T("Look.Male"), gender == 0))
                {
                    Set("Gender", 0);
                }

                if (ImGui.Selectable(Loc.T("Look.Female"), gender == 1))
                {
                    Set("Gender", 1);
                }
            }
        }
    }

    private string Label(string key, CustomizeData.Menu? menu) => menu is { Name.Length: > 0 } ? menu.Name : Loc.T("Look.Field." + key);

    private void DrawSlider(string key, int index, int race, int clan, int gender)
    {
        var menu = Data.Get(race, clan, gender, index);
        if (menu == null && key != "Height")
        {
            return;
        }

        var value = Get(key);
        ImGui.SetNextItemWidth(MathF.Min(260f * S, ImGui.GetContentRegionAvail().X * 0.55f));
        if (ImGui.SliderInt(Label(key, menu) + "##" + key, ref value, menu?.Min ?? 0, menu is { Max: > 0 } ? menu.Max : 100))
        {
            Set(key, value);
        }
    }

    private void ListField(string key, int index, int race, int clan, int gender)
    {
        var menu = Data.Get(race, clan, gender, index);
        var value = Get(key);
        if (key == "EyeShape")
        {
            value &= 0x7F;
        }

        ImGui.SetNextItemWidth(MathF.Min(180f * S, ImGui.GetContentRegionAvail().X * 0.4f));
        if (menu == null || menu.Options.Count == 0)
        {
            if (ImGui.InputInt(Label(key, menu) + "##" + key, ref value, 1, 1))
            {
                SetMasked(key, Math.Clamp(value, 0, 127));
            }

            return;
        }

        using var combo = ImRaii.Combo(Label(key, menu) + "##" + key, "#" + value);
        if (!combo)
        {
            return;
        }

        foreach (var option in menu.Options)
        {
            if (ImGui.Selectable(option.Label + "##" + key + option.Value, option.Value == value))
            {
                SetMasked(key, option.Value);
            }
        }
    }

    private void SetMasked(string key, int value)
    {
        if (key is "EyeShape" or "Mouth")
        {
            value |= Get(key) & 0x80;
        }

        Set(key, value);
    }

    private void Toggle(string key, int onValue)
    {
        var on = Get(key) != 0;
        if (ImGui.Checkbox(Loc.T("Look.Field." + key) + "##" + key, ref on))
        {
            Set(key, on ? onValue : 0);
        }
    }

    private void IconField(string key, int index, int race, int clan, int gender)
    {
        var menu = Data.Get(race, clan, gender, index);
        if (menu == null || menu.Options.Count == 0)
        {
            return;
        }

        var value = Get(key);
        if (key == "FacePaint")
        {
            value &= 0x7F;
        }

        var current = menu.Options.Find(o => o.Value == value);
        var size = new Vector2(52f * S);
        using var id = ImRaii.PushId(key);
        ImGui.BeginGroup();
        if (IconButton(current?.Icon ?? 0, size, current == null ? "#" + value : string.Empty))
        {
            openPicker = key;
            ImGui.OpenPopup("##iconPicker");
        }

        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted(Label(key, menu));
        ImGui.TextDisabled("#" + value + "  ·  " + menu.Options.Count);
        ImGui.EndGroup();
        ImGui.EndGroup();

        ImGui.SetNextWindowSize(new Vector2(MathF.Min(8, menu.Options.Count) * 58f * S + 24f * S, 0f));
        using var popup = ImRaii.Popup("##iconPicker");
        if (!popup || openPicker != key)
        {
            return;
        }

        using var scroll = ImRaii.Child("##iconGrid", new Vector2(-1, MathF.Min(420f * S, ((menu.Options.Count + 7) / 8) * 58f * S + 8f * S)));
        var column = 0;
        foreach (var option in menu.Options)
        {
            if (column++ % 8 != 0)
            {
                ImGui.SameLine(0, 4f * S);
            }

            if (IconButton(option.Icon, new Vector2(54f * S), option.Icon == 0 ? option.Label : string.Empty, option.Value == value))
            {
                var next = option.Value;
                if (key == "FacePaint")
                {
                    next |= Get(key) & 0x80;
                }

                Set(key, next);
                ImGui.CloseCurrentPopup();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(option.Label);
            }
        }
    }

    private bool IconButton(uint icon, Vector2 size, string text, bool selected = false)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##icon" + icon + text, size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 6f * S);
        if (icon != 0 && plugin.GameIcon(icon) is { } texture)
        {
            drawList.AddImageRounded(texture, pos + new Vector2(2f * S), pos + size - new Vector2(2f * S), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 5f * S);
        }
        else if (text.Length > 0)
        {
            var textSize = ImGui.CalcTextSize(text);
            drawList.AddText(pos + (size - textSize) / 2f, ImGui.GetColorU32(UiKit.Muted), text);
        }

        if (selected || hovered)
        {
            drawList.AddRect(pos, pos + size, ImGui.GetColorU32(selected ? UiKit.Accent : UiKit.Accent with { W = 0.6f }), 6f * S, ImDrawFlags.None, 2f * S);
        }

        return clicked;
    }

    private void DrawFeatures(int race, int clan, int gender)
    {
        var icons = Data.FeatureIcons(race, clan, gender, Get("Face"));
        ImGui.TextUnformatted(Loc.T("Look.Features"));
        var size = new Vector2(40f * S);
        for (var i = 0; i < 7; i++)
        {
            var key = "FacialFeature" + (i + 1);
            var on = Get(key) != 0;
            using var id = ImRaii.PushId(key);
            if (i > 0)
            {
                ImGui.SameLine(0, 4f * S);
            }

            if (IconButton(icons[i], size, (i + 1).ToString(), on))
            {
                Set(key, on ? 0 : 1 << i);
            }

            if (!on)
            {
                var min = ImGui.GetItemRectMin();
                ImGui.GetWindowDrawList().AddRectFilled(min, min + size, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f)), 6f * S);
            }
        }

        ImGui.SameLine(0, 10f * S);
        Toggle("LegacyTattoo", 128);
    }

    private void ColorField(string key, CustomizeData.PaletteKind kind, int clan, int gender)
    {
        var palette = Data.Palette(kind, clan, gender);
        var value = Get(key);
        var current = palette.Find(p => p.Value == value);
        var size = new Vector2(ImGui.GetFrameHeight() * 1.6f, ImGui.GetFrameHeight());
        using var id = ImRaii.PushId(key);
        var pos = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("##swatch", size))
        {
            openPicker = key;
            ImGui.OpenPopup("##colorPicker");
        }

        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + size, current.Color != 0 ? current.Color : ImGui.GetColorU32(UiKit.Muted), 4f * S);
        drawList.AddRect(pos, pos + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, ImGui.IsItemHovered() ? 0.8f : 0.3f)), 4f * S);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Look.Field." + key));
        ImGui.SameLine();
        ImGui.TextDisabled("#" + value);

        using var popup = ImRaii.Popup("##colorPicker");
        if (!popup || openPicker != key)
        {
            return;
        }

        if (palette.Count == 0)
        {
            ImGui.TextDisabled("-");
            return;
        }

        var cell = new Vector2(22f * S);
        var column = 0;
        var lastValue = -1;
        foreach (var (entryValue, color) in palette)
        {
            if (lastValue >= 0 && entryValue != lastValue + 1)
            {
                column = 0;
                ImGui.Spacing();
            }

            lastValue = entryValue;
            if (column++ % 12 != 0)
            {
                ImGui.SameLine(0, 2f * S);
            }

            var at = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton("##c" + entryValue, cell))
            {
                Set(key, entryValue);
                ImGui.CloseCurrentPopup();
            }

            var list = ImGui.GetWindowDrawList();
            list.AddRectFilled(at, at + cell, color, 3f * S);
            if (entryValue == value || ImGui.IsItemHovered())
            {
                list.AddRect(at, at + cell, ImGui.GetColorU32(entryValue == value ? UiKit.Accent : new Vector4(1f, 1f, 1f, 0.8f)), 3f * S, ImDrawFlags.None, 2f * S);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("#" + entryValue);
            }
        }
    }

    private JObject Param(string key)
    {
        if (Parameters[key] is not JObject entry)
        {
            entry = new JObject();
            Parameters[key] = entry;
        }

        return entry;
    }

    private bool ApplyBox(string key)
    {
        var entry = Param(key);
        var apply = (bool?)entry["Apply"] == true;
        if (ImGui.Checkbox("##apply" + key, ref apply))
        {
            entry["Apply"] = apply;
            Touch();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Look.ApplyTooltip"));
        }

        ImGui.SameLine();
        return apply;
    }

    private void DrawAdvanced()
    {
        foreach (var (key, alpha) in ColorParams)
        {
            using var id = ImRaii.PushId(key);
            var apply = ApplyBox(key);
            var entry = Param(key);
            using var disabled = ImRaii.Disabled(!apply);
            ImGui.SetNextItemWidth(MathF.Min(320f * S, ImGui.GetContentRegionAvail().X * 0.6f));
            var flags = ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr;
            if (alpha)
            {
                var color = new Vector4(entry["Red"]?.Value<float>() ?? 0f, entry["Green"]?.Value<float>() ?? 0f, entry["Blue"]?.Value<float>() ?? 0f, entry["Alpha"]?.Value<float>() ?? 1f);
                if (ImGui.ColorEdit4(Loc.T("Look.Param." + key), ref color, flags | ImGuiColorEditFlags.AlphaBar))
                {
                    entry["Red"] = color.X;
                    entry["Green"] = color.Y;
                    entry["Blue"] = color.Z;
                    entry["Alpha"] = color.W;
                    Touch();
                }
            }
            else
            {
                var color = new Vector3(entry["Red"]?.Value<float>() ?? 0f, entry["Green"]?.Value<float>() ?? 0f, entry["Blue"]?.Value<float>() ?? 0f);
                if (ImGui.ColorEdit3(Loc.T("Look.Param." + key), ref color, flags))
                {
                    entry["Red"] = color.X;
                    entry["Green"] = color.Y;
                    entry["Blue"] = color.Z;
                    Touch();
                }
            }
        }

        foreach (var key in PercentParams)
        {
            using var id = ImRaii.PushId(key);
            var apply = ApplyBox(key);
            var entry = Param(key);
            using var disabled = ImRaii.Disabled(!apply);
            var value = (entry["Percentage"]?.Value<float>() ?? 0f) * 100f;
            ImGui.SetNextItemWidth(MathF.Min(320f * S, ImGui.GetContentRegionAvail().X * 0.6f));
            if (ImGui.SliderFloat(Loc.T("Look.Param." + key), ref value, 0f, 100f, "%.0f %%"))
            {
                entry["Percentage"] = value / 100f;
                Touch();
            }
        }

        foreach (var key in ValueParams)
        {
            using var id = ImRaii.PushId(key);
            var apply = ApplyBox(key);
            var entry = Param(key);
            using var disabled = ImRaii.Disabled(!apply);
            var value = entry["Value"]?.Value<float>() ?? 0f;
            ImGui.SetNextItemWidth(MathF.Min(320f * S, ImGui.GetContentRegionAvail().X * 0.6f));
            if (ImGui.DragFloat(Loc.T("Look.Param." + key), ref value, 0.01f))
            {
                entry["Value"] = value;
                Touch();
            }
        }
    }
}
