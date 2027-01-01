namespace TinyClips.Photo;

public sealed record PhotoRecognition(int Width, int Height, IReadOnlyList<IReadOnlyList<SensitiveTextWord>> Lines)
{
    public string Text => string.Join('\n', Lines.Select(line => string.Join(' ', line.Select(w => w.Text))));

    public SensitiveTextSuggestion[] Find(PixelRect visible, string? phrase = null) =>
        [.. SensitiveTextDetector.Detect(Lines.Select(line => line.Select(CoverGlyphEdges).ToArray()),
            Width, Height, visible.Width, visible.Height, phrase: phrase)
            .Select(s => s with { Bounds = ScreenshotCropFrame.Translate(s.Bounds, visible.X, visible.Y) })];

    private static SensitiveTextWord CoverGlyphEdges(SensitiveTextWord word)
    {
        // Mobile OCR can inset both ends of a large word. MapBounds already adds two pixels.
        var b = word.Bounds;
        var extra = Math.Ceiling(Math.Min(b.Height, b.Width) * .2) - 2;
        return extra <= 0 ? word : word with { Bounds = new(b.X - extra, b.Y - extra, b.Width + 2 * extra, b.Height + 2 * extra) };
    }

    public static PhotoScene Redact(PhotoSession session, long revision, IEnumerable<SensitiveTextSuggestion> approved)
    {
        if (session.Revision != revision) throw new InvalidDataException("The scan is out of date.");
        var scene = session.Scene;
        var masks = approved.DistinctBy(s => s.Bounds).Select(s => Layer.Create(SensitiveTextDetector.CreateRedaction(s).CaptureSnapshot()));
        return scene with { Layers = scene.Layers.AddRange(masks) };
    }
}
