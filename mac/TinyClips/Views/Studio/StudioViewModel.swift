import AppKit
import AVFoundation
import Combine
import ImageIO
import SwiftUI
import UniformTypeIdentifiers

// These errors also cross the Agent Control boundary. Translate at presentation
// time so their diagnostic descriptions and the protocol remain unchanged.
extension Error {
    var studioDisplayMessage: String {
        switch self {
        case let problem as StudioProjectFolderError:
            switch problem {
            case .externalSource: L10n.text("FolderExternal")
            case .missingFile(let name): L10n.format("FolderMissing", name)
            case .destinationExists: L10n.text("FolderExists")
            case .notAProjectFile: L10n.text("FolderChooseProject")
            case .staleEdit: L10n.text("FolderStaleEdit")
            }
        case let problem as StudioLibraryActionError:
            switch problem {
            case .inUse: L10n.text("ProjectListInUse")
            case .cannotOpenFolder: L10n.text("ProjectListFinderError")
            }
        case let problem as StudioScreenRecording.SaveError:
            switch problem {
            case .nothingToSave: L10n.text("ProjectNoRecording")
            case .noFreeName(let name): L10n.format("ProjectNoFreeName", name)
            }
        case let problem as StudioCaptionFiles.FileError:
            switch problem {
            case .tooLarge: L10n.text("ProjectCaptionsTooLarge")
            case .notText: L10n.text("ProjectCaptionsNotText")
            }
        case let problem as StudioAnnotationTransferError:
            switch problem {
            case .invalid: L10n.text("ProjectInvalidClipboard")
            case .tooLarge: L10n.text("ProjectClipboardLimit")
            case .noPlayback: L10n.text("ProjectNoPlayback")
            case .noRoom: L10n.text("ProjectUIAnnotationNoRoom")
            case .spotlightOverlap: L10n.text("StudioSpotlightOverlap")
            }
        case let problem as StudioBackgroundImageError:
            switch problem {
            case .unsupported: L10n.text("ShotRecoveryUnsupportedImage")
            case .animated: L10n.text("ProjectAnimatedBackground")
            case .tooLarge: L10n.text("ProjectBackgroundTooLarge")
            case .damaged: L10n.text("ProjectDamagedBackground")
            case .missingProjectFolder: L10n.text("ProjectMissingFolder")
            }
        case let problem as StudioExporter.Error:
            switch problem {
            case .nothingToExport: L10n.text("ProjectEmptyTrim")
            case .planOnly: L10n.text("StudioPlanOnlyHelp")
            case .staleFinishedCaptions: L10n.text("ProjectUIReviewOrOmit")
            case .readerSetupFailed: L10n.text("ProjectExportRead")
            case .writerSetupFailed: L10n.text("ProjectExportWrite")
            case .incompleteOutput: L10n.text("ProjectExportIncomplete")
            case .posterDestinationCreationFailed: L10n.text("ProjectPosterDestination")
            case .posterWriteFailed: L10n.text("ProjectPosterWrite")
            case .outputNameTaken(let name): L10n.format("ProjectExportNameTaken", name)
            case .sizeNotEncodable(let width, let height): L10n.format("ProjectExportResolution", width, height)
            case .sizeNeedsHEVC(let width, let height): L10n.format("ProjectExportCodec", width, height)
            case .noSound: L10n.text("StudioNoSound")
            case .wavTooLarge: L10n.text("ProjectUIWavTooLarge")
            case .audioWriterSetupFailed: L10n.text("ProjectExportAudioWrite")
            case .incompleteAudio: L10n.text("ProjectExportAudioIncomplete")
            }
        case let problem as StudioCompositionBuilder.Error:
            switch problem {
            case .screenVideoTrackMissing(let url): L10n.format("ProjectScreenTrackMissing", url.lastPathComponent)
            case .cameraVideoTrackMissing(let url): L10n.format("ProjectCameraTrackMissing", url.lastPathComponent)
            case .screenCompositionTrackCreationFailed: L10n.text("ProjectScreenTrack")
            case .cameraCompositionTrackCreationFailed: L10n.text("ProjectCameraTrack")
            case .timelineTrackCreationFailed: L10n.text("ProjectTimelineTrack")
            case .emptyTimeline: L10n.text("ProjectEmptyTimeline")
            case .unsupportedInstruction: L10n.text("ProjectCompositorInstruction")
            case .outputBufferUnavailable: L10n.text("ProjectCompositorBuffer")
            }
        default: localizedDescription
        }
    }
}

// MARK: - Studio View Model

/// The draft a take recorded with Record Another Segment was also kept as.
struct StudioTakeNotice: Equatable {
    let projectID: String
    let name: String
    var trimmerMessage: String?

    var libraryName: String { StudioTakeDestination(projectID: projectID, name: name).libraryName }
    var message: String {
        if let trimmerMessage { return trimmerMessage }
        let title = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return L10n.format("ProjectUITakeSaved", title.isEmpty ? L10n.text("MenuUntitledRecording") : title)
    }
}

struct StudioTrimDraft: Equatable {
    let clipID: String?
    let isStart: Bool
    let start: Double
    let end: Double
    var edge: Double { isStart ? start : end }
}

/// Where a Studio window's export is. This one value replaces separate flags for the Export and
/// Export Audio popovers, the render and its progress, the kind being rendered, and a close
/// waiting on the render, so combinations such as "exporting audio" with nothing rendering
/// cannot happen.
enum StudioExportState: Equatable {
    enum Kind: Equatable {
        case video, audio
    }

    case idle
    /// The Export or Export Audio popover is asking for the options. `closingAfterward` is a
    /// window close that waits for the export.
    case choosingOptions(Kind, closingAfterward: Bool)
    /// A movie, a step, a highlight or the sound is rendering.
    case exporting(Kind, progress: Double, closingAfterward: Bool)

    var isIdle: Bool { self == .idle }

    /// The kind whose popover is showing.
    var choosingOptions: Kind? {
        if case .choosingOptions(let kind, _) = self { return kind }
        return nil
    }

    /// The kind being rendered.
    var exporting: Kind? {
        if case .exporting(let kind, _, _) = self { return kind }
        return nil
    }

    /// The render's progress from 0 to 1, and 0 while nothing renders.
    var progress: Double {
        if case .exporting(_, let progress, _) = self { return progress }
        return 0
    }

    var closesAfterward: Bool {
        switch self {
        case .idle: return false
        case .choosingOptions(_, let closing), .exporting(_, _, let closing): return closing
        }
    }

    /// The render reported `progress`. A report that arrives after the render ended changes nothing.
    func reporting(_ progress: Double) -> StudioExportState {
        guard case .exporting(let kind, _, let closing) = self else { return self }
        return .exporting(kind, progress: progress, closingAfterward: closing)
    }

    /// The same state, with no close waiting for it.
    var notClosingAfterward: StudioExportState {
        switch self {
        case .idle: return .idle
        case .choosingOptions(let kind, _): return .choosingOptions(kind, closingAfterward: false)
        case .exporting(let kind, let progress, _): return .exporting(kind, progress: progress, closingAfterward: false)
        }
    }
}

/// Seeks that follow a dragged handle. A player drops a seek that is still running when another
/// arrives, so seeking at every pointer sample can leave the picture where it was for the whole
/// drag. Here one seek runs at a time and the newest target waits for it: the picture lags the
/// handle by one seek, never by a queue, and the last target is always shown.
struct StudioChaseSeek {
    private(set) var generation = 0
    private var isSeeking = false
    private var pending: Double?

    /// The time to seek to now, or nil when a seek is running and this target waits for it.
    mutating func request(_ time: Double) -> Double? {
        guard !isSeeking else {
            pending = time
            return nil
        }
        isSeeking = true
        return time
    }

    /// A seek issued under `generation` is over. The time to seek to next, or nil when none
    /// arrived meanwhile or the chase was reset since.
    mutating func finish(generation finished: Int) -> Double? {
        guard finished == generation, isSeeking else { return nil }
        guard let next = pending else {
            isSeeking = false
            return nil
        }
        pending = nil
        return next
    }

    /// Ends the chase, so the seeks still running no longer ask for a next one.
    mutating func reset() {
        generation += 1
        isSeeking = false
        pending = nil
    }
}

/// What the player shows while a trim handle is dragged. The player holds only the frames the
/// clip keeps now, so a handle dragged outward keeps showing the clip's first or last frame
/// until the drag ends and the player is built again.
enum StudioTrimPreview {
    /// The project time to show for a handle at source time `edge`: the frame the clip would
    /// start on for the start handle, the last frame it would end on for the end handle. Never
    /// outside the clip, so a handle does not show its neighbour.
    static func projectTime(edge: Double, isStart: Bool, clip: StudioTimelineMap.Clip, frameDuration: Double) -> Double {
        let half = frameDuration / 2
        let time = clip.projectStart + clip.timeMap.sourceToOutput(edge)
        if isStart { return min(time, max(clip.projectStart, clip.projectEnd - half)) }
        return max(clip.projectStart, min(time, clip.projectEnd) - half)
    }

    /// How far from `time` a seek may land while dragging, in seconds. Landing on the exact frame
    /// decodes forward from a key frame each time. A frame or two toward the inside of the clip
    /// looks the same in motion and is found sooner. The exact frame is shown when the drag ends.
    static func dragTolerance(
        at time: Double, isStart: Bool, clip: StudioTimelineMap.Clip, frameDuration: Double
    ) -> (before: Double, after: Double) {
        let slack = 2 * frameDuration
        if isStart { return (0, min(slack, max(0, clip.projectEnd - time - frameDuration / 2))) }
        return (min(slack, max(0, time - clip.projectStart)), 0)
    }
}

/// Only live controls and preview handles follow intermediate values. Keep a single model so
/// a save or close during a gesture still sees the latest edit.
@MainActor
final class StudioEditorState: ObservableObject {
    @Published fileprivate(set) var model: StudioEditorModel?
    fileprivate(set) var trimDraft: StudioTrimDraft?

    init(model: StudioEditorModel? = nil) {
        self.model = model
    }

    func applyAnnotationSample(_ change: (inout StudioEditorModel) -> StudioAnnotationEditResult) -> Bool {
        guard var current = model, current.isGroupingEdits, change(&current).changed else { return false }
        model = current
        return true
    }

    func applyAudioClipGainSample(_ id: String, volume: Double) throws -> Bool {
        guard var current = model, try current.applyAudioClipGainSample(id, volume: volume) else { return false }
        model = current
        return true
    }

    // Only the trim bar draws this draft. Publishing the model here would refresh every inspector.
    func applyTrimSample(isStart: Bool, to time: Double) -> Bool {
        guard let model, model.isGroupingEdits else { return false }
        let timing = model.trimTiming(isStart: isStart, to: time)
        if timing == nil, trimDraft != nil { return false }
        let edits = timing ?? model.project.edits
        let draft = StudioTrimDraft(
            clipID: model.selectedClip?.id, isStart: isStart,
            start: edits.trimStart, end: edits.trimEnd ?? model.sourceDuration
        )
        guard draft != trimDraft else { return false }
        trimDraft = draft
        return true
    }
}

enum StudioCaptionInput: Hashable {
    case selectedRecording, finishedVideo
}

/// The recording projection and the whole cut have different clocks and different replacement
/// targets. Keep the exact target, not the project's modification date: a title edit is harmless.
struct StudioCaptionJob {
    let id = UUID()
    let input: StudioCaptionInput
    let project: StudioProject
    let reviewedMix: String?
    let externalRecording: StudioVideoSourceIdentity?
    private let clipID: String?

    init(editor: StudioEditorModel, input: StudioCaptionInput, store: StudioProjectStore) throws {
        self.input = input
        clipID = editor.selectedClip?.id
        switch input {
        case .selectedRecording:
            project = editor.project
            reviewedMix = nil
        case .finishedVideo:
            project = editor.manifest
            reviewedMix = try StudioFinishedCaptionTrack.fingerprint(editor.manifest)
        }
        // A referenced v1 video can be replaced at the same path without changing the edit list.
        externalRecording = input == .finishedVideo && project.schemaVersion == 1 && project.sources.screen.external
            ? try store.videoSourceIdentity(at: store.paths(for: project).screenURL) : nil
    }

    func isCurrent(in editor: StudioEditorModel, store: StudioProjectStore) -> Bool {
        guard project.id == editor.manifest.id else { return false }
        switch input {
        case .selectedRecording:
            return !editor.usesFinishedCaptions && editor.selectedClip?.id == clipID
                && editor.project.sources == project.sources && editor.project.captions == project.captions
        case .finishedVideo:
            guard editor.manifest.schemaVersion == project.schemaVersion else { return false }
            if let externalRecording {
                guard editor.manifest.sources.screen == project.sources.screen,
                      (try? store.videoSourceIdentity(at: store.paths(for: editor.manifest).screenURL)) == externalRecording
                else { return false }
            }
            return editor.manifest.timeline?.finishedCaptions == project.timeline?.finishedCaptions
                && (try? StudioFinishedCaptionTrack.fingerprint(editor.manifest)) == reviewedMix
        }
    }
}

/// Review edits live here, never in the project or its undo history. The comparison includes the
/// old finished text even when that track is stale or the user has switched back to clip captions.
@MainActor
final class StudioFinishedCaptionDraft: ObservableObject {
    let job: StudioCaptionJob
    let language: String?
    let cues: [StudioCaptionCue]
    let previous: [StudioCaptionCue]
    @Published private(set) var selection: Int
    @Published private var corrections: [Int: String] = [:]

    init?(job: StudioCaptionJob, proposal: StudioGeneratedCaptions, playhead: Double) {
        guard job.input == .finishedVideo, !proposal.cues.isEmpty else { return nil }
        self.job = job
        language = proposal.language
        let ordered = proposal.cues.inTimeOrder()
        cues = ordered
        previous = job.project.timeline?.finishedCaptions?.cues.inTimeOrder() ?? []
        selection = StudioCaptionEditing.position(at: playhead, in: ordered)
            ?? ordered.firstIndex(where: { $0.start > playhead }) ?? 0
    }

    var isReplacement: Bool { job.project.timeline?.finishedCaptions != nil }

    func select(_ index: Int) {
        guard cues.indices.contains(index) else { return }
        selection = index
    }

    func text(at index: Int) -> String {
        corrections[index] ?? cues[index].text
    }

    func setText(_ text: String, at index: Int) {
        guard cues.indices.contains(index) else { return }
        corrections[index] = text
    }

    var editedCues: [StudioCaptionCue] {
        var result = cues
        for (index, text) in corrections {
            let cleaned = StudioCaptionResolver.cleanText(text)
            if cleaned != StudioCaptionResolver.cleanText(cues[index].text) {
                result[index].text = cleaned
                result[index].words = []
            }
        }
        return result
    }

    static func read(_ text: String, duration: Double) -> StudioCaptionFiles.Contents {
        // An identity map clamps the file to the picture without undoing any clip's cuts or rates.
        StudioCaptionFiles.read(text, timing: .editedVideo,
                                timeMap: StudioTimeMap(sourceDuration: duration, edits: StudioEdits()))
    }
}

/// Drives one Studio editor window: the project being edited, the live preview, autosave, and export.
///
/// Inspectors use `playhead` in selected-source time. A v2 player seeks in assembled project time.
@MainActor
final class StudioViewModel: ObservableObject {
    enum LoadState: Equatable {
        case loading
        case ready
        case unavailable(String)
    }

    static let previewLongSide = 1600.0
    static let posterLongSide = 640.0

    let projectID: String

    @Published private(set) var state: LoadState = .loading
    let editorState = StudioEditorState()
    private(set) var editor: StudioEditorModel? {
        get { editorState.model }
        set {
            objectWillChange.send()
            editorState.model = newValue
        }
    }
    @Published private(set) var player: AVPlayer?
    @Published private(set) var playhead: Double = 0 {
        didSet { followPlayheadIntoScene() }
    }
    @Published private(set) var isPlaying = false {
        didSet { if isPlaying != oldValue { syncUnfadedAnnotation() } }
    }
    @Published private(set) var narrationPlayer: AVPlayer?
    @Published private(set) var narrationCountdown: Int?
    @Published private(set) var narrationLevel = 0.0
    @Published private(set) var narrationElapsed = 0.0
    @Published private(set) var selectedNarrationID: String?
    @Published private(set) var selectedSilenceIndex: Int?
    @Published private(set) var narrationPeaks: [String: [Float]] = [:]
    @Published private(set) var originalAudioPeaks: StudioSourceAudioPeaks?
    private(set) var originalAudioPeaksSourceID = ""
    private var originalAudioCache: [(key: String, peaks: StudioSourceAudioPeaks)] = []
    private(set) var narrationInput = ""
    private var finishNarration = false
    private var retryNarrationRequested = false
    /// The one owner of the window's export, from the Export or Export Audio popover to the end of
    /// the render.
    @Published private(set) var exportState = StudioExportState.idle
    var isExporting: Bool { exportState.exporting != nil }
    var exportProgress: Double { exportState.progress }

    /// Whether the Export popover is showing, asking for the resolution and quality.
    var isChoosingExportOptions: Bool { exportState.choosingOptions == .video }
    /// Whether the Export Audio popover is showing, asking for the format and quality.
    var isChoosingAudioExportOptions: Bool { exportState.choosingOptions == .audio }
    /// Whether the export running is of the sound alone.
    var isExportingAudio: Bool { exportState.exporting == .audio }
    /// Whether the frame at the playhead is being drawn for Annotate, Copy or Save Frame.
    @Published private(set) var isPreparingFrame = false
    /// Whether part of the video is being made into a GIF for the GIF editor.
    @Published private(set) var isPreparingGif = false
    private var frameTask: Task<Void, Never>?
    private var gifTask: Task<Void, Never>?
    private var gifRequestID: UUID?
    /// GIF editors opened from this window, which bring it back when they close.
    private var openGifRequests: Set<UUID> = []
    /// Confirms Copy Frame and Save Frame as Image over the preview.
    let frameCopyFeedback = CopyFeedback()
    /// The frame open in the screenshot editor from Annotate This Frame.
    let frameAnnotation = FrameAnnotationHandoff()
    /// The zoom the inspector shows, as its place in the project's zooms, or nil. It stays on its
    /// zoom while edits, undo, and redo change the list around it.
    @Published private(set) var selectedZoomIndex: Int?

    /// The cut the inspector shows, as its place in the project's cuts, or nil. A zoom, a cut, or
    /// a speed change is selected, never two of them: selecting one lets go of the others.
    @Published private(set) var selectedCutIndex: Int?

    /// The speed change the inspector shows, as its place in the project's speed changes, or nil.
    @Published private(set) var selectedSpeedIndex: Int?

    /// The annotation the inspector shows, as its place in the project's annotations, or nil.
    @Published private(set) var selectedAnnotationIndex: Int? {
        didSet { if selectedAnnotationIndex != oldValue { syncUnfadedAnnotation() } }
    }
    @Published private(set) var annotationClipboardChangeCount = NSPasteboard.general.changeCount
    @Published private(set) var annotationClipboardNotice: String?
    /// Flips the inspector's Copy button after an annotation copy from the button, menu or ⌘C.
    let annotationCopyFeedback = CopyFeedback()

    /// The inspector panel on show. Taking hold of a zoom, a cut, a speed change, a scene, or the
    /// camera shows the panel that edits it.
    @Published private(set) var inspectorPanel: StudioInspectorPanel = .background
    @Published private(set) var isBrowsingBackgroundImages = false

    // A narrow window folds one pane without forgetting the user's choices for a wider one.
    @Published private(set) var wantsInspector = true
    @Published private var wantsPlan = true
    @Published private var prefersPlan = true
    @Published private var narrowPanes = false
    @Published private(set) var showBothPanes = false
    private var previewPressed = false
    private var revealAfterPress = false

    var offersBothPanes: Bool { narrowPanes && isPlanned && !isPlanOnly }
    private var sharesPaneSpace: Bool { offersBothPanes && !showBothPanes && wantsPlan && wantsInspector }
    var isInspectorExpanded: Bool { wantsInspector && !(sharesPaneSpace && prefersPlan) }
    var inspectorToggleLabel: String { isInspectorExpanded ? L10n.text("ProjectUIHideControls") : L10n.text("ProjectUIShowControls") }

    var isPlanSidebarVisible: Bool {
        get { isPlanned && wantsPlan && !(sharesPaneSpace && !prefersPlan) }
        set {
            guard isPlanned else { return }
            commitCaptionText()
            wantsPlan = newValue
            prefersPlan = newValue
            if !newValue { showBothPanes = false }
        }
    }

    func setNarrowPanes(_ narrow: Bool, focusInPlan: Bool? = nil) {
        guard narrowPanes != narrow else { return }
        narrowPanes = narrow
        if sharesPaneSpace, let focusInPlan { prefersPlan = focusInPlan }
    }

    func setShowBothPanes(_ both: Bool) {
        commitCaptionText()
        showBothPanes = both
        if both {
            wantsPlan = true
            wantsInspector = true
        }
    }

    func toggleInspector() {
        commitCaptionText()
        wantsInspector = !isInspectorExpanded
        prefersPlan = !wantsInspector
        if !wantsInspector { showBothPanes = false }
    }

    private func revealInspector() {
        guard !wantsInspector || (isPlanned && prefersPlan) else { return }
        if previewPressed {
            revealAfterPress = true
            return
        }
        if offersBothPanes && !showBothPanes { commitSegmentText() }
        if !wantsInspector { wantsInspector = true }
        if isPlanned { prefersPlan = false }
    }

    // Switching panes under the pointer would move the canvas partway through the drag.
    func setPreviewPressed(_ pressed: Bool) {
        previewPressed = pressed
        if !pressed && revealAfterPress {
            revealAfterPress = false
            revealInspector()
        }
    }

    /// Whether the timeline is shown under the preview. Kept per editor, never saved with the project.
    @Published private(set) var isTimelineExpanded = true

    let timelineZoomRequests = PassthroughSubject<Double, Never>()
    var canNavigateTimeline: Bool { isTimelineExpanded && isEditable && !isPlanOnly && !isInGesture }
    var timelinePosition: StudioTimelinePositionState {
        StudioTimelinePositionState(clip: selectedClipID, duration: editor?.sourceDuration ?? 0,
                                    projectDuration: narration.isEmpty ? 0 : videoDuration,
                                    playhead: playhead, projectPlayhead: projectPlayhead, playing: isPlaying)
    }

    var timelineToggleLabel: String { isTimelineExpanded ? L10n.text("ProjectUICollapseTimeline") : L10n.text("ProjectUIExpandTimeline") }
    var timelineMenuTitle: String { isTimelineExpanded ? L10n.text("ProjectUIHideTimeline") : L10n.text("ProjectUIShowTimeline") }

    func toggleTimeline() {
        commitCaptionText()
        isTimelineExpanded.toggle()
    }

    /// The cue whose text the Captions panel shows, as its place in `editingCaptions.cues`. Apart
    /// from the timeline's selection: captions have no lane.
    @Published private(set) var selectedCaptionIndex: Int?

    @Published private(set) var captionJob: StudioCaptionJob?
    @Published private(set) var finishedCaptionDraft: StudioFinishedCaptionDraft?
    var isGeneratingCaptions: Bool { captionJob != nil }
    private var captionReplay: Range<Double>?

    /// Every highlight of the project, project highlights first, in finished-video time.
    @Published private(set) var highlightItems: [StudioHighlightItem] = []
    @Published private var showsHighlights = false
    var isHighlightLaneShown: Bool { isTimelineExpanded && !isPlanOnly && showsHighlights }
    var highlightLaneToggleHelp: String { isHighlightLaneShown ? L10n.text("StudioHideHighlights") : L10n.text("StudioShowHighlights") }

    func setHighlightLaneShown(_ shown: Bool) {
        if showsHighlights != shown { showsHighlights = shown }
        if shown, !isTimelineExpanded { toggleTimeline() }
    }

    /// The highlight the Highlights lane and the highlight bar show as selected.
    @Published private(set) var selectedHighlightKey: StudioHighlightKey?
    /// The selected highlight playing in the main transport, until it ends or is stopped.
    @Published private(set) var highlightPlayback: StudioHighlightPlayback?
    /// Asks the highlight bar to put the cursor in the selected highlight's name.
    @Published private(set) var highlightRenameRequest = 0
    /// While a highlight edge is dragged, the preview follows it one seek at a time.
    private var highlightChase = StudioChaseSeek()

    /// Whether generating was asked to stop and has not yet. Speech recognition stops between
    /// stretches of work, so this can last for seconds.
    @Published private(set) var isStoppingCaptionGeneration = false

    @Published private(set) var captionGenerationProgress = StudioCaptionProgress(stage: .readingSound)

    /// What the Captions panel says about the last thing done to the captions, or nil.
    @Published private(set) var captionNotice: StudioCaptionNotice?

    /// Takes a notice away when it has been on show long enough. A notice that asks for something
    /// to be done stays until it is closed.
    private var captionNoticeTimer: Task<Void, Never>?

    /// The language captions were last asked for in, to name it when no speech was found.
    private var captionLanguageAsked: String?

    /// What is typed for the selected cue, until the box is left. So typing is one undo step.
    private var pendingCaptionText: String?

    /// The size the preview is drawn at. It follows the project, except during a drag, when a new
    /// size waits for the drag to end so the player is not rebuilt for every step of it.
    @Published private(set) var previewSize = CGSize.zero

    /// Whether a project that cannot be shown still has its screen recording, to be saved as a
    /// video of its own. False unless the state is `unavailable`.
    @Published private(set) var canSaveScreenRecording = false

    /// True while the screen recording is being copied.
    @Published private(set) var isSavingScreenRecording = false

    /// What came of saving the screen recording: the name it got, or why it was not saved.
    @Published private(set) var screenRecordingStatus: String?

    /// What the window is waiting for while the project is copied to a folder, or nil. Nothing
    /// is edited meanwhile.
    @Published private(set) var busyMessage: String?
    @Published var assemblyError: String?

    /// Says where a take just recorded with Record Another Segment was also kept, for a while.
    @Published private(set) var takeNotice: StudioTakeNotice?
    private var takeNoticeTask: Task<Void, Never>?
    private var recordedTake: StudioProject?

    /// The segment last chosen in the plan, while the timeline's selection is what it was then.
    @Published private var focusedSegmentID: String?
    private var focusedWithClipID: String?
    /// What is typed into a segment's details, until the box is left. So typing is one undo step.
    private var pendingSegmentDetails: (id: String, details: StudioSegmentDetails)?
    private var isStartingPlayback = false
    /// The other projects in the store, the one opened last first, for Open Recent.
    @Published private(set) var recentProjects: [StudioProjectSummary] = []

    static let recentProjectLimit = 8

    /// Set by the window. Called to close it once an export started from the close prompt is done.
    var requestClose: (() -> Void)?

    /// Set by the window. Brings it back to the front when an editor opened from it closes.
    var presentWindow: (() -> Void)?

    /// Set by the window. Whether it is in front of someone, so that what they would otherwise
    /// miss can be sent as a notification instead.
    var isWindowInFront: (() -> Bool)?

    private let store: StudioProjectStore
    @Published private var events = StudioEvents()
    private var sourceEventsTask: Task<Void, Never>?
    private(set) var timelineMap: StudioTimelineMap?
    private(set) var markedMoments: [StudioTimelineMap.Moment] = []
    private(set) var minimumTimelineDetailHeight: CGFloat?
    private var diskState: StudioEditableState?
    private var assemblyTask: Task<Void, Never>?
    private var paths: StudioProjectPaths?
    private var pendingPlaybackPaths: StudioProjectPaths?
    private var playback: StudioPlayback?
    private(set) var isInGesture = false
    private var gestureChanged = false
    private var narrationCleanupGestureChanged = false
    private var audioClipGainGestureChanged = false
    private var gesturePreviewTask: Task<Void, Never>?
    private var trimChase = StudioChaseSeek()
    private var needsPreviewRefresh = false
    private var isRefreshingPreview = false
    private var timeObserver: Any?
    private var rateObservation: NSKeyValueObservation?
    private var saveTask: Task<Void, Never>?
    private var previewTask: Task<Void, Never>?
    private var exportTask: Task<Void, Never>?
    private var hasUnsavedEdits = false
    private var deletesOnClose = false
    private var isTornDown = false
    private var destinationScope: URL?
    private var isChoosingDestination = false
    /// What the project folder was last given, in this window: when it opened or was last saved.
    /// Closing asks about changes since then, and Don't Save puts it back.
    private var projectSaveBaseline: StudioEditableState?

    private func savedProjectFile() throws -> URL? {
        guard let record = try store.savedDestination(id: projectID) else { return nil }
        #if APPSTORE
        var destination = record
        guard let bookmark = destination.bookmark else {
            throw NSError(domain: "TinyClipsStudioSave", code: 2, userInfo: [
                NSLocalizedDescriptionKey: L10n.text("ProjectUIRenewFolder")
            ])
        }
        var stale = false
        let folder = try URL(resolvingBookmarkData: bookmark, options: [.withSecurityScope],
                             relativeTo: nil, bookmarkDataIsStale: &stale)
        if destinationScope != folder {
            guard folder.startAccessingSecurityScopedResource() else {
                throw NSError(domain: "TinyClipsStudioSave", code: 3, userInfo: [
                    NSLocalizedDescriptionKey: L10n.text("ProjectUIAccessFolder")
                ])
            }
            destinationScope?.stopAccessingSecurityScopedResource()
            destinationScope = folder
        }
        destination.file = folder.appendingPathComponent(destination.file.lastPathComponent)
        if stale {
            try store.rememberDestination(id: projectID, file: destination.file,
                bookmark: folder.bookmarkData(options: [.withSecurityScope], includingResourceValuesForKeys: nil, relativeTo: nil))
        }
        return destination.file
        #else
        return record.file
        #endif
    }

    /// Where playback was last sent to get over a cut. Playback only goes forward, so it comes to
    /// the same cut again only after Play has been pressed, which forgets this.
    private var cutSkipTarget: Double?

    /// The rate the player was last asked to play at. It is compared with this and not with what
    /// the player says, which need not be the number it was given.
    private var requestedRate: Float = 1

    /// When the playhead was last moved by the playing player, on the system's clock.
    private var lastPlayheadMove: TimeInterval = 0

    private let captionGenerator: StudioCaptionGenerating
    private var captionGenerationTask: Task<Void, Never>?
    private var captionResultAfterGesture: (job: StudioCaptionJob, result: StudioGeneratedCaptions)?

    init(
        projectID: String,
        store: StudioProjectStore = .shared,
        captionGenerator: StudioCaptionGenerating = StudioAppleSpeechCaptionGenerator()
    ) {
        self.projectID = projectID
        self.store = store
        self.captionGenerator = captionGenerator
    }

    // MARK: - Derived State

    var project: StudioProject? { editor?.project }
    var manifest: StudioProject? { editor?.manifest }
    var projectPlayhead: Double {
        if let id = editor?.selectedClip?.id, let time = timelineMap?.projectTime(clipID: id, sourceTime: playhead) {
            return time
        }
        return editor?.outputTime(forSourceTime: playhead) ?? 0
    }

    /// Where the guide of an edge dragged to a time on one clock of the timeline is drawn on both.
    func dragGuide(at time: Double, onProjectClock: Bool) -> StudioDragGuide? {
        let clipID = editor?.selectedClip?.id
        let recording = editor?.timeMap
        return onProjectClock
            ? StudioDragGuide.at(projectTime: time, timeline: timelineMap, clipID: clipID, recording: recording)
            : StudioDragGuide.at(sourceTime: time, timeline: timelineMap, clipID: clipID, recording: recording)
    }
    func automationProjectSnapshot() -> StudioProject? {
        guard isEditable else { return nil }
        return manifest
    }

    func timelineImportSnapshot() -> StudioProject? {
        guard isEditable, let source = manifest else { return nil }
        guard let text = pendingCaptionText, let index = selectedCaptionIndex,
              StudioTimelineEditing.singleRecording(from: source) != nil else {
            return source
        }

        var snapshot = StudioEditorModel(project: source)
        snapshot.setCaptionText(at: index, to: text)
        return snapshot.manifest
    }

    @discardableResult
    func applyAutomationProject(_ updated: StudioProject, expectedModifiedAt: Date) -> Bool {
        guard isEditable, !isInGesture else { return false }
        // What is being typed goes into the project first, so an agent's edit cannot drop it. When
        // that changes the project, the agent's edit was made without it and is refused as a
        // conflict: the agent reads the project again.
        let typed = editor?.editableState
        commitCaptionText()
        guard editor?.editableState == typed, manifest?.modifiedAt == expectedModifiedAt else { return false }
        do {
            try commitAssembly(updated, selecting: editor?.selectedClip?.id)
            return true
        } catch {
            return false
        }
    }

    func prepareAutomationExport() -> (StudioProject, StudioEvents)? {
        commitCaptionText()
        guard isEditable, saveNow(), let project = manifest else { return nil }
        return (project, events)
    }

    func prepareAutomationProjectSave() -> Bool {
        guard canSaveProjectFolder, !isInGesture else { return false }
        commitCaptionText()
        return saveNow()
    }

    var isReady: Bool { state == .ready }
    var isEditable: Bool { state == .ready && !isExporting && busyMessage == nil }
    var isBusy: Bool { busyMessage != nil }

    /// Whether the project can be saved as a folder now.
    var canSaveProjectFolder: Bool { isEditable && !isGeneratingCaptions && editor != nil }
    var projectFolderHelp: String {
        editor?.project.sources.screen.external == true
            ? L10n.text("StudioSaveExternalHelp")
            : L10n.text("StudioSaveHelp")
    }

    /// Whether the project can be deleted now. One that cannot be shown can be: that is the
    /// project there is least reason to keep.
    var canDeleteProject: Bool { state != .loading && !isBusy }
    var canUndo: Bool { isEditable && (editor?.canUndo ?? false) }
    var canRedo: Bool { isEditable && (editor?.canRedo ?? false) }
    var canExport: Bool { canAssemble && !isPlanOnly && videoDuration > 0 }
    var exportHelp: String {
        isPlanOnly
            ? L10n.text("StudioPlanOnlyHelp")
            : L10n.text("StudioExportHelp")
    }
    /// Whether an export would have anything to hear.
    var hasSoundToExport: Bool { manifest.map(StudioAudioExportPresets.hasSound) ?? false }
    var canExportAudio: Bool { canExport && hasSoundToExport }
    var exportAudioHelp: String {
        if isPlanOnly { return L10n.text("StudioPlanOnlyHelp") }
        if manifest != nil, !hasSoundToExport { return L10n.text("StudioNoSound") }
        if isInGesture { return L10n.text("StudioFinishEdit") }
        return L10n.text("StudioExportAudioHelp")
    }
    var hasCamera: Bool { editor?.hasCamera ?? false }

    /// A plan with nothing recorded on its timeline yet: no preview, no export, no poster.
    var isPlanOnly: Bool { editor?.isPlanOnly ?? false }
    var isPlanned: Bool { editor?.isPlanned ?? false }

    private var projectName: String { project?.name.trimmingCharacters(in: .whitespacesAndNewlines) ?? "" }
    // Suggested filenames and template names must not depend on the interface language.
    var clipName: String { projectName.isEmpty ? "Untitled Recording" : projectName }
    var clipDisplayName: String { projectName.isEmpty ? L10n.text("MenuUntitledRecording") : projectName }

    /// The canvas the preview shows, in pixels. This is the size the player was last built for, so
    /// what is laid out over the preview matches what is drawn in it.
    var previewRenderSize: CGSize {
        if previewSize.width > 0, previewSize.height > 0 {
            return previewSize
        }
        guard let project = manifest else { return CGSize(width: 1280, height: 720) }
        return Self.renderSize(for: project, longSide: Self.previewLongSide)
    }

    /// The size the next export comes to at `resolution`.
    func exportRenderSize(for resolution: StudioExportResolution) -> CGSize {
        guard let project = manifest else { return CGSize(width: 1920, height: 1080) }
        let size = StudioExportPresets.size(project: project, resolution: resolution)
        return CGSize(width: size.width, height: size.height)
    }

    var timeText: String {
        guard let editor else { return "0:00.0 / 0:00.0" }
        let position = StudioEditorModel.formattedTime(projectPlayhead)
        return "\(position) / \(StudioEditorModel.formattedTime(timelineMap?.duration ?? editor.outputDuration))"
    }

    var zooms: [StudioZoom] { project?.zooms ?? [] }

    var selectedZoom: StudioZoom? {
        guard let index = selectedZoomIndex, zooms.indices.contains(index) else { return nil }
        return zooms[index]
    }

    /// Whether the recording has clicks to suggest zooms from. A recording of a window has none.
    var hasClicks: Bool { !events.clicks.isEmpty }

    /// Whether the recording has pointer positions for a zoom to follow. A recording of a window has none.
    var hasPointerPositions: Bool { !events.cursor.isEmpty }

    /// Whether adding a zoom at the playhead has a zoom to answer with: one fits there, or one is
    /// already there to select.
    var canAddZoomAtPlayhead: Bool { isEditable && (editor?.canAddZoom(at: playhead) ?? false) }

    var canSuggestZooms: Bool { isEditable && hasClicks }

    var hasSuggestedZooms: Bool { (editor?.suggestedZoomCount ?? 0) > 0 }

    /// The camera bubble on a canvas of `canvasSize`, when the bubble layout is showing.
    func bubbleRect(canvasSize: CGSize) -> StudioRect? {
        guard let editor, editor.effectiveLayout == .bubble else { return nil }
        return editor.bubbleRect(canvasSize: canvasSize)
    }

    // MARK: - Loading

    enum ClipInput {
        case file, library, recording
        /// A camera-only recording of a plan segment, landed as a plain video.
        case cameraTake
        case dropped([URL])

        var isRecording: Bool { if case .recording = self { true } else { false } }
        var isCameraTake: Bool { if case .cameraTake = self { true } else { false } }
    }

    var canAssemble: Bool { isEditable && !isInGesture && !isGeneratingCaptions }
    var selectedClipID: String? { editor?.selectedClip?.id }
    var isFlatTimelineClip: Bool {
        guard let sourceID = editor?.selectedClip?.sourceId else { return false }
        return manifest?.mediaSources?.first(where: { $0.id == sourceID })?.kind == .flatVideo
    }
    var canSplitTimelineClip: Bool {
        guard canAssemble, let model = editor else { return false }
        let map = model.timeMap
        let offset = map.sourceToOutput(playhead)
        return offset > 0 && offset < map.outputDuration && !map.segments.isEmpty &&
            map.segments.contains { playhead >= $0.start && playhead <= $0.end }
    }
    var canCancelAssembly: Bool { assemblyTask != nil }
    func cancelAssembly() { assemblyTask?.cancel() }

