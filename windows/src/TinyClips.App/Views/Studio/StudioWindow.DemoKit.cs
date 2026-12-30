using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Views.Studio;

public sealed partial class StudioWindow
{
    private CancellationTokenSource? _kitLifetime;

    private enum KitAction { Close, ChooseFolder, ReviewLoop, Export }

    // A step, one of its highlights, or a highlight of the project, which has its range already:
    // it is a part of the finished video, and needs no step reviewed first.
    private sealed record KitLoopChoice(string? SegmentId, StudioStepHighlight? Highlight, string Label, bool Stale,
        string? ProjectHighlightId = null, StudioHighlightRange? ProjectRange = null)
    {
        public bool IsTooLong => ProjectRange is { } range && range.Duration > StudioProjectHighlights.MaxGifSeconds + 1e-6;

        public override string ToString() => Stale ? AppText.Format("PlanUIReviewName", Label) : Label;
    }

    private sealed class KitDraft(StudioDemoKitPreset preset, double position)
    {
        public StudioDemoKitPreset Preset = preset;
        public string? Folder;
        public KitLoopChoice? LoopChoice;
        public StudioPlanPane.ReviewedLoop? Loop;
        public bool OmitVideoCaptions;
        public byte[]? Still;
        public double StillTime = position;
        public string? ChapterText;
        public (StudioPlanChapter Chapter, string Title, bool Included)[]? Chapters;
        public GifFitLimit FitLimit => new(Preset.LimitMb * 1_000_000L, Preset.FitPriority);
    }

    private static readonly (StudioDemoKitOutputs Output, string Title)[] KitOutputs =
    [
        (StudioDemoKitOutputs.Video, AppText.Get("PlanUIMovie")),
        (StudioDemoKitOutputs.Subtitles, AppText.Get("PlanUISubtitles")),
        (StudioDemoKitOutputs.Loop, AppText.Get("PlanUILoop")),
        (StudioDemoKitOutputs.Still, AppText.Get("PlanUIStill")),
        (StudioDemoKitOutputs.Chapters, AppText.Get("PlanUIMarkers")),
    ];

    private async void OnDemoKitClick(object sender, RoutedEventArgs e)
    {
        if (_kitLifetime is not null || _isPromptOpen) return;
        ViewModel.BeginSegmentExport();
        if (ViewModel.CaptureDemoKit() is not { } snapshot) return;
        using var lifetime = new CancellationTokenSource();
        _kitLifetime = lifetime;
        try
        {
            var draft = new KitDraft(_settings.DemoKitPreset, Math.Clamp(ViewModel.DemoKitPlayhead, 0, snapshot.Duration));
            while (!_isClosed)
            {
                var action = await ConfigureKitAsync(snapshot, draft, lifetime.Token);
                if (action == KitAction.Close || _isClosed) return;
                if (action == KitAction.Export)
                {
                    await ShowKitResultsAsync(snapshot, draft, lifetime.Token);
                    return;
                }
                if (action == KitAction.ChooseFolder && TryBeginPlanPrompt())
                {
                    try
                    {
                        if (await _projects.ChooseSaveFolderAsync(this) is { } folder) draft.Folder = folder;
                    }
                    finally { OnPromptClosed(); }
                }
                if (action == KitAction.ReviewLoop && draft.LoopChoice is { Stale: false, SegmentId: { } segmentId } choice)
                {
                    var review = new TaskCompletionSource<StudioPlanPane.ReviewedLoop?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _planPane.ReviewKitLoop(segmentId, choice.Highlight, ExportButton, result => review.TrySetResult(result));
                    draft.Loop = await review.Task.WaitAsync(lifetime.Token);
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_isClosed && TryBeginPlanPrompt())
            {
                try
                {
                    await new ContentDialog
                    {
                        XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.RequestedTheme,
                        Title = AppText.Get("PlanUIOpenError"), Content = KitText(KitError(ex.Message)), CloseButtonText = AppText.Get("PlanUIClose"),
                    }.ShowAsync();
                }
                finally { OnPromptClosed(); }
            }
        }
        finally
        {
            _kitLifetime = null;
        }
    }

    private ContentDialog KitDialog(string title, StackPanel content) => new()
    {
        XamlRoot = RootGrid.XamlRoot,
        RequestedTheme = RootGrid.RequestedTheme,
        Title = title,
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 550 },
    };

