using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Controls.Studio;

internal readonly record struct StudioTimeWindow(double Start, double Span, double Duration)
{
    internal double Fraction(double time) => Span > 0 ? (time - Start) / Span : 0;
    internal double Time(double fraction) => Start + Math.Clamp(fraction, 0, 1) * Span;
    internal bool CanScrollBack => Start > 0;
    internal bool CanScrollForward => Start < Duration - Span;

    // Each scrub tick moves at most 2% of a page. Slow down as the pointer leaves the edge.
    internal double ScrubStep(double offset, double width)
    {
        if (width <= 0 || Span <= 0) return 0;
        var edge = Math.Min(24, width / 4);
        var distance = offset < edge ? offset - edge : Math.Max(0, offset - (width - edge));
        var pages = Math.Clamp(distance / edge, -1, 1) * 0.02;
        return Math.Clamp(pages, -Start / Span, (Duration - Span - Start) / Span);
    }

    internal StudioTimeWindow Scroll(double pages) => this with
    {
        Start = Math.Clamp(Start + pages * Span, 0, Duration - Span),
    };

    internal StudioTimeWindow Zoom(double duration, double level, double playhead, double? pointer = null)
    {
        if (!double.IsFinite(duration) || duration <= 0) return default;
        var span = Math.Min(duration, Math.Max(2, duration / Math.Pow(2, level)));
        var at = Fraction(playhead);
        var anchor = pointer ?? (at is >= 0 and <= 1 ? at : 0.5);
        var start = Start + (Span - span) * Math.Clamp(anchor, 0, 1);
        return new(Math.Clamp(start, 0, duration - span), span, duration);
    }

    internal StudioTimeWindow RevealSelection(double start, double end)
    {
        if (Span <= 0 || (start < Start + Span && end > Start)) return this;
        // Center the selection, or its first visible page when it is longer than the window.
        var target = start + Math.Min(end - start, Span) / 2;
        return Scroll(Fraction(target) - 0.5);
    }

    internal StudioTimeWindow Reveal(double time, bool playing)
    {
        var position = Fraction(time);
        if (position is >= 0 and <= 1) return this;
        // Page ahead during playback instead of laying out the lanes on every frame.
        return Scroll(position - (playing || position < 0 ? 0.1 : 0.9));
    }
}

internal readonly record struct StudioTimelinePositionState(
    string? Clip, double Duration, double ProjectDuration, double Playhead, double ProjectPlayhead, bool Playing);

// The two clocks share a zoom level, never a time origin: narration survives cuts and clip changes.
internal sealed class StudioTimelineViewport
{
    private StudioTimelinePositionState _last;
    private bool _scrolledAway;
    internal StudioTimeWindow Source { get; private set; }
    internal StudioTimeWindow Narration { get; private set; }
    // A brief clip can limit the control without losing the editor's zoom on the next clip.
    private double _requestedLevel;
    internal double Level => Math.Min(_requestedLevel, Maximum);
    internal double Maximum => Math.Log2(Math.Max(2, Math.Max(_last.Duration, _last.ProjectDuration)) / 2);

    internal void Update(StudioTimelinePositionState current, bool dragging = false)
    {
        var clipChanged = _last.Clip != current.Clip;
        var moved = clipChanged || _last.Playhead != current.Playhead || _last.ProjectPlayhead != current.ProjectPlayhead;
        var started = current.Playing && !_last.Playing;
        var resized = _last.Duration != current.Duration || _last.ProjectDuration != current.ProjectDuration;
        _last = current;
        if (clipChanged) Source = default;
        if (resized || clipChanged) ProjectWindows(null);
        if (dragging) return;
        if (started || (moved && !current.Playing)) _scrolledAway = false;
        if (!_scrolledAway && (moved || started || resized))
        {
            Source = Source.Reveal(current.Playhead, current.Playing);
            Narration = Narration.Reveal(current.ProjectPlayhead, current.Playing);
        }
        else if (clipChanged)
        {
            Source = Source.Reveal(current.Playhead, false);
        }
    }

    internal void Zoom(double level, double? pointer = null)
    {
        _requestedLevel = Math.Clamp(level, 0, Maximum);
        ProjectWindows(pointer);
        if (Level == 0) _scrolledAway = false;
    }

    private void ProjectWindows(double? pointer)
    {
        Source = Source.Zoom(_last.Duration, Level, _last.Playhead, pointer);
        Narration = Narration.Zoom(_last.ProjectDuration, Level, _last.ProjectPlayhead, pointer);
    }

    internal void RevealSource(double time) => Source = Source.Reveal(time, false);

    internal bool RevealSelection(double start, double end, bool projectTime)
    {
        var window = projectTime ? Narration : Source;
        var next = window.RevealSelection(start, end);
        if (next == window) return false;
        if (projectTime) Narration = next;
        else Source = next;
        return true;
    }

    internal void Pan(double pages)
    {
        var source = Source.Scroll(pages);
        var narration = Narration.Scroll(pages);
        if (source != Source || narration != Narration) _scrolledAway = true;
        Source = source;
        Narration = narration;
    }
}

internal static class StudioTimelineLayout
{
    internal const int VisibleRows = 3;
    internal const double RowHeight = 28;
    internal const double IconColumnWidth = 24;

    // Reserve the tallest actual stack so crossing a clip boundary doesn't resize the preview.
    internal static double ViewportHeight(StudioProject project, int narrationRows)
    {
        if (project.SchemaVersion < 2)
            return RowHeight * Math.Min(VisibleRows, narrationRows + StudioTimelineLanes.GetShown(project).Count);

        var rows = narrationRows;
        foreach (var clip in project.Timeline?.Clips ?? [])
        {
            if (rows >= VisibleRows) break;
            var local = StudioTimelineProjection.ProjectForClip(project, clip.Id);
            rows = Math.Max(rows, narrationRows + StudioTimelineLanes.GetShown(local).Count);
        }
        return RowHeight * Math.Min(VisibleRows, rows);
    }
}
