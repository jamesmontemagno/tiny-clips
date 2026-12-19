import Foundation

/// A style saved on this Mac, with the name and description it is listed by.
struct StudioSavedStyle: Equatable, Identifiable, Sendable {
    var id: UUID
    var name: String
    var description: String?
    var style: StudioStyle

    init(id: UUID = UUID(), name: String, description: String? = nil, style: StudioStyle) {
        self.id = id
        self.name = name
        self.description = description
        self.style = style.normalized()
    }

    /// The id as the catalog and the `studioDefaultStyleId` setting store it: a lowercase GUID.
    var idText: String { id.uuidString.lowercased() }
}

enum StudioStyleCatalogError: String, LocalizedError, Equatable {
    case invalid = "Saved Studio styles are invalid or from a newer version. The file was not changed."
    case changed = "Saved Studio styles have changed. Reopen Styles and try again."
    case name = "Enter a name of 1 to 100 characters on one line."
    case duplicate = "That style name is already in use. Choose another name."
    case description = "A style description can be at most 500 characters."

    var errorDescription: String? { rawValue }
}

/// The styles saved on this Mac: `StudioStyles.json` beside `ScreenshotLooks.json`
/// (docs/studio-style-format.md, "Local styles").
@MainActor
final class StudioStyleCatalog: ObservableObject {
    static let fileVersion = 1

    static let shared = StudioStyleCatalog(url: URL.applicationSupportDirectory
        .appendingPathComponent(AppChannel.current.folderName, isDirectory: true)
        .appendingPathComponent("StudioStyles.json"))

    @Published private(set) var styles: [StudioSavedStyle] = []
    private let url: URL
    private let readDefaultID: () -> String
    private let writeDefaultID: (String) -> Void

    init(
        url: URL,
        defaultID: @escaping () -> String = { CaptureSettings.shared.studioDefaultStyleID },
        setDefaultID: @escaping (String) -> Void = { CaptureSettings.shared.studioDefaultStyleID = $0 }
    ) {
        self.url = url
        readDefaultID = defaultID
        writeDefaultID = setDefaultID
        try? reload()
    }

    /// Reads the file again. An unreadable, newer or invalid file throws and is left as it is.
    func reload() throws {
        let saved = try read()
        if styles != saved { styles = saved }
    }

    func style(id: UUID) -> StudioSavedStyle? {
        styles.first { $0.id == id }
    }

    func style(named name: String) -> StudioSavedStyle? {
        let key = Self.key(name)
        return styles.first { Self.key($0.name) == key }
    }

    // MARK: Changing styles

    func create(name: String, description: String? = nil, style: StudioStyle) throws -> StudioSavedStyle {
        let created = StudioSavedStyle(
            name: name.trimmingCharacters(in: .whitespacesAndNewlines),
            description: Self.trimmed(description),
            style: style
        )
        try commit(styles + [created])
        return created
    }

    /// Creates a style, or with `replace` overwrites the style of the same name (ignoring case),
    /// which keeps its id. Without `replace` an existing name is a `duplicate` failure.
    func save(name: String, description: String? = nil, style: StudioStyle, replace: Bool = false) throws -> StudioSavedStyle {
        guard replace, let existing = self.style(named: name) else {
            return try create(name: name, description: description, style: style)
        }
        return try edit(existing.id, name: name, description: description, style: style)
    }

    func rename(_ id: UUID, to name: String) throws {
        guard let current = style(id: id) else { throw StudioStyleCatalogError.changed }
        try edit(id, name: name, description: current.description, style: current.style)
    }

    func update(_ id: UUID, style: StudioStyle) throws {
        guard let current = self.style(id: id) else { throw StudioStyleCatalogError.changed }
        try edit(id, name: current.name, description: current.description, style: style)
    }

    @discardableResult
    func edit(_ id: UUID, name: String, description: String?, style: StudioStyle) throws -> StudioSavedStyle {
        guard let index = styles.firstIndex(where: { $0.id == id }) else { throw StudioStyleCatalogError.changed }
        let edited = StudioSavedStyle(
            id: id,
            name: name.trimmingCharacters(in: .whitespacesAndNewlines),
            description: Self.trimmed(description),
            style: style
        )
        var next = styles
        next[index] = edited
        try commit(next)
        return edited
    }

    /// A copy named "<name> copy", "<name> copy 2" and so on.
    func duplicate(_ id: UUID) throws -> StudioSavedStyle {
        guard let source = style(id: id) else { throw StudioStyleCatalogError.changed }
        var suffix = " copy"
        var count = 1
        var name = Self.fit(source.name, suffix: suffix)
        while style(named: name) != nil {
            count += 1
            suffix = " copy \(count)"
            name = Self.fit(source.name, suffix: suffix)
        }
        return try create(name: name, description: source.description, style: source.style)
    }

    /// Deletes a style. When it is the default for new recordings, the default is cleared.
    func delete(_ id: UUID) throws {
        guard styles.contains(where: { $0.id == id }) else { throw StudioStyleCatalogError.changed }
        try commit(styles.filter { $0.id != id })
        if defaultStyleID == id { writeDefaultID("") }
    }

    // MARK: Import and export

