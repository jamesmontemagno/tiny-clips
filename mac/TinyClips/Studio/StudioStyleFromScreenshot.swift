import SwiftUI

/// Start from screenshot style (docs/studio-style-format.md): a Studio style draft made from the
/// swatches of a screenshot style. The draft is the built-in Studio style with every value that
/// maps overwritten. Colors are AARRGGBB, as in a screenshot style.
enum StudioStyleFromScreenshot {
    /// What a platform adapter reads from a screenshot style. A mark that is nil is left out of the report.
    struct Input: Equatable {
        enum Backdrop: String, Sendable { case none, solid, gradient, keep }

        enum Frame: String, Sendable {
            case original, square, landscape4x3, landscape16x9, portrait3x4, portrait9x16

            var aspect: StudioCanvasAspect {
                self == .original ? .auto : StudioCanvasAspect(rawValue: rawValue) ?? .auto
            }
        }

        struct Shape: Equatable {
            var ink: UInt32
            var gradient: MarkGradient?
            var fillGradient: MarkGradient?
            var fill: UInt32
        }

        struct Label: Equatable {
            var boxFill: UInt32
            var text: UInt32
        }

        /// The pointer's fill and how opaque the whole cursor is, 0 through 1.
        struct Pointer: Equatable {
            var fill: UInt32
            var opacity: Double
        }

        var backdrop: Backdrop
        var primary: UInt32?
        var secondary: UInt32?
        var direction: Double?
        var padding: Double
        var corners: Double
        var shadow: Double
        var frame: Frame
        var arrow: UInt32?
        var arrowGradient: MarkGradient?
        var line: UInt32?
        var lineGradient: MarkGradient?
        var pointer: Pointer?
        var shape: Shape?
        var callout: Label?
        var text: Label?
    }

    /// The keys of the documented buckets (`exact`, `approximate`, `skipped`, `notBroughtOver`).
    enum Key: String, CaseIterable, Sendable {
        case background, aspect, arrow, line, pointer, shape, callout, text
        case padding, corners, shadow
        case backgroundNone, backgroundKeep, backgroundTranslucent, calloutNoBox, textNoBox
        case strokeWidths, outlines, fonts, counters, pointers, pens, lens, emoji, redaction
    }

    struct Report: Equatable, Sendable {
        var exact: [Key] = []
        var approximate: [Key] = []
        var skipped: [Key] = []
        /// Always the same list: what a screenshot style has that a Studio style can't carry.
        var notBroughtOver: [Key] = notBroughtOverKeys
    }

    struct Result: Equatable {
        var style: StudioStyle
        var report: Report
    }

    static let notBroughtOverKeys: [Key] = [
        .strokeWidths, .outlines, .fonts, .counters, .pointers, .pens, .lens, .emoji, .redaction,
    ]

    /// A style's reference canvas short side and the largest screenshot shadow, in pixels.
    static let referenceShortSide = 1080.0
    static let referenceShadow = 40.0

    static func map(_ screenshot: ScreenshotLookStyle) -> Result {
        map(input(from: screenshot))
    }

    static func map(_ input: Input) -> Result {
        var style = StudioStyle.builtIn
        var report = Report()

        switch input.backdrop {
        case .none:
            report.skipped.append(.backgroundNone)
        case .keep:
            report.skipped.append(.backgroundKeep)
        case .solid:
            if let primary = input.primary, isOpaque(primary) {
                style.canvas.background.style = .solid
                style.canvas.background.primary = hex(primary)
                style.canvas.background.secondary = nil
                report.exact.append(.background)
            } else {
                report.skipped.append(.backgroundTranslucent)
            }
        case .gradient:
            if let primary = input.primary, let secondary = input.secondary, isOpaque(primary), isOpaque(secondary) {
                style.canvas.background.style = .gradient
                style.canvas.background.primary = hex(primary)
                style.canvas.background.secondary = hex(secondary)
                if let direction = input.direction {
                    style.canvas.background.gradientDirectionDegrees = direction
                }
                report.exact.append(.background)
            } else {
                report.skipped.append(.backgroundTranslucent)
            }
        }

        style.canvas.aspect = input.frame.aspect
        report.exact.append(.aspect)

        func ink(_ rgb: UInt32, gradient: MarkGradient?) -> StudioMarkDefaults.Arrow {
            .init(fill: gradient == nil ? hex(rgb) : nil, style: gradient?.preset, strokeGradient: gradient?.custom)
        }
        if let arrow = input.arrow {
            style.canvas.markDefaults.arrow = ink(arrow, gradient: input.arrowGradient)
            report.exact.append(.arrow)
        }
        if let line = input.line {
            style.canvas.markDefaults.line = ink(line, gradient: input.lineGradient)
            report.exact.append(.line)
        }
        if let pointer = input.pointer {
            style.canvas.markDefaults.pointer = .init(
                fill: hex(pointer.fill),
                fillOpacity: StudioMarkDefaults.clampedOpacity(rounded(pointer.opacity, places: 2))
            )
            report.exact.append(.pointer)
        }
        if let shape = input.shape {
            let outline = ink(shape.ink, gradient: shape.gradient)
            var defaults = StudioMarkDefaults.Shape(fill: outline.fill, style: outline.style,
                                                    strokeGradient: outline.strokeGradient, fillGradient: shape.fillGradient)
            if alpha(shape.fill) > 0 || shape.fillGradient != nil {
                defaults.shapeFill = hex(shape.fill)
                defaults.shapeFillOpacity = StudioMarkDefaults.clampedOpacity(opacity(shape.fill))
            }
            style.canvas.markDefaults.shape = defaults
            report.exact.append(.shape)
        }
        var boxSkipped: [Key] = []
        if let callout = input.callout {
            if alpha(callout.boxFill) > 0 {
                style.canvas.markDefaults.callout = .init(fill: hex(callout.boxFill), textColor: hex(callout.text))
                report.exact.append(.callout)
            } else {
                boxSkipped.append(.calloutNoBox)
            }
        }
        if let text = input.text {
            if alpha(text.boxFill) > 0 {
                style.canvas.markDefaults.text = .init(fill: hex(text.boxFill), textColor: hex(text.text),
                                                       fillOpacity: opacity(text.boxFill))
                report.exact.append(.text)
            } else {
                boxSkipped.append(.textNoBox)
            }
        }
        report.skipped.append(contentsOf: boxSkipped)

        style.canvas.padding = clamped(rounded(input.padding / referenceShortSide, places: 4), StudioStyle.maxPadding)
        style.screen.cornerRadius = clamped(rounded(input.corners / referenceShortSide, places: 4), StudioStyle.maxScreenCornerRadius)
        style.screen.shadow = clamped(rounded(input.shadow / referenceShadow, places: 2), 1)
        report.approximate = [.padding, .corners, .shadow]

        return Result(style: style, report: report)
    }

