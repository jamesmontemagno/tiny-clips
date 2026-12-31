import SwiftUI
import XCTest
@testable import TinyClips

final class ScreenshotFixtureTests: XCTestCase {
    private let tolerance: CGFloat = 1e-6

    func testSharedCalloutAttachmentFixtures() throws {
        let fixture = try JSONDecoder().decode(
            CalloutFixture.self,
            from: Data(contentsOf: fixtureURL("callout", "attachment.json"))
        )
        XCTAssertFalse(fixture.cases.isEmpty)
        for item in fixture.cases {
            let actual = CalloutGeometry.attachment(
                body: item.body.rect, tip: item.tip.point,
                cornerRadius: item.cornerRadius, pointerWidth: item.pointerWidth
            )
            guard let expected = item.expected else {
                XCTAssertNil(actual, item.description)
                continue
            }
            let attachment = try XCTUnwrap(actual, item.description)
            XCTAssertEqual(attachment.edge.rawValue, expected.edge, item.description)
            assertPoint(attachment.first, expected.first, "\(item.description) first")
            assertPoint(attachment.second, expected.second, "\(item.description) second")
        }
    }

    func testSharedThoughtCloudFixtures() throws {
        let fixture = try JSONDecoder().decode(
            CloudFixture.self,
            from: Data(contentsOf: fixtureURL("callout", "cloud.json"))
        )
        XCTAssertEqual(CalloutGeometry.cloudTextFraction, fixture.textFactor)
        XCTAssertFalse(fixture.cases.isEmpty)
        for item in fixture.cases {
            let arcs = CalloutGeometry.cloudArcs(body: item.body.rect)
            XCTAssertEqual(arcs.count, item.arcs.count, item.description)
            for (index, pair) in zip(arcs, item.arcs).enumerated() {
                let label = "\(item.description) arc \(index)"
                assertPoint(pair.0.center, pair.1.center, "\(label) center")
                assertPoint(pair.0.end, pair.1.end, "\(label) end")
                XCTAssertEqual(pair.0.radius, pair.1.radius, accuracy: tolerance, label)
                XCTAssertEqual(pair.0.start, pair.1.start, accuracy: tolerance, label)
                XCTAssertEqual(pair.0.sweep, pair.1.sweep, accuracy: tolerance, label)
            }
            guard !arcs.isEmpty else { continue }
            // Puffs stay on the body, and the promised text area stays inside the cloud.
            let body = item.body.rect
            let path = CalloutGeometry.path(body: body, tip: CGPoint(x: body.midX, y: body.midY),
                                            cornerRadius: 0, pointerWidth: 0, shape: .thought)
            XCTAssertTrue(body.insetBy(dx: -0.001, dy: -0.001).contains(path.boundingBoxOfPath), item.description)
            let text = body.insetBy(dx: body.width * (1 - fixture.textFactor) / 2 + 0.01,
                                    dy: body.height * (1 - fixture.textFactor) / 2 + 0.01)
            for corner in [CGPoint(x: text.minX, y: text.minY), CGPoint(x: text.maxX, y: text.minY),
                           CGPoint(x: text.minX, y: text.maxY), CGPoint(x: text.maxX, y: text.maxY)] {
                XCTAssertTrue(path.contains(corner), "\(item.description) text corner \(corner)")
            }
        }
    }

    func testCalloutAttachmentRejectsNonFiniteGeometry() {
        let body = CGRect(x: 0, y: 0, width: 100, height: 100)
        XCTAssertNil(CalloutGeometry.attachment(body: body, tip: CGPoint(x: CGFloat.nan, y: 0), cornerRadius: 5, pointerWidth: 10))
        XCTAssertNil(CalloutGeometry.attachment(body: body, tip: CGPoint(x: 0, y: -10), cornerRadius: .infinity, pointerWidth: 10))
    }

