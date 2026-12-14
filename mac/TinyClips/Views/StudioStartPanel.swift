import AppKit
import SwiftUI
import UniformTypeIdentifiers

/// What the Studio start chooser can begin.
enum StudioStartChoice: Equatable {
    /// Today's Studio recording: the capture picker, then the recording, then Studio.
    case recordNow
    /// A blank plan-only project, opened in Studio on its first segment.
    case planBlank
    /// A plan-only project made from a template. `notice` is told once it opens, such as the
    /// values an imported template didn't recognize.
    case template(id: String, notice: String?)
    /// A planned project, opened on its next open segment.
    case continuePlan(projectID: String)
    /// A saved project: its `.tinyclips` file or the folder that holds one.
    case openProject(url: URL)
}

/// How the chooser closed with a choice, and whether "Don't ask again" was ticked. A cancelled
/// chooser reports nil instead, and changes nothing, the setting included.
struct StudioStartResult: Equatable {
    var choice: StudioStartChoice
    var dontAskAgain: Bool
}

/// A template the chooser offers. Only templates that can be read are offered.
struct StudioStartTemplateItem: Equatable, Identifiable, Sendable {
    var id: String
    var name: String
    var description: String?
    var segmentCount: Int
    var isBuiltIn: Bool

    /// "Built-in · 4 segments", or "4 segments" for one of the user's own.
    var detail: String { isBuiltIn ? "Built-in · \(Self.segments(segmentCount))" : Self.segments(segmentCount) }

    var accessibleName: String {
        isBuiltIn
            ? "\(name), built-in template, \(Self.segments(segmentCount))"
            : "\(name), your template, \(Self.segments(segmentCount))"
    }

    static func items(from templates: [StudioPlanTemplateInfo]) -> [StudioStartTemplateItem] {
        templates.filter { $0.error == nil && !$0.isHidden }.map {
            StudioStartTemplateItem(id: $0.id, name: $0.name, description: $0.description,
                                    segmentCount: $0.segmentCount, isBuiltIn: $0.isBuiltIn)
        }
    }

    static func segments(_ count: Int) -> String { count == 1 ? "1 segment" : "\(count) segments" }
}

/// A planned project the chooser offers to continue.
struct StudioStartPlanItem: Equatable, Identifiable, Sendable {
    /// The most planned projects the chooser lists. The Library has the rest.
    static let maxCount = 10

    var id: String
    var name: String
    var openSegmentCount: Int
    var lastUsedAt: Date

    /// "2 segments to record · 5/12/2025".
    var detail: String { "\(toRecord) · \(date)" }

    var accessibleName: String { "\(name), \(toRecord), last worked on \(date)" }

    private var toRecord: String {
        openSegmentCount == 1 ? "1 segment to record" : "\(openSegmentCount) segments to record"
    }

    private var date: String { lastUsedAt.formatted(date: .numeric, time: .omitted) }

    static func items(from summaries: [StudioProjectSummary]) -> [StudioStartPlanItem] {
        StudioProjectSummary.continuablePlans(from: summaries).prefix(maxCount).map {
            StudioStartPlanItem(id: $0.id, name: $0.libraryName, openSegmentCount: $0.openSegmentCount,
                                lastUsedAt: $0.lastUsedAt)
        }
    }

    /// What the Continue card says under its title.
    static func continueSummary(_ plans: [StudioStartPlanItem]) -> String {
        switch plans.count {
        case 0: return ""
        case 1: return "Pick up “\(plans[0].name)” where you left off."
        default: return "\(plans.count) planned projects still have segments to record."
        }
    }
}

/// What importing a template file in the chooser came to.
enum StudioStartImportOutcome: Equatable, Sendable {
    /// The template was added; `notice` names the values it didn't recognize.
    case imported(id: String, notice: String?)
    /// The user already has a template of that name. The message asks whether to replace it.
    case exists(String)
    case failed(String)

