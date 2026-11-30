import Foundation

// MARK: - Template

/// A reusable list of plan segments without media (docs/studio-plan-template-format.md).
struct StudioPlanTemplate: Equatable, Sendable {
    static let formatName = "tinyclips-plan-template"
    static let currentVersion = 1
    static let fileExtension = ".tinyclips-plan.json"
    static let maxFileBytes = 1024 * 1024
    static let maxNameLength = 100
    static let maxDescriptionLength = 500
    static let maxSegments = 50
    static let maxTitleLength = 120
    static let maxNotesLength = 4000
    static let maxScriptLength = 20000
    static let maxDeviceLength = 200
    static let untitledSegment = "Untitled segment"

    var name: String
    var description: String?
    var segments: [StudioPlanTemplateSegment]

    init(name: String, description: String? = nil, segments: [StudioPlanTemplateSegment]) {
        self.name = name
        self.description = description
        self.segments = segments
    }

    /// Keeps only what a template holds. An empty title becomes "Untitled segment"; long titles are shortened.
    static func fromPlan(name: String, description: String?, plan: StudioPlan) -> StudioPlanTemplate {
        let trimmedDescription = description?.trimmingCharacters(in: .whitespacesAndNewlines)
        return StudioPlanTemplate(
            name: name.trimmingCharacters(in: .whitespacesAndNewlines),
            description: trimmedDescription?.isEmpty == false ? trimmedDescription : nil,
            segments: plan.segments.map { segment in
                let title = segment.title.trimmingCharacters(in: .whitespacesAndNewlines)
                return StudioPlanTemplateSegment(
                    title: shorten(title.isEmpty ? untitledSegment : title, maxTitleLength),
                    notes: segment.notes?.isEmpty == false ? segment.notes : nil,
                    script: segment.script?.isEmpty == false ? segment.script : nil,
                    capture: segment.capture,
                    recording: segment.recording?.isEmpty == false ? segment.recording : nil,
                    layout: segment.layout
                )
            }
        )
    }

    /// New, not-recorded plan segments for this template, each with a fresh ID.
    func createSegments(newID: () -> String = { UUID().uuidString.lowercased() }) -> [StudioPlanSegment] {
        segments.map { segment in
            StudioPlanSegment(
                id: newID(),
                title: segment.title,
                notes: segment.notes,
                script: segment.script,
                status: .notRecorded,
                capture: segment.capture,
                recording: segment.recording,
                layout: segment.layout
            )
        }
    }

    /// Lengths count user-perceived characters, as Windows counts text elements.
    static func length(_ value: String) -> Int {
        value.count
    }

    static func shorten(_ value: String, _ maximum: Int) -> String {
        guard value.count > maximum else { return value }
        return String(value.prefix(maximum)).trimmingTrailingWhitespace()
    }
}

struct StudioPlanTemplateSegment: Equatable, Sendable {
    var title: String
    var notes: String?
    var script: String?
    var capture: StudioPlanCapture?
    var recording: StudioPlanRecording?
    var layout: StudioLayout?

    init(
        title: String,
        notes: String? = nil,
        script: String? = nil,
        capture: StudioPlanCapture? = nil,
        recording: StudioPlanRecording? = nil,
        layout: StudioLayout? = nil
    ) {
        self.title = title
        self.notes = notes
        self.script = script
        self.capture = capture
        self.recording = recording
        self.layout = layout
    }
}

/// A template that was read, and the field paths of values that were replaced because they were not understood.
struct StudioPlanTemplateReadResult: Equatable, Sendable {
    var template: StudioPlanTemplate
    var warnings: [String]

    /// What to tell the user about `warnings`, or nil when every value was understood.
    var warningMessage: String? { Self.describeWarnings(template.name, count: warnings.count) }

    static func describeWarnings(_ templateName: String, count: Int) -> String? {
        switch count {
        case ...0: return nil
        case 1: return "One setting in “\(templateName)” wasn't recognized, so its segment uses the default instead."
        default: return "\(count) settings in “\(templateName)” weren't recognized, so their segments use the defaults instead."
        }
    }
}

/// A template file that cannot be used. `field` names the value at fault, or is empty for the whole file.
struct StudioPlanTemplateInvalid: Error, Equatable, LocalizedError {
    let field: String
    let message: String
    /// The file was made by a newer version of Tiny Clips.
    var isNewerVersion = false

    var errorDescription: String? { message }
}

extension String {
    func trimmingTrailingWhitespace() -> String {
        var result = Substring(self)
        while let last = result.last, last.isWhitespace {
            result.removeLast()
        }
        return String(result)
    }
}

// MARK: - Reading and Writing

