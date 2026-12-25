import XCTest
@testable import TinyClips

final class StudioStyleUITests: XCTestCase {
    private func style(_ change: (inout StudioStyle) -> Void) -> StudioStyle {
        var style = StudioStyle.builtIn
        change(&style)
        return style
    }

    // MARK: - Sample layout

    func testSampleLayoutMatchesTheLayoutResolver() {
        let draft = style {
            $0.canvas.aspect = .landscape16x9
            $0.canvas.padding = 0.12
            $0.screen.cornerRadius = 0.05
            $0.screen.shadow = 0.8
            $0.camera.shape = .roundedRectangle
            $0.camera.borderWidth = 0.01
        }
        let layout = StudioStyleSampleLayout(style: draft)
        let project = StudioStyleSampleLayout.project(for: draft)
        let canvas = StudioCanvasMath.naturalCanvas(project: project)
        let frame = StudioLayoutResolver.resolve(project: project, time: StudioStyleSampleLayout.sampleTime,
                                                 canvasWidth: canvas.width, canvasHeight: canvas.height)
        XCTAssertEqual(layout.canvas, canvas)
        XCTAssertEqual(layout.screen, frame.screen)
        XCTAssertEqual(layout.camera, frame.camera)
        XCTAssertEqual(layout.size.width / layout.size.height, 16.0 / 9.0, accuracy: 0.001)
        XCTAssertEqual(layout.screen?.cornerRadius, frame.screen?.cornerRadius)
    }

    func testSampleMarksTakeTheStylesColorsAndEverythingIsDrawn() {
        let draft = style {
            $0.canvas.markDefaults.arrow.fill = "#00FF00"
            $0.canvas.markDefaults.callout.textColor = "#123456"
            $0.canvas.markDefaults.text.fillOpacity = 0.4
        }
        let layout = StudioStyleSampleLayout(style: draft)
        XCTAssertEqual(layout.arrow?.resolved.fill, "#00FF00")
        XCTAssertEqual(layout.callout?.resolved.textColor, "#123456")
        XCTAssertEqual(layout.text?.resolved.fillOpacity ?? 0, 0.4, accuracy: 0.0001)
        XCTAssertNotNil(layout.callout?.box)
        XCTAssertNotNil(layout.text?.box)
        XCTAssertNotNil(layout.shape)
        XCTAssertNotNil(layout.clickEffect)
        XCTAssertNotNil(layout.camera)
    }

    func testSampleLineFollowsTheArrowUntilItHasAColorAndTheSampleShowsThePointerAndCalloutShape() {
        let followed = StudioStyleSampleLayout(style: style { $0.canvas.markDefaults.arrow.fill = "#00FF00" })
        XCTAssertEqual(followed.line?.resolved.fill, "#00FF00")
        let own = StudioStyleSampleLayout(style: style {
            $0.canvas.markDefaults.arrow.fill = "#00FF00"
            $0.canvas.markDefaults.line.fill = "#0000FF"
            $0.canvas.markDefaults.pointer.fill = "#FF0000"
            $0.canvas.markDefaults.pointer.fillOpacity = 0.5
            $0.canvas.markDefaults.callout.calloutShape = .thought
        })
        XCTAssertEqual(own.line?.resolved.fill, "#0000FF")
        XCTAssertEqual(own.pointer?.resolved.fill, "#FF0000")
        XCTAssertEqual(own.pointer?.resolved.fillOpacity ?? 0, 0.5, accuracy: 0.0001)
        XCTAssertEqual(own.callout?.resolved.calloutShape, .thought)
        XCTAssertNotNil(own.callout?.box)
    }

    func testSampleDrawsTheChosenClickStyle() {
        let ring = StudioStyleSampleLayout(style: style { $0.clicks.style = .ring })
        let confetti = StudioStyleSampleLayout(style: style { $0.clicks.style = .confetti })
        XCTAssertEqual(ring.clickEffect?.style, .ring)
        XCTAssertEqual(ring.clickEffect?.primitives.count, 1)
        XCTAssertEqual(confetti.clickEffect?.style, .confetti)
        XCTAssertEqual(confetti.clickEffect?.primitives.count, StudioRenderGeometry.confettiPieceCount)
    }

