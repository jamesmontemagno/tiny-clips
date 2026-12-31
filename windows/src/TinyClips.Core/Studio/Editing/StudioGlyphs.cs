namespace TinyClips.Core.Studio.Editing;

/// <summary>
/// The Segoe Fluent Icons glyphs on the Studio editor's buttons, by what the button does. A
/// button that adds or shows what a panel edits has that panel's glyph, so the rail, the
/// timeline's buttons and the panel's own button show one picture for one thing. The same on the
/// Mac (<c>StudioSymbol</c> in <c>StudioInspectorPanel.swift</c>).
/// </summary>
/// <remarks>
/// They are here and not in the app because the rail's glyphs are here, which four of them are,
/// and because here the markup of the app, the tests of both test projects and the window check
/// can all name them. Segoe MDL2 Assets has each of them as well, as it has the rail's, but for
/// the mark of a suggestion, which is the one a zoom's block already carries.
/// </remarks>
public static class StudioGlyphs
{
    /// <summary>Split and Split scene: a frame in two parts (DockLeft).</summary>
    public static string SplitScene => "\uE90C";

    /// <summary>Add zoom, in the timeline row and in the Zoom panel: the Zoom panel's glyph.</summary>
    public static string AddZoom => StudioInspectorPanels.GetGlyph(StudioInspectorPanel.Zoom);

    /// <summary>Cut and Add cut: the Cut panel's glyph.</summary>
    public static string AddCut => StudioInspectorPanels.GetGlyph(StudioInspectorPanel.Cut);

    public static string AddSilence => "\uE74F";
    public static string AddNarration => "\uE720";

    /// <summary>Add music, and the mark on a music clip's block: a note (MusicNote).</summary>
    public static string AddMusic => "\uEC4F";

    /// <summary>Speed and Add speed change: the Speed panel's glyph.</summary>
    public static string AddSpeed => StudioInspectorPanels.GetGlyph(StudioInspectorPanel.Speed);

    /// <summary>Arrow, in the Annotate panel: an arrow (Forward).</summary>
    public static string AddArrow => "\uE72A";

    /// <summary>Line, in the Annotate panel: a straight stroke, a dash like the screenshot editor's Line.</summary>
    public static string AddLine => "\uE73C";

    /// <summary>Mouse pointer, in the Annotate panel: a pointer, as in the screenshot editor (TouchPointer).</summary>
    public static string AddPointer => "\uE7C9";

    /// <summary>Callout, in the Annotate panel: a speech bubble (Message).</summary>
    public static string AddCallout => "\uE8BD";

    /// <summary>Text, in the Annotate panel: a letter (Font).</summary>
    public static string AddText => "\uE8D2";

    /// <summary>Rectangle, in the Annotate panel: a square, as in the screenshot editor (Stop).</summary>
    public static string AddRectangle => "\uE71A";

    /// <summary>Ellipse, in the Annotate panel: a ring, as in the screenshot editor (CircleRing).</summary>
    public static string AddEllipse => "\uEA3A";

    /// <summary>Shapes, in the Annotate panel: a star, a triangle, a heart and the rest (FavoriteStar).</summary>
    public static string AddShape => "\uE734";

    /// <summary>Redaction, in the Annotate panel: a crossed-out eye, as in the screenshot editor (Hide).</summary>
    public static string AddRedaction => "\uED1A";

    /// <summary>Emoji, in the Annotate panel: a smiling face (Emoji2).</summary>
    public static string AddEmoji => "\uE76E";

    public static string AddMagnify => "\uE721";

    /// <summary>Spotlight, in the Annotate panel and on a spotlight's block in the Annotations lane: a sun (Brightness).</summary>
    public static string AddSpotlight => "\uE706";

    /// <summary>Video, in the Annotate panel and on a video overlay's block in the Annotations lane: a camera (Video).</summary>
    public static string AddVideo => "\uE714";

    /// <summary>Bring forward: an arrow up (Up).</summary>
    public static string BringForward => "\uE74A";

    /// <summary>Send back: an arrow down (Down).</summary>
    public static string SendBack => "\uE74B";

    /// <summary>Suggest zooms: the mark a suggested zoom has on its block (Effects).</summary>
    public static string SuggestZooms => "\uE794";

    /// <summary>Remove suggestions: a cross in a ring (ErrorBadge).</summary>
    public static string RemoveSuggestions => "\uEA39";

    /// <summary>Delete scene, zoom, cut and speed change, and Delete on the question on closing: a bin (Delete).</summary>
    public static string Delete => "\uE74D";

    /// <summary>Merge, on the selected caption: a link, for the caption joined to the next (Link).</summary>
    public static string MergeCaptions => "\uE71B";

    /// <summary>Start here: an arrow up to a line on its left, where the video starts (ImportMirrored).</summary>
    public static string TrimStart => "\uEA52";

    /// <summary>End here: an arrow up to a line on its right, where the video ends (Import).</summary>
    public static string TrimEnd => "\uE8B5";

    /// <summary>Reset crop: an arrow going round against the clock (UpdateRestore).</summary>
    public static string ResetCrop => "\uE777";

    /// <summary>Show scene, on the Camera panel while the camera is hidden: the Scene panel's glyph.</summary>
    public static string ShowScene => StudioInspectorPanels.GetGlyph(StudioInspectorPanel.Scene);

    /// <summary>Save screen recording, on a project that cannot be shown: a disk (Save).</summary>
    public static string SaveRecording => "\uE74E";

    /// <summary>Open project: an open folder (FolderOpen).</summary>
    public static string OpenProject => "\uE838";

    /// <summary>Open recent: a clock (Recent).</summary>
    public static string OpenRecentProject => "\uE823";

    /// <summary>Save project: the disk that saves the screen recording.</summary>
    public static string SaveProject => SaveRecording;

    /// <summary>The palette on the header's Styles button.</summary>
    public static string Styles => "\uE790";

    /// <summary>Highlights: a marker pen (Highlight), on the Highlights lane's menu, its bar and Make GIF.</summary>
    public static string Highlight => "\uE7E6";

    /// <summary>Delete project: the bin of the other Delete buttons.</summary>
    public static string DeleteProject => Delete;

    /// <summary>Every glyph the editor names, the rail's included.</summary>
    public static IReadOnlyList<string> All =>
    [
        .. StudioInspectorPanels.All.Select(StudioInspectorPanels.GetGlyph),
        SplitScene, AddZoom, AddCut, AddSpeed, AddArrow, AddLine, AddPointer, AddCallout, AddText, AddRectangle, AddEllipse, AddShape, AddRedaction, AddEmoji, AddMagnify, AddSpotlight, AddVideo, BringForward, SendBack, SuggestZooms, RemoveSuggestions, Delete, MergeCaptions,
        TrimStart, TrimEnd, ResetCrop, ShowScene, SaveRecording, AddSilence, AddNarration, AddMusic,
        OpenProject, OpenRecentProject, SaveProject, DeleteProject, Styles, Highlight,
    ];
}
