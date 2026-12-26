using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility.Raii;
using KitC4T.Services;

namespace KitC4T.Windows;

internal static class SeatSettings
{
    private static readonly VirtualKey[] Ignored =
    {
        VirtualKey.LBUTTON, VirtualKey.RBUTTON, VirtualKey.MBUTTON, VirtualKey.XBUTTON1, VirtualKey.XBUTTON2,
        VirtualKey.CONTROL, VirtualKey.SHIFT, VirtualKey.MENU, VirtualKey.LCONTROL, VirtualKey.RCONTROL,
        VirtualKey.LSHIFT, VirtualKey.RSHIFT, VirtualKey.LMENU, VirtualKey.RMENU, VirtualKey.LWIN, VirtualKey.RWIN,
    };

    public static void Draw(Plugin plugin)
    {
        var config = plugin.Configuration;
        var seats = plugin.Seats;
        UiKit.Section(Loc.T("Seat.Header"));

        var enabled = config.SeatPromptEnabled;
        if (UiKit.Toggle(Loc.T("Seat.Enabled") + "##seatEnabled", ref enabled))
        {
            config.SeatPromptEnabled = enabled;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("Seat.EnabledHint"));
        if (!enabled)
        {
            seats.Capturing = false;
            return;
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Loc.T("Seat.Key"));
        ImGui.SameLine();
        var current = SeatService.KeyName((VirtualKey)config.SeatPromptKey, (SeatModifier)config.SeatPromptModifier);
        if (seats.Capturing)
        {
            ImGui.Button(Loc.T("Seat.KeyWaiting") + "##seatKey");
            Capture(plugin);
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("Seat.KeyCancel") + "##seatKeyCancel"))
            {
                seats.Capturing = false;
            }
        }
        else if (ImGui.Button(current + "##seatKey"))
        {
            seats.Capturing = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Loc.T("Seat.KeyTooltip"));
        }

        ImGui.Spacing();
        UiKit.Hint(Loc.T(seats.WardrobeLoaded ? "Seat.WardrobeEmotes" : "Seat.WardrobeMissing"));
        ImGui.Spacing();

        var swallow = config.SeatPromptSwallowKey;
        if (UiKit.Toggle(Loc.T("Seat.Swallow") + "##seatSwallow", ref swallow, Loc.T("Seat.SwallowTooltip")))
        {
            config.SeatPromptSwallowKey = swallow;
            plugin.SaveConfiguration();
        }

        var seatsOn = config.SeatPromptSeats;
        if (UiKit.Toggle(Loc.T("Seat.UseSeats") + "##seatSeats", ref seatsOn, Loc.T("Seat.UseSeatsTooltip")))
        {
            config.SeatPromptSeats = seatsOn;
            plugin.SaveConfiguration();
        }

        var doorsOn = config.SeatPromptDoors;
        if (UiKit.Toggle(Loc.T("Seat.Doors") + "##seatDoors", ref doorsOn, Loc.T("Seat.DoorsTooltip")))
        {
            config.SeatPromptDoors = doorsOn;
            plugin.SaveConfiguration();
        }

        if (doorsOn)
        {
            var confirm = config.SeatPromptAutoConfirm;
            if (UiKit.Toggle(Loc.T("Seat.AutoConfirm") + "##seatConfirm", ref confirm, Loc.T("Seat.AutoConfirmTooltip")))
            {
                config.SeatPromptAutoConfirm = confirm;
                plugin.SaveConfiguration();
            }
        }

        var menuKeys = config.SeatMenuKeys;
        if (UiKit.Toggle(Loc.T("Seat.MenuKeys", SeatService.KeyName((VirtualKey)config.SeatPromptKey, SeatModifier.None)) + "##seatMenuKeys", ref menuKeys, Loc.T("Seat.MenuKeysTooltip")))
        {
            config.SeatMenuKeys = menuKeys;
            plugin.SaveConfiguration();
        }

        var walls = config.SeatPromptHideBehindWalls;
        if (UiKit.Toggle(Loc.T("Seat.Walls") + "##seatWalls", ref walls, Loc.T("Seat.WallsTooltip")))
        {
            config.SeatPromptHideBehindWalls = walls;
            plugin.SaveConfiguration();
        }

        var nearby = config.SeatPromptShowNearby;
        if (UiKit.Toggle(Loc.T("Seat.Nearby") + "##seatNearby", ref nearby, Loc.T("Seat.NearbyTooltip")))
        {
            config.SeatPromptShowNearby = nearby;
            plugin.SaveConfiguration();
        }

        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var size = config.SeatPromptScale;
        if (ImGui.SliderFloat(Loc.T("Seat.Scale") + "##seatScale", ref size, 0.6f, 1.8f, "%.1fx"))
        {
            config.SeatPromptScale = size;
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted(Loc.T("Seat.UseHeader", SeatService.KeyName((VirtualKey)config.SeatPromptKey, (SeatModifier)config.SeatPromptModifier)));
        UiKit.Hint(Loc.T("Seat.UseHint"));
        UseToggle(plugin, "Seat.UseNpcs", "seatNpcs", () => config.SeatPromptNpcs, v => config.SeatPromptNpcs = v);
        UseToggle(plugin, "Seat.UseMarket", "seatMarket", () => config.SeatPromptMarket, v => config.SeatPromptMarket = v);
        UseToggle(plugin, "Seat.UseBell", "seatBell", () => config.SeatPromptBell, v => config.SeatPromptBell = v);
        UseToggle(plugin, "Seat.UseShard", "seatShard", () => config.SeatPromptShard, v => config.SeatPromptShard = v);
        UseToggle(plugin, "Seat.UsePlacard", "seatPlacard", () => config.SeatPromptPlacard, v => config.SeatPromptPlacard = v);
        UseToggle(plugin, "Seat.UseFurniture", "seatFurniture", () => config.SeatPromptFurniture, v => config.SeatPromptFurniture = v);
        UseToggle(plugin, "Seat.UseTreasure", "seatTreasure", () => config.SeatPromptTreasure, v => config.SeatPromptTreasure = v);
        UseToggle(plugin, "Seat.UseObjects", "seatObjects", () => config.SeatPromptObjects, v => config.SeatPromptObjects = v);
        UseToggle(plugin, "Seat.UseQuestObjects", "seatQuestObjects", () => config.SeatPromptQuestObjects, v => config.SeatPromptQuestObjects = v);
        UseToggle(plugin, "Seat.UseGather", "seatGather", () => config.SeatPromptGather, v => config.SeatPromptGather = v);
        UseToggle(plugin, "Seat.UseExits", "seatExits", () => config.SeatPromptExits, v => config.SeatPromptExits = v);
        UseToggle(plugin, "Seat.PlayerPetMinion", "playerPetMinion", () => config.PlayerMenuPetMinion, v => config.PlayerMenuPetMinion = v);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        UseToggle(plugin, "Seat.UsePlayers", "seatPlayers", () => config.SeatPromptPlayers, v => config.SeatPromptPlayers = v);
        UiKit.Hint(Loc.T("Seat.UsePlayersHint", SeatService.KeyName((VirtualKey)config.SeatPromptKey, (SeatModifier)config.SeatPromptModifier)));
        if (config.SeatPromptPlayers)
        {
            ImGui.Spacing();
            ImGui.TextUnformatted(Loc.T("Seat.PlayerPlugins"));
            UiKit.Hint(Loc.T("Seat.PlayerPluginsHint"));
            using (ImRaii.PushIndent())
            {
                UseToggle(plugin, "Seat.PlayerPluginSlappy", "playerSlappy", () => config.PlayerMenuSlappy, v => config.PlayerMenuSlappy = v);
                UseToggle(plugin, "Seat.PlayerPluginC4TChat", "playerC4TChat", () => config.PlayerMenuC4TChat, v => config.PlayerMenuC4TChat = v);
                UseToggle(plugin, "Seat.PlayerPluginTags", "playerPluginTags", () => config.PlayerMenuPluginTags, v => config.PlayerMenuPluginTags = v);
            }
        }
    }

    private static void UseToggle(Plugin plugin, string key, string id, Func<bool> get, Action<bool> set)
    {
        var value = get();
        if (UiKit.Toggle(Loc.T(key) + "##" + id, ref value))
        {
            set(value);
            plugin.SaveConfiguration();
        }
    }

    private static void Capture(Plugin plugin)
    {
        var keys = plugin.Seats.Keys;
        if (keys[VirtualKey.ESCAPE])
        {
            keys[VirtualKey.ESCAPE] = false;
            plugin.Seats.Capturing = false;
            return;
        }

        foreach (var key in keys.GetValidVirtualKeys())
        {
            if (Ignored.Contains(key) || key == VirtualKey.ESCAPE || !keys[key])
            {
                continue;
            }

            var modifier = keys[VirtualKey.CONTROL] ? SeatModifier.Ctrl
                : keys[VirtualKey.SHIFT] ? SeatModifier.Shift
                : keys[VirtualKey.MENU] ? SeatModifier.Alt
                : SeatModifier.None;
            plugin.Configuration.SeatPromptKey = (int)key;
            plugin.Configuration.SeatPromptModifier = (int)modifier;
            plugin.SaveConfiguration();
            keys[key] = false;
            plugin.Seats.Capturing = false;
            return;
        }
    }
}