    func testCaptionPositionAndSizeMoveTheCaption() {
        let bottom = StudioStyleSampleLayout(style: style { $0.captions.position = .bottom; $0.captions.size = .small })
        let top = StudioStyleSampleLayout(style: style { $0.captions.position = .top; $0.captions.size = .large })
        XCTAssertLessThan(top.caption.top, bottom.caption.top)
        XCTAssertGreaterThan(top.caption.style.textHeight, bottom.caption.style.textHeight)
    }

    // MARK: - What will change

    func testRowsMarkEachSectionThatWouldChange() {
        let current = StudioStyle.builtIn
        var target = StudioStyle.builtIn
        target.canvas.background.primary = "#112233"
        target.canvas.padding = 0.2
        target.screen.shadow = 0.1
        target.camera.mirror.toggle()
        target.canvas.markDefaults.arrow.fill = "#00FF00"
        target.clicks.size = 90
        target.pointer.size = 2
        target.captions.position = .top
        let rows = StudioStyleChanges.rows(current: current, style: target, hasImageBackground: false)
        XCTAssertEqual(rows.map(\.section), StudioStyleSection.allCases)
        XCTAssertTrue(rows.allSatisfy { $0.state == .willChange })
        XCTAssertEqual(StudioStyleChanges.defaultSelection(rows), StudioStyleSection.defaultSections)
    }

    func testOnlyThePointerRowChangesForAPointerOnlyDifference() {
        var target = StudioStyle.builtIn
        target.pointer.clickBounce = true
        let rows = StudioStyleChanges.rows(current: .builtIn, style: target, hasImageBackground: false)
        XCTAssertEqual(rows.filter { $0.state == .willChange }.map(\.section), [.pointer])
        XCTAssertEqual(StudioStyleChanges.title(.pointer), "Pointer")
    }

    func testRowsReportSectionsThatAlreadyMatch() {
        var target = StudioStyle.builtIn
        target.screen.cornerRadius = 0.1
        let rows = StudioStyleChanges.rows(current: .builtIn, style: target, hasImageBackground: false)
        XCTAssertEqual(rows.first { $0.section == .screen }?.state, .willChange)
        XCTAssertEqual(rows.filter { $0.state == .alreadyMatches }.count, StudioStyleSection.allCases.count - 1)
        XCTAssertEqual(StudioStyleChanges.defaultSelection(rows), [.screen])
        XCTAssertEqual(StudioStyleChanges.stateText(.alreadyMatches), "Already matches")
    }

    func testImageBackgroundIsSkippedAndNotSelectable() {
        var target = StudioStyle.builtIn
        target.canvas.background.primary = "#112233"
        let rows = StudioStyleChanges.rows(current: .builtIn, style: target, hasImageBackground: true)
        let background = rows.first { $0.section == .background }
        XCTAssertEqual(background?.state, .skippedImage)
        XCTAssertEqual(background?.isSelectable, false)
        XCTAssertFalse(StudioStyleChanges.defaultSelection(rows).contains(.background))
        XCTAssertEqual(StudioStyleChanges.stateText(.skippedImage), "Skipped: this project uses an image")
    }

    func testSummaryListsAppliedAndSkippedSections() {
        let report = StudioStyleApplyReport(applied: [.screen, .camera], skipped: [.init(section: .background, reason: .image)])
        let text = StudioStyleChanges.summary(of: report)
        XCTAssertTrue(text.contains("Screen card, Camera"))
        XCTAssertTrue(text.contains("this project uses an image"))
    }

    // MARK: - The Styles button

    func testAFrameOnlyDifferenceStillMatchesTheStyleByDefault() {
        var target = StudioStyle.builtIn
        target.canvas.aspect = .landscape16x9
        target.canvas.padding = 0.2
        var current = target
        current.canvas.padding = 0.05
        XCTAssertTrue(StudioStyleChanges.matchesByDefault(current: current, style: target, hasImageBackground: false))
        current.screen.shadow = 0.9
        XCTAssertFalse(StudioStyleChanges.matchesByDefault(current: current, style: target, hasImageBackground: false))
    }

