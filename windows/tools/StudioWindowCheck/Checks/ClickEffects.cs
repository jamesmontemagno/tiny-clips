using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Microsoft.UI.Xaml;
using TinyClips.Core.Studio;
using TinyClips.Tools.StudioPreviewCheck.Media;
using TinyClips.Tools.StudioWindowCheck.Automation;
using TinyClips.Tools.StudioWindowCheck.Capture;
using TinyClips.Tools.StudioWindowCheck.Host;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// Click highlight styles and the pointer's bounce (sections 6.7 and 6.11 of the project format):
// the picker of the Pointer panel, what the preview draws for each style and where it stops, and
// the bounce's style and amount.
internal sealed partial class WindowChecks
{
    // A click in the middle of the screen at 2 s, and one at the right edge at 5 s. Each lasts a
    // second, so a frame in its middle is 0.4167 of the way through it.
    private const double MiddleClickAt = 2.0;
    private const double EdgeClickAt = 5.0;
    private const double EdgeClickX = 0.97;
    private const int MiddleClickFrame = 72;
    private const int EdgeClickFrame = 162;

    // 0.1167 s after the click at 2 s, where a bounce is at its height, and a frame in which no click is on.
    private const int BounceFrame = 63;
    private const int RestFrame = 120;

    // The click highlights are this large in the recording's points, so that they are big in the preview too.
    private const double ClickEffectSize = 200;

    // The pointer the tool draws is a dark violet that nothing in the test picture is: its bars and lines are fully saturated.
    private const byte PointerRed = 90;
    private const byte PointerGreen = 0;
    private const byte PointerBlue = 120;

    private void ClickEffects()
    {
        Timeline.Mark("click effects: the project");
        var folder = NewScreenProject("Click effects", p => p with
        {
            Overlays = p.Overlays with
            {
                Clicks = new StudioClickOverlay { Enabled = true, Size = ClickEffectSize, StrokeWidth = 6, Opacity = 1, Duration = 1.0 },
                Cursor = new StudioCursorOverlay { Enabled = true, ClickBounce = true },
            },
        });

        // A recording made without the pointer in the video, which Studio draws itself.
        var events = folder.Events with
        {
            Capture = folder.Events.Capture with { CursorInVideo = false },
            Cursor =
            [
                new StudioCursorSample { T = 0, X = 0.5, Y = 0.5, Shape = "arrow" },
                new StudioCursorSample { T = RecordingLength, X = 0.5, Y = 0.5, Shape = "arrow" },
            ],
            Clicks =
            [
                new StudioClickEvent { T = MiddleClickAt, X = 0.5, Y = 0.5 },
                new StudioClickEvent { T = EdgeClickAt, X = EdgeClickX, Y = 0.5 },
            ],
            CursorShapes = [new StudioCursorShape { Id = "arrow", Image = Convert.ToBase64String(SolidPng(24, 36, PointerRed, PointerGreen, PointerBlue)), Width = 96, Height = 144 }],
        };
        File.WriteAllText(folder.Paths.EventsPath, StudioProjectJson.WriteEvents(events));
        if (OpenReady(folder, "click effects") is not { } editor)
        {
            return;
        }

        ClickStylePicker(editor);
        ClickStylePictures(editor);
        ClickStylesStopAtTheCard(editor);
        ClickStylesAreSaved(editor);
        BounceStyles(editor);
        CloseQuietly(editor);
    }

    // ---------------------------------------------------------------------------------------
    // The picker
    // ---------------------------------------------------------------------------------------

