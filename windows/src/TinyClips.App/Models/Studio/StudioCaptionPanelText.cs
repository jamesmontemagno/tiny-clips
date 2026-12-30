using System.Globalization;
using TinyClips.Core.Studio;

namespace TinyClips.App.Models.Studio;

/// <summary>
/// What only the Captions panel says. What both editors say, word for word, is in
/// <see cref="StudioCaptionText"/>; this follows the Mac's panel where the two panels agree.
/// </summary>
public static class StudioCaptionPanelText
{
    public static string NoSpeechTitle => AppText.Get("StudioSpeechNoSpeech");
    public static string TryAnotherModel => AppText.Get("MarkUIAnotherModel");
    public static string DeletedMessage => AppText.Get("StudioSpeechDeleted");
    public static string SplitMessage => AppText.Get("StudioSpeechSplit");
    public static string MergedMessage => AppText.Get("StudioSpeechMerged");
    public static string NotGeneratedMessage => AppText.Get("CaptionPanelFailure");

    /// <summary>
    /// Said when generating heard nobody speak. Whisper finds the language by itself, so what is
    /// worth trying is another model: one that hears more than English, or one that hears better.
    /// </summary>
    public static string GetNoSpeechMessage(bool isEnglishOnly, bool hasCaptions)
    {
        var message = isEnglishOnly
            ? AppText.Get("CaptionPanelTryMultilingual")
            : AppText.Get("CaptionPanelTryLarger");
        return hasCaptions ? AppText.Format("CaptionPanelPreserved", message) : message;
    }

    /// <summary>The title of the notification shown when generating ends while Studio is behind.</summary>
    public static string GetNotificationTitle(StudioCaptionNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return notice.Kind switch
        {
            StudioCaptionNoticeKind.Done => AppText.Get("StudioSpeechReady"),
            StudioCaptionNoticeKind.Info => AppText.Get("SavedStyleCaptions"),
            StudioCaptionNoticeKind.NoSpeech => notice.Title ?? NoSpeechTitle,
            _ => AppText.Get("StudioSpeechNotGenerated"),
        };
    }

    public static string GetNotificationMessage(StudioCaptionNotice notice, string clipName)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return string.IsNullOrEmpty(clipName) ? notice.Message : AppText.Format("CaptionPanelNotice", clipName, notice.Message);
    }

    /// <summary>The words on the Generate button: an invitation before there are captions.</summary>
    public static string GetGenerateButtonText(bool hasCaptions) => hasCaptions
        ? AppText.Get("StudioSpeechAgainAction") : AppText.Get("StudioSpeechGenerateAction");

    /// <summary>What the checks found in one cue.</summary>
    public static string GetProblemText(StudioCaptionFindingKind kind) => kind switch
    {
        StudioCaptionFindingKind.InvalidTiming => AppText.Get("StudioSpeechInvalidTime"),
        StudioCaptionFindingKind.Overlap => AppText.Get("StudioSpeechOverlap"),
        StudioCaptionFindingKind.Empty => AppText.Get("StudioSpeechEmpty"),
        StudioCaptionFindingKind.Whitespace => AppText.Get("StudioSpeechSpaces"),
        StudioCaptionFindingKind.LongLine => AppText.Get("StudioSpeechLongLine"),
        StudioCaptionFindingKind.TooManyLines => AppText.Get("StudioSpeechManyLines"),
        StudioCaptionFindingKind.ShortDuration => AppText.Get("StudioSpeechShort"),
        _ => AppText.Get("StudioSpeechFast"),
    };

    public static string GetProblemsText(IEnumerable<StudioCaptionFindingKind> kinds) =>
        string.Join(", ", kinds.Select(GetProblemText));

    /// <summary>A time as a clock shows it, to a tenth of a second: <c>1:05.3</c>.</summary>
    public static string GetClockText(double seconds)
    {
        // Capped as on the Mac: a hand-edited cue time far past a day would not fit.
        var clamped = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 359_999) : 0;
        var tenths = (int)Math.Round(clamped * 10, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{tenths / 600}:{tenths % 600 / 10.0:00.0}");
    }

    /// <summary>When a cue starts and ends, as a clock shows it: <c>0:12.0 – 0:16.5</c>.</summary>
    public static string GetClockRangeText(StudioCaptionCue cue)
    {
        ArgumentNullException.ThrowIfNull(cue);
        return $"{GetClockText(cue.Start)} \u2013 {GetClockText(cue.End)}";
    }

    /// <summary>How many cues a search found: <c>3 of 12</c>.</summary>
    public static string GetSearchCountText(int found, int total) =>
        AppText.Format("StudioSpeechFound", found, total);

    public static string GetNoMatchesText(string query) => AppText.Format("StudioSpeechNoMatches", query);

    public static string GetLookName(StudioCaptionAppearance appearance) => appearance switch
    {
        StudioCaptionAppearance.ContrastPanel => AppText.Get("SavedStyleCaptionPanel"),
        StudioCaptionAppearance.BoldImpact => AppText.Get("SavedStyleCaptionBold"),
        StudioCaptionAppearance.CleanShadow => AppText.Get("SavedStyleCaptionShadow"),
        _ => AppText.Get("SavedStyleCaptionOutline"),
    };
}
