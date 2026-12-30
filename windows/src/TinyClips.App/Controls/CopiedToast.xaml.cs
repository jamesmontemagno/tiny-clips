using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;

namespace TinyClips.App.Controls;

/// <summary>
/// A short "Copied" note at the bottom of a window, for a copy asked for from a menu or a
/// shortcut, where there is no copy button to show it. It never takes a click or focus.
/// </summary>
public sealed partial class CopiedToast : UserControl
{
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(150);
    private static readonly Vector3 Lowered = new(0, 8, 0);
    private int _generation;

    public CopiedToast()
    {
        InitializeComponent();
    }

    public async void Show(string? message = null, bool announce = true)
    {
        message ??= CopyFeedback.CopiedText;
        var mine = ++_generation;
        try
        {
            var animate = new UISettings().AnimationsEnabled;
            Pill.OpacityTransition = animate ? new ScalarTransition { Duration = Fade } : null;
            Pill.TranslationTransition = animate ? new Vector3Transition { Duration = Fade } : null;
            Message.Text = message;
            // Only a showing note is read; when hidden, a screen reader never finds a stray "Copied".
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Content);
            Pill.Opacity = 1;
            Pill.Translation = Vector3.Zero;
            if (announce)
                CopyFeedback.Announce(Message, message);

            await Task.Delay(CopyFeedback.Duration);
            if (mine != _generation)
                return;
            Pill.Opacity = 0;
            Pill.Translation = animate ? Lowered : Vector3.Zero;
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        }
        catch (Exception ex)
        {
            // The window may have closed while the note showed.
            System.Diagnostics.Debug.WriteLine($"Copied note could not update: {ex.Message}");
        }
    }
}
