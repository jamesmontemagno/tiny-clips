using System.Globalization;
using TinyClips.Core.Studio;
using Windows.UI;

namespace TinyClips.App.ViewModels.Studio;

// The pointer Studio draws over a recording made without it (section 6.11 of the project format),
// in the Pointer panel. Lists commit discrete values, so a change is one edit and one undo step.
// The size is a slider, which takes the gesture fast path like the other sliders. A value no list
// item has, set by an agent or another app, shows as a Custom item rather than being moved to the
// nearest one.
public sealed partial class StudioViewModel
{
    private static readonly double[] PointerSmoothings = [0, 0.25, 0.5, 0.75, 1];
    private static readonly double[] PointerIdleDelays = [1, 2, 3, 5];

    /// <summary>True when the selected clip was recorded without the pointer, so Studio draws it and these settings apply.</summary>
    public bool IsPointerGroupVisible => _session.HasStudioPointer;

    private StudioCursorOverlay Pointer => Project?.Overlays.Cursor ?? new StudioCursorOverlay();
    private StudioClickOverlay Rings => Project?.Overlays.Clicks ?? new StudioClickOverlay();

    public bool IsPointerUnavailable => !IsPointerGroupVisible;

    public bool IsPointerBounceEnabled
    {
        get => Pointer.ClickBounce;
        set
        {
            if (value != IsPointerBounceEnabled) _session.SetCursorClickBounce(value);
            ResyncIfDifferent(value, IsPointerBounceEnabled);
        }
    }

    public Color ClickRingColor => ParseBackgroundColor(Rings.Color);

    public void SetClickRingColor(Color color)
    {
        if (color != ClickRingColor) _session.SetClickRingColor(ToHex(color));
    }

    public double ClickRingSize
    {
        get => Rings.Size;
        set
        {
            if (double.IsFinite(value) && IsRequest(value, ClickRingSize)) _session.SetClickRingSize(value);
            ResyncIfDifferent(value, ClickRingSize);
        }
    }

    public double ClickRingStroke
    {
        get => Rings.StrokeWidth;
        set
        {
            if (double.IsFinite(value) && IsRequest(value, ClickRingStroke)) _session.SetClickRingStroke(value);
            ResyncIfDifferent(value, ClickRingStroke);
        }
    }

    public double ClickRingOpacityPercent
    {
        get => Math.Round(Rings.Opacity * 100, 6);
        set
        {
            if (double.IsFinite(value) && IsRequest(value, ClickRingOpacityPercent)) _session.SetClickRingOpacity(value / 100);
            ResyncIfDifferent(value, ClickRingOpacityPercent);
        }
    }

    public double ClickRingDuration
    {
        get => Rings.Duration;
        set
        {
            if (double.IsFinite(value) && IsRequest(value, ClickRingDuration)) _session.SetClickRingDuration(value);
            ResyncIfDifferent(value, ClickRingDuration);
        }
    }

    public bool IsPointerEnabled
    {
        get => Pointer.Enabled;
        set
        {
            if (value != IsPointerEnabled)
            {
                _session.SetCursorEnabled(value);
            }

            ResyncIfDifferent(value, IsPointerEnabled);
        }
    }

    /// <summary>
    /// The size slider's stop, on <see cref="StudioPointerSizeScale"/>. A size between two stops, set
    /// by an agent or another app, shows at the nearest and is kept until the slider is moved.
    /// </summary>
    public double PointerSizePosition
    {
        get => StudioPointerSizeScale.ToPosition(Pointer.Size);
        set
        {
            if (double.IsFinite(value) && IsRequest(value, PointerSizePosition))
            {
                _session.SetCursorSize(StudioPointerSizeScale.FromPosition(value));
            }
        }
    }

    /// <summary>The stored size, exactly: "100%", or "137.5%" for a size no stop has.</summary>
    public string PointerSizeText => StudioPointerSizeScale.Format(Pointer.Size, CultureInfo.CurrentCulture);

    public bool CanResetPointerSize => IsPointerEnabled && IsRequest(Pointer.Size, 1);

    public void ResetPointerSize() => _session.SetCursorSize(1);

    public int PointerSmoothingIndex
    {
        get => PresetIndex(PointerSmoothings, Pointer.Smoothing);
        set
        {
            if (value >= 0 && value < PointerSmoothings.Length && value != PointerSmoothingIndex)
            {
                _session.SetCursorSmoothing(PointerSmoothings[value]);
            }

            ResyncIfDifferent(value, PointerSmoothingIndex);
        }
    }

    public bool IsPointerSmoothingCustom => PointerSmoothingIndex == PointerSmoothings.Length;

    public string PointerSmoothingCustomText =>
        $"Custom ({Math.Round(Pointer.Smoothing * 100, 1).ToString("0.#", CultureInfo.CurrentCulture)}%)";

    public bool IsPointerHideWhenIdle
    {
        get => Pointer.HideWhenIdle;
        set
        {
            if (value != IsPointerHideWhenIdle)
            {
                _session.SetCursorHideWhenIdle(value);
            }

            ResyncIfDifferent(value, IsPointerHideWhenIdle);
        }
    }

    /// <summary>The idle delay can be chosen while the pointer is shown and hides when idle.</summary>
    public bool IsPointerIdleDelayEnabled => IsPointerEnabled && IsPointerHideWhenIdle;

    public int PointerIdleDelayIndex
    {
        get => PresetIndex(PointerIdleDelays, Pointer.IdleDelay);
        set
        {
            if (value >= 0 && value < PointerIdleDelays.Length && value != PointerIdleDelayIndex)
            {
                _session.SetCursorIdleDelay(PointerIdleDelays[value]);
            }

            ResyncIfDifferent(value, PointerIdleDelayIndex);
        }
    }

    public bool IsPointerIdleDelayCustom => PointerIdleDelayIndex == PointerIdleDelays.Length;

    public string PointerIdleDelayCustomText =>
        $"Custom ({Pointer.IdleDelay.ToString("0.##", CultureInfo.CurrentCulture)} s)";

    // The list item a stored value is, or the Custom item after the presets.
    private static int PresetIndex(double[] presets, double value)
    {
        for (var index = 0; index < presets.Length; index++)
        {
            if (Math.Abs(presets[index] - value) <= ValueTolerance)
            {
                return index;
            }
        }

        return presets.Length;
    }
}
