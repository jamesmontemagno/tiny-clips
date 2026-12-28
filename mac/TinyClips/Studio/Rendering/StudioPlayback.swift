import AVFoundation
import CoreGraphics
import Foundation

// MARK: - Playback

@MainActor
final class StudioPlayback {
    let player: AVPlayer

    private var project: StudioProject
    private var events: StudioEvents
    private var paths: StudioProjectPaths
    private var renderSize: CGSize
    private let renderState: StudioRenderState
    private var timelineSignature: StudioTimelineSignature
    private var currentBuild: StudioCompositionBuildResult?

    // The gains the player item's sound was last mixed with, in the order of the file's tracks.
    private var mixedTrackGains: [[Double]] = []
    // Which sound tracks the mix taps for voice cleanup. A new strength alone needs no new mix.
    private var mixedCleanup: [Bool] = []

    init(
        project: StudioProject,
        events: StudioEvents = StudioEvents(),
        paths: StudioProjectPaths,
        renderSize: CGSize
    ) {
        self.project = project
        self.events = events
        self.paths = paths
        self.renderSize = renderSize
        self.renderState = StudioRenderState(project: project, events: events)
        self.timelineSignature = StudioTimelineSignature(project: project)
        self.player = AVPlayer()
    }

    @discardableResult
    func makePlayerItem() async throws -> AVPlayerItem {
        let build = try await StudioCompositionBuilder.build(
            project: project,
            events: events,
            paths: paths,
            renderSize: renderSize,
            renderState: renderState
        )
        currentBuild = build
        timelineSignature = StudioTimelineSignature(project: project)

        let item = AVPlayerItem(asset: build.composition)
        item.videoComposition = build.videoComposition
        mixedTrackGains = build.trackGains(for: project)
        mixedCleanup = build.updateCleanup(for: project)
        item.audioMix = build.audioMix(gains: mixedTrackGains, cleaned: mixedCleanup)
        player.replaceCurrentItem(with: item)
        return item
    }

    /// Flat previews use source time, even for a retimed selection. Don't enter the editor
    /// until the one requested seek has completed and its player item can play.
    func prepareTrimmerFrame(at seconds: Double, frameDuration: Double) async throws {
        let failure = StudioEditorInputError("Studio couldn't show the selected video frame.")
        guard let item = player.currentItem else { throw failure }
        let deadline = ContinuousClock.now + .seconds(15)
        let timeout = Task {
            try await Task.sleep(until: deadline, clock: .continuous)
            item.cancelPendingSeeks()
        }
        defer { timeout.cancel() }
        player.pause()
        let time = CMTime(seconds: seconds, preferredTimescale: 600_000)
        guard await player.seek(to: time, toleranceBefore: .zero, toleranceAfter: .zero) else {
            throw item.error ?? player.error ?? failure
        }
        while player.status != .readyToPlay || item.status != .readyToPlay {
            guard player.currentItem === item, player.status != .failed, item.status != .failed,
                  ContinuousClock.now < deadline else { throw item.error ?? player.error ?? failure }
            try await Task.sleep(for: .milliseconds(20))
        }
        guard player.currentItem === item, abs(player.currentTime().seconds - seconds) < frameDuration else {
            throw failure
        }
    }

    func prepareNarration(at time: CMTime) async throws {
        let preparationError = StudioEditorInputError("Could not prepare the video for recording.")
        guard let item = player.currentItem else { throw preparationError }
        player.isMuted = true
        player.automaticallyWaitsToMinimizeStalling = false
        guard await player.seek(to: time, toleranceBefore: .zero, toleranceAfter: .zero) else {
            throw item.error ?? player.error ?? StudioEditorInputError("Could not position the video for recording.")
        }

        // A completed seek does not guarantee player readiness; preroll throws an Objective-C exception otherwise.
        let clock = ContinuousClock()
        let deadline = clock.now + .seconds(10)
        while player.status != .readyToPlay {
            guard player.status != .failed, item.status != .failed, clock.now < deadline else {
                throw player.error ?? item.error ?? preparationError
            }
            try await Task.sleep(for: .milliseconds(20))
        }
        try Task.checkCancellation()
        guard item.status != .failed, await player.preroll(atRate: 1) else {
            throw player.error ?? item.error ?? preparationError
        }
    }

