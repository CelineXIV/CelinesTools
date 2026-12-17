using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace C4TWardrobe.Services;

internal sealed record MoodleInfo(Guid Id, uint Icon, string Path, string Title);

internal sealed record MoodlePresetEntry(Guid Id, string Path);

internal sealed class MoodlesService
{
    private readonly IDalamudPluginInterface pi;
    private readonly IObjectTable objectTable;
    private readonly IPluginLog log;
    private readonly HashSet<Guid> applied = new();
    private long availableAt;
    private bool available;
    private long listAt;
    private List<MoodleInfo> moodles = new();
    private List<MoodlePresetEntry> presets = new();

    public MoodlesService(IDalamudPluginInterface pi, IObjectTable objectTable, IPluginLog log)
    {
        this.pi = pi;
        this.objectTable = objectTable;
        this.log = log;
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
                    available = pi.GetIpcSubscriber<int>("Moodles.Version").InvokeFunc() == 4;
                }
                catch (Exception)
                {
                    available = false;
                }
            }

            return available;
        }
    }

    private void Refresh(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now - listAt < 5000)
        {
            return;
        }

        listAt = now;
        if (!Available)
        {
            moodles = new List<MoodleInfo>();
            presets = new List<MoodlePresetEntry>();
            return;
        }

        try
        {
            moodles = pi.GetIpcSubscriber<List<(Guid, uint, string, string)>>("Moodles.GetRegisteredMoodlesV2").InvokeFunc()
                .Select(m => new MoodleInfo(m.Item1, m.Item2, string.IsNullOrEmpty(m.Item3) ? m.Item4 : m.Item3, m.Item4))
                .OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ToList();
            presets = pi.GetIpcSubscriber<List<(Guid, string)>>("Moodles.GetRegisteredProfilesV2").InvokeFunc()
                .Select(p => new MoodlePresetEntry(p.Item1, p.Item2))
                .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Moodles-Liste konnte nicht gelesen werden.");
        }
    }

    public IReadOnlyList<MoodleInfo> Moodles(bool force = false)
    {
        Refresh(force);
        return moodles;
    }

    public IReadOnlyList<MoodlePresetEntry> Presets(bool force = false)
    {
        Refresh(force);
        return presets;
    }

    private List<Guid> PresetStatuses(Guid preset)
    {
        try
        {
            var info = pi.GetIpcSubscriber<Guid, (Guid, List<Guid>, int, string)>("Moodles.GetPresetInfoV2").InvokeFunc(preset);
            return info.Item2 ?? new List<Guid>();
        }
        catch (Exception)
        {
            return new List<Guid>();
        }
    }

    public void Apply(WardrobeProfile? profile, IEnumerable<Guid> generalMoodles, IEnumerable<Guid> generalPresets)
    {
        if (!Available || objectTable.LocalPlayer is not { } me)
        {
            return;
        }

        var wantedMoodles = generalMoodles.Concat(profile?.Moodles ?? new List<Guid>()).Distinct().ToList();
        var wantedPresets = generalPresets.Concat(profile?.MoodlePresets ?? new List<Guid>()).Distinct().ToList();
        var keep = new HashSet<Guid>(wantedMoodles);
        foreach (var preset in wantedPresets)
        {
            keep.UnionWith(PresetStatuses(preset));
        }

        try
        {
            var remove = applied.Where(id => !keep.Contains(id)).ToList();
            if (remove.Count > 0)
            {
                pi.GetIpcSubscriber<List<Guid>, nint, object>("Moodles.RemoveMoodlesByPtrV2").InvokeAction(remove, me.Address);
            }

            applied.Clear();
            foreach (var preset in wantedPresets)
            {
                pi.GetIpcSubscriber<Guid, nint, object>("Moodles.ApplyPresetByPtrV2").InvokeAction(preset, me.Address);
            }

            foreach (var moodle in wantedMoodles)
            {
                pi.GetIpcSubscriber<Guid, nint, object>("Moodles.AddOrUpdateMoodleByPtrV2").InvokeAction(moodle, me.Address);
            }

            applied.UnionWith(keep);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[C4T Wardrobe] Moodles konnten nicht gesetzt werden.");
        }
    }
}
