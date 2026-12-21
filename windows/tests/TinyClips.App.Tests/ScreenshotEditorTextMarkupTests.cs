using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class ScreenshotEditorTextMarkupTests
{
    private const string Prefix = "ScreenshotEditorMarkup.";
    private const string AutomationId = "AutomationProperties.AutomationId";

    [Fact]
    public void StylesKeepOnlySelectionRestyleAndSettingsInTheEditor()
    {
        var elements = Read("EditorInspector.xaml").Descendants().ToList();
        Assert.DoesNotContain(elements, e => Attribute(e, AutomationId) == "EditorLooksButton");
        var picker = Assert.Single(Read("EditorLooksPicker.xaml").Descendants(), e => Attribute(e, AutomationId) == "EditorLooksButton");
        Assert.Equal("DropDownButton", picker.Name.LocalName);
        AssertOrder(picker.Descendants().ToList(), "EditorRestyleMarkup", "EditorManageStyles");
        Assert.DoesNotContain(picker.Descendants(), e => e.Name.LocalName is "TextBox" or "MenuFlyoutItem"
            || Attribute(e, AutomationId) is "EditorSaveLookAs" or "EditorUpdateLook");
        AssertOrder(elements, "EditorTextBold", "EditorTextItalic", "EditorTextUnderline", "EditorTextStrike",
            "EditorTextAccent", "EditorTextAutomatic", "EditorTextAutomaticPointer");
        Assert.Contains(elements, e => Attribute(e, "Text")?.Contains("readable", StringComparison.Ordinal) == true);
        Assert.Equal("False", Attribute(Assert.Single(elements, e => Attribute(e, AutomationId) == "EditorBackgroundGallery"), "Load"));
    }

    [Fact]
    public void BackgroundStyles_UseDropdown_AndGalleryOwnsTheCustomImageAction()
    {
        var elements = Read("EditorInspector.xaml").Descendants().ToList();
        var styles = Assert.Single(elements, e => Attribute(e, AutomationId) == "EditorBackgroundStyleChoice");
        Assert.Equal("ComboBox", styles.Name.LocalName);
        Assert.Equal("Stretch", Attribute(styles, "HorizontalAlignment"));
        Assert.Equal("Background style", Attribute(styles, "AutomationProperties.Name"));
        Assert.Equal("OnBgStyleChanged", Attribute(styles, "SelectionChanged"));
        Assert.Equal(new[] { "None", "Solid", "Gradient", "Image" },
            styles.Elements().Select(e => Attribute(e, "Content")));
        var gallery = Assert.Single(elements, e => Attribute(e, AutomationId) == "EditorBackgroundGallery");
        Assert.Equal("Collapsed", Attribute(gallery, "Visibility"));
        Assert.Equal("OnChooseBackgroundImage", Attribute(gallery, "CustomImageRequested"));
        Assert.Equal("OnGalleryImageChosen", Attribute(gallery, "ImageChosen"));
    }

    [Fact]
    public void InspectorReservesSpaceForOverlayScrollbarWithoutNarrowingControls()
    {
        var border = Assert.Single(Read("EditorInspector.xaml").Root!.Elements(), e => e.Name.LocalName == "Border");
        var scroller = Assert.Single(border.Elements(), e => e.Name.LocalName == "ScrollViewer");
        var content = Assert.Single(scroller.Elements(), e => e.Name.LocalName == "StackPanel");
        var padding = Attribute(content, "Padding")!.Split(',')
            .Select(value => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var width = double.Parse(Attribute(border, "Width")!, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal("Auto", Attribute(scroller, "VerticalScrollBarVisibility"));
        Assert.Equal(4, padding.Length);
        Assert.True(padding[2] - padding[0] >= 16);
        Assert.True(width - padding[0] - padding[2] >= 224);
    }

    [Fact]
    public void ExpandCanvasForAnnotations_IsAnAccessibleCheckBoxAfterPadding()
    {
        var elements = Read("EditorInspector.xaml").Descendants().ToList();
        var padding = Assert.Single(elements, e => Attribute(e, AutomationId) == "EditorPaddingSlider");
        var expand = Assert.Single(elements, e => Attribute(e, AutomationId) == "EditorExpandCanvasCheck");

        Assert.Equal("CheckBox", expand.Name.LocalName);
        Assert.Equal("Expand canvas to fit annotations", Attribute(expand, "AutomationProperties.Name"));
        Assert.Same(padding, expand.ElementsBeforeSelf().Last());
    }

    [Fact]
    public void DialogAndInspectorShareOneAccessibleShapeChoiceAndThereIsNoSeparateTool()
    {
        foreach (var page in new[] { "EditorInspector.xaml", "TextEntryDialog.xaml" })
            Assert.Single(Read(page).Descendants(), e => e.Name.LocalName == "TextAppearancePicker");
        var picker = Assert.Single(Read("TextAppearancePicker.xaml").Descendants(), e => Attribute(e, "AutomationProperties.Name") == "Callout");
        Assert.Equal("StudioSegmented", picker.Name.LocalName);
        Assert.Equal(new[] { "None", "Rectangle", "Oval", "Thought bubble" },
            picker.Elements().Select(e => Attribute(e, "AutomationProperties.Name")));
        Assert.All(picker.Elements(), item =>
        {
            Assert.NotNull(Attribute(item, "ToolTipService.ToolTip"));
            Assert.Contains(item.Descendants(), e => e.Name.LocalName is "Path" or "FontIcon");
            Assert.Contains(item.Descendants(), e => Attribute(e, "Text") == Attribute(item, "AutomationProperties.Name"));
        });
        var rail = Read("EditorToolbar.xaml").Descendants();
        Assert.Single(rail, e => Attribute(e, "Tag") == "Text");
        Assert.DoesNotContain(rail, e => Attribute(e, "Tag") == "Callout");
    }

    [Fact]
    public void AgentCalloutPreflightPrecedesOutputNamingAndWriting()
    {
        using var stream = typeof(ScreenshotEditorTextMarkupTests).Assembly
            .GetManifestResourceStream(Prefix + "AutomationCapture.cs")
            ?? throw new InvalidOperationException("Automation source is not embedded.");
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var preflight = source.IndexOf("EditorController.TryLayoutCallout", StringComparison.Ordinal);
        var name = source.IndexOf(".GenerateFilePath(CaptureType.Screenshot, extension", StringComparison.Ordinal);
        var write = source.IndexOf("ScreenshotExportFile.WriteNewAsync(output", StringComparison.Ordinal);
        Assert.True(preflight >= 0 && name > preflight && write > name);
        Assert.Contains("throw new AutomationException(AutomationErrorCodes.InvalidParams, error)", source);
    }

    [Fact]
    public void StyleChipsAreNamedPreviewSamplesWithAnIndependentSelectionMark()
    {
        var elements = Read("TextAppearancePicker.xaml").Descendants().ToList();
        var choice = Assert.Single(elements, element => Attribute(element, "AutomationProperties.Name") == "Text style");
        Assert.Equal("StudioSegmented", choice.Name.LocalName);
        Assert.Equal(new[] { "Plain", "Solid", "Outline", "Dark", "Light" }, choice.Elements().Select(item => Attribute(item, "Tag")));
        Assert.All(choice.Elements(), item =>
        {
            Assert.Equal(Attribute(item, "Tag") + " style", Attribute(item, "AutomationProperties.Name"));
            Assert.NotNull(Attribute(item, "ToolTipService.ToolTip"));
        });
        Assert.Contains(elements, e => Attribute(e, "Text") == "Aa");
        Assert.Contains(elements, e => Attribute(e, "Name") == "SelectedMark");
        Assert.Contains(elements, e => Attribute(e, "Text") == "Custom");
        Assert.Equal("OnGroupKeyDown", Attribute(choice, "PreviewKeyDown"));
    }

    [Fact]
    public void PointerStyle_IsSegmentedAndShadowIsADirectToggle()
    {
        var elements = Read("EditorInspector.xaml").Descendants().ToList();
        var choice = Assert.Single(elements, element => Attribute(element, AutomationId) == "EditorPointerStyleChoice");
        var shadow = Assert.Single(elements, element => Attribute(element, AutomationId) == "EditorPointerShadowCheck");

        Assert.Equal("StudioSegmented", choice.Name.LocalName);
        Assert.Equal(["Arrow", "Hand", "I-beam"], choice.Elements().Select(item => Attribute(item, "Content")));
        Assert.Equal("CheckBox", shadow.Name.LocalName);
        Assert.Equal("Drop shadow", Attribute(shadow, "AutomationProperties.Name"));
        Assert.Equal(choice.Parent!.Parent, shadow.Parent);
        Assert.DoesNotContain(elements, element => Attribute(element, AutomationId)?.StartsWith("EditorPointerShadow") == true
            && element.Name.LocalName is "Slider" or "Expander");
    }

    [Fact]
    public void PointerInspectorOffersSizeAndPerColorOpacityWithoutAdjustmentButtons()
    {
        var elements = Read("EditorInspector.xaml").Descendants();
        var size = Assert.Single(elements, e => Attribute(e, AutomationId) == "EditorPointerSizeSlider");
        var controls = size.Parent!.Elements().ToList();
        Assert.Equal("Slider", size.Name.LocalName);
        Assert.Equal("Pointer size in pixels", Attribute(size, "AutomationProperties.Name"));
        Assert.Equal(new[] { "Fill opacity", "Stroke opacity" }, controls
            .Where(e => e.Name.LocalName == "Slider" && Attribute(e, "Header")?.Contains("opacity", StringComparison.OrdinalIgnoreCase) == true)
            .Select(e => Attribute(e, "Header")));
        var place = Assert.Single(size.Parent.Descendants(), e => e.Name.LocalName == "Button");
        Assert.Equal("EditorPointerPlaceAtCenter", Attribute(place, AutomationId));
    }

    [Fact]
    public void StrokeAndFillColors_HaveDirectOpacitySliders()
    {
        var elements = Read("EditorInspector.xaml").Descendants().ToList();
        var badgeOpacity = Assert.Single(
            elements,
            element => Attribute(element, AutomationId) == "EditorBadgeOpacitySlider");
        var outlineOpacity = Assert.Single(
            elements,
            element => Attribute(element, AutomationId) == "EditorOutlineOpacitySlider");
        var strokeOpacity = Assert.Single(
            elements,
            element => Attribute(element, AutomationId) == "EditorStrokeOpacitySlider");

        Assert.Equal("Slider", badgeOpacity.Name.LocalName);
        Assert.Equal("Slider", outlineOpacity.Name.LocalName);
        Assert.Equal("Slider", strokeOpacity.Name.LocalName);
        Assert.Equal("Stroke opacity", Attribute(strokeOpacity, "AutomationProperties.Name"));
        Assert.Equal("Stroke opacity", Attribute(outlineOpacity, "AutomationProperties.Name"));
        Assert.Equal(
            "EditorNumberSizeSlider",
            Attribute(
                badgeOpacity.Parent!.Elements().TakeWhile(element => element != badgeOpacity).Last(),
                AutomationId));
        Assert.Equal(
            "EditorStrokeSlider",
            Attribute(
                strokeOpacity.Parent!.Elements().TakeWhile(element => element != strokeOpacity).Last(),
                AutomationId));
        Assert.Equal(
            "EditorOutlineSlider",
            Attribute(
                outlineOpacity.Parent!.Elements().TakeWhile(element => element != outlineOpacity).Last(),
                AutomationId));
    }

    [Fact]
    public void TextDialogStartsWithWritingAndPreviewAndKeepsMetricsInDetails()
    {
        var elements = Read("TextEntryDialog.xaml").Descendants().ToList();
        AssertOrder(elements, "TextDialogEntry", "TextDialogPreview", "TextDialogAppearance", "TextDialogFont", "TextDialogSize",
            "TextDialogBold", "TextDialogItalic", "TextDialogUnderline", "TextDialogStrikethrough", "TextDialogColor", "TextDialogBoxExpander");
        Assert.Equal("True", Attribute(elements[IndexOf(elements, "TextDialogEntry")], "AcceptsReturn"));
        var details = elements[IndexOf(elements, "TextDialogBoxExpander")];
        Assert.Equal("Fill and outline", Attribute(details, "Header"));
        AssertOrder(details.Descendants().ToList(), "TextDialogBackgroundColor", "TextDialogBackgroundOpacity", "TextDialogBorderColor",
            "TextDialogOutlineWidth", "TextDialogPadding", "TextDialogCornerRadius", "TextDialogPointerSize");
        Assert.Equal("100", Attribute(elements[IndexOf(elements, "TextDialogCornerRadius")], "Maximum"));
        Assert.Equal("120", Attribute(elements[IndexOf(elements, "TextDialogPointerSize")], "Maximum"));
    }

    [Fact]
    public void InspectorOrdersActionAppearanceFontAndColorBeforeFillAndOutline()
    {
        var text = Assert.Single(Read("EditorInspector.xaml").Descendants(), e => Attribute(e, "Name") == "TextSection");
        var elements = text.Descendants().ToList();
        AssertOrder(elements, "EditorTextAction", "EditorTextAppearance", "EditorFontFamilyCombo", "EditorFontSizeSlider",
            "EditorTextInk", "EditorTextDetails");
        var details = elements[IndexOf(elements, "EditorTextDetails")];
        Assert.Equal("Fill and outline", Attribute(details, "Header"));
        AssertOrder(details.Descendants().ToList(), "EditorTextBackgroundColorButton", "EditorTextBackgroundOpacitySlider",
            "EditorTextBorderColorButton", "EditorTextBorderWidthSlider", "EditorTextPaddingSlider", "EditorTextCornerRadiusSlider",
            "EditorCalloutPointerSize");
        Assert.Equal("100", Attribute(elements[IndexOf(elements, "EditorTextCornerRadiusSlider")], "Maximum"));
        Assert.Equal("120", Attribute(elements[IndexOf(elements, "EditorCalloutPointerSize")], "Maximum"));
    }

    [Fact]
    public void TextDialog_ContentScrollsAndShrinksWithItsAvailableWidth()
    {
        var document = Read("TextEntryDialog.xaml");
        var scroller = Assert.Single(document.Root!.Elements(), element => element.Name.LocalName == "ScrollViewer");
        var contentPanel = Assert.Single(scroller.Elements(), element => element.Name.LocalName == "StackPanel");
        var textColor = document.Descendants().Single(
            element => Attribute(element, AutomationId) == "TextDialogColor");
        var boxExpander = document.Descendants().Single(
            element => Attribute(element, AutomationId) == "TextDialogBoxExpander");

        Assert.Equal("Auto", Attribute(scroller, "VerticalScrollBarVisibility"));
        Assert.Equal("Auto", Attribute(scroller, "VerticalScrollMode"));
        Assert.Null(Attribute(contentPanel, "MinWidth"));
        Assert.Equal("0", Attribute(textColor, "MinWidth"));
        Assert.Equal("Stretch", Attribute(boxExpander, "HorizontalContentAlignment"));
    }

    [Fact]
    public void ScreenshotEditor_EditCommandsStartDisabled()
    {
        var window = XDocument.Load(System.IO.Path.Combine(
            AppContext.BaseDirectory,
            "ScreenshotEditorWindow.xaml"));
        var buttons = window.Descendants().ToList();

        foreach (var id in new[] { "EditorUndoButton", "EditorRedoButton", "EditorDeleteButton", "EditorResetButton" })
        {
            var button = Assert.Single(buttons, element => Attribute(element, AutomationId) == id);
            Assert.Equal("False", Attribute(button, "IsEnabled"));
        }
    }

    private static XDocument Read(string name)
    {
        using var stream = typeof(ScreenshotEditorTextMarkupTests).Assembly
            .GetManifestResourceStream(Prefix + name)
            ?? throw new InvalidOperationException($"{name} is not embedded in the test assembly.");
        return XDocument.Load(stream);
    }

    private static int IndexOf(IReadOnlyList<XElement> elements, string id) =>
        elements.Select((element, index) => (element, index))
            .Single(item => Attribute(item.element, AutomationId) == id).index;

    private static void AssertOrder(IReadOnlyList<XElement> elements, params string[] ids)
    {
        var indices = ids.Select(id => IndexOf(elements, id)).ToArray();
        Assert.Equal(indices.Order().ToArray(), indices);
    }

    private static string? Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value;
}