enum StudioPlanTemplateJSON {
    static func read(_ json: String) throws -> StudioPlanTemplateReadResult {
        guard json.utf8.count <= StudioPlanTemplate.maxFileBytes else {
            throw StudioPlanTemplateInvalid(field: "", message: "The template is larger than 1 MB.")
        }
        let root: StudioJSONValue
        do {
            root = try JSONDecoder().decode(StudioJSONValue.self, from: Data(json.utf8))
        } catch {
            throw StudioPlanTemplateInvalid(field: "", message: "The template is not valid JSON: " + error.localizedDescription)
        }
        return try read(root)
    }

    /// Reads template file bytes: at most 1 MB of strict UTF-8, with an optional byte order mark.
    static func read(data: Data) throws -> StudioPlanTemplateReadResult {
        guard data.count <= StudioPlanTemplate.maxFileBytes else {
            throw StudioPlanTemplateInvalid(field: "", message: "The template is larger than 1 MB.")
        }
        guard var json = String(validatingUTF8Data: data) else {
            throw StudioPlanTemplateInvalid(field: "", message: "The template is not UTF-8 text.")
        }
        while json.unicodeScalars.first == "\u{FEFF}" {
            json.unicodeScalars.removeFirst()
        }
        return try read(json)
    }

    static func write(_ template: StudioPlanTemplate) throws -> String {
        var writer = TemplateWriter()
        writer.beginObject(nil)
        writer.string("format", StudioPlanTemplate.formatName)
        writer.raw("version", String(StudioPlanTemplate.currentVersion))
        writer.string("name", template.name.trimmingCharacters(in: .whitespacesAndNewlines))
        writer.optional("description", template.description)
        writer.beginArray("segments")
        for segment in template.segments {
            writer.beginObject(nil)
            writer.string("title", segment.title.trimmingCharacters(in: .whitespacesAndNewlines))
            writer.optional("notes", segment.notes)
            writer.optional("script", segment.script)
            if let capture = segment.capture {
                writeCapture(&writer, capture)
            }
            if let recording = segment.recording, !recording.isEmpty {
                writer.beginObject("recording")
                writer.optional("microphone", recording.microphone)
                writer.optional("microphoneDevice", recording.microphoneDevice)
                writer.optional("systemAudio", recording.systemAudio)
                writer.optional("camera", recording.camera)
                writer.optional("cameraDevice", recording.cameraDevice)
                writer.endObject()
            }
            if let layout = segment.layout {
                writer.string("layout", layout.rawValue)
            }
            writer.endObject()
        }
        writer.endArray()
        writer.endObject()
        let json = writer.text + "\n"

        // A template that does not read back would be rejected by every reader, so it is never written.
        _ = try read(json)
        return json
    }

    private static func writeCapture(_ writer: inout TemplateWriter, _ capture: StudioPlanCapture) {
        writer.beginObject("capture")
        writer.string("mode", capture.mode.rawValue)
        if let display = capture.display, display.name?.isEmpty == false || display.index != nil {
            writer.beginObject("display")
            writer.optional("name", display.name)
            if let index = display.index {
                writer.raw("index", String(index))
            }
            writer.endObject()
        }
        if let window = capture.window, window.appName?.isEmpty == false || window.titleContains?.isEmpty == false {
            writer.beginObject("window")
            writer.optional("appName", window.appName)
            writer.optional("titleContains", window.titleContains)
            writer.endObject()
        }
        if let region = capture.region, region.isValid {
            writer.beginObject("region")
            writer.raw("x", TemplateWriter.number(region.x))
            writer.raw("y", TemplateWriter.number(region.y))
            writer.raw("width", TemplateWriter.number(region.width))
            writer.raw("height", TemplateWriter.number(region.height))
            writer.endObject()
        }
        writer.endObject()
    }

    private static func read(_ root: StudioJSONValue) throws -> StudioPlanTemplateReadResult {
        guard case .object(let object) = root else {
            throw StudioPlanTemplateInvalid(field: "", message: "The template must be a JSON object.")
        }
        guard case .string(StudioPlanTemplate.formatName)? = object["format"] else {
            throw StudioPlanTemplateInvalid(field: "format", message: "This file is not a Tiny Clips plan template.")
        }
        guard case .number(let version)? = object["version"], let versionNumber = wholeNumber(version), versionNumber >= 1 else {
            throw StudioPlanTemplateInvalid(field: "version", message: "The template version is missing or invalid.")
        }
        guard versionNumber <= Double(StudioPlanTemplate.currentVersion) else {
            throw StudioPlanTemplateInvalid(
                field: "version", message: "This template was made by a newer version of Tiny Clips.", isNewerVersion: true
            )
        }

        let name = try requiredText(object, "name", "name", StudioPlanTemplate.maxNameLength)
        let description = try optionalText(object, "description", "description", StudioPlanTemplate.maxDescriptionLength)
        guard case .array(let elements)? = object["segments"] else {
            throw StudioPlanTemplateInvalid(field: "segments", message: "The template has no segments.")
        }
        guard !elements.isEmpty else {
            throw StudioPlanTemplateInvalid(field: "segments", message: "The template has no segments.")
        }
        guard elements.count <= StudioPlanTemplate.maxSegments else {
            throw StudioPlanTemplateInvalid(
                field: "segments",
                message: "The template has \(elements.count) segments; at most \(StudioPlanTemplate.maxSegments) are allowed."
            )
        }

        var warnings: [String] = []
        var segments: [StudioPlanTemplateSegment] = []
        for (index, element) in elements.enumerated() {
            segments.append(try readSegment(element, "segments[\(index)]", &warnings))
        }
        return StudioPlanTemplateReadResult(
            template: StudioPlanTemplate(name: name, description: description, segments: segments),
            warnings: warnings
        )
    }

