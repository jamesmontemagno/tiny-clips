import Foundation

// MARK: - Editor Geometry

/// Where the canvas sits inside the preview view, and how to convert between the two.
/// Both spaces have their origin at the top left.
struct StudioEditorCanvasGeometry: Equatable, Sendable {
    var viewSize: CGSize
    var canvasSize: CGSize
    var canvasRectInView: StudioRect

    /// The canvas point under a view point, or nil when the view point is outside the canvas.
    func canvasPoint(fromViewPoint point: CGPoint) -> CGPoint? {
        guard canvasRectInView.width > 0, canvasRectInView.height > 0 else { return nil }
        let x = (point.x - canvasRectInView.x) / canvasRectInView.width * canvasSize.width
        let y = (point.y - canvasRectInView.y) / canvasRectInView.height * canvasSize.height
        guard x >= 0, x <= canvasSize.width, y >= 0, y <= canvasSize.height else { return nil }
        return CGPoint(x: x, y: y)
    }

    func viewPoint(fromCanvasPoint point: CGPoint) -> CGPoint {
        CGPoint(
            x: canvasRectInView.x + (point.x / max(1, canvasSize.width)) * canvasRectInView.width,
            y: canvasRectInView.y + (point.y / max(1, canvasSize.height)) * canvasRectInView.height
        )
    }

    /// Canvas pixels per view point.
    var canvasPixelsPerViewPoint: Double {
        canvasRectInView.width > 0 ? Double(canvasSize.width) / canvasRectInView.width : 1
    }
}

// MARK: - Lane Blocks

/// What a press on a block of the zoom, cut, or speed lane takes hold of: the whole block, to
/// move it, or one of its ends, to change when it starts or stops.
enum StudioLaneBlockPart: Equatable, Sendable {
    case body
    case start
    case end
}

/// How one block of a lane whose blocks may overlap is drawn among the others. Blocks that
/// overlap, directly or through others between them, form a group that shows one label: the
/// selected block's when it is in the group, otherwise the one drawn on top. The others show
/// only their fill, so no words are painted over other words.
struct StudioLaneOverlap: Equatable, Sendable {
    /// The first block of the group, in the order the blocks are given.
    var group: Int
    /// How many blocks are in the group: 1 when the block overlaps no other.
    var count: Int
    var showsLabel: Bool

    var overlapsOthers: Bool { count > 1 }
}

// MARK: - Editable State

/// What closing Studio asks. A project saved to a folder asks only when it has changes the folder
/// does not have; any other project is a draft, and is asked whether to keep it or delete it.
enum StudioClosePrompt: Equatable {
    /// Closes without asking.
    case none
    /// Keep as Draft, Delete, or Cancel.
    case draft
    /// Save, Don't Save, or Cancel.
    case unsavedChanges

    static func resolve(isReady: Bool, hasSavedProjectFolder: Bool, hasChangesSinceSave: Bool) -> StudioClosePrompt {
        guard isReady else { return .none }
        guard hasSavedProjectFolder else { return .draft }
        return hasChangesSinceSave ? .unsavedChanges : .none
    }
}

/// The parts of a project the editor changes. Undo, redo, and "changed since export" work on this
/// value, so they never touch the project's bookkeeping (exports, dates, name, sources).
struct StudioEditableState: Equatable, Sendable {
    var schemaVersion: Int
    var timelineSources: StudioSources?
    /// A single recording's marks, which Clear all marks takes out. A timeline keeps its marks in
    /// `timelineSources` and `mediaSources`, so this is nil for one.
    var recordingMoments: [Double]?
    var mediaSources: [StudioMediaSource]?
    var overlaySources: [StudioOverlaySource]?
    var timeline: StudioTimeline?
    var plan: StudioPlan?
    var canvas: StudioCanvas
    var screen: StudioScreenStyle
    var camera: StudioCameraStyle
    var scenes: [StudioScene]
    var zooms: [StudioZoom]
    var edits: StudioEdits
    var audio: StudioAudio
    var overlays: StudioOverlays
    var captions: StudioCaptions
    var highlights: [StudioProjectHighlight]

    init(project: StudioProject) {
        schemaVersion = project.schemaVersion
        timelineSources = project.schemaVersion >= 2 ? project.sources : nil
        recordingMoments = project.schemaVersion >= 2 ? nil : project.sources.screen.moments
        mediaSources = project.mediaSources
        overlaySources = project.overlaySources
        timeline = project.timeline
        plan = project.plan
        canvas = project.canvas
        screen = project.screen
        camera = project.camera
        scenes = project.scenes
        zooms = project.zooms
        edits = project.edits
        audio = project.audio
        overlays = project.overlays
        captions = project.captions
        highlights = project.highlights
    }

    func applied(to project: StudioProject) -> StudioProject {
        var copy = project
        copy.schemaVersion = schemaVersion
        if let timelineSources {
            copy.sources = timelineSources
        } else {
            copy.sources.screen.moments = recordingMoments
        }
        copy.mediaSources = mediaSources
        copy.overlaySources = overlaySources
        copy.timeline = timeline
        copy.plan = plan
        copy.canvas = canvas
        copy.screen = screen
        copy.camera = camera
        copy.scenes = scenes
        copy.zooms = zooms
        copy.edits = edits
        copy.audio = audio
        copy.overlays = overlays
        copy.captions = captions
        copy.highlights = highlights
        return copy
    }
}

/// What an edit to a cut did.
struct StudioCutEditResult: Equatable, Sendable {
    /// Whether the project changed.
    var changed: Bool

    /// Where the cut is in `project.edits.cuts` now, or nil when it is gone or there is none.
    var index: Int?
}

/// What an edit to a speed change did.
struct StudioSpeedEditResult: Equatable, Sendable {
    /// Whether the project changed.
    var changed: Bool

    /// Where the speed change is in `project.edits.speed` now, or nil when it is gone or there is
    /// none.
    var index: Int?
}

/// What an edit to a zoom did.
struct StudioZoomEditResult: Equatable, Sendable {
    /// Whether the project changed.
    var changed: Bool

    /// Where the zoom is in `project.zooms` now, or nil when it is gone or there is none. The list
    /// is kept in time order, so an edit can move a zoom.
    var index: Int?
}

/// What an edit to the scenes did.
struct StudioSceneEditResult: Equatable, Sendable {
    /// Whether the project changed. False when there was nothing to do or the edit is not possible.
    var changed: Bool

    /// The scene the edit is about, as the scenes are now: the new scene after a split, and after
    /// a delete the scene that has taken over the deleted scene's time.
    var index: Int
}

/// What the focus pad shows for a zoom. The pad stands for the part of the screen that can be
/// zoomed into, which is the screen crop, or the whole screen without one.
struct StudioZoomPad: Equatable, Sendable {
    /// The pad's width divided by its height.
    var aspectRatio: Double

    /// The part the zoom holds, from 0 to 1 across and down the pad.
    var window: StudioRect

    /// Where the zoom looks, from 0 at the pad's left edge to 1 at its right.
    var focusX: Double

    /// Where the zoom looks, from 0 at the pad's top edge to 1 at its bottom.
    var focusY: Double
}

/// An edge of a crop.
enum StudioCropEdge: Sendable {
    case left
    case top
    case right
    case bottom
}

/// A crop as how much is cut off each edge, each a fraction of the frame. This is what the
/// inspector's four crop sliders show and change.
struct StudioCropInsets: Equatable, Sendable {
    /// The most two opposite edges can cut off together. A crop keeps 0.05 of the frame each way.
    static let maximumTotal = 0.95

    var left: Double
    var top: Double
    var right: Double
    var bottom: Double

    init(left: Double = 0, top: Double = 0, right: Double = 0, bottom: Double = 0) {
        self.left = left
        self.top = top
        self.right = right
        self.bottom = bottom
    }

    /// The insets of a crop. A missing crop, or one that is not valid, cuts nothing off.
    init(crop: StudioRect?) {
        guard let valid = StudioCanvasMath.validCrop(crop) else {
            self.init()
            return
        }
        self.init(
            left: Self.tidy(valid.x),
            top: Self.tidy(valid.y),
            right: Self.tidy(max(0, 1 - valid.x - valid.width)),
            bottom: Self.tidy(max(0, 1 - valid.y - valid.height))
        )
    }

    var isEmpty: Bool { left == 0 && top == 0 && right == 0 && bottom == 0 }

    subscript(edge: StudioCropEdge) -> Double {
        switch edge {
        case .left: return left
        case .top: return top
        case .right: return right
        case .bottom: return bottom
        }
    }

    /// These insets with one edge moved. The edge stops where it would leave less than 0.05 of the
    /// frame between it and the opposite edge. A value that is not a number changes nothing.
    func with(_ edge: StudioCropEdge, _ value: Double) -> StudioCropInsets {
        guard value.isFinite else { return self }
        var copy = self
        switch edge {
        case .left: copy.left = Self.limit(value, opposite: right)
        case .top: copy.top = Self.limit(value, opposite: bottom)
        case .right: copy.right = Self.limit(value, opposite: left)
        case .bottom: copy.bottom = Self.limit(value, opposite: top)
        }
        return copy
    }

    /// The crop for these insets, or nil when nothing is cut off. It is made from `current`, the
    /// crop that is there, so members of it that this version does not know are kept.
    func crop(from current: StudioRect?) -> StudioRect? {
        guard !isEmpty else { return nil }
        var crop = current ?? StudioRect()
        crop.x = left
        crop.y = top
        crop.width = Self.tidy(1 - left - right)
        crop.height = Self.tidy(1 - top - bottom)
        return crop
    }

    private static func limit(_ value: Double, opposite: Double) -> Double {
        tidy(max(0, min(value, maximumTotal - opposite)))
    }

    // Sums of fractions such as 1 - 0.07 - 0.2 carry binary noise. Six decimals is finer than a
    // pixel of any recording and keeps the stored numbers, and what is read back from them, plain.
    private static func tidy(_ value: Double) -> Double {
        (value * 1_000_000).rounded() / 1_000_000
    }
}

// MARK: - Editor Model

/// The Studio editor's state and every edit it can make, with undo. It is a plain value with no
/// AppKit or AVFoundation in it so it can be tested anywhere.
///
/// The layout controls change the current scene, which is the one the playhead is in. The owner
/// says where the playhead is with `sceneTime`. The stored scenes are kept as section 6.1 of the
/// project format reads them: in time order, each with a start of its own, the first at 0.
struct StudioEditorModel: Equatable, Sendable {
    static let minimumDuration = 0.1

    /// The shortest zoom the editor makes, in seconds. It is also the shortest suggestion (section 8).
    static let minimumZoomDuration = 0.3

    /// How long a zoom is when it is added, in seconds, where there is room for it.
    static let newZoomDuration = 3.0

    /// Said when a zoom has been added at the playhead.
    static let zoomAddedMessage = "Zoom added."

    /// Said when a zoom was asked for where one already is. That zoom is selected instead.
    static let zoomAlreadyThereMessage = "There is already a zoom here."

    /// Said when a zoom was asked for where less than the shortest zoom fits.
    static let noRoomForZoomMessage = "There is no room for a zoom here."

    /// Said when the selected zoom has been deleted.
    static let zoomDeletedMessage = "Zoom deleted."

    /// Said when the suggested zooms have been removed.
    static let zoomSuggestionsRemovedMessage = "Suggested zooms removed."

    /// Said when zooms were asked for and the clicks give none.
    static let noZoomSuggestionsMessage = "No zooms to suggest for this recording."

    /// Why zooms cannot be suggested for a recording without clicks.
    static let noClicksExplanation = "This recording has no clicks to suggest zooms from."

    /// Why a zoom cannot follow the pointer in a recording without pointer positions.
    static let noPointerExplanation = "This recording has no pointer positions to follow."

    /// The shortest scene the editor makes, in seconds.
    static let minimumSceneDuration = 0.3

    /// How long a move into a scene can be set to take, in seconds. Section 6.9 allows none at
    /// all, which is what a cut is for.
    static let sceneTransitionDurationRange = 0.1...2.0

    /// Said when a scene has been split at the playhead.
    static let sceneSplitMessage = "Scene split."

    /// Said when the current scene has been deleted.
    static let sceneDeletedMessage = "Scene deleted."

    /// Why a recording without a camera has one scene.
    static let noCameraForScenesExplanation = "This recording has no camera, so there is nothing to arrange differently."

    /// Why a scene cannot be split near where it starts or ends.
    static let sceneTooShortToSplitExplanation = "Both scenes would have to last at least 0.3 seconds."

    /// Why a scene cannot be split while its layers are still moving into place.
    static let sceneStillMovingExplanation = "This scene is still moving into place here."

    /// Why the only scene cannot be deleted.
    static let onlySceneExplanation = "The only scene cannot be deleted."

    /// Why the first scene has no start to set and no way of being entered.
    static let firstSceneExplanation = "The first scene starts with the recording and has nothing to move from."

    /// The shortest cut the editor makes, in seconds.
    static let minimumCutDuration = 0.1

    /// How long a cut is when it is added, in seconds, where there is room for it.
    static let newCutDuration = 1.0

    /// Said when a cut has been added at the playhead.
    static let cutAddedMessage = "Cut added."

    /// Said when a cut was asked for where one already is. That cut is selected instead.
    static let cutAlreadyThereMessage = "There is already a cut here."

    /// Said when a cut was asked for where the shortest cut does not fit, or where it would leave no video.
    static let noRoomForCutMessage = "There is no room for a cut here."

    /// Said when the selected cut has been deleted.
    static let cutDeletedMessage = "Cut deleted."

    /// The shortest speed change the editor makes, in seconds of the recording.
    static let minimumSpeedDuration = 0.1

    /// How much of the recording a speed change covers when it is added, in seconds, where there
    /// is room for it.
    static let newSpeedDuration = 2.0

    /// The rate a speed change has when it is added: twice as fast.
    static let newSpeedRate = 2.0

    /// The rates the editor offers, slowest first. A project file may hold any rate from
    /// `StudioTimeMap.slowestRate` to `StudioTimeMap.fastestRate`.
    static let speedRates: [Double] = (1...32).map { Double($0) / 4 }

    /// What the Speed section says while there are speed changes and none is selected.
    static let selectSpeedHint = "Select a speed change on the timeline, or step to one with the arrows above."

    /// What the Speed section says of the sound, which a stretch at another speed does not have.
    static let speedSilentNote = "A stretch at another speed plays without sound."

    /// Said when a speed change has been added at the playhead.
    static let speedAddedMessage = "Speed change added."

    /// Said when a speed change was asked for where one already is. That one is selected instead.
    static let speedAlreadyThereMessage = "There is already a speed change here."

    /// Said when a speed change was asked for where the shortest one does not fit, or where it
    /// would leave too little video.
    static let noRoomForSpeedMessage = "There is no room for a speed change here."

    /// Said when the selected speed change has been deleted.
    static let speedDeletedMessage = "Speed change deleted."

    static let maximumUndoDepth = 100

