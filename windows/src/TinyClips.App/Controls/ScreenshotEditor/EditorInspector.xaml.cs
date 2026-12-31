using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Editing;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>
/// The right-hand property panel: color/stroke/fill/text/counter/redaction controls plus the
/// export background/padding/corner/shadow section. Every control edit is forwarded to the shared
/// <see cref="EditorController"/>, which decides whether it applies to the selected annotation or
/// becomes the new tool default.
/// </summary>
public sealed partial class EditorInspector : UserControl
{
    private EditorController _controller = null!;
    private bool _inspectorInitializing = true;
    private string _strokeSliderLabel = AppText.Get("EditorControlStrokeText.Text");
    private string _strokeOpacityLabel = AppText.Get("EditorControlStrokeOpacityName.Header");
    private bool _bgInitializing;
    private bool _backgroundSelectionBusy;
    private bool _isBrowsingBackgroundImages;
    private ContentDialog? _backgroundColorDialog;
    private IAsyncOperation<ContentDialogResult>? _backgroundColorDialogOperation;

    public EditorInspector()
    {
        InitializeComponent();
        AnnotationColorPicker.GradientChanged += (_, preset) => _controller.SetStrokeGradient(preset);
        AnnotationColorPicker.CustomGradientChanged += (_, gradient) => _controller.SetStrokeGradient(gradient);
        FillColorPicker.GradientChanged += (_, preset) => SetFillGradient(preset.Expand());
        FillColorPicker.CustomGradientChanged += (_, gradient) => SetFillGradient(gradient);
    }

    internal event EventHandler? BackgroundImageRequested;
    internal event EventHandler<Models.BackgroundGalleryItem>? GalleryImageRequested;
    internal event EventHandler? ApplyCropRequested;
    internal event EventHandler? SelectAllCropRequested;
    internal event EventHandler? TextActionRequested;

    private void OnTextActionClick(object sender, RoutedEventArgs e) =>
        TextActionRequested?.Invoke(this, EventArgs.Empty);

    private void ShowTextShape(CalloutShape? shape, double pointerWidth, bool isSelected)
    {
        CalloutPointerWidthSlider.Visibility = shape.HasValue ? Visibility.Visible : Visibility.Collapsed;
        CalloutPointerWidthSlider.Value = pointerWidth;
        AutomaticPointerCheck.Visibility = !isSelected && shape.HasValue ? Visibility.Visible : Visibility.Collapsed;
        AutomaticPointerCheck.IsChecked = !_controller.CalloutPointerWidthOverride.HasValue;
        TextDefaultsPanel.Visibility = isSelected ? Visibility.Collapsed : Visibility.Visible;
        if (!isSelected)
        {
            var text = _controller.TextDefault;
            BoldToggle.IsChecked = text.Bold;
            ItalicToggle.IsChecked = text.Italic;
            UnderlineToggle.IsChecked = text.Underline;
            StrikeToggle.IsChecked = text.Strikethrough;
            TextAccentPicker.Color = text.Accent;
            AutomaticTextCheck.IsChecked = !text.Foreground.HasValue;
        }
        TextActionButton.Content = isSelected ? AppText.Get("EditorEditText") : AppText.Get("EditorAddText");
    }

    private void OnTextEmphasisChanged(object sender, RoutedEventArgs e) =>
        _controller.SetTextDefault(_controller.TextDefault with
        {
            Bold = BoldToggle.IsChecked == true, Italic = ItalicToggle.IsChecked == true,
            Underline = UnderlineToggle.IsChecked == true, Strikethrough = StrikeToggle.IsChecked == true,
        });

    private void OnTextAccentChanged(object? sender, Color color)
    {
        if (!_inspectorInitializing) _controller.SetTextAccent(color);
    }

    private void OnAutomaticTextChanged(object sender, RoutedEventArgs e)
    {
        var text = _controller.TextDefault;
        _controller.SetTextDefault(AutomaticTextCheck.IsChecked == true
            ? text with { Foreground = null, Box = text.Box with { Overrides = text.Box.Overrides & ~TextStyleOverrides.Foreground } }
            : text with { Foreground = text.Color, Box = text.Box.WithExplicitForeground() });
    }

    private void OnAutomaticPointerChanged(object sender, RoutedEventArgs e) =>
        _controller.SetTextDefault(_controller.TextDefault with
        { PointerWidth = AutomaticPointerCheck.IsChecked == true ? null : _controller.CalloutPointerWidthDefault });

    private void OnCalloutPointerWidthChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_inspectorInitializing) _controller.SetCalloutPointerWidth(e.NewValue);
    }

    internal event EventHandler<bool>? SensitiveTextRequested;

    private void OnFindSensitiveTextClick(object sender, RoutedEventArgs e) =>
        SensitiveTextRequested?.Invoke(this, ReferenceEquals(sender, FindNameOrPhraseButton));

    internal void SetCropSelectionAvailable(bool available) =>
        ApplyCropButton.IsEnabled = available;

    private void OnApplyCropClick(object sender, RoutedEventArgs e) =>
        ApplyCropRequested?.Invoke(this, EventArgs.Empty);

    private void OnSelectAllCropClick(object sender, RoutedEventArgs e) =>
        SelectAllCropRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>An applied crop clips markup to it, so it suspends canvas growth without changing the setting.</summary>
    private void SyncExpandCanvasCheck()
    {
        ExpandCanvasCheck.IsChecked = _controller.ExpandCanvasForAnnotations;
        ExpandCanvasCheck.IsEnabled = !_controller.HasAppliedCrop;
        var help = _controller.HasAppliedCrop
            ? AppText.Get("ShotToolsExpandDisabled")
            : AppText.Get("ShotToolsExpandHelp");
        ToolTipService.SetToolTip(ExpandCanvasCheck, help);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(ExpandCanvasCheck, help);
    }

    internal void SetBackgroundSelectionBusy(bool busy)
    {
        _backgroundSelectionBusy = busy;
        SyncBackgroundControls();
    }

    internal bool HasOpenBackgroundColorDialog => _backgroundColorDialog is not null;

    internal async Task DismissBackgroundColorDialogAsync()
    {
        var dialog = _backgroundColorDialog;
        var showOperation = _backgroundColorDialogOperation;
        if (dialog is null || showOperation is null)
        {
            return;
        }

        dialog.Hide();
        await showOperation;
    }

    internal void Attach(EditorController controller)
    {
        _controller = controller;
        if (controller.IsStyleDraft)
        {
            InspectorCard.Width = double.NaN;
            TextActionButton.Visibility = Visibility.Collapsed;
            BackgroundImageName.Visibility = ImageFileHint.Visibility = RemoveBackgroundImageButton.Visibility = Visibility.Collapsed;
            ((ComboBoxItem)BackgroundStyleChoice.Items[3]).Content = AppText.Get("EditorKeepBackdrop");
        }
        AppearancePicker.Configure("EditorText", showNames: false);
        AppearancePicker.ShapePicked += shape => { if (!_inspectorInitializing) _controller.SetTextShape(shape); };
        AppearancePicker.StylePicked += OnTextPresetPicked;

        AnnotationColorPicker.Color = controller.StrokeColor;
        NumberColorPicker.Color = controller.NumberTextColor;
        RedactionChoice.SelectedIndex = (int)controller.RedactionLevelDefault;
        RedactStyleChoice.SelectedIndex = (int)controller.RedactionStyleDefault;

        InitializeInspectorControls();
        InitializeShapeControls();
        InitializeBackgroundControls();
        InitializeEmojiControls();
        if (!controller.IsStyleDraft)
        {
            // A style changes the canvas and tool defaults, so the controls shown here are rebuilt.
            controller.LookApplied += (_, _) =>
            {
                _isBrowsingBackgroundImages = false;
                SyncBackgroundControls();
                if (_controller.SelectedAnnotation is { } selected) ShowForSelection(selected);
                else ShowForTool(_controller.Tool);
            };
        }
        SyncBackgroundControls();

        foreach (var slider in new[] { ImageOpacity, ImageRadius, ImageBlur, ImageShadowOpacity, ImageOffsetX, ImageOffsetY })
        {
            slider.GestureStarted += (_, _) => controller.BeginAnnotationEdit();
            slider.GestureCompleted += (_, _) => controller.EndAnnotationEdit();
            slider.RegisterPropertyChangedCallback(StudioSliderRow.ValueProperty, OnImageSliderChanged);
        }
        foreach (var slider in new[] { LensZoomSlider, LensSizeSlider })
        {
            slider.GestureStarted += (_, _) => controller.BeginAnnotationEdit();
            slider.GestureCompleted += (_, _) => controller.EndAnnotationEdit();
            slider.RegisterPropertyChangedCallback(Controls.Studio.StudioSliderRow.ValueProperty, OnLensSliderChanged);
        }
        // A drag of a shape slider is one undo step.
        foreach (var slider in new[] { ShapeCornerRadiusSlider, StarPointsSlider, StarPointinessSlider, PolygonSidesSlider })
        {
            slider.GestureStarted += (_, _) => controller.BeginAnnotationEdit();
            slider.GestureCompleted += (_, _) => controller.EndAnnotationEdit();
        }
        // SelectionChanged refreshes the controls once, after the new tool is active.
        if (controller.IsStyleDraft)
            controller.ToolChanged += (_, _) => PropertiesScroll.ChangeView(null, 0, null, disableAnimation: true);
        controller.EmojiChanged += (_, emoji) => SyncEmojiSelection(emoji);
        controller.PointerAppearanceChanged += (_, _) => SyncPointerControls();
        controller.AnnotationVisualInvalidated += (_, ann) =>
        {
            if (ann.Tool == EditTool.Magnify && ReferenceEquals(ann, _controller.SelectedAnnotation)) SyncLensControls();
            if (ann.Tool == EditTool.Pointer && ReferenceEquals(ann, _controller.SelectedAnnotation)
                && PointerSizeSlider.Value != ann.Bounds.Width)
            {
                SyncPointerSize();
            }

            // Keep the rotation slider in step with the on-canvas rotation grip.
            // Keep the arrow sliders in step with the on-canvas bend handle.
            if (ann.Tool == EditTool.Arrow
                && ReferenceEquals(ann, _controller.SelectedAnnotation)
                && Math.Abs(ArrowArcSlider.Value - Math.Round(ann.Arrow.Bend * 100)) >= 1)
            {
                ShowArrowShape(ann.Arrow);
            }

            if (ann.Tool.StoresRotation()
                && ReferenceEquals(ann, _controller.SelectedAnnotation)
                && Math.Abs(RotationSlider.Value - ann.Rotation) > 0.5)
            {
                _inspectorInitializing = true;
                RotationSlider.Value = ann.Rotation;
                UpdateInspectorHeaders();
                _inspectorInitializing = false;
            }
        };
        controller.BackgroundChanged += (_, _) =>
        {
            SyncBackgroundControls();
            UpdateExportFrameControls();
        };
        controller.TextDefaultsChanged += (_, _) =>
        {
            if (_controller.Tool == EditTool.Text && _controller.SelectedAnnotation is null)
            {
                var initializing = _inspectorInitializing;
                _inspectorInitializing = true;
                ShowTextDefaults();
                _inspectorInitializing = initializing;
            }
        };
        controller.ImageChanged += (_, _) => UpdateExportFrameControls();
        controller.SelectionChanged += (_, ann) =>
        {
            if (ann is not null)
            {
                ShowForSelection(ann);
            }
            else
            {
                ShowForTool(_controller.Tool);
            }
        };
        controller.AnnotationsStructureChanged += (_, _) =>
        {
            if (_controller.SelectedAnnotation is { } selected)
            {
                ShowForSelection(selected);
            }
            else
            {
                ShowForTool(_controller.Tool);
            }
        };

        ShowForTool(controller.Tool);
    }

    // -- Initialization --------------------------------------------------------------------

    private void InitializeInspectorControls()
    {
        _inspectorInitializing = true;

        foreach (var font in EditorFonts.Choices)
        {
            FontFamilyCombo.Items.Add(new ComboBoxItem { Content = font, Tag = font });
        }
        FontFamilyCombo.SelectedIndex = 0;

        StrokeSlider.Value = _controller.StrokeThickness;
        StrokeOpacitySlider.Value = AnnotationColorMath.Opacity(_controller.StrokeColor) * 100;
        BadgeOpacitySlider.Value = AnnotationColorMath.Opacity(_controller.StrokeColor) * 100;
        NumberSizeSlider.Value = _controller.NumberScale;
        FontSizeSlider.Value = _controller.TextFontSize;
        SyncTextBoxStyle(_controller.TextBoxStyleDefault);
        FillCheck.IsChecked = _controller.FillEnabled;
        FillColorPicker.Color = _controller.FillEnabled ? _controller.FillColor : Colors.Transparent;
        FillOpacitySlider.Value = _controller.FillEnabled
            ? AnnotationColorMath.Opacity(_controller.FillColor) * 100
            : 0;
        UpdateInspectorHeaders();

        _inspectorInitializing = false;
    }

    private void InitializeShapeControls()
    {
        _inspectorInitializing = true;
        foreach (var kind in Enum.GetValues<ShapeKind>())
        {
            var item = new ComboBoxItem
            {
                Tag = kind,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        ShapeIcon.Create(kind, ShapeOptions.Default, 16),
                        new TextBlock { Text = EditorToolbar.ShapeName(kind), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, EditorToolbar.ShapeName(kind));
            ShapeKindCombo.Items.Add(item);
        }
        _controller.ShapeDefaultsChanged += (_, _) =>
        {
            if (_controller.SelectedAnnotation is null && _controller.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape)
            {
                ShowShape(_controller.CurrentShapeKind, _controller.ShapeOptionsDefault, _controller.CornerRadiusDefault);
            }
        };
        _inspectorInitializing = false;
    }

    // Callers hold _inspectorInitializing, so loading the controls doesn't write back.
    private void ShowShape(ShapeKind? kind, ShapeOptions options, double cornerRadius)
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        ShapeSection.Visibility = kind is null ? Visibility.Collapsed : Visibility.Visible;
        if (kind is { } shown)
        {
            ShapeKindCombo.SelectedIndex = (int)shown;
            ShapeCornerRadiusSlider.Visibility = shown == ShapeKind.Rectangle ? Visibility.Visible : Visibility.Collapsed;
            StarPointsSlider.Visibility = StarPointinessSlider.Visibility =
                shown == ShapeKind.Star ? Visibility.Visible : Visibility.Collapsed;
            PolygonSidesSlider.Visibility = shown == ShapeKind.Polygon ? Visibility.Visible : Visibility.Collapsed;
            ShapeCornerRadiusSlider.Value = cornerRadius;
            StarPointsSlider.Value = options.StarPoints;
            StarPointinessSlider.Value = Math.Round((1 - options.StarInnerRatio) * 100);
            PolygonSidesSlider.Value = options.PolygonSides;
            UpdateShapeHeaders();
        }
        _inspectorInitializing = wasInitializing;
    }

    private static string HeaderValue(string label, object value) => AppText.Format("ShotToolsHeaderValue", label, value);
    private static string Pixels(double value) => AppText.Format("ShotToolsPixels", value);
    private static string Percent(double value) => AppText.Format("ShotToolsPercent", value);

    private void UpdateShapeHeaders()
    {
        ShapeCornerRadiusSlider.ValueText = Pixels((int)ShapeCornerRadiusSlider.Value);
        StarPointsSlider.ValueText = $"{(int)StarPointsSlider.Value}";
        StarPointinessSlider.ValueText = Percent((int)StarPointinessSlider.Value);
        PolygonSidesSlider.ValueText = $"{(int)PolygonSidesSlider.Value}";
        ShapeCornerRadiusSlider.Header = HeaderValue(AppText.Get("EditorControlCornerRadiusName.Header"), ShapeCornerRadiusSlider.ValueText);
        StarPointsSlider.Header = HeaderValue(AppText.Get("EditorControlPointsName.Header"), StarPointsSlider.ValueText);
        StarPointinessSlider.Header = HeaderValue(AppText.Get("EditorControlPointinessName.Header"), StarPointinessSlider.ValueText);
        PolygonSidesSlider.Header = HeaderValue(AppText.Get("EditorControlSidesName.Header"), PolygonSidesSlider.ValueText);
    }

    private void OnShapeKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorInitializing || ShapeKindCombo.SelectedItem is not ComboBoxItem { Tag: ShapeKind kind })
        {
            return;
        }

        _controller.SetShapeKind(kind);
    }

    private void OnShapeCornerRadiusChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetRectangleCornerRadius(e.NewValue);
        UpdateShapeHeaders();
    }

    private void OnShapeOptionsChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        // Do not round another variant's hidden slider back into the working recipe.
        var options = _controller.SelectedAnnotation?.ShapeOptions ?? _controller.ShapeOptionsDefault;
        _controller.SetShapeOptions(ReferenceEquals(sender, PolygonSidesSlider) ? options with { PolygonSides = (int)e.NewValue }
            : ReferenceEquals(sender, StarPointsSlider) ? options with { StarPoints = (int)e.NewValue }
            : options with { StarInnerRatio = 1 - e.NewValue / 100 });
        UpdateShapeHeaders();
    }

    private void UpdateInspectorHeaders()
    {
        // Read the sliders, which hold the selection's values while one is shown.
        StrokeSlider.Header = HeaderValue(_strokeSliderLabel, Pixels((int)StrokeSlider.Value));
        OutlineSlider.Header = HeaderValue(AppText.Get("EditorControlStrokeText.Text"),
            OutlineSlider.Value > 0 ? Pixels((int)OutlineSlider.Value) : AppText.Get("EditorControlNoneContent.Content"));
        StrokeOpacitySlider.Header = HeaderValue(_strokeOpacityLabel, Percent(Math.Round(StrokeOpacitySlider.Value)));
        BadgeOpacitySlider.Header = HeaderValue(AppText.Get("EditorControlBadgeOpacityName.Header"), Percent(Math.Round(BadgeOpacitySlider.Value)));
        FillOpacitySlider.Header = HeaderValue(AppText.Get("EditorControlFillOpacityName.Header"), Percent(Math.Round(FillOpacitySlider.Value)));
        OutlineOpacitySlider.Header = HeaderValue(AppText.Get("EditorControlStrokeOpacityName.Header"), Percent(Math.Round(OutlineOpacitySlider.Value)));
        TextBackgroundOpacitySlider.Header = HeaderValue(AppText.Get("EditorControlFillOpacityName.Header"), Percent(Math.Round(TextBackgroundOpacitySlider.Value)));
        NumberSizeSlider.Header = HeaderValue(AppText.Get("EditorControlBadgeSizeName.Header"), Percent(Math.Round(NumberSizeSlider.Value * 100)));
        FontSizeSlider.Header = HeaderValue(AppText.Get("EditorControlFontSizeName.Header"), Pixels((int)FontSizeSlider.Value));
        RotationSlider.Header = HeaderValue(AppText.Get("EditorControlRotationName.Header"), $"{(int)Math.Round(RotationSlider.Value)}°");
    }

    private void SyncPrimaryFillOpacity(Color color)
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        AnnotationColorPicker.Color = color;
        BadgeOpacitySlider.Value = AnnotationColorMath.Opacity(color) * 100;
        StrokeOpacitySlider.Value = AnnotationColorMath.Opacity(color) * 100;
        _inspectorInitializing = wasInitializing;
    }

    private void SyncFillOpacityControls()
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;

        var primaryColor = _controller.SelectedAnnotation?.Color ??
            (_controller.Tool == EditTool.Text ? _controller.TextColorDefault : _controller.StrokeColor);
        AnnotationColorPicker.Color = primaryColor;
        var tool = _controller.SelectedAnnotation?.Tool ?? _controller.Tool;
        AnnotationColorPicker.ShowGradients(tool.UsesGradient(), _controller.CurrentGradient, _controller.CurrentStrokeGradient);
        BadgeOpacitySlider.Value = AnnotationColorMath.Opacity(primaryColor) * 100;
        StrokeOpacitySlider.Value = AnnotationColorMath.Opacity(primaryColor) * 100;

        var fillColor = _controller.SelectedAnnotation is { } fillable && fillable.Tool.UsesFill(fillable.Shape)
            ? fillable.FillColor
            : _controller.FillEnabled ? _controller.FillColor : Colors.Transparent;
        FillColorPicker.Color = fillColor.A > 0 ? fillColor : Colors.Transparent;
        FillColorPicker.ShowFillGradients(tool.UsesFill(_controller.SelectedAnnotation?.Shape ?? _controller.CurrentShapeKind),
            _controller.CurrentFillGradient);
        FillOpacitySlider.Value = fillColor.A > 0
            ? AnnotationColorMath.Opacity(fillColor) * 100
            : 0;
        FillCheck.IsChecked = fillColor.A > 0;

        var textBackground = CurrentTextBoxStyle().BackgroundColor;
        TextBackgroundColorPicker.Color = textBackground;
        TextBackgroundOpacitySlider.Value = AnnotationColorMath.Opacity(textBackground) * 100;

        _inspectorInitializing = wasInitializing;
    }

    private void InitializeEmojiControls()
    {
        // Hand XAML a List<string>, not EmojiAnnotationMath.Common itself: that is a collection
        // expression typed as IReadOnlyList<string>, whose compiler-generated runtime type has no
        // WinRT collection interfaces under NativeAOT, so the ItemsSource setter throws.
        CommonEmojiGrid.ItemsSource = EmojiAnnotationMath.Common.ToList();
        SyncEmojiSelection(_controller.EmojiDefault);
    }

    private void SyncEmojiSelection(string emoji)
    {
        SelectedEmojiText.Text = emoji;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SelectedEmojiText, AppText.Format("ShotToolsSelectedEmoji", emoji));

        var recent = _controller.RecentEmoji;
        RecentEmojiGrid.ItemsSource = recent.ToList();
        RecentEmojiPanel.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InitializeBackgroundControls()
    {
        _bgInitializing = true;

        foreach (var preset in EditorController.SolidPresets)
        {
            SolidPresetGrid.Items.Add(CreatePresetSwatch(preset));
        }

        foreach (var preset in EditorController.GradientPresets)
        {
            GradientPresetGrid.Items.Add(CreatePresetSwatch(preset));
        }

        BackgroundStyleChoice.SelectedIndex = 0;
        GradientDirectionSlider.Value = _controller.GradientDirectionDegrees;
        PaddingSlider.Value = _controller.CanvasPadding;
        SyncExpandCanvasCheck();
        CornerSlider.Value = _controller.CanvasCornerRadius;
        ShadowSlider.Value = _controller.CanvasShadow;
        ExportFrameCombo.SelectedIndex = (int)_controller.FramePreset;
        SyncAlignmentGrid();
        UpdateSliderHeaders();
        UpdateBackgroundStyleUi();
        UpdateExportFrameControls();

        _bgInitializing = false;
    }

    private Button CreatePresetSwatch(BackgroundPreset preset)
    {
        Brush fill = preset.Style == ExportBackgroundStyle.Gradient && preset.Secondary is { } secondary
            ? new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = preset.Primary, Offset = 0 },
                    new GradientStop { Color = secondary, Offset = 1 },
                },
            }
            : new SolidColorBrush(preset.Primary);

        var button = new Button
        {
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = fill,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
            Tag = preset,
        };
        var label = preset.Id switch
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
            _ => preset.Label,
        };
        ToolTipService.SetToolTip(button, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, AppText.Format("ShotToolsBackgroundName", label));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, $"EditorBackgroundPreset_{preset.Id}");
        button.Click += OnPresetSwatchClick;
        return button;
    }

    // -- Tool / selection panels -------------------------------------------------------------

    private void ShowForTool(EditTool tool)
    {
        _inspectorInitializing = true;
        Visibility = Visibility.Visible;

        var shapeKind = tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape
            ? _controller.CurrentShapeKind
            : (ShapeKind?)null;
        var showsStroke = tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Arrow
            or EditTool.Line or EditTool.Pen;
        var showsFill = shapeKind is { } fillKind && tool.UsesFill(fillKind);
        var showsColor = tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Arrow
            or EditTool.Line or EditTool.Pen or EditTool.Counter;
        var showsText = tool is EditTool.Text;
        var showsNumber = tool is EditTool.Counter;
        var showsRedact = tool is EditTool.Redact;
        var showsArrowStyle = tool is EditTool.Arrow;
        var showsEmoji = tool is EditTool.Emoji;
        var showsBackground = tool is EditTool.Background;
        var showsCrop = tool is EditTool.Crop;
        var showsPointer = tool is EditTool.Pointer;

        SelectHintSection.Visibility = tool == EditTool.Select
            ? Visibility.Visible
            : Visibility.Collapsed;
        CropSection.Visibility = showsCrop ? Visibility.Visible : Visibility.Collapsed;
        ColorSection.Visibility = showsColor ? Visibility.Visible : Visibility.Collapsed;
        ShowColorLabel(tool);
        ShowOutline(tool, _controller.OutlineColorDefault, _controller.OutlineWidthDefault);
        StrokeSection.Visibility = showsStroke ? Visibility.Visible : Visibility.Collapsed;
        ArrowStyleSection.Visibility = showsArrowStyle ? Visibility.Visible : Visibility.Collapsed;
        ShowStrokeEnds(
            tool,
            _controller.StartCapDefault,
            _controller.EndCapDefault,
            _controller.LineJoinDefault,
            _controller.StrokeAlignmentDefault,
            shapeKind ?? ShapeKind.Rectangle);
        ShowShape(shapeKind, _controller.ShapeOptionsDefault, _controller.CornerRadiusDefault);
        FillSection.Visibility = showsFill ? Visibility.Visible : Visibility.Collapsed;
        TextSection.Visibility = showsText ? Visibility.Visible : Visibility.Collapsed;
        CounterSection.Visibility = showsNumber ? Visibility.Visible : Visibility.Collapsed;
        RedactSection.Visibility = showsRedact ? Visibility.Visible : Visibility.Collapsed;
        SensitiveTextSection.Visibility = showsRedact && !_controller.IsStyleDraft ? Visibility.Visible : Visibility.Collapsed;
        EmojiSection.Visibility = showsEmoji ? Visibility.Visible : Visibility.Collapsed;
        PointerSection.Visibility = showsPointer ? Visibility.Visible : Visibility.Collapsed;
        ShowImageControls(tool);
        MagnifySection.Visibility = tool == EditTool.Magnify ? Visibility.Visible : Visibility.Collapsed;
        if (tool == EditTool.Magnify) SyncLensControls();
        SpotlightSection.Visibility = tool == EditTool.Spotlight ? Visibility.Visible : Visibility.Collapsed;
        if (tool == EditTool.Spotlight) SyncSpotlightControls();
        PointerPlaceAtCenterButton.Visibility = _controller.IsStyleDraft ? Visibility.Collapsed : Visibility.Visible;
        BackgroundSection.Visibility = showsBackground ? Visibility.Visible : Visibility.Collapsed;
        RotationSection.Visibility = Visibility.Collapsed;
        if (showsPointer)
        {
            SyncPointerControls();
        }

        if (showsEmoji)
        {
            SyncEmojiSelection(_controller.EmojiDefault);
        }

        if (showsArrowStyle)
        {
            ShowArrowShape(_controller.ArrowDefault);
        }

        // A selection shown earlier left its values in these controls; show what the tool draws.
        if (showsStroke)
        {
            StrokeSlider.Value = _controller.StrokeThickness;
        }
        if (showsFill)
        {
            FillCheck.IsChecked = _controller.FillEnabled;
            FillColorPicker.Color = _controller.FillEnabled ? _controller.FillColor : Colors.Transparent;
        }
        if (showsNumber)
        {
            NumberSizeSlider.Value = _controller.NumberScale;
            NumberColorPicker.Color = _controller.NumberTextColor;
        }

        if (showsRedact)
        {
            RedactStyleChoice.SelectedIndex = (int)_controller.RedactionStyleDefault;
            RedactionChoice.IsEnabled = _controller.RedactionStyleDefault != RedactionStyle.Solid;
            RedactionChoice.SelectedIndex = (int)_controller.RedactionLevelDefault;
        }
        if (showsText) ShowTextDefaults();
        SyncFillOpacityControls();

        InspectorTitle.Text = tool switch
        {
            EditTool.Select => AppText.Get("EditorSelectMoveHeading"),
            EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape => EditorToolbar.ShapeName(_controller.CurrentShapeKind),
            _ => EditorToolbar.ToolName(tool),
        };

        UpdateInspectorHeaders();
        _inspectorInitializing = false;
    }

    // A selected item owns the inspector even while its drawing tool stays active.
    private void ShowForSelection(Annotation ann)
    {
        _inspectorInitializing = true;
        Visibility = Visibility.Visible;

        var isShape = ann.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Arrow
            or EditTool.Line or EditTool.Pen;
        var isFillable = ann.Tool.UsesFill(ann.Shape);
        var isText = ann.Tool is EditTool.Text or EditTool.Callout;
        var isCounter = ann.Tool is EditTool.Counter;
        var isRedact = ann.Tool is EditTool.Redact;
        var isArrow = ann.Tool is EditTool.Arrow;
        var isEmoji = ann.Tool is EditTool.Emoji;
        var isPointer = ann.Tool is EditTool.Pointer;
        var hasColor = isShape || isCounter;

        SelectHintSection.Visibility = Visibility.Collapsed;
        CropSection.Visibility = Visibility.Collapsed;
        ColorSection.Visibility = hasColor ? Visibility.Visible : Visibility.Collapsed;
        ShowColorLabel(ann.Tool);
        ShowOutline(ann.Tool, ann.OutlineColor, ann.OutlineWidth);
        StrokeSection.Visibility = isShape ? Visibility.Visible : Visibility.Collapsed;
        ArrowStyleSection.Visibility = isArrow ? Visibility.Visible : Visibility.Collapsed;
        ShowStrokeEnds(ann.Tool, ann.StartCap, ann.EndCap, ann.LineJoin, ann.StrokeAlignment, ann.Shape);
        ShowShape(ann.ShapeOutlineKind, ann.ShapeOptions, ann.CornerRadius);
        FillSection.Visibility = isFillable ? Visibility.Visible : Visibility.Collapsed;
        TextSection.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
        CounterSection.Visibility = isCounter ? Visibility.Visible : Visibility.Collapsed;
        RedactSection.Visibility = isRedact ? Visibility.Visible : Visibility.Collapsed;
        SensitiveTextSection.Visibility = _controller.Tool == EditTool.Redact ? Visibility.Visible : Visibility.Collapsed;
        EmojiSection.Visibility = isEmoji ? Visibility.Visible : Visibility.Collapsed;
        PointerSection.Visibility = isPointer ? Visibility.Visible : Visibility.Collapsed;
        ShowImageControls(ann.Tool);
        MagnifySection.Visibility = ann.Tool == EditTool.Magnify ? Visibility.Visible : Visibility.Collapsed;
        if (ann.Tool == EditTool.Magnify) SyncLensControls();
        SpotlightSection.Visibility = ann.Tool == EditTool.Spotlight ? Visibility.Visible : Visibility.Collapsed;
        if (ann.Tool == EditTool.Spotlight) SyncSpotlightControls();
        PointerPlaceAtCenterButton.Visibility = _controller.Tool == EditTool.Pointer ? Visibility.Visible : Visibility.Collapsed;
        if (isPointer)
        {
            SyncPointerControls();
        }
        BackgroundSection.Visibility = Visibility.Collapsed;
        var isRotatable = ann.Tool.StoresRotation();
        RotationSection.Visibility = isRotatable ? Visibility.Visible : Visibility.Collapsed;
        var selectedName = ann.ShapeOutlineKind is { } selectedShape
            ? EditorToolbar.ShapeName(selectedShape)
            : EditorToolbar.ToolName(ann.Tool.ToolbarTool());
        InspectorTitle.Text = AppText.Format("EditorSelectionHeading", selectedName);

        if (isRotatable)
        {
            RotationSlider.Value = ann.Rotation;
        }
        if (isEmoji)
        {
            SyncEmojiSelection(ann.Text);
        }

        if (isArrow)
        {
            ShowArrowShape(ann.Arrow);
        }

        if (hasColor)
        {
            AnnotationColorPicker.Color = ann.Color;
        }
        if (isShape)
        {
            StrokeSlider.Value = ann.Thickness;
        }
        if (isFillable)
        {
            var hasFill = ann.FillColor.A > 0;
            FillCheck.IsChecked = hasFill;
            FillColorPicker.Color = hasFill ? ann.FillColor : Colors.Transparent;
        }
        if (isText)
        {
            ShowTextShape(ann.TextShape, ann.PointerWidth, isSelected: true);
            FontSizeSlider.Value = ann.FontSize;
            SelectFontInCombo(ann.FontFamily);
            SyncTextBoxStyle(ann.TextBoxStyle);
        }
        if (isCounter)
        {
            NumberSizeSlider.Value = ann.SizeScale;
            NumberColorPicker.Color = ann.TextColor;
        }
        if (isRedact)
        {
            RedactionChoice.SelectedIndex = (int)ann.Redaction;
            RedactStyleChoice.SelectedIndex = (int)ann.RedactStyle;
            RedactionChoice.IsEnabled = ann.RedactStyle != RedactionStyle.Solid;
        }

        SyncFillOpacityControls();
        UpdateInspectorHeaders();
        _inspectorInitializing = false;
    }

    private void ShowImageControls(EditTool tool)
    {
        ImageSection.Visibility = tool == EditTool.Image ? Visibility.Visible : Visibility.Collapsed;
        if (tool != EditTool.Image) return;
        var appearance = _controller.ImageForInspector;
        var shadow = appearance.DropShadow;
        ImageOpacity.Value = appearance.Opacity * 100;
        ImageRadius.Value = appearance.CornerRadius;
        ImageShadow.IsChecked = shadow.Enabled;
        ImageBlur.Value = shadow.Blur;
        ImageShadowOpacity.Value = shadow.Opacity * 100;
        ImageOffsetX.Value = shadow.OffsetX;
        ImageOffsetY.Value = shadow.OffsetY;
        UpdateImageValues();
    }

    private void UpdateImageValues()
    {
        ImageShadowSettings.Visibility = ImageShadow.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ImageRadius.ValueText = Pixels(ImageRadius.Value);
        ImageBlur.ValueText = Pixels(ImageBlur.Value);
        ImageOpacity.ValueText = Percent(Math.Round(ImageOpacity.Value));
        ImageShadowOpacity.ValueText = Percent(Math.Round(ImageShadowOpacity.Value));
        ImageOffsetX.ValueText = Pixels(ImageOffsetX.Value);
        ImageOffsetY.ValueText = Pixels(ImageOffsetY.Value);
    }

    private void OnImageSliderChanged(DependencyObject sender, DependencyProperty property) => UpdateImageAppearance();
    private void OnImageShadowChanged(object sender, RoutedEventArgs e) => UpdateImageAppearance();

    private void UpdateImageAppearance()
    {
        if (_inspectorInitializing || ImageSection.Visibility != Visibility.Visible) return;
        _controller.SetImageAppearance(new ScreenshotImageAppearance
        {
            Opacity = ImageOpacity.Value / 100,
            CornerRadius = ImageRadius.Value,
            DropShadow = new(ImageShadow.IsChecked == true, ImageBlur.Value, ImageShadowOpacity.Value / 100,
                ImageOffsetX.Value, ImageOffsetY.Value),
        });
        UpdateImageValues();
    }

    private void SyncLensControls()
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        var lens = _controller.LensForInspector;
        LensZoomSlider.Value = lens.Zoom;
        LensZoomSlider.ValueText = $"{lens.Zoom:0.#}×";
        LensSizeSlider.Value = _controller.LensSizePercent;
        LensSizeSlider.ValueText = Percent(LensSizeSlider.Value);
        LensOpticsSwitch.IsOn = lens.GlassOptics;
        _inspectorInitializing = wasInitializing;
    }

    private void OnLensSliderChanged(DependencyObject sender, DependencyProperty property)
    {
        if (_inspectorInitializing) return;
        if (sender == LensSizeSlider)
            _controller.UpdateLens(_controller.LensForInspector, LensSizeSlider.Value);
        else
            _controller.UpdateLens(_controller.LensForInspector with { Zoom = LensZoomSlider.Value });
        SyncLensControls();
    }

    private void OnLensOpticsChanged(object sender, RoutedEventArgs e)
    {
        if (!_inspectorInitializing)
            _controller.UpdateLens(_controller.LensForInspector with { GlassOptics = LensOpticsSwitch.IsOn });
    }

    private void SyncSpotlightControls()
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        var spotlight = _controller.SpotlightForInspector;
        SpotlightShapeChoice.SelectedIndex = (int)spotlight.Shape;
        SpotlightTintPicker.Color = spotlight.Color;
        SpotlightOpacitySlider.Value = Math.Round(spotlight.Opacity * 100);
        SpotlightBackgroundSwitch.IsOn = spotlight.IncludeBackground;
        _inspectorInitializing = wasInitializing;
    }

    private void OnSpotlightShapeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(SpotlightShapeChoice)) return;
        _controller.SetSpotlightShape(SpotlightShapeChoice.SelectedIndex == 1 ? SpotlightShape.Ellipse : SpotlightShape.Rectangle);
    }

    private void OnSpotlightTintChanged(object? sender, Color color)
    {
        if (!_inspectorInitializing) _controller.SetSpotlightColor(color);
    }

    private void OnSpotlightOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_inspectorInitializing) _controller.SetSpotlightOpacity(e.NewValue / 100);
    }

    private void OnSpotlightBackgroundToggled(object sender, RoutedEventArgs e)
    {
        if (!_inspectorInitializing) _controller.SetSpotlightIncludeBackground(SpotlightBackgroundSwitch.IsOn);
    }

    private void SyncPointerControls()
    {
        var pointer = _controller.PointerForInspector;
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        PointerStyleChoice.SelectedIndex = (int)pointer.Style;
        SyncPointerSize();
        PointerFillColorPicker.Color = pointer.Fill;
        PointerFillOpacitySlider.Value = AnnotationColorMath.Opacity(pointer.Fill) * 100;
        PointerStrokeColorPicker.Color = pointer.Stroke;
        PointerStrokeOpacitySlider.Value = AnnotationColorMath.Opacity(pointer.Stroke) * 100;
        PointerStrokeWidthSlider.Value = pointer.StrokeWidth;
        PointerShadowCheck.IsChecked = pointer.Shadow.Enabled;
        UpdatePointerHeaders();
        _inspectorInitializing = wasInitializing;
    }

    private void UpdatePointerHeaders()
    {
        PointerFillOpacitySlider.Header = HeaderValue(AppText.Get("EditorControlFillOpacityName.Header"), Percent(Math.Round(PointerFillOpacitySlider.Value)));
        PointerStrokeOpacitySlider.Header = HeaderValue(AppText.Get("EditorControlStrokeOpacityName.Header"), Percent(Math.Round(PointerStrokeOpacitySlider.Value)));
        PointerStrokeWidthSlider.Header = HeaderValue(AppText.Get("EditorControlStrokeWidthNamePointerStrokeWidthSlider.Header"),
            PointerStrokeWidthSlider.Value > 0 ? Pixels((int)PointerStrokeWidthSlider.Value) : AppText.Get("EditorControlNoneContent.Content"));
    }

    private void SyncPointerSize()
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        PointerSizeSlider.Minimum = EmojiAnnotationMath.MinimumSidePixels;
        PointerSizeSlider.Maximum = _controller.MaximumPointerSize;
        PointerSizeSlider.Value = _controller.PointerSizeForInspector;
        PointerSizeSlider.Header = HeaderValue(AppText.Get("EditorControlSizeTitle.Title"), Pixels(Math.Round(PointerSizeSlider.Value)));
        _inspectorInitializing = wasInitializing;
    }

    private void OnPointerSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_inspectorInitializing)
        {
            _controller.SetPointerSize(e.NewValue);
            SyncPointerSize();
        }
    }

    private void OnPointerStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorInitializing || PointerStyleChoice.SelectedIndex < 0)
        {
            return;
        }
        var style = (PointerStyle)PointerStyleChoice.SelectedIndex;
        _controller.SetPointerAppearance(a => a with { Style = style });
    }

    private void OnPointerFillColorChanged(object? sender, Color color)
    {
        if (!_inspectorInitializing)
        {
            _controller.SetPointerAppearance(a => a with { Fill = color });
        }
    }

    private void OnPointerStrokeColorChanged(object? sender, Color color)
    {
        if (!_inspectorInitializing)
        {
            _controller.SetPointerAppearance(a => a with { Stroke = color });
        }
    }

    private void OnPointerSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        var value = e.NewValue;
        Func<PointerAppearance, PointerAppearance>? change = sender switch
        {
            _ when ReferenceEquals(sender, PointerFillOpacitySlider) =>
                a => a with { Fill = AnnotationColorMath.WithOpacity(a.Fill, value / 100, Colors.White) },
            _ when ReferenceEquals(sender, PointerStrokeOpacitySlider) =>
                a => a with { Stroke = AnnotationColorMath.WithOpacity(a.Stroke, value / 100, Colors.Black) },
            _ when ReferenceEquals(sender, PointerStrokeWidthSlider) => a => a with { StrokeWidth = value },
            _ => null,
        };
        if (change is not null)
        {
            _controller.SetPointerAppearance(change);
        }
        UpdatePointerHeaders();
    }

    private void OnPointerShadowToggled(object sender, RoutedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }
        var enabled = PointerShadowCheck.IsChecked == true;
        _controller.SetPointerAppearance(a => a with { Shadow = a.Shadow with { Enabled = enabled } });
    }

    private void OnPointerPlaceAtCenterClick(object sender, RoutedEventArgs e) =>
        _controller.PlacePointerAtCenter();

    private void ShowTextDefaults()
    {
        ShowTextShape(_controller.TextShapeDefault, _controller.CalloutPointerWidthDefault, isSelected: false);
        FontSizeSlider.Value = _controller.TextFontSize;
        SelectFontInCombo(_controller.TextFontFamily);
        SyncTextBoxStyle(_controller.TextBoxStyleDefault);
        UpdateInspectorHeaders();
    }

    private void SelectFontInCombo(string font)
    {
        for (var i = 0; i < FontFamilyCombo.Items.Count; i++)
        {
            if (FontFamilyCombo.Items[i] is ComboBoxItem { Tag: string f } && f == font)
            {
                FontFamilyCombo.SelectedIndex = i;
                return;
            }
        }
    }

    private bool _isCustomTextStyle;
    private Annotation? _detailsOwner;

    private void SyncTextBoxStyle(TextBoxStyle style)
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        var selected = _controller.SelectedAnnotation;
        var shape = selected is null ? _controller.TextShapeDefault : selected.TextShape;
        var color = selected?.Color ?? _controller.TextColorDefault;
        var custom = AppearancePicker.Show(shape, style, color, _controller.Labels.For(shape).Accent,
            selected?.FontSize ?? _controller.TextFontSize) == TextBoxPreset.Custom;
        if (custom != _isCustomTextStyle || selected != _detailsOwner) TextDetailsExpander.IsExpanded = custom;
        _isCustomTextStyle = custom;
        _detailsOwner = selected;
        TextInkPicker.Color = color;
        TextCornerRadiusSlider.Visibility = CalloutAppearance.ShowsRadius(shape, style) ? Visibility.Visible : Visibility.Collapsed;
        TextBackgroundColorPicker.Color = style.BackgroundColor;
        TextBorderColorPicker.Color = style.BorderColor;
        TextBorderWidthSlider.Value = style.BorderWidth;
        TextPaddingSlider.Value = style.Padding;
        TextCornerRadiusSlider.Value = style.CornerRadius;
        TextBackgroundOpacitySlider.Value = AnnotationColorMath.Opacity(style.BackgroundColor) * 100;
        TextBorderWidthSlider.Header = HeaderValue(AppText.Get("EditorControlOutlineWidthHeader.Header"), Pixels((int)style.BorderWidth));
        TextPaddingSlider.Header = HeaderValue(AppText.Get("EditorControlPaddingHeader.Header"), Pixels((int)style.Padding));
        TextCornerRadiusSlider.Header = HeaderValue(AppText.Get("EditorControlCornerRadiusHeader.Header"), Pixels((int)style.CornerRadius));
        _inspectorInitializing = wasInitializing;
    }

    // -- Style handlers ----------------------------------------------------------------------

    private void OnColorChanged(object? sender, Color color)
    {
        if (!_inspectorInitializing)
        {
            _controller.SetStrokeColor(color);
            if (_controller.SelectedAnnotation?.Tool.ToolbarTool() == EditTool.Text)
                SyncTextBoxStyle(CurrentTextBoxStyle());
            SyncPrimaryFillOpacity(color);
        }
    }

    private void OnBadgeOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetStrokeOpacity(e.NewValue / 100);
        SyncPrimaryFillOpacity(_controller.SelectedAnnotation?.Color ?? _controller.StrokeColor);
        UpdateInspectorHeaders();
    }

    private void OnStrokeOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetStrokeOpacity(e.NewValue / 100);
        SyncPrimaryFillOpacity(_controller.SelectedAnnotation?.Color ?? _controller.StrokeColor);
        UpdateInspectorHeaders();
    }

    private void OnNumberColorChanged(object? sender, Color color)
    {
        if (!_inspectorInitializing)
        {
            _controller.SetNumberColor(color);
        }
    }

    private void OnStrokeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetStrokeThickness(e.NewValue);
        UpdateInspectorHeaders();
    }

    /// <summary>
    /// Names the color and width controls for the tool. Arrows and lines are filled bodies, so
    /// their color is the fill and their width the body's size, with the stroke as an outline;
    /// other shapes' color sits right above their stroke width.
    /// </summary>
    private void ShowColorLabel(EditTool tool)
    {
        var label = tool.UsesOutline() ? AppText.Get("EditorControlFillText.Text")
            : tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Pen ? AppText.Get("EditorControlStrokeColorText.Text")
            : AppText.Get("EditorControlColorText.Text");
        var usesPrimarySize = tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Arrow
            or EditTool.Line or EditTool.Pen;
        _strokeOpacityLabel = tool.UsesOutline() ? AppText.Get("EditorControlFillOpacityName.Header") : AppText.Get("EditorControlStrokeOpacityName.Header");
        ColorLabel.Text = label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AnnotationColorPicker, label);
        StrokeOpacitySlider.Visibility = usesPrimarySize ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            StrokeOpacitySlider,
            _strokeOpacityLabel);
        _strokeSliderLabel = tool.UsesOutline() ? AppText.Get("EditorControlSizeTitle.Title") : AppText.Get("EditorControlStrokeText.Text");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StrokeSlider,
            tool.UsesOutline() ? _strokeSliderLabel : AppText.Get("EditorControlStrokeWidthNamePointerStrokeWidthSlider.Header"));
    }

    // Callers hold _inspectorInitializing, so loading the controls doesn't write back.
    private void ShowOutline(EditTool tool, Color color, double width)
    {
        OutlineSection.Visibility = tool.UsesOutline() ? Visibility.Visible : Visibility.Collapsed;
        OutlineColorPicker.Color = color;
        OutlineSlider.Value = width;
        OutlineOpacitySlider.Value = AnnotationColorMath.Opacity(color) * 100;
    }

    private void OnOutlineColorChanged(object? sender, Color color)
    {
        if (!_inspectorInitializing)
        {
            _controller.SetOutlineColor(color);
            SyncOutlineOpacity(color);
        }
    }

    private void OnOutlineOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetOutlineOpacity(e.NewValue / 100);
        var color = _controller.SelectedAnnotation is { } selected && selected.Tool.UsesOutline()
            ? selected.OutlineColor
            : _controller.OutlineColorDefault;
        SyncOutlineOpacity(color);
        UpdateInspectorHeaders();
    }

    private void SyncOutlineOpacity(Color color)
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        OutlineColorPicker.Color = color;
        OutlineOpacitySlider.Value = AnnotationColorMath.Opacity(color) * 100;
        _inspectorInitializing = wasInitializing;
    }

    private void OnOutlineWidthChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetOutlineWidth(e.NewValue);
        UpdateInspectorHeaders();
    }

    // Callers hold _inspectorInitializing, so loading the choices doesn't write back.
    private void ShowStrokeEnds(EditTool tool, StrokeCap startCap, StrokeCap endCap, StrokeJoin join, StrokeAlignment alignment, ShapeKind shape)
    {
        StrokeAlignmentSection.Visibility = tool.UsesAlignment(shape) ? Visibility.Visible : Visibility.Collapsed;
        StrokeAlignmentChoice.SelectedIndex = (int)alignment;
        StartCapSection.Visibility = tool.UsesStartCap() ? Visibility.Visible : Visibility.Collapsed;
        EndCapSection.Visibility = tool.UsesEndCap() ? Visibility.Visible : Visibility.Collapsed;
        StrokeAdvancedExpander.Visibility = tool.UsesJoin() ? Visibility.Visible : Visibility.Collapsed;
        ArrowAdvancedPanel.Visibility = tool == EditTool.Arrow ? Visibility.Visible : Visibility.Collapsed;
        StartCapChoice.SelectedIndex = (int)startCap;
        EndCapChoice.SelectedIndex = (int)endCap;
        LineJoinChoice.SelectedIndex = (int)join;
    }

    // The inspector showing values, or a choice putting its selection back the first time it
    // appears, isn't the user choosing. Only the user's choices are written to the document.
    private bool IsLoadingChoice(StudioSegmented choice) =>
        _inspectorInitializing || choice.IsApplyingTemplate || choice.SelectedIndex < 0;

    private void OnStrokeAlignmentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(StrokeAlignmentChoice))
        {
            return;
        }

        _controller.SetStrokeAlignment((StrokeAlignment)StrokeAlignmentChoice.SelectedIndex);
    }

    private void OnStartCapChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(StartCapChoice))
        {
            return;
        }

        _controller.SetStartCap((StrokeCap)StartCapChoice.SelectedIndex);
    }

    private void OnEndCapChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(EndCapChoice))
        {
            return;
        }

        _controller.SetEndCap((StrokeCap)EndCapChoice.SelectedIndex);
    }

    private void OnLineJoinChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(LineJoinChoice))
        {
            return;
        }

        _controller.SetLineJoin((StrokeJoin)LineJoinChoice.SelectedIndex);
    }

    // Callers outside the change handlers hold _inspectorInitializing so loading doesn't write back.
    private void ShowArrowShape(ArrowShapeOptions shape)
    {
        var wasInitializing = _inspectorInitializing;
        _inspectorInitializing = true;
        ArrowPresetChoice.SelectedIndex = (int)shape.Preset;
        ArrowArcSlider.Value = Math.Round(shape.Bend * 100);
        ArrowStartWidthSlider.Value = Math.Round(shape.StartWidthScale * 100);
        ArrowEndWidthSlider.Value = Math.Round(shape.EndWidthScale * 100);
        ArrowHeadSizeSlider.Value = Math.Round(shape.HeadScale * 100);
        ArrowArcSlider.Header = HeaderValue(AppText.Get("EditorControlArcName.Header"), Percent((int)ArrowArcSlider.Value));
        ArrowStartWidthSlider.Header = HeaderValue(AppText.Get("EditorControlStartWidthName.Header"), Percent((int)ArrowStartWidthSlider.Value));
        ArrowEndWidthSlider.Header = HeaderValue(AppText.Get("EditorControlEndWidthName.Header"), Percent((int)ArrowEndWidthSlider.Value));
        ArrowHeadSizeSlider.Header = HeaderValue(AppText.Get("EditorControlHeadSizeName.Header"), Percent((int)ArrowHeadSizeSlider.Value));
        _inspectorInitializing = wasInitializing;
    }

    private void OnArrowPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(ArrowPresetChoice))
        {
            return;
        }

        var preset = (ArrowPreset)ArrowPresetChoice.SelectedIndex;
        if (preset == ArrowPreset.Custom)
        {
            // Custom is whatever the sliders say, so choosing it opens them and leaves the shape alone.
            StrokeAdvancedExpander.IsExpanded = true;
            return;
        }

        var shape = ArrowShapeOptions.For(preset);
        _controller.SetArrowShape(shape);
        ShowArrowShape(shape);
    }

    private void OnArrowSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        var shape = new ArrowShapeOptions(
            ArrowArcSlider.Value / 100,
            ArrowStartWidthSlider.Value / 100,
            ArrowEndWidthSlider.Value / 100,
            ArrowHeadSizeSlider.Value / 100);
        _controller.SetArrowShape(shape);
        ShowArrowShape(shape);
    }

    private void OnFillToggled(object sender, RoutedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        var enabled = FillCheck.IsChecked == true;
        _controller.SetFillEnabled(enabled);
        SyncFillOpacityControls();
        UpdateInspectorHeaders();
    }

    private void SetFillGradient(AnnotationGradient gradient)
    {
        _controller.SetFillGradient(gradient);
        SyncFillOpacityControls();
        UpdateInspectorHeaders();
    }

    private void OnFillColorChanged(object? sender, Color color)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetFillColor(color);
        SyncFillOpacityControls();
        UpdateInspectorHeaders();
    }

    private void OnFillOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetFillOpacity(e.NewValue / 100);
        SyncFillOpacityControls();
        UpdateInspectorHeaders();
    }

    private void OnFontFamilyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        if (FontFamilyCombo.SelectedItem is ComboBoxItem { Tag: string font })
        {
            _controller.SetFontFamily(font);
        }
    }

    private void OnFontSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetFontSize(e.NewValue);
        if (_controller.SelectedAnnotation is { Tool: EditTool.Callout } selected)
            SyncTextBoxStyle(selected.TextBoxStyle);
        UpdateInspectorHeaders();
    }

    private void OnTextPresetPicked(TextBoxPreset preset)
    {
        if (_inspectorInitializing) return;
        _controller.ApplyTextBoxPreset(preset);
        if (_controller.SelectedAnnotation is not null) SyncTextBoxStyle(CurrentTextBoxStyle());
    }

    private void OnTextBackgroundColorChanged(object? sender, Color color)
    {
        if (_inspectorInitializing)
        {
            return;
        }
        _controller.SetTextBoxBackground(color);
        if (_controller.SelectedAnnotation is not null) SyncTextBoxStyle(CurrentTextBoxStyle());
        UpdateInspectorHeaders();
    }

    private void OnTextBackgroundOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetTextBoxBackgroundOpacity(e.NewValue / 100);
        if (_controller.SelectedAnnotation is not null) SyncTextBoxStyle(CurrentTextBoxStyle());
        UpdateInspectorHeaders();
    }

    private void OnTextBorderColorChanged(object? sender, Color color)
    {
        if (_inspectorInitializing)
        {
            return;
        }
        _controller.SetTextBoxBorderColor(color);
        if (_controller.SelectedAnnotation is not null) SyncTextBoxStyle(CurrentTextBoxStyle());
    }

    private void OnTextBorderWidthChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }
        _controller.SetTextBoxBorderWidth(e.NewValue);
        if (_controller.SelectedAnnotation is not null) SyncTextBoxStyle(CurrentTextBoxStyle());
    }

    private void OnTextPaddingChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }
        _controller.SetTextBoxPadding(e.NewValue);
        if (_controller.SelectedAnnotation is not null) SyncTextBoxStyle(CurrentTextBoxStyle());
    }

    private void OnTextCornerRadiusChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }
        _controller.SetTextBoxCornerRadius(e.NewValue);
        if (_controller.SelectedAnnotation is not null) SyncTextBoxStyle(CurrentTextBoxStyle());
    }

    private void OnTextStyleSliderPointerPressed(object sender, PointerRoutedEventArgs e) =>
        _controller.BeginSelectedTextStyleEdit();

    private void OnTextStyleSliderPointerReleased(object sender, PointerRoutedEventArgs e) =>
        _controller.EndSelectedTextStyleEdit();

    private void OnTextStyleSliderPointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _controller.EndSelectedTextStyleEdit();

    private TextBoxStyle CurrentTextBoxStyle() =>
        _controller.SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } ann
            ? ann.TextBoxStyle
            : _controller.TextBoxStyleDefault;

    private void OnNumberSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetNumberSize(e.NewValue);
        UpdateInspectorHeaders();
    }

    private void OnRotationChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        _controller.SetRotation(e.NewValue);
        UpdateInspectorHeaders();
    }

    private void OnOpenEmojiPanelClick(object sender, RoutedEventArgs e)
    {
        // The system emoji panel inserts into whichever edit control has focus, so the
        // custom box must be focused first; OnCustomEmojiTextChanged then adopts the glyph.
        CustomEmojiBox.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!TryShowEmojiPanelViaCoreInputView())
            {
                SendWinPeriodShortcut();
            }
        });
    }

    private static bool TryShowEmojiPanelViaCoreInputView()
    {
        try
        {
            return Windows.UI.ViewManagement.Core.CoreInputView.GetForCurrentView()
                .TryShow(Windows.UI.ViewManagement.Core.CoreInputViewKind.Emoji);
        }
        catch (Exception)
        {
            // CoreInputView is not always reachable from a desktop (non-CoreWindow) thread.
            return false;
        }
    }

    /// <summary>Synthesizes Win+. so the shell opens its emoji panel over the focused TextBox.</summary>
    private static void SendWinPeriodShortcut()
    {
        const ushort VK_LWIN = 0x5B;
        const ushort VK_OEM_PERIOD = 0xBE;
        const uint KEYEVENTF_KEYUP = 0x0002;

        var inputs = new NativeInput[]
        {
            NativeInput.Key(VK_LWIN, 0),
            NativeInput.Key(VK_OEM_PERIOD, 0),
            NativeInput.Key(VK_OEM_PERIOD, KEYEVENTF_KEYUP),
            NativeInput.Key(VK_LWIN, KEYEVENTF_KEYUP),
        };
        _ = SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<NativeInput>());
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint cInputs, NativeInput[] pInputs, int cbSize);

    // INPUT is a tagged union; the MouseInput member sizes it correctly (40 bytes on 64-bit)
    // so SendInput accepts cbSize. The app only ships 64-bit (x64/ARM64) builds.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
    private struct NativeInput
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public uint Type;
        [System.Runtime.InteropServices.FieldOffset(8)] public KeyboardInput Ki;
        [System.Runtime.InteropServices.FieldOffset(8)] public MouseInput Mi;

        public static NativeInput Key(ushort vk, uint flags) => new()
        {
            Type = 1, // INPUT_KEYBOARD
            Ki = new KeyboardInput { Vk = vk, Flags = flags },
        };
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    private void OnEmojiItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is string emoji)
        {
            _controller.SetEmoji(emoji);
        }
    }

    private void OnCustomEmojiTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_inspectorInitializing)
        {
            return;
        }

        var emoji = EmojiAnnotationMath.ExtractEmoji(CustomEmojiBox.Text);
        if (emoji is null)
        {
            return;
        }

        _controller.SetEmoji(emoji);
        _inspectorInitializing = true;
        CustomEmojiBox.Text = string.Empty;
        _inspectorInitializing = false;
    }

    // Item order matches RedactionLevel and RedactionStyle.
    private void OnRedactionLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(RedactionChoice))
        {
            return;
        }

        _controller.SetRedactionLevel((RedactionLevel)RedactionChoice.SelectedIndex);
    }

    private void OnRedactionStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingChoice(RedactStyleChoice))
        {
            return;
        }

        var style = (RedactionStyle)RedactStyleChoice.SelectedIndex;
        RedactionChoice.IsEnabled = style != RedactionStyle.Solid;
        _controller.SetRedactionStyle(style);
    }

    // -- Export background handlers -----------------------------------------------------------

    private void OnPresetSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BackgroundPreset preset })
        {
            _controller.ApplyPreset(preset);

            _bgInitializing = true;
            _isBrowsingBackgroundImages = false;
            BackgroundStyleChoice.SelectedIndex = preset.Style == ExportBackgroundStyle.Gradient ? 2 : 1;
            _bgInitializing = false;

            SyncBackgroundColorSwatches();
            UpdateBackgroundStyleUi();
        }
    }

    private void OnBgStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bgInitializing || _inspectorInitializing || BackgroundStyleChoice.SelectedIndex < 0)
        {
            return;
        }

        var style = BackgroundStyleChoice.SelectedIndex switch
        {
            1 => ExportBackgroundStyle.Solid,
            2 => ExportBackgroundStyle.Gradient,
            3 => ExportBackgroundStyle.Image,
            _ => ExportBackgroundStyle.Transparent,
        };
        if (style == ExportBackgroundStyle.Image && !_controller.IsStyleDraft && !_controller.HasBackgroundImage)
        {
            _isBrowsingBackgroundImages = true;
            UpdateBackgroundStyleUi();
            return;
        }
        _isBrowsingBackgroundImages = false;
        _controller.SetBackgroundStyle(style);
        UpdateBackgroundStyleUi();
    }

    private void SyncBackgroundControls()
    {
        var wasInitializing = _bgInitializing;
        _bgInitializing = true;
        try
        {
            if (_controller.BgStyle == ExportBackgroundStyle.Image && _controller.HasBackgroundImage)
                _isBrowsingBackgroundImages = false;
            BackgroundStyleChoice.SelectedIndex = _isBrowsingBackgroundImages ? 3 : (int)_controller.BgStyle;
            BackgroundStyleChoice.IsEnabled = !_backgroundSelectionBusy;
            PaddingSlider.Value = _controller.CanvasPadding;
            CornerSlider.Value = _controller.CanvasCornerRadius;
            ShadowSlider.Value = _controller.CanvasShadow;
            GradientDirectionSlider.Value = _controller.GradientDirectionDegrees;
            UpdateSliderHeaders();
            ExportFrameCombo.SelectedIndex = (int)_controller.FramePreset;
            SyncAlignmentGrid();
            BackgroundImagePlacementChoice.SelectedIndex = (int)_controller.ImagePlacement;
            BackgroundImagePlacementChoice.IsEnabled = _controller.IsStyleDraft || (!_backgroundSelectionBusy && _controller.HasBackgroundImage);
            RemoveBackgroundImageButton.IsEnabled = !_backgroundSelectionBusy && _controller.HasBackgroundImage;
            BackgroundImageName.Text = _backgroundSelectionBusy ? AppText.Get("ShotToolsChoosingImage")
                : _controller.BackgroundFileName ?? AppText.Get("ShotToolsNoImage");
            SyncExpandCanvasCheck();
            UpdateBackgroundStyleUi();
        }
        finally
        {
            _bgInitializing = wasInitializing;
        }
    }

    private void OnChooseBackgroundImage(object? sender, EventArgs e) =>
        BackgroundImageRequested?.Invoke(this, EventArgs.Empty);

    private void OnGalleryImageChosen(object? sender, Models.BackgroundGalleryItem item) =>
        GalleryImageRequested?.Invoke(this, item);

    private void OnRemoveBackgroundImage(object sender, RoutedEventArgs e)
    {
        if (!_controller.IsStyleDraft) _controller.RemoveBackgroundImage();
    }

    private void OnBackgroundImagePlacementChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bgInitializing || IsLoadingChoice(BackgroundImagePlacementChoice)) return;
        _controller.SetBackgroundImagePlacement((BackgroundImagePlacement)BackgroundImagePlacementChoice.SelectedIndex);
    }

    private void UpdateBackgroundStyleUi()
    {
        var showSolid = !_isBrowsingBackgroundImages && _controller.BgStyle == ExportBackgroundStyle.Solid;
        var showGradient = !_isBrowsingBackgroundImages && _controller.BgStyle == ExportBackgroundStyle.Gradient;
        var showImage = _isBrowsingBackgroundImages || _controller.BgStyle == ExportBackgroundStyle.Image;
        if (!_controller.IsStyleDraft && showImage)
        {
            // The image gallery reads files. Realize it only for an actual document.
            var gallery = (Controls.BackgroundGallery)FindName("BackgroundGallery");
            gallery.Visibility = Visibility.Visible;
            gallery.IsEnabled = !_backgroundSelectionBusy;
            gallery.SetSelectedFileName(_controller.BgStyle == ExportBackgroundStyle.Image ? _controller.BackgroundFileName : null);
        }
        else if (!_controller.IsStyleDraft && BackgroundGallery is not null) BackgroundGallery.Visibility = Visibility.Collapsed;
        BackgroundImagePanel.Visibility = _controller.IsStyleDraft || (showImage && (_controller.HasBackgroundImage || _backgroundSelectionBusy))
            ? Visibility.Visible : Visibility.Collapsed;

        SolidPresetHeader.Visibility = showSolid ? Visibility.Visible : Visibility.Collapsed;
        SolidPresetGrid.Visibility = showSolid ? Visibility.Visible : Visibility.Collapsed;
        GradientPresetHeader.Visibility = showGradient ? Visibility.Visible : Visibility.Collapsed;
        GradientPresetGrid.Visibility = showGradient ? Visibility.Visible : Visibility.Collapsed;
        GradientDirectionSlider.Visibility = showGradient ? Visibility.Visible : Visibility.Collapsed;
        CustomColorPanel.Visibility = showSolid ? Visibility.Visible : Visibility.Collapsed;
        CustomGradientColorPanel.Visibility = showGradient ? Visibility.Visible : Visibility.Collapsed;
        SyncBackgroundColorSwatches();
    }

    private void SyncBackgroundColorSwatches()
    {
        CustomSolidColorSwatch.Background = new SolidColorBrush(_controller.BgColor);
        GradientStartColorSwatch.Background = new SolidColorBrush(_controller.BgColor);
        GradientEndColorSwatch.Background = new SolidColorBrush(_controller.BgColor2);
    }

    private async void OnChooseCustomSolidColor(object sender, RoutedEventArgs e)
    {
        var color = await ShowBackgroundColorDialogAsync(AppText.Get("ShotToolsSolidDialog"), _controller.BgColor);
        if (color is not { } selectedColor)
        {
            return;
        }

        _controller.ApplyCustomSolidBackground(selectedColor);

        _bgInitializing = true;
        _isBrowsingBackgroundImages = false;
        BackgroundStyleChoice.SelectedIndex = 1;
        _bgInitializing = false;

        UpdateBackgroundStyleUi();
    }

    private async void OnChooseGradientStartColor(object sender, RoutedEventArgs e)
    {
        var color = await ShowBackgroundColorDialogAsync(AppText.Get("ShotToolsFirstDialog"), _controller.BgColor);
        if (color is not { } selectedColor)
        {
            return;
        }

        _controller.SetCustomBgColor(selectedColor);
        SyncBackgroundColorSwatches();
    }

    private async void OnChooseGradientEndColor(object sender, RoutedEventArgs e)
    {
        var color = await ShowBackgroundColorDialogAsync(AppText.Get("ShotToolsSecondDialog"), _controller.BgColor2);
        if (color is not { } selectedColor)
        {
            return;
        }

        _controller.SetCustomBgColor2(selectedColor);
        SyncBackgroundColorSwatches();
    }

    private async Task<Color?> ShowBackgroundColorDialogAsync(string title, Color initialColor)
    {
        var picker = new ColorPicker
        {
            Color = initialColor,
            ColorSpectrumShape = ColorSpectrumShape.Box,
            IsAlphaEnabled = true,
            IsColorChannelTextInputVisible = false,
            IsColorPreviewVisible = true,
            IsColorSliderVisible = true,
            IsHexInputVisible = true,
            IsMoreButtonVisible = false,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker, title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(picker, "EditorBackdropPicker");

        var dialog = new ContentDialog
        {
            Title = title,
            Content = picker,
            PrimaryButtonText = AppText.Get("ShotToolsApply"),
            CloseButtonText = AppText.Get("EditorCancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.XamlRoot,
            RequestedTheme = this.ActualTheme,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog, "EditorBackgroundColorDialog");

        _backgroundColorDialog = dialog;
        try
        {
            var showOperation = dialog.ShowAsync();
            _backgroundColorDialogOperation = showOperation;
            return await showOperation == ContentDialogResult.Primary ? picker.Color : null;
        }
        finally
        {
            if (ReferenceEquals(_backgroundColorDialog, dialog))
            {
                _backgroundColorDialog = null;
                _backgroundColorDialogOperation = null;
            }
        }
    }

    private void OnPaddingChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_bgInitializing)
        {
            return;
        }

        _controller.SetPadding(e.NewValue);
        UpdateSliderHeaders();
    }

    private void OnExpandCanvasToggled(object sender, RoutedEventArgs e)
    {
        if (_bgInitializing)
        {
            return;
        }

        _controller.SetExpandCanvasForAnnotations(ExpandCanvasCheck.IsChecked == true);
    }

    private void OnGradientDirectionChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_bgInitializing)
        {
            return;
        }

        _controller.SetGradientDirectionDegrees(e.NewValue);
        UpdateSliderHeaders();
    }

    private void OnExportFrameChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bgInitializing)
        {
            return;
        }

        _controller.SetExportFramePreset((ExportFramePreset)ExportFrameCombo.SelectedIndex);
        UpdateExportFrameControls();
    }

    private void OnAlignmentCellClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton cell || cell.Tag is not string tag || !TryParseAlignmentTag(tag, out var h, out var v))
        {
            return;
        }

        if (!_bgInitializing)
        {
            _controller.SetHorizontalExportAlignment(h);
            _controller.SetVerticalExportAlignment(v);
        }

        // The grid is a single-selection control: the clicked cell is always the one checked,
        // even when the user clicks the already-selected cell (ToggleButton would uncheck it).
        SyncAlignmentGrid();
    }

    private static bool TryParseAlignmentTag(string tag, out ExportHorizontalAlignment h, out ExportVerticalAlignment v)
    {
        h = ExportHorizontalAlignment.Center;
        v = ExportVerticalAlignment.Center;
        var parts = tag.Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var hi) || !int.TryParse(parts[1], out var vi))
        {
            return false;
        }

        h = (ExportHorizontalAlignment)Math.Clamp(hi, 0, 2);
        v = (ExportVerticalAlignment)Math.Clamp(vi, 0, 2);
        return true;
    }

    private IEnumerable<ToggleButton> AlignmentCells => AlignmentGrid.Children.OfType<ToggleButton>();

    /// <summary>Checks exactly the cell matching the controller's current H+V alignment.</summary>
    private void SyncAlignmentGrid()
    {
        var h = _controller.HorizontalExportAlignment;
        var v = _controller.VerticalExportAlignment;
        foreach (var cell in AlignmentCells)
        {
            var selected = cell.Tag is string tag &&
                TryParseAlignmentTag(tag, out var cellH, out var cellV) &&
                cellH == h && cellV == v;
            if (cell.IsChecked != selected)
            {
                cell.IsChecked = selected;
            }
        }
    }

    private void OnCornerChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_bgInitializing)
        {
            return;
        }

        _controller.SetCornerRadius(e.NewValue);
        UpdateSliderHeaders();
    }

    private void OnShadowChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_bgInitializing)
        {
            return;
        }

        _controller.SetShadow(e.NewValue);
        UpdateSliderHeaders();
    }

    private void UpdateSliderHeaders()
    {
        PaddingSlider.Header = HeaderValue(AppText.Get("EditorControlPaddingName.Header"), Pixels((int)_controller.CanvasPadding));
        GradientDirectionSlider.Header = HeaderValue(AppText.Get("ShotToolsDirection"), $"{(int)_controller.GradientDirectionDegrees}°");
        CornerSlider.Header = HeaderValue(AppText.Get("EditorControlCornerRadiusNameCornerSlider.Header"), Pixels((int)_controller.CanvasCornerRadius));
        ShadowSlider.Header = HeaderValue(AppText.Get("EditorControlShadowName.Header"), (int)_controller.CanvasShadow);
    }

    private void UpdateExportFrameControls()
    {
        // Placement only matters when the export frame leaves room on at least one axis
        // (Original has none). A cell's other axis is harmless when that axis has no space.
        var enabled = _controller.IsStyleDraft ? _controller.FramePreset != ExportFramePreset.Original
            : _controller.HasHorizontalExportFrameSpace || _controller.HasVerticalExportFrameSpace;
        AlignmentHeader.Opacity = enabled ? 1.0 : 0.5;
        foreach (var cell in AlignmentCells)
        {
            cell.IsEnabled = enabled;
        }
    }
}
