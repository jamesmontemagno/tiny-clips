import AppKit
import SwiftUI

let textSystemFontFamily = "System"

extension MarkGradient {
    func colors(opacity: Double = 1) -> [Color] {
        [Color(studioHex: start).opacity(opacity), Color(studioHex: end).opacity(opacity)]
    }

    func endpoints(from first: CGPoint, to last: CGPoint, thickness: CGFloat = 0, flipped: Bool = false) -> (CGPoint, CGPoint) {
        guard let angle else { return (first, last) }
        let width = max(thickness, abs(last.x - first.x))
        let height = max(thickness, abs(last.y - first.y))
        let axis = ScreenshotGradientMath.endpoints(degrees: angle, width: width, height: height)
        func point(_ p: UnitPoint) -> CGPoint {
            CGPoint(x: (first.x + last.x) / 2 + (p.x - 0.5) * width,
                    y: (first.y + last.y) / 2 + (flipped ? 0.5 - p.y : p.y - 0.5) * height)
        }
        return (point(axis.start), point(axis.end))
    }

    func shading(from first: CGPoint, to last: CGPoint, opacity: Double, thickness: CGFloat = 0) -> GraphicsContext.Shading {
        let (a, b) = endpoints(from: first, to: last, thickness: thickness)
        return .linearGradient(Gradient(colors: colors(opacity: opacity)), startPoint: a, endPoint: b)
    }

    func preview(size: CGSize, opacity: Double = 1, from first: UnitPoint = .topLeading, to last: UnitPoint = .bottomTrailing) -> LinearGradient {
        let (a, b) = angle.map { ScreenshotGradientMath.endpoints(degrees: $0, width: size.width, height: size.height) } ?? (first, last)
        return LinearGradient(colors: colors(opacity: opacity), startPoint: a, endPoint: b)
    }
}

struct ScreenshotGradientPaint {
    let colors: CGGradient
    let start: CGPoint
    let end: CGPoint
}

extension ScreenshotAnnotation {
    func shading(start: CGPoint, end: CGPoint, thickness: CGFloat) -> GraphicsContext.Shading {
        gradient?.shading(from: start, to: end, opacity: NSColor(color).alphaComponent, thickness: thickness) ?? .color(color)
    }

    func shading(in rect: CGRect, inside: Bool = false) -> GraphicsContext.Shading {
        let paint = inside ? fillGradient : gradient
        let ink = inside ? fillColor : color
        return paint?.shading(from: CGPoint(x: rect.minX, y: rect.minY), to: CGPoint(x: rect.maxX, y: rect.maxY),
                              opacity: NSColor(ink).alphaComponent) ?? .color(ink)
    }

    func gradientPaint(start: CGPoint, end: CGPoint, inside: Bool = false) -> ScreenshotGradientPaint? {
        guard let paint = inside ? fillGradient : gradient else { return nil }
        let opacity = NSColor(inside ? fillColor : color).alphaComponent
        let colors = paint.colors(opacity: opacity).map { NSColor($0).cgColor }
        let ramp = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB), colors: colors as CFArray, locations: nil)!
        let (a, b) = paint.endpoints(from: start, to: end, thickness: tool.usesOutline ? lineWidth : 0, flipped: true)
        return ScreenshotGradientPaint(colors: ramp, start: a, end: b)
    }

    // The export context is y-up, unlike the preview.
    func gradientPaint(in rect: CGRect, inside: Bool = false) -> ScreenshotGradientPaint? {
        gradientPaint(start: CGPoint(x: rect.minX, y: rect.maxY), end: CGPoint(x: rect.maxX, y: rect.minY), inside: inside)
    }
}

enum ScreenshotGradientMath {
    /// Returns frame-relative endpoints whose axis matches the requested angle in the frame's
    /// pixel space and whose projection spans every frame corner.
    static func endpoints(degrees: Double, width: Double, height: Double) -> (start: UnitPoint, end: UnitPoint) {
        let safeWidth = width.isFinite && width > 0 ? width : 1
        let safeHeight = height.isFinite && height > 0 ? height : 1
        let normalizedDegrees = degrees.truncatingRemainder(dividingBy: 360)
        let radians = normalizedDegrees * .pi / 180
        let directionX = cos(radians)
        let directionY = sin(radians)
        let halfLength = (abs(directionX) * safeWidth + abs(directionY) * safeHeight) / 2
        let offsetX = directionX * halfLength / safeWidth
        let offsetY = directionY * halfLength / safeHeight

        return (
            UnitPoint(x: CGFloat(0.5 - offsetX), y: CGFloat(0.5 - offsetY)),
            UnitPoint(x: CGFloat(0.5 + offsetX), y: CGFloat(0.5 + offsetY))
        )
    }
}

enum TextBoxPreset: String, Codable, CaseIterable, Identifiable {
    case plain
    case solid
    case outline
    case dark
    case light
    case custom

    var id: String { rawValue }

    var label: String {
        rawValue.capitalized
    }
}

struct TextBoxStyle {
    static let borderWidthRange: ClosedRange<CGFloat> = 0...12
    static let paddingRange: ClosedRange<CGFloat> = 0...48
    /// The geometry stops at half the shorter side, so the top of the range is a full pill.
    static let cornerRadiusRange: ClosedRange<CGFloat> = 0...100
    static let ink = Color(nsColor: NSColor(srgbRed: 32 / 255, green: 33 / 255, blue: 36 / 255, alpha: 1))

    var preset: TextBoxPreset = .plain
    var backgroundColor: Color = .clear
    var borderColor: Color = .clear
    var borderWidth: CGFloat = 0
    var padding: CGFloat = 0
    var cornerRadius: CGFloat = 0

    static var plain: TextBoxStyle {
        TextBoxStyle()
    }

    /// Room and rounding that suit the text size, for a look that has not been adjusted by hand.
    static func fittedPadding(fontSize: CGFloat) -> CGFloat {
        min(paddingRange.upperBound, max(8, (0.4 * fontSize).rounded()))
    }

    static func fittedCornerRadius(fontSize: CGFloat) -> CGFloat {
        min(cornerRadiusRange.upperBound, max(6, (0.3 * fontSize).rounded()))
    }

    /// `key` is the annotation color that arrows and shapes use; Solid and Outline follow it.
    /// `fontSize` is in editor reference units for an image `imageWidth` pixels wide.
    static func resolved(_ preset: TextBoxPreset, currentTextColor: Color, key: Color,
                         fontSize: CGFloat, imageWidth: CGFloat = 800) -> (style: TextBoxStyle, textColor: Color) {
        func box(_ fill: Color, _ border: Color, _ width: CGFloat) -> TextBoxStyle {
            TextBoxStyle(preset: preset, backgroundColor: fill, borderColor: border, borderWidth: width,
                         padding: fittedPadding(fontSize: fontSize), cornerRadius: fittedCornerRadius(fontSize: fontSize))
        }
        switch preset {
        case .plain:
            return (.plain, currentTextColor)
        case .solid:
            let fill = opaque(key)
            return (box(fill, .white, 0), contrastText(on: fill, fontPixels: fontSize * imageWidth / 800))
        case .outline:
            return (box(.white, opaque(key), 3), ink)
        case .dark:
            return (box(ink, .white, 0), .white)
        case .light:
            return (box(.white, Color(nsColor: NSColor(srgbRed: 138 / 255, green: 143 / 255, blue: 152 / 255, alpha: 1)), 1), ink)
        case .custom:
            return (TextBoxStyle(preset: .custom), currentTextColor)
        }
    }

    static func decoratedRect(for contentRect: CGRect, scale: CGFloat, style: TextBoxStyle) -> CGRect {
        let inset = (style.padding + style.borderWidth / 2) * scale
        return contentRect.insetBy(dx: -inset, dy: -inset)
    }

    static func normalizedDecoratedRect(
        for contentRect: CGRect,
        imageSize: CGSize,
        style: TextBoxStyle
    ) -> CGRect {
        guard imageSize.width > 0, imageSize.height > 0 else { return contentRect }
        let pixelInset = (style.padding + style.borderWidth / 2) * (imageSize.width / 800)
        return contentRect.insetBy(
            dx: -(pixelInset / imageSize.width),
            dy: -(pixelInset / imageSize.height)
        )
    }

    static func normalizedContentRect(
        for decoratedRect: CGRect,
        imageSize: CGSize,
        style: TextBoxStyle
    ) -> CGRect {
        guard imageSize.width > 0, imageSize.height > 0 else { return decoratedRect }
        let pixelInset = (style.padding + style.borderWidth / 2) * (imageSize.width / 800)
        return decoratedRect.insetBy(
            dx: pixelInset / imageSize.width,
            dy: pixelInset / imageSize.height
        )
    }

    mutating func markCustom() {
        preset = .custom
        borderWidth = borderWidth.clamped(to: Self.borderWidthRange)
        padding = padding.clamped(to: Self.paddingRange)
        cornerRadius = cornerRadius.clamped(to: Self.cornerRadiusRange)
    }

    func scaled(by factor: CGFloat) -> TextBoxStyle {
        var result = self
        result.borderWidth = (borderWidth * factor).clamped(to: Self.borderWidthRange)
        result.padding = (padding * factor).clamped(to: Self.paddingRange)
        result.cornerRadius = (cornerRadius * factor).clamped(to: Self.cornerRadiusRange)
        if result.preset != .plain {
            result.preset = .custom
        }
        return result
    }

    private static func opaque(_ color: Color) -> Color {
        guard let converted = NSColor(color).usingColorSpace(.sRGB), converted.alphaComponent < 1 else { return color }
        return Color(nsColor: converted.withAlphaComponent(1))
    }

    /// WCAG counts text from 24 px as large: it needs 3:1 against its fill, smaller text 4.5:1.
    static let largeTextPixels: CGFloat = 24

    /// White or ink for text of this size, in source-image pixels, on a Solid fill.
    static func contrastText(on fill: Color, fontPixels: CGFloat) -> Color {
        func luminance(_ color: Color) -> CGFloat? {
            guard let converted = NSColor(color).usingColorSpace(.sRGB) else { return nil }
            return 0.2126 * linearized(converted.redComponent)
                + 0.7152 * linearized(converted.greenComponent)
                + 0.0722 * linearized(converted.blueComponent)
        }
        guard let fillLuminance = luminance(fill), let inkLuminance = luminance(ink) else { return .white }
        let whiteContrast = 1.05 / (fillLuminance + 0.05)
        let inkContrast = (fillLuminance + 0.05) / (inkLuminance + 0.05)
        // Large text keeps white while white holds 3:1. Smaller text takes ink as soon as ink
        // reaches 4.5:1. On the fills just below that neither color can reach 4.5:1, and white
        // stays: it is still above 3.5:1.
        return (fontPixels >= largeTextPixels ? whiteContrast < 3 : inkContrast >= 4.5) ? ink : .white
    }

    private static func linearized(_ value: CGFloat) -> CGFloat {
        value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
    }
}

// Number tool rendering constants
let numberCircleMinPixels: CGFloat = 20
let numberCircleMaxPixels: CGFloat = 80
let numberCircleSizeRatio: CGFloat = 0.05
let numberCircleFontRatio: CGFloat = 0.55
let numberCircleMinimumDisplayPixels: CGFloat = 16

enum EditTool: String, CaseIterable {
    case move = "arrow.up.and.down.and.arrow.left.and.right"
    case background = "photo.on.rectangle"
    case crop = "crop"
    case rectangle = "rectangle"
    case circle = "circle"
    case shape = "star"
    case arrow = "arrowshape.right"
    case line = "line.diagonal"
    case pencil = "pencil.tip"
    case text = "textformat"
    case callout = "text.bubble"
    case number = "number.circle.fill"
    case emoji = "face.smiling"
    case image = "photo.badge.plus"
    case blur = "eye.slash"
    case pointer = "cursorarrow"
    case magnify = "magnifyingglass"
    case spotlight = "flashlight.on.fill"

    // Callout remains an annotation and a persisted setting, but is a choice inside Text. Rectangle
    // and circle stay their own tools and settings, but are kinds chosen inside Shape.
    static let toolbarTools = allCases.filter { $0 != .callout && $0 != .rectangle && $0 != .circle }
    var toolbarTool: EditTool {
        switch self {
        case .callout: return .text
        case .rectangle, .circle: return .shape
        default: return self
        }
    }

    /// The tools Settings can open the editor with. As on Windows, Rectangle and Circle stay fixed
    /// choices and Shape opens with the last kind used; Callout opens inside Text.
    // Image opens an insertion menu, not a drawing mode to activate at startup.
    static let persistedTools = allCases.filter { $0 != .image }
    static let defaultToolChoices = persistedTools.filter { $0 != .callout }
    var defaultToolChoice: EditTool { self == .callout ? .text : self }
    var defaultToolLabel: String { self == .shape ? L10n.text("EditorLastShape") : label }

    var label: String {
        switch self {
        case .move: return L10n.text("EditorMove")
        case .background: return L10n.text("EditorBackground")
        case .crop: return L10n.text("EditorCrop")
        case .rectangle: return L10n.text("EditorRectangle")
        case .circle: return L10n.text("EditorCircle")
        case .shape: return L10n.text("EditorShape")
        case .arrow: return L10n.text("EditorArrow")
        case .line: return L10n.text("EditorLine")
        case .pencil: return L10n.text("EditorDraw")
        case .text: return L10n.text("EditorText")
        case .callout: return L10n.text("EditorCallout")
        case .number: return L10n.text("EditorNumber")
        case .emoji: return L10n.text("EditorEmoji")
        case .image: return L10n.text("ShotImageTool")
        case .blur: return L10n.text("EditorRedact")
        case .pointer: return L10n.text("EditorPointer")
        case .magnify: return L10n.text("EditorMagnify")
        case .spotlight: return L10n.text("EditorSpotlight")
        }
    }

    /// Annotations that may be drawn past the image edges, growing the canvas when enabled.
    /// Redactions only cover image pixels, and crop selects part of the image.
    var canOverflowImage: Bool {
        switch self {
        case .rectangle, .circle, .shape, .arrow, .line, .pencil, .text, .callout, .number, .emoji, .image, .pointer, .magnify: return true
        case .move, .background, .crop, .blur, .spotlight: return false
        }
    }

    /// Tools whose annotations can be turned with the rotation grip. Pencil strokes rotate their
    /// points in place, so they don't store an angle; see `storesRotation`.
    var supportsRotation: Bool {
        switch self {
        case .emoji, .image, .text, .callout, .rectangle, .circle, .shape, .pencil, .pointer: return true
        case .move, .background, .crop, .arrow, .line, .number, .blur, .magnify, .spotlight: return false
        }
    }

    /// The stable name saved for the default editor tool and used by Agent Control. Windows uses
    /// the same names, so they must not change.
    var settingID: String {
        switch self {
        case .move: return "move"
        case .background: return "background"
        case .crop: return "crop"
        case .rectangle: return "rectangle"
        case .circle: return "ellipse"
        case .shape: return "shape"
        case .arrow: return "arrow"
        case .line: return "line"
        case .pencil: return "pen"
        case .text: return "text"
        case .callout: return "callout"
        case .number: return "number"
        case .emoji: return "emoji"
        case .image: return "image"
        case .blur: return "redact"
        case .pointer: return "pointer"
        case .magnify: return "magnify"
        case .spotlight: return "spotlight"
        }
    }

    init?(settingID: String) {
        guard let tool = Self.persistedTools.first(where: { $0.settingID == settingID }) else { return nil }
        self = tool
    }

    /// Tools that keep a persistent `rotation` angle on the annotation (drawn via a transform).
    var storesRotation: Bool {
        supportsRotation && self != .pencil
    }

    /// Lines and arrow tails take a start cap; an arrow's other end is its head.
    var usesStartCap: Bool { self == .line || self == .arrow }

    var usesEndCap: Bool { self == .line }

    /// Rectangles and arrowheads have corners; circles have none and pencil strokes always round.
    /// A shape's own kind refines these; see `ScreenshotAnnotation.usesJoin`.
    var usesJoin: Bool { self == .rectangle || self == .shape || self == .arrow }

    /// Closed shapes align their stroke; arrows and lines align their outline.
    var usesAlignment: Bool { self == .rectangle || self == .circle || self == .shape || self == .arrow || self == .line }

    /// Shapes whose sides Shift keeps equal, drawing or dragging a corner: a square, a circle, a
    /// regular star, or a spotlight's square or circular opening. Redactions and the rest keep their
    /// free proportions.
    var keepsSidesEqualWithShift: Bool { self == .rectangle || self == .circle || self == .shape || self == .spotlight }

    /// Arrows and lines are filled bodies (in the annotation's color, at its line width) that can
    /// carry a separate outline.
    var usesOutline: Bool { self == .arrow || self == .line }

    var usesGradient: Bool { self == .rectangle || self == .circle || self == .shape || usesOutline }
}

/// The outlines drawn by the rectangle, circle, and shape tools. Raw values are shared with
/// Windows, Studio, and Agent Control through `shared/screenshot/fixtures/shapes`.
enum ShapeKind: String, CaseIterable, Identifiable {
    case rectangle, ellipse, star, triangle, diamond, polygon, heart, checkmark, xmark

    var id: Self { self }

    var label: String {
        switch self {
        case .rectangle: return L10n.text("EditorRectangle")
        case .ellipse: return L10n.text("EditorEllipse")
        case .star: return L10n.text("EditorStar")
        case .triangle: return L10n.text("EditorTriangle")
        case .diamond: return L10n.text("EditorDiamond")
        case .polygon: return L10n.text("EditorPolygon")
        case .heart: return L10n.text("EditorHeart")
        case .checkmark: return L10n.text("EditorCheckmark")
        case .xmark: return L10n.text("EditorXMark")
        }
    }