    private(set) var manifest: StudioProject
    private var preferredClipID: String?

    var selectedClip: StudioTimelineClip? {
        guard manifest.schemaVersion >= 2, let clips = manifest.timeline?.clips else { return nil }
        return clips.first { $0.id == preferredClipID } ?? clips.first
    }

    mutating func selectClip(id: String) {
        preferredClipID = id
        typingInAnnotation = nil
        choosingColorInAnnotation = nil
    }

    /// The inspector edits one source in source time. The manifest, not this projection,
    /// owns project defaults, history, persistence and export.
    private(set) var project: StudioProject {
        get {
            guard let clip = selectedClip, let source = manifest.mediaSources?.first(where: { $0.id == clip.sourceId })
            else { return manifest }
            return clip.resolvedProject(in: manifest, source: source)
        }
        set {
            guard var clip = selectedClip, let index = manifest.timeline?.clips.firstIndex(where: { $0.id == clip.id })
            else { manifest = newValue; return }
            let before = project
            manifest.canvas = newValue.canvas
            manifest.overlaySources = newValue.overlaySources
            if newValue.screen != before.screen { clip.screen = newValue.screen }
            if newValue.camera != before.camera { clip.camera = newValue.camera }
            if newValue.scenes != before.scenes { clip.scenes = newValue.scenes }
            if newValue.zooms != before.zooms { clip.zooms = newValue.zooms }
            if newValue.edits != before.edits { clip.edits = newValue.edits }
            if newValue.audio != before.audio { clip.audio = newValue.audio }
            if newValue.overlays != before.overlays { clip.overlays = newValue.overlays }
            if newValue.captions != before.captions { clip.captions = newValue.captions }
            manifest.timeline?.clips[index] = clip
        }
    }

    /// Where the playhead is, in source time, as the owner last said. It picks the current scene.
    /// It is not part of what undo restores.
    var sceneTime: Double = 0

    private var undoStack: [StudioEditableState] = []
    private var redoStack: [StudioEditableState] = []
    private var groupedSnapshot: StudioEditableState?

    /// The annotation whose text was last typed in, for as long as nothing else has been edited:
    /// what is typed next is part of the same undo step.
    var typingInAnnotation: Int?
    /// The color of an annotation that is being chosen, in the same way.
    var choosingColorInAnnotation: Int?
    private var exportedState: StudioEditableState?

    init(project: StudioProject) {
        manifest = project
        if project.schemaVersion < 2 {
            ensureScene()
            normalizeStoredScenes()
            normalizeStoredCuts()
            normalizeStoredSpeed()
            normalizeTrim()
            sortStoredZooms()
        }
        refreshFinishedMix()
        exportedState = project.exports.isEmpty ? nil : editableState
    }

    // MARK: - State

    var editableState: StudioEditableState { StudioEditableState(project: manifest) }
    var canUndo: Bool { !undoStack.isEmpty }
    var canRedo: Bool { !redoStack.isEmpty }
    var isGroupingEdits: Bool { groupedSnapshot != nil }

    var hasCamera: Bool { project.sources.camera != nil }
    var hasNeverExported: Bool { project.exports.isEmpty }

    /// True when the composition differs from what was last exported, or nothing was exported yet.
    /// A project reopened after an export counts as unchanged until it is edited. Editing the plan's
    /// notes and titles changes nothing a video shows, so it does not count.
    var hasUnexportedChanges: Bool {
        guard let exportedState else { return true }
        var current = editableState
        current.plan = exportedState.plan
        return exportedState != current
    }

    /// Forgets every undo and redo step, after a change that cannot be undone such as deleting a
    /// take's media, so no step can bring back a project whose files are gone.
    mutating func clearHistory() {
        undoStack.removeAll()
        redoStack.removeAll()
        groupedSnapshot = nil
    }

    /// The scene the playhead is in.
    var currentSceneIndex: Int { sceneIndex(at: sceneTime) }

    var currentScene: StudioScene {
        let index = currentSceneIndex
        return project.scenes.indices.contains(index) ? project.scenes[index] : StudioScene()
    }

    /// The layout the current scene is drawn with once it has been entered: a project without a
    /// camera always shows the screen alone.
    var effectiveLayout: StudioLayout { hasCamera ? currentScene.layout : .screen }

    /// The look of this project, for saving it as a style. Captions are the ones that are drawn,
    /// which are the finished track's when it is active.
    var currentStyle: StudioStyle {
        StudioStyle.snapshot(of: project, captions: editingCaptionOverlay)
    }

    // MARK: - Time

    var sourceDuration: Double { max(0, project.sources.screen.duration) }

    var frameDuration: Double {
        let frameRate = project.sources.screen.frameRate
        return frameRate.isFinite && frameRate > 0 ? 1 / frameRate : 1 / 30
    }

    var timeMap: StudioTimeMap { StudioTimeMap(sourceDuration: sourceDuration, edits: project.edits) }
    var outputDuration: Double { timeMap.outputDuration }
    var trimStart: Double { timeMap.trimStart }
    var trimEnd: Double { timeMap.trimEnd }

    func sourceTime(forOutputTime outputTime: Double) -> Double { timeMap.outputToSource(outputTime) }
    func outputTime(forSourceTime sourceTime: Double) -> Double { timeMap.sourceToOutput(sourceTime) }

    /// The project the live preview plays: the whole source timeline with sound. Trimming and
    /// muting then never rebuild the player; the transport applies them instead (see
    /// `playbackStart(from:)` and `isAtPlaybackEnd(_:)`), and export uses the real project.
    var previewProject: StudioProject {
        if manifest.schemaVersion >= 2 { return manifest }
        var copy = project
        copy.edits = StudioEdits()
        copy.audio.muted = false
        return copy
    }

    func clampedSourceTime(_ sourceTime: Double) -> Double {
        guard sourceTime.isFinite else { return 0 }
        return StudioCanvasMath.clamped(sourceTime, 0, sourceDuration)
    }

    /// The first instant the video shows: the trim start, or the end of a cut that begins there.
    /// The trim start when cuts leave nothing.
    var playbackStart: Double { timeMap.segments.first?.start ?? trimStart }

    /// Where the video ends: the trim end, or the start of a cut that runs up to it. The trim
    /// start when cuts leave nothing.
    var playbackEnd: Double { timeMap.segments.last?.end ?? trimStart }

    /// The last picture of the video, where End puts the playhead.
    var lastPlaybackFrame: Double { max(playbackStart, playbackEnd - frameDuration) }

    /// Where a step of whole seconds back (negative) or forward from `sourceTime` lands, kept
    /// within the trimmed video.
    func sourceTime(steppingSeconds count: Int, from sourceTime: Double) -> Double {
        let start = playbackStart
        let from = sourceTime.isFinite ? sourceTime : start
        return StudioCanvasMath.clamped(from + Double(count), start, lastPlaybackFrame)
    }

    /// Where playback starts when Play is pressed at `sourceTime`: the same spot, the end of the
    /// cut it is in, or the start of the video when the playhead is outside what the video shows
    /// or already at its end.
    func playbackStart(from sourceTime: Double) -> Double {
        let time = clampedSourceTime(sourceTime)
        if time < playbackStart || time >= playbackEnd - frameDuration / 2 {
            return playbackStart
        }
        return cutSkipTarget(at: time) ?? time
    }

    /// Whether a playing preview has reached the end of the video and should stop.
    func isAtPlaybackEnd(_ sourceTime: Double) -> Bool {
        sourceTime >= playbackEnd - 1e-6
    }

    static func formattedTime(_ seconds: Double) -> String {
        guard seconds.isFinite else { return "0:00.0" }
        let clamped = min(max(0, seconds), 359_999)
        let tenths = Int((clamped * 10).rounded(.down))
        return String(format: "%d:%02d.%d", tenths / 600, (tenths / 10) % 60, tenths % 10)
    }

    // MARK: - Undo

    /// Starts a gesture. Every edit until `commitEditingGroup()` becomes one undo step.
    mutating func beginEditingGroup() {
        guard groupedSnapshot == nil else { return }
        groupedSnapshot = editableState
    }

    mutating func commitEditingGroup() {
        guard let snapshot = groupedSnapshot else { return }
        groupedSnapshot = nil
        pushUndo(snapshot)
    }

    mutating func cancelEditingGroup() {
        guard let snapshot = groupedSnapshot else { return }
        groupedSnapshot = nil
        manifest = snapshot.applied(to: manifest)
    }

    /// Puts back an earlier state, such as the one last saved to the project folder. It is one
    /// step that can be undone.
    mutating func restore(_ state: StudioEditableState) {
        commitEditingGroup()
        applyManifestEdit(state)
    }

    /// Unlike a restore, a project-wide edit can be part of the current gesture.
    mutating func applyManifestEdit(_ state: StudioEditableState) {
        typingInAnnotation = nil
        choosingColorInAnnotation = nil
        let current = editableState
        guard state != current else { return }
        manifest = state.applied(to: manifest)
        if !isGroupingEdits { pushUndo(current) }
    }

    /// Takes back the last step. In the middle of a gesture, what the gesture has done so far is
    /// the step that is taken back, and the gesture goes on: whatever it does next is one step
    /// again, and not a step for every move of the pointer.
    mutating func undo() {
        typingInAnnotation = nil
        choosingColorInAnnotation = nil
        let wasGrouping = isGroupingEdits
        commitEditingGroup()
        if let previous = undoStack.popLast() {
            redoStack.append(editableState)
            manifest = previous.applied(to: manifest)
            refreshFinishedMix()
        }
        if wasGrouping {
            beginEditingGroup()
        }
    }

    /// Does the step that was last taken back again. A gesture goes on afterwards, as it does
    /// after `undo()`.
    mutating func redo() {
        typingInAnnotation = nil
        choosingColorInAnnotation = nil
        let wasGrouping = isGroupingEdits
        commitEditingGroup()
        if let next = redoStack.popLast() {
            undoStack.append(editableState)
            manifest = next.applied(to: manifest)
            refreshFinishedMix()
        }
        if wasGrouping {
            beginEditingGroup()
        }
    }

    // MARK: - Layout and Canvas

    /// Sets the layout of the current scene. Layouts that need a camera are ignored without one.
    mutating func setLayout(_ layout: StudioLayout) {
        // Without a camera the screen is always shown alone, so no choice changes what is drawn.
        guard hasCamera else { return }
        let index = currentSceneIndex
        mutate { $0.scenes[index].layout = layout }
    }

    mutating func setCanvasAspect(_ aspect: StudioCanvasAspect) {
        mutate { $0.canvas.aspect = aspect }
    }

    mutating func setCanvasSize(_ size: StudioCanvasSize?) {
        mutate {
            var updated = size
            updated?.extra = $0.canvas.size?.extra ?? [:]
            $0.canvas.size = updated
            $0.canvas.aspect = .auto
        }
    }

    mutating func setCanvasPadding(_ padding: Double) {
        mutate { $0.canvas.padding = StudioCanvasMath.clamped(padding, 0, 0.4) }
    }

    /// Colors are `#RRGGBB`; anything else keeps the color that was there.
    mutating func setBackground(
        style: StudioBackgroundStyle,
        preset: String?,
        primary: String,
        secondary: String? = nil,
        image: String? = nil,
        gradientDirectionDegrees: Double? = nil
    ) {
        let current = project.canvas.background
        let newPrimary = Self.normalizedHex(primary) ?? current.primary
        let newSecondary = secondary.map { Self.normalizedHex($0) ?? current.secondary ?? newPrimary }
        let newGradientDirectionDegrees = gradientDirectionDegrees.flatMap { $0.isFinite ? min(360, max(0, $0)) : nil } ?? current.gradientDirectionDegrees
        let newImage = image.flatMap { StudioJSON.isPlainFileName($0) ? $0 : nil }
        mutate {
            $0.canvas.background.style = style
            $0.canvas.background.preset = preset
            $0.canvas.background.primary = newPrimary
            $0.canvas.background.secondary = newSecondary
            $0.canvas.background.gradientDirectionDegrees = newGradientDirectionDegrees
            $0.canvas.background.image = newImage
        }
    }

    // MARK: - Screen and Camera

    mutating func setScreenCornerRadius(_ value: Double) {
        mutate { $0.screen.cornerRadius = StudioCanvasMath.clamped(value, 0, 0.2) }
    }

    mutating func setScreenShadow(_ value: Double) {
        mutate { $0.screen.shadow = StudioCanvasMath.clamped(value, 0, 1) }
    }

    mutating func setCameraShape(_ shape: StudioCameraShape) {
        mutate { $0.camera.shape = shape }
    }

    mutating func setCameraCornerRadius(_ value: Double) {
        mutate { $0.camera.cornerRadius = StudioCanvasMath.clamped(value, 0, 0.5) }
    }

    mutating func setCameraMirror(_ isMirrored: Bool) {
        mutate { $0.camera.mirror = isMirrored }
    }

    /// Sets what happens to everything in the camera picture that is not a person: kept,
    /// blurred, or taken away.
    mutating func setCameraCutout(_ cutout: StudioCameraCutout) {
        mutate { $0.camera.cutout = cutout }
    }

    mutating func setCameraBorderWidth(_ value: Double) {
        mutate { $0.camera.borderWidth = StudioCanvasMath.clamped(value, 0, 0.02) }
    }

    mutating func setCameraBorderColor(_ value: String) {
        guard let color = Self.normalizedHex(value) else { return }
        mutate { $0.camera.borderColor = color }
    }

    mutating func setCameraShadow(_ value: Double) {
        mutate { $0.camera.shadow = StudioCanvasMath.clamped(value, 0, 1) }
    }

    mutating func setCameraBubbleSize(_ value: Double) {
        let index = currentSceneIndex
        mutate { $0.scenes[index].bubble.size = StudioCanvasMath.clamped(value, 0.08, 0.6) }
    }

    /// Snaps the bubble to a corner, clearing any offset from dragging.
    mutating func setCameraAnchor(_ anchor: StudioAnchor) {
        let index = currentSceneIndex
        mutate {
            $0.scenes[index].bubble.anchor = anchor
            $0.scenes[index].bubble.offsetX = 0
            $0.scenes[index].bubble.offsetY = 0
        }
    }

    mutating func setCameraBubbleOffsets(x: Double, y: Double) {
        let index = currentSceneIndex
        mutate {
            $0.scenes[index].bubble.offsetX = x.isFinite ? StudioCanvasMath.clamped(x, -1, 1) : 0
            $0.scenes[index].bubble.offsetY = y.isFinite ? StudioCanvasMath.clamped(y, -1, 1) : 0
        }
    }

    mutating func setSideBySide(cameraSide: StudioCameraSide, fraction: Double) {
        let index = currentSceneIndex
        mutate {
            $0.scenes[index].split.cameraSide = cameraSide
            $0.scenes[index].split.cameraFraction = StudioCanvasMath.clamped(fraction, 0.15, 0.6)
        }
    }

    // MARK: - Scenes

