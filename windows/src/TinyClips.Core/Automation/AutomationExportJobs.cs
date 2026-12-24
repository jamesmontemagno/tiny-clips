using System.Text.Json.Nodes;

namespace TinyClips.Core.Automation;

/// <summary>Where a <c>studio.export.start</c> job is, as <c>studio.export.status</c> reports it.</summary>
public enum AutomationExportJobState
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>
/// The agent's Studio export jobs. A job runs in the background from <see cref="Start"/> until its
/// render returns, fails, or stops after <see cref="Cancel"/>. Only a running job changes, and only
/// once, to a terminal state. One job runs at a time, and the newest finished jobs are kept for
/// status until the app quits. Safe to use from any thread.
/// </summary>
public sealed class AutomationExportJobs
{
    /// <summary>How many finished jobs are kept for status.</summary>
    public const int RetainedFinishedJobs = 20;

    private readonly object _gate = new();
    private readonly List<Job> _jobs = [];
    private bool _shuttingDown;

    /// <summary>True while a job is running, so <see cref="Start"/> would return busy.</summary>
    public bool HasRunningJob
    {
        get
        {
            lock (_gate)
            {
                return _jobs.Any(job => job.State == AutomationExportJobState.Running);
            }
        }
    }

    /// <summary>
    /// Starts <paramref name="render"/> as a new job and returns its status. The render reports
    /// progress from 0 to 1, honors the token, and returns the result <c>studio.export</c> would.
    /// </summary>
    /// <exception cref="AutomationException">busy while another job is running.</exception>
    public JsonObject Start(
        string projectId,
        string outputPath,
        Func<IProgress<double>, CancellationToken, Task<JsonObject>> render)
    {
        ArgumentNullException.ThrowIfNull(render);
        Job job;
        lock (_gate)
        {
            if (_shuttingDown)
            {
                throw new AutomationException(AutomationErrorCodes.Busy, "Tiny Clips is quitting.");
            }

            if (_jobs.Any(existing => existing.State == AutomationExportJobState.Running))
            {
                throw new AutomationException(AutomationErrorCodes.Busy,
                    "Another Studio export job is running. Wait for it with studio.export.status, or cancel it.");
            }

            job = new Job("export-" + Guid.NewGuid().ToString("N")[..12], projectId, outputPath);
            _jobs.Add(job);
            var finished = _jobs.Where(existing => existing.State != AutomationExportJobState.Running).ToList();
            foreach (var old in finished.Take(Math.Max(0, finished.Count - RetainedFinishedJobs)))
            {
                _jobs.Remove(old);
            }
        }

        _ = RunAsync(job, render);
        return Status(job.Id);
    }

    /// <exception cref="AutomationException">not_found for a job this app run does not have.</exception>
    public JsonObject Status(string jobId)
    {
        lock (_gate)
        {
            return Find(jobId).ToJson();
        }
    }

    /// <summary>
    /// Asks a running job to stop and returns its status, which stays running until the render
    /// stops. A job that already finished is returned unchanged.
    /// </summary>
    /// <exception cref="AutomationException">not_found for a job this app run does not have.</exception>
    public JsonObject Cancel(string jobId)
    {
        Job job;
        lock (_gate)
        {
            job = Find(jobId);
            if (job.State != AutomationExportJobState.Running)
            {
                return job.ToJson();
            }

            job.CancelRequested = true;
        }

        job.Cancellation.Cancel();
        return Status(jobId);
    }

    /// <summary>Completes when the job has reached a terminal state.</summary>
    public Task WhenFinishedAsync(string jobId)
    {
        lock (_gate)
        {
            return Find(jobId).Completion.Task;
        }
    }