    func selectTimelineClip(_ id: String) {
        guard canAssemble, let clip = timelineMap?.clips.first(where: { $0.id == id }) else { return }
        commitCaptionText()
        pause()
        seekProject(to: clip.projectStart)
    }

    func scrubProject(to seconds: Double) {
        guard isEditable else { return }
        commitCaptionText()
        pause()
        seekProject(to: seconds)
    }

    func jumpToMoment(_ moment: StudioTimelineMap.Moment) {
        guard isEditable, !isInGesture, let index = markedMoments.firstIndex(of: moment) else { return }
        commitCaptionText()
        pause()
        seekProject(to: moment.projectTime, preferring: moment.clipID)
        announce(L10n.format("ProjectUIMoment", index + 1, markedMoments.count, VideoTrimRange.formatTime(moment.projectTime)))
    }

    /// Takes every mark out of the project, from every recording on the timeline, as one undo
    /// step, and says how many there were. Zero, with nothing changed, when there were none.
    @discardableResult
    func clearMarkedMoments() -> Int {
        guard isEditable, !isInGesture, let cleared = editor?.markCount, cleared > 0 else { return 0 }
        commitCaptionText()
        edit { _ = $0.clearMarks() }
        guard editor?.markCount == 0 else { return 0 }
        announce(L10n.count("ProjectUIClearedMarks", cleared))
        return cleared
    }

    private func seekProject(to seconds: Double, preferring clipID: String? = nil) {
        // Before a v1 project has been converted, its player still runs in source time.
        guard let timelineMap else {
            if let editor { seek(to: editor.sourceTime(forOutputTime: seconds)) }
            return
        }
        let time = min(max(0, seconds), timelineMap.duration)
        showProjectPosition(time, preferring: clipID)
        player?.seek(to: CMTime(seconds: time, preferredTimescale: 48_000), toleranceBefore: .zero, toleranceAfter: .zero)
    }

    private func showProjectPosition(_ time: Double, preferring clipID: String? = nil) {
        guard let position = timelineMap?.sourcePosition(atProjectTime: time, preferring: clipID) else { return }
        if selectedClipID != position.clipID {
            if !usesFinishedCaptions, pendingCaptionText != nil { commitCaptionText() }
            editor?.selectClip(id: position.clipID)
            clearClipSelection(keepingFinishedCue: usesFinishedCaptions)
            loadSelectedEvents()
        }
        playhead = position.sourceTime
    }

    private func clearClipSelection(keepingFinishedCue: Bool = false) {
        selectedSilenceIndex = nil
        selectedZoomIndex = nil
        selectedCutIndex = nil
        selectedSpeedIndex = nil
        selectedAnnotationIndex = nil
        if !keepingFinishedCue {
            selectedCaptionIndex = nil
            pendingCaptionText = nil
        }
        if !StudioInspectorPanel.available(hasCamera: hasCamera).contains(inspectorPanel) { inspectorPanel = .background }
    }

    private func loadSelectedEvents() {
        sourceEventsTask?.cancel()
        events = StudioEvents()
        guard let project else { return }
        do {
            let path = try store.paths(for: project).eventsURL
            guard project.sources.events != nil || (timelineMap == nil && FileManager.default.fileExists(atPath: path.path))
            else { return }
            sourceEventsTask = Task {
                do {
                    let loaded = try await Task.detached(priority: .userInitiated) {
                        try StudioJSON.makeDecoder().decode(StudioEvents.self, from: Data(contentsOf: path))
                    }.value
                    if !Task.isCancelled { events = loaded }
                } catch {
                    if !Task.isCancelled { SaveService.shared.showError(L10n.format("ProjectUIReadEvents", error.studioDisplayMessage)) }
                }
            }
        } catch {
            SaveService.shared.showError(error.studioDisplayMessage)
        }
    }

    /// `nil` appends. An explicit time is on the output timeline, including cuts and speed edits.
    /// With a segment, what is added lands as that segment's new take, wherever the segment's run is.
    @discardableResult
    func addClip(_ input: ClipInput, at time: Double?, segmentID: String? = nil) -> Task<Void, Never>? {
        runAssembly(message: segmentID == nil ? L10n.text("ProjectUIAddingClip") : L10n.text("ProjectUIAddingTake")) { [self] destination in
            if let segmentID, destination.plan?.segments.contains(where: { $0.id == segmentID }) != true {
                throw StudioProjectError.invalidProject(L10n.text("ProjectUISegmentMissing"))
            }
            let urls: [URL]
            let recording: StudioProject?
            // The camera take's file is only a hand-off: the import copies it into the project.
            var cameraTakeFile: URL?
            defer { if let cameraTakeFile { try? FileManager.default.removeItem(at: cameraTakeFile) } }
            switch input {
            case .file:
                let panel = NSOpenPanel()
                panel.title = L10n.text("ProjectUIAddVideoTimeline")
                panel.prompt = L10n.text("ProjectUIAddVideo")
                panel.allowedContentTypes = [.mpeg4Movie, .quickTimeMovie]
                panel.allowsMultipleSelection = true
                guard panel.runModal() == .OK else { return nil }
                (urls, recording) = (panel.urls, nil)
            case .dropped(let selected):
                (urls, recording) = (selected, nil)
            case .library:
                guard let selected = try await StudioWindowRegistry.shared.chooseLibraryVideo(forProjectID: projectID) else { return nil }
                (urls, recording) = ([selected.url], selected.recording)
            case .recording:
                let request = segmentID.flatMap { id -> StudioSegmentRecordingRequest? in
                    guard let segments = destination.plan?.segments,
                          let index = segments.firstIndex(where: { $0.id == id }) else { return nil }
                    return StudioSegmentRecordingRequest(segment: segments[index], number: index + 1, count: segments.count)
                }
                guard let take = try await StudioWindowRegistry.shared.recordSegment(
                    forProjectID: projectID, segment: request) else {
                    if let request {
                        announceRecordingCancelled(request)
                    }
                    return nil
                }
                (urls, recording) = ([try store.paths(for: take).screenURL], take)
                recordedTake = take
            case .cameraTake:
                guard let segmentID, let segments = destination.plan?.segments,
                      let index = segments.firstIndex(where: { $0.id == segmentID }) else { return nil }
                let request = StudioSegmentRecordingRequest(segment: segments[index], number: index + 1, count: segments.count)
                guard let file = try await StudioWindowRegistry.shared.recordCameraSegment(
                    forProjectID: projectID, segment: request) else {
                    announceRecordingCancelled(request)
                    return nil
                }
                cameraTakeFile = file
                (urls, recording) = ([file], nil)
            }
            var updated = destination
            var staged: [StudioPreparedTimelineBase] = []
            var firstID: String?
            var nextIndex: Int?
            var planned: [StudioTimelineClip] = []
            var firstSource: StudioMediaSource?
            for url in urls {
                try Task.checkCancellation()
                let scoped = url.startAccessingSecurityScopedResource()
                defer { if scoped { url.stopAccessingSecurityScopedResource() } }
                let prepared = try await store.prepareTimelineImport(destination: updated, videoURL: url, recording: recording,
                                                                     isRecordedTake: input.isRecording)
                staged.append(prepared)
                updated = prepared.base
                guard let lane = updated.timeline, var sources = updated.mediaSources else {
                    throw StudioProjectError.invalidProject(L10n.text("ProjectUINoClipLane"))
                }
                sources.append(prepared.source)
                updated.mediaSources = sources
                if updated.plan != nil {
                    // A plan places everything at once, so its runs stay whole.
                    planned.append(prepared.clip)
                    firstSource = firstSource ?? prepared.source
                } else if let nextIndex {
                    updated.timeline = StudioTimelineEditing.insert(prepared.clip, at: nextIndex, into: lane)
                } else if let time {
                    updated.timeline = try StudioTimelineEditing.insert(prepared.clip, atProjectTime: time, in: lane, sources: sources)
                } else {
                    updated.timeline = StudioTimelineEditing.append(prepared.clip, to: lane)
                }
                if let index = updated.timeline?.clips.firstIndex(where: { $0.id == prepared.clip.id }) { nextIndex = index + 1 }
                firstID = firstID ?? prepared.clip.id
            }
            guard var selection = firstID else { return nil }
            if updated.plan != nil {
                if let segmentID {
                    updated = try StudioPlanEditing.landTake(
                        updated, segmentID: segmentID, clips: planned,
                        // A camera take is a plain video file, but it was recorded for this segment.
                        origin: input.isCameraTake ? .recorded : StudioPlanEditing.originOf(firstSource),
                        createdAt: Date()).project
                    selection = StudioPlanEditing.firstRunClipID(updated, segmentID: segmentID) ?? selection
                } else {
                    let index = try time.map { try StudioPlanEditing.insertionIndex(atProjectTime: $0, in: updated) }
                        ?? (updated.timeline?.clips.count ?? 0)
                    updated = try StudioPlanEditing.placeImports(updated, imported: planned, at: index, createdAt: Date())
                }
                updated = StudioPlanEditing.anchoringRootSources(updated, basis: destination)
            }
            return (updated, selection, staged)
        }
    }

    func splitTimelineClip() {
        guard canSplitTimelineClip else { return }
        let id = selectedClipID
        let time = playhead
        runAssembly(message: L10n.text("ProjectUISplittingClip")) { [self] destination in
            let prepared = try await store.prepareTimelineBase(destination: destination)
            var updated = prepared.base
            guard let lane = updated.timeline, let id = id ?? lane.clips.first?.id,
                  let index = lane.clips.firstIndex(where: { $0.id == id }),
                  let split = StudioTimelineEditing.splitClip(id: id, at: time, in: lane) else {
                throw StudioProjectError.invalidProject(L10n.text("ProjectUIMovePlayhead"))
            }
            updated.timeline = split
            return (updated, split.clips[index + 1].id, [prepared])
        }
    }

    @discardableResult
    private func runAssembly(
        message: String,
        didCommit: (() -> Void)? = nil,
        didFail: (() -> Void)? = nil,
        prepare: @escaping (StudioProject) async throws ->
                             (StudioProject, String, [StudioPreparedTimelineBase])?) -> Task<Void, Never>? {
        guard canAssemble else { return nil }
        commitCaptionText()
        guard let destination = manifest else { return nil }
        pause()
        assemblyError = nil
        busyMessage = message
        assemblyTask = Task {
            defer { busyMessage = nil; assemblyTask = nil; recordedTake = nil }
            do {
                guard let (updated, selection, prepared) = try await prepare(destination) else { return }
                try Task.checkCancellation()
                guard !isTornDown, let editor, editor.editableState == StudioEditableState(project: destination) else {
                    throw StudioProjectError.invalidProject(L10n.text("ProjectUIRetryClip"))
                }
                try commitAssembly(updated, selecting: selection)
                prepared.forEach { $0.finalize() }
                didCommit?()
                if let take = recordedTake { showTakeNotice(for: take) }
            } catch is CancellationError {
                didFail?()
                return
            } catch {
                assemblyError = error.studioDisplayMessage
                didFail?()
            }
        }
        return assemblyTask
    }

    private func showTakeNotice(for take: StudioProject, trimmerMessage: String? = nil) {
        let notice = StudioTakeNotice(projectID: take.id, name: take.name, trimmerMessage: trimmerMessage)
        takeNotice = notice
        AccessibilityAnnouncementService.shared.announce(notice.message, priority: .medium)
        takeNoticeTask?.cancel()
        takeNoticeTask = Task {
            try? await Task.sleep(nanoseconds: 8_000_000_000)
            guard !Task.isCancelled, takeNotice == notice else { return }
            takeNotice = nil
        }
    }

    func dismissTakeNotice() {
        takeNoticeTask?.cancel()
        takeNotice = nil
    }

    /// Shows a take's own draft in the Clips Library.
    func showTakeInLibrary(_ notice: StudioTakeNotice) {
        dismissTakeNotice()
        StudioLibraryReveal.shared.show(projectName: notice.libraryName)
    }

    /// The draft a clip was recorded as, while it is still in the Library.
    func originalTakeID(forClip id: String) -> String? {
        guard let clip = manifest?.timeline?.clips.first(where: { $0.id == id }),
              let takeID = manifest?.mediaSources?.first(where: { $0.id == clip.sourceId })?.takeProjectID,
              takeID != projectID, store.exists(id: takeID) else { return nil }
        return takeID
    }

    func showOriginalTake(_ takeID: String) {
        guard let take = try? store.load(id: takeID) else {
            SaveService.shared.showError(L10n.text("ProjectUITakeMissing"))
            return
        }
        showTakeInLibrary(StudioTakeNotice(projectID: take.id, name: take.name))
    }

    func moveTimelineClip(_ id: String, to index: Int) {
        commitCaptionText()
        guard canAssemble, let current = manifest, let lane = current.timeline, lane.clips.indices.contains(index) else { return }
        // In a plan a clip moves only inside its segment's run; whole segments move in the plan.
        let target = StudioPlanEditing.clampedMoveIndex(index, of: id, in: current)
        guard let moved = StudioTimelineEditing.moveClip(id: id, to: target, in: lane) else { return }
        replaceLane(moved, selecting: id)
    }

    func setTransition(_ kind: StudioClipTransition, before id: String) {
        commitCaptionText()
        guard canAssemble, let lane = manifest?.timeline,
              let updated = StudioTimelineEditing.setTransition(kind, before: id, in: lane) else { return }
        replaceLane(updated, selecting: id)
    }

    func removeTimelineClip(_ id: String) {
        commitCaptionText()
        guard canAssemble, let current = manifest, let lane = current.timeline,
              let index = lane.clips.firstIndex(where: { $0.id == id }) else { return }
        if let planned = StudioPlanEditing.removeClip(id: id, from: current) {
            let clips = planned.timeline?.clips ?? []
            let keeping = selectedClipID.flatMap { kept in kept != id && clips.contains { $0.id == kept } ? kept : nil }
            let selection = keeping ?? (clips.isEmpty ? nil : clips[min(index, clips.count - 1)].id)
            do { try commitAssembly(planned, selecting: selection) } catch { SaveService.shared.showError(error.studioDisplayMessage) }
            return
        }
        guard let removed = StudioTimelineEditing.removeClip(id: id, from: lane) else { return }
        replaceLane(removed, selecting: removed.clips[min(index, removed.clips.count - 1)].id)
    }

    private func replaceLane(_ lane: StudioTimeline, selecting id: String) {
        guard var updated = manifest else { return }
        guard lane != updated.timeline else { return }
        updated.timeline = lane
        if updated.plan != nil { updated = StudioPlanReconciler.reconcile(updated) }
        do { try commitAssembly(updated, selecting: id) } catch { SaveService.shared.showError(error.studioDisplayMessage) }
    }

    // MARK: - Plan

    var plan: StudioPlan? { editor?.plan }
    var planSegments: [StudioPlanSegment] { editor?.plan?.segments ?? [] }
    var canEditPlan: Bool { canAssemble && isPlanned }
    var canCreatePlan: Bool { canAssemble && editor != nil && !isPlanned }

    /// The segment the plan shows as chosen: the one chosen last, while the timeline's selection is
    /// what it was then, and otherwise the segment of the selected clip.
    var selectedSegmentID: String? {
        guard let model = editor, let plan = model.plan else { return nil }
        if let focused = focusedSegmentID, focusedWithClipID == model.selectedClip?.id,
           plan.segments.contains(where: { $0.id == focused }) {
            return focused
        }
        return model.selectedSegmentID
    }

    var selectedSegment: StudioPlanSegment? { selectedSegmentID.flatMap { editor?.segment(id: $0) } }

    private func announceRecordingCancelled(_ request: StudioSegmentRecordingRequest) {
        let cue = L10n.format("ProjectUISegmentProgress", request.number, request.count, StudioPlanText.title(request.segment))
        announce(L10n.format("ProjectUIRecordingCancelled", cue))
    }

    /// "Segment 2 of 5 — Steps", for the capture controls and VoiceOver.
    func segmentProgress(_ segmentID: String) -> String? {
        guard let index = planSegments.firstIndex(where: { $0.id == segmentID }) else { return nil }
        return L10n.format("ProjectUISegmentProgress", index + 1, planSegments.count, StudioPlanText.title(planSegments[index]))
    }

    func segmentNumber(_ segmentID: String) -> Int? {
        planSegments.firstIndex { $0.id == segmentID }.map { $0 + 1 }
    }

    /// Chooses a segment. When it has clips the first of them is selected, as choosing it on the
    /// timeline would; a segment with nothing recorded is chosen without moving the playhead.
    func focusSegment(_ segmentID: String) {
        commitSegmentText()
        guard isReady, let model = editor, model.segment(id: segmentID) != nil else { return }
        if canAssemble, let clipID = StudioPlanEditing.firstRunClipID(model.manifest, segmentID: segmentID),
           model.selectedClip?.id != clipID {
            selectTimelineClip(clipID)
        }
        rememberFocus(segmentID)
    }

    private func rememberFocus(_ segmentID: String?) {
        focusedSegmentID = segmentID
        focusedWithClipID = editor?.selectedClip?.id
    }

    /// The next segment after the chosen one that is not recorded yet, from the top when there is none after it.
    func focusNextOpenSegment() {
        guard let manifest, let next = manifest.nextOpenSegmentID(after: selectedSegmentID) else {
            announce(L10n.text("ProjectUINoOpenSegments"))
            return
        }
        focusSegment(next)
        if let index = planSegments.firstIndex(where: { $0.id == next }) {
            announce(L10n.format("ProjectUISegmentFocused", index + 1, planSegments.count, StudioPlanText.title(planSegments[index])))
        }
    }

    var hasOpenSegment: Bool { manifest?.nextOpenSegmentID(after: nil) != nil }

    /// The segment Record and Import on an empty canvas are for: the chosen one while it is still to
    /// record, and otherwise the next one that is.
    var planTargetSegment: StudioPlanSegment? {
        if let selected = selectedSegment, selected.status == .notRecorded { return selected }
        return manifest?.nextOpenSegmentID(after: selectedSegmentID).flatMap { editor?.segment(id: $0) }
    }

    func canMoveSegment(_ segmentID: String, by offset: Int) -> Bool {
        guard canEditPlan, let index = planSegments.firstIndex(where: { $0.id == segmentID }) else { return false }
        return planSegments.indices.contains(index + offset)
    }

    /// Turns the timeline into a plan, with a recorded segment for each run of clips from one recording.
    /// A single recording becomes a timeline project first, as adding a clip to it would.
    func createPlanFromTimeline() {
        guard canCreatePlan else { return }
        let keeping = selectedClipID
        let task = runAssembly(message: L10n.text("ProjectUICreatingPlan")) { [self] destination in
            let prepared = try await store.prepareTimelineBase(destination: destination)
            let planned = try StudioPlanEditing.createPlan(prepared.base)
            guard let selection = keeping.flatMap({ id in planned.timeline?.clips.first { $0.id == id }?.id })
                    ?? planned.timeline?.clips.first?.id else {
                throw StudioProjectError.invalidProject(L10n.text("ProjectUINoClips"))
            }
            return (planned, selection, [prepared])
        }
        guard let task else { return }
        Task { [weak self] in
            await task.value
            guard let self, self.isPlanned else { return }
            self.isPlanSidebarVisible = true
            self.announce(L10n.format("ProjectUIPlanCreated", L10n.count("StudioSegments", self.planSegments.count)))
        }
    }

    /// Adds a blank segment after the chosen one, or at the end.
    func addSegment() {
        let index = selectedSegmentID.flatMap(segmentNumber)
        var added: [String] = []
        commitPlanEdit { model in
            added = try model.addSegments([StudioSegmentDetails()], at: index)
            return !added.isEmpty
        }
        if let id = added.first {
            rememberFocus(id)
            if let number = segmentNumber(id) { announce(L10n.format("ProjectUISegmentAdded", number)) }
        }
    }

    /// Adds a template's segments after the chosen segment, or at the end, and chooses the first of
    /// them. Returns what to tell the user, or nil when nothing was added.
    @discardableResult
    func applyTemplate(_ read: StudioPlanTemplateReadResult) -> String? {
        let index = selectedSegmentID.flatMap(segmentNumber)
        var added: [String] = []
        commitPlanEdit { model in
            added = try model.applyTemplate(read.template, at: index)
            return !added.isEmpty
        }
        guard let id = added.first else { return nil }
        rememberFocus(id)
        let message = L10n.format("ProjectUITemplateAdded", L10n.count("StudioSegments", added.count), read.template.name)
        announce(message)
        return read.warningMessage.map { "\(message) \($0)" } ?? message
    }

    func updateSegment(_ segmentID: String, details: StudioSegmentDetails) {
        if commitPlanEdit({ try $0.updateSegment(segmentID, details: details) }) { rememberFocus(segmentID) }
    }

    /// Changes a segment's details at once, as a picker or a switch does, after what is being typed.
    /// A title is trimmed, and notes or a script of only spaces are none.
    func changeSegment(_ segmentID: String, _ change: (inout StudioSegmentDetails) -> Void) {
        commitSegmentText()
        guard let segment = editor?.segment(id: segmentID) else { return }
        let current = StudioSegmentDetails(segment)
        var details = current
        change(&details)
        details.title = details.title.trimmingCharacters(in: .whitespacesAndNewlines)
        if details.notes?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty == true { details.notes = nil }
        if details.script?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty == true { details.script = nil }
        guard details != current else { return }
        updateSegment(segmentID, details: details)
    }

    /// Keeps what is typed into one of a segment's boxes, to be put in when the box is left.
    func typeSegmentDetails(_ segmentID: String, _ change: (inout StudioSegmentDetails) -> Void) {
        if let pending = pendingSegmentDetails, pending.id != segmentID { commitSegmentText() }
        guard canEditPlan, let segment = editor?.segment(id: segmentID) else { return }
        if timelineMap != nil, isPlaying { pause() }
        var details = pendingSegmentDetails?.details ?? StudioSegmentDetails(segment)
        change(&details)
        pendingSegmentDetails = (segmentID, details)
    }

    /// Puts what was typed into a segment's details into the project, as one undo step.
    func commitSegmentText() {
        guard let pending = pendingSegmentDetails else { return }
        pendingSegmentDetails = nil
        changeSegment(pending.id) { $0 = pending.details }
    }

    func moveSegment(_ segmentID: String, by offset: Int) {
        guard let index = planSegments.firstIndex(where: { $0.id == segmentID }) else { return }
        let target = index + offset
        guard planSegments.indices.contains(target) else { return }
        if commitPlanEdit({ try $0.moveSegment(segmentID, to: target) }) {
            rememberFocus(segmentID)
            announce(L10n.format("ProjectUISegmentMoved", target + 1, planSegments.count))
        }
    }

    /// Takes a segment and its clips out of the plan and chooses the one after it, or before it. Its
    /// recordings stay in the project, so Undo brings it back.
    func removeSegment(_ segmentID: String) {
        let index = planSegments.firstIndex { $0.id == segmentID } ?? 0
        let title = editor?.segment(id: segmentID).map(StudioPlanText.title) ?? L10n.text("PlanUIUntitled")
        guard commitPlanEdit({ try $0.removeSegment(segmentID) }) else { return }
        let segments = planSegments
        rememberFocus(segments.isEmpty ? nil : segments[min(index, segments.count - 1)].id)
        announce(L10n.format("ProjectUIRemovedSegment", title))
    }

    func setSegmentInclusion(_ segmentID: String, _ inclusion: StudioSegmentInclusion) {
        guard commitPlanEdit({ try $0.setSegmentInclusion(segmentID, inclusion) }) else { return }
        rememberFocus(segmentID)
        announce(StudioPlanText.inclusionMessage(inclusion, status: editor?.segment(id: segmentID)?.status))
    }

    func selectTake(_ segmentID: String, takeID: String) {
        let name = editor?.segment(id: segmentID)?.takes.first { $0.id == takeID }?.name
        guard commitPlanEdit({ try $0.selectTake(segmentID, takeID: takeID) }) else { return }
        rememberFocus(segmentID)
        announce(name.map { L10n.format("ProjectUISelectedTake", $0) } ?? L10n.text("ProjectUITakeSelected"))
    }

    func togglePlanSidebar() {
        guard isPlanned else { return }
        isPlanSidebarVisible.toggle()
    }

    /// Records a new take of a segment. Recording starts only when asked, and never moves on by itself.
    /// A camera-only segment is recorded from the camera, not the screen.
    func recordSegment(_ segmentID: String) {
        rememberFocus(segmentID)
        let isCameraOnly = editor?.segment(id: segmentID)?.capture?.mode == .camera
        addClip(isCameraOnly ? .cameraTake : .recording, at: nil, segmentID: segmentID)
    }

    /// Completes a segment with a video file or a recording from the Library.
    func importIntoSegment(_ segmentID: String, from input: ClipInput) {
        rememberFocus(segmentID)
        addClip(input, at: nil, segmentID: segmentID)
    }

    /// Deletes a take's recordings for good. It cannot be undone, so the editor forgets its history.
    func deleteTakeMedia(_ segmentID: String, takeID: String) {
        commitCaptionText()
        guard canEditPlan, var model = editor, let diskState else { return }
        let name = model.segment(id: segmentID)?.takes.first { $0.id == takeID }?.name
        do {
            let removal = try StudioPlanEditing.deleteTake(model.manifest, segmentID: segmentID, takeID: takeID)
            _ = try StudioTimelineMap(project: removal.project)
            let saved = try store.commitMediaRemoval(StudioEditableState(project: removal.project), id: projectID,
                                                     expected: diskState)
            let map = try StudioTimelineMap(project: saved)
            let newPaths = try store.paths(for: saved)
            pause()
            saveTask?.cancel()
            hasUnsavedEdits = false
            model.applyAutomationProject(saved)
            model.refreshBookkeeping(from: saved)
            model.clearHistory()
            self.diskState = StudioEditableState(project: saved)
            editor = model
            updateTimeline(map, for: model.manifest)
            if newPaths != paths { paths = newPaths; pendingPlaybackPaths = newPaths }
            clearClipSelection()
            loadSelectedEvents()
            seek(to: model.playbackStart)
            refreshPreview()
            rememberFocus(segmentID)
            announce(name.map { L10n.format("ProjectUIDeletedTake", $0) } ?? L10n.text("ProjectUITakeDeleted"))
        } catch {
            SaveService.shared.showError(L10n.format("ProjectUIDeleteTakeError", error.studioDisplayMessage))
        }
    }

    /// Publishes an agent's take deletion, which drops media for good, so the editor forgets its history.
    /// Nil when the editor is busy or the project changed since the agent read it.
    func applyAutomationTakeDeletion(_ updated: StudioProject, expectedModifiedAt: Date) throws -> StudioProject? {
        guard isEditable, !isInGesture else { return nil }
        let typed = editor?.editableState
        commitCaptionText()
        guard editor?.editableState == typed, manifest?.modifiedAt == expectedModifiedAt,
              var model = editor, let diskState, updated.id == projectID, !isTornDown else { return nil }
        do {
            let saved = try store.commitMediaRemoval(StudioEditableState(project: updated), id: projectID, expected: diskState)
            let map = try StudioTimelineMap(project: saved)
            let newPaths = try store.paths(for: saved)
            pause()
            saveTask?.cancel()
            hasUnsavedEdits = false
            model.applyAutomationProject(saved)
            model.refreshBookkeeping(from: saved)
            model.clearHistory()
            self.diskState = StudioEditableState(project: saved)
            editor = model
            updateTimeline(map, for: model.manifest)
            if newPaths != paths { paths = newPaths; pendingPlaybackPaths = newPaths }
            clearClipSelection()
            loadSelectedEvents()
            seek(to: model.playbackStart)
            refreshPreview()
            return model.manifest
        } catch StudioLibraryActionError.inUse {
            throw StudioLibraryActionError.inUse
        } catch {
            return nil
        }
    }

    /// Runs a plan edit on a copy of the editor and publishes it as one undo step. False when nothing changed.
    @discardableResult
    private func commitPlanEdit(_ change: (inout StudioEditorModel) throws -> Bool) -> Bool {
        commitCaptionText()
        guard canEditPlan, var model = editor else { return false }
        do {
            guard try change(&model) else { return false }
            try commitAssembly(model.manifest, selecting: model.selectedClip?.id)
            return true
        } catch {
            SaveService.shared.showError(error.studioDisplayMessage)
            return false
        }
    }

    @Published private(set) var chapterReview: StudioPlanChapters?
    private var isReviewingChapters = false

    func beginChapterReview() {
        commitSegmentText()
        isReviewingChapters = true
        chapterReview = manifest.flatMap { StudioPlanChapters(manifest: $0, map: timelineMap) }
    }

    func endChapterReview() {
        isReviewingChapters = false
        chapterReview = nil
    }

    func jumpToChapter(_ chapter: StudioPlanChapter, in review: StudioPlanChapters) -> Bool {
        commitCaptionText()
        guard isEditable, !isInGesture, chapterReview == review, review.rows.contains(chapter) else { return false }
        pause()
        seekProject(to: chapter.start, preferring: chapter.clipID)
        announce(L10n.format("ProjectUIMovedTo", chapter.timeText))
        return true
    }

    static let chaptersCopiedMessage = L10n.text("ProjectUIChaptersCopied")

    func copyChapters(
        _ rows: [(chapter: StudioPlanChapter, title: String, included: Bool)],
        in review: StudioPlanChapters,
        copy: ((String) -> Bool)? = nil
    ) -> String {
        commitSegmentText()
        let message: String
        if !isEditable || isInGesture || chapterReview != review {
            message = L10n.text("PlanUIReviewAgain")
        } else if rows.map({ $0.chapter }) != review.rows {
            message = L10n.text("ProjectUIReviewChapters")
        } else {
            let preview = StudioPlanChapters.preview(rows)
            if let error = preview.message {
                message = error
            } else {
                let copied = copy?(preview.text) ?? SaveService.shared.copyTextToClipboard(preview.text)
                message = copied ? Self.chaptersCopiedMessage : L10n.text("ProjectUIChaptersCopyError")
            }
        }
        announce(message)
        return message
    }

    private(set) var narrationRows: [[StudioAudioClip]] = []
    /// The first of `narrationRows` that holds music. Music rows follow the narration rows.
    private(set) var musicRowStart = 0

    private func updateTimeline(_ map: StudioTimelineMap?, for manifest: StudioProject) {
        timelineMap = map
        if let map {
            markedMoments = map.moments(in: manifest.mediaSources ?? [])
        } else if manifest.schemaVersion < 2 {
            let screen = manifest.sources.screen
            markedMoments = StudioTimelineMap.moments(
                of: screen, timeMap: StudioTimeMap(sourceDuration: screen.duration, edits: manifest.edits))
        } else {
            markedMoments = []
        }
        if isReviewingChapters {
            let updated = StudioPlanChapters(manifest: manifest, map: map)
            if updated != chapterReview { chapterReview = updated }
        }
        let clips = manifest.timeline?.audioClips ?? []
        let audible = clips.filter { $0.projectStart < (map?.duration ?? 0) }
        let spoken = StudioTimelineSound.rows(audible.filter { !$0.isMusic }, forDisplay: true)
        musicRowStart = spoken.count
        narrationRows = spoken + StudioTimelineSound.rows(audible.filter(\.isMusic), forDisplay: true)
        // Reserve one row for the editing link when all narration falls past the video end.
        if narrationRows.isEmpty, !clips.isEmpty { narrationRows = [[]] }
        minimumTimelineDetailHeight = StudioTimelineLane.minimumStackHeight(in: manifest, narrationRows: narrationRows.count)
        updateHighlights(map, for: manifest)
    }

    private func commitAssembly(_ updated: StudioProject, selecting id: String?) throws {
        guard !isTornDown, var model = editor, updated.id == projectID, let diskState else {
            throw StudioProjectError.invalidProject(L10n.text("ProjectUIReopen"))
        }
        let map = try StudioTimelineMap(project: updated)
        let newPaths = try store.paths(for: updated)
        let oldID = selectedClipID
        let oldSource = model.project.sources
        let oldTime = playhead
        model.applyAutomationProject(updated)
        if let id { model.selectClip(id: id) }
        // Publish only after the manifest is durable. A failed write cannot consume an undo step.
        let saved = try store.saveEdits(model.editableState, id: projectID, expected: diskState)
        model.refreshBookkeeping(from: saved)
        saveTask?.cancel()
        hasUnsavedEdits = false
        self.diskState = StudioEditableState(project: saved)
        pause()
        editor = model
        updateTimeline(map, for: model.manifest)
        if newPaths != paths { paths = newPaths; pendingPlaybackPaths = newPaths }
        clearClipSelection()
        if oldID != selectedClipID || oldSource != model.project.sources { loadSelectedEvents() }
        seek(to: oldID == selectedClipID ? oldTime : model.playbackStart)
        refreshPreview()
    }

    func load(from trimmer: (draft: StudioTrimmerDraft, sourceTime: Double)? = nil) async {
        guard !isTornDown, state == .loading, editor == nil else { return }
        do {
            let opened = try store.markOpened(id: projectID)
            let openedPaths = try store.paths(for: opened)
            if let draft = trimmer?.draft {
                guard opened.sources == draft.project.sources,
                      StudioEditableState(project: opened) == StudioEditableState(project: draft.project),
                      try store.videoSourceIdentity(at: openedPaths.screenURL) == draft.media else {
                    throw StudioProjectFolderError.staleEdit
                }
            }
            let model = StudioEditorModel(project: opened)
            try updateTimeline(StudioTimelineMap(project: opened), for: opened)
            diskState = StudioEditableState(project: opened)
            paths = openedPaths
            editor = model
            projectSaveBaseline = model.editableState

            if model.isPlanOnly {
                // Nothing is recorded yet, so there is nothing to preview.
                rememberFocus(opened.nextOpenSegmentID(after: nil) ?? opened.plan?.segments.first?.id)
                inspectorPanel = StudioInspectorPanel.initial(hasCamera: false)
                state = .ready
                refreshRecentProjects()
                return
            }

            guard timelineMap != nil || FileManager.default.fileExists(atPath: openedPaths.screenURL.path) else {
                becomeUnavailable(
                    L10n.text("ProjectUIMissingOriginal")
                )
                return
            }

            if model.selectedClip == nil {
                events = (try? store.loadEvents(id: projectID)) ?? StudioEvents()
            } else {
                loadSelectedEvents()
            }
            let newPlayback = makePlayback(for: model, paths: openedPaths)
            playback = newPlayback
            try await newPlayback.makePlayerItem()
            guard !isTornDown else { return }

            attach(newPlayback, for: model)
            if let trimmer {
                try await newPlayback.prepareTrimmerFrame(at: trimmer.sourceTime, frameDuration: model.frameDuration)
                guard !isTornDown else { return }
                guard try store.videoSourceIdentity(at: openedPaths.screenURL) == trimmer.draft.media else {
                    throw StudioProjectFolderError.staleEdit
                }
                playhead = trimmer.sourceTime
            }
            inspectorPanel = StudioInspectorPanel.initial(hasCamera: model.hasCamera)
            state = .ready
            if pendingPlaybackPaths != nil { refreshPreview() }
            refreshRecentProjects()
            if let trimmer {
                showTakeNotice(for: opened, trimmerMessage: trimmer.draft.notice)
            } else {
                seek(to: model.trimStart)
            }
            // A plan opens on what is still to record.
            if model.isPlanned, let next = opened.nextOpenSegmentID(after: nil) { rememberFocus(next) }
        } catch {
            guard !isTornDown else { return }
            if pendingPlaybackPaths != nil && trimmer == nil {
                retryInitialLoadFromCopy()
            } else {
                becomeUnavailable(error.studioDisplayMessage)
            }
        }
    }

    /// Keep the live editing session (including typing, undo and pending autosave). Only
    /// the location of the unchanged footage has changed, not the editor's editable state.
    func adoptOwnedScreen(of project: StudioProject, paths: StudioProjectPaths) {
        guard editor?.project.sources.screen.external == true else { return }
        editor?.adoptOwnedScreen(from: project)
        diskState = StudioEditableState(project: project)
        self.paths = paths
        pendingPlaybackPaths = paths
        switch state {
        case .ready: refreshPreview()
        case .unavailable: retryInitialLoadFromCopy()
        case .loading: break
        }
    }

    // The original failed before the editor became editable. Retry with the now-owned file.
    private func retryInitialLoadFromCopy() {
        pendingPlaybackPaths = nil
        editor = nil
        state = .loading
        Task { [weak self] in await self?.load() }
    }

    /// The project cannot be shown. Whether its screen recording is still there is looked up
    /// now, so that the message can offer to save it.
    private func becomeUnavailable(_ message: String) {
        canSaveScreenRecording = store.screenRecordingURL(id: projectID) != nil
        let warn = canSaveScreenRecording && (manifest?.schemaVersion ?? 1) >= 3
        state = .unavailable(warn ? message + " " + L10n.text("ProjectUIRecoverWarning") : message)
    }

    /// Saves the screen recording of a project that cannot be shown as an ordinary video, and
    /// says in `screenRecordingStatus` what came of it. The project is left as it is.
    func saveScreenRecording() {
        guard canSaveScreenRecording, !isSavingScreenRecording, !isTornDown else { return }
        isSavingScreenRecording = true
        screenRecordingStatus = nil
        let id = projectID
        Task { [weak self] in
            do {
                // A saved video is announced the way every saved video is, window or no window.
                let url = try await StudioMaintenance.saveScreenRecording(projectID: id)
                self?.screenRecordingStatus = L10n.format("ExtraPrefSavedAs", url.lastPathComponent)
            } catch {
                let message = L10n.format("ExtraPrefSaveFailed", error.studioDisplayMessage)
                if let self, !self.isTornDown {
                    self.screenRecordingStatus = message
                    AccessibilityAnnouncementService.shared.announce(message, priority: .high)
                } else {
                    // The window closed while the recording was being copied, and the line
                    // that would have said this went with it.
                    SaveService.shared.showError(message)
                }
            }
            self?.isSavingScreenRecording = false
        }
    }

    // MARK: - Keeping

    /// Whether the project is pinned against automatic cleanup.
    var keepsSources: Bool { project?.keepSources ?? false }