    /// The scene a time is in (section 6.1): the last one that has started.
    func sceneIndex(at sourceTime: Double) -> Int {
        var index = 0
        for (position, scene) in project.scenes.enumerated() where scene.start <= sourceTime {
            index = position
        }
        return index
    }

    /// When a scene starts and ends. It ends where the next one starts, or with the recording.
    func sceneRange(at index: Int) -> (start: Double, end: Double)? {
        let scenes = project.scenes
        guard scenes.indices.contains(index) else { return nil }
        let end = index + 1 < scenes.count ? scenes[index + 1].start : sourceDuration
        return (scenes[index].start, max(scenes[index].start, end))
    }

    /// How long the layers take to move into a scene, as the layout applies it (section 6.9): 0
    /// for a cut and for the first scene, and never longer than the scene.
    func sceneTransitionLength(at index: Int) -> Double {
        StudioLayoutResolver.transitionLength(project.scenes, index: index)
    }

    /// A time at which a scene has been entered, to show it at: the end of its move, kept a frame
    /// inside the scene, which contains its start and not its end.
    func sceneLookTime(at index: Int) -> Double? {
        guard let range = sceneRange(at: index) else { return nil }
        let time = max(range.start, min(range.start + sceneTransitionLength(at: index), range.end - frameDuration))
        return clampedSourceTime(time)
    }

    /// Why a scene cannot be split at a time, or nil when it can be.
    func splitSceneExplanation(at sourceTime: Double) -> String? {
        guard hasCamera else { return Self.noCameraForScenesExplanation }
        guard sourceTime.isFinite else { return Self.sceneTooShortToSplitExplanation }
        let time = clampedSourceTime(sourceTime)
        let index = sceneIndex(at: time)
        guard let range = sceneRange(at: index),
              time - range.start >= Self.minimumSceneDuration,
              range.end - time >= Self.minimumSceneDuration else {
            return Self.sceneTooShortToSplitExplanation
        }
        guard time >= range.start + sceneTransitionLength(at: index) else {
            return Self.sceneStillMovingExplanation
        }
        return nil
    }

    func canSplitScene(at sourceTime: Double) -> Bool {
        splitSceneExplanation(at: sourceTime) == nil
    }

    /// Starts a new scene at a time: a copy of the scene that time is in, entered by moving. Both
    /// halves have to last `minimumSceneDuration`, and the scene has to be at rest there.
    @discardableResult
    mutating func splitScene(at sourceTime: Double) -> StudioSceneEditResult {
        let time = clampedSourceTime(sourceTime)
        let index = sceneIndex(at: time)
        guard canSplitScene(at: sourceTime) else {
            return StudioSceneEditResult(changed: false, index: index)
        }
        var added = project.scenes[index]
        added.start = time
        added.transition = StudioTransition(kind: .morph)
        let scene = added
        mutate { $0.scenes.insert(scene, at: index + 1) }
        return StudioSceneEditResult(changed: true, index: index + 1)
    }

    /// Whether a scene can be deleted: any scene but the only one.
    func canRemoveScene(at index: Int) -> Bool {
        project.scenes.count > 1 && project.scenes.indices.contains(index)
    }

    /// Deletes a scene. The scene before it then lasts until the next one; deleting the first
    /// hands its time to the second, which then starts at 0.
    @discardableResult
    mutating func removeScene(at index: Int) -> StudioSceneEditResult {
        guard canRemoveScene(at: index) else {
            return StudioSceneEditResult(changed: false, index: min(max(0, index), project.scenes.count - 1))
        }
        mutate {
            $0.scenes.remove(at: index)
            $0.scenes[0].start = 0
        }
        return StudioSceneEditResult(changed: true, index: max(0, index - 1))
    }

    /// Moves where a scene starts. It stays `minimumSceneDuration` after the start of the scene
    /// before it and as long before its own end. The first scene always starts at 0.
    @discardableResult
    mutating func setSceneStart(at index: Int, to sourceTime: Double) -> StudioSceneEditResult {
        let unchanged = StudioSceneEditResult(changed: false, index: min(max(0, index), project.scenes.count - 1))
        guard let start = sceneStartTiming(at: index, to: sourceTime), start != project.scenes[index].start else { return unchanged }
        mutate { $0.scenes[index].start = start }
        return StudioSceneEditResult(changed: true, index: index)
    }

    /// Where a scene would start if its line on the lane were dragged to `sourceTime`, kept as
    /// `setSceneStart` keeps it. Nil for the first scene, a time that is not a number, and a scene
    /// with no room to move.
    func sceneStartTiming(at index: Int, to sourceTime: Double) -> Double? {
        guard index >= 1, sourceTime.isFinite, let range = sceneRange(at: index) else { return nil }
        let earliest = project.scenes[index - 1].start + Self.minimumSceneDuration
        let latest = range.end - Self.minimumSceneDuration
        guard earliest <= latest else { return nil }
        return min(max(sourceTime, earliest), latest)
    }

    /// Sets whether a scene is cut to or entered by moving. The first scene is entered at once
    /// whatever it says, so it is left alone.
    @discardableResult
    mutating func setSceneTransitionKind(at index: Int, to kind: StudioTransitionKind) -> StudioSceneEditResult {
        editSceneTransition(at: index) { $0.kind = kind }
    }

    /// Sets how long the move into a scene takes, within `sceneTransitionDurationRange`.
    @discardableResult
    mutating func setSceneTransitionDuration(at index: Int, to seconds: Double) -> StudioSceneEditResult {
        guard seconds.isFinite else {
            return StudioSceneEditResult(changed: false, index: min(max(0, index), project.scenes.count - 1))
        }
        let range = Self.sceneTransitionDurationRange
        return editSceneTransition(at: index) {
            $0.duration = StudioCanvasMath.clamped(seconds, range.lowerBound, range.upperBound)
        }
    }

    // MARK: - Crops

    /// Shows only part of the screen. A rectangle that is not a valid crop (section 3 of the project
    /// format) is made one: its size is brought to between 0.05 and 1 first, and then it is moved
    /// back inside the frame. `nil` removes the crop. A rectangle with a member that is not a
    /// number is ignored.
    mutating func setScreenCrop(_ crop: StudioRect?) {
        guard crop.map(Self.isFinite) ?? true else { return }
        mutate { $0.screen.crop = crop.map(Self.clampedCrop) }
    }

    mutating func clearScreenCrop() {
        setScreenCrop(nil)
    }

    /// Shows only part of the camera picture. The same rules as `setScreenCrop(_:)`.
    mutating func setCameraCrop(_ crop: StudioRect?) {
        guard crop.map(Self.isFinite) ?? true else { return }
        mutate { $0.camera.crop = crop.map(Self.clampedCrop) }
    }

    mutating func clearCameraCrop() {
        setCameraCrop(nil)
    }

    /// How much the screen crop cuts off each edge.
    var screenCropInsets: StudioCropInsets { StudioCropInsets(crop: project.screen.crop) }

    /// How much the camera crop cuts off each edge.
    var cameraCropInsets: StudioCropInsets { StudioCropInsets(crop: project.camera.crop) }

    /// Moves one edge of the screen crop to cut off `value` of the frame. With nothing cut off any
    /// edge, the crop is removed.
    mutating func setScreenCropInset(_ edge: StudioCropEdge, to value: Double) {
        setScreenCrop(screenCropInsets.with(edge, value).crop(from: project.screen.crop))
    }

    /// Moves one edge of the camera crop. The same rules as `setScreenCropInset(_:to:)`.
    mutating func setCameraCropInset(_ edge: StudioCropEdge, to value: Double) {
        setCameraCrop(cameraCropInsets.with(edge, value).crop(from: project.camera.crop))
    }

    // MARK: - Zooms
    //
    // `project.zooms` is kept in time order, so a zoom's index identifies it between two edits.
    // Every edit that can move or remove a zoom says where it is afterwards.

    /// The zoom that contains `sourceTime`, or nil. A zoom contains its start and not its end, as
    /// in the layout.
    func zoomIndex(at sourceTime: Double) -> Int? {
        project.zooms.firstIndex { $0.start <= sourceTime && sourceTime < $0.end }
    }

    /// Adds a zoom that starts at `sourceTime` and lasts `newZoomDuration`, or until the next zoom
    /// or the end of the recording when that comes sooner. It looks at where the pointer is at that
    /// time, or at the center when the recording has no cursor samples.
    ///
    /// Returns the new zoom's index. Unchanged with the index of the zoom that is already there,
    /// and unchanged with no index when there is no room for `minimumZoomDuration`.
    @discardableResult
    mutating func addZoom(at sourceTime: Double, events: StudioEvents? = nil) -> StudioZoomEditResult {
        guard sourceTime.isFinite else { return StudioZoomEditResult(changed: false, index: nil) }
        let start = clampedSourceTime(sourceTime)
        if let existing = zoomIndex(at: start) {
            return StudioZoomEditResult(changed: false, index: existing)
        }
        guard let place = newZoomPlace(startingAt: start) else {
            return StudioZoomEditResult(changed: false, index: nil)
        }

        // The same smoothing as a zoom that follows the pointer, taken once and kept as a point.
        let pointer = events?.preparedCursorSamples.focus(at: start)
        let zoom = StudioZoom(
            start: start,
            end: place.end,
            focus: StudioZoomFocus(
                mode: .point,
                x: StudioCanvasMath.clamped(pointer?.x ?? 0.5, 0, 1),
                y: StudioCanvasMath.clamped(pointer?.y ?? 0.5, 0, 1)
            )
        )
        mutate { $0.zooms.insert(zoom, at: place.index) }
        return StudioZoomEditResult(changed: true, index: place.index)
    }

    /// Whether `addZoom(at:events:)` at this time has a zoom to answer with: a new one, or the one
    /// that is already there. False where less than `minimumZoomDuration` fits.
    func canAddZoom(at sourceTime: Double) -> Bool {
        guard sourceTime.isFinite else { return false }
        let start = clampedSourceTime(sourceTime)
        return zoomIndex(at: start) != nil || newZoomPlace(startingAt: start) != nil
    }

    @discardableResult
    mutating func removeZoom(at index: Int) -> StudioZoomEditResult {
        guard project.zooms.indices.contains(index) else {
            return StudioZoomEditResult(changed: false, index: nil)
        }
        mutate { $0.zooms.remove(at: index) }
        return StudioZoomEditResult(changed: true, index: nil)
    }

    /// Moves a zoom's start. It stays at or after the end of the zoom before it, and at least
    /// `minimumZoomDuration` before its own end. Moved up against the zoom before it, it takes
    /// exactly that zoom's end, which is what chains the two (section 6.8).
    @discardableResult
    mutating func setZoomStart(at index: Int, to sourceTime: Double) -> StudioZoomEditResult {
        retimeZoom(at: index, part: .start, to: sourceTime)
    }

    /// Moves a zoom's end. It stays at least `minimumZoomDuration` after its own start, and at or
    /// before the start of the next zoom and the end of the recording. Moved up against the next
    /// zoom, it takes exactly that zoom's start.
    @discardableResult
    mutating func setZoomEnd(at index: Int, to sourceTime: Double) -> StudioZoomEditResult {
        retimeZoom(at: index, part: .end, to: sourceTime)
    }

    @discardableResult
    mutating func setZoomScale(at index: Int, to value: Double) -> StudioZoomEditResult {
        editZoom(at: index, isValid: value.isFinite) { $0.scale = StudioCanvasMath.clamped(value, 1, 5) }
    }

    @discardableResult
    mutating func setZoomFocusMode(at index: Int, to mode: StudioZoomFocusMode) -> StudioZoomEditResult {
        editZoom(at: index) { $0.focus.mode = mode }
    }

    /// Where a zoom looks, as a point in the screen frame from 0 to 1.
    @discardableResult
    mutating func setZoomFocusPoint(at index: Int, x: Double, y: Double) -> StudioZoomEditResult {
        editZoom(at: index, isValid: x.isFinite && y.isFinite) {
            $0.focus.x = StudioCanvasMath.clamped(x, 0, 1)
            $0.focus.y = StudioCanvasMath.clamped(y, 0, 1)
        }
    }

    @discardableResult
    mutating func setZoomEaseIn(at index: Int, to seconds: Double) -> StudioZoomEditResult {
        editZoom(at: index, isValid: seconds.isFinite) { $0.easeIn = StudioCanvasMath.clamped(seconds, 0, 3) }
    }

    @discardableResult
    mutating func setZoomEaseOut(at index: Int, to seconds: Double) -> StudioZoomEditResult {
        editZoom(at: index, isValid: seconds.isFinite) { $0.easeOut = StudioCanvasMath.clamped(seconds, 0, 3) }
    }

    /// Moves a whole zoom so it starts at `sourceTime`, keeping its length. It stays between the
    /// zoom before it and the zoom after it, or the ends of the recording. Moved up against a
    /// neighbour it takes exactly the neighbour's number, which chains the two.
    @discardableResult
    mutating func moveZoom(at index: Int, to sourceTime: Double) -> StudioZoomEditResult {
        retimeZoom(at: index, part: .body, to: sourceTime)
    }

    // MARK: - Lane Drag Timing

    /// Where a range goes when one part of it is dragged to `time`. Its start stays at or after
    /// `earliest` and `minimum` before its end; its end stays `minimum` after its start and at or
    /// before `latestEnd`; the whole range keeps its length between the two. Where both limits
    /// cannot be kept, `earliest` decides. Nil when a moved range has no room. The lanes draw this
    /// while a block is dragged, and the edit made on release uses the same numbers.
    static func rangeTiming(
        start: Double,
        end: Double,
        earliest: Double,
        latestEnd: Double,
        minimum: Double,
        part: StudioLaneBlockPart,
        time: Double
    ) -> StudioTimeRange? {
        switch part {
        case .start:
            return StudioTimeRange(start: max(earliest, min(time, end - minimum)), end: end)
        case .end:
            return StudioTimeRange(start: start, end: min(max(time, start + minimum), latestEnd))
        case .body:
            let length = end - start
            let moved: StudioTimeRange
            if time <= earliest {
                moved = StudioTimeRange(start: earliest, end: min(earliest + length, latestEnd))
            } else if time + length >= latestEnd {
                moved = StudioTimeRange(start: max(earliest, latestEnd - length), end: latestEnd)
            } else {
                moved = StudioTimeRange(start: time, end: time + length)
            }
            return moved.end > moved.start ? moved : nil
        }
    }

    /// Where a zoom goes when one part of it is dragged on the lane to `sourceTime`. Nil for a
    /// zoom or a time that is not there, and where the zoom has no room to move.
    func zoomTiming(at index: Int, part: StudioLaneBlockPart, to sourceTime: Double) -> StudioTimeRange? {
        let zooms = project.zooms
        return neighborTiming(at: index, count: zooms.count, range: { StudioTimeRange(start: zooms[$0].start, end: zooms[$0].end) },
                              minimum: Self.minimumZoomDuration, part: part, time: sourceTime)
    }

