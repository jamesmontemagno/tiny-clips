using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// Export step: preview one step on its own clock in a preview of its own, choose overlapping
/// narration, confirm captions for that step's mix, and write a new movie (section 17.7).
/// Nothing here changes the project.
/// </summary>
public sealed partial class StudioPlanPane
{
    internal sealed record ReviewedLoop(string Name, StudioProject Project, StudioHighlightRange Range);

    private const string PlayGlyph = "\uE768";
    private const string PauseGlyph = "\uE769";
    private const double StepPreviewWidth = 400;
    private const double StepPreviewMaxHeight = 260;

    internal void ReviewKitLoop(string segmentId, StudioStepHighlight? highlight, FrameworkElement anchor, Action<ReviewedLoop?> finished) =>
        ShowStepExport(segmentId, highlight, anchor: anchor, finished: finished);

    private void ShowStepExport(string segmentId, StudioStepHighlight? highlight = null,
        FrameworkElement? anchor = null, Action<ReviewedLoop?>? finished = null)
    {
        if (_prompt is not null || !ViewModel.CanExportSegment(segmentId))
        {
            finished?.Invoke(null);
            return;
        }
        ViewModel.BeginSegmentExport();
        var narration = new HashSet<string>(StringComparer.Ordinal);
        if (ViewModel.SegmentStep(segmentId, narration) is not { } step)
        {
            finished?.Invoke(null);
            return;
        }
        var isLoop = finished is not null;

        // What is exported: the whole step, or one of its highlights, which Range chooses.
        var isHighlightMovie = highlight is not null && !isLoop;
        var useSelection = isLoop || isHighlightMovie;
        var selection = highlight is null ? new StudioHighlightRange(0, step.Duration) : ViewModel.HighlightRange(segmentId, highlight);
        if (useSelection && selection is null)
        {
            finished?.Invoke(null);
            return;
        }
        ReviewedLoop? reviewedLoop = null;
        StudioHighlightRange? playingRange = null;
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
        AutomationProperties.SetName(surface, AppText.Get("PlanUIStepPreview"));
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
        AutomationProperties.SetName(play, AppText.Get("PlanUIPlayStep"));
        AutomationProperties.SetAutomationId(play, "StudioStepExportPlay");
        var positionText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
        var previewStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(previewStatus, AutomationLiveSetting.Polite);

        var heading = new TextBlock
        {
            Text = $"{(string.IsNullOrWhiteSpace(step.Title) ? AppText.Get("PlanUIUntitled") : step.Title)} · {StudioPlanChapters.FormatTime(step.Duration)}",
            TextWrapping = TextWrapping.Wrap,
        };
        var content = new StackPanel { Width = StepPreviewWidth, Spacing = 12 };
        var title = new TextBlock { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        content.Children.Add(title);
        content.Children.Add(heading);
        content.Children.Add(surfaceHost);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { play, positionText } });
        content.Children.Add(previewStatus);
        var updatingPosition = false;
        var seek = new Slider { Header = AppText.Get("PlanUIStepPosition"), Minimum = 0, Maximum = step.Duration, StepFrequency = 0.001, SmallChange = 0.1, LargeChange = 1 };
        content.Children.Add(seek);

