import AVFoundation
import CoreImage.CIFilterBuiltins
import CoreMedia
import SwiftUI
import XCTest
@testable import TinyClips

final class CaptureMathTests: XCTestCase {
    func testSwatchesIncludeSampleAndDistinctColorsAtChannelLimits() {
        for sample in [SampledColor(red: 0, green: 0, blue: 0), SampledColor(red: 255, green: 255, blue: 255),
                       SampledColor(red: 255, green: 0, blue: 12), SampledColor(red: 35, green: 87, blue: 220)] {
            let colors = sample.swatches
            XCTAssertEqual(Set(colors).count, 7)
            XCTAssertTrue(colors.contains(sample))
            for (a, b) in zip(colors, colors.dropFirst()) {
                XCTAssertTrue(a.red <= b.red && a.green <= b.green && a.blue <= b.blue)
            }
        }
    }

    func testPrecisionColorFormatsIncludeSrgbChannelsAndWrappedHue() {
        XCTAssertEqual(PrecisionColorFormat.hex.string(red: 1, green: 15, blue: 255), "#010FFF")
        XCTAssertEqual(PrecisionColorFormat.rgb.string(red: 1, green: 15, blue: 255), "rgb(1, 15, 255)")
        XCTAssertEqual(PrecisionColorFormat.hsl.string(red: 255, green: 0, blue: 1), "hsl(0, 100%, 50%)")
        XCTAssertEqual(PrecisionColorFormat.hsl.string(red: 0, green: 0, blue: 0), "hsl(0, 0%, 0%)")
    }

    func testCaptureBarRestoresMovedPositionUntilLargerControlsNeedRoom() {
        let work = NSRect(x: -1280, y: 120, width: 1280, height: 700)
        let moved = NSPoint(x: -300, y: 760)
        let live = NSSize(width: 250, height: 44)
        XCTAssertEqual(CaptureBarPanel.fittingOrigin(moved, size: live, in: work), moved)
        XCTAssertEqual(CaptureBarPanel.fittingOrigin(moved, size: NSSize(width: 640, height: 80), in: work),
                       NSPoint(x: -640, y: 740))
        XCTAssertEqual(CaptureBarPanel.fittingOrigin(moved, size: live, in: NSRect(x: 0, y: 0, width: 1440, height: 900)),
                       NSPoint(x: 0, y: 760))
    }

    func testFloatingPanelKeepsDraggedSpotAcrossDisplayChanges() {
        typealias Display = FloatingPanelPlacement.Display
        let laptop = Display(id: 1, frame: NSRect(x: 0, y: 0, width: 1440, height: 900),
                             visibleFrame: NSRect(x: 0, y: 0, width: 1440, height: 875))
        let external = Display(id: 2, frame: NSRect(x: 1440, y: 0, width: 2560, height: 1440),
                               visibleFrame: NSRect(x: 1440, y: 0, width: 2560, height: 1415))
        let bar = NSSize(width: 500, height: 44)
        let dragged = FloatingPanelPlacement.position(of: NSRect(x: 3500, y: 1371, width: 500, height: 44),
                                                      in: [laptop, external])
        XCTAssertEqual(dragged?.displayID, 2)

        // Restart on unchanged displays: the exact spot.
        XCTAssertEqual(FloatingPanelPlacement.origin(for: dragged, size: bar, displays: [laptop, external],
                                                     fallback: laptop, default: .screenTop),
                       NSPoint(x: 3500, y: 1371))
        // Lower resolution on the same display: still in its top-right corner.
        let smaller = Display(id: 2, frame: NSRect(x: 1440, y: 0, width: 1920, height: 1080),
                              visibleFrame: NSRect(x: 1440, y: 0, width: 1920, height: 1055))
        XCTAssertEqual(FloatingPanelPlacement.origin(for: dragged, size: bar, displays: [laptop, smaller],
                                                     fallback: laptop, default: .screenTop),
                       NSPoint(x: 2860, y: 1011))
        // Moved to the left of the laptop: follows its display.
        let movedLeft = Display(id: 2, frame: NSRect(x: -2560, y: 0, width: 2560, height: 1440),
                                visibleFrame: NSRect(x: -2560, y: 0, width: 2560, height: 1415))
        XCTAssertEqual(FloatingPanelPlacement.origin(for: dragged, size: bar, displays: [laptop, movedLeft],
                                                     fallback: laptop, default: .screenTop),
                       NSPoint(x: -500, y: 1371))
        // Disconnected: the usual spot on the remaining display, fully visible.
        XCTAssertEqual(FloatingPanelPlacement.origin(for: dragged, size: bar, displays: [laptop],
                                                     fallback: laptop, default: .screenTop),
                       NSPoint(x: 470, y: 796))
        // A taller panel at the same spot is pulled in to fit.
        XCTAssertEqual(FloatingPanelPlacement.origin(for: dragged, size: NSSize(width: 420, height: 300),
                                                     displays: [laptop, external], fallback: laptop, default: .visibleTop),
                       NSPoint(x: 3580, y: 1115))
    }

    func testFloatingPanelDefaultPlacementIsUnchangedWithoutADrag() {
        let display = FloatingPanelPlacement.Display(id: 1, frame: NSRect(x: 0, y: 0, width: 1440, height: 900),
                                                     visibleFrame: NSRect(x: 0, y: 40, width: 1440, height: 835))
        let size = NSSize(width: 420, height: 300)
        XCTAssertEqual(FloatingPanelPlacement.origin(for: nil, size: size, displays: [display], fallback: display,
                                                     default: .screenTop), NSPoint(x: 510, y: 540))
        XCTAssertEqual(FloatingPanelPlacement.origin(for: nil, size: size, displays: [display], fallback: display,
                                                     default: .visibleTop), NSPoint(x: 510, y: 515))
        XCTAssertEqual(FloatingPanelPlacement.origin(for: nil, size: size, displays: [display], fallback: display,
                                                     default: .visibleBottom), NSPoint(x: 510, y: 72))
    }

    func testWindowRecordingUsesWholeBackingSurfaceInsteadOfDisplayOffset() {
        let region = CaptureRegion(sourceRect: CGRect(x: -150, y: 98, width: 800, height: 400), displayID: 1, scaleFactor: 2)
        let window = region.makeStreamConfig(windowOnly: true)
        XCTAssertTrue(window.sourceRect.isEmpty)
        XCTAssertEqual(window.width, 1600)
        XCTAssertEqual(window.height, 800)
        XCTAssertTrue(window.ignoreGlobalClipSingleWindow)
        XCTAssertFalse(window.includeChildWindows)
        XCTAssertEqual(region.makeStreamConfig().sourceRect, region.sourceRect)
    }

    func testWindowPointerFollowsMovedAndResizedWindowInsteadOfOriginalScreenArea() {
        let size = CGSize(width: 800, height: 400)
        let moved = CGRect(x: -960, y: 150, width: 400, height: 200)
        XCTAssertEqual(RecordingWindowGeometry.point(CGPoint(x: -860, y: 300), in: moved, outputSize: size),
                       CGPoint(x: 200, y: 100))
        let narrow = CGRect(x: -960, y: 150, width: 200, height: 200)
        XCTAssertEqual(RecordingWindowGeometry.point(CGPoint(x: narrow.midX, y: narrow.midY), in: narrow, outputSize: size),
                       CGPoint(x: 200, y: 200))
        XCTAssertNil(RecordingWindowGeometry.point(CGPoint(x: 100, y: 300), in: moved, outputSize: size))
    }

    func testPrecisionMeasurementLocatesRegionInFrozenPixelsAndListsEveryValue() throws {
        let region = CaptureRegion(sourceRect: CGRect(x: 10, y: 10, width: 3, height: 4), displayID: 7, scaleFactor: 2)
        let measurement = region.precisionMeasurement(contentOrigin: CGPoint(x: 4, y: 6))
        XCTAssertEqual(measurement, PrecisionMeasurement(x: 12, y: 8, width: 6, height: 8, scale: 2))
        XCTAssertEqual(measurement.size, "6 × 8")
        XCTAssertEqual(measurement.aspectCaption, "3:4 aspect ratio")
        XCTAssertEqual(measurement.scaleCaption, "3 × 4 pt at 2×")
        XCTAssertEqual(measurement.rows.map(\.label), [
            "Width", "Height", "Size", "Size in points", "Aspect ratio", "Area", "Diagonal",
            "Position", "Region", "Edges",
        ])
        XCTAssertEqual(measurement.copyAll(), """
            Width: 6 px
            Height: 8 px
            Size: 6 × 8 px
            Size in points at 2×: 3 × 4
            Aspect ratio: 3:4 (0.75)
            Area: 48 px²
            Diagonal: 10 px
            Position (x, y): 12, 8 px
            Region (x, y, width, height): 12, 8, 6, 8 px
            Edges (left, top, right, bottom): 12, 8, 18, 16 px
            """)
        let edges = try XCTUnwrap(measurement.rows.first { $0.label == "Edges" })
        XCTAssertEqual(edges.copyText, "12, 8, 18, 16")
        XCTAssertEqual(edges.accessibilityLabel, "Copy edges, left 12, top 8, right 18, bottom 16 pixels")
    }

    func testPrecisionMeasurementHidesPointsAtOneTimesAndNamesEachCopyButton() throws {
        let measurement = PrecisionMeasurement(x: 0, y: 0, width: 1280, height: 720, scale: 1)
        XCTAssertNil(measurement.scaleCaption)
        XCTAssertFalse(measurement.rows.contains { $0.label == "Size in points" })
        XCTAssertEqual(measurement.rows.count, 9)
        let width = try XCTUnwrap(measurement.rows.first { $0.label == "Width" })
        XCTAssertEqual(width.accessibilityLabel, "Copy width, 1280 pixels")
        let ratio = try XCTUnwrap(measurement.rows.first { $0.label == "Aspect ratio" })
        XCTAssertEqual(ratio.value, "16:9")
        XCTAssertEqual(ratio.unit, "1.78")
        let area = try XCTUnwrap(measurement.rows.first { $0.label == "Area" })
        XCTAssertEqual(area.value, "921,600")
        XCTAssertEqual(area.copyText, "921600")
        let diagonal = try XCTUnwrap(measurement.rows.first { $0.label == "Diagonal" })
        XCTAssertEqual(diagonal.copyText, "1468.6")
    }

    func testPrecisionMeasurementReducesAspectRatioOrFallsBackToDecimal() {
        for (width, height, expected) in [(1920, 1080, "16:9"), (1080, 1920, "9:16"), (1000, 1000, "1:1"),
                                         (1366, 768, "1.78:1"), (768, 1366, "1:1.78")] {
            let measurement = PrecisionMeasurement(x: 0, y: 0, width: width, height: height, scale: 1)
            XCTAssertEqual(measurement.aspectRatio, expected, "\(width) × \(height)")
        }
        let fallback = PrecisionMeasurement(x: 0, y: 0, width: 1366, height: 768, scale: 1)
        XCTAssertEqual(fallback.rows.first { $0.label == "Aspect ratio" }?.unit, "approx.")
    }

    func testPrecisionBarcodeReadsQRAndLinearCodes() throws {
        let qr = CIFilter.qrCodeGenerator()
        qr.message = Data("https://example.com/".utf8)
        let linear = CIFilter.code128BarcodeGenerator()
        linear.message = Data("Tiny Clips".utf8)
        linear.quietSpace = 12
        let context = CIContext()

        for (output, expected) in [(qr.outputImage, "https://example.com/"), (linear.outputImage, "Tiny Clips")] {
            let code = try XCTUnwrap(output).transformed(by: CGAffineTransform(scaleX: 4, y: 4))
            let bounds = code.extent.insetBy(dx: -16, dy: -16)
            let background = CIImage(color: CIColor(red: 1, green: 1, blue: 1)).cropped(to: bounds)
            let blank = try XCTUnwrap(context.createCGImage(background, from: bounds))
            let image = try XCTUnwrap(context.createCGImage(code.composited(over: background), from: bounds))
            XCTAssertEqual(try PrecisionBarcode.read(from: blank), [])
            XCTAssertEqual(try PrecisionBarcode.read(from: image), [expected])
        }
    }

    func testPrecisionBarcodeOffersOnlyCredentialFreeWebLinks() {
        for text in ["https://example.com/path", "http://example.org/"] {
            XCTAssertEqual(PrecisionBarcode.webLink(in: text)?.absoluteString, text)
        }
        for text in ["example.com", "https:///path", "https://user:password@example.com", "file:///tmp/test", "mailto:hello@example.com"] {
            XCTAssertNil(PrecisionBarcode.webLink(in: text), text)
        }
    }