    var symbolName: String {
        switch self {
        case .rectangle: return "rectangle"
        case .ellipse: return "circle"
        case .star: return "star"
        case .triangle: return "triangle"
        case .diamond: return "diamond"
        case .polygon: return "hexagon"
        case .heart: return "heart"
        case .checkmark: return "checkmark"
        case .xmark: return "xmark"
        }
    }

    /// Checkmarks and X marks are open strokes: never filled and without a stroke position.
    var isClosed: Bool { self != .checkmark && self != .xmark }

    /// Whether the outline has corners for a join to shape.
    var usesJoin: Bool { self != .ellipse && self != .xmark }

    /// Rectangles and ellipses keep their own tools; every other kind is drawn by the Shape tool.
    var editTool: EditTool {
        switch self {
        case .rectangle: return .rectangle
        case .ellipse: return .circle
        case .star, .triangle, .diamond, .polygon, .heart, .checkmark, .xmark: return .shape
        }
    }
}

struct ShapeParameters: Codable, Equatable {
    var starPoints = ShapeGeometry.defaultStarPoints
    var starInnerRatio = ShapeGeometry.defaultStarInnerRatio
    var polygonSides = ShapeGeometry.defaultPolygonSides
    /// Rectangles only, in image pixels; drawn at no more than half the shorter side.
    var cornerRadius: CGFloat = 0
}

/// Unit-box outlines (y-down) stretched to an annotation's bounds. Shared with Windows and Studio
/// through `shared/screenshot/fixtures/shapes`.
enum ShapeGeometry {
    static let starPointsRange = 4...12
    static let defaultStarPoints = 5
    static let starInnerRatioRange: ClosedRange<CGFloat> = 0.2...0.9
    static let defaultStarInnerRatio: CGFloat = 0.45
    static let polygonSidesRange = 5...12
    static let defaultPolygonSides = 6
    /// The editor's corner radius slider, in image pixels.
    static let cornerRadiusRange: ClosedRange<CGFloat> = 0...100

    struct HeartCurve {
        let control1: CGPoint
        let control2: CGPoint
        let end: CGPoint
    }

    static let heartStart = CGPoint(x: 0.5, y: 0.22)
    static let heartCurves: [HeartCurve] = [
        HeartCurve(control1: CGPoint(x: 0.38, y: 0.02), control2: CGPoint(x: 0, y: 0.04), end: CGPoint(x: 0, y: 0.36)),
        HeartCurve(control1: CGPoint(x: 0, y: 0.62), control2: CGPoint(x: 0.3, y: 0.8), end: CGPoint(x: 0.5, y: 1)),
        HeartCurve(control1: CGPoint(x: 0.7, y: 0.8), control2: CGPoint(x: 1, y: 0.62), end: CGPoint(x: 1, y: 0.36)),
        HeartCurve(control1: CGPoint(x: 1, y: 0.04), control2: CGPoint(x: 0.62, y: 0.02), end: CGPoint(x: 0.5, y: 0.22)),
    ]

    static func clampedStarPoints(_ value: Double?) -> Int {
        clampedInteger(value, in: starPointsRange, fallback: defaultStarPoints)
    }

    static func clampedPolygonSides(_ value: Double?) -> Int {
        clampedInteger(value, in: polygonSidesRange, fallback: defaultPolygonSides)
    }

    static func clampedStarInnerRatio(_ value: Double?) -> CGFloat {
        guard let value, value.isFinite else { return defaultStarInnerRatio }
        return min(max(CGFloat(value), starInnerRatioRange.lowerBound), starInnerRatioRange.upperBound)
    }

    static func clampedCornerRadius(_ radius: CGFloat, in rect: CGRect) -> CGFloat {
        guard radius.isFinite else { return 0 }
        return min(max(radius, 0), min(abs(rect.width), abs(rect.height)) / 2)
    }

    private static func clampedInteger(_ value: Double?, in range: ClosedRange<Int>, fallback: Int) -> Int {
        guard let value, value.isFinite else { return fallback }
        return Int(min(max(value.rounded(), Double(range.lowerBound)), Double(range.upperBound)))
    }

    /// The straight-edged outlines in the unit box; nil for rectangles, ellipses, and hearts.
    static func unitSubpaths(for kind: ShapeKind, parameters: ShapeParameters) -> [[CGPoint]]? {
        switch kind {
        case .rectangle, .ellipse, .heart:
            return nil
        case .triangle:
            return [[CGPoint(x: 0.5, y: 0), CGPoint(x: 1, y: 1), CGPoint(x: 0, y: 1)]]
        case .diamond:
            return [[CGPoint(x: 0.5, y: 0), CGPoint(x: 1, y: 0.5), CGPoint(x: 0.5, y: 1), CGPoint(x: 0, y: 0.5)]]
        case .polygon:
            let sides = clampedPolygonSides(Double(parameters.polygonSides))
            return [regularPoints(count: sides) { _ in 0.5 }]
        case .star:
            let points = clampedStarPoints(Double(parameters.starPoints))
            let ratio = clampedStarInnerRatio(Double(parameters.starInnerRatio))
            return [regularPoints(count: points * 2) { $0 % 2 == 0 ? 0.5 : 0.5 * ratio }]
        case .checkmark:
            return [[CGPoint(x: 0, y: 0.55), CGPoint(x: 0.36, y: 0.9), CGPoint(x: 1, y: 0.1)]]
        case .xmark:
            return [[CGPoint(x: 0, y: 0), CGPoint(x: 1, y: 1)], [CGPoint(x: 1, y: 0), CGPoint(x: 0, y: 1)]]
        }
    }

    /// The straight-edged outlines stretched to `rect`, y-down.
    static func subpaths(for kind: ShapeKind, in rect: CGRect, parameters: ShapeParameters) -> [[CGPoint]]? {
        unitSubpaths(for: kind, parameters: parameters)?.map { $0.map { map($0, to: rect, flipped: false) } }
    }

    /// The outline stretched to `rect`: y-down, or upside down in `rect` for a y-up context.
    static func path(for kind: ShapeKind, in rect: CGRect, parameters: ShapeParameters = ShapeParameters(), flipped: Bool = false) -> CGPath {
        let path = CGMutablePath()
        switch kind {
        case .rectangle:
            let bounds = rect.standardized
            let radius = clampedCornerRadius(parameters.cornerRadius, in: bounds)
            if radius > 0 {
                path.addRoundedRect(in: bounds, cornerWidth: radius, cornerHeight: radius)
            } else {
                path.addRect(bounds)
            }
        case .ellipse:
            path.addEllipse(in: rect.standardized)
        case .heart:
            path.move(to: map(heartStart, to: rect, flipped: flipped))
            for curve in heartCurves {
                path.addCurve(
                    to: map(curve.end, to: rect, flipped: flipped),
                    control1: map(curve.control1, to: rect, flipped: flipped),
                    control2: map(curve.control2, to: rect, flipped: flipped)
                )
            }
            path.closeSubpath()
        case .star, .triangle, .diamond, .polygon, .checkmark, .xmark:
            for subpath in unitSubpaths(for: kind, parameters: parameters) ?? [] {
                path.addLines(between: subpath.map { map($0, to: rect, flipped: flipped) })
                if kind.isClosed { path.closeSubpath() }
            }
        }
        return path
    }

    /// The miter limit every shape stroke uses, in half-widths past the corner.
    static let miterLimit: CGFloat = 10

    /// How far a stroke reaches past the outline: half the width when centered, the full width
    /// outside, and nothing inside, where it is clipped to the shape. Open shapes always center.
    static func strokeReach(width: CGFloat, alignment: StrokeAlignment, isClosed: Bool) -> CGFloat {
        let halfWidth = max(width, 0) / 2
        guard isClosed else { return halfWidth }
        switch alignment {
        case .center: return halfWidth
        case .outside: return halfWidth * 2
        case .inside: return 0
        }
    }

    /// The stroked outline's bounds in `rect` (y-down), including the tips a miter join leaves
    /// at sharp corners: `reach / sin(angle / 2)`, capped at `miterLimit` reaches.
    static func strokeBounds(for kind: ShapeKind, in rect: CGRect, parameters: ShapeParameters, width: CGFloat,
                             join: StrokeJoin, alignment: StrokeAlignment, cap: StrokeCap = .round) -> CGRect {
        let bounds = rect.standardized
        let outline = path(for: kind, in: bounds, parameters: parameters).boundingBoxOfPath
        let miterReach = strokeReach(width: width, alignment: alignment, isClosed: kind.isClosed)
        let reach = !kind.isClosed && cap == .square ? miterReach * CGFloat(2).squareRoot() : miterReach
        var result = outline.insetBy(dx: -reach, dy: -reach)
        guard join == .miter, kind.usesJoin, miterReach > 0 else { return result }
        for corner in corners(for: kind, in: bounds, parameters: parameters) {
            guard let tip = miterTip(corner, reach: miterReach) else { continue }
            result = result.union(CGRect(origin: tip, size: .zero))
        }
        return result
    }

    /// A vertex and the points its incoming and outgoing edges head from and toward.
    struct Corner {
        let point: CGPoint
        let previous: CGPoint
        let next: CGPoint
    }

    static func corners(for kind: ShapeKind, in rect: CGRect, parameters: ShapeParameters) -> [Corner] {
        switch kind {
        case .ellipse:
            return []
        case .rectangle:
            guard clampedCornerRadius(parameters.cornerRadius, in: rect) <= 0 else { return [] }
            return polygonCorners([
                CGPoint(x: rect.minX, y: rect.minY), CGPoint(x: rect.maxX, y: rect.minY),
                CGPoint(x: rect.maxX, y: rect.maxY), CGPoint(x: rect.minX, y: rect.maxY),
            ], closed: true)
        case .heart:
            return heartCurves.indices.map { index in
                let following = heartCurves[(index + 1) % heartCurves.count]
                return Corner(
                    point: map(heartCurves[index].end, to: rect, flipped: false),
                    previous: map(heartCurves[index].control2, to: rect, flipped: false),
                    next: map(following.control1, to: rect, flipped: false)
                )
            }
        case .star, .triangle, .diamond, .polygon, .checkmark, .xmark:
            return (subpaths(for: kind, in: rect, parameters: parameters) ?? []).flatMap {
                polygonCorners($0, closed: kind.isClosed)
            }
        }
    }

    private static func polygonCorners(_ points: [CGPoint], closed: Bool) -> [Corner] {
        guard points.count >= 3 else { return [] }
        let indices = closed ? Array(points.indices) : Array(1..<(points.count - 1))
        return indices.map { index in
            Corner(point: points[index],
                   previous: points[(index + points.count - 1) % points.count],
                   next: points[(index + 1) % points.count])
        }
    }

    /// Where a miter join's tip lands, or nil when the corner has no turn to miter.
    static func miterTip(_ corner: Corner, reach: CGFloat) -> CGPoint? {
        let toPrevious = CGVector(dx: corner.previous.x - corner.point.x, dy: corner.previous.y - corner.point.y)
        let toNext = CGVector(dx: corner.next.x - corner.point.x, dy: corner.next.y - corner.point.y)
        let previousLength = hypot(toPrevious.dx, toPrevious.dy)
        let nextLength = hypot(toNext.dx, toNext.dy)
        guard previousLength > 0, nextLength > 0, reach > 0 else { return nil }
        let a = CGVector(dx: toPrevious.dx / previousLength, dy: toPrevious.dy / previousLength)
        let b = CGVector(dx: toNext.dx / nextLength, dy: toNext.dy / nextLength)
        let cosine = min(max(a.dx * b.dx + a.dy * b.dy, -1), 1)
        let halfAngleSine = sin(acos(cosine) / 2)
        let bisector = CGVector(dx: -(a.dx + b.dx), dy: -(a.dy + b.dy))
        let bisectorLength = hypot(bisector.dx, bisector.dy)
        guard halfAngleSine > 0, bisectorLength > 1e-9 else { return nil }
        let length = min(reach / halfAngleSine, reach * miterLimit)
        return CGPoint(x: corner.point.x + bisector.dx / bisectorLength * length,
                       y: corner.point.y + bisector.dy / bisectorLength * length)
    }

    private static func regularPoints(count: Int, radius: (Int) -> CGFloat) -> [CGPoint] {
        (0..<count).map { index in
            let angle = -CGFloat.pi / 2 + 2 * CGFloat.pi * CGFloat(index) / CGFloat(count)
            let length = radius(index)
            return CGPoint(x: 0.5 + length * cos(angle), y: 0.5 + length * sin(angle))
        }
    }

    private static func map(_ point: CGPoint, to rect: CGRect, flipped: Bool) -> CGPoint {
        CGPoint(x: rect.minX + point.x * rect.width,
                y: rect.minY + (flipped ? 1 - point.y : point.y) * rect.height)
    }
}

/// Where a closed shape's stroke sits relative to its outline. Raw values match the Windows names.
enum StrokeAlignment: String, Codable, CaseIterable, Identifiable {
    case center
    case inside
    case outside

    var id: Self { self }

    var label: String {
        switch self {
        case .center: return "Center"
        case .inside: return "Inside"
        case .outside: return "Outside"
        }
    }
}

/// A rectangle's stroke as a filled ring: `outer` with its corners shaped by `outerJoin` (rounded
/// or cut by `cornerSize`), minus the always-sharp `inner` rectangle. Shared with Windows through
/// `shared/screenshot/fixtures/alignment`.
struct RectStrokeRing: Equatable {
    var outer: CGRect
    var outerJoin: StrokeJoin
    var cornerSize: CGFloat
    var inner: CGRect

    init(bounds: CGRect, width: CGFloat, alignment: StrokeAlignment, join: StrokeJoin) {
        let outerOffset: CGFloat
        let innerInset: CGFloat
        switch alignment {
        case .center:
            outerOffset = width / 2
            innerInset = width / 2
        case .inside:
            outerOffset = 0
            innerInset = width
        case .outside:
            outerOffset = width
            innerInset = 0
        }
        outer = Self.inset(bounds, by: -outerOffset)
        outerJoin = outerOffset > 0 ? join : .miter
        cornerSize = outerOffset > 0 && join != .miter ? outerOffset : 0
        inner = Self.inset(bounds, by: innerInset)
    }

    /// The ring to fill with the even-odd rule.
    var path: CGPath {
        let path = CGMutablePath()
        let o = outer
        let c = cornerSize
        switch outerJoin {
        case .round where c > 0:
            path.addRoundedRect(in: o, cornerWidth: c, cornerHeight: c)
        case .bevel where c > 0:
            path.addLines(between: [
                CGPoint(x: o.minX + c, y: o.minY), CGPoint(x: o.maxX - c, y: o.minY),
                CGPoint(x: o.maxX, y: o.minY + c), CGPoint(x: o.maxX, y: o.maxY - c),
                CGPoint(x: o.maxX - c, y: o.maxY), CGPoint(x: o.minX + c, y: o.maxY),
                CGPoint(x: o.minX, y: o.maxY - c), CGPoint(x: o.minX, y: o.minY + c),
            ])
            path.closeSubpath()
        default:
            path.addRect(o)
        }
        path.addRect(inner)
        return path
    }

    /// Insets by `amount` (outsets when negative), never past an empty rectangle.
    static func inset(_ rect: CGRect, by amount: CGFloat) -> CGRect {
        let dx = min(amount, rect.width / 2)
        let dy = min(amount, rect.height / 2)
        return CGRect(x: rect.minX + dx, y: rect.minY + dy, width: rect.width - 2 * dx, height: rect.height - 2 * dy)
    }
}

/// How an open stroke ends. Raw values match the Windows `StrokeCap` names and the shared contract.
enum StrokeCap: String, Codable, CaseIterable, Identifiable {
    case butt
    case round
    case square

    var id: Self { self }

    var label: String {
        switch self {
        case .butt: return "Flat"
        case .round: return "Round"
        case .square: return "Square"
        }
    }

    var cgLineCap: CGLineCap {
        switch self {
        case .butt: return .butt
        case .round: return .round
        case .square: return .square
        }
    }
}

/// How a stroke turns a corner. Raw values match the Windows `StrokeJoin` names.
enum StrokeJoin: String, Codable, CaseIterable, Identifiable {
    case miter
    case round
    case bevel

    var id: Self { self }

    var label: String {
        switch self {
        case .miter: return "Sharp"
        case .round: return "Round"
        case .bevel: return "Beveled"
        }
    }

    var cgLineJoin: CGLineJoin {
        switch self {
        case .miter: return .miter
        case .round: return .round
        case .bevel: return .bevel
        }
    }
}

enum PointerAnnotationStyle: String, Codable, CaseIterable, Identifiable {
    case arrow
    case hand
    case text

    var id: String { rawValue }

    var label: String {
        switch self {
        case .arrow: return "Arrow"
        case .hand: return "Hand"
        case .text: return "I-beam"
        }
    }
}

struct PointerShadow: Equatable {
    var enabled = true
    var opacity: CGFloat = 0.35
    var blur: CGFloat = 4
    var offsetX: CGFloat = 2
    var offsetY: CGFloat = 2
}

struct PointerAppearance: Equatable {
    var style: PointerAnnotationStyle = .arrow
    var fill: Color = .white
    var stroke: Color = .black
    var strokeWidth: CGFloat = 2
    var opacity: CGFloat = 1
    var shadow = PointerShadow()
}

enum PointerGeometry {
    static let defaultSidePixels: CGFloat = 50

    static func hotspot(for style: PointerAnnotationStyle) -> CGPoint {
        switch style {
        case .arrow: return CGPoint(x: 0.08, y: 0.04)
        case .hand: return CGPoint(x: 0.36, y: 0.04)
        case .text: return CGPoint(x: 0.5, y: 0.5)
        }
    }

