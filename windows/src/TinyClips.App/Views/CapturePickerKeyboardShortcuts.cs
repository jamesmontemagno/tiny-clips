using Windows.System;

namespace TinyClips.App;

/// <summary>How the user chose to scope a capture.</summary>
public enum CapturePickerMode
{
    Region,
    Screen,
    Window,
    WindowArea,
    RecognizeText,
    /// <summary>Screenshot only: select a region, scroll, and stitch the frames into one tall image.</summary>
    Scrolling,
}

internal static class ScreenshotSelection
{
    internal static bool IsSingleScreenshot(this CapturePickerMode mode) =>
        mode is CapturePickerMode.Region or CapturePickerMode.Screen or CapturePickerMode.Window or CapturePickerMode.WindowArea;

    internal static bool ShouldFreezeBeforeSelection(
        this CapturePickerMode mode, bool isRegionShortcut, bool hasCountdown, bool freezeAfterCountdown) =>
        hasCountdown
            ? freezeAfterCountdown && (mode is CapturePickerMode.Region or CapturePickerMode.Screen or CapturePickerMode.WindowArea)
            : isRegionShortcut && mode == CapturePickerMode.Region;
}

internal static class CapturePickerKeyboardShortcuts
{
    internal static CapturePickerMode? ModeForKey(VirtualKey key, bool isScrollingAvailable) => key switch
    {
        VirtualKey.R => CapturePickerMode.Region,
        VirtualKey.S => CapturePickerMode.Screen,
        VirtualKey.W => CapturePickerMode.Window,
        VirtualKey.P when isScrollingAvailable => CapturePickerMode.Scrolling,
        _ => null,
    };
}
