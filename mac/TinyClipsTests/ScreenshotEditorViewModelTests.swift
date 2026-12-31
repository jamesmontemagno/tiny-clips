import AppKit
import Combine
import SwiftUI
import XCTest
@testable import TinyClips

final class ScreenshotEditorViewModelTests: XCTestCase {
    @MainActor
    func testImagePlacementUsesCropPixelsAndHistoryRetainsTheSource() throws {
        let frame = CGRect(x: 120, y: 40, width: 1200, height: 800)
        XCTAssertEqual(ScreenshotImageGeometry.initialRect(size: CGSize(width: 1600, height: 900), in: frame),
                       CGRect(x: 420, y: 271.25, width: 600, height: 337.5))
        XCTAssertEqual(ScreenshotImageGeometry.initialRect(size: CGSize(width: 400, height: 1600), in: frame),
                       CGRect(x: 670, y: 240, width: 100, height: 400))
        let (editor, cleanup) = try makeEditor(width: 1600, height: 1000)
        defer { cleanup() }
        XCTAssertTrue(applyCrop(editor, to: frame, sourceSize: editor.imagePixelSize))
        let (icon, removeIcon) = try makeEditor(width: 64, height: 64)
        let pixels = try ScreenshotReplacement.decode(icon.sourceURL).image
        removeIcon()
        let base = editor.originalImage
        editor.placeImageAnnotation(pixels)
        let mark = try XCTUnwrap(editor.annotations.first)
        XCTAssertEqual(editor.editableSelectionIndex, 0)
        XCTAssertEqual(editor.inspectorTool, .image)
        XCTAssertEqual(editor.annotationPixelBounds(mark), CGRect(x: 688, y: 408, width: 64, height: 64))
        XCTAssertTrue(editor.originalImage === base)
        XCTAssertFalse(editor.replacementSaves.protectsInputs)
        editor.undo()
        XCTAssertTrue(editor.annotations.isEmpty)
        XCTAssertEqual(editor.appliedCropPixelRect, frame)
        editor.redo()
        XCTAssertTrue(editor.annotations.first?.imagePixels === pixels)
        XCTAssertNotNil(editor.renderFinalImage())
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.deleteSelectedAnnotation())
        editor.undo()
        XCTAssertTrue(editor.annotations.first?.imagePixels === pixels)
        let mapped = ScreenshotReplacementTransform(from: editor.imagePixelSize, to: CGSize(width: 800, height: 500),
                                                   placement: .fit).map(mark)
        XCTAssertTrue(mapped.imagePixels === pixels)
        XCTAssertEqual(mapped.rect, mark.rect)

        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.duplicateSelectedAnnotation())
        editor.updateSelectedAnnotationRotationDegrees(30)
        XCTAssertNotEqual(editor.annotations[1].id, mark.id)
        XCTAssertTrue(editor.annotations[1].imagePixels === pixels)
        XCTAssertEqual(editor.annotations[0].rotation, mark.rotation)
        XCTAssertEqual(editor.annotations[1].rotation, .pi / 6, accuracy: 1e-8)
        XCTAssertNotNil(editor.renderFinalImage())
    }

    @MainActor
    func testImageKeyboardEditsUseSourcePixelsAndPreserveRotationAndSelectionOnUndo() throws {
        let (editor, cleanup) = try makeEditor(width: 512, height: 256)
        defer { cleanup() }
        let pixels = try ScreenshotReplacement.decode(editor.sourceURL).image
        editor.placeImageAnnotation(pixels)
        editor.updateSelectedAnnotationRotationDegrees(45)
        editor.adjustSelectedImage(x: -10, y: 1)
        let moved = editor.annotations[0]
        XCTAssertEqual(moved.rect.midX * 512, 246)
        XCTAssertEqual(moved.rect.midY * 256, 129)
        editor.adjustSelectedImage(width: 10, height: -1)
        let resized = editor.annotations[0]
        XCTAssertEqual(resized.rect.width * 512, 266)
        XCTAssertEqual(resized.rect.height * 256, 127)
        XCTAssertEqual(resized.rect.midX, moved.rect.midX)
        XCTAssertEqual(resized.rect.midY, moved.rect.midY)
        XCTAssertEqual(resized.rotation, .pi / 4, accuracy: 0.0001)
        XCTAssertTrue(resized.imagePixels === pixels)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].rect, moved.rect)
        XCTAssertEqual(editor.editableSelectionIndex, 0)
        editor.redo()
        XCTAssertEqual(editor.annotations[0].rect, resized.rect)
        editor.adjustSelectedImage(width: -400)
        editor.adjustSelectedImage(width: -1)
        XCTAssertEqual(editor.annotations[0].rect.width * 512, 1)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].rect, resized.rect)
    }

    @MainActor
    func testImageKeyboardSelectionSkipsOtherMarksAndCroppedOutImages() throws {
        let (editor, cleanup) = try makeEditor(width: 512, height: 256)
        defer { cleanup() }
        let pixels = try ScreenshotReplacement.decode(editor.sourceURL).image
        editor.placeImageAnnotation(pixels)
        editor.annotations[0].rect = CGRect(x: 0, y: 0, width: 0.1, height: 0.1)
        editor.placeImageAnnotation(pixels)
        editor.selectedTool = .magnify
        XCTAssertTrue(editor.placeLensAtCenter())
        editor.placeImageAnnotation(pixels)
        let frame = CGRect(x: 128, y: 64, width: 256, height: 128)
        XCTAssertTrue(applyCrop(editor, to: frame, sourceSize: editor.imagePixelSize))
        XCTAssertTrue(editor.canSelectImageFromCanvas)
        XCTAssertTrue(editor.cycleSelection(of: .image))
        XCTAssertEqual(editor.editableSelectionIndex, 1)
        XCTAssertTrue(editor.cycleSelection(of: .image, backwards: true))
        XCTAssertEqual(editor.editableSelectionIndex, 3)
        editor.adjustSelectedImage(x: -512)
        XCTAssertEqual(editor.annotations[3].rect.midX * 512, frame.minX)
        XCTAssertTrue(editor.clearAnnotationSelection())
        XCTAssertTrue(editor.cycleSelection(of: .image, backwards: true))
        XCTAssertEqual(editor.editableSelectionIndex, 3)
        editor.selectedTool = .crop
        XCTAssertFalse(editor.canSelectImageFromCanvas)
        XCTAssertFalse(editor.cycleSelection(of: .image))
    }

    @MainActor
    func testImageRotatedCornersStayAnchoredAndShiftUsesOriginalPixelsMidDrag() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let pixels = try ScreenshotReplacement.decode(editor.sourceURL).image
        editor.placeImageAnnotation(pixels)
        let size = editor.imagePixelSize
        let original = CGRect(x: 0.35, y: 0.3, width: 0.3, height: 0.4)
        let angle: CGFloat = .pi / 6
        editor.annotations[0].rect = original
        editor.annotations[0].rotation = angle
        func normalized(_ p: CGPoint) -> CGPoint { CGPoint(x: p.x / size.width, y: p.y / size.height) }
        let corners = RotatableAnnotationGeometry.corners(of: original, rotation: angle, in: size)
        XCTAssertEqual(editor.annotationIndex(at: CGPoint(x: 0.5, y: 0.5)), 0)
        XCTAssertNil(editor.annotationIndex(at: original.origin))
        for index in corners.indices {
            editor.selectedAnnotationIndex = 0
            let start = normalized(corners[index])
            let anchor = corners[3 - index]
            let local = CGPoint(x: anchor.x + (index.isMultiple(of: 2) ? -140 : 140),
                                y: anchor.y + (index < 2 ? -60 : 60))
            let end = normalized(RotatableAnnotationGeometry.rotate(local, around: anchor, by: angle))
            editor.handleDrag(start: start, current: end)
            let free = editor.annotations[0].rect
            XCTAssertEqual(free.width * size.width, 140, accuracy: 0.001)
            XCTAssertEqual(free.height * size.height, 60, accuracy: 0.001)
            editor.handleDrag(start: start, current: end, isAspectLocked: true)
            let locked = editor.annotations[0].rect
            XCTAssertEqual(locked.width * size.width, 136, accuracy: 0.001)
            XCTAssertEqual(locked.height * size.height, 68, accuracy: 0.001)
            for rect in [free, locked] {
                let fixed = RotatableAnnotationGeometry.corners(of: rect, rotation: angle, in: size)[3 - index]
                XCTAssertEqual(fixed.x, anchor.x, accuracy: 0.001)
                XCTAssertEqual(fixed.y, anchor.y, accuracy: 0.001)
            }
            editor.handleDragEnd(start: start, end: end)
            XCTAssertEqual(editor.annotations[0].rect, free)
            editor.undo()
            XCTAssertEqual(editor.annotations[0].rect, original)
        }
        editor.selectedAnnotationIndex = 0
        editor.handleDrag(start: normalized(corners[0]), current: normalized(corners[3]))
        XCTAssertEqual(editor.annotations[0].rect.width * size.width, 1, accuracy: 0.001)
        editor.finishCancelledGesture()
        XCTAssertEqual(editor.annotations[0].rect, original)
        let grip = RotatableAnnotationGeometry.rotationHandle(for: original, rotation: angle, in: size)
        editor.handleDragEnd(start: normalized(grip), end: CGPoint(x: 0.7, y: 0.48), isAspectLocked: true)
        XCTAssertEqual(try XCTUnwrap(editor.selectedAnnotationRotationDegrees()), 90, accuracy: 0.001)
        editor.handleDragEnd(start: CGPoint(x: 0.5, y: 0.5), end: CGPoint(x: 0.6, y: 0.4))
        XCTAssertEqual(editor.annotations[0].rect.midX, 0.6, accuracy: 0.001)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].rect, original)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].rotation, angle)
        editor.undo()
        XCTAssertTrue(editor.annotations.isEmpty)
    }

    @MainActor
    func testImageStyleDefaultsMigrateAndRestyleOnlyChangedImagesTogether() throws {
        let (fixture, cleanup) = try makeEditor()
        defer { cleanup() }
        let suite = "ImageDefaults-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = ScreenshotDefaultToolPreferences(defaults: defaults)
        var old = fixture.lookStyle.tools
        old.numberSize = 1.25
        var json = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(old)) as? [String: Any])
        json.removeValue(forKey: "image")
        defaults.set(try JSONSerialization.data(withJSONObject: json), forKey: ScreenshotDefaultToolPreferences.key)
        let editor = ScreenshotEditorViewModel(url: fixture.sourceURL, toolPreferences: preferences)
        editor.selectedTool = .image
        XCTAssertEqual(editor.lookStyle.tools.numberSize, 1.25)
        XCTAssertEqual(editor.imageAppearanceForInspector, ScreenshotImageAppearance())
        let pixels = try ScreenshotReplacement.decode(editor.sourceURL).image
        editor.imageAppearanceForInspector.cornerRadius = 9
        editor.placeImageAnnotation(pixels)
        editor.setAdjustingSelectedPaint(true)
        editor.imageAppearanceForInspector.cornerRadius = 16
        editor.imageAppearanceForInspector.cornerRadius = 30
        editor.setAdjustingSelectedPaint(false)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].imageAppearance.cornerRadius, 9)
        XCTAssertEqual(editor.editableSelectionIndex, 0)
        editor.redo()
        editor.placeImageAnnotation(pixels)
        editor.updateSelectedAnnotationRotationDegrees(45)
        editor.flushDefaultTools()
        XCTAssertEqual(try preferences.load(over: old).image.cornerRadius, 9)
        let appearance = ScreenshotImageAppearance(cornerRadius: 14,
            dropShadow: .init(enabled: true, blur: 25, opacity: 0.4, offsetX: -10, offsetY: 18), opacity: 0.7)
        var legacy = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(appearance)) as? [String: Any])
        legacy.removeValue(forKey: "opacity")
        let migrated = try JSONDecoder().decode(ScreenshotImageAppearance.self, from: JSONSerialization.data(withJSONObject: legacy))
        XCTAssertEqual(migrated.opacity, 1)
        XCTAssertEqual(migrated.dropShadow, appearance.dropShadow)
        var style = editor.lookStyle
        style.tools.image = appearance
        let named = ScreenshotLook(id: UUID(), name: "Images", style: style)
        let draft = ScreenshotStyleDraft(named)
        draft.inspector.imageAppearanceForInspector.dropShadow.enabled = false
        XCTAssertEqual(draft.style.tools.image.dropShadow.offsetX, -10)
        XCTAssertTrue(named.style.tools.image.dropShadow.enabled)
        XCTAssertEqual(try JSONDecoder().decode(ScreenshotLook.self, from: JSONEncoder().encode(named)), named)
        editor.applyLook(named)
        editor.placeImageAnnotation(pixels)
        XCTAssertEqual(editor.annotations.map(\.imageAppearance.cornerRadius), [30, 9, 14])
        let before = editor.annotations
        XCTAssertEqual(editor.restyleCount, 2)
        editor.restyleExistingMarkup()
        XCTAssertEqual(editor.restyleCount, 0)
        XCTAssertTrue(editor.annotations.allSatisfy { $0.imageAppearance == appearance && $0.imagePixels === pixels })
        XCTAssertEqual(editor.annotations.map(\.rect), before.map(\.rect))
        XCTAssertEqual(editor.annotations.map(\.rotation), before.map(\.rotation))
        editor.undo()
        XCTAssertEqual(editor.annotations.map(\.imageAppearance), before.map(\.imageAppearance))
        XCTAssertFalse(editor.isModified(named))
        editor.clearAnnotationSelection()
        editor.imageAppearanceForInspector.dropShadow.enabled = false
        XCTAssertTrue(editor.isModified(named))
        editor.flushDefaultTools()
        XCTAssertEqual(try preferences.load(over: old).image.cornerRadius, 9)
    }

    @MainActor
    func testEditorImageAcquisitionIsPrivateCancellableAndBusySafe() async throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let manager = CaptureManager()
        let pixels = try ScreenshotReplacement.decode(editor.sourceURL).image
        let acquired = try await manager.performEditorCapture(for: .add, checkPermission: { true }) {
            XCTAssertTrue(manager.isAnyCaptureInProgress)
            do {
                _ = try await manager.captureEditorImage(for: .add)
                XCTFail("A nested capture must not reach the picker")
            } catch ScreenshotReplacementError.busy {}
            return (pixels, 2)
        }
        XCTAssertTrue(acquired?.image === pixels)
        let cancelled = try await manager.performEditorCapture(for: .add, checkPermission: { true }) { nil }
        XCTAssertNil(cancelled)
        do {
            _ = try await manager.performEditorCapture(for: .add, checkPermission: { false }) {
                XCTFail("Denied capture must not request pixels")
                return nil
            }
            XCTFail("Permission denial is not a cancellation")
        } catch ScreenshotImageInput.Failure.denied {}
        XCTAssertFalse(manager.isAnyCaptureInProgress)
        XCTAssertFalse(editor.canUndo)
    }

    @MainActor
    func testReplacementRefusesBusyCaptureAndDamagedFiles() async throws {
        let manager = CaptureManager()
        try await manager.performAutomationCapture {
            do {
                _ = try await manager.captureReplacement()
                XCTFail("An editor must not take over another capture")
            } catch ScreenshotReplacementError.busy {
                XCTAssertTrue(manager.isScreenshotCaptureInProgress)
            }
        }
        XCTAssertFalse(manager.isAnyCaptureInProgress)
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let truncated = try Data(contentsOf: editor.sourceURL).dropLast(12)
        try truncated.write(to: editor.sourceURL)
        XCTAssertThrowsError(try ScreenshotReplacement.decode(editor.sourceURL))
    }

    @MainActor
    func testReplacementDraftMapsFullSourcePixelsAndCommitsOnce() throws {
        let (editor, cleanup) = try makeEditor()
        let (other, cleanupOther) = try makeEditor(width: 1200, height: 400)
        defer { cleanup(); cleanupOther() }
        let source = try ScreenshotReplacement(image: XCTUnwrap(other.originalImage?.cgImage(forProposedRect: nil, context: nil, hints: nil)), scale: 2)
        let crop = CGRect(x: 100, y: 25, width: 250, height: 150)
        XCTAssertTrue(applyCrop(editor, to: crop, sourceSize: editor.imagePixelSize))
        let arrow = ScreenshotAnnotation(tool: .arrow, rect: CGRect(x: 0.75, y: 0.5, width: -0.25, height: 0),
                                         color: .red, lineWidth: 1, text: "", points: [])
        var label = ScreenshotAnnotation(tool: .callout, rect: CGRect(x: 0.3, y: 0.4, width: 0.25, height: 0.2),
                                         color: .blue, lineWidth: 2, text: "Check", points: [CGPoint(x: 0.25, y: 0.75)])
        label.rotation = .pi / 4
        editor.annotations = [arrow, label]
        editor.placeNumberAnnotation(at: CGPoint(x: 0.7, y: 0.6))
        editor.selectedAnnotationIndex = 0
        editor.canvasPadding = 12
        let ids = editor.annotations.map(\.id)
        let image = editor.originalImage
        let draft = editor.replacementPreview(source)
        draft.placeMarks(from: editor, placement: .pixels)
        XCTAssertEqual(draft.appliedCropPixelRect, crop)
        XCTAssertEqual(draft.annotations[0].rect.origin.x * 1200, 300, accuracy: 0.001)
        draft.placeMarks(from: editor, placement: .fit)
        XCTAssertEqual(draft.appliedCropPixelRect, CGRect(x: 400, y: 50, width: 500, height: 300))
        XCTAssertEqual(draft.annotations[0].rect.size.width * 1200, -200, accuracy: 0.001)
        XCTAssertEqual(draft.annotations[0].lineWidth, 2)
        XCTAssertEqual(draft.markBounds(draft.annotations[0]).height, editor.markBounds(arrow).height * 2, accuracy: 0.001)
        XCTAssertEqual(draft.annotations[1].points[0].x * 1200, 400, accuracy: 0.001)
        XCTAssertEqual(draft.annotations[1].rotation, label.rotation)
        XCTAssertEqual(draft.annotations[1].fontSize * 1200, label.fontSize * 800, accuracy: 0.001)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.appliedCropPixelRect, crop)
        XCTAssertTrue(editor.originalImage === image)
        XCTAssertFalse(editor.replacementSaves.protectsInputs)

        XCTAssertTrue(editor.applyReplacement(source, preview: draft))
        XCTAssertEqual(editor.annotations.map(\.id), ids)
        XCTAssertEqual(editor.annotations.map(\.rect), draft.annotations.map(\.rect))
        XCTAssertEqual(editor.nextNumberLabel, 2)
        XCTAssertEqual(editor.canvasPadding, 12)
        XCTAssertFalse(editor.canPublishImage)
        editor.confirmPrivacyReview()
        editor.undo()
        XCTAssertTrue(editor.originalImage === image)
        XCTAssertEqual(editor.annotations[0].rect, arrow.rect)
        XCTAssertEqual(editor.appliedCropPixelRect, crop)
        XCTAssertFalse(editor.canPublishImage)
        editor.confirmPrivacyReview()
        editor.redo()
        XCTAssertTrue(editor.originalImage === source.image)
        XCTAssertEqual(editor.appliedCropPixelRect, draft.appliedCropPixelRect)
        XCTAssertFalse(editor.canPublishImage)
        editor.confirmPrivacyReview()
        editor.annotations[1].rect.origin.x += 0.01
        XCTAssertTrue(editor.canPublishImage)
        XCTAssertTrue(applyCrop(editor, to: CGRect(x: 0, y: 0, width: 1200, height: 400), sourceSize: editor.imagePixelSize))
        XCTAssertFalse(editor.canPublishImage)
        editor.confirmPrivacyReview()
        editor.undo()
        XCTAssertFalse(editor.canPublishImage)
    }

    @MainActor
    func testReplacementRejectsDisjointCropAndRecoversHiddenMarksWithoutResizing() throws {
        let (editor, cleanup) = try makeEditor()
        let (other, cleanupOther) = try makeEditor(width: 150, height: 100)
        defer { cleanup(); cleanupOther() }
        let source = try ScreenshotReplacement(image: XCTUnwrap(other.originalImage?.cgImage(forProposedRect: nil, context: nil, hints: nil)), scale: 1)
        let mask = ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.85, y: 0.5, width: 0.05, height: 0.1),
                                        color: .black, lineWidth: 0, text: "", points: [])
        let box = ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.25, y: 0.1, width: 0.5, height: 0.2),
                                       color: .red, lineWidth: 4, text: "", points: [])
        editor.annotations = [mask, box]
        XCTAssertTrue(applyCrop(editor, to: CGRect(x: 200, y: 0, width: 200, height: 200), sourceSize: editor.imagePixelSize))
        let draft = editor.replacementPreview(source)
        draft.placeMarks(from: editor, placement: .pixels)
        XCTAssertFalse(editor.applyReplacement(source, preview: draft))
        XCTAssertNil(editor.replacementID)
        XCTAssertTrue(applyCrop(editor, to: CGRect(x: 50, y: 0, width: 200, height: 200), sourceSize: editor.imagePixelSize))
        draft.placeMarks(from: editor, placement: .pixels)
        XCTAssertTrue(draft.replacementCropClipped)
        XCTAssertEqual(draft.marksOutsideFrame, [0, 1])
        draft.bringIntoFrame(box.id, inPreview: true)
        XCTAssertEqual(draft.annotations[1].rect.midX * 150, 100, accuracy: 0.001)
        XCTAssertEqual(draft.annotations[1].rect.width * 150, 200, accuracy: 0.001)
        XCTAssertTrue(editor.applyReplacement(source, preview: draft))
        editor.confirmPrivacyReview()
        editor.bringIntoFrame(mask.id)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.marksOutsideFrame, [1])
        XCTAssertFalse(editor.canPublishImage)
        editor.confirmPrivacyReview()
        editor.undo()
        XCTAssertEqual(editor.marksOutsideFrame, [0, 1])
        XCTAssertFalse(editor.canPublishImage)
    }

    @MainActor
    func testLookCatalogPublishesOnlyValidatedLocalRecipes() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let url = folder.appendingPathComponent("Looks.json")
        let catalog = ScreenshotLookCatalog(url: url)
        try catalog.reload()
        editor.selectedColor = Color(.sRGB, red: 12 / 255, green: 32 / 255, blue: 76 / 255, opacity: 210 / 255)
        editor.wallpaperImage = editor.originalImage
        editor.setBackgroundStyle(.wallpaper)
        editor.annotations = [ScreenshotAnnotation(tool: .text, rect: .zero, color: .green, lineWidth: 3, text: "Not a recipe", points: [])]
        editor.selectedAnnotationIndex = 0
        let docs = try catalog.create(name: "  Product docs  ", style: editor.lookStyle)
        XCTAssertEqual(docs.name, "Product docs")
        XCTAssertEqual(docs.style.tools.badge.rawValue, 0xD20C204C)
        XCTAssertEqual(docs.style.canvas.backdrop, .keep)
        let good = try Data(contentsOf: url)
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: good) as? [String: Any])
        XCTAssertEqual(Set(json.keys), ["version", "looks"])
        let entry = try XCTUnwrap((json["looks"] as? [[String: Any]])?.first)
        XCTAssertEqual(Set(entry.keys), ["id", "name", "style"])
        XCTAssertFalse(String(decoding: good, as: UTF8.self).contains("Not a recipe"))
        XCTAssertFalse(String(decoding: good, as: UTF8.self).contains(editor.sourceURL.lastPathComponent))
        for name in [" ", " product DOCS ", "Custom", "one\ntwo", "one\u{2028}two", "bad\u{0001}name"] {
            XCTAssertThrowsError(try catalog.create(name: name, style: docs.style))
        }
        var invalid = docs.style
        invalid.tools.strokes["arrow"]?.width = .nan
        XCTAssertThrowsError(try catalog.update(docs, style: invalid))
        XCTAssertEqual(try Data(contentsOf: url), good)
        let other = ScreenshotLookCatalog(url: url)
        try other.reload()
        XCTAssertEqual(other.looks, [docs])
        try other.rename(docs, to: "Docs")
        XCTAssertThrowsError(try catalog.delete(docs))
        try catalog.reload()
        XCTAssertEqual(catalog.looks.first?.id, docs.id)
        let renamed = try XCTUnwrap(catalog.looks.first)
        XCTAssertEqual(renamed.name, "Docs")
        for bad in ["{", #"{"version":3,"looks":[]}"#, #"{"version":1,"looks":[],"imagePath":"private"}"#] {
            try Data(bad.utf8).write(to: url)
            XCTAssertThrowsError(try catalog.reload())
            XCTAssertThrowsError(try catalog.delete(renamed))
            XCTAssertEqual(catalog.looks, [renamed])
            XCTAssertEqual(try Data(contentsOf: url), Data(bad.utf8))
        }
        try good.write(to: url)
        try catalog.reload()
        if geteuid() != 0 {
            try FileManager.default.setAttributes([.posixPermissions: 0o555], ofItemAtPath: folder.path)
            defer { try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: folder.path) }
            XCTAssertThrowsError(try catalog.delete(docs))
            XCTAssertEqual(catalog.looks, [docs])
            XCTAssertEqual(try Data(contentsOf: url), good)
        }
    }

    @MainActor
    func testLookCatalogDuplicatesWithACopyNameThatIsNotInUse() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let catalog = ScreenshotLookCatalog(url: folder.appendingPathComponent("Looks.json"))
        let docs = try catalog.create(name: "Docs", style: ScreenshotStyleDraft.starter)
        let copy = try catalog.duplicate(docs)
        XCTAssertEqual(copy.name, "Docs copy")
        XCTAssertNotEqual(copy.id, docs.id)
        XCTAssertEqual(copy.style, docs.style)
        XCTAssertEqual(try catalog.duplicate(docs).name, "Docs copy 2")
        XCTAssertEqual(try catalog.duplicate(copy).name, "Docs copy copy")
        _ = try catalog.create(name: "x copy", style: docs.style)
        let plain = try catalog.create(name: "X", style: docs.style)
        XCTAssertEqual(try catalog.duplicate(plain).name, "X copy 2", "names are compared ignoring case")
        XCTAssertEqual(catalog.looks.count, 7)
        XCTAssertThrowsError(try catalog.duplicate(ScreenshotLook(id: UUID(), name: "Gone", style: docs.style)))
    }

    @MainActor
    func testScreenshotStyleNamesAllowJoinControlsButRejectLineSeparatorsAndControls() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let catalog = ScreenshotLookCatalog(url: folder.appendingPathComponent("Looks.json"))
        let style = ScreenshotStyleDraft.starter

        XCTAssertEqual(try catalog.create(name: "👩‍💻 design", style: style).name, "👩‍💻 design")
        XCTAssertEqual(try catalog.create(name: "left\u{200C}right", style: style).name, "left\u{200C}right")
        for name in ["one\u{2028}two", "bad\u{0001}name"] {
            XCTAssertThrowsError(try catalog.create(name: name, style: style))
        }
    }

    @MainActor
    func testStyleSummaryNamesWhatAScreenshotStyleChanges() {
        var style = ScreenshotStyleDraft.starter
        XCTAssertEqual(StyleSummary.text(for: style), "Gradient backdrop · 52 px padding · 22 px corners · Shadow")
        style.canvas.backdrop = .solid(ScreenshotLookColor(rawValue: 0xFF112233))
        style.canvas.layout.frame = .landscapeSixteenByNine
        style.canvas.padding = 0
        style.canvas.corners = 0.4
        style.canvas.shadow = 0
        XCTAssertEqual(StyleSummary.text(for: style), "Solid backdrop · 16:9")
        style.canvas.backdrop = .keep
        XCTAssertEqual(StyleSummary.text(for: style), "Keeps your background · 16:9")
        style.canvas.backdrop = .none
        style.canvas.layout.frame = .original
        XCTAssertEqual(StyleSummary.text(for: style), "No backdrop")
    }

    @MainActor
    func testStyleSettingsSaveNameAndPaintTogetherWithoutEditingAnOpenScreenshot() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let url = folder.appendingPathComponent("ScreenshotLooks.json")
        let catalog = ScreenshotLookCatalog(url: url)
        var draft = ScreenshotStyleDraft()
        draft.name = "  Product docs  "
        draft.inspector.gradientDirectionDegrees = 42.5
        draft.inspector.selectShapeTool(.rectangle)
        draft.inspector.lineWidth = 4.5
        draft.inspector.selectedFillColor = ScreenshotLookColor(rawValue: 0x33112233).color
        draft.inspector.selectedTool = .text
        draft.inspector.updateTextColor(.white)
        draft.inspector.updateTextBoxBackgroundColor(.black)
        XCTAssertFalse(FileManager.default.fileExists(atPath: url.path))
        try draft.save(to: catalog)
        let original = try XCTUnwrap(catalog.looks.first)
        XCTAssertEqual(original.name, "Product docs")
        XCTAssertEqual(ScreenshotStyleDraft(original).style, draft.style)
        let custom = editor.lookStyle
        editor.applyLook(original)
        let applied = editor.lookStyle
        let saved = try Data(contentsOf: url)

        var edit = ScreenshotStyleDraft(original)
        edit.name = "Custom"
        edit.inspector.setBackgroundStyle(.wallpaper)
        edit.inspector.canvasPadding = 0
        edit.inspector.selectedTool = .text
        edit.inspector.updateTextBoxBorderColor(.blue)
        edit.inspector.useAutomaticTextColor()
        XCTAssertEqual(edit.style.canvas.backdrop, .keep)
        XCTAssertEqual(catalog.looks, [original])
        XCTAssertThrowsError(try edit.save(to: catalog))
        edit.name = " Client demo "
        edit.inspector.selectedEmoji = "Not a sticker"
        XCTAssertThrowsError(try edit.save(to: catalog))
        XCTAssertEqual(try Data(contentsOf: url), saved)
        edit.inspector.selectedEmoji = EmojiPalette.defaultEmoji
        try edit.save(to: catalog)
        XCTAssertThrowsError(try catalog.saveEdit(original, name: "Stale", style: draft.style))
        let reopened = ScreenshotLookCatalog(url: url)
        try reopened.reload()
        let updated = try XCTUnwrap(editor.activeLook(in: reopened))
        XCTAssertEqual(updated, ScreenshotLook(id: original.id, name: "Client demo", style: edit.style))
        XCTAssertEqual(ScreenshotStyleDraft(updated).style, edit.style)
        XCTAssertTrue(editor.isModified(updated))
        XCTAssertEqual(editor.lookStyle, applied)
        try catalog.delete(updated)
        XCTAssertNil(editor.activeLook(in: catalog))
        XCTAssertEqual(editor.lookStyle, applied)
        editor.undo()
        XCTAssertEqual(editor.lookStyle, custom)
        XCTAssertFalse(editor.canUndo)
        editor.redo()
        XCTAssertEqual(editor.lookStyle, applied)
    }

    @MainActor
    func testStyleSettingsKeepInactiveGradientValuesOutOfSolidAndTransparentStyles() {
        let draft = ScreenshotStyleDraft()
        let first = ScreenshotLookColor(rawValue: 0x77446688)
        let second = ScreenshotLookColor(rawValue: 0xBB224466)
        draft.inspector.backgroundColor = first.color
        draft.inspector.backgroundSecondaryColor = second.color
        draft.inspector.gradientDirectionDegrees = 315
        draft.inspector.setBackgroundStyle(.solid)
        XCTAssertEqual(draft.style.canvas.backdrop, .solid(first))
        draft.inspector.setBackgroundStyle(.transparent)
        XCTAssertEqual(draft.style.canvas.backdrop, .none)
        draft.inspector.setBackgroundStyle(.gradient)
        XCTAssertEqual(draft.style.canvas.backdrop, .gradient(first, second, 315))
    }

    @MainActor
    func testPerVariantDefaultsRoundTripAndRestyleOnlyMatchingPaint() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 400)
        defer { cleanup() }
        let draft = ScreenshotStyleDraft().inspector
        draft.horizontalExportAlignment = .leading
        draft.expandsCanvasForAnnotations = false
        draft.selectedTool = .arrow
        draft.selectedColor = .orange
        draft.arrowShape = .tapered
        draft.outlineWidth = 5
        for (index, kind) in ShapeKind.allCases.enumerated() {
            draft.selectShapeTool(kind)
            draft.lineWidth = CGFloat(index + 2)
        }
        draft.selectedTool = .text
        draft.textIsItalic = true
        for (index, shape) in CalloutShape.allCases.enumerated() {
            draft.setCalloutShape(shape)
            draft.textFontSize = CGFloat(30 + index)
            draft.updateTextBoxPadding(23)
            draft.updateTextColor(.purple)
        }
        draft.updateLens(MagnifyLens(zoom: 3, glassOptics: false), sizePercent: 55)
        draft.pointerDefault.style = .hand
        draft.setPointerSize(88)
        draft.chooseEmoji("👍")
        draft.setRedactMode(.pixelate)
        draft.redactionStrength = .heavy
        let style = try JSONDecoder().decode(ScreenshotLookStyle.self, from: JSONEncoder().encode(draft.lookStyle))
        XCTAssertTrue(style.tools.isValid)
        let look = ScreenshotLook(id: UUID(), name: "Docs", style: style)
        let bounds = CGRect(x: 0.2, y: 0.2, width: 0.3, height: 0.2)
        editor.annotations = [
            .init(tool: .shape, rect: bounds, color: .green, lineWidth: 1, text: "", points: [], shapeKind: .star),
            .init(tool: .callout, rect: bounds, color: .black, lineWidth: 1, text: "Keep", points: [], fontSize: 18, calloutShape: .oval),
            .init(tool: .blur, rect: bounds, color: .black, lineWidth: 1, text: "", points: [], isOpaqueRedaction: true)
        ]
        editor.selectedTool = .arrow
        editor.selectedAnnotationIndex = 0
        editor.applyLook(look)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.annotations[0].lineWidth, 1)
        XCTAssertEqual(editor.arrowShape, .tapered)
        XCTAssertEqual(editor.outlineWidth, 5)
        XCTAssertEqual(editor.horizontalExportAlignment, .leading)
        XCTAssertFalse(editor.expandsCanvasForAnnotations)
        XCTAssertEqual(editor.restyleCount, 2)
        editor.restyleExistingMarkup()
        XCTAssertEqual(editor.restyleCount, 0)
        XCTAssertEqual(editor.annotations[0].lineWidth, 4)
        XCTAssertEqual(editor.annotations[1].fontSize, 18)
        XCTAssertEqual(editor.annotations[1].text, "Keep")
        XCTAssertTrue(editor.annotations[2].isOpaqueRedaction)
        editor.undo()
        XCTAssertEqual(editor.restyleCount, 2)
        for (index, kind) in ShapeKind.allCases.enumerated() {
            editor.selectShapeTool(kind)
            XCTAssertEqual(editor.lineWidth, CGFloat(index + 2))
        }
        editor.selectedTool = .text
        for (index, shape) in CalloutShape.allCases.enumerated() {
            editor.setCalloutShape(shape)
            XCTAssertEqual(editor.textFontSize, CGFloat(30 + index))
            XCTAssertEqual(editor.defaultTextAppearance.style.padding, 23)
        }
        editor.setCalloutShape(nil)
        XCTAssertTrue(editor.textIsItalic)
        XCTAssertEqual(editor.lensSizePercent, 55)
        XCTAssertEqual(editor.pointerSizeForInspector, 88)
        XCTAssertEqual(editor.redactMode, .pixelate)
        XCTAssertEqual(editor.selectedEmoji, "👍")
        XCTAssertFalse(editor.isModified(look))
        editor.textFontSize = 48
        editor.selectedTool = .arrow
        XCTAssertTrue(editor.isModified(look))
        XCTAssertEqual(ScreenshotLookColor(editor.selectedColor), ScreenshotLookColor(.orange))
        editor.applyLook(look)
        XCTAssertFalse(editor.isModified(look))
    }

    @MainActor
    func testCatalogRejectsPaintOnlyStylesWithoutChangingTheFile() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: url) }
        let bytes = Data(#"{"version":1,"looks":[{"id":"C4F07974-019F-4BD1-B081-C5C0DE5E1157","name":"Old","style":{"marks":{"ink":4278190335,"width":4,"fill":0,"outline":4294967295,"outlineWidth":2,"numeral":4294967295},"canvas":{"backdrop":{"none":{}},"padding":0,"corners":4,"shadow":3}}}]}"#.utf8)
        try bytes.write(to: url)
        let catalog = ScreenshotLookCatalog(url: url)
        XCTAssertThrowsError(try catalog.reload())
        XCTAssertEqual(try Data(contentsOf: url), bytes)
        XCTAssertThrowsError(try catalog.create(name: "New", style: ScreenshotStyleDraft().style))
        XCTAssertEqual(try Data(contentsOf: url), bytes)
        XCTAssertTrue(catalog.looks.isEmpty)
    }

    @MainActor
    func testStyleSamplesRenderActualNewMarksWithoutDocumentContent() throws {
        let window = try XCTUnwrap(ScreenshotStyleSample.window)
        let draft = ScreenshotStyleDraft().inspector
        draft.selectedTool = .arrow
        draft.arrowShape = .tapered
        draft.setRedactMode(.pixelate)
        for tool in EditTool.toolbarTools where tool != .crop && tool != .move && tool != .spotlight {
            let sample = ScreenshotEditorViewModel(style: draft.lookStyle)
            XCTAssertNotNil(sample.renderStyleSample(on: window, tool: tool), tool.label)
            if tool == .arrow { XCTAssertEqual(sample.annotations.first?.arrow, .tapered) }
            if tool == .blur { XCTAssertTrue(sample.annotations.first?.isPixelatedRedaction == true) }
        }
        // Settings offers no Spotlight style sample; it has no stored look to preview.
        XCTAssertNil(ScreenshotEditorViewModel(style: draft.lookStyle).renderStyleSample(on: window, tool: .spotlight))
        draft.selectedTool = .text
        draft.setCalloutShape(.oval)
        draft.applyTextBoxPreset(.solid)
        draft.setTextAccent(.black)
        draft.updateTextBoxPadding(10)
        let sample = ScreenshotEditorViewModel(style: draft.lookStyle)
        XCTAssertNotNil(sample.renderStyleSample(on: window, tool: .text, callout: .oval))
        let bubble = try XCTUnwrap(sample.annotations.first)
        XCTAssertEqual(bubble.calloutShape, .oval)
        XCTAssertEqual(ScreenshotLookColor(bubble.textBoxStyle.backgroundColor), ScreenshotLookColor(.black))
        XCTAssertEqual(ScreenshotLookColor(bubble.color), ScreenshotLookColor(.white))
        XCTAssertFalse(bubble.textThemeOverrides.contains(.foreground))
        XCTAssertNil(draft.originalImage)
        XCTAssertTrue(draft.annotations.isEmpty)
    }

    @MainActor
    func testLookDefaultsArePerWindowAndKeepAnImageWithoutStarterPadding() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let other = ScreenshotEditorViewModel(url: editor.sourceURL)
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let catalog = ScreenshotLookCatalog(url: folder.appendingPathComponent("Looks.json"))
        editor.selectedColor = .blue
        editor.lineWidth = 2
        let docs = try catalog.create(name: "Product docs", style: editor.lookStyle)
        editor.associateLook(docs)
        other.applyLook(docs)
        XCTAssertFalse(editor.hasUnsavedChanges)
        XCTAssertFalse(other.hasUnsavedChanges)
        XCTAssertFalse(other.canUndo)
        editor.selectedColor = .orange
        XCTAssertTrue(editor.isModified(docs))
        try catalog.update(docs, style: editor.lookStyle)
        let updated = try XCTUnwrap(editor.activeLook(in: catalog))
        XCTAssertFalse(editor.isModified(updated))
        XCTAssertTrue(other.isModified(updated))
        XCTAssertEqual(other.lookStyle.tools.badge, docs.style.tools.badge)
        XCTAssertNil(ScreenshotEditorViewModel(url: editor.sourceURL).activeLook(in: catalog))
        other.wallpaperImage = other.originalImage
        other.setBackgroundStyle(.wallpaper)
        XCTAssertEqual(other.canvasPadding, 48)
        var style = updated.style
        style.canvas.backdrop = .solid(ScreenshotLookColor(.white))
        style.canvas.corners = 8
        style.canvas.shadow = 7
        let demo = try catalog.create(name: "Client demo", style: style)
        other.applyLook(demo)
        XCTAssertTrue(other.wallpaperImage === other.originalImage)
        XCTAssertEqual(other.backgroundStyle, .wallpaper)
        XCTAssertEqual(other.canvasPadding, 0)
        XCTAssertEqual(other.canvasCornerRadius, 8)
        XCTAssertEqual(other.canvasShadowRadius, 7)
        XCTAssertFalse(other.isModified(demo))
        editor.applyLook(demo)
        let original = other.lookStyle
        try catalog.delete(demo)
        XCTAssertNil(editor.activeLook(in: catalog))
        XCTAssertNil(other.activeLook(in: catalog))
        XCTAssertEqual(other.lookStyle, original)
        other.undo()
        XCTAssertEqual(other.backgroundStyle, .wallpaper)
        XCTAssertEqual(other.canvasPadding, 48)
        XCTAssertEqual(other.lookStyle.tools.badge, docs.style.tools.badge)
        other.redo()
        XCTAssertEqual(other.lookStyle, original)
        XCTAssertNil(other.activeLook(in: catalog))
    }

    @MainActor
    func testDefaultStyleRemembersToolEditsWithoutChangingTheCanvasOrOtherStyles() throws {
        let suite = "ScreenshotDefaultToolTests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = ScreenshotDefaultToolPreferences(defaults: defaults)
        let (fixture, cleanup) = try makeEditor(width: 800, height: 400)
        defer { cleanup() }
        func open() -> ScreenshotEditorViewModel {
            ScreenshotEditorViewModel(url: fixture.sourceURL, toolPreferences: preferences)
        }

        let editor = open()
        let other = open()
        XCTAssertTrue(editor.usesDefaultTools)
        let originalEmoji = editor.selectedEmoji
        editor.associateLook(nil)
        editor.selectedTool = .emoji
        editor.chooseEmoji("🧪")
        XCTAssertEqual(open().selectedEmoji, originalEmoji)
        editor.applyDefaultTools()
        editor.selectedTool = .rectangle
        editor.lineWidth = 17
        editor.selectedTool = .arrow
        editor.lineWidth = 9
        editor.flushDefaultTools()
        XCTAssertFalse(editor.hasUnsavedChanges)
        XCTAssertFalse(editor.canUndo)
        other.selectedTool = .rectangle
        other.selectedColor = .blue
        other.selectedFillColor = .orange
        other.flushDefaultTools()

        let reopened = open()
        reopened.selectedTool = .rectangle
        XCTAssertEqual(reopened.lineWidth, 17)
        XCTAssertEqual(ScreenshotLookColor(reopened.selectedColor), ScreenshotLookColor(.blue))
        XCTAssertEqual(ScreenshotLookColor(reopened.selectedFillColor), ScreenshotLookColor(.orange))
        reopened.selectedTool = .arrow
        XCTAssertEqual(reopened.lineWidth, 9)

        var style = reopened.lookStyle
        style.canvas.padding = 24
        style.tools.strokes["arrow"]?.width = 3
        let named = ScreenshotLook(id: UUID(), name: "Product docs", style: style)
        reopened.applyLook(named)
        XCTAssertEqual(reopened.lineWidth, 3)
        reopened.lineWidth = 20
        reopened.flushDefaultTools()
        reopened.associateLook(nil)
        reopened.lineWidth = 22
        reopened.flushDefaultTools()

        reopened.applyDefaultTools()
        XCTAssertTrue(reopened.usesDefaultTools)
        XCTAssertEqual(reopened.lineWidth, 9)
        XCTAssertEqual(reopened.canvasPadding, 24)
        XCTAssertEqual(open().canvasPadding, 0)

        reopened.undo()
        XCTAssertTrue(reopened.usesDefaultTools)
        XCTAssertEqual(reopened.canvasPadding, 0)
        reopened.redo()
        XCTAssertFalse(reopened.usesDefaultTools)
        XCTAssertEqual(reopened.lineWidth, 3)
        let final = open()
        final.selectedTool = .arrow
        XCTAssertEqual(final.lineWidth, 9)
    }

    @MainActor
    func testDefaultStyleDoesNotRememberSelectedMarkEditsOrChangeUntouchedToolWidths() throws {
        let suite = "ScreenshotDefaultToolTests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = ScreenshotDefaultToolPreferences(defaults: defaults)
        let (small, cleanSmall) = try makeEditor(width: 800, height: 400)
        defer { cleanSmall() }
        let (large, cleanLarge) = try makeEditor(width: 2400, height: 400)
        defer { cleanLarge() }

        let editor = ScreenshotEditorViewModel(url: small.sourceURL, toolPreferences: preferences)
        editor.selectedTool = .rectangle
        editor.lineWidth = 12
        editor.flushDefaultTools()
        editor.annotations = [.init(tool: .rectangle, rect: CGRect(x: 0.2, y: 0.2, width: 0.5, height: 0.5),
                                    color: .red, lineWidth: 12, text: "", points: [])]
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedShapeLineWidth(31))
        editor.flushDefaultTools()

        let reopened = ScreenshotEditorViewModel(url: large.sourceURL, toolPreferences: preferences)
        reopened.selectedTool = .rectangle
        XCTAssertEqual(reopened.lineWidth, 12)
        reopened.selectedTool = .arrow
        XCTAssertEqual(reopened.lineWidth, AnnotationStrokeMath.defaultWidth(forImagePixelWidth: 2400))
        XCTAssertTrue(reopened.annotations.isEmpty)
    }

    @MainActor
    func testLookRestyleUsesWorkingPaintWithoutReflowOrChangingUnrelatedDefaults() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 400)
        defer { cleanup() }
        editor.selectedTool = .text
        editor.setCalloutShape(nil)
        let rect = CGRect(x: 0.2, y: 0.2, width: 0.4, height: 0.5)
        let label = ScreenshotAnnotation(tool: .text, rect: rect, color: .red, lineWidth: 4, text: "one\ntwo", points: [])
        var callout = ScreenshotAnnotation(tool: .callout, rect: rect, color: .red, lineWidth: 2, text: "one\ntwo",
                                           points: [CGPoint(x: 0.7, y: 0.9)], fontSize: 18, isBold: true,
                                           textBoxStyle: CalloutShape.thought.theme(key: .red).style,
                                           calloutShape: .thought, wrapsText: true, calloutPointerWidth: 36)
        callout.rotation = 0.25
        editor.annotations = [label, callout]
        editor.selectedAnnotationIndex = 1
        var style = editor.lookStyle
        for key in ScreenshotToolStyles.labelKeys {
            var label = style.tools.labels[key]
            label?.accent = ScreenshotLookColor(.blue)
            let shape = CalloutShape(rawValue: key)
            var box = shape?.theme(key: .blue).style ?? .plain
            if shape != nil {
                box.backgroundColor = .white
                box.borderColor = .purple
                label?.box = .init(box)
            }
            style.tools.labels[key] = label
        }
        let look = ScreenshotLook(id: UUID(), name: "Docs", style: style)
        editor.applyLook(look)
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertEqual(editor.selectedTool, .text)
        XCTAssertFalse(editor.hasUnsavedChanges)
        XCTAssertTrue(ScreenshotLookColor(editor.defaultTextAppearance.style.backgroundColor).isClear)
        XCTAssertEqual(editor.lookStyle.tools.labels, look.style.tools.labels)
        editor.selectedColor = .orange
        XCTAssertTrue(editor.isModified(look))
        editor.setCalloutShape(.thought)
        XCTAssertEqual(editor.restyleCount, 2)
        editor.restyleExistingMarkup()
        XCTAssertEqual(editor.restyleCount, 0)
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertEqual(editor.annotations[0].id, label.id)
        XCTAssertTrue(annotationColorsEqual(editor.annotations[0].color, .orange))
        XCTAssertEqual(editor.annotations[0].textBoxStyle.backgroundColor, .clear)
        let changed = editor.annotations[1]
        XCTAssertEqual(changed.id, callout.id)
        XCTAssertEqual(changed.text, callout.text)
        XCTAssertEqual(changed.rect, callout.rect)
        XCTAssertEqual(changed.points, callout.points)
        XCTAssertEqual(changed.rotation, callout.rotation)
        XCTAssertEqual(changed.fontSize, callout.fontSize)
        XCTAssertTrue(changed.isBold && changed.wrapsText)
        XCTAssertEqual(changed.calloutShape, callout.calloutShape)
        XCTAssertEqual(changed.calloutPointerWidth, callout.calloutPointerWidth)
        XCTAssertEqual(changed.textBoxStyle.borderWidth, callout.textBoxStyle.borderWidth)
        XCTAssertEqual(changed.textBoxStyle.padding, callout.textBoxStyle.padding)
        XCTAssertTrue(annotationColorsEqual(changed.textBoxStyle.borderColor, .purple))
        XCTAssertTrue(annotationColorsEqual(changed.color, TextBoxStyle.ink))
        editor.selectedColor = .green
        editor.undo()
        XCTAssertEqual(editor.selectedColor, .green)
        XCTAssertEqual(editor.annotations.map(\.color), [.red, .red])
        XCTAssertFalse(editor.canUndo)
        editor.redo()
        XCTAssertEqual(editor.selectedColor, .green)
        XCTAssertTrue(annotationColorsEqual(editor.annotations[0].color, .orange))
        editor.selectedAnnotationIndex = nil
        editor.setCalloutShape(.thought)
        let next = editor.defaultTextAppearance
        XCTAssertTrue(annotationColorsEqual(next.style.borderColor, .purple))
        XCTAssertTrue(annotationColorsEqual(next.textColor, TextBoxStyle.ink))
    }

    @MainActor
    func testLookRestyleHonorsOpenShapesAndExcludesNonPaintTools() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        var marks = editor.lookStyle.paint(for: .stroke("rectangle"))
        marks.ink = ScreenshotLookColor(.blue)
        marks.width = 8
        marks.fill = ScreenshotLookColor(.green.opacity(0.5))
        marks.outlineWidth = 3
        marks.outline = ScreenshotLookColor(.white)
        let tools: [EditTool] = [.rectangle, .circle, .shape, .arrow, .line, .pencil, .blur, .pointer, .emoji, .magnify, .spotlight]
        for tool in tools {
            let mark = ScreenshotAnnotation(tool: tool, rect: .zero, color: .red, lineWidth: 4, text: "",
                                            points: [.zero, CGPoint(x: 0.5, y: 0.7)], shapeKind: .checkmark, rotation: 0.5)
            if [.blur, .pointer, .emoji, .magnify, .spotlight].contains(tool) {
                XCTAssertNil(marks.restyled(mark, imageWidth: 400))
                continue
            }
            let result = try XCTUnwrap(marks.restyled(mark, imageWidth: 400))
            XCTAssertEqual(result.id, mark.id)
            XCTAssertEqual(result.points, mark.points)
            XCTAssertEqual(result.rotation, mark.rotation)
            XCTAssertEqual(result.lineWidth, 8)
            XCTAssertEqual(result.outlineWidth, tool == .arrow || tool == .line ? 3 : 0)
            XCTAssertEqual(ScreenshotLookColor(result.fillColor).isClear, tool != .rectangle && tool != .circle)
            XCTAssertNil(marks.restyled(result, imageWidth: 400))
        }
    }

    @MainActor
    func testBrowsingImageBackgroundsDoesNotEditUntilAnImageIsChosen() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }

        editor.setBackgroundStyle(.wallpaper)

        XCTAssertEqual(editor.backgroundStyleSelection, .wallpaper)
        XCTAssertEqual(editor.backgroundStyle, .transparent)
        XCTAssertEqual(editor.canvasPadding, 0)
        XCTAssertFalse(editor.hasUnsavedChanges)
        editor.setBackgroundStyle(.transparent)
        XCTAssertEqual(editor.backgroundStyleSelection, .transparent)
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.setBackgroundStyle(.wallpaper)
        editor.wallpaperImage = editor.originalImage
        editor.setBackgroundStyle(.wallpaper)
        XCTAssertEqual(editor.backgroundStyle, .wallpaper)
        XCTAssertFalse(editor.isBrowsingBackgroundImages)
        XCTAssertEqual(editor.canvasPadding, 48)
        XCTAssertTrue(editor.hasUnsavedChanges)
        editor.setBackgroundStyle(.solid)
        editor.setBackgroundStyle(.wallpaper)
        XCTAssertEqual(editor.selectedBackgroundPresetID, "wallpaper")
        XCTAssertNotNil(editor.wallpaperImage)
    }

    @MainActor
    func testChoosingBackgroundsAddsPaddingOnlyWhenItIsZero() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        for style in [ExportBackgroundStyle.solid, .gradient] {
            editor.setBackgroundStyle(.transparent)
            editor.canvasPadding = 0
            editor.setBackgroundStyle(style)
            XCTAssertEqual(editor.canvasPadding, 48)
            editor.canvasPadding = 24
            editor.setBackgroundStyle(style)
            XCTAssertEqual(editor.canvasPadding, 24)
        }
        editor.canvasPadding = 0
        editor.applyCustomSolidBackground()
        XCTAssertEqual(editor.canvasPadding, 48)
        editor.canvasPadding = 0
        editor.applyCustomGradientBackground()
        XCTAssertEqual(editor.canvasPadding, 48)
        editor.canvasPadding = 24
        editor.applyCustomSolidBackground()
        XCTAssertEqual(editor.canvasPadding, 24)
    }

    @MainActor
    func testCalloutPickerConvertsSelectedTextInPlaceAndUndoesAsOneEdit() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .text
        editor.setCalloutShape(nil)
        editor.textIsBold = true
        editor.beginTextAtCenter()
        editor.textEditValue = "Look here"
        editor.commitTextAnnotation()
        XCTAssertTrue(editor.updateSelectedAnnotationRotationDegrees(10))
        let original = try XCTUnwrap(editor.selectedTextAnnotation)
        let next = ScreenshotAnnotation(tool: .number, rect: CGRect(x: 0.1, y: 0.1, width: 0.1, height: 0.2),
                                        color: .blue, lineWidth: 0, text: "1", points: [])
        editor.annotations.append(next)
        XCTAssertTrue(editor.updateTextColor(.yellow))

        editor.setCalloutShape(.oval)
        let oval = try XCTUnwrap(editor.selectedCallout)
        XCTAssertEqual(oval.id, original.id)
        XCTAssertEqual(oval.text, original.text)
        XCTAssertEqual(oval.fontSize, original.fontSize)
        XCTAssertEqual(oval.rotation, original.rotation)
        XCTAssertTrue(oval.isBold)
        XCTAssertEqual(oval.color, .yellow)
        XCTAssertEqual(oval.textBoxStyle.backgroundColor, CalloutShape.oval.theme(key: editor.selectedColor).style.backgroundColor)
        XCTAssertEqual(oval.points.count, 1)
        XCTAssertEqual(oval.rect.midX, original.rect.midX, accuracy: 0.001)
        XCTAssertNil(editor.defaultCalloutShape)

        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        editor.updateTextBoxBackgroundColor(.purple)
        editor.setCalloutShape(.thought)
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.backgroundColor, .purple)
        XCTAssertEqual(editor.selectedCallout?.color, .yellow)
        editor.setCalloutShape(nil)
        XCTAssertEqual(editor.selectedTextAnnotation?.id, original.id)
        XCTAssertEqual(editor.selectedTextAnnotation?.tool, .text)
        XCTAssertEqual(editor.selectedTextAnnotation?.text, original.text)
        XCTAssertTrue(editor.selectedTextAnnotation?.points.isEmpty == true)
        editor.undo()
        XCTAssertEqual(editor.inspectorCalloutShape, .thought)
        XCTAssertEqual(editor.selectedTextAnnotation?.id, original.id)
        editor.redo()
        XCTAssertNil(editor.inspectorCalloutShape)
        XCTAssertEqual(editor.annotations.map(\.id), [original.id, next.id])
    }

    @MainActor
    func testTextPlacementUsesShapeThemeUntilCustomized() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .text
        editor.setCalloutShape(nil)
        editor.beginTextAtCenter()
        editor.textEditValue = "An idea\nA second line"
        editor.setCalloutShape(.thought)
        XCTAssertEqual(editor.textEditValue, "An idea\nA second line")
        editor.commitTextAnnotation()
        let thought = try XCTUnwrap(editor.selectedCallout)
        XCTAssertEqual(thought.calloutShape, .thought)
        XCTAssertEqual(thought.textBoxStyle.backgroundColor, .white)
        XCTAssertGreaterThan(thought.textBoxStyle.borderWidth, 0)
        editor.setCalloutShape(.rectangle)
        let rect = try XCTUnwrap(editor.selectedCallout)
        XCTAssertEqual(rect.textBoxStyle.backgroundColor, CalloutShape.rectangle.theme(key: editor.selectedColor).style.backgroundColor)
        XCTAssertEqual(rect.points, thought.points)
        editor.setCalloutShape(nil)
        let plain = try XCTUnwrap(editor.selectedTextAnnotation)
        XCTAssertEqual(plain.textBoxStyle.backgroundColor, .clear)
        XCTAssertEqual(plain.text, thought.text)
        let size = CGSize(width: 400, height: 200)
        let layout = try XCTUnwrap(CalloutTextLayout.raster(plain, imageSize: size))
        XCTAssertLessThanOrEqual(layout.rect.height, plain.rect.height * size.height + 0.01)
        XCTAssertEqual(editor.defaultCalloutShape, .thought)
    }

    @MainActor
    func testThoughtBubbleReflowMovesBodyClearOfExistingPointerTarget() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = try AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 120, "y": 95, "width": 120, "height": 20],
            "points": [["x": 180, "y": 149]], "text": "first\nsecond", "fontSize": 14
        ]] as [Any], imagePixelSize: CGSize(width: 400, height: 200))
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        let target = try XCTUnwrap(editor.selectedCallout?.points.first)
        editor.setCalloutShape(.thought)
        let bubble = try XCTUnwrap(editor.selectedCallout)
        XCTAssertEqual(bubble.calloutShape, .thought)
        XCTAssertEqual(bubble.points, [target])
        XCTAssertLessThan(bubble.rect.maxY, target.y)
        XCTAssertNil(editor.calloutError)
    }

    @MainActor
    func testNewCalloutHugsItsTextAndWrapsOnlyAtTheCapOrAChosenWidth() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 600)
        defer { cleanup() }
        let size = CGSize(width: 800, height: 600)
        editor.selectedTool = .text
        editor.setCalloutShape(.thought)
        editor.textFontSize = 20
        editor.beginTextAtCenter()
        editor.textEditValue = "Hello World"
        editor.commitTextAnnotation()
        let bubble = try XCTUnwrap(editor.selectedCallout)
        XCTAssertTrue(bubble.calloutAutoWidth)
        var oneWord = bubble
        oneWord.text = "Hello"
        XCTAssertEqual(try XCTUnwrap(CalloutTextLayout.raster(bubble, imageSize: size)).rect.height,
                       try XCTUnwrap(CalloutTextLayout.raster(oneWord, imageSize: size)).rect.height, accuracy: 0.5)
        XCTAssertLessThan(bubble.rect.width * size.width, 480)

        editor.updateSelectedText("Hello World, this sentence is long enough that it has to wrap somewhere")
        let long = try XCTUnwrap(editor.selectedCallout)
        // It wraps at the 60% cap, then the bubble closes in on its longest wrapped line.
        XCTAssertLessThanOrEqual(long.rect.width * size.width, 480.5)
        XCTAssertGreaterThan(long.rect.width, bubble.rect.width)
        let column = try XCTUnwrap(CalloutTextLayout.raster(long, imageSize: size)).rect.width
        let lines = (long.text as NSString).boundingRect(
            with: CGSize(width: column, height: .greatestFiniteMagnitude),
            options: [.usesLineFragmentOrigin, .usesFontLeading],
            attributes: CalloutTextLayout.attributes(for: long, imageWidth: size.width))
        XCTAssertLessThanOrEqual(column - lines.width, 3)
        XCTAssertEqual(long.rect.midX, bubble.rect.midX, accuracy: 0.001)
        XCTAssertGreaterThan(long.rect.height, bubble.rect.height)

        editor.adjustCallout(width: -100)
        let narrowed = try XCTUnwrap(editor.selectedCallout)
        XCTAssertFalse(narrowed.calloutAutoWidth)
        editor.updateSelectedText("Hello World")
        XCTAssertEqual(try XCTUnwrap(editor.selectedCallout).rect.width, narrowed.rect.width, accuracy: 0.0001)
        editor.undo()
        editor.undo()
        XCTAssertTrue(try XCTUnwrap(editor.selectedCallout).calloutAutoWidth)
        XCTAssertEqual(try XCTUnwrap(editor.selectedCallout).rect.width, long.rect.width, accuracy: 0.0001)
    }

    @MainActor
    func testStyleChipsFollowTheAnnotationColorAndRadiusReachesAPill() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedColor = .yellow
        let solid = editor.resolvedTextPreset(.solid)
        XCTAssertEqual(solid.style.backgroundColor, .yellow)
        XCTAssertEqual(solid.textColor, TextBoxStyle.ink)
        XCTAssertEqual(TextBoxStyle.contrastText(on: .blue, fontPixels: 28), .white)
        let outline = editor.resolvedTextPreset(.outline)
        XCTAssertEqual(outline.style.backgroundColor, .white)
        XCTAssertEqual(outline.style.borderColor, .yellow)
        XCTAssertEqual(outline.style.borderWidth, 3)
        XCTAssertEqual(outline.textColor, TextBoxStyle.ink)
        XCTAssertEqual(CalloutShape.allCases.map { $0.theme(key: .yellow).style.preset }, [.solid, .solid, .outline])

        editor.chooseRectangleCallout()
        editor.textFontSize = 40
        editor.placeCallout(at: CGPoint(x: 0.3, y: 0.3))
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.backgroundColor, .yellow)
        // Room and rounding follow the text size until the look is adjusted by hand.
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.padding, 16)
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.cornerRadius, 12)
        XCTAssertTrue(editor.updateSelectedTextFontSize(20))
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.padding, 8)
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.cornerRadius, 6)
        editor.updateTextBoxCornerRadius(100)
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.cornerRadius, 100)
        XCTAssertTrue(editor.updateSelectedTextFontSize(30))
        XCTAssertEqual(editor.selectedCallout?.textBoxStyle.cornerRadius, 100)
        XCTAssertNil(editor.calloutError)
    }

    @MainActor
    func testSolidStarterTextKeepsContrastForItsSize() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 400)
        defer { cleanup() }
        // White is 3.03:1 on this gray and ink 5.31:1: enough for large text, not for small.
        let gray = Color(nsColor: NSColor(srgbRed: 148 / 255, green: 148 / 255, blue: 148 / 255, alpha: 1))
        XCTAssertEqual(TextBoxStyle.contrastText(on: gray, fontPixels: 24), .white)
        XCTAssertEqual(TextBoxStyle.contrastText(on: gray, fontPixels: 23), TextBoxStyle.ink)
        editor.selectedColor = gray
        editor.chooseRectangleCallout()
        editor.textFontSize = 40
        XCTAssertTrue(editor.placeCallout(at: CGPoint(x: 0.4, y: 0.4)))
        XCTAssertEqual(editor.selectedCallout?.color, .white)
        XCTAssertTrue(editor.updateSelectedTextFontSize(20))
        XCTAssertEqual(editor.selectedCallout?.color, TextBoxStyle.ink)
        // A text color chosen by hand is kept.
        XCTAssertTrue(editor.updateTextColor(.white))
        XCTAssertTrue(editor.updateSelectedTextFontSize(18))
        XCTAssertEqual(editor.selectedCallout?.color, .white)
    }

    func testPreviewLayersKeepTextVariantsInDocumentOrder() {
        func label(_ text: String) -> ScreenshotAnnotation {
            ScreenshotAnnotation(tool: .text, rect: CGRect(x: 0.3, y: 0.4, width: 0.2, height: 0.1),
                                 color: .black, lineWidth: 0, text: text, points: [])
        }
        let box = ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.2, y: 0.3, width: 0.4, height: 0.3),
                                       color: .blue, lineWidth: 2, text: "", points: [])
        let older = label("Older")
        var callout = label("Newer")
        callout.tool = .callout
        callout.points = [CGPoint(x: 0.5, y: 0.8)]
        var wrapped = label("Wrapped")
        wrapped.wrapsText = true

        // A callout made from the later of two labels stays above the older label, as in the export.
        let layers = [box, older, callout, wrapped].previewLayers
        XCTAssertEqual(layers.map(\.id), [0, 1, 2])
        XCTAssertEqual(layers[0].drawn.map(\.id), [box.id])
        XCTAssertEqual(layers[1].label?.id, older.id)
        XCTAssertTrue(layers[1].drawn.isEmpty)
        XCTAssertEqual(layers[2].drawn.map(\.id), [callout.id, wrapped.id])
        XCTAssertNil(layers[2].label)
        XCTAssertEqual([callout, older].previewLayers.map { $0.label?.id ?? $0.drawn.first?.id }, [callout.id, older.id])
        XCTAssertTrue([ScreenshotAnnotation]().previewLayers.isEmpty)
    }

    @MainActor
    func testCalloutTextRasterIsReusedUntilTheTextOrItsColumnChanges() throws {
        let size = CGSize(width: 400, height: 200)
        var callout = try XCTUnwrap(AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 40, "y": 20, "width": 160, "height": 60],
            "points": [["x": 100, "y": 150]], "text": "Hello there", "fontSize": 15
        ]] as [Any], imagePixelSize: size).first)
        let cache = CalloutRasterCache()
        let first = try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size, cache: cache))

        // Moving the callout, or an image size re-derived from a zoomed canvas, reuses the raster.
        callout.rect = callout.rect.offsetBy(dx: 0.05, dy: 0.02)
        callout.points = [CGPoint(x: 0.3, y: 0.8)]
        let moved = try XCTUnwrap(CalloutTextLayout.raster(
            callout, imageSize: CGSize(width: 400.0000001, height: 200), cache: cache))
        XCTAssertTrue(moved.image === first.image)
        XCTAssertEqual(moved.rect.size, first.rect.size)
        XCTAssertEqual(moved.rect.minX - first.rect.minX, 20, accuracy: 0.01)

        callout.text = "Hello again"
        let edited = try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size, cache: cache))
        XCTAssertFalse(edited.image === first.image)
        XCTAssertTrue(try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size, cache: cache)).image === edited.image)
        callout.rect.size.width += 0.05
        XCTAssertFalse(try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size, cache: cache)).image === edited.image)

        // Without a cache every call draws; a deleted annotation's raster is dropped.
        let uncached = try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size))
        XCTAssertFalse(try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size)).image === uncached.image)
        let kept = try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size, cache: cache))
        cache.prune(keeping: [])
        XCTAssertFalse(try XCTUnwrap(CalloutTextLayout.raster(callout, imageSize: size, cache: cache)).image === kept.image)
    }

    @MainActor
    func testFailedShapeConversionLeavesTextSelectionAndHistoryUntouched() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .move
        let original = ScreenshotAnnotation(tool: .text, rect: CGRect(x: 0.3, y: 0.2, width: 0.4, height: 0.3),
                                            color: .orange, lineWidth: 0, text: String(repeating: "line\n", count: 100),
                                            points: [], fontSize: 56)
        editor.annotations = [original]
        editor.selectedAnnotationIndex = 0
        editor.setCalloutShape(.thought)
        let selected = try XCTUnwrap(editor.selectedTextAnnotation)
        XCTAssertEqual(selected.id, original.id)
        XCTAssertEqual(selected.tool, .text)
        XCTAssertEqual(selected.rect, original.rect)
        XCTAssertFalse(editor.canUndo)
        XCTAssertNotNil(editor.calloutError)
    }

    @MainActor
    func testOvalAndThoughtHitTestingMatchesExportedTailAndGaps() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        for shape in ["rectangle", "oval", "thought"] {
            editor.annotations = try AutomationAnnotations.parse([[
                "type": "callout", "calloutShape": shape, "text": "Hi", "fontSize": 12,
                "bounds": ["x": 90, "y": 30, "width": 160, "height": 80], "points": [["x": 330, "y": 70]],
                "fillColor": "#000000", "lineWidth": 0
            ]] as [Any], imagePixelSize: size)
            let image = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
            for (x, y, isInk) in [(98, 36, shape == "rectangle"), (267, 70, true),
                                  (282, 70, shape != "thought"), (294, 70, true), (323, 70, true)] {
                let point = CGPoint(x: CGFloat(x) / size.width, y: CGFloat(y) / size.height)
                XCTAssertEqual(editor.annotationIndex(at: point) != nil, isInk, "\(shape) (\(x), \(y))")
                let pixel = try XCTUnwrap(image.colorAt(x: x, y: y)?.usingColorSpace(.deviceRGB))
                XCTAssertEqual(pixel.redComponent < 0.5, isInk, "\(shape) (\(x), \(y))")
            }
        }
    }

    @MainActor
    func testRotatedCalloutTipHitTestingReflowAndUndo() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = try AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 140, "y": 60, "width": 80, "height": 40],
            "points": [["x": 260, "y": 100]], "text": "Hi", "fontSize": 15
        ]] as [Any], imagePixelSize: CGSize(width: 400, height: 200))
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        let original = editor.annotations[0]
        XCTAssertTrue(editor.showsRotationControl)
        XCTAssertTrue(editor.updateSelectedAnnotationRotationDegrees(90))
        let rotated = editor.annotations[0]
        XCTAssertEqual(rotated.points[0].x * 400, 160, accuracy: 0.001)
        XCTAssertEqual(rotated.points[0].y * 200, 160, accuracy: 0.001)
        XCTAssertEqual(editor.annotationIndex(at: CGPoint(x: 190.0 / 400, y: 110.0 / 200)), 0)
        XCTAssertNil(editor.annotationIndex(at: CGPoint(x: 215.0 / 400, y: 65.0 / 200)))

        editor.undo()
        XCTAssertEqual(editor.annotations[0].rotation, 0, accuracy: 0.001)
        XCTAssertEqual(editor.annotations[0].points, original.points)
        editor.redo()
        editor.selectedAnnotationIndex = 0
        let tip = editor.annotations[0].points[0]
        editor.adjustCallout(width: 20)
        XCTAssertEqual(editor.annotations[0].points[0], tip)
        editor.updateSelectedText("Hi\nthere")
        XCTAssertEqual(editor.annotations[0].points[0], tip)
        let body = editor.annotations[0].rect
        let target = CGPoint(x: tip.x - 0.025, y: tip.y)
        editor.handleDragEnd(start: tip, end: target, displaySize: CGSize(width: 400, height: 200))
        XCTAssertEqual(editor.annotations[0].rect, body)
        XCTAssertEqual(editor.annotations[0].points[0].x, target.x, accuracy: 0.001)
    }

    @MainActor
    func testCalloutRotationGripAndOverflowAreUndoable() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = false
        editor.annotations = try AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 140, "y": 60, "width": 80, "height": 40],
            "points": [["x": 280, "y": 100]], "text": "Hi", "fontSize": 15
        ]] as [Any], imagePixelSize: CGSize(width: 400, height: 200))
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        let original = editor.annotations[0]
        let size = CGSize(width: 400, height: 200)
        let grip = RotatableAnnotationGeometry.rotationHandle(for: original.rect, rotation: 0, in: size)
        let center = RotatableAnnotationGeometry.center(of: original.rect, in: size)
        editor.handleDragEnd(start: CGPoint(x: grip.x / size.width, y: grip.y / size.height),
                             end: CGPoint(x: (center.x + 60) / size.width, y: center.y / size.height),
                             displaySize: size)
        XCTAssertEqual(editor.annotations[0].rotation, .pi / 2, accuracy: 0.001)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].rotation, 0, accuracy: 0.001)
        editor.selectedAnnotationIndex = 0
        editor.adjustCallout(bodyX: -130)
        let before = editor.annotations[0]
        XCTAssertFalse(editor.updateSelectedAnnotationRotationDegrees(-90))
        XCTAssertEqual(editor.annotations[0].rotation, before.rotation, accuracy: 0.001)
        XCTAssertNotNil(editor.calloutError)
    }

    @MainActor
    func testRotatedCalloutResizeAndBodyDragKeepPointerBehavior() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        editor.annotations = try AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 140, "y": 60, "width": 80, "height": 40],
            "points": [["x": 260, "y": 100]], "text": "Hi", "fontSize": 15
        ]] as [Any], imagePixelSize: size)
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedAnnotationRotationDegrees(90))
        let original = editor.annotations[0]
        let corners = RotatableAnnotationGeometry.corners(of: original.rect, rotation: original.rotation, in: size)
        let start = corners[1]
        editor.handleDragEnd(start: CGPoint(x: start.x / size.width, y: start.y / size.height),
                             end: CGPoint(x: start.x / size.width, y: (start.y + 10) / size.height),
                             displaySize: size)
        let resized = editor.annotations[0]
        XCTAssertEqual(resized.rect.width * size.width, original.rect.width * size.width + 10, accuracy: 0.01)
        XCTAssertEqual(resized.fontSize, original.fontSize, accuracy: 0.001)
        XCTAssertEqual(resized.points, original.points)
        let opposite = RotatableAnnotationGeometry.corners(of: resized.rect, rotation: resized.rotation, in: size)[0]
        XCTAssertEqual(opposite.x, corners[0].x, accuracy: 0.01)
        XCTAssertEqual(opposite.y, corners[0].y, accuracy: 0.01)

        let center = RotatableAnnotationGeometry.center(of: resized.rect, in: size)
        editor.handleDragEnd(start: CGPoint(x: center.x / size.width, y: center.y / size.height),
                             end: CGPoint(x: (center.x + 10) / size.width, y: center.y / size.height),
                             displaySize: size)
        XCTAssertEqual((editor.annotations[0].rect.minX - resized.rect.minX) * size.width, 10, accuracy: 0.01)
        XCTAssertEqual((editor.annotations[0].points[0].x - resized.points[0].x) * size.width, 10, accuracy: 0.01)
    }

    func testCalloutShortcutDoesNotStealControlOrTextInput() {
        func matches(_ text: String? = "c", _ modifiers: NSEvent.ModifierFlags = [],
                     repeatKey: Bool = false, textInput: Bool = false, control: Bool = false, modal: Bool = false) -> Bool {
            ScreenshotEditorKeyboardShortcut.selectsCallout(characters: text, modifiers: modifiers,
                isRepeat: repeatKey, isTextInput: textInput, isControl: control, hasModal: modal)
        }
        XCTAssertTrue(matches())
        XCTAssertFalse(matches("c", .command))
        XCTAssertFalse(matches("c", .shift))
        XCTAssertFalse(matches(textInput: true))
        XCTAssertFalse(matches(control: true))
        XCTAssertFalse(matches(modal: true))
        XCTAssertFalse(matches(repeatKey: true))
        XCTAssertFalse(matches("x"))
    }

    @MainActor
    func testCalloutExportUsesPreviewTextRasterForWrappedLines() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        editor.annotations = try AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 40, "y": 20, "width": 200, "height": 100],
            "points": [["x": 100, "y": 160]], "text": "First line\nSecond line",
            "fontSize": 18, "fillColor": "#FFFFFF", "textColor": "#000000"
        ]] as [Any], imagePixelSize: size)
        let raster = try XCTUnwrap(CalloutTextLayout.raster(editor.annotations[0], imageSize: size))
        let preview = NSBitmapImageRep(cgImage: raster.image)
        let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        var compared = 0
        for y in 1..<(preview.pixelsHigh - 1) {
            for x in 1..<(preview.pixelsWide - 1) {
                let center = try XCTUnwrap(preview.colorAt(x: x, y: y)?.usingColorSpace(.deviceRGB))
                let next = try XCTUnwrap(preview.colorAt(x: x + 1, y: y + 1)?.usingColorSpace(.deviceRGB))
                guard center.alphaComponent > 0.95, center.redComponent < 0.1,
                      next.alphaComponent > 0.95, next.redComponent < 0.1 else { continue }
                let exported = try XCTUnwrap(output.colorAt(x: Int(raster.rect.minX.rounded()) + x,
                                                           y: Int(raster.rect.minY.rounded()) + y)?.usingColorSpace(.deviceRGB))
                XCTAssertLessThan(exported.redComponent, 0.6)
                compared += 1
                if compared >= 20 { break }
            }
            if compared >= 20 { break }
        }
        XCTAssertGreaterThanOrEqual(compared, 20)
    }

    @MainActor
    func testRotatedCalloutExportAndCropKeepBodyAndPointer() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = try AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 140, "y": 60, "width": 80, "height": 40],
            "points": [["x": 260, "y": 100]], "text": "Hi", "fontSize": 15,
            "fillColor": "#000000", "textColor": "#FFFFFF"
        ]] as [Any], imagePixelSize: CGSize(width: 400, height: 200))
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedAnnotationRotationDegrees(90))
        let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        let body = try XCTUnwrap(output.colorAt(x: 190, y: 100)?.usingColorSpace(.deviceRGB))
        let pointer = try XCTUnwrap(output.colorAt(x: 170, y: 135)?.usingColorSpace(.deviceRGB))
        XCTAssertLessThan(body.redComponent, 0.3)
        XCTAssertLessThan(pointer.redComponent, 0.3)
        let crop = try XCTUnwrap(editor.renderFinalImage(
            croppingTo: CGRect(x: 150, y: 80, width: 80, height: 100),
            includesExportDecorations: false
        ))
        let croppedPointer = try XCTUnwrap(crop.colorAt(x: 20, y: 55)?.usingColorSpace(.deviceRGB))
        XCTAssertLessThan(croppedPointer.redComponent, 0.3)
    }

    @MainActor
    func testCalloutEditingMoveTipResizeAndHistory() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.chooseRectangleCallout()
        editor.placeCallout(at: CGPoint(x: 0.1, y: 0.1))
        let original = try XCTUnwrap(editor.selectedCallout)
        editor.updateSelectedText("One line\nAnother line")
        let edited = try XCTUnwrap(editor.selectedCallout)
        XCTAssertEqual(edited.text, "One line\nAnother line")
        XCTAssertGreaterThanOrEqual(edited.rect.height, original.rect.height)
        editor.adjustCallout(bodyX: 10, bodyY: 5)
        let moved = try XCTUnwrap(editor.selectedCallout)
        XCTAssertEqual(moved.rect.minX - edited.rect.minX, 10.0 / 400, accuracy: 0.0001)
        XCTAssertEqual(moved.points[0].x - edited.points[0].x, 10.0 / 400, accuracy: 0.0001)
        editor.adjustCallout(tipX: 5)
        let aimed = try XCTUnwrap(editor.selectedCallout)
        XCTAssertEqual(aimed.rect, moved.rect)
        XCTAssertEqual(aimed.points[0].x - moved.points[0].x, 5.0 / 400, accuracy: 0.0001)
        editor.adjustCallout(width: 20)
        XCTAssertEqual(try XCTUnwrap(editor.selectedCallout).points, aimed.points)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].rect, aimed.rect)
        editor.redo()
        XCTAssertGreaterThan(editor.annotations[0].rect.width, aimed.rect.width)
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.deleteSelectedAnnotation())
        editor.undo()
        XCTAssertEqual(editor.annotations[0].text, "One line\nAnother line")
    }

    @MainActor
    func testCalloutRejectsUnfitTextWithoutChangingAnnotation() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = false
        editor.chooseRectangleCallout()
        editor.placeCallout(at: CGPoint(x: 0.1, y: 0.1))
        let before = try XCTUnwrap(editor.selectedCallout)
        editor.updateSelectedText(String(repeating: "A long line of words\n", count: 100))
        XCTAssertEqual(editor.selectedCallout?.text, before.text)
        XCTAssertNotNil(editor.calloutError)
    }

    @MainActor
    func testCalloutCreationNearBottomReflowsAndPointsUp() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        editor.chooseRectangleCallout()
        editor.updateTextBoxPadding(48)
        editor.placeCallout(at: CGPoint(x: 0.1, y: 0.99))

        let callout = try XCTUnwrap(editor.selectedCallout)
        let body = RotatableAnnotationGeometry.scaledRect(callout.rect, in: size)
        let tip = CGPoint(x: callout.points[0].x * size.width, y: callout.points[0].y * size.height)
        let attachment = try XCTUnwrap(CalloutGeometry.attachment(
            body: body, tip: tip, cornerRadius: callout.textBoxStyle.cornerRadius * size.width / 800,
            pointerWidth: callout.calloutPointerWidth * size.width / 800
        ))
        XCTAssertEqual(body.minX, 40, accuracy: 0.001)
        XCTAssertGreaterThan(body.height, 40)
        XCTAssertEqual(attachment.edge, .top)
        XCTAssertLessThan(tip.y, body.minY)
        XCTAssertGreaterThanOrEqual(tip.y, 0)
        XCTAssertLessThanOrEqual(body.maxY, size.height)
        XCTAssertNil(editor.calloutError)
    }

    @MainActor
    func testOutlinedCalloutCreationFitsAtImageCorners() throws {
        let size = CGSize(width: 400, height: 200)
        for click in [CGPoint(x: 0, y: 0), CGPoint(x: 1, y: 0),
                      CGPoint(x: 0, y: 1), CGPoint(x: 1, y: 1)] {
            let (editor, cleanup) = try makeEditor()
            defer { cleanup() }
            editor.chooseRectangleCallout()
            editor.updateTextBoxBorderWidth(12)
            editor.placeCallout(at: click)

            let callout = try XCTUnwrap(editor.selectedCallout)
            let body = RotatableAnnotationGeometry.scaledRect(callout.rect, in: size)
            let tip = CGPoint(x: callout.points[0].x * size.width, y: callout.points[0].y * size.height)
            let scale = size.width / 800
            XCTAssertNotNil(CalloutGeometry.attachment(body: body, tip: tip,
                                                       cornerRadius: callout.textBoxStyle.cornerRadius * scale,
                                                       pointerWidth: callout.calloutPointerWidth * scale))
            let path = CalloutGeometry.path(body: body, tip: tip,
                                            cornerRadius: callout.textBoxStyle.cornerRadius * scale,
                                            pointerWidth: callout.calloutPointerWidth * scale)
            let footprint = path.boundingBoxOfPath.insetBy(dx: -callout.textBoxStyle.borderWidth * scale / 2,
                                                            dy: -callout.textBoxStyle.borderWidth * scale / 2)
            XCTAssertGreaterThanOrEqual(footprint.minX, -0.001)
            XCTAssertGreaterThanOrEqual(footprint.minY, -0.001)
            XCTAssertLessThanOrEqual(footprint.maxX, size.width + 0.001)
            XCTAssertLessThanOrEqual(footprint.maxY, size.height + 0.001)
            XCTAssertNil(editor.calloutError)
        }
    }

    @MainActor
    func testCalloutCreationShrinksDefaultBodyWhenImageHasNoPointerRoom() throws {
        let (editor, cleanup) = try makeEditor(width: 120, height: 40)
        defer { cleanup() }
        let size = CGSize(width: 120, height: 40)
        editor.chooseRectangleCallout()
        editor.placeCallout(at: CGPoint(x: 0.5, y: 0.9))

        let callout = try XCTUnwrap(editor.selectedCallout)
        let body = RotatableAnnotationGeometry.scaledRect(callout.rect, in: size)
        let tip = CGPoint(x: callout.points[0].x * size.width, y: callout.points[0].y * size.height)
        XCTAssertLessThan(body.height, size.height)
        XCTAssertNotNil(CalloutGeometry.attachment(body: body, tip: tip,
                                                   cornerRadius: callout.textBoxStyle.cornerRadius * size.width / 800,
                                                   pointerWidth: callout.calloutPointerWidth * size.width / 800))
        XCTAssertNil(editor.calloutError)
    }

    @MainActor
    func testCalloutCreationUsesSidePointerWhenImageIsShort() throws {
        let (editor, cleanup) = try makeEditor(width: 400, height: 40)
        defer { cleanup() }
        let size = CGSize(width: 400, height: 40)
        editor.chooseRectangleCallout()
        editor.placeCallout(at: CGPoint(x: 0.1, y: 1))

        let callout = try XCTUnwrap(editor.selectedCallout)
        let body = RotatableAnnotationGeometry.scaledRect(callout.rect, in: size)
        let tip = CGPoint(x: callout.points[0].x * size.width, y: callout.points[0].y * size.height)
        let attachment = try XCTUnwrap(CalloutGeometry.attachment(
            body: body, tip: tip, cornerRadius: callout.textBoxStyle.cornerRadius * size.width / 800,
            pointerWidth: callout.calloutPointerWidth * size.width / 800
        ))
        XCTAssertEqual(attachment.edge, .right)
        XCTAssertEqual(body.minX, 40, accuracy: 0.001)
        XCTAssertGreaterThan(tip.x, body.maxX)
        XCTAssertLessThanOrEqual(tip.x, size.width)
        XCTAssertNil(editor.calloutError)
    }

    @MainActor
    func testCalloutCreationReportsInvisiblePointerWithoutCommitting() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.chooseRectangleCallout()
        editor.calloutPointerWidth = 0
        editor.placeCallout(at: CGPoint(x: 0.5, y: 0.5))
        XCTAssertTrue(editor.annotations.isEmpty)
        XCTAssertNil(editor.selectedCallout)
        XCTAssertNotNil(editor.calloutError)

        editor.calloutPointerWidth = 24
        editor.textFontSize = 1000
        editor.placeCallout(at: CGPoint(x: 0.5, y: 0.5))
        XCTAssertTrue(editor.annotations.isEmpty)
        XCTAssertNotNil(editor.calloutError)
    }

    @MainActor
    func testCalloutTipDragMovesOnlyTip() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.chooseRectangleCallout()
        editor.placeCallout(at: CGPoint(x: 0.1, y: 0.1))
        let original = try XCTUnwrap(editor.selectedCallout)
        let tip = try XCTUnwrap(original.points.first)
        let target = CGPoint(x: tip.x + 0.1, y: tip.y + 0.1)
        editor.handleDragEnd(start: tip, end: target, displaySize: CGSize(width: 400, height: 200))
        XCTAssertEqual(editor.annotations[0].rect, original.rect)
        XCTAssertEqual(editor.annotations[0].points[0].x, target.x, accuracy: 0.0001)
        XCTAssertEqual(editor.annotations[0].points[0].y, target.y, accuracy: 0.0001)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].points, original.points)
    }

    @MainActor
    func testCalloutTranslucentFillHasNoJoinSeamAndSurvivesCrop() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = try AutomationAnnotations.parse([[
            "type": "callout",
            "bounds": ["x": 50, "y": 20, "width": 120, "height": 60],
            "points": [["x": 110, "y": 140]],
            "text": "Hi", "fontSize": 15, "fillColor": "#80000000", "pointerWidth": 30
        ]] as [Any], imagePixelSize: CGSize(width: 400, height: 200))
        let image = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        let body = try XCTUnwrap(image.colorAt(x: 110, y: 76)?.usingColorSpace(.deviceRGB))
        let pointer = try XCTUnwrap(image.colorAt(x: 110, y: 84)?.usingColorSpace(.deviceRGB))
        XCTAssertEqual(body.redComponent, pointer.redComponent, accuracy: 0.05)
        XCTAssertLessThan(pointer.redComponent, 0.75)
        let cropped = try XCTUnwrap(editor.renderFinalImage(
            croppingTo: CGRect(x: 50, y: 50, width: 150, height: 100),
            includesExportDecorations: false
        ))
        let croppedPointer = try XCTUnwrap(cropped.colorAt(x: 60, y: 34)?.usingColorSpace(.deviceRGB))
        XCTAssertLessThan(croppedPointer.redComponent, 0.75)
    }

    @MainActor
    func testSwitchingToolsClearsTheSelection() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .rectangle
        editor.handleDragEnd(start: CGPoint(x: 0.1, y: 0.1), end: CGPoint(x: 0.4, y: 0.4))
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        XCTAssertNotNil(editor.selectedStrokeColor())

        editor.selectedTool = .pencil

        XCTAssertNil(editor.selectedAnnotationIndex)
        XCTAssertNil(editor.selectedStrokeColor())
        XCTAssertFalse(editor.updateSelectedStrokeColor(.blue))
        XCTAssertEqual(editor.annotations[0].color, .red)
    }

    @MainActor
    func testPenDrawsInItsOwnColorAfterTextWasSelected() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = [ScreenshotAnnotation(
            tool: .text,
            rect: CGRect(x: 0.1, y: 0.1, width: 0.2, height: 0.05),
            color: .red, lineWidth: 4, text: "Hi", points: []
        )]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        editor.selectedTool = .pencil
        XCTAssertNil(editor.selectedTextColor())
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.selectedColor = .blue
        let start = CGPoint(x: 0.5, y: 0.5)
        editor.handleDrag(start: start, current: CGPoint(x: 0.6, y: 0.55))
        editor.handleDrag(start: start, current: CGPoint(x: 0.7, y: 0.6))
        editor.handleDragEnd(start: start, end: CGPoint(x: 0.7, y: 0.6))

        XCTAssertEqual(editor.annotations.count, 2)
        XCTAssertEqual(editor.annotations[0].color, .red)
        XCTAssertEqual(editor.annotations[1].tool, .pencil)
        XCTAssertEqual(editor.annotations[1].color, .blue)
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertEqual(editor.selectedTool, .pencil)
        XCTAssertTrue(editor.hasUnsavedChanges)
    }

    @MainActor
    func testEmojiClicksPlaceNewStickersButDraggingOrClickingTheSelectionDoesNot() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        // Placing records a recent emoji in the app's defaults; keep the developer's list.
        let recentKey = "screenshotEditor.recentEmoji"
        let savedRecent = UserDefaults.standard.object(forKey: recentKey)
        defer { UserDefaults.standard.set(savedRecent, forKey: recentKey) }

        editor.selectedTool = .emoji
        let center = CGPoint(x: 0.5, y: 0.5)
        editor.handleDragEnd(start: center, end: center)
        editor.handleDragEnd(start: center, end: center)
        let moved = CGPoint(x: 0.7, y: 0.3)
        editor.handleDrag(start: center, current: CGPoint(x: 0.65, y: 0.4))
        editor.handleDragEnd(start: center, end: moved)
        XCTAssertEqual(editor.annotations.count, 1)
        let sticker = try XCTUnwrap(editor.annotations.first)
        XCTAssertEqual(sticker.rect.midX, moved.x, accuracy: 1e-9)
        XCTAssertEqual(sticker.rect.midY, moved.y, accuracy: 1e-9)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertTrue(editor.showsRotationControl)
        XCTAssertEqual(editor.selectedTool, .emoji)

        editor.handleDragEnd(start: center, end: center)
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertTrue(editor.deleteSelectedAnnotation())
        XCTAssertEqual(editor.annotations.map(\.id), [sticker.id])
        XCTAssertFalse(editor.canDeleteSelectedAnnotation)
    }

    @MainActor
    func testLensKeepsItsFocusAtTheEdgeAndGroupsSliderEdits() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.expandsCanvasForAnnotations = true
        let focus = CGPoint(x: 0.95, y: 0.3)
        editor.handleDragEnd(start: focus, end: focus)
        let initial = try XCTUnwrap(editor.annotations.first)
        XCTAssertEqual(initial.rect.width * 400, initial.rect.height * 200, accuracy: 1e-8)
        XCTAssertEqual(editor.annotationIndex(at: focus), 0)
        XCTAssertNil(editor.annotationIndex(at: initial.rect.origin))
        XCTAssertGreaterThan(editor.annotationOverflow.right, 10)

        let rim = editor.lensHandle(initial.rect)
        editor.handleDragEnd(start: rim, end: CGPoint(x: rim.x + 0.05, y: rim.y))
        XCTAssertEqual(editor.lensSizePercent, 50, accuracy: 1e-6)
        XCTAssertEqual(editor.annotations[0].rect.midX, focus.x, accuracy: 1e-6)
        editor.setAdjustingLens(true)
        editor.updateLens(MagnifyLens(zoom: 3))
        editor.updateLens(MagnifyLens(zoom: 4))
        editor.setAdjustingLens(false)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].lens, initial.lens)
        editor.redo()
        XCTAssertEqual(editor.annotations[0].lens.zoom, 4)
        editor.placeLens(at: CGPoint(x: 0.5, y: 0.5))
        XCTAssertEqual(editor.annotations[1].lens, initial.lens)
        XCTAssertEqual(editor.annotations[1].rect.size, initial.rect.size)
        editor.handleDragEnd(start: focus, end: focus)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        editor.nudgeLens(x: 100)
        XCTAssertEqual(editor.annotations[0].rect.midX, 1, accuracy: 1e-6)
        editor.expandsCanvasForAnnotations = false
        XCTAssertEqual(editor.annotationOverflow, .zero)
        XCTAssertLessThan(editor.lensHandle(editor.annotations[0].rect).x, 1)
    }

    @MainActor
    func testSpotlightIsOnePerScreenshotDrawsFirstAndGroupsSliderEdits() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .rectangle
        editor.handleDrag(start: CGPoint(x: 0.1, y: 0.1), current: CGPoint(x: 0.3, y: 0.3))
        editor.handleDragEnd(start: CGPoint(x: 0.1, y: 0.1), end: CGPoint(x: 0.3, y: 0.3))

        editor.selectedTool = .spotlight
        let start = CGPoint(x: 0.4, y: 0.4), end = CGPoint(x: 0.8, y: 0.7)
        editor.handleDrag(start: start, current: end)
        editor.handleDragEnd(start: start, end: end)
        XCTAssertEqual(editor.annotations.map(\.tool), [.rectangle, .spotlight])
        XCTAssertEqual(editor.annotations.drawOrderIndices.first, 1)
        let spotlight = editor.annotations[1]
        XCTAssertEqual(spotlight.spotlight, SpotlightStyle())

        // Outside the opening, the tool never draws a second spotlight.
        editor.handleDrag(start: CGPoint(x: 0.05, y: 0.8), current: CGPoint(x: 0.2, y: 0.95))
        editor.handleDragEnd(start: CGPoint(x: 0.05, y: 0.8), end: CGPoint(x: 0.2, y: 0.95))
        XCTAssertEqual(editor.annotations.count, 2)

        // Dragging the opening moves it, and it stays on the image.
        editor.handleDrag(start: CGPoint(x: 0.6, y: 0.55), current: CGPoint(x: 0.9, y: 0.55))
        editor.handleDragEnd(start: CGPoint(x: 0.6, y: 0.55), end: CGPoint(x: 0.9, y: 0.55))
        XCTAssertEqual(editor.annotations[1].rect.maxX, 1, accuracy: 1e-8)
        XCTAssertEqual(editor.annotations[1].rect.width, spotlight.rect.width, accuracy: 1e-8)

        editor.selectedTool = .rectangle
        editor.selectedTool = .spotlight
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertFalse(editor.canDuplicateSelectedAnnotation)
        XCTAssertFalse(editor.duplicateSelectedAnnotation())
        editor.setAdjustingSpotlight(true)
        var style = editor.spotlightForInspector
        style.opacity = 0.3
        editor.updateSpotlight(style)
        style.opacity = 0.2
        editor.updateSpotlight(style)
        editor.setAdjustingSpotlight(false)
        XCTAssertEqual(editor.annotations[1].spotlight.opacity, 0.2, accuracy: 1e-8)
        editor.undo()
        XCTAssertEqual(editor.annotations[1].spotlight.opacity, SpotlightStyle.defaultOpacity, accuracy: 1e-8)
    }

    @MainActor
    func testShiftDrawsAndResizesASpotlightWithEqualSides() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let pixels = editor.imagePixelSize
        editor.selectedTool = .spotlight
        // Small enough that a Shift resize still has room inside the 400 × 200 image.
        let start = CGPoint(x: 0.1, y: 0.1), end = CGPoint(x: 0.3, y: 0.15)
        editor.handleDrag(start: start, current: end, isAspectLocked: true, displaySize: pixels)
        editor.handleDragEnd(start: start, end: end, isAspectLocked: true, displaySize: pixels)
        let index = try XCTUnwrap(editor.annotations.firstIndex { $0.tool == .spotlight })
        let drawn = editor.annotations[index].rect
        XCTAssertEqual(drawn.width * pixels.width, drawn.height * pixels.height, accuracy: 1e-6)
        XCTAssertEqual(drawn.minX, 0.1, accuracy: 1e-8)
        XCTAssertEqual(drawn.minY, 0.1, accuracy: 1e-8)
        XCTAssertLessThan(drawn.maxY, 1)

        // Dragging a corner with Shift keeps the opening square.
        editor.selectedAnnotationIndex = index
        let corner = CGPoint(x: drawn.maxX, y: drawn.maxY)
        let target = CGPoint(x: corner.x + 0.05, y: corner.y + 0.2)
        editor.handleDrag(start: corner, current: target, isAspectLocked: true, displaySize: pixels)
        editor.handleDragEnd(start: corner, end: target, isAspectLocked: true, displaySize: pixels)
        let resized = editor.annotations[index].rect
        XCTAssertNotEqual(resized, drawn)
        XCTAssertEqual(resized.width * pixels.width, resized.height * pixels.height, accuracy: 1e-6)
        XCTAssertEqual(resized.minX, drawn.minX, accuracy: 1e-8)
        XCTAssertEqual(resized.minY, drawn.minY, accuracy: 1e-8)
    }

    @MainActor
    func testShiftSpotlightStaysOnTheImageWhenDrawnAndResizedNearAnEdge() throws {
        let (editor, cleanup) = try makeEditor(width: 200, height: 200)
        defer { cleanup() }
        let pixels = editor.imagePixelSize
        editor.selectedTool = .spotlight
        let start = CGPoint(x: 0.2, y: 0.8), end = CGPoint(x: 0.9, y: 0.9)
        editor.handleDrag(start: start, current: end, isAspectLocked: true, displaySize: pixels)
        editor.handleDragEnd(start: start, end: end, isAspectLocked: true, displaySize: pixels)
        let index = try XCTUnwrap(editor.annotations.firstIndex { $0.tool == .spotlight })
        let drawn = editor.annotations[index].rect
        XCTAssertLessThanOrEqual(drawn.maxY, 1 + 1e-8)
        XCTAssertLessThanOrEqual(drawn.maxX, 1 + 1e-8)
        XCTAssertEqual(drawn.width * pixels.width, drawn.height * pixels.height, accuracy: 1e-6)
        XCTAssertEqual(drawn.minX, 0.2, accuracy: 1e-8)
        XCTAssertEqual(drawn.minY, 0.8, accuracy: 1e-8)

        // Pulling the bottom-left corner far out keeps the square inside the image too.
        editor.selectedAnnotationIndex = index
        let corner = CGPoint(x: drawn.minX, y: drawn.maxY)
        let target = CGPoint(x: -0.5, y: 0.95)
        editor.handleDrag(start: corner, current: target, isAspectLocked: true, displaySize: pixels)
        editor.handleDragEnd(start: corner, end: target, isAspectLocked: true, displaySize: pixels)
        let resized = editor.annotations[index].rect
        XCTAssertGreaterThanOrEqual(resized.minX, -1e-8)
        XCTAssertLessThanOrEqual(resized.maxY, 1 + 1e-8)
        XCTAssertEqual(resized.maxX, drawn.maxX, accuracy: 1e-8)
        XCTAssertEqual(resized.minY, drawn.minY, accuracy: 1e-8)
        XCTAssertEqual(resized.width * pixels.width, resized.height * pixels.height, accuracy: 1e-6)
    }

    @MainActor
    func testEllipseSpotlightIsOnlyHitInsideItsOpening() throws {
        let (editor, cleanup) = try makeEditor(width: 200, height: 200)
        defer { cleanup() }
        editor.selectedTool = .spotlight
        let start = CGPoint(x: 0.2, y: 0.2), end = CGPoint(x: 0.6, y: 0.6)
        editor.handleDrag(start: start, current: end)
        editor.handleDragEnd(start: start, end: end)
        let index = try XCTUnwrap(editor.annotations.firstIndex { $0.tool == .spotlight })
        let corner = CGPoint(x: 0.22, y: 0.22)
        XCTAssertEqual(editor.annotationIndex(at: corner), index)

        editor.annotations[index].spotlight.shape = .ellipse
        XCTAssertNil(editor.annotationIndex(at: corner))
        XCTAssertEqual(editor.annotationIndex(at: CGPoint(x: 0.4, y: 0.4)), index)
    }

    @MainActor
    func testLensKeyboardActionsPlaceAndCycleWithoutSelectingOtherAnnotations() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .rectangle
        XCTAssertFalse(editor.placeLensAtCenter())
        XCTAssertFalse(editor.cycleLensSelection())

        editor.selectedTool = .magnify
        XCTAssertTrue(editor.placeLensAtCenter())
        let first = try XCTUnwrap(editor.annotations.first)
        XCTAssertEqual(first.rect.midX, 0.5, accuracy: 1e-8)
        XCTAssertEqual(first.rect.midY, 0.5, accuracy: 1e-8)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)

        editor.selectedTool = .rectangle
        editor.handleDrag(start: CGPoint(x: 0.1, y: 0.1), current: CGPoint(x: 0.3, y: 0.3))
        editor.handleDragEnd(start: CGPoint(x: 0.1, y: 0.1), end: CGPoint(x: 0.3, y: 0.3))
        XCTAssertEqual(editor.annotations.map(\.tool), [.magnify, .rectangle])
        editor.selectedTool = .magnify
        XCTAssertTrue(editor.placeLensAtCenter())
        XCTAssertEqual(editor.selectedAnnotationIndex, 2)

        XCTAssertTrue(editor.cycleLensSelection())
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertTrue(editor.cycleLensSelection(backwards: true))
        XCTAssertEqual(editor.selectedAnnotationIndex, 2)
        XCTAssertTrue(editor.clearAnnotationSelection())
        XCTAssertTrue(editor.cycleLensSelection(backwards: true))
        XCTAssertEqual(editor.selectedAnnotationIndex, 2)
        editor.undo()
        XCTAssertEqual(editor.annotations.map(\.tool), [.magnify, .rectangle])
    }

    @MainActor
    func testPointerPlacementKeepsHotspotAtTheImageEdgeAndUndoRestoresAppearance() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .pointer
        editor.pointerDefault.style = .hand
        editor.handleDragEnd(start: .zero, end: .zero)
        let placed = try XCTUnwrap(editor.annotations.first)
        let hotspot = PointerGeometry.hotspot(for: .hand)
        XCTAssertEqual(placed.rect.width * 400, 50, accuracy: 1e-8)
        XCTAssertEqual(placed.rect.height * 200, 50, accuracy: 1e-8)
        XCTAssertEqual((placed.rect.minX + placed.rect.width * hotspot.x) * 400, 0, accuracy: 1e-8)
        XCTAssertEqual((placed.rect.minY + placed.rect.height * hotspot.y) * 200, 0, accuracy: 1e-8)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.selectedTool, .pointer)
        editor.setAdjustingPointer(true)
        var appearance = editor.pointerForInspector()
        appearance.opacity = 0.6
        editor.updatePointer(appearance)
        appearance.opacity = 0.3
        editor.updatePointer(appearance)
        editor.setAdjustingPointer(false)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].pointer, placed.pointer)
        editor.redo()
        XCTAssertEqual(editor.annotations[0].pointer.opacity, 0.3, accuracy: 1e-8)
        XCTAssertEqual(editor.pointerDefault.opacity, 1)
        let elsewhere = CGPoint(x: 0.8, y: 0.8)
        editor.handleDragEnd(start: elsewhere, end: elsewhere)
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertEqual(editor.annotations.map(\.pointer.opacity), [0.3, 1])
    }

    @MainActor
    func testPointerSizeSliderResizesAtRotatedTipInOneUndoWithoutChangingPlacementSize() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .pointer
        editor.setPointerSize(80)
        XCTAssertFalse(editor.canUndo)
        XCTAssertFalse(editor.hasUnsavedChanges)
        editor.placePointerAtCenter()
        XCTAssertEqual(editor.selectedTool, .pointer)
        XCTAssertEqual(editor.pointerSizeForInspector, 80, accuracy: 1e-8)
        XCTAssertTrue(editor.updateSelectedAnnotationRotationDegrees(90))
        let original = editor.annotations[0].rect

        editor.setAdjustingPointer(true)
        editor.setPointerSize(100)
        editor.setPointerSize(120)
        editor.setAdjustingPointer(false)
        let resized = editor.annotations[0].rect
        XCTAssertEqual(resized.width * 400, 120, accuracy: 1e-8)
        XCTAssertEqual(resized.height * 200, 120, accuracy: 1e-8)
        // After a clockwise quarter-turn, the arrow tip is 96% across and 8% down.
        XCTAssertEqual(resized.minX + 0.96 * resized.width, original.minX + 0.96 * original.width, accuracy: 1e-8)
        XCTAssertEqual(resized.minY + 0.08 * resized.height, original.minY + 0.08 * original.height, accuracy: 1e-8)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].rect, original)
        editor.redo()
        XCTAssertEqual(editor.annotations[0].rect, resized)

        editor.selectedTool = .pointer
        editor.placePointerAtCenter()
        XCTAssertEqual(editor.annotations.count, 2)
        XCTAssertEqual(editor.pointerSizeForInspector, 80, accuracy: 1e-8)
    }

    @MainActor
    func testPointerSizeIsLimitedByTheShortSideOfASmallImage() throws {
        let (editor, cleanup) = try makeEditor(width: 32, height: 100)
        defer { cleanup() }
        editor.selectedTool = .pointer
        editor.placePointerAtCenter()
        XCTAssertEqual(editor.pointerSizeForInspector, 32, accuracy: 1e-8)
        editor.setPointerSize(1)
        XCTAssertEqual(editor.pointerSizeForInspector, 16, accuracy: 1e-8)
        editor.setPointerSize(60)
        XCTAssertEqual(editor.pointerSizeForInspector, 32, accuracy: 1e-8)
    }

    @MainActor
    func testPointerCornerDragStaysWithinInspectorSizeLimits() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .pointer
        editor.pointerDefault.style = .text
        editor.placePointerAtCenter()
        let rect = editor.annotations[0].rect
        let corner = CGPoint(x: rect.maxX, y: rect.maxY)
        let center = CGPoint(x: rect.midX, y: rect.midY)

        editor.handleDrag(start: corner, current: center)
        XCTAssertEqual(editor.pointerSizeForInspector, 16, accuracy: 1e-8)
        let farCorner = CGPoint(x: 1, y: 1)
        editor.handleDrag(start: corner, current: farCorner)
        editor.handleDragEnd(start: corner, end: farCorner)
        XCTAssertEqual(editor.pointerSizeForInspector, 200, accuracy: 1e-8)
        XCTAssertEqual(editor.annotations[0].rect.midX, center.x, accuracy: 1e-8)
        XCTAssertEqual(editor.annotations[0].rect.midY, center.y, accuracy: 1e-8)
    }

    @MainActor
    func testShiftKeepsASelectedShapesSidesEqualWhileDraggingACorner() throws {
        let (editor, cleanup) = try makeEditor() // 400 × 200 pixels
        defer { cleanup() }
        editor.selectedTool = .shape
        let box = ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.2, y: 0.3, width: 0.25, height: 0.2),
                                       color: .blue, lineWidth: 2, text: "", points: [])
        func drag(_ annotation: ScreenshotAnnotation, from corner: CGPoint, to end: CGPoint, shift: Bool) -> CGRect {
            editor.annotations = [annotation]
            editor.selectedAnnotationIndex = 0
            editor.handleDrag(start: corner, current: end, isAspectLocked: shift)
            editor.handleDragEnd(start: corner, end: end, isAspectLocked: shift)
            return editor.annotations[0].rect
        }

        // 80 pixels right and 100 down from the opposite corner: Shift makes it 100 × 100.
        let corner = CGPoint(x: box.rect.maxX, y: box.rect.maxY)
        let free = drag(box, from: corner, to: CGPoint(x: 0.4, y: 0.8), shift: false)
        XCTAssertEqual(free.width * 400, 80, accuracy: 1e-6)
        XCTAssertEqual(free.height * 200, 100, accuracy: 1e-6)
        let even = drag(box, from: corner, to: CGPoint(x: 0.4, y: 0.8), shift: true)
        XCTAssertEqual(even.minX, 0.2, accuracy: 1e-9, "The opposite corner stays put")
        XCTAssertEqual(even.minY, 0.3, accuracy: 1e-9)
        XCTAssertEqual(even.width * 400, 100, accuracy: 1e-6)
        XCTAssertEqual(even.height * 200, 100, accuracy: 1e-6)

        // A turned shape grows about its center; its corner is as far from it as the pointer.
        var turned = box
        turned.rect = CGRect(x: 0.3, y: 0.3, width: 0.2, height: 0.3)
        turned.rotation = .pi / 6
        let size = CGSize(width: 400, height: 200)
        let turnedCorner = RotatableAnnotationGeometry.corners(of: turned.rect, rotation: turned.rotation, in: size)[3]
        let pointer = CGPoint(x: 160 + 70, y: 90 + 20)
        let square = drag(turned, from: CGPoint(x: turnedCorner.x / 400, y: turnedCorner.y / 200),
                          to: CGPoint(x: pointer.x / 400, y: pointer.y / 200), shift: true)
        XCTAssertEqual(square.width * 400, hypot(70, 20) * 2.0.squareRoot(), accuracy: 1e-6)
        XCTAssertEqual(square.height * 200, square.width * 400, accuracy: 1e-6)
        XCTAssertEqual(square.midX, 0.4, accuracy: 1e-9)
        XCTAssertEqual(square.midY, 0.45, accuracy: 1e-9)
        XCTAssertEqual(editor.annotations[0].rotation, .pi / 6, accuracy: 1e-9)

        // Without Shift, the turned square stretches again: its dragged corner is under the
        // pointer in its own frame, and it keeps its center and turn.
        var madeEven = turned
        madeEven.rect = square
        let squareCorner = RotatableAnnotationGeometry.corners(of: square, rotation: turned.rotation, in: size)[3]
        let squareCenter = CGPoint(x: square.midX * 400, y: square.midY * 200)
        let stretchedTo = RotatableAnnotationGeometry.rotate(CGPoint(x: squareCenter.x + 60, y: squareCenter.y + 25),
                                                             around: squareCenter, by: turned.rotation)
        let stretched = drag(madeEven, from: CGPoint(x: squareCorner.x / 400, y: squareCorner.y / 200),
                             to: CGPoint(x: stretchedTo.x / 400, y: stretchedTo.y / 200), shift: false)
        XCTAssertEqual(stretched.width * 400, 120, accuracy: 1e-6)
        XCTAssertEqual(stretched.height * 200, 50, accuracy: 1e-6)
        XCTAssertEqual(stretched.midX, 0.4, accuracy: 1e-9)
        XCTAssertEqual(stretched.midY, 0.45, accuracy: 1e-9)
        XCTAssertEqual(editor.annotations[0].rotation, .pi / 6, accuracy: 1e-9)
    }

    @MainActor
    func testToolbarShapePickerChoosesTheNextShapeWithoutChangingTheSelection() throws {
        let keys = ["screenshotEditor.shapeKind", "screenshotEditor.shapeToolKind"]
        let saved = keys.map { UserDefaults.standard.object(forKey: $0) }
        let (editor, cleanup) = try makeEditor()
        defer {
            cleanup()
            for (key, value) in zip(keys, saved) { UserDefaults.standard.set(value, forKey: key) }
        }
        editor.chooseShapeKind(.heart)
        editor.selectedTool = .move
        var star = ScreenshotAnnotation(tool: .shape, rect: CGRect(x: 0.2, y: 0.2, width: 0.3, height: 0.3),
                                        color: .blue, lineWidth: 2, text: "", points: [])
        star.shapeKind = .star
        editor.annotations = [star]
        editor.selectedAnnotationIndex = 0

        editor.selectShapeTool()
        XCTAssertEqual(editor.annotations[0].shapeKind, .star, "The Shape button leaves the selected star alone")
        XCTAssertEqual(editor.selectedTool, .shape)
        XCTAssertNil(editor.selectedAnnotationIndex)

        editor.selectedAnnotationIndex = 0
        editor.selectShapeTool(.triangle)
        XCTAssertEqual(editor.annotations[0].shapeKind, .star)
        XCTAssertEqual(editor.toolbarShapeKind, .triangle)

        // The inspector's picker still converts the selected shape.
        editor.selectedAnnotationIndex = 0
        editor.chooseShapeKind(.diamond)
        XCTAssertEqual(editor.annotations[0].shapeKind, .diamond)
    }

    @MainActor
    func testPointerExportCompositesOpacityAndShadow() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        var appearance = PointerAppearance()
        appearance.fill = Color(red: 1, green: 0, blue: 0)
        appearance.strokeWidth = 0
        appearance.shadow.enabled = false
        appearance.opacity = 0.5
        editor.annotations = [ScreenshotAnnotation(
            tool: .pointer,
            rect: CGRect(x: 0.25, y: 0.25, width: 0.2, height: 0.4),
            color: .white, lineWidth: 0, text: "", points: [], pointer: appearance
        )]
        let withoutShadow = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        let fill = try XCTUnwrap(withoutShadow.colorAt(x: 120, y: 75)?.usingColorSpace(.sRGB))
        XCTAssertGreaterThan(fill.redComponent, 0.95)
        XCTAssertEqual(fill.greenComponent, 0.5, accuracy: 0.08)

        appearance.shadow = PointerShadow(enabled: true, opacity: 1, blur: 0, offsetX: 15, offsetY: 15)
        editor.annotations[0].pointer = appearance
        let withShadow = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        var changedPixels = 0
        for y in 50..<155 {
            for x in 100..<200 {
                let before = try XCTUnwrap(withoutShadow.colorAt(x: x, y: y)?.usingColorSpace(.sRGB))
                let after = try XCTUnwrap(withShadow.colorAt(x: x, y: y)?.usingColorSpace(.sRGB))
                if before.redComponent - after.redComponent > 0.2 {
                    changedPixels += 1
                }
            }
        }
        XCTAssertGreaterThan(changedPixels, 100)
    }

    @MainActor
    func testPlacedTextCanBeResizedFromTheInspector() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .text
        editor.textFontSize = 20
        editor.textEditPosition = CGPoint(x: 0.5, y: 0.5)
        editor.textEditValue = "Hello"
        editor.commitTextAnnotation()
        let placed = editor.annotations[0]

        XCTAssertEqual(editor.selectedTool, .text)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.selectedTextFontSize(), 20)
        XCTAssertTrue(editor.updateSelectedTextFontSize(40))

        let resized = editor.annotations[0]
        XCTAssertEqual(resized.fontSize, 40)
        XCTAssertEqual(resized.rect.width, placed.rect.width * 2, accuracy: 1e-9)
        XCTAssertEqual(resized.rect.height, placed.rect.height * 2, accuracy: 1e-9)
        XCTAssertEqual(resized.rect.midX, placed.rect.midX, accuracy: 1e-9)
        XCTAssertEqual(resized.rect.midY, placed.rect.midY, accuracy: 1e-9)
        XCTAssertEqual(editor.textFontSize, 20)

        editor.undo()
        XCTAssertEqual(editor.annotations[0].fontSize, 20)
        XCTAssertEqual(editor.annotations[0].rect, placed.rect)

        // A slider drag is one undo step.
        editor.selectedAnnotationIndex = 0
        editor.beginSelectedTextStyleEdit()
        editor.updateSelectedTextFontSize(30)
        editor.updateSelectedTextFontSize(36)
        editor.endSelectedTextStyleEdit()
        XCTAssertEqual(editor.annotations[0].fontSize, 36)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].fontSize, 20)
    }

    @MainActor
    func testDrawingOverAnOlderAnnotationDoesNotPickItOrChangeTheToolDefaults() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .rectangle
        editor.handleDragEnd(start: CGPoint(x: 0.1, y: 0.1), end: CGPoint(x: 0.4, y: 0.4))
        XCTAssertTrue(editor.updateSelectedShapeColor(.blue))
        let first = try XCTUnwrap(editor.annotations.first)
        editor.handleDragEnd(start: CGPoint(x: 0.6, y: 0.6), end: CGPoint(x: 0.8, y: 0.8))
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertEqual(editor.selectedShapeColor(), .red)

        // Start on the older item, cross the current selection, and release elsewhere.
        let start = CGPoint(x: 0.2, y: 0.2)
        editor.handleDrag(start: start, current: CGPoint(x: 0.7, y: 0.7))
        editor.handleDragEnd(start: start, end: CGPoint(x: 0.9, y: 0.5))
        XCTAssertEqual(editor.annotations.count, 3)
        XCTAssertEqual(editor.selectedAnnotationIndex, 2)
        XCTAssertEqual(editor.annotations.first?.rect, first.rect)
        XCTAssertEqual(editor.annotations.first?.color, .blue)

        editor.selectedTool = .move
        let olderOnly = CGPoint(x: 0.15, y: 0.15)
        editor.handleDragEnd(start: olderOnly, end: olderOnly)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
    }

    @MainActor
    func testBlankCanvasClickDoesNotRefreshTheEditorOrDisableImageImport() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let point = CGPoint(x: 0.5, y: 0.5)

        for tool in [EditTool.move, .image, .background] {
            editor.selectedTool = tool
            var refreshCount = 0
            let observation = editor.objectWillChange.sink { refreshCount += 1 }
            editor.handleDrag(start: point, current: point)
            XCTAssertTrue(editor.canApplyLook, "Image import should stay available during a click")
            editor.handleDragEnd(start: point, end: point)
            editor.finishCancelledGesture()
            XCTAssertEqual(refreshCount, 0, "Blank canvas click with \(tool) selected")
            observation.cancel()
        }
    }

    @MainActor
    func testImageImportStaysAvailableWhenClickingASelectedImageButNotWhenDraggingIt() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.placeImageAnnotation(try ScreenshotReplacement.decode(editor.sourceURL).image)
        let image = try XCTUnwrap(editor.annotations.first)
        let start = CGPoint(x: image.rect.midX, y: image.rect.midY)
        let size = editor.imagePixelSize

        var refreshCount = 0
        let observation = editor.objectWillChange.sink { refreshCount += 1 }
        let tap = CGPoint(x: start.x + 0.5 / size.width, y: start.y)
        editor.handleDrag(start: start, current: tap, displaySize: size)
        XCTAssertTrue(editor.canApplyLook)
        editor.handleDragEnd(start: start, end: tap, displaySize: size)
        XCTAssertEqual(editor.editableSelectionIndex, 0)
        XCTAssertEqual(refreshCount, 0)
        observation.cancel()

        let end = CGPoint(x: start.x + 0.1, y: start.y)
        editor.handleDrag(start: start, current: end, displaySize: size)
        XCTAssertFalse(editor.canApplyLook)
        editor.handleDragEnd(start: start, end: end, displaySize: size)
        XCTAssertTrue(editor.canApplyLook)
        XCTAssertEqual(editor.annotations[0].rect.midX, end.x, accuracy: 0.0001)
    }

    @MainActor
    func testPencilTapOnBlankCanvasDeselectsWithoutDrawingOrSwitchingTools() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        let start = CGPoint(x: 0.2, y: 0.2)
        let end = CGPoint(x: 0.4, y: 0.4)
        editor.selectedTool = .pencil
        editor.handleDragEnd(start: start, end: end, displaySize: size)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        let stroke = try XCTUnwrap(editor.annotations.first)
        editor.markSaved()

        editor.handleDragEnd(start: end, end: end, displaySize: size)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)

        let blank = CGPoint(x: 0.8, y: 0.8)
        editor.handleDragEnd(start: blank, end: blank, displaySize: size)
        XCTAssertNil(editor.selectedAnnotationIndex)
        XCTAssertEqual(editor.selectedTool, .pencil)
        XCTAssertEqual(editor.annotations.map(\.id), [stroke.id])
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.handleDragEnd(start: blank, end: CGPoint(x: 0.9, y: 0.9), displaySize: size)
        XCTAssertEqual(editor.annotations.count, 2)
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
    }

    @MainActor
    func testClearingSelectionRestoresDefaultsWithoutChangingTheAnnotation() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        editor.selectedTool = .rectangle
        editor.handleDragEnd(start: CGPoint(x: 0.1, y: 0.1), end: CGPoint(x: 0.4, y: 0.4), displaySize: size)
        XCTAssertTrue(editor.updateSelectedShapeColor(.blue))
        let first = try XCTUnwrap(editor.annotations.first)
        editor.markSaved()

        XCTAssertTrue(editor.clearAnnotationSelection())

        XCTAssertNil(editor.selectedAnnotationIndex)
        XCTAssertEqual(editor.selectedTool, .rectangle)
        XCTAssertEqual(editor.annotations.count, 1)
        XCTAssertEqual(editor.annotations[0].id, first.id)
        XCTAssertEqual(editor.annotations[0].color, .blue)
        XCTAssertFalse(editor.hasUnsavedChanges)
        XCTAssertFalse(editor.updateSelectedShapeColor(.green))
        XCTAssertFalse(editor.clearAnnotationSelection())

        editor.selectedColor = .green
        editor.handleDragEnd(start: CGPoint(x: 0.6, y: 0.1), end: CGPoint(x: 0.8, y: 0.3), displaySize: size)
        XCTAssertEqual(editor.annotations.map(\.color), [.blue, .green])
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
    }

    @MainActor
    func testClearingSelectionDoesNotInterruptAnActiveDrag() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        editor.selectedTool = .rectangle
        editor.handleDragEnd(start: CGPoint(x: 0.1, y: 0.1), end: CGPoint(x: 0.4, y: 0.4), displaySize: size)
        let originalRect = editor.annotations[0].rect
        editor.markSaved()
        editor.handleDrag(start: CGPoint(x: 0.25, y: 0.25), current: CGPoint(x: 0.3, y: 0.3), displaySize: size)
        XCTAssertFalse(editor.clearAnnotationSelection())
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        editor.finishCancelledGesture()
        XCTAssertEqual(editor.annotations[0].rect, originalRect)
        XCTAssertFalse(editor.hasUnsavedChanges)
        XCTAssertTrue(editor.clearAnnotationSelection())
        XCTAssertNil(editor.selectedAnnotationIndex)
    }

    @MainActor
    func testNewEllipseCornerAndRotationGripsUseDisplayedCoordinates() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 200, height: 100)
        editor.selectedTool = .circle
        let start = CGPoint(x: 0.2, y: 0.1)
        let corner = CGPoint(x: 0.6, y: 0.6)
        let newCorner = CGPoint(x: 0.8, y: 0.7)
        editor.handleDragEnd(start: start, end: corner, displaySize: size)
        editor.handleDragEnd(start: corner, end: newCorner, displaySize: size)
        let rect = try XCTUnwrap(editor.annotations.first?.rect)
        XCTAssertEqual(rect.maxX, newCorner.x, accuracy: 1e-9)
        XCTAssertEqual(rect.maxY, newCorner.y, accuracy: 1e-9)
        let grip = RotatableAnnotationGeometry.rotationHandle(for: rect, rotation: 0, in: size)
        XCTAssertLessThan(grip.y, 0) // Visible in the viewport margin, outside the image.
        editor.handleDragEnd(
            start: CGPoint(x: grip.x / size.width, y: grip.y / size.height),
            end: CGPoint(x: rect.maxX, y: rect.midY), displaySize: size
        )
        XCTAssertEqual(try XCTUnwrap(editor.selectedAnnotationRotationDegrees()), 90, accuracy: 0.001)
        XCTAssertEqual(editor.selectedTool, .circle)
        XCTAssertEqual(editor.annotations.count, 1)
    }

    @MainActor
    func testGradientFollowsReversedEndpointsAndLeavesShapeFillAlone() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        let square = ["x": 20, "y": 40, "width": 100, "height": 100]
        for kind in ["line", "arrow"] {
            let marks: [[String: Any]] = [
                ["type": kind, "style": "lagoon", "color": "#80FF0000", "lineWidth": 10,
                 "bounds": ["x": 170, "y": 80, "width": 200, "height": 0],
                 "points": [["x": 370, "y": 80], ["x": 170, "y": 80]]],
                ["type": "rectangle", "style": "berry", "lineWidth": 8, "fillColor": "#FFD500", "bounds": square]
            ]
            editor.annotations = try AutomationAnnotations.parse(marks, imagePixelSize: size)
            editor.annotations[1].rotation = .pi / 2
            let image = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
            func pixel(_ x: Int, _ y: Int) throws -> NSColor {
                try XCTUnwrap(image.colorAt(x: x, y: y)?.usingColorSpace(.sRGB))
            }
            XCTAssertGreaterThan(try pixel(360, 80).blueComponent, try pixel(190, 80).blueComponent + 0.12)
            XCTAssertEqual(try pixel(190, 80).redComponent, 0.51, accuracy: 0.06)
            XCTAssertGreaterThan(try pixel(20, 130).redComponent, try pixel(120, 50).redComponent + 0.25)
            XCTAssertEqual(try pixel(70, 90).greenComponent, 213 / 255, accuracy: 0.02)
            XCTAssertLessThan(try pixel(70, 90).blueComponent, 0.03)
        }
        for (kind, style) in [("redact", "lagoon"), ("heart", "other")] {
            XCTAssertThrowsError(try AutomationAnnotations.parse([["type": kind, "bounds": square, "style": style]], imagePixelSize: size))
        }
    }

    @MainActor
    func testCustomStrokeAndFillAnglesRenderIndependentlyWithAlphaAndRotation() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let size = CGSize(width: 400, height: 200)
        let bounds = ["x": 100, "y": 60, "width": 160, "height": 80]
        let outline: [String: Any] = ["start": "#FF0000", "end": "#0000FF", "angle": 0]
        let inside: [String: Any] = ["start": "#00FF00", "end": "#000000", "angle": 90]
        var mark: [String: Any] = ["type": "rectangle", "bounds": bounds, "lineWidth": 8, "style": "lagoon",
                                   "strokeGradient": outline, "fillGradient": inside, "fillColor": "#80000000"]
        editor.annotations = try AutomationAnnotations.parse([mark], imagePixelSize: size)
        editor.annotations[0].rotation = .pi / 2
        let image = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        func pixel(_ x: Int, _ y: Int) throws -> NSColor {
            try XCTUnwrap(image.colorAt(x: x, y: y)?.usingColorSpace(.sRGB))
        }
        XCTAssertGreaterThan(try pixel(180, 20).redComponent, 0.95)
        XCTAssertGreaterThan(try pixel(180, 180).blueComponent, 0.95)
        XCTAssertEqual(try pixel(150, 100).redComponent, 0.50, accuracy: 0.04)
        XCTAssertGreaterThan(try pixel(210, 100).greenComponent, try pixel(150, 100).greenComponent + 0.3)
        mark["fillColor"] = nil
        XCTAssertEqual(NSColor(try AutomationAnnotations.parse([mark], imagePixelSize: size)[0].fillColor).alphaComponent, 1)
        mark["type"] = "checkmark"
        XCTAssertThrowsError(try AutomationAnnotations.parse([mark], imagePixelSize: size))
        mark["fillGradient"] = nil
        for bad: Any in [361, -1, true, "90"] {
            mark["strokeGradient"] = ["start": "#ABCDEF", "end": "#FFFFFF", "angle": bad]
            XCTAssertThrowsError(try AutomationAnnotations.parse([mark], imagePixelSize: size))
        }
    }

    @MainActor
    func testScreenshotGradientSelectionSolidReplacementAndUndo() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .arrow
        editor.setStrokeGradient(.berry)
        editor.handleDragEnd(start: CGPoint(x: 0.2, y: 0.5), end: CGPoint(x: 0.8, y: 0.5))
        XCTAssertEqual(editor.annotations.first?.gradient, .berry)
        editor.setStrokeGradient(.sunrise)
        editor.setStrokeColor(.red.opacity(0.5), keepingGradient: true)
        XCTAssertEqual(editor.inspectorGradient, .sunrise)
        editor.setStrokeColor(.red.opacity(0.5))
        XCTAssertNil(editor.inspectorGradient)
        editor.undo()
        XCTAssertEqual(editor.annotations.first?.gradient, .sunrise)
        XCTAssertEqual(editor.lookStyle.tools.strokes["arrow"]?.gradient, .berry)
    }

    @MainActor
    func testLateGradientAngleEditDoesNotRestoreClearedStrokeGradient() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .arrow
        editor.setStrokeGradient(.berry)
        editor.handleDragEnd(start: CGPoint(x: 0.2, y: 0.5), end: CGPoint(x: 0.8, y: 0.5))

        let source = Binding(get: { editor.inspectorGradient }, set: editor.setStrokeGradient)
        let paint = try XCTUnwrap(MarkGradientEditor.editablePaint(from: source))
        let angle = paint.angle
        angle.wrappedValue = 90
        XCTAssertEqual(editor.annotations.first?.gradient?.angle, 90)
        XCTAssertEqual(angle.wrappedValue, 90)

        editor.setStrokeColor(.red)
        XCTAssertNil(MarkGradientEditor.editablePaint(from: source))
        XCTAssertEqual(paint.wrappedValue, .berry)
        angle.wrappedValue = 180
        XCTAssertNil(editor.annotations.first?.gradient)
    }

    @MainActor
    func testGradientFillFromNoneSurvivesOpacityAndAnUndoableAngleDrag() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .rectangle
        editor.setStrokeGradient(.berry)
        editor.setShapeFill(.clear)
        editor.setFillGradient(.sunrise)
        editor.handleDragEnd(start: CGPoint(x: 0.2, y: 0.1), end: CGPoint(x: 0.7, y: 0.8))
        XCTAssertEqual(NSColor(try XCTUnwrap(editor.selectedShapeFillColor())).alphaComponent, 1)
        editor.setShapeFill(.red.opacity(0.25), gradient: editor.inspectorFillGradient)
        editor.setAdjustingSelectedPaint(true)
        var gradient = MarkGradient.sunrise
        for angle in [40.0, 51, 90] {
            gradient.angle = angle
            editor.setFillGradient(gradient)
        }
        editor.setAdjustingSelectedPaint(false)
        XCTAssertEqual(editor.inspectorFillGradient?.angle, 90)
        editor.undo()
        XCTAssertEqual(editor.annotations.first?.fillGradient, .sunrise)
        XCTAssertEqual(NSColor(try XCTUnwrap(editor.annotations.first?.fillColor)).alphaComponent, 0.25, accuracy: 0.005)
        editor.selectedAnnotationIndex = 0
        editor.setShapeFill(.clear)
        XCTAssertNil(editor.annotations.first?.fillGradient)
        XCTAssertEqual(editor.annotations.first?.gradient, .berry)
    }

    @MainActor
    func testFreshArrowBendsAndMovesEndpointsWithoutDrawingAnother() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .arrow
        let tail = CGPoint(x: 0.2, y: 0.5), head = CGPoint(x: 0.8, y: 0.5)
        editor.handleDragEnd(start: tail, end: head)
        editor.handleDragEnd(start: CGPoint(x: 0.5, y: 0.5), end: CGPoint(x: 0.5, y: 0.8))
        XCTAssertNotEqual(try XCTUnwrap(editor.selectedArrowShape()).bend, 0)
        XCTAssertEqual(editor.arrowShape.bend, 0)
        let moved = CGPoint(x: 0.9, y: 0.25)
        editor.handleDragEnd(start: head, end: moved)
        XCTAssertEqual(editor.annotations.first?.points, [tail, moved])
        XCTAssertEqual(editor.annotations.count, 1)
        XCTAssertEqual(editor.selectedTool, .arrow)
    }

    @MainActor
    func testDuplicateArrowOffsetsBoundsAndPointsWithoutChangingStacking() throws {
        let (editor, cleanup) = try makeEditor(width: 512, height: 256)
        defer { cleanup() }
        editor.selectedTool = .move
        XCTAssertFalse(editor.duplicateSelectedAnnotation())
        XCTAssertFalse(editor.canUndo)

        let original = ScreenshotAnnotation(
            tool: .arrow, rect: CGRect(x: 0.5, y: 0.5, width: -0.25, height: -0.125),
            color: .blue, gradient: .berry, lineWidth: 6, text: "",
            points: [CGPoint(x: 0.5, y: 0.5), CGPoint(x: 0.25, y: 0.375)],
            outlineColor: .white, outlineWidth: 2)
        let later = ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5),
                                         color: .red, lineWidth: 4, text: "", points: [])
        editor.annotations = [original, later]
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.duplicateSelectedAnnotation())
        let copy = editor.annotations[1]
        XCTAssertNotEqual(copy.id, original.id)
        XCTAssertEqual(editor.annotations.map(\.id), [original.id, copy.id, later.id])
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
        XCTAssertEqual(copy.rect.origin, CGPoint(x: 0.53125, y: 0.5625))
        XCTAssertEqual(copy.rect.size, original.rect.size)
        XCTAssertEqual(copy.points, [CGPoint(x: 0.53125, y: 0.5625), CGPoint(x: 0.28125, y: 0.4375)])
        XCTAssertEqual(copy.gradient, original.gradient)
        XCTAssertEqual(copy.outlineWidth, original.outlineWidth)
        XCTAssertEqual(editor.annotations[0].points, original.points)
        editor.undo()
        XCTAssertEqual(editor.annotations.map(\.id), [original.id, later.id])
        XCTAssertFalse(editor.canUndo)
        editor.redo()
        XCTAssertEqual(editor.annotations.map(\.id), [original.id, copy.id, later.id])
    }

    @MainActor
    func testDuplicateBadgeConsumesNextNumberAsOneUndoStep() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .number
        editor.placeNumberAnnotation(at: CGPoint(x: 0.25, y: 0.5))
        editor.placeNumberAnnotation(at: CGPoint(x: 0.75, y: 0.5))
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.duplicateSelectedAnnotation())
        let copy = editor.annotations[1]
        XCTAssertEqual(editor.annotations.map(\.text), ["1", "3", "2"])
        XCTAssertEqual(editor.nextNumberLabel, 4)
        editor.undo()
        XCTAssertEqual(editor.annotations.map(\.text), ["1", "2"])
        XCTAssertEqual(editor.nextNumberLabel, 3)
        editor.redo()
        XCTAssertEqual(editor.annotations[1].id, copy.id)
        XCTAssertEqual(editor.annotations[1].text, "3")
        XCTAssertEqual(editor.nextNumberLabel, 4)
    }

    @MainActor
    func testDuplicateRedactionAtCropEdgeKeepsBothAreasMasked() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 600)
        defer { cleanup() }
        let crop = CGRect(x: 100, y: 50, width: 400, height: 200)
        let bounds = CGRect(x: 480, y: 230, width: 20, height: 20)
        let original = ScreenshotAnnotation(
            tool: .blur, rect: ScreenshotEditorViewModel.normalizedRect(bounds, in: editor.imagePixelSize),
            color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: true)
        editor.annotations = [original]
        XCTAssertTrue(applyCrop(editor, to: crop, sourceSize: editor.imagePixelSize))
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.duplicateSelectedAnnotation())
        XCTAssertEqual(editor.markBounds(editor.annotations[1]).minX, 464, accuracy: 1e-8)
        XCTAssertEqual(editor.markBounds(editor.annotations[1]).minY, 214, accuracy: 1e-8)
        let rendered = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        for (x, y) in [(397, 197), (368, 168)] {
            let pixel = try XCTUnwrap(rendered.colorAt(x: x, y: y)?.usingColorSpace(.sRGB))
            XCTAssertLessThan(pixel.redComponent, 0.01)
        }
    }

    @MainActor
    func testCancelledOrEmptyDragsDoNotCommitOrLeaveStaleEditingState() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let start = CGPoint(x: 0.1, y: 0.1), end = CGPoint(x: 0.6, y: 0.6)
        editor.selectedTool = .rectangle
        editor.handleDragEnd(start: start, end: start)
        editor.handleDragEnd(start: start, end: CGPoint(x: 0.6, y: start.y))
        XCTAssertFalse(editor.canUndo)
        editor.handleDrag(start: start, current: end)
        editor.selectedTool = .number
        editor.handleDragEnd(start: start, end: end)
        XCTAssertTrue(editor.annotations.isEmpty)
        XCTAssertNil(editor.currentAnnotation)

        editor.handleDragEnd(start: end, end: end)
        let badge = try XCTUnwrap(editor.annotations.first)
        editor.markSaved()
        editor.handleDrag(start: end, current: start)
        editor.finishCancelledGesture()
        XCTAssertEqual(editor.annotations.first?.rect, badge.rect)
        XCTAssertFalse(editor.hasUnsavedChanges)
        editor.handleDrag(start: start, current: end)
        editor.handleDragEnd(start: start, end: start)
        XCTAssertEqual(editor.nextNumberLabel, 2) // A drag returning to its origin isn't a click.
        editor.handleDragEnd(start: start, end: start)
        XCTAssertEqual(editor.annotations.map(\.text), ["1", "2"])
        XCTAssertEqual(editor.selectedAnnotationIndex, 1)
    }

    @MainActor
    func testTextClickAwayStartsDraftAndCancelOrEmptySubmitDoesNotPlaceText() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .text
        let start = CGPoint(x: 0.25, y: 0.4), other = CGPoint(x: 0.8, y: 0.7)
        editor.handleDragEnd(start: start, end: start)
        editor.textEditValue = "Example"
        editor.commitTextAnnotation()
        let placed = try XCTUnwrap(editor.annotations.first)
        let center = CGPoint(x: placed.rect.midX, y: placed.rect.midY)
        editor.handleDragEnd(start: center, end: center)
        XCTAssertFalse(editor.isEditingText)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        editor.handleDragEnd(start: other, end: other)
        XCTAssertTrue(editor.isEditingText)
        XCTAssertFalse(editor.canDeleteSelectedAnnotation)
        editor.textEditValue = "Discard"
        XCTAssertFalse(editor.clearAnnotationSelection())
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.textEditValue, "Discard")
        editor.cancelTextAnnotation()
        editor.handleDragEnd(start: other, end: other)
        editor.commitTextAnnotation()
        XCTAssertFalse(editor.isEditingText)
        XCTAssertEqual(editor.annotations.map(\.id), [placed.id])
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
    }

    @MainActor
    func testTextDraftKeepsSelectedCalloutSelectedButOutOfTheInspector() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.chooseRectangleCallout()
        editor.placeCallout(at: CGPoint(x: 0.2, y: 0.5))
        let placed = try XCTUnwrap(editor.selectedCallout)
        let away = CGPoint(x: 0.95, y: 0.5)
        editor.handleDragEnd(start: away, end: away)
        XCTAssertTrue(editor.isEditingText)
        XCTAssertNil(editor.selectedCallout)
        editor.updateCalloutPointerWidth(60)
        XCTAssertEqual(editor.annotations.first?.calloutPointerWidth, placed.calloutPointerWidth)
        editor.cancelTextAnnotation()
        XCTAssertEqual(editor.selectedCallout?.id, placed.id)
    }

    @MainActor
    func testFillOpacitySliderPreservesColorAndRecordsOneUndoStep() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let original = Color(red: 0.2, green: 0.4, blue: 0.8, opacity: 1)
        editor.annotations = [
            ScreenshotAnnotation(
                tool: .rectangle,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.4, height: 0.4),
                color: .red,
                fillColor: original,
                lineWidth: 4,
                text: "",
                points: []
            )
        ]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0

        editor.setAdjustingSelectedPaint(true)
        XCTAssertTrue(editor.updateSelectedShapeFillColor(
            AnnotationColorOpacity.applying(60, to: original)
        ))
        XCTAssertTrue(editor.updateSelectedShapeFillColor(
            AnnotationColorOpacity.applying(25, to: original)
        ))
        editor.setAdjustingSelectedPaint(false)

        XCTAssertEqual(
            AnnotationColorOpacity.percent(for: editor.annotations[0].fillColor),
            25
        )
        editor.undo()
        XCTAssertEqual(editor.annotations[0].fillColor, original)
    }

    func testFillOpacityKeepsRgbWhenChangingAlpha() {
        let color = Color(red: 0.2, green: 0.4, blue: 0.8)
        let faded = AnnotationColorOpacity.applying(35, to: color)

        let resolved = NSColor(faded).usingColorSpace(.sRGB)!
        XCTAssertEqual(resolved.redComponent, 0.2, accuracy: 0.001)
        XCTAssertEqual(resolved.greenComponent, 0.4, accuracy: 0.001)
        XCTAssertEqual(resolved.blueComponent, 0.8, accuracy: 0.001)
        XCTAssertEqual(AnnotationColorOpacity.percent(for: faded), 35)
    }

    @MainActor
    func testEditorOpensOnTheDefaultToolAndBackgroundDragsDrawNothing() throws {
        let settings = CaptureSettings.shared
        let savedTool = settings.screenshotEditorDefaultTool
        defer { settings.screenshotEditorDefaultTool = savedTool }

        settings.screenshotEditorDefaultEditTool = .arrow
        let (arrowEditor, arrowCleanup) = try makeEditor()
        defer { arrowCleanup() }
        XCTAssertEqual(arrowEditor.selectedTool, .arrow)

        settings.screenshotEditorDefaultEditTool = .background
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        XCTAssertEqual(editor.selectedTool, .background)
        let start = CGPoint(x: 0.2, y: 0.2)
        editor.handleDrag(start: start, current: CGPoint(x: 0.6, y: 0.6))
        XCTAssertNil(editor.currentAnnotation)
        editor.handleDragEnd(start: start, end: CGPoint(x: 0.6, y: 0.6))
        XCTAssertTrue(editor.annotations.isEmpty)
        XCTAssertFalse(editor.hasUnsavedChanges)
    }

    // MARK: - Helpers

    @MainActor
    func testAnnotationDrawnPastAnEdgeGrowsOnlyThatSideOfTheCanvas() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = true
        editor.canvasPadding = 0
        editor.backgroundStyle = .transparent
        editor.selectedTool = .arrow
        editor.handleDragEnd(start: CGPoint(x: 0.5, y: 0.5), end: CGPoint(x: 1.2, y: 0.5))

        XCTAssertGreaterThan(try XCTUnwrap(editor.annotations.last).rect.maxX, 1.1)
        let overflow = editor.annotationOverflow
        XCTAssertGreaterThan(overflow.right, 80)
        XCTAssertEqual(overflow.left, 0)
        XCTAssertEqual(overflow.top, 0)
        XCTAssertEqual(overflow.bottom, 0)

        let output = try XCTUnwrap(editor.renderFinalImage())
        XCTAssertEqual(output.pixelsWide, 400 + Int(overflow.right))
        XCTAssertEqual(output.pixelsHigh, 200)
        // The arrow shaft is drawn past the image edge, and the rest of the new space stays transparent.
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 440, y: 100)).alphaComponent, 0.5)
        XCTAssertLessThan(try XCTUnwrap(output.colorAt(x: 440, y: 10)).alphaComponent, 0.01)
        // The screenshot keeps its place at the left edge.
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 1, y: 100)).alphaComponent, 0.99)

        editor.undo()
        XCTAssertEqual(editor.annotationOverflow, .zero)
        XCTAssertEqual(try XCTUnwrap(editor.renderFinalImage()).pixelsWide, 400)
    }

    @MainActor
    func testCanvasExpansionOffKeepsAnnotationsOnTheImage() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = false
        editor.canvasPadding = 0
        editor.selectedTool = .arrow
        editor.handleDragEnd(start: CGPoint(x: 0.5, y: 0.5), end: CGPoint(x: 1.2, y: 0.5))

        XCTAssertLessThanOrEqual(try XCTUnwrap(editor.annotations.last).rect.maxX, 1)
        XCTAssertEqual(editor.annotationOverflow, .zero)
        XCTAssertEqual(try XCTUnwrap(editor.renderFinalImage()).pixelsWide, 400)
    }

    @MainActor
    func testBlurStaysOnTheImageWhenCanvasExpands() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = true
        editor.canvasPadding = 0
        editor.selectedTool = .blur
        editor.handleDragEnd(start: CGPoint(x: 0.5, y: 0.5), end: CGPoint(x: 1.3, y: 1.4))

        let blur = try XCTUnwrap(editor.annotations.last)
        XCTAssertLessThanOrEqual(blur.rect.maxX, 1)
        XCTAssertLessThanOrEqual(blur.rect.maxY, 1)
        XCTAssertEqual(editor.annotationOverflow, .zero)
    }

    @MainActor
    func testCropHandlesTrimFromFullImageWithoutAnInitialEdit() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .crop
        let size = CGSize(width: 200, height: 100)
        XCTAssertFalse(editor.hasCropSelection)
        XCTAssertFalse(editor.hasUnsavedChanges)
        XCTAssertFalse(editor.canApplyCrop)

        let left = CGPoint(x: 0, y: 0.5)
        editor.handleDrag(start: left, current: CGPoint(x: 0.25, y: 0.6), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 100, y: 0, width: 300, height: 200))
        XCTAssertFalse(editor.canApplyCrop)
        editor.finishCancelledGesture()
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.handleDragEnd(start: left, end: CGPoint(x: -0.1, y: 0.5), displaySize: size)
        XCTAssertFalse(editor.hasCropSelection)
        editor.handleDragEnd(start: .zero, end: CGPoint(x: 0.25, y: 0.25), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 100, y: 50, width: 300, height: 150))
        XCTAssertTrue(editor.canApplyCrop)
        XCTAssertFalse(editor.canUndo)

        editor.handleDragEnd(start: CGPoint(x: 1, y: 0.5), end: CGPoint(x: 0.75, y: 0.5), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 100, y: 50, width: 200, height: 150))
        XCTAssertTrue(editor.applyCrop())
        XCTAssertTrue(editor.canUndo)
    }

    @MainActor
    func testCropInteriorDrawsThenMovesSelectionAndClearRestoresImageHandles() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .crop
        let size = CGSize(width: 400, height: 200)
        let center = CGPoint(x: 0.5, y: 0.5)
        editor.handleDragEnd(start: CGPoint(x: 0.25, y: 0.25), end: CGPoint(x: 0.75, y: 0.75), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 100, y: 50, width: 200, height: 100))
        editor.handleDragEnd(start: center, end: CGPoint(x: 0.75, y: 0.5), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 200, y: 50, width: 200, height: 100))

        editor.clearCropSelection()
        XCTAssertEqual(editor.cropInteraction(at: center, displaySize: size), .create)
        XCTAssertEqual(editor.cropInteraction(at: .zero, displaySize: size), .resize(.topLeft))
        XCTAssertFalse(editor.hasUnsavedChanges)
    }

    @MainActor
    func testCropKeyboardResizeStartsFromFullImageWithoutSelectAll() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .crop
        editor.adjustCropSelection(growingBy: CGSize(width: 1, height: 0))
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.adjustCropSelection(growingBy: CGSize(width: -1, height: 0))
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 0, y: 0, width: 399, height: 200))
        XCTAssertTrue(editor.canApplyCrop)
    }

    @MainActor
    func testCropDragAcrossMarginsSelectsFullWidthInEitherDirection() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .crop
        editor.canvasPadding = 0
        editor.expandsCanvasForAnnotations = false
        let size = CGSize(width: 200, height: 100)
        let left = CGPoint(x: -0.2, y: 0.25)
        let right = CGPoint(x: 1.2, y: 0.75)

        editor.handleDrag(start: left, current: CGPoint(x: 0.5, y: 0.5), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 0, y: 50, width: 200, height: 50))
        XCTAssertFalse(editor.canApplyCrop)
        editor.handleDragEnd(start: left, end: right, displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 0, y: 50, width: 400, height: 100))
        XCTAssertTrue(editor.canApplyCrop)

        editor.expandsCanvasForAnnotations = true
        editor.canvasPadding = 40
        editor.handleDragEnd(start: CGPoint(x: 1.2, y: 0.5), end: left, displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 0, y: 50, width: 400, height: 50))
        XCTAssertTrue(editor.applyCrop())
        let cropped = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(cropped.pixelsWide, 400)
        XCTAssertEqual(cropped.pixelsHigh, 50)
        // The crop is a view of the source, which keeps every pixel.
        let source = try XCTUnwrap(editor.originalImage?.representations.first)
        XCTAssertEqual(source.pixelsWide, 400)
        XCTAssertEqual(source.pixelsHigh, 200)
        XCTAssertEqual(editor.appliedCropPixelRect, CGRect(x: 0, y: 50, width: 400, height: 50))
    }

    @MainActor
    func testCropDragFromAboveWaitsForImageOverlapEvenWithShift() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .crop
        let start = CGPoint(x: 0.25, y: -0.2)
        let size = CGSize(width: 400, height: 200)

        editor.handleDragEnd(start: start, end: CGPoint(x: 0.5, y: -0.1), isAspectLocked: true, displaySize: size)
        XCTAssertFalse(editor.hasCropSelection)
        editor.handleDragEnd(start: start, end: CGPoint(x: 0.5, y: 0.25), isAspectLocked: true, displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 100, y: 0, width: 100, height: 100))

        // Grab the top handle just outside the image and return it to the edge.
        let handle = CGPoint(x: 0.375, y: -0.02)
        editor.handleDrag(start: handle, current: CGPoint(x: 0.375, y: 0.08), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 100, y: 20, width: 100, height: 80))
        editor.handleDragEnd(start: handle, end: CGPoint(x: 0.375, y: -0.1), displaySize: size)
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 100, y: 0, width: 100, height: 100))
    }

    @MainActor
    func testMarginOnlyCropDragPreservesOnePixelKeyboardSelection() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .crop
        editor.selectEntireImageForCrop()
        editor.adjustCropSelection(growingBy: CGSize(width: -399, height: -199))

        editor.handleDragEnd(start: CGPoint(x: -0.2, y: 0.25), end: CGPoint(x: -0.1, y: 0.75),
                             displaySize: CGSize(width: 400, height: 200))
        XCTAssertEqual(editor.cropSelectionPixelRect, CGRect(x: 0, y: 0, width: 1, height: 1))
        XCTAssertTrue(editor.canApplyCrop)
    }

    @MainActor
    func testDrawingCanStartInThePaddingWhenCanvasExpands() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.canvasPadding = 40
        editor.selectedTool = .rectangle
        let start = CGPoint(x: 1.02, y: 0.4)
        let end = CGPoint(x: 1.04, y: 0.6)

        editor.expandsCanvasForAnnotations = false
        editor.handleDragEnd(start: start, end: end)
        XCTAssertTrue(editor.annotations.isEmpty)

        editor.expandsCanvasForAnnotations = true
        editor.handleDragEnd(start: start, end: end)
        let rect = try XCTUnwrap(editor.annotations.last).rect.standardized
        XCTAssertEqual(rect.minX, start.x, accuracy: 0.0001)
        XCTAssertEqual(rect.maxX, end.x, accuracy: 0.0001)
        // Already inside the padding, so the canvas does not grow beyond it.
        XCTAssertEqual(try XCTUnwrap(editor.renderFinalImage()).pixelsWide, 480)
    }

    @MainActor
    func testArrowDrawnPastTheTopGrowsOnlyTheTopAndStaysAlignedWithTheScreenshot() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = true
        editor.canvasPadding = 0
        editor.backgroundStyle = .transparent
        editor.selectedTool = .arrow
        editor.handleDragEnd(start: CGPoint(x: 0.5, y: 0.5), end: CGPoint(x: 0.5, y: -0.3))

        let overflow = editor.annotationOverflow
        XCTAssertGreaterThan(overflow.top, 60)
        XCTAssertEqual(overflow.bottom, 0)
        XCTAssertEqual(overflow.left, 0)
        XCTAssertEqual(overflow.right, 0)

        let output = try XCTUnwrap(editor.renderFinalImage())
        let top = Int(overflow.top)
        XCTAssertEqual(output.pixelsWide, 400)
        XCTAssertEqual(output.pixelsHigh, 200 + top)
        // The screenshot sits below the new space, and the shaft starts at its middle row.
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 100, y: top + 1)).alphaComponent, 0.99)
        XCTAssertLessThan(try XCTUnwrap(output.colorAt(x: 100, y: top - 2)).alphaComponent, 0.01)
        XCTAssertLessThan(try XCTUnwrap(output.colorAt(x: 200, y: top + 95)).greenComponent, 0.5)
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 200, y: top + 110)).greenComponent, 0.9)
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 200, y: top - 30)).alphaComponent, 0.5)
    }

    @MainActor
    func testPointerOutlineAtTheTopEdgeGrowsTheCanvasWithoutAShadow() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = true
        editor.canvasPadding = 0
        var pointer = PointerAppearance()
        pointer.strokeWidth = 20
        pointer.shadow.enabled = false
        var annotation = ScreenshotAnnotation(tool: .pointer, rect: CGRect(x: 0.4, y: 0, width: 50.0 / 400, height: 50.0 / 200),
                                              color: .red, lineWidth: 4, text: "", points: [])
        annotation.pointer = pointer
        editor.annotations = [annotation]

        XCTAssertLessThan(editor.annotationPixelBounds(annotation).minY, 0)
        XCTAssertGreaterThan(editor.annotationOverflow.top, 0)
    }

    @MainActor
    func testTogglingCanvasExpansionAfterSavingMarksAnnotatedScreenshotDirty() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = true
        editor.selectedTool = .rectangle
        editor.handleDragEnd(start: CGPoint(x: 0.2, y: 0.2), end: CGPoint(x: 0.4, y: 0.4))
        editor.markSaved()
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.expandsCanvasForAnnotations = false
        XCTAssertTrue(editor.hasUnsavedChanges)
        editor.expandsCanvasForAnnotations = true
        XCTAssertFalse(editor.hasUnsavedChanges)
    }

    // MARK: - Editable crop

    @MainActor
    func testAppliedCropMapsSourcePointsIntoTheFrameAndWideningKeepsMarksEditable() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 600)
        defer { cleanup() }
        editor.canvasPadding = 0
        editor.exportFramePreset = .original
        editor.annotations = [ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 160.0 / 800, y: 90.0 / 600, width: 40.0 / 800, height: 40.0 / 600),
                                                   color: .red, lineWidth: 4, text: "", points: [])]

        XCTAssertTrue(applyCrop(editor, to: CGRect(x: 100, y: 50, width: 400, height: 200), sourceSize: CGSize(width: 800, height: 600)))
        XCTAssertEqual(editor.appliedCropPixelRect, CGRect(x: 100, y: 50, width: 400, height: 200))
        XCTAssertEqual(framePoint(of: CGPoint(x: 160, y: 90), in: editor, sourceSize: CGSize(width: 800, height: 600)), CGPoint(x: 60, y: 40))
        XCTAssertEqual(sourcePixelSize(of: editor), CGSize(width: 800, height: 600))
        var output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(output.pixelsWide, 400)
        XCTAssertEqual(output.pixelsHigh, 200)
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 61, y: 60)?.usingColorSpace(.deviceRGB)).redComponent, 0.8)
        XCTAssertLessThan(try XCTUnwrap(output.colorAt(x: 61, y: 60)?.usingColorSpace(.deviceRGB)).greenComponent, 0.5)

        // Move the still-editable mark by (+20, +10) source pixels, then reframe wider.
        editor.annotations[0].rect = editor.annotations[0].rect.offsetBy(dx: 20.0 / 800, dy: 10.0 / 600)
        XCTAssertTrue(applyCrop(editor, to: CGRect(x: 40, y: 20, width: 600, height: 300), sourceSize: CGSize(width: 800, height: 600)))
        XCTAssertEqual(framePoint(of: CGPoint(x: 180, y: 100), in: editor, sourceSize: CGSize(width: 800, height: 600)), CGPoint(x: 140, y: 80))
        output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(output.pixelsWide, 600)
        XCTAssertEqual(output.pixelsHigh, 300)
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 141, y: 100)?.usingColorSpace(.deviceRGB)).redComponent, 0.8)
        XCTAssertLessThan(try XCTUnwrap(output.colorAt(x: 141, y: 100)?.usingColorSpace(.deviceRGB)).greenComponent, 0.5)
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 121, y: 90)?.usingColorSpace(.deviceRGB)).greenComponent, 0.9)
        XCTAssertEqual(editor.annotations.count, 1)
    }

    @MainActor
    func testCropAppliesAndMarkEditsShareOneChronologicalHistory() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 600)
        defer { cleanup() }
        let size = CGSize(width: 800, height: 600)
        let first = CGRect(x: 100, y: 50, width: 400, height: 200)
        let second = CGRect(x: 40, y: 20, width: 600, height: 300)
        editor.annotations = [
            ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.1, y: 0.1, width: 0.2, height: 0.2),
                                 color: .red, lineWidth: 4, text: "", points: []),
            ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.3, y: 0.2, width: 0.2, height: 0.1),
                                 color: .blue, lineWidth: 4, text: "", points: [])
        ]

        XCTAssertTrue(applyCrop(editor, to: first, sourceSize: size))
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedShapeLineWidth(8))
        editor.selectedAnnotationIndex = 1
        XCTAssertTrue(editor.updateSelectedShapeLineWidth(10))
        XCTAssertTrue(applyCrop(editor, to: second, sourceSize: size))

        func assertState(_ crop: CGRect?, _ widths: [CGFloat], line: UInt = #line) {
            XCTAssertEqual(editor.appliedCropPixelRect, crop, line: line)
            XCTAssertEqual(editor.annotations.map(\.lineWidth), widths, line: line)
            XCTAssertEqual(sourcePixelSize(of: editor), size, line: line)
        }

        assertState(second, [8, 10])
        editor.undo(); assertState(first, [8, 10])
        editor.undo(); assertState(first, [8, 4])
        editor.undo(); assertState(first, [4, 4])
        editor.undo(); assertState(nil, [4, 4])
        XCTAssertFalse(editor.canUndo)

        editor.redo(); assertState(first, [4, 4])
        editor.redo(); assertState(first, [8, 4])
        editor.redo(); assertState(first, [8, 10])
        editor.redo(); assertState(second, [8, 10])
        XCTAssertFalse(editor.canRedo)

        editor.undo()
        XCTAssertTrue(editor.canRedo)
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedShapeLineWidth(12))
        XCTAssertFalse(editor.canRedo)
        assertState(first, [12, 10])
    }

    @MainActor
    func testUnchangedApplyOrOpeningCropMakesNoHistoryAndKeepsRedo() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 600)
        defer { cleanup() }
        let size = CGSize(width: 800, height: 600)
        let crop = CGRect(x: 100, y: 50, width: 400, height: 200)
        editor.annotations = [ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.2, y: 0.2, width: 0.2, height: 0.2),
                                                   color: .red, lineWidth: 4, text: "", points: [])]
        XCTAssertTrue(applyCrop(editor, to: crop, sourceSize: size))
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedShapeLineWidth(8))
        editor.undo()
        XCTAssertTrue(editor.canRedo)

        // Opening Crop preselects the applied frame, so Apply has nothing to change.
        editor.selectedTool = .crop
        XCTAssertFalse(editor.hasCropDraftChanges)
        XCTAssertFalse(editor.applyCrop())
        editor.selectedTool = .move
        XCTAssertFalse(applyCrop(editor, to: crop, sourceSize: size))
        editor.selectedTool = .move
        XCTAssertEqual(editor.appliedCropPixelRect, crop)
        XCTAssertTrue(editor.canRedo)

        editor.undo()
        XCTAssertNil(editor.appliedCropPixelRect)
        XCTAssertFalse(editor.canUndo)
        editor.redo()
        editor.redo()
        XCTAssertEqual(editor.appliedCropPixelRect, crop)
        XCTAssertEqual(editor.annotations.first?.lineWidth, 8)
    }

    @MainActor
    func testSelectAllThenApplyRemovesTheCropInOneUndoStep() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let crop = CGRect(x: 100, y: 50, width: 200, height: 100)
        XCTAssertTrue(applyCrop(editor, to: crop, sourceSize: CGSize(width: 400, height: 200)))

        editor.selectedTool = .crop
        editor.selectEntireImageForCrop()
        XCTAssertTrue(editor.applyCrop())
        XCTAssertNil(editor.appliedCropPixelRect)
        let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(output.pixelsWide, 400)
        XCTAssertEqual(output.pixelsHigh, 200)

        editor.undo()
        XCTAssertEqual(editor.appliedCropPixelRect, crop)
        editor.undo()
        XCTAssertNil(editor.appliedCropPixelRect)
        XCTAssertFalse(editor.canUndo)
    }

    @MainActor
    func testMarksOutsideTheCropAreHiddenNotDeleted() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.canvasPadding = 0
        editor.exportFramePreset = .original
        let outside = ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.6, y: 0.2, width: 0.2, height: 0.4),
                                           color: .red, lineWidth: 4, text: "", points: [])
        let inside = ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.1, y: 0.1, width: 0.2, height: 0.2),
                                          color: .blue, lineWidth: 4, text: "", points: [])
        editor.annotations = [outside, inside]
        XCTAssertTrue(applyCrop(editor, to: CGRect(x: 0, y: 0, width: 200, height: 200), sourceSize: CGSize(width: 400, height: 200)))

        XCTAssertTrue(editor.isAnnotationHidden(editor.annotations[0]))
        XCTAssertFalse(editor.isAnnotationHidden(editor.annotations[1]))
        XCTAssertEqual(editor.previewAnnotationsInDrawOrder.count, 1)
        XCTAssertNil(editor.annotationIndex(at: CGPoint(x: 0.6, y: 0.4)))
        editor.selectedAnnotationIndex = 0
        XCTAssertNil(editor.editableSelectionIndex)
        XCTAssertFalse(editor.deleteSelectedAnnotation())
        XCTAssertEqual(editor.annotations.count, 2)

        // Crop mode shows the whole source, including marks outside the applied frame.
        editor.selectedTool = .crop
        XCTAssertEqual(editor.previewAnnotationsInDrawOrder.count, 2)
        editor.selectedTool = .move

        editor.selectedAnnotationIndex = 1
        XCTAssertTrue(editor.deleteSelectedAnnotation())
        XCTAssertEqual(editor.annotations.count, 1)

        editor.selectedTool = .crop
        editor.selectEntireImageForCrop()
        XCTAssertTrue(editor.applyCrop())
        XCTAssertEqual(editor.annotations.count, 1)
        XCTAssertFalse(editor.isAnnotationHidden(editor.annotations[0]))
        XCTAssertEqual(editor.previewAnnotationsInDrawOrder.count, 1)
        let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertGreaterThan(try XCTUnwrap(output.colorAt(x: 241, y: 80)?.usingColorSpace(.deviceRGB)).redComponent, 0.8)
        XCTAssertLessThan(try XCTUnwrap(output.colorAt(x: 241, y: 80)?.usingColorSpace(.deviceRGB)).greenComponent, 0.5)
    }

    @MainActor
    func testCropOutputSizeIncludesPaddingAndScaleAndOverridesCanvasExpansion() throws {
        let (editor, cleanup) = try makeEditor(width: 800, height: 600)
        defer { cleanup() }
        editor.exportFramePreset = .original
        editor.canvasPadding = 20
        editor.saveScale = 50
        editor.expandsCanvasForAnnotations = true
        editor.annotations = [ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.2, y: 0.2, width: 0.2, height: 0.2),
                                                   color: .red, lineWidth: 4, text: "", points: [])]
        XCTAssertTrue(applyCrop(editor, to: CGRect(x: 100, y: 50, width: 400, height: 200), sourceSize: CGSize(width: 800, height: 600)))

        XCTAssertEqual(editor.outputResolutionText, "220 × 120 px")
        XCTAssertTrue(editor.expandsCanvasForAnnotations)
        XCTAssertFalse(editor.effectiveExpandsCanvasForAnnotations)
        let output = try XCTUnwrap(editor.renderFinalImage())
        XCTAssertEqual(output.pixelsWide, 440)
        XCTAssertEqual(output.pixelsHigh, 240)

        editor.clearAnnotations()
        XCTAssertTrue(editor.annotations.isEmpty)
        XCTAssertEqual(editor.appliedCropPixelRect, CGRect(x: 100, y: 50, width: 400, height: 200))
        editor.undo()
        XCTAssertEqual(editor.annotations.count, 1)
        XCTAssertEqual(editor.appliedCropPixelRect, CGRect(x: 100, y: 50, width: 400, height: 200))
    }

    /// Applies a crop given in source pixels with the keyboard path, starting from the whole image.
    @MainActor
    private func applyCrop(_ editor: ScreenshotEditorViewModel, to rect: CGRect, sourceSize: CGSize) -> Bool {
        editor.selectedTool = .crop
        editor.selectEntireImageForCrop()
        editor.adjustCropSelection(growingBy: CGSize(width: rect.width - sourceSize.width,
                                                     height: rect.height - sourceSize.height))
        editor.adjustCropSelection(movingBy: CGSize(width: rect.minX, height: rect.minY))
        let applied = editor.applyCrop()
        editor.selectedTool = .move
        return applied
    }

    @MainActor
    private func sourcePixelSize(of editor: ScreenshotEditorViewModel) -> CGSize? {
        editor.originalImage?.cgImage(forProposedRect: nil, context: nil, hints: nil)
            .map { CGSize(width: $0.width, height: $0.height) }
    }

    /// Where a source pixel lands in the applied frame.
    @MainActor
    private func framePoint(of sourcePoint: CGPoint, in editor: ScreenshotEditorViewModel, sourceSize: CGSize) -> CGPoint {
        let frame = editor.visibleNormalizedRect
        return CGPoint(x: ((sourcePoint.x / sourceSize.width - frame.minX) * sourceSize.width).rounded(),
                       y: ((sourcePoint.y / sourceSize.height - frame.minY) * sourceSize.height).rounded())
    }

    // MARK: - Helpers

    @MainActor
    private func makeEditor(width: Int = 400, height: Int = 200) throws -> (ScreenshotEditorViewModel, () -> Void) {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent("ScreenshotEditorViewModelTests-\(UUID().uuidString).png")
        let context = try XCTUnwrap(CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
            space: XCTUnwrap(CGColorSpace(name: CGColorSpace.sRGB)),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        context.setFillColor(CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        let bitmap = try NSBitmapImageRep(cgImage: XCTUnwrap(context.makeImage()))
        try XCTUnwrap(bitmap.representation(using: .png, properties: [:])).write(to: url)
        let editor = ScreenshotEditorViewModel(url: url)
        XCTAssertNotNil(editor.originalImage)
        return (editor, { try? FileManager.default.removeItem(at: url) })
    }
}
