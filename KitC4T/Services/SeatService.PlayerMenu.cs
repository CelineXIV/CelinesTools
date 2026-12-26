using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using KitC4T.Windows;

namespace KitC4T.Services;

internal sealed unsafe partial class SeatService
{
    private readonly List<string> loadedPlugins = new();
    private long loadedPluginsAt;
    private string playerMenuName = string.Empty;
    private string playerMenuHomeWorld = string.Empty;
    private string? playerMenuWorld;
    private string? playerMenuTitle;
    private Vector4? playerMenuTitleColor;
    private ulong playerMenuContentId;
    private nint handHoldTarget;
    private long slappyHoldSeenAt;
    private long handHoldRequestedAt;

    private bool SlappyHolding => slappyHoldSeenAt != 0 && Environment.TickCount64 - slappyHoldSeenAt < 600;
    private uint playerMenuEntityId;
    private ushort playerMenuWorldId;
    private uint[]? nativeMenuRows;
    private long nativeMenuSince;
    private nint nativeMenuTarget;
    private long searchInfoCheckAt;

    private const uint RequestMeldRow = 4437;
    private InfoProxyCommonList.CharacterData* searchInfoData;

    private void RunSearchInfo()
    {
        var agent = AgentDetail.Instance();
        var obj = FindObject(playerMenuTarget);
        if (agent == null || playerMenuContentId == 0 || obj is not IPlayerCharacter character)
        {
            return;
        }

        if (searchInfoData == null)
        {
            searchInfoData = (InfoProxyCommonList.CharacterData*)System.Runtime.InteropServices.Marshal.AllocHGlobal(sizeof(InfoProxyCommonList.CharacterData));
        }

        System.Runtime.CompilerServices.Unsafe.InitBlockUnaligned(searchInfoData, 0, (uint)sizeof(InfoProxyCommonList.CharacterData));
        searchInfoData->ContentId = playerMenuContentId;
        searchInfoData->HomeWorld = (ushort)character.HomeWorld.RowId;
        searchInfoData->CurrentWorld = (ushort)character.CurrentWorld.RowId;
        searchInfoData->Job = (byte)character.ClassJob.RowId;
        var name = System.Text.Encoding.UTF8.GetBytes(character.Name.TextValue);
        var span = searchInfoData->Name;
        for (var i = 0; i < name.Length && i < span.Length - 1; i++)
        {
            span[i] = name[i];
        }

        agent->OpenForCharacterData(searchInfoData, null, 0);
        searchInfoCheckAt = Environment.TickCount64 + 2000;
    }

    private void CheckSearchInfo()
    {
        if (searchInfoCheckAt == 0 || Environment.TickCount64 < searchInfoCheckAt)
        {
            return;
        }

        searchInfoCheckAt = 0;
        var manager = RaptureAtkUnitManager.Instance();
        var detail = manager != null ? manager->GetAddonByName("SocialDetailB") : null;
        if (detail != null && detail->IsVisible)
        {
            return;
        }

        plugin.Log.Info("[KitC4T] Suchinfo-Fenster wurde nicht geöffnet.");
        SendCommand("/echo [KitC4T] " + Loc.T("PlayerMenu.NotAvailable"));
    }

    private void RunNativeMenu(params uint[] addonRows)
    {
        var hud = AgentHUD.Instance();
        if (hud == null || FindObject(playerMenuTarget) == null)
        {
            return;
        }

        var targets = TargetSystem.Instance();
        if (targets != null)
        {
            targets->Target = (GameObjectStruct*)playerMenuTarget;
        }

        nativeMenuRows = addonRows;
        nativeMenuTarget = playerMenuTarget;
        nativeMenuSince = Environment.TickCount64;
        hud->OpenContextMenuFromTarget((GameObjectStruct*)playerMenuTarget);
    }

    private void UpdateNativeMenu()
    {
        CheckSearchInfo();
        if (nativeMenuRows == null)
        {
            return;
        }

        var manager = RaptureAtkUnitManager.Instance();
        var menu = manager != null ? manager->GetAddonByName("ContextMenu") : null;
        if (menu != null && menu->IsVisible)
        {
            menu->IsVisible = false;
        }

        var context = AgentContext.Instance();
        if (context != null && SelectNativeItem(context, nativeMenuRows, Environment.TickCount64 - nativeMenuSince > 1400))
        {
            nativeMenuRows = null;
            return;
        }

        if (Environment.TickCount64 - nativeMenuSince > 1500)
        {
            nativeMenuRows = null;
            if (menu != null)
            {
                menu->Close(true);
            }

            SendCommand("/echo [KitC4T] " + Loc.T("PlayerMenu.NotAvailable"));
        }
    }

