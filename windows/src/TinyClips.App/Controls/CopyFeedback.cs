using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace TinyClips.App.Controls;

/// <summary>
/// Shows that a copy worked where it was asked for: the copy button shows a check mark, and its
/// words read "Copied", for a moment. A copy asked for from a menu or a shortcut has no button
/// to change, so it shows a <see cref="CopiedToast"/> instead.
/// </summary>
public static class CopyFeedback
{
    public static string CopiedText => AppText.Get("LibraryCopied");
    public const string CheckGlyph = "\uE73E";
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(1.5);

    // A command-bound button only says which copy it asked for; the copy reports later.
    private static readonly TimeSpan SourceLifetime = TimeSpan.FromSeconds(10);
    private static readonly ConditionalWeakTable<ButtonBase, Flip> s_flips = new();
    private static WeakReference<ButtonBase>? s_source;
    private static long s_sourceAt;

    /// <summary>
    /// Marks a button whose copy is reported later through <see cref="Confirm"/>, such as one
    /// bound to a view model's command.
    /// </summary>
    public static readonly DependencyProperty IsSourceProperty = DependencyProperty.RegisterAttached(
        "IsSource", typeof(bool), typeof(CopyFeedback), new PropertyMetadata(false, OnIsSourceChanged));

    public static bool GetIsSource(DependencyObject element) => (bool)element.GetValue(IsSourceProperty);

    public static void SetIsSource(DependencyObject element, bool value) => element.SetValue(IsSourceProperty, value);

    /// <summary>
    /// Confirms a copy made in <paramref name="scope"/>'s window: on the marked button that asked
    /// for it, or in <paramref name="toast"/> when it came from a menu or a shortcut.
    /// </summary>
    public static void Confirm(UIElement scope, CopiedToast toast, string? message = null)
    {
        if (TakeSource(scope) is { } button)
            Show(button);
        else
            toast.Show(message);
    }

    /// <summary>Forgets the button that asked for a copy that did not happen.</summary>
    public static void ForgetSource() => s_source = null;

    /// <summary>Shows the check mark and "Copied" on <paramref name="button"/>, without changing its width.</summary>
    public static void Show(ButtonBase button, bool announce = true)
    {
        s_flips.GetValue(button, static target => new Flip(target)).Start();
        if (announce)
            Announce(button, CopiedText);
    }

    /// <summary>Tells a screen reader, without moving focus.</summary>
    public static void Announce(UIElement element, string message)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(element)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.MostRecent,
            message,
            "TinyClipsCopied");
    }

    private static void OnIsSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not ButtonBase button)
            return;
        button.Click -= OnSourceClick;
        if (args.NewValue is true)
            button.Click += OnSourceClick;
    }

    private static void OnSourceClick(object sender, RoutedEventArgs e)
    {
        s_source = new WeakReference<ButtonBase>((ButtonBase)sender);
        s_sourceAt = Environment.TickCount64;
    }

    private static ButtonBase? TakeSource(UIElement scope)
    {
        var source = s_source;
        s_source = null;
        if (source is null || !source.TryGetTarget(out var button)
            || Environment.TickCount64 - s_sourceAt > SourceLifetime.TotalMilliseconds
            || !button.IsLoaded || !ReferenceEquals(button.XamlRoot, scope.XamlRoot))
        {
            return null;
        }
        return button;
    }

    private sealed class Flip(ButtonBase button)
    {
        private int _generation;
        private List<Action>? _restore;

        public async void Start()
        {
            var mine = ++_generation;
            try
            {
                _restore ??= Apply(button);
                await Task.Delay(Duration);
                if (mine != _generation || _restore is not { } restore)
                    return;
                _restore = null;
                for (var index = restore.Count - 1; index >= 0; index--)
                    restore[index]();
            }
            catch (Exception ex)
            {
                // The window may have closed during the moment the check mark shows.
                System.Diagnostics.Debug.WriteLine($"Copy feedback could not update its button: {ex.Message}");
            }
        }
    }

    private static List<Action> Apply(ButtonBase button)
    {
        var restore = new List<Action>();
        var minWidth = button.MinWidth;
        if (button.ActualWidth > minWidth)
        {
            button.MinWidth = button.ActualWidth;
            restore.Add(() => button.MinWidth = minWidth);
        }

        switch (button)
        {
            case AppBarButton appBar:
            {
                var icon = appBar.Icon;
                var label = appBar.Label;
                KeepName(button, label, restore);
                appBar.Icon = new FontIcon { Glyph = CheckGlyph };
                appBar.Label = CopiedText;
                restore.Add(() =>
                {
                    appBar.Icon = icon;
                    appBar.Label = label;
                });
                break;
            }
            case { Content: string words }:
            {
                KeepName(button, words, restore);
                var check = new FontIcon { Glyph = CheckGlyph, FontSize = 12 };
                AutomationProperties.SetAccessibilityView(check, AccessibilityView.Raw);
                button.Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { check, new TextBlock { Text = CopiedText, VerticalAlignment = VerticalAlignment.Center } },
                };
                restore.Add(() => button.Content = words);
                break;
            }
            case { Content: DependencyObject content }:
            {
                IconElement? icon = null;
                TextBlock? text = null;
                Find(content, ref icon, ref text);
                if (icon is FontIcon font)
                {
                    var glyph = font.Glyph;
                    font.Glyph = CheckGlyph;
                    restore.Add(() => font.Glyph = glyph);
                }
                else if (icon is SymbolIcon symbol)
                {
                    var before = symbol.Symbol;
                    symbol.Symbol = Symbol.Accept;
                    restore.Add(() => symbol.Symbol = before);
                }
                if (text is not null)
                {
                    var words = text.Text;
                    KeepName(button, words, restore);
                    text.Text = CopiedText;
                    restore.Add(() => text.Text = words);
                }
                break;
            }
        }
        return restore;
    }

    // A button without a set name is named by its words. Keep that name while they say "Copied".
    private static void KeepName(ButtonBase button, string? words, List<Action> restore)
    {
        if (string.IsNullOrEmpty(words) || !string.IsNullOrEmpty(AutomationProperties.GetName(button)))
            return;
        AutomationProperties.SetName(button, words);
        restore.Add(() => button.ClearValue(AutomationProperties.NameProperty));
    }

    private static void Find(DependencyObject element, ref IconElement? icon, ref TextBlock? text)
    {
        switch (element)
        {
            case FontIcon or SymbolIcon:
                icon ??= (IconElement)element;
                break;
            case TextBlock block:
                text ??= block;
                break;
            case Panel panel:
                foreach (var child in panel.Children)
                    Find(child, ref icon, ref text);
                break;
            case Border { Child: { } child }:
                Find(child, ref icon, ref text);
                break;
            case ContentControl { Content: DependencyObject inner }:
                Find(inner, ref icon, ref text);
                break;
        }
    }
}
