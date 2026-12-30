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
            TextField(L10n.text("StudioLabelStyleName"), text: $name)
                .textFieldStyle(.roundedBorder)
                .focused($focused)
                .accessibilityLabel(L10n.text("StudioLabelStyleName"))
                .onSubmit(confirm)
            if let errorMessage {
                Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button(L10n.text("StudioCancel"), role: .cancel) { dismiss() }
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
            let message = SavedStyleError.message(error)
            errorMessage = message
            AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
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

/// A small picture of a Studio style for the Styles list. It draws the same illustration as
/// `StudioStyleSample`, fitted into the preview size that screenshot styles use.
struct StudioStyleRowPreview: View {
    let style: StudioStyle
    @State private var layout: StudioStyleSampleLayout?

    var body: some View {
        ZStack {
            Color.secondary.opacity(0.15)
            if let layout {
                Canvas { context, size in
                    StudioStyleSample.draw(layout, in: &context, size: size)
                }
                .aspectRatio(max(0.1, layout.size.width / max(1, layout.size.height)), contentMode: .fit)
            }
        }
        .frame(width: 88, height: 48)
        .clipShape(RoundedRectangle(cornerRadius: 5))
        .accessibilityHidden(true)
        .onChange(of: style, initial: true) { _, value in layout = StudioStyleSampleLayout(style: value) }
    }
}

/// The Studio list on Settings > Styles.
struct StudioStyleSettings: View {
    @ObservedObject var catalog: StudioStyleCatalog
    @ObservedObject private var windows = SettingsWindowManager.shared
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
    @State private var catalogErrorMessage: String?
    @State private var operationErrorMessage: String?
    @FocusState private var focusedRow: String?

    static func focusTarget(for request: SettingsWindowManager.StyleFocusRequest) -> String {
        StudioStyleCatalog.shared.styles.first { $0.id == request.styleID }?.id.uuidString ?? "studio-new-style"
    }

    var body: some View {
        SettingsFormSection(L10n.text("SearchStudioStyles"), searchID: "SearchStudioStyles", icon: "film",
                            footer: L10n.text("SavedStyleStudioHelp")) {
            StyleListHeaderRow(count: catalog.styles.count) {
                Button(L10n.text("SavedStyleImportAction")) { importStyle() }
                Button(L10n.text("SavedStyleFromAction")) { choosingScreenshotStyle = true }
                Button(L10n.text("SavedStyleNewAction")) { editor = EditorRequest(draft: StudioStyleDraft()) }
                    .accessibilityLabel(L10n.text("SavedStyleNewStudio"))
                    .focused($focusedRow, equals: "studio-new-style")
            }
            .disabled(catalogErrorMessage != nil)
            .id("studio-new-style")
            if catalog.styles.isEmpty && catalogErrorMessage == nil && operationErrorMessage == nil {
                StyleListEmptyRow(message: L10n.text("SavedStyleStudioEmpty"))
            }
            ForEach(catalog.styles) { saved in
                row(saved)
            }
            if let operationErrorMessage {
                LabeledContent {
                    Button(L10n.text("StudioLabelDismiss")) { self.operationErrorMessage = nil }
                } label: {
                    Text(L10n.format("SavedStyleActionFailed", operationErrorMessage))
                        .foregroundStyle(.red)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            if let catalogErrorMessage {
                StyleListErrorRow(message: catalogErrorMessage, reload: reload)
            }
        }
        .onAppear(perform: reload)
        .onChange(of: windows.styleFocusRequest, initial: true) { _, request in
            guard let request, request.kind == .studio else { return }
            DispatchQueue.main.async {
                guard windows.styleFocusRequest == request else { return }
                focusedRow = Self.focusTarget(for: request)
                windows.styleFocusRequest = nil
            }
        }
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
            StudioStyleNameSheet(title: L10n.text("SavedStyleRenameTitle"), confirmTitle: L10n.text("SavedStyleRename"), name: saved.name) { name in
                try catalog.rename(saved.id, to: name)
            }
        }
        .confirmationDialog(
            L10n.format("SavedStyleDeleteQuestion", deleting?.name ?? ""),
            isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
            titleVisibility: .visible, presenting: deleting
        ) { saved in
            Button(L10n.text("StudioLabelDeleteStyle"), role: .destructive) {
                run { try catalog.delete(saved.id) }
            }
            Button(L10n.text("StudioCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: { _ in
            Text(L10n.text("SavedStyleStudioDeleteHelp"))
        }
        .alert(L10n.format("SavedStyleReplaceQuestion", conflict?.name ?? ""),
               isPresented: Binding(get: { conflict != nil }, set: { if !$0 { conflict = nil } }),
               presenting: conflict) { pending in
            Button(L10n.text("StudioReplace"), role: .destructive) {
                run { _ = try catalog.importFile(data: pending.data, replace: true) }
            }
            Button(L10n.text("StudioCancel"), role: .cancel) {}
        } message: { _ in
            Text(L10n.text("SavedStyleReplaceHelp"))
        }
    }

    private func row(_ saved: StudioSavedStyle) -> some View {
        let isDefault = catalog.defaultStyleID == saved.id
        let described = saved.description.flatMap { $0.isEmpty ? nil : $0 }
        return StyleListRow(
            name: saved.name,
            detail: described ?? StyleSummary.text(for: saved.style),
            isDefault: isDefault,
            isEnabled: catalogErrorMessage == nil,
            focus: $focusedRow,
            focusID: saved.id.uuidString,
            onToggleDefault: { setDefault(isDefault ? nil : saved.id) },
            onExport: { export(saved) },
            onEdit: { editor = EditorRequest(draft: StudioStyleDraft(saved: saved)) },
            onRename: { renaming = saved },
            onDuplicate: { run { _ = try catalog.duplicate(saved.id) } },
            onDelete: { deleting = saved }
        ) {
            StudioStyleRowPreview(style: saved.style)
        }
        .id(saved.id.uuidString)
    }

    private func setDefault(_ id: UUID?) { run { try catalog.setDefault(id) } }

    private func run(_ work: () throws -> Void) {
        do {
            try work()
            operationErrorMessage = nil
        } catch {
            show(error)
        }
    }

    private func reload() {
        do {
            try catalog.reload()
            catalogErrorMessage = nil
        } catch {
            let message = SavedStyleError.message(error)
            catalogErrorMessage = message
            AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
        }
    }

    private func show(_ error: Error) {
        let message = SavedStyleError.message(error)
        operationErrorMessage = message
        AccessibilityAnnouncementService.shared.announce(L10n.format("SavedStyleActionFailed", message), priority: .medium)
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
                operationErrorMessage = nil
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
                Text(L10n.format("SavedStyleReportTitle", request.name)).font(.headline).accessibilityAddTraits(.isHeader)
                ScrollView { StudioStyleReportView(report: request.result.report) }
                    .frame(maxHeight: 280)
                HStack {
                    Spacer()
                    Button(L10n.text("StudioCancel"), role: .cancel) { dismiss() }
                        .keyboardShortcut(.cancelAction)
                    Button(L10n.text("StudioLabelOpenInEditor")) {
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
