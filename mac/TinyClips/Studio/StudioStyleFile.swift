import Foundation

/// A style file or catalog that cannot be used. `field` names the value at fault, or is empty for the
/// whole file.
struct StudioStyleInvalid: Error, Equatable, LocalizedError {
    let field: String
    let message: String
    /// The file was made by a newer version of Tiny Clips.
    var isNewerVersion = false

    var errorDescription: String? { message }
}

// MARK: - Portable file

/// A style with a name, as one portable file (docs/studio-style-format.md).
struct StudioStyleFile: Equatable, Sendable {
    static let formatName = "tinyclips-studio-style"
    static let currentVersion = 1
    static let fileExtension = ".tinyclips-style.json"
    static let maxFileBytes = 1024 * 1024
    static let maxNameLength = 100
    static let maxDescriptionLength = 500

    var name: String
    var description: String?
    var style: StudioStyle

    init(name: String, description: String? = nil, style: StudioStyle) {
        self.name = name
        self.description = description
        self.style = style
    }

    /// The name trimmed, or nil when it is empty, longer than 100 characters, or not on one line.
    static func validName(_ name: String) -> String? {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, trimmed.count <= maxNameLength, isOneLine(trimmed) else { return nil }
        return trimmed
    }

    /// The description trimmed, nil when it is empty, and an error when it is too long.
    static func validDescription(_ description: String?) throws -> String? {
        guard let trimmed = description?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty else { return nil }
        guard trimmed.count <= maxDescriptionLength else {
            throw StudioStyleInvalid(
                field: "description", message: "description must be at most \(maxDescriptionLength) characters."
            )
        }
        return trimmed
    }

    static func isOneLine(_ text: String) -> Bool {
        text.unicodeScalars.allSatisfy { scalar in
            switch scalar.properties.generalCategory {
            case .control, .lineSeparator, .paragraphSeparator: return false
            default: return true
            }
        }
    }

    /// The name of the file a style is exported to, such as "Product docs.tinyclips-style.json".
    static func fileName(for name: String) -> String {
        let stem = StudioPlanTemplateStore.keptStem(name).isEmpty ? "Style" : StudioPlanTemplateStore.fileStem(name)
        return stem + fileExtension
    }

    static func read(_ json: String) throws -> StudioStyleFile {
        guard json.utf8.count <= maxFileBytes else {
            throw StudioStyleInvalid(field: "", message: "The style file is larger than 1 MB.")
        }
        let root: StudioJSONValue
        do {
            root = try JSONDecoder().decode(StudioJSONValue.self, from: Data(json.utf8))
        } catch {
            throw StudioStyleInvalid(field: "", message: "The style file is not valid JSON: " + error.localizedDescription)
        }
        return try read(root)
    }

    private static var tooLarge: StudioStyleInvalid {
        StudioStyleInvalid(field: "", message: "The style file is larger than 1 MB.")
    }

    /// The bytes of a style file on disk. A file over the cap is refused from its size, or after
    /// reading one byte more than the cap, so a huge file is never loaded.
    static func bytes(of url: URL) throws -> Data {
        if let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize, size > maxFileBytes {
            throw tooLarge
        }
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        let data = try handle.read(upToCount: maxFileBytes + 1) ?? Data()
        guard data.count <= maxFileBytes else { throw tooLarge }
        return data
    }

    /// Reads file bytes: at most 1 MB of strict UTF-8, with an optional byte order mark.
    static func read(data: Data) throws -> StudioStyleFile {
        guard data.count <= maxFileBytes else { throw tooLarge }
        let byteOrderMark: [UInt8] = [0xEF, 0xBB, 0xBF]
        var bytes = data
        while bytes.starts(with: byteOrderMark) {
            bytes = bytes.dropFirst(byteOrderMark.count)
        }
        guard let json = String(validatingUTF8Data: bytes) else {
            throw StudioStyleInvalid(field: "", message: "The style file is not UTF-8 text.")
        }
        return try read(json)
    }

