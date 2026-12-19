using TinyClips.App.Models.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Tests;

/// <summary>The Captions panel's values: its list, what is typed into the box, and importing and exporting.</summary>
public sealed class StudioViewModelCaptionTests : StudioViewModelTestBase
{
    private const string TwoCues = "1\n00:00:03,000 --> 00:00:04,000\nSecond\n\n2\n00:00:01,000 --> 00:00:02,000\nFirst\n";

    private static StudioProject WithCues(StudioProject project) => project with
    {
        Captions = new StudioCaptions
        {
            Cues =
            [
                new StudioCaptionCue { Id = "later", Start = 3, End = 4, Text = "Second" },
                new StudioCaptionCue { Id = "earlier", Start = 1, End = 2, Text = "First" },
            ],
        },
    };

    [Fact]
    public async Task TheListIsInTimeOrder_AndIsTheSameListUntilACueChanges()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));

        var rows = viewModel.CaptionRows;

        Assert.Equal(["First", "Second"], rows.Select(static row => row.Text));
        Assert.Equal([1, 0], rows.Select(static row => row.Index));
        Assert.Equal("1.0 to 2.0 seconds: First", rows[0].ToString());
        Assert.Same(rows, viewModel.CaptionRows);
        Assert.Equal("2 captions", viewModel.CaptionCountText);
        Assert.False(viewModel.IsCaptionEmptyHintVisible);
    }

    [Fact]
    public async Task AProjectWithNoCaptions_SaysHowToAddThem_AndHasNothingToExportOrFix()
    {
        var viewModel = await OpenAsync(CreateProject());

        Assert.Empty(viewModel.CaptionRows);
        Assert.Equal("No captions yet", viewModel.CaptionCountText);
        Assert.True(viewModel.IsCaptionEmptyHintVisible);
        Assert.True(viewModel.CanImportCaptions);
        Assert.False(viewModel.CanExportCaptions);
        Assert.False(viewModel.CanFixCaptions);
        Assert.False(viewModel.HasCaptions);
    }

    [Fact]
    public async Task ChoosingARow_SelectsItsCue_AndMovesThePlayheadThere()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));

        viewModel.SelectCaptionRow(1);

        Assert.True(viewModel.HasSelectedCaption);
        Assert.Equal(1, viewModel.SelectedCaptionRow);
        Assert.Equal("Second", viewModel.SelectedCaptionText);
        Assert.Equal("3.0 to 4.0 seconds", viewModel.SelectedCaptionTimeText);
        Assert.Equal(3, viewModel.Playhead, Precision);

        viewModel.SelectCaptionRow(-1);
        Assert.False(viewModel.HasSelectedCaption);
        Assert.Equal(-1, viewModel.SelectedCaptionRow);
    }

    [Fact]
    public async Task WhatIsTyped_GoesInWhenTheBoxIsLeft_AsOneUndoStep()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.SelectCaptionRow(0);

        viewModel.SetPendingCaptionText("F");
        viewModel.SetPendingCaptionText("Fi");
        viewModel.SetPendingCaptionText("Changed");
        Assert.Equal("First", viewModel.Project!.Captions.Cues[1].Text);

        // A refresh of the box while someone types in it does not put the old text back.
        Assert.Equal("Changed", viewModel.SelectedCaptionText);

        viewModel.CommitCaptionText();

        Assert.Equal("Changed", viewModel.Project!.Captions.Cues[1].Text);
        Assert.Equal(0, viewModel.SelectedCaptionRow);
        Assert.Equal("Changed", viewModel.CaptionRows[0].Text);

        viewModel.Undo();
        Assert.Equal("First", viewModel.Project!.Captions.Cues[1].Text);
    }

    [Fact]
    public async Task WhatIsTyped_GoesToTheCueItWasTypedFor_WhenAnotherIsChosen()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Changed");

        viewModel.SelectCaptionRow(1);

        Assert.Equal("Changed", viewModel.Project!.Captions.Cues[1].Text);
        Assert.Equal("Second", viewModel.Project!.Captions.Cues[0].Text);
        Assert.Equal("Second", viewModel.SelectedCaptionText);
    }

    [Fact]
    public async Task TheBoxBeingRefreshed_IsNothingTyped_SoARedoShowsInIt()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Changed");
        viewModel.CommitCaptionText();
        viewModel.Undo();

        // The box is given the cue's text again, which raises its TextChanged.
        viewModel.SetPendingCaptionText("First");
        viewModel.Redo();

        Assert.Equal("Changed", viewModel.SelectedCaptionText);
        viewModel.CommitCaptionText();
        Assert.Equal("Changed", viewModel.Project!.Captions.Cues[1].Text);
    }

    [Fact]
    public async Task WhatIsTyped_IsNotLost_WhenTheWindowAsksWhatToSayOnClosing()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Changed");

        _ = viewModel.GetClosePrompt();

        Assert.Equal("Changed", viewModel.Project!.Captions.Cues[1].Text);
    }

    [Fact]
    public async Task DeletingTheSelectedCaption_DropsWhatWasTypedForIt()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Changed");

        viewModel.RemoveSelectedCaption();
        viewModel.CommitCaptionText();

        Assert.Equal(["Second"], viewModel.CaptionRows.Select(static row => row.Text));
        Assert.False(viewModel.HasSelectedCaption);
    }

    [Fact]
    public async Task Importing_PutsTheCuesOfTheChosenFileInPlace_AndSaysHowMany()
    {
        var viewModel = await OpenAsync(CreateProject());
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.srt");
        File.WriteAllText(file, TwoCues + "\nnot a block\n");
        var heard = new List<string>();
        viewModel.Announced += (_, e) => heard.Add(e.Message);
        viewModel.ChooseCaptionFile = () => Task.FromResult<string?>(file);
        try
        {
            await viewModel.ImportCaptionsAsync(StudioCaptionTiming.Recording);
        }
        finally
        {
            File.Delete(file);
        }

        Assert.Equal(["First", "Second"], viewModel.CaptionRows.Select(static row => row.Text));
        Assert.Contains("Imported 2 captions. 1 block could not be read.", heard);
        Assert.True(viewModel.CanExportCaptions);
    }

    [Fact]
    public async Task AFileWithNoCues_ChangesNothing_AndSaysSo()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.srt");
        File.WriteAllText(file, "Just some words.\n");
        viewModel.ChooseCaptionFile = () => Task.FromResult<string?>(file);
        try
        {
            await viewModel.ImportCaptionsAsync(StudioCaptionTiming.Recording);
        }
        finally
        {
            File.Delete(file);
        }

        Assert.Equal(2, viewModel.CaptionRows.Count);
        Assert.Equal(StudioCaptionNoticeKind.Problem, viewModel.CaptionNoticeKind);
        Assert.Equal(StudioCaptionText.NothingToImport, viewModel.CaptionNoticeMessage);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task ChoosingNoFile_ChangesNothing()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.ChooseCaptionFile = () => Task.FromResult<string?>(null);

        await viewModel.ImportCaptionsAsync(StudioCaptionTiming.Recording);

        Assert.Equal(2, viewModel.CaptionRows.Count);
        Assert.True(viewModel.CanImportCaptions);
    }

    [Fact]
    public async Task Exporting_WritesTheCaptionsTheVideoHas_InTheFormatAskedFor()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        var folder = Directory.CreateTempSubdirectory("tinyclips-captions-").FullName;
        var asked = new List<string>();
        viewModel.ChooseCaptionExportFile = (_, name, _) =>
        {
            asked.Add(name);
            return Task.FromResult<string?>(Path.Combine(folder, name));
        };
        try
        {
            await viewModel.ExportCaptionsAsync(StudioCaptionFormat.Vtt);

            Assert.EndsWith(".vtt", asked[0], StringComparison.Ordinal);
            var text = File.ReadAllText(Path.Combine(folder, asked[0]));
            Assert.StartsWith("WEBVTT\n\n00:00:01.000 --> 00:00:02.000\nFirst\n", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task FinishedImportCanBeCorrectedAndAppliedWithoutARecognizerAndNeverWritesClipWords()
    {
        var id = CreateProject(WithCues);
        var viewModel = await OpenAsync(id, enableTimelineImports: true);
        var input = Path.Combine(Projects.RootDirectory, "Edited.srt");
        File.WriteAllText(input, "1\n00:00:01,250 --> 00:00:01,750\nSave\n\n2\n00:00:03,000 --> 00:00:04,000\nDone\n");
        viewModel.ChooseCaptionFile = () => Task.FromResult<string?>(input);
        Assert.False(viewModel.CanGenerateCaptions);
        await viewModel.ImportCaptionsAsync(StudioCaptionTiming.EditedVideo, StudioCaptionInput.FinishedVideo);
        Assert.True(viewModel.HasFinishedCaptionDraft);
        Assert.Equal("First", viewModel.CaptionDraftCurrentText);
        Assert.Equal("Save", viewModel.CaptionDraftText);
        viewModel.SetPendingDraftCaptionText("Click Save");
        viewModel.SelectNextDraftCaption();
        Assert.Equal("Second", viewModel.CaptionDraftCurrentText);
        Assert.Equal("Done", viewModel.CaptionDraftText);
        viewModel.SelectPreviousDraftCaption();
        Assert.Equal("Click Save", viewModel.CaptionDraftText);
        Assert.False(viewModel.CanUndo);

        viewModel.ConfirmFinishedCaptionUpgrade = draft =>
        {
            Assert.True(draft.RequiresConversion);
            Assert.False(draft.RequiresCopy);
            return Task.FromResult(false);
        };
        await viewModel.ApplyFinishedCaptionsAsync();
        Assert.True(viewModel.HasFinishedCaptionDraft);
        Assert.Equal(1, Projects.Load(id).SchemaVersion);
        viewModel.ConfirmFinishedCaptionUpgrade = _ => Task.FromResult(true);
        await viewModel.ApplyFinishedCaptionsAsync();
        Pump();
        Assert.False(viewModel.HasFinishedCaptionDraft);
        Assert.True(viewModel.UsesFinishedCaptions);
        Assert.Equal(["Click Save", "Done"], viewModel.CaptionRows.Select(row => row.Text));
        Assert.False(viewModel.AreCaptionsDrawn);
        Assert.True(viewModel.CanExportCaptions);
        Assert.Equal(4, Projects.Load(id).SchemaVersion);

        foreach (var format in new[] { StudioCaptionFormat.Srt, StudioCaptionFormat.Vtt })
        {
            var output = Path.ChangeExtension(input, $"export{StudioCaptionFiles.GetExtension(format)}");
            viewModel.ChooseCaptionExportFile = (_, _, _) => Task.FromResult<string?>(output);
            await viewModel.ExportCaptionsAsync(format);
            var cues = StudioCaptionFiles.Read(File.ReadAllText(output)).Cues;
            Assert.Equal(["Click Save", "Done"], cues.Select(cue => cue.Text));
            Assert.Equal(1.25, cues[0].Start, Precision);
        }

        viewModel.Undo();
        Pump();
        Assert.Equal(1, viewModel.Manifest!.SchemaVersion);
        Assert.Equal(["First", "Second"], viewModel.CaptionRows.Select(row => row.Text));
        Assert.False(viewModel.CanUndo);
    }

    [Fact]
    public async Task FirstFinishedTrackOnANativeRecordingNeedsNoUpgradeAndUndoKeepsTheTimeline()
    {
        var id = CreateNativeRecording();
        var view = await OpenAsync(id, enableTimelineImports: true);
        var original = Assert.Single(view.Manifest!.Timeline!.Clips).Id;
        Assert.Equal((int)StudioCaptionInput.SelectedRecording, view.CaptionInputIndex);
        Assert.False(view.HasFinishedCaptions);
        var input = Path.Combine(Projects.RootDirectory, "First.srt");
        File.WriteAllText(input, TwoCues);
        view.ChooseCaptionFile = () => Task.FromResult<string?>(input);
        view.ConfirmFinishedCaptionUpgrade = _ => throw new InvalidOperationException("Already v4");
        await view.ImportCaptionsAsync(StudioCaptionTiming.EditedVideo, StudioCaptionInput.FinishedVideo);
        Assert.True(view.HasFinishedCaptionDraft);
        Assert.Null(Projects.Load(id).Timeline!.FinishedCaptions);
        await view.ApplyFinishedCaptionsAsync();
        Pump();
        Assert.True(view.UsesFinishedCaptions);
        Assert.False(view.AreCaptionsDrawn);
        Assert.Equal(["First", "Second"], view.CaptionRows.Select(row => row.Text));
        Assert.Empty(view.Project!.Captions.Cues);
        Assert.True(Projects.Load(id).Timeline!.FinishedCaptions!.Active);
        view.Undo();
        Pump();
        Assert.False(view.HasFinishedCaptions);
        Assert.False(view.CanUndo);
        await CloseAsync(view);
        var reopened = Projects.Load(id);
        Assert.Equal(4, reopened.SchemaVersion);
        Assert.Null(reopened.Timeline!.FinishedCaptions);
        Assert.Equal(original, Assert.Single(reopened.Timeline.Clips).Id);
    }

    [Fact]
    public async Task SwitchingOutputKeepsIndependentLooksAndStaleTextAvailableOnlyForManualReview()
    {
        var viewModel = await OpenAsync(CreateProject(WithFinishedCaptions), new StudioBoundControls());
        Assert.True(viewModel.UsesFinishedCaptions);
        viewModel.AreCaptionsDrawn = true;
        viewModel.CaptionSizeIndex = (int)StudioCaptionSize.Large;
        viewModel.CaptionPositionIndex = (int)StudioCaptionPosition.Top;
        viewModel.UseClipCaptions();
        Assert.False(viewModel.AreCaptionsDrawn);
        Assert.Equal(["First", "Second"], viewModel.CaptionRows.Select(row => row.Text));
        viewModel.UseFinishedCaptions();
        Assert.True(viewModel.AreCaptionsDrawn);
        Assert.Equal((int)StudioCaptionSize.Large, viewModel.CaptionSizeIndex);
        Assert.Equal((int)StudioCaptionPosition.Top, viewModel.CaptionPositionIndex);
        Assert.Equal("Saved", Assert.Single(viewModel.CaptionRows).Text);
        viewModel.IsMuted = true;
        Assert.True(viewModel.IsCaptionReviewRequired);
        Assert.Contains("Audio changed — review captions.", Announcements);
        Assert.False(viewModel.CanExportCaptions);
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Corrected");
        viewModel.MarkFinishedCaptionsReviewed();
        Assert.False(viewModel.IsCaptionReviewRequired);
        Assert.True(viewModel.CanExportCaptions);
        Assert.Equal("Corrected", Assert.Single(viewModel.CaptionRows).Text);
        viewModel.Undo();
        Assert.True(viewModel.IsCaptionReviewRequired);
        Assert.False(viewModel.CanExportCaptions);
        Assert.Equal("Corrected", Assert.Single(viewModel.CaptionRows).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubtitlePickerCannotLeakSourceWordsOrOverwriteAFileAfterTheOutputChanges(bool switchToClips)
    {
        var viewModel = await OpenAsync(CreateProject(WithFinishedCaptions));
        var file = Path.Combine(Projects.RootDirectory, "Existing.srt");
        File.WriteAllText(file, "Existing file");
        viewModel.ChooseCaptionExportFile = (_, _, _) =>
        {
            if (switchToClips) viewModel.UseClipCaptions();
            else viewModel.IsMuted = true;
            return Task.FromResult<string?>(file);
        };
        await viewModel.ExportCaptionsAsync(StudioCaptionFormat.Srt);
        Assert.Equal("Existing file", File.ReadAllText(file));
        Assert.Equal(StudioCaptionNoticeKind.Problem, viewModel.CaptionNoticeKind);
    }

    private static StudioProject WithFinishedCaptions(StudioProject project)
    {
        var timeline = StudioTimelineEditing.ToTimelineProject(WithCues(project));
        return StudioFinishedCaptionTrack.Apply(timeline, "en",
            [new() { Start = 1.25, End = 2, Text = "Saved" }], StudioFinishedCaptionTrack.Fingerprint(timeline));
    }

    [Fact]
    public async Task Rows_MarkTheirProblems_AndTheHeaderCountsTheCaptionsWithThem()
    {
        var viewModel = await OpenAsync(CreateProject(project => project with
        {
            Captions = new StudioCaptions
            {
                Cues =
                [
                    new StudioCaptionCue { Start = 1, End = 1.2, Text = "  Hi  " },
                    new StudioCaptionCue { Start = 3, End = 5, Text = "Fine" },
                    new StudioCaptionCue { Start = 6, End = 8, Text = "Extra  space" },
                ],
            },
        }));

        var rows = viewModel.CaptionRows;
        Assert.True(rows[0].HasProblems);
        Assert.Equal("2", rows[0].ProblemBadgeText);
        Assert.False(rows[1].HasProblems);
        Assert.Equal(string.Empty, rows[2].ProblemBadgeText);
        Assert.True(rows[2].HasProblems);
        Assert.Equal("2", viewModel.CaptionProblemCountText);
        Assert.StartsWith(viewModel.CaptionCheckText, viewModel.CaptionProblemsToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoFix_ChangesTheCues_AndSaysWhatItDid()
    {
        var viewModel = await OpenAsync(CreateProject(project => project with
        {
            Captions = new StudioCaptions { Cues = [new StudioCaptionCue { Start = 1, End = 1.2, Text = "Hi" }] },
        }));
        var heard = new List<string>();
        viewModel.Announced += (_, e) => heard.Add(e.Message);
        Assert.True(viewModel.CanFixCaptions);
        Assert.Equal("1 too short", viewModel.CaptionCheckText);

        viewModel.FixCaptions();

        Assert.Equal(StudioCaptionText.NoProblems, viewModel.CaptionCheckText);
        Assert.False(viewModel.CanFixCaptions);
        Assert.Contains("Made 1 fix.", heard);
        Assert.Equal("Made 1 fix.", viewModel.CaptionNoticeMessage);

        Time.Advance(StudioCaptionNotice.ShownFor);
        Pump();
        Assert.False(viewModel.IsCaptionNoticeOpen);
    }

    [Fact]
    public async Task EachRow_SaysWhatTheChecksFoundInIt()
    {
        var viewModel = await OpenAsync(CreateProject(static project => project with
        {
            Captions = new StudioCaptions
            {
                Cues =
                [
                    new StudioCaptionCue { Id = "short", Start = 1, End = 1.2, Text = "Hi" },
                    new StudioCaptionCue { Id = "fine", Start = 3, End = 5, Text = "Fine" },
                ],
            },
        }));

        var rows = viewModel.CaptionRows;

        Assert.Equal("Too short to read", rows[0].ProblemText);
        Assert.Equal("0:01.0 \u2013 0:01.2", rows[0].TimeText);
        Assert.Equal("1.0 to 1.2 seconds: Hi. Too short to read", rows[0].ToString());
        Assert.False(rows[1].HasProblems);

        viewModel.SelectCaptionRow(0);
        Assert.Equal("Too short to read", viewModel.SelectedCaptionProblemText);
        Assert.Equal("0:01.0", viewModel.SelectedCaptionStartText);
        Assert.Equal("0:01.2", viewModel.SelectedCaptionEndText);
    }

    [Fact]
    public async Task Searching_ShowsOnlyTheCuesThatHaveIt_AndMarksWhereItIs()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.SelectCaptionRow(1);

        viewModel.SetCaptionSearchText("  S\u00C9C ");

        var found = Assert.Single(viewModel.CaptionRows);
        Assert.Equal("Second", found.Text);
        Assert.Equal([new StudioTextRange(0, 3)], found.Highlights);
        Assert.Equal("1 of 2", viewModel.CaptionSearchCountText);
        Assert.Equal(0, viewModel.SelectedCaptionRow);
        Assert.False(viewModel.IsCaptionNoMatchesVisible);

        viewModel.SetCaptionSearchText("nothing");

        Assert.Empty(viewModel.CaptionRows);
        Assert.Equal(-1, viewModel.SelectedCaptionRow);
        Assert.True(viewModel.HasSelectedCaption);
        Assert.True(viewModel.IsCaptionNoMatchesVisible);
        Assert.Equal("No captions contain \u201Cnothing\u201D.", viewModel.CaptionNoMatchesText);

        viewModel.SetCaptionSearchText(string.Empty);

        Assert.Equal(["First", "Second"], viewModel.CaptionRows.Select(static row => row.Text));
        Assert.All(viewModel.CaptionRows, static row => Assert.Empty(row.Highlights));
        Assert.Equal(string.Empty, viewModel.CaptionSearchCountText);
    }

    [Fact]
    public async Task TheRowAtThePlayhead_IsMarked_AndSaidOnlyWhenItChanges()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        var rows = viewModel.CaptionRows;
        var raised = new List<string?>();
        viewModel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        viewModel.Scrub(1.5);
        viewModel.Scrub(1.6);

        Assert.Same(rows[0], viewModel.CurrentCaptionRow);
        Assert.True(rows[0].IsCurrent);
        Assert.Single(raised, static name => name == nameof(TinyClips.App.ViewModels.Studio.StudioViewModel.CurrentCaptionRow));

        viewModel.Scrub(2.5);

        Assert.Null(viewModel.CurrentCaptionRow);
        Assert.All(rows, static row => Assert.False(row.IsCurrent));
    }

    [Fact]
    public async Task TheSelectedCaption_CanBeSplitMergedRetimedAndDeleted_EachSaidAloud()
    {
        var viewModel = await OpenAsync(CreateProject(static project => project with
        {
            Captions = new StudioCaptions
            {
                Cues =
                [
                    new StudioCaptionCue { Id = "long", Start = 1, End = 3, Text = "Hello there" },
                    new StudioCaptionCue { Id = "next", Start = 4, End = 5, Text = "Bye" },
                ],
            },
        }));
        viewModel.SelectCaptionRow(0);
        viewModel.Scrub(2);
        Assert.True(viewModel.CanSplitSelectedCaption);

        viewModel.SplitSelectedCaption();

        Assert.Equal(["Hello", "there", "Bye"], viewModel.CaptionRows.Select(static row => row.Text));
        Assert.Equal(1, viewModel.SelectedCaptionRow);
        Assert.Contains(StudioCaptionPanelText.SplitMessage, Announcements);

        viewModel.SetPendingCaptionText("there you");
        viewModel.MergeSelectedCaption();

        Assert.Equal(["Hello", "there you Bye"], viewModel.CaptionRows.Select(static row => row.Text));
        Assert.Contains(StudioCaptionPanelText.MergedMessage, Announcements);
        Assert.False(viewModel.CanMergeSelectedCaption);

        viewModel.NudgeCaptionStartLater();

        Assert.Equal("0:02.1", viewModel.SelectedCaptionStartText);
        Assert.Contains(viewModel.SelectedCaptionTimeText, Announcements);

        viewModel.Scrub(4.5);
        viewModel.MoveCaptionEndToPlayhead();

        Assert.Equal("0:04.5", viewModel.SelectedCaptionEndText);
        Assert.Equal(4.5, viewModel.Playhead, Precision);

        viewModel.RemoveSelectedCaption();

        Assert.Equal(["Hello"], viewModel.CaptionRows.Select(static row => row.Text));
        Assert.Contains(StudioCaptionPanelText.DeletedMessage, Announcements);
        Assert.False(viewModel.CanEditSelectedCaption);
    }

    [Fact]
    public async Task Done_KeepsWhatWasTyped_AndLetsGoOfTheCaption()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Typed");

        viewModel.DeselectCaption();

        Assert.False(viewModel.HasSelectedCaption);
        Assert.Equal("Typed", viewModel.CaptionRows[0].Text);
    }

    [Fact]
    public async Task AnAgentsEdit_WhileSomethingIsBeingTyped_KeepsWhatWasTyped_AndIsTurnedAway()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));
        var read = viewModel.Project!;
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Typed");

        Assert.False(viewModel.ApplyAutomationProject(read with { Captions = new StudioCaptions() }, read.ModifiedAt));
        Assert.Equal("Typed", viewModel.CaptionRows[0].Text);

        var current = viewModel.Project!;
        Assert.True(viewModel.ApplyAutomationProject(current with { Captions = new StudioCaptions() }, current.ModifiedAt));
        Assert.Empty(viewModel.CaptionRows);
    }

    [Fact]
    public async Task DrawingCaptions_IsOffUntilAskedFor_WithTheDefaultsOfTheFormat()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));

        Assert.False(viewModel.AreCaptionsDrawn);
        Assert.Equal((int)StudioCaptionSize.Medium, viewModel.CaptionSizeIndex);
        Assert.Equal((int)StudioCaptionPosition.Bottom, viewModel.CaptionPositionIndex);
        Assert.Equal((int)StudioCaptionAppearance.ClassicOutline, viewModel.CaptionAppearanceIndex);
    }

    [Fact]
    public async Task EachChoiceOfHowCaptionsAreDrawn_GoesInTheProject_AsOneEdit_ThatCanBeUndone()
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));

        viewModel.AreCaptionsDrawn = true;
        Pump();
        viewModel.CaptionSizeIndex = (int)StudioCaptionSize.Large;
        Pump();
        viewModel.CaptionPositionIndex = (int)StudioCaptionPosition.Top;
        Pump();
        viewModel.CaptionAppearanceIndex = (int)StudioCaptionAppearance.BoldImpact;
        Pump();

        Assert.Equal(4, Preview.Updates.Count);
        var overlay = viewModel.Project!.Overlays.Captions;
        Assert.True(overlay.Enabled);
        Assert.Equal(StudioCaptionSize.Large, overlay.Size);
        Assert.Equal(StudioCaptionPosition.Top, overlay.Position);
        Assert.Equal(StudioCaptionAppearance.BoldImpact, overlay.Appearance);

        viewModel.Undo();
        Pump();

        Assert.Equal((int)StudioCaptionAppearance.ClassicOutline, viewModel.CaptionAppearanceIndex);
        Assert.Equal((int)StudioCaptionPosition.Top, viewModel.CaptionPositionIndex);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(99)]
    public async Task AChoiceThatIsNotInTheList_ChangesNothing(int choice)
    {
        var viewModel = await OpenAsync(CreateProject(WithCues));

        viewModel.CaptionSizeIndex = choice;
        viewModel.CaptionPositionIndex = choice;
        viewModel.CaptionAppearanceIndex = choice;
        Pump();

        Assert.Empty(Preview.Updates);
        Assert.Equal((int)StudioCaptionSize.Medium, viewModel.CaptionSizeIndex);
    }
}
