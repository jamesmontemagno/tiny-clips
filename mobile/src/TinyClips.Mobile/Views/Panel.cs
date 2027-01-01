using System.Globalization;

namespace TinyClips.Mobile;

internal sealed partial class Panel : Grid
{
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Label title;
    private readonly Button? apply;
    public VerticalStackLayout Fields { get; } = new() { Spacing = 12, Padding = new Thickness(20, 4, 20, 24) };
    public Page Owner { get; private set; }
    public Task<bool> Result => completion.Task;
    public void End(bool accepted) => completion.TrySetResult(accepted);
    public void AllowApply(bool enabled) { if (apply is not null) apply.IsEnabled = enabled; }

    public Panel(Page owner, string heading, bool confirm = false)
    {
        Owner = owner;
        RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)];
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            Padding = new Thickness(10, 12, 10, 8), ColumnSpacing = 8 };
        header.Add(Icon("Cancel", () => End(false)));
        title = Caption(heading, 20, heading: true);
        header.Add(title, 1, 0);
        if (confirm)
        {
            apply = Icon("Apply", () => End(true), true);
            header.Add(apply, 2, 0);
        }
        Add(header);
        this.Add(new ScrollView { Content = Fields }, 0, 2);
    }

    public void Preview(PhotoCanvas canvas)
    {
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
        Owner = page;
#if IOS
        ConfigurePresentation(page, large);
#endif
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

    public static View Item(string glyph, string text, Action tap)
    {
        var icon = Icon(glyph, tap, label: text);
        icon.InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(icon, false);
        var label = Caption(text, 16);
        label.InputTransparent = true;
        label.Margin = new Thickness(0, 4, 8, 4);
        AutomationProperties.SetIsInAccessibleTree(label, false);
        var target = ActionButton("", tap);
        SemanticProperties.SetDescription(target, text);
        target.AutomationId = "Choice_" + glyph;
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

    public void Toggle(string key, bool value, Action<bool> change)
    {
        var toggle = new Switch { IsToggled = value };
#if ANDROID
        toggle.SetAppThemeColor(Switch.OnColorProperty, Blue, Sky);
        toggle.SetAppThemeColor(Switch.OffColorProperty, MutedInk, MutedChalk);
        toggle.SetAppThemeColor(Switch.ThumbColorProperty, Colors.White, Ink);
#endif
        toggle.Toggled += (_, e) => change(e.Value);
        Field(key, toggle);
    }

    private Grid Field(string key, View input)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], MinimumHeightRequest = 48 };
        row.Add(Caption(L(key)));
        row.Add(input, 1, 0);
        SemanticProperties.SetDescription(input, L(key));
        input.AutomationId = key;
        Fields.Add(row);
        return row;
    }

    public void Choice<T>(string key, IReadOnlyList<T> items, T value, Func<T, string> name, Action<T> change)
    {
        var picker = new Picker { MinimumHeightRequest = 48, ItemsSource = items.Select(name).ToArray(),
            SelectedIndex = items.ToList().IndexOf(value), HorizontalTextAlignment = TextAlignment.End };
        picker.SetAppThemeColor(Picker.TextColorProperty, Ink, Chalk);
        picker.SelectedIndexChanged += (_, _) => { if (picker.SelectedIndex >= 0) change(items[picker.SelectedIndex]); };
        var row = Field(key, picker);
        row.ColumnDefinitions[1].Width = new GridLength(1.2, GridUnitType.Star);
    }

    public void Options<T>(string key, T value, Action<T> change) where T : struct, Enum =>
        Choice(key, Enum.GetValues<T>(), value, Ui.Name, change);

    public void Number(string key, double value, double min, double max, Action<double> change,
        double step = 1, bool slider = true, string suffix = "")
    {
        string Display(double n) => n.ToString("0.##", CultureInfo.CurrentCulture) + suffix;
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
            if (bar != null) bar.Value = result;
            else Update(result);
        };
        void Update(double n)
        {
            current = Math.Clamp(Math.Round(n / step) * step, min, max);
            readout.Text = Display(current);
            SemanticProperties.SetDescription(readout, L(key) + ", " + readout.Text);
            change(current);
        }
        Field(key, readout);
        SemanticProperties.SetDescription(readout, L(key) + ", " + readout.Text);
        if (!slider || min >= max) return;
        bar = new Slider { Maximum = max, Minimum = min, Value = value, Margin = new Thickness(0, -14, 0, 0), MinimumHeightRequest = 48 };
        bar.SetAppThemeColor(Slider.MinimumTrackColorProperty, Blue, Sky);