    /// The portable file text, always ending in a line feed.
    func write() throws -> String {
        guard let name = Self.validName(name) else {
            throw StudioStyleInvalid(
                field: "name", message: "name must be 1 to \(Self.maxNameLength) characters on one line."
            )
        }
        var writer = TemplateWriter()
        writer.beginObject(nil)
        writer.string("format", Self.formatName)
        writer.raw("version", String(Self.currentVersion))
        writer.string("name", name)
        writer.optional("description", try Self.validDescription(description))
        style.write(to: &writer)
        writer.endObject()
        let json = writer.text + "\n"

        // A file that does not read back would be rejected by every reader, so it is never written.
        _ = try Self.read(json)
        return json
    }

    private static func read(_ root: StudioJSONValue) throws -> StudioStyleFile {
        guard case .object(let object) = root else {
            throw StudioStyleInvalid(field: "", message: "The style file must be a JSON object.")
        }
        guard case .string(formatName)? = object["format"] else {
            throw StudioStyleInvalid(
                field: "format", message: "format must be \"\(formatName)\". This is not a Tiny Clips Studio style file."
            )
        }
        guard case .number(let version)? = object["version"], version.isFinite,
              version.rounded(.towardZero) == version, version >= 1 else {
            throw StudioStyleInvalid(field: "version", message: "version is missing or invalid.")
        }
        guard version <= Double(currentVersion) else {
            throw StudioStyleInvalid(
                field: "version", message: "This style was made by a newer version of Tiny Clips.", isNewerVersion: true
            )
        }
        let fields = StudioStyleFields(object: object, path: "")
        guard case .string(let rawName)? = object["name"] else {
            throw StudioStyleInvalid(field: "name", message: "name is required.")
        }
        guard let name = validName(rawName) else {
            throw StudioStyleInvalid(
                field: "name", message: "name must be 1 to \(maxNameLength) characters on one line."
            )
        }
        let description = try validDescription(try fields.text("description"))
        return StudioStyleFile(name: name, description: description, style: try StudioStyle.read(from: fields))
    }
}

// MARK: - Style body

extension StudioStyle {
    /// Reads the six parts of a style from an object, with the rules of the portable file.
    static func read(from fields: StudioStyleFields) throws -> StudioStyle {
        let defaults = StudioStyle()
        var style = StudioStyle()

        let canvas = try fields.part("canvas")
        style.canvas.aspect = try canvas.choice("aspect", defaults.canvas.aspect)
        style.canvas.padding = try canvas.number("padding") ?? defaults.canvas.padding
        let background = try canvas.part("background")
        style.canvas.background.style = try background.choice("style", defaults.canvas.background.style)
        style.canvas.background.primary = try background.color("primary", defaults.canvas.background.primary)
        // An explicit null means no second color, and a missing one means the default.
        if case .null? = background.object["secondary"] {
            style.canvas.background.secondary = nil
        } else {
            style.canvas.background.secondary = try background.color("secondary", defaults.canvas.background.secondary ?? "")
        }
        style.canvas.background.gradientDirectionDegrees = try background.number("gradientDirectionDegrees")
            ?? defaults.canvas.background.gradientDirectionDegrees
        style.canvas.markDefaults = readMarkDefaults(canvas.markPart("markDefaults"))

        let screen = try fields.part("screen")
        style.screen.cornerRadius = try screen.number("cornerRadius") ?? defaults.screen.cornerRadius
        style.screen.shadow = try screen.number("shadow") ?? defaults.screen.shadow

        let camera = try fields.part("camera")
        style.camera.shape = try camera.choice("shape", defaults.camera.shape)
        style.camera.cornerRadius = try camera.number("cornerRadius") ?? defaults.camera.cornerRadius
        style.camera.mirror = try camera.flag("mirror") ?? defaults.camera.mirror
        style.camera.borderWidth = try camera.number("borderWidth") ?? defaults.camera.borderWidth
        style.camera.borderColor = try camera.color("borderColor", defaults.camera.borderColor)
        style.camera.shadow = try camera.number("shadow") ?? defaults.camera.shadow
        style.camera.cutout = try camera.choice("cutout", defaults.camera.cutout)

        let clicks = try fields.part("clicks")
        style.clicks.color = try clicks.color("color", defaults.clicks.color)
        style.clicks.size = try clicks.number("size") ?? defaults.clicks.size
        style.clicks.strokeWidth = try clicks.number("strokeWidth") ?? defaults.clicks.strokeWidth
        style.clicks.opacity = try clicks.number("opacity") ?? defaults.clicks.opacity
        style.clicks.duration = try clicks.number("duration") ?? defaults.clicks.duration
        style.clicks.style = try clicks.choice("style", defaults.clicks.style)

        let pointer = try fields.part("pointer")
        style.pointer.size = try pointer.number("size") ?? defaults.pointer.size
        style.pointer.smoothing = try pointer.number("smoothing") ?? defaults.pointer.smoothing
        style.pointer.hideWhenIdle = try pointer.flag("hideWhenIdle") ?? defaults.pointer.hideWhenIdle
        style.pointer.idleDelay = try pointer.number("idleDelay") ?? defaults.pointer.idleDelay
        style.pointer.clickBounce = try pointer.flag("clickBounce") ?? defaults.pointer.clickBounce
        style.pointer.clickBounceStyle = try pointer.choice("clickBounceStyle", defaults.pointer.clickBounceStyle)
        style.pointer.clickBounceAmount = try pointer.number("clickBounceAmount") ?? defaults.pointer.clickBounceAmount

        let captions = try fields.part("captions")
        style.captions.size = try captions.choice("size", defaults.captions.size)
        style.captions.position = try captions.choice("position", defaults.captions.position)
        style.captions.appearance = try captions.choice("appearance", defaults.captions.appearance)

        return style.normalized()
    }