    static func outline(for style: PointerAnnotationStyle) -> [CGPoint] {
        switch style {
        case .arrow:
            return [
                CGPoint(x: 0.08, y: 0.04), CGPoint(x: 0.08, y: 0.84),
                CGPoint(x: 0.29, y: 0.64), CGPoint(x: 0.45, y: 0.96),
                CGPoint(x: 0.59, y: 0.89), CGPoint(x: 0.42, y: 0.58),
                CGPoint(x: 0.72, y: 0.58),
            ]
        case .hand:
            return [
                CGPoint(x: 0.36, y: 0.04), CGPoint(x: 0.46, y: 0.04),
                CGPoint(x: 0.46, y: 0.40), CGPoint(x: 0.55, y: 0.36),
                CGPoint(x: 0.63, y: 0.40), CGPoint(x: 0.70, y: 0.38),
                CGPoint(x: 0.81, y: 0.45), CGPoint(x: 0.81, y: 0.72),
                CGPoint(x: 0.70, y: 0.96), CGPoint(x: 0.35, y: 0.96),
                CGPoint(x: 0.25, y: 0.74), CGPoint(x: 0.12, y: 0.62),
                CGPoint(x: 0.13, y: 0.52), CGPoint(x: 0.20, y: 0.48),
                CGPoint(x: 0.36, y: 0.61),
            ]
        case .text:
            return [
                CGPoint(x: 0.24, y: 0.04), CGPoint(x: 0.76, y: 0.04),
                CGPoint(x: 0.76, y: 0.16), CGPoint(x: 0.58, y: 0.16),
                CGPoint(x: 0.58, y: 0.84), CGPoint(x: 0.76, y: 0.84),
                CGPoint(x: 0.76, y: 0.96), CGPoint(x: 0.24, y: 0.96),
                CGPoint(x: 0.24, y: 0.84), CGPoint(x: 0.42, y: 0.84),
                CGPoint(x: 0.42, y: 0.16), CGPoint(x: 0.24, y: 0.16),
            ]
        }
    }

    static func fittedRect(in bounds: CGRect) -> CGRect {
        let side = min(bounds.width, bounds.height)
        return CGRect(x: bounds.midX - side / 2, y: bounds.midY - side / 2, width: side, height: side)
    }

    static func rect(placing hotspot: CGPoint, style: PointerAnnotationStyle, side: CGFloat) -> CGRect {
        let anchor = self.hotspot(for: style)
        return CGRect(x: hotspot.x - anchor.x * side, y: hotspot.y - anchor.y * side, width: side, height: side)
    }

    /// Resizes the fitted square in image pixels without moving the visible tip.
    static func resizedRect(_ bounds: CGRect, style: PointerAnnotationStyle, rotation: CGFloat, side: CGFloat) -> CGRect {
        let square = fittedRect(in: bounds)
        let anchor = RotatableAnnotationGeometry.rotate(hotspot(for: style), around: CGPoint(x: 0.5, y: 0.5), by: rotation)
        let delta = square.width - side
        return CGRect(x: square.minX + anchor.x * delta, y: square.minY + anchor.y * delta, width: side, height: side)
    }

    static func path(for style: PointerAnnotationStyle, in bounds: CGRect, flipped: Bool = false) -> CGPath {
        let rect = fittedRect(in: bounds)
        let points = outline(for: style)
        let path = CGMutablePath()
        for (index, point) in points.enumerated() {
            let mapped = CGPoint(x: rect.minX + point.x * rect.width,
                                 y: rect.minY + (flipped ? 1 - point.y : point.y) * rect.height)
            if index == 0 { path.move(to: mapped) } else { path.addLine(to: mapped) }
        }
        path.closeSubpath()
        return path
    }
}

enum CalloutShape: String, CaseIterable {
    case rectangle, oval, thought

    var label: String {
        switch self {
        case .rectangle: "Rectangle"
        case .oval: "Oval"
        case .thought: "Thought bubble"
        }
    }

    var symbolName: String {
        switch self {
        case .rectangle: "rectangle"
        case .oval: "oval"
        case .thought: "cloud"
        }
    }

    // A centered rectangle that stays inside the silhouette, before text padding.
    var textFraction: CGFloat {
        switch self {
        case .rectangle: 1
        case .oval: 1 / sqrt(2)
        case .thought: CalloutGeometry.cloudTextFraction
        }
    }

    /// The look a new callout starts with, in the annotation color, until a style or color is chosen.
    func theme(key: Color, fontSize: CGFloat = 0, imageWidth: CGFloat = 800) -> (style: TextBoxStyle, textColor: Color) {
        TextBoxStyle.resolved(self == .thought ? .outline : .solid, currentTextColor: key, key: key,
                              fontSize: fontSize, imageWidth: imageWidth)
    }
}

struct TextThemeOverrides: OptionSet, Sendable {
    let rawValue: Int
    static let foreground = Self(rawValue: 1)
    static let box = Self(rawValue: 2)
}

enum CalloutEdge: String {
    case top, right, bottom, left
}

struct CalloutAttachment {
    let edge: CalloutEdge
    let first: CGPoint
    let second: CGPoint
}

struct CalloutCloudArc {
    let center: CGPoint
    let radius: CGFloat
    let start: CGFloat
    let sweep: CGFloat
    let end: CGPoint
}

enum CalloutGeometry {
    /// Share of the body, centered, that stays inside every cloud valley.
    static let cloudTextFraction: CGFloat = 0.56
    private static let cloudWeights: [CGFloat] = [1.22, 0.82, 1.06, 0.88, 1.26, 0.76, 1.00, 0.84,
                                                  1.16, 0.94, 0.80, 1.20, 0.90, 1.10, 0.78, 1.02]

    /// A thought bubble's cloud: puffs of uneven size between valleys spaced along a superellipse
    /// set inside the body, so no puff leaves the body. Shared with Windows through
    /// `shared/screenshot/fixtures/callout/cloud.json`.
    static func cloudArcs(body: CGRect) -> [CalloutCloudArc] {
        guard body.width > 0, body.height > 0, body.width.isFinite, body.height.isFinite else { return [] }
        let rx = body.width / 2, ry = body.height / 2
        let cx = body.minX + rx, cy = body.minY + ry
        let m = min(rx, ry)
        let depth = 0.2 * m
        let ax = rx - depth, ay = ry - depth
        let samples = 720
        var points: [CGPoint] = []
        points.reserveCapacity(samples + 1)
        for i in 0...samples {
            let t = 2 * CGFloat.pi * CGFloat(i % samples) / CGFloat(samples)
            let c = cos(t), s = sin(t)
            points.append(CGPoint(x: cx + ax * (c < 0 ? -1 : 1) * pow(abs(c), 2.0 / 3.0),
                                  y: cy + ay * (s < 0 ? -1 : 1) * pow(abs(s), 2.0 / 3.0)))
        }
        var lengths: [CGFloat] = [0]
        lengths.reserveCapacity(samples + 1)
        for i in 0..<samples {
            lengths.append(lengths[i] + hypot(points[i + 1].x - points[i].x, points[i + 1].y - points[i].y))
        }
        let perimeter = lengths[samples]
        guard perimeter > 0 else { return [] }
        let count = Int(min(18, max(10, floor(perimeter / (0.62 * m) + 0.5))))
        let weights = (0..<count).map { cloudWeights[$0 % cloudWeights.count] }
        let total = weights.reduce(0, +)

        func along(_ distance: CGFloat) -> CGPoint {
            let distance = distance.truncatingRemainder(dividingBy: perimeter)
            var i = 0
            while i < samples - 1, lengths[i + 1] <= distance { i += 1 }
            let f = (distance - lengths[i]) / (lengths[i + 1] - lengths[i])
            return CGPoint(x: points[i].x + (points[i + 1].x - points[i].x) * f,
                           y: points[i].y + (points[i + 1].y - points[i].y) * f)
        }

        var valleys: [CGPoint] = []
        var distance = 0.35 * weights[0] / total * perimeter
        for weight in weights {
            valleys.append(along(distance))
            distance += weight / total * perimeter
        }
        return (0..<count).map { i in
            let a = valleys[i], b = valleys[(i + 1) % count]
            let chord = hypot(b.x - a.x, b.y - a.y)
            let sagitta = min(depth, 0.4 * chord)
            let radius = (chord * chord / 4 + sagitta * sagitta) / (2 * sagitta)
            let mid = CGPoint(x: (a.x + b.x) / 2, y: (a.y + b.y) / 2)
            var normal = CGPoint(x: (b.y - a.y) / chord, y: -(b.x - a.x) / chord)
            if normal.x * (mid.x - cx) + normal.y * (mid.y - cy) < 0 {
                normal = CGPoint(x: -normal.x, y: -normal.y)
            }
            let center = CGPoint(x: mid.x - normal.x * (radius - sagitta), y: mid.y - normal.y * (radius - sagitta))
            return CalloutCloudArc(center: center, radius: radius,
                                   start: atan2(a.y - center.y, a.x - center.x),
                                   sweep: 2 * asin(min(1, chord / (2 * radius))), end: b)
        }
    }

    /// Returns pointer-base points in clockwise order around the rounded body.
    static func attachment(body: CGRect, tip: CGPoint, cornerRadius: CGFloat, pointerWidth: CGFloat) -> CalloutAttachment? {
        guard body.origin.x.isFinite, body.origin.y.isFinite, body.width.isFinite, body.height.isFinite,
              tip.x.isFinite, tip.y.isFinite, cornerRadius.isFinite, pointerWidth.isFinite,
              body.width > 0, body.height > 0, pointerWidth > 0,
              body.maxX.isFinite, body.maxY.isFinite else { return nil }
        let left = body.minX
        let top = body.minY
        let right = body.maxX
        let bottom = body.maxY
        guard !(tip.x >= left && tip.x <= right && tip.y >= top && tip.y <= bottom) else { return nil }

        let radius = max(0, min(cornerRadius, min(body.width, body.height) / 2))
        let dx = max(max(left - tip.x, tip.x - right), 0)
        let dy = max(max(top - tip.y, tip.y - bottom), 0)
        if dy >= dx {
            let half = min(pointerWidth / 2, max(0, body.width / 2 - radius))
            guard half > 0 else { return nil }
            let x = max(left + radius + half, min(tip.x, right - radius - half))
            if tip.y < top {
                return CalloutAttachment(edge: .top, first: CGPoint(x: x - half, y: top), second: CGPoint(x: x + half, y: top))
            }
            return CalloutAttachment(edge: .bottom, first: CGPoint(x: x + half, y: bottom), second: CGPoint(x: x - half, y: bottom))
        }

        let half = min(pointerWidth / 2, max(0, body.height / 2 - radius))
        guard half > 0 else { return nil }
        let y = max(top + radius + half, min(tip.y, bottom - radius - half))
        if tip.x > right {
            return CalloutAttachment(edge: .right, first: CGPoint(x: right, y: y - half), second: CGPoint(x: right, y: y + half))
        }
        return CalloutAttachment(edge: .left, first: CGPoint(x: left, y: y + half), second: CGPoint(x: left, y: y - half))
    }

    /// Filled contours in top-left image coordinates. A speech tail replaces part of the body edge.
    static func path(body: CGRect, tip: CGPoint, cornerRadius: CGFloat, pointerWidth: CGFloat,
                     shape: CalloutShape = .rectangle) -> CGPath {
        let path = CGMutablePath()
        guard body.width > 0, body.height > 0 else { return path }
        if shape != .rectangle {
            return curvedPath(body: body, tip: tip, pointerWidth: pointerWidth, shape: shape)
        }
        let r = max(0, min(cornerRadius, min(body.width, body.height) / 2))
        let attachment = attachment(body: body, tip: tip, cornerRadius: r, pointerWidth: pointerWidth)
        func edge(_ edge: CalloutEdge, end: CGPoint) {
            if let attachment, attachment.edge == edge {
                path.addLine(to: attachment.first)
                path.addLine(to: tip)
                path.addLine(to: attachment.second)
            }
            path.addLine(to: end)
        }
        path.move(to: CGPoint(x: body.minX + r, y: body.minY))
        edge(.top, end: CGPoint(x: body.maxX - r, y: body.minY))
        path.addQuadCurve(to: CGPoint(x: body.maxX, y: body.minY + r), control: CGPoint(x: body.maxX, y: body.minY))
        edge(.right, end: CGPoint(x: body.maxX, y: body.maxY - r))
        path.addQuadCurve(to: CGPoint(x: body.maxX - r, y: body.maxY), control: CGPoint(x: body.maxX, y: body.maxY))
        edge(.bottom, end: CGPoint(x: body.minX + r, y: body.maxY))
        path.addQuadCurve(to: CGPoint(x: body.minX, y: body.maxY - r), control: CGPoint(x: body.minX, y: body.maxY))
        edge(.left, end: CGPoint(x: body.minX, y: body.minY + r))
        path.addQuadCurve(to: CGPoint(x: body.minX + r, y: body.minY), control: CGPoint(x: body.minX, y: body.minY))
        path.closeSubpath()
        return path
    }

    private static func curvedPath(body: CGRect, tip: CGPoint, pointerWidth: CGFloat, shape: CalloutShape) -> CGPath {
        let path = CGMutablePath()
        let rx = body.width / 2, ry = body.height / 2
        let dx = tip.x - body.midX, dy = tip.y - body.midY
        let distance = hypot(dx / rx, dy / ry)
        let angle = atan2(dy / ry, dx / rx)
        func point(_ angle: CGFloat, radius: CGFloat = 1) -> CGPoint {
            CGPoint(x: body.midX + rx * radius * cos(angle), y: body.midY + ry * radius * sin(angle))
        }
        let hasTail = distance > 1 && pointerWidth > 0
        if shape == .oval {
            guard hasTail else { path.addEllipse(in: body); return path }
            let tangent = hypot(rx * sin(angle), ry * cos(angle))
            let half = min(.pi / 3, acos(1 / distance), asin(min(1, pointerWidth / (2 * tangent))))
            let start = angle + half
            let end = angle + 2 * .pi - half
            // Replace the short arc under the pointer rather than drawing a triangle over the fill.
            let transform = CGAffineTransform(translationX: body.midX, y: body.midY).scaledBy(x: rx, y: ry)
            path.addArc(center: .zero, radius: 1, startAngle: start, endAngle: end, clockwise: false, transform: transform)
            path.addLine(to: tip)
            path.closeSubpath()
            return path
        }

        let arcs = cloudArcs(body: body)
        guard let first = arcs.first else { return path }
        path.move(to: CGPoint(x: first.center.x + first.radius * cos(first.start),
                              y: first.center.y + first.radius * sin(first.start)))
        for arc in arcs {
            // Angles grow clockwise on screen because image coordinates run downward.
            path.addArc(center: arc.center, radius: arc.radius, startAngle: arc.start,
                        endAngle: arc.start + arc.sweep, clockwise: false)
        }
        path.closeSubpath()
        if hasTail {
            let edge = point(angle)
            let length = hypot(tip.x - edge.x, tip.y - edge.y)
            guard length > 0 else { return path }
            let ux = (tip.x - edge.x) / length, uy = (tip.y - edge.y) / length
            let radius = min(pointerWidth / 2, length * 0.14)
            func dot(at offset: CGFloat, radius: CGFloat) {
                path.addEllipse(in: CGRect(x: edge.x + ux * offset - radius, y: edge.y + uy * offset - radius,
                                           width: 2 * radius, height: 2 * radius))
            }
            dot(at: length * 0.22, radius: radius)
            dot(at: length * 0.55, radius: radius * 0.66)
            dot(at: length - radius * 0.40, radius: radius * 0.40)
        }
        return path
    }

    /// The stored tip is in image coordinates, not rotated body-local coordinates.
    static func orientedPath(body: CGRect, tip: CGPoint, cornerRadius: CGFloat,
                             pointerWidth: CGFloat, rotation: CGFloat, shape: CalloutShape = .rectangle) -> CGPath {
        let center = CGPoint(x: body.midX, y: body.midY)
        let localTip = RotatableAnnotationGeometry.rotate(tip, around: center, by: -rotation)
        let local = path(body: body, tip: localTip, cornerRadius: cornerRadius, pointerWidth: pointerWidth, shape: shape)
        var transform = CGAffineTransform(translationX: center.x, y: center.y)
            .rotated(by: rotation)
            .translatedBy(x: -center.x, y: -center.y)
        return local.copy(using: &transform) ?? local
    }
}

struct ScreenshotImageShadow: Codable, Equatable {
    var enabled = false
    var blur: CGFloat = 4
    var opacity: CGFloat = 0.35
    var offsetX: CGFloat = 2
    var offsetY: CGFloat = 2

    var isVisible: Bool { enabled && opacity > 0 }

    func includingShadow(of rect: CGRect) -> CGRect {
        guard isVisible else { return rect }
        let spread = 1.5 * blur
        return rect.union(rect.offsetBy(dx: offsetX, dy: offsetY).insetBy(dx: -spread, dy: -spread))
    }
}

struct ScreenshotImageAppearance: Codable, Equatable {
    var cornerRadius: CGFloat = 0
    var dropShadow = ScreenshotImageShadow()
    var opacity: CGFloat = 1

    var isValid: Bool {
        (0...1).contains(opacity) && (0...100).contains(cornerRadius) && (0...100).contains(dropShadow.blur)
            && (0...1).contains(dropShadow.opacity) && (-100...100).contains(dropShadow.offsetX)
            && (-100...100).contains(dropShadow.offsetY)
    }

    func radius(in rect: CGRect, scale: CGFloat = 1) -> CGFloat {
        min(cornerRadius * scale, rect.width / 2, rect.height / 2)
    }
}

extension ScreenshotImageAppearance {
    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        cornerRadius = try values.decode(CGFloat.self, forKey: .cornerRadius)
        dropShadow = try values.decode(ScreenshotImageShadow.self, forKey: .dropShadow)
        if values.contains(.opacity) {
            opacity = try values.decode(CGFloat.self, forKey: .opacity)
        }
    }
}

