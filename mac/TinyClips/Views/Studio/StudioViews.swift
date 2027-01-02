import AppKit
import AVFoundation
import SwiftUI
import UniformTypeIdentifiers

// MARK: - Root

struct StudioRootView: View {
    @ObservedObject var viewModel: StudioViewModel
    var loadsOnAppear = true

    var body: some View {
        Group {
            switch viewModel.state {
            case .loading:
                ProgressView(L10n.text("StudioOpening"))
            case .unavailable(let message):
                StudioUnavailableView(message: message, viewModel: viewModel)
            case .ready:
                StudioEditorView(viewModel: viewModel)
            }
        }
        .frame(minWidth: 980, maxWidth: .infinity, minHeight: 672, maxHeight: .infinity)
        .task {
            if loadsOnAppear { await viewModel.load() }
        }
    }
}

private struct StudioUnavailableView: View {
    let message: String
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        VStack(spacing: 16) {
            VStack(spacing: 10) {
                Image(systemName: "exclamationmark.triangle")
                    .font(.system(size: 34))
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
                Text(L10n.text("LaneUICannotOpen"))
                    .font(.headline)
                Text(message)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 420)
            }
            .accessibilityElement(children: .combine)

            // The way out: the recording itself, as an ordinary video.
            if viewModel.canSaveScreenRecording {
                Button(viewModel.isSavingScreenRecording ? L10n.text("EditorSaving") : L10n.text("LaneUISaveScreen"), systemImage: StudioSymbol.saveRecording) {
                    viewModel.saveScreenRecording()
                }
                .disabled(viewModel.isSavingScreenRecording)
                .help(L10n.text("LaneUISaveScreenHelp"))

                if let status = viewModel.screenRecordingStatus {
                    Text(status)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: 420)
                }
            }

            Button(role: .destructive) {
                viewModel.deleteProject()
            } label: {
                Label(L10n.text("StudioDeleteProject"), systemImage: "trash")
            }
            .disabled(!viewModel.canDeleteProject || viewModel.isSavingScreenRecording)
            .help(L10n.text("LaneUIDeleteHelp"))
        }
        .padding(32)
    }
}

private struct StudioPaneFocusKey: FocusedValueKey {
    typealias Value = Bool
}

private extension FocusedValues {
    var studioFocusInPlan: Bool? {
        get { self[StudioPaneFocusKey.self] }
        set { self[StudioPaneFocusKey.self] = newValue }
    }
}

private struct StudioEditorView: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var isDroppingVideo = false
    @FocusedValue(\.studioFocusInPlan) private var focusInPlan

    /// The width the plan pane was last given. Kept across launches and shared by every Studio window.
    @AppStorage(StudioPlanPaneWidth.storageKey)
    private var planPaneWidth = StudioPlanPaneWidth.defaultWidth

    var body: some View {
        VStack(spacing: 0) {
            StudioHeaderView(viewModel: viewModel)
            Divider()
            GeometryReader { proxy in
                editorColumns(totalWidth: proxy.size.width)
                    .onChange(of: StudioPlanPaneWidth.prefersSinglePane(width: Double(proxy.size.width)), initial: true) { _, narrow in
                        viewModel.setNarrowPanes(narrow, focusInPlan: focusInPlan)
                    }
            }
            // A lane selection can switch panes. Its time axis must stay still under the pointer.
            if !viewModel.isPlanOnly {
                Divider()
                StudioTimelineView(viewModel: viewModel)
            }
        }
        .disabled(viewModel.isExporting || viewModel.isBusy)
        .overlay { overlayContent }
        .alert(L10n.text("LaneUIUpdateFailed"), isPresented: Binding(
            get: { viewModel.assemblyError != nil },
            set: { if !$0 { viewModel.assemblyError = nil } }
        )) { Button(L10n.text("StudioLabelOk"), role: .cancel) {} } message: { Text(viewModel.assemblyError ?? "") }
    }

    private func editorColumns(totalWidth: CGFloat) -> some View {
        let planWidth = StudioPlanPaneWidth.fitted(
            planPaneWidth,
            available: Double(totalWidth) - widthKeptBesidePlan
        )
        return HStack(spacing: 0) {
            if viewModel.isPlanSidebarVisible {
                StudioPlanSidebar(viewModel: viewModel, width: CGFloat(planWidth))
                    .focusedValue(\.studioFocusInPlan, true)
                Divider()
            }
            Group {
                if viewModel.isPlanOnly {
                    StudioPlanOnlyCanvas(viewModel: viewModel)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    editingArea
                }
            }
            .overlay(alignment: .leading) {
                if viewModel.isPlanSidebarVisible {
                    StudioPlanPaneHandle(width: $planPaneWidth, shownWidth: planWidth)
                        .focusedValue(\.studioFocusInPlan, true)
                }
            }
        }
    }

    /// What the preview, the inspector and the dividers keep, so that a wide plan pane cannot
    /// squeeze them out of a window at its minimum width.
    private var widthKeptBesidePlan: Double {
        if viewModel.isPlanOnly { return StudioPlanPaneWidth.minimumPreviewWidth + 1 }
        let preview = viewModel.offersBothPanes && viewModel.showBothPanes
            ? StudioPlanPaneWidth.minimumPreviewWidth : StudioPlanPaneWidth.preferredPreviewWidth
        let panel = viewModel.isInspectorExpanded ? StudioInspectorMetrics.panelWidth + 1 : 0
        return preview + Double(StudioInspectorMetrics.railWidth + panel) + 2
    }

    private var editingArea: some View {
        HStack(spacing: 0) {
            StudioPreviewView(viewModel: viewModel)
                // The window keeps its minimum width, so the preview gives up room to the plan.
                .frame(
                    minWidth: viewModel.isPlanSidebarVisible ? CGFloat(StudioPlanPaneWidth.minimumPreviewWidth) : 520,
                    maxWidth: .infinity,
                    maxHeight: .infinity
                )
                .overlay {
                    if isDroppingVideo {
                        Label(L10n.text("LaneUIAppend"), systemImage: "plus")
                            .padding(10)
                            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 6))
                            .allowsHitTesting(false)
                    }
                }
                .onDrop(of: [.fileURL], isTargeted: $isDroppingVideo) { providers in
                    guard viewModel.canAssemble else { return false }
                    return StudioClipDrop.receiveFiles(providers) { viewModel.addClip(.dropped($0), at: nil) }
                }
                .overlay(alignment: .bottom) {
                    if let notice = viewModel.takeNotice {
                        StudioTakeNoticeView(notice: notice, viewModel: viewModel)
                            .padding(12)
                    }
                }
                .copyToast(viewModel.frameCopyFeedback)
            Divider()
            StudioInspectorView(viewModel: viewModel)
        }
    }

    @ViewBuilder private var overlayContent: some View {
        if viewModel.isExporting {
            StudioExportOverlay(
                progress: viewModel.exportProgress,
                title: viewModel.isExportingAudio ? L10n.text("LaneUIExportingAudio") : L10n.text("LaneUIExporting")
            ) { viewModel.cancelExport() }
        } else if viewModel.narrationPlayer != nil {
            StudioNarrationTransport(viewModel: viewModel)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        } else if let message = viewModel.busyMessage {
            StudioBusyOverlay(message: message, showsCancel: viewModel.canCancelAssembly) { viewModel.cancelAssembly() }
        } else if viewModel.isPreparingGif {
            // Esc also cancels: the window handles it.
            StudioBusyOverlay(message: L10n.text("LaneUIPreparingGif"), showsCancel: true) { viewModel.cancelGifPreparation() }
        }
    }
}

/// Says that a take just added to the timeline was also kept as a draft of its own.
private struct StudioTakeNoticeView: View {
    let notice: StudioTakeNotice
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "info.circle")
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            Text(notice.message)
                .font(.callout)
                .lineLimit(2)
                .fixedSize(horizontal: false, vertical: true)
            if notice.trimmerMessage == nil {
                Button(L10n.text("LaneUIShowInLibrary")) { viewModel.showTakeInLibrary(notice) }
                    .help(L10n.text("LaneUIShowInLibraryHelp"))
            }
            Button {
                viewModel.dismissTakeNotice()
            } label: {
                Image(systemName: "xmark")
            }
            .buttonStyle(.borderless)
            .accessibilityLabel(L10n.text("StudioLabelDismiss"))
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 8))
        .frame(maxWidth: 560)
        .accessibilityElement(children: .contain)
    }
}

// MARK: - Header

private struct StudioHeaderView: View {
    @ObservedObject var viewModel: StudioViewModel
    private enum PaneControl: Hashable { case plan, both }

    private struct ExportInk: ShapeStyle {
        func resolve(in environment: EnvironmentValues) -> Color {
            guard environment.isEnabled else { return .primary }
            let accent = Color.accentColor.resolve(in: environment)
            let luminance = 0.2126 * accent.linearRed + 0.7152 * accent.linearGreen + 0.0722 * accent.linearBlue
            // Black has better contrast than white above this relative luminance.
            return luminance > 0.179 ? .black : .white
        }
    }

    @FocusState private var focusedControl: PaneControl?
    @State private var demoKit: StudioDemoKitSnapshot?

    /// The resolution Export offers first. The view holds it so that a choice made in another
    /// window, or by an agent, reaches the header, which otherwise follows only its view model.
    @AppStorage(CaptureSettings.studioExportResolutionKey)
    private var exportResolution = StudioExportChoice.default.resolution.rawValue

    var body: some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(viewModel.clipDisplayName)
                    .font(.headline)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Text(exportSizeText)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }

            Spacer(minLength: 12)

            if viewModel.isPlanned { paneControls }
            projectMenu

            Button {
                viewModel.undo()
            } label: {
                Image(systemName: "arrow.uturn.backward")
            }
            .disabled(!viewModel.canUndo)
            .accessibilityLabel(L10n.text("StudioUndo"))
            .help(L10n.text("StudioUndoHelp"))

            Button {
                viewModel.redo()
            } label: {
                Image(systemName: "arrow.uturn.forward")
            }
            .disabled(!viewModel.canRedo)
            .accessibilityLabel(L10n.text("StudioRedo"))
            .help(L10n.text("StudioRedoHelp"))

            StudioStylesButton(viewModel: viewModel)

            StudioCanvasMenu(viewModel: viewModel)

            if !viewModel.isPlanOnly {
                Toggle(isOn: Binding(get: { viewModel.isHighlightLaneShown }, set: viewModel.setHighlightLaneShown)) {
                    Label(L10n.text("StudioHighlightsLane"), systemImage: "highlighter")
                        .labelStyle(.iconOnly)
                }
                .toggleStyle(.button)
                .accessibilityLabel(L10n.text("StudioHighlightsLane"))
                .accessibilityValue(viewModel.isHighlightLaneShown ? L10n.text("StudioShown") : L10n.text("StudioHidden"))
                .help(viewModel.highlightLaneToggleHelp)
            }

            // A prominent Export button with a menu beside it for Demo Kit. A Menu with a primary
            // action does not take the prominent style, so the two are separate controls.
            HStack(spacing: 0) {
                Button {
                    viewModel.export()
                } label: {
                    Label(L10n.text("StudioExport"), systemImage: "square.and.arrow.up")
                        .font(.body.weight(.medium))
                        .padding(.horizontal, 12)
                        .frame(height: 28)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(viewModel.exportHelp)
                .popover(isPresented: exportOptionsBinding, arrowEdge: .bottom) {
                    if let options = viewModel.makeExportOptions() {
                        StudioExportOptionsView(options: options, viewModel: viewModel)
                    }
                }

                Rectangle().opacity(0.35).frame(width: 1, height: 18)
                    .accessibilityHidden(true)

                Menu {
                    Button(L10n.text("StudioExportVideo")) { viewModel.export() }
                    Button(L10n.text("StudioExportAudio")) { viewModel.exportAudio() }
                        .disabled(!viewModel.canExportAudio)
                        .help(viewModel.exportAudioHelp)
                    Button(L10n.text("StudioMakeGif"), systemImage: "photo.stack") { viewModel.makeGif() }
                        .disabled(!viewModel.canUseFrame || viewModel.makeGifReason != nil)
                        .help(viewModel.makeGifReason ?? viewModel.makeGifHelp)
                    Button(L10n.text("StudioExportHighlight")) { viewModel.exportHighlightVideo() }
                        .disabled(!viewModel.canExportHighlightVideo)
                        .help(viewModel.selectedHighlight == nil
                              ? L10n.text("StudioSelectHighlight")
                              : L10n.text("StudioExportHighlightHelp"))
                    Button(L10n.text("StudioDemoKit")) { demoKit = viewModel.prepareDemoKit() }
                        .disabled(viewModel.isInGesture)
                } label: {
                    Image(systemName: "chevron.down")
                        .font(.system(size: 11, weight: .semibold))
                        .frame(width: 28, height: 28)
                        .contentShape(Rectangle())
                }
                .menuStyle(.button)
                .menuIndicator(.hidden)
                .buttonStyle(.plain)
                .fixedSize()
                .help(L10n.text("StudioExportMenuHelp"))
                .accessibilityLabel(L10n.text("StudioExportMenu"))
                .popover(isPresented: audioExportOptionsBinding, arrowEdge: .bottom) {
                    if let options = viewModel.makeAudioExportOptions() {
                        StudioAudioExportOptionsView(options: options, viewModel: viewModel)
                    }
                }
            }
            .fixedSize()
            .foregroundStyle(ExportInk())
            .background(viewModel.canExport ? Color.accentColor : Color.secondary.opacity(0.14),
                        in: RoundedRectangle(cornerRadius: 8))
            .disabled(!viewModel.canExport)
            .sheet(isPresented: Binding(
                get: { demoKit != nil },
                set: { if !$0 { demoKit = nil } }
            )) {
                if let demoKit { StudioDemoKitSheet(viewModel: viewModel, snapshot: demoKit) }
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
    }

    private var paneControls: some View {
        HStack(spacing: 6) {
            Toggle(isOn: $viewModel.isPlanSidebarVisible) {
                Label(L10n.text("StudioPlan"), systemImage: "sidebar.left")
            }
            .focused($focusedControl, equals: .plan)
            .help(viewModel.isPlanSidebarVisible ? L10n.text("StudioHidePlan") : L10n.text("StudioShowPlan"))
            .accessibilityLabel(L10n.text("StudioPlan"))
            .accessibilityValue(viewModel.isPlanSidebarVisible ? L10n.text("StudioShown") : L10n.text("StudioHidden"))
            if viewModel.offersBothPanes {
                Toggle(L10n.text("StudioBothPanes"), isOn: Binding(get: { viewModel.showBothPanes }, set: viewModel.setShowBothPanes))
                    .focused($focusedControl, equals: .both)
                    .help(L10n.text("StudioBothPanesHelp"))
                    .accessibilityHint(L10n.text("StudioBothPanesHint"))
            }
        }
        .toggleStyle(.button)
        .fixedSize()
        .onChange(of: viewModel.offersBothPanes) { _, offered in
            if !offered, focusedControl == .both { focusedControl = .plan }
        }
    }

    /// Opening another project, saving this one as a folder, and deleting it.
    private var projectMenu: some View {
        Menu {
            Section(L10n.text("StudioOpenRecent")) {
                if viewModel.recentProjects.isEmpty {
                    Text(L10n.text("StudioNoProjects"))
                } else {
                    ForEach(viewModel.recentProjects, id: \.id) { summary in
                        Button(StudioRecentProjectsMenu.title(for: summary)) {
                            StudioWindowRegistry.shared.open(projectID: summary.id)
                        }
                    }
                }
            }
            Button {
                StudioWindowRegistry.shared.chooseProjectFileToOpen()
            } label: {
                Label(L10n.text("StudioOpenProject"), systemImage: "folder")
            }
            Divider()
            Button {
                viewModel.saveProjectFolder()
            } label: {
                Label(L10n.text("StudioSaveProject"), systemImage: "square.and.arrow.down")
            }
            .disabled(!viewModel.canSaveProjectFolder)
            .help(viewModel.projectFolderHelp)
            Button(L10n.text("StudioSaveProjectAs")) {
                viewModel.saveProjectFolder(saveAs: true)
            }
            .disabled(!viewModel.canSaveProjectFolder)
            .help(viewModel.projectFolderHelp)
            if !viewModel.isPlanned {
                Divider()
                Button {
                    viewModel.createPlanFromTimeline()
                } label: {
                    Label(L10n.text("StudioCreatePlan"), systemImage: "list.bullet.rectangle")
                }
                .disabled(!viewModel.canCreatePlan)
                .help(L10n.text("StudioCreatePlanHelp"))
            }
            Divider()
            Button(role: .destructive) {
                viewModel.deleteProject()
            } label: {
                Label(L10n.text("StudioDeleteProject"), systemImage: "trash")
            }
            .disabled(!viewModel.canDeleteProject)
        } label: {
            Label(L10n.text("StudioProject"), systemImage: "folder")
        }
        .menuStyle(.button)
        .fixedSize()
        .help(L10n.text("StudioProjectHelp"))
        .accessibilityLabel(L10n.text("StudioProject"))
    }

    private var exportSizeText: String {
        let size = viewModel.exportRenderSize(for: StudioExportResolution(stored: exportResolution))
        return L10n.format("StudioExportsAt", "\(Int(size.width)) × \(Int(size.height))")
    }

    private var exportOptionsBinding: Binding<Bool> {
        Binding(
            get: { viewModel.isChoosingExportOptions },
            set: { isShowing in
                // A click elsewhere or Esc takes the popover away.
                if !isShowing, viewModel.isChoosingExportOptions { viewModel.cancelExportOptions() }
            }
        )
    }

    private var audioExportOptionsBinding: Binding<Bool> {
        Binding(
            get: { viewModel.isChoosingAudioExportOptions },
            set: { isShowing in
                if !isShowing, viewModel.isChoosingAudioExportOptions { viewModel.cancelAudioExportOptions() }
            }
        )
    }
}

