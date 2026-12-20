import AVKit
import AppKit
import SwiftUI
import UniformTypeIdentifiers

/// The words the plan shows and says, so the sidebar, the canvas and VoiceOver agree.
enum StudioPlanText {
    static func count(_ value: Int, _ noun: String) -> String {
        value == 1 ? "1 \(noun)" : "\(value) \(noun)s"
    }

    static func summary(_ segments: [StudioPlanSegment]) -> String {
        guard !segments.isEmpty else { return "No segments yet" }
        let open = segments.filter { $0.status == .notRecorded }.count
        let total = count(segments.count, "segment")
        return open == 0 ? "\(total) · nothing left to record" : "\(total) · \(open) to record"
    }

    static func status(_ status: StudioSegmentStatus) -> String {
        switch status {
        case .notRecorded: return "To record"
        case .recorded: return "Recorded"
        case .skipped: return "Skipped"
        case .excluded: return "Excluded"
        }
    }

    static func statusSymbol(_ status: StudioSegmentStatus) -> String {
        switch status {
        case .notRecorded: return "circle.dashed"
        case .recorded: return "checkmark.circle.fill"
        case .skipped: return "arrow.uturn.forward.circle"
        case .excluded: return "minus.circle"
        }
    }

    static func takes(_ value: Int) -> String {
        value == 0 ? "No takes" : count(value, "take")
    }

    static func detail(_ segment: StudioPlanSegment) -> String {
        "\(status(segment.status)) · \(takes(segment.takes.count))"
    }

    static func rowLabel(_ segment: StudioPlanSegment, number: Int, total: Int) -> String {
        "Segment \(number) of \(total): \(segment.displayTitle), \(status(segment.status).lowercased()), "
            + takes(segment.takes.count).lowercased()
    }

    /// A segment's takes, the newest first. Takes made at the same moment keep their order.
    static func takesNewestFirst(_ segment: StudioPlanSegment) -> [StudioPlanTake] {
        segment.takes.enumerated().sorted { lhs, rhs in
            lhs.element.createdAt == rhs.element.createdAt
                ? lhs.offset < rhs.offset
                : lhs.element.createdAt > rhs.element.createdAt
        }.map(\.element)
    }

    static func takeDetail(_ take: StudioPlanTake) -> String {
        let when = take.createdAt.formatted(date: .numeric, time: .shortened)
        return take.origin == .recorded ? "Recorded \(when)" : "Imported \(when)"
    }

    static func takeLabel(_ take: StudioPlanTake, isActive: Bool) -> String {
        let when = take.createdAt.formatted(date: .numeric, time: .shortened)
        let label = "\(take.name), \(take.origin == .recorded ? "recorded" : "imported") \(when)"
        return isActive ? label + ", playing" : label
    }

    static func inclusionMessage(_ inclusion: StudioSegmentInclusion, status: StudioSegmentStatus?) -> String {
        switch inclusion {
        case .skip: return "Segment skipped."
        case .exclude: return "Segment left out of the video."
        case .include:
            return status == .recorded ? "Segment included again." : "Segment included again, and still to record."
        }
    }

    static func canvasHeading(number: Int?, hasSegments: Bool) -> String {
        if let number { return "Record or import Segment \(number)" }
        return hasSegments ? "Nothing left to record" : "Add a segment to start"
    }

    static func canvasMessage(target: StudioPlanSegment?, hasSegments: Bool) -> String {
        if let target { return target.displayTitle }
        return hasSegments
            ? "Every segment is skipped or excluded. Include one, or add another, to record it."
            : "Add segments to the plan, or add them from a template, then record or import each one."
    }

    /// Whether recording the segment adds another take rather than its first.
    static func isRecordAgain(_ segment: StudioPlanSegment) -> Bool {
        !segment.takes.isEmpty || segment.status == .recorded
    }
}

// MARK: - Templates

/// The templates the plan's Templates menu offers, and what it does with them.
@MainActor
final class StudioPlanTemplatesModel: ObservableObject {
    @Published private(set) var templates: [StudioPlanTemplateInfo] = []
    @Published var message: String?

    private let store: StudioPlanTemplateStore

    init(store: StudioPlanTemplateStore = .makeDefault()) {
        self.store = store
    }

    var builtIns: [StudioPlanTemplateInfo] { templates.filter { $0.isBuiltIn && !$0.isHidden } }
    var localTemplates: [StudioPlanTemplateInfo] { templates.filter { !$0.isBuiltIn } }

    func setHidden(_ info: StudioPlanTemplateInfo, hidden: Bool) {
        Task { [weak self] in
            guard let self else { return }
            let outcome = await self.run { store in
                do {
                    try store.setHidden(info.id, hidden: hidden)
                    return StudioPlanTemplateOutcome.done(
                        hidden ? "Template hidden. Restore it from Manage Templates." : "Template restored.",
                        id: info.id)
                } catch {
                    return StudioPlanTemplateOutcome.failed("Tiny Clips couldn't change template visibility. \(error.localizedDescription)")
                }
            }
            self.report(outcome)
        }
    }

    func refresh() {
        let store = store
        Task { [weak self] in
            let list = await Task.detached(priority: .userInitiated) { store.list() }.value
            self?.templates = list
        }
    }

    /// Adds a template's segments to the plan, after the chosen segment.
    func apply(_ info: StudioPlanTemplateInfo, to viewModel: StudioViewModel) {
        let store = store
        let id = info.id
        Task { [weak self] in
            let result = await Task.detached(priority: .userInitiated) {
                Result(catching: { try store.get(id) })
            }.value
            guard let self else { return }
            switch result {
            case .success(let read):
                if let message = viewModel.applyTemplate(read) { self.message = message }
            case .failure(let error):
                self.report(.failed("Tiny Clips couldn't read the template. \(error.localizedDescription)"))
            }
        }
    }

    /// Saves the plan as a template of the user's own, asking first before replacing one of the same name.
    func save(name: String, description: String, plan: StudioPlan?) async -> StudioPlanTemplateOutcome {
        let trimmed = description.trimmingCharacters(in: .whitespacesAndNewlines)
        let detail: String? = trimmed.isEmpty ? nil : trimmed
        var outcome = await run { $0.saveAsTemplate(plan, name: name, description: detail, replace: false) }
        if case .exists(let question) = outcome {
            guard confirm(question, button: "Replace") else { return outcome }
            outcome = await run { $0.saveAsTemplate(plan, name: name, description: detail, replace: true) }
        }
        report(outcome)
        return outcome
    }

    func importFile() {
        let panel = NSOpenPanel()
        panel.title = "Import Template"
        panel.message = "Choose a Tiny Clips plan template file to add to your templates."
        panel.prompt = "Import"
        panel.allowedContentTypes = [.json]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task { [weak self] in await self?.importTemplate(url, replace: false) }
    }

    private func importTemplate(_ url: URL, replace: Bool) async {
        let outcome = await run { $0.importTemplateFile(url, replace: replace) }
        if case .exists(let question) = outcome {
            if confirm(question, button: "Replace") { await importTemplate(url, replace: true) }
            return
        }
        report(outcome)
    }

    /// Writes the plan as a template file, named after the file the user chooses.
    func exportPlan(_ plan: StudioPlan?, clipName: String) {
        let stem = StudioPlanTemplateStore.keptStem(clipName)
        let fallback = stem.isEmpty ? "Plan" : stem
        guard let url = chooseExportFile(title: "Export Plan", stem: fallback) else { return }
        Task { [weak self] in
            guard let self else { return }
            let outcome = await self.run { _ in StudioPlanTemplateStore.exportPlan(plan, to: url, fallbackName: fallback) }
            self.report(outcome)
        }
    }

