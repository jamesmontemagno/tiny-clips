import Foundation

/// `studio.style.*` and `screenshot.style.*`: the local style catalogs, and applying a Studio style
/// to a project. Catalog work stays on the main actor with the catalogs themselves.
extension AutomationCommandRouter {
    func styleCommand(
        _ command: String,
        _ params: [String: Any],
        validateAccess: @MainActor () throws -> Void
    ) throws -> [String: Any] {
        do {
            switch command {
            case "studio.style.list": return try listStudioStyles(params)
            case "studio.style.get": return try getStudioStyle(params)
            case "studio.style.save": return try saveStudioStyle(params, validateAccess: validateAccess)
            case "studio.style.apply": return try applyStudioStyle(params, validateAccess: validateAccess)
            case "studio.style.delete": return try deleteStudioStyle(params, validateAccess: validateAccess)
            case "screenshot.style.list": return try listScreenshotStyles(params)
            case "screenshot.style.get": return try getScreenshotStyle(params)
            case "screenshot.style.save": return try saveScreenshotStyle(params, validateAccess: validateAccess)
            case "screenshot.style.delete": return try deleteScreenshotStyle(params, validateAccess: validateAccess)
            default: throw AutomationError(.notSupported)
            }
        } catch let error as StudioStyleCatalogError {
            switch error {
            case .invalid: throw AutomationError(.internal, error.localizedDescription)
            case .changed, .duplicate: throw AutomationError(.conflict, error.localizedDescription)
            case .name, .description: throw AutomationError(.invalidParams, error.localizedDescription)
            }
        } catch let error as StudioStyleInvalid {
            throw AutomationError(.invalidParams, error.field.isEmpty ? error.message : "\(error.field): \(error.message)")
        } catch StudioProjectFolderError.staleEdit {
            throw AutomationError(.conflict, Self.staleProjectMessage)
        }
    }

    private static func requireKeys(_ params: [String: Any], _ allowed: Set<String>) throws {
        if let unknown = Set(params.keys).subtracting(allowed).sorted().first {
            throw AutomationError(.invalidParams, "\(unknown) is not a parameter of this command.")
        }
    }

    private static func timestamp(_ project: StudioProject) -> String {
        StudioJSON.timestampString(from: project.modifiedAt)
    }

    // MARK: - Studio styles

    private func reloadStudioStyles() throws {
        try studioStyles.reload()
    }

    private func savedStudioStyle(_ idText: String) throws -> StudioSavedStyle {
        try reloadStudioStyles()
        guard let id = UUID(uuidString: idText), let saved = studioStyles.style(id: id) else {
            throw AutomationError(.notFound, "No Studio style with that ID.")
        }
        return saved
    }

    private func listStudioStyles(_ params: [String: Any]) throws -> [String: Any] {
        try Self.requireKeys(params, [])
        try reloadStudioStyles()
        let defaultID = studioStyles.defaultStyleID
        return ["styles": studioStyles.styles.map { saved -> [String: Any] in
            var item: [String: Any] = ["styleId": saved.idText, "name": saved.name, "isDefault": saved.id == defaultID]
            item["description"] = saved.description
            return item
        }]
    }