    private void ClickStylePicker(Editor editor)
    {
        Timeline.Mark("click effects: the picker");
        var problems = new List<string>();
        var list = Find(editor, "StudioClickStyleChoice");
        if (list is not { Name: "Click highlight style" })
        {
            problems.Add($"the list is called \"{list?.Name}\"");
        }

        foreach (var style in Enum.GetValues<StudioClickStyle>())
        {
            if (Find(editor, $"StudioClickStyle_{style}") is not { } tile)
            {
                problems.Add($"{style} is not in the tree");
                continue;
            }

            if (tile.Name != style.ToString())
            {
                problems.Add($"{style} is called \"{tile.Name}\"");
            }

            if (tile.HelpText.Length == 0)
            {
                problems.Add($"{style} has no description");
            }

            if (!tile.IsKeyboardFocusable)
            {
                problems.Add($"{style} cannot take the keyboard focus");
            }

            if ((tile.IsSelected == true) != (style == StudioClickStyle.Ring))
            {
                problems.Add($"{style} {(tile.IsSelected == true ? "is" : "is not")} selected");
            }
        }

        _report.Check(
            "the Pointer panel offers the six click highlight styles as named, described tiles that the keyboard reaches, and the project's style, the ring, is the one selected",
            problems.Count == 0,
            string.Join("; ", problems));

        var focused = FocusOn(editor, "StudioClickStyle_Burst");
        _report.Check("a style tile takes the keyboard focus", focused == "StudioClickStyle_Burst", $"the focus is on \"{focused}\"");
        KeepPickerPictures(editor);
    }

