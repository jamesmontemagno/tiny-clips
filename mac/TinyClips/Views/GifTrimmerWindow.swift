import AppKit
import SwiftUI
import ImageIO

// MARK: - GIF Data passed from GifWriter

struct GifCaptureData: Sendable {
    let frames: [CGImage]
    let timing: GifTiming
    let maxWidth: CGFloat

    init(frames: [CGImage], frameDelay: Double, maxWidth: CGFloat) throws {
        try self.init(frames: frames, timing: GifTiming(frameCount: frames.count, frameDelay: frameDelay), maxWidth: maxWidth)
    }

    init(frames: [CGImage], frameDelays: [Double], maxWidth: CGFloat) throws {
        try self.init(frames: frames, timing: GifTiming(frameDelays: frameDelays, frameCount: frames.count), maxWidth: maxWidth)
    }

    private init(frames: [CGImage], timing: GifTiming, maxWidth: CGFloat) {
        self.frames = frames
        self.timing = timing
        self.maxWidth = maxWidth
    }

    func replacingFrames(_ frames: [CGImage]) throws -> GifCaptureData {
        guard frames.count == timing.frameDelays.count else { throw GifTimingError.misalignedFrames }
        return GifCaptureData(frames: frames, timing: timing, maxWidth: maxWidth)
    }

    func selecting(_ range: ClosedRange<Int>, speed: Double) throws -> GifCaptureData {
        let selectedTiming = try timing.selecting(range).scaled(by: speed)
        return GifCaptureData(frames: Array(frames[range]), timing: selectedTiming, maxWidth: maxWidth)
    }

    init(contentsOf url: URL, defaultFrameDelay: Double = 0.1) throws {
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else {
            throw CocoaError(.fileReadCorruptFile)
        }

        let frameCount = CGImageSourceGetCount(source)
        var decodedFrames: [CGImage] = []
        decodedFrames.reserveCapacity(frameCount)
        var delays: [Double] = []
        delays.reserveCapacity(frameCount)

        for index in 0..<frameCount {
            guard let frame = CGImageSourceCreateImageAtIndex(source, index, nil) else {
                throw CocoaError(.fileReadCorruptFile)
            }
            decodedFrames.append(frame)

            let properties = CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any]
            let gifProperties = properties?[kCGImagePropertyGIFDictionary] as? [CFString: Any]
            delays.append(GifTiming.decodedDelay(
                unclamped: gifProperties?[kCGImagePropertyGIFUnclampedDelayTime] as? Double,
                clamped: gifProperties?[kCGImagePropertyGIFDelayTime] as? Double,
                fallback: defaultFrameDelay
            ))
        }

        guard let width = decodedFrames.map(\.width).max() else {
            throw CocoaError(.fileReadCorruptFile)
        }
        try self.init(frames: decodedFrames, frameDelays: delays, maxWidth: CGFloat(width))
    }
}

// MARK: - Window

final class GifTrimmerWindow: NSWindow, NSWindowDelegate {
    private var onComplete: ((URL?) -> Void)?
    private(set) var didComplete = false
    private let menuActions = TrimmerMenuActions()
    fileprivate let frameHandoff = FrameAnnotationHandoff()
    private var model: GifTrimmerViewModel?
    private var loadTask: Task<Void, Never>?
    private var discardsCaptureOnCancel = false
    fileprivate var confirmDiscard: (() -> Void)?

