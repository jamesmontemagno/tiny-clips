using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace TinyClips.App.Settings.Sections;

/// <summary>Capture-history chart, totals, insights, and analytics reset/copy actions.</summary>
public sealed partial class AnalyticsSettingsSection : UserControl, ISettingsSectionLifecycle
{
    private readonly IDisposable _realizationScope;
    private readonly DataTransferManager _dataTransferManager;
    private readonly IntPtr _settingsWindowHandle;

    // Retained so the (internally try/catch-wrapped, never-faulting) analytics load task is
    // observed rather than fire-and-forget. Exposed for tests and diagnostics.
    private readonly Task _analyticsInitialization;
    private string? _analyticsSummaryToShare;

    public SettingsViewModel ViewModel { get; }

    public Task AnalyticsInitialization => _analyticsInitialization;

    public AnalyticsSettingsSection(SettingsViewModel viewModel, IntPtr settingsWindowHandle)
    {
        ViewModel = viewModel;
        _realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.Analytics);
        _settingsWindowHandle = settingsWindowHandle;
        _dataTransferManager = DataTransferManagerInterop.GetForWindow(settingsWindowHandle);
        InitializeComponent();
        SectionLifecycle.HookFirstLoad(this, viewModel, _realizationScope);

        _analyticsInitialization = viewModel.EnsureAnalyticsInitializedAsync();
    }

    /// <summary>Used by the InfoBar's x:Bind to show/hide based on whether an error message is set.</summary>
    public static bool HasError(string? message) => !string.IsNullOrEmpty(message);

    public static string LifetimeLabel(int count) => AppText.Format("ExtraPrefSinceStart", count);

    private async void OnResetAnalytics(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = AppText.Get("ExtraPrefResetQuestion"),
            Content = AppText.Get("ExtraPrefResetWarning"),
            PrimaryButtonText = AppText.Get("GeneralReset"),
            CloseButtonText = AppText.Get("GeneralCancel"),
            DefaultButton = ContentDialogButton.Close,
        };

        if (await SettingsDialog.TryShowAsync(dialog, XamlRoot) == ContentDialogResult.Primary)
        {
            ViewModel.ResetAnalytics();
        }
    }

    private async void OnCopyAnalyticsSummary(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.CopyAnalyticsSummaryAsync();
            CopyFeedback.Show(CopyAnalyticsSummaryButton);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Copy analytics summary failed: {ex}");
            CopyFeedback.Announce(CopyAnalyticsSummaryButton, AppText.Get("ExtraPrefSummaryError"));
        }
    }

    private void OnShareAnalyticsSummary(object sender, RoutedEventArgs e)
    {
        _analyticsSummaryToShare = ViewModel.BuildAnalyticsSummaryText();
        _dataTransferManager.DataRequested -= OnDataRequested;
        _dataTransferManager.DataRequested += OnDataRequested;
        DataTransferManagerInterop.ShowShareUIForWindow(_settingsWindowHandle);
    }

    public void NotifyWindowClosed()
    {
        _dataTransferManager.DataRequested -= OnDataRequested;
    }

    private void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        args.Request.Data.Properties.Title = AppText.Get("ExtraPrefSummaryTitle");
        args.Request.Data.SetText(_analyticsSummaryToShare ?? ViewModel.BuildAnalyticsSummaryText());
        sender.DataRequested -= OnDataRequested;
    }
}