    private bool SelectNativeItem(AgentContext* context, uint[] rows, bool logMissing)
    {
        var labels = new List<string>();
        var sheet = data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        foreach (var row in rows)
        {
            var text = sheet.GetRowOrDefault(row)?.Text.ExtractText();
            if (!string.IsNullOrEmpty(text))
            {
                labels.Add(text);
            }
        }

        var index = 0;
        var found = -1;
        var seen = new List<string>();
        foreach (ref readonly var param in context->MainContextMenu.EventParams)
        {
            if (param.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString))
            {
                continue;
            }

            var text = param.GetValueAsString();
            seen.Add(text);
            if (found < 0 && labels.Exists(l => text.Contains(l, StringComparison.OrdinalIgnoreCase)))
            {
                found = index;
            }

            index++;
        }

        if (found < 0)
        {
            if (logMissing)
            {
                plugin.Log.Info($"[KitC4T] Spielmenü: \"{string.Join("/", labels)}\" nicht gefunden in [{string.Join(" | ", seen)}]");
            }

            return false;
        }

        var values = stackalloc AtkValue[5];
        values[0].Type = AtkValueType.Int;
        values[0].Int = 0;
        values[1].Type = AtkValueType.Int;
        values[1].Int = found;
        values[2].Type = AtkValueType.UInt;
        values[2].UInt = 0;
        values[3].Type = AtkValueType.Undefined;
        values[4].Type = AtkValueType.Undefined;
        var result = stackalloc AtkValue[1];
        context->ReceiveEvent(result, values, 5, 0);
        return true;
    }

    private bool PluginLoaded(params string[] needles)
    {
        var now = Environment.TickCount64;
        if (loadedPluginsAt == 0 || now - loadedPluginsAt > 5000)
        {
            loadedPluginsAt = now;
            loadedPlugins.Clear();
            foreach (var installed in plugin.PluginInterface.InstalledPlugins)
            {
                if (installed.IsLoaded)
                {
                    loadedPlugins.Add((installed.InternalName + "|" + installed.Name).ToLowerInvariant());
                }
            }
        }

        foreach (var entry in loadedPlugins)
        {
            foreach (var needle in needles)
            {
                if (entry.Contains(needle, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void OpenPlayerMenu(nint address)
    {
        var obj = FindObject(address);
        if (obj == null)
        {
            return;
        }

        playerMenuTarget = address;
        playerMenuName = obj.Name.TextValue;
        playerMenuHomeWorld = string.Empty;
        playerMenuWorld = null;
        playerMenuContentId = ((Character*)address)->ContentId;
        playerMenuEntityId = obj.EntityId;
        playerMenuWorldId = 0;
        if (obj is IPlayerCharacter character)
        {
            playerMenuHomeWorld = character.HomeWorld.ValueNullable?.Name.ExtractText() ?? string.Empty;
            playerMenuWorldId = (ushort)character.HomeWorld.RowId;
            if (plugin.ObjectTable.LocalPlayer is { } self && self.HomeWorld.RowId != character.HomeWorld.RowId && playerMenuHomeWorld.Length > 0)
            {
                playerMenuWorld = playerMenuHomeWorld;
            }
        }

        ReadHonorificTitle(obj.ObjectIndex);
        playerMenuJustOpened = true;
        playerMenuKeyWas = true;
    }

    private void ClosePlayerMenu()
    {
        playerMenuTarget = 0;
        playerMenuName = string.Empty;
        playerMenuTitle = null;
    }

    private void ReadHonorificTitle(ushort objectIndex)
    {
        playerMenuTitle = null;
        playerMenuTitleColor = null;
        if (!PluginLoaded("honorific"))
        {
            return;
        }

        try
        {
            var json = plugin.PluginInterface.GetIpcSubscriber<int, string>("Honorific.GetCharacterTitle").InvokeFunc(objectIndex);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("Title", out var title) || title.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(title.GetString()))
            {
                return;
            }

            playerMenuTitle = title.GetString();
            if (root.TryGetProperty("Color", out var color) && color.ValueKind == JsonValueKind.Object
                && color.TryGetProperty("X", out var x) && color.TryGetProperty("Y", out var y) && color.TryGetProperty("Z", out var z))
            {
                playerMenuTitleColor = new Vector4(x.GetSingle(), y.GetSingle(), z.GetSingle(), 1f);
            }
        }
        catch (Exception)
        {
            playerMenuTitle = null;
            playerMenuTitleColor = null;
        }
    }

    private void DrawPlayerMenu()
    {
        if (playerMenuTarget == 0)
        {
            return;
        }

        var target = FindObject(playerMenuTarget);
        if (target == null)
        {
            ClosePlayerMenu();
            return;
        }

        if (gameGui.WorldToScreen(PlayerAnchor(target), out var screen))
        {
            playerMenuScreen = screen;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var accent = UiKit.Accent;
        ImGui.SetNextWindowPos(playerMenuScreen, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        if (playerMenuJustOpened)
        {
            ImGui.SetNextWindowFocus();
        }

        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, 10f * scale)
            .Push(ImGuiStyleVar.WindowPadding, new Vector2(8f, 7f) * scale)
            .Push(ImGuiStyleVar.WindowBorderSize, 1f)
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 2f) * scale)
            .Push(ImGuiStyleVar.WindowMinSize, Vector2.One);
        using var color = ImRaii.PushColor(ImGuiCol.Border, accent with { W = 0.55f })
            .Push(ImGuiCol.WindowBg, new Vector4(0.08f, 0.08f, 0.1f, 0.94f))
            .Push(ImGuiCol.Separator, accent with { W = 0.25f });

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoDocking;
        if (ImGui.Begin("##kitc4tPlayerMenu", flags))
        {
            var close = DrawPlayerMenuHeader(scale);
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            close |= DrawGameItems();
            close |= DrawPluginItems();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            if (UiKit.MenuItem(FontAwesomeIcon.Times, Loc.T("PlayerMenu.Close"), shortcut: KeyName((VirtualKey)Config.SeatPromptKey, SeatModifier.None)))
            {
                close = true;
            }

            if (!playerMenuJustOpened
                && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                && !ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
            {
                close = true;
            }

            if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                close = true;
            }

            if (close)
            {
                ClosePlayerMenu();
            }
        }

        ImGui.End();
        playerMenuJustOpened = false;
    }

    private bool DrawPlayerMenuHeader(float scale)
    {
        ImGui.Dummy(new Vector2(190f * scale, 0f));
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            ImGui.TextColored(UiKit.Accent, FontAwesomeIcon.User.ToIconString());
        }

        ImGui.SameLine();
        ImGui.TextUnformatted(playerMenuName);
        if (playerMenuWorld != null)
        {
            ImGui.SameLine(0f, 3f * scale);
            ImGui.TextColored(UiKit.Muted, "@" + playerMenuWorld);
        }

        if (playerMenuTitle != null)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetFrameHeight() - ImGui.GetStyle().FramePadding.X);
            ImGui.TextColored(playerMenuTitleColor ?? UiKit.Muted, playerMenuTitle);
        }

        return false;
    }

    private void WatchSlappyHold()
    {
        if (handHoldTarget == 0 && playerMenuTarget == 0)
        {
            return;
        }

        var window = ImGuiP.FindWindowByName("###GrabbySlappyHoldHands");
        if (!window.IsNull && window.WasActive)
        {
            slappyHoldSeenAt = Environment.TickCount64;
        }
    }

    private void UpdateHandHold()
    {
        if (handHoldTarget == 0)
        {
            return;
        }

        if (!SlappyHolding && Environment.TickCount64 - handHoldRequestedAt > 15000)
        {
            handHoldTarget = 0;
            return;
        }

        var self = plugin.ObjectTable.LocalPlayer;
        var other = FindObject(handHoldTarget);
        if (self == null || other == null || other.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Pc
            || Flat(other.Position - self.Position) > 10f || !PluginLoaded("grabbyslappy", "slappy"))
        {
            handHoldTarget = 0;
        }
    }

    private bool DrawGameItems()
    {
        if (UiKit.MenuItem(FontAwesomeIcon.Comment, Loc.T("PlayerMenu.Whisper")))
        {
            var target = playerMenuHomeWorld.Length > 0 ? playerMenuName + "@" + playerMenuHomeWorld : playerMenuName;
            if (!(plugin.C4TChat.Available && plugin.C4TChat.OpenWhisper(target)))
            {
                SendCommand("/tell " + target);
            }

            return true;
        }

        var menuTarget = FindObject(playerMenuTarget);
        var flags = menuTarget is IPlayerCharacter pc ? pc.StatusFlags : StatusFlags.None;
        var group = GroupManager.Instance();
        var inParty = flags.HasFlag(StatusFlags.PartyMember) || (group != null && group->MainGroup.IsEntityIdInParty(playerMenuEntityId));
        var self = plugin.ObjectTable.LocalPlayer;
        var leader = group != null && self != null && group->MainGroup.MemberCount > 0 && group->MainGroup.IsEntityIdPartyLeader(self.EntityId);
        if (!inParty && UiKit.MenuItem(FontAwesomeIcon.UserPlus, Loc.T("PlayerMenu.Invite")))
        {
            RunOnTarget("/pcmd add <t>");
            return true;
        }

        if (inParty && leader && UiKit.MenuItem(FontAwesomeIcon.UserMinus, Loc.T("PlayerMenu.Kick")))
        {
            RunOnTarget("/pcmd kick <t>");
            return true;
        }

        if (!flags.HasFlag(StatusFlags.Friend) && UiKit.MenuItem(FontAwesomeIcon.UserFriends, Loc.T("PlayerMenu.Friend")))
        {
            RunOnTarget("/flist add <t>");
            return true;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.ShoePrints, Loc.T("PlayerMenu.Follow")))
        {
            RunOnTarget("/follow <t>");
            return true;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Search, Loc.T("PlayerMenu.Examine")))
        {
            var inspect = AgentInspect.Instance();
            if (inspect != null)
            {
                inspect->ExamineCharacter(playerMenuEntityId, false);
            }

            return true;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.InfoCircle, Loc.T("PlayerMenu.SearchInfo")))
        {
            RunSearchInfo();
            return true;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.Gem, Loc.T("PlayerMenu.Meld")))
        {
            RunNativeMenu(RequestMeldRow);
            return true;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.ExchangeAlt, Loc.T("PlayerMenu.Trade")))
        {
            var inventory = InventoryManager.Instance();
            if (inventory != null)
            {
                inventory->SendTradeRequest(playerMenuEntityId);
            }

            return true;
        }

        if (UiKit.MenuItem(FontAwesomeIcon.IdCard, Loc.T("PlayerMenu.Plate")))
        {
            var card = AgentCharaCard.Instance();
            if (card != null && FindObject(playerMenuTarget) != null)
            {
                card->OpenCharaCard((GameObjectStruct*)playerMenuTarget);
            }

            return true;
        }

        return false;
    }

    private void PetMinion(nint minion)
    {
        var targets = TargetSystem.Instance();
        if (targets == null || FindObject(minion) == null)
        {
            return;
        }

        targets->Target = (GameObjectStruct*)minion;
        SendCommand("/pet");
    }

    private void RunOnTarget(string command)
    {
        var targets = TargetSystem.Instance();
        if (targets == null || FindObject(playerMenuTarget) == null)
        {
            return;
        }

        targets->Target = (GameObjectStruct*)playerMenuTarget;
        SendCommand(command);
    }

    private string? PluginTag(string name) => Config.PlayerMenuPluginTags ? name : null;

    private bool DrawPluginItems()
    {
        var slappy = Config.PlayerMenuSlappy && PluginLoaded("grabbyslappy", "slappy");
        var card = Config.PlayerMenuC4TChat && plugin.C4TChat.Available;
        if (!slappy && !card)
        {
            return false;
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        var close = false;
        if (slappy)
        {
            var holding = SlappyHolding && (handHoldTarget == playerMenuTarget || handHoldTarget == 0);
            if (UiKit.MenuItem(holding ? FontAwesomeIcon.HandPaper : FontAwesomeIcon.HandHoldingHeart, Loc.T(holding ? "PlayerMenu.ReleaseHand" : "PlayerMenu.HoldHands"), shortcut: PluginTag("Slappy")))
            {
                RunOnTarget("/slappy hold");
                handHoldTarget = holding ? 0 : playerMenuTarget;
                handHoldRequestedAt = holding ? 0 : Environment.TickCount64;
                if (holding)
                {
                    slappyHoldSeenAt = 0;
                }

                close = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T(holding ? "PlayerMenu.ReleaseHandTooltip" : "PlayerMenu.HoldHandsTooltip"));
            }

            if (UiKit.MenuItem(FontAwesomeIcon.Kiss, Loc.T("PlayerMenu.Kiss"), shortcut: PluginTag("Slappy")))
            {
                RunOnTarget("/slappy kiss target");
                close = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("PlayerMenu.KissTooltip"));
            }
        }

        if (card && UiKit.MenuItem(FontAwesomeIcon.AddressCard, Loc.T("PlayerMenu.PlayerCard"), shortcut: PluginTag("C4TChat")))
        {
            plugin.C4TChat.OpenPlayerCard(playerMenuName, playerMenuHomeWorld, playerMenuContentId);
            close = true;
        }

        return close;
    }
}
