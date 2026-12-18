using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;

namespace C4TWardrobe.Services;

internal sealed class ProfileService : IDisposable
{
    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly HashSet<Guid> pendingRebuild = new();
    private long restoreAt;
    private long rebuildAt;

    public ProfileService(Plugin plugin, IFramework framework, IClientState clientState, IObjectTable objectTable)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.clientState = clientState;
        this.objectTable = objectTable;
        Migrate();
        if (!Config.LookPartsRebuilt || !Config.LookPartsRebuiltHair)
        {
            Config.LookPartsRebuilt = true;
            Config.LookPartsRebuiltHair = true;
            foreach (var part in Config.LookParts)
            {
                var category = LookParts.Category(part.Category);
                foreach (var key in part.Customize.Keys.Where(k => !category.Customize.Contains(k)).ToList())
                {
                    part.Customize.Remove(key);
                }

                foreach (var key in part.Parameters.Keys.Where(k => !category.Params.Contains(k)).ToList())
                {
                    part.Parameters.Remove(key);
                }
            }

            plugin.SaveConfiguration();
            foreach (var profile in Config.Profiles.Where(p => p.Parts.Count > 0))
            {
                pendingRebuild.Add(profile.Id);
            }

            if (pendingRebuild.Count > 0)
            {
                rebuildAt = Environment.TickCount64 + 10000;
            }
        }

