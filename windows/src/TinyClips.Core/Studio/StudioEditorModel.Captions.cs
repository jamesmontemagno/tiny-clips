namespace TinyClips.Core.Studio;

// Captions. An index is a cue's place in EditingCaptions.Cues. What this app writes there is in
// time order, and what an agent or another app wrote need not be. Each edit is one undo step.
public sealed partial class StudioEditorModel
{
    private StudioProject? _checkedMixOf;
    private bool _finishedCaptionsStale;

    public bool UsesFinishedCaptions => Manifest.Timeline?.FinishedCaptions?.Active == true;
    public double CaptionDuration => UsesFinishedCaptions ? ProjectDuration : SourceDuration;
    public StudioCaptions EditingCaptions => Manifest.Timeline?.FinishedCaptions is { Active: true } track
        ? new StudioCaptions { Language = track.Language, Cues = track.Cues }
        : Project.Captions;
    public StudioCaptionOverlay EditingCaptionOverlay =>
        Manifest.Timeline?.FinishedCaptions is { Active: true } track ? track.Overlay : Project.Overlays.Captions;

    public bool FinishedCaptionsStale
    {
        get
        {
            if (!ReferenceEquals(_checkedMixOf, Manifest))
            {
                _finishedCaptionsStale = StudioFinishedCaptionTrack.IsStale(Manifest);
                _checkedMixOf = Manifest;
            }
            return _finishedCaptionsStale;
        }
    }

    public void SetFinishedCaptionsActive(bool active) => EditFinishedTrack(track => track with { Active = active });

    public void MarkFinishedCaptionsReviewed()
    {
        if (UsesFinishedCaptions && !IsPlanOnly)
            EditFinishedTrack(track => track with { ReviewedMix = StudioFinishedCaptionTrack.Fingerprint(Manifest) });
    }

    private void EditFinishedTrack(Func<StudioFinishedCaptions, StudioFinishedCaptions> change)
    {
        if (Manifest.Timeline?.FinishedCaptions is { } track)
            AdoptManifest(Manifest with { Timeline = Manifest.Timeline with { FinishedCaptions = change(track) } });
    }

    private void SetEditedCues(StudioCaptionCue[] cues)
    {
        if (UsesFinishedCaptions) EditFinishedTrack(track => track with { Cues = cues });
        else Mutate(project => project with { Captions = project.Captions with { Cues = cues } });
    }

    /// <summary>Whether the captions are drawn into the picture (section 15.4 of the project format).</summary>
    public void SetCaptionsDrawn(bool isDrawn) => SetCaptionOverlay(overlay => overlay with { Enabled = isDrawn });

    public void SetCaptionSize(StudioCaptionSize size) => SetCaptionOverlay(overlay => overlay with { Size = size });

    public void SetCaptionPosition(StudioCaptionPosition position) => SetCaptionOverlay(overlay => overlay with { Position = position });

    public void SetCaptionAppearance(StudioCaptionAppearance appearance) => SetCaptionOverlay(overlay => overlay with { Appearance = appearance });

    private void SetCaptionOverlay(Func<StudioCaptionOverlay, StudioCaptionOverlay> change)
    {
        if (UsesFinishedCaptions) EditFinishedTrack(track => track with { Overlay = change(track.Overlay) });
        else Mutate(project => project with { Overlays = project.Overlays with { Captions = change(project.Overlays.Captions) } });
    }

    /// <summary>What a list of the captions shows: the places of the cues in time order.</summary>
    public int[] GetCaptionIndexesInOrder() => StudioCaptionEditing.GetIndexesInTimeOrder(EditingCaptions.Cues);

    /// <summary>Puts <paramref name="cues"/> in place of the captions: section 15.5 of the project format.</summary>
    public void ReplaceCaptions(IEnumerable<StudioCaptionCue> cues)
    {
        var ordered = StudioCaptionQuality.InOrder(cues);
        Mutate(project => project with { Captions = project.Captions with { Language = null, Cues = ordered } });
    }

    /// <summary>Puts what was heard in a recording in place of the captions, with its language.</summary>
    public void SetGeneratedCaptions(string? language, IEnumerable<StudioCaptionCue> cues)
    {
        var ordered = StudioCaptionQuality.InOrder(cues);
        Mutate(project => project with { Captions = project.Captions with { Language = language, Cues = ordered } });
    }

    /// <summary>
    /// Changes what a cue says. Its words go with the text they were of. Text that cleans to what
    /// the cue already says changes nothing.
    /// </summary>
    /// <returns>False when there is no such cue or nothing changed.</returns>
    public bool SetCaptionText(int index, string text)
    {
        var cues = EditingCaptions.Cues;
        if (index < 0 || index >= cues.Length)
        {
            return false;
        }

        var cleaned = StudioCaptionResolver.CleanText(text);
        if (string.Equals(cleaned, StudioCaptionResolver.CleanText(cues[index].Text), StringComparison.Ordinal))
        {
            return false;
        }

        var updated = (StudioCaptionCue[])cues.Clone();
        updated[index] = updated[index] with { Text = cleaned, Words = [] };
        SetEditedCues(updated);
        return true;
    }

    /// <summary>Takes a cue out. False when there is no such cue.</summary>
    public bool RemoveCaption(int index)
    {
        var cues = EditingCaptions.Cues;
        if (index < 0 || index >= cues.Length)
        {
            return false;
        }

        var updated = cues.Where((_, place) => place != index).ToArray();
        SetEditedCues(updated);
        return true;
    }

    /// <summary>Moves one end of a cue toward <paramref name="sourceTime"/>.</summary>
    /// <returns>Where the cue is now, or null when nothing changed.</returns>
    public int? RetimeCaption(int index, StudioCaptionEdge edge, double sourceTime) =>
        ApplyCaptionEdit(StudioCaptionEditing.Retime(EditingCaptions.Cues, index, edge, sourceTime, CaptionDuration));

    /// <summary>Splits a cue in two at <paramref name="sourceTime"/>.</summary>
    /// <returns>Where the second part is, or null when the cue cannot be split there.</returns>
    public int? SplitCaption(int index, double sourceTime) =>
        ApplyCaptionEdit(StudioCaptionEditing.Split(EditingCaptions.Cues, index, sourceTime));

    /// <summary>Puts a cue together with the one after it.</summary>
    /// <returns>Where the merged cue is, or null when there is no cue after it.</returns>
    public int? MergeCaptionWithNext(int index) =>
        ApplyCaptionEdit(StudioCaptionEditing.MergeWithNext(EditingCaptions.Cues, index));

    private int? ApplyCaptionEdit(StudioCaptionEditResult? result)
    {
        if (result is null)
        {
            return null;
        }

        SetEditedCues(result.Cues);
        return result.Index;
    }

    /// <summary>Makes the safe fixes of section 15.6, and says how many things changed.</summary>
    public int FixCaptions()
    {
        var result = StudioCaptionQuality.Fix(EditingCaptions.Cues, CaptionDuration);
        if (result.Applied > 0)
        {
            SetEditedCues(result.Cues);
        }

        return result.Applied;
    }
}
