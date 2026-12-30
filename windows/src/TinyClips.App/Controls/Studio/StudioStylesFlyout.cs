using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using TinyClips.App.Settings.Sections;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using Windows.System;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The flyout of the header's Styles button, laid out as the screenshot editor's is: the saved styles
/// with a small picture each, where one click applies a style as one undo step, a way to apply only some
/// of its sections, saving this project's look as a style, and a way into Settings to manage styles.
/// </summary>
internal sealed class StudioStylesFlyout : IDisposable
{
    private const double FlyoutWidth = 320;

    private readonly DropDownButton _button;
    private readonly StudioViewModel _viewModel;
    private readonly StudioStyleCatalog? _catalog;
    private readonly Action<Guid?> _manageStyles;
    private readonly Flyout _flyout = new() { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly Border _host = new();
    private string? _status;
    private bool _isSaving;
    private bool _isDisposed;

    /// <param name="button">The Styles button. It opens this flyout.</param>
    /// <param name="viewModel">The editor whose project the styles are applied to.</param>
    /// <param name="manageStyles">Opens the Styles page of Settings, with the id of the style in use or null.</param>
    internal StudioStylesFlyout(DropDownButton button, StudioViewModel viewModel, Action<Guid?> manageStyles)
    {
        _button = button;
        _viewModel = viewModel;
        _manageStyles = manageStyles;
        _catalog = viewModel.StyleCatalog;
        _flyout.Content = _host;
        _flyout.Opening += OnOpening;
        _flyout.Closed += OnClosed;
        _button.Flyout = _flyout;
        if (_catalog is not null)
        {
            _catalog.Changed += OnCatalogChanged;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        if (_catalog is not null)
        {
            _catalog.Changed -= OnCatalogChanged;
        }

        _flyout.Opening -= OnOpening;
        _flyout.Closed -= OnClosed;
        _flyout.Hide();
        _host.Child = null;
    }

    private void OnOpening(object? sender, object e)
    {
        _catalog?.Reload();
        _status = null;
        _isSaving = false;
        ShowMain();
    }

    private void OnClosed(object? sender, object e) => _host.Child = null;

    private void OnCatalogChanged(object? sender, EventArgs e) =>
        _button.DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed)
            {
                return;
            }

            _viewModel.RaiseStylesChanged();
            if (_flyout.IsOpen && !_isSaving)
            {
                ShowMain();
            }
        });

    private void ShowMain()
    {
        var catalog = _catalog;
        var usable = catalog is not null && _viewModel.CanUseStyles;
        var styles = _viewModel.SavedStyles;
        var state = _viewModel.StyleStatus;
        var defaultId = _viewModel.DefaultStyleId;

        var panel = new StackPanel { Width = FlyoutWidth, Spacing = 10 };
        panel.Children.Add(Heading(AppText.Get("StudioStyles.Text")));

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Caption(Hint(usable)));

        if (styles.Count == 0)
        {
            body.Children.Add(Caption(AppText.Get("MarkUIEmptyStyles")));
        }
        else
        {
            var list = new StackPanel { Padding = new Thickness(0, 0, 12, 0), Spacing = 2 };
            AutomationProperties.SetAutomationId(list, "StudioStylePicker");
            AutomationProperties.SetName(list, AppText.Get("MarkUISavedStyles"));
            foreach (var style in styles)
            {
                list.Children.Add(BuildRow(style, state, defaultId, usable));
            }

            body.Children.Add(new ScrollViewer
            {
                MaxHeight = 220,
                HorizontalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = list,
            });
            body.Children.Add(BuildChooser(styles, state, usable));
        }

        if (!string.IsNullOrEmpty(_status))
        {
            var status = Caption(_status);
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            body.Children.Add(status);
        }

        var save = new Button
        {
            Content = AppText.Get("MarkUISaveLookButton"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = usable && catalog?.LoadError is null,
        };
        AutomationProperties.SetAutomationId(save, "StudioStyleSaveCurrent");
        save.Click += (_, _) => ShowSave();
        body.Children.Add(save);

        body.Children.Add(new Rectangle { Height = 1, Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] });

        var manage = new Button { Content = AppText.Get("EditorManageButton.Content"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(manage, "StudioManageStyles");
        manage.Click += (_, _) =>
        {
            _flyout.Hide();
            _manageStyles(state.Style?.Id);
        };
        body.Children.Add(manage);
        panel.Children.Add(body);

        if (catalog?.LoadError is { } error)
        {
            var failure = new TextBlock
            {
                Text = LoadMessage(error),
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            };
            AutomationProperties.SetLiveSetting(failure, AutomationLiveSetting.Assertive);
            panel.Children.Add(failure);
        }

        _host.Child = panel;
    }

    private string Hint(bool usable)
    {
        if (!usable)
        {
            return AppText.Get("StudioStylesBusy");
        }

        var messages = new List<string> { AppText.Get("MarkUIStyleHint") };
        if (_viewModel.HasImageBackground)
        {
            messages.Add(AppText.Get("MarkUIKeepImage"));
        }

        if (_viewModel.IsMultiClipProject)
        {
            messages.Add(AppText.Get("MarkUIClipScope"));
        }

        return string.Join(" ", messages);
    }

    private Button BuildRow(StudioSavedStyle style, StudioStyleStatus state, Guid? defaultId, bool usable)
    {
        var selected = state.Style?.Id == style.Id;
        var modified = selected && state.IsModified;
        var isDefault = style.Id == defaultId;

        var sample = new StudioStyleSample { Width = 88, Height = 50, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(sample, AccessibilityView.Raw);
        sample.Show(style.Style);

        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = style.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        if (modified)
        {
            label.Children.Add(RowCaption(AppText.Get("StudioStyleModified.Text")));
        }

        if (isDefault)
        {
            label.Children.Add(RowCaption(AppText.Get("MarkUIDefaultStyle")));
        }

        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(sample);
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        if (selected)
        {
            var check = new FontIcon { Glyph = "\uE73E", FontSize = 14 };
            Grid.SetColumn(check, 2);
            content.Children.Add(check);
        }

        var row = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6),
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = content,
            IsEnabled = usable,
        };
        AutomationProperties.SetAutomationId(row, $"StudioStyle_{style.IdText}");
        var name = modified ? AppText.Format("MarkUISelectedModified", style.Name)
            : selected ? AppText.Format("MarkUISelectedStyle", style.Name) : style.Name;
        AutomationProperties.SetName(row, isDefault ? AppText.Format("MarkUIDefaultStyleName", name) : name);
        ToolTipService.SetToolTip(row, string.IsNullOrWhiteSpace(style.Description) ? style.Name : AppText.Format("AgentPrefScopeName", style.Name, style.Description));
        row.Click += (_, _) => Apply(style, StudioStyleChanges.DefaultSelection(_viewModel.PreviewStyle(style)));
        if (selected)
        {
            row.Loaded += (_, _) => row.StartBringIntoView();
        }

        return row;
    }

    // A click applies the sections that are on by default: not the Frame, and not a background
    // image's Background. The expander applies exactly the toggles it shows.
    private Expander BuildChooser(IReadOnlyList<StudioSavedStyle> styles, StudioStyleStatus state, bool usable)
    {
        var picker = new ComboBox { Header = AppText.Get("InspectorStyleLabel.Text"), HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = usable };
        AutomationProperties.SetName(picker, AppText.Get("MarkUIChooseStyle"));
        AutomationProperties.SetAutomationId(picker, "StudioStyleChooserPicker");
        foreach (var style in styles)
        {
            picker.Items.Add(style.Name);
        }

        var details = new StackPanel { Spacing = 8 };
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex is >= 0 and var index && index < styles.Count)
            {
                ShowSections(details, styles[index], usable);
            }
        };
        var start = state.Style is { } active ? styles.ToList().FindIndex(style => style.Id == active.Id) : -1;
        picker.SelectedIndex = start >= 0 ? start : 0;

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(picker);
        content.Children.Add(details);
        var chooser = new Expander
        {
            Header = AppText.Get("MarkUIChooseSections"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = false,
            Content = content,
        };
        AutomationProperties.SetAutomationId(chooser, "StudioStyleChooser");
        return chooser;
    }

    private void ShowSections(StackPanel details, StudioSavedStyle chosen, bool usable)
    {
        details.Children.Clear();
        var toggles = new List<(CheckBox Box, StudioStyleSection Section)>();
        foreach (var row in _viewModel.PreviewStyle(chosen))
        {
            var title = row.Section switch
            {
                StudioStyleSection.Background => AppText.Get("EditorBackground"),
                StudioStyleSection.Frame => AppText.Get("InspectorAnnotationAttachFrame.Content"),
                StudioStyleSection.Screen => AppText.Get("SavedStyleScreenCard"),
                StudioStyleSection.Camera => AppText.Get("DeviceSetupCamera.Text"),
                StudioStyleSection.Marks => AppText.Get("SavedStyleMarks"),
                StudioStyleSection.Clicks => AppText.Get("InspectorClickRingsCheckBox.Content"),
                StudioStyleSection.Pointer => AppText.Get("InspectorPointerLabel.Text"),
                StudioStyleSection.Captions => AppText.Get("SavedStyleCaptions"),
                _ => row.Title,
            };
            var summary = row.Skipped is not null ? AppText.Get("MarkUISkipped")
                : row.Differs ? AppText.Get("MarkUIWillChange") : AppText.Get("MarkUIMatches");
            var box = new CheckBox
            {
                Content = new TextBlock { Text = AppText.Format("AgentPrefScopeName", title, summary), TextWrapping = TextWrapping.Wrap },
                IsEnabled = usable && row.Differs,
                IsChecked = row.Differs && row.IsOnByDefault,
            };
            AutomationProperties.SetName(box, AppText.Format("PickerAccessibleDetails", title, summary));
            AutomationProperties.SetAutomationId(box, "StudioStyleSection" + row.Section);
            toggles.Add((box, row.Section));
            details.Children.Add(box);
        }

        var apply = new Button { Content = AppText.Get("StudioCanvasApply.Content"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(apply, "StudioStyleApply");
        AutomationProperties.SetName(apply, AppText.Format("MarkUIApplyStyleName", chosen.Name));
        void Refresh() => apply.IsEnabled = toggles.Any(toggle => toggle.Box.IsEnabled && toggle.Box.IsChecked == true);
        foreach (var (box, _) in toggles)
        {
            box.Checked += (_, _) => Refresh();
            box.Unchecked += (_, _) => Refresh();
        }

        Refresh();
        apply.Click += (_, _) => Apply(
            chosen,
            toggles.Where(toggle => toggle.Box.IsEnabled && toggle.Box.IsChecked == true).Select(toggle => toggle.Section).ToArray());
        details.Children.Add(apply);
    }

    private void Apply(StudioSavedStyle style, IReadOnlyList<StudioStyleSection> sections)
    {
        if (!_viewModel.CanUseStyles)
        {
            return;
        }

        // Closed first: the edit changes the window, and the focus has to be back on the button by then.
        _flyout.Hide();
        _viewModel.ApplyStyle(style, sections);
    }

    // Core reports both read failures as Unreadable and only exposes the invariant message on load.
    private static string LoadMessage(string error) =>
        error == "Saved Studio styles were made by a newer version of Tiny Clips. The file was not changed."
            ? AppText.Get("MarkUINewerStyles") : AppText.Get("MarkUIUnreadableStyles");

    private void ShowSave()
    {
        _isSaving = true;
        var name = new TextBox { Header = AppText.Get("SavedStyleNameBox.Header"), MaxLength = StudioStyleFile.MaxNameLength };
        name.Text = StudioStyleDraft.SuggestName(AppText.Get("MarkUIMyStyle"), _viewModel.SavedStyles.Select(style => style.Name));
        AutomationProperties.SetName(name, AppText.Get("SavedStyleNameBox.Header"));
        AutomationProperties.SetAutomationId(name, "StudioStyleSaveName");
        var error = Caption(string.Empty);
        error.Visibility = Visibility.Collapsed;
        error.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        var save = new Button { Content = AppText.Get("SavedStyleSave.Content"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(save, "StudioStyleSaveConfirm");
        var cancel = new Button { Content = AppText.Get("StudioCancel.Content") };
        AutomationProperties.SetAutomationId(cancel, "StudioStyleSaveCancel");

        void Commit()
        {
            var trimmed = name.Text.Trim();
            if (StudioStyleFile.NameProblem(trimmed) is not null)
            {
                Fail(trimmed.Length == 0 ? AppText.Get("MarkUINameRequired")
                    : trimmed.Any(char.IsControl) ? AppText.Get("MarkUINameSingleLine")
                    : AppText.Format("MarkUINameTooLong", StudioStyleFile.MaxNameLength));
                return;
            }

            try
            {
                var saved = _viewModel.SaveCurrentAsStyle(trimmed);
                _status = saved is null ? AppText.Get("MarkUISaveFailed") : AppText.Format("MarkUISavedName", saved.Name);
                Back();
            }
            catch (StudioStyleCatalogException ex)
            {
                Fail(ex.Error switch
                {
                    StudioStyleCatalogError.NameInUse => AppText.Format("SavedStyleNameExists", trimmed),
                    StudioStyleCatalogError.Changed or StudioStyleCatalogError.NotFound => AppText.Get("MarkUIStylesChanged"),
                    StudioStyleCatalogError.Unreadable => LoadMessage(ex.Message),
                    StudioStyleCatalogError.Unwritable => AppText.Get("MarkUIUnwritableStyles"),
                    StudioStyleCatalogError.Invalid => AppText.Get("SavedStyleStudioName"),
                    _ => AppText.Get("MarkUISaveFailed"),
                });
            }
        }

        void Fail(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
            (FrameworkElementAutomationPeer.FromElement(error) ?? FrameworkElementAutomationPeer.CreatePeerForElement(error))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            name.Focus(FocusState.Programmatic);
        }

        void Back()
        {
            _isSaving = false;
            ShowMain();
        }

        save.Click += (_, _) => Commit();
        cancel.Click += (_, _) =>
        {
            _status = null;
            Back();
        };
        name.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                Commit();
            }
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Width = FlyoutWidth, Spacing = 10 };
        panel.Children.Add(Heading(AppText.Get("MarkUISaveLook")));
        panel.Children.Add(Caption(AppText.Get("MarkUISaveLookHint")));
        panel.Children.Add(name);
        panel.Children.Add(error);
        panel.Children.Add(buttons);
        _host.Child = panel;
        name.Focus(FocusState.Programmatic);
        name.SelectAll();
    }

    private static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(block, AutomationHeadingLevel.Level2);
        return block;
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock RowCaption(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
}
