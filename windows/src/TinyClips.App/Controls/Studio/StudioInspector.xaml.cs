using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TinyClips.App.Models.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using static TinyClips.Core.Editing.StrokeGradients;
using ShapeIcon = TinyClips.App.ScreenshotEditor.ShapeIcon;
using ShapeKind = TinyClips.Core.Editing.ShapeKind;
using ShapeOptions = TinyClips.Core.Editing.ShapeOptions;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The right-hand side of the Studio window: a rail of the panels a recording has, on the outer
/// edge, and next to it the one panel that is on show, under its name. Scene, Background, Screen
/// and Camera are how the picture looks; Zoom, Cut and Speed what is edited along the timeline;
/// Audio and Project the rest. The Scene and the Camera panel follow the scene the playhead is
/// in, and the Zoom, Cut and Speed panel the selected zoom, cut or speed change.
/// </summary>
/// <remarks>
/// Which panel is on show is the editor's to say (<see cref="StudioViewModel.InspectorPanel"/>):
/// the rail asks for one, and so does taking hold of something a panel edits. This control shows
/// that panel and marks it on the rail.
/// </remarks>
public sealed partial class StudioInspector : UserControl
{
    // Two groups of the rail are this far apart, and the line between them is in the middle of it.
    private const double RailGroupGap = 7;
    private const double RailLineInset = 12;

    private readonly List<StudioInspectorPanel> _railPanels = [];
    private readonly List<ListViewItem> _railItems = [];
    private readonly List<ListViewItem> _railGroupStarts = [];
    private bool? _railHasCamera;
    private StudioInspectorPanel? _shownPanel;
    private bool _isSyncingRail;
    private bool _isSyncingCaptionList;
    private IReadOnlyList<StudioCaptionRow>? _captionListRows;
    private bool _isSyncingSwatches;
    private bool _isSyncingAnnotations;

    /// <summary>Where the Audio panel leaves room for the progress of an audio import.</summary>
    internal FrameworkElement AudioImportPlaceholder => AudioImportSlot;

