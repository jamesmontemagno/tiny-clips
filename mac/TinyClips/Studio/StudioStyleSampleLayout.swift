import Foundation

/// Where everything in a style's sample goes. Every number comes from the code that lays out a real
/// video: the layout resolver for the canvas, screen and camera, the annotation geometry for the
/// marks, and the click highlight and caption rules. The view only fills and strokes what is here.
struct StudioStyleSampleLayout: Equatable {
    struct Mark: Equatable {
        var resolved: StudioResolvedAnnotation
        /// The box of a callout or a text, once its text is measured.
        var box: StudioAnnotationBox?
    }

    struct Caption: Equatable {
        var style: StudioCaptionStyle
        /// Distance from the top of the canvas to the top of the text.
        var top: Double
        var position: StudioCaptionPosition
        var appearance: StudioCaptionAppearance
    }

    /// The screen of the throwaway project, which is what the sample's window pretends to be.
    static let screenWidth = 1920
    static let screenHeight = 1080
    static let sampleDuration = 10.0
    static let sampleTime = 1.0
    static let calloutText = "Click here"
    static let textText = "Step 1"
    static let captionText = "A caption looks like this"

    var style: StudioStyle
    var canvas: StudioRect
    var frame: StudioResolvedFrame
    var arrow: Mark?
    var line: Mark?
    var pointer: Mark?
    var callout: Mark?
    var text: Mark?
    var shape: Mark?
    var clickEffect: StudioRenderClickEffect?
    var caption: Caption

    var screen: StudioResolvedScreen? { frame.screen }
    var camera: StudioResolvedCamera? { frame.camera }
    var size: CGSize { CGSize(width: canvas.width, height: canvas.height) }

    init(style: StudioStyle) {
        let style = style.normalized()
        let project = Self.project(for: style)
        let canvas = StudioCanvasMath.naturalCanvas(project: project)
        let frame = StudioLayoutResolver.resolve(
            project: project,
            time: Self.sampleTime,
            canvasWidth: canvas.width,
            canvasHeight: canvas.height
        )
        self.style = style
        self.canvas = canvas
        self.frame = frame

        let marks = project.overlays.annotations
        func mark(_ index: Int) -> Mark? {
            guard let resolved = StudioAnnotationGeometry.resolve(
                marks[index], index: index, frame: frame, time: Self.sampleTime,
                canvasWidth: canvas.width, canvasHeight: canvas.height
            ) else { return nil }
            let isBox = resolved.kind == StudioAnnotationKind.callout || resolved.kind == StudioAnnotationKind.text
            let box = isBox
                ? StudioCompositor.annotationBoxLayout(resolved, canvasWidth: canvas.width, canvasHeight: canvas.height)
                : nil
            return Mark(resolved: resolved, box: box)
        }
        arrow = mark(0)
        callout = mark(1)
        text = mark(2)
        shape = mark(3)
        line = mark(4)
        pointer = mark(5)
        if let screen = frame.screen {
            let clicks = project.overlays.clicks
            clickEffect = StudioRenderGeometry.clickEffect(
                for: StudioClickEvent(t: 0, x: Self.clickX, y: Self.clickY),
                at: clicks.duration * Self.clickProgress,
                screen: screen,
                overlay: clicks,
                screenSourceWidth: Self.screenWidth
            )
        }

        let captionStyle = StudioCaptionStyle(overlay: project.overlays.captions, canvasWidth: canvas.width, canvasHeight: canvas.height)
        caption = Caption(
            style: captionStyle,
            top: captionStyle.topOfText(position: style.captions.position, textHeight: captionStyle.textHeight, canvasHeight: canvas.height),
            position: style.captions.position,
            appearance: style.captions.appearance
        )
    }

    /// Where the click highlight is, in the screen's own 0 to 1 space, and how far into its life it is drawn.
    static let clickX = 0.34
    static let clickY = 0.62
    static let clickProgress = 0.35