#if ANDROID
        bar.SetAppThemeColor(Slider.ThumbColorProperty, Blue, Sky);
        bar.SetAppThemeColor(Slider.MaximumTrackColorProperty, Blue.WithAlpha(.16f), Sky.WithAlpha(.26f));
#endif
        bar.ValueChanged += (_, e) => Update(e.NewValue);
        SemanticProperties.SetDescription(bar, L(key));
        Fields.Add(bar);
    }

    public void Swatch(string key, InkColor color, Action<InkColor> change, bool opaque = false)
    {
        var chip = new Button { WidthRequest = 68, HeightRequest = 48, CornerRadius = 24,
            BorderWidth = 1, BorderColor = MutedInk, BackgroundColor = color.MauiColor() };
        chip.Clicked += async (_, _) =>
        {
            if (await PickColor(Owner, color, opaque) is not { } picked) return;
            chip.BackgroundColor = picked.MauiColor();
            color = picked;
            change(picked);
        };
        Field(key, chip);
    }

#if !IOS
    public static async Task<InkColor?> PickColor(Page page, InkColor initial, bool opaque)
    {
        var panel = new Panel(page, L("Color"), true);
        var color = opaque ? initial with { A = byte.MaxValue } : initial;
        var hex = new Entry { Text = SpotlightStyle.FormatColor(color), Placeholder = "#RRGGBB",
            IsTextPredictionEnabled = false, IsSpellCheckEnabled = false, MinimumHeightRequest = 48 };
        TextField(hex);
        SemanticProperties.SetDescription(hex, L("Color"));
#if ANDROID
        var picker = new Shiny.Maui.Controls.ColorPicker.ColorPicker { SelectedColor = (color with { A = byte.MaxValue }).MauiColor(),
            ShowOpacity = false, ShowHexInput = false, ShowPreview = false };
        picker.ColorChanged += (_, _) => hex.Text = SpotlightStyle.FormatColor(InkColorOf(picker.SelectedColor));
        panel.Fields.Add(picker);
#endif
        var swatch = new BoxView { Color = color.MauiColor(), CornerRadius = 12, HeightRequest = 48, VerticalOptions = LayoutOptions.Center };
        var row = new Grid { ColumnDefinitions = [new(48), new(GridLength.Star)], ColumnSpacing = 12 };
        row.Add(swatch);
        row.Add(hex, 1, 0);
        panel.Fields.Add(row);
        hex.TextChanged += (_, e) =>
        {
            var text = e.NewTextValue;
            var valid = SpotlightStyle.TryParseColor(text?.Length == 6 ? "#" + text : text, out var rgb);
            panel.AllowApply(valid);
            if (!valid) return;
            color = rgb with { A = color.A };
            swatch.Color = color.MauiColor();
#if ANDROID
            if (InkColorOf(picker.SelectedColor) != rgb) picker.SelectedColor = rgb.MauiColor();
#endif
        };
        if (!opaque) panel.Number("Opacity", Math.Round(color.A * 100d / 255), 0, 100, v =>
        {
            color = color with { A = (byte)Math.Round(v * 255 / 100) };
            swatch.Color = color.MauiColor();
        }, suffix: "%");
        return await panel.Show(true) ? color : null;
    }
#endif
}