    /// Pins the project against automatic cleanup, or lets go of it. It is written into the
    /// project on disk at once. It is not an edit: Undo leaves it alone, and it does not have
    /// to wait for an export to end.
    func setKeepsSources(_ keepSources: Bool) {
        guard !isTornDown, editor != nil, keepsSources != keepSources else { return }
        do {
            let saved = try store.setKeepSources(id: projectID, keepSources: keepSources)
            editor?.refreshBookkeeping(from: saved)
        } catch {
            // Nothing changed, so nothing would redraw the checkbox, which has already turned.
            objectWillChange.send()
            SaveService.shared.showError(L10n.format("ProjectUIKeepError", error.studioDisplayMessage))
        }
    }

    // MARK: - Edits

    /// Starts a gesture such as a drag, so everything until `endGesture()` is one undo step.
    func beginGesture() {
        guard isEditable else { return }
        if timelineMap != nil { pause() }
        isInGesture = true
        editor?.beginEditingGroup()
    }

    func endGesture() {
        if let draft = editorState.trimDraft {
            gesturePreviewTask?.cancel()
            gesturePreviewTask = nil
            trimChase.reset()
            editorState.trimDraft = nil
            if !isTornDown, draft.clipID == selectedClipID {
                if draft.isStart { setTrimStart(draft.edge) } else { setTrimEnd(draft.edge) }
                if hasUnsavedEdits, saveTask == nil { scheduleSave() }
            }
        }
        var restorePreview = false
        if narrationCleanupGestureChanged {
            narrationCleanupGestureChanged = false
            if let manifest {
                do {
                    try StudioTimelineSound.validate(manifest)
                } catch {
                    editor?.cancelEditingGroup()
                    assemblyError = error.studioDisplayMessage
                    restorePreview = true
                }
            }
        }
        editor?.commitEditingGroup()
        guard isInGesture else { return }
        isInGesture = false
        let audioClipGainChanged = audioClipGainGestureChanged
        audioClipGainGestureChanged = false
        if audioClipGainChanged, let manifest {
            updateTimeline(timelineMap, for: manifest)
        }
        if gestureChanged {
            gestureChanged = false
            if gesturePreviewTask != nil || restorePreview || audioClipGainChanged {
                gesturePreviewTask?.cancel()
                gesturePreviewTask = nil
                if !isTornDown { refreshPreview() }
            } else if playback?.needsRebuild == true, !isTornDown {
                refreshPreview()
            }
            if hasUnsavedEdits, !isTornDown { scheduleSave() }
        }
        // A canvas size that waited for the drag to end is applied now.
        if let project = manifest, Self.renderSize(for: project, longSide: Self.previewLongSide) != previewSize {
            refreshPreview()
        }
        if let pending = captionResultAfterGesture {
            captionResultAfterGesture = nil
            finishGeneratingCaptions(.success(pending.result), job: pending.job)
        }
    }

    func undo() {
        commitCaptionText()
        selectedCaptionIndex = nil
        pendingCaptionText = nil
        edit { $0.undo() }
    }

    func redo() {
        commitCaptionText()
        selectedCaptionIndex = nil
        pendingCaptionText = nil
        edit { $0.redo() }
    }

    // MARK: - Captions

    var usesFinishedCaptions: Bool { editor?.usesFinishedCaptions == true }
    var finishedCaptionsStale: Bool { editor?.finishedCaptionsStale == true }
    var activeCaptionsStale: Bool { usesFinishedCaptions && finishedCaptionsStale }
    private var captionPlayhead: Double { usesFinishedCaptions ? projectPlayhead : playhead }

    /// What the Captions panel shows of the cues. The panel is drawn again each time the playhead
    /// moves, and checking hundreds of cues takes longer than a frame, so this is worked out again
    /// only when the cues, the edits, or the recording's length change.
    private struct CaptionOverview {
        var cues: [StudioCaptionCue]
        /// Nil on the project clock, which must not be mapped through a clip a second time.
        var edits: StudioEdits?
        var duration: Double
        var stale: Bool
        var rows: [StudioCaptionRow]
        var findings: [StudioCaptionFinding]
        /// What the checks found in each cue, by its place in `editingCaptions.cues`.
        var problems: [Int: [StudioCaptionFindingKind]]
        var resolved: [StudioResolvedCaption]
    }

    private var cachedCaptionOverview: CaptionOverview?

    private var captionOverview: CaptionOverview? {
        guard let editor else { return nil }
        let cues = editor.editingCaptions.cues
        let duration = editor.captionDuration
        let edits = editor.usesFinishedCaptions ? nil : editor.project.edits
        let stale = activeCaptionsStale
        if let cached = cachedCaptionOverview,
           cached.cues == cues, cached.edits == edits, cached.duration == duration, cached.stale == stale {
            return cached
        }
        let rows = cues.indexesInTimeOrder().map { StudioCaptionRow(index: $0, cue: cues[$0]) }
        let findings = StudioCaptionQuality.check(cues, sourceDuration: duration)
        var problems: [Int: [StudioCaptionFindingKind]] = [:]
        // A finding counts the cue's place in time order, which is its row.
        for finding in findings where rows.indices.contains(finding.cue) {
            let index = rows[finding.cue].index
            if !(problems[index]?.contains(finding.kind) ?? false) {
                problems[index, default: []].append(finding.kind)
            }
        }
        let overview = CaptionOverview(
            cues: cues,
            edits: edits,
            duration: duration,
            stale: stale,
            rows: rows,
            findings: findings,
            problems: problems,
            resolved: stale ? [] : StudioCaptionResolver.resolve(project: editor.usesFinishedCaptions ? editor.manifest : editor.project)
        )
        cachedCaptionOverview = overview
        return overview
    }

    /// The cues, in time order, with their places in `editingCaptions.cues`.
    var captionRows: [StudioCaptionRow] { captionOverview?.rows ?? [] }

    private var cachedCaptionSearch: (query: String, cues: [StudioCaptionCue], rows: [StudioCaptionRow])?

    /// The rows whose text has `query` in it, ignoring case and accents. All of them for an empty
    /// query. The panel asks each time the playhead moves, so the last answer is kept.
    func captionRows(matching query: String) -> [StudioCaptionRow] {
        let rows = captionRows
        let query = StudioCaptionSearch.normalized(query)
        guard !query.isEmpty, let cues = captionOverview?.cues else { return rows }
        if let cached = cachedCaptionSearch, cached.query == query, cached.cues == cues {
            return cached.rows
        }
        let found = rows.filter { StudioCaptionSearch.matches(StudioCaptionText.rowText($0.cue), query: query) }
        cachedCaptionSearch = (query, cues, found)
        return found
    }

    /// What the checks found in a cue, by its place in `editingCaptions.cues`.
    func captionProblems(at index: Int) -> [StudioCaptionFindingKind] {
        captionOverview?.problems[index] ?? []
    }

    /// The cue at the playhead, even when stale captions are not drawn.
    var captionIndexAtPlayhead: Int? {
        let rows = captionRows
        return StudioCaptionEditing.position(at: captionPlayhead, in: rows).map { rows[$0].index }
    }

    var clipCaptionAtPlayhead: String? {
        guard !usesFinishedCaptions, let editor, let captions = captionOverview?.resolved else { return nil }
        let time = editor.outputTime(forSourceTime: playhead)
        return StudioCaptionResolver.index(in: captions, at: time).map { captions[$0].text }
    }

    var selectedCaption: StudioCaptionCue? {
        guard let index = selectedCaptionIndex, let cues = editor?.editingCaptions.cues, cues.indices.contains(index) else { return nil }
        return cues[index]
    }

    var captionFindings: [StudioCaptionFinding] { captionOverview?.findings ?? [] }

    var canExportCaptions: Bool { isEditable && !isInGesture && captionOverview?.resolved.isEmpty == false }

    // MARK: - Generating Captions

    var canGenerateCaptions: Bool {
        canAssemble && !isTornDown && !isPlanOnly && videoDuration > 0 && finishedCaptionDraft == nil
    }

    var canCancelCaptionGeneration: Bool { isGeneratingCaptions && !isStoppingCaptionGeneration }

    var captionProgressText: String {
        isStoppingCaptionGeneration
            ? StudioCaptionText.stoppingMessage
            : StudioCaptionText.progressText(captionGenerationProgress)
    }

    /// Recording captions are one direct edit as before. A finished pass only opens a review.
    @discardableResult
    func generateCaptions(
        language: String?,
        input: StudioCaptionInput = .selectedRecording,
        allowLanguageDownload: Bool = false
    ) -> Task<Void, Never>? {
        guard canGenerateCaptions, input == .finishedVideo || !usesFinishedCaptions else { return nil }
        commitCaptionText()
        guard let editor else { return nil }
        let job: StudioCaptionJob
        let paths: StudioProjectPaths
        do {
            job = try StudioCaptionJob(editor: editor, input: input, store: store)
            paths = try store.paths(for: job.project)
        } catch {
            reportCaptionProblem(error.studioDisplayMessage, retry: input)
            return nil
        }
        dismissCaptionNotice()
        captionLanguageAsked = language
        captionJob = job
        isStoppingCaptionGeneration = false
        captionGenerationProgress = StudioCaptionProgress(stage: .readingSound)
        announce(input == .finishedVideo ? L10n.text("ProjectUIGeneratingCaptions") : StudioCaptionText.generatingMessage)

        let generator = captionGenerator
        let jobID = job.id
        let report: @Sendable (StudioCaptionProgress) -> Void = { [weak self] progress in
            guard let self else { return }
            Task { @MainActor in
                self.reportCaptionProgress(progress, jobID: jobID)
            }
        }
        captionGenerationTask = Task { [weak self] in
            let outcome: Result<StudioGeneratedCaptions, Error>
            do {
                try Task.checkCancellation()
                switch input {
                case .selectedRecording:
                    outcome = .success(try await generator.generate(
                        project: job.project, paths: paths, language: language, progress: report))
                case .finishedVideo:
                    outcome = .success(try await generator.generateFinished(
                        project: job.project, paths: paths, language: language,
                        allowLanguageDownload: allowLanguageDownload, progress: report))
                }
            } catch {
                outcome = .failure(error)
            }
            self?.finishGeneratingCaptions(outcome, job: job)
        }
        return captionGenerationTask
    }

    private func reportCaptionProgress(_ progress: StudioCaptionProgress, jobID: UUID) {
        guard captionJob?.id == jobID, !isStoppingCaptionGeneration, !isTornDown else { return }
        let next = captionGenerationProgress.advanced(to: progress)
        if next != captionGenerationProgress {
            captionGenerationProgress = next
        }
    }

    func cancelCaptionGeneration() {
        guard canCancelCaptionGeneration else { return }
        isStoppingCaptionGeneration = true
        captionGenerationTask?.cancel()
        NSAccessibility.post(element: NSApp as Any, notification: .announcementRequested, userInfo: [
            .announcement: StudioCaptionText.stoppingMessage,
        ])
    }

    private func finishGeneratingCaptions(_ outcome: Result<StudioGeneratedCaptions, Error>, job: StudioCaptionJob) {
        guard !isTornDown, captionJob?.id == job.id else { return }
        let wasStopped = isStoppingCaptionGeneration || Task.isCancelled
        // Wait for the committed mix. A visual drag must not lose a long transcription or put
        // a caption edit in the gesture's undo step.
        if isInGesture, !wasStopped, case .success(let heard) = outcome, !heard.cues.isEmpty {
            captionResultAfterGesture = (job, heard)
            return
        }
        captionJob = nil
        isStoppingCaptionGeneration = false
        captionGenerationTask = nil
        guard state == .ready else { return }

        let notice: StudioCaptionNotice
        switch outcome {
        case .success where wasStopped:
            notice = StudioCaptionNotice(.info, StudioCaptionText.cancelledMessage)
        case .success(let heard) where heard.cues.isEmpty:
            notice = noSpeechNotice(for: job.input)
        case .success(let heard):
            // A correction still in the text field counts as an intervening edit.
            commitCaptionText()
            guard isEditable, let editor, job.isCurrent(in: editor, store: store) else {
                let message = job.input == .finishedVideo ? StudioCaptionPanelText.finishedConflict
                    : L10n.text("ProjectUICaptionConflict")
                notice = StudioCaptionNotice(.problem, message, retry: job.input)
                break
            }
            selectedCaptionIndex = nil
            if job.input == .finishedVideo {
                finishedCaptionDraft = StudioFinishedCaptionDraft(job: job, proposal: heard, playhead: projectPlayhead)
                notice = StudioCaptionNotice(.done, L10n.text("ProjectUIReviewCaptions"))
            } else {
                edit { $0.setGeneratedCaptions(language: heard.language, cues: heard.cues) }
                notice = StudioCaptionNotice(.done, StudioCaptionText.generatedMessage(heard.cues.count))
            }
        case .failure(let error) where error is CancellationError || wasStopped:
            notice = StudioCaptionNotice(.info, StudioCaptionText.cancelledMessage)
        case .failure(let error as StudioCaptionGenerationError) where error == .noSpeech:
            notice = noSpeechNotice(for: job.input)
        case .failure(let error):
            notice = StudioCaptionNotice(.problem, error.studioDisplayMessage, retry: job.input)
        }
        showCaptionNotice(notice)

        // Generating can take minutes, and whoever asked may have gone to another window. They
        // are told how it went unless they stopped it themselves.
        if notice.kind != .info, isWindowInFront?() == false {
            SaveService.shared.showNotice(
                StudioCaptionPanelText.notificationMessage(for: notice, clipName: clipDisplayName),
                title: StudioCaptionPanelText.notificationTitle(for: notice),
                studioProjectID: projectID,
                allowsInAppFallback: false
            )
        } else {
            announce(notice.spokenText)
        }
    }

    private func noSpeechNotice(for input: StudioCaptionInput) -> StudioCaptionNotice {
        StudioCaptionNotice(
            .noSpeech,
            StudioCaptionPanelText.noSpeechMessage(
                languageName: captionLanguageAsked.flatMap { Locale.current.localizedString(forIdentifier: $0) },
                hasCaptions: !(project?.captions.cues.isEmpty ?? true)
                    || (input == .finishedVideo && manifest?.timeline?.finishedCaptions != nil),
                finished: input == .finishedVideo
            ),
            title: StudioCaptionPanelText.noSpeechTitle,
            retry: input
        )
    }

    /// Shows `notice` in the Captions panel. One that says something went well goes after a while.
    private func showCaptionNotice(_ notice: StudioCaptionNotice) {
        captionNoticeTimer?.cancel()
        captionNotice = notice
        guard notice.kind == .done || notice.kind == .info else { return }
        let id = notice.id
        captionNoticeTimer = Task { [weak self] in
            try? await Task.sleep(for: StudioCaptionNotice.shownFor)
            guard !Task.isCancelled, let self, self.captionNotice?.id == id else { return }
            self.captionNotice = nil
        }
    }

    func dismissCaptionNotice() {
        captionNoticeTimer?.cancel()
        captionNoticeTimer = nil
        captionNotice = nil
    }

    // MARK: - Finished captions

    func setFinishedCaptionsActive(_ active: Bool) {
        guard canAssemble, finishedCaptionDraft == nil, manifest?.timeline?.finishedCaptions != nil,
              active != usesFinishedCaptions else { return }
        commitCaptionText()
        selectedCaptionIndex = nil
        dismissCaptionNotice()
        edit { $0.setFinishedCaptionsActive(active) }
        announce(active ? L10n.text("ProjectUIFinishedCaptions") : L10n.text("ProjectUIClipCaptions"))
    }

    func markFinishedCaptionsReviewed() {
        guard canAssemble, finishedCaptionDraft == nil, activeCaptionsStale else { return }
        commitCaptionText()
        edit { $0.markFinishedCaptionsReviewed() }
        if activeCaptionsStale {
            reportCaptionProblem(L10n.text("ProjectUIVerifyAudio"))
        } else {
            reportCaptions(L10n.text("ProjectUICaptionsReviewed"))
        }
    }

    func selectProposedCaption(at index: Int, in draft: StudioFinishedCaptionDraft) {
        guard isEditable, finishedCaptionDraft === draft, draft.cues.indices.contains(index) else { return }
        commitCaptionText()
        pause()
        selectNothing()
        draft.select(index)
        seekProject(to: draft.cues[index].start)
        let position = StudioCaptionPanelText.positionText(index + 1, of: draft.cues.count)
        announce(L10n.format("StudioSpeechNotice", position, draft.text(at: index)))
    }

    func replayCaption(_ cue: StudioCaptionCue) {
        guard isEditable, !isInGesture, let player, player.currentItem != nil else { return }
        commitCaptionText()
        pause()
        let start = max(0, cue.start)
        let end = min(videoDuration, cue.end)
        guard end > start else {
            reportCaptionProblem(L10n.text("ProjectUICaptionOutside"))
            return
        }
        seekProject(to: start)
        togglePlayback()
        if isPlaying {
            captionReplay = start..<end
        } else {
            announce(L10n.text("ProjectUIReplayLater"))
        }
    }

    func keepCurrentCaptions(_ draft: StudioFinishedCaptionDraft) {
        guard isEditable, finishedCaptionDraft === draft else { return }
        if captionReplay != nil { pause() }
        finishedCaptionDraft = nil
        dismissCaptionNotice()
        announce(L10n.text("ProjectUIDiscardedCaptions"))
    }

    /// Staging is deliberately deferred until after review and consent. `runAssembly` publishes
    /// one undo step only after writing the manifest; unaccepted staged files roll back on release.
    @discardableResult
    func applyFinishedCaptions(
        _ draft: StudioFinishedCaptionDraft,
        confirmUpgrade: (String) -> Bool
    ) -> Task<Void, Never>? {
        guard canAssemble, finishedCaptionDraft === draft, let mix = draft.job.reviewedMix else { return nil }
        commitCaptionText()
        guard let editor, draft.job.isCurrent(in: editor, store: store) else {
            reportCaptionProblem(StudioCaptionPanelText.finishedConflict)
            return nil
        }
        let cues = draft.editedCues
        if let empty = cues.firstIndex(where: { StudioCaptionResolver.cleanText($0.text).isEmpty }) {
            selectProposedCaption(at: empty, in: draft)
            reportCaptionProblem(L10n.text("ProjectUIEmptyCaption"))
            return nil
        }
        let project = editor.manifest
        if let upgrade = StudioCaptionPanelText.upgradeMessage(project), !confirmUpgrade(upgrade) { return nil }
        let time = projectPlayhead
        let selected = selectedClipID
        return runAssembly(message: L10n.text("ProjectUIApplyingCaptions"), didCommit: { [self] in
            finishedCaptionDraft = nil
            seekProject(to: time, preferring: selected)
            reportCaptions(L10n.text("ProjectUICaptionsApplied"))
        }) { [self] destination in
            guard !isTornDown, finishedCaptionDraft === draft,
                  destination.schemaVersion == project.schemaVersion,
                  destination.sources.screen.external == project.sources.screen.external,
                  let current = self.editor, draft.job.isCurrent(in: current, store: store) else {
                throw StudioEditorInputError(StudioCaptionPanelText.finishedConflict)
            }
            let prepared = destination.schemaVersion == 1
                ? try await store.prepareTimelineBase(destination: destination, expectedVideo: draft.job.externalRecording) : nil
            try Task.checkCancellation()
            guard !isTornDown, finishedCaptionDraft === draft, let latest = self.editor,
                  draft.job.isCurrent(in: latest, store: store) else {
                throw StudioEditorInputError(StudioCaptionPanelText.finishedConflict)
            }
            let updated = try StudioFinishedCaptionTrack.applying(
                to: prepared?.base ?? destination, language: draft.language, cues: cues, reviewedMix: mix)
            guard let selection = selected ?? updated.timeline?.clips.first?.id else {
                throw StudioEditorInputError(L10n.text("ProjectUINoVideoForCaptions"))
            }
            return (updated, selection, prepared.map { [$0] } ?? [])
        }
    }

    // MARK: - Editing captions

    /// Selects a cue and moves the playhead to where it starts, or lets go with nil. A selected
    /// zoom, cut, or speed change is let go, so that Delete does not take away what is not on show.
    func selectCaption(at index: Int?) {
        commitCaptionText()
        guard let index, let cues = editor?.editingCaptions.cues, cues.indices.contains(index) else {
            selectedCaptionIndex = nil
            return
        }
        selectedCaptionIndex = index
        selectNothing()
        if usesFinishedCaptions {
            pause()
            seekProject(to: cues[index].start)
        } else {
            seek(to: cues[index].start)
        }
    }

    func setPendingCaptionText(_ text: String) {
        guard isEditable, selectedCaptionIndex != nil else { return }
        if timelineMap != nil, isPlaying { pause() }
        pendingCaptionText = text
    }

    /// Puts what was typed for the selected cue into the project, and what was typed for a segment.
    func commitCaptionText() {
        commitSegmentText()
        guard isEditable, let text = pendingCaptionText else { return }
        pendingCaptionText = nil
        guard let index = selectedCaptionIndex else { return }
        edit { $0.setCaptionText(at: index, to: text) }
    }

    func removeSelectedCaption() {
        pendingCaptionText = nil
        guard let index = selectedCaptionIndex else { return }
        selectedCaptionIndex = nil
        edit { $0.removeCaption(at: index) }
        announce(StudioCaptionPanelText.deletedMessage)
    }

    /// Whether the selected cue can be split: at the playhead, or in its middle when the playhead
    /// is not inside it.
    var canSplitSelectedCaption: Bool {
        guard isEditable, let cue = selectedCaption else { return false }
        return StudioCaptionEditing.splitTime(of: cue, playhead: captionPlayhead) != nil
    }

    /// Whether the selected cue has one after it to be put together with.
    var canMergeSelectedCaption: Bool {
        guard isEditable, let index = selectedCaptionIndex, let cues = editor?.editingCaptions.cues else { return false }
        return StudioCaptionEditing.canMergeWithNext(cues, at: index)
    }

    /// Splits the selected cue at the playhead, or in its middle when the playhead is not inside
    /// it, and selects the second part.
    func splitSelectedCaptionAtPlayhead() {
        commitCaptionText()
        guard isEditable, let index = selectedCaptionIndex, let cue = selectedCaption,
              let time = StudioCaptionEditing.splitTime(of: cue, playhead: captionPlayhead) else { return }
        var second: Int?
        edit { second = $0.splitCaption(at: index, sourceTime: time) }
        guard let second else { return }
        selectedCaptionIndex = second
        announce(StudioCaptionPanelText.splitMessage)
    }

    /// Puts the selected cue together with the one after it, and selects what they make.
    func mergeSelectedCaptionWithNext() {
        commitCaptionText()
        guard isEditable, let index = selectedCaptionIndex else { return }
        var merged: Int?
        edit { merged = $0.mergeCaptionWithNext(at: index) }
        guard let merged else { return }
        selectedCaptionIndex = merged
        announce(StudioCaptionPanelText.mergedMessage)
    }

    /// Moves one end of the selected cue by `seconds`, for the panel's step buttons.
    func nudgeSelectedCaption(_ edge: StudioCaptionEdge, by seconds: Double) {
        guard let cue = selectedCaption else { return }
        retimeSelectedCaption(edge, to: (edge == .start ? cue.start : cue.end) + seconds)
    }

    /// Puts one end of the selected cue at the playhead. The playhead stays where it is.
    func setSelectedCaptionAtPlayhead(_ edge: StudioCaptionEdge) {
        retimeSelectedCaption(edge, to: captionPlayhead)
    }

    private func retimeSelectedCaption(_ edge: StudioCaptionEdge, to time: Double) {
        commitCaptionText()
        guard isEditable, let index = selectedCaptionIndex else { return }
        var moved: Int?
        edit { moved = $0.retimeCaption(at: index, edge: edge, to: time) }
        guard let moved else { return }
        selectedCaptionIndex = moved
        if let cue = selectedCaption {
            announce(StudioCaptionText.rangeText(cue))
        }
    }

    /// Makes the safe fixes, and says what came of them and how many problems are left.
    func fixCaptions() {
        commitCaptionText()
        selectedCaptionIndex = nil
        var applied = 0
        edit { applied = $0.fixCaptions() }
        reportCaptions(StudioCaptionText.fixedMessage(applied, left: captionFindings.count))
    }

    /// Where the selected cue is among the rows, in time order.
    var selectedCaptionRowPosition: Int? {
        guard let index = selectedCaptionIndex else { return nil }
        return captionRows.firstIndex { $0.index == index }
    }

    /// Whether there is a cue `step` rows from the selected one, in time order.
    func canSelectCaption(by step: Int) -> Bool {
        guard let position = selectedCaptionRowPosition else { return false }
        return captionRows.indices.contains(position + step)
    }

    /// Selects the cue `step` rows from the selected one, in time order: -1 for the one before.
    func selectCaption(by step: Int) {
        guard let position = selectedCaptionRowPosition else { return }
        let rows = captionRows
        guard rows.indices.contains(position + step) else { return }
        selectCaption(at: rows[position + step].index)
    }

    /// Whether the checks found a problem that Next Problem can go to.
    var hasCaptionProblems: Bool { !(captionOverview?.problems.isEmpty ?? true) }

    /// Selects the next cue, in time order, that the checks found a problem in: after the selected
    /// one, or the first when none is selected, going round after the last.
    func selectNextCaptionProblem() {
        guard let overview = captionOverview else { return }
        let rows = overview.rows
        let next = StudioCaptionEditing.nextProblem(count: rows.count, after: selectedCaptionRowPosition) {
            overview.problems[rows[$0].index] != nil
        }
        guard let next else { return }
        selectCaption(at: rows[next].index)
    }

    /// Both existing timing choices replace a recording's captions. Finished subtitles are a
    /// separate operation, including on Macs without speech recognition.
    func importCaptions(timing: StudioCaptionTiming) {
        importCaptionFile(input: .selectedRecording, timing: timing)
    }

    func importFinishedSubtitles() {
        importCaptionFile(input: .finishedVideo, timing: .editedVideo)
    }

    private func importCaptionFile(input: StudioCaptionInput, timing: StudioCaptionTiming) {
        guard canGenerateCaptions, input == .finishedVideo || !usesFinishedCaptions else { return }
        commitCaptionText()
        pause()
        guard let editor else { return }
        let job: StudioCaptionJob
        do {
            job = try StudioCaptionJob(editor: editor, input: input, store: store)
        } catch {
            reportCaptionProblem(error.studioDisplayMessage)
            return
        }
        let panel = NSOpenPanel()
        panel.title = input == .finishedVideo ? L10n.text("ProjectUIImportSubtitles") : L10n.text("ProjectUIImportCaptions")
        panel.prompt = L10n.text("StudioImport")
        panel.allowedContentTypes = ["srt", "vtt"].compactMap { UTType(filenameExtension: $0) }
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }

        let hasAccess = url.startAccessingSecurityScopedResource()
        defer { if hasAccess { url.stopAccessingSecurityScopedResource() } }
        do {
            commitCaptionText()
            guard canGenerateCaptions, let current = self.editor, job.isCurrent(in: current, store: store) else {
                reportCaptionProblem(L10n.text("ProjectUIReimportCaptions"))
                return
            }
            let text = try StudioCaptionFiles.readFile(url)
            let contents = input == .finishedVideo
                ? StudioFinishedCaptionDraft.read(text, duration: videoDuration)
                : StudioCaptionFiles.read(text, timing: timing, timeMap: current.timeMap)
            guard !contents.cues.isEmpty else {
                reportCaptionProblem(StudioCaptionText.nothingToImport)
                return
            }
            selectedCaptionIndex = nil
            if input == .finishedVideo {
                let proposal = StudioGeneratedCaptions(language: nil, cues: contents.cues)
                finishedCaptionDraft = StudioFinishedCaptionDraft(job: job, proposal: proposal, playhead: projectPlayhead)
            } else {
                edit { $0.replaceCaptions(contents.cues) }
            }
            reportCaptions(StudioCaptionText.importedMessage(count: contents.cues.count, skipped: contents.skippedBlocks))
        } catch {
            reportCaptionProblem(L10n.format("ProjectUIReadCaptions", error.studioDisplayMessage))
        }
    }

    /// Asks where to write the captions the video has, and writes them there.
    func exportCaptions(_ format: StudioCaptionFormat) {
        commitCaptionText()
        guard canExportCaptions, let captions = captionOverview?.resolved else { return }
        let finished = usesFinishedCaptions
        pause()

        let savedFolder = (try? savedProjectFile())?.deletingLastPathComponent()
        let panel = NSSavePanel()
        panel.title = L10n.text("ProjectUIExportCaptions")
        panel.prompt = L10n.text("StudioExport")
        panel.allowedContentTypes = [UTType(filenameExtension: format.fileExtension)].compactMap { $0 }
        panel.canCreateDirectories = true
        panel.directoryURL = savedFolder.flatMap { FileManager.default.fileExists(atPath: $0.path) ? $0 : nil }
            ?? SaveService.shared.outputDirectoryURL(for: .video)
        panel.nameFieldStringValue = StudioProjectStore.folderName(for: clipName) + "." + format.fileExtension
        guard let url = CloudFolderWarning.runPanel(panel, action: .export) else { return }

        commitCaptionText()
        guard isEditable, !isTornDown, let editor, finished == editor.usesFinishedCaptions,
              StudioCaptionResolver.resolve(project: finished ? editor.manifest : editor.project) == captions else {
            reportCaptionProblem(activeCaptionsStale ? StudioCaptionPanelText.stale : L10n.text("ProjectUIReexportCaptions"))
            return
        }
        let hasAccess = url.startAccessingSecurityScopedResource()
        defer { if hasAccess { url.stopAccessingSecurityScopedResource() } }
        do {
            let chosen = StudioCaptionFormat(path: url.path) ?? format
            try Data(StudioCaptionFiles.write(chosen, captions).utf8).write(to: url, options: .atomic)
            reportCaptions(StudioCaptionText.exportedMessage)
        } catch {
            reportCaptionProblem(L10n.format("ProjectUIWriteCaptions", error.studioDisplayMessage))
        }
    }

    private func reportCaptions(_ message: String) {
        showCaptionNotice(StudioCaptionNotice(.done, message))
        announce(message)
    }

    private func reportCaptionProblem(_ message: String, retry: StudioCaptionInput? = nil) {
        showCaptionNotice(StudioCaptionNotice(.problem, message, retry: retry))
        AccessibilityAnnouncementService.shared.announce(message, priority: .high)
    }

    func setLayout(_ layout: StudioLayout) {
        editCurrentScene { $0.setLayout(layout) }
    }

    func setCanvasAspect(_ aspect: StudioCanvasAspect) {
        edit { $0.setCanvasAspect(aspect) }
    }

    func setCanvasSize(_ size: StudioCanvasSize?) {
        edit { $0.setCanvasSize(size) }
    }

    func setCanvasPadding(_ value: Double) {
        editCanvasGesture(\.manifest.canvas.padding) { $0.setCanvasPadding(value) }
    }

    func applyBackgroundPreset(_ preset: ExportBackgroundPreset) {
        let primary = Self.hexString(for: preset.primary)
        let secondary = preset.secondary.map { Self.hexString(for: $0) }
        switch preset.style {
        case .solid:
            edit { $0.setBackground(style: .solid, preset: preset.id, primary: primary, secondary: nil) }
        case .gradient:
            edit { $0.setBackground(style: .gradient, preset: preset.id, primary: primary, secondary: secondary) }
        case .transparent, .wallpaper:
            break
        }
    }

    var backgroundStyleSelection: StudioBackgroundStyle {
        isBrowsingBackgroundImages ? .image : project?.canvas.background.style ?? .none
    }

    func setBackgroundStyle(_ style: StudioBackgroundStyle) {
        guard let current = project?.canvas.background else { return }
        isBrowsingBackgroundImages = false
        if style == .none {
            removeBackground()
            return
        }
        if style == .image {
            if let name = current.image, backgroundImageURL != nil {
                edit {
                    $0.setBackground(
                        style: .image,
                        preset: nil,
                        primary: current.primary,
                        secondary: current.secondary,
                        image: name,
                        gradientDirectionDegrees: current.gradientDirectionDegrees
                    )
                }
            } else {
                isBrowsingBackgroundImages = true
            }
            return
        }
        guard style == .solid || style == .gradient else { return }
        let secondary = style == .gradient ? current.secondary ?? "#2EE0BF" : current.secondary
        edit {
            $0.setBackground(
                style: style,
                preset: nil,
                primary: current.primary,
                secondary: secondary,
                // Kept so that going back to Image shows the same picture again.
                image: current.image,
                gradientDirectionDegrees: current.gradientDirectionDegrees
            )
        }
    }

    /// The background image file in the project folder, when the project names one that is there.
    var backgroundImageURL: URL? {
        guard let name = project?.canvas.background.image,
              StudioJSON.isPlainFileName(name),
              let directory = paths?.projectDirectory else { return nil }
        let url = directory.appendingPathComponent(name)
        return FileManager.default.fileExists(atPath: url.path) ? url : nil
    }

    private var backgroundThumbnailCache: (url: URL, image: NSImage?)?

    /// A small, upright copy of the background image for the inspector.
    var backgroundImageThumbnail: NSImage? {
        guard let url = backgroundImageURL else { return nil }
        if let cached = backgroundThumbnailCache, cached.url == url { return cached.image }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: 480,
        ]
        let image = CGImageSourceCreateWithURL(url as CFURL, nil)
            .flatMap { CGImageSourceCreateThumbnailAtIndex($0, 0, options as CFDictionary) }
            .map { NSImage(cgImage: $0, size: NSSize(width: $0.width, height: $0.height)) }
        backgroundThumbnailCache = (url, image)
        return image
    }

    /// Asks for a still image, copies it into the project folder and fills the canvas with it.
    func chooseBackgroundImage() {
        guard isEditable, let directory = paths?.projectDirectory else { return }
        pause()
        let panel = NSOpenPanel()
        panel.title = L10n.text("ProjectUIChooseBackground")
        panel.prompt = L10n.text("ExtraPrefChoose")
        panel.allowedContentTypes = [.png, .jpeg, UTType("org.webmproject.webp")].compactMap { $0 }
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        guard panel.runModal() == .OK, let url = panel.url else { return }
        importBackgroundImage(from: url, into: directory)
    }

    func applyGalleryBackground(_ item: BackgroundGalleryItem) {
        guard isEditable, let directory = paths?.projectDirectory else { return }
        pause()
        importBackgroundImage(from: item.imageURL, into: directory)
    }

    func importBackgroundImage(from url: URL, into directory: URL) {
        guard isEditable else { return }
        // Editing, export and save wait while the image is checked and copied off the main thread.
        busyMessage = L10n.text("ProjectUIAddingBackground")
        Task { [weak self] in
            let result: Result<String, Error> = await Task.detached(priority: .userInitiated) {
                let hasAccess = url.startAccessingSecurityScopedResource()
                defer { if hasAccess { url.stopAccessingSecurityScopedResource() } }
                return Result { try StudioBackgroundImageImporter.importImage(from: url, into: directory) }
            }.value
            guard let self else { return }
            self.busyMessage = nil
            self.applyImportedBackgroundImage(result)
        }
    }

    private func applyImportedBackgroundImage(_ result: Result<String, Error>) {
        do {
            let name = try result.get()
            guard isEditable, editor != nil else { return }
            isBrowsingBackgroundImages = false
            edit {
                let current = $0.project.canvas.background
                $0.setBackground(
                    style: .image,
                    preset: nil,
                    primary: current.primary,
                    secondary: current.secondary,
                    image: name,
                    gradientDirectionDegrees: current.gradientDirectionDegrees
                )
            }
            announce(L10n.text("ProjectUIBackgroundSet"))
        } catch {
            SaveService.shared.showError(L10n.format("ProjectUIBackgroundError", error.studioDisplayMessage))
        }
    }

    /// Goes back to the default gradient. The image file stays in the folder so Undo can bring it back.
    func removeBackgroundImage() {
        guard let preset = StudioBackgroundPresets.gradient.first(where: { $0.id == "ocean" })
            ?? StudioBackgroundPresets.gradient.first else { return }
        applyBackgroundPreset(preset)
    }

    /// Applies the chosen parts of a saved style as one edit, so one undo takes it back.
    @discardableResult
    func applyStyle(_ style: StudioStyle, sections: Set<StudioStyleSection>) -> StudioStyleApplyReport? {
        var report: StudioStyleApplyReport?
        edit { report = $0.applyStyle(style, sections: sections) }
        return report
    }

    func setBackgroundPrimaryColor(_ color: Color) {
        guard let current = project?.canvas.background else { return }
        let style = current.style == .gradient ? StudioBackgroundStyle.gradient : .solid
        edit {
            $0.setBackground(
                style: style,
                preset: nil,
                primary: Self.hexString(for: color),
                secondary: current.secondary,
                gradientDirectionDegrees: current.gradientDirectionDegrees
            )
        }
    }

    func setBackgroundSecondaryColor(_ color: Color) {
        guard let current = project?.canvas.background else { return }
        edit {
            $0.setBackground(
                style: .gradient,
                preset: nil,
                primary: current.primary,
                secondary: Self.hexString(for: color),
                gradientDirectionDegrees: current.gradientDirectionDegrees
            )
        }
    }

    func setGradientDirectionDegrees(_ degrees: Double) {
        guard let current = project?.canvas.background, degrees.isFinite else { return }
        editCanvasGesture(\.manifest.canvas.background) {
            $0.setBackground(
                style: .gradient,
                preset: nil,
                primary: current.primary,
                secondary: current.secondary,
                gradientDirectionDegrees: degrees
            )
        }
    }

    /// No background: the canvas is black, as in a recording made without Studio.
    func removeBackground() {
        edit {
            let current = $0.project.canvas.background
            $0.setBackground(style: .none, preset: nil, primary: current.primary, secondary: current.secondary)
        }
    }

    func setScreenCornerRadius(_ value: Double) {
        edit { $0.setScreenCornerRadius(value) }
    }

    func setScreenShadow(_ value: Double) {
        edit { $0.setScreenShadow(value) }
    }

    func setCameraShape(_ shape: StudioCameraShape) {
        edit { $0.setCameraShape(shape) }
    }

    func setCameraCornerRadius(_ value: Double) {
        edit { $0.setCameraCornerRadius(value) }
    }

    func setCameraBubbleSize(_ value: Double) {
        editCurrentScene { $0.setCameraBubbleSize(value) }
    }

    func setCameraAnchor(_ anchor: StudioAnchor) {
        editCurrentScene { $0.setCameraAnchor(anchor) }
    }

    /// Moves the bubble sideways from its corner. The other offset stays as the scene has it.
    func setCameraBubbleOffsetX(_ x: Double) {
        editCurrentScene { model in
            let y = model.currentScene.bubble.offsetY
            model.setCameraBubbleOffsets(x: x, y: y)
        }
    }

    /// Moves the bubble up or down from its corner. The other offset stays as the scene has it.
    func setCameraBubbleOffsetY(_ y: Double) {
        editCurrentScene { model in
            let x = model.currentScene.bubble.offsetX
            model.setCameraBubbleOffsets(x: x, y: y)
        }
    }

    func moveBubble(topLeft: CGPoint, canvasSize: CGSize) {
        holdSceneForDrag()
        editCanvasGesture(\.currentScene.bubble) { $0.moveBubble(topLeft: topLeft, canvasSize: canvasSize) }
    }

    func setCameraMirror(_ value: Bool) {
        edit { $0.setCameraMirror(value) }
    }

    func setCameraCutout(_ value: StudioCameraCutout) {
        edit { $0.setCameraCutout(value) }
    }

    func setCameraBorderWidth(_ value: Double) {
        edit { $0.setCameraBorderWidth(value) }
    }

    func setCameraShadow(_ value: Double) {
        edit { $0.setCameraShadow(value) }
    }

    /// Puts the camera on the other side. Its share stays as the scene has it.
    func setCameraSide(_ side: StudioCameraSide) {
        editCurrentScene { model in
            let fraction = model.currentScene.split.cameraFraction
            model.setSideBySide(cameraSide: side, fraction: fraction)
        }
    }

    /// Sets how much of the canvas the camera takes side by side. Its side stays as the scene has it.
    func setCameraShare(_ fraction: Double) {
        editCurrentScene { model in
            let side = model.currentScene.split.cameraSide
            model.setSideBySide(cameraSide: side, fraction: fraction)
        }
    }

    var narration: [StudioAudioClip] { manifest?.timeline?.audioClips ?? [] }
    var selectedNarration: StudioAudioClip? { narration.first { $0.id == selectedNarrationID } }
    var silences: [StudioTimeRange] { project?.audio.silences ?? [] }
    var videoDuration: Double { timelineMap?.duration ?? editor?.outputDuration ?? 0 }
    var canAddNarration: Bool { canAssemble && !isPlanOnly && projectPlayhead < videoDuration }
    var music: [StudioAudioClip] { narration.filter(\.isMusic) }
    var canAddMusic: Bool { canAssemble && !isPlanOnly && videoDuration > 0 }

    var originalAudioSourceID: String {
        guard let source = project?.sources.screen else { return "" }
        return "\(source.file):\(source.duration)"
    }

    func loadOriginalAudioPeaks() async {
        originalAudioPeaks = nil
        originalAudioPeaksSourceID = originalAudioSourceID
        guard let project, !isPlanOnly, project.sources.screen.duration > 0 else { return }
        let sourceID = originalAudioSourceID
        do {
            let url = try store.paths(for: project).screenURL
            let info = try url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
            let key = "\(url.path):\(project.sources.screen.duration):\(info.fileSize ?? 0):\(info.contentModificationDate?.timeIntervalSince1970 ?? 0)"
            if let cached = originalAudioCache.first(where: { $0.key == key }) {
                originalAudioPeaks = cached.peaks
                return
            }
            let duration = project.sources.screen.duration
            let task = Task.detached(priority: .utility) {
                try await StudioSourceAudioPeaks.read(url: url, duration: duration)
            }
            let peaks = try await withTaskCancellationHandler {
                try await task.value
            } onCancel: { task.cancel() }
            try Task.checkCancellation()
            guard !isTornDown, originalAudioSourceID == sourceID else { return }
            if originalAudioCache.count >= 4 { originalAudioCache.removeFirst() }
            originalAudioCache.append((key, peaks))
            originalAudioPeaks = peaks
        } catch is CancellationError {
        } catch {
            guard !Task.isCancelled, !isTornDown, originalAudioSourceID == sourceID else { return }
            assemblyError = L10n.format("ProjectUIWaveformError", error.studioDisplayMessage)
        }
    }

    func selectSound(narrationID: String? = nil, silence: Int? = nil) {
        selectNothing()
        selectedNarrationID = narrationID
        selectedSilenceIndex = silence
        showInspectorPanel(.audio)
    }

    func editNarration(_ id: String, muted: Bool? = nil, volume: Double? = nil, projectStart: Double? = nil,
                       sourceStart: Double? = nil, sourceEnd: Double? = nil, remove: Bool = false) {
        guard isEditable, let manifest else { return }
        do {
            let updated = try StudioTimelineSound.edit(manifest, clipID: id, muted: muted, volume: volume, projectStart: projectStart,
                                                       sourceStart: sourceStart, sourceEnd: sourceEnd, remove: remove)
            edit { $0.applyManifestEdit(StudioEditableState(project: updated)) }
            if remove {
                let wasMusic = manifest.timeline?.audioClips.first { $0.id == id }?.isMusic == true
                selectSound()
                announce(wasMusic ? L10n.text("ProjectUIMusicRemoved") : L10n.text("ProjectUINarrationRemoved"))
            }
        } catch { assemblyError = error.studioDisplayMessage }
    }

    func setAudioClipGain(_ id: String, volume: Double) {
        guard isEditable, !isTornDown else { return }
        guard isInGesture, selectedNarrationID == id, editor?.isGroupingEdits == true else {
            editNarration(id, volume: volume)
            return
        }
        do {
            if try editorState.applyAudioClipGainSample(id, volume: volume) {
                audioClipGainGestureChanged = true
                requestGesturePreview()
            }
        } catch { assemblyError = error.studioDisplayMessage }
    }

    /// Fade lengths of a music clip, in seconds. A fade field commits once, so this is one undo step.
    func editMusicFades(_ id: String, fadeIn: Double? = nil, fadeOut: Double? = nil) {
        guard isEditable, let manifest else { return }
        do {
            let updated = try StudioTimelineSound.editMusic(manifest, clipID: id, fadeIn: fadeIn, fadeOut: fadeOut)
            edit { $0.applyManifestEdit(StudioEditableState(project: updated)) }
        } catch { assemblyError = error.studioDisplayMessage }
    }

    weak var audioPickerWindow: NSWindow?

    private func pickAudioFile(_ picker: NSOpenPanel, onSelection: @escaping @MainActor @Sendable (URL) -> Void) {
        picker.allowedContentTypes = StudioNarrationMedia.extensions.compactMap { UTType(filenameExtension: $0) }
        picker.canChooseDirectories = false
        // Let the narration popover dismiss before attaching the picker to Studio itself.
        Task { @MainActor [weak self] in
            guard let self, !self.isTornDown, let window = self.audioPickerWindow,
                  window.attachedSheet == nil else { return }
            picker.beginSheetModal(for: window) { response in
                MainActor.assumeIsolated {
                    guard response == .OK, let url = picker.url else { return }
                    onSelection(url)
                }
            }
        }
    }

    /// Imports music after the last music clip, or, given `replacing`, in place of that clip's file.
    func importMusic(replacing clipID: String? = nil) {
        guard canAddMusic else { return }
        pause()
        let picker = NSOpenPanel()
        picker.title = clipID == nil ? L10n.text("ProjectUIAddMusic") : L10n.text("ProjectUIReplaceMusic")
        picker.prompt = clipID == nil ? L10n.text("LibraryAdd") : L10n.text("StudioReplace")
        picker.directoryURL = FileManager.default.urls(for: .musicDirectory, in: .userDomainMask).first
        pickAudioFile(picker) { [weak self] url in self?.addMusic(url, replacing: clipID) }
    }

    private func addMusic(_ url: URL, replacing clipID: String?) {
        guard canAddMusic, !isTornDown, let manifest else { return }
        let start = clipID == nil ? StudioTimelineSound.nextMusicStart(manifest, playhead: projectPlayhead) : 0
        let selected = selectedClipID
        let name = url.deletingPathExtension().lastPathComponent
        runAssembly(message: clipID == nil ? L10n.text("ProjectUIImportingMusic") : L10n.text("ProjectUIReplacingMusic"), didCommit: { [self] in
            if let clipID {
                selectSound(narrationID: clipID)
                announce(L10n.format("ProjectUIMusicReplaced", name))
            } else {
                seekProject(to: start, preferring: selected)
                selectSound(narrationID: music.last?.id)
                announce(L10n.format("ProjectUIMusicAdded", StudioEditorModel.formattedTime(start)))
            }
        }) { [self] destination in
            let scoped = url.startAccessingSecurityScopedResource()
            defer { if scoped { url.stopAccessingSecurityScopedResource() } }
            let prepared = try await store.prepareMusic(destination: destination, url: url, name: name, start: start, replacing: clipID)
            guard let id = selected ?? prepared.base.timeline?.clips.first?.id else { throw StudioEditorInputError(L10n.text("ProjectUINoVideoForMusic")) }
            return (prepared.base, id, [prepared])
        }
    }

    func addSilence() {
        guard let duration = editor?.sourceDuration, playhead < duration else { return }
        setSilences(silences + [StudioTimelineSound.silence(at: playhead, duration: duration)], selecting: silences.count)
    }

    func editSilence(_ index: Int, part: StudioLaneBlockPart, to time: Double) {
        var ranges = silences
        guard let duration = editor?.sourceDuration, ranges.indices.contains(index) else { return }
        guard time.isFinite else { assemblyError = L10n.text("ProjectUISilenceSeconds"); return }
        let updated = StudioTimelineSound.silenceTiming(ranges[index], part: part, time: time, duration: duration)
        guard updated != ranges[index] else { return }
        ranges[index] = updated
        setSilences(ranges, selecting: index)
    }

    func removeSilence(_ index: Int) {
        var ranges = silences
        guard ranges.indices.contains(index) else { return }
        ranges.remove(at: index)
        setSilences(ranges, selecting: nil)
    }

    private func setSilences(_ ranges: [StudioTimeRange], selecting index: Int?) {
        guard canAssemble, let manifest else { return }
        if let id = selectedClipID {
            do {
                let updated = try StudioTimelineSound.edit(manifest, clipID: id, silences: ranges)
                edit { $0.applyAutomationProject(updated) }
                selectSound(silence: index)
            } catch { assemblyError = error.studioDisplayMessage }
        } else {
            let time = playhead
            runAssembly(message: L10n.text("ProjectUIAddingSilence"), didCommit: { [self] in
                seek(to: time)
                selectSound(silence: index)
            }) { [self] destination in
                let prepared = try await store.prepareTimelineBase(destination: destination)
                guard let id = prepared.base.timeline?.clips.first?.id else { throw StudioEditorInputError(L10n.text("ProjectUINoVideoToSilence")) }
                let updated = try StudioTimelineSound.edit(prepared.base, clipID: id, silences: ranges)
                return (updated, id, [prepared])
            }
        }
    }

    func importNarration() {
        guard canAddNarration else { return }
        pause()
        let start = projectPlayhead
        let picker = NSOpenPanel()
        picker.title = L10n.text("ProjectUIImportSpoken")
        pickAudioFile(picker) { [weak self] url in
            self?.addNarration(url: url, microphone: nil, start: start)
        }
    }

    func recordNarration(_ microphone: MicrophoneDeviceOption) {
        addNarration(url: nil, microphone: microphone, start: projectPlayhead)
    }

    func stopNarration() {
        if narrationPlayer != nil, narrationCountdown == nil { finishNarration = true }
    }

    func retryNarration() {
        guard narrationPlayer != nil, narrationCountdown == nil, !finishNarration else { return }
        retryNarrationRequested = true
        finishNarration = true
    }

    private func addNarration(url: URL?, microphone: MicrophoneDeviceOption?, start: Double) {
        guard canAssemble, !isTornDown, !isPlanOnly, start < videoDuration else { return }
        let selected = selectedClipID
        runAssembly(message: microphone == nil ? L10n.text("ProjectUIImportingNarration") : L10n.text("ProjectUIPreparingMic"), didCommit: { [self] in
            seekProject(to: start, preferring: selected)
            selectSound(narrationID: narration.last?.id)
            announce(L10n.format("ProjectUINarrationAdded", StudioEditorModel.formattedTime(start)))
        }) { [self] destination in
            let input = url ?? FileManager.default.temporaryDirectory.appendingPathComponent("tinyclips-narration-\(UUID().uuidString).wav")
            let scoped = url?.startAccessingSecurityScopedResource() ?? false
            defer {
                if scoped { input.stopAccessingSecurityScopedResource() }
                if url == nil { try? FileManager.default.removeItem(at: input) }
            }
            if let microphone {
                repeat {
                    retryNarrationRequested = false
                    try await captureNarration(destination, microphone: microphone, start: start, url: input)
                    try Task.checkCancellation()
                    if retryNarrationRequested { try FileManager.default.removeItem(at: input) }
                } while retryNarrationRequested
                busyMessage = L10n.text("ProjectUISavingNarration")
            }
            try Task.checkCancellation()
            let name = url?.deletingPathExtension().lastPathComponent ?? "Narration \((destination.timeline?.audioSources.count ?? 0) + 1)"
            let prepared = try await store.prepareNarration(destination: destination, url: input, name: name, start: start)
            guard let id = selected ?? prepared.base.timeline?.clips.first?.id else { throw StudioEditorInputError(L10n.text("ProjectUINoVideoForNarration")) }
            return (prepared.base, id, [prepared])
        }
    }

    private func captureNarration(_ project: StudioProject, microphone: MicrophoneDeviceOption, start: Double, url: URL) async throws {
        guard let manager = CaptureManager.current, let paths else { throw StudioEditorInputError(L10n.text("ProjectUIOpenBeforeRecord")) }
        try manager.beginStudioNarration()
        defer { manager.endStudioNarration() }
        guard await PermissionManager.shared.requestMicrophonePermission() else {
            throw StudioEditorInputError(L10n.text("ProjectUIMicPermission"))
        }
        try Task.checkCancellation()
        // Use the edited composition even for v1, whose normal player seeks over cuts in source time.
        let preview = StudioPlayback(project: project, events: events, paths: paths, renderSize: previewSize)
        let item = try await preview.makePlayerItem()
        let transport = preview.player
        let time = CMTime(seconds: start, preferredTimescale: 48_000)
        try await preview.prepareNarration(at: time)
        try Task.checkCancellation()
        let previousClip = selectedClipID
        let previousTime = playhead
        let duration = videoDuration - start
        let recorder = StudioNarrationRecorder()
        defer {
            transport.pause()
            narrationPlayer = nil
            narrationCountdown = nil
            if !isTornDown {
                if timelineMap != nil { showProjectPosition(start, preferring: previousClip) }
                playhead = previousTime
            }
        }
        do {
            try Task.checkCancellation()
            try await recorder.prepare(deviceID: microphone.id, url: url)
            try Task.checkCancellation()
            finishNarration = false
            narrationInput = microphone.name
            narrationElapsed = 0
            narrationLevel = 0
            try await StudioNarrationRecorder.countIn { seconds in
                narrationCountdown = seconds
                if seconds == 3 { narrationPlayer = transport }
                announce(L10n.format("StudioSpeechStartsIn", seconds))
            }
            try Task.checkCancellation()
            guard item.status != .failed else { throw StudioEditorInputError(L10n.text("ProjectUIRecordingVideoFailed")) }
            let origin = try recorder.begin(duration: duration)
            transport.setRate(1, time: time, atHostTime: origin)
            narrationCountdown = nil
            announce(L10n.text("ProjectUIRecordingNarration"))
            repeat {
                try await Task.sleep(nanoseconds: 40_000_000)
                let elapsed = (CMClockGetTime(CMClockGetHostTimeClock()) - origin).seconds
                narrationElapsed = min(duration, max(0, elapsed))
                narrationLevel = try recorder.level(at: narrationElapsed)
                if item.status == .failed || abs(transport.currentTime().seconds - start - narrationElapsed) > 0.5 {
                    throw StudioEditorInputError(L10n.text("ProjectUIRecordingInterrupted"))
                }
                if timelineMap != nil { showProjectPosition(start + narrationElapsed) }
                else if let editor { playhead = editor.sourceTime(forOutputTime: start + narrationElapsed) }
            } while !finishNarration && narrationElapsed < duration
            transport.pause()
            if !retryNarrationRequested { try await recorder.finish(at: narrationElapsed) }
        } catch {
            await recorder.close()
            throw error
        }
        await recorder.close()
    }

    func loadNarrationPeaks() async {
        guard let paths, let lane = manifest?.timeline else { return }
        let used = Set(lane.audioClips.map(\.sourceId))
        for source in lane.audioSources where used.contains(source.id) && narrationPeaks[source.id] == nil {
            do {
                let peaks = try await StudioNarrationMedia.peaks(for: source, directory: paths.projectDirectory)
                try Task.checkCancellation()
                narrationPeaks[source.id] = peaks
            } catch is CancellationError { return }
            catch { assemblyError = error.studioDisplayMessage; return }
        }
    }

    func setMuted(_ value: Bool) {
        edit { $0.setMuted(value) }
    }

    func setVolume(_ value: Double) {
        edit { $0.setVolume(value) }
    }

    func setSystemVolume(_ value: Double) {
        edit { $0.setSystemVolume(value) }
    }

    func setMicrophoneVolume(_ value: Double) {
        edit { $0.setMicrophoneVolume(value) }
    }

    /// Turning an effect on or off is one undo step.
    func setVoiceCleanup(_ target: StudioAudioCleanupTarget, reduceNoise: Bool? = nil, levelVoice: Bool? = nil) {
        edit { model in
            model.setVoiceCleanup(target) {
                if let reduceNoise { $0.reduceNoise = reduceNoise }
                if let levelVoice { $0.levelVoice = levelVoice }
            }
        }
    }

    /// A strength drag follows the gesture fast path: the playing taps take each value without a
    /// new composition, and the drag is saved and undone as one step.
    func setVoiceCleanupStrength(_ target: StudioAudioCleanupTarget, noise: Double? = nil, level: Double? = nil) {
        editCanvasGesture(\.project.audio.cleanup) { model in
            model.setVoiceCleanup(target) {
                if let noise { $0.noiseStrength = noise }
                if let level { $0.levelStrength = level }
            }
        }
    }

    func setNarrationCleanup(_ id: String, reduceNoise: Bool? = nil, levelVoice: Bool? = nil,
                             noiseStrength: Double? = nil, levelStrength: Double? = nil) {
        guard isEditable, !isTornDown else { return }
        if isInGesture, reduceNoise == nil, levelVoice == nil, selectedNarrationID == id,
           var model = editor, model.isGroupingEdits {
            do {
                if try model.applyNarrationCleanupSample(id, noise: noiseStrength, level: levelStrength) {
                    narrationCleanupGestureChanged = true
                    editorState.model = model
                    requestGesturePreview()
                }
            } catch { assemblyError = error.studioDisplayMessage }
            return
        }
        guard let manifest, let clip = manifest.timeline?.audioClips.first(where: { $0.id == id }) else { return }
        var value = clip.cleanup ?? StudioVoiceCleanup()
        if let reduceNoise { value.reduceNoise = reduceNoise }
        if let levelVoice { value.levelVoice = levelVoice }
        if let noiseStrength { value.noiseStrength = noiseStrength }
        if let levelStrength { value.levelStrength = levelStrength }
        guard value != (clip.cleanup ?? StudioVoiceCleanup()) else { return }
        do {
            let state = StudioEditableState(project: try StudioTimelineSound.edit(manifest, clipID: id, voiceCleanup: value))
            edit { $0.applyManifestEdit(state) }
        } catch { assemblyError = error.studioDisplayMessage }
    }

    func setCaptionsDrawn(_ value: Bool) {
        edit { $0.setCaptionsDrawn(value) }
    }

    func setCaptionSize(_ value: StudioCaptionSize) {
        edit { $0.setCaptionSize(value) }
    }

    func setCaptionPosition(_ value: StudioCaptionPosition) {
        edit { $0.setCaptionPosition(value) }
    }

    func setCaptionAppearance(_ value: StudioCaptionAppearance) {
        edit { $0.setCaptionAppearance(value) }
    }

    func setClickRingsEnabled(_ value: Bool) {
        edit { $0.setClickRingsEnabled(value) }
    }

    func setClickRingColor(_ color: Color) {
        let hex = Self.hexString(for: color)
        edit { $0.setClickRingColor(hex) }
    }

    func setClickRing(_ key: WritableKeyPath<StudioClickOverlay, Double>, to value: Double) {
        edit { $0.setClickRing(key, to: value) }
    }

    func setClickStyle(_ style: StudioClickStyle) {
        edit { $0.setClickStyle(style) }
    }

    func setCursorClickBounce(_ enabled: Bool) {
        edit { $0.setCursorClickBounce(enabled) }
    }

    func setCursorClickBounceStyle(_ style: StudioClickBounceStyle) {
        edit { $0.setCursorClickBounceStyle(style) }
    }

    func setCursorClickBounceAmount(_ value: Double) {
        editCanvasGesture(\.project.overlays.cursor.clickBounceAmount) { $0.setCursorClickBounceAmount(value) }
    }

    /// Whether the selected clip was recorded without the pointer, so Studio draws it and the
    /// pointer settings apply.
    var drawsPointer: Bool {
        events.capture.drawsPointer
    }

    func setCursorOverlayEnabled(_ value: Bool) {
        edit { $0.setCursorOverlayEnabled(value) }
    }

    func setCursorOverlaySize(_ value: Double) {
        editCanvasGesture(\.project.overlays.cursor.size) { $0.setCursorOverlaySize(value) }
    }

    func setCursorOverlaySmoothing(_ value: Double) {
        edit { $0.setCursorOverlaySmoothing(value) }
    }

    func setCursorOverlayHideWhenIdle(_ value: Bool) {
        edit { $0.setCursorOverlayHideWhenIdle(value) }
    }

    func setCursorOverlayIdleDelay(_ value: Double) {
        edit { $0.setCursorOverlayIdleDelay(value) }
    }

    func setBrandingEnabled(_ value: Bool) {
        edit { $0.setBrandingEnabled(value) }
    }

    // MARK: - Crops

    func setScreenCropInset(_ edge: StudioCropEdge, to value: Double) {
        edit { $0.setScreenCropInset(edge, to: value) }
    }

    func clearScreenCrop() {
        edit { $0.clearScreenCrop() }
    }

    func setCameraCropInset(_ edge: StudioCropEdge, to value: Double) {
        edit { $0.setCameraCropInset(edge, to: value) }
    }

    func clearCameraCrop() {
        edit { $0.clearCameraCrop() }
    }

    // MARK: - Zooms
    //
    // An index is a zoom's place in `project.zooms`, which is kept in time order. One zoom can be
    // selected. An edit to the selected zoom takes the selection with it, and so does adding a
    // zoom. Through every other edit, and undo and redo, the selection follows its zoom as
    // `StudioEditorModel.zoomIndex(following:from:to:)` finds it, or lets go when the zoom is gone.

    /// Selects a zoom, or none with nil or a place that has no zoom. The playhead stays. A
    /// selected cut or speed change is let go when a zoom is selected.
    func selectZoom(_ index: Int?) {
        setSelectedZoomIndex(index)
        if selectedZoomIndex != nil {
            setSelectedCutIndex(nil)
            setSelectedSpeedIndex(nil)
            setSelectedAnnotationIndex(nil)
            showInspectorPanel(.zoom)
        }
    }

    /// Shows an inspector panel, or the nearest one this recording has. The rail's buttons do
    /// this, and so does taking hold of something a panel edits. Not an edit: Undo leaves it.
    func showInspectorPanel(_ panel: StudioInspectorPanel) {
        revealInspector()
        let resolved = StudioInspectorPanel.resolved(panel, hasCamera: hasCamera)
        if inspectorPanel != resolved {
            if inspectorPanel == .captions, pendingCaptionText != nil { commitCaptionText() }
            inspectorPanel = resolved
        }
    }

    /// Clears the timeline selection without moving the playhead.
    func selectNothing() {
        setSelectedZoomIndex(nil)
        setSelectedCutIndex(nil)
        setSelectedSpeedIndex(nil)
        setSelectedAnnotationIndex(nil)
        if selectedNarrationID != nil { selectedNarrationID = nil }
        if selectedSilenceIndex != nil { selectedSilenceIndex = nil }
    }

    /// Returns true even when editing is blocked so Delete cannot fall through to the plan list.
    @discardableResult
    func deleteSelectedElement(perform: Bool = true) -> Bool {
        if inspectorPanel == .captions, finishedCaptionDraft != nil { return true }
        let action: () -> Void
        if inspectorPanel == .audio, let id = selectedNarrationID {
            action = { self.editNarration(id, remove: true) }
        } else if inspectorPanel == .audio, let index = selectedSilenceIndex {
            action = { self.removeSilence(index) }
        } else if inspectorPanel == .captions, selectedCaptionIndex != nil {
            action = { self.removeSelectedCaption() }
        } else if selectedCutIndex != nil {
            action = { self.removeSelectedCut() }
        } else if selectedZoomIndex != nil {
            action = { self.removeSelectedZoom() }
        } else if selectedSpeedIndex != nil {
            action = { self.removeSelectedSpeed() }
        } else if selectedAnnotationIndex != nil {
            action = { self.removeSelectedAnnotation() }
        } else {
            return false
        }
        if perform, isEditable, !isInGesture, !isChoosingExportOptions, !isChoosingAudioExportOptions {
            action()
        }
        return true
    }

    /// Selects a zoom and moves the playhead to where it has moved in.
    @discardableResult
    func selectAndShowZoom(_ index: Int?) -> Bool {
        guard isEditable, let index, let time = editor?.zoomLookTime(at: index) else { return false }
        selectZoom(index)
        scrub(to: time)
        return true
    }

    /// Selects the zoom after the selected one and shows it. With nothing selected, the zoom at the
    /// playhead or the first one after it. False when there is none.
    @discardableResult
    func selectNextZoom() -> Bool {
        selectAndShowZoom(editor?.zoomIndex(after: selectedZoomIndex, playhead: playhead))
    }

    /// Selects the zoom before the selected one and shows it. With nothing selected, the zoom at
    /// the playhead or the last one before it. False when there is none.
    @discardableResult
    func selectPreviousZoom() -> Bool {
        selectAndShowZoom(editor?.zoomIndex(before: selectedZoomIndex, playhead: playhead))
    }

    /// The Previous zoom button and menu item. The zoom it lands on is read out: neither says
    /// anything of where it lands by itself.
    func showPreviousZoom() {
        if selectPreviousZoom() {
            announceSelectedZoom()
        }
    }

    /// The Next zoom button and menu item. The zoom it lands on is read out.
    func showNextZoom() {
        if selectNextZoom() {
            announceSelectedZoom()
        }
    }

    private func announceSelectedZoom() {
        guard let index = selectedZoomIndex, let zoom = selectedZoom else { return }
        let position = L10n.format("LaneUIZoomPosition", index + 1, zooms.count)
        let scale = StudioEditorModel.zoomScaleText(zoom.scale)
        let range = StudioLaneText.range(zoom.start, zoom.end)
        let detail = zoom.focus.mode == .cursor ? L10n.format("LaneUIZoomFollowing", scale, range)
            : L10n.format("LaneUIZoomDescription", scale, range)
        announce(L10n.format("KeyPrefReferenceLabel", position, zoom.origin == .auto ? L10n.format("LaneUISuggested", detail) : detail))
    }

    /// Adds a zoom at the playhead and selects it. Where a zoom already is, that one is selected
    /// instead. A zoom starts unzoomed, so a paused playhead then moves to where the new zoom has
    /// moved in, which shows what it looks at.
    func addZoomAtPlayhead() {
        guard isEditable else { return }
        let time = playhead
        let recordedEvents = events
        var result = StudioZoomEditResult(changed: false, index: nil)
        editAndSelect { model in
            result = model.addZoom(at: time, events: recordedEvents)
            if let index = result.index {
                return .zoom(index)
            }
            return .follow
        }

        if result.changed {
            announce(L10n.text("ProjectUIZoomAdded"))
            if !isPlaying, let index = result.index, let lookTime = editor?.zoomLookTime(at: index) {
                scrub(to: lookTime)
            }
        } else if result.index != nil {
            announce(L10n.text("ProjectUIZoomExists"))
        } else {
            announce(L10n.text("ProjectUIZoomNoRoom"))
        }
    }

    func removeSelectedZoom() {
        guard let index = selectedZoomIndex else { return }
        let result = editZoom(at: index) { $0.removeZoom(at: index) }
        if result.changed {
            announce(L10n.text("ProjectUIZoomDeleted"))
        }
    }

    /// Moves a zoom's start, from the lane or the inspector, and shows the frame it now starts on.
    /// Returns where the zoom is afterwards.
    @discardableResult
    func setZoomStart(at index: Int, to sourceTime: Double) -> Int? {
        let result = editZoom(at: index) { $0.setZoomStart(at: index, to: sourceTime) }
        if isEditable, let place = result.index, zooms.indices.contains(place) {
            scrub(to: zooms[place].start)
        }
        return result.index
    }

    /// Moves a zoom's end and shows the frame it now ends on. Returns where the zoom is afterwards.
    @discardableResult
    func setZoomEnd(at index: Int, to sourceTime: Double) -> Int? {
        let result = editZoom(at: index) { $0.setZoomEnd(at: index, to: sourceTime) }
        if isEditable, let place = result.index, zooms.indices.contains(place) {
            scrub(to: zooms[place].end)
        }
        return result.index
    }

    /// Moves a whole zoom so it starts at `sourceTime`, keeping its length. The playhead stays.
    /// Returns where the zoom is afterwards.
    @discardableResult
    func moveZoom(at index: Int, to sourceTime: Double) -> Int? {
        editZoom(at: index) { $0.moveZoom(at: index, to: sourceTime) }.index
    }

    func setSelectedZoomStartAtPlayhead() {
        guard let index = selectedZoomIndex else { return }
        setZoomStart(at: index, to: playhead)
    }

    func setSelectedZoomEndAtPlayhead() {
        guard let index = selectedZoomIndex else { return }
        setZoomEnd(at: index, to: playhead)
    }

    /// Moves the selected zoom's start by `seconds`, for the inspector's step buttons.
    func nudgeSelectedZoomStart(by seconds: Double) {
        guard let index = selectedZoomIndex, let zoom = selectedZoom else { return }
        setZoomStart(at: index, to: zoom.start + seconds)
    }

    /// Moves the selected zoom's end by `seconds`, for the inspector's step buttons.
    func nudgeSelectedZoomEnd(by seconds: Double) {
        guard let index = selectedZoomIndex, let zoom = selectedZoom else { return }
        setZoomEnd(at: index, to: zoom.end + seconds)
    }

    func setSelectedZoomScale(_ value: Double) {
        guard let index = selectedZoomIndex else { return }
        editZoom(at: index) { $0.setZoomScale(at: index, to: value) }
    }

    func setSelectedZoomFocusMode(_ mode: StudioZoomFocusMode) {
        guard let index = selectedZoomIndex else { return }
        editZoom(at: index) { $0.setZoomFocusMode(at: index, to: mode) }
    }

    /// Points the selected zoom at a place on its focus pad, from 0 to 1 across and down the pad.
    func setSelectedZoomFocusOnPad(x: Double, y: Double) {
        guard let index = selectedZoomIndex else { return }
        editZoom(at: index) { $0.setZoomFocusOnPad(at: index, x: x, y: y) }
    }

    func setSelectedZoomEaseIn(_ seconds: Double) {
        guard let index = selectedZoomIndex else { return }
        editZoom(at: index) { $0.setZoomEaseIn(at: index, to: seconds) }
    }

    func setSelectedZoomEaseOut(_ seconds: Double) {
        guard let index = selectedZoomIndex else { return }
        editZoom(at: index) { $0.setZoomEaseOut(at: index, to: seconds) }
    }

    /// Replaces the suggested zooms with new ones worked out from the recording's clicks, as one
    /// undo step, and says how many there are. Zooms the user made or changed stay.
    func suggestZooms() {
        guard canSuggestZooms else { return }
        showInspectorPanel(.zoom)
        let recordedEvents = events
        edit { model in
            let suggestions = StudioLayoutResolver.suggestZooms(project: model.project, events: recordedEvents)
            model.applyZoomSuggestions(suggestions)
        }
        switch editor?.suggestedZoomCount ?? 0 {
        case ...0: announce(L10n.text("ProjectUINoZoomSuggestions"))
        case 1: announce(L10n.text("ProjectUIOneZoomSuggestion"))
        case let count: announce(L10n.format("ProjectUIZoomSuggestions", count))
        }
    }

    /// Removes the suggested zooms, as one undo step.
    func removeZoomSuggestions() {
        guard isEditable, hasSuggestedZooms else { return }
        edit { $0.applyZoomSuggestions([]) }
        announce(L10n.text("ProjectUIZoomSuggestionsRemoved"))
    }

    // MARK: - Cuts
    //
    // An index is a cut's place in `project.edits.cuts`, which is kept in time order. One cut can
    // be selected, in place of a zoom. An edit to the selected cut takes the selection with it,
    // and so does adding a cut. Through every other edit, and undo and redo, the selection follows
    // its cut as `StudioEditorModel.cutIndex(following:from:to:)` finds it, or lets go when the
    // cut is gone.

    var cuts: [StudioTimeRange] { project?.edits.cuts ?? [] }

    var selectedCut: StudioTimeRange? {
        guard let index = selectedCutIndex, cuts.indices.contains(index) else { return nil }
        return cuts[index]
    }

    /// Whether adding a cut at the playhead has a cut to answer with: one fits there, or one is
    /// already there to select.
    var canAddCutAtPlayhead: Bool { isEditable && (editor?.canAddCut(at: playhead) ?? false) }

    /// Selects a cut, or none with nil or a place that has no cut. The playhead stays. A selected
    /// zoom or speed change is let go when a cut is selected.
    func selectCut(_ index: Int?) {
        setSelectedCutIndex(index)
        if selectedCutIndex != nil {
            setSelectedZoomIndex(nil)
            setSelectedSpeedIndex(nil)
            setSelectedAnnotationIndex(nil)
            showInspectorPanel(.cut)
        }
    }

    /// Selects a cut and moves the playhead to where it starts, on the first picture the video
    /// leaves out.
    @discardableResult
    func selectAndShowCut(_ index: Int?) -> Bool {
        guard isEditable, let index, cuts.indices.contains(index) else { return false }
        selectCut(index)
        scrub(to: cuts[index].start)
        return true
    }

    /// Selects the cut after the selected one and shows it. With nothing selected, the cut at the
    /// playhead or the first one after it. False when there is none.
    @discardableResult
    func selectNextCut() -> Bool {
        selectAndShowCut(editor?.cutIndex(after: selectedCutIndex, playhead: playhead))
    }

    /// Selects the cut before the selected one and shows it. With nothing selected, the cut at the
    /// playhead or the last one before it. False when there is none.
    @discardableResult
    func selectPreviousCut() -> Bool {
        selectAndShowCut(editor?.cutIndex(before: selectedCutIndex, playhead: playhead))
    }

    /// The Previous cut button and menu item. The cut it lands on is read out: neither says
    /// anything of where it lands by itself.
    func showPreviousCut() {
        if selectPreviousCut() {
            announceSelectedCut()
        }
    }

    /// The Next cut button and menu item. The cut it lands on is read out.
    func showNextCut() {
        if selectNextCut() {
            announceSelectedCut()
        }
    }

    private func announceSelectedCut() {
        guard let index = selectedCutIndex, let cut = selectedCut else { return }
        let position = L10n.format("LaneUICutPosition", index + 1, cuts.count)
        announce(L10n.format("KeyPrefReferenceLabel", position, StudioLaneText.range(cut.start, cut.end)))
    }

    /// Adds a cut at the playhead and selects it. Where a cut already is, that one is selected
    /// instead. The playhead stays where the cut starts.
    func addCutAtPlayhead() {
        guard isEditable else { return }
        let time = playhead
        var result = StudioCutEditResult(changed: false, index: nil)
        editAndSelect { model in
            result = model.addCut(at: time)
            if let index = result.index {
                return .cut(index)
            }
            return .follow
        }

        if result.changed {
            announce(L10n.text("ProjectUICutAdded"))
        } else if result.index != nil {
            announce(L10n.text("ProjectUICutExists"))
        } else {
            announce(L10n.text("ProjectUICutNoRoom"))
        }
    }

    /// Deletes the selected cut, which puts its stretch back into the video.
    func removeSelectedCut() {
        guard let index = selectedCutIndex else { return }
        let result = editCut(at: index) { $0.removeCut(at: index) }
        if result.changed {
            announce(L10n.text("ProjectUICutDeleted"))
        }
    }

    /// Moves a cut's start, from the lane or the inspector, and shows the picture there, which is
    /// the first one the video leaves out. Returns where the cut is afterwards.
    @discardableResult
    func setCutStart(at index: Int, to sourceTime: Double) -> Int? {
        let result = editCut(at: index) { $0.setCutStart(at: index, to: sourceTime) }
        if isEditable, let place = result.index, cuts.indices.contains(place) {
            scrub(to: cuts[place].start)
        }
        return result.index
    }

    /// Moves a cut's end and shows the picture there, which is the one the video picks up again
    /// with. Returns where the cut is afterwards.
    @discardableResult
    func setCutEnd(at index: Int, to sourceTime: Double) -> Int? {
        let result = editCut(at: index) { $0.setCutEnd(at: index, to: sourceTime) }
        if isEditable, let place = result.index, cuts.indices.contains(place) {
            scrub(to: cuts[place].end)
        }
        return result.index
    }

    /// Moves a whole cut so it starts at `sourceTime`, keeping its length. The playhead stays.
    /// Returns where the cut is afterwards.
    @discardableResult
    func moveCut(at index: Int, to sourceTime: Double) -> Int? {
        editCut(at: index) { $0.moveCut(at: index, to: sourceTime) }.index
    }

    /// Starts the selected cut at the playhead. The playhead stays where it is.
    func setSelectedCutStartAtPlayhead() {
        guard let index = selectedCutIndex else { return }
        let time = playhead
        editCut(at: index) { $0.setCutStart(at: index, to: time) }
    }

    /// Ends the selected cut at the playhead. The playhead stays where it is.
    func setSelectedCutEndAtPlayhead() {
        guard let index = selectedCutIndex else { return }
        let time = playhead
        editCut(at: index) { $0.setCutEnd(at: index, to: time) }
    }

    /// Moves the selected cut's start by `seconds`, for the inspector's step buttons.
    func nudgeSelectedCutStart(by seconds: Double) {
        guard let index = selectedCutIndex, let cut = selectedCut else { return }
        setCutStart(at: index, to: cut.start + seconds)
    }

    /// Moves the selected cut's end by `seconds`, for the inspector's step buttons.
    func nudgeSelectedCutEnd(by seconds: Double) {
        guard let index = selectedCutIndex, let cut = selectedCut else { return }
        setCutEnd(at: index, to: cut.end + seconds)
    }

    // MARK: - Speed
    //
    // An index is a speed change's place in `project.edits.speed`, which is kept in time order.
    // One speed change can be selected, in place of a zoom or a cut. An edit to the selected one
    // takes the selection with it, and so does adding one. Through every other edit, and undo and
    // redo, the selection follows its speed change as
    // `StudioEditorModel.speedIndex(following:from:to:)` finds it, or lets go when it is gone.
    //
    // While playing, the preview goes through a speed change at its rate and without sound, as
    // the export does. See `applySpeedAndSound(at:)`.

    var speedChanges: [StudioSpeedRange] { project?.edits.speed ?? [] }

    var selectedSpeed: StudioSpeedRange? {
        guard let index = selectedSpeedIndex, speedChanges.indices.contains(index) else { return nil }
        return speedChanges[index]
    }

    /// Whether adding a speed change at the playhead has one to answer with: one fits there, or
    /// one is already there to select.
    var canAddSpeedAtPlayhead: Bool { isEditable && (editor?.canAddSpeed(at: playhead) ?? false) }

    /// Selects a speed change, or none with nil or a place that has none. The playhead stays. A
    /// selected zoom or cut is let go when a speed change is selected.
    func selectSpeed(_ index: Int?) {
        setSelectedSpeedIndex(index)
        if selectedSpeedIndex != nil {
            setSelectedAnnotationIndex(nil)
            setSelectedZoomIndex(nil)
            setSelectedCutIndex(nil)
            showInspectorPanel(.speed)
        }
    }

    /// Selects a speed change and moves the playhead to where it starts, on the first picture
    /// that plays at the other speed.
    @discardableResult
    func selectAndShowSpeed(_ index: Int?) -> Bool {
        guard isEditable, let index, speedChanges.indices.contains(index) else { return false }
        selectSpeed(index)
        scrub(to: speedChanges[index].start)
        return true
    }

    /// Selects the speed change after the selected one and shows it. With nothing selected, the
    /// one at the playhead or the first one after it. False when there is none.
    @discardableResult
    func selectNextSpeed() -> Bool {
        selectAndShowSpeed(editor?.speedIndex(after: selectedSpeedIndex, playhead: playhead))
    }

    /// Selects the speed change before the selected one and shows it. With nothing selected, the
    /// one at the playhead or the last one before it. False when there is none.
    @discardableResult
    func selectPreviousSpeed() -> Bool {
        selectAndShowSpeed(editor?.speedIndex(before: selectedSpeedIndex, playhead: playhead))
    }

    /// The Previous speed change button and menu item. The one it lands on is read out: neither
    /// says anything of where it lands by itself.
    func showPreviousSpeed() {
        if selectPreviousSpeed() {
            announceSelectedSpeed()
        }
    }

    /// The Next speed change button and menu item. The one it lands on is read out.
    func showNextSpeed() {
        if selectNextSpeed() {
            announceSelectedSpeed()
        }
    }

    private func announceSelectedSpeed() {
        guard let index = selectedSpeedIndex, let speed = selectedSpeed else { return }
        let position = L10n.format("LaneUISpeedPosition", index + 1, speedChanges.count)
        let detail = L10n.format("LaneUISpeedDescription", StudioEditorModel.speedRateText(speed.rate), StudioLaneText.range(speed.start, speed.end))
        announce(L10n.format("KeyPrefReferenceLabel", position, detail))
    }

    /// Adds a speed change at the playhead and selects it. Where one already is, that one is
    /// selected instead. The playhead stays where it starts.
    func addSpeedAtPlayhead() {
        guard isEditable else { return }
        let time = playhead
        var result = StudioSpeedEditResult(changed: false, index: nil)
        editAndSelect { model in
            result = model.addSpeed(at: time)
            if let index = result.index {
                return .speed(index)
            }
            return .follow
        }

        if result.changed {
            announce(L10n.text("ProjectUISpeedAdded"))
        } else if result.index != nil {
            announce(L10n.text("ProjectUISpeedExists"))
        } else {
            announce(L10n.text("ProjectUISpeedNoRoom"))
        }
    }

    /// Deletes the selected speed change, so its stretch plays at the recording's own speed again.
    func removeSelectedSpeed() {
        guard let index = selectedSpeedIndex else { return }
        let result = editSpeed(at: index) { $0.removeSpeed(at: index) }
        if result.changed {
            announce(L10n.text("ProjectUISpeedDeleted"))
        }
    }

    /// Moves a speed change's start, from the lane or the inspector, and shows the picture there,
    /// which is the first one that plays at the other speed. Returns where it is afterwards.
    @discardableResult
    func setSpeedStart(at index: Int, to sourceTime: Double) -> Int? {
        let result = editSpeed(at: index) { $0.setSpeedStart(at: index, to: sourceTime) }
        if isEditable, let place = result.index, speedChanges.indices.contains(place) {
            scrub(to: speedChanges[place].start)
        }
        return result.index
    }

    /// Moves a speed change's end and shows the picture there, which is the first one at the
    /// recording's own speed again. Returns where it is afterwards.
    @discardableResult
    func setSpeedEnd(at index: Int, to sourceTime: Double) -> Int? {
        let result = editSpeed(at: index) { $0.setSpeedEnd(at: index, to: sourceTime) }
        if isEditable, let place = result.index, speedChanges.indices.contains(place) {
            scrub(to: speedChanges[place].end)
        }
        return result.index
    }

    /// Moves a whole speed change so it starts at `sourceTime`, keeping its length and its rate.
    /// The playhead stays. Returns where it is afterwards.
    @discardableResult
    func moveSpeed(at index: Int, to sourceTime: Double) -> Int? {
        editSpeed(at: index) { $0.moveSpeed(at: index, to: sourceTime) }.index
    }

    /// Sets how fast the selected speed change plays. The playhead stays.
    func setSelectedSpeedRate(_ rate: Double) {
        guard let index = selectedSpeedIndex else { return }
        editSpeed(at: index) { $0.setSpeedRate(at: index, to: rate) }
    }

    /// Starts the selected speed change at the playhead. The playhead stays where it is.
    func setSelectedSpeedStartAtPlayhead() {
        guard let index = selectedSpeedIndex else { return }
        let time = playhead
        editSpeed(at: index) { $0.setSpeedStart(at: index, to: time) }
    }

    /// Ends the selected speed change at the playhead. The playhead stays where it is.
    func setSelectedSpeedEndAtPlayhead() {
        guard let index = selectedSpeedIndex else { return }
        let time = playhead
        editSpeed(at: index) { $0.setSpeedEnd(at: index, to: time) }
    }

    /// Moves the selected speed change's start by `seconds`, for the inspector's step buttons.
    func nudgeSelectedSpeedStart(by seconds: Double) {
        guard let index = selectedSpeedIndex, let speed = selectedSpeed else { return }
        setSpeedStart(at: index, to: speed.start + seconds)
    }

    /// Moves the selected speed change's end by `seconds`, for the inspector's step buttons.
    func nudgeSelectedSpeedEnd(by seconds: Double) {
        guard let index = selectedSpeedIndex, let speed = selectedSpeed else { return }
        setSpeedEnd(at: index, to: speed.end + seconds)
    }

    // MARK: - Annotations
    //
    // An index is an annotation's place in `project.overlays.annotations`, the order they are drawn
    // in. One can be selected, in place of a zoom, a cut, or a speed change. Through an edit that
    // does not say, and undo and redo, the selection follows its annotation by its id.

    var annotations: [StudioAnnotation] { project?.overlays.annotations ?? [] }

    var selectedAnnotation: StudioAnnotation? {
        guard let index = selectedAnnotationIndex, annotations.indices.contains(index) else { return nil }
        return annotations[index]
    }

    var canAddAnnotation: Bool { isEditable && (editor?.canAddAnnotation ?? false) }

    var canSelectPreviousAnnotation: Bool {
        isEditable && editor?.annotationIndex(before: selectedAnnotationIndex, sourceTime: playhead) != nil
    }

    var canSelectNextAnnotation: Bool {
        isEditable && editor?.annotationIndex(after: selectedAnnotationIndex, sourceTime: playhead) != nil
    }

    /// Selects an annotation, or none with nil. The playhead stays. What else was selected is let
    /// go, and the inspector shows the Annotate panel.
    func selectAnnotation(_ index: Int?) {
        if index != selectedAnnotationIndex { endAnnotationColorChoice() }
        setSelectedAnnotationIndex(index)
        if selectedAnnotationIndex != nil {
            setSelectedZoomIndex(nil)
            setSelectedCutIndex(nil)
            setSelectedSpeedIndex(nil)
            showInspectorPanel(.annotate)
        }
    }

    /// Lets go of the selected annotation, as Esc and a click on the picture away from it do.
    /// Nothing else is selected in its place, and the project is not edited. False when no
    /// annotation was selected, or while the project cannot be edited, as during an export.
    @discardableResult
    func deselectAnnotation() -> Bool {
        guard isEditable, selectedAnnotationIndex != nil else { return false }
        selectAnnotation(nil)
        return true
    }

    /// Selects an annotation and moves the playhead to where it starts.
    @discardableResult
    func selectAndShowAnnotation(_ index: Int?) -> Bool {
        guard isEditable, let index, annotations.indices.contains(index) else { return false }
        selectAnnotation(index)
        scrub(to: annotations[index].start)
        return true
    }

    /// Selects an annotation from the panel's list, and moves the playhead to where it starts when
    /// it would not be on the picture otherwise.
    func selectAnnotationInView(_ index: Int) {
        guard annotations.indices.contains(index) else { return }
        let annotation = annotations[index]
        if annotation.start <= playhead, playhead < annotation.end {
            selectAnnotation(index)
        } else {
            selectAndShowAnnotation(index)
        }
    }

    func showPreviousAnnotation() {
        if selectAndShowAnnotation(editor?.annotationIndex(before: selectedAnnotationIndex, sourceTime: playhead)) {
            announceSelectedAnnotation()
        }
    }

    func showNextAnnotation() {
        if selectAndShowAnnotation(editor?.annotationIndex(after: selectedAnnotationIndex, sourceTime: playhead)) {
            announceSelectedAnnotation()
        }
    }

    private func announceSelectedAnnotation() {
        guard let index = selectedAnnotationIndex, let annotation = selectedAnnotation else { return }
        let position = L10n.format("MarkUIPosition", index + 1, annotations.count)
        var name = spokenAnnotationName(annotation.kind)
        if annotation.kind == StudioAnnotationKind.magnify {
            name = L10n.format("MarkUILensLabel", name, StudioEditorModel.zoomScaleText(Double(annotation.lens.zoom)))
        } else if !StudioAnnotationKind.isStroke(annotation.kind), annotation.kind != StudioAnnotationKind.pointer,
                  !StudioAnnotationKind.isArea(annotation.kind) {
            let words = annotation.text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            if !words.isEmpty {
                let snippet = words.count > 24 ? String(words.prefix(24)).trimmingCharacters(in: .whitespaces) + "…" : words
                name = L10n.format("AgentPrefScopeName", name, snippet)
            }
        }
        let detail = L10n.format("MarkUIAnnotationRange", name, annotation.start.isFinite ? annotation.start : 0,
                                 annotation.end.isFinite ? annotation.end : 0)
        announce(L10n.format("KeyPrefReferenceLabel", position, detail))
    }

    private func spokenAnnotationName(_ kind: String) -> String {
        if let shape = StudioAnnotationKind.shapeKind(kind) { return shape.label }
        switch kind {
        case StudioAnnotationKind.arrow: return L10n.text("EditorArrow")
        case StudioAnnotationKind.line: return L10n.text("EditorLine")
        case StudioAnnotationKind.pointer: return L10n.text("MarkUIMousePointer")
        case StudioAnnotationKind.callout: return L10n.text("EditorCallout")
        case StudioAnnotationKind.text: return L10n.text("StudioLabelText")
        case StudioAnnotationKind.redact: return L10n.text("MarkUIRedaction")
        case StudioAnnotationKind.emoji: return L10n.text("StudioLabelEmoji")
        case StudioAnnotationKind.magnify: return L10n.text("EditorMagnify")
        case StudioAnnotationKind.spotlight: return L10n.text("StudioSpotlight")
        case StudioAnnotationKind.image: return L10n.text("StudioLabelImage")
        case StudioAnnotationKind.video: return L10n.text("LibraryVideo")
        default: return L10n.text("MarkUIAnnotation")
        }
    }

    /// Says why a spotlight was not added, moved or copied: another one shows at that time.
    private func reportSpotlightOverlap() {
        let message = L10n.text("StudioSpotlightOverlap")
        annotationClipboardNotice = message
        announce(message)
    }

    /// Adds an annotation at the playhead, on top of the others, and selects it. The playhead stays.
    /// A pointer looks as `pointerStyle` says.
    func addAnnotationAtPlayhead(kind: String, pointerStyle: PointerAnnotationStyle = .arrow) {
        guard isEditable, let frameDuration = player?.currentItem?.videoComposition?.frameDuration else { return }
        let time = annotationStartAtPlayhead(frameDuration: frameDuration)
        let recordedEvents = events
        var result = StudioAnnotationEditResult(changed: false, index: nil)
        editAndSelect { model in
            result = model.addAnnotation(kind: kind, at: time, events: recordedEvents, pointerStyle: pointerStyle)
            if let index = result.index {
                return .annotation(index)
            }
            return .follow
        }
        if result.spotlightOverlap {
            reportSpotlightOverlap()
            return
        }
        announce(result.changed ? L10n.format("ProjectUIAnnotationAdded", spokenAnnotationName(kind)) : L10n.text("ProjectUIAnnotationNoRoom"))
    }

    func chooseAnnotationImage() {
        guard isEditable, let directory = paths?.projectDirectory, let projectID = manifest?.id else { return }
        pause()
        let panel = NSOpenPanel()
        panel.title = L10n.text("ProjectUIChooseImage")
        panel.prompt = L10n.text("ProjectUIAddImage")
        panel.allowedContentTypes = [.png, .jpeg, .heic, UTType("org.webmproject.webp")].compactMap { $0 }
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        guard panel.runModal() == .OK, let url = panel.url else { return }

        busyMessage = L10n.text("ProjectUIAddingImage")
        Task { [weak self] in
            let result: Result<(source: StudioOverlaySource, copiedNewFile: Bool), Error> =
                await Task.detached(priority: .userInitiated) {
                let hasAccess = url.startAccessingSecurityScopedResource()
                defer { if hasAccess { url.stopAccessingSecurityScopedResource() } }
                return Result { try StudioAnnotationImageImporter.importImageWithReceipt(from: url, into: directory) }
            }.value
            self?.addMediaOverlay(result, kind: StudioAnnotationKind.image, projectID: projectID, directory: directory)
        }
    }

    /// Adds a muted video overlay (section 6.10 of the format), copied into the project first.
    func chooseAnnotationVideo() {
        guard isEditable, let directory = paths?.projectDirectory, let projectID = manifest?.id else { return }
        pause()
        let panel = NSOpenPanel()
        panel.title = L10n.text("ProjectUIChooseVideo")
        panel.prompt = L10n.text("ProjectUIAddVideo")
        panel.allowedContentTypes = [.mpeg4Movie, .quickTimeMovie, UTType("com.apple.m4v-video")].compactMap { $0 }
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        guard panel.runModal() == .OK, let url = panel.url else { return }

        busyMessage = L10n.text("ProjectUIAddingVideo")
        Task { [weak self] in
            let result: Result<(source: StudioOverlaySource, copiedNewFile: Bool), Error> =
                await Task.detached(priority: .userInitiated) {
                let hasAccess = url.startAccessingSecurityScopedResource()
                defer { if hasAccess { url.stopAccessingSecurityScopedResource() } }
                do {
                    return .success((try await StudioAnnotationVideoImporter.importVideo(from: url, into: directory), true))
                } catch {
                    return .failure(error)
                }
            }.value
            self?.addMediaOverlay(result, kind: StudioAnnotationKind.video, projectID: projectID, directory: directory)
        }
    }

    private func addMediaOverlay(
        _ result: Result<(source: StudioOverlaySource, copiedNewFile: Bool), Error>,
        kind: String,
        projectID: String,
        directory: URL
    ) {
        busyMessage = nil
        let isVideo = kind == StudioAnnotationKind.video
        do {
            let imported = try result.get()
            let source = imported.source
            guard isEditable, let frameDuration = player?.currentItem?.videoComposition?.frameDuration else {
                discardUnreferencedMediaOverlay(source, projectID: projectID, directory: directory,
                                                copiedNewFile: imported.copiedNewFile)
                SaveService.shared.showError(isVideo ? L10n.text("ProjectUIVideoCopyChanged") : L10n.text("ProjectUIImageCopyChanged"))
                return
            }
            let time = annotationStartAtPlayhead(frameDuration: frameDuration)
            let recordedEvents = events
            guard (manifest?.schemaVersion ?? 1) >= 2 else {
                addMediaOverlayToSingleRecording(source, kind: kind, at: time, events: recordedEvents,
                                                 projectID: projectID, directory: directory,
                                                 copiedNewFile: imported.copiedNewFile)
                return
            }
            var added = StudioAnnotationEditResult(changed: false, index: nil)
            editAndSelect { model in
                added = model.addAnnotation(kind: kind, at: time, events: recordedEvents, mediaSource: source)
                return .annotation(added.index)
            }
            guard added.changed,
                  manifest?.overlaySources?.contains(where: { $0.id == source.id }) == true else {
                discardUnreferencedMediaOverlay(source, projectID: projectID, directory: directory,
                                                copiedNewFile: imported.copiedNewFile)
                if added.changed {
                    SaveService.shared.showError(isVideo ? L10n.text("ProjectUIVideoChangedAdding") : L10n.text("ProjectUIImageChangedAdding"))
                } else {
                    SaveService.shared.showError(isVideo ? L10n.text("ProjectUINoVideoRoom") : L10n.text("ProjectUINoImageRoom"))
                }
                return
            }
            announce(L10n.format("ProjectUIAnnotationAdded", spokenAnnotationName(kind)))
        } catch {
            SaveService.shared.showError(isVideo ? L10n.format("ProjectUIVideoOverlayError", error.studioDisplayMessage)
                : L10n.format("ProjectUIImageOverlayError", error.studioDisplayMessage))
        }
    }

    private func discardUnreferencedMediaOverlay(
        _ source: StudioOverlaySource,
        projectID: String,
        directory: URL,
        copiedNewFile: Bool
    ) {
        guard let current = manifest, current.id == projectID,
              paths?.projectDirectory.standardizedFileURL == directory.standardizedFileURL,
              copiedNewFile,
              StudioJSON.isPlainFileName(source.file),
              !(current.overlaySources ?? []).contains(where: { $0.file == source.file }) else { return }
        let annotations = current.overlays.annotations
            + (current.timeline?.clips ?? []).flatMap { $0.overlays?.annotations ?? [] }
            + (current.plan?.segments ?? []).flatMap(\.takes).flatMap { $0.clips ?? [] }
                .flatMap { $0.overlays?.annotations ?? [] }
        guard !annotations.contains(where: { $0.mediaSourceId == source.id }) else { return }
        let file = directory.appendingPathComponent(source.file)
        guard let values = try? file.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey]),
              values.isRegularFile == true, values.isSymbolicLink == false else { return }
        try? FileManager.default.removeItem(at: file)
    }

    /// An image or a video needs a timeline project of version 4 (section 6.10 of the format), so
    /// a single recording becomes a one-clip timeline first, as adding a clip would make it, in the
    /// same undo step and without asking. The clip plays its recording from the start, so `time`,
    /// in the recording's time, stays where it is.
    private func addMediaOverlayToSingleRecording(
        _ source: StudioOverlaySource,
        kind: String,
        at time: Double,
        events: StudioEvents?,
        projectID: String,
        directory: URL,
        copiedNewFile: Bool
    ) {
        let shown = playhead
        let isVideo = kind == StudioAnnotationKind.video
        let task = runAssembly(message: isVideo ? L10n.text("ProjectUIAddingVideo") : L10n.text("ProjectUIAddingImage"), didCommit: { [self] in
            seek(to: shown)
            selectAnnotation(annotations.lastIndex { $0.mediaSourceId == source.id })
            announce(L10n.format("ProjectUIAnnotationAdded", spokenAnnotationName(kind)))
        }, didFail: { [self] in
            discardUnreferencedMediaOverlay(source, projectID: projectID, directory: directory,
                                            copiedNewFile: copiedNewFile)
        }) { [self] destination in
            let prepared = try await store.prepareTimelineBase(destination: destination)
            guard let clipID = prepared.base.timeline?.clips.first?.id else {
                throw StudioEditorInputError(isVideo ? L10n.text("ProjectUINoVideoForVideo") : L10n.text("ProjectUINoVideoForImage"))
            }
            var converted = StudioEditorModel(project: prepared.base)
            converted.selectClip(id: clipID)
            guard converted.addAnnotation(kind: kind, at: time, events: events, mediaSource: source).changed else {
                throw StudioEditorInputError(isVideo ? L10n.text("ProjectUINoVideoRoom") : L10n.text("ProjectUINoImageRoom"))
            }
            return (converted.manifest, clipID, [prepared])
        }
        if task == nil {
            discardUnreferencedMediaOverlay(source, projectID: projectID, directory: directory,
                                            copiedNewFile: copiedNewFile)
            SaveService.shared.showError(isVideo ? L10n.text("ProjectUIVideoNotReady") : L10n.text("ProjectUIImageNotReady"))
        }
    }

    /// Where an annotation added or pasted at the playhead starts: where the frame in view does,
    /// never after the playhead. A timeline's player shows frames of the project, not of the
    /// selected clip's recording.
    private func annotationStartAtPlayhead(frameDuration: CMTime) -> Double {
        if let id = selectedClipID, let map = timelineMap, frameDuration.value > 0,
           let start = map.shownFrameStart(clipID: id, sourceTime: playhead,
                                           framesPerSecond: Double(frameDuration.timescale) / Double(frameDuration.value)) {
            return start
        }
        return StudioPlayback.frameTime(at: playhead, frameDuration: frameDuration)
    }

    func removeSelectedAnnotation() {
        guard let index = selectedAnnotationIndex else { return }
        if editAnnotation(at: index, { $0.removeAnnotation(at: index) }).changed {
            announce(L10n.text("ProjectUIAnnotationDeleted"))
        }
    }

    /// Moves when an annotation starts, and shows the first picture that has it.
    @discardableResult
    func setAnnotationStart(at index: Int, to sourceTime: Double) -> Int? {
        let result = editAnnotation(at: index) { $0.setAnnotationStart(at: index, to: sourceTime) }
        if isEditable, let place = result.index, annotations.indices.contains(place) {
            scrub(to: annotations[place].start)
        }
        return result.index
    }

    /// Moves when an annotation ends, and shows the last picture that has it.
    @discardableResult
    func setAnnotationEnd(at index: Int, to sourceTime: Double) -> Int? {
        let result = editAnnotation(at: index) { $0.setAnnotationEnd(at: index, to: sourceTime) }
        if isEditable, let place = result.index, annotations.indices.contains(place), let editor {
            scrub(to: max(annotations[place].start, annotations[place].end - editor.frameDuration))
        }
        return result.index
    }

    /// Moves a whole annotation so it starts at `sourceTime`. The playhead stays.
    @discardableResult
    func moveAnnotation(at index: Int, to sourceTime: Double) -> Int? {
        editAnnotation(at: index) { $0.moveAnnotation(at: index, to: sourceTime) }.index
    }

    func nudgeSelectedAnnotationStart(by seconds: Double) {
        guard let index = selectedAnnotationIndex, let annotation = selectedAnnotation else { return }
        setAnnotationStart(at: index, to: annotation.start + seconds)
    }

    func nudgeSelectedAnnotationEnd(by seconds: Double) {
        guard let index = selectedAnnotationIndex, let annotation = selectedAnnotation else { return }
        setAnnotationEnd(at: index, to: annotation.end + seconds)
    }

    func setSelectedAnnotationStartAtPlayhead() {
        guard let index = selectedAnnotationIndex else { return }
        let time = playhead
        editAnnotation(at: index) { $0.setAnnotationStart(at: index, to: time) }
    }

    func setSelectedAnnotationEndAtPlayhead() {
        guard let index = selectedAnnotationIndex else { return }
        let time = playhead
        editAnnotation(at: index) { $0.setAnnotationEnd(at: index, to: time) }
    }

    func setSelectedAnnotationText(_ text: String) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationText(at: index, to: text) }
    }

    /// The text field has lost the focus: what is typed from now on is another undo step.
    func endAnnotationTyping() {
        editor?.endAnnotationTyping()
    }

    func setSelectedAnnotationStyle(_ style: StudioAnnotationStyle) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationStyle(at: index, to: style) }
    }

    /// A color has been chosen: the next one is another undo step.
    func endAnnotationColorChoice() {
        editor?.endAnnotationColorChoice()
    }

    func setSelectedAnnotationFill(_ color: Color) {
        guard let index = selectedAnnotationIndex else { return }
        let hex = Self.hexString(for: color)
        editAnnotation(at: index) { $0.setAnnotationFill(at: index, to: hex) }
    }

    func setSelectedAnnotationGradient(_ paint: MarkGradient?, inside: Bool) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationGradient(at: index, to: paint, inside: inside) }
    }

    func setSelectedAnnotationTextColor(_ color: Color) {
        guard let index = selectedAnnotationIndex else { return }
        let hex = Self.hexString(for: color)
        editAnnotation(at: index) { $0.setAnnotationTextColor(at: index, to: hex) }
    }

    func setSelectedAnnotationScale(_ scale: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationScale(at: index, to: scale) }
    }

    func setSelectedAnnotationLens(zoom: Double? = nil, diameter: Double? = nil, glassOptics: Bool? = nil) {
        guard let index = selectedAnnotationIndex else { return }
        if let glassOptics {
            editAnnotation(at: index) { $0.setAnnotationLens(at: index, zoom: zoom, diameter: diameter, glassOptics: glassOptics) }
        } else {
            editAnnotationGesture(at: index) { $0.setAnnotationLens(at: index, zoom: zoom, diameter: diameter) }
        }
    }

    func setSelectedAnnotationArrowBend(_ bend: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationArrowBend(at: index, to: bend) }
    }

    func setSelectedAnnotationRotation(_ rotation: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationRotation(at: index, to: rotation) }
    }

    func transformAnnotation(at index: Int, from start: StudioAnnotation, part: StudioAnnotationPart,
                             anchor: StudioAnnotationPoint, pressed: StudioAnnotationPoint, current: StudioAnnotationPoint) {
        guard let move = StudioAnnotationGeometry.transform(start, part: part, anchor: anchor, pressed: pressed, current: current) else { return }
        editAnnotationGesture(at: index) { $0.moveAnnotation(at: index, to: move) }
    }

    /// The width and height of the selected rectangle, ellipse, or redaction, normalized.
    func setSelectedAnnotationSize(width: Double, height: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationSize(at: index, width: width, height: height) }
    }

    var selectedImageNormalizedHeightPerWidth: Double? {
        guard let index = selectedAnnotationIndex else { return nil }
        return editor?.mediaHeightPerWidth(forAnnotationAt: index)
    }

    func setSelectedImageWidth(_ width: Double) {
        guard let index = selectedAnnotationIndex, selectedImageNormalizedHeightPerWidth != nil, width.isFinite else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationMediaWidth(at: index, to: width) }
    }

    func setSelectedAnnotationCornerRadius(_ radius: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationCornerRadius(at: index, to: radius) }
    }

    /// Fills the inside of the selected rectangle or ellipse with `color`, or empties it with nil.
    func setSelectedAnnotationShapeFill(_ color: Color?) {
        guard let index = selectedAnnotationIndex else { return }
        let hex = color.map { Self.hexString(for: $0) } ?? ""
        editAnnotation(at: index) { $0.setAnnotationShapeFill(at: index, to: hex) }
    }

    func setSelectedAnnotationShapeFillOpacity(_ opacity: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationShapeFillOpacity(at: index, to: opacity) }
    }

    /// How opaque the selected text box's fill, or the whole of a pointer or a line, is; a text box's text stays opaque.
    func setSelectedAnnotationFillOpacity(_ opacity: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationFillOpacity(at: index, to: opacity) }
    }

    func setSelectedAnnotationMediaOpacity(_ opacity: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationMediaOpacity(at: index, to: opacity) }
    }

    func setSelectedSpotlightShape(_ shape: StudioSpotlightShape) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationSpotlightShape(at: index, to: shape) }
    }

    func setSelectedSpotlightColor(_ color: Color) {
        guard let index = selectedAnnotationIndex else { return }
        let hex = Self.hexString(for: color)
        editAnnotation(at: index) { $0.setAnnotationSpotlightColor(at: index, to: hex) }
    }

    /// How strongly the selected spotlight tints. A slider drags it on the gesture path.
    func setSelectedSpotlightOpacity(_ opacity: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationSpotlightOpacity(at: index, to: opacity) }
    }

    func setSelectedSpotlightIncludeBackground(_ includes: Bool) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationSpotlightIncludeBackground(at: index, to: includes) }
    }

    /// How long the selected annotation fades in, in seconds; 0 is no fade. A slider drags it on
    /// the gesture path, and a switch sets it in one edit.
    func setSelectedAnnotationFadeIn(_ seconds: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationFadeIn(at: index, to: seconds) }
    }

    func setSelectedAnnotationFadeOut(_ seconds: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationFadeOut(at: index, to: seconds) }
    }

    /// How long a fade switched on in the inspector lasts: the project's default for new marks
    /// when it has one, or half a second.
    var newAnnotationFadeIn: Double {
        StudioMarkDefaults.clampedFade(project?.canvas.markDefaults.fadeIn) ?? StudioAnnotationFade.defaultLength
    }

    var newAnnotationFadeOut: Double {
        StudioMarkDefaults.clampedFade(project?.canvas.markDefaults.fadeOut) ?? StudioAnnotationFade.defaultLength
    }

    /// The length of the selected video annotation's file, when one is selected.
    var selectedVideoDuration: Double? {
        guard let index = selectedAnnotationIndex else { return nil }
        return editor?.videoSource(forAnnotationAt: index)?.playableDuration
    }

    /// Where the selected video starts playing in its file. A slider drags it on the gesture path.
    func setSelectedAnnotationMediaStart(_ seconds: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationMediaStart(at: index, to: seconds) }
    }

    func setSelectedAnnotationMediaLoop(_ loops: Bool) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationMediaLoop(at: index, to: loops) }
    }

    func setSelectedAnnotationPointerStyle(_ style: PointerAnnotationStyle) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationPointerStyle(at: index, to: style) }
    }

    /// Makes the selected text box a callout, or the callout a text box, keeping its box where it is.
    func setSelectedAnnotationKind(_ kind: String) {
        guard let index = selectedAnnotationIndex else { return }
        let time = playhead
        let recordedEvents = events
        editAnnotation(at: index) { $0.setAnnotationKind(at: index, to: kind, time: time, events: recordedEvents) }
    }

    /// Gives the selected text box or callout the look chosen in "Callout style": none, a text box,
    /// or a callout of a shape, keeping its text, colors and where it is.
    func setSelectedAnnotationCalloutStyle(_ style: StudioCalloutStyle) {
        guard let index = selectedAnnotationIndex else { return }
        let time = playhead
        let recordedEvents = events
        editAnnotation(at: index) { $0.setAnnotationCalloutStyle(at: index, to: style, time: time, events: recordedEvents) }
    }

    func setSelectedAnnotationStarPoints(_ points: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationStarPoints(at: index, to: points) }
    }

    func setSelectedAnnotationStarInnerRatio(_ ratio: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationStarInnerRatio(at: index, to: ratio) }
    }

    func setSelectedAnnotationPolygonSides(_ sides: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationPolygonSides(at: index, to: sides) }
    }

    func setSelectedAnnotationRedactStyle(_ style: StudioRedactStyle) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationRedactStyle(at: index, to: style) }
    }

    func setSelectedAnnotationRedactLevel(_ level: StudioRedactLevel) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationRedactLevel(at: index, to: level) }
    }

    /// Small, medium, or large, before the scale.
    func setSelectedAnnotationSize(_ size: StudioAnnotationSize) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationSize(at: index, to: size) }
    }

    /// Picks the selected emoji's emoji from the grid, as one undo step.
    func setSelectedAnnotationEmoji(_ emoji: String) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationEmoji(at: index, to: emoji) }
    }

    func setSelectedAnnotationShadow(_ shadow: Bool) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.setAnnotationShadow(at: index, to: shadow) }
    }

    var canDuplicateSelectedAnnotation: Bool { isEditable && selectedAnnotation != nil }

    private var canUseAnnotationClipboard: Bool {
        isEditable && !isInGesture && !isChoosingExportOptions && !isChoosingAudioExportOptions
            && NSEvent.pressedMouseButtons == 0
    }

    var canCopySelectedAnnotation: Bool {
        guard canUseAnnotationClipboard, let annotation = selectedAnnotation else { return false }
        return StudioAnnotationKind.isKnown(annotation.kind) && !StudioAnnotationKind.isMedia(annotation.kind)
    }

    var canPasteAnnotation: Bool {
        canUseAnnotationClipboard
            && NSPasteboard.general.availableType(from: [NSPasteboard.PasteboardType(StudioAnnotationTransfer.format)]) != nil
    }

    func refreshAnnotationClipboard() {
        let count = NSPasteboard.general.changeCount
        if annotationClipboardChangeCount != count {
            annotationClipboardChangeCount = count
        }
    }

    func copySelectedAnnotation() {
        guard canUseAnnotationClipboard, let index = selectedAnnotationIndex, let editor else { return }
        do {
            let data = try editor.annotationTransfer(at: index).encoded()
            let item = NSPasteboardItem()
            guard item.setData(data, forType: NSPasteboard.PasteboardType(StudioAnnotationTransfer.format)) else {
                throw StudioAnnotationTransferError.invalid
            }
            NSPasteboard.general.clearContents()
            guard NSPasteboard.general.writeObjects([item]) else {
                let message = L10n.text("ProjectUIClipboardUnavailable")
                annotationClipboardNotice = message
                SaveService.shared.showError(message)
                return
            }
            annotationClipboardNotice = L10n.text("ProjectUICopied")
            refreshAnnotationClipboard()
            announce(L10n.text("ProjectUICopied"))
            annotationCopyFeedback.didCopy(announcement: nil)
        } catch {
            annotationClipboardNotice = error.studioDisplayMessage
            SaveService.shared.showError(error.studioDisplayMessage)
        }
    }

    func pasteAnnotation() {
        guard canUseAnnotationClipboard else { return }
        do {
            guard let data = NSPasteboard.general.data(forType: NSPasteboard.PasteboardType(StudioAnnotationTransfer.format)) else {
                throw StudioAnnotationTransferError.invalid
            }
            let transfer = try StudioAnnotationTransfer.decode(data)
            guard let editor else { return }
            let displayedTime: Double
            if let composition = player?.currentItem?.videoComposition {
                displayedTime = annotationStartAtPlayhead(frameDuration: composition.frameDuration)
            } else {
                displayedTime = playhead
            }
            let time = editor.annotationPasteStart(at: displayedTime)
            var failure: Error?
            var pastedID: String?
            var result = StudioAnnotationEditResult(changed: false, index: nil)
            editAndSelect { model in
                do {
                    result = try model.pasteAnnotation(transfer, at: time)
                    pastedID = result.index.map { model.project.overlays.annotations[$0].id }
                    return .annotation(result.index)
                } catch {
                    failure = error
                    return .follow
                }
            }
            if let failure { throw failure }
            if result.changed, let pastedID, selectedAnnotation?.id == pastedID {
                scrub(to: time)
                let message: String
                if let annotation = selectedAnnotation, let project, let index = selectedAnnotationIndex {
                    let canvas = StudioCanvasMath.naturalCanvas(project: project)
                    let frame = StudioLayoutResolver.resolve(project: project, time: time, canvasWidth: canvas.width, canvasHeight: canvas.height, events: events)
                    let visible = StudioAnnotationGeometry.resolve(annotation, index: index, frame: frame, time: time, canvasWidth: canvas.width, canvasHeight: canvas.height) != nil
                    message = visible ? L10n.text("ProjectUIPasted") : L10n.text("ProjectUIPastedInvisible")
                } else {
                    message = L10n.text("ProjectUIPasted")
                }
                annotationClipboardNotice = message
                announce(message)
            }
        } catch {
            annotationClipboardNotice = error.studioDisplayMessage
            SaveService.shared.showError(error.studioDisplayMessage)
        }
    }

    /// Puts a copy of the selected annotation directly above it, nudged so both show, and selects it.
    func duplicateSelectedAnnotation() {
        guard isEditable, let index = selectedAnnotationIndex, let annotation = selectedAnnotation else { return }
        var result = StudioAnnotationEditResult(changed: false, index: nil)
        editAndSelect { model in
            result = model.duplicateAnnotation(at: index)
            if let copy = result.index {
                return .annotation(copy)
            }
            return .follow
        }
        if result.changed {
            announce(L10n.format("ProjectUIDuplicated", spokenAnnotationName(annotation.kind)))
        } else if result.spotlightOverlap {
            reportSpotlightOverlap()
        }
    }

    /// What is drawn at the playhead on a canvas of `canvasSize`, bottom first, for the preview to
    /// let a pointer take hold of. Nothing while the video plays, when there is nothing to hold still.
    func annotationHandles(canvasSize: CGSize) -> [StudioAnnotationHandle] {
        guard isEditable, !isPlaying, let project, canvasSize.width > 0, canvasSize.height > 0 else { return [] }
        let width = Double(canvasSize.width)
        let height = Double(canvasSize.height)
        let frame = StudioLayoutResolver.resolve(project: project, time: playhead, canvasWidth: width, canvasHeight: height, events: events)
        return StudioAnnotationGeometry.resolveAll(project: project, frame: frame, time: playhead, canvasWidth: width, canvasHeight: height).map { resolved in
            if resolved.isArrow || resolved.isLine {
                return StudioAnnotationHandle(index: resolved.index, kind: resolved.kind, tip: resolved.anchor, tail: resolved.tail,
                                              stroke: resolved.stroke, rotation: resolved.rotation, arrowBend: resolved.arrowBend)
            }
            if resolved.isPointer {
                // Held by its hotspot, with the box of its outline to take hold of.
                let bounds = StudioAnnotationGeometry.pointerBounds(anchor: resolved.anchor, style: resolved.pointerStyle, side: resolved.pointerSide)
                return StudioAnnotationHandle(index: resolved.index, kind: resolved.kind, tip: resolved.anchor, box: bounds, rotation: resolved.rotation)
            }
            if resolved.isArea || resolved.kind == StudioAnnotationKind.magnify {
                return StudioAnnotationHandle(index: resolved.index, kind: resolved.kind, tip: resolved.anchor, radius: resolved.radius, area: resolved.rect, rotation: resolved.rotation)
            }
            if resolved.kind == StudioAnnotationKind.emoji {
                let placed = StudioCompositor.annotationEmojiLayout(resolved, canvasWidth: width, canvasHeight: height)
                return StudioAnnotationHandle(index: resolved.index, kind: resolved.kind, tip: resolved.anchor, box: placed, radius: 0, rotation: resolved.rotation)
            }
            let layout = StudioCompositor.annotationBoxLayout(resolved, canvasWidth: width, canvasHeight: height)
            return StudioAnnotationHandle(index: resolved.index, kind: resolved.kind, tip: resolved.anchor, box: layout.box, radius: resolved.radius, rotation: resolved.rotation, calloutShape: resolved.calloutShape)
        }
    }

    /// Where a drag on the preview leaves an annotation that was `start` when it began. What the
    /// move did is handed back so that the preview can show a center line it settled on. With
    /// `keepsSidesEqual` (Shift), a shape's corner keeps its sides equal.
    @discardableResult
    func moveAnnotation(
        at index: Int,
        from start: StudioAnnotation,
        part: StudioAnnotationPart,
        byX: Double,
        byY: Double,
        drawnBoxCenter: StudioAnnotationPoint?,
        keepsSidesEqual: Bool = false,
        canvasSize: CGSize
    ) -> StudioAnnotationMove? {
        guard let project else { return nil }
        let width = Double(canvasSize.width)
        let height = Double(canvasSize.height)
        let frame = StudioLayoutResolver.resolve(project: project, time: playhead, canvasWidth: width, canvasHeight: height, events: events)
        let imagePixelAspectRatio = StudioAnnotationKind.isMedia(start.kind)
            ? project.overlaySources?.first(where: { $0.id == start.mediaSourceId }).flatMap {
                $0.width > 0 && $0.height > 0 ? Double($0.width) / Double($0.height) : nil
            }
            : nil
        guard let move = StudioAnnotationGeometry.moved(start, part: part, byX: byX, byY: byY, drawnBoxCenter: drawnBoxCenter,
                                                        keepsSidesEqual: keepsSidesEqual, imagePixelAspectRatio: imagePixelAspectRatio,
                                                        frame: frame, canvasWidth: width, canvasHeight: height) else {
            return nil
        }
        editAnnotationGesture(at: index) { $0.moveAnnotation(at: index, to: move) }
        return move
    }

    /// What the selected annotation is fixed to. It stays where it is in the picture where it can.
    func setSelectedAnnotationAttach(_ attach: StudioAnnotationAttach) {
        guard let index = selectedAnnotationIndex else { return }
        let time = playhead
        let recordedEvents = events
        editAnnotation(at: index) { $0.setAnnotationAttach(at: index, to: attach, time: time, events: recordedEvents) }
    }

    func setSelectedAnnotationPoint(x: Double, y: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationPoint(at: index, x: x, y: y) }
    }

    func setSelectedAnnotationOffset(x: Double, y: Double) {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotationGesture(at: index) { $0.setAnnotationOffset(at: index, x: x, y: y) }
    }

    func bringSelectedAnnotationForward() {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.moveAnnotationLayer(at: index, by: 1) }
    }

    func sendSelectedAnnotationBack() {
        guard let index = selectedAnnotationIndex else { return }
        editAnnotation(at: index) { $0.moveAnnotationLayer(at: index, by: -1) }
    }

    /// Geometry and appearance cannot change timing, selection, layer order or sound.
    private func editAnnotationGesture(
        at index: Int,
        _ change: (inout StudioEditorModel) -> StudioAnnotationEditResult
    ) {
        guard isEditable, !isTornDown else { return }
        guard isInGesture, selectedAnnotationIndex == index, editor?.isGroupingEdits == true else {
            editAnnotation(at: index, change)
            return
        }
        if editorState.applyAnnotationSample(change) { requestGesturePreview() }
    }

    /// An edit to one annotation. The selection goes with it when it is the selected one. An edit
    /// that changes nothing shows no panel.
    @discardableResult
    private func editAnnotation(
        at index: Int,
        _ change: (inout StudioEditorModel) -> StudioAnnotationEditResult
    ) -> StudioAnnotationEditResult {
        var result = StudioAnnotationEditResult(changed: false, index: index)
        let isSelected = selectedAnnotationIndex == index
        editAndSelect { model in
            result = change(&model)
            return isSelected && result.changed ? .annotation(result.index) : .follow
        }
        if result.spotlightOverlap { reportSpotlightOverlap() }
        return result
    }

    // MARK: - Scenes
    //
    // Every moment of the recording is in one scene, so a scene is not selected the way a zoom is:
    // the current scene is the one the playhead is in. The layout controls, the bubble in the
    // preview, and the keys 1 to 4 change that scene.

    var scenes: [StudioScene] { project?.scenes ?? [] }

    /// The scene the playhead is in, as its place in the project's scenes.
    var currentSceneIndex: Int { editor?.currentSceneIndex ?? 0 }

    /// Whether Split would start a new scene at the playhead.
    var canSplitSceneAtPlayhead: Bool { isEditable && (editor?.canSplitScene(at: playhead) ?? false) }

    /// Why the scene cannot be split at the playhead, in words, or nil when it can be.
    var splitSceneExplanation: String? {
        guard let reason = editor?.splitSceneExplanation(at: playhead) else { return nil }
        switch reason {
        case StudioEditorModel.noCameraForScenesExplanation: return L10n.text("ProjectUINoCamera")
        case StudioEditorModel.sceneTooShortToSplitExplanation: return L10n.text("ProjectUIShortScene")
        case StudioEditorModel.sceneStillMovingExplanation: return L10n.text("ProjectUISceneMoving")
        default: return reason
        }
    }

    /// Whether the current scene can be deleted: any scene but the only one.
    var canRemoveCurrentScene: Bool { isEditable && (editor?.canRemoveScene(at: currentSceneIndex) ?? false) }

    /// Starts a new scene at the playhead, a copy of the current one that is entered by moving.
    /// At its first instant a scene still looks like the one before, so a paused playhead then
    /// moves to where the new scene has been entered, which shows what is changed in it next.
    func splitSceneAtPlayhead() {
        guard isEditable else { return }
        // Shown for a split that is refused as well: the panel says why.
        showInspectorPanel(.scene)
        let time = playhead
        var result = StudioSceneEditResult(changed: false, index: currentSceneIndex)
        edit { model in
            result = model.splitScene(at: time)
        }

        guard result.changed else {
            if let explanation = splitSceneExplanation {
                announce(explanation)
            }
            return
        }
        announce(L10n.text("ProjectUISceneSplit"))
        if !isPlaying, let lookTime = editor?.sceneLookTime(at: result.index) {
            scrub(to: lookTime)
        }
    }

    /// Deletes the scene the playhead is in. The scene before it then lasts until the next one,
    /// and deleting the first scene hands its time to the second.
    func removeCurrentScene() {
        guard isEditable else { return }
        let index = currentSceneIndex
        var result = StudioSceneEditResult(changed: false, index: index)
        edit { model in
            result = model.removeScene(at: index)
        }
        announce(result.changed ? L10n.text("ProjectUISceneDeleted") : L10n.text("ProjectUIOnlyScene"))
    }

    /// Moves where a scene starts, from the lane or the inspector, and shows the picture there:
    /// the playhead follows the start as it does a trim handle. The first scene starts with the
    /// recording and is left alone.
    func setSceneStart(at index: Int, to sourceTime: Double) {
        edit { model in
            model.setSceneStart(at: index, to: sourceTime)
        }
        if isEditable, index >= 1, let range = editor?.sceneRange(at: index) {
            scrub(to: range.start)
        }
    }

    /// Makes the current scene start at the playhead. The playhead stays where it is.
    func setCurrentSceneStartAtPlayhead() {
        let index = currentSceneIndex
        let time = playhead
        edit { model in
            model.setSceneStart(at: index, to: time)
        }
    }

    /// Moves the current scene's start by `seconds`, for the inspector's step buttons.
    func nudgeCurrentSceneStart(by seconds: Double) {
        let index = currentSceneIndex
        guard let range = editor?.sceneRange(at: index) else { return }
        setSceneStart(at: index, to: range.start + seconds)
    }

    /// Sets whether the current scene is cut to or entered by moving. Not for the first scene.
    func setCurrentSceneTransitionKind(_ kind: StudioTransitionKind) {
        editCurrentScene { model in
            let index = model.currentSceneIndex
            model.setSceneTransitionKind(at: index, to: kind)
        }
    }

    /// Sets how long the move into the current scene takes. Not for the first scene.
    func setCurrentSceneTransitionDuration(_ seconds: Double) {
        editCurrentScene { model in
            let index = model.currentSceneIndex
            model.setSceneTransitionDuration(at: index, to: seconds)
        }
    }

    /// Moves the playhead to where a scene has been entered. False when there is no such scene.
    @discardableResult
    func showScene(_ index: Int) -> Bool {
        guard isEditable, let time = editor?.sceneLookTime(at: index) else { return false }
        scrub(to: time)
        return true
    }

    /// Moves the playhead into the scene after the current one. False in the last scene.
    @discardableResult
    func showNextScene() -> Bool {
        showScene(currentSceneIndex + 1)
    }

    /// Moves the playhead into the scene before the current one. False in the first scene.
    @discardableResult
    func showPreviousScene() -> Bool {
        showScene(currentSceneIndex - 1)
    }

    /// The Previous scene button and menu item. The scene it lands on is read out: neither says
    /// anything of where it lands by itself.
    func stepToPreviousScene() {
        if showPreviousScene() {
            showInspectorPanel(.scene)
            announceCurrentScene()
        }
    }

    /// The Next scene button and menu item. The scene it lands on is read out.
    func stepToNextScene() {
        if showNextScene() {
            showInspectorPanel(.scene)
            announceCurrentScene()
        }
    }

    private func announceCurrentScene() {
        guard let editor, let range = editor.sceneRange(at: editor.currentSceneIndex) else { return }
        let index = editor.currentSceneIndex
        let layout = editor.hasCamera ? editor.project.scenes[index].layout : .screen
        announce(L10n.format("LaneUISceneDescription", index + 1, editor.project.scenes.count,
                             StudioLaneText.layout(layout), StudioLaneText.range(range.start, range.end)))
    }

    // MARK: - Trim

    func draftTrim(isStart: Bool, to time: Double) -> StudioTrimDraft? {
        guard isEditable, isInGesture, !isTornDown else { return nil }
        let first = editorState.trimDraft == nil
        guard editorState.applyTrimSample(isStart: isStart, to: time) else { return editorState.trimDraft }
        if first {
            if isPlaying { pause() }
            saveTask?.cancel()
            saveTask = nil
            trimChase.reset()
        }
        if let draft = editorState.trimDraft { chaseTrimPreview(draft) }
        return editorState.trimDraft
    }

    /// Moves the trim start and shows the frame it now starts on.
    func setTrimStart(_ sourceTime: Double) {
        edit { $0.setTrimStart(sourceTime) }
        if let editor, isEditable {
            scrub(to: editor.trimStart)
        }
    }

    /// Moves the trim end and shows the frame it now ends on.
    func setTrimEnd(_ sourceTime: Double) {
        edit { $0.setTrimEnd(sourceTime) }
        if let editor, isEditable {
            scrub(to: editor.trimEnd)
        }
    }

    func setTrimStartAtPlayhead() {
        let time = playhead
        edit { $0.setTrimStart(time) }
    }

    func setTrimEndAtPlayhead() {
        let time = playhead
        edit { $0.setTrimEnd(time) }
    }

    // MARK: - Transport

    func togglePlayback() {
        guard isEditable, !isPlanOnly, let player, let editor else { return }
        if !isPlaying, editor.manifest.schemaVersion >= 3, isRefreshingPreview { return }
        if isPlaying {
            pause()
            return
        }
        if let timelineMap {
            commitCaptionText()
            if projectPlayhead >= timelineMap.duration - 0.000_001 { seekProject(to: 0) }
            isPlaying = true
            play(player, from: playhead)
            return
        }
        let start = editor.playbackStart(from: playhead)
        if abs(start - playhead) > editor.frameDuration / 2 {
            seek(to: start)
        }
        cutSkipTarget = nil
        isPlaying = true
        play(player, from: start)
    }

    func pause() {
        captionReplay = nil
        highlightPlayback = nil
        player?.pause()
        isPlaying = false
        applySpeedAndSound(at: playhead)
    }

    func stepFrame(by count: Int) {
        guard isReady, !isExporting, !isPlanOnly, let editor else { return }
        pause()
        if timelineMap != nil {
            seekProject(to: projectPlayhead + Double(count) / max(1, editor.manifest.sources.screen.frameRate))
            return
        }
        seek(to: playhead + Double(count) * editor.frameDuration)
    }

    /// Pauses and moves the playhead whole seconds back (negative) or forward, within the video.
    func stepSeconds(by count: Int) {
        guard isReady, !isExporting, !isPlanOnly, let editor else { return }
        pause()
        if timelineMap != nil { seekProject(to: projectPlayhead + Double(count)); return }
        seek(to: editor.sourceTime(steppingSeconds: count, from: playhead))
    }

    /// Pauses and moves the playhead to the first picture of the trimmed video.
    func goToTrimStart() {
        guard isReady, !isExporting, !isPlanOnly, let editor else { return }
        pause()
        if timelineMap != nil { seekProject(to: 0); return }
        seek(to: editor.playbackStart)
    }

    /// Pauses and moves the playhead to the last picture of the trimmed video.
    func goToTrimEnd() {
        guard isReady, !isExporting, !isPlanOnly, let editor else { return }
        pause()
        if let timelineMap {
            seekProject(to: max(0, timelineMap.duration - 1 / max(1, editor.manifest.sources.screen.frameRate)))
            return
        }
        seek(to: editor.lastPlaybackFrame)
    }

    /// Pauses and moves the playhead, for dragging along the timeline.
    func scrub(to sourceTime: Double) {
        guard isReady, !isExporting, !isPlanOnly else { return }
        pause()
        seek(to: sourceTime)
    }

    // MARK: - Export

    func export() {
        requestExportOptions(closingAfterward: false)
    }

    /// The Export popover's content, starting from the choice last made there.
    func makeExportOptions() -> StudioExportOptionsModel? {
        guard let project = manifest else { return nil }
        let settings = CaptureSettings.shared
        return StudioExportOptionsModel(
            project: project,
            timelineMap: timelineMap,
            isHEVC: settings.videoCodec == .hevc,
            saved: settings.studioExportChoice
        )
    }

    /// The popover answered: the choices are kept, and the save panel comes up once the popover
    /// has gone. A modal panel opened from its button would run with the popover still on screen.
    func confirmExportOptions(_ options: StudioExportOptionsModel, omittingCaptions: Bool = false) {
        guard case .choosingOptions(.video, let closingAfterward) = exportState else { return }
        guard activeCaptionsStale == omittingCaptions else {
            reviewCaptionsBeforeExport()
            return
        }
        CaptureSettings.shared.studioExportChoice = options.choiceToRemember
        exportState = .idle
        DispatchQueue.main.async { [weak self] in
            self?.startExport(closingAfterward: closingAfterward, choice: options.choice, omittingCaptions: omittingCaptions)
        }
    }

    func reviewCaptionsBeforeExport() {
        cancelExportOptions()
        showInspectorPanel(.captions)
    }

    /// The popover went away without an answer. A window waiting on it stays open.
    func cancelExportOptions() {
        guard isChoosingExportOptions else { return }
        exportState = .idle
    }

    private func requestExportOptions(closingAfterward: Bool) {
        guard canExport, !isChoosingDestination, exportState.isIdle, !isPreparingGif else { return }
        commitCaptionText()
        pause()
        exportState = .choosingOptions(.video, closingAfterward: closingAfterward)
    }

    func cancelExport() {
        exportTask?.cancel()
    }

    /// Never carry the user's one-movie omission across a change of track or a newly reviewed mix.
    static func movieProject(_ project: StudioProject, omittingCaptions: Bool) -> StudioProject? {
        let stale = project.timeline?.finishedCaptions?.active == true && StudioFinishedCaptionTrack.isStale(project)
        guard stale == omittingCaptions else { return nil }
        return omittingCaptions ? StudioFinishedCaptionTrack.omittingForMovie(project) : project
    }

    private func startExport(closingAfterward: Bool, choice: StudioExportChoice, omittingCaptions: Bool) {
        commitCaptionText()
        guard !isTornDown, canExport, !isChoosingDestination, let paths else { return }
        guard activeCaptionsStale == omittingCaptions else {
            reviewCaptionsBeforeExport()
            return
        }
        pause()
        guard let destination = chooseExportDestination(paths: paths, suggestedName: clipName) else { return }
        let outputURL = destination.url
        let target = destination.target
        // A modal destination picker can run other main-actor work. Check the actual final mix.
        commitCaptionText()
        guard !isTornDown, canExport, saveNow(), let editor else { return }
        guard paths == self.paths, let project = Self.movieProject(editor.manifest, omittingCaptions: omittingCaptions) else {
            reviewCaptionsBeforeExport()
            reportCaptionProblem(L10n.text("ProjectUICheckCaptions"))
            return
        }

        exportState = .exporting(.video, progress: 0, closingAfterward: closingAfterward)

        let rendered = editor.editableState
        let projectEvents = events
        let projectStore = store
        let exportedSize = StudioExportPresets.size(project: project, resolution: choice.resolution)
        let renderSize = CGSize(width: exportedSize.width, height: exportedSize.height)
        let quality = choice.quality
        let posterSize = Self.renderSize(for: project, longSide: Self.posterLongSide)
        let codec = CaptureSettings.shared.videoCodec
        let reportProgress = exportProgressReporter()

        exportTask = Task { [weak self] in
            let hasAccess = outputURL.startAccessingSecurityScopedResource()
            defer { if hasAccess { outputURL.stopAccessingSecurityScopedResource() } }
            do {
                let url = try await StudioExporter.export(
                    project: project,
                    events: projectEvents,
                    paths: paths,
                    outputURL: outputURL,
                    renderSize: renderSize,
                    codec: codec,
                    quality: quality,
                    onProgress: reportProgress,
                    destination: target
                ).url
                // An uncaptioned copy is not an export of the saved edit. Don't link it to this
                // project, change the poster, or make a draft eligible for automatic cleanup.
                if !omittingCaptions {
                    try? await StudioExporter.writePoster(
                        project: project,
                        events: projectEvents,
                        paths: paths,
                        posterURL: paths.posterURL,
                        renderSize: posterSize,
                        time: 0
                    )
                    let saved = try projectStore.recordExport(id: project.id, path: url.path)
                    NotificationCenter.default.post(name: .studioProjectsDidChange, object: nil)
                    self?.editor?.refreshBookkeeping(from: saved)
                    self?.editor?.markExported(rendered)
                }
                guard let self else { return }
                let closesAfterward = self.exportState.closesAfterward
                self.exportState = .idle
                SaveService.shared.handleSavedFile(url: url, type: .video)
                if closesAfterward {
                    // A movie is not a save of the project folder.
                    if self.closePrompt != .unsavedChanges || self.askAboutUnsavedChanges(offeringExport: false) {
                        self.requestClose?()
                    }
                }
            } catch is CancellationError {
                self?.exportDidNotFinish(message: nil)
            } catch {
                DiagnosticReporting.reportFailure(.studioExport, stage: .render, error: error)
                self?.exportDidNotFinish(message: error.studioDisplayMessage)
            }
        }
    }

    private func exportDidNotFinish(message: String?) {
        let wasAudio = isExportingAudio
        exportState = .idle
        if let message, !isTornDown {
            SaveService.shared.showError(wasAudio ? L10n.format("ProjectUIAudioExportFailed", message)
                : L10n.format("ProjectUIExportFailed", message))
        }
    }

    /// Hands the render's progress, from any thread, to the export that is running.
    private func exportProgressReporter() -> @Sendable (Double) -> Void {
        { [weak self] progress in
            Task { @MainActor in
                guard let self else { return }
                self.exportState = self.exportState.reporting(progress)
            }
        }
    }

    /// The save panel for a movie, or for its sound, refusing a path that would overwrite project
    /// data or a source.
    private func chooseExportDestination(
        paths: StudioProjectPaths,
        suggestedName: String,
        title: String = L10n.text("ProjectUIExportVideo"),
        contentType: UTType = .mpeg4Movie,
        fileExtension: String = "mp4"
    ) -> (url: URL, target: StudioExportDestination)? {
        isChoosingDestination = true
        defer { isChoosingDestination = false }
        do {
            let savedFile = try savedProjectFile()
            var folder = savedFile?.deletingLastPathComponent() ?? SaveService.shared.outputDirectoryURL(for: .video)
            if savedFile != nil && !FileManager.default.fileExists(atPath: folder.path) {
                SaveService.shared.showNotice(L10n.text("ProjectUIChooseAnotherFolder"))
                folder = SaveService.shared.outputDirectoryURL(for: .video)
            }
            let panel = NSSavePanel()
            panel.title = title
            panel.prompt = L10n.text("StudioExport")
            panel.allowedContentTypes = [contentType]
            panel.canCreateDirectories = true
            panel.directoryURL = folder
            panel.nameFieldStringValue = StudioProjectStore.folderName(for: suggestedName) + "." + fileExtension
            guard let chosen = CloudFolderWarning.runPanel(panel, action: .export) else { return nil }
            let target = try StudioExportDestination(url: chosen)
            var protected = [paths.projectDirectory]
            if let project {
                protected.append(paths.screenURL)
                if project.sources.screen.external { protected.append(URL(fileURLWithPath: project.sources.screen.file)) }
                if let savedFile {
                    let savedFolder = savedFile.deletingLastPathComponent()
                    protected.append(savedFile)
                    if FileManager.default.fileExists(atPath: savedFile.path) {
                        protected.append(contentsOf: try store.savedProjectAssets(at: savedFile))
                    }
                    protected.append(savedFolder.appendingPathComponent(project.sources.screen.file))
                    if let camera = project.sources.camera { protected.append(savedFolder.appendingPathComponent(camera.file)) }
                }
            }
            let path = chosen.standardizedFileURL.resolvingSymlinksInPath().path
            guard !protected.contains(where: {
                let protectedPath = $0.standardizedFileURL.resolvingSymlinksInPath().path
                return path.caseInsensitiveCompare(protectedPath) == .orderedSame
                    || path.lowercased().hasPrefix(protectedPath.lowercased() + "/")
            }) else {
                throw NSError(domain: "TinyClipsStudioExport", code: 1, userInfo: [
                    NSLocalizedDescriptionKey: L10n.text("ProjectUIOverwriteSource")
                ])
            }
            return (chosen, target)
        } catch {
            SaveService.shared.showError(L10n.format("ProjectUIExportDestinationError", error.studioDisplayMessage))
            return nil
        }
    }

    // MARK: - Audio export

    /// Opens the Export Audio popover. Only the sound is written; it is not linked to the project
    /// or added to the Library.
    func exportAudio() {
        guard canExportAudio, !isChoosingDestination, exportState.isIdle, !isPreparingGif else { return }
        commitCaptionText()
        pause()
        exportState = .choosingOptions(.audio, closingAfterward: false)
    }

    /// The Export Audio popover's content, starting from the choice last made there.
    func makeAudioExportOptions() -> StudioAudioExportOptionsModel? {
        guard let project = manifest else { return nil }
        return StudioAudioExportOptionsModel(
            project: project,
            timelineMap: timelineMap,
            saved: CaptureSettings.shared.studioAudioExportChoice
        )
    }

    /// The popover answered: the choice is kept, and the save panel comes up once the popover has
    /// gone.
    func confirmAudioExportOptions(_ options: StudioAudioExportOptionsModel) {
        guard isChoosingAudioExportOptions else { return }
        guard !options.isTooLarge else {
            SaveService.shared.showError(L10n.text("ProjectUIWavTooLarge"))
            return
        }
        CaptureSettings.shared.studioAudioExportChoice = options.choice
        exportState = .idle
        let choice = options.choice
        DispatchQueue.main.async { [weak self] in
            self?.startAudioExport(choice: choice)
        }
    }

    func cancelAudioExportOptions() {
        guard isChoosingAudioExportOptions else { return }
        exportState = .idle
    }

    private func startAudioExport(choice: StudioAudioExportChoice) {
        commitCaptionText()
        guard !isTornDown, canExportAudio, !isChoosingDestination, let paths else { return }
        pause()
        let format = choice.format
        guard let destination = chooseExportDestination(
            paths: paths,
            suggestedName: clipName,
            title: L10n.text("StudioLabelExportAudio"),
            contentType: format.contentType,
            fileExtension: format.fileExtension
        ) else { return }
        // An audio export never replaces a file, such as the project's own movie.
        guard !FileManager.default.fileExists(atPath: destination.url.path) else {
            SaveService.shared.showError(L10n.text("ProjectUIAudioExists"))
            return
        }
        guard StudioAudioExportFileKind(pathExtension: destination.url.pathExtension) == .format(format) else {
            SaveService.shared.showError(L10n.format("ProjectUIAudioExtension", format.fileExtension, format.label))
            return
        }
        // A modal save panel can run other main-actor work. Export what is there now.
        commitCaptionText()
        guard !isTornDown, canExportAudio, paths == self.paths, saveNow(), let project = editor?.manifest else { return }

        exportState = .exporting(.audio, progress: 0, closingAfterward: false)
        let outputURL = destination.url
        let target = destination.target
        let projectEvents = events
        let quality = choice.quality
        let reportProgress = exportProgressReporter()
        exportTask = Task { [weak self] in
            let hasAccess = outputURL.startAccessingSecurityScopedResource()
            defer { if hasAccess { outputURL.stopAccessingSecurityScopedResource() } }
            do {
                let output = try await StudioExporter.exportAudio(
                    project: project,
                    events: projectEvents,
                    paths: paths,
                    outputURL: outputURL,
                    format: format,
                    quality: quality,
                    onProgress: reportProgress,
                    destination: target
                )
                guard let self else { return }
                self.exportState = .idle
                SaveService.shared.showNotice(
                    L10n.format("ProjectUIAudioSaved", output.url.lastPathComponent, output.url.deletingLastPathComponent().lastPathComponent),
                    title: L10n.text("ProjectUIAudioExported")
                )
            } catch is CancellationError {
                self?.exportDidNotFinish(message: nil)
            } catch {
                DiagnosticReporting.reportFailure(.studioExport, stage: .audioRender, error: error)
                self?.exportDidNotFinish(message: error.studioDisplayMessage)
            }
        }
    }

    // MARK: - Step export (section 17.7)

    /// The segment whose Export Step popover is open.
    @Published var segmentExportID: String?

    func canExportSegment(_ id: String) -> Bool {
        guard canExport, let manifest else { return false }
        return StudioSegmentExport.canExport(manifest, segmentID: id)
    }

    func beginSegmentExport(_ id: String) {
        commitSegmentText()
        commitCaptionText()
        guard canExportSegment(id) else { return }
        pause()
        segmentExportID = id
    }

    func endSegmentExport() {
        segmentExportID = nil
    }

    func highlights(for segmentID: String) -> [StudioPlanHighlight] {
        planSegments.first { $0.id == segmentID }?.highlights ?? []
    }

    /// Adds a highlight to a recorded step, from its start and at most 30 seconds of it, and
    /// selects it on the Highlights lane, where it is adjusted.
    func addStepHighlight(_ segmentID: String) {
        commitSegmentText()
        commitCaptionText()
        guard canEditPlan, canExportSegment(segmentID), let manifest,
              let step = segmentStep(segmentID, narrationIDs: []), step.duration > 0 else {
            SaveService.shared.showError(L10n.text("ProjectUIRecordStep"))
            return
        }
        let id = UUID().uuidString
        let name = StudioHighlights.nextName(existing: StudioHighlights.names(in: manifest))
        let length = min(step.duration, StudioHighlights.defaultMaximumLength)
        guard saveHighlight(for: step, narrationIDs: [], id: id, name: name, range: 0..<length) else { return }
        let key = StudioHighlightKey(segmentID: segmentID, id: id)
        if isTimelineExpanded { setHighlightLaneShown(true) }
        selectHighlight(key)
        guard let item = highlightItems.first(where: { $0.key == key }), let range = item.range else { return }
        scrubProject(to: range.lowerBound)
        announce(L10n.format("ProjectUIStepHighlightAdded", item.name, StudioEditorModel.formattedTime(range.lowerBound), StudioEditorModel.formattedTime(range.upperBound)))
    }

    func saveHighlight(
        for step: StudioSegmentStep, narrationIDs: Set<String>, id: String, name: String, range: Range<Double>
    ) -> Bool {
        commitSegmentText()
        commitCaptionText()
        guard canEditPlan, let manifest, let segmentIndex = manifest.plan?.segments.firstIndex(where: {
            $0.id == step.segmentID
        }), segmentStep(step.segmentID, narrationIDs: narrationIDs) == step else {
            SaveService.shared.showError(L10n.text("ProjectUIStepPreview"))
            return false
        }
        do {
            let highlight = try StudioSegmentExport.makeHighlight(step, id: id, name: name, range: range)
            var updated = manifest
            if let index = updated.plan?.segments[segmentIndex].highlights.firstIndex(where: { $0.id == id }) {
                guard updated.plan?.segments[segmentIndex].highlights[index] != highlight else { return true }
                updated.plan?.segments[segmentIndex].highlights[index] = highlight
            } else {
                updated.plan?.segments[segmentIndex].highlights.append(highlight)
            }
            try commitAssembly(updated, selecting: editor?.selectedClip?.id)
            announce(L10n.format("ProjectUIHighlightSaved", highlight.name))
            return true
        } catch {
            SaveService.shared.showError(error.studioDisplayMessage)
            return false
        }
    }

    func removeHighlight(_ id: String, from segmentID: String) -> Bool {
        commitSegmentText()
        commitCaptionText()
        guard canEditPlan, var updated = manifest, let segmentIndex = updated.plan?.segments.firstIndex(where: {
            $0.id == segmentID && $0.highlights.contains { $0.id == id }
        }) else {
            SaveService.shared.showError(L10n.text("ProjectUIHighlightGone"))
            return false
        }
        updated.plan?.segments[segmentIndex].highlights.removeAll { $0.id == id }
        do {
            try commitAssembly(updated, selecting: editor?.selectedClip?.id)
            announce(L10n.text("ProjectUIHighlightRemoved"))
            return true
        } catch {
            SaveService.shared.showError(error.studioDisplayMessage)
            return false
        }
    }

    /// The step as the current edit has it, with the chosen narration.
    func segmentStep(_ id: String, narrationIDs: Set<String>) -> StudioSegmentStep? {
        guard let manifest else { return nil }
        return try? StudioSegmentExport.build(manifest, segmentID: id, narrationIDs: narrationIDs)
    }

    /// A player of its own for the step, so the editor's preview and playhead stay where they are.
    /// Finished captions are drawn against the step's own mix so the user sees what they are asked
    /// to review; that preview-only copy never approves them for export.
    func makeSegmentPlayback(for step: StudioSegmentStep) -> StudioPlayback? {
        guard let paths else { return nil }
        var shown = step.project
        if StudioFinishedCaptionTrack.wouldDrawStale(shown), let mix = try? StudioFinishedCaptionTrack.fingerprint(shown),
           let reviewed = try? StudioSegmentExport.markingReviewed(shown, reviewedMix: mix) {
            shown = reviewed
        }
        return StudioPlayback(project: shown, events: events, paths: paths,
                              renderSize: Self.renderSize(for: shown, longSide: Self.posterLongSide))
    }

    func makeSegmentExportOptions(for step: StudioSegmentStep) -> StudioExportOptionsModel {
        let settings = CaptureSettings.shared
        return StudioExportOptionsModel(
            project: step.project,
            timelineMap: try? StudioTimelineMap(project: step.project),
            isHEVC: settings.videoCodec == .hevc,
            saved: settings.studioExportChoice
        )
    }

    /// Writes the step to a new movie. The project, its timeline, its exports and its poster are
    /// left as they are. `reviewedMix` is the step mix the user marked reviewed in the popover.
    func exportSegment(
        _ id: String,
        narrationIDs: Set<String>,
        options: StudioExportOptionsModel,
        reviewedMix: String?,
        omittingCaptions: Bool,
        highlight: StudioPlanHighlight? = nil
    ) {
        commitCaptionText()
        guard !isTornDown, canExportSegment(id), exportState.isIdle, !isChoosingDestination, let paths,
              let step = segmentStep(id, narrationIDs: narrationIDs) else { return }
        if let highlight,
           !highlights(for: id).contains(highlight) || StudioSegmentExport.highlightRange(step, highlight: highlight) == nil {
            SaveService.shared.showError(L10n.text("ProjectUIReviewHighlight"))
            return
        }
        let movie: StudioProject
        do {
            movie = try Self.segmentMovie(step.project, reviewedMix: reviewedMix, omittingCaptions: omittingCaptions)
        } catch {
            SaveService.shared.showError(error.studioDisplayMessage)
            return
        }
        segmentExportID = nil
        pause()
        // A modal panel opened from the popover's button would run with the popover still on screen.
        DispatchQueue.main.async { [weak self] in
            self?.runSegmentExport(id, narrationIDs: narrationIDs, options: options, step: step, movie: movie,
                                   paths: paths, highlight: highlight)
        }
    }

    private func runSegmentExport(
        _ id: String,
        narrationIDs: Set<String>,
        options: StudioExportOptionsModel,
        step: StudioSegmentStep,
        movie: StudioProject,
        paths: StudioProjectPaths,
        highlight: StudioPlanHighlight?
    ) {
        guard !isTornDown, exportState.isIdle, !isChoosingDestination else { return }
        let choice = options.choice
        let title = StudioPlanChapters.publicTitle(highlight?.name ?? step.title) ?? clipName
        guard let destination = chooseExportDestination(paths: paths, suggestedName: title) else { return }
        // A step must not replace an existing movie, such as the project's own export.
        guard !FileManager.default.fileExists(atPath: destination.url.path) else {
            SaveService.shared.showError(L10n.text("ProjectUIStepExists"))
            return
        }
        // The edit can change while the save panel is up. Export what the user reviewed or nothing.
        guard !isTornDown, canExportSegment(id), self.paths == paths,
              segmentStep(id, narrationIDs: narrationIDs) == step,
              highlight.map({ highlights(for: id).contains($0) }) ?? true else {
            SaveService.shared.showError(L10n.text("ProjectUIStepChanged"))
            return
        }
        let range: Range<Double>?
        if let highlight {
            guard let resolved = StudioSegmentExport.highlightRange(step, highlight: highlight) else {
                SaveService.shared.showError(L10n.text("ProjectUIReviewHighlight"))
                return
            }
            range = resolved
        } else {
            range = nil
        }
        CaptureSettings.shared.studioExportChoice = options.choiceToRemember

        exportState = .exporting(.video, progress: 0, closingAfterward: false)
        let outputURL = destination.url
        let target = destination.target
        let projectEvents = events
        let exportedSize = StudioExportPresets.size(project: movie, resolution: choice.resolution)
        let renderSize = CGSize(width: exportedSize.width, height: exportedSize.height)
        let quality = choice.quality
        let codec = CaptureSettings.shared.videoCodec
        let reportProgress = exportProgressReporter()
        exportTask = Task { [weak self] in
            let hasAccess = outputURL.startAccessingSecurityScopedResource()
            defer { if hasAccess { outputURL.stopAccessingSecurityScopedResource() } }
            do {
                let url = try await StudioExporter.export(
                    project: movie,
                    events: projectEvents,
                    paths: paths,
                    outputURL: outputURL,
                    renderSize: renderSize,
                    codec: codec,
                    quality: quality,
                    onProgress: reportProgress,
                    destination: target,
                    outputRange: range
                ).url
                guard let self else { return }
                self.exportState = .idle
                SaveService.shared.handleSavedFile(url: url, type: .video)
                if let name = highlight?.name ?? (step.title.isEmpty ? nil : step.title) {
                    self.announce(L10n.format("ProjectUIExported", name))
                } else {
                    self.announce(L10n.text("ProjectUIStepExported"))
                }
            } catch is CancellationError {
                self?.exportDidNotFinish(message: nil)
            } catch {
                DiagnosticReporting.reportFailure(.studioExport, stage: .render, error: error)
                self?.exportDidNotFinish(message: error.studioDisplayMessage)
            }
        }
    }

    /// Captions drawn in a step movie must have been reviewed against that step's own mix.
    static func segmentMovie(_ step: StudioProject, reviewedMix: String?, omittingCaptions: Bool) throws -> StudioProject {
        if omittingCaptions { return StudioFinishedCaptionTrack.omittingForMovie(step) }
        guard StudioFinishedCaptionTrack.wouldDrawStale(step) else { return step }
        guard let reviewedMix else {
            throw StudioProjectError.invalidProject(L10n.text("ProjectUIStepCaptions"))
        }
        return try StudioSegmentExport.markingReviewed(step, reviewedMix: reviewedMix)
    }

    // MARK: - Closing

    /// Asked when Esc is pressed. Returns false to keep the window open.
    ///
    /// A project saved to its folder with nothing new has nothing to lose; the question only
    /// guards against a stray Esc, and follows the setting shared by the other editors. Any other
    /// project is not asked here, because closing it asks what to do with it anyway.
    func confirmEscapeClose() -> Bool {
        guard CaptureSettings.shared.confirmEditorEscape,
              isReady, editor != nil, closePrompt == .none, finishedCaptionDraft == nil, !isGeneratingCaptions
        else {
            return true
        }
        pause()

        let alert = NSAlert()
        alert.messageText = L10n.text("ProjectUIConfirmClose")
        alert.informativeText = L10n.text("ProjectUICloseDescription")
        alert.addButton(withTitle: L10n.text("ProjectUICloseStudio"))
        alert.addButton(withTitle: L10n.text("StudioCancel"))
        return alert.runModal() == .alertFirstButtonReturn
    }

    // MARK: - The Project as a Whole

    /// Reads which other projects there are, for Open Recent. Reading every project takes a
    /// moment, so it is done off the main thread.
    func refreshRecentProjects() {
        let store = store
        let currentID = projectID
        Task { [weak self] in
            let summaries = await Task.detached(priority: .utility) {
                (try? store.listSummaries()) ?? []
            }.value
            self?.recentProjects = StudioProjectSummary.recent(
                from: summaries,
                excluding: currentID,
                limit: Self.recentProjectLimit
            )
        }
    }

    /// Where the save panel opens: the folder chosen in Settings → Studio, or Studio inside the
    /// video folder, created when missing.
    private static func projectSaveStartFolder() -> URL {
        #if APPSTORE
        let trustChosenFolder = true
        #else
        let trustChosenFolder = false
        #endif
        return StudioProjectSaveLocation.prepare(
            configured: CaptureSettings.shared.studioProjectFolder,
            videoFolder: SaveService.shared.outputDirectoryURL(for: .video),
            useDefaults: CaptureSettings.shared.useDefaultSaveDirectories,
            trustChosenFolder: trustChosenFolder
        )
    }

    /// Updates the linked project folder, or chooses one for the first save and Save As.
    /// Editing and autosave continue to use Studio's internal working copy. Saved from the close
    /// prompt, the window closes once the folder has the project, and the folder is not shown.
    func saveProjectFolder(saveAs: Bool = false, closingAfterward: Bool = false) {
        commitCaptionText()
        guard canSaveProjectFolder, !isChoosingDestination else { return }
        pause()
        // The folder gets the project as it is saved, so the edits have to be on disk first.
        guard saveNow() else { return }

        let linkedFile: URL?
        let folder: URL
        isChoosingDestination = true
        defer { isChoosingDestination = false }
        do {
            let savedFile = try (saveAs ? nil : savedProjectFile())
            linkedFile = savedFile
            if let savedFile {
                folder = savedFile.deletingLastPathComponent()
            } else {
                let panel = NSSavePanel()
                panel.title = saveAs ? L10n.text("ProjectUISaveAs") : L10n.text("StudioSaveProject")
                panel.message = L10n.text("ProjectUISaveIntro")
                panel.prompt = L10n.text("StudioLabelSave")
                panel.nameFieldLabel = L10n.text("ProjectUIFolderName")
                panel.nameFieldStringValue = StudioProjectStore.folderName(for: clipName)
                panel.canCreateDirectories = true
                panel.isExtensionHidden = false
                panel.directoryURL = Self.projectSaveStartFolder()
                // The chosen URL is the project folder to create, so its parent is checked.
                guard let chosen = CloudFolderWarning.runPanel(panel, action: .save) else { return }
                folder = chosen
            }
        } catch {
            SaveService.shared.showError(L10n.format("ProjectUILocateFailure", error.studioDisplayMessage))
            return
        }

        let store = store
        let id = projectID
        // Editing waits while the folder is written, so this is what the folder gets.
        let saving = editor?.editableState
        busyMessage = L10n.text("ProjectUISaving")
        Task { [weak self] in
            let result: Result<URL?, Error> = await Task.detached(priority: .userInitiated) {
                Result {
                    // The panel has asked before it hands back a name that is taken.
                    if let linkedFile {
                        try store.updateSavedProject(id: id, projectFile: linkedFile)
                    } else {
                        try store.exportProjectFolder(id: id, to: folder, replacingSavedProject: true)
                    }
                    let file = linkedFile ?? folder.appendingPathComponent(folder.lastPathComponent)
                        .appendingPathExtension(StudioProjectStore.projectFileExtension)
                    #if APPSTORE
                    let bookmark = try folder.bookmarkData(options: [.withSecurityScope], includingResourceValuesForKeys: nil, relativeTo: nil)
                    let firstSave = try store.rememberDestination(id: id, file: file, bookmark: bookmark)
                    #else
                    let firstSave = try store.rememberDestination(id: id, file: file)
                    #endif
                    return firstSave ? file : nil
                }
            }.value
            guard let self else { return }
            self.busyMessage = nil
            switch result {
            case .failure(let error):
                SaveService.shared.showError(L10n.format("ProjectUISaveFailure", error.studioDisplayMessage))
            case .success(let firstSavedFile):
                self.projectSaveBaseline = saving
                SaveService.shared.showNotice(L10n.format("ProjectUISavedFolder", folder.lastPathComponent))
                if closingAfterward {
                    self.requestClose?()
                    return
                }
                if let firstSavedFile, CaptureSettings.shared.studioRevealAfterFirstSave {
                    NSWorkspace.shared.activateFileViewerSelecting([firstSavedFile])
                }
            }
        }
    }

    /// Deletes the whole project, after asking: its recordings and every edit. Videos exported
    /// from it and folders it was saved to are files of the user's own and stay. The window
    /// closes. A take, or a project with takes, also says what the other side keeps, as the
    /// Library's prompt does; reading that walks every project, so it is done off the main thread.
    func deleteProject() {
        guard canDeleteProject, !isAskingToDeleteProject else { return }
        pause()
        isAskingToDeleteProject = true

        let store = store
        let currentID = projectID
        Task { [weak self] in
            let summary = await Task.detached(priority: .userInitiated) { () -> StudioProjectSummary? in
                do {
                    return try store.listSummaries().first { $0.id == currentID }
                } catch {
                    // The prompt still opens, without the note.
                    NSLog("Studio could not read the project's takes: %@", error.localizedDescription)
                    return nil
                }
            }.value
            guard let self else { return }
            defer { self.isAskingToDeleteProject = false }
            guard self.canDeleteProject else { return }

            let alert = NSAlert()
            alert.alertStyle = .warning
            alert.messageText = L10n.format("ProjectUIDeleteTitle", self.clipDisplayName)
            alert.informativeText = L10n.text("ProjectUIDeleteDescription")
            if let takeOf = summary?.takeOf {
                let name = takeOf.name.trimmingCharacters(in: .whitespacesAndNewlines)
                alert.informativeText += " " + L10n.format("ProjectListKeepCopy", name.isEmpty ? L10n.text("MenuUntitledRecording") : name)
            }
            if let count = summary?.takeCount, count > 0 {
                alert.informativeText += " " + (count == 1 ? L10n.text("ProjectListKeepTake") : L10n.format("ProjectListKeepTakes", count))
            }
            // Keep standard button contrast and make Cancel the safe default.
            alert.addButton(withTitle: L10n.text("StudioCancel"))
            alert.addButton(withTitle: L10n.text("MenuDeleteProject"))
            guard alert.runModal() == .alertSecondButtonReturn, self.canDeleteProject else { return }

            self.exportState = self.exportState.notClosingAfterward
            self.exportTask?.cancel()
            self.deletesOnClose = true
            self.requestClose?()
        }
    }

    private var isAskingToDeleteProject = false

    /// Asked when the user closes the window. Returns false to keep it open.
    func shouldClose() -> Bool {
        if editorState.trimDraft != nil { endGesture() }
        commitCaptionText()
        if isChoosingDestination { return false }
        if isBusy {
            // The copy runs to its end either way; the window stays to say how it went.
            NSSound.beep()
            return false
        }

        if isExporting {
            let alert = NSAlert()
            alert.messageText = L10n.text("ProjectUIExportRunning")
            alert.informativeText = L10n.text("ProjectUICloseExport")
            if finishedCaptionDraft != nil {
                alert.informativeText += " " + L10n.text("ProjectUILoseDraft")
            }
            alert.addButton(withTitle: L10n.text("ProjectUIKeepExporting"))
            alert.addButton(withTitle: L10n.text("ProjectUIStopClose"))
            guard alert.runModal() == .alertSecondButtonReturn else { return false }
            exportState = exportState.notClosingAfterward
            exportTask?.cancel()
            return true
        }

        if finishedCaptionDraft != nil || isGeneratingCaptions {
            let alert = NSAlert()
            alert.messageText = isGeneratingCaptions ? L10n.text("ProjectUIStopGenerating") : L10n.text("ProjectUICloseWithoutApplying")
            alert.informativeText = L10n.text("ProjectUIKeepCaptions")
            alert.addButton(withTitle: L10n.text("TrimKeepEditing"))
            alert.addButton(withTitle: L10n.text("ProjectUIContinueClosing"))
            guard alert.runModal() == .alertSecondButtonReturn else { return false }
            if isGeneratingCaptions {
                captionJob = nil
                captionResultAfterGesture = nil
                captionGenerationTask?.cancel()
                captionGenerationTask = nil
                isStoppingCaptionGeneration = false
            }
        }

        switch closePrompt {
        case .none:
            return true
        case .draft:
            return askAboutDraft()
        case .unsavedChanges:
            return askAboutUnsavedChanges()
        }
    }

    /// What closing asks, from whether the project has a folder and changes the folder does not.
    var closePrompt: StudioClosePrompt {
        guard isReady, let editor else { return .none }
        let hasFolder = hasSavedProjectFolder
        return StudioClosePrompt.resolve(
            isReady: true,
            hasSavedProjectFolder: hasFolder,
            hasChangesSinceSave: hasFolder && editor.editableState != projectSaveBaseline
        )
    }

    /// Whether the project is linked to a folder whose project file is still there.
    private var hasSavedProjectFolder: Bool {
        guard let file = try? savedProjectFile() else { return false }
        return FileManager.default.fileExists(atPath: file.path)
    }

    private func offerMovieWithoutCaptions(in alert: NSAlert, keepingDraft: Bool) -> Bool {
        guard activeCaptionsStale, canExport else { return false }
        alert.informativeText += "\n\n" + (keepingDraft ? L10n.text("ProjectUICaptionlessDraft")
            : L10n.text("ProjectUICaptionlessSave"))
        alert.addButton(withTitle: L10n.text("ProjectUIExportWithoutCaptions"))
        return true
    }

    private func askAboutDraft() -> Bool {
        pause()
        let alert = NSAlert()
        if isPlanned {
            alert.messageText = L10n.text("ProjectUIKeepPlan")
            alert.informativeText = L10n.text("ProjectUIKeepPlanDescription")
        } else {
            alert.messageText = L10n.text("ProjectUIKeepRecording")
            alert.informativeText = L10n.text("ProjectUIDraftDescription")
        }
        alert.addButton(withTitle: L10n.text("ProjectUIKeepDraft"))
        // Standard styling keeps Delete legible against either alert appearance.
        alert.addButton(withTitle: L10n.text("StudioLabelDelete"))
        let offersMovie = offerMovieWithoutCaptions(in: alert, keepingDraft: true)
        alert.addButton(withTitle: L10n.text("StudioCancel"))

        switch alert.runModal() {
        case .alertFirstButtonReturn:
            return true
        case .alertSecondButtonReturn:
            deletesOnClose = true
            return true
        case .alertThirdButtonReturn where offersMovie:
            requestExportOptions(closingAfterward: true)
            return false
        default:
            return false
        }
    }

    private func askAboutUnsavedChanges(offeringExport: Bool = true) -> Bool {
        pause()
        let alert = NSAlert()
        alert.messageText = L10n.format("ProjectUISaveChangesTitle", clipDisplayName)
        alert.informativeText = L10n.text("ProjectUIUnsavedChanges")
        alert.addButton(withTitle: L10n.text("StudioLabelSave"))
        alert.addButton(withTitle: L10n.text("ProjectUIDontSave"))
        let offersMovie = offeringExport && offerMovieWithoutCaptions(in: alert, keepingDraft: false)
        alert.addButton(withTitle: L10n.text("StudioCancel"))

        switch alert.runModal() {
        case .alertFirstButtonReturn:
            saveProjectFolder(closingAfterward: true)
            return false
        case .alertSecondButtonReturn:
            if let projectSaveBaseline {
                editor?.restore(projectSaveBaseline)
                // Written when the window closes.
                hasUnsavedEdits = true
            }
            return true
        case .alertThirdButtonReturn where offersMovie:
            requestExportOptions(closingAfterward: true)
            return false
        default:
            return false
        }
    }

    /// Called once, when the window is closing for good.
    func tearDown() {
        guard !isTornDown else { return }
        if !deletesOnClose, editorState.trimDraft != nil { endGesture() }
        if !deletesOnClose { commitCaptionText() }
        isTornDown = true
        destinationScope?.stopAccessingSecurityScopedResource()
        destinationScope = nil
        saveTask?.cancel()
        gesturePreviewTask?.cancel()
        previewTask?.cancel()
        sourceEventsTask?.cancel()
        assemblyTask?.cancel()
        takeNoticeTask?.cancel()
        exportTask?.cancel()
        frameTask?.cancel()
        gifTask?.cancel()
        gifRequestID = nil
        openGifRequests.removeAll()
        // An editor opened from here stays open, and brings nothing back when it closes.
        frameAnnotation.detach()
        captionGenerationTask?.cancel()
        captionJob = nil
        captionResultAfterGesture = nil
        finishedCaptionDraft = nil
        captionNoticeTimer?.cancel()
        captionReplay = nil
        rateObservation?.invalidate()
        rateObservation = nil
        if let timeObserver, let player {
            player.removeTimeObserver(timeObserver)
        }
        timeObserver = nil
        player?.pause()
        player?.replaceCurrentItem(with: nil)
        isPlaying = false

        if deletesOnClose {
            do {
                try store.delete(id: projectID)
            } catch {
                SaveService.shared.showError(L10n.format("ProjectUIDeleteFailure", error.studioDisplayMessage))
            }
            return
        }

        saveNow()
        markLastUsed()
        if isReady, let project = manifest, !project.isPlanOnly, let paths {
            let projectEvents = events
            let posterSize = Self.renderSize(for: project, longSide: Self.posterLongSide)
            // The Clips Library thumbnail. It outlives the window on purpose.
            Task {
                try? await StudioExporter.writePoster(
                    project: project,
                    events: projectEvents,
                    paths: paths,
                    posterURL: paths.posterURL,
                    renderSize: posterSize,
                    time: 0
                )
            }
        }
    }

    // MARK: - Private: Edits

    /// Where the selection goes after an edit.
    private enum SelectionAfterEdit {
        /// The edit did not say. The selection follows the zoom, the cut, or the speed change it
        /// was on.
        case follow

        /// The edit knows where its zoom went, or that it is gone.
        case zoom(Int?)

        /// The edit knows where its cut went, or that it is gone.
        case cut(Int?)

        /// The edit knows where its speed change went, or that it is gone.
        case speed(Int?)

        /// The edit knows where its annotation went, or that it is gone.
        case annotation(Int?)
    }

    /// The picture can change without re-planning the timeline, sound or selection.
    private func editCanvasGesture<Value: Equatable>(
        _ field: KeyPath<StudioEditorModel, Value>, _ change: (inout StudioEditorModel) -> Void
    ) {
        guard isEditable, !isTornDown else { return }
        guard isInGesture, var model = editor, model.isGroupingEdits else {
            edit(change)
            return
        }
        model.sceneTime = playhead
        let before = model[keyPath: field]
        change(&model)
        guard before != model[keyPath: field] else { return }
        editorState.model = model
        requestGesturePreview()
    }

    private func requestGesturePreview() {
        hasUnsavedEdits = true
        if !gestureChanged {
            saveTask?.cancel()
            saveTask = nil
            gestureChanged = true
            refreshGesturePreview()
            return
        }

        scheduleGesturePreview()
    }

    private func scheduleGesturePreview() {
        // Never restart the delay on a new sample: even a continuous drag gets live frames.
        guard gesturePreviewTask == nil else { return }
        gesturePreviewTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 16_000_000)
            guard !Task.isCancelled, let self, !self.isTornDown else { return }
            self.gesturePreviewTask = nil
            self.refreshGesturePreview()
        }
    }

    private func refreshGesturePreview() {
        if audioClipGainGestureChanged, let manifest {
            playback?.updateAudioClipGain(from: manifest)
        } else {
            refreshPreview()
        }
    }

    private func edit(_ change: (inout StudioEditorModel) -> Void) {
        editAndSelect { model in
            change(&model)
            return .follow
        }
    }

    /// An edit to the scene the playhead is in: its layout, its bubble, its split, or how it is
    /// entered.
    private func editCurrentScene(_ change: (inout StudioEditorModel) -> Void) {
        holdSceneForDrag()
        edit(change)
    }

    /// Stops playback before a drag changes the scene the playhead is in. A drag is many changes,
    /// and while the recording plays the playhead may come into the next scene before the drag is
    /// over: the rest of the drag would then change that scene as well. A change that stands
    /// alone, such as a key or a choice from a menu, is over at once and leaves playback alone.
    /// So does a drag in a recording with one scene, which has no other scene to come into.
    private func holdSceneForDrag() {
        guard isInGesture, isPlaying, scenes.count > 1 else { return }
        pause()
    }

    /// An edit to one zoom. The selection goes with the zoom when it is the selected one. An edit
    /// that is refused, because the project cannot be edited just now, leaves the zoom where it was.
    @discardableResult
    private func editZoom(
        at index: Int,
        _ change: (inout StudioEditorModel) -> StudioZoomEditResult
    ) -> StudioZoomEditResult {
        var result = StudioZoomEditResult(changed: false, index: index)
        let isSelected = selectedZoomIndex == index
        editAndSelect { model in
            result = change(&model)
            return isSelected ? .zoom(result.index) : .follow
        }
        return result
    }

    /// An edit to one cut. The selection goes with the cut when it is the selected one. An edit
    /// that is refused, because the project cannot be edited just now, leaves the cut where it was.
    @discardableResult
    private func editCut(
        at index: Int,
        _ change: (inout StudioEditorModel) -> StudioCutEditResult
    ) -> StudioCutEditResult {
        var result = StudioCutEditResult(changed: false, index: index)
        let isSelected = selectedCutIndex == index
        editAndSelect { model in
            result = change(&model)
            return isSelected ? .cut(result.index) : .follow
        }
        return result
    }

    /// An edit to one speed change. The selection goes with it when it is the selected one. An
    /// edit that is refused, because the project cannot be edited just now, leaves it where it was.
    @discardableResult
    private func editSpeed(
        at index: Int,
        _ change: (inout StudioEditorModel) -> StudioSpeedEditResult
    ) -> StudioSpeedEditResult {
        var result = StudioSpeedEditResult(changed: false, index: index)
        let isSelected = selectedSpeedIndex == index
        editAndSelect { model in
            result = change(&model)
            return isSelected ? .speed(result.index) : .follow
        }
        return result
    }

    private func editAndSelect(_ change: (inout StudioEditorModel) -> SelectionAfterEdit) {
        guard isEditable, var model = editor else { return }
        if timelineMap != nil, isPlaying { pause() }
        // An edit to the layout changes the scene the playhead is in.
        model.sceneTime = playhead
        let before = model.editableState
        let zoomsBefore = model.project.zooms
        let cutsBefore = model.project.edits.cuts
        let speedBefore = model.project.edits.speed
        let annotationsBefore = model.project.overlays.annotations
        let selection = change(&model)
        let previousClip = editor?.selectedClip?.id
        let isChanged = model.editableState != before
        if isChanged {
            do { try updateTimeline(StudioTimelineMap(project: model.manifest), for: model.manifest) } catch {
                SaveService.shared.showError(error.studioDisplayMessage)
                return
            }
        }
        editor = model
        if previousClip != model.selectedClip?.id {
            clearClipSelection()
            loadSelectedEvents()
            seek(to: model.playbackStart)
        }

        // Through an edit that did not say, the selection follows the zoom, the cut, or the speed
        // change it was on.
        var zoomIndex = selectedZoomIndex
        var cutIndex = selectedCutIndex
        var speedIndex = selectedSpeedIndex
        var annotationIndex = selectedAnnotationIndex
        if isChanged, let selected = zoomIndex {
            zoomIndex = StudioEditorModel.zoomIndex(following: selected, from: zoomsBefore, to: model.project.zooms)
        }
        if isChanged, let selected = cutIndex {
            cutIndex = StudioEditorModel.cutIndex(following: selected, from: cutsBefore, to: model.project.edits.cuts)
        }
        if isChanged, let selected = speedIndex {
            speedIndex = StudioEditorModel.speedIndex(following: selected, from: speedBefore, to: model.project.edits.speed)
        }

        if isChanged, let selected = annotationIndex {
            annotationIndex = StudioEditorModel.annotationIndex(following: selected, from: annotationsBefore, to: model.project.overlays.annotations)
        }

        // One selection: an edit that says where a zoom is lets go of a cut and a speed change,
        // and so on. An edit to the selected zoom finds nothing else selected, so only adding one
        // does.
        switch selection {
        case .follow:
            break
        case .zoom(let index):
            zoomIndex = index
            cutIndex = nil
            speedIndex = nil
            annotationIndex = nil
        case .cut(let index):
            cutIndex = index
            zoomIndex = nil
            speedIndex = nil
            annotationIndex = nil
        case .speed(let index):
            speedIndex = index
            zoomIndex = nil
            cutIndex = nil
            annotationIndex = nil
        case .annotation(let index):
            annotationIndex = index
            zoomIndex = nil
            cutIndex = nil
            speedIndex = nil
        }
        setSelectedZoomIndex(zoomIndex)
        setSelectedCutIndex(cutIndex)
        setSelectedSpeedIndex(speedIndex)
        setSelectedAnnotationIndex(annotationIndex)

        // An edit that says which zoom, cut, or speed change it left selected shows its panel.
        // Adding one does, from the timeline, the menu, or the keyboard.
        switch selection {
        case .follow:
            break
        case .zoom:
            if selectedZoomIndex != nil { showInspectorPanel(.zoom) }
        case .cut:
            if selectedCutIndex != nil { showInspectorPanel(.cut) }
        case .speed:
            if selectedSpeedIndex != nil { showInspectorPanel(.speed) }
        case .annotation:
            if selectedAnnotationIndex != nil { showInspectorPanel(.annotate) }
        }

        guard isChanged else { return }
        hasUnsavedEdits = true
        scheduleSave()
        if isPlaying, model.isAtPlaybackEnd(playhead) {
            pause()
        }
        // The edit may have changed whether the project is muted, or how fast it plays here.
        applySpeedAndSound(at: playhead)
        refreshPreview()
    }

    /// Sets the selection to a zoom that exists, or to none. It is published only when it changes.
    private func setSelectedZoomIndex(_ index: Int?) {
        var valid: Int?
        if let index, zooms.indices.contains(index) {
            valid = index
        }
        if selectedZoomIndex != valid {
            selectedZoomIndex = valid
        }
    }

    /// Sets the selection to a cut that exists, or to none. It is published only when it changes.
    private func setSelectedCutIndex(_ index: Int?) {
        var valid: Int?
        if let index, cuts.indices.contains(index) {
            valid = index
        }
        if selectedCutIndex != valid {
            selectedCutIndex = valid
        }
    }

    /// Sets the selection to a speed change that exists, or to none. It is published only when it
    /// changes.
    private func setSelectedSpeedIndex(_ index: Int?) {
        var valid: Int?
        if let index, speedChanges.indices.contains(index) {
            valid = index
        }
        if selectedSpeedIndex != valid {
            selectedSpeedIndex = valid
        }
    }

    /// Sets the selection to an annotation that exists, or to none. It is published only when it
    /// changes.
    private func setSelectedAnnotationIndex(_ index: Int?) {
        var valid: Int?
        if let index, annotations.indices.contains(index) {
            valid = index
        }
        if selectedAnnotationIndex != valid {
            selectedAnnotationIndex = valid
        }
    }

    /// Tells the model where the playhead is once it has moved into another scene. The model is
    /// published, so it is told then and not for every frame that plays. Every edit tells it again.
    private func followPlayheadIntoScene() {
        guard let editor, editor.sceneIndex(at: playhead) != editor.currentSceneIndex else { return }
        self.editor?.sceneTime = playhead
    }

    /// Says through VoiceOver what the screen alone shows.
    private func announce(_ message: String) {
        AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
    }

    /// Redraws the preview for the current project. Only a new canvas size rebuilds the player
    /// item, and one rebuild runs at a time: an edit that arrives during one is applied when it
    /// has ended, so the preview always ends on the latest edit.
    private func refreshPreview() {
        guard let model = editor else { return }
        if model.isPlanOnly {
            releasePlayback()
            return
        }
        guard let playback else {
            // The first take of a plan has landed, or its timeline has clips again.
            startPlayback(for: model)
            return
        }
        needsPreviewRefresh = true
        guard !isRefreshingPreview else { return }
        isRefreshingPreview = true

        previewTask = Task { [weak self] in
            while true {
                guard let self, !self.isTornDown, self.needsPreviewRefresh else { break }
                self.needsPreviewRefresh = false
                await self.applyPreview(to: playback)
            }
            self?.isRefreshingPreview = false
        }
    }

    private func applyPreview(to playback: StudioPlayback) async {
        guard let model = editor else { return }
        let size = Self.renderSize(for: model.manifest, longSide: Self.previewLongSide)
        // During a drag the canvas keeps its size. A crop changes the size with every step, and
        // every new size rebuilds the player item. The size is applied when the drag ends.
        let newSize: CGSize? = (size == previewSize || isInGesture) ? nil : size
        if let newSize {
            previewSize = newSize
        }

        do {
            let previousItem = playback.player.currentItem
            let newPaths = pendingPlaybackPaths
            pendingPlaybackPaths = nil
            // A slider drag does not rebuild the composition for each new video annotation timing.
            playback.setUnfadedAnnotation(unfadedAnnotation)
            let item = try await playback.apply(project: model.previewProject, paths: newPaths, renderSize: newSize,
                                                holdingVideoOverlayTiming: isInGesture)
            guard !isTornDown else { return }
            if item !== previousItem {
                if audioClipGainGestureChanged, let manifest {
                    playback.updateAudioClipGain(from: manifest)
                }
                // A new player item starts at zero, so put the playhead back. Whether to go on
                // playing is asked now and not before the wait above: a pause, a scrub or a
                // frame step that came in while the item was being built has to hold.
                seek(to: playhead)
                if isPlaying {
                    play(playback.player, from: playhead)
                }
            }
        } catch {
            guard !isTornDown else { return }
            // An earlier composition must never play sound a newly added silence removes.
            if model.manifest.schemaVersion >= 3 {
                pause()
                player?.replaceCurrentItem(with: nil)
                becomeUnavailable(L10n.format("ProjectUIPreviewFailure", error.studioDisplayMessage))
            } else {
                SaveService.shared.showError(L10n.format("ProjectUIPreviewFailure", error.studioDisplayMessage))
            }
        }
    }

    private func scheduleSave() {
        saveTask?.cancel()
        saveTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 600_000_000)
            guard !Task.isCancelled else { return }
            self?.saveNow()
        }
    }

    /// Writes an edit that is still waiting for its save, when the app is about to quit. Quitting
    /// closes no window, so without this the last change made before a quit would be lost.
    func saveBeforeQuitting() {
        guard !isTornDown else { return }
        if editorState.trimDraft != nil { endGesture() }
        commitCaptionText()
        saveNow()
        markLastUsed()
    }

    /// Writes down that the project was in use until now, when its window closes or the app
    /// quits. Cleanup removes the recordings of an exported project some days after it was last
    /// open, and counts from this time. Counted from when the editor opened, a project whose
    /// editor stayed open for longer than that would be removed the moment the editor closed,
    /// by the cleanup that follows every close. A project that was never read has nothing to
    /// write down, and a failure here is not reported: the edits are saved separately.
    private func markLastUsed() {
        guard editor != nil, let saved = try? store.markOpened(id: projectID) else { return }
        editor?.refreshBookkeeping(from: saved)
    }

    /// Writes the edits into the project on disk. Only the edited parts are replaced, so export
    /// links or names changed elsewhere (the Clips Library, for example) are not overwritten.
    @discardableResult
    private func saveNow() -> Bool {
        saveTask?.cancel()
        saveTask = nil
        guard hasUnsavedEdits, let model = editor else { return true }
        do {
            guard let diskState else { throw StudioProjectError.invalidProject(L10n.text("ProjectUIReopenToSave")) }
            let saved = try store.saveEdits(model.editableState, id: projectID, expected: diskState)
            self.diskState = StudioEditableState(project: saved)
            editor?.refreshBookkeeping(from: saved)
            hasUnsavedEdits = false
            return true
        } catch {
            SaveService.shared.showError(L10n.format("ProjectUISaveFailure", error.studioDisplayMessage))
            return false
        }
    }

    // MARK: - Private: Playback

    /// While paused, the selected annotation is drawn without its fades, so it can be seen and
    /// edited at any playhead. Playing, and every export, fade it (section 6.10).
    private var unfadedAnnotation: StudioUnfadedAnnotation? {
        guard !isPlaying, let index = selectedAnnotationIndex, annotations.indices.contains(index) else { return nil }
        return StudioUnfadedAnnotation(clipID: selectedClipID, index: index, id: annotations[index].id)
    }

    /// Tells the player which annotation to draw without its fades, and redraws the paused frame
    /// when that changed. An edit tells it again before it redraws.
    private func syncUnfadedAnnotation() {
        guard let playback, playback.setUnfadedAnnotation(unfadedAnnotation), !isPlaying else { return }
        playback.forceRedraw()
    }

    private func makePlayback(for model: StudioEditorModel, paths: StudioProjectPaths) -> StudioPlayback {
        let size = Self.renderSize(for: model.manifest, longSide: Self.previewLongSide)
        previewSize = size
        return StudioPlayback(project: model.previewProject, events: events, paths: paths, renderSize: size)
    }

    private func attach(_ newPlayback: StudioPlayback, for model: StudioEditorModel) {
        newPlayback.player.isMuted = timelineMap == nil && model.project.audio.muted
        newPlayback.player.actionAtItemEnd = .pause
        observe(newPlayback.player)
        player = newPlayback.player
    }

    /// A plan with nothing recorded has no preview. The player goes, and comes back with a take.
    private func releasePlayback() {
        guard playback != nil || player != nil else { return }
        previewTask?.cancel()
        previewTask = nil
        isRefreshingPreview = false
        needsPreviewRefresh = false
        rateObservation?.invalidate()
        rateObservation = nil
        if let timeObserver, let player { player.removeTimeObserver(timeObserver) }
        timeObserver = nil
        player?.pause()
        player?.replaceCurrentItem(with: nil)
        isPlaying = false
        player = nil
        playback = nil
        pendingPlaybackPaths = nil
    }

    private func startPlayback(for model: StudioEditorModel) {
        guard isReady, !isStartingPlayback, !isTornDown, let paths else { return }
        isStartingPlayback = true
        pendingPlaybackPaths = nil
        let newPlayback = makePlayback(for: model, paths: paths)
        Task { [weak self] in
            do {
                try await newPlayback.makePlayerItem()
                guard let self else { return }
                self.isStartingPlayback = false
                guard !self.isTornDown, let current = self.editor, !current.isPlanOnly else { return }
                self.playback = newPlayback
                self.attach(newPlayback, for: current)
                // Edits made while the player was being built are in the editor.
                self.refreshPreview()
                self.seek(to: self.playhead)
            } catch {
                guard let self else { return }
                self.isStartingPlayback = false
                guard !self.isTornDown else { return }
                SaveService.shared.showError(L10n.format("ProjectUIPreviewFailure", error.studioDisplayMessage))
            }
        }
    }

    private func seek(to sourceTime: Double) {
        guard let editor else { return }
        if let id = editor.selectedClip?.id, let map = timelineMap, let clip = map.clips.first(where: { $0.id == id }) {
            var seconds = clip.projectStart + clip.timeMap.sourceToOutput(sourceTime)
            // A clip-local trim handle must not select (and subsequently edit) its neighbour.
            // Scrubbing the project lane itself still gives the exact cut to the following clip.
            if seconds >= clip.projectEnd, clip.projectEnd < map.duration {
                seconds = max(clip.projectStart, clip.projectEnd - 1 / max(1, editor.manifest.sources.screen.frameRate))
            }
            seekProject(to: seconds, preferring: id)
            return
        }
        let time = editor.clampedSourceTime(sourceTime)
        playhead = time
        player?.seek(
            to: CMTime(seconds: time, preferredTimescale: 600),
            toleranceBefore: .zero,
            toleranceAfter: .zero
        )
    }

    /// Shows the frame at a dragged trim handle without moving the playhead or the selection.
    /// Only one seek is ever running, and the newest handle position waits for it, so the picture
    /// follows the handle at the pace the player can seek and the last position is always shown.
    private func chaseTrimPreview(_ draft: StudioTrimDraft) {
        guard player != nil, let seconds = trimPreviewTime(for: draft), let next = trimChase.request(seconds) else { return }
        seekChasing(next, draft: draft)
    }

    private func seekChasing(_ seconds: Double, draft: StudioTrimDraft) {
        guard let player, let editor else {
            trimChase.reset()
            return
        }
        let generation = trimChase.generation
        var tolerance: (before: Double, after: Double) = (0, 0)
        if let id = draft.clipID, let clip = timelineMap?.clips.first(where: { $0.id == id }) {
            let frame = 1 / max(1, editor.manifest.sources.screen.frameRate)
            tolerance = StudioTrimPreview.dragTolerance(at: seconds, isStart: draft.isStart, clip: clip, frameDuration: frame)
        }
        player.seek(
            to: CMTime(seconds: seconds, preferredTimescale: 48_000),
            toleranceBefore: CMTime(seconds: tolerance.before, preferredTimescale: 48_000),
            toleranceAfter: CMTime(seconds: tolerance.after, preferredTimescale: 48_000)
        ) { [weak self] _ in
            Task { @MainActor in
                guard let self, !self.isTornDown, let following = self.trimChase.finish(generation: generation) else { return }
                guard let latest = self.editorState.trimDraft else {
                    self.trimChase.reset()
                    return
                }
                self.seekChasing(following, draft: latest)
            }
        }
    }

    /// Where the player is seeked for a trim handle: a time in the project for a clip on the
    /// timeline, in the recording for a project the player still runs in source time.
    private func trimPreviewTime(for draft: StudioTrimDraft) -> Double? {
        guard let editor else { return nil }
        if let id = draft.clipID, let clip = timelineMap?.clips.first(where: { $0.id == id }) {
            return StudioTrimPreview.projectTime(
                edge: draft.edge, isStart: draft.isStart, clip: clip,
                frameDuration: 1 / max(1, editor.manifest.sources.screen.frameRate)
            )
        }
        return editor.clampedSourceTime(draft.edge)
    }

    private func observe(_ player: AVPlayer) {
        timeObserver = player.addPeriodicTimeObserver(
            forInterval: CMTime(value: 1, timescale: 30),
            queue: .main
        ) { [weak self] time in
            let seconds = time.seconds
            MainActor.assumeIsolated {
                guard let self else { return }
                self.playerDidReach(seconds)
            }
        }
        rateObservation = player.observe(\.rate, options: [.new]) { [weak self] _, _ in
            Task { @MainActor in
                guard let self else { return }
                self.playerRateDidChange()
            }
        }
    }

    private func playerDidReach(_ seconds: Double) {
        guard isPlaying, seconds.isFinite, let editor else { return }
        if finishCaptionReplayIfNeeded(at: seconds, editor: editor) { return }
        if finishHighlightPlaybackIfNeeded(at: seconds) { return }
        if let timelineMap {
            showProjectPosition(seconds)
            if seconds >= timelineMap.duration { pause() }
            return
        }
        if !editor.isAtPlaybackEnd(seconds), let target = editor.cutSkipTarget(at: seconds) {
            // Playback has reached a cut and goes on from its end. The player reports times inside
            // the cut until its seek has landed. Those do not send it there again, and they leave
            // the playhead where it was sent.
            if target != cutSkipTarget {
                cutSkipTarget = target
                seek(to: target)
                applySpeedAndSound(at: target)
            }
            return
        }

        // The player reports once for every thirtieth of a second of the recording, which at
        // eight times the speed is eight times as often by the clock. The playhead, and all that
        // is drawn from it, moves no more often than it does at the recording's own speed.
        let isAtEnd = editor.isAtPlaybackEnd(seconds)
        let now = ProcessInfo.processInfo.systemUptime
        if isAtEnd || now - lastPlayheadMove >= 1.0 / 60 {
            lastPlayheadMove = now
            playhead = editor.clampedSourceTime(seconds)
        }
        if isAtEnd {
            pause()
            seek(to: editor.playbackEnd)
        } else {
            applySpeedAndSound(at: seconds)
        }
    }

    private func playerRateDidChange() {
        guard isPlaying, let player, player.rate == 0 else { return }
        // The player stopped by itself: the end of the recording, or an interruption.
        let seconds = player.currentTime().seconds
        if seconds.isFinite, let editor, finishCaptionReplayIfNeeded(at: seconds, editor: editor) { return }
        if seconds.isFinite, restartHighlightLoopIfNeeded(at: seconds) { return }
        captionReplay = nil
        highlightPlayback = nil
        isPlaying = false
        if seconds.isFinite, let editor {
            if timelineMap != nil { showProjectPosition(seconds) } else { playhead = editor.clampedSourceTime(seconds) }
        }
        applySpeedAndSound(at: playhead)
    }

    /// Stop at the end of the passage and leave both comparison texts at its start.
    private func finishCaptionReplayIfNeeded(at playerTime: Double, editor: StudioEditorModel) -> Bool {
        guard let replay = captionReplay else { return false }
        let time = timelineMap == nil ? editor.outputTime(forSourceTime: playerTime) : playerTime
        guard time >= replay.upperBound - 0.000_001 else { return false }
        pause()
        seekProject(to: replay.lowerBound)
        return true
    }

    /// Starts the player at the speed the video has at a source time.
    private func play(_ player: AVPlayer, from sourceTime: Double) {
        requestedRate = timelineMap == nil ? Float(editor?.playbackRate(at: sourceTime) ?? 1) : 1
        player.rate = requestedRate
        applySpeedAndSound(at: sourceTime)
    }

    /// Sets how fast the player plays and whether it is heard, for where playback is. A stretch
    /// at another speed plays at its rate and without sound, as in the export (section 7 of the
    /// project format). A player that is paused, or that has stopped by itself, is not started
    /// by this.
    private func applySpeedAndSound(at sourceTime: Double) {
        guard let player, let editor else { return }
        if timelineMap != nil {
            player.isMuted = false
            return
        }
        let rate = isPlaying ? Float(editor.playbackRate(at: sourceTime)) : 1
        if isPlaying, player.rate != 0, requestedRate != rate {
            requestedRate = rate
            player.rate = rate
        }
        let isMuted = editor.project.audio.muted || rate != 1
        if player.isMuted != isMuted {
            player.isMuted = isMuted
        }
    }

    // MARK: - Private: Helpers

    private static func renderSize(for project: StudioProject, longSide: Double) -> CGSize {
        let size = StudioCanvasMath.exportSize(project: project, longSideLimit: longSide)
        return CGSize(width: max(2, size.width), height: max(2, size.height))
    }

    static func hexString(for color: Color) -> String {
        let nsColor = NSColor(color)
        guard let resolved = nsColor.usingColorSpace(.sRGB) ?? nsColor.usingColorSpace(.deviceRGB) else {
            return "#000000"
        }
        return String(
            format: "#%02X%02X%02X",
            Int((min(max(resolved.redComponent, 0), 1) * 255).rounded()),
            Int((min(max(resolved.greenComponent, 0), 1) * 255).rounded()),
            Int((min(max(resolved.blueComponent, 0), 1) * 255).rounded())
        )
    }
}

