using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using LuminaGeneralAction = Lumina.Excel.Sheets.GeneralAction;
using LuminaMount = Lumina.Excel.Sheets.Mount;
using KitC4T.Windows;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using IGameObject = Dalamud.Game.ClientState.Objects.Types.IGameObject;

namespace KitC4T.Services;

internal sealed unsafe partial class SeatService
{
    public const float PlayerReach = 1.6f;
    public const float TargetedPlayerReach = 2.5f;
    public const float MountedPlayerReach = 3.2f;
    private const float MaxPillionReach = 8f;
    private const float PlayerStickiness = 0.12f;
    private const float PlayerMenuKeepRange = 5f;
    private const long PlayerHoldMs = 650;

    private nint holdTarget;
    private long holdStart;
    private PromptKind holdTapPrompt;
    private nint holdTapDoor;
    private nint playerCandidate;
    private Vector3 playerCandidateAnchor;
    private float playerFade;
    private nint lastPlayerPick;
    private nint playerMenuTarget;
    private Vector2 playerMenuScreen;
    private bool playerMenuJustOpened;
    private bool playerMenuKeyWas;

    public bool PlayerMenuOpen => playerMenuTarget != 0;

    private float HoldProgress => holdStart == 0 || holdTarget == 0 ? 0f : Math.Clamp((Environment.TickCount64 - holdStart) / (float)PlayerHoldMs, 0f, 1f);

