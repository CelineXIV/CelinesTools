using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace C4TWardrobe.Windows;

internal sealed class MouseControlOverlay : Window
{
    private const ImGuiWindowFlags OverlayFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
        | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings
        | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking;

    private readonly Plugin plugin;

    public MouseControlOverlay(Plugin plugin) : base("##C4TWardrobeMouseControl", OverlayFlags)
    {
        this.plugin = plugin;
        ShowCloseButton = false;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        IsOpen = true;
    }

    public override bool DrawConditions() => plugin.Camera.MouseControlAvailable && !plugin.Screenshots.Pending;

    public override void PreDraw()
    {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos);
        ImGui.SetNextWindowSize(viewport.Size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
    }

    public override void PostDraw() => ImGui.PopStyleVar();

    public override void Draw()
    {
        ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
        ImGui.InvisibleButton("##mouseArea", ImGui.GetContentRegionAvail(), ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var io = ImGui.GetIO();
        var camera = plugin.Camera;
        if (ImGui.IsItemActive())
        {
            var delta = io.MouseDelta;
            if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
            {
                camera.OrbitBy(delta.X * 0.008f, delta.Y * 0.008f);
            }
            else if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                camera.RotateCharacterBy(delta.X * 0.012f);
            }
        }

        if (ImGui.IsItemHovered() && io.MouseWheel != 0f)
        {
            camera.ZoomBy(io.MouseWheel);
        }
    }
}
