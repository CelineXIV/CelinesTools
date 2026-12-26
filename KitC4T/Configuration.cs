using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Configuration;
using Dalamud.Interface;

namespace KitC4T;

[Serializable]
public class MacroCommandEntry
{
    public string Text { get; set; } = string.Empty;
}

[Serializable]
public class MacroSequence
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "Neues Makro";

    public List<MacroCommandEntry> Commands { get; set; } = new();

    public bool RunOnLogin { get; set; }

    public bool ShowInQuickBar { get; set; }

    public int? DelayOverrideMs { get; set; }
}

[Serializable]
public class GroupPoseCountdownTrigger
{
    public string Codeword { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;

    public int DelayMs { get; set; }

    public bool Enabled { get; set; } = true;

    public bool WholeWord { get; set; }
}

[Serializable]
public class HousingFilterPreset
{
    public string Name { get; set; } = string.Empty;

    public List<string> Districts { get; set; } = new();

    public List<KitC4T.Services.HousingTracker.HouseSize> Sizes { get; set; } = new();

    public bool Fc { get; set; }

    public bool Private { get; set; }

    public int Cycle { get; set; }

    public int Sort { get; set; }

    public HousingFilterPreset Copy(string? name = null) => new()
    {
        Name = name ?? Name,
        Districts = new List<string>(Districts),
        Sizes = new List<KitC4T.Services.HousingTracker.HouseSize>(Sizes),
        Fc = Fc,
        Private = Private,
        Cycle = Cycle,
        Sort = Sort,
    };

    public string Signature() => string.Join(",", Districts) + "|" + string.Join(",", Sizes) + "|" + Fc + Private + Cycle + "|" + Sort;
}

[Serializable]
public class HousingLotteryEntry
{
    public string World { get; set; } = string.Empty;

    public string District { get; set; } = string.Empty;

    public int Ward { get; set; }

    public int Plot { get; set; }

    public long Price { get; set; }

    public DateTime EnteredAt { get; set; } = DateTime.Now;

    public DateTimeOffset? EntryPhaseEnd { get; set; }

    public bool AutoDetected { get; set; }

    public bool NotifiedResults { get; set; }

    public bool NotifiedDeadline { get; set; }

    public bool Matches(string world, string district, int ward, int plot) =>
        string.Equals(World, world, StringComparison.OrdinalIgnoreCase)
        && string.Equals(District, district, StringComparison.OrdinalIgnoreCase)
        && Ward == ward && Plot == plot;
}

[Serializable]
public class HousingFavorite
{
    public string World { get; set; } = string.Empty;

    public string District { get; set; } = string.Empty;

    public int Ward { get; set; }

    public int Plot { get; set; }

    public long Price { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.Now;

    public bool Matches(string world, string district, int ward, int plot) =>
        string.Equals(World, world, StringComparison.OrdinalIgnoreCase)
        && string.Equals(District, district, StringComparison.OrdinalIgnoreCase)
        && Ward == ward && Plot == plot;
}

[Serializable]
public class CameraPreset
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "Preset";

    public float MinZoom { get; set; } = 1.5f;

    public float MaxZoom { get; set; } = 20f;

    public float MinFoV { get; set; } = 0.69f;

    public float MaxFoV { get; set; } = 0.78f;

    public float MinAngle { get; set; } = -1.4835f;

    public float MaxAngle { get; set; } = 0.7854f;
}

[Serializable]
public class CameraShot
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "Shot";

    public uint Territory { get; set; }

    public float X { get; set; }

    public float Y { get; set; }

    public float Z { get; set; }

    public float Yaw { get; set; }

    public float Pitch { get; set; }
}

[Serializable]
public class CameraKeySet
{
    public int Forward { get; set; } = 87;

    public int Back { get; set; } = 83;

    public int Left { get; set; } = 65;

    public int Right { get; set; } = 68;

    public int Up { get; set; } = 32;

    public int Down { get; set; } = 17;

    public int Fast { get; set; } = 16;

    public int Slow { get; set; } = 18;

    public int Exit { get; set; } = 27;
}

public enum QuickBarButtonAction
{
    Command,

    PluginMain,

    PluginConfig,

    Macro,
}

[Serializable]
public class QuickBarCustomButton
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Label { get; set; } = string.Empty;

    public FontAwesomeIcon Icon { get; set; } = FontAwesomeIcon.Star;

    public Vector4? IconColor { get; set; }

    public bool ShowLabel { get; set; }

    public bool Enabled { get; set; } = true;

    public QuickBarButtonAction Action { get; set; }

    public string Command { get; set; } = string.Empty;

    public string PluginInternalName { get; set; } = string.Empty;

    public Guid? MacroId { get; set; }
}

