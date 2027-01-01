using System.Text.Json;
using TinyClips.Core.Editing;
#if WINDOWS
using Windows.Foundation;
#endif

namespace TinyClips.Core.Tests;

public sealed class SensitiveTextDetectorTests
{
    private sealed record ExpectedMatch(string Kind, string Text);
    private sealed record Fixture(string Text, ExpectedMatch[] Expected);

    [Fact]
    public void SharedPatternCasesReturnExactMatchedValuesInReadingOrder()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ScreenshotFixtures", "sensitive-text-cases.json"));
        var fixtures = JsonSerializer.Deserialize<Fixture[]>(file, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing sensitive text fixtures.");
        foreach (var fixture in fixtures)
        {
            var actual = Detect(fixture.Text).Select(s => new ExpectedMatch(s.Kind, s.Text)).ToArray();
            Assert.True(fixture.Expected.SequenceEqual(actual),
                $"For {fixture.Text}: expected {string.Join(", ", fixture.Expected.AsEnumerable())}; got {string.Join(", ", actual.AsEnumerable())}");
        }
    }

    [Fact]
    public void SplitTokenPunctuationCoversTheWholeValue()
    {
        IReadOnlyList<SensitiveTextWord>[] lines =
        [
            [new("Bearer", new Rect(5, 10, 20, 10)), new("abcdefghijkl", new Rect(30, 10, 28, 10)),
             new("-", new Rect(59, 10, 3, 10)), new("mnopqr", new Rect(63, 10, 18, 10)),
             new("~", new Rect(82, 10, 3, 10)), new("stuvwx", new Rect(86, 10, 18, 10))],
        ];
        var match = Assert.Single(SensitiveTextDetector.Detect(lines, 120, 100, 120, 100,
            TestContext.Current.CancellationToken));
        Assert.Equal("API key or token", match.Kind);
        Assert.Equal("abcdefghijkl-mnopqr~stuvwx", match.Text);
        Assert.Equal(new Rect(28, 8, 78, 14), match.Bounds);
    }

    [Fact]
    public void SpaceSeparatedCardCoversEveryOcrWord()
    {
        IReadOnlyList<SensitiveTextWord>[] lines =
        [
            [new("4111", new Rect(10, 10, 16, 10)), new("1111", new Rect(30, 10, 16, 10)),
             new("1111", new Rect(50, 10, 16, 10)), new("1111", new Rect(70, 10, 16, 10))],
        ];
        var match = Assert.Single(SensitiveTextDetector.Detect(lines, 100, 100, 100, 100,
            TestContext.Current.CancellationToken));
        Assert.Equal("Payment card", match.Kind);
        Assert.Equal(new Rect(8, 8, 80, 14), match.Bounds);
    }

    [Fact]
    public void PhraseFindsOnlyWholeOccurrencesAndMapsOriginalWordSpans()
    {
        IReadOnlyList<SensitiveTextWord>[] lines =
        [
            [new("\U0001f512", new Rect(0, 0, 10, 10)), new("Ann", new Rect(20, 10, 20, 10)), new("Lee,", new Rect(45, 10, 20, 10))],
            [new("ANN\tLEE", new Rect(40, 30, 50, 10)), new("Ann\u00a0 Lee", new Rect(110, 30, 50, 10))],
            [new("Ann, Joann Lee, Ann Leeman, Ann\nLee. a@example.com Ann", new Rect(0, 50, 190, 10))],
            [new("Lee", new Rect(0, 70, 30, 10))],
        ];
        var matches = SensitiveTextDetector.Detect(lines, 200, 100, 400, 300,
            TestContext.Current.CancellationToken, phrase: "  Ann   Lee  ");
        Assert.Equal(new[] { "Ann Lee", "ANN\tLEE", "Ann\u00a0 Lee" }, matches.Select(m => m.Text));
        Assert.Equal(new[] { new Rect(36, 24, 98, 42), new Rect(76, 84, 108, 42), new Rect(216, 84, 108, 42) },
            matches.Select(m => m.Bounds));
        Assert.Throws<ArgumentException>(() => Detect("a@example.com", " \t "));
    }

    [Fact]
    public void PhraseTreatsPunctuationLiterallyAndAllowsOverlappingOccurrences()
    {
        Assert.Equal("ZOË [a+b].", Assert.Single(Detect("éZoë [A+B]. ZOË [a+b]. Zoë ABx", "Zoë [A+B].")).Text);
        Assert.Equal(2, Detect("go go go", "go go").Count);
        Assert.Single(Detect("\U00010400Ann Ann\U00010400 Ann\u0301 \U0001f512Ann", "Ann"));
    }