    // MARK: - Screenshot adapter

    static func input(from screenshot: ScreenshotLookStyle) -> Input {
        let canvas = screenshot.canvas
        var input = Input(backdrop: .none, padding: Double(canvas.padding), corners: Double(canvas.corners),
                          shadow: Double(canvas.shadow), frame: frame(canvas.layout.frame))
        switch canvas.backdrop {
        case .none: input.backdrop = .none
        case .keep: input.backdrop = .keep
        case .solid(let color):
            input.backdrop = .solid
            input.primary = color.rawValue
        case .gradient(let first, let second, let direction):
            input.backdrop = .gradient
            input.primary = first.rawValue
            input.secondary = second.rawValue
            input.direction = direction
        }
        let tools = screenshot.tools
        input.arrow = tools.strokes["arrow"]?.ink.rawValue
        input.arrowGradient = tools.strokes["arrow"]?.paint
        input.line = tools.strokes["line"]?.ink.rawValue
        input.lineGradient = tools.strokes["line"]?.paint
        let pointerFill = tools.pointer.fill.rawValue
        input.pointer = Input.Pointer(fill: pointerFill, opacity: Double(alpha(pointerFill)) / 255)
        input.shape = tools.strokes["rectangle"].map { Input.Shape(ink: $0.ink.rawValue, gradient: $0.paint, fillGradient: $0.fillGradient, fill: $0.fill.rawValue) }
        input.callout = label(tools.labels[CalloutShape.rectangle.rawValue], automaticBox: true)
        input.text = label(tools.labels["plain"], automaticBox: false)
        return input
    }

    private static func frame(_ preset: ExportFramePreset) -> Input.Frame {
        switch preset {
        case .original: return .original
        case .square: return .square
        case .landscapeFourByThree: return .landscape4x3
        case .landscapeSixteenByNine: return .landscape16x9
        case .portraitThreeByFour: return .portrait3x4
        case .portraitNineBySixteen: return .portrait9x16
        }
    }

    /// A label without its own box draws the automatic one: a solid box in the accent for a callout
    /// and none for plain text. The text is the foreground, else white or ink on a box, else the accent.
    private static func label(_ label: ScreenshotToolStyles.Label?, automaticBox: Bool) -> Input.Label? {
        guard let label else { return nil }
        let fill: UInt32
        if let box = label.box {
            fill = box.fill.rawValue
        } else if automaticBox {
            fill = 0xFF00_0000 | (label.accent.rawValue & 0x00FF_FFFF)
        } else {
            fill = 0
        }
        let text: UInt32
        if let foreground = label.foreground {
            text = foreground.rawValue
        } else if alpha(fill) > 0 {
            text = ScreenshotLookColor(TextBoxStyle.contrastText(on: ScreenshotLookColor(rawValue: fill).color, fontPixels: label.size)).rawValue
        } else {
            text = label.accent.rawValue
        }
        return Input.Label(boxFill: fill, text: text)
    }

    // MARK: - Numbers

    private static func alpha(_ color: UInt32) -> UInt32 { color >> 24 }

    private static func isOpaque(_ color: UInt32) -> Bool { alpha(color) == 255 }

    private static func opacity(_ color: UInt32) -> Double {
        rounded(Double(alpha(color)) / 255, places: 2)
    }

    private static func hex(_ color: UInt32) -> String {
        String(format: "#%02X%02X%02X", (color >> 16) & 255, (color >> 8) & 255, color & 255)
    }

    /// Half away from zero.
    private static func rounded(_ value: Double, places: Int) -> Double {
        let scale = pow(10, Double(places))
        return (value * scale).rounded(.toNearestOrAwayFromZero) / scale
    }

    private static func clamped(_ value: Double, _ upper: Double) -> Double {
        min(max(value, 0), upper)
    }
}

extension StudioStyleFromScreenshot.Input {
    init(backdrop: Backdrop, padding: Double, corners: Double, shadow: Double, frame: Frame) {
        self.init(backdrop: backdrop, primary: nil, secondary: nil, direction: nil, padding: padding,
                  corners: corners, shadow: shadow, frame: frame, arrow: nil, line: nil, pointer: nil, shape: nil, callout: nil,
                  text: nil)
    }
}
