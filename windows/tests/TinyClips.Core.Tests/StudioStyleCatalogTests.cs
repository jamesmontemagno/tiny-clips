using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>The saved Studio styles (<c>StudioStyles.json</c>): validation, atomic writes, conflicts, and the default.</summary>
public sealed class StudioStyleCatalogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TinyClipsTests", Guid.NewGuid().ToString("N"));
    private readonly CaptureSettings _settings = new(new TestSettingsService());

    private string FilePath => Path.Combine(_directory, "TinyClips", "StudioStyles.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Create_WritesOneVersionedFile_ThatAnotherCatalogReadsBack()
    {
        var catalog = NewCatalog();
        var style = Styled();

        var saved = catalog.Create("  Product docs ", style, "  Navy and orange. ");

        Assert.Equal("Product docs", saved.Name);
        Assert.Equal("Navy and orange.", saved.Description);
        Assert.Equal(saved.Id.ToString("D"), saved.IdText);
        Assert.Equal(saved.IdText.ToLowerInvariant(), saved.IdText);
        var text = File.ReadAllText(FilePath);
        Assert.Contains("\"version\": 1", text);
        Assert.Contains($"\"id\": \"{saved.IdText}\"", text);
        Assert.EndsWith("}\n", text);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "*.tmp"));

        var other = NewCatalog();
        var read = Assert.Single(other.Styles);
        Assert.Null(other.LoadError);
        Assert.Equal((saved.Id, "Product docs", "Navy and orange."), (read.Id, read.Name, read.Description));
        Assert.True(style.ContentEquals(read.Style));
    }

    [Fact]
    public void ACatalogWithoutAFile_IsEmptyAndWritesNothingUntilAStyleIsSaved()
    {
        var catalog = NewCatalog();

        Assert.Empty(catalog.Styles);
        Assert.Null(catalog.LoadError);
        Assert.Null(catalog.DefaultStyle);
        Assert.False(File.Exists(FilePath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("one\ntwo")]
    public void Create_RefusesANameThatIsBlankOrOnSeveralLines(string name)
    {
        var catalog = NewCatalog();

        Refused(StudioStyleCatalogError.Invalid, () => catalog.Create(name, Styled()));

        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Names_AreAtMostOneHundredCharacters()
    {
        var catalog = NewCatalog();

        Refused(StudioStyleCatalogError.Invalid, () => catalog.Create(new string('a', 101), Styled()));
        Assert.Equal(100, catalog.Create(new string('a', 100), Styled()).Name.Length);
    }

    [Fact]
    public void Names_AreUniqueIgnoringCase_AndAStyleMayChangeTheCaseOfItsOwn()
    {
        var catalog = NewCatalog();
        var docs = catalog.Create("Docs", Styled());
        var other = catalog.Create("Other", Styled());

        Refused(StudioStyleCatalogError.NameInUse, () => catalog.Create("docs", Styled()));
        Refused(StudioStyleCatalogError.NameInUse, () => catalog.Rename(other.Id, " DOCS "));
        Assert.Equal("DOCS", catalog.Rename(docs.Id, "DOCS").Name);

        Assert.Equal(["DOCS", "Other"], catalog.Styles.Select(style => style.Name));
        Assert.Equal(other.Id, catalog.FindByName("  other ")!.Id);
    }

    [Fact]
    public void ARefusedWrite_LeavesTheFileAsItWas()
    {
        var catalog = NewCatalog();
        catalog.Create("Docs", Styled());
        var before = File.ReadAllBytes(FilePath);

        Refused(StudioStyleCatalogError.NameInUse, () => catalog.Create("DOCS", Styled()));

        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "*.tmp"));
    }

    [Fact]
    public void AWriteFailure_IsTranslatedToAnUnwritableCatalogError()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "TinyClips"), "not a directory");
        var catalog = NewCatalog();

        var error = Assert.Throws<StudioStyleCatalogException>(() => catalog.Create("Docs", Styled()));

        Assert.Equal(StudioStyleCatalogError.Unwritable, error.Error);
        Assert.IsAssignableFrom<IOException>(error.InnerException);
    }

    [Fact]
    public void Update_ReplacesTheStyleAndKeepsTheIdNameAndPlace()
    {
        var catalog = NewCatalog();
        var first = catalog.Create("First", Styled(), "Kept.");
        catalog.Create("Second", Styled());

        var updated = catalog.Update(first.Id, Styled(0.3));

        Assert.Equal((first.Id, "First", "Kept."), (updated.Id, updated.Name, updated.Description));
        var read = NewCatalog().Styles;
        Assert.Equal(["First", "Second"], read.Select(style => style.Name));
        Assert.Equal(0.3, read[0].Style.Canvas.Padding);
        Assert.Equal(first.Id, read[0].Id);
    }

    [Fact]
    public void Edit_ChangesTheNameAndDescription_AndAnEmptyDescriptionIsNone()
    {
        var catalog = NewCatalog();
        var saved = catalog.Create("First", Styled(), "Old.");

        var edited = catalog.Edit(saved.Id, " Renamed ", "  ", Styled(0.1));

        Assert.Equal((saved.Id, "Renamed", (string?)null), (edited.Id, edited.Name, edited.Description));
        Assert.DoesNotContain("\"description\"", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Duplicate_SavesACopyWithANewIdAndAFreeName()
    {
        var catalog = NewCatalog();
        var docs = catalog.Create("Docs", Styled(), "Notes.");

        var copy = catalog.Duplicate(docs.Id);
        var second = catalog.Duplicate(docs.Id);
        var ofCopy = catalog.Duplicate(copy.Id);

        Assert.Equal(["Docs", "Docs copy", "Docs copy 2", "Docs copy copy"], catalog.Styles.Select(style => style.Name));
        Assert.NotEqual(docs.Id, copy.Id);
        Assert.Equal("Notes.", copy.Description);
        Assert.True(docs.Style.ContentEquals(copy.Style));
        Assert.Equal(4, new[] { docs.Id, copy.Id, second.Id, ofCopy.Id }.Distinct().Count());
    }

    [Fact]
    public void Duplicate_KeepsALongNameWithinTheLimit()
    {
        var catalog = NewCatalog();
        var saved = catalog.Create(new string('a', 100), Styled());

        var copy = catalog.Duplicate(saved.Id);

        Assert.Equal(100, copy.Name.Length);
        Assert.EndsWith(" copy", copy.Name);
    }

    [Fact]
    public void AFileThatChangedOnDisk_RefusesTheWriteUntilItIsReadAgain()
    {
        var first = NewCatalog();
        first.Create("One", Styled());
        var second = NewCatalog();
        Assert.Single(second.Styles);
        first.Create("Two", Styled());
        var onDisk = File.ReadAllText(FilePath);

        var refused = Refused(StudioStyleCatalogError.Changed, () => second.Create("Three", Styled()));

        Assert.Equal(StudioStyleCatalog.ChangedMessage, refused.Message);
        Assert.Equal(onDisk, File.ReadAllText(FilePath));
        Assert.Equal(["One", "Two"], second.Styles.Select(style => style.Name));
        second.Create("Three", Styled());
        Assert.Equal(["One", "Two", "Three"], NewCatalog().Styles.Select(style => style.Name));
    }

    [Fact]
    public void AStyleThatAnotherWriterDeleted_IsNotFound()
    {
        var first = NewCatalog();
        var saved = first.Create("One", Styled());
        var second = NewCatalog();
        Assert.Single(second.Styles);
        first.Delete(saved.Id);

        Refused(StudioStyleCatalogError.Changed, () => second.Rename(saved.Id, "Renamed"));
        Refused(StudioStyleCatalogError.NotFound, () => second.Rename(saved.Id, "Renamed"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":2,\"styles\":[]}")]
    [InlineData("{\"version\":1,\"styles\":[{\"id\":\"not-a-guid\",\"name\":\"A\",\"style\":{}}]}")]
    [InlineData("{\"version\":1,\"styles\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"A\",\"style\":{}},{\"id\":\"22222222-2222-2222-2222-222222222222\",\"name\":\"a\",\"style\":{}}]}")]
    [InlineData("{\"version\":1,\"styles\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"A\",\"style\":{\"canvas\":{\"padding\":\"wide\"}}}]}")]
    public void AFileThatCannotBeUsed_IsNeverRepaired(string fileText)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, fileText);
        var catalog = NewCatalog();

        Assert.Empty(catalog.Styles);
        Assert.NotNull(catalog.LoadError);
        Refused(StudioStyleCatalogError.Unreadable, () => catalog.Create("New", Styled()));
        Refused(StudioStyleCatalogError.Unreadable, () => catalog.Import(StudioStyleFile.Write("Imported", null, Styled())));

        Assert.Equal(fileText, File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "*.tmp"));
    }

    [Fact]
    public void ANewerFile_SaysSo()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{\"version\":2,\"styles\":[]}");

        Assert.Contains("newer version", NewCatalog().LoadError);
    }

    [Fact]
    public void AnIdInCapitals_IsReadAndWrittenLowercase()
    {
        const string id = "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE";
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, $"{{\"version\":1,\"styles\":[{{\"id\":\"{id}\",\"name\":\"Loud\",\"style\":{{}}}}]}}");
        var catalog = NewCatalog();

        var loud = Assert.Single(catalog.Styles);
        Assert.Equal(Guid.Parse(id), loud.Id);
        Assert.Same(loud, catalog.Find(id.ToLowerInvariant()));
        Assert.Same(loud, catalog.Find(id));
        Assert.True(new StudioStyle().ContentEquals(loud.Style));

        catalog.Create("Another", Styled());
        var text = File.ReadAllText(FilePath);
        Assert.Contains(id.ToLowerInvariant(), text);
        Assert.DoesNotContain(id, text);
    }

    [Fact]
    public void Delete_ClearsTheDefaultOnlyWhenItWasTheDefault()
    {
        var catalog = NewCatalog();
        var kept = catalog.Create("Kept", Styled());
        var gone = catalog.Create("Gone", Styled());
        catalog.SetDefault(kept.Id);

        catalog.Delete(gone.Id);

        Assert.Equal(kept.IdText, _settings.StudioDefaultStyleId);
        Assert.Same(catalog.Styles.Single(), catalog.DefaultStyle);

        catalog.Delete(kept.Id);

        Assert.Null(_settings.StudioDefaultStyleId);
        Assert.Null(catalog.DefaultStyle);
        Assert.Empty(catalog.Styles);
    }

    [Fact]
    public void ADefaultThatNamesNoStyle_IsTheBuiltInLook()
    {
        var catalog = NewCatalog();
        catalog.Create("Docs", Styled());

        _settings.StudioDefaultStyleId = Guid.NewGuid().ToString("D");
        Assert.Null(catalog.DefaultStyle);
        _settings.StudioDefaultStyleId = "not a guid";
        Assert.Null(catalog.DefaultStyle);
        _settings.StudioDefaultStyleId = null;
        Assert.Null(catalog.DefaultStyle);
    }

    [Fact]
    public void SetDefault_ChoosesAStyle_ClearsItWithNull_AndRefusesOneThatIsGone()
    {
        var catalog = NewCatalog();
        var docs = catalog.Create("Docs", Styled());

        catalog.SetDefault(docs.Id);
        Assert.Equal(docs.IdText, _settings.StudioDefaultStyleId);
        Assert.Same(docs, catalog.DefaultStyle);

        catalog.SetDefault(null);
        Assert.Null(_settings.StudioDefaultStyleId);

        Refused(StudioStyleCatalogError.NotFound, () => catalog.SetDefault(Guid.NewGuid()));
    }

    [Fact]
    public void Export_ThenImport_MakesAnEqualStyleWithANewId()
    {
        var catalog = NewCatalog();
        var saved = catalog.Create("Product docs", Styled(), "Navy and orange.");

        var text = catalog.Export(saved.Id);
        var other = new StudioStyleCatalog(Path.Combine(_directory, "Other", "StudioStyles.json"));
        var imported = other.Import(text);

        Assert.Equal(StudioStyleFile.Write("Product docs", "Navy and orange.", saved.Style), text);
        Assert.NotEqual(saved.Id, imported.Id);
        Assert.Equal(("Product docs", "Navy and orange."), (imported.Name, imported.Description));
        Assert.True(saved.Style.ContentEquals(imported.Style));
        Assert.Equal("Product docs.tinyclips-style.json", StudioStyleFile.SuggestedFileName("Product docs"));
    }

    [Fact]
    public void Import_CanNameTheStyle_RefusesANameInUse_AndRefusesAFileThatIsNotAStyle()
    {
        var catalog = NewCatalog();
        var text = StudioStyleFile.Write("Imported", null, Styled());

        Assert.Equal("Renamed", catalog.Import(text, " Renamed ").Name);
        Assert.Equal("Imported", catalog.Import(text, "  ").Name);
        Refused(StudioStyleCatalogError.NameInUse, () => catalog.Import(text));
        var invalid = Assert.Throws<StudioStyleInvalidException>(() => catalog.Import("{\"format\":\"nope\",\"version\":1,\"name\":\"X\"}"));
        Assert.Contains("format", invalid.Message);

        Assert.Equal(["Renamed", "Imported"], catalog.Styles.Select(style => style.Name));
    }

    [Fact]
    public void Changed_IsRaisedAfterEveryChange_AndNotAfterARefusal()
    {
        var catalog = NewCatalog();
        var raised = 0;
        catalog.Changed += (_, _) => raised++;

        var saved = catalog.Create("Docs", Styled());
        catalog.SetDefault(saved.Id);
        catalog.SetDefault(saved.Id);
        Refused(StudioStyleCatalogError.NameInUse, () => catalog.Create("docs", Styled()));
        catalog.Delete(saved.Id);

        Assert.Equal(3, raised);
    }

    [Fact]
    public void Reload_PicksUpAnotherWriter_AndRaisesChangedOnlyWhenTheFileDiffers()
    {
        var mine = NewCatalog();
        Assert.Empty(mine.Styles);
        var raised = 0;
        mine.Changed += (_, _) => raised++;

        mine.Reload();
        Assert.Equal(0, raised);

        NewCatalog().Create("Elsewhere", Styled());
        mine.Reload();
        mine.Reload();

        Assert.Equal(1, raised);
        Assert.Equal("Elsewhere", Assert.Single(mine.Styles).Name);
    }

    [Fact]
    public void Values_AreBroughtInsideTheirRanges_WhenSaved_Imported_AndReadFromTheFile()
    {
        var wild = new StudioStyle
        {
            Canvas = new StudioStyleCanvas { Padding = 2, Background = new StudioStyleBackground { GradientDirectionDegrees = -10, Primary = "#11223344" } },
            Camera = new StudioStyleCamera { BorderWidth = 1 },
            Clicks = new StudioStyleClicks { Size = 4, Duration = 9 },
        };
        var catalog = NewCatalog();

        var created = catalog.Create("Wild", wild);
        var edited = catalog.Edit(created.Id, "Wild", null, wild);
        var imported = catalog.Import(StudioStyleFile.Write("Wild file", null, wild));

        foreach (var saved in new[] { created, edited, imported, Assert.Single(NewCatalog().Styles, style => style.Name == "Wild") })
        {
            Assert.Equal((0.4, 0d, 0.02), (saved.Style.Canvas.Padding, saved.Style.Canvas.Background.GradientDirectionDegrees, saved.Style.Camera.BorderWidth));
            Assert.Equal((10d, 2d, "#112233"), (saved.Style.Clicks.Size, saved.Style.Clicks.Duration, saved.Style.Canvas.Background.Primary));
        }

        var text = File.ReadAllText(FilePath).Replace("\"padding\": 0.4", "\"padding\": 7").Replace("\"size\": 10", "\"size\": 900");
        File.WriteAllText(FilePath, text);

        var reread = Assert.Single(NewCatalog().Styles, style => style.Name == "Wild");
        Assert.Equal((0.4, 200d), (reread.Style.Canvas.Padding, reread.Style.Clicks.Size));
    }

    private const string LegacyLookText =
        """{"canvas":{"aspect":"landscape16x9","padding":0.1,"size":{"width":1920,"height":1080},"background":{"style":"solid","primary":"#112233"}},"screen":{"cornerRadius":0.05,"shadow":0.2,"crop":{"x":0,"y":0,"width":0.5,"height":0.5}},"camera":{"shape":"roundedRectangle","mirror":false}}""";

    [Fact]
    public void AnOldDefaultLook_BecomesTheDefaultStyle_WithTheClickRingsOfTheMouseClicksSettings()
    {
        _settings.LegacyStudioDefaultLook = LegacyLookText;
        _settings.VideoMouseClickColorHex = "#FF0000";
        _settings.VideoMouseClickSize = 64;
        var catalog = NewCatalog();

        Assert.Equal(StudioLegacyLookOutcome.Migrated, StudioLegacyLook.Migrate(catalog, _settings));

        var saved = Assert.Single(catalog.Styles);
        Assert.Equal(StudioLegacyLook.StyleName, saved.Name);
        Assert.Same(saved, catalog.DefaultStyle);
        Assert.Equal((StudioCanvasAspect.Landscape16X9, 0.1, StudioBackgroundStyle.Solid, "#112233"),
            (saved.Style.Canvas.Aspect, saved.Style.Canvas.Padding, saved.Style.Canvas.Background.Style, saved.Style.Canvas.Background.Primary));
        Assert.Equal((0.05, 0.2, StudioCameraShape.RoundedRectangle, false),
            (saved.Style.Screen.CornerRadius, saved.Style.Screen.Shadow, saved.Style.Camera.Shape, saved.Style.Camera.Mirror));
        Assert.Equal(("#FF0000", 64d), (saved.Style.Clicks.Color, saved.Style.Clicks.Size));
        Assert.Null(_settings.LegacyStudioDefaultLook);
    }

    [Fact]
    public void AnOldDefaultLook_KeepsAnAlreadyConfiguredDefault_AndTakesAFreeName()
    {
        var catalog = NewCatalog();
        var chosen = catalog.Create(StudioLegacyLook.StyleName, Styled());
        catalog.SetDefault(chosen.Id);
        _settings.LegacyStudioDefaultLook = LegacyLookText;

        Assert.Equal(StudioLegacyLookOutcome.Migrated, StudioLegacyLook.Migrate(catalog, _settings));

        Assert.Equal([StudioLegacyLook.StyleName, StudioLegacyLook.StyleName + " 2"], catalog.Styles.Select(style => style.Name));
        Assert.Equal(chosen.IdText, _settings.StudioDefaultStyleId);
    }

    [Fact]
    public void AnOldDefaultLook_IsMovedOnce()
    {
        _settings.LegacyStudioDefaultLook = LegacyLookText;
        var catalog = NewCatalog();

        Assert.Equal(StudioLegacyLookOutcome.Migrated, StudioLegacyLook.Migrate(catalog, _settings));
        Assert.Equal(StudioLegacyLookOutcome.None, StudioLegacyLook.Migrate(catalog, _settings));

        Assert.Single(catalog.Styles);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"canvas":{"padding":"wide"}}""")]
    public void TextThatIsNotALook_IsDropped(string text)
    {
        _settings.LegacyStudioDefaultLook = text;
        var catalog = NewCatalog();

        Assert.Equal(StudioLegacyLookOutcome.Discarded, StudioLegacyLook.Migrate(catalog, _settings));

        Assert.Empty(catalog.Styles);
        Assert.Null(_settings.LegacyStudioDefaultLook);
    }

    [Fact]
    public void AnOldDefaultLook_IsKeptForTheNextStart_WhileTheSavedStylesCannotBeWritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "not json");
        _settings.LegacyStudioDefaultLook = LegacyLookText;

        Assert.Equal(StudioLegacyLookOutcome.Deferred, StudioLegacyLook.Migrate(NewCatalog(), _settings));

        Assert.Equal(LegacyLookText, _settings.LegacyStudioDefaultLook);
        Assert.Equal("not json", File.ReadAllText(FilePath));
    }

    [Fact]
    public void NoOldDefaultLook_ChangesNothing()
    {
        var catalog = NewCatalog();

        Assert.Equal(StudioLegacyLookOutcome.None, StudioLegacyLook.Migrate(catalog, _settings));

        Assert.Empty(catalog.Styles);
        Assert.False(File.Exists(FilePath));
    }

    private static StudioStyle Styled(double padding = 0.2) => new()
    {
        Canvas = new StudioStyleCanvas
        {
            Padding = padding,
            MarkDefaults = new StudioMarkDefaults { Arrow = new StudioArrowMarkDefaults { Fill = "#F97316" } },
        },
        Screen = new StudioStyleScreen { Shadow = 0.9 },
        Captions = new StudioStyleCaptions { Size = StudioCaptionSize.Large },
    };

    private StudioStyleCatalog NewCatalog() => new(FilePath, _settings);

    private static StudioStyleCatalogException Refused(StudioStyleCatalogError error, Action action)
    {
        var refused = Assert.Throws<StudioStyleCatalogException>(action);
        Assert.Equal(error, refused.Error);
        return refused;
    }

    private sealed class TestSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typedValue ? typedValue : defaultValue;

        public void Set<T>(string key, T value) => _values[key] = value is null ? string.Empty : value;
    }
}
