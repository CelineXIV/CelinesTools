using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace C4TChat.Windows;

internal sealed class SearchWindow : Window
{
    private readonly Plugin plugin;
    private readonly ChatWindow chat;
    private int pushedColors;
    private float currentOpacity = 1f;

    public SearchWindow(Plugin plugin, ChatWindow chat)
        : base(Loc.T("Search.WindowTitle") + "###c4tchatSearch")
    {
        this.plugin = plugin;
        WindowLock.Attach(this, plugin, WindowLock.Search);
        this.chat = chat;
        Size = new Vector2(560, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(360, 300),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public override void PreDraw()
    {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + (viewport.Size / 2f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0.5f));
        if (chat.ConsumeSearchWindowFocusRequest())
        {
            ImGui.SetNextWindowFocus();
        }

        var config = plugin.Configuration;
        currentOpacity = MathF.Max(IsFocused ? config.WindowOpacity : config.UnfocusedWindowOpacity, 0.85f);
        ImGui.SetNextWindowBgAlpha(currentOpacity);
        pushedColors = C4tTheme.PushColors(config);
    }

    public override void PostDraw()
    {
        C4tTheme.PopColors(pushedColors);
        pushedColors = 0;
    }

    public override void OnClose()
    {
        chat.OnSearchWindowClosed();
    }

    public override void Draw()
    {
        var config = plugin.Configuration;
        C4tTheme.DrawDecorations(config, currentOpacity);
        var scale = ImGuiHelpers.GlobalScale;
        using var style = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 6f * scale)
            .Push(ImGuiStyleVar.PopupRounding, 6f * scale)
            .Push(ImGuiStyleVar.ChildRounding, 6f * scale)
            .Push(ImGuiStyleVar.ScrollbarRounding, 6f * scale);
        using var font = plugin.PushChatFont();
        chat.DrawSearchWindowContent(config);
    }
}
