using System;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using C4TWardrobe.Services;

namespace C4TWardrobe.Windows;

internal sealed class GlamourerZoomWindow : Window
{
    private readonly GlamourerIpcService glamourerIpc;
    private readonly PreviewTextureCache textureCache;
    private readonly PreviewImageService imageService;
    private readonly FileDialogManager fileDialogManager;
    private readonly string previewRootDirectory;

    private Guid designGuid;
    private string urlInput = string.Empty;
    private string fileInput = string.Empty;
    private string? statusMessage;
    private bool statusIsError;
    private Task<(bool Success, string? Error)>? pendingUrlTask;

    private bool fileDialogPending;

    private bool justOpened;

    private bool focusPending;

    private readonly Configuration configuration;

    public GlamourerZoomWindow(IDalamudPluginInterface pluginInterface, Configuration configuration, GlamourerIpcService glamourerIpc, PreviewTextureCache textureCache, PreviewImageService imageService, FileDialogManager fileDialogManager)
        : base("##C4TWardrobeGlamourerZoom", ImGuiWindowFlags.NoCollapse)
    {
        this.configuration = configuration;
        this.glamourerIpc = glamourerIpc;
        this.textureCache = textureCache;
        this.imageService = imageService;
        this.fileDialogManager = fileDialogManager;
        previewRootDirectory = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "GlamourerPreviews");

        Size = new Vector2(420, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Open(Guid guid, string name)
    {
        designGuid = guid;
        urlInput = string.Empty;
        fileInput = string.Empty;
        statusMessage = null;
        pendingUrlTask = null;
        fileDialogPending = false;
        justOpened = true;
        focusPending = true;
        WindowName = name + "##C4TWardrobeGlamourerZoom";
        IsOpen = true;
        Collapsed = false;
    }

    public override void PreDraw()
    {
        if (focusPending)
        {
            ImGui.SetNextWindowFocus();
            focusPending = false;
        }

        themeColors = C4tTheme.PushColors(configuration);
    }

    private int themeColors;

    public override void PostDraw() => C4tTheme.PopColors(themeColors);

    public override void Draw()
    {
        PollPendingUrlTask();

        var designFolder = Path.Combine(previewRootDirectory, designGuid.ToString());
        var previewPath = ModPreviewScanner.FindPreviewImage(designFolder);
        var texture = previewPath != null ? textureCache.GetOrLoad(previewPath) : null;

        var availableWidth = ImGui.GetContentRegionAvail().X;
        if (texture != null)
        {
            var scale = texture.Width > 0 ? Math.Min(1f, availableWidth / texture.Width) : 1f;
            var size = new Vector2(texture.Width * scale, texture.Height * scale);
            var offsetX = (availableWidth - size.X) / 2f;
            if (offsetX > 0f)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offsetX);
            }

            ImGui.Image(texture.Handle, size);
        }
        else
        {
            ImGui.TextColored(new Vector4(1f, 0.8f, 0.3f, 1f), Loc.T("GlamourerPreview.NoPreview"));
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, Loc.T("GlamourerPreview.OpenInGlamourer")))
        {
            glamourerIpc.OpenInGlamourer(designGuid);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        DrawUploadControls(designFolder);

        const ImGuiHoveredFlags outsideClickHoverFlags = ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem;
        if (!justOpened && !fileDialogPending && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsWindowHovered(outsideClickHoverFlags))
        {
            IsOpen = false;
        }

        justOpened = false;
    }

    private void DrawUploadControls(string designFolder)
    {
        ImGui.Text(Loc.T("GlamourerPreview.FromUrl"));
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##glamourerZoomUrlInput", ref urlInput, 512);
        var urlBusy = pendingUrlTask != null;
        ImGui.BeginDisabled(urlBusy || string.IsNullOrWhiteSpace(urlInput));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.CloudDownloadAlt, Loc.T("PreviewManager.GrabFromUrl")))
        {
            Directory.CreateDirectory(designFolder);
            pendingUrlTask = imageService.SaveFromUrlAsync(urlInput, designFolder);
        }

        ImGui.EndDisabled();
        if (urlBusy)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(Loc.T("PreviewManager.Loading"));
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.Text(Loc.T("PreviewManager.FromFile"));
        ImGui.SetNextItemWidth(-80);
        ImGui.InputText("##glamourerZoomFileInput", ref fileInput, 1024);
        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FolderOpen, Loc.T("PreviewManager.Browse")))
        {
            fileDialogPending = true;
            fileDialogManager.OpenFileDialog(
                Loc.T("PreviewManager.Browse"),
                "Image Files{.png,.jpg,.jpeg,.webp,.bmp,.gif}",
                (success, path) =>
                {
                    fileDialogPending = false;
                    if (success)
                    {
                        fileInput = path;
                    }
                });
        }

        ImGui.BeginDisabled(string.IsNullOrWhiteSpace(fileInput));
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Check, Loc.T("PreviewManager.SetLocalImage")))
        {
            Directory.CreateDirectory(designFolder);
            if (imageService.TrySaveFromFile(fileInput, designFolder, out var error))
            {
                ApplyImageSuccess();
            }
            else
            {
                ApplyImageError(error);
            }
        }

        ImGui.EndDisabled();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.BeginDisabled(!PreviewImageService.IsImageInClipboard());
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Paste, Loc.T("PreviewManager.PasteFromClipboard")))
        {
            Directory.CreateDirectory(designFolder);
            if (imageService.TrySaveFromClipboard(designFolder, out var error))
            {
                ApplyImageSuccess();
            }
            else
            {
                ApplyImageError(error);
            }
        }

        ImGui.EndDisabled();

        if (statusMessage != null)
        {
            ImGui.Spacing();
            ImGui.TextColored(statusIsError ? new Vector4(1f, 0.4f, 0.4f, 1f) : new Vector4(0.4f, 1f, 0.4f, 1f), statusMessage);
        }
    }

    private void PollPendingUrlTask()
    {
        if (pendingUrlTask is not { IsCompleted: true })
        {
            return;
        }

        var (success, error) = pendingUrlTask.Result;
        pendingUrlTask = null;

        if (success)
        {
            ApplyImageSuccess();
        }
        else
        {
            ApplyImageError(error);
        }
    }

    private void ApplyImageSuccess()
    {
        statusMessage = Loc.T("GlamourerPreview.Saved");
        statusIsError = false;
    }

    private void ApplyImageError(string? error)
    {
        statusMessage = string.IsNullOrEmpty(error) ? Loc.T("PreviewManager.Error.Generic") : error;
        statusIsError = true;
    }
}