    convenience init(
        source: GifEditorSource? = nil,
        outputURL: URL,
        sourceURL: URL? = nil,
        defaultFrameDelay: Double = 0.1,
        discardsCaptureOnCancel: Bool = false,
        onComplete: @escaping (URL?) -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 820, height: 620),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        self.onComplete = onComplete
        self.discardsCaptureOnCancel = discardsCaptureOnCancel
        title = L10n.text("TrimEditGif")
        isReleasedWhenClosed = false
        delegate = self
        contentMinSize = NSSize(width: 560, height: 460)
        center()
        TrimmerMenuCommands.installIfNeeded()
        if let source {
            install(source, outputURL: outputURL, sourceURL: discardsCaptureOnCancel || source.isVideo ? nil : sourceURL ?? outputURL)
        } else {
            load(sourceURL ?? outputURL, outputURL: outputURL, defaultFrameDelay: defaultFrameDelay)
        }
    }

    private func load(_ url: URL, outputURL: URL, defaultFrameDelay: Double) {
        contentView = NSHostingView(rootView: ProgressView(L10n.text("TrimOpeningGif")).padding())
        loadTask = Task.detached(priority: .userInitiated) { [weak self] in
            do {
                let source = try GifEditorSource(contentsOf: url, defaultFrameDelay: defaultFrameDelay)
                try Task.checkCancellation()
                await self?.install(source, outputURL: outputURL, sourceURL: url)
            } catch {
                if !Task.isCancelled {
                    await self?.loadFailed(error.localizedDescription, url: url, outputURL: outputURL, delay: defaultFrameDelay)
                }
            }
        }
    }

    private func loadFailed(_ message: String, url: URL, outputURL: URL, delay: Double) {
        guard !didComplete else { return }
        contentView = NSHostingView(rootView: VStack(spacing: 12) {
            Label(L10n.text("TrimOpenFailed"), systemImage: "exclamationmark.triangle").font(.headline)
            Text(message)
            Button(L10n.text("TrimRetry")) { [weak self] in self?.load(url, outputURL: outputURL, defaultFrameDelay: delay) }
        }.padding())
    }

    private func install(_ source: GifEditorSource, outputURL: URL, sourceURL: URL?) {
        guard !didComplete else { return }
        let model = GifTrimmerViewModel(source: source, sourceURL: sourceURL)
        self.model = model
        title = "\(L10n.text("TrimEditGif")) — \(source.suggestedName)"
        contentView = NSHostingView(rootView: GifTrimmerView(
            model: model, outputURL: outputURL, sourceURL: sourceURL,
            discardsCaptureOnCancel: discardsCaptureOnCancel, menuActions: menuActions,
            frameHandoff: frameHandoff, window: self,
            onDone: { [weak self] result in self?.completeWith(result) }
        ))
    }

    private func completeWith(_ url: URL?) {
        guard !didComplete, let callback = onComplete else { return }
        didComplete = true
        onComplete = nil
        confirmDiscard = nil
        menuActions.clear()
        frameHandoff.detach()
        loadTask?.cancel()
        model?.close()
        TinyClipsActivationPolicy.endPresentation(of: self)
        callback(url)
        orderOut(nil)
#if APPSTORE
        guard model?.source.isVideo != true else { return }
        DispatchQueue.main.async {
            StoreReviewPromptCoordinator.shared.editorWindowClosed()
        }
#endif
    }

    func stopSelectionForQuit() -> Task<Void, Never>? {
        guard let model, model.source.isVideo else { return nil }
        let drain = model.close()
        completeWith(nil)
        return drain
    }

    func windowWillClose(_ notification: Notification) {
        if model?.source.isVideo == true { completeWith(nil) }
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        guard !didComplete else { return true }
        guard model?.isSaving != true else { return false }
        if discardsCaptureOnCancel {
            confirmDiscard?()
            return false
        }
        completeWith(nil)
        return true
    }

    override func cancelOperation(_ sender: Any?) {
        guard attachedSheet == nil else { return }
        if let close = menuActions.closeWithEscape { close() }
        else { performClose(sender) }
    }

    @objc func trimmerAnnotateFrame(_ sender: Any?) { menuActions.annotateFrame?() }
    @objc func trimmerSaveFrame(_ sender: Any?) { menuActions.saveFrame?() }
    @objc func trimmerCopyFrame(_ sender: Any?) { menuActions.copyFrame?() }
    @objc func trimmerSaveTrimmed(_ sender: Any?) { menuActions.saveTrimmed?() }
    @objc func trimmerSaveAllFrames(_ sender: Any?) { menuActions.saveAllFrames?() }
    @objc func trimmerTogglePlayback(_ sender: Any?) { menuActions.togglePlayback?() }
    @objc func trimmerPreviousFrame(_ sender: Any?) { menuActions.previousFrame?() }
    @objc func trimmerNextFrame(_ sender: Any?) { menuActions.nextFrame?() }
    @objc func copy(_ sender: Any?) { menuActions.copyFrame?() }

    override func validateMenuItem(_ item: NSMenuItem) -> Bool {
        let copy = item.action == NSSelectorFromString("copy:")
        guard copy || menuActions.handles(item.action) else { return super.validateMenuItem(item) }
        guard isKeyWindow, let model else { return false }
        if item.action == NSSelectorFromString("trimmerSaveTrimmed:") { item.title = model.saveTitle }
        guard attachedSheet == nil, !model.isSaving, !model.isCropping else { return false }
        if item.action == NSSelectorFromString("trimmerSaveTrimmed:") {
            return model.canSave && menuActions.saveTrimmed != nil
        }
        if copy || item.action == NSSelectorFromString("trimmerCopyFrame:") || item.action == NSSelectorFromString("trimmerSaveFrame:")
            || item.action == NSSelectorFromString("trimmerAnnotateFrame:") {
            guard model.currentFrameCGImage != nil else { return false }
        }
        if item.action == NSSelectorFromString("trimmerPreviousFrame:"), model.previewIndex == 0 { return false }
        if item.action == NSSelectorFromString("trimmerNextFrame:"), model.previewIndex + 1 >= model.activeSamples.count { return false }
        return copy ? menuActions.copyFrame != nil : menuActions.canPerform(item.action)
    }
}

// MARK: - Editor

private struct GifTrimmerView: View {
    @ObservedObject var model: GifTrimmerViewModel
    let outputURL: URL
    let sourceURL: URL?
    let discardsCaptureOnCancel: Bool
    let menuActions: TrimmerMenuActions
    @ObservedObject var frameHandoff: FrameAnnotationHandoff
    weak var window: GifTrimmerWindow?
    let onDone: (URL?) -> Void

    @State private var actualSize = false
    @State private var showFit = false
    @State private var showDeleteConfirmation = false
    @State private var showEscapeConfirmation = false
    @State private var escapePrompt: TrimmerEscapePrompt = .closeTrimmer
    private enum Control: Hashable { case crop, inPoint, recovery }
    @State private var cropInvoker: Control = .crop
    @FocusState private var focus: Control?
    @AccessibilityFocusState private var accessibleFocus: Control?

    private var outputDescription: String {
        let detail = model.statusDetail
        return detail.isEmpty ? model.outputSummary : "\(model.outputSummary). \(detail)"
    }

