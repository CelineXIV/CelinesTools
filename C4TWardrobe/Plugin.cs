using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C4TWardrobe.Services;
using C4TWardrobe.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace C4TWardrobe;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/c4twardrobe";
    private const string ShortCommandName = "/wardrobe";
    private const string LegacyCommandName = "/ctglamourer";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IPluginLog log;
    private readonly IClientState clientState;
    private readonly IFramework framework;
    private readonly ITextureProvider textureProvider;
    private readonly IObjectTable objectTable;
    private readonly Dictionary<string, ISharedImmediateTexture> assetTextures = new();
    private readonly WindowSystem windowSystem = new("C4TWardrobe");
    private ScreenFit? screenFit;
    private readonly GlamourerIpcService glamourerIpcService;
    private readonly GlamourerZoomWindow glamourerZoomWindow;
    private readonly GlamourerPreviewWindow glamourerPreviewWindow;
    private readonly SettingsWindow settingsWindow;
    private readonly ChangelogWindow changelogWindow;
    private readonly List<string> registeredCommands = new();
    private readonly FolderMigration folderMigration;

    internal IChatGui ChatGui { get; }
    private bool configDirty;
    private long configDirtySince;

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
        IGameGui gameGui,
        ISigScanner sigScanner,
        IGameInteropProvider gameInterop,
        IKeyState keyState,
        IGameConfig gameConfig,
        IGamepadState gamepad,
        IChatGui chatGui)
    {
        ChatGui = chatGui;
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.log = log;
        this.clientState = clientState;
        this.framework = framework;
        this.textureProvider = textureProvider;
        this.objectTable = objectTable;
        UiKit.Init(this);
        Loc.SetLanguage(pluginInterface.UiLanguage);

        configStore = new ConfigStore(pluginInterface, log);
        Configuration = configStore.Load(out var migrated);
        if (!Configuration.ImportedFromKit)
        {
            Configuration.ImportedFromKit = true;
            KitImport.CopyFiles(pluginInterface, log);
        }

        framework.Update += FlushConfiguration;
        if (migrated)
        {
            SaveConfigurationNow();
        }
        else
        {
            SaveConfiguration();
        }

        var fontPath = Path.Combine(pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "Fonts", "Rajdhani-SemiBold.ttf");
        if (File.Exists(fontPath))
        {
            HeadingFont = pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddFontFromFile(fontPath, new SafeFontConfig { SizePx = 26f })));
            NavFont = pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddFontFromFile(fontPath, new SafeFontConfig { SizePx = 19f })));
        }

        var penumbraIpc = new PenumbraIpcService(pluginInterface);
        ModPreviewScanner = new ModPreviewScanner(penumbraIpc);
        PreviewImageService = new PreviewImageService();
        PreviewTextureCache = new PreviewTextureCache(textureProvider);
        glamourerIpcService = new GlamourerIpcService(pluginInterface);
        GameGui = gameGui;

        glamourerZoomWindow = new GlamourerZoomWindow(pluginInterface, Configuration, glamourerIpcService, PreviewTextureCache, PreviewImageService, FileDialogManager);
        windowSystem.AddWindow(glamourerZoomWindow);

        Wardrobe = new WardrobeService(pluginInterface, dataManager, log);
        Wardrobe.ExtraActiveMods = WornDesignMods;
        Wardrobe.ShareMods = Configuration.ShareModsWithPlugins;
        Wardrobe.PartialUndress = Configuration.AllowPartialUndress;
        Designs = new DesignBuilder(pluginInterface, log);
        GlamourerConfig = new GlamourerConfigFile(pluginInterface);
        CustomizeData = new CustomizeData(dataManager);
        Looks = new LookParts(this);
        ModRepair = new ModRepair(this);
        Screenshots = new ScreenshotService(framework, gameGui, objectTable, log) { HideHud = () => Configuration.ScreenshotHideHud };
        Camera = new CameraService(this, framework, clientState, keyState, objectTable, sigScanner, gameInterop, gameConfig, condition, log, gamepad);

        glamourerPreviewWindow = new GlamourerPreviewWindow(this, pluginInterface, glamourerIpcService, objectTable, targetManager, PreviewTextureCache, PreviewImageService, FileDialogManager, glamourerZoomWindow);
        windowSystem.AddWindow(glamourerPreviewWindow);
        settingsWindow = new SettingsWindow(this);
        windowSystem.AddWindow(settingsWindow);
        changelogWindow = new ChangelogWindow(pluginInterface, "C4T Wardrobe", Changelog.Entries, textureProvider, OpenChangelogTarget);
        windowSystem.AddWindow(changelogWindow);
        if (changelogWindow.LatestVersion is { } latestChangelog && Configuration.LastSeenChangelog != latestChangelog)
        {
            changelogWindow.ShowAfterUpdate(() =>
            {
                Configuration.LastSeenChangelog = latestChangelog;
                SaveConfiguration();
            });
        }
        windowSystem.AddWindow(new MouseControlOverlay(this));

        OutfitAutomation = new OutfitAutomationService(this, framework, clientState, objectTable, dataManager, glamourerIpcService, log);
        Profiles = new ProfileService(this, framework, clientState, objectTable);
        WardrobeCare = new WardrobeCareService(this, framework, clientState);
        folderMigration = new FolderMigration(this, framework, log);
        Honorific = new HonorificService(this, pluginInterface, framework, clientState, objectTable, log);
        CustomizePlus = new CustomizePlusService(this, pluginInterface, framework, clientState, objectTable, log);
        Moodles = new MoodlesService(pluginInterface, objectTable, log);
        Emotes = new EmoteService(this, dataManager, framework, clientState, commandManager);
        Themes = new ThemeShare(this.pluginInterface, "C4TWardrobe", () => C4tTheme.Export(Configuration));
        seatEmoteIpc = new SeatEmoteIpc(this, pluginInterface);
        Weapons = new WeaponService(this, pluginInterface, framework, clientState, objectTable, dataManager, log);
        Profiles.MigratePluginSets();
        Backups = new BackupService(this, framework, log);

        foreach (var name in new[] { CommandName, ShortCommandName, LegacyCommandName })
        {
            if (commandManager.AddHandler(name, new CommandInfo(OnCommand) { HelpMessage = Loc.T("Command.Help.Wardrobe"), ShowInHelp = name == CommandName }))
            {
                registeredCommands.Add(name);
            }
        }

        pluginInterface.UiBuilder.DisableGposeUiHide = true;
        pluginInterface.UiBuilder.Draw += DrawUi;
        pluginInterface.UiBuilder.Draw += FileDialogManager.Draw;
        pluginInterface.UiBuilder.OpenMainUi += ToggleGlamourerPreviewWindow;
        pluginInterface.UiBuilder.OpenConfigUi += ToggleSettings;
        pluginInterface.LanguageChanged += OnLanguageChanged;
    }

    public Configuration Configuration { get; }

    public ModPreviewScanner ModPreviewScanner { get; }

    public PreviewImageService PreviewImageService { get; }

    public PreviewTextureCache PreviewTextureCache { get; }

    public FileDialogManager FileDialogManager { get; } = new();

    public IFontHandle? HeadingFont { get; }

    public IFontHandle? NavFont { get; }

    internal ScreenshotService Screenshots { get; }

    internal GlamourerConfigFile GlamourerConfig { get; }

    internal ModRepair ModRepair { get; }

    internal OutfitAutomationService OutfitAutomation { get; }

    internal ProfileService Profiles { get; }

    internal WardrobeCareService WardrobeCare { get; }

    internal GlamourerIpcService GlamourerIpc => glamourerIpcService;

    internal IGameGui GameGui { get; }

    internal CustomizeData CustomizeData { get; }

    internal LookParts Looks { get; }

    internal CameraService Camera { get; }

    internal WardrobeService Wardrobe { get; }

    internal HonorificService Honorific { get; }

    internal CustomizePlusService CustomizePlus { get; }

    internal MoodlesService Moodles { get; }

    internal EmoteService Emotes { get; }

    private readonly SeatEmoteIpc seatEmoteIpc;

    internal bool KitSeatPromptActive => seatEmoteIpc.KitPromptActive;

    internal WeaponService Weapons { get; }

    internal BackupService Backups { get; }

    internal DesignBuilder Designs { get; }

    internal Guid? WornDesign { get; set; }

    internal string PluginConfigDirectory => pluginInterface.ConfigDirectory.FullName;

    internal ITextureProvider TextureProvider => textureProvider;

    internal IObjectTable ObjectTable => objectTable;

    internal IFramework Framework => framework;

    internal IDalamudPluginInterface PluginInterface => pluginInterface;

    internal ThemeShare Themes { get; private set; } = null!;

    internal bool IsLoggedIn => clientState.IsLoggedIn;

    private Guid? wornModsFor;
    private string[] wornMods = Array.Empty<string>();
    private long wornModsAt;

    private IEnumerable<string> WornDesignMods()
    {
        if (WornDesign is not { } worn)
        {
            return Array.Empty<string>();
        }

        var now = Environment.TickCount64;
        if (wornModsFor != worn || now - wornModsAt > 10000)
        {
            wornModsFor = worn;
            wornModsAt = now;
            wornMods = Designs.Load(worn)?.Mods.Select(m => m.Directory).ToArray() ?? Array.Empty<string>();
        }

        return wornMods;
    }

    internal ImTextureID? GameIcon(uint iconId)
    {
        if (iconId == 0)
        {
            return null;
        }

        return textureProvider.TryGetFromGameIcon(new GameIconLookup(iconId), out var icon) ? icon.GetWrapOrDefault()?.Handle : null;
    }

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

    public void ToggleGlamourerPreviewWindow() => glamourerPreviewWindow.Toggle();

    public void ToggleSettings() => settingsWindow.Toggle();

    public void SaveConfiguration()
    {
        if (!configDirty)
        {
            configDirtySince = Environment.TickCount64;
        }

        configDirty = true;
    }

    private readonly ConfigStore configStore;

    public void SaveConfigurationNow()
    {
        configDirty = false;
        configStore.Save(Configuration);
    }

    private void FlushConfiguration(IFramework fw)
    {
        if (configDirty && Environment.TickCount64 - configDirtySince > 750)
        {
            configDirty = false;
            configStore.Save(Configuration, true);
        }
    }

    internal void ShowChangelog() => changelogWindow.Show();

    private bool OpenChangelogTarget(string target)
    {
        switch (target.ToLowerInvariant())
        {
            case "settings":
                settingsWindow.IsOpen = true;
                return true;
            case "main":
                glamourerPreviewWindow.IsOpen = true;
                return true;
            default:
                return false;
        }
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("changelog", StringComparison.OrdinalIgnoreCase))
        {
            changelogWindow.Show();
            return;
        }

        if (args.Trim().Equals("settings", StringComparison.OrdinalIgnoreCase) || args.Trim().Equals("config", StringComparison.OrdinalIgnoreCase))
        {
            settingsWindow.Toggle();
            return;
        }

        glamourerPreviewWindow.Toggle();
    }

    private void OnLanguageChanged(string langCode) => Loc.SetLanguage(langCode);

    private void DrawUi()
    {
        if (Screenshots.HideUi)
        {
            return;
        }

        var fit = screenFit ??= new ScreenFit(windowSystem, PluginConfigDirectory, pluginInterface.UiBuilder);
        fit.Update();
        using (fit.PushFont())
        {
            windowSystem.Draw();
        }
        PoseOverlay.Draw(this);
    }

    internal void RemapDesign(Guid from, Guid to)
    {
        var c = Configuration;
        if (WornDesign == from)
        {
            WornDesign = to;
        }

        for (var i = 0; i < c.GlamourerFavorites.Count; i++)
        {
            if (c.GlamourerFavorites[i] == from)
            {
                c.GlamourerFavorites[i] = to;
            }
        }

        for (var i = 0; i < c.GlamourerRecent.Count; i++)
        {
            if (c.GlamourerRecent[i] == from)
            {
                c.GlamourerRecent[i] = to;
            }
        }

        if (c.LookCompositions.Remove(from, out var composition))
        {
            c.LookCompositions[to] = composition;
        }

        if (c.OutfitTags.Remove(from, out var tags))
        {
            c.OutfitTags[to] = tags;
        }

        foreach (var rule in c.OutfitRules)
        {
            for (var i = 0; i < rule.Designs.Count; i++)
            {
                if (rule.Designs[i] == from)
                {
                    rule.Designs[i] = to;
                }
            }
        }

        foreach (var profile in c.Profiles)
        {
            if (profile.BaseLook == from)
            {
                profile.BaseLook = to;
            }

            if (profile.LastOutfit == from)
            {
                profile.LastOutfit = to;
            }
        }

        foreach (var key in c.DefaultBaseLooks.Where(p => p.Value == from).Select(p => p.Key).ToList())
        {
            c.DefaultBaseLooks[key] = to;
        }

        SaveConfiguration();
    }

    public void Dispose()
    {
        framework.Update -= FlushConfiguration;
        seatEmoteIpc.Dispose();
        Themes.Dispose();
        pluginInterface.UiBuilder.Draw -= DrawUi;
        pluginInterface.UiBuilder.Draw -= FileDialogManager.Draw;
        pluginInterface.UiBuilder.OpenMainUi -= ToggleGlamourerPreviewWindow;
        pluginInterface.UiBuilder.OpenConfigUi -= ToggleSettings;
        pluginInterface.LanguageChanged -= OnLanguageChanged;
        screenFit?.Dispose();
        windowSystem.RemoveAllWindows();
        changelogWindow.Dispose();
        foreach (var name in registeredCommands)
        {
            commandManager.RemoveHandler(name);
        }

        PreviewImageService.Dispose();
        PreviewTextureCache.Dispose();
        folderMigration.Dispose();
        Emotes.Dispose();
        Weapons.Dispose();
        Honorific.Dispose();
        CustomizePlus.Dispose();
        Backups.Dispose();
        OutfitAutomation.Dispose();
        Profiles.Dispose();
        WardrobeCare.Dispose();
        Screenshots.Dispose();
        Camera.Dispose();
        if (configDirty)
        {
            SaveConfigurationNow();
        }

        Wardrobe.ResetModsKeepSession();
        HeadingFont?.Dispose();
        NavFont?.Dispose();
    }
}
