import AVFoundation
import Foundation

/// Which edge of the selection stopped at a limit, so the trimmer can say why it did not move.
enum VideoTrimLimit: Equatable {
    case sourceStart
    case sourceEnd
    case minimumLength

    var announcement: String {
        switch self {
        case .sourceStart: L10n.text("TrimSourceStart")
        case .sourceEnd: L10n.text("TrimSourceEnd")
        case .minimumLength: L10n.text("TrimMinimumLength")
        }
    }
}

/// Selection rules on the source clock. In is inclusive and Out is exclusive.
enum VideoTrimRange {
    static let tolerance = 0.001

    static func minimumLength(duration: Double) -> Double {
        min(0.1, max(0, duration))
    }

    /// Clamps only In, so the ends never swap.
    static func clampStart(_ value: Double, end: Double, duration: Double) -> (value: Double, limit: VideoTrimLimit?) {
        let latest = max(0, end - minimumLength(duration: duration))
        if value < 0 { return (0, .sourceStart) }
        if value > latest { return (latest, .minimumLength) }
        return (value, nil)
    }

    /// Clamps only Out, so the ends never swap.
    static func clampEnd(_ value: Double, start: Double, duration: Double) -> (value: Double, limit: VideoTrimLimit?) {
        let earliest = min(duration, start + minimumLength(duration: duration))
        if value > duration { return (duration, .sourceEnd) }
        if value < earliest { return (earliest, .minimumLength) }
        return (value, nil)
    }

    /// Space resumes inside the selection, or starts again at In from outside it or at Out.
    static func playbackStart(position: Double, start: Double, end: Double) -> Double {
        position >= start - tolerance && position < end - tolerance ? max(position, start) : start
    }

    static func frameDuration(_ seconds: Double?) -> Double {
        guard let seconds, seconds.isFinite, seconds > 0 else { return 1.0 / 30.0 }
        return seconds
    }

    /// Lands on frame starts, so stepping from between two frames reaches the nearer start first.
    static func stepFrame(from position: Double, by offset: Int, frame: Double, duration: Double) -> Double {
        guard duration > 0, frame > 0 else { return 0 }
        let lastFrame = max(0, Int(((duration - tolerance) / frame).rounded(.down)))
        let current = Int(((max(0, position) + tolerance) / frame).rounded(.down))
        let onFrame = abs(Double(current) * frame - position) <= tolerance
        let target: Int
        if offset < 0 {
            target = onFrame ? current + offset : current + offset + 1
        } else {
            target = current + offset
        }
        return Double(min(max(0, target), lastFrame)) * frame
    }

    /// "0:08.500", or "1:02:03.250" for long recordings.
    static func formatTime(_ seconds: Double) -> String {
        let millis = Int((max(0, seconds) * 1000).rounded())
        let hours = millis / 3_600_000
        let minutes = millis / 60_000 % 60
        let secs = millis / 1000 % 60
        let fraction = millis % 1000
        if hours > 0 {
            return String(format: "%d:%02d:%02d.%03d", hours, minutes, secs, fraction)
        }
        return String(format: "%d:%02d.%03d", minutes, secs, fraction)
    }

    /// "8 s", "8.5 s" or "1 min 4.2 s".
    static func formatLength(_ seconds: Double) -> String {
        let tenths = (max(0, seconds) * 10).rounded() / 10
        let minutes = Int(tenths / 60)
        let rest = tenths - Double(minutes * 60)
        let restText = rest == rest.rounded() ? String(Int(rest)) : String(format: "%.1f", rest)
        return minutes > 0 ? "\(minutes) min \(restText) s" : "\(restText) s"
    }
}

/// Moments guide the trimmer or Studio playhead. Only Studio projects persist them, never exports.
enum RecordingMoments {
    /// Marks closer together than this count once.
    static let tolerance = 0.01