    private func getStudioStyle(_ params: [String: Any]) throws -> [String: Any] {
        try Self.requireKeys(params, ["styleId"])
        let saved = try savedStudioStyle(Self.requiredString(params, "styleId"))
        let text = try StudioStyleFile(name: saved.name, description: saved.description, style: saved.style).write()
        guard var file = try JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any] else {
            throw AutomationError(.internal, "The style could not be read.")
        }
        file["styleId"] = saved.idText
        file["isDefault"] = saved.id == studioStyles.defaultStyleID
        return file
    }

    private func saveStudioStyle(_ params: [String: Any], validateAccess: @MainActor () throws -> Void) throws -> [String: Any] {
        try Self.requireKeys(params, ["name", "description", "replace", "style", "projectId", "screenshotStyleId"])
        let sources = ["style", "projectId", "screenshotStyleId"].filter { params[$0] != nil }
        guard sources.count == 1 else {
            throw AutomationError(.invalidParams, "Pass exactly one of style, projectId, or screenshotStyleId.")
        }
        guard let rawName = params["name"] as? String, let name = StudioStyleFile.validName(rawName) else {
            throw AutomationError(.invalidParams, "name must be 1 to \(StudioStyleFile.maxNameLength) characters on one line.")
        }
        let description = try StudioStyleFile.validDescription(try Self.optionalPlanString(params, "description"))
        let replace = try Self.optionalPlanBool(params, "replace") ?? false
        try reloadStudioStyles()

        var style: StudioStyle
        var mapped: StudioStyleFromScreenshot.Report?
        switch sources[0] {
        case "style":
            guard let parts = params["style"] as? [String: Any] else {
                throw AutomationError(.invalidParams, "style must be an object.")
            }
            let allowed: Set<String> = ["canvas", "screen", "camera", "clicks", "pointer", "captions"]
            if let unknown = Set(parts.keys).subtracting(allowed).sorted().first {
                throw AutomationError(.invalidParams, "style.\(unknown) is not part of a style. Use canvas, screen, camera, clicks, pointer, or captions.")
            }
            if let canvas = parts["canvas"] as? [String: Any], let marks = canvas["markDefaults"] as? [String: Any] {
                try Self.validateMarkGradients(marks)
            }
            var file: [String: Any] = ["format": StudioStyleFile.formatName, "version": StudioStyleFile.currentVersion, "name": name]
            file.merge(parts) { current, _ in current }
            style = try StudioStyleFile.read(data: JSONSerialization.data(withJSONObject: file)).style
        case "projectId":
            let project = try currentStudioProject(Self.requiredString(params, "projectId"))
            let finished = project.timeline?.finishedCaptions
            style = StudioStyle.snapshot(
                of: StudioTimelineEditing.singleRecording(from: project) ?? project,
                captions: finished?.active == true ? finished?.overlay : nil
            )
        default:
            let look = try screenshotLook(Self.requiredString(params, "screenshotStyleId"))
            let result = StudioStyleFromScreenshot.map(look.style)
            style = result.style
            mapped = result.report
        }

        let replaced = replace && studioStyles.style(named: name) != nil
        try validateAccess()
        let saved = try studioStyles.save(name: name, description: description, style: style, replace: replace)
        var result: [String: Any] = ["styleId": saved.idText, "name": saved.name, "replaced": replaced]
        if let mapped {
            result["exact"] = mapped.exact.map(\.rawValue)
            result["approximate"] = mapped.approximate.map(\.rawValue)
            result["skipped"] = mapped.skipped.map(\.rawValue)
            result["notBroughtOver"] = mapped.notBroughtOver.map(\.rawValue)
        }
        return result
    }

    private func deleteStudioStyle(_ params: [String: Any], validateAccess: @MainActor () throws -> Void) throws -> [String: Any] {
        try Self.requireKeys(params, ["styleId"])
        let saved = try savedStudioStyle(Self.requiredString(params, "styleId"))
        try validateAccess()
        try studioStyles.delete(saved.id)
        return ["styleId": saved.idText, "deleted": true]
    }

    private func applyStudioStyle(_ params: [String: Any], validateAccess: @MainActor () throws -> Void) throws -> [String: Any] {
        try Self.requireKeys(params, ["projectId", "expectedModifiedAt", "expectedRevision", "styleId", "sections"])
        let id = try Self.requiredString(params, "projectId")
        let saved = try savedStudioStyle(Self.requiredString(params, "styleId"))
        var sections = StudioStyleSection.defaultSections
        if let value = params["sections"], !(value is NSNull) {
            guard let names = value as? [String], !names.isEmpty else {
                throw AutomationError(.invalidParams, "sections must list one or more of: \(StudioStyleSection.allCases.map(\.rawValue).joined(separator: ", ")).")
            }
            var chosen: Set<StudioStyleSection> = []
            for name in names {
                guard let section = StudioStyleSection(rawValue: name) else {
                    throw AutomationError(.invalidParams, "\(name) is not a style section. Use \(StudioStyleSection.allCases.map(\.rawValue).joined(separator: ", ")).")
                }
                chosen.insert(section)
            }
            sections = chosen
        }

        let current = try checkedStudioProject(params, id: id)
        var skipped: [(section: StudioStyleSection, reason: String)] = []
        let updated: StudioProject
        if StudioTimelineEditing.singleRecording(from: current) == nil {
            // On a multi-clip project only the canvas is project-wide; the rest is clip-local.
            let canvasSections: Set<StudioStyleSection> = [.background, .frame, .marks]
            var draft = current
            let report = saved.style.apply(to: &draft, sections: sections.intersection(canvasSections))
            skipped = report.skipped.map { ($0.section, $0.reason.rawValue) }
                + sections.subtracting(canvasSections).map { ($0, "multiClip") }
            updated = draft
        } else {
            var model = StudioEditorModel(project: current)
            let report = model.applyStyle(saved.style, sections: sections)
            skipped = report.skipped.map { ($0.section, $0.reason.rawValue) }
            updated = model.manifest
        }
        let applied = StudioStyleSection.allCases.filter { section in
            sections.contains(section) && !skipped.contains { $0.section == section }
        }

        try validateAccess()
        var final = current
        if try studioProjectRevision(updated) != studioProjectRevision(current) {
            final = try saveStudioEdit(updated, replacing: current)
        }
        let order = StudioStyleSection.allCases
        return [
            "projectId": id,
            "applied": applied.map(\.rawValue),
            "skipped": skipped
                .sorted { order.firstIndex(of: $0.section)! < order.firstIndex(of: $1.section)! }
                .map { ["section": $0.section.rawValue, "reason": $0.reason] },
            "modifiedAt": Self.timestamp(final),
            "revision": try studioProjectRevision(final),
        ]
    }

    // MARK: - Screenshot styles

    private func reloadScreenshotStyles() throws {
        do {
            try screenshotStyles.reload()
        } catch {
            throw AutomationError(.internal, error.localizedDescription)
        }
    }

    private func screenshotLook(_ idText: String) throws -> ScreenshotLook {
        try reloadScreenshotStyles()
        guard let id = UUID(uuidString: idText), let look = screenshotStyles.looks.first(where: { $0.id == id }) else {
            throw AutomationError(.notFound, "No screenshot style with that ID.")
        }
        return look
    }

    private func listScreenshotStyles(_ params: [String: Any]) throws -> [String: Any] {
        try Self.requireKeys(params, [])
        try reloadScreenshotStyles()
        return ["styles": screenshotStyles.looks.map { look -> [String: Any] in
            ["styleId": look.id.uuidString.lowercased(), "name": look.name,
             "customized": ScreenshotStylePalette.isCustomized(look.style)]
        }]
    }

    private func getScreenshotStyle(_ params: [String: Any]) throws -> [String: Any] {
        try Self.requireKeys(params, ["styleId"])
        let look = try screenshotLook(Self.requiredString(params, "styleId"))
        return ["styleId": look.id.uuidString.lowercased(), "name": look.name,
                "customized": ScreenshotStylePalette.isCustomized(look.style),
                "style": ScreenshotStylePalette.project(look.style).json]
    }

    private func saveScreenshotStyle(_ params: [String: Any], validateAccess: @MainActor () throws -> Void) throws -> [String: Any] {
        try Self.requireKeys(params, ["name", "replace", "style"])
        guard let rawName = params["name"] as? String, let name = StudioStyleFile.validName(rawName),
              name.folding(options: .caseInsensitive, locale: nil) != "custom" else {
            throw AutomationError(.invalidParams, "name must be 1 to \(StudioStyleFile.maxNameLength) characters on one line, and not Custom.")
        }
        guard let object = params["style"] as? [String: Any] else {
            throw AutomationError(.invalidParams, "style must be an object with canvas and marks.")
        }
        let replace = try Self.optionalPlanBool(params, "replace") ?? false
        let base = ScreenshotStylePalette.builtIn
        let style = try ScreenshotStylePalette.parse(object, over: ScreenshotStylePalette.project(base)).expand(over: base)

        try reloadScreenshotStyles()
        let existing = screenshotStyles.looks.first {
            $0.name.folding(options: .caseInsensitive, locale: nil) == name.folding(options: .caseInsensitive, locale: nil)
        }
        if let existing, !replace {
            let detail = ScreenshotStylePalette.isCustomized(existing.style)
                ? " It has per-tool settings, and replacing it discards them."
                : ""
            throw AutomationError(.conflict, "A screenshot style with that name already exists. Pass replace true to replace it.\(detail)")
        }
        try validateAccess()
        do {
            let look: ScreenshotLook
            if let existing {
                try screenshotStyles.saveEdit(existing, name: name, style: style)
                look = ScreenshotLook(id: existing.id, name: name, style: style)
            } else {
                look = try screenshotStyles.create(name: name, style: style)
            }
            return ["styleId": look.id.uuidString.lowercased(), "name": look.name, "replaced": existing != nil]
        } catch {
            throw AutomationError(.internal, error.localizedDescription)
        }
    }

    private func deleteScreenshotStyle(_ params: [String: Any], validateAccess: @MainActor () throws -> Void) throws -> [String: Any] {
        try Self.requireKeys(params, ["styleId"])
        let look = try screenshotLook(Self.requiredString(params, "styleId"))
        try validateAccess()
        do {
            try screenshotStyles.delete(look)
        } catch {
            throw AutomationError(.internal, error.localizedDescription)
        }
        return ["styleId": look.id.uuidString.lowercased(), "deleted": true]
    }
}

