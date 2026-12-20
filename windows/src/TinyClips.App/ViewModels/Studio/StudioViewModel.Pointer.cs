using System.Globalization;
using TinyClips.Core.Studio;

namespace TinyClips.App.ViewModels.Studio;

// The pointer Studio draws over a recording made without it (section 6.11 of the project format),
// in the Screen panel. Every control is a list or a check box, so a change is one edit and one
// undo step, never a stream of them. A value no list item has, set by an agent or another app,
// shows as a Custom item rather than being moved to the nearest one.
public sealed partial class StudioViewModel
{
    private static readonly double[] PointerSizes = [0.75, 1, 1.25, 1.5, 2, 3];
    private static readonly double[] PointerSmoothings = [0, 0.25, 0.5, 0.75, 1];
    private static readonly double[] PointerIdleDelays = [1, 2, 3, 5];

    /// <summary>True when the selected clip was recorded without the pointer, so Studio draws it and these settings apply.</summary>
    public bool IsPointerGroupVisible => _session.HasStudioPointer;

    private StudioCursorOverlay Pointer => Project?.Overlays.Cursor ?? new StudioCursorOverlay();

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

    /// <summary>The size's place in the list: one of <see cref="PointerSizes"/>, or the Custom item after them.</summary>
    public int PointerSizeIndex
    {
        get => PresetIndex(PointerSizes, Pointer.Size);
        set
        {
            if (value >= 0 && value < PointerSizes.Length && value != PointerSizeIndex)
            {
                _session.SetCursorSize(PointerSizes[value]);
            }

            ResyncIfDifferent(value, PointerSizeIndex);
        }
    }

    public bool IsPointerSizeCustom => PointerSizeIndex == PointerSizes.Length;

    public string PointerSizeCustomText =>
        $"Custom ({Math.Round(Pointer.Size * 100, 1).ToString("0.#", CultureInfo.CurrentCulture)}%)";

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
