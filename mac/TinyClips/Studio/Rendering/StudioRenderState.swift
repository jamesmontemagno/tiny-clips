import AVFoundation
import Foundation

// MARK: - Render State

struct StudioRenderSnapshot: Sendable {
    var project: StudioProject
    var events: StudioEvents
    var timeMap: StudioTimeMap
    let timelineSignature: StudioTimelineSignature
    /// What the video shows, in output time. Empty when the project does not draw its captions.
    var captions: [StudioResolvedCaption]

    init(project: StudioProject, events: StudioEvents, previous: Self? = nil) {
        self.project = project
        self.events = events
        timelineSignature = StudioTimelineSignature(project: project)
        timeMap = StudioTimeMap(sourceDuration: project.sources.screen.duration, edits: project.edits)
        if let finished = project.timeline?.finishedCaptions, finished.active {
            if !finished.overlay.enabled {
                captions = []
            } else if let previous, previous.canReuseFinishedCues(for: project, signature: timelineSignature) {
                captions = previous.captions
            } else {
                captions = StudioCaptionResolver.resolve(project: project)
            }
        } else {
            captions = project.overlays.captions.enabled
                ? StudioCaptionResolver.resolve(captions: project.captions, timeMap: timeMap)
                : []
        }
    }

    /// An annotation drag can refresh the preview every frame. Don't re-hash the mix for it.
    /// The playback signature deliberately omits gain-only remixes and same-source take changes.
    private func canReuseFinishedCues(for next: StudioProject, signature: StudioTimelineSignature) -> Bool {
        guard let before = project.timeline, let after = next.timeline,
              timelineSignature == signature, before.finishedCaptions == after.finishedCaptions,
              project.audio == next.audio, before.audioClips == after.audioClips else { return false }
        return zip(before.clips, after.clips).allSatisfy { old, new in
            old.audio == new.audio && old.takeId == new.takeId
        }
    }
}

struct StudioTimelineSignature: Equatable, Sendable {
    struct Clip: Equatable, Sendable {
        let id: String
        let sourceID: String
        let start: Double
        let end: Double
        let transitionIn: StudioClipTransition
        let edits: StudioEdits
        let muted: Bool
        let silences: [StudioTimeRange]
    }

    /// What places a video annotation on its composition track (section 6.10). Where it is drawn
    /// and how it looks only redraw.
    struct VideoOverlay: Equatable, Sendable {
        let clipID: String
        let index: Int
        let id: String
        let file: String?
        let start: Double
        let end: Double
        let mediaStart: Double
        let mediaLoop: Bool
    }

    var videoOverlays: [VideoOverlay] = []
    var narration: [StudioAudioClip] = []
    var audioSources: [StudioAudioSource] = []
    var clips: [Clip]?
    var registry: [StudioMediaSource]?
    var screenFile: String
    var cameraFile: String?
    var screenDuration: Double
    var cameraDuration: Double?
    var cameraStartOffset: Double?
    var edits: StudioEdits
    var audioMuted: Bool
    var frameRate: Double

    init(project: StudioProject) {
        if project.schemaVersion >= 2 {
            registry = project.mediaSources
            audioSources = project.timeline?.audioSources ?? []
            narration = (project.timeline?.audioClips ?? []).map { clip in
                var placement = clip
                placement.volume = 1 // Gain and voice cleanup alone remix the current item.
                placement.cleanup = nil
                return placement
            }
            let files = Dictionary((project.overlaySources ?? []).map { ($0.id, $0.file) }, uniquingKeysWith: { first, _ in first })
            videoOverlays = (project.timeline?.clips ?? []).flatMap { clip in
                (clip.overlays ?? project.overlays).annotations.enumerated().compactMap { index, annotation in
                    annotation.kind == StudioAnnotationKind.video
                        ? VideoOverlay(clipID: clip.id, index: index, id: annotation.id, file: annotation.mediaSourceId.flatMap { files[$0] },
                                       start: annotation.start, end: annotation.end,
                                       mediaStart: annotation.mediaStart, mediaLoop: annotation.mediaLoop)
                        : nil
                }
            }
            clips = project.timeline?.clips.map {
                Clip(id: $0.id, sourceID: $0.sourceId, start: $0.sourceStart, end: $0.sourceEnd,
                     transitionIn: $0.transitionIn, edits: $0.edits, muted: ($0.audio ?? project.audio).muted,
                     silences: $0.audio?.silences ?? [])
            }
        }
        screenFile = project.sources.screen.file
        cameraFile = project.sources.camera?.file
        screenDuration = project.sources.screen.duration
        cameraDuration = project.sources.camera?.duration
        cameraStartOffset = project.sources.camera?.startOffset
        edits = project.edits
        audioMuted = project.audio.muted
        frameRate = project.sources.screen.frameRate
    }

