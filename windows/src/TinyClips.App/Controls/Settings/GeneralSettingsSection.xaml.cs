using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TinyClips.App.Settings.Sections;

public sealed partial class GeneralSettingsSection : UserControl
{
    public SettingsViewModel ViewModel { get; }

    public GeneralSettingsSection(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        var realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.General);
        InitializeComponent();
        SectionLifecycle.HookFirstLoad(this, viewModel, realizationScope);
    }

    private async void OnResetAllSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Reset all settings to defaults?",
            Content = "This resets every TinyClips setting to its default value. This cannot be undone.",
            PrimaryButtonText = "Reset",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await SettingsDialog.TryShowAsync(dialog, XamlRoot) == ContentDialogResult.Primary)
        {
            ViewModel.ResetAllSettings();
        }
    }
}