    func exportTemplate(_ info: StudioPlanTemplateInfo) {
        guard let url = chooseExportFile(title: "Export Template", stem: StudioPlanTemplateStore.fileStem(info.name)) else {
            return
        }
        let id = info.id
        Task { [weak self] in
            guard let self else { return }
            let outcome = await self.run { $0.exportTemplate(id, to: url) }
            self.report(outcome)
        }
    }

    func delete(_ info: StudioPlanTemplateInfo) {
        guard confirm(
            "Delete the template “\(info.name)”?",
            informative: "This can't be undone. Plans made from it keep their segments.",
            button: "Delete Template",
            destructive: true
        ) else { return }
        let id = info.id
        let name = info.name
        Task { [weak self] in
            guard let self else { return }
            let outcome = await self.run { $0.deleteTemplate(id, name: name) }
            self.report(outcome)
        }
    }

    func duplicate(_ info: StudioPlanTemplateInfo) {
        let id = info.id
        Task { [weak self] in
            guard let self else { return }
            let outcome = await self.run { $0.duplicateTemplate(id) }
            self.report(outcome)
        }
    }

    func rename(_ info: StudioPlanTemplateInfo) {
        let alert = NSAlert()
        alert.messageText = "Rename “\(info.name)”"
        alert.informativeText = "Plans made from it keep their segments."
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
        field.stringValue = info.name
        field.setAccessibilityLabel("Template name")
        alert.accessoryView = field
        alert.addButton(withTitle: "Rename")
        alert.addButton(withTitle: "Cancel")
        alert.window.initialFirstResponder = field
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        let name = field.stringValue
        guard name.trimmingCharacters(in: .whitespacesAndNewlines) != info.name else { return }
        let id = info.id
        Task { [weak self] in
            guard let self else { return }
            let outcome = await self.run { $0.renameTemplate(id, to: name) }
            self.report(outcome)
        }
    }

    /// Does a store action away from the main thread, then lists the templates again.
    private func run(
        _ work: @escaping @Sendable (StudioPlanTemplateStore) -> StudioPlanTemplateOutcome
    ) async -> StudioPlanTemplateOutcome {
        let store = store
        let (outcome, list) = await Task.detached(priority: .userInitiated) { (work(store), store.list()) }.value
        templates = list
        return outcome
    }

    private func report(_ outcome: StudioPlanTemplateOutcome) {
        message = outcome.message
        var isFailure = false
        if case .failed = outcome { isFailure = true }
        AccessibilityAnnouncementService.shared.announce(outcome.message, priority: isFailure ? .high : .medium)
    }

    private func confirm(_ message: String, informative: String? = nil, button: String, destructive: Bool = false) -> Bool {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = message
        if let informative { alert.informativeText = informative }
        alert.addButton(withTitle: "Cancel")
        let action = alert.addButton(withTitle: button)
        action.hasDestructiveAction = destructive
        return alert.runModal() == .alertSecondButtonReturn
    }

    private func chooseExportFile(title: String, stem: String) -> URL? {
        let panel = NSSavePanel()
        panel.title = title
        panel.prompt = "Export"
        panel.allowedContentTypes = [.json]
        panel.canCreateDirectories = true
        panel.isExtensionHidden = false
        panel.nameFieldStringValue = stem + StudioPlanTemplate.fileExtension
        return panel.runModal() == .OK ? panel.url : nil
    }
}

/// How wide the plan pane is. The width is remembered across launches and shared by every
/// Studio window, and always lies between `minimum` and `maximum`.
enum StudioPlanPaneWidth {
    static let storageKey = "studioPlanPaneWidth"
    static let defaultWidth: Double = 360
    static let minimum: Double = 280
    static let maximum: Double = 560
    /// How far one arrow key press, or one VoiceOver adjustment, moves the edge.
    static let keyboardStep: Double = 16
    /// Keep a useful preview unless the user explicitly asks to squeeze in both panes.
    static let preferredPreviewWidth: Double = 480
    static let minimumPreviewWidth: Double = 280

    static func prefersSinglePane(width: Double) -> Bool {
        let inspector = Double(StudioInspectorMetrics.railWidth + StudioInspectorMetrics.panelWidth)
        return width < minimum + preferredPreviewWidth + inspector + 3
    }

    static func clamped(_ width: Double) -> Double {
        guard width.isFinite else { return defaultWidth }
        return min(max(width, minimum), maximum)
    }

    /// The width to lay the pane out at: the chosen one, cut down only as far as the room the
    /// window leaves it, and never below `minimum`.
    static func fitted(_ chosen: Double, available: Double) -> Double {
        let room = available.isFinite ? available : maximum
        return max(minimum, min(clamped(chosen), room))
    }
}

/// The strip along the plan pane's edge that is dragged to change its width. The arrow keys
/// move the edge in steps while it has keyboard focus, and so does VoiceOver's adjust gesture.
struct StudioPlanPaneHandle: View {
    @Binding var width: Double
    /// The width the pane is laid out at, which a narrow window may have cut down from `width`.
    let shownWidth: Double
    @State private var dragStartWidth: Double?

    var body: some View {
        Color.clear
            .frame(width: 8)
            .contentShape(Rectangle())
            .pointerStyle(.columnResize)
            .gesture(
                DragGesture(minimumDistance: 1, coordinateSpace: .global)
                    .onChanged { value in
                        let start = dragStartWidth ?? shownWidth
                        dragStartWidth = start
                        width = StudioPlanPaneWidth.clamped(start + Double(value.translation.width))
                    }
                    .onEnded { _ in dragStartWidth = nil }
            )
            .help("Drag to change the width of the plan")
            .accessibilityElement()
            .accessibilityLabel("Resize plan pane")
            .accessibilityValue("\(Int(shownWidth)) points")
            .focusable()
            .onMoveCommand { direction in
                switch direction {
                case .left:
                    move(by: -StudioPlanPaneWidth.keyboardStep)
                case .right:
                    move(by: StudioPlanPaneWidth.keyboardStep)
                default:
                    break
                }
            }
            .accessibilityAdjustableAction { direction in
                switch direction {
                case .increment:
                    move(by: StudioPlanPaneWidth.keyboardStep)
                case .decrement:
                    move(by: -StudioPlanPaneWidth.keyboardStep)
                @unknown default:
                    break
                }
            }
    }

    private func move(by step: Double) {
        width = StudioPlanPaneWidth.clamped(shownWidth + step)
    }
}

// MARK: - Sidebar

/// The plan beside the editor: its segments in order, and the chosen one's details.
struct StudioPlanSidebar: View {
    @ObservedObject var viewModel: StudioViewModel
    /// Set by the editor, which holds the remembered width and fits it to the window.
    let width: CGFloat
    @StateObject private var templates = StudioPlanTemplatesModel()
    @State private var isSavingTemplate = false
    @State private var isReviewingChapters = false

