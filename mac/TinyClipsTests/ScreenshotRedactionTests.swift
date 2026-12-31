import AppKit
import Combine
import ImageIO
import XCTest
@testable import TinyClips

final class ScreenshotRedactionTests: XCTestCase {
    private let barWidth = 20

    @MainActor
    func testImageInputOrientsJPEGAndOnlyAcceptsTIFFOnTheClipboard() async throws {
        let source = try makeColorQuadrants(width: 80, height: 40)
        let data = NSMutableData()
        let destination = try XCTUnwrap(CGImageDestinationCreateWithData(data, "public.jpeg" as CFString, 1, nil))
        CGImageDestinationAddImage(destination, source, [kCGImagePropertyOrientation: 6] as CFDictionary)
        XCTAssertTrue(CGImageDestinationFinalize(destination))
        let oriented = try ScreenshotReplacement.decode(data: data as Data).image
        XCTAssertEqual(oriented.width, 40)
        XCTAssertEqual(oriented.height, 80)
        let first = try XCTUnwrap(NSBitmapImageRep(cgImage: oriented).colorAt(x: 8, y: 8)?.usingColorSpace(.sRGB))
        XCTAssertGreaterThan(first.blueComponent, 0.9)
        XCTAssertLessThan(first.redComponent, 0.1)
        let bitmap = try NSBitmapImageRep(cgImage: makeBars(width: 20, height: 10) { x, _ in x < 10 ? 0 : 1 })
        let tiff = try XCTUnwrap(bitmap.representation(using: .tiff, properties: [:]))
        XCTAssertThrowsError(try ScreenshotReplacement.decode(data: tiff))
        let pixels = try await ScreenshotImageInput.clipboardPixels { $0 == .tiff ? tiff : nil }
        XCTAssertEqual(NSBitmapImageRep(cgImage: pixels).colorAt(x: 4, y: 4)?.alphaComponent, 0)
        do {
            _ = try await ScreenshotImageInput.clipboardPixels { _ in nil }
            XCTFail("The absence of an image must be reported separately")
        } catch ScreenshotImageInput.Failure.emptyClipboard {}
        do {
            _ = try await ScreenshotImageInput.clipboardPixels { _ in Data([1, 2, 3]) }
            XCTFail("Malformed clipboard data must not become an annotation")
        } catch ScreenshotReplacementError.unsupported {}
        XCTAssertThrowsError(try ScreenshotReplacement.validate(width: 16_385, height: 1))
        XCTAssertThrowsError(try ScreenshotReplacement.validate(width: 8_000, height: 4_001))
    }

    @MainActor
    func testRotatedImageCastsCanvasAxisShadowFromClippedAlphaAndExpandsOnlyWhenAllowed() throws {
        let (editor, cleanup) = try makeEditor(source: makeBars(width: 200, height: 200) { _, _ in 0 })
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = true
        editor.placeImageAnnotation(try makeBars(width: 80, height: 40, barWidth: 100) { x, _ in x < 40 ? 1 : 0 })
        editor.updateSelectedAnnotationRotationDegrees(90)
        editor.imageAppearanceForInspector = .init(cornerRadius: 100,
            dropShadow: .init(enabled: true, blur: 0, opacity: 0.5, offsetX: 52, offsetY: 15))
        let result = try XCTUnwrap(editor.renderFinalImage())
        func alpha(_ x: Int, _ y: Int) throws -> CGFloat { try XCTUnwrap(result.colorAt(x: x, y: y)).alphaComponent }
        XCTAssertEqual(try alpha(100, 80), 1, accuracy: 0.01)
        XCTAssertEqual(try alpha(82, 62), 0, accuracy: 0.01)
        XCTAssertEqual(try alpha(100, 120), 0, accuracy: 0.01)
        XCTAssertEqual(try alpha(152, 95), 0.5, accuracy: 0.02)
        XCTAssertEqual(try alpha(134, 77), 0, accuracy: 0.01)
        XCTAssertEqual(try alpha(152, 135), 0, accuracy: 0.01)
        editor.imageAppearanceForInspector.opacity = 0.6
        let faded = try XCTUnwrap(editor.renderFinalImage())
        XCTAssertEqual(try XCTUnwrap(faded.colorAt(x: 100, y: 80)).alphaComponent, 0.6, accuracy: 0.02)
        XCTAssertEqual(try XCTUnwrap(faded.colorAt(x: 152, y: 95)).alphaComponent, 0.3, accuracy: 0.02)
        editor.annotations[0].rect.origin.x += 0.3
        editor.imageAppearanceForInspector.dropShadow.blur = 4
        XCTAssertEqual(editor.annotationPixelBounds(editor.annotations[0]).maxX, 238, accuracy: 0.001)
        XCTAssertGreaterThan(try XCTUnwrap(editor.renderFinalImage()).pixelsWide, 200)
        XCTAssertEqual(editor.renderFinalImage(includesExportDecorations: false)?.pixelsWide, 200)
        editor.expandsCanvasForAnnotations = false
        XCTAssertEqual(editor.renderFinalImage()?.pixelsWide, 200)
        editor.annotations[0].imagePixels = nil
        XCTAssertNil(editor.renderFinalImage())
    }