[Serializable]
public class QuickBarShortcutStyle
{
    public FontAwesomeIcon? Icon { get; set; }

    public Vector4? IconColor { get; set; }

    public string Label { get; set; } = string.Empty;

    public bool ShowLabel { get; set; }

    public bool IsDefault => Icon == null && IconColor == null && Label.Trim().Length == 0 && !ShowLabel;
}

public enum QuickBarMode
{
    Dropdown,

    Buttons,
}

public enum MarketScope
{
    World,

    DataCenter,

    Region,
}

public enum KitDesign
{
    Standard,

    C4T,

    C4TPurple,

    C4TCustom,
}

public class Configuration : IPluginConfiguration
{
    public string LastSeenChangelog { get; set; } = string.Empty;

    public KitDesign Design { get; set; } = KitDesign.C4TPurple;

    public bool ShowWatermark { get; set; } = true;

    public Vector4 C4tCustomBg { get; set; } = new(0x10 / 255f, 0x09 / 255f, 0x1B / 255f, 1f);

    public Vector4 C4tCustomLogBg { get; set; } = new(0x08 / 255f, 0x04 / 255f, 0x0E / 255f, 1f);

    public Vector4 C4tCustomAccent { get; set; } = new(0xB0 / 255f, 0x26 / 255f, 1f, 1f);

    public Vector4 C4tCustomGlow { get; set; } = new(0xD6 / 255f, 0x5C / 255f, 1f, 1f);

    public Vector4 C4tCustomSecond { get; set; } = new(1f, 0x3E / 255f, 0xC8 / 255f, 1f);

    public Vector4 C4tCustomText { get; set; } = new(0xF1 / 255f, 0xE8 / 255f, 1f, 1f);

    public Vector4 C4tCustomMuted { get; set; } = new(0xA0 / 255f, 0x8C / 255f, 0xBF / 255f, 1f);

    public Vector4 C4tCustomInput { get; set; } = new(0x06 / 255f, 0x03 / 255f, 0x0B / 255f, 1f);

    public bool C4tCustomBlueLogo { get; set; }

    public bool C4tCustomCorners { get; set; } = true;

    public int Version { get; set; } = 1;

    public List<MacroSequence> Macros { get; set; } = new();

    public int DelayMs { get; set; } = 600;

    public float ToolkitNavWidth { get; set; } = 180f;

    public bool MuteOrchestrion { get; set; }

    public bool ShowPreviewInPenumbra { get; set; }

    public bool QuickBarEnabled { get; set; }

    public string? QuickBarSelectedMacroName { get; set; }

    public Guid? QuickBarSelectedMacroId { get; set; }

    public QuickBarMode QuickBarMode { get; set; } = QuickBarMode.Dropdown;

    public bool QuickBarVertical { get; set; }

    public float QuickBarScale { get; set; } = 1.2f;

    public float QuickBarOpacity { get; set; } = 0.56f;

    public bool QuickBarLocked { get; set; }

    public List<string> QuickBarShortcuts { get; set; } = new();

    public List<QuickBarCustomButton> QuickBarCustomButtons { get; set; } = new();

    public Dictionary<string, QuickBarShortcutStyle> QuickBarShortcutStyles { get; set; } = new();

    public List<string> QuickBarButtonOrder { get; set; } = new();

    public float QuickBarButtonSpacing { get; set; } = 6f;

    public int QuickBarRows { get; set; } = 1;

    public int OrchestrionDelayMs { get; set; } = 3000;

    public HashSet<string> OrchestrionHearCategories { get; set; } = new();

    public Dictionary<uint, bool> OrchestrionZoneOverrides { get; set; } = new();

    public int OrchestrionCombatMode { get; set; }

    public int OrchestrionCutsceneMode { get; set; }

    public int OrchestrionPerformMode { get; set; }

    public HousingFilterPreset HousingFilter { get; set; } = new();

    public List<HousingFilterPreset> HousingFilterPresets { get; set; } = new();

    public bool HousingListView { get; set; }

    public List<HousingLotteryEntry> HousingEntries { get; set; } = new();

    public List<HousingFavorite> HousingFavorites { get; set; } = new();

    public bool HousingDetectEntries { get; set; } = true;

    public bool HousingEntryReminders { get; set; } = true;

    public MarketScope ShoppingListScope { get; set; } = MarketScope.Region;

    public int ShoppingPlanTravelMode { get; set; } = 2;

    public int GroupPoseCooldownMs { get; set; } = 3000;

