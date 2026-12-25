using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;

namespace TinyClips.Core.Tests;

public sealed class RecordingLifecycleTests
{
    private static readonly RecordingTrigger[] StartTake = [RecordingTrigger.Prepare];

    // The native moves behind each contract command and event. A start ends in the countdown or
    // the recording, whichever the countdown setting leads to.
    private static IReadOnlyList<RecordingTrigger[]> NativeMoves(AutomationLifecycleTransition transition, string from) =>
        (transition.Command, transition.Event, from) switch
        {
            ("recording.startVideo" or "recording.startGif" or "studio.timeline.record" or "studio.plan.segment.record", _, _) =>
                [[.. StartTake, RecordingTrigger.BeginCountdown], [.. StartTake, RecordingTrigger.Start]],
            ("recording.togglePause", _, "recording") => [[RecordingTrigger.Pause]],
            ("recording.togglePause", _, "paused") => [[RecordingTrigger.Resume]],
            ("recording.stop", _, _) => [[RecordingTrigger.Stop], [RecordingTrigger.Stop, RecordingTrigger.Finish]],
            ("recording.restart", _, _) => [[RecordingTrigger.Restart, RecordingTrigger.Start]],
            ("recording.discard", _, _) => [[RecordingTrigger.Stop, RecordingTrigger.Finish]],
            (_, "countdownElapsed", _) => [[RecordingTrigger.Start]],
            (_, "stoppedByItself", _) => [[RecordingTrigger.Stop]],
            (_, "saved", _) => [[RecordingTrigger.Finish]],
            (_, "failed", _) => [[RecordingTrigger.Abandon]],
            _ => throw new InvalidOperationException($"No native move for {transition.Command ?? transition.Event}."),
        };

    [Fact]
    public void EveryContractTransition_IsANativeMoveThatEndsInTheStatesTheContractNames()
    {
        var contract = AutomationContract.Default.Lifecycles["recording"];
        Assert.Equal(contract.States.Order(), Enum.GetValues<RecordingPhase>().Select(RecordingLifecycle.ContractState).Distinct().Order());
        Assert.Equal(contract.Initial, RecordingLifecycle.ContractState(new RecordingLifecycle().Phase));

        foreach (var transition in contract.Transitions.Where(transition => transition.AppliesTo("windows")))
        {
            foreach (var from in transition.From)
            {
                // A start needs idle with nothing else in progress: the native Idle phase, not Starting.
                var phases = Enum.GetValues<RecordingPhase>()
                    .Where(phase => RecordingLifecycle.ContractState(phase) == from)
                    .Where(phase => transition.Command is null || phase != RecordingPhase.Starting);
                foreach (var phase in phases)
                {
                    var reached = NativeMoves(transition, from)
                        .Select(moves => moves.Aggregate((RecordingPhase?)phase,
                            (current, trigger) => current is { } p ? RecordingLifecycle.Next(p, trigger) : null))
                        .ToArray();
                    var name = transition.Command ?? transition.Event;
                    Assert.All(reached, end => Assert.True(end is not null, $"{name} cannot move a take from {phase}."));
                    Assert.Equal(
                        transition.To.Order(),
                        reached.Select(end => RecordingLifecycle.ContractState(end!.Value)).Distinct().Order());
                }
            }
        }
    }

    [Theory]
    [InlineData(RecordingTrigger.Pause, "recording.togglePause", "recording")]
    [InlineData(RecordingTrigger.Resume, "recording.togglePause", "paused")]
    [InlineData(RecordingTrigger.Stop, "recording.stop", null)]
    [InlineData(RecordingTrigger.Restart, "recording.restart", null)]
    public void CommandsThatActOnATake_AreAcceptedOnlyInTheStatesTheContractAllows(
        RecordingTrigger trigger, string command, string? onlyFrom)
    {
        var allowed = AutomationContract.Default.Lifecycles["recording"].Transitions
            .Where(transition => transition.Command == command && transition.AppliesTo("windows"))
            .SelectMany(transition => transition.From)
            .Where(from => onlyFrom is null || from == onlyFrom)
            .Order();
        var accepted = Enum.GetValues<RecordingPhase>()
            .Where(phase => RecordingLifecycle.Next(phase, trigger) is not null)
            .Select(RecordingLifecycle.ContractState)
            .Distinct()
            .Order();

        Assert.Equal(allowed, accepted);
    }

