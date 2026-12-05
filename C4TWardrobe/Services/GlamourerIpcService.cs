using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;

namespace C4TWardrobe.Services;

public sealed class GlamourerIpcService
{
    private readonly IDalamudPluginInterface pluginInterface;

    public GlamourerIpcService(IDalamudPluginInterface pluginInterface)
    {
        this.pluginInterface = pluginInterface;
    }

    public Dictionary<Guid, (string DisplayName, string FullPath, uint DisplayColor, bool ShownInQdb)>? GetDesignList()
    {
        try
        {
            return new GetDesignListExtended(pluginInterface).Invoke();
        }
        catch
        {
            return null;
        }
    }

    public GlamourerApiEc Apply(Guid designId, IGameObject? actor, ApplyFlag flags)
    {
        if (actor == null)
        {
            return GlamourerApiEc.ActorNotFound;
        }

        try
        {
            return new ApplyDesign(pluginInterface).Invoke(designId, actor.ObjectIndex, 0, flags);
        }
        catch
        {
            return GlamourerApiEc.UnknownError;
        }
    }

    public void OpenInGlamourer(Guid designId)
    {
        try
        {
            new OpenDesign(pluginInterface).Invoke(designId);
        }
        catch
        {
        }
    }

    public GlamourerOrganization GetOrganization()
    {
        var folderColors = new Dictionary<string, uint>();
        var separatorColors = new Dictionary<string, uint>();
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "XIVLauncher", "pluginConfigs", "Glamourer", "design_filesystem", "organization.json");

            if (!File.Exists(path))
            {
                return new GlamourerOrganization(folderColors, separatorColors);
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("Folders", out var folders))
            {
                foreach (var folder in folders.EnumerateObject())
                {
                    if (folder.Value.TryGetProperty("CollapsedColor", out var colorProp) && colorProp.TryGetUInt32(out var color) && color != 0)
                    {
                        folderColors[folder.Name] = color;
                    }
                }
            }

            if (doc.RootElement.TryGetProperty("Separators", out var separators))
            {
                foreach (var separator in separators.EnumerateObject())
                {
                    var color = separator.Value.TryGetProperty("Color", out var colorProp) && colorProp.TryGetUInt32(out var parsedColor)
                        ? parsedColor
                        : 0u;
                    separatorColors[separator.Name] = color;
                }
            }
        }
        catch
        {
        }

        return new GlamourerOrganization(folderColors, separatorColors);
    }
}

public sealed record GlamourerOrganization(Dictionary<string, uint> FolderColors, Dictionary<string, uint> SeparatorColors);
