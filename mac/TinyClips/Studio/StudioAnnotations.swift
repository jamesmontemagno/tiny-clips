import CoreGraphics
import Foundation

// MARK: - Model

enum StudioAnnotationAttach: String, StudioStringEnum {
    case screen
    case frame

    static let defaultValue: StudioAnnotationAttach = .screen
}

enum StrokeGradient: String, Codable, CaseIterable, Sendable {
    case lagoon, berry, sunrise

    var stops: (start: String, end: String) {
        switch self {
        case .lagoon: return ("#3547D4", "#007968")
        case .berry: return ("#6027B9", "#C51D63")
        case .sunrise: return ("#FF896E", "#FFDF54")
        }
    }

    var paint: MarkGradient { MarkGradient(start: stops.start, end: stops.end) }

    var studioStyle: StudioAnnotationStyle {
        switch self {
        case .lagoon: return .lagoon
        case .berry: return .berry
        case .sunrise: return .sunrise
        }
    }
}

/// No angle follows the mark's geometry (diagonal, or tail to tip).
struct MarkGradient: Codable, Equatable, Sendable {
    var start: String
    var end: String
    var angle: Double?

    static let lagoon = StrokeGradient.lagoon.paint
    static let berry = StrokeGradient.berry.paint
    static let sunrise = StrokeGradient.sunrise.paint

    var preset: StrokeGradient? { StrokeGradient.allCases.first { $0.paint == self } }
    var custom: Self? { preset == nil ? self : nil }
    var cacheKey: String { "\(start):\(end):\(angle.map { String($0) } ?? "auto")" }
}

extension MarkGradient {
    init(from decoder: Decoder) throws {
        let fields = try decoder.container(keyedBy: CodingKeys.self)
        let first = try fields.decode(String.self, forKey: .start)
        let last = try fields.decode(String.self, forKey: .end)
        angle = try fields.decodeIfPresent(Double.self, forKey: .angle)
        guard let a = StudioAnnotationGeometry.customColor(first), let b = StudioAnnotationGeometry.customColor(last),
              angle.map({ (0...360).contains($0) }) ?? true else {
            throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath, debugDescription: "Invalid mark gradient."))
        }
        start = a
        end = b
    }
}

enum StudioAnnotationStyle: String, StudioStringEnum, CaseIterable {
    case red
    case blue
    case yellow
    case white
    case dark
    case lagoon
    case berry
    case sunrise
    case sticker
    case neon

    var gradientEnd: String? {
        StrokeGradient(rawValue: rawValue)?.stops.end
    }

    var outline: String? {
        switch self {
        case .sticker: return "#FFFFFF"
        case .neon: return "#192441"
        default: return nil
        }
    }

    static let defaultValue: StudioAnnotationStyle = .red
}

enum StudioAnnotationSize: String, StudioStringEnum {
    case small
    case medium
    case large

    static let defaultValue: StudioAnnotationSize = .medium
}

/// How a redaction hides what is under it.
enum StudioRedactStyle: String, StudioStringEnum {
    case blur
    case pixelate
    case solid

    static let defaultValue: StudioRedactStyle = .blur
}

/// How strongly a blur or a pixelate redaction hides.
enum StudioRedactLevel: String, StudioStringEnum {
    case light
    case medium
    case heavy

    static let defaultValue: StudioRedactLevel = .medium
}

/// The opening of a spotlight, which stays clear while everything around it is tinted.
enum StudioSpotlightShape: String, StudioStringEnum {
    case rectangle
    case ellipse

    static let defaultValue: StudioSpotlightShape = .rectangle
}

/// The kinds of annotation this version draws. Any other is kept in the project and not drawn.
enum StudioAnnotationKind {
    static let arrow = "arrow"
    static let callout = "callout"
    static let text = "text"
    static let rectangle = "rectangle"
    static let ellipse = "ellipse"
    static let redact = "redact"
    static let emoji = "emoji"
    static let image = "image"
    /// A muted video file, played on the edited clock of its clip (section 6.10).
    static let video = "video"
    /// An arrow without a head.
    static let line = "line"
    /// A mouse cursor, held by its hotspot.
    static let pointer = "pointer"

    static let magnify = "magnify"
    /// Tints everything outside an area, leaving the area clear (section 6.10).
    static let spotlight = "spotlight"
    static let star = "star"
    static let triangle = "triangle"
    static let diamond = "diamond"
    static let polygon = "polygon"
    static let heart = "heart"
    static let checkmark = "checkmark"
    static let xmark = "xmark"
    /// Every outline kind, in the order the add menu lists them.
    static let shapes: [String] = [rectangle, ellipse, star, triangle, diamond, polygon, heart, checkmark, xmark]
    static let known: [String] = [arrow, callout, text, rectangle, ellipse, redact, emoji, magnify, image,
                                  star, triangle, diamond, polygon, heart, checkmark, xmark, line, pointer, video, spotlight]

    static func isKnown(_ kind: String) -> Bool { known.contains(kind) }

    /// A kind whose far end is `offsetX` and `offsetY` from where it is held: an arrow, a line or a callout.
    static func hasOffset(_ kind: String) -> Bool { kind == arrow || kind == line || kind == callout }

    /// An arrow or a line: a stroke from one end to the other.
    static func isStroke(_ kind: String) -> Bool { kind == arrow || kind == line }

    /// A shape or a redaction: a kind that covers an area instead of pointing at a place.
    static func isArea(_ kind: String) -> Bool { isShape(kind) || kind == redact || isMedia(kind) || kind == spotlight }

    /// An image or a video: a project-owned file drawn in its area (section 6.10).
    static func isMedia(_ kind: String) -> Bool { kind == image || kind == video }

    /// A rectangle, an ellipse, or another outline such as a star: an area drawn as an outline.
    static func isShape(_ kind: String) -> Bool { shapes.contains(kind) }

    /// The outline a shape kind draws, shared with the screenshot editor.
    static func shapeKind(_ kind: String) -> ShapeKind? { isShape(kind) ? ShapeKind(rawValue: kind) : nil }

    /// Checkmarks and X marks are open strokes and are never filled.
    static func isFillable(_ kind: String) -> Bool { shapeKind(kind)?.isClosed ?? false }
}

/// The choices of the inspector's "Callout style", as the screenshot editor lists them: a text box
/// with no pointer, or a callout of one of its shapes.
enum StudioCalloutStyle: CaseIterable, Identifiable, Equatable, Sendable {
    case plain
    case rectangle
    case oval
    case thought

    var id: Self { self }

    init(kind: String, shape: CalloutShape) {
        guard kind == StudioAnnotationKind.callout else {
            self = .plain
            return
        }
        switch shape {
        case .rectangle: self = .rectangle
        case .oval: self = .oval
        case .thought: self = .thought
        }
    }

    /// The kind of annotation the choice makes: a text box for none, and a callout for the others.
    var kind: String { self == .plain ? StudioAnnotationKind.text : StudioAnnotationKind.callout }

    var shape: CalloutShape {
        switch self {
        case .plain, .rectangle: return .rectangle
        case .oval: return .oval
        case .thought: return .thought
        }
    }

    var label: String {
        switch self {
        case .plain: return "None"
        case .rectangle: return "Rectangle"
        case .oval: return "Oval"
        case .thought: return "Thought"
        }
    }
}

/// Timed markup or a magnifying lens over a clip's picture.
struct StudioAnnotation: Codable, Equatable, Sendable {
    var id: String
    /// Text and not an enumeration, so that a kind from a later version stays what it is through
    /// a save and is not drawn as another.
    var kind: String
    var attach: StudioAnnotationAttach
    var start: Double
    var end: Double
    var x: Double
    var y: Double
    var offsetX: Double
    var offsetY: Double
    var text: String
    var style: StudioAnnotationStyle
    var size: StudioAnnotationSize
    var strokeGradient: MarkGradient?
    var fillGradient: MarkGradient?
    /// `#RRGGBB` in place of the style's colors. Anything else leaves the style's.
    var fill: String
    var textColor: String
    /// A text box's fill opacity, 0 to 1; its text stays opaque. Nil is opaque and is not written.
    var fillOpacity: Double?
    /// What `size` is multiplied by.
    var scale: Double
    var rotation: Double
    var arrowBend: Double = 0

    var hasGradientStroke: Bool { StudioAnnotationKind.isStroke(kind) || StudioAnnotationKind.isShape(kind) }

    var inkGradient: MarkGradient? {
        guard hasGradientStroke else { return nil }
        if let strokeGradient { return strokeGradient }
        guard StudioAnnotationGeometry.customColor(fill) == nil else { return nil }
        return StrokeGradient(rawValue: style.rawValue)?.paint
    }

    var resolvedArrowBend: Double {
        kind == StudioAnnotationKind.arrow ? StudioCanvasMath.clamped(arrowBend, -1, 1) : 0
    }
    /// The size of an area, normalized like `x` and `y`.
    var width: Double
    var height: Double
    /// A rectangle's corner radius, in canvas short sides.
    var cornerRadius: Double
    /// `#RRGGBB` fills the inside of a rectangle or an ellipse. Anything else leaves it empty.
    var shapeFill: String
    var shapeFillOpacity: Double
    var redactStyle: StudioRedactStyle
    var redactLevel: StudioRedactLevel
    /// A soft drop shadow under an emoji.
    var shadow: Bool
    var zoom: Double?
    var diameter: Double?
    var glassOptics: Bool?
    var mediaSourceId: String?
    var mediaOpacity: Double
    /// A video's first second to play. Zero is not written.
    var mediaStart: Double
    /// Whether a video plays again from `mediaStart` when it ends, rather than holding its last frame.
    var mediaLoop: Bool
    /// A star's points and the depth of its notches, and a polygon's sides. Nil uses the defaults.
    var starPoints: Double?
    var starInnerRatio: Double?
    var polygonSides: Double?
    /// How a pointer looks. Anything but hand or text reads as an arrow, which is not written.
    var pointerStyle: PointerAnnotationStyle
    /// A callout's outline. Anything but oval or thought reads as a rectangle, which is not written,
    /// and only a callout has one.
    var calloutShape: CalloutShape
    /// Seconds it fades in over from its start and out over to its end (section 6.10). Drawn
    /// clamped to 0...3; 0, a negative number, or anything but a number is no fade and is not
    /// written. A redaction keeps them but never fades.
    var fadeIn: Double
    var fadeOut: Double
    /// A spotlight's opening, tint, how strongly it tints, and whether the tint reaches past the
    /// screen and camera onto the background. Each is not written at its default.
    var spotlightShape: StudioSpotlightShape = .rectangle
    var spotlightColor: String = StudioAnnotation.defaultSpotlightColor
    var spotlightOpacity: Double = StudioAnnotation.defaultSpotlightOpacity
    var spotlightIncludeBackground = true
    var extra: [String: StudioJSONValue]

    var lens: MagnifyLens {
        let defaults = MagnifyLens()
        let factor = zoom.map { CGFloat($0) } ?? defaults.zoom
        return MagnifyLens(zoom: min(MagnifyLens.zoomRange.upperBound, max(MagnifyLens.zoomRange.lowerBound, factor)),
                           glassOptics: glassOptics ?? defaults.glassOptics)
    }

    static let minimumLensDiameter = Double(MagnifyLens.sizeRange.lowerBound) / 100
    var lensDiameter: Double {
        StudioCanvasMath.clamped(diameter ?? Double(MagnifyLens.defaultSizePercent) / 100, Self.minimumLensDiameter, 1)
    }

    static let defaultWidth = 0.2
    static let defaultHeight = 0.15
    static let defaultShapeFillOpacity = 0.35
    static let defaultSpotlightColor = "#000000"
    static let defaultSpotlightOpacity = 0.6

    /// Gives a new annotation the colors `canvas.markDefaults` sets for its kind, and a callout its
    /// shape. Redactions, emoji and lenses have none, and what is not set stays as the annotation
    /// was made. A line with no color of its own takes the arrow's. Every kind but a redaction,
    /// which never fades, takes the default fades.
    mutating func applyMarkDefaults(_ defaults: StudioMarkDefaults) {
        if kind != StudioAnnotationKind.redact {
            if let seconds = StudioMarkDefaults.clampedFade(defaults.fadeIn) { fadeIn = seconds }
            if let seconds = StudioMarkDefaults.clampedFade(defaults.fadeOut) { fadeOut = seconds }
        }
        switch kind {
        case StudioAnnotationKind.arrow, StudioAnnotationKind.line:
            let ink = kind == StudioAnnotationKind.line && (defaults.line.fill != nil || defaults.line.style != nil || defaults.line.strokeGradient != nil)
                ? defaults.line : defaults.arrow
            applyInk(fill: ink.fill, style: ink.style, gradient: ink.strokeGradient)
        case StudioAnnotationKind.pointer:
            if let color = defaults.pointer.fill { fill = color }
            if let opacity = defaults.pointer.fillOpacity { fillOpacity = opacity }
        case StudioAnnotationKind.callout:
            if let color = defaults.callout.fill { fill = color }
            if let color = defaults.callout.textColor { textColor = color }
            if let shape = defaults.callout.calloutShape { calloutShape = shape }
        case StudioAnnotationKind.text:
            if let color = defaults.text.fill { fill = color }
            if let color = defaults.text.textColor { textColor = color }
            if let opacity = defaults.text.fillOpacity { fillOpacity = opacity }
        case StudioAnnotationKind.checkmark, StudioAnnotationKind.xmark:
            applyInk(fill: defaults.shape.fill, style: defaults.shape.style, gradient: defaults.shape.strokeGradient)
        case _ where StudioAnnotationKind.isShape(kind):
            applyInk(fill: defaults.shape.fill, style: defaults.shape.style, gradient: defaults.shape.strokeGradient)
            if let color = defaults.shape.shapeFill { shapeFill = color }
            fillGradient = defaults.shape.fillGradient
            if let opacity = defaults.shape.shapeFillOpacity { shapeFillOpacity = opacity }
        default:
            break
        }
    }

    private mutating func applyInk(fill: String?, style: StrokeGradient?, gradient: MarkGradient?) {
        strokeGradient = gradient
        if let fill {
            self.fill = fill
        } else if let style {
            self.fill = ""
            self.style = style.studioStyle
        }
    }

    /// `fillOpacity` as it is drawn: clamped, and 1 for every kind but text, a pointer and a line.
    var resolvedFillOpacity: Double {
        guard kind == StudioAnnotationKind.text || kind == StudioAnnotationKind.pointer || kind == StudioAnnotationKind.line,
              let fillOpacity, fillOpacity.isFinite else { return 1 }
        return StudioCanvasMath.clamped(fillOpacity, 0, 1)
    }

