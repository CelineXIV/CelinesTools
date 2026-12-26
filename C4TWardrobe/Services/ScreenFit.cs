using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;

namespace C4TWardrobe.Services;

internal sealed class ScreenFit : IDisposable
{
    private const float MinViewportWidth = 640f;
    private const float MinViewportHeight = 360f;
    private const string ReferenceKey = "#reference2";
    private const string OldReferenceKey = "#reference";
    private const int SettleFrames = 90;
    private const long StableMs = 1500;
    private const int StableFrames = 60;
    private const long GrowMs = 10000;
    private const int GrowFrames = 600;
    private const long MonitorRefreshMs = 10000;

    private readonly WindowSystem windows;
    private readonly IUiBuilder uiBuilder;
    private IFontHandle? scaledFont;
    private float scaledFontScale = 1f;
    private readonly string path;
    private readonly Dictionary<string, float[]> layout;
    private readonly Dictionary<string, (Vector2 Anchor, Vector2 Fraction, int Frames)> pending = new();
    private readonly List<(string Name, bool AutoResize, bool Raw)> candidates = new();
    private static readonly Dictionary<string, bool> Tracked = new();
    private bool dirty;
    private DateTime saveAt;
    private Vector2 lastViewport;
    private long stableSince;
    private int stableFrameCount;
    private float monitorMaxHeight;
    private long monitorCheckedAt = long.MinValue;

    public ScreenFit(WindowSystem windows, string configDirectory, IUiBuilder uiBuilder)
    {
        this.windows = windows;
        this.uiBuilder = uiBuilder;
        path = Path.Combine(configDirectory, $"screenfit-{Sanitize(Environment.MachineName)}.json");
        layout = Load(path);
        layout.Remove(OldReferenceKey);
    }

    public static float ContentScale { get; private set; } = 1f;

    public static void Track(string imGuiWindowName, bool autoResize) => Tracked[imGuiWindowName] = autoResize;

