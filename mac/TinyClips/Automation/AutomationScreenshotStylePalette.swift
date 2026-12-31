import CoreGraphics
import Foundation

private extension MarkGradient {
    var fields: [String: Any] {
        var object: [String: Any] = ["start": start, "end": end]
        if let angle { object["angle"] = angle }
        return object
    }
}

/// The palette `screenshot.style.save` accepts: the canvas and the shared mark paint of a
/// screenshot style, and nothing about the geometry or typography of a tool.
struct ScreenshotStylePalette: Equatable {
    struct Canvas: Equatable {
        var backdrop: ScreenshotLookCanvas.Backdrop
        var padding: Double
        var corners: Double
        var shadow: Double
        var frame: ExportFramePreset
    }

    struct Marks: Equatable {
        var ink: ScreenshotLookColor
        var gradient: MarkGradient?
        var fillGradient: MarkGradient?
        var width: Double
        var fill: ScreenshotLookColor
        var outline: ScreenshotLookColor
        var outlineWidth: Double
        var numeral: ScreenshotLookColor
        var foreground: ScreenshotLookColor?
        var boxFill: ScreenshotLookColor?
        var boxBorder: ScreenshotLookColor?
        var image = ScreenshotImageAppearance()
    }

    var canvas: Canvas
    var marks: Marks

    static let defaultDirection = 45.0
    static let frameNames: [(name: String, preset: ExportFramePreset)] = [
        ("original", .original), ("square", .square), ("landscape4x3", .landscapeFourByThree),
        ("landscape16x9", .landscapeSixteenByNine), ("portrait3x4", .portraitThreeByFour),
        ("portrait9x16", .portraitNineBySixteen),
    ]

    /// What a palette is expanded over, as the New style button in Settings does.
    @MainActor
    static var builtIn: ScreenshotLookStyle { ScreenshotStyleDraft.starter }

    // MARK: Projection and expansion

    /// The palette closest to a style: what `expand` would need to be given to come nearest to it.
    static func project(_ style: ScreenshotLookStyle) -> ScreenshotStylePalette {
        let tools = style.tools
        let rectangle = tools.strokes["rectangle"]
        let arrow = tools.strokes["arrow"]
        let label = tools.labels[CalloutShape.rectangle.rawValue]
        let clear = ScreenshotLookColor(rawValue: 0)
        return ScreenshotStylePalette(
            canvas: Canvas(
                backdrop: style.canvas.backdrop,
                padding: Double(style.canvas.padding),
                corners: Double(style.canvas.corners),
                shadow: Double(style.canvas.shadow),
                frame: style.canvas.layout.frame
            ),
            marks: Marks(
                ink: rectangle?.ink ?? tools.badge,
                gradient: rectangle?.paint, fillGradient: rectangle?.fillGradient,
                width: Double(rectangle?.width ?? 4),
                fill: rectangle?.fill ?? clear,
                outline: arrow?.outline ?? clear,
                outlineWidth: Double(arrow?.outlineWidth ?? 0),
                numeral: tools.numeral,
                foreground: label?.foreground,
                boxFill: label?.box.flatMap { $0.fill.isClear ? nil : $0.fill },
                boxBorder: label?.box.flatMap { $0.width == 0 || $0.border.isClear ? nil : $0.border },
                image: tools.image
            )
        )
    }

    /// The palette painted over `base`: the canvas, and every mark tool through the shared paint,
    /// which keeps each tool's own geometry and typography.
    func expand(over base: ScreenshotLookStyle) -> ScreenshotLookStyle {
        var style = base
        style.canvas.backdrop = canvas.backdrop
        style.canvas.padding = CGFloat(canvas.padding)
        style.canvas.corners = CGFloat(canvas.corners)
        style.canvas.shadow = CGFloat(canvas.shadow)
        style.canvas.layout.frame = canvas.frame
        style.tools.applySharedPaint(ScreenshotLookMarks(
            ink: marks.ink, gradient: marks.gradient, fillGradient: marks.fillGradient, width: CGFloat(marks.width), fill: marks.fill,
            outline: marks.outline, outlineWidth: CGFloat(marks.outlineWidth), numeral: marks.numeral,
            foreground: marks.foreground, boxFill: marks.boxFill, boxBorder: marks.boxBorder
        ))
        style.tools.image = marks.image
        return style
    }

