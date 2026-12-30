import AVKit
import AppKit
import SwiftUI
import UniformTypeIdentifiers

/// The words the plan shows and says, so the sidebar, the canvas and VoiceOver agree.
enum StudioPlanText {
    static func title(_ segment: StudioPlanSegment) -> String {
        segment.title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            ? L10n.text("PlanUIUntitled") : segment.title
    }

    static func summary(_ segments: [StudioPlanSegment]) -> String {
        guard !segments.isEmpty else { return L10n.text("PlanUIEmpty") }
        let open = segments.filter { $0.status == .notRecorded }.count
        let total = L10n.count("StudioSegments", segments.count)
        return open == 0 ? L10n.format("PlanUIComplete", total) : L10n.format("PlanUIRemaining", total, open)
    }

    static func status(_ status: StudioSegmentStatus) -> String {
        switch status {
        case .notRecorded: return L10n.text("PlanUIToRecord")
        case .recorded: return L10n.text("PlanUIRecorded")
        case .skipped: return L10n.text("PlanUISkipped")
        case .excluded: return L10n.text("PlanUIExcluded")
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
        switch value {
        case 0: return L10n.text("PlanUINoTakes")
        default: return L10n.count("PlanUITakes", value)
        }
    }

    static func detail(_ segment: StudioPlanSegment) -> String {
        "\(status(segment.status)) · \(takes(segment.takes.count))"
    }

    static func rowLabel(_ segment: StudioPlanSegment, number: Int, total: Int) -> String {
        L10n.format("PlanUIRow", number, total, title(segment),
                    status(segment.status).lowercased(with: L10n.locale), takes(segment.takes.count).lowercased(with: L10n.locale))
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
        return take.origin == .recorded ? L10n.format("PlanUIRecordedAt", when) : L10n.format("PlanUIImportedAt", when)
    }

    static func takeLabel(_ take: StudioPlanTake, isActive: Bool) -> String {
        let detail = takeDetail(take)
        return isActive ? L10n.format("PlanUIPlaying", take.name, detail) : L10n.format("PlanUITakeName", take.name, detail)
    }

    static func inclusionMessage(_ inclusion: StudioSegmentInclusion, status: StudioSegmentStatus?) -> String {
        switch inclusion {
        case .skip: return L10n.text("PlanUISkippedMessage")
        case .exclude: return L10n.text("PlanUIExcludedMessage")
        case .include:
            return status == .recorded ? L10n.text("PlanUIIncluded") : L10n.text("PlanUIIncludedPending")
        }
    }

    static func canvasHeading(number: Int?, hasSegments: Bool) -> String {
        if let number { return L10n.format("PlanUIRecordOrImport", number) }
        return hasSegments ? L10n.text("PlanUINothingLeft") : L10n.text("PlanUIAddToStart")
    }

    static func canvasMessage(target: StudioPlanSegment?, hasSegments: Bool) -> String {
        if let target { return title(target) }
        return hasSegments
            ? L10n.text("PlanUIAllSkipped")
            : L10n.text("PlanUIAddInstructions")
    }

    static func chapterMessage(_ message: String, exporting: Bool) -> String {
        switch message {
        case "Replace blank or file-like titles, or leave them out.":
            return L10n.text("PlanUIBlankTitles")
        case "Some times display the same. Combine the titles and leave out one of those labels.":
            return L10n.text("PlanUIDuplicateTimes")
        case "Include at least one label to copy.":
            return exporting ? L10n.text("PlanUIIncludeExport") : L10n.text("PlanUIIncludeCopy")
        default: return message
        }
    }

    static func templateMessage(_ message: String) -> String {
        switch message {
        case "Give the template a name with at least one letter or number.":
            return L10n.text("PlanUIValidName")
        case "A template name can be at most \(StudioPlanTemplate.maxNameLength) characters.":
            return L10n.format("PlanUINameLimit", StudioPlanTemplate.maxNameLength)
        case "A template description can be at most \(StudioPlanTemplate.maxDescriptionLength) characters.":
            return L10n.format("PlanUIDescriptionLimit", StudioPlanTemplate.maxDescriptionLength)
        default: return message
        }
    }

    static func layout(_ layout: StudioLayout) -> String {
        switch layout {
        case .screen: return L10n.text("PlanUIScreenOnly")
        case .bubble: return L10n.text("PlanUIBubble")
        case .sideBySide: return L10n.text("PlanUISideBySide")
        case .camera: return L10n.text("PlanUICameraOnly")
        }
    }

    static func quality(_ quality: StudioExportQuality) -> String {
        switch quality {
        case .best: return L10n.text("PlanUIBest")
        case .high: return L10n.text("PlanUIHigh")
        case .standard: return L10n.text("PlanUIStandard")
        case .small: return L10n.text("PlanUISmallFile")
        }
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
                        hidden ? L10n.text("PlanUIHiddenNotice") : L10n.text("PlanUIRestored"),
                        id: info.id)
                } catch {
                    return StudioPlanTemplateOutcome.failed(L10n.format("PlanUIVisibilityError", error.studioDisplayMessage))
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
                self.report(.failed(L10n.format("PlanUIReadError", error.studioDisplayMessage)))
            }
        }
    }

    /// Saves the plan as a template of the user's own, asking first before replacing one of the same name.
    func save(name: String, description: String, plan: StudioPlan?) async -> StudioPlanTemplateOutcome {
        let trimmed = description.trimmingCharacters(in: .whitespacesAndNewlines)
        let detail: String? = trimmed.isEmpty ? nil : trimmed
        var outcome = await run { $0.saveAsTemplate(plan, name: name, description: detail, replace: false) }
        if case .exists(let question) = outcome {
            guard confirm(question, button: L10n.text("StudioReplace")) else { return outcome }
            outcome = await run { $0.saveAsTemplate(plan, name: name, description: detail, replace: true) }
        }
        report(outcome)
        return outcome
    }

    func importFile() {
        let panel = NSOpenPanel()
        panel.title = L10n.text("StudioImportTitle")
        panel.message = L10n.text("PlanUIChooseTemplate")
        panel.prompt = L10n.text("StudioImport")
        panel.allowedContentTypes = [.json]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task { [weak self] in await self?.importTemplate(url, replace: false) }
    }

    private func importTemplate(_ url: URL, replace: Bool) async {
        let outcome = await run { $0.importTemplateFile(url, replace: replace) }
        if case .exists(let question) = outcome {
            if confirm(question, button: L10n.text("StudioReplace")) { await importTemplate(url, replace: true) }
            return
        }
        report(outcome)
    }

    /// Writes the plan as a template file, named after the file the user chooses.
    func exportPlan(_ plan: StudioPlan?, clipName: String) {
        let stem = StudioPlanTemplateStore.keptStem(clipName)
        let fallback = stem.isEmpty ? "Plan" : stem
        guard let url = chooseExportFile(title: L10n.text("PlanUIExportPlan"), stem: fallback) else { return }
        Task { [weak self] in
            guard let self else { return }
            let outcome = await self.run { _ in StudioPlanTemplateStore.exportPlan(plan, to: url, fallbackName: fallback) }
            self.report(outcome)
        }
    }

    func exportTemplate(_ info: StudioPlanTemplateInfo) {
        guard let url = chooseExportFile(title: L10n.text("PlanUIExportTemplate"), stem: StudioPlanTemplateStore.fileStem(info.name)) else {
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
            L10n.format("PlanUIDeleteTemplateQuestion", info.name),
            informative: L10n.text("PlanUIDeleteTemplateWarning"),
            button: L10n.text("PlanUIDeleteTemplate"),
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
        alert.messageText = L10n.format("PlanUIRenameTemplate", info.name)
        alert.informativeText = L10n.text("PlanUIKeepSegments")
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
        field.stringValue = info.name
        field.setAccessibilityLabel(L10n.text("PlanUITemplateName"))
        alert.accessoryView = field
        alert.addButton(withTitle: L10n.text("PlanUIRename"))
        alert.addButton(withTitle: L10n.text("StudioCancel"))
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
        let notice = StudioPlanText.templateMessage(outcome.message)
        message = notice
        var isFailure = false
        if case .failed = outcome { isFailure = true }
        AccessibilityAnnouncementService.shared.announce(notice, priority: isFailure ? .high : .medium)
    }

    private func confirm(_ message: String, informative: String? = nil, button: String, destructive: Bool = false) -> Bool {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = message
        if let informative { alert.informativeText = informative }
        alert.addButton(withTitle: L10n.text("StudioCancel"))
        let action = alert.addButton(withTitle: button)
        action.hasDestructiveAction = destructive
        return alert.runModal() == .alertSecondButtonReturn
    }

    private func chooseExportFile(title: String, stem: String) -> URL? {
        let panel = NSSavePanel()
        panel.title = title
        panel.prompt = L10n.text("StudioExport")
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
            .help(L10n.text("PlanUIDragWidth"))
            .accessibilityElement()
            .accessibilityLabel(L10n.text("PlanUIResize"))
            .accessibilityValue(L10n.format("PlanUIPoints", Int(shownWidth)))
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
                    Text(L10n.text("PlanUIEmptyHint"))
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
                        Text(L10n.text("PlanUISelectHint"))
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
        .accessibilityLabel(L10n.text("StudioPlan"))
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
                Text(L10n.text("StudioPlan"))
                    .font(.headline)
                    .accessibilityAddTraits(.isHeader)
                Spacer(minLength: 4)
                Button(L10n.text("PlanUIChapters"), systemImage: "list.bullet.rectangle") {
                    viewModel.beginChapterReview()
                    isReviewingChapters = true
                }
                .buttonStyle(.borderless)
                .help(L10n.text("PlanUIChaptersHelp"))
                .accessibilityLabel(L10n.text("StudioLabelReviewChapters"))
                .accessibilityHint(L10n.text("PlanUIChaptersHint"))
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
                .help(L10n.text("StudioLabelAddSegment"))
                .accessibilityLabel(L10n.text("StudioLabelAddSegment"))
                .disabled(!viewModel.canEditPlan || segments.count >= StudioPlanTemplate.maxSegments)
                templatesMenu
            }
            Text(StudioPlanText.summary(segments))
                .font(.caption)
                .foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)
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
            .accessibilityLabel(L10n.text("StudioLabelDismiss"))
        }
        .padding(.horizontal, 12)
        .padding(.bottom, 8)
    }

    private var templatesMenu: some View {
        Menu {
            Menu(L10n.text("PlanUIAddFromTemplate")) {
                Section(L10n.text("PlanUIBuiltIn")) {
                    templateButtons(templates.builtIns)
                }
                Section(L10n.text("PlanUIYourTemplates")) {
                    templateButtons(templates.localTemplates)
                }
            }
            .disabled(!viewModel.canEditPlan)
            Divider()
            Button(L10n.text("PlanUISaveTemplateMenu")) { isSavingTemplate = true }
                .disabled(viewModel.planSegments.isEmpty)
            Button(L10n.text("PlanUIExportFile")) { templates.exportPlan(viewModel.plan, clipName: viewModel.clipName) }
                .disabled(viewModel.planSegments.isEmpty)
            Button(L10n.text("StudioImportFile")) { templates.importFile() }
            Divider()
            Menu(L10n.text("PlanUIManageTemplates")) {
                ForEach(templates.templates) { info in
                    Menu(info.isHidden ? L10n.format("PlanUIHiddenName", info.displayName) : info.isBuiltIn ? L10n.format("PlanUIBuiltInName", info.displayName) : info.displayName) {
                        Button(L10n.text("StudioLabelDuplicate")) { templates.duplicate(info) }
                            .disabled(info.error != nil)
                        Button(L10n.text("StudioLabelExport")) { templates.exportTemplate(info) }
                            .disabled(info.error != nil)
                        if info.isBuiltIn {
                            Button(info.isHidden ? L10n.text("PlanUIRestore") : L10n.text("PlanUIHide")) {
                                templates.setHidden(info, hidden: !info.isHidden)
                            }
                        } else {
                            Button(L10n.text("StudioLabelRename")) { templates.rename(info) }
                                .disabled(info.error != nil)
                            Button(L10n.text("StudioLabelDeleteMore"), role: .destructive) { templates.delete(info) }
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
        .help(L10n.text("StudioTemplates"))
        .accessibilityLabel(L10n.text("StudioTemplates"))
    }

    @ViewBuilder
    private func templateButtons(_ list: [StudioPlanTemplateInfo]) -> some View {
        if list.isEmpty {
            Text(L10n.text("PlanUINoTemplates"))
        } else {
            ForEach(list) { info in
                if info.error != nil {
                    Button(L10n.format("PlanUIUnreadableName", info.displayName)) {}
                        .disabled(true)
                } else {
                    Button("\(info.displayName) — \(L10n.count("StudioSegments", info.segmentCount))") {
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
        .accessibilityLabel(L10n.text("PlanUISegments"))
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
                Text(StudioPlanText.title(segment))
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
            Button(StudioPlanText.isRecordAgain(segment) ? L10n.text("PlanUIRecordAgainMenu") : L10n.text("PlanUIRecordMenu")) {
                viewModel.recordSegment(segment.id)
            }
            .disabled(!viewModel.canAssemble)
            Button(L10n.text("PlanUIImportVideo")) { viewModel.importIntoSegment(segment.id, from: .file) }
                .disabled(!viewModel.canAssemble)
            Button(L10n.text("PlanUIImportLibrary")) { viewModel.importIntoSegment(segment.id, from: .library) }
                .disabled(!viewModel.canAssemble)
            Divider()
        }
        Button(L10n.text("PlanUIExportStepMenu")) { viewModel.beginSegmentExport(segment.id) }
            .disabled(!viewModel.canExportSegment(segment.id))
            .help(L10n.text("PlanUIExportStepHelp"))
        Menu(L10n.text("StudioLabelHighlights")) {
            Button(L10n.text("PlanUINewHighlight")) { viewModel.addStepHighlight(segment.id) }
                .disabled(!viewModel.canEditPlan || !viewModel.canExportSegment(segment.id))
                .help(L10n.text("PlanUINewHighlightHelp"))
            if !segment.highlights.isEmpty {
                Divider()
                ForEach(viewModel.highlightItems.filter { $0.key.segmentID == segment.id }) { item in
                    Button(item.needsReview ? L10n.format("PlanUIReviewName", item.name) : item.name) {
                        viewModel.selectHighlight(item.key, revealing: true)
                    }
                }
            }
        }
        Divider()
        Group {
            switch segment.status {
            case .skipped:
                Button(L10n.text("StudioLabelInclude")) { viewModel.setSegmentInclusion(segment.id, .include) }
                Button(L10n.text("PlanUILeaveOut")) { viewModel.setSegmentInclusion(segment.id, .exclude) }
            case .excluded:
                Button(L10n.text("StudioLabelInclude")) { viewModel.setSegmentInclusion(segment.id, .include) }
                Button(L10n.text("StudioLabelSkip")) { viewModel.setSegmentInclusion(segment.id, .skip) }
            case .notRecorded, .recorded:
                Button(L10n.text("StudioLabelSkip")) { viewModel.setSegmentInclusion(segment.id, .skip) }
                Button(L10n.text("PlanUILeaveOut")) { viewModel.setSegmentInclusion(segment.id, .exclude) }
            }
            if segment.takes.count > 1 {
                Menu(L10n.text("PlanUIUseTake")) {
                    ForEach(StudioPlanText.takesNewestFirst(segment)) { take in
                        Toggle(take.name, isOn: Binding(
                            get: { segment.activeTakeId == take.id },
                            set: { isOn in if isOn { viewModel.selectTake(segment.id, takeID: take.id) } }
                        ))
                    }
                }
                Menu(L10n.text("PlanUIDeleteTake")) {
                    ForEach(StudioPlanText.takesNewestFirst(segment)) { take in
                        Button("\(take.name)…", role: .destructive) { confirmDelete(take) }
                    }
                }
            } else if let take = segment.takes.first {
                Button(L10n.format("PlanUIDeleteTakeMenu", take.name), role: .destructive) { confirmDelete(take) }
            }
            Divider()
            Button(L10n.text("StudioLabelMoveUp")) { viewModel.moveSegment(segment.id, by: -1) }
                .disabled(!viewModel.canMoveSegment(segment.id, by: -1))
            Button(L10n.text("StudioLabelMoveDown")) { viewModel.moveSegment(segment.id, by: 1) }
                .disabled(!viewModel.canMoveSegment(segment.id, by: 1))
            Divider()
            Button(L10n.text("PlanUIRemoveSegment"), role: .destructive) { viewModel.removeSegment(segment.id) }
        }
        .disabled(!viewModel.canEditPlan)
    }

    private func confirmDelete(_ take: StudioPlanTake) {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = L10n.format("PlanUIDeleteTakeQuestion", take.name)
        alert.informativeText = L10n.text("PlanUIDeleteTakeWarning")
        alert.addButton(withTitle: L10n.text("StudioCancel"))
        alert.addButton(withTitle: L10n.text("PlanUIDeleteTake")).hasDestructiveAction = true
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

    private var highlights: [StudioPlanHighlight] { viewModel.highlights(for: segmentID) }
    private var selectedHighlight: StudioPlanHighlight? { highlights.first { $0.id == highlightID } }

    private func savedRange(in step: StudioSegmentStep) -> Range<Double>? {
        selectedHighlight.flatMap { StudioSegmentExport.highlightRange(step, highlight: $0) }
    }

    /// The whole step, or a highlight of it that still has a place in the current take.
    private func canExportRange(in step: StudioSegmentStep) -> Bool {
        highlightID == nil || savedRange(in: step) != nil
    }

    private var needsCaptionReview: Bool {
        step.map { StudioFinishedCaptionTrack.wouldDrawStale($0.project) } ?? false
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                Text(L10n.text("PlanUIExportStep")).font(.headline).accessibilityAddTraits(.isHeader)
                if let step {
                    content(step)
                } else {
                    Text(L10n.text("PlanUIRecordBeforeExport"))
                    HStack {
                        Spacer()
                        Button(L10n.text("StudioLabelClose")) { dismiss() }.keyboardShortcut(.cancelAction)
                    }
                }
            }
            .padding(16)
        }
        .frame(width: 432)
        .frame(maxHeight: 640)
        .onAppear {
            if let preferred = viewModel.selectedHighlightKey, preferred.segmentID == segmentID,
               highlights.contains(where: { $0.id == preferred.id }) {
                highlightID = preferred.id
            }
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
            rebuild()
            if highlightID != nil && selectedHighlight == nil { highlightID = nil }
        }
        .onChange(of: highlightID) {
            reviewedMix = nil
            reviewNote = nil
            playback?.player.pause()
        }
    }

    @ViewBuilder
    private func content(_ step: StudioSegmentStep) -> some View {
        Text("\(step.title.isEmpty ? L10n.text("PlanUIUntitled") : step.title) · \(StudioPlanChapters.formatTime(step.duration))")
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
        .accessibilityLabel(L10n.text("PlanUIStepPreview"))
        Text(L10n.text("PlanUIStepTransitions"))
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)

        Picker(L10n.text("PlanUIRange"), selection: $highlightID) {
            Text(L10n.text("PlanUIEntireStep")).tag(String?.none)
            if !highlights.isEmpty { Divider() }
            ForEach(highlights) { highlight in
                let needsReview = StudioSegmentExport.highlightRange(step, highlight: highlight) == nil
                Text(needsReview ? L10n.format("PlanUIReviewName", highlight.name) : highlight.name)
                    .tag(Optional(highlight.id))
            }
        }
        .help(L10n.text("PlanUIRangeHelp"))
        if highlightID != nil && savedRange(in: step) == nil {
            Label(L10n.text("PlanUIFixHighlight"),
                  systemImage: "exclamationmark.triangle")
                .font(.caption)
                .fixedSize(horizontal: false, vertical: true)
        } else if let range = savedRange(in: step) {
            Text(L10n.format("PlanUIRangeOfStep", StudioPlanChapters.formatTime(range.lowerBound), StudioPlanChapters.formatTime(range.upperBound)))
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
        }

        if !step.overlappingNarration.isEmpty {
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("StudioLabelNarration")).font(.subheadline).accessibilityAddTraits(.isHeader)
                Text(L10n.text("PlanUIOverlappingNarration"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                ForEach(step.overlappingNarration) { clip in
                    let name = clip.name.isEmpty ? L10n.text("StudioLabelNarration") : clip.name
                    HStack {
                        Toggle(clip.muted ? L10n.format("PlanUIMuted", name) : name, isOn: Binding(
                            get: { narrationIDs.contains(clip.id) },
                            set: { isOn in
                                if isOn { narrationIDs.insert(clip.id) } else { narrationIDs.remove(clip.id) }
                            }
                        ))
                        .toggleStyle(.checkbox)
                        .accessibilityLabel(clip.muted ? L10n.format("PlanUIIncludeMuted", name) : L10n.format("PlanUIIncludeName", name))
                        Spacer()
                        Button(L10n.text("StudioLabelPreview"), systemImage: "play.fill") { preview(clip, in: step) }
                            .labelStyle(.iconOnly)
                            .buttonStyle(.borderless)
                            .help(L10n.format("PlanUIPlayWith", name))
                            .accessibilityLabel(L10n.format("PlanUIPreviewName", name))
                    }
                }
            }
        }

        if needsCaptionReview {
            VStack(alignment: .leading, spacing: 6) {
                Label(highlightID == nil ? L10n.text("PlanUIReviewStep") : L10n.text("PlanUIReviewHighlight"),
                      systemImage: "exclamationmark.triangle.fill")
                    .font(.callout.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                Text(L10n.text("PlanUIWatchRange"))
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
                Toggle(L10n.text("PlanUICaptionsReviewed"), isOn: Binding(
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
            Picker(L10n.text("StudioLabelResolution"), selection: binding.choice.resolution) {
                ForEach(binding.wrappedValue.resolutions, id: \.resolution) { option in
                    Text("\(option.resolution == .source ? L10n.text("PlanUISource") : option.resolution.label) – \(Int(option.width)) × \(Int(option.height))").tag(option.resolution)
                }
            }
            Picker(L10n.text("StudioLabelQuality"), selection: binding.choice.quality) {
                ForEach(StudioExportQuality.allCases, id: \.self) { quality in
                    Text(StudioPlanText.quality(quality)).tag(quality)
                }
            }
            Text(L10n.format("PlanUIEstimate", ByteCountFormatter.string(fromByteCount: binding.wrappedValue.estimatedBytes, countStyle: .file), binding.wrappedValue.detailsText))
                .font(.caption)
                .foregroundStyle(.secondary)
        }

        HStack {
            Button(L10n.text("StudioCancel")) { dismiss() }.keyboardShortcut(.cancelAction)
            Spacer()
            if needsCaptionReview && reviewedMix == nil {
                Button(highlightID == nil ? L10n.text("PlanUIExportStepNoCaptions") : L10n.text("PlanUIExportHighlightNoCaptions")) {
                    export(omittingCaptions: true)
                }
                .accessibilityHint(L10n.text("PlanUIOmitHint"))
                .disabled(!canExportRange(in: step))
            } else {
                Button(highlightID == nil ? L10n.text("PlanUIExportStepMenu") : L10n.text("PlanUIExportHighlightMenu")) { export(omittingCaptions: false) }
                    .keyboardShortcut(.defaultAction)
                    .disabled(!canExportRange(in: step))
            }
        }
        .disabled(viewModel.isExporting)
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
                previewError = L10n.format("PlanUIStepPreviewError", error.studioDisplayMessage)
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
            reviewNote = L10n.text("PlanUIPlayNarration")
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
    @StateObject private var copyFeedback = CopyFeedback()

    var body: some View {
        let rows = draft.map { (chapter: $0.chapter, title: $0.title, included: $0.included) }
        let preview = StudioPlanChapters.preview(rows)
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("StudioLabelReviewChapters")).font(.headline).accessibilityAddTraits(.isHeader)
            Text(L10n.text("PlanUIReviewChaptersHint"))
                .foregroundStyle(.secondary)
            if review == nil {
                Text(L10n.text("PlanUINoTimes"))
            } else if draft.isEmpty {
                Text(L10n.text("PlanUIRecordForChapters"))
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach($draft) { $row in
                            HStack {
                                Button(row.chapter.timeText) {
                                    if let review, viewModel.jumpToChapter(row.chapter, in: review) { return }
                                    status = L10n.text("PlanUIJumpError")
                                }
                                .monospacedDigit()
                                .accessibilityLabel(L10n.format("PlanUIJump", row.number, row.chapter.timeText))
                                TextField(L10n.text("PlanUIPublicTitle"), text: $row.title)
                                    .accessibilityLabel(L10n.format("PlanUITitleFor", row.number))
                                    .onChange(of: row.title) { status = nil }
                                Toggle(L10n.text("PlanUIInCopy"), isOn: $row.included)
                                    .toggleStyle(.checkbox)
                                    .accessibilityLabel(L10n.format("PlanUIChapterInCopy", row.number))
                                    .onChange(of: row.included) { status = nil }
                            }
                        }
                    }
                    .padding(3)
                }
                .frame(height: min(220, CGFloat(draft.count) * 32 + 6))
                Text(L10n.text("PlanUIClipboardPreview")).font(.subheadline).accessibilityAddTraits(.isHeader)
                ScrollView {
                    Text(verbatim: preview.text)
                        .monospaced()
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(height: 76)
                if let message = preview.message { Text(StudioPlanText.chapterMessage(message, exporting: false)).foregroundStyle(.secondary) }
            }
            if let status { Text(status) }
            HStack {
                Button(L10n.text("StudioLabelClose")) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Spacer()
                Button {
                    guard let review else { return }
                    let message = viewModel.copyChapters(rows, in: review)
                    status = message
                    if message == StudioViewModel.chaptersCopiedMessage {
                        copyFeedback.didCopy(announcement: nil)
                    }
                } label: {
                    CopyFeedbackText(verbatim: L10n.text("PlanUICopyChapters"), isCopied: copyFeedback.isCopied())
                }
                .disabled(preview.message != nil || !viewModel.isEditable || review != viewModel.chapterReview)
            }
        }
        .padding(16)
        .frame(width: 440)
        .onAppear { reload(viewModel.chapterReview) }
        .onChange(of: viewModel.chapterReview) { _, updated in
            reload(updated)
            status = L10n.text("PlanUIReviewAgain")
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
                Text(L10n.format("PlanUIPosition", number, viewModel.planSegments.count))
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
                Button(L10n.text("PlanUIReviewHighlights"), systemImage: "exclamationmark.triangle") {
                    viewModel.beginSegmentExport(segment.id)
                }
                .help(L10n.text("PlanUIHighlightBounds"))
                .disabled(!viewModel.canExportSegment(segment.id))
            }
            labeled(L10n.text("PlanUITitle")) {
                StudioPlanTextBox(
                    label: L10n.text("PlanUITitle"), prompt: L10n.text("PlanUIUntitled"), value: segment.title,
                    limit: StudioPlanTemplate.maxTitleLength,
                    onType: { text in viewModel.typeSegmentDetails(segment.id) { $0.title = text } },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
            labeled(L10n.text("LibraryNotes")) {
                StudioPlanTextBox(
                    label: L10n.text("LibraryNotes"), prompt: L10n.text("PlanUINotesPrompt"), value: segment.notes ?? "",
                    limit: StudioPlanTemplate.maxNotesLength, isMultiline: true, height: 60,
                    onType: { text in viewModel.typeSegmentDetails(segment.id) { $0.notes = text } },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
            DisclosureGroup(L10n.text("PlanUIDetails"), isExpanded: $showsMore) {
                VStack(alignment: .leading, spacing: 10) {
                    labeled(L10n.text("PlanUIScript")) {
                        StudioPlanTextBox(
                            label: L10n.text("PlanUIScript"), prompt: L10n.text("PlanUIScriptPrompt"), value: segment.script ?? "",
                            limit: StudioPlanTemplate.maxScriptLength, isMultiline: true, height: 100,
                            onType: { text in viewModel.typeSegmentDetails(segment.id) { $0.script = text } },
                            onCommit: { viewModel.commitSegmentText() }
                        )
                    }
                    captureSection
                    recordingSection
                    Picker(L10n.text("StudioLabelLayout"), selection: Binding<StudioLayout?>(
                        get: { segment.layout },
                        set: { layout in viewModel.changeSegment(segment.id) { $0.layout = layout } }
                    )) {
                        Text(L10n.text("PlanUIDefault")).tag(StudioLayout?.none)
                        ForEach(Self.layouts, id: \.self) { layout in
                            Text(StudioPlanText.layout(layout)).tag(StudioLayout?.some(layout))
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
                StudioPlanText.isRecordAgain(segment) ? L10n.text("PlanUIRecordAgain") : L10n.text("SetupRecord"),
                systemImage: "record.circle"
            ) {
                viewModel.recordSegment(segment.id)
            }
            .accessibilityLabel(StudioPlanText.isRecordAgain(segment) ? L10n.text("PlanUIRecordSegmentAgain") : L10n.text("PlanUIRecordSegment"))
            .disabled(!viewModel.canAssemble)
            Menu {
                Button(L10n.text("PlanUIFromFiles")) { viewModel.importIntoSegment(segment.id, from: .file) }
                Button(L10n.text("StudioLabelFromClipsLibrary")) { viewModel.importIntoSegment(segment.id, from: .library) }
            } label: {
                Label(L10n.text("StudioImport"), systemImage: "square.and.arrow.down")
            }
            .fixedSize()
            .accessibilityLabel(L10n.text("StudioLabelImportATake"))
            .disabled(!viewModel.canAssemble)
            Spacer(minLength: 0)
            Button {
                viewModel.focusNextOpenSegment()
            } label: {
                Image(systemName: "arrow.down.to.line")
            }
            .buttonStyle(.borderless)
            .help(L10n.text("StudioLabelNextSegmentToRecord"))
            .accessibilityLabel(L10n.text("StudioLabelNextSegmentToRecord"))
            .disabled(!viewModel.hasOpenSegment)
            Menu {
                StudioPlanSegmentActions(viewModel: viewModel, segment: segment)
            } label: {
                Image(systemName: "ellipsis.circle")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
            .help(L10n.text("StudioLabelMoreSegmentActions"))
            .accessibilityLabel(L10n.text("StudioLabelMoreSegmentActions"))
        }
        .controlSize(.small)
    }

    private var takePicker: some View {
        Picker(L10n.text("PlanUITake"), selection: Binding(
            get: { segment.activeTakeId ?? "" },
            set: { id in
                if !id.isEmpty, id != segment.activeTakeId { viewModel.selectTake(segment.id, takeID: id) }
            }
        )) {
            if segment.activeTakeId == nil {
                Text(L10n.text("StudioLabelNone")).tag("")
            }
            ForEach(StudioPlanText.takesNewestFirst(segment)) { take in
                Text("\(take.name) · \(StudioPlanText.takeDetail(take))")
                    .accessibilityLabel(StudioPlanText.takeLabel(take, isActive: take.id == segment.activeTakeId))
                    .tag(take.id)
            }
        }
        .pickerStyle(.menu)
        .help(L10n.text("PlanUIPlayingTake"))
        .accessibilityLabel(L10n.text("PlanUIPlayingTake"))
    }

    @ViewBuilder
    private var captureSection: some View {
        let mode = captureMode
        Picker(L10n.text("StudioLabelCapture"), selection: Binding(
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
            Text(L10n.text("PlanUIAsk")).tag(StudioCaptureMode.ask)
            Text(L10n.text("StudioLabelScreen")).tag(StudioCaptureMode.screen)
            Text(L10n.text("StudioLabelWindow")).tag(StudioCaptureMode.window)
            Text(L10n.text("PlanUICameraOnly")).tag(StudioCaptureMode.camera)
            if mode == .region {
                Text(L10n.text("StudioLabelRegion")).tag(StudioCaptureMode.region)
            }
        }
        .pickerStyle(.menu)
        .help(L10n.text("PlanUICaptureHint"))
        if mode == .screen || mode == .region {
            labeled(L10n.text("PlanUIDisplay")) {
                StudioPlanTextBox(
                    label: L10n.text("PlanUIDisplayName"), prompt: L10n.text("PlanUIAnyDisplay"), value: segment.capture?.display?.name ?? "",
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
        overridePicker(L10n.text("StudioLabelMicrophone"), value: recording?.microphone) { $0.microphone = $1 }
        if recording?.microphone != false {
            labeled(L10n.text("PlanUIMicName")) {
                StudioPlanTextBox(
                    label: L10n.text("PlanUIMicName"), prompt: L10n.text("PlanUIAsSettings"), value: recording?.microphoneDevice ?? "",
                    limit: StudioPlanTemplate.maxDeviceLength,
                    onType: { text in typeRecording { $0.microphoneDevice = text } },
                    onCommit: { viewModel.commitSegmentText() }
                )
            }
        }
        overridePicker(L10n.text("PlanUISystemAudio"), value: recording?.systemAudio) { $0.systemAudio = $1 }
        overridePicker(L10n.text("VidPrefCamera"), value: recording?.camera) { $0.camera = $1 }
        if recording?.camera != false {
            labeled(L10n.text("PlanUICameraName")) {
                StudioPlanTextBox(
                    label: L10n.text("PlanUICameraName"), prompt: L10n.text("PlanUIAsSettings"), value: recording?.cameraDevice ?? "",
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
            Text(L10n.text("PlanUIAsSettings")).tag(Bool?.none)
            Text(L10n.text("StudioLabelOn")).tag(Bool?.some(true))
            Text(L10n.text("StudioLabelOff")).tag(Bool?.some(false))
        }
        .pickerStyle(.menu)
        .help(L10n.text("PlanUISegmentOnly"))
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
        let percent: (Double) -> String = { $0.formatted(.percent.precision(.fractionLength(0))) }
        return L10n.format("PlanUIRegion", percent(region.x), percent(region.y), percent(region.width), percent(region.height))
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
            Text(L10n.text("PlanUISaveTemplate"))
                .font(.headline)
                .accessibilityAddTraits(.isHeader)
            Text(L10n.text("PlanUISaveHint"))
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Form {
                TextField(L10n.text("StudioLabelName"), text: $name)
                TextField(L10n.text("PlanUIDescription"), text: $description, prompt: Text(L10n.text("PlanUIOptional")))
            }
            if let problem = failure ?? (name.isEmpty ? nil : nameProblem) {
                Text(StudioPlanText.templateMessage(problem))
                    .font(.callout)
                    .foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button(L10n.text("StudioCancel"), role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("StudioLabelSave")) { save() }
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
                    Button(L10n.format("PlanUIRecordNumber", number), systemImage: "record.circle") {
                        viewModel.recordSegment(target.id)
                    }
                    .keyboardShortcut(.defaultAction)
                    Menu(L10n.text("StudioImport")) {
                        Button(L10n.text("PlanUIVideoFile"), systemImage: "film") { viewModel.importIntoSegment(target.id, from: .file) }
                        Button(L10n.text("StudioLabelFromClipsLibrary"), systemImage: "photo.on.rectangle") {
                            viewModel.importIntoSegment(target.id, from: .library)
                        }
                    }
                    .fixedSize()
                    .accessibilityLabel(L10n.format("PlanUIImportNumber", number))
                }
                .disabled(!viewModel.canAssemble)
                Text(L10n.text("PlanUINothingRecorded"))
                    .font(.callout)
                    .foregroundStyle(.secondary)
            } else {
                Button(L10n.text("StudioLabelAddSegment"), systemImage: "plus") { viewModel.addSegment() }
                    .disabled(!viewModel.canEditPlan || viewModel.planSegments.count >= StudioPlanTemplate.maxSegments)
            }
        }
        .padding(32)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .underPageBackgroundColor))
        .overlay {
            if isDropping, let number {
                Label(L10n.format("PlanUIUseAs", number), systemImage: "plus")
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
