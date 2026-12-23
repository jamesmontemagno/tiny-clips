using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Controls;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.System;

namespace TinyClips.App;

internal sealed class PrecisionResultWindow : Window
{
    private const string CopyGlyph = "\uE8C8";
    private static readonly TimeSpan CopiedFeedback = CopyFeedback.Duration;

    private readonly StackPanel _content = new() { Spacing = 12, Padding = new Thickness(24, 12, 24, 12) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private bool _closed;

    public PrecisionResultWindow(SampledColor sample) : this("Sampled color", 390)
    {
        var ramp = new Grid { ColumnSpacing = 4 };
        var rows = new StackPanel { Spacing = 4 };
        var swatches = new Dictionary<SampledColor, Button>();
        var values = new Dictionary<PrecisionColorFormat, TextBlock>();
        foreach (var color in sample.Swatches())
        {
            var label = color == sample ? $"Original color {color.Hex}" : color.Hex;
            var swatch = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 70,
                Padding = new Thickness(3),
                Content = new Border
                {
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, color.Red, color.Green, color.Blue)),
                    CornerRadius = new CornerRadius(4),
                },
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            ToolTipService.SetToolTip(swatch, label);
            swatch.Click += async (_, _) =>
            {
                Select(color);
                await CopyAsync("HEX", color.Hex);
            };
            Grid.SetColumn(swatch, ramp.ColumnDefinitions.Count);
            ramp.ColumnDefinitions.Add(new ColumnDefinition());
            ramp.Children.Add(swatch);
            swatches.Add(color, swatch);
        }
        _content.Children.Add(ramp);
        foreach (var format in Enum.GetValues<PrecisionColorFormat>())
        {
            var label = format.ToString().ToUpperInvariant();
            var value = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            values.Add(format, value);
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Style = StyleFor("BodyStrongTextBlockStyle") });
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            var copy = new Button { Content = new SymbolIcon(Symbol.Copy), Style = StyleFor("SubtleButtonStyle") };
            AutomationProperties.SetName(copy, $"Copy {label}");
            ToolTipService.SetToolTip(copy, $"Copy {label}");
            copy.Click += async (_, _) =>
            {
                // The status line is announced already.
                if (await CopyAsync(label, value.Text)) CopyFeedback.Show(copy, announce: false);
            };
            Grid.SetColumn(copy, 2);
            row.Children.Add(copy);
            rows.Children.Add(row);
        }
        _content.Children.Add(rows);
        AddCopyButton("Copy all", () => string.Join(Environment.NewLine, values.Values.Select(value => value.Text)));
        Select(sample);

        void Select(SampledColor color)
        {
            foreach (var (item, button) in swatches)
            {
                var selected = item == color;
                var tile = (Border)button.Content;
                tile.Child = selected ? new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 16,
                    Foreground = new SolidColorBrush(299 * item.Red + 587 * item.Green + 114 * item.Blue > 128000
                        ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White),
                } : null;
                AutomationProperties.SetName(button, $"{(item == sample ? "Original color" : "Color")} {item.Hex}{(selected ? ", selected" : "")}");
            }
            foreach (var (format, value) in values)
                value.Text = color.Format(format);
        }
    }

    public PrecisionResultWindow(PrecisionMeasurement measurement)
        : this("Screen measurement", 302 + 32 * measurement.Groups.Sum(group => group.Count))
    {
        _content.Children.Add(CreateMeasurementHero(measurement));
        var rows = new StackPanel { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        foreach (var group in measurement.Groups)
        {
            if (rows.Children.Count > 0)
            {
                var divider = new Microsoft.UI.Xaml.Shapes.Rectangle { Style = StyleFor("PrecisionDividerStyle") };
                AutomationProperties.SetAccessibilityView(divider, AccessibilityView.Raw);
                rows.Children.Add(divider);
            }
            foreach (var row in group)
                rows.Children.Add(CreateMeasurementRow(row));
        }
        _content.Children.Add(new Border { Style = StyleFor("SettingCardStyle"), Padding = new Thickness(4), Child = rows });

        var sizeRow = measurement.Rows.Single(row => row.Label == "Size");
        AddCopyButton("Copy all", measurement.CopyAll, "All values", "Copy all values", accent: false);
        var copySize = AddCopyButton("Copy size", () => sizeRow.CopyText, "Size", sizeRow.AccessibleName);
        copySize.Loaded += (_, _) => copySize.Focus(FocusState.Programmatic);
    }

    private static FrameworkElement CreateMeasurementHero(PrecisionMeasurement measurement)
    {
        var hero = new TextBlock
        {
            Text = measurement.Size,
            Style = StyleFor("TitleLargeTextBlockStyle"),
            TextWrapping = TextWrapping.NoWrap,
        };
        Typography.SetNumeralAlignment(hero, FontNumeralAlignment.Tabular);
        var unit = new TextBlock
        {
            Text = "px",
            Style = StyleFor("PrecisionQuietTextStyle"),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 6),
        };
        var headline = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { hero, unit } };
        AutomationProperties.SetName(headline, measurement.Rows.Single(row => row.Label == "Size").SpokenValue);

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        // The headline shrinks rather than wraps when a very large area leaves it too little room.
        text.Children.Add(new Viewbox { Child = headline, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left });
        text.Children.Add(new TextBlock { Text = measurement.AspectCaption, Style = StyleFor("PrecisionQuietTextStyle") });
        if (measurement.ScaleCaption is { } scaleCaption)
            text.Children.Add(new TextBlock { Text = scaleCaption, Style = StyleFor("PrecisionQuietCaptionStyle"), TextWrapping = TextWrapping.Wrap });

        var layout = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 4, 0, 4) };
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.Children.Add(text);
        var diagram = CreateProportionDiagram(measurement.Region);
        Grid.SetColumn(diagram, 1);
        layout.Children.Add(diagram);
        return layout;
    }

    // The area drawn to scale, with its width below and its height beside it. The information is
    // all in the list, so the drawing stays out of the accessibility tree.
    private static FrameworkElement CreateProportionDiagram(PixelRect region)
    {
        const double maxWidth = 96;
        const double maxHeight = 56;
        var fit = Math.Min(maxWidth / Math.Max(1, region.Width), maxHeight / Math.Max(1, region.Height));
        var boxWidth = Math.Max(8, Math.Round(region.Width * fit));
        var boxHeight = Math.Max(8, Math.Round(region.Height * fit));

        var box = new Border
        {
            Style = StyleFor("PrecisionBoxStyle"),
            Width = boxWidth,
            Height = boxHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var width = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        width.Children.Add(CreateDimensionLine(horizontal: true, boxWidth));
        width.Children.Add(CreateDimensionLabel(region.Width, new Thickness(0, 2, 0, 0)));
        Grid.SetRow(width, 1);
        var height = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        height.Children.Add(CreateDimensionLine(horizontal: false, boxHeight));
        height.Children.Add(CreateDimensionLabel(region.Height, new Thickness(6, 0, 0, 0)));
        Grid.SetColumn(height, 1);

        var diagram = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        diagram.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        diagram.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        diagram.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        diagram.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        diagram.Children.Add(box);
        diagram.Children.Add(width);
        diagram.Children.Add(height);
        AutomationProperties.SetAccessibilityView(diagram, AccessibilityView.Raw);
        return diagram;
    }

    private static TextBlock CreateDimensionLabel(int value, Thickness margin)
    {
        var label = new TextBlock
        {
            Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Style = StyleFor("PrecisionQuietCaptionStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
        };
        Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        return label;
    }

    // A hairline with a tick at each end, 7 DIP across.
    private static Grid CreateDimensionLine(bool horizontal, double length)
    {
        var line = new Grid { Width = horizontal ? length : 7, Height = horizontal ? 7 : length };
        line.Children.Add(new Border
        {
            Style = StyleFor("PrecisionGuideStyle"),
            Width = horizontal ? double.NaN : 1,
            Height = horizontal ? 1 : double.NaN,
            HorizontalAlignment = horizontal ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            VerticalAlignment = horizontal ? VerticalAlignment.Center : VerticalAlignment.Stretch,
        });
        foreach (var far in new[] { false, true })
        {
            line.Children.Add(new Border
            {
                Style = StyleFor("PrecisionGuideStyle"),
                Width = horizontal ? 1 : double.NaN,
                Height = horizontal ? double.NaN : 1,
                HorizontalAlignment = horizontal ? (far ? HorizontalAlignment.Right : HorizontalAlignment.Left) : HorizontalAlignment.Stretch,
                VerticalAlignment = horizontal ? VerticalAlignment.Stretch : (far ? VerticalAlignment.Bottom : VerticalAlignment.Top),
            });
        }
        return line;
    }

    private Button CreateMeasurementRow(MeasurementRow row)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = row.Label, Style = StyleFor("PrecisionQuietTextStyle") });
        if (row.Hint is not null)
            label.Children.Add(new TextBlock { Text = row.Hint, Style = StyleFor("PrecisionQuietCaptionStyle"), VerticalAlignment = VerticalAlignment.Center });

        var value = new TextBlock { Text = row.Value, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        var detail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        detail.Children.Add(value);
        if (row.Unit is not null)
            detail.Children.Add(new TextBlock { Text = row.Unit, Style = StyleFor("PrecisionQuietCaptionStyle"), VerticalAlignment = VerticalAlignment.Center });

        var glyph = new FontIcon { Glyph = CopyGlyph, Style = StyleFor("PrecisionQuietGlyphStyle") };
        var copied = new TextBlock { Text = "Copied", Style = StyleFor("CaptionTextBlockStyle"), Visibility = Visibility.Collapsed };
        var feedback = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { copied, glyph },
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(144) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        grid.Children.Add(label);
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);
        Grid.SetColumn(feedback, 2);
        grid.Children.Add(feedback);

        var button = new Button
        {
            Content = grid,
            Style = StyleFor("SubtleButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 32,
            Padding = new Thickness(12, 4, 12, 4),
        };
        AutomationProperties.SetName(button, row.AccessibleName);
        ToolTipService.SetToolTip(button, row.Tip);

        var showing = 0;
        button.Click += async (_, _) =>
        {
            if (!await CopyAsync(row.Label, row.CopyText) || _closed)
                return;
            var mine = ++showing;
            glyph.Glyph = CopyFeedback.CheckGlyph;
            copied.Visibility = Visibility.Visible;
            await Task.Delay(CopiedFeedback);
            if (_closed || mine != showing)
                return;
            glyph.Glyph = CopyGlyph;
            copied.Visibility = Visibility.Collapsed;
        };
        return button;
    }

    public PrecisionResultWindow(string[] values) : this("QR and barcode results", values.Length > 1 ? 398 : 340)
    {
        var choices = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(choices, "Decoded codes");
        for (var index = 0; index < values.Length; index++)
            choices.Items.Add($"Code {index + 1} of {values.Length}");
        if (values.Length > 1)
            _content.Children.Add(choices);
        var payload = new TextBox
        {
            Header = "Decoded text",
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            Height = 136,
        };
        _content.Children.Add(payload);

        var current = values[0];
        AddCopyButton("Copy", () => current);
        var open = new Button { Content = "Open link\u2026" };
        open.Click += async (_, _) =>
        {
            try
            {
                if (PrecisionCapture.GetWebLink(current) is not { } uri)
                    return;
                var confirmation = new ContentDialog
                {
                    Title = "Open link in your browser?",
                    Content = new TextBox { Text = uri.AbsoluteUri, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120 },
                    PrimaryButtonText = "Open link",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = _content.XamlRoot,
                    RequestedTheme = _content.ActualTheme,
                };
                if (await confirmation.ShowAsync() != ContentDialogResult.Primary)
                    return;
                if (!await Launcher.LaunchUriAsync(uri))
                    SetStatus("Could not open the link.");
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
                or IOException or UnauthorizedAccessException)
            {
                SetStatus("Could not open the link.");
            }
        };

        _actions.Children.Insert(1, open);
        choices.SelectionChanged += (_, _) => Load(choices.SelectedIndex);
        choices.SelectedIndex = 0;

        void Load(int index)
        {
            if (index < 0) return;
            current = values[index];
            payload.Text = current;
            open.Visibility = PrecisionCapture.GetWebLink(current) is null ? Visibility.Collapsed : Visibility.Visible;
            _status.Text = string.Empty;
        }
    }

    private PrecisionResultWindow(string title, int height)
    {
        Title = $"Tiny Clips — {title}";
        WindowIcon.Apply(AppWindow);
        SystemBackdrop = new MicaBackdrop();
        var root = new Grid();
        root.RequestedTheme = App.Services.GetRequiredService<ICaptureSettings>().Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heading = new TextBlock { Text = title, Style = StyleFor("SubtitleTextBlockStyle"), Margin = new Thickness(24, 16, 24, 4) };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        root.Children.Add(heading);
        var scroll = new ScrollViewer { Content = _content };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        var footer = new Grid { Padding = new Thickness(24, 8, 24, 20), ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _status.Style = StyleFor("CaptionTextBlockStyle");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        footer.Children.Add(_status);
        Grid.SetColumn(_actions, 1);
        footer.Children.Add(_actions);
        var done = new Button { Content = "Done", MinWidth = 80 };
        done.Click += (_, _) => Close();
        _actions.Children.Add(done);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;
        Closed += (_, _) => _closed = true;
        root.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Escape });
        root.KeyboardAccelerators[0].Invoked += (_, args) =>
        {
            args.Handled = true;
            Close();
        };
        WindowCaptureVisibility.Register(this);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, WinRT.Interop.WindowNative.GetWindowHandle(this), 500, height);
    }

    private static Style StyleFor(string key) => (Style)Application.Current.Resources[key];

    private Button AddCopyButton(string title, Func<string> value, string? label = null, string? accessibleName = null, bool accent = true)
    {
        var copy = new Button { Content = title };
        if (accent)
            copy.Style = StyleFor("AccentButtonStyle");
        if (accessibleName is not null)
            AutomationProperties.SetName(copy, accessibleName);
        copy.Click += async (_, _) =>
        {
            if (await CopyAsync(label, value())) CopyFeedback.Show(copy, announce: false);
        };
        _actions.Children.Insert(0, copy);
        return copy;
    }

    internal async Task<bool> CopyAsync(string? label, string text)
    {
        try
        {
            await ClipboardService.CopyPrivateTextAsync(text);
            SetStatus(label is null ? "Copied." : $"{label} copied.");
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            SetStatus("Could not copy. Try again.");
            return false;
        }
    }

    private void SetStatus(string message)
    {
        if (_closed) return;
        _status.Text = message;
        var peer = FrameworkElementAutomationPeer.FromElement(_status)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(_status);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
