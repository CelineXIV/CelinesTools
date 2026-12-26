using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using FFXIVClientStructs.Interop;
using FFXIVClientStructs.STD;
using LuminaEmote = Lumina.Excel.Sheets.Emote;
using LuminaEObjName = Lumina.Excel.Sheets.EObjName;
using LuminaAetheryte = Lumina.Excel.Sheets.Aetheryte;
using LuminaCustomTalk = Lumina.Excel.Sheets.CustomTalk;
using LuminaHousingFurniture = Lumina.Excel.Sheets.HousingFurniture;
using LuminaHousingYardObject = Lumina.Excel.Sheets.HousingYardObject;
using LuminaEObj = Lumina.Excel.Sheets.EObj;
using LuminaENpcBase = Lumina.Excel.Sheets.ENpcBase;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using AtkUnitBase = FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase;
using AtkComponentList = FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentList;
using AtkValue = FFXIVClientStructs.FFXIV.Component.GUI.AtkValue;
using AtkValueType = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType;
using AtkComponentTreeList = FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentTreeList;
using AtkComponentTreeListItem = FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentTreeListItem;
using AtkComponentListItemRenderer = FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentListItemRenderer;
using TreeListItemType = FFXIVClientStructs.FFXIV.Component.GUI.TreeListItemType;
using TreeListItemState = FFXIVClientStructs.FFXIV.Component.GUI.TreeListItemState;
using AtkComponentNode = FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentNode;
using ComponentType = FFXIVClientStructs.FFXIV.Component.GUI.ComponentType;
using AtkEvent = FFXIVClientStructs.FFXIV.Component.GUI.AtkEvent;
using AtkEventData = FFXIVClientStructs.FFXIV.Component.GUI.AtkEventData;
using AtkEventListener = FFXIVClientStructs.FFXIV.Component.GUI.AtkEventListener;
using AtkEventStateFlags = FFXIVClientStructs.FFXIV.Component.GUI.AtkEventStateFlags;
using AtkEventType = FFXIVClientStructs.FFXIV.Component.GUI.AtkEventType;
using AtkStage = FFXIVClientStructs.FFXIV.Component.GUI.AtkStage;

namespace KitC4T.Services;

internal enum SeatModifier
{
    None,
    Ctrl,
    Shift,
    Alt,
}

internal sealed unsafe partial class SeatService : IDisposable
{
    public const float Reach = 1.9f;
    public const float DoorReach = 3f;
    public const float NpcReach = 2.6f;
    public const float PetReach = 1.1f;
    public const float PlacardReach = 1.3f;
    private const float InteractableStickiness = 0.12f;
    private const float MaxHeight = 1.2f;
    private const float ScanRadius = 30f;
    private const ushort SitEmote = 50;
    private const ushort GroundSitEmote = 52;
    private const ushort DozeEmote = 88;

    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IKeyState keyState;
    private readonly IDataManager data;
    private readonly IGameGui gameGui;
    private readonly WardrobeSeatIpc wardrobe;
    private readonly long startedAt = Environment.TickCount64;
    private long nextImportTry;
    private readonly Dalamud.Plugin.Ipc.ICallGateProvider<bool> enabledProvider;
    private readonly List<Seat> seats = new();
    private readonly Dictionary<ushort, string> commands = new();
    private readonly List<(nint Address, Vector3 Position, Vector3 Forward, bool Exit, Vector3 Anchor)> doors = new();
    private HashSet<uint>? entranceIds;
    private Dictionary<uint, PromptKind>? objectKinds;
    private readonly Dictionary<uint, string> furnitureActions = new();
    private Dictionary<uint, (PromptKind Kind, string Key)>? eventObjects;
    private readonly Dictionary<uint, string?> npcActions = new();
    private HashSet<uint>? shardAetherytes;
    private HashSet<uint>? exitIds;
    private nint targetDoor;
    private nint lastInteractablePick;
    private long confirmUntil;
    private long lastScan;
    private long settleUntil;
    private uint lastTerritory;
    private long sentAt;
    private bool keyWasDown;
    private long menuArmUntil;
    private nint menuAddon;
    private int menuIndex;
    private nint gatherAddon;
    private int gatherIndex;
    private bool gatherUpWas;
    private bool gatherDownWas;
    private bool gatherConfirmWas;
    private long gatherSince;
    private long menuSince;
    private bool menuUpWas;
    private bool menuDownWas;
    private bool menuConfirmWas;
    private uint telepotCallback;
    private nint telepotAddon;
    private long telepotSecondAt;
    private bool menuSession;
    private bool talkActive;
    private bool talkConfirmWas;
    private long talkSince;
    private bool swallowing;
    private float fade;
    private Seat? shownSeat;
    private PromptKind shownPrompt;
    private string? promptLabel;
    private string? shownLabel;
    private HashSet<string>? bellNames;
    private bool resetDisplay;

