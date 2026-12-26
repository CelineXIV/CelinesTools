using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using KitC4T.Services;
using KitC4T.Services.HousingTracker;
using KitC4T.Services.ShoppingList;
using KitC4T.Windows;

namespace KitC4T;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/kitc4t";
    private const string LegacyCommandName = "/celinestoolkit";
    private const string RunCommandName = "/ctrun";
    private const string FreecamCommandName = "/freecam";
    private bool freecamCommandRegistered;

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IPluginLog log;
    private readonly IClientState clientState;
    private readonly IFramework framework;
    private readonly ITargetManager targetManager;
    private bool configDirty;
    private long configDirtySince;
    private readonly IChatGui chatGui;
    private readonly ITextureProvider textureProvider;
    private readonly Dictionary<string, ISharedImmediateTexture> assetTextures = new();
    private readonly MacroRunner runner;
    private readonly OrchestrionMuteService orchestrionMuteService;
    private readonly WindowSystem windowSystem = new("KitC4T");
    private ScreenFit? screenFit;
    private readonly MainWindow mainWindow;
    private readonly ChangelogWindow changelogWindow;
    private readonly QuickBarWindow quickBarWindow;
    private readonly CommandInfo openCommandInfo;
    private readonly CommandInfo runCommandInfo;
    private readonly PenumbraPanelIntegration penumbraPanelIntegration;
    private readonly UniversalisClient universalisClient;
    private readonly PaissaClient paissaClient;
    private readonly SlidecastCastBarWindow slidecastCastBarWindow;
    private readonly SlidecastCursorOverlayWindow slidecastCursorOverlayWindow;
    private readonly TradeAutoAcceptService tradeAutoAcceptService;
    private readonly GroupPoseCountdownService groupPoseCountdownService;
    private readonly FpsPingService fpsPingService;
    private readonly FpsPingOverlayWindow fpsPingOverlayWindow;
    private readonly NowPlayingWindow nowPlayingWindow;

    internal NowPlayingService NowPlaying { get; private set; } = null!;

    internal BgmDuckService BgmDuck { get; private set; } = null!;

    internal string PluginConfigDirectory => pluginInterface.ConfigDirectory.FullName;

    internal ITextureProvider TextureProvider => textureProvider;

    internal IObjectTable ObjectTable => objectTable;

    internal IFramework Framework => framework;
    private readonly TargetRadarService targetRadar;
    private readonly TargetRadarOverlay targetRadarOverlay;

    private const int LoginInitialDelayMs = 3000;

    public Configuration Configuration { get; }

    public ModPreviewScanner ModPreviewScanner { get; }

    public PreviewImageService PreviewImageService { get; }

    public PreviewTextureCache PreviewTextureCache { get; }

    public ItemLookupService ItemLookupService { get; }

    public ShoppingListPricingService ShoppingListPricingService { get; }

    public HousingTrackerService HousingTrackerService { get; }

    public PlotLocator PlotLocator { get; }

    internal LifestreamIpc Lifestream { get; }

    internal LotteryTracker Lottery { get; }

    internal C4TChatIpc C4TChat { get; private set; } = null!;

    internal CameraService Camera { get; private set; } = null!;

    internal ThemeShare Themes { get; private set; } = null!;

    internal void PrintNotice(string text) => chatGui.Print(new Dalamud.Game.Text.XivChatEntry { Type = Dalamud.Game.Text.XivChatType.Echo, Message = "[KitC4T] " + text });

    internal bool TargetRadarCustomizing
    {
        get => targetRadarOverlay.CustomizationMode;
        set => targetRadarOverlay.CustomizationMode = value;
    }

    internal void TargetRadarHiddenChanged()
    {
        targetRadar.Hidden.Clear();
        foreach (var name in Configuration.TargetRadarHidden)
        {
            targetRadar.Hidden.Add(name);
        }
    }

    internal unsafe void PlayGameSound(int seNumber)
    {
        if (seNumber is > 0 and <= 16)
        {
            FFXIVClientStructs.FFXIV.Client.UI.UIGlobals.PlaySoundEffect((uint)(36 + seNumber), null, null, 0);
        }
    }

    private readonly IObjectTable objectTable;

    internal string? CharacterKey()
    {
        var player = objectTable.LocalPlayer;
        var world = player?.HomeWorld.ValueNullable?.Name.ExtractText();
        return player == null || string.IsNullOrEmpty(world) ? null : player.Name.TextValue + "@" + world;
    }

    public FileDialogManager FileDialogManager { get; } = new();

    public bool SlidecastPreviewMode { get; set; }

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IPluginLog log,
        IClientState clientState,
        IFramework framework,
        ITextureProvider textureProvider,
        ICondition condition,
        IDataManager dataManager,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IAddonLifecycle addonLifecycle,
        IGameGui gameGui,
        IChatGui chatGui,
        ISigScanner sigScanner,
        IGameInteropProvider gameInterop,
        IKeyState keyState,
        IGameConfig gameConfig,
        IGamepadState gamepad)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.log = log;
        this.clientState = clientState;
        this.chatGui = chatGui;
        this.textureProvider = textureProvider;
        this.framework = framework;
        this.targetManager = targetManager;
        UiKit.Init(this);

        Loc.SetLanguage(this.pluginInterface.UiLanguage);

        migratedFromLegacy = LegacyMigration.Run(this.pluginInterface, log);
        WardrobeExport.Run(this.pluginInterface, log);
        Configuration = this.pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.QuickBarSelectedMacroId == null && Configuration.QuickBarSelectedMacroName is { } legacyName)
        {
            Configuration.QuickBarSelectedMacroId = Configuration.Macros.Find(m => m.Name == legacyName)?.Id;
        }

        this.framework.Update += FlushConfiguration;
        SaveConfiguration();

        var fontPath = Path.Combine(this.pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "Fonts", "Rajdhani-SemiBold.ttf");
        if (File.Exists(fontPath))
        {
            HeadingFont = this.pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddFontFromFile(fontPath, new SafeFontConfig { SizePx = 26f })));
            NavFont = this.pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddFontFromFile(fontPath, new SafeFontConfig { SizePx = 19f })));
        }

        runner = new MacroRunner(framework, log);
        orchestrionMuteService = new OrchestrionMuteService(this.pluginInterface, clientState, framework, condition, dataManager, Configuration);
        var penumbraIpc = new PenumbraIpcService(this.pluginInterface);
        ModPreviewScanner = new ModPreviewScanner(penumbraIpc);
        PreviewImageService = new PreviewImageService();
        PreviewTextureCache = new PreviewTextureCache(textureProvider);
        penumbraPanelIntegration = new PenumbraPanelIntegration(this.pluginInterface, penumbraIpc, PreviewTextureCache, Configuration);
        ItemLookupService = new ItemLookupService(dataManager, log);
        universalisClient = new UniversalisClient(log);
        ShoppingListPricingService = new ShoppingListPricingService(ItemLookupService, universalisClient, objectTable);
        paissaClient = new PaissaClient(log);
        HousingTrackerService = new HousingTrackerService(paissaClient, objectTable, universalisClient);
        PlotLocator = new PlotLocator(dataManager, gameGui, log);
        Lifestream = new LifestreamIpc(this.pluginInterface, log);
        this.objectTable = objectTable;
        Lottery = new LotteryTracker(this, addonLifecycle, framework, clientState, objectTable, targetManager, chatGui, log);

        mainWindow = new MainWindow(this, clientState);
        windowSystem.AddWindow(mainWindow);
        changelogWindow = new ChangelogWindow(this.pluginInterface, "KitC4T", Changelog.Entries, textureProvider, OpenChangelogTarget);
        windowSystem.AddWindow(changelogWindow);
        if (changelogWindow.LatestVersion is { } latestChangelog && Configuration.LastSeenChangelog != latestChangelog)
        {
            changelogWindow.ShowAfterUpdate(() =>
            {
                Configuration.LastSeenChangelog = latestChangelog;
                SaveConfiguration();
            });
        }

        quickBarWindow = new QuickBarWindow(this, this.pluginInterface, clientState, condition);
        windowSystem.AddWindow(quickBarWindow);
        quickBarWindow.IsOpen = Configuration.QuickBarEnabled;

        var slidecastService = new SlidecastService(objectTable, dataManager);
        slidecastCastBarWindow = new SlidecastCastBarWindow(this, slidecastService);
        windowSystem.AddWindow(slidecastCastBarWindow);
        slidecastCastBarWindow.IsOpen = true;

        slidecastCursorOverlayWindow = new SlidecastCursorOverlayWindow(this, slidecastService);
        windowSystem.AddWindow(slidecastCursorOverlayWindow);
        slidecastCursorOverlayWindow.IsOpen = true;

        tradeAutoAcceptService = new TradeAutoAcceptService(framework, gameGui, addonLifecycle, objectTable, log, Configuration);
        tradeAutoAcceptService.SetEnabled(Configuration.AutoAcceptTradeEnabled);

        groupPoseCountdownService = new GroupPoseCountdownService(chatGui, framework, log, Configuration);
        groupPoseCountdownService.SetEnabled(Configuration.GroupPoseCountdownEnabled);

        fpsPingService = new FpsPingService(framework, log);
        fpsPingService.SetEnabled(Configuration.FpsPingEnabled);
        fpsPingOverlayWindow = new FpsPingOverlayWindow(this, fpsPingService);
        windowSystem.AddWindow(fpsPingOverlayWindow);
        fpsPingOverlayWindow.IsOpen = true;
        NowPlaying = new NowPlayingService(log);
        NowPlaying.PreferredSource = Configuration.NowPlayingSource;
        NowPlaying.SetEnabled(Configuration.NowPlayingEnabled);
        nowPlayingWindow = new NowPlayingWindow(this, NowPlaying);
        windowSystem.AddWindow(nowPlayingWindow);
        nowPlayingWindow.IsOpen = true;
        BgmDuck = new BgmDuckService(this, framework, gameConfig, log);

        C4TChat = new C4TChatIpc(this.pluginInterface);
        if (!Configuration.CameraImportOffered)
        {
            Configuration.CameraImportOffered = true;
            try
            {
                SettingsImport.ImportCamera(this.pluginInterface, Configuration);
                SaveConfiguration();
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[KitC4T] Ältere Kamera-Einstellungen konnten nicht übernommen werden.");
            }
        }

        if (!Configuration.CameraKeysUpdated)
        {
            Configuration.CameraKeysUpdated = true;
            if (Configuration.CameraKeys.Down == 81 && Configuration.CameraKeys.Slow == 17)
            {
                Configuration.CameraKeys.Down = 17;
                Configuration.CameraKeys.Slow = 18;
            }

            SaveConfiguration();
        }

        Themes = new ThemeShare(this.pluginInterface, "KitC4T", () => C4tTheme.Export(Configuration));
        Camera = new CameraService(this, framework, clientState, keyState, objectTable, sigScanner, gameInterop, gameConfig, condition, log, gamepad);
        Seats = new SeatService(this, framework, clientState, condition, keyState, dataManager, gameGui, new WardrobeSeatIpc(this.pluginInterface));
        UpdateFreecamCommand();
        targetRadar = new TargetRadarService(this, framework, objectTable, clientState, condition, chatGui);
        targetRadarOverlay = new TargetRadarOverlay(this, targetRadar, this.pluginInterface, objectTable, targetManager, gameGui, clientState, condition);
        windowSystem.AddWindow(targetRadarOverlay);
        TargetRadarHiddenChanged();
        if (!Configuration.TargetRadarImportOffered && SettingsImport.RadarSourceFile(this.pluginInterface) != null)
        {
            Configuration.TargetRadarImportOffered = true;
            try
            {
                SettingsImport.ImportRadar(this.pluginInterface, Configuration);
                TargetRadarHiddenChanged();
                SaveConfiguration();
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[KitC4T] Ältere Ziel-Radar-Einstellungen konnten nicht übernommen werden.");
            }
        }

        openCommandInfo = new CommandInfo(OnOpenCommand) { HelpMessage = Loc.T("Command.Help.Open") };
        runCommandInfo = new CommandInfo(OnRunCommand) { HelpMessage = Loc.T("Command.Help.Run") };
        this.commandManager.AddHandler(CommandName, openCommandInfo);
        if (LegacyMigration.Check(this.pluginInterface) != LegacyMigration.LegacyState.RunningOld)
        {
            this.commandManager.AddHandler(LegacyCommandName, new CommandInfo(OnOpenCommand) { ShowInHelp = false });
            this.commandManager.AddHandler(RunCommandName, runCommandInfo);
            sharedCommandsRegistered = true;
        }

        this.pluginInterface.UiBuilder.DisableGposeUiHide = true;

        this.pluginInterface.UiBuilder.Draw += DrawUi;
        this.pluginInterface.UiBuilder.Draw += FileDialogManager.Draw;
        this.pluginInterface.UiBuilder.OpenMainUi += ToggleMainWindow;
        this.pluginInterface.UiBuilder.OpenConfigUi += ToggleMainWindow;
        this.clientState.Login += OnLogin;
        this.pluginInterface.LanguageChanged += OnLanguageChanged;

        if (clientState.IsLoggedIn)
        {
            ShowLegacyNoticeOnce();
        }
    }

    private bool migratedFromLegacy;
    private bool sharedCommandsRegistered;
    private bool legacyNoticeShown;

    private void ShowLegacyNoticeOnce()
    {
        if (legacyNoticeShown)
        {
            return;
        }

        legacyNoticeShown = true;
        var state = LegacyMigration.Check(pluginInterface);
        string? text = null;
        if (migratedFromLegacy)
        {
            text = Loc.T("Rebrand.Migrated");
        }

        if (state == LegacyMigration.LegacyState.RunningOld)
        {
            text = (text != null ? text + " " : string.Empty) + Loc.T("Rebrand.OldStillRunning");
        }
        else if (state != LegacyMigration.LegacyState.None)
        {
            text = (text != null ? text + " " : string.Empty) + Loc.T("Rebrand.UninstallOld");
        }

        if (text != null)
        {
            chatGui.Print(new Dalamud.Game.Text.XivChatEntry { Type = Dalamud.Game.Text.XivChatType.Echo, Message = "[KitC4T] " + text });
        }
    }

    internal IDalamudPluginInterface PluginInterface => pluginInterface;

    internal SeatService Seats { get; }

    internal ImTextureID? GameIcon(uint iconId)
    {
        if (iconId == 0)
        {
            return null;
        }

        return textureProvider.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(iconId)).GetWrapOrDefault()?.Handle;
    }

    internal IPluginLog Log => log;

    internal bool IsLoggedIn => clientState.IsLoggedIn;

    public IFontHandle? HeadingFont { get; }

    public IFontHandle? NavFont { get; }

    internal ImTextureID? GetAssetTexture(string folder, string fileName)
    {
        var key = folder + "/" + fileName;
        if (!assetTextures.TryGetValue(key, out var texture))
        {
            var path = Path.Combine(pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, folder, fileName);
            if (!File.Exists(path))
            {
                return null;
            }

            texture = textureProvider.GetFromFile(new FileInfo(path));
            assetTextures[key] = texture;
        }

        return texture.GetWrapOrDefault()?.Handle;
    }

    public void RunMacro(MacroSequence macro) => runner.Run(macro, Configuration.DelayMs);

    public void StopMacros() => runner.Stop();

    internal void TestGroupPose(GroupPoseCountdownTrigger trigger) => groupPoseCountdownService.RunNow(trigger);

    public bool MacroRunning => runner.IsRunning;

    public Guid? RunningMacroId => runner.RunningMacroId;

    public int MacroStepsLeft => runner.RemainingSteps;

    internal string? TargetPlayerKey()
    {
        if (targetManager.Target is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter player)
        {
            var world = player.HomeWorld.ValueNullable?.Name.ExtractText();
            return string.IsNullOrEmpty(world) ? null : player.Name.TextValue + "@" + world;
        }

        return null;
    }

    public void RefreshOrchestrion() => orchestrionMuteService.Refresh();

    internal OrchestrionMuteService Orchestrion => orchestrionMuteService;

    public void SetQuickBarEnabled(bool enabled)
    {
        Configuration.QuickBarEnabled = enabled;
        SaveConfiguration();
        quickBarWindow.IsOpen = enabled;
    }

    public void SetAutoAcceptTradeEnabled(bool enabled)
    {
        Configuration.AutoAcceptTradeEnabled = enabled;
        SaveConfiguration();
        tradeAutoAcceptService.SetEnabled(enabled);
    }

    public void SetGroupPoseCountdownEnabled(bool enabled)
    {
        Configuration.GroupPoseCountdownEnabled = enabled;
        SaveConfiguration();
        groupPoseCountdownService.SetEnabled(enabled);
    }

    public void SetNowPlayingSource(string source)
    {
        Configuration.NowPlayingSource = source;
        SaveConfiguration();
        NowPlaying.PreferredSource = source;
    }

    public void SetNowPlayingEnabled(bool enabled)
    {
        Configuration.NowPlayingEnabled = enabled;
        SaveConfiguration();
        NowPlaying.SetEnabled(enabled);
    }

    public void SetFpsPingEnabled(bool enabled)
    {
        Configuration.FpsPingEnabled = enabled;
        SaveConfiguration();
        fpsPingService.SetEnabled(enabled);
    }

    public void SaveConfiguration()
    {
        if (!configDirty)
        {
            configDirtySince = Environment.TickCount64;
        }

        configDirty = true;
    }

    public void SaveConfigurationNow()
    {
        configDirty = false;
        pluginInterface.SavePluginConfig(Configuration);
    }

    private void FlushConfiguration(IFramework fw)
    {
        if (configDirty && Environment.TickCount64 - configDirtySince > 750)
        {
            SaveConfigurationNow();
        }
    }

    private static readonly string[] CameraPluginHints = { "cammy", "brio", "ktisis", "freecam", "camera" };
    private IReadOnlyList<string> cameraConflicts = Array.Empty<string>();
    private long cameraConflictsAt;

    internal IReadOnlyList<string> CameraConflicts()
    {
        var now = Environment.TickCount64;
        if (now - cameraConflictsAt < 5000)
        {
            return cameraConflicts;
        }

        cameraConflictsAt = now;
        var found = new List<string>();
        try
        {
            foreach (var other in pluginInterface.InstalledPlugins)
            {
                if (!other.IsLoaded || string.Equals(other.InternalName, pluginInterface.InternalName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = (other.InternalName + " " + other.Name).ToLowerInvariant();
                if (CameraPluginHints.Any(key.Contains))
                {
                    found.Add(other.Name);
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[KitC4T] Plugin-Liste konnte nicht gelesen werden.");
        }

        cameraConflicts = found;
        return cameraConflicts;
    }

    private readonly Dictionary<string, (bool Loaded, long At)> pluginLoaded = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsPluginLoaded(string internalName)
    {
        var now = Environment.TickCount64;
        if (pluginLoaded.TryGetValue(internalName, out var cached) && now - cached.At < 5000)
        {
            return cached.Loaded;
        }

        var loaded = false;
        try
        {
            loaded = pluginInterface.InstalledPlugins.Any(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[KitC4T] Plugin-Liste konnte nicht gelesen werden.");
        }

        pluginLoaded[internalName] = (loaded, now);
        return loaded;
    }

    internal void RunCommand(string command) => commandManager.ProcessCommand(command);

    internal sealed record LoadedPluginInfo(string Name, string InternalName, bool HasMainUi, bool HasConfigUi);

    private List<LoadedPluginInfo> loadedPlugins = new();
    private long loadedPluginsAt;
    private bool loadedPluginsValid;

    internal IReadOnlyList<LoadedPluginInfo> LoadedPlugins()
    {
        var now = Environment.TickCount64;
        if (loadedPluginsValid && now - loadedPluginsAt < 3000)
        {
            return loadedPlugins;
        }

        loadedPluginsAt = now;
        loadedPluginsValid = true;
        try
        {
            loadedPlugins = pluginInterface.InstalledPlugins
                .Where(p => p.IsLoaded)
                .Select(p => new LoadedPluginInfo(p.Name, p.InternalName, p.HasMainUi, p.HasConfigUi))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[KitC4T] Plugin-Liste konnte nicht gelesen werden.");
        }

        return loadedPlugins;
    }

    internal bool OpenPluginUi(string internalName, bool config)
    {
        try
        {
            var target = pluginInterface.InstalledPlugins.FirstOrDefault(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                return false;
            }

            if (config ? target.HasConfigUi : target.HasMainUi)
            {
                if (config)
                {
                    target.OpenConfigUi();
                }
                else
                {
                    target.OpenMainUi();
                }

                return true;
            }

            if (target.HasMainUi)
            {
                target.OpenMainUi();
                return true;
            }

            if (target.HasConfigUi)
            {
                target.OpenConfigUi();
                return true;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[KitC4T] Plugin-Fenster konnte nicht geöffnet werden: " + internalName);
        }

        return false;
    }

    internal void UpdateFreecamCommand()
    {
        var want = Configuration.CameraEnabled;
        if (want == freecamCommandRegistered)
        {
            return;
        }

        if (want)
        {
            freecamCommandRegistered = commandManager.AddHandler(FreecamCommandName, new CommandInfo((_, _) => ToggleFreecamCommand()) { HelpMessage = Loc.T("Command.Help.Freecam") });
            if (!freecamCommandRegistered)
            {
                log.Warning("[KitC4T] /freecam ist bereits von einem anderen Plugin belegt.");
            }
        }
        else
        {
            commandManager.RemoveHandler(FreecamCommandName);
            freecamCommandRegistered = false;
        }
    }

    internal bool FreecamCommandRegistered => freecamCommandRegistered;

    private void ToggleFreecamCommand()
    {
        if (Camera.Enabled)
        {
            Camera.ToggleFreecam();
        }
    }

    internal void ShowChangelog() => changelogWindow.Show();

    private bool OpenChangelogTarget(string target)
    {
        if (target.Equals("main", StringComparison.OrdinalIgnoreCase))
        {
            mainWindow.IsOpen = true;
            return true;
        }

        return false;
    }

    private void OnOpenCommand(string command, string args)
    {
        var arg = args.Trim();
        if (arg.Equals("changelog", StringComparison.OrdinalIgnoreCase))
        {
            changelogWindow.Show();
            return;
        }

        if (arg.Equals("nocollide", StringComparison.OrdinalIgnoreCase))
        {
            if (!Camera.Enabled)
            {
                PrintNotice(Loc.T("Camera.ModuleOff"));
                return;
            }

            Configuration.CameraNoClip = !Configuration.CameraNoClip;
            Camera.ApplyNoClip(Configuration.CameraNoClip);
            SaveConfiguration();
            return;
        }

        mainWindow.Toggle();
    }

    private void OnRunCommand(string command, string args)
    {
        var name = args.Trim();
        if (string.IsNullOrEmpty(name))
        {
            log.Warning(Loc.T("Log.NoNameGiven"));
            return;
        }

        var macro = Configuration.Macros.Find(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        if (macro == null)
        {
            log.Warning(Loc.T("Log.MacroNotFound", name));
            return;
        }

        RunMacro(macro);
    }

    private void OnLogin()
    {
        ShowLegacyNoticeOnce();

        var loginMacros = Configuration.Macros.FindAll(m => m.RunOnLogin);
        if (loginMacros.Count > 0)
        {
            runner.RunMany(loginMacros, Configuration.DelayMs, LoginInitialDelayMs);
        }

        if (Configuration.QuickBarEnabled)
        {
            quickBarWindow.IsOpen = true;
        }
    }

    private void OnLanguageChanged(string langCode)
    {
        Loc.SetLanguage(langCode);
        openCommandInfo.HelpMessage = Loc.T("Command.Help.Open");
        runCommandInfo.HelpMessage = Loc.T("Command.Help.Run");
    }

    private void DrawUi()
    {
        Seats.Draw();
        var fit = screenFit ??= new ScreenFit(windowSystem, PluginConfigDirectory, pluginInterface.UiBuilder);
        fit.Update();
        using (fit.PushFont())
        {
            windowSystem.Draw();
        }
    }

    private void ToggleMainWindow() => mainWindow.Toggle();

    public void ToggleMainUi() => mainWindow.Toggle();

    internal void OpenMainPage(ToolkitPage page) => mainWindow.OpenPage(page);

    public void Dispose()
    {
        framework.Update -= FlushConfiguration;
        if (configDirty)
        {
            SaveConfigurationNow();
        }

        pluginInterface.UiBuilder.Draw -= DrawUi;
        pluginInterface.UiBuilder.Draw -= FileDialogManager.Draw;
        pluginInterface.UiBuilder.OpenMainUi -= ToggleMainWindow;
        pluginInterface.UiBuilder.OpenConfigUi -= ToggleMainWindow;
        clientState.Login -= OnLogin;
        pluginInterface.LanguageChanged -= OnLanguageChanged;

        screenFit?.Dispose();
        windowSystem.RemoveAllWindows();
        changelogWindow.Dispose();

        commandManager.RemoveHandler(CommandName);
        if (freecamCommandRegistered)
        {
            commandManager.RemoveHandler(FreecamCommandName);
            freecamCommandRegistered = false;
        }
        if (sharedCommandsRegistered)
        {
            commandManager.RemoveHandler(LegacyCommandName);
            commandManager.RemoveHandler(RunCommandName);
        }

        runner.Dispose();
        orchestrionMuteService.Dispose();
        PreviewImageService.Dispose();
        PreviewTextureCache.Dispose();
        penumbraPanelIntegration.Dispose();
        universalisClient.Dispose();
        paissaClient.Dispose();
        tradeAutoAcceptService.Dispose();
        groupPoseCountdownService.Dispose();
        fpsPingService.Dispose();
        BgmDuck.Dispose();
        NowPlaying.Dispose();
        nowPlayingWindow.Dispose();
        Lottery.Dispose();
        targetRadar.Dispose();
        Seats.Dispose();
        Camera.Dispose();
        Themes.Dispose();
        targetRadarOverlay.Dispose();
        HeadingFont?.Dispose();
        NavFont?.Dispose();
    }
}
