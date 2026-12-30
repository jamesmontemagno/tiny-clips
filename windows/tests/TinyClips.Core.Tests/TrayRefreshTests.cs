using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using TinyClips.App;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Tests;

public sealed class TrayRefreshTests
{
    [Fact]
    public void TrayRegistersForExistingNotificationClicksBeforeReadingLaunchArguments()
    {
        using var stream = typeof(TrayRefreshTests).Assembly.GetManifestResourceStream("Tray.App.cs")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var launch = source.IndexOf("protected override void OnLaunched(", StringComparison.Ordinal);
        var register = source.IndexOf("RunStartupStep(nameof(EnsureNotificationsRegistered)", launch, StringComparison.Ordinal);
        var activate = source.IndexOf("RunStartupStep(nameof(HandleLaunchActivation)", launch, StringComparison.Ordinal);
        Assert.True(register > launch && activate > register);

        var subscribe = source.IndexOf("NotificationInvoked += OnNotificationInvoked", StringComparison.Ordinal);
        Assert.True(subscribe >= 0 && source.IndexOf("AppNotificationManager.Default.Register();", StringComparison.Ordinal) > subscribe);
        Assert.Contains("OnNotificationInvoked(AppNotificationManager.Default, notification);", source);
    }

    [Fact]
    public void RateAction_IsAccessibleAndOnlyIncludedInTheStoreTray()
    {
        using var stream = typeof(TrayRefreshTests).Assembly.GetManifestResourceStream("Tray.App.cs")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var footer = source.IndexOf("var footerActions = new StackPanel", StringComparison.Ordinal);
        var direct = source.IndexOf("#if !TINYCLIPS_STORE_BUILD", footer, StringComparison.Ordinal);
        var store = source.IndexOf("#else", direct, StringComparison.Ordinal);
        var end = source.IndexOf("#endif", store, StringComparison.Ordinal);

        Assert.True(footer >= 0 && direct > footer && store > direct && end > store);
        Assert.DoesNotContain("TrayRateAppButton", source[direct..store]);
        Assert.Contains("AppText.Get(\"MenuRate\")", source[store..end]);
        Assert.Equal("Rate Tiny Clips", AppText.Get("MenuRate"));
        Assert.Contains("\"TrayRateAppButton\"", source[store..end]);
        Assert.Contains("new RelayCommand(OpenStoreReviewPromptFromTray)", source[store..end]);
        Assert.Contains("if (!Services.GetRequiredService<StoreReviewPromptState>().HasSubmittedReview)", source[store..end]);

        var factory = source.IndexOf("private Button CreateFooterButton(", StringComparison.Ordinal);
        var factoryEnd = source.IndexOf("private static Style? ResourceStyle", factory, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(button, tooltip)", source[factory..factoryEnd]);
    }

    [Fact]
    public void ClickLazilyCreatesWindowWithRetainedContentAndCachedDimensions()
    {
        using var stream = typeof(TrayRefreshTests).Assembly.GetManifestResourceStream("Tray.App.cs")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var start = source.IndexOf("private void ShowTrayPopup()", StringComparison.Ordinal);
        var end = source.IndexOf("private void RefreshTrayTiles()", start, StringComparison.Ordinal);
        var body = Regex.Replace(source[start..end], @"//[^\r\n]*", "");
        var calls = Regex.Matches(body, @"\b(\w+)\s*\(").Select(match => match.Groups[1].Value);
        Assert.Equal(
            ["ShowTrayPopup", "if", "if", "RetryDeferredScreenshotRecovery", "if", "TrayPopupWindow", "ShowNearCursor", "ResumeTrayRefresh"],
            calls);
        Assert.Contains("_deferredScreenshotRecoveries.Count > 0", body);
        Assert.Contains("RetryDeferredScreenshotRecovery();", body);
        Assert.Contains("_trayPopup ??= new TrayPopupWindow(_trayLayout)", body);
        Assert.Single(Regex.Matches(source, @"\bnew TrayPopupWindow\("));
        Assert.Contains("_trayPopup.ShowNearCursor(_trayPopupWidth, _trayPopupHeight)", body);
        Assert.Contains("ResourceStyle(\"TrayPopupContentBorderStyle\")", source);
        Assert.DoesNotContain("XamlReader.Load", source);

        // Resuming the poll only touches the timer; its catch-up probe is queued, not run inline.
        var resumeStart = source.IndexOf("private void ResumeTrayRefresh()", StringComparison.Ordinal);
        var resume = source[resumeStart..source.IndexOf("private void OnTrayDraftsChanged", resumeStart, StringComparison.Ordinal)];
        Assert.Contains("_dispatcher?.TryEnqueue(DispatcherQueuePriority.Low", resume);
        Assert.DoesNotContain("_trayRefreshTimer.Start();", source[..resumeStart]);
        Assert.Contains("sender.Stop();", source);

        // The popup has one construction site, and an open Recent menu is never mutated.
        Assert.Equal(2, Regex.Matches(source, @"\bBuildTrayPopupContent\(").Count);
        Assert.Contains("|| flyout.IsOpen", source);
        Assert.Contains("flyout.Closed += OnTrayRecentClosed", source);
        // Refreshing the tray never reads thumbnails; the flyout loads them on demand.
        Assert.DoesNotContain("GetThumbnailPathAsync", source);
        Assert.DoesNotContain("ImageIcon", source);
        Assert.DoesNotContain("PosterOf", source);
    }

    [Fact]
    public void RecentFlyoutLoadsThumbnailsLazilyAndKeepsProjectActionsContextual()
    {
        using var stream = typeof(TrayRefreshTests).Assembly.GetManifestResourceStream("Tray.RecentCapturesFlyout.cs")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();

        Assert.Contains("Opening += (_, _) => RequestThumbnailsNear(_scroller.HorizontalOffset)", source);
        Assert.Contains("RequestThumbnailsNear(args.FinalView.HorizontalOffset)", source);
        Assert.Contains("GetThumbnailPathAsync", source);
        Assert.Contains("RecentCaptureCardAction.Copy", source);
        Assert.Contains("RecentCaptureCardAction.Edit", source);
        Assert.Contains("RecentCaptureCardAction.Reveal", source);
        Assert.Contains("RecentCaptureCardAction.Delete", source);
        Assert.Contains("_copyButton.Visibility = entry.Capture is null ? Visibility.Collapsed : Visibility.Visible;", source);
        Assert.Contains("AccentButtonStyle", source);
    }

    [Fact]
    public void RecentFlyoutDoesNotRequireApplicationDictionaryStyles()
    {
        using var stream = typeof(TrayRefreshTests).Assembly.GetManifestResourceStream("Tray.RecentCapturesFlyout.cs")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();

        foreach (var name in new[] { "BodyStrongTextBlockStyle", "SubtleButtonStyle", "AccentButtonStyle" })
        {
            Assert.Contains($"Resources.TryGetValue(\"{name}\"", source);
            Assert.DoesNotContain($"Application.Current.Resources[\"{name}\"]", source);
        }
        Assert.DoesNotContain("Application.Current.Resources[\"ControlFillColorSecondaryBrush\"]", source);
        Assert.DoesNotContain("Application.Current.Resources[\"CardStrokeColorDefaultBrush\"]", source);
        Assert.DoesNotContain("Application.Current.Resources[\"CardBackgroundFillColorDefaultBrush\"]", source);
    }

    [Fact]
    public void RecentStudioDeleteUsesTheProtectedWindowServicePath()
    {
        using var stream = typeof(TrayRefreshTests).Assembly.GetManifestResourceStream("Tray.App.cs")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();

        Assert.Contains("StudioWindows().TryDeleteLibraryProjectAsync(entry.StudioDraft!.Id)", source);
        Assert.DoesNotContain("GetRequiredService<IStudioProjectStore>().Delete(entry.StudioDraft!.Id)", source);
    }

    [Fact]
    public void BurstIsSingleFlightAndPublishesOnlyLatestResultOnOwnerThread()
    {
        using var context = new OwnerContext();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var secondRelease = new ManualResetEventSlim();
        var owner = Environment.CurrentManagedThreadId;
        var reads = 0;
        var active = 0;
        var published = new List<int>();
        using var refresh = new CoalescedRefresh<int>(() =>
        {
            Assert.NotEqual(owner, Environment.CurrentManagedThreadId);
            Assert.Equal(1, Interlocked.Increment(ref active));
            var result = Interlocked.Increment(ref reads);
            entered.Set();
            Assert.True((result == 1 ? release : secondRelease).Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Interlocked.Decrement(ref active);
            return result;
        }, value =>
        {
            Assert.Equal(owner, Environment.CurrentManagedThreadId);
            published.Add(value);
        }, ex => throw new InvalidOperationException("Refresh failed", ex));

        refresh.Request();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        for (var index = 0; index < 1000; index++)
        {
            refresh.Request();
        }

        Assert.Equal(1, Volatile.Read(ref reads));
        release.Set();
        context.RunOne(); // Discards read 1 and starts exactly one follow-up.
        secondRelease.Set();
        context.RunOne(); // Publishes read 2.
        Assert.Equal(2, reads);
        Assert.Equal([2], published);
    }

    [Fact]
    public void DisposalSuppressesLateResultsAndPendingReads()
    {
        using var context = new OwnerContext();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        var publications = 0;
        using var refresh = new CoalescedRefresh<int>(() =>
        {
            Interlocked.Increment(ref reads);
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            return 1;
        }, _ => publications++, _ => publications++);
        refresh.Request();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        refresh.Request();
        refresh.Dispose();
        release.Set();
        context.RunOne();
        refresh.Request();
        Assert.Equal(1, reads);
        Assert.Equal(0, publications);
    }

    [Fact]
    public void PeriodicProbesReuseSlowReadInsteadOfStarvingPublication()
    {
        using var context = new OwnerContext();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        var published = 0;
        using var refresh = new CoalescedRefresh<int>(() =>
        {
            Interlocked.Increment(ref reads);
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            return 42;
        }, value => published = value, _ => throw new InvalidOperationException());
        refresh.Request();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        for (var index = 0; index < 100; index++)
        {
            refresh.Request(invalidate: false);
        }

        release.Set();
        context.RunOne();
        Assert.Equal(1, reads);
        Assert.Equal(42, published);
    }

    [Fact]
    public void FailedReadCanBeRetriedWithoutLosingPendingRequest()
    {
        using var context = new OwnerContext();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var secondRelease = new ManualResetEventSlim();
        var reads = 0;
        var failures = 0;
        var published = 0;
        using var refresh = new CoalescedRefresh<int>(() =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                throw new IOException("Folder temporarily unavailable");
            }

            Assert.True(secondRelease.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            return 2;
        }, value => published = value, _ => failures++);
        refresh.Request();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        refresh.Request();
        release.Set();
        context.RunOne();
        secondRelease.Set();
        context.RunOne();
        Assert.Equal(1, failures);
        Assert.Equal(2, reads);
        Assert.Equal(2, published);
    }

    [Fact]
    public void UnchangedAndReorderedEntriesRetainItems()
    {
        var menu = new TrayRecentItems<object>();
        var a = Entry("a.png");
        var b = Entry("b.png");
        var creates = 0;
        object Create(RecentMenuEntry _) { creates++; return new object(); }
        menu.Update([a, b], Create);
        var first = menu.Items[0];
        var second = menu.Items[1];

        for (var index = 0; index < 100; index++)
        {
            menu.Update([b, a], Create);
        }

        Assert.Same(second, menu.Items[0]);
        Assert.Same(first, menu.Items[1]);
        Assert.Equal(2, creates);
        menu.Update([], _ => throw new InvalidOperationException());
        Assert.Empty(menu.Items);
    }

    [Fact]
    public void ChangedCaptureTypeRecreatesItsItemForTheNewIcon()
    {
        var menu = new TrayRecentItems<object>();
        var first = Entry("capture.mp4");
        menu.Update([first], _ => new object());
        var old = Assert.Single(menu.Items);
        var second = RecentMenuEntry.ForCapture(first.Capture! with { Type = CaptureType.Video });
        menu.Update([second], _ => new object());
        Assert.Equal(first.Id, second.Id);
        Assert.NotSame(old, Assert.Single(menu.Items));
    }

    [Fact]
    public void DisplayOnlyChangesUpdateTextButRetainItem()
    {
        var menu = new TrayRecentItems<object>();
        var entry = Entry("capture.png");
        menu.Update([entry], _ => new object());
        var item = Assert.Single(menu.Items);
        var next = RecentMenuEntry.ForCapture(entry.Capture! with { CapturedAt = DateTimeOffset.UnixEpoch.AddDays(1) });
        RecentMenuEntry? displayed = null;
        menu.Update([next], _ => throw new InvalidOperationException(), (updated, shown) =>
        {
            Assert.Same(item, updated);
            displayed = shown;
        });
        Assert.Equal(next, displayed);
        Assert.Same(item, Assert.Single(menu.Items));

        // Unchanged afterwards: no further text update.
        menu.Update([next], _ => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException());
    }

    private static RecentMenuEntry Entry(string path) =>
        RecentMenuEntry.ForCapture(new RecentCapture(path, CaptureType.Screenshot, DateTimeOffset.UnixEpoch));

    private sealed class OwnerContext : SynchronizationContext, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly BlockingCollection<Action> _callbacks = new();

        public OwnerContext() => SetSynchronizationContext(this);
        public override void Post(SendOrPostCallback callback, object? state) =>
            _callbacks.Add(() => callback(state));
        public void RunOne()
        {
            Assert.True(_callbacks.TryTake(out var callback, TimeSpan.FromSeconds(10)));
            callback();
        }

        public void Dispose()
        {
            SetSynchronizationContext(_previous);
            _callbacks.Dispose();
        }
    }
}
