using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using Windows.Globalization.NumberFormatting;

namespace TinyClips.App.Controls.Studio;

public sealed partial class StudioInspector
{
    private bool _syncingSound;

    private void ConfigureSilenceTimes()
    {
        var tenths = new DecimalFormatter
        {
            IntegerDigits = 1,
            FractionDigits = 1,
            NumberRounder = new IncrementNumberRounder { Increment = 0.1, RoundingAlgorithm = RoundingAlgorithm.RoundHalfAwayFromZero },
        };
        SilenceIn.NumberFormatter = tenths;
        SilenceOut.NumberFormatter = tenths;
    }

    private StudioAudioClip[] _soundChoices = [];

    private void SyncAudio()
    {
        _syncingSound = true;
        try
        {
            // Narration first, then music, as on the timeline.
            var voices = ViewModel.Narrations.Concat(ViewModel.MusicClips).ToArray();
            _soundChoices = voices;
            var voice = ViewModel.SelectedAudioClip;
            SoundChoice.Visibility = voices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (voices.Length > 0)
            {
                string[] choices = ["Original audio", .. voices.Select(item =>
                    (item.Music is null ? "" : "Music: ") + $"{StudioViewModel.NarrationTitle(item)} \u00b7 {StudioEditorModel.FormatTime(item.ProjectStart)}"
                    + (item.Muted ? " \u00b7 Muted" : "") + (item.ProjectEnd > ViewModel.ProjectDuration ? " \u00b7 Past end" : ""))];
                if (SoundChoice.ItemsSource is not string[] previous || !choices.SequenceEqual(previous)) SoundChoice.ItemsSource = choices;
                SoundChoice.SelectedIndex = voice is null ? 0 : Array.IndexOf(voices, voice) + 1;
            }
            OriginalSound.Visibility = voice is null ? Visibility.Visible : Visibility.Collapsed;
            NarrationSound.Visibility = voice is null ? Visibility.Collapsed : Visibility.Visible;
            if (voice is not null)
            {
                var music = voice.Music;
                var kind = music is null ? "narration" : "music";
                AudioClipHeading.Text = music is null ? "Narration" : "Music";
                AudioClipMute.Content = $"Mute {kind}";
                AutomationProperties.SetAutomationId(AudioClipMute, music is null ? "StudioMuteNarration" : "StudioMuteMusic");
                NarrationVolumeRow.Title = music is null ? "Narration volume" : "Music volume";
                MusicFades.Visibility = ReplaceMusicButton.Visibility = music is null ? Visibility.Collapsed : Visibility.Visible;
                RemoveAudioClipButton.Content = $"Remove {kind}";
                ToolTipService.SetToolTip(RemoveAudioClipButton, $"Remove this {kind} from the mix, not the project files");
                if (music is not null)
                {
                    MusicFadeIn.Value = music.FadeIn;
                    MusicFadeOut.Value = music.FadeOut;
                }
                VoiceStart.Value = voice.ProjectStart;
                VoiceIn.Value = voice.SourceStart;
                VoiceOut.Value = voice.SourceEnd;
                NarrationVolumeRow.IsEnabled = !voice.Muted;
                NarrationNote.Text = voice.ProjectEnd > ViewModel.ProjectDuration
                    ? "Audio past the end of the video is kept but not played."
                    : music is null ? "Video start stays fixed when you edit the picture."
                    : "Video start stays fixed when you edit the picture. Fades end where the music or the video ends.";
            }
            var ranges = ViewModel.Silences;
            if (ranges.Length == 0) return;
            var index = ViewModel.SelectedSilenceIndex ?? 0;
            var labels = ranges.Select((range, i) => $"Silence {i + 1} \u00b7 {StudioEditorModel.FormatTime(range.Start)}").ToArray();
            if (SilenceChoice.ItemsSource is not string[] old || !labels.SequenceEqual(old)) SilenceChoice.ItemsSource = labels;
            SilenceChoice.SelectedIndex = index;
            // Tab through rounded fields without writing their displayed values back over exact intervals.
            SilenceIn.Value = Math.Round(ranges[index].Start, 1, MidpointRounding.AwayFromZero);
            SilenceOut.Value = Math.Round(ranges[index].End, 1, MidpointRounding.AwayFromZero);
        }
        finally { _syncingSound = false; }
    }

    private void OnSoundChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSound || SoundChoice.SelectedIndex < 0) return;
        var index = SoundChoice.SelectedIndex;
        ViewModel.SelectSound(index == 0 || index > _soundChoices.Length ? null : _soundChoices[index - 1].Id);
    }

    private void OnSilenceChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingSound && SilenceChoice.SelectedIndex >= 0) ViewModel.SelectSound(silence: SilenceChoice.SelectedIndex);
    }

    private void OnSoundTimeChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (_syncingSound || !IsLoaded || !ViewModel.IsEditable) return;
        if (ViewModel.SelectedAudioClip is { } voice)
        {
            if (sender == VoiceStart) ViewModel.EditVoice(voice.Id, start: e.NewValue);
            else if (sender == VoiceIn) ViewModel.EditVoice(voice.Id, audioIn: e.NewValue);
            else if (sender == VoiceOut) ViewModel.EditVoice(voice.Id, audioOut: e.NewValue);
            else if (sender == MusicFadeIn && voice.Music is not null) ViewModel.EditMusicFades(voice.Id, fadeIn: e.NewValue);
            else if (sender == MusicFadeOut && voice.Music is not null) ViewModel.EditMusicFades(voice.Id, fadeOut: e.NewValue);
        }
        else if (sender == SilenceIn || sender == SilenceOut)
        {
            ViewModel.EditSilence(SilenceChoice.SelectedIndex, sender == SilenceIn ? StudioLaneBlockPart.Start : StudioLaneBlockPart.End, e.NewValue);
            SyncAudio();
        }
    }

    private void OnRemoveSilence(object sender, RoutedEventArgs e) => ViewModel.RemoveSilence(SilenceChoice.SelectedIndex);
}
