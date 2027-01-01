using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
#if WINDOWS
using Windows.Foundation;
#endif

namespace TinyClips.Core.Editing;

public sealed record SensitiveTextWord(string Text, Rect Bounds);
public sealed record SensitiveTextSuggestion(string Kind, string Text, Rect Bounds);

/// <summary>Deterministic heuristics over local OCR words. Suggestions are not exhaustive.</summary>
public static partial class SensitiveTextDetector
{
    [System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [System.Text.Json.Serialization.JsonSerializable(typeof(Rule[]))]
    private partial class RuleJson : System.Text.Json.Serialization.JsonSerializerContext;

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    private const string PaymentCard = "Payment card";
    private const string PhoneNumber = "Phone number";
    private const string IpAddress = "IP address";
    private sealed record Rule(string Kind, string Pattern, string? ValueGroup);

    private static readonly Lazy<(Rule Rule, Regex Regex)[]> Rules = new(() =>
    {
        using var resource = typeof(SensitiveTextDetector).Assembly.GetManifestResourceStream(
            "TinyClips.Core.Editing.sensitive-text-patterns.json")
            ?? throw new InvalidOperationException("The shared sensitive text rules are missing.");
        var rules = JsonSerializer.Deserialize(resource, RuleJson.Default.RuleArray)
            ?? throw new InvalidOperationException("The shared sensitive text rules are invalid.");
        return rules.Select(rule => (rule, new Regex(rule.Pattern, RegexOptions.CultureInvariant, Timeout))).ToArray();
    });

    /// <summary>
    /// Match within each OCR line; take whole overlapping word boxes (never estimate character
    /// widths). OCR dimensions may differ independently after downscale rounding. No display DPI
    /// or editor zoom enters this conversion. Outward rounding and padding cover glyph edges.
    /// </summary>
    public static IReadOnlyList<SensitiveTextSuggestion> Detect(
        IEnumerable<IReadOnlyList<SensitiveTextWord>> lines,
        int ocrWidth, int ocrHeight, int imageWidth, int imageHeight,
        CancellationToken cancellationToken = default, double textAngleDegrees = 0, string? phrase = null)
    {
        if (ocrWidth <= 0 || ocrHeight <= 0 || imageWidth <= 0 || imageHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(ocrWidth));
        var query = phrase is null ? null : PhrasePattern(phrase);
        var suggestions = new List<SensitiveTextSuggestion>();
        foreach (var words in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = new StringBuilder();
            var spans = new List<(int Start, int End, Rect Bounds)>();
            string? previous = null;
            for (var i = 0; i < words.Count; i++)
            {
                var word = words[i];
                // OCR sometimes splits address punctuation into separate words. Join only explicit
                // punctuation, not arbitrary neighboring words (which creates false positives).
                var joinsAddress = word.Text is "@" or "." or ":" || previous is "@" or "." or ":" ||
                    word.Text.StartsWith('@') || (previous?.EndsWith('@') ?? false);
                var joinsToken = IsSplitTokenPunctuation(words, i) || IsSplitTokenPunctuation(words, i - 1);
                var joinsPrevious = query is null ? joinsAddress || joinsToken : word.Text is "." or "," or ":" or ";" or "!" or "?";
                if (text.Length > 0 && !joinsPrevious) text.Append(' ');
                var start = text.Length;
                text.Append(word.Text);
                spans.Add((start, text.Length, word.Bounds));
                previous = word.Text;
            }
            var line = text.ToString();
            var occupied = new List<(int Start, int End)>();
            var lineSuggestions = new List<(int Start, SensitiveTextSuggestion Suggestion)>();
            if (query is not null)
                Add(query, "Name or phrase", "1");
            else
            {
                foreach (var (rule, regex) in Rules.Value)
                    Add(regex, rule.Kind, rule.ValueGroup);
            }
            suggestions.AddRange(lineSuggestions.OrderBy(s => s.Start).Select(s => s.Suggestion));

            void Add(Regex pattern, string kind, string? valueGroup)
            {
                foreach (Match result in pattern.Matches(line))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var match = valueGroup is null ? result : result.Groups[valueGroup];
                    var start = match.Index;
                    var end = start + match.Length;
                    if (!match.Success || (query is not null && (IsWordAt(line, start - 1) || IsWordAt(line, end))))
                        continue;
                    if (kind == PaymentCard && !PassesLuhn(match.Value)) continue;
                    if (kind == IpAddress && !IsIpAddress(match.Value)) continue;
                    if (kind == PhoneNumber && !IsPhone(match.Value)) continue;
                    if (occupied.Any(s => s.Start < end && s.End > start)) continue;
                    var boxes = spans.Where(s => s.Start < end && s.End > start)
                        .Select(s => s.Bounds).ToArray();
                    if (boxes.Length == 0) continue;
                    var left = boxes.Min(b => b.X);
                    var top = boxes.Min(b => b.Y);
                    var right = boxes.Max(b => b.Right);
                    var bottom = boxes.Max(b => b.Bottom);
                    var bounds = MapBounds(new Rect(left, top, right - left, bottom - top),
                        ocrWidth, ocrHeight, imageWidth, imageHeight, textAngleDegrees);
                    if (bounds.Width < 1 || bounds.Height < 1) continue;
                    if (query is null) occupied.Add((start, end));
                    lineSuggestions.Add((start, new(kind, match.Value, bounds)));
                }
            }
        }
        return suggestions;
    }

