import Foundation

/// A template as listed. A local file that cannot be read is still listed, with `error`, so it can be deleted.
struct StudioPlanTemplateInfo: Equatable, Identifiable, Sendable {
    var id: String
    var name: String
    var description: String?
    var segmentCount: Int
    var isBuiltIn: Bool
    var error: String?
}

enum StudioPlanTemplateStoreError: Error, Equatable, LocalizedError {
    case notFound(String)
    case exists(String)
    case builtInReadOnly

    var errorDescription: String? {
        switch self {
        case .notFound(let id): return "No Studio plan template has the ID '\(id)'."
        case .exists(let id): return "A Studio plan template named '\(id)' already exists."
        case .builtInReadOnly: return "Built-in templates can't be deleted."
        }
    }
}

/// The built-in templates shipped with the app and the user's own templates (docs/studio-plan-template-format.md).
struct StudioPlanTemplateStore: Sendable {
    static let builtInPrefix = "builtin:"
    private static let maxStemLength = 80

    // The order the built-ins are offered in; any others follow by name.
    private static let builtInOrder = ["product-demo", "tutorial", "bug-report", "pull-request-walkthrough", "feature-announcement"]

    private static let reservedNames: Set<String> = [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ]

    let builtInDirectory: URL?
    let localDirectory: URL

    init(builtInDirectory: URL?, localDirectory: URL) {
        self.builtInDirectory = builtInDirectory?.standardizedFileURL
        self.localDirectory = localDirectory.standardizedFileURL
    }

    /// The templates bundled with the app and the user's templates in Application Support.
    static func makeDefault(fileManager: FileManager = .default) -> StudioPlanTemplateStore {
        StudioPlanTemplateStore(
            builtInDirectory: Bundle.main.resourceURL,
            localDirectory: defaultLocalDirectory(fileManager: fileManager)
        )
    }

    static func defaultLocalDirectory(fileManager: FileManager = .default) -> URL {
        let base = fileManager.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? fileManager.temporaryDirectory
        return base
            .appendingPathComponent("TinyClips", isDirectory: true)
            .appendingPathComponent("StudioTemplates", isDirectory: true)
    }

    static func isBuiltIn(_ id: String) -> Bool { id.hasPrefix(builtInPrefix) }

    func list() -> [StudioPlanTemplateInfo] {
        let builtIns = Self.files(builtInDirectory)
            .map { describe(Self.builtInPrefix + $0, stem: $0, isBuiltIn: true) }
            .sorted { lhs, rhs in
                let left = Self.builtInRank(lhs.id)
                let right = Self.builtInRank(rhs.id)
                if left != right { return left < right }
                return lhs.name.localizedCaseInsensitiveCompare(rhs.name) == .orderedAscending
            }
        let local = Self.files(localDirectory)
            .map { describe($0, stem: $0, isBuiltIn: false) }
            .sorted { lhs, rhs in
                let order = lhs.name.localizedCaseInsensitiveCompare(rhs.name)
                if order != .orderedSame { return order == .orderedAscending }
                return lhs.id < rhs.id
            }
        return builtIns + local
    }

    func get(_ id: String) throws -> StudioPlanTemplateReadResult {
        try Self.readFile(path(of: id))
    }

    /// Saves a local template under a file name made from its name, and returns its ID.
    @discardableResult
    func save(_ template: StudioPlanTemplate, replace: Bool = false) throws -> String {
        let json = try StudioPlanTemplateJSON.write(template)
        let id = Self.fileStem(template.name)
        let url = localDirectory.appendingPathComponent(id + StudioPlanTemplate.fileExtension)
        try FileManager.default.createDirectory(at: localDirectory, withIntermediateDirectories: true)
        if !replace && FileManager.default.fileExists(atPath: url.path) {
            throw StudioPlanTemplateStoreError.exists(id)
        }
        do {
            try Self.writeFile(url, json, replace: replace)
        } catch {
            if !replace && FileManager.default.fileExists(atPath: url.path) {
                throw StudioPlanTemplateStoreError.exists(id)
            }
            throw error
        }
        return id
    }

    /// Reads a template file from anywhere and saves it as a local template.
    func importTemplate(from url: URL, replace: Bool = false) throws -> (id: String, warnings: [String]) {
        let read = try Self.readFile(url)
        return (try save(read.template, replace: replace), read.warnings)
    }

    /// Writes a template to `destination` in the shared file format.
    func export(_ id: String, to destination: URL, replace: Bool = false) throws {
        let json = try StudioPlanTemplateJSON.write(get(id).template)
        try FileManager.default.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Self.writeFile(destination, json, replace: replace)
    }

    func delete(_ id: String) throws {
        guard !Self.isBuiltIn(id) else { throw StudioPlanTemplateStoreError.builtInReadOnly }
        try FileManager.default.removeItem(at: path(of: id))
    }