    /// Where a cut goes when one part of it is dragged on the lane to `sourceTime`. Nil for a cut
    /// or a time that is not there, where the cut has no room to move, and where it would leave
    /// too little video.
    func cutTiming(at index: Int, part: StudioLaneBlockPart, to sourceTime: Double) -> StudioTimeRange? {
        let cuts = project.edits.cuts
        guard let timing = neighborTiming(at: index, count: cuts.count, range: { cuts[$0] },
                                          minimum: Self.minimumCutDuration, part: part, time: sourceTime)
        else { return nil }
        var edits = project.edits
        edits.cuts[index].start = timing.start
        edits.cuts[index].end = timing.end
        return leavesEnoughVideo(edits) ? timing : nil
    }

    /// Where a speed change goes when one part of it is dragged on the lane to `sourceTime`. Nil
    /// for a speed change or a time that is not there, where it has no room to move, and where it
    /// would leave too little video.
    func speedTiming(at index: Int, part: StudioLaneBlockPart, to sourceTime: Double) -> StudioTimeRange? {
        let speed = project.edits.speed
        guard let timing = neighborTiming(at: index, count: speed.count, range: { StudioTimeRange(start: speed[$0].start, end: speed[$0].end) },
                                          minimum: Self.minimumSpeedDuration, part: part, time: sourceTime)
        else { return nil }
        var edits = project.edits
        edits.speed[index].start = timing.start
        edits.speed[index].end = timing.end
        return leavesEnoughVideo(edits) ? timing : nil
    }

    /// `rangeTiming` for one of a time-ordered list of ranges that never overlap, between the
    /// range before it, or 0, and the range after it, or the end of the recording.
    private func neighborTiming(
        at index: Int,
        count: Int,
        range: (Int) -> StudioTimeRange,
        minimum: Double,
        part: StudioLaneBlockPart,
        time: Double
    ) -> StudioTimeRange? {
        guard index >= 0, index < count, time.isFinite else { return nil }
        let current = range(index)
        let earliest = index > 0 ? range(index - 1).end : 0
        let latestEnd = index + 1 < count ? range(index + 1).start : sourceDuration
        return Self.rangeTiming(start: current.start, end: current.end, earliest: earliest, latestEnd: latestEnd,
                                minimum: minimum, part: part, time: time)
    }

    private mutating func retimeZoom(at index: Int, part: StudioLaneBlockPart, to sourceTime: Double) -> StudioZoomEditResult {
        guard project.zooms.indices.contains(index) else {
            return StudioZoomEditResult(changed: false, index: nil)
        }
        guard let timing = zoomTiming(at: index, part: part, to: sourceTime) else {
            return StudioZoomEditResult(changed: false, index: index)
        }
        return editZoom(at: index) {
            $0.start = timing.start
            $0.end = timing.end
        }
    }

    /// The zoom after the selected one, for stepping through the zooms. With nothing selected, the
    /// zoom at `playhead` or the first one after it. Nil when there is none.
    func zoomIndex(after selected: Int?, playhead: Double) -> Int? {
        let zooms = project.zooms
        if let selected, zooms.indices.contains(selected) {
            return selected + 1 < zooms.count ? selected + 1 : nil
        }
        return zooms.firstIndex { $0.end > playhead }
    }

    /// The zoom before the selected one. With nothing selected, the zoom at `playhead` or the last
    /// one before it. Nil when there is none.
    func zoomIndex(before selected: Int?, playhead: Double) -> Int? {
        let zooms = project.zooms
        if let selected, zooms.indices.contains(selected) {
            return selected > 0 ? selected - 1 : nil
        }
        return zooms.lastIndex { $0.start <= playhead }
    }

    /// Where the zoom at `index` of `before` is in `after`, for an edit that did not say, such as
    /// undo. When the two lists differ in that one zoom at most, it is that zoom, changed: the same
    /// place. Otherwise it is the zoom that shares the most time with it, and among equals the one
    /// nearest to where it was. Nil when there was no such zoom, or none shares any time with it.
    static func zoomIndex(following index: Int, from before: [StudioZoom], to after: [StudioZoom]) -> Int? {
        guard before.indices.contains(index) else { return nil }

        if before.count == after.count,
           before.indices.allSatisfy({ $0 == index || before[$0] == after[$0] }) {
            return index
        }

        let zoom = before[index]
        var best: Int?
        var bestShared = 0.0
        for (position, candidate) in after.enumerated() {
            let shared = min(zoom.end, candidate.end) - max(zoom.start, candidate.start)
            guard shared > 0 else { continue }
            if let current = best {
                let isNearer = shared == bestShared && abs(position - index) < abs(current - index)
                guard shared > bestShared || isNearer else { continue }
            }
            best = position
            bestShared = shared
        }
        return best
    }

    /// A time at which a zoom has moved all the way in, to show it at: the end of its ease in. Kept
    /// a frame inside the zoom, which contains its start and not its end.
    func zoomLookTime(at index: Int) -> Double? {
        let zooms = project.zooms
        guard zooms.indices.contains(index) else { return nil }
        let zoom = zooms[index]

        // The eases as the layout applies them (section 6.8 of the project format).
        let nextIsChained = index + 1 < zooms.count && zooms[index + 1].start == zoom.end
        var easeIn = StudioCanvasMath.clamped(zoom.easeIn, 0, 3)
        let easeOut = nextIsChained ? 0 : StudioCanvasMath.clamped(zoom.easeOut, 0, 3)
        let length = zoom.end - zoom.start
        if easeIn + easeOut > length, easeIn + easeOut > 0 {
            easeIn *= length / (easeIn + easeOut)
        }

        let time = max(zoom.start, min(zoom.start + easeIn, zoom.end - frameDuration))
        return clampedSourceTime(time)
    }

    /// What the focus pad shows for a zoom, with the point the zoom stores. Nil when there is no
    /// such zoom.
    func zoomPad(at index: Int) -> StudioZoomPad? {
        guard project.zooms.indices.contains(index) else { return nil }
        let zoom = project.zooms[index]
        let area = StudioLayoutResolver.screenBaseRect(project: project)
        let focusX = StudioCanvasMath.clamped(zoom.focus.x, 0, 1)
        let focusY = StudioCanvasMath.clamped(zoom.focus.y, 0, 1)
        let held = StudioLayoutResolver.heldWindow(base: area, scale: zoom.scale, focusX: focusX, focusY: focusY)
        let screen = project.sources.screen
        let aspect = screen.width > 0 && screen.height > 0
            ? (Double(screen.width) * area.width) / (Double(screen.height) * area.height)
            : 16.0 / 9
        return StudioZoomPad(
            aspectRatio: aspect,
            window: StudioRect(
                x: (held.x - area.x) / area.width,
                y: (held.y - area.y) / area.height,
                width: held.width / area.width,
                height: held.height / area.height
            ),
            focusX: StudioCanvasMath.clamped((focusX - area.x) / area.width, 0, 1),
            focusY: StudioCanvasMath.clamped((focusY - area.y) / area.height, 0, 1)
        )
    }

    /// Points a zoom at a place on its focus pad, from 0 to 1 across and down the pad.
    @discardableResult
    mutating func setZoomFocusOnPad(at index: Int, x: Double, y: Double) -> StudioZoomEditResult {
        guard x.isFinite, y.isFinite else {
            return StudioZoomEditResult(changed: false, index: project.zooms.indices.contains(index) ? index : nil)
        }
        let area = StudioLayoutResolver.screenBaseRect(project: project)
        return setZoomFocusPoint(
            at: index,
            x: area.x + StudioCanvasMath.clamped(x, 0, 1) * area.width,
            y: area.y + StudioCanvasMath.clamped(y, 0, 1) * area.height
        )
    }

    /// How many of the zooms are suggestions that have not been changed since they were made.
    var suggestedZoomCount: Int {
        project.zooms.filter { $0.origin == .auto }.count
    }

    /// Replaces the suggested zooms (origin `auto`) with `suggestions` and leaves every other zoom
    /// as it is. One undo step. Returns whether the project changed.
    @discardableResult
    mutating func applyZoomSuggestions(_ suggestions: [StudioZoom]) -> Bool {
        let suggested = suggestions.map { suggestion -> StudioZoom in
            var copy = suggestion
            copy.origin = .auto
            return copy
        }
        let before = project.zooms
        mutate { $0.zooms = Self.sortedByStart($0.zooms.filter { $0.origin != .auto } + suggested) }
        return project.zooms != before
    }

    /// Applies the editable fields from a validated automation project as one undoable edit.
    mutating func applyAutomationProject(_ updated: StudioProject) {
        guard updated.id == manifest.id else { return }
        restore(StudioEditableState(project: updated))
    }

    // MARK: - Marks

    /// How many marks the project's recordings carry: the moments a person marked while
    /// recording, counted once for each recording even where several clips play it. A single
    /// recording carries its own, such as those a trimmer passed on to its draft.
    var markCount: Int {
        if let sources = manifest.mediaSources, !sources.isEmpty {
            return sources.reduce(0) { $0 + ($1.sources.screen.moments?.count ?? 0) }
        }
        return manifest.sources.screen.moments?.count ?? 0
    }

    /// Takes every mark out of every recording of the project as one undo step that leaves every
    /// other edit alone. Both places the marks are written in go: the project's own sources and
    /// the registry of recordings the clips play. Returns how many marks there were; zero, with
    /// nothing changed, when there were none.
    @discardableResult
    mutating func clearMarks() -> Int {
        let cleared = markCount
        guard cleared > 0 else { return 0 }
        var state = editableState
        state.timelineSources?.screen.moments = nil
        state.recordingMoments = nil
        state.mediaSources = state.mediaSources?.map { source in
            var copy = source
            copy.sources.screen.moments = nil
            return copy
        }
        applyManifestEdit(state)
        return cleared
    }

    // MARK: - Cuts
    //
    // Stretches of the recording the video leaves out. They are stored in source time, so a cut
    // moves nothing else. `project.edits.cuts` is kept in time order without overlaps, so a cut's
    // index identifies it between two edits. Two cuts may touch; the time map plays them as one.

    /// The cut that contains `sourceTime`, or nil. A cut contains its start and not its end, as in
    /// the time map: the frame at its end is the first one kept again.
    func cutIndex(at sourceTime: Double) -> Int? {
        project.edits.cuts.firstIndex { $0.start <= sourceTime && sourceTime < $0.end }
    }

    /// Where a playing preview goes on from when it has reached a stretch the video leaves out:
    /// the next instant that is kept. Nil where `sourceTime` is kept itself, and outside what the
    /// video shows, where playback starts or stops and does not jump.
    func cutSkipTarget(at sourceTime: Double) -> Double? {
        let segments = timeMap.segments
        for index in segments.indices.dropLast()
        where sourceTime >= segments[index].end && sourceTime < segments[index + 1].start {
            return segments[index + 1].start
        }
        return nil
    }

    /// Adds a cut that starts at `sourceTime` and lasts `newCutDuration`, or until the next cut or
    /// the end of the recording when that comes sooner.
    ///
    /// Returns the new cut's index. Unchanged with the index of the cut that is already there, and
    /// unchanged with no index when there is no room for `minimumCutDuration` or the cut would
    /// leave no video.
    @discardableResult
    mutating func addCut(at sourceTime: Double) -> StudioCutEditResult {
        guard sourceTime.isFinite else { return StudioCutEditResult(changed: false, index: nil) }
        let start = clampedSourceTime(sourceTime)
        if let existing = cutIndex(at: start) {
            return StudioCutEditResult(changed: false, index: existing)
        }
        guard let place = newCutPlace(startingAt: start) else {
            return StudioCutEditResult(changed: false, index: nil)
        }

        var cuts = project.edits.cuts
        cuts.insert(StudioTimeRange(start: start, end: place.end), at: place.index)
        return setCuts(cuts)
            ? StudioCutEditResult(changed: true, index: place.index)
            : StudioCutEditResult(changed: false, index: nil)
    }

    /// Whether `addCut(at:)` at this time has a cut to answer with: a new one, or the one that is
    /// already there.
    func canAddCut(at sourceTime: Double) -> Bool {
        guard sourceTime.isFinite else { return false }
        let start = clampedSourceTime(sourceTime)
        if cutIndex(at: start) != nil {
            return true
        }
        guard let place = newCutPlace(startingAt: start) else { return false }
        var edits = project.edits
        edits.cuts.insert(StudioTimeRange(start: start, end: place.end), at: place.index)
        return leavesEnoughVideo(edits)
    }

    /// Deletes a cut, which puts its stretch back into the video.
    @discardableResult
    mutating func removeCut(at index: Int) -> StudioCutEditResult {
        guard project.edits.cuts.indices.contains(index) else {
            return StudioCutEditResult(changed: false, index: nil)
        }
        mutate { $0.edits.cuts.remove(at: index) }
        return StudioCutEditResult(changed: true, index: nil)
    }

    /// Moves a cut's start. It stays at or after the end of the cut before it, and at least
    /// `minimumCutDuration` before its own end.
    @discardableResult
    mutating func setCutStart(at index: Int, to sourceTime: Double) -> StudioCutEditResult {
        retimeCut(at: index, part: .start, to: sourceTime)
    }

    /// Moves a cut's end. It stays at least `minimumCutDuration` after its own start, and at or
    /// before the start of the next cut and the end of the recording.
    @discardableResult
    mutating func setCutEnd(at index: Int, to sourceTime: Double) -> StudioCutEditResult {
        retimeCut(at: index, part: .end, to: sourceTime)
    }

    /// Moves a whole cut so it starts at `sourceTime`, keeping its length. It stays between the cut
    /// before it and the cut after it, or the ends of the recording.
    @discardableResult
    mutating func moveCut(at index: Int, to sourceTime: Double) -> StudioCutEditResult {
        retimeCut(at: index, part: .body, to: sourceTime)
    }

    private mutating func retimeCut(at index: Int, part: StudioLaneBlockPart, to sourceTime: Double) -> StudioCutEditResult {
        guard project.edits.cuts.indices.contains(index) else {
            return StudioCutEditResult(changed: false, index: nil)
        }
        guard let timing = cutTiming(at: index, part: part, to: sourceTime) else {
            return StudioCutEditResult(changed: false, index: index)
        }
        return replaceCut(at: index, start: timing.start, end: timing.end)
    }

    /// The cut after the selected one, for stepping through the cuts. With nothing selected, the
    /// cut at `playhead` or the first one after it. Nil when there is none.
    func cutIndex(after selected: Int?, playhead: Double) -> Int? {
        let cuts = project.edits.cuts
        if let selected, cuts.indices.contains(selected) {
            return selected + 1 < cuts.count ? selected + 1 : nil
        }
        return cuts.firstIndex { $0.end > playhead }
    }

    /// The cut before the selected one. With nothing selected, the cut at `playhead` or the last
    /// one before it. Nil when there is none.
    func cutIndex(before selected: Int?, playhead: Double) -> Int? {
        let cuts = project.edits.cuts
        if let selected, cuts.indices.contains(selected) {
            return selected > 0 ? selected - 1 : nil
        }
        return cuts.lastIndex { $0.start <= playhead }
    }

