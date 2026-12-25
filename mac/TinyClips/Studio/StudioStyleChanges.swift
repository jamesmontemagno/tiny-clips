import Foundation

/// What Apply would do with a style, worked out from the numbers alone so the flyout can show it
/// without touching the project.
enum StudioStyleChanges {
    /// Whether the project has several clips. Ask the manifest, not `editor.project`: that is the
    /// selected clip's projection and never has a timeline.
    static func isMultiClip(_ manifest: StudioProject) -> Bool {
        (manifest.timeline?.clips.count ?? 0) > 1
    }

    enum State: Equatable {
        case willChange
        case alreadyMatches
        case skippedImage
    }

    struct Row: Equatable, Identifiable {
        var section: StudioStyleSection
        var state: State
        var id: StudioStyleSection { section }
        var isSelectable: Bool { state == .willChange }
    }

    /// One row per section, in the order of `StudioStyleSection.allCases`.
    static func rows(current: StudioStyle, style: StudioStyle, hasImageBackground: Bool) -> [Row] {
        let current = current.normalized()
        let style = style.normalized()
        return StudioStyleSection.allCases.map { section in
            if section == .background, hasImageBackground {
                return Row(section: section, state: .skippedImage)
            }
            return Row(section: section, state: matches(section, current, style) ? .alreadyMatches : .willChange)
        }
    }

    static func matches(_ section: StudioStyleSection, _ a: StudioStyle, _ b: StudioStyle) -> Bool {
        switch section {
        case .background: a.canvas.background == b.canvas.background
        case .frame: a.canvas.aspect == b.canvas.aspect && a.canvas.padding == b.canvas.padding
        case .screen: a.screen == b.screen
        case .camera: a.camera == b.camera
        case .marks: a.canvas.markDefaults == b.canvas.markDefaults
        case .clicks: a.clicks == b.clicks
        case .pointer: a.pointer == b.pointer
        case .captions: a.captions == b.captions
        }
    }

    /// The sections switched on to begin with: the usual ones, when they would change something.
    static func defaultSelection(_ rows: [Row]) -> Set<StudioStyleSection> {
        Set(rows.filter { $0.isSelectable && StudioStyleSection.defaultSections.contains($0.section) }.map(\.section))
    }

    /// Whether applying `style` the usual way would change nothing. The Frame is not compared:
    /// a plain apply leaves it, and an image background is skipped.
    static func matchesByDefault(current: StudioStyle, style: StudioStyle, hasImageBackground: Bool) -> Bool {
        defaultSelection(rows(current: current, style: style, hasImageBackground: hasImageBackground)).isEmpty
    }

    /// The saved style a project's look stands for, for the Styles button.
    struct Status: Equatable {
        /// The style, or nil when the look is none of the saved styles.
        var style: StudioSavedStyle?
        /// Whether the look has moved away from `style` since it was chosen.
        var isModified: Bool
    }

    /// The style the user applied or saved last (`chosenID`) while it is still in `styles`, with
    /// whether the look has since moved away from it. Without one, the first saved style the look
    /// matches, never modified. Else none.
    static func status(current: StudioStyle, styles: [StudioSavedStyle], chosenID: UUID?,
                       hasImageBackground: Bool) -> Status {
        if let chosenID, let chosen = styles.first(where: { $0.id == chosenID }) {
            return Status(style: chosen,
                          isModified: !matchesByDefault(current: current, style: chosen.style,
                                                        hasImageBackground: hasImageBackground))
        }
        let match = styles.first {
            matchesByDefault(current: current, style: $0.style, hasImageBackground: hasImageBackground)
        }
        return Status(style: match, isModified: false)
    }

    static func title(_ section: StudioStyleSection) -> String {
        switch section {
        case .background: "Background"
        case .frame: "Frame"
        case .screen: "Screen card"
        case .camera: "Camera"
        case .marks: "New marks"
        case .clicks: "Click highlights"
        case .pointer: "Pointer"
        case .captions: "Captions"
        }
    }

    static func detail(_ section: StudioStyleSection) -> String {
        switch section {
        case .background: "Backdrop type, colors and direction"
        case .frame: "Aspect and padding. This changes the shape of the picture."
        case .screen: "Corner radius and shadow"
        case .camera: "Shape, corners, mirror, border, shadow and cutout"
        case .marks: "Colors for marks you add from now on, the shape a new callout starts with, and how new marks fade in and out. Marks already placed stay as they are."
        case .clicks: "Style, color, size, stroke, opacity and duration"
        case .pointer: "Size, smoothing, hide when idle and bounce on click. Whether the pointer is shown stays as it is."
        case .captions: "Size, position and appearance"
        }
    }

    static func stateText(_ state: State) -> String {
        switch state {
        case .willChange: "Will change"
        case .alreadyMatches: "Already matches"
        case .skippedImage: "Skipped: this project uses an image"
        }
    }

    static func summary(of report: StudioStyleApplyReport) -> String {
        var parts: [String] = []
        if !report.applied.isEmpty {
            parts.append("Applied: " + report.applied.map(title).joined(separator: ", ") + ".")
        }
        for skipped in report.skipped {
            switch skipped.reason {
            case .image: parts.append("Skipped \(title(skipped.section).lowercased()): this project uses an image.")
            }
        }
        return parts.isEmpty ? "Nothing to apply." : parts.joined(separator: " ")
    }
}

/// What the user is editing in the Studio style editor. Nothing here is saved until Save style.
struct StudioStyleDraft: Equatable {
    var id: UUID?
    var name: String
    var description: String
    var style: StudioStyle

    init(name: String = "", description: String = "", style: StudioStyle = .builtIn) {
        self.id = nil
        self.name = name
        self.description = description
        self.style = style
    }

    init(saved: StudioSavedStyle) {
        id = saved.id
        name = saved.name
        description = saved.description ?? ""
        style = saved.style
    }

    /// The style as it will be written: every value in its range and every color as `#RRGGBB`.
    var resolvedStyle: StudioStyle { style.normalized() }

    var trimmedName: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }

    var resolvedDescription: String? {
        let text = description.trimmingCharacters(in: .whitespacesAndNewlines)
        return text.isEmpty ? nil : text
    }

    var canSave: Bool { !trimmedName.isEmpty }
}

enum StudioStyleReportText {
    static func text(_ key: StudioStyleFromScreenshot.Key) -> String {
        switch key {
        case .background: "Background colors"
        case .aspect: "Aspect"
        case .arrow: "Arrow color"
        case .line: "Line color"
        case .pointer: "Pointer color and opacity"
        case .shape: "Shape colors"
        case .callout: "Callout colors"
        case .text: "Text colors"
        case .padding: "Padding, scaled to a video frame"
        case .corners: "Corner radius, scaled to a video frame"
        case .shadow: "Shadow strength"
        case .backgroundNone: "The screenshot style has no backdrop, so the video backdrop is black"
        case .backgroundKeep: "The screenshot style keeps the screenshot's own backdrop, so the video starts from the built-in one"
        case .backgroundTranslucent: "A see-through backdrop becomes a solid one"
        case .calloutNoBox: "This style's callouts have no box, so callout colors stay as they are"
        case .textNoBox: "This style's text has no box, so box colors stay as they are"
        case .strokeWidths: "Stroke widths"
        case .outlines: "Outlines"
        case .fonts: "Fonts"
        case .counters: "Step counters"
        case .pointers: "Pointer shapes, outlines and shadows"
        case .pens: "Pens and highlighters"
        case .lens: "Magnifier lenses"
        case .emoji: "Emoji"
        case .redaction: "Redaction"
        }
    }
}