    func testSharedMagnifySampling() throws {
        struct Sample: Decodable {
            let zoom: CGFloat
            let glassOptics: Bool
            let radius: Float
            let scale: Float
            let fringe: Float
        }
        struct Fixture: Decodable { let cases: [Sample] }
        let fixture = try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: fixtureURL("magnify", "lens.json")))
        XCTAssertFalse(fixture.cases.isEmpty)
        for sample in fixture.cases {
            let lens = MagnifyLens(zoom: sample.zoom, glassOptics: sample.glassOptics)
            let actual = lens.sampling(radius: sample.radius)
            XCTAssertEqual(actual.scale, sample.scale, accuracy: Float(tolerance))
            XCTAssertEqual(actual.fringe, sample.fringe, accuracy: Float(tolerance))
        }
    }

    func testSharedSpotlightFixtures() throws {
        struct Size: Decodable { let width: CGFloat; let height: CGFloat }
        struct Blend: Decodable { let source: String; let tint: String; let opacity: Double; let expected: String }
        struct Sample: Decodable { let x: CGFloat; let y: CGFloat; let dimmed: Bool }
        struct Case: Decodable {
            let name: String
            let canvas: Size
            let image: FixtureRect
            let opening: FixtureRect
            let openingPixels: FixtureRect
            let shape: String
            let includeBackground: Bool
            let samples: [Sample]
        }
        struct Fixture: Decodable { let blend: [Blend]; let cases: [Case] }
        let fixture = try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: fixtureURL("spotlight", "spotlight.json")))
        XCTAssertFalse(fixture.blend.isEmpty)
        for item in fixture.blend {
            XCTAssertEqual(SpotlightGeometry.blend(source: item.source, tint: item.tint, opacity: item.opacity), item.expected,
                           "\(item.source) under \(item.tint) at \(item.opacity)")
        }
        XCTAssertFalse(fixture.cases.isEmpty)
        for item in fixture.cases {
            let shape = try XCTUnwrap(SpotlightShape(rawValue: item.shape))
            let canvas = CGSize(width: item.canvas.width, height: item.canvas.height)
            let image = CGRect(x: item.image.x, y: item.image.y, width: item.image.width, height: item.image.height)
            let opening = CGRect(x: image.minX + item.opening.x * image.width, y: image.minY + item.opening.y * image.height,
                                 width: item.opening.width * image.width, height: item.opening.height * image.height)
            assertRect(opening, item.openingPixels, "\(item.name) opening")
            let area = item.includeBackground ? CGRect(origin: .zero, size: canvas) : image
            let path = SpotlightGeometry.dimmedPath(area: CGPath(rect: area, transform: nil), opening: opening, shape: shape)
            for sample in item.samples {
                let point = CGPoint(x: sample.x, y: sample.y)
                XCTAssertEqual(SpotlightGeometry.isDimmed(point, canvas: canvas, imageRect: image, opening: opening,
                                                          shape: shape, includesBackground: item.includeBackground),
                               sample.dimmed, "\(item.name) at \(point)")
                XCTAssertEqual(area.contains(point) && path.contains(point, using: .evenOdd), sample.dimmed,
                               "\(item.name) path at \(point)")
            }
        }
    }

    func testSharedPointerFixtures() throws {
        let file = fixtureURL("pointer", "pointer.json")
        let fixture = try JSONDecoder().decode(PointerFixture.self, from: Data(contentsOf: file))
        XCTAssertEqual(fixture.cases.count, PointerAnnotationStyle.allCases.count)
        for item in fixture.cases {
            let style = try XCTUnwrap(PointerAnnotationStyle(rawValue: item.style))
            assertPoint(PointerGeometry.hotspot(for: style), item.hotspot, "\(item.style) hotspot")
            let actual = PointerGeometry.outline(for: style)
            XCTAssertEqual(actual.count, item.outline.count)
            for (index, pair) in zip(actual, item.outline).enumerated() {
                assertPoint(pair.0, pair.1, "\(item.style) point \(index)")
            }
            let position = CGPoint(x: 0, y: 0)
            let placed = PointerGeometry.rect(placing: position, style: style, side: 40)
            let hotspot = PointerGeometry.hotspot(for: style)
            XCTAssertEqual(placed.minX + hotspot.x * placed.width, position.x, accuracy: tolerance)
            XCTAssertEqual(placed.minY + hotspot.y * placed.height, position.y, accuracy: tolerance)
        }
        XCTAssertEqual(PointerGeometry.fittedRect(in: CGRect(x: 10, y: 20, width: 80, height: 40)),
                       CGRect(x: 30, y: 20, width: 40, height: 40))
    }

    func testSharedArrowFixtures() throws {
        let files = try fixtureFiles(in: "arrow").filter { $0.lastPathComponent != "handle.json" }
        XCTAssertFalse(files.isEmpty, "Expected shared screenshot arrow fixtures")

        for file in files {
            let fixture = try JSONDecoder().decode(ArrowFixture.self, from: Data(contentsOf: file))
            for (index, testCase) in fixture.cases.enumerated() {
                let label = "\(file.lastPathComponent) case \(index)"
                let actual = ArrowGeometry.build(
                    start: testCase.start.point,
                    end: testCase.end.point,
                    width: testCase.width,
                    options: ArrowShapeOptions(
                        bend: testCase.bend,
                        startWidthScale: testCase.startWidthScale,
                        endWidthScale: testCase.endWidthScale,
                        headScale: testCase.headScale
                    ),
                    startCap: try XCTUnwrap(StrokeCap(rawValue: testCase.startCap), label),
                    join: try XCTUnwrap(StrokeJoin(rawValue: testCase.join), label),
                    scale: testCase.scale
                )
                assertPoint(actual.control, testCase.expected.control, "\(label) control")
                assertPoint(actual.handle, testCase.expected.handle, "\(label) handle")
                XCTAssertEqual(actual.points.count, testCase.expected.points.count, "\(label) point count")
                for (pointIndex, pair) in zip(actual.points, testCase.expected.points).enumerated() {
                    assertPoint(pair.0, pair.1, "\(label) point \(pointIndex)")
                }
            }
            if let preset = fixture.preset {
                let name = file.deletingPathExtension().lastPathComponent
                let options = ArrowShapeOptions(
                    bend: preset.bend,
                    startWidthScale: preset.startWidthScale,
                    endWidthScale: preset.endWidthScale,
                    headScale: preset.headScale
                )
                XCTAssertEqual(options.preset.rawValue, name)
            }
        }
    }

    func testSharedArrowHandleFixtures() throws {
        let file = fixtureURL("arrow", "handle.json")
        let fixture = try JSONDecoder().decode(HandleFixture.self, from: Data(contentsOf: file))
        for (index, testCase) in fixture.cases.enumerated() {
            let actual = ArrowGeometry.bend(start: testCase.start.point, end: testCase.end.point, handle: testCase.handle.point)
            XCTAssertEqual(actual, testCase.expected, accuracy: tolerance, "handle.json case \(index)")
        }
    }

    func testSharedRectangleAlignmentFixtures() throws {
        let file = fixtureURL("alignment", "rectangle.json")
        let fixture = try JSONDecoder().decode(RectangleAlignmentFixture.self, from: Data(contentsOf: file))
        XCTAssertFalse(fixture.cases.isEmpty)
        for (index, testCase) in fixture.cases.enumerated() {
            let label = "rectangle.json case \(index)"
            let actual = RectStrokeRing(
                bounds: testCase.bounds.rect,
                width: testCase.width,
                alignment: try XCTUnwrap(StrokeAlignment(rawValue: testCase.alignment), label),
                join: try XCTUnwrap(StrokeJoin(rawValue: testCase.join), label)
            )
            assertRect(actual.outer, testCase.expected.outer, "\(label) outer")
            XCTAssertEqual(actual.outerJoin.rawValue, testCase.expected.outerJoin, "\(label) outerJoin")
            XCTAssertEqual(actual.cornerSize, testCase.expected.cornerSize, accuracy: tolerance, "\(label) cornerSize")
            assertRect(actual.inner, testCase.expected.inner, "\(label) inner")
        }
    }

    func testCurvedArrowsAreHitAlongTheCurveNotInsideTheArc() {
        let start = CGPoint(x: 100, y: 100)
        let end = CGPoint(x: 400, y: 100)
        let handle = ArrowGeometry.handle(start: start, end: end, bend: 0.2)

        XCTAssertLessThan(ArrowGeometry.distance(from: handle, start: start, end: end, bend: 0.2), 0.5)
        // The chord's midpoint is inside the arc, 60 px from the curve.
        XCTAssertGreaterThan(ArrowGeometry.distance(from: CGPoint(x: 250, y: 100), start: start, end: end, bend: 0.2), 55)
    }

    func testDefaultStrokeWidthKeepsTheOldLookOnLargeCaptures() {
        XCTAssertEqual(AnnotationStrokeMath.defaultWidth(forImagePixelWidth: 640), 4)
        XCTAssertEqual(AnnotationStrokeMath.defaultWidth(forImagePixelWidth: 1800), 8)
        XCTAssertEqual(AnnotationStrokeMath.defaultWidth(forImagePixelWidth: 2880), 13)
        XCTAssertEqual(AnnotationStrokeMath.defaultWidth(forImagePixelWidth: 20_000), 40)
    }

    func testSharedLineFixtures() throws {
        let file = fixtureURL("line", "line.json")
        let fixture = try JSONDecoder().decode(LineFixture.self, from: Data(contentsOf: file))
        XCTAssertFalse(fixture.cases.isEmpty)
        for (index, testCase) in fixture.cases.enumerated() {
            let label = "line.json case \(index)"
            let actual = LineGeometry.outline(
                start: testCase.start.point,
                end: testCase.end.point,
                width: testCase.width,
                startCap: try XCTUnwrap(StrokeCap(rawValue: testCase.startCap), label),
                endCap: try XCTUnwrap(StrokeCap(rawValue: testCase.endCap), label),
                scale: testCase.scale
            )
            XCTAssertEqual(actual.count, testCase.expected.count, "\(label) point count")
            for (pointIndex, pair) in zip(actual, testCase.expected).enumerated() {
                assertPoint(pair.0, pair.1, "\(label) point \(pointIndex)")
            }
        }
    }

    func testSharedPenFixtures() throws {
        let file = fixtureURL("pen", "pen.json")
        let fixture = try JSONDecoder().decode(PenFixture.self, from: Data(contentsOf: file))
        XCTAssertFalse(fixture.cases.isEmpty)
        for testCase in fixture.cases {
            let label = "pen.json \(testCase.description)"
            let actual = PenGeometry.outline(testCase.points.map(\.point), width: testCase.width)
            XCTAssertEqual(actual.count, testCase.expected.count, "\(label) point count")
            for (pointIndex, pair) in zip(actual, testCase.expected).enumerated() {
                assertPoint(pair.0, pair.1, "\(label) point \(pointIndex)")
            }
        }
    }

    func testOnlyArrowsAndLinesTakeAnOutline() {
        XCTAssertTrue(EditTool.arrow.usesOutline)
        XCTAssertTrue(EditTool.line.usesOutline)
        XCTAssertFalse(EditTool.rectangle.usesOutline)
        XCTAssertTrue(EditTool.line.usesAlignment)
    }

    func testOnlyOpenStrokesTakeCapsAndOnlyRectanglesTakeCorners() {
        XCTAssertTrue(EditTool.line.usesStartCap && EditTool.line.usesEndCap)
        XCTAssertTrue(EditTool.arrow.usesStartCap)
        XCTAssertFalse(EditTool.arrow.usesEndCap)
        XCTAssertFalse(EditTool.pencil.usesStartCap)
        XCTAssertTrue(EditTool.rectangle.usesJoin)
        XCTAssertTrue(EditTool.arrow.usesJoin)
        XCTAssertFalse(EditTool.circle.usesJoin)
    }

    func testSharedShapeFixtures() throws {
        let file = fixtureURL("shapes", "shapes.json")
        let fixture = try JSONDecoder().decode(ShapeFixture.self, from: Data(contentsOf: file))
        XCTAssertFalse(fixture.cases.isEmpty)
        for (index, testCase) in fixture.cases.enumerated() {
            let label = "shapes.json case \(index) (\(testCase.kind))"
            let kind = try XCTUnwrap(ShapeKind(rawValue: testCase.kind), label)
            let bounds = testCase.bounds.rect
            let parameters = ShapeParameters(
                starPoints: ShapeGeometry.clampedStarPoints(testCase.starPoints),
                starInnerRatio: ShapeGeometry.clampedStarInnerRatio(testCase.starInnerRatio),
                polygonSides: ShapeGeometry.clampedPolygonSides(testCase.polygonSides),
                cornerRadius: CGFloat(testCase.cornerRadius ?? 0)
            )
            let expected = testCase.expected
            XCTAssertEqual(kind.isClosed, expected.closed, "\(label) closed")
            XCTAssertEqual(kind.isClosed, expected.fillable, "\(label) fillable")
            if let points = expected.starPoints { XCTAssertEqual(parameters.starPoints, points, "\(label) starPoints") }
            if let ratio = expected.starInnerRatio {
                XCTAssertEqual(parameters.starInnerRatio, ratio, accuracy: tolerance, "\(label) starInnerRatio")
            }
            if let sides = expected.polygonSides { XCTAssertEqual(parameters.polygonSides, sides, "\(label) polygonSides") }
            if let rect = expected.rect {
                assertRect(ShapeGeometry.path(for: kind, in: bounds, parameters: parameters).boundingBoxOfPath, rect, "\(label) rect")
            }
            if let radius = expected.cornerRadius {
                XCTAssertEqual(ShapeGeometry.clampedCornerRadius(parameters.cornerRadius, in: bounds), radius,
                               accuracy: tolerance, "\(label) cornerRadius")
            }
            if let subpaths = expected.subpaths {
                let actual = try XCTUnwrap(ShapeGeometry.subpaths(for: kind, in: bounds, parameters: parameters), label)
                XCTAssertEqual(actual.count, subpaths.count, "\(label) subpath count")
                for (subpathIndex, pair) in zip(actual, subpaths).enumerated() {
                    XCTAssertEqual(pair.0.count, pair.1.count, "\(label) subpath \(subpathIndex) point count")
                    for (pointIndex, point) in zip(pair.0, pair.1).enumerated() {
                        assertPoint(point.0, point.1, "\(label) subpath \(subpathIndex) point \(pointIndex)")
                    }
                }
            }
            if let start = expected.start, let curves = expected.curves {
                var moves: [CGPoint] = []
                var actualCurves: [[CGPoint]] = []
                ShapeGeometry.path(for: kind, in: bounds, parameters: parameters).applyWithBlock { element in
                    switch element.pointee.type {
                    case .moveToPoint:
                        moves.append(element.pointee.points[0])
                    case .addCurveToPoint:
                        actualCurves.append((0..<3).map { element.pointee.points[$0] })
                    default:
                        break
                    }
                }
                XCTAssertEqual(moves.count, 1, "\(label) move count")
                if let move = moves.first { assertPoint(move, start, "\(label) start") }
                XCTAssertEqual(actualCurves.count, curves.count, "\(label) curve count")
                for (curveIndex, pair) in zip(actualCurves, curves).enumerated() {
                    assertPoint(pair.0[0], pair.1.control1, "\(label) curve \(curveIndex) control1")
                    assertPoint(pair.0[1], pair.1.control2, "\(label) curve \(curveIndex) control2")
                    assertPoint(pair.0[2], pair.1.end, "\(label) curve \(curveIndex) end")
                }
            }
        }
    }

    func testMiterJoinsGrowSharpShapeBoundsToTheirTips() {
        let rect = CGRect(x: 0, y: 0, width: 200, height: 200)
        var parameters = ShapeParameters()
        parameters.starPoints = 4
        parameters.starInnerRatio = 0.2
        // Each tip's neighbors sit 20 px from the center, 45° off its axis.
        let dx = 20 * cos(CGFloat.pi / 4)
        let dy = 100 - dx
        let tipFactor = hypot(dx, dy) / dx

        let center = ShapeGeometry.strokeBounds(for: .star, in: rect, parameters: parameters, width: 20,
                                                join: .miter, alignment: .center)
        XCTAssertEqual(center.minY, -10 * tipFactor, accuracy: 0.01)
        XCTAssertEqual(center.maxX, 200 + 10 * tipFactor, accuracy: 0.01)

        let outside = ShapeGeometry.strokeBounds(for: .star, in: rect, parameters: parameters, width: 20,
                                                 join: .miter, alignment: .outside)
        XCTAssertEqual(outside.minY, -20 * tipFactor, accuracy: 0.01)
        XCTAssertEqual(outside.minX, -20 * tipFactor, accuracy: 0.01)

        let inside = ShapeGeometry.strokeBounds(for: .star, in: rect, parameters: parameters, width: 20,
                                                join: .miter, alignment: .inside)
        XCTAssertEqual(inside.minY, 0, accuracy: 0.01)

        let round = ShapeGeometry.strokeBounds(for: .star, in: rect, parameters: parameters, width: 20,
                                               join: .round, alignment: .center)
        XCTAssertEqual(round.minX, -10, accuracy: 0.01)
        XCTAssertEqual(round.minY, -10, accuracy: 0.01)
        XCTAssertEqual(round.maxX, 210, accuracy: 0.01)
        XCTAssertEqual(round.maxY, 210, accuracy: 0.01)
    }

    func testShapeKindsMapToTheirTools() {
        XCTAssertEqual(ShapeKind.rectangle.editTool, .rectangle)
        XCTAssertEqual(ShapeKind.ellipse.editTool, .circle)
        XCTAssertEqual(ShapeKind.heart.editTool, .shape)
        XCTAssertEqual(EditTool.rectangle.toolbarTool, .shape)
        XCTAssertEqual(EditTool.circle.toolbarTool, .shape)
        XCTAssertFalse(EditTool.toolbarTools.contains(.rectangle))
        XCTAssertTrue(EditTool.toolbarTools.contains(.shape))
        // Settings keeps Rectangle and Circle as defaults of their own beside the last shape used.
        XCTAssertEqual(EditTool.defaultToolChoices.filter { $0.toolbarTool == .shape }, [.rectangle, .circle, .shape])
        XCTAssertEqual(EditTool.rectangle.defaultToolChoice, .rectangle)
        XCTAssertEqual(EditTool.callout.defaultToolChoice, .text)
        XCTAssertFalse(EditTool.defaultToolChoices.contains(.callout))
        var check = ScreenshotAnnotation(tool: .shape, rect: .zero, color: .red, textColor: .white, fillColor: .clear,
                                         lineWidth: 4, text: "", points: [])
        check.shapeKind = .checkmark
        XCTAssertTrue(check.usesStartCap)
        XCTAssertFalse(check.usesAlignment)
        XCTAssertFalse(check.isFillableShape)
        check.shapeKind = .star
        XCTAssertFalse(check.usesStartCap)
        XCTAssertTrue(check.usesAlignment && check.usesJoin && check.isFillableShape)
    }

    private func assertRect(_ actual: CGRect, _ expected: FixtureRect, _ label: String) {
        XCTAssertEqual(actual.minX, expected.x, accuracy: tolerance, "\(label).x")
        XCTAssertEqual(actual.minY, expected.y, accuracy: tolerance, "\(label).y")
        XCTAssertEqual(actual.width, expected.width, accuracy: tolerance, "\(label).width")
        XCTAssertEqual(actual.height, expected.height, accuracy: tolerance, "\(label).height")
    }

    private func fixtureURL(_ folder: String, _ name: String) -> URL {
        repoRoot()
            .appendingPathComponent("shared/screenshot/fixtures", isDirectory: true)
            .appendingPathComponent(folder, isDirectory: true)
            .appendingPathComponent(name)
    }

    private func assertPoint(_ actual: CGPoint, _ expected: FixturePoint, _ label: String) {
        XCTAssertEqual(actual.x, expected.x, accuracy: tolerance, "\(label).x")
        XCTAssertEqual(actual.y, expected.y, accuracy: tolerance, "\(label).y")
    }

    private func fixtureFiles(in folder: String) throws -> [URL] {
        let url = repoRoot()
            .appendingPathComponent("shared", isDirectory: true)
            .appendingPathComponent("screenshot", isDirectory: true)
            .appendingPathComponent("fixtures", isDirectory: true)
            .appendingPathComponent(folder, isDirectory: true)
        guard FileManager.default.fileExists(atPath: url.path) else { return [] }
        return try FileManager.default.contentsOfDirectory(at: url, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension.lowercased() == "json" }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
    }

    // This file lives at <repo>/mac/TinyClipsTests/, so the repository root is three levels up.
    private func repoRoot() -> URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private struct PointerFixture: Decodable {
        struct Case: Decodable {
            let style: String
            let hotspot: FixturePoint
            let outline: [FixturePoint]
        }
        let cases: [Case]
    }

    private struct FixturePoint: Decodable {
        var x: CGFloat
        var y: CGFloat
        var point: CGPoint { CGPoint(x: x, y: y) }
    }

    private struct ExpectedArrow: Decodable {
        var control: FixturePoint
        var handle: FixturePoint
        var points: [FixturePoint]
    }

    private struct ArrowCase: Decodable {
        var start: FixturePoint
        var end: FixturePoint
        var width: CGFloat
        var bend: CGFloat
        var startWidthScale: CGFloat
        var endWidthScale: CGFloat
        var headScale: CGFloat
        var startCap: String
        var join: String
        var scale: CGFloat
        var expected: ExpectedArrow
    }

    private struct ArrowPresetValues: Decodable {
        var bend: CGFloat
        var startWidthScale: CGFloat
        var endWidthScale: CGFloat
        var headScale: CGFloat
    }

    private struct HandleCase: Decodable {
        var start: FixturePoint
        var end: FixturePoint
        var handle: FixturePoint
        var expected: CGFloat
    }

    private struct LineCase: Decodable {
        var start: FixturePoint
        var end: FixturePoint
        var width: CGFloat
        var startCap: String
        var endCap: String
        var scale: CGFloat
        var expected: [FixturePoint]
    }

    private struct PenCase: Decodable {
        var description: String
        var points: [FixturePoint]
        var width: CGFloat
        var expected: [FixturePoint]
    }

    private struct PenFixture: Decodable {
        var cases: [PenCase]
    }

    private struct LineFixture: Decodable {
        var cases: [LineCase]
    }

    private struct HandleFixture: Decodable {
        var cases: [HandleCase]
    }

    private struct FixtureRect: Decodable {
        var x: CGFloat
        var y: CGFloat
        var width: CGFloat
        var height: CGFloat
        var rect: CGRect { CGRect(x: x, y: y, width: width, height: height) }
    }

    private struct CloudFixture: Decodable {
        struct Arc: Decodable {
            var center: FixturePoint
            var radius: CGFloat
            var start: CGFloat
            var sweep: CGFloat
            var end: FixturePoint
        }
        struct Case: Decodable {
            var description: String
            var body: FixtureRect
            var arcs: [Arc]
        }
        var textFactor: CGFloat
        var cases: [Case]
    }

    private struct CalloutFixture: Decodable {
        struct Attachment: Decodable {
            var edge: String
            var first: FixturePoint
            var second: FixturePoint
        }
        struct Case: Decodable {
            var description: String
            var body: FixtureRect
            var tip: FixturePoint
            var cornerRadius: CGFloat
            var pointerWidth: CGFloat
            var expected: Attachment?
        }
        var cases: [Case]
    }

    private struct ExpectedRing: Decodable {
        var outer: FixtureRect
        var outerJoin: String
        var cornerSize: CGFloat
        var inner: FixtureRect
    }

    private struct RectangleAlignmentCase: Decodable {
        var bounds: FixtureRect
        var width: CGFloat
        var alignment: String
        var join: String
        var expected: ExpectedRing
    }

    private struct RectangleAlignmentFixture: Decodable {
        var cases: [RectangleAlignmentCase]
    }

    private struct ArrowFixture: Decodable {
        var preset: ArrowPresetValues?
        var cases: [ArrowCase]
    }

    private struct ShapeFixture: Decodable {
        struct Curve: Decodable {
            var control1: FixturePoint
            var control2: FixturePoint
            var end: FixturePoint
        }
        struct Expected: Decodable {
            var closed: Bool
            var fillable: Bool
            var starPoints: Int?
            var starInnerRatio: CGFloat?
            var polygonSides: Int?
            var rect: FixtureRect?
            var cornerRadius: CGFloat?
            var subpaths: [[FixturePoint]]?
            var start: FixturePoint?
            var curves: [Curve]?
        }
        struct Case: Decodable {
            var kind: String
            var bounds: FixtureRect
            var cornerRadius: Double?
            var starPoints: Double?
            var starInnerRatio: Double?
            var polygonSides: Double?
            var expected: Expected
        }
        var cases: [Case]
    }

    func testThickArrowsAreHitAcrossTheirHeadAndShaft() {
        let outline = ArrowGeometry.build(
            start: CGPoint(x: 100, y: 100), end: CGPoint(x: 400, y: 100), width: 20,
            options: .classic, startCap: .round, join: .miter
        ).points
        // In the head's wing, 24 px from the centerline: farther than half the shaft's width.
        XCTAssertTrue(ArrowGeometry.outlineContains(outline, point: CGPoint(x: 345, y: 124), tolerance: 0))
        // Beside the 20 px shaft.
        XCTAssertFalse(ArrowGeometry.outlineContains(outline, point: CGPoint(x: 250, y: 130), tolerance: 0))
        XCTAssertTrue(ArrowGeometry.outlineContains(outline, point: CGPoint(x: 250, y: 113), tolerance: 4))
    }
}
