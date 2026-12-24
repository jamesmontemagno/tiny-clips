namespace TinyClips.Core.Studio.Editing;

/// <summary>What a Studio window is exporting.</summary>
public enum StudioExportKind
{
    Video,
    Audio,
    Step,
    Highlight,
}

/// <summary>Where a Studio window's export is.</summary>
public enum StudioExportPhase
{
    /// <summary>No export. Any export can start.</summary>
    Idle,

    /// <summary>Asking for the options and the file. The project can still change.</summary>
    Choosing,

    /// <summary>The session is rendering the file that was chosen.</summary>
    Rendering,
}

/// <summary>
/// The one owner of a Studio window's export: its kind, and whether it is still being chosen or is
/// rendering. Exports never overlap: whatever its kind, a new one starts only from idle.
/// </summary>
public sealed class StudioExportFlow
{
    public StudioExportPhase Phase { get; private set; }

    /// <summary>The export being chosen or rendered. Null when idle.</summary>
    public StudioExportKind? Kind { get; private set; }

    public bool IsIdle => Phase == StudioExportPhase.Idle;

    /// <summary>Idle to choosing <paramref name="kind"/>. False, with nothing changed, while another export is under way.</summary>
    public bool TryBeginChoosing(StudioExportKind kind)
    {
        if (Phase != StudioExportPhase.Idle) return false;
        Phase = StudioExportPhase.Choosing;
        Kind = kind;
        return true;
    }

    /// <summary>Choosing to rendering the same export. False, with nothing changed, from any other phase.</summary>
    public bool TryBeginRendering()
    {
        if (Phase != StudioExportPhase.Choosing) return false;
        Phase = StudioExportPhase.Rendering;
        return true;
    }

    /// <summary>The export finished, was cancelled or failed, or never started: back to idle.</summary>
    public void Finish()
    {
        Phase = StudioExportPhase.Idle;
        Kind = null;
    }
}