    private static func readSegment(
        _ element: StudioJSONValue,
        _ path: String,
        _ warnings: inout [String]
    ) throws -> StudioPlanTemplateSegment {
        guard case .object(let object) = element else {
            throw StudioPlanTemplateInvalid(field: path, message: "Each segment must be an object.")
        }
        var layout: StudioLayout?
        if let value = present(object, "layout") {
            if case .string(let text) = value { layout = StudioLayout(rawValue: text) }
            if layout == nil { warnings.append(path + ".layout") }
        }
        let title = try requiredText(object, "title", path + ".title", StudioPlanTemplate.maxTitleLength)
        let notes = try optionalText(object, "notes", path + ".notes", StudioPlanTemplate.maxNotesLength)
        let script = try optionalText(object, "script", path + ".script", StudioPlanTemplate.maxScriptLength)
        let capture = try present(object, "capture").map { try readCapture($0, path + ".capture", &warnings) }
        let recording = try present(object, "recording").map { try readRecording($0, path + ".recording") }
        return StudioPlanTemplateSegment(
            title: title, notes: notes, script: script, capture: capture, recording: recording, layout: layout
        )
    }

    private static func readCapture(
        _ element: StudioJSONValue,
        _ path: String,
        _ warnings: inout [String]
    ) throws -> StudioPlanCapture {
        let object = try requireObject(element, path)
        var mode = StudioCaptureMode.ask
        if let value = present(object, "mode") {
            if case .string(let text) = value, let parsed = StudioCaptureMode(rawValue: text) {
                mode = parsed
            } else {
                warnings.append(path + ".mode")
            }
        }

        var display: StudioPlanDisplay?
        if let value = present(object, "display") {
            let displayObject = try requireObject(value, path + ".display")
            var index: Int?
            if let indexValue = present(displayObject, "index") {
                guard case .number(let number) = indexValue, let whole = wholeNumber(number),
                      whole >= 0, whole <= Double(Int32.max) else {
                    throw StudioPlanTemplateInvalid(
                        field: path + ".display.index", message: "A display index must be a whole number of at least 0."
                    )
                }
                index = Int(whole)
            }
            display = StudioPlanDisplay(
                name: try optionalText(displayObject, "name", path + ".display.name", StudioPlanTemplate.maxDeviceLength),
                index: index
            )
        }

        var window: StudioPlanWindow?
        if let value = present(object, "window") {
            let windowObject = try requireObject(value, path + ".window")
            window = StudioPlanWindow(
                appName: try optionalText(windowObject, "appName", path + ".window.appName", StudioPlanTemplate.maxDeviceLength),
                titleContains: try optionalText(
                    windowObject, "titleContains", path + ".window.titleContains", StudioPlanTemplate.maxDeviceLength
                )
            )
        }

        var region: StudioPlanRegion?
        if let value = present(object, "region") {
            region = readRegion(value)
            if region == nil { warnings.append(path + ".region") }
        }
        return StudioPlanCapture(mode: mode, display: display, window: window, region: region)
    }

    private static func readRegion(_ element: StudioJSONValue) -> StudioPlanRegion? {
        guard case .object(let object) = element else { return nil }
        func number(_ name: String) -> Double {
            if case .number(let value)? = object[name] { return value }
            return .nan
        }
        let region = StudioPlanRegion(x: number("x"), y: number("y"), width: number("width"), height: number("height"))
        return region.isValid ? region : nil
    }

    private static func readRecording(_ element: StudioJSONValue, _ path: String) throws -> StudioPlanRecording {
        let object = try requireObject(element, path)
        return StudioPlanRecording(
            microphone: try optionalBool(object, "microphone", path + ".microphone"),
            microphoneDevice: try optionalText(
                object, "microphoneDevice", path + ".microphoneDevice", StudioPlanTemplate.maxDeviceLength
            ),
            systemAudio: try optionalBool(object, "systemAudio", path + ".systemAudio"),
            camera: try optionalBool(object, "camera", path + ".camera"),
            cameraDevice: try optionalText(object, "cameraDevice", path + ".cameraDevice", StudioPlanTemplate.maxDeviceLength)
        )
    }