    private static bool IsSplitTokenPunctuation(IReadOnlyList<SensitiveTextWord> words, int index)
    {
        if (index < 1 || index >= words.Count - 1 || words[index].Text is not ("-" or "~")) return false;
        var left = words[index - 1].Text;
        var right = words[index + 1].Text;
        return left.Length > 0 && right.Length > 0 &&
            char.IsAsciiLetterOrDigit(left[^1]) && char.IsAsciiLetterOrDigit(right[0]) &&
            (left.Any(char.IsAsciiLetter) || right.Any(char.IsAsciiLetter));
    }

    private static bool PassesLuhn(string value)
    {
        var digits = value.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        if (digits.Length == 0 || digits.All(d => d == digits[0])) return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[digits.Length - 1 - i] * (i % 2 == 0 ? 1 : 2);
            sum += digit > 9 ? digit - 9 : digit;
        }
        return sum % 10 == 0;
    }

    private static bool IsIpAddress(string value)
    {
        if (!IPAddress.TryParse(value, out var address)) return false;
        if (!value.Contains('.')) return address.AddressFamily == AddressFamily.InterNetworkV6;
        var parts = value[(value.LastIndexOf(':') + 1)..].Split('.');
        return parts.Length == 4 && parts.All(part => part.Length == 1 || part[0] != '0');
    }

    private static bool IsPhone(string value)
    {
        if (value.Count(char.IsAsciiDigit) is < 7 or > 15 ||
            !value.Any(c => "+() .-".Contains(c)) ||
            value.Count(c => c == '(') != value.Count(c => c == ')')) return false;
        return !value.Contains('.') || (value.All(c => c == '.' || char.IsAsciiDigit(c)) &&
            value.Split('.').Select(part => part.Length).SequenceEqual([3, 3, 4]));
    }

    private static Regex PhrasePattern(string phrase)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phrase);
        var words = phrase.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var literal = string.Join(@"[\p{Zs}\t]+", words.Select(Regex.Escape));
        // Capture overlapping occurrences without putting the phrase in the static regex cache.
        return new Regex($"(?=({literal}))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    }

    // Regex character classes see UTF-16 code units. Check the whole scalar on either boundary.
    private static bool IsWordAt(string text, int index)
    {
        if (index < 0 || index >= text.Length) return false;
        if (index > 0 && char.IsSurrogatePair(text, index - 1)) index--;
        return char.IsLetter(text, index) || char.IsNumber(text, index)
            || char.GetUnicodeCategory(text, index) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.ConnectorPunctuation;
    }

    public static Rect MapBounds(Rect bounds, int ocrWidth, int ocrHeight, int imageWidth, int imageHeight,
        double textAngleDegrees = 0)
    {
        if (ocrWidth <= 0 || ocrHeight <= 0 || imageWidth <= 0 || imageHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(ocrWidth));
        if (!double.IsFinite(textAngleDegrees)) throw new ArgumentOutOfRangeException(nameof(textAngleDegrees));
        if (textAngleDegrees != 0)
        {
            // Windows OCR boxes are deskewed. TextAngle rotates them clockwise about the OCR
            // image center (not the word center) to overlay the original image correctly.
            var radians = textAngleDegrees * Math.PI / 180;
            // Exact cardinal rotations must not gain a pixel from sin/cos residuals before
            // outward rounding. Leave genuinely non-cardinal angles conservative and unchanged.
            var (cosine, sine) = (textAngleDegrees % 360) switch
            {
                0 => (1d, 0d),
                90 or -270 => (0d, 1d),
                180 or -180 => (-1d, 0d),
                270 or -90 => (0d, -1d),
                _ => (Math.Cos(radians), Math.Sin(radians)),
            };
            var centerX = ocrWidth / 2.0;
            var centerY = ocrHeight / 2.0;
            var corners = new[]
            {
                Rotate(bounds.X, bounds.Y), Rotate(bounds.Right, bounds.Y),
                Rotate(bounds.X, bounds.Bottom), Rotate(bounds.Right, bounds.Bottom),
            };
            var x = corners.Min(p => p.X);
            var y = corners.Min(p => p.Y);
            bounds = new Rect(x, y, corners.Max(p => p.X) - x, corners.Max(p => p.Y) - y);

            Point Rotate(double x, double y) => new(
                centerX + (x - centerX) * cosine - (y - centerY) * sine,
                centerY + (x - centerX) * sine + (y - centerY) * cosine);
        }
        var sx = (double)imageWidth / ocrWidth;
        var sy = (double)imageHeight / ocrHeight;
        var left = Math.Clamp(Math.Floor((bounds.X - 2) * sx), 0, imageWidth);
        var top = Math.Clamp(Math.Floor((bounds.Y - 2) * sy), 0, imageHeight);
        var right = Math.Clamp(Math.Ceiling((bounds.Right + 2) * sx), left, imageWidth);
        var bottom = Math.Clamp(Math.Ceiling((bounds.Bottom + 2) * sy), top, imageHeight);
        return new Rect(left, top, right - left, bottom - top);
    }

    /// <summary>Use the editor's existing solid, opaque black rendering path, not blur defaults.</summary>
    public static ScreenshotAnnotation CreateRedaction(SensitiveTextSuggestion suggestion) => new()
    {
        Tool = EditTool.Redact,
        Bounds = suggestion.Bounds,
        RedactStyle = RedactionStyle.Solid,
    };
}
