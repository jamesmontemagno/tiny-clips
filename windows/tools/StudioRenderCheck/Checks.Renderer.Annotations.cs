using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Tools.StudioRenderCheck;

/// <summary>Arrows, callouts and text boxes (section 6.10 of the format), read back from the pixels.</summary>
internal static partial class RendererChecks
{
    private const double AnnotationColorTolerance = 2;

    private static StudioProject WithAnnotations(StudioProject project, params StudioAnnotation[] annotations) =>
        project with { Overlays = project.Overlays with { Annotations = annotations } };

    private static void ExpectColor(CheckContext context, Picture picture, double x, double y, string hex, string what)
    {
        var actual = picture.Pixel((int)Math.Floor(x), (int)Math.Floor(y));
        context.Expect(actual.Distance(Rgb.FromHex(hex)) <= AnnotationColorTolerance, $"{what}: {actual} at ({x:0.#}, {y:0.#}), expected {hex}");
    }

    private static void ExpectUnchanged(CheckContext context, Picture picture, Picture plain, double x, double y, string what)
    {
        var (px, py) = ((int)Math.Floor(x), (int)Math.Floor(y));
        context.Expect(picture.Pixel(px, py).Distance(plain.Pixel(px, py)) <= AnnotationColorTolerance, $"{what}: the picture changed at ({x:0.#}, {y:0.#})");
    }

    private static void AnnotationGradients(CheckContext context, RenderBench bench)
    {
        // 1920 × 1080. Deliberately conflicting solid and style. Rotation turns the horizontal
        // stroke vertical, and the vertical fill runs from the right side to the left.
        var project = bench.Base(StudioLayout.Screen);
        var shape = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Rectangle, Attach = StudioAnnotationAttach.Frame,
            Start = 0, End = 9, X = 0.5, Y = 0.5, Width = 0.2, Height = 0.2, Rotation = 90,
            Fill = "#00FF00", Style = StudioAnnotationStyle.Berry, StrokeGradient = new("#FF0000", "#0000FF", 0),
            ShapeFill = "#0000FF", FillGradient = new("#00FF00", "#000000", 90), ShapeFillOpacity = 1,
        };
        foreach (var kind in new[] { StudioAnnotationKinds.Rectangle, StudioAnnotationKinds.Ellipse, StudioAnnotationKinds.Diamond })
        {
            var scene = WithAnnotations(project, shape with { Kind = kind });
            var preview = bench.Render(scene, time: 1, quality: StudioRenderQuality.Preview);
            var export = bench.Render(scene, time: 1, quality: StudioRenderQuality.Export);
            context.Expect(preview.Pixel(960, 348).R > 230 && preview.Pixel(960, 732).B > 230, kind + " rotated stroke");
            context.Expect(preview.Pixel(1040, 540).G > preview.Pixel(880, 540).G + 110, kind + " rotated fill");
            foreach (var (x, y) in new[] { (960, 348), (960, 732), (1040, 540), (880, 540) })
                ExpectUnchanged(context, export, preview, x, y, kind + " preview/export paint");
        }

