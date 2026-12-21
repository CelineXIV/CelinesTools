using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using C4TChat.Services;

namespace C4TChat.Windows.SettingsPages;

internal sealed class SetupPage
{
    private readonly Plugin plugin;
    private string newProfileName = string.Empty;
    private Guid? renamingId;
    private string renameText = string.Empty;
    private bool focusRename;
    private Guid? pendingDeleteId;
    private long pendingDeleteUntil;
    private string? status;
    private bool statusError;
    private long statusUntil;
    private Vector4? copiedColor;
    private long nextDirtyCheck;
    private bool activeDirty;

    public SetupPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    private ProfileService Profiles => plugin.Profiles;

    public void Draw()
    {
        var config = plugin.Configuration;
        var scale = ImGuiHelpers.GlobalScale;

        ImGui.TextUnformatted(Loc.T("Setup.ColorHeader"));
        DrawHint(Loc.T("Setup.ColorHint"));
        ImGui.Spacing();
        DrawColorSection(config, scale);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted(Loc.T("Setup.Header"));
        DrawHint(Loc.T("Setup.Hint"));
        ImGui.Spacing();

        DrawModeCards(config, scale);

        ImGui.Spacing();
        if (Profiles.CanUndo)
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Undo, Loc.T("Setup.Undo")))
            {
                Profiles.Undo();
                SetStatus(Loc.T("Setup.Undone"), false);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Setup.UndoTooltip"));
            }

            ImGui.Spacing();
        }

        if (Profiles.ActiveProfile is { } active)
        {
            DrawActiveProfilePanel(config, active, scale);
            ImGui.Spacing();
        }

        ImGui.Separator();
        ImGui.Spacing();
        DrawProfileSection(config, scale);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawTestSection(scale);
        DrawStatus();
    }

    private enum PreviewKind
    {
        Classic,
        Messenger,
        Minimal,
        Custom,
    }

    internal static string LayoutName(ChatLayout layout) => layout switch
    {
        ChatLayout.Modern => Loc.T("Setup.Modern"),
        ChatLayout.Minimal => Loc.T("Setup.Minimal"),
        _ => Loc.T("Setup.Classic"),
    };

    private void DrawColorSection(Configuration config, float scale)
    {
        var options = new (ChatDesign Design, string Title, string Desc)[]
        {
            (ChatDesign.Standard, Loc.T("Setup.ColorStandard"), Loc.T("Setup.ColorStandardDesc")),
            (ChatDesign.C4TPurple, Loc.T("Setup.ColorC4tDefault"), Loc.T("Setup.ColorC4tDefaultDesc")),
            (ChatDesign.C4TCustom, Loc.T("Setup.ColorC4tCustom"), Loc.T("Setup.ColorC4tCustomDesc")),
        };

        foreach (var (design, title, desc) in options)
        {
            var selected = config.Design == design || (design == ChatDesign.C4TCustom && config.Design == ChatDesign.C4T);
            if (DrawColorRow(design, title, desc, selected, config, scale))
            {
                Profiles.SetColorDesign(design);
            }

            if (design == ChatDesign.C4TCustom && selected)
            {
                DrawCustomColorEditor(config, scale);
            }
        }

        DrawCopyDesignFrom(config);

        if (C4tTheme.IsActive(config))
        {
            ImGui.Spacing();
            var showLogo = config.ShowC4tLogo;
            if (ImGui.Checkbox(Loc.T("Settings.C4tLogo"), ref showLogo))
            {
                config.ShowC4tLogo = showLogo;
                plugin.SaveConfiguration();
            }

            var showWatermark = config.ShowC4tWatermark;
            if (ImGui.Checkbox(Loc.T("Settings.C4tWatermark"), ref showWatermark))
            {
                config.ShowC4tWatermark = showWatermark;
                plugin.SaveConfiguration();
            }

            DrawHint(Loc.T("Settings.DesignHint"));
        }
    }

    private void DrawCopyDesignFrom(Configuration config)
    {
        if (plugin.Themes is not { } themes)
        {
            return;
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Setup.CopyDesignFrom"));
        foreach (var (internalName, display) in themes.Others)
        {
            ImGui.SameLine();
            var available = themes.IsAvailable(internalName);
            using (ImRaii.Disabled(!available))
            {
                if (ImGui.Button(display + "##copyDesign" + internalName))
                {
                    if (themes.Fetch(internalName) is { } data)
                    {
                        var design = C4tTheme.Apply(config, data);
                        plugin.SaveConfiguration();
                        Profiles.SetColorDesign(design);
                        SetStatus(Loc.T("Setup.DesignCopied", display), false);
                    }
                    else
                    {
                        SetStatus(Loc.T("Setup.DesignCopyFailed", display), true);
                    }
                }
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(available ? Loc.T("Setup.DesignCopyTooltip", display) : Loc.T("Setup.DesignNotLoaded", display));
            }
        }

        ImGui.Spacing();
    }

    private static readonly string[] SlotKeys =
    {
        "Setup.CustomAccent", "Setup.CustomSecond", "Setup.CustomGlow", "Setup.CustomBg",
        "Setup.CustomLogBg", "Setup.CustomInput", "Setup.CustomText", "Setup.CustomMuted",
    };

    private static Vector4[] SwatchesOf(ChatDesign design, Configuration config)
    {
        switch (design)
        {
            case ChatDesign.C4TPurple:
            {
                var p = C4tTheme.Purple;
                return new[] { p.Accent, p.Second, p.Glow, p.Bg, p.LogBg, p.Input, p.Text, p.Muted };
            }

            case ChatDesign.C4TCustom:
                return new[]
                {
                    config.C4tCustomAccent, config.C4tCustomSecond, config.C4tCustomGlow, config.C4tCustomBg,
                    config.C4tCustomLogBg, config.C4tCustomInput, config.C4tCustomText, config.C4tCustomMuted,
                };

            default:
            {
                var accent = config.SendAccentColor with { W = 1f };
                return new[]
                {
                    accent,
                    Vector4.Lerp(accent, Vector4.One, 0.35f) with { W = 1f },
                    Vector4.Lerp(accent, Vector4.One, 0.55f) with { W = 1f },
                    new Vector4(0.075f, 0.082f, 0.106f, 1f),
                    new Vector4(0.02f, 0.02f, 0.025f, 1f),
                    new Vector4(0.11f, 0.125f, 0.157f, 1f),
                    new Vector4(0.894f, 0.906f, 0.933f, 1f),
                    new Vector4(0.518f, 0.545f, 0.604f, 1f),
                };
            }
        }
    }

    private static string Hex(Vector4 c) =>
        $"#{(int)MathF.Round(Math.Clamp(c.X, 0f, 1f) * 255f):X2}{(int)MathF.Round(Math.Clamp(c.Y, 0f, 1f) * 255f):X2}{(int)MathF.Round(Math.Clamp(c.Z, 0f, 1f) * 255f):X2}";

    private static Vector4? ParseHex(string? text)
    {
        text = text?.Trim().TrimStart('#');
        if (text is not { Length: 6 } || !uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var value))
        {
            return null;
        }

        return new Vector4(((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f, 1f);
    }

    private void CopyColor(Vector4 color, string slotKey)
    {
        copiedColor = color with { W = 1f };
        ImGui.SetClipboardText(Hex(color));
        SetStatus(Loc.T("Setup.ColorCopied", Loc.T(slotKey), Hex(color)), false);
    }

    private bool DrawColorRow(ChatDesign design, string title, string description, bool selected, Configuration config, float scale)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var lineHeight = ImGui.GetTextLineHeight();
        var pad = new Vector2(10f, 6f) * scale;
        var height = (lineHeight * 2f) + (pad.Y * 2f) + (2f * scale);
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(width, height);

        var swatches = SwatchesOf(design, config);
        var swatchSize = MathF.Round(lineHeight * 1.05f);
        var swatchGap = 3f * scale;
        var swatchesWidth = (swatches.Length * swatchSize) + ((swatches.Length - 1) * swatchGap);
        var showSwatches = width - swatchesWidth > 200f * scale;
        var sx = showSwatches ? max.X - pad.X - swatchesWidth : max.X;

        var clicked = ImGui.InvisibleButton("##colorRow" + design, new Vector2(MathF.Max(1f, sx - min.X - (4f * scale)), height));
        var hovered = ImGui.IsItemHovered();
        if (hovered && !selected)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var drawList = ImGui.GetWindowDrawList();
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        var frame = ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg];
        var rounding = 8f * scale;
        drawList.AddRectFilled(min, max, U32(selected ? Vector4.Lerp(frame with { W = 0.9f }, accent with { W = 0.9f }, 0.14f) : frame with { W = hovered ? 0.8f : 0.5f }), rounding);
        drawList.AddRect(min, max, U32(selected ? accent : new Vector4(1f, 1f, 1f, hovered ? 0.2f : 0.07f)), rounding, ImDrawFlags.None, (selected ? 1.5f : 1f) * scale);

        var radioCenter = new Vector2(min.X + pad.X + (lineHeight * 0.45f), min.Y + (height / 2f));
        var radius = lineHeight * 0.42f;
        drawList.AddCircle(radioCenter, radius, U32(selected ? accent : new Vector4(1f, 1f, 1f, 0.35f)), 20, 1.5f * scale);
        if (selected)
        {
            drawList.AddCircleFilled(radioCenter, radius * 0.5f, U32(accent), 16);
        }

        var textX = radioCenter.X + radius + (10f * scale);
        var textWidth = sx - (10f * scale) - textX;
        drawList.AddText(new Vector2(textX, min.Y + pad.Y), U32(ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), FitText(title, textWidth));
        drawList.AddText(new Vector2(textX, min.Y + pad.Y + lineHeight + (2f * scale)), U32(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]), FitText(description, textWidth));

        if (showSwatches)
        {
            var sy = min.Y + ((height - swatchSize) / 2f);
            using var rounded = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 4f * scale);
            for (var i = 0; i < swatches.Length; i++)
            {
                ImGui.SetCursorScreenPos(new Vector2(sx + (i * (swatchSize + swatchGap)), sy));
                if (ImGui.ColorButton("##swatch" + design + i, swatches[i] with { W = 1f }, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha, new Vector2(swatchSize, swatchSize)))
                {
                    CopyColor(swatches[i], SlotKeys[i]);
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip($"{Loc.T(SlotKeys[i])}  {Hex(swatches[i])}\n{Loc.T("Setup.SwatchTooltip")}");
                }
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(min.X, max.Y + (5f * scale)));
        ImGui.Dummy(Vector2.Zero);
        return clicked && !selected;
    }

    private void DrawCustomColorEditor(Configuration config, float scale)
    {
        using var indent = ImRaii.PushIndent(14f * scale, false);
        var entries = new (string Key, Func<Vector4> Get, Action<Vector4> Set)[]
        {
            (SlotKeys[0], () => config.C4tCustomAccent, v => config.C4tCustomAccent = v),
            (SlotKeys[1], () => config.C4tCustomSecond, v => config.C4tCustomSecond = v),
            (SlotKeys[2], () => config.C4tCustomGlow, v => config.C4tCustomGlow = v),
            (SlotKeys[3], () => config.C4tCustomBg, v => config.C4tCustomBg = v),
            (SlotKeys[4], () => config.C4tCustomLogBg, v => config.C4tCustomLogBg = v),
            (SlotKeys[5], () => config.C4tCustomInput, v => config.C4tCustomInput = v),
            (SlotKeys[6], () => config.C4tCustomText, v => config.C4tCustomText = v),
            (SlotKeys[7], () => config.C4tCustomMuted, v => config.C4tCustomMuted = v),
        };

        DrawHint(copiedColor is { } held ? Loc.T("Setup.CustomPasteHint", Hex(held)) : Loc.T("Setup.CustomCopyHint"));

        var avail = ImGui.GetContentRegionAvail().X;
        var columns = avail >= 420f * scale ? 2 : 1;
        var columnWidth = avail / columns;
        var startX = ImGui.GetCursorPosX();
        var iconButton = ImGui.GetFrameHeight();
        const ImGuiColorEditFlags flags = ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha | ImGuiColorEditFlags.PickerHueWheel | ImGuiColorEditFlags.NoOptions;
        for (var i = 0; i < entries.Length; i++)
        {
            var (key, get, set) = entries[i];
            if (i % columns != 0)
            {
                ImGui.SameLine(startX + (columnWidth * (i % columns)));
            }

            using var id = ImRaii.PushId(key);
            var color = get();
            using (ImRaii.Disabled(copiedColor == null))
            {
                if (ChatWindow.DrawFlatIconButton("##paste", FontAwesomeIcon.Paste, copiedColor != null ? C4tTheme.ActiveMarkerColor(config) : null, iconButton, 0.75f) && copiedColor is { } paste)
                {
                    set(paste);
                    plugin.SaveConfiguration();
                }
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(copiedColor is { } tip ? Loc.T("Setup.PasteColor", Hex(tip)) : Loc.T("Setup.CustomCopyHint"));
            }

            ImGui.SameLine(0f, 2f * scale);
            var rgb = new Vector3(color.X, color.Y, color.Z);
            if (ImGui.ColorEdit3(Loc.T(key) + "##edit", ref rgb, flags))
            {
                set(new Vector4(rgb, 1f));
                plugin.SaveConfiguration();
            }

            using (var context = ImRaii.ContextPopupItem("##colorContext"))
            {
                if (context.Success)
                {
                    if (ImGui.MenuItem(Loc.T("Setup.CopyColor", Hex(color))))
                    {
                        CopyColor(color, key);
                    }

                    var clipboard = copiedColor ?? ParseHex(ImGui.GetClipboardText());
                    if (ImGui.MenuItem(clipboard is { } c ? Loc.T("Setup.PasteColor", Hex(c)) : Loc.T("Setup.PasteColorEmpty"), string.Empty, false, clipboard != null) && clipboard is { } pasted)
                    {
                        set(pasted);
                        plugin.SaveConfiguration();
                    }
                }
            }
        }

        var corners = config.C4tCustomCorners;
        if (ImGui.Checkbox(Loc.T("Setup.CustomCorners"), ref corners))
        {
            config.C4tCustomCorners = corners;
            plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Setup.CustomCornersTooltip"));
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Setup.CustomLogo"));
        ImGui.SameLine();
        if (DrawSegment(Loc.T("Setup.CustomLogoPurple"), !config.C4tCustomBlueLogo, config))
        {
            config.C4tCustomBlueLogo = false;
            plugin.SaveConfiguration();
        }

        ImGui.SameLine(0f, 4f * scale);
        if (DrawSegment(Loc.T("Setup.CustomLogoBlue"), config.C4tCustomBlueLogo, config))
        {
            config.C4tCustomBlueLogo = true;
            plugin.SaveConfiguration();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Setup.CustomStartFrom"));
        ImGui.SameLine();
        if (ImGui.SmallButton(Loc.T("Setup.ColorC4tDefault") + "##fromPurple"))
        {
            CopyPalette(config, C4tTheme.Purple, false);
        }

        ImGui.SameLine();
        if (ImGui.SmallButton(Loc.T("Setup.CustomFromBlue") + "##fromBlue"))
        {
            CopyPalette(config, C4tTheme.Blue, true);
        }

        ImGui.Spacing();
    }

    private void CopyPalette(Configuration config, C4tTheme.Palette palette, bool blueLogo)
    {
        config.C4tCustomBg = palette.Bg;
        config.C4tCustomLogBg = palette.LogBg;
        config.C4tCustomAccent = palette.Accent;
        config.C4tCustomGlow = palette.Glow;
        config.C4tCustomSecond = palette.Second;
        config.C4tCustomText = palette.Text;
        config.C4tCustomMuted = palette.Muted;
        config.C4tCustomInput = palette.Input;
        config.C4tCustomBlueLogo = blueLogo;
        plugin.SaveConfiguration();
    }

    private void DrawModeCards(Configuration config, float scale)
    {
        var spacing = 10f * scale;
        var avail = ImGui.GetContentRegionAvail().X;
        var columns = avail >= 720f * scale ? 4 : avail >= 380f * scale ? 2 : 1;
        var stacked = columns == 1;
        var width = MathF.Floor((avail - (spacing * (columns - 1))) / columns);
        var height = (stacked ? 118f : 168f) * scale;

        var activeProfile = Profiles.ActiveProfile;
        var customDesc = activeProfile != null
            ? Loc.T("Setup.CustomActive", activeProfile.Name)
            : config.Profiles.Count > 0
                ? Loc.T("Setup.CustomCount", config.Profiles.Count)
                : Loc.T("Setup.CustomDesc");

        var cards = new (string Id, PreviewKind Kind, string Title, string Desc, SetupMode Mode)[]
        {
            ("classic", PreviewKind.Classic, Loc.T("Setup.Classic"), Loc.T("Setup.ClassicDesc"), SetupMode.Classic),
            ("modern", PreviewKind.Messenger, Loc.T("Setup.Modern"), Loc.T("Setup.ModernDesc"), SetupMode.Modern),
            ("minimal", PreviewKind.Minimal, Loc.T("Setup.Minimal"), Loc.T("Setup.MinimalDesc"), SetupMode.Minimal),
            ("custom", PreviewKind.Custom, Loc.T("Setup.Custom"), customDesc, SetupMode.Custom),
        };

        for (var i = 0; i < cards.Length; i++)
        {
            var (id, kind, title, desc, mode) = cards[i];
            if (i % columns != 0)
            {
                ImGui.SameLine(0f, spacing);
            }

            if (!DrawCard(id, kind, title, desc, new Vector2(width, height), config.SetupMode == mode, config, stacked))
            {
                continue;
            }

            switch (mode)
            {
                case SetupMode.Classic:
                    Profiles.UseDesign(ChatLayout.Classic);
                    break;
                case SetupMode.Modern:
                    Profiles.UseDesign(ChatLayout.Modern);
                    break;
                case SetupMode.Minimal:
                    Profiles.UseDesign(ChatLayout.Minimal);
                    break;
                default:
                    ActivateCustom(config);
                    break;
            }
        }
    }

    private void ActivateCustom(Configuration config)
    {
        if (config.SetupMode == SetupMode.Custom && Profiles.ActiveProfile != null)
        {
            return;
        }

        var target = config.Profiles.FirstOrDefault(p => p.Id == config.ActiveProfileId) ?? config.Profiles.FirstOrDefault();
        if (target == null)
        {
            target = Profiles.Create(Loc.T("Setup.DefaultProfileName"));
            SetStatus(Loc.T("Setup.FirstProfileCreated", target.Name), false);
        }

        Profiles.Activate(target);
    }

    private bool DrawCard(string id, PreviewKind kind, string title, string description, Vector2 size, bool selected, Configuration config, bool compact)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var clicked = ImGui.InvisibleButton("##setupCard" + id, size);
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var drawList = ImGui.GetWindowDrawList();
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        var rounding = 10f * scale;
        var style = ImGui.GetStyle();
        var frame = style.Colors[(int)ImGuiCol.FrameBg];

        drawList.AddRectFilled(min, max, ImGui.GetColorU32(selected ? Vector4.Lerp(frame with { W = 0.9f }, accent with { W = 0.9f }, 0.14f) : frame with { W = hovered ? 0.85f : 0.6f }), rounding);
        drawList.AddRect(min, max, ImGui.GetColorU32(selected ? accent : new Vector4(1f, 1f, 1f, hovered ? 0.22f : 0.08f)), rounding, ImDrawFlags.None, (selected ? 2f : 1f) * scale);

        var pad = 10f * scale;
        Vector2 previewMin;
        Vector2 previewMax;
        if (compact)
        {
            previewMin = min + new Vector2(pad, pad);
            previewMax = new Vector2(min.X + MathF.Min(150f * scale, size.X * 0.4f), max.Y - pad);
        }
        else
        {
            previewMin = min + new Vector2(pad, pad);
            previewMax = new Vector2(max.X - pad, min.Y + (size.Y * 0.52f));
        }

        drawList.PushClipRect(previewMin, previewMax, true);
        DrawPreview(drawList, kind, previewMin, previewMax, accent);
        drawList.PopClipRect();

        var textX = compact ? previewMax.X + pad : min.X + pad;
        var textY = compact ? min.Y + pad : previewMax.Y + (8f * scale);
        var textWidth = max.X - pad - textX;
        drawList.AddText(new Vector2(textX, textY), ImGui.GetColorU32(ImGuiCol.Text), title);

        if (selected)
        {
            var check = FontAwesomeIcon.CheckCircle.ToIconString();
            Vector2 checkSize;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                checkSize = ImGui.CalcTextSize(check);
            }

            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize(), new Vector2(max.X - pad - checkSize.X, textY), ImGui.GetColorU32(accent), check);
        }

        var lineHeight = ImGui.GetTextLineHeight();
        var descY = textY + lineHeight + (4f * scale);
        var muted = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        foreach (var line in Wrap(description, textWidth))
        {
            if (descY + lineHeight > max.Y - (4f * scale))
            {
                break;
            }

            drawList.AddText(new Vector2(textX, descY), muted, line);
            descY += lineHeight;
        }

        return clicked;
    }

    private static uint U32(Vector4 color) => ImGui.GetColorU32(color);

    private static void Bar(ImDrawListPtr drawList, Vector2 pos, float width, Vector4 color, float thickness)
    {
        drawList.AddRectFilled(pos, pos + new Vector2(width, thickness), U32(color), thickness / 2f);
    }

    private static void DrawPreview(ImDrawListPtr drawList, PreviewKind kind, Vector2 min, Vector2 max, Vector4 accent)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var size = max - min;
        var line = new Vector4(1f, 1f, 1f, 0.2f);
        var lineSoft = new Vector4(1f, 1f, 1f, 0.1f);
        var t = MathF.Max(2f, 2.5f * scale);

        switch (kind)
        {
            case PreviewKind.Custom:
            {
                var cardSize = new Vector2(size.X * 0.56f, size.Y * 0.62f);
                for (var i = 2; i >= 0; i--)
                {
                    var offset = new Vector2(i * size.X * 0.12f, i * size.Y * 0.1f);
                    var cMin = min + new Vector2(size.X * 0.08f, size.Y * 0.06f) + offset;
                    var cMax = cMin + cardSize;
                    var fill = i == 0 ? accent with { W = 0.3f } : new Vector4(0.2f, 0.22f, 0.28f, 0.85f - (i * 0.2f));
                    drawList.AddRectFilled(cMin, cMax, U32(fill), 6f * scale);
                    drawList.AddRect(cMin, cMax, U32(i == 0 ? accent with { W = 0.8f } : line), 6f * scale);
                    if (i == 0)
                    {
                        var icon = FontAwesomeIcon.UserCog.ToIconString();
                        var iconSize = ImGui.GetFontSize() * 1.1f;
                        drawList.AddText(UiBuilder.IconFont, iconSize, cMin + new Vector2(8f * scale, (cardSize.Y - iconSize) * 0.5f), U32(Vector4.One), icon);
                        Bar(drawList, cMin + new Vector2(iconSize + (16f * scale), cardSize.Y * 0.36f), cardSize.X - iconSize - (26f * scale), line, t);
                        Bar(drawList, cMin + new Vector2(iconSize + (16f * scale), cardSize.Y * 0.6f), cardSize.X * 0.4f, lineSoft, t);
                    }
                }

                return;
            }

            case PreviewKind.Classic:
            {
                drawList.AddRectFilled(min, max, U32(new Vector4(0.1f, 0.1f, 0.1f, 1f)));
                var tabH = size.Y * 0.17f;
                var x = min.X + (6f * scale);
                var tabY = min.Y + (4f * scale);
                float[] widths = { 0.2f, 0.16f, 0.18f };
                for (var i = 0; i < widths.Length; i++)
                {
                    var w = size.X * widths[i];
                    var tMin = new Vector2(x, tabY);
                    var tMax = new Vector2(x + w, tabY + tabH);
                    if (i == 0)
                    {
                        drawList.AddRectFilled(tMin, tMax, U32(accent with { W = 0.22f }), 2f * scale, ImDrawFlags.RoundCornersTop);
                        drawList.AddRectFilled(new Vector2(tMin.X, tMax.Y - (2f * scale)), tMax, U32(accent));
                    }

                    Bar(drawList, tMin + new Vector2(w * 0.2f, (tabH - t) / 2f), w * 0.6f, i == 0 ? Vector4.One with { W = 0.8f } : line, t);
                    x += w + (1f * scale);
                }

                var inputH = size.Y * 0.18f;
                var logMin = new Vector2(min.X, tabY + tabH + (4f * scale));
                var logMax = new Vector2(max.X, max.Y - inputH - (8f * scale));
                drawList.AddRectFilled(logMin, logMax, U32(new Vector4(0f, 0f, 0f, 0.6f)));
                drawList.AddLine(new Vector2(min.X, logMin.Y), new Vector2(max.X, logMin.Y), U32(line));
                drawList.AddLine(new Vector2(min.X, logMax.Y), new Vector2(max.X, logMax.Y), U32(line));
                var rowStep = (logMax.Y - logMin.Y) / 5f;
                float[] lengths = { 0.72f, 0.5f, 0.64f, 0.4f };
                for (var r = 0; r < 4; r++)
                {
                    var y = logMin.Y + (rowStep * (r + 0.75f));
                    var lx = logMin.X + (8f * scale);
                    Bar(drawList, new Vector2(lx, y), (logMax.X - lx) * 0.14f, accent with { W = 0.7f }, t);
                    Bar(drawList, new Vector2(lx + ((logMax.X - lx) * 0.18f), y), (logMax.X - lx) * (lengths[r] - 0.18f), line, t);
                }

                var inMin = new Vector2(min.X + (6f * scale), max.Y - inputH - (4f * scale));
                var inMax = new Vector2(max.X - (6f * scale) - (inputH * 1.4f), max.Y - (4f * scale));
                drawList.AddRectFilled(inMin, inMax, U32(new Vector4(0.2f, 0.2f, 0.2f, 1f)), 2f * scale);
                drawList.AddRectFilled(new Vector2(inMax.X + (4f * scale), inMin.Y), new Vector2(max.X - (6f * scale), inMax.Y), U32(accent with { W = 0.25f }), 2f * scale);
                return;
            }
        }

        var r8 = 8f * scale;
        var capsuleH = size.Y * 0.17f;
        if (kind == PreviewKind.Minimal)
        {
            drawList.AddRectFilled(min, max, U32(new Vector4(0.063f, 0.067f, 0.082f, 1f)), 4f * scale);
            var tx = min.X + (6f * scale);
            var tabY = min.Y + (5f * scale);
            float[] tabWidths = { 0.14f, 0.11f, 0.13f, 0.1f };
            for (var i = 0; i < tabWidths.Length; i++)
            {
                var w = size.X * tabWidths[i];
                Bar(drawList, new Vector2(tx, tabY), w, i == 0 ? Vector4.One with { W = 0.85f } : lineSoft with { W = 0.22f }, t);
                if (i == 0)
                {
                    drawList.AddRectFilled(new Vector2(tx, tabY + (5f * scale)), new Vector2(tx + w, tabY + (6.5f * scale)), U32(accent));
                }

                tx += w + (7f * scale);
            }

            for (var i = 0; i < 3; i++)
            {
                drawList.AddCircleFilled(new Vector2(max.X - (7f * scale) - (i * 4f * scale), tabY + (1f * scale)), 1.2f * scale, U32(line));
            }

            var topLine = tabY + (9f * scale);
            drawList.AddLine(new Vector2(min.X, topLine), new Vector2(max.X, topLine), U32(new Vector4(1f, 1f, 1f, 0.08f)));
            var inputH = MathF.Max(6f * scale, size.Y * 0.11f);
            var bottomLine = max.Y - inputH - (6f * scale);
            drawList.AddRectFilled(new Vector2(min.X, topLine + 1f), new Vector2(max.X, bottomLine), U32(new Vector4(0.04f, 0.043f, 0.055f, 1f)));
            Vector4[] channels = { new(0.95f, 0.95f, 0.95f, 1f), new(0.55f, 0.88f, 0.6f, 1f), new(1f, 0.6f, 0.85f, 1f), new(0.6f, 0.8f, 1f, 1f), new(1f, 0.85f, 0.5f, 1f) };
            float[] lengths = { 0.62f, 0.8f, 0.45f, 0.72f, 0.55f, 0.84f, 0.38f };
            var thin = MathF.Max(1.5f, 1.6f * scale);
            var step = 4.2f * scale;
            var row = 0;
            for (var y = topLine + (4f * scale); y + thin < bottomLine - (2f * scale); y += step)
            {
                var lx = min.X + (5f * scale);
                Bar(drawList, new Vector2(lx, y), size.X * 0.08f, channels[row % channels.Length] with { W = 0.75f }, thin);
                Bar(drawList, new Vector2(lx + (size.X * 0.1f), y), (max.X - lx - (size.X * 0.1f) - (5f * scale)) * lengths[row % lengths.Length], line with { W = 0.28f }, thin);
                row++;
            }

            drawList.AddLine(new Vector2(min.X, bottomLine), new Vector2(max.X, bottomLine), U32(new Vector4(1f, 1f, 1f, 0.08f)));
            var inMin = new Vector2(min.X + (4f * scale), bottomLine + (3f * scale));
            var inMax = new Vector2(max.X - (4f * scale), inMin.Y + inputH);
            drawList.AddRectFilled(inMin, inMax, U32(new Vector4(1f, 1f, 1f, 0.05f)), 2f * scale);
            Bar(drawList, inMin + new Vector2(4f * scale, (inputH - t) / 2f), size.X * 0.06f, accent with { W = 0.8f }, t);
            drawList.AddRectFilled(new Vector2(inMax.X - (inputH * 0.9f), inMin.Y + (inputH * 0.25f)), new Vector2(inMax.X - (inputH * 0.3f), inMax.Y - (inputH * 0.25f)), U32(accent with { W = 0.85f }), 1f * scale);
            return;
        }

        drawList.AddRectFilled(min, max, U32(new Vector4(0.075f, 0.082f, 0.106f, 1f)), r8);
        drawList.AddRect(min, max, U32(new Vector4(1f, 1f, 1f, 0.1f)), r8);

        if (kind == PreviewKind.Messenger)
        {
            var sideW = size.X * 0.26f;
            drawList.AddRectFilled(min, new Vector2(min.X + sideW, max.Y), U32(new Vector4(0.047f, 0.055f, 0.075f, 1f)), r8, ImDrawFlags.RoundCornersLeft);
            drawList.AddCircleFilled(new Vector2(min.X + (8f * scale), min.Y + (8f * scale)), 2.5f * scale, U32(accent));
            Bar(drawList, new Vector2(min.X + (14f * scale), min.Y + (7f * scale)), sideW * 0.4f, line, t);
            var rowH = size.Y * 0.13f;
            for (var i = 0; i < 4; i++)
            {
                var rMin = new Vector2(min.X + (3f * scale), min.Y + (16f * scale) + (i * (rowH + (2f * scale))));
                var rMax = new Vector2(min.X + sideW - (3f * scale), rMin.Y + rowH);
                if (i == 0)
                {
                    drawList.AddRectFilled(rMin, rMax, U32(accent with { W = 0.25f }), 3f * scale);
                    drawList.AddRectFilled(rMin + new Vector2(0f, rowH * 0.25f), new Vector2(rMin.X + (2f * scale), rMax.Y - (rowH * 0.25f)), U32(accent));
                }

                if (i == 3)
                {
                    drawList.AddCircleFilled(new Vector2(rMin.X + (6f * scale), rMin.Y + (rowH / 2f)), rowH * 0.32f, U32(new Vector4(1f, 0.6f, 0.85f, 0.6f)));
                }
                else
                {
                    drawList.AddRectFilled(new Vector2(rMin.X + (4f * scale), rMin.Y + (rowH * 0.3f)), new Vector2(rMin.X + (8f * scale), rMax.Y - (rowH * 0.3f)), U32(i == 0 ? accent : line), 1f * scale);
                }

                Bar(drawList, new Vector2(rMin.X + (12f * scale), rMin.Y + ((rowH - t) / 2f)), (rMax.X - rMin.X) * 0.45f, i == 0 ? Vector4.One with { W = 0.8f } : line, t);
            }

            var mainX = min.X + sideW + (6f * scale);
            var mainW = max.X - mainX - (6f * scale);
            Bar(drawList, new Vector2(mainX, min.Y + (7f * scale)), mainW * 0.35f, Vector4.One with { W = 0.75f }, t * 1.2f);
            for (var i = 0; i < 3; i++)
            {
                drawList.AddCircleFilled(new Vector2(max.X - (8f * scale) - (i * 8f * scale), min.Y + (8f * scale)), 2f * scale, U32(line));
            }

            var msgTop = min.Y + (18f * scale);
            var avatarR = size.Y * 0.07f;
            Vector4[] colors = { new(0.6f, 0.8f, 1f, 1f), new(1f, 0.6f, 0.85f, 1f) };
            for (var m = 0; m < 2; m++)
            {
                var y = msgTop + (m * size.Y * 0.27f);
                drawList.AddCircleFilled(new Vector2(mainX + avatarR, y + avatarR), avatarR, U32(colors[m] with { W = 0.55f }));
                Bar(drawList, new Vector2(mainX + (avatarR * 2f) + (5f * scale), y + (1f * scale)), mainW * 0.22f, colors[m] with { W = 0.85f }, t);
                Bar(drawList, new Vector2(mainX + (avatarR * 2f) + (5f * scale), y + (avatarR * 1.2f)), mainW * (m == 0 ? 0.6f : 0.45f), line, t);
            }

            var cMin = new Vector2(mainX, max.Y - capsuleH - (5f * scale));
            var cMax = new Vector2(max.X - (6f * scale), max.Y - (5f * scale));
            drawList.AddRectFilled(cMin, cMax, U32(new Vector4(0.11f, 0.125f, 0.157f, 1f)), capsuleH / 2f);
            drawList.AddCircleFilled(new Vector2(cMax.X - (capsuleH / 2f), cMin.Y + (capsuleH / 2f)), (capsuleH / 2f) - (2f * scale), U32(accent with { W = 0.9f }));
            return;
        }
    }

    private void DrawActiveProfilePanel(Configuration config, ChatProfile active, float scale)
    {
        var now = Environment.TickCount64;
        if (now >= nextDirtyCheck)
        {
            activeDirty = Profiles.HasUnsavedChanges(active);
            nextDirtyCheck = now + 1000;
        }

        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        using (ImRaii.PushColor(ImGuiCol.Text, accent))
        {
            ImGui.TextUnformatted(Loc.T("Setup.ActiveProfile", active.Name));
        }

        ImGui.SameLine();
        if (activeDirty)
        {
            ImGui.TextColored(new Vector4(1f, 0.78f, 0.3f, 1f), Loc.T("Setup.Unsaved"));
            ImGui.SameLine();
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Setup.SaveNow")))
            {
                Profiles.SaveActive();
                activeDirty = false;
                SetStatus(Loc.T("Setup.Saved", active.Name), false);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Setup.SaveNowTooltip"));
            }
        }
        else
        {
            ImGui.TextDisabled(Loc.T("Setup.UpToDate"));
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Setup.ProfileStyle"));
        ImGui.SameLine();
        var first = true;
        foreach (var layout in new[] { ChatLayout.Classic, ChatLayout.Modern, ChatLayout.Minimal })
        {
            if (!first)
            {
                ImGui.SameLine(0f, 4f * scale);
            }

            first = false;
            if (DrawSegment(LayoutName(layout), config.Layout == layout, config))
            {
                Profiles.SetLayout(layout);
            }
        }
    }

    private static bool DrawSegment(string label, bool selected, Configuration config)
    {
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        using var color = ImRaii.PushColor(ImGuiCol.Button, selected ? accent with { W = 0.45f } : new Vector4(1f, 1f, 1f, 0.06f))
            .Push(ImGuiCol.ButtonHovered, selected ? accent with { W = 0.55f } : accent with { W = 0.22f })
            .Push(ImGuiCol.ButtonActive, accent with { W = 0.6f });
        using var rounding = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, ImGui.GetFrameHeight() * 0.5f);
        return ImGui.Button(label + "##seg" + label, new Vector2(ImGui.CalcTextSize(label).X + (ImGui.GetStyle().FramePadding.X * 4f), 0f)) && !selected;
    }

    private void DrawProfileSection(Configuration config, float scale)
    {
        ImGui.TextUnformatted(Loc.T("Setup.ProfilesHeader", config.Profiles.Count));
        DrawHint(Loc.T("Setup.ProfilesHint"));
        ImGui.Spacing();

        var buttonText = Loc.T("Setup.SaveAsNew");
        var pasteText = Loc.T("Setup.Paste");
        var buttonsWidth = ImGui.CalcTextSize(buttonText).X + ImGui.CalcTextSize(pasteText).X + (ImGui.GetFrameHeight() * 2f) + (ImGui.GetStyle().FramePadding.X * 4f) + (ImGui.GetStyle().ItemSpacing.X * 3f);
        ImGui.SetNextItemWidth(MathF.Max(120f * scale, ImGui.GetContentRegionAvail().X - buttonsWidth));
        var enter = ImGui.InputTextWithHint("##newProfileName", Loc.T("Setup.NewNameHint"), ref newProfileName, 48, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, buttonText) || enter)
        {
            var profile = Profiles.Create(newProfileName);
            newProfileName = string.Empty;
            SetStatus(Loc.T("Setup.Created", profile.Name), false);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Setup.SaveAsNewTooltip"));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Paste, pasteText))
        {
            var imported = Profiles.ImportShared(ImGui.GetClipboardText() ?? string.Empty);
            if (imported != null)
            {
                SetStatus(Loc.T("Setup.Imported", imported.Name), false);
            }
            else
            {
                SetStatus(Loc.T("Setup.ImportInvalid"), true);
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Setup.PasteTooltip"));
        }

        ImGui.Spacing();

        if (config.Profiles.Count == 0)
        {
            DrawHint(Loc.T("Setup.NoProfiles"));
            return;
        }

        if (pendingDeleteId != null && Environment.TickCount64 > pendingDeleteUntil)
        {
            pendingDeleteId = null;
        }

        var activeProfile = Profiles.ActiveProfile;
        foreach (var profile in config.Profiles.ToArray())
        {
            DrawProfileRow(config, profile, profile == activeProfile, scale);
        }
    }

    private void DrawProfileRow(Configuration config, ChatProfile profile, bool active, float scale)
    {
        var accent = C4tTheme.ActiveMarkerColor(config) with { W = 1f };
        var drawList = ImGui.GetWindowDrawList();
        var lineHeight = ImGui.GetTextLineHeight();
        var pad = new Vector2(10f, 7f) * scale;
        var rowHeight = MathF.Max(ImGui.GetFrameHeight(), lineHeight * 2f + (2f * scale)) + (pad.Y * 2f);
        var min = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var max = min + new Vector2(width, rowHeight);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max);
        var rounding = 8f * scale;

        var frame = ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg];
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(active ? Vector4.Lerp(frame with { W = 0.85f }, accent with { W = 0.85f }, 0.12f) : frame with { W = hovered ? 0.75f : 0.5f }), rounding);
        if (active)
        {
            drawList.AddRect(min, max, ImGui.GetColorU32(accent with { W = 0.7f }), rounding, ImDrawFlags.None, 1.5f * scale);
        }

        var iconButton = ImGui.GetFrameHeight();
        var gap = 2f * scale;
        var buttonCount = 6;
        var activateText = Loc.T("Setup.Activate");
        var activateWidth = active ? 0f : ImGui.CalcTextSize(activateText).X + (ImGui.GetStyle().FramePadding.X * 2f) + (8f * scale);
        var actionsWidth = (iconButton * buttonCount) + (gap * (buttonCount - 1)) + activateWidth;
        var textMaxX = max.X - pad.X - actionsWidth - (8f * scale);

        var textPos = min + pad;
        if (renamingId == profile.Id)
        {
            ImGui.SetCursorScreenPos(new Vector2(textPos.X, min.Y + ((rowHeight - ImGui.GetFrameHeight()) / 2f)));
            if (focusRename)
            {
                ImGui.SetKeyboardFocusHere();
                focusRename = false;
            }

            ImGui.SetNextItemWidth(MathF.Max(80f * scale, textMaxX - textPos.X - ((iconButton + gap) * 2f)));
            var commit = ImGui.InputText("##renameProfile", ref renameText, 48, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.SameLine(0f, gap);
            commit |= ChatWindow.DrawFlatIconButton("##renameOk", FontAwesomeIcon.Check, accent, iconButton, 0.8f);
            ImGui.SameLine(0f, gap);
            if (ChatWindow.DrawFlatIconButton("##renameCancel", FontAwesomeIcon.Times, null, iconButton, 0.8f) || ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                renamingId = null;
            }
            else if (commit)
            {
                Profiles.Rename(profile, renameText);
                renamingId = null;
            }
        }
        else
        {
            var name = FitText(profile.Name, textMaxX - textPos.X - (active ? ImGui.CalcTextSize(Loc.T("Setup.ActiveBadge")).X + (20f * scale) : 0f));
            drawList.AddText(textPos, ImGui.GetColorU32(ImGuiCol.Text), name);
            if (active)
            {
                var badge = Loc.T("Setup.ActiveBadge");
                var badgeSize = ImGui.CalcTextSize(badge) * 0.85f;
                var bMin = new Vector2(textPos.X + ImGui.CalcTextSize(name).X + (8f * scale), textPos.Y + ((lineHeight - badgeSize.Y - (2f * scale)) / 2f));
                var bMax = bMin + badgeSize + new Vector2(10f * scale, 2f * scale);
                drawList.AddRectFilled(bMin, bMax, ImGui.GetColorU32(accent), (bMax.Y - bMin.Y) / 2f);
                drawList.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 0.85f, bMin + new Vector2(5f * scale, 1f * scale), ImGui.GetColorU32(ModernStyle.InkOn(accent)), badge);
            }

            var layout = active ? config.Layout : ProfileService.LayoutOf(profile);
            var tabs = active ? config.ChatTabs.Count : ProfileService.TabCountOf(profile);
            var meta = Loc.T("Setup.Meta",
                LayoutName(layout),
                tabs,
                profile.SavedAt.ToString("g", Loc.Culture));
            drawList.AddText(textPos + new Vector2(0f, lineHeight + (2f * scale)), ImGui.GetColorU32(ImGuiCol.TextDisabled), FitText(meta, textMaxX - textPos.X));
        }

        var buttonY = min.Y + ((rowHeight - iconButton) / 2f);
        var bx = max.X - pad.X - actionsWidth;
        using var id = ImRaii.PushId(profile.Id.ToString());

        if (!active)
        {
            ImGui.SetCursorScreenPos(new Vector2(bx, buttonY));
            using (ImRaii.PushColor(ImGuiCol.Button, accent with { W = 0.3f })
                       .Push(ImGuiCol.ButtonHovered, accent with { W = 0.5f })
                       .Push(ImGuiCol.ButtonActive, accent with { W = 0.65f }))
            using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, iconButton * 0.5f))
            {
                if (ImGui.Button(activateText, new Vector2(activateWidth - (8f * scale), iconButton)))
                {
                    Profiles.Activate(profile);
                    SetStatus(Loc.T("Setup.Activated", profile.Name), false);
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Setup.ActivateTooltip"));
            }

            bx += activateWidth;
        }

        var index = config.Profiles.IndexOf(profile);
        if (IconAction(ref bx, buttonY, "##up", FontAwesomeIcon.ArrowUp, null, Loc.T("Setup.MoveUp"), index > 0))
        {
            Profiles.Move(profile, -1);
        }

        if (IconAction(ref bx, buttonY, "##down", FontAwesomeIcon.ArrowDown, null, Loc.T("Setup.MoveDown"), index < config.Profiles.Count - 1))
        {
            Profiles.Move(profile, 1);
        }

        if (IconAction(ref bx, buttonY, "##rename", FontAwesomeIcon.Pen, null, Loc.T("Setup.Rename"), true))
        {
            renamingId = profile.Id;
            renameText = profile.Name;
            focusRename = true;
        }

        if (IconAction(ref bx, buttonY, "##duplicate", FontAwesomeIcon.Copy, null, Loc.T("Setup.Duplicate"), true))
        {
            var copy = Profiles.Duplicate(profile);
            SetStatus(Loc.T("Setup.Created", copy.Name), false);
        }

        if (IconAction(ref bx, buttonY, "##share", FontAwesomeIcon.ShareAlt, null, Loc.T("Setup.Share"), true))
        {
            ImGui.SetClipboardText(Profiles.Share(profile));
            SetStatus(Loc.T("Setup.Shared", profile.Name), false);
        }

        var confirming = pendingDeleteId == profile.Id;
        if (IconAction(ref bx, buttonY, "##delete", confirming ? FontAwesomeIcon.Check : FontAwesomeIcon.Trash, confirming ? new Vector4(1f, 0.4f, 0.4f, 1f) : null, confirming ? Loc.T("Setup.DeleteConfirm") : Loc.T("Setup.Delete"), true))
        {
            if (confirming)
            {
                Profiles.Delete(profile);
                pendingDeleteId = null;
                SetStatus(Loc.T("Setup.Deleted", profile.Name), false);
            }
            else
            {
                pendingDeleteId = profile.Id;
                pendingDeleteUntil = Environment.TickCount64 + 4000;
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(min.X, max.Y + (6f * scale)));
        ImGui.Dummy(new Vector2(1f, 0f));
    }

    private static bool IconAction(ref float x, float y, string id, FontAwesomeIcon icon, Vector4? color, string tooltip, bool enabled)
    {
        var size = ImGui.GetFrameHeight();
        ImGui.SetCursorScreenPos(new Vector2(x, y));
        bool pressed;
        using (ImRaii.Disabled(!enabled))
        {
            pressed = ChatWindow.DrawFlatIconButton(id, icon, color, size, 0.8f);
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(tooltip);
        }

        x += size + (2f * ImGuiHelpers.GlobalScale);
        return pressed && enabled;
    }

    private void DrawStatus()
    {
        if (status == null)
        {
            return;
        }

        if (Environment.TickCount64 > statusUntil)
        {
            status = null;
            return;
        }

        ImGui.Spacing();
        using (ImRaii.PushColor(ImGuiCol.Text, statusError ? new Vector4(1f, 0.45f, 0.45f, 1f) : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped(status);
        }
    }

    private void SetStatus(string message, bool isError)
    {
        status = message;
        statusError = isError;
        statusUntil = Environment.TickCount64 + 6000;
    }

    private static void DrawHint(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped(text);
        }
    }

    private static string FitText(string text, float width)
    {
        if (width <= 0f || ImGui.CalcTextSize(text).X <= width)
        {
            return text;
        }

        const string ellipsis = "...";
        var end = text.Length;
        while (end > 0 && ImGui.CalcTextSize(text[..end] + ellipsis).X > width)
        {
            end--;
        }

        return text[..end] + ellipsis;
    }

    private static System.Collections.Generic.List<string> Wrap(string text, float width)
    {
        var lines = new System.Collections.Generic.List<string>();
        var current = string.Empty;
        foreach (var word in text.Split(' '))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (ImGui.CalcTextSize(candidate).X <= width || current.Length == 0)
            {
                current = candidate;
                continue;
            }

            lines.Add(current);
            current = word;
        }

        if (current.Length > 0)
        {
            lines.Add(current);
        }

        return lines;
    }

    private void DrawTestSection(float scale)
    {
        var tests = plugin.TestMessages;
        ImGui.TextUnformatted(Loc.T("Test.Header"));
        DrawHint(Loc.T("Test.Hint"));
        ImGui.Spacing();

        var buttons = new (string Key, FontAwesomeIcon Icon, TestMessageKind Kind)[]
        {
            ("Test.WhisperIn", FontAwesomeIcon.CommentDots, TestMessageKind.WhisperIncoming),
            ("Test.WhisperOut", FontAwesomeIcon.Reply, TestMessageKind.WhisperOutgoing),
            ("Test.Mention", FontAwesomeIcon.At, TestMessageKind.Mention),
            ("Test.Say", FontAwesomeIcon.Comment, TestMessageKind.Say),
            ("Test.OwnSay", FontAwesomeIcon.User, TestMessageKind.OwnSay),
            ("Test.Party", FontAwesomeIcon.Users, TestMessageKind.Party),
            ("Test.FreeCompany", FontAwesomeIcon.Shield, TestMessageKind.FreeCompany),
            ("Test.Linkshell", FontAwesomeIcon.Link, TestMessageKind.Linkshell),
            ("Test.CrossWorldLinkshell", FontAwesomeIcon.GlobeEurope, TestMessageKind.CrossWorldLinkshell),
            ("Test.Emote", FontAwesomeIcon.TheaterMasks, TestMessageKind.Emote),
            ("Test.Yell", FontAwesomeIcon.Bullhorn, TestMessageKind.Yell),
        };

        var first = true;
        foreach (var (key, icon, kind) in buttons)
        {
            if (WrappedIconButton(icon, Loc.T(key), ref first))
            {
                tests.Send(kind);
            }
        }

        ImGui.Spacing();
        first = true;
        using (ImRaii.Disabled(tests.ConversationRunning))
        {
            if (WrappedIconButton(FontAwesomeIcon.Play, Loc.T("Test.Conversation"), ref first))
            {
                tests.PlayConversation();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(Loc.T("Test.ConversationTooltip"));
        }

        if (WrappedIconButton(FontAwesomeIcon.Trash, Loc.T("Test.Clear"), ref first))
        {
            var removed = tests.Clear();
            SetStatus(Loc.T("Test.Cleared", removed), false);
        }

        var auto = tests.AutoMode;
        if (ImGui.Checkbox(Loc.T("Test.Auto"), ref auto))
        {
            tests.SetAutoMode(auto);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Test.AutoTooltip"));
        }
    }

    private static bool WrappedIconButton(FontAwesomeIcon icon, string label, ref bool first)
    {
        float iconWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            iconWidth = ImGui.CalcTextSize(icon.ToIconString()).X;
        }

        var style = ImGui.GetStyle();
        var width = iconWidth + ImGui.CalcTextSize(label).X + (style.FramePadding.X * 2f) + style.ItemInnerSpacing.X;
        if (!first)
        {
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X < width)
            {
                ImGui.NewLine();
            }
        }

        first = false;
        return ImGuiComponents.IconButtonWithText(icon, label);
    }
}
