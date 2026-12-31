import Foundation

/// The panels of the Studio inspector. One is on show at a time. The rail down the inspector's
/// edge chooses which, and so does taking hold of something on the timeline or in the preview.
enum StudioInspectorPanel: String, CaseIterable, Identifiable {
    case scene
    case background
    case screen
    case pointer
    case camera
    case zoom
    case annotate
    case cut
    case speed
    case captions
    case audio
    case project

    var id: String { rawValue }

    var title: String {
        switch self {
        case .scene: return "Scene"
        case .background: return "Background"
        case .screen: return "Screen"
        case .pointer: return "Pointer"
        case .camera: return "Camera"
        case .zoom: return "Zoom"
        case .cut: return "Cut"
        case .speed: return "Speed"
        case .annotate: return "Annotate"
        case .captions: return "Captions"
        case .audio: return "Audio"
        case .project: return "Project"
        }
    }

    /// The SF Symbol on the panel's rail button.
    var symbolName: String {
        switch self {
        case .scene: return "rectangle.inset.bottomright.filled"
        case .background: return "photo"
        case .screen: return "macwindow"
        case .pointer: return "cursorarrow.click"
        case .camera: return "video"
        case .zoom: return "plus.magnifyingglass"
        case .cut: return "scissors"
        case .speed: return "gauge.with.needle"
        case .annotate: return "pencil"
        case .captions: return "captions.bubble"
        case .audio: return "speaker.wave.2"
        case .project: return "folder"
        }
    }

    /// What the panel holds, for the rail button's help.
    var summary: String {
        switch self {
        case .scene: return "Scene: layout, splits, and transitions"
        case .background: return "Background and padding"
        case .screen: return "Screen: corners, shadow, and crop"
        case .pointer: return "Pointer: size, motion, and click highlights"
        case .camera: return "Camera: placement, appearance, and crop"
        case .zoom: return "Zooms"
        case .cut: return "Cuts"
        case .speed: return "Speed changes"
        case .annotate: return "Annotations: arrows, callouts, text, shapes, emoji, redaction, and magnifying lenses"
        case .captions: return "Captions: import, edit, and export"
        case .audio: return "Audio: narration, music, silences, mute and volume"
        case .project: return "Project: save, storage, and delete"
        }
    }

    /// The rail's panels in order, in the groups it draws a line between: how the picture looks,
    /// what is edited along the timeline, and the rest. A recording without a camera has one
    /// layout and nothing to place, so it has neither a Scene nor a Camera panel.
    static func groups(hasCamera: Bool) -> [[StudioInspectorPanel]] {
        let look: [StudioInspectorPanel] = hasCamera
            ? [.scene, .background, .screen, .pointer, .camera]
            : [.background, .screen, .pointer]
        return [look, [.zoom, .annotate, .cut, .speed, .captions], [.audio, .project]]
    }

    static func available(hasCamera: Bool) -> [StudioInspectorPanel] {
        groups(hasCamera: hasCamera).flatMap { $0 }
    }

    /// The panel a project opens on.
    static func initial(hasCamera: Bool) -> StudioInspectorPanel {
        hasCamera ? .scene : .background
    }

    /// The panel to show when `panel` is asked for: itself, or its nearest neighbor when the
    /// recording has no camera.
    static func resolved(_ panel: StudioInspectorPanel, hasCamera: Bool) -> StudioInspectorPanel {
        guard !hasCamera else { return panel }
        switch panel {
        case .scene: return .background
        case .camera: return .screen
        default: return panel
        }
    }
}

/// The lanes of the timeline that can come and go. The trim bar under them always shows. A lane
/// shows only when it has something on it; the buttons, the keys, and the inspector add the
/// first zoom, cut, speed change, or annotation without one. The same on Windows
/// (`StudioTimelineLanes.cs`).
enum StudioTimelineLane: CaseIterable {
    case scene
    case zoom
    case cut
    case speed
    case annotate
    case silence

    /// Whether the lane shows. The scene lane needs a camera and more than one scene: one scene
    /// has nothing to choose between, and its panel still edits it.
    func isShown(in project: StudioProject) -> Bool {
        switch self {
        case .scene:
            return project.sources.camera != nil && StudioLayoutResolver.normalizeScenes(project.scenes).count > 1
        case .zoom:
            return !project.zooms.isEmpty
        case .cut:
            return !project.edits.cuts.isEmpty
        case .speed:
            return !project.edits.speed.isEmpty
        case .annotate:
            return !project.overlays.annotations.isEmpty
        case .silence:
            return !project.audio.silences.isEmpty
        }
    }

    /// The lanes a project shows, from the top down.
    static func shown(in project: StudioProject) -> [StudioTimelineLane] {
        allCases.filter { $0.isShown(in: project) }
    }

