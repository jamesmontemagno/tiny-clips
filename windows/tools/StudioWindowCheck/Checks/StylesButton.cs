using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Tools.StudioWindowCheck.Automation;
using TinyClips.Tools.StudioWindowCheck.Host;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// The Styles button of the header: which style the look stands for, whether the look has moved away
// from it, and a flyout where one click applies a saved style as one undo step. Manage styles is
// only found, not pressed: it opens Settings, which the tool has no shell for.
internal sealed partial class WindowChecks
{
    private const string StylesButtonId = "StudioStylesButton";
    private const string ScreenRadiusId = "StudioScreenCornerRadiusSlider";

    private void StylesInTheHeader()
    {
        Timeline.Mark("3: the Styles button of the header");
        if (OpenReady(NewCameraProject("Styles button"), "the Styles button") is not { } editor)
        {
            return;
        }

        var button = Find(editor, StylesButtonId);
        var inside = button?.Children().Select(child => child.ToString()).ToArray() ?? [];
        _report.Check(
            "the header has a Styles button, called Styles and Custom while the look is no saved style, that is a stop of the Tab key and opens a flyout, says what it is for, and whose picture and words are nothing of their own to a screen reader",
            button is { ControlType: ControlTypeNames.Button, Name: "Styles, Custom", IsEnabled: true, IsKeyboardFocusable: true } && button.HelpText.Length > 0
                && button.Patterns.Contains("ExpandCollapse", StringComparison.Ordinal) && button.IsExpanded == false && inside.Length == 0,
            $"{button}, described as \"{button?.HelpText}\", patterns {button?.Patterns}; inside it for a screen reader: {(inside.Length == 0 ? "nothing" : string.Join(", ", inside))}");

        var catalog = OnUi(() => editor.Window.ViewModel.StyleCatalog);
        var saved = OnUi(() => editor.Window.ViewModel.SaveCurrentAsStyle("Harness style"));
        var named = Until(() => Find(editor, StylesButtonId, 0.5)?.Name, name => name == "Styles, Harness style", 2);

        // The look moves away from the style: to the end of the Screen corners slider that is farther from where it is.
        var corners = Find(editor, ScreenRadiusId)?.Range;
        var before = corners?.Value ?? double.NaN;
        var away = corners is { } range && SetSlider(editor, ScreenRadiusId, range.Value - range.Minimum > range.Maximum - range.Value ? range.Minimum : range.Maximum);
        var moved = Until(() => SliderValue(editor, ScreenRadiusId), value => !Same(value, before), 2);
        var modified = Until(() => Find(editor, StylesButtonId, 0.5)?.Name, name => name == "Styles, Harness style, modified", 2);
        _report.Check(
            "saving the look as a style names it on the Styles button, and an edit that moves the look away from it adds modified to the button's name",
            saved is not null && named == "Styles, Harness style" && away && modified == "Styles, Harness style, modified",
            $"after saving: \"{named}\"; the corners {before} then {moved}; after the edit: \"{modified}\"");

        DropDownButton? Styles() => Descendant<DropDownButton>(editor.Window.Content, StylesButtonId);
        T? InFlyout<T>(string id) where T : FrameworkElement => OnUi<T?>(() =>
            Styles()?.Flyout is Flyout { IsOpen: true } open && DescendantIn<T>(open.Content, id) is { IsLoaded: true, ActualWidth: > 0 } found ? found : null);
        bool IsOpen() => OnUi(() => Styles()?.Flyout is Flyout { IsOpen: true });
        bool EnabledInFlyout(string id) => OnUi(() =>
            Styles()?.Flyout is Flyout { IsOpen: true } open && DescendantIn<Button>(open.Content, id) is { IsEnabled: true });

        var rowId = $"StudioStyle_{saved?.IdText}";
        OnUi(() => Styles()?.Flyout.ShowAt(Styles()));
        var row = Until(() => InFlyout<Button>(rowId), found => found is not null, 3);
        var rowName = OnUi(() => row is null ? null : AutomationProperties.GetName(row));
        var items = new[]
        {
            ("Choose what to apply", InFlyout<Expander>("StudioStyleChooser") is not null),
            ("Save current look as style", EnabledInFlyout("StudioStyleSaveCurrent")),
            ("Manage styles", EnabledInFlyout("StudioManageStyles")),
        };
        var fromScreenshot = InFlyout<Button>("StudioStyleFromScreenshot") is not null;
        _report.Check(
            "the Styles flyout lists the saved style with its picture, says it is the one the look stands for and that the look has moved from it, and has Choose what to apply, Save current look as style and Manage styles, but no Start from screenshot style",
            row is not null && rowName == "Harness style, selected, modified" && items.All(item => item.Item2) && !fromScreenshot,
            $"the row {(row is null ? "is missing" : $"is called \"{rowName}\"")}; {string.Join(", ", items.Select(item => $"{item.Item1}: {(item.Item2 ? "there" : "missing")}"))}; Start from screenshot style {(fromScreenshot ? "is there" : "is not")}");

        // One click on the row applies the style, closes the flyout, and is one step of Undo.
        OnUi(() => { if (row is not null) ((IInvokeProvider)new ButtonAutomationPeer(row)).Invoke(); });
        var closed = Until(() => !IsOpen(), isClosed => isClosed, 2);
        var back = Until(() => SliderValue(editor, ScreenRadiusId), value => Same(value, before), 3);
        var settled = Until(() => Find(editor, StylesButtonId, 0.5)?.Name, name => name == "Styles, Harness style", 2);
        var undone = Invoke(editor, "StudioUndoButton") && Same(Until(() => SliderValue(editor, ScreenRadiusId), value => Same(value, moved), 3), moved);
        var redone = Invoke(editor, "StudioRedoButton") && Same(Until(() => SliderValue(editor, ScreenRadiusId), value => Same(value, before), 3), before);
        _report.Check(
            "choosing the saved style in the flyout closes it, puts the look back as the style has it and takes the modified off the button; one Undo brings the edit back and one Redo applies the style again",
            closed && Same(back, before) && settled == "Styles, Harness style" && undone && redone,
            $"flyout closed {closed}; the corners {back} (the style has {before}); the button \"{settled}\"; Undo {undone}, Redo {redone}");

        CloseQuietly(editor);
        if (saved is not null)
        {
            catalog?.Delete(saved.Id);
        }
    }
}