// MARK: - Demo Kit

extension StudioViewModel {
    var demoKitSnapshot: StudioDemoKitSnapshot? {
        guard !isTornDown, canExport, !isInGesture,
              let manifest, let paths else { return nil }
        return StudioDemoKitSnapshot(project: manifest, events: events, paths: paths)
    }

    func prepareDemoKit() -> StudioDemoKitSnapshot? {
        commitSegmentText()
        commitCaptionText()
        guard let snapshot = demoKitSnapshot else { return nil }
        pause()
        return snapshot
    }

    func demoKitOutputFolder(_ folder: URL) throws -> URL {
        guard let paths else { throw StudioEditorInputError(L10n.text("ProjectUIClosed")) }
        var projectFolders = [paths.projectDirectory]
        if let linked = (try? savedProjectFile()) ?? (try? store.savedDestination(id: projectID))?.file {
            projectFolders.append(linked.deletingLastPathComponent())
        }
        return try StudioDemoKitFiles.outputFolder(folder, outside: projectFolders)
    }
}

// MARK: - Frame and GIF

extension StudioViewModel {
    private static let gifFailureMessage = L10n.text("ProjectUIGifFailed")

    /// Whether Annotate, Copy and Save Frame, and Make GIF can start: something is recorded, the
    /// preview can be drawn, and no other frame, GIF or export is being prepared.
    var canUseFrame: Bool {
        canExport && !isPreparingFrame && !isPreparingGif
            && !isChoosingExportOptions && !isChoosingAudioExportOptions && !isChoosingDestination
    }