    public bool SlidecastLocked { get; set; }

    public bool SlidecastShowActionName { get; set; } = true;

    public bool SlidecastShowTime { get; set; } = true;

    public Vector4 SlidecastFillColor { get; set; } = new(0.85f, 0.65f, 0.15f, 1f);

    public Vector4 SlidecastZoneColor { get; set; } = new(1f, 0.2f, 0.2f, 0.5f);

    public Vector4 SlidecastBackgroundColor { get; set; } = new(0.08f, 0.08f, 0.08f, 0.85f);

    public float SlidecastCursorRadius { get; set; } = 18f;

    public float SlidecastCursorThickness { get; set; } = 3f;

    public bool FpsPingColorCodePing { get; set; }

    public int FpsPingGoodPingMs { get; set; } = 80;

    public int FpsPingBadPingMs { get; set; } = 180;

    public bool FpsPingVertical { get; set; }

    public List<CameraPreset> CameraPresets { get; set; } = new();

    public Guid? CameraPresetId { get; set; }

    public bool CameraNoClip { get; set; }

    public int CameraYawSign { get; set; }

    public int CameraPitchSign { get; set; }

    public float FreecamSpeed { get; set; } = 10f;

    public List<CameraShot> CameraShots { get; set; } = new();

    public float CameraFlightSeconds { get; set; } = 6f;

    public bool CameraFlightLoop { get; set; }

    public CameraKeySet CameraKeys { get; set; } = new();

    public bool CameraImportOffered { get; set; }

    public bool CameraEnabled { get; set; }

    public bool CameraKeysUpdated { get; set; }

    public bool LegacyTurnEnabled { get; set; }

    public bool CombatLegacyEnabled { get; set; }

    public int ControlPageTab { get; set; }

    public bool SeatPromptEnabled { get; set; }

    public int SeatPromptKey { get; set; } = 0x46;

    public int SeatPromptModifier { get; set; }

    public bool SeatPromptSwallowKey { get; set; } = true;

    public bool SeatPromptHideBehindWalls { get; set; } = true;

    public bool SeatPromptShowNearby { get; set; }

    public float SeatPromptScale { get; set; } = 1f;

    public bool SeatPromptDoors { get; set; } = true;

    public bool SeatPromptSeats { get; set; } = true;

    public bool SeatPromptAutoConfirm { get; set; }

    public bool SeatMenuKeys { get; set; } = true;

    public bool SeatPromptNpcs { get; set; } = true;

    public bool SeatPromptMarket { get; set; } = true;

    public bool SeatPromptBell { get; set; } = true;

    public bool SeatPromptShard { get; set; } = true;

    public bool SeatPromptPlacard { get; set; } = true;

    public bool SeatPromptPlayers { get; set; } = true;

    public bool SeatPromptFurniture { get; set; } = true;

    public bool SeatPromptTreasure { get; set; } = true;

    public bool SeatPromptGather { get; set; } = true;

    public bool SeatPromptExits { get; set; } = true;

    public bool SeatPromptObjects { get; set; } = true;

    public bool SeatPromptQuestObjects { get; set; } = true;

    public bool PlayerMenuPetMinion { get; set; }

    public bool PlayerMenuSlappy { get; set; }

    public bool PlayerMenuC4TChat { get; set; }

    public bool PlayerMenuPluginTags { get; set; } = true;

    public bool SeatSettingsImported { get; set; }

    public bool TargetRadarEnabled { get; set; }

    public bool TargetRadarOverlayVisible { get; set; } = true;

    public bool TargetRadarIncludeSoftTarget { get; set; } = true;

    public bool TargetRadarClickThrough { get; set; }

    public bool TargetRadarBypassCtrl { get; set; }

    public bool TargetRadarBypassShift { get; set; }

    public bool TargetRadarBypassAlt { get; set; } = true;

    public bool TargetRadarLockPosition { get; set; }

    public int TargetRadarTargetClick { get; set; } = 0;

    public int TargetRadarRemoveClick { get; set; } = 2;

    public int TargetRadarPlateClick { get; set; } = 3;

    public int TargetRadarInspectClick { get; set; } = 3;

    public int TargetRadarContextClick { get; set; } = 1;

    public bool TargetRadarChatAlert { get; set; }

    public int TargetRadarSoundId { get; set; } = 16;

    public bool TargetRadarAlertOutsideDuty { get; set; } = true;

    public bool TargetRadarAlertPvEAlly { get; set; } = true;

    public bool TargetRadarAlertPvPAlly { get; set; }

    public bool TargetRadarAlertPvPEnemy { get; set; } = true;