    [Theory]
    [InlineData("alice+tag@example.co.uk", "Email address")]
    [InlineData("Contact: alice@example.com.", "Email address")]
    [InlineData("+1 (425) 555-0199", "Phone number")]
    [InlineData("(020) 7946 0958", "Phone number")]
    [InlineData("425-555-0199", "Phone number")]
    [InlineData("425.555.0199", "Phone number")]
    [InlineData("555-0199", "Phone number")]
    [InlineData("+123456789012345", "Phone number")]
    [InlineData("192.168.10.1", "IP address")]
    [InlineData("0.0.0.0", "IP address")]
    [InlineData("Server: 192.168.10.1.", "IP address")]
    [InlineData("192.168.10.1:8080", "IP address")]
    [InlineData("IP:192.168.10.1", "IP address")]
    [InlineData("2001:db8::1", "IP address")]
    [InlineData("[::1]", "IP address")]
    [InlineData("::ffff:192.0.2.128", "IP address")]
    [InlineData("2001:db8:0:1:2:3:4:5", "IP address")]
    public void DetectsPracticalPatterns(string text, string kind)
    {
        var match = Assert.Single(Detect(text));
        Assert.Equal(kind, match.Kind);
    }

    [Theory]
    [InlineData("hello world")]
    [InlineData("name@example")]
    [InlineData("example.com")]
    [InlineData("1234567")]
    [InlineData("4255550199")]
    [InlineData("1234567890123456")]
    [InlineData("+1234567890123456")]
    [InlineData("2026-10-30")]
    [InlineData("30-10-2026")]
    [InlineData("1.2.3")]
    [InlineData("123.456.7890.12")]
    [InlineData("123.456.78-90")]
    [InlineData("123.456.78 90")]
    [InlineData("999.168.1.1")]
    [InlineData("192.168.01.1")]
    [InlineData("010.0.0.1")]
    [InlineData("00.0.0.0")]
    [InlineData("192.168.1.1.2")]
    [InlineData("v192.168.1.1")]
    [InlineData("12:34:56")]
    [InlineData("2001:db8:::1")]
    public void RejectsCommonFalsePositives(string text) => Assert.Empty(Detect(text));

    [Theory]
    [InlineData("o'brien@example.com")]
    [InlineData("a!#$%&'*+-/=?^_`{|}~z@example.com")]
    public void PreservesTheEntirePunctuationRichEmailLocalPart(string text)
    {
        var suggestion = Assert.Single(Detect(text));
        Assert.Equal("Email address", suggestion.Kind);
        Assert.Equal(text, suggestion.Text);
    }

    [Fact]
    public void IpAndEmailAreNotAlsoPhones()
    {
        var suggestions = Detect("alice+1234567@example.com 192.168.10.1 +1 425 555 0199");
        Assert.Equal(3, suggestions.Count);
        Assert.Single(suggestions, s => s.Kind == "Phone number");
    }

    [Fact]
    public void MapsWholeOverlappingWordsWithIndependentScaleAndOutwardPadding()
    {
        IReadOnlyList<SensitiveTextWord>[] lines =
        [
            [
                new("Contact", new Rect(0, 0, 30, 10)),
                new("+1", new Rect(40, 20, 10, 10)),
                new("425", new Rect(55, 20, 20, 10)),
                new("555-0199", new Rect(80, 20, 40, 10)),
                new("today", new Rect(130, 20, 30, 10)),
            ],
        ];
        var result = Assert.Single(SensitiveTextDetector.Detect(lines, 200, 100, 1000, 333,
            TestContext.Current.CancellationToken));
        Assert.Equal(new Rect(190, 59, 420, 48), result.Bounds);
        Assert.Equal("+1 425 555-0199", result.Text);
    }

    [Fact]
    public void JoinsSplitAddressPunctuationWithoutJoiningArbitraryWords()
    {
        IReadOnlyList<SensitiveTextWord>[] lines =
        [
            [
                new("alice", new Rect(10, 10, 30, 10)),
                new("@", new Rect(40, 10, 10, 10)),
                new("example", new Rect(50, 10, 40, 10)),
                new(".", new Rect(90, 10, 3, 10)),
                new("com", new Rect(93, 10, 20, 10)),
            ],
        ];
        var result = Assert.Single(SensitiveTextDetector.Detect(lines, 200, 100, 200, 100,
            TestContext.Current.CancellationToken));
        Assert.Equal("alice@example.com", result.Text);
        Assert.Equal(new Rect(8, 8, 107, 14), result.Bounds);
    }