enum ScreenshotImageGeometry {
    static func initialRect(size: CGSize, in frame: CGRect) -> CGRect {
        let scale = min(1, frame.width / (2 * size.width), frame.height / (2 * size.height))
        let width = size.width * scale, height = size.height * scale
        return CGRect(x: frame.midX - width / 2, y: frame.midY - height / 2, width: width, height: height)
    }

    /// Work in source pixels, around the fixed *world* corner, not the drifting center.
    static func resized(_ original: CGRect, rotation: CGFloat, left: Bool, top: Bool,
                        to point: CGPoint, lockedTo intrinsic: CGSize?) -> CGRect {
        let center = CGPoint(x: original.midX, y: original.midY)
        let opposite = CGPoint(x: left ? original.maxX : original.minX, y: top ? original.maxY : original.minY)
        let anchor = RotatableAnnotationGeometry.rotate(opposite, around: center, by: rotation)
        let local = RotatableAnnotationGeometry.rotate(point, around: anchor, by: -rotation)
        let x: CGFloat = left ? -1 : 1, y: CGFloat = top ? -1 : 1
        var width = x * (local.x - anchor.x), height = y * (local.y - anchor.y)
        if let size = intrinsic {
            // Project onto the oriented source diagonal even after a previous free stretch.
            let projection = (width * size.width + height * size.height)
                / (size.width * size.width + size.height * size.height)
            let scale = max(projection, 1 / min(size.width, size.height))
            width = size.width * scale
            height = size.height * scale
        } else {
            width = max(1, width)
            height = max(1, height)
        }
        let midpoint = CGPoint(x: anchor.x + x * width / 2, y: anchor.y + y * height / 2)
        let world = RotatableAnnotationGeometry.rotate(midpoint, around: anchor, by: rotation)
        return CGRect(x: world.x - width / 2, y: world.y - height / 2, width: width, height: height)
    }
}

struct ScreenshotAnnotation: Identifiable {
    private(set) var id = UUID()
    var tool: EditTool
    var rect: CGRect
    var color: Color
    var gradient: MarkGradient?
    var fillGradient: MarkGradient?
    var textColor: Color = .white
    var fillColor: Color = .clear
    var lineWidth: CGFloat
    var text: String
    var points: [CGPoint]
    var fontSize: CGFloat = 16
    var fontFamily: String = textSystemFontFamily
    var isBold: Bool = false
    var isItalic: Bool = false
    var isUnderlined: Bool = false
    var textBoxStyle: TextBoxStyle = .plain
    var textThemeOverrides: TextThemeOverrides = []
    var plainTextColor: Color?
    var calloutShape: CalloutShape = .rectangle
    // Keep the text column and its line breaks when a callout is turned back into plain text.
    var wrapsText = false
    /// Callout metrics use the editor's 800-pixel reference width; the tip is normalized.
    var calloutPointerWidth: CGFloat = 24
    var calloutMinimumHeight: CGFloat = 0
    /// The body follows its text's width until the user sets a width; then the text wraps inside it.
    var calloutAutoWidth = false
    var redactionBlurPreset: RedactionBlurPreset = .medium
    var isOpaqueRedaction = false
    var isPixelatedRedaction = false
    var arrow: ArrowShapeOptions = .classic
    var arrowSizeScale: CGFloat = 1
    var startCap: StrokeCap = .round
    var endCap: StrokeCap = .round
    var lineJoin: StrokeJoin = .round
    var strokeAlignment: StrokeAlignment = .center
    /// Arrows and lines only: an outline around the body; a width of 0 draws none.
    var outlineColor: Color = .black
    var outlineWidth: CGFloat = 0
    var pointer = PointerAppearance()
    /// Immutable, already oriented pixels shared across history and render snapshots.
    var imagePixels: CGImage?
    var imageAppearance = ScreenshotImageAppearance()
    var lens = MagnifyLens()
    var spotlight = SpotlightStyle()
    /// The Shape tool's outline; rectangles and circles keep their own tools.
    var shapeKind: ShapeKind = .star
    var shapeParameters = ShapeParameters()
    /// Clockwise rotation in radians around the center of `rect` for tools where `tool.storesRotation`.
    var rotation: CGFloat = 0

    func duplicated(offset: CGPoint) -> Self {
        var copy = self
        copy.id = UUID()
        copy.rect.origin.x += offset.x
        copy.rect.origin.y += offset.y
        copy.points = points.map { CGPoint(x: $0.x + offset.x, y: $0.y + offset.y) }
        return copy
    }

    /// Whether this annotation is drawn through a rotation transform.
    var isRotated: Bool {
        tool.storesRotation && abs(rotation) > 0.0001
    }

    /// The outline a rectangle, circle, or shape annotation draws.
    var drawnShapeKind: ShapeKind? {
        switch tool {
        case .rectangle: return .rectangle
        case .circle: return .ellipse
        case .shape: return shapeKind
        default: return nil
        }
    }

    /// Open shapes use one cap for both ends, kept in `startCap`.
    var usesStartCap: Bool { drawnShapeKind.map { !$0.isClosed } ?? tool.usesStartCap }
    var usesEndCap: Bool { drawnShapeKind == nil && tool.usesEndCap }
    var usesJoin: Bool { drawnShapeKind?.usesJoin ?? tool.usesJoin }
    var usesAlignment: Bool { drawnShapeKind?.isClosed ?? tool.usesAlignment }
    var isFillableShape: Bool { drawnShapeKind?.isClosed ?? false }

    func arrowOutline(start: CGPoint, end: CGPoint, scale: CGFloat = 1) -> ArrowOutline {
        // Build in the arrow's original units so even a thin arrow's minimum head size scales.
        ArrowGeometry.build(start: start, end: end, width: lineWidth / arrowSizeScale, options: arrow,
                            startCap: startCap, join: lineJoin, scale: scale * arrowSizeScale)
    }

    var redactionStrength: RedactionStrength {
        get { isOpaqueRedaction ? .solid : RedactionStrength(blurPreset: redactionBlurPreset) }
        set {
            isOpaqueRedaction = newValue == .solid
            if let preset = newValue.blurPreset {
                redactionBlurPreset = preset
            }
        }
    }
}

enum SpotlightShape: String, CaseIterable, Identifiable {
    case rectangle
    case ellipse

    var id: String { rawValue }

    var label: String {
        switch self {
        case .rectangle: return L10n.text("EditorRectangle")
        case .ellipse: return L10n.text("EditorEllipse")
        }
    }
}

/// A spotlight tints everything outside its opening. The opening is the annotation's `rect`.
struct SpotlightStyle: Equatable {
    static let defaultOpacity: CGFloat = 0.6

    var shape: SpotlightShape = .rectangle
    var tint: Color = .black
    var opacity: CGFloat = SpotlightStyle.defaultOpacity
    /// Tint the whole output canvas, padding and backdrop included, rather than only the image.
    var includesBackground = true

    var tintColor: NSColor {
        (NSColor(tint).usingColorSpace(.sRGB) ?? .black).withAlphaComponent(min(max(opacity, 0), 1))
    }
}

/// Spotlight geometry shared by the preview, the export, and the shared fixture tests.
enum SpotlightGeometry {
    static func openingContains(_ point: CGPoint, opening: CGRect, shape: SpotlightShape) -> Bool {
        let rect = opening.standardized
        guard rect.width > 0, rect.height > 0 else { return false }
        switch shape {
        case .rectangle:
            return rect.contains(point)
        case .ellipse:
            let dx = (point.x - rect.midX) / (rect.width / 2)
            let dy = (point.y - rect.midY) / (rect.height / 2)
            return dx * dx + dy * dy <= 1
        }
    }

    /// Whether a canvas point is tinted. `imageRect` is the visible screenshot inside the canvas;
    /// without the background, only that area is tinted.
    static func isDimmed(_ point: CGPoint, canvas: CGSize, imageRect: CGRect, opening: CGRect,
                         shape: SpotlightShape, includesBackground: Bool) -> Bool {
        guard !openingContains(point, opening: opening, shape: shape) else { return false }
        let area = includesBackground ? CGRect(origin: .zero, size: canvas) : imageRect
        return area.contains(point)
    }

    /// Source-over of `tint` at `opacity` on `source`, each 8-bit channel rounded half up.
    /// Colors are `#RRGGBB`; returns nil for anything else.
    static func blend(source: String, tint: String, opacity: Double) -> String? {
        guard let below = channels(source), let above = channels(tint) else { return nil }
        let alpha = opacity.isFinite ? min(max(opacity, 0), 1) : Double(SpotlightStyle.defaultOpacity)
        var mixed: [Int] = []
        for (lower, upper) in zip(below, above) {
            let value: Double = Double(lower) * (1 - alpha) + Double(upper) * alpha
            let rounded: Double = (value + 0.5 + 1e-9).rounded(.down)
            mixed.append(min(255, Int(rounded)))
        }
        return String(format: "#%02X%02X%02X", mixed[0], mixed[1], mixed[2])
    }

    static func channels(_ hex: String) -> [Int]? {
        guard hex.hasPrefix("#") else { return nil }
        let digits = hex.dropFirst()
        guard digits.count == 6, digits.allSatisfy(\.isHexDigit), let value = Int(digits, radix: 16) else { return nil }
        return [(value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF]
    }

    /// The area plus the opening; filled with the even-odd rule while clipped to `area`, it tints
    /// the area outside the opening.
    static func dimmedPath(area: CGPath, opening: CGRect, shape: SpotlightShape) -> CGPath {
        let path = CGMutablePath()
        path.addPath(area)
        let rect = opening.standardized
        if rect.width > 0, rect.height > 0 {
            switch shape {
            case .rectangle: path.addRect(rect)
            case .ellipse: path.addEllipse(in: rect)
            }
        }
        return path
    }
}

enum CalloutTextLayout {
    static func bodyRect(for annotation: ScreenshotAnnotation, rect: CGRect, scale: CGFloat) -> CGRect {
        annotation.tool == .text ? TextBoxStyle.decoratedRect(for: rect, scale: scale, style: annotation.textBoxStyle) : rect
    }

    static func contentRect(for annotation: ScreenshotAnnotation, body: CGRect, scale: CGFloat) -> CGRect {
        let fraction = annotation.calloutShape.textFraction
        let inset = (annotation.textBoxStyle.padding + annotation.textBoxStyle.borderWidth / 2) * scale
        return body.insetBy(dx: body.width * (1 - fraction) / 2 + inset,
                            dy: body.height * (1 - fraction) / 2 + inset)
    }

    static func attributes(for annotation: ScreenshotAnnotation, imageWidth: CGFloat) -> [NSAttributedString.Key: Any] {
        let size = max(1, annotation.fontSize * imageWidth / 800)
        let base: NSFont
        if annotation.fontFamily == textSystemFontFamily {
            base = NSFont.systemFont(ofSize: size, weight: annotation.isBold ? .bold : .regular)
        } else {
            base = NSFontManager.shared.font(withFamily: annotation.fontFamily, traits: [], weight: annotation.isBold ? 9 : 5, size: size)
                ?? NSFont.systemFont(ofSize: size, weight: annotation.isBold ? .bold : .regular)
        }
        let font = annotation.isItalic ? NSFontManager.shared.convert(base, toHaveTrait: .italicFontMask) : base
        let paragraph = NSMutableParagraphStyle()
        paragraph.alignment = .center
        paragraph.lineBreakMode = .byWordWrapping
        return [
            .font: font,
            .foregroundColor: NSColor(annotation.color),
            .underlineStyle: annotation.isUnderlined ? NSUnderlineStyle.single.rawValue : 0,
            .paragraphStyle: paragraph,
        ]
    }

    /// The body width, in image pixels, that holds the widest line without wrapping. Long text
    /// stops at about 60% of the image width and wraps there.
    static func fittedWidth(_ annotation: ScreenshotAnnotation, imageSize: CGSize) -> CGFloat {
        let scale = imageSize.width / 800
        let style = annotation.textBoxStyle
        let inset = (style.padding + style.borderWidth / 2) * scale
        let fraction = annotation.calloutShape.textFraction
        let textAttributes = attributes(for: annotation, imageWidth: imageSize.width)
        let text = annotation.text as NSString
        func lineWidth(within width: CGFloat) -> CGFloat {
            ceil(text.boundingRect(with: CGSize(width: width, height: .greatestFiniteMagnitude),
                                   options: [.usesLineFragmentOrigin, .usesFontLeading], attributes: textAttributes).width)
        }
        let available = imageSize.width - style.borderWidth * scale
        let maximum = min(available, max(0.6 * imageSize.width, 160))
        var natural = lineWidth(within: .greatestFiniteMagnitude)
        let column = maximum * fraction - 2 * inset
        // Text that wraps at the cap is held by a body no wider than its longest wrapped line.
        if natural > column, column >= 1 { natural = min(natural, lineWidth(within: column)) }
        // One spare pixel keeps the last word from wrapping on rounding.
        return min(max(ceil((natural + 1 + 2 * inset) / fraction), (2 * inset + 1) / fraction), maximum)
    }

    /// Returns the reflowed body, or nil when its text cannot fit the source image.
    /// `bounds` is the normalized area an unrotated body must stay inside: the image by default,
    /// or a larger area when the canvas grows to fit annotations.
    static func reflow(_ annotation: ScreenshotAnnotation, imageSize: CGSize,
                       bounds limit: CGRect = CGRect(x: 0, y: 0, width: 1, height: 1)) -> CGRect? {
        guard imageSize.width > 0, imageSize.height > 0 else { return nil }
        let rect = annotation.rect
        let width = rect.width * imageSize.width
        let inset = (annotation.textBoxStyle.padding + annotation.textBoxStyle.borderWidth / 2) * imageSize.width / 800
        let fraction = annotation.calloutShape.textFraction
        let textWidth = width * fraction - 2 * inset
        guard rect.width > 0, rect.height > 0, textWidth >= 1 else { return nil }
        let bounds = (annotation.text as NSString).boundingRect(
            with: CGSize(width: textWidth, height: .greatestFiniteMagnitude),
            options: [.usesLineFragmentOrigin, .usesFontLeading],
            attributes: attributes(for: annotation, imageWidth: imageSize.width)
        )
        let height = max(annotation.calloutMinimumHeight * imageSize.height, (ceil(bounds.height) + 2 * inset) / fraction)
        guard height.isFinite, bounds.width <= textWidth + 0.5 else { return nil }
        if abs(annotation.rotation) < 0.0001,
           (rect.minX < limit.minX || rect.minY < limit.minY || rect.maxX > limit.maxX
            || rect.minY * imageSize.height + height > limit.maxY * imageSize.height) {
            return nil
        }
        return CGRect(x: rect.minX, y: rect.minY, width: rect.width, height: height / imageSize.height)
    }

    /// Preview and export share the same AppKit line layout and source-pixel raster. With a
    /// cache, an annotation's text is laid out and drawn again only when the raster would differ.
    static func raster(_ annotation: ScreenshotAnnotation, imageSize: CGSize,
                       cache: CalloutRasterCache? = nil) -> (image: CGImage, rect: CGRect)? {
        let body = bodyRect(for: annotation, rect: RotatableAnnotationGeometry.scaledRect(annotation.rect, in: imageSize),
                            scale: imageSize.width / 800)
        let content = contentRect(for: annotation, body: body, scale: imageSize.width / 800)
        guard content.width >= 1, content.height > 0 else { return nil }
        let rendered: CGImage?
        if let cache {
            let key = CalloutRasterCache.Key(annotation, columnWidth: content.width, imageWidth: imageSize.width)
            rendered = cache.image(for: annotation.id, key: key) {
                textImage(annotation, columnWidth: content.width, imageWidth: imageSize.width)
            }
        } else {
            rendered = textImage(annotation, columnWidth: content.width, imageWidth: imageSize.width)
        }
        guard let image = rendered else { return nil }
        let height = CGFloat(image.height)
        return (image, CGRect(x: content.minX, y: content.midY - height / 2, width: CGFloat(image.width), height: height))
    }

    /// The text alone, wrapped to `columnWidth` source pixels and as tall as its lines.
    private static func textImage(_ annotation: ScreenshotAnnotation, columnWidth: CGFloat, imageWidth: CGFloat) -> CGImage? {
        let textAttributes = attributes(for: annotation, imageWidth: imageWidth)
        let text = annotation.text as NSString
        let height = ceil(text.boundingRect(
            with: CGSize(width: columnWidth, height: .greatestFiniteMagnitude),
            options: [.usesLineFragmentOrigin, .usesFontLeading], attributes: textAttributes
        ).height)
        let width = ceil(columnWidth)
        guard width >= 1, height >= 1,
              let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(width), pixelsHigh: Int(height),
                                           bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
                                           isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0),
              let graphics = NSGraphicsContext(bitmapImageRep: bitmap) else { return nil }
        bitmap.size = NSSize(width: width, height: height)
        let context = graphics.cgContext
        context.clear(CGRect(x: 0, y: 0, width: width, height: height))
        context.translateBy(x: 0, y: height)
        context.scaleBy(x: 1, y: -1)
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: true)
        text.draw(with: CGRect(x: 0, y: 0, width: columnWidth, height: height),
                  options: [.usesLineFragmentOrigin, .usesFontLeading], attributes: textAttributes)
        NSGraphicsContext.restoreGraphicsState()
        return bitmap.cgImage
    }
}

/// One text raster per annotation, for the screenshot editor that owns it. A raster depends on
/// the words, their typography and color, the column they wrap in, and the image scale; not on
/// where the annotation sits or how the canvas is zoomed or panned.
final class CalloutRasterCache {
    struct Key: Equatable {
        var text: String
        var fontFamily: String
        var fontSize: CGFloat
        var isBold: Bool
        var isItalic: Bool
        var isUnderlined: Bool
        var color: [CGFloat]
        var columnWidth: CGFloat
        var imageWidth: CGFloat

