import SwiftUI
import UniformTypeIdentifiers

/// Sheet content that asks for a style name. `action` throws the catalog's localized error, which is
/// shown here so the name can be fixed.
struct StudioStyleNameSheet: View {
    let title: String
    let confirmTitle: String
    @State var name: String
    let action: (String) throws -> Void
    @State private var errorMessage: String?
    @FocusState private var focused: Bool
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(title).font(.headline).accessibilityAddTraits(.isHeader)
            TextField("Style name", text: $name)
                .textFieldStyle(.roundedBorder)
                .focused($focused)
                .accessibilityLabel("Style name")
                .onSubmit(confirm)
            if let errorMessage {
                Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(confirmTitle, action: confirm)
                    .keyboardShortcut(.defaultAction)
                    .disabled(name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(20)
        .frame(width: 380)
        .onAppear { focused = true }
    }

    private func confirm() {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        do {
            try action(trimmed)
            dismiss()
        } catch {
            errorMessage = error.localizedDescription
            AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
        }
    }
}

/// A row of colored dots for the backdrop a Studio style draws.
struct StudioStyleSwatch: View {
    let style: StudioStyle

    var body: some View {
        let background = style.canvas.background
        let fill: AnyShapeStyle
        switch background.style {
        case .none: fill = AnyShapeStyle(Color.black)
        case .solid: fill = AnyShapeStyle(Color(studioHex: background.primary))
        default:
            fill = AnyShapeStyle(LinearGradient(colors: [Color(studioHex: background.primary),
                                                         Color(studioHex: background.secondary ?? background.primary)],
                                                startPoint: .topLeading, endPoint: .bottomTrailing))
        }
        return RoundedRectangle(cornerRadius: 5).fill(fill)
            .frame(width: 34, height: 22)
            .overlay(RoundedRectangle(cornerRadius: 5).stroke(.separator))
            .accessibilityHidden(true)
    }
}

/// The Studio list on Settings > Styles.
struct StudioStyleSettings: View {
    @ObservedObject var catalog: StudioStyleCatalog
    private struct EditorRequest: Identifiable {
        let id = UUID()
        var draft: StudioStyleDraft
    }
    private struct ImportConflict { var data: Data; var name: String }

    @State private var editor: EditorRequest?
    @State private var renaming: StudioSavedStyle?
    @State private var deleting: StudioSavedStyle?
    @State private var choosingScreenshotStyle = false
    @State private var report: (result: StudioStyleFromScreenshot.Result, name: String)?
    @State private var conflict: ImportConflict?
    @State private var errorMessage: String?