    func testAnImageBackgroundNeverCountsAsADifference() {
        var target = StudioStyle.builtIn
        target.canvas.background.primary = "#112233"
        XCTAssertFalse(StudioStyleChanges.matchesByDefault(current: .builtIn, style: target, hasImageBackground: false))
        XCTAssertTrue(StudioStyleChanges.matchesByDefault(current: .builtIn, style: target, hasImageBackground: true))
    }

    func testStatusNamesTheChosenStyleAndSaysWhetherTheLookMovedAway() {
        let quiet = StudioSavedStyle(name: "Quiet", style: style { $0.screen.shadow = 0.1 })
        let loud = StudioSavedStyle(name: "Loud", style: style { $0.screen.shadow = 0.9 })
        let styles = [quiet, loud]

        let chosen = StudioStyleChanges.status(current: loud.style, styles: styles, chosenID: loud.id, hasImageBackground: false)
        XCTAssertEqual(chosen, .init(style: loud, isModified: false))

        let moved = StudioStyleChanges.status(current: .builtIn, styles: styles, chosenID: loud.id, hasImageBackground: false)
        XCTAssertEqual(moved, .init(style: loud, isModified: true))
    }

    func testStatusFallsBackToTheFirstMatchingStyleOrToNone() {
        let first = StudioSavedStyle(name: "First", style: style { $0.screen.shadow = 0.1 })
        let twin = StudioSavedStyle(name: "Twin", style: style { $0.screen.shadow = 0.1 })
        let other = StudioSavedStyle(name: "Other", style: style { $0.screen.shadow = 0.9 })
        let styles = [other, first, twin]

        let noChoice = StudioStyleChanges.status(current: first.style, styles: styles, chosenID: nil, hasImageBackground: false)
        XCTAssertEqual(noChoice, .init(style: first, isModified: false))

        let deleted = StudioStyleChanges.status(current: other.style, styles: styles, chosenID: UUID(), hasImageBackground: false)
        XCTAssertEqual(deleted, .init(style: other, isModified: false))

        let custom = StudioStyleChanges.status(current: style { $0.screen.shadow = 0.5 }, styles: styles, chosenID: nil,
                                               hasImageBackground: false)
        XCTAssertEqual(custom, .init(style: nil, isModified: false))
        XCTAssertEqual(StudioStyleChanges.status(current: .builtIn, styles: [], chosenID: nil, hasImageBackground: false),
                       .init(style: nil, isModified: false))
    }

    // MARK: - Draft

    func testDraftResolvesToANormalizedStyle() {
        var draft = StudioStyleDraft(name: "  Demo  ", description: "  ", style: .builtIn)
        draft.style.canvas.padding = 5
        draft.style.camera.borderColor = "#abcdef80"
        draft.style.camera.borderWidth = -1
        XCTAssertEqual(draft.trimmedName, "Demo")
        XCTAssertNil(draft.resolvedDescription)
        XCTAssertEqual(draft.resolvedStyle.canvas.padding, StudioStyle.maxPadding)
        XCTAssertEqual(draft.resolvedStyle.camera.borderColor, "#ABCDEF")
        XCTAssertEqual(draft.resolvedStyle.camera.borderWidth, 0)
        XCTAssertFalse(StudioStyleDraft().canSave)
    }

    func testEveryScreenshotReportKeyHasPlainText() {
        for key in StudioStyleFromScreenshot.Key.allCases {
            XCTAssertFalse(StudioStyleReportText.text(key).isEmpty, key.rawValue)
        }
    }

    func testStylesTabExistsAndStylesOpenOnIt() {
        XCTAssertTrue(SettingsTab.displayCases.contains(.styles))
        XCTAssertEqual(SettingsTab.styles.rawValue, "Styles")
    }
}