    private static func readMarkDefaults(_ fields: StudioStyleFields) -> StudioMarkDefaults {
        let arrow = fields.markPart("arrow")
        let line = fields.markPart("line")
        let pointer = fields.markPart("pointer")
        let shape = fields.markPart("shape")
        let callout = fields.markPart("callout")
        let text = fields.markPart("text")
        return StudioMarkDefaults(
            arrow: .init(fill: arrow.markColor("fill"), style: arrow.markGradient, strokeGradient: arrow.paint("strokeGradient")),
            line: .init(fill: line.markColor("fill"), style: line.markGradient, strokeGradient: line.paint("strokeGradient")),
            pointer: .init(fill: pointer.markColor("fill"), fillOpacity: pointer.markNumber("fillOpacity")),
            shape: .init(
                fill: shape.markColor("fill"), style: shape.markGradient, strokeGradient: shape.paint("strokeGradient"),
                shapeFill: shape.markColor("shapeFill"), fillGradient: shape.paint("fillGradient"),
                shapeFillOpacity: shape.markNumber("shapeFillOpacity")
            ),
            callout: .init(
                fill: callout.markColor("fill"),
                textColor: callout.markColor("textColor"),
                calloutShape: callout.markCalloutShape("calloutShape")
            ),
            text: .init(
                fill: text.markColor("fill"),
                textColor: text.markColor("textColor"),
                fillOpacity: text.markNumber("fillOpacity")
            ),
            fadeIn: fields.markNumber("fadeIn"),
            fadeOut: fields.markNumber("fadeOut")
        )
    }

