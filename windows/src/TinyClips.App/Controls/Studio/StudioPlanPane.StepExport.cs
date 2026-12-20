using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Preview;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// Export step: preview one step on its own clock in a preview of its own, choose overlapping
/// narration, confirm captions for that step's mix, and write a new movie (section 17.7).
/// Nothing here changes the project.
/// </summary>
public sealed partial class StudioPlanPane
{
    private const string PlayGlyph = "\uE768";
    private const string PauseGlyph = "\uE769";
    private const double StepPreviewWidth = 400;
    private const double StepPreviewMaxHeight = 260;

    private void ShowStepExport(string segmentId)
    {
        if (_prompt is not null || !ViewModel.CanExportSegment(segmentId)) return;
        ViewModel.BeginSegmentExport();
        var narration = new HashSet<string>(StringComparer.Ordinal);
        if (ViewModel.SegmentStep(segmentId, narration) is not { } step) return;
        var options = ViewModel.SegmentExportOptions(step);
        string? previewNarrationId = null;
        string? reviewedMix = null;
        IStudioPreview? preview = null;
        var previewCancel = new CancellationTokenSource();
        var open = true;
        var playRequested = false;
        var endedOnItsOwn = false;

        // The panel's pixel size is the render size, so keep the step's own aspect ratio.
        var size = options.Size;
        var fit = Math.Min(StepPreviewWidth / Math.Max(1, size.Width), StepPreviewMaxHeight / Math.Max(1, size.Height));
        var surface = new StudioPreviewPanel
        {
            Width = Math.Max(1, Math.Round(size.Width * fit)),
            Height = Math.Max(1, Math.Round(size.Height * fit)),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(surface, "Step preview");
        var surfaceFrame = new Grid { Height = StepPreviewMaxHeight, Children = { surface } };
        surface.VerticalAlignment = VerticalAlignment.Center;
        var surfaceHost = new Border
        {
            Child = surfaceFrame,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
        };
        var playIcon = new FontIcon { Glyph = PlayGlyph, FontSize = 14 };
        var play = new Button { Content = playIcon, IsEnabled = false };
        AutomationProperties.SetName(play, "Play step");
        AutomationProperties.SetAutomationId(play, "StudioStepExportPlay");
        var positionText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
        var previewStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(previewStatus, AutomationLiveSetting.Polite);

        var heading = new TextBlock
        {
            Text = $"{(string.IsNullOrWhiteSpace(step.Title) ? "Untitled segment" : step.Title)} · {StudioPlanChapters.FormatTime(step.Duration)}",
            TextWrapping = TextWrapping.Wrap,
        };
        var content = new StackPanel { Width = StepPreviewWidth, Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "Export step", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        content.Children.Add(heading);
        content.Children.Add(surfaceHost);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { play, positionText } });
        content.Children.Add(previewStatus);
        content.Children.Add(new TextBlock
        {
            Text = "Only this step's clips, with their own transitions. Transitions into and out of other steps are left out.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        });

        var narrationBoxes = new List<CheckBox>();
        var narrationRows = new List<(CheckBox Include, Button Listen, StudioAudioClip Clip)>();
        if (step.OverlappingNarration.Count > 0)
        {
            var narrationPanel = new StackPanel { Spacing = 4 };
            narrationPanel.Children.Add(new TextBlock { Text = "Narration", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            narrationPanel.Children.Add(new TextBlock
            {
                Text = "Narration that overlaps this step is left out unless you include it.",
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            });
            foreach (var clip in step.OverlappingNarration)
            {
                var name = string.IsNullOrWhiteSpace(clip.Name) ? "Narration" : clip.Name;
                var include = new CheckBox { Content = clip.Muted ? $"{name} (muted)" : name, Tag = clip.Id, MinWidth = 0 };
                AutomationProperties.SetName(include, clip.Muted ? $"Include {name}, muted" : $"Include {name}");
                var listen = new Button { Content = new FontIcon { Glyph = PlayGlyph, FontSize = 12 } };
                AutomationProperties.SetName(listen, $"Preview {name}");
                ToolTipService.SetToolTip(listen, $"Play this step from where {name} starts, with it included");
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(listen, 1);
                row.Children.Add(include);
                row.Children.Add(listen);
                narrationPanel.Children.Add(row);
                narrationBoxes.Add(include);
                narrationRows.Add((include, listen, clip));
            }
            content.Children.Add(narrationPanel);
        }

        var reviewBox = new CheckBox { Content = "Captions reviewed for this step", MinWidth = 0 };
        AutomationProperties.SetAutomationId(reviewBox, "StudioStepExportCaptionsReviewed");
        var captionPanel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Review captions for this step", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                new TextBlock
                {
                    Text = "The finished captions were reviewed for the full video. Watch this step with its sound, then mark them reviewed to include them, or export without captions.",
                    TextWrapping = TextWrapping.Wrap,
                },
                reviewBox,
            },
        };
        var captionWarning = new InfoBar
        {
            Severity = InfoBarSeverity.Warning,
            IsOpen = true,
            IsClosable = false,
            Content = captionPanel,
        };
        content.Children.Add(captionWarning);

        var resolution = new ComboBox { Header = "Resolution", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in options.Resolutions) resolution.Items.Add(StudioExportPresets.GetOptionText(option));
        resolution.SelectedIndex = Math.Max(0, options.Resolutions.ToList().FindIndex(option => option.Resolution == options.Choice.Resolution));
        var quality = new ComboBox { Header = "Quality", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in options.Qualities) quality.Items.Add(option.Label);
        quality.SelectedIndex = Math.Max(0, options.Qualities.ToList().FindIndex(option => option.Quality == options.Choice.Quality));
        var estimate = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
        content.Children.Add(resolution);
        content.Children.Add(quality);
        content.Children.Add(estimate);

        var export = new Button { Content = "Export…", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(export, "StudioStepExportButton");
        var cancel = new Button { Content = "Cancel" };
        content.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, export },
        });

        var flyout = new Flyout
        {
            Content = new ScrollViewer { Content = content, MaxHeight = 720, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Placement = FlyoutPlacementMode.LeftEdgeAlignedTop,
        };

        void SetStatus(TextBlock block, string text)
        {
            if (block.Text == text) return;
            block.Text = text;
            (FrameworkElementAutomationPeer.FromElement(block) ?? FrameworkElementAutomationPeer.CreatePeerForElement(block))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        void UpdateEstimate()
        {
            estimate.Text = $"{options.EstimateText} · {options.DetailsText}";
        }

        void UpdateCaptions()
        {
            var needsReview = StudioViewModel.StepNeedsCaptionReview(step);
            captionWarning.Visibility = needsReview ? Visibility.Visible : Visibility.Collapsed;
            var withoutCaptions = needsReview && reviewedMix is null;
            export.Content = withoutCaptions ? "Export without captions…" : "Export…";
            AutomationProperties.SetHelpText(export, withoutCaptions ? "Leaves captions out of this step's movie only" : "");
        }

        void UpdatePosition()
        {
            if (preview is not { } shown) return;
            playIcon.Glyph = shown.IsPlaying ? PauseGlyph : PlayGlyph;
            AutomationProperties.SetName(play, shown.IsPlaying ? "Pause step" : "Play step");
            positionText.Text = $"{StudioPlanChapters.FormatTime(Math.Min(shown.Position, step.Duration))} / {StudioPlanChapters.FormatTime(step.Duration)}";
        }

        void OnPreviewChanged(object? sender, EventArgs e) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!open || !ReferenceEquals(sender, preview) || preview is not { } shown) return;
                // The preview reports the start of its last frame, so a stop it made by itself is the end.
                if (playRequested && !shown.IsPlaying)
                {
                    playRequested = false;
                    endedOnItsOwn = true;
                }
                UpdatePosition();
            });

