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

        public override string ToString() => Stale ? $"{Label} — Needs review" : Label;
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
        (StudioDemoKitOutputs.Video, "Finished video · MP4"),
        (StudioDemoKitOutputs.Subtitles, "Reviewed subtitles"),
        (StudioDemoKitOutputs.Loop, "Step or highlight · GIF"),
        (StudioDemoKitOutputs.Still, "Finished frame · PNG"),
        (StudioDemoKitOutputs.Chapters, "Public chapters · TXT"),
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
                        Title = "Demo Kit couldn't open", Content = KitText(ex.Message), CloseButtonText = "Close",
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
            var dialog = KitDialog("Export Demo Kit", content);
            dialog.CloseButtonText = "Cancel";
            dialog.PrimaryButtonText = "Export files";
            var action = KitAction.Close;
            content.Children.Add(KitText("Choose the files to save. The Studio project and its source recordings stay private."));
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
                    IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = "Needs review",
                    Message = "The project changed. Close and reopen Demo Kit to choose from the current edit.",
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
                var without = new CheckBox { Content = "Save MP4 without captions", IsChecked = draft.OmitVideoCaptions, MinWidth = 0 };
                without.Checked += (_, _) => draft.OmitVideoCaptions = true;
                without.Unchecked += (_, _) => draft.OmitVideoCaptions = false;
                panels[StudioDemoKitOutputs.Video].Children.Add(KitText(StudioFinishedCaptionTrack.ReviewMessage));
                panels[StudioDemoKitOutputs.Video].Children.Add(without);
            }
            if (snapshot.Project.Timeline?.FinishedCaptions is not { Active: true })
                panels[StudioDemoKitOutputs.Subtitles].Children.Add(KitText("Create and review captions for the finished video on the Captions tab."));
            else if (StudioFinishedCaptionTrack.IsStale(snapshot.Project))
                panels[StudioDemoKitOutputs.Subtitles].Children.Add(KitText("Review finished captions on the Captions tab before saving subtitles."));
            var format = new ComboBox { Header = "Subtitle format", ItemsSource = new[] { "SRT", "WebVTT" }, SelectedIndex = (int)draft.Preset.CaptionFormat };
            format.SelectionChanged += (_, _) =>
            {
                if (format.SelectedIndex >= 0) draft.Preset = draft.Preset with { CaptionFormat = (StudioCaptionFormat)format.SelectedIndex };
            };
            panels[StudioDemoKitOutputs.Subtitles].Children.Add(format);

            var loopPanel = panels[StudioDemoKitOutputs.Loop];
            var choices = new List<KitLoopChoice>();
            foreach (var item in snapshot.ProjectHighlights)
                choices.Add(new(null, null, $"Highlight {item.Tag}: {item.Name}", item.NeedsReview, item.Id, item.Range));
            foreach (var segment in snapshot.Project.Plan?.Segments ?? [])
            {
                var title = string.IsNullOrWhiteSpace(segment.Title) ? "Untitled step" : segment.Title;
                if (StudioSegmentExport.CanExport(snapshot.Project, segment.Id)) choices.Add(new(segment.Id, null, title, false));
                foreach (var highlight in segment.Highlights ?? [])
                    choices.Add(new(segment.Id, highlight, $"{title}: {highlight.Name}",
                        StudioStepHighlights.Resolve(snapshot.Project, segment.Id, highlight) is null));
            }
            var loop = new ComboBox { Header = "Step or highlight", ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (draft.LoopChoice is { } chosen)
                loop.SelectedItem = choices.FirstOrDefault(item => item.SegmentId == chosen.SegmentId &&
                    item.Highlight?.Id == chosen.Highlight?.Id && item.ProjectHighlightId == chosen.ProjectHighlightId);
            var review = new Button { Content = "Review loop…" };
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
                    { Stale: true } => "Needs review. Select it on the timeline's Highlights lane and choose Fix.",
                    { IsTooLong: true } => "GIF loops can be up to 30 seconds. Shorten this highlight on the timeline.",
                    _ when choices.Count == 0 => "Mark a highlight on the timeline, or record an included step, before choosing a loop.",
                    { ProjectRange: not null } when draft.Loop is { } ready => $"Ready · {StudioPlanChapters.FormatTime(ready.Range.Duration)} · no audio"
                        + (StudioFinishedCaptionTrack.WouldDrawStale(snapshot.Project) ? " · without captions" : ""),
                    _ when draft.Loop is { } reviewed => $"Reviewed · {StudioPlanChapters.FormatTime(reviewed.Range.Duration)} · no audio",
                    _ => "Choose and preview the current take before saving a loop.",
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
            var stillTime = new Slider { Header = "Finished video position", Maximum = snapshot.Duration, Value = draft.StillTime,
                StepFrequency = 0.001, SmallChange = 0.1, LargeChange = 1 };
            var stillStatus = KitText();
            AutomationProperties.SetLiveSetting(stillStatus, AutomationLiveSetting.Polite);
            var frame = new Image { MaxHeight = 180, Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(frame, "Finished frame preview");
            var preview = new Button { Content = "Preview frame", IsEnabled = !stale };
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
                $"{StudioPlanChapters.FormatTime(draft.StillTime)} · {(draft.Still is null ? "Not previewed" : "Previewed")}");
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
                KitStatus(stillStatus, "Rendering the finished frame…");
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
                catch (Exception ex) { KitStatus(stillStatus, ex.Message); }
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
                chapters.Children.Add(KitText("No public chapter times are available for this project."));
            }
            else
            {
                chapters.Children.Add(KitText("Choose the public titles to include. This does not rename your steps."));
                for (var i = 0; i < draft.Chapters.Length; i++)
                {
                    var index = i;
                    var row = draft.Chapters[index];
                    var include = new CheckBox { Content = $"Include {row.Chapter.TimeText}", MinWidth = 0, IsChecked = row.Included };
                    var title = new TextBox { Header = $"Public title at {row.Chapter.TimeText}", Text = row.Title, MaxLength = 160 };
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
                chapters.Children.Add(KitHeading("Public chapter preview"));
                chapters.Children.Add(chapterPreview);
                ShowChapterPreview();
            }
            void ShowChapterPreview()
            {
                var (text, message) = StudioPlanChapters.Preview(draft.Chapters);
                draft.ChapterText = message is null ? text : null;
                chapterPreview.Text = message ?? text;
                Refresh();
            }

            content.Children.Add(KitHeading("Destination"));
            content.Children.Add(KitText(draft.Folder ?? "Choose a local folder. Existing files will not be replaced."));
            var chooseFolder = new Button { Content = "Choose folder…" };
            chooseFolder.Click += (_, _) => { action = KitAction.ChooseFolder; dialog.Hide(); };
            content.Children.Add(chooseFolder);
            if (destinationError is not null)
                content.Children.Add(KitText(destinationError));

            var remember = new Button { Content = "Save choices as preset" };
            var presetStatus = KitText();
            AutomationProperties.SetLiveSetting(presetStatus, AutomationLiveSetting.Polite);
            remember.Click += (_, _) =>
            {
                _settings.DemoKitPreset = draft.Preset;
                KitStatus(presetStatus, "Preset saved. No project selections or folder saved.");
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
        var limit = new ComboBox { Header = "GIF size limit", ItemsSource = sizes.Select(value => $"{value} MB").ToArray(),
            SelectedIndex = Array.IndexOf(sizes, draft.Preset.LimitMb) };
        var priority = new ComboBox { Header = "Fit priority", ItemsSource = new[] { "Sharp text", "Smooth motion" },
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
            var dialog = KitDialog("Demo Kit results", content);
            dialog.CloseButtonText = "Done";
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
            var retry = new Button { Content = "Retry failed files" };
            content.Children.Add(retry);
            var cancel = new Button { Content = "Cancel remaining" };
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
                        StudioKitItemState.Saved => $"Saved · {item.Result}",
                        StudioKitItemState.Failed => $"Failed · {item.Path}\n{item.Result}",
                        StudioKitItemState.Writing => $"Saving · {item.Path}",
                        _ => $"Waiting · {item.Path}",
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
                    _ => throw new StudioProjectInvalidException("Needs review: return to Demo Kit and preview this selection before exporting."),
                };
            }));
        }
        return new StudioDemoKitBatch(items);

        Task<string> WriteText(string path, string text, CancellationToken token) =>
            ScreenshotExportFile.WriteNewAsync(path, (stage, cancel) => File.WriteAllTextAsync(stage, text, cancel), token, ValidateCommit);

        void ValidateCommit()
        {
            if (!ViewModel.IsCurrentDemoKit(snapshot))
                throw new StudioProjectInvalidException("Needs review: the project changed. Reopen Demo Kit to review the current edit.");
            if (!string.Equals(folder, snapshot.ResolveDestination(folder, ViewModel.SavedProjectFile), StringComparison.OrdinalIgnoreCase))
                throw new IOException("The Demo Kit folder changed. Choose it again before exporting.");
        }
    }
}
