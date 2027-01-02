using System.Globalization;
#if BROWSER
using Microsoft.Maui.Platform.Web;
#endif

namespace TinyClips.Mobile;

internal sealed class InspectorFields : Grid
{
    private readonly VerticalStackLayout first = new() { Spacing = 8 };
    private readonly VerticalStackLayout second = new() { Spacing = 8, IsVisible = false };
    public VerticalStackLayout Current => second.IsVisible ? second : first;

    public InspectorFields()
    {
        ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)];
        RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)];
        Add(first);
        this.Add(second, 0, 1);
        ArrangeGroups();
        SizeChanged += (_, _) => ArrangeGroups();
    }

    public void Reset()
    {
        first.Clear();
        second.Clear();
        second.IsVisible = false;
        ArrangeGroups();
    }

    public void NextColumn()
    {
        second.IsVisible = true;
        ArrangeGroups();
    }

    private void ArrangeGroups()
    {
        // Keep the same inputs (and focus) when a side inspector moves below the canvas.
        var split = second.IsVisible && Width >= 680;
        ColumnSpacing = split ? 24 : 0;
        RowSpacing = !split && second.IsVisible ? 8 : 0;
        Grid.SetColumnSpan(first, split ? 1 : 2);
        Grid.SetColumnSpan(second, split ? 1 : 2);
        Grid.SetColumn(second, split ? 1 : 0);
        Grid.SetRow(second, split ? 0 : 1);
    }
}

internal sealed partial class Panel : Grid
{
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Label title;
    private readonly Button? apply;
    public InspectorFields Form { get; } = new() { Padding = new Thickness(16, 4, 16, 24) };
    public VerticalStackLayout Fields => Form.Current;
    public Page Owner { get; private set; }
    public Task<bool> Result => completion.Task;
    public void End(bool accepted) => completion.TrySetResult(accepted);
    public void AllowApply(bool enabled) { if (apply is not null) apply.IsEnabled = enabled; }

