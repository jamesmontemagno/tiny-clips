using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.App.Controls.Studio;

internal static class StudioNarrationFlyout
{
    internal static void Attach(Button button, StudioViewModel viewModel)
    {
        button.Content = new StudioButtonLabel { Text = AppText.Get("InspectorAudioClipHeading.Text"), Glyph = Core.Studio.Editing.StudioGlyphs.AddNarration };
        AutomationProperties.SetName(button, AppText.Get("StudioSpeechAddNarration"));
        ToolTipService.SetToolTip(button, AppText.Get("StudioSpeechNarrationHelp"));
        var header = new TextBlock { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
        var devices = new ComboBox { Header = AppText.Get("VidPrefMicrophone.Header"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(devices, AppText.Get("StudioSpeechInput"));
        var note = new TextBlock
        {
            Text = AppText.Get("StudioSpeechCountdownNote"),
            TextWrapping = TextWrapping.Wrap,
        };
        var record = new Button { Content = AppText.Get("StudioSpeechRecord"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var import = new Button { Content = AppText.Get("StudioSpeechImportVoice") };
        var flyout = new Flyout { Content = new StackPanel { Width = 300, Spacing = 12, Children = { header, devices, note, record, import } } };
        IReadOnlyList<AudioInputDevice> choices = [];
        string? chosenId = null;
        flyout.Opening += (_, _) =>
        {
            viewModel.Pause();
            header.Text = AppText.Format("StudioSpeechNarrateFrom", StudioEditorModel.FormatTime(viewModel.ProjectPlayhead));
            choices = viewModel.Microphones?.GetMicrophones() ?? [];
            devices.PlaceholderText = AppText.Get("StudioSpeechUnavailableInput");
            devices.ItemsSource = choices.Select(item => string.IsNullOrEmpty(item.Id) ? AppText.Get("VidPrefSystemDefault") : item.Name).ToArray();
            devices.SelectedIndex = choices.ToList().FindIndex(item => item.Id == (chosenId ?? viewModel.MicrophoneId));
            record.IsEnabled = devices.SelectedIndex >= 0;
        };
        devices.SelectionChanged += (_, _) => record.IsEnabled = devices.SelectedIndex >= 0;
        record.Click += (_, _) =>
        {
            var input = choices[devices.SelectedIndex];
            chosenId = input.Id;
            flyout.Hide();
            viewModel.RequestNarration(input);
        };
        import.Click += (_, _) => { flyout.Hide(); viewModel.RequestNarration(null); };
        button.Flyout = flyout;
    }
}