    /// Where the cut at `index` of `before` is in `after`, for an edit that did not say, such as
    /// undo. When the two lists differ in that one cut at most, it is that cut, changed: the same
    /// place. Otherwise it is the cut that shares the most time with it, and among equals the one
    /// nearest to where it was. Nil when there was no such cut, or none shares any time with it.
    static func cutIndex(following index: Int, from before: [StudioTimeRange], to after: [StudioTimeRange]) -> Int? {
        guard before.indices.contains(index) else { return nil }

        if before.count == after.count,
           before.indices.allSatisfy({
               $0 == index || (before[$0].start == after[$0].start && before[$0].end == after[$0].end)
           }) {
            return index
        }

        let cut = before[index]
        var best: Int?
        var bestShared = 0.0
        for (position, candidate) in after.enumerated() {
            let shared = min(cut.end, candidate.end) - max(cut.start, candidate.start)
            guard shared > 0 else { continue }
            if let current = best {
                let isNearer = shared == bestShared && abs(position - index) < abs(current - index)
                guard shared > bestShared || isNearer else { continue }
            }
            best = position
            bestShared = shared
        }
        return best
    }

    // MARK: - Speed
    //
    // Stretches of the recording the video plays faster or slower. They are stored in source time,
    // like cuts, so one moves nothing else in the project; what it changes is how long the video
    // is. `project.edits.speed` is kept in time order without overlaps, so a speed change's index
    // identifies it between two edits. Two may touch.

    /// The speed change that contains `sourceTime`, or nil. It contains its start and not its end,
    /// as in the time map.
    func speedIndex(at sourceTime: Double) -> Int? {
        project.edits.speed.firstIndex { $0.start <= sourceTime && sourceTime < $0.end }
    }

    /// How fast a playing preview goes at `sourceTime`: how many seconds of the recording pass in
    /// one second, as in the video. 1 outside every speed change, and where the video keeps
    /// nothing.
    func playbackRate(at sourceTime: Double) -> Double {
        timeMap.rate(at: sourceTime)
    }

    /// Adds a speed change that starts at `sourceTime`, plays at `newSpeedRate`, and covers
    /// `newSpeedDuration` of the recording, or up to the next speed change or the end of the
    /// recording when that comes sooner.
    ///
    /// Returns the new speed change's index. Unchanged with the index of the one that is already
    /// there, and unchanged with no index when there is no room for `minimumSpeedDuration` or the
    /// video would become too short.
    @discardableResult
    mutating func addSpeed(at sourceTime: Double) -> StudioSpeedEditResult {
        guard sourceTime.isFinite else { return StudioSpeedEditResult(changed: false, index: nil) }
        let start = clampedSourceTime(sourceTime)
        if let existing = speedIndex(at: start) {
            return StudioSpeedEditResult(changed: false, index: existing)
        }
        guard let place = newSpeedPlace(startingAt: start) else {
            return StudioSpeedEditResult(changed: false, index: nil)
        }

        var speed = project.edits.speed
        speed.insert(StudioSpeedRange(start: start, end: place.end, rate: Self.newSpeedRate), at: place.index)
        return setSpeed(speed)
            ? StudioSpeedEditResult(changed: true, index: place.index)
            : StudioSpeedEditResult(changed: false, index: nil)
    }

    /// Whether `addSpeed(at:)` at this time has a speed change to answer with: a new one, or the
    /// one that is already there.
    func canAddSpeed(at sourceTime: Double) -> Bool {
        guard sourceTime.isFinite else { return false }
        let start = clampedSourceTime(sourceTime)
        if speedIndex(at: start) != nil {
            return true
        }
        guard let place = newSpeedPlace(startingAt: start) else { return false }
        var edits = project.edits
        edits.speed.insert(StudioSpeedRange(start: start, end: place.end, rate: Self.newSpeedRate), at: place.index)
        return leavesEnoughVideo(edits)
    }

    /// Deletes a speed change, so its stretch plays at the recording's own speed again. Not made
    /// when that would leave too little video, which only a slower stretch in a video of a few
    /// frames can.
    @discardableResult
    mutating func removeSpeed(at index: Int) -> StudioSpeedEditResult {
        guard project.edits.speed.indices.contains(index) else {
            return StudioSpeedEditResult(changed: false, index: nil)
        }
        var speed = project.edits.speed
        speed.remove(at: index)
        return setSpeed(speed)
            ? StudioSpeedEditResult(changed: true, index: nil)
            : StudioSpeedEditResult(changed: false, index: index)
    }

    /// Moves a speed change's start. It stays at or after the end of the one before it, and at
    /// least `minimumSpeedDuration` before its own end.
    @discardableResult
    mutating func setSpeedStart(at index: Int, to sourceTime: Double) -> StudioSpeedEditResult {
        retimeSpeed(at: index, part: .start, to: sourceTime)
    }

    /// Moves a speed change's end. It stays at least `minimumSpeedDuration` after its own start,
    /// and at or before the start of the next one and the end of the recording.
    @discardableResult
    mutating func setSpeedEnd(at index: Int, to sourceTime: Double) -> StudioSpeedEditResult {
        retimeSpeed(at: index, part: .end, to: sourceTime)
    }

    /// Moves a whole speed change so it starts at `sourceTime`, keeping its length and its rate.
    /// It stays between the one before it and the one after it, or the ends of the recording.
    @discardableResult
    mutating func moveSpeed(at index: Int, to sourceTime: Double) -> StudioSpeedEditResult {
        retimeSpeed(at: index, part: .body, to: sourceTime)
    }

    private mutating func retimeSpeed(at index: Int, part: StudioLaneBlockPart, to sourceTime: Double) -> StudioSpeedEditResult {
        guard project.edits.speed.indices.contains(index) else {
            return StudioSpeedEditResult(changed: false, index: nil)
        }
        guard let timing = speedTiming(at: index, part: part, to: sourceTime) else {
            return StudioSpeedEditResult(changed: false, index: index)
        }
        var entry = project.edits.speed[index]
        entry.start = timing.start
        entry.end = timing.end
        return replaceSpeed(at: index, with: entry)
    }

    /// Sets how fast a speed change plays: how many seconds of the recording pass in one second
    /// of video. A rate outside what the time map plays counts as the nearer limit. A rate of 1
    /// keeps the range editable while playing at the recording's own speed.
    @discardableResult
    mutating func setSpeedRate(at index: Int, to rate: Double) -> StudioSpeedEditResult {
        let speed = project.edits.speed
        guard speed.indices.contains(index) else {
            return StudioSpeedEditResult(changed: false, index: nil)
        }
        guard rate.isFinite, rate > 0 else { return StudioSpeedEditResult(changed: false, index: index) }

        let limited = StudioCanvasMath.clamped(rate, StudioTimeMap.slowestRate, StudioTimeMap.fastestRate)
        var entry = speed[index]
        entry.rate = limited
        return replaceSpeed(at: index, with: entry)
    }

    /// The speed change after the selected one, for stepping through them. With nothing selected,
    /// the one at `playhead` or the first one after it. Nil when there is none.
    func speedIndex(after selected: Int?, playhead: Double) -> Int? {
        let speed = project.edits.speed
        if let selected, speed.indices.contains(selected) {
            return selected + 1 < speed.count ? selected + 1 : nil
        }
        return speed.firstIndex { $0.end > playhead }
    }

    /// The speed change before the selected one. With nothing selected, the one at `playhead` or
    /// the last one before it. Nil when there is none.
    func speedIndex(before selected: Int?, playhead: Double) -> Int? {
        let speed = project.edits.speed
        if let selected, speed.indices.contains(selected) {
            return selected > 0 ? selected - 1 : nil
        }
        return speed.lastIndex { $0.start <= playhead }
    }

    /// Where the speed change at `index` of `before` is in `after`, for an edit that did not say,
    /// such as undo. When the two lists differ in that one speed change at most, it is that one,
    /// changed: the same place. Otherwise it is the one that shares the most time with it, and
    /// among equals the one nearest to where it was. Nil when there was no such speed change, or
    /// none shares any time with it.
    static func speedIndex(following index: Int, from before: [StudioSpeedRange], to after: [StudioSpeedRange]) -> Int? {
        guard before.indices.contains(index) else { return nil }

        if before.count == after.count,
           before.indices.allSatisfy({
               $0 == index
                   || (before[$0].start == after[$0].start && before[$0].end == after[$0].end && before[$0].rate == after[$0].rate)
           }) {
            return index
        }

        let entry = before[index]
        var best: Int?
        var bestShared = 0.0
        for (position, candidate) in after.enumerated() {
            let shared = min(entry.end, candidate.end) - max(entry.start, candidate.start)
            guard shared > 0 else { continue }
            if let current = best {
                let isNearer = shared == bestShared && abs(position - index) < abs(current - index)
                guard shared > bestShared || isNearer else { continue }
            }
            best = position
            bestShared = shared
        }
        return best
    }

    // MARK: - Bubble Dragging

    /// Moves the camera bubble so its top-left corner is at `desiredTopLeft` (canvas pixels for a
    /// canvas of `canvasSize`), kept on the canvas. This inverts section 6.3 of the format spec: the
    /// bubble is anchored to the corner nearest its center and the rest becomes the offset.
    mutating func moveBubble(topLeft desiredTopLeft: CGPoint, canvasSize: CGSize) {
        guard hasCamera, canvasSize.width > 0, canvasSize.height > 0,
              desiredTopLeft.x.isFinite, desiredTopLeft.y.isFinite else { return }
        let width = Double(canvasSize.width)
        let height = Double(canvasSize.height)
        guard let size = bubbleRect(in: project, width: width, height: height) else { return }

        let x = StudioCanvasMath.clamped(Double(desiredTopLeft.x), 0, max(0, width - size.width))
        let y = StudioCanvasMath.clamped(Double(desiredTopLeft.y), 0, max(0, height - size.height))
        let isLeft = x + size.width / 2 < width / 2
        let isTop = y + size.height / 2 < height / 2
        let anchor: StudioAnchor = isTop ? (isLeft ? .topLeft : .topRight) : (isLeft ? .bottomLeft : .bottomRight)

        let index = currentSceneIndex
        var anchored = project
        anchored.scenes[index].layout = .bubble
        anchored.scenes[index].bubble.anchor = anchor
        anchored.scenes[index].bubble.offsetX = 0
        anchored.scenes[index].bubble.offsetY = 0
        guard let base = bubbleRect(in: anchored, width: width, height: height) else { return }

        mutate {
            $0.scenes[index].bubble.anchor = anchor
            $0.scenes[index].bubble.offsetX = (x - base.x) / width
            $0.scenes[index].bubble.offsetY = (y - base.y) / height
        }
    }

    mutating func moveBubble(center desiredCenter: CGPoint, canvasSize: CGSize) {
        guard hasCamera, canvasSize.width > 0, canvasSize.height > 0,
              let size = bubbleRect(in: project, width: Double(canvasSize.width), height: Double(canvasSize.height))
        else { return }
        moveBubble(
            topLeft: CGPoint(x: Double(desiredCenter.x) - size.width / 2, y: Double(desiredCenter.y) - size.height / 2),
            canvasSize: canvasSize
        )
    }

    /// The rectangle the current scene's bubble has at rest on a canvas of the given size, whatever
    /// its layout is.
    func bubbleRect(canvasSize: CGSize) -> StudioRect? {
        guard canvasSize.width > 0, canvasSize.height > 0 else { return nil }
        return bubbleRect(in: project, width: Double(canvasSize.width), height: Double(canvasSize.height))
    }

    // MARK: - Trim, Audio, Overlays

    /// Sets the trim in source time. The kept range stays inside the recording, in order, and at
    /// least `minimumDuration` long (or the whole recording when it is shorter). A trim that would
    /// leave less video than that, between the cuts and at the speed of what is left, is not made.
    mutating func setTrim(start: Double, end: Double?) {
        guard let edits = validatedTrim(start: start, end: end) else { return }
        mutate { $0.edits = edits }
    }

    private func validatedTrim(start: Double, end: Double?) -> StudioEdits? {
        let edits = clampedEdits(project.edits, trimStart: start, trimEnd: end)
        guard (edits.cuts.isEmpty && edits.speed.isEmpty) || leavesEnoughVideo(edits) else { return nil }
        return edits
    }

    /// A refused move leaves the handle at its last valid position, even if the pointer goes on.
    func trimTiming(isStart: Bool, to value: Double) -> StudioEdits? {
        let minimum = min(Self.minimumDuration, sourceDuration)
        let current = project.edits
        let clip = selectedClip
        if isStart {
            let lower = clip?.sourceStart ?? 0
            let latest = max(lower, (current.trimEnd ?? sourceDuration) - minimum)
            return validatedTrim(start: min(max(value, lower), latest), end: current.trimEnd)
        }
        let upper = clip?.sourceEnd ?? sourceDuration
        let earliest = min(upper, current.trimStart + minimum)
        return validatedTrim(start: current.trimStart, end: max(min(value, upper), earliest))
    }

    /// Moves the trim start, leaving the end where it is.
    mutating func setTrimStart(_ value: Double) {
        guard let edits = trimTiming(isStart: true, to: value) else { return }
        mutate { $0.edits = edits }
    }

    /// Moves the trim end, leaving the start where it is.
    mutating func setTrimEnd(_ value: Double) {
        guard let edits = trimTiming(isStart: false, to: value) else { return }
        mutate { $0.edits = edits }
    }

    mutating func setMuted(_ isMuted: Bool) {
        mutate { $0.audio.muted = isMuted }
    }

    /// How loud the video's sound is as a whole, from 0 (silent) to 1 (as recorded). Every
    /// recording has this one, whatever its sound tracks hold.
    var volume: Double { StudioSound.volume(project.audio.volume) }

    /// Sets how loud the video's sound is as a whole, from 0 to 1. A value that is not a number
    /// is not taken.
    mutating func setVolume(_ value: Double) {
        guard !value.isNaN else { return }
        mutate { $0.audio.volume = StudioSound.volume(value) }
    }

    /// Whether the recording has the computer's sound in a track of its own, so that its volume
    /// can be set. False for one track that holds everything, and when the project does not say
    /// what its tracks hold.
    var hasSystemSoundTrack: Bool { hasSoundTrack(.system) }

    /// Whether the recording has the microphone in a track of its own.
    var hasMicrophoneTrack: Bool { hasSoundTrack(.microphone) }

    /// How loud the computer's sound is in the video, from 0 (silent) to 1 (as recorded).
    var systemVolume: Double { StudioSound.volume(project.audio.systemVolume) }

    /// How loud the microphone is in the video, from 0 (silent) to 1 (as recorded).
    var microphoneVolume: Double { StudioSound.volume(project.audio.microphoneVolume) }