    init(
        id: String = "",
        kind: String = StudioAnnotationKind.arrow,
        attach: StudioAnnotationAttach = .screen,
        start: Double = 0,
        end: Double = 0,
        x: Double = 0.5,
        y: Double = 0.5,
        offsetX: Double = -0.12,
        offsetY: Double = 0.12,
        text: String = "",
        style: StudioAnnotationStyle = .red,
        size: StudioAnnotationSize = .medium,
        fill: String = "",
        textColor: String = "",
        fillOpacity: Double? = nil,
        scale: Double = 1,
        rotation: Double = 0,
        width: Double = StudioAnnotation.defaultWidth,
        height: Double = StudioAnnotation.defaultHeight,
        cornerRadius: Double = 0,
        shapeFill: String = "",
        shapeFillOpacity: Double = StudioAnnotation.defaultShapeFillOpacity,
        redactStyle: StudioRedactStyle = .blur,
        redactLevel: StudioRedactLevel = .medium,
        shadow: Bool = false,
        zoom: Double? = nil,
        diameter: Double? = nil,
        glassOptics: Bool? = nil,
        mediaSourceId: String? = nil,
        mediaOpacity: Double = 1,
        mediaStart: Double = 0,
        mediaLoop: Bool = false,
        starPoints: Double? = nil,
        starInnerRatio: Double? = nil,
        polygonSides: Double? = nil,
        pointerStyle: PointerAnnotationStyle = .arrow,
        calloutShape: CalloutShape = .rectangle,
        fadeIn: Double = 0,
        fadeOut: Double = 0,
        spotlightShape: StudioSpotlightShape = .rectangle,
        spotlightColor: String = StudioAnnotation.defaultSpotlightColor,
        spotlightOpacity: Double = StudioAnnotation.defaultSpotlightOpacity,
        spotlightIncludeBackground: Bool = true,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.id = id
        self.kind = kind
        self.attach = attach
        self.start = start
        self.end = end
        self.x = x
        self.y = y
        self.offsetX = offsetX
        self.offsetY = offsetY
        self.text = text
        self.style = style
        self.size = size
        self.fill = fill
        self.textColor = textColor
        self.fillOpacity = fillOpacity
        self.scale = scale
        self.rotation = rotation
        self.width = width
        self.height = height
        self.cornerRadius = cornerRadius
        self.shapeFill = shapeFill
        self.shapeFillOpacity = shapeFillOpacity
        self.redactStyle = redactStyle
        self.redactLevel = redactLevel
        self.shadow = shadow
        self.zoom = zoom
        self.diameter = diameter
        self.glassOptics = glassOptics
        self.mediaSourceId = mediaSourceId
        self.mediaOpacity = mediaOpacity
        self.mediaStart = mediaStart
        self.mediaLoop = mediaLoop
        self.starPoints = starPoints
        self.starInnerRatio = starInnerRatio
        self.polygonSides = polygonSides
        self.pointerStyle = pointerStyle
        self.calloutShape = calloutShape
        self.fadeIn = fadeIn
        self.fadeOut = fadeOut
        self.spotlightShape = spotlightShape
        self.spotlightColor = spotlightColor
        self.spotlightOpacity = spotlightOpacity
        self.spotlightIncludeBackground = spotlightIncludeBackground
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decodeString("id", default: "")
        kind = try container.decodeString("kind", default: StudioAnnotationKind.arrow)
        attach = try container.decodeEnum("attach", default: .screen)
        start = try container.decodeDouble("start", default: 0)
        end = try container.decodeDouble("end", default: 0)
        x = try container.decodeDouble("x", default: 0.5)
        y = try container.decodeDouble("y", default: 0.5)
        offsetX = try container.decodeDouble("offsetX", default: -0.12)
        offsetY = try container.decodeDouble("offsetY", default: 0.12)
        text = try container.decodeString("text", default: "")
        style = try container.decodeEnum("style", default: .red)
        size = try container.decodeEnum("size", default: .medium)
        fill = try container.decodeString("fill", default: "")
        textColor = try container.decodeString("textColor", default: "")
        fillOpacity = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("fillOpacity"))
        scale = try container.decodeDouble("scale", default: 1)
        rotation = try container.decodeDouble("rotation", default: 0)
        arrowBend = try container.decodeDouble("arrowBend", default: 0)
        width = try container.decodeDouble("width", default: Self.defaultWidth)
        height = try container.decodeDouble("height", default: Self.defaultHeight)
        cornerRadius = try container.decodeDouble("cornerRadius", default: 0)
        shapeFill = try container.decodeString("shapeFill", default: "")
        fillGradient = try? container.decodeIfPresent(MarkGradient.self, forKey: StudioJSONKey("fillGradient"))
        strokeGradient = try? container.decodeIfPresent(MarkGradient.self, forKey: StudioJSONKey("strokeGradient"))
        shapeFillOpacity = try container.decodeDouble("shapeFillOpacity", default: Self.defaultShapeFillOpacity)
        redactStyle = try container.decodeEnum("redactStyle", default: .blur)
        redactLevel = try container.decodeEnum("redactLevel", default: .medium)
        // Anything but JSON true reads as false, a string such as "yes" included.
        let shadowValue = try? container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("shadow"))
        shadow = shadowValue == true
        zoom = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("zoom"))
        diameter = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("diameter"))
        glassOptics = try container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("glassOptics"))
        mediaSourceId = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("mediaSourceId"))
        mediaOpacity = try container.decodeDouble("mediaOpacity", default: 1)
        mediaStart = try container.decodeDouble("mediaStart", default: 0)
        mediaLoop = (try? container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("mediaLoop"))) == true
        starPoints = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("starPoints"))
        starInnerRatio = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("starInnerRatio"))
        polygonSides = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("polygonSides"))
        let styleName = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("pointerStyle"))
        pointerStyle = kind == StudioAnnotationKind.pointer ? (styleName.flatMap { PointerAnnotationStyle(rawValue: $0) } ?? .arrow) : .arrow
        let shapeName = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("calloutShape"))
        calloutShape = kind == StudioAnnotationKind.callout ? (shapeName.flatMap { CalloutShape(rawValue: $0) } ?? .rectangle) : .rectangle
        // A fade that is not a number is no fade; it must not fail the whole project.
        fadeIn = (try? container.decodeIfPresent(Double.self, forKey: StudioJSONKey("fadeIn"))) ?? 0
        fadeOut = (try? container.decodeIfPresent(Double.self, forKey: StudioJSONKey("fadeOut"))) ?? 0
        // Section 6.10: a spotlight value that is not what it should be reads as its default.
        let spotlightShapeName = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("spotlightShape"))
        spotlightShape = spotlightShapeName.flatMap { StudioSpotlightShape(rawValue: $0) } ?? .rectangle
        let spotlightColorName = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("spotlightColor"))
        spotlightColor = spotlightColorName.flatMap { StudioAnnotationGeometry.customColor($0) } ?? Self.defaultSpotlightColor
        let spotlightOpacityValue = try? container.decodeIfPresent(Double.self, forKey: StudioJSONKey("spotlightOpacity"))
        spotlightOpacity = spotlightOpacityValue.flatMap { $0.isFinite ? StudioCanvasMath.clamped($0, 0, 1) : nil } ?? Self.defaultSpotlightOpacity
        let includeBackgroundValue = try? container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("spotlightIncludeBackground"))
        spotlightIncludeBackground = includeBackgroundValue != false
        extra = try StudioJSON.decodeExtra(from: container, excluding: [
            "zoom", "diameter", "glassOptics", "mediaSourceId", "mediaOpacity", "mediaStart", "mediaLoop", "starPoints", "starInnerRatio", "polygonSides", "fillOpacity",
            "pointerStyle", "calloutShape", "fadeIn", "fadeOut", "arrowBend",
            "spotlightShape", "spotlightColor", "spotlightOpacity", "spotlightIncludeBackground",
            "id", "kind", "attach", "start", "end", "x", "y", "offsetX", "offsetY", "text", "style", "size", "fill", "textColor", "scale",
            "width", "height", "cornerRadius", "shapeFill", "strokeGradient", "fillGradient", "shapeFillOpacity", "redactStyle", "redactLevel", "shadow", "rotation",
        ])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(kind, forKey: StudioJSONKey("kind"))
        try container.encode(attach, forKey: StudioJSONKey("attach"))
        try container.encode(start, forKey: StudioJSONKey("start"))
        try container.encode(end, forKey: StudioJSONKey("end"))
        try container.encode(x, forKey: StudioJSONKey("x"))
        try container.encode(y, forKey: StudioJSONKey("y"))
        try container.encode(offsetX, forKey: StudioJSONKey("offsetX"))
        try container.encode(offsetY, forKey: StudioJSONKey("offsetY"))
        try container.encode(text, forKey: StudioJSONKey("text"))
        try container.encode(style, forKey: StudioJSONKey("style"))
        try container.encode(size, forKey: StudioJSONKey("size"))
        try container.encode(fill, forKey: StudioJSONKey("fill"))
        try container.encode(textColor, forKey: StudioJSONKey("textColor"))
        try container.encode(scale, forKey: StudioJSONKey("scale"))
        try container.encode(rotation, forKey: StudioJSONKey("rotation"))
        if arrowBend != 0 { try container.encode(arrowBend, forKey: StudioJSONKey("arrowBend")) }
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
        try container.encode(cornerRadius, forKey: StudioJSONKey("cornerRadius"))
        try container.encode(shapeFill, forKey: StudioJSONKey("shapeFill"))
        try container.encodeIfPresent(fillGradient, forKey: StudioJSONKey("fillGradient"))
        try container.encodeIfPresent(strokeGradient, forKey: StudioJSONKey("strokeGradient"))
        try container.encode(shapeFillOpacity, forKey: StudioJSONKey("shapeFillOpacity"))
        try container.encode(redactStyle, forKey: StudioJSONKey("redactStyle"))
        try container.encode(redactLevel, forKey: StudioJSONKey("redactLevel"))
        try container.encode(shadow, forKey: StudioJSONKey("shadow"))
        try container.encodeIfPresent(zoom, forKey: StudioJSONKey("zoom"))
        try container.encodeIfPresent(diameter, forKey: StudioJSONKey("diameter"))
        try container.encodeIfPresent(glassOptics, forKey: StudioJSONKey("glassOptics"))
        try container.encodeIfPresent(mediaSourceId, forKey: StudioJSONKey("mediaSourceId"))
        // Fully opaque is the default and is not written, as Windows does not, so other kinds and older readers are unchanged.
        if mediaOpacity != 1 { try container.encode(mediaOpacity, forKey: StudioJSONKey("mediaOpacity")) }
        if mediaStart != 0 { try container.encode(mediaStart, forKey: StudioJSONKey("mediaStart")) }
        if mediaLoop { try container.encode(true, forKey: StudioJSONKey("mediaLoop")) }
        try container.encodeIfPresent(starPoints, forKey: StudioJSONKey("starPoints"))
        try container.encodeIfPresent(starInnerRatio, forKey: StudioJSONKey("starInnerRatio"))
        try container.encodeIfPresent(polygonSides, forKey: StudioJSONKey("polygonSides"))
        try container.encodeIfPresent(fillOpacity, forKey: StudioJSONKey("fillOpacity"))
        if pointerStyle != .arrow { try container.encode(pointerStyle.rawValue, forKey: StudioJSONKey("pointerStyle")) }
        if kind == StudioAnnotationKind.callout, calloutShape != .rectangle {
            try container.encode(calloutShape.rawValue, forKey: StudioJSONKey("calloutShape"))
        }
        if fadeIn.isFinite, fadeIn > 0 { try container.encode(fadeIn, forKey: StudioJSONKey("fadeIn")) }
        if fadeOut.isFinite, fadeOut > 0 { try container.encode(fadeOut, forKey: StudioJSONKey("fadeOut")) }
        if spotlightShape != .rectangle { try container.encode(spotlightShape.rawValue, forKey: StudioJSONKey("spotlightShape")) }
        let spotlightTint = StudioAnnotationGeometry.customColor(spotlightColor) ?? Self.defaultSpotlightColor
        if spotlightTint != Self.defaultSpotlightColor { try container.encode(spotlightTint, forKey: StudioJSONKey("spotlightColor")) }
        if spotlightOpacity.isFinite, spotlightOpacity != Self.defaultSpotlightOpacity {
            try container.encode(StudioCanvasMath.clamped(spotlightOpacity, 0, 1), forKey: StudioJSONKey("spotlightOpacity"))
        }
        if !spotlightIncludeBackground { try container.encode(false, forKey: StudioJSONKey("spotlightIncludeBackground")) }
    }
}

// MARK: - Geometry

struct StudioAnnotationPoint: Codable, Equatable, Sendable {
    var x: Double
    var y: Double
    var point: CGPoint { CGPoint(x: x, y: y) }
}

/// One annotation at one moment, in canvas pixels, before any text is measured (section 6.10 of
/// the project format). The arrow's values are 0 for a box, and the box's are 0 for an arrow.
struct StudioResolvedAnnotation: Equatable, Sendable {
    /// Its place in the clip's annotation list.
    var index: Int
    var kind: String
    var opacity: Double
    var fill: String
    var textColor: String
    /// What an arrow or a callout points at, or the center of a text box.
    var anchor: StudioAnnotationPoint
    var stroke: Double = 0
    var tail = StudioAnnotationPoint(x: 0, y: 0)
    var headBase = StudioAnnotationPoint(x: 0, y: 0)
    var halfWidth: Double = 0
    var arrowBend: Double = 0
    var effect: StudioAnnotationStyle?
    var strokeGradient: MarkGradient?
    var fillGradient: MarkGradient?
    var inkGradient: MarkGradient? { strokeGradient ?? effect.flatMap { StrokeGradient(rawValue: $0.rawValue)?.paint } }
    var hasEffect: Bool { effect != nil || strokeGradient != nil }
    var rim: Double { effect?.outline == nil ? 0 : max(stroke * 0.35, font * 0.11) }
    /// False when the head is as long as the arrow, which is then its head alone.
    var hasShaft = false
    /// Where the box of a callout or a text is centered before it is pushed inside the canvas.
    var boxCenter = StudioAnnotationPoint(x: 0, y: 0)
    var font: Double = 0
    var maxTextWidth: Double = 0
    var radius: Double = 0
    var text: String = ""
    /// Bounds of a shape, a redaction or the circular lens.
    var rect = StudioRect()
    var lens = MagnifyLens()
    /// The inside fill of a rectangle or an ellipse, as `#RRGGBB`, or "" for none.
    var shapeFill: String = ""
    var shapeFillOpacity: Double = 0
    /// How opaque a text box's fill is, 0 to 1. Always 1 for other kinds.
    var fillOpacity: Double = 1
    /// A star's points and notch depth, and a polygon's sides, clamped. 0 for other kinds.
    var starPoints: Int = 0
    var starInnerRatio: Double = 0
    var polygonSides: Int = 0
    var redactStyle: StudioRedactStyle = .blur
    /// The blur's standard deviation or the pixel cell's side, in canvas pixels. 0 for a solid one.
    var redactAmount: Double = 0
    /// Whether an emoji has a drop shadow.
    var shadow = false
    var rotation: Double = 0
    var mediaSourceId: String?
    /// A pointer's look and the side of the square its art is drawn in, in canvas pixels. 0 for other kinds.
    var pointerStyle: PointerAnnotationStyle = .arrow
    var pointerSide: Double = 0
    /// The outline of a callout. A rectangle for every other kind.
    var calloutShape: CalloutShape = .rectangle
    /// A spotlight's opening, tint as `#RRGGBB` in capitals, tint opacity, and whether the tint
    /// covers the background too. The defaults for other kinds.
    var spotlightShape: StudioSpotlightShape = .rectangle
    var spotlightColor: String = StudioAnnotation.defaultSpotlightColor
    var spotlightOpacity: Double = StudioAnnotation.defaultSpotlightOpacity
    var spotlightIncludeBackground = true

    var isArrow: Bool { kind == StudioAnnotationKind.arrow }
    var isLine: Bool { kind == StudioAnnotationKind.line }
    var isPointer: Bool { kind == StudioAnnotationKind.pointer }
    var isArea: Bool { StudioAnnotationKind.isArea(kind) }
}

/// What a pointer can take hold of on an annotation in the preview.
enum StudioAnnotationPart: Equatable, Sendable {
    /// What an arrow or a callout points at.
    case tip
    /// The far end of an arrow.
    case tail
    case bend
    /// A whole arrow, by its shaft.
    case body
    /// The box of a callout or a text.
    case box
    /// A whole rectangle, ellipse, or redaction.
    case area
    /// A corner of an area, which resizes it with the opposite corner held still.
    case topLeft
    case topRight
    case bottomLeft
    case bottomRight
    case rotate
    case lensRim

    var isCorner: Bool { self == .topLeft || self == .topRight || self == .bottomLeft || self == .bottomRight }
}

/// Where a drag leaves an annotation, in the numbers of the project, and whether it has settled on
/// a center line of the canvas.
struct StudioAnnotationMove: Equatable, Sendable {
    var x: Double
    var y: Double
    var offsetX: Double
    var offsetY: Double
    var isOnVerticalCenter: Bool
    var isOnHorizontalCenter: Bool
    /// The size of an area, which a corner changes. Nil for the other kinds.
    var width: Double? = nil
    var height: Double? = nil
    var scale: Double? = nil
    var rotation: Double? = nil
    var arrowBend: Double? = nil
    var diameter: Double? = nil
}

/// Where a box goes once its text has been measured.
struct StudioAnnotationBox: Equatable, Sendable {
    var box: StudioRect
    var textRect: StudioRect
    /// The two points of the pointer's base, when it has one.
    var pointer: (a: StudioAnnotationPoint, b: StudioAnnotationPoint)?

    static func == (lhs: StudioAnnotationBox, rhs: StudioAnnotationBox) -> Bool {
        lhs.box == rhs.box && lhs.textRect == rhs.textRect
            && lhs.pointer?.a == rhs.pointer?.a && lhs.pointer?.b == rhs.pointer?.b
    }
}

/// How far an annotation has faded in or out at a moment (section 6.10). The same on Windows.
enum StudioAnnotationFade {
    /// The longest fade, in seconds, that is drawn or set.
    static let maximum = 3.0
    /// The shortest fade the inspector and the style editor set, and the steps they set it in.
    static let minimumSetting = 0.1
    static let step = 0.1
    /// What a fade switched on is set to when nothing else says how long.
    static let defaultLength = 0.5

    /// A fade length as it is drawn: 0 for no fade, a negative number, or one that is not finite,
    /// and at most `maximum`.
    static func clamped(_ seconds: Double) -> Double {
        guard seconds.isFinite, seconds > 0 else { return 0 }
        return min(seconds, maximum)
    }

    /// The fade in and fade out drawn for an annotation from `start` to `end`. When the two are
    /// longer than it, both shrink in proportion so that they meet.
    static func lengths(fadeIn: Double, fadeOut: Double, start: Double, end: Double) -> (fadeIn: Double, fadeOut: Double) {
        var fadeIn = clamped(fadeIn)
        var fadeOut = clamped(fadeOut)
        let duration = end - start
        let total = fadeIn + fadeOut
        if total > 0, duration.isFinite, total > duration {
            let share = max(0, duration) / total
            fadeIn *= share
            fadeOut *= share
        }
        return (fadeIn, fadeOut)
    }

