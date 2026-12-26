using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Configuration;

namespace C4TWardrobe;

[Serializable]
public class WardrobeMod
{
    public string Directory { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int Priority { get; set; }

    public Dictionary<string, List<string>> Settings { get; set; } = new();
}

[Serializable]
public class EmoteCommand
{
    public string Command { get; set; } = string.Empty;

    public string Directory { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string EmoteKey { get; set; } = string.Empty;

    public string? Group { get; set; }

    public string? Option { get; set; }

    public WardrobeMod Settings { get; set; } = new();
}

[Serializable]
public class WardrobePiece
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public byte Slot { get; set; } = 4;

    public ulong ItemId { get; set; }

    public byte Stain1 { get; set; }

    public byte Stain2 { get; set; }

    [Newtonsoft.Json.JsonIgnore]
    public static Guid? ActiveBody;

    [Newtonsoft.Json.JsonProperty("Mods")]
    public List<WardrobeMod> BaseMods { get; set; } = new();

    public Dictionary<Guid, List<WardrobeMod>> BodyVariants { get; set; } = new();

    public List<Guid> Bodies { get; set; } = new();

    [Newtonsoft.Json.JsonIgnore]
    public List<WardrobeMod> Mods
    {
        get => ActiveBody is { } body && BodyVariants.TryGetValue(body, out var variant) ? variant : BaseMods;
        set => BaseMods = value;
    }

    [Newtonsoft.Json.JsonIgnore]
    public bool HasActiveVariant => ActiveBody is { } body && BodyVariants.ContainsKey(body);

    public bool IgnoreConflicts { get; set; }

    public List<string> Tags { get; set; } = new();
}

[Serializable]
public class LookPart
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public int Category { get; set; }

    public int Race { get; set; }

    public int Clan { get; set; }

    public int Gender { get; set; } = -1;

    public Dictionary<string, int> Customize { get; set; } = new();

    public Dictionary<string, Dictionary<string, float>> Parameters { get; set; } = new();

    public List<WardrobeMod> Mods { get; set; } = new();
}

[Serializable]
public class RuleWeapon
{
    public uint Category { get; set; }

    public ulong ItemId { get; set; }

    public byte Stain1 { get; set; }

    public byte Stain2 { get; set; }

    public ulong OffItemId { get; set; }

    public byte OffStain1 { get; set; }

    public byte OffStain2 { get; set; }

    public List<WardrobeMod> Mods { get; set; } = new();
}

[Serializable]
public class WardrobeCollection
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public List<Guid> Pieces { get; set; } = new();
}

[Serializable]
public class TrashedPiece
{
    public WardrobePiece Piece { get; set; } = new();

    public DateTime DeletedAt { get; set; } = DateTime.Now;

    public List<Guid> Collections { get; set; } = new();
}

[Serializable]
public class TrashedDesign
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string FullPath { get; set; } = string.Empty;

    public string Json { get; set; } = string.Empty;

    public DateTime DeletedAt { get; set; } = DateTime.Now;

    public List<string> Tags { get; set; } = new();

    public bool Favorite { get; set; }
}

[Serializable]
public class SessionMod
{
    public byte Slot { get; set; }

    public string Directory { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public int Priority { get; set; }

    public Dictionary<string, List<string>> Settings { get; set; } = new();
}

[Serializable]
public class BodyPreset
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public List<WardrobeMod> Mods { get; set; } = new();
}

[Serializable]
public class WardrobeCharacter
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public List<HonorificTitle> Titles { get; set; } = new();

    public int TitleSeconds { get; set; } = 30;

    public bool TitleRandom { get; set; }

    public bool TitleRotate { get; set; } = true;

    public int TitleActive { get; set; }
}

[Serializable]
public class TitleSet : WardrobeCharacter
{
    public bool Enabled { get; set; } = true;

    public Guid? Profile { get; set; }
}

[Serializable]
public class MoodleSet
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public Guid? Profile { get; set; }

    public List<Guid> Moodles { get; set; } = new();

    public List<Guid> Presets { get; set; } = new();
}

[Serializable]
public class HonorificTitle
{
    public string Title { get; set; } = string.Empty;

