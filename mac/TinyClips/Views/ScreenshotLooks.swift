import AppKit
import SwiftUI

/// Only the recipe is Codable. Neither the editor state nor a rendered sample enters the catalog.
struct ScreenshotLook: Codable, Equatable, Identifiable {
    let id: UUID
    var name: String
    var style: ScreenshotLookStyle
}

struct ScreenshotLookStyle: Codable, Equatable {
    var canvas: ScreenshotLookCanvas
    var tools: ScreenshotToolStyles

    func paint(for slot: ScreenshotStyleSlot) -> ScreenshotLookMarks {
        var paint = ScreenshotLookMarks(ink: tools.badge, width: 4, fill: .init(.clear),
                                        outline: .init(.black), outlineWidth: 0, numeral: tools.numeral)
        switch slot {
        case .stroke(let key):
            if let stroke = tools.strokes[key] {
                paint.ink = stroke.ink
                paint.gradient = stroke.paint
                paint.fillGradient = stroke.fillGradient
                paint.width = stroke.width
                paint.fill = stroke.fill
                paint.outline = stroke.outline
                paint.outlineWidth = stroke.outlineWidth
            }
        case .text(let key):
            if let text = tools.labels[key] {
                paint.ink = text.accent
                paint.foreground = text.foreground
                paint.boxFill = text.box.flatMap { $0.fill.isClear ? nil : $0.fill }
                paint.boxBorder = text.box.flatMap { $0.width == 0 || $0.border.isClear ? nil : $0.border }
            }
        case .number:
            paint.ink = tools.badge
            paint.numeral = tools.numeral
        case .other: break
        }
        return paint
    }

    func restyled(_ mark: ScreenshotAnnotation, imageWidth: CGFloat) -> ScreenshotAnnotation? {
        if mark.tool == .image {
            guard mark.imageAppearance != tools.image else { return nil }
            var result = mark
            result.imageAppearance = tools.image
            return result
        }
        let slot = ScreenshotStyleSlot(mark.tool, shape: mark.shapeKind, callout: mark.tool == .callout ? mark.calloutShape : nil)
        return paint(for: slot).restyled(mark, imageWidth: imageWidth)
    }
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
    var layout: Layout

    struct Layout: Codable, Equatable {
        var frame: ExportFramePreset = .original
        var horizontal: ExportHorizontalAlignment = .center
        var vertical: ExportVerticalAlignment = .center
        var expand = true
    }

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

struct ScreenshotLookMarks: Equatable {
    var ink: ScreenshotLookColor
    var gradient: MarkGradient?
    var fillGradient: MarkGradient?
    var width: CGFloat
    var fill: ScreenshotLookColor
    var outline: ScreenshotLookColor
    var outlineWidth: CGFloat
    var numeral: ScreenshotLookColor
    var foreground: ScreenshotLookColor?
    var boxFill: ScreenshotLookColor?
    var boxBorder: ScreenshotLookColor?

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
            let gradient = mark.tool.usesGradient ? self.gradient : nil
            let fillGradient = mark.isFillableShape ? self.fillGradient : nil
            guard mark.gradient != gradient || mark.fillGradient != fillGradient || ScreenshotLookColor(mark.color) != ink || mark.lineWidth != width || fillChanged || outlineChanged else { return nil }
            result.color = ink.color
            result.gradient = gradient
            result.fillGradient = fillGradient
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
        case .blur, .magnify, .spotlight, .emoji, .image, .pointer, .move, .crop, .background:
            return nil
        }
        return result
    }
}

/// Which defaults share the inspector's color, stroke and text bindings. These are stable IDs,
/// not the labels or symbols that happen to be shown on the toolbar.
enum ScreenshotStyleSlot: Equatable {
    case stroke(String), text(String), number, other

    init(_ tool: EditTool, shape: ShapeKind, callout: CalloutShape?) {
        switch tool {
        case .shape: self = .stroke(shape.rawValue)
        case .rectangle, .circle, .arrow, .line, .pencil: self = .stroke(tool.settingID)
        case .text, .callout: self = .text(callout?.rawValue ?? "plain")
        case .number: self = .number
        case .move, .crop, .background, .pointer, .emoji, .image, .blur, .magnify, .spotlight: self = .other
        }
    }
}

