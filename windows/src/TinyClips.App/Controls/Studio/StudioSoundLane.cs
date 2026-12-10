using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Controls.Studio;

/// <summary>One project-time row of narrations, or the selected video's source-time silences.</summary>
internal sealed partial class StudioSoundLane : StudioRangeLane
{
    private readonly int? _row;

    internal StudioSoundLane(StudioViewModel model, int? row = null)
        : base(model, row is null ? "StudioSilenceLane" : $"StudioNarrationLane_{row}",
            row is null ? "Original audio silences" : $"Narration row {row + 1}", row is null ? 24 : StudioTimelineLayout.RowHeight) => _row = row;

    private protected override bool UsesProjectTime => _row.HasValue;
    private List<StudioAudioClip> Voices => _row is { } row && row < ViewModel.NarrationRows.Count ? ViewModel.NarrationRows[row] : [];
    protected override object Items => UsesProjectTime ? Voices : ViewModel.Silences;
    protected override int ItemCount => UsesProjectTime ? Voices.Count : ViewModel.Silences.Length;
    protected override string SelectedIndexPropertyName => nameof(StudioViewModel.InspectorPanel);
    protected override int? SelectedIndex
    {
        get
        {
            if (ViewModel.InspectorPanel != StudioInspectorPanel.Audio) return null;
            if (!UsesProjectTime) return ViewModel.SelectedSilenceIndex;
            var index = ViewModel.SelectedNarration is { } clip ? Voices.IndexOf(clip) : -1;
            return index >= 0 ? index : null;
        }
    }

    internal override void Select(int? index)
    {
        if (UsesProjectTime) ViewModel.SelectSound(index is { } i ? Voices[i].Id : null);
        else ViewModel.SelectSound(silence: index);
    }

    internal override bool SelectAndShow(int index)
    {
        if (index < 0 || index >= ItemCount) return false;
        if (UsesProjectTime) ViewModel.ScrubProject(GetRange(index).Start);
        else ViewModel.Scrub(GetRange(index).Start);
        Select(index);
        return true;
    }

    protected override bool ShowPrevious() => SelectAndShow((SelectedIndex ?? ItemCount) - 1);
    protected override bool ShowNext() => SelectAndShow((SelectedIndex ?? -1) + 1);

    protected override (double Start, double End) GetRange(int index) => UsesProjectTime
        ? (Voices[index].ProjectStart, Math.Min(Voices[index].ProjectEnd, ViewModel.ProjectDuration))
        : (ViewModel.Silences[index].Start, ViewModel.Silences[index].End);

    protected override StudioLaneBlock CreateBlock() => new StudioSoundBlock(this, _row);

    protected override void ShowItem(StudioLaneBlock block, int index, double width, bool isSelected)
    {
        var voice = UsesProjectTime ? Voices[index] : null;
        var (start, end) = GetRange(index);
        var source = voice is null ? null : ViewModel.SourceOf(voice);
        var peaks = voice is null ? null : ViewModel.NarrationPeaks.GetValueOrDefault(voice.SourceId);
        ((StudioSoundBlock)block).Update(index, width, isSelected, start, end, voice, source, peaks);
    }

    private protected override (double Start, double End)? PreviewTiming(int index, StudioLaneBlockPart part, double time) =>
        UsesProjectTime ? null : StudioTimelineSound.SilenceTiming(ViewModel.Silences[index], part, time, Duration);

    protected override int? Move(int index, double time)
    {
        if (UsesProjectTime)
        {
            var (start, end) = GetRange(index);
            var moved = Math.Clamp(time, 0, Math.Max(0, Duration - Math.Min(0.01, end - start)));
            ViewModel.EditVoice(Voices[index].Id, start: moved);
        }
        else ViewModel.EditSilence(index, StudioLaneBlockPart.Body, time);
        return index;
    }

    protected override int? MoveStart(int index, double time)
    {
        if (UsesProjectTime)
        {
            var (start, end) = GetRange(index);
            var voice = Voices[index];
            var from = Math.Clamp(time, Math.Max(0, start - voice.SourceStart), Math.Max(start, end - 0.01));
            ViewModel.EditVoice(voice.Id, start: from, audioIn: Math.Max(0, voice.SourceStart + (from - start)));
        }
        else ViewModel.EditSilence(index, StudioLaneBlockPart.Start, time);
        return index;
    }

    protected override int? MoveEnd(int index, double time)
    {
        if (UsesProjectTime)
        {
            var voice = Voices[index];
            ViewModel.EditVoice(voice.Id, audioOut: Math.Clamp(voice.SourceStart + (time - voice.ProjectStart),
                Math.Min(voice.SourceEnd, voice.SourceStart + 0.01), ViewModel.SourceOf(voice).Duration));
        }
        else ViewModel.EditSilence(index, StudioLaneBlockPart.End, time);
        return index;
    }
}