    func testFrozenCropUsesOriginalRetinaPixelsAndRejectsStaleSelection() throws {
        let context = try XCTUnwrap(CGContext(
            data: nil, width: 8, height: 4, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        context.setFillColor(red: 1, green: 0, blue: 0, alpha: 1)
        context.fill(CGRect(x: 7, y: 0, width: 1, height: 1))
        let frame = FrozenDisplayFrame(
            displayID: 7,
            geometry: RegionMagnifierGeometry(
                screenFrame: CGRect(x: -4, y: 0, width: 4, height: 2),
                contentRect: CGRect(x: 0, y: 0, width: 4, height: 2), scale: 2
            ),
            image: try XCTUnwrap(context.makeImage())
        )
        context.clear(CGRect(x: 0, y: 0, width: 8, height: 4))
        let region = CaptureRegion(
            sourceRect: CGRect(x: 3.5, y: 1.5, width: 0.5, height: 0.5), displayID: 7, scaleFactor: 2
        )
        let screen = frame.geometry.screenFrame
        let crop = try frame.crop(region, currentScreenFrame: screen)
        XCTAssertEqual(crop.width, 1)
        XCTAssertEqual(crop.height, 1)
        XCTAssertEqual(redValue(in: crop, x: 0, y: 0), 255)
        XCTAssertEqual(try PrecisionColorFormat.hex.string(from: crop), "#FF0000")
        XCTAssertThrowsError(try frame.crop(region.withScaleFactor(1), currentScreenFrame: screen))
        XCTAssertThrowsError(try frame.crop(CaptureRegion(
            sourceRect: region.sourceRect, displayID: 8, scaleFactor: 2
        ), currentScreenFrame: screen))
        XCTAssertThrowsError(try frame.crop(CaptureRegion(
            sourceRect: region.sourceRect.offsetBy(dx: 0.5, dy: 0), displayID: 7, scaleFactor: 2
        ), currentScreenFrame: screen))

        // Both the smaller screen and its window area still fit inside the old image.
        let smaller = CGRect(x: -4, y: 0, width: 2, height: 2)
        for size in [smaller.size, CGSize(width: 1, height: 1)] {
            let selection = CaptureRegion(sourceRect: CGRect(origin: .zero, size: size), displayID: 7, scaleFactor: 2)
            XCTAssertNoThrow(try frame.crop(selection, currentScreenFrame: screen))
            XCTAssertThrowsError(try frame.crop(selection, currentScreenFrame: smaller))
            XCTAssertThrowsError(try frame.crop(selection, currentScreenFrame: screen.offsetBy(dx: 1, dy: 0)))
            XCTAssertThrowsError(try frame.crop(selection, currentScreenFrame: nil))
        }
    }

    func testRegionKeyboardSelectionMovesCapturePixelEdgesAndSupportsShiftStep() {
        var selection = RegionKeyboardSelection(point: RegionPixelPoint(x: 2, y: 3), width: 10, height: 8)

        selection.move(dx: 1, dy: -1)
        XCTAssertEqual(selection.point, RegionPixelPoint(x: 3, y: 2))
        selection.move(dx: 10, dy: 10)
        XCTAssertEqual(selection.point, RegionPixelPoint(x: 10, y: 8))
        selection.move(dx: -10, dy: -10)
        XCTAssertEqual(selection.point, .init(x: 0, y: 0))
    }

    func testRegionKeyboardSelectionRequiresTwoCornersAndNonemptyArea() {
        var selection = RegionKeyboardSelection(point: RegionPixelPoint(x: 4, y: 6), width: 20, height: 20)

        XCTAssertNil(selection.placeCorner(confirm: false))
        XCTAssertEqual(selection.phase, .anchored)
        XCTAssertNil(selection.placeCorner(confirm: false))
        XCTAssertEqual(selection.phase, .anchored)
        selection.move(dx: 1, dy: 1)
        XCTAssertEqual(selection.placeCorner(confirm: false), .init(x: 4, y: 6, width: 1, height: 1))
        XCTAssertEqual(selection.phase, .ready)
        XCTAssertEqual(selection.region, .init(x: 4, y: 6, width: 1, height: 1))
        selection.move(dx: 10, dy: 10)
        XCTAssertEqual(selection.region, .init(x: 4, y: 6, width: 1, height: 1))
        XCTAssertNil(selection.placeCorner(confirm: false))
    }

    func testRegionKeyboardSelectionNormalizesReverseCornersAndKeepsPenultimateEdge() {
        var selection = RegionKeyboardSelection(point: RegionPixelPoint(x: 9, y: 7), width: 10, height: 8)
        selection.placeCorner(confirm: false)
        selection.move(dx: -8, dy: -6)
        XCTAssertEqual(selection.placeCorner(confirm: false), .init(x: 1, y: 1, width: 8, height: 6))
        XCTAssertEqual(selection.region, .init(x: 1, y: 1, width: 8, height: 6))
        XCTAssertEqual(selection.point, .init(x: 1, y: 1))
    }

    func testRegionSpaceAndClickWaitForReturnOnlyWhenConfirmationIsOn() {
        let end = RegionPixelPoint(x: 13, y: 19)
        let rect = RegionPixelRect(x: 4, y: 6, width: 9, height: 13)
        for confirm in [false, true] {
            var selection = RegionKeyboardSelection(point: .init(x: 4, y: 6), width: 20, height: 20)
            XCTAssertNil(selection.placeCorner(confirm: confirm))
            var clicked = selection
            selection.aim(at: end)
            XCTAssertEqual(selection.placeCorner(confirm: confirm), confirm ? nil : rect)
            XCTAssertEqual(clicked.placeCorner(at: end, confirm: confirm), confirm ? nil : rect)
            for finished in [selection, clicked] {
                XCTAssertEqual(finished.phase, .ready)
                XCTAssertEqual(finished.region, rect)
            }
        }
    }

    func testRegionClickKeepsArrowAdjustmentsAndRejectsEmptySelections() {
        let pointer = RegionPixelPoint(x: 4, y: 6)
        var selection = RegionKeyboardSelection(point: pointer, width: 20, height: 20)
        XCTAssertNil(selection.placeCorner(at: pointer, confirm: false))
        XCTAssertEqual(selection.phase, .aiming)
        selection.placeCorner(confirm: false)
        selection.move(dx: 1, dy: 0)
        XCTAssertNil(selection.placeCorner(at: pointer, confirm: false))
        XCTAssertEqual(selection.phase, .anchored)
        selection.move(dx: 0, dy: -1)
        XCTAssertEqual(selection.placeCorner(at: pointer, confirm: false), .init(x: 4, y: 5, width: 1, height: 1))
    }

    func testRegionClickReviewsTheAdjustedPixelEdgeOnRetina() {
        let geometry = RegionMagnifierGeometry(
            screenFrame: CGRect(x: -100, y: 100, width: 100, height: 50),
            contentRect: CGRect(x: 0, y: 0, width: 100, height: 50),
            scale: 2
        )
        let start = geometry.selectionPoint(forViewPoint: CGPoint(x: 10, y: 40))
        let pointer = geometry.selectionPoint(forViewPoint: CGPoint(x: 99.5, y: 0.5))
        var selection = RegionKeyboardSelection(point: start, width: 200, height: 100)
        selection.placeCorner(confirm: true)
        selection.aim(at: pointer)
        selection.move(dx: -1, dy: -1)
        XCTAssertNil(selection.placeCorner(at: pointer, confirm: true))
        selection.aim(at: start)
        XCTAssertEqual(selection.region, .init(x: 20, y: 20, width: 179, height: 79))
        XCTAssertEqual(selection.previewRegion, selection.region)
    }

    func testColorKeyboardAimStartsOnHighlightedPixelInsteadOfNearestRegionEdge() {
        let geometry = RegionMagnifierGeometry(
            screenFrame: CGRect(x: -100, y: 0, width: 100, height: 50),
            contentRect: CGRect(x: 2, y: 3, width: 96, height: 44),
            scale: 2
        )
        let pointer = CGPoint(x: 10.4, y: 39.6)

        XCTAssertEqual(geometry.imagePixel(forViewPoint: pointer), CGPoint(x: 16, y: 14))
        XCTAssertEqual(geometry.selectionPoint(forViewPoint: pointer, picksPixel: true), RegionPixelPoint(x: 20, y: 20))
        XCTAssertEqual(geometry.selectionPoint(forViewPoint: pointer), RegionPixelPoint(x: 21, y: 21))
    }

    func testMagnifierSamplesKeyboardEdgeWithoutPointerEdgeSnapping() {
        let geometry = RegionMagnifierGeometry(
            screenFrame: CGRect(x: 0, y: 0, width: 100, height: 50),
            contentRect: CGRect(x: 0, y: 0, width: 100, height: 50),
            scale: 2
        )
        XCTAssertEqual(
            geometry.sampleBounds(forImageBoundary: CGPoint(x: 199, y: 50)),
            CGRect(x: 184, y: 42, width: 16, height: 16)
        )
    }

    func testRegionMagnifierLiveSamplesCoverThePanelAfterAFastMove() {
        let geometry = RegionMagnifierGeometry(
            screenFrame: CGRect(x: 0, y: 0, width: 400, height: 300),
            contentRect: CGRect(x: 0, y: 0, width: 400, height: 300),
            scale: 2
        )
        let sampled = geometry.liveSampleBounds(forImageBoundary: CGPoint(x: 400, y: 300))
        XCTAssertEqual(sampled, CGRect(x: 344, y: 244, width: 112, height: 112))
        // The pointer moved 40 pixels before the sample arrived: the panel is still inside it.
        XCTAssertTrue(sampled.contains(geometry.sampleBounds(forImageBoundary: CGPoint(x: 440, y: 260))))
        // Near the screen edge the sample stays on screen and still covers the panel.
        let corner = CGPoint(x: 799, y: 599)
        XCTAssertTrue(geometry.liveSampleBounds(forImageBoundary: corner).contains(geometry.sampleBounds(forImageBoundary: corner)))
    }

    func testRegionMagnifierUsesCropBoundariesAfterFlippingY() {
        let geometry = RegionMagnifierGeometry(
            screenFrame: CGRect(x: -1920, y: 300, width: 100, height: 50),
            contentRect: CGRect(x: 10, y: 5, width: 100, height: 50),
            scale: 2
        )
        let start = CGPoint(x: 12.25, y: 30.75)
        let end = CGPoint(x: 40.25, y: 10.75)
        let viewRect = CGRect(
            x: min(start.x, end.x), y: min(start.y, end.y),
            width: abs(end.x - start.x), height: abs(end.y - start.y)
        )
        let source = geometry.sourceRect(forViewRect: viewRect)
        let crop = CaptureCoordinateMath.cropPixelRect(
            forSourceRect: source, contentOrigin: geometry.contentRect.origin,
            scaleFactor: geometry.scale,
            imagePixelSize: CGSize(width: geometry.pixelWidth, height: geometry.pixelHeight)
        )

        XCTAssertEqual(geometry.imageBoundary(forViewPoint: start), CGPoint(x: crop.minX, y: crop.minY))
        XCTAssertEqual(geometry.imageBoundary(forViewPoint: end), CGPoint(x: crop.maxX, y: crop.maxY))
        let reversed = CGRect(
            x: end.x, y: end.y, width: start.x - end.x, height: start.y - end.y
        ).standardized
        XCTAssertEqual(source, geometry.sourceRect(forViewRect: reversed))
    }

    func testRegionMagnifierCanMarkLastPixelAndOuterEdge() {
        let geometry = RegionMagnifierGeometry(
            screenFrame: CGRect(x: 100, y: -50, width: 100, height: 50),
            contentRect: CGRect(x: 0, y: 0, width: 100, height: 50),
            scale: 2
        )
        let point = CGPoint(x: 99.5, y: 0.5)

        XCTAssertEqual(geometry.imagePixel(forViewPoint: CGPoint(x: 0, y: 50)), .zero)
        XCTAssertEqual(geometry.imageBoundary(forViewPoint: CGPoint(x: 0, y: 50)), .zero)
        XCTAssertEqual(geometry.imagePixel(forViewPoint: point), CGPoint(x: 199, y: 99))
        XCTAssertEqual(geometry.imageBoundary(forViewPoint: point), CGPoint(x: 200, y: 100))
        XCTAssertEqual(geometry.sampleBounds(forViewPoint: point), CGRect(x: 184, y: 84, width: 16, height: 16))
    }

    func testRegionMagnifierStaysOnScreenAtEveryCorner() {
        let size = CGSize(width: 1000, height: 800)
        let loupe = CGSize(width: 180, height: 204)
        for point in [
            CGPoint(x: 1, y: 1), CGPoint(x: 999, y: 1),
            CGPoint(x: 1, y: 799), CGPoint(x: 999, y: 799),
        ] {
            let origin = RegionMagnifierGeometry.placeMagnifier(at: point, in: size, magnifier: loupe, gap: 20)
            let rect = CGRect(origin: origin, size: loupe)
            XCTAssertGreaterThanOrEqual(rect.minX, 0)
            XCTAssertGreaterThanOrEqual(rect.minY, 0)
            XCTAssertLessThanOrEqual(rect.maxX, size.width)
            XCTAssertLessThanOrEqual(rect.maxY, size.height)
            XCTAssertFalse(rect.contains(point))
        }
    }

    func testMovingMagnifiersLeaveEachOtherAndBothCornersVisible() throws {
        let viewport = CGRect(x: 0, y: 0, width: 1000, height: 800)
        for (a, b) in [
            (CGPoint(x: 430, y: 470), CGPoint(x: 400, y: 500)),
            (CGPoint(x: 400, y: 400), CGPoint(x: 430, y: 430)),
            (.zero, CGPoint(x: 30, y: 30)),
            (CGPoint(x: 1000, y: 800), CGPoint(x: 970, y: 770)),
            (CGPoint(x: 0, y: 800), CGPoint(x: 30, y: 770)),
            (CGPoint(x: 1000, y: 0), CGPoint(x: 970, y: 30)),
        ] {
            for height in [180, 204] {
                let panels = RegionMagnifierGeometry.placeMagnifiers(
                    at: a, opposite: b, in: viewport.size, magnifier: CGSize(width: 180, height: height), gap: 20
                )
                let secondary = try XCTUnwrap(panels.secondary)
                XCTAssertFalse(panels.primary.intersects(secondary))
                for panel in [panels.primary, secondary] {
                    XCTAssertTrue(viewport.contains(panel))
                    XCTAssertFalse(panel.contains(a))
                    XCTAssertFalse(panel.contains(b))
                }
            }
        }
    }

    func testMovingMagnifiersKeepThePrimaryClearWhenOnlyOneFits() {
        let panels = RegionMagnifierGeometry.placeMagnifiers(
            at: CGPoint(x: 10, y: 10), opposite: CGPoint(x: 40, y: 40),
            in: CGSize(width: 320, height: 240), magnifier: CGSize(width: 180, height: 204), gap: 20
        )
        XCTAssertNil(panels.secondary)
        XCTAssertFalse(panels.primary.contains(CGPoint(x: 40, y: 40)))
    }

    func testRegionMagnifierTogglesWithoutRepeatingAndRejectsStaleFrames() {
        var state = RegionMagnifierState()
        var next = state.activeAfterKeyDown(isRepeat: false)
        state.setActive(next)
        XCTAssertTrue(state.isActive)
        let first = state.nextRequest()
        next = state.activeAfterKeyDown(isRepeat: true)
        state.setActive(next)
        XCTAssertTrue(state.accept(first))
        XCTAssertTrue(state.accept(first), "A new screen frame for a still pointer refreshes the image")
        let latest = state.nextRequest()
        next = state.activeAfterKeyDown(isRepeat: false)
        state.setActive(next)
        XCTAssertFalse(state.isActive)
        XCTAssertFalse(state.accept(latest))
        next = state.activeAfterKeyDown(isRepeat: true)
        state.setActive(next)
        XCTAssertFalse(state.isActive)
        next = state.activeAfterKeyDown(isRepeat: false)
        state.setActive(next)
        XCTAssertTrue(state.isActive)
        XCTAssertFalse(state.accept(latest), "Frames from before a toggle stay dropped")
    }

    func testRegionMagnifierShowsFramesThatArriveAfterNewerRequests() {
        var state = RegionMagnifierState()
        state.setActive(true)
        let first = state.nextRequest()
        let second = state.nextRequest()
        let third = state.nextRequest()
        XCTAssertTrue(state.accept(second), "The pointer moved on, but this frame is newer than the shown one")
        XCTAssertFalse(state.accept(first), "Older than the shown frame")
        XCTAssertTrue(state.accept(third))
        XCTAssertTrue(state.accept(third), "Later frames for the shown request still refresh it")
        XCTAssertFalse(state.accept(second))
        let pending = state.nextRequest()
        state.invalidate()
        XCTAssertFalse(state.accept(pending), "Stopping the sampler drops frames in flight")
        XCTAssertTrue(state.accept(state.nextRequest()))
    }

    func testRegionSnapWindowConvertsFramesAndPicksTopmostWindow() {
        let converted = RegionSnapWindow.appKitFrame(
            fromWindowServerFrame: CGRect(x: 10, y: 100, width: 300, height: 200),
            primaryScreenHeight: 1000
        )
        XCTAssertEqual(converted, CGRect(x: 10, y: 700, width: 300, height: 200))

        let front = RegionSnapWindow(windowID: 1, ownerPID: 10, frame: CGRect(x: 100, y: 100, width: 200, height: 200))
        let back = RegionSnapWindow(windowID: 2, ownerPID: 20, frame: CGRect(x: -500, y: 0, width: 1200, height: 800))
        XCTAssertEqual(RegionSnapWindow.topmost(in: [front, back], at: CGPoint(x: 150, y: 150)), front)
        XCTAssertEqual(RegionSnapWindow.topmost(in: [front, back], at: CGPoint(x: 500, y: 500)), back)
        XCTAssertNil(RegionSnapWindow.topmost(in: [front, back], at: CGPoint(x: 500, y: 900)))
    }

    func testRegionSnapResolveClipsDropsAndMergesLevelsInsideTheWindow() {
        let window = CGRect(x: 0, y: 0, width: 800, height: 600)
        let point = CGPoint(x: 100, y: 100)
        let chain = [
            RegionSnapElement(bounds: CGRect(x: 90, y: 90, width: 20, height: 20), role: .other),
            RegionSnapElement(bounds: CGRect(x: 300, y: 300, width: 100, height: 100), role: .pane),
            RegionSnapElement(bounds: CGRect(x: 50, y: 50, width: 200, height: 150), role: .other),
            RegionSnapElement(bounds: CGRect(x: 51, y: 49, width: 200, height: 151), role: .document),
            RegionSnapElement(bounds: CGRect(x: -100, y: 0, width: 500, height: 400), role: .pane),
            RegionSnapElement(bounds: CGRect(x: -1, y: 1, width: 802, height: 598), role: .group),
        ]

        let target = RegionSnapGeometry.resolve(innermostFirst: chain, window: window, point: point)

        XCTAssertEqual(target?.levels, [
            RegionSnapElement(bounds: CGRect(x: 50, y: 50, width: 200, height: 150), role: .document),
            RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 400, height: 400), role: .pane),
            RegionSnapElement(bounds: window, role: .window),
        ])
        XCTAssertEqual(target?.defaultLevel, 0)
        XCTAssertNil(RegionSnapGeometry.resolve(innermostFirst: chain, window: window, point: CGPoint(x: 900, y: 100)))
        XCTAssertEqual(
            RegionSnapGeometry.resolve(innermostFirst: [], window: window, point: point),
            .window(window)
        )
    }