private struct StudioCanvasMenu: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var showsCustomSize = false

    private static let presets: [StudioCanvasSize] = [
        .fullHD, StudioCanvasSize(width: 1280, height: 720)!, StudioCanvasSize(width: 3840, height: 2160)!,
        StudioCanvasSize(width: 1080, height: 1920)!, StudioCanvasSize(width: 1080, height: 1080)!
    ]
    private static let aspects: [StudioCanvasAspect] = [
        .auto, .square, .landscape4x3, .landscape16x9, .portrait3x4, .portrait9x16
    ]
    private var size: StudioCanvasSize? { viewModel.manifest?.canvas.size }
    private var aspect: StudioCanvasAspect { viewModel.manifest?.canvas.aspect ?? .auto }
    private var sizeLabel: String { size.map { "\($0.width) × \($0.height)" } ?? L10n.text("StudioMatchSource") }
    private func aspectName(_ aspect: StudioCanvasAspect) -> String {
        aspect == .auto ? L10n.text("StudioAspectAuto") : StudioEditorModel.aspectName(aspect)
    }
    private var hasCustomSize: Bool {
        guard let size else { return false }
        return !Self.presets.contains { $0.width == size.width && $0.height == size.height }
    }

    var body: some View {
        Menu {
            Section(L10n.text("StudioCanvasSize")) {
                ForEach(Self.presets.indices, id: \.self) { index in
                    let preset = Self.presets[index]
                    Button { viewModel.setCanvasSize(preset) } label: {
                        sizeChoice("\(preset.width) × \(preset.height)",
                                   selected: size?.width == preset.width && size?.height == preset.height)
                    }
                }
                Button { showsCustomSize = true } label: {
                    sizeChoice(hasCustomSize ? L10n.format("StudioCustomDimensions", sizeLabel) : L10n.text("StudioCustomSize"), selected: hasCustomSize)
                }
                Button { viewModel.setCanvasSize(nil) } label: {
                    sizeChoice(L10n.text("StudioMatchSource"), selected: size == nil)
                }
            }
            Divider()
            Picker(L10n.text("StudioAspectRatio"), selection: Binding(get: { aspect }, set: viewModel.setCanvasAspect)) {
                ForEach(Self.aspects, id: \.self) { aspect in
                    Text(aspectName(aspect)).tag(aspect)
                }
            }
        } label: {
            Label(L10n.text("StudioCanvas"), systemImage: "aspectratio")
        }
        .menuStyle(.button)
        .fixedSize()
        .help(L10n.format("StudioCanvasHelp", sizeLabel))
        .accessibilityLabel(L10n.text("StudioCanvasName"))
        .accessibilityValue(L10n.format("StudioCanvasValue", sizeLabel, aspectName(aspect)))
        .sheet(isPresented: $showsCustomSize) {
            StudioCustomCanvasSizeView(size: size ?? .fullHD) { viewModel.setCanvasSize($0) }
        }
    }

    @ViewBuilder private func sizeChoice(_ title: String, selected: Bool) -> some View {
        if selected {
            Label(title, systemImage: "checkmark")
        } else {
            Text(title)
        }
    }
}

private struct StudioCustomCanvasSizeView: View {
    @Environment(\.dismiss) private var dismiss
    @State private var width: String
    @State private var height: String
    let apply: (StudioCanvasSize) -> Void

    init(size: StudioCanvasSize, apply: @escaping (StudioCanvasSize) -> Void) {
        _width = State(initialValue: String(size.width))
        _height = State(initialValue: String(size.height))
        self.apply = apply
    }

    private var enteredSize: StudioCanvasSize? {
        guard let width = Int(width), let height = Int(height) else { return nil }
        return StudioCanvasSize(width: width, height: height)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(L10n.text("StudioCustomCanvas")).font(.headline)
            Form {
                TextField(L10n.text("StudioCanvasWidth"), text: $width)
                TextField(L10n.text("StudioCanvasHeight"), text: $height)
            }
            Text(L10n.text("StudioCanvasHint"))
                .font(.callout)
                .foregroundStyle(.secondary)
            HStack {
                Spacer()
                Button(L10n.text("StudioCancel")) { dismiss() }.keyboardShortcut(.cancelAction)
                Button(L10n.text("StudioCanvasApply")) {
                    guard let enteredSize else { return }
                    apply(enteredSize)
                    dismiss()
                }
                .disabled(enteredSize == nil)
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 340)
    }
}

// MARK: - Preview

/// Follow a gesture without invalidating the enclosing inspector, player or timeline.
struct StudioLiveControls<Content: View>: View {
    @ObservedObject var editorState: StudioEditorState
    @ViewBuilder let content: () -> Content

    var body: some View { content() }
}

private struct StudioPreviewView: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var dragStartBubble: StudioRect?
    @State private var isHoveringBubble = false

    private static let space = "studioPreview"

    var body: some View {
        GeometryReader { proxy in
            let canvasSize = viewModel.previewRenderSize
            let geometry = StudioEditorModel.canvasGeometry(viewSize: proxy.size, canvasSize: canvasSize)
            let canvasRect = geometry.canvasRectInView

            ZStack(alignment: .topLeading) {
                Color.clear

                StudioPlayerView(player: viewModel.narrationPlayer ?? viewModel.player)
                    .frame(width: CGFloat(canvasRect.width), height: CGFloat(canvasRect.height))
                    // The picture takes no clicks: they go on to the preview, which lets go of the
                    // selected annotation.
                    .allowsHitTesting(false)
                    .accessibilityElement()
                    .accessibilityLabel(L10n.text("StudioLabelPreview"))
                    .accessibilityValue(previewDescription)
                    .offset(x: CGFloat(canvasRect.x), y: CGFloat(canvasRect.y))

                if viewModel.hasCamera {
                    StudioLiveControls(editorState: viewModel.editorState) {
                        if let bubble = viewModel.bubbleRect(canvasSize: canvasSize) {
                            bubbleHandle(bubble: bubble, geometry: geometry, canvasSize: canvasSize)
                        }
                    }
                }

                StudioAnnotationPreviewLayer(viewModel: viewModel, editorState: viewModel.editorState, geometry: geometry, canvasSize: canvasSize, space: Self.space)
            }
            .coordinateSpace(.named(Self.space))
        }
        .padding(16)
        // A click that nothing on the preview takes, on the picture away from every annotation or
        // around it, lets go of the selected annotation, as Esc does. The annotations and the
        // camera handle have their own gestures, which come first.
        .contentShape(Rectangle())
        .onTapGesture { viewModel.deselectAnnotation() }
        .background(Color(nsColor: .underPageBackgroundColor))
    }

    private var previewDescription: String {
        guard let editor = viewModel.editor else { return "" }
        let layout = StudioLaneText.layout(editor.effectiveLayout)
        guard editor.effectiveLayout == .bubble else { return layout }
        let corner = StudioLaneText.anchor(editor.currentScene.bubble.anchor)
        return L10n.format("LaneUICameraPosition", layout, corner)
    }

    /// A handle over the camera bubble. Dragging it moves the bubble; the Position and offset
    /// controls in the inspector make the same change without a pointer.
    private func bubbleHandle(
        bubble: StudioRect,
        geometry: StudioEditorCanvasGeometry,
        canvasSize: CGSize
    ) -> some View {
        let pixelsPerPoint = max(geometry.canvasPixelsPerViewPoint, 0.0001)
        let origin = geometry.viewPoint(fromCanvasPoint: CGPoint(x: bubble.x, y: bubble.y))
        let width = max(16, CGFloat(bubble.width / pixelsPerPoint))
        let height = max(16, CGFloat(bubble.height / pixelsPerPoint))
        let isActive = isHoveringBubble || dragStartBubble != nil

        return RoundedRectangle(cornerRadius: 8)
            .strokeBorder(
                isActive ? Color.accentColor : Color.clear,
                style: StrokeStyle(lineWidth: 2, dash: [6, 4])
            )
            .frame(width: width, height: height)
            .contentShape(Rectangle())
            .onHover { hovering in
                isHoveringBubble = hovering
            }
            .gesture(
                // Measured in the preview's space, which stays still while the handle moves.
                DragGesture(minimumDistance: 1, coordinateSpace: .named(Self.space))
                    .onChanged { value in
                        let start: StudioRect
                        if let dragStartBubble {
                            start = dragStartBubble
                        } else {
                            start = bubble
                            dragStartBubble = bubble
                            // Taking hold of the camera is a press away from the annotation.
                            viewModel.setPreviewPressed(true)
                            viewModel.deselectAnnotation()
                            viewModel.showInspectorPanel(.camera)
                            viewModel.beginGesture()
                        }
                        let topLeft = CGPoint(
                            x: start.x + Double(value.translation.width) * pixelsPerPoint,
                            y: start.y + Double(value.translation.height) * pixelsPerPoint
                        )
                        viewModel.moveBubble(topLeft: topLeft, canvasSize: canvasSize)
                    }
                    .onEnded { _ in endBubbleDrag() }
            )
            .onDisappear { endBubbleDrag() }
            .help(L10n.text("LaneUIMoveCamera"))
            .accessibilityHidden(true)
            .offset(x: origin.x, y: origin.y)
    }

    private func endBubbleDrag() {
        guard dragStartBubble != nil else { return }
        dragStartBubble = nil
        viewModel.endGesture()
        viewModel.setPreviewPressed(false)
    }
}

private struct StudioPlayerView: NSViewRepresentable {
    let player: AVPlayer?

    func makeNSView(context: Context) -> StudioPlayerHostView {
        let view = StudioPlayerHostView(frame: .zero)
        view.playerLayer?.player = player
        return view
    }

    func updateNSView(_ nsView: StudioPlayerHostView, context: Context) {
        if nsView.playerLayer?.player !== player {
            nsView.playerLayer?.player = player
        }
    }
}

/// A view whose backing layer is the player layer, so AppKit keeps the layer sized to the view.
final class StudioPlayerHostView: NSView {
    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
    }

    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override func makeBackingLayer() -> CALayer {
        let layer = AVPlayerLayer()
        layer.videoGravity = .resizeAspect
        layer.backgroundColor = NSColor.black.cgColor
        return layer
    }

    var playerLayer: AVPlayerLayer? {
        layer as? AVPlayerLayer
    }

    /// Clicks go through to the SwiftUI preview around the picture, whose gestures act on them.
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
}

// MARK: - Inspector

enum StudioBackgroundPresets {
    static let solid = solidBackgroundPresets.filter { $0.style == .solid } + [
        ExportBackgroundPreset(id: "slate", label: L10n.text("LaneUISlate"), style: .solid, primary: Color(red: 86 / 255, green: 101 / 255, blue: 115 / 255), secondary: nil),
        ExportBackgroundPreset(id: "ivory", label: L10n.text("LaneUIIvory"), style: .solid, primary: Color(red: 247 / 255, green: 242 / 255, blue: 230 / 255), secondary: nil),
        ExportBackgroundPreset(id: "sand", label: L10n.text("LaneUISand"), style: .solid, primary: Color(red: 222 / 255, green: 200 / 255, blue: 163 / 255), secondary: nil),
        ExportBackgroundPreset(id: "rose", label: L10n.text("LaneUIRose"), style: .solid, primary: Color(red: 232 / 255, green: 158 / 255, blue: 176 / 255), secondary: nil),
        ExportBackgroundPreset(id: "terracotta", label: L10n.text("LaneUITerracotta"), style: .solid, primary: Color(red: 191 / 255, green: 105 / 255, blue: 79 / 255), secondary: nil),
        ExportBackgroundPreset(id: "sage", label: L10n.text("LaneUISage"), style: .solid, primary: Color(red: 157 / 255, green: 181 / 255, blue: 154 / 255), secondary: nil),
        ExportBackgroundPreset(id: "olive", label: L10n.text("LaneUIOlive"), style: .solid, primary: Color(red: 117 / 255, green: 130 / 255, blue: 70 / 255), secondary: nil),
        ExportBackgroundPreset(id: "navy", label: L10n.text("LaneUINavy"), style: .solid, primary: Color(red: 31 / 255, green: 48 / 255, blue: 82 / 255), secondary: nil),
        ExportBackgroundPreset(id: "cobalt", label: L10n.text("LaneUICobalt"), style: .solid, primary: Color(red: 57 / 255, green: 89 / 255, blue: 199 / 255), secondary: nil),
    ]

    static let gradient = gradientBackgroundPresets + [
        ExportBackgroundPreset(id: "dawn", label: L10n.text("LaneUIDawn"), style: .gradient, primary: Color(red: 250 / 255, green: 213 / 255, blue: 165 / 255), secondary: Color(red: 220 / 255, green: 160 / 255, blue: 190 / 255)),
        ExportBackgroundPreset(id: "dusk", label: L10n.text("LaneUIDusk"), style: .gradient, primary: Color(red: 71 / 255, green: 65 / 255, blue: 122 / 255), secondary: Color(red: 216 / 255, green: 123 / 255, blue: 142 / 255)),
        ExportBackgroundPreset(id: "meadow", label: L10n.text("LaneUIMeadow"), style: .gradient, primary: Color(red: 201 / 255, green: 223 / 255, blue: 145 / 255), secondary: Color(red: 70 / 255, green: 158 / 255, blue: 146 / 255)),
        ExportBackgroundPreset(id: "tide", label: L10n.text("LaneUITide"), style: .gradient, primary: Color(red: 26 / 255, green: 79 / 255, blue: 110 / 255), secondary: Color(red: 129 / 255, green: 207 / 255, blue: 207 / 255)),
        ExportBackgroundPreset(id: "lavender", label: L10n.text("LaneUILavender"), style: .gradient, primary: Color(red: 216 / 255, green: 203 / 255, blue: 240 / 255), secondary: Color(red: 133 / 255, green: 146 / 255, blue: 210 / 255)),
        ExportBackgroundPreset(id: "copper", label: L10n.text("LaneUICopper"), style: .gradient, primary: Color(red: 107 / 255, green: 62 / 255, blue: 52 / 255), secondary: Color(red: 225 / 255, green: 167 / 255, blue: 105 / 255)),
        ExportBackgroundPreset(id: "arctic", label: L10n.text("LaneUIArctic"), style: .gradient, primary: Color(red: 229 / 255, green: 242 / 255, blue: 247 / 255), secondary: Color(red: 156 / 255, green: 185 / 255, blue: 204 / 255)),
        ExportBackgroundPreset(id: "berry", label: L10n.text("ShotToolsColorBerry"), style: .gradient, primary: Color(red: 83 / 255, green: 37 / 255, blue: 92 / 255), secondary: Color(red: 207 / 255, green: 92 / 255, blue: 139 / 255)),
    ]
}

private extension StudioInspectorPanel {
    var studioTitle: String {
        switch self {
        case .scene: L10n.text("LaneUIScene")
        case .background: L10n.text("StudioLabelBackground")
        case .screen: L10n.text("StudioLabelScreen")
        case .pointer: L10n.text("StudioLabelPointer")
        case .camera: L10n.text("VidPrefCamera")
        case .zoom: L10n.text("StudioLabelZoom")
        case .cut: L10n.text("LaneUICut")
        case .speed: L10n.text("StudioLabelSpeed")
        case .annotate: L10n.text("LaneUIAnnotate")
        case .captions: L10n.text("StudioLabelCaptions")
        case .audio: L10n.text("LaneUIAudio")
        case .project: L10n.text("StudioProject")
        }
    }

    var studioSummary: String {
        switch self {
        case .scene: L10n.text("LaneUIScenePanel")
        case .background: L10n.text("LaneUIBackgroundPanel")
        case .screen: L10n.text("LaneUIScreenPanel")
        case .pointer: L10n.text("LaneUIPointerPanel")
        case .camera: L10n.text("LaneUICameraPanel")
        case .zoom: L10n.text("LaneUIZoomLane")
        case .cut: L10n.text("LaneUICutLane")
        case .speed: L10n.text("LaneUISpeedLane")
        case .annotate: L10n.text("LaneUIAnnotationPanel")
        case .captions: L10n.text("LaneUICaptionsPanel")
        case .audio: L10n.text("LaneUIAudioPanel")
        case .project: L10n.text("LaneUIProjectPanel")
        }
    }
}

private struct StudioInspectorView: View {
    @ObservedObject var viewModel: StudioViewModel

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// Whether each Crop group is open. Until its header is pressed or one of its sliders is
    /// moved, one is open when it has a crop.
    @State private var isScreenCropOpen: Bool?
    @State private var isCameraCropOpen: Bool?
    @State private var choosingRingColor = false
    @State private var draftRingColor = Color.blue

    private static let shapes: [StudioCameraShape] = [.circle, .roundedRectangle, .squircle, .rectangle]
    private static let cutouts: [StudioCameraCutout] = [.none, .blur, .remove]
    private static let anchors: [StudioAnchor] = [.topLeft, .topRight, .bottomLeft, .bottomRight]
    private static let swatchColumns = Array(repeating: GridItem(.flexible(minimum: 19), spacing: 4), count: 10)