    /// True when the style has settings the palette cannot express: `Expand(Project(style)) != style`.
    @MainActor
    static func isCustomized(_ style: ScreenshotLookStyle) -> Bool {
        project(style).expand(over: builtIn) != style
    }

    // MARK: JSON

    var json: [String: Any] {
        var canvasObject: [String: Any] = [
            "padding": Self.number(canvas.padding), "corners": Self.number(canvas.corners),
            "shadow": Self.number(canvas.shadow),
            "frame": Self.frameNames.first { $0.preset == self.canvas.frame }?.name ?? "original",
        ]
        switch canvas.backdrop {
        case .none: canvasObject["backdrop"] = "none"
        case .keep: canvasObject["backdrop"] = "keep"
        case .solid(let color):
            canvasObject["backdrop"] = "solid"
            canvasObject["primary"] = Self.hex(color, keepAlpha: false)
        case .gradient(let first, let second, let direction):
            canvasObject["backdrop"] = "gradient"
            canvasObject["primary"] = Self.hex(first, keepAlpha: false)
            canvasObject["secondary"] = Self.hex(second, keepAlpha: false)
            canvasObject["direction"] = Self.number(direction)
        }
        var text: [String: Any] = [:]
        text["foreground"] = marks.foreground.map { Self.hex($0) } ?? NSNull()
        text["boxFill"] = marks.boxFill.map { Self.hex($0) } ?? NSNull()
        text["boxBorder"] = marks.boxBorder.map { Self.hex($0) } ?? NSNull()
        var marksObject: [String: Any] = [
            "ink": Self.hex(marks.ink), "width": Self.number(marks.width),
            "fill": marks.fill.isClear && marks.fillGradient == nil ? NSNull() : Self.hex(marks.fill),
            "outline": Self.hex(marks.outline), "outlineWidth": Self.number(marks.outlineWidth),
            "numeral": Self.hex(marks.numeral), "text": text,
        ]
        marksObject["style"] = marks.gradient?.preset?.rawValue
        marksObject["strokeGradient"] = marks.gradient?.custom?.fields
        marksObject["fillGradient"] = marks.fillGradient?.fields
        let shadow = marks.image.dropShadow
        marksObject["image"] = [
            "opacity": Double(marks.image.opacity),
            "cornerRadius": Double(marks.image.cornerRadius),
            "dropShadow": [
                "enabled": shadow.enabled, "blur": Double(shadow.blur), "opacity": Double(shadow.opacity),
                "offsetX": Double(shadow.offsetX), "offsetY": Double(shadow.offsetY)
            ] as [String: Any]
        ] as [String: Any]
        return ["canvas": canvasObject, "marks": marksObject]
    }

    private static func number(_ value: Double) -> Any {
        (value * 1000).rounded() / 1000
    }

    /// `#RRGGBB`, or `#RRGGBBAA` for a color that is not opaque, in uppercase.
    static func hex(_ color: ScreenshotLookColor, keepAlpha: Bool = true) -> String {
        let value = color.rawValue
        let rgb = String(format: "#%06X", value & 0x00FF_FFFF)
        let alpha = value >> 24
        return keepAlpha && alpha != 255 ? rgb + String(format: "%02X", alpha) : rgb
    }

    /// A color from `#RRGGBB`, or with `allowAlpha` also `#RRGGBBAA`.
    static func color(_ text: String, field: String, allowAlpha: Bool) throws -> ScreenshotLookColor {
        let digits = text.dropFirst()
        guard text.hasPrefix("#"), digits.allSatisfy({ $0.isASCII && $0.isHexDigit }),
              digits.count == 6 || (allowAlpha && digits.count == 8),
              let value = UInt32(digits, radix: 16) else {
            let shape = allowAlpha ? "#RRGGBB or #RRGGBBAA" : "#RRGGBB"
            throw AutomationError(.invalidParams, "\(field) must be a color like \(shape).")
        }
        if digits.count == 6 { return ScreenshotLookColor(rawValue: 0xFF00_0000 | value) }
        return ScreenshotLookColor(rawValue: (value & 0xFF) << 24 | value >> 8)
    }
}

// MARK: - Parsing