    var makeGifHelp: String {
        if isPlanOnly { return L10n.text("StudioPlanOnlyHelp") }
        return L10n.text("StudioGifHelp")
    }

    /// Opens the finished frame at the playhead in the screenshot editor. Studio stays open and
    /// comes back to the front when the editor closes. One frame is open at a time.
    func annotateFrame() {
        if frameAnnotation.isOpen {
            frameAnnotation.focus()
            return
        }
        renderFrame(failure: L10n.text("ProjectUIOpenFrame")) { viewModel, image in
            viewModel.frameAnnotation.open(image) { [weak viewModel] error in
                guard let viewModel, !viewModel.isTornDown else { return }
                if error != nil {
                    SaveService.shared.showError(L10n.text("ProjectUIOpenFrame"))
                    return
                }
                viewModel.presentWindow?()
                viewModel.announce(L10n.text("ProjectUIBackAnnouncement"))
            }
        }
    }

    func copyFrame() {
        let failure = L10n.text("TrimCopyFailed")
        renderFrame(failure: failure) { viewModel, image in
            guard SaveService.shared.copyImageToClipboard(NSImage(cgImage: image, size: .zero)) else {
                SaveService.shared.showError(failure)
                return
            }
            viewModel.frameCopyFeedback.showToast(L10n.text("TrimCopiedFrame"))
        }
    }