    /// <summary>Pictures, for a person to look at, of the click highlight picker and of the bounce controls: the panel scrolled to show each.</summary>
    private void KeepPickerPictures(Editor editor)
    {
        foreach (var (id, file) in new[] { ("StudioClickStyleChoice", "click-style-picker.png"), ("StudioPointerBounceAmountSlider", "bounce-controls.png") })
        {
            OnUi(() => Descendant<FrameworkElement>(editor.Window.Content, id)?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 }));
            Thread.Sleep(450);
            editor.Camera.Take()?.Save(Path.Combine(_output, file));
        }
    }

    // ---------------------------------------------------------------------------------------
    // What the preview draws
    // ---------------------------------------------------------------------------------------

    /// <summary>The preview paused on a frame, with the picture waited for until the extra condition holds.</summary>
    private Sight? ClickLook(Editor editor, int frame, Func<Sight, bool>? also = null, double seconds = 5)
    {
        SetSlider(editor, "StudioPlayhead", MiddleOf(frame));
        return LookFor(editor, s => s.Shown == Both(editor, frame) && (also is null || also(s)), seconds);
    }

    /// <summary>The picture the click highlights are left out of, on a frame: the check box of the Pointer panel is switched off, read, and on again.</summary>
    private Sight? WithoutClickHighlights(Editor editor, int frame, Sight withThem, Box around)
    {
        SetClickHighlights(editor, false);
        var without = ClickLook(editor, frame, s => DifferenceCount(s.Shot, withThem.Shot, around) >= 25);
        SetClickHighlights(editor, true);
        return without;
    }

    private void SetClickHighlights(Editor editor, bool on)
    {
        var box = Find(editor, "StudioClickRingsCheckBox");
        if (box?.IsToggledOn != on)
        {
            box?.Toggle();
        }

        Until(() => Find(editor, "StudioClickRingsCheckBox", 0)?.IsToggledOn, state => state == on, 2);
        Expect(editor, p => p with { Overlays = p.Overlays with { Clicks = p.Overlays.Clicks with { Enabled = on } } });
    }

    private void ChooseClickStyle(Editor editor, StudioClickStyle style)
    {
        Find(editor, $"StudioClickStyle_{style}")?.Select();
        Expect(editor, p => p with { Overlays = p.Overlays with { Clicks = p.Overlays.Clicks with { Style = style } } });
    }

    private void ClickStylePictures(Editor editor)
    {
        Timeline.Mark("click effects: each style in the preview");
        var styles = Enum.GetValues<StudioClickStyle>();
        if (CardOf(editor) is not { } card)
        {
            _report.Check("each click highlight style is drawn in the preview", false, "no picture of the preview");
            return;
        }

        var around = AroundClick(card, 0.5, 0.5);
        var ring = ClickLook(editor, MiddleClickFrame);
        if (ring is null || WithoutClickHighlights(editor, MiddleClickFrame, ring, around) is not { } without)
        {
            _report.Check("each click highlight style is drawn in the preview", false, "no picture of the preview");
            return;
        }

        var pictures = new Dictionary<StudioClickStyle, Sight> { [StudioClickStyle.Ring] = ring };
        var problems = new List<string>();
        var previous = ring;
        foreach (var style in styles.Skip(1))
        {
            ChooseClickStyle(editor, style);
            var held = previous;
            var now = ClickLook(editor, MiddleClickFrame, s => DifferenceCount(s.Shot, held.Shot, around) >= 25);
            if (now is null || DifferenceCount(now.Shot, held.Shot, around) < 25)
            {
                problems.Add($"{style}: the picture did not change from the one before it");
                continue;
            }

            pictures[style] = now;
            previous = now;
        }

        foreach (var (style, picture) in pictures)
        {
            var drawn = DifferenceCount(picture.Shot, without.Shot, around);
            if (drawn < 25)
            {
                problems.Add($"{style}: {drawn} pixels differ from the picture without click highlights");
            }

            picture.Shot.Save(Path.Combine(_output, $"click-style-{style.ToString().ToLowerInvariant()}.png"));
        }

        foreach (var a in pictures.Keys)
        {
            foreach (var b in pictures.Keys.Where(b => b > a))
            {
                var differing = DifferenceCount(pictures[a].Shot, pictures[b].Shot, around);
                if (differing < 25)
                {
                    problems.Add($"{a} and {b} differ in {differing} pixels");
                }
            }
        }

        _report.Check(
            "choosing each click highlight style in the Pointer panel changes the preview at the click's time: every style draws something and no two draw the same",
            problems.Count == 0 && pictures.Count == styles.Length,
            problems.Count == 0 ? $"pictures kept as click-style-*.png in {_output}" : string.Join("; ", problems));

        // One undo step per style, and the picker follows it.
        var confetti = pictures.GetValueOrDefault(StudioClickStyle.Confetti);
        var target = pictures.GetValueOrDefault(StudioClickStyle.Target);
        if (confetti is null || target is null)
        {
            return;
        }

        var undoPressed = Invoke(editor, "StudioUndoButton");
        Expect(editor, p => p with { Overlays = p.Overlays with { Clicks = p.Overlays.Clicks with { Style = StudioClickStyle.Burst } } });
        var burst = pictures[StudioClickStyle.Burst];
        var undone = ClickLook(editor, MiddleClickFrame, s => DifferenceCount(s.Shot, burst.Shot, around) <= 4);
        var burstSelected = Until(() => Find(editor, "StudioClickStyle_Burst", 0)?.IsSelected, selected => selected == true, 2);
        var redoPressed = Invoke(editor, "StudioRedoButton");
        Expect(editor, p => p with { Overlays = p.Overlays with { Clicks = p.Overlays.Clicks with { Style = StudioClickStyle.Confetti } } });
        var redone = ClickLook(editor, MiddleClickFrame, s => DifferenceCount(s.Shot, confetti.Shot, around) <= 4);
        var confettiSelected = Until(() => Find(editor, "StudioClickStyle_Confetti", 0)?.IsSelected, selected => selected == true, 2);
        _report.Check(
            "Undo takes a click highlight style back to the one before and the picker follows; Redo brings it again",
            undoPressed && undone is not null && DifferenceCount(undone.Shot, burst.Shot, around) <= 4 && burstSelected == true
                && redoPressed && redone is not null && DifferenceCount(redone.Shot, confetti.Shot, around) <= 4 && confettiSelected == true,
            $"after Undo {(undone is null ? "no picture" : DifferenceCount(undone.Shot, burst.Shot, around) + " pixels differ from the burst")}, Burst selected {burstSelected}; after Redo {(redone is null ? "no picture" : DifferenceCount(redone.Shot, confetti.Shot, around) + " pixels differ from the confetti")}, Confetti selected {confettiSelected}");

        // Pulse and confetti have no stroke, so their stroke box is not offered.
        var strokes = new List<string>();
        foreach (var style in styles)
        {
            ChooseClickStyle(editor, style);
            var shown = Until(() => Find(editor, "StudioClickStrokeBox", 0) is not null, found => found == (style is not (StudioClickStyle.Pulse or StudioClickStyle.Confetti)), 2);
            if (shown != (style is not (StudioClickStyle.Pulse or StudioClickStyle.Confetti)))
            {
                strokes.Add($"{style}: the stroke box is {(shown ? "offered" : "not offered")}");
            }
        }

        _report.Check("the stroke box is offered for the styles that draw a stroke and not for pulse and confetti", strokes.Count == 0, string.Join("; ", strokes));
        ChooseClickStyle(editor, StudioClickStyle.Ring);
    }

    /// <summary>
    /// A click at the right edge of the screen: whatever a style draws past the edge of the
    /// screen's card is cut off, as the ring always was, and the part inside is drawn.
    /// </summary>
    private void ClickStylesStopAtTheCard(Editor editor)
    {
        Timeline.Mark("click effects: the card clips every style");
        if (CardOf(editor) is not { } card || ClickLook(editor, EdgeClickFrame) is not { } first
            || WithoutClickHighlights(editor, EdgeClickFrame, first, AroundClick(card, EdgeClickX, 0.5)) is not { } without)
        {
            _report.Check("click highlights stop at the edge of the screen's card", false, "no picture of the preview");
            return;
        }

        var canvasRight = first.Canvas.Right - 1;
        var stripLeft = (int)Math.Ceiling(card.X + card.Width) + 2;
        var strip = new Box(stripLeft, (int)card.Y, canvasRight - stripLeft, (int)card.Height);
        var inside = new Box((int)(card.X + card.Width - (ClickEffectSize * card.Width / TestMedia.Screen.Width * 1.4)), (int)card.Y, (int)(ClickEffectSize * card.Width / TestMedia.Screen.Width * 1.4) - 2, (int)card.Height);
        var problems = new List<string>();
        if (strip.Width < 12)
        {
            problems.Add($"the canvas leaves {strip.Width} px beside the card, too little to tell");
        }

        foreach (var style in Enum.GetValues<StudioClickStyle>())
        {
            ChooseClickStyle(editor, style);
            var now = ClickLook(editor, EdgeClickFrame, s => DifferenceCount(s.Shot, without.Shot, inside) >= 10, 4);
            if (now is null)
            {
                problems.Add($"{style}: no picture");
                continue;
            }

            var within = DifferenceCount(now.Shot, without.Shot, inside);
            var beside = DifferenceCount(now.Shot, without.Shot, strip);
            if (within < 10 || beside != 0)
            {
                problems.Add($"{style}: {within} pixels drawn in the card by its edge, {beside} beside the card");
            }

            if (style is StudioClickStyle.Confetti or StudioClickStyle.Burst)
            {
                now.Shot.Save(Path.Combine(_output, $"click-style-{style.ToString().ToLowerInvariant()}-at-the-edge.png"));
            }
        }

        _report.Check(
            "a click at the edge of the screen draws every style inside the card and not a pixel beside it",
            problems.Count == 0,
            string.Join("; ", problems));
        ChooseClickStyle(editor, StudioClickStyle.Ring);
    }

    private void ClickStylesAreSaved(Editor editor)
    {
        Timeline.Mark("click effects: saved with the project");
        ChooseClickStyle(editor, StudioClickStyle.Target);
        var saved = Until(() => _services.Store.Load(editor.Id).Overlays.Clicks.Style, style => style == StudioClickStyle.Target, 3, 100);
        _report.Check(
            "the style chosen in the Pointer panel is saved with the project",
            saved == StudioClickStyle.Target && editor.Expected.Overlays.Clicks.Style == StudioClickStyle.Target,
            $"the project file holds {saved}");
        ChooseClickStyle(editor, StudioClickStyle.Ring);
        var ring = Until(() => _services.Store.Load(editor.Id).Overlays.Clicks.Style, style => style == StudioClickStyle.Ring, 3, 100);
        _report.Check("the ring, the default, is saved as no style", ring == StudioClickStyle.Ring, $"the project file holds {ring}");
    }

    // ---------------------------------------------------------------------------------------
    // The bounce
    // ---------------------------------------------------------------------------------------

    /// <summary>The pixels of the pointer the tool draws, in a box.</summary>
    private static int PointerPixels(Shot shot, Box within)
    {
        var count = 0;
        for (var y = Math.Max(0, within.Y); y < Math.Min(shot.Height, within.Bottom); y++)
        {
            for (var x = Math.Max(0, within.X); x < Math.Min(shot.Width, within.Right); x++)
            {
                var at = ((y * shot.Width) + x) * 4;
                if (Math.Abs(shot.Bgra[at + 2] - PointerRed) < 12 && shot.Bgra[at + 1] < 20 && Math.Abs(shot.Bgra[at] - PointerBlue) < 12)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private void BounceStyles(Editor editor)
    {
        Timeline.Mark("click effects: the pointer's bounce");

        // The click highlights are left out, so that the pointer is the only thing that changes.
        SetClickHighlights(editor, false);
        if (CardOf(editor) is not { } card || ClickLook(editor, RestFrame) is not { } rest)
        {
            _report.Check("the pointer's bounce can be seen in the preview", false, "no picture of the preview");
            return;
        }

        var around = AroundClick(card, 0.5, 0.5);
        var restSize = PointerPixels(rest.Shot, around);
        _report.Check("the pointer Studio draws is on the preview, and it is the one the tool gave the recording", restSize >= 300, $"{restSize} pointer pixels at rest");

        var problems = new List<string>();
        var names = new[] { ("StudioPointerBounceStylePop", "Pop"), ("StudioPointerBounceStylePress", "Press"), ("StudioPointerBounceStyleSpring", "Spring") };
        var list = Find(editor, "StudioPointerBounceStyleChoice");
        if (list is not { Name: "Pointer bounce style" })
        {
            problems.Add($"the list is called \"{list?.Name}\"");
        }

        foreach (var (id, name) in names)
        {
            if (Find(editor, id) is not { } item)
            {
                problems.Add($"{name} is not in the tree");
            }
            else if (item.Name != name || !item.IsKeyboardFocusable || (item.IsSelected == true) != (name == "Pop"))
            {
                problems.Add($"{name}: called \"{item.Name}\", focusable {item.IsKeyboardFocusable}, selected {item.IsSelected}");
            }
        }

        var amount = Find(editor, "StudioPointerBounceAmountSlider");
        if (amount?.Range is not { Minimum: 10, Maximum: 80, Value: 35 })
        {
            problems.Add($"the amount slider is {(amount?.Range is { } r ? $"{r.Value} in {r.Minimum}..{r.Maximum}" : "not there")}");
        }

        _report.Check(
            "the bounce style is offered as Pop, Press and Spring with Pop chosen, and the amount slider runs from 10 to 80 and stands at 35",
            problems.Count == 0,
            string.Join("; ", problems));

        // The size of the pointer at the height of a bounce, for each style and for the amount.
        int Height(string style, double? percent = null)
        {
            Find(editor, style)?.Select();
            if (percent is { } value)
            {
                SetSlider(editor, "StudioPointerBounceAmountSlider", value);
            }

            var look = ClickLook(editor, BounceFrame, null, 3);
            Thread.Sleep(150);
            look = ClickLook(editor, BounceFrame, null, 3);
            return look is null ? -1 : PointerPixels(look.Shot, around);
        }

        var pop = Height("StudioPointerBounceStylePop");
        var press = Height("StudioPointerBounceStylePress");
        var spring = Height("StudioPointerBounceStyleSpring");
        _report.Check(
            "a click grows the pointer in Pop, shrinks it in Press and grows it past its size in Spring",
            pop >= restSize * 1.4 && press <= restSize * 0.7 && spring >= restSize * 1.15 && spring <= pop,
            $"{restSize} pointer pixels at rest, {pop} in Pop, {press} in Press, {spring} in Spring at 0.1 s after the click");

        var high = Height("StudioPointerBounceStylePop", 80);
        var low = Height("StudioPointerBounceStylePop", 10);
        _report.Check(
            "the bounce amount slider sets how far the pointer changes: more at 80% than at 35%, less at 10%",
            high >= pop * 1.3 && low <= pop * 0.85 && low >= restSize,
            $"{low} pointer pixels at 10%, {pop} at 35%, {high} at 80%, {restSize} at rest");

        var saved = Until(() => _services.Store.Load(editor.Id).Overlays.Cursor, cursor => Math.Abs(cursor.ResolvedClickBounceAmount - 0.1) < 1e-9 && cursor.ClickBounceStyle == StudioClickBounceStyle.Pop, 3, 100);
        var reset = Find(editor, "StudioPointerBounceAmountResetButton");
        var resettable = reset is { IsEnabled: true };
        reset?.Invoke();
        var back = Until(() => _services.Store.Load(editor.Id).Overlays.Cursor, cursor => cursor.ClickBounceAmount is null, 3, 100);
        _report.Check(
            "the bounce style and amount are saved with the project, and Reset puts the amount back to the default, which is saved as no amount",
            Math.Abs(saved.ResolvedClickBounceAmount - 0.1) < 1e-9 && resettable && back.ClickBounceAmount is null && SliderValue(editor, "StudioPointerBounceAmountSlider") == 35,
            $"saved amount {saved.ResolvedClickBounceAmount}, Reset enabled {resettable}, amount after Reset {back.ClickBounceAmount?.ToString() ?? "none"}, the slider reads {SliderValue(editor, "StudioPointerBounceAmountSlider")}");

        // Both follow the Bounce on click check box.
        var bounce = Find(editor, "StudioPointerBounceCheckBox");
        bounce?.Toggle();
        var disabled = Until(() => (Find(editor, "StudioPointerBounceStyleChoice", 0)?.IsEnabled, Find(editor, "StudioPointerBounceAmountSlider", 0)?.IsEnabled), both => both is (false, false), 2);
        bounce?.Toggle();
        var enabled = Until(() => (Find(editor, "StudioPointerBounceStyleChoice", 0)?.IsEnabled, Find(editor, "StudioPointerBounceAmountSlider", 0)?.IsEnabled), both => both is (true, true), 2);
        _report.Check(
            "the bounce style and amount are off while Bounce on click is off, and back on with it",
            disabled is (false, false) && enabled is (true, true),
            $"with it off: {disabled}; on again: {enabled}");
    }

    // ---------------------------------------------------------------------------------------
    // Reading the picture
    // ---------------------------------------------------------------------------------------

    /// <summary>Where the preview has the screen's card, in pixels of a screenshot.</summary>
    private StudioFrameRect? CardOf(Editor editor)
    {
        var sight = Look(editor);
        return sight is null ? null : Layers(sight.Canvas, editor.Expected).Screen;
    }

    /// <summary>The square around a click where a highlight can be: 2.6 diameters each way.</summary>
    private static Box AroundClick(StudioFrameRect card, double x, double y)
    {
        var reach = (int)Math.Ceiling(ClickEffectSize * card.Width / TestMedia.Screen.Width * 2.6);
        return new Box((int)(card.X + (x * card.Width)) - reach, (int)(card.Y + (y * card.Height)) - reach, 2 * reach, 2 * reach);
    }

    /// <summary>A PNG of one opaque color, built here so that the tool needs no encoder.</summary>
    private static byte[] SolidPng(int width, int height, byte red, byte green, byte blue)
    {
        var row = 1 + (width * 4);
        var raw = new byte[height * row];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * row) + 1 + (x * 4);
                raw[at] = red;
                raw[at + 1] = green;
                raw[at + 2] = blue;
                raw[at + 3] = 255;
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8;
        header[9] = 6;

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();

        static void Chunk(MemoryStream to, string type, byte[] data)
        {
            var typed = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            var number = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
            to.Write(number);
            to.Write(typed);
            var crc = 0xFFFFFFFFu;
            foreach (var b in typed)
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
                }
            }

            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            to.Write(number);
        }
    }
}