    public Panel(Page owner, string heading, bool confirm = false, string? dismiss = null)
    {
        Owner = owner;
        RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)];
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Padding = new Thickness(10, 12, 10, 8), ColumnSpacing = 8 };
        header.Add(Icon("Cancel", () => End(false), label: dismiss));
        title = Caption(heading, 20, heading: true);
        header.Add(title, 1, 0);
        if (confirm)
        {
            apply = Icon("Apply", () => End(true), true);
            header.Add(apply, 2, 0);
        }
        Add(header);
        this.Add(new ScrollView { Content = Form }, 0, 2);
    }

    public void Preview(PhotoCanvas canvas)
    {
#if IOS
        canvas.HandlerChanged += (_, _) =>
        {
            if (canvas.Adjusting && canvas.Handler?.PlatformView is UIKit.UIView view)
            {
                // Skia observes touches without claiming a pan. Keep the sheet from stealing vertical drags.
                view.AddGestureRecognizer(new UIKit.UIPanGestureRecognizer
                {
                    CancelsTouchesInView = false,
                    ShouldRecognizeSimultaneously = (pan, other) => pan.View == other.View,
                    ShouldBeRequiredToFailBy = (pan, other) => other is UIKit.UIPanGestureRecognizer && pan.View != other.View,
                });
            }
        };
#endif
        canvas.HeightRequest = 160;
        canvas.Insets = new Thickness(16, 8);
        this.Add(canvas, 0, 1);
        SizeChanged += (_, _) => canvas.HeightRequest = Math.Clamp(.27 * (Height - 72), 48, 200);
    }

    public async Task<bool> Show(bool large = false)
    {
#if ANDROID
        return await BottomSheet(large);
#else
        var page = new ContentPage { Title = title.Text, Content = this, SafeAreaEdges = SafeAreaEdges.All };
        Surface(page);
        var navigation = Owner.Navigation;
#if IOS
        ConfigurePresentation(page, large);
#elif BROWSER
        if (Owner.Window is { Width: >= 560, Height: >= 440 })
        {
            WebPage.SetModalPresentationStyle(page, WebModalPresentationStyle.Dialog);
            WebPage.SetModalWidth(page, 424);
            WebPage.SetModalHeight(page, large ? 600 : 420);
        }
#endif
        Owner = page;
        var app = Application.Current!;
        void Popped(object? sender, ModalPoppedEventArgs e) { if (e.Modal == page) End(false); }
        app.ModalPopped += Popped;
        try
        {
            await navigation.PushModalAsync(page);
            var result = await Result;
            if (navigation.ModalStack.LastOrDefault() == page) await navigation.PopModalAsync();
            return result;
        }
        finally { app.ModalPopped -= Popped; }
#endif
    }

    public static async Task<string?> Menu(Page owner, string heading, string? detail, params string[] keys)
    {
        var panel = new Panel(owner, heading);
        if (detail != null) panel.Note(detail);
        string? choice = null;
        foreach (var key in keys)
            panel.Fields.Add(Item(key, L(key), () => { choice = key; panel.End(true); }));
        return await panel.Show() ? choice : null;
    }

    public static View Item(string glyph, string text, Action tap, bool selected = false)
    {
        var icon = Icon(glyph, tap, label: text);
        icon.InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(icon, false);
        var label = Caption(text, 16);
        label.InputTransparent = true;
        label.Margin = new Thickness(0, 4, 8, 4);
        AutomationProperties.SetIsInAccessibleTree(label, false);
        var target = ActionButton("", tap);
        SemanticProperties.SetDescription(target, selected ? Format("Selected", text) : text);
        target.AutomationId = "Choice_" + glyph;
        if (selected)
        {
            target.CornerRadius = 14;
            target.BorderWidth = 2;
            target.SetAppThemeColor(Button.BorderColorProperty, Blue, Sky);
            label.FontAttributes = FontAttributes.Bold;
        }
        var row = new Grid { ColumnDefinitions = [new(48), new(GridLength.Star)] };
        row.Add(icon);
        row.Add(label, 1, 0);
        row.Add(target);
        SetColumnSpan(target, 2);
        return Round(row, 14, 2);
    }

    public void Heading(string key)
    {
        var label = Caption(L(key), 18, heading: true);
        label.Margin = new Thickness(0, 10, 0, 0);
        Fields.Add(label);
    }

    public void Note(string message) => Fields.Add(Caption(message, 15, muted: true));

    public void Toggle(string key, bool value, Action<bool> change) => Fields.Add(ToggleRow(key, value, change));

    public static View ToggleRow(string key, bool value, Action<bool> change)
    {
        var toggle = new Switch { IsToggled = value, VerticalOptions = LayoutOptions.Center };
#if ANDROID || BROWSER
        toggle.SetAppThemeColor(Switch.OnColorProperty, Blue, Sky);
        toggle.SetAppThemeColor(Switch.OffColorProperty, MutedInk, MutedChalk);
        toggle.SetAppThemeColor(Switch.ThumbColorProperty, Colors.White, Ink);
#endif
        toggle.Toggled += (_, e) => change(e.Value);
        return Field(key, toggle);
    }

    private static Grid Field(string key, View input)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], MinimumHeightRequest = 48 };
        row.Add(Caption(L(key)));
        row.Add(input, 1, 0);
        SemanticProperties.SetDescription(input, L(key));
        input.AutomationId = key;
        return row;
    }

    public void Choice<T>(string key, IReadOnlyList<T> items, T value, Func<T, string> name, Action<T> change) =>
        Fields.Add(ChoiceRow(key, items, value, name, change));

    public static View ChoiceRow<T>(string key, IReadOnlyList<T> items, T value, Func<T, string> name, Action<T> change)
    {
        var picker = new Picker { MinimumHeightRequest = 48, ItemsSource = items.Select(name).ToArray(),
            SelectedIndex = items.ToList().IndexOf(value), HorizontalTextAlignment = TextAlignment.End };
        picker.SetAppThemeColor(Picker.TextColorProperty, Ink, Chalk);
        picker.SelectedIndexChanged += (_, _) => { if (picker.SelectedIndex >= 0) change(items[picker.SelectedIndex]); };
        var row = Field(key, picker);
        row.ColumnDefinitions[1].Width = new GridLength(1.2, GridUnitType.Star);
        return row;
    }

    public void Options<T>(string key, T value, Action<T> change) where T : struct, Enum =>
        Choice(key, Enum.GetValues<T>(), value, Ui.Name, change);

    public void Number(string key, double value, double min, double max, Action<double> change,
        double step = 1, bool slider = true, string suffix = "", bool fineStart = false)
    {
        string Display(double n) => n.ToString("0.##", CultureInfo.CurrentCulture) + suffix;
        // Reserve more travel for thin strokes without changing numeric entry or the pixel readout.
        double Position(double n) => fineStart ? Math.Sqrt(n) : n;
        Slider? bar = null;
        var current = value;
        Button readout = ActionButton(Display(value), () => { });
        readout.Clicked += async (_, _) =>
        {
            var input = await Owner.DisplayPromptAsync(L(key), $"{Display(min)} – {Display(max)}", L("Apply"), L("Cancel"),
                initialValue: current.ToString("0.##", CultureInfo.CurrentCulture), keyboard: min < 0 ? Keyboard.Text : Keyboard.Numeric);
            if (input == null) return;
            if (!double.TryParse(input, NumberStyles.Float, CultureInfo.CurrentCulture, out var result) ||
                !double.IsFinite(result) || result < min || result > max)
            {
                await Owner.DisplayAlertAsync(L(key), Format("Range", Display(min), Display(max)), L("Ok"));
                return;
            }
            // A scaled layer can exceed the range while the slider is already at the requested endpoint.
            if (bar != null && bar.Value != Position(result)) bar.Value = Position(result);
            else if (current != result) Update(result);
        };
        void Update(double n)
        {
            current = Math.Clamp(Math.Round(n / step) * step, min, max);
            readout.Text = Display(current);
            SemanticProperties.SetDescription(readout, L(key) + ", " + readout.Text);
            if (fineStart && bar != null) SetSliderValueText(bar, readout.Text);
            change(current);
        }
        readout.Padding = new Thickness(4, 0);
        readout.MinimumWidthRequest = 54;
        var row = Field(key, readout);
        Fields.Add(row);
        SemanticProperties.SetDescription(readout, L(key) + ", " + readout.Text);
        if (!slider || min >= max) return;
        bar = new Slider { Maximum = Position(max), Minimum = Position(min), Value = Position(value), MinimumHeightRequest = 48 };
        bar.SetAppThemeColor(Slider.MinimumTrackColorProperty, Blue, Sky);
#if ANDROID
        bar.SetAppThemeColor(Slider.ThumbColorProperty, Blue, Sky);
        bar.SetAppThemeColor(Slider.MaximumTrackColorProperty, Blue.WithAlpha(.16f), Sky.WithAlpha(.26f));
#endif
        bar.ValueChanged += (_, e) => Update(fineStart ? e.NewValue * e.NewValue : e.NewValue);
        SemanticProperties.SetDescription(bar, L(key));
        row.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)];
        if (fineStart)
        {
            bar.HandlerChanged += (_, _) => SetSliderValueText(bar, readout.Text);
            row.Add(bar, 0, 1);
            Grid.SetColumnSpan(bar, 2);
            return;
        }
        var track = new ColumnDefinition(new GridLength(1.2, GridUnitType.Star));
        row.ColumnDefinitions.Insert(1, track);
        Grid.SetColumn(readout, 2);
        row.Add(bar, 1, 0);
        row.SizeChanged += (_, _) =>
        {
            var stack = row.Width - readout.Width < 196;
            track.Width = stack ? new(0) : new(1.2, GridUnitType.Star);
            Grid.SetColumn(bar, stack ? 0 : 1);
            Grid.SetColumnSpan(bar, stack ? 3 : 1);
            Grid.SetRow(bar, stack ? 1 : 0);
        };
    }

    private static void SetSliderValueText(Slider bar, string text)
    {
#if IOS
        if (bar.Handler?.PlatformView is UIKit.UISlider slider) slider.AccessibilityValue = text;
#elif ANDROID
        if (bar.Handler?.PlatformView is Android.Views.View slider)
        {
            // Material's virtual thumb reads the view itself, not MAUI's accessibility label on the host node.
            slider.ContentDescription ??= SemanticProperties.GetDescription(bar);
            AndroidX.Core.View.ViewCompat.SetStateDescription(slider, text);
        }
#elif BROWSER
        if (bar.Handler?.PlatformView is WebElement slider) slider.SetAttribute("aria-valuetext", text);
#endif
    }

    public void Swatch(string key, InkColor color, Action<InkColor> change, bool opaque = false, bool inks = false)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(40)], ColumnSpacing = 10 };
        var name = Caption(L(key));
        var value = Caption("", 15, muted: true);
        var chip = new ContentView { HeightRequest = 32, WidthRequest = 32, VerticalOptions = LayoutOptions.Center };
        SwatchGrid? choices = null;
        var target = ActionButton("", () => { });
        target.Clicked += async (_, _) => await Guard(Owner, async () =>
        {
            if (await PickColor(Owner, color, opaque) is { } picked) Choose(picked);
        });
        target.AutomationId = key;
        ToolTipProperties.SetText(target, L("CustomColor"));
        SemanticProperties.SetHint(target, L("CustomColor"));
        AutomationProperties.SetIsInAccessibleTree(name, false);
        AutomationProperties.SetIsInAccessibleTree(value, false);
        row.Add(name);
        row.Add(value, 1, 0);
        row.Add(chip, 2, 0);
        row.Add(target);
        Grid.SetColumnSpan(target, 3);
        Fields.Add(row);
        if (inks) Fields.Add(choices = SwatchGrid.Inks(Choose));
        void Choose(InkColor picked)
        {
            color = picked;
            Sync();
            change(color);
        }
        void Sync()
        {
            value.Text = color.A == 0 ? L("None") : SpotlightStyle.FormatColor(color) + (color.A == 255 ? "" : $"  {color.A / 255d:P0}");
            chip.Content = SwatchGrid.Paint(color);
            SemanticProperties.SetDescription(target, L(key) + ", " + value.Text);
            choices?.SelectInk(color);
        }
        Sync();
    }