    public bool IsPrefix { get; set; }

    public Vector3? Color { get; set; }

    public Vector3? Glow { get; set; }

    public Vector3? Color3 { get; set; }

    public int? GradientColourSet { get; set; }

    public int? GradientAnimationStyle { get; set; }
}

[Serializable]
public class WardrobeProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public Guid? BaseLook { get; set; }

    public Guid? Body { get; set; }

    public Guid? LastOutfit { get; set; }

    public bool WearLastOutfit { get; set; } = true;

    public Dictionary<int, Guid> Parts { get; set; } = new();

    public Guid? Character { get; set; }

    public Guid? CustomizeProfile { get; set; }

    public List<Guid> Moodles { get; set; } = new();

    public List<Guid> MoodlePresets { get; set; } = new();

    public List<HonorificTitle> Titles { get; set; } = new();

    public int TitleSeconds { get; set; } = 30;

    public bool TitleRandom { get; set; }

    public bool TitleRotate { get; set; } = true;

    public int TitleActive { get; set; }
}

[Serializable]
public class SavedHouse
{
    public ulong Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

[Serializable]
public class OutfitRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public int Priority { get; set; }

    public bool Always { get; set; }

    public string CharacterName { get; set; } = string.Empty;

    public uint CharacterWorld { get; set; }

    [Newtonsoft.Json.JsonIgnore]
    public bool OnLoginField = true;

    [Newtonsoft.Json.JsonIgnore]
    public bool OnJobChangeField;

    [Newtonsoft.Json.JsonIgnore]
    public bool OnZoneChangeField;

    public bool OnLogin { get => OnLoginField; set => OnLoginField = value; }

    public bool OnJobChange { get => OnJobChangeField; set => OnJobChangeField = value; }

    public bool OnZoneChange { get => OnZoneChangeField; set => OnZoneChangeField = value; }

    public List<uint> Jobs { get; set; } = new();

    public List<Guid> Designs { get; set; } = new();

    public Guid? Appearance { get; set; }

    [Newtonsoft.Json.JsonIgnore]
    public bool OnGposeField;

    public bool OnGpose { get => OnGposeField; set => OnGposeField = value; }

    public bool UseTime { get; set; }

    public int FromHour { get; set; } = 18;

    public int ToHour { get; set; } = 6;

    public List<uint> Weathers { get; set; } = new();

    public bool InBed { get; set; }

    public List<int> ZoneKinds { get; set; } = new();

    public int HouseScope { get; set; }

    public List<SavedHouse> Houses { get; set; } = new();

    public Dictionary<uint, RuleWeapon> Weapons { get; set; } = new();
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

    public bool ImportedFromKit { get; set; }

    public bool GlamourerFolderMigrated { get; set; }

    public List<WardrobeCharacter> Characters { get; set; } = new();

    public bool CharacterSidebar { get; set; } = true;

    public bool TitlesOnCharacters { get; set; }

    public WardrobeCharacter GeneralTitles { get; set; } = new();

    public List<Guid> GeneralMoodles { get; set; } = new();

    public List<Guid> GeneralMoodlePresets { get; set; } = new();

    public List<TitleSet> TitleSets { get; set; } = new();

    public List<MoodleSet> MoodleSets { get; set; } = new();

    public bool PluginSetsMigrated { get; set; }

    public bool BackupsEnabled { get; set; } = true;

    public bool GlamourerPreviewGridView { get; set; }

    public List<Guid> GlamourerFavorites { get; set; } = new();

    public Dictionary<string, int> EmoteKindOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, WardrobeMod> EmoteChoices { get; set; } = new();

    public List<EmoteCommand> EmoteCommands { get; set; } = new();

    public bool EmotePoseOverlay { get; set; } = true;

    public List<string> EmoteFavorites { get; set; } = new();

    public List<string> EmoteCustomCategories { get; set; } = new();

    public Dictionary<string, string> EmoteCustomAssign { get; set; } = new();

    public List<Guid> GlamourerRecent { get; set; } = new();

    public float GlamourerCardSize { get; set; } = 150f;

    public bool GlamourerCropImages { get; set; } = true;