    /// A property that is there and not null; null reads as absent.
    private static func present(_ object: [String: StudioJSONValue], _ name: String) -> StudioJSONValue? {
        guard let value = object[name], value != .null else { return nil }
        return value
    }

    private static func wholeNumber(_ value: Double) -> Double? {
        value.isFinite && value.rounded(.towardZero) == value && abs(value) <= 9_007_199_254_740_992 ? value : nil
    }

    private static func requireObject(_ element: StudioJSONValue, _ path: String) throws -> [String: StudioJSONValue] {
        guard case .object(let object) = element else {
            throw StudioPlanTemplateInvalid(field: path, message: "\(path) must be an object.")
        }
        return object
    }

    private static func requiredText(
        _ object: [String: StudioJSONValue],
        _ name: String,
        _ path: String,
        _ maximum: Int
    ) throws -> String {
        guard case .string(let value)? = object[name],
              !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw StudioPlanTemplateInvalid(field: path, message: "\(path) is required.")
        }
        let text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard StudioPlanTemplate.length(text) <= maximum else {
            throw StudioPlanTemplateInvalid(field: path, message: "\(path) is longer than \(maximum) characters.")
        }
        return text
    }

    private static func optionalText(
        _ object: [String: StudioJSONValue],
        _ name: String,
        _ path: String,
        _ maximum: Int
    ) throws -> String? {
        guard let value = present(object, name) else { return nil }
        guard case .string(let text) = value else {
            throw StudioPlanTemplateInvalid(field: path, message: "\(path) must be text.")
        }
        guard StudioPlanTemplate.length(text) <= maximum else {
            throw StudioPlanTemplateInvalid(field: path, message: "\(path) is longer than \(maximum) characters.")
        }
        return text.isEmpty ? nil : text
    }

    private static func optionalBool(_ object: [String: StudioJSONValue], _ name: String, _ path: String) throws -> Bool? {
        guard let value = present(object, name) else { return nil }
        guard case .bool(let flag) = value else {
            throw StudioPlanTemplateInvalid(field: path, message: "\(path) must be true or false.")
        }
        return flag
    }
}

/// Writes indented JSON in a fixed key order, two spaces per level, matching the Windows writer.
private struct TemplateWriter {
    private(set) var text = ""
    private var depth = 0
    private var needsComma = false

    mutating func beginObject(_ name: String?) {
        prefix(name)
        text += "{"
        depth += 1
        needsComma = false
    }

    mutating func endObject() {
        close("}")
    }

    mutating func beginArray(_ name: String) {
        prefix(name)
        text += "["
        depth += 1
        needsComma = false
    }

    mutating func endArray() {
        close("]")
    }

    mutating func string(_ name: String, _ value: String) {
        raw(name, Self.quoted(value))
    }

    mutating func optional(_ name: String, _ value: String?) {
        if let value, !value.isEmpty { string(name, value) }
    }

    mutating func optional(_ name: String, _ value: Bool?) {
        if let value { raw(name, value ? "true" : "false") }
    }

    mutating func raw(_ name: String, _ value: String) {
        prefix(name)
        text += value
        needsComma = true
    }

    private mutating func prefix(_ name: String?) {
        if needsComma { text += "," }
        if depth > 0 { text += "\n" + String(repeating: "  ", count: depth) }
        if let name { text += Self.quoted(name) + ": " }
    }

    private mutating func close(_ bracket: String) {
        depth -= 1
        if needsComma { text += "\n" + String(repeating: "  ", count: depth) }
        text += bracket
        needsComma = true
    }

    static func number(_ value: Double) -> String {
        if value == value.rounded(), abs(value) < 1e15 {
            return String(Int64(value))
        }
        return "\(value)".replacingOccurrences(of: "e", with: "E")
    }

    static func quoted(_ value: String) -> String {
        var result = "\""
        for scalar in value.unicodeScalars {
            switch scalar {
            case "\"": result += "\\\""
            case "\\": result += "\\\\"
            case "\n": result += "\\n"
            case "\r": result += "\\r"
            case "\t": result += "\\t"
            case "\u{08}": result += "\\b"
            case "\u{0C}": result += "\\f"
            default:
                if scalar.value < 0x20 {
                    result += String(format: "\\u%04X", scalar.value)
                } else {
                    result.unicodeScalars.append(scalar)
                }
            }
        }
        return result + "\""
    }
}

private extension String {
    init?(validatingUTF8Data data: Data) {
        guard let decoded = String(data: data, encoding: .utf8),
              Data(decoded.utf8) == data else { return nil }
        self = decoded
    }
}