private extension KeyedDecodingContainer {
    // Only a missing field (pre-Image recipes) defaults. Reject a malformed appearance.
    func decode(_ type: ScreenshotImageAppearance.Type, forKey key: Key) throws -> ScreenshotImageAppearance {
        guard contains(key) else { return .init() }
        return try ScreenshotImageAppearance(from: superDecoder(forKey: key))
    }
}

struct ScreenshotToolStyles: Codable, Equatable {
    struct Stroke: Codable, Equatable {
        var ink: ScreenshotLookColor
        var gradient: StrokeGradient?
        var strokeGradient: MarkGradient?
        var fillGradient: MarkGradient?
        var paint: MarkGradient? { strokeGradient ?? gradient?.paint }
        var width: CGFloat
        var fill: ScreenshotLookColor
        var outline: ScreenshotLookColor
        var outlineWidth: CGFloat
        var alignment: StrokeAlignment
        var start: StrokeCap = .round
        var end: StrokeCap = .round
        var join: StrokeJoin = .round

        var isValid: Bool { AnnotationStrokeMath.widthRange.contains(width) && (0...20).contains(outlineWidth) }
    }

    struct Box: Codable, Equatable {
        var preset: TextBoxPreset
        var fill, border: ScreenshotLookColor
        var width, padding, radius: CGFloat

        init(_ box: TextBoxStyle) {
            preset = box.preset
            fill = ScreenshotLookColor(box.backgroundColor)
            border = ScreenshotLookColor(box.borderColor)
            width = box.borderWidth
            padding = box.padding
            radius = box.cornerRadius
        }

        var style: TextBoxStyle {
            TextBoxStyle(preset: preset, backgroundColor: fill.color, borderColor: border.color,
                         borderWidth: width, padding: padding, cornerRadius: radius)
        }

        var isValid: Bool {
            TextBoxStyle.borderWidthRange.contains(width) && TextBoxStyle.paddingRange.contains(padding)
                && TextBoxStyle.cornerRadiusRange.contains(radius)
        }
    }

    struct Label: Codable, Equatable {
        var accent: ScreenshotLookColor
        var foreground: ScreenshotLookColor?
        var box: Box?
        var family = textSystemFontFamily
        var size: CGFloat = 16
        var bold = false
        var italic = false
        var underline = false
        var pointerWidth: CGFloat?

        var isValid: Bool {
            !family.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && family.count <= 128
                && family.rangeOfCharacter(from: CharacterSet.controlCharacters.union(CharacterSet(charactersIn: "/\\:"))) == nil
                && ScreenshotEditorViewModel.textFontSizeRange.contains(size) && box?.isValid != false
                && (pointerWidth.map { $0 > 0 && $0 <= 120 } ?? true)
        }
    }

    struct Pointer: Codable, Equatable {
        static let sizeRange = emojiMinimumSidePixels...1000
        var kind: PointerAnnotationStyle
        var fill, stroke: ScreenshotLookColor
        var width: CGFloat
        var shadow: Bool
        var size: CGFloat

        init(_ pointer: PointerAppearance, size: CGFloat) {
            kind = pointer.style
            fill = ScreenshotLookColor(pointer.fill)
            stroke = ScreenshotLookColor(pointer.stroke)
            width = pointer.strokeWidth
            shadow = pointer.shadow.enabled
            self.size = size
        }

        var appearance: PointerAppearance {
            PointerAppearance(style: kind, fill: fill.color, stroke: stroke.color, strokeWidth: width,
                              shadow: PointerShadow(enabled: shadow))
        }
    }

    static let strokeKeys = ShapeKind.allCases.map(\.rawValue) + [EditTool.arrow, .line, .pencil].map(\.settingID)
    static let labelKeys = ["plain"] + CalloutShape.allCases.map(\.rawValue)
    var strokes: [String: Stroke] = [:]
    var labels: [String: Label] = [:]
    var shapes = ShapeParameters()
    var arrow = ArrowShapeOptions.classic
    var badge, numeral: ScreenshotLookColor
    var numberSize: CGFloat = 1
    var pointer = Pointer(PointerAppearance(), size: PointerGeometry.defaultSidePixels)
    var lens = MagnifyLens()
    var lensSize = MagnifyLens.defaultSizePercent
    var emoji = EmojiPalette.defaultEmoji
    var image = ScreenshotImageAppearance()
    var redaction: RedactionStrength = .medium
    var pixelate = false

