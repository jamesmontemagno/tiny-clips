import AppKit
import SwiftUI

/// Only the recipe is Codable. Neither the editor state nor a rendered sample enters the catalog.
struct ScreenshotLook: Codable, Equatable, Identifiable {
    let id: UUID
    var name: String
    var style: ScreenshotLookStyle
}

struct ScreenshotLookStyle: Codable, Equatable {
    var marks: ScreenshotLookMarks
    var canvas: ScreenshotLookCanvas
}

/// Eight bits per sRGB component, including alpha. Resolve dynamic colors when saving the swatch.
struct ScreenshotLookColor: RawRepresentable, Codable, Equatable {
    let rawValue: UInt32

    init(rawValue: UInt32) {
        self.rawValue = rawValue
    }

    init(_ color: Color) {
        let value = color.resolve(in: EnvironmentValues())
        func byte(_ component: Float) -> UInt32 {
            UInt32((min(1, max(0, component)) * 255).rounded())
        }
        rawValue = byte(value.opacity) << 24 | byte(value.red) << 16 | byte(value.green) << 8 | byte(value.blue)
    }

    var isClear: Bool { rawValue >> 24 == 0 }

    var color: Color {
        func component(_ shift: Int) -> Double { Double((rawValue >> shift) & 255) / 255 }
        return Color(.sRGB, red: component(16), green: component(8), blue: component(0), opacity: component(24))
    }
}

struct ScreenshotLookCanvas: Codable, Equatable {
    enum Backdrop: Codable, Equatable {
        case none
        case solid(ScreenshotLookColor)
        case gradient(ScreenshotLookColor, ScreenshotLookColor, Double)
        case keep
    }

    var backdrop: Backdrop
    var padding: CGFloat
    var corners: CGFloat
    var shadow: CGFloat

    var isValid: Bool {
        if case .gradient(_, _, let direction) = backdrop, !(0...360).contains(direction) { return false }
        return (0...160).contains(padding) && (0...60).contains(corners) && (0...40).contains(shadow)
    }

    func over(_ current: ScreenshotLookCanvas) -> ScreenshotLookCanvas {
        var result = self
        if backdrop == .keep || current.backdrop == .keep { result.backdrop = current.backdrop }
        return result
    }
}

struct ScreenshotLookMarks: Codable, Equatable {
    var ink: ScreenshotLookColor
    var width: CGFloat
    var fill: ScreenshotLookColor
    var outline: ScreenshotLookColor
    var outlineWidth: CGFloat
    var numeral: ScreenshotLookColor
    var foreground: ScreenshotLookColor?
    var boxFill: ScreenshotLookColor?
    var boxBorder: ScreenshotLookColor?

    var isValid: Bool {
        AnnotationStrokeMath.widthRange.contains(width) && (0...20).contains(outlineWidth)
            && boxFill?.isClear != true && boxBorder?.isClear != true
    }

    /// The receiving label owns the box, metrics and wrapping. Missing swatches are automatic.
    func textPaint(on box: TextBoxStyle, shape: CalloutShape?, overrides: TextThemeOverrides,
                   fontSize: CGFloat, imageWidth: CGFloat) -> (style: TextBoxStyle, color: Color, overrides: TextThemeOverrides) {
        var style = box
        var fields = overrides
        let automatic = overrides.contains(.box) ? nil : shape?.theme(key: ink.color, fontSize: fontSize, imageWidth: imageWidth)
        let hasFill = !ScreenshotLookColor(box.backgroundColor).isClear
        let hasBorder = box.borderWidth > 0 && !ScreenshotLookColor(box.borderColor).isClear
        if hasFill {
            style.backgroundColor = boxFill?.color ?? automatic?.style.backgroundColor ?? box.backgroundColor
        }
        if hasBorder {
            style.borderColor = boxBorder?.color ?? automatic?.style.borderColor ?? box.borderColor
        }
        if (hasFill && boxFill != nil) || (hasBorder && boxBorder != nil) {
            fields.insert(.box)
            style.preset = .custom
        }
        if let foreground {
            fields.insert(.foreground)
            if style.preset != .plain { style.preset = .custom }
            return (style, foreground.color, fields)
        }
        fields.remove(.foreground)
        let color = hasFill ? TextBoxStyle.contrastText(on: style.backgroundColor, fontPixels: fontSize * imageWidth / 800) : ink.color
        return (style, color, fields)
    }