    var body: some View {
        let segments = viewModel.planSegments
        GeometryReader { proxy in
            VStack(alignment: .leading, spacing: 0) {
                header(segments)
                if let message = templates.message {
                    messageLine(message)
                }
                Divider()
                if segments.isEmpty {
                    Text("No segments yet. Add one, or add a template's segments from Templates.")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(12)
                    Spacer(minLength: 0)
                } else {
                    segmentList(segments, height: max(88, proxy.size.height / 3))
                    Divider()
                    if let segment = viewModel.selectedSegment {
                        ScrollView {
                            StudioPlanSegmentDetail(viewModel: viewModel, segment: segment)
                                .id(segment.id)
                                .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    } else {
                        Text("Choose a segment to see its notes, script and capture.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                            .padding(12)
                        Spacer(minLength: 0)
                    }
                }
            }
            .frame(maxHeight: .infinity, alignment: .top)
        }
        .frame(width: width)
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Color(nsColor: .windowBackgroundColor))
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Plan")
        .onAppear { templates.refresh() }
        .sheet(isPresented: $isSavingTemplate) {
            StudioPlanSaveTemplateSheet(
                templates: templates,
                plan: viewModel.plan,
                suggestedName: StudioPlanTemplate.shorten(viewModel.clipName, StudioPlanTemplate.maxNameLength)
            )
        }
    }

    private func header(_ segments: [StudioPlanSegment]) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 8) {
                Text("Plan")
                    .font(.headline)
                    .accessibilityAddTraits(.isHeader)
                Spacer(minLength: 4)
                Button("Chapters", systemImage: "list.bullet.rectangle") {
                    viewModel.beginChapterReview()
                    isReviewingChapters = true
                }
                .buttonStyle(.borderless)
                .help("Review and copy chapter timestamps")
                .accessibilityLabel("Review chapters")
                .accessibilityHint("Review and copy timestamps. Chapters are not embedded in the video.")
                .popover(isPresented: $isReviewingChapters) {
                    StudioChapterReviewPopover(viewModel: viewModel)
                        .onDisappear { viewModel.endChapterReview() }
                }
                Button {
                    viewModel.addSegment()
                } label: {
                    Image(systemName: "plus")
                }
                .buttonStyle(.borderless)
                .help("Add Segment")
                .accessibilityLabel("Add Segment")
                .disabled(!viewModel.canEditPlan || segments.count >= StudioPlanTemplate.maxSegments)
                templatesMenu
            }
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(StudioPlanText.summary(segments))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer(minLength: 4)
                StudioDemoKitButton(viewModel: viewModel)
                    .buttonStyle(.borderless)
                    .fixedSize()
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
    }

    private func messageLine(_ message: String) -> some View {
        HStack(alignment: .top, spacing: 6) {
            Text(message)
                .font(.caption)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
            Button {
                templates.message = nil
            } label: {
                Image(systemName: "xmark")
            }
            .buttonStyle(.borderless)
            .accessibilityLabel("Dismiss")
        }
        .padding(.horizontal, 12)
        .padding(.bottom, 8)
    }

    private var templatesMenu: some View {
        Menu {
            Menu("Add from Template") {
                Section("Built-in") {
                    templateButtons(templates.builtIns)
                }
                Section("Your Templates") {
                    templateButtons(templates.localTemplates)
                }
            }
            .disabled(!viewModel.canEditPlan)
            Divider()
            Button("Save Plan as Template…") { isSavingTemplate = true }
                .disabled(viewModel.planSegments.isEmpty)
            Button("Export Plan as File…") { templates.exportPlan(viewModel.plan, clipName: viewModel.clipName) }
                .disabled(viewModel.planSegments.isEmpty)
            Button("Import Template File…") { templates.importFile() }
            Divider()
            Menu("Manage Templates") {
                ForEach(templates.templates) { info in
                    Menu(info.isHidden ? "\(info.name) (Hidden)" : info.isBuiltIn ? "\(info.name) (Built-in)" : info.name) {
                        Button("Duplicate") { templates.duplicate(info) }
                            .disabled(info.error != nil)
                        Button("Export…") { templates.exportTemplate(info) }
                            .disabled(info.error != nil)
                        if info.isBuiltIn {
                            Button(info.isHidden ? "Restore Template" : "Hide Template") {
                                templates.setHidden(info, hidden: !info.isHidden)
                            }
                        } else {
                            Button("Rename…") { templates.rename(info) }
                                .disabled(info.error != nil)
                            Button("Delete…", role: .destructive) { templates.delete(info) }
                        }
                    }
                }
            }
            .disabled(templates.templates.isEmpty)
        } label: {
            Image(systemName: "doc.on.doc")
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .help("Templates")
        .accessibilityLabel("Templates")
    }

    @ViewBuilder
    private func templateButtons(_ list: [StudioPlanTemplateInfo]) -> some View {
        if list.isEmpty {
            Text("No Templates")
        } else {
            ForEach(list) { info in
                if info.error != nil {
                    Button("\(info.name) (Can't Be Read)") {}
                        .disabled(true)
                } else {
                    Button("\(info.name) — \(StudioPlanText.count(info.segmentCount, "segment"))") {
                        templates.apply(info, to: viewModel)
                    }
                }
            }
        }
    }

    // The list keeps a third of the pane's height; the chosen segment's details take the rest.
    private func segmentList(_ segments: [StudioPlanSegment], height: CGFloat) -> some View {
        List(selection: Binding(
            get: { viewModel.selectedSegmentID },
            set: { id in if let id { viewModel.focusSegment(id) } }
        )) {
            ForEach(Array(segments.enumerated()), id: \.element.id) { offset, segment in
                StudioPlanSegmentRow(segment: segment, number: offset + 1, total: segments.count)
                    .tag(segment.id)
                    .contextMenu {
                        StudioPlanSegmentActions(viewModel: viewModel, segment: segment, includesRecording: true)
                    }
            }
            .onMove(perform: rowMover)
        }
        .listStyle(.sidebar)
        .popover(isPresented: Binding(
            get: { viewModel.segmentExportID != nil },
            set: { if !$0 { viewModel.endSegmentExport() } }
        )) {
            if let id = viewModel.segmentExportID {
                StudioSegmentExportPopover(viewModel: viewModel, segmentID: id)
            }
        }
        .onDeleteCommand {
            let event = NSApp.currentEvent
            guard event?.isARepeat != true, NSEvent.pressedMouseButtons == 0 else { return }
            if viewModel.deleteSelectedElement() { return }
            if viewModel.canEditPlan, let id = viewModel.selectedSegmentID { viewModel.removeSegment(id) }
        }
        .frame(height: height)
        .accessibilityLabel("Segments")
    }

    private var rowMover: ((IndexSet, Int) -> Void)? {
        guard viewModel.canEditPlan else { return nil }
        return { source, destination in moveRows(source, destination) }
    }

    private func moveRows(_ source: IndexSet, _ destination: Int) {
        guard let from = source.first else { return }
        let segments = viewModel.planSegments
        let target = destination > from ? destination - 1 : destination
        guard segments.indices.contains(from), target != from else { return }
        viewModel.moveSegment(segments[from].id, by: target - from)
    }
}

private struct StudioPlanSegmentRow: View {
    let segment: StudioPlanSegment
    let number: Int
    let total: Int