    /// Sets how loud the computer's sound is, from 0 to 1. A value that is not a number is not
    /// taken.
    mutating func setSystemVolume(_ value: Double) {
        guard !value.isNaN else { return }
        mutate { $0.audio.systemVolume = StudioSound.volume(value) }
    }

    /// Sets how loud the microphone is, from 0 to 1. A value that is not a number is not taken.
    mutating func setMicrophoneVolume(_ value: Double) {
        guard !value.isNaN else { return }
        mutate { $0.audio.microphoneVolume = StudioSound.volume(value) }
    }

    private func hasSoundTrack(_ kind: StudioAudioTrackKind) -> Bool {
        project.sources.screen.audioTracks?.contains(kind.rawValue) ?? false
    }

    /// What voice cleanup can apply to in this clip: the microphone when it has a track of its
    /// own, and the computer's sound, or one track that may hold it, which is never cleaned
    /// unless chosen (section 18.1).
    var voiceCleanupTargets: [StudioAudioCleanupTarget] {
        let kinds = project.sources.screen.audioTracks.map { $0.map { StudioAudioTrackKind(rawValue: $0) ?? .mixed } } ?? [.mixed]
        return StudioAudioCleanupTarget.allCases.filter { target in
            kinds.contains { target == .microphone ? $0 == .microphone : $0 != .microphone }
        }
    }

    func voiceCleanup(_ target: StudioAudioCleanupTarget) -> StudioVoiceCleanup {
        project.audio.cleanup?[target] ?? StudioVoiceCleanup()
    }

    /// Changes the cleanup of one kind of this clip's sound. Strengths outside 0...1 are not taken.
    mutating func setVoiceCleanup(_ target: StudioAudioCleanupTarget, _ change: (inout StudioVoiceCleanup) -> Void) {
        var cleanup = project.audio.cleanup ?? StudioAudioCleanup()
        var value = cleanup[target] ?? StudioVoiceCleanup()
        change(&value)
        guard StudioVoiceCleanup.isValidStrength(value.noiseStrength), StudioVoiceCleanup.isValidStrength(value.levelStrength),
              value != (cleanup[target] ?? StudioVoiceCleanup()) else { return }
        cleanup[target] = value
        mutate { $0.audio.cleanup = cleanup }
    }

    mutating func applyAudioClipGainSample(_ id: String, volume: Double) throws -> Bool {
        guard volume.isFinite, (0...1).contains(volume) else {
            throw StudioProjectError.invalidProject("Volume must be between 0 and 1.")
        }
        guard isGroupingEdits else { return false }
        guard let index = manifest.timeline?.audioClips.firstIndex(where: { $0.id == id }) else {
            throw StudioProjectError.invalidProject("No such audio clip.")
        }
        guard manifest.timeline?.audioClips[index].volume != volume else { return false }
        manifest.timeline?.audioClips[index].volume = volume
        return true
    }

    /// Applies a narration slider sample without building or comparing another undo snapshot.
    @discardableResult
    mutating func applyNarrationCleanupSample(_ id: String, noise: Double?, level: Double?) throws -> Bool {
        guard isGroupingEdits, let index = manifest.timeline?.audioClips.firstIndex(where: { $0.id == id }) else { return false }
        let current = manifest.timeline?.audioClips[index].cleanup ?? StudioVoiceCleanup()
        var value = current
        if let noise { value.noiseStrength = noise }
        if let level { value.levelStrength = level }
        guard StudioVoiceCleanup.isValidStrength(value.noiseStrength), StudioVoiceCleanup.isValidStrength(value.levelStrength) else {
            throw StudioProjectError.invalidProject("Voice cleanup strengths must be between 0 and 1.")
        }
        guard value != current else { return false }
        manifest.timeline?.audioClips[index].cleanup = value
        return true
    }

    private var finishedMix: String?
    private var finishedDuration = 0.0
    var usesFinishedCaptions: Bool { manifest.timeline?.finishedCaptions?.active == true }
    var finishedCaptionsStale: Bool {
        guard let track = manifest.timeline?.finishedCaptions else { return false }
        return track.reviewedMix != finishedMix
    }
    var captionDuration: Double { usesFinishedCaptions ? finishedDuration : sourceDuration }
    var editingCaptions: StudioCaptions {
        guard let track = manifest.timeline?.finishedCaptions, track.active else { return project.captions }
        return StudioCaptions(language: track.language, cues: track.cues)
    }
    var editingCaptionOverlay: StudioCaptionOverlay {
        guard let track = manifest.timeline?.finishedCaptions, track.active else { return project.overlays.captions }
        return track.overlay
    }

    // Update on a committed edit, not during a gesture or as the playhead advances.
    private mutating func refreshFinishedMix() {
        guard manifest.timeline?.finishedCaptions != nil, let map = try? StudioTimelineMap(project: manifest) else {
            finishedMix = nil
            finishedDuration = 0
            return
        }
        finishedMix = try? StudioFinishedCaptionTrack.fingerprint(manifest)
        finishedDuration = map.duration
    }

    private mutating func editFinishedTrack(_ change: (inout StudioFinishedCaptions) -> Void) {
        guard var track = manifest.timeline?.finishedCaptions else { return }
        change(&track)
        var state = editableState
        state.timeline?.finishedCaptions = track
        applyManifestEdit(state)
    }

    mutating func setFinishedCaptionsActive(_ active: Bool) {
        editFinishedTrack { $0.active = active }
    }

    mutating func markFinishedCaptionsReviewed() {
        guard usesFinishedCaptions, let finishedMix else { return }
        editFinishedTrack { $0.reviewedMix = finishedMix }
    }

    private mutating func editCaptionOverlay(_ change: (inout StudioCaptionOverlay) -> Void) {
        if usesFinishedCaptions { editFinishedTrack { change(&$0.overlay) } }
        else { mutate { change(&$0.overlays.captions) } }
    }

    private mutating func editCues(_ change: (inout [StudioCaptionCue]) -> Void) {
        if usesFinishedCaptions { editFinishedTrack { change(&$0.cues) } }
        else { mutate { change(&$0.captions.cues) } }
    }

    /// Whether the captions are drawn into the picture (section 15.4 of the project format).
    mutating func setCaptionsDrawn(_ isDrawn: Bool) {
        editCaptionOverlay { $0.enabled = isDrawn }
    }

    mutating func setCaptionSize(_ size: StudioCaptionSize) {
        editCaptionOverlay { $0.size = size }
    }

    mutating func setCaptionPosition(_ position: StudioCaptionPosition) {
        editCaptionOverlay { $0.position = position }
    }

    mutating func setCaptionAppearance(_ appearance: StudioCaptionAppearance) {
        editCaptionOverlay { $0.appearance = appearance }
    }

    mutating func setClickRingsEnabled(_ isEnabled: Bool) {
        mutate { $0.overlays.clicks.enabled = isEnabled }
    }

    mutating func setClickRingColor(_ color: String) {
        guard let hex = StudioStyle.normalizedColor(color) else { return }
        mutate { $0.overlays.clicks.color = hex }
    }

    mutating func setClickRing(_ key: WritableKeyPath<StudioClickOverlay, Double>, to value: Double) {
        guard value.isFinite else { return }
        let range: ClosedRange<Double>
        switch key {
        case \StudioClickOverlay.size: range = StudioStyle.clickSizeRange
        case \StudioClickOverlay.strokeWidth: range = StudioStyle.clickStrokeWidthRange
        case \StudioClickOverlay.opacity: range = StudioStyle.clickOpacityRange
        case \StudioClickOverlay.duration: range = StudioStyle.clickDurationRange
        default: return
        }
        mutate { $0.overlays.clicks[keyPath: key] = StudioCanvasMath.clamped(value, range.lowerBound, range.upperBound) }
    }

    mutating func setClickStyle(_ style: StudioClickStyle) {
        mutate { $0.overlays.clicks.style = style }
    }

    mutating func setCursorClickBounce(_ enabled: Bool) {
        mutate { $0.overlays.cursor.clickBounce = enabled }
    }

    mutating func setCursorClickBounceStyle(_ style: StudioClickBounceStyle) {
        mutate { $0.overlays.cursor.clickBounceStyle = style }
    }

    mutating func setCursorClickBounceAmount(_ amount: Double) {
        guard amount.isFinite else { return }
        mutate {
            $0.overlays.cursor.clickBounceAmount = StudioCanvasMath.clamped(
                amount,
                StudioPointer.smallestBounceAmount,
                StudioPointer.largestBounceAmount
            )
        }
    }

    mutating func setCursorOverlayEnabled(_ isEnabled: Bool) {
        mutate { $0.overlays.cursor.enabled = isEnabled }
    }

    mutating func setCursorOverlaySize(_ size: Double) {
        guard size.isFinite else { return }
        mutate { $0.overlays.cursor.size = StudioCanvasMath.clamped(size, StudioPointer.smallestSize, StudioPointer.largestSize) }
    }

    mutating func setCursorOverlaySmoothing(_ smoothing: Double) {
        guard smoothing.isFinite else { return }
        mutate { $0.overlays.cursor.smoothing = StudioCanvasMath.clamped(smoothing, 0, 1) }
    }

    mutating func setCursorOverlayHideWhenIdle(_ hides: Bool) {
        mutate { $0.overlays.cursor.hideWhenIdle = hides }
    }

    mutating func setCursorOverlayIdleDelay(_ delay: Double) {
        guard delay.isFinite else { return }
        mutate { $0.overlays.cursor.idleDelay = StudioCanvasMath.clamped(delay, StudioPointer.shortestIdleDelay, StudioPointer.longestIdleDelay) }
    }

    mutating func setBrandingEnabled(_ isEnabled: Bool) {
        mutate { $0.overlays.branding = isEnabled }
    }

    // MARK: - Captions
    //
    // An index is a cue's place in `editingCaptions.cues`. What this app writes there is in time
    // order, and what an agent or another app wrote need not be. Each edit is one undo step.

    /// Puts `cues` in place of the captions: section 15.5 of the project format.
    mutating func replaceCaptions(_ cues: [StudioCaptionCue]) {
        let ordered = cues.inTimeOrder()
        mutate {
            $0.captions.language = nil
            $0.captions.cues = ordered
        }
    }

    /// Puts what speech recognition heard in place of the captions: section 15.7 of the project
    /// format.
    mutating func setGeneratedCaptions(language: String?, cues: [StudioCaptionCue]) {
        let ordered = cues.inTimeOrder()
        mutate {
            $0.captions.language = language
            $0.captions.cues = ordered
        }
    }

    /// Changes what a cue says. Its words go with the text they were of. Text that cleans to what
    /// the cue already says changes nothing.
    @discardableResult
    mutating func setCaptionText(at index: Int, to text: String) -> Bool {
        guard editingCaptions.cues.indices.contains(index) else { return false }
        let cleaned = StudioCaptionResolver.cleanText(text)
        guard cleaned != StudioCaptionResolver.cleanText(editingCaptions.cues[index].text) else { return false }
        editCues {
            $0[index].text = cleaned
            $0[index].words = []
        }
        return true
    }

    /// Takes a cue out. False when there is no such cue.
    @discardableResult
    mutating func removeCaption(at index: Int) -> Bool {
        guard editingCaptions.cues.indices.contains(index) else { return false }
        editCues { $0.remove(at: index) }
        return true
    }

    /// Moves one end of a cue toward `sourceTime`. Returns where the cue is now, or nil when
    /// nothing changed.
    @discardableResult
    mutating func retimeCaption(at index: Int, edge: StudioCaptionEdge, to sourceTime: Double) -> Int? {
        guard let result = StudioCaptionEditing.retime(
            editingCaptions.cues,
            at: index,
            edge: edge,
            to: sourceTime,
            sourceDuration: captionDuration
        ) else { return nil }
        editCues { $0 = result.cues }
        return result.index
    }

    /// Splits a cue in two at `sourceTime`. Returns where the second part is, or nil when the cue
    /// cannot be split there.
    @discardableResult
    mutating func splitCaption(at index: Int, sourceTime: Double) -> Int? {
        guard let result = StudioCaptionEditing.split(editingCaptions.cues, at: index, time: sourceTime) else { return nil }
        editCues { $0 = result.cues }
        return result.index
    }

    /// Puts a cue together with the one after it. Returns where the merged cue is, or nil when
    /// there is no cue after it.
    @discardableResult
    mutating func mergeCaptionWithNext(at index: Int) -> Int? {
        guard let result = StudioCaptionEditing.mergeWithNext(editingCaptions.cues, at: index) else { return nil }
        editCues { $0 = result.cues }
        return result.index
    }

    /// Makes the safe fixes of section 15.6, and says how many things changed.
    @discardableResult
    mutating func fixCaptions() -> Int {
        let result = StudioCaptionQuality.fix(editingCaptions.cues, sourceDuration: captionDuration)
        if result.applied > 0 {
            editCues { $0 = result.cues }
        }
        return result.applied
    }

    // MARK: - Styles

    /// Copies the chosen sections of a style into the project as one undo step, and says what was
    /// applied and what was skipped. Nothing is recorded when nothing changes. The sections go
    /// through the same paths as the inspector's controls: the canvas is project-wide, the others
    /// belong to the selected clip, and captions to the finished track while it is active.
    @discardableResult
    mutating func applyStyle(
        _ style: StudioStyle,
        sections: Set<StudioStyleSection> = StudioStyleSection.defaultSections
    ) -> StudioStyleApplyReport {
        let style = style.normalized()
        let ownsGroup = !isGroupingEdits
        beginEditingGroup()
        let appliesFinishedCaptions = usesFinishedCaptions && sections.contains(.captions)
        var report = StudioStyleApplyReport()
        mutate {
            report = style.apply(to: &$0, sections: appliesFinishedCaptions ? sections.subtracting([.captions]) : sections)
        }
        if appliesFinishedCaptions {
            editFinishedTrack { style.applyCaptions(to: &$0.overlay) }
            report.applied = StudioStyleSection.allCases.filter { section in
                section == .captions || report.applied.contains(section)
            }
        }
        if ownsGroup { commitEditingGroup() }
        return report
    }

    // MARK: - Bookkeeping

    /// Records that `exported` (the editable state that was rendered) is now on disk as a video.
    mutating func markExported(_ exported: StudioEditableState) {
        exportedState = exported
    }

    mutating func adoptOwnedScreen(from saved: StudioProject) {
        guard saved.id == project.id, project.sources.screen.external, !saved.sources.screen.external else { return }
        // Only where the footage is changes. The marks are an edit, which may not be saved yet.
        let moments = manifest.sources.screen.moments
        manifest.sources.screen = saved.sources.screen
        manifest.sources.screen.moments = moments
    }

    /// Takes the fields the store or other windows own from the saved project, leaving edits alone.
    mutating func refreshBookkeeping(from saved: StudioProject) {
        manifest.exports = saved.exports
        manifest.modifiedAt = saved.modifiedAt
        manifest.lastOpenedAt = saved.lastOpenedAt
        manifest.keepSources = saved.keepSources
        manifest.name = saved.name
    }