        SyncActiveBody();
        plugin.Wardrobe.SessionChanged = OnSessionChanged;
        clientState.Login += OnLogin;
        framework.Update += OnUpdate;
        if (clientState.IsLoggedIn)
        {
            restoreAt = Environment.TickCount64 + 2500;
        }
    }

    public Action? DesignsChanged { get; set; }

    private bool restoring;

    private void Migrate()
    {
        if (Config.CharactersMigrated)
        {
            return;
        }

        foreach (var body in Config.BodyPresets)
        {
            if (Config.LookParts.All(p => p.Id != body.Id))
            {
                Config.LookParts.Add(new LookPart { Id = body.Id, Name = body.Name, Category = LookParts.BodyCategory, Mods = body.Mods });
            }
        }

        foreach (var profile in Config.Profiles)
        {
            if (profile.BaseLook is { } look && Config.LookCompositions.TryGetValue(look, out var parts))
            {
                foreach (var (category, part) in parts)
                {
                    profile.Parts[category] = part;
                }
            }

            if (profile.Body is { } bodyId)
            {
                profile.Parts[LookParts.BodyCategory] = bodyId;
                profile.Body = null;
            }
        }

        Config.BodyPresets.Clear();
        Config.CharactersMigrated = true;
        plugin.SaveConfiguration();
    }

    private void OnSessionChanged(List<SessionMod> mods)
    {
        if (restoring || restoreAt != 0)
        {
            return;
        }

        Config.WardrobeSession = mods;
        Config.WardrobeSessionOwner = objectTable.LocalPlayer?.Name.TextValue ?? Config.WardrobeSessionOwner;
        plugin.SaveConfiguration();
    }

    private void RestoreSession()
    {
        var name = objectTable.LocalPlayer?.Name.TextValue;
        if (!Config.WardrobeRestoreSession || Config.WardrobeSession.Count == 0 || name == null || !string.Equals(name, Config.WardrobeSessionOwner, StringComparison.Ordinal) || !plugin.Wardrobe.PenumbraAvailable)
        {
            return;
        }

        var saved = Config.WardrobeSession.ToList();
        restoring = true;
        try
        {
            plugin.Wardrobe.RestoreSession(saved);
        }
        finally
        {
            restoring = false;
        }

        Config.WardrobeSession = saved;
    }

    private Configuration Config => plugin.Configuration;

    public WardrobeProfile? Active => Config.Profiles.Find(p => p.Id == Config.ActiveProfile);

    public LookPart? Part(WardrobeProfile profile, int category) => profile.Parts.TryGetValue(category, out var id) ? Config.LookParts.Find(p => p.Id == id) : null;

    public LookPart? BodyOf(WardrobeProfile? profile) => profile == null ? null : Part(profile, LookParts.BodyCategory);

    public LookPart? ActiveBody => BodyOf(Active);

    public bool MultipleBodies => Config.BodyParts.Count >= 2;

    public string? LastError { get; private set; }

    public void Dispose()
    {
        clientState.Login -= OnLogin;
        framework.Update -= OnUpdate;
    }

    public void SyncActiveBody() => WardrobePiece.ActiveBody = ActiveBody?.Id;

    public LookPart? Body(Guid id) => Config.BodyParts.Find(b => b.Id == id);

    public string BodyNames(WardrobePiece piece) => string.Join(", ", piece.Bodies.Select(Body).Where(b => b != null).Select(b => b!.Name));

    public void AssignDefaultBody(WardrobePiece piece)
    {
        if (MultipleBodies && ActiveBody is { } body && piece.Bodies.Count == 0)
        {
            piece.Bodies.Add(body.Id);
        }
    }

    public bool Fits(WardrobePiece piece) => piece.Bodies.Count == 0 || ActiveBody is not { } body || piece.Bodies.Contains(body.Id);

    private void OnLogin() => restoreAt = Environment.TickCount64 + 2500;

    private void OnUpdate(IFramework fw)
    {
        var now = Environment.TickCount64;
        if (rebuildAt != 0 && now >= rebuildAt)
        {
            rebuildAt = 0;
            var ids = pendingRebuild.ToList();
            pendingRebuild.Clear();
            foreach (var id in ids)
            {
                if (Config.Profiles.Find(p => p.Id == id) is { } profile)
                {
                    Rebuild(profile);
                    if (Active == profile && objectTable.LocalPlayer != null)
                    {
                        ApplyLook(profile);
                    }
                }
            }
        }

        if (restoreAt == 0 || now < restoreAt || objectTable.LocalPlayer == null)
        {
            return;
        }

        restoreAt = 0;
        RestoreSession();
    }

    public void ReapplyPluginExtras()
    {
        plugin.Honorific.Apply(Active);
        ApplyMoodleSets(Active);
    }

    public TitleSet? TitleSetFor(WardrobeProfile? profile)
    {
        var usable = Config.TitleSets.Where(s => s.Enabled && s.Titles.Any(t => !string.IsNullOrWhiteSpace(t.Title))).ToList();
        return (profile != null ? usable.FirstOrDefault(s => s.Profile == profile.Id) : null)
            ?? usable.FirstOrDefault(s => s.Profile == null);
    }

    public List<MoodleSet> MoodleSetsFor(WardrobeProfile? profile) =>
        Config.MoodleSets.Where(s => s.Enabled && (s.Profile == null || (profile != null && s.Profile == profile.Id))).ToList();

    private void ApplyMoodleSets(WardrobeProfile? profile)
    {
        var sets = MoodleSetsFor(profile);
        plugin.Moodles.Apply(null, sets.SelectMany(s => s.Moodles), sets.SelectMany(s => s.Presets));
    }

    public void MigratePluginSets()
    {
        if (Config.PluginSetsMigrated)
        {
            return;
        }

        Config.PluginSetsMigrated = true;
        static TitleSet FromOwner(WardrobeCharacter owner, string name, Guid? profile) => new()
        {
            Name = name,
            Profile = profile,
            Titles = owner.Titles.ToList(),
            TitleSeconds = owner.TitleSeconds,
            TitleRandom = owner.TitleRandom,
            TitleRotate = owner.TitleRotate,
            TitleActive = owner.TitleActive,
        };

        if (Config.GeneralTitles.Titles.Count > 0)
        {
            Config.TitleSets.Add(FromOwner(Config.GeneralTitles, Loc.T("Sets.GeneralName"), null));
        }

        foreach (var profile in Config.Profiles)
        {
            if (plugin.Honorific.OwnerOf(profile) is { Titles.Count: > 0 } owner)
            {
                Config.TitleSets.Add(FromOwner(owner, owner.Name.Length > 0 ? owner.Name : profile.Name, profile.Id));
            }
        }

        if (Config.GeneralMoodles.Count + Config.GeneralMoodlePresets.Count > 0)
        {
            Config.MoodleSets.Add(new MoodleSet { Name = Loc.T("Sets.GeneralName"), Moodles = Config.GeneralMoodles.ToList(), Presets = Config.GeneralMoodlePresets.ToList() });
        }

        foreach (var profile in Config.Profiles.Where(p => p.Moodles.Count + p.MoodlePresets.Count > 0))
        {
            Config.MoodleSets.Add(new MoodleSet { Name = profile.Name, Profile = profile.Id, Moodles = profile.Moodles.ToList(), Presets = profile.MoodlePresets.ToList() });
        }

        plugin.SaveConfiguration();
    }

    public WardrobeCharacter OwnerFor(WardrobeProfile profile)
    {
        if (plugin.Honorific.OwnerOf(profile) is { } owner)
        {
            return owner;
        }

        var created = new WardrobeCharacter { Name = profile.Name };
        Config.Characters.Add(created);
        profile.Character = created.Id;
        plugin.SaveConfiguration();
        return created;
    }

    public void Wear(WardrobeProfile profile)
    {
        Config.ActiveProfile = profile.Id;
        plugin.SaveConfiguration();
        SyncActiveBody();
        LastError = null;
        ApplyBodyOnly();
        ApplyLook(profile);
        plugin.Honorific.Apply(profile);
        LastError ??= plugin.CustomizePlus.Apply(profile);
        ApplyMoodleSets(profile);
        plugin.Weapons?.Request(1200);
        foreach (var (_, id) in plugin.Wardrobe.Worn.ToList())
        {
            if (Config.WardrobePieces.Find(p => p.Id == id) is { } piece)
            {
                plugin.Wardrobe.Wear(piece, Array.Empty<WardrobeConflict>(), false, false);
            }
        }
    }

    public void Forget(WardrobeProfile profile)
    {
        if (Config.ActiveProfile == profile.Id)
        {
            Config.ActiveProfile = null;
            SyncActiveBody();
        }
    }

    public void ApplyBodyOnly()
    {
        var body = ActiveBody;
        var wardrobe = plugin.Wardrobe;
        if (!wardrobe.PenumbraAvailable)
        {
            return;
        }

        if (body == null)
        {
            wardrobe.ClearBody();
            return;
        }

        LastError = wardrobe.ApplyBody(body.Mods, OtherBodyMods(body));
    }

    public List<WardrobeMod> OtherBodyMods(LookPart body) => Config.BodyParts.Where(b => b.Id != body.Id).SelectMany(b => b.Mods)
        .Where(m => body.Mods.All(own => !string.Equals(own.Directory, m.Directory, StringComparison.OrdinalIgnoreCase)))
        .Where(IsBodyMod)
        .GroupBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    private bool IsBodyMod(WardrobeMod mod)
    {
        var wardrobe = plugin.Wardrobe;
        return !wardrobe.PenumbraAvailable || wardrobe.IsBaseMod(mod.Directory, mod.Name) || wardrobe.CustomizationItems(mod.Directory, mod.Name).Count > 0;
    }

    public void ApplyParts(WardrobeProfile profile)
    {
        var wardrobe = plugin.Wardrobe;
        if (!wardrobe.PenumbraAvailable)
        {
            return;
        }

        wardrobe.ClearLookParts(false);
        wardrobe.ClearSlotMods(WardrobeService.LookDesignSlot, false);
        foreach (var (category, _) in profile.Parts)
        {
            if (category == LookParts.BodyCategory || Part(profile, category) is not { Mods.Count: > 0 } part)
            {
                continue;
            }

            wardrobe.ApplySlotMods((byte)(WardrobeService.LookSlotBase + category), part.Mods, plugin.Looks.Rivals(part), false);
        }

        if (BodyOf(profile) is { } body)
        {
            wardrobe.ApplyBody(body.Mods, OtherBodyMods(body));
            return;
        }

        wardrobe.RedrawPlayer();
    }

    private void ApplyLook(WardrobeProfile profile)
    {
        ApplyParts(profile);
        if (objectTable.LocalPlayer == null || profile.BaseLook is not { } look)
        {
            return;
        }

        var result = plugin.GlamourerIpc.Apply(look, objectTable.LocalPlayer, ApplyFlag.Customization);
        if (result != GlamourerApiEc.Success)
        {
            LastError ??= "Glamourer: " + result;
            return;
        }

        plugin.Framework.RunOnTick(() =>
        {
            if (objectTable.LocalPlayer is { } me)
            {
                plugin.GlamourerIpc.Apply(look, me, ApplyFlag.Customization);
            }
        }, TimeSpan.FromMilliseconds(450));
    }

    public void ShowCharacter(WardrobeProfile profile)
    {
        var wardrobe = plugin.Wardrobe;
        if (BodyOf(profile) is { } body && wardrobe.PenumbraAvailable)
        {
            wardrobe.ApplyBody(body.Mods, OtherBodyMods(body));
        }

        ApplyLook(profile);
        plugin.CustomizePlus.Apply(profile);
    }

    public void RestoreActive()
    {
        if (Active is { } profile)
        {
            ApplyBodyOnly();
            ApplyLook(profile);
            plugin.CustomizePlus.Apply(profile);
            return;
        }

        plugin.CustomizePlus.Clear();
        plugin.Wardrobe.ClearBody();
        plugin.Wardrobe.ClearLookParts();
    }

    public void ApplyActiveLook()
    {
        if (Active is { } profile)
        {
            ApplyBodyOnly();
            ApplyLook(profile);
        }
    }

    public void PartChanged(LookPart part)
    {
        foreach (var profile in Config.Profiles.Where(p => p.Parts.ContainsValue(part.Id)))
        {
            pendingRebuild.Add(profile.Id);
        }

        if (part.Category == LookParts.BodyCategory && ActiveBody == part)
        {
            ApplyBodyOnly();
        }

        if (pendingRebuild.Count > 0)
        {
            rebuildAt = Environment.TickCount64 + 1500;
        }
    }

    public JObject? BaseState(WardrobeProfile profile)
    {
        if (profile.BaseLook is { } look)
        {
            try
            {
                var json = JObject.Parse(File.ReadAllText(Path.Combine(plugin.Designs.DesignFolder(), look + ".json")));
                return new JObject
                {
                    ["Customize"] = json["Customize"]?.DeepClone() ?? new JObject(),
                    ["Parameters"] = json["Parameters"]?.DeepClone() ?? new JObject(),
                };
            }
            catch (Exception)
            {
            }
        }

        return plugin.Wardrobe.CurrentState() is { } state
            ? new JObject
            {
                ["Customize"] = state["Customize"]?.DeepClone() ?? new JObject(),
                ["Parameters"] = state["Parameters"]?.DeepClone() ?? new JObject(),
            }
            : null;
    }

    public (WardrobeProfile? Profile, string? Error) CopyCurrent(string name)
    {
        if (plugin.Wardrobe.CurrentState() is not { } state)
        {
            return (null, Loc.T("Pieces.NeedGlamourer"));
        }

        var profile = new WardrobeProfile { Name = name };
        foreach (var area in plugin.Looks.DetectCurrent())
        {
            if (area.Saved == null && area.Mods.Count == 0)
            {
                continue;
            }

            if (plugin.Looks.SaveDetected(area) is { } part)
            {
                profile.Parts[area.Category] = part.Id;
            }
        }

        var baseState = new JObject
        {
            ["Customize"] = state["Customize"]?.DeepClone() ?? new JObject(),
            ["Parameters"] = state["Parameters"]?.DeepClone() ?? new JObject(),
        };
        if (Rebuild(profile, baseState) is { } error)
        {
            return (null, error);
        }

        Config.Profiles.Add(profile);
        Config.ActiveProfile = profile.Id;
        SyncActiveBody();
        plugin.SaveConfiguration();
        DesignsChanged?.Invoke();
        return (profile, null);
    }

    public (WardrobeProfile? Profile, string? Error) Duplicate(WardrobeProfile source, string name)
    {
        var copy = new WardrobeProfile { Name = name, Parts = new Dictionary<int, Guid>(source.Parts) };
        if (Rebuild(copy, BaseState(source)) is { } error)
        {
            return (null, error);
        }

        if (source.BaseLook is { } from && copy.BaseLook is { } to)
        {
            plugin.WardrobeCare.CopyPreviews(from, to);
        }

        Config.Profiles.Insert(Config.Profiles.IndexOf(source) + 1, copy);
        plugin.SaveConfiguration();
        DesignsChanged?.Invoke();
        return (copy, null);
    }

    public JObject Merge(JObject baseState, IReadOnlyDictionary<int, Guid> parts)
    {
        var merged = (JObject)baseState.DeepClone();
        foreach (var (_, id) in parts.OrderBy(p => p.Key))
        {
            if (Config.LookParts.Find(p => p.Id == id) is { } part)
            {
                plugin.Looks.FixModelNumber(part);
                LookParts.Overlay(merged, part);
            }
        }

        return merged;
    }

    public string? Rebuild(WardrobeProfile profile, JObject? baseState = null)
    {
        baseState ??= BaseState(profile);
        if (baseState == null)
        {
            return Loc.T("Pieces.NeedGlamourer");
        }

        var parts = profile.Parts.Select(p => Config.LookParts.Find(l => l.Id == p.Value)).Where(p => p != null).Select(p => p!).ToList();
        var mods = parts.SelectMany(p => p.Mods).GroupBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        var disable = new List<WardrobeMod>();
        if (plugin.Wardrobe.PenumbraAvailable)
        {
            var own = new HashSet<string>(mods.Select(m => m.Directory), StringComparer.OrdinalIgnoreCase);
            foreach (var part in parts)
            {
                disable.AddRange(plugin.Looks.Rivals(part).Where(r => !own.Contains(r.Directory) && disable.All(d => !string.Equals(d.Directory, r.Directory, StringComparison.OrdinalIgnoreCase))));
            }
        }

        if (BodyOf(profile) is { } body)
        {
            disable.AddRange(OtherBodyMods(body));
        }

        var (created, error) = plugin.Designs.CreateBase(profile.Name, Merge(baseState, profile.Parts), mods, disable, true);
        if (created is not { } id)
        {
            return error ?? Loc.T("Look.SaveFailed");
        }

        if (profile.BaseLook is { } old)
        {
            plugin.Designs.Delete(old);
            plugin.WardrobeCare.MovePreviews(old, id);
            plugin.RemapDesign(old, id);
        }

        profile.BaseLook = id;
        plugin.SaveConfiguration();
        DesignsChanged?.Invoke();
        return null;
    }
}
