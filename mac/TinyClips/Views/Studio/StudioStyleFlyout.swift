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
        let styleName = status?.style?.name ?? L10n.text("StudioStyleCustom")
        let modified = status?.isModified ?? false
        return Button {
            isPresented = true
        } label: {
            EditorStylesLabel(modified: modified)
        }
        .disabled(!isUsable)
        .accessibilityLabel(L10n.text("StudioStyles"))
        .accessibilityValue(modified ? L10n.format("StudioStyleModified", styleName) : styleName)
        .help(isUsable
              ? (modified ? L10n.format("StudioStyleChangedHelp", styleName) : L10n.format("StudioStyleHelp", styleName))
              : L10n.text("StudioStylesBusy"))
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
        var messages = [L10n.text("MarkUIStyleHint")]
        if viewModel.usesImageBackground { messages.append(L10n.text("MarkUIKeepImage")) }
        if isMultiClip { messages.append(L10n.text("MarkUIClipHint")) }
        return messages.joined(separator: " ")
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
            Text(L10n.text("StudioStyles")).font(.headline).accessibilityAddTraits(.isHeader)
            Text(hint).settingsDescription()
            if catalog.styles.isEmpty {
                Text(L10n.text("MarkUIEmptyStyles")).settingsDescription()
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
                Text(result).settingsDescription().accessibilityLabel(L10n.format("MarkUIResult", result))
            }
            if let loadError {
                Text(loadError).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            Button(L10n.text("MarkUISaveLookButton"), action: beginSaving)
                .disabled(loadError != nil)
            Divider()
            Button(L10n.text("StudioLabelManageStyles"), action: manage)
                .help(L10n.text("MarkUIManageHelp"))
        }
    }

    private func row(_ saved: StudioSavedStyle) -> some View {
        let selected = status?.style?.id == saved.id
        let changed = selected && (status?.isModified ?? false)
        let isDefault = catalog.defaultStyleID == saved.id
        let name = changed ? L10n.format("StudioStyleModified", saved.name) : saved.name
        return Button {
            apply(saved, sections: nil)
        } label: {
            HStack(spacing: 8) {
                StudioStyleThumbnail(style: saved.style)
                VStack(alignment: .leading, spacing: 1) {
                    Text(saved.name).lineLimit(1)
                    if changed { Text(L10n.text("StudioLabelModified")).font(.caption).foregroundStyle(.secondary) }
                    if isDefault { Text(L10n.text("MarkUIDefaultStyle")).font(.caption).foregroundStyle(.secondary) }
                }
                Spacer()
                if selected { Image(systemName: "checkmark").foregroundStyle(.tint) }
            }
            .padding(4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .background(selected ? Color.accentColor.opacity(0.12) : .clear, in: RoundedRectangle(cornerRadius: 6))
        .accessibilityLabel(isDefault ? L10n.format("MarkUIDefaultName", name) : name)
        .accessibilityAddTraits(selected ? .isSelected : [])
        .help(saved.description.map { L10n.format("AgentPrefScopeName", saved.name, $0) } ?? saved.name)
    }

    // MARK: Choose what to apply

    private var chooser: some View {
        DisclosureGroup(L10n.text("MarkUIChooseSections"), isExpanded: $chooserOpen) {
            VStack(alignment: .leading, spacing: 8) {
                Picker(L10n.text("StudioLabelStyle"), selection: Binding(
                    get: { chooserStyle?.id },
                    set: { id in
                        chooserStyleID = id
                        sections = StudioStyleChanges.defaultSelection(chooserRows)
                    }
                )) {
                    ForEach(catalog.styles) { saved in Text(saved.name).tag(saved.id as UUID?) }
                }
                .accessibilityLabel(L10n.text("MarkUIChooseStyle"))
                ForEach(chooserRows) { sectionToggle($0) }
                HStack {
                    Spacer()
                    Button(L10n.text("StudioCanvasApply")) {
                        if let chooserStyle { apply(chooserStyle, sections: chosenSections) }
                    }
                    .buttonStyle(.borderedProminent)
                    .disabled(chosenSections.isEmpty)
                    .accessibilityLabel(chooserStyle.map { L10n.format("MarkUIApplyStyle", $0.name) } ?? L10n.text("MarkUIApplySections"))
                }
            }
            .padding(.top, 6)
        }
        .onChange(of: chooserOpen) { _, open in
            if open { sections = StudioStyleChanges.defaultSelection(chooserRows) }
        }
    }

    private func sectionToggle(_ row: StudioStyleChanges.Row) -> some View {
        let title = sectionTitle(row.section)
        let state = switch row.state {
        case .willChange: L10n.text("MarkUIWillChange")
        case .alreadyMatches: L10n.text("MarkUIMatches")
        case .skippedImage: L10n.text("MarkUISkipped")
        }
        return Toggle(isOn: Binding(
            get: { sections.contains(row.section) },
            set: { if $0 { sections.insert(row.section) } else { sections.remove(row.section) } }
        )) {
            HStack(alignment: .firstTextBaseline) {
                Text(title)
                Spacer(minLength: 8)
                Text(state)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.trailing)
                    .frame(maxWidth: 130, alignment: .trailing)
            }
        }
        .disabled(!row.isSelectable)
        .help(sectionHelp(row.section))
        .accessibilityLabel(title)
        .accessibilityValue(state)
    }

    private func sectionTitle(_ section: StudioStyleSection) -> String {
        switch section {
        case .background: L10n.text("StudioLabelBackground")
        case .frame: L10n.text("StudioLabelFrame")
        case .screen: L10n.text("SavedStyleScreenCard")
        case .camera: L10n.text("VidPrefCamera")
        case .marks: L10n.text("SavedStyleMarks")
        case .clicks: L10n.text("StudioLabelClickHighlights")
        case .pointer: L10n.text("StudioLabelPointer")
        case .captions: L10n.text("StudioLabelCaptions")
        }
    }

    private func sectionHelp(_ section: StudioStyleSection) -> String {
        switch section {
        case .background: L10n.text("MarkUIBackgroundDetail")
        case .frame: L10n.text("MarkUIFrameDetail")
        case .screen: L10n.text("MarkUIScreenDetail")
        case .camera: L10n.text("MarkUICameraDetail")
        case .marks: L10n.text("MarkUIMarksDetail")
        case .clicks: L10n.text("MarkUIClicksDetail")
        case .pointer: L10n.text("MarkUIPointerDetail")
        case .captions: L10n.text("MarkUICaptionsDetail")
        }
    }

    // MARK: Save

    private var saveForm: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("MarkUISaveLook")).font(.headline).accessibilityAddTraits(.isHeader)
            Text(L10n.text("MarkUISaveLookHint"))
                .settingsDescription()
            TextField(L10n.text("StudioLabelStyleName"), text: $newName)
                .textFieldStyle(.roundedBorder)
                .focused($nameFocused)
                .accessibilityLabel(L10n.text("StudioLabelStyleName"))
                .onSubmit(save)
            if let saveError {
                Text(saveError).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button(L10n.text("StudioCancel")) {
                    isSaving = false
                    saveError = nil
                }
                Button(L10n.text("StudioLabelSaveStyle"), action: save)
                    .keyboardShortcut(.defaultAction)
                    .disabled(newName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .onAppear { nameFocused = true }
    }

    private func beginSaving() {
        newName = StudioStyleNaming.suggestion(from: L10n.text("MarkUIMyStyle"), in: catalog)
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
            let text = L10n.format("MarkUISaved", created.name)
            result = text
            saveError = nil
            isSaving = false
            AccessibilityAnnouncementService.shared.announce(text, priority: .medium)
        } catch {
            let message = catalogMessage(error)
            saveError = message
            AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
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
            text = L10n.format("MarkUIStyleMatches", saved.name)
        } else if let report = viewModel.applyStyle(saved.style, sections: chosen) {
            activeStyleID = saved.id
            var messages: [String] = []
            if !report.applied.isEmpty {
                let titles = report.applied.map(sectionTitle).formatted(.list(type: .and).locale(L10n.locale))
                messages.append(L10n.format("MarkUIApplied", titles))
            }
            for skipped in report.skipped where skipped.reason == .image {
                messages.append(L10n.text("MarkUISkippedBackground"))
            }
            text = messages.isEmpty ? L10n.text("MarkUINothingToApply") : messages.joined(separator: " ")
        } else {
            text = L10n.text("MarkUIApplyFailed")
        }
        AccessibilityAnnouncementService.shared.announce(text, priority: .medium)
    }

    private func reload() {
        do {
            try catalog.reload()
            loadError = nil
        } catch {
            let message = catalogMessage(error)
            loadError = message
            AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
        }
    }

    private func catalogMessage(_ error: Error) -> String {
        guard let error = error as? StudioStyleCatalogError else { return error.localizedDescription }
        switch error {
        case .invalid: return L10n.text("MarkUIInvalidStyles")
        case .changed: return L10n.text("MarkUIStylesChanged")
        case .name: return L10n.text("SavedStyleStudioName")
        case .duplicate: return L10n.text("SavedStyleDuplicate")
        case .description: return L10n.text("MarkUIDescriptionLimit")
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
