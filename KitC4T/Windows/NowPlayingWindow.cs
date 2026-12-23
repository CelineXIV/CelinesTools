using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using KitC4T.Services;

namespace KitC4T.Windows;

internal sealed class NowPlayingWindow : Window, IDisposable
{
    private const ImGuiWindowFlags BaseFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize
        | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse;

    private readonly Plugin plugin;
    private readonly NowPlayingService service;
    private IDalamudTextureWrap? coverTexture;
    private Task<IDalamudTextureWrap>? coverTask;
    private int coverVersion = -1;
    private string lastTrack = string.Empty;
    private long trackChangedAt;
    private bool? optimisticPlaying;
    private long optimisticUntil;
    private float? heldVolume;
    private long volumeHoldUntil;
    private float volumeBeforeMute = 0.5f;
    private bool? heldShuffle;
    private int? heldRepeat;
    private long toggleHoldUntil;

    public NowPlayingWindow(Plugin plugin, NowPlayingService service) : base("##KitC4TNowPlaying", BaseFlags)
    {
        this.plugin = plugin;
        this.service = service;
        ShowCloseButton = false;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Position = new Vector2(40, 200);
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    private static float S => ImGuiHelpers.GlobalScale;

    public override bool DrawConditions()
    {
        var config = plugin.Configuration;
        if (!config.NowPlayingEnabled || !plugin.IsLoggedIn)
        {
            return false;
        }

        var snap = service.Current;
        var now = Environment.TickCount64;
        var hasMedia = snap != null && (snap.Title.Length > 0 || snap.Artist.Length > 0);
        var playing = hasMedia && (optimisticPlaying ?? snap!.IsPlaying);
        var active = playing || (hasMedia && snap!.Status is 2 or 5 && !config.NowPlayingHideWhenPaused);
        if (active || menuOpen || hoveredLastFrame)
        {
            lastActiveAt = now;
        }

        if (!config.NowPlayingHideIdle)
        {
            return true;
        }

        return active || now - lastActiveAt < Math.Clamp(config.NowPlayingHideDelay, 0, 300) * 1000L;
    }

    private long lastActiveAt;
    private bool hoveredLastFrame;
    private bool menuOpen;

    public override void PreDraw()
    {
        Flags = plugin.Configuration.NowPlayingLocked ? BaseFlags | ImGuiWindowFlags.NoMove : BaseFlags;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushFont(UiBuilder.DefaultFont);
    }

    public override void PostDraw()
    {
        ImGui.PopFont();
        ImGui.PopStyleVar(2);
    }

    public override void Draw()
    {
        var config = plugin.Configuration;
        var scale = Math.Clamp(config.NowPlayingScale, 0.6f, 2f) * ScreenFit.ContentScale;
        ImGui.SetWindowFontScale(scale);
        var snap = service.Current;
        UpdateCover(snap);
        var reported = snap?.IsPlaying == true;
        if (optimisticPlaying is { } guess && (Environment.TickCount64 > optimisticUntil || guess == reported))
        {
            optimisticPlaying = null;
        }

        var playing = optimisticPlaying ?? reported;
        var paused = snap != null && !playing && (snap.IsPaused || optimisticPlaying == false);

        var unit = S * scale;
        if (config.NowPlayingMini)
        {
            DrawMini(snap, playing, paused, unit);
            return;
        }

        var showCover = config.NowPlayingShowCover;
        var coverSize = 64f * unit;
        var pad = 10f * unit;
        var width = 320f * unit;
        var mainHeight = coverSize + pad * 2f;
        var hasMedia = snap != null && (snap.Title.Length > 0 || snap.Artist.Length > 0);
        var showVolume = hasMedia && config.NowPlayingShowVolume && snap!.Volume != null;
        var showToggles = hasMedia && config.NowPlayingShowShuffleRepeat && (snap!.CanShuffle || snap.CanRepeat);
        var extraHeight = showVolume || showToggles ? 28f * unit : 0f;
        var height = mainHeight + extraHeight;
        var origin = ImGui.GetCursorScreenPos();
        var max = origin + new Vector2(width, height);
        ImGui.Dummy(new Vector2(width, height));
        var windowHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        hoveredLastFrame = windowHovered;
        menuOpen = ImGui.IsPopupOpen("##npMenu");
        if (windowHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            ImGui.OpenPopup("##npMenu");
        }

        DrawMenu(snap);

        var drawList = ImGui.GetWindowDrawList();
        var accent = UiKit.Accent;
        var text = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var muted = UiKit.Muted;
        var rounding = 12f * unit;
        var hover = Motion.Towards("np.hover", windowHovered);
        var bg = ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg] with { W = Math.Clamp(config.NowPlayingOpacity, 0.1f, 1f) };

        Motion.Shadow(drawList, origin, max, rounding, 0.6f + (0.4f * hover));
        drawList.AddRectFilled(origin, max, ImGui.GetColorU32(bg), rounding);
        drawList.AddRect(origin, max, ImGui.GetColorU32(accent with { W = 0.25f + (0.35f * hover) }), rounding, ImDrawFlags.None, 1.2f * unit);

        var changed = Motion.FlashValue("np.track", 1200f);
        Motion.Glow(drawList, origin, max, rounding, accent, changed * 0.8f);

        var x = origin.X + pad;
        if (showCover)
        {
            var coverMin = new Vector2(x, origin.Y + pad);
            var coverMax = coverMin + new Vector2(coverSize);
            drawList.AddRectFilled(coverMin, coverMax, ImGui.GetColorU32(accent with { W = 0.15f }), 8f * unit);
            if (coverTexture != null)
            {
                var fade = Math.Clamp((Environment.TickCount64 - trackChangedAt) / 400f, 0f, 1f);
                drawList.AddImageRounded(coverTexture.Handle, coverMin, coverMax, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, fade)), 8f * unit);
            }
            else
            {
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var glyph = FontAwesomeIcon.Music.ToIconString();
                    var size = ImGui.CalcTextSize(glyph) * 1.6f;
                    drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 1.6f, (coverMin + coverMax - size) / 2f, ImGui.GetColorU32(accent with { W = 0.7f }), glyph);
                }
            }

            if (paused)
            {
                drawList.AddRectFilled(coverMin, coverMax, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.45f)), 8f * unit);
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var glyph = FontAwesomeIcon.Play.ToIconString();
                    var size = ImGui.CalcTextSize(glyph);
                    drawList.AddText((coverMin + coverMax - size) / 2f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.9f)), glyph);
                }
            }

            x = coverMax.X + pad;
        }

        var right = max.X - pad;
        var radius = 11f * unit;
        var controlsWidth = config.NowPlayingControls ? (radius * 6f) + (2f * 4f * unit) : 0f;
        var textRight = right - (controlsWidth > 0f ? controlsWidth + 10f * unit : 0f);
        var lineHeight = ImGui.GetTextLineHeight();
        var y = origin.Y + pad;

        if (snap == null || (snap.Title.Length == 0 && snap.Artist.Length == 0))
        {
            drawList.AddText(new Vector2(x, origin.Y + (mainHeight - lineHeight) / 2f), ImGui.GetColorU32(muted), Loc.T("NowPlaying.Nothing"));
            return;
        }

        var app = FriendlyApp(snap.App);
        var barsWidth = 14f * unit;
        DrawEqualizer(drawList, new Vector2(x, y + 2f * unit), new Vector2(barsWidth, lineHeight - 4f * unit), accent, playing);
        var appText = paused ? app + "  ·  " + Loc.T("NowPlaying.Paused") : app;
        UiKit.FitText(drawList, new Vector2(x + barsWidth + 6f * unit, y), textRight, ImGui.GetColorU32(accent with { W = 0.9f }), appText);
        y += lineHeight + 2f * unit;

        DrawMarquee(drawList, snap.Title.Length > 0 ? snap.Title : snap.Album, new Vector2(x, y), textRight, ImGui.GetColorU32(text));
        y += lineHeight + 1f * unit;
        var subtitle = snap.Artist.Length > 0 ? snap.Artist : snap.Album;
        UiKit.FitText(drawList, new Vector2(x, y), textRight, ImGui.GetColorU32(muted), subtitle);

        var progressY = origin.Y + mainHeight - pad + 2f * unit;
        if (snap.EndTicks > 0)
        {
            var position = snap.PositionTicks;
            if (playing)
            {
                position += (DateTime.UtcNow - snap.UpdatedUtc).Ticks;
            }

            position = Math.Clamp(position, 0, snap.EndTicks);
            var fraction = (float)position / snap.EndTicks;
            var barMin = new Vector2(x, progressY);
            var barMax = new Vector2(textRight, progressY + 3f * unit);
            drawList.AddRectFilled(barMin, barMax, ImGui.GetColorU32(muted with { W = 0.25f }), 2f * unit);
            drawList.AddRectFilled(barMin, new Vector2(barMin.X + (barMax.X - barMin.X) * fraction, barMax.Y), ImGui.GetColorU32(accent), 2f * unit);
            drawList.AddCircleFilled(new Vector2(barMin.X + (barMax.X - barMin.X) * fraction, barMin.Y + 1.5f * unit), 3.5f * unit, ImGui.GetColorU32(accent));
            if (hover > 0.01f)
            {
                var time = Format(position) + " / " + Format(snap.EndTicks);
                var timeSize = ImGui.CalcTextSize(time);
                drawList.AddText(new Vector2(right - timeSize.X, progressY - timeSize.Y + 3f * unit), ImGui.GetColorU32(muted with { W = hover }), time);
            }
        }

        if (config.NowPlayingControls)
        {
            var cy = origin.Y + (mainHeight / 2f) - (snap.EndTicks > 0 ? 4f * unit : 0f);
            var cx = right - radius;
            if (Control("##npNext", FontAwesomeIcon.StepForward, new Vector2(cx, cy), radius, accent, unit))
            {
                service.Send(NowPlayingService.Command.Next);
            }

            cx -= radius * 2f + 4f * unit;
            if (Control("##npPlay", playing ? FontAwesomeIcon.Pause : FontAwesomeIcon.Play, new Vector2(cx, cy), radius, accent, unit))
            {
                optimisticPlaying = !playing;
                optimisticUntil = Environment.TickCount64 + 2500;
                service.Send(NowPlayingService.Command.TogglePlayPause);
            }

            cx -= radius * 2f + 4f * unit;
            if (Control("##npPrev", FontAwesomeIcon.StepBackward, new Vector2(cx, cy), radius, accent, unit))
            {
                service.Send(NowPlayingService.Command.Previous);
            }
        }

        if (extraHeight > 0f)
        {
            DrawExtras(snap, origin, mainHeight, extraHeight, pad, right, unit, accent, muted, showToggles, showVolume);
        }
    }

    private void DrawMini(NowPlayingService.Snapshot? snap, bool playing, bool paused, float unit)
    {
        var config = plugin.Configuration;
        var height = 30f * unit;
        var width = 250f * unit;
        var pad = 6f * unit;
        var origin = ImGui.GetCursorScreenPos();
        var max = origin + new Vector2(width, height);
        ImGui.Dummy(new Vector2(width, height));
        var windowHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        hoveredLastFrame = windowHovered;
        menuOpen = ImGui.IsPopupOpen("##npMenu");
        if (windowHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            ImGui.OpenPopup("##npMenu");
        }

        DrawMenu(snap);

        var drawList = ImGui.GetWindowDrawList();
        var accent = UiKit.Accent;
        var text = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var muted = UiKit.Muted;
        var rounding = height / 2f;
        var hover = Motion.Towards("np.hover", windowHovered);
        var bg = ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg] with { W = Math.Clamp(config.NowPlayingOpacity, 0.1f, 1f) };
        Motion.Shadow(drawList, origin, max, rounding, 0.5f + (0.4f * hover));
        drawList.AddRectFilled(origin, max, ImGui.GetColorU32(bg), rounding);
        drawList.AddRect(origin, max, ImGui.GetColorU32(accent with { W = 0.25f + (0.35f * hover) }), rounding, ImDrawFlags.None, 1.2f * unit);
        Motion.Glow(drawList, origin, max, rounding, accent, Motion.FlashValue("np.track", 1200f) * 0.8f);

        var lineHeight = ImGui.GetTextLineHeight();
        var x = origin.X + pad + 4f * unit;
        var cy = origin.Y + height / 2f;
        if (config.NowPlayingShowCover && coverTexture != null)
        {
            var size = height - pad * 2f;
            var coverMin = new Vector2(x, cy - size / 2f);
            var fade = Math.Clamp((Environment.TickCount64 - trackChangedAt) / 400f, 0f, 1f);
            drawList.AddImageRounded(coverTexture.Handle, coverMin, coverMin + new Vector2(size), Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, fade)), size / 2f);
            x += size + 6f * unit;
        }
        else
        {
            var barsWidth = 12f * unit;
            DrawEqualizer(drawList, new Vector2(x, cy - lineHeight / 2f + 2f * unit), new Vector2(barsWidth, lineHeight - 4f * unit), accent, playing);
            x += barsWidth + 6f * unit;
        }

        var radius = 10f * unit;
        var right = max.X - pad;
        var textRight = config.NowPlayingControls ? right - radius * 2f - 6f * unit : right - 6f * unit;
        if (snap == null || (snap.Title.Length == 0 && snap.Artist.Length == 0))
        {
            UiKit.FitText(drawList, new Vector2(x, cy - lineHeight / 2f), textRight, ImGui.GetColorU32(muted), Loc.T("NowPlaying.Nothing"));
            return;
        }

        var title = snap.Title.Length > 0 ? snap.Title : snap.Album;
        var line = snap.Artist.Length > 0 && title.Length > 0 ? title + "  ·  " + snap.Artist : title + snap.Artist;
        DrawMarquee(drawList, line, new Vector2(x, cy - lineHeight / 2f), textRight, ImGui.GetColorU32(paused ? muted : text));

        if (snap.EndTicks > 0)
        {
            var position = snap.PositionTicks;
            if (playing)
            {
                position += (DateTime.UtcNow - snap.UpdatedUtc).Ticks;
            }

            var fraction = Math.Clamp((float)position / snap.EndTicks, 0f, 1f);
            var barY = max.Y - 3f * unit;
            var left = origin.X + rounding;
            var barRight = max.X - rounding;
            drawList.AddLine(new Vector2(left, barY), new Vector2(barRight, barY), ImGui.GetColorU32(muted with { W = 0.2f }), 2f * unit);
            drawList.AddLine(new Vector2(left, barY), new Vector2(left + (barRight - left) * fraction, barY), ImGui.GetColorU32(accent with { W = 0.85f }), 2f * unit);
        }

        if (config.NowPlayingControls)
        {
            if (Control("##npMiniPlay", playing ? FontAwesomeIcon.Pause : FontAwesomeIcon.Play, new Vector2(right - radius, cy), radius, accent, unit))
            {
                optimisticPlaying = !playing;
                optimisticUntil = Environment.TickCount64 + 2500;
                service.Send(NowPlayingService.Command.TogglePlayPause);
            }

            if (ImGui.IsItemHovered() && ImGui.GetIO().MouseWheel != 0f)
            {
                service.Send(ImGui.GetIO().MouseWheel > 0f ? NowPlayingService.Command.Next : NowPlayingService.Command.Previous);
            }
        }

        if (windowHovered && !ImGui.IsAnyItemHovered())
        {
            ImGui.SetTooltip(FriendlyApp(snap.App) + (paused ? "  ·  " + Loc.T("NowPlaying.Paused") : string.Empty) + "\n" + Loc.T("NowPlaying.MiniHint"));
        }
    }

    private void DrawExtras(NowPlayingService.Snapshot snap, Vector2 origin, float mainHeight, float extraHeight, float pad, float right, float unit, Vector4 accent, Vector4 muted, bool showToggles, bool showVolume)
    {
        var drawList = ImGui.GetWindowDrawList();
        var now = Environment.TickCount64;
        var cy = origin.Y + mainHeight + (extraHeight / 2f) - 6f * unit;
        drawList.AddLine(new Vector2(origin.X + pad, origin.Y + mainHeight - 2f * unit), new Vector2(right, origin.Y + mainHeight - 2f * unit), ImGui.GetColorU32(muted with { W = 0.15f }));
        var x = origin.X + pad;
        var small = 9f * unit;
        if (now > toggleHoldUntil)
        {
            heldShuffle = null;
            heldRepeat = null;
        }

        if (showToggles)
        {
            if (snap.CanShuffle)
            {
                var shuffle = heldShuffle ?? snap.Shuffle;
                if (Toggle("##npShuffle", FontAwesomeIcon.Random, new Vector2(x + small, cy), small, accent, unit, shuffle, null))
                {
                    heldShuffle = !shuffle;
                    toggleHoldUntil = now + 2500;
                    service.Send(NowPlayingService.Command.SetShuffle, shuffle ? 0 : 1);
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Loc.T("NowPlaying.Shuffle"));
                }

                x += small * 2f + 6f * unit;
            }

            if (snap.CanRepeat)
            {
                var repeat = heldRepeat ?? snap.Repeat;
                if (Toggle("##npRepeat", FontAwesomeIcon.Redo, new Vector2(x + small, cy), small, accent, unit, repeat != 0, repeat == 1 ? "1" : null))
                {
                    var next = repeat == 0 ? 2 : repeat == 2 ? 1 : 0;
                    heldRepeat = next;
                    toggleHoldUntil = now + 2500;
                    service.Send(NowPlayingService.Command.SetRepeat, next);
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Loc.T(repeat == 1 ? "NowPlaying.RepeatTrack" : repeat == 2 ? "NowPlaying.RepeatList" : "NowPlaying.RepeatOff"));
                }

                x += small * 2f + 6f * unit;
            }

            x += 8f * unit;
        }

        if (!showVolume || snap.Volume is not { } reported)
        {
            return;
        }

        if (now > volumeHoldUntil)
        {
            heldVolume = null;
        }

        var volume = heldVolume ?? reported;
        var iconCenter = new Vector2(x + small, cy);
        var icon = volume <= 0.001f ? FontAwesomeIcon.VolumeMute : volume < 0.5f ? FontAwesomeIcon.VolumeDown : FontAwesomeIcon.VolumeUp;
        if (Toggle("##npMute", icon, iconCenter, small, accent, unit, false, null))
        {
            var target = volume > 0.001f ? 0f : MathF.Max(0.05f, volumeBeforeMute);
            if (volume > 0.001f)
            {
                volumeBeforeMute = volume;
            }

            SetVolume(target);
            volume = target;
        }

        var trackMin = new Vector2(x + small * 2f + 8f * unit, cy - 2f * unit);
        var trackMax = new Vector2(right - 4f * unit, cy + 2f * unit);
        var trackWidth = MathF.Max(10f, trackMax.X - trackMin.X);
        ImGui.SetCursorScreenPos(new Vector2(trackMin.X - 6f * unit, cy - 9f * unit));
        ImGui.InvisibleButton("##npVolume", new Vector2(trackWidth + 12f * unit, 18f * unit));
        var hovered = ImGui.IsItemHovered();
        var grow = Motion.Towards("np.vol", hovered || ImGui.IsItemActive(), 18f);
        if (ImGui.IsItemActive())
        {
            volume = Math.Clamp((ImGui.GetMousePos().X - trackMin.X) / trackWidth, 0f, 1f);
            SetVolume(volume);
        }
        else if (hovered && ImGui.GetIO().MouseWheel != 0f)
        {
            volume = Math.Clamp(volume + (ImGui.GetIO().MouseWheel * 0.05f), 0f, 1f);
            SetVolume(volume);
        }

        if (hovered || ImGui.IsItemActive())
        {
            ImGui.SetTooltip(Loc.T("NowPlaying.Volume", (int)MathF.Round(volume * 100f)));
        }

        var thickness = 1f + grow;
        drawList.AddRectFilled(trackMin - new Vector2(0f, thickness * unit), trackMax + new Vector2(0f, thickness * unit), ImGui.GetColorU32(muted with { W = 0.25f }), 3f * unit);
        var fillX = trackMin.X + trackWidth * volume;
        drawList.AddRectFilled(trackMin - new Vector2(0f, thickness * unit), new Vector2(fillX, trackMax.Y + thickness * unit), ImGui.GetColorU32(accent), 3f * unit);
        drawList.AddCircleFilled(new Vector2(fillX, cy), (4f + 2f * grow) * unit, ImGui.GetColorU32(accent));
    }

    private void SetVolume(float level)
    {
        heldVolume = level;
        volumeHoldUntil = Environment.TickCount64 + 1500;
        service.SetVolume(level);
    }

    private static bool Toggle(string id, FontAwesomeIcon icon, Vector2 center, float radius, Vector4 accent, float unit, bool active, string? badge)
    {
        ImGui.SetCursorScreenPos(center - new Vector2(radius));
        var clicked = ImGui.InvisibleButton(id, new Vector2(radius * 2f));
        var hovered = ImGui.IsItemHovered();
        var lift = Motion.Towards(id, hovered, 20f);
        var on = Motion.Towards(id + "on", active, 12f);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(accent with { W = (0.08f * lift) + (0.3f * on) }));
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var size = ImGui.CalcTextSize(glyph) * 0.75f;
            var color = Motion.Mix(new Vector4(1f, 1f, 1f, 0.55f + (0.3f * lift)), accent, on);
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.75f, center - (size / 2f), ImGui.GetColorU32(color), glyph);
        }

        if (badge != null)
        {
            var badgeSize = ImGui.CalcTextSize(badge) * 0.65f;
            drawList.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 0.65f, center + new Vector2(radius * 0.35f, radius * 0.05f) - (badgeSize / 2f), ImGui.GetColorU32(accent), badge);
        }

        if (on > 0.01f)
        {
            drawList.AddCircleFilled(center + new Vector2(0f, radius + 2f * unit), 1.5f * unit, ImGui.GetColorU32(accent with { W = on }));
        }

        return clicked;
    }

    private void DrawMenu(NowPlayingService.Snapshot? snap)
    {
        var pushed = C4tTheme.PushColors(plugin.Configuration);
        try
        {
            using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(8f, 8f) * S)
                .Push(ImGuiStyleVar.PopupRounding, 8f * S)
                .Push(ImGuiStyleVar.PopupBorderSize, 1f)
                .Push(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 5f) * S);
            DrawMenuBody(snap);
        }
        finally
        {
            C4tTheme.PopColors(pushed);
        }
    }

    private void DrawMenuBody(NowPlayingService.Snapshot? snap)
    {
        using var popup = ImRaii.Popup("##npMenu");
        if (!popup)
        {
            return;
        }

        var config = plugin.Configuration;
        var header = Loc.T("NowPlaying.SourceHeader");
        var headerWidth = ImGui.CalcTextSize(header).X;
        var menuWidth = MathF.Max(200f * S, headerWidth + 40f * S);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ((menuWidth - headerWidth) / 2f));
        ImGui.TextDisabled(header);
        ImGui.Separator();
        var current = config.NowPlayingSource;
        if (UiKit.MenuItem(FontAwesomeIcon.Magic, Loc.T("NowPlaying.SourceAuto"), selected: current.Length == 0))
        {
            plugin.SetNowPlayingSource(string.Empty);
        }

        var sources = new List<string>(snap?.Sources ?? Array.Empty<string>());
        if (current.Length > 0 && !sources.Exists(s => string.Equals(s, current, StringComparison.OrdinalIgnoreCase)))
        {
            sources.Add(current);
        }

        foreach (var source in sources)
        {
            var running = snap?.Sources.Contains(source) == true;
            var label = running ? source : Loc.T("NowPlaying.SourceMissing", source);
            if (UiKit.MenuItem(SourceIcon(source), label, selected: string.Equals(current, source, StringComparison.OrdinalIgnoreCase)))
            {
                plugin.SetNowPlayingSource(source);
            }
        }

        if (UiKit.MenuItem(FontAwesomeIcon.PowerOff, Loc.T("NowPlaying.SourceOff")))
        {
            plugin.SetNowPlayingEnabled(false);
        }

        ImGui.Separator();
        if (UiKit.MenuItem(FontAwesomeIcon.Compress, Loc.T("NowPlaying.MiniToggle"), selected: config.NowPlayingMini))
        {
            config.NowPlayingMini = !config.NowPlayingMini;
            plugin.SaveConfiguration();
        }

        if (UiKit.MenuItem(FontAwesomeIcon.VolumeUp, Loc.T("NowPlaying.ShowVolume"), selected: config.NowPlayingShowVolume))
        {
            config.NowPlayingShowVolume = !config.NowPlayingShowVolume;
            plugin.SaveConfiguration();
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Random, Loc.T("NowPlaying.ShowShuffleRepeat"), selected: config.NowPlayingShowShuffleRepeat))
        {
            config.NowPlayingShowShuffleRepeat = !config.NowPlayingShowShuffleRepeat;
            plugin.SaveConfiguration();
        }

        if (UiKit.MenuItem(FontAwesomeIcon.EyeSlash, Loc.T("NowPlaying.HideIdle"), selected: config.NowPlayingHideIdle))
        {
            config.NowPlayingHideIdle = !config.NowPlayingHideIdle;
            plugin.SaveConfiguration();
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Lock, Loc.T("NowPlaying.Locked"), selected: config.NowPlayingLocked))
        {
            config.NowPlayingLocked = !config.NowPlayingLocked;
            plugin.SaveConfiguration();
        }
    }

    internal static FontAwesomeIcon SourceIcon(string source) => source switch
    {
        "Spotify" or "TIDAL" or "Deezer" or "Apple Music" => FontAwesomeIcon.Headphones,
        "Firefox" or "Chrome" or "Edge" or "Opera" => FontAwesomeIcon.Globe,
        "Media Player" or "VLC" => FontAwesomeIcon.Film,
        _ => FontAwesomeIcon.Music,
    };

    private static bool Control(string id, FontAwesomeIcon icon, Vector2 center, float radius, Vector4 accent, float unit)
    {
        ImGui.SetCursorScreenPos(center - new Vector2(radius));
        var clicked = ImGui.InvisibleButton(id, new Vector2(radius * 2f));
        var hovered = ImGui.IsItemHovered();
        var lift = Motion.Towards(id, hovered, 20f);
        var press = ImGui.IsItemActive() ? 0.9f : 1f;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddCircleFilled(center, radius * press, ImGui.GetColorU32(accent with { W = 0.12f + (0.3f * lift) }));
        drawList.AddCircle(center, radius * press, ImGui.GetColorU32(accent with { W = 0.35f + (0.5f * lift) }), 0, 1.2f * unit);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var size = ImGui.CalcTextSize(glyph) * 0.8f;
            drawList.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * 0.8f, center - (size / 2f), ImGui.GetColorU32(Motion.Mix(new Vector4(1f, 1f, 1f, 0.85f), new Vector4(1f, 1f, 1f, 1f), lift)), glyph);
        }

        return clicked;
    }

    private static void DrawEqualizer(ImDrawListPtr drawList, Vector2 at, Vector2 size, Vector4 color, bool playing)
    {
        var t = Environment.TickCount64 / 1000f;
        var barWidth = size.X / 4f;
        for (var i = 0; i < 3; i++)
        {
            var level = playing ? 0.35f + (0.65f * MathF.Abs(MathF.Sin((t * (2.2f + (i * 0.9f))) + (i * 1.3f)))) : 0.25f;
            var h = size.Y * level;
            var x = at.X + (i * barWidth * 1.4f);
            drawList.AddRectFilled(new Vector2(x, at.Y + size.Y - h), new Vector2(x + barWidth, at.Y + size.Y), ImGui.GetColorU32(color with { W = playing ? 0.9f : 0.5f }), barWidth / 2f);
        }
    }

    private static void DrawMarquee(ImDrawListPtr drawList, string text, Vector2 at, float right, uint color)
    {
        var width = right - at.X;
        var textWidth = ImGui.CalcTextSize(text).X;
        if (textWidth <= width)
        {
            drawList.AddText(at, color, text);
            return;
        }

        var gap = 40f * ImGuiHelpers.GlobalScale;
        var cycle = textWidth + gap;
        var seconds = Environment.TickCount64 / 1000f;
        var travel = (seconds * 28f * ImGuiHelpers.GlobalScale) % (cycle + 60f * ImGuiHelpers.GlobalScale);
        var offset = MathF.Max(0f, travel - 60f * ImGuiHelpers.GlobalScale);
        drawList.PushClipRect(new Vector2(at.X, at.Y - 2f), new Vector2(right, at.Y + ImGui.GetTextLineHeight() + 2f), true);
        drawList.AddText(new Vector2(at.X - offset, at.Y), color, text);
        drawList.AddText(new Vector2(at.X - offset + cycle, at.Y), color, text);
        drawList.PopClipRect();
    }

    private void UpdateCover(NowPlayingService.Snapshot? snap)
    {
        var track = snap == null ? string.Empty : snap.App + "|" + snap.Title + "|" + snap.Artist;
        if (track != lastTrack)
        {
            if (lastTrack.Length > 0 && track.Length > 0)
            {
                Motion.Flash("np.track");
            }

            lastTrack = track;
            trackChangedAt = Environment.TickCount64;
        }

        if (coverTask is { IsCompleted: true } task)
        {
            coverTask = null;
            if (task.IsCompletedSuccessfully)
            {
                coverTexture?.Dispose();
                coverTexture = task.Result;
                trackChangedAt = Environment.TickCount64;
            }
        }

        var version = snap?.CoverVersion ?? -1;
        if (version == coverVersion || coverTask != null)
        {
            return;
        }

        coverVersion = version;
        if (snap?.Cover is { Length: > 0 } bytes)
        {
            try
            {
                coverTask = plugin.TextureProvider.CreateFromImageAsync(bytes);
            }
            catch (Exception)
            {
                coverTask = null;
            }
        }
        else
        {
            coverTexture?.Dispose();
            coverTexture = null;
        }
    }

    private static string Format(long ticks)
    {
        var time = TimeSpan.FromTicks(ticks);
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }

    internal static string FriendlyApp(string id) => NowPlayingService.FriendlyApp(id);

    public void Dispose()
    {
        coverTexture?.Dispose();
        coverTexture = null;
    }
}