    /// Copies a template into the user's templates as "<name> copy", and returns the copy's ID.
    @discardableResult
    func duplicate(_ id: String) throws -> String {
        var template = try get(id).template
        let base = StudioPlanTemplate.shorten(template.name + " copy", StudioPlanTemplate.maxNameLength)
        template.name = base
        var attempt = 2
        while FileManager.default.fileExists(
            atPath: localDirectory.appendingPathComponent(Self.fileStem(template.name) + StudioPlanTemplate.fileExtension).path
        ) {
            template.name = StudioPlanTemplate.shorten("\(base) \(attempt)", StudioPlanTemplate.maxNameLength)
            attempt += 1
        }
        return try save(template)
    }

    /// Renames a local template, moving it to the file name for its new name, and returns its new ID.
    @discardableResult
    func rename(_ id: String, to name: String) throws -> String {
        guard !Self.isBuiltIn(id) else { throw StudioPlanTemplateStoreError.builtInReadOnly }
        let source = try path(of: id)
        var template = try get(id).template
        template.name = name
        let newID = Self.fileStem(name)
        if newID == id {
            return try save(template, replace: true)
        }
        let saved = try save(template)
        try? FileManager.default.removeItem(at: source)
        return saved
    }

    /// The file name for a template name: letters, digits, spaces, '-' and '_', trimmed, at most 80 characters.
    static func fileStem(_ name: String) -> String {
        var kept = String.UnicodeScalarView()
        for scalar in name.precomposedStringWithCanonicalMapping.unicodeScalars {
            switch scalar.properties.generalCategory {
            case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter, .decimalNumber:
                kept.append(scalar)
            default:
                if scalar == " " || scalar == "-" || scalar == "_" { kept.append(scalar) }
            }
        }
        var stem = String(kept).trimmingCharacters(in: .whitespacesAndNewlines)
        if stem.unicodeScalars.count > maxStemLength {
            stem = String(String.UnicodeScalarView(stem.unicodeScalars.prefix(maxStemLength))).trimmingTrailingWhitespace()
        }
        guard !stem.isEmpty else { return "Template" }
        // Windows reserves device names even with an extension, and templates move between platforms.
        return reservedNames.contains(stem.uppercased()) ? stem + "_" : stem
    }

    private func describe(_ id: String, stem: String, isBuiltIn: Bool) -> StudioPlanTemplateInfo {
        do {
            let template = try get(id).template
            return StudioPlanTemplateInfo(
                id: id, name: template.name, description: template.description,
                segmentCount: template.segments.count, isBuiltIn: isBuiltIn
            )
        } catch {
            return StudioPlanTemplateInfo(
                id: id, name: stem, description: nil, segmentCount: 0, isBuiltIn: isBuiltIn,
                error: error.localizedDescription
            )
        }
    }

    private func path(of id: String) throws -> URL {
        let builtIn = Self.isBuiltIn(id)
        let stem = builtIn ? String(id.dropFirst(Self.builtInPrefix.count)) : id
        guard let directory = builtIn ? builtInDirectory : localDirectory,
              !stem.isEmpty, stem != ".", stem != "..",
              !stem.unicodeScalars.contains(where: Self.isInvalidFileNameScalar) else {
            throw StudioPlanTemplateStoreError.notFound(id)
        }
        let url = directory.appendingPathComponent(stem + StudioPlanTemplate.fileExtension)
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory), !isDirectory.boolValue else {
            throw StudioPlanTemplateStoreError.notFound(id)
        }
        return url
    }

    private static func isInvalidFileNameScalar(_ scalar: Unicode.Scalar) -> Bool {
        scalar.value < 0x20 || "/\\:*?\"<>|".unicodeScalars.contains(scalar)
    }

    private static func builtInRank(_ id: String) -> Int {
        builtInOrder.firstIndex(of: String(id.dropFirst(builtInPrefix.count))) ?? Int.max
    }

    private static func files(_ directory: URL?) -> [String] {
        guard let directory,
              let names = try? FileManager.default.contentsOfDirectory(atPath: directory.path) else { return [] }
        let suffix = StudioPlanTemplate.fileExtension
        return names.compactMap { name in
            guard name.lowercased().hasSuffix(suffix) else { return nil }
            let stem = String(name.dropLast(suffix.count))
            return stem.isEmpty ? nil : stem
        }
    }

    private static func readFile(_ url: URL) throws -> StudioPlanTemplateReadResult {
        let attributes = try FileManager.default.attributesOfItem(atPath: url.path)
        if let size = attributes[.size] as? NSNumber, size.intValue > StudioPlanTemplate.maxFileBytes {
            throw StudioPlanTemplateInvalid(field: "", message: "The template is larger than 1 MB.")
        }
        return try StudioPlanTemplateJSON.read(data: Data(contentsOf: url))
    }

    private static func writeFile(_ url: URL, _ text: String, replace: Bool) throws {
        let data = Data(text.utf8)
        try data.write(to: url, options: replace ? .atomic : .withoutOverwriting)
    }
}