// MARK: - canvas.markDefaults patch

extension AutomationCommandRouter {
    private static let markDefaultColorKeys: [String: [String]] = [
        "arrow": ["fill"],
        "line": ["fill"],
        "pointer": ["fill"],
        "shape": ["fill", "shapeFill"],
        "callout": ["fill", "textColor"],
        "text": ["fill", "textColor"],
    ]
    private static let markDefaultOpacityKeys: [String: [String]] = [
        "pointer": ["fillOpacity"],
        "shape": ["shapeFillOpacity"],
        "text": ["fillOpacity"],
    ]

    private static func validateMarkGradients(_ marks: [String: Any]) throws {
        for kind in markDefaultColorKeys.keys {
            guard let object = marks[kind] as? [String: Any] else { continue }
            let hasStroke = ["arrow", "line", "shape"].contains(kind)
            let path = "canvas.markDefaults.\(kind)"
            _ = try AutomationAnnotations.gradient(object, "strokeGradient", in: path, supported: hasStroke, canClear: true)
            _ = try AutomationAnnotations.gradient(object, "fillGradient", in: path, supported: kind == "shape", canClear: true)
            guard hasStroke, let value = object["style"], !(value is NSNull) else { continue }
            guard let name = value as? String, StrokeGradient(rawValue: name) != nil else {
                throw AutomationError(.invalidParams, "canvas.markDefaults.\(kind).style must be lagoon, berry or sunrise.")
            }
        }
    }

