using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;
using Windows.System;
using Windows.UI;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// Edits one Studio style, with the screenshot style editor's shape: a name, grouped controls, and a live
/// sample. Nothing is written until Save style; Cancel throws the draft away. The draft lives in this
/// control, never in a project, so moving a control only redraws the sample.
/// </summary>
public sealed partial class StudioStyleEditor : UserControl
{
    private const double WideWidth = 760;
    private static readonly string DefaultSecondary = new StudioStyleBackground().Secondary ?? "#2EE0BF";

    private readonly StudioStyleCatalog _catalog;
    private readonly StudioSavedStyle? _original;
    private readonly Action<Guid?> _finished;
    private readonly TextBox _name = new();
    private readonly TextBox _description = new();
    private readonly StudioStyleSample _sample = new();
    private readonly TextBlock _error = new();
    private readonly List<(UIElement Element, Func<StudioStyle, bool> IsShown)> _conditional = [];
    private readonly StackPanel _options = new() { Spacing = 8 };
    private readonly StackPanel _preview = new() { Spacing = 8 };
    private StudioStyle _style;

    /// <param name="original">The style being edited, or null for a new one.</param>
    /// <param name="start">What a new style starts from, or null for the built-in style. Ignored when editing.</param>
    internal StudioStyleEditor(StudioStyleCatalog catalog, StudioSavedStyle? original, StudioStyle? start, string? suggestedName, Action<Guid?> finished)
    {
        _catalog = catalog;
        _original = original;
        _finished = finished;
        _style = StudioStyleDraft.Normalize(original?.Style ?? start ?? StudioStyleDraft.New());

        _name.Header = "Style name";
        _name.PlaceholderText = "e.g. Product demo";
        _name.MaxLength = StudioStyleFile.MaxNameLength;
        _name.Text = original?.Name ?? StudioStyleDraft.SuggestName(suggestedName, catalog.Styles.Select(style => style.Name));
        AutomationProperties.SetAutomationId(_name, "StudioStyleName");
        AutomationProperties.SetName(_name, "Style name");
        _name.KeyDown += OnNameKeyDown;

        _description.Header = "Description (optional)";
        _description.MaxLength = StudioStyleFile.MaxDescriptionLength;
        _description.Text = original?.Description ?? string.Empty;
        _description.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(_description, "StudioStyleDescription");
        AutomationProperties.SetName(_description, "Style description");

        var effective = StudioStyleSampleLayout.Compute(_style);
        BuildOptions(effective);

        var hint = new TextBlock
        {
            Text = "An illustration with sample content. Your video uses these exact values.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _sample.Height = 260;
        _preview.Children.Add(new TextBlock { Text = "Live preview", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        _preview.Children.Add(_sample);
        _preview.Children.Add(hint);

        _error.Visibility = Visibility.Collapsed;
        _error.TextWrapping = TextWrapping.Wrap;
        _error.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);

        var cancel = new Button { Content = "Cancel" };
        AutomationProperties.SetAutomationId(cancel, "CancelStudioStyle");
        cancel.Click += (_, _) => _finished(null);
        var save = new Button { Content = "Save style", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(save, "SaveStudioStyle");
        save.Click += (_, _) => Save();
        var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);

        var left = new StackPanel { Spacing = 8 };
        left.Children.Add(_name);
        left.Children.Add(_description);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var previewColumn = new ColumnDefinition { Width = new GridLength(0) };
        body.ColumnDefinitions.Add(previewColumn);
        var details = new StackPanel { Spacing = 12 };
        details.Children.Add(left);
        details.Children.Add(_options);
        body.Children.Add(_preview);
        body.Children.Add(details);
        body.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= WideWidth;
            previewColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetRow(_preview, 0);
            Grid.SetColumn(_preview, wide ? 1 : 0);
            Grid.SetRow(details, wide ? 0 : 1);
            Grid.SetColumn(details, 0);
            _preview.Margin = wide ? new Thickness(20, 0, 0, 0) : new Thickness(0, 0, 0, 12);
        };
        Grid.SetRow(_preview, 0);
        Grid.SetRow(details, 1);

        var root = new StackPanel { Spacing = 12 };
        root.Children.Add(body);
        root.Children.Add(_error);
        root.Children.Add(buttons);
        Content = root;

        KeyDown += OnKeyDown;
        Loaded += (_, _) =>
        {
            _sample.Show(_style);
            FocusDraft();
        };
        SyncVisibility();
    }

    internal void FocusDraft()
    {
        _name.Focus(FocusState.Keyboard);
        _name.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && !e.Handled)
        {
            e.Handled = true;
            _finished(null);
        }
    }