#if !IOS
    public static async Task<InkColor?> PickColor(Page page, InkColor initial, bool opaque)
    {
        var panel = new Panel(page, L("CustomColor"), true);
        var color = opaque ? initial with { A = byte.MaxValue } : initial;
        var hex = new Entry { Text = SpotlightStyle.FormatColor(color), Placeholder = "#RRGGBB",
            IsTextPredictionEnabled = false, IsSpellCheckEnabled = false, MinimumHeightRequest = 48 };
        TextField(hex);
        SemanticProperties.SetDescription(hex, L("Color"));
        var picker = new Shiny.Maui.Controls.ColorPicker.ColorPicker { SelectedColor = (color with { A = byte.MaxValue }).MauiColor(),
            ShowOpacity = false, ShowHexInput = false, ShowPreview = false, AutomationId = "Spectrum" };
#if ANDROID
        // A vertical spectrum drag must not scroll the form or dismiss the Material sheet.
        foreach (var surface in picker.GetVisualTreeDescendants().OfType<GraphicsView>())
            surface.StartInteraction += (_, _) =>
                (surface.Handler?.PlatformView as Android.Views.View)?.Parent?.RequestDisallowInterceptTouchEvent(true);
#endif
        panel.Fields.Add(picker);
        var swatch = new BoxView { Color = color.MauiColor() };
        var row = new Grid { ColumnDefinitions = [new(48), new(GridLength.Star)], ColumnSpacing = 12 };
        row.Add(SwatchGrid.OverCheckerboard(swatch));
        row.Add(hex, 1, 0);
        panel.Fields.Add(row);
        var error = Caption(L("InvalidColor"), 15);
        error.IsVisible = false;
        panel.Fields.Add(error);
        if (!opaque) panel.Number("Opacity", Math.Round(color.A * 100d / 255), 0, 100, v =>
        {
            color = color with { A = (byte)Math.Round(v * 255 / 100) };
            swatch.Color = color.MauiColor();
        }, suffix: "%");
        var inks = SwatchGrid.Inks(ink => hex.Text = SpotlightStyle.FormatColor(ink));
        inks.SelectInk(color with { A = byte.MaxValue });
        panel.Fields.Add(inks);
        bool syncing = false;
        picker.ColorChanged += (_, _) =>
        {
            if (!syncing) hex.Text = SpotlightStyle.FormatColor(InkColorOf(picker.SelectedColor));
        };
        hex.TextChanged += (_, e) =>
        {
            var text = e.NewTextValue?.Trim();
            var valid = SpotlightStyle.TryParseColor(text?.Length == 6 ? "#" + text : text, out var rgb);
            panel.AllowApply(valid);
            error.IsVisible = !valid;
            if (!valid) return;
            color = rgb with { A = color.A };
            swatch.Color = color.MauiColor();
            inks.SelectInk(rgb);
            if (InkColorOf(picker.SelectedColor) == rgb) return;
            syncing = true;
            picker.SelectedColor = rgb.MauiColor();
            syncing = false;
        };
        return await panel.Show(true) ? color : null;
    }
#endif
}