    [Fact]
    public void StopDuringCountdown_PauseWhileFinalizing_AndASecondStop_AreRejected()
    {
        var lifecycle = new RecordingLifecycle();
        var rejected = new List<(RecordingPhase, RecordingTrigger)>();
        lifecycle.Rejected += (phase, trigger) => rejected.Add((phase, trigger));
        Assert.True(lifecycle.Begin(CaptureType.Video));
        Assert.True(lifecycle.Apply(RecordingTrigger.BeginCountdown));

        Assert.False(lifecycle.Apply(RecordingTrigger.Stop));
        Assert.Equal(RecordingPhase.Countdown, lifecycle.Phase);

        Assert.True(lifecycle.Apply(RecordingTrigger.Start));
        Assert.True(lifecycle.Apply(RecordingTrigger.Stop));
        Assert.False(lifecycle.Apply(RecordingTrigger.Stop));
        Assert.False(lifecycle.Apply(RecordingTrigger.Pause));
        Assert.False(lifecycle.Begin(CaptureType.Gif));
        Assert.Equal(RecordingPhase.Finalizing, lifecycle.Phase);
        Assert.Equal(CaptureType.Video, lifecycle.Kind);
        Assert.Equal(
            new[]
            {
                (RecordingPhase.Countdown, RecordingTrigger.Stop),
                (RecordingPhase.Finalizing, RecordingTrigger.Stop),
                (RecordingPhase.Finalizing, RecordingTrigger.Pause),
                (RecordingPhase.Finalizing, RecordingTrigger.Prepare),
            },
            rejected);
    }

    [Fact]
    public void Discard_RejectsStartsThroughTeardown_AndKeepsOwnershipIfTheRecorderSurvives()
    {
        var lifecycle = new RecordingLifecycle();
        lifecycle.Begin(CaptureType.Gif);
        lifecycle.Apply(RecordingTrigger.Start);
        lifecycle.Apply(RecordingTrigger.Pause);
        var phases = new List<RecordingPhase>();
        lifecycle.Changed += (_, phase) => phases.Add(phase);

        lifecycle.Apply(RecordingTrigger.Stop);
        Assert.False(lifecycle.Begin(CaptureType.Video));
        lifecycle.SettleStop(running: true, paused: true);
        Assert.Equal(RecordingPhase.Paused, lifecycle.Phase);
        Assert.Equal(CaptureType.Gif, lifecycle.Kind);
        Assert.DoesNotContain(RecordingPhase.Idle, phases);

        lifecycle.Apply(RecordingTrigger.Stop);
        lifecycle.SettleStop(running: false, paused: false);
        Assert.True(lifecycle.Begin(CaptureType.Video));
    }

    [Fact]
    public void Kind_LastsThroughARestart_AndClearsWhenTheTakeEnds()
    {
        var lifecycle = new RecordingLifecycle();
        lifecycle.Begin(CaptureType.Gif);
        lifecycle.Apply(RecordingTrigger.Start);
        lifecycle.Apply(RecordingTrigger.Restart);
        Assert.Equal(RecordingPhase.Starting, lifecycle.Phase);
        Assert.Equal(CaptureType.Gif, lifecycle.Kind);

        lifecycle.Apply(RecordingTrigger.Abandon);
        Assert.Equal(RecordingPhase.Idle, lifecycle.Phase);
        Assert.Null(lifecycle.Kind);
        Assert.True(lifecycle.Apply(RecordingTrigger.Abandon));
    }

    [Fact]
    public void Complete_StopsARecorderThatStoppedByItself_ThenFinishes()
    {
        var lifecycle = new RecordingLifecycle();
        var changes = new List<(RecordingPhase, RecordingPhase)>();
        lifecycle.Begin(CaptureType.Video);
        lifecycle.Apply(RecordingTrigger.Start);
        lifecycle.Apply(RecordingTrigger.Pause);
        lifecycle.Changed += (previous, current) => changes.Add((previous, current));

        Assert.True(lifecycle.Complete());

        Assert.Equal(
            new[] { (RecordingPhase.Paused, RecordingPhase.Finalizing), (RecordingPhase.Finalizing, RecordingPhase.Idle) },
            changes);
        Assert.False(lifecycle.Complete());
    }
}