    /// Sorted, distinct moments that each land on a frame the trimmer can show. A still screen
    /// sends no new frames, so the picture can end well before Stop while the sound goes on;
    /// pass where the video track ends, and a later mark moves back onto its last frame.
    static func playable(_ marks: [Double], videoEnd: Double, frame: Double) -> [Double] {
        guard videoEnd.isFinite, videoEnd > 0 else { return [] }
        let latest = max(0, videoEnd - VideoTrimRange.frameDuration(frame))
        var moments: [Double] = []
        for mark in marks.filter({ $0.isFinite && $0 >= 0 }).sorted() {
            let moment = min(mark, latest)
            // The same comparison as `next` and `previous`, so every kept moment can be reached.
            if let last = moments.last, moment <= last + tolerance { continue }
            moments.append(moment)
        }
        return moments
    }

    /// Moves marks onto a movie that starts `leadingTrim` seconds into the recording, as the
    /// webcam composite does. Marks in the removed lead-in are dropped.
    static func rebased(_ marks: [Double], leadingTrim: Double) -> [Double] {
        guard leadingTrim.isFinite, leadingTrim > 0 else { return marks }
        return marks.filter { $0 >= leadingTrim }.map { $0 - leadingTrim }
    }

    /// Where the picture ends: the first video track's end, never past the asset's duration.
    static func videoEnd(of asset: AVAsset) async throws -> Double {
        let duration = try await asset.load(.duration).seconds
        guard let track = try await asset.loadTracks(withMediaType: .video).first else { return duration }
        let range = try await track.load(.timeRange)
        guard range.isValid, range.end.isNumeric else { return duration }
        return min(duration, range.end.seconds)
    }

    static func next(after position: Double, in moments: [Double]) -> Int? {
        moments.firstIndex { $0 > position + tolerance }
    }

    static func previous(before position: Double, in moments: [Double]) -> Int? {
        moments.lastIndex { $0 < position - tolerance }
    }

    static func announcement(index: Int, count: Int, at seconds: Double) -> String {
        "Moment \(index + 1) of \(count), \(VideoTrimRange.formatTime(seconds))."
    }

    /// Said when Studio has taken every mark out of a project.
    static func clearedAnnouncement(count: Int) -> String {
        count == 1 ? "Cleared 1 mark." : "Cleared \(count) marks."
    }
}

/// The primary action for the current source and edits.
enum VideoTrimAction: Equatable {
    /// A saved recording without edits: nothing to write.
    case done
    /// A saved recording with edits: a new MP4 beside the kept original.
    case saveCopy
    /// An unsaved take without edits: moved into the save folder without re-encoding.
    case saveRecording
    /// An unsaved take with a shorter selection: only the edit is kept.
    case saveSelectionOnly
    /// An unsaved take with only audio or speed changes: only the edit is kept.
    case saveEditedOnly
    /// An unsaved take with edits, keeping the full recording too.
    case saveBoth

    var writesEdit: Bool {
        switch self {
        case .saveCopy, .saveSelectionOnly, .saveEditedOnly, .saveBoth: true
        case .done, .saveRecording: false
        }
    }

    var keepsTake: Bool {
        self == .saveRecording || self == .saveBoth
    }
}

/// One snapshot of the trimmer, used for every label, the enabled state and the export itself.
struct VideoTrimPlan: Equatable, Sendable {
    static let speedOptions: [Double] = [0.5, 0.75, 1, 1.25, 1.5, 2]

    var duration: Double
    var start: Double
    var end: Double
    var speed: Double = 1
    var removeAudio = false
    var hasAudioTrack = true
    /// False when the audio metadata could not be read, so no result may claim or deny sound.
    var audioKnown = true
    var sourceIsSaved: Bool
    var keepFullRecording = false
    /// Where a new file goes, for example "Movies / TinyClips".
    var folderName = "the save folder"

    static func speedLabel(_ speed: Double) -> String {
        var text = String(format: "%.2f", speed)
        while text.hasSuffix("0") { text.removeLast() }
        if text.hasSuffix(".") { text.removeLast() }
        return "\(text)x"
    }

