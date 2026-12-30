using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Models.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using Windows.Storage.Pickers;
using WinRT.Interop;
using VirtualKey = Windows.System.VirtualKey;

namespace TinyClips.App.Views.Studio;

/// <summary>
/// Asked when Studio is started from the tray or its shortcut: record now as before, plan a
/// video, start a plan from a template, continue a planned project, or open a saved project. It decides nothing
/// itself: <see cref="Result"/> is the choice, which the app carries out.
/// </summary>
public sealed partial class StudioStartWindow : Window
{
    private const int WindowWidthDip = 480;
    private const int WindowHeightDip = 660;
    private const int MinimumWidthDip = 420;
    private const int MinimumHeightDip = 480;

    private readonly TaskCompletionSource<StudioStartResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WindowChromeController _chromeController;
    private StudioStartChoice? _choice;
    private string? _pendingImportPath;
    private bool _isImporting;
    private bool _isClosed;

    public StudioStartWindow(StudioStartViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Title = AppTitleBar.Title;

        var hwnd = WindowNative.GetWindowHandle(this);
        WindowCaptureVisibility.Register(this, alwaysExcluded: true);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, hwnd, WindowWidthDip, WindowHeightDip);
        _chromeController = new WindowChromeController(this, RootGrid, MinimumWidthDip, MinimumHeightDip);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        RootGrid.RequestedTheme = App.Services.GetRequiredService<ICaptureSettings>().Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        RootGrid.KeyDown += OnRootKeyDown;
        RootGrid.Loaded += OnRootLoaded;
        Closed += OnWindowClosed;
    }

    public StudioStartViewModel ViewModel { get; }

    /// <summary>The choice, once the window has closed. Closing it any other way than by a choice cancels.</summary>
    public Task<StudioStartResult> Result => _result.Task;

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootLoaded;
        RecordNowButton.Focus(FocusState.Programmatic);

        try
        {
            await ViewModel.LoadAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The Studio start choices could not be loaded: {ex}");
        }
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || _isClosed)
        {
            return;
        }

        e.Handled = true;
        Close();
    }

    private void OnRecordNowClicked(object sender, RoutedEventArgs e) => Complete(StudioStartChoice.RecordNow);

    private void OnPlanClicked(object sender, RoutedEventArgs e) => Complete(StudioStartChoice.PlanBlank);

    private void OnCancelClicked(object sender, RoutedEventArgs e) => Close();

    private void OnTemplateFlyoutOpened(object sender, object e) => FocusFirstItem(TemplateList, ImportTemplateButton);

    private void OnBuiltInTemplatesMenuOpening(object? sender, object e)
    {
        BuiltInTemplatesMenu.Items.Clear();
        foreach (var template in ViewModel.BuiltInTemplates)
        {
            var item = new ToggleMenuFlyoutItem { Text = template.DisplayName(), IsChecked = !template.IsHidden };
            AutomationProperties.SetAutomationId(item, $"StudioStartTemplateVisibility_{template.Id}");
            item.Click += async (_, _) =>
            {
                var outcome = await ViewModel.SetTemplateHiddenAsync(template.Id, !item.IsChecked);
                if (_isClosed) return;
                if (!outcome.Succeeded)
                {
                    item.IsChecked = !template.IsHidden;
                    ImportStatusBar.Title = AppText.Get("StudioVisibilityErrorTitle");
                    ImportStatusBar.Message = outcome.Message;
                    ImportStatusBar.Severity = InfoBarSeverity.Error;
                    ReplaceTemplateButton.Visibility = Visibility.Collapsed;
                    ImportStatusBar.IsOpen = true;
                }
            };
            BuiltInTemplatesMenu.Items.Add(item);
        }
    }

    private void OnContinueFlyoutOpened(object sender, object e) => FocusFirstItem(PlanList, null);

    private void OnTemplateClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StudioStartTemplateItem item)
        {
            TemplateFlyout.Hide();
            Complete(StudioStartChoice.FromTemplate(item.Id));
        }
    }

    private void OnContinueClicked(object sender, RoutedEventArgs e)
    {
        // One plan to continue is continued at once; more are offered as a list.
        if (ViewModel.Plans.Count == 1)
        {
            Complete(StudioStartChoice.ContinuePlan(ViewModel.Plans[0].ProjectId));
        }
        else if (ViewModel.Plans.Count > 1)
        {
            FlyoutBase.ShowAttachedFlyout(ContinueButton);
        }
    }

    private void OnPlanClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StudioStartPlanItem item)
        {
            ContinueFlyout.Hide();
            Complete(StudioStartChoice.ContinuePlan(item.ProjectId));
        }
    }

    private void OnTemplateContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is StudioStartTemplateItem item)
        {
            AutomationProperties.SetName(args.ItemContainer, item.AccessibleName);
            AutomationProperties.SetAutomationId(args.ItemContainer, item.AutomationId);
        }
    }

    private void OnPlanContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is StudioStartPlanItem item)
        {
            AutomationProperties.SetName(args.ItemContainer, item.AccessibleName);
            AutomationProperties.SetAutomationId(args.ItemContainer, item.AutomationId);
        }
    }

    private async void OnOpenProjectClicked(object sender, RoutedEventArgs e)
    {
        if (_isImporting || _isClosed)
        {
            return;
        }

        string? path;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(StudioProjectFolder.ProjectFileExtension);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The Studio project file picker could not be shown: {ex}");
            ImportStatusBar.Severity = InfoBarSeverity.Error;
            ImportStatusBar.Title = AppText.Get("StudioOpenErrorTitle");
            ImportStatusBar.Message = AppText.Get("StudioFilePickerError");
            ReplaceTemplateButton.Visibility = Visibility.Collapsed;
            ImportStatusBar.IsOpen = true;
            return;
        }

        if (path is not null)
        {
            Complete(StudioStartChoice.OpenFile(path));
        }
    }

    private async void OnImportTemplateClicked(object sender, RoutedEventArgs e)
    {
        TemplateFlyout.Hide();
        if (_isImporting || _isClosed)
        {
            return;
        }

        string? path;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".json");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The template file picker could not be shown: {ex}");
            ShowImportStatus(new StudioStartImportOutcome(
                StudioStartImportStatus.Failed, null, AppText.Get("StudioFilePickerError")));
            return;
        }

        if (path is not null && !_isClosed)
        {
            await ImportAsync(path, replace: false);
        }
    }

    private async void OnReplaceTemplateClicked(object sender, RoutedEventArgs e)
    {
        if (_pendingImportPath is { } path && !_isClosed)
        {
            await ImportAsync(path, replace: true);
        }
    }

    private async Task ImportAsync(string path, bool replace)
    {
        if (_isImporting)
        {
            return;
        }

        _isImporting = true;
        ImportStatusBar.IsOpen = false;
        StudioStartImportOutcome outcome;
        try
        {
            outcome = await ViewModel.ImportAsync(path, replace);
        }
        finally
        {
            _isImporting = false;
        }

        if (_isClosed)
        {
            return;
        }

        if (outcome is { Status: StudioStartImportStatus.Imported, TemplateId: { } id })
        {
            Complete(StudioStartChoice.FromTemplate(id, outcome.Message));
            return;
        }

        _pendingImportPath = outcome.Status == StudioStartImportStatus.Exists ? path : null;
        ShowImportStatus(outcome);
    }

    private void ShowImportStatus(StudioStartImportOutcome outcome)
    {
        var exists = outcome.Status == StudioStartImportStatus.Exists;
        ImportStatusBar.Severity = exists ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
        ImportStatusBar.Title = exists ? AppText.Get("StudioTemplateExists") : AppText.Get("StudioTemplateImportErrorTitle");
        ImportStatusBar.Message = outcome.Message ?? string.Empty;
        ReplaceTemplateButton.Visibility = exists ? Visibility.Visible : Visibility.Collapsed;
        ImportStatusBar.IsOpen = true;
        (exists ? (Control)ReplaceTemplateButton : TemplateButton).Focus(FocusState.Programmatic);
    }

    private static void FocusFirstItem(ListViewBase list, Control? fallback)
    {
        if (list.Items.Count > 0 && list.ContainerFromIndex(0) is Control first)
        {
            first.Focus(FocusState.Programmatic);
        }
        else
        {
            fallback?.Focus(FocusState.Programmatic);
        }
    }

    private void Complete(StudioStartChoice choice)
    {
        if (_isClosed || _choice is not null)
        {
            return;
        }

        _choice = choice;
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        RootGrid.KeyDown -= OnRootKeyDown;
        RootGrid.Loaded -= OnRootLoaded;
        Closed -= OnWindowClosed;
        WindowBindingsRelease.LetGo(this, Bindings);
        _result.TrySetResult(_choice is null
            ? StudioStartResult.Cancelled
            : new StudioStartResult(_choice, DontAskAgainCheckBox.IsChecked == true));
    }
}
