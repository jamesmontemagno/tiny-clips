using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using Windows.System;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// Picks a screenshot style and says, in plain words, what a Studio style made from it keeps, approximates,
/// skips and leaves behind. Continue hands back the draft and a suggested name; nothing is saved here.
/// </summary>
public sealed partial class StudioStyleFromScreenshotPicker : UserControl
{
    private readonly ComboBox _looks = new() { Header = AppText.Get("SavedStyleScreenshot"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _report = new() { Spacing = 8 };
    private readonly Button _continue = new() { Content = AppText.Get("SavedStyleContinue"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    private readonly Action<StudioStyle, string> _chosen;
    private readonly Action _cancelled;

    public StudioStyleFromScreenshotPicker(Action<StudioStyle, string> chosen, Action cancelled)
    {
        _chosen = chosen;
        _cancelled = cancelled;
        var looks = App.Services.GetRequiredService<ScreenshotLookCatalog>().Looks.ToArray();
        AutomationProperties.SetName(_looks, AppText.Get("SavedStyleScreenshot"));
        AutomationProperties.SetAutomationId(_looks, "StudioFromScreenshotPicker");
        _looks.ItemsSource = looks;
        _looks.DisplayMemberPath = nameof(ScreenshotLook.Name);
        _looks.SelectionChanged += (_, _) => ShowReport();

        var cancel = new Button { Content = AppText.Get("GeneralCancel") };
        AutomationProperties.SetAutomationId(cancel, "CancelStudioFromScreenshot");
        cancel.Click += (_, _) => _cancelled();
        AutomationProperties.SetAutomationId(_continue, "ContinueStudioFromScreenshot");
        _continue.Click += (_, _) => Continue();
        var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_continue);

        var root = new StackPanel { Spacing = 12, MinWidth = 280, MaxWidth = 460 };
        root.Children.Add(_looks);
        root.Children.Add(_report);
        root.Children.Add(buttons);
        Content = root;
        KeyDown += OnKeyDown;
        Loaded += (_, _) => _looks.Focus(FocusState.Keyboard);
        _looks.SelectedIndex = looks.Length > 0 ? 0 : -1;
        ShowReport();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            _cancelled();
        }
    }

    private void ShowReport()
    {
        _report.Children.Clear();
        _continue.IsEnabled = _looks.SelectedItem is ScreenshotLook;
        if (_looks.SelectedItem is not ScreenshotLook look)
        {
            _report.Children.Add(new TextBlock { Text = AppText.Get("SavedStyleFromEmpty"), TextWrapping = TextWrapping.Wrap });
            return;
        }

        var report = StudioStyleFromScreenshot.FromScreenshotLook(look.Style).Report;
        AddGroup(AppText.Get("SavedStyleReportExact"), report.Exact);
        AddGroup(AppText.Get("SavedStyleReportApproximate"), report.Approximate);
        AddGroup(AppText.Get("SavedStyleReportSkipped"), report.Skipped);
        AddGroup(AppText.Get("SavedStyleReportExcluded"), report.NotBroughtOver);
    }

    private void AddGroup(string title, IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return;
        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        _report.Children.Add(heading);
        foreach (var key in keys)
        {
            _report.Children.Add(new TextBlock { Text = ReportText(key), TextWrapping = TextWrapping.Wrap });
        }
    }

    private static string ReportText(string key) => key switch
    {
        "background" => AppText.Get("SavedStyleReportBackground"),
        "aspect" => AppText.Get("SavedStyleAspect"),
        "arrow" => AppText.Get("SavedStyleArrowColor"),
        "line" => AppText.Get("SavedStyleLineColor"),
        "pointer" => AppText.Get("SavedStyleReportPointer"),
        "shape" => AppText.Get("SavedStyleReportShape"),
        "callout" => AppText.Get("SavedStyleReportCallout"),
        "text" => AppText.Get("SavedStyleReportText"),
        "padding" => AppText.Get("SavedStyleReportPadding"),
        "corners" => AppText.Get("SavedStyleReportCorners"),
        "shadow" => AppText.Get("SavedStyleReportShadow"),
        "backgroundNone" => AppText.Get("SavedStyleReportNoBackground"),
        "backgroundKeep" => AppText.Get("SavedStyleReportKeep"),
        "backgroundTranslucent" => AppText.Get("SavedStyleReportTransparent"),
        "calloutNoBox" => AppText.Get("SavedStyleReportNoCallout"),
        "textNoBox" => AppText.Get("SavedStyleReportNoBox"),
        "strokeWidths" => AppText.Get("SavedStyleReportWidths"),
        "outlines" => AppText.Get("SavedStyleReportOutlines"),
        "fonts" => AppText.Get("SavedStyleReportFonts"),
        "counters" => AppText.Get("SavedStyleReportCounters"),
        "pointers" => AppText.Get("SavedStyleReportPointers"),
        "pens" => AppText.Get("SavedStyleReportPens"),
        "lens" => AppText.Get("SavedStyleReportLens"),
        "emoji" => AppText.Get("EditorEmoji"),
        "redaction" => AppText.Get("SavedStyleReportRedaction"),
        _ => StudioStyleReportText.Text(key),
    };

    private void Continue()
    {
        if (_looks.SelectedItem is not ScreenshotLook look)
        {
            return;
        }

        _chosen(StudioStyleFromScreenshot.FromScreenshotLook(look.Style).Style, look.Name);
    }
}
