import XCTest
import Combine
import AppKit
import CoreImage
import CoreMedia
import ImageIO
@testable import TinyClips

/// Section 6.10 of the project format, against the fixtures Windows is held to as well.
final class StudioAnnotationTests: XCTestCase {
    func testClipboardFixturePreservesEveryKindAndExtensionFields() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("shared/studio/fixtures/annotation-clipboard/transfer.json")
        let transfer = try StudioAnnotationTransfer.decode(Data(contentsOf: url))
        XCTAssertEqual(transfer.outputDurationSeconds, 3)
        XCTAssertEqual(transfer.annotation.extra["futureField"], .object(["keep": .bool(true)]))
        for kind in StudioAnnotationKind.known {
            guard !StudioAnnotationKind.isMedia(kind) else { continue }
            var annotation = transfer.annotation
            annotation.kind = kind
            let input = StudioAnnotationTransfer(annotation: annotation, outputDurationSeconds: 3)
            XCTAssertEqual(try StudioAnnotationTransfer.decode(input.encoded()), input)
        }
    }

    func testImageAnnotationsCannotBeTransferredWithoutTheirProjectMedia() throws {
        var annotation = StudioAnnotation(end: 5)
        annotation.kind = StudioAnnotationKind.image
        annotation.mediaSourceId = "source"
        let transfer = StudioAnnotationTransfer(annotation: annotation, outputDurationSeconds: 3)
        XCTAssertThrowsError(try transfer.encoded())
    }

    func testClipboardRejectsIncompleteUnknownAndOversizedPayloads() throws {
        let transfer = StudioAnnotationTransfer(annotation: StudioAnnotation(end: 5), outputDurationSeconds: 3)
        let valid = try transfer.encoded()
        let input = try StudioJSON.makeDecoder().decode([String: StudioJSONValue].self, from: valid)
        for (key, value) in [("version", StudioJSONValue.number(2)), ("outputDurationSeconds", .number(0)), ("annotation", .object([:]))] {
            var fields = input
            fields[key] = value
            XCTAssertThrowsError(try StudioAnnotationTransfer.decode(StudioJSON.makeEncoder().encode(fields)))
        }
        for (key, value) in [("kind", StudioJSONValue.string("future")), ("attach", .string("other")), ("end", .number(0)), ("x", .bool(true)), ("shadow", .string("true")),
                             ("fadeIn", .string("slow")), ("fadeOut", .bool(true))] {
            var fields = input
            guard case .object(var annotation) = fields["annotation"] else { return XCTFail("Missing annotation") }
            annotation[key] = value
            fields["annotation"] = .object(annotation)
            XCTAssertThrowsError(try StudioAnnotationTransfer.decode(StudioJSON.makeEncoder().encode(fields)))
        }
        XCTAssertThrowsError(try StudioAnnotationTransfer.decode(Data(repeating: 32, count: StudioAnnotationTransfer.maximumBytes + 1)))
        XCTAssertThrowsError(try StudioAnnotationTransfer.decode(Data("plain text".utf8)))
    }

    @MainActor
    func testAgentLensFieldsUseFactorsAndRejectMalformedOrMisplacedValues() throws {
        try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [
            ["kind": "magnify", "zoom": 1.5, "diameter": 0.4, "glassOptics": false], ["kind": "future", "extra": 42]
        ] as [[String: Any]]]])
        let invalid: [[String: Any]] = [["kind": "magnify", "zoom": 5.1], ["kind": "magnify", "diameter": 0.01],
                                        ["kind": "magnify", "glassOptics": 1], ["kind": "emoji", "zoom": 2]]
        for item in invalid {
            XCTAssertThrowsError(try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [item]]])) { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
            }
        }
    }

    @MainActor
    func testAgentShapeFieldsAndEditorClamping() throws {
        try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [
            ["kind": "star", "starPoints": 20, "starInnerRatio": 0.05], ["kind": "polygon", "polygonSides": 3], ["kind": "future", "polygonSides": 7],
            ["kind": "text", "fillOpacity": 2],
        ] as [[String: Any]]]])
        let invalid: [[String: Any]] = [["kind": "rectangle", "starPoints": 5], ["kind": "polygon", "starInnerRatio": 0.5],
                                        ["kind": "star", "polygonSides": 6], ["kind": "star", "starPoints": "five"],
                                        ["kind": "arrow", "arrowBend": -2], ["kind": "arrow", "arrowBend": "left"],
                                        ["kind": "callout", "fillOpacity": 0.5], ["kind": "text", "fillOpacity": "half"]]
        for item in invalid {
            XCTAssertThrowsError(try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [item]]])) { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
            }
        }

        var editor = model()
        let star = try XCTUnwrap(editor.addAnnotation(kind: StudioAnnotationKind.star, at: 1, events: nil).index)
        _ = editor.setAnnotationStarPoints(at: star, to: 20)
        _ = editor.setAnnotationStarInnerRatio(at: star, to: 0.05)
        XCTAssertEqual(editor.project.overlays.annotations[star].starPoints, 12)
        XCTAssertEqual(editor.project.overlays.annotations[star].starInnerRatio ?? 0, 0.2, accuracy: 1e-6)
        let transfer = StudioAnnotationTransfer(annotation: editor.project.overlays.annotations[star], outputDurationSeconds: 3)
        XCTAssertEqual(try StudioAnnotationTransfer.decode(transfer.encoded()), transfer)
        let check = try XCTUnwrap(editor.addAnnotation(kind: StudioAnnotationKind.checkmark, at: 1, events: nil).index)
        _ = editor.setAnnotationShapeFill(at: check, to: "#FF453A")
        XCTAssertEqual(editor.project.overlays.annotations[check].shapeFill, "")
    }

    func testClipboardPreservesValuesTheRendererClamps() throws {
        let annotation = StudioAnnotation(start: -1, end: 5, x: 2, offsetX: -4, scale: 4, width: 3, shapeFillOpacity: 2)
        let transfer = StudioAnnotationTransfer(annotation: annotation, outputDurationSeconds: 3)
        XCTAssertEqual(try StudioAnnotationTransfer.decode(transfer.encoded()), transfer)
        let editor = model([annotation])
        XCTAssertEqual(try editor.annotationTransfer(at: 0).annotation, annotation)
    }

    func testFadesDecodeLenientlyAndAreWrittenOnlyWhenSet() throws {
        let decoded = try project(overlays: #"""
        { "annotations": [
          { "id": "a", "kind": "arrow", "start": 0, "end": 4, "fadeIn": 0.5, "fadeOut": "slow" },
          { "id": "b", "kind": "text", "start": 0, "end": 4, "fadeIn": 0, "fadeOut": 1.25 },
          { "id": "c", "kind": "redact", "start": 0, "end": 4, "fadeIn": 5, "fadeOut": null }
        ] }
        """#).overlays.annotations
        XCTAssertEqual(decoded.map(\.fadeIn), [0.5, 0, 5], "a fade is kept as it is written")
        XCTAssertEqual(decoded.map(\.fadeOut), [0, 1.25, 0], "a fade that is not a number is none")
        XCTAssertTrue(decoded.allSatisfy { $0.extra["fadeIn"] == nil && $0.extra["fadeOut"] == nil })

        func written(_ annotation: StudioAnnotation) throws -> [String: Any] {
            try XCTUnwrap(JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(annotation)) as? [String: Any])
        }
        XCTAssertEqual(try written(decoded[0])["fadeIn"] as? Double, 0.5)
        XCTAssertNil(try written(decoded[0])["fadeOut"], "no fade is not written")
        XCTAssertNil(try written(decoded[1])["fadeIn"])
        XCTAssertEqual(try written(decoded[1])["fadeOut"] as? Double, 1.25)
        XCTAssertEqual(try written(decoded[2])["fadeIn"] as? Double, 5, "a redaction keeps what it holds")
        XCTAssertNil(try written(StudioAnnotation(end: 2, fadeIn: -1, fadeOut: .nan))["fadeIn"])

        let transfer = StudioAnnotationTransfer(annotation: decoded[1], outputDurationSeconds: 4)
        XCTAssertEqual(try StudioAnnotationTransfer.decode(transfer.encoded()).annotation.fadeOut, 1.25)
    }

    func testFadeFactorEasesShrinksToFitAndNeverFadesARedaction() {
        let arrow = StudioAnnotation(start: 2, end: 6, fadeIn: 1, fadeOut: 2)
        XCTAssertEqual(StudioAnnotationFade.factor(arrow, time: 2), 0)
        XCTAssertEqual(StudioAnnotationFade.factor(arrow, time: 2.5), 0.5, accuracy: 1e-12)
        XCTAssertEqual(StudioAnnotationFade.factor(arrow, time: 2.25), 0.15625, accuracy: 1e-12)
        XCTAssertEqual(StudioAnnotationFade.factor(arrow, time: 3.5), 1)
        XCTAssertEqual(StudioAnnotationFade.factor(arrow, time: 5), 0.5, accuracy: 1e-12)
        XCTAssertEqual(StudioAnnotationFade.factor(arrow, time: 6), 0)

        let short = StudioAnnotation(start: 0, end: 1, fadeIn: 3, fadeOut: 1)
        let lengths = StudioAnnotationFade.lengths(fadeIn: short.fadeIn, fadeOut: short.fadeOut, start: short.start, end: short.end)
        XCTAssertEqual(lengths.fadeIn, 0.75, accuracy: 1e-12, "the fades shrink in proportion to fit")
        XCTAssertEqual(lengths.fadeOut, 0.25, accuracy: 1e-12)
        XCTAssertEqual(StudioAnnotationFade.factor(short, time: 0.75), 1, accuracy: 1e-12)

        let none = StudioAnnotation(start: 0, end: 4, fadeIn: -1, fadeOut: .infinity)
        XCTAssertEqual(StudioAnnotationFade.factor(none, time: 0), 1)
        XCTAssertEqual(StudioAnnotationFade.factor(none, time: 3.99), 1)
        let redact = StudioAnnotation(kind: StudioAnnotationKind.redact, start: 0, end: 4, fadeIn: 1, fadeOut: 1)
        XCTAssertEqual(StudioAnnotationFade.factor(redact, time: 0), 1)
    }

    func testThePausedSelectedAnnotationIsResolvedWithoutItsFades() throws {
        let input = try project(overlays: #"""
        { "annotations": [
          { "kind": "arrow", "attach": "frame", "start": 0, "end": 4, "fadeIn": 1 },
          { "kind": "arrow", "attach": "frame", "start": 0, "end": 4, "fadeIn": 1 }
        ] }
        """#)
        let frame = StudioLayoutResolver.resolve(project: input, time: 0.5, canvasWidth: 1000, canvasHeight: 500, events: nil)
        let faded = StudioAnnotationGeometry.resolveAll(project: input, frame: frame, time: 0.5, canvasWidth: 1000, canvasHeight: 500)
        XCTAssertEqual(faded.map(\.opacity), [0.5, 0.5])
        let editing = StudioAnnotationGeometry.resolveAll(project: input, frame: frame, time: 0.5, canvasWidth: 1000, canvasHeight: 500,
                                                          unfadedIndex: 1)
        XCTAssertEqual(editing.map(\.opacity), [0.5, 1])
    }

    @MainActor
    func testAgentFadesAreZeroToThreeSecondsOnAnyKind() throws {
        try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [
            ["kind": "arrow", "fadeIn": 0, "fadeOut": 3], ["kind": "redact", "fadeIn": 1.5], ["kind": "text", "fadeOut": NSNull()],
        ] as [[String: Any]]]])
        let invalid: [[String: Any]] = [["kind": "arrow", "fadeIn": 3.5], ["kind": "arrow", "fadeOut": -0.1],
                                        ["kind": "callout", "fadeIn": "slow"], ["kind": "emoji", "fadeOut": true]]
        for item in invalid {
            XCTAssertThrowsError(try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [item]]])) { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
                XCTAssertTrue((error as? AutomationError)?.message.contains("fade") == true, "\(item)")
            }
        }
    }

    func testLensRimHistoryLayeringAndCrossClipPaste() throws {
        var editor = model()
        _ = editor.addAnnotation(kind: StudioAnnotationKind.magnify, at: 1, events: nil)
        let first = editor.project.overlays.annotations[0]
        let move = try XCTUnwrap(StudioAnnotationGeometry.transform(first, part: .lensRim, anchor: .init(x: 960, y: 540),
                                                                     pressed: .init(x: 1122, y: 540), current: .init(x: 1284, y: 540)))
        editor.beginEditingGroup()
        _ = editor.setAnnotationLens(at: 0, zoom: 3.5, glassOptics: false)
        _ = editor.moveAnnotation(at: 0, to: move)
        editor.commitEditingGroup()
        let resized = editor.project.overlays.annotations[0]
        XCTAssertEqual(resized.lensDiameter, 0.6)
        XCTAssertEqual(resized.x, first.x)
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0], first)
        editor.redo()
        XCTAssertEqual(editor.project.overlays.annotations[0], resized)
        _ = editor.addAnnotation(kind: StudioAnnotationKind.arrow, at: 1, events: nil)
        _ = editor.addAnnotation(kind: StudioAnnotationKind.magnify, at: 1, events: nil)
        XCTAssertFalse(editor.moveAnnotationLayer(at: 1, by: -1).changed)
        XCTAssertEqual(editor.moveAnnotationLayer(at: 0, by: 1).index, 2)
        XCTAssertEqual(StudioAnnotationGeometry.drawOrder(editor.project.overlays.annotations), [0, 2, 1])

        let transfer = try editor.annotationTransfer(at: 2)
        var destination = try project(overlays: "{}")
        destination.edits = StudioEdits(speed: [StudioSpeedRange(start: 0, end: 10, rate: 2)])
        var other = StudioEditorModel(project: StudioTimelineEditing.timelineProject(from: destination))
        _ = try other.pasteAnnotation(transfer, at: 2)
        let reopened = try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(other.manifest))
        let pasted = try XCTUnwrap(reopened.timeline?.clips.first?.overlays?.annotations.first)
        XCTAssertEqual(pasted.end, 8, accuracy: 1e-8)
        XCTAssertNotEqual(pasted.id, first.id)
        XCTAssertEqual(pasted.lens, MagnifyLens(zoom: 3.5, glassOptics: false))
        XCTAssertEqual(pasted.lensDiameter, resized.lensDiameter)
    }

    func testPastePreservesPlaybackDurationAcrossCutsAndSpeed() throws {
        var source = try project(overlays: "{}")
        source.overlays.annotations = [StudioAnnotation(id: "source", kind: "redact", start: 1, end: 9, x: 0.25, y: 0.75)]
        source.edits = StudioEdits(cuts: [StudioTimeRange(start: 3, end: 5)], speed: [StudioSpeedRange(start: 0, end: 10, rate: 2)])
        let original = StudioEditorModel(project: source)
        let before = original.manifest
        let transfer = try original.annotationTransfer(at: 0)
        XCTAssertEqual(transfer.outputDurationSeconds, 3, accuracy: 1e-9)
        XCTAssertEqual(original.manifest, before)
        for rate in [0.25, 0.5, 2.0, 8.0] {
            var target = try project(overlays: "{}")
            target.edits = StudioEdits(speed: [StudioSpeedRange(start: 0, end: 10, rate: rate)])
            var editor = StudioEditorModel(project: target)
            let result = try editor.pasteAnnotation(transfer, at: 2)
            let pasted = editor.project.overlays.annotations[try XCTUnwrap(result.index)]
            XCTAssertEqual(pasted.start, 2, accuracy: 1e-9)
            XCTAssertEqual(pasted.end, min(10, 2 + 3 * rate), accuracy: 1e-9)
            XCTAssertEqual(pasted.x, 0.25)
            XCTAssertEqual(pasted.y, 0.75)
            XCTAssertNotEqual(pasted.id, "source")
        }
        var target = try project(overlays: "{}")
        target.edits = StudioEdits(speed: [StudioSpeedRange(start: 0, end: 5, rate: 2)])
        var editor = StudioEditorModel(project: target)
        _ = try editor.pasteAnnotation(transfer, at: 2)
        XCTAssertEqual(editor.project.overlays.annotations[0].end, 6.5, accuracy: 1e-9)
    }

    func testPasteCutBoundariesUndoRedoAndNoRoom() throws {
        var target = try project(overlays: "{}")
        target.edits = StudioEdits(trimEnd: 8, cuts: [StudioTimeRange(start: 3, end: 5)])
        var editor = StudioEditorModel(project: target)
        let transfer = StudioAnnotationTransfer(annotation: StudioAnnotation(id: "source", end: 5), outputDurationSeconds: 1)
        _ = try editor.pasteAnnotation(transfer, at: 2)
        XCTAssertEqual(editor.project.overlays.annotations[0].end, 3)
        let first = editor.project.overlays.annotations[0]
        _ = try editor.pasteAnnotation(transfer, at: 4)
        XCTAssertEqual(editor.project.overlays.annotations[1].start, 5)
        XCTAssertNotEqual(editor.project.overlays.annotations[1].id, first.id)
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations, [first])
        editor.redo()
        XCTAssertEqual(editor.project.overlays.annotations.count, 2)
        let before = editor.manifest
        XCTAssertThrowsError(try editor.pasteAnnotation(transfer, at: 8))
        XCTAssertEqual(editor.manifest, before)
        XCTAssertThrowsError(try editor.pasteAnnotation(transfer, at: 7.95))
        XCTAssertEqual(editor.manifest, before)
        _ = try editor.pasteAnnotation(transfer, at: 7.8)
        XCTAssertEqual(editor.project.overlays.annotations.last?.end, 8)
        let reopened = try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(editor.manifest))
        XCTAssertEqual(reopened.overlays.annotations, editor.project.overlays.annotations)
    }

    func testCopyHasNoDurationWhenTrimOrCutsRemoveTheAnnotation() throws {
        for edits in [
            StudioEdits(trimStart: 5),
            StudioEdits(cuts: [StudioTimeRange(start: 1, end: 4)]),
        ] {
            var input = try project(overlays: "{}")
            input.overlays.annotations = [StudioAnnotation(start: 1, end: 4)]
            input.edits = edits
            let editor = StudioEditorModel(project: input)
            XCTAssertThrowsError(try editor.annotationTransfer(at: 0)) { error in
                XCTAssertEqual(error.localizedDescription, StudioAnnotationTransferError.noPlayback.localizedDescription)
            }
            XCTAssertEqual(editor.manifest, input)
            XCTAssertFalse(editor.canUndo)
        }
    }

    func testPasteOnlyChangesSelectedTimelineClipWithoutMigration() throws {
        let single = try project(overlays: "{}")
        var timeline = StudioTimelineEditing.timelineProject(from: single)
        var first = try XCTUnwrap(timeline.timeline?.clips.first)
        first.id = "first"
        var second = first
        second.id = "second"
        timeline.timeline?.clips = [first, second]
        var editor = StudioEditorModel(project: timeline)
        editor.selectClip(id: "second")
        let transfer = StudioAnnotationTransfer(annotation: StudioAnnotation(end: 2), outputDurationSeconds: 1)
        _ = try editor.pasteAnnotation(transfer, at: 2)
        XCTAssertEqual(editor.manifest.schemaVersion, 2)
        XCTAssertEqual(editor.manifest.timeline?.clips[0], first)
        XCTAssertEqual(editor.project.overlays.annotations.count, 1)
        editor.undo()
        XCTAssertTrue(editor.project.overlays.annotations.isEmpty)
        var v1 = StudioEditorModel(project: single)
        _ = try v1.pasteAnnotation(transfer, at: 1)
        XCTAssertEqual(v1.manifest.schemaVersion, 1)
    }

    func testRotationRoundTripsAndResolvesAroundTheAnchorForEveryKind() throws {
        for kind in StudioAnnotationKind.known {
            let annotation = StudioAnnotation(kind: kind, attach: .frame, end: 5, text: "Hi", rotation: 450)
            let again = try StudioJSON.makeDecoder().decode(StudioAnnotation.self, from: StudioJSON.makeEncoder().encode(annotation))
            XCTAssertEqual(again.rotation, 450)
            let input = try project(overlays: "{}")
            let frame = StudioLayoutResolver.resolve(project: input, time: 1, canvasWidth: 1000, canvasHeight: 500, events: nil)
            let resolved = try XCTUnwrap(StudioAnnotationGeometry.resolve(again, index: 0, frame: frame, time: 1, canvasWidth: 1000, canvasHeight: 500))
            XCTAssertEqual(resolved.rotation, kind == StudioAnnotationKind.magnify || kind == StudioAnnotationKind.spotlight ? 0 : 90)
            XCTAssertEqual(resolved.anchor, StudioAnnotationPoint(x: 500, y: 250))
        }
    }

    func testResizeAndRotationUseThePressSnapshot() throws {
        for kind in [StudioAnnotationKind.arrow, StudioAnnotationKind.callout, StudioAnnotationKind.text, StudioAnnotationKind.emoji] {
            let start = StudioAnnotation(kind: kind, offsetX: 0.1, offsetY: 0.2, rotation: 170)
            let anchor = StudioAnnotationPoint(x: 500, y: 250)
            let resized = try XCTUnwrap(StudioAnnotationGeometry.transform(start, part: .bottomRight, anchor: anchor,
                pressed: StudioAnnotationPoint(x: 500, y: 350), current: StudioAnnotationPoint(x: 500, y: 450)))
            XCTAssertEqual(resized.scale, 2)
            XCTAssertEqual(resized.x, start.x)
            XCTAssertEqual(resized.offsetX, kind == StudioAnnotationKind.arrow || kind == StudioAnnotationKind.callout ? 0.2 : 0.1, accuracy: 1e-6)
            let rotated = try XCTUnwrap(StudioAnnotationGeometry.transform(start, part: .rotate, anchor: anchor,
                pressed: StudioAnnotationPoint(x: 500, y: 150), current: StudioAnnotationPoint(x: 600, y: 250)))
            XCTAssertEqual(rotated.rotation, -100)
            XCTAssertNil(rotated.scale)
        }
    }

    func testRotatedAreaResizeKeepsTheOppositeCorner() throws {
        let input = try project(overlays: "{}")
        let frame = StudioLayoutResolver.resolve(project: input, time: 1, canvasWidth: 1000, canvasHeight: 500, events: nil)
        for kind in [StudioAnnotationKind.rectangle, StudioAnnotationKind.ellipse, StudioAnnotationKind.redact] {
            let start = StudioAnnotation(kind: kind, attach: .frame, end: 5, rotation: 90, width: 0.2, height: 0.2)
            let move = try XCTUnwrap(StudioAnnotationGeometry.moved(start, part: .bottomRight, byX: 0, byY: 100,
                drawnBoxCenter: nil, frame: frame, canvasWidth: 1000, canvasHeight: 500))
            XCTAssertEqual(try XCTUnwrap(move.width), 0.3, accuracy: 1e-6)
            XCTAssertEqual(move.x, 0.5, accuracy: 1e-6)
            XCTAssertEqual(move.y, 0.6, accuracy: 1e-6)
        }
    }

    func testShiftOnAShapesCornerKeepsItsSidesEqualInThePicture() throws {
        // 200 by 100 pixels on a 1000 by 500 canvas, its top left corner at (150, 75).
        let star = StudioAnnotation(kind: StudioAnnotationKind.star, attach: .frame, end: 5, x: 0.25, y: 0.25, width: 0.2, height: 0.2)
        func even(_ part: StudioAnnotationPart, _ x: Double, _ y: Double, _ annotation: StudioAnnotation? = nil) throws -> StudioAnnotationMove {
            try XCTUnwrap(StudioAnnotationGeometry.moved(annotation ?? star, part: part, byX: x, byY: y, keepsSidesEqual: true,
                                                         frame: wholeCanvas(), canvasWidth: 1000, canvasHeight: 500))
        }

        // The pointer goes 100 pixels right, so the corner goes to (450, 375): 300 pixels a side.
        let square = try even(.bottomRight, 100, 0)
        XCTAssertEqual(square.x, 0.3, accuracy: 1e-9)
        XCTAssertEqual(square.y, 0.45, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(square.width), 0.3, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(square.height), 0.6, accuracy: 1e-9)

        // Without Shift the corner settles on the middle of the canvas; with it, the sides stay equal.
        XCTAssertTrue(try XCTUnwrap(moved(star, .bottomRight, 148, 0)).isOnVerticalCenter)
        let near = try even(.bottomRight, 148, 0)
        XCTAssertFalse(near.isOnVerticalCenter || near.isOnHorizontalCenter)
        XCTAssertEqual(try XCTUnwrap(near.width) * 1000, try XCTUnwrap(near.height) * 500, accuracy: 1e-6)

        // Past the corner that stays, it keeps the smallest square that can be taken hold of again.
        let smallest = try even(.topLeft, 900, 900)
        let smallestWidth = try XCTUnwrap(smallest.width)
        let smallestHeight = try XCTUnwrap(smallest.height)
        XCTAssertEqual(smallestWidth * 1000, smallestHeight * 500, accuracy: 1e-6)
        XCTAssertEqual(smallest.x + smallestWidth / 2, 0.35, accuracy: 1e-9)
        XCTAssertEqual(smallest.y + smallestHeight / 2, 0.35, accuracy: 1e-9)

        // Far out, it stops where the height would go past the whole canvas.
        let largest = try even(.bottomRight, 2000, 0)
        XCTAssertEqual(try XCTUnwrap(largest.width), 0.5, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(largest.height), 1, accuracy: 1e-9)

        // A redaction, and a move of the whole shape, are as they were.
        let redaction = try even(.bottomRight, 100, 0, StudioAnnotation(kind: StudioAnnotationKind.redact, attach: .frame, end: 5, x: 0.25, y: 0.25, width: 0.2, height: 0.2))
        XCTAssertEqual(try XCTUnwrap(redaction.width), 0.3, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(redaction.height), 0.2, accuracy: 1e-9)
        let whole = try even(.box, 100, 50)
        XCTAssertEqual(whole.x, 0.35, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(whole.width), 0.2, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(whole.height), 0.2, accuracy: 1e-9)

        // A spotlight's opening becomes a square or a circle the same way.
        let spotlight = try even(.bottomRight, 100, 0, StudioAnnotation(kind: StudioAnnotationKind.spotlight, attach: .frame, end: 5, x: 0.25, y: 0.25, width: 0.2, height: 0.2))
        XCTAssertEqual(try XCTUnwrap(spotlight.width), 0.3, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(spotlight.height), 0.6, accuracy: 1e-9)
    }

    func testShiftOnARotatedShapesCornerKeepsTheOppositeCornerWhereItWas() throws {
        let start = StudioAnnotation(kind: StudioAnnotationKind.ellipse, attach: .frame, end: 5, rotation: 90, width: 0.2, height: 0.2)
        let move = try XCTUnwrap(StudioAnnotationGeometry.moved(start, part: .bottomRight, byX: 0, byY: 100, keepsSidesEqual: true,
                                                                frame: wholeCanvas(), canvasWidth: 1000, canvasHeight: 500))
        let width = try XCTUnwrap(move.width) * 1000
        let height = try XCTUnwrap(move.height) * 500
        XCTAssertEqual(width, 300, accuracy: 1e-6)
        XCTAssertEqual(height, 300, accuracy: 1e-6)
        let fixedCorner = StudioAnnotationGeometry.rotate(StudioAnnotationPoint(x: 400, y: 200), around: StudioAnnotationPoint(x: 500, y: 250), degrees: 90)
        let center = StudioAnnotationPoint(x: move.x * 1000, y: move.y * 500)
        let after = StudioAnnotationGeometry.rotate(StudioAnnotationPoint(x: center.x - width / 2, y: center.y - height / 2), around: center, degrees: 90)
        XCTAssertEqual(after.x, fixedCorner.x, accuracy: 1e-6)
        XCTAssertEqual(after.y, fixedCorner.y, accuracy: 1e-6)
    }

    func testShiftOnAScreenShapesCornerStopsWhereTheRecordingCanStillHoldEqualSides() throws {
        // The frame shows the top left quarter of the recording, so a share of it is 2000 pixels across and 1000 down.
        let start = StudioAnnotation(kind: StudioAnnotationKind.rectangle, attach: .screen, end: 5, x: 0.25, y: 0.25, width: 0.1, height: 0.1)
        let move = try XCTUnwrap(StudioAnnotationGeometry.moved(start, part: .bottomRight, byX: 5000, byY: 0, keepsSidesEqual: true,
            frame: wholeCanvas(source: StudioRect(x: 0, y: 0, width: 0.5, height: 0.5)), canvasWidth: 1000, canvasHeight: 500))
        XCTAssertEqual(try XCTUnwrap(move.height), 1, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(move.width) * 2000, try XCTUnwrap(move.height) * 1000, accuracy: 1e-6)
    }

    func testImageCornerDragKeepsItsPixelAspectRatio() throws {
        let start = StudioAnnotation(kind: StudioAnnotationKind.image, attach: .frame, end: 5, x: 0.5, y: 0.5, width: 0.2, height: 0.2)
        let move = try XCTUnwrap(StudioAnnotationGeometry.moved(
            start,
            part: .bottomRight,
            byX: 100,
            byY: 0,
            imagePixelAspectRatio: 2,
            frame: wholeCanvas(),
            canvasWidth: 1000,
            canvasHeight: 500
        ))

        XCTAssertEqual(try XCTUnwrap(move.width) * 1000 / (try XCTUnwrap(move.height) * 500), 2, accuracy: 1e-6)
    }

    func testRotatedAreaCanEnterTheCropWithItsCenterOutsideIt() throws {
        let frame = StudioResolvedFrame(sceneIndex: 0, layout: .screen,
            screen: StudioResolvedScreen(rect: StudioRect(x: 0, y: 0, width: 1000, height: 500),
                source: StudioRect(x: 0.4, y: 0, width: 0.6, height: 1), cornerRadius: 0,
                shadow: StudioResolvedShadow(blur: 0, offsetY: 0, opacity: 0)), camera: nil)
        var start = StudioAnnotation(kind: StudioAnnotationKind.rectangle, end: 5, x: 0.35, rotation: 90, width: 0.04, height: 0.6)
        XCTAssertNotNil(StudioAnnotationGeometry.resolve(start, index: 0, frame: frame, time: 1, canvasWidth: 1000, canvasHeight: 500))
        XCTAssertNotNil(StudioAnnotationGeometry.moved(start, part: .bottomRight, byX: 0, byY: 100, drawnBoxCenter: nil,
            frame: frame, canvasWidth: 1000, canvasHeight: 500))
        start.rotation = 0
        XCTAssertNil(StudioAnnotationGeometry.resolve(start, index: 0, frame: frame, time: 1, canvasWidth: 1000, canvasHeight: 500))
    }
    private func project(overlays: String) throws -> StudioProject {
        let json = """
        { "id": "00000000-0000-0000-0000-000000000001", "sources": { "screen": { "width": 1920, "height": 1080, "duration": 10 } }, "overlays": \(overlays) }
        """
        return try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(json.utf8))
    }

    func testSharedFixtures() throws {
        let folder = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .appendingPathComponent("shared/studio/fixtures/annotations", isDirectory: true)
        let files = try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "json" }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
        XCTAssertFalse(files.isEmpty, "Expected shared Studio annotation fixtures")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(Fixture.self, from: Data(contentsOf: file))
            for (caseIndex, testCase) in fixture.cases.enumerated() {
                verify(testCase, in: fixture.project, label: "\(file.lastPathComponent) case \(caseIndex)")
            }
        }
    }

    private func verify(_ testCase: Fixture.Case, in project: StudioProject, label: String) {
        let width = testCase.canvas.width
        let height = testCase.canvas.height
        let frame = StudioLayoutResolver.resolve(project: project, time: testCase.time, canvasWidth: width, canvasHeight: height, events: nil)
        let actual = StudioAnnotationGeometry.resolveAll(project: project, frame: frame, time: testCase.time, canvasWidth: width, canvasHeight: height)

        XCTAssertEqual(actual.count, testCase.expected.count, "\(label) count")
        for (position, (item, expected)) in zip(actual, testCase.expected).enumerated() {
            let name = "\(label) item \(position)"
            XCTAssertEqual(item.index, expected.index, "\(name) index")
            XCTAssertEqual(item.kind, expected.kind, "\(name) kind")
            near(item.opacity, expected.opacity, "\(name) opacity")
            near(item.anchor, expected.anchor, "\(name) anchor")
            if item.kind == StudioAnnotationKind.spotlight {
                near(item.rect, expected.rect, "\(name) rect")
                XCTAssertEqual(item.spotlightShape.rawValue, expected.spotlightShape, "\(name) spotlightShape")
                XCTAssertEqual(item.spotlightColor, expected.spotlightColor, "\(name) spotlightColor")
                near(item.spotlightOpacity, expected.spotlightOpacity ?? .nan, "\(name) spotlightOpacity")
                XCTAssertEqual(item.spotlightIncludeBackground, expected.spotlightIncludeBackground, "\(name) spotlightIncludeBackground")
                continue
            }
            XCTAssertEqual(item.fill, expected.fill, "\(name) fill")
            XCTAssertEqual(item.textColor, expected.textColor, "\(name) textColor")
            if item.kind == StudioAnnotationKind.magnify {
                near(item.rect, expected.rect, "\(name) rect")
                near(Double(item.lens.zoom), expected.zoom ?? .nan, "\(name) zoom")
                XCTAssertEqual(item.lens.glassOptics, expected.glassOptics, name)
                continue
            }
            if item.kind == StudioAnnotationKind.emoji {
                near(item.font, expected.font ?? .nan, "\(name) font")
                let textRect = StudioAnnotationGeometry.layoutEmoji(
                    item,
                    textWidth: testCase.textSize.width,
                    textHeight: testCase.textSize.height,
                    canvasWidth: width,
                    canvasHeight: height
                )
                near(textRect, expected.textRect, "\(name) textRect")
                XCTAssertEqual(item.shadow, expected.shadow, "\(name) shadow")
                continue
            }
            if item.isArea {
                near(item.rect, expected.rect, "\(name) rect")
                if item.kind == StudioAnnotationKind.redact {
                    XCTAssertEqual(item.redactStyle.rawValue, expected.redactStyle, "\(name) redactStyle")
                    near(item.redactAmount, expected.redactAmount ?? .nan, "\(name) redactAmount")
                } else {
                    near(item.stroke, expected.stroke ?? .nan, "\(name) stroke")
                    near(item.radius, expected.radius ?? .nan, "\(name) radius")
                    XCTAssertEqual(item.shapeFill, expected.shapeFill, "\(name) shapeFill")
                    near(item.shapeFillOpacity, expected.shapeFillOpacity ?? .nan, "\(name) shapeFillOpacity")
                    if let points = expected.starPoints { XCTAssertEqual(item.starPoints, points, "\(name) starPoints") }
                    if let ratio = expected.starInnerRatio { near(item.starInnerRatio, ratio, "\(name) starInnerRatio") }
                    if let sides = expected.polygonSides { XCTAssertEqual(item.polygonSides, sides, "\(name) polygonSides") }
                }
                continue
            }
            if item.isLine {
                near(item.stroke, expected.stroke ?? .nan, "\(name) stroke")
                near(item.halfWidth, expected.halfWidth ?? .nan, "\(name) halfWidth")
                XCTAssertEqual(item.hasShaft, expected.hasShaft, "\(name) hasShaft")
                near(item.tail, expected.tail, "\(name) tail")
                near(item.headBase, expected.headBase, "\(name) headBase")
                near(item.fillOpacity, expected.fillOpacity ?? 1, "\(name) fillOpacity")
                near(item.rotation, expected.rotation ?? .nan, "\(name) rotation")
                near(StudioAnnotationGeometry.rotate(item.tail, around: item.anchor, degrees: item.rotation), expected.turnedTail, "\(name) turnedTail")
                continue
            }
            if item.isPointer {
                XCTAssertEqual(item.pointerStyle.rawValue, expected.pointerStyle, "\(name) pointerStyle")
                near(item.pointerSide, expected.side ?? .nan, "\(name) side")
                near(item.stroke, expected.stroke ?? .nan, "\(name) stroke")
                XCTAssertEqual(item.shadow, expected.shadow, "\(name) shadow")
                near(item.fillOpacity, expected.fillOpacity ?? 1, "\(name) fillOpacity")
                near(item.rotation, expected.rotation ?? .nan, "\(name) rotation")
                near(StudioAnnotationGeometry.pointerBounds(anchor: item.anchor, style: item.pointerStyle, side: item.pointerSide), expected.bounds, "\(name) bounds")
                let corners = StudioAnnotationGeometry.pointerOutline(anchor: item.anchor, style: item.pointerStyle, side: item.pointerSide)
                XCTAssertEqual(corners.count, expected.corners?.count, "\(name) corner count")
                for (cornerIndex, corner) in corners.enumerated() {
                    guard let wanted = expected.corners?[safe: cornerIndex], let turned = expected.turnedCorners?[safe: cornerIndex] else { continue }
                    near(corner, wanted, "\(name) corner \(cornerIndex)")
                    near(StudioAnnotationGeometry.rotate(corner, around: item.anchor, degrees: item.rotation), turned, "\(name) turned corner \(cornerIndex)")
                }
                continue
            }
            if item.isArrow {
                near(item.stroke, expected.stroke ?? .nan, "\(name) stroke")
                near(item.halfWidth, expected.halfWidth ?? .nan, "\(name) halfWidth")
                XCTAssertEqual(item.hasShaft, expected.hasShaft, "\(name) hasShaft")
                near(item.tail, expected.tail, "\(name) tail")
                near(item.headBase, expected.headBase, "\(name) headBase")
                continue
            }

            near(item.font, expected.font ?? .nan, "\(name) font")
            near(item.maxTextWidth, expected.maxTextWidth ?? .nan, "\(name) maxTextWidth")
            near(item.radius, expected.radius ?? .nan, "\(name) radius")
            near(item.fillOpacity, expected.fillOpacity ?? 1, "\(name) fillOpacity")
            let placed = StudioAnnotationGeometry.layoutBox(
                item,
                textWidth: testCase.textSize.width,
                textHeight: testCase.textSize.height,
                canvasWidth: width,
                canvasHeight: height
            )
            near(placed.box, expected.box, "\(name) box")
            near(placed.textRect, expected.textRect, "\(name) textRect")
            XCTAssertEqual(placed.pointer == nil, expected.pointer == nil, "\(name) pointer")
            if let pointer = placed.pointer, let points = expected.pointer, points.count == 2 {
                near(pointer.a, points[0], "\(name) pointer a")
                near(pointer.b, points[1], "\(name) pointer b")
            }
            XCTAssertEqual(item.calloutShape.rawValue, expected.calloutShape ?? "rectangle", "\(name) calloutShape")
            let outline = StudioAnnotationGeometry.calloutOutline(item, box: placed.box)
            XCTAssertEqual(outline != nil, expected.calloutShape != nil, "\(name) outline")
            if let outline {
                verifyOutline(outline, shape: item.calloutShape, tip: CGPoint(x: item.anchor.x, y: item.anchor.y), expected: expected, name: name)
            }
        }
    }

    /// The tail of an oval is the two points on its ellipse where the tail starts, and the trailing
    /// circles of a thought bubble are the last three small circles of its outline.
    private func verifyOutline(_ outline: CGPath, shape: CalloutShape, tip: CGPoint, expected: Fixture.Expected, name: String) {
        var subpaths: [[CGPoint]] = []
        outline.applyWithBlock { element in
            let points = element.pointee.points
            switch element.pointee.type {
            case .moveToPoint:
                subpaths.append([points[0]])
            case .addLineToPoint:
                subpaths[subpaths.count - 1].append(points[0])
            case .addQuadCurveToPoint:
                subpaths[subpaths.count - 1].append(points[1])
            case .addCurveToPoint:
                subpaths[subpaths.count - 1].append(points[2])
            default:
                break
            }
        }

        switch shape {
        case .oval:
            let ends = subpaths.first ?? []
            let tipped = ends.count > 2 && hypot(ends[ends.count - 1].x - tip.x, ends[ends.count - 1].y - tip.y) < 1e-9
            XCTAssertEqual(tipped, expected.tailBase != nil, "\(name) tail")
            XCTAssertNil(expected.dots, "\(name) dots")
            guard tipped, let wanted = expected.tailBase, wanted.count == 2 else { return }
            near(Double(ends[0].x), wanted[0].x, "\(name) tailBase 0 x")
            near(Double(ends[0].y), wanted[0].y, "\(name) tailBase 0 y")
            near(Double(ends[ends.count - 2].x), wanted[1].x, "\(name) tailBase 1 x")
            near(Double(ends[ends.count - 2].y), wanted[1].y, "\(name) tailBase 1 y")
        case .thought:
            let hasDots = subpaths.count == 4
            XCTAssertEqual(hasDots, expected.dots != nil, "\(name) dots")
            XCTAssertNil(expected.tailBase, "\(name) tailBase")
            guard hasDots, let wanted = expected.dots, wanted.count == 3 else { return }
            for (offset, dot) in subpaths.suffix(3).enumerated() {
                let xs = dot.map { Double($0.x) }
                let ys = dot.map { Double($0.y) }
                guard let left = xs.min(), let right = xs.max(), let top = ys.min(), let bottom = ys.max() else { continue }
                near((left + right) / 2, wanted[offset].x, "\(name) dot \(offset) x")
                near((top + bottom) / 2, wanted[offset].y, "\(name) dot \(offset) y")
                near((right - left) / 2, wanted[offset].r, "\(name) dot \(offset) r")
            }
        case .rectangle:
            break
        }
    }

    func testRoundTripKeepsEveryPropertyAndAKindFromALaterVersion() throws {
        let project = try project(overlays: #"""
        { "annotations": [
          { "id": "a", "kind": "callout", "attach": "frame", "start": 1.5, "end": 3.25, "x": 0.1, "y": 0.2, "offsetX": 0.3, "offsetY": -0.4, "text": "Line one\nLine two", "style": "dark", "size": "large", "later": { "keep": true } },
          { "id": "b", "kind": "highlight", "start": 1, "end": 2, "strength": 3 }
        ] }
        """#)

        let encoded = try StudioJSON.makeEncoder().encode(project)
        let again = try StudioJSON.makeDecoder().decode(StudioProject.self, from: encoded)

        XCTAssertEqual(again.overlays.annotations, project.overlays.annotations)
        let first = again.overlays.annotations[0]
        XCTAssertEqual(first.id, "a")
        XCTAssertEqual(first.kind, StudioAnnotationKind.callout)
        XCTAssertEqual(first.attach, .frame)
        XCTAssertEqual(first.start, 1.5)
        XCTAssertEqual(first.end, 3.25)
        XCTAssertEqual(first.x, 0.1)
        XCTAssertEqual(first.y, 0.2)
        XCTAssertEqual(first.offsetX, 0.3)
        XCTAssertEqual(first.offsetY, -0.4)
        XCTAssertEqual(first.text, "Line one\nLine two")
        XCTAssertEqual(first.style, .dark)
        XCTAssertEqual(first.size, .large)
        XCTAssertEqual(first.extra["later"], .object(["keep": .bool(true)]))
        XCTAssertEqual(again.overlays.annotations[1].kind, "highlight")
        XCTAssertEqual(again.overlays.annotations[1].extra["strength"], .number(3))
    }

    func testAPointerKeepsItsStyleOnlyWhenNotTheArrowAndReadsAnUnknownStyleAsTheArrow() throws {
        let project = try project(overlays: #"""
        { "annotations": [
          { "id": "a", "kind": "pointer", "pointerStyle": "hand", "fillOpacity": 0.5 },
          { "id": "b", "kind": "pointer", "pointerStyle": "banana" },
          { "id": "c", "kind": "pointer", "pointerStyle": 4 },
          { "id": "d", "kind": "line", "fillOpacity": 0.25 },
          { "id": "e", "kind": "pointer-3d", "pointerStyle": "hand" }
        ] }
        """#)
        let annotations = project.overlays.annotations
        XCTAssertEqual(annotations.map(\.pointerStyle), [.hand, .arrow, .arrow, .arrow, .arrow])
        XCTAssertEqual(annotations[4].kind, "pointer-3d")
        XCTAssertEqual(annotations[4].extra["pointerStyle"], nil)

        let encoded = try XCTUnwrap(String(data: StudioJSON.makeEncoder().encode(project), encoding: .utf8))
        XCTAssertEqual(encoded.components(separatedBy: "\"pointerStyle\"").count - 1, 1, "Only the hand is written")
        let again = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(encoded.utf8))
        XCTAssertEqual(again.overlays.annotations, annotations)
    }

    func testTheClipboardRejectsAPointerStyleItDoesNotKnow() throws {
        var annotation = StudioAnnotation(kind: StudioAnnotationKind.pointer, end: 5)
        annotation.pointerStyle = .text
        let valid = try StudioAnnotationTransfer(annotation: annotation, outputDurationSeconds: 3).encoded()
        XCTAssertEqual(try StudioAnnotationTransfer.decode(valid).annotation.pointerStyle, .text)

        let input = try StudioJSON.makeDecoder().decode([String: StudioJSONValue].self, from: valid)
        for value in [StudioJSONValue.string("banana"), .number(1)] {
            var fields = input
            guard case .object(var inner) = fields["annotation"] else { return XCTFail("Missing annotation") }
            inner["pointerStyle"] = value
            fields["annotation"] = .object(inner)
            XCTAssertThrowsError(try StudioAnnotationTransfer.decode(StudioJSON.makeEncoder().encode(fields)))
        }
    }

    func testAPointerIsHeldByItsHotspotAndTurnsAboutIt() throws {
        let project = try project(overlays: #"""
        { "annotations": [ { "id": "a", "kind": "pointer", "pointerStyle": "hand", "x": 0.5, "y": 0.5, "rotation": 90, "end": 5 } ] }
        """#)
        let frame = StudioLayoutResolver.resolve(project: project, time: 1, canvasWidth: 1000, canvasHeight: 500, events: nil)
        let resolved = try XCTUnwrap(StudioAnnotationGeometry.resolveAll(project: project, frame: frame, time: 1, canvasWidth: 1000, canvasHeight: 500).first)
        XCTAssertTrue(resolved.isPointer)
        near(resolved.anchor, StudioAnnotationPoint(x: 500, y: 250), "anchor")
        near(resolved.pointerSide, 500 * 0.05, "side")
        near(resolved.stroke, resolved.pointerSide * 0.04, "outline width")
        let corner = StudioAnnotationGeometry.pointerOutline(anchor: resolved.anchor, style: .hand, side: resolved.pointerSide)[0]
        near(StudioAnnotationGeometry.rotate(corner, around: resolved.anchor, degrees: 90), StudioAnnotationPoint(x: 500, y: 250), "the hotspot stays")
    }

    func testALineIsNothingAtLengthZeroAndMovesItsAnchorWithItsBody() throws {
        let project = try project(overlays: #"""
        { "annotations": [ { "id": "a", "kind": "line", "x": 0.5, "y": 0.5, "offsetX": 0, "offsetY": 0, "end": 5 },
                           { "id": "b", "kind": "line", "x": 0.5, "y": 0.5, "offsetX": -0.2, "offsetY": 0, "fillOpacity": 0.4, "end": 5 } ] }
        """#)
        let frame = StudioLayoutResolver.resolve(project: project, time: 1, canvasWidth: 1000, canvasHeight: 500, events: nil)
        let resolved = StudioAnnotationGeometry.resolveAll(project: project, frame: frame, time: 1, canvasWidth: 1000, canvasHeight: 500)
        let line = try XCTUnwrap(resolved.first { $0.index == 1 })
        XCTAssertTrue(line.isLine)
        near(line.tail, StudioAnnotationPoint(x: 400, y: 250), "tail is 0.2 short sides, 100 of the 500, left of the anchor")
        near(line.fillOpacity, 0.4, "fillOpacity")
        near(line.stroke, 500 * 0.009, "stroke")
    }

    func testChoosingCalloutStyleSwitchesBetweenTextAndCallout() {
        var model = self.model()
        _ = model.addAnnotation(kind: StudioAnnotationKind.text, at: 10, events: nil)
        XCTAssertTrue(model.setAnnotationKind(at: 0, to: StudioAnnotationKind.callout, time: 10, events: nil).changed)
        XCTAssertEqual(model.project.overlays.annotations[0].kind, StudioAnnotationKind.callout)
        XCTAssertTrue(model.setAnnotationKind(at: 0, to: StudioAnnotationKind.text, time: 10, events: nil).changed)
        XCTAssertEqual(model.project.overlays.annotations[0].kind, StudioAnnotationKind.text)
        XCTAssertFalse(model.setAnnotationKind(at: 0, to: StudioAnnotationKind.arrow, time: 10, events: nil).changed)
    }

    func testAnnotationKeepsItsCalloutShapeOnlyOnACalloutAndWhenNotARectangle() throws {
        let project = try project(overlays: #"""
        { "annotations": [
          { "id": "a", "kind": "callout", "calloutShape": "oval" },
          { "id": "b", "kind": "callout", "calloutShape": "thought" },
          { "id": "c", "kind": "callout", "calloutShape": "banana" },
          { "id": "d", "kind": "callout", "calloutShape": 4 },
          { "id": "e", "kind": "text", "calloutShape": "oval" },
          { "id": "f", "kind": "callout", "calloutShape": "rectangle" },
          { "id": "g", "kind": "callout-3d", "calloutShape": "oval" }
        ] }
        """#)
        let annotations = project.overlays.annotations
        XCTAssertEqual(annotations.map(\.calloutShape), [.oval, .thought, .rectangle, .rectangle, .rectangle, .rectangle, .rectangle])
        XCTAssertEqual(annotations[6].kind, "callout-3d")
        XCTAssertNil(annotations[6].extra["calloutShape"])

        let encoded = try XCTUnwrap(String(data: StudioJSON.makeEncoder().encode(project), encoding: .utf8))
        XCTAssertEqual(encoded.components(separatedBy: "\"calloutShape\"").count - 1, 2, "Only the oval and the thought are written")
        let again = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(encoded.utf8))
        XCTAssertEqual(again.overlays.annotations, annotations)
    }

    func testTheClipboardKeepsACalloutShapeAndRejectsOneItDoesNotKnow() throws {
        var annotation = StudioAnnotation(kind: StudioAnnotationKind.callout, end: 5)
        annotation.calloutShape = .thought
        let valid = try StudioAnnotationTransfer(annotation: annotation, outputDurationSeconds: 3).encoded()
        XCTAssertEqual(try StudioAnnotationTransfer.decode(valid).annotation.calloutShape, .thought)

        let input = try StudioJSON.makeDecoder().decode([String: StudioJSONValue].self, from: valid)
        for value in [StudioJSONValue.string("banana"), .number(1)] {
            var fields = input
            guard case .object(var inner) = fields["annotation"] else { return XCTFail("Missing annotation") }
            inner["calloutShape"] = value
            fields["annotation"] = .object(inner)
            XCTAssertThrowsError(try StudioAnnotationTransfer.decode(StudioJSON.makeEncoder().encode(fields)))
        }
    }

    func testChoosingACalloutShapeIsOneUndoableEditThatKeepsTheContentAndPlace() {
        let plain = StudioAnnotation(
            id: "a", kind: StudioAnnotationKind.text, attach: .frame, end: 20, x: 0.5, y: 0.5, offsetX: 0.1, offsetY: -0.2,
            text: "Hello", style: .blue, fill: "#112233", textColor: "#445566"
        )
        var model = self.model([plain])

        XCTAssertTrue(model.setAnnotationCalloutStyle(at: 0, to: .oval, time: 10, events: nil).changed)
        let oval = model.project.overlays.annotations[0]
        XCTAssertEqual(oval.kind, StudioAnnotationKind.callout)
        XCTAssertEqual(oval.calloutShape, .oval)
        XCTAssertEqual(StudioCalloutStyle(kind: oval.kind, shape: oval.calloutShape), .oval)
        XCTAssertEqual(oval.text, "Hello")
        XCTAssertEqual(oval.style, .blue)
        XCTAssertEqual(oval.fill, "#112233")
        XCTAssertEqual(oval.textColor, "#445566")

        // From one shape to another, the box, the point and the offset stay.
        XCTAssertTrue(model.setAnnotationCalloutStyle(at: 0, to: .thought, time: 10, events: nil).changed)
        let thought = model.project.overlays.annotations[0]
        XCTAssertEqual(thought.kind, StudioAnnotationKind.callout)
        XCTAssertEqual(thought.calloutShape, .thought)
        XCTAssertEqual([thought.x, thought.y, thought.offsetX, thought.offsetY], [oval.x, oval.y, oval.offsetX, oval.offsetY])

        // None is a text box again, and it keeps no shape.
        XCTAssertTrue(model.setAnnotationCalloutStyle(at: 0, to: .plain, time: 10, events: nil).changed)
        let none = model.project.overlays.annotations[0]
        XCTAssertEqual(none.kind, StudioAnnotationKind.text)
        XCTAssertEqual(none.calloutShape, .rectangle)
        XCTAssertEqual(none.text, "Hello")
        XCTAssertEqual(StudioCalloutStyle(kind: none.kind, shape: none.calloutShape), .plain)
        XCTAssertFalse(model.setAnnotationCalloutStyle(at: 0, to: .plain, time: 10, events: nil).changed)

        model.undo()
        XCTAssertEqual(model.project.overlays.annotations[0], thought)
        model.undo()
        XCTAssertEqual(model.project.overlays.annotations[0], oval)
        model.undo()
        XCTAssertEqual(model.project.overlays.annotations[0], plain)
    }

    func testAnOvalOrThoughtCalloutIsLargerThanItsTextWhichStaysCenteredInIt() throws {
        let project = try project(overlays: #"""
        { "annotations": [
          { "id": "a", "kind": "callout", "attach": "frame", "x": 0.5, "y": 0.5, "offsetX": 0, "offsetY": -0.3, "text": "Hi", "end": 5 },
          { "id": "b", "kind": "callout", "attach": "frame", "x": 0.5, "y": 0.5, "offsetX": 0, "offsetY": -0.3, "text": "Hi", "calloutShape": "oval", "end": 5 },
          { "id": "c", "kind": "callout", "attach": "frame", "x": 0.5, "y": 0.5, "offsetX": 0, "offsetY": -0.3, "text": "Hi", "calloutShape": "thought", "end": 5 },
          { "id": "d", "kind": "text", "attach": "frame", "x": 0.5, "y": 0.2, "text": "Hi", "calloutShape": "oval", "end": 5 }
        ] }
        """#)
        // A 1000 by 500 canvas, so a medium font is 500 * 0.036 = 18 and the padding 12.6 across, 8.1 down.
        let frame = StudioLayoutResolver.resolve(project: project, time: 1, canvasWidth: 1000, canvasHeight: 500, events: nil)
        let resolved = StudioAnnotationGeometry.resolveAll(project: project, frame: frame, time: 1, canvasWidth: 1000, canvasHeight: 500)
        XCTAssertEqual(resolved.map(\.calloutShape), [.rectangle, .oval, .thought, .rectangle])
        for item in resolved { near(item.font, 18, "font") }

        // The text may be as wide as 0.7 of the canvas less its padding, times what the shape leaves it:
        // 700 - 25.2, 700 / sqrt 2 - 25.2 and 700 * 0.56 - 25.2.
        near(resolved[0].maxTextWidth, 674.8, "rectangle maxTextWidth")
        XCTAssertEqual(resolved[1].maxTextWidth, 469.7747, accuracy: 1e-4)
        near(resolved[2].maxTextWidth, 366.8, "thought maxTextWidth")
        near(resolved[3].maxTextWidth, 674.8, "text maxTextWidth")

        // A text measuring 100 by 30 is 125.2 by 46.2 with its padding, and the shape's body is that over
        // its share: 1, 1 / sqrt 2 and 0.56. Every box is centered on (500, 100), and so is the text.
        func place(_ item: StudioResolvedAnnotation) -> StudioAnnotationBox {
            StudioAnnotationGeometry.layoutBox(item, textWidth: 100, textHeight: 30, canvasWidth: 1000, canvasHeight: 500)
        }
        func roughly(_ actual: StudioRect, _ expected: StudioRect, _ message: String) {
            XCTAssertEqual(actual.x, expected.x, accuracy: 1e-3, message + ".x")
            XCTAssertEqual(actual.y, expected.y, accuracy: 1e-3, message + ".y")
            XCTAssertEqual(actual.width, expected.width, accuracy: 1e-3, message + ".width")
            XCTAssertEqual(actual.height, expected.height, accuracy: 1e-3, message + ".height")
        }
        let textRect = StudioRect(x: 450, y: 85, width: 100, height: 30)
        let rectangle = place(resolved[0])
        roughly(rectangle.box, StudioRect(x: 437.4, y: 76.9, width: 125.2, height: 46.2), "rectangle box")
        roughly(rectangle.textRect, textRect, "rectangle textRect")
        XCTAssertNotNil(rectangle.pointer)
        let oval = place(resolved[1])
        roughly(oval.box, StudioRect(x: 411.4702, y: 67.3317, width: 177.0595, height: 65.3367), "oval box")
        roughly(oval.textRect, textRect, "oval textRect")
        XCTAssertNil(oval.pointer, "The tail of an oval is in its outline")
        let thought = place(resolved[2])
        roughly(thought.box, StudioRect(x: 388.2143, y: 58.75, width: 223.5714, height: 82.5), "thought box")
        roughly(thought.textRect, textRect, "thought textRect")
        XCTAssertNil(thought.pointer)
        roughly(place(resolved[3]).box, rectangle.box, "A text box is always a rectangle")

        // The point is at (500, 250), below each body, so the outline reaches down to it.
        XCTAssertNil(StudioAnnotationGeometry.calloutOutline(resolved[0], box: rectangle.box))
        XCTAssertNil(StudioAnnotationGeometry.calloutOutline(resolved[3], box: rectangle.box))
        for (item, placed) in [(resolved[1], oval), (resolved[2], thought)] {
            let outline = try XCTUnwrap(StudioAnnotationGeometry.calloutOutline(item, box: placed.box))
            let bounds = outline.boundingBoxOfPath
            XCTAssertEqual(Double(bounds.maxY), 250, accuracy: 0.01, "\(item.calloutShape) reaches its point")
            XCTAssertGreaterThanOrEqual(Double(bounds.minX), placed.box.x - 0.5)
            XCTAssertLessThanOrEqual(Double(bounds.maxX), placed.box.maxX + 0.5)
            XCTAssertGreaterThanOrEqual(Double(bounds.minY), placed.box.y - 0.5)
        }
    }

    func testAProjectWithoutAnnotationsReadsAnEmptyList() throws {
        for overlays in ["{ }", #"{ "annotations": null }"#, #"{ "annotations": [] }"#, #"{ "annotations": [ null ] }"#] {
            XCTAssertEqual(try project(overlays: overlays).overlays.annotations, [], overlays)
        }
    }

    func testMissingAndNullPropertiesTakeTheDefaults() throws {
        let project = try project(overlays: #"""
        { "annotations": [ { }, { "id": null, "kind": null, "attach": null, "x": null, "offsetX": null, "offsetY": null, "text": null, "style": null, "size": null } ] }
        """#)

        XCTAssertEqual(project.overlays.annotations.count, 2)
        for annotation in project.overlays.annotations {
            XCTAssertEqual(annotation, StudioAnnotation())
        }
    }

    func testABitmapCoversOnlyWhatIsOnTheCanvas() throws {
        func bounds(_ minX: Double, _ minY: Double, _ maxX: Double, _ maxY: Double) -> StudioRect? {
            StudioAnnotationGeometry.bitmapBounds(minX: minX, minY: minY, maxX: maxX, maxY: maxY, canvasWidth: 1920, canvasHeight: 1080)
        }

        // Inside the canvas: whole pixels, with two to spare for the edges.
        XCTAssertEqual(bounds(100.5, 200.25, 300.5, 400.75), StudioRect(x: 98, y: 198, width: 205, height: 205))

        // A box far larger than any bitmap can be still shows the part on the canvas.
        XCTAssertEqual(bounds(10, 20, 50_000, 90_000), StudioRect(x: 8, y: 18, width: 1912, height: 1062))
        XCTAssertEqual(bounds(-500, -500, 30, 40), StudioRect(x: 0, y: 0, width: 32, height: 42))

        // Nothing on the canvas, past each of its sides.
        XCTAssertNil(bounds(2000, 10, 3000, 20))
        XCTAssertNil(bounds(10, 1100, 20, 1200))
        XCTAssertNil(bounds(-300, 10, -200, 20))
        XCTAssertNil(bounds(10, -300, 20, -200))
    }

    func testEditableStateSeesAChangedAnnotation() {
        var project = StudioProject(id: "p", sources: StudioSources(screen: StudioScreenSource(width: 1920, height: 1080, duration: 10)))
        project.overlays.annotations = [StudioAnnotation(kind: StudioAnnotationKind.text, end: 1, text: "One")]
        let state = StudioEditableState(project: project)
        project.overlays.annotations[0].text = "Two"

        XCTAssertNotEqual(state, StudioEditableState(project: project))
    }

    // MARK: - Editing

    private func model(_ annotations: [StudioAnnotation] = [], zooms: [StudioZoom] = []) -> StudioEditorModel {
        var project = StudioProject(
            id: "00000000-0000-0000-0000-000000000001",
            sources: StudioSources(screen: StudioScreenSource(width: 1920, height: 1080, duration: 60)),
            scenes: [StudioScene(layout: .screen)]
        )
        project.canvas.padding = 0
        project.zooms = zooms
        project.overlays.annotations = annotations
        return StudioEditorModel(project: project)
    }

    @MainActor
    func testPreviewFrameTimeUsesTheFrameContainingTheSeekTime() {
        XCTAssertEqual(StudioPlayback.frameTime(
            at: 1.017, frameDuration: CMTime(value: 1, timescale: 30)
        ), 1)
        XCTAssertEqual(StudioPlayback.frameTime(
            at: 1.017, frameDuration: CMTime(value: 1, timescale: 60)
        ), 61.0 / 60)
        XCTAssertEqual(StudioPlayback.frameTime(
            at: 7.0 / 30, frameDuration: CMTime(value: 1, timescale: 30)
        ), 7.0 / 30)
    }

    @MainActor
    func testAddingAtThePlayheadIsVisibleOnTheCurrentPreviewFrame() {
        let kinds = [
            StudioAnnotationKind.arrow, StudioAnnotationKind.callout, StudioAnnotationKind.text,
            StudioAnnotationKind.rectangle, StudioAnnotationKind.ellipse,
            StudioAnnotationKind.redact, StudioAnnotationKind.emoji, StudioAnnotationKind.magnify
        ]
        for framesPerSecond: Int32 in [24, 30, 60] {
            let frameDuration = CMTime(value: 1, timescale: framesPerSecond)
            for playhead in [0.0, 1.017, 7.0 / 30, 10.019] {
                let displayedTime = StudioPlayback.frameTime(at: playhead, frameDuration: frameDuration)
                for kind in kinds {
                    var editor = model()
                    let result = editor.addAnnotation(kind: kind, at: displayedTime, events: nil)
                    XCTAssertTrue(result.changed)
                    let annotation = editor.project.overlays.annotations[0]
                    let frame = StudioLayoutResolver.resolve(
                        project: editor.project, time: displayedTime,
                        canvasWidth: 1920, canvasHeight: 1080, events: nil
                    )
                    XCTAssertLessThanOrEqual(annotation.start, playhead)
                    XCTAssertLessThan(playhead - annotation.start, frameDuration.seconds + 1.0 / 600)
                    XCTAssertNotNil(StudioAnnotationGeometry.resolve(
                        annotation, index: 0, frame: frame, time: displayedTime,
                        canvasWidth: 1920, canvasHeight: 1080
                    ), "\(kind) at \(playhead), \(framesPerSecond) fps")
                }
            }
        }
    }

    func testAddingPutsItOnTopForThreeSecondsWithTheDefaultsOfItsKind() {
        var editor = model()
        XCTAssertEqual(editor.addAnnotation(kind: StudioAnnotationKind.arrow, at: 10, events: nil), StudioAnnotationEditResult(changed: true, index: 0))
        XCTAssertEqual(editor.addAnnotation(kind: StudioAnnotationKind.callout, at: 10, events: nil), StudioAnnotationEditResult(changed: true, index: 1))
        XCTAssertEqual(editor.addAnnotation(kind: StudioAnnotationKind.text, at: 59.95, events: nil), StudioAnnotationEditResult(changed: true, index: 2))

        let list = editor.project.overlays.annotations
        XCTAssertEqual(list[0].start, 10)
        XCTAssertEqual(list[0].end, 13)
        XCTAssertEqual(list[0].attach, .screen)
        XCTAssertEqual(list[0].style, .red)
        XCTAssertEqual(list[0].text, "")
        XCTAssertEqual(list[1].style, .dark)
        XCTAssertEqual(list[1].text, StudioEditorModel.newAnnotationText)
        XCTAssertEqual(list[2].attach, .frame)
        XCTAssertEqual(list[2].style, .white)
        XCTAssertEqual(list[2].start, 60 - StudioEditorModel.minimumAnnotationDuration, accuracy: 1e-9)
        XCTAssertEqual(list[2].end, 60)
        XCTAssertEqual(Set(list.map(\.id)).count, 3)
    }

    func testAddingImageAnnotationRegistersItsMediaUpgradesToV4AndKeepsItsAspectRatio() throws {
        let source = StudioOverlaySource(id: "image-source", file: "annotation-image.png", width: 400, height: 200)

        // A single recording is converted to a timeline by the view model first.
        var single = model()
        XCTAssertFalse(single.addAnnotation(kind: StudioAnnotationKind.image, at: 1, events: nil, mediaSource: source).changed)
        XCTAssertNil(single.manifest.overlaySources)

        var original = StudioTimelineEditing.timelineProject(from: model().project)
        original.schemaVersion = 3
        var editor = StudioEditorModel(project: original)
        XCTAssertFalse(editor.addAnnotation(kind: StudioAnnotationKind.image, at: 1, events: nil).changed)
        let result = editor.addAnnotation(kind: StudioAnnotationKind.image, at: 1, events: nil, mediaSource: source)

        XCTAssertEqual(result, StudioAnnotationEditResult(changed: true, index: 0))
        XCTAssertEqual(editor.manifest.overlaySources, [source])
        XCTAssertEqual(editor.manifest.schemaVersion, StudioOverlaySource.minimumSchemaVersion)
        let annotation = editor.project.overlays.annotations[0]
        XCTAssertEqual(annotation.mediaSourceId, source.id)
        XCTAssertEqual(annotation.width, 0.25, accuracy: 1e-9)
        XCTAssertEqual(annotation.height / annotation.width, 1920.0 / 1080.0 * 200.0 / 400.0, accuracy: 1e-9)

        // The same ID naming another file is not the same image.
        var other = source
        other.file = "other.png"
        XCTAssertFalse(editor.addAnnotation(kind: StudioAnnotationKind.image, at: 1, events: nil, mediaSource: other).changed)

        // The registry is saved with the annotation, and opacity 1 is the default left unwritten.
        let saved = editor.editableState.applied(to: original)
        XCTAssertEqual(saved.overlaySources, [source])
        XCTAssertEqual(saved.schemaVersion, 4)
        let json = try XCTUnwrap(String(data: StudioJSON.makeEncoder().encode(saved), encoding: .utf8))
        XCTAssertFalse(json.contains("mediaOpacity"))
        XCTAssertTrue(editor.setAnnotationMediaOpacity(at: 0, to: 0.4).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].mediaOpacity, 0.4, accuracy: 1e-9)
        let faded = try XCTUnwrap(String(data: StudioJSON.makeEncoder().encode(editor.editableState.applied(to: original)), encoding: .utf8))
        XCTAssertTrue(faded.contains("\"mediaOpacity\""))

        editor.undo()
        editor.undo()
        XCTAssertTrue(editor.project.overlays.annotations.isEmpty)
        XCTAssertEqual(editor.manifest.schemaVersion, 3)
        XCTAssertNil(editor.manifest.overlaySources)
        XCTAssertEqual(editor.editableState, StudioEditableState(project: original))
        editor.redo()
        XCTAssertEqual(editor.manifest.schemaVersion, 4)
        XCTAssertEqual(editor.manifest.overlaySources, [source])

        // A new width keeps the file's shape in the space the annotation is measured in.
        XCTAssertTrue(editor.setAnnotationAttach(at: 0, to: .frame, time: 1, events: nil).changed)
        XCTAssertTrue(editor.setAnnotationMediaWidth(at: 0, to: 0.5).changed)
        let wide = editor.project.overlays.annotations[0]
        XCTAssertEqual(wide.width, 0.5, accuracy: 1e-9)
        XCTAssertEqual(wide.height, 0.5 * 1920.0 / 1080.0 * 200.0 / 400.0, accuracy: 1e-9)
        XCTAssertTrue(editor.setAnnotationMediaWidth(at: 0, to: 1).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].width, 1, accuracy: 1e-9)
    }

    // MARK: - Video overlays

    private struct VideoClockFixture: Decodable {
        struct Case: Decodable {
            struct Annotation: Decodable {
                let start: Double
                let end: Double
                let mediaStart: Double
                let mediaLoop: Bool
            }
            struct Sample: Decodable {
                let time: Double
                let media: Double?
            }
            let name: String
            let sourceDuration: Double
            let edits: StudioEdits
            let annotation: Annotation
            let duration: Double
            let samples: [Sample]
        }
        let cases: [Case]
    }

    func testVideoClockMatchesTheSharedFixture() throws {
        let url = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("shared/studio/fixtures/overlays/video-clock.json")
        let fixture = try StudioJSON.makeDecoder().decode(VideoClockFixture.self, from: Data(contentsOf: url))
        XCTAssertFalse(fixture.cases.isEmpty)
        for testCase in fixture.cases {
            let map = StudioTimeMap(sourceDuration: testCase.sourceDuration, edits: testCase.edits)
            var annotation = StudioAnnotation()
            annotation.kind = StudioAnnotationKind.video
            annotation.start = testCase.annotation.start
            annotation.end = testCase.annotation.end
            annotation.mediaStart = testCase.annotation.mediaStart
            annotation.mediaLoop = testCase.annotation.mediaLoop
            for sample in testCase.samples {
                let label = "\(testCase.name) at \(sample.time)"
                let media = StudioVideoOverlayClock.mediaTime(at: sample.time, of: annotation, duration: testCase.duration, map: map)
                if let expected = sample.media {
                    XCTAssertEqual(try XCTUnwrap(media, label), expected, accuracy: 1e-9, label)
                } else {
                    XCTAssertNil(media, label)
                }
            }
        }
    }

    func testAVideoTrackPlaysUntilItsEndThenHoldsOrLoopsFromItsStartSecond() {
        func check(_ parts: [StudioVideoOverlayPart], _ expected: [StudioVideoOverlayPart], _ label: String) {
            XCTAssertEqual(parts.count, expected.count, label)
            for (part, wanted) in zip(parts, expected) {
                XCTAssertEqual(part.media, wanted.media, accuracy: 1e-9, label)
                XCTAssertEqual(part.from, wanted.from, accuracy: 1e-9, label)
                XCTAssertEqual(part.to, wanted.to, accuracy: 1e-9, label)
                XCTAssertEqual(part.holds, wanted.holds, label)
            }
        }
        check(StudioCompositionBuilder.videoOverlayParts(elapsed: 0.5, from: 10, to: 14, mediaStart: 1, loops: false, duration: 3),
              [.init(media: 1.5, from: 10, to: 11.5, holds: false), .init(media: 3, from: 11.5, to: 14, holds: true)], "holds")
        check(StudioCompositionBuilder.videoOverlayParts(elapsed: 0.5, from: 10, to: 14, mediaStart: 1, loops: true, duration: 3),
              [.init(media: 1.5, from: 10, to: 11.5, holds: false), .init(media: 1, from: 11.5, to: 13.5, holds: false),
               .init(media: 1, from: 13.5, to: 14, holds: false)], "loops")
        check(StudioCompositionBuilder.videoOverlayParts(elapsed: 5, from: 0, to: 2, mediaStart: 0, loops: false, duration: 3),
              [.init(media: 3, from: 0, to: 2, holds: true)], "already ended")
        check(StudioCompositionBuilder.videoOverlayParts(elapsed: 0, from: 0, to: 1, mediaStart: 2.95, loops: true, duration: 3),
              [.init(media: 2.95, from: 0, to: 0.05, holds: false), .init(media: 3, from: 0.05, to: 1, holds: true)], "short loop")
    }

    func testAddingAVideoPlaysItThroughOnTheClipsEditedClockAndUpgradesToV4() throws {
        let video = StudioOverlaySource(id: "video-source", kind: .video, file: "annotation-video-a.mp4",
                                        width: 640, height: 360, duration: 4, hasAudio: true)
        var original = StudioTimelineEditing.timelineProject(from: model().project)
        original.schemaVersion = 3
        original.timeline?.clips[0].edits.speed = [StudioSpeedRange(start: 2, end: 4, rate: 2)]
        var editor = StudioEditorModel(project: original)
        var still = video
        still.kindName = StudioOverlaySource.Kind.image.rawValue
        still.duration = nil
        XCTAssertFalse(editor.addAnnotation(kind: StudioAnnotationKind.video, at: 1, events: nil).changed)
        XCTAssertFalse(editor.addAnnotation(kind: StudioAnnotationKind.video, at: 1, events: nil, mediaSource: still).changed)
        XCTAssertFalse(editor.addAnnotation(kind: StudioAnnotationKind.image, at: 1, events: nil, mediaSource: video).changed)
        var endless = video
        endless.duration = 0
        XCTAssertFalse(editor.addAnnotation(kind: StudioAnnotationKind.video, at: 1, events: nil, mediaSource: endless).changed)

        XCTAssertTrue(editor.addAnnotation(kind: StudioAnnotationKind.video, at: 1, events: nil, mediaSource: video).changed)
        XCTAssertEqual(editor.manifest.schemaVersion, 4)
        XCTAssertEqual(editor.manifest.overlaySources, [video])
        let added = editor.project.overlays.annotations[0]
        XCTAssertEqual(added.kind, StudioAnnotationKind.video)
        XCTAssertEqual(added.start, 1)
        // 1 s plays 1 to 2, the double-speed 2 to 4 plays 1 s, and the last 2 s of video play 4 to 6.
        XCTAssertEqual(added.end, 6, accuracy: 1e-9)
        XCTAssertEqual(added.height / added.width, 1920.0 / 1080.0 * 360.0 / 640.0, accuracy: 1e-9)
        XCTAssertEqual(added.mediaStart, 0)
        XCTAssertFalse(added.mediaLoop)
        XCTAssertEqual(StudioEditorModel.annotationAddedMessage(StudioAnnotationKind.video), "Video added.")

        XCTAssertTrue(editor.setAnnotationMediaStart(at: 0, to: 9).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].mediaStart, 4 - StudioEditorModel.minimumAnnotationDuration, accuracy: 1e-9)
        XCTAssertFalse(editor.setAnnotationMediaStart(at: 0, to: .nan).changed)
        XCTAssertTrue(editor.setAnnotationMediaStart(at: 0, to: 1.5).changed)
        XCTAssertTrue(editor.setAnnotationMediaLoop(at: 0, to: true).changed)
        XCTAssertTrue(editor.setAnnotationMediaOpacity(at: 0, to: 0.5).changed)

        let saved = editor.editableState.applied(to: original)
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(saved)) as? [String: Any])
        let source = try XCTUnwrap((json["overlaySources"] as? [[String: Any]])?.first)
        XCTAssertEqual(source["kind"] as? String, "video")
        XCTAssertEqual(source["duration"] as? Double, 4)
        XCTAssertEqual(source["hasAudio"] as? Bool, true)
        let clip = try XCTUnwrap((json["timeline"] as? [String: Any]).flatMap { $0["clips"] as? [[String: Any]] }?.first)
        let annotation = try XCTUnwrap(((clip["overlays"] as? [String: Any])?["annotations"] as? [[String: Any]])?.first)
        XCTAssertEqual(annotation["mediaStart"] as? Double, 1.5)
        XCTAssertEqual(annotation["mediaLoop"] as? Bool, true)
        XCTAssertNil(annotation["mediaMuted"], "Sound is reserved and not written")
        XCTAssertThrowsError(try editor.annotationTransfer(at: 0).encoded(), "A video needs its project media")

        for _ in 0..<5 { editor.undo() }
        XCTAssertEqual(editor.editableState, StudioEditableState(project: original))

        // Started 2.5 s in, it has 1.5 s to play: 1 to 2, then 2 to 3 at double speed.
        XCTAssertTrue(editor.addAnnotation(kind: StudioAnnotationKind.video, at: 1, events: nil, mediaSource: video, mediaStart: 2.5).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].mediaStart, 2.5)
        XCTAssertEqual(editor.project.overlays.annotations[0].end, 3, accuracy: 1e-9)
    }

    func testVideoSourcesAndAnnotationsAreValidatedAndKeepTheirReservedSoundFields() throws {
        let video = StudioOverlaySource(id: "video-source", kind: .video, file: "annotation-video-a.mp4", width: 640, height: 360, duration: 4)
        var editor = StudioEditorModel(project: StudioTimelineEditing.timelineProject(from: model().project))
        XCTAssertTrue(editor.addAnnotation(kind: StudioAnnotationKind.video, at: 1, events: nil, mediaSource: video).changed)
        var project = editor.manifest
        project.timeline?.clips[0].overlays?.annotations[0].extra["mediaMuted"] = .bool(false)
        project.timeline?.clips[0].overlays?.annotations[0].extra["mediaVolume"] = .number(0.5)
        let decoded = try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(project))
        XCTAssertEqual(decoded, project)
        XCTAssertEqual(decoded.timeline?.clips[0].overlays?.annotations[0].extra["mediaVolume"], .number(0.5))

        func refuses(_ change: (inout StudioProject) -> Void, _ label: String) {
            var broken = project
            change(&broken)
            XCTAssertThrowsError(try StudioJSON.makeEncoder().encode(broken), label)
        }
        refuses({ $0.overlaySources?[0].kindName = StudioOverlaySource.Kind.image.rawValue }, "a video naming an image")
        refuses({ $0.overlaySources?[0].kindName = "gif" }, "an unknown source kind")
        refuses({ $0.overlaySources?[0].duration = nil }, "a video without a length")
        refuses({ $0.timeline?.clips[0].overlays?.annotations[0].mediaStart = 4 }, "a start at the end of the video")
        refuses({ $0.schemaVersion = 3 }, "a video before version 4")
    }

    func testSharedProjectRulesFixtureValidatesOverlaySources() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("shared/studio/fixtures/validation/project-rules.json")
        let fixture = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        let projectJSON = try JSONSerialization.data(withJSONObject: try XCTUnwrap(fixture["project"]))
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: projectJSON)
        XCTAssertEqual(project.overlaySources?.count, 2)

        for invalidCase in try XCTUnwrap(fixture["invalidOverlaySources"] as? [[String: Any]]) {
            var invalidProject = try XCTUnwrap(JSONSerialization.jsonObject(with: projectJSON) as? [String: Any])
            invalidProject["overlaySources"] = invalidCase["sources"]
            let invalidData = try JSONSerialization.data(withJSONObject: invalidProject)
            XCTAssertThrowsError(try StudioJSON.makeDecoder().decode(StudioProject.self, from: invalidData),
                                 invalidCase["name"] as? String ?? "invalid overlay sources")
        }
    }

    func testOnlyAVideosTimingRebuildsThePlayer() {
        let video = StudioOverlaySource(id: "video-source", kind: .video, file: "annotation-video-a.mp4", width: 640, height: 360, duration: 4)
        var editor = StudioEditorModel(project: StudioTimelineEditing.timelineProject(from: model().project))
        let empty = StudioTimelineSignature(project: editor.manifest)
        XCTAssertTrue(editor.addAnnotation(kind: StudioAnnotationKind.video, at: 1, events: nil, mediaSource: video).changed)
        let placed = StudioTimelineSignature(project: editor.manifest)
        XCTAssertNotEqual(placed, empty)
        XCTAssertTrue(editor.setAnnotationCornerRadius(at: 0, to: 0.1).changed)
        XCTAssertTrue(editor.setAnnotationMediaOpacity(at: 0, to: 0.5).changed)
        XCTAssertEqual(StudioTimelineSignature(project: editor.manifest), placed)
        XCTAssertTrue(editor.setAnnotationMediaLoop(at: 0, to: true).changed)
        XCTAssertNotEqual(StudioTimelineSignature(project: editor.manifest), placed)
    }

    func testImageAnnotationsAndTheirRegistryRequireVersion4EvenInAStashedTake() throws {
        let source = StudioOverlaySource(id: "image-source", file: "annotation-image.png", width: 400, height: 200)
        var original = StudioTimelineEditing.timelineProject(from: model().project)
        original.schemaVersion = 3
        var editor = StudioEditorModel(project: original)
        _ = editor.addAnnotation(kind: StudioAnnotationKind.image, at: 1, events: nil, mediaSource: source)
        let v4 = editor.manifest
        let encoded = try StudioJSON.makeEncoder().encode(v4)
        XCTAssertEqual(try StudioJSON.makeDecoder().decode(StudioProject.self, from: encoded).overlaySources, [source])

        func refusal(_ project: StudioProject) -> String {
            do {
                _ = try StudioJSON.makeEncoder().encode(project)
                return ""
            } catch {
                return "\(error)"
            }
        }
        var older = v4
        older.schemaVersion = 3
        XCTAssertTrue(refusal(older).contains("version 4"), refusal(older))
        var registryOnly = older
        registryOnly.timeline?.clips[0].overlays?.annotations = []
        XCTAssertTrue(refusal(registryOnly).contains("version 4"), refusal(registryOnly))
        var stashed = registryOnly
        stashed.overlaySources = nil
        var stashedClip = try XCTUnwrap(v4.timeline?.clips.first)
        stashedClip.id = "stashed-clip"
        let take = StudioPlanTake(id: "take", origin: .imported, sourceIds: [stashedClip.sourceId], clips: [stashedClip])
        stashed.plan = StudioPlan(segments: [StudioPlanSegment(id: "segment", title: "Intro", takes: [take])])
        XCTAssertTrue(refusal(stashed).contains("version 4"), refusal(stashed))
    }

    func testAddingGoesInTheMiddleOfWhatIsInView() {
        let zoom = StudioZoom(start: 5, end: 15, scale: 2, focus: StudioZoomFocus(x: 0.25, y: 0.25), easeIn: 0, easeOut: 0)
        var editor = model(zooms: [zoom])
        _ = editor.addAnnotation(kind: StudioAnnotationKind.arrow, at: 1, events: nil)
        _ = editor.addAnnotation(kind: StudioAnnotationKind.arrow, at: 10, events: nil)
        _ = editor.addAnnotation(kind: StudioAnnotationKind.text, at: 10, events: nil)

        let list = editor.project.overlays.annotations
        XCTAssertEqual(list[0].x, 0.5, accuracy: 1e-9)
        XCTAssertEqual(list[1].x, 0.25, accuracy: 1e-9)
        XCTAssertEqual(list[1].y, 0.25, accuracy: 1e-9)
        XCTAssertEqual(list[2].x, 0.5, accuracy: 1e-9)
    }

    func testTimingKeepsAnAnnotationInsideTheRecordingAndAtLeastTheShortest() {
        var editor = model([StudioAnnotation(start: 10, end: 20)])
        _ = editor.setAnnotationStart(at: 0, to: 30)
        XCTAssertEqual(editor.project.overlays.annotations[0].start, 20 - StudioEditorModel.minimumAnnotationDuration, accuracy: 1e-9)
        _ = editor.setAnnotationStart(at: 0, to: -5)
        XCTAssertEqual(editor.project.overlays.annotations[0].start, 0)
        _ = editor.setAnnotationEnd(at: 0, to: 500)
        XCTAssertEqual(editor.project.overlays.annotations[0].end, 60)
        _ = editor.setAnnotationEnd(at: 0, to: -5)
        XCTAssertEqual(editor.project.overlays.annotations[0].end, StudioEditorModel.minimumAnnotationDuration, accuracy: 1e-9)
        XCTAssertFalse(editor.setAnnotationStart(at: 0, to: .nan).changed)
        XCTAssertEqual(editor.setAnnotationStart(at: 5, to: 1), StudioAnnotationEditResult(changed: false, index: nil))
    }

    func testMovingKeepsItsLengthAndStopsAtBothEnds() {
        var editor = model([StudioAnnotation(start: 10, end: 14)])
        _ = editor.moveAnnotation(at: 0, to: 100)
        XCTAssertEqual(editor.project.overlays.annotations[0].start, 56)
        XCTAssertEqual(editor.project.overlays.annotations[0].end, 60)
        _ = editor.moveAnnotation(at: 0, to: -3)
        XCTAssertEqual(editor.project.overlays.annotations[0].start, 0)
        XCTAssertEqual(editor.project.overlays.annotations[0].end, 4)
    }

    func testTheLayerMovesOnePlaceAndNotPastEitherEnd() {
        var editor = model([StudioAnnotation(id: "a", end: 1), StudioAnnotation(id: "b", end: 1)])
        XCTAssertEqual(editor.moveAnnotationLayer(at: 0, by: 1), StudioAnnotationEditResult(changed: true, index: 1))
        XCTAssertEqual(editor.project.overlays.annotations.map(\.id), ["b", "a"])
        XCTAssertEqual(editor.moveAnnotationLayer(at: 1, by: 1), StudioAnnotationEditResult(changed: false, index: 1))
        XCTAssertEqual(editor.moveAnnotationLayer(at: 1, by: -1), StudioAnnotationEditResult(changed: true, index: 0))
        XCTAssertEqual(editor.moveAnnotationLayer(at: 0, by: -1), StudioAnnotationEditResult(changed: false, index: 0))
    }

    func testTypingIsOneUndoStepUntilItStops() {
        var editor = model([StudioAnnotation(kind: StudioAnnotationKind.text, end: 1, text: "x")])
        _ = editor.setAnnotationText(at: 0, to: "a")
        _ = editor.setAnnotationText(at: 0, to: "ab")
        editor.endAnnotationTyping()
        _ = editor.setAnnotationText(at: 0, to: "abc")

        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].text, "ab")
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].text, "x")
        XCTAssertFalse(editor.canUndo)
    }

    func testAnotherEditEndsTheTypingToo() {
        var editor = model([StudioAnnotation(kind: StudioAnnotationKind.text, end: 1, text: "x")])
        _ = editor.setAnnotationText(at: 0, to: "a")
        _ = editor.setAnnotationStyle(at: 0, to: .blue)
        _ = editor.setAnnotationText(at: 0, to: "ab")

        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].text, "a")
        XCTAssertEqual(editor.project.overlays.annotations[0].style, .blue)
    }

    func testChangingWhatItIsFixedToKeepsItWhereItIsInThePicture() {
        let zoom = StudioZoom(start: 5, end: 15, scale: 2, focus: StudioZoomFocus(x: 0.5, y: 0.5), easeIn: 0, easeOut: 0)
        var editor = model([StudioAnnotation(end: 20, x: 0.5, y: 0.25), StudioAnnotation(end: 20, x: 0.1, y: 0.1)], zooms: [zoom])

        _ = editor.setAnnotationAttach(at: 0, to: .frame, time: 10, events: nil)
        XCTAssertEqual(editor.project.overlays.annotations[0].y, 0, accuracy: 1e-9)
        _ = editor.setAnnotationAttach(at: 0, to: .screen, time: 10, events: nil)
        XCTAssertEqual(editor.project.overlays.annotations[0].y, 0.25, accuracy: 1e-9)

        // Out of view it keeps its numbers.
        _ = editor.setAnnotationAttach(at: 1, to: .frame, time: 10, events: nil)
        XCTAssertEqual(editor.project.overlays.annotations[1].attach, .frame)
        XCTAssertEqual(editor.project.overlays.annotations[1].x, 0.1, accuracy: 1e-9)
    }

    func testSteppingGoesByTimeAndThenByPlaceInTheList() {
        let editor = model([StudioAnnotation(start: 20, end: 25), StudioAnnotation(start: 5, end: 8), StudioAnnotation(start: 5, end: 6)])
        XCTAssertEqual(editor.annotationIndex(after: 1, sourceTime: 0), 2)
        XCTAssertEqual(editor.annotationIndex(after: 2, sourceTime: 0), 0)
        XCTAssertNil(editor.annotationIndex(after: 0, sourceTime: 0))
        XCTAssertEqual(editor.annotationIndex(before: 2, sourceTime: 0), 1)
        XCTAssertNil(editor.annotationIndex(before: 1, sourceTime: 0))
        XCTAssertEqual(editor.annotationIndex(after: nil, sourceTime: 7), 1)
        XCTAssertEqual(editor.annotationIndex(after: nil, sourceTime: 10), 0)
        XCTAssertEqual(editor.annotationIndex(before: nil, sourceTime: 10), 2)
        XCTAssertNil(editor.annotationIndex(before: nil, sourceTime: 1))
    }

    func testFollowingAnAnnotationGoesByItsIdOrItsPlaceWithoutOne() {
        let before = [StudioAnnotation(id: "a"), StudioAnnotation(id: "b"), StudioAnnotation()]
        XCTAssertEqual(StudioEditorModel.annotationIndex(following: 1, from: before, to: [StudioAnnotation(id: "b")]), 0)
        XCTAssertNil(StudioEditorModel.annotationIndex(following: 1, from: before, to: [StudioAnnotation(id: "a")]))
        XCTAssertEqual(StudioEditorModel.annotationIndex(following: 2, from: before, to: before), 2)
        XCTAssertNil(StudioEditorModel.annotationIndex(following: 2, from: before, to: [StudioAnnotation()]))
    }

    // MARK: Colors and size

    func testAColorIsSixHexDigitsAndAnythingElseLeavesTheStyle() {
        XCTAssertEqual(StudioAnnotationGeometry.customColor("#12ab9F"), "#12AB9F")
        for text in ["", "red", "#12345", "#1234567", "#12345678", "#GGGGGG", "12345678", "#１２３４５６"] {
            XCTAssertNil(StudioAnnotationGeometry.customColor(text), text)
        }
        let colors = StudioAnnotationGeometry.effectiveColors(StudioAnnotation(style: .blue, fill: "#102030"))
        XCTAssertEqual(colors.fill, "#102030")
        XCTAssertEqual(colors.text, "#FFFFFF")
    }

    func testChoosingAColorIsOneUndoStepUntilSomethingElseIsEdited() {
        var editor = model([StudioAnnotation(id: "a", start: 0, end: 5)])
        XCTAssertTrue(editor.setAnnotationFill(at: 0, to: "#111111").changed)
        XCTAssertTrue(editor.setAnnotationFill(at: 0, to: "#222222").changed)
        XCTAssertFalse(editor.setAnnotationFill(at: 0, to: "#222222").changed)
        XCTAssertFalse(editor.setAnnotationFill(at: 0, to: "nope").changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].fill, "#222222")
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].fill, "")

        XCTAssertTrue(editor.setAnnotationFill(at: 0, to: "#111111").changed)
        XCTAssertTrue(editor.setAnnotationTextColor(at: 0, to: "#333333").changed)
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].textColor, "")
        XCTAssertEqual(editor.project.overlays.annotations[0].fill, "#111111")
    }

    func testAColorItAlreadyHasIsNoEditAndDoesNotLeaveItsStyle() {
        var editor = model([StudioAnnotation(id: "a", start: 0, end: 5, style: .blue)])
        XCTAssertFalse(editor.setAnnotationFill(at: 0, to: "#0a84ff").changed)
        XCTAssertFalse(editor.setAnnotationTextColor(at: 0, to: "#FFFFFF").changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].fill, "")
        XCTAssertEqual(editor.project.overlays.annotations[0].textColor, "")
    }

    func testAChoiceThatHasEndedIsItsOwnUndoStep() {
        var editor = model([StudioAnnotation(id: "a", start: 0, end: 5)])
        _ = editor.setAnnotationFill(at: 0, to: "#111111")
        editor.endAnnotationColorChoice()
        _ = editor.setAnnotationFill(at: 0, to: "#222222")
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].fill, "#111111")
    }

    func testChoosingAStyleTakesBackTheColorsChosenByHand() {
        var editor = model([StudioAnnotation(id: "a", start: 0, end: 5, fill: "#111111", textColor: "#222222")])
        XCTAssertTrue(editor.setAnnotationStyle(at: 0, to: .blue).changed)
        let annotation = editor.project.overlays.annotations[0]
        XCTAssertEqual(annotation.style, .blue)
        XCTAssertEqual(annotation.fill, "")
        XCTAssertEqual(annotation.textColor, "")
    }

    func testTheScaleStaysBetweenItsEnds() {
        var editor = model([StudioAnnotation(id: "a", start: 0, end: 5)])
        XCTAssertTrue(editor.setAnnotationScale(at: 0, to: 9).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].scale, 3)
        XCTAssertTrue(editor.setAnnotationScale(at: 0, to: 0).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].scale, 0.5)
        XCTAssertFalse(editor.setAnnotationScale(at: 0, to: .nan).changed)
    }

    // MARK: Dragging

    private func wholeCanvas(source: StudioRect = StudioRect(x: 0, y: 0, width: 1, height: 1)) -> StudioResolvedFrame {
        var frame = StudioLayoutResolver.resolve(project: model([]).project, time: 0, canvasWidth: 1000, canvasHeight: 500, events: nil)
        frame.screen = frame.screen.map { screen in
            var screen = screen
            screen.rect = StudioRect(x: 0, y: 0, width: 1000, height: 500)
            screen.source = source
            return screen
        }
        return frame
    }

    private func moved(_ annotation: StudioAnnotation, _ part: StudioAnnotationPart, _ x: Double, _ y: Double, frame: StudioResolvedFrame? = nil) -> StudioAnnotationMove? {
        StudioAnnotationGeometry.moved(annotation, part: part, byX: x, byY: y, frame: frame ?? wholeCanvas(), canvasWidth: 1000, canvasHeight: 500)
    }

    func testDraggingAnArrowsTipLeavesItsTailWhereItIs() throws {
        let arrow = StudioAnnotation(attach: .frame, x: 0.2, y: 0.2, offsetX: 0.2, offsetY: 0.2)
        let move = try XCTUnwrap(moved(arrow, .tip, 100, 50))
        XCTAssertEqual(move.x, 0.3, accuracy: 1e-9)
        XCTAssertEqual(move.y, 0.3, accuracy: 1e-9)
        XCTAssertEqual(move.offsetX, 0, accuracy: 1e-9)
        XCTAssertEqual(move.offsetY, 0.1, accuracy: 1e-9)
    }

    func testDraggingAnArrowsTailOrShaft() throws {
        let arrow = StudioAnnotation(attach: .frame, x: 0.2, y: 0.2, offsetX: 0.2, offsetY: 0.2)
        let tail = try XCTUnwrap(moved(arrow, .tail, 50, -25))
        XCTAssertEqual(tail.x, 0.2, accuracy: 1e-9)
        XCTAssertEqual(tail.offsetX, 0.3, accuracy: 1e-9)
        XCTAssertEqual(tail.offsetY, 0.15, accuracy: 1e-9)
        let body = try XCTUnwrap(moved(arrow, .body, 100, 50))
        XCTAssertEqual(body.x, 0.3, accuracy: 1e-9)
        XCTAssertEqual(body.y, 0.3, accuracy: 1e-9)
        XCTAssertEqual(body.offsetX, 0.2, accuracy: 1e-9)
    }

    func testDraggingABoxMovesACalloutsBoxAndAWholeText() throws {
        let callout = StudioAnnotation(kind: StudioAnnotationKind.callout, attach: .frame, x: 0.2, y: 0.2, offsetX: 0.1, offsetY: 0.1)
        let box = try XCTUnwrap(moved(callout, .box, 50, 25))
        XCTAssertEqual(box.x, 0.2, accuracy: 1e-9)
        XCTAssertEqual(box.offsetX, 0.2, accuracy: 1e-9)
        XCTAssertEqual(box.offsetY, 0.15, accuracy: 1e-9)
        let text = StudioAnnotation(kind: StudioAnnotationKind.text, attach: .frame, x: 0.2, y: 0.2)
        let whole = try XCTUnwrap(moved(text, .box, 100, 50))
        XCTAssertEqual(whole.x, 0.3, accuracy: 1e-9)
        XCTAssertEqual(whole.y, 0.3, accuracy: 1e-9)
        XCTAssertEqual(whole.offsetX, -0.12, accuracy: 1e-9)
    }

    func testABoxPushedInsideTheCanvasMovesFromWhereItIsDrawn() throws {
        let text = StudioAnnotation(kind: StudioAnnotationKind.text, attach: .frame, x: 1, y: 0.25)
        let drawn = StudioAnnotationPoint(x: 800, y: 125)
        let whole = try XCTUnwrap(StudioAnnotationGeometry.moved(text, part: .box, byX: -100, byY: 0, drawnBoxCenter: drawn, frame: wholeCanvas(), canvasWidth: 1000, canvasHeight: 500))
        XCTAssertEqual(whole.x, 0.7, accuracy: 1e-9, "It follows the pointer at once")

        let callout = StudioAnnotation(kind: StudioAnnotationKind.callout, attach: .frame, x: 0.9, y: 0.25, offsetX: 0.5, offsetY: 0)
        let box = try XCTUnwrap(StudioAnnotationGeometry.moved(callout, part: .box, byX: -100, byY: 0, drawnBoxCenter: drawn, frame: wholeCanvas(), canvasWidth: 1000, canvasHeight: 500))
        XCTAssertEqual(box.x, 0.9, accuracy: 1e-9, "What it points at stays")
        XCTAssertEqual(box.offsetX, -0.4, accuracy: 1e-9, "From 900 to 700, in short sides of 500")
    }

    func testADragSettlesOnTheCenterLinesAndSaysSo() throws {
        let text = StudioAnnotation(kind: StudioAnnotationKind.text, attach: .frame, x: 0.2, y: 0.2)
        let near = try XCTUnwrap(moved(text, .box, 298, 148))
        XCTAssertEqual(near.x, 0.5, accuracy: 1e-9)
        XCTAssertEqual(near.y, 0.5, accuracy: 1e-9)
        XCTAssertTrue(near.isOnVerticalCenter)
        XCTAssertTrue(near.isOnHorizontalCenter)
        let far = try XCTUnwrap(moved(text, .box, 290, 100))
        XCTAssertEqual(far.x, 0.49, accuracy: 1e-9)
        XCTAssertFalse(far.isOnVerticalCenter)
        XCTAssertFalse(far.isOnHorizontalCenter)
    }

    func testATurnedTextOrEmojiFollowsThePointer() throws {
        for (kind, rotation) in [(StudioAnnotationKind.text, 90.0), (StudioAnnotationKind.text, 180), (StudioAnnotationKind.emoji, -45), (StudioAnnotationKind.emoji, 180)] {
            let turned = StudioAnnotation(kind: kind, attach: .frame, x: 0.2, y: 0.2, rotation: rotation)
            let move = try XCTUnwrap(moved(turned, .box, 100, 50))
            XCTAssertEqual(move.x, 0.3, accuracy: 1e-9, "\(kind) at \(rotation)°")
            XCTAssertEqual(move.y, 0.3, accuracy: 1e-9, "\(kind) at \(rotation)°")
        }
    }

    func testDraggingARotatedMidpointChangesOnlyTheBend() throws {
        for angle in [90.0, 180, 37] {
            var arrow = StudioAnnotation(attach: .frame, offsetX: -0.4, offsetY: 0, rotation: angle)
            arrow.arrowBend = -0.1
            let radians = angle * .pi / 180
            let move = try XCTUnwrap(moved(arrow, .bend, 60 * sin(radians), -60 * cos(radians)))
            XCTAssertEqual(try XCTUnwrap(move.arrowBend), 0.2, accuracy: 1e-9)
            XCTAssertEqual([move.x, move.y, move.offsetX, move.offsetY], [arrow.x, arrow.y, arrow.offsetX, arrow.offsetY])
            XCTAssertNil(move.rotation)
        }
    }

    @MainActor
    func testArrowCurveSamplesTransferAndUndoAsOneGesture() throws {
        var arrow = StudioAnnotation(end: 5)
        arrow.style = .berry
        var original = model([arrow])
        original.beginEditingGroup()
        let state = StudioEditorState(model: original)
        XCTAssertTrue(state.applyAnnotationSample { $0.setAnnotationArrowBend(at: 0, to: 0.3) })
        XCTAssertFalse(state.applyAnnotationSample { $0.setAnnotationArrowBend(at: 0, to: 0.3) })
        XCTAssertTrue(state.applyAnnotationSample { $0.setAnnotationArrowBend(at: 0, to: -0.25) })
        var edited = try XCTUnwrap(state.model)
        edited.commitEditingGroup()
        let transfer = StudioAnnotationTransfer(annotation: edited.previewProject.overlays.annotations[0], outputDurationSeconds: 5)
        XCTAssertEqual(transfer.annotation.arrowBend, -0.25)
        XCTAssertEqual(try StudioAnnotationTransfer.decode(transfer.encoded()), transfer)
        edited.undo()
        XCTAssertEqual(edited.project.overlays.annotations[0].arrowBend, 0)
        XCTAssertEqual(edited.project.overlays.annotations[0].style, .berry)
    }

    func testATurnedArrowKeepsWhatIsDraggedUnderThePointerAndTheOtherEndWhereItIs() throws {
        // Turned a quarter about its tip at (200, 100), the tail is drawn at (100, 200).
        let arrow = StudioAnnotation(attach: .frame, x: 0.2, y: 0.2, offsetX: 0.2, offsetY: 0.2, rotation: 90)
        let tail = try XCTUnwrap(moved(arrow, .tail, 50, -25))
        XCTAssertEqual(tail.x, 0.2, accuracy: 1e-9)
        assertDrawnFarEnd(of: arrow, after: tail, is: StudioAnnotationPoint(x: 150, y: 175), "The tail is under the pointer")

        let tip = try XCTUnwrap(moved(arrow, .tip, 100, 50))
        XCTAssertEqual(tip.x, 0.3, accuracy: 1e-9)
        XCTAssertEqual(tip.y, 0.3, accuracy: 1e-9)
        assertDrawnFarEnd(of: arrow, after: tip, is: StudioAnnotationPoint(x: 100, y: 200), "The tail stays where it is")
    }

    func testATurnedCalloutsBoxFollowsThePointerAndSettlesOnTheCenterLines() throws {
        // Turned half about its point at (200, 100), the box is drawn at (150, 50).
        let callout = StudioAnnotation(kind: StudioAnnotationKind.callout, attach: .frame, x: 0.2, y: 0.2, offsetX: 0.1, offsetY: 0.1, rotation: 180)
        let box = try XCTUnwrap(moved(callout, .box, 50, 25))
        XCTAssertEqual(box.x, 0.2, accuracy: 1e-9)
        assertDrawnFarEnd(of: callout, after: box, is: StudioAnnotationPoint(x: 200, y: 75), "The box is under the pointer")

        let centered = try XCTUnwrap(moved(callout, .box, 348, 198))
        XCTAssertTrue(centered.isOnVerticalCenter)
        XCTAssertTrue(centered.isOnHorizontalCenter)
        assertDrawnFarEnd(of: callout, after: centered, is: StudioAnnotationPoint(x: 500, y: 250), "It settles on the middle of the picture")
    }

    /// Where the far end of `annotation` is drawn once `move` is written, on the 1000 by 500 canvas.
    private func assertDrawnFarEnd(of annotation: StudioAnnotation, after move: StudioAnnotationMove, is expected: StudioAnnotationPoint,
                                   _ message: String, file: StaticString = #filePath, line: UInt = #line) {
        let anchor = StudioAnnotationPoint(x: move.x * 1000, y: move.y * 500)
        let far = StudioAnnotationPoint(x: anchor.x + move.offsetX * 500, y: anchor.y + move.offsetY * 500)
        let drawn = StudioAnnotationGeometry.rotate(far, around: anchor, degrees: annotation.rotation)
        XCTAssertEqual(drawn.x, expected.x, accuracy: 1e-6, message, file: file, line: line)
        XCTAssertEqual(drawn.y, expected.y, accuracy: 1e-6, message, file: file, line: line)
    }

    func testAScreenPointStaysOnWhatTheFrameShows() throws {
        let frame = wholeCanvas(source: StudioRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5))
        let arrow = StudioAnnotation(x: 0.3, y: 0.3, offsetX: 0.1, offsetY: 0.1)
        let inside = try XCTUnwrap(moved(arrow, .body, 200, 100, frame: frame))
        XCTAssertEqual(inside.x, 0.4, accuracy: 1e-9)
        XCTAssertEqual(inside.y, 0.4, accuracy: 1e-9)
        let beyond = try XCTUnwrap(moved(arrow, .body, 5000, 5000, frame: frame))
        XCTAssertEqual(beyond.x, 0.75, accuracy: 1e-9)
        XCTAssertEqual(beyond.y, 0.75, accuracy: 1e-9)
        XCTAssertNil(moved(StudioAnnotation(x: 0.1, y: 0.1), .body, 10, 10, frame: frame), "It isn't in the picture")
    }

    func testAnArrowDoesNotCollapseUnderADrag() {
        let arrow = StudioAnnotation(attach: .frame, x: 0.2, y: 0.2, offsetX: 0.1, offsetY: 0)
        XCTAssertNil(moved(arrow, .tail, -50, 0), "The tail on the tip")
        XCTAssertNil(moved(arrow, .tip, 50, 0), "The tip on the tail")
    }

    func testMovingWritesEveryNumberAtOnce() {
        var editor = model([StudioAnnotation(id: "a", start: 0, end: 5)])
        let move = StudioAnnotationMove(x: 0.1, y: 0.2, offsetX: 0.3, offsetY: 0.4, isOnVerticalCenter: false, isOnHorizontalCenter: false)
        XCTAssertTrue(editor.moveAnnotation(at: 0, to: move).changed)
        let annotation = editor.project.overlays.annotations[0]
        XCTAssertEqual([annotation.x, annotation.y, annotation.offsetX, annotation.offsetY], [0.1, 0.2, 0.3, 0.4])
    }

    func testTheWordsNameAnAnnotationInOneLine() {
        let callout = StudioAnnotation(kind: StudioAnnotationKind.callout, start: 12, end: 16.5, text: "Billing lives\nhere")
        XCTAssertEqual(StudioEditorModel.annotationLabel(StudioAnnotation()), "Arrow")
        XCTAssertEqual(StudioEditorModel.annotationLabel(callout), "Callout: Billing lives here")
        XCTAssertEqual(StudioEditorModel.annotationLabel(StudioAnnotation(kind: StudioAnnotationKind.text, text: "a very long title that goes on and on")), "Text: a very long title that g\u{2026}")
        XCTAssertEqual(StudioEditorModel.annotationDescription(callout), "Callout: Billing lives here, 12.0 to 16.5 seconds")
        XCTAssertEqual(StudioEditorModel.annotationStepText(index: 1, count: 3, annotation: callout), "Annotation 2 of 3, Callout: Billing lives here, 12.0 to 16.5 seconds")
    }

    // MARK: Areas

    func testATextBoxsFillOpacityIsWrittenOnlyWhenSetAndOnlyTextUsesIt() throws {
        let project = try project(overlays: #"""
        { "annotations": [
          { "kind": "text", "attach": "frame", "start": 0, "end": 2, "text": "Hi", "fillOpacity": 0.25 },
          { "kind": "callout", "attach": "frame", "start": 0, "end": 2, "text": "Hi", "fillOpacity": 0.25 },
          { "kind": "text", "attach": "frame", "start": 0, "end": 2, "text": "Hi" }
        ] }
        """#)
        let list = project.overlays.annotations
        XCTAssertEqual(list.map(\.fillOpacity), [0.25, 0.25, nil])
        XCTAssertEqual(list.map(\.resolvedFillOpacity), [0.25, 1, 1])
        XCTAssertTrue(list.allSatisfy { $0.extra.isEmpty }, "fillOpacity is not kept as an unknown property")

        let written = try JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(project)) as? [String: Any]
        let annotations = (written?["overlays"] as? [String: Any])?["annotations"] as? [[String: Any]]
        XCTAssertEqual(annotations?[0]["fillOpacity"] as? Double, 0.25)
        XCTAssertNil(annotations?[2]["fillOpacity"], "An opaque text box writes nothing new")

        let frame = StudioLayoutResolver.resolve(project: project, time: 1, canvasWidth: 1920, canvasHeight: 1080, events: nil)
        let callout = try XCTUnwrap(StudioAnnotationGeometry.resolve(list[1], index: 1, frame: frame, time: 1, canvasWidth: 1920, canvasHeight: 1080))
        XCTAssertEqual(callout.fillOpacity, 1)

        var editor = StudioEditorModel(project: project)
        _ = editor.setAnnotationFillOpacity(at: 2, to: 1.5)
        _ = editor.setAnnotationFillOpacity(at: 1, to: 0.5)
        _ = editor.setAnnotationFillOpacity(at: 0, to: .nan)
        XCTAssertEqual(editor.project.overlays.annotations.map(\.fillOpacity), [0.25, 0.25, 1])
    }

    func testAreaPropertiesRoundTripAndTakeTheirDefaults() throws {
        let project = try project(overlays: #"""
        { "annotations": [
          { "kind": "rectangle", "width": 0.4, "height": 0.3, "cornerRadius": 0.05, "shapeFill": "#112233", "shapeFillOpacity": 0.6 },
          { "kind": "redact", "redactStyle": "pixelate", "redactLevel": "heavy" },
          { "kind": "redact", "redactStyle": "smudge", "redactLevel": "loud" },
          { "kind": "ellipse" }
        ] }
        """#)
        let list = project.overlays.annotations
        XCTAssertEqual([list[0].width, list[0].height, list[0].cornerRadius, list[0].shapeFillOpacity], [0.4, 0.3, 0.05, 0.6])
        XCTAssertEqual(list[0].shapeFill, "#112233")
        XCTAssertEqual(list[1].redactStyle, .pixelate)
        XCTAssertEqual(list[1].redactLevel, .heavy)
        XCTAssertEqual(list[2].redactStyle, .blur, "An unknown style reads as the default")
        XCTAssertEqual(list[2].redactLevel, .medium, "An unknown level reads as the default")
        XCTAssertEqual([list[3].width, list[3].height, list[3].cornerRadius, list[3].shapeFillOpacity], [0.2, 0.15, 0, 0.35])
        XCTAssertEqual(list[3].shapeFill, "")
        XCTAssertTrue(list.allSatisfy { $0.extra.isEmpty }, "The new properties are not kept as unknown ones")

        let again = try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(project))
        XCTAssertEqual(again.overlays.annotations, list)
    }

    func testAddingAnAreaFillsAShareOfWhatIsInViewAndUndoes() {
        let zoom = StudioZoom(start: 5, end: 15, scale: 2, focus: StudioZoomFocus(x: 0.25, y: 0.25), easeIn: 0, easeOut: 0)
        var editor = model(zooms: [zoom])
        for kind in [StudioAnnotationKind.rectangle, StudioAnnotationKind.ellipse, StudioAnnotationKind.redact] {
            XCTAssertTrue(editor.addAnnotation(kind: kind, at: 1, events: nil).changed, kind)
        }
        XCTAssertTrue(editor.addAnnotation(kind: StudioAnnotationKind.rectangle, at: 10, events: nil).changed)

        let list = editor.project.overlays.annotations
        XCTAssertEqual(list.map(\.kind), [StudioAnnotationKind.rectangle, StudioAnnotationKind.ellipse, StudioAnnotationKind.redact, StudioAnnotationKind.rectangle])
        for annotation in list {
            XCTAssertEqual(annotation.attach, .screen)
            XCTAssertEqual(annotation.text, "")
            XCTAssertEqual(annotation.shapeFill, "")
            XCTAssertEqual(annotation.cornerRadius, 0)
        }
        XCTAssertEqual(list[0].style, .red)
        XCTAssertEqual(list[1].style, .red)
        XCTAssertEqual(list[2].style, .dark)
        XCTAssertEqual(list[2].redactStyle, .blur)
        XCTAssertEqual(list[2].redactLevel, .medium)
        XCTAssertEqual(list[0].start, 1)
        XCTAssertEqual(list[0].end, 4)
        XCTAssertEqual(list[0].width * 1920, list[0].height * 1080, accuracy: 1e-9)
        XCTAssertEqual(list[0].height, 0.15, accuracy: 1e-9)
        XCTAssertEqual(list[2].width, 0.2, accuracy: 1e-9)
        XCTAssertEqual(list[2].height, 0.15, accuracy: 1e-9)
        XCTAssertEqual(list[3].x, 0.25, accuracy: 1e-9, "In the middle of the zoom")
        XCTAssertEqual(list[3].width, list[0].width / 2, accuracy: 1e-9)
        XCTAssertEqual(list[3].height, list[0].height / 2, accuracy: 1e-9)

        for count in [3, 2, 1, 0] {
            editor.undo()
            XCTAssertEqual(editor.project.overlays.annotations.count, count)
        }
    }

    func testNewShapesHaveEqualPixelSidesOnACroppedScreenAndAPortraitFrame() throws {
        var project = model().project
        project.canvas.aspect = .portrait9x16
        project.screen.crop = StudioRect(x: 0.45, y: 0, width: 0.1, height: 1)
        project.zooms = [StudioZoom(start: 0, end: 5, scale: 2, easeIn: 0, easeOut: 0)]
        project.sources.camera = StudioCameraSource(width: 1280, height: 720, duration: 60)
        project.scenes.append(StudioScene(start: 10, layout: .camera))
        var editor = StudioEditorModel(project: project)
        let canvas = StudioCanvasMath.naturalCanvas(project: editor.project)
        for time in [1.0, 12.0] {
            let frame = StudioLayoutResolver.resolve(project: editor.project, time: time, canvasWidth: canvas.width, canvasHeight: canvas.height, events: nil)
            for kind in StudioAnnotationKind.shapes {
                let index = try XCTUnwrap(editor.addAnnotation(kind: kind, at: time, events: nil).index)
                let shape = editor.project.overlays.annotations[index]
                XCTAssertEqual(shape.attach, time == 1 ? .screen : .frame)
                let resolved = try XCTUnwrap(StudioAnnotationGeometry.resolve(
                    shape, index: index, frame: frame, time: time, canvasWidth: canvas.width, canvasHeight: canvas.height))
                XCTAssertEqual(resolved.rect.width, resolved.rect.height, accuracy: 1e-6, kind)
                XCTAssertGreaterThanOrEqual(min(shape.width, shape.height), StudioEditorModel.minimumAreaSize - 1e-9)
            }
        }
    }

    @MainActor
    func testAnnotationSliderPublishesOnlyChangedSamplesAndCommitsOneUndoStep() throws {
        var original = model([StudioAnnotation(kind: StudioAnnotationKind.rectangle, end: 3)])
        let before = original.project.overlays.annotations[0]
        original.beginEditingGroup()
        let state = StudioEditorState(model: original)
        var notifications = 0
        let subscription = state.objectWillChange.sink { notifications += 1 }
        defer { subscription.cancel() }
        XCTAssertTrue(state.applyAnnotationSample { $0.setAnnotationScale(at: 0, to: 1.5) })
        XCTAssertFalse(state.applyAnnotationSample { $0.setAnnotationScale(at: 0, to: 1.5) })
        XCTAssertTrue(state.applyAnnotationSample { $0.setAnnotationShapeFillOpacity(at: 0, to: 0.65) })
        var paint = MarkGradient.berry
        paint.angle = 215
        XCTAssertTrue(state.applyAnnotationSample { $0.setAnnotationGradient(at: 0, to: paint, inside: true) })
        XCTAssertFalse(state.applyAnnotationSample { $0.setAnnotationGradient(at: 0, to: paint, inside: true) })
        XCTAssertEqual(state.model?.previewProject.overlays.annotations[0].fillGradient, paint)
        XCTAssertEqual(notifications, 3)
        var edited = try XCTUnwrap(state.model)
        edited.commitEditingGroup()
        let after = edited.previewProject.overlays.annotations[0]
        XCTAssertEqual(after.scale, 1.5)
        XCTAssertEqual(after.shapeFillOpacity, 0.65)
        edited.undo()
        XCTAssertEqual(edited.project.overlays.annotations[0], before)
        edited.redo()
        XCTAssertEqual(edited.project.overlays.annotations[0], after)
    }

    func testTheAreaEditsStayInRangeAndAreUndone() {
        var editor = model([StudioAnnotation(id: "a", kind: StudioAnnotationKind.rectangle, start: 0, end: 5)])
        XCTAssertTrue(editor.setAnnotationSize(at: 0, width: 3, height: 0).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].width, 1)
        XCTAssertEqual(editor.project.overlays.annotations[0].height, StudioEditorModel.minimumAreaSize)
        XCTAssertTrue(editor.setAnnotationCornerRadius(at: 0, to: 2).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].cornerRadius, 0.5)
        XCTAssertTrue(editor.setAnnotationShapeFillOpacity(at: 0, to: -1).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].shapeFillOpacity, 0)

        // The fill's colors are one undo step, as the other colors are, and taking it away another.
        XCTAssertTrue(editor.setAnnotationShapeFill(at: 0, to: "#111111").changed)
        XCTAssertTrue(editor.setAnnotationShapeFill(at: 0, to: "#222222").changed)
        XCTAssertFalse(editor.setAnnotationShapeFill(at: 0, to: "#222222").changed)
        XCTAssertTrue(editor.setAnnotationShapeFill(at: 0, to: "").changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].shapeFill, "")
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].shapeFill, "#222222")
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].shapeFill, "")

        var redaction = model([StudioAnnotation(id: "b", kind: StudioAnnotationKind.redact, start: 0, end: 5)])
        XCTAssertTrue(redaction.setAnnotationRedactStyle(at: 0, to: .solid).changed)
        XCTAssertTrue(redaction.setAnnotationRedactLevel(at: 0, to: .light).changed)
        redaction.undo()
        XCTAssertEqual(redaction.project.overlays.annotations[0].redactLevel, .medium)
        XCTAssertEqual(redaction.project.overlays.annotations[0].redactStyle, .solid)
    }

    func testDraggingAnAreaMovesItAndACornerResizesIt() throws {
        let area = StudioAnnotation(kind: StudioAnnotationKind.rectangle, attach: .frame, x: 0.3, y: 0.3, width: 0.2, height: 0.2)
        let whole = try XCTUnwrap(moved(area, .area, 100, 50))
        XCTAssertEqual(whole.x, 0.4, accuracy: 1e-9)
        XCTAssertEqual(whole.y, 0.4, accuracy: 1e-9)
        XCTAssertEqual(whole.width ?? .nan, 0.2, accuracy: 1e-9)

        // The bottom right corner from (400, 200) to (500, 300): the top left stays at (200, 100).
        let corner = try XCTUnwrap(moved(area, .bottomRight, 100, 100))
        XCTAssertEqual(corner.width ?? .nan, 0.3, accuracy: 1e-9)
        XCTAssertEqual(corner.height ?? .nan, 0.4, accuracy: 1e-9)
        XCTAssertEqual(corner.x, 0.35, accuracy: 1e-9)
        XCTAssertEqual(corner.y, 0.4, accuracy: 1e-9)

        // Dragged past the opposite corner, it keeps the smallest size.
        let squashed = try XCTUnwrap(moved(area, .topLeft, 1000, 1000))
        XCTAssertEqual(squashed.width ?? .nan, 0.01, accuracy: 1e-9, "Two hundredths of the short side of 500")
        XCTAssertEqual(squashed.x + (squashed.width ?? 0) / 2, 0.4, accuracy: 1e-9, "The right edge stays")

        var editor = model([StudioAnnotation(id: "a", kind: StudioAnnotationKind.rectangle, start: 0, end: 5)])
        XCTAssertTrue(editor.moveAnnotation(at: 0, to: corner).changed)
        XCTAssertEqual(editor.project.overlays.annotations[0].width, corner.width)
    }

    func testAScreenAreaIsDrawnWhileAnyOfItIsInView() throws {
        let frame = wholeCanvas(source: StudioRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5))
        func resolved(_ x: Double) -> StudioResolvedAnnotation? {
            StudioAnnotationGeometry.resolve(
                StudioAnnotation(kind: StudioAnnotationKind.ellipse, start: 0, end: 5, x: x, y: 0.5, width: 0.1, height: 0.1),
                index: 0,
                frame: frame,
                time: 1,
                canvasWidth: 1000,
                canvasHeight: 500
            )
        }
        let inside = try XCTUnwrap(resolved(0.5))
        near(inside.rect, StudioRect(x: 400, y: 200, width: 200, height: 100), "rect")
        XCTAssertNotNil(resolved(0.21), "Its right edge is in view")
        XCTAssertNil(resolved(0.2), "Its right edge only touches the view")
    }

    func testChangingWhatAnAreaIsFixedToKeepsItWhereItIsInThePicture() {
        let zoom = StudioZoom(start: 5, end: 15, scale: 2, focus: StudioZoomFocus(x: 0.5, y: 0.5), easeIn: 0, easeOut: 0)
        var editor = model([StudioAnnotation(kind: StudioAnnotationKind.rectangle, end: 20, x: 0.5, y: 0.5, width: 0.2, height: 0.1)], zooms: [zoom])

        _ = editor.setAnnotationAttach(at: 0, to: .frame, time: 10, events: nil)
        var annotation = editor.project.overlays.annotations[0]
        XCTAssertEqual(annotation.attach, .frame)
        XCTAssertEqual(annotation.width, 0.4, accuracy: 1e-9, "Twice as wide in a zoom of two")
        XCTAssertEqual(annotation.height, 0.2, accuracy: 1e-9)
        _ = editor.setAnnotationAttach(at: 0, to: .screen, time: 10, events: nil)
        annotation = editor.project.overlays.annotations[0]
        XCTAssertEqual(annotation.width, 0.2, accuracy: 1e-9)
        XCTAssertEqual(annotation.x, 0.5, accuracy: 1e-9)
    }

    func testTheWordsNameTheAreas() {
        XCTAssertEqual(StudioEditorModel.annotationLabel(StudioAnnotation(kind: StudioAnnotationKind.rectangle, text: "ignored")), "Rectangle")
        XCTAssertEqual(StudioEditorModel.annotationLabel(StudioAnnotation(kind: StudioAnnotationKind.ellipse)), "Ellipse")
        XCTAssertEqual(StudioEditorModel.annotationLabel(StudioAnnotation(kind: StudioAnnotationKind.redact)), "Redaction")
    }

    // MARK: Emoji and duplicates

    func testAnEmojisShadowIsOnlyTrueAndRoundTripsWithWhatItDoesNotKnow() throws {
        let project = try project(overlays: #"""
        { "annotations": [
          { "id": "a", "kind": "emoji", "text": "🎉", "shadow": true, "size": "large", "later": [1, 2] },
          { "kind": "emoji", "text": "🔥", "shadow": "yes" },
          { "kind": "emoji", "text": "👀", "shadow": 1 },
          { "kind": "emoji", "text": "🚀" }
        ] }
        """#)
        let list = project.overlays.annotations
        XCTAssertEqual(list.map(\.shadow), [true, false, false, false])
        XCTAssertEqual(list[0].text, "🎉")
        XCTAssertEqual(list[0].size, .large)
        XCTAssertEqual(list[0].extra["later"], .array([.number(1), .number(2)]))
        XCTAssertNil(list[1].extra["shadow"], "A shadow that is not true is not kept as an unknown property")

        let again = try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(project))
        XCTAssertEqual(again.overlays.annotations, list)
    }

    func testAddingAnEmojiPutsAThumbsUpOnTheScreenForThreeSeconds() {
        var editor = model()
        XCTAssertTrue(editor.addAnnotation(kind: StudioAnnotationKind.emoji, at: 2, events: nil).changed)

        let emoji = editor.project.overlays.annotations[0]
        XCTAssertEqual(emoji.kind, StudioAnnotationKind.emoji)
        XCTAssertEqual(emoji.text, "👍")
        XCTAssertEqual(emoji.size, .medium)
        XCTAssertFalse(emoji.shadow)
        XCTAssertEqual(emoji.attach, .screen)
        XCTAssertEqual(emoji.start, 2)
        XCTAssertEqual(emoji.end, 5)
        XCTAssertEqual(emoji.x, 0.5, accuracy: 1e-9)
        XCTAssertEqual(emoji.y, 0.5, accuracy: 1e-9)
        editor.undo()
        XCTAssertTrue(editor.project.overlays.annotations.isEmpty)
    }

    func testPickingAnEmojiAndItsShadowAreEachOneUndoStep() {
        var editor = model([StudioAnnotation(id: "a", kind: StudioAnnotationKind.emoji, start: 0, end: 5, text: "👍")])
        XCTAssertTrue(editor.setAnnotationEmoji(at: 0, to: "🔥").changed)
        XCTAssertTrue(editor.setAnnotationEmoji(at: 0, to: "🚀").changed)
        XCTAssertTrue(editor.setAnnotationShadow(at: 0, to: true).changed)
        XCTAssertTrue(editor.project.overlays.annotations[0].shadow)
        editor.undo()
        XCTAssertFalse(editor.project.overlays.annotations[0].shadow)
        XCTAssertEqual(editor.project.overlays.annotations[0].text, "🚀")
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations[0].text, "🔥")
    }

    func testTheEmojiChoicesAreTheTwentyFourWithTheirNames() {
        let choices = StudioEditorModel.emojiChoices
        XCTAssertEqual(choices.count, 24)
        XCTAssertEqual(Set(choices.map(\.emoji)).count, 24, "Each is offered once")
        XCTAssertEqual(choices.first?.emoji, "👍")
        XCTAssertEqual(choices.first?.name, "thumbs up")
        XCTAssertTrue(choices.allSatisfy { !$0.name.isEmpty })
    }

    func testADuplicateIsAboveTheOriginalWithItsOwnIdAndNudged() {
        let original = StudioAnnotation(id: "a", kind: StudioAnnotationKind.callout, attach: .frame, start: 1, end: 4, x: 0.3, y: 0.99, text: "Hi", style: .blue)
        let other = StudioAnnotation(id: "b", kind: StudioAnnotationKind.arrow, start: 0, end: 2)
        var editor = model([original, other])

        let result = editor.duplicateAnnotation(at: 0)
        XCTAssertTrue(result.changed)
        XCTAssertEqual(result.index, 1)
        let list = editor.project.overlays.annotations
        XCTAssertEqual(list.count, 3)
        XCTAssertEqual(list[0], original)
        XCTAssertEqual(list[2].id, "b")
        let copy = list[1]
        XCTAssertNotEqual(copy.id, "a")
        XCTAssertFalse(copy.id.isEmpty)
        XCTAssertEqual(copy.start, 1)
        XCTAssertEqual(copy.end, 4)
        XCTAssertEqual(copy.x, 0.32, accuracy: 1e-9)
        XCTAssertEqual(copy.y, 1, accuracy: 1e-9, "Kept inside what it is fixed to")
        XCTAssertEqual(copy.text, "Hi")
        XCTAssertEqual(copy.style, .blue)
        XCTAssertEqual(copy.attach, .frame)

        let second = editor.duplicateAnnotation(at: 0)
        XCTAssertEqual(second.index, 1)
        XCTAssertNotEqual(editor.project.overlays.annotations[1].id, copy.id, "Every copy has an id of its own")
        editor.undo()
        editor.undo()
        XCTAssertEqual(editor.project.overlays.annotations, [original, other])
        XCTAssertFalse(editor.duplicateAnnotation(at: 5).changed)
    }

    func testSpotlightFieldsRoundTripAreOmittedAtTheirDefaultsAndReadLeniently() throws {
        let plain = StudioAnnotation(kind: StudioAnnotationKind.spotlight, attach: .frame, end: 5)
        let plainJSON = String(decoding: try StudioJSON.makeEncoder().encode(plain), as: UTF8.self)
        XCTAssertFalse(plainJSON.contains("spotlightShape"))
        XCTAssertFalse(plainJSON.contains("spotlightColor"))
        XCTAssertFalse(plainJSON.contains("spotlightOpacity"))
        XCTAssertFalse(plainJSON.contains("spotlightIncludeBackground"))

        var styled = plain
        styled.spotlightShape = .ellipse
        styled.spotlightColor = "#1A2B3C"
        styled.spotlightOpacity = 0.25
        styled.spotlightIncludeBackground = false
        let again = try StudioJSON.makeDecoder().decode(StudioAnnotation.self, from: StudioJSON.makeEncoder().encode(styled))
        XCTAssertEqual(again, styled)

        let odd = """
        { "kind": "spotlight", "end": 5, "spotlightShape": "star", "spotlightColor": "blue", "spotlightOpacity": "lots", "spotlightIncludeBackground": 0 }
        """
        let lenient = try StudioJSON.makeDecoder().decode(StudioAnnotation.self, from: Data(odd.utf8))
        XCTAssertEqual(lenient.spotlightShape, .rectangle)
        XCTAssertEqual(lenient.spotlightColor, StudioAnnotation.defaultSpotlightColor)
        XCTAssertEqual(lenient.spotlightOpacity, StudioAnnotation.defaultSpotlightOpacity)
        XCTAssertTrue(lenient.spotlightIncludeBackground)
    }

    func testSpotlightsNeverOverlapWhenAddedPastedDuplicatedOrRetimed() throws {
        var editor = model()
        let first = try XCTUnwrap(editor.addAnnotation(kind: StudioAnnotationKind.spotlight, at: 1, events: nil).index)
        let added = editor.project.overlays.annotations[first]
        XCTAssertEqual(added.attach, .frame)
        XCTAssertEqual(added.rotation, 0)
        let before = editor.manifest

        let refused = editor.addAnnotation(kind: StudioAnnotationKind.spotlight, at: 2, events: nil)
        XCTAssertFalse(refused.changed)
        XCTAssertTrue(refused.spotlightOverlap)
        XCTAssertEqual(editor.manifest, before)

        let duplicate = editor.duplicateAnnotation(at: first)
        XCTAssertFalse(duplicate.changed)
        XCTAssertTrue(duplicate.spotlightOverlap)
        XCTAssertEqual(editor.manifest, before)

        let transfer = try editor.annotationTransfer(at: first)
        XCTAssertThrowsError(try editor.pasteAnnotation(transfer, at: 2)) { error in
            XCTAssertEqual(error as? StudioAnnotationTransferError, .spotlightOverlap)
        }
        XCTAssertEqual(editor.manifest, before)

        // Touching end to start is allowed.
        let second = try XCTUnwrap(editor.addAnnotation(kind: StudioAnnotationKind.spotlight, at: added.end, events: nil).index)
        XCTAssertEqual(editor.project.overlays.annotations[second].start, added.end, accuracy: 1e-9)
        let pasted = try editor.pasteAnnotation(transfer, at: 20)
        XCTAssertTrue(pasted.changed)

        let timed = editor.project.overlays.annotations
        let moved = editor.moveAnnotation(at: second, to: added.start + 0.5)
        XCTAssertFalse(moved.changed)
        XCTAssertTrue(moved.spotlightOverlap)
        let earlier = editor.setAnnotationStart(at: second, to: added.end - 0.5)
        XCTAssertFalse(earlier.changed)
        XCTAssertTrue(earlier.spotlightOverlap)
        XCTAssertEqual(editor.project.overlays.annotations, timed, "A refused retime keeps the timing it had")

        XCTAssertFalse(StudioEditorModel.hasOverlappingSpotlights(editor.project.overlays.annotations))
        XCTAssertTrue(StudioEditorModel.spotlightOverlaps(editor.project.overlays.annotations, start: added.start, end: added.end, excluding: nil))
        XCTAssertFalse(StudioEditorModel.spotlightOverlaps(editor.project.overlays.annotations, start: added.start, end: added.end, excluding: first))
    }

    func testOnlyTheFirstShowingSpotlightIsDrawnUnderLensesAndTheRest() throws {
        let arrow = StudioAnnotation(id: "a", kind: StudioAnnotationKind.arrow, attach: .frame, start: 0, end: 10)
        let lens = StudioAnnotation(id: "l", kind: StudioAnnotationKind.magnify, attach: .frame, start: 0, end: 10)
        let early = StudioAnnotation(id: "s1", kind: StudioAnnotationKind.spotlight, attach: .frame, start: 0, end: 10, x: 0.5, y: 0.5, width: 0.2, height: 0.2)
        let later = StudioAnnotation(id: "s2", kind: StudioAnnotationKind.spotlight, attach: .frame, start: 0, end: 10, x: 0.5, y: 0.5, width: 0.2, height: 0.2)
        let annotations = [arrow, lens, early, later]
        XCTAssertEqual(StudioAnnotationGeometry.drawOrder(annotations), [2, 3, 1, 0])
        XCTAssertTrue(StudioEditorModel.hasOverlappingSpotlights(annotations))

        var input = try project(overlays: "{}")
        input.overlays.annotations = annotations
        let frame = StudioLayoutResolver.resolve(project: input, time: 1, canvasWidth: 1920, canvasHeight: 1080, events: nil)
        let resolved = StudioAnnotationGeometry.resolveAll(project: input, frame: frame, time: 1, canvasWidth: 1920, canvasHeight: 1080)
        XCTAssertEqual(resolved.filter { $0.kind == StudioAnnotationKind.spotlight }.map(\.index), [2])
        XCTAssertEqual(resolved.first?.index, 2)
    }

    @MainActor
    func testAgentSpotlightFieldsAndOverlapsAreValidatedAtomically() throws {
        try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [
            ["kind": "spotlight", "start": 0, "end": 5, "spotlightShape": "ellipse", "spotlightColor": "#1a2b3c",
             "spotlightOpacity": 0.4, "spotlightIncludeBackground": false],
            ["kind": "spotlight", "start": 5, "end": 8]
        ] as [[String: Any]]]])
        let invalid: [[[String: Any]]] = [
            [["kind": "spotlight", "spotlightShape": "triangle"]],
            [["kind": "spotlight", "spotlightColor": "red"]],
            [["kind": "spotlight", "spotlightOpacity": 1.5]],
            [["kind": "spotlight", "spotlightOpacity": true]],
            [["kind": "spotlight", "spotlightOpacity": NSNull()]],
            [["kind": "spotlight", "spotlightIncludeBackground": 1]],
            [["kind": "spotlight", "spotlightIncludeBackground": NSNull()]],
            [["kind": "rectangle", "spotlightOpacity": 0.5]],
            [["kind": "spotlight", "start": 0, "end": 5], ["kind": "spotlight", "start": 4, "end": 8]]
        ]
        for items in invalid {
            XCTAssertThrowsError(try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": items]])) { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
            }
        }
    }

    // MARK: - Helpers

    private func near(_ actual: Double, _ expected: Double, _ message: String) {
        XCTAssertEqual(actual, expected, accuracy: 1e-6, message)
    }

    private func near(_ actual: StudioAnnotationPoint, _ expected: StudioAnnotationPoint?, _ message: String) {
        near(actual.x, expected?.x ?? .nan, message + ".x")
        near(actual.y, expected?.y ?? .nan, message + ".y")
    }

    private func near(_ actual: StudioRect, _ expected: StudioRect?, _ message: String) {
        near(actual.x, expected?.x ?? .nan, message + ".x")
        near(actual.y, expected?.y ?? .nan, message + ".y")
        near(actual.width, expected?.width ?? .nan, message + ".width")
        near(actual.height, expected?.height ?? .nan, message + ".height")
    }

    private struct Fixture: Decodable {
        var project: StudioProject
        var cases: [Case]

        struct Size: Decodable {
            var width: Double
            var height: Double
        }

        struct Case: Decodable {
            var time: Double
            var canvas: Size
            var textSize: Size
            var expected: [Expected]
        }

        struct Dot: Decodable {
            var x: Double
            var y: Double
            var r: Double
        }

        struct Expected: Decodable {
            var index: Int
            var kind: String
            var opacity: Double
            var fill: String?
            var textColor: String?
            var anchor: StudioAnnotationPoint
            var stroke: Double?
            var tail: StudioAnnotationPoint?
            var headBase: StudioAnnotationPoint?
            var halfWidth: Double?
            var hasShaft: Bool?
            var font: Double?
            var maxTextWidth: Double?
            var radius: Double?
            var box: StudioRect?
            var textRect: StudioRect?
            var pointer: [StudioAnnotationPoint]?
            var calloutShape: String?
            var tailBase: [StudioAnnotationPoint]?
            var dots: [Dot]?
            var rect: StudioRect?
            var shapeFill: String?
            var shapeFillOpacity: Double?
            var fillOpacity: Double?
            var starPoints: Int?
            var starInnerRatio: Double?
            var polygonSides: Int?
            var redactStyle: String?
            var redactAmount: Double?
            var zoom: Double?
            var glassOptics: Bool?
            var shadow: Bool?
            var pointerStyle: String?
            var side: Double?
            var bounds: StudioRect?
            var corners: [StudioAnnotationPoint]?
            var turnedCorners: [StudioAnnotationPoint]?
            var turnedTail: StudioAnnotationPoint?
            var rotation: Double?
            var spotlightShape: String?
            var spotlightColor: String?
            var spotlightOpacity: Double?
            var spotlightIncludeBackground: Bool?
        }
    }
}

private extension Array {
    subscript(safe index: Int) -> Element? { indices.contains(index) ? self[index] : nil }
}

/// Whether what the geometry works out reaches the picture: the compositor's drawing, read back.
/// Places count from the top, as the format does, so a picture drawn upside down fails here.
final class StudioAnnotationDrawingTests: XCTestCase {
    private let size = CGSize(width: 1280, height: 720)
    private let compositor = StudioCompositor()
    private let context = CIContext(options: [.workingColorSpace: NSNull(), .outputColorSpace: NSNull()])
    private let red = [255, 0, 0]
    private let blue = [0, 0, 255]
    private let white = [255, 255, 255]
    private let black = [0, 0, 0]

    private var background: CIImage {
        CIImage(color: CIColor(red: 0, green: 0, blue: 0)).cropped(to: CGRect(origin: .zero, size: size))
    }

    private func pixels(_ image: CIImage, x: Int, y: Int, width: Int = 1) -> [[Int]] {
        var bytes = [UInt8](repeating: 0, count: width * 4)
        context.render(
            image,
            toBitmap: &bytes,
            rowBytes: width * 4,
            bounds: CGRect(x: x, y: Int(size.height) - 1 - y, width: width, height: 1),
            format: .RGBA8,
            colorSpace: nil
        )
        var colors: [[Int]] = []
        for column in 0..<width {
            let at = column * 4
            colors.append([Int(bytes[at]), Int(bytes[at + 1]), Int(bytes[at + 2])])
        }
        return colors
    }

    private func assertColor(_ image: CIImage, _ x: Int, _ y: Int, _ expected: [Int], _ what: String, line: UInt = #line) {
        let actual = pixels(image, x: x, y: y)[0]
        let isClose = zip(actual, expected).allSatisfy { abs($0 - $1) <= 3 }
        XCTAssertTrue(isClose, "\(what): at \(x), \(y) the color is \(actual), not \(expected)", line: line)
    }

    private func arrow(fill: String, from tail: StudioAnnotationPoint, to tip: StudioAnnotationPoint, headBase: StudioAnnotationPoint, opacity: Double = 1) -> StudioResolvedAnnotation {
        StudioResolvedAnnotation(
            index: 0,
            kind: StudioAnnotationKind.arrow,
            opacity: opacity,
            fill: fill,
            textColor: "#FFFFFF",
            anchor: tip,
            stroke: 12,
            tail: tail,
            headBase: headBase,
            halfWidth: 30,
            hasShaft: true
        )
    }

    private var flatArrow: StudioResolvedAnnotation {
        arrow(
            fill: "#FF0000",
            from: StudioAnnotationPoint(x: 300, y: 100),
            to: StudioAnnotationPoint(x: 900, y: 100),
            headBase: StudioAnnotationPoint(x: 840, y: 100)
        )
    }

    @MainActor
    func testEveryPresetIsItselfOnceSavedAndAColorKeepsItsHex() {
        for preset in annotationColorPresets {
            let saved = StudioAnnotationInspectorSection.color(StudioViewModel.hexString(for: preset.color))
            XCTAssertTrue(annotationColorsEqual(preset.color, saved), preset.name)
        }
        for hex in ["#FF453A", "#0A84FF", "#FFD60A", "#FFFFFF", "#1C1C1E", "#12AB9F", "#010203", "#FEFDFC"] {
            XCTAssertEqual(StudioViewModel.hexString(for: StudioAnnotationInspectorSection.color(hex)), hex)
        }
    }

    func testAnArrowIsDrawnWhereItsPointsAre() {
        let drawn = compositor.drawAnnotations([flatArrow], over: background, renderSize: size)

        assertColor(drawn, 600, 100, red, "the shaft")
        assertColor(drawn, 845, 80, red, "the head, wider than the shaft")
        assertColor(drawn, 600, 80, black, "beside the shaft")
        assertColor(drawn, 950, 100, black, "past the tip")
        assertColor(drawn, 600, 619, black, "where an arrow drawn upside down would be")
    }

    func testCurvedArrowDrawsItsGradientAndRimOnTheBowedShaft() {
        var curved = flatArrow
        curved.arrowBend = -0.25
        curved.effect = .berry
        curved.fill = StudioAnnotationGeometry.colors(.berry).fill
        let gradient = compositor.drawAnnotations([curved], over: background, renderSize: size)
        assertColor(gradient, 600, 100, black, "no straight shaft")
        let early = pixels(gradient, x: 450, y: 213)[0]
        let late = pixels(gradient, x: 750, y: 213)[0]
        XCTAssertGreaterThan(late[0], early[0] + 20)
        XCTAssertGreaterThan(early[2], late[2] + 20)

        curved.effect = .sticker
        curved.fill = StudioAnnotationGeometry.colors(.sticker).fill
        curved.opacity = 0.5
        let outlined = compositor.drawAnnotations([curved], over: background, renderSize: size)
        assertColor(outlined, 600, 250, [44, 33, 92], "the midpoint fades once")
        assertColor(outlined, 600, 258, [128, 128, 128], "white rim beyond the curve")
    }

    func testChangingJustAGradientAngleRepaintsTheStudioBitmap() {
        var shape = area("rectangle", fill: "#FF0000", rect: StudioRect(x: 200, y: 200, width: 300, height: 120))
        shape.stroke = 10
        shape.strokeGradient = MarkGradient(start: shape.fill, end: "#0000FF", angle: 0)
        shape.shapeFill = "#00FF00"
        shape.fillGradient = MarkGradient(start: shape.shapeFill, end: "#000000", angle: 90)
        shape.shapeFillOpacity = 0.5
        let first = compositor.drawAnnotations([shape], over: background, renderSize: size)
        assertColor(first, 200, 260, red, "first outline stop")
        XCTAssertGreaterThan(pixels(first, x: 350, y: 210)[0][1], 110)
        XCTAssertLessThan(pixels(first, x: 350, y: 310)[0][1], 16)
        shape.fillGradient?.angle = 270
        let flipped = compositor.drawAnnotations([shape], over: background, renderSize: size)
        assertColor(flipped, 200, 260, red, "unchanged outline")
        XCTAssertGreaterThan(pixels(flipped, x: 350, y: 310)[0][1], 110)
        shape.strokeGradient?.angle = 180
        let reversed = compositor.drawAnnotations([shape], over: background, renderSize: size)
        assertColor(reversed, 200, 260, [0, 0, 255], "reversed outline")
    }

    func testAFadedAnnotationLetsThroughWhatIsUnderIt() {
        var faded = flatArrow
        faded.opacity = 0.5
        let drawn = compositor.drawAnnotations([faded], over: background, renderSize: size)

        assertColor(drawn, 600, 100, [128, 0, 0], "half of the red over black")
    }

    func testTheLastInTheListIsOnTop() {
        let across = arrow(
            fill: "#0000FF",
            from: StudioAnnotationPoint(x: 600, y: 20),
            to: StudioAnnotationPoint(x: 600, y: 300),
            headBase: StudioAnnotationPoint(x: 600, y: 240)
        )
        let blueOnTop = compositor.drawAnnotations([flatArrow, across], over: background, renderSize: size)
        let redOnTop = compositor.drawAnnotations([across, flatArrow], over: background, renderSize: size)

        assertColor(blueOnTop, 600, 100, blue, "the last of red, blue")
        assertColor(redOnTop, 600, 100, red, "the last of blue, red")
    }

    func testImageOverlayKeepsItsUprightPixelOrderAndOpacity() throws {
        let context = try XCTUnwrap(CGContext(
            data: nil, width: 2, height: 2, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        context.setFillColor(NSColor.red.cgColor)
        context.fill(CGRect(x: 0, y: 1, width: 1, height: 1))
        context.setFillColor(NSColor.green.cgColor)
        context.fill(CGRect(x: 1, y: 1, width: 1, height: 1))
        context.setFillColor(NSColor.blue.cgColor)
        context.fill(CGRect(x: 0, y: 0, width: 1, height: 1))
        context.setFillColor(NSColor.yellow.cgColor)
        context.fill(CGRect(x: 1, y: 0, width: 1, height: 1))
        let png = NSMutableData()
        let destination = try XCTUnwrap(CGImageDestinationCreateWithData(png, "public.png" as CFString, 1, nil))
        CGImageDestinationAddImage(destination, try XCTUnwrap(context.makeImage()), nil)
        XCTAssertTrue(CGImageDestinationFinalize(destination))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }
        try (png as Data).write(to: directory.appendingPathComponent("overlay.png"))

        let source = StudioOverlaySource(id: "overlay", file: "overlay.png", width: 2, height: 2)
        var project = StudioProject(
            id: "00000000-0000-0000-0000-000000000001",
            sources: StudioSources(screen: StudioScreenSource(width: 1920, height: 1080, duration: 60)),
            scenes: [StudioScene(layout: .screen)]
        )
        project.canvas.padding = 0
        project.overlaySources = [source]
        var annotation = StudioResolvedAnnotation(
            index: 0, kind: StudioAnnotationKind.image, opacity: 0.5, fill: "#FFFFFF", textColor: "#FFFFFF",
            anchor: StudioAnnotationPoint(x: 640, y: 360)
        )
        annotation.rect = StudioRect(x: 320, y: 180, width: 640, height: 360)
        annotation.mediaSourceId = source.id
        let drawn = compositor.drawAnnotations(
            [annotation], project: project, projectDirectory: directory, over: background, renderSize: size
        )

        assertColor(drawn, 480, 270, [128, 0, 0], "top-left source pixels")
        assertColor(drawn, 800, 270, [0, 128, 0], "top-right source pixels")
        assertColor(drawn, 480, 450, [0, 0, 128], "bottom-left source pixels")
        assertColor(drawn, 800, 450, [128, 128, 0], "bottom-right source pixels")
    }

    func testImageOverlayShadowNeverShowsACardThroughTransparentPixels() throws {
        let context = try XCTUnwrap(CGContext(
            data: nil, width: 2, height: 2, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        context.clear(CGRect(x: 0, y: 0, width: 2, height: 2))
        let png = NSMutableData()
        let destination = try XCTUnwrap(CGImageDestinationCreateWithData(png, "public.png" as CFString, 1, nil))
        CGImageDestinationAddImage(destination, try XCTUnwrap(context.makeImage()), nil)
        XCTAssertTrue(CGImageDestinationFinalize(destination))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }
        try (png as Data).write(to: directory.appendingPathComponent("clear.png"))

        let source = StudioOverlaySource(id: "clear", file: "clear.png", width: 2, height: 2)
        var project = StudioProject(
            id: "00000000-0000-0000-0000-000000000001",
            sources: StudioSources(screen: StudioScreenSource(width: 1920, height: 1080, duration: 60)),
            scenes: [StudioScene(layout: .screen)]
        )
        project.overlaySources = [source]
        var annotation = StudioResolvedAnnotation(
            index: 0, kind: StudioAnnotationKind.image, opacity: 1, fill: "#FFFFFF", textColor: "#FFFFFF",
            anchor: StudioAnnotationPoint(x: 640, y: 360)
        )
        annotation.rect = StudioRect(x: 320, y: 180, width: 640, height: 360)
        annotation.mediaSourceId = source.id
        annotation.shadow = true
        let gray = CIImage(color: CIColor(red: 0.5, green: 0.5, blue: 0.5)).cropped(to: CGRect(origin: .zero, size: size))
        let drawn = compositor.drawAnnotations(
            [annotation], project: project, projectDirectory: directory, over: gray, renderSize: size
        )

        // Only the shadow darkens the frame under a transparent image; nothing lightens it.
        let center = pixels(drawn, x: 640, y: 360)[0]
        XCTAssertLessThan(center[0], 110, "the shadow is drawn under the image: \(center)")
        XCTAssertEqual(center[0], center[2], accuracy: 3, "the shadow is neutral: \(center)")
        let far = pixels(drawn, x: 60, y: 60)[0]
        XCTAssertEqual(far[0], 128, accuracy: 3, "the frame elsewhere is unchanged: \(far)")
    }

    func testACalloutIsABoxWithItsTextAndAPointerToWhatItPointsAt() {
        let callout = StudioResolvedAnnotation(
            index: 0,
            kind: StudioAnnotationKind.callout,
            opacity: 1,
            fill: "#FFFFFF",
            textColor: "#000000",
            anchor: StudioAnnotationPoint(x: 900, y: 200),
            boxCenter: StudioAnnotationPoint(x: 300, y: 200),
            font: 40,
            maxTextWidth: 400,
            radius: 8,
            text: "MMMM"
        )
        let drawn = compositor.drawAnnotations([callout], over: background, renderSize: size)
        let row = pixels(drawn, x: 100, y: 200, width: 400)

        XCTAssertTrue(row.contains { $0.allSatisfy { $0 > 250 } }, "the box's fill is on the row through its middle")
        XCTAssertTrue(row.contains { $0.allSatisfy { $0 < 60 } }, "the text's ink is on the row through its middle")
        assertColor(drawn, 800, 200, white, "the pointer, on its way to the anchor")
        assertColor(drawn, 920, 200, black, "past the anchor")
        assertColor(drawn, 300, 80, black, "above the box")
        assertColor(drawn, 800, 519, black, "where a pointer drawn upside down would be")
    }

    func testATextHasABoxAndNoPointer() {
        let text = StudioResolvedAnnotation(
            index: 0,
            kind: StudioAnnotationKind.text,
            opacity: 1,
            fill: "#FFFFFF",
            textColor: "#000000",
            anchor: StudioAnnotationPoint(x: 640, y: 500),
            boxCenter: StudioAnnotationPoint(x: 640, y: 500),
            font: 40,
            maxTextWidth: 400,
            radius: 8,
            text: "MMMM"
        )
        let drawn = compositor.drawAnnotations([text], over: background, renderSize: size)
        let row = pixels(drawn, x: 440, y: 500, width: 400)

        XCTAssertTrue(row.contains { $0.allSatisfy { $0 > 250 } }, "the box's fill is on the row through its middle")
        XCTAssertTrue(row.contains { $0.allSatisfy { $0 < 60 } }, "the text's ink is on the row through its middle")
        assertColor(drawn, 1000, 500, black, "beside the box")
    }

    func testATextBoxsFillOpacityLetsThroughWhatIsUnderItButNotItsText() {
        var text = StudioResolvedAnnotation(
            index: 0,
            kind: StudioAnnotationKind.text,
            opacity: 1,
            fill: "#FFFFFF",
            textColor: "#FF0000",
            anchor: StudioAnnotationPoint(x: 640, y: 500),
            boxCenter: StudioAnnotationPoint(x: 640, y: 500),
            font: 40,
            maxTextWidth: 400,
            radius: 8,
            text: "MMMM"
        )
        text.fillOpacity = 0.5
        let half = pixels(compositor.drawAnnotations([text], over: background, renderSize: size), x: 440, y: 500, width: 400)

        XCTAssertTrue(half.contains { $0.allSatisfy { abs($0 - 128) <= 3 } }, "half of the white box over black")
        XCTAssertFalse(half.contains { $0.allSatisfy { $0 > 250 } }, "no part of the box is opaque")
        XCTAssertTrue(half.contains { $0[0] > 250 && $0[1] < 10 && $0[2] < 10 }, "the text's ink stays solid red")

        // Another opacity is another picture, not the one drawn before it.
        text.fillOpacity = 0
        let clear = pixels(compositor.drawAnnotations([text], over: background, renderSize: size), x: 440, y: 500, width: 400)

        XCTAssertFalse(clear.contains { $0[1] > 10 }, "no box at all: only red text over black")
        XCTAssertTrue(clear.contains { $0[0] > 250 }, "the text is still drawn")
    }

    private func emoji(_ text: String, shadow: Bool = false) -> StudioResolvedAnnotation {
        var emoji = StudioResolvedAnnotation(
            index: 0,
            kind: StudioAnnotationKind.emoji,
            opacity: 1,
            fill: "#FFFFFF",
            textColor: "#FFFFFF",
            anchor: StudioAnnotationPoint(x: 400, y: 300)
        )
        emoji.boxCenter = emoji.anchor
        emoji.font = 120
        emoji.text = text
        emoji.shadow = shadow
        return emoji
    }

    func testAnEmojiIsDrawnInItsOwnColors() {
        let drawn = compositor.drawAnnotations([emoji("🔥")], over: background, renderSize: size)
        var colored = 0
        for y in stride(from: 240, through: 360, by: 6) {
            colored += pixels(drawn, x: 300, y: y, width: 200).filter { ($0.max() ?? 0) - ($0.min() ?? 0) > 80 }.count
        }

        XCTAssertGreaterThan(colored, 20, "A fire in color, not in one color of gray")
        assertColor(drawn, 400, 619, black, "where an emoji drawn upside down would be")
        assertColor(drawn, 700, 300, black, "beside it")
    }

    func testAnEmojisShadowFallsUnderIt() {
        let paper = CIImage(color: CIColor(red: 1, green: 1, blue: 1)).cropped(to: CGRect(origin: .zero, size: size))
        let plain = compositor.drawAnnotations([emoji("🟥")], over: paper, renderSize: size)
        let shaded = compositor.drawAnnotations([emoji("🟥", shadow: true)], over: paper, renderSize: size)
        var darkerBelow = 0
        var darkerAbove = 0
        for y in 230...400 {
            let before = pixels(plain, x: 400, y: y)[0].reduce(0, +)
            let after = pixels(shaded, x: 400, y: y)[0].reduce(0, +)
            if after < before - 30 {
                if y > 300 { darkerBelow += 1 } else { darkerAbove += 1 }
            }
        }

        XCTAssertGreaterThan(darkerBelow, 0, "The shadow shows under the emoji")
        XCTAssertGreaterThan(darkerBelow, darkerAbove, "More of the shadow is below than above")
    }

    private func area(_ kind: String, fill: String, rect: StudioRect) -> StudioResolvedAnnotation {
        var area = StudioResolvedAnnotation(
            index: 0,
            kind: kind,
            opacity: 1,
            fill: fill,
            textColor: "#FFFFFF",
            anchor: StudioAnnotationPoint(x: rect.x + rect.width / 2, y: rect.y + rect.height / 2)
        )
        area.rect = rect
        return area
    }

    /// White on the left half and black on the right.
    private var halves: CIImage {
        CIImage(color: CIColor(red: 1, green: 1, blue: 1))
            .cropped(to: CGRect(x: 0, y: 0, width: size.width / 2, height: size.height))
            .composited(over: background)
    }

    func testMagnifySamplesLivePixelsAndShowsRotatedRedactionsAsDrawn() throws {
        let base = CIImage(color: CIColor(red: 0, green: 0, blue: 1)).cropped(to: CGRect(origin: .zero, size: size))
        let marker = CIImage(color: CIColor(red: 1, green: 0, blue: 0))
            .cropped(to: CGRect(x: 418, y: 720 - 328, width: 5, height: 5)).composited(over: base)
        var lens = area(StudioAnnotationKind.magnify, fill: "", rect: StudioRect(x: 292, y: 192, width: 216, height: 216))
        lens.radius = 108
        let first = try compositor.drawLenses([lens], over: marker, renderSize: size)
        assertColor(first, 440, 350, red, "twice the offset from the center")
        assertColor(try compositor.drawLenses([lens], over: base, renderSize: size), 440, 350, blue, "next frame")
        var fading = lens
        fading.opacity = 0.5
        assertColor(try compositor.drawLenses([fading], over: marker, renderSize: size), 440, 350, [128, 0, 128], "screen opacity")
        var plain = lens
        plain.lens.glassOptics = false
        let flat = try compositor.drawLenses([plain], over: marker, renderSize: size)
        assertColor(flat, 440, 350, red, "same sharp center")
        XCTAssertNotEqual(pixels(first, x: 506, y: 300), pixels(flat, x: 506, y: 300))
        plain.lens.zoom = 1
        assertColor(try compositor.drawLenses([lens, plain], over: marker, renderSize: size), 440, 350, blue, "no recursive zoom")

        var mask = area(StudioAnnotationKind.redact, fill: "#FFFFFF", rect: StudioRect(x: 388, y: 311, width: 44, height: 8))
        mask.rotation = 45
        mask.redactAmount = 6
        for style in [StudioRedactStyle.blur, .pixelate, .solid] {
            mask.redactStyle = style
            // The lens enlarges the redaction with a two-pixel safety margin, whatever the order.
            // Bilinear sampling can blend neighbouring pixelate cells, so allow the range of nearby redacted pixels.
            var padded = mask
            padded.rect = StudioRect(x: 386, y: 309, width: 48, height: 12)
            let redactedPicture = compositor.drawAnnotations([padded], over: marker, renderSize: size)
            let nearby = (324...326).flatMap { pixels(redactedPicture, x: 419, y: $0, width: 3) }
            let redacted = nearby[4]
            if style != .solid {
                XCTAssertGreaterThan(redacted.max() ?? 0, 60, "\(style) is not black")
            }
            for order in [[mask, lens], [lens, mask]] {
                let safe = try compositor.drawLenses(order, over: marker, renderSize: size)
                let result = compositor.drawAnnotations(order, over: safe, renderSize: size)
                let got = pixels(result, x: 440, y: 350)[0]
                let inRange = got.indices.allSatisfy { channel in
                    let values = nearby.map { $0[channel] }
                    return got[channel] >= values.min()! - 30 && got[channel] <= values.max()! + 30
                }
                XCTAssertTrue(inRange, "\(style): the lens shows \(got), not the redacted pixels \(nearby)")
                if style == .blur {
                    XCTAssertGreaterThan(zip(got, red).map { abs($0 - $1) }.max() ?? 0, 60, "the lens shows the hidden marker")
                }
            }
        }

        var fadingCover = mask
        fadingCover.redactStyle = .solid
        fadingCover.opacity = 0.25
        fadingCover.fill = "#00000040"
        let protectedFrame = try compositor.drawLenses([lens, fadingCover], over: marker, renderSize: size)
        assertColor(protectedFrame, 440, 350, black, "the lens never samples through a partially opaque cover")
        assertColor(protectedFrame, 440, 361, black, "the lens never samples through the rotated edge")

        mask.redactStyle = .blur
        let withoutTint = try compositor.drawLenses([lens, mask], over: marker, renderSize: size)
        let overTint = try compositor.drawLenses([lens, mask], over: background, source: marker, renderSize: size)
        assertColor(overTint, 440, 350, pixels(withoutTint, x: 440, y: 350)[0], "spotlight tint is not sampled")
    }

    func testARectangleHasItsOutlineOverItsInsideFill() {
        var rectangle = area(StudioAnnotationKind.rectangle, fill: "#FF0000", rect: StudioRect(x: 100, y: 100, width: 200, height: 100))
        rectangle.stroke = 10
        rectangle.shapeFill = "#0000FF"
        rectangle.shapeFillOpacity = 1
        let drawn = compositor.drawAnnotations([rectangle], over: background, renderSize: size)

        assertColor(drawn, 100, 150, red, "the outline, on the edge")
        assertColor(drawn, 200, 150, blue, "the inside fill")
        assertColor(drawn, 90, 150, black, "past the outline")
        assertColor(drawn, 200, 619, black, "where a rectangle drawn upside down would be")
    }

    func testABlurRedactionChangesOnlyWhatIsInsideIt() {
        var redaction = area(StudioAnnotationKind.redact, fill: "#1C1C1E", rect: StudioRect(x: 540, y: 200, width: 200, height: 200))
        redaction.redactStyle = .blur
        redaction.redactAmount = 20
        let drawn = compositor.drawAnnotations([redaction], over: halves, renderSize: size)

        let middle = pixels(drawn, x: 638, y: 300)[0]
        XCTAssertTrue(middle.allSatisfy { $0 > 20 && $0 < 235 }, "white and black are mixed where they meet inside it: \(middle)")
        assertColor(drawn, 539, 300, white, "just left of it")
        assertColor(drawn, 741, 300, black, "just right of it")
        assertColor(drawn, 638, 190, white, "just over it")
        assertColor(drawn, 642, 410, black, "just under it")
    }

    func testASolidRedactionCoversItsAreaInItsColor() {
        var redaction = area(StudioAnnotationKind.redact, fill: "#0000FF", rect: StudioRect(x: 540, y: 200, width: 200, height: 200))
        redaction.redactStyle = .solid
        let drawn = compositor.drawAnnotations([redaction], over: halves, renderSize: size)

        assertColor(drawn, 560, 300, blue, "inside, over white")
        assertColor(drawn, 720, 300, blue, "inside, over black")
        assertColor(drawn, 530, 300, white, "beside it")
    }

    func testRotationChangesAreaCoverageWithoutRotatingRedactedPixels() {
        var rectangle = area(StudioAnnotationKind.rectangle, fill: "#FFFFFF", rect: StudioRect(x: 540, y: 280, width: 200, height: 40))
        rectangle.shapeFill = "#FFFFFF"
        rectangle.shapeFillOpacity = 1
        rectangle.rotation = 90
        let shape = compositor.drawAnnotations([rectangle], over: background, renderSize: size)
        assertColor(shape, 640, 380, white, "the rotated rectangle's vertical extent")
        assertColor(shape, 720, 300, black, "outside the rotated rectangle")

        var redaction = area(StudioAnnotationKind.redact, fill: "#0000FF", rect: StudioRect(x: 540, y: 250, width: 200, height: 100))
        redaction.redactStyle = .blur
        redaction.redactAmount = 10
        redaction.rotation = 90
        let blurred = compositor.drawAnnotations([redaction], over: halves, renderSize: size)
        assertColor(blurred, 610, 230, white, "the source's left half stays on the left")
        assertColor(blurred, 670, 370, black, "the source's right half stays on the right")
        let upper = pixels(blurred, x: 630, y: 230)[0]
        let lower = pixels(blurred, x: 630, y: 370)[0]
        XCTAssertTrue(zip(upper, lower).allSatisfy { abs($0 - $1) <= 3 }, "the blurred vertical edge stays vertical")

        redaction.rotation = 45
        redaction.redactStyle = .solid
        let diagonal = compositor.drawAnnotations([redaction], over: halves, renderSize: size)
        assertColor(diagonal, 640, 300, blue, "inside the diagonal mask")
        assertColor(diagonal, 740, 390, black, "in its bounding box but outside the mask")
    }

    func testARedactionHidesTheAnnotationsUnderItAndNotThoseOverIt() {
        // The shaft runs from 94 to 106, away from the middle of the cell it is in.
        var redaction = area(StudioAnnotationKind.redact, fill: "#1C1C1E", rect: StudioRect(x: 500, y: 60, width: 200, height: 100))
        redaction.redactStyle = .pixelate
        redaction.redactAmount = 100
        let under = compositor.drawAnnotations([flatArrow, redaction], over: background, renderSize: size)
        let over = compositor.drawAnnotations([redaction, flatArrow], over: background, renderSize: size)

        let hidden = pixels(under, x: 600, y: 100)[0]
        XCTAssertFalse(zip(hidden, red).allSatisfy { abs($0 - $1) <= 3 }, "the shaft under it is not left as it was: \(hidden)")
        assertColor(over, 600, 100, red, "the shaft over it")
        assertColor(under, 400, 100, red, "the shaft beside it")
    }
}