    var body: some View {
        HStack(alignment: .top, spacing: 8) {
            Text("\(number)")
                .font(.callout.monospacedDigit().weight(.semibold))
                .foregroundStyle(.secondary)
                .frame(minWidth: 18, alignment: .trailing)
            VStack(alignment: .leading, spacing: 3) {
                Text(segment.displayTitle)
                    .lineLimit(1)
                    .truncationMode(.tail)
                HStack(spacing: 6) {
                    StudioPlanStatusChip(status: segment.status)
                    Text(StudioPlanText.takes(segment.takes.count))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
        }
        .padding(.vertical, 2)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(StudioPlanText.rowLabel(segment, number: number, total: total))
    }
}

private struct StudioPlanStatusChip: View {
    let status: StudioSegmentStatus

    var body: some View {
        Label(StudioPlanText.status(status), systemImage: StudioPlanText.statusSymbol(status))
            .labelStyle(.titleAndIcon)
            .font(.caption2.weight(.medium))
            .foregroundStyle(color)
            .padding(.horizontal, 6)
            .padding(.vertical, 1)
            .background(color.opacity(0.14), in: Capsule())
    }

    private var color: Color {
        switch status {
        case .notRecorded: return .orange
        case .recorded: return .green
        case .skipped: return .secondary
        case .excluded: return .gray
        }
    }
}

/// What can be done to a segment, for its context menu and its More menu.
private struct StudioPlanSegmentActions: View {
    @ObservedObject var viewModel: StudioViewModel
    let segment: StudioPlanSegment
    var includesRecording = false

    var body: some View {
        if includesRecording {
            Button(StudioPlanText.isRecordAgain(segment) ? "Record Again…" : "Record…") {
                viewModel.recordSegment(segment.id)
            }
            .disabled(!viewModel.canAssemble)
            Button("Import Video File…") { viewModel.importIntoSegment(segment.id, from: .file) }
                .disabled(!viewModel.canAssemble)
            Button("Import from Clips Library…") { viewModel.importIntoSegment(segment.id, from: .library) }
                .disabled(!viewModel.canAssemble)
            Divider()
        }
        Button("Export Step…") { viewModel.beginSegmentExport(segment.id) }
            .disabled(!viewModel.canExportSegment(segment.id))
            .help("Preview and export this step as its own video")
        Divider()
        Group {
            switch segment.status {
            case .skipped:
                Button("Include") { viewModel.setSegmentInclusion(segment.id, .include) }
                Button("Leave Out of Video") { viewModel.setSegmentInclusion(segment.id, .exclude) }
            case .excluded:
                Button("Include") { viewModel.setSegmentInclusion(segment.id, .include) }
                Button("Skip") { viewModel.setSegmentInclusion(segment.id, .skip) }
            case .notRecorded, .recorded:
                Button("Skip") { viewModel.setSegmentInclusion(segment.id, .skip) }
                Button("Leave Out of Video") { viewModel.setSegmentInclusion(segment.id, .exclude) }
            }
            if segment.takes.count > 1 {
                Menu("Use Take") {
                    ForEach(StudioPlanText.takesNewestFirst(segment)) { take in
                        Toggle(take.name, isOn: Binding(
                            get: { segment.activeTakeId == take.id },
                            set: { isOn in if isOn { viewModel.selectTake(segment.id, takeID: take.id) } }
                        ))
                    }
                }
                Menu("Delete Take") {
                    ForEach(StudioPlanText.takesNewestFirst(segment)) { take in
                        Button("\(take.name)…", role: .destructive) { confirmDelete(take) }
                    }
                }
            } else if let take = segment.takes.first {
                Button("Delete “\(take.name)”…", role: .destructive) { confirmDelete(take) }
            }
            Divider()
            Button("Move Up") { viewModel.moveSegment(segment.id, by: -1) }
                .disabled(!viewModel.canMoveSegment(segment.id, by: -1))
            Button("Move Down") { viewModel.moveSegment(segment.id, by: 1) }
                .disabled(!viewModel.canMoveSegment(segment.id, by: 1))
            Divider()
            Button("Remove Segment", role: .destructive) { viewModel.removeSegment(segment.id) }
        }
        .disabled(!viewModel.canEditPlan)
    }

    private func confirmDelete(_ take: StudioPlanTake) {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "Delete “\(take.name)”?"
        alert.informativeText = "Its recordings are deleted for good. This can't be undone, "
            + "and earlier edits can no longer be undone either."
        alert.addButton(withTitle: "Cancel")
        alert.addButton(withTitle: "Delete Take").hasDestructiveAction = true
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        viewModel.deleteTakeMedia(segment.id, takeID: take.id)
    }
}

// MARK: - Step export

/// Export Step: preview one step on its own clock, choose overlapping narration, confirm captions,
/// and write a new movie (studio-project-format.md section 17.7). Nothing here changes the project.
private struct StudioSegmentExportPopover: View {
    @ObservedObject var viewModel: StudioViewModel
    let segmentID: String
    @Environment(\.dismiss) private var dismiss
    @State private var narrationIDs: Set<String> = []
    @State private var previewNarrationID: String?
    @State private var step: StudioSegmentStep?
    @State private var options: StudioExportOptionsModel?
    @State private var playback: StudioPlayback?
    @State private var reviewedMix: String?
    @State private var previewError: String?
    @State private var previewTask: Task<Void, Never>?
    @State private var previewGeneration = 0
    @State private var reviewNote: String?
    @State private var highlightID: String?
    @State private var highlightName = ""
    @State private var highlightIn: Double?
    @State private var highlightOut: Double?
    @State private var showsHighlights = false

    private var highlights: [StudioPlanHighlight] { viewModel.highlights(for: segmentID) }
    private var selectedHighlight: StudioPlanHighlight? { highlights.first { $0.id == highlightID } }
    private var draftRange: Range<Double>? {
        guard let highlightIn, let highlightOut, highlightIn < highlightOut else { return nil }
        return highlightIn..<highlightOut
    }

    private func savedRange(in step: StudioSegmentStep) -> Range<Double>? {
        selectedHighlight.flatMap { StudioSegmentExport.highlightRange(step, highlight: $0) }
    }

    private func canExportHighlight(in step: StudioSegmentStep) -> Bool {
        guard let selectedHighlight, let saved = savedRange(in: step) else { return false }
        return saved == draftRange && selectedHighlight.name == highlightName
    }

    private var needsCaptionReview: Bool {
        step.map { StudioFinishedCaptionTrack.wouldDrawStale($0.project) } ?? false
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                Text("Export Step").font(.headline).accessibilityAddTraits(.isHeader)
                if let step {
                    content(step)
                } else {
                    Text("Include and record this segment to export it on its own.")
                    HStack {
                        Spacer()
                        Button("Close") { dismiss() }.keyboardShortcut(.cancelAction)
                    }
                }
            }
            .padding(16)
        }
        .frame(width: 432)
        .frame(maxHeight: 640)
        .onAppear {
            showsHighlights = !highlights.isEmpty
            rebuild()
        }
        .onDisappear {
            previewTask?.cancel()
            playback?.player.pause()
            viewModel.endSegmentExport()
        }
        .onChange(of: narrationIDs) {
            previewNarrationID = nil
            reviewedMix = nil
            reviewNote = nil
            rebuild()
        }
        .onChange(of: viewModel.manifest) {
            reviewedMix = nil
            let previous = step
            rebuild()
            if previous?.project.timeline?.clips != step?.project.timeline?.clips || previous?.takeID != step?.takeID {
                loadHighlight(step)
            }
        }
        .onChange(of: highlightID) { loadHighlight(step) }
        .onChange(of: highlights) { previous, current in
            guard let highlightID,
                  previous.first(where: { $0.id == highlightID }) != current.first(where: { $0.id == highlightID })
            else { return }
            loadHighlight(viewModel.segmentStep(segmentID, narrationIDs: narrationIDs))
        }
    }