    /// <summary>Block new jobs and wait for the running renderer's cleanup before exiting.</summary>
    public async Task ShutdownAsync()
    {
        Job? running;
        lock (_gate)
        {
            _shuttingDown = true;
            running = _jobs.FirstOrDefault(job => job.State == AutomationExportJobState.Running);
            if (running is null)
            {
                return;
            }
            running.CancelRequested = true;
        }

        try
        {
            await running.Cancellation.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            await running.Completion.Task.ConfigureAwait(false);
        }
    }

    /// <summary>The terminal state a running job moves to, or null if the job cannot move.</summary>
    public static AutomationExportJobState? Next(AutomationExportJobState state, AutomationExportJobState target) =>
        state == AutomationExportJobState.Running && target != AutomationExportJobState.Running ? target : null;

    private async Task RunAsync(Job job, Func<IProgress<double>, CancellationToken, Task<JsonObject>> render)
    {
        try
        {
            var result = await render(new JobProgress(this, job), job.Cancellation.Token).ConfigureAwait(false);
            Finish(job, AutomationExportJobState.Succeeded, result, null);
        }
        catch (Exception) when (job.Cancellation.IsCancellationRequested)
        {
            // A render that stops after Cancel was asked for ended because of it.
            Finish(job, AutomationExportJobState.Cancelled, null, null);
        }
        catch (AutomationException ex)
        {
            Finish(job, AutomationExportJobState.Failed, null, ex);
        }
        catch (Exception ex)
        {
            Finish(job, AutomationExportJobState.Failed, null,
                new AutomationException(AutomationErrorCodes.Internal, $"Studio export failed: {ex.Message}"));
        }
        finally
        {
            job.Completion.SetResult();
        }
    }

    private void Finish(Job job, AutomationExportJobState state, JsonObject? result, AutomationException? error)
    {
        lock (_gate)
        {
            if (Next(job.State, state) is not { } next)
            {
                return;
            }

            job.State = next;
            job.Result = result;
            job.Error = error;
            if (next == AutomationExportJobState.Succeeded)
            {
                job.Progress = 1;
            }
        }
    }

    private Job Find(string jobId) =>
        _jobs.FirstOrDefault(job => job.Id == jobId)
            ?? throw new AutomationException(AutomationErrorCodes.NotFound,
                $"No Studio export job {jobId}. Jobs last until Tiny Clips quits.");

    private sealed class JobProgress(AutomationExportJobs owner, Job job) : IProgress<double>
    {
        public void Report(double value)
        {
            if (!double.IsFinite(value))
            {
                return;
            }

            lock (owner._gate)
            {
                if (job.State == AutomationExportJobState.Running)
                {
                    job.Progress = Math.Clamp(value, job.Progress, 1);
                }
            }
        }
    }

    private sealed class Job(string id, string projectId, string outputPath)
    {
        public string Id { get; } = id;

        public string ProjectId { get; } = projectId;

        public string OutputPath { get; } = outputPath;

        public AutomationExportJobState State { get; set; }

        public double Progress { get; set; }

        public bool CancelRequested { get; set; }

        public JsonObject? Result { get; set; }

        public AutomationException? Error { get; set; }

        public CancellationTokenSource Cancellation { get; } = new();

        // Shutdown can see this job before Start has entered the renderer.
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public JsonObject ToJson()
        {
            var json = new JsonObject
            {
                ["jobId"] = Id,
                ["projectId"] = ProjectId,
                ["outputPath"] = OutputPath,
                ["state"] = State switch
                {
                    AutomationExportJobState.Running => "running",
                    AutomationExportJobState.Succeeded => "succeeded",
                    AutomationExportJobState.Failed => "failed",
                    _ => "cancelled",
                },
                ["progress"] = Math.Round(Progress, 4),
                ["cancelRequested"] = CancelRequested,
            };
            if (Result is not null)
            {
                json["result"] = Result.DeepClone();
            }

            if (Error is not null)
            {
                json["error"] = new JsonObject { ["code"] = Error.Code, ["message"] = Error.Message };
            }

            return json;
        }
    }
}