    private bool MenuBlocked() =>
        condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InDeepDungeon]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51];

    private static float OwnMountReach(IGameObject self)
    {
        var mount = ((Character*)self.Address)->Mount.MountObject;
        return mount != null ? Math.Clamp(((GameObjectStruct*)mount)->HitboxRadius, 0f, 4f) : 0f;
    }

    private (nint Address, Vector3 Position, float Rotation, Vector3 Anchor, bool Pillion)? NearestPlayer(IGameObject self, float extraReach = 0f, bool allowPillion = true)
    {
        var targets = TargetSystem.Instance();
        var targeted = targets != null && targets->Target != null ? (nint)targets->Target : 0;
        var look = Forward(self.Rotation);
        IGameObject? best = null;
        var bestScore = float.MaxValue;
        foreach (var obj in plugin.ObjectTable)
        {
            if (obj.ObjectKind != ObjectKind.Pc || obj.Address == self.Address || !obj.IsTargetable)
            {
                continue;
            }

            var offset = obj.Position - self.Position;
            var distance = Flat(offset);
            if (distance > MaxPillionReach + extraReach)
            {
                continue;
            }

            var (pillionReach, pillionHeight) = allowPillion ? PillionReach(obj) : (0f, 0f);
            var pillion = pillionReach > 0f;
            if (MathF.Abs(offset.Y) > (pillion ? pillionHeight : 1.5f + extraReach))
            {
                continue;
            }

            var reach = (pillion ? pillionReach : obj.Address == targeted ? TargetedPlayerReach : PlayerReach) + extraReach;
            if (distance > reach)
            {
                continue;
            }

            if (obj.Address == targeted)
            {
                best = obj;
                break;
            }

            var facing = distance > 0.2f ? ((offset.X * look.X) + (offset.Z * look.Z)) / distance : 1f;
            if (!pillion && facing < 0.35f)
            {
                continue;
            }

            var score = (1f - facing) + (0.35f * distance / reach);
            if (obj.Address == lastPlayerPick)
            {
                score -= PlayerStickiness;
            }

            if (score < bestScore)
            {
                best = obj;
                bestScore = score;
            }
        }

        lastPlayerPick = best?.Address ?? 0;
        if (best == null)
        {
            return null;
        }

        return (best.Address, best.Position, best.Rotation, PlayerAnchor(best), allowPillion && PillionAvailable(best));
    }

    private (float Reach, float Height) PillionReach(IGameObject obj)
    {
        if (!PillionAvailable(obj, out var airborne))
        {
            return (0f, 0f);
        }

        var mount = ((Character*)obj.Address)->Mount.MountObject;
        var hitbox = MathF.Max(obj.HitboxRadius, mount != null ? ((GameObjectStruct*)mount)->HitboxRadius : 0f);
        var height = MathF.Max(3f, hitbox + 2f) + (airborne ? 4f : 0f);
        return (Math.Clamp(PlayerReach + hitbox, MountedPlayerReach, MaxPillionReach), height);
    }

    private bool PillionAvailable(IGameObject obj) => PillionAvailable(obj, out _);

    private bool PillionAvailable(IGameObject obj, out bool airborne)
    {
        airborne = false;
        var character = (Character*)obj.Address;
        var mountId = character->Mount.MountId;
        if (mountId == 0 || data.GetExcelSheet<LuminaMount>().GetRowOrDefault(mountId) is not { ExtraSeats: > 0 } mount)
        {
            return false;
        }

        airborne = mount.IsAirborne;

        var group = GroupManager.Instance();
        if (group == null || !group->MainGroup.IsEntityIdInParty(obj.EntityId))
        {
            return false;
        }

        var taken = 0;
        foreach (var id in character->Mount.MountedEntityIds)
        {
            if (id != 0 && id != 0xE0000000 && id != obj.EntityId
                && plugin.ObjectTable.SearchByEntityId(id) is { ObjectKind: ObjectKind.Pc } rider && rider.Address != obj.Address)
            {
                taken++;
            }
        }

        return taken < mount.ExtraSeats;
    }

    private uint dismountAction;

    private void Dismount()
    {
        if (dismountAction == 0)
        {
            dismountAction = 23;
            foreach (var row in data.GetExcelSheet<LuminaGeneralAction>(Dalamud.Game.ClientLanguage.English))
            {
                if (string.Equals(row.Name.ExtractText().Trim(), "Dismount", StringComparison.OrdinalIgnoreCase))
                {
                    dismountAction = row.RowId;
                    break;
                }
            }
        }

        var actions = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
        if (actions != null)
        {
            actions->UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction, dismountAction);
        }
    }

    private void RidePillion(nint address)
    {
        var targets = TargetSystem.Instance();
        if (targets == null || FindObject(address) == null)
        {
            return;
        }

        targets->Target = (GameObjectStruct*)address;
        SendCommand("/ridepillion <t>");
    }

    private static Vector3? HeadAnchor(nint address)
        => BoneWorld(address, "j_kao", 0.28f);

    private static Vector3? ChestAnchor(nint address)
        => BoneWorld(address, "j_sebo_c", 0f);

    private static Vector3? BoneWorld(nint address, string boneName, float lift)
    {
        var draw = ((GameObjectStruct*)address)->DrawObject;
        if (draw == null || draw->Object.GetObjectType() != FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType.CharacterBase)
        {
            return null;
        }

        var skeleton = ((FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase*)draw)->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount < 1 || skeleton->PartialSkeletons == null)
        {
            return null;
        }

        var pose = skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null)
        {
            return null;
        }

        var bones = pose->Skeleton->Bones;
        var count = Math.Min(bones.Length, pose->ModelPose.Length);
        for (var i = 0; i < count; i++)
        {
            if (bones.Data[i].Name.String != boneName)
            {
                continue;
            }

            var bone = pose->ModelPose.Data[i].Translation;
            var transform = skeleton->Transform;
            var scale = new Vector3(transform.Scale.X, transform.Scale.Y, transform.Scale.Z);
            var rotation = new Quaternion(transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W);
            var local = new Vector3(bone.X, bone.Y, bone.Z) * scale;
            var world = new Vector3(transform.Position.X, transform.Position.Y, transform.Position.Z) + Vector3.Transform(local, rotation);
            if (!float.IsFinite(world.X) || !float.IsFinite(world.Y) || !float.IsFinite(world.Z))
            {
                return null;
            }

            return world + new Vector3(0f, lift * Math.Clamp(scale.Y, 0.5f, 2f), 0f);
        }

        return null;
    }

    private static Vector3? BodyAnchor(IGameObject obj)
    {
        if (ChestAnchor(obj.Address) is { } chest && Vector3.Distance(chest, obj.Position) < 12f)
        {
            return chest;
        }

        if (HeadAnchor(obj.Address) is { } head && Vector3.Distance(head, obj.Position) < 12f)
        {
            return head - new Vector3(0f, 0.6f, 0f);
        }

        return null;
    }

    private static Vector3 PlayerAnchor(IGameObject obj)
    {
        if (BodyAnchor(obj) is { } body)
        {
            return body;
        }

        var draw = ((GameObjectStruct*)obj.Address)->DrawObject;
        var model = obj.Position;
        if (draw != null)
        {
            var position = draw->Object.Position;
            model = new Vector3(position.X, position.Y, position.Z);
        }

        var plate = default(FFXIVClientStructs.FFXIV.Common.Math.Vector3);
        ((GameObjectStruct*)obj.Address)->GetNamePlateWorldPosition(&plate);
        var plateWorld = new Vector3(plate.X, plate.Y, plate.Z);
        var riding = ((Character*)obj.Address)->Mount.MountId != 0;
        if (!riding && plateWorld != Vector3.Zero)
        {
            var above = plateWorld.Y - model.Y;
            if (above is > 0.8f and < 2.8f && Flat(plateWorld - model) < 1.5f)
            {
                return plateWorld - new Vector3(0f, 0.75f, 0f);
            }

            riding = above >= 2.8f;
        }

        return model + new Vector3(0f, riding ? 0.85f : 1.3f, 0f);
    }

    private static Vector3 PassengerAnchor(IGameObject self)
    {
        if (BodyAnchor(self) is { } body)
        {
            return body;
        }

        var draw = ((GameObjectStruct*)self.Address)->DrawObject;
        if (draw != null)
        {
            var model = draw->Object.Position;
            return new Vector3(model.X, model.Y + 0.85f, model.Z);
        }

        return self.Position + new Vector3(0f, 1.3f, 0f);
    }

    private Vector2? mainBubbleScreen;

    private IGameObject? FindObject(nint address)
    {
        foreach (var obj in plugin.ObjectTable)
        {
            if (obj.Address == address)
            {
                return obj;
            }
        }

        return null;
    }

    private bool PhysicallyDown(VirtualKey key) => keyState[key] || (GameFocused() && (GetAsyncKeyState((int)key) & 0x8000) != 0);

    private bool HandlePlayerHold(VirtualKey key, FFXIVClientStructs.FFXIV.Client.Game.Control.EmoteController.PoseType pose)
    {
        if (holdStart == 0)
        {
            return false;
        }

        if (holdTarget != 0 && playerCandidate != holdTarget)
        {
            holdTarget = 0;
        }

        var elapsed = Environment.TickCount64 - holdStart;
        if (!PhysicallyDown(key))
        {
            var tap = holdTapPrompt;
            var door = holdTapDoor;
            ResetHold();
            if (elapsed < PlayerHoldMs && tap is not (PromptKind.None or PromptKind.Player))
            {
                Execute(tap, door, pose);
            }

            return false;
        }

        if (Config.SeatPromptSwallowKey)
        {
            keyState[key] = false;
        }

        keyWasDown = true;
        if (holdTarget == 0 && holdTapPrompt is PromptKind.None or PromptKind.Player)
        {
            ResetHold();
            swallowing = Config.SeatPromptSwallowKey;
        }
        else if (holdTarget != 0 && elapsed >= PlayerHoldMs)
        {
            OpenPlayerMenu(holdTarget);
            ResetHold();
            swallowing = Config.SeatPromptSwallowKey;
        }

        return true;
    }

    private void StartPlayerHold(VirtualKey key)
    {
        holdStart = Environment.TickCount64;
        holdTarget = playerCandidate;
        holdTapPrompt = Prompt;
        holdTapDoor = targetDoor;
        if (Config.SeatPromptSwallowKey)
        {
            keyState[key] = false;
        }
    }

    private void ResetHold()
    {
        holdStart = 0;
        holdTarget = 0;
        holdTapPrompt = PromptKind.None;
        holdTapDoor = 0;
    }

    private void DrawPlayerHint(ImDrawListPtr drawList, float scale)
    {
        var show = playerCandidate != 0 && targetDoor != playerCandidate && Prompt != PromptKind.None && playerMenuTarget == 0;
        playerFade = Math.Clamp(playerFade + ((show ? 1f : -1f) * ImGui.GetIO().DeltaTime * 6f), 0f, 1f);
        if (playerFade <= 0.01f || !gameGui.WorldToScreen(playerCandidateAnchor, out var screen))
        {
            return;
        }

        if (mainBubbleScreen is { } main && MathF.Abs(main.X - screen.X) < 230f * scale && MathF.Abs(main.Y - screen.Y) < 34f * scale)
        {
            screen.Y = main.Y - (36f * scale);
        }

        DrawBubble(drawList, screen, KeyName((VirtualKey)Config.SeatPromptKey, (SeatModifier)Config.SeatPromptModifier), Loc.T("Seat.PlayerHold").ToUpperInvariant(), scale, playerFade, HoldProgress);
    }

    private bool UpdatePlayerMenu()
    {
        if (playerMenuTarget == 0)
        {
            return false;
        }

        var player = plugin.ObjectTable.LocalPlayer;
        var target = FindObject(playerMenuTarget);
        if (!Config.SeatPromptEnabled || !Config.SeatPromptPlayers || !clientState.IsLoggedIn || player == null || target == null
            || MenuBlocked() || Flat(target.Position - player.Position) > PlayerMenuKeepRange + OwnMountReach(player))
        {
            ClosePlayerMenu();
            return false;
        }

        var key = (VirtualKey)Config.SeatPromptKey;
        if (keyState.IsVirtualKeyValid(key))
        {
            var down = PhysicallyDown(key);
            if (down && !playerMenuKeyWas && !TextInputActive())
            {
                ClosePlayerMenu();
            }

            playerMenuKeyWas = down;
            if (down && Config.SeatPromptSwallowKey)
            {
                keyState[key] = false;
            }
        }

        return true;
    }

    private static void DrawHoldRing(ImDrawListPtr drawList, Vector2 center, float radius, float progress, float scale, float alpha)
    {
        if (progress <= 0f)
        {
            return;
        }

        var start = -MathF.PI / 2f;
        drawList.PathArcTo(center, radius, start, start + (MathF.PI * 2f * progress), 32);
        drawList.PathStroke(ImGui.GetColorU32(UiKit.Accent with { W = alpha }), ImDrawFlags.None, 3f * scale);
    }
}