    [Fact]
    public void CoversTheEntireMappedIpv6DottedTailAcrossSplitOcrWords()
    {
        IReadOnlyList<SensitiveTextWord>[] lines =
        [
            [
                new("::ffff:192", new Rect(10, 10, 50, 10)),
                new(".", new Rect(60, 10, 3, 10)),
                new("0", new Rect(63, 10, 7, 10)),
                new(".", new Rect(70, 10, 3, 10)),
                new("2", new Rect(73, 10, 7, 10)),
                new(".", new Rect(80, 10, 3, 10)),
                new("128", new Rect(83, 10, 20, 10)),
            ],
        ];
        var result = Assert.Single(SensitiveTextDetector.Detect(lines, 200, 100, 200, 100,
            TestContext.Current.CancellationToken));
        Assert.Equal("::ffff:192.0.2.128", result.Text);
        Assert.Equal(new Rect(8, 8, 97, 14), result.Bounds);
    }

    [Theory]
    [InlineData("::ffff:192.0.2")]
    [InlineData("::ffff:192.0.2.128.5")]
    public void RejectsIpv6PrefixesOfLongerDottedTails(string text) => Assert.Empty(Detect(text));

    [Fact]
    public void ClampsToImageEdgesAndNeverAppliesDisplayDpi()
    {
        var bounds = SensitiveTextDetector.MapBounds(new Rect(0, 0, 100, 50), 100, 50, 401, 199);
        Assert.Equal(new Rect(0, 0, 401, 199), bounds);
        // Zoom and per-monitor DPI are exclusively the canvas's image-host transform. They must
        // not enter native-pixel OCR geometry or the exported annotation bounds.
        Assert.Equal(bounds, SensitiveTextDetector.CreateRedaction(new("IP address", "::1", bounds)).Bounds);
    }

    [Theory]
    [InlineData(90, 136, 24, 28, 72)]
    [InlineData(-90, 36, 204, 28, 72)]
    [InlineData(180, 136, 204, 48, 42)]
    [InlineData(270, 36, 204, 28, 72)]
    [InlineData(360, 16, 54, 48, 42)]
    [InlineData(45, 67, 0, 52, 72)]
    public void RotatesDeskewedOcrBoundsAroundImageCenterBeforeScaling(
        double angle, double x, double y, double width, double height)
    {
        var bounds = SensitiveTextDetector.MapBounds(new Rect(10, 20, 20, 10),
            100, 100, 200, 300, textAngleDegrees: angle);
        Assert.Equal(new Rect(x, y, width, height), bounds);
    }

    [Fact]
    public void DetectPassesTheOcrTextAngleThroughToSuggestionGeometry()
    {
        var word = new SensitiveTextWord("alice@example.com", new Rect(10, 20, 20, 10));
        var suggestion = Assert.Single(SensitiveTextDetector.Detect(
            new[] { (IReadOnlyList<SensitiveTextWord>)new[] { word } },
            100, 100, 200, 300, TestContext.Current.CancellationToken, textAngleDegrees: 90));
        Assert.Equal(new Rect(136, 24, 28, 72), suggestion.Bounds);
    }

    [Fact]
    public void DetectionDoesNotMutateWordsAndAppliedAnnotationForcesSolidRedaction()
    {
        var bounds = new Rect(20, 10, 100, 12);
        var word = new SensitiveTextWord("alice@example.com", bounds);
        var suggestion = Assert.Single(SensitiveTextDetector.Detect(
            new[] { (IReadOnlyList<SensitiveTextWord>)new[] { word } }, 200, 100, 200, 100,
            TestContext.Current.CancellationToken));
        Assert.Equal(bounds, word.Bounds);
        var annotation = SensitiveTextDetector.CreateRedaction(suggestion);
        var snapshot = annotation.CaptureSnapshot();
        Assert.Equal(EditTool.Redact, snapshot.Tool);
        Assert.Equal(RedactionStyle.Solid, snapshot.RedactStyle);
        Assert.Equal(suggestion.Bounds, snapshot.Bounds);
        Assert.Equal(0, snapshot.Rotation);
    }

    [Fact]
    public void CancellationPublishesNoPartialSuggestions()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SensitiveTextDetector.Detect(
            new[] { (IReadOnlyList<SensitiveTextWord>)new[] { new SensitiveTextWord("a@example.com", new Rect(0, 0, 20, 10)) } },
            100, 100, 100, 100, cancellation.Token));
    }

    private static IReadOnlyList<SensitiveTextSuggestion> Detect(string text, string? phrase = null) =>
        SensitiveTextDetector.Detect(
            new[] { (IReadOnlyList<SensitiveTextWord>)new[] { new SensitiveTextWord(text, new Rect(10, 10, 180, 20)) } },
            200, 100, 200, 100, TestContext.Current.CancellationToken, phrase: phrase);
}
