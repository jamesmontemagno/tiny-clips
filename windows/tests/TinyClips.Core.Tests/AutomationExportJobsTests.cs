using System.Text.Json.Nodes;
using TinyClips.Core.Automation;

namespace TinyClips.Core.Tests;

public sealed class AutomationExportJobsTests
{
    private static string State(JsonObject status) => status["state"]!.GetValue<string>();

    [Fact]
    public async Task AJob_RunsInTheBackground_ReportsProgress_AndEndsWithTheExportResult()
    {
        var jobs = new AutomationExportJobs();
        var halfway = new TaskCompletionSource();
        var finish = new TaskCompletionSource();
        var started = jobs.Start("project", @"C:\Videos\out.mp4", async (progress, _) =>
        {
            progress.Report(0.5);
            progress.Report(0.25);
            halfway.SetResult();
            await finish.Task;
            return new JsonObject { ["path"] = @"C:\Videos\out.mp4" };
        });

        var jobId = started["jobId"]!.GetValue<string>();
        await halfway.Task;
        var running = jobs.Status(jobId);
        Assert.Equal("running", State(running));
        Assert.Equal(0.5, running["progress"]!.GetValue<double>());
        Assert.Equal("project", running["projectId"]!.GetValue<string>());
        Assert.Null(running["result"]);

        finish.SetResult();
        await jobs.WhenFinishedAsync(jobId);
        var done = jobs.Status(jobId);
        Assert.Equal("succeeded", State(done));
        Assert.Equal(1, done["progress"]!.GetValue<double>());
        Assert.Equal(@"C:\Videos\out.mp4", done["result"]!["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cancel_StaysRunningUntilTheRenderStops_ThenAFinishedJobIsReturnedUnchanged()
    {
        var jobs = new AutomationExportJobs();
        var rendering = new TaskCompletionSource();
        var jobId = jobs.Start("project", "out.mp4", async (_, token) =>
        {
            rendering.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new JsonObject();
        })["jobId"]!.GetValue<string>();
        await rendering.Task;

        var cancelling = jobs.Cancel(jobId);
        await jobs.WhenFinishedAsync(jobId);

        Assert.True(cancelling["cancelRequested"]!.GetValue<bool>());
        Assert.Equal("cancelled", State(jobs.Status(jobId)));
        Assert.Equal("cancelled", State(jobs.Cancel(jobId)));
    }

    [Fact]
    public async Task Shutdown_BlocksNewJobsAndWaitsForRendererCleanupEvenDuringStart()
    {
        var jobs = new AutomationExportJobs();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? drain = null;
        var cleaned = false;
        var jobId = jobs.Start("project", "out.mp4", async (_, token) =>
        {
            try
            {
                drain = jobs.ShutdownAsync();
                token.ThrowIfCancellationRequested();
                return new JsonObject();
            }
            finally
            {
                await cleanup.Task;
                cleaned = true;
            }
        })["jobId"]!.GetValue<string>();

        Assert.NotNull(drain);
        Assert.False(drain.IsCompleted);
        Assert.True(jobs.Status(jobId)["cancelRequested"]!.GetValue<bool>());
        cleanup.SetResult();
        await drain;
        Assert.True(cleaned);
        Assert.Equal("cancelled", State(jobs.Status(jobId)));
        await jobs.ShutdownAsync();
        var error = Assert.Throws<AutomationException>(() =>
            jobs.Start("project", "another.mp4", (_, _) => Task.FromResult(new JsonObject())));
        Assert.Equal(AutomationErrorCodes.Busy, error.Code);
    }

    [Fact]
    public async Task OneJobRunsAtATime_AndAFailureKeepsItsErrorCode()
    {
        var jobs = new AutomationExportJobs();
        var release = new TaskCompletionSource();
        var jobId = jobs.Start("project", "a.mp4", async (_, _) =>
        {
            await release.Task;
            throw new AutomationException(AutomationErrorCodes.Conflict, "Captions need review.");
        })["jobId"]!.GetValue<string>();

        var busy = Assert.Throws<AutomationException>(() =>
            jobs.Start("project", "b.mp4", (_, _) => Task.FromResult(new JsonObject())));
        Assert.Equal(AutomationErrorCodes.Busy, busy.Code);

        release.SetResult();
        await jobs.WhenFinishedAsync(jobId);
        var failed = jobs.Status(jobId);
        Assert.Equal("failed", State(failed));
        Assert.Equal(AutomationErrorCodes.Conflict, failed["error"]!["code"]!.GetValue<string>());
        Assert.Equal("running", State(jobs.Start("project", "b.mp4", (_, _) => new TaskCompletionSource<JsonObject>().Task)));
    }

    [Fact]
    public async Task OnlyTheNewestFinishedJobsAreKept_AndUnknownJobsAreNotFound()
    {
        var jobs = new AutomationExportJobs();
        var ids = new List<string>();
        for (var i = 0; i <= AutomationExportJobs.RetainedFinishedJobs + 1; i++)
        {
            var id = jobs.Start("project", $"{i}.mp4", (_, _) => Task.FromResult(new JsonObject()))["jobId"]!.GetValue<string>();
            await jobs.WhenFinishedAsync(id);
            ids.Add(id);
        }

        Assert.Equal(AutomationErrorCodes.NotFound, Assert.Throws<AutomationException>(() => jobs.Status(ids[0])).Code);
        Assert.Equal("succeeded", State(jobs.Status(ids[2])));
        Assert.Equal(AutomationErrorCodes.NotFound, Assert.Throws<AutomationException>(() => jobs.Cancel("export-missing")).Code);
    }

    [Fact]
    public void JobStates_FollowTheContractLifecycle()
    {
        var lifecycle = AutomationContract.Default.Lifecycles["studioExport"];
        static string Name(AutomationExportJobState state) => state.ToString().ToLowerInvariant();
        Assert.Equal(lifecycle.States.Order(), Enum.GetValues<AutomationExportJobState>().Select(Name).Order());
        Assert.Equal(
            lifecycle.Terminal.Order(),
            Enum.GetValues<AutomationExportJobState>().Where(state => state != AutomationExportJobState.Running).Select(Name).Order());

        foreach (var transition in lifecycle.Transitions.Where(transition => transition.Event is not null))
        {
            foreach (var from in transition.From)
            {
                var source = Enum.GetValues<AutomationExportJobState>().Single(state => Name(state) == from);
                var target = Enum.GetValues<AutomationExportJobState>().Single(state => Name(state) == transition.To.Single());
                Assert.Equal(target, AutomationExportJobs.Next(source, target));
            }
        }

        foreach (var terminal in lifecycle.Terminal)
        {
            var source = Enum.GetValues<AutomationExportJobState>().Single(state => Name(state) == terminal);
            Assert.All(Enum.GetValues<AutomationExportJobState>(), target => Assert.Null(AutomationExportJobs.Next(source, target)));
        }
    }
}