    func testRegionSnapDefaultLevelSkipsSmallAreasAndTreatsChromeAsTheWindow() {
        let small = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 60, height: 200), role: .group)
        let pane = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 300, height: 200), role: .pane)
        let window = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 800, height: 600), role: .window)
        let toolbar = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 300, height: 30), role: .toolBar)
        let tabs = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 300, height: 30), role: .tab)

        XCTAssertEqual(RegionSnapGeometry.defaultLevel([small, pane, window]), 1)
        XCTAssertEqual(RegionSnapGeometry.defaultLevel([toolbar, pane, window]), 1)
        XCTAssertEqual(RegionSnapGeometry.defaultLevel([tabs, pane, window]), 2)
        XCTAssertEqual(RegionSnapGeometry.defaultLevel([small, window]), 1)
    }

    func testRegionSnapSelectionKeepsAStepWhileThePointerStaysInsideIt() {
        let inner = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 200, height: 200), role: .document)
        let outer = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 400, height: 400), role: .pane)
        let window = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 800, height: 600), role: .window)
        let target = RegionSnapTarget(levels: [inner, outer, window], defaultLevel: 0)
        var selection = RegionSnapSelection()

        XCTAssertFalse(selection.step(1))
        selection.move(to: CGPoint(x: 100, y: 100), token: 1)
        XCTAssertTrue(selection.update(target, token: 1))
        XCTAssertEqual(selection.selected, inner)
        XCTAssertFalse(selection.step(-1))
        XCTAssertTrue(selection.step(1))
        XCTAssertEqual(selection.selected, outer)

        selection.move(to: CGPoint(x: 300, y: 300), token: 2)
        XCTAssertEqual(selection.selected, outer)
        selection.update(RegionSnapTarget(levels: [outer, window], defaultLevel: 0), token: 2)
        XCTAssertEqual(selection.selected, outer)
        XCTAssertTrue(selection.step(1))
        XCTAssertFalse(selection.step(1))
        XCTAssertEqual(selection.selected, window)

        selection.move(to: CGPoint(x: 900, y: 900), token: 3)
        XCTAssertNil(selection.selected)
        selection.update(target, token: 3)
        XCTAssertEqual(selection.selected, inner)

        selection.update(nil, token: 3)
        XCTAssertNil(selection.selected)
    }

    func testRegionSnapResetForANewGestureDiscardsPendingSelection() {
        var selection = RegionSnapSelection()
        XCTAssertEqual(selection.commit(at: CGPoint(x: 20, y: 20)) { 1 }, .wait)
        selection.reset()
        XCTAssertFalse(selection.update(.window(CGRect(x: 0, y: 0, width: 100, height: 100)), token: 1))
        XCTAssertNil(selection.takePendingCommit())
        XCTAssertNil(selection.selected)
    }

    func testRegionSnapCommitWaitsForTheLookupAtThePointerInsteadOfCapturingTheOldArea() {
        let window = RegionSnapWindow(windowID: 1, ownerPID: 1, frame: CGRect(x: 0, y: 0, width: 800, height: 600))
        let left = RegionSnapElement(bounds: CGRect(x: 0, y: 0, width: 400, height: 600), role: .pane)
        let right = RegionSnapElement(bounds: CGRect(x: 400, y: 0, width: 400, height: 600), role: .pane)
        let a = CGPoint(x: 100, y: 300)
        let b = CGPoint(x: 600, y: 300)
        let source = DelayedSnapSource { $0.x < 400 ? [left] : [right] }
        let results = SnapResults()
        let probe = RegionSnapProbe(windows: [window], source: source) { results.append($0) }
        defer { probe.stop() }
        var selection = RegionSnapSelection()

        selection.move(to: a, token: probe.request(at: a))
        source.waitUntilLooking()
        XCTAssertEqual(selection.commit(), .wait)
        source.release()
        var result = results.next(self)
        XCTAssertTrue(selection.update(result.target, token: result.token))
        XCTAssertEqual(selection.selected, left)
        XCTAssertEqual(selection.takePendingCommit(), .capture(left))

        // The lookup at A is held while the pointer moves on to B and the user clicks.
        selection.move(to: a, token: probe.request(at: a))
        source.waitUntilLooking()
        selection.move(to: b, token: probe.request(at: b))
        XCTAssertNil(selection.selected, "The highlight at A no longer covers the pointer")
        XCTAssertEqual(selection.commit(), .wait)
        XCTAssertFalse(selection.step(1))

        source.release()
        result = results.next(self)
        XCTAssertEqual(result.point, a)
        XCTAssertFalse(selection.update(result.target, token: result.token), "A late result for A is stale")
        XCTAssertNil(selection.takePendingCommit())

        source.waitUntilLooking()
        source.release()
        result = results.next(self)
        XCTAssertEqual(result.point, b)
        XCTAssertTrue(selection.update(result.target, token: result.token))
        XCTAssertEqual(selection.takePendingCommit(), .capture(right))
        XCTAssertNil(selection.takePendingCommit())

        // A click away from where the pointer was last seen, with no move in between, looks up
        // the clicked point rather than capturing the highlighted area.
        var requests = 0
        XCTAssertEqual(selection.commit(at: a) { requests += 1; return probe.request(at: a) }, .wait)
        XCTAssertEqual(requests, 1)
        XCTAssertNil(selection.selected, "The highlight at B does not cover the click")
        source.waitUntilLooking()
        source.release()
        result = results.next(self)
        XCTAssertEqual(result.point, a)
        XCTAssertTrue(selection.update(result.target, token: result.token))
        XCTAssertEqual(selection.takePendingCommit(), .capture(left))
        XCTAssertEqual(selection.commit(at: a) { requests += 1; return 0 }, .capture(left))
        XCTAssertEqual(requests, 1, "A click where the pointer was looked up commits at once")

        // Off every window the lookup finds nothing, so a commit captures nothing.
        let outside = CGPoint(x: 900, y: 300)
        selection.move(to: outside, token: probe.request(at: outside))
        result = results.next(self)
        selection.update(result.target, token: result.token)
        XCTAssertEqual(selection.commit(), .nothing)
    }

    func testRegionSnapPixelSourceAnalyzesOneWindowAtATimeAndOnlyTheLatestRequest() {
        let analyzer = GatedSnapAnalyzer()
        let source = RegionSnapPixelSource { await analyzer.analyze($0) }
        let ready = expectation(description: "window 3 analyzed")
        source.onReady = { ready.fulfill() }
        let windows = (1...3).map {
            RegionSnapWindow(windowID: CGWindowID($0), ownerPID: 1, frame: CGRect(x: 0, y: 0, width: 400, height: 300))
        }
        let point = CGPoint(x: 10, y: 10)

        XCTAssertNil(source.chain(in: windows[0], at: point))
        analyzer.waitForStart()
        XCTAssertNil(source.chain(in: windows[1], at: point))
        XCTAssertNil(source.chain(in: windows[2], at: point))
        XCTAssertNil(source.chain(in: windows[0], at: point))
        XCTAssertNil(source.chain(in: windows[2], at: point))
        XCTAssertEqual(analyzer.started, [1])

        analyzer.release(1)
        analyzer.waitForStart()
        XCTAssertEqual(analyzer.started, [1, 3])
        XCTAssertEqual(analyzer.cancelled, [1])
        analyzer.release(3)
        wait(for: [ready], timeout: 5)
        XCTAssertEqual(source.chain(in: windows[2], at: point), [], "A window that could not be read snaps whole")
        XCTAssertEqual(analyzer.maxRunning, 1)

        XCTAssertNil(source.chain(in: windows[0], at: point), "A cancelled window is analyzed again")
        analyzer.waitForStart()
        XCTAssertEqual(analyzer.started, [1, 3, 1])

        // Reaching a window that is already known makes running and queued work obsolete.
        XCTAssertEqual(source.chain(in: windows[2], at: point), [])
        XCTAssertEqual(analyzer.cancelled, [1, 1])
        XCTAssertNil(source.chain(in: windows[1], at: point))
        XCTAssertEqual(source.chain(in: windows[2], at: point), [])
        analyzer.release(1)
        analyzer.expectNoStart()
        XCTAssertEqual(analyzer.started, [1, 3, 1])
        source.stop()
    }

    func testRegionSnapPixelAnalysisFindsNestedAreasFromVisibleEdges() {
        for scale in [1, 2] {
            let analysis = makeSnapWindowAnalysis(scale: scale)
            let window = CGRect(x: 1000, y: 200, width: 400, height: 300)
            func target(atLocal x: CGFloat, _ y: CGFloat) -> RegionSnapTarget? {
                let point = CGPoint(x: window.minX + x, y: window.maxY - y)
                return RegionSnapGeometry.resolve(
                    innermostFirst: analysis.elements(at: point, windowFrame: window),
                    window: window,
                    point: point
                )
            }
            // Edges land within a point of where they are drawn, depending on the scale.
            func assertBounds(
                _ target: RegionSnapTarget?, _ expected: [CGRect], _ message: String,
                line: UInt = #line
            ) {
                let bounds = target?.levels.map(\.bounds) ?? []
                XCTAssertEqual(bounds.count, expected.count, "\(message) at scale \(scale): \(bounds)", line: line)
                for (actual, rect) in zip(bounds, expected) {
                    let error = max(
                        abs(actual.minX - rect.minX), abs(actual.minY - rect.minY),
                        abs(actual.maxX - rect.maxX), abs(actual.maxY - rect.maxY)
                    )
                    XCTAssertLessThanOrEqual(error, 2, "\(message) at scale \(scale): \(actual) vs \(rect)", line: line)
                }
            }

            let card = CGRect(x: 1150, y: 259, width: 181, height: 141)
            let content = CGRect(x: 1100, y: 200, width: 300, height: 260)
            let inCard = target(atLocal: 250.5, 200.5)
            assertBounds(inCard, [card, content, window], "card")
            XCTAssertEqual(inCard?.defaultLevel, 0, "scale \(scale)")
            assertBounds(target(atLocal: 172.5, 124.5), [card, content, window], "text does not split the card")

            assertBounds(
                target(atLocal: 250.5, 272.5),
                [CGRect(x: 1120, y: 210, width: 260, height: 35), content, window],
                "a faint rounded card"
            )
            assertBounds(target(atLocal: 110.5, 60.5), [content, window], "content around the cards")

            let inSidebar = target(atLocal: 50.5, 150.5)
            assertBounds(inSidebar, [CGRect(x: 1000, y: 200, width: 100, height: 260), window], "sidebar")
            XCTAssertEqual(inSidebar?.defaultLevel, 0)

            let inToolbar = target(atLocal: 200.5, 20.5)
            XCTAssertEqual(inToolbar?.levels.map(\.role), [.titleBar, .window])
            XCTAssertEqual(inToolbar?.defaultLevel, 1, "pointing at the toolbar selects the window")

            XCTAssertEqual(analysis.elements(at: CGPoint(x: 999, y: 300), windowFrame: window), [])
        }
    }

    /// A 400 × 300 point window drawn at `scale` pixels per point: a toolbar, a sidebar, a
    /// bordered card containing two short text marks, and a borderless rounded card only 7 levels
    /// lighter than the content around it, like a grouped form in dark mode.
    private func makeSnapWindowAnalysis(scale: Int) -> RegionSnapPixelAnalysis {
        let context = CGContext(
            data: nil, width: 400 * scale, height: 300 * scale, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        )!
        context.translateBy(x: 0, y: CGFloat(300 * scale))
        context.scaleBy(x: CGFloat(scale), y: -CGFloat(scale))
        func fill(_ rect: CGRect, _ value: CGFloat, cornerRadius: CGFloat = 0) {
            context.setFillColor(red: value / 255, green: value / 255, blue: value / 255, alpha: 1)
            context.addPath(CGPath(
                roundedRect: rect, cornerWidth: cornerRadius, cornerHeight: cornerRadius, transform: nil
            ))
            context.fillPath()
        }
        fill(CGRect(x: 0, y: 0, width: 400, height: 300), 248)
        fill(CGRect(x: 0, y: 0, width: 400, height: 40), 220)
        fill(CGRect(x: 0, y: 40, width: 100, height: 260), 232)
        fill(CGRect(x: 150, y: 100, width: 181, height: 141), 180)
        fill(CGRect(x: 151, y: 101, width: 179, height: 139), 255)
        fill(CGRect(x: 170, y: 120, width: 6, height: 10), 0)
        fill(CGRect(x: 190, y: 120, width: 6, height: 10), 0)
        fill(CGRect(x: 120, y: 255, width: 260, height: 35), 255, cornerRadius: 10)
        return RegionSnapPixelAnalysis(image: context.makeImage()!, scale: CGFloat(scale))!
    }

    func testRestoringPinPreservesSecondaryDisplayAndRecoversOffscreenFrames() {
        let work = NSRect(x: -1440, y: -240, width: 1440, height: 900)
        let visible = NSRect(x: -1200, y: -220, width: 800, height: 600)
        XCTAssertEqual(ScreenshotPinNativeLayout.restoredFrame(visible, in: work), visible)
        let partial = NSRect(x: -5, y: -600, width: 480, height: 400)
        XCTAssertEqual(ScreenshotPinNativeLayout.restoredFrame(partial, in: work),
                       NSRect(x: -480, y: -240, width: 480, height: 400))
        let disconnected = NSRect(x: 2400, y: 1200, width: 3200, height: 1600)
        XCTAssertEqual(ScreenshotPinNativeLayout.restoredFrame(disconnected, in: work),
                       NSRect(x: -1440, y: -60, width: 1440, height: 720))
    }

    func testPinNativeZoomClampsViewportWithoutResamplingOversizedImage() {
        let work = NSRect(x: -1440, y: 24, width: 1440, height: 876)
        let pixels = NSSize(width: 3200, height: 1400)
        let anchor = NSPoint(x: -200, y: 780)
        let retina = ScreenshotPinNativeLayout(pixels: pixels, scale: 2, workArea: work, anchor: anchor)
        XCTAssertEqual(retina.imageSize, NSSize(width: 1600, height: 700))
        XCTAssertEqual(retina.frame, NSRect(x: -1440, y: 80, width: 1440, height: 700))

        let standard = ScreenshotPinNativeLayout(pixels: pixels, scale: 1, workArea: work, anchor: anchor)
        XCTAssertEqual(standard.imageSize, pixels)
        XCTAssertEqual(standard.frame, work)
    }

    func testRegionMagnifierExcludesPickersAndScreenshotAppsWhenIncludingTinyClips() {
        let policy = RegionMagnifierFilterPolicy(
            ownIdentifier: "tinyclips",
            excludedBundleIdentifiers: ["private-app"],
            includeTinyClips: true,
            overlayWindowIDs: [10, 11]
        )
        XCTAssertTrue(policy.excludesApplication("tinyclips"))
        XCTAssertTrue(policy.excludesApplication("private-app"))
        XCTAssertFalse(policy.excludesApplication("other-app"))
        XCTAssertFalse(policy.includesWindow(10, owner: "tinyclips"))
        XCTAssertTrue(policy.includesWindow(12, owner: "tinyclips"))
        XCTAssertFalse(policy.includesWindow(13, owner: "private-app"))

        let excludedTinyClips = RegionMagnifierFilterPolicy(
            ownIdentifier: "tinyclips", excludedBundleIdentifiers: ["tinyclips"],
            includeTinyClips: true, overlayWindowIDs: [10]
        )
        XCTAssertFalse(excludedTinyClips.includesWindow(12, owner: "tinyclips"))

        let hiddenTinyClips = RegionMagnifierFilterPolicy(
            ownIdentifier: "tinyclips", excludedBundleIdentifiers: [],
            includeTinyClips: false, overlayWindowIDs: [10]
        )
        XCTAssertFalse(hiddenTinyClips.includesWindow(12, owner: "tinyclips"))
    }

    func testScreenshotGradientMathSupportsFullCircleDirections() {
        let cases: [(Double, UnitPoint, UnitPoint)] = [
            (0, UnitPoint(x: 0, y: 0.5), UnitPoint(x: 1, y: 0.5)),
            (45, UnitPoint(x: 0, y: 0), UnitPoint(x: 1, y: 1)),
            (90, UnitPoint(x: 0.5, y: 0), UnitPoint(x: 0.5, y: 1)),
            (180, UnitPoint(x: 1, y: 0.5), UnitPoint(x: 0, y: 0.5)),
            (270, UnitPoint(x: 0.5, y: 1), UnitPoint(x: 0.5, y: 0)),
            (360, UnitPoint(x: 0, y: 0.5), UnitPoint(x: 1, y: 0.5)),
        ]

        for (degrees, expectedStart, expectedEnd) in cases {
            let endpoints = ScreenshotGradientMath.endpoints(degrees: degrees, width: 100, height: 100)
            XCTAssertEqual(endpoints.start.x, expectedStart.x, accuracy: 0.0001)
            XCTAssertEqual(endpoints.start.y, expectedStart.y, accuracy: 0.0001)
            XCTAssertEqual(endpoints.end.x, expectedEnd.x, accuracy: 0.0001)
            XCTAssertEqual(endpoints.end.y, expectedEnd.y, accuracy: 0.0001)
        }
    }

    func testScreenshotGradientMathPreservesAngleOnNonSquareFrames() {
        let width = 1600.0
        let height = 900.0

        for degrees in [30.0, 45.0, 135.0, 300.0] {
            let endpoints = ScreenshotGradientMath.endpoints(degrees: degrees, width: width, height: height)
            let startX = Double(endpoints.start.x) * width
            let startY = Double(endpoints.start.y) * height
            let dx = Double(endpoints.end.x) * width - startX
            let dy = Double(endpoints.end.y) * height - startY
            var rendered = atan2(dy, dx) * 180 / .pi
            if rendered < 0 { rendered += 360 }
            XCTAssertEqual(rendered, degrees, accuracy: 0.0001)

            let lengthSquared = dx * dx + dy * dy
            for (x, y) in [(0.0, 0.0), (width, 0.0), (0.0, height), (width, height)] {
                let t = ((x - startX) * dx + (y - startY) * dy) / lengthSquared
                XCTAssertGreaterThanOrEqual(t, -0.0001)
                XCTAssertLessThanOrEqual(t, 1.0001)
            }
        }
    }

    func testTextBoxStyleDecoratesClampsAndScalesBounds() {
        let style = TextBoxStyle(
            preset: .dark,
            backgroundColor: .black,
            borderColor: .white,
            borderWidth: 4,
            padding: 8,
            cornerRadius: 6
        )

        XCTAssertEqual(
            TextBoxStyle.decoratedRect(
                for: CGRect(x: 10, y: 20, width: 30, height: 40),
                scale: 1,
                style: style
            ),
            CGRect(x: 0, y: 10, width: 50, height: 60)
        )

        let scaled = style.scaled(by: 2)
        XCTAssertEqual(scaled.preset, .custom)
        XCTAssertEqual(scaled.borderWidth, 8)
        XCTAssertEqual(scaled.padding, 16)
        XCTAssertEqual(scaled.cornerRadius, 12)

        var clamped = style
        clamped.borderWidth = 100
        clamped.padding = -10
        clamped.cornerRadius = 100
        clamped.markCustom()
        XCTAssertEqual(clamped.borderWidth, TextBoxStyle.borderWidthRange.upperBound)
        XCTAssertEqual(clamped.padding, 0)
        XCTAssertEqual(clamped.cornerRadius, TextBoxStyle.cornerRadiusRange.upperBound)
    }

    func testTextBoxStyleNormalizesVerticalInsetForNonSquareImages() {
        let style = TextBoxStyle(
            preset: .dark,
            backgroundColor: .black,
            borderColor: .white,
            borderWidth: 4,
            padding: 8,
            cornerRadius: 6
        )
        let content = CGRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5)
        let imageSize = CGSize(width: 1600, height: 800)

        let decorated = TextBoxStyle.normalizedDecoratedRect(
            for: content,
            imageSize: imageSize,
            style: style
        )

        XCTAssertEqual(decorated.minX, 0.2375, accuracy: 0.0001)
        XCTAssertEqual(decorated.minY, 0.225, accuracy: 0.0001)
        XCTAssertEqual(
            TextBoxStyle.normalizedContentRect(
                for: decorated,
                imageSize: imageSize,
                style: style
            ),
            content
        )
    }

    func testMicrophoneLimiterReturnsNewBufferWithReducedPeaks() throws {
        let source = try makeFloatAudioSampleBuffer(samples: [0.5, 0.98, 1.0, -1.0])

        let limited = VideoRecorder().limitedMicrophoneSampleBuffer(from: source)
        let samples = try floatSamples(from: limited)

        XCTAssertFalse(limited === source)
        XCTAssertEqual(samples[0], 0.5)
        XCTAssertEqual(samples[1], 0.98)
        XCTAssertGreaterThan(samples[2], 0.98)
        XCTAssertLessThan(samples[2], 1.0)
        XCTAssertLessThan(samples[3], -0.98)
        XCTAssertGreaterThan(samples[3], -1.0)
        XCTAssertEqual(limited.numSamples, source.numSamples)
        XCTAssertEqual(limited.dataBuffer?.dataLength, source.dataBuffer?.dataLength)
        XCTAssertEqual(limited.presentationTimeStamp, source.presentationTimeStamp)
        XCTAssertEqual(limited.duration, source.duration)
    }

    func testMicrophoneLimiterPreservesNonInterleavedChannelOrder() throws {
        let left: [Float] = [0.25, 1.0, -0.5, 0.75]
        let right: [Float] = [-1.0, 0.5, 0.98, -0.25]
        let source = try makeFloatAudioSampleBuffer(
            samples: left + right,
            channelCount: 2,
            isNonInterleaved: true
        )

        let limited = VideoRecorder().limitedMicrophoneSampleBuffer(from: source)
        let channels = try floatChannels(from: limited)

        XCTAssertFalse(limited === source)
        XCTAssertEqual(channels.count, 2)
        XCTAssertEqual(channels[0][0], left[0])
        XCTAssertGreaterThan(channels[0][1], 0.98)
        XCTAssertLessThan(channels[0][1], 1.0)
        XCTAssertEqual(channels[0][2], left[2])
        XCTAssertEqual(channels[0][3], left[3])
        XCTAssertLessThan(channels[1][0], -0.98)
        XCTAssertGreaterThan(channels[1][0], -1.0)
        XCTAssertEqual(channels[1][1], right[1])
        XCTAssertEqual(channels[1][2], right[2])
        XCTAssertEqual(channels[1][3], right[3])
        XCTAssertEqual(limited.numSamples, source.numSamples)
        XCTAssertEqual(limited.dataBuffer?.dataLength, source.dataBuffer?.dataLength)
        XCTAssertEqual(limited.presentationTimeStamp, source.presentationTimeStamp)
        XCTAssertEqual(limited.duration, source.duration)
    }

    func testMicrophoneLimiterRejectsBigEndianFloatPCM() throws {
        let source = try makeFloatAudioSampleBuffer(samples: [0.2, 1.0], isBigEndian: true)

        XCTAssertTrue(VideoRecorder().limitedMicrophoneSampleBuffer(from: source) === source)
    }

    func testHostedAppDetectsUnitTestRuntime() {
        XCTAssertTrue(TinyClipsRuntime.isRunningUnitTests)
    }

    func testAudioOffsetMovesTimestampsAndDropsAudioBeforeVideoSessionOrigin() {
        let timestamp = CMTime(value: 2_000, timescale: 1_000)
        let origin = CMTime(value: 1_800, timescale: 1_000)

        XCTAssertEqual(
            RecordingTimelineMath.shiftedAudioTimestamp(
                timestamp,
                offset: RecordingTimelineMath.audioOffsetTime(milliseconds: 200)
            ),
            CMTime(value: 2_200, timescale: 1_000)
        )
        XCTAssertEqual(
            RecordingTimelineMath.shiftedAudioTimestamp(
                timestamp,
                offset: RecordingTimelineMath.audioOffsetTime(milliseconds: -500)
            ),
            CMTime(value: 1_500, timescale: 1_000)
        )
        XCTAssertEqual(
            RecordingTimelineMath.shouldWriteAudioTimestamp(
                CMTime(value: 1_500, timescale: 1_000),
                atOrAfter: origin
            ),
            false
        )
        XCTAssertTrue(
            RecordingTimelineMath.shouldWriteAudioTimestamp(
                origin,
                atOrAfter: origin
            )
        )
        XCTAssertTrue(
            RecordingTimelineMath.shouldWriteAudioTimestamp(
                timestamp,
                atOrAfter: nil
            )
        )
        XCTAssertTrue(
            RecordingTimelineMath.shouldWriteAudioTimestamp(
                .invalid,
                atOrAfter: origin
            )
        )
        XCTAssertEqual(
            RecordingTimelineMath.shiftedAudioTimestamp(
                .invalid,
                offset: RecordingTimelineMath.audioOffsetTime(milliseconds: 200)
            ),
            .invalid
        )
    }

    func testCaptureRegionConvertsPointsToRetinaPixels() {
        let region = CaptureRegion(
            sourceRect: CGRect(x: 10, y: 20, width: 100.25, height: 50.75),
            displayID: 7,
            scaleFactor: 2
        )

        XCTAssertEqual(region.pixelWidth, 201)
        XCTAssertEqual(region.pixelHeight, 102)

        let config = region.makeStreamConfig()
        XCTAssertEqual(config.sourceRect, region.sourceRect)
        XCTAssertEqual(config.width, 201)
        XCTAssertEqual(config.height, 102)
        XCTAssertTrue(config.scalesToFit)
        XCTAssertTrue(config.showsCursor)
    }

    func testCaptureRegionClampsPixelDimensionsToOne() {
        let region = CaptureRegion(
            sourceRect: CGRect(x: 0, y: 0, width: 0, height: 0),
            displayID: 1,
            scaleFactor: 2
        )

        XCTAssertEqual(region.pixelWidth, 1)
        XCTAssertEqual(region.pixelHeight, 1)
    }

    func testPixelAlignedRectSnapsFractionalOriginAndSizeToDevicePixels() {
        let aligned = CaptureCoordinateMath.pixelAlignedRect(
            CGRect(x: 412.3, y: 100.6, width: 100.25, height: 50.75),
            scaleFactor: 2
        )

        // 824.6 -> 825, 1025.1 -> 1025, so origin 412.5 pt and width 100.0 pt.
        XCTAssertEqual(aligned.minX, 412.5)
        XCTAssertEqual(aligned.minY, 100.5)
        XCTAssertEqual(aligned.width, 100)
        XCTAssertEqual(aligned.height, 51)
    }

    func testPixelAlignedRectProducesExactIntegralPixelScale() {
        let region = CaptureRegion(
            sourceRect: CGRect(x: 412.3, y: 100.6, width: 100.25, height: 50.75),
            displayID: 7,
            scaleFactor: 2
        ).pixelAligned()

        XCTAssertEqual(region.sourceRect.minX * 2, (region.sourceRect.minX * 2).rounded())
        XCTAssertEqual(region.sourceRect.minY * 2, (region.sourceRect.minY * 2).rounded())
        XCTAssertEqual(CGFloat(region.pixelWidth), region.sourceRect.width * 2)
        XCTAssertEqual(CGFloat(region.pixelHeight), region.sourceRect.height * 2)
    }

    func testPixelAlignedIsIdempotent() {
        let region = CaptureRegion(
            sourceRect: CGRect(x: 12.7, y: 33.1, width: 199.4, height: 88.9),
            displayID: 3,
            scaleFactor: 2
        ).pixelAligned()

        XCTAssertEqual(region.pixelAligned().sourceRect, region.sourceRect)
    }

    func testCameraTakeDropsPausedAudioAndRemovesThePauseFromTheNextSample() throws {
        let sample = try makeFloatAudioSampleBuffer(samples: [0.25, 0.5], presentationTime: CMTime(value: 10, timescale: 1))
        var clock = CameraTakePauseClock()
        XCTAssertEqual(clock.recordingSample(sample)?.presentationTimeStamp, sample.presentationTimeStamp)
        clock.setPaused(true, at: CMTime(value: 3, timescale: 1))
        XCTAssertNil(clock.recordingSample(sample))
        clock.setPaused(true, at: CMTime(value: 4, timescale: 1))
        clock.setPaused(false, at: CMTime(value: 5, timescale: 1))
        let resumed = try XCTUnwrap(clock.recordingSample(sample))
        XCTAssertEqual(resumed.presentationTimeStamp, CMTime(value: 8, timescale: 1))
        XCTAssertEqual(resumed.duration, sample.duration)
        XCTAssertEqual(try floatSamples(from: resumed), [0.25, 0.5])
    }

    func testMicrophoneInputLevelMeasuresBothChannelsAndRejectsUnreadableFormats() throws {
        let mono = try makeFloatAudioSampleBuffer(samples: [0.25, -0.25])
        XCTAssertEqual(try XCTUnwrap(MicrophoneInputLevel.rms(from: mono)), 0.25, accuracy: 0.000001)
        let stereo = try makeFloatAudioSampleBuffer(samples: [0, 0.5], channelCount: 2)
        XCTAssertEqual(try XCTUnwrap(MicrophoneInputLevel.rms(from: stereo)), sqrt(0.125), accuracy: 0.000001)
        let invalid = try makeFloatAudioSampleBuffer(samples: [.nan])
        XCTAssertNil(MicrophoneInputLevel.rms(from: invalid))
        let nonInterleaved = try makeFloatAudioSampleBuffer(samples: [0, 0.5], channelCount: 2, isNonInterleaved: true)
        XCTAssertNil(MicrophoneInputLevel.rms(from: nonInterleaved))
        let bigEndian = try makeFloatAudioSampleBuffer(samples: [0.5], isBigEndian: true)
        XCTAssertNil(MicrophoneInputLevel.rms(from: bigEndian))
    }

    func testMicrophonePreviewDistinguishesQuietFromDeviceLossAndRecoversOnSignal() {
        var state = MicrophoneInputState(now: 0)
        XCTAssertEqual(state.read(now: 0, running: true).status, L10n.text("DeviceSetupMicStarting"))
        state.receive(rms: 0, now: 2.9)
        XCTAssertEqual(state.read(now: 2.9, running: true).status, L10n.text("DeviceSetupListening"))
        state.receive(rms: 0.001, now: 3)
        let quiet = state.read(now: 3, running: true)
        XCTAssertEqual(quiet.status, L10n.text("DeviceSetupNoInput"))
        XCTAssertFalse(quiet.failed)
        state.receive(rms: 0.01, now: 3.1)
        let signal = state.read(now: 3.1, running: true)
        XCTAssertEqual(signal.status, L10n.text("DeviceSetupListening"))
        XCTAssertEqual(signal.level, 1.0 / 3, accuracy: 0.000001)
        XCTAssertTrue(state.read(now: 5.2, running: true).failed)
        XCTAssertTrue(state.read(now: 3.2, running: false).failed)
    }

    func testMicrophonePreviewClampsAndDecaysWithoutRetainingAudio() {
        var state = MicrophoneInputState(now: 0)
        state.receive(rms: 2, now: 0)
        XCTAssertEqual(state.read(now: 0, running: true).level, 1)
        state.receive(rms: 0, now: 0.1)
        XCTAssertEqual(state.read(now: 0.1, running: true).level, 0.75)
        state = MicrophoneInputState(now: 1)
        state.receive(rms: 0.00001, now: 1)
        XCTAssertEqual(state.read(now: 1, running: true).level, 0)
    }

    func testMicrophoneFormatSkipsBluetoothStartupAndAcceptsConvertedAudio() throws {
        let startup = try XCTUnwrap(AVAudioFormat(
            commonFormat: .pcmFormatInt16, sampleRate: 16_000, channels: 1, interleaved: true
        ))
        let bluetooth = try XCTUnwrap(AVAudioFormat(
            commonFormat: .pcmFormatFloat32, sampleRate: 16_000, channels: 1, interleaved: true
        ))
        let converted = try XCTUnwrap(AVAudioFormat(settings: RecordingMicrophoneFormat.captureSettings))
        let sample = try makeFloatAudioSampleBuffer(samples: [0.25, -0.25])
        let formats: [CMFormatDescription?] = [
            startup.formatDescription, bluetooth.formatDescription, converted.formatDescription, sample.formatDescription,
        ]
        XCTAssertEqual(formats.map(RecordingMicrophoneFormat.matches), [false, false, true, true])
    }

    func testMicrophoneFormatRejectsChangesEvenWhenRateOrSampleTypeStaysTheSame() throws {
        let integer = try XCTUnwrap(AVAudioFormat(
            commonFormat: .pcmFormatInt16, sampleRate: 48_000, channels: 1, interleaved: true
        ))
        let stereo = try makeFloatAudioSampleBuffer(samples: [0, 0.5], channelCount: 2)
        let planar = try makeFloatAudioSampleBuffer(samples: [0.5], isNonInterleaved: true)
        let bigEndian = try makeFloatAudioSampleBuffer(samples: [0.5], isBigEndian: true)
        XCTAssertFalse(RecordingMicrophoneFormat.matches(nil))
        XCTAssertFalse(RecordingMicrophoneFormat.matches(integer.formatDescription))
        XCTAssertFalse(RecordingMicrophoneFormat.matches(stereo.formatDescription))
        XCTAssertFalse(RecordingMicrophoneFormat.matches(planar.formatDescription))
        XCTAssertFalse(RecordingMicrophoneFormat.matches(bigEndian.formatDescription))
    }

    func testMicrophoneStopWarningCoversShortTakesAndUndeliveredLiveAlerts() {
        var watch = MicrophoneSampleWatch()
        XCTAssertFalse(watch.needsStopWarning(wroteAudio: false, showedAlert: false))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 0))
        XCTAssertTrue(watch.needsStopWarning(wroteAudio: false, showedAlert: false))
        XCTAssertFalse(watch.needsStopWarning(wroteAudio: true, showedAlert: false))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: true, now: 0.01))
        XCTAssertFalse(watch.needsStopWarning(wroteAudio: false, showedAlert: false))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 1))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 2))
        XCTAssertTrue(watch.shouldReport(sampleIsUsable: false, now: 3))
        XCTAssertTrue(watch.needsStopWarning(wroteAudio: true, showedAlert: false))
        XCTAssertFalse(watch.needsStopWarning(wroteAudio: false, showedAlert: true))
    }

    func testMicrophoneDurationCheckDetectsDoubledTrackButAllowsMuteAndOffset() {
        XCTAssertTrue(RecordingTimelineMath.microphoneTrackIsOverlong(60, recordingDuration: 30))
        XCTAssertFalse(RecordingTimelineMath.microphoneTrackIsOverlong(30, recordingDuration: 30))
        XCTAssertFalse(RecordingTimelineMath.microphoneTrackIsOverlong(5, recordingDuration: 30))
        XCTAssertFalse(RecordingTimelineMath.microphoneTrackIsOverlong(2.55, recordingDuration: 2))
        XCTAssertFalse(RecordingTimelineMath.microphoneTrackIsOverlong(3_602, recordingDuration: 3_600))
        XCTAssertFalse(RecordingTimelineMath.microphoneTrackIsOverlong(.infinity, recordingDuration: 30))
        XCTAssertFalse(RecordingTimelineMath.microphoneTrackIsOverlong(30, recordingDuration: 0))
    }

    func testMicrophoneWithoutUsableTimingIsReportedOnceAfterAnUnbrokenRunOfSamples() {
        var watch = MicrophoneSampleWatch()
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: true, now: 0))
        // One odd sample is dropped without a report, and a usable sample ends the run.
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 0.5))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 1.5))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: true, now: 2))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 2.5))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 3.5))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 4.25))
        XCTAssertTrue(watch.shouldReport(sampleIsUsable: false, now: 2.5 + MicrophoneSampleWatch.tolerance))
        // A recording reports it once, however long it lasts or however often it returns.
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 5))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: true, now: 5.5))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 6))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 7))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 8))
    }

    func testMicrophoneTimingRunDoesNotContinueAcrossAPauseOrMute() {
        var watch = MicrophoneSampleWatch()
        // No samples are looked at while paused or muted. An unusable sample just before a
        // long pause and one just after it are two odd samples, not a run.
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 10))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 1_510))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: true, now: 1_510.5))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 1_511))
        XCTAssertFalse(watch.shouldReport(
            sampleIsUsable: false,
            now: 1_511 + MicrophoneSampleWatch.longestGapInRun + 0.5
        ))
        // A run that starts after the pause is still reported.
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 1_513))
        XCTAssertFalse(watch.shouldReport(sampleIsUsable: false, now: 1_514))
        XCTAssertTrue(watch.shouldReport(sampleIsUsable: false, now: 1_514.5))
    }

    func testRecordingFailureClosesProcessingImmediatelyBeforePresentingAllErrors() {
        var events: [String] = []
        RecordingStopPresentation.finish(
            errors: ["Video save failed", "Webcam save failed"],
            dismissIndicator: { events.append($0 ? "closed" : "delayed") },
            showError: { events.append($0) }
        )
        XCTAssertEqual(events, ["closed", "Video save failed\n\nWebcam save failed"])
    }

    func testSuccessfulRecordingKeepsProcessingCompletionDelayWithoutAnAlert() {
        var dismissals: [Bool] = []
        RecordingStopPresentation.finish(
            errors: [],
            dismissIndicator: { dismissals.append($0) },
            showError: { XCTFail("Unexpected alert: \($0)") }
        )
        XCTAssertEqual(dismissals, [false])
    }

    func testAutomationSaveFailurePreservesPriorErrorAndOmitsRecoveryPath() {
        let kept = KeptUnfinishedRecording(url: URL(fileURLWithPath: "/Project/screen.mp4"), isInSaveFolder: false)
        let failure = RecordingStopPresentation.automationSaveError(previous: nil, kept: kept)
        XCTAssertEqual(failure.code, .internal)
        XCTAssertTrue(failure.message.contains("could not be saved"))
        XCTAssertTrue(failure.message.contains("temporary storage"))
        XCTAssertFalse(failure.message.contains(kept.url.path))

        let earlier = AutomationError(.permissionRequired, "Recording permission was lost.")
        XCTAssertEqual(RecordingStopPresentation.automationSaveError(previous: earlier, kept: nil), earlier)
    }

    func testWriterErrorDetailsStayLocalDuringCaptureAndAfterRecovery() throws {
        let file = URL(fileURLWithPath: "/Project/screen.mp4")
        let writer = NSError(domain: "Writer", code: -1, userInfo: [
            NSLocalizedDescriptionKey: "Cannot write \(file.path)"
        ])
        let kept = KeptUnfinishedRecording(url: file, isInSaveFolder: false)
        let stopped = RecordingStopPresentation.automationWriterFailure
        XCTAssertEqual(stopped.message, "The recording stopped because its file could not be written.")
        let recovered = RecordingStopPresentation.automationSaveError(previous: stopped, kept: kept)
        XCTAssertEqual(recovered.message, "\(stopped.message) \(kept.note(includingPath: false))")
        let alert = KeptUnfinishedRecording.saveFailureMessage(
            details: writer.localizedDescription, stoppedByFailure: true, kept: kept
        )
        XCTAssertTrue(alert.contains(writer.localizedDescription))

        for stoppedByWriter in [true, false] {
            let agent = try XCTUnwrap(RecordingStopPresentation.segmentSaveError(
                writer, forAutomation: true, stoppedByWriter: stoppedByWriter
            ) as? AutomationError)
            XCTAssertEqual(agent.code, .internal)
            XCTAssertFalse(agent.message.contains(file.path))
            let local = RecordingStopPresentation.segmentSaveError(
                writer, forAutomation: false, stoppedByWriter: stoppedByWriter
            )
            XCTAssertEqual(local.localizedDescription, writer.localizedDescription)
        }
    }

    func testWriterIsReleasedBeforeCleaningUpAnEmptyRecording() throws {
        let root = try makeUnfinishedRecordingFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let url = root.appendingPathComponent("screen.mp4")
        var writer: AVAssetWriter? = try AVAssetWriter(url: url, fileType: .mp4)
        let result = RecordingWriterResult.release(&writer)
        var removed: URL?

        XCTAssertThrowsError(try result.savedURL(at: url, hasWrittenVideoFrame: false, keepUnfinished: true) {
            XCTAssertNil(writer)
            removed = $0
        }) { error in
            XCTAssertEqual(error as? CaptureError, .noFrames)
        }
        XCTAssertEqual(removed, url)
    }

    func testFailedScreenWriterPassesFramesAndOriginalErrorToRecovery() {
        let url = URL(fileURLWithPath: "/Project/screen.mp4")
        let failure = NSError(domain: "Writer", code: -1)
        let result = RecordingWriterResult(status: .failed, error: failure)

        XCTAssertThrowsError(try result.savedURL(at: url, hasWrittenVideoFrame: true, keepUnfinished: true) { _ in
            XCTFail("Recovery must inspect the file before any cleanup")
        }) { error in
            let unfinished = error as? UnfinishedRecordingError
            XCTAssertEqual(unfinished?.fileURL, url)
            XCTAssertEqual(unfinished?.underlyingError as NSError?, failure)
        }
    }

    func testCompletedRecordingIsReturnedAndFailedWebcamOverlayIsRemoved() throws {
        let url = URL(fileURLWithPath: "/Project/camera.mp4")
        let completed = RecordingWriterResult(status: .completed, error: nil)
        XCTAssertEqual(try completed.savedURL(at: url, hasWrittenVideoFrame: true, keepUnfinished: false) { _ in
            XCTFail("A completed recording must stay in place")
        }, url)

        let failure = NSError(domain: "Writer", code: -1)
        let failed = RecordingWriterResult(status: .failed, error: failure)
        var removed: URL?
        XCTAssertThrowsError(try failed.savedURL(at: url, hasWrittenVideoFrame: true, keepUnfinished: false) {
            removed = $0
        }) { error in
            XCTAssertEqual(error as NSError, failure)
        }
        XCTAssertEqual(removed, url)
    }

    func testUnfinishedRecordingErrorDescribesWhyTheWriterFailed() {
        let url = URL(fileURLWithPath: "/Recordings/take.mp4")
        let failure = NSError(domain: "Writer", code: -1, userInfo: [NSLocalizedDescriptionKey: "The disk is full."])

        XCTAssertEqual(
            UnfinishedRecordingError(fileURL: url, underlyingError: failure).localizedDescription,
            "The disk is full."
        )
        XCTAssertEqual(
            UnfinishedRecordingError(fileURL: url, underlyingError: nil).localizedDescription,
            CaptureError.saveFailed.localizedDescription
        )
    }

    func testAnUnfinishedRecordingIsMovedToTheSaveFolderInsteadOfBeingDeleted() throws {
        let fileManager = FileManager.default
        let root = try makeUnfinishedRecordingFolder()
        defer { try? fileManager.removeItem(at: root) }
        let recording = root.appendingPathComponent("recording.mp4")
        let contents = Data([1, 2, 3])
        XCTAssertTrue(fileManager.createFile(atPath: recording.path, contents: contents))
        let destination = root.appendingPathComponent("Saved/TinyClips (unfinished).mp4")

        let kept = KeptUnfinishedRecording.keep(fileAt: recording, movingTo: destination, isTemporary: true)

        XCTAssertEqual(kept, KeptUnfinishedRecording(url: destination, isInSaveFolder: true))
        XCTAssertFalse(fileManager.fileExists(atPath: recording.path))
        XCTAssertEqual(try Data(contentsOf: destination), contents)
    }

    func testAnUnfinishedRecordingThatCannotBeMovedStaysWhereItIs() throws {
        let fileManager = FileManager.default
        let root = try makeUnfinishedRecordingFolder()
        defer { try? fileManager.removeItem(at: root) }
        let recording = root.appendingPathComponent("recording.mp4")
        XCTAssertTrue(fileManager.createFile(atPath: recording.path, contents: Data([1])))
        let unreachable = root.appendingPathComponent("Missing/TinyClips (unfinished).mp4")

        // Cleanup removes a temporary file after a day; a file in the save folder stays.
        XCTAssertEqual(
            KeptUnfinishedRecording.keep(fileAt: recording, movingTo: unreachable, isTemporary: true),
            KeptUnfinishedRecording(url: recording, isInSaveFolder: false)
        )
        XCTAssertEqual(
            KeptUnfinishedRecording.keep(fileAt: recording, movingTo: unreachable, isTemporary: false),
            KeptUnfinishedRecording(url: recording, isInSaveFolder: true)
        )
        XCTAssertTrue(fileManager.fileExists(atPath: recording.path))
    }

    func testAnUnfinishedRecordingWithNothingInItIsRemoved() throws {
        let fileManager = FileManager.default
        let root = try makeUnfinishedRecordingFolder()
        defer { try? fileManager.removeItem(at: root) }
        let empty = root.appendingPathComponent("empty.mp4")
        XCTAssertTrue(fileManager.createFile(atPath: empty.path, contents: Data()))
        let destination = root.appendingPathComponent("Saved/TinyClips (unfinished).mp4")

        XCTAssertNil(KeptUnfinishedRecording.keep(fileAt: empty, movingTo: destination, isTemporary: true))
        XCTAssertFalse(fileManager.fileExists(atPath: empty.path))
        XCTAssertNil(KeptUnfinishedRecording.keep(
            fileAt: root.appendingPathComponent("missing.mp4"),
            movingTo: destination,
            isTemporary: true
        ))
        XCTAssertFalse(fileManager.fileExists(atPath: destination.path))
    }

    func testAnUnfinishedRecordingWhoseSizeCannotBeReadIsKept() throws {
        let fileManager = FileManager.default
        let root = try makeUnfinishedRecordingFolder()
        defer { try? fileManager.removeItem(at: root) }
        let recording = root.appendingPathComponent("recording.mp4")
        let contents = Data([1, 2, 3])
        XCTAssertTrue(fileManager.createFile(atPath: recording.path, contents: contents))
        let destination = root.appendingPathComponent("Saved/TinyClips (unfinished).mp4")

        // Only a size that was read as zero means that nothing was recorded.
        let kept = try XCTUnwrap(KeptUnfinishedRecording.keep(
            fileAt: recording,
            movingTo: destination,
            isTemporary: true,
            fileManager: UnreadableAttributesFileManager()
        ))

        XCTAssertEqual(try Data(contentsOf: kept.url), contents)
    }

    func testUnfinishedRecordingNotesSayWhereTheFileIsWithoutGivingAnAgentThePath() {
        let saved = KeptUnfinishedRecording(
            url: URL(fileURLWithPath: "/Movies/TinyClips (unfinished).mp4"),
            isInSaveFolder: true
        )
        let temporary = KeptUnfinishedRecording(
            url: URL(fileURLWithPath: "/Temporary/TinyClips-take.mp4"),
            isInSaveFolder: false
        )
        let repair = "It is incomplete, so it may need a video repair tool to open."

        XCTAssertEqual(
            saved.note(includingPath: true),
            "The unfinished file was kept at /Movies/TinyClips (unfinished).mp4. \(repair)"
        )
        XCTAssertEqual(
            temporary.note(includingPath: true),
            "The unfinished file was kept for a day at /Temporary/TinyClips-take.mp4. \(repair)"
        )
        XCTAssertEqual(saved.note(includingPath: false), "The unfinished file was kept in the video save folder. \(repair)")
        XCTAssertEqual(
            temporary.note(includingPath: false),
            "The unfinished file was kept in temporary storage for a day. \(repair)"
        )

        // The reason before the note always ends as a sentence.
        let note = saved.note(includingPath: false)
        XCTAssertEqual(saved.appendingNote(to: "The writer failed", includingPath: false), "The writer failed. \(note)")
        XCTAssertEqual(saved.appendingNote(to: "The writer failed. ", includingPath: false), "The writer failed. \(note)")
        XCTAssertEqual(saved.appendingNote(to: "", includingPath: false), note)
    }

    func testVideoSaveFailureMessageSaysWhenTheRecordingStoppedByItselfAndWhatWasKept() {
        let kept = KeptUnfinishedRecording(
            url: URL(fileURLWithPath: "/Movies/TinyClips (unfinished).mp4"),
            isInSaveFolder: true
        )
        let note = kept.note(includingPath: true)

        XCTAssertEqual(
            KeptUnfinishedRecording.saveFailureMessage(details: "Cannot Save", stoppedByFailure: false, kept: nil),
            "Video save failed: Cannot Save"
        )
        XCTAssertEqual(
            KeptUnfinishedRecording.saveFailureMessage(details: "Cannot Save", stoppedByFailure: false, kept: kept),
            "Video save failed. \(note) Details: Cannot Save"
        )
        XCTAssertEqual(
            KeptUnfinishedRecording.saveFailureMessage(details: "Cannot Save", stoppedByFailure: true, kept: kept),
            "Recording stopped because the video file could not be written. \(note) Details: Cannot Save"
        )
        XCTAssertEqual(
            KeptUnfinishedRecording.saveFailureMessage(details: "Cannot Save", stoppedByFailure: true, kept: nil),
            "Recording stopped because the video file could not be written. No recording could be saved. Details: Cannot Save"
        )
    }

    func testSavedWebcamStaysInPlaceAndIsReportedOnScreenSaveFailure() throws {
        let root = try makeUnfinishedRecordingFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let file = root.appendingPathComponent("Saved/Take-webcam.mp4")
        try Data([1, 2, 3]).write(to: file)
        let webcam = try XCTUnwrap(RecoveredWebcam.keep(fileAt: file, movingTo: nil))
        XCTAssertEqual(webcam.url, file)
        XCTAssertTrue(webcam.isInSaveFolder)
        XCTAssertEqual(try Data(contentsOf: file), Data([1, 2, 3]))

        for stoppedByWriter in [true, false] {
            let message = KeptUnfinishedRecording.saveFailureMessage(
                details: "Cannot Save", stoppedByFailure: stoppedByWriter, kept: nil, webcam: webcam
            )
            XCTAssertTrue(message.contains(file.path))
            XCTAssertTrue(message.contains("Cannot Save"))
            XCTAssertFalse(message.contains("No recording could be saved"))
            XCTAssertFalse(message.contains("repair"))
        }
        let unfinished = KeptUnfinishedRecording(url: root.appendingPathComponent("screen.mp4"), isInSaveFolder: false)
        let message = KeptUnfinishedRecording.saveFailureMessage(
            details: "Cannot Save", stoppedByFailure: true, kept: unfinished, webcam: webcam
        )
        XCTAssertTrue(message.contains(unfinished.note(includingPath: true)))
        XCTAssertTrue(message.contains(file.path))
        XCTAssertFalse(webcam.note(includingPath: false).contains(root.path))
        XCTAssertTrue(webcam.note(includingPath: false).contains("video save folder"))
    }

    @MainActor
    func testDeferredVideoRecoverySavesWebcamWithoutOverwritingAndAddsItToRecent() async throws {
        let root = try makeUnfinishedRecordingFolder()
        let camera = TinyClipsTemporaryFiles.makeURL(fileExtension: "mp4")
        let screen = root.appendingPathComponent("Saved/Take.mp4")
        let existing = root.appendingPathComponent("Saved/Take-webcam.mp4")
        let expected = root.appendingPathComponent("Saved/Take-webcam 2.mp4")
        defer {
            RecentCaptureStore.shared.remove(url: expected)
            try? FileManager.default.removeItem(at: camera)
            try? FileManager.default.removeItem(at: root)
        }
        try Data([1]).write(to: existing)
        try Data([2]).write(to: camera)

        let webcam = await CaptureManager().recoverWebcam(at: camera, fromStudio: false, beside: screen)

        XCTAssertEqual(webcam?.url, expected)
        XCTAssertEqual(try Data(contentsOf: existing), Data([1]))
        XCTAssertEqual(try Data(contentsOf: expected), Data([2]))
        XCTAssertTrue(RecentCaptureStore.shared.items.contains { $0.path == expected.standardizedFileURL.path && $0.type == .video })
    }

    func testMissingOrEmptyWebcamIsNotReportedAsRecovered() throws {
        let root = try makeUnfinishedRecordingFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let file = root.appendingPathComponent("camera.mp4")
        let destination = root.appendingPathComponent("Saved/Take-webcam.mp4")
        XCTAssertNil(RecoveredWebcam.keep(fileAt: file, movingTo: destination))
        try Data().write(to: file)
        XCTAssertNil(RecoveredWebcam.keep(fileAt: file, movingTo: destination))
        XCTAssertFalse(FileManager.default.fileExists(atPath: destination.path))
    }

    /// A folder for one test, with a `Saved` folder in it for the unfinished file to move to.
    private func makeUnfinishedRecordingFolder() throws -> URL {
        let root = FileManager.default.temporaryDirectory
            .appendingPathComponent("UnfinishedRecordingTests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(
            at: root.appendingPathComponent("Saved", isDirectory: true),
            withIntermediateDirectories: true
        )
        return root
    }

    private func makeFloatAudioSampleBuffer(
        samples: [Float],
        channelCount: Int = 1,
        isNonInterleaved: Bool = false,
        isBigEndian: Bool = false,
        presentationTime: CMTime = CMTime(value: 1, timescale: 48_000)
    ) throws -> CMSampleBuffer {
        XCTAssertGreaterThan(channelCount, 0)
        XCTAssertTrue(samples.count.isMultiple(of: channelCount))

        var formatFlags: AudioFormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked
        if isNonInterleaved {
            formatFlags |= kAudioFormatFlagIsNonInterleaved
        }
        if isBigEndian {
            formatFlags |= kAudioFormatFlagIsBigEndian
        }
        let bytesPerSample = UInt32(MemoryLayout<Float>.stride)
        let interleavedChannels = isNonInterleaved ? 1 : channelCount
        var streamDescription = AudioStreamBasicDescription(
            mSampleRate: 48_000,
            mFormatID: kAudioFormatLinearPCM,
            mFormatFlags: formatFlags,
            mBytesPerPacket: bytesPerSample * UInt32(interleavedChannels),
            mFramesPerPacket: 1,
            mBytesPerFrame: bytesPerSample * UInt32(interleavedChannels),
            mChannelsPerFrame: UInt32(channelCount),
            mBitsPerChannel: 32,
            mReserved: 0
        )
        var formatDescription: CMAudioFormatDescription?
        let formatStatus = CMAudioFormatDescriptionCreate(
            allocator: kCFAllocatorDefault,
            asbd: &streamDescription,
            layoutSize: 0,
            layout: nil,
            magicCookieSize: 0,
            magicCookie: nil,
            extensions: nil,
            formatDescriptionOut: &formatDescription
        )
        XCTAssertEqual(formatStatus, noErr)

        let byteCount = samples.count * MemoryLayout<Float>.stride
        var blockBuffer: CMBlockBuffer?
        let blockStatus = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault,
            memoryBlock: nil,
            blockLength: byteCount,
            blockAllocator: kCFAllocatorDefault,
            customBlockSource: nil,
            offsetToData: 0,
            dataLength: byteCount,
            flags: kCMBlockBufferAssureMemoryNowFlag,
            blockBufferOut: &blockBuffer
        )
        XCTAssertEqual(blockStatus, noErr)

        var blockLength = 0
        var dataPointer: UnsafeMutablePointer<Int8>?
        let pointerStatus = CMBlockBufferGetDataPointer(
            try XCTUnwrap(blockBuffer),
            atOffset: 0,
            lengthAtOffsetOut: nil,
            totalLengthOut: &blockLength,
            dataPointerOut: &dataPointer
        )
        XCTAssertEqual(pointerStatus, noErr)
        XCTAssertEqual(blockLength, byteCount)
        let destination = UnsafeMutableRawPointer(try XCTUnwrap(dataPointer))
            .bindMemory(to: Float.self, capacity: samples.count)
        for index in samples.indices {
            destination[index] = isBigEndian
                ? Float(bitPattern: samples[index].bitPattern.byteSwapped)
                : samples[index]
        }

        let sampleCount = samples.count / channelCount
        var sampleBuffer: CMSampleBuffer?
        let sampleStatus = CMAudioSampleBufferCreateWithPacketDescriptions(
            allocator: kCFAllocatorDefault,
            dataBuffer: try XCTUnwrap(blockBuffer),
            dataReady: true,
            makeDataReadyCallback: nil,
            refcon: nil,
            formatDescription: try XCTUnwrap(formatDescription),
            sampleCount: sampleCount,
            presentationTimeStamp: presentationTime,
            packetDescriptions: nil,
            sampleBufferOut: &sampleBuffer
        )
        XCTAssertEqual(sampleStatus, noErr)
        return try XCTUnwrap(sampleBuffer)
    }

    private func floatSamples(from sampleBuffer: CMSampleBuffer) throws -> [Float] {
        let blockBuffer = try XCTUnwrap(sampleBuffer.dataBuffer)
        let sampleCount = blockBuffer.dataLength / MemoryLayout<Float>.stride
        var samples = [Float](repeating: 0, count: sampleCount)
        let status = samples.withUnsafeMutableBytes {
            CMBlockBufferCopyDataBytes(
                blockBuffer,
                atOffset: 0,
                dataLength: blockBuffer.dataLength,
                destination: $0.baseAddress!
            )
        }
        XCTAssertEqual(status, noErr)
        return samples
    }

    private func floatChannels(from sampleBuffer: CMSampleBuffer) throws -> [[Float]] {
        let formatDescription = try XCTUnwrap(CMSampleBufferGetFormatDescription(sampleBuffer))
        let streamDescription = try XCTUnwrap(
            CMAudioFormatDescriptionGetStreamBasicDescription(formatDescription)
        ).pointee
        let bufferCount = (streamDescription.mFormatFlags & kAudioFormatFlagIsNonInterleaved) != 0
            ? max(1, Int(streamDescription.mChannelsPerFrame))
            : 1
        let audioBufferListSize = MemoryLayout<AudioBufferList>.size
            + max(0, bufferCount - 1) * MemoryLayout<AudioBuffer>.size
        let audioBufferListMemory = UnsafeMutableRawPointer.allocate(
            byteCount: audioBufferListSize,
            alignment: MemoryLayout<AudioBufferList>.alignment
        )
        defer { audioBufferListMemory.deallocate() }

        let audioBufferList = audioBufferListMemory.assumingMemoryBound(to: AudioBufferList.self)
        var retainedBlockBuffer: CMBlockBuffer?
        let status = CMSampleBufferGetAudioBufferListWithRetainedBlockBuffer(
            sampleBuffer,
            bufferListSizeNeededOut: nil,
            bufferListOut: audioBufferList,
            bufferListSize: audioBufferListSize,
            blockBufferAllocator: nil,
            blockBufferMemoryAllocator: nil,
            flags: UInt32(kCMSampleBufferFlag_AudioBufferList_Assure16ByteAlignment),
            blockBufferOut: &retainedBlockBuffer
        )
        XCTAssertEqual(status, noErr)
        return try withExtendedLifetime(retainedBlockBuffer) {
            return try UnsafeMutableAudioBufferListPointer(audioBufferList).map { audioBuffer in
                let data = try XCTUnwrap(audioBuffer.mData)
                let sampleCount = Int(audioBuffer.mDataByteSize) / MemoryLayout<Float>.stride
                let samples = data.bindMemory(to: Float.self, capacity: sampleCount)
                return Array(UnsafeBufferPointer(start: samples, count: sampleCount))
            }
        }
    }

    func testPixelAlignedIsNoOpOnNonRetinaIntegralRect() {
        let sourceRect = CGRect(x: 10, y: 20, width: 300, height: 200)
        let region = CaptureRegion(sourceRect: sourceRect, displayID: 1, scaleFactor: 1)

        XCTAssertEqual(region.pixelAligned().sourceRect, sourceRect)
    }

    func testPixelAlignedKeepsAtLeastOneDevicePixel() {
        let region = CaptureRegion(
            sourceRect: CGRect(x: 5.1, y: 5.1, width: 0, height: 0),
            displayID: 1,
            scaleFactor: 2
        ).pixelAligned()

        XCTAssertEqual(region.pixelWidth, 1)
        XCTAssertEqual(region.pixelHeight, 1)
        XCTAssertEqual(region.sourceRect.width, 0.5)
        XCTAssertEqual(region.sourceRect.height, 0.5)
    }

    func testPixelAlignedRectIgnoresInvalidScaleFactor() {
        let sourceRect = CGRect(x: 1.5, y: 2.5, width: 10.5, height: 20.5)

        XCTAssertEqual(CaptureCoordinateMath.pixelAlignedRect(sourceRect, scaleFactor: 0), sourceRect)
    }

    func testWithScaleFactorReplacesScaleAndIgnoresInvalidValues() {
        let region = CaptureRegion(
            sourceRect: CGRect(x: 0, y: 0, width: 100, height: 50),
            displayID: 4,
            scaleFactor: 2
        )

        let rescaled = region.withScaleFactor(16.0 / 9.0)
        XCTAssertEqual(rescaled.scaleFactor, 16.0 / 9.0)
        XCTAssertEqual(rescaled.sourceRect, region.sourceRect)
        XCTAssertEqual(rescaled.displayID, 4)

        XCTAssertEqual(region.withScaleFactor(0).scaleFactor, 2)
        XCTAssertEqual(region.withScaleFactor(-1).scaleFactor, 2)
    }

    func testNonIntegralScaleStillProducesExactPixelMapping() {
        // Scaled Retina modes report a point/pixel ratio that is not 2.0.
        let scale = 2560.0 / 1440.0
        let region = CaptureRegion(
            sourceRect: CGRect(x: 412.3, y: 100.6, width: 100.25, height: 50.75),
            displayID: 9,
            scaleFactor: 2
        ).withScaleFactor(scale).pixelAligned()

        XCTAssertEqual(region.scaleFactor, scale)
        XCTAssertEqual(region.sourceRect.minX * scale, (region.sourceRect.minX * scale).rounded(), accuracy: 1e-9)
        XCTAssertEqual(CGFloat(region.pixelWidth), region.sourceRect.width * scale, accuracy: 1e-9)
        XCTAssertEqual(CGFloat(region.pixelHeight), region.sourceRect.height * scale, accuracy: 1e-9)
    }

    func testCropPixelRectMapsRegionIntoFullDisplayCapture() {
        let crop = CaptureCoordinateMath.cropPixelRect(
            forSourceRect: CGRect(x: 300.5, y: 200.5, width: 400, height: 301),
            contentOrigin: .zero,
            scaleFactor: 2,
            imagePixelSize: CGSize(width: 2880, height: 1800)
        )

        XCTAssertEqual(crop, CGRect(x: 601, y: 401, width: 800, height: 602))
    }

    func testCropPixelRectOffsetsByContentOriginAndClampsToImage() {
        let crop = CaptureCoordinateMath.cropPixelRect(
            forSourceRect: CGRect(x: 110, y: 60, width: 100, height: 100),
            contentOrigin: CGPoint(x: 10, y: 10),
            scaleFactor: 2,
            imagePixelSize: CGSize(width: 300, height: 200)
        )

        // Origin-relative pixel rect is (200, 100, 200, 200); the image is only 200 tall.
        XCTAssertEqual(crop, CGRect(x: 200, y: 100, width: 100, height: 100))
    }

    func testCropPixelRectIsNullWhenRegionFallsOutsideCapture() {
        let crop = CaptureCoordinateMath.cropPixelRect(
            forSourceRect: CGRect(x: 5000, y: 5000, width: 100, height: 100),
            contentOrigin: .zero,
            scaleFactor: 2,
            imagePixelSize: CGSize(width: 2880, height: 1800)
        )

        XCTAssertTrue(crop.isNull)
    }

    func testWindowFrameConversionChoosesMostOverlappingDisplayScale() {
        let displays = [
            CaptureDisplayGeometry(
                frame: CGRect(x: 0, y: 0, width: 1440, height: 900),
                scaleFactor: 2
            ),
            CaptureDisplayGeometry(
                frame: CGRect(x: 1440, y: 0, width: 1920, height: 1080),
                scaleFactor: 1
            ),
        ]

        let scale = CaptureCoordinateMath.scaleFactor(
            forWindowFrame: CGRect(x: 1300, y: 100, width: 500, height: 400),
            primaryDisplayHeight: 900,
            displays: displays
        )

        XCTAssertEqual(scale, 1)
    }

    func testWindowAreaChoosesLargestOverlapAndUsesDisplayLocalTopLeftCoordinates() {
        let displays = [
            CGRect(x: 0, y: 0, width: 100, height: 1000),
            CGRect(x: 100, y: 0, width: 1000, height: 3000),
        ]
        let window = CGRect(x: 0, y: -600, width: 150, height: 3000)

        let area = CaptureCoordinateMath.windowAreaGeometry(
            windowFrame: window,
            displayFrames: displays
        )

        XCTAssertEqual(area?.displayIndex, 1)
        XCTAssertEqual(area?.clippedFrame, CGRect(x: 100, y: 0, width: 50, height: 2400))
        XCTAssertEqual(area?.displayLocalRect, CGRect(x: 0, y: 600, width: 50, height: 2400))
        XCTAssertEqual(area?.wasClipped, true)
    }

    func testWindowAreaUsesDisplayOrderForTiesAndReturnsNilWithoutOverlap() {
        let displays = [
            CGRect(x: 0, y: 0, width: 100, height: 100),
            CGRect(x: 100, y: 0, width: 100, height: 100),
        ]

        let tied = CaptureCoordinateMath.windowAreaGeometry(
            windowFrame: CGRect(x: 50, y: 0, width: 100, height: 100),
            displayFrames: displays
        )

        XCTAssertEqual(tied?.displayIndex, 0)
        XCTAssertEqual(tied?.displayLocalRect, CGRect(x: 50, y: 0, width: 50, height: 100))
        XCTAssertTrue(tied?.wasClipped ?? false)
        XCTAssertNil(CaptureCoordinateMath.windowAreaGeometry(
            windowFrame: CGRect(x: -300, y: 0, width: 100, height: 100),
            displayFrames: displays
        ))
    }

    func testWindowScaleUsesOverlapAreaForVerticallyStackedDisplays() {
        let displays = [
            CaptureDisplayGeometry(
                frame: CGRect(x: 0, y: 0, width: 1000, height: 800),
                scaleFactor: 2
            ),
            CaptureDisplayGeometry(
                frame: CGRect(x: 0, y: 800, width: 1000, height: 800),
                scaleFactor: 1
            ),
        ]

        let scale = CaptureCoordinateMath.scaleFactor(
            forWindowFrame: CGRect(x: 100, y: -500, width: 800, height: 600),
            primaryDisplayHeight: 800,
            displays: displays
        )

        XCTAssertEqual(scale, 1)
    }

    func testPrimaryDisplayHeightUsesZeroOriginDisplayRegardlessOfOrder() {
        let height = CaptureCoordinateMath.primaryDisplayHeight(forDisplayFrames: [
            CGRect(x: -1920, y: 0, width: 1920, height: 1080),
            CGRect(x: 0, y: 0, width: 1440, height: 900),
        ])

        XCTAssertEqual(height, 900)
    }

    func testPrimaryDisplayHeightFallsBackToFirstDisplayAndZero() {
        XCTAssertEqual(
            CaptureCoordinateMath.primaryDisplayHeight(forDisplayFrames: [
                CGRect(x: 10, y: 20, width: 1920, height: 1080),
            ]),
            1080
        )
        XCTAssertEqual(CaptureCoordinateMath.primaryDisplayHeight(forDisplayFrames: []), 0)
    }

    func testWindowScaleFallsBackWhenNoDisplayOverlaps() {
        let scale = CaptureCoordinateMath.scaleFactor(
            forWindowFrame: CGRect(x: 2000, y: 2000, width: 100, height: 100),
            primaryDisplayHeight: 800,
            displays: [
                CaptureDisplayGeometry(
                    frame: CGRect(x: 0, y: 0, width: 1000, height: 800),
                    scaleFactor: 2
                ),
            ]
        )

        XCTAssertEqual(scale, 1)
    }

    func testMousePointMapsIntoCapturePixelsAndRejectsOutsidePoint() {
        let screenFrame = CGRect(x: 100, y: 50, width: 800, height: 600)
        let sourceRect = CGRect(x: 100, y: 50, width: 300, height: 200)

        let mapped = CaptureCoordinateMath.capturePoint(
            for: CGPoint(x: 250, y: 500),
            screenFrame: screenFrame,
            sourceRect: sourceRect,
            scaleFactor: 2
        )

        XCTAssertEqual(mapped, CGPoint(x: 100, y: 200))
        XCTAssertNil(
            CaptureCoordinateMath.capturePoint(
                for: CGPoint(x: 899, y: 649),
                screenFrame: screenFrame,
                sourceRect: sourceRect,
                scaleFactor: 2
            )
        )
    }

    func testScreenshotEditorEscapeTakesOneStepAtATimeBeforeClosing() {
        func action(annotation: Bool, textField: Bool, crop: Bool, selected: Bool = false) -> ScreenshotEditorEscapeAction {
            ScreenshotEditorEscapeAction.resolve(
                isEditingTextAnnotation: annotation,
                textFieldHasFocus: textField,
                hasCropSelection: crop,
                hasAnnotationSelection: selected
            )
        }

        XCTAssertEqual(action(annotation: true, textField: true, crop: true), .cancelTextAnnotation)
        XCTAssertEqual(action(annotation: true, textField: false, crop: false), .cancelTextAnnotation)
        XCTAssertEqual(action(annotation: false, textField: true, crop: true), .leaveTextField)
        XCTAssertEqual(action(annotation: false, textField: true, crop: false), .leaveTextField)
        XCTAssertEqual(action(annotation: false, textField: false, crop: true), .clearCropSelection)
        XCTAssertEqual(action(annotation: true, textField: true, crop: true, selected: true), .cancelTextAnnotation)
        XCTAssertEqual(action(annotation: false, textField: true, crop: false, selected: true), .leaveTextField)
        XCTAssertEqual(action(annotation: false, textField: false, crop: true, selected: true), .clearCropSelection)
        XCTAssertEqual(action(annotation: false, textField: false, crop: false, selected: true), .clearAnnotationSelection)
        XCTAssertEqual(action(annotation: false, textField: false, crop: false), .close)
    }

    func testScreenshotEditorEscapeConfirmsEveryCloseWhenEnabled() {
        func escape(unsaved: Bool, discardsCapture: Bool) -> ScreenshotEditorClosePrompt? {
            ScreenshotEditorClosePrompt.resolve(
                trigger: .escapeKey,
                confirmOnEscape: true,
                hasUnsavedChanges: unsaved,
                discardsUnsavedCapture: discardsCapture
            )
        }

        XCTAssertEqual(escape(unsaved: false, discardsCapture: false), .closeEditor)
        XCTAssertEqual(escape(unsaved: true, discardsCapture: false), .discardChanges)
        XCTAssertEqual(escape(unsaved: false, discardsCapture: true), .discardUnsavedCapture)
        XCTAssertEqual(escape(unsaved: true, discardsCapture: true), .discardUnsavedCapture)
        XCTAssertFalse(ScreenshotEditorClosePrompt.closeEditor.isDestructive)
        XCTAssertTrue(ScreenshotEditorClosePrompt.discardUnsavedCapture.isDestructive)
    }

    func testScreenshotEditorEscapeClosesWithoutPromptWhenConfirmationIsOff() {
        for unsaved in [false, true] {
            for discardsCapture in [false, true] {
                XCTAssertNil(
                    ScreenshotEditorClosePrompt.resolve(
                        trigger: .escapeKey,
                        confirmOnEscape: false,
                        hasUnsavedChanges: unsaved,
                        discardsUnsavedCapture: discardsCapture
                    )
                )
            }
        }
    }

    func testScreenshotEditorCloseCommandOnlyPromptsForUnsavedChanges() {
        for confirmOnEscape in [false, true] {
            XCTAssertNil(
                ScreenshotEditorClosePrompt.resolve(
                    trigger: .closeCommand,
                    confirmOnEscape: confirmOnEscape,
                    hasUnsavedChanges: false,
                    discardsUnsavedCapture: true
                )
            )
            XCTAssertEqual(
                ScreenshotEditorClosePrompt.resolve(
                    trigger: .closeCommand,
                    confirmOnEscape: confirmOnEscape,
                    hasUnsavedChanges: true,
                    discardsUnsavedCapture: false
                ),
                .discardChanges
            )
        }
    }

    func testCloseAllProtectsUnsavedCapturesRegardlessOfEscapePreference() {
        for confirmOnEscape in [false, true] {
            XCTAssertEqual(
                ScreenshotEditorClosePrompt.resolve(
                    trigger: .closeAll,
                    confirmOnEscape: confirmOnEscape,
                    hasUnsavedChanges: false,
                    discardsUnsavedCapture: true
                ),
                .discardUnsavedCapture
            )
        }
    }

    func testTrimmerEscapeConfirmsEveryCloseWhenEnabled() {
        func escape(unsaved: Bool, discardsCapture: Bool) -> TrimmerEscapePrompt? {
            TrimmerEscapePrompt.resolve(
                confirmOnEscape: true,
                hasUnsavedChanges: unsaved,
                discardsUnsavedCapture: discardsCapture
            )
        }

        XCTAssertEqual(escape(unsaved: false, discardsCapture: false), .closeTrimmer)
        XCTAssertEqual(escape(unsaved: true, discardsCapture: false), .discardChanges)
        XCTAssertEqual(escape(unsaved: false, discardsCapture: true), .discardUnsavedCapture)
        XCTAssertEqual(escape(unsaved: true, discardsCapture: true), .discardUnsavedCapture)
        XCTAssertFalse(TrimmerEscapePrompt.closeTrimmer.isDestructive)
        XCTAssertTrue(TrimmerEscapePrompt.discardChanges.isDestructive)
        XCTAssertTrue(TrimmerEscapePrompt.discardUnsavedCapture.isDestructive)
    }

    func testTrimmerEscapeClosesWithoutPromptWhenConfirmationIsOff() {
        for unsaved in [false, true] {
            for discardsCapture in [false, true] {
                XCTAssertNil(
                    TrimmerEscapePrompt.resolve(
                        confirmOnEscape: false,
                        hasUnsavedChanges: unsaved,
                        discardsUnsavedCapture: discardsCapture
                    )
                )
            }
        }
    }

    func testTrimmerEscapePromptNamesWhatIsDiscarded() {
        let prompt = TrimmerEscapePrompt.discardUnsavedCapture
        XCTAssertEqual(prompt.title(for: .video), "Discard recording?")
        XCTAssertEqual(prompt.confirmTitle(for: .video), "Discard Recording")
        XCTAssertEqual(prompt.title(for: .gif), "Discard GIF?")
        XCTAssertEqual(prompt.confirmTitle(for: .gif), "Discard GIF")
    }

    func testScreenshotEditorZoomClampsAndStepsThroughPresets() {
        XCTAssertEqual(ScreenshotEditorZoomMath.clamp(0.1), 0.25)
        XCTAssertEqual(ScreenshotEditorZoomMath.clamp(8), 4)
        XCTAssertEqual(ScreenshotEditorZoomMath.clamp(6, maximumScale: 6), 6)
        XCTAssertEqual(ScreenshotEditorZoomMath.steppedScale(from: 1, direction: 1), 1.25)
        XCTAssertEqual(ScreenshotEditorZoomMath.steppedScale(from: 1, direction: -1), 0.75)
        XCTAssertEqual(ScreenshotEditorZoomMath.steppedScale(from: 4, direction: 1, maximumScale: 6), 6)
        XCTAssertEqual(ScreenshotEditorZoomMath.steppedScale(from: 6, direction: -1, maximumScale: 6), 4)
    }

    func testScreenshotEditorNativeSizeZoomUsesBackingScale() {
        XCTAssertEqual(ScreenshotEditorZoomMath.nativeSizeScale(fitScale: 0.25, backingScale: 2), 2)
        XCTAssertEqual(ScreenshotEditorZoomMath.nativeSizeScale(fitScale: 0.5, backingScale: 2), 1)
        XCTAssertNil(ScreenshotEditorZoomMath.nativeSizeScale(fitScale: 0, backingScale: 2))
        XCTAssertNil(ScreenshotEditorZoomMath.nativeSizeScale(fitScale: .infinity, backingScale: 2))
    }

    func testScreenshotEditorZoomPreservesFocalPointAndClampsPan() {
        let adjusted = ScreenshotEditorZoomMath.focalAdjustedPan(
            .zero,
            oldScale: 1,
            newScale: 2,
            focalPoint: CGPoint(x: 75, y: 25),
            viewportSize: CGSize(width: 100, height: 100)
        )
        XCTAssertEqual(adjusted.width, -25)
        XCTAssertEqual(adjusted.height, 25)

        let clamped = ScreenshotEditorZoomMath.clampedPan(
            CGSize(width: -80, height: 90),
            contentSize: CGSize(width: 200, height: 160),
            viewportSize: CGSize(width: 100, height: 100)
        )
        XCTAssertEqual(clamped.width, -50)
        XCTAssertEqual(clamped.height, 30)
    }

    func testScreenshotEditorCropConvertsNormalizedRectToPixels() {
        let crop = ScreenshotEditorCropMath.pixelRect(
            for: CGRect(x: 0.125, y: 0.25, width: 0.5, height: 0.5),
            imageSize: CGSize(width: 1_000, height: 800)
        )

        XCTAssertEqual(crop, CGRect(x: 125, y: 200, width: 500, height: 400))
    }

    func testScreenshotEditorCropClampsBoundsAndRejectsEmptySelections() {
        let clamped = ScreenshotEditorCropMath.pixelRect(
            for: CGRect(x: -0.2, y: 0.25, width: 0.5, height: 1),
            imageSize: CGSize(width: 1_000, height: 800)
        )

        XCTAssertEqual(clamped, CGRect(x: 0, y: 200, width: 300, height: 600))
        XCTAssertNil(
            ScreenshotEditorCropMath.pixelRect(
                for: CGRect(x: 0.1255, y: 0.25, width: 0, height: 0.5),
                imageSize: CGSize(width: 1_000, height: 800)
            )
        )
    }

    func testCropWithoutSelectionResizesImageEdgesButLeavesTheInteriorForDrawing() {
        func mode(_ point: CGPoint, size: CGSize = CGSize(width: 400, height: 200)) -> CropDragMode {
            let tolerance = ScreenshotEditorCropMath.hitTolerance(forDisplaySize: size)
            return ScreenshotEditorCropMath.dragMode(at: point, selection: nil, tolerance: tolerance)
        }

        let image = CGRect(x: 0, y: 0, width: 1, height: 1)
        for handle in CropHandle.allCases {
            let point = ScreenshotEditorCropMath.handlePoint(handle, in: image)
            XCTAssertEqual(mode(point), .resize(handle))
        }

        // Just outside the image, grab a handle or draw from the margin between handles.
        XCTAssertEqual(mode(CGPoint(x: -0.01, y: 0.5)), .resize(.left))
        XCTAssertEqual(mode(CGPoint(x: -0.01, y: 0.25)), .create)
        XCTAssertEqual(mode(CGPoint(x: 0.25, y: -0.01)), .create)
        XCTAssertEqual(mode(CGPoint(x: 0.5, y: 0.5), size: CGSize(width: 20, height: 12)), .create)
    }

    func testCropDragModePrefersHandlesThenInteriorThenNewSelection() {
        let selection = CGRect(x: 0.2, y: 0.2, width: 0.4, height: 0.4)
        let tolerance = CGSize(width: 0.02, height: 0.02)
        func mode(_ x: CGFloat, _ y: CGFloat) -> CropDragMode {
            ScreenshotEditorCropMath.dragMode(at: CGPoint(x: x, y: y), selection: selection, tolerance: tolerance)
        }

        XCTAssertEqual(mode(0.21, 0.19), .resize(.topLeft))
        XCTAssertEqual(mode(0.61, 0.59), .resize(.bottomRight))
        XCTAssertEqual(mode(0.4, 0.21), .resize(.top))
        XCTAssertEqual(mode(0.19, 0.4), .resize(.left))
        XCTAssertEqual(mode(0.4, 0.4), .move)
        XCTAssertEqual(mode(0.8, 0.8), .create)
        // Level with the left edge but well below the selection: not a handle.
        XCTAssertEqual(mode(0.19, 0.9), .create)
        XCTAssertEqual(
            ScreenshotEditorCropMath.dragMode(at: CGPoint(x: 0.4, y: 0.4), selection: nil, tolerance: tolerance),
            .create
        )
    }

    func testCropDragModePicksCloserEdgeWhenSelectionIsSmallerThanTolerance() {
        let selection = CGRect(x: 0.5, y: 0.5, width: 0.01, height: 0.01)
        let tolerance = CGSize(width: 0.02, height: 0.02)

        XCTAssertEqual(
            ScreenshotEditorCropMath.dragMode(at: CGPoint(x: 0.512, y: 0.512), selection: selection, tolerance: tolerance),
            .resize(.bottomRight)
        )
        XCTAssertEqual(
            ScreenshotEditorCropMath.dragMode(at: CGPoint(x: 0.498, y: 0.498), selection: selection, tolerance: tolerance),
            .resize(.topLeft)
        )
    }

    func testCropHitToleranceIsMeasuredInScreenPoints() {
        let tolerance = ScreenshotEditorCropMath.hitTolerance(forDisplaySize: CGSize(width: 400, height: 200))
        XCTAssertEqual(tolerance.width, 0.02, accuracy: 1e-9)
        XCTAssertEqual(tolerance.height, 0.04, accuracy: 1e-9)

        let fallback = ScreenshotEditorCropMath.hitTolerance(forDisplaySize: .zero)
        XCTAssertGreaterThan(fallback.width, 0)
        XCTAssertGreaterThan(fallback.height, 0)
    }

    func testCropResizeMovesOnlyTheHandleEdgesFlipsAndClamps() {
        let selection = CGRect(x: 0.2, y: 0.2, width: 0.4, height: 0.4)

        assertRect(
            ScreenshotEditorCropMath.resized(selection, handle: .right, to: CGPoint(x: 0.8, y: 0.9)),
            CGRect(x: 0.2, y: 0.2, width: 0.6, height: 0.4)
        )
        assertRect(
            ScreenshotEditorCropMath.resized(selection, handle: .topLeft, to: CGPoint(x: 0.1, y: 0.3)),
            CGRect(x: 0.1, y: 0.3, width: 0.5, height: 0.3)
        )
        // Dragging the left edge past the right edge flips the selection.
        assertRect(
            ScreenshotEditorCropMath.resized(selection, handle: .left, to: CGPoint(x: 0.9, y: 0.5)),
            CGRect(x: 0.6, y: 0.2, width: 0.3, height: 0.4)
        )
        // Targets outside the image stop at its edges.
        assertRect(
            ScreenshotEditorCropMath.resized(selection, handle: .bottomRight, to: CGPoint(x: 1.5, y: -0.5)),
            CGRect(x: 0.2, y: 0, width: 0.8, height: 0.2)
        )
    }

    func testCropResizeWithLockedAspectKeepsShapeInsideImage() {
        let selection = CGRect(x: 0.2, y: 0.2, width: 0.4, height: 0.2)

        // The pointer asks for more height than fits; the result is the largest 2:1 rect available.
        assertRect(
            ScreenshotEditorCropMath.resized(
                selection,
                handle: .bottomRight,
                to: CGPoint(x: 0.5, y: 0.9),
                lockedAspect: 2
            ),
            CGRect(x: 0.2, y: 0.2, width: 0.8, height: 0.4)
        )
        assertRect(
            ScreenshotEditorCropMath.resized(
                selection,
                handle: .topLeft,
                to: CGPoint(x: 0.5, y: 0.3),
                lockedAspect: 2
            ),
            CGRect(x: 0.4, y: 0.3, width: 0.2, height: 0.1)
        )
    }

    func testCropMoveKeepsSizeAndStopsAtImageEdges() {
        let selection = CGRect(x: 0.2, y: 0.2, width: 0.4, height: 0.4)

        assertRect(
            ScreenshotEditorCropMath.moved(selection, by: CGSize(width: 0.1, height: -0.1)),
            CGRect(x: 0.3, y: 0.1, width: 0.4, height: 0.4)
        )
        assertRect(
            ScreenshotEditorCropMath.moved(selection, by: CGSize(width: 0.9, height: 0.9)),
            CGRect(x: 0.6, y: 0.6, width: 0.4, height: 0.4)
        )
        assertRect(
            ScreenshotEditorCropMath.moved(selection, by: CGSize(width: -1, height: -1)),
            CGRect(x: 0, y: 0, width: 0.4, height: 0.4)
        )
    }

    func testCropCreateNormalizesDirectionAndClampsToImage() {
        let imageSize = CGSize(width: 1_000, height: 500)

        assertRect(
            ScreenshotEditorCropMath.created(
                from: CGPoint(x: 0.6, y: 0.7),
                to: CGPoint(x: 0.2, y: 0.1),
                square: false,
                imageSize: imageSize
            ),
            CGRect(x: 0.2, y: 0.1, width: 0.4, height: 0.6)
        )
        assertRect(
            ScreenshotEditorCropMath.created(
                from: CGPoint(x: -0.5, y: 0.5),
                to: CGPoint(x: 2, y: 0.75),
                square: false,
                imageSize: imageSize
            ),
            CGRect(x: 0, y: 0.5, width: 1, height: 0.25)
        )
    }

    func testCropCreateWithShiftIsSquareInImagePixels() {
        let imageSize = CGSize(width: 1_000, height: 500)

        let square = ScreenshotEditorCropMath.created(
            from: CGPoint(x: 0.1, y: 0.1),
            to: CGPoint(x: 0.3, y: 0.2),
            square: true,
            imageSize: imageSize
        )
        assertRect(square, CGRect(x: 0.1, y: 0.1, width: 0.2, height: 0.4))
        XCTAssertEqual(square.width * imageSize.width, square.height * imageSize.height, accuracy: 1e-6)

        // Only 100 px remain below the start point, so the square stops growing there.
        let clamped = ScreenshotEditorCropMath.created(
            from: CGPoint(x: 0.1, y: 0.8),
            to: CGPoint(x: 0.9, y: 0.9),
            square: true,
            imageSize: imageSize
        )
        assertRect(clamped, CGRect(x: 0.1, y: 0.8, width: 0.1, height: 0.2))
    }

    func testCropSelectionUsabilityDependsOnOnScreenSize() {
        let displaySize = CGSize(width: 300, height: 200)

        XCTAssertFalse(
            ScreenshotEditorCropMath.isUsableSelection(
                CGRect(x: 0, y: 0, width: 0.01, height: 0.5),
                displaySize: displaySize
            )
        )
        XCTAssertTrue(
            ScreenshotEditorCropMath.isUsableSelection(
                CGRect(x: 0, y: 0, width: 0.02, height: 0.5),
                displaySize: displaySize
            )
        )
    }

    func testCropHandlePointsSitOnCornersAndEdgeMidpoints() {
        let selection = CGRect(x: 0.2, y: 0.2, width: 0.4, height: 0.4)

        let top = ScreenshotEditorCropMath.handlePoint(.top, in: selection)
        XCTAssertEqual(top.x, 0.4, accuracy: 1e-9)
        XCTAssertEqual(top.y, 0.2, accuracy: 1e-9)

        let bottomRight = ScreenshotEditorCropMath.handlePoint(.bottomRight, in: selection)
        XCTAssertEqual(bottomRight.x, 0.6, accuracy: 1e-9)
        XCTAssertEqual(bottomRight.y, 0.6, accuracy: 1e-9)

        XCTAssertEqual(CropHandle.allCases.filter(\.isCorner).count, 4)
    }

    func testCropKeyboardAdjustmentMovesAndGrowsInWholePixels() {
        // Dimensions that do not divide evenly, so normalized edges never land exactly on a pixel.
        let imageSize = CGSize(width: 1_237, height: 733)
        var selection = CGRect(x: 100.0 / 1_237, y: 50.0 / 733, width: 300.0 / 1_237, height: 200.0 / 733)
        func pixels() -> CGRect? {
            ScreenshotEditorCropMath.pixelRect(for: selection, imageSize: imageSize)
        }

        XCTAssertEqual(pixels(), CGRect(x: 100, y: 50, width: 300, height: 200))

        // Repeated one-pixel steps must not drift or widen the selection.
        for _ in 0..<50 {
            selection = ScreenshotEditorCropMath.adjusted(
                selection,
                movingBy: CGSize(width: 1, height: 0),
                imageSize: imageSize
            )
        }
        XCTAssertEqual(pixels(), CGRect(x: 150, y: 50, width: 300, height: 200))

        selection = ScreenshotEditorCropMath.adjusted(
            selection,
            growingBy: CGSize(width: -10, height: 5),
            imageSize: imageSize
        )
        XCTAssertEqual(pixels(), CGRect(x: 150, y: 50, width: 290, height: 205))
    }

    func testCropKeyboardAdjustmentStaysInsideImageAndKeepsOnePixel() {
        let imageSize = CGSize(width: 1_237, height: 733)
        var selection = CGRect(x: 150.0 / 1_237, y: 50.0 / 733, width: 290.0 / 1_237, height: 205.0 / 733)
        func pixels() -> CGRect? {
            ScreenshotEditorCropMath.pixelRect(for: selection, imageSize: imageSize)
        }

        selection = ScreenshotEditorCropMath.adjusted(
            selection,
            movingBy: CGSize(width: 5_000, height: 5_000),
            imageSize: imageSize
        )
        XCTAssertEqual(pixels(), CGRect(x: 947, y: 528, width: 290, height: 205))

        // Growing against the bottom-right corner pushes the origin back instead of stopping.
        selection = ScreenshotEditorCropMath.adjusted(
            selection,
            growingBy: CGSize(width: 10, height: 10),
            imageSize: imageSize
        )
        XCTAssertEqual(pixels(), CGRect(x: 937, y: 518, width: 300, height: 215))

        selection = ScreenshotEditorCropMath.adjusted(
            selection,
            growingBy: CGSize(width: 5_000, height: 5_000),
            imageSize: imageSize
        )
        XCTAssertEqual(pixels(), CGRect(x: 0, y: 0, width: 1_237, height: 733))

        selection = ScreenshotEditorCropMath.adjusted(
            selection,
            growingBy: CGSize(width: -5_000, height: -5_000),
            imageSize: imageSize
        )
        XCTAssertEqual(pixels(), CGRect(x: 0, y: 0, width: 1, height: 1))
    }

    func testEmojiAnnotationRectIsSquareInPixelsAndCentered() {
        let imageSize = CGSize(width: 2_000, height: 1_000)
        let side = EmojiAnnotationMath.defaultSidePixels(forImageSize: imageSize)
        XCTAssertEqual(side, 200)

        let rect = EmojiAnnotationMath.normalizedRect(
            centeredAt: CGPoint(x: 0.5, y: 0.5),
            sidePixels: side,
            imageSize: imageSize
        )
        XCTAssertEqual(rect.width * imageSize.width, 200, accuracy: 0.001)
        XCTAssertEqual(rect.height * imageSize.height, 200, accuracy: 0.001)
        XCTAssertEqual(rect.midX, 0.5, accuracy: 0.0001)
        XCTAssertEqual(rect.midY, 0.5, accuracy: 0.0001)

        XCTAssertEqual(EmojiAnnotationMath.clampSidePixels(2, imageSize: imageSize), emojiMinimumSidePixels)
        XCTAssertEqual(EmojiAnnotationMath.clampSidePixels(5_000, imageSize: imageSize), 1_000)
    }

    func testRotatableGeometryRotatesCornersAndHandleClockwise() {
        let size = CGSize(width: 1_000, height: 1_000)
        let rect = CGRect(x: 0.4, y: 0.4, width: 0.2, height: 0.2) // 200px square centered at (500, 500)

        let quarterTurn = RotatableAnnotationGeometry.corners(of: rect, rotation: .pi / 2, in: size)
        // Top-left (400, 400) rotates clockwise to the top-right position (600, 400).
        XCTAssertEqual(quarterTurn[0].x, 600, accuracy: 0.001)
        XCTAssertEqual(quarterTurn[0].y, 400, accuracy: 0.001)

        let handle = RotatableAnnotationGeometry.rotationHandle(for: rect, rotation: .pi / 2, in: size)
        let offset = RotatableAnnotationGeometry.rotationHandleOffset(forScaledHeight: 200)
        // Grip starts above the top edge and ends up to the right after a clockwise quarter turn.
        XCTAssertEqual(handle.x, 500 + 100 + offset, accuracy: 0.001)
        XCTAssertEqual(handle.y, 500, accuracy: 0.001)

        XCTAssertEqual(
            RotatableAnnotationGeometry.angle(from: CGPoint(x: 500, y: 500), to: CGPoint(x: 900, y: 500)),
            .pi / 2,
            accuracy: 0.0001
        )
        XCTAssertEqual(
            RotatableAnnotationGeometry.angle(from: CGPoint(x: 500, y: 500), to: CGPoint(x: 500, y: 100)),
            0,
            accuracy: 0.0001
        )
    }

    func testRotatableGeometryHitTestFollowsRotation() {
        let size = CGSize(width: 1_000, height: 500)
        // 100×100 px square centered at (500, 250).
        let rect = CGRect(x: 0.45, y: 0.4, width: 0.1, height: 0.2)

        // Unrotated: a point 65px to the right of center is outside the 50px half-width.
        XCTAssertFalse(RotatableAnnotationGeometry.contains(CGPoint(x: 565, y: 250), rect: rect, rotation: 0, in: size))
        // Rotated 45°, the corner reaches ~70px out along the diagonal, so the same point is inside.
        XCTAssertTrue(RotatableAnnotationGeometry.contains(CGPoint(x: 565, y: 250), rect: rect, rotation: .pi / 4, in: size))
        // Padding extends the hit area.
        XCTAssertTrue(RotatableAnnotationGeometry.contains(CGPoint(x: 565, y: 250), rect: rect, rotation: 0, in: size, padding: 20))
    }

    func testRotatableGeometryNormalizesAndSnapsAngles() {
        XCTAssertEqual(RotatableAnnotationGeometry.normalizedAngle(3 * .pi), .pi, accuracy: 0.0001)
        XCTAssertEqual(RotatableAnnotationGeometry.normalizedAngle(-3 * .pi), -.pi, accuracy: 0.0001)
        XCTAssertEqual(RotatableAnnotationGeometry.snapped(0.30, to: .pi / 12, shouldSnap: true), .pi / 12, accuracy: 0.0001)
        XCTAssertEqual(RotatableAnnotationGeometry.snapped(0.30, to: .pi / 12, shouldSnap: false), 0.30, accuracy: 0.0001)
    }

    func testEmojiExtractionAcceptsEmojiAndRejectsPlainText() {
        XCTAssertEqual(EmojiAnnotationMath.emoji(from: "😀"), "😀")
        XCTAssertEqual(EmojiAnnotationMath.emoji(from: "abc🚀"), "🚀")
        XCTAssertEqual(EmojiAnnotationMath.emoji(from: "❤️"), "❤️")
        XCTAssertEqual(EmojiAnnotationMath.emoji(from: "👍🏽"), "👍🏽")
        XCTAssertNil(EmojiAnnotationMath.emoji(from: "7"))
        XCTAssertNil(EmojiAnnotationMath.emoji(from: "hello"))
        XCTAssertNil(EmojiAnnotationMath.emoji(from: ""))
    }

    func testExportFrameLayoutSnapsToWholePixels() {
        // Fractional padding and preset ratios must not produce fractional frame
        // sizes or image origins when snapping to pixels: sub-pixel slivers at the
        // canvas edge render as white hairlines in formats without alpha (e.g. JPEG).
        let cases: [(padding: CGFloat, preset: ExportFramePreset, h: ExportHorizontalAlignment, v: ExportVerticalAlignment)] = [
            (10.4, .square, .center, .center),
            (12.75, .landscapeSixteenByNine, .trailing, .bottom),
            (7.2, .portraitNineBySixteen, .leading, .top),
            (0.5, .original, .center, .center),
        ]

        for testCase in cases {
            let imageSize = CGSize(width: 503, height: 331)
            let layout = ExportFrameLayout.make(
                imageSize: imageSize,
                padding: testCase.padding,
                preset: testCase.preset,
                horizontalAlignment: testCase.h,
                verticalAlignment: testCase.v,
                snapsToPixels: true
            )

            XCTAssertEqual(
                layout.frameSize.width.rounded(), layout.frameSize.width,
                "frame width must be integral for padding \(testCase.padding)"
            )
            XCTAssertEqual(
                layout.frameSize.height.rounded(), layout.frameSize.height,
                "frame height must be integral for padding \(testCase.padding)"
            )
            XCTAssertEqual(
                layout.imageRect.minX.rounded(), layout.imageRect.minX,
                "image origin x must be integral"
            )
            XCTAssertEqual(
                layout.imageRect.minY.rounded(), layout.imageRect.minY,
                "image origin y must be integral"
            )
            // The image must sit fully inside the frame.
            XCTAssertTrue(layout.frameSize.width >= layout.imageRect.maxX)
            XCTAssertTrue(layout.frameSize.height >= layout.imageRect.maxY)
        }
    }

    func testExportFrameLayoutSnapsCenteredImageOriginToWholePixels() {
        // Padding comes from a `step: 2` slider and the crop rect is `.integral`, so
        // the only fractional value the export path can produce is a centered origin
        // when the preset leaves an odd amount of extra space (e.g. 101 / 2 = 50.5).
        let imageSize = CGSize(width: 503, height: 331)

        // Extra horizontal space is 624 - 523 = 101 (odd).
        let landscape = ExportFrameLayout.make(
            imageSize: imageSize,
            padding: 10,
            preset: .landscapeSixteenByNine,
            horizontalAlignment: .center,
            verticalAlignment: .center,
            snapsToPixels: true
        )
        XCTAssertEqual(landscape.frameSize, CGSize(width: 624, height: 351))
        XCTAssertEqual(landscape.imageRect.origin, CGPoint(x: 61, y: 10))

        // Extra vertical space is 930 - 351 = 579 (odd).
        let portrait = ExportFrameLayout.make(
            imageSize: imageSize,
            padding: 10,
            preset: .portraitNineBySixteen,
            horizontalAlignment: .center,
            verticalAlignment: .center,
            snapsToPixels: true
        )
        XCTAssertEqual(portrait.frameSize, CGSize(width: 523, height: 930))
        XCTAssertEqual(portrait.imageRect.origin, CGPoint(x: 10, y: 300))

        // Even leftover space (523 - 351 = 172) is unchanged by the snap.
        let square = ExportFrameLayout.make(
            imageSize: imageSize,
            padding: 10,
            preset: .square,
            horizontalAlignment: .center,
            verticalAlignment: .center,
            snapsToPixels: true
        )
        XCTAssertEqual(square.frameSize, CGSize(width: 523, height: 523))
        XCTAssertEqual(square.imageRect.origin, CGPoint(x: 10, y: 96))

        for layout in [landscape, portrait, square] {
            XCTAssertEqual(layout.imageRect.size, imageSize)
            XCTAssertLessThanOrEqual(layout.imageRect.maxX, layout.frameSize.width)
            XCTAssertLessThanOrEqual(layout.imageRect.maxY, layout.frameSize.height)
        }
    }

    func testExportFrameLayoutKeepsFractionalGeometryForDisplay() {
        // The display-space preview path keeps fractional geometry so preview
        // padding and scaling stay proportional to point-scaled sizes.
        let layout = ExportFrameLayout.make(
            imageSize: CGSize(width: 503.5, height: 331.25),
            padding: 10.4,
            preset: .original,
            horizontalAlignment: .center,
            verticalAlignment: .center
        )

        XCTAssertEqual(layout.frameSize.width, 524.3, accuracy: 0.001)
        XCTAssertEqual(layout.frameSize.height, 352.05, accuracy: 0.001)
        XCTAssertEqual(layout.imageRect.minX, 10.4, accuracy: 0.001)
        XCTAssertEqual(layout.imageRect.minY, 10.4, accuracy: 0.001)
    }

    func testExportFrameLayoutGrowsOnlyOverflowingSides() {
        let overflow = AnnotationOverflowInsets(top: 0, left: 30, bottom: 0, right: 5)
        let layout = ExportFrameLayout.make(
            imageSize: CGSize(width: 100, height: 50),
            padding: 10,
            overflow: overflow,
            preset: .original,
            horizontalAlignment: .center,
            verticalAlignment: .center
        )
        // Left takes the overflow; the other sides keep the larger padding.
        XCTAssertEqual(layout.frameSize, CGSize(width: 140, height: 70))
        XCTAssertEqual(layout.imageRect.origin, CGPoint(x: 30, y: 10))
    }

    func testAnnotationOverflowFittingAddsMarginAndCaps() {
        let size = CGSize(width: 400, height: 200)
        let insets = AnnotationOverflowInsets.fitting(CGRect(x: -20, y: 10, width: 2000, height: 100), imageSize: size)
        XCTAssertEqual(insets.left, 28) // 20 past the edge + 8 margin
        XCTAssertEqual(insets.right, 400) // capped at the longer image side
        XCTAssertEqual(insets.top, 0)
        XCTAssertEqual(insets.bottom, 0)
        XCTAssertEqual(AnnotationOverflowInsets.fitting(CGRect(x: 10, y: 10, width: 50, height: 50), imageSize: size), .zero)
    }

    func testExportFrameLayoutPlacesImageAlongAvailableAxis() {
        let horizontalOrigins: [ExportHorizontalAlignment: CGPoint] = [
            .leading: CGPoint(x: 10, y: 10),
            .center: CGPoint(x: 35, y: 10),
            .trailing: CGPoint(x: 60, y: 10),
        ]
        let verticalOrigins: [ExportVerticalAlignment: CGPoint] = [
            .top: CGPoint(x: 10, y: 10),
            .center: CGPoint(x: 10, y: 35),
            .bottom: CGPoint(x: 10, y: 60),
        ]

        for horizontal in ExportHorizontalAlignment.allCases {
            let layout = ExportFrameLayout.make(
                imageSize: CGSize(width: 50, height: 100),
                padding: 10,
                preset: .square,
                horizontalAlignment: horizontal,
                verticalAlignment: .top
            )

            XCTAssertEqual(layout.frameSize, CGSize(width: 120, height: 120))
            XCTAssertEqual(layout.imageRect.origin, horizontalOrigins[horizontal])
        }

        for vertical in ExportVerticalAlignment.allCases {
            let layout = ExportFrameLayout.make(
                imageSize: CGSize(width: 100, height: 50),
                padding: 10,
                preset: .square,
                horizontalAlignment: .leading,
                verticalAlignment: vertical
            )

            XCTAssertEqual(layout.frameSize, CGSize(width: 120, height: 120))
            XCTAssertEqual(layout.imageRect.origin, verticalOrigins[vertical])
        }
    }

    func testPanoramaStitchesKnownVerticalShift() throws {
        let first = panoramaFrame(globalStartRow: 0)
        let second = panoramaFrame(globalStartRow: 20)

        let result = try PanoramaStitcher(limits: panoramaLimits()).stitch([first, second])

        XCTAssertEqual(result.frameCount, 2)
        XCTAssertEqual(result.outputHeight, 120)
    }

    func testPanoramaRejectsFramesWithoutCredibleAlignment() {
        let first = panoramaFrame(globalStartRow: 0)
        let unrelated = PanoramaFrame(
            width: 40,
            height: 100,
            pixels: [UInt8](repeating: 255, count: 40 * 100 * 4)
        )

        XCTAssertThrowsError(
            try PanoramaStitcher(limits: panoramaLimits()).stitch([first, unrelated])
        ) { error in
            XCTAssertEqual(error as? PanoramaCaptureError, .alignmentFailed)
        }
    }

    func testPanoramaSuppressesStationaryFooterCopies() throws {
        let first = panoramaFrame(globalStartRow: 0, fixedFooterHeight: 5)
        let second = panoramaFrame(globalStartRow: 20, fixedFooterHeight: 5)

        let result = try PanoramaStitcher(limits: panoramaLimits()).stitch([first, second])

        XCTAssertEqual(result.outputHeight, 120)
        XCTAssertEqual(redValue(in: result.image, x: 0, y: 95), UInt8((95 * 7) % 251))
        XCTAssertEqual(redValue(in: result.image, x: 0, y: 119), 32)
    }

    func testPanoramaKeepsOnlyFinalFloatingBadgeWithoutLosingContent() throws {
        for (shift, firstBadgeFrame, lastBadgeFrame, footerHeight) in [
            (4, 0, 2, 5), (4, 0, 2, 25), (20, 0, 2, 5), (37, 0, 2, 5),
            (20, 1, 2, 5), (20, 0, 1, 5), (20, 0, 2, 0)
        ] {
            let frames = (0..<3).map { index in
                panoramaFrame(
                    globalStartRow: index * shift,
                    fixedFooterHeight: footerHeight,
                    floatingBadge: index >= firstBadgeFrame && index <= lastBadgeFrame
                )
            }

            let result = try PanoramaStitcher(limits: panoramaLimits()).stitch(frames)

            let finalStart = 2 * shift
            XCTAssertEqual(result.frameCount, 3)
            XCTAssertEqual(result.outputHeight, 100 + finalStart)
            var expected = [UInt8](repeating: 255, count: 40 * result.outputHeight * 4)
            for y in 0..<result.outputHeight {
                for x in 0..<40 {
                    let index = (y * 40 + x) * 4
                    let value = y >= finalStart + 100 - footerHeight
                        ? UInt8(32) : UInt8((y * 7 + x * 13) % 251)
                    let isBadge = lastBadgeFrame == 2 && x >= 28 && x < 38
                        && y >= finalStart + 80 && y < finalStart + 90
                    expected[index] = isBadge ? 200 : value
                    expected[index + 1] = isBadge ? 30 : value
                    expected[index + 2] = isBadge ? 160 : value
                }
            }

            let data = try XCTUnwrap(result.image.dataProvider?.data)
            let bytes = try XCTUnwrap(CFDataGetBytePtr(data))
            XCTAssertEqual(
                Array(UnsafeBufferPointer(start: bytes, count: expected.count)),
                expected,
                "shift \(shift), badge frames \(firstBadgeFrame)...\(lastBadgeFrame), footer \(footerHeight)"
            )
        }
    }

    func testPanoramaEnforcesPeakMemoryBudget() {
        let first = panoramaFrame(globalStartRow: 0)
        let second = panoramaFrame(globalStartRow: 20)
        let limits = PanoramaCaptureLimits(
            maxFrames: 10,
            maxOutputHeight: 1_000,
            maxMemoryBytes: 70_000,
            noMovementTimeout: 8
        )

        XCTAssertThrowsError(try PanoramaStitcher(limits: limits).stitch([first, second])) { error in
            XCTAssertEqual(error as? PanoramaCaptureError, .memoryLimit)
        }
    }

    func testPanoramaKeepsPartialResultWhenMemoryLimitIsReached() throws {
        let frames = [
            panoramaFrame(globalStartRow: 0),
            panoramaFrame(globalStartRow: 20),
            panoramaFrame(globalStartRow: 40)
        ]
        let limits = PanoramaCaptureLimits(
            maxFrames: 10,
            maxOutputHeight: 1_000,
            maxMemoryBytes: 75_000,
            noMovementTimeout: 8
        )

        let result = try PanoramaStitcher(limits: limits).stitch(frames)

        XCTAssertTrue(result.reachedLimit)
        XCTAssertEqual(result.frameCount, 2)
        XCTAssertEqual(result.outputHeight, 120)
    }

    func testPanoramaKeepsPartialResultWhenOutputHeightIsReached() throws {
        let frames = [
            panoramaFrame(globalStartRow: 0),
            panoramaFrame(globalStartRow: 20),
            panoramaFrame(globalStartRow: 40)
        ]
        let limits = PanoramaCaptureLimits(
            maxFrames: 10,
            maxOutputHeight: 130,
            maxMemoryBytes: 2_000_000,
            noMovementTimeout: 8
        )

        let result = try PanoramaStitcher(limits: limits).stitch(frames)

        XCTAssertTrue(result.reachedLimit)
        XCTAssertEqual(result.outputHeight, 120)
    }

    func testPanoramaMemoryUseDoesNotGrowWithFrameCount() {
        // Peak memory tracks the stitched output plus the retained and incoming frames, so a
        // long capture of a modest region must stay well inside the default budget.
        let width = 2_400
        let height = 1_800
        let frameBytes = Int64(width) * Int64(height) * 4
        let shiftPerFrame = 200
        let outputHeight = height + shiftPerFrame * 200
        let outputBytes = Int64(width) * Int64(outputHeight) * 4

        XCTAssertLessThanOrEqual(
            outputBytes * 2 + frameBytes * 2,
            PanoramaCaptureLimits.default.maxMemoryBytes
        )
        XCTAssertLessThanOrEqual(outputHeight, PanoramaCaptureLimits.default.maxOutputHeight)
    }

    func testPanoramaPrefersSmallestShiftOnRepeatingContent() throws {
        // A page of repeating rows aliases at shift + N * period; picking a later
        // alias duplicates rows that are already committed.
        let first = repeatingPanoramaFrame(globalStartRow: 0, period: 30)
        let second = repeatingPanoramaFrame(globalStartRow: 20, period: 30)

        let result = try PanoramaStitcher(limits: panoramaLimits()).stitch([first, second])

        XCTAssertEqual(result.frameCount, 2)
        XCTAssertEqual(result.outputHeight, 120)
    }

    func testPanoramaAlignsSmallScrollSteps() throws {
        // Slow scrolling advances only a few pixels per frame, which must not be
        // rounded up to a larger shift.
        let first = panoramaFrame(globalStartRow: 0)
        let second = panoramaFrame(globalStartRow: 4)

        let result = try PanoramaStitcher(limits: panoramaLimits()).stitch([first, second])

        XCTAssertEqual(result.outputHeight, 104)
    }

    func testPanoramaRejectsScrollJumpsWithoutClearOverlapAboveDeferredBottomUI() {
        XCTAssertNil(PanoramaAccumulator.estimateVerticalShift(
            previous: panoramaFrame(globalStartRow: 0),
            current: panoramaFrame(globalStartRow: 76)
        ))
    }

    func testTimelineExcludesCompletedAndActivePauses() {
        let timeline = RecordingTimelineMath.timelineTime(
            now: CMTime(seconds: 20, preferredTimescale: 600),
            firstSampleTime: CMTime(seconds: 5, preferredTimescale: 600),
            totalPausedDuration: CMTime(seconds: 3, preferredTimescale: 600),
            pauseStartedAt: CMTime(seconds: 18, preferredTimescale: 600)
        )

        XCTAssertEqual(timeline.seconds, 10, accuracy: 0.0001)
    }

    func testTimelinePauseAccumulationAndTimestampAdjustment() {
        let accumulated = RecordingTimelineMath.accumulatedPauseDuration(
            CMTime(seconds: 2, preferredTimescale: 600),
            pauseStartedAt: CMTime(seconds: 10, preferredTimescale: 600),
            resumedAt: CMTime(seconds: 14.5, preferredTimescale: 600)
        )
        let adjusted = RecordingTimelineMath.adjustedTimestamp(
            CMTime(seconds: 20, preferredTimescale: 600),
            totalPausedDuration: accumulated
        )

        XCTAssertEqual(accumulated.seconds, 6.5, accuracy: 0.0001)
        XCTAssertEqual(adjusted.seconds, 13.5, accuracy: 0.0001)
    }

    private func panoramaFrame(
        globalStartRow: Int,
        fixedFooterHeight: Int = 0,
        floatingBadge: Bool = false
    ) -> PanoramaFrame {
        let width = 40
        let height = 100
        var pixels = [UInt8](repeating: 255, count: width * height * 4)
        for y in 0..<height {
            for x in 0..<width {
                let index = (y * width + x) * 4
                let isFooter = fixedFooterHeight > 0 && y >= height - fixedFooterHeight
                let value = isFooter
                    ? UInt8(32)
                    : UInt8(((globalStartRow + y) * 7 + x * 13) % 251)
                let isBadge = floatingBadge && x >= 28 && x < 38 && y >= 80 && y < 90
                pixels[index] = isBadge ? 200 : value
                pixels[index + 1] = isBadge ? 30 : value
                pixels[index + 2] = isBadge ? 160 : value
                pixels[index + 3] = 255
            }
        }
        return PanoramaFrame(width: width, height: height, pixels: pixels)
    }

    func testPanoramaAlignsPeriodicContentAcrossShiftSizes() {
        let width = 320
        let height = 900
        let period = 100
        func makeFrame(globalStartRow: Int) -> PanoramaFrame {
            var pixels = [UInt8](repeating: 255, count: width * height * 4)
            for y in 0..<height {
                let row = globalStartRow + y
                let band = (row % period) < period / 2 ? 40 : 210
                for x in 0..<width {
                    let index = (y * width + x) * 4
                    let value = UInt8(min(255, max(0, band + ((row % 7) * 3) + ((x % 11) * 2))))
                    pixels[index] = value
                    pixels[index + 1] = value
                    pixels[index + 2] = value
                    pixels[index + 3] = 255
                }
            }
            return PanoramaFrame(width: width, height: height, pixels: pixels)
        }

        let base = makeFrame(globalStartRow: 0)
        for trueShift in [6, 37, 120, 480] {
            let alignment = PanoramaAccumulator.estimateVerticalShift(
                previous: base,
                current: makeFrame(globalStartRow: trueShift)
            )
            XCTAssertEqual(alignment?.shift, trueShift, "shift \(trueShift) misaligned")
        }
    }

    private func repeatingPanoramaFrame(globalStartRow: Int, period: Int) -> PanoramaFrame {
        let width = 40
        let height = 100
        var pixels = [UInt8](repeating: 255, count: width * height * 4)
        for y in 0..<height {
            let row = (globalStartRow + y) % period
            for x in 0..<width {
                let index = (y * width + x) * 4
                let value = UInt8((row * 8 + x * 3) % 251)
                pixels[index] = value
                pixels[index + 1] = value
                pixels[index + 2] = value
                pixels[index + 3] = 255
            }
        }
        return PanoramaFrame(width: width, height: height, pixels: pixels)
    }

    private func panoramaLimits() -> PanoramaCaptureLimits {
        PanoramaCaptureLimits(
            maxFrames: 10,
            maxOutputHeight: 1_000,
            maxMemoryBytes: 2_000_000,
            noMovementTimeout: 8
        )
    }

    private func assertRect(
        _ actual: CGRect,
        _ expected: CGRect,
        accuracy: CGFloat = 1e-9,
        file: StaticString = #filePath,
        line: UInt = #line
    ) {
        XCTAssertEqual(actual.origin.x, expected.origin.x, accuracy: accuracy, "x", file: file, line: line)
        XCTAssertEqual(actual.origin.y, expected.origin.y, accuracy: accuracy, "y", file: file, line: line)
        XCTAssertEqual(actual.width, expected.width, accuracy: accuracy, "width", file: file, line: line)
        XCTAssertEqual(actual.height, expected.height, accuracy: accuracy, "height", file: file, line: line)
    }

    private func redValue(in image: CGImage, x: Int, y: Int) -> UInt8? {
        guard let data = image.dataProvider?.data,
              let bytes = CFDataGetBytePtr(data) else {
            return nil
        }
        return bytes[(y * image.width + x) * 4]
    }

    // MARK: - Window picker hit testing

    func testWindowPickerParsesWindowServerListInFrontToBackOrder() {
        let info: [[String: Any]] = [
            [kCGWindowNumber as String: 30, kCGWindowLayer as String: 0, kCGWindowAlpha as String: 1.0],
            [kCGWindowNumber as String: 10, kCGWindowLayer as String: 3, kCGWindowAlpha as String: 0.5],
            [kCGWindowLayer as String: 0],
            [kCGWindowNumber as String: 20],
        ]

        let entries = WindowPickerHitTesting.entries(fromWindowInfo: info)

        XCTAssertEqual(entries, [
            .init(windowID: 30, layer: 0, alpha: 1),
            .init(windowID: 10, layer: 3, alpha: 0.5),
            .init(windowID: 20, layer: 0, alpha: 1),
        ])
    }

    func testWindowPickerZOrderSkipsInvisibleWindows() {
        let entries: [WindowPickerHitTesting.WindowListEntry] = [
            .init(windowID: 7, layer: 0, alpha: 0),
            .init(windowID: 3, layer: 0, alpha: 1),
            .init(windowID: 5, layer: 0, alpha: 0.9),
        ]

        let zOrder = WindowPickerHitTesting.zOrder(from: entries)

        XCTAssertNil(zOrder[7])
        XCTAssertEqual(zOrder[3], 1)
        XCTAssertEqual(zOrder[5], 2)
    }

    func testWindowPickerSortsCandidatesFrontToBackAndDropsUnlistedWindows() {
        // ScreenCaptureKit order (arbitrary) vs. Window Server order (front-to-back).
        let candidates: [CGWindowID] = [11, 22, 33, 44]
        let zOrder: [CGWindowID: Int] = [33: 0, 11: 4, 22: 2]

        let sorted = WindowPickerHitTesting.frontToBack(candidates, windowID: { $0 }, zOrder: zOrder)

        XCTAssertEqual(sorted, [33, 22, 11])
    }

    func testWindowPickerKeepsOriginalOrderWithoutWindowServerList() {
        let candidates: [CGWindowID] = [11, 22, 33]

        XCTAssertEqual(WindowPickerHitTesting.frontToBack(candidates, windowID: { $0 }, zOrder: [:]), candidates)
    }

    func testWindowPickerHitTestPicksTopmostOverlappingWindow() {
        // A small front window sitting on top of a large back window.
        let frontToBack = [
            CGRect(x: 100, y: 100, width: 200, height: 200),
            CGRect(x: 0, y: 0, width: 1000, height: 800),
        ]

        XCTAssertEqual(WindowPickerHitTesting.topmostIndex(in: frontToBack, containing: CGPoint(x: 150, y: 150)), 0)
        XCTAssertEqual(WindowPickerHitTesting.topmostIndex(in: frontToBack, containing: CGPoint(x: 500, y: 500)), 1)
        XCTAssertNil(WindowPickerHitTesting.topmostIndex(in: frontToBack, containing: CGPoint(x: 1500, y: 500)))
    }

    func testWindowPickerCyclesAndWraps() {
        XCTAssertEqual(WindowPickerHitTesting.cycledIndex(current: nil, count: 3, forward: true), 0)
        XCTAssertEqual(WindowPickerHitTesting.cycledIndex(current: nil, count: 3, forward: false), 2)
        XCTAssertEqual(WindowPickerHitTesting.cycledIndex(current: 2, count: 3, forward: true), 0)
        XCTAssertEqual(WindowPickerHitTesting.cycledIndex(current: 0, count: 3, forward: false), 2)
        XCTAssertEqual(WindowPickerHitTesting.cycledIndex(current: 1, count: 3, forward: true), 2)
        XCTAssertNil(WindowPickerHitTesting.cycledIndex(current: nil, count: 0, forward: true))
    }

    func testWindowPickerLabelScreenPrefersScreenContainingWindowCenter() {
        let screens = [
            CGRect(x: 0, y: 0, width: 1440, height: 900),
            CGRect(x: 1440, y: 0, width: 1920, height: 1080),
        ]

        // Centre on the second screen, though it straddles both.
        let straddling = CGRect(x: 1000, y: 100, width: 1200, height: 600)
        XCTAssertEqual(WindowPickerHitTesting.labelScreenIndex(for: straddling, screenFrames: screens), 1)

        // Centre falls in a gap below the first screen: use the largest overlap.
        let belowFirst = CGRect(x: 100, y: 800, width: 400, height: 400)
        XCTAssertEqual(WindowPickerHitTesting.labelScreenIndex(for: belowFirst, screenFrames: screens), 0)

        XCTAssertNil(WindowPickerHitTesting.labelScreenIndex(
            for: CGRect(x: 5000, y: 5000, width: 10, height: 10),
            screenFrames: screens
        ))
    }

    func testWindowPickerPixelSizeUsesBackingScale() {
        let frame = CGRect(x: 0, y: 0, width: 800, height: 600)

        XCTAssertEqual(WindowPickerHitTesting.pixelSizeText(for: frame, scale: 2), "1600 × 1200")
        XCTAssertEqual(WindowPickerHitTesting.pixelSizeText(for: frame, scale: 1), "800 × 600")
    }
}

