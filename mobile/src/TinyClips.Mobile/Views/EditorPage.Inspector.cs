namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private AnnotationSnapshot? pendingMark;

    private static AnnotationSnapshot WithInk(AnnotationSnapshot mark, InkColor color) =>
        mark.Tool is EditTool.Text or EditTool.Callout
            ? mark with { Color = color, TextBoxStyle = mark.TextBoxStyle.WithExplicitForeground() }
            : mark with { Color = color, Gradient = null, StrokeGradient = null };

    private void QuickSettings(VerticalStackLayout fields, AnnotationSnapshot mark)
    {
        void Change(AnnotationSnapshot next) => Run(() =>
        {
            if (Selected is { } layer)
            {
                if (next.FontSize != mark.FontSize)
                {
                    try { next = PhotoText.Edit(mark, next, Scene); }
                    catch (TextFitException) { Present(Tool, layer.Id); throw; }
                }
                Put(layer with { Mark = next }, true);
            }
            else
            {
                // A tool choice isn't a draft or an undo step until the user draws.
                pendingMark = next;
                Present(mark.Tool);
            }
            return Task.CompletedTask;
        });
        void Presets(string key, double value, double[] steps, string suffix, Action<double> change) =>
            fields.Add(Panel.ChoiceRow(key, steps.Append(value).Distinct().Order().ToArray(), value, n => $"{n:0.##}{suffix}", change));
        void Options<T>(string key, T value, Action<T> change) where T : struct, Enum =>
            fields.Add(Panel.ChoiceRow(key, Enum.GetValues<T>(), value, Name, change));

        if (mark.Tool is EditTool.Arrow or EditTool.Line or EditTool.Pen or EditTool.Shape or EditTool.Text or EditTool.Callout or EditTool.Counter)
        {
            var choices = SwatchGrid.Inks(color => Change(WithInk(mark, color)));
            if (mark.StrokeGradient == null && mark.Gradient == null) choices.SelectInk(mark.Color);
            fields.Add(choices);
        }
        switch (mark.Tool)
        {
            case EditTool.Arrow or EditTool.Line or EditTool.Pen or EditTool.Shape:
                Presets("StrokeWidth", mark.Thickness, [1, 2, 4, 8, 12, 16, 24, 32, 40, 64, 96, 128, 192, LookStroke.MaximumWidth],
                    " px", n => Change(mark with { Thickness = n }));
                if (mark.Tool == EditTool.Shape)
                    fields.Add(Panel.ToggleRow("LockAspect", canvas.LockShape, b => canvas.LockShape = b));
                break;
            case EditTool.Text or EditTool.Callout:
                Presets("FontSize", mark.FontSize, [12, 16, 24, 32, 48, 64, 96, 144, 192], " px", n => Change(mark with { FontSize = n }));
                break;
            case EditTool.Magnify:
                Presets("Zoom", mark.Lens.Zoom, [1, 1.5, 2, 3, 4, 5], "\u00d7", n => Change(mark with { Lens = mark.Lens with { Zoom = n } }));
                break;
            case EditTool.Spotlight:
                Options("Shape", mark.Spotlight.Shape, s => Change(mark with { Spotlight = mark.Spotlight with { Shape = s } }));
                break;
            case EditTool.Pointer:
                var pointer = mark.Pointer ?? PointerAppearance.Default;
                Options("Style", pointer.Style, s => Change(mark with { Pointer = pointer with { Style = s } }));
                break;
            case EditTool.Redact:
                Options("Style", mark.RedactStyle, s => Change(mark with { RedactStyle = s }));
                fields.Add(Caption(L("SoftWarning"), 15, muted: true));
                break;
            case EditTool.Image:
                fields.Add(Panel.ToggleRow("LockAspect", canvas.LockAspect, b => canvas.LockAspect = b));
                break;
        }
    }

    private async Task EditLabel(EditTool tool)
    {
        var template = PhotoTools.Template(Scene, tool, label: callout);
        await Inspect(Layer.Create(template), addingLabel: true);
    }

    private async Task EditMark()
    {
        var layer = Selected;
        if (layer == null && canvas.Template is { } template)
            layer = CenteredLayer(template);
        if (layer != null) await Inspect(layer, false);
    }

    private async Task Inspect(Layer layer, bool addingLabel)
    {
        var mark = layer.Mark;
        var measured = layer.Mark;
        var panel = new Panel(this, Name(mark), true);
        var originalTool = Tool;
        var originalSelection = Selected?.Id;
        var preview = wide ? canvas : new PhotoCanvas(Scene) { ReadOnly = true };
        if (preview != canvas) panel.Preview(preview);
        var warning = Caption(L("TextTooLarge"), 15, muted: true);
        warning.IsVisible = false;
        var queued = false;
        var revealed = false;
        var lockAspect = mark.Tool == EditTool.Shape ? canvas.LockShape : canvas.LockAspect;
        var snap = canvas.Snap;
        bool Materialize(out Layer final)
        {
            final = layer;
            warning.IsVisible = false;
            if (mark.Tool is EditTool.Text or EditTool.Callout or EditTool.Emoji && string.IsNullOrWhiteSpace(mark.Text)) return false;
#if BROWSER
            using var font = new SkiaSharp.SKFont(PhotoText.PackagedFace);
            if (!font.ContainsGlyphs(mark.Text.ReplaceLineEndings(" ").Replace('\t', ' ')))
            {
                warning.Text = L("WebFont");
                warning.IsVisible = true;
                return false;
            }
            warning.Text = L("TextTooLarge");
#endif
            try
            {
                var next = mark;
                if (addingLabel) next = PhotoTools.Place(Scene, next, Scene.Image.Center, Scene.Image.Center);
                else if (mark.Tool is EditTool.Text or EditTool.Callout && mark != measured)
                    next = PhotoText.Edit(measured, mark, Scene);
                final = layer with { Mark = next };
                return true;
            }
            catch (TextFitException) { warning.IsVisible = true; return false; }
        }
        void Render()
        {
            queued = false;
            if (panel.Result.IsCompleted) return;
            var ok = Materialize(out var final);
            panel.AllowApply(ok);
            preview.Show(ok ? Scene.Put(final) : Scene, EditTool.Select, ok ? layer.Id : null);
            if (ok && !revealed)
            {
                preview.RevealSelection();
                revealed = true;
            }
        }
        void Change(AnnotationSnapshot next, bool rebuild = false)
        {
            mark = next;
            if (rebuild) Build();
            if (!queued)
            {
                queued = true;
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), Render);
            }
        }
        void Paint(bool fill)
        {
            var gradient = fill ? mark.FillGradient : mark.StrokeGradient ?? (mark.Gradient is { } named ? AnnotationGradient.For(named) : null);
            void Set(AnnotationGradient? g, bool rebuild = true)
            {
                gradient = g;
                Change(fill ? mark with { FillGradient = g } : mark with { StrokeGradient = g, Gradient = null }, rebuild);
            }
            if (gradient == null)
                panel.Swatch(fill ? "Fill" : "Color", fill ? mark.FillColor : mark.Color,
                    c => Change(fill ? mark with { FillColor = c } : mark with { Color = c }), inks: !fill);
            if (!mark.Tool.UsesGradient()) return;
            panel.Toggle(fill ? "FillGradient" : "Gradient", gradient != null,
                b => Set(b ? AnnotationGradient.For(StrokeGradient.Lagoon) : null));
            if (gradient == null) return;
            var choices = new SwatchGrid(3);
            foreach (var preset in Enum.GetValues<StrokeGradient>())
            {
                var pair = AnnotationGradient.For(preset);
                var key = "StrokeGradient_" + preset;
                choices.Choice(key, SwatchGrid.Paint(pair.Start, pair.End), () => Set(pair with { Angle = gradient.Angle }));
                if (pair.Start == gradient.Start && pair.End == gradient.End) choices.Select(key);
            }
            panel.Fields.Add(choices);
            panel.Swatch("Start", gradient.Start, c => Set(gradient with { Start = c }));
            panel.Swatch("End", gradient.End, c => Set(gradient with { End = c }));
            panel.Number("Angle", gradient.Angle ?? 45, 0, 360, n => Set(gradient with { Angle = n }, false), suffix: "\u00b0");
        }
        void Stroke()
        {
            if (mark.Tool == EditTool.Shape)
            {
                panel.Options("Shape", mark.Shape, s => Change(mark with { Shape = s }, true));
                panel.Toggle("LockAspect", lockAspect, b => lockAspect = b);
                if (mark.Shape == ShapeKind.Star)
                {
                    panel.Number("Points", mark.ShapeOptions.StarPoints, 4, 12, n => Change(mark with { ShapeOptions = mark.ShapeOptions with { StarPoints = (int)n } }));
                    panel.Number("InnerRadius", mark.ShapeOptions.StarInnerRatio, .2, .9, n => Change(mark with { ShapeOptions = mark.ShapeOptions with { StarInnerRatio = n } }), .01);
                }
                if (mark.Shape == ShapeKind.Polygon)
                    panel.Number("Sides", mark.ShapeOptions.PolygonSides, 5, 12, n => Change(mark with { ShapeOptions = mark.ShapeOptions with { PolygonSides = (int)n } }));
                if (mark.Shape == ShapeKind.Rectangle)
                    panel.Number("Corners", mark.CornerRadius, 0, 100, n => Change(mark with { CornerRadius = n }));
            }
            if (mark.Tool == EditTool.Arrow)
            {
                panel.Choice("Style", Enum.GetValues<ArrowPreset>(), mark.Arrow.Preset, Name,
                    s => { if (s != ArrowPreset.Custom) Change(mark with { Arrow = ArrowShapeOptions.For(s) }, true); });
                panel.Number("Bend", mark.Arrow.Bend, -1, 1, n => Change(mark with { Arrow = mark.Arrow with { Bend = n } }), .01);
            }
            panel.Number("StrokeWidth", mark.Thickness, 1, LookStroke.MaximumWidth, n => Change(mark with { Thickness = n }),
                suffix: " px", fineStart: true);
            Paint(false);
            if (mark.Tool.UsesFill(mark.Shape)) Paint(true);
            if (mark.Tool == EditTool.Pen) return;
            if (mark.Tool.UsesOutline())
            {
                panel.Swatch("Outline", mark.OutlineColor, c => Change(mark with { OutlineColor = c }));
                panel.Number("OutlineWidth", mark.OutlineWidth, 0, 20, n => Change(mark with { OutlineWidth = n }));
                if (mark.Tool == EditTool.Arrow)
                {
                    panel.Number("TailWidth", mark.Arrow.StartWidthScale, 0, 2, n => Change(mark with { Arrow = mark.Arrow with { StartWidthScale = n } }), .01);
                    panel.Number("ShaftWidth", mark.Arrow.EndWidthScale, 0, 2, n => Change(mark with { Arrow = mark.Arrow with { EndWidthScale = n } }), .01);
                    panel.Number("HeadSize", mark.Arrow.HeadScale, .5, 3, n => Change(mark with { Arrow = mark.Arrow with { HeadScale = n } }), .01);
                }
                if (mark.Tool == EditTool.Line) panel.Options("End", mark.EndCap, v => Change(mark with { EndCap = v }));
            }
            if (mark.Tool.UsesOutline() || !mark.Shape.IsClosed()) panel.Options("Start", mark.StartCap, v => Change(mark with { StartCap = v }));
            panel.Options("Join", mark.LineJoin, v => Change(mark with { LineJoin = v }));
            panel.Options("Alignment", mark.StrokeAlignment, v => Change(mark with { StrokeAlignment = v }));
        }
        void LabelSettings()
        {
            var input = new Editor { Text = mark.Text, Placeholder = L("EditTool_Text"), MinimumHeightRequest = 96, FontSize = 18,
                MaxLength = 2000, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
            TextField(input);
            SemanticProperties.SetDescription(input, L("EditTool_Text"));
            input.TextChanged += (_, e) => Change(mark with { Text = e.NewTextValue ?? "" });
            panel.Fields.Add(Round(input, 14, 10));
            panel.Fields.Add(warning);
            var isBubble = mark.Tool == EditTool.Callout;
            CalloutShape? kind = isBubble ? mark.CalloutShape : null;
            panel.Choice<CalloutShape?>("Shape", [null, CalloutShape.Rectangle, CalloutShape.Oval, CalloutShape.Thought], kind,
                s => s.HasValue ? Name(s.Value) : L("TextBoxPreset_Plain"), s =>
                {
                    var (box, color) = CalloutAppearance.ForShape(s, mark.TextBoxStyle, mark.Color, CalloutAppearance.AgentKey, mark.FontSize, kind);
                    var next = mark with { Tool = s.HasValue ? EditTool.Callout : EditTool.Text, CalloutShape = s ?? default,
                        Color = color, TextBoxStyle = box };
                    if (!addingLabel)
                    {
                        // Position controls must see a real body and tip before resizing a converted label.
                        try { next = PhotoText.Edit(measured, next, Scene); }
                        catch (TextFitException ex)
                        {
                            Build();
                            _ = Report(panel.Owner, ex, "TextTooLarge");
                            return;
                        }
                        measured = next;
                    }
                    Change(next, true);
                });
            panel.Number("FontSize", mark.FontSize, 8, 400, n => Change(mark with { FontSize = n }));
#if !BROWSER
            panel.Choice("Font", new[] { "sans-serif", "serif", "monospace" }, mark.FontFamily,
                font => L(font == "serif" ? "Serif" : font == "monospace" ? "Mono" : "System"), f => Change(mark with { FontFamily = f }));
#endif
            if (addingLabel) panel.Form.NextColumn();
            panel.Swatch("Color", mark.Color, c => Change(WithInk(mark, c)), inks: true);
            panel.Toggle("Bold", mark.Bold, v => Change(mark with { Bold = v }));
            panel.Toggle("Italic", mark.Italic, v => Change(mark with { Italic = v }));
            panel.Toggle("Underline", mark.Underline, v => Change(mark with { Underline = v }));
            panel.Toggle("Strikethrough", mark.Strikethrough, v => Change(mark with { Strikethrough = v }));
            panel.Options("Style", mark.TextBoxStyle.Preset, preset =>
            {
                if (preset == TextBoxPreset.Custom) return;
                var (style, color) = TextBoxStyle.Resolve(preset, CalloutAppearance.AgentKey, mark.FontSize);
                Change(mark with { TextBoxStyle = style, Color = color }, true);
            });
            void Box(TextBoxStyle b) => Change(mark with { TextBoxStyle = b with { Preset = TextBoxPreset.Custom, Overrides = TextStyleOverrides.All } });
            panel.Swatch("Fill", mark.TextBoxStyle.BackgroundColor, c => Box(mark.TextBoxStyle with { BackgroundColor = c }));
            panel.Swatch("Outline", mark.TextBoxStyle.BorderColor, c => Box(mark.TextBoxStyle with { BorderColor = c }));
            panel.Number("OutlineWidth", mark.TextBoxStyle.BorderWidth, 0, 12, n => Box(mark.TextBoxStyle with { BorderWidth = n }));
            panel.Number("Padding", mark.TextBoxStyle.Padding, 0, 48, n => Box(mark.TextBoxStyle with { Padding = n }));
            if (!isBubble || kind == CalloutShape.Rectangle)
                panel.Number("Corners", mark.TextBoxStyle.CornerRadius, 0, 100, n => Box(mark.TextBoxStyle with { CornerRadius = n }));
            if (isBubble) panel.Number("TailWidth", mark.PointerWidth, 0, 120, n => Change(mark with { PointerWidth = n, HasExplicitCalloutPointerWidth = true }));
        }
        void EmojiSettings()
        {
            var entry = new Entry { Text = mark.Text, MaxLength = 64, FontSize = 24 };
            TextField(entry);
            SemanticProperties.SetDescription(entry, Name(EditTool.Emoji));
            entry.TextChanged += (_, e) => Change(mark with { Text = EmojiAnnotationMath.ExtractEmoji(e.NewTextValue) ?? "" });
            panel.Fields.Add(entry);
            var choices = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            foreach (var emoji in EmojiAnnotationMath.Common)
            {
                var button = ActionButton(emoji, () => entry.Text = emoji);
                button.WidthRequest = button.HeightRequest = 48;
                button.FontSize = 24;
                button.Padding = 0;
                choices.Add(button);
            }
            panel.Fields.Add(choices);
        }
        void ImageSettings()
        {
            void Image(ScreenshotImageAppearance a) => Change(mark with { ImageAppearance = a });
            panel.Toggle("LockAspect", lockAspect, b => lockAspect = b);
            panel.Number("Corners", mark.ImageAppearance.CornerRadius, 0, 100, n => Image(mark.ImageAppearance with { CornerRadius = n }));
            panel.Number("Opacity", mark.ImageAppearance.Opacity, 0, 1, n => Image(mark.ImageAppearance with { Opacity = n }), .01);
            void Shadow(ScreenshotImageShadow s) => Image(mark.ImageAppearance with { DropShadow = s });
            ScreenshotImageShadow Current() => mark.ImageAppearance.DropShadow;
            panel.Toggle("Shadow", Current().Enabled, b => { Shadow(Current() with { Enabled = b }); Build(); });
            if (!Current().Enabled) return;
            panel.Number("Blur", Current().Blur, 0, 100, n => Shadow(Current() with { Blur = n }));
            panel.Number("ShadowOpacity", Current().Opacity, 0, 1, n => Shadow(Current() with { Opacity = n }), .01);
            panel.Number("OffsetX", Current().OffsetX, -100, 100, n => Shadow(Current() with { OffsetX = n }));
            panel.Number("OffsetY", Current().OffsetY, -100, 100, n => Shadow(Current() with { OffsetY = n }));
        }
        void Build()
        {
            panel.Form.Reset();
            switch (mark.Tool)
            {
                case EditTool.Arrow or EditTool.Line or EditTool.Pen or EditTool.Shape: Stroke(); break;
                case EditTool.Text or EditTool.Callout: LabelSettings(); break;
                case EditTool.Emoji: EmojiSettings(); break;
                case EditTool.Image: ImageSettings(); break;
                case EditTool.Pointer:
                    var p = mark.Pointer ?? PointerAppearance.Default;
                    void Pointer(PointerAppearance v) { p = v; Change(mark with { Pointer = v }); }
                    panel.Options("Style", p.Style, v => Pointer(p with { Style = v }));
                    panel.Swatch("Fill", p.Fill, v => Pointer(p with { Fill = v }), inks: true);
                    panel.Swatch("Outline", p.Stroke, v => Pointer(p with { Stroke = v }));
                    panel.Number("StrokeWidth", p.StrokeWidth, 0, 20, v => Pointer(p with { StrokeWidth = v }));
                    panel.Number("Opacity", p.Opacity, 0, 1, v => Pointer(p with { Opacity = v }), .01);
                    panel.Toggle("Shadow", p.Shadow.Enabled, v => Pointer(p with { Shadow = p.Shadow with { Enabled = v } }));
                    break;
                case EditTool.Counter:
                    panel.Number("Number", mark.Number, 1, 9999, v => Change(mark with { Number = (int)v }), slider: false);
                    panel.Swatch("Fill", mark.Color, c => Change(mark with { Color = c }), inks: true);
                    panel.Swatch("EditTool_Text", mark.TextColor, c => Change(mark with { TextColor = c }));
                    break;
                case EditTool.Magnify:
                    panel.Number("Zoom", mark.Lens.Zoom, 1, 5, n => Change(mark with { Lens = mark.Lens with { Zoom = n } }), .1);
                    panel.Toggle("Glass", mark.Lens.GlassOptics, b => Change(mark with { Lens = mark.Lens with { GlassOptics = b } }));
                    break;
                case EditTool.Redact:
                    panel.Note(L("SoftWarning"));
                    panel.Options("Style", mark.RedactStyle, s => Change(mark with { RedactStyle = s }, true));
                    if (mark.RedactStyle != RedactionStyle.Solid) panel.Options("Strength", mark.Redaction, s => Change(mark with { Redaction = s }));
                    break;
                case EditTool.Spotlight:
                    var light = mark.Spotlight;
                    void Tint(SpotlightStyle v) { light = v; Change(mark with { Spotlight = v }); }
                    panel.Options("Shape", light.Shape, s => Tint(light with { Shape = s }));
                    panel.Swatch("Color", light.Color, c => Tint(light with { Color = c }), opaque: true, inks: true);
                    panel.Number("Opacity", light.Opacity, 0, 1, n => Tint(light with { Opacity = n }), .01);
                    panel.Toggle("IncludeBackground", light.IncludeBackground, b => Tint(light with { IncludeBackground = b }));
                    break;
            }
            if (!addingLabel) Position();
        }
        void Position()
        {
            panel.Form.NextColumn();
            panel.Fields.Clear();
            panel.Heading("Position");
            panel.Toggle(mark.Tool is EditTool.Shape or EditTool.Image ? "SnapRotation" : "Snap", snap, b => snap = b);
            PositionFields(panel, () => mark, m => Change(m, true), () => lockAspect, layer.Image);
        }
        void Move(int dx, int dy)
        {
            if (panel.Result.IsCompleted || !Materialize(out var current)) return;
            // Anchor subsequent text reflow to the measured body and tip, not the initial center.
            mark = measured = ScreenshotCropFrame.Translate(current.Mark, dx, dy);
            if (addingLabel) { addingLabel = false; Build(); }
            else Position();
            Render();
        }
        preview.MovePreview += Move;
        SemanticProperties.SetHint(preview, L("MoveLayerHint"));
        try
        {
            Build();
            Render();
            if (!await ShowInspector(panel, true)) return;
        }
        finally
        {
            preview.MovePreview -= Move;
            preview.ClearValue(SemanticProperties.HintProperty);
            if (preview != canvas) preview.Release();
            Present(originalTool, originalSelection);
        }
        if (!Materialize(out var result)) return;
        canvas.Snap = snap;
        if (mark.Tool == EditTool.Image) canvas.LockAspect = lockAspect;
        if (mark.Tool == EditTool.Callout) callout = mark.CalloutShape;
        if (mark.Tool == EditTool.Shape) { shape = mark.Shape; canvas.LockShape = lockAspect; }
        Put(result, true);
    }

    private void PositionFields(Panel panel, Func<AnnotationSnapshot> current, Action<AnnotationSnapshot> change, Func<bool> lockAspect, PhotoAsset? image)
    {
        var b = current().Bounds;
        var tool = current().Tool;
        var row = new HorizontalStackLayout { HorizontalOptions = LayoutOptions.Center };
        void Nudge(int x, int y) => change(ScreenshotCropFrame.Translate(current(), x, y));
        row.Add(Icon("MoveLeft", () => Nudge(-1, 0)));
        row.Add(Icon("MoveUp", () => Nudge(0, -1)));
        row.Add(Icon("MoveDown", () => Nudge(0, 1)));
        row.Add(Icon("MoveRight", () => Nudge(1, 0)));
        panel.Fields.Add(row);
        const int max = PhotoAsset.MaximumEdge * 2;
        void Coordinate(string key, double value, Action<double> set) => panel.Number(key, value, -max, max, set, slider: false);
        Coordinate("PositionX", b.X, n => Nudge((int)Math.Round(n - b.X), 0));
        Coordinate("PositionY", b.Y, n => Nudge(0, (int)Math.Round(n - b.Y)));
        if (tool != EditTool.Text)
        {
            void Size(bool width, double n)
            {
                var ratio = image != null && lockAspect() ? (double)image.Width / image.Height :
                    tool == EditTool.Shape && lockAspect() ? b.Width / b.Height :
                    tool is EditTool.Emoji or EditTool.Pointer or EditTool.Counter or EditTool.Magnify ? 1 : 0;
                var box = width ? b with { Width = n, Height = ratio == 0 ? b.Height : n / ratio }
                    : b with { Height = n, Width = ratio == 0 ? b.Width : n * ratio };
                try { change(PhotoTools.Resize(current(), box)); }
                catch (TextFitException ex) { _ = Report(panel.Owner, ex, "TextTooLarge"); }
            }
            panel.Number("Width", b.Width, 1, max, v => Size(true, v), slider: false);
            panel.Number("Height", b.Height, 1, max, v => Size(false, v), slider: false);
        }
        if (tool.StoresRotation()) panel.Number("Rotation", current().Rotation, -180, 180,
            n => change(PhotoTools.Rotate(current(), n)), slider: false);
        if (tool is EditTool.Arrow or EditTool.Line or EditTool.Callout)
            for (int i = 0; i < current().Points.Length; i++)
            {
                int index = i;
                var point = current().Points[index];
                panel.Heading(tool == EditTool.Callout ? "Tip" : i == 0 ? "Start" : "End");
                void Set(System.Numerics.Vector2 p)
                {
                    var m = current() with { Points = current().Points.SetItem(index, p) };
                    change(tool == EditTool.Callout ? m : PhotoTools.Segment(m, PhotoTools.Point(m.Points[0]), PhotoTools.Point(m.Points[^1]), false));
                }
                Coordinate("PositionX", point.X, n => Set(point with { X = (float)n }));
                Coordinate("PositionY", point.Y, n => Set(point with { Y = (float)n }));
            }
        panel.Fields.Add(ActionButton(L("BringIn"), () =>
        {
            var v = Scene.Visible;
            var moved = ScreenshotReplacement.BringIntoFrame(ScreenshotCropFrame.Translate(current(), -v.X, -v.Y), v);
            change(ScreenshotCropFrame.Translate(moved, v.X, v.Y));
        }));
    }
}