        init(_ annotation: ScreenshotAnnotation, columnWidth: CGFloat, imageWidth: CGFloat) {
            text = annotation.text
            fontFamily = annotation.fontFamily
            fontSize = annotation.fontSize
            isBold = annotation.isBold
            isItalic = annotation.isItalic
            isUnderlined = annotation.isUnderlined
            // Resolved now, so a color that follows the system appearance is not reused across it.
            let resolved = NSColor(annotation.color).usingColorSpace(.sRGB)
            color = resolved.map { [$0.redComponent, $0.greenComponent, $0.blueComponent, $0.alphaComponent] } ?? []
            // Sizes derived from the zoomed canvas differ in their last bits from one zoom to the next.
            self.columnWidth = (columnWidth * 64).rounded()
            self.imageWidth = (imageWidth * 64).rounded()
        }
    }

    private var entries: [UUID: (key: Key, image: CGImage)] = [:]

    func image(for id: UUID, key: Key, make: () -> CGImage?) -> CGImage? {
        if let entry = entries[id], entry.key == key { return entry.image }
        guard let image = make() else {
            entries[id] = nil
            return nil
        }
        entries[id] = (key: key, image: image)
        return image
    }

    /// Forgets rasters of annotations that are gone.
    func prune(keeping annotations: [ScreenshotAnnotation]) {
        guard !entries.isEmpty else { return }
        let ids = Set(annotations.map(\.id))
        entries = entries.filter { ids.contains($0.key) }
    }
}

/// One slice of the annotation preview: a plain text label, or the annotations drawn between two labels.
struct AnnotationPreviewLayer: Identifiable {
    /// Position in the stack, bottom first.
    let id: Int
    var drawn: [ScreenshotAnnotation] = []
    var label: ScreenshotAnnotation?
}

extension Array where Element == ScreenshotAnnotation {
    /// Splits annotations that are already in draw order into the preview's stack. A plain text
    /// label is its own view, so the annotations before and after it are drawn in separate
    /// layers; that keeps the preview in the order the export draws.
    var previewLayers: [AnnotationPreviewLayer] {
        var layers: [AnnotationPreviewLayer] = []
        var run: [ScreenshotAnnotation] = []
        for annotation in self {
            guard annotation.tool == .text, !annotation.wrapsText else {
                run.append(annotation)
                continue
            }
            if !run.isEmpty {
                layers.append(AnnotationPreviewLayer(id: layers.count, drawn: run))
                run = []
            }
            layers.append(AnnotationPreviewLayer(id: layers.count, label: annotation))
        }
        if !run.isEmpty {
            layers.append(AnnotationPreviewLayer(id: layers.count, drawn: run))
        }
        return layers
    }

    /// The spotlight dims under everything, then lenses sit below other markup. Stronger redactions
    /// occupy later redaction slots, with opaque redactions on top. Preview, export, and hit-testing
    /// share this order.
    var drawOrderIndices: [Int] {
        var order = indices.filter { self[$0].tool == .spotlight }
        order += indices.filter { self[$0].tool == .magnify }
        order += indices.filter { self[$0].tool != .magnify && self[$0].tool != .spotlight && !self[$0].isOpaqueRedaction }
        let redactionSlots = order.indices.filter { self[order[$0]].tool == .blur }
        let redactions = redactionSlots.map { order[$0] }.sorted {
            let lhs = self[$0].redactionBlurPreset.drawingPriority
            let rhs = self[$1].redactionBlurPreset.drawingPriority
            return lhs == rhs ? $0 < $1 : lhs < rhs
        }
        for (slot, index) in zip(redactionSlots, redactions) {
            order[slot] = index
        }
        return order + indices.filter { self[$0].isOpaqueRedaction }
    }
}

typealias LinePoints = (start: CGPoint, end: CGPoint)

// MARK: - Emoji annotations

/// Sizing constants for emoji stickers, expressed relative to the image width.
let emojiDefaultSideRatio: CGFloat = 0.10
let emojiMinimumSidePixels: CGFloat = 16
let emojiMaximumSideRatio: CGFloat = 1.0
/// Fraction of the sticker's square that the emoji glyph's point size occupies.
let emojiGlyphFontRatio: CGFloat = 0.8

/// Geometry helpers for annotations that can rotate around their center.
///
/// All functions take a `size` describing the rendered image (pixels for export and
/// hit-testing, points for the SwiftUI preview). Because both spaces share the image's
/// aspect ratio, the same math produces correct results in either one; normalized rects
/// are converted into that space before any rotation is applied.
enum RotatableAnnotationGeometry {
    static func scaledRect(_ rect: CGRect, in size: CGSize) -> CGRect {
        CGRect(
            x: rect.origin.x * size.width,
            y: rect.origin.y * size.height,
            width: rect.width * size.width,
            height: rect.height * size.height
        )
    }

    static func center(of rect: CGRect, in size: CGSize) -> CGPoint {
        let scaled = scaledRect(rect, in: size)
        return CGPoint(x: scaled.midX, y: scaled.midY)
    }

    /// Rotates `point` clockwise (in a y-down coordinate space) around `center`.
    static func rotate(_ point: CGPoint, around center: CGPoint, by angle: CGFloat) -> CGPoint {
        let dx = point.x - center.x
        let dy = point.y - center.y
        let cosA = cos(angle)
        let sinA = sin(angle)
        return CGPoint(
            x: center.x + dx * cosA - dy * sinA,
            y: center.y + dx * sinA + dy * cosA
        )
    }

    /// Corner positions (top-left, top-right, bottom-left, bottom-right) after rotation.
    static func corners(of rect: CGRect, rotation: CGFloat, in size: CGSize) -> [CGPoint] {
        let scaled = scaledRect(rect, in: size)
        let center = CGPoint(x: scaled.midX, y: scaled.midY)
        return [
            CGPoint(x: scaled.minX, y: scaled.minY),
            CGPoint(x: scaled.maxX, y: scaled.minY),
            CGPoint(x: scaled.minX, y: scaled.maxY),
            CGPoint(x: scaled.maxX, y: scaled.maxY),
        ].map { rotate($0, around: center, by: rotation) }
    }

    /// Distance between the rotated top edge and the rotation handle.
    static func rotationHandleOffset(forScaledHeight height: CGFloat) -> CGFloat {
        max(18, height * 0.3)
    }

    /// Position of the rotation grip, which sits above the sticker's top edge and follows its rotation.
    static func rotationHandle(for rect: CGRect, rotation: CGFloat, in size: CGSize) -> CGPoint {
        let scaled = scaledRect(rect, in: size)
        let center = CGPoint(x: scaled.midX, y: scaled.midY)
        let unrotated = CGPoint(
            x: center.x,
            y: scaled.minY - rotationHandleOffset(forScaledHeight: scaled.height)
        )
        return rotate(unrotated, around: center, by: rotation)
    }

    /// Whether `point` (already in the `size` space) falls inside the rotated rect, grown by `padding`.
    static func contains(_ point: CGPoint, rect: CGRect, rotation: CGFloat, in size: CGSize, padding: CGFloat = 0) -> Bool {
        let scaled = scaledRect(rect, in: size)
        let center = CGPoint(x: scaled.midX, y: scaled.midY)
        let local = rotate(point, around: center, by: -rotation)
        return scaled.insetBy(dx: -padding, dy: -padding).contains(local)
    }

    /// Rotation (clockwise radians, 0 = straight up) of the direction from `center` to `point`.
    static func angle(from center: CGPoint, to point: CGPoint) -> CGFloat {
        atan2(point.x - center.x, -(point.y - center.y))
    }

    /// Normalizes an angle into the `-π...π` range.
    static func normalizedAngle(_ angle: CGFloat) -> CGFloat {
        var result = angle.truncatingRemainder(dividingBy: 2 * .pi)
        if result > .pi { result -= 2 * .pi }
        if result < -.pi { result += 2 * .pi }
        return result
    }

    /// Snaps to the nearest `increment` (e.g. 15°) when `shouldSnap` is true.
    static func snapped(_ angle: CGFloat, to increment: CGFloat, shouldSnap: Bool) -> CGFloat {
        guard shouldSnap, increment > 0 else { return angle }
        return (angle / increment).rounded() * increment
    }
}

enum EmojiAnnotationMath {
    /// Default sticker side length in pixels for an image of `imageSize`.
    static func defaultSidePixels(forImageSize imageSize: CGSize) -> CGFloat {
        clampSidePixels(imageSize.width * emojiDefaultSideRatio, imageSize: imageSize)
    }

    static func sideRange(forImageSize imageSize: CGSize) -> ClosedRange<CGFloat> {
        let maximum = max(emojiMinimumSidePixels, min(imageSize.width, imageSize.height) * emojiMaximumSideRatio)
        return emojiMinimumSidePixels...maximum
    }

    static func clampSidePixels(_ side: CGFloat, imageSize: CGSize) -> CGFloat {
        side.clamped(to: sideRange(forImageSize: imageSize))
    }

    /// Normalized rect for a square sticker of `sidePixels` centered on a normalized point.
    static func normalizedRect(centeredAt center: CGPoint, sidePixels: CGFloat, imageSize: CGSize) -> CGRect {
        guard imageSize.width > 0, imageSize.height > 0 else { return .zero }
        let normW = sidePixels / imageSize.width
        let normH = sidePixels / imageSize.height
        return CGRect(x: center.x - normW / 2, y: center.y - normH / 2, width: normW, height: normH)
    }

    /// Point size of the emoji glyph for a sticker rendered `sideLength` tall.
    static func glyphFontSize(forSide sideLength: CGFloat) -> CGFloat {
        max(1, sideLength * emojiGlyphFontRatio)
    }

    /// Returns the last user-perceived character of `text` if it is an emoji, otherwise nil.
    static func emoji(from text: String) -> String? {
        guard let last = text.last else { return nil }
        let scalars = Array(last.unicodeScalars)
        // Plain digits/symbols report `isEmoji` too, so require emoji presentation unless
        // the cluster carries a variation selector, modifier, or ZWJ sequence.
        let isEmoji = scalars.contains { $0.properties.isEmojiPresentation }
            || (scalars.count > 1 && scalars.contains { $0.properties.isEmoji })
        return isEmoji ? String(last) : nil
    }
}

enum EmojiPalette {
    /// Curated quick picks shown in the inspector, in rows of six grouped by use; the system
    /// picker covers everything else. Keep in step with `EmojiAnnotationMath.Common` on Windows.
    static let common: [String] = [
        "👍", "👎", "👏", "🙌", "🙏", "👀",
        "👉", "👈", "👆", "👇", "👋", "👌",
        "😀", "😊", "😂", "😅", "😍", "😎",
        "🤔", "😬", "😱", "🤯", "😢", "🥳",
        "❤️", "🔥", "⭐", "✨", "💯", "🎉",
        "✅", "❌", "⚠️", "❓", "❗", "🛑",
        "💡", "🚀", "🎯", "📌", "🔍", "💬",
        "📝", "🐛", "🔒", "⏰", "🆕", "🏆",
    ]

    static let defaultEmoji = "😀"
    static let maximumRecent = 12
}

enum RedactionBlurPreset: String, CaseIterable, Identifiable, Sendable {
    case light
    case medium
    case heavy

    var id: Self { self }

    var drawingPriority: Int {
        switch self {
        case .light: return 0
        case .medium: return 1
        case .heavy: return 2
        }
    }

    var label: String {
        switch self {
        case .light: return "Light"
        case .medium: return "Medium"
        case .heavy: return "Heavy"
        }
    }

    /// Size, in image pixels, of the grid that discards detail. It is also the blur's standard
    /// deviation. It follows the display density and grows with tight boxes around large text.
    func cellSize(forRegion regionSize: CGSize, pixelDensity: CGFloat) -> CGFloat {
        let tuning: (base: CGFloat, regionFraction: CGFloat, maximum: CGFloat)
        switch self {
        case .light: tuning = (2, 0.08, 4)
        case .medium: tuning = (5, 0.2, 10)
        case .heavy: tuning = (10, 0.4, 20)
        }
        let density = max(pixelDensity, 1)
        let regionCell = min(tuning.regionFraction * min(regionSize.width, regionSize.height), tuning.maximum * density)
        return max(tuning.base * density, regionCell)
    }
}

/// The levels offered by the Redact tool: three blur levels plus a solid black cover.
enum RedactionStrength: String, Codable, CaseIterable, Identifiable {
    case light
    case medium
    case heavy
    case solid

    var id: Self { self }

    var label: String {
        switch self {
        case .light: return "Light"
        case .medium: return "Medium"
        case .heavy: return "Heavy"
        case .solid: return "Solid"
        }
    }

    var guidance: String {
        switch self {
        case .light: return "Softens detail. Text may stay readable, so don't use it for secrets."
        case .medium: return "Hides normal-sized text. Good for names and everyday details."
        case .heavy: return "Leaves only soft color. Good for large text and private details."
        case .solid: return "Covers the area in black. Use it for passwords, keys, and other secrets."
        }
    }

    var blurPreset: RedactionBlurPreset? {
        switch self {
        case .light: return .light
        case .medium: return .medium
        case .heavy: return .heavy
        case .solid: return nil
        }
    }

    init(blurPreset: RedactionBlurPreset) {
        switch blurPreset {
        case .light: self = .light
        case .medium: self = .medium
        case .heavy: self = .heavy
        }
    }
}

enum ExportBackgroundStyle: String, CaseIterable, Identifiable {
    case transparent
    case solid
    case gradient
    case wallpaper

    var id: Self { self }

    var label: String {
        switch self {
        case .transparent: return "Transparent"
        case .solid: return "Solid"
        case .gradient: return "Gradient"
        case .wallpaper: return "Wallpaper"
        }
    }
}

enum ExportFramePreset: String, Codable, CaseIterable, Identifiable {
    case original
    case square
    case landscapeFourByThree
    case landscapeSixteenByNine
    case portraitThreeByFour
    case portraitNineBySixteen

    var id: Self { self }

    var label: String {
        switch self {
        case .original: return "Original"
        case .square: return "1:1"
        case .landscapeFourByThree: return "4:3"
        case .landscapeSixteenByNine: return "16:9"
        case .portraitThreeByFour: return "3:4"
        case .portraitNineBySixteen: return "9:16"
        }
    }

    var aspectRatio: CGFloat? {
        switch self {
        case .original: return nil
        case .square: return 1
        case .landscapeFourByThree: return 4.0 / 3.0
        case .landscapeSixteenByNine: return 16.0 / 9.0
        case .portraitThreeByFour: return 3.0 / 4.0
        case .portraitNineBySixteen: return 9.0 / 16.0
        }
    }
}

enum ExportHorizontalAlignment: String, Codable, CaseIterable, Identifiable {
    case leading
    case center
    case trailing

    var id: Self { self }

    var label: String {
        switch self {
        case .leading: return "Left"
        case .center: return "Center"
        case .trailing: return "Right"
        }
    }

    var placementFactor: CGFloat {
        switch self {
        case .leading: return 0
        case .center: return 0.5
        case .trailing: return 1
        }
    }
}

enum ExportVerticalAlignment: String, Codable, CaseIterable, Identifiable {
    case top
    case center
    case bottom

    var id: Self { self }

    var label: String {
        switch self {
        case .top: return "Top"
        case .center: return "Center"
        case .bottom: return "Bottom"
        }
    }

    var placementFactor: CGFloat {
        switch self {
        case .top: return 0
        case .center: return 0.5
        case .bottom: return 1
        }
    }
}

/// Room each side of the canvas needs so annotations drawn past the image edges stay visible.
struct AnnotationOverflowInsets: Equatable {
    var top: CGFloat = 0
    var left: CGFloat = 0
    var bottom: CGFloat = 0
    var right: CGFloat = 0

    static let zero = AnnotationOverflowInsets()

    var isZero: Bool { self == .zero }

    func scaled(by factor: CGFloat) -> Self {
        Self(top: top * factor, left: left * factor, bottom: bottom * factor, right: right * factor)
    }

    /// The largest distance, in image pixels, an annotation may reach past any image edge.
    static func maximumPixels(for imageSize: CGSize) -> CGFloat {
        max(imageSize.width, imageSize.height)
    }

    /// Breathing room kept between an overflowing annotation and the canvas edge.
    static func marginPixels(for imageSize: CGSize) -> CGFloat {
        max(8, 0.02 * max(imageSize.width, imageSize.height))
    }

    /// Insets that fit `bounds` (image pixels, top-left origin) around an image of `imageSize`.
    /// Only sides the bounds cross grow, and each is capped at `maximumPixels`.
    static func fitting(_ bounds: CGRect, imageSize: CGSize) -> Self {
        guard !bounds.isNull, !bounds.isInfinite, imageSize.width > 0, imageSize.height > 0 else { return .zero }
        let margin = marginPixels(for: imageSize)
        let cap = maximumPixels(for: imageSize)
        func inset(_ overflow: CGFloat) -> CGFloat {
            guard overflow > 0.5 else { return 0 }
            return min(cap, (overflow + margin).rounded(.up))
        }
        return Self(
            top: inset(-bounds.minY),
            left: inset(-bounds.minX),
            bottom: inset(bounds.maxY - imageSize.height),
            right: inset(bounds.maxX - imageSize.width)
        )
    }
}

struct ExportFrameLayout {
    let frameSize: CGSize
    let imageRect: CGRect

