using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Services.Studio;
using TinyClips.App.Services.Support;
using TinyClips.App.Settings;
using TinyClips.App.Settings.Sections;
using TinyClips.App.ViewModels;
using TinyClips.App.ViewModels.ClipsLibrary;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Services.ClipsLibrary;
using TinyClips.Core.Studio;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.App;

/// <summary>
/// The Settings window shell: title bar, shared <see cref="SettingsViewModel"/>, the
/// <see cref="NavigationView"/>, and a single content host. Each section is a focused
/// <see cref="UserControl"/> under <c>Settings/Sections</c> that is constructed lazily on its
/// first navigation and cached afterwards, so only the section the user is looking at (starting
/// with General) is ever realized, and Analytics/Video-only service calls (capture history
/// refresh, microphone/webcam enumeration) only run once their section is first shown.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private const int MinimumWidthDip = 480;
    private const int MinimumHeightDip = 640;
    private const ulong MaximumTranscriptSizeInBytes = 1_000_000;

    private readonly Dictionary<SettingsSectionKind, UserControl> _sectionCache = new();
    private readonly WindowOpenTrace? _openTrace;
    private XamlRoot? _xamlRoot;
    private bool _closed;

    public SettingsViewModel ViewModel { get; }

    public SettingsWindow()
        : this(WindowOpenTrace.Start(WindowOpenKind.Settings))
    {
    }

    private SettingsWindow(WindowOpenTrace? openTrace)
    {
        _openTrace = openTrace;
        _openTrace?.Mark(WindowOpenMilestone.ConstructorEntered);
        using var construction = _openTrace?.Measure(WindowOpenPhase.ConstructorBody);
        using (_openTrace?.Measure(WindowOpenPhase.ServicesAndViewModel))
        {
            ViewModel = new SettingsViewModel(
                App.Services.GetRequiredService<ICaptureSettings>(),
                App.Services.GetRequiredService<IHotKeyService>(),
                App.Services.GetRequiredService<ILaunchAtLoginService>(),
                App.Services.GetRequiredService<IAudioDeviceService>(),
                App.Services.GetRequiredService<IWebcamDeviceEnumerator>(),
                App.Services.GetRequiredService<IClipStorageService>(),
                App.Services.GetRequiredService<IClipAnalyticsService>(),
                App.Services.GetRequiredService<IStudioProjectStore>(),
                App.Services.GetRequiredService<StudioProjectCleanupService>(),
                App.Services.GetRequiredService<StudioProjectTracker>(),
                App.Services.GetRequiredService<ScreenshotTemporaryCleanupService>().PurgeAsync)
            {
                StudioCaptionModelStore = App.Services.GetRequiredService<StudioCaptionModelStore>(),
            };
        }

        using (_openTrace?.Measure(WindowOpenPhase.Xaml))
        {
            InitializeComponent();
            Title = $"{BuildFlavor.DisplayName} Settings";
            WindowCaptureVisibility.Register(this);
        }

        SupportNavigationItem.Visibility = BuildFlavor.IsStoreBuild ? Visibility.Visible : Visibility.Collapsed;

        WindowOpenDiagnostics.Observe(this, RootGrid, _openTrace);
        using (_openTrace?.Measure(WindowOpenPhase.ChromeAndPlacement))
        {
            Activated += OnActivatedSetIcon;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
        }

        // Triggers OnSettingsNavigationSelectionChanged, which lazily constructs and shows the
        // General section — the only section realized at startup.
        SettingsNavigation.SelectedItem = GeneralNavigationItem;

        using (_openTrace?.Measure(WindowOpenPhase.ChromeAndPlacement))
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            UpdatePreferredMinimumSize(AppWindowPlacement.GetScaleForWindow(hwnd));
            AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, hwnd, 1200, 860);
        }

        using (_openTrace?.Measure(WindowOpenPhase.ThemeAndSubscriptions))
        {
            RootGrid.Loaded += OnRootGridLoaded;
            ApplyTheme();
            ViewModel.ThemeChanged += ApplyTheme;
            Activated += OnActivatedRefreshHotKeys;
            Closed += OnClosed;
        }
        _openTrace?.Mark(WindowOpenMilestone.ConstructorCompleted);
    }

    private void OnActivatedSetIcon(object sender, WindowActivatedEventArgs args)
    {
        Activated -= OnActivatedSetIcon;
        WindowIcon.Apply(AppWindow);
    }

    private void OnActivatedRefreshHotKeys(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            ViewModel.RefreshHotKeyDisplays();
            ViewModel.RefreshWarnAboutCloudSyncedFolders();
        }
    }

    private void OnRootGridLoaded(object sender, RoutedEventArgs args)
    {
        RootGrid.Loaded -= OnRootGridLoaded;
        _xamlRoot = RootGrid.XamlRoot;
        if (_xamlRoot is null)
        {
            return;
        }

        _xamlRoot.Changed += OnXamlRootChanged;
        UpdatePreferredMinimumSize(_xamlRoot.RasterizationScale);
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        UpdatePreferredMinimumSize(sender.RasterizationScale);
    }

    private void UpdatePreferredMinimumSize(double scale)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = AppWindowPlacement.DipToPixels(MinimumWidthDip, scale);
            presenter.PreferredMinimumHeight = AppWindowPlacement.DipToPixels(MinimumHeightDip, scale);
        }
    }

    private void OnSettingsNavigationDisplayModeChanged(
        NavigationView sender,
        NavigationViewDisplayModeChangedEventArgs args)
    {
        AppTitleBar.IsPaneToggleButtonVisible =
            args.DisplayMode is NavigationViewDisplayMode.Compact or NavigationViewDisplayMode.Minimal;
    }

    private void OnTitleBarPaneToggleRequested(TitleBar sender, object args)
    {
        SettingsNavigation.IsPaneOpen = !SettingsNavigation.IsPaneOpen;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        RootGrid.Loaded -= OnRootGridLoaded;
        if (_xamlRoot is not null)
        {
            _xamlRoot.Changed -= OnXamlRootChanged;
            _xamlRoot = null;
        }

        ViewModel.ThemeChanged -= ApplyTheme;
        Activated -= OnActivatedRefreshHotKeys;
        Closed -= OnClosed;

        foreach (var section in _sectionCache.Values)
        {
            if (section is ISettingsSectionLifecycle lifecycle)
            {
                lifecycle.NotifyWindowClosed();
            }
        }

        ViewModel.NotifyClosed();
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = ViewModel.ThemeIndex switch
        {
            1 => ElementTheme.Light,
            2 => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }

    /// <summary>Selects the navigation item for <paramref name="kind"/> (e.g. from the Library's gear button).</summary>
    public void NavigateTo(SettingsSectionKind kind, bool focusStyles = false, Guid? styleId = null, bool studioStyles = false)
    {
        var item = SettingsNavigation.MenuItems.Concat(SettingsNavigation.FooterMenuItems)
            .OfType<NavigationViewItem>()
            .FirstOrDefault(candidate => candidate.Tag is string tag && tag == kind.ToString());
        if (item is not null)
        {
            SettingsNavigation.SelectedItem = item;
            // SelectionChanged need not fire when Styles is already selected. Reuse its
            // cached control (including any unfinished style draft) in either case.
            if (focusStyles && kind == SettingsSectionKind.Styles)
            {
                var styles = (StylesSettingsSection)GetOrCreateSection(kind);
                if (studioStyles)
                    styles.RequestStudioStylesFocus(styleId);
                else
                    styles.RequestScreenshotStylesFocus(styleId);
            }
        }
    }

    private void OnSettingsNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string sectionTag } &&
            Enum.TryParse<SettingsSectionKind>(sectionTag, out var kind))
        {
            SectionHost.Content = GetOrCreateSection(kind);
        }
    }

    private UserControl GetOrCreateSection(SettingsSectionKind kind)
    {
        if (_sectionCache.TryGetValue(kind, out var existing))
        {
            return existing;
        }

        using var realization = _openTrace?.Measure(WindowOpenPhase.SettingsSection);
        UserControl section = kind switch
        {
            SettingsSectionKind.General => new GeneralSettingsSection(ViewModel),
            SettingsSectionKind.CaptureBehavior => new CaptureBehaviorSettingsSection(ViewModel),
            SettingsSectionKind.FilesAndSaving => CreateFilesAndSavingSection(),
            SettingsSectionKind.AgentControl => new AgentControlSettingsSection(
                new AgentControlSettingsViewModel(((App)Application.Current).AgentControl)),
            SettingsSectionKind.Analytics => new AnalyticsSettingsSection(
                ViewModel,
                WinRT.Interop.WindowNative.GetWindowHandle(this)),
            SettingsSectionKind.Screenshot => new ScreenshotSettingsSection(ViewModel),
            SettingsSectionKind.Video => new VideoSettingsSection(ViewModel),
            SettingsSectionKind.Studio => new StudioSettingsSection(ViewModel),
            SettingsSectionKind.Styles => new StylesSettingsSection(
                ViewModel,
                () => WinRT.Interop.WindowNative.GetWindowHandle(this)),
            SettingsSectionKind.Gif => new GifSettingsSection(ViewModel),
            SettingsSectionKind.MouseClicks => new MouseClicksSettingsSection(ViewModel),
            SettingsSectionKind.Teleprompter => CreateTeleprompterSection(),
            SettingsSectionKind.Hotkeys => new HotkeysSettingsSection(ViewModel),
            SettingsSectionKind.ClipsLibrary => new ClipsLibrarySettingsSection(
                new ClipsLibrarySettingsViewModel(App.Services.GetRequiredService<IClipsLibrarySettings>(), ViewModel.NotifyClipsLibrarySettingsChanged)),
            SettingsSectionKind.Support => new SupportSettingsSection(
                new SupportSettingsViewModel(new MicrosoftStoreSupporterStore(WinRT.Interop.WindowNative.GetWindowHandle(this)))),
            SettingsSectionKind.About => new AboutSettingsSection(ViewModel),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, message: null),
        };

        _sectionCache[kind] = section;
        return section;
    }

    private FilesAndSavingSettingsSection CreateFilesAndSavingSection()
    {
        var section = new FilesAndSavingSettingsSection(ViewModel);
        section.BrowseSaveDirectoryRequested += OnBrowseSaveDirectoryRequested;
        section.ChooseStudioProjectFolderRequested += OnChooseStudioProjectFolderRequested;
        return section;
    }

    private async void OnChooseStudioProjectFolderRequested(object? sender, EventArgs e)
    {
        while (!_closed)
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (_closed || folder is null)
            {
                return;
            }

            var confirmed = await ConfirmCloudFolderAsync(folder.Path, CloudFolderSaveKind.Project);
            if (confirmed is null)
            {
                return;
            }

            if (confirmed == true)
            {
                ViewModel.StudioProjectFolder = folder.Path;
                return;
            }
        }
    }

    /// <summary>
    /// True when <paramref name="folder"/> may be used, false when another is to be chosen, and
    /// null when the warning could not be shown (Settings closed or another dialog is open).
    /// </summary>
    private async Task<bool?> ConfirmCloudFolderAsync(string folder, CloudFolderSaveKind kind)
    {
        // Studio may have turned the warning off while Settings stayed open.
        ViewModel.RefreshWarnAboutCloudSyncedFolders();
        var confirmed = await CloudFolderWarning.ConfirmAsync(
            ViewModel.WarnAboutCloudSyncedFolders,
            () => ViewModel.WarnAboutCloudSyncedFolders = false,
            folder,
            kind,
            dialog =>
            {
                // The folder is checked off the UI thread, so Settings may have closed or
                // opened another dialog meanwhile. The callers are async void: never throw.
                if (_closed)
                {
                    return Task.FromResult<ContentDialogResult?>(null);
                }

                dialog.RequestedTheme = (Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;
                return SettingsDialog.TryShowAsync(dialog, RootGrid.XamlRoot);
            });
        return _closed ? null : confirmed;
    }

    private TeleprompterSettingsSection CreateTeleprompterSection()
    {
        var section = new TeleprompterSettingsSection(ViewModel);
        section.LoadTranscriptRequested += OnLoadTranscriptRequested;
        return section;
    }

    // The folder picker must be owned by this window (it needs an HWND via
    // WinRT.Interop.WindowNative), so FilesAndSavingSettingsSection only raises a request event and this
    // shell shows the picker on its behalf.
    private async void OnBrowseSaveDirectoryRequested(CaptureType type)
    {
        while (!_closed)
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = type == CaptureType.Screenshot
                    ? PickerLocationId.PicturesLibrary
                    : PickerLocationId.VideosLibrary,
            };
            picker.FileTypeFilter.Add("*");

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (_closed || folder is null)
            {
                return;
            }

            var confirmed = await ConfirmCloudFolderAsync(folder.Path, CloudFolderSaveKind.Captures);
            if (confirmed is null)
            {
                return;
            }

            if (confirmed == false)
            {
                continue;
            }

            switch (type)
            {
                case CaptureType.Screenshot:
                    ViewModel.ScreenshotSaveDirectory = folder.Path;
                    break;
                case CaptureType.Video:
                    ViewModel.VideoSaveDirectory = folder.Path;
                    break;
                case CaptureType.Gif:
                    ViewModel.GifSaveDirectory = folder.Path;
                    break;
            }

            return;
        }
    }

    private async void OnLoadTranscriptRequested(object? sender, EventArgs e)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".txt");
        picker.FileTypeFilter.Add(".md");
        picker.FileTypeFilter.Add(".csv");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        try
        {
            var file = await picker.PickSingleFileAsync();
            if (_closed || file is null)
            {
                return;
            }

            var properties = await file.GetBasicPropertiesAsync();
            if (_closed)
            {
                return;
            }

            if (properties.Size > MaximumTranscriptSizeInBytes)
            {
                await ShowTranscriptLoadErrorAsync("The selected transcript is larger than 1 MB.");
                return;
            }

            var transcript = await FileIO.ReadTextAsync(file);
            if (!_closed)
            {
                ViewModel.ImportTeleprompterTranscript(transcript);
            }
        }
        catch (Exception)
        {
            await ShowTranscriptLoadErrorAsync(
                "The selected file could not be loaded. Choose a plain-text file that is 1 MB or smaller.");
        }
    }

    private async Task ShowTranscriptLoadErrorAsync(string message)
    {
        if (_closed)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            CloseButtonText = "Close",
            Content = message,
            DefaultButton = ContentDialogButton.Close,
            Title = "Unable to load transcript",
        };

        // Shown after a file picker and a file read, so another dialog may have opened in the
        // meantime. This is also called from a catch block of an async void handler, so it
        // must not throw.
        if (await SettingsDialog.TryShowAsync(dialog, RootGrid.XamlRoot) is null)
        {
            App.ShowMessageNotification($"The transcript was not loaded. {message}");
        }
    }
}