        void OnPreviewFailed(object? sender, StudioPreviewFailedEventArgs e) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (open && ReferenceEquals(sender, preview)) SetStatus(previewStatus, e.Message);
            });

        async Task ClosePreviewAsync()
        {
            if (preview is not { } old) return;
            preview = null;
            old.PositionChanged -= OnPreviewChanged;
            old.IsPlayingChanged -= OnPreviewChanged;
            old.Failed -= OnPreviewFailed;
            old.Pause();
            surface.Detach();
            await old.DisposeAsync();
        }

        async Task ReopenPreviewAsync(double? startAt = null)
        {
            previewCancel.Cancel();
            previewCancel.Dispose();
            previewCancel = new CancellationTokenSource();
            var token = previewCancel.Token;
            play.IsEnabled = false;
            playRequested = false;
            endedOnItsOwn = false;
            await ClosePreviewAsync();
            var shown = new HashSet<string>(narration, StringComparer.Ordinal);
            if (previewNarrationId is { } extra) shown.Add(extra);
            if (ViewModel.SegmentStep(segmentId, shown) is not { } previewStep) return;
            try
            {
                var opened = await ViewModel.OpenStepPreviewAsync(previewStep, token);
                if (opened is null) return;
                if (!open || token.IsCancellationRequested)
                {
                    await opened.DisposeAsync();
                    return;
                }
                preview = opened;
                opened.PositionChanged += OnPreviewChanged;
                opened.IsPlayingChanged += OnPreviewChanged;
                opened.Failed += OnPreviewFailed;
                if (opened is IStudioSurfacePreview drawn) surface.Attach(drawn);
                SetStatus(previewStatus, "");
                play.IsEnabled = true;
                if (startAt is { } time)
                {
                    opened.Seek(time);
                    playRequested = true;
                    opened.Play();
                }
                UpdatePosition();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (open) SetStatus(previewStatus, $"The step can't be previewed: {ex.Message}");
            }
        }

        async Task ExplainAfterReopenAsync()
        {
            await ReopenPreviewAsync();
            if (open) SetStatus(previewStatus, "Play the step with the narration you chose, then mark the captions reviewed.");
        }

        void NarrationChanged()
        {
            narration.Clear();
            foreach (var box in narrationBoxes)
            {
                if (box.IsChecked == true && box.Tag is string id) narration.Add(id);
            }
            if (ViewModel.SegmentStep(segmentId, narration) is not { } updated)
            {
                flyout.Hide();
                return;
            }
            step = updated;
            previewNarrationId = null;
            reviewBox.IsChecked = false;
            reviewedMix = null;
            UpdateCaptions();
            _ = ReopenPreviewAsync();
        }

        foreach (var (include, listen, clip) in narrationRows)
        {
            include.Checked += (_, _) => NarrationChanged();
            include.Unchecked += (_, _) => NarrationChanged();
            listen.Click += (_, _) =>
            {
                previewNarrationId = narration.Contains(clip.Id) ? null : clip.Id;
                _ = ReopenPreviewAsync(Math.Max(0, clip.ProjectStart - step.Origin));
            };
        }
        play.Click += (_, _) =>
        {
            if (preview is not { } shown) return;
            if (shown.IsPlaying)
            {
                playRequested = false;
                shown.Pause();
            }
            else
            {
                if (endedOnItsOwn) shown.Seek(0);
                endedOnItsOwn = false;
                playRequested = true;
                shown.Play();
            }
            UpdatePosition();
        };
        reviewBox.Checked += (_, _) =>
        {
            // The confirmation must describe the mix just played. After a narration-only preview,
            // go back to the chosen mix and ask again once it has been heard.
            if (previewNarrationId is not null)
            {
                previewNarrationId = null;
                reviewBox.IsChecked = false;
                _ = ExplainAfterReopenAsync();
                return;
            }
            reviewedMix = StudioViewModel.StepMix(step);
            UpdateCaptions();
        };
        reviewBox.Unchecked += (_, _) =>
        {
            reviewedMix = null;
            UpdateCaptions();
        };
        resolution.SelectionChanged += (_, _) =>
        {
            if (resolution.SelectedIndex >= 0)
                options.Choice = options.Choice with { Resolution = options.Resolutions[resolution.SelectedIndex].Resolution };
            UpdateEstimate();
        };
        quality.SelectionChanged += (_, _) =>
        {
            if (quality.SelectedIndex >= 0)
                options.Choice = options.Choice with { Quality = options.Qualities[quality.SelectedIndex].Quality };
            UpdateEstimate();
        };
        cancel.Click += (_, _) => flyout.Hide();
        export.Click += (_, _) =>
        {
            var chosen = narration.ToArray();
            var mix = reviewedMix;
            var omit = StudioViewModel.StepNeedsCaptionReview(step) && mix is null;
            var reviewed = step;
            preview?.Pause();
            flyout.Hide();
            Later(async () => await ViewModel.ExportSegmentAsync(reviewed, chosen, options, mix, omit));
        };

        UpdateEstimate();
        UpdateCaptions();
        if (!ShowPrompt(flyout, SegmentMoreButton, cancel, () =>
            {
                open = false;
                previewCancel.Cancel();
                _ = ClosePreviewAsync();
            }))
        {
            previewCancel.Dispose();
            return;
        }

        _ = ReopenPreviewAsync();
    }
}