    @MainActor
    func testImageCopyAndSaveRespectSolidRedactionsAndLensBaseSampling() throws {
        let (editor, cleanup) = try makeEditor(source: makeBars(width: 200, height: 100, barWidth: 300))
        defer { cleanup() }
        editor.saveScale = 100
        editor.saveFormat = .png
        let mask = ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.35, y: 0.35, width: 0.1, height: 0.1),
                                        color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: true)
        editor.annotations = [mask]
        editor.placeImageAnnotation(try makeColorQuadrants(width: 80, height: 40))
        XCTAssertEqual(editor.previewAnnotationsInDrawOrder.map(\.tool), [.image, .blur])
        let bitmap = try XCTUnwrap(editor.renderFinalImage())
        let image = NSImage(size: bitmap.size)
        image.addRepresentation(bitmap)
        let clipboard = try XCTUnwrap(SaveService.clipboardRepresentations(for: image))
        let copied = try XCTUnwrap(NSBitmapImageRep(data: clipboard.pngData))
        let output = try XCTUnwrap(editor.save(to: editor.sourceURL))
        let saved = try XCTUnwrap(NSBitmapImageRep(data: Data(contentsOf: output)))
        for result in [bitmap, copied, saved] {
            XCTAssertLessThan(try luminance(result, x: 80, y: 40), 0.01)
            XCTAssertGreaterThan(try luminance(result, x: 120, y: 40), 0.6)
            let lower = try XCTUnwrap(result.colorAt(x: 80, y: 60)?.usingColorSpace(.sRGB))
            XCTAssertGreaterThan(lower.blueComponent, 0.9)
        }
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 40)
        editor.placeLens(at: CGPoint(x: 0.6, y: 0.4))
        XCTAssertEqual(editor.annotations.last?.tool, .magnify)
        let lensed = try XCTUnwrap(editor.renderFinalImage())
        // Lenses sit below other marks, so the image still covers the lens center.
        XCTAssertGreaterThan(try luminance(lensed, x: 120, y: 40), 0.6)
        // Above the image, the lens magnifies the black source beneath the image, not its green pixels.
        XCTAssertLessThan(try luminance(lensed, x: 120, y: 24), 0.01)
    }

    // MARK: - Levels

    func testLevelsGrowStrongerAndFollowDensityAndTextSize() {
        let line = CGSize(width: 300, height: 30)
        let cells = RedactionBlurPreset.allCases.map { $0.cellSize(forRegion: line, pixelDensity: 1) }
        XCTAssertEqual(cells, cells.sorted())
        XCTAssertEqual(Set(cells).count, 3)

        XCTAssertEqual(RedactionBlurPreset.medium.cellSize(forRegion: line, pixelDensity: 2), 10)
        XCTAssertGreaterThan(
            RedactionBlurPreset.medium.cellSize(forRegion: CGSize(width: 800, height: 100), pixelDensity: 2),
            RedactionBlurPreset.medium.cellSize(forRegion: line, pixelDensity: 2)
        )
        // A huge selection stays capped instead of collapsing into one flat color.
        XCTAssertEqual(RedactionBlurPreset.heavy.cellSize(forRegion: CGSize(width: 4000, height: 4000), pixelDensity: 2), 40)
    }

    func testStrengthRoundTripsThroughTheAnnotation() {
        var annotation = ScreenshotAnnotation(tool: .blur, rect: .zero, color: .black, lineWidth: 0, text: "", points: [])
        XCTAssertEqual(annotation.redactionStrength, .medium)
        annotation.redactionStrength = .heavy
        XCTAssertEqual(annotation.redactionBlurPreset, .heavy)
        XCTAssertFalse(annotation.isOpaqueRedaction)
        annotation.redactionStrength = .solid
        XCTAssertTrue(annotation.isOpaqueRedaction)
        XCTAssertEqual(annotation.redactionStrength, .solid)
        annotation.redactionStrength = .light
        XCTAssertFalse(annotation.isOpaqueRedaction)
        XCTAssertEqual(annotation.redactionBlurPreset, .light)
    }

    // MARK: - Renderer

    func testEachLevelRemovesMoreOfTheSourceDetail() throws {
        let source = try makeBars(width: 400, height: 200)
        let rect = CGRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5)
        // Edge clamping preserves broad color changes; measure repeating detail inside the patch.
        let inset = 40
        let sourceSpread = try luminanceSpread(
            of: XCTUnwrap(source.cropping(to: CGRect(x: 100, y: 50, width: 200, height: 100))),
            inset: inset
        )

        let spreads = try RedactionBlurPreset.allCases.map { preset -> CGFloat in
            let patch = try XCTUnwrap(ScreenshotRedactionRenderer.patch(normalizedRect: rect, source: source, preset: preset))
            XCTAssertEqual(patch.image.width, 200)
            XCTAssertEqual(patch.image.height, 100)
            return try luminanceSpread(of: patch.image, inset: inset)
        }

        XCTAssertLessThan(spreads[0], sourceSpread * 0.95, "Light must visibly soften the source")
        XCTAssertLessThan(spreads[1], spreads[0] * 0.8)
        XCTAssertLessThan(spreads[2], spreads[1] * 0.8)
        XCTAssertLessThan(spreads[2], 0.05)
    }

    func testMediumRemovesDetailAtTextScale() throws {
        let source = try makeBars(width: 400, height: 200, barWidth: 3)
        let patch = try XCTUnwrap(ScreenshotRedactionRenderer.patch(
            normalizedRect: CGRect(x: 0, y: 0, width: 1, height: 1),
            source: source,
            preset: .medium
        ))
        XCTAssertLessThan(try luminanceSpread(of: patch.image, inset: 40), 0.02)
    }

    func testPatchCoversWholePixelsInsideTheImage() throws {
        let source = try makeBars(width: 400, height: 200)
        let patch = try XCTUnwrap(ScreenshotRedactionRenderer.patch(
            normalizedRect: CGRect(x: 0.9001, y: 0.4501, width: 0.5, height: 0.1),
            source: source,
            preset: .light
        ))
        XCTAssertEqual(patch.image.width, 40)
        XCTAssertEqual(patch.image.height, 21)
        XCTAssertEqual(patch.normalizedRect.minX, 0.9, accuracy: 0.0001)
        XCTAssertEqual(patch.normalizedRect.maxX, 1, accuracy: 0.0001)
        XCTAssertEqual(patch.normalizedRect.minY, 0.45, accuracy: 0.0001)

        XCTAssertNil(ScreenshotRedactionRenderer.patch(normalizedRect: CGRect(x: 2, y: 2, width: 0.1, height: 0.1), source: source, preset: .light))
    }

    func testPatchIsOpaqueOverTransparentPixels() throws {
        let source = try makeBars(width: 200, height: 100, alpha: { x, _ in x < 100 ? 0 : 1 })
        let patch = try XCTUnwrap(ScreenshotRedactionRenderer.patch(
            normalizedRect: CGRect(x: 0, y: 0, width: 1, height: 1),
            source: source,
            preset: .medium
        ))
        let bitmap = NSBitmapImageRep(cgImage: patch.image)
        for x in stride(from: 0, to: 200, by: 25) {
            let color = try XCTUnwrap(bitmap.colorAt(x: x, y: 50))
            XCTAssertEqual(color.alphaComponent, 1, accuracy: 0.001, "x=\(x)")
        }
    }

    func testPixelatedPatchIsMadeOfFlatBlocks() throws {
        let source = try makeBars(width: 400, height: 200)
        let patch = try XCTUnwrap(ScreenshotRedactionRenderer.patch(
            normalizedRect: CGRect(x: 0, y: 0, width: 1, height: 1),
            source: source,
            preset: .heavy,
            isPixelated: true
        ))
        // 20 px cells across 400 px: every pixel in a block matches, so steps only occur between blocks.
        let bitmap = NSBitmapImageRep(cgImage: patch.image)
        var steps = 0
        for x in 1..<bitmap.pixelsWide {
            let current = try luminance(bitmap, x: x, y: 20)
            let previous = try luminance(bitmap, x: x - 1, y: 20)
            if abs(current - previous) > 0.01 { steps += 1 }
        }
        XCTAssertGreaterThan(steps, 0)
        XCTAssertLessThanOrEqual(steps, 19)
    }

    // MARK: - Editor and export

    @MainActor
    func testApplyCropKeepsBottomRightImageRegion() throws {
        let (editor, cleanup) = try makeEditor(source: makeColorQuadrants(width: 20, height: 12))
        defer { cleanup() }

        let source = try XCTUnwrap(
            editor.originalImage?.cgImage(forProposedRect: nil, context: nil, hints: nil)
        )
        let bottomRight = CGRect(x: 10, y: 6, width: 10, height: 6)
        let expected = try XCTUnwrap(source.cropping(to: bottomRight))

        editor.selectedTool = .crop
        editor.handleDrag(
            start: CGPoint(x: 0.5, y: 0.5),
            current: CGPoint(x: 1, y: 1),
            displaySize: CGSize(width: 20, height: 12)
        )
        editor.handleDragEnd(
            start: CGPoint(x: 0.5, y: 0.5),
            end: CGPoint(x: 1, y: 1),
            displaySize: CGSize(width: 20, height: 12)
        )

        XCTAssertTrue(editor.applyCrop())
        let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(output.pixelsWide, expected.width)
        XCTAssertEqual(output.pixelsHigh, expected.height)
        // The source keeps every pixel, so the crop can be widened or undone later.
        let unchanged = try XCTUnwrap(
            editor.originalImage?.cgImage(forProposedRect: nil, context: nil, hints: nil)
        )
        XCTAssertEqual(unchanged.width, 20)
        XCTAssertEqual(unchanged.height, 12)

        let expectedBitmap = NSBitmapImageRep(cgImage: expected)
        let expectedColor = try XCTUnwrap(expectedBitmap.colorAt(x: 5, y: 3)?.usingColorSpace(.sRGB))
        let actualColor = try XCTUnwrap(output.colorAt(x: 5, y: 3)?.usingColorSpace(.sRGB))
        XCTAssertEqual(actualColor.redComponent, expectedColor.redComponent, accuracy: 0.05)
        XCTAssertEqual(actualColor.greenComponent, expectedColor.greenComponent, accuracy: 0.05)
        XCTAssertEqual(actualColor.blueComponent, expectedColor.blueComponent, accuracy: 0.05)
    }

    @MainActor
    func testExportBlursOnlyTheRedactedAreaAndMatchesThePreviewPixels() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        var annotation = ScreenshotAnnotation(
            tool: .blur,
            rect: CGRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5),
            color: .black, lineWidth: 0, text: "", points: []
        )
        annotation.redactionBlurPreset = .heavy
        editor.annotations = [annotation]

        let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(output.pixelsWide, 400)
        XCTAssertEqual(output.pixelsHigh, 200)

        var inside: [CGFloat] = []
        var outside: [CGFloat] = []
        for x in 140..<260 {
            inside.append(try luminance(output, x: x, y: 100))
            outside.append(try luminance(output, x: x, y: 20))
        }
        XCTAssertLessThan(spread(inside), 0.05)
        XCTAssertGreaterThan(spread(outside), 0.9, "Pixels outside the redaction stay sharp")

        let patch = try XCTUnwrap(editor.redactionPatch(for: annotation))
        let preview = NSBitmapImageRep(cgImage: patch.image)
        XCTAssertEqual(
            try luminance(preview, x: 100, y: 50),
            try luminance(output, x: 200, y: 100),
            accuracy: 0.05
        )
    }

    @MainActor
    func testOffCenterRedactionUsesTheMatchingSourceRows() throws {
        let context = try XCTUnwrap(CGContext(
            data: nil, width: 400, height: 200, bitsPerComponent: 8, bytesPerRow: 0,
            space: XCTUnwrap(CGColorSpace(name: CGColorSpace.sRGB)),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        context.setFillColor(NSColor.blue.cgColor)
        context.fill(CGRect(x: 0, y: 0, width: 400, height: 100))
        context.setFillColor(NSColor.red.cgColor)
        context.fill(CGRect(x: 0, y: 100, width: 400, height: 100))
        let (editor, cleanup) = try makeEditor(source: XCTUnwrap(context.makeImage()))
        defer { cleanup() }
        let annotation = ScreenshotAnnotation(
            tool: .blur,
            rect: CGRect(x: 0.25, y: 0.1, width: 0.5, height: 0.3),
            color: .black, lineWidth: 0, text: "", points: []
        )
        editor.annotations = [annotation]

        let patch = try XCTUnwrap(editor.redactionPatch(for: annotation))
        let preview = NSBitmapImageRep(cgImage: patch.image)
        let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        for (bitmap, x, y) in [(preview, 100, 30), (output, 200, 50)] {
            let color = try XCTUnwrap(bitmap.colorAt(x: x, y: y)?.usingColorSpace(.sRGB))
            XCTAssertGreaterThan(color.redComponent, 0.95)
            XCTAssertLessThan(color.blueComponent, 0.05)
        }
        let untouched = try XCTUnwrap(output.colorAt(x: 200, y: 150)?.usingColorSpace(.sRGB))
        XCTAssertGreaterThan(untouched.blueComponent, 0.95)
        XCTAssertLessThan(untouched.redComponent, 0.05)
    }

    @MainActor
    func testPhraseBatchHidesLensOnlyForReviewAndProtectsPreviewCopyAndSave() async throws {
        let source = try makeColorQuadrants(width: 200, height: 100)
        let (editor, cleanup) = try makeEditor(source: source, scaleFactor: 2)
        defer { cleanup() }
        editor.expandsCanvasForAnnotations = false
        editor.saveScale = 100
        editor.saveFormat = .png
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.45, y: 0.25))
        let lens = try XCTUnwrap(editor.annotations.first)
        _ = try XCTUnwrap(editor.lensPreview(for: lens))
        let matches = [CGRect(x: 0.48, y: 0.23, width: 0.015, height: 0.04),
                       CGRect(x: 0.75, y: 0.20, width: 0.10, height: 0.10),
                       CGRect(x: 0.75, y: 0.70, width: 0.10, height: 0.10)]
            .map { SensitiveTextSuggestion(kind: .phrase, text: "Ann Lee", rect: $0) }
        editor.selectedTool = .blur
        editor.setRedactionPhrase("Ann Lee")
        let finished = expectation(description: "Phrase scanned")
        let observer = editor.$isFindingSensitiveText.dropFirst().filter { !$0 }.prefix(1)
            .sink { _ in finished.fulfill() }
        editor.findSensitiveText(recognize: { image in
            let scanned = NSBitmapImageRep(cgImage: image)
            let color = try XCTUnwrap(scanned.colorAt(x: 105, y: 25)?.usingColorSpace(.sRGB))
            XCTAssertGreaterThan(color.greenComponent, 0.9)
            return matches
        })
        await fulfillment(of: [finished], timeout: 2)
        withExtendedLifetime(observer) {}
        XCTAssertTrue(editor.previewAnnotationsInDrawOrder.isEmpty)
        XCTAssertEqual(editor.approvedSensitiveTextCount, 0)
        editor.approveSensitiveText(matches[0].id)
        editor.dismissSensitiveText(matches[1].id)
        editor.approveSensitiveText(matches[2].id)
        editor.applyApprovedSensitiveText()
        XCTAssertNil(editor.redactionPhrase)
        XCTAssertFalse(editor.hidesLensesForReview)
        XCTAssertEqual(editor.annotations.count, 3)
        XCTAssertTrue(editor.annotations.dropFirst().allSatisfy { $0.isOpaqueRedaction && $0.text.isEmpty })
        let preview = try XCTUnwrap(editor.lensPreview(for: lens))
        XCTAssertLessThan(try luminance(NSBitmapImageRep(cgImage: preview), x: preview.width / 2 + 15, y: preview.height / 2), 0.01)
        editor.undo()
        XCTAssertEqual(editor.annotations.map(\.id), [lens.id])
        editor.redo()
        XCTAssertEqual(editor.annotations.count, 3)

        let bitmap = try XCTUnwrap(editor.renderFinalImage())
        let image = NSImage(size: bitmap.size)
        image.addRepresentation(bitmap)
        let clipboard = try XCTUnwrap(SaveService.clipboardRepresentations(for: image))
        let copied = try XCTUnwrap(NSBitmapImageRep(data: clipboard.pngData))
        let output = try XCTUnwrap(editor.save(to: editor.sourceURL))
        let saved = try XCTUnwrap(NSBitmapImageRep(data: Data(contentsOf: output)))
        for result in [bitmap, copied, saved] {
            // (105, 25) is outside the first mask, inside its magnified copy.
            for (x, y) in [(97, 25), (105, 25), (160, 75)] {
                XCTAssertLessThan(try luminance(result, x: x, y: y), 0.01)
                XCTAssertEqual(result.colorAt(x: x, y: y)?.alphaComponent, 1)
            }
            XCTAssertGreaterThan(try luminance(result, x: 160, y: 25), 0.5)
        }
    }

    @MainActor
    func testLensMasksBeforeMagnifyingInPreviewExportAndCrop() throws {
        let source = try makeColorQuadrants(width: 200, height: 100)
        let (editor, cleanup) = try makeEditor(source: source)
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.45, y: 0.25))
        let lens = try XCTUnwrap(editor.annotations.first)
        let magnified = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        // The top-left red quadrant now extends into the green quadrant.
        let color = try XCTUnwrap(magnified.colorAt(x: 105, y: 25)?.usingColorSpace(.sRGB))
        XCTAssertGreaterThan(color.redComponent, 0.9)
        XCTAssertLessThan(color.greenComponent, 0.1)

        let mask = ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.48, y: 0.23, width: 0.015, height: 0.04),
                                        color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: true)
        let overlappingBlur = ScreenshotAnnotation(tool: .blur, rect: mask.rect,
                                                   color: .black, lineWidth: 0, text: "", points: [])
        for order in [[lens, mask], [mask, overlappingBlur, lens]] {
            editor.annotations = order
            let patch = try XCTUnwrap(editor.lensRaster(for: lens, preview: true).render(source: source))
            let preview = NSBitmapImageRep(cgImage: patch)
            XCTAssertLessThan(try luminance(preview, x: patch.width / 2 + 15, y: patch.height / 2), 0.01)
            let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
            XCTAssertLessThan(try luminance(output, x: 105, y: 25), 0.01)
        }
        editor.selectedTool = .crop
        editor.handleDragEnd(start: CGPoint(x: 0.5, y: 0.2), end: CGPoint(x: 0.8, y: 0.6))
        XCTAssertTrue(editor.applyCrop())
        // A lens straddling the crop reads only applied pixels, so red from outside never leaks in.
        let crop = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(crop.pixelsWide, 60)
        XCTAssertEqual(crop.pixelsHigh, 40)
        let leaked = try XCTUnwrap(crop.colorAt(x: 5, y: 5)?.usingColorSpace(.sRGB))
        XCTAssertLessThan(leaked.redComponent * leaked.alphaComponent, 0.5)
        editor.undo()
        XCTAssertNil(editor.appliedCropPixelRect)
        XCTAssertEqual(editor.annotations.last?.rect, lens.rect)
    }

    @MainActor
    func testLensMagnifiesABlurRedactionAsDrawnInsteadOfBlack() throws {
        let source = try makeColorQuadrants(width: 200, height: 100)
        let (editor, cleanup) = try makeEditor(source: source)
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.45, y: 0.25))
        let lens = try XCTUnwrap(editor.annotations.first)
        // Source pixels 96..<112 by 15..<35. The lens at (90, 25) shows source x=105 at output x=120, outside the blur.
        let blur = ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.48, y: 0.15, width: 0.08, height: 0.2),
                                        color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: false)
        for order in [[lens, blur], [blur, lens]] {
            editor.annotations = order
            let patch = try XCTUnwrap(editor.lensRaster(for: lens, preview: true).render(source: source))
            XCTAssertGreaterThan(try luminance(NSBitmapImageRep(cgImage: patch), x: patch.width / 2 + 30, y: patch.height / 2), 0.05)
            let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
            let lensed = try XCTUnwrap(output.colorAt(x: 120, y: 25)?.usingColorSpace(.sRGB))
            let blurred = try XCTUnwrap(output.colorAt(x: 105, y: 25)?.usingColorSpace(.sRGB))
            XCTAssertGreaterThan(try luminance(output, x: 120, y: 25), 0.05, "the lens shows black instead of the blur")
            XCTAssertEqual(lensed.redComponent, blurred.redComponent, accuracy: 0.1)
            XCTAssertEqual(lensed.greenComponent, blurred.greenComponent, accuracy: 0.1)
            XCTAssertEqual(lensed.blueComponent, blurred.blueComponent, accuracy: 0.1)
        }
    }

    @MainActor
    func testLensBlurCannotReadPixelsUnderASolidCover() throws {
        func source(withMarker: Bool) throws -> CGImage {
            let context = try XCTUnwrap(CGContext(data: nil, width: 200, height: 100, bitsPerComponent: 8,
                                                bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
            context.setFillColor(gray: 1, alpha: 1)
            context.fill(CGRect(x: 0, y: 0, width: 200, height: 100))
            if withMarker {
                context.setFillColor(red: 1, green: 0, blue: 0, alpha: 1)
                context.fill(CGRect(x: 108, y: 65, width: 4, height: 20))
            }
            return try XCTUnwrap(context.makeImage())
        }
        let baseline = try source(withMarker: false)
        let (editor, cleanup) = try makeEditor(source: baseline)
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.45, y: 0.25))
        let lens = try XCTUnwrap(editor.annotations.first)
        editor.annotations.append(ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.48, y: 0.15, width: 0.08, height: 0.2),
                                                       color: .black, lineWidth: 0, text: "", points: []))
        editor.annotations.append(ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.54, y: 0.15, width: 0.02, height: 0.2),
                                                       color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: true))
        let raster = editor.lensRaster(for: lens, preview: true)
        let clean = try XCTUnwrap(raster.render(source: baseline))
        let marked = try XCTUnwrap(raster.render(source: source(withMarker: true)))
        XCTAssertEqual(marked.dataProvider?.data as Data?, clean.dataProvider?.data as Data?)
    }

    @MainActor
    func testMovedFieldNeedsFreshReviewAndIsMaskedBeforeMagnificationInSavedCopy() throws {
        func field(at x: Int, scale: Int) throws -> CGImage {
            let ctx = try XCTUnwrap(CGContext(data: nil, width: 200 * scale, height: 100 * scale,
                                              bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
            ctx.scaleBy(x: CGFloat(scale), y: CGFloat(scale))
            ctx.setFillColor(gray: 1, alpha: 1)
            ctx.fill(CGRect(x: 0, y: 0, width: 200, height: 100))
            ctx.setFillColor(red: 1, green: 0, blue: 0, alpha: 1)
            ctx.fill(CGRect(x: x, y: 73, width: 3, height: 4))
            return try XCTUnwrap(ctx.makeImage())
        }
        let (editor, cleanup) = try makeEditor(source: field(at: 20, scale: 1))
        let (other, cleanupOther) = try makeEditor(source: field(at: 96, scale: 2), scaleFactor: 2)
        let copy = FileManager.default.temporaryDirectory.resolvingSymlinksInPath().appendingPathComponent("\(UUID()).png")
        defer { cleanup(); cleanupOther(); try? FileManager.default.removeItem(at: copy) }
        let originalBytes = try Data(contentsOf: editor.sourceURL)
        let replacementBytes = try Data(contentsOf: other.sourceURL)
        editor.saveFormat = .png
        editor.saveScale = 100
        editor.expandsCanvasForAnnotations = false
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.45, y: 0.25))
        editor.annotations.append(ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.1, y: 0.23, width: 0.015, height: 0.04),
                                                       color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: true))
        let frame = try ScreenshotReplacement.decode(other.sourceURL)
        let source = try ScreenshotReplacement(image: frame.image, scale: frame.scale, fileURL: other.sourceURL)
        XCTAssertTrue(editor.applyReplacement(source, preview: editor.replacementPreview(source)))
        XCTAssertFalse(editor.canPublishImage)
        XCTAssertNil(editor.save(to: editor.sourceURL))
        XCTAssertThrowsError(try editor.saveReplacement(to: copy, createNew: true))
        XCTAssertFalse(FileManager.default.fileExists(atPath: copy.path))
        let unmasked = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        let exposedField = try XCTUnwrap(unmasked.colorAt(x: 210, y: 50)?.usingColorSpace(.sRGB))
        XCTAssertGreaterThan(exposedField.redComponent, 0.9)
        XCTAssertLessThan(exposedField.greenComponent, 0.1)
        editor.confirmPrivacyReview()
        editor.annotations[1].rect.origin.x = 0.48
        XCTAssertFalse(editor.canPublishImage)
        editor.confirmPrivacyReview()
        XCTAssertThrowsError(try editor.saveReplacement(to: other.sourceURL, createNew: true))
        try editor.saveReplacement(to: copy, createNew: true)
        let saved = try XCTUnwrap(NSBitmapImageRep(data: Data(contentsOf: copy)))
        XCTAssertEqual(saved.pixelsWide, 400)
        XCTAssertEqual(saved.pixelsHigh, 200)
        XCTAssertLessThan(try luminance(saved, x: 195, y: 50), 0.01)
        XCTAssertLessThan(try luminance(saved, x: 210, y: 50), 0.01)
        editor.annotations[0].rect.origin.x += 0.01
        XCTAssertThrowsError(try editor.saveReplacement(to: copy, createNew: false))
        editor.confirmPrivacyReview()
        XCTAssertThrowsError(try editor.saveReplacement(to: copy, createNew: true))
        XCTAssertThrowsError(try editor.saveReplacement(to: editor.sourceURL, createNew: false))
        try editor.saveReplacement(to: copy, createNew: false)
        try originalBytes.write(to: copy, options: .atomic)
        XCTAssertThrowsError(try editor.saveReplacement(to: copy, createNew: false))
        XCTAssertEqual(try Data(contentsOf: copy), originalBytes)
        XCTAssertEqual(try Data(contentsOf: editor.sourceURL), originalBytes)
        XCTAssertEqual(try Data(contentsOf: other.sourceURL), replacementBytes)
    }

    @MainActor
    func testSameSizeReplacementDropsLensAndBlurPixelsInBothDirections() throws {
        let (editor, cleanup) = try makeEditor(source: makeBars(width: 200, height: 100, barWidth: 200))
        defer { cleanup() }
        editor.placeLens(at: CGPoint(x: 0.25, y: 0.25))
        let mask = ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.65, y: 0.15, width: 0.2, height: 0.2),
                                        color: .black, lineWidth: 0, text: "", points: [])
        editor.annotations.append(mask)
        let source = try ScreenshotReplacement(image: makeColorQuadrants(width: 200, height: 100), scale: 1)
        for step in 0...2 {
            if step == 1 { XCTAssertTrue(editor.applyReplacement(source, preview: editor.replacementPreview(source))) }
            if step == 2 { editor.undo() }
            let lens = try XCTUnwrap(editor.lensPreview(for: editor.annotations[0]))
            let patch = try XCTUnwrap(editor.redactionPatch(for: mask))
            for image in [lens, patch.image] {
                let value = try luminance(NSBitmapImageRep(cgImage: image), x: image.width / 2, y: image.height / 2)
                if step == 1 { XCTAssertGreaterThan(value, 0.1) }
                else { XCTAssertLessThan(value, 0.01) }
            }
        }
    }

    @MainActor
    func testLookSwitchRestyleMoveAndCropRoundTripTheMaskedExportsAfterDeletion() throws {
        let source = try makeColorQuadrants(width: 200, height: 100)
        let (editor, cleanup) = try makeEditor(source: source, scaleFactor: 2)
        defer { cleanup() }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let output = folder.appendingPathComponent("Result.png")
        editor.saveScale = 100
        editor.saveFormat = .png
        let catalog = ScreenshotLookCatalog(url: folder.appendingPathComponent("Looks.json"))
        let navy = ScreenshotLookColor(rawValue: 0xFF0C204C)
        let coral = ScreenshotLookColor(rawValue: 0xFFFF7A6B)
        var style = editor.lookStyle
        func paint(_ ink: ScreenshotLookColor, _ width: CGFloat) {
            style.tools.applySharedPaint(.init(ink: ink, width: width, fill: .init(.clear), outline: .init(.black),
                                                outlineWidth: 0, numeral: .init(.white)))
        }
        paint(navy, 2)
        style.canvas.backdrop = .solid(ScreenshotLookColor(.white))
        style.canvas.layout.expand = false
        style.tools.lensSize = 80
        let docs = try catalog.create(name: "Product docs", style: style)
        paint(coral, 7)
        style.canvas = ScreenshotLookCanvas(backdrop: .gradient(coral, navy, 35), padding: 12, corners: 6, shadow: 2,
                                            layout: .init(expand: false))
        let demo = try catalog.create(name: "Client demo", style: style)
        editor.expandsCanvasForAnnotations = false
        editor.applyLook(docs)
        XCTAssertEqual(editor.canvasPadding, 0)
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.45, y: 0.25))
        let lens = try XCTUnwrap(editor.annotations.first)
        let mask = ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.48, y: 0.23, width: 0.015, height: 0.04),
                                        color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: true)
        let mark = ScreenshotAnnotation(tool: .rectangle, rect: CGRect(x: 0.12, y: 0.56, width: 0.2, height: 0.25),
                                        color: .white, lineWidth: 3, text: "", points: [])
        editor.annotations = [mark, lens, mask]
        editor.selectedTool = .number
        editor.placeNumberAnnotation(at: CGPoint(x: 0.75, y: 0.68))
        let ids = editor.annotations.map(\.id)
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        XCTAssertFalse(editor.isModified(docs))

        func render() throws -> Data {
            let bitmap = try XCTUnwrap(editor.renderFinalImage())
            let frame = try XCTUnwrap(editor.visiblePixelRect)
            let padding = Int(editor.canvasPadding)
            XCTAssertEqual(bitmap.pixelsWide, Int(frame.width) + padding * 2)
            XCTAssertEqual(bitmap.pixelsHigh, Int(frame.height) + padding * 2)
            let layout = editor.displayLayout(in: CGSize(width: 800, height: 600), backingScale: 2)
            XCTAssertEqual(layout.frameSize.width * 2, CGFloat(bitmap.pixelsWide), accuracy: 0.01)
            XCTAssertEqual(layout.frameSize.height * 2, CGFloat(bitmap.pixelsHigh), accuracy: 0.01)
            XCTAssertEqual(editor.save(to: output), output)
            let saved = try XCTUnwrap(ImagePixelDensity.loadImage(contentsOf: output))
            XCTAssertEqual(ImagePixelDensity.scaleFactor(for: saved), 2, accuracy: 0.01)
            // This is outside the solid patch but inside its magnified copy.
            let x = 105 - Int(frame.minX) + padding, y = 25 - Int(frame.minY) + padding
            XCTAssertLessThan(try luminance(bitmap, x: x, y: y), 0.01)
            let png = try Data(contentsOf: output)
            let decoded = try XCTUnwrap(NSBitmapImageRep(data: png))
            XCTAssertEqual(decoded.pixelsWide, bitmap.pixelsWide)
            XCTAssertEqual(decoded.pixelsHigh, bitmap.pixelsHigh)
            XCTAssertLessThan(try luminance(decoded, x: x, y: y), 0.01)
            let preview = try XCTUnwrap(editor.lensRaster(for: editor.annotations[1], preview: true).render(source: source))
            XCTAssertLessThan(try luminance(NSBitmapImageRep(cgImage: preview), x: preview.width / 2 + 15, y: preview.height / 2), 0.01)
            XCTAssertEqual(editor.annotations.map(\.id), ids)
            XCTAssertEqual(editor.annotations[2].rect, mask.rect)
            XCTAssertTrue(editor.annotations[2].isOpaqueRedaction)
            XCTAssertEqual(editor.annotations[1].lens, lens.lens)
            XCTAssertEqual(editor.annotations[1].rect, lens.rect)
            XCTAssertEqual(editor.annotations[3].text, "1")
            XCTAssertEqual(editor.nextNumberLabel, 2)
            return png
        }

        let before = try render()
        editor.applyLook(demo)
        let switched = try render()
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.selectedTool, .move)
        XCTAssertEqual(editor.annotations[0].color, .white)
        XCTAssertEqual(ScreenshotLookColor(editor.annotations[3].color), navy)
        XCTAssertEqual(editor.restyleCount, 2)
        editor.restyleExistingMarkup()
        let restyled = try render()
        XCTAssertNotEqual(restyled, switched)
        XCTAssertEqual(editor.restyleCount, 0)
        let center = CGPoint(x: mark.rect.midX, y: mark.rect.midY)
        let end = CGPoint(x: center.x + 0.05, y: center.y)
        let displaySize = CGSize(width: 800, height: 400)
        editor.handleDrag(start: center, current: end, displaySize: displaySize)
        editor.applyLook(docs)
        XCTAssertEqual(editor.lookStyle.tools.badge, coral)
        editor.handleDragEnd(start: center, end: end, displaySize: displaySize)
        let moved = try render()
        XCTAssertNotEqual(moved, restyled)
        editor.selectedTool = .crop
        editor.selectEntireImageForCrop()
        editor.adjustCropSelection(growingBy: CGSize(width: -40, height: -20))
        editor.adjustCropSelection(movingBy: CGSize(width: 20, height: 10))
        let draft = editor.cropRect
        editor.applyLook(docs)
        XCTAssertEqual(editor.cropRect, draft)
        XCTAssertEqual(editor.lookStyle.tools.badge, coral)
        XCTAssertTrue(editor.applyCrop())
        let cropped = try render()
        try catalog.delete(demo)
        XCTAssertNil(editor.activeLook(in: catalog))
        for previous in [moved, restyled, switched, before] {
            editor.undo()
            XCTAssertEqual(try render(), previous)
            if previous == restyled {
                editor.markSaved()
                editor.restyleExistingMarkup()
                XCTAssertTrue(editor.canRedo)
                XCTAssertFalse(editor.hasUnsavedChanges)
            }
        }
        XCTAssertEqual(editor.activeLook(in: catalog), docs)
        XCTAssertEqual(editor.lookStyle.tools.badge, navy)
        editor.markSaved()
        editor.applyLook(docs)
        var defaultsOnly = docs
        defaultsOnly.style.tools.strokes["rectangle"]?.width = 9
        editor.applyLook(defaultsOnly)
        XCTAssertTrue(editor.canRedo)
        XCTAssertFalse(editor.hasUnsavedChanges)
        for next in [switched, restyled, moved, cropped] {
            editor.redo()
            XCTAssertEqual(try render(), next)
        }
        XCTAssertNil(editor.activeLook(in: catalog))
        XCTAssertEqual(editor.lookStyle.tools.badge, coral)
        editor.placeNumberAnnotation(at: CGPoint(x: 0.35, y: 0.5))
        XCTAssertEqual(editor.annotations.last?.text, "2")
    }

    @MainActor
    func testDraggedLensPreviewTracksThePointerWithoutWaiting() throws {
        let source = try makeColorQuadrants(width: 200, height: 100)
        let (editor, cleanup) = try makeEditor(source: source)
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.placeLens(at: CGPoint(x: 0.25, y: 0.25))
        editor.handleDrag(start: CGPoint(x: 0.25, y: 0.25), current: CGPoint(x: 0.75, y: 0.25))
        let moved = try XCTUnwrap(editor.annotations.first)
        // The frame for the new position is ready during the same draw, not after a background render.
        let preview = try XCTUnwrap(editor.lensPreview(for: moved))
        let expected = try XCTUnwrap(editor.lensRaster(for: moved, preview: true).render(source: source))
        XCTAssertEqual(preview.dataProvider?.data as Data?, expected.dataProvider?.data as Data?)
        editor.handleDragEnd(start: CGPoint(x: 0.25, y: 0.25), end: CGPoint(x: 0.75, y: 0.25))
    }

    @MainActor
    func testSupersededLargeLensPreviewIsNeverShown() async throws {
        let source = try makeColorQuadrants(width: 2000, height: 1000)
        let (editor, cleanup) = try makeEditor(source: source)
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.3, y: 0.5))
        let first = try XCTUnwrap(editor.annotations.first)
        XCTAssertGreaterThan(editor.lensRaster(for: first, preview: true).side, 512)
        XCTAssertNil(editor.lensPreview(for: first))
        // Let the background render of the first position start before the lens moves.
        await Task.yield()

        editor.annotations[0].rect = first.rect.offsetBy(dx: 0.4, dy: 0)
        let moved = editor.annotations[0]
        let expected = try XCTUnwrap(editor.lensRaster(for: moved, preview: true).render(source: source))
        var shown: [Data?] = []
        let rendered = expectation(description: "latest lens frame")
        let subscription = editor.objectWillChange.sink {
            let data = editor.lensPreview(for: moved)?.dataProvider?.data as Data?
            shown.append(data)
            if data == expected.dataProvider?.data as Data? { rendered.fulfill() }
        }
        defer { subscription.cancel() }
        _ = editor.lensPreview(for: moved)
        await fulfillment(of: [rendered], timeout: 10)
        XCTAssertEqual(shown, [expected.dataProvider?.data as Data?])
    }

    @MainActor
    func testLargeLensPreviewSurvivesRedactionPatchEviction() async throws {
        let source = try makeColorQuadrants(width: 800, height: 800)
        let (editor, cleanup) = try makeEditor(source: source)
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.5, y: 0.5))
        let lens = try XCTUnwrap(editor.annotations.first)
        let blur = ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.4, y: 0.4, width: 0.2, height: 0.2),
                                        color: .black, lineWidth: 0, text: "", points: [])
        editor.annotations.append(blur)
        let first = try XCTUnwrap(editor.redactionPatch(for: blur))
        let ready = expectation(description: "large lens frame with unchanged redaction")
        let subscription = editor.objectWillChange.sink {
            if editor.lensPreview(for: lens) != nil { ready.fulfill() }
        }
        defer { subscription.cancel() }
        XCTAssertNil(editor.lensPreview(for: lens))

        editor.evictRedactionPatches()
        let replacement = try XCTUnwrap(editor.redactionPatch(for: blur))
        XCTAssertFalse(first.image === replacement.image)
        await fulfillment(of: [ready], timeout: 10)
        XCTAssertNotNil(editor.lensPreview(for: lens))
    }

    @MainActor
    func testLargeLensPreviewRerendersWhenRedactionIsRevertedBeforeCompletion() async throws {
        let source = try makeColorQuadrants(width: 800, height: 800)
        let (editor, cleanup) = try makeEditor(source: source)
        defer { cleanup() }
        editor.selectedTool = .magnify
        editor.updateLens(MagnifyLens(), sizePercent: 80)
        editor.placeLens(at: CGPoint(x: 0.5, y: 0.5))
        let lens = try XCTUnwrap(editor.annotations.first)
        XCTAssertGreaterThan(editor.lensRaster(for: lens, preview: true).side, 512)

        func expectPreview(_ description: String) -> (XCTestExpectation, AnyCancellable) {
            let ready = expectation(description: description)
            let subscription = editor.objectWillChange.sink {
                if editor.lensPreview(for: lens) != nil { ready.fulfill() }
            }
            return (ready, subscription)
        }

        let (initial, initialSubscription) = expectPreview("initial large lens preview")
        XCTAssertNil(editor.lensPreview(for: lens))
        await fulfillment(of: [initial], timeout: 10)
        initialSubscription.cancel()
        let original = try XCTUnwrap(editor.lensPreview(for: lens))

        editor.annotations.append(ScreenshotAnnotation(tool: .blur, rect: CGRect(x: 0.45, y: 0.45, width: 0.1, height: 0.1),
                                                       color: .black, lineWidth: 0, text: "", points: [], isOpaqueRedaction: true))
        XCTAssertNil(editor.lensPreview(for: lens), "Changing masks must immediately hide the old frame")
        editor.annotations.removeLast()
        let (restored, restoredSubscription) = expectPreview("restored large lens preview")
        defer { restoredSubscription.cancel() }
        XCTAssertNil(editor.lensPreview(for: lens))
        await fulfillment(of: [restored], timeout: 10)
        let preview = try XCTUnwrap(editor.lensPreview(for: lens))
        XCTAssertEqual(preview.dataProvider?.data as Data?, original.dataProvider?.data as Data?)
    }

    @MainActor
    func testOverlappingRedactionsKeepTheStrongerPixelsInEitherOrder() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let light = ScreenshotAnnotation(
            tool: .blur,
            rect: CGRect(x: 0.375, y: 0.25, width: 0.5, height: 0.5),
            color: .black, lineWidth: 0, text: "", points: [],
            redactionBlurPreset: .light
        )
        editor.annotations = [light]
        let lightOnly = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))

        for preset in [RedactionBlurPreset.medium, .heavy] {
            for isPixelated in [false, true] {
                let stronger = ScreenshotAnnotation(
                    tool: .blur,
                    rect: CGRect(x: 0.125, y: 0.25, width: 0.5, height: 0.5),
                    color: .black, lineWidth: 0, text: "", points: [],
                    redactionBlurPreset: preset,
                    isPixelatedRedaction: isPixelated
                )
                editor.annotations = [stronger]
                let strongerOnly = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))

                for annotations in [[stronger, light], [light, stronger]] {
                    editor.annotations = annotations
                    XCTAssertEqual(editor.previewAnnotationsInDrawOrder.last?.id, stronger.id)
                    let output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
                    for x in stride(from: 155, through: 245, by: 10) {
                        XCTAssertEqual(
                            try luminance(output, x: x, y: 100),
                            try luminance(strongerOnly, x: x, y: 100),
                            accuracy: 0.001,
                            "Overlap must retain \(preset.rawValue) pixels in either annotation order"
                        )
                    }
                    XCTAssertEqual(
                        try luminance(output, x: 300, y: 100),
                        try luminance(lightOnly, x: 300, y: 100),
                        accuracy: 0.001,
                        "Light-only areas must stay unchanged"
                    )
                    let selected = try XCTUnwrap(editor.annotationIndex(at: CGPoint(x: 0.5, y: 0.5)))
                    XCTAssertEqual(editor.annotations[selected].id, stronger.id)
                }
            }
        }
    }

    @MainActor
    func testInProgressLightRedactionCannotCoverAStrongerPreview() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        var stronger = ScreenshotAnnotation(
            tool: .blur,
            rect: CGRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5),
            color: .black, lineWidth: 0, text: "", points: [],
            redactionBlurPreset: .heavy
        )
        let light = ScreenshotAnnotation(
            tool: .blur, rect: stronger.rect,
            color: .black, lineWidth: 0, text: "", points: [],
            redactionBlurPreset: .light
        )
        for strength in [RedactionStrength.medium, .heavy, .solid] {
            stronger.redactionStrength = strength
            for (committed, current) in [(stronger, light), (light, stronger)] {
                editor.annotations = [committed]
                editor.currentAnnotation = current
                XCTAssertEqual(editor.previewAnnotationsInDrawOrder.map(\.id), [light.id, stronger.id])
            }
        }
    }

    @MainActor
    func testSolidLevelCoversInBlackAndCanBeUndone() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.selectedTool = .blur
        editor.redactionStrength = .solid
        editor.handleDragEnd(start: CGPoint(x: 0.25, y: 0.25), end: CGPoint(x: 0.75, y: 0.75))
        XCTAssertEqual(editor.annotations.count, 1)
        XCTAssertTrue(editor.annotations[0].isOpaqueRedaction)

        var output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertEqual(try luminance(output, x: 200, y: 100), 0, accuracy: 0.001)

        XCTAssertEqual(editor.selectedTool, .blur)
        XCTAssertEqual(editor.selectedAnnotationIndex, 0)
        XCTAssertEqual(editor.selectedRedactionStrength(), .solid)
        XCTAssertTrue(editor.updateSelectedRedactionStrength(.heavy))
        XCTAssertEqual(editor.redactionStrength, .solid)
        XCTAssertFalse(editor.annotations[0].isOpaqueRedaction)
        output = try XCTUnwrap(editor.renderFinalImage(includesExportDecorations: false))
        XCTAssertGreaterThan(try luminance(output, x: 200, y: 100), 0.1)

        editor.undo()
        XCTAssertTrue(editor.annotations[0].isOpaqueRedaction)
    }

    @MainActor
    func testSolidDefaultOnlyAppliesToTheRedactTool() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.redactionStrength = .solid
        editor.selectedTool = .rectangle
        editor.handleDragEnd(start: CGPoint(x: 0.1, y: 0.1), end: CGPoint(x: 0.4, y: 0.4))
        XCTAssertEqual(editor.annotations.count, 1)
        XCTAssertFalse(editor.annotations[0].isOpaqueRedaction)
    }

    @MainActor
    func testPenStrokesAndEndPointDragsCountAsUnsavedChanges() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.selectedTool = .pencil
        let penStart = CGPoint(x: 0.1, y: 0.8)
        editor.handleDrag(start: penStart, current: CGPoint(x: 0.15, y: 0.85))
        editor.handleDrag(start: penStart, current: CGPoint(x: 0.2, y: 0.8))
        editor.handleDragEnd(start: penStart, end: CGPoint(x: 0.2, y: 0.8))
        XCTAssertEqual(editor.annotations.map(\.tool), [.pencil])
        XCTAssertTrue(editor.hasUnsavedChanges)

        editor.selectedTool = .arrow
        let tail = CGPoint(x: 0.2, y: 0.2)
        let head = CGPoint(x: 0.6, y: 0.4)
        editor.handleDragEnd(start: tail, end: head)
        editor.markSaved()
        XCTAssertFalse(editor.hasUnsavedChanges)

        editor.selectedTool = .move
        let moved = CGPoint(x: 0.7, y: 0.5)
        editor.handleDrag(start: head, current: moved)
        editor.handleDragEnd(start: head, end: moved)
        XCTAssertEqual(editor.annotations.last?.points, [tail, moved])
        XCTAssertTrue(editor.hasUnsavedChanges)
    }

    @MainActor
    func testSwitchingAwayFromMoveClearsAnnotationSelection() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = [
            ScreenshotAnnotation(
                tool: .text,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.3, height: 0.2),
                color: .black, lineWidth: 0, text: "Selected", points: []
            )
        ]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0

        editor.selectedTool = .text

        XCTAssertNil(editor.selectedAnnotationIndex)
        XCTAssertFalse(editor.updateSelectedTextFontFamily("Helvetica"))
        XCTAssertEqual(editor.annotations[0].text, "Selected")
    }

    @MainActor
    func testSwitchingToPenKeepsNumberBadgeColorAsToolDefault() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = [
            ScreenshotAnnotation(
                tool: .number,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.2, height: 0.2),
                color: .black, lineWidth: 0, text: "1", points: []
            )
        ]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        editor.selectedTool = .pencil

        XCTAssertFalse(editor.updateSelectedNumberBadgeColor(.green))
        XCTAssertEqual(editor.annotations[0].color, .black)
    }

    @MainActor
    func testSelectedShapeColorAndStrokeWidthEditTheAnnotation() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let tools: [EditTool] = [.rectangle, .circle, .arrow, .line, .pencil]
        editor.annotations = tools.map {
            ScreenshotAnnotation(
                tool: $0,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.3, height: 0.2),
                color: .red, lineWidth: 4, text: "", points: []
            )
        }

        for index in editor.annotations.indices {
            editor.selectedTool = .move
            editor.selectedAnnotationIndex = index

            XCTAssertEqual(editor.selectedShapeColor(), .red)
            XCTAssertEqual(editor.selectedShapeLineWidth(), 4)
            XCTAssertTrue(editor.updateSelectedShapeColor(.blue))
            XCTAssertTrue(editor.updateSelectedShapeLineWidth(8))
            XCTAssertEqual(editor.annotations[index].color, .blue)
            XCTAssertEqual(editor.annotations[index].lineWidth, 8)

            editor.undo()
            editor.undo()
            XCTAssertEqual(editor.annotations[index].color, .red)
            XCTAssertEqual(editor.annotations[index].lineWidth, 4)
        }
    }

    @MainActor
    func testSelectedRectangleAndCircleFillCanBeEditedAndUndone() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = [.rectangle, .circle].map {
            ScreenshotAnnotation(
                tool: $0,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.3, height: 0.2),
                color: .red, lineWidth: 4, text: "", points: []
            )
        }

        for index in editor.annotations.indices {
            editor.selectedTool = .move
            editor.selectedAnnotationIndex = index
            XCTAssertEqual(editor.selectedShapeFillColor(), .clear)
            XCTAssertTrue(editor.updateSelectedShapeFillColor(.green))
            XCTAssertEqual(editor.annotations[index].fillColor, .green)
            editor.undo()
            XCTAssertEqual(editor.annotations[index].fillColor, .clear)
        }

        editor.annotations = [
            ScreenshotAnnotation(
                tool: .arrow,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.3, height: 0.2),
                color: .red, lineWidth: 4, text: "", points: []
            )
        ]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0
        XCTAssertNil(editor.selectedShapeFillColor())
        XCTAssertFalse(editor.updateSelectedShapeFillColor(.green))
        XCTAssertEqual(editor.selectedFillColor, .clear)
    }

    @MainActor
    func testUnchangedSelectedShapeColorsPreserveRedoHistory() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = [
            ScreenshotAnnotation(
                tool: .rectangle,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.3, height: 0.2),
                color: .red, lineWidth: 4, text: "", points: []
            )
        ]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0

        XCTAssertTrue(editor.updateSelectedShapeColor(.blue))
        editor.undo()
        XCTAssertTrue(editor.canRedo)
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedShapeColor(.red))
        XCTAssertTrue(editor.canRedo)
        editor.redo()
        XCTAssertEqual(editor.annotations[0].color, .blue)

        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedShapeFillColor(.green))
        editor.undo()
        XCTAssertTrue(editor.canRedo)
        editor.selectedAnnotationIndex = 0
        XCTAssertTrue(editor.updateSelectedShapeFillColor(.clear))
        XCTAssertTrue(editor.canRedo)
        editor.redo()
        XCTAssertEqual(editor.annotations[0].fillColor, .green)
    }

    @MainActor
    func testTextFontSizeEditsSelectedAnnotationAndTextDefault() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        editor.annotations = [
            ScreenshotAnnotation(
                tool: .text,
                rect: CGRect(x: 0.1, y: 0.1, width: 0.3, height: 0.2),
                color: .black, lineWidth: 0, text: "Selected", points: []
            )
        ]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0

        let initialRect = editor.annotations[0].rect
        XCTAssertTrue(editor.updateSelectedTextFontSize(28))
        XCTAssertEqual(editor.annotations[0].fontSize, 28)
        XCTAssertEqual(editor.annotations[0].rect.midX, initialRect.midX, accuracy: 0.0001)
        XCTAssertEqual(editor.annotations[0].rect.midY, initialRect.midY, accuracy: 0.0001)
        XCTAssertEqual(editor.annotations[0].rect.width, initialRect.width * 28 / 16, accuracy: 0.0001)
        XCTAssertEqual(editor.annotations[0].rect.height, initialRect.height * 28 / 16, accuracy: 0.0001)
        editor.undo()
        XCTAssertEqual(editor.annotations[0].fontSize, 16)
        XCTAssertEqual(editor.annotations[0].rect, initialRect)

        editor.selectedTool = .text
        XCTAssertFalse(editor.updateSelectedTextFontSize(24))
        editor.textFontSize = 24
        XCTAssertEqual(editor.textFontSize, 24)
    }

    @MainActor
    func testTextFontSizeSliderDragIsOneUndoableEdit() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let initialRect = CGRect(x: 0.1, y: 0.1, width: 0.3, height: 0.2)
        editor.annotations = [
            ScreenshotAnnotation(
                tool: .text,
                rect: initialRect,
                color: .black, lineWidth: 0, text: "Selected", points: []
            )
        ]
        editor.selectedTool = .move
        editor.selectedAnnotationIndex = 0

        editor.beginSelectedTextFontSizeEdit()
        XCTAssertTrue(editor.updateSelectedTextFontSize(20))
        XCTAssertTrue(editor.updateSelectedTextFontSize(27))
        XCTAssertTrue(editor.updateSelectedTextFontSize(32))
        editor.endSelectedTextFontSizeEdit()

        XCTAssertEqual(editor.annotations[0].fontSize, 32)
        XCTAssertEqual(editor.annotations[0].rect.midX, initialRect.midX, accuracy: 0.0001)
        XCTAssertEqual(editor.annotations[0].rect.midY, initialRect.midY, accuracy: 0.0001)
        XCTAssertEqual(editor.annotations[0].rect.width, initialRect.width * 2, accuracy: 0.0001)
        XCTAssertEqual(editor.annotations[0].rect.height, initialRect.height * 2, accuracy: 0.0001)

        editor.undo()
        XCTAssertEqual(editor.annotations[0].fontSize, 16)
        XCTAssertEqual(editor.annotations[0].rect, initialRect)
        XCTAssertFalse(editor.canUndo)

        editor.redo()
        XCTAssertEqual(editor.annotations[0].fontSize, 32)
        XCTAssertEqual(editor.annotations[0].rect.width, initialRect.width * 2, accuracy: 0.0001)
    }

    @MainActor
    func testNextStickerUsesTheSelectedEmojiWithoutChangingTheDefault() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        let key = "screenshotEditor.recentEmoji"
        let savedRecent = UserDefaults.standard.object(forKey: key)
        defer { UserDefaults.standard.set(savedRecent, forKey: key) }
        editor.selectedTool = .emoji
        editor.selectedEmoji = "😀"
        editor.placeEmojiAnnotation(at: CGPoint(x: 0.5, y: 0.5))
        editor.chooseEmoji("🥳")
        XCTAssertEqual(editor.selectedEmojiValue(), "🥳")
        XCTAssertEqual(editor.selectedEmoji, "😀")
        XCTAssertEqual(UserDefaults.standard.stringArray(forKey: key)?.first, "😀")
        let elsewhere = CGPoint(x: 0.8, y: 0.8)
        editor.handleDragEnd(start: elsewhere, end: elsewhere)
        XCTAssertEqual(editor.annotations.map(\.text), ["🥳", "🥳"])
        XCTAssertEqual(UserDefaults.standard.stringArray(forKey: key)?.first, "🥳")

        XCTAssertTrue(editor.clearAnnotationSelection())
        let fresh = CGPoint(x: 0.2, y: 0.2)
        editor.handleDragEnd(start: fresh, end: fresh)
        XCTAssertEqual(editor.annotations.map(\.text), ["🥳", "🥳", "😀"])
    }

    @MainActor
    func testChangingTheImageDropsCachedPixels() throws {
        let (editor, cleanup) = try makeEditor()
        defer { cleanup() }
        var annotation = ScreenshotAnnotation(
            tool: .blur,
            rect: CGRect(x: 0, y: 0, width: 0.5, height: 1),
            color: .black, lineWidth: 0, text: "", points: []
        )
        annotation.redactionBlurPreset = .heavy
        editor.annotations = [annotation]
        let before = try XCTUnwrap(editor.redactionPatch(for: annotation))

        editor.originalImage = try NSImage(cgImage: makeBars(width: 400, height: 200, barWidth: 200), size: NSSize(width: 400, height: 200))
        let after = try XCTUnwrap(editor.redactionPatch(for: annotation))
        XCTAssertFalse(before.image === after.image)
    }

    func testAgentRedactionStylesMapToRenderingModes() throws {
        let bounds: [String: Any] = ["x": 0, "y": 0, "width": 100, "height": 100]
        let annotations = try AutomationAnnotations.parse([
            ["type": "redact", "bounds": bounds],
            ["type": "redact", "bounds": bounds, "redactionStyle": "blur", "redactionLevel": "light"],
            ["type": "redact", "bounds": bounds, "redactionStyle": "pixelate"],
            ["type": "redact", "bounds": bounds, "redactionStyle": "solid"],
        ] as [Any], imagePixelSize: CGSize(width: 400, height: 200))
        XCTAssertEqual(annotations.map(\.redactionStrength), [.medium, .light, .medium, .solid])
        XCTAssertEqual(annotations.map(\.isPixelatedRedaction), [false, false, true, false])
    }

    // MARK: - Helpers

    @MainActor
    private func makeEditor(source: CGImage? = nil, scaleFactor: CGFloat = 1) throws -> (ScreenshotEditorViewModel, () -> Void) {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent("ScreenshotRedactionTests-\(UUID().uuidString).png")
        let bitmap = try NSBitmapImageRep(cgImage: source ?? makeBars(width: 400, height: 200))
        bitmap.size = ImagePixelDensity.logicalSize(pixelWidth: bitmap.pixelsWide, pixelHeight: bitmap.pixelsHigh, scaleFactor: scaleFactor)
        try XCTUnwrap(bitmap.representation(using: .png, properties: [:])).write(to: url)
        let editor = ScreenshotEditorViewModel(url: url)
        XCTAssertNotNil(editor.originalImage)
        return (editor, { try? FileManager.default.removeItem(at: url) })
    }

    private func makeBars(
        width: Int,
        height: Int,
        barWidth: Int? = nil,
        alpha: (Int, Int) -> CGFloat = { _, _ in 1 }
    ) throws -> CGImage {
        let bar = barWidth ?? self.barWidth
        let context = try XCTUnwrap(CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
            space: XCTUnwrap(CGColorSpace(name: CGColorSpace.sRGB)),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        for x in 0..<width {
            let brightness: CGFloat = (x / bar) % 2 == 0 ? 0 : 1
            context.setFillColor(CGColor(gray: brightness, alpha: alpha(x, 0)))
            context.setBlendMode(.copy)
            context.fill(CGRect(x: x, y: 0, width: 1, height: height))
        }
        return try XCTUnwrap(context.makeImage())
    }

    private func makeColorQuadrants(width: Int, height: Int) throws -> CGImage {
        let midpointX = width / 2
        let midpointY = height / 2
        var pixels: [UInt8] = []
        pixels.reserveCapacity(width * height * 4)

        for y in 0..<height {
            for x in 0..<width {
                let color: [UInt8]
                switch (x < midpointX, y < midpointY) {
                case (true, true): color = [255, 0, 0, 255]
                case (false, true): color = [0, 255, 0, 255]
                case (true, false): color = [0, 0, 255, 255]
                case (false, false): color = [255, 255, 0, 255]
                }
                pixels.append(contentsOf: color)
            }
        }

        return try XCTUnwrap(CGImage(
            width: width,
            height: height,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: width * 4,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.last.rawValue),
            provider: XCTUnwrap(CGDataProvider(data: Data(pixels) as CFData)),
            decode: nil,
            shouldInterpolate: false,
            intent: .defaultIntent
        ))
    }

    private func luminance(_ bitmap: NSBitmapImageRep, x: Int, y: Int) throws -> CGFloat {
        let color = try XCTUnwrap(bitmap.colorAt(x: x, y: y)?.usingColorSpace(.sRGB))
        return 0.2126 * color.redComponent + 0.7152 * color.greenComponent + 0.0722 * color.blueComponent
    }

    private func luminanceSpread(of image: CGImage, inset: Int = 0) throws -> CGFloat {
        let bitmap = NSBitmapImageRep(cgImage: image)
        var values: [CGFloat] = []
        for x in inset..<(bitmap.pixelsWide - inset) {
            values.append(try luminance(bitmap, x: x, y: bitmap.pixelsHigh / 2))
        }
        return spread(values)
    }

    private func spread(_ values: [CGFloat]) -> CGFloat {
        (values.max() ?? 0) - (values.min() ?? 0)
    }
}