/// A snap content source whose lookups block until the test releases them, like a slow app.
private final class DelayedSnapSource: RegionSnapContentSource, @unchecked Sendable {
    var onReady: (() -> Void)?
    private let elements: (CGPoint) -> [RegionSnapElement]
    private let looking = DispatchSemaphore(value: 0)
    private let gate = DispatchSemaphore(value: 0)

    init(elements: @escaping (CGPoint) -> [RegionSnapElement]) {
        self.elements = elements
    }

    func chain(in window: RegionSnapWindow, at point: CGPoint) -> [RegionSnapElement]? {
        looking.signal()
        gate.wait()
        return elements(point)
    }

    func waitUntilLooking(file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertEqual(looking.wait(timeout: .now() + 5), .success, file: file, line: line)
    }

    func release() {
        gate.signal()
    }

    func stop() {}
}

/// Collects probe results on the main thread and hands them out in order.
private final class SnapResults {
    private var results: [RegionSnapProbe.Result] = []
    private var consumed = 0
    private var arrival: XCTestExpectation?

    func append(_ result: RegionSnapProbe.Result) {
        results.append(result)
        arrival?.fulfill()
        arrival = nil
    }

    func next(_ testCase: XCTestCase, file: StaticString = #filePath, line: UInt = #line) -> RegionSnapProbe.Result {
        if consumed == results.count {
            let arrival = testCase.expectation(description: "snap result")
            self.arrival = arrival
            testCase.wait(for: [arrival], timeout: 5)
        }
        guard consumed < results.count else {
            XCTFail("No snap result arrived", file: file, line: line)
            return RegionSnapProbe.Result(token: -1, point: .zero, target: nil)
        }
        consumed += 1
        return results[consumed - 1]
    }
}