    /// Whether the player item was kept for an edit that changes when a video annotation plays.
    var needsRebuild: Bool { renderState.read().timelineSignature != timelineSignature }

    /// Has the paused preview draw `marker`'s annotation without its fades, or every annotation
    /// faded with nil. Returns whether that changed; the caller redraws. Exports build their own
    /// render state and always fade.
    @discardableResult
    func setUnfadedAnnotation(_ marker: StudioUnfadedAnnotation?) -> Bool {
        renderState.setUnfadedAnnotation(marker)
    }

    /// `holdingVideoOverlayTiming` keeps the current player item when only the timing of video
    /// annotations has changed, as it does with every sample of a slider drag. They redraw with
    /// their earlier timing until an apply without it rebuilds the item.
    @discardableResult
    func apply(
        project: StudioProject,
        events: StudioEvents? = nil,
        paths: StudioProjectPaths? = nil,
        renderSize: CGSize? = nil,
        holdingVideoOverlayTiming: Bool = false
    ) async throws -> AVPlayerItem {
        let oldSignature = timelineSignature
        self.project = project
        if let events {
            self.events = events
        }
        if let paths {
            self.paths = paths
        }
        if let renderSize {
            self.renderSize = renderSize
        }
        let newSignature = renderState.update(project: project, events: self.events)
        let sizeChanged = renderSize != nil && self.renderSize != currentBuild?.videoComposition.renderSize

        let held = holdingVideoOverlayTiming && newSignature.differsOnlyInVideoOverlays(from: oldSignature)
        guard (oldSignature != newSignature && !held) || paths != nil || sizeChanged || player.currentItem == nil else {
            if let contexts = currentBuild?.clips, let clips = project.timeline?.clips {
                for (context, clip) in zip(contexts, clips) { context.update(project: project, clip: clip) }
            }
            forceRedraw()
            if let item = player.currentItem {
                remixSoundIfNeeded(of: item, for: project)
                return item
            }
            return try await makePlayerItem()
        }
        return try await makePlayerItem()
    }

    /// Remixes the existing item without updating rendering or caption review during a gain drag.
    func updateAudioClipGain(from project: StudioProject) {
        guard let item = player.currentItem, let build = currentBuild else { return }
        let gains = build.trackGains(for: project)
        guard gains != mixedTrackGains else { return }
        mixedTrackGains = gains
        item.audioMix = build.audioMix(gains: gains, cleaned: mixedCleanup)
    }

    /// Gives the playing item a new mix when a volume has changed or a track starts or stops
    /// being cleaned. A cleanup strength reaches the playing taps without one. The mix is left
    /// alone otherwise, so that edits to the picture never touch the sound.
    private func remixSoundIfNeeded(of item: AVPlayerItem, for project: StudioProject) {
        guard let build = currentBuild else { return }
        let gains = build.trackGains(for: project)
        let cleaned = build.updateCleanup(for: project)
        guard gains != mixedTrackGains || cleaned != mixedCleanup else { return }
        mixedTrackGains = gains
        mixedCleanup = cleaned
        item.audioMix = build.audioMix(gains: gains, cleaned: cleaned)
    }

    func forceRedraw() {
        guard let item = player.currentItem,
              let videoComposition = item.videoComposition else {
            return
        }
        if let copy = videoComposition.mutableCopy() as? AVMutableVideoComposition {
            copy.customVideoCompositorClass = videoComposition.customVideoCompositorClass
            copy.instructions = videoComposition.instructions
            item.videoComposition = copy
        } else {
            item.videoComposition = videoComposition
        }
    }

    /// Seeks use a 600 Hz clock, while the compositor draws whole frames. An annotation added
    /// between frame boundaries must start on the frame already in view, not the next one.
    static func frameTime(at seconds: Double, frameDuration: CMTime) -> Double {
        let seekTime = CMTime(seconds: seconds, preferredTimescale: 600)
        let ticks = CMTimeConvertScale(
            seekTime,
            timescale: frameDuration.timescale,
            method: .roundTowardNegativeInfinity
        )
        let frame = ticks.value / frameDuration.value
        return CMTime(value: frame * frameDuration.value, timescale: frameDuration.timescale).seconds
    }
}