    /// Adds the style of a portable file. A name that is in use is a `duplicate` failure, unless
    /// `replace` overwrites that style.
    @discardableResult
    func importFile(_ text: String, replace: Bool = false) throws -> StudioSavedStyle {
        let file = try StudioStyleFile.read(text)
        return try save(name: file.name, description: file.description, style: file.style, replace: replace)
    }

    @discardableResult
    func importFile(data: Data, replace: Bool = false) throws -> StudioSavedStyle {
        let file = try StudioStyleFile.read(data: data)
        return try save(name: file.name, description: file.description, style: file.style, replace: replace)
    }

    /// The portable file text of a saved style.
    func exportFile(_ id: UUID) throws -> String {
        guard let saved = style(id: id) else { throw StudioStyleCatalogError.changed }
        return try StudioStyleFile(name: saved.name, description: saved.description, style: saved.style).write()
    }

    // MARK: Default for new recordings

    /// The id in the `studioDefaultStyleId` setting, if it holds one.
    var defaultStyleID: UUID? { UUID(uuidString: readDefaultID()) }

    /// Makes a saved style the default for new recordings, or with nil clears the default.
    func setDefault(_ id: UUID?) throws {
        guard let id else {
            writeDefaultID("")
            return
        }
        guard try read().contains(where: { $0.id == id }) else { throw StudioStyleCatalogError.changed }
        writeDefaultID(id.uuidString.lowercased())
    }

    /// The default style, read from the file so it is never stale, or nil for the built-in look: no
    /// default is set, the style is gone, or the file cannot be read.
    func defaultStyle() -> StudioSavedStyle? {
        guard let id = defaultStyleID, let saved = try? read() else { return nil }
        return saved.first { $0.id == id }
    }

    // MARK: File

    private func commit(_ next: [StudioSavedStyle]) throws {
        guard try read() == styles else { throw StudioStyleCatalogError.changed }
        try Self.validate(next)
        guard next != styles else { return }
        let text = try Self.write(next)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(text.utf8).write(to: url, options: .atomic)
        styles = next
    }

    private func read() throws -> [StudioSavedStyle] {
        let data: Data
        do {
            data = try Data(contentsOf: url)
        } catch let error as CocoaError where error.code == .fileReadNoSuchFile {
            return []
        }
        return try Self.read(data)
    }

    static func read(_ data: Data) throws -> [StudioSavedStyle] {
        guard let root = try? JSONDecoder().decode(StudioJSONValue.self, from: data),
              case .object(let object) = root,
              case .number(let version)? = object["version"], version == Double(fileVersion),
              case .array(let entries)? = object["styles"] else { throw StudioStyleCatalogError.invalid }
        var result: [StudioSavedStyle] = []
        for entry in entries {
            guard case .object(let fields) = entry,
                  case .string(let idText)? = fields["id"], let id = UUID(uuidString: idText),
                  case .string(let name)? = fields["name"] else { throw StudioStyleCatalogError.invalid }
            var description: String?
            switch fields["description"] {
            case nil, .null?: break
            case .string(let text)?: description = text
            default: throw StudioStyleCatalogError.invalid
            }
            let style = try? StudioStyle.read(from: StudioStyleFields(object: fields, path: "").part("style"))
            guard let style else { throw StudioStyleCatalogError.invalid }
            result.append(StudioSavedStyle(id: id, name: name, description: description, style: style))
        }
        do {
            try validate(result)
        } catch {
            throw StudioStyleCatalogError.invalid
        }
        return result
    }

    static func write(_ styles: [StudioSavedStyle]) throws -> String {
        var writer = TemplateWriter()
        writer.beginObject(nil)
        writer.raw("version", String(fileVersion))
        writer.beginArray("styles")
        for saved in styles {
            writer.beginObject(nil)
            writer.string("id", saved.idText)
            writer.string("name", saved.name)
            writer.optional("description", saved.description)
            writer.beginObject("style")
            saved.style.write(to: &writer)
            writer.endObject()
            writer.endObject()
        }
        writer.endArray()
        writer.endObject()
        let text = writer.text + "\n"

        // A catalog that does not read back would never open again, so it is never written.
        guard try read(Data(text.utf8)) == styles else { throw StudioStyleCatalogError.invalid }
        return text
    }

    private static func validate(_ entries: [StudioSavedStyle]) throws {
        var ids: Set<UUID> = []
        var names: Set<String> = []
        for saved in entries {
            guard ids.insert(saved.id).inserted else { throw StudioStyleCatalogError.invalid }
            guard StudioStyleFile.validName(saved.name) == saved.name else { throw StudioStyleCatalogError.name }
            if let description = saved.description {
                guard description == description.trimmingCharacters(in: .whitespacesAndNewlines), !description.isEmpty,
                      description.count <= StudioStyleFile.maxDescriptionLength else { throw StudioStyleCatalogError.description }
            }
            guard names.insert(key(saved.name)).inserted else { throw StudioStyleCatalogError.duplicate }
        }
    }

    private static func key(_ name: String) -> String {
        name.folding(options: .caseInsensitive, locale: nil)
    }

    private static func trimmed(_ description: String?) -> String? {
        guard let text = description?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty else { return nil }
        return text
    }

    private static func fit(_ name: String, suffix: String) -> String {
        let room = StudioStyleFile.maxNameLength - suffix.count
        let base = name.count > room ? String(name.prefix(room)).trimmingTrailingWhitespace() : name
        return base + suffix
    }
}
