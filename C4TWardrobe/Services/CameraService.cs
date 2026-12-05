using System;
using System.Numerics;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Hooking;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;

namespace C4TWardrobe.Services;

internal sealed unsafe class CameraService : IDisposable
{
    private const string NoClipSignature = "E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? F3 0F 10 44 24 ?? 41 B7 01";
    private const string WalkInputSignature = "E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D";
    private const string FlyInputSignature = "E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8";
    private static readonly byte[] NoClipPatch = { 0x30, 0xC0, 0x90, 0x90, 0x90 };

    private delegate void UpdateDelegate(GameCamera* camera);

    private delegate void WalkInputDelegate(void* self, float* left, float* forward, float* turn, byte* backwardOrStrafe, byte* a6, byte additive);

    private delegate void FlyInputDelegate(void* self, float* input);

    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IKeyState keyState;
    private readonly IObjectTable objectTable;
    private readonly IPluginLog log;
    private readonly IGameInteropProvider interop;
    private readonly IGameConfig gameConfig;
    private readonly ICondition condition;
    private Hook<UpdateDelegate>? updateHook;
    private bool hookAttempted;
    private readonly nint noClipAddress;
    private readonly byte[]? noClipOriginal;
    private readonly Hook<WalkInputDelegate>? walkHook;
    private readonly Hook<FlyInputDelegate>? flyHook;
    private bool noClipActive;

    public CameraService(Plugin plugin, IFramework framework, IClientState clientState, IKeyState keyState, IObjectTable objectTable, ISigScanner sigScanner, IGameInteropProvider interop, IGameConfig gameConfig, ICondition condition, IPluginLog log, IGamepadState gamepad)
    {
        this.gamepad = gamepad;
        this.plugin = plugin;
        this.framework = framework;
        this.clientState = clientState;
        this.keyState = keyState;
        this.objectTable = objectTable;
        this.log = log;
        this.interop = interop;
        this.gameConfig = gameConfig;
        this.condition = condition;
        TryHook();

        try
        {
            var address = sigScanner.ScanModule(NoClipSignature);
            var original = MemoryHelper.ReadRaw(address, NoClipPatch.Length);
            if (original[0] == 0xE8 && MemoryHelper.ReadRaw(address + 5, 2) is [0x84, 0xC0])
            {
                noClipAddress = address;
                noClipOriginal = original;
            }
            else
            {
                log.Warning("[C4T Wardrobe] Kamera-Kollision: unerwartete Bytes, Patch deaktiviert.");
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Kamera-Kollision: Stelle nicht gefunden.");
        }

        try
        {
            walkHook = interop.HookFromAddress<WalkInputDelegate>(sigScanner.ScanText(WalkInputSignature), WalkDetour);
            walkHook.Enable();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Bewegungssperre (Laufen): Stelle nicht gefunden.");
        }

        try
        {
            flyHook = interop.HookFromAddress<FlyInputDelegate>(sigScanner.ScanText(FlyInputSignature), FlyDetour);
            flyHook.Enable();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Bewegungssperre (Fliegen): Stelle nicht gefunden.");
        }

        framework.Update += OnUpdate;
    }

    public bool Enabled => true;

    private void TryHook()
    {
        if (hookAttempted || !Enabled)
        {
            return;
        }

        try
        {
            var manager = CameraManager.Instance();
            if (manager == null || manager->Camera == null || manager->Camera->VirtualTable == null)
            {
                return;
            }

            hookAttempted = true;
            var vtable = (nint*)manager->Camera->VirtualTable;
            updateHook = interop.HookFromAddress<UpdateDelegate>(vtable[3], UpdateDetour);
            updateHook.Enable();
            log.Information("[C4T Wardrobe] Kamera-Hooks gesetzt.");
        }
        catch (Exception ex)
        {
            hookAttempted = true;
            log.Warning(ex, "[C4T Wardrobe] Kamera-Hooks konnten nicht gesetzt werden.");
        }
    }

    public bool NoClipAvailable => noClipAddress != 0 && noClipOriginal != null;

    public bool FreecamAvailable => Enabled && updateHook != null;

    public bool FreecamActive { get; private set; }

    public Vector3 FreecamPosition { get; private set; }

    private Vector3 freecamForward = Vector3.UnitZ;
    private Vector3 freecamInput;
    private float freecamSpeedFactor = 1f;
    private Vector3 freecamVelocity;
    private long freecamLastTick;
    private float yawSign = 1f;
    private float pitchSign = 1f;
    private bool calibrated;
    private float? lockedRotation;
    private float ownYaw;
    private float ownPitch;
    private float frozenH;
    private float frozenV;

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        StopFreecam();
        ApplyNoClip(false);
        updateHook?.Dispose();
        walkHook?.Dispose();
        flyHook?.Dispose();
    }

