using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace C4TWardrobe.Windows;

internal enum ChangelogKind
{
    Text,
    Heading,
    Bullet,
    Image,
    Link,
}

internal sealed record ChangelogBlock(ChangelogKind Kind, string En, string? De = null, string? Target = null)
{
    public string Text => De != null && Loc.Culture.TwoLetterISOLanguageName == "de" ? De : En;
}

internal sealed record ChangelogEntry(string Version, string Date, string Title, params ChangelogBlock[] Blocks);

internal static class Cl
{
    public static ChangelogBlock Text(string en, string? de = null) => new(ChangelogKind.Text, en, de);

    public static ChangelogBlock Heading(string en, string? de = null, string? icon = null) => new(ChangelogKind.Heading, en, de, icon);

    public static ChangelogBlock Bullet(string en, string? de = null) => new(ChangelogKind.Bullet, en, de);

    public static ChangelogBlock Image(string file, string? captionEn = null, string? captionDe = null) => new(ChangelogKind.Image, captionEn ?? string.Empty, captionDe, file);

    public static ChangelogBlock Link(string target, string en, string? de = null) => new(ChangelogKind.Link, en, de, target);
}

internal sealed class ChangelogWindow : Window, IDisposable
{
    private const string QueueTag = "C4T.ChangelogQueue";

    private static readonly Vector4 Bg = Rgb(0x10, 0x09, 0x1B);
    private static readonly Vector4 Card = Rgb(0x1A, 0x10, 0x2B);
    private static readonly Vector4 Accent = Rgb(0xB0, 0x26, 0xFF);
    private static readonly Vector4 Glow = Rgb(0xD6, 0x5C, 0xFF);
    private static readonly Vector4 Second = Rgb(0xFF, 0x3E, 0xC8);
    private static readonly Vector4 TextColor = Rgb(0xF1, 0xE8, 0xFF);
    private static readonly Vector4 Muted = Rgb(0xA0, 0x8C, 0xBF);

    private readonly IDalamudPluginInterface pi;
    private readonly string pluginName;
    private readonly string queueKey;
    private readonly IReadOnlyList<ChangelogEntry> entries;
    private readonly ITextureProvider textures;
    private readonly string assetFolder;
    private readonly Func<string, bool>? openTarget;
    private readonly List<string> queue;
    private bool[] open = Array.Empty<bool>();
    private bool fromUpdate;
    private bool waiting;
    private Action? onShown;
    private int styleCount;
    private int colorCount;