    var body: some View {
        HStack(spacing: 0) {
            if viewModel.isInspectorExpanded {
                VStack(alignment: .leading, spacing: 0) {
                    Text(panel.studioTitle)
                        .font(.headline)
                        .padding(.horizontal, StudioInspectorMetrics.contentInset)
                        .padding(.top, 14)
                        .padding(.bottom, 12)
                        .accessibilityAddTraits(.isHeader)
                    ScrollView {
                        VStack(alignment: .leading, spacing: 18) {
                            panelContent
                        }
                        // Never wider than the panel, even when the scroll view asks for the
                        // content's ideal width: a control that wants more cannot widen every
                        // slider and row with it. No minimum either, so a row that cannot shrink
                        // when a scroll bar takes room cannot push the panel over the rail.
                        .frame(
                            minWidth: 0,
                            idealWidth: StudioInspectorMetrics.contentWidth,
                            maxWidth: StudioInspectorMetrics.contentWidth,
                            alignment: .leading
                        )
                        .padding(.horizontal, StudioInspectorMetrics.contentInset)
                        .padding(.bottom, 16)
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    // A panel of its own for each: a new panel starts at its top.
                    .id(panel)
                    .transition(.opacity)
                }
                .frame(width: StudioInspectorMetrics.panelWidth, alignment: .leading)
                .focusedValue(\.studioFocusInPlan, false)
                .background(Color(nsColor: .controlBackgroundColor))
                .animation(reduceMotion ? nil : .easeOut(duration: 0.15), value: panel)

                Divider()
            }

            StudioInspectorRail(viewModel: viewModel, selection: panel)
                .frame(width: StudioInspectorMetrics.railWidth)
        }
    }

    private var panel: StudioInspectorPanel {
        StudioInspectorPanel.resolved(viewModel.inspectorPanel, hasCamera: viewModel.hasCamera)
    }

    @ViewBuilder
    private var panelContent: some View {
        switch panel {
        case .scene:
            StudioSceneInspectorSection(viewModel: viewModel)
        case .background:
            StudioLiveControls(editorState: viewModel.editorState) { backgroundPanel }
        case .screen:
            screenPanel
        case .pointer:
            StudioLiveControls(editorState: viewModel.editorState) { pointerPanel }
        case .camera:
            cameraPanel
        case .zoom:
            StudioZoomInspectorSection(viewModel: viewModel)
        case .cut:
            StudioCutInspectorSection(viewModel: viewModel)
        case .speed:
            StudioSpeedInspectorSection(viewModel: viewModel)
        case .annotate:
            StudioAnnotationInspectorSection(viewModel: viewModel, editorState: viewModel.editorState)
        case .captions:
            StudioCaptionsInspectorSection(viewModel: viewModel)
        case .audio:
            audioPanel
        case .project:
            projectPanel
        }
    }

    // MARK: Panels

    @ViewBuilder
    private var backgroundPanel: some View {
        VStack(alignment: .leading, spacing: 10) {
            Picker(L10n.text("StudioLabelStyle"), selection: backgroundStyleBinding) {
                Text(L10n.text("StudioLabelNone")).tag(StudioBackgroundStyle.none)
                Text(L10n.text("StudioLabelSolid")).tag(StudioBackgroundStyle.solid)
                Text(L10n.text("StudioLabelGradient")).tag(StudioBackgroundStyle.gradient)
                Text(L10n.text("StudioLabelImage")).tag(StudioBackgroundStyle.image)
            }
            .pickerStyle(.menu)
            .accessibilityLabel(L10n.text("StudioLabelBackgroundStyle"))
            StudioSliderRow(
                title: L10n.text("StudioLabelPadding"),
                value: canvasPadding,
                range: 0...0.4,
                step: 0.01,
                valueText: percentText(canvasPadding),
                onChange: { viewModel.setCanvasPadding($0) },
                onEditingChanged: { gestureChanged($0) }
            )
            .help(L10n.text("StudioLabelTheSpaceBetweenTheEdgeOfThe"))
            if viewModel.backgroundStyleSelection == .image {
                backgroundImageSection
            } else if viewModel.backgroundStyleSelection != .none {
                if background.style == .solid {
                    swatchGrid(title: L10n.text("LaneUISolidPresets"), presets: StudioBackgroundPresets.solid)
                } else {
                    swatchGrid(title: L10n.text("LaneUIGradientPresets"), presets: StudioBackgroundPresets.gradient)
                }
                ColorPicker(L10n.text("ShotToolsCustomColor"), selection: backgroundPrimaryColorBinding, supportsOpacity: false)
                if background.style == .gradient {
                    let direction = StudioRenderGeometry.clampedGradientDirectionDegrees(background.gradientDirectionDegrees)
                    ColorPicker(L10n.text("SavedStyleSecondColor"), selection: backgroundSecondaryColorBinding, supportsOpacity: false)
                    StudioSliderRow(
                        title: L10n.text("StudioLabelDirection"),
                        value: background.gradientDirectionDegrees,
                        range: 0...360,
                        step: 1,
                        valueText: "\(Int(direction))°",
                        onChange: { viewModel.setGradientDirectionDegrees($0) },
                        onEditingChanged: { gestureChanged($0) }
                    )
                    .accessibilityLabel(L10n.text("StudioLabelGradientDirection"))
                    .help(L10n.text("StudioLabel0IsLeftToRight90Is"))
                }
            }
        }
    }

    @ViewBuilder
    private var backgroundImageSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            BackgroundGallery(
                selectedFileName: background.style == .image ? background.image : nil,
                onSelect: { viewModel.applyGalleryBackground($0) },
                onChooseCustomImage: { viewModel.chooseBackgroundImage() }
            )
            .disabled(!viewModel.isEditable)
            if let image = viewModel.backgroundImageThumbnail {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFill()
                    .frame(maxWidth: .infinity)
                    .frame(height: 110)
                    .clipped()
                    .clipShape(RoundedRectangle(cornerRadius: 6))
                    .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color.secondary.opacity(0.3)))
                    .accessibilityHidden(true)
                Text(L10n.text("LaneUIImageCoversCanvas"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                Text(background.image == nil ? L10n.text("LaneUIChooseBackdrop") : L10n.text("LaneUIMissingBackdrop"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            if viewModel.backgroundImageURL != nil {
                Button(L10n.text("StudioLabelRemove")) {
                    viewModel.removeBackgroundImage()
                }
                .accessibilityLabel(L10n.text("StudioLabelRemoveBackgroundImage"))
                .help(L10n.text("StudioLabelRemoveTheImageAndGoBackTo"))
                .disabled(!viewModel.isEditable)
            }
        }
    }

    @ViewBuilder
    private var screenPanel: some View {
        VStack(alignment: .leading, spacing: 8) {
            StudioSliderRow(
                title: L10n.text("StudioLabelCornerRadius"),
                value: screenStyle.cornerRadius,
                range: 0...0.2,
                step: 0.005,
                valueText: percentText(screenStyle.cornerRadius * 5),
                onChange: { viewModel.setScreenCornerRadius($0) },
                onEditingChanged: { gestureChanged($0) }
            )
            StudioSliderRow(
                title: L10n.text("StudioLabelShadow"),
                value: screenStyle.shadow,
                range: 0...1,
                step: 0.05,
                valueText: percentText(screenStyle.shadow),
                onChange: { viewModel.setScreenShadow($0) },
                onEditingChanged: { gestureChanged($0) }
            )
        }
        cropGroup(
            name: L10n.text("LaneUIScreenCrop"),
            isOpen: $isScreenCropOpen,
            insets: viewModel.editor?.screenCropInsets ?? StudioCropInsets(),
            set: { edge, value in viewModel.setScreenCropInset(edge, to: value) },
            reset: { viewModel.clearScreenCrop() }
        )
    }

    @ViewBuilder
    private var cameraPanel: some View {
        switch layout {
        case .screen:
            Text(L10n.text("StudioLabelTheCameraIsHiddenInTheScreen"))
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Button(L10n.text("StudioLabelShowScene"), systemImage: StudioSymbol.showScene) {
                viewModel.showInspectorPanel(.scene)
            }
        case .bubble:
            StudioInspectorSection(title: L10n.text("LaneUIPlacement")) {
                StudioLiveControls(editorState: viewModel.editorState) { bubblePlacementControls }
                placementNote
            }
            StudioInspectorSection(title: L10n.text("StudioLabelAppearance")) {
                bubbleShapeControls
                cameraStyleControls
            }
            cameraCropGroup
        case .sideBySide:
            StudioInspectorSection(title: L10n.text("LaneUIPlacement")) {
                sideBySideControls
                placementNote
            }
            StudioInspectorSection(title: L10n.text("StudioLabelAppearance")) {
                cameraStyleControls
            }
            cameraCropGroup
        case .camera:
            StudioInspectorSection(title: L10n.text("StudioLabelAppearance")) {
                cameraStyleControls
            }
            cameraCropGroup
        }
    }

    /// Where the camera is belongs to the scene, and how it looks to the whole video. Said once
    /// there is more than one scene for it to matter in.
    @ViewBuilder
    private var placementNote: some View {
        if viewModel.scenes.count > 1 {
            Text(L10n.text("StudioLabelPlacementIsSetForEachSceneAppearance"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private var bubblePlacementControls: some View {
        StudioSliderRow(
            title: L10n.text("StudioLabelSize"),
            value: scene.bubble.size,
            range: 0.08...0.6,
            step: 0.01,
            valueText: percentText(scene.bubble.size),
            onChange: { viewModel.setCameraBubbleSize($0) },
            onEditingChanged: { gestureChanged($0) }
        )
        Picker(L10n.text("StudioLabelPosition"), selection: anchorBinding) {
            ForEach(Self.anchors, id: \.self) { anchor in
                Text(StudioLaneText.anchor(anchor)).tag(anchor)
            }
        }
        .help(L10n.text("StudioLabelSnapsTheCameraToACornerDrag"))
        StudioSliderRow(
            title: L10n.text("LaneUIHorizontalOffset"),
            value: scene.bubble.offsetX,
            range: -1...1,
            step: 0.005,
            valueText: signedPercentText(scene.bubble.offsetX),
            onChange: { viewModel.setCameraBubbleOffsetX($0) },
            onEditingChanged: { gestureChanged($0) }
        )
        StudioSliderRow(
            title: L10n.text("LaneUIVerticalOffset"),
            value: scene.bubble.offsetY,
            range: -1...1,
            step: 0.005,
            valueText: signedPercentText(scene.bubble.offsetY),
            onChange: { viewModel.setCameraBubbleOffsetY($0) },
            onEditingChanged: { gestureChanged($0) }
        )
    }

    @ViewBuilder
    private var bubbleShapeControls: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("StudioLabelShape"))
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            StudioChoiceGrid(
                title: L10n.text("StudioLabelShape"),
                choices: Self.shapes,
                selection: camera.shape,
                name: { StyleSummary.cameraShape($0) },
                help: { L10n.format("LaneUIShapeHelp", StyleSummary.cameraShape($0)) },
                onSelect: { viewModel.setCameraShape($0) }
            ) { shape, isSelected in
                StudioCameraShapeGlyph(shape: shape, isSelected: isSelected)
            }
        }
        if camera.shape == .roundedRectangle {
            StudioSliderRow(
                title: L10n.text("StudioLabelCornerRadius"),
                value: camera.cornerRadius,
                range: 0...0.5,
                step: 0.01,
                valueText: percentText(camera.cornerRadius * 2),
                onChange: { viewModel.setCameraCornerRadius($0) },
                onEditingChanged: { gestureChanged($0) }
            )
        }
    }

    @ViewBuilder
    private var sideBySideControls: some View {
        Grid(alignment: .leading, horizontalSpacing: 10, verticalSpacing: 8) {
            GridRow {
                Text(L10n.text("LaneUISide"))
                    .foregroundStyle(.secondary)
                Picker(L10n.text("StudioLabelCameraSide"), selection: sideBinding) {
                    Text(L10n.text("StudioLabelLeftOrTop")).tag(StudioCameraSide.leading)
                    Text(L10n.text("StudioLabelRightOrBottom")).tag(StudioCameraSide.trailing)
                }
                .labelsHidden()
                .pickerStyle(.segmented)
                .help(L10n.text("LaneUISideHelp"))
            }
        }
        StudioSliderRow(
            title: L10n.text("LaneUICameraSize"),
            value: scene.split.cameraFraction,
            range: 0.15...0.6,
            step: 0.01,
            valueText: percentText(scene.split.cameraFraction),
            onChange: { viewModel.setCameraShare($0) },
            onEditingChanged: { gestureChanged($0) }
        )
        .help(L10n.text("StudioLabelHowMuchOfTheVideoTheCamera"))
    }

    @ViewBuilder
    private var cameraStyleControls: some View {
        Toggle(L10n.text("StudioLabelMirror"), isOn: mirrorBinding)
            .toggleStyle(.checkbox)
        // Above its choices, not beside them: beside its label the picker has less room than
        // it asks for.
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("StudioLabelBackground"))
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            Picker(L10n.text("StudioLabelCameraBackground"), selection: cutoutBinding) {
                ForEach(Self.cutouts, id: \.self) { cutout in
                    Text(StudioLaneText.cutout(cutout)).tag(cutout)
                }
            }
            .labelsHidden()
            .pickerStyle(.segmented)
            .help(L10n.text("LaneUICutoutHelp"))
        }
        if camera.cutout == .remove {
            Text(L10n.text("StudioLabelWithTheBackgroundRemovedTheCameraHas"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        StudioSliderRow(
            title: L10n.text("LaneUIBorder"),
            value: camera.borderWidth,
            range: 0...0.02,
            step: 0.001,
            valueText: percentText(camera.borderWidth * 50),
            onChange: { viewModel.setCameraBorderWidth($0) },
            onEditingChanged: { gestureChanged($0) }
        )
        StudioSliderRow(
            title: L10n.text("StudioLabelShadow"),
            value: camera.shadow,
            range: 0...1,
            step: 0.05,
            valueText: percentText(camera.shadow),
            onChange: { viewModel.setCameraShadow($0) },
            onEditingChanged: { gestureChanged($0) }
        )
    }

    private var cameraCropGroup: some View {
        cropGroup(
            name: L10n.text("LaneUICameraCrop"),
            isOpen: $isCameraCropOpen,
            insets: viewModel.editor?.cameraCropInsets ?? StudioCropInsets(),
            set: { edge, value in viewModel.setCameraCropInset(edge, to: value) },
            reset: { viewModel.clearCameraCrop() }
        )
    }

    /// Mute, a volume for the video's sound as a whole, and a volume for each kind of sound the
    /// recording has in a track of its own. A recording with everything in one track, or one
    /// that does not say, has Mute and the one volume.
    @ViewBuilder
    private var audioPanel: some View {
        StudioAudioInspector(viewModel: viewModel) { originalAudioControls }
    }

    @ViewBuilder private var originalAudioControls: some View {
        Toggle(L10n.text("StudioLabelMuteOriginalAudio"), isOn: muteBinding)
            .toggleStyle(.checkbox)
            .help(L10n.text("StudioLabelSilenceThisVideoClipWithoutMutingNarration"))
        StudioSliderRow(
            title: L10n.text("StudioSpeechVolume"),
            value: volume,
            range: 0...1,
            step: 0.05,
            valueText: percentText(volume),
            onChange: { viewModel.setVolume($0) },
            onEditingChanged: { gestureChanged($0) }
        )
        .disabled(isMuted)
        .help(L10n.text("StudioLabelHowLoudTheVideoSSoundIs"))
        if viewModel.editor?.hasSystemSoundTrack == true {
            StudioSliderRow(
                title: L10n.text("PlanUISystemAudio"),
                value: systemVolume,
                range: 0...1,
                step: 0.05,
                valueText: percentText(systemVolume),
                onChange: { viewModel.setSystemVolume($0) },
                onEditingChanged: { gestureChanged($0) }
            )
            .disabled(isMuted)
            .help(L10n.text("LaneUISystemAudioHelp"))
        }
        if viewModel.editor?.hasMicrophoneTrack == true {
            StudioSliderRow(
                title: L10n.text("StudioLabelMicrophone"),
                value: microphoneVolume,
                range: 0...1,
                step: 0.05,
                valueText: percentText(microphoneVolume),
                onChange: { viewModel.setMicrophoneVolume($0) },
                onEditingChanged: { gestureChanged($0) }
            )
            .disabled(isMuted)
            .help(L10n.text("LaneUIMicHelp"))
        }
    }

    /// What is true of the whole project and not of a part of the picture. Keeping the project is
    /// not an edit: Undo leaves it alone.
    @ViewBuilder
    private var projectPanel: some View {
        StudioInspectorSection(title: L10n.text("StudioExport")) {
            Toggle(L10n.text("StudioLabelTinyClipsBadge"), isOn: brandingBinding)
                .toggleStyle(.checkbox)
                .help(L10n.text("StudioLabelShowsTheTinyClipsBadgeInA"))
        }
        StudioInspectorSection(title: L10n.text("ExtraPrefStorage")) {
            Toggle(L10n.text("StudioLabelKeepThisProject"), isOn: keepsSourcesBinding)
                .toggleStyle(.checkbox)
                .help(L10n.text("LaneUIKeepHelp"))
            noteText(L10n.text("LaneUIKeepNote"))
        }
        StudioInspectorSection(title: L10n.text("LaneUIProjectFolder")) {
            Button {
                viewModel.saveProjectFolder()
            } label: {
                Label(L10n.text("StudioSaveProject"), systemImage: "square.and.arrow.down")
            }
            .disabled(!viewModel.canSaveProjectFolder)
            .help(L10n.text("LaneUISaveHelp"))
            Button(L10n.text("StudioSaveProjectAs")) {
                viewModel.saveProjectFolder(saveAs: true)
            }
            .disabled(!viewModel.canSaveProjectFolder)
            .help(L10n.text("LaneUISaveAsHelp"))
            noteText(viewModel.projectFolderHelp)
        }
        Divider()
        VStack(alignment: .leading, spacing: 8) {
            Button(role: .destructive) {
                viewModel.deleteProject()
            } label: {
                Label(L10n.text("StudioDeleteProject"), systemImage: "trash")
            }
            .disabled(!viewModel.canDeleteProject)
            .help(L10n.text("StudioLabelDeleteTheRecordingAndEveryEditAsks"))
            noteText(L10n.text("LaneUIDeleteNote"))
        }
    }

    private func noteText(_ text: String) -> some View {
        Text(text)
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func swatchGrid(title: String, presets: [ExportBackgroundPreset]) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title)
                .font(.caption)
                .foregroundStyle(.secondary)
            LazyVGrid(columns: Self.swatchColumns, alignment: .leading, spacing: 7) {
                ForEach(presets) { preset in
                    swatchButton(preset)
                }
            }
        }
    }

    private func swatchButton(_ preset: ExportBackgroundPreset) -> some View {
        let isSelected = background.preset == preset.id
        return Button {
            viewModel.applyBackgroundPreset(preset)
        } label: {
            BackgroundPresetSwatch(preset: preset, isSelected: isSelected)
        }
        .buttonStyle(.plain)
        .help(preset.label)
        .accessibilityLabel(L10n.format("LaneUIBackgroundName", preset.label))
        .accessibilityValue(StudioLaneText.selection(isSelected))
    }

    // MARK: Values

    private var scene: StudioScene { viewModel.editor?.currentScene ?? StudioScene() }
    private var camera: StudioCameraStyle { viewModel.project?.camera ?? StudioCameraStyle() }
    private var screenStyle: StudioScreenStyle { viewModel.project?.screen ?? StudioScreenStyle() }
    private var background: StudioBackground { viewModel.project?.canvas.background ?? StudioBackground() }
    private var canvasPadding: Double { viewModel.project?.canvas.padding ?? 0 }
    private var layout: StudioLayout { viewModel.editor?.effectiveLayout ?? .screen }
    private var isMuted: Bool { viewModel.project?.audio.muted ?? false }
    private var volume: Double { viewModel.editor?.volume ?? 1 }
    private var systemVolume: Double { viewModel.editor?.systemVolume ?? 1 }
    private var microphoneVolume: Double { viewModel.editor?.microphoneVolume ?? 1 }

    private func percentText(_ fraction: Double) -> String {
        StudioEditorModel.percentText(fraction)
    }

    private func signedPercentText(_ fraction: Double) -> String {
        StudioEditorModel.signedPercentText(fraction)
    }

    /// The four crop edges under a header that folds them away. Closed until a crop is set or
    /// the header is pressed, so a panel is not half crop sliders that are rarely moved.
    @ViewBuilder
    private func cropGroup(
        name: String,
        isOpen: Binding<Bool?>,
        insets: StudioCropInsets,
        set: @escaping (StudioCropEdge, Double) -> Void,
        reset: @escaping () -> Void
    ) -> some View {
        let open = isOpen.wrappedValue ?? !insets.isEmpty
        VStack(alignment: .leading, spacing: 8) {
            Button {
                isOpen.wrappedValue = !open
            } label: {
                HStack(spacing: 5) {
                    Image(systemName: "chevron.right")
                        .font(.caption2.weight(.bold))
                        .rotationEffect(.degrees(open ? 90 : 0))
                    Text(L10n.text("StudioLabelCrop"))
                        .font(.caption.weight(.semibold))
                    Spacer()
                    if !open, !insets.isEmpty {
                        Text(L10n.text("LaneUICropped"))
                            .font(.caption)
                    }
                }
                .foregroundStyle(.secondary)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel(name)
            .accessibilityValue(open ? L10n.text("SettingsExpanded") : L10n.text("SettingsCollapsed"))
            .accessibilityAddTraits(.isHeader)
            .help(open ? L10n.text("LaneUIHideCrop") : L10n.text("LaneUIShowCrop"))

            if open {
                // A group that a slider has moved an edge in stays open until its header closes
                // it. Open only because it came with a crop, it would close under the pointer
                // as the last edge is dragged back to 0.
                let keepOpenAndSet: (StudioCropEdge, Double) -> Void = { edge, value in
                    if isOpen.wrappedValue == nil {
                        isOpen.wrappedValue = true
                    }
                    set(edge, value)
                }
                cropSlider(L10n.text("LaneUILeft"), name: name, edge: .left, value: insets.left, set: keepOpenAndSet)
                cropSlider(L10n.text("StudioLabelTop"), name: name, edge: .top, value: insets.top, set: keepOpenAndSet)
                cropSlider(L10n.text("LaneUIRight"), name: name, edge: .right, value: insets.right, set: keepOpenAndSet)
                cropSlider(L10n.text("StudioLabelBottom"), name: name, edge: .bottom, value: insets.bottom, set: keepOpenAndSet)
                Button(L10n.text("StudioLabelResetCrop"), systemImage: StudioSymbol.resetCrop) {
                    reset()
                }
                .disabled(insets.isEmpty)
            }
        }
    }

    private func cropSlider(
        _ title: String,
        name: String,
        edge: StudioCropEdge,
        value: Double,
        set: @escaping (StudioCropEdge, Double) -> Void
    ) -> some View {
        StudioSliderRow(
            title: title,
            accessibilityTitle: L10n.format("LaneUICropEdge", name, title),
            value: value,
            range: 0...0.95,
            step: 0.01,
            valueText: percentText(value),
            onChange: { set(edge, $0) },
            onEditingChanged: { gestureChanged($0) }
        )
    }

    /// One slider drag is one undo step.
    private func gestureChanged(_ isEditing: Bool) {
        if isEditing {
            viewModel.beginGesture()
        } else {
            viewModel.endGesture()
        }
    }

    // MARK: Bindings

    private var backgroundStyleBinding: Binding<StudioBackgroundStyle> {
        Binding(
            get: { viewModel.backgroundStyleSelection },
            set: { viewModel.setBackgroundStyle($0) }
        )
    }

    private var backgroundPrimaryColorBinding: Binding<Color> {
        Binding(
            get: { color(fromHex: background.primary) },
            set: { viewModel.setBackgroundPrimaryColor($0) }
        )
    }

    private var backgroundSecondaryColorBinding: Binding<Color> {
        Binding(
            get: { color(fromHex: background.secondary ?? background.primary) },
            set: { viewModel.setBackgroundSecondaryColor($0) }
        )
    }

    private func color(fromHex hex: String) -> Color {
        let digits = hex.hasPrefix("#") ? String(hex.dropFirst()) : hex
        guard digits.count == 6, let rgb = UInt32(digits, radix: 16) else { return .black }
        return Color(
            .sRGB,
            red: Double((rgb >> 16) & 0xFF) / 255,
            green: Double((rgb >> 8) & 0xFF) / 255,
            blue: Double(rgb & 0xFF) / 255,
            opacity: 1
        )
    }

    private var anchorBinding: Binding<StudioAnchor> {
        Binding(
            get: { scene.bubble.anchor },
            set: { viewModel.setCameraAnchor($0) }
        )
    }

    private var sideBinding: Binding<StudioCameraSide> {
        Binding(
            get: { scene.split.cameraSide },
            set: { viewModel.setCameraSide($0) }
        )
    }

    private var mirrorBinding: Binding<Bool> {
        Binding(
            get: { camera.mirror },
            set: { viewModel.setCameraMirror($0) }
        )
    }

    private var cutoutBinding: Binding<StudioCameraCutout> {
        Binding(
            get: { camera.cutout },
            set: { viewModel.setCameraCutout($0) }
        )
    }

    private static let pointerSmoothings: [(value: Double, name: String)] = [
        (0, L10n.text("StudioLabelOff")), (0.25, L10n.text("LaneUILow")), (0.5, L10n.text("StudioLabelMedium")),
        (0.75, L10n.text("PlanUIHigh")), (1, L10n.text("LaneUIMax")),
    ]
    private static let pointerIdleDelays: [(value: Double, name: String)] = [
        (1, L10n.format("SetupSeconds", 1)), (2, L10n.format("SetupSeconds", 2)),
        (3, L10n.format("SetupSeconds", 3)), (5, L10n.format("SetupSeconds", 5)),
    ]

    @ViewBuilder
    private var pointerPanel: some View {
        if viewModel.drawsPointer {
            pointerGroup
        } else {
            Text(L10n.text("StudioLabelThisClipHasNoSeparatelyRecordedPointer")).settingsDescription()
        }
        let clicks = viewModel.project?.overlays.clicks ?? StudioClickOverlay()
        VStack(alignment: .leading, spacing: 8) {
            Toggle(L10n.text("StudioLabelClickHighlights"), isOn: clickRingsBinding)
                .toggleStyle(.checkbox)
                .help(L10n.text("LaneUIClickHelp"))
            if !viewModel.hasClicks {
                Text(L10n.text("StudioLabelThisClipHasNoRecordedClicks")).settingsDescription()
            }
            if clicks.enabled {
                VStack(alignment: .leading, spacing: 6) {
                    Text(L10n.text("StudioLabelStyle"))
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    StudioChoiceGrid(
                        title: L10n.text("LaneUIClickStyle"),
                        choices: StudioClickStyle.allCases,
                        selection: clicks.style,
                        name: { StudioLaneText.clickStyle($0) },
                        help: { L10n.format("LaneUIClickStyleHelp", StudioLaneText.clickStyle($0)) },
                        onSelect: { viewModel.setClickStyle($0) }
                    ) { style, _ in
                        StudioClickStyleGlyph(style: style, color: clicks.color)
                    }
                }
                Button {
                    draftRingColor = color(fromHex: clicks.color)
                    choosingRingColor = true
                } label: {
                    HStack {
                        Circle().stroke(color(fromHex: clicks.color), lineWidth: 3).frame(width: 12, height: 12)
                        Text(L10n.text("LaneUIChooseColor"))
                    }
                }
                .accessibilityLabel(L10n.text("StudioLabelChooseClickHighlightColor"))
                .accessibilityValue(clicks.color)
                .popover(isPresented: $choosingRingColor) {
                    VStack(alignment: .leading, spacing: 10) {
                        ColorPicker(L10n.text("LaneUIHighlightColor"), selection: $draftRingColor, supportsOpacity: false)
                        HStack {
                            Button(L10n.text("StudioCancel")) { choosingRingColor = false }
                            Button(L10n.text("StudioLabelApplyColor")) {
                                viewModel.setClickRingColor(draftRingColor)
                                choosingRingColor = false
                            }.buttonStyle(.borderedProminent)
                        }
                    }.padding()
                }
                ringNumber(L10n.text("LaneUISizePt"), \.size, range: StudioStyle.clickSizeRange, step: 5)
                if clicks.style.usesStrokeWidth {
                    ringNumber(L10n.text("LaneUIStrokePt"), \.strokeWidth, range: StudioStyle.clickStrokeWidthRange, step: 0.5)
                }
                ringNumber(L10n.text("LaneUIOpacityPercent"), \.opacity, range: StudioStyle.clickOpacityRange, step: 0.05, scale: 100)
                ringNumber(L10n.text("LaneUIDurationSeconds"), \.duration, range: StudioStyle.clickDurationRange, step: 0.05)
            }
        }
        .disabled(viewModel.isFlatTimelineClip)
    }

    private func ringNumber(_ label: String, _ key: WritableKeyPath<StudioClickOverlay, Double>,
                            range: ClosedRange<Double>, step: Double, scale: Double = 1) -> some View {
        let value = Binding<Double>(
            get: { (viewModel.project?.overlays.clicks ?? StudioClickOverlay())[keyPath: key] * scale },
            set: { viewModel.setClickRing(key, to: $0 / scale) }
        )
        return HStack {
            Text(label)
            Spacer()
            TextField(label, value: value, format: .number.precision(.fractionLength(0...2)))
                .labelsHidden()
                .multilineTextAlignment(.trailing)
                .frame(width: 64)
                .accessibilityLabel(L10n.format("LaneUIClickValue", label))
            Stepper(label, value: value, in: (range.lowerBound * scale)...(range.upperBound * scale), step: step * scale)
                .labelsHidden()
                .accessibilityLabel(L10n.format("LaneUIClickValue", label))
        }
    }

    /// The pointer Studio draws for a recording made without it. The size slider uses the gesture
    /// fast path; each of the other choices is one edit.
    @ViewBuilder
    private var pointerGroup: some View {
        let cursor = viewModel.project?.overlays.cursor ?? StudioCursorOverlay()
        VStack(alignment: .leading, spacing: 8) {
            Toggle(L10n.text("StudioLabelShowPointer"), isOn: Binding(
                get: { cursor.enabled },
                set: { viewModel.setCursorOverlayEnabled($0) }
            ))
            .toggleStyle(.checkbox)
            .help(L10n.text("StudioLabelDrawsTheMousePointerOverTheRecording"))
            Group {
                StudioSliderRow(
                    title: L10n.text("StudioLabelSize"),
                    accessibilityTitle: L10n.text("ShotToolsPointerSize"),
                    value: StudioPointerSizeScale.position(for: cursor.size),
                    range: 0...Double(StudioPointerSizeScale.lastPosition),
                    step: 1,
                    valueText: StudioPointerSizeScale.text(for: cursor.size),
                    onChange: { viewModel.setCursorOverlaySize(StudioPointerSizeScale.size(at: $0)) },
                    onEditingChanged: { gestureChanged($0) }
                )
                .help(L10n.text("StudioLabel25To1000100IsAsBig"))
                Button(L10n.text("StudioLabelResetTo100"), systemImage: StudioSymbol.resetCrop) {
                    viewModel.setCursorOverlaySize(1)
                }
                .accessibilityLabel(L10n.text("StudioLabelResetPointerSizeTo100"))
                .disabled(cursor.size == 1)
                pointerPicker(
                    L10n.text("StudioLabelSmoothing"),
                    value: cursor.smoothing,
                    presets: Self.pointerSmoothings,
                    custom: { percentText($0) },
                    set: { viewModel.setCursorOverlaySmoothing($0) }
                )
                .help(L10n.text("LaneUISmoothingHelp"))
                Toggle(L10n.text("StudioLabelBounceOnClick"), isOn: Binding(
                    get: { cursor.clickBounce },
                    set: { viewModel.setCursorClickBounce($0) }
                ))
                .toggleStyle(.checkbox)
                .help(L10n.text("SavedStyleBounceHelp"))
                if cursor.clickBounce {
                    pointerBouncePicker(cursor.clickBounceStyle)
                    StudioSliderRow(
                        title: L10n.text("StudioLabelBounceAmount"),
                        accessibilityTitle: L10n.text("LaneUIBounceAmount"),
                        value: StudioPointer.clampedBounceAmount(cursor.clickBounceAmount),
                        range: StudioPointer.smallestBounceAmount...StudioPointer.largestBounceAmount,
                        step: 0.01,
                        valueText: percentText(StudioPointer.clampedBounceAmount(cursor.clickBounceAmount)),
                        onChange: { viewModel.setCursorClickBounceAmount($0) },
                        onEditingChanged: { gestureChanged($0) }
                    )
                    .help(L10n.text("LaneUIBounceHelp"))
                    Button(L10n.text("StudioLabelResetTo35"), systemImage: "arrow.counterclockwise") {
                        viewModel.setCursorClickBounceAmount(StudioCursorOverlay.defaultClickBounceAmount)
                    }
                    .accessibilityLabel(L10n.text("LaneUIResetBounce"))
                    .disabled(abs(StudioPointer.clampedBounceAmount(cursor.clickBounceAmount)
                                  - StudioCursorOverlay.defaultClickBounceAmount) < 0.005)
                }
                Toggle(L10n.text("StudioLabelHideWhenIdle"), isOn: Binding(
                    get: { cursor.hideWhenIdle },
                    set: { viewModel.setCursorOverlayHideWhenIdle($0) }
                ))
                .toggleStyle(.checkbox)
                .help(L10n.text("StudioLabelFadesThePointerOutWhileItRests"))
                pointerPicker(
                    L10n.text("StudioLabelIdleDelay"),
                    value: cursor.idleDelay,
                    presets: Self.pointerIdleDelays,
                    custom: { StudioLaneText.duration($0) },
                    set: { viewModel.setCursorOverlayIdleDelay($0) }
                )
                .disabled(!cursor.hideWhenIdle)
                .help(L10n.text("LaneUIIdleHelp"))
            }
            .disabled(!cursor.enabled)
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.text("StudioLabelPointer"))
    }

    /// How the pointer reacts to a click: it grows (Pop), shrinks (Press) or springs back.
    private func pointerBouncePicker(_ style: StudioClickBounceStyle) -> some View {
        Picker(L10n.text("StudioLabelBounceStyle"), selection: Binding(
            get: { style },
            set: { viewModel.setCursorClickBounceStyle($0) }
        )) {
            ForEach(StudioClickBounceStyle.allCases, id: \.self) { choice in
                Text(StudioLaneText.bounceStyle(choice)).tag(choice)
            }
        }
        .pickerStyle(.menu)
        .accessibilityLabel(L10n.text("StudioLabelPointerBounceStyle"))
        .help(L10n.text("SavedStyleBounceStylesHelp"))
    }

    /// A menu of preset values. A stored value that matches none shows as Custom rather than
    /// being snapped to a preset.
    private func pointerPicker(
        _ title: String,
        value: Double,
        presets: [(value: Double, name: String)],
        custom: (Double) -> String,
        set: @escaping (Double) -> Void
    ) -> some View {
        let isPreset = presets.contains { $0.value == value }
        return Picker(title, selection: Binding(get: { value }, set: set)) {
            ForEach(presets, id: \.value) { preset in
                Text(preset.name).tag(preset.value)
            }
            if !isPreset {
                Text(L10n.format("LaneUICustomValue", custom(value))).tag(value)
            }
        }
        .pickerStyle(.menu)
        .accessibilityLabel(L10n.format("LaneUIPointerValue", title))
    }

    private var clickRingsBinding: Binding<Bool> {
        Binding(
            get: { viewModel.project?.overlays.clicks.enabled ?? false },
            set: { viewModel.setClickRingsEnabled($0) }
        )
    }

    private var brandingBinding: Binding<Bool> {
        Binding(
            get: { viewModel.project?.overlays.branding ?? false },
            set: { viewModel.setBrandingEnabled($0) }
        )
    }

    private var muteBinding: Binding<Bool> {
        Binding(
            get: { viewModel.project?.audio.muted ?? false },
            set: { viewModel.setMuted($0) }
        )
    }

    private var keepsSourcesBinding: Binding<Bool> {
        Binding(
            get: { viewModel.keepsSources },
            set: { viewModel.setKeepsSources($0) }
        )
    }
}

struct StudioInspectorSection<Content: View>: View {
    let title: String
    @ViewBuilder let content: () -> Content

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title)
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
                .accessibilityAddTraits(.isHeader)
            content()
        }
    }
}

