import AppKit
import AVKit
import SwiftUI

struct StudioDemoKitButton: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var openingSnapshot: StudioDemoKitSnapshot?

    var body: some View {
        Button("Demo Kit…") { openingSnapshot = viewModel.prepareDemoKit() }
            .disabled(viewModel.demoKitSnapshot == nil)
            .help("Choose local files for a release")
            .sheet(isPresented: Binding(
                get: { openingSnapshot != nil },
                set: { if !$0 { openingSnapshot = nil } }
            )) {
                if let openingSnapshot { StudioDemoKitSheet(viewModel: viewModel, snapshot: openingSnapshot) }
            }
    }
}

private struct StudioDemoKitSheet: View {
    private struct ChapterDraft: Identifiable {
        let chapter: StudioPlanChapter
        var title: String
        var included = true
        var id: String { chapter.id }
    }

    private enum ResultState {
        case writing(URL)
        case saved(URL)
        case failed(URL?, String)
    }

    private struct FrameRequest: Equatable {
        let revision: UUID
        let time: Double
    }

    private struct LoopRequest: Equatable {
        let revision: UUID
        let id: StudioDemoKitSnapshot.Loop.ID
        let attempt = UUID()
    }

    private struct StillPreviewRequest: Equatable {
        let frame: FrameRequest
        let attempt: UUID
        let enabled: Bool
    }

    @ObservedObject var viewModel: StudioViewModel
    @Environment(\.dismiss) private var dismiss
    @State private var snapshot: StudioDemoKitSnapshot
    @State private var revision = UUID()
    @State private var duration: Double
    @State private var subtitles: [StudioResolvedCaption]
    @State private var preset = StudioDemoKitPreset.load()
    @State private var folder: URL?
    @State private var folderError: String?
    @State private var changed = false
    @State private var available = true
    @State private var results: [StudioDemoKitOutput: ResultState] = [:]
    @State private var task: Task<Void, Never>?
    @State private var progress: Double = 0
    @State private var choice: StudioExportChoice
    @State private var codec: VideoCodec

    @State private var approvedSubtitleFormat: StudioCaptionFormat?
    @State private var approvedChapterText: String?
    @State private var chapterDraft: [ChapterDraft]
    @State private var loops: [StudioDemoKitSnapshot.Loop]
    @State private var loopID: StudioDemoKitSnapshot.Loop.ID?
    @State private var loopRequest: LoopRequest?
    @State private var loopPlayback: StudioPlayback?
    @State private var loopReady: LoopRequest?
    @State private var loopReviewed = false
    @State private var loopError: String?
    @State private var stillTime: Double
    @State private var stillRenderer: StudioExporter.FrameRenderer?
    @State private var stillImage: CGImage?
    @State private var stillShown: FrameRequest?
    @State private var stillReviewed: FrameRequest?
    @State private var stillError: String?
    @State private var stillAttempt = UUID()

    init(viewModel: StudioViewModel, snapshot: StudioDemoKitSnapshot) {
        self.viewModel = viewModel
        _snapshot = State(initialValue: snapshot)
        _duration = State(initialValue: snapshot.duration)
        _subtitles = State(initialValue: snapshot.subtitles)
        _chapterDraft = State(initialValue: Self.draft(snapshot))
        _loops = State(initialValue: snapshot.loops)
        _stillTime = State(initialValue: min(viewModel.projectPlayhead, snapshot.duration))
        _choice = State(initialValue: viewModel.makeExportOptions()?.choice ?? .default)
        _codec = State(initialValue: CaptureSettings.shared.videoCodec)
    }

