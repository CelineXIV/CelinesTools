using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows;

internal sealed class TagFilter
{
    public static readonly (string Key, Vector4 Swatch)[] Families =
    {
        ("Red", new Vector4(0.80f, 0.20f, 0.20f, 1f)),
        ("Orange", new Vector4(0.93f, 0.52f, 0.16f, 1f)),
        ("Yellow", new Vector4(0.95f, 0.85f, 0.25f, 1f)),
        ("Green", new Vector4(0.30f, 0.68f, 0.30f, 1f)),
        ("Blue", new Vector4(0.25f, 0.45f, 0.85f, 1f)),
        ("Purple", new Vector4(0.55f, 0.32f, 0.78f, 1f)),
        ("Pink", new Vector4(0.93f, 0.50f, 0.72f, 1f)),
        ("Brown", new Vector4(0.50f, 0.34f, 0.20f, 1f)),
        ("White", new Vector4(0.95f, 0.95f, 0.95f, 1f)),
        ("Grey", new Vector4(0.55f, 0.55f, 0.58f, 1f)),
        ("Black", new Vector4(0.10f, 0.10f, 0.12f, 1f)),
    };

    private readonly HashSet<string> activeTags = new(StringComparer.OrdinalIgnoreCase);
    private int activeColor = -1;
    private string newTag = string.Empty;

    private static float S => ImGuiHelpers.GlobalScale;

    public bool Active => activeTags.Count > 0 || activeColor >= 0;

    public bool ColorActive => activeColor >= 0;

    public static int Family(uint rgb)
    {
        var r = ((rgb >> 16) & 0xFF) / 255f;
        var g = ((rgb >> 8) & 0xFF) / 255f;
        var b = (rgb & 0xFF) / 255f;
        var max = MathF.Max(r, MathF.Max(g, b));
        var min = MathF.Min(r, MathF.Min(g, b));
        var delta = max - min;
        var saturation = max <= 0f ? 0f : delta / max;
        if (max < 0.2f)
        {
            return 10;
        }

        if (saturation < 0.16f)
        {
            return max > 0.78f ? 8 : 9;
        }

        float hue;
        if (max == r)
        {
            hue = 60f * (((g - b) / delta) % 6f);
        }
        else if (max == g)
        {
            hue = 60f * (((b - r) / delta) + 2f);
        }
        else
        {
            hue = 60f * (((r - g) / delta) + 4f);
        }

        if (hue < 0f)
        {
            hue += 360f;
        }

        if (hue is >= 12f and < 48f && max < 0.62f)
        {
            return 7;
        }

        return hue switch
        {
            < 12f or >= 340f => 0,
            < 42f => 1,
            < 70f => 2,
            < 170f => 3,
            < 255f => 4,
            < 290f => 5,
            _ => 6,
        };
    }

    public static HashSet<int> ColorsOf(IEnumerable<byte> stains, IReadOnlyList<(byte Id, string Name, uint Color)> table)
    {
        var result = new HashSet<int>();
        foreach (var stain in stains)
        {
            if (stain == 0)
            {
                continue;
            }

            foreach (var entry in table)
            {
                if (entry.Id == stain)
                {
                    result.Add(Family(entry.Color));
                    break;
                }
            }
        }

        return result;
    }

