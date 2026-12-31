using System.Collections.Immutable;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Graphics.Canvas;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.App;

/// <summary>
/// Unattended capture targeting and annotation: agents choose displays, regions, and windows
/// with IDs from <c>capture.targets</c>, and annotate screenshots with structured objects. No
/// picker or editor window is shown, and missing targets are <c>invalid_params</c>.
/// </summary>
internal sealed partial class AppAutomationCommandHandler
{
    // Static so IDs stay valid for the app session even when agent control is toggled.
    private static readonly AutomationCaptureTargetRegistry CaptureTargets = new();

    // -- capture.targets ---------------------------------------------------------------------

    private static JsonNode ListCaptureTargets(AutomationCommandContext context)
    {
        var kind = context.GetString("kind") ?? "all";
        var displays = new JsonArray();
        var windows = new JsonArray();

        if (kind is "all" or "displays")
        {
            var monitors = App.Services.GetRequiredService<IMonitorService>().GetMonitors();
            for (var i = 0; i < monitors.Count; i++)
            {
                var monitor = monitors[i];
                displays.Add(new JsonObject
                {
                    ["id"] = CaptureTargets.GetDisplayId(monitor.HMonitor),
                    ["name"] = monitor.IsPrimary ? $"Display {i + 1} (primary)" : $"Display {i + 1}",
                    ["width"] = monitor.Width,
                    ["height"] = monitor.Height,
                    ["scaleFactor"] = monitor.ScaleFactor,
                });
            }
        }

        if (kind is "all" or "windows")
        {
            foreach (var window in WindowEnumerator.GetWindows().Where(w => w.IsSelectable))
            {
                windows.Add(new JsonObject
                {
                    ["id"] = CaptureTargets.GetWindowId(window.Hwnd),
                    ["title"] = window.Title,
                    ["app"] = window.AppName,
                });
            }
        }

        return new JsonObject { ["displays"] = displays, ["windows"] = windows };
    }

    // -- capture.screenshot / capture.ocr ----------------------------------------------------

    private async Task<JsonNode> CaptureScreenshotAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var request = AutomationCaptureRequest.Parse(context.Params);
        var (path, width, height, windowArea) = await OnUiAsync(() => CaptureOnUiAsync(request, cancellationToken));
        var result = new JsonObject
        {
            ["path"] = path,
            ["mode"] = ModeName(request.Mode),
            ["width"] = width,
            ["height"] = height,
        };
        if (windowArea is not null)
        {
            result["windowArea"] = windowArea;
        }