    /// Each side gets the larger of `padding` and its `overflow`, so annotations that already fit
    /// inside the padding do not grow the canvas.
    static func make(
        imageSize: CGSize,
        padding: CGFloat,
        overflow: AnnotationOverflowInsets = .zero,
        preset: ExportFramePreset,
        horizontalAlignment: ExportHorizontalAlignment,
        verticalAlignment: ExportVerticalAlignment,
        snapsToPixels: Bool = false
    ) -> Self {
        let safePadding = max(0, padding)
        let leading = max(safePadding, overflow.left)
        let trailing = max(safePadding, overflow.right)
        let top = max(safePadding, overflow.top)
        let bottom = max(safePadding, overflow.bottom)
        let baseSize = CGSize(
            width: imageSize.width + leading + trailing,
            height: imageSize.height + top + bottom
        )

        var frameSize = baseSize
        if let targetRatio = preset.aspectRatio, baseSize.width > 0, baseSize.height > 0 {
            if baseSize.width / baseSize.height < targetRatio {
                frameSize.width = ceil(baseSize.height * targetRatio)
            } else if baseSize.width / baseSize.height > targetRatio {
                frameSize.height = ceil(baseSize.width / targetRatio)
            }
        }

        var originX = leading + (max(0, frameSize.width - baseSize.width) * horizontalAlignment.placementFactor)
        var originY = top + (max(0, frameSize.height - baseSize.height) * verticalAlignment.placementFactor)

        if snapsToPixels {
            // Snap to whole pixels for bitmap export. Centering the card inside an odd
            // amount of leftover preset space lands its origin on a half pixel, and
            // Core Graphics then anti-aliases the card edge across two columns/rows
            // at 50% alpha. On a transparent background exported as JPEG that edge
            // flattens to a light hairline around the screenshot. The display-space
            // preview path keeps fractional geometry so it scales proportionally.
            frameSize.width = frameSize.width.rounded(.up)
            frameSize.height = frameSize.height.rounded(.up)
            originX = originX.rounded()
                .clamped(to: 0...Swift.max(0, frameSize.width - imageSize.width))
            originY = originY.rounded()
                .clamped(to: 0...Swift.max(0, frameSize.height - imageSize.height))
        }

        return Self(
            frameSize: frameSize,
            imageRect: CGRect(
                x: originX,
                y: originY,
                width: imageSize.width,
                height: imageSize.height
            )
        )
    }
}

private extension CGFloat {
    func clamped(to range: ClosedRange<CGFloat>) -> CGFloat {
        Swift.min(Swift.max(self, range.lowerBound), range.upperBound)
    }
}

/// What Esc does in the editor. Each press takes only the first step that applies.
enum ScreenshotEditorEscapeAction: Equatable {
    case cancelTextAnnotation
    /// Esc in a sidebar text field leaves the field; it never closes the editor.
    case leaveTextField
    case clearCropSelection
    case clearAnnotationSelection
    case close

    static func resolve(
        isEditingTextAnnotation: Bool,
        textFieldHasFocus: Bool,
        hasCropSelection: Bool,
        hasAnnotationSelection: Bool
    ) -> ScreenshotEditorEscapeAction {
        if isEditingTextAnnotation { return .cancelTextAnnotation }
        if textFieldHasFocus { return .leaveTextField }
        if hasCropSelection { return .clearCropSelection }
        if hasAnnotationSelection { return .clearAnnotationSelection }
        return .close
    }
}

/// What the editor has to confirm before it closes.
enum ScreenshotEditorClosePrompt: Equatable {
    case discardChanges
    /// The capture only exists as a temporary file, so closing throws it away.
    case discardUnsavedCapture
    case closeEditor

    enum Trigger {
        case closeCommand
        case closeAll
        case escapeKey
    }

    static func resolve(
        trigger: Trigger,
        confirmOnEscape: Bool,
        hasUnsavedChanges: Bool,
        discardsUnsavedCapture: Bool
    ) -> ScreenshotEditorClosePrompt? {
        switch trigger {
        case .closeCommand:
            return hasUnsavedChanges ? .discardChanges : nil
        case .closeAll:
            if discardsUnsavedCapture { return .discardUnsavedCapture }
            return hasUnsavedChanges ? .discardChanges : nil
        case .escapeKey:
            guard confirmOnEscape else { return nil }
            if discardsUnsavedCapture { return .discardUnsavedCapture }
            return hasUnsavedChanges ? .discardChanges : .closeEditor
        }
    }

    var title: String {
        switch self {
        case .discardChanges: L10n.text("EditorDiscardTitle")
        case .discardUnsavedCapture: L10n.text("EditorDiscardCaptureTitle")
        case .closeEditor: L10n.text("EditorCloseTitle")
        }
    }

    var message: String {
        switch self {
        case .discardChanges:
            L10n.text("EditorDiscardMessage")
        case .discardUnsavedCapture:
            L10n.text("EditorDiscardCaptureMessage")
        case .closeEditor:
            L10n.text("EditorCloseMessage")
        }
    }

    var confirmTitle: String {
        switch self {
        case .discardChanges: L10n.text("EditorDiscardChanges")
        case .discardUnsavedCapture: L10n.text("EditorDiscardCapture")
        case .closeEditor: L10n.text("EditorCloseEditor")
        }
    }

    var isDestructive: Bool {
        self != .closeEditor
    }
}

enum ScreenshotEditorZoomMath {
    static let minimumScale: CGFloat = 0.25
    static let maximumScale: CGFloat = 4
    static let presets: [CGFloat] = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4]

    static func clamp(_ scale: CGFloat, maximumScale: CGFloat = ScreenshotEditorZoomMath.maximumScale) -> CGFloat {
        min(maximumScale, max(minimumScale, scale))
    }

    static func steppedScale(
        from scale: CGFloat,
        direction: Int,
        maximumScale: CGFloat = ScreenshotEditorZoomMath.maximumScale
    ) -> CGFloat {
        let current = clamp(scale, maximumScale: maximumScale)
        if direction > 0 {
            return presets.first(where: { $0 > current + 0.001 }) ?? maximumScale
        }
        return presets.reversed().first(where: { $0 < current - 0.001 }) ?? minimumScale
    }

    static func nativeSizeScale(fitScale: CGFloat, backingScale: CGFloat) -> CGFloat? {
        guard fitScale.isFinite, fitScale > 0, backingScale.isFinite, backingScale > 0 else {
            return nil
        }
        let scale = 1 / (fitScale * backingScale)
        return scale.isFinite && scale > 0 ? scale : nil
    }

    static func focalAdjustedPan(
        _ pan: CGSize,
        oldScale: CGFloat,
        newScale: CGFloat,
        focalPoint: CGPoint,
        viewportSize: CGSize
    ) -> CGSize {
        guard oldScale > 0 else { return pan }
        let ratio = newScale / oldScale
        let focalOffset = CGPoint(
            x: focalPoint.x - viewportSize.width / 2,
            y: focalPoint.y - viewportSize.height / 2
        )
        return CGSize(
            width: focalOffset.x - ((focalOffset.x - pan.width) * ratio),
            height: focalOffset.y - ((focalOffset.y - pan.height) * ratio)
        )
    }

    static func clampedPan(_ pan: CGSize, contentSize: CGSize, viewportSize: CGSize) -> CGSize {
        let maxX = max(0, (contentSize.width - viewportSize.width) / 2)
        let maxY = max(0, (contentSize.height - viewportSize.height) / 2)
        return CGSize(
            width: min(maxX, max(-maxX, pan.width)),
            height: min(maxY, max(-maxY, pan.height))
        )
    }
}

/// Grab points on the crop selection: four corners plus the four edges.
enum CropHandle: CaseIterable {
    case topLeft
    case top
    case topRight
    case left
    case right
    case bottomLeft
    case bottom
    case bottomRight

    var movesLeftEdge: Bool { self == .topLeft || self == .left || self == .bottomLeft }
    var movesRightEdge: Bool { self == .topRight || self == .right || self == .bottomRight }
    var movesTopEdge: Bool { self == .topLeft || self == .top || self == .topRight }
    var movesBottomEdge: Bool { self == .bottomLeft || self == .bottom || self == .bottomRight }

    var isCorner: Bool {
        (movesLeftEdge || movesRightEdge) && (movesTopEdge || movesBottomEdge)
    }
}

/// What a drag that starts at a given point does to the crop selection.
enum CropDragMode: Equatable {
    case create
    case move
    case resize(CropHandle)
}

/// Crop selection geometry. Rects and points are normalized to the image (0...1 on both axes,
/// y-down) unless a parameter says otherwise.
enum ScreenshotEditorCropMath {
    static let fullImage = CGRect(x: 0, y: 0, width: 1, height: 1)
    /// Selections smaller than this on screen are treated as accidental drags.
    static let minimumSelectionDisplayPoints: CGFloat = 4
    /// Half-size of the square hit area around each handle and edge, in screen points.
    static let handleHitRadiusPoints: CGFloat = 8

    static func handlePoint(_ handle: CropHandle, in rect: CGRect) -> CGPoint {
        let x: CGFloat
        if handle.movesLeftEdge {
            x = rect.minX
        } else if handle.movesRightEdge {
            x = rect.maxX
        } else {
            x = rect.midX
        }

        let y: CGFloat
        if handle.movesTopEdge {
            y = rect.minY
        } else if handle.movesBottomEdge {
            y = rect.maxY
        } else {
            y = rect.midY
        }

        return CGPoint(x: x, y: y)
    }

    /// Converts the on-screen handle hit radius into normalized units for an image drawn at `displaySize`.
    static func hitTolerance(forDisplaySize displaySize: CGSize) -> CGSize {
        guard displaySize.width > 0, displaySize.height > 0 else {
            return CGSize(width: 0.02, height: 0.02)
        }
        return CGSize(
            width: handleHitRadiusPoints / displaySize.width,
            height: handleHitRadiusPoints / displaySize.height
        )
    }

    /// Before a selection exists, the image edges resize but the interior starts a new selection.
    static func dragMode(at point: CGPoint, selection pendingSelection: CGRect?, tolerance: CGSize) -> CropDragMode {
        let selection = pendingSelection ?? fullImage
        guard selection.width > 0, selection.height > 0 else { return .create }
        // Leave room to draw even when the image is smaller than two handle hit areas.
        let tolerance = pendingSelection == nil
            ? CGSize(width: min(tolerance.width, 0.25), height: min(tolerance.height, 0.25))
            : tolerance

        let leftDistance = abs(point.x - selection.minX)
        let rightDistance = abs(point.x - selection.maxX)
        let topDistance = abs(point.y - selection.minY)
        let bottomDistance = abs(point.y - selection.maxY)

        // A selection narrower than the tolerance matches both sides; keep the closer one.
        let nearLeft = leftDistance <= tolerance.width && leftDistance <= rightDistance
        let nearRight = rightDistance <= tolerance.width && !nearLeft
        let nearTop = topDistance <= tolerance.height && topDistance <= bottomDistance
        let nearBottom = bottomDistance <= tolerance.height && !nearTop

        if nearTop && nearLeft { return .resize(.topLeft) }
        if nearTop && nearRight { return .resize(.topRight) }
        if nearBottom && nearLeft { return .resize(.bottomLeft) }
        if nearBottom && nearRight { return .resize(.bottomRight) }

        let spansX = point.x >= selection.minX && point.x <= selection.maxX
        let spansY = point.y >= selection.minY && point.y <= selection.maxY
        // In the margin between the initial handles, keep drags free to draw across the image.
        if pendingSelection == nil {
            if !spansX && abs(point.y - selection.midY) > tolerance.height { return .create }
            if !spansY && abs(point.x - selection.midX) > tolerance.width { return .create }
        }
        if nearLeft && spansY { return .resize(.left) }
        if nearRight && spansY { return .resize(.right) }
        if nearTop && spansX { return .resize(.top) }
        if nearBottom && spansX { return .resize(.bottom) }

        return pendingSelection != nil && spansX && spansY ? .move : .create
    }

    /// A new selection dragged from `start` to `end`. `square` keeps it square in image pixels.
    static func created(from start: CGPoint, to end: CGPoint, square: Bool, imageSize: CGSize) -> CGRect {
        let start = clampedToImage(start)
        var end = clampedToImage(end)

        if square, imageSize.width > 0, imageSize.height > 0 {
            let dx = end.x - start.x
            let dy = end.y - start.y
            let availableX = (dx >= 0 ? 1 - start.x : start.x) * imageSize.width
            let availableY = (dy >= 0 ? 1 - start.y : start.y) * imageSize.height
            let side = min(
                max(abs(dx) * imageSize.width, abs(dy) * imageSize.height),
                availableX,
                availableY
            )
            end = CGPoint(
                x: start.x + (dx >= 0 ? side : -side) / imageSize.width,
                y: start.y + (dy >= 0 ? side : -side) / imageSize.height
            )
        }

        return CGRect(
            x: min(start.x, end.x),
            y: min(start.y, end.y),
            width: abs(end.x - start.x),
            height: abs(end.y - start.y)
        )
    }

    /// Moves the selection without resizing it, stopping at the image edges.
    static func moved(_ rect: CGRect, by delta: CGSize) -> CGRect {
        let width = min(1, rect.width)
        let height = min(1, rect.height)
        return CGRect(
            x: min(max(0, rect.minX + delta.width), 1 - width),
            y: min(max(0, rect.minY + delta.height), 1 - height),
            width: width,
            height: height
        )
    }

    /// Moves the edges owned by `handle` to `point`. Dragging past the opposite edge flips the
    /// selection instead of collapsing it. `lockedAspect` (normalized width / height) keeps the
    /// shape for corner handles.
    static func resized(_ rect: CGRect, handle: CropHandle, to point: CGPoint, lockedAspect: CGFloat? = nil) -> CGRect {
        let point = clampedToImage(point)

        if let lockedAspect, lockedAspect > 0, handle.isCorner {
            let anchor = CGPoint(
                x: handle.movesLeftEdge ? rect.maxX : rect.minX,
                y: handle.movesTopEdge ? rect.maxY : rect.minY
            )
            let dx = point.x - anchor.x
            let dy = point.y - anchor.y
            let growsRight = dx == 0 ? handle.movesRightEdge : dx > 0
            let growsDown = dy == 0 ? handle.movesBottomEdge : dy > 0
            let availableWidth = growsRight ? 1 - anchor.x : anchor.x
            let availableHeight = growsDown ? 1 - anchor.y : anchor.y

            var width = max(abs(dx), abs(dy) * lockedAspect)
            width = min(width, availableWidth, availableHeight * lockedAspect)
            let height = width / lockedAspect

            return CGRect(
                x: growsRight ? anchor.x : anchor.x - width,
                y: growsDown ? anchor.y : anchor.y - height,
                width: width,
                height: height
            )
        }

        var left = rect.minX
        var right = rect.maxX
        var top = rect.minY
        var bottom = rect.maxY
        if handle.movesLeftEdge { left = point.x }
        if handle.movesRightEdge { right = point.x }
        if handle.movesTopEdge { top = point.y }
        if handle.movesBottomEdge { bottom = point.y }

        return CGRect(
            x: min(left, right),
            y: min(top, bottom),
            width: abs(right - left),
            height: abs(bottom - top)
        )
    }

    /// Whether the selection is big enough on screen to be a deliberate crop.
    static func isUsableSelection(_ rect: CGRect, displaySize: CGSize) -> Bool {
        rect.width * displaySize.width >= minimumSelectionDisplayPoints
            && rect.height * displaySize.height >= minimumSelectionDisplayPoints
    }

    private static func clampedToImage(_ point: CGPoint) -> CGPoint {
        CGPoint(x: min(1, max(0, point.x)), y: min(1, max(0, point.y)))
    }

    /// Moves and/or grows the selection by whole image pixels, for keyboard and VoiceOver control.
    /// It works on the pixel rect Apply Crop would cut, so each step changes the readout exactly.
    /// Growth keeps the top-left corner in place until the selection reaches an image edge.
    static func adjusted(
        _ rect: CGRect,
        movingBy offset: CGSize = .zero,
        growingBy growth: CGSize = .zero,
        imageSize: CGSize
    ) -> CGRect {
        guard let pixels = pixelRect(for: rect, imageSize: imageSize) else { return rect }

        let width = min(imageSize.width, max(1, pixels.width + growth.width))
        let height = min(imageSize.height, max(1, pixels.height + growth.height))
        let x = min(max(0, pixels.minX + offset.width), imageSize.width - width)
        let y = min(max(0, pixels.minY + offset.height), imageSize.height - height)

        return CGRect(
            x: x / imageSize.width,
            y: y / imageSize.height,
            width: width / imageSize.width,
            height: height / imageSize.height
        )
    }

    /// Normalized edges that sit on a pixel boundary come back a hair off after the round trip
    /// through 0...1; without this, rounding outward would widen such a selection by a pixel.
    private static func snappedToPixelBoundary(_ value: CGFloat) -> CGFloat {
        let nearest = value.rounded()
        return abs(value - nearest) < 0.001 ? nearest : value
    }

    static func pixelRect(for normalizedRect: CGRect, imageSize: CGSize) -> CGRect? {
        guard imageSize.width > 0, imageSize.height > 0 else { return nil }

        let left = snappedToPixelBoundary(max(0, min(imageSize.width, normalizedRect.minX * imageSize.width)))
        let top = snappedToPixelBoundary(max(0, min(imageSize.height, normalizedRect.minY * imageSize.height)))
        let right = snappedToPixelBoundary(max(0, min(imageSize.width, normalizedRect.maxX * imageSize.width)))
        let bottom = snappedToPixelBoundary(max(0, min(imageSize.height, normalizedRect.maxY * imageSize.height)))
        let width = abs(right - left)
        let height = abs(bottom - top)
        guard width > 0, height > 0 else { return nil }

        let rect = CGRect(
            x: min(left, right),
            y: min(top, bottom),
            width: width,
            height: height
        ).integral

        guard rect.width >= 1, rect.height >= 1 else { return nil }
        return rect
    }
}

struct ExportBackgroundPreset: Identifiable {
    let id: String
    let label: String
    let style: ExportBackgroundStyle
    let primary: Color
    let secondary: Color?
}

