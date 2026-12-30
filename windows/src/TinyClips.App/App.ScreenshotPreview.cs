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
    private readonly Dictionary<ScreenshotPreviewWindow, (nint HMonitor, AppWindowTarget Target)> _screenshotPreviewPositions = [];
    private readonly SemaphoreSlim _screenshotPreviewPreparation = new(1);
    private Button? _focusScreenshotPreviewButton;

    private Button CreateScreenshotPreviewButton(Action dismissTray)
    {
        var button = CreateFooterButton(GlyphScreenshot, AppText.Get("MenuFocusScreenshotPreview"),
            "TrayFocusScreenshotPreviewButton", command: null, dismiss: null);
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            for (var index = 0; index < _screenshotPreviews.Count; index++)
            {
                var preview = _screenshotPreviews[index];
                var item = new MenuFlyoutItem
                {
                    Text = index == 0 ? AppText.Get("MenuLatestPreview") : AppText.Format("MenuNumberedPreview", index + 1),
                };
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

    private void ShowScreenshotPreview(ScreenshotPresentationState state, ScreenshotRoutingResult result,
        ScreenshotEditorWindow? editor, ScreenshotTemporaryFileLease? source)
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        if (_isExiting || state.PreviewPresented || !result.ShouldShowPreview(settings.ScreenshotPreviewMode) ||
            result.Path is not { } path || (!result.IsPermanent && source is null))
            return;

        state.PreviewPresented = true;
        _ = PresentScreenshotPreviewAsync(result, path, editor, state.FitsEditor, source, state.CapturedHMonitor);
    }

    private async Task PresentScreenshotPreviewAsync(ScreenshotRoutingResult result, string path, ScreenshotEditorWindow? editor,
        bool canAnnotate, ScreenshotTemporaryFileLease? source, nint? capturedHMonitor)
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        var existingEditor = editor is null ? null : new WeakReference<ScreenshotEditorWindow>(editor);
        ScreenshotPreviewWindow? preview = null;
        ScreenshotTemporaryFileLease? lease = null;
        var preparing = false;
        try
        {
            var monitorService = Services.GetRequiredService<IMonitorService>();
            var monitor = capturedHMonitor is { } hMonitor
                ? monitorService.GetMonitors().FirstOrDefault(item => item.HMonitor == hMonitor)
                : null;
            monitor ??= monitorService.GetMonitorUnderCursor() ?? monitorService.GetPrimaryMonitor();
            if (monitor is null) return;
            lease = source?.Retain();
            // Queue before thumbnail decoding so an older preview can never evict a newer one.
            await _screenshotPreviewPreparation.WaitAsync();
            preparing = true;
            if (_isExiting || !result.ShouldShowPreview(settings.ScreenshotPreviewMode))
            {
                lease?.Dispose();
                return;
            }
            preview = new ScreenshotPreviewWindow(path, lease, settings,
                canAnnotate ? AnnotateAsync : null, SaveOrShowAsync);
            var target = preview.PreparePosition(monitor);
            await preview.PrepareAsync();
            if (_isExiting || !result.ShouldShowPreview(settings.ScreenshotPreviewMode))
            {
                preview.Dismiss();
                return;
            }

            var itemHeight = AppWindowPlacement.DipToPixels(ScreenshotPreviewWindow.HeightDip + 8, target.Scale);
            var margin = AppWindowPlacement.DipToPixels(16, target.Scale);
            var capacity = Math.Clamp((target.WorkArea.Height - margin) / itemHeight, 1, 3);
            var monitorPreviews = _screenshotPreviews
                .Where(item => _screenshotPreviewPositions.TryGetValue(item, out var position)
                    && position.HMonitor == monitor.HMonitor)
                .ToList();
            while (monitorPreviews.Count >= capacity || _screenshotPreviews.Count >= 3)
            {
                var candidates = monitorPreviews.Count >= capacity ? monitorPreviews : _screenshotPreviews;
                var oldest = candidates.LastOrDefault(item => !item.IsPinned && !item.IsInteracting);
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
                monitorPreviews.Remove(oldest);
            }
            _screenshotPreviews.Insert(0, preview);
            _screenshotPreviewPositions.Add(preview, (monitor.HMonitor, target));
            preview.Closed += (sender, _) =>
            {
                var closed = (ScreenshotPreviewWindow)sender;
                _screenshotPreviews.Remove(closed);
                _screenshotPreviewPositions.Remove(closed);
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
        var indices = new Dictionary<nint, int>();
        foreach (var preview in _screenshotPreviews)
        {
            if (!_screenshotPreviewPositions.TryGetValue(preview, out var position)) continue;
            var index = indices.GetValueOrDefault(position.HMonitor);
            preview.Place(position.Target, index);
            indices[position.HMonitor] = index + 1;
        }
        if (_focusScreenshotPreviewButton is { } button)
            button.Visibility = _screenshotPreviews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DismissScreenshotPreviews()
    {
        foreach (var preview in _screenshotPreviews.ToArray()) preview.Dismiss();
    }
}