        foreach (var kind in new[] { StudioAnnotationKinds.Line, StudioAnnotationKinds.Arrow })
        {
            var level = new StudioAnnotation
            {
                Kind = kind, Attach = StudioAnnotationAttach.Frame, Start = 0, End = 9,
                X = 0.5, Y = 0.5, OffsetX = 0.2, OffsetY = 0, StrokeGradient = new("#FF0000", "#0000FF"),
            };
            var auto = bench.Render(WithAnnotations(project, level), time: 1);
            context.Expect(auto.Pixel(1165, 540).R > auto.Pixel(980, 540).R + 110, kind + " Auto follows tail to tip");
            var across = bench.Render(WithAnnotations(project, level with { StrokeGradient = new("#FF0000", "#0000FF", 90) }), time: 1);
            context.Expect(across.Pixel(1060, 537).R > across.Pixel(1060, 542).R + 50, kind + " vertical gradient across thickness");
        }
    }

    private static void AnnotationMagnify(CheckContext context, RenderBench bench)
    {
        const int width = 1280, height = 720;
        var project = bench.Base(StudioLayout.Screen) with { Canvas = new StudioCanvas { Padding = 0 } };
        var lens = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Magnify, Attach = StudioAnnotationAttach.Frame,
            X = 400d / width, Y = 300d / height, Start = 1, End = 3,
        };
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4) pixels[i] = pixels[i + 3] = 255;
        using var empty = bench.Texture(pixels, width, height);
        for (var y = 323; y < 328; y++)
        {
            for (var x = 418; x < 423; x++)
            {
                var i = (y * width + x) * 4;
                pixels[i] = 0;
                pixels[i + 2] = 255;
            }
        }
        using var marker = bench.Texture(pixels, width, height);
        Picture Render(StudioAnnotation[] items, double time = 1, bool marked = true, StudioRenderQuality quality = StudioRenderQuality.Preview) =>
            bench.Render(WithAnnotations(project, items), width, height, time, quality: quality,
                screen: new StudioGpuVideoFrame(marked ? marker : empty, 0, width, height));

        var first = Render([lens]);
        ExpectColor(context, first, 440, 350, "#FF0000", "twice the offset from the center");
        ExpectColor(context, Render([lens], 2, marked: false), 440, 350, "#0000FF", "fresh frame");
        ExpectColor(context, Render([lens], 3), 440, 350, "#0000FF", "exclusive end");
        var plain = Render([lens with { GlassOptics = false }], quality: StudioRenderQuality.Export);
        ExpectUnchanged(context, plain, first, 440, 350, "same sharp center after seeking back");
        context.Expect(plain.Pixel(506, 300).Distance(first.Pixel(506, 300)) > 10, "glass changes the rim");
        ExpectColor(context, Render([lens, lens with { Zoom = 1 }]), 440, 350, "#0000FF", "lenses do not sample each other");

        var mask = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Redact, Attach = StudioAnnotationAttach.Frame, End = 2,
            X = 410d / width, Y = 315d / height, Width = 44d / width, Height = 8d / height, Rotation = 45,
        };
        foreach (var style in Enum.GetValues<StudioRedactStyle>())
        {
            mask = mask with { RedactStyle = style };
            // The lens enlarges the redaction as drawn: never the red marker it hides, and never a black stand-in for blur or pixelate.
            var redacted = Render([mask]).Pixel(420, 325);
            if (style != StudioRedactStyle.Solid) context.Expect(redacted.Distance(new Rgb(0, 0, 0)) > 60, $"{style} is not black ({redacted})");
            foreach (var (items, quality, label) in new[]
            {
                (new[] { lens, mask }, StudioRenderQuality.Preview, "over the lens"),
                (new[] { mask, lens }, StudioRenderQuality.Export, "before the lens"),
            })
            {
                var got = Render(items, quality: quality).Pixel(440, 350);
                context.Expect(got.Distance(redacted) < 30, $"{style} {label}: lens shows {got}, expected the redacted {redacted}");
                if (style == StudioRedactStyle.Blur)
                    context.Expect(got.Distance(new Rgb(255, 0, 0)) > 60, $"{style} {label}: lens shows the hidden marker ({got})");
            }
        }
        ExpectColor(context, Render([lens, mask], 2), 440, 350, "#FF0000", "expired mask");

        var protectedFrame = Render([lens, mask with { RedactStyle = StudioRedactStyle.Solid, Fill = "#000000" }]);
        ExpectColor(context, protectedFrame, 440, 361, "#000000", "the lens cannot sample through an antialiased rotated edge");

        var spotlight = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Spotlight, Attach = StudioAnnotationAttach.Frame, End = 2,
            X = 0.15, Y = 0.15, Width = 0.1, Height = 0.1, SpotlightOpacity = 1,
        };
        mask = mask with { RedactStyle = StudioRedactStyle.Blur };
        var untinted = Render([lens, mask]);
        var withSpotlight = Render([lens, mask, spotlight]);
        ExpectColor(context, withSpotlight, 600, 350, "#000000", "spotlight dims the picture outside the lens");
        ExpectUnchanged(context, withSpotlight, untinted, 440, 350, "lens samples the redacted picture without spotlight tint");
    }

    /// <summary>A frame arrow: where section 6.10 says, only while it lasts, and over the camera.</summary>
    private static void AnnotationArrow(CheckContext context, RenderBench bench)
    {
        var bubble = StudioLayoutResolver.Resolve(bench.Base(), 0, 1920, 1080).Camera!.Value.Rect;
        var (centerX, centerY) = (bubble.X + (bubble.Width / 2), bubble.Y + (bubble.Height / 2));

        // A level arrow pointing left at the middle of the camera bubble, its tail further right.
        var project = WithAnnotations(bench.Base(), new StudioAnnotation
        {
            Attach = StudioAnnotationAttach.Frame,
            Start = 1,
            End = 2,
            X = centerX / 1920,
            Y = centerY / 1080,
            OffsetX = 0.1,
            OffsetY = 0,
            Style = StudioAnnotationStyle.Blue,
        });
        const string Fill = "#0A84FF";
        var stroke = 1080 * 0.009;
        var head = stroke * 3.2;
        var plain = bench.Render(bench.Base(), time: 1.5);
        var shown = bench.Render(project, time: 1.5);

        ExpectColor(context, shown, centerX + (head * 0.6), centerY, Fill, "the head, over the camera");
        ExpectColor(context, shown, centerX + head + 30, centerY, Fill, "the shaft");
        ExpectUnchanged(context, shown, plain, centerX + head + 30, centerY + stroke + 3, "beside the shaft");
        ExpectUnchanged(context, shown, plain, centerX - 6, centerY, "past the tip");
        ExpectUnchanged(context, bench.Render(project, time: 0.5), plain, centerX + head + 30, centerY, "before its start");
        ExpectUnchanged(context, bench.Render(project, time: 2), plain, centerX + head + 30, centerY, "at its end");

        // An arrow no longer than its head is that head alone: nothing behind its base.
        var shortArrow = WithAnnotations(bench.Base(), new StudioAnnotation
        {
            Attach = StudioAnnotationAttach.Frame,
            Start = 1,
            End = 2,
            X = centerX / 1920,
            Y = centerY / 1080,
            OffsetX = 0.02,
            OffsetY = 0,
            Style = StudioAnnotationStyle.Blue,
        });
        var reach = 1080 * 0.02;
        var shown2 = bench.Render(shortArrow, time: 1.5);
        ExpectColor(context, shown2, centerX + (reach * 0.7), centerY, Fill, "the head of a short arrow");
        ExpectUnchanged(context, shown2, plain, centerX + reach + 3, centerY, "behind a short arrow's head");
    }

    /// <summary>A screen arrow keeps to its place in the recording through a zoom, at the same size, and goes when that place does.</summary>
    private static void AnnotationFollowsZoom(CheckContext context, RenderBench bench)
    {
        var zoom = new StudioZoom { Start = 5, End = 15, Scale = 2, Focus = new StudioZoomFocus { X = 0.5, Y = 0.5 }, EaseIn = 0, EaseOut = 0 };
        var baseProject = bench.Base(StudioLayout.Screen) with { Zooms = [zoom] };
        var inView = WithAnnotations(baseProject, new StudioAnnotation { Start = 0, End = 20, X = 0.4, Y = 0.5, OffsetX = -0.1, OffsetY = 0, Style = StudioAnnotationStyle.White });
        var outOfView = WithAnnotations(baseProject, new StudioAnnotation { Start = 0, End = 20, X = 0.2, Y = 0.5, OffsetX = 0.25, OffsetY = 0, Style = StudioAnnotationStyle.White });
        const string Fill = "#FFFFFF";

        foreach (var time in new[] { 1.0, 10.0 })
        {
            var frame = StudioLayoutResolver.Resolve(baseProject, time, 1920, 1080);
            var screen = frame.Screen!.Value;
            var x = screen.Rect.X + ((0.4 - screen.Source.X) / screen.Source.Width * screen.Rect.Width);
            var y = screen.Rect.Y + ((0.5 - screen.Source.Y) / screen.Source.Height * screen.Rect.Height);
            var picture = bench.Render(inView, time: time);

            // The tail reaches left from the tip; the same distance in pixels however far it is zoomed.
            ExpectColor(context, picture, x - (1080 * 0.1) + 10, y, Fill, $"the shaft at {time} s");
            ExpectColor(context, picture, x - 12, y, Fill, $"the head at {time} s");
        }

        // Drawn while its point is in view, and were it drawn at 10 s its shaft would cross the
        // row looked at below: its tip would be at x = -54 and its tail at x = 216.
        ExpectColor(context, bench.Render(outOfView, time: 1), 600, 540, Fill, "the arrow while its point is in view");

        var plain = bench.Render(baseProject, time: 10);
        var zoomed = bench.Render(outOfView, time: 10);
        for (var x = 100; x < 1820; x += 40)
        {
            ExpectUnchanged(context, zoomed, plain, x, 540, "an arrow whose point is out of view");
        }
    }

    /// <summary>
    /// An oval is the ellipse that holds the callout's text, with a tail; a thought bubble is a cloud with a
    /// trail of dots toward the tip. Both keep the box's colors and text, and both keep their size and place through a zoom.
    /// </summary>
    private static void AnnotationCalloutShapes(CheckContext context, RenderBench bench)
    {
        const string Fill = "#FFD60A";
        var yellow = Rgb.FromHex(Fill);
        var baseProject = bench.Base(StudioLayout.Screen);
        var plain = bench.Render(baseProject, time: 1);
        var callout = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Callout, Attach = StudioAnnotationAttach.Frame, Start = 0, End = 9,
            X = 0.5, Y = 0.25, OffsetX = 0, OffsetY = 0.25, Text = "IIIII IIIII IIIII", Style = StudioAnnotationStyle.Yellow,
        };
        const int CenterY = 540;

        static bool IsFill(Picture picture, Rgb fill, int x, int y) => picture.Pixel(x, y).Distance(fill) <= 12;

        static (int Left, int Right) Across(Picture picture, Rgb fill, int y)
        {
            int left = -1, right = -1;
            for (var x = 300; x < 1620; x++)
            {
                if (IsFill(picture, fill, x, y))
                {
                    left = left < 0 ? x : left;
                    right = x;
                }
            }

            return (left, right);
        }

        static int Runs(Picture picture, Rgb fill, int x, int from, int to)
        {
            var runs = 0;
            var inside = false;
            for (var y = from; y < to; y++)
            {
                var now = IsFill(picture, fill, x, y);
                runs += now && !inside ? 1 : 0;
                inside = now;
            }

            return runs;
        }

        var shapes = new Dictionary<StudioCalloutShape, (Picture Picture, int Left, int Right, int HalfHeight)>();
        foreach (var shape in Enum.GetValues<StudioCalloutShape>())
        {
            var picture = bench.Render(WithAnnotations(baseProject, callout with { CalloutShape = shape }), time: 1);
            picture.SavePng(Path.Combine(context.Folder(), $"callout-{shape.ToString().ToLowerInvariant()}.png"));
            var (left, right) = Across(picture, yellow, CenterY);
            var bottom = CenterY;
            for (var x = left; x <= right; x += 4)
            {
                for (var y = 800; y > bottom; y--)
                {
                    if (IsFill(picture, yellow, x, y))
                    {
                        bottom = y;
                        break;
                    }
                }
            }

            shapes[shape] = (picture, left, right, bottom - CenterY);
        }

        var rectangle = shapes[StudioCalloutShape.Rectangle];
        var oval = shapes[StudioCalloutShape.Oval];
        var thought = shapes[StudioCalloutShape.Thought];
        double Wide(StudioCalloutShape shape) => (double)(shapes[shape].Right - shapes[shape].Left) / (rectangle.Right - rectangle.Left);
        double Tall(StudioCalloutShape shape) => (double)shapes[shape].HalfHeight / rectangle.HalfHeight;
        context.Expect(rectangle.Left > 0 && rectangle.HalfHeight > 20, $"the rectangle callout was not found: {rectangle.Left}..{rectangle.Right}, half height {rectangle.HalfHeight}");

        // The box that holds the text is 1/sqrt(2) of the oval's width and 0.56 of the thought bubble's, both ways.
        context.Expect(Math.Abs(Wide(StudioCalloutShape.Oval) - Math.Sqrt(2)) < 0.06 && Math.Abs(Tall(StudioCalloutShape.Oval) - Math.Sqrt(2)) < 0.08,
            $"the oval is {Wide(StudioCalloutShape.Oval):0.00} as wide and {Tall(StudioCalloutShape.Oval):0.00} as tall as the rectangle, expected 1.41");
        context.Expect(Wide(StudioCalloutShape.Thought) is > 1.6 and < 1.95 && Tall(StudioCalloutShape.Thought) is > 1.6 and < 1.95,
            $"the thought bubble is {Wide(StudioCalloutShape.Thought):0.00} as wide and {Tall(StudioCalloutShape.Thought):0.00} as tall as the rectangle, expected about 1.79");

        // An ellipse has no corners, and a rectangle's box does; the oval is full through the middle and has its text.
        var (corner, inside) = ((oval.Left + 4, CenterY - oval.HalfHeight + 4), (960 + (int)(0.6 * (oval.Right - oval.Left) / 2), CenterY + (int)(0.6 * oval.HalfHeight)));
        ExpectUnchanged(context, oval.Picture, plain, corner.Item1, corner.Item2, "the corner of the oval's box");
        ExpectColor(context, oval.Picture, inside.Item1, inside.Item2, Fill, "inside the oval, below its text");
        ExpectColor(context, rectangle.Picture, rectangle.Left + 6, CenterY - rectangle.HalfHeight + 8, Fill, "the corner of the rectangle's box");
        foreach (var (shape, found) in shapes)
        {
            var dark = 0;
            for (var x = found.Left; x < found.Right; x++)
            {
                dark += found.Picture.Pixel(x, CenterY).Distance(Rgb.FromHex("#1C1C1E")) <= 60 ? 1 : 0;
            }

            context.Expect(dark > 20, $"the {shape} callout's text was not drawn in its color: {dark} dark pixels across it");
        }

        // The oval's tail is one piece up to the tip; the thought bubble's is a trail of dots, each apart from the next.
        // Looked at from the tip down to the top of the tallest of the three bodies, which is about 90 px above its middle.
        var tails = new Dictionary<StudioCalloutShape, int>();
        foreach (var (shape, found) in shapes)
        {
            tails[shape] = Runs(found.Picture, yellow, 960, 268, CenterY - 90);
        }

        context.Expect(tails[StudioCalloutShape.Rectangle] == 1 && tails[StudioCalloutShape.Oval] == 1 && tails[StudioCalloutShape.Thought] == 3,
            $"the tails are made of {tails[StudioCalloutShape.Rectangle]} piece for a rectangle, {tails[StudioCalloutShape.Oval]} for an oval and {tails[StudioCalloutShape.Thought]} dots for a thought bubble, expected 1, 1 and 3");

        // Turned a quarter, the oval's long side is up and down; the picture beyond it does not change.
        var turned = bench.Render(WithAnnotations(baseProject, callout with { CalloutShape = StudioCalloutShape.Oval, Rotation = 90 }), time: 1);
        turned.SavePng(Path.Combine(context.Folder(), "callout-oval-turned.png"));
        var (turnedLeft, turnedRight) = Across(turned, yellow, CenterY);
        context.Expect(turnedLeft < 0 || (turnedRight - turnedLeft) < (oval.Right - oval.Left) * 0.8, $"a turned oval is still {turnedRight - turnedLeft} px wide at its middle, from {oval.Right - oval.Left}");

        // On a zoom the tip stays where it is in the recording and the bubble keeps its size.
        var zoom = new StudioZoom { Start = 5, End = 15, Scale = 2, Focus = new StudioZoomFocus { X = 0.5, Y = 0.5 }, EaseIn = 0, EaseOut = 0 };
        var zoomable = baseProject with { Zooms = [zoom] };
        foreach (var shape in new[] { StudioCalloutShape.Oval, StudioCalloutShape.Thought })
        {
            var attached = callout with { Attach = StudioAnnotationAttach.Screen, End = 20, X = 0.4, Y = 0.3, OffsetX = 0, OffsetY = 0.2, CalloutShape = shape };
            var widths = new List<int>();
            foreach (var time in new[] { 1.0, 10.0 })
            {
                var frame = StudioLayoutResolver.Resolve(zoomable, time, 1920, 1080);
                var screen = frame.Screen!.Value;
                var x = screen.Rect.X + ((0.4 - screen.Source.X) / screen.Source.Width * screen.Rect.Width);
                var y = screen.Rect.Y + ((0.3 - screen.Source.Y) / screen.Source.Height * screen.Rect.Height) + (0.2 * 1080);
                var picture = bench.Render(WithAnnotations(zoomable, attached), time: time);
                picture.SavePng(Path.Combine(context.Folder(), $"callout-{shape.ToString().ToLowerInvariant()}-zoom-{time:0}.png"));
                var (left, right) = Across(picture, yellow, (int)Math.Round(y));
                context.Expect(left > 0 && Math.Abs(((left + right) / 2.0) - x) < 4, $"the {shape} at {time} s is {left}..{right}, expected centered on x {x:0.#}");
                widths.Add(right - left);
            }

            context.Expect(Math.Abs(widths[0] - widths[1]) <= 3, $"the {shape} is {widths[0]} px wide unzoomed and {widths[1]} px zoomed, expected the same");
        }
    }

    /// <summary>A callout's box, pointer and text; a text box; and that the later of two is on top.</summary>
    private static void AnnotationBoxes(CheckContext context, RenderBench bench)
    {
        var baseProject = bench.Base(StudioLayout.Screen);
        var plain = bench.Render(baseProject, time: 1);
        var callout = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Callout,
            Attach = StudioAnnotationAttach.Frame,
            Start = 0,
            End = 9,
            X = 0.5,
            Y = 0.25,
            OffsetX = 0,
            OffsetY = 0.25,
            Text = "IIIII IIIII IIIII",
            Style = StudioAnnotationStyle.Yellow,
        };
        var picture = bench.Render(WithAnnotations(baseProject, callout), time: 1);
        var font = 1080 * 0.036;
        var boxCenterY = 270 + (1080 * 0.25);

        // Under the pointer's base and over the box's padding: the fill, whatever the font's metrics.
        ExpectColor(context, picture, 960, 270 + 100, "#FFD60A", "the pointer");
        var above = boxCenterY - font;
        ExpectColor(context, picture, 960, above - 2, "#FFD60A", "the top of the box");

        var dark = 0;
        for (var x = 760; x < 1160; x++)
        {
            if (picture.Pixel(x, (int)boxCenterY).Distance(Rgb.FromHex("#1C1C1E")) <= 60)
            {
                dark++;
            }
        }

        context.Expect(dark > 20, $"the text was not drawn in its color: {dark} dark pixels across the box");
        ExpectUnchanged(context, picture, plain, 960, 240, "past the pointer's tip");

        // Two boxes at one place: the last in the list hides the first.
        var first = new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Attach = StudioAnnotationAttach.Frame, Start = 0, End = 9, X = 0.5, Y = 0.5, Text = "IIIIIIII", Style = StudioAnnotationStyle.Red };
        var last = first with { Style = StudioAnnotationStyle.Blue };
        var stacked = bench.Render(WithAnnotations(baseProject, first, last), time: 1);
        var edge = 540 - (font * 0.6) - (font * 0.45) + 2;
        ExpectColor(context, stacked, 960, edge + 4, "#0A84FF", "the last of two on top");

        // A text box's fill opacity lets the picture through its box; at 0 only its text is drawn.
        var seeThrough = first with { Fill = "#FFFFFF", TextColor = "#1C1C1E", FillOpacity = 0.4 };
        var translucent = bench.Render(WithAnnotations(baseProject, seeThrough), time: 1);
        var under = plain.Pixel(960, (int)(edge + 4));
        var wanted = new Rgb(under.R + ((255 - under.R) * 0.4), under.G + ((255 - under.G) * 0.4), under.B + ((255 - under.B) * 0.4));
        var blended = translucent.Pixel(960, (int)(edge + 4));
        context.Expect(blended.Distance(wanted) <= 4, $"a text box at fill opacity 0.4: {blended}, expected {wanted} over {under}");
        var clear = bench.Render(WithAnnotations(baseProject, seeThrough with { FillOpacity = 0 }), time: 1);
        ExpectUnchanged(context, clear, plain, 960, edge + 4, "a text box at fill opacity 0");
        var ink = 0;
        for (var x = 760; x < 1160; x++)
        {
            if (clear.Pixel(x, 540).Distance(plain.Pixel(x, 540)) > 60)
            {
                ink++;
            }
        }

        context.Expect(ink > 20, $"the text of a clear text box was not drawn: {ink} changed pixels across it");

        // A kind from a later version draws nothing, and neither does a box with nothing to say.
        var nothing = bench.Render(WithAnnotations(baseProject, first with { Kind = "highlight" }, first with { Text = "   " }), time: 1);
        ExpectUnchanged(context, nothing, plain, 960, edge + 4, "a later kind and an empty box");

        // On the shaft of the arrow a later kind would be if it were read as the default.
        ExpectUnchanged(context, nothing, plain, 895, 605, "a later kind drawn as an arrow");
    }

    /// <summary>A screen annotation fades with a screen that is fading, and a frame annotation does not.</summary>
    private static void AnnotationFades(CheckContext context, RenderBench bench)
    {
        var scenes = new[]
        {
            new StudioScene { Start = 0, Layout = StudioLayout.Screen },
            new StudioScene { Start = 5, Layout = StudioLayout.Camera, Transition = new StudioTransition { Kind = StudioTransitionKind.Morph, Duration = 1 } },
        };
        var baseProject = bench.Base(StudioLayout.Screen) with { Scenes = scenes };
        var frame = StudioLayoutResolver.Resolve(baseProject, 5.5, 1920, 1080);
        if (!context.Expect(frame.Screen is { Opacity: > 0 and < 1 }, "the scene change did not fade the screen"))
        {
            return;
        }

        var screen = frame.Screen!.Value;
        var x = screen.Rect.X + (0.5 * screen.Rect.Width);
        var y = screen.Rect.Y + (0.5 * screen.Rect.Height);
        var attached = new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Start = 0, End = 9, X = 0.5, Y = 0.5, Text = "IIIIIIII", Style = StudioAnnotationStyle.White };
        var font = 1080 * 0.036;
        var sampleY = y - (font * 0.6) - (font * 0.45) + 4;
        var plain = bench.Render(baseProject, time: 5.5);
        var faded = bench.Render(WithAnnotations(baseProject, attached), time: 5.5);
        var fixedBox = bench.Render(WithAnnotations(baseProject, attached with { Attach = StudioAnnotationAttach.Frame, X = x / 1920, Y = y / 1080 }), time: 5.5);

        var under = plain.Pixel((int)x, (int)sampleY);
        var mixed = faded.Pixel((int)x, (int)sampleY);
        var opacity = screen.Opacity;
        var wanted = new Rgb(under.R + ((255 - under.R) * opacity), under.G + ((255 - under.G) * opacity), under.B + ((255 - under.B) * opacity));
        context.Expect(mixed.Distance(wanted) <= 4, $"a screen annotation at opacity {opacity:0.###}: {mixed}, expected {wanted}");
        ExpectColor(context, fixedBox, x, sampleY, "#FFFFFF", "a frame annotation stays whole");

        var lens = attached with { Kind = StudioAnnotationKinds.Magnify };
        var fadingLens = bench.Render(WithAnnotations(baseProject, lens), time: 5.5);
        var fullLens = bench.Render(WithAnnotations(baseProject, lens with { Attach = StudioAnnotationAttach.Frame, X = x / 1920, Y = y / 1080 }), time: 5.5);
        for (var dx = -165; dx <= 165; dx += 5)
        {
            var px = (int)x + dx;
            var py = (int)y;
            var expected = plain.Pixel(px, py).Mix(fullLens.Pixel(px, py), opacity);
            context.Expect(fadingLens.Pixel(px, py).Distance(expected) <= 2, $"lens fades with the screen at {px},{py}");
        }
    }

    /// <summary>
    /// A rectangle's fill and outline, and redactions over it: a blur smooths the hard edge it
    /// covers, a pixelation makes square cells of one color each, a solid one is its color, and
    /// none of them changes anything outside its area.
    /// </summary>
    private static void AnnotationAreas(CheckContext context, RenderBench bench)
    {
        var baseProject = bench.Base(StudioLayout.Screen);

        // A white rectangle with a blue outline whose right edge, at x = 960, runs through the redactions.
        var rectangle = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Rectangle,
            Attach = StudioAnnotationAttach.Frame,
            Start = 0,
            End = 9,
            X = 0.4,
            Y = 0.5,
            Width = 0.2,
            Height = 0.3,
            ShapeFill = "#FFFFFF",
            ShapeFillOpacity = 1,
            Style = StudioAnnotationStyle.Blue,
        };
        var under = WithAnnotations(baseProject, rectangle);
        var plain = bench.Render(under, time: 1);
        ExpectColor(context, plain, 576, 540, "#0A84FF", "a rectangle's outline");
        ExpectColor(context, plain, 660, 540, "#FFFFFF", "a rectangle's fill");

        var redaction = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Redact,
            Attach = StudioAnnotationAttach.Frame,
            Start = 0,
            End = 9,
            X = 0.5,
            Y = 0.5,
            Width = 0.2,
            Height = 0.2,
            RedactLevel = StudioRedactLevel.Heavy,
        };
        const int Left = 768, Top = 432, Right = 1152, Bottom = 648;
        var plainJump = LargestStep(plain, Left + 4, Right - 4, 540);
        context.Expect(plainJump >= 60, $"the edge under the redactions is not sharp enough to check: {plainJump:0.#}");

        var blurred = bench.Render(WithAnnotations(baseProject, rectangle, redaction), time: 1);
        var blurredJump = LargestStep(blurred, Left + 4, Right - 4, 540);
        context.Expect(blurredJump < plainJump * 0.4, $"a blur left the edge sharp: a step of {blurredJump:0.#} against {plainJump:0.#}");

        var pixelated = bench.Render(WithAnnotations(baseProject, rectangle, redaction with { RedactStyle = StudioRedactStyle.Pixelate }), time: 1);
        var cell = 1080 * 0.028;
        var changed = false;
        for (var row = 0; Top + ((row + 1) * cell) <= Bottom; row++)
        {
            for (var column = 0; Left + ((column + 1) * cell) <= Right; column++)
            {
                var (x0, y0) = (Left + (column * cell) + 3, Top + (row * cell) + 3);
                var (x1, y1) = (Left + ((column + 1) * cell) - 4, Top + ((row + 1) * cell) - 4);
                var corner = pixelated.Pixel((int)x0, (int)y0);
                context.Expect(corner.Distance(pixelated.Pixel((int)x1, (int)y1)) <= 3, $"a pixelation's cell at ({x0:0}, {y0:0}) is not one color");
                changed |= corner.Distance(plain.Pixel((int)x0, (int)y0)) > 8;
            }
        }

        context.Expect(changed, "a pixelation changed nothing");

        var solid = bench.Render(WithAnnotations(baseProject, rectangle, redaction with { RedactStyle = StudioRedactStyle.Solid }), time: 1);
        ExpectColor(context, solid, 960, 540, StudioAnnotationGeometry.GetEffectiveColors(redaction).Fill, "a solid redaction");

        foreach (var (picture, what) in new[] { (blurred, "a blur"), (pixelated, "a pixelation"), (solid, "a solid redaction") })
        {
            ExpectUnchanged(context, picture, plain, Left - 3, 540, $"left of {what}");
            ExpectUnchanged(context, picture, plain, Right + 3, 540, $"right of {what}");
            ExpectUnchanged(context, picture, plain, 960, Top - 3, $"above {what}");
            ExpectUnchanged(context, picture, plain, 960, Bottom + 3, $"below {what}");
        }
    }

    private static void AnnotationRedactionSamplesCurrentFrame(CheckContext context, RenderBench bench)
    {
        var project = bench.Base(StudioLayout.Screen) with
        {
            Zooms = [new StudioZoom
            {
                Start = 0, End = 3, Scale = 2, EaseIn = 0.5, EaseOut = 0.5,
                Focus = new StudioZoomFocus { X = 0.49, Y = 0.49 },
            }],
        };
        var redaction = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Redact, Attach = StudioAnnotationAttach.Screen,
            Start = 0.47, End = 3.47, X = 0.43, Y = 0.59, Width = 0.31, Height = 0.23,
        };
        var emoji = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Emoji, Attach = StudioAnnotationAttach.Screen,
            Start = 0.88, End = 3.88, X = 0.38, Y = 0.5, Text = "👍",
        };

        foreach (var style in new[] { StudioRedactStyle.Blur, StudioRedactStyle.Pixelate })
        {
            var annotated = WithAnnotations(project, redaction with { RedactStyle = style }, emoji);
            foreach (var time in new[] { 2.45, 2.65, 2.85, 3.05 })
            {
                // The same instant must not include anything from the previous frame, regardless
                // of where its zoom put the redaction and the emoji.
                bench.Render(project, time: time, quality: StudioRenderQuality.Export);
                var reference = bench.Render(annotated, time: time, quality: StudioRenderQuality.Export);
                bench.Render(annotated, time: time - 0.12, quality: StudioRenderQuality.Export);
                var actual = bench.Render(annotated, time: time, quality: StudioRenderQuality.Export);
                ExpectSame(context, actual, reference, $"{style} at {time:0.00}s is independent of the preceding frame", tolerance: 2);
            }
        }
    }

    private static double LargestStep(Picture picture, int from, int to, int y)
    {
        var largest = 0.0;
        for (var x = from; x < to; x++)
        {
            largest = Math.Max(largest, picture.Pixel(x, y).Distance(picture.Pixel(x + 1, y)));
        }

        return largest;
    }

    private static void AnnotationRotation(CheckContext context, RenderBench bench)
    {
        var project = bench.Base(StudioLayout.Screen);
        var plain = bench.Render(project, time: 1);
        var area = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Rectangle, Attach = StudioAnnotationAttach.Frame,
            Start = 0, End = 9, X = 0.5, Y = 0.5, Width = 0.2, Height = 0.08,
            ShapeFill = "#FFFFFF", ShapeFillOpacity = 1, Fill = "#FFFFFF", Rotation = 90,
        };
        foreach (var kind in new[] { StudioAnnotationKinds.Rectangle, StudioAnnotationKinds.Ellipse, StudioAnnotationKinds.Redact })
        {
            var rotated = bench.Render(WithAnnotations(project, area with { Kind = kind, RedactStyle = StudioRedactStyle.Solid }), time: 1);
            ExpectColor(context, rotated, 960, 680, "#FFFFFF", $"{kind} rotated into its vertical extent");
            ExpectUnchanged(context, rotated, plain, 1100, 540, $"{kind} no longer covers its old horizontal extent");
        }

        var arrow = area with { Kind = StudioAnnotationKinds.Arrow, OffsetX = 0.2, OffsetY = 0 };
        var rotatedArrow = bench.Render(WithAnnotations(project, arrow), time: 1);
        ExpectColor(context, rotatedArrow, 960, 650, "#FFFFFF", "the rotated arrow's shaft");
        ExpectUnchanged(context, rotatedArrow, plain, 1070, 540, "the arrow's old shaft");

        var white = area with { X = 0.4, Width = 0.2, Height = 0.3, Rotation = 0 };
        var under = bench.Render(WithAnnotations(project, white), time: 1);
        var redaction = area with
        {
            Kind = StudioAnnotationKinds.Redact, Width = 0.2, Height = 0.2,
            RedactStyle = StudioRedactStyle.Blur, RedactLevel = StudioRedactLevel.Heavy,
        };
        var blurred = bench.Render(WithAnnotations(project, white, redaction), time: 1);
        context.Expect(LargestStep(blurred, 880, 1040, 540) < LargestStep(under, 880, 1040, 540) * 0.4,
            "a rotated blur must still soften the stationary vertical edge");
        context.Expect(blurred.Pixel(900, 450).Distance(blurred.Pixel(900, 630)) <= 4,
            "rotating a redaction must not rotate the pixels under it");

        var diagonal = bench.Render(WithAnnotations(project, white, redaction with { Rotation = 45, RedactStyle = StudioRedactStyle.Solid }), time: 1);
        ExpectColor(context, diagonal, 960, 540, "#FFFFFF", "inside the diagonal redaction");
        ExpectUnchanged(context, diagonal, under, 1160, 680, "inside its bounding box but outside the diagonal mask");
    }

    /// <summary>
    /// An emoji is drawn in its own colors, not as a gray glyph; its shadow darkens what is just
    /// below it and nothing else gets lighter; and an emoji of white space draws nothing.
    /// </summary>
    private static void AnnotationEmoji(CheckContext context, RenderBench bench)
    {
        var baseProject = bench.Base(StudioLayout.Screen);
        var emoji = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Emoji,
            Attach = StudioAnnotationAttach.Frame,
            Start = 0,
            End = 9,
            X = 0.5,
            Y = 0.5,
            Text = "👍",
            Size = StudioAnnotationSize.Large,
        };

        // Large: 13% of the shorter side, about 140 pixels, centered on (960, 540).
        var font = 1080 * 0.13;
        var (left, top, right, bottom) = ((int)(960 - font), (int)(540 - font), (int)(960 + font), (int)(540 + font));
        var plain = bench.Render(baseProject, time: 1);
        var drawn = bench.Render(WithAnnotations(baseProject, emoji), time: 1);
        var shadowed = bench.Render(WithAnnotations(baseProject, emoji with { Shadow = true }), time: 1);

        static double Chroma(Rgb color) => Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B));
        static double Sum(Rgb color) => color.R + color.G + color.B;

        var colorful = 0;
        var darker = 0;
        var darkerBelow = 0;
        var lighter = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var (was, now, withShadow) = (plain.Pixel(x, y), drawn.Pixel(x, y), shadowed.Pixel(x, y));
                if (Chroma(now) > 80 && now.Distance(was) > 40)
                {
                    colorful++;
                }

                var change = Sum(withShadow) - Sum(now);
                if (change < -15)
                {
                    darker++;
                    darkerBelow += y > 540 ? 1 : 0;
                }
                else if (change > 15)
                {
                    lighter++;
                }
            }
        }

        context.Expect(colorful > 2000, $"the emoji is not drawn in color: {colorful} colorful pixels changed");
        context.Expect(darker > 500, $"the shadow darkened only {darker} pixels");
        context.Expect(darkerBelow > darker / 2, $"the shadow is not below the emoji: {darkerBelow} of {darker} darker pixels are in the lower half");
        context.Expect(lighter == 0, $"the shadow made {lighter} pixels lighter");
        ExpectUnchanged(context, drawn, plain, left - 3, 540, "left of the emoji");
        ExpectUnchanged(context, drawn, plain, right + 3, 540, "right of the emoji");

        var blank = bench.Render(WithAnnotations(baseProject, emoji with { Text = " \n\t" }), time: 1);
        ExpectUnchanged(context, blank, plain, 960, 540, "an emoji of white space");

        // A plain emoji and two with shadows in one frame, also while they fade in: once broke the
        // preview with D2DERR_LAYER_ALREADY_IN_USE. The middle one is as it is by itself.
        var several = WithAnnotations(
            baseProject,
            emoji with { X = 0.2 },
            emoji with { Shadow = true },
            emoji with { X = 0.8, Shadow = true, Text = "🔥" });
        bench.Render(several, time: 0.1);
        var together = bench.Render(several, time: 1);
        var differing = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                differing += together.Pixel(x, y).Distance(shadowed.Pixel(x, y)) > 10 ? 1 : 0;
            }
        }

        context.Expect(differing == 0, $"an emoji and its shadow among others differ from it alone in {differing} pixels");
    }

    /// <summary>
    /// A line is an arrow without a head. A mouse pointer is the cursor of the screenshot editor,
    /// at the size, outline and hotspot the format gives it, and it turns about its hotspot.
    /// </summary>
    private static void AnnotationPointerAndLine(CheckContext context, RenderBench bench)
    {
        const double Short = 1080;
        var project = bench.Base(StudioLayout.Screen);
        var plain = bench.Render(project, time: 1);
        var line = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Line, Attach = StudioAnnotationAttach.Frame,
            Start = 0, End = 9, X = 0.5, Y = 0.5, OffsetX = 0.2, OffsetY = 0, Fill = "#FFFFFF",
        };
        var stroke = Short * 0.009;
        var tailX = 960 + (0.2 * Short);
        var level = bench.Render(WithAnnotations(project, line), time: 1);
        ExpectColor(context, level, 1060, 540, "#FFFFFF", "the stroke of a level line");
        ExpectColor(context, level, tailX - 4, 540, "#FFFFFF", "the far end of a line");
        ExpectColor(context, level, 960 - 3, 540, "#FFFFFF", "the round cap behind a line's first end");
        ExpectUnchanged(context, level, plain, 960 - (stroke / 2) - 4, 540, "past a line's round cap");
        ExpectUnchanged(context, level, plain, tailX + (stroke / 2) + 4, 540, "past a line's far end");
        ExpectUnchanged(context, level, plain, 985, 549, "where an arrow's head would be, a line has none");

        var turned = bench.Render(WithAnnotations(project, line with { Rotation = 90 }), time: 1);
        ExpectColor(context, turned, 960, 640, "#FFFFFF", "a line turned a quarter about its first end");
        ExpectUnchanged(context, turned, plain, 1060, 540, "where a line was before it turned");

        var half = bench.Render(WithAnnotations(project, line with { FillOpacity = 0.5 }), time: 1);
        var (was, now) = (plain.Pixel(1060, 540), half.Pixel(1060, 540));
        context.Expect(Math.Abs(now.R - ((was.R + 255) / 2)) <= 3 && Math.Abs(now.G - ((was.G + 255) / 2)) <= 3 && Math.Abs(now.B - ((was.B + 255) / 2)) <= 3,
            $"a line at half opacity is {now} over {was}");

        // The arrow cursor, large: its side is 7.5% of the canvas's shorter side, drawn from its hotspot.
        const double Side = Short * 0.075;
        var pointer = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Pointer, Attach = StudioAnnotationAttach.Frame,
            Start = 0, End = 9, X = 0.5, Y = 0.5, Size = StudioAnnotationSize.Large,
        };
        (double X, double Y) At(double u, double v, double hotU, double hotV) => (960 + ((u - hotU) * Side), 540 + ((v - hotV) * Side));
        var arrow = bench.Render(WithAnnotations(project, pointer), time: 1);
        var inside = At(0.35, 0.4, 0.08, 0.04);
        var edge = At(0.08, 0.4, 0.08, 0.04);
        ExpectColor(context, arrow, inside.X, inside.Y, "#FFFFFF", "inside the arrow cursor");
        ExpectColor(context, arrow, edge.X, edge.Y, "#000000", "the outline of the arrow cursor, on its left edge");
        ExpectUnchanged(context, arrow, plain, edge.X - 6, edge.Y, "left of the arrow cursor");
        var outside = At(0.6, 0.35, 0.08, 0.04);
        ExpectUnchanged(context, arrow, plain, outside.X, outside.Y, "beside the arrow cursor's slanted edge");

        var colored = bench.Render(WithAnnotations(project, pointer with { Fill = "#FF0000", TextColor = "#0000FF" }), time: 1);
        ExpectColor(context, colored, inside.X, inside.Y, "#FF0000", "the fill of a colored cursor");
        ExpectColor(context, colored, edge.X, edge.Y, "#0000FF", "the outline of a colored cursor");

        var gone = bench.Render(WithAnnotations(project, pointer with { FillOpacity = 0 }), time: 1);
        ExpectUnchanged(context, gone, plain, inside.X, inside.Y, "a cursor at no opacity");

        var spun = bench.Render(WithAnnotations(project, pointer with { Rotation = 90 }), time: 1);
        var (dx, dy) = (inside.X - 960, inside.Y - 540);
        ExpectColor(context, spun, 960 - dy, 540 + dx, "#FFFFFF", "the arrow cursor turned a quarter about its hotspot");
        ExpectUnchanged(context, spun, plain, inside.X, inside.Y, "where the arrow cursor was before it turned");

        var hand = bench.Render(WithAnnotations(project, pointer with { PointerStyle = StudioPointerStyle.Hand }), time: 1);
        var finger = At(0.41, 0.2, 0.36, 0.04);
        ExpectColor(context, hand, finger.X, finger.Y, "#FFFFFF", "the pointing finger of the hand cursor");

        var text = bench.Render(WithAnnotations(project, pointer with { PointerStyle = StudioPointerStyle.Text }), time: 1);
        var bar = At(0.5, 0.5, 0.5, 0.5);
        var serif = At(0.3, 0.1, 0.5, 0.5);
        var between = At(0.3, 0.5, 0.5, 0.5);
        ExpectColor(context, text, bar.X, bar.Y, "#FFFFFF", "the stem of the text cursor, on its hotspot");
        ExpectColor(context, text, serif.X, serif.Y, "#FFFFFF", "the top serif of the text cursor");
        ExpectUnchanged(context, text, plain, between.X, between.Y, "beside the stem of the text cursor");

        var shadowed = bench.Render(WithAnnotations(project, pointer with { Shadow = true }), time: 1);
        var (darker, lighter) = (0, 0);
        for (var y = 520; y < 640; y++)
        {
            for (var x = 940; x < 1060; x++)
            {
                var change = (shadowed.Pixel(x, y).R + shadowed.Pixel(x, y).G + shadowed.Pixel(x, y).B) - (arrow.Pixel(x, y).R + arrow.Pixel(x, y).G + arrow.Pixel(x, y).B);
                darker += change < -15 ? 1 : 0;
                lighter += change > 15 ? 1 : 0;
            }
        }

        context.Expect(darker > 20 && lighter == 0, $"a cursor's shadow darkened {darker} pixels and lightened {lighter}");
    }

    private static void AnnotationManyEmoji(CheckContext context, RenderBench bench)
    {
        var baseProject = bench.Base(StudioLayout.Screen);
        var first = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Emoji,
            Attach = StudioAnnotationAttach.Frame,
            Start = 0,
            End = 9,
            X = 0.2,
            Y = 0.5,
            Text = "👍0",
            Size = StudioAnnotationSize.Large,
            Shadow = true,
        };
        var more = Enumerable.Range(1, 32).Select(index => first with { X = 0.8, Text = $"👍{index}" });
        var alone = bench.Render(WithAnnotations(baseProject, first), time: 1);
        var project = WithAnnotations(baseProject, [first, .. more]);
        var together = bench.Render(project, time: 1);
        var again = bench.Render(project, time: 1);
        var differing = 0;
        var differingAgain = 0;
        for (var y = 330; y < 750; y++)
        {
            for (var x = 170; x < 600; x++)
            {
                var reference = alone.Pixel(x, y);
                differing += together.Pixel(x, y).Distance(reference) > 10 ? 1 : 0;
                differingAgain += again.Pixel(x, y).Distance(reference) > 10 ? 1 : 0;
            }
        }

        context.Expect(differing == 0 && differingAgain == 0, $"the first of 33 shadowed emoji differs from it alone in {differing} pixels, then {differingAgain} pixels");
    }
}