    var isRangeEdited: Bool {
        start > VideoTrimRange.tolerance || end < duration - VideoTrimRange.tolerance
    }

    var hasNoAudio: Bool { duration > 0 && audioKnown && !hasAudioTrack }

    var removesAudio: Bool { removeAudio && (hasAudioTrack || !audioKnown) }

    var isEdited: Bool {
        isRangeEdited || abs(speed - 1) > 0.0001 || removesAudio
    }

    var action: VideoTrimAction {
        if sourceIsSaved { return isEdited ? .saveCopy : .done }
        guard isEdited else { return .saveRecording }
        if keepFullRecording { return .saveBoth }
        return isRangeEdited ? .saveSelectionOnly : .saveEditedOnly
    }

    /// Whether the keep-both choice applies: only an unsaved take with edits can lose footage.
    var offersKeepFullRecording: Bool { !sourceIsSaved && isEdited }

    var selectionLength: Double { max(0, end - start) }

    var outputDuration: Double {
        speed > 0 ? selectionLength / speed : selectionLength
    }

    var primaryTitle: String {
        switch action {
        case .done: L10n.text("TrimDone")
        case .saveCopy: L10n.text("TrimSaveCopy")
        case .saveRecording: L10n.text("TrimSaveRecording")
        case .saveSelectionOnly: L10n.text("TrimSaveSelection")
        case .saveEditedOnly: L10n.text("TrimSaveEdited")
        case .saveBoth: L10n.text("TrimSaveBoth")
        }
    }

    /// Close can confirm abandoning edits; Done and the native close both keep an unchanged file.
    var closeTitle: String? {
        if !sourceIsSaved { return L10n.text("TrimDiscard") }
        return isEdited ? L10n.text("TrimClose") : nil
    }

    private var audioText: String {
        if hasNoAudio { return L10n.text("TrimNoAudio") }
        if removesAudio { return L10n.text("TrimAudioRemoved") }
        return audioKnown ? L10n.text("TrimAudioIncluded") : L10n.text("TrimRecordedAudio")
    }

    var resultSummary: String {
        // Without readable metadata only the take itself can be saved, exactly as captured.
        guard duration > 0 else {
            return "MP4 · " + (action == .done ? L10n.text("TrimAlreadySaved") : L10n.text("TrimSavedAsCaptured"))
        }
        switch action {
        case .done:
            return "MP4 · \(VideoTrimRange.formatLength(duration)) · \(L10n.text("TrimAlreadySaved"))"
        case .saveRecording:
            return "MP4 · \(VideoTrimRange.formatLength(duration)) · \(audioText)"
        default:
            return "MP4 · \(VideoTrimRange.formatLength(outputDuration)) · \(Self.speedLabel(speed)) · \(audioText)"
        }
    }

    var originalPolicy: String {
        switch action {
        case .done: L10n.text("TrimNoDuplicate")
        case .saveCopy: L10n.format("TrimNewFile", folderName)
        case .saveRecording: L10n.format("TrimNewRecording", folderName)
        case .saveSelectionOnly, .saveEditedOnly:
            L10n.text("TrimOnlyEdited")
        case .saveBoth: L10n.format("TrimBothPolicy", folderName)
        }
    }

    /// Distinguishes the edit's file name from the recording it came from.
    var fileStemSuffix: String? {
        guard action == .saveCopy || action == .saveBoth else { return nil }
        if isRangeEdited { return removesAudio ? "trimmed, no audio" : "trimmed" }
        if removesAudio { return abs(speed - 1) > 0.0001 ? "edited, no audio" : "no audio" }
        return "edited"
    }

    /// Only warn when the silent preview can differ from the saved movie.
    var previewNote: String? {
        guard duration > 0, !hasNoAudio, !removesAudio, abs(speed - 1) > 0.0001 else { return nil }
        return audioKnown
            ? L10n.format("TrimMutedAudio", Self.speedLabel(speed))
            : L10n.format("TrimMutedMaybe", Self.speedLabel(speed))
    }
}