    /// A project with no media: a 1920 by 1080 screen and a camera, the style's look, and six
    /// marks. Marks start from the style's colors the way a new mark does.
    static func project(for style: StudioStyle) -> StudioProject {
        let style = style.normalized()
        var project = StudioProject(
            id: "style-sample",
            sources: StudioSources(
                screen: StudioScreenSource(width: screenWidth, height: screenHeight, duration: sampleDuration),
                camera: StudioCameraSource(width: 1280, height: 720, duration: sampleDuration)
            )
        )
        project.canvas = StudioCanvas(
            aspect: style.canvas.aspect,
            padding: style.canvas.padding,
            background: StudioBackground(
                style: style.canvas.background.style,
                preset: nil,
                primary: style.canvas.background.primary,
                secondary: style.canvas.background.secondary,
                gradientDirectionDegrees: style.canvas.background.gradientDirectionDegrees
            ),
            markDefaults: style.canvas.markDefaults
        )
        project.screen = StudioScreenStyle(cornerRadius: style.screen.cornerRadius, shadow: style.screen.shadow)
        project.camera = StudioCameraStyle(
            shape: style.camera.shape,
            cornerRadius: style.camera.cornerRadius,
            mirror: style.camera.mirror,
            borderWidth: style.camera.borderWidth,
            borderColor: style.camera.borderColor,
            shadow: style.camera.shadow,
            cutout: style.camera.cutout
        )
        project.overlays.clicks.color = style.clicks.color
        project.overlays.clicks.size = style.clicks.size
        project.overlays.clicks.strokeWidth = style.clicks.strokeWidth
        project.overlays.clicks.opacity = style.clicks.opacity
        project.overlays.clicks.duration = style.clicks.duration
        project.overlays.clicks.style = style.clicks.style
        project.overlays.captions = StudioCaptionOverlay(
            enabled: true,
            size: style.captions.size,
            position: style.captions.position,
            appearance: style.captions.appearance
        )

        var arrow = StudioAnnotation(kind: StudioAnnotationKind.arrow, end: sampleDuration, x: 0.82, y: 0.3, offsetX: -0.12, offsetY: 0.1, style: .red)
        var callout = StudioAnnotation(kind: StudioAnnotationKind.callout, end: sampleDuration, x: 0.3, y: 0.55, offsetX: 0.12, offsetY: -0.1,
                                       text: calloutText, style: .dark)
        var text = StudioAnnotation(kind: StudioAnnotationKind.text, end: sampleDuration, x: 0.3, y: 0.82, text: textText, style: .white)
        text.attach = .frame
        var shape = StudioAnnotation(kind: StudioAnnotationKind.rectangle, end: sampleDuration, x: 0.62, y: 0.6, style: .red)
        shape.width = 0.22
        shape.height = 0.14
        var line = StudioAnnotation(kind: StudioAnnotationKind.line, end: sampleDuration, x: 0.1, y: 0.2, offsetX: 0.22, offsetY: -0.04, style: .red)
        var pointer = StudioAnnotation(kind: StudioAnnotationKind.pointer, end: sampleDuration, x: 0.86, y: 0.52, style: .red, shadow: true)
        arrow.applyMarkDefaults(style.canvas.markDefaults)
        callout.applyMarkDefaults(style.canvas.markDefaults)
        text.applyMarkDefaults(style.canvas.markDefaults)
        shape.applyMarkDefaults(style.canvas.markDefaults)
        line.applyMarkDefaults(style.canvas.markDefaults)
        pointer.applyMarkDefaults(style.canvas.markDefaults)
        project.overlays.annotations = [arrow, callout, text, shape, line, pointer]
        // A still sample shows each mark whole, not part way through a default fade.
        for index in project.overlays.annotations.indices {
            project.overlays.annotations[index].fadeIn = 0
            project.overlays.annotations[index].fadeOut = 0
        }
        return project
    }
}
