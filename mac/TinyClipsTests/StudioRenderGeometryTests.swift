import AVFoundation
import CoreImage
import XCTest
@testable import TinyClips

final class StudioRenderGeometryTests: XCTestCase {
    func testDisplayRotationIsConvertedToCoreImageBeforeCropping() {
        let size = CGSize(width: 200, height: 100)
        let rotations: [(StudioRenderAffineTransform, CGPoint, CGPoint)] = [
            (.identity, CGPoint(x: 0, y: 100), CGPoint(x: 200, y: 0)),
            (.init(a: 0, b: 1, c: -1, d: 0, tx: 100, ty: 0), CGPoint(x: 100, y: 200), .zero),
            (.init(a: -1, b: 0, c: 0, d: -1, tx: 200, ty: 100), CGPoint(x: 200, y: 0), CGPoint(x: 0, y: 100)),
            (.init(a: 0, b: -1, c: 1, d: 0, tx: 0, ty: 200), .zero, CGPoint(x: 100, y: 200)),
        ]
        for (preferred, topLeft, bottomRight) in rotations {
            let transform = StudioRenderGeometry.sourceOrientationTransform(preferred: preferred, sourceSize: size)
            XCTAssertEqual(transform.applying(to: CGPoint(x: 0, y: 100)), topLeft)
            XCTAssertEqual(transform.applying(to: CGPoint(x: 200, y: 0)), bottomRight)
        }
    }

    func testConvertsTopLeftRectToCoreImageRect() {
        let rect = StudioRect(x: 10, y: 20, width: 300, height: 120)
        let converted = StudioRenderGeometry.ciRect(forTopLeftRect: rect, renderSize: CGSize(width: 800, height: 600))

        XCTAssertEqual(converted.origin.x, 10, accuracy: 1e-6)
        XCTAssertEqual(converted.origin.y, 460, accuracy: 1e-6)
        XCTAssertEqual(converted.width, 300, accuracy: 1e-6)
        XCTAssertEqual(converted.height, 120, accuracy: 1e-6)
    }

    func testBuildsSourceCropRectInBottomLeftSpace() {
        let crop = StudioRect(x: 0.25, y: 0.1, width: 0.5, height: 0.4)
        let rect = StudioRenderGeometry.sourceCropRect(source: crop, naturalSize: CGSize(width: 1920, height: 1080))

        XCTAssertEqual(rect.origin.x, 480, accuracy: 1e-6)
        XCTAssertEqual(rect.origin.y, 540, accuracy: 1e-6)
        XCTAssertEqual(rect.width, 960, accuracy: 1e-6)
        XCTAssertEqual(rect.height, 432, accuracy: 1e-6)
    }

    func testSourceToDestinationTransformMapsCropCornersAndMirrorsWhenRequested() {
        let sourceSize = CGSize(width: 1000, height: 500)
        let crop = StudioRect(x: 0.2, y: 0.1, width: 0.5, height: 0.4)
        let destination = StudioRect(x: 100, y: 50, width: 300, height: 200)
        let renderSize = CGSize(width: 800, height: 600)

        let transform = StudioRenderGeometry.sourceToDestinationTransform(
            sourceSize: sourceSize,
            sourceCrop: crop,
            destinationRect: destination,
            renderSize: renderSize,
            mirrored: false
        )
        let mirrored = StudioRenderGeometry.sourceToDestinationTransform(
            sourceSize: sourceSize,
            sourceCrop: crop,
            destinationRect: destination,
            renderSize: renderSize,
            mirrored: true
        )

        let cropRect = StudioRenderGeometry.sourceCropRect(source: crop, naturalSize: sourceSize)
        XCTAssertEqual(transform.applying(to: cropRect.origin).x, 100, accuracy: 1e-6)
        XCTAssertEqual(transform.applying(to: cropRect.origin).y, 350, accuracy: 1e-6)
        XCTAssertEqual(transform.applying(to: CGPoint(x: cropRect.maxX, y: cropRect.maxY)).x, 400, accuracy: 1e-6)
        XCTAssertEqual(transform.applying(to: CGPoint(x: cropRect.maxX, y: cropRect.maxY)).y, 550, accuracy: 1e-6)

        XCTAssertEqual(mirrored.applying(to: cropRect.origin).x, 400, accuracy: 1e-6)
        XCTAssertEqual(mirrored.applying(to: CGPoint(x: cropRect.maxX, y: cropRect.minY)).x, 100, accuracy: 1e-6)
    }

    func testGradientDirectionDisplayClampsBeforeIntegerConversion() {
        for (stored, expected) in [(1e20, 360), (-1e20, 0), (Double.infinity, 45), (Double.nan, 45), (123, 123)] {
            XCTAssertEqual(Int(StudioRenderGeometry.clampedGradientDirectionDegrees(stored)), expected)
        }
    }

    func testGradientEndpointsMatchScreenshotEditorDirection() {
        let leftToRight = StudioRenderGeometry.gradientEndpoints(
            renderSize: CGSize(width: 200, height: 100),
            directionDegrees: 0
        )
        let topToBottom = StudioRenderGeometry.gradientEndpoints(
            renderSize: CGSize(width: 200, height: 100),
            directionDegrees: 90
        )
        let diagonal = StudioRenderGeometry.gradientEndpoints(
            renderSize: CGSize(width: 200, height: 100),
            directionDegrees: 45
        )

        XCTAssertEqual(leftToRight.start.x, 0, accuracy: 1e-6)
        XCTAssertEqual(leftToRight.start.y, 50, accuracy: 1e-6)
        XCTAssertEqual(leftToRight.end.x, 200, accuracy: 1e-6)
        XCTAssertEqual(leftToRight.end.y, 50, accuracy: 1e-6)
        XCTAssertEqual(topToBottom.start.x, 100, accuracy: 1e-6)
        XCTAssertEqual(topToBottom.start.y, 100, accuracy: 1e-6)
        XCTAssertEqual(topToBottom.end.x, 100, accuracy: 1e-6)
        XCTAssertEqual(topToBottom.end.y, 0, accuracy: 1e-6)
        XCTAssertEqual(diagonal.start.x, 25, accuracy: 1e-6)
        XCTAssertEqual(diagonal.start.y, 125, accuracy: 1e-6)
        XCTAssertEqual(diagonal.end.x, 175, accuracy: 1e-6)
        XCTAssertEqual(diagonal.end.y, -25, accuracy: 1e-6)
    }

    func testSquirclePointsStayOnSuperellipse() {
        let rect = StudioRect(x: 10, y: 20, width: 120, height: 80)
        let points = StudioRenderGeometry.squirclePoints(in: rect, pointCount: 32)

        XCTAssertEqual(points.count, 32)
        let a = rect.width / 2
        let b = rect.height / 2
        let center = CGPoint(x: rect.x + a, y: rect.y + b)
        for point in points {
            let value = pow(abs((point.x - center.x) / a), 5) + pow(abs((point.y - center.y) / b), 5)
            XCTAssertEqual(value, 1, accuracy: 1e-6)
        }
    }

    func testClickRingUsesMousePulseTimingAndSourceCrop() {
        let screen = StudioResolvedScreen(
            rect: StudioRect(x: 100, y: 50, width: 800, height: 400),
            source: StudioRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5),
            cornerRadius: 10,
            shadow: StudioResolvedShadow(blur: 0, offsetY: 0, opacity: 0)
        )
        let overlay = StudioClickOverlay(size: 40, strokeWidth: 4, opacity: 0.8, duration: 0.5)
        let capture = StudioCaptureInfo(width: 2000, height: 1000, scale: 2)
        let event = StudioClickEvent(t: 1, x: 0.5, y: 0.5)

        let ring = StudioRenderGeometry.clickRing(
            for: event,
            at: 1.25,
            screen: screen,
            overlay: overlay,
            capture: capture
        )

        XCTAssertEqual(ring?.center.x ?? -1, 500, accuracy: 1e-6)
        XCTAssertEqual(ring?.center.y ?? -1, 250, accuracy: 1e-6)
        XCTAssertEqual(ring?.radius ?? -1, 50.56, accuracy: 1e-6)
        XCTAssertEqual(ring?.strokeWidth ?? -1, 6.4, accuracy: 1e-6)
        XCTAssertEqual(ring?.opacity ?? -1, 0.4, accuracy: 1e-6)

