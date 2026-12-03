using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace TinyClips.App.Tests;

public sealed class ClipboardPublisherTests
{
    [Fact]
    public async Task ImmediateSuccessDoesNotWaitOrReport()
    {
        var probe = new Probe();
        await probe.CopyAsync();
        Assert.Equal(1, probe.Sets);
        Assert.Equal(1, probe.Flushes);
        Assert.Empty(probe.Delays);
        Assert.Empty(probe.Reports);
    }

    [Theory]
    [InlineData("SetContent", 2, 1)]
    [InlineData("Flush", 1, 2)]
    public async Task BusyStageRecoversWithoutRepeatingCompletedStages(string stage, int sets, int flushes)
    {
        var probe = new Probe { BusyStage = stage, FailuresRemaining = 1 };
        await probe.CopyAsync();
        Assert.Equal(sets, probe.Sets);
        Assert.Equal(flushes, probe.Flushes);
        Assert.Equal([TimeSpan.FromMilliseconds(50)], probe.Delays);
        var report = Assert.Single(probe.Reports);
        Assert.Contains($"recovered; stage={stage}; attempts=2;", report);
        Assert.Contains("HRESULT=0x800401D0", report);
    }

    [Theory]
    [InlineData("SetContent", 5, 0)]
    [InlineData("Flush", 1, 5)]
    public async Task ExhaustionStopsAfterFourWaitsAndPropagatesError(string stage, int sets, int flushes)
    {
        var probe = new Probe { BusyStage = stage, FailuresRemaining = 5 };
        Assert.Same(probe.Failure, await Assert.ThrowsAsync<COMException>(probe.CopyAsync));
        Assert.Equal(sets, probe.Sets);
        Assert.Equal(flushes, probe.Flushes);
        Assert.Equal(new[] { 50, 100, 200, 400 }.Select(ms => TimeSpan.FromMilliseconds(ms)), probe.Delays);
        Assert.Contains($"failed; stage={stage}; attempts=5;", Assert.Single(probe.Reports));
    }

    [Theory]
    [InlineData("SetContent")]
    [InlineData("Flush")]
    public async Task NonBusyFailureIsNotRetried(string stage)
    {
        var probe = new Probe
        {
            BusyStage = stage,
            FailuresRemaining = 1,
            Failure = new COMException("Not a transient clipboard error.", unchecked((int)0x80004005)),
        };
        Assert.Same(probe.Failure, await Assert.ThrowsAsync<COMException>(probe.CopyAsync));
        Assert.Empty(probe.Delays);
        Assert.Contains("attempts=1;", Assert.Single(probe.Reports));
    }

    [Fact]
    public async Task RetryBudgetIsSharedAcrossSetAndFlushFailures()
    {
        var sets = 0;
        var flushes = 0;
        var waits = new List<TimeSpan>();
        var busy = new COMException("Clipboard busy.", unchecked((int)0x800401D0));
        var publisher = new ClipboardPublisher(
            () =>
            {
                flushes++;
                throw busy;
            },
            () => 1,
            (duration, _) =>
            {
                waits.Add(duration);
                return Task.CompletedTask;
            });
        Assert.Same(busy, await Assert.ThrowsAsync<COMException>(() =>
            publisher.PublishAsync(publisher.BeginCopy(), () =>
            {
                if (++sets == 1) throw busy;
            }, () => Task.FromResult(true), TestContext.Current.CancellationToken)));
        Assert.Equal(2, sets);
        Assert.Equal(4, flushes);
        Assert.Equal(4, waits.Count);
    }

