import Foundation

// MARK: - Sections and report

/// The parts of a style that Apply can write (docs/studio-style-format.md).
enum StudioStyleSection: String, CaseIterable, Sendable {
    case background
    case frame
    case screen
    case camera
    case marks
    case clicks
    case pointer
    case captions

    /// Every section: a new project takes the whole style.
    static let allSections = Set(allCases)

    /// What Apply writes without a choice: everything but the frame, which changes the shape of the picture.
    static let defaultSections: Set<StudioStyleSection> = allSections.subtracting([.frame])
}

enum StudioStyleSkipReason: String, Sendable {
    /// The project's background is an image, which a style never replaces.
    case image
}

struct StudioStyleSkippedSection: Equatable, Sendable {
    var section: StudioStyleSection
    var reason: StudioStyleSkipReason
}

/// What an Apply did, both lists in the order of `StudioStyleSection.allCases`.
struct StudioStyleApplyReport: Equatable, Sendable {
    var applied: [StudioStyleSection] = []
    var skipped: [StudioStyleSkippedSection] = []
}

// MARK: - Style

/// The look of a project without anything that belongs to one recording: no canvas size, crops,
/// background image or preset, and no on/off switches (docs/studio-style-format.md).
struct StudioStyle: Equatable, Sendable {
    var canvas = Canvas()
    var screen = Screen()
    var camera = Camera()
    var clicks = Clicks()
    var pointer = Pointer()
    var captions = Captions()

    struct Canvas: Equatable, Sendable {
        var aspect = StudioCanvas().aspect
        var padding = StudioCanvas().padding
        var background = Background()
        var markDefaults = StudioMarkDefaults()
    }

    /// Never `image`: a style can't carry a file from a project folder.
    struct Background: Equatable, Sendable {
        var style = StudioBackground().style
        var primary = StudioBackground().primary
        var secondary = StudioBackground().secondary
        var gradientDirectionDegrees = StudioBackground().gradientDirectionDegrees
    }

    struct Screen: Equatable, Sendable {
        var cornerRadius = StudioScreenStyle().cornerRadius
        var shadow = StudioScreenStyle().shadow
    }

    struct Camera: Equatable, Sendable {
        var shape = StudioCameraStyle().shape
        var cornerRadius = StudioCameraStyle().cornerRadius
        var mirror = StudioCameraStyle().mirror
        var borderWidth = StudioCameraStyle().borderWidth
        var borderColor = StudioCameraStyle().borderColor
        var shadow = StudioCameraStyle().shadow
        var cutout = StudioCameraStyle().cutout
    }

    struct Clicks: Equatable, Sendable {
        var color = StudioClickOverlay().color
        var size = StudioClickOverlay().size
        var strokeWidth = StudioClickOverlay().strokeWidth
        var opacity = StudioClickOverlay().opacity
        var duration = StudioClickOverlay().duration
        var style = StudioClickOverlay().style
    }

    /// The pointer Studio draws (`overlays.cursor`) without its on/off switch.
    struct Pointer: Equatable, Sendable {
        var size = StudioCursorOverlay().size
        var smoothing = StudioCursorOverlay().smoothing
        var hideWhenIdle = StudioCursorOverlay().hideWhenIdle
        var idleDelay = StudioCursorOverlay().idleDelay
        var clickBounce = StudioCursorOverlay().clickBounce
        var clickBounceStyle = StudioCursorOverlay().clickBounceStyle
        var clickBounceAmount = StudioCursorOverlay().clickBounceAmount
    }

    struct Captions: Equatable, Sendable {
        var size = StudioCaptionOverlay().size
        var position = StudioCaptionOverlay().position
        var appearance = StudioCaptionOverlay().appearance
    }

    /// What a project has without any style applied.
    static let builtIn = StudioStyle()

    static let maxPadding = 0.4
    static let maxScreenCornerRadius = 0.2
    static let maxCameraCornerRadius = 0.5
    static let maxCameraBorderWidth = 0.02
    static let clickSizeRange = 10.0...200.0
    static let clickStrokeWidthRange = 1.0...12.0
    static let clickOpacityRange = 0.1...1.0
    static let clickDurationRange = 0.1...2.0

    /// `#RRGGBB` in uppercase from `#RRGGBB` or `#RRGGBBAA` in either case; an alpha is dropped.
    /// Nil for anything else.
    static func normalizedColor(_ value: String) -> String? {
        let text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard text.hasPrefix("#"), text.utf8.count == 7 || text.utf8.count == 9,
              text.dropFirst().allSatisfy({ $0.isASCII && $0.isHexDigit }) else { return nil }
        return String(text.prefix(7)).uppercased()
    }