    /// Checks `canvas.markDefaults` in a `studio.project.edit` patch: the known kinds hold `#RRGGBB`
    /// colors and 0 to 1 opacities, and the fades 0 to 3 seconds, or null to clear one value.
    /// Unknown kinds and properties pass through like the rest of the canvas patch.
    static func validateMarkDefaults(in patch: [String: Any]) throws {
        guard let canvas = patch["canvas"] as? [String: Any], let value = canvas["markDefaults"] else { return }
        guard let marks = value as? [String: Any] else {
            throw AutomationError(.invalidParams, "canvas.markDefaults must be an object.")
        }
        try validateMarkGradients(marks)
        for key in ["fadeIn", "fadeOut"] {
            guard let seconds = marks[key], !(seconds is NSNull) else { continue }
            guard let number = AutomationValue.double(seconds), number.isFinite, (0...StudioAnnotationFade.maximum).contains(number) else {
                throw AutomationError(.invalidParams, "canvas.markDefaults.\(key) must be a number from 0 to 3 seconds.")
            }
        }
        for (kind, colorKeys) in markDefaultColorKeys {
            guard let kindValue = marks[kind] else { continue }
            guard let object = kindValue as? [String: Any] else {
                throw AutomationError(.invalidParams, "canvas.markDefaults.\(kind) must be an object.")
            }
            for key in colorKeys {
                guard let color = object[key], !(color is NSNull) else { continue }
                guard let text = color as? String, StudioMarkDefaults.normalizedColor(text) != nil else {
                    throw AutomationError(.invalidParams, "canvas.markDefaults.\(kind).\(key) must be a color like #RRGGBB.")
                }
            }
            for key in markDefaultOpacityKeys[kind] ?? [] {
                guard let opacity = object[key], !(opacity is NSNull) else { continue }
                guard let number = AutomationValue.double(opacity), number.isFinite, (0...1).contains(number) else {
                    throw AutomationError(.invalidParams, "canvas.markDefaults.\(kind).\(key) must be a number from 0 to 1.")
                }
            }
            if kind == "callout", let shape = object["calloutShape"], !(shape is NSNull) {
                guard let name = shape as? String, CalloutShape(rawValue: name) != nil else {
                    throw AutomationError(.invalidParams, "canvas.markDefaults.callout.calloutShape must be rectangle, oval or thought.")
                }
            }
        }
    }

    /// A kind sent as an empty object is cleared, where the generic merge would leave it as it was.
    static func clearEmptyMarkDefaults(in patch: [String: Any], from object: inout [String: Any]) {
        guard let marks = (patch["canvas"] as? [String: Any])?["markDefaults"] as? [String: Any],
              var canvas = object["canvas"] as? [String: Any],
              var current = canvas["markDefaults"] as? [String: Any] else { return }
        for kind in markDefaultColorKeys.keys {
            if let value = marks[kind] as? [String: Any], value.isEmpty { current[kind] = nil }
        }
        canvas["markDefaults"] = current
        object["canvas"] = canvas
    }
}
