using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using Windows.Foundation;

namespace TinyClips.App.Controls.Studio;

public sealed partial class StudioSoundBlock : StudioRangeBlock
{
    private readonly bool _isNarration;
    private readonly bool _isMusic;

    internal StudioSoundBlock(StudioLane lane, int? row, bool isMusic = false)
        : base(lane, row is null ? "StudioSilence_" : isMusic ? $"StudioMusic_{row}_" : $"StudioNarration_{row}_",
            row is null ? "silence" : isMusic ? "music" : "narration", "where")
    {
        _isNarration = row is not null;
        _isMusic = isMusic;
        InitializeComponent();
    }

    private protected override void OnSelectionShown()
    {
        base.OnSelectionShown();
        VisualStateManager.GoToState(this, IsSelected && _isNarration ? "NarrationLabelSelected" : "NarrationLabelNormal", false);
    }

    internal void Update(int index, double width, bool selected, double start, double end,
        StudioAudioClip? voice, StudioNarrationSource? source, float[]? peaks, double from, double to)
    {
        var title = voice is null ? "Silence" : StudioViewModel.NarrationTitle(voice);
        SoundIcon.Glyph = voice is { Muted: false }
            ? _isMusic ? Core.Studio.Editing.StudioGlyphs.AddMusic : Core.Studio.Editing.StudioGlyphs.AddNarration
            : Core.Studio.Editing.StudioGlyphs.AddSilence;
        LabelPlate.Visibility = width >= 34 ? Visibility.Visible : Visibility.Collapsed;
        Label.Visibility = width >= 94 ? Visibility.Visible : Visibility.Collapsed;
        Label.MaxWidth = width * 0.5;
        Label.Text = voice?.ProjectEnd > end ? title + " \u2026" : title;
        Waveform.Opacity = voice?.Muted == true ? 0.22 : 0.65;
        Waveform.Data = voice is not null && source is not null && peaks is { Length: > 0 }
            ? DrawWaveform(width, peaks, (voice.SourceStart + (end - start) * from) / source.Duration,
                (end - start) * (to - from) / source.Duration) : null;
        ShowHandles(BlockHandles, width);
        Show(index, $"{title}, {StudioEditorModel.FormatTime(start)} to {StudioEditorModel.FormatTime(end)}"
            + (_isMusic && voice?.Music is { } music && (music.FadeIn > 0 || music.FadeOut > 0) ? ", fades" : "")
            + (voice?.Muted == true ? ", muted" : "") + (voice?.ProjectEnd > end ? ", audio past the end is not played" : ""), selected);
    }

    private Geometry DrawWaveform(double width, float[] peaks, double start, double length)
    {
        var lines = new GeometryGroup();
        var count = Math.Max(1, (int)width / 2);
        int Slot(int i) => Math.Clamp((int)((start + length * i / count) * peaks.Length), 0, peaks.Length - 1);
        for (var i = 0; i < count; i++)
        {
            float peak = 0;
            var last = Slot(i + 1);
            for (var j = Slot(i); j <= last; j++) peak = Math.Max(peak, peaks[j]);
            var half = Math.Max(0.5, Height * 0.42 * Math.Sqrt(peak));
            var x = (i + 0.5) * width / count;
            lines.Children.Add(new LineGeometry { StartPoint = new Point(x, Height / 2 - half), EndPoint = new Point(x, Height / 2 + half) });
        }
        return lines;
    }
}
