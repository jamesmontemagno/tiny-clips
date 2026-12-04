using System.Threading.Channels;
using TinyClips.Core.Capture;

namespace TinyClips.App.Tests;

public sealed class RegionSnapProbeTests
{
    private static readonly PixelRect Window = new(0, 0, 800, 600);
    private static readonly RegionSnapElement WindowElement = new(Window, RegionSnapRole.Window);
    private static readonly RegionSnapElement Pane = new(new PixelRect(0, 0, 600, 500), RegionSnapRole.Pane);
    private static readonly RegionSnapElement Child = new(new PixelRect(100, 100, 200, 200), RegionSnapRole.Group);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ReprobesWhenPointerMovesFromAParentIntoItsChild()
    {
        var session = new FakeSession((x, _) => x < 100 ? [Pane] : [Child, Pane]);
        var results = Channel.CreateUnbounded<RegionSnapProbeResult>();
        using var probe = MakeProbe(session, results);

        var firstToken = probe.Request(40, 40);
        var first = await NextResult(results);
        var secondToken = probe.Request(150, 150);
        var second = await NextResult(results);

        Assert.Equal(firstToken, first.Token);
        Assert.Equal(secondToken, second.Token);
        Assert.Equal(Pane, DefaultElement(first));
        Assert.Equal(Child, DefaultElement(second));
        Assert.Equal(2, session.Calls);
    }

    [Fact]
    public async Task RetriesAfterAWindowOnlyTruncatedHierarchy()
    {
        var sessionCalls = 0;
        var session = new FakeSession((_, _) => sessionCalls++ == 0
            ? [WindowElement]
            : [Child, Pane, WindowElement]);
        var results = Channel.CreateUnbounded<RegionSnapProbeResult>();
        using var probe = MakeProbe(session, results);

        probe.Request(150, 150);
        var first = await NextResult(results);
        probe.Request(150, 150);
        var second = await NextResult(results);

        Assert.Equal(WindowElement, DefaultElement(first));
        Assert.Equal(Child, DefaultElement(second));
        Assert.Equal(2, session.Calls);
    }

    [Fact]
    public async Task NonClientHitDoesNotQueryAutomation()
    {
        var session = new FakeSession((_, _) => [Child, Pane]);
        var results = Channel.CreateUnbounded<RegionSnapProbeResult>();
        using var probe = MakeProbe(session, results, isNonClient: true);

        probe.Request(150, 150);
        var result = await NextResult(results);

        Assert.Equal(WindowElement, DefaultElement(result));
        Assert.Equal(0, session.Calls);
    }

    [Fact]
    public async Task CoalescesPendingRequestsWhileAProbeIsRunning()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var cancellationToken = TestContext.Current.CancellationToken;
        var session = new FakeSession((x, _) =>
        {
            if (x == 10)
            {
                started.Set();
                release.Wait(Timeout, cancellationToken);
            }

            return [];
        });
        var results = Channel.CreateUnbounded<RegionSnapProbeResult>();
        using var probe = MakeProbe(session, results);

        var firstToken = probe.Request(10, 10);
        try
        {
            Assert.True(started.Wait(Timeout, cancellationToken));
            probe.Request(20, 20);
            var lastToken = probe.Request(30, 30);
            release.Set();

            var first = await NextResult(results);
            var last = await NextResult(results);
            Assert.Equal(firstToken, first.Token);
            Assert.Equal(lastToken, last.Token);
            Assert.Equal(2, session.Calls);
        }
        finally
        {
            release.Set();
        }
    }

    private static RegionSnapProbe MakeProbe(
        FakeSession session,
        Channel<RegionSnapProbeResult> results,
        bool isNonClient = false) =>
        new(new[] { new WindowPickerTarget(1, Window, true) }, result => results.Writer.TryWrite(result),
            () => session, (_, _, _) => isNonClient);

    private static async Task<RegionSnapProbeResult> NextResult(Channel<RegionSnapProbeResult> results) =>
        await results.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

    private static RegionSnapElement DefaultElement(RegionSnapProbeResult result)
    {
        var target = Assert.IsType<RegionSnapTarget>(result.Target);
        return target.Levels[target.DefaultLevel];
    }

    private sealed class FakeSession(Func<int, int, RegionSnapElement[]> chainAt)
        : IRegionSnapAutomationSession
    {
        public int Calls { get; private set; }

        public IReadOnlyList<RegionSnapElement> ChainAt(nint hwnd, int x, int y, TimeSpan budget)
        {
            Calls++;
            return chainAt(x, y);
        }

        public void Dispose()
        {
        }
    }
}