let solidBackgroundPresets: [ExportBackgroundPreset] = [
    ExportBackgroundPreset(id: "transparent", label: L10n.text("ShotToolsTransparentBackground"), style: .transparent, primary: .clear, secondary: nil),
    ExportBackgroundPreset(id: "white", label: L10n.text("ShotToolsColorWhite"), style: .solid, primary: .white, secondary: nil),
    ExportBackgroundPreset(id: "ink", label: L10n.text("ShotToolsColorInk"), style: .solid, primary: Color(red: 0.08, green: 0.09, blue: 0.10), secondary: nil),
    ExportBackgroundPreset(id: "coral", label: L10n.text("ShotToolsColorCoral"), style: .solid, primary: Color(red: 1.00, green: 0.48, blue: 0.42), secondary: nil),
    ExportBackgroundPreset(id: "lemon", label: L10n.text("ShotToolsColorLemon"), style: .solid, primary: Color(red: 1.00, green: 0.88, blue: 0.25), secondary: nil),
    ExportBackgroundPreset(id: "mint", label: L10n.text("ShotToolsColorMint"), style: .solid, primary: Color(red: 0.41, green: 0.86, blue: 0.62), secondary: nil),
    ExportBackgroundPreset(id: "sky", label: L10n.text("ShotToolsColorSky"), style: .solid, primary: Color(red: 0.34, green: 0.67, blue: 0.96), secondary: nil),
    ExportBackgroundPreset(id: "lilac", label: L10n.text("ShotToolsColorLilac"), style: .solid, primary: Color(red: 0.70, green: 0.58, blue: 0.94), secondary: nil),
    ExportBackgroundPreset(id: "bubblegum", label: L10n.text("ShotToolsColorBubblegum"), style: .solid, primary: Color(red: 1.00, green: 0.42, blue: 0.76), secondary: nil),
    ExportBackgroundPreset(id: "tangerine", label: L10n.text("ShotToolsColorTangerine"), style: .solid, primary: Color(red: 1.00, green: 0.56, blue: 0.16), secondary: nil),
    ExportBackgroundPreset(id: "lagoon", label: L10n.text("ShotToolsColorLagoon"), style: .solid, primary: Color(red: 0.00, green: 0.72, blue: 0.78), secondary: nil),
    ExportBackgroundPreset(id: "plum", label: L10n.text("ShotToolsColorPlum"), style: .solid, primary: Color(red: 0.39, green: 0.18, blue: 0.58), secondary: nil),
]

let gradientBackgroundPresets: [ExportBackgroundPreset] = [
    ExportBackgroundPreset(id: "sunset", label: L10n.text("ShotToolsColorSunset"), style: .gradient, primary: Color(red: 1.00, green: 0.48, blue: 0.37), secondary: Color(red: 1.00, green: 0.86, blue: 0.31)),
    ExportBackgroundPreset(id: "ocean", label: L10n.text("ShotToolsColorOcean"), style: .gradient, primary: Color(red: 0.15, green: 0.53, blue: 0.91), secondary: Color(red: 0.18, green: 0.88, blue: 0.75)),
    ExportBackgroundPreset(id: "candy", label: L10n.text("ShotToolsColorCandy"), style: .gradient, primary: Color(red: 1.00, green: 0.42, blue: 0.68), secondary: Color(red: 0.55, green: 0.78, blue: 1.00)),
    ExportBackgroundPreset(id: "forest", label: L10n.text("ShotToolsColorForest"), style: .gradient, primary: Color(red: 0.16, green: 0.56, blue: 0.35), secondary: Color(red: 0.72, green: 0.88, blue: 0.42)),
    ExportBackgroundPreset(id: "ember", label: L10n.text("ShotToolsColorEmber"), style: .gradient, primary: Color(red: 0.22, green: 0.08, blue: 0.05), secondary: Color(red: 1.00, green: 0.45, blue: 0.16)),
    ExportBackgroundPreset(id: "aurora", label: L10n.text("ShotToolsColorAurora"), style: .gradient, primary: Color(red: 0.28, green: 0.94, blue: 0.72), secondary: Color(red: 0.52, green: 0.42, blue: 1.00)),
    ExportBackgroundPreset(id: "peach", label: L10n.text("ShotToolsColorPeach"), style: .gradient, primary: Color(red: 1.00, green: 0.72, blue: 0.52), secondary: Color(red: 0.98, green: 0.42, blue: 0.54)),
    ExportBackgroundPreset(id: "glacier", label: L10n.text("ShotToolsColorGlacier"), style: .gradient, primary: Color(red: 0.73, green: 0.94, blue: 1.00), secondary: Color(red: 0.42, green: 0.58, blue: 0.96)),
    ExportBackgroundPreset(id: "neon", label: L10n.text("ShotToolsColorNeon"), style: .gradient, primary: Color(red: 0.05, green: 1.00, blue: 0.54), secondary: Color(red: 1.00, green: 0.08, blue: 0.70)),
    ExportBackgroundPreset(id: "mango", label: L10n.text("ShotToolsColorMango"), style: .gradient, primary: Color(red: 1.00, green: 0.78, blue: 0.20), secondary: Color(red: 1.00, green: 0.26, blue: 0.18)),
    ExportBackgroundPreset(id: "midnight", label: L10n.text("ShotToolsColorMidnight"), style: .gradient, primary: Color(red: 0.05, green: 0.07, blue: 0.18), secondary: Color(red: 0.00, green: 0.58, blue: 0.82)),
    ExportBackgroundPreset(id: "prism", label: L10n.text("ShotToolsColorPrism"), style: .gradient, primary: Color(red: 0.98, green: 0.16, blue: 0.38), secondary: Color(red: 0.18, green: 0.86, blue: 0.93)),
]

enum EditorPopover: String, Identifiable {
    case saveOptions

    var id: Self { self }
}

struct AnnotationColorPreset: Identifiable {
    let id: String
    let name: String
    let color: Color
}

let annotationColorPresets: [AnnotationColorPreset] = [
    AnnotationColorPreset(id: "black", name: "Black", color: .black),
    AnnotationColorPreset(id: "white", name: "White", color: .white),
    AnnotationColorPreset(id: "gray", name: "Gray", color: Color(red: 0.55, green: 0.55, blue: 0.57)),
    AnnotationColorPreset(id: "red", name: "Red", color: Color(red: 0.90, green: 0.20, blue: 0.18)),
    AnnotationColorPreset(id: "orange", name: "Orange", color: Color(red: 1.00, green: 0.58, blue: 0.16)),
    AnnotationColorPreset(id: "yellow", name: "Yellow", color: Color(red: 1.00, green: 0.84, blue: 0.20)),
    AnnotationColorPreset(id: "green", name: "Green", color: Color(red: 0.24, green: 0.70, blue: 0.34)),
    AnnotationColorPreset(id: "teal", name: "Teal", color: Color(red: 0.00, green: 0.72, blue: 0.72)),
    AnnotationColorPreset(id: "blue", name: "Blue", color: Color(red: 0.20, green: 0.52, blue: 0.96)),
    AnnotationColorPreset(id: "purple", name: "Purple", color: Color(red: 0.55, green: 0.35, blue: 0.90)),
    AnnotationColorPreset(id: "pink", name: "Pink", color: Color(red: 1.00, green: 0.36, blue: 0.66)),
    AnnotationColorPreset(id: "brown", name: "Brown", color: Color(red: 0.60, green: 0.40, blue: 0.24)),
]

/// Whether two colors are the same in 8 bits of sRGB, which is what a saved color keeps of them.
func annotationColorsEqual(_ lhs: Color, _ rhs: Color) -> Bool {
    // Screenshot styles resolve SwiftUI colors independently of the current appearance.
    // Studio's AppKit hex conversion can round a component to a different byte.
    if ScreenshotLookColor(lhs) == ScreenshotLookColor(rhs) { return true }
    guard let left = NSColor(lhs).usingColorSpace(.sRGB),
          let right = NSColor(rhs).usingColorSpace(.sRGB) else {
        return false
    }

    func bytes(_ color: NSColor) -> [Int] {
        [color.redComponent, color.greenComponent, color.blueComponent, color.alphaComponent]
            .map { Int(($0 * 255).rounded()) }
    }
    return bytes(left) == bytes(right)
}

/// The arrow's shape, which stays in sync with the bend and size sliders.
enum ArrowPreset: String, CaseIterable, Identifiable {
    case classic
    case tapered
    case custom

    var id: Self { self }

    var label: String {
        switch self {
        case .classic: return "Classic"
        case .tapered: return "Tapered"
        case .custom: return "Custom"
        }
    }
}

/// How an arrow is shaped. `bend` is how far the curve's midpoint sits from the chord's midpoint,
/// as a fraction of the chord length; positive bows to the left of travel. The width scales
/// multiply the stroke width at the tail and where the shaft meets the head.
struct ArrowShapeOptions: Codable, Equatable {
    var bend: CGFloat
    var startWidthScale: CGFloat
    var endWidthScale: CGFloat
    var headScale: CGFloat

    static let classic = ArrowShapeOptions(bend: 0, startWidthScale: 1, endWidthScale: 1, headScale: 1)
    static let tapered = ArrowShapeOptions(bend: 0, startWidthScale: 0.25, endWidthScale: 1, headScale: 1.2)

    static let bendRange: ClosedRange<CGFloat> = -1...1
    static let widthScaleRange: ClosedRange<CGFloat> = 0...2
    static let headScaleRange: ClosedRange<CGFloat> = 0.5...3

    /// The preset these options match, or `.custom`.
    var preset: ArrowPreset {
        if matches(.classic) { return .classic }
        if matches(.tapered) { return .tapered }
        return .custom
    }

    private func matches(_ other: ArrowShapeOptions) -> Bool {
        abs(bend - other.bend) < 0.001
            && abs(startWidthScale - other.startWidthScale) < 0.001
            && abs(endWidthScale - other.endWidthScale) < 0.001
            && abs(headScale - other.headScale) < 0.001
    }
}

extension ArrowShapeOptions {
    init(preset: ArrowPreset) {
        switch preset {
        case .tapered: self = .tapered
        case .classic, .custom: self = .classic
        }
    }
}

/// An arrow's single filled outline, plus the curve's control point and bend handle.
struct ArrowOutline {
    var control: CGPoint
    var handle: CGPoint
    var points: [CGPoint]

    /// The outline as a path; fill it with the nonzero rule so a tight bend stays solid.
    var path: CGPath { LineGeometry.path(points) }
}

/// Distance from `point` to the segment from `start` to `end`.
func distanceToSegment(from point: CGPoint, start: CGPoint, end: CGPoint) -> CGFloat {
    let dx = end.x - start.x
    let dy = end.y - start.y
    let lengthSquared = dx * dx + dy * dy
    if lengthSquared <= 0.000001 {
        return hypot(point.x - start.x, point.y - start.y)
    }
    let t = max(0, min(1, ((point.x - start.x) * dx + (point.y - start.y) * dy) / lengthSquared))
    return hypot(point.x - (start.x + t * dx), point.y - (start.y + t * dy))
}

/// Arrow geometry shared by the preview, the export, and the Windows app through
/// `shared/screenshot/fixtures/arrow`. Points are y-down. Widths are in source-image pixels;
/// `scale` is the caller's units per image pixel, so the preview and the export draw the same
/// proportions. The arrow is one outline (tapered shaft, head, and tail cap), so a translucent
/// color fills it evenly.
enum ArrowGeometry {
    /// Shortest head, in image pixels, so thin arrows still read as arrows.
    static let minimumHeadLength: CGFloat = 12
    /// Head length as a multiple of the stroke width.
    static let headLengthPerWidth: CGFloat = 3.5
    /// Half the angle between the head's two wings.
    static let headSpread: CGFloat = .pi / 7
    private static let maximumHeadFraction: CGFloat = 0.45
    private static let shaftEndFraction: CGFloat = 0.8
    private static let shaftSamples = 24
    private static let capSegments = 8
    private static let cornerSegments = 6
    private static let trimIterations = 40

    static func headLength(width: CGFloat) -> CGFloat {
        max(minimumHeadLength, width * headLengthPerWidth)
    }

    /// The point on the curve at its midpoint, where the bend handle sits.
    static func handle(start: CGPoint, end: CGPoint, bend: CGFloat) -> CGPoint {
        let chord = sub(end, start)
        let n = rightNormal(normalize(chord, fallback: CGPoint(x: 1, y: 0)))
        return sub(lerp(start, end, 0.5), mul(n, bend * length(chord)))
    }

    /// The bend that puts the curve's midpoint nearest `handle`.
    static func bend(start: CGPoint, end: CGPoint, handle: CGPoint) -> CGFloat {
        let chord = sub(end, start)
        let chordLength = length(chord)
        guard chordLength >= 0.001 else { return 0 }
        let n = rightNormal(mul(chord, 1 / chordLength))
        let offset = sub(handle, lerp(start, end, 0.5))
        let bend = -(offset.x * n.x + offset.y * n.y) / chordLength
        return min(max(bend, ArrowShapeOptions.bendRange.lowerBound), ArrowShapeOptions.bendRange.upperBound)
    }

    static func control(start: CGPoint, end: CGPoint, bend: CGFloat) -> CGPoint {
        sub(mul(handle(start: start, end: end, bend: bend), 2), lerp(start, end, 0.5))
    }

    static func pointOnCurve(_ start: CGPoint, _ control: CGPoint, _ end: CGPoint, _ t: CGFloat) -> CGPoint {
        let u = 1 - t
        return CGPoint(
            x: u * u * start.x + 2 * u * t * control.x + t * t * end.x,
            y: u * u * start.y + 2 * u * t * control.y + t * t * end.y
        )
    }

    static func build(
        start: CGPoint,
        end: CGPoint,
        width: CGFloat,
        options: ArrowShapeOptions,
        startCap: StrokeCap,
        join: StrokeJoin,
        scale: CGFloat = 1
    ) -> ArrowOutline {
        let chord = sub(end, start)
        let chordLength = length(chord)
        let handle = handle(start: start, end: end, bend: options.bend)
        let control = sub(mul(handle, 2), lerp(start, end, 0.5))
        guard chordLength >= 0.001 else {
            return ArrowOutline(control: control, handle: handle, points: [])
        }
        let u = mul(chord, 1 / chordLength)
        let (p0, c1, c2, p3) = centerline(start: start, end: end, control: control)

        let head = min(options.headScale * headLength(width: width) * scale, maximumHeadFraction * chordLength)
        let tipDirection = normalize(sub(p3, c2), fallback: u)
        let angle = atan2(tipDirection.y, tipDirection.x)
        let wingRight = CGPoint(x: p3.x - head * cos(angle - headSpread), y: p3.y - head * sin(angle - headSpread))
        let wingLeft = CGPoint(x: p3.x - head * cos(angle + headSpread), y: p3.y - head * sin(angle + headSpread))

        // The shaft stops where the curve is as far from the tip as the head's base.
        let baseDistance = head * cos(headSpread)
        var lo: CGFloat = 0
        var hi: CGFloat = 1
        for _ in 0..<trimIterations {
            let m = (lo + hi) / 2
            if length(sub(cubic(p0, c1, c2, p3, m), p3)) > baseDistance {
                lo = m
            } else {
                hi = m
            }
        }
        let trim = (lo + hi) / 2

        let startHalf = width * options.startWidthScale / 2 * scale
        let endHalf = min(width * options.endWidthScale / 2 * scale, shaftEndFraction * head * sin(headSpread))
        let (left, right) = shaftEdges(p0, c1, c2, p3, tEnd: trim, startHalf: startHalf, endHalf: endHalf, fallback: u)

        let size = min(width / 2 * scale, 0.2 * head)
        var points = left
        points += corner(previous: left[left.count - 1], vertex: wingLeft, next: p3, size: size, join: join)
        points += corner(previous: wingLeft, vertex: p3, next: wingRight, size: size, join: join)
        points += corner(previous: p3, vertex: wingRight, next: right[right.count - 1], size: size, join: join)
        points += right.reversed()

        let tailTangent = normalize(cubicTangent(p0, c1, c2, p3, 0), fallback: u)
        points += LineGeometry.cap(around: p0, outward: mul(tailTangent, -1), normal: mul(rightNormal(tailTangent), -1), half: startHalf, cap: startCap)
        return ArrowOutline(control: control, handle: handle, points: points)
    }

    /// The arrow's centerline as a cubic: its bend's quadratic raised to a cubic.
    private static func centerline(start: CGPoint, end: CGPoint, control: CGPoint) -> (CGPoint, CGPoint, CGPoint, CGPoint) {
        (start, add(start, mul(sub(control, start), 2.0 / 3)), add(end, mul(sub(control, end), 2.0 / 3)), end)
    }

    /// The left and right edges of a stroke along a cubic, from t = 0 to `tEnd`, whose half width
    /// runs from `startHalf` to `endHalf`.
    private static func shaftEdges(
        _ p0: CGPoint, _ c1: CGPoint, _ c2: CGPoint, _ p3: CGPoint,
        tEnd: CGFloat, startHalf: CGFloat, endHalf: CGFloat, fallback: CGPoint
    ) -> (left: [CGPoint], right: [CGPoint]) {
        var left: [CGPoint] = []
        var right: [CGPoint] = []
        for i in 0...shaftSamples {
            let f = CGFloat(i) / CGFloat(shaftSamples)
            let t = tEnd * f
            let p = cubic(p0, c1, c2, p3, t)
            let n = rightNormal(normalize(cubicTangent(p0, c1, c2, p3, t), fallback: fallback))
            let half = startHalf + (endHalf - startHalf) * f
            left.append(sub(p, mul(n, half)))
            right.append(add(p, mul(n, half)))
        }
        return (left, right)
    }

    private static func cubic(_ p0: CGPoint, _ c1: CGPoint, _ c2: CGPoint, _ p3: CGPoint, _ t: CGFloat) -> CGPoint {
        let u = 1 - t
        let a = u * u * u
        let b = 3 * u * u * t
        let c = 3 * u * t * t
        let d = t * t * t
        return CGPoint(
            x: a * p0.x + b * c1.x + c * c2.x + d * p3.x,
            y: a * p0.y + b * c1.y + c * c2.y + d * p3.y
        )
    }