    @ViewBuilder
    private func content(_ step: StudioSegmentStep) -> some View {
        Text("\(step.title.isEmpty ? StudioPlanTemplate.untitledSegment : step.title) · \(StudioPlanChapters.formatTime(step.duration))")
            .foregroundStyle(.secondary)
        Group {
            if let playback {
                VideoPlayer(player: playback.player)
                    .id(ObjectIdentifier(playback))
                    .onReceive(NotificationCenter.default.publisher(for: AVPlayerItem.didPlayToEndTimeNotification,
                                                                    object: playback.player.currentItem)) { _ in
                        playback.player.currentItem?.forwardPlaybackEndTime = .invalid
                    }
            } else if let previewError {
                Text(previewError).frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .frame(height: 200)
        .background(.black.opacity(0.85), in: RoundedRectangle(cornerRadius: 6))
        .accessibilityLabel("Step preview")
        Text("Only this step’s clips, with their own transitions. Transitions into and out of other steps are left out.")
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)

        DisclosureGroup("Highlights", isExpanded: $showsHighlights) {
            highlightControls(step)
                .padding(.top, 6)
        }

        if !step.overlappingNarration.isEmpty {
            VStack(alignment: .leading, spacing: 6) {
                Text("Narration").font(.subheadline).accessibilityAddTraits(.isHeader)
                Text("Narration that overlaps this step is left out unless you include it.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                ForEach(step.overlappingNarration) { clip in
                    let name = clip.name.isEmpty ? "Narration" : clip.name
                    HStack {
                        Toggle(clip.muted ? "\(name) (muted)" : name, isOn: Binding(
                            get: { narrationIDs.contains(clip.id) },
                            set: { isOn in
                                if isOn { narrationIDs.insert(clip.id) } else { narrationIDs.remove(clip.id) }
                            }
                        ))
                        .toggleStyle(.checkbox)
                        .accessibilityLabel(clip.muted ? "Include \(name), muted" : "Include \(name)")
                        Spacer()
                        Button("Preview", systemImage: "play.fill") { preview(clip, in: step) }
                            .labelStyle(.iconOnly)
                            .buttonStyle(.borderless)
                            .help("Play this step from where \(name) starts, with it included")
                            .accessibilityLabel("Preview \(name)")
                    }
                }
            }
        }

        if needsCaptionReview {
            VStack(alignment: .leading, spacing: 6) {
                Label(highlightID == nil ? "Review captions for this step" : "Review captions for this highlight",
                      systemImage: "exclamationmark.triangle.fill")
                    .font(.callout.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                Text("Watch the selected range with its sound, then mark the captions reviewed to include them, or export without captions.")
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
                Toggle("Captions reviewed", isOn: Binding(
                    get: { reviewedMix != nil },
                    set: { isOn in markReviewed(isOn, step: step) }
                ))
                .toggleStyle(.checkbox)
                if let reviewNote {
                    Text(reviewNote).font(.caption).fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding(10)
            .background(Color.orange.opacity(0.12), in: RoundedRectangle(cornerRadius: 6))
        }

        if let binding = Binding($options) {
            Picker("Resolution", selection: binding.choice.resolution) {
                ForEach(binding.wrappedValue.resolutions, id: \.resolution) { option in
                    Text("\(option.resolution.label) – \(Int(option.width)) × \(Int(option.height))").tag(option.resolution)
                }
            }
            Picker("Quality", selection: binding.choice.quality) {
                ForEach(StudioExportQuality.allCases, id: \.self) { quality in
                    Text(quality.label).tag(quality)
                }
            }
            Text("About \(ByteCountFormatter.string(fromByteCount: binding.wrappedValue.estimatedBytes, countStyle: .file)) · \(binding.wrappedValue.detailsText)")
                .font(.caption)
                .foregroundStyle(.secondary)
        }

        HStack {
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Spacer()
            if needsCaptionReview && reviewedMix == nil {
                Button(highlightID == nil ? "Export Step Without Captions…" : "Export Highlight Without Captions…") {
                    export(omittingCaptions: true)
                }
                .accessibilityHint("Leaves captions out of this movie only")
                .disabled(highlightID != nil && !canExportHighlight(in: step))
            } else {
                Button(highlightID == nil ? "Export Step…" : "Export Highlight…") { export(omittingCaptions: false) }
                    .keyboardShortcut(.defaultAction)
                    .disabled(highlightID != nil && !canExportHighlight(in: step))
            }
        }
        .disabled(viewModel.isExporting)
    }

    private func highlightControls(_ step: StudioSegmentStep) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Picker("Highlight", selection: $highlightID) {
                Text("Whole Step / New Highlight").tag(String?.none)
                ForEach(highlights) { highlight in
                    let needsReview = StudioSegmentExport.highlightRange(step, highlight: highlight) == nil
                    Text(needsReview ? "\(highlight.name) — Needs review" : highlight.name)
                        .tag(Optional(highlight.id))
                }
            }
            if selectedHighlight != nil && savedRange(in: step) == nil {
                Label("Needs review. This take or a boundary changed. Mark new bounds and save before exporting.",
                      systemImage: "exclamationmark.triangle")
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Text("Pause or scrub the preview, then mark In and Out. Highlights do not trim the step.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            TextField("Highlight Name", text: $highlightName)
            HStack {
                Button("Mark In") { markBoundary(isStart: true, step: step) }
                    .disabled(playback == nil)
                Text(highlightIn.map(StudioPlanChapters.formatTime) ?? "Not set")
                    .font(.caption.monospacedDigit())
                    .accessibilityLabel("In: \(highlightIn.map(StudioPlanChapters.formatTime) ?? "Not set")")
                Spacer(minLength: 4)
                Button("Mark Out") { markBoundary(isStart: false, step: step) }
                    .disabled(playback == nil)
                Text(highlightOut.map(StudioPlanChapters.formatTime) ?? "Not set")
                    .font(.caption.monospacedDigit())
                    .accessibilityLabel("Out: \(highlightOut.map(StudioPlanChapters.formatTime) ?? "Not set")")
            }
            HStack {
                Button("Play Range", systemImage: "play.fill") { playHighlight() }
                    .disabled(draftRange == nil || playback == nil)
                Spacer()
                if let selectedHighlight {
                    Button("Remove", role: .destructive) {
                        if viewModel.removeHighlight(selectedHighlight.id, from: segmentID) {
                            highlightID = nil
                        }
                    }
                }
                Button("Save Highlight") {
                    guard let draftRange else { return }
                    let id = highlightID ?? "highlight-" + UUID().uuidString.lowercased()
                    if viewModel.saveHighlight(for: step, narrationIDs: narrationIDs,
                                               id: id, name: highlightName, range: draftRange) {
                        // Reselect even on a same-ID adjustment; load the resolved, saved anchors.
                        highlightID = id
                        loadHighlight(viewModel.segmentStep(segmentID, narrationIDs: narrationIDs))
                    }
                }
                .disabled(draftRange == nil || highlightName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                          || canExportHighlight(in: step) || !viewModel.canEditPlan)
            }
        }
    }

    private func loadHighlight(_ step: StudioSegmentStep?) {
        if highlightID != nil && selectedHighlight == nil { highlightID = nil }
        let range = step.flatMap { savedRange(in: $0) }
        highlightName = selectedHighlight?.name ?? ""
        highlightIn = range?.lowerBound
        highlightOut = range?.upperBound
        reviewedMix = nil
        reviewNote = nil
        playback?.player.pause()
        playback?.player.currentItem?.forwardPlaybackEndTime = .invalid
    }

    private func markBoundary(isStart: Bool, step: StudioSegmentStep) {
        guard let player = playback?.player, player.currentTime().seconds.isFinite else { return }
        player.pause()
        player.currentItem?.forwardPlaybackEndTime = .invalid
        let time = min(step.duration, max(0, player.currentTime().seconds))
        if isStart { highlightIn = time } else { highlightOut = time }
        reviewedMix = nil
    }

    private func playHighlight() {
        guard let draftRange, let player = playback?.player else { return }
        let start = CMTime(seconds: draftRange.lowerBound, preferredTimescale: 600_000)
        let end = CMTime(seconds: draftRange.upperBound, preferredTimescale: 600_000)
        player.pause()
        player.currentItem?.forwardPlaybackEndTime = end
        Task { @MainActor in
            if await player.seek(to: start, toleranceBefore: .zero, toleranceAfter: .zero),
               playback?.player === player, player.currentItem?.forwardPlaybackEndTime == end {
                player.play()
            }
        }
    }

    private func rebuild() {
        guard let built = viewModel.segmentStep(segmentID, narrationIDs: narrationIDs) else {
            previewTask?.cancel()
            playback?.player.pause()
            playback = nil
            step = nil
            return
        }
        step = built
        if options == nil { options = viewModel.makeSegmentExportOptions(for: built) }
        var shown = narrationIDs
        if let previewNarrationID { shown.insert(previewNarrationID) }
        let previewStep = viewModel.segmentStep(segmentID, narrationIDs: shown) ?? built
        refreshPreview(previewStep, then: nil)
    }

    /// Each request builds a player of its own, and only the latest one to finish is shown.
    private func refreshPreview(_ previewStep: StudioSegmentStep, then action: (() -> Void)?) {
        previewTask?.cancel()
        previewGeneration += 1
        let generation = previewGeneration
        playback?.player.pause()
        playback = nil
        previewError = nil
        previewTask = Task { @MainActor in
            do {
                guard let created = viewModel.makeSegmentPlayback(for: previewStep) else { return }
                try await created.makePlayerItem()
                guard !Task.isCancelled, generation == previewGeneration else { return }
                playback = created
                previewError = nil
                action?()
            } catch {
                guard !Task.isCancelled, generation == previewGeneration else { return }
                playback?.player.pause()
                playback = nil
                previewError = "The step can’t be previewed: \(error.localizedDescription)"
            }
        }
    }

    private func preview(_ clip: StudioAudioClip, in step: StudioSegmentStep) {
        previewNarrationID = narrationIDs.contains(clip.id) ? nil : clip.id
        var shown = narrationIDs
        shown.insert(clip.id)
        guard let previewStep = viewModel.segmentStep(segmentID, narrationIDs: shown) else { return }
        let start = max(0, clip.projectStart - step.origin)
        refreshPreview(previewStep) {
            guard let player = playback?.player else { return }
            player.seek(to: CMTime(seconds: start, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
            player.play()
        }
    }

    private func markReviewed(_ isOn: Bool, step: StudioSegmentStep) {
        guard isOn else {
            reviewedMix = nil
            return
        }
        // The confirmation must describe the mix just played. After a narration-only preview,
        // go back to the chosen mix and ask again once it has been heard.
        if previewNarrationID != nil {
            previewNarrationID = nil
            reviewNote = "Play the step with the narration you chose, then mark the captions reviewed."
            refreshPreview(step, then: nil)
            return
        }
        reviewNote = nil
        reviewedMix = try? StudioFinishedCaptionTrack.fingerprint(step.project)
    }

    private func export(omittingCaptions: Bool) {
        guard let options else { return }
        playback?.player.pause()
        viewModel.exportSegment(
            segmentID,
            narrationIDs: narrationIDs,
            options: options,
            reviewedMix: omittingCaptions ? nil : reviewedMix,
            omittingCaptions: omittingCaptions,
            highlight: selectedHighlight
        )
    }
}

private struct StudioChapterReviewPopover: View {
    private struct Draft: Identifiable {
        let chapter: StudioPlanChapter
        let number: Int
        var title: String
        var included = true
        var id: String { chapter.id }
    }

    @ObservedObject var viewModel: StudioViewModel
    @Environment(\.dismiss) private var dismiss
    @State private var review: StudioPlanChapters?
    @State private var draft: [Draft] = []
    @State private var status: String?

    var body: some View {
        let rows = draft.map { (chapter: $0.chapter, title: $0.title, included: $0.included) }
        let preview = StudioPlanChapters.preview(rows)
        VStack(alignment: .leading, spacing: 12) {
            Text("Review chapters").font(.headline).accessibilityAddTraits(.isHeader)
            Text("Review and copy timestamps and public titles. Chapters are not embedded in the video.")
                .foregroundStyle(.secondary)
            if review == nil {
                Text("Chapter times are unavailable. Reopen the project and try again.")
            } else if draft.isEmpty {
                Text("Include a recorded step to review chapters.")
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach($draft) { $row in
                            HStack {
                                Button(row.chapter.timeText) {
                                    if let review, viewModel.jumpToChapter(row.chapter, in: review) { return }
                                    status = "Could not jump to that chapter."
                                }
                                .monospacedDigit()
                                .accessibilityLabel("Jump to chapter \(row.number) at \(row.chapter.timeText)")
                                TextField("Public title", text: $row.title)
                                    .accessibilityLabel("Public title for chapter \(row.number)")
                                    .onChange(of: row.title) { status = nil }
                                Toggle("Include in copy", isOn: $row.included)
                                    .toggleStyle(.checkbox)
                                    .accessibilityLabel("Include chapter \(row.number) in copy")
                                    .onChange(of: row.included) { status = nil }
                            }
                        }
                    }
                    .padding(3)
                }
                .frame(height: min(220, CGFloat(draft.count) * 32 + 6))
                Text("Clipboard preview").font(.subheadline).accessibilityAddTraits(.isHeader)
                ScrollView {
                    Text(verbatim: preview.text)
                        .monospaced()
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(height: 76)
                if let message = preview.message { Text(message).foregroundStyle(.secondary) }
            }
            if let status { Text(status) }
            HStack {
                Button("Close") { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Spacer()
                Button("Copy chapters") {
                    if let review { status = viewModel.copyChapters(rows, in: review) }
                }
                .disabled(preview.message != nil || !viewModel.isEditable || review != viewModel.chapterReview)
            }
        }
        .padding(16)
        .frame(width: 440)
        .onAppear { reload(viewModel.chapterReview) }
        .onChange(of: viewModel.chapterReview) { _, updated in
            reload(updated)
            status = "The cut or plan changed. Review the refreshed chapters before copying."
        }
    }

    private func reload(_ updated: StudioPlanChapters?) {
        review = updated
        draft = (updated?.rows ?? []).enumerated().map {
            Draft(chapter: $0.element, number: $0.offset + 1, title: $0.element.suggestedTitle)
        }
    }
}

// MARK: - Segment details

private struct StudioPlanSegmentDetail: View {
    @ObservedObject var viewModel: StudioViewModel
    let segment: StudioPlanSegment
    @State private var showsMore: Bool

    private static let layouts: [StudioLayout] = [.screen, .bubble, .sideBySide, .camera]

    init(viewModel: StudioViewModel, segment: StudioPlanSegment) {
        _viewModel = ObservedObject(wrappedValue: viewModel)
        self.segment = segment
        _showsMore = State(initialValue: segment.script != nil || segment.capture != nil
            || segment.recording != nil || segment.layout != nil)
    }

    private var captureMode: StudioCaptureMode { segment.capture?.mode ?? .ask }

    var body: some View {
        let number = viewModel.segmentNumber(segment.id) ?? 1
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text("Segment \(number) of \(viewModel.planSegments.count)")
                    .font(.subheadline.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                Text(StudioPlanText.detail(segment))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            controls
            if !segment.takes.isEmpty {
                takePicker
            }
            if !segment.highlights.isEmpty, let step = viewModel.segmentStep(segment.id, narrationIDs: []),
               segment.highlights.contains(where: { StudioSegmentExport.highlightRange(step, highlight: $0) == nil }) {
                Button("Review Highlights", systemImage: "exclamationmark.triangle") {
                    viewModel.beginSegmentExport(segment.id)
                }
                .help("One or more highlights need new bounds before export")
                .disabled(!viewModel.canExportSegment(segment.id))
            }
            labeled("Title") {
                StudioPlanTextBox(
                    label: "Title", prompt: StudioPlanTemplate.untitledSegment, value: segment.title,
                    limit: StudioPlanTemplate.maxTitleLength,
                    onType: { text in viewModel.typeSegmentDetails(segment.id) { $0.title = text } },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
            labeled("Notes") {
                StudioPlanTextBox(
                    label: "Notes", prompt: "What to show or say", value: segment.notes ?? "",
                    limit: StudioPlanTemplate.maxNotesLength, isMultiline: true, height: 60,
                    onType: { text in viewModel.typeSegmentDetails(segment.id) { $0.notes = text } },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
            DisclosureGroup("Script, capture and layout", isExpanded: $showsMore) {
                VStack(alignment: .leading, spacing: 10) {
                    labeled("Script") {
                        StudioPlanTextBox(
                            label: "Script", prompt: "Words to read while recording", value: segment.script ?? "",
                            limit: StudioPlanTemplate.maxScriptLength, isMultiline: true, height: 100,
                            onType: { text in viewModel.typeSegmentDetails(segment.id) { $0.script = text } },
                            onCommit: { viewModel.commitSegmentText() }
                        )
                    }
                    captureSection
                    recordingSection
                    Picker("Layout", selection: Binding<StudioLayout?>(
                        get: { segment.layout },
                        set: { layout in viewModel.changeSegment(segment.id) { $0.layout = layout } }
                    )) {
                        Text("Project Default").tag(StudioLayout?.none)
                        ForEach(Self.layouts, id: \.self) { layout in
                            Text(StudioEditorModel.layoutName(layout)).tag(StudioLayout?.some(layout))
                        }
                    }
                    .pickerStyle(.menu)
                }
                .padding(.top, 6)
            }
        }
        .padding(12)
        .disabled(!viewModel.canEditPlan)
        .onDisappear { viewModel.commitSegmentText() }
    }

    private var controls: some View {
        HStack(spacing: 6) {
            Button(
                StudioPlanText.isRecordAgain(segment) ? "Record Again" : "Record",
                systemImage: "record.circle"
            ) {
                viewModel.recordSegment(segment.id)
            }
            .accessibilityLabel(StudioPlanText.isRecordAgain(segment) ? "Record this segment again" : "Record this segment")
            .disabled(!viewModel.canAssemble)
            Menu {
                Button("From Files…") { viewModel.importIntoSegment(segment.id, from: .file) }
                Button("From Clips Library…") { viewModel.importIntoSegment(segment.id, from: .library) }
            } label: {
                Label("Import", systemImage: "square.and.arrow.down")
            }
            .fixedSize()
            .accessibilityLabel("Import a take")
            .disabled(!viewModel.canAssemble)
            Spacer(minLength: 0)
            Button {
                viewModel.focusNextOpenSegment()
            } label: {
                Image(systemName: "arrow.down.to.line")
            }
            .buttonStyle(.borderless)
            .help("Next segment to record")
            .accessibilityLabel("Next segment to record")
            .disabled(!viewModel.hasOpenSegment)
            Menu {
                StudioPlanSegmentActions(viewModel: viewModel, segment: segment)
            } label: {
                Image(systemName: "ellipsis.circle")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
            .help("More segment actions")
            .accessibilityLabel("More segment actions")
        }
        .controlSize(.small)
    }

    private var takePicker: some View {
        Picker("Take", selection: Binding(
            get: { segment.activeTakeId ?? "" },
            set: { id in
                if !id.isEmpty, id != segment.activeTakeId { viewModel.selectTake(segment.id, takeID: id) }
            }
        )) {
            if segment.activeTakeId == nil {
                Text("None").tag("")
            }
            ForEach(StudioPlanText.takesNewestFirst(segment)) { take in
                Text("\(take.name) · \(StudioPlanText.takeDetail(take))").tag(take.id)
            }
        }
        .pickerStyle(.menu)
        .help("The take that plays for this segment")
        .accessibilityLabel("Take that plays for this segment")
    }

    @ViewBuilder
    private var captureSection: some View {
        let mode = captureMode
        Picker("Capture", selection: Binding(
            get: { mode },
            set: { new in
                viewModel.changeSegment(segment.id) { details in
                    if details.capture != nil {
                        details.capture?.mode = new
                    } else if new != .ask {
                        details.capture = StudioPlanCapture(mode: new)
                    }
                    if new == .camera {
                        // A camera segment has no screen target to keep.
                        details.capture?.display = nil
                        details.capture?.window = nil
                        details.capture?.region = nil
                    }
                }
            }
        )) {
            Text("Ask When Recording").tag(StudioCaptureMode.ask)
            Text("Screen").tag(StudioCaptureMode.screen)
            Text("Window").tag(StudioCaptureMode.window)
            Text("Camera only").tag(StudioCaptureMode.camera)
            if mode == .region {
                Text("Region").tag(StudioCaptureMode.region)
            }
        }
        .pickerStyle(.menu)
        .help("What a recording for this segment captures")
        if mode == .screen || mode == .region {
            labeled("Display") {
                StudioPlanTextBox(
                    label: "Display name", prompt: "Any display", value: segment.capture?.display?.name ?? "",
                    limit: StudioPlanTemplate.maxDeviceLength,
                    onType: { text in
                        viewModel.typeSegmentDetails(segment.id) { details in
                            var capture = details.capture ?? StudioPlanCapture(mode: mode)
                            var display = capture.display ?? StudioPlanDisplay()
                            display.name = text
                            capture.display = display
                            details.capture = capture
                        }
                    },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
        }
        if mode == .region, let region = segment.capture?.region {
            Text(Self.regionText(region))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private var recordingSection: some View {
        let recording = segment.recording
        overridePicker("Microphone", value: recording?.microphone) { $0.microphone = $1 }
        if recording?.microphone != false {
            labeled("Microphone name") {
                StudioPlanTextBox(
                    label: "Microphone name", prompt: "As in Settings", value: recording?.microphoneDevice ?? "",
                    limit: StudioPlanTemplate.maxDeviceLength,
                    onType: { text in typeRecording { $0.microphoneDevice = text } },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
        }
        overridePicker("System Audio", value: recording?.systemAudio) { $0.systemAudio = $1 }
        overridePicker("Camera", value: recording?.camera) { $0.camera = $1 }
        if recording?.camera != false {
            labeled("Camera name") {
                StudioPlanTextBox(
                    label: "Camera name", prompt: "As in Settings", value: recording?.cameraDevice ?? "",
                    limit: StudioPlanTemplate.maxDeviceLength,
                    onType: { text in typeRecording { $0.cameraDevice = text } },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
        }
    }

    private func overridePicker(
        _ title: String,
        value: Bool?,
        _ apply: @escaping (inout StudioPlanRecording, Bool?) -> Void
    ) -> some View {
        Picker(title, selection: Binding<Bool?>(
            get: { value },
            set: { new in
                viewModel.changeSegment(segment.id) { details in
                    var recording = details.recording ?? StudioPlanRecording()
                    apply(&recording, new)
                    details.recording = recording.isEmpty && recording.extra.isEmpty ? nil : recording
                }
            }
        )) {
            Text("As in Settings").tag(Bool?.none)
            Text("On").tag(Bool?.some(true))
            Text("Off").tag(Bool?.some(false))
        }
        .pickerStyle(.menu)
        .help("For this segment only. Settings stay as they are.")
    }

    private func typeRecording(_ change: @escaping (inout StudioPlanRecording) -> Void) {
        viewModel.typeSegmentDetails(segment.id) { details in
            var recording = details.recording ?? StudioPlanRecording()
            change(&recording)
            details.recording = recording
        }
    }

    private func labeled<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(title)
                .font(.caption)
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            content()
        }
    }

    private static func regionText(_ region: StudioPlanRegion) -> String {
        let percent: (Double) -> String = { "\(Int(($0 * 100).rounded()))%" }
        return "Region from \(percent(region.x)) across and \(percent(region.y)) down, "
            + "\(percent(region.width)) wide and \(percent(region.height)) high"
    }
}

/// A box for a segment's text. What is typed is kept as it is typed and goes into the project, as
/// one undo step, when the box is left; a change from elsewhere shows unless it is only spacing.
private struct StudioPlanTextBox: View {
    let label: String
    let prompt: String
    let value: String
    let limit: Int
    let isMultiline: Bool
    let height: CGFloat
    let onType: (String) -> Void
    let onCommit: () -> Void

    @State private var draft: String
    @State private var lastSynced: String
    @State private var isTyped = false
    @FocusState private var isFocused: Bool

    init(
        label: String,
        prompt: String,
        value: String,
        limit: Int,
        isMultiline: Bool = false,
        height: CGFloat = 60,
        onType: @escaping (String) -> Void,
        onCommit: @escaping () -> Void
    ) {
        self.label = label
        self.prompt = prompt
        self.value = value
        self.limit = limit
        self.isMultiline = isMultiline
        self.height = height
        self.onType = onType
        self.onCommit = onCommit
        _draft = State(initialValue: value)
        _lastSynced = State(initialValue: value)
    }

    var body: some View {
        Group {
            if isMultiline {
                editor
            } else {
                field
            }
        }
        .focused($isFocused)
        .onChange(of: draft) { _, new in
            if new == lastSynced && !isTyped { return }
            let allowed = max(limit, StudioPlanTemplate.length(lastSynced))
            if StudioPlanTemplate.length(new) > allowed {
                draft = String(new.prefix(allowed))
                return
            }
            isTyped = true
            onType(new)
        }
        .onChange(of: value) { _, new in
            lastSynced = new
            if isFocused && Self.trimmed(new) == Self.trimmed(draft) { return }
            isTyped = false
            draft = new
        }
        .onChange(of: isFocused) { _, focused in
            if !focused { onCommit() }
        }
    }

    private var field: some View {
        TextField(label, text: $draft, prompt: Text(prompt))
            .textFieldStyle(.roundedBorder)
            .labelsHidden()
            .onSubmit(onCommit)
    }

    private var editor: some View {
        TextEditor(text: $draft)
            .font(.body)
            .scrollContentBackground(.hidden)
            .padding(4)
            .frame(height: height)
            .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 5))
            .overlay(RoundedRectangle(cornerRadius: 5).stroke(Color(nsColor: .separatorColor)))
            .overlay(alignment: .topLeading) {
                if draft.isEmpty {
                    Text(prompt)
                        .foregroundStyle(.tertiary)
                        .padding(.horizontal, 9)
                        .padding(.vertical, 4)
                        .allowsHitTesting(false)
                        .accessibilityHidden(true)
                }
            }
            .accessibilityLabel(label)
    }

    private static func trimmed(_ text: String) -> String {
        text.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

// MARK: - Save as template

private struct StudioPlanSaveTemplateSheet: View {
    @ObservedObject var templates: StudioPlanTemplatesModel
    let plan: StudioPlan?
    @Environment(\.dismiss) private var dismiss
    @State private var name: String
    @State private var description = ""
    @State private var failure: String?
    @State private var isSaving = false

    init(templates: StudioPlanTemplatesModel, plan: StudioPlan?, suggestedName: String) {
        _templates = ObservedObject(wrappedValue: templates)
        self.plan = plan
        _name = State(initialValue: suggestedName)
    }

    private var nameProblem: String? { StudioPlanTemplateStore.nameProblem(name) }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Save Plan as Template")
                .font(.headline)
                .accessibilityAddTraits(.isHeader)
            Text("Keeps the segments with their notes, scripts, capture and layout, without any recordings.")
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Form {
                TextField("Name", text: $name)
                TextField("Description", text: $description, prompt: Text("Optional"))
            }
            if let problem = failure ?? (name.isEmpty ? nil : nameProblem) {
                Text(problem)
                    .font(.callout)
                    .foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button("Save") { save() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(isSaving || nameProblem != nil)
            }
        }
        .padding(20)
        .frame(width: 380)
        .onChange(of: name) { _, _ in failure = nil }
    }

    private func save() {
        isSaving = true
        failure = nil
        Task {
            let outcome = await templates.save(name: name, description: description, plan: plan)
            isSaving = false
            switch outcome {
            case .done: dismiss()
            case .failed(let message): failure = message
            case .exists: break
            }
        }
    }
}

// MARK: - Plan-only canvas

/// What a plan with nothing recorded shows in place of the preview and the timeline.
struct StudioPlanOnlyCanvas: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var isDropping = false

    var body: some View {
        let target = viewModel.planTargetSegment
        let number = target.flatMap { viewModel.segmentNumber($0.id) }
        let hasSegments = !viewModel.planSegments.isEmpty
        VStack(spacing: 14) {
            Image(systemName: "list.bullet.rectangle")
                .font(.system(size: 40))
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            Text(StudioPlanText.canvasHeading(number: number, hasSegments: hasSegments))
                .font(.title2.weight(.semibold))
                .accessibilityAddTraits(.isHeader)
            Text(StudioPlanText.canvasMessage(target: target, hasSegments: hasSegments))
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 420)
            if let target, let number {
                HStack(spacing: 10) {
                    Button("Record Segment \(number)…", systemImage: "record.circle") {
                        viewModel.recordSegment(target.id)
                    }
                    .keyboardShortcut(.defaultAction)
                    Menu("Import") {
                        Button("Video File…", systemImage: "film") { viewModel.importIntoSegment(target.id, from: .file) }
                        Button("From Clips Library…", systemImage: "photo.on.rectangle") {
                            viewModel.importIntoSegment(target.id, from: .library)
                        }
                    }
                    .fixedSize()
                    .accessibilityLabel("Import a video for Segment \(number)")
                }
                .disabled(!viewModel.canAssemble)
                Text("Nothing is recorded yet, so there is nothing to preview or export.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            } else {
                Button("Add Segment", systemImage: "plus") { viewModel.addSegment() }
                    .disabled(!viewModel.canEditPlan || viewModel.planSegments.count >= StudioPlanTemplate.maxSegments)
            }
        }
        .padding(32)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .underPageBackgroundColor))
        .overlay {
            if isDropping, let number {
                Label("Use as Segment \(number)", systemImage: "plus")
                    .padding(10)
                    .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 6))
                    .allowsHitTesting(false)
            }
        }
        .onDrop(of: [.fileURL], isTargeted: $isDropping) { providers in
            guard viewModel.canAssemble, let segmentID = viewModel.planTargetSegment?.id else { return false }
            return StudioClipDrop.receiveFiles(providers) { viewModel.importIntoSegment(segmentID, from: .dropped($0)) }
        }
    }
}
