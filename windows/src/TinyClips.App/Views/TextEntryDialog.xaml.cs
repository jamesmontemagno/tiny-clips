using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.ScreenshotEditor;
using Windows.UI;
using TinyClips.Core.Editing;

namespace TinyClips.App;

/// <summary>
/// Modal text-entry dialog for the screenshot editor. Replaces the fragile inline
/// overlay text box: it lets the user type multi-line text and toggle bold, italic,
/// underline and strikethrough, pick a font, size and color, with a live preview,
/// then confirm with OK. Used both to add new text and to edit an existing label.
/// </summary>
public sealed partial class TextEntryDialog : ContentDialog
{
    private bool _initializing = true;
    private readonly bool _isEdit;
    private CalloutShape? _shape;
    private double _pointerWidth;
    private bool _hasExplicitPointerWidth;
    private readonly double? _placedFontSize;
    private Color _key;
    private readonly int _imageWidth;
    private readonly double? _fixedWidth;
    private readonly double _minimumHeight;
    private bool _isCustom;
    internal bool IsKeyboardConfirmed { get; private set; }
    internal LookLabels? NewLabels { private get; init; }
    private LookLabels? _dialogLabels;
    private TextBoxStyle _textBoxStyle;

    public TextEntryDialog(
        IEnumerable<string> fonts,
        string text,
        string fontFamily,
        double fontSize,
        Color color,
        bool bold,
        bool italic,
        bool underline,
        bool strikethrough,
        TextBoxStyle textBoxStyle,
        bool isEdit, CalloutShape? shape, double pointerWidth, bool hasExplicitPointerWidth, Color key, int imageWidth,
        double? fixedWidth = null, double minimumHeight = 0)
    {
        _isEdit = isEdit;
        _shape = shape;
        _placedFontSize = isEdit && shape.HasValue ? fontSize : null;
        _hasExplicitPointerWidth = hasExplicitPointerWidth;
        _pointerWidth = hasExplicitPointerWidth || _placedFontSize.HasValue ? pointerWidth : CalloutAppearance.InitialPointerWidth(fontSize);
        _key = key;
        _imageWidth = imageWidth;
        _fixedWidth = fixedWidth;
        _minimumHeight = minimumHeight;
        InitializeComponent();

        Title = isEdit ? AppText.Get("ShotToolsEditText") : AppText.Get("ShotToolsAddText");
        PrimaryButtonText = isEdit ? AppText.Get("ShotToolsApply") : AppText.Get("ShotToolsAddText");
        AppearancePicker.Configure("TextDialog", showNames: true);
        AppearancePicker.ShapePicked += OnShapePicked;
        AppearancePicker.StylePicked += OnPresetPicked;

        foreach (var font in fonts)
        {
            FontCombo.Items.Add(new ComboBoxItem { Content = font, Tag = font });
        }
        SelectFont(fontFamily);

        EntryBox.Text = text;
        SizeBox.Value = fontSize;
        BoldToggle.IsChecked = bold;
        ItalicToggle.IsChecked = italic;
        UnderlineToggle.IsChecked = underline;
        StrikeToggle.IsChecked = strikethrough;
        _textBoxStyle = textBoxStyle;

        ResultColor = color;
        TextColorPicker.Color = color;
        SyncTextBoxControls();

        _initializing = false;
        IsPrimaryButtonEnabled = CanConfirm;
        UpdatePreview();

        Opened += (_, _) => { IsKeyboardConfirmed = false; EntryBox.Focus(FocusState.Programmatic); };
    }

    public string ResultText => EntryBox.Text;

    public string ResultFont =>
        FontCombo.SelectedItem is ComboBoxItem { Tag: string f } ? f : "Segoe UI";

    public double ResultSize => SizeBox.Value;
    private double PreviewFontSize => double.IsFinite(ResultSize) ? ResultSize : 28;

    public Color ResultColor { get; private set; }

    public bool ResultBold => BoldToggle.IsChecked == true;

    public bool ResultItalic => ItalicToggle.IsChecked == true;

    public bool ResultUnderline => UnderlineToggle.IsChecked == true;

    public bool ResultStrikethrough => StrikeToggle.IsChecked == true;

