import Foundation

/// A template as listed. A local file that cannot be read is still listed, with `error`, so it can be deleted.
struct StudioPlanTemplateInfo: Equatable, Identifiable, Sendable {
    var id: String
    var name: String
    var description: String?
    var segmentCount: Int
    var isBuiltIn: Bool
    var error: String?
    var isHidden = false
}

enum StudioPlanTemplateStoreError: Error, Equatable, LocalizedError {
    case notFound(String)
    case exists(String)
    case builtInReadOnly
    case notBuiltIn

    var errorDescription: String? {
        switch self {
        case .notFound(let id): return "No Studio plan template has the ID '\(id)'."
        case .exists(let id): return "A Studio plan template named '\(id)' already exists."
        case .builtInReadOnly: return "Built-in templates can't be deleted."
        case .notBuiltIn: return "Only built-in templates can be hidden."
        }
    }
}

/// The built-in templates shipped with the app and the user's own templates (docs/studio-plan-template-format.md).
struct StudioPlanTemplateStore: Sendable {
    static let builtInPrefix = "builtin:"
    private static let maxStemLength = 80

    // The current catalog also keeps stale development outputs from reintroducing retired templates.
    private static let builtInOrder = ["basic-video", "tutorial", "feature-announcement"]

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
            .appendingPathComponent(AppChannel.current.folderName, isDirectory: true)
            .appendingPathComponent("StudioTemplates", isDirectory: true)
    }

    static func isBuiltIn(_ id: String) -> Bool { id.hasPrefix(builtInPrefix) }

    func list() -> [StudioPlanTemplateInfo] {
        let builtIns = Self.files(builtInDirectory)
            .filter { Self.builtInOrder.contains($0) }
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

    /// Changes only the local picker preference; bundled files and agent access stay intact.
    func setHidden(_ id: String, hidden: Bool) throws {
        guard Self.isBuiltIn(id) else { throw StudioPlanTemplateStoreError.notBuiltIn }
        _ = try path(of: id)
        let marker = hiddenMarkerURL(id)
        if hidden {
            try FileManager.default.createDirectory(at: marker.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data().write(to: marker, options: .atomic)
        } else if FileManager.default.fileExists(atPath: marker.path) {
            try FileManager.default.removeItem(at: marker)
        }
    }

    private func hiddenMarkerURL(_ id: String) -> URL {
        localDirectory.appendingPathComponent("HiddenBuiltIns", isDirectory: true)
            .appendingPathComponent(String(id.dropFirst(Self.builtInPrefix.count)) + ".hidden")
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
        // A name that differs only in case is the same file on a case-insensitive volume, so it is
        // moved aside first and then to its new name.
        if newID.compare(id, options: .caseInsensitive) == .orderedSame {
            let fileManager = FileManager.default
            let destination = localDirectory.appendingPathComponent(newID + StudioPlanTemplate.fileExtension)
            let staging = localDirectory.appendingPathComponent(".\(UUID().uuidString).tmp")
            try fileManager.moveItem(at: source, to: staging)
            do {
                guard !fileManager.fileExists(atPath: destination.path) else {
                    throw StudioPlanTemplateStoreError.exists(newID)
                }
                try Self.writeFile(staging, StudioPlanTemplateJSON.write(template), replace: true)
                try fileManager.moveItem(at: staging, to: destination)
            } catch {
                try? fileManager.moveItem(at: staging, to: source)
                throw error
            }
            return newID
        }
        let saved = try save(template)
        try? FileManager.default.removeItem(at: source)
        return saved
    }

    /// The file name for a template name: letters, digits, spaces, '-' and '_', trimmed, at most 80 characters.
    static func fileStem(_ name: String) -> String {
        let stem = keptStem(name)
        guard !stem.isEmpty else { return "Template" }
        // Windows reserves device names even with an extension, and templates move between platforms.
        return reservedNames.contains(stem.uppercased()) ? stem + "_" : stem
    }

    /// What of a name can be part of a file name, which may be nothing.
    static func keptStem(_ name: String) -> String {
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
        return stem
    }

    private func describe(_ id: String, stem: String, isBuiltIn: Bool) -> StudioPlanTemplateInfo {
        let hidden = isBuiltIn && FileManager.default.fileExists(atPath: hiddenMarkerURL(id).path)
        do {
            let template = try get(id).template
            return StudioPlanTemplateInfo(
                id: id, name: template.name, description: template.description,
                segmentCount: template.segments.count, isBuiltIn: isBuiltIn, isHidden: hidden
            )
        } catch {
            return StudioPlanTemplateInfo(
                id: id, name: stem, description: nil, segmentCount: 0, isBuiltIn: isBuiltIn,
                error: error.localizedDescription, isHidden: hidden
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

/// What a template action in the Studio editor came to, with what to tell the user.
enum StudioPlanTemplateOutcome: Equatable, Sendable {
    case done(String, id: String?)
    /// A template of that name is there already. The message asks whether to replace it.
    case exists(String)
    case failed(String)

    var message: String {
        switch self {
        case .done(let message, _), .exists(let message), .failed(let message): return message
        }
    }
}

/// The template actions of the Studio editor's plan, with the messages Windows gives for them.
extension StudioPlanTemplateStore {
    /// Saves a plan's segments, without their recordings, as a template of the user's own.
    func saveAsTemplate(_ plan: StudioPlan?, name: String, description: String?, replace: Bool) -> StudioPlanTemplateOutcome {
        guard let plan, !plan.segments.isEmpty else {
            return .failed("Add a segment to the plan before saving it as a template.")
        }
        if let problem = Self.nameProblem(name) ?? Self.descriptionProblem(description) { return .failed(problem) }
        let template = StudioPlanTemplate.fromPlan(name: name, description: description, plan: plan)
        do {
            let id = try save(template, replace: replace)
            return .done("Saved “\(template.name)” as a template.", id: id)
        } catch StudioPlanTemplateStoreError.exists {
            return .exists("You already have a template named “\(template.name)”. Replace it?")
        } catch {
            return .failed("Tiny Clips couldn't save the template. \(error.localizedDescription)")
        }
    }

    /// Reads a template file the user chose and keeps it as a template of the user's own.
    func importTemplateFile(_ url: URL, replace: Bool) -> StudioPlanTemplateOutcome {
        switch StudioStartImportOutcome.importing(url, replace: replace, into: self) {
        case .imported(let id, let notice):
            let name = (try? get(id).template.name) ?? id
            let message = "Imported “\(name)”."
            return .done(notice.map { "\(message) \($0)" } ?? message, id: id)
        case .exists(let message): return .exists(message)
        case .failed(let message): return .failed(message)
        }
    }

    /// Writes a plan as a template file named after the file, to a place the user chose. The save
    /// panel has already asked whether to replace a file that is there.
    static func exportPlan(_ plan: StudioPlan?, to url: URL, fallbackName: String) -> StudioPlanTemplateOutcome {
        guard let plan, !plan.segments.isEmpty else {
            return .failed("Add a segment to the plan before exporting it.")
        }
        let fileName = url.lastPathComponent
        var name = fileName.lowercased().hasSuffix(StudioPlanTemplate.fileExtension)
            ? String(fileName.dropLast(StudioPlanTemplate.fileExtension.count))
            : url.deletingPathExtension().lastPathComponent
        if name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { name = fallbackName }
        let template = StudioPlanTemplate.fromPlan(
            name: StudioPlanTemplate.shorten(name.trimmingCharacters(in: .whitespacesAndNewlines), StudioPlanTemplate.maxNameLength),
            description: nil, plan: plan
        )
        do {
            let json = try StudioPlanTemplateJSON.write(template)
            try Data(json.utf8).write(to: url, options: .atomic)
            return .done("Exported the plan as “\(fileName)”.", id: nil)
        } catch {
            return .failed("Tiny Clips couldn't export the plan. \(error.localizedDescription)")
        }
    }

    /// Writes a template to a file the user chose, which the save panel has already asked about.
    func exportTemplate(_ id: String, to url: URL) -> StudioPlanTemplateOutcome {
        do {
            try export(id, to: url, replace: true)
            return .done("Exported the template as “\(url.lastPathComponent)”.", id: id)
        } catch {
            return .failed("Tiny Clips couldn't export the template. \(error.localizedDescription)")
        }
    }

    /// Deletes a template of the user's own. Built-in templates stay.
    func deleteTemplate(_ id: String, name: String) -> StudioPlanTemplateOutcome {
        guard !Self.isBuiltIn(id) else { return .failed("Built-in templates can't be deleted.") }
        do {
            try delete(id)
            return .done("Deleted the template “\(name)”.", id: id)
        } catch {
            return .failed("Tiny Clips couldn't delete the template. \(error.localizedDescription)")
        }
    }

    /// Copies a template, built-in or not, as a template of the user's own named "… copy".
    func duplicateTemplate(_ id: String) -> StudioPlanTemplateOutcome {
        do {
            let copy = try duplicate(id)
            let name = (try? get(copy).template.name) ?? copy
            return .done("Duplicated as “\(name)”.", id: copy)
        } catch {
            return .failed("Tiny Clips couldn't duplicate the template. \(error.localizedDescription)")
        }
    }

    /// Renames a template of the user's own. A name another template has is refused, not replaced.
    func renameTemplate(_ id: String, to name: String) -> StudioPlanTemplateOutcome {
        guard !Self.isBuiltIn(id) else { return .failed("Built-in templates can't be renamed. Duplicate one to change it.") }
        if let problem = Self.nameProblem(name) { return .failed(problem) }
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        do {
            let renamed = try rename(id, to: trimmed)
            return .done("Renamed the template to “\(trimmed)”.", id: renamed)
        } catch StudioPlanTemplateStoreError.exists {
            return .failed("You already have a template named “\(trimmed)”. Choose another name.")
        } catch {
            return .failed("Tiny Clips couldn't rename the template. \(error.localizedDescription)")
        }
    }

    static func nameProblem(_ name: String) -> String? {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        let hasLetterOrNumber = keptStem(trimmed).unicodeScalars.contains { $0 != " " && $0 != "-" && $0 != "_" }
        guard hasLetterOrNumber else { return "Give the template a name with at least one letter or number." }
        guard StudioPlanTemplate.length(trimmed) <= StudioPlanTemplate.maxNameLength else {
            return "A template name can be at most \(StudioPlanTemplate.maxNameLength) characters."
        }
        return nil
    }

    static func descriptionProblem(_ description: String?) -> String? {
        guard let description,
              StudioPlanTemplate.length(description.trimmingCharacters(in: .whitespacesAndNewlines))
                > StudioPlanTemplate.maxDescriptionLength else { return nil }
        return "A template description can be at most \(StudioPlanTemplate.maxDescriptionLength) characters."
    }
}