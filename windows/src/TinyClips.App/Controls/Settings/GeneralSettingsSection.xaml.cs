using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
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
        LanguagePicker.ItemsSource = AppLanguage.Tags.Select(AppLanguage.DisplayName).ToArray();
        ShowLanguageSelection(saved: true);
        LanguagePicker.SelectionChanged += OnLanguageChanged;
        SectionLifecycle.HookFirstLoad(this, viewModel, realizationScope);
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = LanguagePicker.SelectedIndex;
        if (index >= 0 && AppLanguage.Tags[index] != AppLanguage.Current.Requested)
        {
            ShowLanguageSelection(AppLanguage.Current.TrySave(AppLanguage.Tags[index]));
        }
    }

    private void ShowLanguageSelection(bool saved)
    {
        LanguagePicker.SelectedIndex = Array.IndexOf(AppLanguage.Tags, AppLanguage.Current.Requested);
        LanguageNotice.Text = !saved ? AppText.Get("GeneralLanguageError")
            : AppLanguage.Current.RequiresRestart ? AppText.Get("GeneralRestart") : "";
        LanguageNotice.Visibility = LanguageNotice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (LanguageNotice.IsLoaded && LanguageNotice.Visibility == Visibility.Visible)
        {
            FrameworkElementAutomationPeer.CreatePeerForElement(LanguageNotice)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private async void OnResetAllSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = AppText.Get("GeneralResetQuestion"),
            Content = AppText.Get("GeneralResetMessage"),
            PrimaryButtonText = AppText.Get("GeneralReset"),
            CloseButtonText = AppText.Get("GeneralCancel"),
            DefaultButton = ContentDialogButton.Close,
        };

        if (await SettingsDialog.TryShowAsync(dialog, XamlRoot) == ContentDialogResult.Primary)
        {
            ViewModel.ResetAllSettings();
            ShowLanguageSelection(AppLanguage.Current.TrySave(""));
        }
    }
}