    public TextBoxStyle ResultTextBoxStyle => _textBoxStyle;
    private bool CanConfirm => double.IsFinite(SizeBox.Value) &&
        ((_isEdit && !_shape.HasValue) || !string.IsNullOrWhiteSpace(EntryBox.Text));
    internal AnnotationText Result => new(ResultText, ResultFont, ResultSize, ResultColor,
        ResultBold, ResultItalic, ResultUnderline, ResultStrikethrough, ResultTextBoxStyle, _shape, _pointerWidth, _hasExplicitPointerWidth);

    private void OnDialogKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter ||
            !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
        e.Handled = true;
        if (!IsPrimaryButtonEnabled) return;
        IsKeyboardConfirmed = true;
        Hide();
    }

    private void SelectFont(string font)
    {
        for (var i = 0; i < FontCombo.Items.Count; i++)
        {
            if (FontCombo.Items[i] is ComboBoxItem { Tag: string f } && f == font)
            {
                FontCombo.SelectedIndex = i;
                return;
            }
        }

        FontCombo.SelectedIndex = 0;
    }

    private void OnFormattingChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => UpdatePreview();

    private void OnBoxExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (_initializing)
        {
            return;
        }

        // Wait for the expanded content to lay out, then reveal it.
        sender.LayoutUpdated += RevealExpandedBox;
    }

    private void RevealExpandedBox(object? sender, object e)
    {
        BoxExpander.LayoutUpdated -= RevealExpandedBox;
        ContentScroller.ChangeView(null, ContentScroller.ScrollableHeight, null);
    }

    private void OnFontChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

    private void OnSizeChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_initializing) return;
        IsPrimaryButtonEnabled = CanConfirm;
        if (double.IsFinite(args.NewValue))
        {
            ResultColor = _textBoxStyle.TextColorAtFontSize(ResultColor, args.NewValue);
            _textBoxStyle = _textBoxStyle.AtFontSize(args.NewValue);
            if (!_hasExplicitPointerWidth && !_placedFontSize.HasValue)
                _pointerWidth = CalloutAppearance.InitialPointerWidth(args.NewValue);
            SyncTextBoxControls();
        }
        UpdatePreview();
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        IsPrimaryButtonEnabled = CanConfirm;
        UpdatePreview();
    }

    private void OnColorChanged(object? sender, Color color)
    {
        if (_initializing || color == ResultColor)
        {
            return;
        }
        ResultColor = color;
        _textBoxStyle = _textBoxStyle.WithExplicitForeground();
        SyncPresetChoice();
        UpdatePreview();
    }

    private void OnShapePicked(CalloutShape? shape)
    {
        if (_initializing || shape == _shape) return;
        if ((_dialogLabels ?? NewLabels) is { } labels)
        {
            // Keep unfinished formatting local to this dialog. Only OK on the final
            // variant publishes defaults; switching variants never copies another label.
            _dialogLabels = labels.With(_shape, new(_key,
                _textBoxStyle.Overrides.HasFlag(TextStyleOverrides.Foreground) ? ResultColor : null,
                _textBoxStyle, ResultFont, PreviewFontSize, ResultBold, ResultItalic, ResultUnderline,
                ResultStrikethrough, _hasExplicitPointerWidth ? _pointerWidth : null));
            var next = labels.For(shape);
            _initializing = true;
            _key = next.Accent;
            SelectFont(next.Font);
            SizeBox.Value = next.Size;
            BoldToggle.IsChecked = next.Bold;
            ItalicToggle.IsChecked = next.Italic;
            UnderlineToggle.IsChecked = next.Underline;
            StrikeToggle.IsChecked = next.Strikethrough;
            _hasExplicitPointerWidth = next.PointerWidth.HasValue;
            _pointerWidth = next.PointerWidth ?? CalloutAppearance.InitialPointerWidth(next.Size);
            _textBoxStyle = next.Box;
            ResultColor = next.Color;
            _initializing = false;
        }
        else
            (_textBoxStyle, ResultColor) = CalloutAppearance.ForShape(shape, _textBoxStyle, ResultColor, _key, PreviewFontSize, _shape);
        _shape = shape;
        IsPrimaryButtonEnabled = CanConfirm;
        SyncTextBoxControls();
        UpdatePreview();
    }

    private void OnPresetPicked(TextBoxPreset preset)
    {
        var resolved = TextBoxStyle.Resolve(preset, _key, PreviewFontSize);
        _textBoxStyle = resolved.Style with { Overrides = TextStyleOverrides.All };
        ResultColor = resolved.TextColor;
        BoxExpander.IsExpanded = false;

        SyncTextBoxControls();
        UpdatePreview();
    }

    private void OnPointerSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_initializing) return;
        _pointerWidth = e.NewValue;
        _hasExplicitPointerWidth = true;
        UpdatePreview();
    }

    private void OnBackgroundColorChanged(object? sender, Color color)
    {
        if (_initializing)
        {
            return;
        }
        _textBoxStyle = (_textBoxStyle with { BackgroundColor = color }).AsCustom(TextStyleOverrides.Background);
        SyncTextBoxControls();
        UpdatePreview();
    }

    private void OnBackgroundOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }
        var background = AnnotationColorMath.WithOpacity(
            _textBoxStyle.BackgroundColor,
            e.NewValue / 100,
            Color.FromArgb(255, 245, 245, 248));
        _textBoxStyle = (_textBoxStyle with { BackgroundColor = background }).AsCustom(TextStyleOverrides.Background);
        SyncTextBoxControls();
        UpdatePreview();
    }

    private void OnBorderColorChanged(object? sender, Color color)
    {
        if (_initializing)
        {
            return;
        }
        _textBoxStyle = (_textBoxStyle with { BorderColor = color }).AsCustom(TextStyleOverrides.Border);
        SyncTextBoxControls();
        UpdatePreview();
    }

    private void OnBoxMetricChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_initializing || !double.IsFinite(args.NewValue))
        {
            return;
        }
        _textBoxStyle = sender == BorderWidthBox
            ? (_textBoxStyle with { BorderWidth = args.NewValue }).AsCustom(TextStyleOverrides.BorderWidth)
            : sender == PaddingBox
                ? (_textBoxStyle with { Padding = args.NewValue }).AsCustom(TextStyleOverrides.Padding)
                : (_textBoxStyle with { CornerRadius = args.NewValue }).AsCustom(TextStyleOverrides.Radius);
        SyncPresetChoice();
        UpdatePreview();
    }

    private void SyncTextBoxControls()
    {
        var wasInitializing = _initializing;
        _initializing = true;
        if (!_isEdit && !_textBoxStyle.Overrides.HasFlag(TextStyleOverrides.Foreground))
            ResultColor = _textBoxStyle.BackgroundColor.A > 0
                ? TextBoxStyle.ContrastTextColor(_textBoxStyle.BackgroundColor, PreviewFontSize) : _key;
        BackgroundColorPicker.Color = _textBoxStyle.BackgroundColor;
        BorderColorPicker.Color = _textBoxStyle.BorderColor;
        BorderWidthBox.Value = _textBoxStyle.BorderWidth;
        PaddingBox.Value = _textBoxStyle.Padding;
        CornerRadiusBox.Value = _textBoxStyle.CornerRadius;
        CornerRadiusBox.Visibility = CalloutAppearance.ShowsRadius(_shape, _textBoxStyle) ? Visibility.Visible : Visibility.Collapsed;
        PointerSizeSlider.Visibility = _shape.HasValue ? Visibility.Visible : Visibility.Collapsed;
        PointerSizeSlider.Value = _pointerWidth;
        BackgroundOpacitySlider.Value = _textBoxStyle.BackgroundColor.A / 255.0 * 100;
        TextColorPicker.Color = ResultColor;
        SyncPresetChoice();
        _initializing = wasInitializing;
    }

    private void SyncPresetChoice()
    {
        var wasInitializing = _initializing;
        _initializing = true;
        var custom = AppearancePicker.Show(_shape, _textBoxStyle, ResultColor, _key, PreviewFontSize) == TextBoxPreset.Custom;
        if (_isCustom != custom) BoxExpander.IsExpanded = custom;
        _isCustom = custom;
        _initializing = wasInitializing;
    }

    private void UpdatePreview()
    {
        if (_initializing)
        {
            return;
        }

        var text = EntryBox.Text;
        PreviewText.Text = string.IsNullOrEmpty(text) ? AppText.Get("ShotToolsPreview") : text;
        PreviewText.Foreground = new SolidColorBrush(ResultColor);
        PreviewText.FontSize = PreviewFontSize;
        PreviewText.FontFamily = new FontFamily(ResultFont);
        PreviewText.FontWeight = ResultBold ? FontWeights.Bold : FontWeights.Normal;
        PreviewText.FontStyle = ResultItalic
            ? Windows.UI.Text.FontStyle.Italic
            : Windows.UI.Text.FontStyle.Normal;

        var decorations = Windows.UI.Text.TextDecorations.None;
        if (ResultUnderline)
        {
            decorations |= Windows.UI.Text.TextDecorations.Underline;
        }
        if (ResultStrikethrough)
        {
            decorations |= Windows.UI.Text.TextDecorations.Strikethrough;
        }
        PreviewText.TextDecorations = decorations;
        if (_shape is { } shape)
        {
            // Measure in image pixels first; only the outer Viewbox scales the result for this well.
            var sample = new ScreenshotAnnotation { Tool = EditTool.Callout, CalloutShape = shape, CalloutMinimumHeight = _minimumHeight };
            Result.ApplyTo(sample);
            sample.Text = PreviewText.Text;
            sample.FontSize = PreviewText.FontSize;
            var w = _fixedWidth ?? CalloutLayout.AutoWidth(sample, _imageWidth, CalloutTextMetrics.NaturalWidth(sample), CalloutTextMetrics.Measure);
            if (CalloutTextMetrics.Measure(sample, w) is not { } metrics)
            {
                PreviewContent.Visibility = Visibility.Collapsed;
                return;
            }
            PreviewContent.Visibility = Visibility.Visible;
            var half = _textBoxStyle.BorderWidth / 2;
            var body = new RectD(half, half, w, metrics.Height);
            var area = metrics.Ink.Apply(CalloutGeometry.TextArea(body, shape, _textBoxStyle));
            PreviewText.Width = area.Width;
            PreviewText.TextAlignment = TextAlignment.Center;
            PreviewText.TextWrapping = metrics.UsesSoftWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
            var tip = new PointD(body.Center.X, body.Bottom + (_pointerWidth > 0 ? CalloutAppearance.InitialTailLength(_placedFontSize ?? PreviewFontSize) : 0));
            PreviewContent.Width = body.Right + half;
            PreviewContent.Height = tip.Y + half;
            PreviewContour.Visibility = Visibility.Visible;
            PreviewContour.Data = CalloutXamlGeometry.Create(body, tip, _textBoxStyle, _pointerWidth, shape);
            PreviewContour.Fill = new SolidColorBrush(_textBoxStyle.BackgroundColor);
            PreviewContour.Stroke = new SolidColorBrush(_textBoxStyle.BorderColor);
            PreviewContour.StrokeThickness = _textBoxStyle.BorderWidth;
            PreviewBox.HorizontalAlignment = HorizontalAlignment.Left;
            PreviewBox.VerticalAlignment = VerticalAlignment.Top;
            PreviewBox.Background = null;
            PreviewBox.BorderThickness = new Thickness(0);
            PreviewBox.Padding = new Thickness(0);
            PreviewBox.Margin = new Thickness(area.X, area.Y, 0, 0);
            return;
        }
        PreviewContent.Visibility = Visibility.Visible;
        PreviewContent.Width = PreviewContent.Height = PreviewText.Width = double.NaN;
        PreviewText.ClearValue(TextBlock.TextAlignmentProperty);
        PreviewText.TextWrapping = TextWrapping.NoWrap;
        PreviewContour.Visibility = Visibility.Collapsed;
        PreviewBox.HorizontalAlignment = HorizontalAlignment.Center;
        PreviewBox.VerticalAlignment = VerticalAlignment.Center;
        PreviewBox.Margin = new Thickness(0);
        PreviewBox.Background = new SolidColorBrush(_textBoxStyle.BackgroundColor);
        PreviewBox.BorderBrush = new SolidColorBrush(_textBoxStyle.BorderColor);
        PreviewBox.BorderThickness = new Thickness(_textBoxStyle.BorderWidth);
        PreviewBox.Padding = new Thickness(_textBoxStyle.Padding);
        PreviewBox.CornerRadius = new CornerRadius(_textBoxStyle.CornerRadius);
    }
}