    /// Writes the six parts with every property, in the order of the portable file.
    func write(to writer: inout TemplateWriter) {
        let style = normalized()
        writer.beginObject("canvas")
        writer.string("aspect", style.canvas.aspect.rawValue)
        writer.raw("padding", TemplateWriter.number(style.canvas.padding))
        writer.beginObject("background")
        writer.string("style", style.canvas.background.style.rawValue)
        writer.string("primary", style.canvas.background.primary)
        if let secondary = style.canvas.background.secondary {
            writer.string("secondary", secondary)
        } else {
            writer.raw("secondary", "null")
        }
        writer.raw("gradientDirectionDegrees", TemplateWriter.number(style.canvas.background.gradientDirectionDegrees))
        writer.endObject()
        Self.writeMarkDefaults(style.canvas.markDefaults, to: &writer)
        writer.endObject()

        writer.beginObject("screen")
        writer.raw("cornerRadius", TemplateWriter.number(style.screen.cornerRadius))
        writer.raw("shadow", TemplateWriter.number(style.screen.shadow))
        writer.endObject()

        writer.beginObject("camera")
        writer.string("shape", style.camera.shape.rawValue)
        writer.raw("cornerRadius", TemplateWriter.number(style.camera.cornerRadius))
        writer.raw("mirror", style.camera.mirror ? "true" : "false")
        writer.raw("borderWidth", TemplateWriter.number(style.camera.borderWidth))
        writer.string("borderColor", style.camera.borderColor)
        writer.raw("shadow", TemplateWriter.number(style.camera.shadow))
        writer.string("cutout", style.camera.cutout.rawValue)
        writer.endObject()

        writer.beginObject("clicks")
        writer.string("color", style.clicks.color)
        writer.raw("size", TemplateWriter.number(style.clicks.size))
        writer.raw("strokeWidth", TemplateWriter.number(style.clicks.strokeWidth))
        writer.raw("opacity", TemplateWriter.number(style.clicks.opacity))
        writer.raw("duration", TemplateWriter.number(style.clicks.duration))
        if style.clicks.style != .ring {
            writer.string("style", style.clicks.style.rawValue)
        }
        writer.endObject()

        // Unlike clicks.style, every pointer property is written, defaults too.
        writer.beginObject("pointer")
        writer.raw("size", TemplateWriter.number(style.pointer.size))
        writer.raw("smoothing", TemplateWriter.number(style.pointer.smoothing))
        writer.raw("hideWhenIdle", style.pointer.hideWhenIdle ? "true" : "false")
        writer.raw("idleDelay", TemplateWriter.number(style.pointer.idleDelay))
        writer.raw("clickBounce", style.pointer.clickBounce ? "true" : "false")
        writer.string("clickBounceStyle", style.pointer.clickBounceStyle.rawValue)
        writer.raw("clickBounceAmount", TemplateWriter.number(style.pointer.clickBounceAmount))
        writer.endObject()

        writer.beginObject("captions")
        writer.string("size", style.captions.size.rawValue)
        writer.string("position", style.captions.position.rawValue)
        writer.string("appearance", style.captions.appearance.rawValue)
        writer.endObject()
    }

    private static func writePaint(_ name: String, _ paint: MarkGradient?, to writer: inout TemplateWriter) {
        guard let paint else { return }
        writer.beginObject(name)
        writer.string("start", paint.start)
        writer.string("end", paint.end)
        if let angle = paint.angle { writer.raw("angle", TemplateWriter.number(angle)) }
        writer.endObject()
    }

    private static func writeMarkDefaults(_ marks: StudioMarkDefaults, to writer: inout TemplateWriter) {
        guard !marks.isEmpty else { return }
        writer.beginObject("markDefaults")
        if !marks.arrow.isEmpty {
            writer.beginObject("arrow")
            writer.optional("fill", marks.arrow.fill)
            writer.optional("style", marks.arrow.style?.rawValue)
            writePaint("strokeGradient", marks.arrow.strokeGradient, to: &writer)
            writer.endObject()
        }
        if !marks.line.isEmpty {
            writer.beginObject("line")
            writer.optional("fill", marks.line.fill)
            writer.optional("style", marks.line.style?.rawValue)
            writePaint("strokeGradient", marks.line.strokeGradient, to: &writer)
            writer.endObject()
        }
        if !marks.shape.isEmpty {
            writer.beginObject("shape")
            writer.optional("fill", marks.shape.fill)
            writer.optional("style", marks.shape.style?.rawValue)
            writePaint("strokeGradient", marks.shape.strokeGradient, to: &writer)
            writer.optional("shapeFill", marks.shape.shapeFill)
            writePaint("fillGradient", marks.shape.fillGradient, to: &writer)
            if let opacity = marks.shape.shapeFillOpacity {
                writer.raw("shapeFillOpacity", TemplateWriter.number(opacity))
            }
            writer.endObject()
        }
        if !marks.callout.isEmpty {
            writer.beginObject("callout")
            writer.optional("fill", marks.callout.fill)
            writer.optional("textColor", marks.callout.textColor)
            writer.optional("calloutShape", marks.callout.calloutShape?.rawValue)
            writer.endObject()
        }
        if !marks.text.isEmpty {
            writer.beginObject("text")
            writer.optional("fill", marks.text.fill)
            writer.optional("textColor", marks.text.textColor)
            if let opacity = marks.text.fillOpacity {
                writer.raw("fillOpacity", TemplateWriter.number(opacity))
            }
            writer.endObject()
        }
        if !marks.pointer.isEmpty {
            writer.beginObject("pointer")
            writer.optional("fill", marks.pointer.fill)
            if let opacity = marks.pointer.fillOpacity {
                writer.raw("fillOpacity", TemplateWriter.number(opacity))
            }
            writer.endObject()
        }
        if let seconds = StudioMarkDefaults.clampedFade(marks.fadeIn) {
            writer.raw("fadeIn", TemplateWriter.number(seconds))
        }
        if let seconds = StudioMarkDefaults.clampedFade(marks.fadeOut) {
            writer.raw("fadeOut", TemplateWriter.number(seconds))
        }
        writer.endObject()
    }
}