    /// Whether only when video annotations play has changed, with every clip, sound and file placed
    /// as before.
    func differsOnlyInVideoOverlays(from other: Self) -> Bool {
        var placed = other
        placed.videoOverlays = videoOverlays
        return placed == self && other.videoOverlays != videoOverlays
    }
}

/// A v2 instruction feeds the existing single-recording resolver a source-local view. This
/// projection is never persisted. In particular, the registered dimensions remain coded
/// dimensions on disk; layout uses the displayed dimensions after the file's transform.
struct StudioClipRenderContext {
    let source: StudioMediaSource
    let displaySize: CGSize
    let state: StudioRenderState

    init(project: StudioProject, clip: StudioTimelineClip, source: StudioMediaSource,
         displaySize: CGSize, events: StudioEvents) {
        self.source = source
        self.displaySize = displaySize
        state = StudioRenderState(project: Self.projection(project, clip, source, displaySize), events: events)
    }

    func update(project: StudioProject, clip: StudioTimelineClip) {
        state.update(project: Self.projection(project, clip, source, displaySize))
    }

    private static func projection(_ project: StudioProject, _ clip: StudioTimelineClip,
                                   _ source: StudioMediaSource, _ displaySize: CGSize) -> StudioProject {
        var local = clip.resolvedProject(in: project, source: source)
        local.sources.screen.width = Int(displaySize.width.rounded())
        local.sources.screen.height = Int(displaySize.height.rounded())
        if project.timeline?.finishedCaptions?.active == true {
            local.overlays.captions.enabled = false
        }
        return local
    }
}

/// The annotation the paused editor draws without its fades, by the clip it is in (nil for a
/// single recording), its place in that clip's annotations, and its id.
struct StudioUnfadedAnnotation: Equatable, Sendable {
    var clipID: String?
    var index: Int
    var id: String
}

final class StudioRenderState: @unchecked Sendable {
    private let lock = NSLock()
    private var snapshot: StudioRenderSnapshot
    private var unfaded: StudioUnfadedAnnotation?

    init(project: StudioProject, events: StudioEvents = StudioEvents()) {
        snapshot = StudioRenderSnapshot(project: project, events: events)
    }

    func read() -> StudioRenderSnapshot {
        lock.lock()
        let current = snapshot
        lock.unlock()
        return current
    }

    /// What the editor's paused preview draws without its fades. A state made for an export never has one.
    var unfadedAnnotation: StudioUnfadedAnnotation? {
        lock.lock()
        defer { lock.unlock() }
        return unfaded
    }

    /// Whether `marker` is new.
    @discardableResult
    func setUnfadedAnnotation(_ marker: StudioUnfadedAnnotation?) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        guard unfaded != marker else { return false }
        unfaded = marker
        return true
    }

    /// Nil means clip mode. An active track with no drawable cues still replaces every clip.
    var finishedCaptions: (cues: [StudioResolvedCaption], overlay: StudioCaptionOverlay, language: String?)? {
        lock.lock()
        defer { lock.unlock() }
        guard let track = snapshot.project.timeline?.finishedCaptions, track.active else { return nil }
        return (snapshot.captions, track.overlay, track.language)
    }

    @discardableResult
    func update(project: StudioProject, events: StudioEvents? = nil) -> StudioTimelineSignature {
        lock.lock()
        snapshot = StudioRenderSnapshot(project: project, events: events ?? snapshot.events, previous: snapshot)
        let signature = snapshot.timelineSignature
        lock.unlock()
        return signature
    }

    @discardableResult
    func update(events: StudioEvents) -> StudioTimelineSignature {
        lock.lock()
        snapshot.events = events
        let signature = snapshot.timelineSignature
        lock.unlock()
        return signature
    }
}