    static func importing(_ url: URL, replace: Bool, into store: StudioPlanTemplateStore) -> StudioStartImportOutcome {
        let scoped = url.startAccessingSecurityScopedResource()
        defer { if scoped { url.stopAccessingSecurityScopedResource() } }
        do {
            let (id, warnings) = try store.importTemplate(from: url, replace: replace)
            let name = (try? store.get(id).template.name) ?? id
            return .imported(id: id, notice: StudioPlanTemplateReadResult.describeWarnings(name, count: warnings.count))
        } catch StudioPlanTemplateStoreError.exists(let id) {
            return .exists("You already have a template named “\(id)”. Replace it with this one?")
        } catch let error as StudioPlanTemplateInvalid {
            return .failed("This file can't be used as a template. \(error.localizedDescription)")
        } catch {
            return .failed("Tiny Clips couldn't import the template. \(error.localizedDescription)")
        }
    }
}

/// What the Studio start chooser offers besides Record now: the templates that can be read, and
/// the planned projects that still have a segment to record, newest first.
@MainActor
final class StudioStartModel: ObservableObject {
    enum Page: Equatable {
        case start, templates, plans
    }

    @Published var page: Page = .start
    @Published private(set) var templates: [StudioStartTemplateItem] = []
    @Published private(set) var builtInTemplates: [StudioPlanTemplateInfo] = []
    @Published private(set) var plans: [StudioStartPlanItem] = []
    @Published private(set) var isLoaded = false
    @Published var dontAskAgain = false
    @Published private(set) var importMessage: String?
    @Published private(set) var importNeedsReplace = false
    @Published private(set) var isImporting = false
    private var pendingImport: URL?

    let store: StudioPlanTemplateStore

    init(store: StudioPlanTemplateStore = .makeDefault()) {
        self.store = store
    }

    var continueSummary: String { StudioStartPlanItem.continueSummary(plans) }

    /// Reads the templates and the planned projects off the main thread: listing projects sizes
    /// their folders. What cannot be read is left out rather than stopping the chooser.
    func load() {
        let store = store
        Task { [weak self] in
            let (templates, plans) = await Task.detached(priority: .userInitiated) {
                let templates = store.list()
                let summaries = (try? StudioProjectStore.shared.listSummaries()) ?? []
                return (templates, StudioStartPlanItem.items(from: summaries))
            }.value
            guard let self else { return }
            self.templates = StudioStartTemplateItem.items(from: templates)
            self.builtInTemplates = templates.filter(\.isBuiltIn)
            self.plans = plans
            self.isLoaded = true
            if self.page == .plans && plans.isEmpty { self.page = .start }
        }
    }

    func importTemplate(from url: URL, replace: Bool) async -> StudioStartChoice? {
        isImporting = true
        defer { isImporting = false }
        let store = store
        let outcome = await Task.detached(priority: .userInitiated) {
            StudioStartImportOutcome.importing(url, replace: replace, into: store)
        }.value
        switch outcome {
        case .imported(let id, let notice):
            clearImportMessage()
            return .template(id: id, notice: notice)
        case .exists(let message):
            pendingImport = url
            importMessage = message
            importNeedsReplace = true
            AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
        case .failed(let message):
            pendingImport = nil
            importMessage = message
            importNeedsReplace = false
            AccessibilityAnnouncementService.shared.announceError(message)
        }
        return nil
    }

    func replacePendingImport() async -> StudioStartChoice? {
        guard let url = pendingImport else { return nil }
        return await importTemplate(from: url, replace: true)
    }

    func clearImportMessage() {
        pendingImport = nil
        importMessage = nil
        importNeedsReplace = false
    }

    func setTemplateHidden(_ id: String, hidden: Bool) {
        let store = store
        Task { [weak self] in
            let result = await Task.detached(priority: .userInitiated) {
                Result { try store.setHidden(id, hidden: hidden) }
            }.value
            guard let self else { return }
            self.clearImportMessage()
            switch result {
            case .success:
                self.load()
            case .failure(let error):
                let message = "Tiny Clips couldn't change template visibility. \(error.localizedDescription)"
                self.importMessage = message
                AccessibilityAnnouncementService.shared.announceError(message)
            }
        }
    }
}