    static let visibleRows = 3
    static let rowHeight: CGFloat = 30
    static let trimHeight: CGFloat = 36

    static func viewportHeight(rows: Int) -> CGFloat { CGFloat(min(visibleRows, rows)) * rowHeight }

    var label: (title: String, symbol: String) {
        switch self {
        case .scene: return ("Scenes", StudioSymbol.showScene)
        case .zoom: return ("Zooms", StudioSymbol.addZoom)
        case .cut: return ("Cuts", StudioSymbol.addCut)
        case .speed: return ("Speed changes", StudioSymbol.addSpeed)
        case .annotate: return ("Annotations", StudioInspectorPanel.annotate.symbolName)
        case .silence: return ("Original audio silences", StudioSymbol.addSilence)
        }
    }

    var height: CGFloat {
        switch self {
        case .scene: return 24
        case .zoom: return 26
        case .cut, .speed, .annotate, .silence: return 22
        }
    }

    /// Only the active clip's lanes are drawn. Reserve the tallest actual stack, not the
    /// union of all lane types, so changing clips doesn't resize the preview or waste space.
    static func minimumStackHeight(in manifest: StudioProject, narrationRows: Int = 0) -> CGFloat? {
        guard let clips = manifest.timeline?.clips, clips.count > 1, let sources = manifest.mediaSources else { return nil }
        let sourcesByID = Dictionary(uniqueKeysWithValues: sources.map { ($0.id, $0) })
        var rows = narrationRows
        for clip in clips {
            if rows >= visibleRows { break }
            guard let source = sourcesByID[clip.sourceId] else { continue }
            let local = clip.resolvedProject(in: manifest, source: source)
            rows = max(rows, narrationRows + shown(in: local).count)
        }
        return trimHeight + viewportHeight(rows: rows)
    }
}

/// The SF Symbols on the editor's buttons, by what the button does. A button that adds what a
/// panel edits has that panel's symbol, so the rail, the timeline's buttons, and the panel's own
/// button show one picture for one thing.
enum StudioSymbol {
    static let splitScene = "square.split.2x1"
    static let addZoom = StudioInspectorPanel.zoom.symbolName
    static let addCut = StudioInspectorPanel.cut.symbolName
    static let addSpeed = StudioInspectorPanel.speed.symbolName
    static let addNarration = "mic"
    static let addMusic = "music.note"
    static let addSilence = "speaker.slash"
    static let addArrow = "arrow.up.right"
    static let addCallout = "text.bubble"
    static let addText = "textformat"
    static let addRectangle = "rectangle"
    static let addEllipse = "oval"
    static let addRedaction = "eye.slash"
    static let addEmoji = "face.smiling"
    static let addMagnify = "magnifyingglass"
    static let addSpotlight = "flashlight.on.fill"
    static let bringForward = "arrow.up"
    static let sendBack = "arrow.down"
    /// The same mark a suggested zoom has on its block.
    static let suggestZooms = "sparkles"
    static let removeSuggestions = "xmark.circle"
    static let delete = "trash"
    /// A line with an arrow up to it: where the video starts, and where it ends.
    static let trimStart = "arrow.left.to.line"
    static let trimEnd = "arrow.right.to.line"
    static let resetCrop = "arrow.counterclockwise"
    static let showScene = StudioInspectorPanel.scene.symbolName
    /// The header's Styles menu. It is not a panel of the rail.
    static let styles = "paintpalette"
    static let saveRecording = "square.and.arrow.down"
    static let generateCaptions = "waveform"
    static let noSpeech = "waveform.slash"
    static let importCaptions = "square.and.arrow.down"
    static let exportCaptions = "square.and.arrow.up"
    static let splitCaption = "scissors"
    static let mergeCaption = "arrow.triangle.merge"
    static let captionProblem = "exclamationmark.triangle.fill"
    static let autoFixCaptions = "wand.and.stars"
    static let nextCaptionProblem = "arrow.down.circle"
    static let searchCaptions = "magnifyingglass"

    /// Every symbol the editor names, the rail's included.
    static var all: [String] {
        StudioInspectorPanel.allCases.map(\.symbolName) + [
            splitScene, addZoom, addCut, addSpeed, addArrow, addCallout, addText, addRectangle, addEllipse, addRedaction, addEmoji, addMagnify, addSpotlight, bringForward, sendBack, suggestZooms, removeSuggestions, delete,
            trimStart, trimEnd, resetCrop, showScene, styles, saveRecording, addNarration, addMusic, addSilence,
            generateCaptions, noSpeech, importCaptions, exportCaptions, splitCaption, mergeCaption,
            captionProblem, autoFixCaptions, nextCaptionProblem, searchCaptions,
        ]
    }
}