    init(marks: ScreenshotLookMarks) {
        badge = marks.ink
        numeral = marks.numeral
        applySharedPaint(marks)
    }

    mutating func applySharedPaint(_ marks: ScreenshotLookMarks) {
        badge = marks.ink
        numeral = marks.numeral
        for key in Self.strokeKeys {
            let previous = strokes[key]
            let outlined = key == "arrow" || key == "line"
            let gradient = key == EditTool.pencil.settingID ? nil : marks.gradient
            let closed = ShapeKind(rawValue: key)?.isClosed == true
            strokes[key] = Stroke(ink: marks.ink, gradient: gradient?.preset, strokeGradient: gradient?.custom,
                                  fillGradient: closed ? marks.fillGradient : nil, width: marks.width,
                                  fill: closed ? marks.fill : .init(.clear),
                                  outline: marks.outline, outlineWidth: outlined ? marks.outlineWidth : 0,
                                  alignment: previous?.alignment ?? (outlined ? .outside : .center),
                                  start: previous?.start ?? .round, end: previous?.end ?? .round, join: previous?.join ?? .round)
        }
        for key in Self.labelKeys {
            let shape = CalloutShape(rawValue: key)
            var label = labels[key] ?? Label(accent: marks.ink)
            label.accent = marks.ink
            label.foreground = marks.foreground
            if label.box != nil || marks.boxFill != nil || marks.boxBorder != nil {
                let box = label.box?.style ?? shape?.theme(key: marks.ink.color, fontSize: label.size).style ?? .plain
                let paint = marks.textPaint(on: box, shape: shape, overrides: label.box == nil ? [] : [.box],
                                            fontSize: label.size, imageWidth: 800)
                label.box = paint.overrides.contains(.box) ? Box(paint.style) : nil
            }
            labels[key] = label
        }
    }

    var isValid: Bool {
        Set(strokes.keys) == Set(Self.strokeKeys) && strokes.values.allSatisfy(\.isValid)
            && strokes[EditTool.pencil.settingID]?.paint == nil
            && Set(labels.keys) == Set(Self.labelKeys) && labels.values.allSatisfy(\.isValid)
            && ShapeGeometry.cornerRadiusRange.contains(shapes.cornerRadius)
            && ShapeGeometry.starPointsRange.contains(shapes.starPoints)
            && ShapeGeometry.starInnerRatioRange.contains(shapes.starInnerRatio)
            && ShapeGeometry.polygonSidesRange.contains(shapes.polygonSides)
            && ArrowShapeOptions.bendRange.contains(arrow.bend)
            && ArrowShapeOptions.widthScaleRange.contains(arrow.startWidthScale)
            && ArrowShapeOptions.widthScaleRange.contains(arrow.endWidthScale)
            && ArrowShapeOptions.headScaleRange.contains(arrow.headScale)
            && (0.2...2).contains(numberSize) && (0...20).contains(pointer.width)
            && Pointer.sizeRange.contains(pointer.size)
            && MagnifyLens.zoomRange.contains(lens.zoom) && MagnifyLens.sizeRange.contains(lensSize)
            && emoji.count == 1 && EmojiAnnotationMath.emoji(from: emoji) == emoji
            && image.isValid
            && !(pixelate && redaction == .solid)
    }
}

struct ScreenshotDefaultToolPreferences {
    static let key = "screenshotEditor.defaultAnnotationTools"
    let defaults: UserDefaults

    enum Failure: LocalizedError {
        case invalid

        var errorDescription: String? { "The default annotation settings contain unsupported values." }
    }

    private func read(over fallback: ScreenshotToolStyles) throws -> ScreenshotToolStyles? {
        guard let stored = defaults.object(forKey: Self.key) else { return nil }
        guard let data = stored as? Data else { throw Failure.invalid }
        let saved = try JSONDecoder().decode(ScreenshotToolStyles.self, from: data)
        guard resolved(saved, over: fallback).isValid else { throw Failure.invalid }
        return saved
    }