/// "How do you want to start?": asked by Studio Recording… in the menu bar and its hotkey, unless
/// the user said not to ask. Agent commands and segment recordings never see it.
@MainActor
final class StudioStartPanel: NSWindow, NSWindowDelegate {
    private static let contentSize = NSSize(width: 460, height: 600)

    private let model: StudioStartModel
    private let hostController = NSViewController()
    private var onComplete: ((StudioStartResult?) -> Void)?
    private var didComplete = false

    init(onComplete: @escaping (StudioStartResult?) -> Void) {
        model = StudioStartModel()
        super.init(
            contentRect: NSRect(origin: .zero, size: Self.contentSize),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        self.onComplete = onComplete
        delegate = self
        isReleasedWhenClosed = false
        title = "Start a Studio video"
        hostController.view = NSHostingView(rootView: StudioStartView(
            model: model,
            onChoose: { [weak self] choice in self?.choose(choice) },
            onImport: { [weak self] in self?.chooseTemplateFile() },
            onOpenProject: { [weak self] in self?.chooseProjectFile() },
            onReplace: { [weak self] in self?.replaceTemplate() },
            onCancel: { [weak self] in self?.close() }
        ))
        contentViewController = hostController
        // Installing the controller can resize the window to the hosting view's initial frame.
        setContentSize(Self.contentSize)
        center()
        model.load()
    }

    func present() {
        WindowPresenter.shared.present(self)
    }

    private func choose(_ choice: StudioStartChoice) {
        complete(StudioStartResult(choice: choice, dontAskAgain: model.dontAskAgain))
        close()
    }

    private func complete(_ result: StudioStartResult?) {
        guard !didComplete, let callback = onComplete else { return }
        didComplete = true
        onComplete = nil
        callback(result)
    }

    private func chooseTemplateFile() {
        guard attachedSheet == nil, !model.isImporting else { return }
        let panel = NSOpenPanel()
        panel.title = "Import Template"
        panel.message = "Choose a Tiny Clips plan template file to add to your templates and start a plan from."
        panel.prompt = "Import"
        panel.allowedContentTypes = [.json]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.beginSheetModal(for: self) { [weak self] response in
            MainActor.assumeIsolated {
                guard response == .OK, let url = panel.url else { return }
                self?.importTemplate(from: url)
            }
        }
    }

    private func chooseProjectFile() {
        guard attachedSheet == nil else { return }
        let panel = StudioWindowRegistry.makeOpenProjectPanel()
        panel.beginSheetModal(for: self) { [weak self] response in
            MainActor.assumeIsolated {
                guard response == .OK, let url = panel.url else { return }
                self?.choose(.openProject(url: url))
            }
        }
    }

    private func importTemplate(from url: URL) {
        Task { [weak self] in
            guard let model = self?.model, let choice = await model.importTemplate(from: url, replace: false) else { return }
            self?.choose(choice)
        }
    }

    private func replaceTemplate() {
        Task { [weak self] in
            guard let model = self?.model, let choice = await model.replacePendingImport() else { return }
            self?.choose(choice)
        }
    }

    func windowWillClose(_ notification: Notification) {
        complete(nil)
    }

    override func cancelOperation(_ sender: Any?) {
        guard attachedSheet == nil else { return }
        close()
    }
}

private struct StudioStartView: View {
    private enum Focus: Hashable {
        case recordNow
    }

    @ObservedObject var model: StudioStartModel
    let onChoose: (StudioStartChoice) -> Void
    let onImport: () -> Void
    let onOpenProject: () -> Void
    let onReplace: () -> Void
    let onCancel: () -> Void

