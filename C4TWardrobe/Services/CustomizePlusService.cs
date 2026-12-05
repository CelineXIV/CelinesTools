using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace C4TWardrobe.Services;

internal sealed record CustomizeProfileInfo(Guid Id, string Name, string Path, bool Enabled);

internal sealed class CustomizePlusService : IDisposable
{
    private readonly Plugin plugin;
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IPluginLog log;
    private bool assigned;
    private long availableAt;
    private bool available;
    private long listAt;
    private List<CustomizeProfileInfo> list = new();
    private long reapplyAt;

    public CustomizePlusService(Plugin plugin, IDalamudPluginInterface pi, IFramework framework, IClientState clientState, IObjectTable objectTable, IPluginLog log)
    {
        this.plugin = plugin;
        this.pi = pi;
        this.framework = framework;
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.log = log;
        framework.Update += Tick;
        clientState.Login += OnLogin;
        reapplyAt = Environment.TickCount64 + 5000;
    }

    public void Dispose()
    {
        framework.Update -= Tick;
        clientState.Login -= OnLogin;
        Clear();
    }

    public bool Available
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - availableAt > 3000)
            {
                availableAt = now;
                try
                {
                    var (breaking, _) = pi.GetIpcSubscriber<(int, int)>("CustomizePlus.General.GetApiVersion").InvokeFunc();
                    available = breaking == 6;
                }
                catch (Exception)
                {
                    available = false;
                }
            }

            return available;
        }
    }

    public Guid? Applied { get; private set; }

    private void OnLogin() => reapplyAt = Environment.TickCount64 + 5000;

    private void Tick(IFramework fw)
    {
        if (reapplyAt == 0 || Environment.TickCount64 < reapplyAt || objectTable.LocalPlayer == null)
        {
            return;
        }

        reapplyAt = 0;
        if (plugin.Profiles.Active is { CustomizeProfile: not null } profile)
        {
            Apply(profile);
        }
    }

    public IReadOnlyList<CustomizeProfileInfo> Profiles(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now - listAt < 5000)
        {
            return list;
        }

        listAt = now;
        if (!Available)
        {
            list = new List<CustomizeProfileInfo>();
            return list;
        }

        try
        {
            var raw = pi.GetIpcSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>>("CustomizePlus.Profile.GetList").InvokeFunc();
            list = raw.Select(p => new CustomizeProfileInfo(p.Item1, p.Item2, string.IsNullOrEmpty(p.Item3) ? p.Item2 : p.Item3, p.Item6))
                .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Customize+-Profile konnten nicht gelesen werden.");
            list = new List<CustomizeProfileInfo>();
        }

        return list;
    }

    public string? NameOf(Guid id) => Profiles().FirstOrDefault(p => p.Id == id)?.Path;

    public string? Apply(WardrobeProfile? profile)
    {
        if (profile?.CustomizeProfile is not { } id)
        {
            Clear();
            return null;
        }

        if (!Available || objectTable.LocalPlayer == null)
        {
            return null;
        }

        try
        {
            var (code, json) = pi.GetIpcSubscriber<Guid, (int, string?)>("CustomizePlus.Profile.GetByUniqueId").InvokeFunc(id);
            if (code != 0 || string.IsNullOrEmpty(json))
            {
                Clear();
                return Loc.T("CPlus.Missing");
            }

            var (result, _) = pi.GetIpcSubscriber<ushort, string, (int, Guid?)>("CustomizePlus.Profile.SetTemporaryProfileOnCharacter").InvokeFunc(0, json);
            if (result != 0)
            {
                return "Customize+: " + result;
            }

            assigned = true;
            Applied = id;
            return null;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Customize+-Profil konnte nicht gesetzt werden.");
            return "Customize+: " + ex.Message;
        }
    }

    public void Clear()
    {
        if (!assigned)
        {
            return;
        }

        assigned = false;
        Applied = null;
        try
        {
            pi.GetIpcSubscriber<ushort, int>("CustomizePlus.Profile.DeleteTemporaryProfileOnCharacter").InvokeFunc(0);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Customize+-Profil konnte nicht entfernt werden.");
        }
    }
}