    /// What the annotation's opacity is multiplied by at source time `time`: 0 to 1, eased.
    /// A redaction never fades, whatever it holds.
    static func factor(_ annotation: StudioAnnotation, time: Double) -> Double {
        guard annotation.kind != StudioAnnotationKind.redact else { return 1 }
        let (fadeIn, fadeOut) = lengths(fadeIn: annotation.fadeIn, fadeOut: annotation.fadeOut,
                                        start: annotation.start, end: annotation.end)
        var factor = 1.0
        if fadeIn > 0, time < annotation.start + fadeIn {
            factor = min(factor, ease((time - annotation.start) / fadeIn))
        }
        if fadeOut > 0, time > annotation.end - fadeOut {
            factor = min(factor, ease((annotation.end - time) / fadeOut))
        }
        return factor
    }

    private static func ease(_ progress: Double) -> Double {
        let u = StudioCanvasMath.clamped(progress, 0, 1)
        return u * u * (3 - 2 * u)
    }

    /// A fade's length as the inspector and the style editor show it, such as "0.5 s".
    static func lengthText(_ seconds: Double) -> String {
        String(format: "%.1f s", seconds.isFinite ? seconds : 0)
    }
}

/// The rules of section 6.10 of the project format, which the fixtures in
/// `shared/studio/fixtures/annotations` hold both platforms to. The same on Windows
/// (`StudioAnnotations.cs`).
enum StudioAnnotationGeometry {
    static func arrowBounds(tail: StudioAnnotationPoint, tip: StudioAnnotationPoint, bend: Double) -> CGRect {
        let path = CGMutablePath()
        path.move(to: tail.point)
        path.addQuadCurve(to: tip.point, control: ArrowGeometry.control(start: tail.point, end: tip.point, bend: CGFloat(bend)))
        return path.boundingBoxOfPath
    }

    static func normalizeRotation(_ degrees: Double) -> Double {
        guard degrees.isFinite else { return 0 }
        var value = degrees.truncatingRemainder(dividingBy: 360)
        if value <= -180 { value += 360 }
        if value > 180 { value -= 360 }
        return value
    }

    static func rotate(_ point: StudioAnnotationPoint, around center: StudioAnnotationPoint, degrees: Double) -> StudioAnnotationPoint {
        let radians = normalizeRotation(degrees) * .pi / 180
        let x = point.x - center.x
        let y = point.y - center.y
        return StudioAnnotationPoint(x: center.x + x * cos(radians) - y * sin(radians),
                                     y: center.y + x * sin(radians) + y * cos(radians))
    }

    static func transform(_ start: StudioAnnotation, part: StudioAnnotationPart, anchor: StudioAnnotationPoint,
                          pressed: StudioAnnotationPoint, current: StudioAnnotationPoint) -> StudioAnnotationMove? {
        let x = pressed.x - anchor.x
        let y = pressed.y - anchor.y
        let dx = current.x - anchor.x
        let dy = current.y - anchor.y
        let distanceSquared = x * x + y * y
        guard distanceSquared.isFinite, distanceSquared >= 1, dx.isFinite, dy.isFinite else { return nil }
        var move = StudioAnnotationMove(x: start.x, y: start.y, offsetX: start.offsetX, offsetY: start.offsetY,
                                        isOnVerticalCenter: false, isOnHorizontalCenter: false)
        if start.kind == StudioAnnotationKind.magnify {
            guard part == .lensRim else { return nil }
            let diameter = start.lensDiameter * sqrt((dx * dx + dy * dy) / distanceSquared)
            move.diameter = StudioCanvasMath.clamped(diameter, StudioAnnotation.minimumLensDiameter, 1)
        } else if start.kind == StudioAnnotationKind.spotlight {
            // A spotlight is never turned or scaled: only its area changes.
            return nil
        } else if part == .rotate {
            move.rotation = normalizeRotation(start.rotation + (atan2(dy, dx) - atan2(y, x)) * 180 / .pi)
        } else {
            let scale = StudioCanvasMath.clamped(start.scale * max(0.01, (x * dx + y * dy) / distanceSquared), minimumScale, maximumScale)
            let factor = scale / StudioCanvasMath.clamped(start.scale, minimumScale, maximumScale)
            move.scale = scale
            if StudioAnnotationKind.hasOffset(start.kind) {
                move.offsetX = StudioCanvasMath.clamped(start.offsetX * factor, -1, 1)
                move.offsetY = StudioCanvasMath.clamped(start.offsetY * factor, -1, 1)
            }
        }
        return move
    }

    private static let headLengthInStrokes = 3.2
    private static let headHalfWidthInLengths = 0.62
    private static let padXInFonts = 0.7
    private static let padYInFonts = 0.45
    private static let radiusInFonts = 0.4
    private static let pointerHalfBaseInFonts = 0.45
    private static let maxBoxWidthInCanvases = 0.7
    private static let bitmapMargin = 2.0

