namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private async Task Recognize()
    {
        var revision = session.Revision;
        var original = Scene;
        await Guard(this, async () =>
        {
            var result = await Working(() => Task.Run(() => Media.Recognize(PhotoRenderer.RecognitionInput(original))));
            if (revision != session.Revision) throw new InvalidDataException("The scan is out of date.");
            if (result.Lines.Count == 0) await DisplayAlertAsync(L("Recognize"), L("NoText"), L("Ok"));
            else await ReviewText(result, revision);
        }, "OcrFailed");
    }

    private async Task ReviewText(PhotoRecognition result, long revision)
    {
        var panel = new Panel(this, L("Scan"));
        var preview = wide ? canvas : new PhotoCanvas(Scene) { ReadOnly = true };
        if (preview != canvas) panel.Preview(preview);
        var phrase = new Entry { Placeholder = L("Phrase"), MaxLength = 256, ReturnType = ReturnType.Search,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
        TextField(phrase);
        SemanticProperties.SetDescription(phrase, L("Phrase"));
        var search = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 6 };
        search.Add(phrase);
        panel.Fields.Add(search);
        var controls = new VerticalStackLayout { Spacing = 8 };
        panel.Fields.Add(controls);
        panel.Form.NextColumn();
        var apply = ActionButton(L("ApplyMasks"), () => panel.End(true), true);
        panel.Fields.Add(apply);
        panel.Note(L("OcrWarning"));
        bool copying = false;
        var copy = ActionButton(L("CopyText"), () => { copying = true; panel.End(true); });
        panel.Fields.Add(copy);
        var text = Caption(result.Text, 15);
        text.IsVisible = false;
        panel.Toggle("Recognized", false, b => text.IsVisible = b);
        panel.Fields.Add(text);
        SensitiveTextSuggestion[] matches = [];
        var approved = new Dictionary<RectD, SensitiveTextSuggestion>();
        var dismissed = new HashSet<RectD>();
        bool automatic = true;
        int index = 0;
        void ShowMatch(int n)
        {
            controls.Clear();
            apply.IsEnabled = approved.Count > 0;
            apply.Text = $"{L("ApplyMasks")} ({approved.Count})";
            copy.IsEnabled = approved.Count == 0;
            if (matches.Length == 0)
            {
                controls.Add(Caption(L(automatic ? "NoSensitive" : "NoMatches")));
                preview.Highlight = null;
                preview.Fit();
                return;
            }
            index = Math.Clamp(n, 0, matches.Length - 1);
            var selected = matches[index];
            var bounds = selected.Bounds;
            preview.Highlight = bounds;
            preview.Focus(bounds);
            bool checkedItem = approved.ContainsKey(bounds);
            var kind = L(selected.Kind switch
            {
                "Email address" => "Ocr_Email", "API key or token" => "Ocr_Key", "Payment card" => "Ocr_Card",
                "Phone number" => "Ocr_Phone", "IP address" => "Ocr_IP", "Name or phrase" => "Phrase",
                _ => throw new InvalidDataException("Unknown category."),
            });
            var pager = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
            var previous = Icon("Previous", () => ShowMatch(index - 1));
            previous.IsEnabled = index > 0;
            pager.Add(previous);
            var status = checkedItem ? L("Approved") : dismissed.Contains(bounds) ? L("Dismissed") : kind;
            var caption = Caption($"{index + 1}/{matches.Length}  {status}", 16, true);
            caption.HorizontalTextAlignment = TextAlignment.Center;
            pager.Add(caption, 1, 0);
            var next = Icon("Next", () => ShowMatch(index + 1));
            next.IsEnabled = index + 1 < matches.Length;
            pager.Add(next, 2, 0);
            controls.Add(pager);
            var value = Caption(selected.Text);
            value.HorizontalTextAlignment = TextAlignment.Center;
            controls.Add(value);
            var actions = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)] };
            actions.Add(ActionButton(L("Dismiss"), () =>
            {
                approved.Remove(bounds);
                dismissed.Add(bounds);
                ShowMatch(index + 1);
            }));
            actions.Add(ActionButton(L(checkedItem ? "Unapprove" : "Approve"), () =>
            {
                if (!approved.Remove(bounds)) approved.Add(bounds, selected);
                dismissed.Remove(bounds);
                ShowMatch(checkedItem ? index : index + 1);
            }, !checkedItem), 1, 0);
            controls.Add(actions);
            if (matches.Length > 1) controls.Add(ActionButton(L("ApproveAll"), () =>
            {
                foreach (var item in matches.Where(m => !dismissed.Contains(m.Bounds))) approved[item.Bounds] = item;
                ShowMatch(index);
            }));
        }
        void Find()
        {
            automatic = string.IsNullOrWhiteSpace(phrase.Text);
            matches = result.Find(Scene.Visible, automatic ? null : phrase.Text.Trim());
            ShowMatch(0);
        }
        async void Search()
        {
            phrase.Unfocus();
            await Guard(panel.Owner, () => { Find(); return Task.CompletedTask; }, "OcrFailed");
        }
        search.Add(Icon("Search", Search), 1, 0);
        phrase.Completed += (_, _) => Search();
        try
        {
            Find();
            if (!await ShowInspector(panel, true)) return;
        }
        finally
        {
            preview.Highlight = null;
            if (preview != canvas) preview.Release(); else { canvas.Fit(); RefreshZoom(); }
        }
        if (copying)
        {
            if (session.Revision != revision) throw new InvalidDataException("The scan is out of date.");
            if (!await Review()) return;
            session.ForOutput(revision);
            Media.CopyText(result.Text);
            await DisplayAlertAsync("Tiny Clips", L("Copied"), L("Ok"));
        }
        else Commit(PhotoRecognition.Redact(session, revision, approved.Values), EditTool.Select);
    }
}
