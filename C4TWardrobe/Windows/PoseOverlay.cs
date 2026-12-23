using System;
using System.Numerics;
using C4TWardrobe.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace C4TWardrobe.Windows;

internal static class PoseOverlay
{
    private static readonly Vector4 Red = new(1f, 0.38f, 0.38f, 1f);
    private static readonly Vector4 Grey = new(0.6f, 0.6f, 0.65f, 1f);

    private const string WindowName = "C4T Pose##c4tPoseIndicator";

    private static float S => ImGuiHelpers.GlobalScale * ScreenFit.ContentScale;

    public static void Draw(Plugin plugin)
    {
        if (!plugin.Configuration.EmotePoseOverlay || !plugin.IsLoggedIn)
        {
            return;
        }

        var emotes = plugin.Emotes;
        var goal = emotes.PoseGoal;
        var required = goal != null ? EmoteService.RequiredPose(goal) : null;
        var target = goal != null ? EmoteService.PositionOf(goal) : EmotePosition.Standing;
        var current = emotes.CurrentPose();
        var inPosition = goal != null && current is { } c && c.Position == target;
        var matched = inPosition && current!.Value.Pose == required;
        var color = goal == null || required == null ? Grey : matched ? UiKit.Good : inPosition ? UiKit.Warn : Red;

        var size = 30f * S;
        ImGui.SetNextWindowPos(new Vector2(ImGui.GetIO().DisplaySize.X / 2f, 60f * S), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(4f * S));
        using var borderSize = ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, 0f);
        using var minSize = ImRaii.PushStyle(ImGuiStyleVar.WindowMinSize, Vector2.One);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBackground;
        ScreenFit.Track(WindowName, true);
        if (!ImGui.Begin(WindowName, flags))
        {
            ImGui.End();
            return;
        }

        ImGui.SetWindowFontScale(ScreenFit.ContentScale);

        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var center = start + new Vector2(size / 2f);
        var active = goal != null && !matched;
        var pulse = active ? 0.7f + 0.3f * MathF.Sin((float)(Environment.TickCount64 % 1200) / 1200f * MathF.Tau) : 1f;
        drawList.AddCircleFilled(center, size / 2f, ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.1f, 0.85f)), 32);
        drawList.AddCircleFilled(center, size / 2f - 3f * S, ImGui.GetColorU32(color with { W = (goal == null ? 0.25f : 0.35f) * pulse }), 32);
        drawList.AddCircle(center, size / 2f - 1.5f * S, ImGui.GetColorU32(color with { W = goal == null ? 0.5f : 0.95f }), 32, 2f * S);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var icon = (goal == null ? FontAwesomeIcon.Male : matched ? FontAwesomeIcon.Check : PositionIcon(target)).ToIconString();
            var iconSize = ImGui.CalcTextSize(icon);
            drawList.AddText(center - iconSize / 2f, ImGui.GetColorU32(goal == null ? Grey with { W = 0.7f } : color), icon);
        }

        ImGui.Dummy(new Vector2(size));
        if (ImGui.IsWindowHovered())
        {
            ImGui.BeginTooltip();
            if (goal == null || required == null)
            {
                ImGui.TextColored(Grey, Loc.T("Emotes.Overlay.Idle"));
            }
            else
            {
                ImGui.TextColored(color, matched ? Loc.T("Emotes.Overlay.Ready") : inPosition ? Loc.T("Emotes.Overlay.WrongPose") : Loc.T("Emotes.Overlay.WrongPosition"));
                ImGui.TextUnformatted(goal.Name);
                if (matched)
                {
                    ImGui.TextDisabled(Loc.T("Emotes.Overlay.Have"));
                }
                else if (inPosition)
                {
                    ImGui.TextDisabled(emotes.PoseTargetActive ? Loc.T("Emotes.Pose.Seeking") : Loc.T("Emotes.Overlay.Cpose", current!.Value.Pose, required.Value));
                }
                else
                {
                    ImGui.TextDisabled(target == EmotePosition.Standing ? Loc.T("Emotes.Overlay.StandUp") : Loc.T("Emotes.Overlay.SitDown", goal.Command ?? string.Empty));
                }
            }

            ImGui.Separator();
            ImGui.TextDisabled(Loc.T("Emotes.Overlay.Tooltip"));
            ImGui.EndTooltip();
            if (goal != null && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                emotes.ClearPoseGoal();
            }
        }

        ImGui.End();
    }

    private static FontAwesomeIcon PositionIcon(EmotePosition position) => position switch
    {
        EmotePosition.Standing => FontAwesomeIcon.Male,
        EmotePosition.Sitting => FontAwesomeIcon.Chair,
        EmotePosition.Ground => FontAwesomeIcon.Couch,
        EmotePosition.Lying => FontAwesomeIcon.Bed,
        EmotePosition.Dance => FontAwesomeIcon.Music,
        _ => FontAwesomeIcon.Smile,
    };
}
