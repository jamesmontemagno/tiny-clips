using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using Windows.Foundation;
using Color = Windows.UI.Color;

namespace TinyClips.App;

/// <summary>
/// Reusable color control for the editor: a dropdown button that previews the current color and
/// opens a flyout with a grid of common preset color swatches plus a "Custom…" button that reveals
/// the platform-native full color picker. When <see cref="AllowTransparent"/> is set it also offers
/// a "None" (transparent) swatch so surfaces like shape fill can be cleared.
/// </summary>
/// <remarks>
/// Assigning <see cref="Color"/> programmatically re-syncs the picker, preview, and selection ring
/// without raising <see cref="ColorChanged"/>, so hosts can push state in (e.g. when selecting an
/// annotation) with no feedback loop. <see cref="ColorChanged"/> fires only for user input.
/// </remarks>
public sealed partial class SwatchColorPicker : UserControl
{
    public sealed record ColorSwatchPreset(string Name, Color Color)
    {
        // Name is also part of the automation ID and must stay invariant.
        internal string DisplayName => Name switch
        {
            "Black" => AppText.Get("ShotToolsColorBlack"),
            "White" => AppText.Get("ShotToolsColorWhite"),
            "Gray" => AppText.Get("ShotToolsColorGray"),
            "Red" => AppText.Get("ShotToolsColorRed"),
            "Orange" => AppText.Get("ShotToolsColorOrange"),
            "Yellow" => AppText.Get("ShotToolsColorYellow"),
            "Green" => AppText.Get("ShotToolsColorGreen"),
            "Teal" => AppText.Get("ShotToolsColorTeal"),
            "Blue" => AppText.Get("ShotToolsColorBlue"),
            "Purple" => AppText.Get("ShotToolsColorPurple"),
            "Pink" => AppText.Get("ShotToolsColorPink"),
            "Brown" => AppText.Get("ShotToolsColorBrown"),
            _ => Name,
        };
    }

    private static string GradientName(StrokeGradient preset) => preset switch
    {
        StrokeGradient.Lagoon => AppText.Get("ShotToolsColorLagoon"),
        StrokeGradient.Berry => AppText.Get("ShotToolsColorBerry"),
        StrokeGradient.Sunrise => AppText.Get("ShotToolsColorSunrise"),
        _ => AppText.Get("EditorCustom"),
    };

    private static readonly ColorSwatchPreset[] Presets =
    {
        new("Black", Color.FromArgb(255, 0, 0, 0)),
        new("White", Color.FromArgb(255, 255, 255, 255)),
        new("Gray", Color.FromArgb(255, 140, 140, 145)),
        new("Red", Color.FromArgb(255, 230, 51, 46)),
        new("Orange", Color.FromArgb(255, 255, 148, 41)),
        new("Yellow", Color.FromArgb(255, 255, 214, 51)),
        new("Green", Color.FromArgb(255, 61, 179, 87)),
        new("Teal", Color.FromArgb(255, 0, 184, 184)),
        new("Blue", Color.FromArgb(255, 51, 133, 245)),
        new("Purple", Color.FromArgb(255, 140, 89, 230)),
        new("Pink", Color.FromArgb(255, 255, 92, 168)),
        new("Brown", Color.FromArgb(255, 153, 102, 61)),
    };

    private readonly List<Button> _swatchButtons = new();
    private Button? _transparentButton;
    private bool _syncing;

