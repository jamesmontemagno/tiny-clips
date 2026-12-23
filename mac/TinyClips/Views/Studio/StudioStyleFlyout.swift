import SwiftUI

private extension StudioViewModel {
    var usesImageBackground: Bool { editor?.project.canvas.background.style == .image }

    /// The saved style the project's look stands for, or nil before the project has loaded.
    func styleStatus(in styles: [StudioSavedStyle], chosenID: UUID?) -> StudioStyleChanges.Status? {
        guard let current = editor?.currentStyle else { return nil }
        return StudioStyleChanges.status(current: current, styles: styles, chosenID: chosenID,
                                         hasImageBackground: usesImageBackground)
    }
}

/// The Styles menu in the Studio header, built like the screenshot editor's. It names the saved
/// style the project's look stands for. Its popover applies a saved style as one undo step, applies
/// only some of a style's sections, saves the look as a style, and opens Settings > Styles.
struct StudioStylesButton: View {
    @ObservedObject var viewModel: StudioViewModel
    @ObservedObject private var catalog = StudioStyleCatalog.shared
    @Environment(\.openWindow) private var openWindow
    @State private var isPresented = false
    /// The style applied or saved last. Studio does not store which style a project came from.
    @State private var activeStyleID: UUID?

    private var status: StudioStyleChanges.Status? {
        viewModel.styleStatus(in: catalog.styles, chosenID: activeStyleID)
    }
    private var isUsable: Bool { viewModel.isEditable && viewModel.editor != nil }

    var body: some View {
        let status = self.status
        let styleName = status?.style?.name ?? "Custom"
        let modified = status?.isModified ?? false
        return Button {
            isPresented = true
        } label: {
            HStack(spacing: 6) {
                Label("Styles", systemImage: StudioSymbol.styles)
                    .labelStyle(.titleAndIcon)
                Text(styleName)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .frame(maxWidth: 120, alignment: .leading)
                if modified { Text("Modified").font(.caption).foregroundStyle(.secondary) }
                Image(systemName: "chevron.down")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
            }
            .contentShape(Rectangle())
        }
        .disabled(!isUsable)
        .accessibilityLabel("Styles")
        .accessibilityValue("\(styleName)\(modified ? ", modified" : "")")
        .help(isUsable
              ? "Apply a saved style to this project, or save its look as a style."
              : "Styles aren't available while the project is opening, saving or exporting.")
        .onChange(of: isUsable) { _, usable in
            if !usable { isPresented = false }
        }
        .popover(isPresented: $isPresented, arrowEdge: .bottom) {
            StudioStylesPopover(viewModel: viewModel, catalog: catalog, activeStyleID: $activeStyleID,
                                isPresented: $isPresented, manage: manageStyles)
        }
    }

    private func manageStyles() {
        isPresented = false
        let manager = SettingsWindowManager.shared
        manager.styleFocusRequest = .init(kind: .studio, styleID: activeStyleID)
        manager.selectedTab = .styles
        openWindow(id: "settings-window")
    }
}

private struct StudioStylesPopover: View {
    let viewModel: StudioViewModel
    @ObservedObject var catalog: StudioStyleCatalog
    @Binding var activeStyleID: UUID?
    @Binding var isPresented: Bool
    let manage: () -> Void

    @State private var loadError: String?
    @State private var result: String?
    @State private var isSaving = false
    @State private var newName = ""
    @State private var saveError: String?
    @State private var chooserOpen = false
    @State private var chooserStyleID: UUID?
    @State private var sections: Set<StudioStyleSection> = []
    @FocusState private var nameFocused: Bool

    private var status: StudioStyleChanges.Status? {
        viewModel.styleStatus(in: catalog.styles, chosenID: activeStyleID)
    }
    private var isMultiClip: Bool { viewModel.manifest.map { StudioStyleChanges.isMultiClip($0) } ?? false }

    /// The style the "Choose what to apply" section works on: the one picked there, else the one
    /// the look stands for, else the first.
    private var chooserStyle: StudioSavedStyle? {
        chooserStyleID.flatMap { catalog.style(id: $0) } ?? status?.style ?? catalog.styles.first
    }

    private var chooserRows: [StudioStyleChanges.Row] {
        guard let chooserStyle, let current = viewModel.editor?.currentStyle else { return [] }
        return StudioStyleChanges.rows(current: current, style: chooserStyle.style,
                                       hasImageBackground: viewModel.usesImageBackground)
    }