    var body: some View {
        VStack(spacing: 8) {
            toolbar
            GifEditorPreview(model: model, actualSize: actualSize)
                .copyToast(model.copyFeedback)
            if !model.isCropping {
                transport
                Divider()
                footer
            }
        }
        .padding(12)
        .frame(minWidth: 560, minHeight: 460)
        .disabled(model.isSaving)
        .overlay { if model.isSaving { ProgressOverlayView(title: L10n.text("TrimSavingProgress")) } }
        .trimmerEscapeConfirmation(escapePrompt, media: .gif, isPresented: $showEscapeConfirmation, onConfirm: { onDone(nil) })
        .confirmationDialog(
            sourceURL.map { L10n.format("TrimDeleteFile", $0.lastPathComponent) } ?? L10n.text("TrimDeleteGifTitle"),
            isPresented: $showDeleteConfirmation, titleVisibility: .visible
        ) {
            Button(L10n.text("TrimDeleteOriginal"), role: .destructive, action: deleteSource)
            Button(L10n.text("TrimCancel"), role: .cancel) {}.keyboardShortcut(.defaultAction)
        } message: {
            Text(L10n.text("TrimDeleteGifMessage"))
        }
        .onAppear(perform: configureMenuActions)
        .onChange(of: model.isCropping) { _, cropping in
            if !cropping {
                let target = model.smallest == nil ? Control.crop : cropInvoker
                focus = target
                accessibleFocus = target
            }
        }
        .onChange(of: outputDescription) { _, description in
            if !model.isCropping, window?.isKeyWindow == true {
                AccessibilityNotification.Announcement(description).post()
            }
        }
    }

