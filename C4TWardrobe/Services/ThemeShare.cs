using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace C4TWardrobe.Services;

internal sealed class ThemeData
{
    public string Design { get; set; } = "Standard";

    public Vector4 Bg { get; set; }

    public Vector4 LogBg { get; set; }

    public Vector4 Accent { get; set; }

    public Vector4 Glow { get; set; }

    public Vector4 Second { get; set; }

    public Vector4 Text { get; set; }

    public Vector4 Muted { get; set; }

    public Vector4 Input { get; set; }

    public bool BlueLogo { get; set; }

    public bool Corners { get; set; } = true;
}

internal sealed class ThemeShare : IDisposable
{
    private const string Prefix = "C4T.Theme.";

    private static readonly (string InternalName, string Display)[] Sources =
    {
        ("KitC4T", "KitC4T"),
        ("C4TChat", "C4TChat"),
        ("C4TWardrobe", "C4T Wardrobe"),
    };

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly string self;
    private readonly ICallGateProvider<string> provider;
    private readonly Dictionary<string, (bool Loaded, long At)> loaded = new();

    public ThemeShare(IDalamudPluginInterface pluginInterface, string self, Func<ThemeData> export)
    {
        this.pluginInterface = pluginInterface;
        this.self = self;
        provider = pluginInterface.GetIpcProvider<string>(Prefix + self);
        provider.RegisterFunc(() => Serialize(export()));
    }

    public IEnumerable<(string InternalName, string Display)> Others => Sources.Where(s => s.InternalName != self);

    public bool IsAvailable(string internalName)
    {
        var now = Environment.TickCount64;
        if (loaded.TryGetValue(internalName, out var cached) && now - cached.At < 3000)
        {
            return cached.Loaded;
        }

        var result = false;
        try
        {
            result = pluginInterface.InstalledPlugins.Any(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
        }

        loaded[internalName] = (result, now);
        return result;
    }

    public ThemeData? Fetch(string internalName)
    {
        try
        {
            return Parse(pluginInterface.GetIpcSubscriber<string>(Prefix + internalName).InvokeFunc());
        }
        catch
        {
            return null;
        }
    }

    private static string Serialize(ThemeData data) => JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["Design"] = data.Design,
        ["Bg"] = Hex(data.Bg),
        ["LogBg"] = Hex(data.LogBg),
        ["Accent"] = Hex(data.Accent),
        ["Glow"] = Hex(data.Glow),
        ["Second"] = Hex(data.Second),
        ["Text"] = Hex(data.Text),
        ["Muted"] = Hex(data.Muted),
        ["Input"] = Hex(data.Input),
        ["BlueLogo"] = data.BlueLogo ? "1" : "0",
        ["Corners"] = data.Corners ? "1" : "0",
    });

    private static ThemeData? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var values = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (values == null)
        {
            return null;
        }

        var fallback = new Vector4(0.5f, 0.5f, 0.5f, 1f);
        Vector4 Color(string key) => values.TryGetValue(key, out var text) && ParseHex(text) is { } color ? color : fallback;
        bool Flag(string key, bool defaultValue) => values.TryGetValue(key, out var text) ? text == "1" : defaultValue;
        return new ThemeData
        {
            Design = values.TryGetValue("Design", out var design) ? design : "Standard",
            Bg = Color("Bg"),
            LogBg = Color("LogBg"),
            Accent = Color("Accent"),
            Glow = Color("Glow"),
            Second = Color("Second"),
            Text = Color("Text"),
            Muted = Color("Muted"),
            Input = Color("Input"),
            BlueLogo = Flag("BlueLogo", false),
            Corners = Flag("Corners", true),
        };
    }

    private static string Hex(Vector4 c) =>
        $"#{(int)MathF.Round(Math.Clamp(c.X, 0f, 1f) * 255f):X2}{(int)MathF.Round(Math.Clamp(c.Y, 0f, 1f) * 255f):X2}{(int)MathF.Round(Math.Clamp(c.Z, 0f, 1f) * 255f):X2}";

    private static Vector4? ParseHex(string? text)
    {
        text = text?.Trim().TrimStart('#');
        if (text is not { Length: 6 } || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        return new Vector4(((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f, 1f);
    }

    public void Dispose()
    {
        try
        {
            provider.UnregisterFunc();
        }
        catch
        {
        }
    }
}