    /// The whole pixels of the canvas a bitmap of an annotation with these bounds has to cover,
    /// with room for its antialiased edges, or nil when none of it falls on the canvas. Only what
    /// is on the canvas: a box of long text can be far larger than the canvas, and it has to show
    /// the part that fits whatever the size of the canvas it is drawn on.
    static func bitmapBounds(
        minX: Double,
        minY: Double,
        maxX: Double,
        maxY: Double,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioRect? {
        let left = max(0, (minX - bitmapMargin).rounded(.down))
        let top = max(0, (minY - bitmapMargin).rounded(.down))
        let right = min(canvasWidth, (maxX + bitmapMargin).rounded(.up))
        let bottom = min(canvasHeight, (maxY + bitmapMargin).rounded(.up))
        guard right - left >= 1, bottom - top >= 1 else { return nil }
        return StudioRect(x: left, y: top, width: (right - left).rounded(.up), height: (bottom - top).rounded(.up))
    }

    /// The numbers of the middle of what is in view: of the part of the recording a frame shows, or
    /// of the canvas. A frame with no screen has the middle of the recording.
    static func centerInView(attach: StudioAnnotationAttach, frame: StudioResolvedFrame) -> StudioAnnotationPoint {
        guard attach == .screen, let source = frame.screen?.source else { return StudioAnnotationPoint(x: 0.5, y: 0.5) }
        return StudioAnnotationPoint(x: source.x + source.width / 2, y: source.y + source.height / 2)
    }

    /// The numbers that keep an annotation where it is in the picture once it is fixed to `attach`.
    /// Its own numbers where it is not in the picture to begin with, or the frame has no screen to
    /// fix it to. A point beside the screen goes to the screen's edge.
    static func pointWhenAttached(
        _ annotation: StudioAnnotation,
        to attach: StudioAnnotationAttach,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioAnnotationPoint {
        let own = StudioAnnotationPoint(x: annotation.x, y: annotation.y)
        guard attach != annotation.attach,
              let (anchor, _) = anchorAndOpacity(annotation, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else {
            return own
        }
        if attach == .frame {
            return StudioAnnotationPoint(x: anchor.x / canvasWidth, y: anchor.y / canvasHeight)
        }
        guard let screen = frame.screen, screen.rect.width > 0, screen.rect.height > 0 else { return own }
        let acrossX = StudioCanvasMath.clamped((anchor.x - screen.rect.x) / screen.rect.width, 0, 1)
        let acrossY = StudioCanvasMath.clamped((anchor.y - screen.rect.y) / screen.rect.height, 0, 1)
        return StudioAnnotationPoint(x: screen.source.x + acrossX * screen.source.width, y: screen.source.y + acrossY * screen.source.height)
    }

    /// `annotation` made a text box or a callout, whichever `kind` says, with its text, colors and
    /// turn as they were. The box stays where it is in the picture: a callout's point goes opposite its
    /// box, and a callout turned into a text box is held by its box. Any other change of kind is
    /// not made.
    static func kindChanged(
        _ annotation: StudioAnnotation,
        to kind: String,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioAnnotation {
        let boxKinds = [StudioAnnotationKind.text, StudioAnnotationKind.callout]
        guard kind != annotation.kind, boxKinds.contains(kind), boxKinds.contains(annotation.kind) else { return annotation }
        var changed = annotation
        changed.kind = kind
        guard canvasWidth > 0, canvasHeight > 0,
              let (anchor, _) = anchorAndOpacity(annotation, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else {
            return changed
        }
        let shortSide = min(canvasWidth, canvasHeight)
        let offset = StudioAnnotationPoint(
            x: StudioCanvasMath.clamped(annotation.offsetX, -1, 1) * shortSide,
            y: StudioCanvasMath.clamped(annotation.offsetY, -1, 1) * shortSide
        )
        let turned = rotate(StudioAnnotationPoint(x: anchor.x + offset.x, y: anchor.y + offset.y), around: anchor, degrees: annotation.rotation)
        let newAnchor = annotation.kind == StudioAnnotationKind.callout
            ? turned
            : StudioAnnotationPoint(x: anchor.x - (turned.x - anchor.x), y: anchor.y - (turned.y - anchor.y))
        if let moved = point(at: newAnchor, attach: annotation.attach, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) {
            changed.x = moved.x
            changed.y = moved.y
        }
        return changed
    }

    /// The numbers of `point` on the canvas: in the canvas, or in the recording where the frame
    /// shows it. A point beside the screen goes to the screen's edge. Nil with no screen to fix it to.
    private static func point(
        at point: StudioAnnotationPoint,
        attach: StudioAnnotationAttach,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioAnnotationPoint? {
        if attach == .frame {
            return StudioAnnotationPoint(
                x: StudioCanvasMath.clamped(point.x / canvasWidth, 0, 1),
                y: StudioCanvasMath.clamped(point.y / canvasHeight, 0, 1)
            )
        }
        guard let screen = frame.screen, screen.rect.width > 0, screen.rect.height > 0 else { return nil }
        let acrossX = StudioCanvasMath.clamped((point.x - screen.rect.x) / screen.rect.width, 0, 1)
        let acrossY = StudioCanvasMath.clamped((point.y - screen.rect.y) / screen.rect.height, 0, 1)
        return StudioAnnotationPoint(x: screen.source.x + acrossX * screen.source.width, y: screen.source.y + acrossY * screen.source.height)
    }

    /// The numbers `annotation` has once `part` of it is dragged by `byX`, `byY` canvas pixels from
    /// where it was at the start of the drag, with where its box was drawn then, if it has one. What is not dragged stays where it is in the picture:
    /// the tail of an arrow whose tip moves, the box of a callout whose point moves. Whatever is
    /// dragged settles on the middle of the canvas when it comes close. Nil when it isn't in the
    /// picture, or when it would make an arrow too short to see or to take hold of again.
    /// `keepsSidesEqual` is Shift on a corner of a shape: its sides stay equal in the picture, as
    /// Shift draws a shape in the screenshot editor.
    static func moved(
        _ annotation: StudioAnnotation,
        part: StudioAnnotationPart,
        byX: Double,
        byY: Double,
        drawnBoxCenter: StudioAnnotationPoint? = nil,
        keepsSidesEqual: Bool = false,
        imagePixelAspectRatio: Double? = nil,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioAnnotationMove? {
        if StudioAnnotationKind.isArea(annotation.kind) {
            return movedArea(annotation, part: part, byX: byX, byY: byY, keepsSidesEqual: keepsSidesEqual,
                             imagePixelAspectRatio: imagePixelAspectRatio,
                             frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight)
        }
        guard byX.isFinite, byY.isFinite, canvasWidth > 0, canvasHeight > 0,
              let (anchor, _) = anchorAndOpacity(annotation, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else {
            return nil
        }
        let shortSide = min(canvasWidth, canvasHeight)
        let offsetX = StudioCanvasMath.clamped(annotation.offsetX, -1, 1) * shortSide
        let offsetY = StudioCanvasMath.clamped(annotation.offsetY, -1, 1) * shortSide
        let far = StudioAnnotationPoint(x: anchor.x + offsetX, y: anchor.y + offsetY)
        let isFarEnd = part == .tail || (part == .box && annotation.kind == StudioAnnotationKind.callout)
        let rotation = normalizeRotation(annotation.rotation)
        if part == .bend {
            guard annotation.kind == StudioAnnotationKind.arrow else { return nil }
            let tail = rotate(far, around: anchor, degrees: rotation).point
            let handle = ArrowGeometry.handle(start: tail, end: anchor.point, bend: CGFloat(annotation.resolvedArrowBend))
            let bend = ArrowGeometry.bend(start: tail, end: anchor.point, handle: CGPoint(x: handle.x + byX, y: handle.y + byY))
            return StudioAnnotationMove(x: annotation.x, y: annotation.y, offsetX: annotation.offsetX, offsetY: annotation.offsetY,
                                        isOnVerticalCenter: false, isOnHorizontalCenter: false, arrowBend: abs(bend) < 0.01 ? 0 : Double(bend))
        }
        // A box pushed inside the canvas is not where its numbers say, and it is what was taken hold of.
        // A pointer is held by its hotspot, which is its anchor wherever the box around its outline is.
        let from = part == .box && annotation.kind != StudioAnnotationKind.pointer
            ? (drawnBoxCenter ?? (isFarEnd ? far : anchor))
            : (isFarEnd ? far : anchor)

        // Everything is drawn turned about the anchor, so the pointer moves what it holds where it
        // is in the picture. The offsets are kept unturned, and are worked out again from there.
        let shown = rotate(from, around: anchor, degrees: rotation)
        var x = shown.x + byX
        var y = shown.y + byY
        let reach = shortSide * snapShareOfShortSide
        let isOnVerticalCenter = abs(x - canvasWidth / 2) <= reach
        let isOnHorizontalCenter = abs(y - canvasHeight / 2) <= reach
        if isOnVerticalCenter { x = canvasWidth / 2 }
        if isOnHorizontalCenter { y = canvasHeight / 2 }
        let target = StudioAnnotationPoint(x: x, y: y)

        var move = StudioAnnotationMove(
            x: StudioCanvasMath.clamped(annotation.x, 0, 1),
            y: StudioCanvasMath.clamped(annotation.y, 0, 1),
            offsetX: StudioCanvasMath.clamped(annotation.offsetX, -1, 1),
            offsetY: StudioCanvasMath.clamped(annotation.offsetY, -1, 1),
            isOnVerticalCenter: isOnVerticalCenter,
            isOnHorizontalCenter: isOnHorizontalCenter
        )
        if isFarEnd {
            let unturned = rotate(target, around: anchor, degrees: -rotation)
            move.offsetX = StudioCanvasMath.clamped((unturned.x - anchor.x) / shortSide, -1, 1)
            move.offsetY = StudioCanvasMath.clamped((unturned.y - anchor.y) / shortSide, -1, 1)
        } else {
            guard let moved = point(at: target, attach: annotation.attach, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else { return nil }
            move.x = moved.x
            move.y = moved.y
            if part == .tip {
                var placed = annotation
                placed.x = moved.x
                placed.y = moved.y
                guard let (newAnchor, _) = anchorAndOpacity(placed, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else { return nil }
                // The far end stays where it is in the picture, turned about the new anchor.
                let farThere = rotate(rotate(far, around: anchor, degrees: rotation), around: newAnchor, degrees: -rotation)
                move.offsetX = StudioCanvasMath.clamped((farThere.x - newAnchor.x) / shortSide, -1, 1)
                move.offsetY = StudioCanvasMath.clamped((farThere.y - newAnchor.y) / shortSide, -1, 1)
            }
        }
        if StudioAnnotationKind.isStroke(annotation.kind), part != .body,
           (move.offsetX * move.offsetX + move.offsetY * move.offsetY).squareRoot() < shortestArrowInShortSides {
            return nil
        }
        return move
    }

    /// How near the middle of the canvas something dragged has to come to settle on it.
    private static let snapShareOfShortSide = 0.008

    /// The shortest arrow a drag leaves behind, in short sides of the canvas.
    private static let shortestArrowInShortSides = 0.02

    /// The smallest side a corner drag leaves an area with, in short sides of the canvas, so that
    /// it can be taken hold of again.
    private static let smallestAreaInShortSides = 0.02

    /// The numbers of a canvas point, in the canvas or in the recording where the frame shows it,
    /// without moving a point beside the screen to its edge. Nil with no screen to fix it to.
    private static func unclampedPoint(
        at point: StudioAnnotationPoint,
        attach: StudioAnnotationAttach,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioAnnotationPoint? {
        if attach == .frame {
            return StudioAnnotationPoint(x: point.x / canvasWidth, y: point.y / canvasHeight)
        }
        guard let screen = frame.screen, screen.rect.width > 0, screen.rect.height > 0 else { return nil }
        return StudioAnnotationPoint(
            x: screen.source.x + (point.x - screen.rect.x) / screen.rect.width * screen.source.width,
            y: screen.source.y + (point.y - screen.rect.y) / screen.rect.height * screen.source.height
        )
    }

    /// Canvas pixels per unit of stored width and height, including the screen crop and zoom.
    fileprivate static func areaReferenceSize(
        attach: StudioAnnotationAttach,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> (width: Double, height: Double) {
        if attach == .screen, let screen = frame.screen, screen.source.width > 0, screen.source.height > 0,
           screen.rect.width > 0, screen.rect.height > 0 {
            return (screen.rect.width / screen.source.width, screen.rect.height / screen.source.height)
        }
        return (canvasWidth, canvasHeight)
    }

    /// A drag of a whole area, which keeps its size, or of one of its corners, which keeps the
    /// opposite corner where it is. What is dragged settles on the middle of the canvas when it
    /// comes close. Nil when the area is not in the picture.
    ///
    /// With `keepsSidesEqual`, a corner of a shape keeps its sides equal in the picture: a
    /// square, a circle or a regular star. The corner goes as far as the pointer does along
    /// either side, never past the corner that stays, and no further than the project's numbers
    /// can hold. It does not settle on a center line, which would make the sides unequal again.
    /// A redaction, and a move of the whole shape, are not changed by it.
    private static func movedArea(
        _ annotation: StudioAnnotation,
        part: StudioAnnotationPart,
        byX: Double,
        byY: Double,
        keepsSidesEqual: Bool = false,
        imagePixelAspectRatio: Double? = nil,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioAnnotationMove? {
        // A spotlight is never turned, whatever its file says.
        var annotation = annotation
        if annotation.kind == StudioAnnotationKind.spotlight { annotation.rotation = 0 }
        guard byX.isFinite, byY.isFinite, canvasWidth > 0, canvasHeight > 0,
              let (rect, _) = areaAndOpacity(annotation, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else {
            return nil
        }
        let shortSide = min(canvasWidth, canvasHeight)
        let reach = shortSide * snapShareOfShortSide
        let centerX = StudioCanvasMath.clamped(annotation.x, 0, 1)
        let centerY = StudioCanvasMath.clamped(annotation.y, 0, 1)
        let sizeX = StudioCanvasMath.clamped(annotation.width, 0, 1)
        let sizeY = StudioCanvasMath.clamped(annotation.height, 0, 1)
        var move = StudioAnnotationMove(
            x: centerX,
            y: centerY,
            offsetX: StudioCanvasMath.clamped(annotation.offsetX, -1, 1),
            offsetY: StudioCanvasMath.clamped(annotation.offsetY, -1, 1),
            isOnVerticalCenter: false,
            isOnHorizontalCenter: false,
            width: sizeX,
            height: sizeY
        )

        guard part.isCorner else {
            var x = rect.x + rect.width / 2 + byX
            var y = rect.y + rect.height / 2 + byY
            move.isOnVerticalCenter = abs(x - canvasWidth / 2) <= reach
            move.isOnHorizontalCenter = abs(y - canvasHeight / 2) <= reach
            if move.isOnVerticalCenter { x = canvasWidth / 2 }
            if move.isOnHorizontalCenter { y = canvasHeight / 2 }
            guard let center = unclampedPoint(
                at: StudioAnnotationPoint(x: x, y: y),
                attach: annotation.attach,
                frame: frame,
                canvasWidth: canvasWidth,
                canvasHeight: canvasHeight
            ) else {
                return nil
            }
            // A screen area keeps its middle on what the frame shows, so it stays in view.
            var lowX = 0.0, highX = 1.0, lowY = 0.0, highY = 1.0
            if annotation.attach == .screen, let source = frame.screen?.source {
                lowX = max(0, source.x)
                highX = min(1, source.x + source.width)
                lowY = max(0, source.y)
                highY = min(1, source.y + source.height)
            }
            move.x = StudioCanvasMath.clamped(center.x, lowX, max(lowX, highX))
            move.y = StudioCanvasMath.clamped(center.y, lowY, max(lowY, highY))
            return move
        }

        let delta = rotate(StudioAnnotationPoint(x: byX, y: byY), around: StudioAnnotationPoint(x: 0, y: 0), degrees: -annotation.rotation)
        let movesRight = part == .topRight || part == .bottomRight
        let movesDown = part == .bottomLeft || part == .bottomRight
        let fixedX = movesRight ? rect.x : rect.x + rect.width
        let fixedY = movesDown ? rect.y : rect.y + rect.height
        var x = (movesRight ? rect.x + rect.width : rect.x) + delta.x
        var y = (movesDown ? rect.y + rect.height : rect.y) + delta.y
        let least = shortSide * smallestAreaInShortSides
        if StudioAnnotationKind.isMedia(annotation.kind),
           let aspect = imagePixelAspectRatio, aspect.isFinite, aspect > 0 {
            let signX: Double = movesRight ? 1 : -1
            let signY: Double = movesDown ? 1 : -1
            var width = abs(x - fixedX)
            var height = abs(y - fixedY)
            if abs(width - rect.width) >= abs(height - rect.height) * aspect {
                height = width / aspect
            } else {
                width = height * aspect
            }
            x = fixedX + signX * width
            y = fixedY + signY * height
        } else if keepsSidesEqual, StudioAnnotationKind.isShape(annotation.kind) || annotation.kind == StudioAnnotationKind.spotlight {
            let signX: Double = movesRight ? 1 : -1
            let signY: Double = movesDown ? 1 : -1
            let pixels = areaReferenceSize(attach: annotation.attach, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight)
            let side = min(pixels.width, pixels.height, max(least, signX * (x - fixedX), signY * (y - fixedY)))
            x = fixedX + signX * side
            y = fixedY + signY * side
        } else {
            move.isOnVerticalCenter = normalizeRotation(annotation.rotation) == 0 && abs(x - canvasWidth / 2) <= reach
            move.isOnHorizontalCenter = normalizeRotation(annotation.rotation) == 0 && abs(y - canvasHeight / 2) <= reach
            if move.isOnVerticalCenter { x = canvasWidth / 2 }
            if move.isOnHorizontalCenter { y = canvasHeight / 2 }
        }
        let limitedX = movesRight ? max(x, fixedX + least) : min(x, fixedX - least)
        let limitedY = movesDown ? max(y, fixedY + least) : min(y, fixedY - least)
        if limitedX != x { move.isOnVerticalCenter = false }
        if limitedY != y { move.isOnHorizontalCenter = false }
        guard let corner = unclampedPoint(
            at: StudioAnnotationPoint(x: limitedX, y: limitedY),
            attach: annotation.attach,
            frame: frame,
            canvasWidth: canvasWidth,
            canvasHeight: canvasHeight
        ) else {
            return nil
        }

        // The corner that stays, in the project's numbers, so that it does not drift.
        let stayX = movesRight ? centerX - sizeX / 2 : centerX + sizeX / 2
        let stayY = movesDown ? centerY - sizeY / 2 : centerY + sizeY / 2
        let newWidth = min(1, abs(corner.x - stayX))
        let newHeight = min(1, abs(corner.y - stayY))
        guard newWidth > 0, newHeight > 0 else { return nil }
        let newCenterX = movesRight ? stayX + newWidth / 2 : stayX - newWidth / 2
        let newCenterY = movesDown ? stayY + newHeight / 2 : stayY - newHeight / 2
        move.x = StudioCanvasMath.clamped(newCenterX, 0, 1)
        move.y = StudioCanvasMath.clamped(newCenterY, 0, 1)
        move.width = newWidth
        move.height = newHeight
        if normalizeRotation(annotation.rotation) != 0 {
            let newAnchor = StudioAnnotationPoint(
                x: rect.x + rect.width / 2 + (move.x - centerX) / sizeX * rect.width,
                y: rect.y + rect.height / 2 + (move.y - centerY) / sizeY * rect.height)
            guard let center = unclampedPoint(
                    at: rotate(newAnchor, around: StudioAnnotationPoint(x: rect.x + rect.width / 2, y: rect.y + rect.height / 2), degrees: annotation.rotation),
                    attach: annotation.attach, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else { return nil }
            move.x = StudioCanvasMath.clamped(center.x, 0, 1)
            move.y = StudioCanvasMath.clamped(center.y, 0, 1)
        }
        return move
    }

    /// Bottom first, retaining project indices. Spotlights go under lenses, and lenses can stack,
    /// but never cover other markup.
    static func drawOrder(_ annotations: [StudioAnnotation]) -> [Int] {
        annotations.indices.filter { annotations[$0].kind == StudioAnnotationKind.spotlight }
            + annotations.indices.filter { annotations[$0].kind == StudioAnnotationKind.magnify }
            + annotations.indices.filter { layerGroup(annotations[$0].kind) == 2 }
    }

    /// Which of the three layers an annotation is drawn in: spotlights, lenses, then the rest.
    private static func layerGroup(_ kind: String) -> Int {
        switch kind {
        case StudioAnnotationKind.spotlight: return 0
        case StudioAnnotationKind.magnify: return 1
        default: return 2
        }
    }

    static func layerNeighbor(_ annotations: [StudioAnnotation], index: Int, direction: Int) -> Int? {
        guard annotations.indices.contains(index), direction != 0 else { return nil }
        let group = layerGroup(annotations[index].kind)
        let step = direction.signum()
        var next = index + step
        while annotations.indices.contains(next) {
            if layerGroup(annotations[next].kind) == group { return next }
            next += step
        }
        return nil
    }

    /// What the project's annotations draw at `time`, bottom first. The annotation at
    /// `unfadedIndex`, which the paused editor has selected, is drawn without its fades. Only the
    /// first spotlight showing at `time`, in list order, is drawn (section 6.10).
    static func resolveAll(
        project: StudioProject,
        frame: StudioResolvedFrame,
        time: Double,
        canvasWidth: Double,
        canvasHeight: Double,
        unfadedIndex: Int? = nil
    ) -> [StudioResolvedAnnotation] {
        let annotations = project.overlays.annotations
        let spotlight = annotations.indices.first {
            annotations[$0].kind == StudioAnnotationKind.spotlight && annotations[$0].start <= time && time < annotations[$0].end
        }
        return drawOrder(annotations).compactMap { index in
            if annotations[index].kind == StudioAnnotationKind.spotlight, index != spotlight { return nil }
            return resolve(annotations[index], index: index, frame: frame, time: time, canvasWidth: canvasWidth, canvasHeight: canvasHeight,
                           fades: index != unfadedIndex)
        }
    }

    /// What `annotation` draws at `time`, or nil when it draws nothing then. A fade only dims what
    /// is drawn: an annotation faded out to nothing is still resolved (section 6.10).
    static func resolve(
        _ annotation: StudioAnnotation,
        index: Int,
        frame: StudioResolvedFrame,
        time: Double,
        canvasWidth: Double,
        canvasHeight: Double,
        fades: Bool = true
    ) -> StudioResolvedAnnotation? {
        guard var resolved = resolveUnrotated(annotation, index: index, frame: frame, time: time, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else { return nil }
        if annotation.kind != StudioAnnotationKind.magnify, annotation.kind != StudioAnnotationKind.spotlight {
            resolved.rotation = normalizeRotation(annotation.rotation)
        }
        if annotation.hasGradientStroke, let paint = annotation.strokeGradient {
            resolved.fill = paint.start
            resolved.strokeGradient = paint
        } else if annotation.style.gradientEnd != nil || annotation.style.outline != nil,
                  customColor(annotation.fill) == nil,
                  annotation.hasGradientStroke || annotation.kind == StudioAnnotationKind.text || annotation.kind == StudioAnnotationKind.callout {
            resolved.effect = annotation.style
        }
        if StudioAnnotationKind.isFillable(annotation.kind), let inside = annotation.fillGradient {
            resolved.fillGradient = inside
            resolved.shapeFill = inside.start
        }
        if fades { resolved.opacity *= StudioAnnotationFade.factor(annotation, time: time) }
        return resolved
    }

    private static func resolveUnrotated(
        _ annotation: StudioAnnotation, index: Int, frame: StudioResolvedFrame, time: Double,
        canvasWidth: Double, canvasHeight: Double
    ) -> StudioResolvedAnnotation? {
        let kind = annotation.kind
        guard StudioAnnotationKind.isKnown(kind) else { return nil }
        guard annotation.start <= time, time < annotation.end else { return nil }
        if StudioAnnotationKind.isArea(kind) {
            return resolveArea(annotation, index: index, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight)
        }
        let isStroke = StudioAnnotationKind.isStroke(kind)
        let isPointer = kind == StudioAnnotationKind.pointer
        if !isStroke, !isPointer, kind != StudioAnnotationKind.magnify, isBlank(annotation.text) { return nil }
        guard let (anchor, opacity) = anchorAndOpacity(annotation, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight),
              opacity > 0 else {
            return nil
        }

        let shortSide = min(canvasWidth, canvasHeight)
        let styleColors = colors(annotation.style)
        var fill = customColor(annotation.fill) ?? styleColors.fill
        var textColor = customColor(annotation.textColor) ?? styleColors.text
        if isPointer {
            fill = customColor(annotation.fill) ?? pointerFill
            textColor = customColor(annotation.textColor) ?? pointerOutline
        }
        let (fontShare, strokeShare) = sizes(annotation.size)
        let scale = StudioCanvasMath.clamped(annotation.scale, minimumScale, maximumScale)
        let font = shortSide * fontShare * scale
        let offsetX = StudioCanvasMath.clamped(annotation.offsetX, -1, 1) * shortSide
        let offsetY = StudioCanvasMath.clamped(annotation.offsetY, -1, 1) * shortSide
        var resolved = StudioResolvedAnnotation(index: index, kind: kind, opacity: opacity, fill: fill, textColor: textColor, anchor: anchor)

        if kind == StudioAnnotationKind.magnify {
            let side = shortSide * annotation.lensDiameter
            resolved.boxCenter = anchor
            resolved.radius = side / 2
            resolved.rect = StudioRect(x: anchor.x - side / 2, y: anchor.y - side / 2, width: side, height: side)
            resolved.lens = annotation.lens
            return resolved
        }

        if kind == StudioAnnotationKind.emoji {
            resolved.boxCenter = anchor
            resolved.font = shortSide * emojiFontShare(annotation.size) * scale
            resolved.text = annotation.text
            resolved.shadow = annotation.shadow
            return resolved
        }

        if isPointer {
            let side = shortSide * pointerShare(annotation.size) * scale
            guard side > 0 else { return nil }
            let fade = annotation.resolvedFillOpacity
            resolved.pointerStyle = annotation.pointerStyle
            resolved.pointerSide = side
            resolved.stroke = side * pointerOutlineInSides
            resolved.shadow = annotation.shadow
            resolved.fillOpacity = fade
            resolved.boxCenter = anchor
            return resolved
        }

        if isStroke {
            let length = (offsetX * offsetX + offsetY * offsetY).squareRoot()
            guard length > 0 else { return nil }
            let stroke = shortSide * strokeShare * scale
            resolved.stroke = stroke
            resolved.tail = StudioAnnotationPoint(x: anchor.x + offsetX, y: anchor.y + offsetY)
            if kind == StudioAnnotationKind.line {
                resolved.headBase = anchor
                resolved.hasShaft = true
                resolved.fillOpacity = annotation.resolvedFillOpacity
                return resolved
            }
            let head = min(stroke * headLengthInStrokes, length)
            resolved.arrowBend = annotation.resolvedArrowBend
            resolved.headBase = StudioAnnotationPoint(x: anchor.x + offsetX / length * head, y: anchor.y + offsetY / length * head)
            resolved.halfWidth = head * headHalfWidthInLengths
            resolved.hasShaft = head < length
            return resolved
        }

        resolved.boxCenter = kind == StudioAnnotationKind.callout
            ? StudioAnnotationPoint(x: anchor.x + offsetX, y: anchor.y + offsetY)
            : anchor
        resolved.font = font
        if kind == StudioAnnotationKind.callout {
            resolved.calloutShape = annotation.calloutShape
        }
        // A curved body is wider than its text, so the cap on the body's width gives the text less.
        let textShare = Double(resolved.calloutShape.textFraction)
        resolved.maxTextWidth = max(font, canvasWidth * maxBoxWidthInCanvases * textShare - 2 * font * padXInFonts)
        resolved.radius = font * radiusInFonts
        resolved.text = annotation.text
        resolved.fillOpacity = annotation.resolvedFillOpacity
        return resolved
    }

    /// A rectangle, an ellipse, or a redaction that is showing, worked out on the canvas.
    private static func resolveArea(
        _ annotation: StudioAnnotation,
        index: Int,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioResolvedAnnotation? {
        guard let (rect, opacity) = areaAndOpacity(annotation, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight),
              opacity > 0 else {
            return nil
        }
        let shortSide = min(canvasWidth, canvasHeight)
        let colors = effectiveColors(annotation)
        var resolved = StudioResolvedAnnotation(
            index: index,
            kind: annotation.kind,
            opacity: opacity,
            fill: colors.fill,
            textColor: colors.text,
            anchor: StudioAnnotationPoint(x: rect.x + rect.width / 2, y: rect.y + rect.height / 2)
        )
        resolved.rect = rect
        if annotation.kind == StudioAnnotationKind.spotlight {
            resolved.spotlightShape = annotation.spotlightShape
            resolved.spotlightColor = customColor(annotation.spotlightColor) ?? StudioAnnotation.defaultSpotlightColor
            resolved.spotlightOpacity = annotation.spotlightOpacity.isFinite
                ? StudioCanvasMath.clamped(annotation.spotlightOpacity, 0, 1) : StudioAnnotation.defaultSpotlightOpacity
            resolved.spotlightIncludeBackground = annotation.spotlightIncludeBackground
            return resolved
        }
        if StudioAnnotationKind.isMedia(annotation.kind) {
            resolved.mediaSourceId = annotation.mediaSourceId
            resolved.opacity *= StudioCanvasMath.clamped(annotation.mediaOpacity, 0, 1)
            resolved.radius = min(StudioCanvasMath.clamped(annotation.cornerRadius, 0, 0.5) * shortSide, rect.width / 2, rect.height / 2)
            resolved.shadow = annotation.shadow
            return resolved
        }
        if annotation.kind == StudioAnnotationKind.redact {
            resolved.redactStyle = annotation.redactStyle
            resolved.redactAmount = redactAmount(style: annotation.redactStyle, level: annotation.redactLevel, shortSide: shortSide)
            return resolved
        }
        let scale = StudioCanvasMath.clamped(annotation.scale, minimumScale, maximumScale)
        resolved.stroke = shortSide * sizes(annotation.size).stroke * scale
        if annotation.kind == StudioAnnotationKind.rectangle {
            resolved.radius = min(StudioCanvasMath.clamped(annotation.cornerRadius, 0, maximumCornerRadius) * shortSide, rect.width / 2, rect.height / 2)
        }
        resolved.shapeFill = StudioAnnotationKind.isFillable(annotation.kind) ? customColor(annotation.shapeFill) ?? "" : ""
        resolved.shapeFillOpacity = StudioCanvasMath.clamped(annotation.shapeFillOpacity, 0, 1)
        if annotation.kind == StudioAnnotationKind.star {
            resolved.starPoints = ShapeGeometry.clampedStarPoints(annotation.starPoints)
            resolved.starInnerRatio = Double(ShapeGeometry.clampedStarInnerRatio(annotation.starInnerRatio))
        } else if annotation.kind == StudioAnnotationKind.polygon {
            resolved.polygonSides = ShapeGeometry.clampedPolygonSides(annotation.polygonSides)
        }
        return resolved
    }

    static let maximumCornerRadius = 0.5

    /// The blur's standard deviation or the pixel cell's side, in canvas pixels. 0 for a solid one.
    static func redactAmount(style: StudioRedactStyle, level: StudioRedactLevel, shortSide: Double) -> Double {
        switch (style, level) {
        case (.blur, .light): return shortSide * 0.006
        case (.blur, .medium): return shortSide * 0.012
        case (.blur, .heavy): return shortSide * 0.022
        case (.pixelate, .light): return shortSide * 0.008
        case (.pixelate, .medium): return shortSide * 0.016
        case (.pixelate, .heavy): return shortSide * 0.028
        case (.solid, _): return 0
        }
    }

    /// Where an area is on the canvas and how opaque, or nil when it draws nothing: an empty one,
    /// or a screen one with none of it in view.
    private static func areaAndOpacity(
        _ annotation: StudioAnnotation,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> (StudioRect, Double)? {
        let centerX = StudioCanvasMath.clamped(annotation.x, 0, 1)
        let centerY = StudioCanvasMath.clamped(annotation.y, 0, 1)
        let sizeX = StudioCanvasMath.clamped(annotation.width, 0, 1)
        let sizeY = StudioCanvasMath.clamped(annotation.height, 0, 1)
        guard sizeX > 0, sizeY > 0 else { return nil }
        let lowX = centerX - sizeX / 2
        let lowY = centerY - sizeY / 2
        let highX = centerX + sizeX / 2
        let highY = centerY + sizeY / 2
        if annotation.attach == .frame {
            return (StudioRect(x: lowX * canvasWidth, y: lowY * canvasHeight, width: sizeX * canvasWidth, height: sizeY * canvasHeight), 1)
        }
        guard let screen = frame.screen else { return nil }
        let source = screen.source
        let rotation = annotation.kind == StudioAnnotationKind.spotlight ? 0 : normalizeRotation(annotation.rotation)
        guard source.width > 0, source.height > 0 else {
            return nil
        }
        if rotation == 0 && (!(lowX < source.x + source.width && highX > source.x)
            || !(lowY < source.y + source.height && highY > source.y)) { return nil }
        let rect = StudioRect(
            x: screen.rect.x + (lowX - source.x) / source.width * screen.rect.width,
            y: screen.rect.y + (lowY - source.y) / source.height * screen.rect.height,
            width: sizeX / source.width * screen.rect.width,
            height: sizeY / source.height * screen.rect.height
        )
        if rotation != 0 {
            let center = StudioAnnotationPoint(x: rect.x + rect.width / 2, y: rect.y + rect.height / 2)
            let corners = [
                StudioAnnotationPoint(x: rect.x, y: rect.y), StudioAnnotationPoint(x: rect.maxX, y: rect.y),
                StudioAnnotationPoint(x: rect.maxX, y: rect.maxY), StudioAnnotationPoint(x: rect.x, y: rect.maxY),
            ].map { rotate($0, around: center, degrees: rotation) }
            if corners.map(\.x).max()! <= screen.rect.x || corners.map(\.x).min()! >= screen.rect.maxX
                || corners.map(\.y).max()! <= screen.rect.y || corners.map(\.y).min()! >= screen.rect.maxY { return nil }
        }
        return (rect, screen.opacity)
    }

    /// The center and size that keep an area where it is in the picture once it is fixed to
    /// `attach`. Nil where it is not in the picture to begin with, or the frame has no screen.
    static func areaWhenAttached(
        _ annotation: StudioAnnotation,
        to attach: StudioAnnotationAttach,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> (x: Double, y: Double, width: Double, height: Double)? {
        guard attach != annotation.attach,
              let (rect, _) = areaAndOpacity(annotation, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight),
              let low = unclampedPoint(at: StudioAnnotationPoint(x: rect.x, y: rect.y), attach: attach, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight),
              let high = unclampedPoint(at: StudioAnnotationPoint(x: rect.maxX, y: rect.maxY), attach: attach, frame: frame, canvasWidth: canvasWidth, canvasHeight: canvasHeight) else {
            return nil
        }
        return (
            StudioCanvasMath.clamped((low.x + high.x) / 2, 0, 1),
            StudioCanvasMath.clamped((low.y + high.y) / 2, 0, 1),
            StudioCanvasMath.clamped(high.x - low.x, 0, 1),
            StudioCanvasMath.clamped(high.y - low.y, 0, 1)
        )
    }

    /// Where an emoji whose text measures `textWidth` by `textHeight` is drawn: centered on its
    /// anchor and pushed back inside the canvas, its top and left last.
    static func layoutEmoji(
        _ resolved: StudioResolvedAnnotation,
        textWidth: Double,
        textHeight: Double,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioRect {
        let x = max(0, min(resolved.anchor.x - textWidth / 2, canvasWidth - textWidth))
        let y = max(0, min(resolved.anchor.y - textHeight / 2, canvasHeight - textHeight))
        return StudioRect(x: x, y: y, width: textWidth, height: textHeight)
    }

    /// How far down an emoji's shadow is moved, in canvas pixels.
    static func emojiShadowOffset(font: Double) -> Double { font * 0.04 }

    /// The standard deviation of the blur of an emoji's shadow, in canvas pixels.
    static func emojiShadowSigma(font: Double) -> Double { font * 0.06 }

    static let emojiShadowOpacity = 0.45

    /// The box of a callout or a text whose text measures `textWidth` by `textHeight`. The box of an
    /// oval or a thought callout is the bounds of its outline, larger than the padded text by what
    /// the shape takes from its corners, with the text centered in it. Only a rectangle has a
    /// `pointer` here: the others carry their tail, or their trailing circles, in the outline.
    static func layoutBox(
        _ resolved: StudioResolvedAnnotation,
        textWidth: Double,
        textHeight: Double,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> StudioAnnotationBox {
        let padX = resolved.font * padXInFonts
        let padY = resolved.font * padYInFonts
        let textShare = Double(resolved.calloutShape.textFraction)
        let paddedWidth = textWidth + 2 * padX
        let paddedHeight = textHeight + 2 * padY
        let width = paddedWidth / textShare
        let height = paddedHeight / textShare

        // The lower bound last: a box larger than the canvas keeps its top and left in view.
        let x = max(0, min(resolved.boxCenter.x - width / 2, canvasWidth - width))
        let y = max(0, min(resolved.boxCenter.y - height / 2, canvasHeight - height))
        let box = StudioRect(x: x, y: y, width: width, height: height)
        let textRect = StudioRect(
            x: x + padX + (width - paddedWidth) / 2,
            y: y + padY + (height - paddedHeight) / 2,
            width: textWidth,
            height: textHeight
        )
        let anchor = resolved.anchor
        let isInside = anchor.x >= x && anchor.x <= x + width && anchor.y >= y && anchor.y <= y + height
        guard resolved.kind == StudioAnnotationKind.callout, resolved.calloutShape == .rectangle, !isInside else {
            return StudioAnnotationBox(box: box, textRect: textRect, pointer: nil)
        }

        let dx = max(x - anchor.x, anchor.x - (x + width), 0)
        let dy = max(y - anchor.y, anchor.y - (y + height), 0)
        let radius = resolved.radius
        let mostHalf = resolved.font * pointerHalfBaseInFonts
        if dy >= dx {
            let edge = anchor.y < y ? y : y + height
            let half = min(mostHalf, max(0, width / 2 - radius))
            let along = max(x + radius + half, min(anchor.x, x + width - radius - half))
            return StudioAnnotationBox(box: box, textRect: textRect, pointer: (
                StudioAnnotationPoint(x: along - half, y: edge),
                StudioAnnotationPoint(x: along + half, y: edge)
            ))
        }
        let edge = anchor.x < x ? x : x + width
        let half = min(mostHalf, max(0, height / 2 - radius))
        let along = max(y + radius + half, min(anchor.y, y + height - radius - half))
        return StudioAnnotationBox(box: box, textRect: textRect, pointer: (
            StudioAnnotationPoint(x: edge, y: along - half),
            StudioAnnotationPoint(x: edge, y: along + half)
        ))
    }

    /// Preset effects need a continuous outline around the box and tail. Only a solid rectangle
    /// uses the original separate triangle; other callouts use the screenshot editor's contour.
    static func calloutOutline(_ resolved: StudioResolvedAnnotation, box: StudioRect) -> CGPath? {
        guard resolved.kind == StudioAnnotationKind.callout, resolved.calloutShape != .rectangle || resolved.effect != nil else { return nil }
        return CalloutGeometry.path(
            body: CGRect(x: box.x, y: box.y, width: box.width, height: box.height),
            tip: CGPoint(x: resolved.anchor.x, y: resolved.anchor.y),
            cornerRadius: CGFloat(resolved.radius),
            pointerWidth: CGFloat(2 * resolved.font * pointerHalfBaseInFonts),
            shape: resolved.calloutShape
        )
    }

    /// True when `text` has nothing to show, by the list in section 6.10. Not Foundation's
    /// white space, which is not the same as .NET's, and the same project has to draw the same
    /// boxes on both.
    static func isBlank(_ text: String) -> Bool {
        text.unicodeScalars.allSatisfy { scalar in
            switch scalar.value {
            case 0x09...0x0D, 0x20, 0x85, 0xA0, 0x1680, 0x2000...0x200B, 0x2028, 0x2029, 0x202F, 0x205F, 0x3000:
                return true
            default:
                return false
            }
        }
    }

    private static func anchorAndOpacity(
        _ annotation: StudioAnnotation,
        frame: StudioResolvedFrame,
        canvasWidth: Double,
        canvasHeight: Double
    ) -> (StudioAnnotationPoint, Double)? {
        let x = StudioCanvasMath.clamped(annotation.x, 0, 1)
        let y = StudioCanvasMath.clamped(annotation.y, 0, 1)
        if annotation.attach == .frame {
            return (StudioAnnotationPoint(x: x * canvasWidth, y: y * canvasHeight), 1)
        }
        guard let screen = frame.screen else { return nil }
        let source = screen.source
        guard source.width > 0, source.height > 0,
              x >= source.x, x <= source.x + source.width,
              y >= source.y, y <= source.y + source.height else {
            return nil
        }
        return (
            StudioAnnotationPoint(
                x: screen.rect.x + (x - source.x) / source.width * screen.rect.width,
                y: screen.rect.y + (y - source.y) / source.height * screen.rect.height
            ),
            screen.opacity
        )
    }

    static let minimumScale = 0.5
    static let maximumScale = 3.0

    /// The colors `annotation` is drawn in: its own where it has them, and otherwise its style's.
    static func effectiveColors(_ annotation: StudioAnnotation) -> (fill: String, text: String) {
        if annotation.kind == StudioAnnotationKind.pointer {
            return (customColor(annotation.fill) ?? pointerFill, customColor(annotation.textColor) ?? pointerOutline)
        }
        let style = colors(annotation.style)
        let gradient = annotation.hasGradientStroke ? annotation.strokeGradient : nil
        return (gradient?.start ?? customColor(annotation.fill) ?? style.fill, customColor(annotation.textColor) ?? style.text)
    }

    /// `text` in capitals when it is `#RRGGBB`. Nil for anything else, which leaves the style's color.
    static func customColor(_ text: String) -> String? {
        let characters = Array(text.utf8)
        guard characters.count == 7, characters[0] == UInt8(ascii: "#"),
              characters.dropFirst().allSatisfy({ $0 < 128 && Character(UnicodeScalar($0)).isHexDigit }) else {
            return nil
        }
        return text.uppercased()
    }

    /// The colors a style gives, which the pickers show until they are changed.
    static func colors(_ style: StudioAnnotationStyle) -> (fill: String, text: String) {
        switch style {
        case .red: return ("#FF453A", "#FFFFFF")
        case .blue: return ("#0A84FF", "#FFFFFF")
        case .yellow: return ("#FFD60A", "#1C1C1E")
        case .white: return ("#FFFFFF", "#1C1C1E")
        case .dark: return ("#1C1C1E", "#FFFFFF")
        case .lagoon: return (StrokeGradient.lagoon.stops.start, "#FFFFFF")
        case .berry: return (StrokeGradient.berry.stops.start, "#FFFFFF")
        case .sunrise: return (StrokeGradient.sunrise.stops.start, "#192441")
        case .sticker: return ("#5842B7", "#FFFFFF")
        case .neon: return ("#BCF643", "#192441")
        }
    }

    private static func sizes(_ size: StudioAnnotationSize) -> (font: Double, stroke: Double) {
        switch size {
        case .small: return (0.028, 0.006)
        case .medium: return (0.036, 0.009)
        case .large: return (0.05, 0.013)
        }
    }

    /// A pointer's fill and outline when it has none of its own.
    static let pointerFill = "#FFFFFF"
    static let pointerOutline = "#000000"

    /// A pointer's outline width, as a share of its side.
    static let pointerOutlineInSides = 0.04

    /// A pointer's shadow: black at this opacity, blurred by and moved down and right by the
    /// outline width, whichever way the pointer is turned.
    static let pointerShadowOpacity = 0.35

    /// A pointer's side at a scale of 1, in canvas short sides.
    static func pointerShare(_ size: StudioAnnotationSize) -> Double {
        switch size {
        case .small: return 0.035
        case .medium: return 0.05
        case .large: return 0.075
        }
    }

    /// The corners of a pointer on the canvas, unturned: the screenshot editor's outline with its
    /// hotspot on `anchor` and `side` pixels to the unit square.
    static func pointerOutline(anchor: StudioAnnotationPoint, style: PointerAnnotationStyle, side: Double) -> [StudioAnnotationPoint] {
        let hotspot = PointerGeometry.hotspot(for: style)
        return PointerGeometry.outline(for: style).map {
            StudioAnnotationPoint(x: anchor.x + (Double($0.x) - Double(hotspot.x)) * side,
                                  y: anchor.y + (Double($0.y) - Double(hotspot.y)) * side)
        }
    }

    /// The unit square a pointer is drawn in, unturned, with its hotspot on `anchor`.
    static func pointerSquare(anchor: StudioAnnotationPoint, style: PointerAnnotationStyle, side: Double) -> StudioRect {
        let hotspot = PointerGeometry.hotspot(for: style)
        return StudioRect(x: anchor.x - Double(hotspot.x) * side, y: anchor.y - Double(hotspot.y) * side, width: side, height: side)
    }

    /// The box that holds a pointer's outline, unturned, which the preview takes hold of.
    static func pointerBounds(anchor: StudioAnnotationPoint, style: PointerAnnotationStyle, side: Double) -> StudioRect {
        let corners = pointerOutline(anchor: anchor, style: style, side: side)
        let minX = corners.map(\.x).min() ?? anchor.x
        let maxX = corners.map(\.x).max() ?? anchor.x
        let minY = corners.map(\.y).min() ?? anchor.y
        let maxY = corners.map(\.y).max() ?? anchor.y
        return StudioRect(x: minX, y: minY, width: maxX - minX, height: maxY - minY)
    }

    /// An emoji's font, in canvas short sides, before its scale.
    private static func emojiFontShare(_ size: StudioAnnotationSize) -> Double {
        switch size {
        case .small: return 0.06
        case .medium: return 0.09
        case .large: return 0.13
        }
    }
}

// MARK: - Clipboard interchange

enum StudioAnnotationTransferError: LocalizedError {
    case invalid
    case tooLarge
    case noPlayback
    case noRoom
    /// Another spotlight on the clip already shows for part of that time.
    case spotlightOverlap

    var errorDescription: String? {
        switch self {
        case .invalid: return "The clipboard does not contain a supported Studio annotation. Copy it again in Studio."
        case .tooLarge: return "This annotation exceeds the 1 MiB clipboard limit."
        case .noPlayback: return "This annotation has no remaining playback duration to copy."
        case .noRoom: return StudioEditorModel.noRoomForAnnotationMessage
        case .spotlightOverlap: return L10n.text("StudioSpotlightOverlap")
        }
    }
}

struct StudioAnnotationTransfer: Codable, Equatable, Sendable {
    static let format = "com.tinyclips.studio.annotation.v1"
    static let maximumBytes = 1_048_576

    let version: Int
    let annotation: StudioAnnotation
    let outputDurationSeconds: Double

    init(annotation: StudioAnnotation, outputDurationSeconds: Double) {
        version = 1
        self.annotation = annotation
        self.outputDurationSeconds = outputDurationSeconds
    }

    func encoded() throws -> Data {
        let data = try StudioJSON.makeEncoder().encode(self)
        _ = try Self.decode(data)
        return data
    }

    static func decode(_ data: Data) throws -> Self {
        guard data.count <= maximumBytes else { throw StudioAnnotationTransferError.tooLarge }
        let fields: [String: StudioJSONValue]
        do { fields = try StudioJSON.makeDecoder().decode([String: StudioJSONValue].self, from: data) }
        catch { throw StudioAnnotationTransferError.invalid }
        guard fields["version"] == .number(1),
              case .number(let duration) = fields["outputDurationSeconds"], duration.isFinite, duration > 0,
              case .object(let annotation) = fields["annotation"] else {
            throw StudioAnnotationTransferError.invalid
        }
        for key in ["id", "kind", "attach", "text", "style", "size", "fill", "textColor", "shapeFill", "redactStyle", "redactLevel"] {
            guard case .string = annotation[key] else { throw StudioAnnotationTransferError.invalid }
        }
        guard case .string(let kind) = annotation["kind"], StudioAnnotationKind.isKnown(kind),
              !StudioAnnotationKind.isMedia(kind),
              case .string(let attach) = annotation["attach"], StudioAnnotationAttach(rawValue: attach) != nil,
              case .string(let style) = annotation["style"], StudioAnnotationStyle(rawValue: style) != nil,
              case .string(let size) = annotation["size"], StudioAnnotationSize(rawValue: size) != nil,
              case .string(let redactStyle) = annotation["redactStyle"], StudioRedactStyle(rawValue: redactStyle) != nil,
              case .string(let redactLevel) = annotation["redactLevel"], StudioRedactLevel(rawValue: redactLevel) != nil,
              case .bool = annotation["shadow"] else { throw StudioAnnotationTransferError.invalid }
        if let optics = annotation["glassOptics"] {
            guard case .bool = optics else { throw StudioAnnotationTransferError.invalid }
        }
        for key in ["zoom", "diameter", "starPoints", "starInnerRatio", "polygonSides", "fillOpacity", "fadeIn", "fadeOut", "arrowBend"] where annotation[key] != nil {
            guard case .number(let value) = annotation[key], value.isFinite else { throw StudioAnnotationTransferError.invalid }
        }
        if let pointerStyle = annotation["pointerStyle"] {
            guard case .string(let name) = pointerStyle, PointerAnnotationStyle(rawValue: name) != nil else {
                throw StudioAnnotationTransferError.invalid
            }
        }
        if let calloutShape = annotation["calloutShape"] {
            guard case .string(let name) = calloutShape, CalloutShape(rawValue: name) != nil else {
                throw StudioAnnotationTransferError.invalid
            }
        }
        if let spotlightShape = annotation["spotlightShape"] {
            guard case .string(let name) = spotlightShape, StudioSpotlightShape(rawValue: name) != nil else {
                throw StudioAnnotationTransferError.invalid
            }
        }
        if let spotlightColor = annotation["spotlightColor"] {
            guard case .string(let color) = spotlightColor, StudioAnnotationGeometry.customColor(color) != nil else {
                throw StudioAnnotationTransferError.invalid
            }
        }
        if let spotlightOpacity = annotation["spotlightOpacity"] {
            guard case .number(let value) = spotlightOpacity, value.isFinite, value >= 0, value <= 1 else {
                throw StudioAnnotationTransferError.invalid
            }
        }
        if let includeBackground = annotation["spotlightIncludeBackground"] {
            guard case .bool = includeBackground else { throw StudioAnnotationTransferError.invalid }
        }
        var numbers: [String: Double] = [:]
        for key in ["start", "end", "x", "y", "offsetX", "offsetY", "scale", "rotation", "width", "height", "cornerRadius", "shapeFillOpacity"] {
            guard case .number(let value) = annotation[key], value.isFinite else { throw StudioAnnotationTransferError.invalid }
            numbers[key] = value
        }
        guard let start = numbers["start"], let end = numbers["end"], end > start else {
            throw StudioAnnotationTransferError.invalid
        }
        do { return try StudioJSON.makeDecoder().decode(Self.self, from: data) }
        catch { throw StudioAnnotationTransferError.invalid }
    }
}

// MARK: - Editing

/// What an edit to an annotation did: whether the project changed, and where the annotation is in
/// the list afterwards. The index is nil when there is no such annotation, which is also the case
/// once it has been deleted.
struct StudioAnnotationEditResult: Equatable, Sendable {
    var changed: Bool
    var index: Int?
    /// The edit was not made because a spotlight would show at the same time as another one.
    var spotlightOverlap = false
}

// Annotations use source time and may overlap. List order is bottom first within lenses and markup.
extension StudioEditorModel {
    /// The shortest annotation the editor makes, in seconds of the recording.
    static let minimumAnnotationDuration = 0.1

    /// How long an annotation lasts when it is added, in seconds, where there is room for it.
    static let newAnnotationDuration = 3.0

    /// What a callout or a text box says when it is added.
    static let newAnnotationText = "Your text"

    /// What an emoji shows when it is added.
    static let newEmoji = "\u{1F44D}"

    /// How far a copy of an annotation is moved from the original, right and down, normalized.
    static let duplicateNudge = 0.02

    var canAddAnnotation: Bool { sourceDuration >= Self.minimumAnnotationDuration }

    /// Section 6.10: whether a spotlight showing from `start` to `end` would show at the same time
    /// as a spotlight in `annotations` other than the one at `excluding`. The ranges are half-open,
    /// so one may start where another ends.
    static func spotlightOverlaps(_ annotations: [StudioAnnotation], start: Double, end: Double, excluding: Int? = nil) -> Bool {
        annotations.indices.contains { index in
            index != excluding && annotations[index].kind == StudioAnnotationKind.spotlight
                && start < annotations[index].end && annotations[index].start < end
        }
    }

    /// Whether any two spotlights in `annotations` show at the same time, which no editor makes.
    static func hasOverlappingSpotlights(_ annotations: [StudioAnnotation]) -> Bool {
        annotations.indices.contains { index in
            annotations[index].kind == StudioAnnotationKind.spotlight
                && spotlightOverlaps(annotations, start: annotations[index].start, end: annotations[index].end, excluding: index)
        }
    }

    private func hasAnnotation(_ index: Int) -> Bool {
        project.overlays.annotations.indices.contains(index)
    }

    func annotationTransfer(at index: Int) throws -> StudioAnnotationTransfer {
        guard hasAnnotation(index) else { throw StudioAnnotationTransferError.invalid }
        let annotation = project.overlays.annotations[index]
        let duration = timeMap.sourceToOutput(annotation.end) - timeMap.sourceToOutput(annotation.start)
        guard duration.isFinite, duration > 0 else { throw StudioAnnotationTransferError.noPlayback }
        let transfer = StudioAnnotationTransfer(annotation: annotation, outputDurationSeconds: duration)
        _ = try transfer.encoded()
        return transfer
    }

    func annotationPasteStart(at sourceTime: Double) -> Double {
        timeMap.outputToSource(timeMap.sourceToOutput(sourceTime))
    }

    mutating func pasteAnnotation(_ transfer: StudioAnnotationTransfer, at sourceTime: Double) throws -> StudioAnnotationEditResult {
        _ = try transfer.encoded()
        guard sourceTime.isFinite else { throw StudioAnnotationTransferError.noRoom }
        let map = timeMap
        let outputStart = map.sourceToOutput(sourceTime)
        let outputEnd = min(map.outputDuration, outputStart + transfer.outputDurationSeconds)
        let start = map.outputToSource(outputStart)
        // An end on a cut boundary belongs to the preceding kept piece, not the next frame.
        var end = map.outputToSource(outputEnd)
        var elapsed = 0.0
        for piece in map.pieces {
            elapsed += piece.outputDuration
            if abs(outputEnd - elapsed) < 1e-9 {
                end = piece.end
                break
            }
        }
        guard outputEnd > outputStart, end - start >= Self.minimumAnnotationDuration - 1e-9 else {
            throw StudioAnnotationTransferError.noRoom
        }
        var copy = transfer.annotation
        if copy.kind == StudioAnnotationKind.spotlight,
           Self.spotlightOverlaps(project.overlays.annotations, start: start, end: end) {
            throw StudioAnnotationTransferError.spotlightOverlap
        }
        copy.id = UUID().uuidString.lowercased()
        copy.start = start
        copy.end = end
        mutate { $0.overlays.annotations.append(copy) }
        return StudioAnnotationEditResult(changed: true, index: project.overlays.annotations.count - 1)
    }

    /// Adds an annotation at `sourceTime`, on top of the others. Text is fixed to the frame, and an
    /// arrow, a line, a pointer and a callout to the screen, unless the frame has no screen then. It
    /// goes in the middle of what is in view. A pointer looks as `pointerStyle` says and has a shadow.
    /// An image or a video names `mediaSource`, of its own kind. A video starts `mediaStart` seconds
    /// into its file and shows for as long as it plays from there on the clip's edited clock, up to
    /// the clip's end.
    mutating func addAnnotation(kind: String, at sourceTime: Double, events: StudioEvents?,
                                pointerStyle: PointerAnnotationStyle = .arrow,
                                mediaSource: StudioOverlaySource? = nil,
                                mediaStart: Double = 0) -> StudioAnnotationEditResult {
        guard canAddAnnotation, sourceTime.isFinite else { return StudioAnnotationEditResult(changed: false, index: nil) }
        guard !StudioAnnotationKind.isMedia(kind)
                || mediaSource.map({ $0.kind?.rawValue == kind && canRegisterMedia($0) }) == true else {
            return StudioAnnotationEditResult(changed: false, index: nil)
        }
        let start = min(max(0, sourceTime), sourceDuration - Self.minimumAnnotationDuration)
        let canvas = StudioCanvasMath.naturalCanvas(project: project)
        let frame = StudioLayoutResolver.resolve(project: project, time: start, canvasWidth: canvas.width, canvasHeight: canvas.height, events: events)
        let isLens = kind == StudioAnnotationKind.magnify
        let canAttach = isLens ? (frame.screen?.opacity ?? 0) > 0 : frame.screen != nil
        let attach: StudioAnnotationAttach = kind != StudioAnnotationKind.text && kind != StudioAnnotationKind.spotlight && canAttach ? .screen : .frame
        let point = StudioAnnotationGeometry.centerInView(attach: attach, frame: frame)
        let isArea = StudioAnnotationKind.isArea(kind)
        let style: StudioAnnotationStyle
        switch kind {
        case StudioAnnotationKind.callout, StudioAnnotationKind.redact: style = .dark
        case StudioAnnotationKind.text: style = .white
        default: style = .red
        }
        var annotation = StudioAnnotation(
            id: UUID().uuidString.lowercased(),
            kind: kind,
            attach: attach,
            start: start,
            end: min(start + Self.newAnnotationDuration, sourceDuration),
            x: point.x,
            y: point.y,
            text: StudioAnnotationKind.isStroke(kind) || kind == StudioAnnotationKind.pointer || isArea || isLens ? "" : kind == StudioAnnotationKind.emoji ? Self.newEmoji : Self.newAnnotationText,
            style: style,
            shadow: kind == StudioAnnotationKind.pointer,
            mediaSourceId: mediaSource?.id,
            pointerStyle: kind == StudioAnnotationKind.pointer ? pointerStyle : .arrow
        )
        if isArea {
            // A share of what is in view, so it looks the same size however far in a zoom is.
            var viewWidth = 1.0, viewHeight = 1.0
            if attach == .screen, let source = frame.screen?.source {
                viewWidth = source.width
                viewHeight = source.height
            }
            if let mediaSource, let ratio = Self.mediaHeightPerWidth(source: mediaSource, attach: attach, project: project) {
                annotation.width = StudioCanvasMath.clamped(0.25, Self.minimumAreaSize, Self.mediaWidthMaximum(ratio))
                annotation.height = StudioCanvasMath.clamped(annotation.width * ratio, Self.minimumAreaSize, 1)
            } else if StudioAnnotationKind.isShape(kind) {
                let pixels = StudioAnnotationGeometry.areaReferenceSize(
                    attach: attach, frame: frame, canvasWidth: canvas.width, canvasHeight: canvas.height)
                let preferred = StudioAnnotation.defaultHeight * min(viewWidth * pixels.width, viewHeight * pixels.height)
                // Limit one pixel length, not the two stored shares independently, to avoid stretching the shape.
                let minimum = Self.minimumAreaSize * max(pixels.width, pixels.height)
                let side = min(pixels.width, pixels.height, max(minimum, preferred))
                annotation.width = side / pixels.width
                annotation.height = side / pixels.height
            } else {
                annotation.width = StudioCanvasMath.clamped(StudioAnnotation.defaultWidth * viewWidth, Self.minimumAreaSize, 1)
                annotation.height = StudioCanvasMath.clamped(StudioAnnotation.defaultHeight * viewHeight, Self.minimumAreaSize, 1)
            }
        }
        if let duration = mediaSource?.playableDuration {
            annotation.mediaStart = mediaStart.isFinite
                ? StudioCanvasMath.clamped(mediaStart, 0, max(0, duration - Self.minimumAnnotationDuration))
                : 0
            let map = StudioTimeMap(sourceDuration: sourceDuration, edits: project.edits)
            let played = map.outputToSource(map.sourceToOutput(start) + duration - annotation.mediaStart)
            annotation.end = min(sourceDuration, max(played, start + Self.minimumAnnotationDuration))
        }
        annotation.applyMarkDefaults(project.canvas.markDefaults)
        if kind == StudioAnnotationKind.spotlight,
           Self.spotlightOverlaps(project.overlays.annotations, start: annotation.start, end: annotation.end) {
            return StudioAnnotationEditResult(changed: false, index: nil, spotlightOverlap: true)
        }
        if let mediaSource {
            mutate({ $0.overlays.annotations.append(annotation) }, manifest: { manifest in
                // The registry is the project's, and an image or a video makes the project version 4.
                if manifest.overlaySources?.contains(where: { $0.id == mediaSource.id }) != true {
                    manifest.overlaySources = (manifest.overlaySources ?? []) + [mediaSource]
                }
                manifest.schemaVersion = max(StudioOverlaySource.minimumSchemaVersion, manifest.schemaVersion)
            })
        } else {
            mutate { $0.overlays.annotations.append(annotation) }
        }
        return StudioAnnotationEditResult(changed: true, index: project.overlays.annotations.count - 1)
    }

    /// Whether an image or a video can be added that names `source`: only to a timeline project,
    /// which becomes version 4 (section 6.10). A single recording is converted by the view model
    /// first. A video must have a length, and a source that is already registered must be the same file.
    private func canRegisterMedia(_ source: StudioOverlaySource) -> Bool {
        guard manifest.schemaVersion >= 2, source.kind == .image || source.playableDuration != nil else { return false }
        guard let registered = manifest.overlaySources?.first(where: { $0.id == source.id }) else { return true }
        return registered == source
    }

    mutating func removeAnnotation(at index: Int) -> StudioAnnotationEditResult {
        guard hasAnnotation(index) else { return StudioAnnotationEditResult(changed: false, index: nil) }
        mutate { $0.overlays.annotations.remove(at: index) }
        return StudioAnnotationEditResult(changed: true, index: nil)
    }

    /// Puts a copy of an annotation, with an id of its own and the same timing, directly above it,
    /// moved a little right and down so both can be seen. In the numbers of what it is fixed to: the
    /// recording for the screen, the canvas for the frame.
    mutating func duplicateAnnotation(at index: Int) -> StudioAnnotationEditResult {
        guard hasAnnotation(index) else { return StudioAnnotationEditResult(changed: false, index: nil) }
        var copy = project.overlays.annotations[index]
        if copy.kind == StudioAnnotationKind.spotlight,
           Self.spotlightOverlaps(project.overlays.annotations, start: copy.start, end: copy.end) {
            return StudioAnnotationEditResult(changed: false, index: index, spotlightOverlap: true)
        }
        copy.id = UUID().uuidString.lowercased()
        copy.x = StudioCanvasMath.clamped((copy.x.isFinite ? copy.x : 0) + Self.duplicateNudge, 0, 1)
        copy.y = StudioCanvasMath.clamped((copy.y.isFinite ? copy.y : 0) + Self.duplicateNudge, 0, 1)
        endAnnotationTyping()
        endAnnotationColorChoice()
        mutate { $0.overlays.annotations.insert(copy, at: index + 1) }
        return StudioAnnotationEditResult(changed: true, index: index + 1)
    }

    /// One edit to one annotation.
    private mutating func editAnnotation(at index: Int, _ change: (inout StudioAnnotation) -> Void) -> StudioAnnotationEditResult {
        guard hasAnnotation(index) else { return StudioAnnotationEditResult(changed: false, index: nil) }
        let before = project.overlays.annotations[index]
        mutate { change(&$0.overlays.annotations[index]) }
        return StudioAnnotationEditResult(changed: project.overlays.annotations[index] != before, index: index)
    }

    private func annotationUnchanged(_ index: Int) -> StudioAnnotationEditResult {
        StudioAnnotationEditResult(changed: false, index: hasAnnotation(index) ? index : nil)
    }

    /// The same bounds for transient lane feedback and the committed edit.
    static func annotationTiming(_ annotation: StudioAnnotation, part: StudioLaneBlockPart, time: Double, duration: Double) -> StudioTimeRange {
        switch part {
        case .start:
            return StudioTimeRange(start: max(0, min(time, annotation.end - minimumAnnotationDuration)), end: annotation.end)
        case .end:
            return StudioTimeRange(start: annotation.start, end: min(duration, max(time, annotation.start + minimumAnnotationDuration)))
        case .body:
            let length = annotation.end - annotation.start
            let start = max(0, min(time, duration - length))
            return StudioTimeRange(start: start, end: start + length)
        }
    }

    private mutating func retimeAnnotation(at index: Int, part: StudioLaneBlockPart, to sourceTime: Double) -> StudioAnnotationEditResult {
        guard sourceTime.isFinite, hasAnnotation(index) else { return annotationUnchanged(index) }
        let annotation = project.overlays.annotations[index]
        let range = Self.annotationTiming(annotation, part: part, time: sourceTime, duration: sourceDuration)
        // A spotlight keeps its timing rather than show at the same time as another one.
        if annotation.kind == StudioAnnotationKind.spotlight,
           Self.spotlightOverlaps(project.overlays.annotations, start: range.start, end: range.end, excluding: index) {
            return StudioAnnotationEditResult(changed: false, index: index, spotlightOverlap: true)
        }
        return editAnnotation(at: index) {
            $0.start = range.start
            $0.end = range.end
        }
    }

    mutating func setAnnotationStart(at index: Int, to sourceTime: Double) -> StudioAnnotationEditResult {
        retimeAnnotation(at: index, part: .start, to: sourceTime)
    }

    mutating func setAnnotationEnd(at index: Int, to sourceTime: Double) -> StudioAnnotationEditResult {
        retimeAnnotation(at: index, part: .end, to: sourceTime)
    }

    mutating func moveAnnotation(at index: Int, to sourceTime: Double) -> StudioAnnotationEditResult {
        retimeAnnotation(at: index, part: .body, to: sourceTime)
    }

    /// Sets what a callout or a text box says. Text typed with no other edit in between is one
    /// undo step, until `endAnnotationTyping()`.
    mutating func setAnnotationText(at index: Int, to text: String) -> StudioAnnotationEditResult {
        guard hasAnnotation(index) else { return StudioAnnotationEditResult(changed: false, index: nil) }
        guard project.overlays.annotations[index].text != text else { return StudioAnnotationEditResult(changed: false, index: index) }
        if typingInAnnotation == index {
            applyWithoutUndoStep { $0.overlays.annotations[index].text = text }
        } else {
            mutate { $0.overlays.annotations[index].text = text }
        }
        typingInAnnotation = index
        return StudioAnnotationEditResult(changed: true, index: index)
    }

    /// Typing has stopped: what is typed from now on is another undo step.
    mutating func endAnnotationTyping() {
        typingInAnnotation = nil
    }

    /// A style is a set of colors, so choosing one takes back the colors chosen by hand.
    mutating func setAnnotationStyle(at index: Int, to style: StudioAnnotationStyle) -> StudioAnnotationEditResult {
        editAnnotation(at: index) {
            $0.style = style
            $0.strokeGradient = nil
            $0.fill = ""
            $0.textColor = ""
        }
    }

    mutating func setAnnotationGradient(at index: Int, to paint: MarkGradient?, inside: Bool) -> StudioAnnotationEditResult {
        editAnnotation(at: index) { mark in
            if inside {
                guard StudioAnnotationKind.isFillable(mark.kind) else { return }
                mark.fillGradient = paint
                mark.shapeFill = paint?.start ?? ""
            } else if mark.hasGradientStroke {
                mark.strokeGradient = paint?.custom
                if let preset = paint?.preset {
                    mark.style = preset.studioStyle
                    mark.fill = ""
                } else {
                    mark.fill = paint?.start ?? StudioAnnotationGeometry.effectiveColors(mark).fill
                }
            }
        }
    }

    /// The color of an arrow or a box, as `#RRGGBB`. A color picker hands over many on its way to
    /// the one that is meant, which are one undo step, as text being typed is.
    mutating func setAnnotationFill(at index: Int, to color: String) -> StudioAnnotationEditResult {
        setAnnotationColor(at: index, part: 0, to: color) { $0.fill = $1; $0.strokeGradient = nil }
    }

    /// The color of the text of a box, as `#RRGGBB`, in the same way.
    mutating func setAnnotationTextColor(at index: Int, to color: String) -> StudioAnnotationEditResult {
        setAnnotationColor(at: index, part: 1, to: color) { $0.textColor = $1 }
    }

    private mutating func setAnnotationColor(
        at index: Int,
        part: Int,
        to color: String,
        apply: (inout StudioAnnotation, String) -> Void
    ) -> StudioAnnotationEditResult {
        guard hasAnnotation(index), let color = StudioAnnotationGeometry.customColor(color) else { return annotationUnchanged(index) }
        let before = project.overlays.annotations[index]
        // The color it already has: a picker that says what it shows must not turn a style into a custom color.
        let effective = StudioAnnotationGeometry.effectiveColors(before)
        let current = part == 0 ? effective.fill : part == 1 ? effective.text : part == 2 ? before.shapeFill.uppercased()
            : StudioAnnotationGeometry.customColor(before.spotlightColor) ?? StudioAnnotation.defaultSpotlightColor
        let replacesGradient = part == 0 ? before.inkGradient != nil : part == 2 && before.fillGradient != nil
        guard color != current || replacesGradient else { return annotationUnchanged(index) }
        var after = before
        apply(&after, color)
        let marker = index * 4 + part
        if choosingColorInAnnotation == marker {
            applyWithoutUndoStep { $0.overlays.annotations[index] = after }
        } else {
            mutate { $0.overlays.annotations[index] = after }
        }
        choosingColorInAnnotation = marker
        return StudioAnnotationEditResult(changed: true, index: index)
    }

    /// A color has been chosen: the next one is another undo step.
    mutating func endAnnotationColorChoice() {
        choosingColorInAnnotation = nil
    }

    /// What the size of an annotation is multiplied by.
    mutating func setAnnotationScale(at index: Int, to scale: Double) -> StudioAnnotationEditResult {
        guard scale.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) {
            $0.scale = StudioCanvasMath.clamped(scale, StudioAnnotationGeometry.minimumScale, StudioAnnotationGeometry.maximumScale)
        }
    }

    mutating func setAnnotationArrowBend(at index: Int, to bend: Double) -> StudioAnnotationEditResult {
        guard bend.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) {
            if $0.kind == StudioAnnotationKind.arrow { $0.arrowBend = StudioCanvasMath.clamped(bend, -1, 1) }
        }
    }

    mutating func setAnnotationRotation(at index: Int, to rotation: Double) -> StudioAnnotationEditResult {
        guard rotation.isFinite, !isSpotlight(index) else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.rotation = StudioAnnotationGeometry.normalizeRotation(rotation) }
    }

    private func isSpotlight(_ index: Int) -> Bool {
        hasAnnotation(index) && project.overlays.annotations[index].kind == StudioAnnotationKind.spotlight
    }

    /// A spotlight's opening. Other kinds are left as they are.
    mutating func setAnnotationSpotlightShape(at index: Int, to shape: StudioSpotlightShape) -> StudioAnnotationEditResult {
        guard isSpotlight(index) else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.spotlightShape = shape }
    }

    /// A spotlight's tint, as `#RRGGBB`. A color picker's many colors on the way are one undo step.
    mutating func setAnnotationSpotlightColor(at index: Int, to color: String) -> StudioAnnotationEditResult {
        guard isSpotlight(index) else { return annotationUnchanged(index) }
        return setAnnotationColor(at: index, part: 3, to: color) { $0.spotlightColor = $1 }
    }

    /// How strongly a spotlight tints, 0 to 1.
    mutating func setAnnotationSpotlightOpacity(at index: Int, to opacity: Double) -> StudioAnnotationEditResult {
        guard opacity.isFinite, isSpotlight(index) else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.spotlightOpacity = StudioCanvasMath.clamped(opacity, 0, 1) }
    }

    /// Whether a spotlight's tint covers the background too, or only the screen and the camera.
    mutating func setAnnotationSpotlightIncludeBackground(at index: Int, to includes: Bool) -> StudioAnnotationEditResult {
        guard isSpotlight(index) else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.spotlightIncludeBackground = includes }
    }

    /// The smallest side the editor gives an area, normalized.
    static let minimumAreaSize = 0.01

    /// The width and height of a rectangle, an ellipse, or a redaction, normalized, about its center.
    mutating func setAnnotationSize(at index: Int, width: Double, height: Double) -> StudioAnnotationEditResult {
        guard width.isFinite, height.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) {
            $0.width = StudioCanvasMath.clamped(width, Self.minimumAreaSize, 1)
            $0.height = StudioCanvasMath.clamped(height, Self.minimumAreaSize, 1)
        }
    }

    /// How round a rectangle's corners are, in short sides of the canvas.
    mutating func setAnnotationCornerRadius(at index: Int, to radius: Double) -> StudioAnnotationEditResult {
        guard radius.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) {
            $0.cornerRadius = StudioCanvasMath.clamped(radius, 0, StudioAnnotationGeometry.maximumCornerRadius)
        }
    }

    /// The inside fill of a rectangle or an ellipse as `#RRGGBB`, a color picker's colors being one
    /// undo step as with the other colors, or "" for no fill, which is a step of its own.
    mutating func setAnnotationShapeFill(at index: Int, to color: String) -> StudioAnnotationEditResult {
        guard project.overlays.annotations.indices.contains(index),
              StudioAnnotationKind.isFillable(project.overlays.annotations[index].kind) else { return annotationUnchanged(index) }
        if color.isEmpty {
            endAnnotationColorChoice()
            return editAnnotation(at: index) { $0.shapeFill = ""; $0.fillGradient = nil }
        }
        return setAnnotationColor(at: index, part: 2, to: color) { $0.shapeFill = $1; $0.fillGradient = nil }
    }

    mutating func setAnnotationShapeFillOpacity(at index: Int, to opacity: Double) -> StudioAnnotationEditResult {
        guard opacity.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.shapeFillOpacity = StudioCanvasMath.clamped(opacity, 0, 1) }
    }

    /// How opaque a text box's fill, or a whole pointer or line, is, 0 to 1. Other kinds are left as they are.
    mutating func setAnnotationFillOpacity(at index: Int, to opacity: Double) -> StudioAnnotationEditResult {
        guard opacity.isFinite, project.overlays.annotations.indices.contains(index),
              [StudioAnnotationKind.text, StudioAnnotationKind.pointer, StudioAnnotationKind.line]
                  .contains(project.overlays.annotations[index].kind) else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.fillOpacity = StudioCanvasMath.clamped(opacity, 0, 1) }
    }

    mutating func setAnnotationMediaOpacity(at index: Int, to opacity: Double) -> StudioAnnotationEditResult {
        guard opacity.isFinite, project.overlays.annotations.indices.contains(index),
              StudioAnnotationKind.isMedia(project.overlays.annotations[index].kind) else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.mediaOpacity = StudioCanvasMath.clamped(opacity, 0, 1) }
    }

    /// How long an annotation fades in from its start, 0 to 3 seconds; 0 is no fade. A redaction
    /// never fades and is left as it is.
    mutating func setAnnotationFadeIn(at index: Int, to seconds: Double) -> StudioAnnotationEditResult {
        guard seconds.isFinite, project.overlays.annotations.indices.contains(index),
              project.overlays.annotations[index].kind != StudioAnnotationKind.redact else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.fadeIn = StudioAnnotationFade.clamped(seconds) }
    }

    /// How long an annotation fades out to its end, 0 to 3 seconds; 0 is no fade. A redaction
    /// never fades and is left as it is.
    mutating func setAnnotationFadeOut(at index: Int, to seconds: Double) -> StudioAnnotationEditResult {
        guard seconds.isFinite, project.overlays.annotations.indices.contains(index),
              project.overlays.annotations[index].kind != StudioAnnotationKind.redact else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.fadeOut = StudioAnnotationFade.clamped(seconds) }
    }

    /// An image's or a video's height for each unit of its width, in the normalized numbers it is
    /// placed in, so that it keeps its file's pixel aspect ratio on the canvas.
    func mediaHeightPerWidth(forAnnotationAt index: Int) -> Double? {
        guard project.overlays.annotations.indices.contains(index) else { return nil }
        let annotation = project.overlays.annotations[index]
        guard StudioAnnotationKind.isMedia(annotation.kind),
              let source = manifest.overlaySources?.first(where: { $0.id == annotation.mediaSourceId }) else { return nil }
        return Self.mediaHeightPerWidth(source: source, attach: annotation.attach, project: project)
    }

    /// The widest an image or a video can be while its height still fits.
    static func mediaWidthMaximum(_ heightPerWidth: Double) -> Double {
        max(minimumAreaSize, min(1, 1 / heightPerWidth))
    }

    /// The normalized height that keeps a file's pixel aspect for each unit of normalized width.
    /// A frame annotation is measured in the canvas, a screen one in the whole screen source.
    static func mediaHeightPerWidth(source: StudioOverlaySource, attach: StudioAnnotationAttach, project: StudioProject) -> Double? {
        guard source.width > 0, source.height > 0 else { return nil }
        let reference: (width: Double, height: Double)
        switch attach {
        case .frame:
            let canvas = StudioCanvasMath.naturalCanvas(project: project)
            reference = (canvas.width, canvas.height)
        case .screen:
            reference = (Double(project.sources.screen.width), Double(project.sources.screen.height))
        }
        guard reference.width > 0, reference.height > 0 else { return nil }
        return Double(source.height) / Double(source.width) * reference.width / reference.height
    }

    /// Sizes an image or a video by its width, with the height its file's aspect ratio gives. The
    /// width shrinks when that height would not fit.
    mutating func setAnnotationMediaWidth(at index: Int, to width: Double) -> StudioAnnotationEditResult {
        guard width.isFinite, let aspectRatio = mediaHeightPerWidth(forAnnotationAt: index) else { return annotationUnchanged(index) }
        let fitted = StudioCanvasMath.clamped(width, Self.minimumAreaSize, Self.mediaWidthMaximum(aspectRatio))
        return setAnnotationSize(at: index, width: fitted, height: fitted * aspectRatio)
    }

    /// The registered video a video annotation plays, when it has one with a length.
    func videoSource(forAnnotationAt index: Int) -> StudioOverlaySource? {
        guard project.overlays.annotations.indices.contains(index) else { return nil }
        let annotation = project.overlays.annotations[index]
        guard annotation.kind == StudioAnnotationKind.video,
              let source = manifest.overlaySources?.first(where: { $0.id == annotation.mediaSourceId }),
              source.playableDuration != nil else { return nil }
        return source
    }

    /// The second of its file a video starts on, kept inside the video (section 6.10).
    mutating func setAnnotationMediaStart(at index: Int, to seconds: Double) -> StudioAnnotationEditResult {
        guard seconds.isFinite, let duration = videoSource(forAnnotationAt: index)?.playableDuration else { return annotationUnchanged(index) }
        let latest = max(0, duration - Self.minimumAnnotationDuration)
        return editAnnotation(at: index) { $0.mediaStart = StudioCanvasMath.clamped(seconds, 0, latest) }
    }

    /// Whether a video plays again from its start second when it ends, or holds its last frame.
    mutating func setAnnotationMediaLoop(at index: Int, to loops: Bool) -> StudioAnnotationEditResult {
        guard videoSource(forAnnotationAt: index) != nil else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.mediaLoop = loops }
    }

    /// The look of a pointer: an arrow, a hand or a text cursor. Other kinds are left as they are.
    mutating func setAnnotationPointerStyle(at index: Int, to style: PointerAnnotationStyle) -> StudioAnnotationEditResult {
        guard hasAnnotation(index), project.overlays.annotations[index].kind == StudioAnnotationKind.pointer else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.pointerStyle = style }
    }

    /// A star's points, clamped to whole points the shape allows.
    mutating func setAnnotationStarPoints(at index: Int, to points: Double) -> StudioAnnotationEditResult {
        guard points.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.starPoints = Double(ShapeGeometry.clampedStarPoints(points)) }
    }

    /// How deep a star's notches go: the inner radius as a share of the outer one.
    mutating func setAnnotationStarInnerRatio(at index: Int, to ratio: Double) -> StudioAnnotationEditResult {
        guard ratio.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.starInnerRatio = Double(ShapeGeometry.clampedStarInnerRatio(ratio)) }
    }

    mutating func setAnnotationPolygonSides(at index: Int, to sides: Double) -> StudioAnnotationEditResult {
        guard sides.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) { $0.polygonSides = Double(ShapeGeometry.clampedPolygonSides(sides)) }
    }

    mutating func setAnnotationRedactStyle(at index: Int, to style: StudioRedactStyle) -> StudioAnnotationEditResult {
        editAnnotation(at: index) { $0.redactStyle = style }
    }

    mutating func setAnnotationRedactLevel(at index: Int, to level: StudioRedactLevel) -> StudioAnnotationEditResult {
        editAnnotation(at: index) { $0.redactLevel = level }
    }

    /// Small, medium, or large: the size of an annotation before its scale.
    mutating func setAnnotationSize(at index: Int, to size: StudioAnnotationSize) -> StudioAnnotationEditResult {
        editAnnotation(at: index) { $0.size = size }
    }

    /// Picks an emoji from a list, which is one undo step, and ends any typing in the text.
    mutating func setAnnotationEmoji(at index: Int, to emoji: String) -> StudioAnnotationEditResult {
        endAnnotationTyping()
        return editAnnotation(at: index) { $0.text = emoji }
    }

    /// Makes a text box a callout, or a callout a text box, leaving its text, colors and turn as
    /// they are and the box where it is in the picture at `sourceTime`. Other kinds are left as they are.
    mutating func setAnnotationKind(at index: Int, to kind: String, time sourceTime: Double, events: StudioEvents?) -> StudioAnnotationEditResult {
        guard hasAnnotation(index), kind == StudioAnnotationKind.text || kind == StudioAnnotationKind.callout else { return annotationUnchanged(index) }
        let canvas = StudioCanvasMath.naturalCanvas(project: project)
        let frame = StudioLayoutResolver.resolve(project: project, time: sourceTime, canvasWidth: canvas.width, canvasHeight: canvas.height, events: events)
        return editAnnotation(at: index) {
            $0 = StudioAnnotationGeometry.kindChanged($0, to: kind, frame: frame, canvasWidth: canvas.width, canvasHeight: canvas.height)
        }
    }

    /// The look of a text box or a callout, as the screenshot editor offers it: none, which is a text
    /// box, or a callout of one of its shapes. Between a text box and a callout its text, colors and
    /// turn stay and the box stays where it is in the picture at `sourceTime`; between shapes its
    /// box, point and offset stay too. It is one undo step. Other kinds are left as they are.
    mutating func setAnnotationCalloutStyle(at index: Int, to style: StudioCalloutStyle, time sourceTime: Double, events: StudioEvents?) -> StudioAnnotationEditResult {
        guard hasAnnotation(index) else { return annotationUnchanged(index) }
        let current = project.overlays.annotations[index].kind
        guard current == StudioAnnotationKind.text || current == StudioAnnotationKind.callout else { return annotationUnchanged(index) }
        let canvas = StudioCanvasMath.naturalCanvas(project: project)
        let frame = StudioLayoutResolver.resolve(project: project, time: sourceTime, canvasWidth: canvas.width, canvasHeight: canvas.height, events: events)
        return editAnnotation(at: index) {
            $0 = StudioAnnotationGeometry.kindChanged($0, to: style.kind, frame: frame, canvasWidth: canvas.width, canvasHeight: canvas.height)
            $0.calloutShape = style.shape
        }
    }

    mutating func setAnnotationShadow(at index: Int, to shadow: Bool) -> StudioAnnotationEditResult {
        editAnnotation(at: index) { $0.shadow = shadow }
    }

    mutating func setAnnotationLens(at index: Int, zoom: Double? = nil, diameter: Double? = nil,
                                    glassOptics: Bool? = nil) -> StudioAnnotationEditResult {
        guard hasAnnotation(index), project.overlays.annotations[index].kind == StudioAnnotationKind.magnify,
              zoom?.isFinite != false, diameter?.isFinite != false else { return annotationUnchanged(index) }
        return editAnnotation(at: index) {
            if let zoom { $0.zoom = StudioCanvasMath.clamped(zoom, Double(MagnifyLens.zoomRange.lowerBound), Double(MagnifyLens.zoomRange.upperBound)) }
            if let diameter { $0.diameter = StudioCanvasMath.clamped(diameter, StudioAnnotation.minimumLensDiameter, 1) }
            if let glassOptics { $0.glassOptics = glassOptics }
        }
    }

    /// Where a drag on the preview leaves an annotation.
    mutating func moveAnnotation(at index: Int, to move: StudioAnnotationMove) -> StudioAnnotationEditResult {
        editAnnotation(at: index) {
            $0.x = move.x
            $0.y = move.y
            $0.offsetX = move.offsetX
            $0.offsetY = move.offsetY
            if let scale = move.scale { $0.scale = scale }
            if let rotation = move.rotation { $0.rotation = rotation }
            if let bend = move.arrowBend { $0.arrowBend = bend }
            if let diameter = move.diameter { $0.diameter = diameter }
            if let width = move.width { $0.width = width }
            if let height = move.height { $0.height = height }
        }
    }

    /// What an annotation is fixed to. It stays where it is in the picture at `sourceTime` where it
    /// can: a point out of view, or a screen the frame does not have, leaves its numbers.
    mutating func setAnnotationAttach(at index: Int, to attach: StudioAnnotationAttach, time sourceTime: Double, events: StudioEvents?) -> StudioAnnotationEditResult {
        let canvas = StudioCanvasMath.naturalCanvas(project: project)
        let frame = StudioLayoutResolver.resolve(project: project, time: sourceTime, canvasWidth: canvas.width, canvasHeight: canvas.height, events: events)
        return editAnnotation(at: index) {
            if StudioAnnotationKind.isArea($0.kind) {
                let area = StudioAnnotationGeometry.areaWhenAttached($0, to: attach, frame: frame, canvasWidth: canvas.width, canvasHeight: canvas.height)
                $0.attach = attach
                if let area, area.width > 0, area.height > 0 {
                    $0.x = area.x
                    $0.y = area.y
                    $0.width = area.width
                    $0.height = area.height
                }
                return
            }
            let point = StudioAnnotationGeometry.pointWhenAttached($0, to: attach, frame: frame, canvasWidth: canvas.width, canvasHeight: canvas.height)
            $0.attach = attach
            $0.x = point.x
            $0.y = point.y
        }
    }

    /// Moves what an annotation points at, or the center of a text box, in normalized numbers.
    mutating func setAnnotationPoint(at index: Int, x: Double, y: Double) -> StudioAnnotationEditResult {
        guard x.isFinite, y.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) {
            $0.x = StudioCanvasMath.clamped(x, 0, 1)
            $0.y = StudioCanvasMath.clamped(y, 0, 1)
        }
    }

    /// Moves an arrow's tail or a callout's box, in short sides of the canvas from what it points at.
    mutating func setAnnotationOffset(at index: Int, x: Double, y: Double) -> StudioAnnotationEditResult {
        guard x.isFinite, y.isFinite else { return annotationUnchanged(index) }
        return editAnnotation(at: index) {
            $0.offsetX = StudioCanvasMath.clamped(x, -1, 1)
            $0.offsetY = StudioCanvasMath.clamped(y, -1, 1)
        }
    }

    /// Moves an annotation one place up (1) or down (-1) in the drawing order. Nothing past either end.
    mutating func moveAnnotationLayer(at index: Int, by places: Int) -> StudioAnnotationEditResult {
        guard hasAnnotation(index) else { return StudioAnnotationEditResult(changed: false, index: nil) }
        guard let target = StudioAnnotationGeometry.layerNeighbor(project.overlays.annotations, index: index, direction: places) else {
            return annotationUnchanged(index)
        }
        mutate { $0.overlays.annotations.swapAt(index, target) }
        return StudioAnnotationEditResult(changed: true, index: target)
    }

    private var annotationsInTimeOrder: [Int] {
        let annotations = project.overlays.annotations
        return annotations.indices.sorted { (annotations[$0].start, $0) < (annotations[$1].start, $1) }
    }

    /// The annotation after the selected one in time, or with none selected the one at `sourceTime`
    /// or the first one after it. Those that start together go by their place in the list.
    func annotationIndex(after selected: Int?, sourceTime: Double) -> Int? {
        let order = annotationsInTimeOrder
        if let selected, let at = order.firstIndex(of: selected) {
            return at + 1 < order.count ? order[at + 1] : nil
        }
        return order.first { project.overlays.annotations[$0].end > sourceTime }
    }

    /// The annotation before the selected one in time, or with none selected the one at `sourceTime`
    /// or the last one before it.
    func annotationIndex(before selected: Int?, sourceTime: Double) -> Int? {
        let order = annotationsInTimeOrder
        if let selected, let at = order.firstIndex(of: selected) {
            return at > 0 ? order[at - 1] : nil
        }
        return order.last { project.overlays.annotations[$0].start <= sourceTime }
    }

    /// Where the annotation at `index` of `before` is in `after`, for an edit that did not say, such
    /// as undo: the one with the same id, or for one without an id, which only an agent or a project
    /// file makes, the same place in a list of the same length. Nil when it is gone.
    static func annotationIndex(following index: Int, from before: [StudioAnnotation], to after: [StudioAnnotation]) -> Int? {
        guard before.indices.contains(index) else { return nil }
        let id = before[index].id
        if id.isEmpty {
            return before.count == after.count ? index : nil
        }
        return after.firstIndex { $0.id == id }
    }
}

// MARK: - Words

extension StudioEditorModel {
    static let annotationEmptyHint = "Choose a tool above to add an annotation at the playhead. Drag it in the preview and trim it on the timeline."
    static let selectAnnotationHint = "Select an annotation on the timeline or in the list, or step to one with the arrows above."
    static let annotationNotDrawnNote = "This annotation comes from a newer version of Tiny Clips, so it is not drawn here. You can still change when it shows, or delete it."
    static let annotationDeletedMessage = "Annotation deleted."
    static let noRoomForAnnotationMessage = "There is no room for an annotation here."
    private static let annotationLabelLength = 24

    /// What a kind of annotation is called. Another kind is an "Annotation".
    static func annotationKindName(_ kind: String) -> String {
        switch kind {
        case StudioAnnotationKind.arrow: return "Arrow"
        case StudioAnnotationKind.line: return "Line"
        case StudioAnnotationKind.pointer: return "Mouse pointer"
        case StudioAnnotationKind.callout: return "Callout"
        case StudioAnnotationKind.text: return "Text"
        case StudioAnnotationKind.rectangle: return "Rectangle"
        case StudioAnnotationKind.ellipse: return "Ellipse"
        case StudioAnnotationKind.star: return "Star"
        case StudioAnnotationKind.triangle: return "Triangle"
        case StudioAnnotationKind.diamond: return "Diamond"
        case StudioAnnotationKind.polygon: return "Polygon"
        case StudioAnnotationKind.heart: return "Heart"
        case StudioAnnotationKind.checkmark: return "Checkmark"
        case StudioAnnotationKind.xmark: return "X mark"
        case StudioAnnotationKind.redact: return "Redaction"
        case StudioAnnotationKind.emoji: return "Emoji"
        case StudioAnnotationKind.magnify: return "Magnify"
        case StudioAnnotationKind.spotlight: return "Spotlight"
        case StudioAnnotationKind.image: return "Image"
        case StudioAnnotationKind.video: return "Video"
        default: return "Annotation"
        }
    }

    /// The emoji offered in a grid, with their short names for VoiceOver.
    static let emojiChoices: [(emoji: String, name: String)] = [
        ("\u{1F44D}", "thumbs up"),
        ("\u{1F44E}", "thumbs down"),
        ("\u{1F44F}", "clapping hands"),
        ("\u{1F64C}", "raising hands"),
        ("\u{1F389}", "party popper"),
        ("\u{1F525}", "fire"),
        ("\u{2705}", "check mark button"),
        ("\u{274C}", "cross mark"),
        ("\u{26A0}\u{FE0F}", "warning"),
        ("\u{2757}", "red exclamation mark"),
        ("\u{2753}", "red question mark"),
        ("\u{1F4A1}", "light bulb"),
        ("\u{2B50}", "star"),
        ("\u{2764}\u{FE0F}", "red heart"),
        ("\u{1F602}", "face with tears of joy"),
        ("\u{1F62E}", "face with open mouth"),
        ("\u{1F914}", "thinking face"),
        ("\u{1F60E}", "smiling face with sunglasses"),
        ("\u{1F440}", "eyes"),
        ("\u{1F449}", "backhand index pointing right"),
        ("\u{1F448}", "backhand index pointing left"),
        ("\u{1F446}", "backhand index pointing up"),
        ("\u{1F447}", "backhand index pointing down"),
        ("\u{1F680}", "rocket"),
    ]

    static func annotationAddedMessage(_ kind: String) -> String {
        "\(annotationKindName(kind)) added."
    }

    /// An annotation in a list: "Arrow", or "Callout: Billing lives here", with long text shortened
    /// and on one line.
    static func annotationLabel(_ annotation: StudioAnnotation) -> String {
        let name = annotationKindName(annotation.kind)
        if annotation.kind == StudioAnnotationKind.magnify { return "\(name) · \(zoomScaleText(Double(annotation.lens.zoom)))" }
        let words = annotation.text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        guard !StudioAnnotationKind.isStroke(annotation.kind), annotation.kind != StudioAnnotationKind.pointer, !StudioAnnotationKind.isArea(annotation.kind), !words.isEmpty else { return name }
        guard words.count > annotationLabelLength else { return "\(name): \(words)" }
        let shortened = String(words.prefix(annotationLabelLength))
        let trimmed = shortened.replacingOccurrences(of: "\\s+$", with: "", options: .regularExpression)
        return "\(name): \(trimmed)\u{2026}"
    }

    /// When an annotation starts and ends: "12.0 to 16.5 seconds".
    static func annotationRangeText(_ annotation: StudioAnnotation) -> String {
        let start = annotation.start.isFinite ? annotation.start : 0
        let end = annotation.end.isFinite ? annotation.end : 0
        return String(format: "%.1f to %.1f seconds", start, end)
    }

    /// An annotation for VoiceOver: "Callout: Billing lives here, 12.0 to 16.5 seconds".
    static func annotationDescription(_ annotation: StudioAnnotation) -> String {
        "\(annotationLabel(annotation)), \(annotationRangeText(annotation))"
    }

    static func annotationPositionText(index: Int, count: Int) -> String {
        "Annotation \(index + 1) of \(count)"
    }

    /// What is read out when an annotation is stepped to with Previous or Next.
    static func annotationStepText(index: Int, count: Int, annotation: StudioAnnotation) -> String {
        "\(annotationPositionText(index: index, count: count)), \(annotationDescription(annotation))"
    }
}

// MARK: - Video clock

/// Section 6.10 of the project format: which second of a video annotation's file shows at a
/// source time of the clip that shows it. The video plays on the clip's edited clock, so a cut
/// skips screen time but not video and a speed change does not change how fast it plays. Time
/// before the clip's trimmed start counts as played, so a split or a step continues it.
enum StudioVideoOverlayClock {
    /// A loop shorter than this holds its last frame instead.
    static let shortestLoop = 0.1

    /// Edited seconds the video has played at `time`, or nil while it does not show.
    /// `map` is the clip's own map, built from its edits trimmed to the clip.
    static func elapsed(at time: Double, start: Double, end: Double, map: StudioTimeMap) -> Double? {
        guard time.isFinite, start.isFinite, end.isFinite, time >= start, time < end else { return nil }
        let first = map.trimStart
        return max(0, first - start) + max(0, map.sourceToOutput(time) - map.sourceToOutput(max(start, first)))
    }

    /// The second of the file to show after `elapsed` edited seconds: held at the end, or looped.
    static func mediaTime(elapsed: Double, mediaStart: Double, loops: Bool, duration: Double) -> Double {
        let begin = StudioCanvasMath.clamped(mediaStart, 0, duration)
        let loop = duration - begin
        if loops, loop >= shortestLoop {
            return begin + max(0, elapsed.truncatingRemainder(dividingBy: loop))
        }
        return min(begin + max(0, elapsed), duration)
    }

    static func mediaTime(at time: Double, of annotation: StudioAnnotation, duration: Double, map: StudioTimeMap) -> Double? {
        elapsed(at: time, start: annotation.start, end: annotation.end, map: map).map {
            mediaTime(elapsed: $0, mediaStart: annotation.mediaStart, loops: annotation.mediaLoop, duration: duration)
        }
    }

    /// Whether a video plays again from its start second: it asks to and its loop is long enough.
    static func loops(_ annotation: StudioAnnotation, duration: Double) -> Bool {
        annotation.mediaLoop && duration - StudioCanvasMath.clamped(annotation.mediaStart, 0, duration) >= shortestLoop
    }
}