extension ScreenshotStylePalette {
    /// Reads the `style` parameter of `screenshot.style.save` over `base`: what the object leaves
    /// out keeps the value `base` has.
    static func parse(_ object: [String: Any], over base: ScreenshotStylePalette) throws -> ScreenshotStylePalette {
        try requireKeys(object, ["canvas", "marks"], in: "style")
        var palette = base
        if let canvas = try part(object, "canvas") { try parseCanvas(canvas, into: &palette.canvas) }
        if let marks = try part(object, "marks") { try parseMarks(marks, into: &palette.marks) }
        return palette
    }

    private static func parseCanvas(_ object: [String: Any], into canvas: inout Canvas) throws {
        try requireKeys(object, ["backdrop", "primary", "secondary", "direction", "padding", "corners", "shadow", "frame"],
                        in: "style.canvas")
        if let value = try number(object, "padding", in: "style.canvas", range: 0...160) { canvas.padding = value }
        if let value = try number(object, "corners", in: "style.canvas", range: 0...60) { canvas.corners = value }
        if let value = try number(object, "shadow", in: "style.canvas", range: 0...40) { canvas.shadow = value }
        if let name = try string(object, "frame", in: "style.canvas") {
            guard let frame = frameNames.first(where: { $0.name == name }) else {
                throw AutomationError(.invalidParams, "style.canvas.frame must be one of: \(frameNames.map(\.name).joined(separator: ", ")).")
            }
            canvas.frame = frame.preset
        }

        let explicitKind = try string(object, "backdrop", in: "style.canvas")
        let kind = explicitKind ?? "gradient"
        switch kind {
        case "none": canvas.backdrop = .none
        case "keep": canvas.backdrop = .keep
        case "solid":
            guard let primary = try string(object, "primary", in: "style.canvas") else {
                throw AutomationError(.invalidParams, "style.canvas.primary is required for a solid backdrop.")
            }
            canvas.backdrop = .solid(try color(primary, field: "style.canvas.primary", allowAlpha: false))
        case "gradient":
            let primary = try string(object, "primary", in: "style.canvas")
            let secondary = try string(object, "secondary", in: "style.canvas")
            let direction = try number(object, "direction", in: "style.canvas", range: 0...360)
            if explicitKind != nil, primary == nil || secondary == nil {
                throw AutomationError(.invalidParams, "style.canvas.primary and secondary are required for a gradient backdrop.")
            }
            // An absent backdrop means gradient; missing values fall back to the current gradient, 
            var current: (first: ScreenshotLookColor, second: ScreenshotLookColor, direction: Double)?
            if case .gradient(let first, let second, let angle) = canvas.backdrop {
                current = (first, second, angle)
            }
            guard let fallback = current else {
                throw AutomationError(.invalidParams, "style.canvas.primary and secondary are required for a gradient backdrop.")
            }
            canvas.backdrop = .gradient(
                try primary.map { try color($0, field: "style.canvas.primary", allowAlpha: false) } ?? fallback.first,
                try secondary.map { try color($0, field: "style.canvas.secondary", allowAlpha: false) } ?? fallback.second,
                direction ?? (explicitKind != nil ? defaultDirection : fallback.direction)
            )
        default:
            throw AutomationError(.invalidParams, "style.canvas.backdrop must be none, solid, gradient, or keep.")
        }
    }

