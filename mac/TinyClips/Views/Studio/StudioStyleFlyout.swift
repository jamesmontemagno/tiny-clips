import SwiftUI

/// The Styles button in the Studio inspector's Background panel and the popover it opens.
struct StudioStyleFlyoutButton: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var isShown = false

    var body: some View {
        Button {
            isShown.toggle()
        } label: {
            Label("Styles", systemImage: "paintpalette")
                .frame(maxWidth: .infinity)
        }
        .disabled(!viewModel.isEditable)
        .help("Apply a saved style to this project, or save this project's look as a style.")
        .accessibilityLabel("Styles")
        .accessibilityHint("Opens saved styles to apply to this project.")
        .popover(isPresented: $isShown, arrowEdge: .trailing) {
            StudioStyleFlyout(viewModel: viewModel)
        }
    }
}

struct StudioStyleFlyout: View {
    @ObservedObject var viewModel: StudioViewModel
    @ObservedObject private var catalog = StudioStyleCatalog.shared
    @State private var selectedID: UUID?
    @State private var sections: Set<StudioStyleSection> = []
    @State private var result: String?
    @State private var errorMessage: String?
    @State private var naming: NamingRequest?
    @State private var choosingScreenshotStyle = false
    @State private var screenshotResult: (result: StudioStyleFromScreenshot.Result, name: String)?

    private struct NamingRequest: Identifiable {
        let id = UUID()
        var title: String
        var name: String
        var style: StudioStyle
    }

    private var saved: StudioSavedStyle? { selectedID.flatMap { catalog.style(id: $0) } }
    private var hasImageBackground: Bool { viewModel.editor?.project.canvas.background.style == .image }
    private var isMultiClip: Bool { viewModel.editor.map { StudioStyleChanges.isMultiClip($0.manifest) } ?? false }

    private var rows: [StudioStyleChanges.Row] {
        guard let saved, let current = viewModel.editor?.currentStyle else { return [] }
        return StudioStyleChanges.rows(current: current, style: saved.style, hasImageBackground: hasImageBackground)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Styles").font(.headline).accessibilityAddTraits(.isHeader)
            if catalog.styles.isEmpty {
                Text("You have no saved styles yet. Save this project's look, or start from a screenshot style.")
                    .settingsDescription()
            } else {
                Picker("Style", selection: $selectedID) {
                    ForEach(catalog.styles) { style in
                        Text(catalog.defaultStyleID == style.id ? "\(style.name) (default)" : style.name).tag(UUID?.some(style.id))
                    }
                }
                if let saved {
                    changes(for: saved)
                }
            }
            if let result {
                Text(result).settingsDescription().accessibilityLabel("Result: \(result)")
            }
            if let errorMessage {
                Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            Divider()
            HStack {
                Button("Save current as style…") {
                    guard let style = viewModel.editor?.currentStyle else { return }
                    naming = NamingRequest(title: "Save current look as a style",
                                           name: StudioStyleNaming.suggestion(from: "My style", in: catalog), style: style)
                }
                Button("Start from screenshot style…") { choosingScreenshotStyle = true }
            }
            .controlSize(.small)
        }
        .padding(14)
        .frame(width: 340)
        .onAppear(perform: chooseInitial)
        .onChange(of: selectedID) { _, _ in resetSelection() }
        .sheet(item: $naming) { request in
            StudioStyleNameSheet(title: request.title, confirmTitle: "Save style", name: request.name) { name in
                let created = try catalog.create(name: name, style: request.style)
                selectedID = created.id
                result = "Saved “\(created.name)”."
            }
        }
        .sheet(isPresented: $choosingScreenshotStyle) {
            StudioStyleFromScreenshotSheet { mapped, name in
                screenshotResult = (mapped, name)
            }
        }
        .sheet(item: Binding(get: { screenshotResult.map { Mapped(result: $0.result, name: $0.name) } },
                             set: { if $0 == nil { screenshotResult = nil } })) { mapped in
            VStack(alignment: .leading, spacing: 12) {
                Text("What came over from “\(mapped.name)”").font(.headline).accessibilityAddTraits(.isHeader)
                ScrollView { StudioStyleReportView(report: mapped.result.report) }.frame(maxHeight: 260)
                HStack {
                    Spacer()
                    Button("Cancel", role: .cancel) { screenshotResult = nil }
                        .keyboardShortcut(.cancelAction)
                    Button("Save as style…") {
                        let style = mapped.result.style
                        let name = StudioStyleNaming.suggestion(from: mapped.name, in: catalog)
                        screenshotResult = nil
                        naming = NamingRequest(title: "Save style from screenshot style", name: name, style: style)
                    }
                    .keyboardShortcut(.defaultAction)
                }
            }
            .padding(20)
            .frame(width: 420)
        }
    }

    private struct Mapped: Identifiable {
        let id = UUID()
        var result: StudioStyleFromScreenshot.Result
        var name: String
    }

    @ViewBuilder
    private func changes(for saved: StudioSavedStyle) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("What will change").font(.subheadline.weight(.semibold)).accessibilityAddTraits(.isHeader)
            ForEach(rows) { row in
                Toggle(isOn: Binding(
                    get: { sections.contains(row.section) },
                    set: { if $0 { sections.insert(row.section) } else { sections.remove(row.section) } }
                )) {
                    VStack(alignment: .leading, spacing: 1) {
                        Text(StudioStyleChanges.title(row.section))
                        Text(StudioStyleChanges.stateText(row.state)).settingsDescription()
                    }
                }
                .disabled(!row.isSelectable)
                .help(StudioStyleChanges.detail(row.section))
                .accessibilityLabel(StudioStyleChanges.title(row.section))
                .accessibilityValue(StudioStyleChanges.stateText(row.state))
            }
            if isMultiClip {
                Text("The canvas applies to the whole project. Screen, camera, click rings, and captions apply to the selected clip.")
                    .settingsDescription()
            }
            HStack {
                Button("Apply") { apply(saved) }
                    .keyboardShortcut(.defaultAction)
                    .disabled(sections.intersection(Set(rows.filter(\.isSelectable).map(\.section))).isEmpty)
                let isDefault = catalog.defaultStyleID == saved.id
                Button(isDefault ? "Clear default" : "Make default") {
                    do {
                        try catalog.setDefault(isDefault ? nil : saved.id)
                        errorMessage = nil
                    } catch { errorMessage = error.localizedDescription }
                }
                .accessibilityLabel(isDefault ? "Clear default style" : "Make \(saved.name) the default style")
            }
        }
    }

    private func chooseInitial() {
        if selectedID == nil || saved == nil {
            selectedID = catalog.defaultStyleID ?? catalog.styles.first?.id
        }
        resetSelection()
    }

    private func resetSelection() {
        result = nil
        errorMessage = nil
        sections = StudioStyleChanges.defaultSelection(rows)
    }

    private func apply(_ saved: StudioSavedStyle) {
        let allowed = sections.intersection(Set(rows.filter(\.isSelectable).map(\.section)))
        guard !allowed.isEmpty, let report = viewModel.applyStyle(saved.style, sections: allowed) else { return }
        result = StudioStyleChanges.summary(of: report)
        AccessibilityAnnouncementService.shared.announce(result ?? "", priority: .medium)
        sections = StudioStyleChanges.defaultSelection(rows)
    }
}