        XCTAssertNil(StudioRenderGeometry.clickRing(for: event, at: 0.9, screen: screen, overlay: overlay, capture: capture))
        XCTAssertNil(StudioRenderGeometry.clickRing(for: StudioClickEvent(t: 1, x: 0.1, y: 0.5), at: 1.1, screen: screen, overlay: overlay, capture: capture))
    }

    func testActiveClickRingsAndGradientHelpers() {
        let frame = StudioResolvedFrame(
            sceneIndex: 0,
            layout: .screen,
            screen: StudioResolvedScreen(
                rect: StudioRect(x: 0, y: 0, width: 100, height: 100),
                source: StudioRect(x: 0, y: 0, width: 1, height: 1),
                cornerRadius: 0,
                shadow: StudioResolvedShadow(blur: 0, offsetY: 0, opacity: 0)
            ),
            camera: nil
        )
        let events = StudioEvents(
            capture: StudioCaptureInfo(width: 100, height: 100, scale: 1),
            clicks: [
                StudioClickEvent(t: 0.8, x: 0.5, y: 0.5),
                StudioClickEvent(t: 0.1, x: 0.5, y: 0.5)
            ]
        )

        XCTAssertEqual(StudioRenderGeometry.activeClickRings(at: 1, events: events, frame: frame, overlay: StudioClickOverlay()).count, 1)
        let gradient = StudioRenderGeometry.gradientEndpoints(renderSize: CGSize(width: 200, height: 100))
        XCTAssertEqual(gradient.start.x, 25, accuracy: 1e-6)
        XCTAssertEqual(gradient.start.y, 125, accuracy: 1e-6)
        XCTAssertEqual(gradient.end.x, 175, accuracy: 1e-6)
        XCTAssertEqual(gradient.end.y, -25, accuracy: 1e-6)
    }

    // MARK: - Click Highlight Styles

    // The style tests use one highlight: a click at (100, 50) whose highlight is 40 px across
    // with a 4 px stroke at 0.8 opacity, clicked at 1.234 seconds, so the confetti seed is 1234.
    // The numbers are worked out by hand from section 6.7.
    private func highlight(
        _ style: StudioClickStyle,
        at progress: Double,
        clickTime: Double = 1.234
    ) -> [StudioRenderClickPrimitive] {
        StudioRenderGeometry.clickPrimitives(
            style: style,
            center: CGPoint(x: 100, y: 50),
            progress: progress,
            size: 40,
            strokeWidth: 4,
            opacity: 0.8,
            clickTime: clickTime
        )
    }

    private func assertRing(
        _ shape: StudioRenderClickPrimitive,
        radius: Double,
        stroke: Double,
        opacity: Double,
        line: UInt = #line
    ) {
        guard case .ring(let center, let actualRadius, let actualStroke, let actualOpacity) = shape else {
            XCTFail("Expected a ring but found \(shape)", line: line)
            return
        }
        XCTAssertEqual(Double(center.x), 100, accuracy: 1e-5, line: line)
        XCTAssertEqual(Double(center.y), 50, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualRadius, radius, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualStroke, stroke, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualOpacity, opacity, accuracy: 1e-5, line: line)
    }

    private func assertDisc(
        _ shape: StudioRenderClickPrimitive,
        radius: Double,
        opacity: Double,
        line: UInt = #line
    ) {
        guard case .disc(let center, let actualRadius, let actualOpacity) = shape else {
            XCTFail("Expected a disc but found \(shape)", line: line)
            return
        }
        XCTAssertEqual(Double(center.x), 100, accuracy: 1e-5, line: line)
        XCTAssertEqual(Double(center.y), 50, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualRadius, radius, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualOpacity, opacity, accuracy: 1e-5, line: line)
    }

    private func assertLine(
        _ shape: StudioRenderClickPrimitive,
        from: (Double, Double),
        to: (Double, Double),
        stroke: Double,
        opacity: Double,
        line: UInt = #line
    ) {
        guard case .line(let actualFrom, let actualTo, let actualStroke, let actualOpacity) = shape else {
            XCTFail("Expected a line but found \(shape)", line: line)
            return
        }
        XCTAssertEqual(Double(actualFrom.x), from.0, accuracy: 1e-5, line: line)
        XCTAssertEqual(Double(actualFrom.y), from.1, accuracy: 1e-5, line: line)
        XCTAssertEqual(Double(actualTo.x), to.0, accuracy: 1e-5, line: line)
        XCTAssertEqual(Double(actualTo.y), to.1, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualStroke, stroke, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualOpacity, opacity, accuracy: 1e-5, line: line)
    }

    private func assertChip(
        _ shape: StudioRenderClickPrimitive,
        at point: (Double, Double),
        width: Double,
        rotation: Double,
        opacity: Double,
        hue: Double,
        line: UInt = #line
    ) {
        guard case .chip(let center, let actualWidth, let actualHeight, let actualRotation, let actualOpacity, let actualHue) = shape else {
            XCTFail("Expected a chip but found \(shape)", line: line)
            return
        }
        XCTAssertEqual(Double(center.x), point.0, accuracy: 1e-5, line: line)
        XCTAssertEqual(Double(center.y), point.1, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualWidth, width, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualHeight, width / 2, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualRotation, rotation, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualOpacity, opacity, accuracy: 1e-5, line: line)
        XCTAssertEqual(actualHue, hue, accuracy: 1e-9, line: line)
    }

    func testTheRingStyleIsTheOldRingAtEveryMoment() {
        let start = highlight(.ring, at: 0)
        XCTAssertEqual(start.count, 1)
        assertRing(start[0], radius: 20, stroke: 4, opacity: 0.8)

        let quarter = highlight(.ring, at: 0.25)
        XCTAssertEqual(quarter.count, 1)
        assertRing(quarter[0], radius: 25.8, stroke: 4, opacity: 0.6)

        let half = highlight(.ring, at: 0.5)
        XCTAssertEqual(half.count, 1)
        assertRing(half[0], radius: 31.6, stroke: 4, opacity: 0.4)

        XCTAssertTrue(highlight(.ring, at: 1).isEmpty)
    }

    func testTheRippleStyleSendsThreeRingsOneAfterAnother() {
        let start = highlight(.ripple, at: 0)
        XCTAssertEqual(start.count, 1)
        assertRing(start[0], radius: 6, stroke: 4, opacity: 0.8)

        let quarter = highlight(.ripple, at: 0.25)
        XCTAssertEqual(quarter.count, 2)
        assertRing(quarter[0], radius: 28.44213, stroke: 3.166667, opacity: 0.466667)
        assertRing(quarter[1], radius: 12.43287, stroke: 3.833333, opacity: 0.55)

        let half = highlight(.ripple, at: 0.5)
        XCTAssertEqual(half.count, 3)
        assertRing(half[0], radius: 33.87037, stroke: 2.333333, opacity: 0.133333)
        assertRing(half[1], radius: 30.5, stroke: 3, opacity: 0.3)
        assertRing(half[2], radius: 17.796296, stroke: 3.666667, opacity: 0.333333)

        XCTAssertTrue(highlight(.ripple, at: 1).isEmpty)
    }

    func testThePulseStyleIsOneFadingDisc() {
        let start = highlight(.pulse, at: 0)
        XCTAssertEqual(start.count, 1)
        assertDisc(start[0], radius: 8, opacity: 0.44)

        let quarter = highlight(.pulse, at: 0.25)
        XCTAssertEqual(quarter.count, 1)
        assertDisc(quarter[0], radius: 17.25, opacity: 0.33)

        let half = highlight(.pulse, at: 0.5)
        XCTAssertEqual(half.count, 1)
        assertDisc(half[0], radius: 22, opacity: 0.22)

        XCTAssertTrue(highlight(.pulse, at: 1).isEmpty)
    }

    func testTheTargetStyleClosesInWithFourTicksAndAGrowingDot() {
        // The dot has no opacity at the start, so the start is the ring and the four ticks.
        let start = highlight(.target, at: 0)
        XCTAssertEqual(start.count, 5)
        assertRing(start[0], radius: 30, stroke: 4, opacity: 0.8)
        assertLine(start[1], from: (134, 50), to: (140.4, 50), stroke: 4, opacity: 0.8)
        assertLine(start[2], from: (100, 84), to: (100, 90.4), stroke: 4, opacity: 0.8)
        assertLine(start[3], from: (66, 50), to: (59.6, 50), stroke: 4, opacity: 0.8)
        assertLine(start[4], from: (100, 16), to: (100, 9.6), stroke: 4, opacity: 0.8)

        let quarter = highlight(.target, at: 0.25)
        XCTAssertEqual(quarter.count, 6)
        assertRing(quarter[0], radius: 19.59375, stroke: 4, opacity: 0.75)
        assertLine(quarter[1], from: (123.59375, 50), to: (129.99375, 50), stroke: 4, opacity: 0.75)
        assertLine(quarter[2], from: (100, 73.59375), to: (100, 79.99375), stroke: 4, opacity: 0.75)
        assertLine(quarter[3], from: (76.40625, 50), to: (70.00625, 50), stroke: 4, opacity: 0.75)
        assertLine(quarter[4], from: (100, 26.40625), to: (100, 20.00625), stroke: 4, opacity: 0.75)
        assertDisc(quarter[5], radius: 5, opacity: 0.6)

        let half = highlight(.target, at: 0.5)
        XCTAssertEqual(half.count, 6)
        assertRing(half[0], radius: 14.25, stroke: 4, opacity: 0.6)
        assertLine(half[1], from: (118.25, 50), to: (124.65, 50), stroke: 4, opacity: 0.6)
        assertLine(half[2], from: (100, 68.25), to: (100, 74.65), stroke: 4, opacity: 0.6)
        assertLine(half[3], from: (81.75, 50), to: (75.35, 50), stroke: 4, opacity: 0.6)
        assertLine(half[4], from: (100, 31.75), to: (100, 25.35), stroke: 4, opacity: 0.6)
        assertDisc(half[5], radius: 5, opacity: 0.4)

        XCTAssertTrue(highlight(.target, at: 1).isEmpty)
    }

    func testTheBurstStyleThrowsEightSpokes() {
        let start = highlight(.burst, at: 0)
        XCTAssertEqual(start.count, 8)
        assertLine(start[0], from: (106, 50), to: (117.2, 50), stroke: 4, opacity: 0.8)

        let quarter = highlight(.burst, at: 0.25)
        XCTAssertEqual(quarter.count, 8)
        assertLine(quarter[0], from: (116.40625, 50), to: (124.80625, 50), stroke: 4, opacity: 0.6)
        assertLine(quarter[1], from: (111.600971, 61.600971), to: (117.540668, 67.540668), stroke: 4, opacity: 0.6)
        assertLine(quarter[2], from: (100, 66.40625), to: (100, 74.80625), stroke: 4, opacity: 0.6)

        let half = highlight(.burst, at: 0.5)
        XCTAssertEqual(half.count, 8)
        assertLine(half[0], from: (121.75, 50), to: (127.35, 50), stroke: 4, opacity: 0.4)
        assertLine(half[1], from: (115.379572, 65.379572), to: (119.33937, 69.33937), stroke: 4, opacity: 0.4)

        XCTAssertTrue(highlight(.burst, at: 1).isEmpty)
    }

    func testTheConfettiStyleThrowsFourteenChipsFromTheClickTime() {
        XCTAssertEqual(highlight(.confetti, at: 0).count, 14)
        XCTAssertEqual(highlight(.confetti, at: 0.25).count, 14)
        XCTAssertEqual(highlight(.confetti, at: 0.5).count, 14)
        XCTAssertTrue(highlight(.confetti, at: 1).isEmpty)

        // At the start every chip is on the click, with the whole opacity.
        let start = highlight(.confetti, at: 0)
        assertChip(start[0], at: (100, 50), width: 5.507085, rotation: 5.235645, opacity: 0.8, hue: 0)
        assertChip(start[13], at: (100, 50), width: 8.591955, rotation: 2.907789, opacity: 0.8, hue: 60)

        let quarter = highlight(.confetti, at: 0.25)
        assertChip(quarter[0], at: (118.209998, 53.406018), width: 5.507085, rotation: 4.243117, opacity: 0.75, hue: 0)
        assertChip(quarter[13], at: (119.441218, 46.276222), width: 8.591955, rotation: 2.163074, opacity: 0.75, hue: 60)

        let half = highlight(.confetti, at: 0.5)
        assertChip(half[0], at: (127.561079, 60.128027), width: 5.507085, rotation: 3.250589, opacity: 0.6, hue: 0)
        assertChip(half[1], at: (126.240259, 74.022625), width: 8.710068, rotation: -0.483029, opacity: 0.6, hue: 60)
        assertChip(half[13], at: (129.424546, 49.336984), width: 8.591955, rotation: 1.418358, opacity: 0.6, hue: 60)
        let hues = half.map { primitive -> Double in
            guard case .chip(_, _, _, _, _, let hue) = primitive else { return -1 }
            return hue
        }
        XCTAssertEqual(Array(hues.prefix(7)), [0, 60, 120, 180, 240, 300, 0])

        // The same click time throws the same confetti, and another one throws other confetti.
        XCTAssertEqual(highlight(.confetti, at: 0.5), half)
        XCTAssertNotEqual(highlight(.confetti, at: 0.5, clickTime: 1.235), half)
        // Time zero is its own seed: its first chip is not where the 1.234 one is.
        let zero = highlight(.confetti, at: 0.5, clickTime: 0)
        assertChip(zero[0], at: (118.111675, 58.063119), width: 4.226088, rotation: -2.143144, opacity: 0.6, hue: 0)
    }

    func testTheConfettiHashAndNumbersAreTheSameOnEveryPlatform() {
        // lowbias32 on 32 bits with wrapping arithmetic.
        XCTAssertEqual(StudioRenderGeometry.lowbias32(0), 0)
        XCTAssertEqual(StudioRenderGeometry.lowbias32(1234), 1_074_557_550)
        XCTAssertEqual(StudioRenderGeometry.lowbias32(4_294_967_295), 1_734_902_346)

        let cases: [(seed: UInt32, piece: Int, slot: Int, value: Double)] = [
            (0, 0, 0, 0.007765133399516344),
            (0, 1, 3, 0.20281160436570644),
            (0, 13, 4, 0.8027966725639999),
            (1234, 0, 0, 0.17169924033805728),
            (1234, 1, 3, 0.10523015749640763),
            (1234, 13, 4, 0.35105694457888603),
            (4_294_967_295, 0, 0, 0.21047804527916014),
            (4_294_967_295, 1, 3, 0.9885497856885195),
            (4_294_967_295, 13, 4, 0.9034073848742992),
        ]
        for item in cases {
            let value = StudioRenderGeometry.confettiRandom(seed: item.seed, piece: item.piece, slot: item.slot)
            XCTAssertEqual(value, item.value, accuracy: 1e-12, "seed \(item.seed) piece \(item.piece) slot \(item.slot)")
            XCTAssertTrue(value >= 0 && value < 1)
        }

        // All five numbers of the first piece of each seed.
        let firstPieces: [(UInt32, [Double])] = [
            (0, [0.007765133399516344, 0.01942173345014453, 0.06073175300844014, 0.42049606679938734, 0.021480081835761666]),
            (1234, [0.17169924033805728, 0.32200351217761636, 0.3148978161625564, 0.8332787903491408, 0.3014943765010685]),
            (4_294_967_295, [0.21047804527916014, 0.7220623700413853, 0.5596051311586052, 0.9624322692397982, 0.5630379838403314]),
        ]
        for (seed, expected) in firstPieces {
            for slot in 0..<5 {
                XCTAssertEqual(
                    StudioRenderGeometry.confettiRandom(seed: seed, piece: 0, slot: slot),
                    expected[slot],
                    accuracy: 1e-12,
                    "seed \(seed) slot \(slot)"
                )
            }
        }
    }

    func testTheConfettiSeedIsTheClickTimeInMillisecondsRoundedAndHeldToUnsigned32Bits() {
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: 1.234), 1234)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: 0), 0)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: 0.5), 500)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: 0.0004), 0)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: 0.0005), 1)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: -5), 0)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: 4_294_967.295), 4_294_967_295)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: 1e12), UInt32.max)
        XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: .nan), 0)
    }

    func testAShapeThatShowsNothingOrIsNotANumberIsLeftOut() {
        XCTAssertTrue(StudioRenderGeometry.clickPrimitives(
            style: .pulse, center: CGPoint(x: 1, y: 1), progress: 0.5, size: 40, strokeWidth: 4, opacity: 0, clickTime: 0
        ).isEmpty)
        XCTAssertTrue(StudioRenderGeometry.clickPrimitives(
            style: .burst, center: CGPoint(x: CGFloat.nan, y: 1), progress: 0.5, size: 40, strokeWidth: 4, opacity: 1, clickTime: 0
        ).isEmpty)
        XCTAssertTrue(StudioRenderGeometry.clickPrimitives(
            style: .ring, center: CGPoint(x: 1, y: 1), progress: 0.5, size: .infinity, strokeWidth: 4, opacity: 1, clickTime: 0
        ).isEmpty)
        XCTAssertTrue(StudioRenderGeometry.clickPrimitives(
            style: .burst, center: CGPoint(x: 1, y: 1), progress: 0.5, size: 40, strokeWidth: 0, opacity: 1, clickTime: 0
        ).isEmpty)
        let dotOnly = StudioRenderGeometry.clickPrimitives(
            style: .target, center: CGPoint(x: 1, y: 1), progress: 0.5, size: 40, strokeWidth: 0, opacity: 1, clickTime: 0
        )
        XCTAssertEqual(dotOnly.count, 1, "the ring and the ticks need a stroke, the dot does not")
    }

    func testTheHueOfAChipTurnsWhileSaturationAndValueStay() {
        let green = StudioRenderGeometry.hueRotated(red: 1, green: 0, blue: 0, byDegrees: 120)
        XCTAssertEqual(green.red, 0, accuracy: 1e-9)
        XCTAssertEqual(green.green, 1, accuracy: 1e-9)
        XCTAssertEqual(green.blue, 0, accuracy: 1e-9)

        let yellow = StudioRenderGeometry.hueRotated(red: 1, green: 0, blue: 0, byDegrees: 60)
        XCTAssertEqual(yellow.red, 1, accuracy: 1e-9)
        XCTAssertEqual(yellow.green, 1, accuracy: 1e-9)
        XCTAssertEqual(yellow.blue, 0, accuracy: 1e-9)

        let red = StudioRenderGeometry.hueRotated(red: 0, green: 0, blue: 1, byDegrees: 120)
        XCTAssertEqual(red.red, 1, accuracy: 1e-9)
        XCTAssertEqual(red.green, 0, accuracy: 1e-9)
        XCTAssertEqual(red.blue, 0, accuracy: 1e-9)

        let magenta = StudioRenderGeometry.hueRotated(red: 1, green: 0, blue: 0, byDegrees: -60)
        XCTAssertEqual(magenta.red, 1, accuracy: 1e-9)
        XCTAssertEqual(magenta.green, 0, accuracy: 1e-9)
        XCTAssertEqual(magenta.blue, 1, accuracy: 1e-9)

        let dim = StudioRenderGeometry.hueRotated(red: 0.5, green: 0.25, blue: 0.25, byDegrees: 120)
        XCTAssertEqual(dim.red, 0.25, accuracy: 1e-9)
        XCTAssertEqual(dim.green, 0.5, accuracy: 1e-9)
        XCTAssertEqual(dim.blue, 0.25, accuracy: 1e-9)

        let grey = StudioRenderGeometry.hueRotated(red: 0.5, green: 0.5, blue: 0.5, byDegrees: 240)
        XCTAssertEqual(grey.red, 0.5, accuracy: 1e-9)
        XCTAssertEqual(grey.green, 0.5, accuracy: 1e-9)
        XCTAssertEqual(grey.blue, 0.5, accuracy: 1e-9)
    }

    func testEveryStyleOnShowKeepsTheClickWindowAndScalesWithTheScreen() throws {
        let screen = StudioResolvedScreen(
            rect: StudioRect(x: 100, y: 50, width: 800, height: 400),
            source: StudioRect(x: 0.25, y: 0.25, width: 0.5, height: 0.5),
            cornerRadius: 10,
            shadow: StudioResolvedShadow(blur: 0, offsetY: 0, opacity: 0)
        )
        let capture = StudioCaptureInfo(width: 2000, height: 1000, scale: 2)
        let event = StudioClickEvent(t: 1, x: 0.5, y: 0.5)

        for style in StudioClickStyle.allCases {
            let overlay = StudioClickOverlay(size: 40, strokeWidth: 4, opacity: 0.8, duration: 0.5, style: style)
            let effect = try XCTUnwrap(
                StudioRenderGeometry.clickEffect(for: event, at: 1.25, screen: screen, overlay: overlay, capture: capture),
                "\(style)"
            )
            XCTAssertEqual(effect.style, style)
            XCTAssertFalse(effect.primitives.isEmpty, "\(style)")
            XCTAssertNotNil(effect.reach, "\(style)")

            XCTAssertNil(StudioRenderGeometry.clickEffect(for: event, at: 0.9, screen: screen, overlay: overlay, capture: capture), "\(style) before the click")
            XCTAssertNil(StudioRenderGeometry.clickEffect(for: event, at: 1.6, screen: screen, overlay: overlay, capture: capture), "\(style) after the click")
            XCTAssertNil(
                StudioRenderGeometry.clickEffect(for: StudioClickEvent(t: 1, x: 0.1, y: 0.5), at: 1.1, screen: screen, overlay: overlay, capture: capture),
                "\(style) outside the visible source"
            )
        }

        // k is 1.6 here, so the 40 pt highlight is 64 px and the 4 pt stroke is 6.4 px.
        let ringOverlay = StudioClickOverlay(size: 40, strokeWidth: 4, opacity: 0.8, duration: 0.5)
        let ring = try XCTUnwrap(StudioRenderGeometry.clickRing(for: event, at: 1.25, screen: screen, overlay: ringOverlay, capture: capture))
        let ringEffect = try XCTUnwrap(StudioRenderGeometry.clickEffect(for: event, at: 1.25, screen: screen, overlay: ringOverlay, capture: capture))
        XCTAssertEqual(ringEffect.primitives.count, 1)
        guard case .ring(let center, let radius, let stroke, let opacity) = ringEffect.primitives[0] else {
            XCTFail("The ring style draws a ring")
            return
        }
        XCTAssertEqual(Double(center.x), Double(ring.center.x), accuracy: 1e-9)
        XCTAssertEqual(Double(center.y), Double(ring.center.y), accuracy: 1e-9)
        XCTAssertEqual(radius, ring.radius, accuracy: 1e-9)
        XCTAssertEqual(stroke, ring.strokeWidth, accuracy: 1e-9)
        XCTAssertEqual(opacity, ring.opacity, accuracy: 1e-9)
        // The reach of the ring is its outer edge and a pixel more.
        let reach = try XCTUnwrap(ringEffect.reach)
        XCTAssertEqual(Double(reach.minX), 500 - 50.56 - 3.2 - 1, accuracy: 1e-6)
        XCTAssertEqual(Double(reach.width), 2 * (50.56 + 3.2 + 1), accuracy: 1e-6)

        var pulseOverlay = ringOverlay
        pulseOverlay.style = .pulse
        let pulse = try XCTUnwrap(StudioRenderGeometry.clickEffect(for: event, at: 1.25, screen: screen, overlay: pulseOverlay, capture: capture))
        XCTAssertEqual(pulse.primitives.count, 1)
        guard case .disc(_, let discRadius, let discOpacity) = pulse.primitives[0] else {
            XCTFail("The pulse style draws a disc")
            return
        }
        XCTAssertEqual(discRadius, 35.2, accuracy: 1e-9)
        XCTAssertEqual(discOpacity, 0.22, accuracy: 1e-9)

        XCTAssertNil(StudioRenderClickEffect(style: .burst, primitives: []).reach)
    }

    func testActiveClickEffectsListsTheClicksOnShowInTheChosenStyle() {
        let frame = StudioResolvedFrame(
            sceneIndex: 0,
            layout: .screen,
            screen: StudioResolvedScreen(
                rect: StudioRect(x: 0, y: 0, width: 100, height: 100),
                source: StudioRect(x: 0, y: 0, width: 1, height: 1),
                cornerRadius: 0,
                shadow: StudioResolvedShadow(blur: 0, offsetY: 0, opacity: 0)
            ),
            camera: nil
        )
        let events = StudioEvents(
            capture: StudioCaptureInfo(width: 100, height: 100, scale: 1),
            clicks: [
                StudioClickEvent(t: 0.8, x: 0.5, y: 0.5),
                StudioClickEvent(t: 0.1, x: 0.5, y: 0.5)
            ]
        )

        let burst = StudioClickOverlay(style: .burst)
        let effects = StudioRenderGeometry.activeClickEffects(at: 1, events: events, frame: frame, overlay: burst)
        XCTAssertEqual(effects.count, 1)
        XCTAssertEqual(effects.first?.style, .burst)
        XCTAssertEqual(effects.first?.primitives.count, 8)

        let off = StudioClickOverlay(enabled: false, style: .burst)
        XCTAssertTrue(StudioRenderGeometry.activeClickEffects(at: 1, events: events, frame: frame, overlay: off).isEmpty)
        // A click that has just run out has nothing left to draw.
        XCTAssertTrue(StudioRenderGeometry.activeClickEffects(at: 1.25, events: events, frame: frame, overlay: burst).isEmpty)
    }

    // MARK: - Pointer Bounce Styles

    private func pointerTrack(clicksAt times: [Double]) throws -> StudioPointerTrack {
        let capture = StudioCaptureInfo(width: 100, height: 100, scale: 1, kind: .display, cursorInVideo: false)
        let track = StudioPointerTrack.make(
            capture: capture,
            cursor: [StudioCursorSample(t: 0, x: 0.5, y: 0.5)],
            clicks: times.map { StudioClickEvent(t: $0, x: 0.5, y: 0.5) },
            shapes: []
        )
        return try XCTUnwrap(track)
    }

    func testThePopBounceGrowsByTheAmountAndTheDefaultIsTheOldBounce() throws {
        let track = try pointerTrack(clicksAt: [1])
        // Section 6.8: the pulse is d / 0.1 up to 0.1 seconds, then (0.3 - d) / 0.2, and it is eased.
        XCTAssertEqual(track.bounce(at: 0.9), 1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.05), 1.175, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1), 1.35, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.2), 1.175, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.5), 1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1, style: .pop, amount: 0.35), track.bounce(at: 1.1), accuracy: 0)

        XCTAssertEqual(track.bounce(at: 1.1, style: .pop, amount: 0.8), 1.8, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.05, style: .pop, amount: 0.5), 1.25, accuracy: 1e-9)
    }

    func testThePressBounceShrinksByTheAmount() throws {
        let track = try pointerTrack(clicksAt: [1])
        XCTAssertEqual(track.bounce(at: 0.9, style: .press, amount: 0.5), 1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.05, style: .press, amount: 0.5), 0.75, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1, style: .press, amount: 0.5), 0.5, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.2, style: .press, amount: 0.5), 0.75, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.5, style: .press, amount: 0.5), 1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1, style: .press), 0.65, accuracy: 1e-9)
    }

    func testTheSpringBounceOvershootsThenSwingsAboutRestAndDiesAway() throws {
        let track = try pointerTrack(clicksAt: [1])
        // m(d) = ease(d / 0.08) up to 0.08 seconds, then exp(-7 (d - 0.08)) cos(2 pi 2.5 (d - 0.08)).
        XCTAssertEqual(track.bounce(at: 0.9, style: .spring), 1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.04, style: .spring), 1.175, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.08, style: .spring), 1.35, accuracy: 1e-6)
        XCTAssertEqual(track.bounce(at: 1.18, style: .spring), 1, accuracy: 1e-6)
        XCTAssertEqual(track.bounce(at: 1.28, style: .spring), 0.9136910626, accuracy: 1e-6)
        XCTAssertEqual(track.bounce(at: 1.7, style: .spring), 1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.08, style: .spring, amount: 0.8), 1.8, accuracy: 1e-6)
    }

    func testOverlappingClicksNeverCompoundTheBounce() throws {
        let pop = try pointerTrack(clicksAt: [1, 1.05])
        // The first click is at its peak while the second is half way up.
        XCTAssertEqual(pop.bounce(at: 1.1), 1.35, accuracy: 1e-9)

        // The click that moves the pointer most wins: at 1.28 the second one is further from rest.
        let spring = try pointerTrack(clicksAt: [1, 1.04])
        XCTAssertEqual(spring.bounce(at: 1.08, style: .spring), 1.35, accuracy: 1e-6)
        XCTAssertEqual(spring.bounce(at: 1.28, style: .spring), 0.9076119354, accuracy: 1e-6)
    }

    func testTheBounceAmountIsHeldBetweenATenthAndFourFifths() throws {
        let track = try pointerTrack(clicksAt: [1])
        XCTAssertEqual(track.bounce(at: 1.1, style: .pop, amount: 5), 1.8, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1, style: .pop, amount: 0), 1.1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1, style: .pop, amount: -1), 1.1, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1, style: .press, amount: 5), 0.2, accuracy: 1e-9)
        XCTAssertEqual(track.bounce(at: 1.1, style: .pop, amount: .nan), 1.35, accuracy: 1e-9)
        XCTAssertEqual(StudioPointer.clampedBounceAmount(0.05), 0.1)
        XCTAssertEqual(StudioPointer.clampedBounceAmount(0.9), 0.8)
        XCTAssertEqual(StudioPointer.clampedBounceAmount(0.5), 0.5)
    }

    func testThePointerIsDrawnWithTheChosenBounceStyleAndAmount() throws {
        let capture = StudioCaptureInfo(width: 100, height: 100, scale: 1, kind: .display, cursorInVideo: false)
        let events = StudioEvents(
            capture: capture,
            clicks: [StudioClickEvent(t: 1, x: 0.5, y: 0.5)],
            cursor: [StudioCursorSample(t: 0, x: 0.5, y: 0.5, shape: "1")],
            cursorShapes: [StudioCursorShape(id: "1", image: "AAAA", width: 20, height: 20, hotX: 0, hotY: 0)]
        )
        let frame = StudioResolvedFrame(
            sceneIndex: 0,
            layout: .screen,
            screen: StudioResolvedScreen(
                rect: StudioRect(x: 0, y: 0, width: 100, height: 100),
                source: StudioRect(x: 0, y: 0, width: 1, height: 1),
                cornerRadius: 0,
                shadow: StudioResolvedShadow(blur: 0, offsetY: 0, opacity: 0)
            ),
            camera: nil
        )
        var project = StudioProject(
            id: "3f0013cf-ba10-4453-af91-792b7882dae6",
            sources: StudioSources(screen: StudioScreenSource(width: 100, height: 100, duration: 5))
        )
        project.overlays.cursor = StudioCursorOverlay(clickBounce: true, smoothing: 0)

        let plain = try XCTUnwrap(StudioPointer.drawing(at: 0.5, project: project, events: events, frame: frame))
        let popped = try XCTUnwrap(StudioPointer.drawing(at: 1.1, project: project, events: events, frame: frame))
        XCTAssertEqual(popped.rect.width / plain.rect.width, 1.35, accuracy: 1e-6)

        project.overlays.cursor.clickBounceStyle = .press
        project.overlays.cursor.clickBounceAmount = 0.5
        let pressed = try XCTUnwrap(StudioPointer.drawing(at: 1.1, project: project, events: events, frame: frame))
        XCTAssertEqual(pressed.rect.width / plain.rect.width, 0.5, accuracy: 1e-6)

        project.overlays.cursor.clickBounce = false
        let still = try XCTUnwrap(StudioPointer.drawing(at: 1.1, project: project, events: events, frame: frame))
        XCTAssertEqual(still.rect.width / plain.rect.width, 1, accuracy: 1e-6)
    }

    // MARK: - Dividing a Piece at the Edges of a Track

    private func time(_ seconds: Double, _ timescale: CMTimeScale = 600) -> CMTime {
        CMTime(seconds: seconds, preferredTimescale: timescale)
    }

    private func range(_ start: Double, _ end: Double) -> CMTimeRange {
        CMTimeRange(start: time(start), end: time(end))
    }

    func testARangeIsDividedAtEveryEdgeInsideItInOrder() {
        let parts = StudioCompositionBuilder.divided(range(2, 8), at: [time(6.5, 48_000), time(3), time(7)])

        XCTAssertEqual(parts.map(\.start.seconds), [2, 3, 6.5, 7])
        XCTAssertEqual(parts.map(\.end.seconds), [3, 6.5, 7, 8])
        // The parts are the range again, with nothing between them.
        XCTAssertEqual(parts.first?.start, time(2))
        XCTAssertEqual(parts.last?.end, time(8))
        for (part, next) in zip(parts, parts.dropFirst()) {
            XCTAssertEqual(part.end, next.start)
        }
    }

    func testAnEdgeAtAnEndOfTheRangeOrOutsideItDividesNothing() {
        let whole = range(2, 8)

        XCTAssertEqual(StudioCompositionBuilder.divided(whole, at: []), [whole])
        XCTAssertEqual(StudioCompositionBuilder.divided(whole, at: [time(2), time(8), time(1), time(9)]), [whole])
        XCTAssertEqual(StudioCompositionBuilder.divided(whole, at: [.invalid, .positiveInfinity, .indefinite]), [whole])
    }

    func testAnEdgeNamedTwiceDividesOnce() {
        let parts = StudioCompositionBuilder.divided(range(2, 8), at: [time(5), time(5, 48_000), time(5)])

        XCTAssertEqual(parts.map(\.start.seconds), [2, 5])
        XCTAssertEqual(parts.map(\.end.seconds), [5, 8])
    }
}

