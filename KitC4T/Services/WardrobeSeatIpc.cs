using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace KitC4T.Services;

internal sealed class WardrobeSeatIpc
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICallGateSubscriber<int, bool> runEmote;
    private readonly ICallGateSubscriber<string> legacySettings;
    private long checkedAt;
    private bool loaded;

    public WardrobeSeatIpc(IDalamudPluginInterface pluginInterface)
    {
        this.pluginInterface = pluginInterface;
        runEmote = pluginInterface.GetIpcSubscriber<int, bool>("C4TWardrobe.Seat.RunEmote");
        legacySettings = pluginInterface.GetIpcSubscriber<string>("C4TWardrobe.Seat.LegacySettings");
    }

    public bool IsLoaded
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - checkedAt < 3000)
            {
                return loaded;
            }

            checkedAt = now;
            loaded = false;
            foreach (var plugin in pluginInterface.InstalledPlugins)
            {
                if (plugin.IsLoaded && string.Equals(plugin.InternalName, "C4TWardrobe", StringComparison.OrdinalIgnoreCase))
                {
                    loaded = true;
                    break;
                }
            }

            return loaded;
        }
    }

    public bool TryRunSeatEmote(int type)
    {
        if (!IsLoaded)
        {
            return false;
        }

        try
        {
            return runEmote.InvokeFunc(type);
        }
        catch
        {
            return false;
        }
    }

    public string? LegacySettings()
    {
        if (!IsLoaded)
        {
            return null;
        }

        try
        {
            return legacySettings.InvokeFunc();
        }
        catch
        {
            return null;
        }
    }
}

internal static class SeatSettingsImport
{
    public static bool Apply(string json, Configuration config)
    {
        Dictionary<string, JsonElement>? values;
        try
        {
            values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
        }
        catch
        {
            return false;
        }

        if (values == null || values.Count == 0)
        {
            return false;
        }

        bool Bool(string key, bool current) => values.TryGetValue(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : current;
        int Int(string key, int current) => values.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : current;
        float Float(string key, float current) => values.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : current;

        config.SeatPromptEnabled = Bool("Enabled", config.SeatPromptEnabled);
        config.SeatPromptKey = Int("Key", config.SeatPromptKey);
        config.SeatPromptModifier = Int("Modifier", config.SeatPromptModifier);
        config.SeatPromptSwallowKey = Bool("SwallowKey", config.SeatPromptSwallowKey);
        config.SeatPromptHideBehindWalls = Bool("HideBehindWalls", config.SeatPromptHideBehindWalls);
        config.SeatPromptShowNearby = Bool("ShowNearby", config.SeatPromptShowNearby);
        config.SeatPromptScale = Math.Clamp(Float("Scale", config.SeatPromptScale), 0.6f, 1.8f);
        config.SeatPromptDoors = Bool("Doors", config.SeatPromptDoors);
        config.SeatPromptAutoConfirm = Bool("AutoConfirm", config.SeatPromptAutoConfirm);
        config.SeatMenuKeys = Bool("MenuKeys", config.SeatMenuKeys);
        config.SeatPromptNpcs = Bool("Npcs", config.SeatPromptNpcs);
        config.SeatPromptMarket = Bool("Market", config.SeatPromptMarket);
        config.SeatPromptBell = Bool("Bell", config.SeatPromptBell);
        config.SeatPromptShard = Bool("Shard", config.SeatPromptShard);
        config.SeatPromptPlacard = Bool("Placard", config.SeatPromptPlacard);
        return true;
    }
}