    private static func cubicTangent(_ p0: CGPoint, _ c1: CGPoint, _ c2: CGPoint, _ p3: CGPoint, _ t: CGFloat) -> CGPoint {
        let u = 1 - t
        let a = 3 * u * u
        let b = 6 * u * t
        let c = 3 * t * t
        return CGPoint(
            x: a * (c1.x - p0.x) + b * (c2.x - c1.x) + c * (p3.x - c2.x),
            y: a * (c1.y - p0.y) + b * (c2.y - c1.y) + c * (p3.y - c2.y)
        )
    }

    /// Distance from `point` to the arrow's curve, for hit testing.
    static func distance(from point: CGPoint, start: CGPoint, end: CGPoint, bend: CGFloat) -> CGFloat {
        let control = control(start: start, end: end, bend: bend)
        var previous = start
        var best = CGFloat.greatestFiniteMagnitude
        for i in 1...32 {
            let next = pointOnCurve(start, control, end, CGFloat(i) / 32)
            best = min(best, distanceToSegment(from: point, start: previous, end: next))
            previous = next
        }
        return best
    }

    /// Whether `point` is inside a filled outline (nonzero rule) or within `tolerance` of its edge,
    /// so a click anywhere on the drawn shape, its head and its outline selects it.
    static func outlineContains(_ outline: [CGPoint], point: CGPoint, tolerance: CGFloat) -> Bool {
        guard outline.count >= 3 else { return false }
        var winding = 0
        var previous = outline[outline.count - 1]
        for current in outline {
            if distanceToSegment(from: point, start: previous, end: current) <= tolerance {
                return true
            }
            let cross = (current.x - previous.x) * (point.y - previous.y) - (point.x - previous.x) * (current.y - previous.y)
            if previous.y <= point.y {
                if current.y > point.y, cross > 0 { winding += 1 }
            } else if current.y <= point.y, cross < 0 {
                winding -= 1
            }
            previous = current
        }
        return winding != 0
    }

    private static func corner(previous: CGPoint, vertex: CGPoint, next: CGPoint, size: CGFloat, join: StrokeJoin) -> [CGPoint] {
        guard join != .miter, size > 0 else { return [vertex] }
        let toPrevious = sub(previous, vertex)
        let toNext = sub(next, vertex)
        let k = min(size, min(0.45 * length(toPrevious), 0.45 * length(toNext)))
        let a = add(vertex, mul(normalize(toPrevious, fallback: .zero), k))
        let b = add(vertex, mul(normalize(toNext, fallback: .zero), k))
        if join == .bevel {
            return [a, b]
        }
        return (0...cornerSegments).map { pointOnCurve(a, vertex, b, CGFloat($0) / CGFloat(cornerSegments)) }
    }

    /// The unit normal to the right of travel in a y-down space.
    private static func rightNormal(_ direction: CGPoint) -> CGPoint {
        CGPoint(x: -direction.y, y: direction.x)
    }

    private static func normalize(_ v: CGPoint, fallback: CGPoint) -> CGPoint {
        let vectorLength = length(v)
        return vectorLength > 1e-9 ? mul(v, 1 / vectorLength) : fallback
    }

    private static func length(_ v: CGPoint) -> CGFloat {
        (v.x * v.x + v.y * v.y).squareRoot()
    }

    private static func add(_ a: CGPoint, _ b: CGPoint) -> CGPoint { CGPoint(x: a.x + b.x, y: a.y + b.y) }

    private static func sub(_ a: CGPoint, _ b: CGPoint) -> CGPoint { CGPoint(x: a.x - b.x, y: a.y - b.y) }

    private static func mul(_ a: CGPoint, _ k: CGFloat) -> CGPoint { CGPoint(x: a.x * k, y: a.y * k) }

    private static func lerp(_ a: CGPoint, _ b: CGPoint, _ t: CGFloat) -> CGPoint {
        CGPoint(x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t)
    }
}

/// A straight line as one filled outline, shared with Windows through
/// `shared/screenshot/fixtures/line`. Points are y-down; `scale` is the caller's units per image
/// pixel. Filling the outline (rather than stroking the line) lets each end take its own cap and
/// lets the line carry an outline of its own, like an arrow.
enum LineGeometry {
    private static let capSegments = 8

    static func outline(
        start: CGPoint, end: CGPoint, width: CGFloat, startCap: StrokeCap, endCap: StrokeCap,
        scale: CGFloat = 1
    ) -> [CGPoint] {
        let dx = end.x - start.x
        let dy = end.y - start.y
        let length = (dx * dx + dy * dy).squareRoot()
        guard length >= 0.001 else { return [] }
        let u = CGPoint(x: dx * (1 / length), y: dy * (1 / length))
        let n = CGPoint(x: -u.y, y: u.x)
        let half = width / 2 * scale
        var points = [
            CGPoint(x: start.x - n.x * half, y: start.y - n.y * half),
            CGPoint(x: end.x - n.x * half, y: end.y - n.y * half),
        ]
        points += cap(around: end, outward: u, normal: n, half: half, cap: endCap)
        points.append(CGPoint(x: end.x + n.x * half, y: end.y + n.y * half))
        points.append(CGPoint(x: start.x + n.x * half, y: start.y + n.y * half))
        points += cap(around: start, outward: CGPoint(x: -u.x, y: -u.y), normal: CGPoint(x: -n.x, y: -n.y), half: half, cap: startCap)
        return points
    }

    /// Points around one end between the line's two edges, going away along `outward`. `normal`
    /// points from the edge the outline arrives on to the one it leaves by.
    static func cap(around center: CGPoint, outward: CGPoint, normal: CGPoint, half: CGFloat, cap: StrokeCap) -> [CGPoint] {
        switch cap {
        case .round:
            return (1..<capSegments).map { j in
                let theta = CGFloat.pi * CGFloat(j) / CGFloat(capSegments)
                let along = -half * cos(theta)
                let away = half * sin(theta)
                return CGPoint(
                    x: center.x + (normal.x * along + outward.x * away),
                    y: center.y + (normal.y * along + outward.y * away)
                )
            }
        case .square:
            return [
                CGPoint(x: center.x - normal.x * half + outward.x * half, y: center.y - normal.y * half + outward.y * half),
                CGPoint(x: center.x + normal.x * half + outward.x * half, y: center.y + normal.y * half + outward.y * half),
            ]
        case .butt:
            return []
        }
    }

    /// A closed path through `points`; fill it with the nonzero rule.
    static func path(_ points: [CGPoint]) -> CGPath {
        let path = CGMutablePath()
        guard points.count >= 3 else { return path }
        path.addLines(between: points)
        path.closeSubpath()
        return path
    }
}

/// Freehand pen strokes as one filled outline, shared with Windows through
/// `shared/screenshot/fixtures/pen`. A port of perfect-freehand's `getStroke` (MIT, © 2021 Stephen
/// Ruiz Ltd, github.com/steveruizok/perfect-freehand at 176e00f) with fixed options: size = the
/// stroke width, thinning 0.3, smoothing 0.5, streamline 0.5, simulated pressure, linear easing,
/// both ends tapered, and the stroke treated as complete. Lengths use `squareRoot()` rather than
/// `hypot`, and the cap loops keep the source's accumulating steps, so every platform produces the
/// same points. Work in image pixels: the thresholds are in the stroke's own units.
enum PenGeometry {
    private static let thinning: CGFloat = 0.3
    private static let smoothing: CGFloat = 0.5
    private static let streamline: CGFloat = 0.5
    private static let taperPerWidth: CGFloat = 3
    private static let rateOfPressureChange: CGFloat = 0.275
    private static let fixedPi: CGFloat = .pi + 0.0001
    private static let startCapSegments: CGFloat = 13
    private static let cornerCapSegments: CGFloat = 13
    private static let endNoiseThreshold: CGFloat = 3
    private static let minStreamlineT: CGFloat = 0.15
    private static let streamlineTRange: CGFloat = 0.85
    private static let minRadius: CGFloat = 0.01
    private static let defaultFirstPressure: CGFloat = 0.25
    private static let defaultPressure: CGFloat = 0.5

    private struct StrokePoint {
        var point: CGPoint
        var pressure: CGFloat
        var vector: CGPoint
        var distance: CGFloat
        var runningLength: CGFloat
    }

    static func outline(_ input: [CGPoint], width: CGFloat) -> [CGPoint] {
        let size = width
        let points = strokePoints(input, size: size)
        guard !points.isEmpty, size > 0 else { return [] }

        let total = points[points.count - 1].runningLength
        let taperStart = size * taperPerWidth
        let taperEnd = size * taperPerWidth
        let minDistance = pow(size * smoothing, 2)
        var left: [CGPoint] = []
        var right: [CGPoint] = []

        var prevPressure = points[0].pressure
        for curr in points.prefix(10) {
            prevPressure = (prevPressure + simulatePressure(prevPressure, distance: curr.distance, size: size)) / 2
        }

        var radius = strokeRadius(size, pressure: points[points.count - 1].pressure)
        var firstRadius: CGFloat?
        var prevVector = points[0].vector
        var prevLeft = points[0].point
        var prevRight = prevLeft
        var tempLeft = prevLeft
        var tempRight = prevRight
        var prevSharp = false

        for i in points.indices {
            let sp = points[i]
            let p = sp.point
            let vector = sp.vector
            let running = sp.runningLength
            let isLast = i == points.count - 1
            if !isLast && total - running < endNoiseThreshold {
                continue
            }

            let pressure = simulatePressure(prevPressure, distance: sp.distance, size: size)
            radius = strokeRadius(size, pressure: pressure)
            if firstRadius == nil {
                firstRadius = radius
            }

            var startStrength: CGFloat = 1
            if running < taperStart {
                let x = running / taperStart
                startStrength = x * (2 - x)
            }
            var endStrength: CGFloat = 1
            if total - running < taperEnd {
                let x = (total - running) / taperEnd
                endStrength = (x - 1) * (x - 1) * (x - 1) + 1
            }
            radius = max(minRadius, radius * min(startStrength, endStrength))

            let nextVector = (!isLast ? points[i + 1] : sp).vector
            let nextDpr = !isLast ? dpr(vector, nextVector) : 1.0
            let prevDpr = dpr(vector, prevVector)
            let isSharp = prevDpr < 0 && !prevSharp
            let isNextSharp = nextDpr < 0

            if isSharp || isNextSharp {
                let offset = mul(per(prevVector), radius)
                let step = 1 / cornerCapSegments
                var t: CGFloat = 0
                while t <= 1 {
                    tempLeft = rotate(sub(p, offset), around: p, by: fixedPi * t)
                    left.append(tempLeft)
                    tempRight = rotate(add(p, offset), around: p, by: fixedPi * -t)
                    right.append(tempRight)
                    t += step
                }
                prevLeft = tempLeft
                prevRight = tempRight
                if isNextSharp {
                    prevSharp = true
                }
                continue
            }

            prevSharp = false
            if isLast {
                let offset = mul(per(vector), radius)
                left.append(sub(p, offset))
                right.append(add(p, offset))
                continue
            }

            let offset = mul(per(lerp(nextVector, vector, nextDpr)), radius)
            tempLeft = sub(p, offset)
            if i <= 1 || dist2(prevLeft, tempLeft) > minDistance {
                left.append(tempLeft)
                prevLeft = tempLeft
            }
            tempRight = add(p, offset)
            if i <= 1 || dist2(prevRight, tempRight) > minDistance {
                right.append(tempRight)
                prevRight = tempRight
            }
            prevPressure = pressure
            prevVector = vector
        }

        let first = points[0].point
        if points.count == 1 {
            // A dot: the stroke is complete, so even a tapered one draws a circle.
            let start = add(first, mul(unit(per(sub(first, add(first, CGPoint(x: 1, y: 1))))), -(firstRadius ?? radius)))
            var dot: [CGPoint] = []
            let step = 1 / startCapSegments
            var t = step
            while t <= 1 {
                dot.append(rotate(start, around: first, by: fixedPi * 2 * t))
                t += step
            }
            return dot
        }

        // Both ends taper, so there is no start cap and the end is the last point.
        return left + [points[points.count - 1].point] + right.reversed()
    }

    /// A smooth closed path through the outline: quadratic curves through each pair of points'
    /// midpoints, as perfect-freehand recommends, so the edge does not look faceted.
    static func smoothPath(_ outline: [CGPoint]) -> CGPath {
        let path = CGMutablePath()
        guard outline.count >= 3 else { return path }
        path.move(to: outline[0])
        for i in outline.indices {
            let point = outline[i]
            let next = outline[(i + 1) % outline.count]
            path.addQuadCurve(to: lerp(point, next, 0.5), control: point)
        }
        path.closeSubpath()
        return path
    }

    private static func strokePoints(_ input: [CGPoint], size: CGFloat) -> [StrokePoint] {
        guard !input.isEmpty else { return [] }
        let t = minStreamlineT + (1 - streamline) * streamlineTRange
        var pts = input
        if pts.count == 2 {
            let last = pts[1]
            pts = [pts[0]] + (1..<5).map { lerp(pts[0], last, CGFloat($0) / 4) }
        }
        if pts.count == 1 {
            pts.append(add(pts[0], CGPoint(x: 1, y: 1)))
        }

        var result = [StrokePoint(point: pts[0], pressure: defaultFirstPressure, vector: CGPoint(x: 1, y: 1), distance: 0, runningLength: 0)]
        var prev = result[0]
        var reachedMinimum = false
        var running: CGFloat = 0
        let lastIndex = pts.count - 1
        for i in 1..<pts.count {
            let p = i == lastIndex ? pts[i] : lerp(prev.point, pts[i], t)
            if p.x == prev.point.x && p.y == prev.point.y {
                continue
            }
            let distance = length(sub(p, prev.point))
            running += distance
            if i < lastIndex && !reachedMinimum {
                if running < size {
                    continue
                }
                reachedMinimum = true
            }
            prev = StrokePoint(point: p, pressure: defaultPressure, vector: unit(sub(prev.point, p)), distance: distance, runningLength: running)
            result.append(prev)
        }
        result[0].vector = result.count > 1 ? result[1].vector : .zero
        return result
    }

    private static func simulatePressure(_ prev: CGFloat, distance: CGFloat, size: CGFloat) -> CGFloat {
        let sp = min(1, distance / size)
        let rp = min(1, 1 - sp)
        return min(1, prev + (rp - prev) * (sp * rateOfPressureChange))
    }

    private static func strokeRadius(_ size: CGFloat, pressure: CGFloat) -> CGFloat {
        size * (0.5 - thinning * (0.5 - pressure))
    }

    private static func rotate(_ a: CGPoint, around c: CGPoint, by r: CGFloat) -> CGPoint {
        let s = sin(r)
        let co = cos(r)
        let px = a.x - c.x
        let py = a.y - c.y
        return CGPoint(x: px * co - py * s + c.x, y: px * s + py * co + c.y)
    }

    private static func length(_ a: CGPoint) -> CGFloat { (a.x * a.x + a.y * a.y).squareRoot() }

    private static func unit(_ a: CGPoint) -> CGPoint {
        let n = length(a)
        return CGPoint(x: a.x / n, y: a.y / n)
    }

    private static func per(_ a: CGPoint) -> CGPoint { CGPoint(x: a.y, y: -a.x) }

    private static func dpr(_ a: CGPoint, _ b: CGPoint) -> CGFloat { a.x * b.x + a.y * b.y }

    private static func dist2(_ a: CGPoint, _ b: CGPoint) -> CGFloat {
        let dx = a.x - b.x
        let dy = a.y - b.y
        return dx * dx + dy * dy
    }

    private static func lerp(_ a: CGPoint, _ b: CGPoint, _ t: CGFloat) -> CGPoint {
        CGPoint(x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t)
    }

    private static func add(_ a: CGPoint, _ b: CGPoint) -> CGPoint { CGPoint(x: a.x + b.x, y: a.y + b.y) }

    private static func sub(_ a: CGPoint, _ b: CGPoint) -> CGPoint { CGPoint(x: a.x - b.x, y: a.y - b.y) }

    private static func mul(_ a: CGPoint, _ k: CGFloat) -> CGPoint { CGPoint(x: a.x * k, y: a.y * k) }
}

/// Stroke widths are stored in source-image pixels, the unit the Windows editor and the shared
/// fixtures use.
enum AnnotationStrokeMath {
    static let widthRange: ClosedRange<CGFloat> = 1...40

    /// The starting width for an image. Before widths were stored in image pixels the default was
    /// 4 at a 900-pixel-wide reference, so this keeps that look on large captures.
    static func defaultWidth(forImagePixelWidth width: CGFloat) -> CGFloat {
        let scaled = (4 * max(1, width / 900)).rounded()
        return min(max(scaled, widthRange.lowerBound), widthRange.upperBound)
    }
}

enum AnnotationColorOpacity {
    static let percentRange: ClosedRange<CGFloat> = 0...100

    static func percent(for color: Color) -> CGFloat {
        guard let resolved = NSColor(color).usingColorSpace(.sRGB) else { return 100 }
        return (resolved.alphaComponent * 100).rounded().clamped(to: percentRange)
    }

    static func applying(
        _ percent: CGFloat,
        to color: Color,
        fallback: Color? = nil
    ) -> Color {
        var resolved = NSColor(color).usingColorSpace(.sRGB) ?? .black
        if resolved.alphaComponent < 0.001,
           resolved.redComponent < 0.001,
           resolved.greenComponent < 0.001,
           resolved.blueComponent < 0.001,
           let fallback {
            resolved = NSColor(fallback).usingColorSpace(.sRGB) ?? resolved
        }
        let alpha = percent.clamped(to: percentRange) / 100
        return Color(nsColor: resolved.withAlphaComponent(alpha))
    }
}