        return result;
    }

    private async Task<(string Path, int Width, int Height, JsonObject? WindowArea)> CaptureOnUiAsync(
        AutomationCaptureRequest request,
        CancellationToken cancellationToken)
    {
        EnsureIdle();
        var (target, region, area, monitor) = ResolveCaptureTarget(request, allowWindowArea: true);
        var (path, width, height) = await _app.CaptureForAutomationAsync(target, region, cancellationToken);
        var windowArea = area is { } selected && monitor is { } display
            ? CreateWindowAreaResult(selected, display)
            : null;
        return (path, width, height, windowArea);
    }

    private async Task<JsonNode> RecognizeTextAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var request = AutomationCaptureRequest.Parse(context.Params);
        string text;
        try
        {
            text = await OnUiAsync(() => RecognizeOnUiAsync(request, cancellationToken));
        }
        catch (InvalidOperationException ex)
        {
            throw new AutomationException(AutomationErrorCodes.NotSupported,
                $"Text recognition is unavailable: {ex.Message} Add an OCR language in Windows Settings → Time & language → Language & region.");
        }

        return new JsonObject { ["text"] = text };
    }

    private Task<string> RecognizeOnUiAsync(AutomationCaptureRequest request, CancellationToken cancellationToken)
    {
        var (target, region, _, _) = ResolveCaptureTarget(request);
        return _app.RecognizeTextForAutomationAsync(target, region, cancellationToken);
    }

    /// <summary>Re-validates opaque IDs against the current displays and windows.</summary>
    private (CaptureTarget Target, PixelRect? Region, WindowAreaSelection? WindowArea, MonitorInfo? Monitor) ResolveCaptureTarget(
        AutomationCaptureRequest request,
        bool allowWindowArea = false)
    {
        switch (request.Mode)
        {
            case AutomationCaptureMode.Window:
                if (!CaptureTargets.TryResolveWindow(request.WindowId!, out var hwnd)
                    || !WindowEnumerator.GetWindows().Any(w => w.IsSelectable && w.Hwnd == hwnd))
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "windowId does not match an open window. Call capture.targets for current IDs.");
                }

                return (CaptureTarget.Window(hwnd), null, null, null);

            case AutomationCaptureMode.WindowArea:
            {
                if (!allowWindowArea)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "mode windowArea is supported for screenshots and recordings, not text recognition or scrolling capture.");
                }

                if (!CaptureTargets.TryResolveWindow(request.WindowId!, out var areaHwnd))
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "windowId does not match an open window. Call capture.targets for current IDs.");
                }

                var window = WindowEnumerator.GetWindows()
                    .FirstOrDefault(candidate => candidate.IsSelectable && candidate.Hwnd == areaHwnd);
                if (window is null)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "windowId does not match a visible window. Call capture.targets for current IDs.");
                }

                var monitors = App.Services.GetRequiredService<IMonitorService>().GetMonitors();
                var area = WindowPickerGeometry.ResolveWindowArea(
                    window.Bounds,
                    monitors.Select(display => new PixelRect(display.X, display.Y, display.Width, display.Height)).ToArray());
                if (area is not { } selectedArea || selectedArea.MonitorIndex >= monitors.Count)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "The selected window does not overlap a connected display.");
                }

                var monitor = monitors[selectedArea.MonitorIndex];
                return (
                    CaptureTarget.Monitor(monitor.HMonitor),
                    selectedArea.MonitorLocalBounds,
                    selectedArea,
                    monitor);
            }

            case AutomationCaptureMode.Region:
            {
                var monitor = ResolveDisplay(request.DisplayId!);
                var region = request.Region!.Value;
                AutomationCaptureRequest.EnsureRegionFits(region, monitor.Width, monitor.Height);
                return (CaptureTarget.Monitor(monitor.HMonitor), region, null, monitor);
            }

            default:
            {
                var monitor = request.DisplayId is { } displayId
                    ? ResolveDisplay(displayId)
                    : _app.GetPreferredAutomationMonitor()
                        ?? throw new AutomationException(AutomationErrorCodes.Internal, "No display was found to capture.");
                return (CaptureTarget.Monitor(monitor.HMonitor), null, null, monitor);
            }
        }
    }

    private static MonitorInfo ResolveDisplay(string displayId)
    {
        if (CaptureTargets.TryResolveDisplay(displayId, out var handle)
            && App.Services.GetRequiredService<IMonitorService>().GetMonitors().FirstOrDefault(m => m.HMonitor == handle) is { } monitor)
        {
            return monitor;
        }

        throw new AutomationException(AutomationErrorCodes.InvalidParams,
            "displayId does not match a connected display. Call capture.targets for current IDs.");
    }

    private static string ModeName(AutomationCaptureMode mode) => mode switch
    {
        AutomationCaptureMode.Region => "region",
        AutomationCaptureMode.Window => "window",
        AutomationCaptureMode.WindowArea => "windowArea",
        _ => "screen",
    };

    private static JsonObject CreateWindowAreaResult(WindowAreaSelection area, MonitorInfo monitor) => new()
    {
        ["displayId"] = CaptureTargets.GetDisplayId(monitor.HMonitor),
        ["region"] = new JsonObject
        {
            ["x"] = area.MonitorLocalBounds.X,
            ["y"] = area.MonitorLocalBounds.Y,
            ["width"] = area.MonitorLocalBounds.Width,
            ["height"] = area.MonitorLocalBounds.Height,
        },
        ["fixed"] = true,
        ["clipped"] = area.WasClipped,
    };

    // -- editor.annotate ---------------------------------------------------------------------

    private async Task<JsonNode> AnnotateAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var annotationsNode = context.Params["annotations"];
        AutomationAnnotationParser.ValidateStructure(annotationsNode);

        var (source, type) = ResolveLibraryFile(context.GetString("path"));
        if (type != CaptureType.Screenshot)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, "editor.annotate works on screenshots only.");
        }

        var items = annotationsNode!.AsArray();
        var hasImages = items.Any(item => (string?)item!["type"] == "image");
        IReadOnlyList<string> folders = [];
        IEnumerable<string> recentPaths = [];
        if (hasImages)
        {
            folders = App.Services.GetRequiredService<IClipLibraryService>().GetLibraryDirectories();
            recentPaths = App.Services.GetRequiredService<IRecentCaptureService>().GetRecentCaptures().Select(item => item.Path);
            source = AutomationStudioAnnotationMedia.ResolvePath(source, StudioOverlaySourceKind.Image, folders, recentPaths);
        }

        ScreenshotBackgroundPixels pixels;
        try
        {
            pixels = await Task.Run(() => ScreenshotBackgroundDecoder.Decode(source, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                "The screenshot could not be read as a still PNG, JPEG, or WebP image of 32 megapixels or less.");
        }

        var annotations = hasImages
            ? await Task.Run(() => AutomationAnnotationParser.ParseWithImages(items, pixels.Width, pixels.Height,
                folders, recentPaths, CanvasDevice.GetSharedDevice().MaximumBitmapSizeInPixels, cancellationToken), cancellationToken)
            : AutomationAnnotationParser.Parse(items, pixels.Width, pixels.Height);
        foreach (var annotation in annotations)
        {
            if (annotation.Tool == EditTool.Callout
                && !EditorController.TryLayoutCallout(annotation, pixels.Width, pixels.Height, out var error))
            {
                throw new AutomationException(AutomationErrorCodes.InvalidParams, error);
            }
        }
        var snapshots = annotations.Select(a => a.CaptureSnapshot()).ToImmutableArray();

        var extension = Path.GetExtension(source).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => ".jpg",
            ".webp" => ".webp",
            _ => ".png",
        };
        var output = App.Services.GetRequiredService<IClipStorageService>()
            .GenerateFilePath(CaptureType.Screenshot, extension, "(annotated)");
        if (PathsEqual(output, source))
        {
            throw new AutomationException(AutomationErrorCodes.Internal, "Tiny Clips could not choose a new file name for the annotated copy.");
        }

        var quality = App.Services.GetRequiredService<ICaptureSettings>().JpegQuality;
        using (var rendered = await EditorController.RenderAnnotationsAsync(
            pixels.BgraPixels, pixels.Width, pixels.Height, snapshots, cancellationToken))
        {
            output = await Task.Run(() => ScreenshotExportFile.WriteNewAsync(output,
                (temporaryPath, token) => ScreenshotEditorWindow.EncodeBitmapToFileAsync(output, temporaryPath, rendered, quality, token),
                cancellationToken), cancellationToken);
        }

        await OnUiAsync(() =>
        {
            _app.RecordAutomationScreenshot(output);
            return true;
        });

        return new JsonObject
        {
            ["path"] = output,
            ["sourcePath"] = source,
            ["annotationsApplied"] = annotations.Count,
        };
    }
}