    // MARK: - Geometry

    /// How wide the handle at each end of a lane block is, in points.
    static let laneHandleWidth = 8.0

    /// The narrowest block with room for a handle inside each end and something to move it by
    /// between them.
    static let laneHandleMinimumBlockWidth = 28.0

    /// Whether a block has its handles inside its ends.
    static func laneBlockHasInsideHandles(blockWidth: Double) -> Bool {
        blockWidth.isFinite && blockWidth >= laneHandleMinimumBlockWidth
    }

    /// How far a block's handles stand out past each of its ends. A block with room has them
    /// inside. A narrower one gets them outside while it is selected, so a cut of one second in
    /// a long recording can still be made longer by dragging.
    static func laneHandleOutset(blockWidth: Double, isSelected: Bool) -> Double {
        guard isSelected, !laneBlockHasInsideHandles(blockWidth: blockWidth) else { return 0 }
        return laneHandleWidth
    }

    /// What a press at `x` takes hold of, with `x` measured from the block's left edge: below 0
    /// and past `blockWidth` are the handles that stand outside a narrow selected block.
    static func laneBlockPart(x: Double, blockWidth: Double, isSelected: Bool) -> StudioLaneBlockPart {
        if laneBlockHasInsideHandles(blockWidth: blockWidth) {
            if x <= laneHandleWidth { return .start }
            if x >= blockWidth - laneHandleWidth { return .end }
            return .body
        }
        guard laneHandleOutset(blockWidth: blockWidth, isSelected: isSelected) > 0 else { return .body }
        if x < 0 { return .start }
        if x > blockWidth { return .end }
        return .body
    }

    /// How each block of a lane is drawn among those it overlaps. `blocks` are where the blocks
    /// are drawn, as a left edge and a width, in drawing order: a later block is on top of an
    /// earlier one. Blocks that only touch do not overlap.
    static func laneOverlaps(blocks: [(left: Double, width: Double)], selectedIndex: Int?) -> [StudioLaneOverlap] {
        guard !blocks.isEmpty else { return [] }
        let order = blocks.indices.sorted { lhs, rhs in
            blocks[lhs].left == blocks[rhs].left ? lhs < rhs : blocks[lhs].left < blocks[rhs].left
        }
        var groups: [[Int]] = []
        var groupRight = -Double.infinity
        for index in order {
            let block = blocks[index]
            if !groups.isEmpty, block.left < groupRight {
                groups[groups.count - 1].append(index)
                groupRight = max(groupRight, block.left + block.width)
            } else {
                groups.append([index])
                groupRight = block.left + block.width
            }
        }

        var overlaps = [StudioLaneOverlap](repeating: StudioLaneOverlap(group: 0, count: 1, showsLabel: true), count: blocks.count)
        for members in groups {
            let first = members.min() ?? 0
            let owner = selectedIndex.flatMap { members.contains($0) ? $0 : nil } ?? members.max() ?? first
            for index in members {
                overlaps[index] = StudioLaneOverlap(group: first, count: members.count, showsLabel: index == owner)
            }
        }
        return overlaps
    }

    /// The blocks drawn at a place along a lane, the one a press there takes first: the selected
    /// block, then the others from the one drawn on top down.
    static func laneBlocks(at x: Double, blocks: [(left: Double, width: Double)], selectedIndex: Int?) -> [Int] {
        let hits = blocks.indices.reversed().filter { index in
            x >= blocks[index].left && x < blocks[index].left + blocks[index].width
        }
        guard let selectedIndex, let position = hits.firstIndex(of: selectedIndex) else { return Array(hits) }
        var ordered = Array(hits)
        ordered.remove(at: position)
        ordered.insert(selectedIndex, at: 0)
        return ordered
    }

    /// What a block that overlaps others adds to what it says, for VoiceOver.
    static func laneOverlapText(count: Int) -> String? {
        switch count {
        case ..<2: return nil
        case 2: return "Overlaps 1 other annotation"
        default: return "Overlaps \(count - 1) other annotations"
        }
    }

    /// The canvas aspect-fitted and centered in a view.
    static func canvasGeometry(viewSize: CGSize, canvasSize: CGSize) -> StudioEditorCanvasGeometry {
        guard viewSize.width > 0, viewSize.height > 0, canvasSize.width > 0, canvasSize.height > 0 else {
            return StudioEditorCanvasGeometry(viewSize: viewSize, canvasSize: canvasSize, canvasRectInView: StudioRect())
        }
        let scale = min(viewSize.width / canvasSize.width, viewSize.height / canvasSize.height)
        let width = Double(canvasSize.width * scale)
        let height = Double(canvasSize.height * scale)
        return StudioEditorCanvasGeometry(
            viewSize: viewSize,
            canvasSize: canvasSize,
            canvasRectInView: StudioRect(
                x: (Double(viewSize.width) - width) / 2,
                y: (Double(viewSize.height) - height) / 2,
                width: width,
                height: height
            )
        )
    }

    // MARK: - Sliders

    /// The multiple of `step` nearest to a value, for a slider that stops at every step. Seven
    /// steps of 0.05 come to 0.35000000000000003, so the multiple is rounded to six decimals,
    /// which makes it 0.35: the number a project holds for that notch, and the one a slider that
    /// is moved away and back has to return to. A step of zero or less leaves the value alone.
    static func snapped(_ value: Double, toStep step: Double) -> Double {
        guard step > 0, value.isFinite else { return value }
        let multiple = (value / step).rounded() * step
        return (multiple * 1_000_000).rounded() / 1_000_000
    }

    // MARK: - Accessibility Text

    static func secondsText(_ seconds: Double) -> String {
        String(format: "%.1f seconds", seconds.isFinite ? seconds : 0)
    }

    /// A fraction as a whole percentage, such as "24%". A project file can hold any number, so
    /// one that is not a number reads as 0%, and one too large to count as a million percent.
    static func percentText(_ fraction: Double) -> String {
        "\(wholePercent(fraction))%"
    }

    /// Like `percentText(_:)`, with a plus sign on values above zero: "+3%".
    static func signedPercentText(_ fraction: Double) -> String {
        let percent = wholePercent(fraction)
        return percent > 0 ? "+\(percent)%" : "\(percent)%"
    }

    private static func wholePercent(_ fraction: Double) -> Int {
        guard fraction.isFinite else { return 0 }
        // Kept in range first: a number too large to be an Int would stop the app.
        return Int((StudioCanvasMath.clamped(fraction, -10_000, 10_000) * 100).rounded())
    }

    /// A zoom for VoiceOver, such as "Zoom 2×, 12.0 to 16.5 seconds". The times are source time, as
    /// the trim handles read. "Follows the pointer" and "suggested" are added where they apply.
    static func zoomAccessibilityText(_ zoom: StudioZoom) -> String {
        "Zoom \(zoomDetailText(zoom))"
    }

    /// What is read out when a zoom is stepped to with Previous or Next, which say nothing of where
    /// they land by themselves: which zoom it is, and then what `zoomAccessibilityText` says of it,
    /// such as "Zoom 2 of 5, 2×, 12.0 to 16.5 seconds".
    static func zoomStepText(index: Int, count: Int, zoom: StudioZoom) -> String {
        "\(zoomPositionText(index: index, count: count)), \(zoomDetailText(zoom))"
    }

    /// "2×, 12.0 to 16.5 seconds", with "follows the pointer" and "suggested" where they apply.
    private static func zoomDetailText(_ zoom: StudioZoom) -> String {
        var text = "\(zoomScaleText(zoom.scale)), \(zoomRangeText(zoom))"
        if zoom.focus.mode == .cursor {
            text += ", follows the pointer"
        }
        if zoom.origin == .auto {
            text += ", suggested"
        }
        return text
    }

    /// How much a zoom magnifies, such as "2×" or "1.25×": the scale that is drawn, which is the
    /// stored one kept within 1 to 5, with up to two decimals.
    static func zoomScaleText(_ scale: Double) -> String {
        let drawn = scale.isFinite ? StudioCanvasMath.clamped(scale, 1, 5) : 1
        return "\(scaleText(drawn))×"
    }

    /// When a zoom starts and ends, in source time: "12.0 to 16.5 seconds".
    static func zoomRangeText(_ zoom: StudioZoom) -> String {
        let start = String(format: "%.1f", zoom.start.isFinite ? zoom.start : 0)
        let end = String(format: "%.1f", zoom.end.isFinite ? zoom.end : 0)
        return "\(start) to \(end) seconds"
    }

    /// Which zoom is selected, counting from one: "Zoom 2 of 5".
    static func zoomPositionText(index: Int, count: Int) -> String {
        "Zoom \(index + 1) of \(count)"
    }

    /// What to say after zooms were suggested, given how many suggestions there are now.
    static func zoomSuggestionsText(count: Int) -> String {
        switch count {
        case ...0: return noZoomSuggestionsMessage
        case 1: return "1 zoom suggested."
        default: return "\(count) zooms suggested."
        }
    }

    static func layoutName(_ layout: StudioLayout) -> String {
        switch layout {
        case .screen: return "Screen only"
        case .bubble: return "Screen with camera bubble"
        case .sideBySide: return "Side by side"
        case .camera: return "Camera only"
        }
    }

    static func anchorName(_ anchor: StudioAnchor) -> String {
        switch anchor {
        case .topLeft: return "Top left"
        case .topRight: return "Top right"
        case .bottomLeft: return "Bottom left"
        case .bottomRight: return "Bottom right"
        }
    }

    static func shapeName(_ shape: StudioCameraShape) -> String {
        switch shape {
        case .circle: return "Circle"
        case .roundedRectangle: return "Rounded rectangle"
        case .squircle: return "Squircle"
        case .rectangle: return "Rectangle"
        }
    }

    /// What a choice for the camera's background is called.
    static func cutoutName(_ cutout: StudioCameraCutout) -> String {
        switch cutout {
        case .none: return "Keep"
        case .blur: return "Blur"
        case .remove: return "Remove"
        }
    }

    static func clickStyleName(_ style: StudioClickStyle) -> String {
        switch style {
        case .ring: return "Ring"
        case .ripple: return "Ripple"
        case .pulse: return "Pulse"
        case .target: return "Target"
        case .burst: return "Burst"
        case .confetti: return "Confetti"
        }
    }

    static func clickBounceStyleName(_ style: StudioClickBounceStyle) -> String {
        switch style {
        case .pop: return "Pop"
        case .press: return "Press"
        case .spring: return "Spring"
        }
    }

    static func aspectName(_ aspect: StudioCanvasAspect) -> String {
        switch aspect {
        case .auto: return "Auto"
        case .square: return "1:1"
        case .landscape4x3: return "4:3"
        case .landscape16x9: return "16:9"
        case .portrait3x4: return "3:4"
        case .portrait9x16: return "9:16"
        }
    }

    /// A scene for VoiceOver, such as "Scene 2 of 3, Side by side, 12.0 to 30.5 seconds". The times
    /// are source time, as the trim handles read. Empty when there is no such scene.
    func sceneAccessibilityText(at index: Int) -> String {
        guard project.scenes.indices.contains(index) else { return "" }
        let layout = hasCamera ? project.scenes[index].layout : .screen
        let position = Self.scenePositionText(index: index, count: project.scenes.count)
        return "\(position), \(Self.layoutName(layout)), \(sceneRangeText(at: index))"
    }

    /// Which scene the playhead is in, counting from one: "Scene 2 of 3".
    static func scenePositionText(index: Int, count: Int) -> String {
        "Scene \(index + 1) of \(count)"
    }

    /// When a scene starts and ends, in source time: "12.0 to 30.5 seconds".
    func sceneRangeText(at index: Int) -> String {
        guard let range = sceneRange(at: index) else { return "" }
        return "\(String(format: "%.1f", range.start)) to \(String(format: "%.1f", range.end)) seconds"
    }

    /// Says how long the move into a scene really is when the scene is shorter than the time
    /// asked for. Nil when the move takes as long as asked, or the scene is cut to.
    func sceneMoveLimitedText(at index: Int) -> String? {
        guard index >= 1, project.scenes.indices.contains(index),
              project.scenes[index].transition.kind == .morph else { return nil }
        let asked = StudioCanvasMath.clamped(project.scenes[index].transition.duration, 0, 2)
        let length = sceneTransitionLength(at: index)
        guard length < asked else { return nil }
        return "The scene is shorter than that, so the move takes \(String(format: "%.2f", length)) seconds."
    }

    /// A cut for VoiceOver, such as "Cut, 12.0 to 16.5 seconds". The times are source time, as the
    /// trim handles read.
    static func cutAccessibilityText(_ cut: StudioTimeRange) -> String {
        "Cut, \(cutRangeText(cut))"
    }

    /// When a cut starts and ends, in source time: "12.0 to 16.5 seconds".
    static func cutRangeText(_ cut: StudioTimeRange) -> String {
        let start = String(format: "%.1f", cut.start.isFinite ? cut.start : 0)
        let end = String(format: "%.1f", cut.end.isFinite ? cut.end : 0)
        return "\(start) to \(end) seconds"
    }

    /// How long a cut is: "4.5 seconds long".
    static func cutLengthText(_ cut: StudioTimeRange) -> String {
        let length = cut.end - cut.start
        return String(format: "%.1f seconds long", length.isFinite ? max(0, length) : 0)
    }

    /// Which cut is selected, counting from one: "Cut 2 of 3".
    static func cutPositionText(index: Int, count: Int) -> String {
        "Cut \(index + 1) of \(count)"
    }

    /// What is read out when a cut is stepped to with Previous or Next, which say nothing of where
    /// they land by themselves: which cut it is and its times, such as
    /// "Cut 2 of 3, 12.0 to 16.5 seconds". A scene that is stepped to is read out with
    /// `sceneAccessibilityText(at:)`, which already says which scene it is.
    static func cutStepText(index: Int, count: Int, cut: StudioTimeRange) -> String {
        "\(cutPositionText(index: index, count: count)), \(cutRangeText(cut))"
    }

    /// A speed change for VoiceOver, such as "Speed 2×, 12.0 to 16.5 seconds". The times are
    /// source time, as the trim handles read.
    static func speedAccessibilityText(_ speed: StudioSpeedRange) -> String {
        "Speed \(speedRateText(speed.rate)), \(speedRangeText(speed))"
    }

    /// How fast a stretch plays, such as "2×" or "0.25×": the rate the time map plays, which is
    /// the stored one kept within its limits, with up to two decimals.
    static func speedRateText(_ rate: Double) -> String {
        "\(scaleText(playedRate(rate)))×"
    }

    /// A rate in words, for the name of the control that chooses it: "Half speed", "Twice the
    /// speed", "4 times the speed".
    static func speedRateName(_ rate: Double) -> String {
        let played = playedRate(rate)
        switch played {
        case 0.25: return "Quarter speed"
        case 0.5: return "Half speed"
        case 1: return "The recording's own speed"
        case 1.5: return "One and a half times the speed"
        case 2: return "Twice the speed"
        default: return "\(scaleText(played)) times the speed"
        }
    }

