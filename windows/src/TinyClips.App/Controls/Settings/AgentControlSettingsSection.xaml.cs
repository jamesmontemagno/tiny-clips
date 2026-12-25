using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Controls;
using TinyClips.App.ViewModels;

namespace TinyClips.App.Settings.Sections;

public sealed partial class AgentControlSettingsSection : UserControl, ISettingsSectionLifecycle
{
    public AgentControlSettingsViewModel ViewModel { get; }

    public AgentControlSettingsSection(AgentControlSettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public void NotifyWindowClosed() => ViewModel.Detach();

    // Each setup button copies the text it carries, and shows the copy on itself.
    private async void OnCopySetupText(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string text } button && await ViewModel.CopySetupTextAsync(text))
            CopyFeedback.Show(button);
    }

    private async void OnCopyEndpoint(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.CopyEndpointAsync())
            CopyFeedback.Show((Button)sender);
    }
}
