using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Services;

namespace TinyClips.App;

public partial class App
{
    private readonly List<ScreenshotPreviewWindow> _screenshotPreviews = [];
    private readonly SemaphoreSlim _screenshotPreviewPreparation = new(1);
    private Button? _focusScreenshotPreviewButton;
    private AppWindowTarget _screenshotPreviewTarget;

    private Button CreateScreenshotPreviewButton(Action dismissTray)
    {
        var button = CreateFooterButton(GlyphScreenshot, "Focus screenshot preview",
            "TrayFocusScreenshotPreviewButton", command: null, dismiss: null);
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            for (var index = 0; index < _screenshotPreviews.Count; index++)
            {
                var preview = _screenshotPreviews[index];
                var item = new MenuFlyoutItem { Text = index == 0 ? "Newest preview" : $"Preview {index + 1}" };
                item.Click += (_, _) =>
                {
                    dismissTray();
                    if (_screenshotPreviews.Contains(preview)) preview.FocusPreview();
                };
                flyout.Items.Add(item);
            }
        };
        button.Flyout = flyout;
        button.Visibility = Visibility.Collapsed;
        return button;
    }

    private async Task PresentScreenshotPreviewAsync(ScreenshotRoutingResult result, ScreenshotEditorWindow? editor,
        bool canAnnotate, ScreenshotTemporaryFileLease? source)
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        if (_isExiting || !settings.ShowScreenshotPreview || !result.HasOutput || result.Path is not { } path ||
            (!result.IsPermanent && source is null))
            return;

        var existingEditor = editor is null ? null : new WeakReference<ScreenshotEditorWindow>(editor);
        ScreenshotPreviewWindow? preview = null;
        ScreenshotTemporaryFileLease? lease = null;
        var preparing = false;
        try
        {
            lease = source?.Retain();
            var monitor = Services.GetRequiredService<IMonitorService>().GetMonitorUnderCursor();
            // Queue before thumbnail decoding so an older preview can never evict a newer one.
            await _screenshotPreviewPreparation.WaitAsync();
            preparing = true;
            if (_isExiting || !settings.ShowScreenshotPreview)
            {
                lease?.Dispose();
                return;
            }
            preview = new ScreenshotPreviewWindow(path, lease, settings,
                canAnnotate ? AnnotateAsync : null, SaveOrShowAsync);
            var target = preview.PreparePosition(monitor);
            await preview.PrepareAsync();
            if (_isExiting || !settings.ShowScreenshotPreview)
            {
                preview.Dismiss();
                return;
            }

            var itemHeight = AppWindowPlacement.DipToPixels(ScreenshotPreviewWindow.HeightDip + 8, target.Scale);
            var margin = AppWindowPlacement.DipToPixels(16, target.Scale);
            var capacity = Math.Clamp((target.WorkArea.Height - margin) / itemHeight, 1, 3);
            while (_screenshotPreviews.Count >= capacity)
            {
                var oldest = _screenshotPreviews.LastOrDefault(item => !item.IsPinned && !item.IsInteracting);
                if (oldest is null)
                {
                    preview.Dismiss();
                    return;
                }
                oldest.Dismiss();
                // Closed normally fires synchronously. Don't loop if the window couldn't close.
                if (_screenshotPreviews.Contains(oldest))
                {
                    preview.Dismiss();
                    return;
                }
            }
            _screenshotPreviewTarget = target;
            _screenshotPreviews.Insert(0, preview);
            preview.Closed += (sender, _) =>
            {
                _screenshotPreviews.Remove((ScreenshotPreviewWindow)sender);
                LayoutScreenshotPreviews();
            };
            LayoutScreenshotPreviews();
            preview.ShowPreview();
        }
        catch (Exception ex)
        {
            if (preview is null) lease?.Dispose();
            else preview.Dismiss();
            CrashDiagnostics.Log("Show screenshot preview", ex, handled: true);
        }
        finally
        {
            if (preparing) _screenshotPreviewPreparation.Release();
        }

        Task AnnotateAsync()
        {
            if (existingEditor is not null && existingEditor.TryGetTarget(out var window) && !window.IsClosed)
            {
                ActivateWindowToForeground(window);
                return Task.CompletedTask;
            }

            var editorLease = lease?.Retain();
            var opened = OpenScreenshotEditorCore(
                () => editorLease is null
                    ? new ScreenshotEditorWindow(path)
                    : new ScreenshotEditorWindow(path, editorLease),
                fallbackPath: null, reopenPickerAfterClose: false, onClosed: _ => { });
            if (opened is null)
            {
                editorLease?.Dispose();
                throw new InvalidOperationException("Couldn't open the screenshot editor.");
            }
            return Task.CompletedTask;
        }

        async Task<bool> SaveOrShowAsync()
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The screenshot file is no longer available.");
            if (lease is null)
            {
                RevealInExplorer(path);
                return true;
            }

            var extension = Path.GetExtension(path);
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(preview!.AppWindow.Id)
            {
                SuggestedFileName = "Screenshot",
                DefaultFileExtension = extension,
            };
            picker.FileTypeChoices.Add("Screenshot image", [extension]);
            var destination = (await picker.PickSaveFileAsync())?.Path;
            if (destination is null) return false;
            if (!string.Equals(extension, Path.GetExtension(destination), StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Save the screenshot with the {extension} extension.");
            var temporaryRoot = Path.GetFullPath(TinyClipsTemporaryFiles.DirectoryPath);
            var relative = Path.GetRelativePath(temporaryRoot, destination);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                throw new IOException("Choose a location outside the temporary screenshot folder.");
            await ScreenshotExportFile.WriteAsync(destination, async (stagingPath, token) =>
            {
                await using var input = File.OpenRead(path);
                await using var output = new FileStream(stagingPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await input.CopyToAsync(output, token);
            }, CancellationToken.None);
            return true;
        }
    }

    private void LayoutScreenshotPreviews()
    {
        for (var index = 0; index < _screenshotPreviews.Count; index++)
            _screenshotPreviews[index].Place(_screenshotPreviewTarget, index);
        if (_focusScreenshotPreviewButton is { } button)
            button.Visibility = _screenshotPreviews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DismissScreenshotPreviews()
    {
        foreach (var preview in _screenshotPreviews.ToArray()) preview.Dismiss();
    }
}
