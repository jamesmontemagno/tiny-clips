using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Studio;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// What the Export button's flyout holds: the resolution and the quality of the video, and what
/// they come to. The choices are kept in <see cref="StudioExportOptionsModel"/>.
/// </summary>
public sealed partial class StudioExportOptionsPanel : UserControl
{
    private readonly StudioExportOptionsModel _options;
    private readonly bool _omitCaptions;
    private bool _isFilling;

    public StudioExportOptionsPanel(StudioExportOptionsModel options)
        : this(options, finishedCaptionsStale: false, omitCaptions: false)
    {
    }

    public StudioExportOptionsPanel(StudioExportOptionsModel options, bool finishedCaptionsStale, bool omitCaptions)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _omitCaptions = omitCaptions;
        InitializeComponent();

        if (finishedCaptionsStale)
        {
            CaptionWarning.Visibility = Visibility.Visible;
            if (omitCaptions)
            {
                var label = AppText.Get("StudioSpeechWithoutCaptions");
                ConfirmButton.Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetName(ConfirmButton, label);
                AutomationProperties.SetAutomationId(ConfirmButton, "StudioExportWithoutCaptionsButton");
                AutomationProperties.SetHelpText(CancelButton, WarningText);
            }
            else
            {
                CaptionWarningDetails.Text = AppText.Get("StudioSpeechClipWarning");
            }
        }

        _isFilling = true;
        foreach (var option in options.Resolutions)
        {
            ResolutionChoice.Items.Add(StudioExportPresets.GetOptionText(option.Resolution == StudioExportResolution.Source
                ? option with { Label = AppText.Get("StudioSpeechSource") }
                : option));
        }

        ResolutionChoice.SelectedIndex = IndexOfResolution(options.Choice.Resolution);
        foreach (var option in options.Qualities)
        {
            QualityChoice.Items.Add(StudioExportText.Quality(option.Quality));
        }

        QualityChoice.SelectedIndex = IndexOfQuality(options.Choice.Quality);
        _isFilling = false;
        ShowWhatItComesTo();
    }

    /// <summary>Raised with whether the user asked to go on with these choices.</summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Export is the first thing to answer to the keyboard, so Ctrl+E and Enter export as last
    /// time. A screen reader says what that comes to, as the button's help text.
    /// </summary>
    public void FocusConfirm() => (_omitCaptions ? CancelButton : ConfirmButton).Focus(FocusState.Programmatic);

    private int IndexOfResolution(StudioExportResolution resolution)
    {
        for (var index = 0; index < _options.Resolutions.Count; index++)
        {
            if (_options.Resolutions[index].Resolution == resolution)
            {
                return index;
            }
        }

        return 0;
    }

    private int IndexOfQuality(StudioExportQuality quality)
    {
        var qualities = _options.Qualities;
        for (var index = 0; index < qualities.Count; index++)
        {
            if (qualities[index].Quality == quality)
            {
                return index;
            }
        }

        return 0;
    }

    private void OnResolutionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isFilling && ResolutionChoice.SelectedIndex >= 0)
        {
            _options.Choice = _options.Choice with { Resolution = _options.Resolutions[ResolutionChoice.SelectedIndex].Resolution };
            ShowWhatItComesTo();
        }
    }

    private void OnQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isFilling && QualityChoice.SelectedIndex >= 0)
        {
            _options.Choice = _options.Choice with { Quality = _options.Qualities[QualityChoice.SelectedIndex].Quality };
            ShowWhatItComesTo();
        }
    }

    private string WarningText => AppText.Format("StudioSpeechWarning", CaptionWarningHeading.Text, CaptionWarningDetails.Text);

    private void ShowWhatItComesTo()
    {
        var quality = _options.Qualities.First(option => option.Quality == _options.Choice.Quality);
        EstimateText.Text = StudioExportText.Estimate(quality.EstimatedBytes);
        DetailsText.Text = _options.DetailsText;
        var details = AppText.Format("StudioSpeechExportDetails", EstimateText.Text, DetailsText.Text);
        AutomationProperties.SetHelpText(ConfirmButton, CaptionWarning.Visibility == Visibility.Visible
            ? $"{details} {WarningText}" : details);
        FrameworkElementAutomationPeer.FromElement(EstimateText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Answered?.Invoke(this, true);

    private void OnCancelClick(object sender, RoutedEventArgs e) => Answered?.Invoke(this, false);
}

internal static class StudioExportText
{
    public static string Quality(StudioExportQuality quality) => quality switch
    {
        StudioExportQuality.Best => AppText.Get("StudioSpeechBest"),
        StudioExportQuality.Standard => AppText.Get("StudioSpeechStandard"),
        StudioExportQuality.Small => AppText.Get("StudioSpeechSmall"),
        _ => AppText.Get("StudioSpeechHigh"),
    };

    // Match StudioExportPresets.GetEstimateText without changing its invariant Core output.
    public static string Estimate(long bytes)
    {
        var megabytes = bytes / (1024d * 1024);
        return megabytes switch
        {
            < 1 => AppText.Get("StudioSpeechUnderMb"),
            < 1024 => AppText.Format("StudioSpeechAboutMb", Math.Round(megabytes, MidpointRounding.AwayFromZero)),
            _ => AppText.Format("StudioSpeechAboutGb", megabytes / 1024),
        };
    }
}