    public ChangelogWindow(IDalamudPluginInterface pi, string pluginName, IReadOnlyList<ChangelogEntry> entries, ITextureProvider textures, Func<string, bool>? openTarget)
        : base($"{pluginName} Changelog###{pluginName}Changelog", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.pi = pi;
        this.pluginName = pluginName;
        this.entries = entries;
        this.textures = textures;
        this.openTarget = openTarget;
        queueKey = pi.InternalName + "|" + pluginName;
        assetFolder = Path.Combine(pi.AssemblyLocation.DirectoryName ?? string.Empty, "Assets");
        queue = pi.GetOrCreateData(QueueTag, () => new List<string>());
        Size = new Vector2(600f, 640f);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420f, 320f), MaximumSize = new Vector2(1600f, 1400f) };
        RespectCloseHotkey = true;
    }

    public string? LatestVersion => entries.Count > 0 ? entries[0].Version : null;

    public void Show()
    {
        Reset(false);
        IsOpen = true;
    }

    public void ShowAfterUpdate(Action? shown = null)
    {
        onShown = shown;
        lock (queue)
        {
            if (!queue.Contains(queueKey))
            {
                queue.Add(queueKey);
            }
        }

        waiting = true;
    }

    public override void PreOpenCheck()
    {
        if (!waiting || IsOpen)
        {
            return;
        }

        lock (queue)
        {
            while (queue.Count > 0 && queue[0] != queueKey && !IsLoaded(queue[0]))
            {
                queue.RemoveAt(0);
            }

            if (queue.Count == 0 || queue[0] != queueKey)
            {
                return;
            }
        }

        waiting = false;
        Reset(true);
        IsOpen = true;
        onShown?.Invoke();
        onShown = null;
    }

    public override void OnClose()
    {
        if (fromUpdate)
        {
            LeaveQueue();
        }

        fromUpdate = false;
    }

    public void Dispose()
    {
        LeaveQueue();
        pi.RelinquishData(QueueTag);
    }

    private void LeaveQueue()
    {
        lock (queue)
        {
            queue.Remove(queueKey);
        }
    }

    private bool IsLoaded(string key)
    {
        var internalName = key.Split('|')[0];
        return pi.InstalledPlugins.Any(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
    }

    private void Reset(bool afterUpdate)
    {
        fromUpdate = afterUpdate;
        open = new bool[entries.Count];
        if (open.Length > 0)
        {
            open[0] = true;
        }
    }

    public override void PreDraw()
    {
        var s = ImGuiHelpers.GlobalScale;
        styleCount = 0;
        colorCount = 0;
        PushStyle(ImGuiStyleVar.WindowRounding, 14f * s);
        PushStyle(ImGuiStyleVar.WindowBorderSize, 1.5f * s);
        PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        PushStyle(ImGuiStyleVar.ScrollbarSize, 8f * s);
        PushStyle(ImGuiStyleVar.ScrollbarRounding, 8f * s);
        PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(8f * s, 6f * s));
        PushColor(ImGuiCol.WindowBg, Bg);
        PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        PushColor(ImGuiCol.Border, Accent with { W = 0.55f });
        PushColor(ImGuiCol.Text, TextColor);
        PushColor(ImGuiCol.TextDisabled, Muted);
        PushColor(ImGuiCol.PopupBg, Bg with { W = 0.97f });
        PushColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        PushColor(ImGuiCol.ScrollbarGrab, Accent with { W = 0.35f });
        PushColor(ImGuiCol.ScrollbarGrabHovered, Accent with { W = 0.55f });
        PushColor(ImGuiCol.ScrollbarGrabActive, Glow with { W = 0.8f });
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor(colorCount);
        ImGui.PopStyleVar(styleCount);
    }

    private void PushStyle(ImGuiStyleVar var, float value)
    {
        ImGui.PushStyleVar(var, value);
        styleCount++;
    }

    private void PushStyle(ImGuiStyleVar var, Vector2 value)
    {
        ImGui.PushStyleVar(var, value);
        styleCount++;
    }

    private void PushColor(ImGuiCol col, Vector4 value)
    {
        ImGui.PushStyleColor(col, value);
        colorCount++;
    }

    public override void Draw()
    {
        var s = ImGuiHelpers.GlobalScale;
        var windowPos = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var margin = 14f * s;
        var headerHeight = 104f * s;
        var footerHeight = 58f * s;

        DrawHeader(windowPos, windowSize, margin, headerHeight, s);

        ImGui.SetCursorPos(new Vector2(margin, headerHeight + margin));
        using (var child = ImRaii.Child("##clBody", new Vector2(windowSize.X - (2f * margin), windowSize.Y - headerHeight - footerHeight - (1.5f * margin)), false))
        {
            if (child)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    using (ImRaii.PushId(i))
                    {
                        DrawEntry(i, s);
                    }

                    ImGui.Dummy(new Vector2(1f, 4f * s));
                }
            }
        }

        DrawFooter(windowPos, windowSize, margin, footerHeight, s);
    }

    private void DrawHeader(Vector2 windowPos, Vector2 windowSize, float margin, float height, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        var min = windowPos + new Vector2(margin, margin);
        var max = windowPos + new Vector2(windowSize.X - margin, height);
        var rounding = 12f * s;
        dl.AddRectFilled(min, max, ImGui.GetColorU32(Accent with { W = 0.20f }), rounding);
        var split = min.X + ((max.X - min.X) * 0.55f);
        dl.AddRectFilledMultiColor(new Vector2(split, min.Y + rounding), new Vector2(max.X - rounding, max.Y - rounding),
            ImGui.GetColorU32(Second with { W = 0f }), ImGui.GetColorU32(Second with { W = 0.16f }), ImGui.GetColorU32(Second with { W = 0.16f }), ImGui.GetColorU32(Second with { W = 0f }));
        dl.AddRect(min, max, ImGui.GetColorU32(Glow with { W = 0.35f }), rounding, ImDrawFlags.None, 1f * s);
        dl.AddLine(new Vector2(min.X + (24f * s), max.Y), new Vector2(max.X - (24f * s), max.Y), ImGui.GetColorU32(Second with { W = 0.55f }), 2f * s);

        var logoSize = height - margin - (24f * s);
        var logoPos = min + new Vector2(16f * s, 12f * s);
        var logoFile = new FileInfo(Path.Combine(assetFolder, "c4t-logo-lila.png"));
        var textX = logoPos.X;
        if (logoFile.Exists && textures.GetFromFile(logoFile).GetWrapOrDefault() is { } logo)
        {
            var aspect = logo.Width / (float)Math.Max(1, logo.Height);
            var size = new Vector2(logoSize * aspect, logoSize);
            dl.AddImage(logo.Handle, logoPos, logoPos + size);
            textX = logoPos.X + size.X + (14f * s);
        }

        var kicker = (fromUpdate ? Loc.T("Changelog.WhatsNew") : Loc.T("Changelog.Open")).ToUpperInvariant();
        dl.AddText(new Vector2(textX, logoPos.Y + (2f * s)), ImGui.GetColorU32(Glow), kicker);

        var font = ImGui.GetFont();
        var big = ImGui.GetFontSize() * 1.6f;
        var nameY = logoPos.Y + ImGui.GetTextLineHeight() + (2f * s);
        dl.AddText(font, big, new Vector2(textX, nameY), ImGui.GetColorU32(TextColor), pluginName);

        if (LatestVersion is { } version)
        {
            var pillY = nameY + big + (6f * s);
            var x = DrawPill(dl, new Vector2(textX, pillY), "v" + version, Accent, s);
            if (fromUpdate && QueueInfo() is { Total: > 1 } info)
            {
                DrawPill(dl, new Vector2(x + (6f * s), pillY), $"{info.Index} / {info.Total}", Second, s);
            }
        }

        var closeSize = 26f * s;
        var closePos = new Vector2(max.X - closeSize - (10f * s), min.Y + (10f * s));
        ImGui.SetCursorScreenPos(closePos);
        var clicked = ImGui.InvisibleButton("##clClose", new Vector2(closeSize));
        var hovered = ImGui.IsItemHovered();
        dl.AddCircleFilled(closePos + new Vector2(closeSize / 2f), closeSize / 2f, ImGui.GetColorU32(hovered ? Second with { W = 0.35f } : Bg with { W = 0.45f }));
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.Times.ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            dl.AddText(closePos + ((new Vector2(closeSize) - glyphSize) / 2f), ImGui.GetColorU32(TextColor), glyph);
        }

        if (clicked)
        {
            IsOpen = false;
        }

        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##clDrag", new Vector2(MathF.Max(1f, closePos.X - min.X - (4f * s)), max.Y - min.Y));
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta);
        }
    }

    private (int Index, int Total, string? Next)? QueueInfo()
    {
        lock (queue)
        {
            var index = queue.IndexOf(queueKey);
            if (index < 0)
            {
                return null;
            }

            var next = index + 1 < queue.Count ? queue[index + 1].Split('|').Last() : null;
            return (index + 1, queue.Count, next);
        }
    }

    private static float DrawPill(ImDrawListPtr dl, Vector2 pos, string text, Vector4 color, float s)
    {
        var size = ImGui.CalcTextSize(text) + new Vector2(16f * s, 6f * s);
        dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(color with { W = 0.22f }), size.Y / 2f);
        dl.AddRect(pos, pos + size, ImGui.GetColorU32(color with { W = 0.6f }), size.Y / 2f, ImDrawFlags.None, 1f * s);
        dl.AddText(pos + new Vector2(8f * s, 3f * s), ImGui.GetColorU32(TextColor), text);
        return pos.X + size.X;
    }

    private void DrawEntry(int index, float s)
    {
        var entry = entries[index];
        var latest = index == 0;
        var hasBody = entry.Blocks.Length > 0;
        var dl = ImGui.GetWindowDrawList();
        var width = ImGui.GetContentRegionAvail().X;
        var start = ImGui.GetCursorScreenPos();
        var headerHeight = 42f * s;
        var rounding = 10f * s;

        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);

        ImGui.InvisibleButton("##clHead", new Vector2(width, headerHeight));
        var hovered = ImGui.IsItemHovered();
        if (hasBody && ImGui.IsItemClicked())
        {
            open[index] = !open[index];
        }

        if (hasBody && hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var isOpen = hasBody && open[index];
        var x = start.X + (14f * s);
        var midY = start.Y + (headerHeight / 2f);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = (hasBody ? (isOpen ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight) : FontAwesomeIcon.Circle).ToIconString();
            var glyphSize = ImGui.CalcTextSize(glyph);
            var iconScale = hasBody ? 1f : 0.45f;
            var font = ImGui.GetFont();
            var size = ImGui.GetFontSize() * iconScale;
            dl.AddText(font, size, new Vector2(x + ((glyphSize.X - (glyphSize.X * iconScale)) / 2f), midY - (size / 2f)), ImGui.GetColorU32(latest ? Second : Glow with { W = 0.8f }), glyph);
            x += glyphSize.X + (12f * s);
        }

        var pillHeight = ImGui.GetTextLineHeight() + (6f * s);
        x = DrawPill(dl, new Vector2(x, midY - (pillHeight / 2f)), entry.Version, latest ? Second : Accent, s) + (10f * s);

        var right = start.X + width - (14f * s);
        if (latest)
        {
            var badge = Loc.T("Changelog.Current").ToUpperInvariant();
            var badgeSize = ImGui.CalcTextSize(badge) + new Vector2(14f * s, 4f * s);
            var badgePos = new Vector2(right - badgeSize.X, midY - (badgeSize.Y / 2f));
            dl.AddRectFilled(badgePos, badgePos + badgeSize, ImGui.GetColorU32(Second), badgeSize.Y / 2f);
            dl.AddText(badgePos + new Vector2(7f * s, 2f * s), ImGui.GetColorU32(Bg), badge);
            right = badgePos.X - (10f * s);
        }

        if (entry.Date.Length > 0)
        {
            var date = FormatDate(entry.Date);
            var dateSize = ImGui.CalcTextSize(date);
            dl.AddText(new Vector2(right - dateSize.X, midY - (dateSize.Y / 2f)), ImGui.GetColorU32(Muted), date);
            right -= dateSize.X + (12f * s);
        }

        var title = Fit(entry.Title, right - x);
        dl.AddText(new Vector2(x, midY - (ImGui.GetTextLineHeight() / 2f)), ImGui.GetColorU32(TextColor), title);

        if (isOpen)
        {
            var pad = 18f * s;
            ImGui.SetCursorScreenPos(new Vector2(start.X + pad, start.Y + headerHeight));
            using (ImRaii.Group())
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - (2f * pad));
                for (var b = 0; b < entry.Blocks.Length; b++)
                {
                    using (ImRaii.PushId(b))
                    {
                        DrawBlock(entry.Blocks[b], width - (2f * pad), s);
                    }
                }

                ImGui.PopTextWrapPos();
                ImGui.Dummy(new Vector2(1f, 8f * s));
            }
        }

        var end = new Vector2(start.X + width, MathF.Max(ImGui.GetItemRectMax().Y, start.Y + headerHeight));
        dl.ChannelsSetCurrent(0);
        var fill = latest ? Accent with { W = 0.14f } : Card with { W = hovered && hasBody ? 1f : 0.75f };
        dl.AddRectFilled(start, end, ImGui.GetColorU32(fill), rounding);
        dl.AddRect(start, end, ImGui.GetColorU32(latest ? Second with { W = 0.55f } : Accent with { W = hovered && hasBody ? 0.45f : 0.18f }), rounding, ImDrawFlags.None, 1f * s);
        if (isOpen)
        {
            dl.AddLine(new Vector2(start.X + (14f * s), start.Y + headerHeight), new Vector2(end.X - (14f * s), start.Y + headerHeight), ImGui.GetColorU32(Accent with { W = 0.25f }), 1f * s);
        }

        dl.ChannelsMerge();
        ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y));
        ImGui.Dummy(new Vector2(width, 1f));
    }

    private static string Fit(string text, float width)
    {
        if (width <= 0f || ImGui.CalcTextSize(text).X <= width)
        {
            return width <= 0f ? string.Empty : text;
        }

        var cut = text;
        while (cut.Length > 1 && ImGui.CalcTextSize(cut + "…").X > width)
        {
            cut = cut[..^1];
        }

        return cut + "…";
    }

    private static string FormatDate(string date) =>
        DateTime.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed)
            ? parsed.ToString("d. MMM yyyy", Loc.Culture)
            : date;

    private void DrawBlock(ChangelogBlock block, float width, float s)
    {
        switch (block.Kind)
        {
            case ChangelogKind.Heading:
            {
                ImGui.Dummy(new Vector2(1f, 6f * s));
                var text = block.Text.ToUpperInvariant();
                var min = ImGui.GetCursorScreenPos();
                if (Enum.TryParse<FontAwesomeIcon>(block.Target, true, out var icon) && icon != 0)
                {
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                    {
                        ImGui.TextColored(Second, icon.ToIconString());
                    }

                    ImGui.SameLine(0f, 8f * s);
                }

                ImGui.TextColored(Glow, text);
                var max = ImGui.GetItemRectMax();
                var lineX = max.X + (10f * s);
                var lineEnd = min.X + width;
                if (lineEnd > lineX)
                {
                    ImGui.GetWindowDrawList().AddLine(new Vector2(lineX, (min.Y + max.Y) / 2f), new Vector2(lineEnd, (min.Y + max.Y) / 2f), ImGui.GetColorU32(Accent with { W = 0.3f }), 1f * s);
                }

                break;
            }

            case ChangelogKind.Bullet:
            {
                var pos = ImGui.GetCursorScreenPos();
                var dot = 3.2f * s;
                ImGui.GetWindowDrawList().AddCircleFilled(pos + new Vector2(dot + (1f * s), ImGui.GetTextLineHeight() / 2f), dot, ImGui.GetColorU32(Second));
                ImGui.SetCursorScreenPos(pos + new Vector2(16f * s, 0f));
                ImGui.TextUnformatted(block.Text);
                break;
            }

            case ChangelogKind.Image:
                DrawImage(block, width, s);
                break;
            case ChangelogKind.Link:
                DrawLink(block, s);
                break;
            default:
                ImGui.Dummy(new Vector2(1f, 2f * s));
                ImGui.TextUnformatted(block.Text);
                break;
        }
    }

    private void DrawImage(ChangelogBlock block, float width, float s)
    {
        var file = new FileInfo(Path.Combine(assetFolder, "Changelog", block.Target ?? string.Empty));
        if (!file.Exists)
        {
            ImGui.TextDisabled($"[{block.Target}]");
            return;
        }

        var wrap = textures.GetFromFile(file).GetWrapOrDefault();
        if (wrap == null)
        {
            ImGui.Dummy(new Vector2(width, 140f * s));
            return;
        }

        ImGui.Dummy(new Vector2(1f, 4f * s));
        var size = new Vector2(wrap.Width, wrap.Height);
        var shown = size.X > width ? size * (width / size.X) : size;
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(shown);
        var dl = ImGui.GetWindowDrawList();
        var rounding = 8f * s;
        dl.AddImageRounded(wrap.Handle, pos, pos + shown, Vector2.Zero, Vector2.One, 0xFFFFFFFF, rounding);
        dl.AddRect(pos, pos + shown, ImGui.GetColorU32(Accent with { W = 0.45f }), rounding, ImDrawFlags.None, 1f * s);
        if (shown.X < size.X && ImGui.IsItemHovered())
        {
            var viewport = ImGui.GetMainViewport().Size * 0.8f;
            var fit = MathF.Min(1f, MathF.Min(viewport.X / size.X, viewport.Y / size.Y));
            using (ImRaii.Tooltip())
            {
                ImGui.Image(wrap.Handle, size * fit);
            }
        }

        if (block.Text.Length > 0)
        {
            ImGui.TextDisabled(block.Text);
        }

        ImGui.Dummy(new Vector2(1f, 4f * s));
    }

    private void DrawLink(ChangelogBlock block, float s)
    {
        var target = block.Target ?? string.Empty;
        var external = target.StartsWith("http", StringComparison.OrdinalIgnoreCase);
        string glyph;
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            glyph = (external ? FontAwesomeIcon.ExternalLinkAlt : FontAwesomeIcon.ArrowRight).ToIconString();
            glyphSize = ImGui.CalcTextSize(glyph);
        }

        var textSize = ImGui.CalcTextSize(block.Text);
        var size = new Vector2(glyphSize.X + textSize.X + (34f * s), MathF.Max(glyphSize.Y, textSize.Y) + (10f * s));
        ImGui.Dummy(new Vector2(1f, 2f * s));
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##clLink", size);
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(Accent with { W = hovered ? 0.42f : 0.2f }), size.Y / 2f);
        dl.AddRect(pos, pos + size, ImGui.GetColorU32((hovered ? Second : Accent) with { W = 0.7f }), size.Y / 2f, ImDrawFlags.None, 1f * s);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            dl.AddText(pos + new Vector2(12f * s, (size.Y - glyphSize.Y) / 2f), ImGui.GetColorU32(hovered ? Second : Glow), glyph);
        }

        dl.AddText(pos + new Vector2(glyphSize.X + (22f * s), (size.Y - textSize.Y) / 2f), ImGui.GetColorU32(TextColor), block.Text);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (external)
            {
                ImGui.SetTooltip(target);
            }
        }

        if (!clicked)
        {
            return;
        }

        if (external)
        {
            Dalamud.Utility.Util.OpenLink(target);
        }
        else
        {
            openTarget?.Invoke(target);
        }
    }

    private void DrawFooter(Vector2 windowPos, Vector2 windowSize, float margin, float height, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        var top = windowPos.Y + windowSize.Y - height;
        dl.AddLine(new Vector2(windowPos.X + margin, top), new Vector2(windowPos.X + windowSize.X - margin, top), ImGui.GetColorU32(Accent with { W = 0.25f }), 1f * s);

        var next = fromUpdate ? QueueInfo()?.Next : null;
        var label = next != null ? Loc.T("Changelog.Next", next) : Loc.T("Changelog.Close");
        var textSize = ImGui.CalcTextSize(label);
        var buttonSize = new Vector2(textSize.X + (40f * s), 34f * s);
        var buttonPos = new Vector2(windowPos.X + windowSize.X - margin - buttonSize.X, top + ((height - buttonSize.Y) / 2f));
        ImGui.SetCursorScreenPos(buttonPos);
        var clicked = ImGui.InvisibleButton("##clDone", buttonSize);
        var hovered = ImGui.IsItemHovered();
        var left = hovered ? Glow : Accent;
        var right = hovered ? Second : Second with { W = 0.85f };
        var r = buttonSize.Y / 2f;
        dl.AddRectFilled(buttonPos, buttonPos + buttonSize, ImGui.GetColorU32(left), r);
        dl.AddRectFilledMultiColor(buttonPos + new Vector2(r, 0f), buttonPos + buttonSize - new Vector2(r, 0f), ImGui.GetColorU32(left), ImGui.GetColorU32(right), ImGui.GetColorU32(right), ImGui.GetColorU32(left));
        dl.AddCircleFilled(buttonPos + new Vector2(buttonSize.X - r, r), r, ImGui.GetColorU32(right));
        dl.AddText(buttonPos + ((buttonSize - textSize) / 2f), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), label);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        if (clicked)
        {
            IsOpen = false;
        }

        var hint = Loc.T("Changelog.Hint");
        var hintSize = ImGui.CalcTextSize(hint);
        if (windowPos.X + margin + hintSize.X < buttonPos.X - (12f * s))
        {
            dl.AddText(new Vector2(windowPos.X + margin + (4f * s), top + ((height - hintSize.Y) / 2f)), ImGui.GetColorU32(Muted), hint);
        }
    }

    private static Vector4 Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1f);
}