        // Range: the whole step or one of its highlights that still lands on this take. A
        // highlight is marked and adjusted on the timeline's Highlights lane, not here.
        var rangeText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var rangeChoices = new List<StudioStepHighlight?> { null };
        var rangePicker = new ComboBox { Header = AppText.Get("PlanUIRange"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(rangePicker, "StudioStepExportRange");
        if (isLoop)
        {
            content.Children.Add(rangeText);
        }
        else
        {
            rangePicker.Items.Add(AppText.Get("PlanUIEntireStep"));
            foreach (var item in ViewModel.StepHighlights(segmentId))
            {
                if (ViewModel.HighlightRange(segmentId, item) is not { } range) continue;
                rangeChoices.Add(item);
                rangePicker.Items.Add($"{item.Name} · {StudioPlanChapters.FormatTime(range.Duration)}");
            }

            rangePicker.SelectedIndex = Math.Max(0, rangeChoices.FindIndex(item => item?.Id == highlight?.Id));
            if (rangeChoices.Count > 1) content.Children.Add(rangePicker);
        }
        content.Children.Add(new TextBlock
        {
            Text = AppText.Get("PlanUIStepTransitions"),
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        });

        var narrationBoxes = new List<CheckBox>();
        var narrationRows = new List<(CheckBox Include, Button Listen, StudioAudioClip Clip)>();
        if (step.OverlappingNarration.Count > 0)
        {
            var narrationPanel = new StackPanel { Spacing = 4 };
            narrationPanel.Children.Add(new TextBlock { Text = AppText.Get("InspectorAudioClipHeading.Text"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            narrationPanel.Children.Add(new TextBlock
            {
                Text = AppText.Get("PlanUIOverlappingNarration"),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            });
            foreach (var clip in step.OverlappingNarration)
            {
                var name = string.IsNullOrWhiteSpace(clip.Name) ? AppText.Get("InspectorAudioClipHeading.Text") : clip.Name;
                var include = new CheckBox { Content = clip.Muted ? AppText.Format("PlanUIMuted", name) : name, Tag = clip.Id, MinWidth = 0 };
                AutomationProperties.SetName(include, clip.Muted ? AppText.Format("PlanUIIncludeMuted", name) : AppText.Format("PlanUIIncludeName", name));
                var listen = new Button { Content = new FontIcon { Glyph = PlayGlyph, FontSize = 12 } };
                AutomationProperties.SetName(listen, AppText.Format("PlanUIPreviewName", name));
                ToolTipService.SetToolTip(listen, AppText.Format("PlanUIPlayWith", name));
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

        var reviewBox = new CheckBox { Content = AppText.Get("PlanUICaptionsReviewed"), MinWidth = 0 };
        AutomationProperties.SetAutomationId(reviewBox, "StudioStepExportCaptionsReviewed");
        var captionPanel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = AppText.Get("PlanUIReviewStep"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                new TextBlock
                {
                    Text = AppText.Get("PlanUIWatchStep"),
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

        var resolution = new ComboBox { Header = AppText.Get("PlanUIResolution"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in options.Resolutions)
            resolution.Items.Add(StudioExportPresets.GetOptionText(option.Resolution == StudioExportResolution.Source
                ? option with { Label = AppText.Get("PlanUISource") } : option));
        resolution.SelectedIndex = Math.Max(0, options.Resolutions.ToList().FindIndex(option => option.Resolution == options.Choice.Resolution));
        var quality = new ComboBox { Header = AppText.Get("PlanUIQuality"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in options.Qualities)
            quality.Items.Add(option.Quality switch
            {
                StudioExportQuality.Best => AppText.Get("PlanUIBest"),
                StudioExportQuality.Standard => AppText.Get("PlanUIStandard"),
                StudioExportQuality.Small => AppText.Get("PlanUISmallFile"),
                _ => AppText.Get("PlanUIHigh"),
            });
        quality.SelectedIndex = Math.Max(0, options.Qualities.ToList().FindIndex(option => option.Quality == options.Choice.Quality));
        var estimate = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
        if (!isLoop)
        {
            content.Children.Add(resolution);
            content.Children.Add(quality);
            content.Children.Add(estimate);
        }

        var export = new Button { Content = AppText.Get("PlanUIExport"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(export, "StudioStepExportButton");
        var cancel = new Button { Content = isLoop ? AppText.Get("WelcomeBack.Content") : AppText.Get("GeneralCancel") };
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
            var megabytes = options.Qualities.First(option => option.Quality == options.Choice.Quality).EstimatedBytes / (1024d * 1024);
            var sizeText = megabytes switch
            {
                < 1 => AppText.Get("PlanUIUnderMB"),
                < 1024 => AppText.Format("PlanUIAboutMB", Math.Round(megabytes, MidpointRounding.AwayFromZero)),
                _ => AppText.Format("PlanUIAboutGB", megabytes / 1024),
            };
            estimate.Text = $"{sizeText} · {options.DetailsText}";
        }

        void UpdateCaptions()
        {
            var needsReview = StudioViewModel.StepNeedsCaptionReview(step);
            captionWarning.Visibility = needsReview ? Visibility.Visible : Visibility.Collapsed;
            var withoutCaptions = needsReview && reviewedMix is null;
            export.Content = isLoop ? withoutCaptions ? AppText.Get("PlanUIUseNoCaptions") : AppText.Get("PlanUIUseLoop")
                : withoutCaptions ? AppText.Get("PlanUIExportNoCaptions") : AppText.Get("PlanUIExport");
            AutomationProperties.SetHelpText(export, withoutCaptions ? AppText.Get("PlanUIOmitHint") : "");
        }

        // The title, the slider's bounds and the size estimate follow what Range chose.
        void ShowRange()
        {
            title.Text = isLoop ? AppText.Get("PlanUIReviewGif") : isHighlightMovie ? AppText.Get("PlanUIExportHighlight") : AppText.Get("PlanUIExportStep");
            var (low, high) = useSelection ? (selection!.Value.Start, selection.Value.End) : (0d, step.Duration);
            seek.Minimum = 0;
            seek.Maximum = high;
            seek.Minimum = low;
            var rangeName = highlight?.Name ?? AppText.Get("PlanUIEntireStep");
            var duration = StudioPlanChapters.FormatTime(selection!.Value.Duration);
            rangeText.Text = isLoop ? AppText.Format("PlanUIGifRange", rangeName, duration) : $"{rangeName} · {duration}";
            estimate.Visibility = isHighlightMovie ? Visibility.Collapsed : Visibility.Visible;
        }

        void UpdatePosition()
        {
            if (preview is not { } shown) return;
            playIcon.Glyph = shown.IsPlaying ? PauseGlyph : PlayGlyph;
            AutomationProperties.SetName(play, shown.IsPlaying ? AppText.Get("PlanUIPauseStep") : AppText.Get("PlanUIPlayStep"));
            positionText.Text = $"{StudioPlanChapters.FormatTime(Math.Min(shown.Position, step.Duration))} / {StudioPlanChapters.FormatTime(step.Duration)}";
            if (shown.IsPlaying)
            {
                updatingPosition = true;
                seek.Value = Math.Clamp(shown.Position, seek.Minimum, seek.Maximum);
                updatingPosition = false;
            }
        }

        void OnPreviewChanged(object? sender, EventArgs e) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!open || !ReferenceEquals(sender, preview) || preview is not { } shown) return;
                if (shown.IsPlaying && playingRange is { } range && shown.Position >= range.End)
                {
                    shown.Pause();
                    shown.Seek(Math.Max(range.Start, Math.BitDecrement(range.End)));
                    endedOnItsOwn = true;
                }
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
            if (useSelection) export.IsEnabled = false;
            playRequested = false;
            endedOnItsOwn = false;
            playingRange = null;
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
                if (useSelection) export.IsEnabled = !isLoop || selection!.Value.Duration <= 30;
                if (startAt is { } time)
                {
                    if (useSelection)
                    {
                        playingRange = selection;
                        time = Math.Clamp(time, selection!.Value.Start, Math.BitDecrement(selection.Value.End));
                    }
                    opened.Seek(time);
                    playRequested = true;
                    opened.Play();
                }
                else
                {
                    opened.Seek(seek.Value);
                    if (isLoop && selection!.Value.Duration > 30)
                        SetStatus(previewStatus, AppText.Get("PlanUILoopLimit"));
                }
                UpdatePosition();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (open) SetStatus(previewStatus, AppText.Format("PlanUIStepPreviewError", ex.Message));
            }
        }

        async Task ExplainAfterReopenAsync()
        {
            await ReopenPreviewAsync();
            if (open) SetStatus(previewStatus, AppText.Get("PlanUIPlayNarration"));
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
                playingRange = null;
            }
            else
            {
                playingRange = useSelection ? selection : null;
                if (endedOnItsOwn || (playingRange is { } range && seek.Value >= range.End))
                    shown.Seek(playingRange?.Start ?? 0);
                endedOnItsOwn = false;
                playRequested = true;
                shown.Play();
            }
            UpdatePosition();
        };
        seek.ValueChanged += (_, _) =>
        {
            if (updatingPosition || preview is not { } shown) return;
            shown.Pause();
            playRequested = false;
            endedOnItsOwn = false;
            playingRange = null;
            shown.Seek(useSelection ? Math.Min(seek.Value, Math.BitDecrement(seek.Maximum)) : seek.Value);
            positionText.Text = $"{StudioPlanChapters.FormatTime(seek.Value)} / {StudioPlanChapters.FormatTime(step.Duration)}";
        };
        rangePicker.SelectionChanged += (_, _) =>
        {
            if (rangePicker.SelectedIndex < 0) return;
            var chosen = rangeChoices[rangePicker.SelectedIndex];
            if (chosen?.Id == highlight?.Id) return;
            var range = chosen is null ? new StudioHighlightRange(0, step.Duration) : ViewModel.HighlightRange(segmentId, chosen);
            if (range is null)
            {
                SetStatus(previewStatus, AppText.Get("PlanUIHighlightNoFit"));
                return;
            }

            highlight = chosen;
            selection = range;
            isHighlightMovie = highlight is not null;
            useSelection = isHighlightMovie;
            preview?.Pause();
            playRequested = false;
            endedOnItsOwn = false;
            playingRange = null;
            ShowRange();
            seek.Value = range.Value.Start;
            export.IsEnabled = !useSelection || play.IsEnabled;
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
        Func<Task>? exportAfterClose = null;
        export.Click += (_, _) =>
        {
            var chosen = narration.ToArray();
            var mix = reviewedMix;
            var omit = StudioViewModel.StepNeedsCaptionReview(step) && mix is null;
            var reviewed = step;
            if (isLoop)
            {
                if (!ViewModel.IsCurrentStep(reviewed, chosen) ||
                    (highlight is not null && !ViewModel.IsCurrentHighlight(segmentId, highlight, selection)))
                {
                    SetStatus(previewStatus, AppText.Get("PlanUIStepChanged"));
                    export.IsEnabled = false;
                    return;
                }
                var movie = StudioEditorSession.SegmentMovie(reviewed.Project, mix, omit);
                reviewedLoop = new(highlight?.Name ?? reviewed.Title, movie, selection!.Value);
                flyout.Hide();
                return;
            }
            preview?.Pause();
            exportAfterClose = () => ViewModel.ExportSegmentAsync(reviewed, chosen, options, mix, omit,
                isHighlightMovie ? highlight : null, selection);
            flyout.Hide();
        };

        ShowRange();
        UpdateEstimate();
        UpdateCaptions();
        if (!ShowPrompt(flyout, anchor ?? SegmentMoreButton, cancel, () =>
            {
                open = false;
                previewCancel.Cancel();
                previewCancel.Dispose();
                _ = ClosePreviewAsync();
                // Hide starts the animation. Only Closed releases the window's prompt guard.
                if (exportAfterClose is not null) Later(exportAfterClose);
                if (finished is not null) Later(() => finished(reviewedLoop));
            }))
        {
            previewCancel.Dispose();
            finished?.Invoke(null);
            return;
        }

        _ = ReopenPreviewAsync();
    }
}