/// A trimmer's paused source clock. Only the edits are serialized, never the cursor or a temporary URL.
struct StudioTrimmerHandoff: Sendable {
    let url: URL
    let source: StudioVideoSourceIdentity
    let plan: VideoTrimPlan
    let initialSourceTime: Double
    /// The moments marked while recording, in the time of `url`. The draft keeps them as its
    /// recording's marks; the trimmer's selection hides but never drops them.
    let moments: [Double]

    init(url: URL, source: StudioVideoSourceIdentity, plan: VideoTrimPlan, playhead: Double, frame: Double,
         moments: [Double] = []) throws {
        guard plan.duration.isFinite, plan.duration > 0,
              plan.start.isFinite, plan.end.isFinite, plan.start >= 0, plan.end <= plan.duration,
              plan.start < plan.end, playhead.isFinite, frame.isFinite, frame > 0,
              plan.speed.isFinite, (StudioTimeMap.slowestRate...StudioTimeMap.fastestRate).contains(plan.speed),
              plan.selectionLength >= min(StudioEditorModel.minimumDuration, plan.duration) - 1e-9 else {
            throw StudioEditorInputError("Studio can't play this selection. Check the video and the In and Out marks.")
        }
        self.url = url
        self.source = source
        self.plan = plan
        self.moments = moments
        let lastFrame = (ceil(plan.end / frame - 1e-9) - 1) * frame
        initialSourceTime = max(plan.start, playhead >= plan.end ? lastFrame : playhead)
    }

    var needsSoundChoice: Bool {
        plan.speed != 1 && !plan.removesAudio && (plan.hasAudioTrack || !plan.audioKnown) && canKeepSpeed
    }

    var canKeepSpeed: Bool {
        let map = StudioTimeMap(sourceDuration: plan.duration, edits: edits(useSelectedSpeed: true))
        return map.outputDuration >= min(StudioEditorModel.minimumDuration, plan.duration) - 1e-9
    }

    func edits(useSelectedSpeed: Bool) -> StudioEdits {
        let speed = StudioSpeedRange(start: plan.start, end: plan.end, rate: plan.speed)
        return StudioEdits(trimStart: plan.start, trimEnd: plan.end,
                           speed: useSelectedSpeed && plan.speed != 1 ? [speed] : [])
    }
}

enum StudioTrimmerChoice {
    case newDraft(useSelectedSpeed: Bool)
    case openExisting
    case back
}

/// Held by one trimmer after commit so a failed preview can retry the same draft.
struct StudioTrimmerDraft: Sendable {
    let project: StudioProject
    let media: StudioVideoSourceIdentity
    let source: StudioVideoSourceIdentity
    let requestedSpeed: Double

    func matches(_ handoff: StudioTrimmerHandoff) -> Bool {
        source == handoff.source && requestedSpeed == handoff.plan.speed
            && project.edits.trimStart == handoff.plan.start && project.edits.trimEnd == handoff.plan.end
            && project.audio.muted == handoff.plan.removesAudio
    }

    var notice: String {
        let start = VideoTrimRange.formatTime(project.edits.trimStart)
        let end = VideoTrimRange.formatTime(project.edits.trimEnd ?? project.sources.screen.duration)
        var message = "Single video layer · \(start)–\(end)"
        if let speed = project.edits.speed.first {
            message += " · \(VideoTrimPlan.speedLabel(speed.rate))"
            if !project.audio.muted { message += " (silent at this speed)" }
        }
        if project.audio.muted { message += " · Muted in Audio" }
        return message
    }
}

/// A continuation is neither a saved movie nor a discarded take.
struct VideoTrimmerResult: Equatable {
    /// The new edited MP4, preferred for the clipboard and Finder.
    var editedURL: URL?
    /// An unsaved take that this trimmer moved into the save folder.
    var savedTakeURL: URL?
    var studioProjectID: String?

    static let none = VideoTrimmerResult()

    var isEmpty: Bool { editedURL == nil && savedTakeURL == nil && studioProjectID == nil }
}
