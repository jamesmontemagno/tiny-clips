namespace TinyClips.Core.Editing;

/// <summary>
/// Why a screenshot editor cannot close without saving or discarding work. The values match the
/// macOS editor's close reasons and the <c>editor.list</c> contract names.
/// </summary>
public enum ScreenshotEditorCloseReason
{
    UnsavedChanges,
    UnsavedCapture,
    Saving,
    NotReady,
    Busy,
}

public enum ScreenshotEditorCloseMode
{
    /// <summary>The user asked: editors with unsaved work ask before discarding it.</summary>
    Interactive,

    /// <summary>An agent asked: only editors with nothing to lose close, and nothing is asked.</summary>
    SafeOnly,
}

public enum ScreenshotEditorCloseOutcome
{
    Closed,
    Cancelled,
    Blocked,
}

/// <summary>What an editor is doing right now, as far as closing it is concerned.</summary>
public readonly record struct ScreenshotEditorCloseState(
    bool IsReady,
    bool IsSaving,
    bool IsBusy,
    bool HasUnsavedCapture,
    bool HasUnsavedChanges);

public static class ScreenshotEditorCloseSafety
{
    /// <summary>The first reason the editor cannot close as is, in the macOS order, or null when it can.</summary>
    public static ScreenshotEditorCloseReason? Evaluate(ScreenshotEditorCloseState state) =>
        !state.IsReady ? ScreenshotEditorCloseReason.NotReady
        : state.IsSaving ? ScreenshotEditorCloseReason.Saving
        : state.IsBusy ? ScreenshotEditorCloseReason.Busy
        : state.HasUnsavedCapture ? ScreenshotEditorCloseReason.UnsavedCapture
        : state.HasUnsavedChanges ? ScreenshotEditorCloseReason.UnsavedChanges
        : null;

    /// <summary>The user can answer a discard prompt to close anyway.</summary>
    public static bool NeedsConfirmation(ScreenshotEditorCloseReason reason) =>
        reason is ScreenshotEditorCloseReason.UnsavedChanges or ScreenshotEditorCloseReason.UnsavedCapture;

    /// <summary>Why the editor cannot close in <paramref name="mode"/>, or null when it can close or ask first.</summary>
    public static ScreenshotEditorCloseReason? BlockReason(ScreenshotEditorCloseReason? reason, ScreenshotEditorCloseMode mode) =>
        reason is { } value && !(mode == ScreenshotEditorCloseMode.Interactive && NeedsConfirmation(value)) ? value : null;

    public static string ContractName(ScreenshotEditorCloseReason reason) => reason switch
    {
        ScreenshotEditorCloseReason.UnsavedChanges => "unsavedChanges",
        ScreenshotEditorCloseReason.UnsavedCapture => "unsavedCapture",
        ScreenshotEditorCloseReason.Saving => "saving",
        ScreenshotEditorCloseReason.NotReady => "notReady",
        ScreenshotEditorCloseReason.Busy => "busy",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };
}

/// <summary>An open screenshot editor that Close All can list and close.</summary>
public interface IScreenshotEditorSession
{
    string SessionId { get; }

    /// <summary>The editor's persistent file, or null while the screenshot exists only as a temporary file.</summary>
    string? SessionPath { get; }

    /// <summary>A frame grabbed from a video. Agents neither list nor close these.</summary>
    bool IsVideoFrame { get; }

    bool IsOpen { get; }

    ScreenshotEditorCloseReason? CloseReason { get; }

    /// <summary>
    /// Closes the editor. In <see cref="ScreenshotEditorCloseMode.Interactive"/> mode an editor with
    /// unsaved work asks first; in <see cref="ScreenshotEditorCloseMode.SafeOnly"/> mode it never asks.
    /// </summary>
    Task<ScreenshotEditorCloseOutcome> RequestCloseAsync(ScreenshotEditorCloseMode mode);
}

public sealed record ScreenshotEditorCloseAllResult(IReadOnlyList<string> Closed, bool Cancelled, bool Blocked);

/// <summary>
/// Closes screenshot editors one at a time, oldest first. Editors opened while it runs are not
/// targeted. In interactive mode, Cancel on a discard prompt stops the run and leaves the rest open.
/// In safe-only mode, an editor with unsaved, busy, or loading work is skipped without a prompt.
/// </summary>
public sealed class ScreenshotEditorCloseAll
{
    public bool IsRunning { get; private set; }

    public async Task<ScreenshotEditorCloseAllResult> RunAsync(
        IReadOnlyList<IScreenshotEditorSession> sessions,
        ScreenshotEditorCloseMode mode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (IsRunning)
        {
            throw new InvalidOperationException("Screenshot editors are already being closed.");
        }

        IsRunning = true;
        try
        {
            var targets = sessions.ToArray();
            var closed = new List<string>();
            var blocked = false;
            foreach (var session in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!session.IsOpen)
                {
                    continue;
                }

                if (mode == ScreenshotEditorCloseMode.SafeOnly)
                {
                    if (session.IsVideoFrame)
                    {
                        continue;
                    }

                    if (session.CloseReason is not null)
                    {
                        blocked = true;
                        continue;
                    }
                }

                switch (await session.RequestCloseAsync(mode).ConfigureAwait(true))
                {
                    case ScreenshotEditorCloseOutcome.Closed:
                        closed.Add(session.SessionId);
                        break;
                    case ScreenshotEditorCloseOutcome.Cancelled:
                        return new ScreenshotEditorCloseAllResult(closed, Cancelled: true, blocked);
                    default:
                        blocked = true;
                        break;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new ScreenshotEditorCloseAllResult(closed, Cancelled: false, blocked);
        }
        finally
        {
            IsRunning = false;
        }
    }
}