    @FocusState private var focus: Focus?

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Group {
                switch model.page {
                case .start: startPage
                case .templates: templatesPage
                case .plans: plansPage
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .padding(20)

            Divider()
            footer
                .padding(.horizontal, 20)
                .padding(.vertical, 12)
        }
        .frame(width: 460, height: 600)
        .background(UserWindowPresentationObserver())
    }

    private var startPage: some View {
        VStack(alignment: .leading, spacing: 14) {
            VStack(alignment: .leading, spacing: 4) {
                Text("How do you want to start?")
                    .font(.title2.bold())
                    .accessibilityAddTraits(.isHeader)
                Text("Record right away, or plan your video as a storyboard of segments and record them one at a time.")
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.bottom, 4)

            StudioStartCard(
                title: "Record now",
                detail: "Pick what to record and start. Studio opens when you stop.",
                systemImage: "record.circle"
            ) {
                onChoose(.recordNow)
            }
            .keyboardShortcut(.defaultAction)
            .focused($focus, equals: .recordNow)
            .accessibilityIdentifier("StudioStartRecordNow")

            StudioStartCard(
                title: "Plan a video",
                detail: "Write a storyboard of segments first, then record each one.",
                systemImage: "list.bullet.rectangle"
            ) {
                onChoose(.planBlank)
            }
            .accessibilityIdentifier("StudioStartPlanVideo")

            StudioStartCard(
                title: "Start from a template",
                detail: "Start with a basic video, tutorial, or feature announcement.",
                systemImage: "doc.on.doc",
                hint: "Start with a basic video, tutorial, or feature announcement.",
                showsChevron: true
            ) {
                model.page = .templates
            }
            .accessibilityIdentifier("StudioStartTemplate")

            if !model.plans.isEmpty {
                StudioStartCard(
                    title: "Continue a planned project",
                    detail: model.continueSummary,
                    systemImage: "arrow.uturn.forward",
                    showsChevron: model.plans.count > 1
                ) {
                    if model.plans.count == 1 {
                        onChoose(.continuePlan(projectID: model.plans[0].id))
                    } else {
                        model.page = .plans
                    }
                }
                .accessibilityIdentifier("StudioStartContinue")
            }

            StudioStartCard(
                title: "Open a Studio project",
                detail: "Open a project you saved from Studio.",
                systemImage: "folder",
                hint: "Choose a saved Tiny Clips project and open it in Studio."
            ) {
                onOpenProject()
            }
            .accessibilityIdentifier("StudioStartOpenProject")
        }
        .defaultFocus($focus, .recordNow)
        .onAppear { focus = .recordNow }
    }

    private var templatesPage: some View {
        VStack(alignment: .leading, spacing: 12) {
            pageHeader("Start from a template")
            if !model.isLoaded {
                ProgressView("Loading templates…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 8) {
                        if model.templates.isEmpty {
                            Text("No templates are available. Import a template file to start from it.")
                                .foregroundStyle(.secondary)
                        }
                        ForEach(model.templates) { template in
                            StudioStartRow(
                                title: template.name,
                                detail: template.detail,
                                description: template.description,
                                accessibleName: template.accessibleName,
                                hint: "Creates a plan from this template and opens it in Studio."
                            ) {
                                onChoose(.template(id: template.id, notice: nil))
                            }
                        }
                    }
                    .padding(.trailing, 4)
                }
                .accessibilityLabel("Templates")
            }
            if let message = model.importMessage {
                importMessage(message)
            }
            Menu("Built-in Templates") {
                ForEach(model.builtInTemplates) { template in
                    Toggle(template.name, isOn: Binding(
                        get: { !template.isHidden },
                        set: { model.setTemplateHidden(template.id, hidden: !$0) }
                    ))
                }
            }
            .accessibilityLabel("Show or hide built-in templates")
            Button(action: onImport) {
                Label("Import Template File…", systemImage: "square.and.arrow.down")
            }
            .disabled(model.isImporting)
            .accessibilityHint("Choose a Tiny Clips plan template file, add it to your templates, and start a plan from it.")
            .accessibilityIdentifier("StudioStartImportTemplate")
        }
    }