/// Stands in for window capture and analysis: each analysis runs until the test releases it,
/// recording how many ran at once and, as soon as it happens, which were cancelled.
private final class GatedSnapAnalyzer: @unchecked Sendable {
    private let lock = NSLock()
    private let startSignal = DispatchSemaphore(value: 0)
    private var continuations: [CGWindowID: CheckedContinuation<Void, Never>] = [:]
    private var running = 0
    private var startedIDs: [CGWindowID] = []
    private var cancelledIDs: [CGWindowID] = []
    private var mostRunning = 0

    var started: [CGWindowID] { lock.withLock { startedIDs } }
    var cancelled: [CGWindowID] { lock.withLock { cancelledIDs } }
    var maxRunning: Int { lock.withLock { mostRunning } }

    func analyze(_ windowID: CGWindowID) async -> RegionSnapPixelAnalysis? {
        await withTaskCancellationHandler {
            await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
                lock.withLock {
                    startedIDs.append(windowID)
                    continuations[windowID] = continuation
                    running += 1
                    mostRunning = max(mostRunning, running)
                }
                startSignal.signal()
            }
        } onCancel: {
            lock.withLock { cancelledIDs.append(windowID) }
        }
        lock.withLock { running -= 1 }
        return nil
    }

    func waitForStart(file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertEqual(startSignal.wait(timeout: .now() + 5), .success, file: file, line: line)
    }

    /// A start would follow a release within milliseconds, so a short wait is enough to see none.
    func expectNoStart(file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertEqual(startSignal.wait(timeout: .now() + 0.3), .timedOut, file: file, line: line)
    }

    func release(_ windowID: CGWindowID) {
        lock.withLock { continuations.removeValue(forKey: windowID) }?.resume()
    }
}

/// A file manager that cannot read any file's attributes, as when access to them is denied.
private final class UnreadableAttributesFileManager: FileManager {
    override func attributesOfItem(atPath path: String) throws -> [FileAttributeKey: Any] {
        throw CocoaError(.fileReadNoPermission)
    }
}