    private func resolved(_ saved: ScreenshotToolStyles, over fallback: ScreenshotToolStyles) -> ScreenshotToolStyles {
        var result = saved
        result.strokes = fallback.strokes.merging(saved.strokes) { _, saved in saved }
        return result
    }

    func load(over fallback: ScreenshotToolStyles) throws -> ScreenshotToolStyles {
        try read(over: fallback).map { resolved($0, over: fallback) } ?? fallback
    }

    func remember(from before: ScreenshotToolStyles, to after: ScreenshotToolStyles,
                  fallback: ScreenshotToolStyles) throws {
        guard before != after else { return }
        let stored = try read(over: fallback)
        var saved = stored ?? fallback
        // Leave untouched stroke variants unset so their starting width can still follow image size.
        if stored == nil { saved.strokes = [:] }
        for (key, next) in after.strokes {
            guard let previous = before.strokes[key], previous != next else { continue }
            var stroke = saved.strokes[key] ?? next
            func update<Value: Equatable>(_ field: WritableKeyPath<ScreenshotToolStyles.Stroke, Value>) {
                if previous[keyPath: field] != next[keyPath: field] { stroke[keyPath: field] = next[keyPath: field] }
            }
            update(\.ink)
            update(\.gradient)
            update(\.strokeGradient)
            update(\.fillGradient)
            update(\.width)
            update(\.fill)
            update(\.outline)
            update(\.outlineWidth)
            update(\.alignment)
            update(\.start)
            update(\.end)
            update(\.join)
            saved.strokes[key] = stroke
        }
        for (key, label) in after.labels where before.labels[key] != label {
            saved.labels[key] = label
        }
        func update<Value: Equatable>(_ field: WritableKeyPath<ScreenshotToolStyles, Value>) {
            if before[keyPath: field] != after[keyPath: field] { saved[keyPath: field] = after[keyPath: field] }
        }
        update(\.shapes.starPoints)
        update(\.shapes.starInnerRatio)
        update(\.shapes.polygonSides)
        update(\.shapes.cornerRadius)
        update(\.arrow)
        update(\.badge)
        update(\.numeral)
        update(\.numberSize)
        update(\.pointer)
        update(\.lens)
        update(\.lensSize)
        update(\.emoji)
        update(\.image.opacity)
        update(\.image.cornerRadius)
        update(\.image.dropShadow.enabled)
        update(\.image.dropShadow.blur)
        update(\.image.dropShadow.opacity)
        update(\.image.dropShadow.offsetX)
        update(\.image.dropShadow.offsetY)
        update(\.redaction)
        update(\.pixelate)
        guard resolved(saved, over: fallback).isValid else { throw Failure.invalid }
        if saved != stored { defaults.set(try JSONEncoder().encode(saved), forKey: Self.key) }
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

    /// A copy named "<name> copy", "<name> copy 2" and so on, never "Custom" or a name in use.
    func duplicate(_ look: ScreenshotLook) throws -> ScreenshotLook {
        guard looks.contains(look) else { throw Failure.changed }
        func key(_ name: String) -> String { name.folding(options: .caseInsensitive, locale: nil) }
        let taken = Set(looks.map { key($0.name) } + ["custom"])
        var count = 1
        var name = "\(look.name) copy"
        while taken.contains(key(name)) {
            count += 1
            name = "\(look.name) copy \(count)"
        }
        return try create(name: name, style: look.style)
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
        let data = try JSONEncoder().encode(File(version: 2, looks: next))
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: url, options: .atomic)
        looks = next
    }

    private func read() throws -> [ScreenshotLook] {
        do {
            let data = try Data(contentsOf: url)
            let file = try JSONDecoder().decode(File.self, from: data)
            guard file.version == 2 else { throw Failure.invalid }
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
            guard ids.insert(look.id).inserted, look.style.canvas.isValid, look.style.tools.isValid else { throw Failure.invalid }
            guard !look.name.isEmpty, look.name == look.name.trimmingCharacters(in: .whitespacesAndNewlines),
                  StudioStyleFile.isOneLine(look.name) else { throw Failure.name }
            guard names.insert(look.name.folding(options: .caseInsensitive, locale: nil)).inserted else { throw Failure.duplicate }
        }
    }
}