    public bool Matches(IReadOnlyCollection<string> tags, Func<HashSet<int>> colors)
    {
        foreach (var tag in activeTags)
        {
            if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return activeColor < 0 || colors().Contains(activeColor);
    }

    public void Draw(string id, IEnumerable<string> knownTags)
    {
        using var pushId = ImRaii.PushId(id);
        var tags = knownTags.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        activeTags.RemoveWhere(t => !tags.Contains(t, StringComparer.OrdinalIgnoreCase));
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var first = true;

        using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Muted))
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(FontAwesomeIcon.Palette.ToIconString());
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Tags.ColorFilter"));
        }

        for (var i = 0; i < Families.Length; i++)
        {
            ImGui.SameLine(0, first ? 6f * S : 3f * S);
            first = false;
            if (Swatch(i))
            {
                activeColor = activeColor == i ? -1 : i;
            }
        }

        foreach (var tag in tags)
        {
            var width = ImGui.CalcTextSize(tag).X + 18f * S;
            if (ImGui.GetItemRectMax().X + 8f * S + width < right)
            {
                ImGui.SameLine(0, 8f * S);
            }

            if (Chip(tag, activeTags.Contains(tag)))
            {
                if (!activeTags.Remove(tag))
                {
                    activeTags.Add(tag);
                }
            }
        }

        if (Active)
        {
            ImGui.SameLine(0, 8f * S);
            using (ImRaii.PushColor(ImGuiCol.Text, UiKit.Muted))
            {
                if (ImGui.SmallButton(Loc.T("Tags.Clear")))
                {
                    activeTags.Clear();
                    activeColor = -1;
                }
            }
        }
    }

    private bool Swatch(int index)
    {
        var size = ImGui.GetFrameHeight() * 0.72f;
        var pos = ImGui.GetCursorScreenPos() + new Vector2(0f, (ImGui.GetFrameHeight() - size) / 2f);
        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton("##swatch" + index, new Vector2(size));
        var hovered = ImGui.IsItemHovered();
        var on = activeColor == index;
        var draw = ImGui.GetWindowDrawList();
        var center = pos + new Vector2(size / 2f);
        var grow = Motion.Towards("tagsw" + index + GetHashCode(), hovered || on, 18f);
        draw.AddCircleFilled(center, size / 2f - 1f * S + grow * 1.5f * S, ImGui.GetColorU32(Families[index].Swatch));
        draw.AddCircle(center, size / 2f + grow * 1.5f * S, ImGui.GetColorU32(on ? UiKit.Accent : new Vector4(1f, 1f, 1f, 0.25f + 0.4f * grow)), 0, on ? 2f * S : 1f * S);
        if (hovered)
        {
            ImGui.SetTooltip(Loc.T("Tags.Color." + Families[index].Key));
        }

        return clicked;
    }

    private static bool Chip(string tag, bool on)
    {
        var size = new Vector2(ImGui.CalcTextSize(tag).X + 18f * S, ImGui.GetFrameHeight() * 0.85f);
        var pos = ImGui.GetCursorScreenPos() + new Vector2(0f, (ImGui.GetFrameHeight() - size.Y) / 2f);
        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton("##chip" + tag, size);
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = on ? 0.45f : hovered ? 0.2f : 0.08f }), size.Y / 2f);
        draw.AddRect(pos, pos + size, ImGui.GetColorU32(UiKit.Accent with { W = on ? 0.9f : 0.35f }), size.Y / 2f);
        draw.AddText(pos + new Vector2(9f * S, (size.Y - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(on ? ImGuiCol.Text : ImGuiCol.TextDisabled), tag);
        return clicked;
    }

    public bool DrawTagMenu(List<string> tags, IEnumerable<string> knownTags)
    {
        var changed = false;
        if (!UiKit.BeginIconMenu(FontAwesomeIcon.Tags, Loc.T("Tags.Menu")))
        {
            return false;
        }

        foreach (var tag in knownTags.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
        {
            var has = tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            if (UiKit.MenuItem(FontAwesomeIcon.Tag, tag, selected: has))
            {
                if (has)
                {
                    tags.RemoveAll(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    tags.Add(tag);
                }

                changed = true;
            }
        }

        ImGui.Separator();
        ImGui.SetNextItemWidth(180f * S);
        if (ImGui.InputTextWithHint("##newTag", Loc.T("Tags.NewHint"), ref newTag, 32, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            var tag = newTag.Trim();
            if (tag.Length > 0 && !tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                tags.Add(tag);
                changed = true;
            }

            newTag = string.Empty;
        }

        ImGui.EndMenu();
        return changed;
    }
}
