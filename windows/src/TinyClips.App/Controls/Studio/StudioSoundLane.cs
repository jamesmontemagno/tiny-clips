using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Controls.Studio;

/// <summary>One project-time row of narrations or of music, or the selected video's source-time silences.</summary>
internal sealed partial class StudioSoundLane : StudioRangeLane
{
    private readonly int? _row;

    /// <param name="row">The row of <see cref="StudioViewModel.NarrationRows"/>, or null for silences.</param>
    /// <param name="musicRow">Which music row it is, or null for a narration row.</param>
    internal StudioSoundLane(StudioViewModel model, int? row = null, int? musicRow = null)
        : base(model, row is null ? "StudioSilenceLane" : musicRow is { } m ? $"StudioMusicLane_{m}" : $"StudioNarrationLane_{row}",
            row is null ? "Original audio silences" : musicRow is { } n ? $"Music row {n + 1}" : $"Narration row {row + 1}",
            row is null ? 24 : StudioTimelineLayout.RowHeight)
    {
        _row = row;
        _isMusic = musicRow.HasValue;
    }

    private readonly bool _isMusic;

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
            var index = ViewModel.SelectedAudioClip is { } clip ? Voices.IndexOf(clip) : -1;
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

    protected override StudioLaneBlock CreateBlock() => new StudioSoundBlock(this, _row, _isMusic);

    protected override void ShowItem(StudioLaneBlock block, int index, double width, bool isSelected)
    {
        var voice = UsesProjectTime ? Voices[index] : null;
        var (start, end) = GetRange(index);
        var source = voice is null ? null : ViewModel.SourceOf(voice);
        var peaks = voice is null ? null : ViewModel.NarrationPeaks.GetValueOrDefault(voice.SourceId);
        UpdateBlock((StudioSoundBlock)block, index, width, isSelected, start, end, voice, source, peaks);
    }

    private void UpdateBlock(StudioSoundBlock block, int index, double width, bool selected, double start, double end,
        StudioAudioClip? voice, StudioNarrationSource? source, float[]? peaks)
    {
        var x = GetX(start);
        var length = GetX(end) - x;
        var from = length > 0 ? (StudioTimelineMetrics.BlockEdge(x, ActualWidth) - x) / length : 0;
        var to = length > 0 ? (StudioTimelineMetrics.BlockEdge(x + length, ActualWidth) - x) / length : 0;
        block.Update(index, width, selected, start, end, voice, source, to > from ? peaks : null, from, to);
    }

    private protected override (double Start, double End)? PreviewTiming(int index, StudioLaneBlockPart part, double time)
    {
        if (!UsesProjectTime) return StudioTimelineSound.SilenceTiming(ViewModel.Silences[index], part, time, Duration);
        _draftVoice = Retimed(index, part, time);
        return (_draftVoice.ProjectStart, Math.Min(_draftVoice.ProjectEnd, Duration));
    }

    // The waveform of a narration whose start is dragged begins further into the recording.
    private protected override void ShowDraftItem(StudioLaneBlock block, int index, double width, (double Start, double End) draft, bool isSelected)
    {
        if (!UsesProjectTime || _draftVoice is not { } voice)
        {
            base.ShowDraftItem(block, index, width, draft, isSelected);
            return;
        }

        var peaks = ViewModel.NarrationPeaks.GetValueOrDefault(voice.SourceId);
        UpdateBlock((StudioSoundBlock)block, index, width, isSelected, draft.Start, draft.End, voice, ViewModel.SourceOf(voice), peaks);
    }

    private StudioAudioClip? _draftVoice;

    private StudioAudioClip Retimed(int index, StudioLaneBlockPart part, double time)
    {
        var voice = Voices[index];
        return StudioTimelineSound.NarrationTiming(voice, part, time, Duration, ViewModel.SourceOf(voice).Duration);
    }

    private int? Edit(int index, StudioLaneBlockPart part, double time)
    {
        if (UsesProjectTime)
        {
            var voice = Retimed(index, part, time);
            ViewModel.EditVoice(voice.Id, start: voice.ProjectStart, audioIn: voice.SourceStart, audioOut: voice.SourceEnd);
        }
        else ViewModel.EditSilence(index, part, time);
        return index;
    }

    protected override int? Move(int index, double time) => Edit(index, StudioLaneBlockPart.Body, time);

    protected override int? MoveStart(int index, double time) => Edit(index, StudioLaneBlockPart.Start, time);

    protected override int? MoveEnd(int index, double time) => Edit(index, StudioLaneBlockPart.End, time);
}
