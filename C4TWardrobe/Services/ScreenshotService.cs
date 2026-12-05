using System;
using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;

namespace C4TWardrobe.Services;

internal sealed unsafe class ScreenshotService : IDisposable
{
    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly IObjectTable objectTable;
    private readonly IPluginLog log;
    private long fireAt;
    private int hiddenFrames;
    private Action<Bitmap?>? callback;
    private float? centerCrop;
    private bool hudHidden;

    public Func<bool>? HideHud { get; set; }

    public ScreenshotService(IFramework framework, IGameGui gameGui, IObjectTable objectTable, IPluginLog log)
    {
        this.framework = framework;
        this.gameGui = gameGui;
        this.objectTable = objectTable;
        this.log = log;
        framework.Update += OnUpdate;
    }

    public bool Pending => callback != null;

    public bool HideUi => callback != null && Environment.TickCount64 >= fireAt;

    public int SecondsLeft => callback == null ? 0 : (int)Math.Ceiling(Math.Max(0, fireAt - Environment.TickCount64) / 1000.0);

    public void Request(int delaySeconds, Action<Bitmap?> done, float? center = null)
    {
        callback = done;
        centerCrop = center;
        hiddenFrames = 0;
        fireAt = Environment.TickCount64 + Math.Max(0, delaySeconds) * 1000L;
    }

    public void Cancel()
    {
        callback = null;
        RestoreHud();
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        RestoreHud();
    }

    private void SetHud(bool visible)
    {
        try
        {
            var module = FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkModule.Instance();
            if (module != null)
            {
                module->SetUiVisibility(visible);
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] HUD konnte nicht umgeschaltet werden.");
        }
    }

    private void RestoreHud()
    {
        if (!hudHidden)
        {
            return;
        }

        hudHidden = false;
        SetHud(true);
    }

    private void OnUpdate(IFramework fw)
    {
        if (callback == null || Environment.TickCount64 < fireAt)
        {
            return;
        }

        if (hiddenFrames == 0 && HideHud?.Invoke() == true && !gameGui.GameUiHidden)
        {
            SetHud(false);
            hudHidden = true;
        }

        if (++hiddenFrames < (hudHidden ? 8 : 4))
        {
            return;
        }

        var done = callback;
        callback = null;
        Bitmap? result = null;
        try
        {
            result = Capture();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Screenshot fehlgeschlagen.");
        }

        RestoreHud();
        done(result);
    }

    private Bitmap? Capture()
    {
        var window = Process.GetCurrentProcess().MainWindowHandle;
        if (window == 0 || !GetClientRect(window, out var client))
        {
            return null;
        }

        var origin = new POINT();
        if (!ClientToScreen(window, ref origin))
        {
            return null;
        }

        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var crop = centerCrop is { } fraction ? CenterBox(width, height, fraction) : CharacterBox(width, height);
        using var full = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(full))
        {
            graphics.CopyFromScreen(origin.X, origin.Y, 0, 0, new Size(width, height));
        }

        return full.Clone(crop, full.PixelFormat);
    }

    private static Rectangle CenterBox(int width, int height, float fraction)
    {
        var h = (int)(height * Math.Clamp(fraction, 0.2f, 1f));
        var w = Math.Min(width, (int)(h * 0.75f));
        return new Rectangle((width - w) / 2, (height - h) / 2, w, h);
    }

    private Rectangle CharacterBox(int width, int height)
    {
        var fallbackHeight = height * 0.9f;
        var box = new RectangleF((width - fallbackHeight * 0.75f) / 2f, height * 0.05f, fallbackHeight * 0.75f, fallbackHeight);
        if (objectTable.LocalPlayer is { } me)
        {
            var tall = me.Customize.Length > 0 && me.Customize[0] == 3 ? 1.1f : 1.95f;
            var feet = me.Position;
            var head = feet + new Vector3(0f, tall, 0f);
            if (gameGui.WorldToScreen(feet, out var feetScreen) && gameGui.WorldToScreen(head, out var headScreen))
            {
                var span = MathF.Abs(feetScreen.Y - headScreen.Y);
                if (span > 40f)
                {
                    var boxHeight = span * 1.3f;
                    var boxWidth = boxHeight * 0.75f;
                    var center = (feetScreen + headScreen) / 2f;
                    box = new RectangleF(center.X - boxWidth / 2f, center.Y - boxHeight / 2f, boxWidth, boxHeight);
                }
            }
        }

        var x = (int)Math.Clamp(box.X, 0, width - 1);
        var y = (int)Math.Clamp(box.Y, 0, height - 1);
        var w = (int)Math.Clamp(box.Width, 1, width - x);
        var h = (int)Math.Clamp(box.Height, 1, height - y);
        return new Rectangle(x, y, w, h);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint window, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref POINT point);
}