    @ViewBuilder
    private var toolbar: some View {
        if model.isCropping {
            HStack {
                let rect = model.draft ?? model.source.canvas
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.format("TrimCropSize", Int(rect.width), Int(rect.height), Int(rect.minX), Int(rect.minY)))
                        .fontWeight(.semibold).monospacedDigit()
                    Text(L10n.text("TrimCropKeys"))
                        .font(.caption).foregroundStyle(.secondary)
                }
                Spacer(minLength: 0)
                Button(L10n.text("TrimReset")) { model.draft = nil }.accessibilityLabel(L10n.text("TrimResetCrop"))
                Button(L10n.text("TrimCancel")) { model.finishCrop(apply: false) }.accessibilityLabel(L10n.text("TrimCancelCrop"))
                Button(L10n.text("TrimApplyCrop")) { model.finishCrop(apply: true) }
                    .buttonStyle(.borderedProminent).keyboardShortcut(.defaultAction)
            }
        } else {
            HStack(spacing: 8) {
                Button(L10n.text("TrimCrop"), systemImage: "crop") { cropInvoker = .crop; model.startCrop() }
                    .fixedSize().help(L10n.text("TrimCropHelp"))
                    .focused($focus, equals: .crop).accessibilityFocused($accessibleFocus, equals: .crop)
                frameMenu
                Spacer(minLength: 0)
                Text(L10n.text("TrimOutputSpeed")).foregroundStyle(.secondary).fixedSize()
                Picker(L10n.text("TrimOutputSpeed"), selection: $model.speed) {
                    ForEach(GifTrimmerViewModel.speedOptions, id: \.self) { speed in
                        Text("\(speed.formatted())×").tag(speed)
                    }
                }
                .labelsHidden().pickerStyle(.menu).fixedSize().accessibilityLabel(L10n.text("TrimOutputSpeed"))
                .help(L10n.text("TrimGifSpeedHelp"))
                fitButton
                if sourceURL != nil, !discardsCaptureOnCancel, !model.source.isVideo {
                    Button(L10n.text("TrimDeleteOriginalMenu"), systemImage: "trash", role: .destructive) {
                        model.stopPlayback()
                        showDeleteConfirmation = true
                    }
                    .labelStyle(.iconOnly).help(L10n.text("TrimDeleteGifHelp"))
                }
            }
        }
    }

    private var frameMenu: some View {
        Menu {
            Button(L10n.text("TrimAnnotate"), systemImage: "pencil.tip", action: annotateCurrentFrame)
                .help(frameHandoff.isOpen ? L10n.text("TrimShowFrame") : L10n.text("TrimGifAnnotateHelp"))
                .disabled(model.currentFrameCGImage == nil)
            Divider()
            Button(L10n.text("TrimCopyFrame"), systemImage: "doc.on.doc", action: copyCurrentFrame)
                .help(L10n.text("TrimGifCopyHelp"))
                .disabled(model.currentFrameCGImage == nil)
            Button(L10n.text("TrimSaveImage"), systemImage: "square.and.arrow.down", action: saveCurrentFrame)
                .help(L10n.text("TrimGifSaveHelp"))
                .disabled(model.currentFrameCGImage == nil)
            if !model.source.isVideo {
                Divider()
                Button(L10n.text("TrimSaveAllFrames"), systemImage: "photo.stack", action: saveAllFrames)
                    .help(L10n.text("TrimSaveAllHelp"))
            }
        } label: { Label(L10n.text("TrimFrame"), systemImage: "photo") }
        .fixedSize().accessibilityLabel(L10n.text("TrimFrameActions")).help(L10n.text("TrimGifFrameHelp"))
    }

    private var transport: some View {
        VStack(spacing: 4) {
            HStack(spacing: 8) {
                playbackButtons
                VStack(alignment: .leading, spacing: 1) {
                    Text("\(String(format: "%.2f", Double(model.instant) / 100)) / \(model.durationLabel)")
                    Text(L10n.format("TrimFrameCount", model.previewIndex + 1, model.activeSamples.count))
                        .foregroundStyle(.secondary)
                }
                .font(.caption).fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                previewControls
            }
            HStack(spacing: 8) {
                Button(model.isPreviewingJoin ? L10n.text("TrimStopJoin") : L10n.text("TrimPreviewJoin"), systemImage: "repeat") {
                    model.toggleJoinPreview()
                }
                .help(L10n.text("TrimJoinHelp"))
                Spacer(minLength: 0)
                Text(L10n.text("TrimFinalHold")).foregroundStyle(.secondary)
                Picker(L10n.text("TrimFinalHold"), selection: $model.finalHold) {
                    Text(L10n.text("TrimOff")).tag(0)
                    Text("0.5 s").tag(50)
                    Text(L10n.text("TrimLabel1S")).tag(100)
                    Text(L10n.text("TrimLabel2S")).tag(200)
                }
                .labelsHidden().pickerStyle(.menu)
                .help(L10n.text("TrimFinalHoldHelp"))
            }
            GifTrimSlider(
                trimStart: $model.trimStartFrame, trimEnd: $model.trimEndFrame,
                currentFrame: model.currentFrameIndex, totalFrames: model.totalFrames,
                onSeek: { model.seekTo(frame: $0) }
            )
            .frame(height: 40)
            HStack {
                Stepper("\(L10n.text("TrimIn")) \(model.trimStartFrame + 1)", value: $model.trimStartFrame, in: 0...model.trimEndFrame)
                    .focused($focus, equals: .inPoint).accessibilityFocused($accessibleFocus, equals: .inPoint)
                    .accessibilityLabel(L10n.text("TrimStartFrame")).accessibilityValue("\(model.trimStartFrame + 1)")
                Spacer()
                Text(model.selectionSummary).fontWeight(.semibold)
                Spacer()
                Stepper("\(L10n.text("TrimOut")) \(model.trimEndFrame + 1)", value: $model.trimEndFrame, in: model.trimStartFrame...(model.totalFrames - 1))
                    .accessibilityLabel(L10n.text("TrimEndFrame")).accessibilityValue("\(model.trimEndFrame + 1)")
            }
            .font(.caption)
        }
        .monospacedDigit()
    }

    private var playbackButtons: some View {
        HStack(spacing: 4) {
            Button(L10n.text("TrimPreviousFrame"), systemImage: "backward.end.fill") { model.stepFrame(by: -1) }
                .disabled(model.previewIndex == 0).help(L10n.text("TrimPreviousFrame"))
            Button(model.isPlaying ? L10n.text("TrimPause") : L10n.text("TrimPlayLoop"), systemImage: model.isPlaying ? "pause.fill" : "play.fill") {
                model.togglePlayback()
            }
            .help(model.isPlaying ? L10n.text("TrimPause") : L10n.text("TrimPlayLoopHelp"))
            Button(L10n.text("TrimNextFrame"), systemImage: "forward.end.fill") { model.stepFrame(by: 1) }
                .disabled(model.previewIndex + 1 >= model.activeSamples.count).help(L10n.text("TrimNextFrame"))
        }
        .labelStyle(.iconOnly).fixedSize()
    }

    private var previewControls: some View {
        HStack(spacing: 6) {
            if model.winner != nil {
                Text(L10n.text("TrimPreviewOnly")).font(.caption).foregroundStyle(.secondary)
                Picker(L10n.text("TrimPreviewOnly"), selection: Binding(get: { model.showingFitted }, set: { model.selectPreview(fitted: $0) })) {
                    Text(L10n.text("TrimEdited")).tag(false)
                    Text(L10n.text("TrimFitted")).tag(true)
                }
                .help(L10n.text("TrimCompareHelp"))
                .accessibilityHint(L10n.text("TrimFittedHint"))
            }
            Text(L10n.text("TrimZoom")).font(.caption).foregroundStyle(.secondary)
            Picker(L10n.text("TrimPreviewZoom"), selection: $actualSize) {
                Text(L10n.text("TrimFit")).tag(false)
                Text("1:1").tag(true)
            }
            .help(L10n.text("TrimZoomHelp"))
        }
        .pickerStyle(.segmented).labelsHidden().controlSize(.small).fixedSize()
    }

    private var footer: some View {
        HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 2) {
                Text(model.outputSummary).font(.headline)
                let status = model.status
                if !status.isEmpty {
                    let detail = model.statusDetail
                    Text(status).font(.caption).foregroundStyle(.secondary).lineLimit(3)
                        .help(detail).accessibilityLabel(detail)
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
            .textSelection(.enabled).accessibilityElement(children: .combine)
            statusAction
            saveActions
        }
    }

    @ViewBuilder
    private var statusAction: some View {
        if model.isMeasuring {
            ProgressView().controlSize(.small).accessibilityLabel(L10n.text("TrimMeasuringGif"))
            Button(L10n.text("TrimCancelFit"), action: model.cancelMeasurement).accessibilityLabel(L10n.text("TrimCancelMeasurement"))
        } else if model.saveError != nil {
            Button(L10n.text("TrimRetry"), action: save).accessibilityLabel(L10n.text("TrimRetrySave"))
        } else if model.previewError != nil {
            Button(L10n.text("TrimRetry"), action: model.display).accessibilityLabel(L10n.text("TrimRetryPreview"))
        } else if model.smallest != nil {
            Menu(L10n.text("TrimAdjust")) {
                Button(L10n.text("TrimCrop")) { cropInvoker = .recovery; model.startCrop() }
                Button(L10n.text("TrimShorten")) { focus = .inPoint; accessibleFocus = .inPoint }
                Divider()
                Button(L10n.text("TrimRaise")) { showFit = true }
                Button(L10n.text("TrimTurnOff")) { model.preset = 0 }
            }
            .fixedSize().accessibilityLabel(L10n.text("TrimAdjustLabel"))
            .focused($focus, equals: .recovery).accessibilityFocused($accessibleFocus, equals: .recovery)
        } else if model.preset != 0, model.limit?.bytes != 0, model.winner == nil {
            Button(L10n.text("TrimRetry"), action: model.measure).accessibilityLabel(L10n.text("TrimRetryMeasure"))
        }
    }

    private var fitButton: some View {
        Button { showFit.toggle() } label: {
            HStack(spacing: 5) {
                Text(model.preset == 0 ? L10n.text("TrimLimitOff") : model.limitLabel)
                    .lineLimit(1).truncationMode(.middle)
                Image(systemName: "chevron.down").font(.caption2)
            }
        }
        .accessibilityLabel(L10n.text("TrimLimit")).accessibilityValue(model.limitLabel)
        .help(L10n.format("TrimLimitValue", model.limitLabel))
        .popover(isPresented: $showFit) {
            VStack(alignment: .leading, spacing: 12) {
                Text(L10n.text("TrimLimitTitle")).font(.headline)
                Picker(L10n.text("TrimLimit"), selection: $model.preset) {
                    Text(L10n.text("TrimOff")).tag(0)
                    ForEach(GifTrimmerViewModel.presets, id: \.self) { Text(L10n.format("TrimUnderMB", $0)).tag($0) }
                    Text(L10n.text("TrimCustom")).tag(-1)
                }
                .labelsHidden()
                if model.preset == -1 {
                    HStack {
                        TextField(L10n.text("TrimUnder"), text: $model.customAmount).accessibilityLabel(L10n.text("TrimUnder"))
                        Picker(L10n.text("TrimUnit"), selection: $model.megabytes) {
                            Text("KB").tag(false)
                            Text("MB").tag(true)
                        }.labelsHidden().fixedSize()
                    }
                    if model.limit?.bytes == 0 {
                        Label(GifEditorError.invalidLimit.localizedDescription, systemImage: "exclamationmark.triangle")
                            .font(.caption).fixedSize(horizontal: false, vertical: true)
                    }
                }
                Text(L10n.text("TrimUnits")).font(.caption).foregroundStyle(.secondary)
                Divider()
                Picker(L10n.text("TrimPriority"), selection: $model.priority) {
                    ForEach(GifFitPriority.allCases, id: \.self) {
                        Text($0 == .sharpText ? L10n.text("TrimSharp") : L10n.text("TrimSmooth")).tag($0)
                    }
                }
                .pickerStyle(.segmented).disabled(model.preset == 0)
                Text(L10n.text("TrimLimitHelp"))
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            .padding().frame(width: 310)
        }
    }

    private var saveActions: some View {
        HStack {
            Button(model.source.isVideo ? L10n.text("TrimCancel") : discardsCaptureOnCancel ? L10n.text("TrimDiscard") : L10n.text("TrimClose")) {
                requestClose(escape: false)
            }
            .help(model.source.isVideo
                ? (model.source.origin == .studio ? L10n.text("TrimReturnStudio") : L10n.text("TrimReturnVideo"))
                : (discardsCaptureOnCancel ? L10n.text("TrimDiscardGifHelp") : L10n.text("TrimCloseHelp")))
            Button(model.saveTitle, action: save)
                .buttonStyle(.borderedProminent).keyboardShortcut("s", modifiers: .command)
                .disabled(!model.canSave).help(outputDescription).accessibilityHint(outputDescription)
        }.fixedSize()
    }

    private func configureMenuActions() {
        window?.confirmDiscard = { requestClose(escape: false) }
        menuActions.closeWithEscape = { requestClose(escape: true) }
        menuActions.annotateFrame = annotateCurrentFrame
        menuActions.saveFrame = saveCurrentFrame
        menuActions.copyFrame = copyCurrentFrame
        menuActions.saveTrimmed = save
        if !model.source.isVideo { menuActions.saveAllFrames = saveAllFrames }
        menuActions.togglePlayback = model.togglePlayback
        menuActions.previousFrame = { model.stepFrame(by: -1) }
        menuActions.nextFrame = { model.stepFrame(by: 1) }
    }

    private func requestClose(escape: Bool) {
        guard !model.isSaving else { return }
        if escape, model.isCropping { model.finishCrop(apply: false); return }
        let prompt = TrimmerEscapePrompt.resolve(
            confirmOnEscape: discardsCaptureOnCancel || (escape && !model.source.isVideo && CaptureSettings.shared.confirmEditorEscape),
            hasUnsavedChanges: model.hasUnsavedChanges,
            discardsUnsavedCapture: discardsCaptureOnCancel
        )
        guard let prompt else { onDone(nil); return }
        model.stopPlayback()
        escapePrompt = prompt
        showEscapeConfirmation = true
    }

    private func deleteSource() {
        guard !model.isSaving, !model.source.isVideo else { return }
        model.cancelMeasurement()
        if let sourceURL {
            do {
                try FileManager.default.removeItem(at: sourceURL)
            } catch let error as CocoaError where error.code == .fileNoSuchFile {
                // Already removed outside the editor.
            } catch {
                SaveService.shared.showError(L10n.format("EditorDeleteFailed", sourceURL.lastPathComponent, error.localizedDescription))
                return
            }
            RecentCaptureStore.shared.remove(url: sourceURL)
        }
        onDone(nil)
    }

    private func save() {
        Task {
            guard model.canSave else { return }
            do {
                let result = try await model.save(to: outputURL)
                onDone(result)
            } catch {
                model.saveError = L10n.format("TrimGifSaveError", error.localizedDescription)
            }
        }
    }

    private func saveAllFrames() {
        guard !model.isSaving, !model.source.isVideo else { return }
        model.stopPlayback()
        model.isSaving = true
        let source = model.source
        let stem = outputURL.deletingPathExtension().lastPathComponent
        let folder = outputURL.deletingLastPathComponent().appendingPathComponent("\(stem) Frames", isDirectory: true)
        let options = ScreenshotEncodingOptions(settings: .shared)
        Task {
            defer { model.isSaving = false }
            do {
                try await Task.detached(priority: .userInitiated) {
                    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                    let digits = max(3, String(source.count).count)
                    let reader = source.reader()
                    for index in 0..<source.count {
                        let filename = String(format: "%@ Frame %0*d.png", stem, digits, index + 1)
                        _ = try ScreenshotCapture.saveImage(reader.read(index), to: folder.appendingPathComponent(filename), options: options)
                    }
                }.value
                SaveService.shared.handleSavedFile(url: folder, type: .gif)
            } catch {
                SaveService.shared.showError(L10n.format("TrimSaveFramesError", error.localizedDescription))
            }
        }
    }

    /// Opens the displayed frame in the screenshot editor as an unsaved video frame, as the video
    /// trimmer does. One frame at a time: while it is open, this brings it forward instead.
    private func annotateCurrentFrame() {
        guard !model.isSaving, !model.isCropping else { return }
        if frameHandoff.isOpen {
            frameHandoff.focus()
            return
        }
        guard let frame = model.currentFrameCGImage else { return }
        model.stopPlayback()
        frameHandoff.open(frame) { [weak window = self.window] error in
            guard let window, !window.didComplete else { return }
            if let error {
                SaveService.shared.showError(error)
                return
            }
            WindowPresenter.shared.present(window)
            AccessibilityAnnouncementService.shared.announce(L10n.text("TrimBackGif"), priority: .medium)
        }
    }

    private func saveCurrentFrame() {
        guard let frame = model.currentFrameCGImage else { return }
        let url = SaveService.shared.generateURL(for: .screenshot, stemSuffix: "Frame")
        if model.source.isVideo, TinyClipsTemporaryFiles.isInsideAnyDirectory(url, directories: [TinyClipsTemporaryFiles.directoryURL]) {
            SaveService.shared.showError(L10n.text("TrimChooseFolder"))
            return
        }
        do {
            _ = try ScreenshotCapture.saveImage(frame, to: url)
            SaveService.shared.handleSavedFile(url: url, type: .screenshot)
        } catch {
            SaveService.shared.showError(L10n.format("TrimCurrentSave", error.localizedDescription))
        }
    }

    private func copyCurrentFrame() {
        guard let frame = model.currentFrameCGImage else { return }
        guard SaveService.shared.copyImageToClipboard(NSImage(cgImage: frame, size: .zero)) else {
            SaveService.shared.showError(L10n.text("TrimCurrentCopy"))
            return
        }
        model.copyFeedback.showToast(L10n.text("TrimCopiedFrame"))
    }
}