    /// Saves the frame at the playhead into the screenshot folder, as the video editor's Save
    /// Frame as Image does.
    func saveFrame() {
        renderFrame(failure: L10n.text("ProjectUIRetryFrame")) { viewModel, image in
            let outputURL = SaveService.shared.generateURL(for: .screenshot, stemSuffix: "Frame")
            do {
                _ = try ScreenshotCapture.saveImage(image, to: outputURL)
            } catch {
                SaveService.shared.showError(L10n.format("TrimFrameSaveError", error.studioDisplayMessage))
                return
            }
            SaveService.shared.handleSavedFile(url: outputURL, type: .screenshot)
            viewModel.frameCopyFeedback.showToast(L10n.format("ProjectUIFrameSaved", outputURL.lastPathComponent))
        }
    }

    /// Draws the finished frame at the playhead as export draws it, then hands it to `use`.
    private func renderFrame(failure: String, _ use: @escaping (StudioViewModel, CGImage) -> Void) {
        commitSegmentText()
        commitCaptionText()
        guard canUseFrame, let snapshot = demoKitSnapshot else { return }
        pause()
        guard !snapshot.wouldDrawStaleCaptions else {
            SaveService.shared.showError(L10n.text("ProjectUIReviewOrOmit"))
            return
        }
        let time = projectPlayhead
        isPreparingFrame = true
        frameTask = Task { [weak self] in
            do {
                let image = try await StudioFrameExport.frame(
                    project: snapshot.project, events: snapshot.events, paths: snapshot.paths, at: time
                )
                guard let self, self.finishFrameTask() else { return }
                use(self, image)
            } catch {
                guard let self, self.finishFrameTask(), !(error is CancellationError) else { return }
                SaveService.shared.showError(StudioViewModel.frameErrorMessage(error, fallback: failure))
            }
        }
    }