    /// The same style with every value inside its documented range and every color as `#RRGGBB`.
    /// An unusable color takes the built-in one, and an image background becomes `solid`, or
    /// `gradient` when it has a second color.
    func normalized() -> StudioStyle {
        let defaults = StudioStyle()
        var result = self
        result.canvas.padding = Self.clamped(canvas.padding, 0, Self.maxPadding, defaults.canvas.padding)
        var background = canvas.background
        background.primary = Self.normalizedColor(background.primary) ?? defaults.canvas.background.primary
        background.secondary = background.secondary.map { Self.normalizedColor($0) ?? defaults.canvas.background.secondary ?? background.primary }
        background.gradientDirectionDegrees = Self.clamped(background.gradientDirectionDegrees, 0, 360, defaults.canvas.background.gradientDirectionDegrees)
        if background.style == .image {
            background.style = background.secondary == nil ? .solid : .gradient
        }
        result.canvas.background = background
        result.canvas.markDefaults = StudioMarkDefaults(
            arrow: canvas.markDefaults.arrow.styleOnly,
            line: canvas.markDefaults.line.styleOnly,
            pointer: canvas.markDefaults.pointer.styleOnly,
            shape: canvas.markDefaults.shape.styleOnly,
            callout: canvas.markDefaults.callout.styleOnly,
            text: canvas.markDefaults.text.styleOnly,
            fadeIn: canvas.markDefaults.fadeIn,
            fadeOut: canvas.markDefaults.fadeOut
        )
        result.screen.cornerRadius = Self.clamped(screen.cornerRadius, 0, Self.maxScreenCornerRadius, defaults.screen.cornerRadius)
        result.screen.shadow = Self.clamped(screen.shadow, 0, 1, defaults.screen.shadow)
        result.camera.cornerRadius = Self.clamped(camera.cornerRadius, 0, Self.maxCameraCornerRadius, defaults.camera.cornerRadius)
        result.camera.borderWidth = Self.clamped(camera.borderWidth, 0, Self.maxCameraBorderWidth, defaults.camera.borderWidth)
        result.camera.borderColor = Self.normalizedColor(camera.borderColor) ?? defaults.camera.borderColor
        result.camera.shadow = Self.clamped(camera.shadow, 0, 1, defaults.camera.shadow)
        result.clicks.color = Self.normalizedColor(clicks.color) ?? defaults.clicks.color
        result.clicks.size = Self.clamped(clicks.size, Self.clickSizeRange, defaults.clicks.size)
        result.clicks.strokeWidth = Self.clamped(clicks.strokeWidth, Self.clickStrokeWidthRange, defaults.clicks.strokeWidth)
        result.clicks.opacity = Self.clamped(clicks.opacity, Self.clickOpacityRange, defaults.clicks.opacity)
        result.clicks.duration = Self.clamped(clicks.duration, Self.clickDurationRange, defaults.clicks.duration)
        result.pointer.size = Self.clamped(pointer.size, StudioPointer.smallestSize, StudioPointer.largestSize, defaults.pointer.size)
        result.pointer.smoothing = Self.clamped(pointer.smoothing, 0, 1, defaults.pointer.smoothing)
        result.pointer.idleDelay = Self.clamped(
            pointer.idleDelay, StudioPointer.shortestIdleDelay, StudioPointer.longestIdleDelay, defaults.pointer.idleDelay
        )
        result.pointer.clickBounceAmount = StudioPointer.clampedBounceAmount(pointer.clickBounceAmount)
        return result
    }

    private static func clamped(_ value: Double, _ range: ClosedRange<Double>, _ fallback: Double) -> Double {
        clamped(value, range.lowerBound, range.upperBound, fallback)
    }

    private static func clamped(_ value: Double, _ lower: Double, _ upper: Double, _ fallback: Double) -> Double {
        value.isFinite ? min(max(value, lower), upper) : fallback
    }

    /// The style of a project, for saving it. `captions` is the overlay that is drawn when it is
    /// not the project's own, as with a finished caption track.
    static func snapshot(of project: StudioProject, captions: StudioCaptionOverlay? = nil) -> StudioStyle {
        var style = StudioStyle()
        style.canvas.aspect = project.canvas.aspect
        style.canvas.padding = project.canvas.padding
        let background = project.canvas.background
        style.canvas.background = Background(
            style: background.style,
            primary: background.primary,
            secondary: background.secondary,
            gradientDirectionDegrees: background.gradientDirectionDegrees
        )
        style.canvas.markDefaults = project.canvas.markDefaults
        style.screen = Screen(cornerRadius: project.screen.cornerRadius, shadow: project.screen.shadow)
        let camera = project.camera
        style.camera = Camera(
            shape: camera.shape,
            cornerRadius: camera.cornerRadius,
            mirror: camera.mirror,
            borderWidth: camera.borderWidth,
            borderColor: camera.borderColor,
            shadow: camera.shadow,
            cutout: camera.cutout
        )
        let clicks = project.overlays.clicks
        style.clicks = Clicks(
            color: clicks.color,
            size: clicks.size,
            strokeWidth: clicks.strokeWidth,
            opacity: clicks.opacity,
            duration: clicks.duration,
            style: clicks.style
        )
        let cursor = project.overlays.cursor
        style.pointer = Pointer(
            size: cursor.size,
            smoothing: cursor.smoothing,
            hideWhenIdle: cursor.hideWhenIdle,
            idleDelay: cursor.idleDelay,
            clickBounce: cursor.clickBounce,
            clickBounceStyle: cursor.clickBounceStyle,
            clickBounceAmount: cursor.clickBounceAmount
        )
        let drawn = captions ?? project.overlays.captions
        style.captions = Captions(size: drawn.size, position: drawn.position, appearance: drawn.appearance)
        return style.normalized()
    }

