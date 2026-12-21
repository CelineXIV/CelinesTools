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
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace C4TWardrobe.Services;

internal enum SeatModifier
{
    None,
    Ctrl,
    Shift,
    Alt,
}

internal sealed unsafe class SeatService : IDisposable
{
    public const float Reach = 1.9f;
    public const float DoorReach = 3f;
    public const float NpcReach = 2.6f;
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
    private readonly List<Seat> seats = new();
    private readonly Dictionary<ushort, string> commands = new();
    private readonly List<(nint Address, Vector3 Position, Vector3 Forward, bool Exit, Vector3 Anchor)> doors = new();
    private HashSet<uint>? entranceIds;
    private Dictionary<uint, PromptKind>? objectKinds;
    private HashSet<uint>? shardAetherytes;
    private HashSet<uint>? exitIds;
    private nint targetDoor;
    private long confirmUntil;
    private long lastScan;
    private long settleUntil;
    private uint lastTerritory;
    private long sentAt;
    private bool keyWasDown;
    private bool swallowing;
    private float fade;
    private Seat? shownSeat;
    private PromptKind shownPrompt;
    private bool resetDisplay;

    public SeatService(Plugin plugin, IFramework framework, IClientState clientState, ICondition condition, IKeyState keyState, IDataManager data)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.clientState = clientState;
        this.condition = condition;
        this.keyState = keyState;
        this.data = data;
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
    }

    public PromptKind Prompt { get; private set; }

    public Seat? Target { get; private set; }

    public IReadOnlyList<Seat> Seats => seats;

    public bool Capturing { get; set; }

    public IKeyState Keys => keyState;

    private Configuration Config => plugin.Configuration;

    public void Dispose()
    {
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
        ConfirmPending();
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
            settleUntil = now + 2000;
            resetDisplay = true;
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
            Target = seats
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

            if (AnyInteractableEnabled && NearestInteractable(position) is { } use
                && (Target == null || Flat(use.Position - position) < Flat(Target.Position - position)))
            {
                Target = new Seat(use.Position, Forward(use.Rotation), ChairMarkerObjectType.Chair, use.Anchor);
                targetDoor = use.Address;
                Prompt = use.Kind;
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

        if (Prompt is PromptKind.Enter or PromptKind.Leave || IsInteractable(Prompt))
        {
            if (Config.SeatPromptSwallowKey)
            {
                swallowing = true;
                keyState[key] = false;
            }

            sentAt = Environment.TickCount64;
            Interact(targetDoor, !IsInteractable(Prompt));
            return;
        }

        if (Config.SeatPromptSwallowKey)
        {
            swallowing = true;
            keyState[key] = false;
        }

        sentAt = Environment.TickCount64;
        switch (Prompt)
        {
            case PromptKind.StandUp:
                Send(pose == EmoteController.PoseType.Doze ? DozeEmote : SitEmote);
                break;
            case PromptKind.LieDown:
                RunAction(Config.SeatBedAction, ChairMarkerObjectType.Bed);
                break;
            default:
                RunAction(Config.SeatChairAction, ChairMarkerObjectType.Chair);
                break;
        }
    }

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

    private void RunAction(string action, ChairMarkerObjectType type)
    {
        if (action.StartsWith("cmd:", StringComparison.Ordinal))
        {
            var entry = Config.EmoteCommands.Find(c => string.Equals(c.Command, action[4..], StringComparison.OrdinalIgnoreCase));
            if (entry != null && Fits(entry, type))
            {
                plugin.Emotes.Run(entry);
                return;
            }
        }

        Send(DefaultEmote(type));
    }

    private static bool IsInteractable(PromptKind kind) => kind is PromptKind.Talk or PromptKind.Market or PromptKind.Bell or PromptKind.Shard or PromptKind.Placard;

    private bool AnyInteractableEnabled => Config.SeatPromptNpcs || Config.SeatPromptMarket || Config.SeatPromptBell || Config.SeatPromptShard || Config.SeatPromptPlacard;

    private bool KindEnabled(PromptKind kind) => kind switch
    {
        PromptKind.Talk => Config.SeatPromptNpcs,
        PromptKind.Market => Config.SeatPromptMarket,
        PromptKind.Bell => Config.SeatPromptBell,
        PromptKind.Shard => Config.SeatPromptShard,
        PromptKind.Placard => Config.SeatPromptPlacard,
        _ => false,
    };

    private void EnsureObjectKinds()
    {
        if (objectKinds != null && shardAetherytes != null)
        {
            return;
        }

        objectKinds = new Dictionary<uint, PromptKind>();
        foreach (var row in data.GetExcelSheet<LuminaEObjName>(Dalamud.Game.ClientLanguage.English))
        {
            var name = row.Singular.ExtractText().Trim().ToLowerInvariant();
            PromptKind? kind = name switch
            {
                "market board" => PromptKind.Market,
                "summoning bell" => PromptKind.Bell,
                "aethernet shard" or "aethernet relay" => PromptKind.Shard,
                "placard" => PromptKind.Placard,
                _ => null,
            };
            if (kind is { } found)
            {
                objectKinds[row.RowId] = found;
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

    private PromptKind KindOf(Dalamud.Game.ClientState.Objects.Types.IGameObject obj, bool inHousing)
    {
        switch (obj.ObjectKind)
        {
            case ObjectKind.EventNpc:
                return PromptKind.Talk;
            case ObjectKind.Aetheryte:
                return shardAetherytes!.Contains(obj.BaseId) ? PromptKind.Shard : PromptKind.None;
            case ObjectKind.EventObj when objectKinds!.TryGetValue(obj.BaseId, out var kind):
                return kind == PromptKind.Placard && !inHousing ? PromptKind.None : kind;
            default:
                return PromptKind.None;
        }
    }

    private (nint Address, Vector3 Position, float Rotation, Vector3 Anchor, PromptKind Kind)? NearestInteractable(Vector3 position)
    {
        EnsureObjectKinds();
        var housing = HousingManager.Instance();
        var inHousing = housing != null && housing->CurrentTerritory != null;
        Dalamud.Game.ClientState.Objects.Types.IGameObject? best = null;
        var bestKind = PromptKind.None;
        var bestDistance = float.MaxValue;
        foreach (var obj in plugin.ObjectTable)
        {
            if (!obj.IsTargetable || obj.ObjectKind is not (ObjectKind.EventNpc or ObjectKind.EventObj or ObjectKind.Aetheryte))
            {
                continue;
            }

            var distance = Flat(obj.Position - position);
            if (distance >= bestDistance || distance > NpcReach + Math.Min(obj.HitboxRadius, 2f) || MathF.Abs(obj.Position.Y - position.Y) > 2.5f)
            {
                continue;
            }

            var kind = KindOf(obj, inHousing);
            if (kind == PromptKind.None || !KindEnabled(kind))
            {
                continue;
            }

            best = obj;
            bestKind = kind;
            bestDistance = distance;
        }

        if (best == null || (Config.SeatPromptHideBehindWalls && !Visible(best.Position + new Vector3(0f, 0.6f, 0f))))
        {
            return null;
        }

        var npc = bestKind == PromptKind.Talk;
        var anchor = best.Position + new Vector3(0f, npc ? 1.9f : 1.2f, 0f);
        var plate = default(FFXIVClientStructs.FFXIV.Common.Math.Vector3);
        ((GameObjectStruct*)best.Address)->GetNamePlateWorldPosition(&plate);
        var plateWorld = new Vector3(plate.X, plate.Y, plate.Z);
        if (plateWorld != Vector3.Zero && Vector3.Distance(plateWorld, best.Position) < 6f)
        {
            anchor = plateWorld - new Vector3(0f, npc ? 0.15f : 0.45f, 0f);
        }

        return (best.Address, best.Position, best.Rotation, anchor, bestKind);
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

        targets->InteractWithObject((GameObjectStruct*)address, true);
        confirmUntil = confirm && Config.SeatPromptAutoConfirm ? Environment.TickCount64 + 4000 : 0;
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
                if (name.StartsWith("entrance", StringComparison.Ordinal) || name.EndsWith(" entrance", StringComparison.Ordinal))
                {
                    entranceIds.Add(row.RowId);
                }
                else if (name == "exit" || name.EndsWith(" exit", StringComparison.Ordinal))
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

    private bool Blocked()
    {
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
        if (!Config.SeatPromptEnabled || plugin.Screenshots.HideUi)
        {
            fade = 0f;
            return;
        }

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
        }

        var drawList = ImGui.GetBackgroundDrawList();
        var scale = ImGuiHelpers.GlobalScale * Config.SeatPromptScale;
        var player = plugin.ObjectTable.LocalPlayer;
        if (Config.SeatPromptShowNearby && player != null && Prompt != PromptKind.StandUp)
        {
            foreach (var seat in seats)
            {
                var distance = Flat(seat.Position - player.Position);
                if (distance > 8f || seat == target || !plugin.GameGui.WorldToScreen(seat.Position, out var dot))
                {
                    continue;
                }

                var alpha = 0.55f * (1f - (distance / 8f));
                drawList.AddCircleFilled(dot, 3.5f * scale, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)));
            }
        }

        if (fade <= 0.01f || shownSeat == null || shownPrompt == PromptKind.None)
        {
            return;
        }

        var shown = shownSeat;
        var accent = C4TWardrobe.Windows.UiKit.Accent;
        if (shownPrompt is PromptKind.Sit or PromptKind.LieDown)
        {
            DrawGroundRing(drawList, shown, accent, scale, fade);
        }
        else if (shownPrompt == PromptKind.Talk)
        {
            DrawGroundRing(drawList, shown, accent, scale, fade, 0.55f, false);
        }

        var anchor = shown.Anchor ?? shown.Position + new Vector3(0f, shownPrompt == PromptKind.StandUp ? 1.9f : 0.75f, 0f);
        if (!plugin.GameGui.WorldToScreen(anchor, out var screen))
        {
            return;
        }

        var label = shownPrompt switch
        {
            PromptKind.LieDown => Loc.T("Seat.LieDown"),
            PromptKind.StandUp => Loc.T("Seat.StandUp"),
            PromptKind.Enter => Loc.T("Seat.Enter"),
            PromptKind.Leave => Loc.T("Seat.Leave"),
            PromptKind.Talk => Loc.T("Seat.Talk"),
            PromptKind.Market => Loc.T("Seat.Market"),
            PromptKind.Bell => Loc.T("Seat.Bell"),
            PromptKind.Shard => Loc.T("Seat.Shard"),
            PromptKind.Placard => Loc.T("Seat.Placard"),
            _ => Loc.T("Seat.Sit"),
        };

        DrawBubble(drawList, screen, KeyName((VirtualKey)Config.SeatPromptKey, (SeatModifier)Config.SeatPromptModifier), label.ToUpperInvariant(), scale, fade);
    }

    private void DrawGroundRing(ImDrawListPtr drawList, Seat seat, Vector4 accent, float scale, float alpha, float radius = 0.32f, bool arrow = true)
    {
        const int segments = 28;
        var points = new List<Vector2>(segments);
        for (var i = 0; i < segments; i++)
        {
            var angle = i / (float)segments * MathF.PI * 2f;
            var world = seat.Position + new Vector3(MathF.Cos(angle) * radius, 0.02f, MathF.Sin(angle) * radius);
            if (!plugin.GameGui.WorldToScreen(world, out var point))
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
        if (plugin.GameGui.WorldToScreen(tipWorld, out var tip) && plugin.GameGui.WorldToScreen(leftWorld, out var left) && plugin.GameGui.WorldToScreen(rightWorld, out var right))
        {
            drawList.AddTriangleFilled(tip, left, right, ImGui.GetColorU32(accent with { W = 0.9f * alpha }));
        }
    }

    private static void DrawBubble(ImDrawListPtr drawList, Vector2 at, string key, string label, float scale, float alpha)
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
        var labelPos = new Vector2(keyMax.X + (8f * scale), at.Y - (labelText.Y / 2f));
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