    private void OnNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            Save();
        }
    }

    private void Save()
    {
        var name = _name.Text.Trim();
        if (StudioStyleFile.NameProblem(name) is { } problem)
        {
            ShowError(problem);
            _name.Focus(FocusState.Programmatic);
            return;
        }

        var style = StudioStyleDraft.Normalize(_style);
        var description = string.IsNullOrWhiteSpace(_description.Text) ? null : _description.Text.Trim();
        try
        {
            var saved = _original is null
                ? _catalog.Create(name, style, description)
                : _catalog.Edit(_original.Id, name, description, style);
            _finished(saved.Id);
        }
        catch (StudioStyleCatalogException ex) when (ex.Error == StudioStyleCatalogError.NameInUse)
        {
            ShowError($"A style named “{name}” already exists. Choose another name.");
            _name.Focus(FocusState.Programmatic);
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or StudioStyleInvalidException or IOException or UnauthorizedAccessException)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
        var peer = FrameworkElementAutomationPeer.FromElement(_error) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_error);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Change(Func<StudioStyle, StudioStyle> edit)
    {
        _style = edit(_style);
        _error.Visibility = Visibility.Collapsed;
        _sample.Show(_style);
        SyncVisibility();
    }

    private void SyncVisibility()
    {
        foreach (var (element, isShown) in _conditional)
        {
            element.Visibility = isShown(_style) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BuildOptions(StudioStyleSampleGeometry effective)
    {
        var shape = effective.Shape?.Resolved;
        var arrow = effective.Arrow?.Resolved;
        var line = effective.Line?.Resolved;
        var pointer = effective.Pointer?.Resolved;
        var callout = effective.Callout?.Resolved;
        var text = effective.Text?.Resolved;

        var background = Group("Background", true);
        AddChoice(background, "Background", "Background type",
            [(StudioBackgroundStyle.None, "None (black)"), (StudioBackgroundStyle.Solid, "Solid color"), (StudioBackgroundStyle.Gradient, "Gradient")],
            s => s.Canvas.Background.Style,
            (s, v) => s with { Canvas = s.Canvas with { Background = s.Canvas.Background with { Style = v, Secondary = v == StudioBackgroundStyle.Gradient ? s.Canvas.Background.Secondary ?? DefaultSecondary : null } } });
        var first = AddColor(background, "Color", "Background color", _style.Canvas.Background.Primary, false,
            hex => Change(s => s with { Canvas = s.Canvas with { Background = s.Canvas.Background with { Primary = hex ?? s.Canvas.Background.Primary } } }));
        Conditional(first, s => s.Canvas.Background.Style != StudioBackgroundStyle.None);
        var second = AddColor(background, "Second color", "Second gradient color", _style.Canvas.Background.Secondary ?? DefaultSecondary, false,
            hex => Change(s => s with { Canvas = s.Canvas with { Background = s.Canvas.Background with { Secondary = hex ?? s.Canvas.Background.Secondary } } }));
        Conditional(second, s => s.Canvas.Background.Style == StudioBackgroundStyle.Gradient);
        var direction = AddSlider(background, "Direction", "Gradient direction", 0, StudioStyleDraft.GradientDirectionMaximum, 1, _style.Canvas.Background.GradientDirectionDegrees,
            value => $"{value:0}°",
            value => Change(s => s with { Canvas = s.Canvas with { Background = s.Canvas.Background with { GradientDirectionDegrees = value } } }));
        Conditional(direction, s => s.Canvas.Background.Style == StudioBackgroundStyle.Gradient);

        var frame = Group("Frame", false);
        AddChoice(frame, "Shape of the frame", "Frame aspect",
            [
                (StudioCanvasAspect.Auto, "Match the recording"),
                (StudioCanvasAspect.Square, "Square (1:1)"),
                (StudioCanvasAspect.Landscape4X3, "Landscape 4:3"),
                (StudioCanvasAspect.Landscape16X9, "Landscape 16:9"),
                (StudioCanvasAspect.Portrait3X4, "Portrait 3:4"),
                (StudioCanvasAspect.Portrait9X16, "Portrait 9:16"),
            ],
            s => s.Canvas.Aspect,
            (s, v) => s with { Canvas = s.Canvas with { Aspect = v } });
        AddSlider(frame, "Padding", "Frame padding", 0, StudioStyleDraft.PaddingMaximum, 0.005, _style.Canvas.Padding, Percent,
            value => Change(s => s with { Canvas = s.Canvas with { Padding = value } }));

        var screen = Group("Screen card", false);
        AddSlider(screen, "Corner radius", "Screen corner radius", 0, StudioStyleDraft.ScreenCornerRadiusMaximum, 0.005, _style.Screen.CornerRadius, Percent,
            value => Change(s => s with { Screen = s.Screen with { CornerRadius = value } }));
        AddSlider(screen, "Shadow", "Screen shadow", 0, 1, 0.05, _style.Screen.Shadow, Percent,
            value => Change(s => s with { Screen = s.Screen with { Shadow = value } }));

        var camera = Group("Camera", false);
        AddChoice(camera, "Shape", "Camera shape",
            [
                (StudioCameraShape.Circle, "Circle"),
                (StudioCameraShape.RoundedRectangle, "Rounded rectangle"),
                (StudioCameraShape.Squircle, "Squircle"),
                (StudioCameraShape.Rectangle, "Rectangle"),
            ],
            s => s.Camera.Shape,
            (s, v) => s with { Camera = s.Camera with { Shape = v } });
        AddSlider(camera, "Corner radius", "Camera corner radius", 0, StudioStyleDraft.CameraCornerRadiusMaximum, 0.01, _style.Camera.CornerRadius, Percent,
            value => Change(s => s with { Camera = s.Camera with { CornerRadius = value } }));
        AddToggle(camera, "Mirror the camera", "Mirror camera", _style.Camera.Mirror,
            value => Change(s => s with { Camera = s.Camera with { Mirror = value } }));
        AddSlider(camera, "Border width", "Camera border width", 0, StudioStyleDraft.CameraBorderWidthMaximum, 0.001, _style.Camera.BorderWidth, value => $"{value * 100:0.0}%",
            value => Change(s => s with { Camera = s.Camera with { BorderWidth = value } }));
        AddColor(camera, "Border color", "Camera border color", _style.Camera.BorderColor, false,
            hex => Change(s => s with { Camera = s.Camera with { BorderColor = hex ?? s.Camera.BorderColor } }));
        AddSlider(camera, "Shadow", "Camera shadow", 0, 1, 0.05, _style.Camera.Shadow, Percent,
            value => Change(s => s with { Camera = s.Camera with { Shadow = value } }));
        AddChoice(camera, "Cutout (not drawn in the sample)", "Camera cutout",
            [(StudioCameraCutout.None, "None"), (StudioCameraCutout.Blur, "Blur"), (StudioCameraCutout.Remove, "Remove background")],
            s => s.Camera.Cutout,
            (s, v) => s with { Camera = s.Camera with { Cutout = v } });

        var marks = Group("New marks", false);
        AddNote(marks, "What a new mark starts with when you add it in Studio. A line starts with the arrow color until you pick one. Every new mark but a redaction gets the fades.");
        var defaults = _style.Canvas.MarkDefaults;
        var arrowGradient = defaults?.Arrow?.Fill is null ? defaults?.Arrow?.Style : null;
        var arrowPicker = AddInk(marks, "Arrow color", arrow?.Fill, arrowGradient, defaults?.Arrow?.StrokeGradient,
            (hex, preset, custom) => ChangeMarks(m => m with
            {
                Arrow = (m.Arrow ?? new StudioArrowMarkDefaults()) with { Fill = hex, Style = preset, StrokeGradient = custom },
            }));
        var linePicker = AddInk(marks, "Line color", line?.Fill, defaults?.Line?.Fill is null ? defaults?.Line?.Style : null,
            defaults?.Line?.StrokeGradient, (hex, preset, custom) => ChangeMarks(m => m with
            {
                Line = (m.Line ?? new StudioLineMarkDefaults()) with { Fill = hex, Style = preset, StrokeGradient = custom },
            }));
        void SyncInheritedLine()
        {
            if (_style.Canvas.MarkDefaults?.Line?.HasInk == true) return;
            linePicker.Color = arrowPicker.Color;
            linePicker.ShowGradients(true, arrowPicker.Gradient, arrowPicker.CustomGradient);
        }
        SyncInheritedLine();
        arrowPicker.ColorChanged += (_, _) => SyncInheritedLine();
        arrowPicker.GradientChanged += (_, _) => SyncInheritedLine();
        arrowPicker.CustomGradientChanged += (_, _) => SyncInheritedLine();
        AddColor(marks, "Pointer color", "Pointer color", pointer?.Fill ?? StudioAnnotationGeometry.PointerFill, false,
            hex => ChangeMarks(m => m with { Pointer = (m.Pointer ?? new StudioPointerMarkDefaults()) with { Fill = hex } }));
        AddSlider(marks, "Pointer opacity", "Pointer opacity", 0, 1, 0.05, pointer?.FillOpacity ?? 1, Percent,
            value => ChangeMarks(m => m with { Pointer = (m.Pointer ?? new StudioPointerMarkDefaults()) with { FillOpacity = value } }));
        AddInk(marks, "Shape outline", shape?.Fill, defaults?.Shape?.Fill is null ? defaults?.Shape?.Style : null,
            defaults?.Shape?.StrokeGradient, (hex, preset, custom) => ChangeMarks(m => m with
            {
                Shape = (m.Shape ?? new StudioShapeMarkDefaults()) with { Fill = hex, Style = preset, StrokeGradient = custom },
            }));
        var fillPicker = new SwatchColorPicker
        {
            AllowTransparent = true,
            Color = StudioStyleVisuals.ParseColor(shape?.ShapeFill, Microsoft.UI.Colors.Transparent),
        };
        fillPicker.ShowFillGradients(true, defaults?.Shape?.FillGradient);
        void SetShapeFill(string? color, AnnotationGradient? gradient)
        {
            if (gradient is not null) fillPicker.Color = gradient.Stops().Start;
            fillPicker.ShowFillGradients(true, gradient);
            ChangeMarks(m => m with
            {
                Shape = (m.Shape ?? new StudioShapeMarkDefaults()) with { ShapeFill = color, FillGradient = gradient },
            });
        }
        fillPicker.ColorChanged += (_, color) => SetShapeFill(color.A == 0 ? null : StudioStyleVisuals.ToHex(color), null);
        fillPicker.GradientChanged += (_, preset) => SetShapeFill(null, preset.Expand());
        fillPicker.CustomGradientChanged += (_, gradient) => SetShapeFill(null, gradient);
        AddPicker(marks, "Shape fill", "Shape fill color", fillPicker);
        AddSlider(marks, "Shape fill opacity", "Shape fill opacity", 0, 1, 0.05, shape?.ShapeFillOpacity ?? 0.35, Percent,
            value => ChangeMarks(m => m with { Shape = (m.Shape ?? new StudioShapeMarkDefaults()) with { ShapeFillOpacity = value } }));
        AddChoice(marks, "Callout shape", "Callout shape",
            [
                (StudioCalloutShape.Rectangle, "Rectangle"),
                (StudioCalloutShape.Oval, "Oval"),
                (StudioCalloutShape.Thought, "Thought bubble"),
            ],
            s => s.Canvas.MarkDefaults?.Callout?.CalloutShape ?? StudioCalloutShape.Rectangle,
            (s, v) => s with
            {
                Canvas = s.Canvas with
                {
                    MarkDefaults = (s.Canvas.MarkDefaults ?? new StudioMarkDefaults()) with
                    {
                        Callout = (s.Canvas.MarkDefaults?.Callout ?? new StudioCalloutMarkDefaults()) with { CalloutShape = v == StudioCalloutShape.Rectangle ? null : v },
                    },
                },
            });
        AddColor(marks, "Callout box", "Callout box color", callout?.Fill ?? "#1C1C1E", false,
            hex => ChangeMarks(m => m with { Callout = (m.Callout ?? new StudioCalloutMarkDefaults()) with { Fill = hex } }));
        AddColor(marks, "Callout text", "Callout text color", callout?.TextColor ?? "#FFFFFF", false,
            hex => ChangeMarks(m => m with { Callout = (m.Callout ?? new StudioCalloutMarkDefaults()) with { TextColor = hex } }));
        AddColor(marks, "Text box", "Text box color", text?.Fill ?? "#FFFFFF", false,
            hex => ChangeMarks(m => m with { Text = (m.Text ?? new StudioTextMarkDefaults()) with { Fill = hex } }));
        AddColor(marks, "Text color", "Text color", text?.TextColor ?? "#1C1C1E", false,
            hex => ChangeMarks(m => m with { Text = (m.Text ?? new StudioTextMarkDefaults()) with { TextColor = hex } }));
        AddSlider(marks, "Text box opacity", "Text box opacity", 0, 1, 0.05, text?.FillOpacity ?? 1, Percent,
            value => ChangeMarks(m => m with { Text = (m.Text ?? new StudioTextMarkDefaults()) with { FillOpacity = value } }));
        AddFade(marks, "Fade in", "Ease every new mark but a redaction in from invisible at its start",
            s => s.Canvas.MarkDefaults?.FadeIn, (m, v) => m with { FadeIn = v });
        AddFade(marks, "Fade out", "Ease every new mark but a redaction out to invisible at its end",
            s => s.Canvas.MarkDefaults?.FadeOut, (m, v) => m with { FadeOut = v });

        var clicks = Group("Click highlights", false);
        AddChoice(clicks, "Style", "Click highlight style",
            [
                (StudioClickStyle.Ring, "Ring"),
                (StudioClickStyle.Ripple, "Ripple"),
                (StudioClickStyle.Pulse, "Pulse"),
                (StudioClickStyle.Target, "Target"),
                (StudioClickStyle.Burst, "Burst"),
                (StudioClickStyle.Confetti, "Confetti"),
            ],
            s => s.Clicks.Style,
            (s, v) => s with { Clicks = s.Clicks with { Style = v } });
        AddColor(clicks, "Color", "Click highlight color", _style.Clicks.Color, false,
            hex => Change(s => s with { Clicks = s.Clicks with { Color = hex ?? s.Clicks.Color } }));
        AddSlider(clicks, "Size", "Click highlight size", StudioStyleDraft.ClickSizeMinimum, StudioStyleDraft.ClickSizeMaximum, 1, _style.Clicks.Size, value => $"{value:0}",
            value => Change(s => s with { Clicks = s.Clicks with { Size = value } }));
        var stroke = AddSlider(clicks, "Stroke", "Click highlight stroke", StudioStyleDraft.ClickStrokeMinimum, StudioStyleDraft.ClickStrokeMaximum, 0.5, _style.Clicks.StrokeWidth, value => $"{value:0.#}",
            value => Change(s => s with { Clicks = s.Clicks with { StrokeWidth = value } }));
        Conditional(stroke, s => StudioClickEffects.UsesStrokeWidth(s.Clicks.Style));
        AddSlider(clicks, "Opacity", "Click highlight opacity", StudioStyleDraft.ClickOpacityMinimum, 1, 0.05, _style.Clicks.Opacity, Percent,
            value => Change(s => s with { Clicks = s.Clicks with { Opacity = value } }));
        AddSlider(clicks, "Duration", "Click highlight duration", StudioStyleDraft.ClickDurationMinimum, StudioStyleDraft.ClickDurationMaximum, 0.05, _style.Clicks.Duration, value => $"{value:0.00} s",
            value => Change(s => s with { Clicks = s.Clicks with { Duration = value } }));

        var pointerLook = Group("Pointer", false);
        AddNote(pointerLook, "The pointer Studio draws over a recording made without one. Whether it is shown stays with each project. The sample doesn't draw it.");
        AddSlider(pointerLook, "Size", "Pointer size", 0, StudioPointerSizeScale.LastPosition, 1, StudioPointerSizeScale.ToPosition(_style.Pointer.Size),
            position => StudioPointerSizeScale.Format(StudioPointerSizeScale.FromPosition(position)),
            position => Change(s => s with { Pointer = s.Pointer with { Size = StudioPointerSizeScale.FromPosition(position) } }));
        AddSlider(pointerLook, "Smoothing", "Pointer smoothing", 0, 1, 0.05, _style.Pointer.Smoothing, Percent,
            value => Change(s => s with { Pointer = s.Pointer with { Smoothing = value } }));
        AddToggle(pointerLook, "Hide when idle", "Hide pointer when idle", _style.Pointer.HideWhenIdle,
            value => Change(s => s with { Pointer = s.Pointer with { HideWhenIdle = value } }));
        var idleDelay = AddSlider(pointerLook, "Idle delay", "Pointer idle delay", StudioPointer.LeastIdleDelay, StudioPointer.MostIdleDelay, 0.5, _style.Pointer.IdleDelay, value => $"{value:0.0} s",
            value => Change(s => s with { Pointer = s.Pointer with { IdleDelay = value } }));
        Conditional(idleDelay, s => s.Pointer.HideWhenIdle);
        AddToggle(pointerLook, "Bounce on click", "Bounce pointer on click", _style.Pointer.ClickBounce,
            value => Change(s => s with { Pointer = s.Pointer with { ClickBounce = value } }));
        var bounceStyle = AddChoice(pointerLook, "Bounce style", "Pointer bounce style",
            [(StudioClickBounceStyle.Pop, "Pop"), (StudioClickBounceStyle.Press, "Press"), (StudioClickBounceStyle.Spring, "Spring")],
            s => s.Pointer.ClickBounceStyle,
            (s, v) => s with { Pointer = s.Pointer with { ClickBounceStyle = v } });
        Conditional(bounceStyle, s => s.Pointer.ClickBounce);
        var bounceAmount = AddSlider(pointerLook, "Bounce amount", "Pointer bounce amount", StudioCursorOverlay.MinimumClickBounceAmount, StudioCursorOverlay.MaximumClickBounceAmount, 0.01, _style.Pointer.ClickBounceAmount, Percent,
            value => Change(s => s with { Pointer = s.Pointer with { ClickBounceAmount = value } }));
        Conditional(bounceAmount, s => s.Pointer.ClickBounce);

        var captions = Group("Captions", false);
        AddChoice(captions, "Size", "Caption size",
            [(StudioCaptionSize.Small, "Small"), (StudioCaptionSize.Medium, "Medium"), (StudioCaptionSize.Large, "Large")],
            s => s.Captions.Size,
            (s, v) => s with { Captions = s.Captions with { Size = v } });
        AddChoice(captions, "Position", "Caption position",
            [(StudioCaptionPosition.Bottom, "Bottom"), (StudioCaptionPosition.Top, "Top")],
            s => s.Captions.Position,
            (s, v) => s with { Captions = s.Captions with { Position = v } });
        AddChoice(captions, "Appearance", "Caption appearance",
            [
                (StudioCaptionAppearance.ClassicOutline, "Classic outline"),
                (StudioCaptionAppearance.ContrastPanel, "Contrast panel"),
                (StudioCaptionAppearance.BoldImpact, "Bold impact"),
                (StudioCaptionAppearance.CleanShadow, "Clean shadow"),
            ],
            s => s.Captions.Appearance,
            (s, v) => s with { Captions = s.Captions with { Appearance = v } });
    }

    private static string Percent(double value) => $"{value * 100:0}%";

    private void ChangeMarks(Func<StudioMarkDefaults, StudioMarkDefaults> edit) =>
        Change(s => s with { Canvas = s.Canvas with { MarkDefaults = edit(s.Canvas.MarkDefaults ?? new StudioMarkDefaults()) } });

    private StackPanel Group(string title, bool expanded)
    {
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(4, 8, 4, 8) };
        var expander = new Expander
        {
            Header = title,
            IsExpanded = expanded,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = panel,
        };
        AutomationProperties.SetName(expander, title);
        AutomationProperties.SetAutomationId(expander, "StudioStyleGroup" + title.Replace(" ", string.Empty));
        _options.Children.Add(expander);
        return panel;
    }

    private void Conditional(UIElement element, Func<StudioStyle, bool> isShown) => _conditional.Add((element, isShown));

    private static void AddNote(Panel panel, string text) => panel.Children.Add(new TextBlock
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
    });

    private ComboBox AddChoice<T>(Panel panel, string header, string name, (T Value, string Label)[] choices, Func<StudioStyle, T> read, Func<StudioStyle, T, StudioStyle> write)
        where T : struct, Enum
    {
        var box = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, name);
        var current = read(_style);
        foreach (var (value, label) in choices)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            AutomationProperties.SetName(item, label);
            box.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, current))
            {
                box.SelectedItem = item;
            }
        }

        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: T chosen })
            {
                Change(s => write(s, chosen));
            }
        };
        panel.Children.Add(box);
        return box;
    }

    private StackPanel AddSlider(Panel panel, string header, string name, double minimum, double maximum, double step, double value, Func<double, string> format, Action<double> changed)
    {
        var title = new TextBlock { Text = $"{header}: {format(value)}" };
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            StepFrequency = step,
            SmallChange = step,
            LargeChange = step * 10,
            Value = value,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) =>
        {
            title.Text = $"{header}: {format(e.NewValue)}";
            changed(e.NewValue);
        };
        var row = new StackPanel { Spacing = 2 };
        row.Children.Add(title);
        row.Children.Add(slider);
        panel.Children.Add(row);
        return row;
    }

    private StackPanel AddColor(Panel panel, string header, string name, string hex, bool allowNone, Action<string?> changed)
    {
        var picker = new SwatchColorPicker
        {
            AllowTransparent = allowNone,
            Color = StudioStyleVisuals.ParseColor(hex, Color.FromArgb(255, 0, 0, 0)),
        };
        picker.ColorChanged += (_, color) => changed(allowNone && color.A == 0 ? null : StudioStyleVisuals.ToHex(color));
        return AddPicker(panel, header, name, picker);
    }

    private static SwatchColorPicker AddInk(Panel panel, string header, string? hex, StrokeGradient? gradient,
        AnnotationGradient? custom, Action<string?, StrokeGradient?, AnnotationGradient?> changed)
    {
        var picker = new SwatchColorPicker { Color = StudioStyleVisuals.ParseColor(hex, Color.FromArgb(255, 230, 51, 46)) };
        picker.ShowGradients(true, gradient, custom);
        picker.ColorChanged += (_, color) => changed(StudioStyleVisuals.ToHex(color), null, null);
        picker.GradientChanged += (_, preset) => changed(null, preset, null);
        picker.CustomGradientChanged += (_, paint) => changed(null, null, paint);
        AddPicker(panel, header, header, picker);
        return picker;
    }

    private static StackPanel AddPicker(Panel panel, string header, string name, SwatchColorPicker picker)
    {
        AutomationProperties.SetAutomationId(picker, "StudioStyle" + name.Replace(" ", string.Empty));
        AutomationProperties.SetName(picker, name);
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(new TextBlock { Text = header });
        row.Children.Add(picker);
        panel.Children.Add(row);
        return row;
    }

    private static void AddToggle(Panel panel, string header, string name, bool isOn, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { Header = header, IsOn = isOn };
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        panel.Children.Add(toggle);
    }

    // A fade for new marks: a switch, and its length while it is on. Switched back on, it keeps the length it had.
    private void AddFade(Panel panel, string header, string tip, Func<StudioStyle, double?> read, Func<StudioMarkDefaults, double?, StudioMarkDefaults> write)
    {
        var current = StudioMarkDefaults.NormalizeFade(read(_style));
        var length = Math.Max(StudioAnnotationFade.MinimumEditorSeconds, current ?? StudioAnnotationFade.DefaultSeconds);
        var toggle = new ToggleSwitch { Header = header, IsOn = current is not null };
        AutomationProperties.SetName(toggle, $"{header} new marks");
        AutomationProperties.SetAutomationId(toggle, "StudioStyleMarks" + header.Replace(" ", string.Empty));
        ToolTipService.SetToolTip(toggle, tip);
        panel.Children.Add(toggle);
        var row = AddSlider(panel, $"{header} length", $"{header} length for new marks, in seconds",
            StudioAnnotationFade.MinimumEditorSeconds, StudioAnnotationFade.MaximumSeconds, 0.1, length, StudioAnnotationFade.Text,
            value =>
            {
                length = value;
                if (toggle.IsOn)
                {
                    ChangeMarks(m => write(m, value));
                }
            });
        toggle.Toggled += (_, _) => ChangeMarks(m => write(m, toggle.IsOn ? length : null));
        Conditional(row, s => StudioMarkDefaults.NormalizeFade(read(s)) is not null);
    }
}