/// An object of a style file and the path that names it in error messages.
struct StudioStyleFields {
    let object: [String: StudioJSONValue]
    let path: String

    private func name(_ key: String) -> String { path.isEmpty ? key : path + "." + key }

    private func present(_ key: String) -> StudioJSONValue? {
        guard let value = object[key], value != .null else { return nil }
        return value
    }

    private func invalid(_ key: String, _ requirement: String) -> StudioStyleInvalid {
        StudioStyleInvalid(field: name(key), message: "\(name(key)) \(requirement)")
    }

    /// A part or kind of the style; an empty object when it is missing or null.
    func part(_ key: String) throws -> StudioStyleFields {
        guard let value = present(key) else { return StudioStyleFields(object: [:], path: name(key)) }
        guard case .object(let object) = value else { throw invalid(key, "must be an object.") }
        return StudioStyleFields(object: object, path: name(key))
    }

    /// Unknown or malformed mark kinds are omitted; each known mark property is independently optional.
    func markPart(_ key: String) -> StudioStyleFields {
        guard case .object(let object)? = present(key) else {
            return StudioStyleFields(object: [:], path: name(key))
        }
        return StudioStyleFields(object: object, path: name(key))
    }

    func number(_ key: String) throws -> Double? {
        guard let value = present(key) else { return nil }
        guard case .number(let number) = value, number.isFinite else { throw invalid(key, "must be a number.") }
        return number
    }

    func text(_ key: String) throws -> String? {
        guard let value = present(key) else { return nil }
        guard case .string(let text) = value else { throw invalid(key, "must be text.") }
        return text
    }

    func flag(_ key: String) throws -> Bool? {
        guard let value = present(key) else { return nil }
        guard case .bool(let flag) = value else { throw invalid(key, "must be true or false.") }
        return flag
    }

    /// An enumeration value; one that is not recognized reads as the default.
    func choice<Value: StudioStringEnum>(_ key: String, _ fallback: Value) throws -> Value {
        guard let text = try text(key) else { return fallback }
        return Value(rawValue: text) ?? fallback
    }

    /// `#RRGGBB` or `#RRGGBBAA` in uppercase, with an alpha dropped; anything else takes `fallback`.
    func color(_ key: String, _ fallback: String) throws -> String {
        guard let text = try text(key) else { return fallback }
        return StudioStyle.normalizedColor(text) ?? fallback
    }

    /// A mark color: `#RRGGBB` only, and anything else is not set.
    func markColor(_ key: String) -> String? {
        guard case .string(let text)? = present(key) else { return nil }
        return StudioMarkDefaults.normalizedColor(text)
    }

    func paint(_ key: String) -> MarkGradient? {
        let fields = markPart(key)
        guard let start = fields.markColor("start"), let end = fields.markColor("end") else { return nil }
        let angle = fields.markNumber("angle")
        if fields.present("angle") != nil, !(angle.map { (0...360).contains($0) } ?? false) { return nil }
        return MarkGradient(start: start, end: end, angle: angle)
    }

    var markGradient: StrokeGradient? {
        guard case .string(let name)? = present("style") else { return nil }
        return StrokeGradient(rawValue: name)
    }

    func markNumber(_ key: String) -> Double? {
        guard case .number(let number)? = present(key), number.isFinite else { return nil }
        return number
    }

    /// The shape a new callout starts with. Anything but rectangle, oval or thought is not set.
    func markCalloutShape(_ key: String) -> CalloutShape? {
        guard case .string(let text)? = present(key) else { return nil }
        return CalloutShape(rawValue: text)
    }
}
