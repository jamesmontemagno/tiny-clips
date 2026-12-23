using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Studio;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// What the Export audio flyout holds: the format, the bitrate of M4A and MP3, and what they
/// come to. The choices are kept in <see cref="StudioAudioExportOptionsModel"/>.
/// </summary>
public sealed partial class StudioAudioExportOptionsPanel : UserControl
{
    private readonly StudioAudioExportOptionsModel _options;
    private bool _isFilling;

    public StudioAudioExportOptionsPanel(StudioAudioExportOptionsModel options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        InitializeComponent();

        _isFilling = true;
        FormatChoice.SelectedIndex = Math.Max(0, IndexOf(StudioAudioExportPresets.Formats, options.Format));
        _isFilling = false;
        ShowFormat(announce: false);
    }

    /// <summary>Raised with whether the user asked to go on with these choices.</summary>
    public event EventHandler<bool>? Answered;

    /// <summary>Export answers Enter first, with the last choice. When it cannot, the format can be changed.</summary>
    public void FocusConfirm()
    {
        if (ConfirmButton.IsEnabled)
        {
            ConfirmButton.Focus(FocusState.Programmatic);
        }
        else
        {
            FormatChoice.Focus(FocusState.Programmatic);
        }
    }

    private static int IndexOf<T>(IReadOnlyList<T> items, T item)
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (EqualityComparer<T>.Default.Equals(items[index], item))
            {
                return index;
            }
        }

        return -1;
    }

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || FormatChoice.IsApplyingTemplate || FormatChoice.SelectedIndex < 0) return;
        var format = StudioAudioExportPresets.Formats[FormatChoice.SelectedIndex];
        if (format != _options.Format)
        {
            _options.Format = format;
            ShowFormat(announce: true);
        }
    }

    private void OnQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        var qualities = _options.Qualities;
        if (!_isFilling && QualityChoice.SelectedIndex >= 0 && QualityChoice.SelectedIndex < qualities.Count)
        {
            _options.Quality = qualities[QualityChoice.SelectedIndex].Quality;
            DescribeConfirm();
        }
    }

    private void ShowFormat(bool announce)
    {
        FormatDescription.Text = _options.DescriptionText;
        var qualities = _options.Qualities;
        _isFilling = true;
        QualityChoice.Items.Clear();
        foreach (var option in qualities)
        {
            QualityChoice.Items.Add(CreateQualityItem(option));
        }

        var selected = -1;
        for (var index = 0; index < qualities.Count && selected < 0; index++)
        {
            if (qualities[index].Quality == _options.Quality) selected = index;
        }

        QualityChoice.SelectedIndex = qualities.Count == 0 ? -1 : Math.Max(0, selected);
        _isFilling = false;

        QualitySection.Visibility = _options.HasQuality ? Visibility.Visible : Visibility.Collapsed;
        LosslessNote.Visibility = _options.HasQuality ? Visibility.Collapsed : Visibility.Visible;
        LosslessText.Text = _options.HasQuality ? string.Empty : _options.LosslessText;
        TooLongWarning.Visibility = _options.Fits ? Visibility.Collapsed : Visibility.Visible;
        TooLongText.Text = _options.Fits ? string.Empty : StudioAudioExportPresets.WavTooLongMessage;
        ConfirmButton.IsEnabled = _options.Fits;
        DescribeConfirm();

        if (announce)
        {
            var said = !_options.Fits ? TooLongText : _options.HasQuality ? FormatDescription : LosslessText;
            FrameworkElementAutomationPeer.FromElement(said)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    // A screen reader hears what Export comes to as the button's help text.
    private void DescribeConfirm()
    {
        var label = StudioAudioExportPresets.Label(_options.Format);
        var text = !_options.Fits
            ? StudioAudioExportPresets.WavTooLongMessage
            : _options.HasQuality && StudioAudioExportPresets.Bitrate(_options.Format, _options.Quality) is { } bitrate
                ? $"{label} at {StudioAudioExportPresets.BitrateText(bitrate)}. {_options.EstimateText}."
                : $"{label}. {_options.LosslessText}.";
        AutomationProperties.SetHelpText(ConfirmButton, text);
    }

    private RadioButton CreateQualityItem(StudioAudioExportQualityOption option)
    {
        var estimate = StudioExportPresets.GetEstimateText(option.EstimatedBytes);
        var label = new TextBlock { Text = option.Label, VerticalAlignment = VerticalAlignment.Center };
        var details = new TextBlock
        {
            Text = $"{option.BitrateText} · {estimate}",
            Style = (Style)Resources["QualityDetailsTextStyle"],
        };
        Grid.SetColumn(details, 1);
        var content = new Grid { ColumnSpacing = 12 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(label);
        content.Children.Add(details);

        var item = new RadioButton
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(item, "StudioAudioExportQuality" + option.Label);
        AutomationProperties.SetName(item, $"{option.Label}, {option.BitrateText}, {char.ToLowerInvariant(estimate[0])}{estimate[1..]}");
        return item;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Answered?.Invoke(this, true);

    private void OnCancelClick(object sender, RoutedEventArgs e) => Answered?.Invoke(this, false);
}
