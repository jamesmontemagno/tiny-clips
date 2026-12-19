using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Editing;

namespace TinyClips.App.Settings.Sections;

/// <summary>Screenshot format, quality, countdown, and editor settings.</summary>
public sealed partial class ScreenshotSettingsSection : UserControl, ISettingsSectionLifecycle
{
    private readonly IDisposable _realizationScope;
    private readonly ScreenshotLookCatalog _styles = App.Services.GetRequiredService<ScreenshotLookCatalog>();
    private ScreenshotLook? _deleting;
    private bool _hasStylesRequest;
    private Guid? _requestedStyle;

    public SettingsViewModel ViewModel { get; }

    public ScreenshotSettingsSection(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        _realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.Screenshot);
        InitializeComponent();
        SectionLifecycle.HookFirstLoad(this, viewModel, _realizationScope);
        Loaded += OnStylesLoaded;
        Unloaded += (_, _) => _styles.Changed -= OnStylesChanged;
    }

    public void NotifyWindowClosed()
    {
        Loaded -= OnStylesLoaded;
        _styles.Changed -= OnStylesChanged;
        _hasStylesRequest = false;
        (StyleEditorHost.Child as ScreenshotStyleEditor)?.CloseDraft();
        StyleEditorHost.Child = null;
    }

    private void OnStylesLoaded(object sender, RoutedEventArgs e)
    {
        _styles.Changed += OnStylesChanged;
        OnReloadStyles(sender, e);
        QueueStylesFocus();
    }

    internal void RequestStylesFocus(Guid? styleId)
    {
        _requestedStyle = styleId;
        _hasStylesRequest = true;
        QueueStylesFocus();
    }

    private void QueueStylesFocus()
    {
        if (!_hasStylesRequest || !IsLoaded) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_hasStylesRequest || !IsLoaded) return;
            _hasStylesRequest = false;
            if (StyleEditorHost.Child is ScreenshotStyleEditor draft)
            {
                draft.FocusDraft();
                return;
            }
            var match = _styles.Looks.FirstOrDefault(s => s.Id == _requestedStyle);
            if (match is not null) StylePicker.SelectedItem = match;
            var target = StyleStatus.IsOpen ? ReloadStylesButton : match is null ? NewStyleButton : EditStyleButton;
            target.Focus(FocusState.Keyboard);
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
        });
    }

    private void OnReloadStyles(object sender, RoutedEventArgs e)
    {
        TryStyleAction(_styles.Reload);
        RefreshStyles();
    }

    private void OnStylesChanged(object? sender, EventArgs e) => RefreshStyles();

    private void RefreshStyles(Guid? select = null)
    {
        select ??= (StylePicker.SelectedItem as ScreenshotLook)?.Id;
        var styles = _styles.Looks;
        StylePicker.ItemsSource = styles.ToArray();
        StylePicker.SelectedItem = styles.FirstOrDefault(s => s.Id == select) ?? styles.FirstOrDefault();
        StylePicker.Visibility = EditStyleButton.Visibility = DeleteStyleButton.Visibility =
            styles.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        StylesCard.Header = styles.IsEmpty ? "Create your first style" : "Saved styles";
        StylesCard.IsEnabled = !StyleStatus.IsOpen && StyleEditorHost.Child is null;
    }

    private void OnStylesCardSizeChanged(object sender, SizeChangedEventArgs e) =>
        StyleActions.Orientation = e.NewSize.Width < 540 ? Orientation.Vertical : Orientation.Horizontal;

    private void OnNewStyle(object sender, RoutedEventArgs e) => BeginStyleEdit(null);

    private void OnEditStyle(object sender, RoutedEventArgs e)
    {
        if (StylePicker.SelectedItem is ScreenshotLook style) BeginStyleEdit(style);
    }

    private void BeginStyleEdit(ScreenshotLook? style)
    {
        StylesCard.IsEnabled = false;
        StyleEditorHost.Child = new ScreenshotStyleEditor(_styles, style, selected =>
        {
            StyleEditorHost.Child = null;
            StyleEditorHost.Visibility = Visibility.Collapsed;
            RefreshStyles(selected);
            (style is null || _styles.Looks.IsEmpty ? NewStyleButton : EditStyleButton).Focus(FocusState.Programmatic);
        });
        StyleEditorHost.Visibility = Visibility.Visible;
    }

    private void OnDeleteStyleOpening(object sender, object e)
    {
        _deleting = StylePicker.SelectedItem as ScreenshotLook;
        ConfirmDeleteStyleButton.IsEnabled = _deleting is not null;
        DeleteStyleQuestion.Text = _deleting is null ? "This style is no longer available." : $"Delete “{_deleting.Name}”?";
    }

    private void OnCancelStyleDelete(object sender, RoutedEventArgs e) => DeleteStyleFlyout.Hide();

    private void OnConfirmStyleDelete(object sender, RoutedEventArgs e)
    {
        DeleteStyleFlyout.Hide();
        if (_deleting is { } style) TryStyleAction(() => _styles.Delete(style));
    }

    private void TryStyleAction(Action action)
    {
        try
        {
            action();
            StyleStatus.IsOpen = false;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            StyleStatus.Message = ex.Message;
            StyleStatus.IsOpen = true;
            StylesCard.IsEnabled = false;
        }
    }

    private void OnScreenshotOutputToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle)
        {
            return;
        }

        var requested = toggle.IsOn;
        bool actual;
        if (ReferenceEquals(toggle, SaveScreenshotToDiskToggle))
        {
            ViewModel.SaveScreenshotToDisk = requested;
            actual = ViewModel.SaveScreenshotToDisk;
        }
        else if (ReferenceEquals(toggle, CopyScreenshotToggle))
        {
            ViewModel.CopyScreenshotToClipboard = requested;
            actual = ViewModel.CopyScreenshotToClipboard;
        }
        else if (ReferenceEquals(toggle, ShowScreenshotEditorToggle))
        {
            ViewModel.ShowScreenshotEditor = requested;
            actual = ViewModel.ShowScreenshotEditor;
        }
        else
        {
            return;
        }

        ScreenshotOutputToggleFeedback.Reconcile(toggle, requested, actual, ScreenshotOutputStatus);
    }
}
