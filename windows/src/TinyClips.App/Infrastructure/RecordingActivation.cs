namespace TinyClips.App.Infrastructure;

/// <summary>
/// Runs the steps that follow a recorder's start, in order. The recording is already live, so a
/// step that throws is traced and skipped: later steps still run and the capture never fails.
/// </summary>
internal static class RecordingActivation
{
    /// <returns>The phases that failed, in order.</returns>
    public static IReadOnlyList<string> Run(IEnumerable<(string Phase, Action Step)> steps, Action<string>? trace)
    {
        var failed = new List<string>();
        foreach (var (phase, step) in steps)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                failed.Add(phase);
                trace?.Invoke($"activation: {phase} failed: {Describe(ex)}");
            }
        }

        trace?.Invoke(failed.Count == 0
            ? "activation: complete"
            : $"activation: complete, {failed.Count} step(s) failed");
        return failed;
    }

    /// <summary>
    /// The exception's type, HRESULT and throwing method, for traces. Never its message, which
    /// can carry file paths or other user content.
    /// </summary>
    public static string Describe(Exception ex)
    {
        var site = ex.TargetSite;
        var where = site is null ? "unknown" : $"{site.DeclaringType?.Name}.{site.Name}";
        return $"{ex.GetType().Name} 0x{ex.HResult:X8} at {where}";
    }
}