    /// Writes the chosen sections into `project`, and says what it did. Crops, `canvas.size`, the
    /// on/off switches, cues, annotations and everything else outside the style stay as they are.
    @discardableResult
    func apply(
        to project: inout StudioProject,
        sections: Set<StudioStyleSection> = StudioStyleSection.defaultSections
    ) -> StudioStyleApplyReport {
        normalized().applyNormalized(to: &project, sections: sections)
    }

    private func applyNormalized(to project: inout StudioProject, sections: Set<StudioStyleSection>) -> StudioStyleApplyReport {
        var report = StudioStyleApplyReport()
        for section in StudioStyleSection.allCases where sections.contains(section) {
            switch section {
            case .background:
                guard project.canvas.background.style != .image else {
                    report.skipped.append(StudioStyleSkippedSection(section: .background, reason: .image))
                    continue
                }
                applyBackground(to: &project.canvas.background)
            case .frame:
                project.canvas.aspect = canvas.aspect
                project.canvas.padding = canvas.padding
            case .screen:
                project.screen.cornerRadius = screen.cornerRadius
                project.screen.shadow = screen.shadow
            case .camera:
                project.camera.shape = camera.shape
                project.camera.cornerRadius = camera.cornerRadius
                project.camera.mirror = camera.mirror
                project.camera.borderWidth = camera.borderWidth
                project.camera.borderColor = camera.borderColor
                project.camera.shadow = camera.shadow
                project.camera.cutout = camera.cutout
            case .marks:
                project.canvas.markDefaults = canvas.markDefaults
            case .clicks:
                applyClicks(to: &project.overlays.clicks)
            case .pointer:
                applyPointer(to: &project.overlays.cursor)
            case .captions:
                applyCaptions(to: &project.overlays.captions)
            }
            report.applied.append(section)
        }
        return report
    }

    private func applyBackground(to background: inout StudioBackground) {
        let style = canvas.background
        background.style = style.style
        background.preset = nil
        background.primary = style.primary
        background.secondary = style.secondary
        background.gradientDirectionDegrees = style.gradientDirectionDegrees
    }

    func applyClicks(to overlay: inout StudioClickOverlay) {
        overlay.color = clicks.color
        overlay.size = clicks.size
        overlay.strokeWidth = clicks.strokeWidth
        overlay.opacity = clicks.opacity
        overlay.duration = clicks.duration
        overlay.style = clicks.style
    }

    /// Writes the pointer's look and movement; whether it is drawn stays as it is.
    func applyPointer(to overlay: inout StudioCursorOverlay) {
        overlay.size = pointer.size
        overlay.smoothing = pointer.smoothing
        overlay.hideWhenIdle = pointer.hideWhenIdle
        overlay.idleDelay = pointer.idleDelay
        overlay.clickBounce = pointer.clickBounce
        overlay.clickBounceStyle = pointer.clickBounceStyle
        overlay.clickBounceAmount = pointer.clickBounceAmount
    }

    func applyCaptions(to overlay: inout StudioCaptionOverlay) {
        overlay.size = captions.size
        overlay.position = captions.position
        overlay.appearance = captions.appearance
    }
}

private extension StudioMarkDefaults.Arrow {
    var styleOnly: Self { Self(fill: fill, style: style, strokeGradient: strokeGradient) }
}

private extension StudioMarkDefaults.Pointer {
    var styleOnly: Self { Self(fill: fill, fillOpacity: fillOpacity) }
}

private extension StudioMarkDefaults.Shape {
    var styleOnly: Self { Self(fill: fill, style: style, strokeGradient: strokeGradient, shapeFill: shapeFill, fillGradient: fillGradient, shapeFillOpacity: shapeFillOpacity) }
}

private extension StudioMarkDefaults.Callout {
    var styleOnly: Self { Self(fill: fill, textColor: textColor, calloutShape: calloutShape) }
}

private extension StudioMarkDefaults.Text {
    var styleOnly: Self { Self(fill: fill, textColor: textColor, fillOpacity: fillOpacity) }
}
