using Microsoft.UI.Xaml.Controls;

namespace TinyClips.App.Settings.Sections;

public sealed partial class CaptureBehaviorSettingsSection : UserControl
{
    public SettingsViewModel ViewModel { get; }

    public CaptureBehaviorSettingsSection(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        var realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.CaptureBehavior);
        InitializeComponent();
        SectionLifecycle.HookFirstLoad(this, viewModel, realizationScope);
    }
}