final class StudioTimelineRenderingTests: XCTestCase {
    // Two 1-second synthetic H.264 test cards (24 fps green + 440 Hz, 60 fps blue + 880 Hz).
    // The second has a 90° display matrix; neither file needs a recorder or capture permission.
    private let size = CGSize(width: 96, height: 64)
    private var paths: StudioProjectPaths {
        let dir = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("Fixtures/StudioRendering", isDirectory: true)
        return StudioProjectPaths(id: "render-test", projectDirectory: dir,
                                  projectJSONURL: dir.appendingPathComponent("project.json"),
                                  screenURL: dir.appendingPathComponent("not-used.mp4"), cameraURL: nil,
                                  eventsURL: dir.appendingPathComponent("events.json"), posterURL: dir.appendingPathComponent("poster.jpg"))
    }

    private func manifest() throws -> StudioProject {
        try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: paths.projectJSONURL))
    }

    @MainActor
    func testReopenedNativeRecordingExportsItsClipTrimAndAudioWithoutFinishedCaptions() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let store = StudioProjectStore(rootURL: folder)
        let files = try store.beginRecording()
        let card = paths.projectDirectory.appendingPathComponent("native.mp4")
        try FileManager.default.copyItem(at: card, to: files.screenURL)
        try FileManager.default.copyItem(at: card, to: XCTUnwrap(files.cameraURL))
        try store.saveEvents(StudioEvents(), id: files.id)
        let recording = try store.completeRecording(id: files.id, request: StudioProjectCreationRequest(
            screenWidth: 64, screenHeight: 48, screenDuration: 1, screenFrameRate: 24, screenAudioTracks: ["microphone"],
            camera: StudioCameraCreationInfo(width: 64, height: 48, duration: 1, startOffset: 0.125), appVersion: "test"
        ))
        var editor = StudioEditorModel(project: recording)
        editor.setTrimEnd(0.75)
        try store.save(editor.manifest)
        let reopened = try StudioProjectStore(rootURL: folder).load(id: recording.id)
        XCTAssertEqual(reopened.schemaVersion, 4)
        XCTAssertNil(reopened.timeline?.finishedCaptions)
        let output = folder.appendingPathComponent("native-trimmed.mp4")
        try await StudioExporter.export(project: reopened, events: StudioEvents(), paths: files,
                                        outputURL: output, renderSize: size, codec: .h264, quality: .standard)
        let movie = AVURLAsset(url: output)
        let duration = try await movie.load(.duration)
        XCTAssertEqual(duration.seconds, 0.75 - 0.125, accuracy: 1.0 / 24)
        let sound = try await readSound(movie, windows: [0.2..<0.3])
        XCTAssertEqual(Double(sound[0].crossings), 44, accuracy: 2)
    }

    func testExplicitEventFileCannotSilentlyDisappear() async throws {
        var project = try manifest()
        project.mediaSources?[0].sources.events = "missing-events.json"
        do {
            _ = try await StudioCompositionBuilder.build(project: project, paths: paths, renderSize: size)
            XCTFail("A missing capture-events sidecar must fail the build")
        } catch let error as NSError {
            XCTAssertEqual(error.domain, NSCocoaErrorDomain)
            XCTAssertEqual(error.code, NSFileReadNoSuchFileError)
        }
    }

    func testFractionalClipDurationsDoNotAccumulateRoundingAtCuts() async throws {
        var project = try manifest()
        let clips = (0..<19).map {
            StudioTimelineClip(id: "repeat-\($0)", sourceId: "import", sourceStart: 0.01, sourceEnd: 0.51,
                               edits: StudioEdits(speed: [.init(start: 0, end: 1, rate: 3.7)]))
        }
        project.timeline = StudioTimeline(clips: clips)
        let build = try await StudioCompositionBuilder.build(project: project, paths: paths, renderSize: size)
        let instructions = try XCTUnwrap(build.videoComposition.instructions as? [StudioVideoCompositionInstruction])
        XCTAssertEqual(instructions.count, clips.count)
        for (index, instruction) in instructions.enumerated() {
            let exactStart = Double(index) * 0.5 / 3.7
            XCTAssertEqual(instruction.timeRange.start, CMTime(seconds: exactStart, preferredTimescale: 48_000))
            XCTAssertEqual(instruction.primary.position(at: instruction.timeRange.start, map: instruction.primary.renderState.read().timeMap).source, 0.01)
        }
        XCTAssertEqual(build.composition.duration, CMTime(seconds: Double(clips.count) * 0.5 / 3.7, preferredTimescale: 48_000))
        XCTAssertEqual(build.composition.tracks(withMediaType: .video).count, 1)

        // Each clip's range is rounded to ticks. An annotation starting on any frame is still drawn from it.
        let map = try XCTUnwrap(StudioTimelineMap(project: project))
        let frameDuration = build.videoComposition.frameDuration
        var frame = CMTime.zero
        var checked = 0
        while frame < build.composition.duration {
            let instruction = try XCTUnwrap(instructions.first { $0.timeRange.containsTime(frame) })
            let exact = try XCTUnwrap(map.sourcePosition(atProjectTime: frame.seconds)).sourceTime
            let layer = instruction.primary
            let drawn = layer.annotationTime(at: frame, map: layer.renderState.read().timeMap)
            XCTAssertGreaterThanOrEqual(drawn, exact, "Frame at \(frame.seconds)")
            XCTAssertEqual(drawn, exact, accuracy: 0.001, "Frame at \(frame.seconds)")
            frame = frame + frameDuration
            checked += 1
        }
        XCTAssertGreaterThan(checked, 30)
    }

    @MainActor
    func testFreshNarrationPreviewPrerollsAtThePlayheadWithoutStartingPlayback() async throws {
        let playback = StudioPlayback(project: try manifest(), paths: paths, renderSize: size)
        _ = try await playback.makePlayerItem()
        let time = CMTime(value: 1, timescale: 2)

        try await playback.prepareNarration(at: time)

        XCTAssertEqual(playback.player.currentTime().seconds, time.seconds, accuracy: 1.0 / 30)
        XCTAssertEqual(playback.player.rate, 0)
        XCTAssertTrue(playback.player.isMuted)
    }

    @MainActor
    func testPreviewAndExportFramesAcrossCut() async throws {
        let project = try manifest()
        let player = StudioPlayback(project: project, paths: paths, renderSize: size)
        let item = try await player.makePlayerItem()
        let preview = AVAssetImageGenerator(asset: item.asset)
        preview.videoComposition = item.videoComposition
        preview.requestedTimeToleranceBefore = .zero
        preview.requestedTimeToleranceAfter = .zero
        let directory = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent(".build/studio-rendering-tests")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let url = directory.appendingPathComponent("\(UUID().uuidString).mp4")
        defer { try? FileManager.default.removeItem(at: url) }
        try await StudioExporter.export(project: project, events: StudioEvents(), paths: paths,
                                        outputURL: url, renderSize: size, codec: .h264, quality: .standard)
        let movie = AVURLAsset(url: url)
        let export = AVAssetImageGenerator(asset: movie)
        export.requestedTimeToleranceBefore = .zero
        export.requestedTimeToleranceAfter = .zero

        let ci = CIContext(options: [.useSoftwareRenderer: true])
        func color(_ image: CIImage, x: Int) -> String {
            var pixel = [UInt8](repeating: 0, count: 4)
            ci.render(image, toBitmap: &pixel, rowBytes: 4, bounds: CGRect(x: x, y: 32, width: 1, height: 1),
                      format: .RGBA8, colorSpace: CGColorSpaceCreateDeviceRGB())
            if pixel[1] > 180 && pixel[2] < 50 { return "green" }
            if pixel[2] > 180 && pixel[1] < 50 { return "blue" }
            return pixel.prefix(3).allSatisfy { $0 < 50 } ? "black" : "\(pixel)"
        }
        func hasCaption(_ image: CIImage) -> Bool {
            let rect = CGRect(x: 24, y: 0, width: 48, height: 14)
            var rgba = [UInt8](repeating: 0, count: 48 * 14 * 4)
            ci.render(image, toBitmap: &rgba, rowBytes: 48 * 4, bounds: rect,
                      format: .RGBA8, colorSpace: CGColorSpaceCreateDeviceRGB())
            return stride(from: 0, to: rgba.count, by: 4).contains { rgba[$0] > 100 && rgba[$0 + 1] > 100 }
        }
        let expected = [0: "black", 4: "green", 14: "green", 15: "blue", 16: "blue", 23: "blue"]
        for (frame, center) in expected.sorted(by: { $0.key < $1.key }) {
            let time = CMTime(value: CMTimeValue(frame), timescale: 30)
            let written = CIImage(cgImage: try await export.image(at: time).image)
            let shown = CIImage(cgImage: try await preview.image(at: time).image)
            for image in [shown, written] {
                XCTAssertEqual(image.extent.size, size)
                XCTAssertEqual(color(image, x: 48), center, "frame \(frame)")
                if frame >= 15 { XCTAssertEqual(color(image, x: 10), "black", "Portrait is fitted, not stretched") }
                XCTAssertEqual(hasCaption(image), frame == 15 || frame == 16, "Caption timing at frame \(frame)")
            }
        }
        let windows = [0.08..<0.18, 0.32..<0.42, 0.62..<0.72]
        let rendered = try await readSound(movie, windows: windows)
        XCTAssertEqual(Double(rendered[0].crossings), 44, accuracy: 2)
        XCTAssertLessThan(rendered[1].rms, 0.001, "Speed-edited picture must have no soundtrack")
        XCTAssertEqual(Double(rendered[2].crossings), 88, accuracy: 2)
        // AAC sources don't have identical levels. Compare gain against their decoded source
        // windows; using the ratio cancels the common mono/stereo rematrix in the export.
        let native = try await readSound(AVURLAsset(url: paths.projectDirectory.appendingPathComponent("native.mp4")),
                                         windows: [windows[0]])
        let flat = try await readSound(AVURLAsset(url: paths.projectDirectory.appendingPathComponent("flat.mp4")),
                                       windows: [0.37..<0.47])
        let gainRatio = (rendered[0].rms / native[0].rms) / (rendered[2].rms / flat[0].rms)
        XCTAssertEqual(gainRatio, 3, accuracy: 0.4, "Clip-specific microphone/mixed gains")

        let highlightURL = directory.appendingPathComponent("\(UUID().uuidString).mp4")
        defer { try? FileManager.default.removeItem(at: highlightURL) }
        try await StudioExporter.export(project: project, events: StudioEvents(), paths: paths,
                                        outputURL: highlightURL, renderSize: size, codec: .h264,
                                        quality: .standard, outputRange: 0.5..<0.75)
        let highlight = AVURLAsset(url: highlightURL)
        let duration = try await highlight.load(.duration)
        XCTAssertEqual(duration.seconds, 0.25, accuracy: 1.0 / 30)
        let still = AVAssetImageGenerator(asset: highlight)
        still.requestedTimeToleranceBefore = .zero
        still.requestedTimeToleranceAfter = .zero
        let first = CIImage(cgImage: try await still.image(at: .zero).image)
        XCTAssertEqual(color(first, x: 48), "blue", "Rebase the excerpt without including the outgoing clip")
        XCTAssertTrue(hasCaption(first), "Keep captions drawn on the composition clock")
        let highlightSound = try await readSound(highlight, windows: [0.12..<0.22])
        XCTAssertEqual(Double(highlightSound[0].crossings), 88, accuracy: 2, "Keep the edited audio, rebased")
    }

    /// The green card plays as a video annotation over the second clip, which starts its source at
    /// 0.25 s. The annotation starts at 0, so its video is 0.25 s along where the clip is first seen.
    @MainActor
    func testVideoAnnotationPlaysOnItsOwnTrackInPreviewWrittenMovieAndHighlight() async throws {
        var project = try manifest()
        project.schemaVersion = 4
        let card = paths.projectDirectory.appendingPathComponent("native.mp4")
        let length = try await AVURLAsset(url: card).load(.duration).seconds
        project.overlaySources = [StudioOverlaySource(id: "card", kind: .video, file: "native.mp4", width: 64, height: 48, duration: length)]
        var annotation = StudioAnnotation(kind: StudioAnnotationKind.video, attach: .frame, x: 0.5, y: 0.5)
        annotation.id = "video"
        annotation.start = 0
        annotation.end = 0.75
        annotation.width = 0.5
        annotation.height = 0.5
        annotation.mediaSourceId = "card"
        annotation.mediaStart = 0.1
        project.timeline?.clips[1].overlays?.annotations = [annotation]

        let build = try await StudioCompositionBuilder.build(project: project, paths: paths, renderSize: size)
        let instructions = try XCTUnwrap(build.videoComposition.instructions as? [StudioVideoCompositionInstruction])
        XCTAssertEqual(instructions.map { $0.requiredSourceTrackIDs?.count }, [2, 2, 2])
        XCTAssertTrue(instructions.dropLast().allSatisfy { $0.primary.overlayTracks.isEmpty })
        let overlay = try XCTUnwrap(instructions.last?.primary.overlayTracks[0])
        XCTAssertEqual(overlay.annotationID, "video")
        XCTAssertEqual(overlay.range.start.seconds, 0.5, accuracy: 1e-4)
        XCTAssertEqual(overlay.range.end.seconds, 1, accuracy: 1e-4)
        let track = try XCTUnwrap(build.composition.track(withTrackID: overlay.trackID))
        let played = track.segments.filter { !$0.isEmpty }
        XCTAssertEqual(played.count, 1)
        XCTAssertEqual(try XCTUnwrap(played.first).timeMapping.source.start.seconds, 0.35, accuracy: 1e-4)
        XCTAssertEqual(try XCTUnwrap(played.first).timeMapping.source.duration.seconds, 0.5, accuracy: 1e-4)
        XCTAssertEqual(build.composition.tracks(withMediaType: .audio).count, 1, "A video annotation adds no sound")

        let player = StudioPlayback(project: project, paths: paths, renderSize: size)
        let item = try await player.makePlayerItem()
        let preview = AVAssetImageGenerator(asset: item.asset)
        preview.videoComposition = item.videoComposition
        preview.requestedTimeToleranceBefore = .zero
        preview.requestedTimeToleranceAfter = .zero
        let directory = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent(".build/studio-rendering-tests")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let url = directory.appendingPathComponent("\(UUID().uuidString).mp4")
        let highlightURL = directory.appendingPathComponent("\(UUID().uuidString).mp4")
        defer {
            try? FileManager.default.removeItem(at: url)
            try? FileManager.default.removeItem(at: highlightURL)
        }
        try await StudioExporter.export(project: project, events: StudioEvents(), paths: paths,
                                        outputURL: url, renderSize: size, codec: .h264, quality: .standard)
        try await StudioExporter.export(project: project, events: StudioEvents(), paths: paths,
                                        outputURL: highlightURL, renderSize: size, codec: .h264,
                                        quality: .standard, outputRange: 0.75..<1)
        func generator(_ url: URL) -> AVAssetImageGenerator {
            let generator = AVAssetImageGenerator(asset: AVURLAsset(url: url))
            generator.requestedTimeToleranceBefore = .zero
            generator.requestedTimeToleranceAfter = .zero
            return generator
        }

        let ci = CIContext(options: [.useSoftwareRenderer: true])
        func color(_ image: CIImage, x: Int) -> String {
            var pixel = [UInt8](repeating: 0, count: 4)
            ci.render(image, toBitmap: &pixel, rowBytes: 4, bounds: CGRect(x: x, y: 32, width: 1, height: 1),
                      format: .RGBA8, colorSpace: CGColorSpaceCreateDeviceRGB())
            if pixel[1] > 180 && pixel[2] < 50 { return "green" }
            if pixel[2] > 180 && pixel[1] < 50 { return "blue" }
            return pixel.prefix(3).allSatisfy { $0 < 50 } ? "black" : "\(pixel)"
        }
        // Without it, the portrait clip is blue in the middle and black at x 30 and 80.
        let frames: [(generator: AVAssetImageGenerator, time: CMTime)] = [
            (preview, CMTime(value: 23, timescale: 30)),
            (generator(url), CMTime(value: 23, timescale: 30)),
            (generator(highlightURL), .zero),
        ]
        for (index, frame) in frames.enumerated() {
            let image = CIImage(cgImage: try await frame.generator.image(at: frame.time).image)
            XCTAssertEqual(color(image, x: 48), "green", "frame \(index)")
            XCTAssertEqual(color(image, x: 30), "green", "The video is drawn beyond the clip's picture, frame \(index)")
            XCTAssertEqual(color(image, x: 80), "black", "Only where the annotation is, frame \(index)")
        }

        project.timeline?.clips[1].overlays?.annotations[0].mediaOpacity = 0.5
        let faded = try await player.apply(project: project)
        XCTAssertTrue(faded === item, "Its look redraws without a new player item")
        XCTAssertFalse(player.needsRebuild)
        project.timeline?.clips[1].overlays?.annotations[0].mediaStart = 0.2
        let dragged = try await player.apply(project: project, holdingVideoOverlayTiming: true)
        XCTAssertTrue(dragged === item, "A slider drag keeps the item")
        XCTAssertTrue(player.needsRebuild)
        project.timeline?.clips[0].edits.cuts = []
        let recut = try await player.apply(project: project, holdingVideoOverlayTiming: true)
        XCTAssertFalse(recut === item, "Only video timing is held")
        XCTAssertFalse(player.needsRebuild)
        project.timeline?.clips[1].overlays?.annotations[0].mediaLoop = true
        let looped = try await player.apply(project: project)
        XCTAssertFalse(looped === recut, "Its timing rebuilds the composition")
    }

    private func readSound(_ movie: AVAsset, windows: [Range<Double>]) async throws -> [(rms: Double, crossings: Int)] {
        let audio = try await movie.loadTracks(withMediaType: .audio)
        XCTAssertEqual(audio.count, 1)
        let reader = try AVAssetReader(asset: movie)
        let sound = AVAssetReaderTrackOutput(track: try XCTUnwrap(audio.first), outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: 48_000, AVNumberOfChannelsKey: 1,
            AVLinearPCMBitDepthKey: 32, AVLinearPCMIsFloatKey: true, AVLinearPCMIsNonInterleaved: false,
        ])
        reader.add(sound)
        XCTAssertTrue(reader.startReading())
        var crossings = Array(repeating: 0, count: windows.count), counts = crossings
        var energy = Array(repeating: 0.0, count: windows.count)
        var previous: Float = 0
        while let sample = sound.copyNextSampleBuffer() {
            let block = try XCTUnwrap(sample.dataBuffer)
            var data = [Float](repeating: 0, count: block.dataLength / MemoryLayout<Float>.size)
            XCTAssertEqual(CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: block.dataLength, destination: &data), noErr)
            let start = sample.presentationTimeStamp.seconds
            for (i, value) in data.enumerated() {
                let seconds = start + Double(i) / 48_000
                if let window = windows.firstIndex(where: { $0.contains(seconds) }) {
                    energy[window] += Double(value * value)
                    counts[window] += 1
                    if previous < 0, value >= 0 { crossings[window] += 1 }
                }
                previous = value
            }
        }
        XCTAssertEqual(reader.status, .completed)
        return windows.indices.map { (sqrt(energy[$0] / Double(counts[$0])), crossings[$0]) }
    }

    @MainActor
    func testNarrationMixAndSilencesInPreviewAndWrittenMovie() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.copyItem(at: paths.projectDirectory, to: folder)
        defer { try? FileManager.default.removeItem(at: folder) }
        let owned = StudioProjectPaths(id: paths.id, projectDirectory: folder, projectJSONURL: paths.projectJSONURL,
                                       screenURL: paths.screenURL, cameraURL: nil, eventsURL: paths.eventsURL, posterURL: paths.posterURL)
        let wav = folder.appendingPathComponent("test.wav")
        let format = try XCTUnwrap(AVAudioFormat(standardFormatWithSampleRate: 44_100, channels: 1))
        let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 44100))
        let channel = try XCTUnwrap(buffer.floatChannelData?[0])
        buffer.frameLength = buffer.frameCapacity
        for index in 0..<44100 { channel[index] = Float(0.15 * sin(2 * Double.pi * 1200 * Double(index) / 44100)) }
        let input = try AVAudioFile(forWriting: wav, settings: format.settings)
        try input.write(from: buffer)
        input.close()
        let originalPeaks = try await StudioSourceAudioPeaks.read(url: wav, duration: 1)
        let original = StudioProject(id: "waveform", sources: StudioSources(screen: StudioScreenSource(width: 64, height: 48, duration: 1)))
        let originalLevels = originalPeaks.levels(project: original, start: 0, end: 1, count: 100)
        XCTAssertTrue(originalLevels.allSatisfy { $0 > 0.1 && $0 < 0.2 })
        let source = try await StudioNarrationMedia.copy(from: wav, into: folder)
        let peaks = try await StudioNarrationMedia.peaks(for: source, directory: folder)
        XCTAssertGreaterThan(peaks[20], 0.05)
        var project = try manifest()
        let playback = StudioPlayback(project: project, paths: owned, renderSize: size)
        let before = try await playback.makePlayerItem()
        project = try StudioTimelineSound.edit(project, clipID: "native", silences: [StudioTimeRange(start: 0.05, end: 0.25)])
        project = try StudioTimelineSound.edit(project, clipID: "rotated", muted: true)
        project = try StudioTimelineSound.add(project, source: source, name: "First", start: 0.3)
        project.timeline?.audioClips.append(StudioAudioClip(id: "second", sourceId: source.id, projectStart: 0.55,
                                                          sourceStart: 0.25, sourceEnd: source.duration))
        let item = try await playback.apply(project: project)
        XCTAssertFalse(item === before)
        let duration = try await item.asset.load(.duration)
        XCTAssertEqual(duration.seconds, 1, accuracy: 0.0001)
        let output = folder.appendingPathComponent("output.mp4")
        try await StudioExporter.export(project: project, events: StudioEvents(), paths: owned, outputURL: output,
                                        renderSize: size, codec: .h264, quality: .standard)
        let sound = try await readSound(AVURLAsset(url: output), windows: [0.01..<0.04, 0.11..<0.19, 0.34..<0.44, 0.7..<0.8])
        XCTAssertGreaterThan(sound[0].rms, 0.001)
        XCTAssertLessThan(sound[1].rms, 0.001)
        XCTAssertEqual(Double(sound[2].crossings), 120, accuracy: 3)
        XCTAssertEqual(sound[3].rms / sound[2].rms, 2, accuracy: 0.15)
    }

    @MainActor
    func testOverlappingMusicFadesInPreviewAndWrittenMovie() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.copyItem(at: paths.projectDirectory, to: folder)
        defer { try? FileManager.default.removeItem(at: folder) }
        let owned = StudioProjectPaths(id: paths.id, projectDirectory: folder, projectJSONURL: paths.projectJSONURL,
                                       screenURL: paths.screenURL, cameraURL: nil, eventsURL: paths.eventsURL, posterURL: paths.posterURL)
        let wav = folder.appendingPathComponent("tone.wav")
        let format = try XCTUnwrap(AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 1))
        let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 48_000))
        buffer.frameLength = buffer.frameCapacity
        let channel = try XCTUnwrap(buffer.floatChannelData?[0])
        for index in 0..<Int(buffer.frameLength) {
            channel[index] = Float(0.3 * sin(2 * .pi * 1_200 * Double(index) / 48_000))
        }
        let input = try AVAudioFile(forWriting: wav, settings: format.settings)
        try input.write(from: buffer)
        input.close()
        let source = try await StudioNarrationMedia.copy(from: wav, into: folder)

        var project = try manifest()
        project = try StudioTimelineSound.edit(project, clipID: "native", muted: true)
        project = try StudioTimelineSound.edit(project, clipID: "rotated", muted: true)
        project.schemaVersion = 3
        project.timeline?.audioSources = [source]
        project.timeline?.audioClips = [
            .init(id: "first", sourceId: source.id, sourceEnd: 0.75, volume: 0.5,
                  music: .init(fadeIn: 0.25, fadeOut: 0.25)),
            .init(id: "second", sourceId: source.id, projectStart: 0.5, sourceEnd: source.duration, volume: 0.25,
                  music: .init(fadeIn: 0.5, fadeOut: 1.5)),
        ]

        let playback = StudioPlayback(project: project, paths: owned, renderSize: size)
        let item = try await playback.makePlayerItem()
        let duration = try await item.asset.load(.duration)
        XCTAssertEqual(duration.seconds, 1, accuracy: 0.0001)
        let parameters = try XCTUnwrap(item.audioMix).inputParameters
        XCTAssertEqual(parameters.count, 2, "Overlapping music needs independent composition tracks.")
        XCTAssertEqual(Set(parameters.map(\.trackID)).count, 2)

        func ramp(_ mix: AVAudioMixInputParameters, at seconds: Double) -> (range: CMTimeRange, from: Float, to: Float)? {
            var from: Float = 0, to: Float = 0
            var range = CMTimeRange.zero
            guard mix.getVolumeRamp(for: CMTime(seconds: seconds, preferredTimescale: 48_000),
                                    startVolume: &from, endVolume: &to, timeRange: &range) else { return nil }
            return (range, from, to)
        }
        // Identify both ramps at the same overlapping instant, without assuming track order.
        let first = try XCTUnwrap(parameters.first { ramp($0, at: 0.5625)?.to == 0 })
        let second = try XCTUnwrap(parameters.first { ramp($0, at: 0.5625)?.from == 0 })
        XCTAssertNotEqual(first.trackID, second.trackID)
        func check(_ mix: AVAudioMixInputParameters, at time: Range<Double>, from: Float, to: Float,
                   file: StaticString = #filePath, line: UInt = #line) throws {
            let midpoint = (time.lowerBound + time.upperBound) / 2
            let actual = try XCTUnwrap(ramp(mix, at: midpoint), file: file, line: line)
            XCTAssertEqual(actual.range.start.seconds, time.lowerBound, accuracy: 0.0001, file: file, line: line)
            XCTAssertEqual(actual.range.end.seconds, time.upperBound, accuracy: 0.0001, file: file, line: line)
            XCTAssertEqual(actual.from, from, file: file, line: line)
            XCTAssertEqual(actual.to, to, file: file, line: line)
        }
        try check(first, at: 0..<0.25, from: 0, to: 0.5)
        try check(first, at: 0.25..<0.5, from: 0.5, to: 0.5)
        try check(first, at: 0.5..<0.75, from: 0.5, to: 0)
        // Only 0.5 s of the second clip fits: both requested fades shrink by 0.5 / 2.
        try check(second, at: 0.5..<0.625, from: 0, to: 0.25)
        try check(second, at: 0.625..<1, from: 0.25, to: 0)

        let output = folder.appendingPathComponent("music.mp4")
        try await StudioExporter.export(project: project, events: StudioEvents(), paths: owned, outputURL: output,
                                        renderSize: size, codec: .h264, quality: .standard)
        let sound = try await readSound(AVURLAsset(url: output),
                                        windows: [0.105..<0.145, 0.355..<0.395, 0.5425..<0.5825, 0.855..<0.895])
        let full = sound[1].rms
        XCTAssertGreaterThan(full, 0.05)
        XCTAssertEqual(sound[0].rms / full, 0.5, accuracy: 0.08, "First clip halfway through its fade-in.")
        // The two tones are in phase. At 0.5625 their gains sum to 0.375 + 0.125.
        XCTAssertEqual(sound[2].rms / full, 1, accuracy: 0.08, "Both clips contribute during the overlap.")
        XCTAssertEqual(sound[3].rms / full, 1.0 / 6, accuracy: 0.06, "Second clip fades to zero at the video end.")
    }

    // MARK: - Voice cleanup

    /// White noise from a fixed seed, so every run hears the same fan.
    private static func noise(_ count: Int, amplitude: Float, seed: UInt64 = 0x855) -> [Float] {
        var state = seed
        return (0..<count).map { _ in
            state = state &* 6364136223846793005 &+ 1442695040888963407
            return amplitude * (Float(state >> 40) / Float(1 << 24) * 2 - 1)
        }
    }

    private static func rms(_ samples: ArraySlice<Float>) -> Float {
        sqrt(samples.reduce(0) { $0 + $1 * $1 } / Float(max(1, samples.count)))
    }

    private static func cleaned(_ input: [Float], _ cleanup: StudioVoiceCleanup, blockSize: Int = 1_024) throws -> [Float] {
        var samples = input
        let parameters = try XCTUnwrap(StudioVoiceCleanupParameters(cleanup))
        let processor = StudioVoiceCleanupProcessor(sampleRate: 48_000, channelCount: 1)
        samples.withUnsafeMutableBufferPointer { buffer in
            // Blocks of a player's size, not the whole signal at once.
            var offset = 0
            while offset < buffer.count {
                let count = min(blockSize, buffer.count - offset)
                processor.process([buffer.baseAddress!], offset: offset, frameCount: count, parameters: parameters)
                offset += count
            }
        }
        return samples
    }

    func testReduceNoiseLowersASteadyFanAndKeepsTheVoice() throws {
        let rate = 48_000
        var input = Self.noise(3 * rate, amplitude: 0.05)
        for i in (2 * rate)..<(3 * rate) { input[i] += Float(0.1 * sin(2 * Double.pi * 1_000 * Double(i) / Double(rate))) }
        let output = try Self.cleaned(input, StudioVoiceCleanup(reduceNoise: true, noiseStrength: 1))
        let fanBefore = Self.rms(input[(rate)..<(2 * rate)])
        let fanAfter = Self.rms(output[(rate)..<(2 * rate)])
        XCTAssertLessThan(20 * log10(fanAfter / fanBefore), -12, "The fan should drop by more than 12 dB.")
        let early = 20 * log10(Self.rms(output[(rate / 4)..<(rate / 2)]) / Self.rms(input[(rate / 4)..<(rate / 2)]))
        XCTAssertLessThan(early, -10, "A quarter second after a start or seek, the room is already learned.")
        let voice = Self.rms(output[(2 * rate + rate / 4)..<(3 * rate)])
        XCTAssertEqual(voice, 0.0707, accuracy: 0.015, "The tone is kept near its level.")
        XCTAssertEqual(try Self.cleaned(input, StudioVoiceCleanup(reduceNoise: true, noiseStrength: 1)), output, "Deterministic")
        let gentle = try Self.cleaned(input, StudioVoiceCleanup(reduceNoise: true, noiseStrength: 0))
        XCTAssertGreaterThan(Self.rms(gentle[(rate)..<(2 * rate)]), fanAfter, "Strength sets how deep the cut goes.")
    }

    func testDenoisingPreservesVoicedStartsAndLearnsWhineAfterDigitalSilence() throws {
        let rate = 48_000
        let cleanup = StudioVoiceCleanup(reduceNoise: true, noiseStrength: 1)
        func tone(_ frequency: Double, at index: Int) -> Float {
            Float(sin(2 * Double.pi * frequency * Double(index) / Double(rate)))
        }
        let voice = (0..<(3 * rate)).map { i in
            0.085 * tone(440, at: i) + 0.035 * tone(880, at: i) + 0.025 * tone(1_320, at: i)
        }
        let voiced = try Self.cleaned(voice, cleanup, blockSize: 317)
        for start in [rate / 20, rate, 2 * rate] {
            let range = start..<(start + rate / 5)
            XCTAssertGreaterThan(Self.rms(voiced[range]), Self.rms(voice[range]) * 0.75)
        }

        let noise = (0..<(3 * rate)).map { i in i < rate / 2 ? 0 : 0.03 * tone(700, at: i) }
        let cleaned = try Self.cleaned(noise, cleanup, blockSize: 317)
        XCTAssertEqual(Self.rms(cleaned[..<(rate / 2)]), 0)
        XCTAssertLessThan(Self.rms(cleaned[rate...]), Self.rms(noise[rate...]) * 0.25)
    }

    func testLevelingLearnsAudibleRoomNoiseAndKeepsGainRampsAcrossBuffers() throws {
        let rate = 48_000
        let room = Array(repeating: Float(0), count: rate / 2) + Self.noise(3 * rate, amplitude: 0.0078)
        let cleanup = StudioVoiceCleanup(levelVoice: true, levelStrength: 1)
        let quiet = try Self.cleaned(room, cleanup, blockSize: 317)
        XCTAssertEqual(Self.rms(quiet[rate...]), Self.rms(room[rate...]), accuracy: 0.0001)

        var spoken = room
        for i in rate..<spoken.count {
            spoken[i] += Float(0.03 * sin(2 * Double.pi * 300 * Double(i) / Double(rate)))
        }
        let reference = try Self.cleaned(spoken, cleanup)
        XCTAssertGreaterThan(Self.rms(reference[(2 * rate)...]), Self.rms(spoken[(2 * rate)...]) * 2)
        XCTAssertEqual(try Self.cleaned(spoken, cleanup, blockSize: 317), reference)
    }

    func testLevelVoiceRaisesAQuietVoiceButNotTheRoomOrPastFullScale() throws {
        let rate = 48_000
        var input = Self.noise(3 * rate, amplitude: 0.001)
        for i in rate..<(3 * rate) { input[i] += Float(0.01 * sin(2 * Double.pi * 300 * Double(i) / Double(rate))) }
        let output = try Self.cleaned(input, StudioVoiceCleanup(levelVoice: true, levelStrength: 1))
        XCTAssertEqual(Self.rms(output[(rate / 4)..<rate]), Self.rms(input[(rate / 4)..<rate]), accuracy: 0.0002,
                       "The room before anyone speaks is not raised.")
        let gain = 20 * log10(Self.rms(output[(5 * rate / 2)..<(3 * rate)]) / Self.rms(input[(5 * rate / 2)..<(3 * rate)]))
        XCTAssertEqual(gain, 18, accuracy: 2, "A voice at -43 dB is raised by the most leveling allows.")
        let half = try Self.cleaned(input, StudioVoiceCleanup(levelVoice: true, levelStrength: 0.5))
        let halfGain = 20 * log10(Self.rms(half[(5 * rate / 2)..<(3 * rate)]) / Self.rms(input[(5 * rate / 2)..<(3 * rate)]))
        XCTAssertEqual(halfGain, 9, accuracy: 2)

        let loud = (0..<rate).map { Float(0.99 * sin(2 * Double.pi * 200 * Double($0) / Double(rate))) }
        let limited = try Self.cleaned(loud, StudioVoiceCleanup(levelVoice: true, levelStrength: 1))
        XCTAssertLessThanOrEqual(limited.map(abs).max() ?? 0, 0.9)
    }

    @MainActor
    func testVoiceCleanupPlaysInPreviewAndExportWithoutChangingTheNarrationFile() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.copyItem(at: paths.projectDirectory, to: folder)
        defer { try? FileManager.default.removeItem(at: folder) }
        let owned = StudioProjectPaths(id: paths.id, projectDirectory: folder, projectJSONURL: paths.projectJSONURL,
                                       screenURL: paths.screenURL, cameraURL: nil, eventsURL: paths.eventsURL, posterURL: paths.posterURL)
        let wav = folder.appendingPathComponent("noisy.wav")
        let format = try XCTUnwrap(AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 1))
        let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 48_000))
        let channel = try XCTUnwrap(buffer.floatChannelData?[0])
        buffer.frameLength = buffer.frameCapacity
        // A fan throughout, and a voice-like tone over the second half.
        for (index, value) in Self.noise(48_000, amplitude: 0.05).enumerated() {
            channel[index] = value + (index >= 24_000 ? Float(0.1 * sin(2 * Double.pi * 1_000 * Double(index) / 48_000)) : 0)
        }
        let input = try AVAudioFile(forWriting: wav, settings: format.settings)
        try input.write(from: buffer)
        input.close()
        let source = try await StudioNarrationMedia.copy(from: wav, into: folder)
        let narrationURL = try source.url(in: folder)
        let recorded = try Data(contentsOf: narrationURL)

        var project = try manifest()
        project = try StudioTimelineSound.edit(project, clipID: "native", muted: true)
        project = try StudioTimelineSound.edit(project, clipID: "rotated", muted: true)
        project = try StudioTimelineSound.add(project, source: source, name: "Voice", start: 0)
        let id = try XCTUnwrap(project.timeline?.audioClips.first?.id)
        let windows = [0.25..<0.45, 0.7..<0.9]
        func exported(_ project: StudioProject) async throws -> [(rms: Double, crossings: Int)] {
            let url = folder.appendingPathComponent("\(UUID().uuidString).mp4")
            try await StudioExporter.export(project: project, events: StudioEvents(), paths: owned, outputURL: url,
                                            renderSize: size, codec: .h264, quality: .standard)
            return try await readSound(AVURLAsset(url: url), windows: windows)
        }
        let plain = try await exported(project)

        let playback = StudioPlayback(project: project, paths: owned, renderSize: size)
        let item = try await playback.makePlayerItem()
        XCTAssertFalse(item.audioMix?.inputParameters.contains { $0.audioTapProcessor != nil } ?? false)
        let cleaned = try StudioTimelineSound.edit(project, clipID: id, voiceCleanup: StudioVoiceCleanup(reduceNoise: true, noiseStrength: 1))
        let remixed = try await playback.apply(project: cleaned)
        XCTAssertTrue(remixed === item, "Cleanup remixes the playing item.")
        let tapped = try XCTUnwrap(item.audioMix)
        XCTAssertTrue(tapped.inputParameters.contains { $0.audioTapProcessor != nil })
        let stronger = try StudioTimelineSound.edit(cleaned, clipID: id, voiceCleanup: StudioVoiceCleanup(reduceNoise: true, noiseStrength: 0.9))
        _ = try await playback.apply(project: stronger)
        XCTAssertTrue(item.audioMix === tapped, "A new strength reaches the playing tap without a new mix.")

        let sound = try await exported(cleaned)
        XCTAssertLessThan(sound[0].rms, plain[0].rms * 0.3, "The fan drops in the written movie: \(plain) -> \(sound)")
        XCTAssertEqual(sound[1].rms, 0.0707, accuracy: 0.02)
        XCTAssertEqual(Double(sound[1].crossings), 200, accuracy: 6)
        XCTAssertEqual(try Data(contentsOf: narrationURL), recorded, "The narration file is never changed.")
    }

    @MainActor
    func testColorFadesAndDissolveInPreviewAndWrittenMovie() async throws {
        var project = try manifest()
        func clip(_ id: String, _ source: String, _ entry: StudioClipTransition = .cut) -> StudioTimelineClip {
            StudioTimelineClip(id: id, sourceId: source, sourceStart: 0, sourceEnd: 1, transitionIn: entry,
                               scenes: [StudioScene(layout: .screen)], audio: StudioAudio())
        }
        var outgoing = clip("c", "recording", .fadeThroughWhite)
        outgoing.overlays = StudioOverlays(annotations: [
            StudioAnnotation(id: "hide", kind: "redact", attach: .frame, start: 0.60, end: 0.68,
                             x: 0.5, y: 0.5, fill: "#000000", width: 1, height: 1, redactStyle: .solid)
        ])
        var incoming = clip("d", "import")
        // Enlarge the blue portrait picture into its left black bar, above the vertical midpoint.
        incoming.overlays = StudioOverlays(annotations: [
            StudioAnnotation(id: "lens", kind: StudioAnnotationKind.magnify, attach: .frame, end: 1,
                             x: 42.0 / 96, y: 0.25, zoom: 4, diameter: 0.85)
        ])
        // A source cut inside the dissolve must not restart its ramp. A later slow
        // piece makes up the cut's duration so both source cards still last one second.
        incoming.edits = StudioEdits(cuts: [.init(start: 0.1875, end: 0.3125)], speed: [.init(start: 0.625, end: 0.75, rate: 0.5)])
        project.timeline = StudioTimeline(clips: [clip("a", "recording"), clip("b", "import", .fadeThroughBlack), outgoing, incoming])
        let playback = StudioPlayback(project: project, paths: paths, renderSize: size)
        let before = try await playback.makePlayerItem()
        let originalDuration = try await before.asset.load(.duration)
        XCTAssertEqual(originalDuration.seconds, 4, accuracy: 0.0001)
        let instructions = try XCTUnwrap(before.videoComposition?.instructions as? [StudioVideoCompositionInstruction])
        for boundary in [1.0, 2.0] {
            let join = CMTime(seconds: boundary, preferredTimescale: 48_000)
            let outgoing = try XCTUnwrap(instructions.first { $0.timeRange.end == join })
            let incoming = try XCTUnwrap(instructions.first { $0.timeRange.start == join })
            XCTAssertNotEqual(outgoing.primary.screenTrackID, incoming.primary.screenTrackID,
                              "The asset switch must not interrupt either half of the fade.")
        }
        let colorFadeSound = try await before.asset.loadTracks(withMediaType: .audio)
        XCTAssertEqual(colorFadeSound.count, 1)
        project.timeline?.clips[3].transitionIn = .crossDissolve
        let item = try await playback.apply(project: project)
        XCTAssertFalse(item === before)
        let editedDuration = try await item.asset.load(.duration)
        XCTAssertEqual(editedDuration.seconds, 3.5, accuracy: 0.0001)
        let mid = CMTime(seconds: 2.75, preferredTimescale: 48_000)
        let ramps = try XCTUnwrap(item.audioMix).inputParameters.compactMap { parameters -> [Float]? in
            var start: Float = 0, end: Float = 0
            var range = CMTimeRange.zero
            guard parameters.getVolumeRamp(for: mid, startVolume: &start, endVolume: &end, timeRange: &range) else { return nil }
            XCTAssertEqual(range.start.seconds, 2.5, accuracy: 0.0001)
            XCTAssertEqual(range.duration.seconds, 0.5, accuracy: 0.0001)
            return [start, end]
        }
        XCTAssertEqual(ramps.sorted { $0[0] < $1[0] }, [[0, 1], [1, 0]])

        let url = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).mp4")
        defer { try? FileManager.default.removeItem(at: url) }
        try await StudioExporter.export(project: project, events: StudioEvents(), paths: paths, outputURL: url,
                                        renderSize: size, codec: .h264, quality: .standard)
        let movie = AVURLAsset(url: url)
        let writtenDuration = try await movie.load(.duration)
        XCTAssertEqual(writtenDuration.seconds, 3.5, accuracy: 1.0 / 30)
        let preview = AVAssetImageGenerator(asset: item.asset)
        preview.videoComposition = item.videoComposition
        let context = CIContext(options: [.useSoftwareRenderer: true])
        // At frame 79 only the outgoing image is redacted: the incoming blue must still show.
        let samples = [(15, [0, 255, 0]), (26, [0, 136, 0]), (30, [0, 0, 0]), (34, [0, 0, 136]),
                       (45, [0, 0, 255]), (56, [119, 119, 255]), (60, [255, 255, 255]), (64, [119, 255, 119]),
                       (75, [0, 255, 0]), (79, [0, 0, 68]), (82, [0, 136, 119]), (90, [0, 0, 255])]
        for generator in [preview, AVAssetImageGenerator(asset: movie)] {
            generator.requestedTimeToleranceBefore = .zero
            generator.requestedTimeToleranceAfter = .zero
            for (frame, rgb) in samples {
                let image = try await generator.image(at: CMTime(value: Int64(frame), timescale: 30)).image
                let points = frame >= 75 ? [(48, 32), (25, 48)] : [(48, 32)]
                for (x, y) in points {
                    var pixel = [UInt8](repeating: 0, count: 4)
                    context.render(CIImage(cgImage: image), toBitmap: &pixel, rowBytes: 4,
                                   bounds: CGRect(x: x, y: y, width: 1, height: 1), format: .RGBA8,
                                   colorSpace: CGColorSpaceCreateDeviceRGB())
                    for channel in 0..<3 {
                        XCTAssertEqual(Double(pixel[channel]), Double(rgb[channel]), accuracy: 28,
                                       "\(generator === preview ? "Preview" : "Export") frame \(frame) at \(x), \(y): \(pixel)")
                    }
                }
            }
        }
        let sound = try await readSound(movie, windows: [2.30..<2.40, 2.70..<2.80, 3.25..<3.35])
        XCTAssertEqual(Double(sound[0].crossings), 44, accuracy: 2)
        XCTAssertEqual(Double(sound[2].crossings), 88, accuracy: 2)
        let midpointLevel = hypot(sound[0].rms, sound[2].rms) / 2
        XCTAssertEqual(sound[1].rms, midpointLevel, accuracy: midpointLevel * 0.12)
    }

    @MainActor
    func testClipIsolationAndLiveUpdates() async throws {
        var project = try manifest()
        let playback = StudioPlayback(project: project, paths: paths, renderSize: size)
        let item = try await playback.makePlayerItem()
        let composition = try XCTUnwrap(item.asset as? AVComposition)
        let video = try XCTUnwrap(item.videoComposition)
        let instructions = try XCTUnwrap(video.instructions as? [StudioVideoCompositionInstruction])
        XCTAssertEqual(composition.duration.seconds, 1, accuracy: 0.0001)
        XCTAssertEqual(video.frameDuration, CMTime(value: 1, timescale: 30))
        XCTAssertEqual(instructions.map(\.timeRange.start.seconds), [0, 0.25, 0.5])
        XCTAssertEqual(instructions.map { $0.requiredSourceTrackIDs?.count }, [2, 2, 1])
        XCTAssertEqual(instructions.map { $0.primary.renderState.read().events.clicks.count }, [1, 1, 0])
        XCTAssertEqual(instructions.map { $0.primary.position(at: $0.timeRange.start, map: $0.primary.renderState.read().timeMap).source },
                       [0, 0.5, 0.25])
        let imported = try XCTUnwrap(instructions.last?.primary)
        XCTAssertEqual(imported.renderState.read().captions, [.init(start: 0, end: 0.25, text: "Second")])
        let tracks = composition.tracks(withMediaType: .audio)
        XCTAssertEqual(tracks.count, 1)
        let sound = try XCTUnwrap(tracks.first)
        XCTAssertEqual(sound.segments.filter { !$0.isEmpty }.map(\.timeMapping.target), [
            CMTimeRange(start: .zero, duration: CMTime(value: 1, timescale: 4)),
            CMTimeRange(start: CMTime(value: 1, timescale: 2), duration: CMTime(value: 1, timescale: 2)),
        ])
        func volume(at seconds: Double) throws -> Float {
            let mix = try XCTUnwrap(item.audioMix?.inputParameters.first)
            var start: Float = 0, end: Float = 0
            var range = CMTimeRange.zero
            XCTAssertTrue(mix.getVolumeRamp(for: CMTime(seconds: seconds, preferredTimescale: 600),
                                            startVolume: &start, endVolume: &end, timeRange: &range))
            return start
        }
        XCTAssertEqual(try volume(at: 0), 0.75)
        XCTAssertEqual(try volume(at: 0.5), 0.25)
        project.timeline?.clips[1].audio?.volume = 0.5
        project.timeline?.clips[1].captions?.cues[0].text = "Edited"
        let changedLook = try await playback.apply(project: project)
        XCTAssertTrue(changedLook === item)
        XCTAssertEqual(try volume(at: 0.5), 0.5)
        XCTAssertEqual(imported.renderState.read().captions.first?.text, "Edited")
        project.timeline?.clips.reverse()
        let reordered = try await playback.apply(project: project)
        XCTAssertFalse(reordered === item)
        let first = try XCTUnwrap(reordered.videoComposition?.instructions.first as? StudioVideoCompositionInstruction).primary
        XCTAssertNil(first.cameraTrackID)
        XCTAssertEqual(first.renderState.read().project.sources.screen.file, "flat.mp4")
    }

    // MARK: - Caption finished video

    /// Give the shared fixture real media, using the green test card and lossless tone markers.
    /// The source changes pitch at the join; the two trims of the narration have different pitches.
    private func markedProject(extraMicrophone: Bool = false) async throws -> (StudioProject, StudioProjectPaths) {
        var project = try StudioPlanFixtures.project("../timeline/finished-captions.json")
        let folder = StudioPlanFixtures.repositoryRoot.appendingPathComponent(".build/studio-rendering-tests/\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: folder) }

        func tone(_ filename: String, seconds: Int, pitch: (Double) -> Double) throws -> URL {
            let url = folder.appendingPathComponent(filename)
            let format = try XCTUnwrap(AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 48_000, channels: 1, interleaved: true))
            let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(seconds * 48_000)))
            buffer.frameLength = buffer.frameCapacity
            let samples = try XCTUnwrap(buffer.int16ChannelData?[0])
            for index in 0..<Int(buffer.frameLength) {
                let time = Double(index) / 48_000
                samples[index] = Int16(4000 * sin(2 * .pi * pitch(time) * time))
            }
            let file = try AVAudioFile(forWriting: url, settings: format.settings, commonFormat: .pcmFormatInt16, interleaved: true)
            defer { file.close() }
            try file.write(from: buffer)
            return url
        }

        let source = try tone("original.wav", seconds: 6) { time in
            if (1..<2).contains(time) { return 660 } // Cut out.
            return time < 4 ? 440 : 880
        }
        _ = try tone("narration-test.wav", seconds: 5) { $0 < 4 ? 1200 : 1600 }
        let card = AVURLAsset(url: paths.projectDirectory.appendingPathComponent("native.mp4"))
        let videos = try await card.loadTracks(withMediaType: .video)
        let movie = AVMutableComposition()
        let video = try XCTUnwrap(movie.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid))
        for second in 0..<6 {
            try video.insertTimeRange(CMTimeRange(start: .zero, duration: CMTime(value: 1, timescale: 1)),
                                      of: XCTUnwrap(videos.first), at: CMTime(value: Int64(second), timescale: 1))
        }
        var tracks = [source]
        if extraMicrophone { tracks.append(try tone("microphone.wav", seconds: 6) { _ in 2000 }) }
        for file in tracks {
            let original = AVURLAsset(url: file)
            let sounds = try await original.loadTracks(withMediaType: .audio)
            let audio = try XCTUnwrap(movie.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid))
            try audio.insertTimeRange(CMTimeRange(start: .zero, duration: CMTime(value: 6, timescale: 1)),
                                      of: XCTUnwrap(sounds.first), at: .zero)
        }
        let url = folder.appendingPathComponent("screen.mov")
        let writer = try XCTUnwrap(AVAssetExportSession(asset: movie, presetName: AVAssetExportPresetPassthrough))
        try await writer.export(to: url, as: .mov)
        project.sources.screen.file = url.lastPathComponent
        project.mediaSources?[0].sources.screen.file = url.lastPathComponent
        let owned = StudioProjectPaths(id: project.id, projectDirectory: folder, projectJSONURL: folder.appendingPathComponent("project.json"),
                                       screenURL: url, cameraURL: nil, eventsURL: paths.eventsURL, posterURL: paths.posterURL)
        return (project, owned)
    }

    private struct SpeechInput {
        let samples: [Float]

        init(_ url: URL) throws {
            let file = try AVAudioFile(forReading: url)
            defer { file.close() }
            XCTAssertEqual(file.processingFormat.sampleRate, 16_000)
            XCTAssertEqual(file.processingFormat.channelCount, 1)
            // A read can return fewer frames than requested even before the end of the WAV.
            let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: 4096))
            let channel = try XCTUnwrap(buffer.floatChannelData?[0])
            var decoded: [Float] = []
            while decoded.count < file.length {
                try file.read(into: buffer)
                guard buffer.frameLength > 0 else { break }
                decoded.append(contentsOf: UnsafeBufferPointer(start: channel, count: Int(buffer.frameLength)))
            }
            XCTAssertEqual(decoded.count, Int(file.length))
            samples = decoded
        }

        /// Measure one marker even when other voices overlap it. Each pitch fits a whole
        /// number of cycles in this 50 ms window.
        func level(_ frequency: Double, at seconds: Double) -> Double {
            let first = Int(seconds * 16_000) - 400
            guard first >= 0, first + 800 <= samples.count else { XCTFail("Missing audio at \(seconds)"); return 0 }
            var sine = 0.0, cosine = 0.0
            for index in 0..<800 {
                let phase = Double(index) * 2 * .pi * frequency / 16_000
                let sample = Double(samples[first + index])
                sine += sample * sin(phase)
                cosine += sample * cos(phase)
            }
            return hypot(sine, cosine) / 400
        }
    }

    func testFinishedRecognizerHearsReplacementAndBothSidesOfDissolveOnThePictureClock() async throws {
        let (project, owned) = try await markedProject()
        let (files, received) = AsyncStream<URL>.makeStream()
        let generator: any StudioCaptionGenerating = StudioAppleSpeechCaptionGenerator { language, allowDownload in
            XCTAssertFalse(allowDownload)
            return .init(language: language) { url, _ in
                received.yield(url)
                let input = try SpeechInput(url)
                XCTAssertEqual(input.samples.count, 4 * 16_000, "Clip the last half second of narration to picture")
                let full = input.level(1600, at: 2.25)
                XCTAssertGreaterThan(full, 0.01)
                let outgoing = full * 0.5 * 0.75 // Clip gain and microphone gain.
                let incoming = full * 0.5
                XCTAssertEqual(input.level(440, at: 0.5), outgoing, accuracy: full * 0.04)
                XCTAssertEqual(input.level(660, at: 1.1), 0, accuracy: 0.001)
                let deleted = input.level(440, at: 1.5)
                let replacement = input.level(1200, at: 1.5)
                XCTAssertEqual(deleted, 0, accuracy: 0.001)
                XCTAssertEqual(replacement, full / 2, accuracy: full * 0.08)
                XCTAssertEqual(input.level(1200, at: 2.25), replacement, accuracy: 0.002)
                XCTAssertEqual(input.level(440, at: 2.625), 0, accuracy: 0.001)
                XCTAssertEqual(input.level(880, at: 2.625), incoming * 0.25, accuracy: full * 0.04)
                XCTAssertEqual(input.level(440, at: 2.875), outgoing * 0.25, accuracy: full * 0.04)
                XCTAssertEqual(input.level(880, at: 2.875), incoming * 0.75, accuracy: full * 0.04)
                XCTAssertEqual(input.level(880, at: 3.75), 0, accuracy: 0.001)
                XCTAssertEqual(input.level(1200, at: 3.75), replacement, accuracy: 0.002)
                XCTAssertEqual(input.level(1200, at: 3.97), replacement, accuracy: 0.002)
                return [
                    .init(start: 1.25, end: 2.75, text: replacement > deleted ? "Click Save" : "Click Delete"),
                    .init(start: 4.1, end: 4.5, text: "Beyond picture"),
                ]
            }
        }
        let proposal = try await generator.generateFinished(project: project, paths: owned, language: "en-US") { _ in }
        XCTAssertEqual(proposal.language, "en-US")
        XCTAssertEqual(proposal.cues.map(\.text), ["Click Save"])
        XCTAssertEqual(proposal.cues.map(\.start), [1.25])
        XCTAssertEqual(proposal.cues.map(\.end), [2.75])
        received.finish()
        var count = 0
        for await file in files {
            count += 1
            XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
        }
        XCTAssertEqual(count, 1)
    }

    func testSingleExternalRecordingKeepsLeadingMiddleAndTrailingSilenceWithoutAnOwnedCopy() async throws {
        let (_, media) = try await markedProject(extraMicrophone: true)
        let url = media.screenURL
        let absent = media.projectDirectory.appendingPathComponent("not-owned")
        let original = StudioProjectPaths(id: paths.id, projectDirectory: absent, projectJSONURL: paths.projectJSONURL,
                                          screenURL: url, cameraURL: nil, eventsURL: paths.eventsURL, posterURL: paths.posterURL)
        let screen = StudioScreenSource(file: url.path, width: 64, height: 48, duration: 6, external: true, audioTracks: ["system", "microphone"])
        let project = StudioProject(id: paths.id, sources: StudioSources(screen: screen),
                                    edits: StudioEdits(trimEnd: 1, speed: [.init(start: 0, end: 0.2, rate: 2),
                                                                           .init(start: 0.4, end: 0.6, rate: 2),
                                                                           .init(start: 0.8, end: 1, rate: 2)]),
                                    audio: StudioAudio(systemVolume: 0.25, microphoneVolume: 0.5))
        let source = try await StudioCaptionSound.writeTemporaryFile(from: url, project: project) { _ in }
        defer { try? FileManager.default.removeItem(at: source) }
        let sound = try await StudioCaptionSound.writeFinishedFile(project: project, paths: original) { _ in }
        defer { try? FileManager.default.removeItem(at: sound.url) }
        let raw = try SpeechInput(source)
        let mix = try SpeechInput(sound.url)
        let microphone = raw.level(2000, at: 0.5)
        XCTAssertGreaterThan(microphone, 0.05)
        XCTAssertEqual(raw.level(440, at: 0.5), 0, accuracy: 0.001, "Source mode still prefers the microphone")
        XCTAssertEqual(sound.duration, 0.7, accuracy: 0.0001)
        XCTAssertEqual(mix.samples.count, 11_200)
        for second in [0.05, 0.35, 0.65] {
            XCTAssertEqual(mix.level(440, at: second), 0, accuracy: 0.001)
            XCTAssertEqual(mix.level(2000, at: second), 0, accuracy: 0.001)
        }
        for second in [0.2, 0.5] {
            let voice = mix.level(2000, at: second)
            XCTAssertGreaterThan(voice, 0.01)
            XCTAssertEqual(mix.level(440, at: second), voice / 2, accuracy: 0.005)
        }
        XCTAssertFalse(FileManager.default.fileExists(atPath: absent.path))
    }

    func testFinishedRecognitionCleansUpOnCancellationAndFailuresAndSkipsSilentMix() async throws {
        enum Failure: CaseIterable, Sendable { case cancelled, empty, failed }
        let project = try manifest()
        let (files, received) = AsyncStream<URL>.makeStream()
        for failure in Failure.allCases {
            let generator = StudioAppleSpeechCaptionGenerator { _, _ in
                .init(language: nil) { sound, _ in
                    received.yield(sound)
                    switch failure {
                    case .cancelled: throw CancellationError()
                    case .empty: return []
                    case .failed: throw CocoaError(.fileReadCorruptFile)
                    }
                }
            }
            do {
                _ = try await generator.generateFinished(project: project, paths: paths, language: nil) { _ in }
                XCTFail("An unsuccessful recognition must not produce a draft")
            } catch is CancellationError {
                XCTAssertEqual(failure, .cancelled)
            } catch let error as StudioCaptionGenerationError {
                XCTAssertNotEqual(failure, .cancelled)
                XCTAssertEqual(error == .noSpeech, failure == .empty)
            }
        }
        received.finish()
        var count = 0
        for await file in files {
            count += 1
            XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
        }
        XCTAssertEqual(count, Failure.allCases.count)

        let generator = StudioAppleSpeechCaptionGenerator { _, _ in
            .init(language: nil) { _, _ in XCTFail("A cancelled or silent mix should never reach recognition"); return [] }
        }
        let media = paths
        let reading = Task {
            try await generator.generateFinished(project: project, paths: media, language: nil) { update in
                if update.stage == .readingSound { withUnsafeCurrentTask { $0?.cancel() } }
            }
        }
        do {
            _ = try await reading.value
            XCTFail("Cancellation during decoding must stop the job")
        } catch is CancellationError {}

        var silent = project
        silent.timeline?.clips[0].audio?.volume = 0
        silent.timeline?.clips[1].audio?.volume = 0
        do {
            _ = try await generator.generateFinished(project: silent, paths: paths, language: nil) { _ in }
            XCTFail("A silent mix must not produce a draft")
        } catch let error as StudioCaptionGenerationError {
            XCTAssertEqual(error, .noSound)
        }
    }

    @MainActor
    func testFinishedCaptionsReplaceClipCaptionsEvenWithoutTransitionsAndUpdateWithoutRebuilding() async throws {
        let original = try manifest()
        var project = try StudioFinishedCaptionTrack.applying(
            to: original, language: nil, cues: [.init(start: 0.1, end: 0.9, text: "Click Save")],
            reviewedMix: StudioFinishedCaptionTrack.fingerprint(original)
        )
        project.timeline?.finishedCaptions?.overlay.enabled = true
        let playback = StudioPlayback(project: project, paths: paths, renderSize: size)
        let item = try await playback.makePlayerItem()
        let instructions = try XCTUnwrap(item.videoComposition?.instructions as? [StudioVideoCompositionInstruction])
        for instruction in instructions {
            XCTAssertEqual(instruction.timelineState?.finishedCaptions?.cues, [.init(start: 0.1, end: 0.9, text: "Click Save")])
            XCTAssertTrue(instruction.primary.renderState.read().captions.isEmpty)
        }
        let state = try XCTUnwrap(instructions.last?.timelineState)
        var remixed = project
        remixed.timeline?.clips[0].audio?.microphoneVolume = 0.25
        let stale = try await playback.apply(project: remixed)
        XCTAssertTrue(item === stale)
        XCTAssertEqual(state.finishedCaptions?.cues, [])
        XCTAssertTrue(instructions.last?.primary.renderState.read().captions.isEmpty == true)
        _ = try await playback.apply(project: project)
        XCTAssertEqual(state.finishedCaptions?.cues.first?.text, "Click Save")
        project.timeline?.finishedCaptions?.cues[0].text = "Save now"
        _ = try await playback.apply(project: project)
        XCTAssertEqual(state.finishedCaptions?.cues.first?.text, "Save now")
        project.timeline?.finishedCaptions?.active = false
        let switched = try await playback.apply(project: project)
        XCTAssertTrue(item === switched)
        XCTAssertNil(instructions.last?.timelineState?.finishedCaptions)
        XCTAssertEqual(instructions.last?.primary.renderState.read().captions.first?.text, "Second")
    }

    @MainActor
    func testPreviewAndDecodedMovieDrawOneFinishedCaptionAfterDissolvingAndNoneInGaps() async throws {
        let (fixture, owned) = try await markedProject()
        var project = fixture
        let size = CGSize(width: 320, height: 240)
        project.canvas = StudioCanvas(padding: 0, background: StudioBackground(style: .none))
        project.screen = StudioScreenStyle(cornerRadius: 0, shadow: 0)
        let overlay = StudioCaptionOverlay(enabled: true, size: .large, position: .top, appearance: .contrastPanel)
        let language = project.timeline?.finishedCaptions?.language
        project.timeline?.finishedCaptions?.overlay = overlay
        let sourceOverlay = StudioCaptionOverlay(enabled: true, size: .large, position: .bottom, appearance: .contrastPanel)
        let sourceLanguage = project.captions.language
        project.overlays.captions = sourceOverlay
        project.timeline?.clips[1].overlays = StudioOverlays(captions: sourceOverlay)

        let context = CIContext(options: [.useSoftwareRenderer: true, .workingColorSpace: NSNull(), .outputColorSpace: NSNull()])
        func band(_ image: CIImage, top: Bool) -> [UInt8] {
            let bounds = CGRect(x: 0, y: top ? 180 : 0, width: 320, height: 60)
            var rgba = [UInt8](repeating: 0, count: 320 * 60 * 4)
            context.render(image, toBitmap: &rgba, rowBytes: 320 * 4, bounds: bounds, format: .RGBA8, colorSpace: nil)
            return rgba
        }
        func check(_ generator: AVAssetImageGenerator, frame: Int, finished: String? = nil, source: String? = nil) async throws {
            generator.requestedTimeToleranceBefore = .zero
            generator.requestedTimeToleranceAfter = .zero
            let image = CIImage(cgImage: try await generator.image(at: CMTime(value: Int64(frame), timescale: 30)).image)
            for (text, style, locale) in [(finished, overlay, language), (source, sourceOverlay, sourceLanguage)] {
                let top = style.position == .top
                let actual = band(image, top: top)
                let pixels = stride(from: 0, to: actual.count, by: 4)
                guard let text else {
                    XCTAssertFalse(pixels.contains { actual[$0] > 150 && actual[$0 + 2] > 150 },
                                   "Unexpected caption at \(style.position) in frame \(frame)")
                    continue
                }
                let picture = try XCTUnwrap(StudioCaptionPainter.picture(text: text, overlay: style,
                    language: locale, canvasWidth: 320, canvasHeight: 240))
                let transform = CGAffineTransform(translationX: 0, y: CGFloat(picture.originY))
                let expected = band(CIImage(cgImage: picture.image).transformed(by: transform), top: top)
                let letters = pixels.filter { expected[$0] > 220 }
                let panel = pixels.filter { (150...156).contains(expected[$0 + 3]) && expected[$0] == 0 }
                guard !letters.isEmpty, !panel.isEmpty else { XCTFail("Empty reference caption"); return }
                // Compare the actual glyphs with the expected words. The translucent panel on green
                // also distinguishes one application (102) from two (41) or a fading caption.
                let white = letters.reduce(0.0) { $0 + Double(actual[$1]) } / Double(letters.count)
                let green = panel.reduce(0.0) { $0 + Double(actual[$1 + 1]) } / Double(panel.count)
                XCTAssertGreaterThan(white, 155, "Expected “\(text)” at frame \(frame)")
                XCTAssertEqual(green, 102, accuracy: 28, "Panel at frame \(frame)")
            }
        }

        func preview(_ item: AVPlayerItem) -> AVAssetImageGenerator {
            let generator = AVAssetImageGenerator(asset: item.asset)
            generator.videoComposition = item.videoComposition
            return generator
        }
        func export(_ project: StudioProject, to name: String) async throws -> AVAssetImageGenerator {
            let url = owned.projectDirectory.appendingPathComponent(name)
            try await StudioExporter.export(project: project, events: StudioEvents(), paths: owned,
                                            outputURL: url, renderSize: size, codec: .h264, quality: .standard)
            return AVAssetImageGenerator(asset: AVURLAsset(url: url))
        }

        let playback = StudioPlayback(project: project, paths: owned, renderSize: size)
        let item = try await playback.makePlayerItem()
        let written = try await export(project, to: "finished.mp4")
        for generator in [preview(item), written] {
            try await check(generator, frame: 45, finished: "Click Save")
            try await check(generator, frame: 63) // Gap while “Click Delete” is still present in the clip.
            try await check(generator, frame: 81, finished: "Next")
            try await check(generator, frame: 87, finished: "Next")
            try await check(generator, frame: 100) // Gap over the incoming clip's override.
            try await check(generator, frame: 112, finished: "Done") // Narration over a speed-up.
        }

        var clips = project
        clips.timeline?.finishedCaptions?.active = false
        let sourceItem = try await playback.apply(project: clips)
        try await check(preview(sourceItem), frame: 45, source: "Click Delete")
        let disabled = try await playback.apply(project: StudioFinishedCaptionTrack.omittingForMovie(project))
        try await check(preview(disabled), frame: 45)

        project.timeline?.audioClips[0].volume = 0.25
        let stale = try await playback.apply(project: project)
        try await check(preview(stale), frame: 45)
        do {
            _ = try await export(project, to: "stale.mp4")
            XCTFail("A changed mix requires review before a captioned movie can be written")
        } catch StudioExporter.Error.staleFinishedCaptions {}
        XCTAssertFalse(FileManager.default.fileExists(atPath: owned.projectDirectory.appendingPathComponent("stale.mp4").path))
        let omitted = try await export(StudioFinishedCaptionTrack.omittingForMovie(project), to: "omitted.mp4")
        try await check(omitted, frame: 45)
        try await check(omitted, frame: 81)
    }
}