    private var chosenLoop: StudioDemoKitSnapshot.Loop? { loops.first { $0.id == loopID } }
    private var captionFormat: StudioCaptionFormat { StudioCaptionFormat(rawValue: preset.captionFormat) ?? .srt }
    private var chapterPreview: (text: String, message: String?) {
        StudioPlanChapters.preview(chapterDraft.map { ($0.chapter, $0.title, $0.included) })
    }
    private var frameRequest: FrameRequest { .init(revision: revision, time: stillTime) }
    private var stillPreviewRequest: StillPreviewRequest {
        .init(frame: frameRequest, attempt: stillAttempt,
              enabled: preset.outputs.contains(.still) && !saved(.still) && available && !snapshot.wouldDrawStaleCaptions)
    }
    private var isRunning: Bool { task != nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            VStack(alignment: .leading, spacing: 6) {
                Text("Export Demo Kit").font(.headline).accessibilityAddTraits(.isHeader)
                Text("Save the release files you choose. Nothing is uploaded or copied from the project folder.")
                    .foregroundStyle(.secondary)
                HStack {
                    Button(folder == nil ? "Choose Folder…" : "Change Folder…", action: chooseFolder)
                        .disabled(isRunning)
                    Text(verbatim: folder?.path ?? "No destination selected")
                        .foregroundStyle(.secondary)
                        .lineLimit(2)
                        .textSelection(.enabled)
                        .accessibilityLabel("Output folder: \(folder?.path ?? "No destination selected")")
                }
                if let folderError { description(folderError) }
                if changed {
                    Label(
                        available
                            ? "The cut or take changed. Review the refreshed selections before exporting. Saved files are unchanged."
                            : "The cut is no longer available. Saved files are unchanged.",
                        systemImage: "exclamationmark.triangle"
                    )
                    .foregroundStyle(.secondary)
                }
            }
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    ForEach(StudioDemoKitOutput.allCases) { output in
                        outputRow(output)
                        if output != StudioDemoKitOutput.allCases.last { Divider() }
                    }
                }
                .padding(.vertical, 3)
            }
            Divider()
            HStack {
                Button("Remember Output Choices") { preset.remember() }
                    .help("Remembers output types, subtitle format, and GIF fit, not the folder or any project content.")
                    .disabled(isRunning)
                Spacer()
                if isRunning {
                    Button("Cancel Export") { task?.cancel() }
                } else {
                    Button("Close") { dismiss() }.keyboardShortcut(.cancelAction)
                }
                Button("Export Ready Files") {
                    export(StudioDemoKitOutput.allCases.filter { ready($0) })
                }
                .keyboardShortcut(.defaultAction)
                .disabled(isRunning || !StudioDemoKitOutput.allCases.contains(where: { ready($0) }))
            }
        }
        .padding(16)
        .frame(width: 620, height: 615)
        .interactiveDismissDisabled(isRunning)
        .onChange(of: viewModel.demoKitSnapshot) { _, updated in refresh(updated) }
        .onChange(of: loopID) { resetLoopPreview() }
        .onChange(of: preset.captionFormat) { approvedSubtitleFormat = nil }
        .onChange(of: chapterPreview.text) { approvedChapterText = nil }
        .onChange(of: stillTime) { stillReviewed = nil }
        .task(id: loopRequest) {
            if let request = loopRequest { await previewLoop(request) }
        }
        .task(id: stillPreviewRequest) {
            let request = stillPreviewRequest
            if request.enabled { await previewStill(request.frame) }
        }
        .onDisappear {
            task?.cancel()
            loopPlayback?.player.pause()
        }
    }

    private func outputRow(_ output: StudioDemoKitOutput) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Toggle(output.title, isOn: Binding(
                get: { preset.outputs.contains(output) },
                set: { enabled in
                    if enabled { preset.outputs.insert(output) }
                    else {
                        preset.outputs.remove(output)
                        if output == .gif { resetLoopPreview() }
                    }
                }
            ))
            .toggleStyle(.checkbox)
            .fontWeight(.medium)
            .disabled(isRunning || saved(output))
            if case .saved(let url) = results[output] {
                HStack(alignment: .firstTextBaseline) {
                    Label("Saved", systemImage: "checkmark.circle")
                    Text(verbatim: url.path).textSelection(.enabled).lineLimit(2)
                    Spacer(minLength: 4)
                    Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([url]) }
                }
                .font(.callout)
            } else if preset.outputs.contains(output), available {
                outputReview(output).disabled(isRunning)
                if case .writing(let url) = results[output] {
                    Text("Saving \(url.lastPathComponent)…").font(.callout).foregroundStyle(.secondary)
                    if output == .movie { ProgressView(value: progress).accessibilityLabel("Video export progress") }
                    else { ProgressView().controlSize(.small).accessibilityLabel("Exporting \(output.title)") }
                } else if case .failed(let url, let message) = results[output] {
                    HStack(alignment: .firstTextBaseline) {
                        Text(verbatim: url.map { "\($0.lastPathComponent): \(message)" } ?? message)
                            .font(.callout).foregroundStyle(.secondary)
                        Spacer(minLength: 4)
                        Button("Retry") { export([output]) }
                            .accessibilityLabel("Retry \(output.title)")
                            .disabled(isRunning || !ready(output))
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder
    private func outputReview(_ output: StudioDemoKitOutput) -> some View {
        switch output {
        case .movie:
            description(snapshot.wouldDrawStaleCaptions
                ? "Review the finished captions in Studio before saving the video."
                : "The finished video, using your regular Studio export settings.")
        case .subtitles:
            subtitleReview
        case .gif:
            loopReview
        case .still:
            stillReview
        case .chapters:
            chaptersReview
        }
    }

    @ViewBuilder
    private var subtitleReview: some View {
        if subtitles.isEmpty {
            description(snapshot.needsCaptionReview
                ? "The mix changed. Review the finished captions in Studio before exporting subtitles."
                : "Add a finished caption track in Studio to export subtitles timed to the final video.")
        } else {
            Picker("Format", selection: $preset.captionFormat) {
                Text("SubRip (.srt)").tag(StudioCaptionFormat.srt.rawValue)
                Text("WebVTT (.vtt)").tag(StudioCaptionFormat.vtt.rawValue)
            }
            reviewedText(StudioCaptionFiles.write(captionFormat, subtitles), label: "Subtitle preview")
            Toggle("I reviewed these subtitles for release", isOn: Binding(
                get: { approvedSubtitleFormat == captionFormat },
                set: { approvedSubtitleFormat = $0 ? captionFormat : nil }
            ))
            .toggleStyle(.checkbox)
        }
    }

    @ViewBuilder
    private var chaptersReview: some View {
        if chapterDraft.isEmpty {
            description("Include a recorded step to make public chapters.")
        } else {
            description("Only the included timestamps and public titles shown below are saved.")
            ForEach($chapterDraft) { $row in
                HStack {
                    Text(verbatim: row.chapter.timeText).monospacedDigit()
                    TextField("Public title", text: $row.title)
                        .accessibilityLabel("Public title at \(row.chapter.timeText)")
                    Toggle("Include", isOn: $row.included).toggleStyle(.checkbox)
                        .accessibilityLabel("Include chapter at \(row.chapter.timeText)")
                }
            }
            let preview = chapterPreview
            if let message = preview.message {
                description(message.replacingOccurrences(of: "to copy", with: "to export"))
            } else {
                reviewedText(preview.text, label: "Public chapter preview")
                Toggle("I reviewed these public chapters", isOn: Binding(
                    get: { approvedChapterText == chapterPreview.text },
                    set: { approvedChapterText = $0 ? chapterPreview.text : nil }
                ))
                .toggleStyle(.checkbox)
            }
        }
    }

    @ViewBuilder
    private var loopReview: some View {
        if loops.isEmpty {
            description("Include a recorded step to choose a loop.")
        } else {
            Picker("Use for GIF", selection: $loopID) {
                Text("Choose a step or highlight").tag(StudioDemoKitSnapshot.Loop.ID?.none)
                ForEach(loops) { loop in
                    Text(verbatim: loop.range == nil ? "\(loop.title) — Needs review" : loop.title).tag(Optional(loop.id))
                }
            }
            HStack {
                Picker("GIF size", selection: $preset.gifMegabytes) {
                    ForEach(StudioDemoKitPreset.gifLimits, id: \.self) { limit in
                        Text("Under \(limit) MB").tag(limit)
                    }
                }
                Picker("Prioritize", selection: $preset.gifPriority) {
                    ForEach(GifFitPriority.allCases, id: \.rawValue) { priority in
                        Text(verbatim: priority.rawValue).tag(priority.rawValue)
                    }
                }
            }
            if let loop = chosenLoop {
                if let problem = loop.problem {
                    description(problem)
                } else if let range = loop.range {
                    if StudioFinishedCaptionTrack.wouldDrawStale(loop.step.project) {
                        description("Finished captions are omitted from this silent loop because they have not been reviewed for the step.")
                    }
                    if let loopPlayback, loopReady == loopRequest {
                        StudioDemoKitPlayer(player: loopPlayback.player)
                            .aspectRatio(16 / 9, contentMode: .fit)
                            .frame(maxHeight: 200)
                            .accessibilityHidden(true)
                    }
                    HStack {
                        Button(loopReady == nil ? "Preview Loop" : "Replay Loop") {
                            loopPlayback?.player.pause()
                            if let loopPlayback, let request = loopReady, request == loopRequest {
                                Task { try? await play(loopPlayback, loop: loop, request: request) }
                            } else {
                                loopRequest = .init(revision: revision, id: loop.id)
                            }
                        }
                        .disabled(loopRequest != nil && loopReady == nil && loopError == nil)
                        Text("\((range.upperBound - range.lowerBound).formatted(.number.precision(.fractionLength(0...2)))) seconds, no sound")
                            .foregroundStyle(.secondary)
                    }
                    if let loopError { description(loopError) }
                    else if loopReady != nil {
                        Toggle("I reviewed this loop", isOn: $loopReviewed).toggleStyle(.checkbox)
                    }
                }
            }
        }
    }

    @ViewBuilder
    private var stillReview: some View {
        if snapshot.wouldDrawStaleCaptions {
            description("Review the finished captions in Studio before choosing a still.")
        } else if duration > 0 {
            if let stillImage, stillShown == frameRequest {
                Image(stillImage, scale: 1, label: Text("Preview of the PNG exported from the final video"))
                    .resizable()
                    .scaledToFit()
                    .frame(maxHeight: 210)
            } else if let stillError {
                HStack {
                    description(stillError)
                    Button("Retry Preview") { stillAttempt = UUID() }
                }
            } else {
                ProgressView().controlSize(.small).accessibilityLabel("Loading final frame")
            }
            HStack {
                Slider(value: $stillTime, in: 0...duration) { Text("Frame time") }
                    .accessibilityValue(StudioPlanChapters.formatTime(stillTime))
                Text(verbatim: StudioPlanChapters.formatTime(stillTime)).monospacedDigit().accessibilityHidden(true)
            }
            description("The PNG uses the previewed frame with the final edits and redactions.")
            Toggle("Use this frame", isOn: Binding(
                get: { stillReviewed == frameRequest },
                set: { stillReviewed = $0 && stillShown == frameRequest ? frameRequest : nil }
            ))
            .toggleStyle(.checkbox)
            .disabled(stillShown != frameRequest)
        }
    }

    private func reviewedText(_ text: String, label: String) -> some View {
        ScrollView {
            Text(verbatim: text)
                .monospaced()
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
        }
        .frame(height: 82)
        .accessibilityLabel(label)
    }

    private func description(_ text: String) -> some View {
        Text(text).font(.callout).foregroundStyle(.secondary)
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        panel.title = "Choose Demo Kit Folder"
        panel.prompt = "Choose"
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.directoryURL = folder
        guard let chosen = CloudFolderWarning.runPanel(panel, action: .export, checking: .chosen) else { return }
        let hasAccess = chosen.startAccessingSecurityScopedResource()
        defer { if hasAccess { chosen.stopAccessingSecurityScopedResource() } }
        do {
            _ = try viewModel.demoKitOutputFolder(chosen)
            folder = chosen
            folderError = nil
        } catch {
            folderError = error.localizedDescription
            AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .high)
        }
    }

    private func saved(_ output: StudioDemoKitOutput) -> Bool {
        if case .saved = results[output] { return true }
        return false
    }

    private func ready(_ output: StudioDemoKitOutput) -> Bool {
        guard available, folder != nil, preset.outputs.contains(output), !saved(output) else { return false }
        switch output {
        case .movie: return !snapshot.wouldDrawStaleCaptions
        case .subtitles: return approvedSubtitleFormat == captionFormat && !subtitles.isEmpty
        case .gif:
            guard let loop = chosenLoop else { return false }
            return loopReviewed && loopReady?.id == loop.id && loop.problem == nil
        case .still: return !snapshot.wouldDrawStaleCaptions && stillShown == frameRequest && stillReviewed == frameRequest && stillImage != nil
        case .chapters:
            let preview = chapterPreview
            return approvedChapterText == preview.text && preview.message == nil
        }
    }

    private static func draft(_ snapshot: StudioDemoKitSnapshot) -> [ChapterDraft] {
        snapshot.chapters.map { .init(chapter: $0, title: $0.suggestedTitle) }
    }

    private func refresh(_ current: StudioDemoKitSnapshot?) {
        guard !available || current != snapshot else { return }
        changed = true
        task?.cancel()
        available = current != nil
        revision = UUID()
        resetLoopPreview()
        stillRenderer = nil
        stillImage = nil
        stillShown = nil
        stillReviewed = nil
        approvedSubtitleFormat = nil
        approvedChapterText = nil
        guard let current else { return }
        snapshot = current
        duration = current.duration
        subtitles = current.subtitles
        chapterDraft = Self.draft(current)
        loops = current.loops
        if !loops.contains(where: { $0.id == loopID }) { loopID = nil }
        stillTime = min(stillTime, duration)
        choice = viewModel.makeExportOptions()?.choice ?? .default
    }

    private func resetLoopPreview() {
        loopPlayback?.player.pause()
        loopPlayback = nil
        loopRequest = nil
        loopReady = nil
        loopReviewed = false
        loopError = nil
    }

    private func previewLoop(_ request: LoopRequest) async {
        guard let loop = chosenLoop, loop.id == request.id, loop.problem == nil else { return }
        loopError = nil
        do {
            let movie = loop.movie()
            let size = StudioCanvasMath.exportSize(project: movie, longSideLimit: 720)
            let playback = StudioPlayback(project: movie, events: snapshot.events, paths: snapshot.paths,
                                          renderSize: CGSize(width: size.width, height: size.height))
            try await playback.makePlayerItem()
            try await play(playback, loop: loop, request: request)
            guard !Task.isCancelled, loopRequest == request else {
                playback.player.pause()
                return
            }
            loopPlayback = playback
            loopReady = request
        } catch {
            guard !Task.isCancelled, loopRequest == request else { return }
            loopError = "Could not preview this loop: \(error.localizedDescription)"
        }
    }

    private func play(_ playback: StudioPlayback, loop: StudioDemoKitSnapshot.Loop, request: LoopRequest) async throws {
        guard let range = loop.range else { throw StudioEditorInputError("This highlight needs new bounds.") }
        let player = playback.player
        player.isMuted = true
        player.currentItem?.forwardPlaybackEndTime = VideoEditorInput.time(range.upperBound)
        let positioned = await player.seek(to: VideoEditorInput.time(range.lowerBound),
                                           toleranceBefore: .zero, toleranceAfter: .zero)
        try Task.checkCancellation()
        guard loopRequest == request else { throw CancellationError() }
        guard positioned else { throw StudioEditorInputError("Could not position the loop preview.") }
        player.play()
    }

    private func previewStill(_ request: FrameRequest) async {
        stillError = nil
        do {
            // Only the latest scrub position is rendered when the slider moves quickly.
            try await Task.sleep(for: .milliseconds(120))
            let renderer: StudioExporter.FrameRenderer
            if let cached = stillRenderer { renderer = cached }
            else {
                let size = StudioExportPresets.size(project: snapshot.project, resolution: choice.resolution)
                renderer = try await StudioExporter.frameRenderer(
                    project: snapshot.project, events: snapshot.events, paths: snapshot.paths,
                    renderSize: CGSize(width: size.width, height: size.height)
                )
                guard !Task.isCancelled, request.revision == revision else { return }
                stillRenderer = renderer
            }
            let image = try await renderer.image(at: request.time)
            guard !Task.isCancelled, request == frameRequest else { return }
            stillImage = image
            stillShown = request
        } catch {
            guard !Task.isCancelled, request == frameRequest else { return }
            stillError = "Could not preview this frame: \(error.localizedDescription)"
        }
    }

    private func export(_ requested: [StudioDemoKitOutput]) {
        guard !isRunning, let folder, viewModel.prepareDemoKit() == snapshot else {
            refresh(viewModel.demoKitSnapshot)
            return
        }
        let outputs = requested.filter { ready($0) }
        guard !outputs.isEmpty else { return }
        let rendered = snapshot
        let image = stillImage
        let loop = chosenLoop
        let format = captionFormat
        let chapters = chapterPreview.text
        let movieChoice = choice
        let movieCodec = codec
        let limit = GifFitLimit(bytes: preset.gifMegabytes * 1_000_000,
                                priority: GifFitPriority(rawValue: preset.gifPriority) ?? .sharpText)
        loopPlayback?.player.pause()
        task = Task { @MainActor in
            let hasAccess = folder.startAccessingSecurityScopedResource()
            defer {
                if hasAccess { folder.stopAccessingSecurityScopedResource() }
                task = nil
            }
            let outputFolder: URL
            do {
                outputFolder = try viewModel.demoKitOutputFolder(folder)
                folderError = nil
            } catch {
                self.folder = nil
                folderError = error.localizedDescription
                AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .high)
                return
            }
            let validateCommit: @MainActor @Sendable () throws -> Void = { [viewModel] in
                guard viewModel.demoKitSnapshot == rendered else { throw CancellationError() }
                guard try viewModel.demoKitOutputFolder(folder) == outputFolder else {
                    throw StudioEditorInputError("The Demo Kit folder changed. Choose it again before exporting.")
                }
            }
            for output in outputs {
                if Task.isCancelled || viewModel.demoKitSnapshot != rendered { break }
                var url: URL?
                do {
                    let target = try StudioDemoKitFiles.destination(in: outputFolder, filename: output.filename(captionFormat: format))
                    url = target.url
                    results[output] = .writing(target.url)
                    if output == .movie {
                        progress = 0
                        try await rendered.renderMovie(to: target, choice: movieChoice, codec: movieCodec,
                                                       validateCommit: validateCommit, onProgress: { value in
                            Task { @MainActor in progress = value }
                        })
                    } else {
                        let data: Data
                        switch output {
                        case .subtitles: data = Data(StudioCaptionFiles.write(format, rendered.subtitles).utf8)
                        case .gif:
                            guard let loop else { throw StudioEditorInputError("Choose and preview the loop again.") }
                            data = try await rendered.renderLoop(loop, limit: limit)
                        case .still:
                            guard let image else { throw StudioEditorInputError("Preview the still again.") }
                            data = try await StudioDemoKitFiles.png(image)
                        case .chapters: data = Data((chapters + "\n").utf8)
                        case .movie: continue
                        }
                        try validateCommit()
                        try StudioDemoKitFiles.write(data, to: target)
                    }
                    results[output] = .saved(target.url)
                    AccessibilityAnnouncementService.shared.announce("\(output.title) saved.", priority: .medium)
                } catch {
                    if Task.isCancelled || error is CancellationError {
                        results[output] = nil
                        break
                    }
                    results[output] = .failed(url, error.localizedDescription)
                    AccessibilityAnnouncementService.shared.announce("\(output.title) could not be saved.", priority: .high)
                }
            }
        }
    }
}

private struct StudioDemoKitPlayer: NSViewRepresentable {
    let player: AVPlayer

    func makeNSView(context: Context) -> AVPlayerView {
        let view = AVPlayerView()
        view.controlsStyle = .none
        return view
    }

    func updateNSView(_ view: AVPlayerView, context: Context) {
        view.player = player
    }
}
