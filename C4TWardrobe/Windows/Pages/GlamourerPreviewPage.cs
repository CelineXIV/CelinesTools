using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows.Pages;

internal sealed class GlamourerPreviewPage
{
    private readonly Plugin plugin;

    public GlamourerPreviewPage(Plugin plugin)
    {
        this.plugin = plugin;
    }

    private string? backupStatus;
    private BackupEntry? restoreTarget;
    private bool openRestore;

    private void DrawBackups()
    {
        var backups = plugin.Backups;
        UiKit.Section(Loc.T("Backup.Header"));
        var enabled = plugin.Configuration.BackupsEnabled;
        if (UiKit.Toggle(Loc.T("Backup.Auto") + "##backupAuto", ref enabled))
        {
            plugin.Configuration.BackupsEnabled = enabled;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("Backup.Hint"));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, Loc.T("Backup.Now")))
        {
            backupStatus = backups.Create(Loc.T("Backup.ReasonManual")) ?? Loc.T("Backup.Created");
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FolderOpen, Loc.T("Backup.OpenFolder")))
        {
            try
            {
                System.IO.Directory.CreateDirectory(backups.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = backups.Folder, UseShellExecute = true });
            }
            catch (System.Exception ex)
            {
                backupStatus = ex.Message;
            }
        }

        if (backupStatus != null)
        {
            ImGui.TextColored(UiKit.Accent, backupStatus);
        }

        var list = backups.List();
        if (list.Count == 0)
        {
            UiKit.Hint(Loc.T("Backup.None"));
        }

        foreach (var entry in list)
        {
            using var id = ImRaii.PushId(entry.Path);
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Undo))
            {
                restoreTarget = entry;
                openRestore = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Loc.T("Backup.RestoreTooltip"));
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(entry.Created.ToString("g"));
            ImGui.SameLine();
            ImGui.TextDisabled(Loc.T("Backup.Line", entry.Reason, entry.Pieces, entry.Profiles, entry.Designs, (entry.Size / 1024f).ToString("0")));
        }

        if (openRestore)
        {
            openRestore = false;
            ImGui.OpenPopup("##restoreBackup");
        }

        if (UiKit.ConfirmPopup("##restoreBackup", Loc.T("Backup.Confirm", restoreTarget?.Created.ToString("g") ?? string.Empty), Loc.T("Backup.Restore")) && restoreTarget != null)
        {
            backupStatus = backups.Restore(restoreTarget);
        }
    }

    public void Draw()
    {
        UiKit.PageHeader(FontAwesomeIcon.Tshirt, Loc.T("Settings.Title"), Loc.T("GlamourerPreview.Description"));

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, Loc.T("GlamourerPreview.OpenWindow")))
        {
            plugin.ToggleGlamourerPreviewWindow();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.InfoCircle, Loc.T("Changelog.Open")))
        {
            plugin.ShowChangelog();
        }

        ImGui.SameLine();
        ImGui.TextDisabled("/c4twardrobe");

        UiKit.Section(Loc.T("Design.Header"));
        DesignSettings.Draw(plugin);

        UiKit.Section(Loc.T("GlamourerMods.Header"));
        GlamourerModsSetting.DrawSetting(plugin);

        var competing = plugin.Configuration.OutfitDisableCompeting;
        if (UiKit.Toggle(Loc.T("GlamourerMods.Competing") + "##glamCompeting", ref competing))
        {
            plugin.Configuration.OutfitDisableCompeting = competing;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("GlamourerMods.CompetingHint"));

        var share = plugin.Configuration.ShareModsWithPlugins;
        if (UiKit.Toggle(Loc.T("Settings.ShareMods") + "##shareMods", ref share))
        {
            plugin.Configuration.ShareModsWithPlugins = share;
            plugin.Wardrobe.ShareMods = share;
            plugin.SaveConfiguration();
            plugin.Wardrobe.RelockSession();
        }

        UiKit.Hint(Loc.T("Settings.ShareModsHint"));

        var emptyAsNothing = plugin.Configuration.OutfitEmptyAsNothing;
        if (UiKit.Toggle(Loc.T("Outfit.EmptyAsNothing") + "##emptyNothing", ref emptyAsNothing))
        {
            plugin.Configuration.OutfitEmptyAsNothing = emptyAsNothing;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("Outfit.EmptyAsNothingHint"));

        var restoreSession = plugin.Configuration.WardrobeRestoreSession;
        if (UiKit.Toggle(Loc.T("Pieces.RestoreSession") + "##wardrobeRestore", ref restoreSession))
        {
            plugin.Configuration.WardrobeRestoreSession = restoreSession;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("Pieces.RestoreSessionHint"));

        var hideHud = plugin.Configuration.ScreenshotHideHud;
        if (UiKit.Toggle(Loc.T("Pieces.HideHud") + "##shotHideHud", ref hideHud))
        {
            plugin.Configuration.ScreenshotHideHud = hideHud;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("Pieces.HideHudHint"));

        var restoreOutfit = plugin.Configuration.PhotoRestoreOutfit;
        if (UiKit.Toggle(Loc.T("Outfit.PhotoRestore") + "##photoRestore", ref restoreOutfit))
        {
            plugin.Configuration.PhotoRestoreOutfit = restoreOutfit;
            plugin.SaveConfiguration();
        }

        UiKit.Hint(Loc.T("Outfit.PhotoRestoreHint"));

        DrawBackups();

        UiKit.Section(Loc.T("GlamourerPreview.ViewHeader"));
        var crop = plugin.Configuration.GlamourerCropImages;
        if (UiKit.Toggle(Loc.T("Wardrobe.CropSetting") + "##glamCrop", ref crop))
        {
            plugin.Configuration.GlamourerCropImages = crop;
            plugin.SaveConfiguration();
        }

        var details = plugin.Configuration.GlamourerShowDetails;
        if (UiKit.Toggle(Loc.T("Wardrobe.ToggleDetails") + "##glamDetails", ref details))
        {
            plugin.Configuration.GlamourerShowDetails = details;
            plugin.SaveConfiguration();
        }

        ImGui.SetNextItemWidth(UiKit.FieldWidth(220f));
        var size = plugin.Configuration.GlamourerCardSize;
        if (ImGui.SliderFloat(Loc.T("Wardrobe.CardSize"), ref size, 100f, 260f, "%.0f px"))
        {
            plugin.Configuration.GlamourerCardSize = size;
            plugin.SaveConfiguration();
        }

        ImGui.Spacing();
        UiKit.Hint(Loc.T("Wardrobe.PageHint"));
    }
}