    var body: some View {
        SettingsFormSection("Studio styles", icon: "film",
                            footer: "Apply a style from the Styles menu in the Studio editor's Background panel. The default style is what new recordings start with.") {
            SettingsActionRow(title: catalog.styles.isEmpty ? "Create your first style" : "Saved styles") {
                Button("Import…") { importStyle() }
                Button("New from screenshot style…") { choosingScreenshotStyle = true }
                Button("New style…") { editor = EditorRequest(draft: StudioStyleDraft()) }
            }
            ForEach(catalog.styles) { saved in
                row(saved)
            }
            if let errorMessage {
                LabeledContent {
                    Button("Reload styles") { reload() }
                } label: {
                    Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .onAppear(perform: reload)
        .sheet(item: $editor, onDismiss: reload) { request in
            StudioStyleEditor(catalog: catalog, draft: request.draft)
        }
        .sheet(isPresented: $choosingScreenshotStyle) {
            StudioStyleFromScreenshotSheet { result, name in
                report = (result, name)
            }
        }
        .sheet(item: Binding(get: { report.map { ReportRequest(result: $0.result, name: $0.name) } },
                             set: { if $0 == nil { report = nil } })) { request in
            ReportSheet(request: request) { draft in
                report = nil
                editor = EditorRequest(draft: draft)
            }
        }
        .sheet(item: $renaming) { saved in
            StudioStyleNameSheet(title: "Rename style", confirmTitle: "Rename", name: saved.name) { name in
                try catalog.rename(saved.id, to: name)
            }
        }
        .confirmationDialog(
            "Delete “\(deleting?.name ?? "")”?",
            isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
            titleVisibility: .visible, presenting: deleting
        ) { saved in
            Button("Delete style", role: .destructive) {
                do { try catalog.delete(saved.id) } catch { show(error) }
            }
            Button("Cancel", role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: { _ in
            Text("Projects that used this style keep their look.")
        }
        .alert("Replace “\(conflict?.name ?? "")”?",
               isPresented: Binding(get: { conflict != nil }, set: { if !$0 { conflict = nil } }),
               presenting: conflict) { pending in
            Button("Replace", role: .destructive) {
                do { _ = try catalog.importFile(data: pending.data, replace: true) } catch { show(error) }
            }
            Button("Cancel", role: .cancel) {}
        } message: { _ in
            Text(StudioStyleCatalogError.duplicate.localizedDescription + " Replace the saved style with the one in the file?")
        }
    }

    private func row(_ saved: StudioSavedStyle) -> some View {
        let isDefault = catalog.defaultStyleID == saved.id
        return LabeledContent {
            HStack(spacing: 8) {
                Button("Edit…") { editor = EditorRequest(draft: StudioStyleDraft(saved: saved)) }
                    .accessibilityLabel("Edit \(saved.name)")
                Menu("More") {
                    Button(isDefault ? "Clear default" : "Make default") { setDefault(isDefault ? nil : saved.id) }
                    Button("Rename…") { renaming = saved }
                    Button("Duplicate") { run { _ = try catalog.duplicate(saved.id) } }
                    Button("Export…") { export(saved) }
                    Divider()
                    Button("Delete…", role: .destructive) { deleting = saved }
                }
                .menuIndicator(.visible)
                .accessibilityLabel("More actions for \(saved.name)")
            }
            .disabled(errorMessage != nil)
        } label: {
            HStack {
                StudioStyleSwatch(style: saved.style)
                Text(saved.name).lineLimit(1).help(saved.name)
                if isDefault {
                    Text("Default")
                        .font(.caption.weight(.semibold))
                        .padding(.horizontal, 6).padding(.vertical, 1)
                        .background(Capsule().fill(.tint.opacity(0.2)))
                }
            }
            .accessibilityElement(children: .combine)
            .accessibilityLabel(isDefault ? "\(saved.name), default style" : saved.name)
            .accessibilityValue(StudioStyleSample.summary(of: saved.style))
        }
    }

    private func setDefault(_ id: UUID?) { run { try catalog.setDefault(id) } }

    private func run(_ work: () throws -> Void) {
        do { try work() } catch { show(error) }
    }

    private func reload() {
        do {
            try catalog.reload()
            errorMessage = nil
        } catch {
            show(error)
        }
    }

    private func show(_ error: Error) {
        errorMessage = error.localizedDescription
        AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
    }

    private func export(_ saved: StudioSavedStyle) {
        run {
            let text = try catalog.exportFile(saved.id)
            let panel = NSSavePanel()
            panel.allowedContentTypes = [.json]
            panel.nameFieldStringValue = StudioStyleFile.fileName(for: saved.name)
            panel.isExtensionHidden = false
            panel.canCreateDirectories = true
            guard panel.runModal() == .OK, let url = panel.url else { return }
            try Data(text.utf8).write(to: url, options: .atomic)
        }
    }

    private func importStyle() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let data = try StudioStyleFile.bytes(of: url)
            do {
                _ = try catalog.importFile(data: data, replace: false)
            } catch StudioStyleCatalogError.duplicate {
                let name = (try? StudioStyleFile.read(data: data).name) ?? url.deletingPathExtension().lastPathComponent
                conflict = ImportConflict(data: data, name: name)
            }
        } catch {
            show(error)
        }
    }

    private struct ReportRequest: Identifiable {
        let id = UUID()
        var result: StudioStyleFromScreenshot.Result
        var name: String
    }

    private struct ReportSheet: View {
        let request: ReportRequest
        let onEdit: (StudioStyleDraft) -> Void
        @Environment(\.dismiss) private var dismiss

        var body: some View {
            VStack(alignment: .leading, spacing: 12) {
                Text("What came over from “\(request.name)”").font(.headline).accessibilityAddTraits(.isHeader)
                ScrollView { StudioStyleReportView(report: request.result.report) }
                    .frame(maxHeight: 280)
                HStack {
                    Spacer()
                    Button("Cancel", role: .cancel) { dismiss() }
                        .keyboardShortcut(.cancelAction)
                    Button("Open in editor") {
                        let name = StudioStyleNaming.suggestion(from: request.name, in: .shared)
                        onEdit(StudioStyleDraft(name: name, style: request.result.style))
                    }
                    .keyboardShortcut(.defaultAction)
                }
            }
            .padding(20)
            .frame(width: 440)
        }
    }
}