    private static func parseMarks(_ object: [String: Any], into marks: inout Marks) throws {
        try requireKeys(object, ["ink", "style", "strokeGradient", "fillGradient", "width", "fill", "outline", "outlineWidth", "numeral", "text", "image"], in: "style.marks")
        if let image = try part(object, "image", in: "style.marks") {
            try requireKeys(image, ["opacity", "cornerRadius", "dropShadow"], in: "style.marks.image")
            marks.image = try imageAppearance(image, in: "style.marks.image")
        }
        if let value = object["style"] {
            guard let name = value as? String, let gradient = StrokeGradient(rawValue: name) else {
                throw AutomationError(.invalidParams, "style.marks.style must be lagoon, berry or sunrise.")
            }
            marks.gradient = gradient.paint
        }
        if let value = try string(object, "ink", in: "style.marks") { marks.ink = try color(value, field: "style.marks.ink", allowAlpha: true) }
        if let value = try number(object, "width", in: "style.marks", range: 1...40) { marks.width = value }
        if object["fill"] is NSNull {
            marks.fill = ScreenshotLookColor(rawValue: 0)
        } else if let value = try string(object, "fill", in: "style.marks") {
            marks.fill = try color(value, field: "style.marks.fill", allowAlpha: true)
        }
        if let paint = try AutomationAnnotations.gradient(object, "strokeGradient", in: "style.marks") {
            marks.gradient = paint
        }
        if let paint = try AutomationAnnotations.gradient(object, "fillGradient", in: "style.marks") {
            marks.fillGradient = paint
            if object["fill"] == nil || object["fill"] is NSNull {
                marks.fill = try color(paint.start, field: "style.marks.fillGradient.start", allowAlpha: false)
            }
        }
        if let value = try string(object, "outline", in: "style.marks") { marks.outline = try color(value, field: "style.marks.outline", allowAlpha: true) }
        if let value = try number(object, "outlineWidth", in: "style.marks", range: 0...20) { marks.outlineWidth = value }
        if let value = try string(object, "numeral", in: "style.marks") { marks.numeral = try color(value, field: "style.marks.numeral", allowAlpha: true) }
        guard let text = try part(object, "text", in: "style.marks") else { return }
        try requireKeys(text, ["foreground", "boxFill", "boxBorder"], in: "style.marks.text")
        for (key, keyPath) in [("foreground", \Marks.foreground), ("boxFill", \Marks.boxFill), ("boxBorder", \Marks.boxBorder)] {
            if text[key] is NSNull {
                marks[keyPath: keyPath] = nil
            } else if let value = try string(text, key, in: "style.marks.text") {
                marks[keyPath: keyPath] = try color(value, field: "style.marks.text.\(key)", allowAlpha: true)
            }
        }
    }

    static func imageAppearance(_ object: [String: Any], in path: String) throws -> ScreenshotImageAppearance {
        var appearance = ScreenshotImageAppearance()
        if let opacity = try number(object, "opacity", in: path, range: 0...1) {
            appearance.opacity = CGFloat(opacity)
        }
        if let radius = try number(object, "cornerRadius", in: path, range: 0...100) {
            appearance.cornerRadius = CGFloat(radius)
        }
        guard let shadow = try part(object, "dropShadow", in: path) else { return appearance }
        let key = "\(path).dropShadow"
        try requireKeys(shadow, ["enabled", "blur", "opacity", "offsetX", "offsetY"], in: key)
        if let value = shadow["enabled"] {
            guard let enabled = AutomationValue.bool(value) else {
                throw AutomationError(.invalidParams, "\(key).enabled must be true or false.")
            }
            appearance.dropShadow.enabled = enabled
        }
        if let blur = try number(shadow, "blur", in: key, range: 0...100) { appearance.dropShadow.blur = CGFloat(blur) }
        if let opacity = try number(shadow, "opacity", in: key, range: 0...1) { appearance.dropShadow.opacity = CGFloat(opacity) }
        if let x = try number(shadow, "offsetX", in: key, range: -100...100) { appearance.dropShadow.offsetX = CGFloat(x) }
        if let y = try number(shadow, "offsetY", in: key, range: -100...100) { appearance.dropShadow.offsetY = CGFloat(y) }
        return appearance
    }

    private static func part(_ object: [String: Any], _ key: String, in path: String = "style") throws -> [String: Any]? {
        guard let value = object[key] else { return nil }
        guard let part = value as? [String: Any] else {
            throw AutomationError(.invalidParams, "\(path).\(key) must be an object.")
        }
        return part
    }

    private static func string(_ object: [String: Any], _ key: String, in path: String) throws -> String? {
        guard let value = object[key], !(value is NSNull) else { return nil }
        guard let text = value as? String else { throw AutomationError(.invalidParams, "\(path).\(key) must be a string.") }
        return text
    }

    private static func number(_ object: [String: Any], _ key: String, in path: String, range: ClosedRange<Double>) throws -> Double? {
        guard let value = object[key] else { return nil }
        guard let number = AutomationValue.double(value), number.isFinite, range.contains(number) else {
            throw AutomationError(.invalidParams, "\(path).\(key) must be a number from \(Int(range.lowerBound)) to \(Int(range.upperBound)).")
        }
        return number
    }

    private static func requireKeys(_ object: [String: Any], _ allowed: Set<String>, in path: String) throws {
        if let unknown = Set(object.keys).subtracting(allowed).sorted().first {
            throw AutomationError(.invalidParams, "\(path).\(unknown) is not a supported property.")
        }
    }
}
