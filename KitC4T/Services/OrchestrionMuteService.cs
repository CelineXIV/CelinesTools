using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace KitC4T.Services;

internal enum BgmReason
{
    Off,
    Category,
    Zone,
    Combat,
    Cutscene,
    Performing,
}

internal sealed class OrchestrionMuteService : IDisposable
{
    private const string MuteCommand = "/porch play 1";
    private const string UnmuteCommand = "/porch play 0";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IClientState clientState;
    private readonly IFramework framework;
    private readonly ICondition condition;
    private readonly IDataManager data;
    private readonly Configuration configuration;

    private bool? applied = false;
    private long settleUntil;
    private long nextCheck;
    private bool porchLoaded;
    private long porchCheckedAt;

    public OrchestrionMuteService(IDalamudPluginInterface pluginInterface, IClientState clientState, IFramework framework, ICondition condition, IDataManager data, Configuration configuration)
    {
        this.pluginInterface = pluginInterface;
        this.clientState = clientState;
        this.framework = framework;
        this.condition = condition;
        this.data = data;
        this.configuration = configuration;

        this.framework.Update += OnFrameworkUpdate;
        this.clientState.Login += OnLogin;
        this.clientState.Logout += OnLogout;
        this.clientState.TerritoryChanged += OnTerritoryChanged;
        settleUntil = Environment.TickCount64 + Delay;
    }

    public bool Muted => applied == true;

    public bool PorchLoaded => CheckPorch();

    public BgmZone? CurrentZone => clientState.IsLoggedIn && clientState.TerritoryType != 0 ? BgmZones.Describe(data, clientState.TerritoryType) : null;

    public BgmZone Describe(uint territory) => BgmZones.Describe(data, territory);

    private int Delay => Math.Clamp(configuration.OrchestrionDelayMs, 0, 15000);

    public void Refresh()
    {
        settleUntil = 0;
        nextCheck = 0;
    }

    public (bool Mute, BgmReason Reason) Evaluate()
    {
        if (!configuration.MuteOrchestrion || CurrentZone is not { } zone)
        {
            return (false, BgmReason.Off);
        }

        var mute = !configuration.OrchestrionHearCategories.Contains(zone.Category);
        var reason = BgmReason.Category;
        if (configuration.OrchestrionZoneOverrides.TryGetValue(zone.Territory, out var zoneMute))
        {
            mute = zoneMute;
            reason = BgmReason.Zone;
        }

        if (configuration.OrchestrionCombatMode != 0 && condition[ConditionFlag.InCombat])
        {
            mute = configuration.OrchestrionCombatMode == 2;
            reason = BgmReason.Combat;
        }

        if (configuration.OrchestrionCutsceneMode != 0 && (condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]))
        {
            mute = configuration.OrchestrionCutsceneMode == 2;
            reason = BgmReason.Cutscene;
        }

        if (configuration.OrchestrionPerformMode != 0 && condition[ConditionFlag.Performing])
        {
            mute = configuration.OrchestrionPerformMode == 2;
            reason = BgmReason.Performing;
        }

        return (mute, reason);
    }

    private void OnLogin()
    {
        applied = false;
        settleUntil = Environment.TickCount64 + Delay;
    }

    private void OnLogout(int type, int code)
    {
        applied = false;
    }

    private void OnTerritoryChanged(uint territoryType)
    {
        if (applied == true)
        {
            applied = null;
        }

        settleUntil = Environment.TickCount64 + Delay;
    }

    private void OnFrameworkUpdate(IFramework fw)
    {
        var now = Environment.TickCount64;
        if (now < settleUntil || now < nextCheck || !clientState.IsLoggedIn || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
        {
            return;
        }

        nextCheck = now + 250;
        var (mute, _) = Evaluate();
        if (applied == mute)
        {
            return;
        }

        if (!CheckPorch())
        {
            return;
        }

        ChatSender.Send(mute ? MuteCommand : UnmuteCommand);
        applied = mute;
    }

    private bool CheckPorch()
    {
        var now = Environment.TickCount64;
        if (porchCheckedAt != 0 && now - porchCheckedAt < 5000)
        {
            return porchLoaded;
        }

        porchCheckedAt = now;
        porchLoaded = false;
        foreach (var installed in pluginInterface.InstalledPlugins)
        {
            if (installed.IsLoaded && installed.InternalName.Contains("Orchestrion", StringComparison.OrdinalIgnoreCase))
            {
                porchLoaded = true;
                break;
            }
        }

        return porchLoaded;
    }

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        clientState.Login -= OnLogin;
        clientState.Logout -= OnLogout;
        clientState.TerritoryChanged -= OnTerritoryChanged;
    }
}