    public IDisposable? PushFont()
    {
        var scale = ContentScale;
        if (scale > 0.999f)
        {
            return null;
        }

        if (scaledFont == null || MathF.Abs(scaledFontScale - scale) > 0.001f)
        {
            scaledFont?.Dispose();
            scaledFontScale = scale;
            var sizePx = UiBuilder.DefaultFontSizePx * scale;
            scaledFont = uiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
            {
                var font = tk.AddDalamudDefaultFont(sizePx, null);
                tk.AddGameSymbol(new SafeFontConfig { SizePx = sizePx, MergeFont = font });
                tk.AttachExtraGlyphsForDalamudLanguage(new SafeFontConfig { SizePx = sizePx, MergeFont = font });
            }));
        }

        return scaledFont.Available ? scaledFont.Push() : null;
    }

    public void Update()
    {
        try
        {
            UpdateCore();
        }
        catch
        {
        }

        if (dirty && DateTime.UtcNow >= saveAt)
        {
            Save();
        }
    }

    private void UpdateCore()
    {
        var viewport = ImGui.GetMainViewport();
        var vpPos = viewport.Pos;
        var vpSize = viewport.Size;
        if (vpSize.X < MinViewportWidth || vpSize.Y < MinViewportHeight)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now - monitorCheckedAt >= MonitorRefreshMs)
        {
            monitorCheckedAt = now;
            monitorMaxHeight = MaxMonitorHeight();
        }

        var cap = monitorMaxHeight > 0f ? monitorMaxHeight + 1f : float.MaxValue;
        if (vpSize.Y > cap)
        {
            lastViewport = vpSize;
            stableSince = now;
            stableFrameCount = 0;
            return;
        }

        if (lastViewport == Vector2.Zero)
        {
            lastViewport = vpSize;
            stableSince = now - StableMs;
            stableFrameCount = StableFrames;
        }
        else if (Vector2.DistanceSquared(vpSize, lastViewport) > 0.25f)
        {
            lastViewport = vpSize;
            stableSince = now;
            stableFrameCount = 0;
            return;
        }

        if (stableFrameCount < GrowFrames)
        {
            stableFrameCount++;
        }

        if (now - stableSince < StableMs || stableFrameCount < StableFrames)
        {
            return;
        }

        var reference = UpdateReference(vpSize, now - stableSince >= GrowMs && stableFrameCount >= GrowFrames);

        var ratioToReference = Math.Clamp(vpSize.Y / MathF.Max(1f, reference[1]), 0.5f, 1f);
        ContentScale = MathF.Round(ratioToReference * 20f) / 20f;

        candidates.Clear();
        foreach (var window in windows.Windows)
        {
            if (window.IsOpen)
            {
                candidates.Add((window.WindowName, (window.Flags & ImGuiWindowFlags.AlwaysAutoResize) != 0, false));
            }
        }

        foreach (var (name, auto) in Tracked)
        {
            candidates.Add((name, auto, true));
        }

        foreach (var (windowName, autoResize, raw) in candidates)
        {
            var imWindow = ImGuiP.FindWindowByName(windowName);
            if (imWindow.IsNull || (raw && !imWindow.WasActive))
            {
                continue;
            }

            var key = Key(windowName);
            if (pending.TryGetValue(key, out var settle))
            {
                if ((ImGui.IsMouseDown(ImGuiMouseButton.Left) && ImGui.IsMouseHoveringRect(imWindow.Pos, imWindow.Pos + imWindow.SizeFull, false)) || settle.Frames <= 0 || imWindow.ViewportId != viewport.ID)
                {
                    pending.Remove(key);
                }
                else
                {
                    pending[key] = settle with { Frames = settle.Frames - 1 };
                    Place(imWindow, vpPos, vpSize, settle.Anchor, settle.Fraction, imWindow.SizeFull);
                }
            }

            if (!layout.TryGetValue(key, out var stored) || stored.Length < 2)
            {
                Remember(key, vpSize);
                continue;
            }

            var oldSize = new Vector2(stored[0], stored[1]);
            if (MathF.Abs(oldSize.X - vpSize.X) < 1f && MathF.Abs(oldSize.Y - vpSize.Y) < 1f)
            {
                continue;
            }

            Remember(key, vpSize);
            if (oldSize.X < MinViewportWidth || oldSize.Y < MinViewportHeight || oldSize.Y > cap || imWindow.ViewportId != viewport.ID)
            {
                continue;
            }

            var ratio = vpSize / oldSize;
            var oldWindowSize = imWindow.SizeFull;
            var relative = imWindow.Pos - vpPos;
            var center = (relative + (oldWindowSize * 0.5f)) / oldSize;
            var fraction = new Vector2(EdgeFraction(center.X), EdgeFraction(center.Y));
            var anchor = (relative + (oldWindowSize * fraction)) * ratio;

            var size = oldWindowSize;
            if (!autoResize)
            {
                size = Vector2.Max(new Vector2(32f, 24f), size * ratio);
                size = Vector2.Min(size, vpSize);
                ImGuiP.SetWindowSize(imWindow, size);
            }

            Place(imWindow, vpPos, vpSize, anchor, fraction, size);
            pending[key] = (anchor, fraction, autoResize ? SettleFrames : 3);
        }
    }

    private float[] UpdateReference(Vector2 vpSize, bool mayGrow)
    {
        var cap = monitorMaxHeight > 0f ? monitorMaxHeight : float.MaxValue;
        var wanted = MathF.Min(vpSize.Y, cap);
        var valid = layout.TryGetValue(ReferenceKey, out var reference) && reference.Length >= 2 && reference[1] > 0f;
        var height = valid ? MathF.Min(reference![1], cap) : wanted;
        if (mayGrow && wanted > height)
        {
            height = wanted;
        }

        if (!valid || MathF.Abs(height - reference![1]) > 0.5f)
        {
            reference = new[] { vpSize.X * height / vpSize.Y, height };
            layout[ReferenceKey] = reference;
            MarkDirty();
        }

        return reference!;
    }

    private static float MaxMonitorHeight()
    {
        try
        {
            var max = 0f;
            var device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++)
            {
                if ((device.StateFlags & 1) != 0)
                {
                    var mode = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
                    if (EnumDisplaySettings(device.DeviceName, -1, ref mode) && mode.dmPelsHeight > max)
                    {
                        max = mode.dmPelsHeight;
                    }
                }

                device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            }

            return max >= MinViewportHeight ? max : 0f;
        }
        catch
        {
            return 0f;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

    private static float EdgeFraction(float center) => Math.Clamp((center - 0.35f) / 0.3f, 0f, 1f);

    private static void Place(ImGuiWindowPtr imWindow, Vector2 vpPos, Vector2 vpSize, Vector2 anchor, Vector2 fraction, Vector2 size)
    {
        var pos = vpPos + anchor - (size * fraction);
        pos = Vector2.Clamp(pos, vpPos, Vector2.Max(vpPos, vpPos + vpSize - size));
        if (Vector2.DistanceSquared(pos, imWindow.Pos) > 0.25f)
        {
            ImGuiP.SetWindowPos(imWindow, pos);
        }
    }

    private void Remember(string key, Vector2 vpSize)
    {
        layout[key] = new[] { vpSize.X, vpSize.Y };
        MarkDirty();
    }

    private void MarkDirty()
    {
        if (!dirty)
        {
            dirty = true;
            saveAt = DateTime.UtcNow.AddSeconds(2);
        }
    }

    private static string Key(string windowName)
    {
        var index = windowName.IndexOf("###", StringComparison.Ordinal);
        return index >= 0 ? windowName[index..] : windowName;
    }

    private static string Sanitize(string name)
    {
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '-' && chars[i] != '_')
            {
                chars[i] = '_';
            }
        }

        return chars.Length == 0 ? "pc" : new string(chars);
    }

    private static Dictionary<string, float[]> Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                return JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(file)) ?? new();
            }
        }
        catch
        {
        }

        return new();
    }

    private void Save()
    {
        dirty = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(layout));
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        scaledFont?.Dispose();
        scaledFont = null;
        ContentScale = 1f;
        if (dirty)
        {
            Save();
        }
    }
}