/// A labelled slider. Values snap to `step` without a tick mark for every step, and
/// `onEditingChanged` reports the start and end of a drag so it can be a single undo step.
struct StudioSliderRow: View {
    let title: String
    /// What VoiceOver calls the slider, when the title alone leans on the heading over it.
    var accessibilityTitle: String?
    let value: Double
    let range: ClosedRange<Double>
    let step: Double
    let valueText: String
    /// What VoiceOver reads for the value, when `valueText` is abbreviated.
    var accessibilityValueText: String?
    let onChange: (Double) -> Void
    let onEditingChanged: (Bool) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text(title)
                Spacer()
                Text(valueText)
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
            }
            .accessibilityHidden(true)
            // No `step:` here: AppKit would draw a tick mark for every step, hundreds on the
            // finer sliders. The binding snaps instead.
            Slider(value: binding, in: range, onEditingChanged: onEditingChanged)
                .controlSize(.small)
                .accessibilityLabel(accessibilityTitle ?? title)
                .accessibilityValue(accessibilityValueText ?? valueText)
        }
    }

    private var binding: Binding<Double> {
        Binding(
            get: { min(max(value, range.lowerBound), range.upperBound) },
            set: { newValue in
                let snapped = StudioEditorModel.snapped(newValue, toStep: step)
                onChange(min(max(snapped, range.lowerBound), range.upperBound))
            }
        )
    }
}