    private func finishFrameTask() -> Bool {
        guard !isTornDown else { return false }
        frameTask = nil
        isPreparingFrame = false
        return true
    }

    private static func frameErrorMessage(_ error: Error, fallback: String) -> String {
        if let exportError = error as? StudioExporter.Error, case .staleFinishedCaptions = exportError {
            return L10n.text("ProjectUIReviewOrOmit")
        }
        return fallback
    }

    // MARK: Make GIF

    /// What the GIF editor suggests saving the GIF as.
    var gifSuggestedName: String {
        let name = project?.name.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return name.isEmpty ? "Studio selection.gif" : StudioProjectStore.folderName(for: name) + " GIF.gif"
    }

    /// Make GIF: the selected highlight goes straight to the GIF editor. With none selected, a
    /// new highlight of the scene under the playhead is kept, selected, and used.
    func makeGif() {
        commitSegmentText()
        commitCaptionText()
        guard canUseFrame, demoKitSnapshot != nil else { return }
        pause()
        if let item = selectedHighlight {
            makeGif(of: item)
            return
        }
        addHighlightAtPlayhead { [weak self] item in
            self?.makeGif(of: item)
        }
    }

    /// Opens the GIF editor on a highlight's range of the finished video.
    func makeGif(of item: StudioHighlightItem) {
        guard let range = item.range else {
            SaveService.shared.showError(L10n.text("StudioGifReview"))
            return
        }
        let gif = StudioGifRange(range).clamped(to: videoDuration)
        guard gif.problem == nil else {
            SaveService.shared.showError(gif.length > StudioGifRange.longest ? L10n.text("StudioGifTooLong") : L10n.text("ProjectUIEmptyHighlight"))
            return
        }
        startGif(gif)
    }

    /// Esc while the GIF is being made. A GIF that is ready by then is let go.
    func cancelGifPreparation() {
        guard isPreparingGif else { return }
        gifTask?.cancel()
        gifTask = nil
        gifRequestID = nil
        isPreparingGif = false
        announce(L10n.text("ProjectUIPreparationCancelled"))
    }

    /// Renders `range` of the finished video, silent at 1x, at the GIF frame rate and width the
    /// video editor's Make GIF from Selection uses, and opens it in the GIF editor. Saving there
    /// records the GIF like any other.
    private func startGif(_ range: StudioGifRange) {
        commitCaptionText()
        guard canUseFrame, let snapshot = demoKitSnapshot else { return }
        pause()
        guard !snapshot.wouldDrawStaleCaptions else {
            SaveService.shared.showError(L10n.text("ProjectUIReviewOrOmit"))
            return
        }
        let settings = CaptureSettings.shared
        let framesPerSecond = settings.gifFrameRate
        let maxWidth = settings.gifMaxWidth
        let name = gifSuggestedName
        let id = UUID()
        let afterClose: @Sendable () -> Void = { [weak self] in
            // The GIF editor closes the source only after its reads have drained.
            Task { @MainActor in
                guard let self else { return }
                self.gifEditorDidClose(id)
            }
        }
        gifRequestID = id
        isPreparingGif = true
        announce(L10n.text("LaneUIPreparingGif"))
        gifTask = Task { [weak self] in
            do {
                let source = try await StudioFrameExport.gifSource(
                    project: snapshot.project, events: snapshot.events, paths: snapshot.paths,
                    range: range, framesPerSecond: framesPerSecond, maxWidth: maxWidth,
                    suggestedName: name, onClose: afterClose
                )
                guard let self, self.finishGifTask(id) else {
                    source.close()
                    return
                }
                self.openGifRequests.insert(id)
                guard let manager = CaptureManager.current, manager.openGifSelection(source) else {
                    self.openGifRequests.remove(id)
                    source.close()
                    SaveService.shared.showError(StudioViewModel.gifFailureMessage)
                    return
                }
            } catch {
                guard let self, self.finishGifTask(id), !(error is CancellationError) else { return }
                SaveService.shared.showError(StudioViewModel.frameErrorMessage(error, fallback: StudioViewModel.gifFailureMessage))
            }
        }
    }

    private func finishGifTask(_ id: UUID) -> Bool {
        guard gifRequestID == id, !isTornDown else { return false }
        gifRequestID = nil
        gifTask = nil
        isPreparingGif = false
        return true
    }

    private func gifEditorDidClose(_ id: UUID) {
        guard openGifRequests.remove(id) != nil, !isTornDown else { return }
        presentWindow?()
        announce(L10n.text("ProjectUIBackAnnouncement"))
    }
}

// MARK: - Highlights

/// The selected highlight playing in the main transport: from In to Out once, or round and round
/// until it is stopped or another highlight is selected.
struct StudioHighlightPlayback: Equatable {
    var key: StudioHighlightKey
    var range: Range<Double>
    var loops: Bool
    /// A loop has been sent back to In and the player has not reported a time before Out yet.
    var restarting = false
}

/// What a new highlight covers: a range of the finished video, or the scene at the playhead.
enum StudioHighlightRequest {
    case range(Range<Double>)
    /// The scene under the playhead, at most 30 seconds. Set In at Playhead starts it at the playhead.
    case scene(startingAtPlayhead: Bool)
    /// Set Out at Playhead with nothing selected: ends at the playhead, from the scene's start at
    /// most 30 seconds earlier.
    case endingAtPlayhead
}

/// A highlight edge or body being dragged on the Highlights lane, or a new highlight being drawn
/// across it. Times are finished-video seconds.
struct StudioHighlightDrag: Equatable {
    /// Nil while a new highlight is drawn.
    var key: StudioHighlightKey?
    var part: StudioLaneBlockPart
    var start: Double
    var end: Double
    var bounds: Range<Double>
}

extension StudioViewModel {
    var selectedHighlight: StudioHighlightItem? {
        guard let key = selectedHighlightKey else { return nil }
        return highlightItems.first { $0.key == key }
    }

    /// Whether highlights can be added or changed now: something is recorded and nothing else is
    /// being changed.
    var canEditHighlights: Bool { canAssemble && !isPlanOnly && editor != nil && videoDuration > 0 }

    /// Whether a highlight can be changed: step highlights are part of the plan.
    func canEdit(_ item: StudioHighlightItem) -> Bool { item.isStep ? canEditPlan : canEditHighlights }

    var isLoopingHighlight: Bool { highlightPlayback?.loops == true }

    /// One frame of the finished video: the shortest a highlight can be, and a handle's step.
    var highlightFrame: Double { 1 / max(1, editor?.manifest.sources.screen.frameRate ?? 30) }

    /// Where the selected clip plays in the finished video.
    var selectedClipProjectRange: Range<Double>? {
        if let map = timelineMap {
            guard let id = selectedClipID, let clip = map.clips.first(where: { $0.id == id }),
                  clip.projectEnd > clip.projectStart else { return nil }
            return clip.projectStart..<clip.projectEnd
        }
        return highlightVideoBounds
    }

    fileprivate func updateHighlights(_ map: StudioTimelineMap?, for manifest: StudioProject) {
        let items = StudioHighlights.items(in: manifest, map: map)
        if items != highlightItems { highlightItems = items }
        if let key = selectedHighlightKey, !items.contains(where: { $0.key == key }) { selectedHighlightKey = nil }
        if let playing = highlightPlayback,
           items.first(where: { $0.key == playing.key })?.range != playing.range || playing.key != selectedHighlightKey {
            pause()
        }
    }

    // MARK: Selection

    /// Selects a highlight, or none. Revealing moves the playhead to its In.
    func selectHighlight(_ key: StudioHighlightKey?, revealing: Bool = false) {
        if key != selectedHighlightKey, highlightPlayback != nil { pause() }
        selectedHighlightKey = key
        guard revealing, let key, let item = highlightItems.first(where: { $0.key == key }) else { return }
        if isTimelineExpanded { setHighlightLaneShown(true) }
        if let range = item.range {
            scrubProject(to: range.lowerBound)
        }
        announce(spokenHighlight(item))
    }

    private func spokenHighlight(_ item: StudioHighlightItem) -> String {
        let detail = item.needsReview ? L10n.text("LaneUIReview") : StudioLaneText.seconds(item.duration)
        return item.isStep
            ? L10n.format("LaneUIStepHighlight", item.tag, item.name, detail)
            : L10n.format("LaneUIHighlightDescription", item.tag, item.name, detail)
    }

    /// Puts the cursor in the selected highlight's name in the highlight bar.
    func renameHighlight(_ item: StudioHighlightItem) {
        selectHighlight(item.key)
        highlightRenameRequest += 1
    }

    func jumpToHighlight(_ item: StudioHighlightItem, out: Bool) {
        guard let range = item.range else {
            SaveService.shared.showError(L10n.text("StudioGifReview"))
            return
        }
        selectHighlight(item.key)
        scrubProject(to: out ? max(range.lowerBound, range.upperBound - highlightFrame) : range.lowerBound)
    }

    // MARK: Lane

    /// The selected clip's highlights as the lane draws them, in the clip's source time.
    var highlightBands: [StudioHighlightBand] {
        guard let map = timelineMap, let id = selectedClipID, let clip = map.clips.first(where: { $0.id == id }) else { return [] }
        return highlightItems.compactMap { StudioHighlights.band(for: $0, on: clip) }
    }

    /// The finished time of a point on the lane, which is in the selected clip's source time.
    func highlightProjectTime(forLaneTime sourceTime: Double) -> Double? {
        guard sourceTime.isFinite else { return nil }
        if let map = timelineMap, let id = selectedClipID { return map.projectTime(clipID: id, sourceTime: sourceTime) }
        return editor?.outputTime(forSourceTime: sourceTime)
    }

    /// Where a finished time is on the lane, kept to the selected clip. In takes the first frame
    /// after a cut, Out the end of what played before it.
    func highlightLaneTime(forProjectTime time: Double, isStart: Bool) -> Double? {
        guard time.isFinite else { return nil }
        if let map = timelineMap, let id = selectedClipID, let clip = map.clips.first(where: { $0.id == id }) {
            let local = min(max(0, time - clip.projectStart), clip.timeMap.outputDuration)
            return StudioHighlightAnchors.sourceTime(atOutput: local, in: clip.timeMap, isStart: isStart)
        }
        return editor?.sourceTime(forOutputTime: time)
    }

    /// The finished video, where a highlight that is not a step's can go.
    var highlightVideoBounds: Range<Double>? { videoDuration > 0 ? 0..<videoDuration : nil }

    /// Where a dragged edge can snap to on the lane, in the selected clip's source time: the
    /// playhead, the trim edges, cut edges, scene changes, marked moments, other highlights' edges
    /// and chapter boundaries.
    func highlightSnapTargets(excluding key: StudioHighlightKey?) -> [Double] {
        guard let editor else { return [] }
        var targets: [Double] = [playhead, editor.trimStart, editor.trimEnd]
        for cut in cuts { targets += [cut.start, cut.end] }
        targets += scenes.map(\.start)
        let clipID = selectedClipID ?? StudioTimelineMap.singleRecordingClipID
        targets += markedMoments.filter { $0.clipID == clipID }.map(\.sourceTime)
        for band in highlightBands where band.item.key != key { targets += [band.sourceStart, band.sourceEnd] }
        if let clip = selectedClipID.flatMap({ id in timelineMap?.clips.first { $0.id == id } }) {
            for chapter in highlightChapters {
                for time in [chapter.start, chapter.end] where time >= clip.projectStart && time <= clip.projectEnd {
                    if let lane = highlightLaneTime(forProjectTime: time, isStart: true) { targets.append(lane) }
                }
            }
        }
        return targets
    }

    /// The plan's chapters, for "From Chapter".
    var highlightChapters: [StudioPlanChapter] {
        manifest.flatMap { StudioPlanChapters(manifest: $0, map: timelineMap)?.rows } ?? []
    }

    /// Starts dragging on the lane. Playback stops; nothing is edited until the drag ends.
    func beginHighlightDraft() {
        if isPlaying { pause() }
        highlightChase.reset()
    }

    /// Where the dragged highlight goes with the dragged edge at lane time `laneTime` (for the
    /// body, its In). Shows that edge in the preview, at most one seek at a time. Not an edit.
    func draftHighlight(_ drag: StudioHighlightDrag, edgeLaneTime laneTime: Double) -> Range<Double>? {
        guard let time = highlightProjectTime(forLaneTime: laneTime) else { return nil }
        return draftHighlight(drag, time: time)
    }

    /// As above, with the dragged edge at finished time `time`.
    func draftHighlight(_ drag: StudioHighlightDrag, time: Double) -> Range<Double>? {
        guard canEditHighlights || (drag.key?.segmentID != nil && canEditPlan),
              let timing = StudioEditorModel.highlightTiming(
                start: drag.start, end: drag.end, part: drag.part, time: time,
                bounds: drag.bounds, frame: highlightFrame
              ), timing.end > timing.start else { return nil }
        let range = timing.start..<timing.end
        let edge = drag.part == .end && time >= drag.start ? max(range.lowerBound, range.upperBound - highlightFrame) : range.lowerBound
        chaseHighlightPreview(drag.part == .end && time < drag.start ? range.lowerBound : edge)
        return range
    }

    /// Ends a drag on the lane with one edit: the new highlight, or the moved one. The playhead
    /// goes to the edge last shown.
    func commitHighlightDraft(_ drag: StudioHighlightDrag, range: Range<Double>?) {
        highlightChase.reset()
        guard let range, range.upperBound > range.lowerBound else {
            // Back to the playhead's frame.
            scrubProject(to: projectPlayhead)
            return
        }
        let edge = drag.part == .end ? max(range.lowerBound, range.upperBound - highlightFrame) : range.lowerBound
        if let key = drag.key {
            _ = setHighlightRange(key, range)
        } else {
            createHighlight(.range(range))
        }
        if timelineMap != nil { scrubProject(to: edge) }
    }

    private func chaseHighlightPreview(_ time: Double) {
        guard player != nil, let editor else { return }
        let playerTime = timelineMap == nil ? editor.sourceTime(forOutputTime: time) : time
        guard let next = highlightChase.request(playerTime) else { return }
        seekHighlightChasing(next)
    }

    private func seekHighlightChasing(_ seconds: Double) {
        guard let player else {
            highlightChase.reset()
            return
        }
        let generation = highlightChase.generation
        player.seek(
            to: CMTime(seconds: seconds, preferredTimescale: 48_000),
            toleranceBefore: .zero,
            toleranceAfter: .zero
        ) { [weak self] _ in
            Task { @MainActor in
                guard let self, !self.isTornDown,
                      let following = self.highlightChase.finish(generation: generation) else { return }
                self.seekHighlightChasing(following)
            }
        }
    }

    // MARK: Adding

    /// Adds a highlight of the scene under the playhead, selects it, then hands it to `then`.
    func addHighlightAtPlayhead(then: ((StudioHighlightItem) -> Void)? = nil) {
        createHighlight(.scene(startingAtPlayhead: false), then: then)
    }

    /// The selected clip as it plays, trim and all.
    func addHighlightFromTrimRange() {
        if let map = timelineMap, let id = selectedClipID, let clip = map.clips.first(where: { $0.id == id }) {
            createHighlight(.range(clip.projectStart..<clip.projectEnd))
        } else if videoDuration > 0 {
            createHighlight(.range(0..<videoDuration))
        }
    }

    func addHighlight(fromChapter chapter: StudioPlanChapter) {
        guard chapter.end > chapter.start else { return }
        createHighlight(.range(chapter.start..<chapter.end), name: StudioPlanChapters.publicTitle(chapter.workingTitle))
    }

    /// Five seconds around a marked moment, inside the video.
    func addHighlight(around moment: StudioTimelineMap.Moment) {
        let lower = max(0, moment.projectTime - 2.5)
        let upper = min(videoDuration, moment.projectTime + 2.5)
        guard upper > lower else { return }
        createHighlight(.range(lower..<upper))
    }

    /// Adds a project highlight, selects it, and hands it to `then`. A project below version 4
    /// asks first, and is upgraded in the same undo step; a single recording becomes a one-clip
    /// timeline in that step too.
    func createHighlight(_ request: StudioHighlightRequest, name: String? = nil, then: ((StudioHighlightItem) -> Void)? = nil) {
        commitSegmentText()
        commitCaptionText()
        guard canEditHighlights, let manifest, let editor else { return }
        if manifest.schemaVersion < StudioProjectHighlight.minimumSchemaVersion, !confirmHighlightUpgrade(project: manifest) { return }
        let id = UUID().uuidString
        let trimmed = name?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let title = trimmed.isEmpty ? StudioHighlights.nextName(existing: StudioHighlights.names(in: manifest)) : trimmed
        let frame = highlightFrame
        let key = StudioHighlightKey(segmentID: nil, id: id)
        let finish: () -> Void = { [weak self] in
            guard let self, let item = self.highlightItems.first(where: { $0.key == key }) else { return }
            if self.isTimelineExpanded { self.setHighlightLaneShown(true) }
            self.selectHighlight(key)
            if let range = item.range {
                self.announce(L10n.format("ProjectUIHighlightAdded", item.name, StudioEditorModel.formattedTime(range.lowerBound), StudioEditorModel.formattedTime(range.upperBound)))
            } else {
                self.announce(L10n.format("ProjectUIAdded", self.spokenHighlight(item)))
            }
            guard let then else { return }
            // An assembly is still finishing when it reports; what comes next starts after it.
            DispatchQueue.main.async { then(item) }
        }
        guard let map = timelineMap else {
            guard manifest.schemaVersion < 2, !manifest.isPlanOnly else { return }
            let playheadTime = editor.outputTime(forSourceTime: playhead)
            runAssembly(message: L10n.text("ProjectUIAddingHighlight"), didCommit: finish) { [self] destination in
                let prepared = try await store.prepareTimelineBase(destination: destination)
                guard let clipID = prepared.base.timeline?.clips.first?.id,
                      let converted = try StudioTimelineMap(project: prepared.base) else {
                    throw StudioEditorInputError(L10n.text("ProjectUINoVideoForHighlight"))
                }
                var model = StudioEditorModel(project: prepared.base)
                model.selectClip(id: clipID)
                guard let range = StudioViewModel.highlightRange(
                        request, in: prepared.base, map: converted, playhead: playheadTime, frame: frame),
                      model.setProjectHighlight(id: id, name: title, range: range) else {
                    throw StudioEditorInputError(L10n.text("ProjectUIHighlightError"))
                }
                return (model.manifest, clipID, [prepared])
            }
            return
        }
        guard let range = Self.highlightRange(request, in: manifest, map: map, playhead: projectPlayhead, frame: frame) else {
            SaveService.shared.showError(L10n.text("ProjectUIHighlightError"))
            return
        }
        var added = false
        edit { added = $0.setProjectHighlight(id: id, name: title, range: range) }
        guard added else {
            SaveService.shared.showError(L10n.text("ProjectUIHighlightError"))
            return
        }
        finish()
    }

    private static func highlightRange(
        _ request: StudioHighlightRequest, in project: StudioProject, map: StudioTimelineMap, playhead: Double, frame: Double
    ) -> Range<Double>? {
        switch request {
        case .range(let range):
            return range
        case .scene(let startingAtPlayhead):
            return StudioHighlights.defaultRange(in: project, map: map, playhead: playhead, frame: frame,
                                                 startingAtPlayhead: startingAtPlayhead)
        case .endingAtPlayhead:
            return StudioHighlights.rangeEnding(in: project, map: map, playhead: playhead, frame: frame)
        }
    }

    /// As finished captions confirm theirs: once, before the edit that upgrades the project.
    private func confirmHighlightUpgrade(project: StudioProject) -> Bool {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = L10n.text("StudioSpeechUpgradeQuestion")
        alert.informativeText = L10n.text("ProjectUIHighlightUpgrade")
        if project.schemaVersion == 1 {
            alert.informativeText += " " + L10n.text("StudioSpeechOneClip")
            if project.sources.screen.external {
                alert.informativeText += " " + L10n.text("StudioSpeechCopyOriginal")
            }
        }
        alert.addButton(withTitle: L10n.text("StudioCancel"))
        let copy = project.schemaVersion == 1 && project.sources.screen.external
        alert.addButton(withTitle: copy ? L10n.text("ProjectUICopyAdd") : L10n.text("ProjectUIUpgradeAdd"))
        return alert.runModal() == .alertSecondButtonReturn
    }

    // MARK: Changing

    /// Moves a highlight to finished-time `range`, as one edit. A step highlight stays in its step.
    @discardableResult
    func setHighlightRange(_ key: StudioHighlightKey, _ range: Range<Double>) -> Bool {
        commitSegmentText()
        commitCaptionText()
        guard let item = highlightItems.first(where: { $0.key == key }) else { return false }
        if let segmentID = key.segmentID {
            guard canEditPlan, let step = segmentStep(segmentID, narrationIDs: []) else { return false }
            let lower = min(max(0, range.lowerBound - step.origin), step.duration)
            let upper = min(max(lower, range.upperBound - step.origin), step.duration)
            guard upper > lower else { return false }
            return saveHighlight(for: step, narrationIDs: [], id: key.id, name: item.name, range: lower..<upper)
        }
        guard canEditHighlights else { return false }
        var changed = false
        edit { changed = $0.setProjectHighlight(id: key.id, name: item.name, range: range) }
        return changed || item.range == range
    }

    /// Set In at Playhead (Shift-I). With no highlight selected, starts a new one at the playhead
    /// that ends with the scene, at most 30 seconds later.
    func setHighlightInAtPlayhead() {
        guard let item = selectedHighlight else {
            createHighlight(.scene(startingAtPlayhead: true))
            return
        }
        let bounds = item.bounds ?? highlightVideoBounds ?? 0..<0
        let frame = highlightFrame
        let start = min(max(projectPlayhead, bounds.lowerBound), bounds.upperBound - frame)
        var end = item.range?.upperBound ?? min(bounds.upperBound, start + StudioHighlights.defaultMaximumLength)
        if end - start < frame {
            // In past Out keeps the highlight's length.
            end = min(bounds.upperBound, start + max(frame, item.range.map { $0.upperBound - $0.lowerBound } ?? frame))
        }
        guard end > start else { return }
        if setHighlightRange(item.key, start..<end) { announce(L10n.format("ProjectUIInSet", StudioEditorModel.formattedTime(start))) }
    }

    /// Set Out at Playhead (Shift-O). With no highlight selected, adds one that ends at the
    /// playhead and starts with the scene, at most 30 seconds earlier. An Out before the In
    /// keeps the highlight's length.
    func setHighlightOutAtPlayhead() {
        guard let item = selectedHighlight else {
            createHighlight(.endingAtPlayhead)
            return
        }
        let bounds = item.bounds ?? highlightVideoBounds ?? 0..<0
        let frame = highlightFrame
        let end = max(min(projectPlayhead, bounds.upperBound), bounds.lowerBound + frame)
        var start = item.range?.lowerBound ?? max(bounds.lowerBound, end - StudioHighlights.defaultMaximumLength)
        if end - start < frame {
            start = max(bounds.lowerBound, end - max(frame, item.range.map { $0.upperBound - $0.lowerBound } ?? frame))
        }
        guard end > start else { return }
        if setHighlightRange(item.key, start..<end) { announce(L10n.format("ProjectUIOutSet", StudioEditorModel.formattedTime(end))) }
    }

    func renameHighlight(_ key: StudioHighlightKey, to name: String) {
        commitSegmentText()
        commitCaptionText()
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, let item = highlightItems.first(where: { $0.key == key }), item.name != trimmed else { return }
        if let segmentID = key.segmentID {
            guard canEditPlan, var updated = manifest,
                  let segmentIndex = updated.plan?.segments.firstIndex(where: { $0.id == segmentID }),
                  let index = updated.plan?.segments[segmentIndex].highlights.firstIndex(where: { $0.id == key.id }) else { return }
            updated.plan?.segments[segmentIndex].highlights[index].name = trimmed
            do { try commitAssembly(updated, selecting: selectedClipID) } catch { SaveService.shared.showError(error.studioDisplayMessage) }
            return
        }
        guard canEditHighlights else { return }
        edit { _ = $0.renameProjectHighlight(id: key.id, to: trimmed) }
    }

    func removeHighlight(_ item: StudioHighlightItem) {
        if let segmentID = item.key.segmentID {
            if removeHighlight(item.key.id, from: segmentID), selectedHighlightKey == item.key { selectedHighlightKey = nil }
            return
        }
        commitSegmentText()
        commitCaptionText()
        guard canEditHighlights else { return }
        var removed = false
        edit { removed = $0.removeProjectHighlight(id: item.key.id) }
        guard removed else { return }
        if selectedHighlightKey == item.key { selectedHighlightKey = nil }
        announce(L10n.format("ProjectUIRemoved", item.name))
    }

    func duplicateHighlight(_ item: StudioHighlightItem) {
        commitSegmentText()
        commitCaptionText()
        guard let manifest else { return }
        let newID = UUID().uuidString
        if let segmentID = item.key.segmentID {
            var updated = manifest
            guard canEditPlan,
                  let segmentIndex = updated.plan?.segments.firstIndex(where: { $0.id == segmentID }),
                  let index = updated.plan?.segments[segmentIndex].highlights.firstIndex(where: { $0.id == item.key.id }),
                  var copy = updated.plan?.segments[segmentIndex].highlights[index] else { return }
            copy.id = newID
            copy.name = StudioHighlights.nextName(existing: StudioHighlights.names(in: manifest))
            updated.plan?.segments[segmentIndex].highlights.insert(copy, at: index + 1)
            do {
                try commitAssembly(updated, selecting: selectedClipID)
                selectHighlight(StudioHighlightKey(segmentID: segmentID, id: newID))
            } catch {
                SaveService.shared.showError(error.studioDisplayMessage)
            }
            return
        }
        guard canEditHighlights else { return }
        var copied: String?
        edit { copied = $0.duplicateProjectHighlight(id: item.key.id, newID: newID) }
        if let copied { selectHighlight(StudioHighlightKey(segmentID: nil, id: copied)) }
    }

    /// Fix: keeps the end that still resolves and moves the other inside the clip or step, or
    /// gives a step highlight from another take the same place in the current take. Then selects it.
    func fixHighlight(_ item: StudioHighlightItem) {
        guard item.needsReview, let manifest else { return }
        let range: Range<Double>?
        if let segmentID = item.key.segmentID {
            guard let highlight = highlights(for: segmentID).first(where: { $0.id == item.key.id }),
                  let step = segmentStep(segmentID, narrationIDs: []),
                  let local = StudioHighlights.fixedStepRange(manifest, segmentID: segmentID, highlight: highlight) else {
                SaveService.shared.showError(L10n.text("ProjectUIHighlightLost"))
                return
            }
            range = (local.lowerBound + step.origin)..<(local.upperBound + step.origin)
        } else {
            guard let map = timelineMap, let highlight = manifest.highlights.first(where: { $0.id == item.key.id }) else { return }
            range = StudioHighlights.fixedProjectRange(highlight, in: map)
        }
        guard let range else {
            SaveService.shared.showError(L10n.text("ProjectUIHighlightLost"))
            return
        }
        if setHighlightRange(item.key, range) {
            selectHighlight(item.key, revealing: true)
        }
    }

    // MARK: Playing

    /// Plays a highlight from In to Out in the main transport, once or on a loop.
    func playHighlight(_ item: StudioHighlightItem, loop: Bool) {
        guard isEditable, !isPlanOnly, timelineMap != nil else { return }
        guard let range = item.range else {
            SaveService.shared.showError(L10n.text("StudioGifReview"))
            return
        }
        commitCaptionText()
        selectHighlight(item.key)
        pause()
        seekProject(to: range.lowerBound)
        togglePlayback()
        if isPlaying {
            highlightPlayback = StudioHighlightPlayback(key: item.key, range: range, loops: loop)
        }
    }

    /// L: loops the selected highlight, or stops the loop.
    func toggleHighlightLoop() {
        if isLoopingHighlight {
            pause()
            return
        }
        guard let item = selectedHighlight else { return }
        playHighlight(item, loop: true)
    }

    fileprivate func finishHighlightPlaybackIfNeeded(at seconds: Double) -> Bool {
        guard let playing = highlightPlayback, timelineMap != nil else { return false }
        guard seconds >= playing.range.upperBound - 0.000_001 else {
            if playing.restarting { highlightPlayback?.restarting = false }
            return false
        }
        if playing.loops {
            if !playing.restarting {
                highlightPlayback?.restarting = true
                seekProject(to: playing.range.lowerBound)
            }
            return true
        }
        pause()
        seekProject(to: playing.range.lowerBound)
        return true
    }

    /// The player stopped by itself at the end of the video while a highlight that ends there loops.
    fileprivate func restartHighlightLoopIfNeeded(at seconds: Double) -> Bool {
        guard let playing = highlightPlayback, playing.loops, let player, timelineMap != nil,
              seconds >= playing.range.upperBound - 0.05 else { return false }
        highlightPlayback?.restarting = true
        seekProject(to: playing.range.lowerBound)
        play(player, from: playhead)
        return true
    }

    // MARK: Exporting

    /// Make GIF's help for the selected highlight: why it can't, or what it does.
    var makeGifReason: String? {
        guard let item = selectedHighlight else { return nil }
        if item.needsReview { return L10n.text("StudioGifReview") }
        if item.duration > StudioGifRange.longest + 0.000_001 { return L10n.text("StudioGifTooLong") }
        return nil
    }

    var canExportHighlightVideo: Bool { canExport && selectedHighlight?.range != nil }

    /// Exports a highlight's range of the finished video as a new MP4, with the export choice
    /// last used. The project's own export, poster and bookkeeping are left alone.
    func exportHighlightVideo(_ chosen: StudioHighlightItem? = nil) {
        commitSegmentText()
        commitCaptionText()
        guard let item = chosen ?? selectedHighlight, !isTornDown, canExport, exportState.isIdle, !isChoosingDestination,
              let paths else { return }
        guard let range = item.range else {
            SaveService.shared.showError(L10n.text("StudioGifReview"))
            return
        }
        guard !activeCaptionsStale else {
            reviewCaptionsBeforeExport()
            return
        }
        pause()
        let title = StudioPlanChapters.publicTitle(item.name) ?? clipName
        guard let destination = chooseExportDestination(paths: paths, suggestedName: title, title: L10n.text("ProjectUIExportHighlight")) else { return }
        guard !FileManager.default.fileExists(atPath: destination.url.path) else {
            SaveService.shared.showError(L10n.text("ProjectUIHighlightExists"))
            return
        }
        commitCaptionText()
        guard !isTornDown, canExport, paths == self.paths, saveNow(), let editor,
              highlightItems.first(where: { $0.key == item.key })?.range == range,
              let movie = Self.movieProject(editor.manifest, omittingCaptions: false) else {
            SaveService.shared.showError(L10n.text("ProjectUIHighlightChanged"))
            return
        }
        let choice = CaptureSettings.shared.studioExportChoice
        exportState = .exporting(.video, progress: 0, closingAfterward: false)
        let outputURL = destination.url
        let target = destination.target
        let projectEvents = events
        let exportedSize = StudioExportPresets.size(project: movie, resolution: choice.resolution)
        let renderSize = CGSize(width: exportedSize.width, height: exportedSize.height)
        let quality = choice.quality
        let codec = CaptureSettings.shared.videoCodec
        let reportProgress = exportProgressReporter()
        exportTask = Task { [weak self] in
            let hasAccess = outputURL.startAccessingSecurityScopedResource()
            defer { if hasAccess { outputURL.stopAccessingSecurityScopedResource() } }
            do {
                let url = try await StudioExporter.export(
                    project: movie,
                    events: projectEvents,
                    paths: paths,
                    outputURL: outputURL,
                    renderSize: renderSize,
                    codec: codec,
                    quality: quality,
                    onProgress: reportProgress,
                    destination: target,
                    outputRange: range
                ).url
                guard let self else { return }
                self.exportState = .idle
                SaveService.shared.handleSavedFile(url: url, type: .video)
                self.announce(L10n.format("ProjectUIExported", item.name))
            } catch is CancellationError {
                self?.exportDidNotFinish(message: nil)
            } catch {
                DiagnosticReporting.reportFailure(.studioExport, stage: .render, error: error)
                self?.exportDidNotFinish(message: error.studioDisplayMessage)
            }
        }
    }
}