    public bool TargetRadarOnlyNearby { get; set; }

    public bool TargetRadarShowTheirTarget { get; set; } = true;

    public int TargetRadarMaxPlayers { get; set; } = 10;

    public int TargetRadarUpdateMs { get; set; } = 250;

    public int TargetRadarDisplaySeconds { get; set; }

    public float TargetRadarWidth { get; set; } = 180f;

    public float TargetRadarHeight { get; set; } = 180f;

    public float TargetRadarBackgroundOpacity { get; set; } = 0.5f;

    public float TargetRadarFontSize { get; set; } = 16f;

    public float TargetRadarFontScale { get; set; } = 1f;

    public bool TargetRadarFontOutline { get; set; } = true;

    public float TargetRadarMarkerSize { get; set; } = 3f;

    public bool TargetRadarMarkerOnHoverOnly { get; set; } = true;

    public Vector4 TargetRadarMarkerColour { get; set; } = new(1f, 0f, 0f, 0.8f);

    public Vector4 TargetRadarTargetColour { get; set; } = new(1f, 1f, 1f, 1f);

    public Vector4 TargetRadarOutlineColour { get; set; } = new(0.486f, 0.157f, 0.604f, 1f);

    public Vector4 TargetRadarNoTargetColour { get; set; } = new(0.706f, 0.706f, 0.706f, 1f);

    public Vector4 TargetRadarNoTargetOutlineColour { get; set; } = new(0f, 0f, 0f, 1f);

    public Vector4 TargetRadarTheirTargetColour { get; set; } = new(0.608f, 0.608f, 0.608f, 1f);

    public Vector4 TargetRadarTheirTargetOutlineColour { get; set; } = new(0f, 0f, 0f, 1f);

    public string TargetRadarCurrentFormat { get; set; } = "[%h%:%m%]%dir% %fn% %sn%";

    public string TargetRadarPreviousFormat { get; set; } = "[%h%:%m%]%dir% %fn% %sn%";

    public string TargetRadarTheirTargetFormat { get; set; } = "%d% %fn% %sn%";

    public float TargetRadarTheirTargetIndent { get; set; } = 30f;

    public int TargetRadarDirStyle { get; set; }

    public string TargetRadarDirLeft { get; set; } = string.Empty;

    public string TargetRadarDirRight { get; set; } = string.Empty;

    public string TargetRadarDirBoth { get; set; } = string.Empty;

    public List<string> TargetRadarHidden { get; set; } = new();

    public bool TargetRadarImportOffered { get; set; }

    public bool SlidecastEnabled { get; set; }

    public bool SlidecastShowCastBar { get; set; } = true;

    public bool SlidecastShowCursorCircle { get; set; }

    public float SlidecastThresholdMs { get; set; } = 500f;

    public bool AutoAcceptTradeEnabled { get; set; }

    public List<string> AutoAcceptTradeWhitelist { get; set; } = new();

    public bool GroupPoseCountdownEnabled { get; set; }

    public List<GroupPoseCountdownTrigger> GroupPoseCountdownTriggers { get; set; } = new();

    public bool FpsPingEnabled { get; set; }

    public bool NowPlayingEnabled { get; set; }

    public bool NowPlayingControls { get; set; } = true;

    public bool NowPlayingShowCover { get; set; } = true;

    public bool NowPlayingHideIdle { get; set; } = true;

    public bool NowPlayingLocked { get; set; }

    public float NowPlayingScale { get; set; } = 1f;

    public float NowPlayingOpacity { get; set; } = 0.9f;

    public string NowPlayingSource { get; set; } = string.Empty;

    public bool NowPlayingShowVolume { get; set; } = true;

    public bool NowPlayingShowShuffleRepeat { get; set; } = true;

    public bool NowPlayingHideWhenPaused { get; set; } = true;

    public int NowPlayingHideDelay { get; set; } = 10;

    public bool NowPlayingMini { get; set; }

    public bool BgmDuckEnabled { get; set; }

    public int BgmDuckPercent { get; set; } = 25;

    public int BgmDuckOriginal { get; set; } = -1;

    public bool FpsPingShowFps { get; set; } = true;

    public bool FpsPingShowPing { get; set; } = true;

    public bool FpsPingPositionLocked { get; set; }

    public float FpsPingScale { get; set; } = 1f;

    public float FpsPingBackgroundOpacity { get; set; } = 0.85f;

    public bool FpsPingColorCodeFps { get; set; }

    public float FpsPingGreenThreshold { get; set; } = 60f;

    public float FpsPingRedThreshold { get; set; } = 30f;
}