    private var chosenSections: Set<StudioStyleSection> {
        sections.intersection(Set(chooserRows.filter(\.isSelectable).map(\.section)))
    }

    private var hint: String {
        var text = "Choose a style to apply it to this project. Undo brings back the old look."
        if viewModel.usesImageBackground { text += " Your background image stays in place." }
        if isMultiClip {
            text += " The canvas applies to the whole project. Screen, camera, click highlights, pointer, and captions apply to the selected clip."
        }
        return text
    }

    var body: some View {
        Group {
            if isSaving { saveForm } else { styleList }
        }
        .frame(width: 312, alignment: .leading)
        .padding()
        .onAppear(perform: reload)
    }

    // MARK: List

    private var styleList: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Styles").font(.headline).accessibilityAddTraits(.isHeader)
            Text(hint).settingsDescription()
            if catalog.styles.isEmpty {
                Text("No saved styles yet. Save this project's look as a style.").settingsDescription()
            } else {
                ScrollView {
                    LazyVStack(spacing: 4) {
                        ForEach(catalog.styles) { saved in row(saved) }
                    }
                    .padding(3)
                }
                .frame(height: min(190, CGFloat(catalog.styles.count) * 56 + 6))
                chooser
            }
            if let result {
                Text(result).settingsDescription().accessibilityLabel("Result: \(result)")
            }
            if let loadError {
                Text(loadError).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            Button("Save current look as style…", action: beginSaving)
                .disabled(loadError != nil)
            Divider()
            Button("Manage styles…", action: manage)
                .help("Create, rename and delete styles in Settings → Styles.")
        }
    }

    private func row(_ saved: StudioSavedStyle) -> some View {
        let selected = status?.style?.id == saved.id
        let changed = selected && (status?.isModified ?? false)
        let isDefault = catalog.defaultStyleID == saved.id
        return Button {
            apply(saved, sections: nil)
        } label: {
            HStack(spacing: 8) {
                StudioStyleThumbnail(style: saved.style)
                VStack(alignment: .leading, spacing: 1) {
                    Text(saved.name).lineLimit(1)
                    if changed { Text("Modified").font(.caption).foregroundStyle(.secondary) }
                    if isDefault { Text("Default for new projects").font(.caption).foregroundStyle(.secondary) }
                }
                Spacer()
                if selected { Image(systemName: "checkmark").foregroundStyle(.tint) }
            }
            .padding(4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .background(selected ? Color.accentColor.opacity(0.12) : .clear, in: RoundedRectangle(cornerRadius: 6))
        .accessibilityLabel("\(saved.name)\(changed ? ", modified" : "")\(isDefault ? ", default for new projects" : "")")
        .accessibilityAddTraits(selected ? .isSelected : [])
        .help(saved.description.map { "\(saved.name): \($0)" } ?? saved.name)
    }

    // MARK: Choose what to apply

    private var chooser: some View {
        DisclosureGroup("Choose what to apply", isExpanded: $chooserOpen) {
            VStack(alignment: .leading, spacing: 8) {
                Picker("Style", selection: Binding(
                    get: { chooserStyle?.id },
                    set: { id in
                        chooserStyleID = id
                        sections = StudioStyleChanges.defaultSelection(chooserRows)
                    }
                )) {
                    ForEach(catalog.styles) { saved in Text(saved.name).tag(saved.id as UUID?) }
                }
                .accessibilityLabel("Style to choose sections from")
                ForEach(chooserRows) { sectionToggle($0) }
                HStack {
                    Spacer()
                    Button("Apply") {
                        if let chooserStyle { apply(chooserStyle, sections: chosenSections) }
                    }
                    .buttonStyle(.borderedProminent)
                    .disabled(chosenSections.isEmpty)
                    .accessibilityLabel("Apply chosen sections of \(chooserStyle?.name ?? "the style")")
                }
            }
            .padding(.top, 6)
        }
        .onChange(of: chooserOpen) { _, open in
            if open { sections = StudioStyleChanges.defaultSelection(chooserRows) }
        }
    }

    private func sectionToggle(_ row: StudioStyleChanges.Row) -> some View {
        Toggle(isOn: Binding(
            get: { sections.contains(row.section) },
            set: { if $0 { sections.insert(row.section) } else { sections.remove(row.section) } }
        )) {
            HStack(alignment: .firstTextBaseline) {
                Text(StudioStyleChanges.title(row.section))
                Spacer(minLength: 8)
                Text(StudioStyleChanges.stateText(row.state))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.trailing)
                    .frame(maxWidth: 130, alignment: .trailing)
            }
        }
        .disabled(!row.isSelectable)
        .help(StudioStyleChanges.detail(row.section))
        .accessibilityLabel(StudioStyleChanges.title(row.section))
        .accessibilityValue(StudioStyleChanges.stateText(row.state))
    }

    // MARK: Save

    private var saveForm: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Save current look as style").font(.headline).accessibilityAddTraits(.isHeader)
            Text("Saves this project's background, frame, screen card, camera, new marks, click highlights, pointer and captions.")
                .settingsDescription()
            TextField("Style name", text: $newName)
                .textFieldStyle(.roundedBorder)
                .focused($nameFocused)
                .accessibilityLabel("Style name")
                .onSubmit(save)
            if let saveError {
                Text(saveError).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button("Cancel") {
                    isSaving = false
                    saveError = nil
                }
                Button("Save style", action: save)
                    .keyboardShortcut(.defaultAction)
                    .disabled(newName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .onAppear { nameFocused = true }
    }

    private func beginSaving() {
        newName = StudioStyleNaming.suggestion(from: "My style", in: catalog)
        saveError = nil
        result = nil
        isSaving = true
    }

    private func save() {
        let trimmed = newName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, let style = viewModel.editor?.currentStyle else { return }
        do {
            let created = try catalog.create(name: trimmed, style: style)
            activeStyleID = created.id
            let text = "Saved “\(created.name)”."
            result = text
            saveError = nil
            isSaving = false
            AccessibilityAnnouncementService.shared.announce(text, priority: .medium)
        } catch {
            saveError = error.localizedDescription
            AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
        }
    }

    // MARK: Apply

    /// One edit, so one Undo takes it back. Without `sections` it writes the usual ones, which
    /// leave the frame as it is. The popover closes first: the edit changes the window.
    private func apply(_ saved: StudioSavedStyle, sections requested: Set<StudioStyleSection>?) {
        guard viewModel.isEditable, let current = viewModel.editor?.currentStyle else { return }
        let rows = StudioStyleChanges.rows(current: current, style: saved.style,
                                           hasImageBackground: viewModel.usesImageBackground)
        let chosen = requested.map { $0.intersection(Set(rows.filter(\.isSelectable).map(\.section))) }
            ?? StudioStyleChanges.defaultSelection(rows)
        isPresented = false
        let text: String
        if chosen.isEmpty {
            activeStyleID = saved.id
            text = "“\(saved.name)” already matches this project."
        } else if let report = viewModel.applyStyle(saved.style, sections: chosen) {
            activeStyleID = saved.id
            text = StudioStyleChanges.summary(of: report)
        } else {
            text = "The style couldn't be applied."
        }
        AccessibilityAnnouncementService.shared.announce(text, priority: .medium)
    }

    private func reload() {
        do {
            try catalog.reload()
            loadError = nil
        } catch {
            loadError = error.localizedDescription
            AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
        }
    }
}

/// A small picture of a style, drawn by the same code as the sample on Settings > Styles. The
/// layout is worked out once, when the row shows, not each time the popover is redrawn.
private struct StudioStyleThumbnail: View {
    let style: StudioStyle
    @State private var layout: StudioStyleSampleLayout?

    private var aspect: CGFloat {
        guard let layout else { return 16.0 / 9.0 }
        return max(0.1, layout.size.width / max(1, layout.size.height))
    }

    var body: some View {
        Canvas { context, size in
            guard let layout else { return }
            StudioStyleSample.draw(layout, in: &context, size: size)
        }
        .aspectRatio(aspect, contentMode: .fit)
        .clipShape(RoundedRectangle(cornerRadius: 4))
        .overlay(RoundedRectangle(cornerRadius: 4).stroke(.separator))
        .frame(width: 76, height: 44)
        .accessibilityHidden(true)
        .onAppear {
            if layout == nil { layout = StudioStyleSampleLayout(style: style) }
        }
        .onChange(of: style) { _, value in layout = StudioStyleSampleLayout(style: value) }
    }
}
