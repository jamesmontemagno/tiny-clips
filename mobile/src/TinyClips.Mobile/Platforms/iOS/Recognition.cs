using Foundation;
using Vision;

namespace TinyClips.Mobile;

internal static partial class Media
{
    public static PhotoRecognition Recognize(byte[] png)
    {
        using var data = NSData.FromArray(png);
        using var handler = new VNImageRequestHandler(data, new VNImageOptions());
        using var request = new VNRecognizeTextRequest(null)
        {
            RecognitionLevel = VNRequestTextRecognitionLevel.Accurate,
            AutomaticallyDetectsLanguage = true,
            UsesLanguageCorrection = false,
        };
        if (!handler.Perform([request], out var error)) throw new NotSupportedException(error?.Domain);
        using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(png));
        int w = codec.Info.Width, h = codec.Info.Height;
        var lines = new List<IReadOnlyList<SensitiveTextWord>>();
        foreach (var observation in request.GetResults<VNRecognizedTextObservation>() ?? throw new NotSupportedException())
        {
            using var candidate = observation.TopCandidates(1).FirstOrDefault();
            if (candidate == null) continue;
            string text = candidate.String;
            var words = new List<SensitiveTextWord>();
            for (int i = 0; i < text.Length;)
            {
                if (char.IsWhiteSpace(text[i])) { i++; continue; }
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                using var box = candidate.GetBoundingBox(new NSRange(start, i - start), out var boundsError);
                if (boundsError != null || box == null) throw new InvalidDataException("Missing word bounds.");
                var b = box.BoundingBox;
                words.Add(new(text[start..i], new(b.X * w, (1 - b.Y - b.Height) * h, b.Width * w, b.Height * h)));
            }
            if (words.Count > 0) lines.Add(words);
        }
        return new(w, h, lines);
    }
}
