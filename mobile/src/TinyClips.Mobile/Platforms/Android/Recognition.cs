using Android.Gms.Extensions;
using Android.Graphics;
using Xamarin.Google.MLKit.Vision.Common;
using Xamarin.Google.MLKit.Vision.Text;
using Xamarin.Google.MLKit.Vision.Text.Latin;

namespace TinyClips.Mobile;

internal static partial class Media
{
    public static async Task<PhotoRecognition> Recognize(byte[] png)
    {
        using var bitmap = BitmapFactory.DecodeByteArray(png, 0, png.Length) ?? throw new InvalidDataException();
        using var input = InputImage.FromBitmap(bitmap, 0);
        using var recognizer = TextRecognition.GetClient(TextRecognizerOptions.DefaultOptions);
        try
        {
            using var text = await recognizer.Process(input).AsAsync<Text>();
            var lines = new List<IReadOnlyList<SensitiveTextWord>>();
            foreach (var line in text.TextBlocks.SelectMany(block => block.Lines))
            {
                var words = new List<SensitiveTextWord>();
                foreach (var element in line.Elements)
                {
                    using var box = element.BoundingBox ?? throw new InvalidDataException("Missing word bounds.");
                    words.Add(new(element.Text, new(box.Left, box.Top, box.Width(), box.Height())));
                }
                if (words.Count > 0) lines.Add(words);
            }
            return new(bitmap.Width, bitmap.Height, lines);
        }
        catch (Xamarin.Google.MLKit.Common.MlKitException ex) { throw new NotSupportedException("Recognition unavailable.", ex); }
        finally { recognizer.Close(); }
    }
}