    private static TextBlock KitText(string text = "") => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static string KitError(string message) => message switch
    {
        StudioFinishedCaptionTrack.ReviewMessage => AppText.Get("PlanUIAudioChanged"),
        "Cancelled before saving." => AppText.Get("PlanUICancelled"),
        "The Demo Kit folder no longer exists." => AppText.Get("PlanUIFolderMissing"),
        "Choose a Demo Kit folder outside the working and saved project folders." => AppText.Get("PlanUIOutside"),
        "Create and review captions for the finished video on the Captions tab." => AppText.Get("PlanUIAddCaptions"),
        "There are no reviewed subtitles to save." => AppText.Get("PlanUINoSubtitles"),
        _ => message,
    };

    private static TextBlock KitHeading(string text) => new()
    {
        Text = text, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0),
    };

    private static void KitStatus(TextBlock block, string text)
    {
        if (block.Text == text) return;
        block.Text = text;
        (FrameworkElementAutomationPeer.FromElement(block) ?? FrameworkElementAutomationPeer.CreatePeerForElement(block))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async Task<KitAction> ConfigureKitAsync(StudioKitSnapshot snapshot, KitDraft draft, CancellationToken token)
    {
        if (!TryBeginPlanPrompt()) return KitAction.Close;
        try
        {
            var content = new StackPanel { Spacing = 8, MinWidth = 290 };
            var dialog = KitDialog(AppText.Get("PlanUIExportKit"), content);
            dialog.CloseButtonText = AppText.Get("GeneralCancel");
            dialog.PrimaryButtonText = AppText.Get("PlanUIExportFiles");
            var action = KitAction.Close;
            content.Children.Add(KitText(AppText.Get("PlanUIKitIntro")));
            var stale = !ViewModel.IsCurrentDemoKit(snapshot);
            var validDestination = false;
            string? destinationError = null;
            if (draft.Folder is { } folder)
            {
                try { snapshot.ResolveDestination(folder, ViewModel.SavedProjectFile); validDestination = true; }
                catch (IOException ex) { destinationError = ex.Message; }
                catch (UnauthorizedAccessException ex) { destinationError = ex.Message; }
            }
            var stillBusy = false;
            if (stale)
                content.Children.Add(new InfoBar
                {
                    IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = AppText.Get("PlanUINeedsReview"),
                    Message = AppText.Get("PlanUIChanged"),
                });

            var boxes = KitOutputs.ToDictionary(entry => entry.Output, entry => new CheckBox
            {
                Content = entry.Title, MinWidth = 0, IsChecked = draft.Preset.Outputs.HasFlag(entry.Output),
            });
            var panels = KitOutputs.ToDictionary(entry => entry.Output, _ => new StackPanel { Spacing = 8, Margin = new Thickness(24, 0, 0, 4) });
            foreach (var (output, _) in KitOutputs)
            {
                content.Children.Add(boxes[output]);
                content.Children.Add(panels[output]);
            }

            if (StudioFinishedCaptionTrack.WouldDrawStale(snapshot.Project))
            {
                var without = new CheckBox { Content = AppText.Get("PlanUIMp4NoCaptions"), IsChecked = draft.OmitVideoCaptions, MinWidth = 0 };
                without.Checked += (_, _) => draft.OmitVideoCaptions = true;
                without.Unchecked += (_, _) => draft.OmitVideoCaptions = false;
                panels[StudioDemoKitOutputs.Video].Children.Add(KitText(AppText.Get("PlanUIAudioChanged")));
                panels[StudioDemoKitOutputs.Video].Children.Add(without);
            }
            if (snapshot.Project.Timeline?.FinishedCaptions is not { Active: true })
                panels[StudioDemoKitOutputs.Subtitles].Children.Add(KitText(AppText.Get("PlanUIAddCaptions")));
            else if (StudioFinishedCaptionTrack.IsStale(snapshot.Project))
                panels[StudioDemoKitOutputs.Subtitles].Children.Add(KitText(AppText.Get("PlanUIReviewCaptions")));
            var format = new ComboBox { Header = AppText.Get("PlanUISubtitleFormat"), ItemsSource = new[] { "SRT", "WebVTT" }, SelectedIndex = (int)draft.Preset.CaptionFormat };
            format.SelectionChanged += (_, _) =>
            {
                if (format.SelectedIndex >= 0) draft.Preset = draft.Preset with { CaptionFormat = (StudioCaptionFormat)format.SelectedIndex };
            };
            panels[StudioDemoKitOutputs.Subtitles].Children.Add(format);

            var loopPanel = panels[StudioDemoKitOutputs.Loop];
            var choices = new List<KitLoopChoice>();
            foreach (var item in snapshot.ProjectHighlights)
                choices.Add(new(null, null, AppText.Format("PlanUIHighlightName", item.Tag, item.Name), item.NeedsReview, item.Id, item.Range));
            foreach (var segment in snapshot.Project.Plan?.Segments ?? [])
            {
                var title = string.IsNullOrWhiteSpace(segment.Title) ? AppText.Get("PlanUIUntitledStep") : segment.Title;
                if (StudioSegmentExport.CanExport(snapshot.Project, segment.Id)) choices.Add(new(segment.Id, null, title, false));
                foreach (var highlight in segment.Highlights ?? [])
                    choices.Add(new(segment.Id, highlight, $"{title}: {highlight.Name}",
                        StudioStepHighlights.Resolve(snapshot.Project, segment.Id, highlight) is null));
            }
            var loop = new ComboBox { Header = AppText.Get("PlanUIStepOrHighlight"), ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (draft.LoopChoice is { } chosen)
                loop.SelectedItem = choices.FirstOrDefault(item => item.SegmentId == chosen.SegmentId &&
                    item.Highlight?.Id == chosen.Highlight?.Id && item.ProjectHighlightId == chosen.ProjectHighlightId);
            var review = new Button { Content = AppText.Get("PlanUIReviewLoop") };
            var loopStatus = KitText();
            loopPanel.Children.Add(loop);
            loopPanel.Children.Add(review);
            loopPanel.Children.Add(loopStatus);
            AddFitOptions(loopPanel, draft);
            void ShowLoopStatus()
            {
                // A highlight of the project is the finished video's own: there is no step to review.
                review.Visibility = draft.LoopChoice is { ProjectRange: not null } ? Visibility.Collapsed : Visibility.Visible;
                review.IsEnabled = draft.LoopChoice is { Stale: false, SegmentId: not null } && !stale;
                loopStatus.Text = draft.LoopChoice switch
                {
                    { Stale: true } => AppText.Get("PlanUIFixHighlight"),
                    { IsTooLong: true } => AppText.Get("PlanUIShortenHighlight"),
                    _ when choices.Count == 0 => AppText.Get("PlanUIRecordForLoop"),
                    { ProjectRange: not null } when draft.Loop is { } ready => StudioFinishedCaptionTrack.WouldDrawStale(snapshot.Project)
                        ? AppText.Format("PlanUILoopReadyNoCaptions", StudioPlanChapters.FormatTime(ready.Range.Duration))
                        : AppText.Format("PlanUILoopReady", StudioPlanChapters.FormatTime(ready.Range.Duration)),
                    _ when draft.Loop is { } reviewed => AppText.Format("PlanUILoopReviewed", StudioPlanChapters.FormatTime(reviewed.Range.Duration)),
                    _ => AppText.Get("PlanUIPreviewTake"),
                };
            }
            loop.SelectionChanged += (_, _) =>
            {
                draft.LoopChoice = loop.SelectedItem as KitLoopChoice;
                draft.Loop = draft.LoopChoice is { Stale: false, IsTooLong: false, ProjectRange: { } range } highlight
                    ? new StudioPlanPane.ReviewedLoop(highlight.Label, snapshot.HighlightLoopProject, range)
                    : null;
                ShowLoopStatus();
                Refresh();
            };
            review.Click += (_, _) => { action = KitAction.ReviewLoop; dialog.Hide(); };
            ShowLoopStatus();

            var stillPanel = panels[StudioDemoKitOutputs.Still];
            var stillTime = new Slider { Header = AppText.Get("PlanUIFrameTime"), Maximum = snapshot.Duration, Value = draft.StillTime,
                StepFrequency = 0.001, SmallChange = 0.1, LargeChange = 1 };
            var stillStatus = KitText();
            AutomationProperties.SetLiveSetting(stillStatus, AutomationLiveSetting.Polite);
            var frame = new Image { MaxHeight = 180, Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(frame, AppText.Get("PlanUIStillPreview"));
            var preview = new Button { Content = AppText.Get("PlanUIPreviewFrame"), IsEnabled = !stale };
            using var stillLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            async Task ShowImageAsync(byte[] png)
            {
                using var stream = new MemoryStream(png, writable: false).AsRandomAccessStream();
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                frame.Source = bitmap;
                frame.Visibility = Visibility.Visible;
            }
            void ShowStillStatus() => KitStatus(stillStatus,
                draft.Still is null ? AppText.Format("PlanUINotPreviewed", StudioPlanChapters.FormatTime(draft.StillTime))
                    : AppText.Format("PlanUIPreviewed", StudioPlanChapters.FormatTime(draft.StillTime)));
            stillTime.ValueChanged += (_, _) =>
            {
                draft.StillTime = stillTime.Value;
                draft.Still = null;
                frame.Visibility = Visibility.Collapsed;
                ShowStillStatus();
                Refresh();
            };
            preview.Click += async (_, _) =>
            {
                if (stillBusy) return;
                stillBusy = true;
                stillTime.IsEnabled = preview.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
                KitStatus(stillStatus, AppText.Get("PlanUIRendering"));
                try
                {
                    var png = await snapshot.RenderStillAsync(draft.StillTime, stillLifetime.Token);
                    if (stillLifetime.IsCancellationRequested) return;
                    await ShowImageAsync(png);
                    if (stillLifetime.IsCancellationRequested) return;
                    draft.Still = png;
                    ShowStillStatus();
                }
                catch (OperationCanceledException) when (stillLifetime.IsCancellationRequested) { }
                catch (Exception ex) { KitStatus(stillStatus, KitError(ex.Message)); }
                finally
                {
                    stillBusy = false;
                    stillTime.IsEnabled = true;
                    preview.IsEnabled = !stale;
                    Refresh();
                }
            };
            stillPanel.Children.Add(stillTime);
            stillPanel.Children.Add(preview);
            stillPanel.Children.Add(stillStatus);
            stillPanel.Children.Add(frame);
            ShowStillStatus();
            if (draft.Still is { } png) await ShowImageAsync(png);

            var chapters = panels[StudioDemoKitOutputs.Chapters];
            draft.Chapters ??= snapshot.Chapters()?.Rows.Select(row => (row, row.SuggestedTitle, true)).ToArray() ?? [];
            var chapterPreview = KitText();
            if (draft.Chapters.Length == 0)
            {
                chapters.Children.Add(KitText(AppText.Get("PlanUINoPublicTimes")));
            }
            else
            {
                chapters.Children.Add(KitText(AppText.Get("PlanUIChooseTitles")));
                for (var i = 0; i < draft.Chapters.Length; i++)
                {
                    var index = i;
                    var row = draft.Chapters[index];
                    var include = new CheckBox { Content = AppText.Format("PlanUIIncludeAt", row.Chapter.TimeText), MinWidth = 0, IsChecked = row.Included };
                    var title = new TextBox { Header = AppText.Format("PlanUITitleAt", row.Chapter.TimeText), Text = row.Title, MaxLength = 160 };
                    include.Checked += (_, _) => ChangeChapter();
                    include.Unchecked += (_, _) => ChangeChapter();
                    title.TextChanged += (_, _) => ChangeChapter();
                    chapters.Children.Add(include);
                    chapters.Children.Add(title);
                    void ChangeChapter()
                    {
                        draft.Chapters[index] = (row.Chapter, title.Text, include.IsChecked == true);
                        ShowChapterPreview();
                    }
                }
                chapters.Children.Add(KitHeading(AppText.Get("PlanUIChapterPreview")));
                chapters.Children.Add(chapterPreview);
                ShowChapterPreview();
            }
            void ShowChapterPreview()
            {
                var (text, message) = StudioPlanChapters.Preview(draft.Chapters);
                draft.ChapterText = message is null ? text : null;
                chapterPreview.Text = message is null ? text : StudioPlanPane.ChapterMessage(message, exporting: true);
                Refresh();
            }

            content.Children.Add(KitHeading(AppText.Get("PlanUIDestination")));
            content.Children.Add(KitText(draft.Folder ?? AppText.Get("PlanUIChooseLocal")));
            var chooseFolder = new Button { Content = AppText.Get("PlanUIChooseFolder") };
            chooseFolder.Click += (_, _) => { action = KitAction.ChooseFolder; dialog.Hide(); };
            content.Children.Add(chooseFolder);
            if (destinationError is not null)
                content.Children.Add(KitText(KitError(destinationError)));

            var remember = new Button { Content = AppText.Get("PlanUIRemember") };
            var presetStatus = KitText();
            AutomationProperties.SetLiveSetting(presetStatus, AutomationLiveSetting.Polite);
            remember.Click += (_, _) =>
            {
                _settings.DemoKitPreset = draft.Preset;
                KitStatus(presetStatus, AppText.Get("PlanUIPresetSaved"));
            };
            content.Children.Add(remember);
            content.Children.Add(presetStatus);
            foreach (var box in boxes.Values)
            {
                box.Checked += (_, _) => Refresh();
                box.Unchecked += (_, _) => Refresh();
            }
            Refresh();
            var result = await dialog.ShowAsync();
            await stillLifetime.CancelAsync();
            return result == ContentDialogResult.Primary ? KitAction.Export : action;

            void Refresh()
            {
                var selected = boxes.Where(pair => pair.Value.IsChecked == true).Aggregate((StudioDemoKitOutputs)0, (flags, pair) => flags | pair.Key);
                foreach (var (output, panel) in panels) panel.Visibility = selected.HasFlag(output) ? Visibility.Visible : Visibility.Collapsed;
                draft.Preset = draft.Preset with { Outputs = selected };
                dialog.IsPrimaryButtonEnabled = selected != 0 && validDestination && !stale && !stillBusy
                    && (!selected.HasFlag(StudioDemoKitOutputs.Loop) || draft.Loop is not null)
                    && (!selected.HasFlag(StudioDemoKitOutputs.Still) || draft.Still is not null)
                    && (!selected.HasFlag(StudioDemoKitOutputs.Chapters) || draft.ChapterText is not null);
            }
        }
        finally { OnPromptClosed(); }
    }

    private static void AddFitOptions(StackPanel panel, KitDraft draft)
    {
        int[] sizes = [1, 2, 5, 10];
        var limit = new ComboBox { Header = AppText.Get("PlanUIGifSize"), ItemsSource = sizes.Select(value => AppText.Format("PlanUIMB", value)).ToArray(),
            SelectedIndex = Array.IndexOf(sizes, draft.Preset.LimitMb) };
        var priority = new ComboBox { Header = AppText.Get("PlanUIPriority"), ItemsSource = new[] { AppText.Get("TrimSharpItem.Content"), AppText.Get("TrimSmoothItem.Content") },
            SelectedIndex = (int)draft.Preset.FitPriority };
        limit.SelectionChanged += (_, _) =>
        {
            if (limit.SelectedIndex >= 0) draft.Preset = draft.Preset with { LimitMb = sizes[limit.SelectedIndex] };
        };
        priority.SelectionChanged += (_, _) =>
        {
            if (priority.SelectedIndex >= 0) draft.Preset = draft.Preset with { FitPriority = (GifFitPriority)priority.SelectedIndex };
        };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { limit, priority } });
    }

    private async Task ShowKitResultsAsync(StudioKitSnapshot snapshot, KitDraft draft, CancellationToken token)
    {
        if (!TryBeginPlanPrompt()) return;
        try
        {
            var folder = snapshot.ResolveDestination(draft.Folder!, ViewModel.SavedProjectFile);
            var content = new StackPanel { Spacing = 8, MinWidth = 290 };
            content.Children.Add(KitText(folder));
            var dialog = KitDialog(AppText.Get("PlanUIResults"), content);
            dialog.CloseButtonText = AppText.Get("LibraryDone");
            var batch = BuildKitBatch(snapshot, draft, folder);
            var status = batch.Items.Select(item =>
            {
                var line = KitText();
                AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
                content.Children.Add(KitHeading(item.Title));
                content.Children.Add(line);
                return (Item: item, Line: line);
            }).ToArray();
            var fitPanel = new StackPanel();
            if (draft.Preset.Outputs.HasFlag(StudioDemoKitOutputs.Loop)) AddFitOptions(fitPanel, draft);
            content.Children.Add(fitPanel);
            var retry = new Button { Content = AppText.Get("PlanUIRetryFiles") };
            content.Children.Add(retry);
            var cancel = new Button { Content = AppText.Get("PlanUICancelRemaining") };
            content.Children.Add(cancel);
            CancellationTokenSource? attempt = null;
            async Task RunAsync(bool retryFailed)
            {
                if (batch.IsRunning) return;
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
                attempt = linked;
                ViewModel.PropertyChanged += CancelIfStale;
                try { await batch.RunAsync(retryFailed, Refresh, linked.Token); }
                finally
                {
                    ViewModel.PropertyChanged -= CancelIfStale;
                    attempt = null;
                }

                void CancelIfStale(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (!ViewModel.IsCurrentDemoKit(snapshot)) linked.Cancel();
                }
            }
            cancel.Click += (_, _) => { attempt?.Cancel(); cancel.IsEnabled = false; };
            retry.Click += async (_, _) => await RunAsync(retryFailed: true);
            dialog.Closing += (_, args) => { if (batch.IsRunning) args.Cancel = true; };
            dialog.Opened += async (_, _) => await RunAsync(retryFailed: false);
            Refresh();
            await dialog.ShowAsync();

            void Refresh()
            {
                foreach (var (item, line) in status)
                    KitStatus(line, item.State switch
                    {
                        StudioKitItemState.Saved => AppText.Format("PlanUISaved", item.Result ?? ""),
                        StudioKitItemState.Failed => AppText.Format("PlanUIFailed", item.Path, KitError(item.Result ?? "")),
                        StudioKitItemState.Writing => AppText.Format("PlanUISaving", item.Path),
                        _ => AppText.Format("PlanUIWaiting", item.Path),
                    });
                cancel.Visibility = batch.IsRunning ? Visibility.Visible : Visibility.Collapsed;
                cancel.IsEnabled = attempt?.IsCancellationRequested == false;
                retry.IsEnabled = !batch.IsRunning && batch.HasFailed && ViewModel.IsCurrentDemoKit(snapshot);
                fitPanel.Visibility = !batch.IsRunning && batch.HasFailed && draft.Loop is not null ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally { OnPromptClosed(); }
    }

    private StudioDemoKitBatch BuildKitBatch(StudioKitSnapshot snapshot, KitDraft draft, string folder)
    {
        var name = StudioProjectFolder.FolderName(StudioPlanChapters.PublicTitle(snapshot.Project.Name) ?? "Demo");
        var codec = _settings.VideoCodec;
        var choice = new StudioExportChoice(_settings.StudioExportResolution, _settings.StudioExportQuality);
        var items = new List<StudioKitItem>();
        foreach (var (output, title) in KitOutputs)
        {
            if (!draft.Preset.Outputs.HasFlag(output)) continue;
            var suffix = output switch
            {
                StudioDemoKitOutputs.Video => ".mp4",
                StudioDemoKitOutputs.Subtitles => StudioCaptionFiles.GetExtension(draft.Preset.CaptionFormat),
                StudioDemoKitOutputs.Loop => " - loop.gif",
                StudioDemoKitOutputs.Still => " - still.png",
                _ => " - chapters.txt",
            };
            items.Add(new StudioKitItem(title, Path.Combine(folder, name + suffix), (path, token) =>
            {
                token.ThrowIfCancellationRequested();
                ValidateCommit();
                return output switch
                {
                    StudioDemoKitOutputs.Video => snapshot.WriteVideoAsync(path, codec, choice, draft.OmitVideoCaptions, token, ValidateCommit),
                    StudioDemoKitOutputs.Subtitles => WriteText(path, snapshot.Subtitles(draft.Preset.CaptionFormat), token),
                    StudioDemoKitOutputs.Loop when draft.Loop is { } loop => snapshot.WriteGifAsync(loop.Project, loop.Range, draft.FitLimit, path, token, ValidateCommit),
                    StudioDemoKitOutputs.Still when draft.Still is { } png =>
                        ScreenshotExportFile.WriteNewAsync(path, (stage, cancel) => File.WriteAllBytesAsync(stage, png, cancel), token, ValidateCommit),
                    StudioDemoKitOutputs.Chapters when draft.ChapterText is { } text => WriteText(path, text + "\n", token),
                    _ => throw new StudioProjectInvalidException(AppText.Get("PlanUIReviewSelection")),
                };
            }));
        }
        return new StudioDemoKitBatch(items);

        Task<string> WriteText(string path, string text, CancellationToken token) =>
            ScreenshotExportFile.WriteNewAsync(path, (stage, cancel) => File.WriteAllTextAsync(stage, text, cancel), token, ValidateCommit);

        void ValidateCommit()
        {
            if (!ViewModel.IsCurrentDemoKit(snapshot))
                throw new StudioProjectInvalidException(AppText.Get("PlanUIReviewProject"));
            if (!string.Equals(folder, snapshot.ResolveDestination(folder, ViewModel.SavedProjectFile), StringComparison.OrdinalIgnoreCase))
                throw new IOException(AppText.Get("PlanUIFolderChanged"));
        }
    }
}