    public bool GlamourerShowDetails { get; set; } = true;

    public int WardrobePieceSort { get; set; }

    public bool OutfitLivePreview { get; set; } = true;

    public int GlamourerSort { get; set; }

    public bool GlamourerApplyToTarget { get; set; }

    public int GlamourerTab { get; set; }

    public bool GlamourerShowSidebar { get; set; } = true;

    public int CameraYawSign { get; set; }

    public int CameraPitchSign { get; set; }

    public Dictionary<string, Guid> DefaultBaseLooks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<WardrobePiece> WardrobePieces { get; set; } = new();

    public Dictionary<Guid, List<string>> OutfitTags { get; set; } = new();

    public List<WardrobeCollection> WardrobeCollections { get; set; } = new();

    public List<LookPart> LookParts { get; set; } = new();

    public Dictionary<Guid, Dictionary<int, Guid>> LookCompositions { get; set; } = new();

    public List<TrashedPiece> WardrobeTrash { get; set; } = new();

    public List<TrashedDesign> DesignTrash { get; set; } = new();

    public bool WardrobeScanEnabled { get; set; } = true;

    public List<string> WardrobeScanIgnored { get; set; } = new();

    public bool GlamourerModsHint { get; set; } = true;

    public bool OutfitDisableCompeting { get; set; } = true;

    public bool ShareModsWithPlugins { get; set; } = true;

    public bool AllowPartialUndress { get; set; }

    public bool AutomationAllDesigns { get; set; }

    public bool OutfitCameraFocus { get; set; }

    public bool OutfitAutomationEnabled { get; set; }

    public List<OutfitRule> OutfitRules { get; set; } = new();

    public bool RulePrioritiesSet { get; set; }

    public bool ManualOverride { get; set; } = true;

    public List<BodyPreset> BodyPresets { get; set; } = new();

    public bool CharactersMigrated { get; set; }

    public bool LookPartsRebuilt { get; set; }

    public bool LookPartsRebuiltHair { get; set; }

    public bool HousingSplit { get; set; }

    [Newtonsoft.Json.JsonIgnore]
    public List<LookPart> BodyParts => LookParts.Where(p => p.Category == C4TWardrobe.Services.LookParts.BodyCategory).ToList();

    public List<WardrobeProfile> Profiles { get; set; } = new();

    public Guid? ActiveProfile { get; set; }

    public bool ProfileRestoreOnLogin { get; set; } = true;

    public bool ProfileFilterPieces { get; set; } = true;

    public List<SessionMod> WardrobeSession { get; set; } = new();

    public string WardrobeSessionOwner { get; set; } = string.Empty;

    public bool WardrobeRestoreSession { get; set; } = true;

    public bool ScreenshotHideHud { get; set; } = true;

    public bool SeatPromptEnabled { get; set; } = true;

    public int SeatPromptKey { get; set; } = 0x46;

    public int SeatPromptModifier { get; set; }

    public bool SeatPromptSwallowKey { get; set; } = true;

    public bool SeatPromptHideBehindWalls { get; set; } = true;

    public bool SeatPromptShowNearby { get; set; }

    public float SeatPromptScale { get; set; } = 1f;

    public bool SeatPromptDoors { get; set; } = true;

    public bool SeatPromptAutoConfirm { get; set; }

    public string SeatChairAction { get; set; } = "emote:50";

    public bool SeatPromptNpcs { get; set; }

    public bool SeatPromptMarket { get; set; }

    public bool SeatMenuKeys { get; set; } = true;

    public bool SeatPromptBell { get; set; }

    public bool SeatPromptShard { get; set; }

    public bool SeatPromptPlacard { get; set; }

    public string SeatBedAction { get; set; } = "emote:88";

    public bool PhotoRestoreOutfit { get; set; } = true;

    public bool OutfitEmptyAsNothing { get; set; } = true;

    public bool GlamourerShowAllDesigns { get; set; }

    public int CameraFrameSide { get; set; }

    public bool EditorFadeAway { get; set; } = true;

    public bool EditorCompact { get; set; }

    public bool EditorMouseControl { get; set; } = true;
}