    private var plansPage: some View {
        VStack(alignment: .leading, spacing: 12) {
            pageHeader("Continue a planned project")
            ScrollView {
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(model.plans) { plan in
                        StudioStartRow(
                            title: plan.name,
                            detail: plan.detail,
                            description: nil,
                            accessibleName: plan.accessibleName,
                            hint: "Opens the project in Studio on its next segment to record."
                        ) {
                            onChoose(.continuePlan(projectID: plan.id))
                        }
                    }
                }
                .padding(.trailing, 4)
            }
            .accessibilityLabel("Planned projects")
        }
    }

    private func pageHeader(_ title: String) -> some View {
        HStack(spacing: 8) {
            Button {
                model.clearImportMessage()
                model.page = .start
            } label: {
                Label("Back", systemImage: "chevron.left")
            }
            .keyboardShortcut("[", modifiers: .command)
            .accessibilityHint("Goes back to the ways to start.")
            Text(title)
                .font(.title3.bold())
                .accessibilityAddTraits(.isHeader)
        }
    }

    private func importMessage(_ message: String) -> some View {
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: model.importNeedsReplace ? "exclamationmark.triangle" : "xmark.octagon")
                .foregroundStyle(model.importNeedsReplace ? Color.orange : Color.red)
                .accessibilityHidden(true)
            Text(message)
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, alignment: .leading)
            if model.importNeedsReplace {
                Button("Replace", action: onReplace)
                    .disabled(model.isImporting)
                    .accessibilityLabel("Replace template")
                    .accessibilityHint("Replace your template of the same name with the one in this file, and start a plan from it.")
            }
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 8).fill(Color(nsColor: .controlBackgroundColor)))
        .accessibilityElement(children: .contain)
    }

    private var footer: some View {
        HStack(spacing: 12) {
            Toggle("Don't ask again, always record now", isOn: $model.dontAskAgain)
                .toggleStyle(.checkbox)
                .help("Next time, start recording right away. You can turn this question back on in Settings, under Studio.")
                .accessibilityHint("Next time, start recording right away. You can turn this question back on in Settings, under Studio.")
                .accessibilityIdentifier("StudioStartDontAskAgain")
            Spacer()
            Button("Cancel", action: onCancel)
                .keyboardShortcut(.cancelAction)
                .accessibilityHint("Close without starting anything.")
        }
    }
}

private struct StudioStartCard: View {
    let title: String
    let detail: String
    let systemImage: String
    var hint: String?
    var showsChevron = false
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                Image(systemName: systemImage)
                    .font(.title2)
                    .frame(width: 28)
                    .foregroundStyle(Color.accentColor)
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.headline)
                    Text(detail)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                if showsChevron {
                    Image(systemName: "chevron.right")
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(StudioStartCardStyle())
        .accessibilityLabel(title)
        .accessibilityHint(hint ?? detail)
    }
}

private struct StudioStartRow: View {
    let title: String
    let detail: String
    let description: String?
    let accessibleName: String
    let hint: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .font(.headline)
                    .lineLimit(1)
                    .truncationMode(.tail)
                Text(detail)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                if let description, !description.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    Text(description)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .lineLimit(2)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
        }
        .buttonStyle(StudioStartCardStyle())
        .accessibilityLabel(accessibleName)
        .accessibilityHint(description.map { "\($0) \(hint)" } ?? hint)
    }
}

private struct StudioStartCardStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .padding(.horizontal, 12)
            .padding(.vertical, 10)
            .background(
                RoundedRectangle(cornerRadius: 8)
                    .fill(Color(nsColor: configuration.isPressed ? .selectedContentBackgroundColor : .controlBackgroundColor)
                        .opacity(configuration.isPressed ? 0.35 : 1))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 8)
                    .strokeBorder(Color(nsColor: .separatorColor))
            )
    }
}