/// Choices shown as tiles, two to a row, each a small picture over its name. Used where a
/// segmented picker would need more width than the inspector has: a segmented picker given less
/// than it asks for is laid out at one width and then the other, and the panel jumps with it.
struct StudioChoiceGrid<Value: Hashable, Glyph: View>: View {
    let title: String
    let choices: [Value]
    let selection: Value
    let name: (Value) -> String
    let help: (Value) -> String
    let onSelect: (Value) -> Void
    @ViewBuilder let glyph: (Value, Bool) -> Glyph

    var body: some View {
        LazyVGrid(columns: StudioChoiceTileMetrics.columns, spacing: StudioChoiceTileMetrics.spacing) {
            ForEach(choices, id: \.self) { choice in
                let isSelected = choice == selection
                StudioChoiceTile(name: name(choice), isSelected: isSelected, action: { onSelect(choice) }) {
                    glyph(choice, isSelected)
                }
                .help(help(choice))
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(title)
    }
}

private enum StudioChoiceTileMetrics {
    static let spacing: CGFloat = 8
    static let columns = [GridItem(.flexible(), spacing: spacing), GridItem(.flexible(), spacing: spacing)]
    static let glyphHeight: CGFloat = 24
    static let cornerRadius: CGFloat = 9
}

private struct StudioChoiceTile<Glyph: View>: View {
    let name: String
    let isSelected: Bool
    let action: () -> Void
    @ViewBuilder let glyph: () -> Glyph

    @Environment(\.isEnabled) private var isEnabled
    @State private var isHovered = false

    private var tileShape: RoundedRectangle {
        RoundedRectangle(cornerRadius: StudioChoiceTileMetrics.cornerRadius, style: .continuous)
    }

    private var fill: Color {
        if isSelected { return Color.accentColor.opacity(0.16) }
        return Color.primary.opacity(isHovered && isEnabled ? 0.09 : 0.05)
    }

    var body: some View {
        Button(action: action) {
            VStack(spacing: 5) {
                glyph()
                    .frame(height: StudioChoiceTileMetrics.glyphHeight)
                Text(name)
                    .font(.caption)
                    .foregroundStyle(isSelected ? .primary : .secondary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.85)
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 8)
            .padding(.horizontal, 5)
            .background(tileShape.fill(fill))
            .overlay(tileShape.strokeBorder(isSelected ? Color.accentColor : Color.clear, lineWidth: 2))
            .contentShape(tileShape)
            .opacity(isEnabled ? 1 : 0.5)
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .accessibilityLabel(name)
        .accessibilityValue(StudioLaneText.selection(isSelected))
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

/// The camera's shape, drawn as the video draws it.
struct StudioCameraShapeGlyph: View {
    let shape: StudioCameraShape
    let isSelected: Bool

    private var color: Color { isSelected ? .accentColor : .secondary }

    var body: some View {
        outline
            .frame(width: 22, height: 22)
            .accessibilityHidden(true)
    }

    @ViewBuilder
    private var outline: some View {
        switch shape {
        case .circle:
            Circle().fill(color.opacity(0.25)).overlay(Circle().strokeBorder(color, lineWidth: 1.5))
        case .roundedRectangle:
            let rounded = RoundedRectangle(cornerRadius: 6)
            rounded.fill(color.opacity(0.25)).overlay(rounded.strokeBorder(color, lineWidth: 1.5))
        case .squircle:
            StudioSquircle().fill(color.opacity(0.25)).overlay(StudioSquircle().stroke(color, lineWidth: 1.5).padding(0.75))
        case .rectangle:
            Rectangle().fill(color.opacity(0.25)).overlay(Rectangle().strokeBorder(color, lineWidth: 1.5))
        }
    }
}

/// A click highlight in one style, drawn from the shapes the video draws at a fixed moment of
/// its life, in the project's click color.
struct StudioClickStyleGlyph: View {
    let style: StudioClickStyle
    let color: String

    private static let thumbnailSize: CGFloat = 11
    private static let thumbnailStroke: CGFloat = 1.5

    /// How far into its time each style reads best at this size.
    private var progress: Double {
        switch style {
        case .ring: return 0.3
        case .ripple: return 0.5
        case .pulse: return 0.3
        case .target: return 0.3
        case .burst: return 0.3
        case .confetti: return 0.3
        }
    }

    var body: some View {
        Canvas { context, size in
            let primitives = StudioRenderGeometry.clickPrimitives(
                style: style,
                center: CGPoint(x: size.width / 2, y: size.height / 2),
                progress: progress,
                size: Self.thumbnailSize,
                strokeWidth: Self.thumbnailStroke,
                opacity: 1,
                clickTime: 1.234
            )
            let effect = StudioRenderClickEffect(style: style, primitives: primitives)
            StudioStyleSample.drawClickEffect(effect, color: color, in: &context)
        }
        .frame(width: 40, height: 24)
        .accessibilityHidden(true)
    }
}

/// A squircle with the curve the video's camera has.
private struct StudioSquircle: Shape {
    func path(in rect: CGRect) -> Path {
        let points = StudioRenderGeometry.squirclePoints(
            in: StudioRect(x: rect.minX, y: rect.minY, width: rect.width, height: rect.height)
        )
        var path = Path()
        path.addLines(points)
        path.closeSubpath()
        return path
    }
}

// MARK: - Inspector Rail

enum StudioInspectorMetrics {
    static let panelWidth: CGFloat = 279
    static let contentInset: CGFloat = 12
    static let contentWidth: CGFloat = panelWidth - 2 * contentInset
    /// Wide enough for the longest panel name, Background, under its symbol.
    static let railWidth: CGFloat = 72
}

/// The buttons down the inspector's edge, one for each panel. The panel on show is marked, and a
/// line is drawn between the groups: the look of the picture, the edits along the timeline, and
/// the rest.
private struct StudioInspectorRail: View {
    @ObservedObject var viewModel: StudioViewModel
    let selection: StudioInspectorPanel
    @FocusState private var isToggleFocused: Bool

    var body: some View {
        let groups = StudioInspectorPanel.groups(hasCamera: viewModel.hasCamera)
        VStack(spacing: 0) {
            Button {
                viewModel.toggleInspector()
            } label: {
                Image(systemName: viewModel.isInspectorExpanded ? "chevron.right" : "chevron.left")
                    .frame(width: 28, height: 24)
            }
            .buttonStyle(.borderless)
            .padding(.vertical, 5)
            .focused($isToggleFocused)
            .help(viewModel.inspectorToggleLabel)
            .accessibilityLabel(viewModel.inspectorToggleLabel)
            .accessibilityIdentifier("StudioInspectorToggle")
            .onChange(of: viewModel.wantsInspector) { _, wanted in
                if !wanted { isToggleFocused = true }
            }
            GeometryReader { geometry in
                let count = groups.reduce(0) { $0 + $1.count }
                let room = geometry.size.height - 6 - CGFloat(groups.count - 1) * 7
                let height = min(46, max(24, (room / CGFloat(count)).rounded(.down)))
                ScrollViewReader { proxy in
                    ScrollView {
                        VStack(spacing: 0) {
                            ForEach(Array(groups.enumerated()), id: \.offset) { index, group in
                                if index > 0 {
                                    Divider().padding(.horizontal, 14).padding(.vertical, 3)
                                }
                                ForEach(group) { panel in
                                    StudioInspectorRailButton(panel: panel, isSelected: panel == selection, height: height) {
                                        viewModel.showInspectorPanel(panel)
                                    }
                                    .id(panel)
                                }
                            }
                        }
                        .padding(.horizontal, 4)
                        .padding(.vertical, 3)
                    }
                    .scrollBounceBehavior(.basedOnSize)
                    .onChange(of: selection) { _, panel in proxy.scrollTo(panel) }
                    .onChange(of: height) { _, _ in proxy.scrollTo(selection) }
                }
            }
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.text("StudioLabelInspectorPanels"))
    }
}

private struct StudioInspectorRailButton: View {
    let panel: StudioInspectorPanel
    let isSelected: Bool
    let height: CGFloat
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            VStack(spacing: height >= 38 ? 3 : 0) {
                if height >= 32 {
                    Image(systemName: panel.symbolName)
                        .font(.system(size: height >= 38 ? 15 : 13))
                        .foregroundStyle(isSelected ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.secondary))
                }
                Text(panel.studioTitle)
                    .font(.caption2.weight(isSelected ? .semibold : .regular))
                    .lineLimit(1)
                    .minimumScaleFactor(0.9)
                    .foregroundStyle(isSelected ? AnyShapeStyle(.primary) : AnyShapeStyle(.secondary))
            }
            .frame(maxWidth: .infinity)
            .frame(minHeight: height - 2)
            .background {
                RoundedRectangle(cornerRadius: 7)
                    .fill(fill)
            }
            .padding(.vertical, 1)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .help(panel.studioSummary)
        .accessibilityLabel(panel.studioTitle)
        .accessibilityHint(panel.studioSummary)
        .accessibilityAddTraits(isSelected ? [.isSelected] : [])
    }

    private var fill: Color {
        if isSelected {
            return Color.accentColor.opacity(0.16)
        }
        return isHovering ? Color.primary.opacity(0.06) : Color.clear
    }
}

// MARK: - Timeline

struct StudioTimeWindow: Equatable {
    var start = 0.0
    var span = 0.0
    var duration = 0.0

    func time(at x: CGFloat, usable: CGFloat) -> Double {
        time(Double((x - StudioTimelineMetrics.edgeInset) / usable))
    }

    func x(_ time: Double, usable: CGFloat) -> CGFloat {
        StudioTimelineMetrics.edgeInset + CGFloat(fraction(time)) * usable
    }

    // Leave clipped handles outside the viewport without laying out hour-wide blocks.
    func blockX(_ time: Double, usable: CGFloat) -> CGFloat {
        min(usable + 2 * StudioTimelineMetrics.edgeInset + 48, max(-48, x(time, usable: usable)))
    }

    var canScrollBack: Bool { start > 0 }
    var canScrollForward: Bool { start < duration - span }
    func fraction(_ time: Double) -> Double { span > 0 ? (time - start) / span : 0 }
    func time(_ fraction: Double) -> Double { start + min(1, max(0, fraction)) * span }

    // Each scrub tick moves at most 2% of a page. Slow down as the pointer leaves the edge.
    func scrubStep(offset: CGFloat, width: CGFloat) -> Double {
        guard width > 0, span > 0 else { return 0 }
        let edge = min(24, width / 4)
        let distance = offset < edge ? offset - edge : max(0, offset - (width - edge))
        let pages = min(1, max(-1, Double(distance / edge))) * 0.02
        return min((duration - span - start) / span, max(-start / span, pages))
    }

    mutating func scroll(_ pages: Double) {
        start = min(duration - span, max(0, start + pages * span))
    }

    mutating func zoom(duration: Double, level: Double, playhead: Double, pointer: Double?) {
        guard duration.isFinite, duration > 0 else { self = StudioTimeWindow(); return }
        let next = min(duration, max(2, duration / exp2(level)))
        let at = fraction(playhead)
        let anchor = pointer ?? ((0...1).contains(at) ? at : 0.5)
        start = min(duration - next, max(0, start + (span - next) * min(1, max(0, anchor))))
        span = next
        self.duration = duration
    }

    mutating func reveal(_ time: Double, playing: Bool) {
        let position = fraction(time)
        guard !(0...1).contains(position) else { return }
        scroll(position - (playing || position < 0 ? 0.1 : 0.9))
    }
}

struct StudioTimelinePositionState: Equatable {
    var clip: String?
    var duration = 0.0
    var projectDuration = 0.0
    var playhead = 0.0
    var projectPlayhead = 0.0
    var playing = false
}

// The two clocks share a zoom level, never a time origin: narration survives cuts and clip changes.
struct StudioTimelineViewport: Equatable {
    private var scrolledAway = false
    private(set) var source = StudioTimeWindow()
    private(set) var narration = StudioTimeWindow()
    private var requestedLevel = 0.0
    var level: Double { min(requestedLevel, maximum) }
    var maximum: Double { log2(max(2, source.duration, narration.duration) / 2) }

    mutating func update(from old: StudioTimelinePositionState, to current: StudioTimelinePositionState, dragging: Bool = false) {
        let clipChanged = old.clip != current.clip
        let moved = clipChanged || old.playhead != current.playhead || old.projectPlayhead != current.projectPlayhead
        let started = current.playing && !old.playing
        let resized = source.duration != current.duration || narration.duration != current.projectDuration
        if clipChanged { source = StudioTimeWindow() }
        if resized || clipChanged { projectWindows(at: current, pointer: nil) }
        if dragging { return }
        if started || (moved && !current.playing) { scrolledAway = false }
        if !scrolledAway && (moved || started || resized) {
            source.reveal(current.playhead, playing: current.playing)
            narration.reveal(current.projectPlayhead, playing: current.playing)
        } else if clipChanged {
            source.reveal(current.playhead, playing: false)
        }
    }

    mutating func zoom(_ value: Double, at current: StudioTimelinePositionState, pointer: Double? = nil) {
        requestedLevel = min(maximum, max(0, value))
        projectWindows(at: current, pointer: pointer)
        if level == 0 { scrolledAway = false }
    }

    private mutating func projectWindows(at current: StudioTimelinePositionState, pointer: Double?) {
        source.zoom(duration: current.duration, level: requestedLevel, playhead: current.playhead, pointer: pointer)
        narration.zoom(duration: current.projectDuration, level: requestedLevel, playhead: current.projectPlayhead, pointer: pointer)
    }

    mutating func revealSelection(start: Double, end: Double, projectTime: Bool) {
        let window = projectTime ? narration : source
        guard end <= window.start || start >= window.start + window.span else { return }
        let target = start + min((end - start) / 2, window.span / 2)
        if projectTime { narration.reveal(target, playing: false) }
        else { source.reveal(target, playing: false) }
    }

    mutating func pan(_ pages: Double) {
        let before = self
        source.scroll(pages)
        narration.scroll(pages)
        if self != before { scrolledAway = true }
    }
}

enum StudioLaneText {
    static func cutout(_ choice: StudioCameraCutout) -> String {
        switch choice {
        case .none: L10n.text("SavedStyleKeep")
        case .blur: L10n.text("StudioLabelBlur")
        case .remove: L10n.text("StudioLabelRemove")
        }
    }

    static func clickStyle(_ style: StudioClickStyle) -> String {
        switch style {
        case .ring: L10n.text("SavedStyleRing")
        case .ripple: L10n.text("SavedStyleRipple")
        case .pulse: L10n.text("SavedStylePulse")
        case .target: L10n.text("SavedStyleTarget")
        case .burst: L10n.text("SavedStyleBurst")
        case .confetti: L10n.text("SavedStyleConfetti")
        }
    }

    static func bounceStyle(_ style: StudioClickBounceStyle) -> String {
        switch style {
        case .pop: L10n.text("SavedStylePop")
        case .press: L10n.text("SavedStylePress")
        case .spring: L10n.text("SavedStyleSpring")
        }
    }

    static func title(_ lane: StudioTimelineLane) -> String {
        switch lane {
        case .scene: L10n.text("LaneUISceneLane")
        case .zoom: L10n.text("LaneUIZoomLane")
        case .cut: L10n.text("LaneUICutLane")
        case .speed: L10n.text("LaneUISpeedLane")
        case .annotate: L10n.text("LaneUIAnnotationLane")
        case .silence: L10n.text("LaneUISilenceLane")
        }
    }

    static func anchor(_ anchor: StudioAnchor) -> String {
        switch anchor {
        case .topLeft: L10n.text("VidPrefTopLeft")
        case .topRight: L10n.text("VidPrefTopRight")
        case .bottomLeft: L10n.text("VidPrefBottomLeft")
        case .bottomRight: L10n.text("VidPrefBottomRight")
        }
    }

    static func selection(_ selected: Bool) -> String {
        selected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected")
    }

    static func seconds(_ seconds: Double) -> String {
        L10n.format("LaneUISeconds", seconds.isFinite ? seconds : 0)
    }

    static func duration(_ seconds: Double) -> String {
        L10n.format("LaneUIDuration", seconds.isFinite ? max(0, seconds) : 0)
    }

    static func range(_ start: Double, _ end: Double) -> String {
        L10n.format("LaneUIRange", start.isFinite ? start : 0, end.isFinite ? end : 0)
    }

    static func layout(_ layout: StudioLayout) -> String {
        switch layout {
        case .screen: L10n.text("LaneUIScreenOnly")
        case .bubble: L10n.text("LaneUIWithBubble")
        case .sideBySide: L10n.text("LaneUISideBySide")
        case .camera: L10n.text("LaneUICameraOnly")
        }
    }
}

enum StudioTimelineMetrics {
    static let edgeInset: CGFloat = 12
    static let iconColumnWidth: CGFloat = 24
}

private extension View {
    func studioLaneLabel(_ title: String, symbol: String) -> some View {
        HStack(spacing: 0) {
            Image(systemName: symbol)
                .font(.body)
                .foregroundStyle(.secondary)
                .frame(width: StudioTimelineMetrics.iconColumnWidth)
                .help(title)
                .accessibilityHidden(true)
            self
        }
    }
}

/// The handles at the two ends of a block on the zoom, cut, or speed lane: what is dragged to
/// change when the block starts or stops. A block with room has them inside its ends, faint
/// until the pointer is over the block or the block is selected. A narrower block gets them
/// outside its ends while it is selected. `StudioEditorModel.laneBlockPart` says what a press
/// takes hold of; this draws the same places and shows the resize pointer over them. The Start
/// and End rows of the inspector do the same without a pointer, so VoiceOver passes these by.
struct StudioLaneBlockHandles: View {
    let blockWidth: CGFloat
    let height: CGFloat
    /// What a handle outside the block is filled with: the block's own fill while selected.
    let fill: Color
    /// The color of what is written on the block.
    let foreground: Color
    let isSelected: Bool
    let isHovering: Bool

    private static let cornerRadius: CGFloat = 4

    var body: some View {
        let handle = CGFloat(StudioEditorModel.laneHandleWidth)
        let outset = CGFloat(StudioEditorModel.laneHandleOutset(blockWidth: Double(blockWidth), isSelected: isSelected))

        HStack(spacing: 0) {
            if outset > 0 {
                outsideHandle(width: handle, isStart: true)
                Spacer(minLength: 0)
                outsideHandle(width: handle, isStart: false)
            } else if StudioEditorModel.laneBlockHasInsideHandles(blockWidth: Double(blockWidth)) {
                insideHandle(width: handle, isStart: true)
                Spacer(minLength: 0)
                insideHandle(width: handle, isStart: false)
            }
        }
        .frame(width: blockWidth + outset * 2, height: height)
        .accessibilityHidden(true)
    }

    private func insideHandle(width: CGFloat, isStart: Bool) -> some View {
        endShape(isStart: isStart)
            .fill(foreground.opacity(isSelected || isHovering ? 0.16 : 0))
            .overlay { grip(opacity: isSelected ? 0.95 : (isHovering ? 0.8 : 0.45)) }
            .frame(width: width, height: height)
            .contentShape(Rectangle())
            .pointerStyle(.columnResize)
            .help(isStart ? L10n.text("LaneUIStartHandle") : L10n.text("LaneUIEndHandle"))
    }

    private func outsideHandle(width: CGFloat, isStart: Bool) -> some View {
        endShape(isStart: isStart)
            .fill(fill)
            .overlay { grip(opacity: 0.95) }
            .frame(width: width - 1, height: height)
            .padding(isStart ? .trailing : .leading, 1)
            .contentShape(Rectangle())
            .pointerStyle(.columnResize)
            .help(isStart ? L10n.text("LaneUIStartHandle") : L10n.text("LaneUIEndHandle"))
    }

    private func grip(opacity: Double) -> some View {
        Capsule()
            .fill(foreground.opacity(opacity))
            .frame(width: 2, height: max(4, height / 2))
    }

    /// Rounded on the side that is the block's own end.
    private func endShape(isStart: Bool) -> UnevenRoundedRectangle {
        let radius = Self.cornerRadius
        return UnevenRoundedRectangle(
            topLeadingRadius: isStart ? radius : 0,
            bottomLeadingRadius: isStart ? radius : 0,
            bottomTrailingRadius: isStart ? 0 : radius,
            topTrailingRadius: isStart ? 0 : radius
        )
    }
}

private struct StudioTimelineToggle: View {
    @ObservedObject var viewModel: StudioViewModel
    @FocusState private var isToggleFocused: Bool

    var body: some View {
        Button {
            viewModel.toggleTimeline()
        } label: {
            HStack(spacing: 6) {
                if !viewModel.isTimelineExpanded { Text(L10n.text("LaneUITimeline")) }
                Image(systemName: viewModel.isTimelineExpanded ? "chevron.down" : "chevron.up")
                    .frame(width: 12)
            }
            .font(.caption)
            .padding(.horizontal, 8)
            .frame(height: 22)
            .contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .focused($isToggleFocused)
        .help(L10n.format("LaneUIToggleHelp", viewModel.timelineToggleLabel))
        .accessibilityLabel(viewModel.timelineToggleLabel)
        .accessibilityIdentifier("StudioTimelineToggle")
        .onChange(of: viewModel.isTimelineExpanded) { _, expanded in
            if !expanded { isToggleFocused = true }
        }
    }
}

/// A press on a block of the zoom, cut, or speed lane. While it is dragged the lane draws where the
/// block would go, from `draft`, and the project is edited once, when the drag is let go. Editing
/// on every move refreshed the whole editor and the preview each time, which made dragging lag.
struct StudioLaneBlockDrag<Item: Equatable>: Equatable {
    let index: Int
    let part: StudioLaneBlockPart
    /// The item when the press began. The drag is measured from it, so it does not add up rounding
    /// from one step to the next, and the edit on release is made only while it is still there.
    let original: Item
    let start: Double
    let end: Double
    var hasMoved = false
    /// Where the block is drawn, as the pointer last had it somewhere the block can go. Nil until
    /// then.
    var draft: StudioTimeRange?
    /// The time the pointer had the pressed part at when `draft` was worked out. The edit on
    /// release is made with this time, so the model puts the block exactly where it was drawn.
    var draftTime: Double?

    /// The time the pointer has the pressed part at, `delta` seconds from where it began.
    func time(delta: Double) -> Double {
        (part == .end ? end : start) + delta
    }

    /// Where the drag's guide is: at the dragged edge of the draft, once one is drawn.
    var guideTime: Double? { draft.map { StudioDragGuide.edge(of: part, start: $0.start, end: $0.end) } }
}

struct StudioDragTiming: View {
    let range: StudioTimeRange
    let part: StudioLaneBlockPart
    let window: StudioTimeWindow
    let usable: CGFloat

    var body: some View {
        let handle = min(usable, max(0, CGFloat(window.fraction(part == .end ? range.end : range.start)) * usable))
        let after = handle < usable / 2
        Text(L10n.format("LaneUIDragTime", range.start, range.end))
            .font(.caption.monospacedDigit()).foregroundStyle(.primary)
            .padding(.horizontal, 5).padding(.vertical, 1)
            .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 4))
            .fixedSize()
            .frame(width: usable, alignment: after ? .leading : .trailing)
            .offset(x: StudioTimelineMetrics.edgeInset + (after ? handle + 12 : handle - usable - 12))
            .allowsHitTesting(false).accessibilityHidden(true)
    }
}

/// The guide of the drag going on anywhere on the timeline. The rows are given it through the
/// environment without observing it; only `StudioDragGuideLine` does, so a drag redraws one line
/// in each row rather than the rows themselves.
@MainActor
final class StudioDragGuideState: ObservableObject {
    @Published private(set) var guide: StudioDragGuide?

    func show(_ guide: StudioDragGuide?) {
        if self.guide != guide { self.guide = guide }
    }

    func clear() { show(nil) }

    /// Shows the guide at a time on one clock of the timeline, or hides it for nil.
    func show(at time: Double?, viewModel: StudioViewModel, onProjectClock: Bool = false) {
        show(time.flatMap { viewModel.dragGuide(at: $0, onProjectClock: onProjectClock) })
    }
}

private struct StudioDragGuideKey: EnvironmentKey {
    static let defaultValue: StudioDragGuideState? = nil
}

extension EnvironmentValues {
    var studioDragGuide: StudioDragGuideState? {
        get { self[StudioDragGuideKey.self] }
        set { self[StudioDragGuideKey.self] = newValue }
    }
}

/// Draws the drag guide in a row at its time on the row's clock: project time for the narration
/// and music rows, the selected clip's source time for the others.
struct StudioDragGuideLine: View {
    @Environment(\.studioDragGuide) private var state
    let window: StudioTimeWindow
    let usable: CGFloat
    var onProjectClock = false

    var body: some View {
        if let state {
            Line(state: state, window: window, usable: usable, onProjectClock: onProjectClock)
        }
    }

    private struct Line: View {
        @ObservedObject var state: StudioDragGuideState
        let window: StudioTimeWindow
        let usable: CGFloat
        let onProjectClock: Bool

        var body: some View {
            if let time = state.guide?.time(onProjectClock: onProjectClock) {
                Rectangle()
                    .fill(Color.accentColor)
                    .frame(width: 2)
                    .offset(x: window.x(time, usable: usable) - 1)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
    }
}

private struct StudioTimelineView: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var viewport = StudioTimelineViewport()
    @State private var showSingleClipTrack = false
    @StateObject private var dragGuide = StudioDragGuideState()

    var body: some View {
        VStack(spacing: 6) {
            HStack(spacing: 8) {
                playback.fixedSize()
                Spacer(minLength: 0)
                if viewModel.isTimelineExpanded {
                    ViewThatFits(in: .horizontal) {
                        editActions(spacing: 8)
                        editActions(spacing: 6).labelStyle(.titleOnly)
                        editActions(spacing: 4).labelStyle(.iconOnly).controlSize(.small)
                    }
                }
                if !viewModel.isTimelineExpanded, !viewModel.highlightItems.isEmpty {
                    StudioHighlightsMenu(viewModel: viewModel)
                }
                StudioTimelineToggle(viewModel: viewModel)
            }
            if let item = viewModel.selectedHighlight {
                StudioHighlightBar(viewModel: viewModel, item: item)
            }
            if viewModel.isTimelineExpanded {
                StudioClipStrip(viewModel: viewModel, viewport: $viewport, showSingleClipTrack: $showSingleClipTrack)
                VStack(spacing: 0) {
                    lanes
                    if viewModel.isHighlightLaneShown {
                        HStack(spacing: 0) {
                            StudioHighlightsGutter(viewModel: viewModel)
                            StudioHighlightsLane(viewModel: viewModel, window: viewport.source)
                        }
                        .frame(height: StudioHighlightsLane.height)
                    }
                    StudioTrimBar(viewModel: viewModel, viewport: $viewport)
                        .frame(height: StudioTimelineLane.trimHeight)
                        .studioLaneLabel(L10n.text("LaneUITrimClip"), symbol: "timeline.selection")
                }
                .frame(minHeight: viewModel.minimumTimelineDetailHeight.map { $0 + highlightsLaneHeight }, alignment: .bottom)
                .background(StudioTimelineGestures(viewModel: viewModel, viewport: $viewport))
                .environment(\.studioDragGuide, dragGuide)
            }
        }
        .onChange(of: viewModel.timelinePosition, initial: true) { old, current in
            var next = viewport
            next.update(from: old, to: current, dragging: viewModel.isInGesture)
            if next != viewport { viewport = next }
        }
        .onChange(of: selectedSourceRange) { _, range in
            guard let range, viewModel.canNavigateTimeline, NSEvent.pressedMouseButtons == 0 else { return }
            viewport.revealSelection(start: range.start, end: range.end, projectTime: false)
        }
        .onChange(of: viewModel.selectedNarrationID) { _, _ in
            guard let voice = viewModel.selectedNarration, viewModel.canNavigateTimeline, NSEvent.pressedMouseButtons == 0 else { return }
            viewport.revealSelection(start: voice.projectStart, end: voice.projectEnd, projectTime: true)
        }
        .onChange(of: viewModel.selectedHighlightKey) { _, _ in
            guard let band = viewModel.highlightBands.first(where: { $0.item.key == viewModel.selectedHighlightKey }),
                  viewModel.canNavigateTimeline, NSEvent.pressedMouseButtons == 0 else { return }
            viewport.revealSelection(start: band.sourceStart, end: band.sourceEnd, projectTime: false)
        }
        .onReceive(viewModel.timelineZoomRequests) { step in
            viewport.zoom(step == 0 ? 0 : viewport.level + step, at: viewModel.timelinePosition)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, viewModel.isTimelineExpanded ? 8 : 4)
    }

    private var highlightsLaneHeight: CGFloat { viewModel.isHighlightLaneShown ? StudioHighlightsLane.height : 0 }

    private var selectedSourceRange: StudioTimeRange? {
        switch viewModel.inspectorPanel {
        case .annotate: return viewModel.selectedAnnotation.map { StudioTimeRange(start: $0.start, end: $0.end) }
        case .cut: return viewModel.selectedCut
        case .speed: return viewModel.selectedSpeed.map { StudioTimeRange(start: $0.start, end: $0.end) }
        case .zoom: return viewModel.selectedZoom.map { StudioTimeRange(start: $0.start, end: $0.end) }
        case .audio:
            guard let index = viewModel.selectedSilenceIndex, viewModel.silences.indices.contains(index) else { return nil }
            return viewModel.silences[index]
        default: return nil
        }
    }

    private var playback: some View {
        HStack(spacing: 8) {
            Button {
                viewModel.togglePlayback()
            } label: {
                Image(systemName: viewModel.isPlaying ? "pause.fill" : "play.fill")
                    .frame(width: 16)
            }
            .accessibilityLabel(viewModel.isPlaying ? L10n.text("TrimPause") : L10n.text("LaneUIPlay"))
            .help(L10n.text("StudioLabelPlayOrPauseSpace"))

            Button {
                viewModel.stepFrame(by: -1)
            } label: {
                Image(systemName: "backward.frame.fill")
            }
            .accessibilityLabel(L10n.text("StudioLabelPreviousFrame"))
            .help(L10n.text("LaneUIPreviousFrame"))

            Button {
                viewModel.stepFrame(by: 1)
            } label: {
                Image(systemName: "forward.frame.fill")
            }
            .accessibilityLabel(L10n.text("StudioLabelNextFrame"))
            .help(L10n.text("LaneUINextFrame"))

            Menu {
                Button(L10n.text("StudioLabelAnnotateThisFrame"), systemImage: "pencil.tip") {
                    viewModel.annotateFrame()
                }
                Divider()
                Button(L10n.text("StudioLabelCopyFrame"), systemImage: "doc.on.doc") {
                    viewModel.copyFrame()
                }
                Button(L10n.text("StudioLabelSaveFrameAsImage"), systemImage: "square.and.arrow.down") {
                    viewModel.saveFrame()
                }
            } label: {
                Label(L10n.text("StudioLabelFrame"), systemImage: "photo")
            }
            .menuStyle(.button)
            .menuIndicator(.hidden)
            .buttonStyle(.bordered)
            .fixedSize()
            .disabled(!viewModel.canUseFrame)
            .accessibilityLabel(L10n.text("StudioLabelFrameActions"))
            .help(L10n.text("StudioLabelAnnotateCopyOrSaveTheFrameAt"))

            if !viewModel.markedMoments.isEmpty {
                // A button-style menu without the pop-up arrows, which is the height of the buttons beside it.
                Menu {
                    ForEach(Array(viewModel.markedMoments.enumerated()), id: \.offset) { index, moment in
                        Button(L10n.format("LaneUIMoment", index + 1, VideoTrimRange.formatTime(moment.projectTime))) {
                            viewModel.jumpToMoment(moment)
                        }
                    }
                    Divider()
                    Button(L10n.text("LaneUIClearMarks")) {
                        viewModel.clearMarkedMoments()
                    }
                } label: {
                    Label("\(viewModel.markedMoments.count)", systemImage: "flag.fill")
                }
                .menuStyle(.button)
                .menuIndicator(.hidden)
                .buttonStyle(.bordered)
                .fixedSize()
                .disabled(!viewModel.isEditable || viewModel.isInGesture)
                .accessibilityLabel(L10n.text("LaneUIMoments"))
                .accessibilityValue("\(viewModel.markedMoments.count)")
                .help(L10n.text("LaneUIMomentsHelp"))
            }

            Text(viewModel.timeText)
                .font(.callout.monospacedDigit())
                .foregroundStyle(.secondary)
                .fixedSize()
                .accessibilityLabel(L10n.text("LaneUITime"))
                .accessibilityValue(viewModel.timeText)
        }
    }

    private func editActions(spacing: CGFloat) -> some View {
        HStack(spacing: spacing) {
            if viewModel.hasCamera {
                Button(L10n.text("StudioLabelSplitScene"), systemImage: StudioSymbol.splitScene) {
                    viewModel.splitSceneAtPlayhead()
                }
                .disabled(!viewModel.canSplitSceneAtPlayhead)
                .help(viewModel.splitSceneExplanation ?? L10n.text("LaneUISplitHelp"))
                .accessibilityLabel(L10n.text("StudioLabelSplitSceneAlternate"))
            }

            Button(L10n.text("StudioLabelZoom"), systemImage: StudioSymbol.addZoom) {
                viewModel.addZoomAtPlayhead()
            }
            .disabled(!viewModel.canAddZoomAtPlayhead)
            .help(L10n.text("LaneUIZoomHelp"))

            Button(L10n.text("LaneUICut"), systemImage: StudioSymbol.addCut) {
                viewModel.addCutAtPlayhead()
            }
            .disabled(!viewModel.canAddCutAtPlayhead)
            .help(L10n.text("LaneUICutHelp"))
            .accessibilityLabel(L10n.text("StudioLabelAddCutAlternate"))

            Button(L10n.text("StudioLabelSpeed"), systemImage: StudioSymbol.addSpeed) {
                viewModel.addSpeedAtPlayhead()
            }
            .disabled(!viewModel.canAddSpeedAtPlayhead)
            .help(L10n.text("StudioLabelPlayTwoSecondsOfTheVideoTwice"))
            .accessibilityLabel(L10n.text("StudioLabelAddSpeedChangeAlternate"))

            Button(L10n.text("LaneUIStartHere"), systemImage: StudioSymbol.trimStart) {
                viewModel.setTrimStartAtPlayhead()
            }
            .help(L10n.text("LaneUIStartHelp"))

            Button(L10n.text("LaneUIEndHere"), systemImage: StudioSymbol.trimEnd) {
                viewModel.setTrimEndAtPlayhead()
            }
            .help(L10n.text("LaneUIEndHelp"))
        }
    }

    private enum Row: Hashable {
        case narration(Int)
        case detail(StudioTimelineLane)
    }

    @ViewBuilder private var lanes: some View {
        let details = viewModel.project.map(StudioTimelineLane.shown(in:)) ?? []
        let recordings = viewModel.narrationRows
        let rows = recordings.indices.map(Row.narration) + details.map(Row.detail)
        let reserved = viewModel.minimumTimelineDetailHeight.map { $0 - StudioTimelineLane.trimHeight }
        if !rows.isEmpty {
            ScrollViewReader { proxy in
                ScrollView(.vertical) {
                    VStack(spacing: 0) {
                        ForEach(rows, id: \.self) { row in
                            Group {
                                switch row {
                                case .narration(let index):
                                    StudioNarrationRow(viewModel: viewModel, row: index, recordings: recordings[index], window: viewport.narration)
                                case .detail(let lane):
                                    detailLane(lane)
                                        .frame(height: lane.height)
                                        .studioLaneLabel(StudioLaneText.title(lane), symbol: lane.label.symbol)
                                        .accessibilityElement(children: .contain)
                                        .accessibilityLabel(StudioLaneText.title(lane))
                                }
                            }
                            .frame(height: StudioTimelineLane.rowHeight)
                            .id(row)
                        }
                    }.scrollTargetLayout()
                }
                .scrollTargetBehavior(.viewAligned)
                .scrollBounceBehavior(.basedOnSize)
                .frame(height: reserved ?? StudioTimelineLane.viewportHeight(rows: rows.count))
                .accessibilityLabel(L10n.text("LaneUILanes"))
                .accessibilityHint(L10n.text("LaneUILanesHint"))
                .onChange(of: inspectorRow(in: rows), initial: true) { _, row in
                    if let row { proxy.scrollTo(row) }
                }
            }
            .task(id: viewModel.narration.map(\.sourceId)) { await viewModel.loadNarrationPeaks() }
        }
    }

    private func inspectorRow(in rows: [Row]) -> Row? {
        let row: Row
        switch viewModel.inspectorPanel {
        case .scene: row = .detail(.scene)
        case .zoom: row = .detail(.zoom)
        case .cut: row = .detail(.cut)
        case .speed: row = .detail(.speed)
        case .annotate: row = .detail(.annotate)
        case .audio:
            if let id = viewModel.selectedNarrationID, let index = viewModel.narrationRows.firstIndex(where: { $0.contains { $0.id == id } }) {
                row = .narration(index)
            } else if viewModel.selectedSilenceIndex != nil {
                row = .detail(.silence)
            } else {
                return nil
            }
        default: return nil
        }
        return rows.contains(row) ? row : nil
    }

    @ViewBuilder private func detailLane(_ lane: StudioTimelineLane) -> some View {
        switch lane {
        case .scene: StudioSceneLane(viewModel: viewModel, window: viewport.source)
        case .zoom: StudioZoomLane(viewModel: viewModel, window: viewport.source)
        case .cut: StudioCutLane(viewModel: viewModel, window: viewport.source)
        case .speed: StudioSpeedLane(viewModel: viewModel, window: viewport.source)
        case .annotate: StudioAnnotationLane(viewModel: viewModel, window: viewport.source)
        case .silence: StudioSoundLane(viewModel: viewModel, recordings: nil, window: viewport.source)
        }
    }
}

private struct StudioTimelineGestures: NSViewRepresentable {
    let viewModel: StudioViewModel
    @Binding var viewport: StudioTimelineViewport

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        context.coordinator.monitor = NSEvent.addLocalMonitorForEvents(matching: [.scrollWheel, .magnify]) { [weak view] event in
            guard let view, let window = view.window, event.window === window, window.attachedSheet == nil,
                  viewModel.canNavigateTimeline, NSEvent.pressedMouseButtons == 0 else { return event }
            let location = view.convert(event.locationInWindow, from: nil)
            let gutter = StudioTimelineMetrics.iconColumnWidth
            guard view.bounds.contains(location), location.x >= gutter else { return event }
            let inset = StudioTimelineMetrics.edgeInset
            let usable = max(1, view.bounds.width - gutter - inset * 2)
            if event.type == .magnify || event.modifierFlags.contains(.command) {
                let step = event.type == .magnify
                    ? log2(max(0.5, 1 + Double(event.magnification)))
                    : Double(event.scrollingDeltaY) * (event.hasPreciseScrollingDeltas ? 0.015 : 0.25)
                viewport.zoom(viewport.level + step, at: viewModel.timelinePosition,
                              pointer: Double((location.x - gutter - inset) / usable))
            } else {
                let dx = event.scrollingDeltaX
                let dy = event.scrollingDeltaY
                let fromBottom = view.isFlipped ? view.bounds.maxY - location.y : location.y - view.bounds.minY
                let highlightsHeight = viewModel.isHighlightLaneShown ? StudioHighlightsLane.height : 0
                let overTrim = fromBottom <= StudioTimelineLane.trimHeight + highlightsHeight
                let horizontal = abs(dx) > abs(dy)
                guard viewport.level > 0, overTrim || event.modifierFlags.contains(.shift) || horizontal else { return event }
                let delta = horizontal ? dx : dy
                viewport.pan(Double(-delta / usable) * (event.hasPreciseScrollingDeltas ? 1 : 32))
            }
            return nil
        }
        return view
    }

    final class Coordinator { var monitor: Any? }
    func makeCoordinator() -> Coordinator { Coordinator() }
    func updateNSView(_ view: NSView, context: Context) {}
    static func dismantleNSView(_ view: NSView, coordinator: Coordinator) {
        if let monitor = coordinator.monitor { NSEvent.removeMonitor(monitor) }
    }
}

private struct StudioClipStrip: View {
    @ObservedObject var viewModel: StudioViewModel
    @Binding var viewport: StudioTimelineViewport
    @Binding var showSingleClipTrack: Bool
    @State private var dropBoundary: Int?

    private struct Item: Identifiable {
        let id: String
        let name: String
        let start: Double
        let end: Double
        var transitionIn: StudioClipTransition = .cut
    }

    private var items: [Item] {
        if let clips = viewModel.manifest?.timeline?.clips, let map = viewModel.timelineMap {
            return zip(clips, map.clips).enumerated().map { index, pair in
                Item(id: pair.0.id, name: pair.0.name.isEmpty ? L10n.format("LaneUIClipNumber", index + 1) : pair.0.name,
                     start: pair.1.projectStart, end: pair.1.projectEnd, transitionIn: pair.0.transitionIn)
            }
        }
        if viewModel.isPlanOnly { return [] }
        return [Item(id: viewModel.projectID, name: viewModel.clipDisplayName, start: 0,
                     end: viewModel.editor?.outputDuration ?? 0)]
    }

    var body: some View {
        let clips = items
        let total = clips.last?.end ?? 0
        let simple = clips.count == 1 && !viewModel.isPlanned && viewModel.narration.isEmpty
        let compact = simple && !showSingleClipTrack
        VStack(spacing: 4) {
            HStack(spacing: 8) {
                Menu(L10n.text("LaneUIClip")) {
                    let id = viewModel.selectedClipID ?? viewModel.projectID
                    StudioClipCommands(viewModel: viewModel, id: id, index: clips.firstIndex { $0.id == id } ?? 0,
                                       count: clips.count)
                }
                .fixedSize()
                .disabled(!viewModel.canAssemble)
                .help(L10n.text("LaneUIClipHelp"))
                .accessibilityLabel(L10n.text("LaneUIClipActions"))
                Menu {
                    inputButtons(at: nil)
                    Menu(L10n.text("LaneUIInsert")) { inputButtons(at: viewModel.projectPlayhead) }
                } label: {
                    Label(L10n.text("LaneUIAddClip"), systemImage: "plus")
                }
                .fixedSize()
                .disabled(!viewModel.canAssemble)
                track(clips, compact: compact, total: total)
                if simple {
                    Button(compact ? L10n.text("LaneUIShowTrack") : L10n.text("LaneUIHideTrack")) { showSingleClipTrack.toggle() }
                        .buttonStyle(.borderless)
                        .fixedSize()
                        .help(compact ? L10n.text("LaneUIShowTrackHelp") : L10n.text("LaneUIHideTrackHelp"))
                        .accessibilityLabel(compact ? L10n.text("LaneUIShowClipTrack") : L10n.text("LaneUIHideClipTrack"))
                }
                navigation(compact: compact)
            }
            if !compact, total > 0 {
                Slider(value: Binding(get: { viewModel.projectPlayhead }, set: { viewModel.scrubProject(to: $0) }),
                       in: 0...total)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("LaneUIProjectPlayhead"))
                    .accessibilityValue(viewModel.timeText)
                    .studioLaneLabel(L10n.text("LaneUIProjectPlayhead"), symbol: "stopwatch")
            }
        }
    }

    private func track(_ clips: [Item], compact: Bool, total: Double) -> some View {
        GeometryReader { geometry in
            // Keep each name readable, then distribute the remaining width by duration.
            let minimum: CGFloat = 88
            let joins = CGFloat(clips.count - 1) * (Self.joinWidth + 6)
            let extra = max(0, geometry.size.width - joins - CGFloat(clips.count) * minimum)
            ScrollViewReader { proxy in
                ScrollView(.horizontal, showsIndicators: clips.count > 1) {
                    HStack(spacing: 3) {
                        ForEach(Array(clips.enumerated()), id: \.element.id) { index, clip in
                            if index > 0 { transitionMenu(from: clips[index - 1], to: clip) }
                            let nextStart = index + 1 < clips.count ? clips[index + 1].start : total
                            let fraction = (nextStart - clip.start) / max(0.001, total)
                            let width = clips.count == 1 ? geometry.size.width : minimum + CGFloat(fraction) * extra
                            clipButton(in: clips, index: index, width: width, compact: compact).id(clip.id)
                        }
                    }
                    .padding(.vertical, 2)
                }
                .scrollBounceBehavior(.basedOnSize, axes: .horizontal)
                .onChange(of: viewModel.selectedClipID, initial: true) { _, id in
                    if let id { proxy.scrollTo(id) }
                }
            }
        }
        .frame(height: compact ? 28 : 36)
    }

    private func clipButton(in clips: [Item], index: Int, width: CGFloat, compact: Bool) -> some View {
        let clip = clips[index]
        let selected = clip.id == viewModel.selectedClipID || viewModel.timelineMap == nil
        let duration = StudioEditorModel.formattedTime(clip.end - clip.start)
        let fill = selected ? Color.accentColor.opacity(0.18) : Color.secondary.opacity(0.1)
        return Button {
            viewModel.selectTimelineClip(clip.id)
        } label: {
            HStack(spacing: 5) {
                if !compact {
                    Text("\(index + 1)").font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                }
                Text(clip.name).lineLimit(1).truncationMode(.middle)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 8)
            .frame(width: width, height: compact ? 24 : 28)
            .background(compact ? Color.clear : fill, in: RoundedRectangle(cornerRadius: 4))
            .overlay { if selected && !compact { RoundedRectangle(cornerRadius: 4).strokeBorder(Color.accentColor) } }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(L10n.format("LaneUIClipDrop", clip.name, duration))
        .accessibilityLabel(L10n.format("LaneUIClipDescription", index + 1, clips.count, clip.name))
        .accessibilityAddTraits(selected ? .isSelected : [])
        .accessibilityValue(L10n.format("LaneUIClipDuration", duration))
        .contextMenu {
            StudioClipCommands(viewModel: viewModel, id: clip.id, index: index, count: clips.count)
        }
        .onDrag {
            let provider = NSItemProvider()
            provider.registerDataRepresentation(forTypeIdentifier: StudioClipDrop.clipType.identifier,
                                                visibility: .ownProcess) { reply in
                reply(Data(clip.id.utf8), nil)
                return nil
            }
            return provider
        }
        .onDrop(of: [.fileURL, StudioClipDrop.clipType], delegate: StudioClipDrop(
            index: index, width: width, boundary: $dropBoundary,
            insertFiles: { urls, boundary in
                viewModel.addClip(.dropped(urls), at: boundary < clips.count ? clips[boundary].start : clip.end)
            }, move: { id, boundary in
                guard let from = clips.firstIndex(where: { $0.id == id }) else { return }
                viewModel.moveTimelineClip(id, to: boundary > from ? boundary - 1 : boundary)
            }))
        .overlay(alignment: dropBoundary == index ? .leading : .trailing) {
            if dropBoundary == index || (index == clips.count - 1 && dropBoundary == clips.count) {
                Rectangle().fill(Color.accentColor).frame(width: 3).allowsHitTesting(false)
            }
        }
    }

    private func navigation(compact: Bool) -> some View {
        let source = viewport.source
        let narration = viewport.narration
        let span = StudioEditorModel.formattedTime(source.span)
        let label = narration.span > 0 && narration.span != source.span
            ? L10n.format("LaneUIVisibleNarration", span, StudioEditorModel.formattedTime(narration.span))
            : L10n.format("LaneUIVisible", span)
        let layout = compact ? AnyLayout(HStackLayout(spacing: 6)) : AnyLayout(VStackLayout(spacing: 2))
        return layout {
            HStack(spacing: 6) {
                Text(L10n.text("LaneUITimelineZoom")).font(.caption).fixedSize().accessibilityHidden(true)
                Button(L10n.text("LaneUIEarlier"), systemImage: "chevron.left") { viewport.pan(-0.75) }
                    .disabled(!source.canScrollBack && !narration.canScrollBack).help(L10n.text("LaneUIEarlierHelp"))
                Button(L10n.text("LaneUILater"), systemImage: "chevron.right") { viewport.pan(0.75) }
                    .disabled(!source.canScrollForward && !narration.canScrollForward).help(L10n.text("LaneUILaterHelp"))
                Button(L10n.text("LaneUIFit"), systemImage: "arrow.down.right.and.arrow.up.left") { viewport.zoom(0, at: viewModel.timelinePosition) }
                    .disabled(viewport.level == 0).help(L10n.text("LaneUIFitHelp"))
            }
            HStack(spacing: 4) {
                Button(L10n.text("LaneUIZoomOut"), systemImage: "minus") { viewport.zoom(viewport.level - 1, at: viewModel.timelinePosition) }
                    .disabled(viewport.level == 0).help(L10n.text("LaneUIZoomOutHelp"))
                Slider(value: Binding(get: { viewport.level }, set: { viewport.zoom($0, at: viewModel.timelinePosition) }),
                       in: 0...max(0.001, viewport.maximum))
                    .frame(width: 88)
                    .disabled(viewport.maximum == 0)
                    .accessibilityLabel(L10n.text("LaneUITimelineZoom")).accessibilityValue(label)
                    .accessibilityHint(L10n.text("LaneUIZoomHint"))
                    .help(L10n.format("LaneUIZoomValue", label))
                Button(L10n.text("LaneUIZoomIn"), systemImage: "plus") { viewport.zoom(viewport.level + 1, at: viewModel.timelinePosition) }
                    .disabled(viewport.level >= viewport.maximum).help(L10n.text("LaneUIZoomInHelp"))
            }
        }
        .buttonStyle(.borderless)
        .controlSize(.small)
        .labelStyle(.iconOnly)
        .disabled(!viewModel.canNavigateTimeline)
    }

    private static let joinWidth: CGFloat = 24

    private func transitionMenu(from previous: Item, to clip: Item) -> some View {
        Menu {
            Picker(L10n.text("StudioLabelTransition"), selection: Binding(get: { clip.transitionIn }, set: { viewModel.setTransition($0, before: clip.id) })) {
                ForEach(StudioClipTransition.allCases, id: \.self) { kind in
                    Text(kind == .crossDissolve ? L10n.text("LaneUIDissolveHelp") : kind.title).tag(kind)
                }
            }
            .pickerStyle(.inline)
        } label: {
            Image(systemName: clip.transitionIn.symbol)
                .foregroundStyle(clip.transitionIn == .cut ? Color.secondary : Color.accentColor)
                .frame(width: Self.joinWidth, height: 28)
                .contentShape(Rectangle())
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .frame(width: Self.joinWidth)
        .disabled(!viewModel.canAssemble)
        .help(L10n.format("LaneUIJoinDescription", previous.name, clip.name, clip.transitionIn.title))
        .accessibilityLabel(L10n.format("LaneUIJoin", previous.name, clip.name))
        .accessibilityValue(clip.transitionIn.title)
    }

    @ViewBuilder private func inputButtons(at time: Double?) -> some View {
        Button(L10n.text("LaneUIFile"), systemImage: "film") { viewModel.addClip(.file, at: time) }
        Button(L10n.text("LaneUILibrary"), systemImage: "photo.on.rectangle") { viewModel.addClip(.library, at: time) }
        Button(L10n.text("LaneUIRecord"), systemImage: "record.circle") { viewModel.addClip(.recording, at: time) }
    }
}

private struct StudioClipCommands: View {
    @ObservedObject var viewModel: StudioViewModel
    let id: String
    let index: Int
    let count: Int

    var body: some View {
        let active = viewModel.selectedClipID == id || viewModel.timelineMap == nil
        Button(L10n.text("LaneUISplitClip")) { viewModel.splitTimelineClip() }.disabled(!active || !viewModel.canSplitTimelineClip)
        Button(L10n.text("LaneUITrimClipStart")) { viewModel.setTrimStartAtPlayhead() }.disabled(!active)
        Button(L10n.text("LaneUITrimClipEnd")) { viewModel.setTrimEndAtPlayhead() }.disabled(!active)
        Divider()
        Button(L10n.text("LaneUIMoveEarlier")) { viewModel.moveTimelineClip(id, to: index - 1) }.disabled(index == 0)
        Button(L10n.text("LaneUIMoveLater")) { viewModel.moveTimelineClip(id, to: index + 1) }.disabled(index + 1 >= count)
        Button(L10n.text("LaneUIRemoveClip")) { viewModel.removeTimelineClip(id) }.disabled(count == 1 && !viewModel.isPlanned)
        let takeID = viewModel.originalTakeID(forClip: id)
        Button(L10n.text("LaneUIOriginal")) { if let takeID { viewModel.showOriginalTake(takeID) } }
            .disabled(takeID == nil)
            .help(takeID == nil ? L10n.text("LaneUINoOriginal") : L10n.text("LaneUIOriginalHelp"))
    }
}

private extension StudioClipTransition {
    var title: String {
        switch self {
        case .cut: L10n.text("LaneUICutTransition")
        case .fadeThroughBlack: L10n.text("LaneUIFadeBlack")
        case .fadeThroughWhite: L10n.text("LaneUIFadeWhite")
        case .crossDissolve: L10n.text("LaneUIDissolve")
        }
    }

    var symbol: String {
        switch self {
        case .cut: "rectangle.split.2x1"
        case .fadeThroughBlack: "circle.lefthalf.filled"
        case .fadeThroughWhite: "circle.righthalf.filled"
        case .crossDissolve: "square.on.square"
        }
    }
}

struct StudioClipDrop: DropDelegate {
    static let clipType = UTType(exportedAs: "app.tinyclips.studio.timeline-clip")
    let index: Int
    let width: CGFloat
    @Binding var boundary: Int?
    let insertFiles: @MainActor ([URL], Int) -> Void
    let move: @MainActor (String, Int) -> Void

    private func boundary(at info: DropInfo) -> Int { index + (info.location.x < width / 2 ? 0 : 1) }
    func validateDrop(info: DropInfo) -> Bool { info.hasItemsConforming(to: [.fileURL, Self.clipType]) }
    func dropEntered(info: DropInfo) { boundary = boundary(at: info) }
    func dropExited(info: DropInfo) { boundary = nil }
    func dropUpdated(info: DropInfo) -> DropProposal? {
        boundary = boundary(at: info)
        return DropProposal(operation: info.hasItemsConforming(to: [.fileURL]) ? .copy : .move)
    }
    func performDrop(info: DropInfo) -> Bool {
        let target = boundary(at: info)
        defer { boundary = nil }
        let files = info.itemProviders(for: [.fileURL])
        if !files.isEmpty {
            return Self.receiveFiles(files) { insertFiles($0, target) }
        } else if let clip = info.itemProviders(for: [Self.clipType]).first {
            let reorder = move
            _ = clip.loadDataRepresentation(forTypeIdentifier: Self.clipType.identifier) { data, _ in
                guard let data, let id = String(data: data, encoding: .utf8) else { return }
                Task { @MainActor in reorder(id, target) }
            }
        } else { return false }
        return true
    }

    static func receiveFiles(_ files: [NSItemProvider], add: @escaping @MainActor ([URL]) -> Void) -> Bool {
        guard !files.isEmpty else { return false }
        Task { @MainActor in
            do {
                var urls: [URL] = []
                for file in files {
                    let url: URL = try await withCheckedThrowingContinuation { continuation in
                        _ = file.loadDataRepresentation(forTypeIdentifier: UTType.fileURL.identifier) { data, error in
                            if let data, let url = URL(dataRepresentation: data, relativeTo: nil), url.isFileURL {
                                continuation.resume(returning: url)
                            } else {
                                continuation.resume(throwing: error ?? StudioProjectError.invalidProject(L10n.text("LaneUIDropError")))
                            }
                        }
                    }
                    urls.append(url)
                }
                add(urls)
            } catch { SaveService.shared.showError(error.studioDisplayMessage) }
        }
        return true
    }
}

/// The whole recording as a bar, in source time. The two handles are where the video starts and
/// ends, the tinted part between them is what gets exported, and the line is the playhead.
private struct StudioTrimBar: View {
    @ObservedObject var viewModel: StudioViewModel
    @Binding var viewport: StudioTimelineViewport
    private var window: StudioTimeWindow { viewport.source }
    @State private var dragStartTime: Double?
    @State private var draft: StudioTrimDraft?
    @GestureState private var trimming = false
    @State private var grabOffset: CGFloat?
    @GestureState private var scrubbing = false
    @State private var scrubX: CGFloat?
    @Environment(\.studioDragGuide) private var dragGuide

    private static let space = "studioTrimBar"
    private let handleWidth = StudioTimelineMetrics.edgeInset

    var body: some View {
        GeometryReader { proxy in
            let duration = max(viewModel.editor?.sourceDuration ?? 0, 0.0001)
            let trimStart = draft?.start ?? viewModel.editor?.trimStart ?? 0
            let trimEnd = draft?.end ?? viewModel.editor?.trimEnd ?? duration
            let usable = max(1, proxy.size.width - handleWidth * 2)
            let startX = window.blockX(trimStart, usable: usable)
            let endX = window.blockX(trimEnd, usable: usable)
            let playheadX = window.x(draft?.edge ?? viewModel.playhead, usable: usable)

            ZStack(alignment: .topLeading) {
                RoundedRectangle(cornerRadius: 5)
                    .fill(Color.primary.opacity(0.1))
                    .contentShape(Rectangle())
                    .gesture(scrubGesture(usable: usable))
                    .accessibilityHidden(true)

                RoundedRectangle(cornerRadius: 3)
                    .fill(Color.accentColor.opacity(0.3))
                    .frame(width: max(0, endX - startX))
                    .offset(x: startX)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)

                if viewModel.originalAudioPeaksSourceID == viewModel.originalAudioSourceID,
                   let peaks = viewModel.originalAudioPeaks, let project = viewModel.project {
                    Canvas { context, size in
                        let count = max(1, Int(usable / 2))
                        let levels = peaks.levels(project: project, start: window.start, end: window.start + window.span, count: count)
                        var path = Path()
                        for (i, peak) in levels.enumerated() where peak > 0 {
                            let x = handleWidth + (CGFloat(i) + 0.5) * usable / CGFloat(count)
                            let half = max(0.5, size.height * 0.4 * CGFloat(peak.squareRoot()))
                            path.move(to: CGPoint(x: x, y: size.height / 2 - half))
                            path.addLine(to: CGPoint(x: x, y: size.height / 2 + half))
                        }
                        context.stroke(path, with: .color(.primary.opacity(0.65)), lineWidth: 1)
                    }
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
                }

                cutGaps(trimStart: trimStart, trimEnd: trimEnd, usable: usable)

                momentMarkers(usable: usable)

                StudioDragGuideLine(window: window, usable: usable)

                handle(isStart: true, time: trimStart, usable: usable, duration: duration)
                    .offset(x: startX - handleWidth)
                handle(isStart: false, time: trimEnd, usable: usable, duration: duration)
                    .offset(x: endX)

                Rectangle()
                    .fill(Color.primary)
                    .frame(width: 2)
                    .frame(width: handleWidth)
                    .contentShape(Rectangle())
                    .pointerStyle(.columnResize)
                    .gesture(scrubGesture(usable: usable))
                    .help(L10n.text("LaneUIScrub"))
                    .accessibilityElement()
                    .accessibilityLabel(L10n.text("StudioLabelPlayhead"))
                    .accessibilityValue(draft.map { StudioLaneText.seconds($0.edge) }
                        ?? viewModel.editor.map {
                            L10n.format("LaneUITimeOf", StudioEditorModel.formattedTime($0.outputTime(forSourceTime: viewModel.playhead)),
                                        StudioEditorModel.formattedTime($0.outputDuration))
                        } ?? "")
                    .accessibilityAdjustableAction { direction in
                        switch direction {
                        case .increment:
                            viewModel.stepFrame(by: 1)
                        case .decrement:
                            viewModel.stepFrame(by: -1)
                        @unknown default:
                            break
                        }
                    }
                    .offset(x: playheadX - handleWidth / 2)
            }
            .frame(width: proxy.size.width, height: proxy.size.height, alignment: .topLeading)
            .clipped()
            .contentShape(Rectangle())
            .coordinateSpace(.named(Self.space))
            .task(id: viewModel.originalAudioSourceID) { await viewModel.loadOriginalAudioPeaks() }
            .onChange(of: trimming) { _, active in
                if !active { finishTrim() }
            }
            .onDisappear { finishTrim() }
            .onChange(of: scrubbing) { _, active in
                if !active { grabOffset = nil; scrubX = nil }
            }
            .task(id: scrubX != nil) {
                while scrubX != nil {
                    try? await Task.sleep(for: .milliseconds(33))
                    guard !Task.isCancelled, let x = scrubX, viewModel.canNavigateTimeline else { return }
                    let step = window.scrubStep(offset: x - handleWidth, width: usable)
                    guard step != 0 else { scrubX = nil; return }
                    viewport.pan(step)
                    viewModel.scrub(to: window.time(at: x, usable: usable))
                }
            }
        }
    }

    private func scrubGesture(usable: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
            .updating($scrubbing) { _, held, _ in held = true }
            .onChanged { value in
                if grabOffset == nil {
                    let offset = value.startLocation.x - window.x(viewModel.playhead, usable: usable)
                    grabOffset = abs(offset) <= handleWidth / 2 ? offset : 0
                }
                let x = value.location.x - (grabOffset ?? 0)
                viewModel.scrub(to: window.time(at: x, usable: usable))
                let atEdge = window.scrubStep(offset: x - handleWidth, width: usable) != 0
                scrubX = atEdge && abs(value.translation.width) >= 2 ? x : nil
            }
            .onEnded { _ in grabOffset = nil; scrubX = nil }
    }

    private func momentMarkers(usable: CGFloat) -> some View {
        let selectedClipID = viewModel.selectedClipID ?? StudioTimelineMap.singleRecordingClipID
        let times = viewModel.markedMoments.compactMap { moment -> Double? in
            guard moment.clipID == selectedClipID, (0...1).contains(window.fraction(moment.sourceTime)) else { return nil }
            return moment.sourceTime
        }
        return ForEach(times, id: \.self) { time in
            TrimMomentMarker()
                .fill(.purple)
                .frame(width: 10)
                .offset(x: window.x(time, usable: usable) - 5)
                .allowsHitTesting(false)
                .accessibilityHidden(true)
        }
    }

    private func cutGaps(trimStart: Double, trimEnd: Double, usable: CGFloat) -> some View {
        ForEach(Array(viewModel.cuts.enumerated()), id: \.offset) { _, cut in
            let from = max(cut.start, trimStart)
            let to = min(cut.end, trimEnd)
            if to > from {
                Rectangle()
                    .fill(Color(nsColor: .windowBackgroundColor).opacity(0.85))
                    .frame(width: max(0, window.blockX(to, usable: usable) - window.blockX(from, usable: usable)))
                    .offset(x: window.blockX(from, usable: usable))
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
    }

    private func handle(isStart: Bool, time: Double, usable: CGFloat, duration: Double) -> some View {
        RoundedRectangle(cornerRadius: 3)
            .fill(Color.accentColor)
            .frame(width: handleWidth)
            .overlay {
                Capsule()
                    .fill(Color.white.opacity(0.9))
                    .frame(width: 2, height: 14)
            }
            .contentShape(Rectangle())
            .gesture(
                // Measured in the bar's space, which stays still while the handle moves.
                DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
                    .updating($trimming) { _, held, _ in held = true }
                    .onChanged { value in
                        let start: Double
                        if let dragStartTime {
                            start = dragStartTime
                        } else {
                            start = time
                            dragStartTime = time
                            viewModel.beginGesture()
                        }
                        draft = viewModel.draftTrim(isStart: isStart, to: start + Double(value.translation.width / usable) * window.span)
                        dragGuide?.show(at: draft?.edge, viewModel: viewModel)
                    }
                    .onEnded { _ in finishTrim() }
            )
            .help(isStart ? L10n.text("LaneUITrimStartHelp") : L10n.text("LaneUITrimEndHelp"))
            .accessibilityElement()
            .accessibilityLabel(isStart ? L10n.text("LaneUIStart") : L10n.text("LaneUIEnd"))
            .accessibilityValue(StudioLaneText.seconds(time))
            .accessibilityAdjustableAction { direction in
                // About a hundred steps across the recording, and never finer than one frame.
                let frame = viewModel.editor?.frameDuration ?? 1.0 / 30.0
                let step = max(frame, min(1, duration / 100))
                switch direction {
                case .increment:
                    setTrim(isStart: isStart, to: time + step)
                case .decrement:
                    setTrim(isStart: isStart, to: time - step)
                @unknown default:
                    break
                }
            }
    }

    private func finishTrim() {
        guard dragStartTime != nil else { return }
        dragStartTime = nil
        draft = nil
        dragGuide?.clear()
        if viewModel.isInGesture { viewModel.endGesture() }
    }

    private func setTrim(isStart: Bool, to sourceTime: Double) {
        if isStart {
            viewModel.setTrimStart(sourceTime)
        } else {
            viewModel.setTrimEnd(sourceTime)
        }
    }
}

// MARK: - Busy Overlay

/// Saving a folder completes atomically; staged clip imports can also be cancelled.
private struct StudioBusyOverlay: View {
    let message: String
    let showsCancel: Bool
    let cancel: () -> Void

    var body: some View {
        ZStack {
            Color.black.opacity(0.25)
            HStack(spacing: 12) {
                ProgressView()
                    .controlSize(.small)
                    .accessibilityHidden(true)
                Text(message)
                    .font(.headline)
                if showsCancel { Button(L10n.text("StudioCancel"), action: cancel) }
            }
            .padding(24)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
            .accessibilityElement(children: .contain)
        }
    }
}

// MARK: - Export Options

/// What the Export button's popover holds: the resolution and the quality of the video, and what
/// they come to. Return exports as last time unless captions need review.
private struct StudioExportOptionsView: View {
    @State private var options: StudioExportOptionsModel
    @ObservedObject var viewModel: StudioViewModel

    init(options: StudioExportOptionsModel, viewModel: StudioViewModel) {
        _options = State(initialValue: options)
        self.viewModel = viewModel
    }

    private var estimateText: String {
        let bytes = ByteCountFormatter.string(fromByteCount: options.estimatedBytes, countStyle: .file)
        return L10n.format("LaneUIAboutSize", bytes)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("LaneUIExportVideo"))
                .font(.headline)
                .accessibilityAddTraits(.isHeader)

            Picker(L10n.text("StudioLabelResolution"), selection: $options.choice.resolution) {
                ForEach(options.resolutions, id: \.resolution) { option in
                    Text("\(option.resolution == .source ? L10n.text("PlanUISource") : option.resolution.label) – \(Int(option.width)) × \(Int(option.height))")
                        .tag(option.resolution)
                }
            }
            .help(L10n.text("LaneUIResolutionHelp"))

            Picker(L10n.text("StudioLabelQuality"), selection: $options.choice.quality) {
                ForEach(StudioExportQuality.allCases, id: \.self) { quality in
                    Text(StudioPlanText.quality(quality)).tag(quality)
                }
            }
            .help(L10n.text("LaneUIQualityHelp"))

            VStack(alignment: .leading, spacing: 2) {
                Text(estimateText)
                    .font(.body.weight(.semibold))
                Text(options.detailsText)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(8)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 6))
            .accessibilityElement(children: .combine)

            if viewModel.finishedCaptionDraft != nil {
                Text(L10n.text("LaneUICaptionDraft"))
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if viewModel.finishedCaptionsStale {
                VStack(alignment: .leading, spacing: 6) {
                    Label(StudioCaptionPanelText.stale, systemImage: "exclamationmark.triangle.fill")
                        .font(.callout.weight(.semibold))
                        .accessibilityAddTraits(.isHeader)
                    Text(viewModel.usesFinishedCaptions
                         ? L10n.text("LaneUIReviewOrOmit")
                         : L10n.text("LaneUIReviewMuted"))
                        .font(.caption)
                }
                .fixedSize(horizontal: false, vertical: true)
                .padding(10)
                .background(Color.orange.opacity(0.12), in: RoundedRectangle(cornerRadius: 6))
            }
            if viewModel.activeCaptionsStale {
                Button(L10n.text("LaneUIExportWithoutCaptions")) {
                    viewModel.confirmExportOptions(options, omittingCaptions: true)
                }
                .accessibilityHint(L10n.text("LaneUIOmitTracks"))
            }
            HStack {
                Spacer()
                Button(L10n.text("StudioCancel"), action: viewModel.cancelExportOptions)
                    .keyboardShortcut(.cancelAction)
                if viewModel.activeCaptionsStale {
                    Button(L10n.text("LaneUIReviewCaptions"), action: viewModel.reviewCaptionsBeforeExport)
                        .keyboardShortcut(.defaultAction)
                } else {
                    Button(L10n.text("StudioLabelExport")) { viewModel.confirmExportOptions(options) }
                        .keyboardShortcut(.defaultAction)
                }
            }
        }
        .padding(16)
        .frame(width: 320)
    }
}

/// What Export Audio's popover holds: the format and, for an M4A, the bitrate, with what the file
/// comes to. The sound is the whole export's, narration and every edit included.
private struct StudioAudioExportOptionsView: View {
    @State private var options: StudioAudioExportOptionsModel
    @ObservedObject var viewModel: StudioViewModel

    init(options: StudioAudioExportOptionsModel, viewModel: StudioViewModel) {
        _options = State(initialValue: options)
        self.viewModel = viewModel
    }

    private static func sizeText(_ bytes: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
    }

    private var estimateText: String {
        let size = Self.sizeText(options.estimatedBytes)
        return options.choice.format.hasQuality ? L10n.format("LaneUIAboutSize", size) : L10n.format("LaneUILosslessSize", size)
    }

    private var formatSummary: String {
        switch options.choice.format {
        case .m4a: L10n.text("LaneUIM4ASummary")
        case .wav: L10n.text("LaneUIWavSummary")
        }
    }

    private var detailsText: String {
        switch options.choice.format {
        case .m4a:
            let bitrate = StudioAudioExportPresets.bitrateText(StudioAudioExportPresets.bitrate(options.choice.quality))
            return L10n.format("LaneUIAACDetails", bitrate)
        case .wav:
            return L10n.text("LaneUIPCMDetails")
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("StudioLabelExportAudio"))
                .font(.headline)
                .accessibilityAddTraits(.isHeader)

            VStack(alignment: .leading, spacing: 4) {
                Picker(L10n.text("StudioLabelFormat"), selection: $options.choice.format) {
                    ForEach(StudioAudioExportFormat.allCases, id: \.self) { format in
                        Text(format.label).tag(format)
                    }
                }
                .pickerStyle(.segmented)
                .accessibilityHint(formatSummary)
                Text(formatSummary)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
            }

            if options.choice.format.hasQuality {
                Picker(L10n.text("StudioLabelQuality"), selection: $options.choice.quality) {
                    ForEach(options.qualities, id: \.quality) { option in
                        Text("\(StudioPlanText.quality(option.quality)) – \(StudioAudioExportPresets.bitrateText(option.bitrate)) · \(Self.sizeText(option.estimatedBytes))")
                            .tag(option.quality)
                    }
                }
                .help(L10n.text("LaneUIBitrateHelp"))
            }

            VStack(alignment: .leading, spacing: 2) {
                Text(estimateText)
                    .font(.body.weight(.semibold))
                Text(detailsText)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(8)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 6))
            .accessibilityElement(children: .combine)

            Text(L10n.text("LaneUIAudioEdits"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            if options.isTooLarge {
                Label(StudioExporter.Error.wavTooLarge.studioDisplayMessage, systemImage: "exclamationmark.triangle.fill")
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(8)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(Color.orange.opacity(0.12), in: RoundedRectangle(cornerRadius: 6))
            }

            HStack {
                Spacer()
                Button(L10n.text("StudioCancel"), action: viewModel.cancelAudioExportOptions)
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("StudioLabelExport")) { viewModel.confirmAudioExportOptions(options) }
                    .keyboardShortcut(.defaultAction)
                    .disabled(options.isTooLarge)
            }
        }
        .padding(16)
        .frame(width: 320)
    }
}

// MARK: - Export Overlay

private struct StudioExportOverlay: View {
    let progress: Double
    var title = L10n.text("LaneUIExporting")
    let onCancel: () -> Void

    var body: some View {
        let fraction = min(max(progress, 0), 1)

        ZStack {
            Color.black.opacity(0.25)
            VStack(spacing: 12) {
                Text(title)
                    .font(.headline)
                ProgressView(value: fraction)
                    .frame(width: 240)
                    .accessibilityLabel(L10n.text("LaneUIExportProgress"))
                Text(StudioEditorModel.percentText(fraction))
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
                // Esc also cancels: the window handles it, so the button takes no key equivalent.
                Button(L10n.text("StudioCancel")) {
                    onCancel()
                }
            }
            .padding(24)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
        }
    }
}