    public void ApplyNoClip(bool enable)
    {
        enable &= Enabled;
        if (!NoClipAvailable || enable == noClipActive)
        {
            return;
        }

        try
        {
            MemoryHelper.ChangePermission(noClipAddress, NoClipPatch.Length, MemoryProtection.ExecuteReadWrite, out var old);
            MemoryHelper.WriteRaw(noClipAddress, enable ? NoClipPatch : noClipOriginal!);
            MemoryHelper.ChangePermission(noClipAddress, NoClipPatch.Length, old);
            noClipActive = enable;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4T Wardrobe] Kamera-Kollision konnte nicht umgeschaltet werden.");
        }
    }

    public void ToggleFreecam()
    {
        if (FreecamActive)
        {
            StopFreecam();
        }
        else
        {
            StartFreecam();
        }
    }

    public void StartFreecam()
    {
        if (!FreecamAvailable || FreecamActive)
        {
            return;
        }

        var camera = Camera();
        if (camera == null)
        {
            return;
        }

        var start = camera->CameraBase.SceneCamera.Object.Position;
        FreecamPosition = new Vector3(start.X, start.Y, start.Z);
        var look = camera->CameraBase.SceneCamera.LookAtVector;
        Calibrate(camera, new Vector3(look.X - start.X, look.Y - start.Y, look.Z - start.Z));
        freecamVelocity = Vector3.Zero;
        freecamInput = Vector3.Zero;
        freecamLastTick = System.Diagnostics.Stopwatch.GetTimestamp();
        lockedRotation = Player() is var me && me != null ? me->Rotation : null;
        ownYaw = camera->DirH;
        ownPitch = camera->DirV;
        frozenH = lockedRotation is { } r ? Wrap(r + MathF.PI) : camera->DirH;
        frozenV = 0f;
        FreecamActive = true;
        ApplyNoClip(true);
    }

    private void Calibrate(GameCamera* camera, Vector3 measured)
    {
        if (measured.LengthSquared() < 0.0001f)
        {
            calibrated = false;
            return;
        }

        measured = Vector3.Normalize(measured);
        var config = plugin.Configuration;
        var dirty = false;
        var yawKnown = false;
        var flat = new Vector2(measured.X, measured.Z);
        if (flat.Length() > 0.2f)
        {
            flat = Vector2.Normalize(flat);
            var match = Vector2.Dot(new Vector2(MathF.Sin(camera->DirH), MathF.Cos(camera->DirH)), flat);
            if (MathF.Abs(match) > 0.9f)
            {
                yawSign = match >= 0f ? 1f : -1f;
                yawKnown = true;
                if (config.CameraYawSign != (int)yawSign)
                {
                    config.CameraYawSign = (int)yawSign;
                    dirty = true;
                }
            }
        }

        if (!yawKnown && config.CameraYawSign != 0)
        {
            yawSign = config.CameraYawSign;
            yawKnown = true;
        }

        var sinV = MathF.Sin(camera->DirV);
        if (MathF.Abs(sinV) > 0.15f && MathF.Abs(measured.Y) > 0.15f)
        {
            pitchSign = MathF.Sign(measured.Y) == MathF.Sign(sinV) ? 1f : -1f;
            if (config.CameraPitchSign != (int)pitchSign)
            {
                config.CameraPitchSign = (int)pitchSign;
                dirty = true;
            }
        }
        else
        {
            pitchSign = config.CameraPitchSign != 0 ? config.CameraPitchSign : 1f;
        }

        if (dirty)
        {
            plugin.SaveConfiguration();
        }

        calibrated = yawKnown;
    }

    private static float Wrap(float angle)
    {
        while (angle > MathF.PI)
        {
            angle -= MathF.Tau;
        }

        while (angle < -MathF.PI)
        {
            angle += MathF.Tau;
        }

        return angle;
    }

    private static Vector3 Direction(float h, float v, float ys, float ps)
    {
        var cos = MathF.Cos(v);
        return new Vector3(ys * MathF.Sin(h) * cos, ps * MathF.Sin(v), ys * MathF.Cos(h) * cos);
    }

    public void StopFreecam()
    {
        if (!FreecamActive)
        {
            return;
        }

        FreecamActive = false;
        flight = null;
        focusOwnsFreecam = false;
        orbitReady = false;
        lockedRotation = null;
        if (calibrated && Camera() is var cam && cam != null)
        {
            cam->DirH = ownYaw;
            cam->DirV = Math.Clamp(ownPitch, cam->DirVMin, cam->DirVMax);
        }
        ApplyNoClip(false);
    }

    private sealed record Flight(Vector3 FromPos, float FromYaw, float FromPitch, Vector3 ToPos, float ToYaw, float ToPitch, float Seconds, bool Loop, long Start);

    private Flight? flight;

    public bool FlightActive => flight != null;

    public float FlightProgress => flight is { } f ? Math.Clamp((float)((System.Diagnostics.Stopwatch.GetTimestamp() - f.Start) / (double)System.Diagnostics.Stopwatch.Frequency) / f.Seconds, 0f, 1f) : 0f;

    public bool CanCaptureShot => FreecamActive && calibrated;

    public uint Territory => clientState.TerritoryType;

    public bool StartFlight(CameraShot? from, CameraShot to, float seconds, bool loop)
    {
        if (!FreecamActive)
        {
            StartFreecam();
        }

        if (!FreecamActive || !calibrated)
        {
            return false;
        }

        var fromPos = from != null ? new Vector3(from.X, from.Y, from.Z) : FreecamPosition;
        var fromYaw = from?.Yaw ?? ownYaw;
        var fromPitch = from?.Pitch ?? ownPitch;
        flight = new Flight(fromPos, fromYaw, fromPitch, new Vector3(to.X, to.Y, to.Z), to.Yaw, to.Pitch, Math.Max(seconds, 0.1f), loop && from != null, System.Diagnostics.Stopwatch.GetTimestamp());
        return true;
    }

    public void StopFlight() => flight = null;

    private bool focusOwnsFreecam;

    public bool FocusAvailable => FreecamAvailable;

    private (float Height, float Distance, float Lift, float Angle, bool Relative, float Shift)? lastFocus;
    private Vector3 framingTarget;
    private float framingShift;
    private bool framingCheck;

    public bool FocusSlot(byte slot, float shift = 0f)
    {
        framingShift = shift;
        var me = Player();
        Vector3? anchor = null;
        if (me != null)
        {
            anchor = slot switch
            {
                3 or 9 => Bone("j_kao"),
                10 => Bone("j_kubi") ?? Bone("j_kao"),
                4 => Bone(n => n is "j_sebo_b" or "j_sebo_c"),
                5 or 11 or 12 or 14 => Bone(n => n is "j_te_l" or "j_te_r"),
                7 => Bone(n => n is "j_kosi" or "j_asi_b_l" or "j_asi_b_r" or "j_asi_c_l" or "j_asi_c_r"),
                8 => Bone(n => n is "j_asi_d_l" or "j_asi_d_r"),
                _ => null,
            };
        }

        var (height, distance, lift) = slot switch
        {
            3 => (0.93f, 0.55f, 0.02f),
            9 => (0.92f, 0.55f, 0.02f),
            10 => (0.84f, 0.6f, 0.05f),
            4 => (0.70f, 1.05f, 0.08f),
            5 or 11 or 12 or 14 => (0.50f, 0.85f, 0.1f),
            7 => (0.38f, 1.35f, 0.1f),
            8 => (0.07f, 0.9f, 0.35f),
            _ => (-1f, 0f, 0f),
        };

        if (height >= 0f && anchor is { } point && me != null)
        {
            var tall = Tall(me);
            var measured = (point.Y - me->Position.Y) / tall + (slot is 3 ? 0.04f : 0f);
            if (measured is > -0.1f and < 1.2f)
            {
                height = measured;
            }
        }

        return height >= 0f && Focus(height, distance, lift, 0f, false);
    }

    public bool FocusFullBody(bool back)
    {
        framingShift = 0f;
        return Focus(0.52f, 1.5f, 0.1f, back ? MathF.PI : 0f, true);
    }

    public bool FocusLook(string area, int view)
    {
        framingShift = 0f;
        var angle = view switch { 1 => MathF.PI / 2f, 2 => MathF.PI, _ => 0f };
        return area switch
        {
            "Head" => Focus(0.9f, 0.75f, 0.03f, angle, false),
            "Hands" => Focus(0.5f, 0.85f, 0.1f, angle, false),
            "Tail" => Focus(0.5f, 1.1f, 0.1f, angle, false),
            _ => Focus(0.52f, 1.5f, 0.1f, angle, true),
        };
    }

    private void CheckFraming()
    {
        if (!framingCheck || flight != null || !FreecamActive)
        {
            return;
        }

        framingCheck = false;
        if (MathF.Abs(framingShift) < 0.05f || lastFocus is not { } last || !plugin.GameGui.WorldToScreen(framingTarget, out var screen))
        {
            return;
        }

        var viewport = Dalamud.Bindings.ImGui.ImGui.GetMainViewport();
        var desired = viewport.Pos.X + (framingShift + 1f) / 2f * viewport.Size.X;
        var mirrored = viewport.Pos.X + (-framingShift + 1f) / 2f * viewport.Size.X;
        if (MathF.Abs(screen.X - mirrored) < MathF.Abs(screen.X - desired))
        {
            var config = plugin.Configuration;
            config.CameraFrameSide = config.CameraFrameSide >= 0 ? -1 : 1;
            plugin.SaveConfiguration();
            Focus(last.Height, last.Distance, last.Lift, last.Angle, last.Relative);
        }
    }

    private bool Focus(float height, float distance, float lift, float angle, bool relativeToHeight)
    {
        if (!FreecamAvailable)
        {
            return false;
        }

        var me = Player();
        if (me == null)
        {
            return false;
        }

        var tall = Tall(me);
        var scale = relativeToHeight ? tall : tall / 1.72f;
        var position = new Vector3(me->Position.X, me->Position.Y, me->Position.Z);
        var forward = new Vector3(MathF.Sin(me->Rotation + angle), 0f, MathF.Cos(me->Rotation + angle));

        var target = position + new Vector3(0f, tall * height, 0f);
        var eye = target + forward * (distance * scale) + new Vector3(0f, lift * scale, 0f);
        lastFocus = (height, distance, lift, angle, relativeToHeight, framingShift);
        framingTarget = target;
        if (MathF.Abs(framingShift) >= 0.05f)
        {
            var viewport = Dalamud.Bindings.ImGui.ImGui.GetMainViewport();
            var aspect = viewport.Size.Y > 0f ? viewport.Size.X / viewport.Size.Y : 16f / 9f;
            var camera = Camera();
            var fov = camera != null && camera->FoV is > 0.2f and < 2.5f ? camera->FoV : 0.78f;
            var halfWidth = MathF.Tan(fov / 2f) * aspect * Vector3.Distance(eye, target);
            var side = plugin.Configuration.CameraFrameSide >= 0 ? 1f : -1f;
            var right = Vector3.Normalize(new Vector3(-forward.Z, 0f, forward.X)) * side;
            eye -= right * (framingShift * halfWidth);
            target -= right * (framingShift * halfWidth);
            framingCheck = true;
        }

        return FlyToFocus(eye, target);
    }

    private float Tall(GameObject* me)
    {
        var tall = objectTable.LocalPlayer is { } player && player.Customize.Length > 0
            ? player.Customize[0] switch { 3 => 0.95f, 5 or 7 => 2.1f, 8 => 1.9f, _ => 1.72f }
            : 1.72f;
        try
        {
            var measured = ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)me)->ModelContainer.CalculateHeight();
            if (measured is > 0.3f and < 5f)
            {
                tall = measured;
            }
        }
        catch (Exception)
        {
        }

        if (Bone("j_kao") is { } head)
        {
            var fromHead = (head.Y - me->Position.Y) / 0.88f;
            if (fromHead is > 0.3f and < 5f && MathF.Abs(fromHead - tall) > tall * 0.15f)
            {
                tall = fromHead;
            }
        }

        return tall;
    }

    private Vector3? Bone(Func<string, bool> match)
    {
        var me = Player();
        if (me == null)
        {
            return null;
        }

        try
        {
            var draw = (FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase*)me->DrawObject;
            if (draw == null || draw->Skeleton == null)
            {
                return null;
            }

            var skeleton = draw->Skeleton;
            var transform = skeleton->Transform;
            var origin = new Vector3(transform.Position.X, transform.Position.Y, transform.Position.Z);
            var rotation = new Quaternion(transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W);
            var scale = new Vector3(transform.Scale.X, transform.Scale.Y, transform.Scale.Z);
            var sum = Vector3.Zero;
            var count = 0;
            for (var p = 0; p < skeleton->PartialSkeletonCount; p++)
            {
                var pose = skeleton->PartialSkeletons[p].GetHavokPose(0);
                if (pose == null || pose->Skeleton == null)
                {
                    continue;
                }

                var bones = pose->Skeleton->Bones;
                var length = Math.Min(bones.Length, pose->ModelPose.Length);
                for (var b = 0; b < length; b++)
                {
                    var name = bones.Data[b].Name.String;
                    if (name == null || !match(name))
                    {
                        continue;
                    }

                    var t = pose->ModelPose.Data[b].Translation;
                    sum += origin + Vector3.Transform(new Vector3(t.X, t.Y, t.Z) * scale, rotation);
                    count++;
                }
            }

            return count > 0 ? sum / count : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private Vector3? Bone(string exact) => Bone(n => n == exact);

    private Vector3? BoneLike(string part) => Bone(n => n.Contains(part, StringComparison.OrdinalIgnoreCase));

    public (bool Focused, float Crop) FocusLookPart(string key, int view)
    {
        framingShift = 0f;
        var me = Player();
        if (me == null || !FreecamAvailable)
        {
            return (false, 0f);
        }

        var s = Tall(me) / 1.72f;
        var rotation = me->Rotation;
        Vector3 Forward(float angle) => new(MathF.Sin(rotation + angle), 0f, MathF.Cos(rotation + angle));
        var up = Vector3.UnitY;
        var head = Bone("j_kao");
        var eyes = BoneLike("_eye_");
        var face = eyes is { } e && head is { } h ? Vector3.Lerp(h, e, 0.6f) : head + up * (0.05f * s);
        var position = new Vector3(me->Position.X, me->Position.Y, me->Position.Z);
        switch (key)
        {
            case "Hair" when head is { } top:
            {
                var angle = view switch { 1 => MathF.PI / 2f, 2 => MathF.PI, _ => 0f };
                return (FocusAt(top + up * (0.07f * s), Forward(angle), 0.75f * s, 0.03f * s), 0.8f);
            }

            case "Ears":
            {
                var ears = Bone(n => n.StartsWith("j_zer", StringComparison.OrdinalIgnoreCase) || n.StartsWith("j_mimi", StringComparison.OrdinalIgnoreCase));
                if ((ears ?? head) is not { } center)
                {
                    break;
                }

                var target = ears ?? center + up * (0.2f * s);
                var angle = key == "EarsTail" ? MathF.PI / 5f : view switch { 1 => MathF.PI / 2f, 2 => MathF.PI, _ => 0f };
                return (FocusAt(target, Forward(angle), 0.85f * s, 0.03f * s), 0.85f);
            }

            case "Face" when face is { } center:
            {
                var angle = view switch { 1 => MathF.PI / 4f, 2 => MathF.PI / 2f, _ => 0f };
                return (FocusAt(center, Forward(angle), 0.45f * s, 0.01f * s), 0.75f);
            }

            case "Makeup" when face is { } center:
            {
                var angle = view switch { 1 => MathF.PI / 5f, 2 => -MathF.PI / 5f, _ => 0f };
                return (FocusAt(center, Forward(angle), 0.36f * s, 0.01f * s), 0.75f);
            }

            case "Eyes" when (eyes ?? face) is { } center:
            {
                var target = eyes ?? center + up * (0.03f * s);
                var angle = view switch { 1 => MathF.PI / 6f, 2 => -MathF.PI / 6f, _ => 0f };
                return (FocusAt(target, Forward(angle), 0.22f * s, 0f), 0.7f);
            }

            case "EarsTail":
            {
                if (view == 1)
                {
                    goto case "Tail";
                }

                if (view == 0)
                {
                    goto case "Ears";
                }

                var center = Bone("j_kosi") is { } hip && head is { } top ? Vector3.Lerp(hip, top, 0.5f) : position + up * (0.6f * Tall(me));
                return (FocusAt(center, Forward(MathF.PI * 0.6f), 1.6f * s, 0.1f * s), 0.95f);
            }

            case "Tail":
            {
                var tail = BoneLike("sippo") ?? Bone("j_kosi");
                if (tail is not { } target)
                {
                    break;
                }

                var angle = key == "EarsTail" ? MathF.PI : view switch { 1 => MathF.PI / 2f, 2 => MathF.PI * 0.75f, _ => MathF.PI };
                return (FocusAt(target, Forward(angle), 1.0f * s, 0.1f * s), 0.85f);
            }

            case "Nails":
            {
                var right = Bone("j_te_r");
                var left = Bone("j_te_l");
                if (right is not { } r || left is not { } l)
                {
                    break;
                }

                if (view == 2)
                {
                    return (FocusAt((r + l) / 2f, Forward(0f), 0.8f * s, 0.05f * s), 0.85f);
                }

                var hand = view == 0 ? r : l;
                var hip = Bone("j_kosi") ?? position + up * (hand.Y - position.Y);
                var outward = new Vector3(hand.X - hip.X, 0f, hand.Z - hip.Z);
                outward = outward.LengthSquared() > 0.0001f ? Vector3.Normalize(outward) : Forward(view == 0 ? -MathF.PI / 2f : MathF.PI / 2f);
                return (FocusAt(hand, outward + Forward(0f) * 0.8f, 0.32f * s, 0.06f * s), 0.75f);
            }
        }

        var fallback = key switch
        {
            "Hair" or "Makeup" or "Eyes" or "Face" or "Ears" => "Head",
            "Nails" => "Hands",
            "Tail" => "Tail",
            _ => "Body",
        };
        return (FocusLook(fallback, view), fallback == "Body" ? 0.95f : 0.8f);
    }

    private bool FocusAt(Vector3 target, Vector3 direction, float distance, float lift)
    {
        framingShift = 0f;
        var eye = target + Vector3.Normalize(direction) * distance + new Vector3(0f, lift, 0f);
        lastFocus = null;
        framingTarget = target;
        return FlyToFocus(eye, target);
    }

    private bool FlyToFocus(Vector3 eye, Vector3 target)
    {
        var wasActive = FreecamActive;
        if (!wasActive)
        {
            StartFreecam();
        }

        if (!FreecamActive || !calibrated)
        {
            return false;
        }

        if (!wasActive)
        {
            focusOwnsFreecam = true;
        }

        var dir = Vector3.Normalize(target - eye);
        var pitch = MathF.Asin(Math.Clamp(dir.Y * pitchSign, -1f, 1f));
        var yaw = MathF.Atan2(dir.X * yawSign, dir.Z * yawSign);
        var shot = new CameraShot { X = eye.X, Y = eye.Y, Z = eye.Z, Yaw = yaw, Pitch = pitch };
        var offset = eye - target;
        orbitCenter = framingTarget;
        orbitDistance = MathF.Max(0.2f, offset.Length());
        orbitYaw = MathF.Atan2(offset.X, offset.Z);
        orbitPitch = MathF.Asin(Math.Clamp(offset.Y / orbitDistance, -1f, 1f));
        orbitShift = framingShift;
        orbitReady = true;
        return StartFlight(null, shot, 0.8f, false);
    }

    private Vector3 orbitCenter;
    private float orbitDistance;
    private float orbitYaw;
    private float orbitPitch;
    private float orbitShift;
    private bool orbitReady;

    private bool MouseOrbitActive => focusOwnsFreecam && orbitReady && flight == null && plugin.Configuration.EditorMouseControl;

    public bool MouseControlAvailable => MouseOrbitActive;

    public void OrbitBy(float yaw, float pitch)
    {
        if (!MouseOrbitActive)
        {
            return;
        }

        orbitYaw = Wrap(orbitYaw - yaw);
        orbitPitch = Math.Clamp(orbitPitch + pitch, -1.3f, 1.3f);
        ApplyOrbit();
    }

    public void ZoomBy(float wheel)
    {
        if (!MouseOrbitActive)
        {
            return;
        }

        orbitDistance = Math.Clamp(orbitDistance * MathF.Pow(0.88f, wheel), 0.25f, 12f);
        ApplyOrbit();
    }

    public void RotateCharacterBy(float angle)
    {
        if (MouseOrbitActive && lockedRotation is { } rotation)
        {
            lockedRotation = Wrap(rotation + angle);
            HoldRotation();
        }
    }

    private void ApplyOrbit()
    {
        var cos = MathF.Cos(orbitPitch);
        var offsetDir = new Vector3(MathF.Sin(orbitYaw) * cos, MathF.Sin(orbitPitch), MathF.Cos(orbitYaw) * cos);
        var eye = orbitCenter + offsetDir * orbitDistance;
        var look = orbitCenter;
        if (MathF.Abs(orbitShift) >= 0.05f)
        {
            var flat = new Vector3(offsetDir.X, 0f, offsetDir.Z);
            if (flat.LengthSquared() > 0.0001f)
            {
                flat = Vector3.Normalize(flat);
                var side = plugin.Configuration.CameraFrameSide >= 0 ? 1f : -1f;
                var right = Vector3.Normalize(new Vector3(-flat.Z, 0f, flat.X)) * side;
                var shift = right * (orbitShift * HalfWidth(orbitDistance));
                eye -= shift;
                look -= shift;
            }
        }

        var dir = Vector3.Normalize(look - eye);
        FreecamPosition = eye;
        freecamVelocity = Vector3.Zero;
        ownPitch = MathF.Asin(Math.Clamp(dir.Y * pitchSign, -1f, 1f));
        ownYaw = MathF.Atan2(dir.X * yawSign, dir.Z * yawSign);
    }

    private float HalfWidth(float distance)
    {
        var viewport = Dalamud.Bindings.ImGui.ImGui.GetMainViewport();
        var aspect = viewport.Size.Y > 0f ? viewport.Size.X / viewport.Size.Y : 16f / 9f;
        var camera = Camera();
        var fov = camera != null && camera->FoV is > 0.2f and < 2.5f ? camera->FoV : 0.78f;
        return MathF.Tan(fov / 2f) * aspect * distance;
    }

    public void EndFocus()
    {
        if (!focusOwnsFreecam)
        {
            return;
        }

        focusOwnsFreecam = false;
        StopFreecam();
    }

    private bool StepFlight()
    {
        if (flight is not { } f)
        {
            return false;
        }

        var elapsed = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - f.Start) / (double)System.Diagnostics.Stopwatch.Frequency);
        var t = elapsed / f.Seconds;
        if (f.Loop)
        {
            var cycle = t % 2f;
            t = cycle > 1f ? 2f - cycle : cycle;
        }
        else if (t >= 1f)
        {
            t = 1f;
            flight = null;
        }

        var e = t * t * (3f - 2f * t);
        FreecamPosition = Vector3.Lerp(f.FromPos, f.ToPos, e);
        ownYaw = Wrap(f.FromYaw + Wrap(f.ToYaw - f.FromYaw) * e);
        ownPitch = f.FromPitch + (f.ToPitch - f.FromPitch) * e;
        freecamVelocity = Vector3.Zero;
        return true;
    }

    private static GameCamera* Camera()
    {
        var manager = CameraManager.Instance();
        return manager == null ? null : manager->Camera;
    }

    private void WalkDetour(void* self, float* left, float* forward, float* turn, byte* backwardOrStrafe, byte* a6, byte additive)
    {
        walkHook!.Original(self, left, forward, turn, backwardOrStrafe, a6, additive);

        if (FreecamActive)
        {
            *left = 0f;
            *forward = 0f;
            *turn = 0f;
            *backwardOrStrafe = 0;
            HoldRotation();
        }
    }

    private static GameObject* Player() => (GameObject*)FFXIVClientStructs.FFXIV.Client.Game.Control.Control.GetLocalPlayer();

    private void HoldRotation()
    {
        if (lockedRotation is not { } rotation)
        {
            return;
        }

        var me = Player();
        if (me != null && MathF.Abs(me->Rotation - rotation) > 0.0001f)
        {
            me->SetRotation(rotation);
        }
    }

    private void FlyDetour(void* self, float* input)
    {
        flyHook!.Original(self, input);
        if (FreecamActive)
        {
            input[0] = 0f;
            input[1] = 0f;
            input[2] = 0f;
            input[3] = 0f;
            HoldRotation();
        }
    }

    private void OnUpdate(IFramework fw)
    {
        TryHook();
        CheckFraming();
        if (!FreecamActive)
        {
            return;
        }

        if (!clientState.IsLoggedIn)
        {
            StopFreecam();
            return;
        }

        freecamInput = Vector3.Zero;
        HoldRotation();
        freecamSpeedFactor = 1f;
    }

    private bool Held(int key) => key is > 0 and < 256 && GameFocused() && (GetAsyncKeyState(key) & 0x8000) != 0;

    private static bool GameFocused()
    {
        var window = GetForegroundWindow();
        if (window == 0)
        {
            return false;
        }

        GetWindowThreadProcessId(window, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    private readonly IGamepadState gamepad;
    private long lookUntil;

    private bool UserLooking()
    {
        var now = Environment.TickCount64;
        var active = false;
        try
        {
            var input = FFXIVClientStructs.FFXIV.Client.UI.UIInputData.Instance();
            var buttons = (int)FFXIVClientStructs.FFXIV.Client.System.Input.MouseButtonFlags.LBUTTON | (int)FFXIVClientStructs.FFXIV.Client.System.Input.MouseButtonFlags.RBUTTON;
            active = input != null && ((int)input->CurrentMouseDragButtons & buttons) != 0;
        }
        catch (Exception)
        {
        }

        active |= gamepad.RightStick.LengthSquared() > 0.02f;
        active |= Held(0x25) || Held(0x26) || Held(0x27) || Held(0x28);
        if (active)
        {
            lookUntil = now + 150;
        }

        return now <= lookUntil;
    }

    private void UpdateDetour(GameCamera* camera)
    {
        var steering = FreecamActive && calibrated && camera == Camera();
        if (steering)
        {
            camera->DirH = frozenH;
            camera->DirV = frozenV;
            HoldRotation();
        }

        updateHook!.Original(camera);
        if (steering)
        {
            var dh = Wrap(camera->DirH - frozenH);
            var dv = camera->DirV - frozenV;
            if (!MouseOrbitActive && UserLooking())
            {
                ownYaw = Wrap(ownYaw + dh);
                ownPitch = Math.Clamp(ownPitch + dv, -1.55f, 1.55f);
            }

            camera->DirH = frozenH;
            camera->DirV = frozenV;
        }
        try
        {
            if (!FreecamActive || camera != Camera())
            {
                return;
            }

            HoldRotation();
            ref var scene = ref camera->CameraBase.SceneCamera;
            var flying = calibrated && StepFlight();
            if (calibrated)
            {
                freecamForward = Vector3.Normalize(Direction(ownYaw, ownPitch, yawSign, pitchSign));
            }
            else
            {
                var lookAt = scene.LookAtVector;
                var position = scene.Object.Position;
                var direction = new Vector3(lookAt.X - position.X, lookAt.Y - position.Y, lookAt.Z - position.Z);
                if (direction.LengthSquared() > 0.0001f)
                {
                    freecamForward = Vector3.Normalize(direction);
                    Calibrate(camera, freecamForward);
                }
            }

            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var delta = Math.Clamp((float)(now - freecamLastTick) / System.Diagnostics.Stopwatch.Frequency, 0f, 0.1f);
            freecamLastTick = now;

            var flatForward = new Vector3(freecamForward.X, 0f, freecamForward.Z);
            flatForward = flatForward.LengthSquared() > 0.0001f ? Vector3.Normalize(flatForward) : Vector3.UnitZ;
            var right = Vector3.Normalize(new Vector3(-flatForward.Z, 0f, flatForward.X));
            var wish = freecamForward * freecamInput.Z + right * freecamInput.X + Vector3.UnitY * freecamInput.Y;
            if (wish.LengthSquared() > 1f)
            {
                wish = Vector3.Normalize(wish);
            }

            if (flying)
            {
                wish = Vector3.Zero;
            }

            var targetVelocity = wish * 0f * freecamSpeedFactor;
            var blend = 1f - MathF.Exp(-10f * delta);
            freecamVelocity = Vector3.Lerp(freecamVelocity, targetVelocity, blend);
            if (freecamVelocity.LengthSquared() < 0.000001f)
            {
                freecamVelocity = Vector3.Zero;
            }

            FreecamPosition += freecamVelocity * delta;
            var target = FreecamPosition + freecamForward;
            scene.Object.Position = new FFXIVClientStructs.FFXIV.Common.Math.Vector3(FreecamPosition.X, FreecamPosition.Y, FreecamPosition.Z);
            scene.LookAtVector = new FFXIVClientStructs.FFXIV.Common.Math.Vector3(target.X, target.Y, target.Z);
            var up = scene.Vector_1;
            var upLength = (up.X * up.X) + (up.Y * up.Y) + (up.Z * up.Z);
            if (upLength is > 0.8f and < 1.2f)
            {
                scene.Vector_1 = new FFXIVClientStructs.FFXIV.Common.Math.Vector3(0f, 1f, 0f);
            }
        }

        catch (Exception)
        {
        }
    }
}

internal sealed class CameraShot
{
    public float X { get; set; }

    public float Y { get; set; }

    public float Z { get; set; }

    public float Yaw { get; set; }

    public float Pitch { get; set; }
}
