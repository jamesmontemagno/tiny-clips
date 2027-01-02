global using Microsoft.Maui;
global using Microsoft.Maui.Controls;
global using Microsoft.Maui.Graphics;
global using TinyClips.Photo;
global using TinyClips.Core.Editing;
global using TinyClips.Core.Capture;
global using static TinyClips.Mobile.Ui;
using System.Globalization;
using System.Resources;
using Microsoft.Maui.Controls.Shapes;

namespace TinyClips.Mobile;

internal static partial class Ui
{
    private static readonly ResourceManager Strings = new("TinyClips.Mobile.Resources.Strings.Editor", typeof(Ui).Assembly);
    public static string L(string key) => Strings.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException(key);
    public static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, L(key), args);
    public static string Name<T>(T value) where T : Enum => L($"{typeof(T).Name}_{value}");
    public static string Name(AnnotationSnapshot mark) => mark.Tool == EditTool.Shape ? Name(mark.Shape) : Name(mark.Tool);

    public static readonly Color Blue = Color.FromArgb("#075CC7");
    public static readonly Color Sky = Color.FromArgb("#9DCBFF");
    public static readonly Color Ink = Color.FromArgb("#121C2B");
    public static readonly Color Chalk = Color.FromArgb("#EFF3FA");
    public static readonly Color Paper = Color.FromArgb("#F4F6FA");
    public static readonly Color Night = Color.FromArgb("#13161C");
    public static readonly Color Charcoal = Color.FromArgb("#242932");
    public static readonly Color MutedInk = Color.FromArgb("#526175");
    public static readonly Color MutedChalk = Color.FromArgb("#BAC6D5");
    public static Color MauiColor(this InkColor c) => Color.FromRgba(c.R, c.G, c.B, c.A);
    public static InkColor InkColorOf(Color c) => new((byte)Math.Round(c.Alpha * 255), (byte)Math.Round(c.Red * 255),
        (byte)Math.Round(c.Green * 255), (byte)Math.Round(c.Blue * 255));

    public static Label Caption(string text, double size = 16, bool heading = false, bool muted = false)
    {
        var label = new Label { Text = text, FontSize = size, FontAttributes = heading ? FontAttributes.Bold : FontAttributes.None,
            VerticalOptions = LayoutOptions.Center };
        label.SetAppThemeColor(Label.TextColorProperty, muted ? MutedInk : Ink, muted ? MutedChalk : Chalk);
        if (heading) SemanticProperties.SetHeadingLevel(label, SemanticHeadingLevel.Level2);
        return label;
    }

    public static void Surface(VisualElement element, bool raised = false) =>
        element.SetAppThemeColor(VisualElement.BackgroundColorProperty, raised ? Colors.White : Paper, raised ? Charcoal : Night);

    public static void TextField(InputView input)
    {
        input.SetAppThemeColor(InputView.TextColorProperty, Ink, Chalk);
        input.SetAppThemeColor(InputView.PlaceholderColorProperty, MutedInk, MutedChalk);
    }

    public static ActivityIndicator Progress()
    {
        var indicator = new ActivityIndicator { IsRunning = true, WidthRequest = 36, HeightRequest = 36,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        indicator.SetAppThemeColor(ActivityIndicator.ColorProperty, Blue, Sky);
        return indicator;
    }

    public static Border Round(View child, int radius = 16, int padding = 0)
    {
        var panel = new Border { Content = child, StrokeThickness = 0, Padding = padding,
            StrokeShape = new RoundRectangle { CornerRadius = radius } };
        Surface(panel, true);
        return panel;
    }

    public static Button ActionButton(string text, Action tap, bool prominent = false, bool destructive = false)
    {
        var button = new Button { Text = text, MinimumWidthRequest = 48, MinimumHeightRequest = 48, Padding = new Thickness(16, 8), CornerRadius = 24,
            FontSize = 16, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap };
        button.Clicked += (_, _) => tap();
        button.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(button.IsEnabled)) button.Opacity = button.IsEnabled ? 1 : .48; };
        if (prominent)
        {
            button.SetAppThemeColor(Button.BackgroundColorProperty, Blue, Sky);
            button.SetAppThemeColor(Button.TextColorProperty, Colors.White, Ink);
        }
        else
        {
            button.BackgroundColor = Colors.Transparent;
            button.SetAppThemeColor(Button.TextColorProperty, destructive ? Color.FromArgb("#B52A29") : Blue,
                destructive ? Color.FromArgb("#FFABA2") : Sky);
        }
        return button;
    }

    public static Button DockAction(string text, Action tap)
    {
        var button = ActionButton(text, tap);
#if IOS
        UseGlassLabel(button);
#endif
        return button;
    }

    public static SymbolButton Icon(string name, Action tap, bool prominent = false, string? label = null) =>
        new(name, label ?? L(name), tap, prominent);

    public static View Floating(View content, bool vertical = false)
    {
        content.Margin = vertical ? new Thickness(5, 7) : new Thickness(5, 4);
#if IOS
        return new GlassGroup { Content = content, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
#else
        var container = new Grid { HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        var surface = Round(new BoxView { Color = Colors.Transparent }, 30);
        surface.InputTransparent = true;
        surface.Shadow = new Shadow { Brush = Brush.Black, Opacity = .15f, Radius = 10, Offset = new(0, 3) };
        container.Add(surface);
        container.Add(content);
        return container;
#endif
    }

    public static View Group(params View[] views)
    {
        var row = new HorizontalStackLayout();
        foreach (var view in views) row.Add(view);
        return Floating(row);
    }

    public static async Task Guard(Page page, Func<Task> action, string error = "ActionFailed")
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsUserError(ex)) { await Report(page, ex, error); }
    }

    public static bool IsUserError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or NotSupportedException or PhotoLimitException or TextFitException or System.Text.Json.JsonException