    /// When a speed change starts and ends, in source time: "12.0 to 16.5 seconds".
    static func speedRangeText(_ speed: StudioSpeedRange) -> String {
        let start = String(format: "%.1f", speed.start.isFinite ? speed.start : 0)
        let end = String(format: "%.1f", speed.end.isFinite ? speed.end : 0)
        return "\(start) to \(end) seconds"
    }

    /// How much of the recording a speed change covers and how long that takes in the video:
    /// "4.5 seconds, plays in 1.1 seconds". It is the whole stretch that counts, whether or not
    /// the trim and the cuts keep all of it.
    static func speedLengthText(_ speed: StudioSpeedRange) -> String {
        let span = speed.end - speed.start
        let length = span.isFinite ? max(0, span) : 0
        return String(format: "%.1f seconds, plays in %.1f seconds", length, length / playedRate(speed.rate))
    }

    /// Which speed change is selected, counting from one: "Speed change 2 of 3".
    static func speedPositionText(index: Int, count: Int) -> String {
        "Speed change \(index + 1) of \(count)"
    }

    /// What is read out when a speed change is stepped to with Previous or Next, which say nothing
    /// of where they land by themselves: which one it is, its rate and its times, such as
    /// "Speed change 2 of 3, 2×, 12.0 to 16.5 seconds".
    static func speedStepText(index: Int, count: Int, speed: StudioSpeedRange) -> String {
        "\(speedPositionText(index: index, count: count)), \(speedRateText(speed.rate)), \(speedRangeText(speed))"
    }

    /// For example "0:02.5 of 0:10.0".
    func playheadText(sourceTime: Double) -> String {
        "\(Self.formattedTime(outputTime(forSourceTime: sourceTime))) of \(Self.formattedTime(outputDuration))"
    }

    // MARK: - Private

    /// Changes the project as part of the undo step before it, for text that is being typed.
    mutating func applyWithoutUndoStep(_ body: (inout StudioProject) -> Void) {
        body(&project)
    }

    mutating func mutate(_ body: (inout StudioProject) -> Void) {
        typingInAnnotation = nil
        choosingColorInAnnotation = nil
        // The group already owns the snapshot. Compare it once, on release.
        if groupedSnapshot != nil {
            body(&project)
            return
        }
        let before = editableState
        body(&project)
        pushUndo(before)
    }

    /// Like `mutate`, then changes the manifest itself in the same undo step, for what the selected
    /// clip's projection does not carry back, such as the project's version.
    mutating func mutate(_ body: (inout StudioProject) -> Void, manifest change: (inout StudioProject) -> Void) {
        typingInAnnotation = nil
        choosingColorInAnnotation = nil
        let before = groupedSnapshot == nil ? editableState : nil
        body(&project)
        change(&manifest)
        if let before { pushUndo(before) }
    }

    private mutating func pushUndo(_ snapshot: StudioEditableState) {
        guard snapshot != editableState else { return }
        refreshFinishedMix()
        undoStack.append(snapshot)
        if undoStack.count > Self.maximumUndoDepth {
            undoStack.removeFirst(undoStack.count - Self.maximumUndoDepth)
        }
        redoStack.removeAll()
    }

    private mutating func ensureScene() {
        if project.scenes.isEmpty {
            project.scenes = [StudioScene(start: 0, layout: hasCamera ? .bubble : .screen)]
        }
    }

    /// Puts the stored scenes in the order section 6.1 of the format reads them in, and drops those
    /// that start at or after the end of the recording, which are never shown.
    private mutating func normalizeStoredScenes() {
        let normalized = StudioLayoutResolver.normalizeScenes(project.scenes)
        let duration = sourceDuration
        project.scenes = normalized.enumerated().filter { $0.offset == 0 || $0.element.start < duration }.map(\.element)
    }

    /// Changes how a scene is entered. Not the first scene, which is entered at once.
    private mutating func editSceneTransition(at index: Int, _ body: (inout StudioTransition) -> Void) -> StudioSceneEditResult {
        guard index >= 1, project.scenes.indices.contains(index) else {
            return StudioSceneEditResult(changed: false, index: min(max(0, index), project.scenes.count - 1))
        }
        var transition = project.scenes[index].transition
        body(&transition)
        guard transition != project.scenes[index].transition else {
            return StudioSceneEditResult(changed: false, index: index)
        }
        let replacement = transition
        mutate { $0.scenes[index].transition = replacement }
        return StudioSceneEditResult(changed: true, index: index)
    }

    /// Keeps the stored cuts as the editor needs them: inside the recording, in time order, and
    /// without overlaps, which are joined. Ranges that remove nothing are dropped, and with them
    /// any whose start or end is not a number, which compares as neither before nor after.
    private mutating func normalizeStoredCuts() {
        let duration = sourceDuration
        var inside: [StudioTimeRange] = []
        for cut in project.edits.cuts {
            var clamped = cut
            clamped.start = StudioCanvasMath.clamped(cut.start, 0, duration)
            clamped.end = StudioCanvasMath.clamped(cut.end, 0, duration)
            if clamped.end > clamped.start {
                inside.append(clamped)
            }
        }

        // In time order, and for equal starts in the order they were in.
        let ordered = inside.enumerated()
            .sorted {
                if $0.element.start == $1.element.start { return $0.offset < $1.offset }
                return $0.element.start < $1.element.start
            }
            .map(\.element)

        var joined: [StudioTimeRange] = []
        for cut in ordered {
            if let last = joined.last, cut.start < last.end {
                joined[joined.count - 1].end = max(last.end, cut.end)
            } else {
                joined.append(cut)
            }
        }
        project.edits.cuts = joined
    }

    /// At least `minimumDuration` of video has to stay, or the whole recording when it is shorter.
    private func leavesEnoughVideo(_ edits: StudioEdits) -> Bool {
        let kept = StudioTimeMap(sourceDuration: sourceDuration, edits: edits).outputDuration
        return kept >= min(Self.minimumDuration, sourceDuration) - 1e-9
    }

    /// Replaces the cuts unless that would leave too little video. True when the project changed.
    private mutating func setCuts(_ cuts: [StudioTimeRange]) -> Bool {
        var edits = project.edits
        edits.cuts = cuts
        guard leavesEnoughVideo(edits) else { return false }
        let before = editableState
        let replacement = edits
        mutate { $0.edits = replacement }
        return before != editableState
    }

    /// Its neighbors keep a cut in its place in the list, so its index stays.
    private mutating func replaceCut(at index: Int, start: Double, end: Double) -> StudioCutEditResult {
        var cuts = project.edits.cuts
        cuts[index].start = start
        cuts[index].end = end
        return StudioCutEditResult(changed: setCuts(cuts), index: index)
    }

    /// Where a cut starting at a time that no cut contains goes in the list, and where it ends:
    /// after `newCutDuration`, or at the next cut or the end of the recording when that comes
    /// sooner. Nil when that leaves less than the shortest cut.
    private func newCutPlace(startingAt start: Double) -> (index: Int, end: Double)? {
        let cuts = project.edits.cuts
        let index = cuts.firstIndex { $0.start > start } ?? cuts.count
        let nextStart = index < cuts.count ? cuts[index].start : sourceDuration
        let end = min(start + Self.newCutDuration, nextStart)
        guard end - start >= Self.minimumCutDuration else { return nil }
        return (index, end)
    }

    /// Keeps the stored speed changes as the editor needs them: the ones the time map counts, in
    /// time order and clear of each other as it reads them (section 7 of the project format), and
    /// inside the recording. So opening a project and saving it again does not change how it plays.
    private mutating func normalizeStoredSpeed() {
        let duration = sourceDuration
        project.edits.speed = StudioTimeMap.normalizedSpeed(project.edits.speed, keepingNormalRate: true).compactMap { entry -> StudioSpeedRange? in
            var inside = entry
            inside.start = StudioCanvasMath.clamped(entry.start, 0, duration)
            inside.end = StudioCanvasMath.clamped(entry.end, 0, duration)
            return inside.end > inside.start ? inside : nil
        }
    }

    /// Replaces the speed changes unless that would leave too little video. A faster stretch makes
    /// the video shorter, and so does taking a slower one away. True when the project changed.
    private mutating func setSpeed(_ speed: [StudioSpeedRange]) -> Bool {
        var edits = project.edits
        edits.speed = speed
        guard leavesEnoughVideo(edits) else { return false }
        let before = editableState
        let replacement = edits
        mutate { $0.edits = replacement }
        return before != editableState
    }

    /// Its neighbors keep a speed change in its place in the list, so its index stays.
    private mutating func replaceSpeed(at index: Int, with entry: StudioSpeedRange) -> StudioSpeedEditResult {
        var speed = project.edits.speed
        speed[index] = entry
        return StudioSpeedEditResult(changed: setSpeed(speed), index: index)
    }

    /// Where a speed change starting at a time that none contains goes in the list, and where it
    /// ends: after `newSpeedDuration`, or at the next one or the end of the recording when that
    /// comes sooner. Nil when that leaves less than the shortest speed change.
    private func newSpeedPlace(startingAt start: Double) -> (index: Int, end: Double)? {
        let speed = project.edits.speed
        let index = speed.firstIndex { $0.start > start } ?? speed.count
        let nextStart = index < speed.count ? speed[index].start : sourceDuration
        let end = min(start + Self.newSpeedDuration, nextStart)
        guard end - start >= Self.minimumSpeedDuration else { return nil }
        return (index, end)
    }

    /// The rate the time map plays for a stored one: kept within its limits, and 1 for what is no
    /// rate at all.
    private static func playedRate(_ rate: Double) -> Double {
        rate.isFinite && rate > 0
            ? StudioCanvasMath.clamped(rate, StudioTimeMap.slowestRate, StudioTimeMap.fastestRate)
            : 1
    }

    private mutating func normalizeTrim() {
        project.edits = clampedEdits(project.edits, trimStart: project.edits.trimStart, trimEnd: project.edits.trimEnd)
    }

    private mutating func sortStoredZooms() {
        project.zooms = Self.sortedByStart(project.zooms)
    }

    /// Where a zoom starting at a time that no zoom contains goes in the list, and where it ends:
    /// after `newZoomDuration`, or at the next zoom or the end of the recording when that comes
    /// sooner. Nil when that leaves less than the shortest zoom.
    private func newZoomPlace(startingAt start: Double) -> (index: Int, end: Double)? {
        let zooms = project.zooms
        let index = zooms.firstIndex { $0.start > start } ?? zooms.count
        let nextStart = index < zooms.count ? zooms[index].start : sourceDuration
        let end = min(start + Self.newZoomDuration, nextStart, sourceDuration)
        guard end - start >= Self.minimumZoomDuration else { return nil }
        return (index, end)
    }

    /// In time order, and for equal starts in the order they were in.
    private static func sortedByStart(_ zooms: [StudioZoom]) -> [StudioZoom] {
        zooms.enumerated()
            .sorted {
                if $0.element.start == $1.element.start { return $0.offset < $1.offset }
                return $0.element.start < $1.element.start
            }
            .map(\.element)
    }

    /// Changes one zoom. An edit that changes a suggested zoom makes it the user's own; one that
    /// changes nothing leaves it a suggestion.
    private mutating func editZoom(at index: Int, isValid: Bool = true, _ body: (inout StudioZoom) -> Void) -> StudioZoomEditResult {
        guard project.zooms.indices.contains(index) else {
            return StudioZoomEditResult(changed: false, index: nil)
        }
        guard isValid else { return StudioZoomEditResult(changed: false, index: index) }

        var edited = project.zooms[index]
        body(&edited)
        guard edited != project.zooms[index] else {
            return StudioZoomEditResult(changed: false, index: index)
        }

        edited.origin = .manual
        let replacement = edited
        mutate {
            $0.zooms[index] = replacement
            $0.zooms = Self.sortedByStart($0.zooms)
        }
        return StudioZoomEditResult(changed: true, index: project.zooms.firstIndex(of: replacement) ?? index)
    }

    private func clampedEdits(_ edits: StudioEdits, trimStart: Double, trimEnd: Double?) -> StudioEdits {
        var copy = edits
        let duration = sourceDuration
        guard duration > 0 else {
            copy.trimStart = 0
            copy.trimEnd = nil
            return copy
        }
        let minimum = min(Self.minimumDuration, duration)
        let startInput = trimStart.isFinite ? trimStart : 0
        let endInput = trimEnd.map { $0.isFinite ? $0 : duration } ?? duration
        var start = StudioCanvasMath.clamped(startInput, 0, duration - minimum)
        var end = StudioCanvasMath.clamped(endInput, minimum, duration)
        if end - start < minimum {
            if start + minimum <= duration {
                end = start + minimum
            } else {
                start = max(0, end - minimum)
            }
        }
        copy.trimStart = start
        copy.trimEnd = abs(end - duration) < 1e-9 ? nil : end
        return copy
    }

    /// The bubble rectangle the layout resolver produces for the current scene of `project` at rest,
    /// forcing the bubble layout so the answer does not depend on the layout currently shown.
    private func bubbleRect(in project: StudioProject, width: Double, height: Double) -> StudioRect? {
        var copy = project
        let index = currentSceneIndex
        guard copy.scenes.indices.contains(index) else { return nil }
        copy.scenes = [copy.scenes[index]]
        copy.scenes[0].start = 0
        copy.scenes[0].layout = .bubble
        return StudioLayoutResolver.resolve(project: copy, time: 0, canvasWidth: width, canvasHeight: height).camera?.rect
    }

    private static func normalizedHex(_ value: String) -> String? {
        var text = value.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        if text.hasPrefix("#") {
            text.removeFirst()
        }
        guard text.count == 6 || text.count == 8, UInt64(text, radix: 16) != nil else {
            return nil
        }
        return "#\(text.prefix(6))"
    }

    private static func isFinite(_ rect: StudioRect) -> Bool {
        rect.x.isFinite && rect.y.isFinite && rect.width.isFinite && rect.height.isFinite
    }

    // The size first, then the position: a rectangle dragged past an edge stops there with its size.
    private static func clampedCrop(_ crop: StudioRect) -> StudioRect {
        var copy = crop
        copy.width = StudioCanvasMath.clamped(crop.width, 0.05, 1)
        copy.height = StudioCanvasMath.clamped(crop.height, 0.05, 1)
        copy.x = StudioCanvasMath.clamped(crop.x, 0, 1 - copy.width)
        copy.y = StudioCanvasMath.clamped(crop.y, 0, 1 - copy.height)
        return copy
    }

    /// Up to two decimals without trailing zeros: 2, 2.5, 1.25.
    private static func scaleText(_ scale: Double) -> String {
        var text = String(format: "%.2f", scale)
        while text.hasSuffix("0") {
            text.removeLast()
        }
        if text.hasSuffix(".") {
            text.removeLast()
        }
        return text
    }
}
