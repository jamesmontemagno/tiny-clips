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
        const string title = "Add narration";
        button.Content = new StudioButtonLabel { Text = title, Glyph = Core.Studio.Editing.StudioGlyphs.AddNarration };
        AutomationProperties.SetName(button, title);
        ToolTipService.SetToolTip(button, "Record or import speech at the project playhead. Move before the end of the video to add narration.");
        var header = new TextBlock { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
        var devices = new ComboBox { Header = "Microphone", HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(devices, "Microphone input");
        var note = new TextBlock
        {
            Text = "After a 3-second countdown, the video plays silently from the playhead while you record. Its original audio stays in the mix unless you mute it.",
            TextWrapping = TextWrapping.Wrap,
        };
        var record = new Button { Content = "Record microphone", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var import = new Button { Content = "Import spoken recording\u2026" };
        var flyout = new Flyout { Content = new StackPanel { Width = 300, Spacing = 12, Children = { header, devices, note, record, import } } };
        IReadOnlyList<AudioInputDevice> choices = [];
        string? chosenId = null;
        flyout.Opening += (_, _) =>
        {
            viewModel.Pause();
            header.Text = $"Narrate from {StudioEditorModel.FormatTime(viewModel.ProjectPlayhead)}";
            choices = viewModel.Microphones?.GetMicrophones() ?? [];
            devices.PlaceholderText = "Selected microphone unavailable";
            devices.ItemsSource = choices.Select(item => item.Name).ToArray();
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