    public StudioInspector(StudioViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        StudioGlyphRow.Attach(ZoomAddRow);
        StudioNarrationFlyout.Attach(InspectorNarrationButton, viewModel);
        ConfigureSilenceTimes();

        foreach (var layout in Enum.GetValues<StudioLayout>())
        {
            var label = layout switch
            {
                StudioLayout.Screen => AppText.Get("InspectorAnnotationAttachScreen.Content"),
                StudioLayout.Bubble => AppText.Get("MarkUIBubble"),
                StudioLayout.SideBySide => AppText.Get("PlanUISideBySide"),
                _ => AppText.Get("DeviceSetupCamera.Text"),
            };
            AddPictureChoice(LayoutChoice, label, $"StudioLayout{layout}", LayoutGlyph(layout));
        }

        foreach (var shape in Enum.GetValues<StudioCameraShape>())
        {
            var name = shape switch
            {
                StudioCameraShape.Circle => AppText.Get("VidPrefCircle.Content"),
                StudioCameraShape.RoundedRectangle => AppText.Get("VidPrefRounded.Content"),
                StudioCameraShape.Squircle => AppText.Get("SavedStyleSquircle"),
                _ => AppText.Get("VidPrefRectangle.Content"),
            };
            AddPictureChoice(ShapeChoice, name, $"StudioCameraShape_{shape}", ShapeGlyph(shape));
        }

        LayoutChoice.SizeChanged += (_, e) => FitPictureChoices(LayoutChoice, e.NewSize.Width);
        ShapeChoice.SizeChanged += (_, e) => FitPictureChoices(ShapeChoice, e.NewSize.Width);

        foreach (var anchor in Enum.GetValues<StudioAnchor>())
        {
            PositionChoice.Items.Add(anchor switch
            {
                StudioAnchor.TopLeft => AppText.Get("VidPrefTopLeft.Content"),
                StudioAnchor.TopRight => AppText.Get("VidPrefTopRight.Content"),
                StudioAnchor.BottomLeft => AppText.Get("VidPrefBottomLeft.Content"),
                _ => AppText.Get("VidPrefBottomRight.Content"),
            });
        }

        foreach (var cutout in Enum.GetValues<StudioCameraCutout>())
        {
            var label = cutout switch
            {
                StudioCameraCutout.Blur => AppText.Get("InspectorAnnotationRedactStyleBlur.Content"),
                StudioCameraCutout.Remove => AppText.Get("LibraryRemove"),
                _ => AppText.Get("MarkUIKeep"),
            };
            var choice = CreateChoice(label, $"StudioCameraCutout_{cutout}");
            if (cutout == StudioCameraCutout.Remove)
            {
                // What the note under the choice says once this is chosen, said before it is.
                AutomationProperties.SetHelpText(choice, CutoutRemovedNote.Text);
            }

            CutoutChoice.Items.Add(choice);
        }

        AddSwatches(SolidSwatches, StudioSwatch.Solid);
        AddSwatches(GradientSwatches, StudioSwatch.Gradient);
        AddCaptionLooks();
        AddClickStyles();
        AnnotationFillColorPicker.GradientChanged += (_, preset) => ViewModel.SetAnnotationStyle(preset.StudioStyle());
        AnnotationFillColorPicker.CustomGradientChanged += (_, gradient) => ViewModel.SetAnnotationStrokeGradient(gradient);
        AnnotationShapeFillColorPicker.GradientChanged += (_, preset) => ViewModel.SetAnnotationFillGradient(preset.Expand());
        AnnotationShapeFillColorPicker.CustomGradientChanged += (_, gradient) => ViewModel.SetAnnotationFillGradient(gradient);
        AddShapeChoices();
        AddTextChoices();
        AddPointerChoices();
        CaptionsHeaderIcon.Glyph = StudioInspectorPanels.GetGlyph(StudioInspectorPanel.Captions);
        CaptionRetryButton.Content = AppText.Get("MarkUIAnotherModel");
        StudioGlyphRow.Attach(CaptionEditRow);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void AddShapeChoices()
    {
        foreach (var kind in StudioAnnotationKinds.Shapes)
        {
            if (StudioAnnotationKinds.ToShapeKind(kind) is not { } shape)
            {
                continue;
            }

            var name = AnnotationKindName(kind);
            var item = new MenuFlyoutItem
            {
                Text = name,
                Icon = ShapeIcon.Create(shape, ShapeOptions.Default, 16),
                KeyboardAcceleratorTextOverride = shape switch
                {
                    ShapeKind.Rectangle => "H",
                    ShapeKind.Ellipse => "E",
                    _ => string.Empty,
                },
            };
            AutomationProperties.SetAutomationId(item, $"StudioAdd{shape}Button");
            AutomationProperties.SetName(item, shape switch
            {
                ShapeKind.Rectangle => AppText.Get("MarkUIAddRect"),
                ShapeKind.Ellipse => AppText.Get("MarkUIAddEllipse"),
                ShapeKind.Star => AppText.Get("MarkUIAddStar"),
                ShapeKind.Triangle => AppText.Get("MarkUIAddTriangle"),
                ShapeKind.Diamond => AppText.Get("MarkUIAddDiamond"),
                ShapeKind.Polygon => AppText.Get("MarkUIAddPolygon"),
                ShapeKind.Heart => AppText.Get("MarkUIAddHeart"),
                ShapeKind.Checkmark => AppText.Get("MarkUIAddCheck"),
                ShapeKind.XMark => AppText.Get("MarkUIAddX"),
                _ => name,
            });
            item.Click += (_, _) => ViewModel.AddShapeAtPlayhead(kind);
            AddShapeMenu.Items.Add(item);
        }
    }

    // Text and a callout are one tool. The menu offers the two kinds, as the shapes offer theirs.
    private void AddTextChoices()
    {
        AddTextChoice(AppText.Get("InspectorTextLabel.Text"), AppText.Get("ShotToolsAddText"), "StudioAddPlainTextButton", StudioGlyphs.AddText, "T", () => ViewModel.AddTextAtPlayhead());
        AddTextChoice(AppText.Get("ShotToolsCalloutLabel.Text"), AppText.Get("MarkUIAddCallout"), "StudioAddCalloutButton", StudioGlyphs.AddCallout, "C", () => ViewModel.AddCalloutAtPlayhead());
    }

    private void AddTextChoice(string text, string name, string id, string glyph, string key, Action add)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
            KeyboardAcceleratorTextOverride = key,
        };
        AutomationProperties.SetAutomationId(item, id);
        AutomationProperties.SetName(item, name);
        item.Click += (_, _) => add();
        AddTextMenu.Items.Add(item);
    }

    // The mouse pointer is offered in the cursors the screenshot editor has, each drawn from the same outline.
    private void AddPointerChoices()
    {
        foreach (var style in Enum.GetValues<StudioPointerStyle>())
        {
            var (name, action) = style switch
            {
                StudioPointerStyle.Hand => (AppText.Get("InspectorAnnotationPointerStyleHand.Content"), AppText.Get("MarkUIAddHandPointer")),
                StudioPointerStyle.Text => (AppText.Get("MarkUITextCursor"), AppText.Get("MarkUIAddCursor")),
                _ => (AppText.Get("InspectorAnnotationPointerStyleArrow.Content"), AppText.Get("MarkUIAddArrowPointer")),
            };
            var item = new MenuFlyoutItem { Text = name, Icon = CreatePointerIcon(style) };
            AutomationProperties.SetAutomationId(item, $"StudioAddPointer{style}Button");
            AutomationProperties.SetName(item, action);
            item.Click += (_, _) => ViewModel.AddPointerAtPlayhead(style);
            AddPointerMenu.Items.Add(item);
        }
    }

    private static PathIcon CreatePointerIcon(StudioPointerStyle style)
    {
        const double side = 16;
        var origin = StudioAnnotationGeometry.GetPointerSquare(new StudioPoint(0, 0), style, side);
        var outline = StudioAnnotationGeometry.GetPointerOutline(new StudioPoint(0, 0), style, side);
        var figure = new PathFigure
        {
            StartPoint = new Point(outline[0].X - origin.X, outline[0].Y - origin.Y),
            IsClosed = true,
        };
        for (var i = 1; i < outline.Length; i++)
        {
            figure.Segments.Add(new LineSegment { Point = new Point(outline[i].X - origin.X, outline[i].Y - origin.Y) });
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new PathIcon { Data = geometry };
    }

    private static bool s_isAnnotationAdvancedExpanded;
    private bool _isSyncingAnnotationChips;
    private readonly List<ToggleButton> _annotationStyleChips = [];
    private readonly List<ToggleButton> _annotationEmojiChoices = [];

    public StudioViewModel ViewModel { get; }

    private void SyncGallerySelection() =>
        BackgroundGallery.SetSelectedFileName(ViewModel.IsImageBackground ? System.IO.Path.GetFileName(ViewModel.BackgroundImagePath) : null);

    private void OnCustomBackgroundImageRequested(object? sender, EventArgs e)
    {
        ViewModel.ChooseBackgroundImage();
        SyncGallerySelection();
    }

    private async void OnGalleryImageChosen(object? sender, Models.BackgroundGalleryItem item)
    {
        if (!ViewModel.IsEditable) return;
        try
        {
            await ViewModel.ImportBackgroundImageAsync(item.ImagePath);
        }
        finally
        {
            SyncGallerySelection();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.AnnotationCopied += OnAnnotationCopied;
        SyncSwatches();
        SyncBackgroundImagePreview();
        SyncGallerySelection();
        FocusPad.Update(ViewModel.ZoomPad);
        // The project may have loaded before this subscribed, so the list is filled here too.
        SyncCaptionList();
        SyncCaptionStates();
        SyncAudio();
        SyncPanels();
        BuildAnnotationStyleChips();
        BuildAnnotationEmojiChoices();
        AnnotationFillColorPicker.ColorNamer = NameAnnotationColor;
        AnnotationTextColorPicker.ColorNamer = NameAnnotationColor;
        AnnotationShapeFillColorPicker.ColorNamer = NameAnnotationColor;
        SyncAnnotationLayers();
        SyncAnnotationText();
        SyncAnnotationEmoji();
        SyncAnnotationStyleChips();
        AnnotationAdvancedGroup.IsExpanded = s_isAnnotationAdvancedExpanded;
    }

    // Native segmented choices can outlive the window. Their x:Bind callbacks cache the model.
    internal void Detach() => Bindings.StopTracking();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.AnnotationCopied -= OnAnnotationCopied;
    }

    // Ctrl+C copies through the model too, so both show it on the Copy button. Its status is announced.
    private void OnAnnotationCopied(object? sender, EventArgs e) =>
        CopyFeedback.Show(CopyAnnotationButton, announce: false);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(StudioViewModel.BackgroundImagePath) or nameof(StudioViewModel.IsImageBackground))
        {
            SyncGallerySelection();
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StudioViewModel.BackgroundPresetId))
        {
            SyncSwatches();
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StudioViewModel.BackgroundImagePath))
        {
            SyncBackgroundImagePreview();
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StudioViewModel.ZoomPad))
        {
            FocusPad.Update(ViewModel.ZoomPad);
        }

        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(StudioViewModel.AnnotationStyleIndex) or nameof(StudioViewModel.HasCustomAnnotationColors) or nameof(StudioViewModel.HasAnnotationTextColor) or nameof(StudioViewModel.AnnotationChipGlyph))
        {
            SyncAnnotationStyleChips();
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StudioViewModel.ClickRingColor))
        {
            SyncClickStyleColors();
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(StudioViewModel.SelectedCaptionRow) or nameof(StudioViewModel.CaptionRows))
        {
            SyncCaptionList();
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(StudioViewModel.CaptionNoticeKind) or nameof(StudioViewModel.HasCaptions))
        {
            SyncCaptionStates();
        }

        if (e.PropertyName == nameof(StudioViewModel.CurrentCaptionRow))
        {
            KeepCurrentCaptionInView();
        }

        if (string.IsNullOrEmpty(e.PropertyName))
        {
            SyncPanels();
            SyncAudio();
            SyncAnnotationLayers();
            SyncAnnotationText();
            SyncAnnotationEmoji();
        }
        else if (e.PropertyName == nameof(StudioViewModel.SelectedAnnotationIndex))
        {
            SyncAnnotationLayers();
            SyncAnnotationText();
            SyncAnnotationEmoji();
        }
        else if (e.PropertyName == nameof(StudioViewModel.AnnotationEmoji))
        {
            SyncAnnotationEmoji();
        }
        else if (e.PropertyName == nameof(StudioViewModel.InspectorPanel))
        {
            ShowPanel(ViewModel.InspectorPanel);
        }
        else if (e.PropertyName is nameof(StudioViewModel.IsScreenCropOpen) or nameof(StudioViewModel.IsCameraCropOpen))
        {
            SyncCropGroups();
        }
    }

    private void OnFocusPadRequested(object? sender, StudioFocusPadPoint e) => ViewModel.SetZoomFocusOnPad(e.X, e.Y);

    // The Captions panel

    // Setting a list's items lets go of its selection, and which of the two a binding does first
    // is not promised, so the two are set here in that order. Nothing the user did is read back.
    private void SyncCaptionList()
    {
        _isSyncingCaptionList = true;
        try
        {
            var rows = ViewModel.CaptionRows;
            if (!ReferenceEquals(_captionListRows, rows))
            {
                _captionListRows = rows;
                CaptionList.ItemsSource = rows;
            }

            var selected = ViewModel.SelectedCaptionRow;
            if (CaptionList.SelectedIndex != selected)
            {
                CaptionList.SelectedIndex = selected;
            }

            if (selected >= 0)
            {
                CaptionList.ScrollIntoView(CaptionList.SelectedItem);
            }
        }
        finally
        {
            _isSyncingCaptionList = false;
        }
    }

    // New items let go of the selection, perhaps after the sync above is over, so only a row being
    // chosen counts. A list in single selection is not emptied by the user.
    private void OnCaptionListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isSyncingCaptionList && e.AddedItems.Count > 0 && CaptionList.SelectedIndex != ViewModel.SelectedCaptionRow)
        {
            ViewModel.SelectCaptionRow(CaptionList.SelectedIndex);
        }
    }

    // While nothing is selected, the list follows the playhead, as the Mac's does.
    private void KeepCurrentCaptionInView()
    {
        if (ViewModel.SelectedCaptionRow < 0 && ViewModel.CurrentCaptionRow is { } row)
        {
            CaptionList.ScrollIntoView(row);
        }
    }

    // The banner's colors and glyph follow what it says, and Generate is the accent button until
    // there are captions.
    private void SyncCaptionStates()
    {
        VisualStateManager.GoToState(this, $"CaptionNotice{ViewModel.CaptionNoticeKind}", false);
        VisualStateManager.GoToState(this, ViewModel.HasCaptions ? "CaptionGenerateAgain" : "CaptionGenerateFirst", false);
    }

    // Each look is drawn as the video draws it. The item carries the look's name for a screen reader.
    private void AddCaptionLooks()
    {
        var itemStyle = (Style)Resources["StudioCaptionLookItemStyle"];
        foreach (var appearance in Enum.GetValues<StudioCaptionAppearance>())
        {
            var name = appearance switch
            {
                StudioCaptionAppearance.ContrastPanel => AppText.Get("SavedStyleCaptionPanel"),
                StudioCaptionAppearance.BoldImpact => AppText.Get("SavedStyleCaptionBold"),
                StudioCaptionAppearance.CleanShadow => AppText.Get("SavedStyleCaptionShadow"),
                _ => AppText.Get("SavedStyleCaptionOutline"),
            };
            var tile = new StudioCaptionLookTile(appearance);
            SetTileLabel(tile, name);
            var item = new GridViewItem
            {
                Style = itemStyle,
                Content = tile,
            };
            AutomationProperties.SetName(item, name);
            AutomationProperties.SetAutomationId(item, $"StudioCaptionLook_{appearance}");
            ToolTipService.SetToolTip(item, name);
            CaptionLooks.Items.Add(item);
        }

        // Two looks to a row whatever the panel's width: each tile takes half of what the list has.
        CaptionLooks.SizeChanged += (_, e) => FitCaptionLooks(e.NewSize.Width);
    }

    private void FitCaptionLooks(double width)
    {
        const double ItemMargin = 2;
        var itemWidth = Math.Floor((width / 2) - (ItemMargin * 2));
        if (itemWidth <= 0)
        {
            return;
        }

        foreach (var item in CaptionLooks.Items.OfType<GridViewItem>())
        {
            item.Width = itemWidth;
        }
    }

    private static void SetTileLabel(StackPanel tile, string name)
    {
        if (tile.Children.OfType<TextBlock>().FirstOrDefault() is { } label)
        {
            label.Text = name;
        }
    }

    // Each style of click highlight is drawn as the video draws it, three to a row.
    private void AddClickStyles()
    {
        var itemStyle = (Style)Resources["StudioCaptionLookItemStyle"];
        foreach (var style in Enum.GetValues<StudioClickStyle>())
        {
            var (name, help) = style switch
            {
                StudioClickStyle.Ripple => (AppText.Get("SavedStyleRipple"), AppText.Get("MarkUIRippleHelp")),
                StudioClickStyle.Pulse => (AppText.Get("SavedStylePulse"), AppText.Get("MarkUIPulseHelp")),
                StudioClickStyle.Target => (AppText.Get("SavedStyleTarget"), AppText.Get("MarkUITargetHelp")),
                StudioClickStyle.Burst => (AppText.Get("SavedStyleBurst"), AppText.Get("MarkUIBurstHelp")),
                StudioClickStyle.Confetti => (AppText.Get("SavedStyleConfetti"), AppText.Get("MarkUIConfettiHelp")),
                _ => (AppText.Get("SavedStyleRing"), AppText.Get("MarkUIRingHelp")),
            };
            var tile = new StudioClickStyleTile(style) { ClickColor = ViewModel.ClickRingColor };
            SetTileLabel(tile, name);
            var item = new GridViewItem
            {
                Style = itemStyle,
                Content = tile,
            };
            AutomationProperties.SetName(item, name);
            AutomationProperties.SetHelpText(item, help);
            AutomationProperties.SetAutomationId(item, $"StudioClickStyle_{style}");
            ToolTipService.SetToolTip(item, help);
            ClickStyles.Items.Add(item);
        }

        ClickStyles.SizeChanged += (_, e) => FitClickStyles(e.NewSize.Width);
    }

    private void FitClickStyles(double width)
    {
        const double ItemMargin = 2;
        var itemWidth = Math.Floor((width / 3) - (ItemMargin * 2));
        if (itemWidth <= 0)
        {
            return;
        }

        foreach (var item in ClickStyles.Items.OfType<GridViewItem>())
        {
            item.Width = itemWidth;
        }
    }

    private void SyncClickStyleColors()
    {
        var color = ViewModel.ClickRingColor;
        foreach (var item in ClickStyles.Items.OfType<GridViewItem>())
        {
            if (item.Content is StudioClickStyleTile tile)
            {
                tile.ClickColor = color;
            }
        }
    }

    private void OnTryAnotherCaptionModel(object sender, RoutedEventArgs e) =>
        CaptionGenerateFlyout.ShowAt(CaptionGenerateButton);

    private void OnCaptionSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) =>
        ViewModel.SetCaptionSearchText(sender.Text);

    private void OnCaptionSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && CaptionSearchBox.Text.Length > 0)
        {
            CaptionSearchBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void OnCaptionDone(object sender, RoutedEventArgs e) => CloseSelectedCaption();

    // Esc closes the caption, keeping what was typed, as Done does. Enter makes a new line.
    private void OnCaptionTextKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseSelectedCaption();
        }
    }

    // The box and its buttons go once the caption is let go of, so the list takes the focus.
    private void CloseSelectedCaption()
    {
        ViewModel.DeselectCaption();
        CaptionList.Focus(FocusState.Programmatic);
    }

    private void OnCaptionTextChanged(object sender, TextChangedEventArgs e) =>
        ViewModel.SetPendingCaptionText(CaptionTextBox.Text);

    private void OnCaptionDraftTextChanged(object sender, TextChangedEventArgs e) =>
        ViewModel.SetPendingDraftCaptionText(CaptionDraftTextBox.Text);

    private void OnCaptionTextLostFocus(object sender, RoutedEventArgs e) => ViewModel.CommitCaptionText();

    private void OnUseClipCaptions(object sender, RoutedEventArgs e)
    {
        UseClipCaptionsFlyout.Hide();
        ViewModel.UseClipCaptions();
    }

    private async void OnApplyFinishedCaptions(object sender, RoutedEventArgs e)
    {
        await ViewModel.ApplyFinishedCaptionsAsync();
        if (IsLoaded && !ViewModel.HasFinishedCaptionDraft) FocusAfterCaptionReview();
    }

    private void OnKeepCurrentCaptions(object sender, RoutedEventArgs e)
    {
        ViewModel.KeepCurrentCaptions();
        FocusAfterCaptionReview();
    }

    private void FocusAfterCaptionReview()
    {
        if (ViewModel.CanGenerateCaptions) CaptionGenerateButton.Focus(FocusState.Programmatic);
        else SubtitlesButton.Focus(FocusState.Programmatic);
    }

    private void OnImportFinishedSubtitles(object sender, RoutedEventArgs e) =>
        _ = ViewModel.ImportCaptionsAsync(StudioCaptionTiming.EditedVideo, StudioCaptionInput.FinishedVideo);

    private void OnImportCaptionsTimedToRecording(object sender, RoutedEventArgs e) =>
        _ = ViewModel.ImportCaptionsAsync(StudioCaptionTiming.Recording);

    private void OnGenerateCaptions(object sender, RoutedEventArgs e)
    {
        CaptionGenerateFlyout.Hide();
        _ = ViewModel.GenerateCaptionsAsync();
    }

    private void OnImportCaptionsTimedToVideo(object sender, RoutedEventArgs e) =>
        _ = ViewModel.ImportCaptionsAsync(StudioCaptionTiming.EditedVideo);

    private void OnExportCaptionsAsSrt(object sender, RoutedEventArgs e) =>
        _ = ViewModel.ExportCaptionsAsync(StudioCaptionFormat.Srt);

    private void OnExportCaptionsAsVtt(object sender, RoutedEventArgs e) =>
        _ = ViewModel.ExportCaptionsAsync(StudioCaptionFormat.Vtt);

    // The rail and the panel on show

    private void OnInspectorToggleClick(object sender, RoutedEventArgs e)
    {
        ViewModel.CommitCaptionText();
        InspectorToggleButton.Focus(FocusState.Programmatic);
        ViewModel.ToggleInspector();
    }

    private void OnRailItemClick(object sender, ItemClickEventArgs e)
    {
        var index = _railItems.FindIndex(item => ReferenceEquals(item, e.ClickedItem)
            || ReferenceEquals(item.Content, e.ClickedItem));
        if (index >= 0)
        {
            ViewModel.ShowInspectorPanel(_railPanels[index]);
        }
    }

    private void OnRailPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!ViewModel.IsInspectorExpanded && e.Key == VirtualKey.Enter && IsChosenRailItem(e.OriginalSource))
        {
            ViewModel.ShowInspectorPanel(ViewModel.InspectorPanel);
            e.Handled = true;
        }
    }

    /// <summary>Everything that follows the editor without a binding: the rail's items, the panel on show, and the two crop groups.</summary>
    private void SyncPanels()
    {
        // Which panels a recording has is known once it is open.
        if (ViewModel.IsReady)
        {
            BuildRail(ViewModel.HasCamera);
        }

        ShowPanel(ViewModel.InspectorPanel);
        SyncCropGroups();
    }

    /// <summary>
    /// Fills the rail with an item for each panel the recording has, in its three groups. The
    /// first item of the second and of the third group stands off from the one before it, and
    /// a line is drawn in the gap.
    /// </summary>
    private void BuildRail(bool hasCamera)
    {
        if (_railHasCamera == hasCamera)
        {
            return;
        }

        _railHasCamera = hasCamera;
        var itemStyle = (Style)Resources["StudioRailItemStyle"];
        var labelStyle = (Style)Resources["StudioRailLabelStyle"];
        _isSyncingRail = true;
        try
        {
            RailList.Items.Clear();
            _railPanels.Clear();
            _railItems.Clear();
            _railGroupStarts.Clear();
            var groups = StudioInspectorPanels.GetGroups(hasCamera);
            for (var group = 0; group < groups.Count; group++)
            {
                for (var place = 0; place < groups[group].Count; place++)
                {
                    var panel = groups[group][place];
                    var item = CreateRailItem(panel, itemStyle, labelStyle);
                    if (group > 0 && place == 0)
                    {
                        item.Margin = new Thickness(0, RailGroupGap, 0, 0);
                        _railGroupStarts.Add(item);
                    }

                    _railPanels.Add(panel);
                    _railItems.Add(item);
                    RailList.Items.Add(item);
                }
            }
        }
        finally
        {
            _isSyncingRail = false;
        }
        FitRail();
    }

    private void OnRailViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.PreviousSize.Height != e.NewSize.Height) FitRail();
    }

    private void FitRail()
    {
        if (_railItems.Count == 0 || RailScroll.ActualHeight == 0) return;
        var room = RailScroll.ActualHeight - 4 - RailGroupGap * _railGroupStarts.Count;
        var height = Math.Clamp(Math.Floor(room / _railItems.Count), 24, 42);
        foreach (var item in _railItems)
        {
            var content = (StackPanel)item.Content;
            var glyph = (FontIcon)content.Children[0];
            glyph.Visibility = height >= 34 ? Visibility.Visible : Visibility.Collapsed;
            glyph.FontSize = height >= 40 ? 16 : 14;
            content.Spacing = height >= 40 ? 2 : 0;
            item.MinHeight = height;
        }
        if (RailList.SelectedItem is ListViewItem selected) selected.StartBringIntoView();
    }

    /// <summary>
    /// One item of the rail: the panel's glyph over its name. A screen reader is given the name
    /// and, as help, what the panel holds, which is also the item's tooltip.
    /// </summary>
    private static string PanelName(StudioInspectorPanel panel) => panel switch
    {
        StudioInspectorPanel.Scene => AppText.Get("BookStudioDiagramScene.Text"),
        StudioInspectorPanel.Background => AppText.Get("EditorBackground"),
        StudioInspectorPanel.Screen => AppText.Get("InspectorAnnotationAttachScreen.Content"),
        StudioInspectorPanel.Pointer => AppText.Get("InspectorPointerLabel.Text"),
        StudioInspectorPanel.Camera => AppText.Get("DeviceSetupCamera.Text"),
        StudioInspectorPanel.Zoom => AppText.Get("StudioControlZoomText.Text"),
        StudioInspectorPanel.Cut => AppText.Get("LaneUICutLabel.Text"),
        StudioInspectorPanel.Speed => AppText.Get("StudioControlSpeedText.Text"),
        StudioInspectorPanel.Annotate => AppText.Get("MarkUIAnnotate"),
        StudioInspectorPanel.Captions => AppText.Get("SavedStyleCaptions"),
        StudioInspectorPanel.Audio => AppText.Get("VidPrefAudio.Text"),
        StudioInspectorPanel.Project => AppText.Get("StudioProject.Text"),
        _ => StudioInspectorPanels.GetTitle(panel),
    };

    private static ListViewItem CreateRailItem(StudioInspectorPanel panel, Style itemStyle, Style labelStyle)
    {
        var title = PanelName(panel);
        var summary = panel switch
        {
            StudioInspectorPanel.Scene => AppText.Get("MarkUISceneSummary"),
            StudioInspectorPanel.Background => AppText.Get("MarkUIBackgroundSummary"),
            StudioInspectorPanel.Screen => AppText.Get("MarkUIScreenSummary"),
            StudioInspectorPanel.Pointer => AppText.Get("MarkUIPointerSummary"),
            StudioInspectorPanel.Camera => AppText.Get("MarkUICameraSummary"),
            StudioInspectorPanel.Zoom => AppText.Get("MarkUIZooms"),
            StudioInspectorPanel.Cut => AppText.Get("MarkUICuts"),
            StudioInspectorPanel.Speed => AppText.Get("MarkUISpeedChanges"),
            StudioInspectorPanel.Annotate => AppText.Get("MarkUIAnnotateSummary"),
            StudioInspectorPanel.Captions => AppText.Get("MarkUICaptionsSummary"),
            StudioInspectorPanel.Audio => AppText.Get("MarkUIAudioSummary"),
            StudioInspectorPanel.Project => AppText.Get("MarkUIProjectSummary"),
            _ => StudioInspectorPanels.GetSummary(panel),
        };

        // The item says its name itself, so screen readers skip what it is drawn with.
        var glyph = new FontIcon { Glyph = StudioInspectorPanels.GetGlyph(panel), FontSize = 16 };
        AutomationProperties.SetAccessibilityView(glyph, AccessibilityView.Raw);
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(glyph);
        content.Children.Add(new TextBlock { Text = title, Style = labelStyle });

        var item = new ListViewItem { Style = itemStyle, Content = content };
        AutomationProperties.SetName(item, title);
        AutomationProperties.SetHelpText(item, summary);
        AutomationProperties.SetAutomationId(item, $"StudioInspectorRail_{panel}");
        ToolTipService.SetToolTip(item, summary);
        return item;
    }

    /// <summary>
    /// Shows a panel under its name, starting at its top, and marks it on the rail.
    /// </summary>
    /// <remarks>
    /// The keyboard focus stays where it is, with two exceptions. A control of the panel that
    /// goes away cannot keep it: left alone, the focus would go to whatever comes next in the
    /// window. And the rail has one stop for the Tab key, the chosen item, so a focus that is in
    /// the rail goes with the choice. Both times the focus is put on the rail's item for the new
    /// panel, before the old panel goes, and the next thing a screen reader says is that panel's name.
    /// </remarks>
    private void ShowPanel(StudioInspectorPanel panel)
    {
        SelectOnRail(panel);
        if (_shownPanel == panel)
        {
            return;
        }

        if (XamlRoot is { } root
            && FocusManager.GetFocusedElement(root) is DependencyObject focused
            && (IsInside(focused, PanelHost) || IsInside(focused, RailList)))
        {
            FocusOnRail(panel, focused is Control { FocusState: not FocusState.Unfocused } control ? control.FocusState : FocusState.Programmatic);
        }

        _shownPanel = panel;
        SetVisible(ScenePanel, panel == StudioInspectorPanel.Scene);
        SetVisible(BackgroundPanel, panel == StudioInspectorPanel.Background);
        SetVisible(ScreenPanel, panel == StudioInspectorPanel.Screen);
        SetVisible(PointerPanel, panel == StudioInspectorPanel.Pointer);
        SetVisible(CameraPanel, panel == StudioInspectorPanel.Camera);
        SetVisible(ZoomPanel, panel == StudioInspectorPanel.Zoom);
        SetVisible(CutPanel, panel == StudioInspectorPanel.Cut);
        SetVisible(SpeedPanel, panel == StudioInspectorPanel.Speed);
        SetVisible(AnnotatePanel, panel == StudioInspectorPanel.Annotate);
        SetVisible(CaptionsPanel, panel == StudioInspectorPanel.Captions);
        SetVisible(AudioPanel, panel == StudioInspectorPanel.Audio);
        SetVisible(ProjectPanel, panel == StudioInspectorPanel.Project);
        PanelTitle.Text = PanelName(panel);
        PanelScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private static void SetVisible(UIElement element, bool isVisible) =>
        element.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Makes the item of a panel the chosen one of the rail, and brings it into view when the rail is scrolled.</summary>
    private void SelectOnRail(StudioInspectorPanel panel)
    {
        var index = _railPanels.IndexOf(panel);
        if (RailList.SelectedIndex == index)
        {
            return;
        }

        _isSyncingRail = true;
        try
        {
            RailList.SelectedIndex = index;
        }
        finally
        {
            _isSyncingRail = false;
        }

        if (index >= 0 && VisualTreeHelper.GetParent(_railItems[index]) is not null)
        {
            _railItems[index].StartBringIntoView();
        }
    }

    private void FocusOnRail(StudioInspectorPanel panel, FocusState state)
    {
        var index = _railPanels.IndexOf(panel);
        if (index >= 0)
        {
            _railItems[index].Focus(state);
        }
    }

    // A press on an item, the arrow keys, Home and End, and a screen reader that selects an item
    // all come here: the list selects, and the editor is asked for that panel.
    private void OnRailSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingRail)
        {
            return;
        }

        var index = RailList.SelectedIndex;
        if (index >= 0 && index < _railPanels.Count)
        {
            ViewModel.ShowInspectorPanel(_railPanels[index]);
        }

        // A panel is always on show: taking the selection off an item chooses nothing.
        SelectOnRail(ViewModel.InspectorPanel);
    }

    /// <summary>
    /// The keyboard focus alone never changes the panel. A list remembers the item that had the
    /// focus last and selects the item the focus comes to, so a focus that came into the rail
    /// on another item than the chosen one, with the Tab key or put there by the window, would
    /// change the panel. It is sent to the chosen item. A press on an item is a choice, and the
    /// arrow keys move inside the rail: both are left alone.
    /// </summary>
    /// <remarks>
    /// A press is known by how the focus comes, with the pointer, and not by the device that
    /// was used last: that one is whatever the window saw last, also for a focus that the
    /// window or a screen reader moves by itself.
    /// </remarks>
    private void OnRailGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.FocusState == FocusState.Pointer
            || (args.OldFocusedElement is { } old && IsInside(old, RailList)))
        {
            return;
        }

        var index = _railPanels.IndexOf(ViewModel.InspectorPanel);
        if (index >= 0 && !ReferenceEquals(args.NewFocusedElement, _railItems[index]) && args.TrySetNewFocusedElement(_railItems[index]))
        {
            args.Handled = true;
        }
    }

    private void OnRailSizeChanged(object sender, SizeChangedEventArgs e) => PlaceRailLines();

    /// <summary>Draws the line between two groups of the rail in the gap over the item that starts the later one.</summary>
    private void PlaceRailLines()
    {
        Rectangle[] lines = [RailLineOne, RailLineTwo];
        var width = RailList.ActualWidth - (RailLineInset * 2);
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (index >= _railGroupStarts.Count || !(width > 0) || VisualTreeHelper.GetParent(_railGroupStarts[index]) is null)
            {
                line.Visibility = Visibility.Collapsed;
                continue;
            }

            // The item's own top. Its margin, which is the gap, is over it.
            var top = _railGroupStarts[index].TransformToVisual(RailList).TransformPoint(default).Y;
            line.Width = width;
            Canvas.SetLeft(line, RailLineInset);
            Canvas.SetTop(line, Math.Round(top - ((RailGroupGap + 1) / 2)));
            line.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Whether an element is the rail's chosen item. The window asks when Space goes down: the
    /// list takes Space to select the item that has the focus, which the chosen item is
    /// already, so there the key would end with the list and do nothing. On another item of the
    /// rail, which the focus reaches with Ctrl and an arrow key, Space is the list's and chooses.
    /// </summary>
    internal bool IsChosenRailItem(object? focused)
    {
        var index = RailList.SelectedIndex;
        return index >= 0 && index < _railItems.Count && ReferenceEquals(focused, _railItems[index]);
    }

    // After a key

    /// <summary>
    /// What has the keyboard focus, when that is a control of the panel on show, and null
    /// otherwise. The window asks before it runs what a key means, and hands the answer to
    /// <see cref="KeepFocusAfterKey"/> when the key has done its work.
    /// </summary>
    internal DependencyObject? AsPanelControl(object? focused) =>
        focused is DependencyObject element && IsInside(element, PanelHost) ? element : null;

    /// <summary>
    /// What a key did may have taken away the control that had the keyboard focus: Delete takes
    /// the selected zoom's controls with the zoom, Undo and Redo may do the same, and a layout
    /// key hides what the camera has in another layout. The focus has then gone to whatever
    /// comes next in the window, which is past the inspector. It is put on the rail's item for
    /// the panel on show, where it also goes when a whole panel goes away.
    /// </summary>
    /// <remarks>
    /// A control that is still there has kept the focus, or the key gave the focus away on
    /// purpose: both are left alone. So is a focus that went on to another control of the
    /// inspector, which is the next one of the same panel.
    /// </remarks>
    internal void KeepFocusAfterKey(DependencyObject? held)
    {
        if (held is null || CanHaveFocus(held) || XamlRoot is not { } root)
        {
            return;
        }

        if (FocusManager.GetFocusedElement(root) is DependencyObject focused
            && !ReferenceEquals(focused, held)
            && IsInside(focused, this))
        {
            return;
        }

        FocusOnRail(ViewModel.InspectorPanel, FocusState.Keyboard);
    }

    /// <summary>Whether a control of a panel is still shown and switched on, with everything around it up to this control.</summary>
    private bool CanHaveFocus(DependencyObject element)
    {
        for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is UIElement { Visibility: Visibility.Collapsed } or Control { IsEnabled: false })
            {
                return false;
            }

            if (ReferenceEquals(at, this))
            {
                return true;
            }
        }

        // No longer under this control at all.
        return false;
    }

    private static bool IsInside(DependencyObject element, DependencyObject ancestor)
    {
        for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // The crop groups

    /// <summary>Opens and closes the two crop groups as the editor says.</summary>
    private void SyncCropGroups()
    {
        SyncCropGroup(ScreenCropGroup, ScreenCropControls, ViewModel.IsScreenCropOpen);
        SyncCropGroup(CameraCropGroup, CameraCropControls, ViewModel.IsCameraCropOpen);
    }

    /// <summary>
    /// A group that still follows its crop closes when the crop goes, which can be with the
    /// keyboard focus on one of its sliders: a screen reader can press Reset crop without
    /// putting the focus on it. The focus then goes to the group's header, before the group
    /// closes. Where Reset crop had the focus itself it has lost it by then, because it was
    /// switched off first: its own handler puts the focus on the header.
    /// </summary>
    private void SyncCropGroup(Expander group, UIElement controls, bool isOpen)
    {
        if (group.IsExpanded == isOpen)
        {
            return;
        }

        if (!isOpen)
        {
            FocusHeaderFrom(controls, group);
        }

        group.IsExpanded = isOpen;
    }

    /// <summary>
    /// Sends a keyboard focus that is on one of a crop group's sliders, or on its Reset crop,
    /// to the group's header. A group that closes takes those away, a sixth of a second after
    /// it has said that it closes, and the focus would go with them to whatever comes next in
    /// the window.
    /// </summary>
    private void FocusHeaderFrom(UIElement controls, Expander group)
    {
        if (XamlRoot is { } root
            && FocusManager.GetFocusedElement(root) is DependencyObject focused
            && IsInside(focused, controls))
        {
            FocusHeader(group, focused is Control { FocusState: not FocusState.Unfocused } control ? control.FocusState : FocusState.Programmatic);
        }
    }

    // A press on a group's header. The group tells the same when this control opens or closes
    // it, which the editor knows already and takes as nothing new. A group can also be closed
    // from outside while the keyboard focus is inside it, as a screen reader does that
    // collapses it without going to its header: the focus is sent to the header then too.

    private void OnScreenCropExpanding(Expander sender, ExpanderExpandingEventArgs args) => ViewModel.SetScreenCropOpen(true);

    private void OnScreenCropCollapsed(Expander sender, ExpanderCollapsedEventArgs args)
    {
        FocusHeaderFrom(ScreenCropControls, ScreenCropGroup);
        ViewModel.SetScreenCropOpen(false);
    }

    private void OnCameraCropExpanding(Expander sender, ExpanderExpandingEventArgs args) => ViewModel.SetCameraCropOpen(true);

    private void OnCameraCropCollapsed(Expander sender, ExpanderCollapsedEventArgs args)
    {
        FocusHeaderFrom(CameraCropControls, CameraCropGroup);
        ViewModel.SetCameraCropOpen(false);
    }

    // A button that its own action switches off, or hides, would leave the keyboard focus to
    // whatever comes next in the window. Each of these moves it to where a person would go on
    // from instead. A button that was pressed without having the focus leaves the focus alone.

    private void OnPreviousSceneClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.StepToPreviousScene();
        if (!ViewModel.CanShowPreviousScene)
        {
            StudioFocus.Move(focus, NextSceneButton, SceneSectionSplitButton);
        }
    }

    private void OnNextSceneClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.StepToNextScene();
        if (!ViewModel.CanShowNextScene)
        {
            StudioFocus.Move(focus, PreviousSceneButton, SceneSectionSplitButton);
        }
    }

    // A paused playhead goes on to where the new scene has been entered, and no scene can be
    // split again that close to its end. The new scene is never the first, so Previous works.
    private void OnSplitSceneClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.SplitSceneAtPlayhead();
        if (!ViewModel.CanSplitSceneAtPlayhead)
        {
            StudioFocus.Move(focus, PreviousSceneButton, NextSceneButton, SelectedLayoutChoice);
        }
    }

    // Delete scene stays while there is another scene to delete. With one scene left it is gone,
    // and what there is to do next is to split that scene, or to choose its layout.
    private void OnDeleteSceneClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.RemoveCurrentScene();
        if (!ViewModel.IsDeleteSceneVisible)
        {
            StudioFocus.Move(focus, SceneSectionSplitButton, SelectedLayoutChoice);
        }
    }

    private void OnPreviousZoomClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowPreviousZoom();
        if (!ViewModel.CanSelectPreviousZoom)
        {
            StudioFocus.Move(focus, NextZoomButton, ZoomSectionAddButton);
        }
    }

    private void OnNextZoomClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowNextZoom();
        if (!ViewModel.CanSelectNextZoom)
        {
            StudioFocus.Move(focus, PreviousZoomButton, ZoomSectionAddButton);
        }
    }

    private void OnRemoveSuggestionsClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.RemoveZoomSuggestions();
        if (!ViewModel.HasSuggestedZooms)
        {
            StudioFocus.Move(focus, SuggestZoomsButton, ZoomSectionAddButton);
        }
    }

    private void OnDeleteZoomClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.RemoveSelectedZoom();
        if (!ViewModel.HasSelectedZoom)
        {
            StudioFocus.Move(focus, NextZoomButton, PreviousZoomButton, ZoomSectionAddButton);
        }
    }

    private void OnPreviousCutClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowPreviousCut();
        if (!ViewModel.CanSelectPreviousCut)
        {
            StudioFocus.Move(focus, NextCutButton, CutSectionAddButton);
        }
    }

    private void OnNextCutClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowNextCut();
        if (!ViewModel.CanSelectNextCut)
        {
            StudioFocus.Move(focus, PreviousCutButton, CutSectionAddButton);
        }
    }

    private void OnDeleteCutClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.RemoveSelectedCut();
        if (!ViewModel.HasSelectedCut)
        {
            StudioFocus.Move(focus, NextCutButton, PreviousCutButton, CutSectionAddButton);
        }
    }

    // The annotations. The list and the text box are kept in step here, not by a binding: a row keeps
    // its place while its text is typed, and the box keeps its caret.

    private static string AnnotationKindName(string kind) => kind switch
    {
        StudioAnnotationKinds.Arrow => AppText.Get("EditorArrow"),
        StudioAnnotationKinds.Line => AppText.Get("EditorLine"),
        StudioAnnotationKinds.Pointer => AppText.Get("MarkUIMousePointer"),
        StudioAnnotationKinds.Callout => AppText.Get("ShotToolsCalloutLabel.Text"),
        StudioAnnotationKinds.Text => AppText.Get("EditorText"),
        StudioAnnotationKinds.Rectangle => AppText.Get("EditorRectangle"),
        StudioAnnotationKinds.Ellipse => AppText.Get("EditorEllipse"),
        StudioAnnotationKinds.Star => AppText.Get("EditorStar"),
        StudioAnnotationKinds.Triangle => AppText.Get("EditorTriangle"),
        StudioAnnotationKinds.Diamond => AppText.Get("EditorDiamond"),
        StudioAnnotationKinds.Polygon => AppText.Get("EditorPolygon"),
        StudioAnnotationKinds.Heart => AppText.Get("EditorHeart"),
        StudioAnnotationKinds.Checkmark => AppText.Get("EditorCheckmark"),
        StudioAnnotationKinds.XMark => AppText.Get("EditorXMark"),
        StudioAnnotationKinds.Redact => AppText.Get("OverlayUIRedaction"),
        StudioAnnotationKinds.Emoji => AppText.Get("EditorEmoji"),
        StudioAnnotationKinds.Magnify => AppText.Get("EditorMagnify"),
        StudioAnnotationKinds.Spotlight => AppText.Get("StudioSpotlight"),
        StudioAnnotationKinds.Image => AppText.Get("InspectorImageLabel.Text"),
        StudioAnnotationKinds.Video => AppText.Get("InspectorVideoLabel.Text"),
        _ => AppText.Get("MarkUIAnnotation"),
    };

    private static string AnnotationLayerLabel(StudioAnnotation annotation)
    {
        var name = AnnotationKindName(annotation.Kind);
        if (annotation.Kind == StudioAnnotationKinds.Magnify)
        {
            var zoom = (double)annotation.Lens.Zoom;
            return AppText.Format("MarkUILensLabelWin", name, double.IsFinite(zoom) ? Math.Clamp(zoom, 1, 5) : 1);
        }

        if (annotation.Kind is StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line or StudioAnnotationKinds.Pointer
            || StudioAnnotationKinds.IsArea(annotation.Kind))
        {
            return name;
        }

        var words = string.Join(' ', annotation.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (words.Length == 0) return name;
        var letters = new StringInfo(words);
        var snippet = letters.LengthInTextElements > 24 ? letters.SubstringByTextElements(0, 24).TrimEnd() + "…" : words;
        return AppText.Format("AgentPrefScopeName", name, snippet);
    }

    /// <summary>Fills the list of annotations, the top of the picture first, and marks the selected one.</summary>
    private void SyncAnnotationLayers()
    {
        var annotations = ViewModel.Annotations;
        var items = AnnotationLayerList.Items;
        _isSyncingAnnotations = true;
        try
        {
            while (items.Count > annotations.Count)
            {
                items.RemoveAt(items.Count - 1);
            }

            while (items.Count < annotations.Count)
            {
                items.Add(new ListViewItem());
            }

            var row = annotations.Count;
            var selected = -1;
            foreach (var index in StudioAnnotationGeometry.DrawOrder(annotations))
            {
                row--;
                if (index == ViewModel.SelectedAnnotationIndex) selected = row;
                var annotation = annotations[index];
                var item = (ListViewItem)items[row];
                item.Tag = index;
                var label = AnnotationLayerLabel(annotation);
                item.Content = label;
                AutomationProperties.SetName(item, AppText.Format("MarkUIAnnotationRangeWin", label,
                    double.IsFinite(annotation.Start) ? annotation.Start : 0, double.IsFinite(annotation.End) ? annotation.End : 0));
                AutomationProperties.SetAutomationId(item, string.Create(CultureInfo.InvariantCulture, $"StudioAnnotationLayer_{row}"));
            }

            AnnotationLayerList.SelectedIndex = selected;
            AnnotationLayerList.Visibility = annotations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _isSyncingAnnotations = false;
        }
    }

    private void OnAnnotationLayerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isSyncingAnnotations && AnnotationLayerList.SelectedItem is ListViewItem { Tag: int index })
        {
            ViewModel.SelectAnnotationInView(index);
        }
    }

    // The box writes a line break its own way, and a project can hold another, so both are compared by what they mean.
    private void SyncAnnotationText()
    {
        var text = ViewModel.AnnotationText;
        if (AnnotationTextBox.Text.ReplaceLineEndings("\n") != text.ReplaceLineEndings("\n"))
        {
            _isSyncingAnnotations = true;
            try
            {
                AnnotationTextBox.Text = text;
            }
            finally
            {
                _isSyncingAnnotations = false;
            }
        }
    }

    private void OnAnnotationTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isSyncingAnnotations)
        {
            ViewModel.AnnotationText = AnnotationTextBox.Text;
        }
    }

    private void OnAnnotationTextLostFocus(object sender, RoutedEventArgs e) => ViewModel.EndAnnotationTyping();

    private void SyncAnnotationEmoji()
    {
        var emoji = ViewModel.AnnotationEmoji;
        if (AnnotationEmojiTextBox.Text != emoji && !(AnnotationEmojiTextBox.FocusState != FocusState.Unfocused && string.IsNullOrWhiteSpace(AnnotationEmojiTextBox.Text)))
        {
            _isSyncingAnnotations = true;
            try
            {
                AnnotationEmojiTextBox.Text = emoji;
            }
            finally
            {
                _isSyncingAnnotations = false;
            }
        }

        _isSyncingAnnotationChips = true;
        foreach (var choice in _annotationEmojiChoices)
        {
            choice.IsChecked = Equals(choice.Tag, emoji);
        }

        _isSyncingAnnotationChips = false;
    }

    private void OnAnnotationEmojiTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isSyncingAnnotations)
        {
            ViewModel.AnnotationEmoji = AnnotationEmojiTextBox.Text;
        }
    }

    private static string EmojiName(string emoji, string fallback) => emoji switch
    {
        "👍" => AppText.Get("MarkUIThumbsUp"),
        "👎" => AppText.Get("MarkUIThumbsDown"),
        "👏" => AppText.Get("MarkUIClap"),
        "🙌" => AppText.Get("MarkUIHands"),
        "🎉" => AppText.Get("MarkUIParty"),
        "🔥" => AppText.Get("MarkUIFire"),
        "✅" => AppText.Get("MarkUICheckButton"),
        "❌" => AppText.Get("MarkUICross"),
        "⚠️" => AppText.Get("MarkUIWarning"),
        "❗" => AppText.Get("MarkUIExclamation"),
        "❓" => AppText.Get("MarkUIQuestion"),
        "💡" => AppText.Get("MarkUIBulb"),
        "⭐" => AppText.Get("EditorStar"),
        "❤️" => AppText.Get("MarkUIRedHeart"),
        "😂" => AppText.Get("MarkUIJoy"),
        "😮" => AppText.Get("MarkUIOpenMouth"),
        "🤔" => AppText.Get("MarkUIThinking"),
        "😎" => AppText.Get("MarkUISunglasses"),
        "👀" => AppText.Get("MarkUIEyes"),
        "👉" => AppText.Get("MarkUIPointRight"),
        "👈" => AppText.Get("MarkUIPointLeft"),
        "👆" => AppText.Get("MarkUIPointUp"),
        "👇" => AppText.Get("MarkUIPointDown"),
        "🚀" => AppText.Get("MarkUIRocket"),
        _ => fallback,
    };

    /// <summary>The common emoji, one button each, named as a screen reader should say them.</summary>
    private void BuildAnnotationEmojiChoices()
    {
        if (_annotationEmojiChoices.Count > 0)
        {
            return;
        }

        const int Columns = 6;
        var choices = ViewModel.EmojiChoices;
        for (var column = 0; column < Columns; column++)
        {
            AnnotationEmojiGrid.ColumnDefinitions.Add(new ColumnDefinition());
        }

        for (var row = 0; row < (choices.Count + Columns - 1) / Columns; row++)
        {
            AnnotationEmojiGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var index = 0; index < choices.Count; index++)
        {
            var (emoji, fallback) = choices[index];
            var name = EmojiName(emoji, fallback);
            var choice = new ToggleButton
            {
                Content = new TextBlock { Text = emoji, FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 18, IsColorFontEnabled = true },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 4, 0, 4),
                Tag = emoji,
            };
            AutomationProperties.SetAutomationId(choice, string.Create(CultureInfo.InvariantCulture, $"StudioAnnotationEmoji_{index}"));
            AutomationProperties.SetName(choice, name);
            ToolTipService.SetToolTip(choice, name);
            choice.Checked += OnAnnotationEmojiChoiceToggled;
            choice.Unchecked += OnAnnotationEmojiChoiceToggled;
            Grid.SetColumn(choice, index % Columns);
            Grid.SetRow(choice, index / Columns);
            AnnotationEmojiGrid.Children.Add(choice);
            _annotationEmojiChoices.Add(choice);
        }
    }

    // Toggled and not clicked, because a screen reader toggles a button and raises no click.
    private void OnAnnotationEmojiChoiceToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingAnnotationChips)
        {
            return;
        }

        if (sender is ToggleButton { Tag: string emoji, IsChecked: true })
        {
            ViewModel.SetAnnotationEmoji(emoji);
        }

        SyncAnnotationEmoji();
    }

    /// <summary>
    /// Windows has no way for a desktop app to open its emoji panel, other than the keys the user
    /// presses, so the box that takes the emoji gets the focus and the hint says which keys.
    /// </summary>
    private void OnMoreEmojiClick(object sender, RoutedEventArgs e)
    {
        MoreEmojiHint.Visibility = Visibility.Visible;
        AnnotationEmojiTextBox.Focus(FocusState.Programmatic);
        AnnotationEmojiTextBox.SelectAll();
    }

    private void OnAnnotationColorChoiceEnded(object? sender, EventArgs e) => ViewModel.EndAnnotationColorChoice();

    private void OnAnnotationFillColorChanged(object? sender, Color color) => ViewModel.SetAnnotationFillColor(color);

    private void OnAnnotationTextColorChanged(object? sender, Color color) => ViewModel.SetAnnotationTextColor(color);

    private void OnAnnotationShapeFillColorChanged(object? sender, Color color) => ViewModel.SetAnnotationShapeFillColor(color);

    private void OnAnnotationSpotlightColorChanged(object? sender, Color color) => ViewModel.SetAnnotationSpotlightColor(color);

    // Advanced stays as it was left, for as long as the app runs.
    private void OnAnnotationAdvancedExpanding(Expander sender, ExpanderExpandingEventArgs args) => s_isAnnotationAdvancedExpanded = true;

    private void OnAnnotationAdvancedCollapsed(Expander sender, ExpanderCollapsedEventArgs args) => s_isAnnotationAdvancedExpanded = false;

    /// <summary>The styles to start from, one chip each, showing the colors each gives.</summary>
    private void BuildAnnotationStyleChips()
    {
        if (_annotationStyleChips.Count > 0)
        {
            return;
        }

        const int columns = 5;
        foreach (var style in Enum.GetValues<StudioAnnotationStyle>())
        {
            var (fill, text) = StudioAnnotationGeometry.GetStyleColors(style);
            var (gradient, outline) = StudioAnnotationGeometry.GetStyleEffect(style);
            var chip = new ToggleButton
            {
                Style = (Style)Resources["StudioAnnotationStyleChipStyle"],
                Background = new SolidColorBrush(ParseHex(fill)),
                Foreground = new SolidColorBrush(ParseHex(text)),
                Tag = style,
            };
            if (gradient is not null)
            {
                chip.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
                    GradientStops = { new GradientStop { Color = ParseHex(fill), Offset = 0 }, new GradientStop { Color = ParseHex(gradient), Offset = 1 } },
                };
            }
            if (outline is not null)
            {
                chip.BorderBrush = new SolidColorBrush(ParseHex(outline));
                chip.BorderThickness = new Thickness(4);
            }
            var name = style switch
            {
                StudioAnnotationStyle.Red => AppText.Get("MarkUIRedStyle"),
                StudioAnnotationStyle.Blue => AppText.Get("MarkUIBlueStyle"),
                StudioAnnotationStyle.Yellow => AppText.Get("MarkUIYellowStyle"),
                StudioAnnotationStyle.White => AppText.Get("MarkUIWhiteStyle"),
                StudioAnnotationStyle.Dark => AppText.Get("MarkUIDarkStyle"),
                StudioAnnotationStyle.Lagoon => AppText.Get("MarkUILagoonStyle"),
                StudioAnnotationStyle.Berry => AppText.Get("MarkUIBerryStyle"),
                StudioAnnotationStyle.Sunrise => AppText.Get("MarkUISunriseStyle"),
                StudioAnnotationStyle.Sticker => AppText.Get("MarkUIStickerStyle"),
                StudioAnnotationStyle.Neon => AppText.Get("MarkUINeonStyle"),
                _ => AppText.Get("StudioStyleCustom"),
            };
            AutomationProperties.SetAutomationId(chip, $"StudioAnnotationStyle_{style}");
            AutomationProperties.SetName(chip, name);
            ToolTipService.SetToolTip(chip, name);
            chip.Checked += OnAnnotationStyleChipToggled;
            chip.Unchecked += OnAnnotationStyleChipToggled;
            var index = _annotationStyleChips.Count;
            if (index < columns) AnnotationStyleChips.ColumnDefinitions.Add(new ColumnDefinition());
            if (index % columns == 0) AnnotationStyleChips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(chip, index % columns);
            Grid.SetRow(chip, index / columns);
            AnnotationStyleChips.Children.Add(chip);
            _annotationStyleChips.Add(chip);
        }
    }

    // Toggled and not clicked, because a screen reader toggles a chip and raises no click.
    private void OnAnnotationStyleChipToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingAnnotationChips)
        {
            return;
        }

        if (sender is ToggleButton { Tag: StudioAnnotationStyle style, IsChecked: true })
        {
            ViewModel.SetAnnotationStyle(style);
        }

        // Choosing the one in use is no change, and a chip does not turn itself off.
        SyncAnnotationStyleChips();
    }

    private void SyncAnnotationStyleChips()
    {
        AnnotationFillColorPicker.ShowGradients(ViewModel.CanEditStrokeGradient, ViewModel.AnnotationStrokePreset, ViewModel.AnnotationStrokeGradient);
        AnnotationShapeFillColorPicker.ShowFillGradients(ViewModel.HasAnnotationShapeFill, ViewModel.AnnotationFillGradient);
        var chosen = ViewModel.HasCustomAnnotationColors ? -1 : ViewModel.AnnotationStyleIndex;
        // A box shows its letters on its fill, and the other kinds the glyph of their tool.
        var glyph = ViewModel.HasAnnotationTextColor ? null : ViewModel.AnnotationChipGlyph ?? StudioGlyphs.AddArrow;
        _isSyncingAnnotationChips = true;
        AnnotationStyleChips.RowSpacing = ViewModel.HasAnnotationRedaction ? 0 : 6;
        foreach (var chip in _annotationStyleChips)
        {
            chip.Visibility = Grid.GetRow(chip) > 0 && ViewModel.HasAnnotationRedaction ? Visibility.Collapsed : Visibility.Visible;
            chip.IsChecked = chip.Tag is StudioAnnotationStyle style && (int)style == chosen;
            var shown = chip.Content switch
            {
                FontIcon icon => icon.Glyph,
                TextBlock => null,
                _ => string.Empty,
            };
            if (shown != glyph)
            {
                chip.Content = glyph is not null
                    ? new FontIcon { FontSize = 14, Glyph = glyph, Foreground = chip.Foreground }
                    : new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Text = "Aa", Foreground = chip.Foreground };
            }
        }

        _isSyncingAnnotationChips = false;
    }

    /// <summary>The style a color comes from, as the pickers call it. Null for one chosen by hand.</summary>
    private static string? NameAnnotationColor(Color color)
    {
        foreach (var style in Enum.GetValues<StudioAnnotationStyle>())
        {
            if (ParseHex(StudioAnnotationGeometry.GetStyleColors(style).Fill) == color)
            {
                return style switch
                {
                    StudioAnnotationStyle.Red => AppText.Get("ShotToolsColorRed"),
                    StudioAnnotationStyle.Blue => AppText.Get("ShotToolsColorBlue"),
                    StudioAnnotationStyle.Yellow => AppText.Get("ShotToolsColorYellow"),
                    StudioAnnotationStyle.White => AppText.Get("ShotToolsColorWhite"),
                    StudioAnnotationStyle.Dark => AppText.Get("MarkUIDark"),
                    StudioAnnotationStyle.Lagoon => AppText.Get("ShotToolsColorLagoon"),
                    StudioAnnotationStyle.Berry => AppText.Get("ShotToolsColorBerry"),
                    StudioAnnotationStyle.Sunrise => AppText.Get("ShotToolsColorSunrise"),
                    StudioAnnotationStyle.Sticker => AppText.Get("MarkUISticker"),
                    StudioAnnotationStyle.Neon => AppText.Get("ShotToolsColorNeon"),
                    _ => null,
                };
            }
        }

        return null;
    }

    private static Color ParseHex(string hex) => Color.FromArgb(
        255,
        byte.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        byte.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        byte.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    private void OnPreviousAnnotationClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowPreviousAnnotation();
        if (!ViewModel.CanSelectPreviousAnnotation)
        {
            StudioFocus.Move(focus, NextAnnotationButton, AnnotationLayerList);
        }
    }

    private async void OnCopyAnnotationClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.CopyAnnotationAsync();
        }
    }

    private async void OnPasteAnnotationClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.PasteAnnotationAsync();
        }
    }

    private void OnNextAnnotationClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowNextAnnotation();
        if (!ViewModel.CanSelectNextAnnotation)
        {
            StudioFocus.Move(focus, PreviousAnnotationButton, AnnotationLayerList);
        }
    }

    private void OnBringAnnotationForwardClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.BringAnnotationForward();
        if (!ViewModel.CanBringAnnotationForward)
        {
            StudioFocus.Move(focus, SendAnnotationBackButton, AnnotationLayerList);
        }
    }

    private void OnSendAnnotationBackClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.SendAnnotationBack();
        if (!ViewModel.CanSendAnnotationBack)
        {
            StudioFocus.Move(focus, BringAnnotationForwardButton, AnnotationLayerList);
        }
    }

    private void OnDeleteAnnotationClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.RemoveSelectedAnnotation();
        if (ViewModel.HasSelectedAnnotation || focus == FocusState.Unfocused)
        {
            return;
        }

        // The last one takes the list and both of these buttons with it, which leaves the rail.
        if (ViewModel.Annotations.Count > 0)
        {
            StudioFocus.Move(focus, NextAnnotationButton, PreviousAnnotationButton);
        }
        else
        {
            FocusOnRail(ViewModel.InspectorPanel, focus);
        }
    }

    private void OnPreviousSpeedClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowPreviousSpeed();
        if (!ViewModel.CanSelectPreviousSpeed)
        {
            StudioFocus.Move(focus, NextSpeedButton, SpeedSectionAddButton);
        }
    }

    private void OnNextSpeedClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ShowNextSpeed();
        if (!ViewModel.CanSelectNextSpeed)
        {
            StudioFocus.Move(focus, PreviousSpeedButton, SpeedSectionAddButton);
        }
    }

    private void OnDeleteSpeedClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.RemoveSelectedSpeed();
        if (!ViewModel.HasSelectedSpeed)
        {
            StudioFocus.Move(focus, NextSpeedButton, PreviousSpeedButton, SpeedSectionAddButton);
        }
    }

    // Reset crop switches itself off. In a group that stays open, as one does whose header was
    // pressed or in which a slider was moved, the focus goes to the first of its sliders. A
    // group that was open only because of the crop closes with it, and the focus goes to its
    // header. The button is switched off before the group closes, so the focus has left it for
    // whatever comes next in the window by the time either is done here.

    private void OnResetScreenCropClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ResetScreenCrop();
        if (!ViewModel.CanResetScreenCrop && focus != FocusState.Unfocused)
        {
            if (ViewModel.IsScreenCropOpen)
            {
                ScreenCropLeftRow.FocusSlider(focus);
            }
            else
            {
                FocusHeader(ScreenCropGroup, focus);
            }
        }
    }

    private void OnResetCameraCropClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.ResetCameraCrop();
        if (!ViewModel.CanResetCameraCrop && focus != FocusState.Unfocused)
        {
            if (ViewModel.IsCameraCropOpen)
            {
                CameraCropLeftRow.FocusSlider(focus);
            }
            else
            {
                FocusHeader(CameraCropGroup, focus);
            }
        }
    }

    /// <summary>Puts the keyboard focus on the header of a crop group, which is the first thing in it that takes the focus.</summary>
    private static void FocusHeader(Expander group, FocusState state)
    {
        if (FocusManager.FindFirstFocusableElement(group) is Control header)
        {
            header.Focus(state);
        }
    }

    /// <summary>The one of the four layout choices that is chosen, which is where the Tab key stops among them.</summary>
    private GridViewItem SelectedLayoutChoice => (GridViewItem)LayoutChoice.Items[
        Math.Clamp(ViewModel.LayoutIndex, 0, LayoutChoice.Items.Count - 1)];

    private void AddPictureChoice(GridView grid, string name, string automationId, Canvas glyph)
    {
        var content = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAccessibilityView(content, AccessibilityView.Raw);
        content.Children.Add(glyph);
        content.Children.Add(new TextBlock
        {
            Text = name,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        });
        var item = new GridViewItem
        {
            Style = (Style)Resources["StudioCaptionLookItemStyle"],
            Content = content,
        };
        AutomationProperties.SetName(item, name);
        AutomationProperties.SetAutomationId(item, automationId);
        ToolTipService.SetToolTip(item, name);
        grid.Items.Add(item);
    }

    private static void FitPictureChoices(GridView grid, double width)
    {
        var itemWidth = Math.Floor((width / 2) - 4);
        if (itemWidth <= 0)
        {
            return;
        }

        foreach (var item in grid.Items.OfType<GridViewItem>())
        {
            item.Width = itemWidth;
        }
    }

    private Canvas LayoutGlyph(StudioLayout layout)
    {
        var canvas = NewChoiceGlyph();
        if (layout == StudioLayout.SideBySide)
        {
            AddGlyphShape(canvas, new Rectangle { RadiusX = 2, RadiusY = 2 }, 0, 3, 21, 18);
            AddGlyphShape(canvas, new Rectangle { RadiusX = 2, RadiusY = 2 }, 23, 3, 13, 18);
        }
        else
        {
            AddGlyphShape(canvas, new Rectangle { RadiusX = 2, RadiusY = 2 }, 0, 3, 36, 18);
            if (layout == StudioLayout.Bubble)
            {
                AddGlyphShape(canvas, new Ellipse(), 24, 12, 12, 12);
            }
            else if (layout == StudioLayout.Camera)
            {
                AddGlyphShape(canvas, new Ellipse(), 13, 6, 10, 10);
            }
        }

        return canvas;
    }

    private Canvas ShapeGlyph(StudioCameraShape shape)
    {
        var canvas = NewChoiceGlyph();
        Shape outline = shape == StudioCameraShape.Circle
            ? new Ellipse()
            : new Rectangle
            {
                RadiusX = shape == StudioCameraShape.RoundedRectangle ? 5 : shape == StudioCameraShape.Squircle ? 8 : 0,
                RadiusY = shape == StudioCameraShape.RoundedRectangle ? 5 : shape == StudioCameraShape.Squircle ? 8 : 0,
            };
        AddGlyphShape(canvas, outline, 7, 1, 22, 22);
        return canvas;
    }

    private static Canvas NewChoiceGlyph() => new()
    {
        Width = 36,
        Height = 24,
        HorizontalAlignment = HorizontalAlignment.Center,
        IsHitTestVisible = false,
    };

    private void AddGlyphShape(Canvas canvas, Shape shape, double x, double y, double width, double height)
    {
        shape.Style = (Style)Resources["StudioChoiceGlyphStyle"];
        shape.Width = width;
        shape.Height = height;
        Canvas.SetLeft(shape, x);
        Canvas.SetTop(shape, y);
        canvas.Children.Add(shape);
    }

    /// <summary>One choice of a segmented control that is filled in code.</summary>
    private static SegmentedItem CreateChoice(string text, string automationId)
    {
        var choice = new SegmentedItem { Content = text };
        AutomationProperties.SetAutomationId(choice, automationId);
        return choice;
    }

    private void AddSwatches(GridView grid, IReadOnlyList<StudioSwatch> swatches)
    {
        var itemStyle = (Style)Resources["StudioSwatchItemStyle"];
        var fillStyle = (Style)Resources["StudioSwatchFillStyle"];
        foreach (var swatch in swatches)
        {
            var item = new GridViewItem
            {
                Style = itemStyle,
                Tag = swatch,
                Content = new Border { Style = fillStyle, Background = CreateFill(swatch) },
            };
            var label = SwatchLabel(swatch);
            AutomationProperties.SetName(item, AppText.Format("ShotToolsBackgroundName", label));
            AutomationProperties.SetAutomationId(item, $"StudioSwatch_{swatch.Id}");
            ToolTipService.SetToolTip(item, label);
            grid.Items.Add(item);
        }
    }

    private static string SwatchLabel(StudioSwatch swatch) => swatch.Id switch
    {
        "white" => AppText.Get("ShotToolsColorWhite"),
        "ink" => AppText.Get("ShotToolsColorInk"),
        "coral" => AppText.Get("ShotToolsColorCoral"),
        "lemon" => AppText.Get("ShotToolsColorLemon"),
        "mint" => AppText.Get("ShotToolsColorMint"),
        "sky" => AppText.Get("ShotToolsColorSky"),
        "lilac" => AppText.Get("ShotToolsColorLilac"),
        "bubblegum" => AppText.Get("ShotToolsColorBubblegum"),
        "tangerine" => AppText.Get("ShotToolsColorTangerine"),
        "lagoon" => AppText.Get("ShotToolsColorLagoon"),
        "plum" => AppText.Get("ShotToolsColorPlum"),
        "slate" => AppText.Get("ShotToolsColorSlate"),
        "sunset" => AppText.Get("ShotToolsColorSunset"),
        "ocean" => AppText.Get("ShotToolsColorOcean"),
        "candy" => AppText.Get("ShotToolsColorCandy"),
        "forest" => AppText.Get("ShotToolsColorForest"),
        "ember" => AppText.Get("ShotToolsColorEmber"),
        "aurora" => AppText.Get("ShotToolsColorAurora"),
        "peach" => AppText.Get("ShotToolsColorPeach"),
        "glacier" => AppText.Get("ShotToolsColorGlacier"),
        "neon" => AppText.Get("ShotToolsColorNeon"),
        "mango" => AppText.Get("ShotToolsColorMango"),
        "midnight" => AppText.Get("ShotToolsColorMidnight"),
        "prism" => AppText.Get("ShotToolsColorPrism"),
        "ivory" => AppText.Get("MarkUIIvory"),
        "sand" => AppText.Get("MarkUISand"),
        "rose" => AppText.Get("MarkUIRose"),
        "terracotta" => AppText.Get("MarkUITerracotta"),
        "sage" => AppText.Get("MarkUISage"),
        "olive" => AppText.Get("MarkUIOlive"),
        "navy" => AppText.Get("MarkUINavy"),
        "cobalt" => AppText.Get("MarkUICobalt"),
        "dawn" => AppText.Get("MarkUIDawn"),
        "dusk" => AppText.Get("MarkUIDusk"),
        "meadow" => AppText.Get("MarkUIMeadow"),
        "tide" => AppText.Get("MarkUITide"),
        "lavender" => AppText.Get("MarkUILavender"),
        "copper" => AppText.Get("MarkUICopper"),
        "arctic" => AppText.Get("MarkUIArctic"),
        "berry" => AppText.Get("ShotToolsColorBerry"),
        _ => swatch.Label,
    };

    private static Brush CreateFill(StudioSwatch swatch) =>
        swatch.Secondary is { } secondary
            ? new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = swatch.Primary, Offset = 0 },
                    new GradientStop { Color = secondary, Offset = 1 },
                },
            }
            : new SolidColorBrush(swatch.Primary);

    private void OnSwatchSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSwatches)
        {
            return;
        }

        if (e.AddedItems.Count > 0 && e.AddedItems[0] is GridViewItem { Tag: StudioSwatch swatch })
        {
            ViewModel.SelectSwatch(swatch);
        }

        // The two lists share one choice, and taking the selection off a swatch chooses nothing.
        SyncSwatches();
    }

    private void OnRingColorOpening(object sender, object args) => RingColorPicker.Color = ViewModel.ClickRingColor;

    private void OnApplyRingColor(object sender, RoutedEventArgs e)
    {
        ViewModel.SetClickRingColor(RingColorPicker.Color);
        RingColorFlyout.Hide();
    }

    private void OnBackgroundPrimaryColorChanged(object? sender, Color color) =>
        ViewModel.SetBackgroundPrimaryColor(color);

    private void OnBackgroundSecondaryColorChanged(object? sender, Color color) =>
        ViewModel.SetBackgroundSecondaryColor(color);

    private string? _backgroundImagePreviewPath;

    // The thumbnail is built here rather than in the view model so it stays free of WinUI types.
    private void SyncBackgroundImagePreview()
    {
        var path = ViewModel.BackgroundImagePath;
        if (string.Equals(path, _backgroundImagePreviewPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _backgroundImagePreviewPath = path;
        if (path is null)
        {
            BackgroundImagePreview.Source = null;
            return;
        }

        try
        {
            BackgroundImagePreview.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path))
            {
                DecodePixelWidth = 480,
                DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical,
            };
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            BackgroundImagePreview.Source = null;
        }
    }

    private void SyncSwatches()
    {
        _isSyncingSwatches = true;
        try
        {
            var presetId = ViewModel.BackgroundPresetId;
            Select(SolidSwatches, presetId);
            Select(GradientSwatches, presetId);
        }
        finally
        {
            _isSyncingSwatches = false;
        }
    }

    private static void Select(GridView grid, string? presetId)
    {
        GridViewItem? selected = null;
        foreach (var candidate in grid.Items)
        {
            if (candidate is GridViewItem { Tag: StudioSwatch swatch } item
                && string.Equals(swatch.Id, presetId, StringComparison.Ordinal))
            {
                selected = item;
                break;
            }
        }

        if (!ReferenceEquals(grid.SelectedItem, selected))
        {
            grid.SelectedItem = selected;
        }
    }
}