    [Fact]
    public async Task CancellationInterruptsPendingWaitBeforeAnotherNativeCall()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        probe.OnDelay = () => gate.Task.WaitAsync(cancellation.Token);
        var copy = probe.CopyAsync(cancellation.Token);
        Assert.False(copy.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);
        Assert.Equal(1, probe.Flushes);
    }

    [Fact]
    public async Task CancellationDuringWaitStopsBeforeAnotherNativeCall()
    {
        using var cancellation = new CancellationTokenSource();
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        probe.OnDelay = () =>
        {
            cancellation.Cancel();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.CopyAsync(cancellation.Token));
        Assert.Equal(1, probe.Sets);
        Assert.Equal(1, probe.Flushes);
    }

    [Fact]
    public async Task InvalidatedDocumentIsCheckedAgainAfterWait()
    {
        var current = true;
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        probe.OnDelay = () =>
        {
            current = false;
            return Task.CompletedTask;
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => probe.CopyAsync(ensureCurrent: () =>
        {
            if (!current) throw new InvalidOperationException("Document changed.");
        }));
        Assert.Equal(1, probe.Flushes);
    }

    [Theory]
    [InlineData("SetContent")]
    [InlineData("Flush")]
    public async Task ExternalClipboardChangeStopsOldRetry(string stage)
    {
        var probe = new Probe { BusyStage = stage, FailuresRemaining = 1 };
        probe.OnDelay = () =>
        {
            probe.Sequence++;
            probe.IsCurrent = false;
            return Task.CompletedTask;
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(probe.CopyAsync);
        Assert.Contains("content changed", error.Message);
        Assert.Equal(1, probe.Sets);
        Assert.Equal(stage == "Flush" ? 1 : 0, probe.Flushes);
    }

    [Fact]
    public async Task RenderingOurClipboardDataDoesNotPreventFlushRetry()
    {
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        probe.OnDelay = () =>
        {
            probe.Sequence++;
            return Task.CompletedTask;
        };
        await probe.CopyAsync();
        Assert.Equal(1, probe.Sets);
        Assert.Equal(2, probe.Flushes);
    }

    [Fact]
    public async Task ReplacementWithUnchangedSequenceStopsFlushRetry()
    {
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        probe.OnDelay = () =>
        {
            probe.IsCurrent = false;
            return Task.CompletedTask;
        };
        await Assert.ThrowsAsync<InvalidOperationException>(probe.CopyAsync);
        Assert.Equal(1, probe.Flushes);
    }

    [Fact]
    public async Task ClipboardBusyDuringOwnershipCheckUsesTheSameRetryBudget()
    {
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        var checks = 0;
        probe.OnCheck = () =>
        {
            if (++checks == 1) throw probe.Failure;
            return Task.FromResult(true);
        };
        await probe.CopyAsync();
        Assert.Equal(2, checks);
        Assert.Equal(2, probe.Flushes);
        Assert.Equal(new[] { 50, 100 }.Select(ms => TimeSpan.FromMilliseconds(ms)), probe.Delays);
    }

    [Fact]
    public async Task ReplacementDuringOwnershipCheckDoesNotFlush()
    {
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        probe.OnCheck = () =>
        {
            if (!probe.IsCurrent)
                return Task.FromResult(false);
            probe.Sequence++;
            probe.IsCurrent = false;
            return Task.FromResult(true);
        };
        await Assert.ThrowsAsync<InvalidOperationException>(probe.CopyAsync);
        Assert.Equal(1, probe.Flushes);
    }

    [Fact]
    public async Task RenderingDuringOwnershipCheckIsRecheckedBeforeFlush()
    {
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        var checks = 0;
        probe.OnCheck = () =>
        {
            if (++checks == 1) probe.Sequence++;
            return Task.FromResult(true);
        };
        await probe.CopyAsync();
        Assert.Equal(2, checks);
        Assert.Equal(2, probe.Flushes);
        Assert.Equal(new[] { 50, 100 }.Select(ms => TimeSpan.FromMilliseconds(ms)), probe.Delays);
    }

    [Fact]
    public async Task NewCopyDuringOwnershipCheckPreventsOldFlush()
    {
        var probe = new Probe { BusyStage = "Flush", FailuresRemaining = 1 };
        var check = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.OnCheck = () => check.Task;
        var oldCopy = probe.CopyAsync();
        Assert.False(oldCopy.IsCompleted);
        await probe.CopyAsync();
        check.SetResult(true);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => oldCopy);
        Assert.Contains("superseded", error.Message);
        Assert.Equal(2, probe.Flushes);
    }

    [Fact]
    public async Task IdentityDistinguishesOurPackageFromOtherPackages()
    {
        var first = new DataPackage();
        var second = new DataPackage();
        using var firstIdentity = await ClipboardPublicationIdentity.AttachAsync(first);
        using var secondIdentity = await ClipboardPublicationIdentity.AttachAsync(second);
        Assert.True(await firstIdentity.MatchesAsync(first.GetView()));
        Assert.False(await firstIdentity.MatchesAsync(second.GetView()));
        Assert.False(await firstIdentity.MatchesAsync(new DataPackage().GetView()));
    }

    [Theory]
    [InlineData("SetContent")]
    [InlineData("Flush")]
    public async Task NewerCopyFinishesWithoutOldCopyOverwritingOrFlushingIt(string stage)
    {
        var probe = new Probe { BusyStage = stage, FailuresRemaining = 1 };
        probe.OnDelay = () => probe.CopyAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(probe.CopyAsync);
        Assert.Contains("superseded", error.Message);
        Assert.Equal(2, probe.Sets);
        Assert.Equal(stage == "Flush" ? 2 : 1, probe.Flushes);
    }

    [Fact]
    public async Task OlderRequestFinishingPreparationCannotOverwriteNewerCopy()
    {
        var publisher = new ClipboardPublisher(() => { }, () => 1);
        var old = publisher.BeginCopy();
        await publisher.PublishAsync(publisher.BeginCopy(), () => { }, () => Task.FromResult(true),
            TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(old,
            () => Assert.Fail("Superseded request must not publish."), () => Task.FromResult(true),
            TestContext.Current.CancellationToken));
    }

    private sealed class Probe
    {
        private readonly ClipboardPublisher _publisher;
        public string? BusyStage { get; init; }
        public int FailuresRemaining { get; set; }
        public COMException Failure { get; init; } = new("Clipboard busy.", unchecked((int)0x800401D0));
        public int Sets { get; private set; }
        public int Flushes { get; private set; }
        public uint Sequence { get; set; } = 1;
        public bool IsCurrent { get; set; } = true;
        public List<TimeSpan> Delays { get; } = [];
        public List<string> Reports { get; } = [];
        public Func<Task>? OnDelay { get; set; }
        public Func<Task<bool>>? OnCheck { get; set; }

        public Probe()
        {
            _publisher = new ClipboardPublisher(
                () =>
                {
                    Flushes++;
                    FailIfRequested("Flush");
                },
                () => Sequence,
                async (duration, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    Delays.Add(duration);
                    if (OnDelay is { } action) await action();
                },
                Reports.Add);
        }

        public Task CopyAsync() => CopyAsync(CancellationToken.None);

        public Task CopyAsync(CancellationToken token, Action? ensureCurrent = null) =>
            _publisher.PublishAsync(_publisher.BeginCopy(), () =>
            {
                Sets++;
                FailIfRequested("SetContent");
                Sequence++;
            }, () => OnCheck?.Invoke() ?? Task.FromResult(IsCurrent), token, ensureCurrent);

        public Task CopyAsync(Action ensureCurrent) => CopyAsync(CancellationToken.None, ensureCurrent);

        private void FailIfRequested(string stage)
        {
            if (BusyStage == stage && FailuresRemaining-- > 0) throw Failure;
        }
    }
}
