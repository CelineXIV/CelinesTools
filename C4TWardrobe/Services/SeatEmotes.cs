using System;
using System.Collections.Generic;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;

namespace C4TWardrobe.Services;

internal static class SeatEmotes
{
    public const ushort SitEmote = 50;
    public const ushort DozeEmote = 88;

    internal static string BaseCommandOf(string emoteKey) =>
        emoteKey == "e50" || emoteKey.StartsWith("idle-s_pose", StringComparison.Ordinal) ? "/sit"
        : emoteKey == "e88" || emoteKey.StartsWith("idle-l_pose", StringComparison.Ordinal) ? "/doze"
        : emoteKey;

    internal static ChairMarkerObjectType? SeatTypeOf(string emoteKey) => BaseCommandOf(emoteKey) switch
    {
        "/sit" => ChairMarkerObjectType.Chair,
        "/doze" => ChairMarkerObjectType.Bed,
        _ => null,
    };

    internal static ushort DefaultEmote(ChairMarkerObjectType type) => type == ChairMarkerObjectType.Bed ? DozeEmote : SitEmote;

    internal static bool Fits(EmoteCommand command, ChairMarkerObjectType type) => SeatTypeOf(command.EmoteKey) == type;
}

internal sealed class SeatEmoteIpc : IDisposable
{
    private readonly Plugin plugin;
    private readonly ICallGateProvider<int, bool> runEmote;
    private readonly ICallGateProvider<string> legacySettings;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICallGateSubscriber<bool> kitEnabled;
    private long kitCheckedAt;
    private bool kitActive;

    public SeatEmoteIpc(Plugin plugin, IDalamudPluginInterface pluginInterface)
    {
        this.plugin = plugin;
        this.pluginInterface = pluginInterface;
        kitEnabled = pluginInterface.GetIpcSubscriber<bool>("KitC4T.Seat.Enabled");
        runEmote = pluginInterface.GetIpcProvider<int, bool>("C4TWardrobe.Seat.RunEmote");
        runEmote.RegisterFunc(Run);
        legacySettings = pluginInterface.GetIpcProvider<string>("C4TWardrobe.Seat.LegacySettings");
        legacySettings.RegisterFunc(ExportLegacy);
    }

    public void Dispose()
    {
        runEmote.UnregisterFunc();
        legacySettings.UnregisterFunc();
    }

    public bool KitPromptActive
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - kitCheckedAt < 2000)
            {
                return kitActive;
            }

            kitCheckedAt = now;
            kitActive = false;
            foreach (var installed in pluginInterface.InstalledPlugins)
            {
                if (installed.IsLoaded && string.Equals(installed.InternalName, "KitC4T", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        kitActive = kitEnabled.InvokeFunc();
                    }
                    catch
                    {
                        kitActive = false;
                    }

                    break;
                }
            }

            return kitActive;
        }
    }

    private bool Run(int type)
    {
        var seatType = type == 1 ? ChairMarkerObjectType.Bed : ChairMarkerObjectType.Chair;
        var config = plugin.Configuration;
        var action = seatType == ChairMarkerObjectType.Bed ? config.SeatBedAction : config.SeatChairAction;
        if (!action.StartsWith("cmd:", StringComparison.Ordinal))
        {
            return false;
        }

        var entry = config.EmoteCommands.Find(c => string.Equals(c.Command, action[4..], StringComparison.OrdinalIgnoreCase));
        if (entry == null || !SeatEmotes.Fits(entry, seatType))
        {
            return false;
        }

        plugin.Emotes.Run(entry);
        return true;
    }

    private string ExportLegacy()
    {
        var c = plugin.Configuration;
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["Enabled"] = c.SeatPromptEnabled,
            ["Key"] = c.SeatPromptKey,
            ["Modifier"] = c.SeatPromptModifier,
            ["SwallowKey"] = c.SeatPromptSwallowKey,
            ["HideBehindWalls"] = c.SeatPromptHideBehindWalls,
            ["ShowNearby"] = c.SeatPromptShowNearby,
            ["Scale"] = c.SeatPromptScale,
            ["Doors"] = c.SeatPromptDoors,
            ["AutoConfirm"] = c.SeatPromptAutoConfirm,
            ["MenuKeys"] = c.SeatMenuKeys,
            ["Npcs"] = c.SeatPromptNpcs,
            ["Market"] = c.SeatPromptMarket,
            ["Bell"] = c.SeatPromptBell,
            ["Shard"] = c.SeatPromptShard,
            ["Placard"] = c.SeatPromptPlacard,
        });
    }
}