// MARK: - Pixel inspection and whole-loop crop

private struct GifEditorPreview: View {
    @ObservedObject var model: GifTrimmerViewModel
    let actualSize: Bool
    @Environment(\.displayScale) private var displayScale
    @State private var pan = CGSize.zero
    @GestureState private var dragging = CGSize.zero

    var body: some View {
        GeometryReader { geo in
            if let frame = model.currentFrameCGImage {
                let inset = model.isCropping ? 2 * GifCropOverlay.gripInset : 0
                let fit = min(max(1, geo.size.width - inset) / CGFloat(frame.width),
                              max(1, geo.size.height - inset) / CGFloat(frame.height))
                let native = ScreenshotEditorZoomMath.nativeSizeScale(fitScale: fit, backingScale: displayScale) ?? 1
                let scale = fit * (actualSize && !model.isCropping ? native : 1)
                let size = CGSize(width: CGFloat(frame.width) * scale, height: CGFloat(frame.height) * scale)
                let delta = CGSize(width: pan.width + dragging.width, height: pan.height + dragging.height)
                let offset = ScreenshotEditorZoomMath.clampedPan(delta, contentSize: size, viewportSize: geo.size)
                Image(decorative: frame, scale: 1)
                    .resizable()
                    .interpolation(actualSize && !model.isCropping ? .none : .high)
                    .frame(width: size.width, height: size.height)
                    .overlay { if model.isCropping { GifCropOverlay(model: model, size: size) } }
                    .offset(offset)
                    .frame(width: geo.size.width, height: geo.size.height)
                    .gesture(DragGesture()
                        .updating($dragging) { value, state, _ in state = value.translation }
                        .onEnded { value in
                            let moved = CGSize(width: pan.width + value.translation.width, height: pan.height + value.translation.height)
                            pan = ScreenshotEditorZoomMath.clampedPan(moved, contentSize: size, viewportSize: geo.size)
                        }, including: actualSize && !model.isCropping ? .gesture : .subviews)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(.quaternary.opacity(0.4))
        .overlay {
            if model.isCropping, let error = model.previewError {
                VStack {
                    Text(error)
                    Button(L10n.text("TrimRetry"), action: model.display).accessibilityLabel(L10n.text("TrimRetryCrop"))
                }
                .padding().onAppear { AccessibilityNotification.Announcement(error).post() }
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 8))
        .onChange(of: actualSize) { pan = .zero }
    }
}

private struct GifCropOverlay: View {
    static let gripInset: CGFloat = 6
    @ObservedObject var model: GifTrimmerViewModel
    let size: CGSize
    @State private var drag: (mode: CropDragMode, original: CGRect)?
    @FocusState private var focused: Bool
    @AccessibilityFocusState private var accessibleFocus: Bool
    private var canvas: CGSize { model.source.canvas.size }
    private var pixels: CGRect { model.draft ?? model.source.canvas }
    private var selection: CGRect {
        CGRect(x: pixels.minX / canvas.width, y: pixels.minY / canvas.height,
               width: pixels.width / canvas.width, height: pixels.height / canvas.height)
    }

    var body: some View {
        let rect = selection.applying(CGAffineTransform(scaleX: size.width, y: size.height))
        Canvas { context, _ in
            // Give edge grips room to draw without changing the gesture's image coordinates.
            context.translateBy(x: Self.gripInset, y: Self.gripInset)
            var mask = Path(CGRect(origin: .zero, size: size))
            mask.addRect(rect)
            context.fill(mask, with: .color(.black.opacity(0.45)), style: FillStyle(eoFill: true))
            context.stroke(Path(rect), with: .color(.white), lineWidth: 2)
            for handle in CropHandle.allCases {
                let point = ScreenshotEditorCropMath.handlePoint(handle, in: rect)
                let grip = Path(CGRect(x: point.x - 5, y: point.y - 5, width: 10, height: 10))
                context.fill(grip, with: .color(.white))
                context.stroke(grip, with: .color(.black), lineWidth: 1)
            }
        }
        .padding(-Self.gripInset)
        .contentShape(Rectangle().inset(by: -Self.gripInset))
        .gesture(DragGesture(minimumDistance: 1).onChanged(update).onEnded { _ in drag = nil; focused = true })
        .focusable().focused($focused)
        .onAppear { focused = true; accessibleFocus = true }
        .onKeyPress(keys: [.leftArrow, .rightArrow, .upArrow, .downArrow], phases: [.down, .repeat]) { key in
            let dx: CGFloat = key.key == .leftArrow ? -1 : key.key == .rightArrow ? 1 : 0
            let dy: CGFloat = key.key == .upArrow ? -1 : key.key == .downArrow ? 1 : 0
            adjust(dx, dy, resize: key.modifiers.contains(.option))
            return .handled
        }
        .accessibilityElement()
        .accessibilityLabel(L10n.text("TrimCropSelection"))
        .accessibilityValue(L10n.format("TrimCropValue", Int(pixels.width), Int(pixels.height), Int(pixels.minX), Int(pixels.minY)))
        .accessibilityFocused($accessibleFocus)
        .accessibilityHint(L10n.text("TrimCropHint"))
        .accessibilityActions {
            Button(L10n.text("TrimMoveLeft")) { adjust(-1, 0) }
            Button(L10n.text("TrimMoveRight")) { adjust(1, 0) }
            Button(L10n.text("TrimMoveUp")) { adjust(0, -1) }
            Button(L10n.text("TrimMoveDown")) { adjust(0, 1) }
            Button(L10n.text("TrimNarrower")) { adjust(-1, 0, resize: true) }
            Button(L10n.text("TrimWider")) { adjust(1, 0, resize: true) }
            Button(L10n.text("TrimShorter")) { adjust(0, -1, resize: true) }
            Button(L10n.text("TrimTaller")) { adjust(0, 1, resize: true) }
        }
    }

    private func adjust(_ x: CGFloat, _ y: CGFloat, resize: Bool = false) {
        let delta = CGSize(width: x, height: y)
        let rect = ScreenshotEditorCropMath.adjusted(selection, movingBy: resize ? .zero : delta,
                                                      growingBy: resize ? delta : .zero, imageSize: canvas)
        model.draft = ScreenshotEditorCropMath.pixelRect(for: rect, imageSize: canvas)
    }

    private func update(_ value: DragGesture.Value) {
        let start = CGPoint(x: value.startLocation.x / size.width, y: value.startLocation.y / size.height)
        let end = CGPoint(x: value.location.x / size.width, y: value.location.y / size.height)
        if drag == nil {
            let mode = ScreenshotEditorCropMath.dragMode(at: start, selection: model.draft == nil ? nil : selection,
                                                        tolerance: ScreenshotEditorCropMath.hitTolerance(forDisplaySize: size))
            drag = (mode, selection)
        }
        guard let drag else { return }
        let rect: CGRect
        switch drag.mode {
        case .create:
            rect = ScreenshotEditorCropMath.created(from: start, to: end, square: false, imageSize: canvas)
        case .move:
            rect = ScreenshotEditorCropMath.moved(drag.original, by: CGSize(width: end.x - start.x, height: end.y - start.y))
        case .resize(let handle):
            rect = ScreenshotEditorCropMath.resized(drag.original, handle: handle, to: end)
        }
        if let pixels = ScreenshotEditorCropMath.pixelRect(for: rect, imageSize: canvas) { model.draft = pixels }
    }
}

// MARK: - GIF Trim Slider

private struct GifTrimSlider: View {
    @Binding var trimStart: Int
    @Binding var trimEnd: Int
    let currentFrame: Int
    let totalFrames: Int
    let onSeek: (Int) -> Void

    @State private var dragStartValue: Int = 0
    @State private var dragEndValue: Int = 0
    @State private var draggingStart = false
    @State private var draggingEnd = false

    private let handleWidth: CGFloat = 12
    private let trackHeight: CGFloat = 32

    var body: some View {
        GeometryReader { geo in
            let usable = max(1, geo.size.width - handleWidth * 2)
            let startX = totalFrames > 1 ? CGFloat(trimStart) / CGFloat(totalFrames - 1) * usable : 0
            let endX = totalFrames > 1 ? CGFloat(trimEnd) / CGFloat(totalFrames - 1) * usable : usable
            let playheadX = totalFrames > 1 ? handleWidth + CGFloat(currentFrame) / CGFloat(totalFrames - 1) * usable : handleWidth

            ZStack(alignment: .leading) {
                RoundedRectangle(cornerRadius: 4)
                    .fill(.primary.opacity(0.1))
                    .frame(height: trackHeight)
                RoundedRectangle(cornerRadius: 2)
                    .fill(.orange.opacity(0.25))
                    .frame(width: max(0, endX - startX + handleWidth * 2), height: trackHeight)
                    .offset(x: startX)

                let tickInterval = max(1, totalFrames / 30)
                ForEach(Array(stride(from: 0, to: totalFrames, by: tickInterval)), id: \.self) { i in
                    let tickX = totalFrames > 1 ? handleWidth + CGFloat(i) / CGFloat(totalFrames - 1) * usable : handleWidth
                    Rectangle()
                        .fill(.primary.opacity(0.15))
                        .frame(width: 1, height: trackHeight * 0.4)
                        .offset(x: tickX)
                }

                trimHandle(color: .orange)
                    .offset(x: startX)
                    .gesture(
                        DragGesture()
                            .onChanged { value in
                                if !draggingStart {
                                    draggingStart = true
                                    dragStartValue = trimStart
                                }
                                let delta = value.translation.width / usable * CGFloat(max(1, totalFrames - 1))
                                trimStart = max(0, min(Int((CGFloat(dragStartValue) + delta).rounded()), trimEnd))
                            }
                            .onEnded { _ in draggingStart = false }
                    )

                trimHandle(color: .orange)
                    .offset(x: endX + handleWidth)
                    .gesture(
                        DragGesture()
                            .onChanged { value in
                                if !draggingEnd {
                                    draggingEnd = true
                                    dragEndValue = trimEnd
                                }
                                let delta = value.translation.width / usable * CGFloat(max(1, totalFrames - 1))
                                trimEnd = max(trimStart, min(Int((CGFloat(dragEndValue) + delta).rounded()), totalFrames - 1))
                            }
                            .onEnded { _ in draggingEnd = false }
                    )

                Rectangle()
                    .fill(.primary)
                    .frame(width: 2, height: trackHeight + 8)
                    .offset(x: playheadX - 1)
                    .allowsHitTesting(false)
            }
            .contentShape(Rectangle())
            .gesture(DragGesture(minimumDistance: 0).onChanged { value in
                guard !draggingStart, !draggingEnd else { return }
                let normalized = min(max(0, value.location.x - handleWidth), usable) / usable
                onSeek(Int((normalized * CGFloat(totalFrames - 1)).rounded()))
            })
            .accessibilityElement()
            .accessibilityLabel(L10n.text("TrimSourcePlayhead"))
            .accessibilityValue(L10n.format("TrimFrameCount", currentFrame + 1, totalFrames))
            .accessibilityAdjustableAction { direction in
                onSeek(currentFrame + (direction == .increment ? 1 : -1))
            }
        }
    }

    private func trimHandle(color: Color) -> some View {
        RoundedRectangle(cornerRadius: 3)
            .fill(color)
            .frame(width: handleWidth, height: trackHeight)
            .overlay {
                RoundedRectangle(cornerRadius: 2)
                    .fill(.white.opacity(0.4))
                    .frame(width: 3, height: 14)
            }
            .onHover { inside in
                if inside { NSCursor.resizeLeftRight.push() } else { NSCursor.pop() }
            }
    }
}

private struct ProgressOverlayView: View {
    let title: String

    var body: some View {
        ZStack {
            Color.black.opacity(0.2)
                .ignoresSafeArea()

            VStack(spacing: 10) {
                ProgressView()
                    .controlSize(.regular)
                Text(title)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(.horizontal, 18)
            .padding(.vertical, 14)
            .background(.ultraThinMaterial)
            .clipShape(RoundedRectangle(cornerRadius: 10))
        }
    }
}