#if IOS
        or Foundation.NSErrorException
#elif ANDROID
        or Java.IO.IOException or Java.Lang.SecurityException or Java.Lang.IllegalArgumentException
        or Android.Content.ActivityNotFoundException or Android.OS.BadParcelableException
#elif BROWSER
        or System.Runtime.InteropServices.JavaScript.JSException
#endif
        or System.Text.RegularExpressions.RegexMatchTimeoutException;

    public static Task Report(Page page, Exception error, string fallback)
    {
        // OS errors may contain file names, clipboard URIs or recognized text.
        System.Diagnostics.Trace.TraceWarning("Tiny Clips: {0} ({1})", fallback, error.GetType().Name);
        return page.DisplayAlertAsync("Tiny Clips", L(error switch
        {
            PhotoLimitException => "TooLarge", TextFitException => "TextTooLarge",
#if ANDROID
            Java.Lang.SecurityException => "Denied", Android.Content.ActivityNotFoundException => "Unavailable",
#endif
            UnauthorizedAccessException => "Denied", NotSupportedException => "Unavailable", _ => fallback,
        }), L("Ok"));
    }
}

internal sealed class SymbolButton : Button
{
    private readonly bool prominent;
    private readonly string name;
    private readonly string description;

    public SymbolButton(string name, string description, Action tap, bool prominent)
    {
        this.name = name;
        this.description = description;
        this.prominent = prominent;
        WidthRequest = HeightRequest = 48;
        VerticalOptions = LayoutOptions.Center;
        Padding = 0;
        CornerRadius = 24;
        FontAutoScalingEnabled = false;
        Clicked += (_, _) => tap();
        Select(false);
        AutomationId = name;
#if IOS
        FontSize = 19;
        HandlerChanged += (_, _) => Ui.SetSymbol(this, Symbols.Get(name).Apple, prominent);
#else
        FontFamily = "Symbols";
        FontSize = 24;
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsEnabled)) Opacity = IsEnabled ? 1 : .36; };
        Text = Symbols.Get(name).Material;
#endif
    }

    public void Describe(string text)
    {
        SemanticProperties.SetDescription(this, text);
        ToolTipProperties.SetText(this, text);
    }

    public void Select(bool selected)
    {
        Describe(selected ? Format("Selected", description) : description);
        if (prominent || selected)
        {
            this.SetAppThemeColor(BackgroundColorProperty, Blue, Sky);
            this.SetAppThemeColor(TextColorProperty, Colors.White, Ink);
        }
        else
        {
            this.SetAppThemeColor(BackgroundColorProperty, Colors.Transparent, Colors.Transparent);
#if IOS
            RemoveBinding(TextColorProperty);
            TextColor = null;
#else
            this.SetAppThemeColor(TextColorProperty, Ink, Chalk);
#endif
        }
#if IOS
        Ui.SetSymbol(this, Symbols.Get(name).Apple, prominent);
#endif
    }
}
