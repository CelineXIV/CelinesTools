using System;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility.Signatures;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace C4TChat.Services;

internal sealed unsafe class ChatActivationWatcher : IDisposable
{
    private delegate byte ChatLogRefreshDelegate(nint log, ushort eventId, AtkValue* value);

    [Signature("40 53 57 41 57 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 4D 8B F8", DetourName = nameof(ChatLogRefreshDetour))]
    private Hook<ChatLogRefreshDelegate>? chatLogRefreshHook = null!;

    public event Action<string>? Activated;

    public Func<bool>? ShouldHandle { get; set; }

    public ChatActivationWatcher(IGameInteropProvider gameInteropProvider, IPluginLog log)
    {
        try
        {
            gameInteropProvider.InitializeFromAttributes(this);
            chatLogRefreshHook?.Enable();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[C4TChat] Konnte den ChatLog-OnRefresh-Hook nicht einrichten - Kartenmarkierungen und Item-Links landen dann nicht automatisch in der Texteingabe.");
        }
    }

    private byte ChatLogRefreshDetour(nint log, ushort eventId, AtkValue* value)
    {
        try
        {
            if (eventId != 0x31 || value == null || value->UInt is not (0x05 or 0x0C) || ShouldHandle?.Invoke() == false)
            {
                return chatLogRefreshHook!.Original(log, eventId, value);
            }

            var text = string.Empty;
            var str = value + 2;
            if (((int)str->Type & 0xF) == (int)AtkValueType.String && str->String.HasValue)
            {
                text = str->String.ToString() ?? string.Empty;
            }

            Activated?.Invoke(text);
            return 1;
        }
        catch (Exception)
        {
            return chatLogRefreshHook!.Original(log, eventId, value);
        }
    }

    public void Dispose() => chatLogRefreshHook?.Dispose();
}