    public SeatService(Plugin plugin, IFramework framework, IClientState clientState, ICondition condition, IKeyState keyState, IDataManager data, IGameGui gameGui, WardrobeSeatIpc wardrobe)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.clientState = clientState;
        this.condition = condition;
        this.keyState = keyState;
        this.data = data;
        this.gameGui = gameGui;
        this.wardrobe = wardrobe;
        enabledProvider = plugin.PluginInterface.GetIpcProvider<bool>("KitC4T.Seat.Enabled");
        enabledProvider.RegisterFunc(() => plugin.Configuration.SeatPromptEnabled);
        framework.Update += OnUpdate;
    }

    internal sealed record Seat(Vector3 Position, Vector3 Forward, ChairMarkerObjectType Type, Vector3? Anchor = null, ChairMarkerEnableFlags Flags = ChairMarkerEnableFlags.Front);

    internal enum PromptKind
    {
        None,
        Sit,
        LieDown,
        StandUp,
        Enter,
        Leave,
        Talk,
        Market,
        Bell,
        Shard,
        Placard,
        Aetheryte,
        Player,
        Pillion,
        Dismount,
        Furniture,
        Treasure,
        Gather,
        Pet,
        Object,
        Quest,
    }

    public PromptKind Prompt { get; private set; }

    public Seat? Target { get; private set; }

    public IReadOnlyList<Seat> Seats => seats;

    public bool Capturing { get; set; }

    public IKeyState Keys => keyState;

    public bool WardrobeLoaded => wardrobe.IsLoaded;

    private Configuration Config => plugin.Configuration;

    public void Dispose()
    {
        enabledProvider.UnregisterFunc();
        framework.Update -= OnUpdate;
    }

    public static string KeyName(VirtualKey key, SeatModifier modifier)
    {
        var name = key switch
        {
            >= VirtualKey.KEY_0 and <= VirtualKey.KEY_9 => ((char)(int)key).ToString(),
            >= VirtualKey.A and <= VirtualKey.Z => ((char)(int)key).ToString(),
            VirtualKey.SPACE => "Space",
            VirtualKey.RETURN => "Enter",
            VirtualKey.TAB => "Tab",
            _ => key.ToString().Replace("KEY_", string.Empty),
        };

        return modifier switch
        {
            SeatModifier.Ctrl => "Strg+" + name,
            SeatModifier.Shift => "Shift+" + name,
            SeatModifier.Alt => "Alt+" + name,
            _ => name,
        };
    }

    private void OnUpdate(IFramework _)
    {
        Prompt = PromptKind.None;
        Target = null;
        targetDoor = 0;
        playerCandidate = 0;
        promptLabel = null;
        TryImportFromWardrobe(Environment.TickCount64);
        ConfirmPending();
        UpdateHandHold();
        UpdateNativeMenu();
        if (HandleMenu())
        {
            ReleaseKey();
            return;
        }

        if (UpdatePlayerMenu())
        {
            return;
        }

        if (!Config.SeatPromptEnabled || !clientState.IsLoggedIn || Capturing)
        {
            ReleaseKey();
            return;
        }

        var player = plugin.ObjectTable.LocalPlayer;
        var now = Environment.TickCount64;
        var territory = (uint)clientState.TerritoryType;
        if (territory != lastTerritory || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
        {
            lastTerritory = territory;
            handHoldTarget = 0;
            settleUntil = now + 2000;
            resetDisplay = true;
        }

        if (player != null && now >= settleUntil && Config.SeatPromptPlayers
            && (condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.Mounted])
            && !MenuBlocked())
        {
            seats.Clear();
            doors.Clear();
            lastScan = 0;
            if (condition[ConditionFlag.RidingPillion])
            {
                Prompt = PromptKind.Dismount;
                Target = new Seat(player.Position, Forward(player.Rotation), ChairMarkerObjectType.Chair, PassengerAnchor(player));
            }

            if (!condition[ConditionFlag.InFlight] && !condition[ConditionFlag.Swimming] && !condition[ConditionFlag.Diving]
                && NearestPlayer(player, OwnMountReach(player), false) is { } near)
            {
                playerCandidate = near.Address;
                playerCandidateAnchor = near.Anchor;
                if (Prompt == PromptKind.None)
                {
                    Target = new Seat(near.Position, Forward(near.Rotation), ChairMarkerObjectType.Chair, near.Anchor);
                    targetDoor = near.Address;
                    Prompt = PromptKind.Player;
                }
            }

            HandleKey(EmoteController.PoseType.Idle);
            return;
        }

        if (player != null && now >= settleUntil && InDuty() && !Blocked(true) && (Config.SeatPromptTreasure || Config.SeatPromptExits))
        {
            seats.Clear();
            doors.Clear();
            lastScan = 0;
            if (now - sentAt >= 1500 && NearestInteractable(player, true) is { } loot)
            {
                Target = new Seat(loot.Position, Forward(loot.Rotation), ChairMarkerObjectType.Chair, loot.Anchor);
                targetDoor = loot.Address;
                Prompt = loot.Kind;
                promptLabel = loot.Label;
            }

            HandleKey(EmoteController.PoseType.Idle);
            return;
        }

        if (player == null || Blocked() || now < settleUntil)
        {
            seats.Clear();
            doors.Clear();
            lastScan = 0;
            ReleaseKey();
            return;
        }

        if (now - lastScan > 500)
        {
            lastScan = now;
            Scan(player.Position);
            ScanDoors(player.Position);
        }

        var character = (Character*)player.Address;
        var pose = character->EmoteController.CurrentPoseType;
        if (now - sentAt < 1500)
        {
            HandleKey(pose);
            return;
        }

        if (pose is EmoteController.PoseType.Sit or EmoteController.PoseType.Doze)
        {
            Prompt = PromptKind.StandUp;
            Target = new Seat(player.Position, Forward(player.Rotation), pose == EmoteController.PoseType.Doze ? ChairMarkerObjectType.Bed : ChairMarkerObjectType.Chair);
        }
        else if (pose == EmoteController.PoseType.GroundSit)
        {
            Target = null;
        }
        else
        {
            var position = player.Position;
            Target = !Config.SeatPromptSeats ? null : seats
                .Where(s => Flat(s.Position - position) <= Reach && MathF.Abs(s.Position.Y - position.Y) <= MaxHeight)
                .OrderBy(s => Flat(s.Position - position))
                .FirstOrDefault();
            if (Target != null && Config.SeatPromptHideBehindWalls && !Visible(Target.Position))
            {
                Target = null;
            }

            if (Target != null)
            {
                Prompt = Target.Type == ChairMarkerObjectType.Bed ? PromptKind.LieDown : PromptKind.Sit;
            }

            var door = doors
                .Where(d => Flat(d.Position - position) <= DoorReach && MathF.Abs(d.Position.Y - position.Y) <= 2.5f)
                .OrderBy(d => Flat(d.Position - position))
                .FirstOrDefault();
            if (door.Address != 0 && (Target == null || Flat(door.Position - position) < Flat(Target.Position - position)))
            {
                Target = new Seat(door.Position, door.Forward, ChairMarkerObjectType.Chair, door.Anchor);
                targetDoor = door.Address;
                Prompt = door.Exit ? PromptKind.Leave : PromptKind.Enter;
            }

            if (AnyInteractableEnabled && NearestInteractable(player, false) is { } use
                && (use.Targeted || Target == null || Flat(use.Position - position) < Flat(Target.Position - position)))
            {
                Target = new Seat(use.Position, Forward(use.Rotation), ChairMarkerObjectType.Chair, use.Anchor);
                targetDoor = use.Address;
                Prompt = use.Kind;
                promptLabel = use.Label;
            }
        }

        var nearbyPlayer = Config.SeatPromptPlayers ? NearestPlayer(player) : null;
        if (nearbyPlayer is { Pillion: true } mounted)
        {
            playerCandidate = mounted.Address;
            playerCandidateAnchor = mounted.Anchor;
            if (Target == null || Prompt == PromptKind.None || Flat(mounted.Position - player.Position) < Flat(Target.Position - player.Position))
            {
                Target = new Seat(mounted.Position, Forward(mounted.Rotation), ChairMarkerObjectType.Chair, mounted.Anchor);
                targetDoor = mounted.Address;
                Prompt = PromptKind.Pillion;
            }
        }
        else if (nearbyPlayer is { } other)
        {
            playerCandidate = other.Address;
            playerCandidateAnchor = other.Anchor;
            if (Target == null || Prompt == PromptKind.None)
            {
                Target = new Seat(other.Position, Forward(other.Rotation), ChairMarkerObjectType.Chair, other.Anchor);
                targetDoor = other.Address;
                Prompt = PromptKind.Player;
            }
        }

        HandleKey(pose);
    }

    private void HandleKey(EmoteController.PoseType pose)
    {
        var key = (VirtualKey)Config.SeatPromptKey;
        if (!keyState.IsVirtualKeyValid(key))
        {
            return;
        }

        var down = keyState[key];
        if (HandlePlayerHold(key, pose))
        {
            return;
        }

        if (!down)
        {
            keyWasDown = false;
            swallowing = false;
            return;
        }

        if (swallowing)
        {
            keyState[key] = false;
            return;
        }

        var pressed = !keyWasDown;
        keyWasDown = true;
        if (!pressed || Prompt == PromptKind.None || !ModifierHeld() || TextInputActive())
        {
            return;
        }

        if (playerCandidate != 0)
        {
            StartPlayerHold(key);
            return;
        }

        if (Config.SeatPromptSwallowKey)
        {
            swallowing = true;
            keyState[key] = false;
        }

        Execute(Prompt, targetDoor, pose);
    }

    private void Execute(PromptKind prompt, nint door, EmoteController.PoseType pose)
    {
        sentAt = Environment.TickCount64;
        if (prompt == PromptKind.Pillion)
        {
            RidePillion(door);
            return;
        }

        if (prompt == PromptKind.Dismount)
        {
            Dismount();
            return;
        }

        if (prompt == PromptKind.Pet)
        {
            PetMinion(door);
            return;
        }

        if (prompt is PromptKind.Enter or PromptKind.Leave || IsInteractable(prompt))
        {
            Interact(door, !IsInteractable(prompt) && doors.Any(d => d.Address == door));
            return;
        }

        switch (prompt)
        {
            case PromptKind.StandUp:
                Send(pose == EmoteController.PoseType.Doze ? DozeEmote : SitEmote);
                break;
            case PromptKind.LieDown:
                RunSeatEmote(ChairMarkerObjectType.Bed);
                break;
            default:
                RunSeatEmote(ChairMarkerObjectType.Chair);
                break;
        }
    }

    internal static ushort DefaultEmote(ChairMarkerObjectType type) => type == ChairMarkerObjectType.Bed ? DozeEmote : SitEmote;

    private void RunSeatEmote(ChairMarkerObjectType type)
    {
        if (wardrobe.TryRunSeatEmote(type == ChairMarkerObjectType.Bed ? 1 : 0))
        {
            return;
        }

        Send(DefaultEmote(type));
    }

    private void TryImportFromWardrobe(long now)
    {
        if (Config.SeatSettingsImported || now < nextImportTry)
        {
            return;
        }

        nextImportTry = now + 3000;
        if (wardrobe.LegacySettings() is { } json && SeatSettingsImport.Apply(json, Config))
        {
            Config.SeatSettingsImported = true;
            plugin.SaveConfiguration();
            return;
        }

        if (now - startedAt > 90000)
        {
            Config.SeatSettingsImported = true;
            plugin.SaveConfiguration();
        }
    }

    private static bool IsInteractable(PromptKind kind) => kind is PromptKind.Talk or PromptKind.Market or PromptKind.Bell or PromptKind.Shard or PromptKind.Placard or PromptKind.Aetheryte
        or PromptKind.Furniture or PromptKind.Treasure or PromptKind.Gather or PromptKind.Object or PromptKind.Quest;

    private bool AnyInteractableEnabled => Config.SeatPromptNpcs || Config.SeatPromptMarket || Config.SeatPromptBell || Config.SeatPromptShard || Config.SeatPromptPlacard
        || Config.SeatPromptFurniture || Config.SeatPromptTreasure || Config.SeatPromptGather || Config.SeatPromptExits || Config.PlayerMenuPetMinion
        || Config.SeatPromptObjects || Config.SeatPromptQuestObjects;

    private bool InDuty() => condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.InDeepDungeon];

    private bool IsGatherer()
    {
        var job = plugin.ObjectTable.LocalPlayer?.ClassJob.RowId ?? 0;
        return job is 16 or 17;
    }

    private bool KindEnabled(PromptKind kind) => kind switch
    {
        PromptKind.Talk => Config.SeatPromptNpcs,
        PromptKind.Market => Config.SeatPromptMarket,
        PromptKind.Bell => Config.SeatPromptBell,
        PromptKind.Shard or PromptKind.Aetheryte => Config.SeatPromptShard,
        PromptKind.Placard => Config.SeatPromptPlacard,
        PromptKind.Furniture => Config.SeatPromptFurniture,
        PromptKind.Treasure => Config.SeatPromptTreasure,
        PromptKind.Gather => Config.SeatPromptGather,
        PromptKind.Object => Config.SeatPromptObjects,
        PromptKind.Quest => Config.SeatPromptQuestObjects,
        PromptKind.Pet => Config.PlayerMenuPetMinion,
        PromptKind.Enter or PromptKind.Leave => Config.SeatPromptExits,
        _ => false,
    };

    private void EnsureObjectKinds()
    {
        if (objectKinds != null && shardAetherytes != null && bellNames != null && eventObjects != null)
        {
            return;
        }

        objectKinds = new Dictionary<uint, PromptKind>();
        bellNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localNames = data.GetExcelSheet<LuminaEObjName>();
        foreach (var row in data.GetExcelSheet<LuminaEObjName>(Dalamud.Game.ClientLanguage.English))
        {
            var name = row.Singular.ExtractText().Trim().ToLowerInvariant();
            PromptKind? kind = name switch
            {
                "market board" => PromptKind.Market,
                "summoning bell" => PromptKind.Bell,
                "aethernet shard" or "aethernet relay" => PromptKind.Shard,
                "placard" => PromptKind.Placard,
                "treasure coffer" => PromptKind.Treasure,
                "armoire" or "glamour dresser" or "orchestrion" or "striking dummy" or "target dummy" => PromptKind.Furniture,
                _ => null,
            };
            kind ??= PassageKind(name);

            if (kind is { } found)
            {
                objectKinds[row.RowId] = found;
            }

            if (name == "summoning bell" && localNames.GetRowOrDefault(row.RowId) is { } local)
            {
                bellNames.Add(local.Singular.ExtractText().Trim());
                bellNames.Add(name);
            }
        }

        eventObjects = new Dictionary<uint, (PromptKind Kind, string Key)>();
        var talks = data.GetExcelSheet<LuminaCustomTalk>();
        foreach (var row in data.GetExcelSheet<LuminaEObj>())
        {
            var handler = row.Data.RowId;
            if (handler == 0 || objectKinds.ContainsKey(row.RowId))
            {
                continue;
            }

            var talkName = handler >> 16 == 0x000B ? talks.GetRowOrDefault(handler)?.Name.ExtractText() ?? string.Empty : string.Empty;
            if (EventObjectAction(handler, talkName) is { } action)
            {
                eventObjects[row.RowId] = action;
            }
        }

        shardAetherytes = new HashSet<uint>();
        foreach (var row in data.GetExcelSheet<LuminaAetheryte>())
        {
            if (!row.IsAetheryte)
            {
                shardAetherytes.Add(row.RowId);
            }
        }
    }

    private static PromptKind? PassageKind(string name)
    {
        if (name == "exit" || name.EndsWith(" exit", StringComparison.Ordinal) || name.StartsWith("exit to ", StringComparison.Ordinal)
            || name.StartsWith("stairway to ", StringComparison.Ordinal))
        {
            return PromptKind.Leave;
        }

        if (name == "entrance" || name.StartsWith("entrance", StringComparison.Ordinal) || name.EndsWith(" entrance", StringComparison.Ordinal)
            || name == "entry point" || name.EndsWith(" entryway", StringComparison.Ordinal)
            || name.StartsWith("passage to ", StringComparison.Ordinal) || name.StartsWith("gate to ", StringComparison.Ordinal)
            || name.StartsWith("door to ", StringComparison.Ordinal))
        {
            return PromptKind.Enter;
        }

        return null;
    }

    private PromptKind KindOf(Dalamud.Game.ClientState.Objects.Types.IGameObject obj, bool inHousing, bool dutyOnly, bool gatherer)
    {
        var kind = obj.ObjectKind switch
        {
            ObjectKind.EventNpc => PromptKind.Talk,
            ObjectKind.Aetheryte => shardAetherytes!.Contains(obj.BaseId) ? PromptKind.Shard : PromptKind.Aetheryte,
            ObjectKind.Treasure => PromptKind.Treasure,
            ObjectKind.GatheringPoint => gatherer ? PromptKind.Gather : PromptKind.None,
            ObjectKind.Companion => ((GameObjectStruct*)obj.Address)->DrawObject != null ? PromptKind.Pet : PromptKind.None,
            ObjectKind.HousingEventObject => bellNames!.Contains(obj.Name.TextValue.Trim()) ? PromptKind.Bell : PromptKind.Furniture,
            ObjectKind.EventObj when objectKinds!.TryGetValue(obj.BaseId, out var mapped) => mapped,
            ObjectKind.EventObj when eventObjects!.TryGetValue(obj.BaseId, out var action) => action.Kind,
            _ => PromptKind.None,
        };

        if (kind == PromptKind.Placard && !inHousing)
        {
            return PromptKind.None;
        }

        if (kind is PromptKind.Enter or PromptKind.Leave && inHousing)
        {
            return PromptKind.None;
        }

        if (dutyOnly && kind is not (PromptKind.Treasure or PromptKind.Enter or PromptKind.Leave))
        {
            return PromptKind.None;
        }

        return kind;
    }

    private (nint Address, Vector3 Position, float Rotation, Vector3 Anchor, PromptKind Kind, bool Targeted, string? Label)? NearestInteractable(Dalamud.Game.ClientState.Objects.Types.IGameObject self, bool dutyOnly)
    {
        EnsureObjectKinds();
        var gatherer = Config.SeatPromptGather && IsGatherer();
        var position = self.Position;
        var look = Forward(self.Rotation);
        var housing = HousingManager.Instance();
        var inHousing = housing != null && housing->CurrentTerritory != null;
        var targetSystem = TargetSystem.Instance();
        var targeted = targetSystem != null && targetSystem->Target != null ? (nint)targetSystem->Target : 0;
        Dalamud.Game.ClientState.Objects.Types.IGameObject? best = null;
        var bestKind = PromptKind.None;
        var bestScore = float.MaxValue;
        var bestTargeted = false;
        foreach (var obj in plugin.ObjectTable)
        {
            if (obj.ObjectKind is not (ObjectKind.EventNpc or ObjectKind.EventObj or ObjectKind.Aetheryte or ObjectKind.Treasure or ObjectKind.GatheringPoint or ObjectKind.HousingEventObject or ObjectKind.Companion)
                || (!obj.IsTargetable && obj.ObjectKind != ObjectKind.Companion))
            {
                continue;
            }

            var offset = obj.Position - position;
            var distance = Flat(offset);
            var reach = obj.ObjectKind == ObjectKind.Companion
                ? PetReach + Math.Min(obj.HitboxRadius, 0.4f)
                : NpcReach + Math.Min(obj.HitboxRadius, obj.ObjectKind == ObjectKind.Aetheryte ? 4f : 2f);
            if (distance > reach || MathF.Abs(offset.Y) > 2.5f)
            {
                continue;
            }

            var kind = KindOf(obj, inHousing, dutyOnly, gatherer);
            if (kind == PromptKind.None || !KindEnabled(kind) || (kind == PromptKind.Placard && distance > PlacardReach))
            {
                continue;
            }

            if (obj.Address == targeted)
            {
                best = obj;
                bestKind = kind;
                bestTargeted = true;
                break;
            }

            var facing = distance > 0.2f ? ((offset.X * look.X) + (offset.Z * look.Z)) / distance : 1f;
            var score = (distance / reach) + (0.6f * (1f - facing));
            if (obj.Address == lastInteractablePick)
            {
                score -= InteractableStickiness;
            }

            if (score < bestScore)
            {
                best = obj;
                bestKind = kind;
                bestScore = score;
            }
        }

        lastInteractablePick = best?.Address ?? 0;
        if (best == null || (Config.SeatPromptHideBehindWalls && !Visible(best.Position + new Vector3(0f, 0.6f, 0f))))
        {
            return null;
        }

        var npc = bestKind == PromptKind.Talk;
        var anchor = best.Position + new Vector3(0f, npc ? 1.9f : 1.2f, 0f);
        var plate = default(FFXIVClientStructs.FFXIV.Common.Math.Vector3);
        ((GameObjectStruct*)best.Address)->GetNamePlateWorldPosition(&plate);
        var plateWorld = new Vector3(plate.X, plate.Y, plate.Z);
        if (bestKind == PromptKind.Aetheryte)
        {
            anchor = best.Position + new Vector3(0f, 2.2f, 0f);
        }
        else if (plateWorld != Vector3.Zero && Vector3.Distance(plateWorld, best.Position) < 6f)
        {
            anchor = plateWorld - new Vector3(0f, npc ? 0.15f : 0.45f, 0f);
        }

        var label = bestKind switch
        {
            PromptKind.Furniture => Loc.T(FurnitureAction(best)),
            PromptKind.Object or PromptKind.Quest when eventObjects!.TryGetValue(best.BaseId, out var action) => Loc.T(action.Key),
            PromptKind.Talk when NpcAction(best) is { } key => Loc.T(key),
            _ => null,
        };
        return (best.Address, best.Position, best.Rotation, anchor, bestKind, bestTargeted, label);
    }

    private string FurnitureAction(Dalamud.Game.ClientState.Objects.Types.IGameObject obj)
    {
        var id = obj.BaseId;
        if (furnitureActions.TryGetValue(id, out var cached))
        {
            return cached;
        }

        string? key = null;
        if (obj.ObjectKind == ObjectKind.EventObj)
        {
            var name = data.GetExcelSheet<LuminaEObjName>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(id)?.Singular.ExtractText().Trim().ToLowerInvariant();
            key = name switch
            {
                "armoire" => "Seat.FurnArmoire",
                "glamour dresser" => "Seat.FurnDresser",
                "orchestrion" => "Seat.FurnOrchestrion",
                _ => null,
            };
        }
        else
        {
            uint talk = 0;
            int usage = -1;
            var yard = false;
            if (data.GetExcelSheet<LuminaHousingFurniture>().GetRowOrDefault(id) is { } furniture)
            {
                talk = furniture.CustomTalk.RowId;
                usage = furniture.UsageType;
            }
            else if (data.GetExcelSheet<LuminaHousingYardObject>().GetRowOrDefault(id) is { } yardObject)
            {
                talk = yardObject.CustomTalk.RowId;
                usage = yardObject.UsageType;
                yard = true;
            }

            var talkName = talk != 0 ? data.GetExcelSheet<LuminaCustomTalk>().GetRowOrDefault(talk)?.Name.ExtractText() ?? string.Empty : string.Empty;
            key = TalkAction(talkName) ?? (yard, usage) switch
            {
                (false, 4) => "Seat.FurnCraft",
                (false, 7) => "Seat.FurnEat",
                (false, 8) => "Seat.FurnWheel",
                (false, 9) => "Seat.FurnTriad",
                (false, 10) => "Seat.FurnOrchestrion",
                (false, 11) or (true, 2) => "Seat.FurnGarden",
                (false, 12) => "Seat.FurnPicture",
                (false, 13) => "Seat.FurnAquarium",
                (_, 14) => "Seat.FurnMessages",
                (false, 15) => "Seat.FurnMannequin",
                (true, 5) => "Seat.FurnStable",
                _ => null,
            };
        }

        key ??= "Seat.Use";
        furnitureActions[id] = key;
        return key;
    }

    private static (PromptKind Kind, string Key)? EventObjectAction(uint handler, string talkName)
    {
        switch (handler >> 16)
        {
            case 0x0001:
                return (PromptKind.Quest, "Seat.Examine");
            case 0x0010:
                return (PromptKind.Object, "Seat.Read");
            case 0x0024:
            case 0x002D:
                return (PromptKind.Object, "Seat.FurnPlay");
            case 0x0032:
                return (PromptKind.Object, "Seat.ObjVoyage");
            case 0x002B:
                return (PromptKind.Object, "Seat.ObjAetherCurrent");
            case 0x000B:
                return TalkAction(talkName) is { } key && key is not ("Seat.NpcRepair" or "Seat.NpcMateria" or "Seat.NpcRetainer" or "Seat.NpcShop")
                    ? (PromptKind.Object, key)
                    : null;
            default:
                return null;
        }
    }

    private string? NpcAction(Dalamud.Game.ClientState.Objects.Types.IGameObject obj)
    {
        if (((GameObjectStruct*)obj.Address)->NamePlateIconId != 0)
        {
            return null;
        }

        var id = obj.BaseId;
        if (npcActions.TryGetValue(id, out var cached))
        {
            return cached;
        }

        string? result = null;
        if (data.GetExcelSheet<LuminaENpcBase>().GetRowOrDefault(id) is { } npc)
        {
            var talks = data.GetExcelSheet<LuminaCustomTalk>();
            bool shop = false, exchange = false, repair = false, leve = false, taxi = false;
            string? talkKey = null;
            foreach (var entry in npc.ENpcData)
            {
                var handler = entry.RowId;
                switch (handler >> 16)
                {
                    case 0x0004:
                    case 0x0032:
                    case 0x0036:
                        shop = true;
                        break;
                    case 0x001B:
                    case 0x0035:
                        exchange = true;
                        break;
                    case 0x0006:
                        leve = true;
                        break;
                    case 0x0012:
                        taxi = true;
                        break;
                    case 0x000B:
                        var key = TalkAction(talks.GetRowOrDefault(handler)?.Name.ExtractText() ?? string.Empty);
                        if (key == "Seat.NpcRepair")
                        {
                            repair = true;
                        }
                        else if (key == "Seat.NpcShop")
                        {
                            shop = true;
                        }
                        else
                        {
                            talkKey ??= key;
                        }

                        break;
                }
            }

            result = repair ? (shop ? "Seat.NpcShopRepair" : "Seat.NpcRepair")
                : talkKey ?? (shop ? "Seat.NpcShop" : exchange ? "Seat.NpcExchange" : leve ? "Seat.NpcLeve" : taxi ? "Seat.NpcTaxi" : null);
        }

        npcActions[id] = result;
        return result;
    }

    private static string? TalkAction(string talk)
    {
        if (string.IsNullOrEmpty(talk))
        {
            return null;
        }

        (string Prefix, string Key)[] map =
        {
            ("CmnDefMogLetter", "Seat.FurnMail"),
            ("CmnDefCabinet", "Seat.FurnArmoire"),
            ("ComDefCompanyChest", "Seat.FurnChest"),
            ("CmnDefCutSceneReplay", "Seat.FurnReplay"),
            ("CmnDefHousingObject", "Seat.FurnToggle"),
            ("CmnDefBeautySalon", "Seat.FurnSalon"),
            ("CmnDefHousingCraftFacility", "Seat.FurnCraft"),
            ("CmnDefMiniGame", "Seat.FurnPlay"),
            ("HouFurGSArcadeMachine", "Seat.FurnPlay"),
            ("CmnDefHousingBuddyStable", "Seat.FurnStable"),
            ("CmnDefHousingDish", "Seat.FurnEat"),
            ("CmnDefHousingWheel", "Seat.FurnWheel"),
            ("HouFurOrchestrion", "Seat.FurnOrchestrion"),
            ("HouFurPlantPot", "Seat.FurnGarden"),
            ("HouFurVase", "Seat.FurnVase"),
            ("HouFurAquarium", "Seat.FurnAquarium"),
            ("HouFurFishprint", "Seat.FurnPicture"),
            ("HouFurPicture", "Seat.FurnPicture"),
            ("HouFurWallpaperPartition", "Seat.FurnPicture"),
            ("HouFurVisitNote", "Seat.FurnMessages"),
            ("CmnDefPrismBox", "Seat.FurnDresser"),
            ("CmnDefCompanyDraftingBoard", "Seat.ObjDrafting"),
            ("CmnDefCompanyManufactory", "Seat.ObjFabrication"),
            ("CmnDefWeatherForeCast", "Seat.ObjWeather"),
            ("ComDefMobHuntBoard", "Seat.ObjHunt"),
            ("CmnGscEMJGameTable", "Seat.ObjMahjong"),
            ("CmnGscTripleTriadTournamentBoard", "Seat.ObjRanking"),
            ("CmnGscVirMinionRankingBoard", "Seat.ObjRanking"),
            ("CtsMjiOrchestrion", "Seat.FurnOrchestrion"),
            ("CmnDefNpcRepair", "Seat.NpcRepair"),
            ("CmnDefMateriaMeld", "Seat.NpcMateria"),
            ("CmnDefRetainerDesk", "Seat.NpcRetainer"),
            ("HouFurMerchant", "Seat.NpcShop"),
        };
        foreach (var (prefix, key) in map)
        {
            if (talk.StartsWith(prefix, StringComparison.Ordinal))
            {
                return key;
            }
        }

        return null;
    }

    private void Interact(nint address, bool confirm = true)
    {
        if (address == 0 || !plugin.ObjectTable.Any(o => o.Address == address))
        {
            return;
        }

        var targets = TargetSystem.Instance();
        if (targets == null)
        {
            return;
        }

        targets->Target = (GameObjectStruct*)address;
        targets->InteractWithObject((GameObjectStruct*)address, true);
        confirmUntil = confirm && Config.SeatPromptAutoConfirm ? Environment.TickCount64 + 4000 : 0;
        menuArmUntil = Environment.TickCount64 + 3000;
    }

    private readonly struct MenuRef
    {
        public MenuRef(AtkUnitBase* unit, AtkComponentList* list, AtkComponentTreeList* tree, bool retainers = false)
        {
            Unit = unit;
            List = list;
            Tree = tree;
            Retainers = retainers;
        }

        public bool Retainers { get; }

        public AtkUnitBase* Unit { get; }

        public AtkComponentList* List { get; }

        public AtkComponentTreeList* Tree { get; }

        public bool Valid => Unit != null && (List != null || Tree != null);

        public int Count => Tree != null ? (int)Tree->Items.LongCount : List != null ? (Retainers ? Math.Min(List->GetItemCount(), 10) : List->GetItemCount()) : 0;

        public AtkComponentTreeListItem* TreeItem(int index) => Tree != null && index >= 0 && index < Count ? Tree->Items[index].Value : null;

        public bool Selectable(int index)
        {
            if (index < 0 || index >= Count)
            {
                return false;
            }

            if (Retainers)
            {
                return RetainerActive(Unit, index);
            }

            if (Tree == null)
            {
                return !List->GetItemDisabledState(index);
            }

            var item = TreeItem(index);
            return item != null
                && !item->IsHidden
                && (item->Type & (TreeListItemType.Group | TreeListItemType.SectionHeader)) == 0
                && (item->State & TreeListItemState.Disabled) == 0
                && item->UIntValues.LongCount >= 4;
        }

        public AtkComponentListItemRenderer* Renderer(int index)
        {
            if (Tree != null)
            {
                var item = TreeItem(index);
                return item != null ? item->Renderer : null;
            }

            return List->IsItemVisible(index, false) ? List->GetItemRenderer(index) : null;
        }
    }

    private static bool RetainerActive(AtkUnitBase* unit, int index)
    {
        var at = 3 + (index * 10);
        if (unit->AtkValues == null || at + 8 >= unit->AtkValuesCount)
        {
            return false;
        }

        var name = unit->AtkValues[at];
        if (name.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) || name.String.Value == null || name.String.Value[0] == 0)
        {
            return false;
        }

        var active = unit->AtkValues[at + 8];
        return active.Type != AtkValueType.Bool || active.Byte != 0;
    }

    private static AtkComponentList* FindList(AtkUnitBase* unit)
    {
        AtkComponentList* best = null;
        for (var i = 0; i < unit->UldManager.NodeListCount; i++)
        {
            var node = unit->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000)
            {
                continue;
            }

            var component = ((AtkComponentNode*)node)->Component;
            if (component == null || component->GetComponentType() != ComponentType.List)
            {
                continue;
            }

            var list = (AtkComponentList*)component;
            if (best == null || list->GetItemCount() > best->GetItemCount())
            {
                best = list;
            }
        }

        return best;
    }

    private static MenuRef FindMenu(RaptureAtkUnitManager* manager)
    {
        var unit = manager->GetAddonByName("SelectString");
        if (unit != null && unit->IsVisible && unit->IsReady)
        {
            return new MenuRef(unit, ((AddonSelectString*)unit)->PopupMenu.List, null);
        }

        unit = manager->GetAddonByName("SelectIconString");
        if (unit != null && unit->IsVisible && unit->IsReady)
        {
            return new MenuRef(unit, ((AddonSelectIconString*)unit)->PopupMenu.List, null);
        }

        unit = manager->GetAddonByName("RetainerList");
        if (unit != null && unit->IsVisible && unit->IsReady && FindList(unit) is var retainerList && retainerList != null)
        {
            return new MenuRef(unit, retainerList, null, true);
        }

        unit = manager->GetAddonByName("TelepotTown");
        if (unit != null && unit->IsVisible && unit->IsReady)
        {
            return new MenuRef(unit, null, ((AddonTeleportTown*)unit)->List);
        }

        return default;
    }

    private static int StepMenu(MenuRef menu, int from, int direction)
    {
        var count = menu.Count;
        for (var i = 1; i <= count; i++)
        {
            var index = ((from + (direction * i)) % count + count) % count;
            if (menu.Selectable(index))
            {
                return index;
            }
        }

        return Math.Clamp(from, 0, Math.Max(0, count - 1));
    }

    private void FireMenu(MenuRef menu, int index)
    {
        if (menu.Tree != null)
        {
            var item = menu.TreeItem(index);
            if (item == null)
            {
                return;
            }

            telepotCallback = item->UIntValues[3];
            telepotAddon = (nint)menu.Unit;
            FireTelepot(menu.Unit, telepotCallback);
            telepotSecondAt = Environment.TickCount64 + 80;
            return;
        }

        if (menu.Retainers)
        {
            var values = stackalloc AtkValue[4];
            values[0] = new AtkValue { Type = AtkValueType.Int, Int = 2 };
            values[1] = new AtkValue { Type = AtkValueType.UInt, UInt = (uint)index };
            values[2] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            values[3] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            menu.Unit->FireCallback(4, values, true);
            return;
        }

        var value = new AtkValue { Type = AtkValueType.Int, Int = index };
        menu.Unit->FireCallback(1, &value, true);
    }

    private static void FireTelepot(AtkUnitBase* unit, uint callback)
    {
        var values = stackalloc AtkValue[2];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = 11 };
        values[1] = new AtkValue { Type = AtkValueType.UInt, UInt = callback };
        unit->FireCallback(2, values, true);
    }

    private void FireTelepotSecond(RaptureAtkUnitManager* manager)
    {
        if (telepotSecondAt == 0 || Environment.TickCount64 < telepotSecondAt)
        {
            return;
        }

        telepotSecondAt = 0;
        var unit = manager->GetAddonByName("TelepotTown");
        if (unit != null && (nint)unit == telepotAddon && unit->IsVisible && unit->IsReady)
        {
            FireTelepot(unit, telepotCallback);
        }
    }

    private bool HandleMenu()
    {
        if (!Config.SeatPromptEnabled || !Config.SeatMenuKeys || !clientState.IsLoggedIn)
        {
            menuAddon = 0;
            return false;
        }

        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            menuAddon = 0;
            return false;
        }

        FireTelepotSecond(manager);
        var occupied = condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedSummoningBell] || condition[ConditionFlag.OccupiedInQuestEvent];
        if (!occupied && Environment.TickCount64 > menuArmUntil)
        {
            menuSession = false;
        }

        if (HandleGathering(manager))
        {
            menuAddon = 0;
            return true;
        }

        var menu = FindMenu(manager);
        if (!menu.Valid || menu.Count <= 0)
        {
            menuAddon = 0;
            return HandleTalk(manager, occupied);
        }

        talkActive = false;

        var now = Environment.TickCount64;
        if (menuAddon != (nint)menu.Unit)
        {
            if (now > menuArmUntil && !(menuSession && occupied))
            {
                return false;
            }

            menuSession = true;
            menuAddon = (nint)menu.Unit;
            menuArmUntil = 0;
            menuSince = now;
            menuIndex = StepMenu(menu, -1, 1);
            menuUpWas = true;
            menuDownWas = true;
            menuConfirmWas = true;
        }

        if (!menu.Selectable(menuIndex))
        {
            menuIndex = StepMenu(menu, menuIndex < 0 ? -1 : menuIndex - 1, 1);
        }

        var typing = TextInputActive();
        var up = !typing && (HoldFromGame(VirtualKey.W) | HoldFromGame(VirtualKey.UP));
        var down = !typing && (HoldFromGame(VirtualKey.S) | HoldFromGame(VirtualKey.DOWN));
        var confirmKey = (VirtualKey)Config.SeatPromptKey;
        var confirm = !typing && keyState.IsVirtualKeyValid(confirmKey) && keyState[confirmKey];
        if (up && !menuUpWas)
        {
            menuIndex = StepMenu(menu, menuIndex, -1);
            if (menu.List != null)
            {
                menu.List->ScrollToItem((short)menuIndex);
            }
        }

        if (down && !menuDownWas)
        {
            menuIndex = StepMenu(menu, menuIndex, 1);
            if (menu.List != null)
            {
                menu.List->ScrollToItem((short)menuIndex);
            }
        }

        if (confirm && !menuConfirmWas && now - menuSince > 250 && menu.Selectable(menuIndex))
        {
            if (Config.SeatPromptSwallowKey)
            {
                keyState[confirmKey] = false;
            }

            FireMenu(menu, menuIndex);
            menuArmUntil = now + 3000;
            confirm = true;
        }

        menuUpWas = up;
        menuDownWas = down;
        menuConfirmWas = confirm;
        return true;
    }

    private static AddonGathering* FindGathering(RaptureAtkUnitManager* manager)
    {
        var unit = manager->GetAddonByName("Gathering");
        return unit != null && unit->IsVisible && unit->IsReady ? (AddonGathering*)unit : null;
    }

    private static bool GatherSelectable(AddonGathering* addon, int index)
    {
        if (index < 0 || index >= 8 || addon->ItemIds[index] == 0)
        {
            return false;
        }

        var box = addon->GatheredItemComponentCheckbox[index].Value;
        return box != null && box->AtkComponentButton.IsEnabled
            && box->AtkComponentButton.OwnerNode != null && box->AtkComponentButton.OwnerNode->AtkResNode.IsVisible();
    }

    private static int StepGather(AddonGathering* addon, int from, int direction)
    {
        for (var i = 1; i <= 8; i++)
        {
            var index = ((from + (direction * i)) % 8 + 8) % 8;
            if (GatherSelectable(addon, index))
            {
                return index;
            }
        }

        return -1;
    }

    private bool HandleGathering(RaptureAtkUnitManager* manager)
    {
        var addon = FindGathering(manager);
        if (addon == null)
        {
            gatherAddon = 0;
            return false;
        }

        var now = Environment.TickCount64;
        if (gatherAddon != (nint)addon)
        {
            gatherAddon = (nint)addon;
            gatherSince = now;
            gatherIndex = StepGather(addon, -1, 1);
            gatherUpWas = true;
            gatherDownWas = true;
            gatherConfirmWas = true;
        }

        if (!GatherSelectable(addon, gatherIndex))
        {
            gatherIndex = StepGather(addon, gatherIndex < 0 ? -1 : gatherIndex - 1, 1);
        }

        if (gatherIndex < 0)
        {
            return true;
        }

        var typing = TextInputActive();
        var up = !typing && (HoldFromGame(VirtualKey.W) | HoldFromGame(VirtualKey.UP));
        var down = !typing && (HoldFromGame(VirtualKey.S) | HoldFromGame(VirtualKey.DOWN));
        var confirmKey = (VirtualKey)Config.SeatPromptKey;
        var confirm = !typing && keyState.IsVirtualKeyValid(confirmKey) && keyState[confirmKey];
        if (up && !gatherUpWas)
        {
            gatherIndex = StepGather(addon, gatherIndex, -1);
        }

        if (down && !gatherDownWas)
        {
            gatherIndex = StepGather(addon, gatherIndex, 1);
        }

        if (confirm && !gatherConfirmWas && now - gatherSince > 250 && GatherSelectable(addon, gatherIndex))
        {
            if (Config.SeatPromptSwallowKey)
            {
                keyState[confirmKey] = false;
            }

            var value = new AtkValue { Type = AtkValueType.Int, Int = gatherIndex };
            addon->AtkUnitBase.FireCallback(1, &value, true);
            confirm = true;
        }

        gatherUpWas = up;
        gatherDownWas = down;
        gatherConfirmWas = confirm;
        return true;
    }

    private void DrawGatherHighlight()
    {
        if (gatherAddon == 0)
        {
            return;
        }

        var manager = RaptureAtkUnitManager.Instance();
        var addon = manager != null ? FindGathering(manager) : null;
        if (addon == null || (nint)addon != gatherAddon || !GatherSelectable(addon, gatherIndex))
        {
            return;
        }

        var node = &addon->GatheredItemComponentCheckbox[gatherIndex].Value->AtkComponentButton.OwnerNode->AtkResNode;
        var scale = addon->AtkUnitBase.Scale;
        var min = ImGui.GetMainViewport().Pos + new Vector2(node->ScreenX, node->ScreenY);
        var max = min + new Vector2(node->Width * scale, node->Height * scale);
        if (max.X - min.X < 4f || max.Y - min.Y < 4f)
        {
            return;
        }

        var drawList = ImGui.GetForegroundDrawList();
        var accent = KitC4T.Windows.UiKit.Accent;
        var rounding = 4f * scale;
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = 0.18f }), rounding);
        drawList.AddRect(min, max, ImGui.GetColorU32(accent with { W = 0.95f }), rounding, ImDrawFlags.None, 1.6f * scale);
        drawList.AddRectFilled(min, new Vector2(min.X + (3f * scale), max.Y), ImGui.GetColorU32(accent), rounding);

        var key = KeyName((VirtualKey)Config.SeatPromptKey, SeatModifier.None);
        var radius = MathF.Min((max.Y - min.Y) * 0.36f, 11f * scale);
        var center = new Vector2(max.X - radius - (6f * scale), (min.Y + max.Y) / 2f);
        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(new Vector4(0.96f, 0.95f, 0.97f, 0.95f)));
        var textSize = ImGui.CalcTextSize(key);
        drawList.AddText(center - (textSize / 2f), ImGui.GetColorU32(new Vector4(0.13f, 0.13f, 0.13f, 1f)), key);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    private static bool GameFocused()
    {
        var window = GetForegroundWindow();
        return window != 0 && GetWindowThreadProcessId(window, out var processId) != 0 && processId == (uint)Environment.ProcessId;
    }

    private bool HoldFromGame(VirtualKey key)
    {
        var down = keyState[key] || (GameFocused() && (GetAsyncKeyState((int)key) & 0x8000) != 0);
        if (down)
        {
            keyState[key] = false;
        }

        return down;
    }

    private bool HandleTalk(RaptureAtkUnitManager* manager, bool occupied)
    {
        var talk = manager->GetAddonByName("Talk");
        if (talk == null || !talk->IsVisible || !talk->IsReady)
        {
            talkActive = false;
            return false;
        }

        var now = Environment.TickCount64;
        if (!talkActive)
        {
            if (now > menuArmUntil && !(menuSession && occupied))
            {
                return false;
            }

            talkActive = true;
            menuSession = true;
            talkSince = now;
            talkConfirmWas = true;
        }

        var key = (VirtualKey)Config.SeatPromptKey;
        var confirm = !TextInputActive() && keyState.IsVirtualKeyValid(key) && keyState[key];
        if (confirm && !talkConfirmWas && now - talkSince > 150)
        {
            if (Config.SeatPromptSwallowKey)
            {
                keyState[key] = false;
            }

            ClickTalk(talk);
            confirm = true;
        }

        talkConfirmWas = confirm;
        return true;
    }

    private static void ClickTalk(AtkUnitBase* talk)
    {
        var evt = stackalloc AtkEvent[1];
        evt[0] = default;
        evt->Listener = (AtkEventListener*)talk;
        evt->Target = &AtkStage.Instance()->AtkEventTarget;
        evt->State.StateFlags = (AtkEventStateFlags)132;
        var data = stackalloc AtkEventData[1];
        new Span<byte>(data, sizeof(AtkEventData)).Clear();
        talk->ReceiveEvent(AtkEventType.MouseDown, 0, evt, data);
        talk->ReceiveEvent(AtkEventType.MouseClick, 0, evt, data);
        talk->ReceiveEvent(AtkEventType.MouseUp, 0, evt, data);
    }

    private void DrawTalkHint()
    {
        if (!talkActive)
        {
            return;
        }

        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            return;
        }

        var talk = manager->GetAddonByName("Talk");
        if (talk == null || !talk->IsVisible || talk->RootNode == null)
        {
            return;
        }

        var root = talk->RootNode;
        var uiScale = talk->Scale;
        var min = ImGui.GetMainViewport().Pos + new Vector2(root->ScreenX, root->ScreenY);
        var max = min + new Vector2(root->Width * uiScale, root->Height * uiScale);
        if (max.X - min.X < 20f || max.Y - min.Y < 20f)
        {
            return;
        }

        var scale = ImGuiHelpers.GlobalScale * Config.SeatPromptScale * 0.85f;
        var key = KeyName((VirtualKey)Config.SeatPromptKey, SeatModifier.None);
        var label = Loc.T("Seat.TalkNext").ToUpperInvariant();
        var labelWidth = ImGui.CalcTextSize(label).X * 1.15f * scale;
        var keyWidth = ImGui.CalcTextSize(key).X * 1.05f * scale;
        var radius = MathF.Max(13f * scale, (ImGui.GetFontSize() * 1.05f * scale / 2f) + (5f * scale));
        var circleWidth = MathF.Max(radius * 2f, keyWidth + (12f * scale));
        var right = max.X - (36f * uiScale);
        var at = new Vector2(right - labelWidth - (8f * scale) - (circleWidth / 2f), min.Y - radius - (4f * scale));
        DrawBubble(ImGui.GetForegroundDrawList(), at, key, label, scale, 1f);
    }

    private void DrawMenuHighlight()
    {
        if (menuAddon == 0)
        {
            return;
        }

        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            return;
        }

        var menu = FindMenu(manager);
        if (!menu.Valid || (nint)menu.Unit != menuAddon || !menu.Selectable(menuIndex))
        {
            return;
        }

        var renderer = menu.Renderer(menuIndex);
        if (renderer == null || renderer->OwnerNode == null)
        {
            return;
        }

        var node = &renderer->OwnerNode->AtkResNode;
        if (!node->IsVisible())
        {
            return;
        }

        var scale = menu.Unit->Scale;
        var min = ImGui.GetMainViewport().Pos + new Vector2(node->ScreenX, node->ScreenY);
        var max = min + new Vector2(node->Width * scale, node->Height * scale);
        if (max.X - min.X < 4f || max.Y - min.Y < 4f)
        {
            return;
        }

        var drawList = ImGui.GetForegroundDrawList();
        var accent = KitC4T.Windows.UiKit.Accent;
        var rounding = 4f * scale;
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(accent with { W = 0.22f }), rounding);
        drawList.AddRect(min, max, ImGui.GetColorU32(accent with { W = 0.95f }), rounding, ImDrawFlags.None, 1.6f * scale);
        drawList.AddRectFilled(min, new Vector2(min.X + (3f * scale), max.Y), ImGui.GetColorU32(accent), rounding);

        var key = KeyName((VirtualKey)Config.SeatPromptKey, SeatModifier.None);
        var radius = MathF.Min((max.Y - min.Y) * 0.36f, 11f * scale);
        var center = new Vector2(max.X - radius - (6f * scale), (min.Y + max.Y) / 2f);
        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(new Vector4(0.96f, 0.95f, 0.97f, 0.95f)));
        var textSize = ImGui.CalcTextSize(key);
        drawList.AddText(center - (textSize / 2f), ImGui.GetColorU32(new Vector4(0.13f, 0.13f, 0.13f, 1f)), key);
    }

    private void ConfirmPending()
    {
        if (confirmUntil == 0)
        {
            return;
        }

        if (Environment.TickCount64 > confirmUntil || !Config.SeatPromptAutoConfirm)
        {
            confirmUntil = 0;
            return;
        }

        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            return;
        }

        var yesNo = manager->GetAddonByName("SelectYesno");
        if (yesNo != null && yesNo->IsVisible && yesNo->IsReady)
        {
            yesNo->FireCallbackInt(0);
            confirmUntil = 0;
        }
    }

    private void ScanDoors(Vector3 around)
    {
        doors.Clear();
        if (!Config.SeatPromptDoors)
        {
            return;
        }

        var housing = HousingManager.Instance();
        if (housing == null || housing->CurrentTerritory == null)
        {
            return;
        }

        if (entranceIds == null || exitIds == null)
        {
            entranceIds = new HashSet<uint>();
            exitIds = new HashSet<uint>();
            foreach (var row in data.GetExcelSheet<LuminaEObjName>(Dalamud.Game.ClientLanguage.English))
            {
                var name = row.Singular.ExtractText().Trim().ToLowerInvariant();
                var passage = PassageKind(name);
                if (passage == PromptKind.Enter)
                {
                    entranceIds.Add(row.RowId);
                }
                else if (passage == PromptKind.Leave)
                {
                    exitIds.Add(row.RowId);
                }
            }
        }

        foreach (var obj in plugin.ObjectTable)
        {
            if (obj.ObjectKind != ObjectKind.EventObj || !obj.IsTargetable)
            {
                continue;
            }

            var exit = exitIds.Contains(obj.BaseId);
            if (!exit && !entranceIds.Contains(obj.BaseId))
            {
                continue;
            }

            if (Vector3.Distance(obj.Position, around) > ScanRadius)
            {
                continue;
            }

            var anchor = obj.Position + new Vector3(0f, 0.05f, 0f);
            var plate = default(FFXIVClientStructs.FFXIV.Common.Math.Vector3);
            ((GameObjectStruct*)obj.Address)->GetNamePlateWorldPosition(&plate);
            var plateWorld = new Vector3(plate.X, plate.Y, plate.Z);
            if (plateWorld != Vector3.Zero && Vector3.Distance(plateWorld, obj.Position) < 6f)
            {
                anchor = plateWorld - new Vector3(0f, 0.45f, 0f);
            }

            doors.Add((obj.Address, obj.Position, Forward(obj.Rotation), exit, anchor));
        }
    }

    private void ReleaseKey()
    {
        keyWasDown = false;
        swallowing = false;
    }

    private bool ModifierHeld()
    {
        var ctrl = keyState[VirtualKey.CONTROL];
        var shift = keyState[VirtualKey.SHIFT];
        var alt = keyState[VirtualKey.MENU];
        return (SeatModifier)Config.SeatPromptModifier switch
        {
            SeatModifier.Ctrl => ctrl && !shift && !alt,
            SeatModifier.Shift => shift && !ctrl && !alt,
            SeatModifier.Alt => alt && !ctrl && !shift,
            _ => !ctrl && !shift && !alt,
        };
    }

    private bool Blocked(bool allowDuty = false)
    {
        if (allowDuty)
        {
            return condition[ConditionFlag.InCombat]
                || condition[ConditionFlag.Mounted]
                || condition[ConditionFlag.Mounting]
                || condition[ConditionFlag.InFlight]
                || condition[ConditionFlag.Swimming]
                || condition[ConditionFlag.Diving]
                || condition[ConditionFlag.WatchingCutscene]
                || condition[ConditionFlag.OccupiedInCutSceneEvent]
                || condition[ConditionFlag.OccupiedInEvent]
                || condition[ConditionFlag.OccupiedInQuestEvent]
                || condition[ConditionFlag.Occupied]
                || condition[ConditionFlag.BetweenAreas]
                || condition[ConditionFlag.Casting]
                || condition[ConditionFlag.Jumping]
                || condition[ConditionFlag.Unconscious];
        }

        return condition[ConditionFlag.InCombat]
            || condition[ConditionFlag.Mounted]
            || condition[ConditionFlag.Mounting]
            || condition[ConditionFlag.RidingPillion]
            || condition[ConditionFlag.InFlight]
            || condition[ConditionFlag.Swimming]
            || condition[ConditionFlag.Diving]
            || condition[ConditionFlag.BoundByDuty]
            || condition[ConditionFlag.InDeepDungeon]
            || condition[ConditionFlag.WatchingCutscene]
            || condition[ConditionFlag.OccupiedInCutSceneEvent]
            || condition[ConditionFlag.OccupiedInEvent]
            || condition[ConditionFlag.OccupiedInQuestEvent]
            || condition[ConditionFlag.OccupiedSummoningBell]
            || condition[ConditionFlag.Occupied]
            || condition[ConditionFlag.BetweenAreas]
            || condition[ConditionFlag.Casting]
            || condition[ConditionFlag.Jumping]
            || condition[ConditionFlag.Crafting]
            || condition[ConditionFlag.ExecutingCraftingAction]
            || condition[ConditionFlag.Gathering]
            || condition[ConditionFlag.Performing]
            || condition[ConditionFlag.TradeOpen]
            || condition[ConditionFlag.Unconscious];
    }

    private static bool TextInputActive()
    {
        if (ImGui.GetIO().WantTextInput)
        {
            return true;
        }

        var atk = RaptureAtkModule.Instance();
        return atk != null && atk->IsTextInputActive();
    }

    private void Send(ushort emoteId)
    {
        if (!commands.TryGetValue(emoteId, out var command))
        {
            command = data.GetExcelSheet<LuminaEmote>().GetRowOrDefault(emoteId)?.TextCommand.ValueNullable?.Command.ExtractText() ?? string.Empty;
            if (command.Length == 0)
            {
                command = emoteId switch
                {
                    DozeEmote => "/doze",
                    GroundSitEmote => "/groundsit",
                    _ => "/sit",
                };
            }

            commands[emoteId] = command;
        }

        SendCommand(command);
    }

    private static void SendCommand(string command)
    {
        var ui = UIModule.Instance();
        if (ui == null)
        {
            return;
        }

        var text = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String.FromString(command);
        try
        {
            ui->ProcessChatBoxEntry(text);
        }
        finally
        {
            text->Dtor(true);
        }
    }

    private void Scan(Vector3 around)
    {
        seats.Clear();
        var world = LayoutWorld.Instance();
        if (world == null)
        {
            return;
        }

        var seen = new HashSet<nint>();
        foreach (var layout in new[] { world->ActiveLayout, world->GlobalLayout })
        {
            if (layout == null)
            {
                continue;
            }

            foreach (var instance in InstancesOf(layout, InstanceType.ChairMarker))
            {
                Add(instance, seen, around);
            }

            foreach (var instance in InstancesOf(layout, InstanceType.SharedGroup))
            {
                Walk((SharedGroupLayoutInstance*)instance, seen, around, 0);
            }
        }
    }

    private static List<nint> InstancesOf(LayoutManager* layout, InstanceType type)
    {
        var result = new List<nint>();
        Pointer<StdMap<ulong, Pointer<ILayoutInstance>>>* entry = null;
        if (!layout->InstancesByType.TryGetValuePointer(in type, out entry) || entry == null || entry->Value == null)
        {
            return result;
        }

        foreach (var value in entry->Value->Values)
        {
            if (value.Value != null)
            {
                result.Add((nint)value.Value);
            }
        }

        return result;
    }

    private void Walk(SharedGroupLayoutInstance* group, HashSet<nint> seen, Vector3 around, int depth)
    {
        if (group == null || depth > 6)
        {
            return;
        }

        ref var children = ref group->Instances.Instances;
        var count = children.LongCount;
        for (long i = 0; i < count; i++)
        {
            var node = children[i].Value;
            if (node == null || node->Instance == null)
            {
                continue;
            }

            var child = node->Instance;
            if (child->Id.Type == InstanceType.ChairMarker)
            {
                Add((nint)child, seen, around);
            }
            else if (child->Id.Type == InstanceType.SharedGroup)
            {
                Walk((SharedGroupLayoutInstance*)child, seen, around, depth + 1);
            }
        }
    }

    private void Add(nint address, HashSet<nint> seen, Vector3 around)
    {
        if (!seen.Add(address))
        {
            return;
        }

        var marker = (ChairMarkerLayoutInstance*)address;
        var transform = marker->Transform;
        Vector3 position = transform.Translation;
        if (Vector3.Distance(position, around) > ScanRadius)
        {
            return;
        }

        var forward = Vector3.Transform(Vector3.UnitZ, (Quaternion)transform.Rotation);
        forward = new Vector3(forward.X, 0f, forward.Z);
        forward = forward.LengthSquared() > 0.0001f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        seats.Add(new Seat(position, forward, marker->ObjectType, null, marker->EnableFlags));
    }

    private static bool Visible(Vector3 target)
    {
        var manager = CameraManager.Instance();
        if (manager == null || manager->Camera == null)
        {
            return true;
        }

        var cameraPosition = (Vector3)manager->Camera->CameraBase.SceneCamera.Object.Position;
        var aim = target + new Vector3(0f, 0.4f, 0f);
        var direction = aim - cameraPosition;
        var length = direction.Length();
        if (length < 0.1f)
        {
            return true;
        }

        direction /= length;
        if (!BGCollisionModule.RaycastMaterialFilter(cameraPosition, direction, out var hit, length))
        {
            return true;
        }

        return Vector3.Distance(hit.Point, cameraPosition) >= length - 0.8f;
    }

    public void Draw()
    {
        if (!Config.SeatPromptEnabled)
        {
            fade = 0f;
            return;
        }

        DrawMenuHighlight();
        DrawGatherHighlight();
        DrawTalkHint();
        WatchSlappyHold();
        DrawPlayerMenu();

        var target = Target;
        var dt = ImGui.GetIO().DeltaTime;
        fade = Math.Clamp(fade + ((target != null && Prompt != PromptKind.None ? 1f : -1f) * dt * 6f), 0f, 1f);
        if (resetDisplay)
        {
            resetDisplay = false;
            fade = 0f;
            shownSeat = null;
            shownPrompt = PromptKind.None;
        }

        if (target != null && Prompt != PromptKind.None)
        {
            shownSeat = target;
            shownPrompt = Prompt;
            shownLabel = promptLabel;
        }

        var drawList = ImGui.GetBackgroundDrawList();
        var scale = ImGuiHelpers.GlobalScale * Config.SeatPromptScale;
        var player = plugin.ObjectTable.LocalPlayer;
        if (Config.SeatPromptShowNearby && player != null && Prompt != PromptKind.StandUp)
        {
            foreach (var seat in seats)
            {
                var distance = Flat(seat.Position - player.Position);
                if (distance > 8f || seat == target || !gameGui.WorldToScreen(seat.Position, out var dot))
                {
                    continue;
                }

                var alpha = 0.55f * (1f - (distance / 8f));
                drawList.AddCircleFilled(dot, 3.5f * scale, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)));
            }
        }

        DrawPlayerHint(drawList, scale);
        mainBubbleScreen = null;

        if (fade <= 0.01f || shownSeat == null || shownPrompt == PromptKind.None)
        {
            return;
        }

        var shown = shownSeat;
        var accent = KitC4T.Windows.UiKit.Accent;
        if (shownPrompt is PromptKind.Sit or PromptKind.LieDown)
        {
            DrawGroundRing(drawList, shown, accent, scale, fade);
        }
        else if (shownPrompt == PromptKind.Talk)
        {
            DrawGroundRing(drawList, shown, accent, scale, fade, 0.55f, false);
        }

        var anchor = shown.Anchor ?? shown.Position + new Vector3(0f, shownPrompt == PromptKind.StandUp ? 1.9f : 0.75f, 0f);
        if (!gameGui.WorldToScreen(anchor, out var screen))
        {
            return;
        }

        var label = shownPrompt switch
        {
            PromptKind.LieDown => Loc.T("Seat.LieDown"),
            PromptKind.StandUp => Loc.T("Seat.StandUp"),
            PromptKind.Enter => Loc.T("Seat.Enter"),
            PromptKind.Leave => Loc.T("Seat.Leave"),
            PromptKind.Talk => shownLabel ?? Loc.T("Seat.Talk"),
            PromptKind.Market => Loc.T("Seat.Market"),
            PromptKind.Bell => Loc.T("Seat.Bell"),
            PromptKind.Shard => Loc.T("Seat.Shard"),
            PromptKind.Aetheryte => Loc.T("Seat.Aetheryte"),
            PromptKind.Placard => Loc.T("Seat.Placard"),
            PromptKind.Player => Loc.T("Seat.PlayerHold"),
            PromptKind.Pillion => Loc.T("Seat.Pillion"),
            PromptKind.Dismount => Loc.T("Seat.Dismount"),
            PromptKind.Furniture => shownLabel ?? Loc.T("Seat.Use"),
            PromptKind.Treasure => Loc.T("Seat.Open"),
            PromptKind.Gather => Loc.T("Seat.Gather"),
            PromptKind.Pet => Loc.T("Seat.Pet"),
            PromptKind.Object => shownLabel ?? Loc.T("Seat.Use"),
            PromptKind.Quest => shownLabel ?? Loc.T("Seat.Examine"),
            _ => Loc.T("Seat.Sit"),
        };

        mainBubbleScreen = screen;
        DrawBubble(drawList, screen, KeyName((VirtualKey)Config.SeatPromptKey, (SeatModifier)Config.SeatPromptModifier), label.ToUpperInvariant(), scale, fade, shownPrompt is PromptKind.Player or PromptKind.Pillion ? HoldProgress : 0f, shownPrompt is PromptKind.Pillion or PromptKind.Dismount ? Dalamud.Interface.FontAwesomeIcon.UserFriends : shownPrompt == PromptKind.Pet ? Dalamud.Interface.FontAwesomeIcon.Paw : null);
    }

    private void DrawGroundRing(ImDrawListPtr drawList, Seat seat, Vector4 accent, float scale, float alpha, float radius = 0.32f, bool arrow = true)
    {
        const int segments = 28;
        var points = new List<Vector2>(segments);
        for (var i = 0; i < segments; i++)
        {
            var angle = i / (float)segments * MathF.PI * 2f;
            var world = seat.Position + new Vector3(MathF.Cos(angle) * radius, 0.02f, MathF.Sin(angle) * radius);
            if (!gameGui.WorldToScreen(world, out var point))
            {
                return;
            }

            points.Add(point);
        }

        var pulse = 0.75f + (0.25f * MathF.Sin(Environment.TickCount64 / 260f));
        for (var i = 0; i < segments; i++)
        {
            drawList.AddLine(points[i], points[(i + 1) % segments], ImGui.GetColorU32(accent with { W = 0.85f * alpha * pulse }), 2.2f * scale);
        }

        if (!arrow)
        {
            return;
        }

        var facing = SitDirection(seat);
        var tipWorld = seat.Position + (facing * 0.55f) + new Vector3(0f, 0.02f, 0f);
        var leftWorld = seat.Position + (facing * 0.36f) + (new Vector3(facing.Z, 0f, -facing.X) * 0.12f) + new Vector3(0f, 0.02f, 0f);
        var rightWorld = seat.Position + (facing * 0.36f) - (new Vector3(facing.Z, 0f, -facing.X) * 0.12f) + new Vector3(0f, 0.02f, 0f);
        if (gameGui.WorldToScreen(tipWorld, out var tip) && gameGui.WorldToScreen(leftWorld, out var left) && gameGui.WorldToScreen(rightWorld, out var right))
        {
            drawList.AddTriangleFilled(tip, left, right, ImGui.GetColorU32(accent with { W = 0.9f * alpha }));
        }
    }

    private static void DrawBubble(ImDrawListPtr drawList, Vector2 at, string key, string label, float scale, float alpha, float holdProgress = 0f, Dalamud.Interface.FontAwesomeIcon? icon = null)
    {
        var font = ImGui.GetFont();
        var keySize = ImGui.GetFontSize() * 1.05f * scale;
        var labelSize = ImGui.GetFontSize() * 1.15f * scale;
        var keyText = ImGui.CalcTextSize(key) * (keySize / ImGui.GetFontSize());
        var labelText = ImGui.CalcTextSize(label) * (labelSize / ImGui.GetFontSize());
        var radius = MathF.Max(13f * scale, (keyText.Y / 2f) + (5f * scale));
        var circleWidth = MathF.Max(radius * 2f, keyText.X + (12f * scale));
        var keyMin = new Vector2(at.X - (circleWidth / 2f), at.Y - radius);
        var keyMax = new Vector2(at.X + (circleWidth / 2f), at.Y + radius);
        var shadow = ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.45f * alpha));
        drawList.AddRectFilled(keyMin + new Vector2(1.5f, 2f) * scale, keyMax + new Vector2(1.5f, 2f) * scale, shadow, radius);
        drawList.AddRectFilled(keyMin, keyMax, ImGui.GetColorU32(new Vector4(0.95f, 0.95f, 0.97f, 0.95f * alpha)), radius);
        drawList.AddRect(keyMin, keyMax, ImGui.GetColorU32(new Vector4(0.2f, 0.2f, 0.25f, 0.6f * alpha)), radius, ImDrawFlags.None, 1.5f * scale);
        drawList.AddText(font, keySize, new Vector2(at.X - (keyText.X / 2f), at.Y - (keyText.Y / 2f)), ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.1f, alpha)), key);
        DrawHoldRing(drawList, at, MathF.Max(circleWidth / 2f, radius) + (4f * scale), holdProgress, scale, alpha);
        var labelPos = new Vector2(keyMax.X + (8f * scale), at.Y - (labelText.Y / 2f));
        if (icon is { } glyph)
        {
            var iconFont = Dalamud.Interface.UiBuilder.IconFont;
            var iconText = Dalamud.Interface.FontAwesomeExtensions.ToIconString(glyph);
            ImGui.PushFont(iconFont);
            var iconSize = ImGui.CalcTextSize(iconText) * (labelSize / ImGui.GetFontSize());
            ImGui.PopFont();
            var iconPos = new Vector2(labelPos.X, at.Y - (iconSize.Y / 2f));
            drawList.AddText(iconFont, labelSize, iconPos + new Vector2(1.5f, 1.5f) * scale, shadow, iconText);
            drawList.AddText(iconFont, labelSize, iconPos, ImGui.GetColorU32(KitC4T.Windows.UiKit.Accent with { W = alpha }), iconText);
            labelPos.X += iconSize.X + (6f * scale);
        }

        drawList.AddText(font, labelSize, labelPos + new Vector2(1.5f, 1.5f) * scale, shadow, label);
        drawList.AddText(font, labelSize, labelPos, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)), label);
    }

    private Vector3 SitDirection(Seat seat)
    {
        var player = plugin.ObjectTable.LocalPlayer;
        var flags = seat.Flags == 0 ? ChairMarkerEnableFlags.Front : seat.Flags;
        if (player == null)
        {
            return seat.Forward;
        }

        var look = Forward(player.Rotation);
        var right = new Vector3(-seat.Forward.Z, 0f, seat.Forward.X);
        var options = new List<Vector3>(4);
        if (flags.HasFlag(ChairMarkerEnableFlags.Front))
        {
            options.Add(seat.Forward);
        }

        if (flags.HasFlag(ChairMarkerEnableFlags.Back))
        {
            options.Add(-seat.Forward);
        }

        if (flags.HasFlag(ChairMarkerEnableFlags.Right))
        {
            options.Add(right);
        }

        if (flags.HasFlag(ChairMarkerEnableFlags.Left))
        {
            options.Add(-right);
        }

        return options.Count == 0 ? seat.Forward : options.OrderByDescending(o => Vector3.Dot(o, look)).First();
    }

    private static Vector3 Forward(float rotation) => new(MathF.Sin(rotation), 0f, MathF.Cos(rotation));

    private static float Flat(Vector3 v) => MathF.Sqrt((v.X * v.X) + (v.Z * v.Z));
}