    public SwatchColorPicker()
    {
        InitializeComponent();
        RegisterPropertyChangedCallback(AutomationProperties.NameProperty, OnAutomationNameChanged);
        SyncAutomationName();
        BuildSwatches();
        RegisterPropertyChangedCallback(AutomationProperties.AutomationIdProperty, (_, _) => SyncAutomationIds());
        SyncFromColor(Color);
    }

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color),
        typeof(Color),
        typeof(SwatchColorPicker),
        new PropertyMetadata(Colors.Red, OnColorPropertyChanged));

    public Color Color
    {
        get => (Color)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    public static readonly DependencyProperty IsAlphaEnabledProperty = DependencyProperty.Register(
        nameof(IsAlphaEnabled),
        typeof(bool),
        typeof(SwatchColorPicker),
        new PropertyMetadata(false, OnIsAlphaEnabledChanged));

    public bool IsAlphaEnabled
    {
        get => (bool)GetValue(IsAlphaEnabledProperty);
        set => SetValue(IsAlphaEnabledProperty, value);
    }

    public static readonly DependencyProperty AllowTransparentProperty = DependencyProperty.Register(
        nameof(AllowTransparent),
        typeof(bool),
        typeof(SwatchColorPicker),
        new PropertyMetadata(false, OnAllowTransparentChanged));

    /// <summary>When true, a leading "None" (transparent) swatch is offered.</summary>
    public bool AllowTransparent
    {
        get => (bool)GetValue(AllowTransparentProperty);
        set => SetValue(AllowTransparentProperty, value);
    }

    /// <summary>Raised only when the user selects a preset swatch or changes the custom picker.</summary>
    public event EventHandler<Color>? ColorChanged;

    public event EventHandler<StrokeGradient>? GradientChanged;
    public event EventHandler<AnnotationGradient>? CustomGradientChanged;
    public StrokeGradient? Gradient { get; private set; }
    public AnnotationGradient? CustomGradient { get; private set; }
    private AnnotationGradient? ActiveGradient => CustomGradient ?? Gradient?.Expand();

    public void ShowFillGradients(bool enabled, AnnotationGradient? gradient)
    {
        // Fills store even a named preset as a pair of stops. Keep its name and selection ring.
        if (enabled && gradient is not null)
        {
            foreach (var preset in Enum.GetValues<StrokeGradient>())
            {
                if (gradient != preset.Expand()) continue;
                ShowGradients(true, preset);
                return;
            }
        }
        ShowGradients(enabled, null, gradient);
    }

    public void ShowGradients(bool enabled, StrokeGradient? gradient, AnnotationGradient? custom = null)
    {
        if (enabled && PART_Gradients.Children.Count == 0)
        {
            foreach (var preset in Enum.GetValues<StrokeGradient>())
            {
                var content = new StackPanel { Spacing = 4 };
                content.Children.Add(new Border { Background = GradientBrush(preset.Expand()), Height = 20, CornerRadius = new CornerRadius(4) });
                var name = GradientName(preset);
                content.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
                var button = new Button
                {
                    Content = content, Tag = preset, Width = 72, Padding = new Thickness(4),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                var description = AppText.Format("ShotToolsGradientName", name);
                AutomationProperties.SetName(button, description);
                ToolTipService.SetToolTip(button, description);
                button.Click += (_, _) =>
                {
                    ShowGradients(true, preset);
                    GradientChanged?.Invoke(this, preset);
                    PART_DropButton.Flyout.Hide();
                };
                PART_Gradients.Children.Add(button);
            }
            SyncAutomationIds();
        }
        PART_EditGradient.Visibility = PART_Gradients.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled) custom = null;
        if (!enabled || custom is not null) gradient = null;
        if (Gradient == gradient && CustomGradient == custom) return;
        Gradient = gradient;
        CustomGradient = custom;
        SyncFromColor(Color);
    }

    internal static LinearGradientBrush GradientBrush(AnnotationGradient gradient, byte alpha = 255)
    {
        var (start, end) = gradient.Stops();
        var axis = AnnotationGradient.Axis(new(0, 0), new(1, 1), gradient.Angle ?? 0);
        return new LinearGradientBrush
        {
            StartPoint = new Point(axis.Start.X, axis.Start.Y), EndPoint = new Point(axis.End.X, axis.End.Y), Opacity = alpha / 255.0,
            GradientStops = { new GradientStop { Color = start }, new GradientStop { Color = end, Offset = 1 } },
        };
    }

    internal static void PositionGradient(LinearGradientBrush brush, AnnotationGradient gradient,
        PointD start, PointD end, double strokeWidth = 0)
    {
        var axis = AnnotationGradient.Axis(start, end, gradient.Angle, strokeWidth);
        if (brush.MappingMode != BrushMappingMode.Absolute) brush.MappingMode = BrushMappingMode.Absolute;
        brush.StartPoint = new Point(axis.Start.X, axis.Start.Y);
        brush.EndPoint = new Point(axis.End.X, axis.End.Y);
    }

    /// <summary>The options have closed, which is when one choice of a color has been made.</summary>
    public event EventHandler? ColorChoiceEnded;

    private void OnOptionsClosed(object? sender, object e)
    {
        PART_GradientEditor.Visibility = Visibility.Collapsed;
        PART_GradientEditor.Content = null;
        PART_Options.Visibility = Visibility.Visible;
        ColorChoiceEnded?.Invoke(this, EventArgs.Empty);
    }

    // Stop pickers edit only this local draft. Applying makes one undoable change, not a
    // full Studio edit on every sample from the color spectrum or number box.
    private void OnEditGradient(object sender, RoutedEventArgs e)
    {
        var initial = ActiveGradient ?? (Color.A == 0 ? StrokeGradient.Lagoon.Expand()
            : new AnnotationGradient(StudioArgb.From(Color).ToRgbHex(), StrokeGradient.Lagoon.Expand().End));
        var stops = initial.Stops();
        var panel = new StackPanel { Width = 224, Spacing = 8 };
        var ramp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var swap = new Button { Content = new SymbolIcon(Symbol.Switch), Width = 36, Height = 32, Padding = new Thickness(0) };
        Identify(swap, "Swap", AppText.Get("ShotToolsSwap"));
        ToolTipService.SetToolTip(swap, AppText.Get("ShotToolsSwap"));
        var preview = new Border { Width = panel.Width - swap.Width - ramp.Spacing, Height = 32, CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1), BorderBrush = PART_CurrentSwatch.BorderBrush };
        ramp.Children.Add(preview);
        ramp.Children.Add(swap);
        panel.Children.Add(ramp);

        void Identify(FrameworkElement element, string id, string name)
        {
            AutomationProperties.SetAutomationId(element, PickerId + "Gradient" + id);
            AutomationProperties.SetName(element, name);
        }

        SwatchColorPicker AddStop(string id, string name, string accessibleName, Color color)
        {
            var picker = new SwatchColorPicker { ColorNamer = c => StudioArgb.From(c).ToRgbHex(), Color = color };
            picker.SyncFromColor(color);
            Identify(picker, id, accessibleName);
            panel.Children.Add(new TextBlock { Text = name });
            panel.Children.Add(picker);
            return picker;
        }
        var start = AddStop("Start", AppText.Get("EditorControlStartText.Text"), AppText.Get("ShotToolsGradientStart"), stops.Start);
        var end = AddStop("End", AppText.Get("EditorControlEndText.Text"), AppText.Get("ShotToolsGradientEnd"), stops.End);
        var auto = new CheckBox { Content = AppText.Get("ShotToolsAutoDirection"), IsChecked = initial.Angle is null };
        Identify(auto, "Auto", AppText.Get("ShotToolsGradientAuto"));
        var direction = AppText.Get("ShotToolsGradientAutoHelp");
        ToolTipService.SetToolTip(auto, direction);
        AutomationProperties.SetHelpText(auto, direction);
        panel.Children.Add(auto);
        var angle = new NumberBox
        {
            Header = AppText.Get("ShotToolsAngleRange"), Minimum = 0, Maximum = 360,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = initial.Angle ?? 0, SmallChange = 1, LargeChange = 15,
        };
        Identify(angle, "Angle", AppText.Get("ShotToolsClockwiseAngle"));
        var clockwise = AppText.Get("ShotToolsClockwiseHelp");
        ToolTipService.SetToolTip(angle, clockwise);
        AutomationProperties.SetHelpText(angle, clockwise);
        panel.Children.Add(angle);
        var apply = new Button { Content = AppText.Get("ShotToolsApply"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        Identify(apply, "Apply", AppText.Get("ShotToolsApplyGradient"));
        var cancel = new Button { Content = AppText.Get("EditorCancel") };
        Identify(cancel, "Cancel", AppText.Get("ShotToolsCancelGradient"));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        panel.Children.Add(actions);

        AnnotationGradient Draft() => new(StudioArgb.From(start.Color).ToRgbHex(), StudioArgb.From(end.Color).ToRgbHex(),
            auto.IsChecked == true ? null : angle.Value);
        void RefreshDraft()
        {
            angle.IsEnabled = auto.IsChecked != true;
            apply.IsEnabled = !angle.IsEnabled || angle.Value is >= 0 and <= 360;
            if (!apply.IsEnabled) return;
            var draft = Draft();
            var brush = GradientBrush(draft);
            PositionGradient(brush, draft, default, new(preview.Width, preview.Height));
            preview.Background = brush;
        }
        swap.Click += (_, _) =>
        {
            (start.Color, end.Color) = (end.Color, start.Color);
            RefreshDraft();
        };
        start.ColorChanged += (_, _) => RefreshDraft();
        end.ColorChanged += (_, _) => RefreshDraft();
        auto.Checked += (_, _) => RefreshDraft();
        auto.Unchecked += (_, _) => RefreshDraft();
        angle.ValueChanged += (_, _) => RefreshDraft();
        cancel.Click += (_, _) => PART_DropButton.Flyout.Hide();
        apply.Click += (_, _) =>
        {
            var gradient = Draft();
            if (gradient != ActiveGradient)
            {
                ShowGradients(true, null, gradient);
                CustomGradientChanged?.Invoke(this, gradient);
            }
            PART_DropButton.Flyout.Hide();
        };
        RefreshDraft();
        PART_Options.Visibility = Visibility.Collapsed;
        panel.Loaded += (_, _) => start.PART_DropButton.Focus(FocusState.Programmatic);
        PART_GradientEditor.Content = panel;
        PART_GradientEditor.Visibility = Visibility.Visible;
    }

    private string PickerId => AutomationProperties.GetAutomationId(this);

    private void SyncAutomationIds()
    {
        AutomationProperties.SetAutomationId(PART_DropButton, PickerId + "Open");
        AutomationProperties.SetAutomationId(PART_CustomButton, PickerId + "CustomColor");
        AutomationProperties.SetAutomationId(PART_Picker, PickerId + "Spectrum");
        AutomationProperties.SetAutomationId(PART_EditGradient, PickerId + "EditGradient");
        if (_transparentButton is not null) AutomationProperties.SetAutomationId(_transparentButton, PickerId + "None");
        foreach (var button in _swatchButtons)
            AutomationProperties.SetAutomationId(button, PickerId + ((ColorSwatchPreset)button.Tag).Name);
        foreach (Button button in PART_Gradients.Children)
            AutomationProperties.SetAutomationId(button, PickerId + button.Tag);
    }

    private static void OnAutomationNameChanged(DependencyObject sender, DependencyProperty property) =>
        ((SwatchColorPicker)sender).SyncAutomationName();

    private void SyncAutomationName()
    {
        var name = AutomationProperties.GetName(this);
        AutomationProperties.SetName(PART_DropButton, string.IsNullOrWhiteSpace(name) ? AppText.Get("ShotToolsChooseColor") : name);
    }

    private static void OnColorPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SwatchColorPicker)d).SyncFromColor((Color)e.NewValue);
    }

    private static void OnIsAlphaEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SwatchColorPicker)d).PART_Picker.IsAlphaEnabled = (bool)e.NewValue;
    }

    private static void OnAllowTransparentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (SwatchColorPicker)d;
        control.BuildSwatches();
        control.SyncFromColor(control.Color);
    }

    private void BuildSwatches()
    {
        PART_Swatches.Children.Clear();
        _swatchButtons.Clear();
        _transparentButton = null;

        if (AllowTransparent)
        {
            var noneButton = new Button
            {
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(48, 0, 0, 0)),
                Content = new FontIcon
                {
                    FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                    FontSize = 12,
                    Glyph = "\uE711",
                },
            };
            ToolTipService.SetToolTip(noneButton, AppText.Get("ShotToolsTransparent"));
            AutomationProperties.SetName(noneButton, AppText.Get("EditorControlNoneContent.Content"));
            noneButton.Click += OnTransparentClick;
            _transparentButton = noneButton;
            PART_Swatches.Children.Add(noneButton);
        }

        foreach (var preset in Presets)
        {
            var button = new Button
            {
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(preset.Color),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(48, 0, 0, 0)),
                Tag = preset,
            };
            ToolTipService.SetToolTip(button, preset.DisplayName);
            AutomationProperties.SetName(button, preset.DisplayName);
            button.Click += OnSwatchClick;
            _swatchButtons.Add(button);
            PART_Swatches.Children.Add(button);
        }
        SyncAutomationIds();
    }

    private void OnSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorSwatchPreset preset })
        {
            ApplyColor(preset.Color);
        }
    }

    private void OnTransparentClick(object sender, RoutedEventArgs e)
    {
        ApplyColor(Colors.Transparent);
    }

    private void OnPickerColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_syncing)
        {
            return;
        }

        ApplyColor(args.NewColor);
    }

    private void ApplyColor(Color color)
    {
        Gradient = null;
        CustomGradient = null;
        if (!ColorsEqual(Color, color))
        {
            Color = color;
        }
        else
        {
            SyncFromColor(color);
        }

        ColorChanged?.Invoke(this, color);
    }

    private void SyncFromColor(Color color)
    {
        _syncing = true;

        var transparent = IsTransparent(color);

        if (!transparent && !ColorsEqual(PART_Picker.Color, color))
        {
            PART_Picker.Color = color;
        }

        var gradient = ActiveGradient;
        PART_CurrentSwatch.Background = gradient is not null ? GradientBrush(gradient, color.A)
            : new SolidColorBrush(transparent ? Colors.Transparent : color);
        PART_CustomSwatch.Background = new SolidColorBrush(transparent ? Colors.Transparent : color);
        PART_TransparentGlyph.Visibility = transparent ? Visibility.Visible : Visibility.Collapsed;
        PART_EditGradient.Content = gradient is null ? AppText.Get("ShotToolsCustomGradient.Content") : AppText.Get("ShotToolsEditGradient");
        PART_ColorLabel.Text = Gradient is { } preset ? GradientName(preset)
            : gradient is not null ? AppText.Get("EditorControlGradientContent.Content") : DescribeColor(color, transparent);
        var description = gradient is null ? PART_ColorLabel.Text
            : AppText.Format("ShotToolsGradientDescription", Gradient is null ? AppText.Get("EditorCustom") : PART_ColorLabel.Text,
                gradient.Start, gradient.End, gradient.Angle is { } angle ? $"{angle}°" : AppText.Get("StudioAspectAuto.Text"));
        AutomationProperties.SetItemStatus(PART_DropButton, description);
        ToolTipService.SetToolTip(PART_DropButton, description);

        UpdateSelectionVisuals(color, transparent);

        _syncing = false;
    }

    /// <summary>What to call a color when the caller knows better than the presets do. Null leaves it to them.</summary>
    public Func<Color, string?>? ColorNamer { get; set; }

    private string DescribeColor(Color color, bool transparent)
    {
        if (ColorNamer?.Invoke(color) is { } known)
        {
            return known;
        }

        if (transparent && AllowTransparent)
        {
            return AppText.Get("EditorControlNoneContent.Content");
        }

        foreach (var preset in Presets)
        {
            if (ColorsEqual(preset.Color, color))
            {
                return preset.DisplayName;
            }
        }

        return AppText.Get("EditorCustom");
    }

    private void UpdateSelectionVisuals(Color color, bool transparent)
    {
        var accent = AccentBrush();
        Brush Idle() => new SolidColorBrush(Windows.UI.Color.FromArgb(48, 0, 0, 0));

        if (_transparentButton is not null)
        {
            var selected = ActiveGradient is null && transparent && AllowTransparent;
            _transparentButton.BorderBrush = selected ? accent : Idle();
            _transparentButton.BorderThickness = new Thickness(selected ? 2 : 1);
        }

        foreach (Button button in PART_Gradients.Children)
        {
            var selected = Gradient == (StrokeGradient)button.Tag;
            button.BorderBrush = selected ? accent : Idle();
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            AutomationProperties.SetItemStatus(button, selected ? AppText.Get("EditorSelected") : AppText.Get("ShotToolsNotSelected"));
        }

        foreach (var button in _swatchButtons)
        {
            if (button.Tag is ColorSwatchPreset preset)
            {
                var selected = ActiveGradient is null && !transparent && ColorsEqual(preset.Color, color);
                button.BorderBrush = selected ? accent : Idle();
                button.BorderThickness = new Thickness(selected ? 2 : 1);
            }
        }
    }

    private static Brush AccentBrush()
    {
        if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var value)
            && value is Brush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Colors.DodgerBlue);
    }

    private static bool IsTransparent(Color color) => color.A == 0;

    private static bool ColorsEqual(Color a, Color b) =>
        a.A == b.A && a.R == b.R && a.G == b.G && a.B == b.B;
}
