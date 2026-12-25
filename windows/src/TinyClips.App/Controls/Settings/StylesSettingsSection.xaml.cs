using System;
using Microsoft.UI.Xaml.Controls;

namespace TinyClips.App.Settings.Sections;

/// <summary>The screenshot styles and the Studio styles saved on this machine.</summary>
public sealed partial class StylesSettingsSection : UserControl, ISettingsSectionLifecycle
{
    private readonly IDisposable _realizationScope;
    private readonly ScreenshotStylesPanel _screenshotStyles = new();
    private readonly StudioStylesPanel _studioStyles;

    public SettingsViewModel ViewModel { get; }

    public StylesSettingsSection(SettingsViewModel viewModel, Func<nint> windowHandle)
    {
        ViewModel = viewModel;
        _studioStyles = new StudioStylesPanel(windowHandle);
        _realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.Styles);
        InitializeComponent();
        ScreenshotStylesHost.Child = _screenshotStyles;
        StudioStylesHost.Child = _studioStyles;
        SectionLifecycle.HookFirstLoad(this, viewModel, _realizationScope);
    }

    public void NotifyWindowClosed()
    {
        _screenshotStyles.NotifyWindowClosed();
        _studioStyles.NotifyWindowClosed();
    }

    internal void RequestScreenshotStylesFocus(Guid? styleId) => _screenshotStyles.RequestStylesFocus(styleId);

    internal void RequestStudioStylesFocus(Guid? styleId) => _studioStyles.RequestStylesFocus(styleId);
}