    /// Counting and applying share this paint-only transformation, including the no-op decision.
    func restyled(_ mark: ScreenshotAnnotation, imageWidth: CGFloat) -> ScreenshotAnnotation? {
        var result = mark
        switch mark.tool {
        case .rectangle, .circle, .shape, .arrow, .line, .pencil:
            let outlined = mark.tool == .arrow || mark.tool == .line
            let fillChanged = mark.isFillableShape && ScreenshotLookColor(mark.fillColor) != fill
                && !(fill.isClear && ScreenshotLookColor(mark.fillColor).isClear)
            let outlineChanged = outlined && (mark.outlineWidth != outlineWidth
                || (outlineWidth > 0 && ScreenshotLookColor(mark.outlineColor) != outline))
            guard ScreenshotLookColor(mark.color) != ink || mark.lineWidth != width || fillChanged || outlineChanged else { return nil }
            result.color = ink.color
            result.lineWidth = width
            if mark.isFillableShape { result.fillColor = fill.color }
            if outlined {
                result.outlineWidth = outlineWidth
                result.outlineColor = outline.color
            }
        case .number:
            guard ScreenshotLookColor(mark.color) != ink || ScreenshotLookColor(mark.textColor) != numeral else { return nil }
            result.color = ink.color
            result.textColor = numeral.color
        case .text, .callout:
            let paint = textPaint(on: mark.textBoxStyle, shape: mark.tool == .callout ? mark.calloutShape : nil,
                                  overrides: mark.textThemeOverrides, fontSize: mark.fontSize, imageWidth: imageWidth)
            guard ScreenshotLookColor(mark.color) != ScreenshotLookColor(paint.color)
                    || ScreenshotLookColor(mark.textBoxStyle.backgroundColor) != ScreenshotLookColor(paint.style.backgroundColor)
                    || ScreenshotLookColor(mark.textBoxStyle.borderColor) != ScreenshotLookColor(paint.style.borderColor) else { return nil }
            result.color = paint.color
            result.textBoxStyle = paint.style
            result.textThemeOverrides = paint.overrides
        case .blur, .magnify, .emoji, .pointer, .move, .crop, .background:
            return nil
        }
        return result
    }
}

/// Settings and the editors share recipes, not their working styles.
@MainActor
final class ScreenshotLookCatalog: ObservableObject {
    static let shared = ScreenshotLookCatalog(url: URL.applicationSupportDirectory
        .appendingPathComponent(AppChannel.current.folderName, isDirectory: true)
        .appendingPathComponent("ScreenshotLooks.json"))

    private struct File: Codable {
        var version: Int
        var looks: [ScreenshotLook]
    }

    private enum Failure: String, LocalizedError {
        case invalid = "Saved styles are invalid or from a newer version. The file was not changed."
        case changed = "Saved styles have changed. Reopen Styles and try again."
        case name = "Enter a name on one line."
        case duplicate = "That style name is already in use. Choose another name."

        var errorDescription: String? { rawValue }
    }

    @Published private(set) var looks: [ScreenshotLook] = []
    private let url: URL

    init(url: URL) {
        self.url = url
    }

    func reload() throws {
        let saved = try read()
        if looks != saved { looks = saved }
    }

    func create(name: String, style: ScreenshotLookStyle) throws -> ScreenshotLook {
        let look = ScreenshotLook(id: UUID(), name: name.trimmingCharacters(in: .whitespacesAndNewlines), style: style)
        try commit(looks + [look])
        return look
    }

    func rename(_ look: ScreenshotLook, to name: String) throws {
        try saveEdit(look, name: name, style: look.style)
    }

    func update(_ look: ScreenshotLook, style: ScreenshotLookStyle) throws {
        try saveEdit(look, name: look.name, style: style)
    }

    func saveEdit(_ look: ScreenshotLook, name: String, style: ScreenshotLookStyle) throws {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        try replace(look, with: ScreenshotLook(id: look.id, name: trimmed, style: style))
    }

    func delete(_ look: ScreenshotLook) throws {
        try replace(look, with: nil)
    }

    private func replace(_ look: ScreenshotLook, with replacement: ScreenshotLook?) throws {
        guard let index = looks.firstIndex(of: look) else { throw Failure.changed }
        var next = looks
        if let replacement { next[index] = replacement }
        else { next.remove(at: index) }
        try commit(next)
    }

    private func commit(_ next: [ScreenshotLook]) throws {
        guard try read() == looks else { throw Failure.changed }
        try validate(next)
        guard next != looks else { return }
        let data = try JSONEncoder().encode(File(version: 1, looks: next))
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: url, options: .atomic)
        looks = next
    }

    private func read() throws -> [ScreenshotLook] {
        do {
            let data = try Data(contentsOf: url)
            let file = try JSONDecoder().decode(File.self, from: data)
            guard file.version == 1 else { throw Failure.invalid }
            try validate(file.looks)
            // Codable ignores unknown keys. Do not silently discard fields from another writer.
            let original = try JSONSerialization.jsonObject(with: data) as? NSDictionary
            let known = try JSONSerialization.jsonObject(with: JSONEncoder().encode(file)) as? NSDictionary
            guard original == known else { throw Failure.invalid }
            return file.looks
        } catch let error as CocoaError where error.code == .fileReadNoSuchFile {
            return []
        } catch is DecodingError {
            throw Failure.invalid
        }
    }

    private func validate(_ entries: [ScreenshotLook]) throws {
        var names: Set<String> = ["custom"]
        var ids: Set<UUID> = []
        for look in entries {
            guard ids.insert(look.id).inserted, look.style.marks.isValid, look.style.canvas.isValid else { throw Failure.invalid }
            guard !look.name.isEmpty, look.name == look.name.trimmingCharacters(in: .whitespacesAndNewlines),
                  look.name.rangeOfCharacter(from: .controlCharacters) == nil else { throw Failure.name }
            guard names.insert(look.name.folding(options: .caseInsensitive, locale: nil)).inserted else { throw Failure.duplicate }
        }
    }
}
