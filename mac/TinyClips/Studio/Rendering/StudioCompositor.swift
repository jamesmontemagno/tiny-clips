import AVFoundation
import CoreGraphics
import CoreImage
import CoreText
import Foundation
import ImageIO
import Vision

// MARK: - Video Composition Instruction

/// Where a video annotation's picture plays in the composition, in project time (section 6.10).
struct StudioOverlayVideoTrack: Sendable {
    /// Drawn only for the annotation it was placed for, so a stale build never shows it in another.
    let annotationID: String
    let trackID: CMPersistentTrackID
    let transform: CGAffineTransform
    let range: CMTimeRange
}

/// A screen card or a camera as drawn, in top-left canvas pixels, which a spotlight that leaves
/// the background alone tints (section 6.10).
struct StudioSpotlightRegion {
    var rect: StudioRect
    var radius: Double
    var shape: StudioCameraShape
}

/// One independently styled source piece. Its clock does not restart when a join
/// or a piece boundary in the other clip divides the AVFoundation instruction.
struct StudioVideoLayer: Sendable {
    let timeRange: CMTimeRange
    let screenTrackID: CMPersistentTrackID
    let cameraTrackID: CMPersistentTrackID?
    let renderState: StudioRenderState
    let screenTransform: CGAffineTransform
    var piece: StudioTimePiece?
    var clipOutputStart: Double = 0
    var clipIndex: Int = 0
    /// The video annotations playing in this piece, by their index in the clip's annotations.
    var overlayTracks: [Int: StudioOverlayVideoTrack] = [:]

    var trackIDs: [CMPersistentTrackID] {
        [screenTrackID, cameraTrackID].compactMap { $0 } + Set(overlayTracks.values.map(\.trackID)).sorted()
    }

    func position(at time: CMTime, map: StudioTimeMap) -> (source: Double, clipOutput: Double) {
        let elapsed = (time - timeRange.start).seconds
        if let piece {
            // The same CMTime endpoints that selected the decoded media select its overlays.
            // At a cut, don't turn a rounded tick back into the end of the previous piece.
            let progress = min(1, max(0, elapsed / timeRange.duration.seconds))
            return (piece.start + (piece.end - piece.start) * progress,
                    clipOutputStart + piece.outputDuration * progress)
        }
        return (map.outputToSource(elapsed), elapsed)
    }

    /// The composition's clock is rounded to ticks, so a frame's source time can land a hair
    /// before or after a time in seconds. Annotations are judged a moment into the frame, so one
    /// that starts or ends on a frame boundary starts or ends there, not a frame later or sooner.
    static let annotationClockMargin = CMTime(value: 1, timescale: 10_000)

    /// The source time the frame at `time` draws annotations at.
    func annotationTime(at time: CMTime, map: StudioTimeMap) -> Double {
        position(at: time + Self.annotationClockMargin, map: map).source
    }
}

/// Every property is set once. `NSValue`, required by AVFoundation, is not marked `Sendable`.
final class StudioVideoCompositionInstruction: NSObject, AVVideoCompositionInstructionProtocol, @unchecked Sendable {
    enum Effect {
        case none
        case fadeThrough(white: Bool, range: CMTimeRange)
        case dissolve(to: StudioVideoLayer, range: CMTimeRange)
    }

    let timeRange: CMTimeRange
    let enablePostProcessing = false
    // Sparse screen recordings still need new frames for overlays, zooms and transitions.
    let containsTweening = true
    let requiredSourceTrackIDs: [NSValue]?
    let passthroughTrackID = kCMPersistentTrackID_Invalid
    let primary: StudioVideoLayer
    let effect: Effect
    let renderSize: CGSize
    let projectDirectory: URL
    let timelineState: StudioRenderState?

    init(timeRange: CMTimeRange, primary: StudioVideoLayer, effect: Effect = .none,
         renderSize: CGSize, projectDirectory: URL, timelineState: StudioRenderState? = nil) {
        self.timeRange = timeRange
        self.primary = primary
        self.effect = effect
        self.renderSize = renderSize
        self.projectDirectory = projectDirectory
        self.timelineState = timelineState
        var ids = primary.trackIDs
        if case let .dissolve(incoming, _) = effect { ids += incoming.trackIDs }
        requiredSourceTrackIDs = ids.map { NSNumber(value: $0) }
        super.init()
    }
}

// MARK: - Image Cache

/// Small least-recently-used caches for the images the compositor draws with Core Graphics.
///
/// They are shared rather than owned by a compositor because AVFoundation can create a new
/// compositor whenever a player item gets a new video composition, which happens on every edit
/// made while paused.
private final class StudioCompositorImageCache: @unchecked Sendable {
    enum Kind: Hashable {
        case mask
        case shadow
        case border
        case background
        case branding
        case annotation
        case overlay
        case caption
        case pointer
    }

    static let shared = StudioCompositorImageCache()

    private struct Bucket {
        var values: [String: CIImage] = [:]
        var order: [String] = []
        let capacity: Int
    }

    private static let textSizeCapacity = 32

    private let lock = NSLock()
    private var textSizes: [String: CGSize] = [:]
    private var buckets: [Kind: Bucket] = [
        .mask: Bucket(capacity: 6),
        .shadow: Bucket(capacity: 6),
        .border: Bucket(capacity: 6),
        .background: Bucket(capacity: 2),
        .branding: Bucket(capacity: 2),
        .annotation: Bucket(capacity: 16),
        .overlay: Bucket(capacity: 6),
        .caption: Bucket(capacity: 3),
        .pointer: Bucket(capacity: 16),
    ]

    /// The measured size of an annotation's text. Shaping text is far slower than drawing it, and
    /// the size stays the same for as long as the annotation shows. `measure` runs outside the
    /// lock, as `make` does below.
    func textSize(for key: String, measure: () -> CGSize) -> CGSize {
        lock.lock()
        if let cached = textSizes[key] {
            lock.unlock()
            return cached
        }
        lock.unlock()

        let size = measure()

        lock.lock()
        if textSizes.count >= Self.textSizeCapacity {
            textSizes.removeAll()
        }
        textSizes[key] = size
        lock.unlock()
        return size
    }

    /// Returns the cached image for `key`, or makes, stores, and returns it. `make` runs outside the
    /// lock, so two threads may build the same image once; the result is the same either way.
    func image(for key: String, in kind: Kind, make: () -> CIImage?) -> CIImage? {
        lock.lock()
        if var bucket = buckets[kind], let cached = bucket.values[key] {
            bucket.order.removeAll { $0 == key }
            bucket.order.append(key)
            buckets[kind] = bucket
            lock.unlock()
            return cached
        }
        lock.unlock()

        guard let image = make() else { return nil }

        lock.lock()
        if var bucket = buckets[kind] {
            bucket.values[key] = image
            bucket.order.removeAll { $0 == key }
            bucket.order.append(key)
            while bucket.order.count > bucket.capacity {
                let removed = bucket.order.removeFirst()
                bucket.values.removeValue(forKey: removed)
            }
            buckets[kind] = bucket
        }
        lock.unlock()
        return image
    }
}

// MARK: - Person Segmenter

/// Finds the people in camera frames, for the person cutout (section 6.7 of the project format).
/// One belongs to one compositor. While a video plays or exports its frames come in order, and
/// Vision steadies the edge of a person from one frame to the next. After a seek the first
/// masks can trail the picture a little.
private final class StudioPersonSegmenter: @unchecked Sendable {
    private let lock = NSLock()
    private weak var lastClip: StudioRenderState?
    private var sequence: (handler: VNSequenceRequestHandler, request: VNGeneratePersonSegmentationRequest)?

    /// A mask the size of the frame, with the red channel full where a person is. Vision gives
    /// one number for each point, and Core Image reads such a picture as red alone, so the mask
    /// is for the filters that go by red. Nil when Vision cannot make one.
    func mask(for pixelBuffer: CVPixelBuffer, in clip: StudioRenderState) -> CIImage? {
        lock.lock()
        defer { lock.unlock() }
        if lastClip !== clip {
            let request = VNGeneratePersonSegmentationRequest()
            request.qualityLevel = .balanced
            request.outputPixelFormat = kCVPixelFormatType_OneComponent8
            sequence = (VNSequenceRequestHandler(), request)
            lastClip = clip
        }
        guard let sequence else { return nil }
        do {
            try sequence.handler.perform([sequence.request], on: pixelBuffer)
        } catch {
            return nil
        }
        guard let maskBuffer = sequence.request.results?.first?.pixelBuffer else { return nil }
        let mask = CIImage(cvPixelBuffer: maskBuffer)
        let width = CGFloat(CVPixelBufferGetWidth(pixelBuffer))
        let height = CGFloat(CVPixelBufferGetHeight(pixelBuffer))
        guard mask.extent.width > 0, mask.extent.height > 0, width > 0, height > 0 else { return nil }
        // The mask is smaller than the frame. Scaled up, it lies on the frame point for point.
        return mask.transformed(by: CGAffineTransform(
            scaleX: width / mask.extent.width,
            y: height / mask.extent.height
        ))
    }
}

// MARK: - Compositor

final class StudioCompositor: NSObject, AVVideoCompositing {
    // Color management is off so screen pixels pass through unchanged, and so gradients and
    // blending work on encoded values the way the Windows renderer and the screenshot editor do.
    private static let sharedContext = CIContext(options: [
        .workingColorSpace: NSNull(),
        .outputColorSpace: NSNull(),
    ])
    private static let backgroundImageMaxPixelSize = 3840

    private let lock = NSLock()
    private var renderContext: AVVideoCompositionRenderContext?
    private let personSegmenters = [StudioPersonSegmenter(), StudioPersonSegmenter()]

    var sourcePixelBufferAttributes: [String: any Sendable]? {
        [
            kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA),
        ]
    }

    var requiredPixelBufferAttributesForRenderContext: [String: any Sendable] {
        [
            kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA),
        ]
    }

    func renderContextChanged(_ newRenderContext: AVVideoCompositionRenderContext) {
        lock.lock()
        renderContext = newRenderContext
        lock.unlock()
    }

    func startRequest(_ request: AVAsynchronousVideoCompositionRequest) {
        guard let instruction = request.videoCompositionInstruction as? StudioVideoCompositionInstruction else {
            request.finish(with: StudioCompositionBuilder.Error.unsupportedInstruction)
            return
        }

        lock.lock()
        let currentRenderContext = renderContext
        lock.unlock()

        guard let outputBuffer = currentRenderContext?.newPixelBuffer() else {
            request.finish(with: StudioCompositionBuilder.Error.outputBufferUnavailable)
            return
        }

        do {
            try render(request, instruction: instruction, to: outputBuffer)
            request.finish(withComposedVideoFrame: outputBuffer)
        } catch {
            request.finish(with: error)
        }
    }

    private func render(_ request: AVAsynchronousVideoCompositionRequest, instruction: StudioVideoCompositionInstruction,
                        to outputBuffer: CVPixelBuffer) throws {
        let extent = CGRect(origin: .zero, size: instruction.renderSize)
        var usesLens = false
        // Take the track choice once, even if a preview edit arrives between the two layers.
        let finished = instruction.timelineState?.finishedCaptions
        var output = try clipImage(for: instruction.primary, instruction: instruction, request: request,
                                   drawClipCaptions: finished == nil, usesLens: &usesLens)
        func progress(in range: CMTimeRange) -> Double {
            min(1, max(0, (request.compositionTime - range.start).seconds / range.duration.seconds))
        }
        switch instruction.effect {
        case .none: break
        case let .fadeThrough(white, range):
            let shade: CGFloat = white ? 1 : 0
            let opacity = 1 - abs(2 * progress(in: range) - 1)
            let color = CIColor(red: shade, green: shade, blue: shade, alpha: opacity)
            output = CIImage(color: color).cropped(to: extent).composited(over: output)
        case let .dissolve(incoming, range):
            let image = try clipImage(for: incoming, instruction: instruction, request: request,
                                      drawClipCaptions: finished == nil, usesLens: &usesLens)
            output = faded(image, opacity: progress(in: range)).composited(over: output)
        }
        if let finished,
           let index = StudioCaptionResolver.index(in: finished.cues, at: request.compositionTime.seconds),
           let caption = captionLayer(finished.cues[index].text, overlay: finished.overlay,
                                      language: finished.language, renderSize: instruction.renderSize) {
            output = caption.composited(over: output)
        }
        if usesLens {
            // Core Image evaluates processors lazily. Propagate a GPU failure to preview/export.
            let destination = CIRenderDestination(pixelBuffer: outputBuffer)
            destination.colorSpace = nil
            _ = try Self.sharedContext.startTask(toRender: output.cropped(to: extent), to: destination).waitUntilCompleted()
        } else {
            Self.sharedContext.render(output.cropped(to: extent), to: outputBuffer, bounds: extent, colorSpace: nil)
        }
    }

    /// Compose each clip, including its redactions and captions, before blending pictures.
    private func clipImage(for video: StudioVideoLayer, instruction: StudioVideoCompositionInstruction,
                           request: AVAsynchronousVideoCompositionRequest, drawClipCaptions: Bool, usesLens: inout Bool) throws -> CIImage {
        let renderSize = instruction.renderSize
        let snapshot = video.renderState.read()
        let (sourceTime, localTime) = video.position(at: request.compositionTime, map: snapshot.timeMap)
        let frame = StudioLayoutResolver.resolve(
            project: snapshot.project,
            time: sourceTime,
            canvasWidth: Double(renderSize.width),
            canvasHeight: Double(renderSize.height),
            events: snapshot.events
        )
        let outputExtent = CGRect(origin: .zero, size: renderSize)
        var output = drawBackground(
            project: snapshot.project,
            instruction: instruction,
            extent: outputExtent
        )

        // Where a spotlight that leaves the background alone tints: the screen card and the
        // camera as they are drawn, with their own corners and shapes.
        var spotlightRegions: [StudioSpotlightRegion] = []
        // The camera's border, which stays above a spotlight that tints only the media.
        var spotlightExclusion: CIImage?

        // A layer is drawn when the frame has it: the layout is not asked, because while a scene
        // is being entered the frame can have a layer its layout does not (section 6.9). A layer
        // that is fading is put together by itself, on nothing, and then laid on the frame as
        // one, so its shadow, its border and its click rings fade with it (section 6.7).
        if let screen = frame.screen,
           screen.opacity > 0,
           let screenBuffer = request.sourceFrame(byTrackID: video.screenTrackID) {
            // Whole-pixel layer rectangles keep the shape mask and the layer exactly on top of each other.
            var alignedScreen = screen
            alignedScreen.rect = pixelAligned(screen.rect)
            let screenShape: StudioCameraShape = screen.cornerRadius > 0 ? .roundedRectangle : .rectangle
            spotlightRegions.append(StudioSpotlightRegion(rect: alignedScreen.rect, radius: screen.cornerRadius, shape: screenShape))
            let whole = screen.opacity >= 1
            var layer = whole ? output : clearImage(extent: outputExtent)
            layer = drawShadow(
                for: alignedScreen.rect,
                radius: screen.cornerRadius,
                shadow: screen.shadow,
                over: layer,
                renderSize: renderSize,
                shape: screenShape
            )
            let rawScreen = CIImage(cvPixelBuffer: screenBuffer)
            let preferred = video.screenTransform
            let orientation = StudioRenderGeometry.sourceOrientationTransform(
                preferred: StudioRenderAffineTransform(
                    a: preferred.a, b: preferred.b, c: preferred.c,
                    d: preferred.d, tx: preferred.tx, ty: preferred.ty
                ),
                sourceSize: rawScreen.extent.size
            )
            let screenImage = layerImage(
                sourceImage: rawScreen.transformed(by: orientation.cgAffineTransform),
                source: screen.source,
                destination: alignedScreen.rect,
                renderSize: renderSize,
                mirrored: false
            )
            layer = composite(
                screenImage,
                over: layer,
                in: alignedScreen.rect,
                radius: screen.cornerRadius,
                shape: screenShape,
                renderSize: renderSize
            )

            if snapshot.project.overlays.clicks.enabled {
                layer = drawClickEffects(
                    StudioRenderGeometry.activeClickEffects(
                        at: sourceTime,
                        events: snapshot.events,
                        frame: frame,
                        overlay: snapshot.project.overlays.clicks,
                        screenSourceWidth: snapshot.project.sources.screen.width
                    ),
                    color: snapshot.project.overlays.clicks.color,
                    clippedTo: alignedScreen,
                    shape: screenShape,
                    over: layer,
                    renderSize: renderSize
                )
            }
            // Section 6.7: the pointer goes over the click rings, inside the screen card.
            if let pointer = StudioPointer.drawing(
                at: sourceTime,
                project: snapshot.project,
                events: snapshot.events,
                frame: frame
            ) {
                layer = drawPointer(
                    pointer,
                    clippedTo: alignedScreen,
                    shape: screenShape,
                    over: layer,
                    renderSize: renderSize
                )
            }
            output = whole ? layer : faded(layer, opacity: screen.opacity).composited(over: output)
        }

        if let camera = frame.camera,
           camera.visible,
           camera.opacity > 0,
           let cameraTrackID = video.cameraTrackID,
           let cameraBuffer = request.sourceFrame(byTrackID: cameraTrackID) {
            let cameraRect = pixelAligned(camera.rect)
            spotlightRegions.append(StudioSpotlightRegion(rect: cameraRect, radius: camera.cornerRadius, shape: camera.shape))
            let whole = camera.opacity >= 1
            var layer = whole ? output : clearImage(extent: outputExtent)

            // Person cutout (section 6.7): the people are found in the frame as it was recorded,
            // before it is cropped, mirrored and scaled. A frame they cannot be found in is drawn
            // as it is.
            var cameraSource = CIImage(cvPixelBuffer: cameraBuffer)
            var showsPeopleOnly = false
            let cutout = snapshot.project.camera.cutout
            if cutout != .none, let personMask = personSegmenters[video.clipIndex % 2].mask(for: cameraBuffer, in: video.renderState) {
                if cutout == .blur {
                    cameraSource = blurringAllButPeople(in: cameraSource, mask: personMask)
                } else {
                    cameraSource = keepingOnlyPeople(in: cameraSource, mask: personMask)
                    showsPeopleOnly = true
                }
            }

            // A shadow and a border belong to the frame around the picture. With only the people
            // left there is no frame.
            if !showsPeopleOnly {
                layer = drawShadow(
                    for: cameraRect,
                    radius: camera.cornerRadius,
                    shadow: camera.shadow,
                    over: layer,
                    renderSize: renderSize,
                    shape: camera.shape
                )
            }
            let cameraImage = layerImage(
                sourceImage: cameraSource,
                source: camera.source,
                destination: cameraRect,
                renderSize: renderSize,
                mirrored: camera.mirror
            )
            layer = composite(
                cameraImage,
                over: layer,
                in: cameraRect,
                radius: camera.cornerRadius,
                shape: camera.shape,
                renderSize: renderSize,
                isSeeThrough: showsPeopleOnly
            )
            if camera.borderWidth > 0, !showsPeopleOnly {
                let border = drawBorder(
                    in: cameraRect,
                    radius: camera.cornerRadius,
                    shape: camera.shape,
                    width: camera.borderWidth,
                    color: snapshot.project.camera.borderColor,
                    over: clearImage(extent: outputExtent),
                    renderSize: renderSize
                )
                spotlightExclusion = border
                layer = border.composited(over: layer)
            }
            output = whole ? layer : faded(layer, opacity: camera.opacity).composited(over: output)
        }

        let annotations = StudioAnnotationGeometry.resolveAll(
            project: snapshot.project,
            frame: frame,
            time: video.annotationTime(at: request.compositionTime, map: snapshot.timeMap),
            canvasWidth: Double(renderSize.width),
            canvasHeight: Double(renderSize.height),
            unfadedIndex: unfadedAnnotationIndex(in: snapshot.project, video: video, instruction: instruction)
        )
        // Section 6.10: the spotlight tints the picture before the lenses, which still read the
        // picture as it was without the tint.
        let lensSource = output
        if let spotlight = annotations.first(where: { $0.kind == StudioAnnotationKind.spotlight }) {
            output = drawSpotlight(spotlight, regions: spotlightRegions, excluding: spotlightExclusion,
                                   over: output, renderSize: renderSize)
        }
        if annotations.contains(where: { $0.kind == StudioAnnotationKind.magnify && $0.opacity > 0 }) {
            usesLens = true
            output = try drawLenses(annotations, over: output, source: lensSource, renderSize: renderSize)
        }
        var videoFrames: [Int: CIImage] = [:]
        for annotation in annotations where annotation.kind == StudioAnnotationKind.video {
            guard let overlay = video.overlayTracks[annotation.index],
                  snapshot.project.overlays.annotations.indices.contains(annotation.index),
                  snapshot.project.overlays.annotations[annotation.index].id == overlay.annotationID,
                  let buffer = request.sourceFrame(byTrackID: overlay.trackID) else { continue }
            let raw = CIImage(cvPixelBuffer: buffer)
            let preferred = overlay.transform
            let orientation = StudioRenderGeometry.sourceOrientationTransform(
                preferred: StudioRenderAffineTransform(
                    a: preferred.a, b: preferred.b, c: preferred.c,
                    d: preferred.d, tx: preferred.tx, ty: preferred.ty
                ),
                sourceSize: raw.extent.size
            )
            videoFrames[annotation.index] = raw.transformed(by: orientation.cgAffineTransform)
        }
        output = drawAnnotations(
            annotations,
            project: snapshot.project,
            projectDirectory: instruction.projectDirectory,
            videoFrames: videoFrames,
            over: output,
            renderSize: renderSize
        )

        if snapshot.project.overlays.branding {
            output = brandingLayer(renderSize: renderSize)
                .composited(over: output)
        }

        // On the canvas, over everything, and in no layer that fades (section 15.4).
        if drawClipCaptions, let index = StudioCaptionResolver.index(in: snapshot.captions, at: localTime),
           let caption = captionLayer(snapshot.captions[index].text, overlay: snapshot.project.overlays.captions,
                                      language: snapshot.project.captions.language, renderSize: renderSize) {
            output = caption.composited(over: output)
        }

        return output.cropped(to: outputExtent)
    }

    /// The annotation the paused editor has selected, which its preview draws without its fades
    /// so that it can be seen at any playhead. Only the editor's own player sets one: playback
    /// and export always fade (section 6.10).
    private func unfadedAnnotationIndex(in project: StudioProject, video: StudioVideoLayer,
                                        instruction: StudioVideoCompositionInstruction) -> Int? {
        guard let marker = (instruction.timelineState ?? video.renderState).unfadedAnnotation else { return nil }
        if let timeline = instruction.timelineState {
            // A timeline's clips each have their own annotations; only the selected clip's is meant.
            let clips = timeline.read().project.timeline?.clips ?? []
            guard clips.indices.contains(video.clipIndex), clips[video.clipIndex].id == marker.clipID else { return nil }
        }
        let annotations = project.overlays.annotations
        if annotations.indices.contains(marker.index), annotations[marker.index].id == marker.id { return marker.index }
        return annotations.firstIndex { $0.id == marker.id }
    }

    func cancelAllPendingVideoCompositionRequests() {}

    // MARK: - Drawing

    /// Nothing at all, the size of the frame: what a fading layer is put together on.
    private func clearImage(extent: CGRect) -> CIImage {
        CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 0)).cropped(to: extent)
    }

    /// The image that much see-through. Core Image's color filters work on straight alpha, so
    /// scaling the alpha alone fades everything in the image as one.
    private func faded(_ image: CIImage, opacity: Double) -> CIImage {
        image.applyingFilter(
            "CIColorMatrix",
            parameters: [
                "inputAVector": CIVector(x: 0, y: 0, z: 0, w: CGFloat(StudioCanvasMath.clamped(opacity, 0, 1))),
            ]
        )
    }

    private func drawBackground(
        project: StudioProject,
        instruction: StudioVideoCompositionInstruction,
        extent: CGRect
    ) -> CIImage {
        let background = project.canvas.background
        switch background.style {
        case .none:
            return CIImage(color: .black).cropped(to: extent)
        case .solid:
            return CIImage(color: ciColor(background.primary, fallback: .black)).cropped(to: extent)
        case .gradient:
            let endpoints = StudioRenderGeometry.gradientEndpoints(
                renderSize: instruction.renderSize,
                directionDegrees: background.gradientDirectionDegrees
            )
            let gradient = CIFilter(name: "CILinearGradient", parameters: [
                "inputPoint0": CIVector(cgPoint: endpoints.start),
                "inputPoint1": CIVector(cgPoint: endpoints.end),
                "inputColor0": ciColor(background.primary, fallback: .black),
                "inputColor1": ciColor(background.secondary ?? background.primary, fallback: .black),
            ])?.outputImage
            return (gradient ?? CIImage(color: .black)).cropped(to: extent)
        case .image:
            guard let imageName = background.image,
                  StudioJSON.isPlainFileName(imageName),
                  let image = backgroundImage(at: instruction.projectDirectory.appendingPathComponent(imageName)) else {
                return CIImage(color: ciColor(background.primary, fallback: .black)).cropped(to: extent)
            }
            return aspectFill(image, in: extent)
        }
    }

    /// The source scaled and positioned so its crop fills `destination`. The result extends a little
    /// past `destination` (edge pixels repeated) so a shape mask never uncovers transparency.
    private func layerImage(
        sourceImage: CIImage,
        source: StudioRect,
        destination: StudioRect,
        renderSize: CGSize,
        mirrored: Bool
    ) -> CIImage {
        let transform = StudioRenderGeometry.sourceToDestinationTransform(
            sourceSize: sourceImage.extent.size,
            sourceCrop: source,
            destinationRect: destination,
            renderSize: renderSize,
            mirrored: mirrored
        )
        let destinationRect = StudioRenderGeometry.ciRect(forTopLeftRect: destination, renderSize: renderSize)
        return sourceImage
            .clampedToExtent()
            .transformed(by: transform.cgAffineTransform)
            .cropped(to: destinationRect.insetBy(dx: -2, dy: -2))
    }

    /// - Parameter isSeeThrough: Whether the picture has see-through parts. The mask filter puts
    ///   the picture's own pixels wherever the mask is, clear ones too, which would cut a hole in
    ///   what is under it. So such a picture is laid on what is under it first.
    private func composite(
        _ picture: CIImage,
        over background: CIImage,
        in rect: StudioRect,
        radius: Double,
        shape: StudioCameraShape,
        renderSize: CGSize,
        isSeeThrough: Bool = false
    ) -> CIImage {
        let destinationRect = StudioRenderGeometry.ciRect(forTopLeftRect: rect, renderSize: renderSize)
        let foreground = isSeeThrough
            ? picture.cropped(to: destinationRect.insetBy(dx: -2, dy: -2)).composited(over: background)
            : picture
        guard let mask = translatedMask(for: rect, radius: radius, shape: shape, renderSize: renderSize) else {
            return foreground.cropped(to: destinationRect).composited(over: background)
        }
        // Masks are white on transparent, so the alpha channel carries the coverage.
        return foreground.applyingFilter(
            "CIBlendWithAlphaMask",
            parameters: [
                kCIInputBackgroundImageKey: background,
                kCIInputMaskImageKey: mask,
            ]
        )
    }

    // MARK: - Person Cutout

    /// The frame with everything but the people blurred. The blur is a Gaussian whose standard
    /// deviation is 2 percent of the frame's longer side (section 6.7).
    private func blurringAllButPeople(in image: CIImage, mask: CIImage) -> CIImage {
        let deviation = 0.02 * max(image.extent.width, image.extent.height)
        let blurred = image
            .clampedToExtent()
            .applyingFilter("CIGaussianBlur", parameters: [kCIInputRadiusKey: deviation])
            .cropped(to: image.extent)
        return image
            .applyingFilter(
                "CIBlendWithRedMask",
                parameters: [
                    kCIInputBackgroundImageKey: blurred,
                    kCIInputMaskImageKey: mask,
                ]
            )
            .cropped(to: image.extent)
    }

    /// The frame with everything but the people see-through.
    private func keepingOnlyPeople(in image: CIImage, mask: CIImage) -> CIImage {
        image
            .applyingFilter(
                "CIBlendWithRedMask",
                parameters: [
                    kCIInputBackgroundImageKey: clearImage(extent: image.extent),
                    kCIInputMaskImageKey: mask,
                ]
            )
            .cropped(to: image.extent)
    }

    private func drawShadow(
        for rect: StudioRect,
        radius: Double,
        shadow: StudioResolvedShadow,
        over image: CIImage,
        renderSize: CGSize,
        shape: StudioCameraShape
    ) -> CIImage {
        let opacity = StudioCanvasMath.clamped(shadow.opacity, 0, 1)
        guard opacity > 0 else { return image }
        var shadowRect = rect
        shadowRect.y += shadow.offsetY
        let layerSize = roundedSize(for: shadowRect)
        guard let mask = blurredShadowMask(size: layerSize, radius: radius, shape: shape, blur: max(0, shadow.blur)) else {
            return image
        }
        let destination = StudioRenderGeometry.ciRect(forTopLeftRect: shadowRect, renderSize: renderSize)
        // The mask is white with alpha equal to coverage. Zeroing the color and scaling the alpha
        // turns it into black at the shadow's opacity, which is then drawn source-over.
        let shadowImage = mask
            .transformed(by: CGAffineTransform(translationX: destination.minX, y: destination.minY))
            .applyingFilter(
                "CIColorMatrix",
                parameters: [
                    "inputRVector": CIVector(x: 0, y: 0, z: 0, w: 0),
                    "inputGVector": CIVector(x: 0, y: 0, z: 0, w: 0),
                    "inputBVector": CIVector(x: 0, y: 0, z: 0, w: 0),
                    "inputAVector": CIVector(x: 0, y: 0, z: 0, w: CGFloat(opacity)),
                ]
            )
            .cropped(to: CGRect(origin: .zero, size: renderSize))
        return shadowImage.composited(over: image)
    }

    private func drawClickEffects(
        _ effects: [StudioRenderClickEffect],
        color: String,
        clippedTo screen: StudioResolvedScreen,
        shape: StudioCameraShape,
        over image: CIImage,
        renderSize: CGSize
    ) -> CIImage {
        guard !effects.isEmpty else { return image }
        var output = image
        let clipRect = StudioRenderGeometry.ciRect(forTopLeftRect: screen.rect, renderSize: renderSize)
        let clipMask = translatedMask(
            for: screen.rect,
            radius: screen.cornerRadius,
            shape: shape,
            renderSize: renderSize
        )
        let clear = CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 0))
            .cropped(to: CGRect(origin: .zero, size: renderSize))
        for effect in effects {
            guard let effectImage = clickEffectImage(effect, color: color, renderSize: renderSize) else { continue }
            let clippedEffect: CIImage
            if let clipMask {
                clippedEffect = effectImage.applyingFilter(
                    "CIBlendWithAlphaMask",
                    parameters: [
                        kCIInputBackgroundImageKey: clear,
                        kCIInputMaskImageKey: clipMask,
                    ]
                )
            } else {
                clippedEffect = effectImage.cropped(to: clipRect)
            }
            output = clippedEffect.composited(over: output)
        }
        return output
    }

    /// Draws the pointer image into its rect (section 6.11), scaled with Lanczos so a small
    /// image enlarged by zoom stays smooth, and clipped to the screen card like the click rings.
    private func drawPointer(
        _ pointer: StudioPointerDrawing,
        clippedTo screen: StudioResolvedScreen,
        shape: StudioCameraShape,
        over image: CIImage,
        renderSize: CGSize
    ) -> CIImage {
        let opacity = StudioCanvasMath.clamped(pointer.state.opacity, 0, 1)
        let target = StudioRenderGeometry.ciRect(forTopLeftRect: pointer.rect, renderSize: renderSize)
        guard opacity > 0,
              target.width.isFinite, target.height.isFinite,
              target.width > 0, target.height > 0,
              target.width <= 8192, target.height <= 8192,
              let source = pointerImage(for: pointer.state.shape)
        else { return image }
        let extent = source.extent
        guard extent.width > 0, extent.height > 0 else { return image }

        let scaleY = target.height / extent.height
        let scaleX = target.width / extent.width
        var scaled = source.applyingFilter(
            "CILanczosScaleTransform",
            parameters: [
                kCIInputScaleKey: scaleY,
                kCIInputAspectRatioKey: scaleX / scaleY,
            ]
        )
        let scaledExtent = scaled.extent
        scaled = scaled.transformed(by: CGAffineTransform(
            translationX: target.minX - scaledExtent.minX,
            y: target.minY - scaledExtent.minY
        ))
        if opacity < 1 {
            scaled = faded(scaled, opacity: opacity)
        }

        let clipped: CIImage
        if let clipMask = translatedMask(
            for: screen.rect,
            radius: screen.cornerRadius,
            shape: shape,
            renderSize: renderSize
        ) {
            clipped = scaled.applyingFilter(
                "CIBlendWithAlphaMask",
                parameters: [
                    kCIInputBackgroundImageKey: clearImage(extent: CGRect(origin: .zero, size: renderSize)),
                    kCIInputMaskImageKey: clipMask,
                ]
            )
        } else {
            clipped = scaled.cropped(to: StudioRenderGeometry.ciRect(forTopLeftRect: screen.rect, renderSize: renderSize))
        }
        return clipped.composited(over: image)
    }

    /// The pointer image decoded once from its PNG and redrawn premultiplied in device RGB, like
    /// every other image the compositor draws.
    private func pointerImage(for shape: StudioCursorShape) -> CIImage? {
        let key = "\(shape.id)#\(shape.image.utf8.count)#\(shape.image.hashValue)"
        return StudioCompositorImageCache.shared.image(for: key, in: .pointer) {
            guard let data = Data(base64Encoded: shape.image, options: .ignoreUnknownCharacters),
                  let imageSource = CGImageSourceCreateWithData(data as CFData, nil),
                  let decoded = CGImageSourceCreateImageAtIndex(imageSource, 0, nil),
                  decoded.width > 0, decoded.height > 0,
                  decoded.width <= 1024, decoded.height <= 1024,
                  let context = CGContext(
                      data: nil,
                      width: decoded.width,
                      height: decoded.height,
                      bitsPerComponent: 8,
                      bytesPerRow: 0,
                      space: CGColorSpaceCreateDeviceRGB(),
                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
                  )
            else { return nil }
            context.interpolationQuality = .high
            context.draw(decoded, in: CGRect(x: 0, y: 0, width: decoded.width, height: decoded.height))
            return context.makeImage().map { CIImage(cgImage: $0) }
        }
    }

    private func drawBorder(
        in rect: StudioRect,
        radius: Double,
        shape: StudioCameraShape,
        width: Double,
        color: String,
        over image: CIImage,
        renderSize: CGSize
    ) -> CIImage {
        let layerSize = roundedSize(for: rect)
        guard let border = borderImage(
            size: layerSize,
            radius: radius,
            shape: shape,
            width: width,
            color: color
        ) else {
            return image
        }
        let destination = StudioRenderGeometry.ciRect(forTopLeftRect: rect, renderSize: renderSize)
        return border
            .transformed(by: CGAffineTransform(translationX: destination.minX, y: destination.minY))
            .composited(over: image)
    }

    // MARK: - Annotations

    /// All lenses read the same picture with every redaction drawn before resampling,
    /// regardless of annotation order.
    /// `source` is the picture the lenses read when it is not `image`, as under a spotlight's tint.
    func drawLenses(_ annotations: [StudioResolvedAnnotation], over image: CIImage, source picture: CIImage? = nil,
                    renderSize: CGSize) throws -> CIImage {
        let canvas = CGRect(origin: .zero, size: renderSize)
        let lensPicture = picture ?? image
        let redactions = annotations.filter { $0.kind == StudioAnnotationKind.redact }.map { area in
            var cover = area
            cover.opacity = 1
            let r = area.rect
            // Pad before rotation so partially covered texels cannot feed the lens sampler.
            cover.rect = StudioRect(x: r.x - 2, y: r.y - 2, width: r.width + 4, height: r.height + 4)
            return cover
        }
        let solids = redactions.filter { $0.redactStyle == .solid || !($0.redactAmount > 0) }
        let effects = redactions.filter { $0.redactStyle != .solid && $0.redactAmount > 0 }
        func drawSolidCovers(over picture: CIImage) -> CIImage {
            solids.reduce(picture) { result, cover in
                let rect = StudioRenderGeometry.ciRect(forTopLeftRect: cover.rect, renderSize: renderSize)
                let fill = CIImage(color: CIColor(cgColor: Self.annotationColor(cover.fill)))
                return fill.composited(over: CIImage(color: .black)).cropped(to: rect)
                    .transformed(by: Self.annotationRotation(cover, renderSize: renderSize))
                    .composited(over: result)
            }
        }
        var redacted = drawSolidCovers(over: lensPicture)
        redacted = drawAnnotations(effects, over: redacted, renderSize: renderSize)
        redacted = drawSolidCovers(over: redacted)
        let source = redacted.cropped(to: canvas).clampedToExtent()
        var output = image
        // The shader multiplies the whole lens, its rim and shadow too, by its opacity, faded or not.
        for lens in annotations where lens.kind == StudioAnnotationKind.magnify && lens.opacity > 0 {
            output = try StudioMagnifyKernel.layer(lens, from: source, canvas: canvas).composited(over: output)
        }
        return output
    }

    /// Section 6.10: a spotlight tints everything outside its opening, at its tint opacity times
    /// its fade. Leaving the background alone, it tints only `regions`, the screen card and the
    /// camera as drawn, once where they overlap. Pixels covered by `excluded`, the camera's
    /// border, are left out so the border stays above the tint.
    func drawSpotlight(
        _ spotlight: StudioResolvedAnnotation,
        regions: [StudioSpotlightRegion],
        excluding excluded: CIImage? = nil,
        over image: CIImage,
        renderSize: CGSize
    ) -> CIImage {
        let canvas = CGRect(origin: .zero, size: renderSize)
        let strength = StudioCanvasMath.clamped(spotlight.spotlightOpacity, 0, 1) * StudioCanvasMath.clamped(spotlight.opacity, 0, 1)
        guard strength > 0, spotlight.rect.width > 0, spotlight.rect.height > 0 else { return image }
        let solid = CIImage(color: CIColor(cgColor: Self.annotationColor(spotlight.spotlightColor))).cropped(to: canvas)
        var tint = faded(solid, opacity: strength)
        if !spotlight.spotlightIncludeBackground {
            guard !regions.isEmpty else { return image }
            var coverage = clearImage(extent: canvas)
            for region in regions {
                let mask = translatedMask(for: region.rect, radius: region.radius, shape: region.shape, renderSize: renderSize)
                    ?? CIImage(color: .white).cropped(to: StudioRenderGeometry.ciRect(forTopLeftRect: region.rect, renderSize: renderSize))
                coverage = mask.composited(over: coverage)
            }
            if let excluded {
                coverage = coverage.applyingFilter("CISourceOutCompositing", parameters: [
                    kCIInputBackgroundImageKey: excluded.cropped(to: canvas),
                ])
            }
            tint = tint.applyingFilter("CIBlendWithAlphaMask", parameters: [
                kCIInputBackgroundImageKey: clearImage(extent: canvas),
                kCIInputMaskImageKey: coverage,
            ])
        }
        let openingShape: StudioCameraShape = spotlight.spotlightShape == .ellipse ? .circle : .rectangle
        let opening = translatedMask(for: spotlight.rect, radius: 0, shape: openingShape, renderSize: renderSize)
            ?? CIImage(color: .white).cropped(to: StudioRenderGeometry.ciRect(forTopLeftRect: spotlight.rect, renderSize: renderSize))
        tint = clearImage(extent: canvas).applyingFilter("CIBlendWithAlphaMask", parameters: [
            kCIInputBackgroundImageKey: tint,
            kCIInputMaskImageKey: opening.composited(over: clearImage(extent: canvas)),
        ])
        return tint.cropped(to: canvas).composited(over: image)
    }

    /// Section 6.10 of the project format: above the lenses and under the badge, last on top.
    func drawAnnotations(
        _ annotations: [StudioResolvedAnnotation],
        project: StudioProject? = nil,
        projectDirectory: URL? = nil,
        videoFrames: [Int: CIImage] = [:],
        over image: CIImage,
        renderSize: CGSize
    ) -> CIImage {
        var output = image
        for annotation in annotations where annotation.kind != StudioAnnotationKind.magnify && annotation.kind != StudioAnnotationKind.spotlight {
            // A blur or a pixelate redaction hides what is drawn under it so far.
            if annotation.kind == StudioAnnotationKind.redact, annotation.redactStyle != .solid {
                output = redacted(output, annotation, renderSize: renderSize)
                continue
            }
            let drawn: CIImage?
            // A pointer or a line fades as a whole by its own opacity, on top of how opaque the screen is.
            let fade = annotation.isPointer || annotation.isLine ? annotation.fillOpacity : 1
            // What has faded out to nothing, by its fades or its own opacity, draws nothing.
            let opacity = annotation.opacity * fade
            if fade <= 0 || opacity <= 0 { continue }
            if annotation.kind == StudioAnnotationKind.image {
                drawn = project.flatMap { project in
                    projectDirectory.flatMap { directory in
                        imageOverlayImage(annotation, project: project, projectDirectory: directory, renderSize: renderSize)
                    }
                }
            } else if annotation.kind == StudioAnnotationKind.video {
                drawn = videoFrames[annotation.index].flatMap { videoOverlayImage(annotation, frame: $0, renderSize: renderSize) }
            } else if annotation.isArea {
                drawn = areaImage(annotation, renderSize: renderSize)
            } else if annotation.isArrow {
                drawn = arrowImage(annotation, renderSize: renderSize)
            } else if annotation.isLine {
                drawn = lineImage(annotation, renderSize: renderSize)
            } else if annotation.isPointer {
                drawn = pointerImage(annotation, renderSize: renderSize)
            } else if annotation.kind == StudioAnnotationKind.emoji {
                drawn = emojiImage(annotation, renderSize: renderSize)
            } else {
                drawn = annotationBoxImage(annotation, renderSize: renderSize)
            }
            guard let drawn else { continue }
            let rotated = drawn.transformed(by: Self.annotationRotation(annotation, renderSize: renderSize))

            // Put together whole first, so that its parts do not show through one another.
            output = (opacity < 1 ? faded(rotated, opacity: opacity) : rotated).composited(over: output)
        }
        return output
    }

    private func imageOverlayImage(
        _ annotation: StudioResolvedAnnotation,
        project: StudioProject,
        projectDirectory: URL,
        renderSize: CGSize
    ) -> CIImage? {
        guard let sourceID = annotation.mediaSourceId,
              let source = project.overlaySources?.first(where: { $0.id == sourceID }),
              StudioJSON.isPlainFileName(source.file) else { return nil }
        let url = projectDirectory.appendingPathComponent(source.file)
        guard let directoryValues = try? projectDirectory.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey]),
              directoryValues.isDirectory == true, directoryValues.isSymbolicLink != true,
              let fileValues = try? url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey]),
              fileValues.isRegularFile == true, fileValues.isSymbolicLink != true else { return nil }
        let sourceImage = StudioCompositorImageCache.shared.image(for: url.path, in: .overlay) {
            let options: [CFString: Any] = [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceThumbnailMaxPixelSize: 4096,
            ]
            guard let imageSource = CGImageSourceCreateWithURL(url as CFURL, nil),
                  CGImageSourceGetCount(imageSource) == 1,
                  let cgImage = CGImageSourceCreateThumbnailAtIndex(imageSource, 0, options as CFDictionary) else { return nil }
            return CIImage(cgImage: cgImage)
        }
        guard let sourceImage, annotation.rect.width > 0, annotation.rect.height > 0 else { return nil }
        let shadowExtent = annotation.shadow ? max(4, min(annotation.rect.width, annotation.rect.height) * 0.035) : 0
        guard let bitmap = AnnotationBitmap(
            minX: annotation.rect.x - shadowExtent,
            minY: annotation.rect.y - shadowExtent,
            maxX: annotation.rect.maxX + shadowExtent,
            maxY: annotation.rect.maxY + shadowExtent,
            renderSize: renderSize,
            annotation: annotation
        ) else { return nil }
        let rect = bitmap.rect(annotation.rect)
        let radius = min(CGFloat(annotation.radius), min(rect.width, rect.height) / 2)
        let key = [
            "image-overlay", url.path, "\(Int(bitmap.width))x\(Int(bitmap.height))",
            bitmap.key(bitmap.originX), bitmap.key(bitmap.originY),
            bitmap.key(Double(rect.minX)), bitmap.key(Double(rect.minY)),
            bitmap.key(Double(rect.width)), bitmap.key(Double(rect.height)),
            bitmap.key(Double(radius)), "\(annotation.shadow)",
        ].joined(separator: "|")
        guard let image = StudioCompositorImageCache.shared.image(for: key, in: .annotation, make: {
            guard let context = bitmap.makeContext(),
                  let cgImage = Self.sharedContext.createCGImage(sourceImage, from: sourceImage.extent) else { return nil }
            let path = CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
            if annotation.shadow {
                // Only the shadow is wanted, not a card under a transparent image: the shape is
                // filled one bitmap width off to the left and its shadow is cast back under the image.
                let away = CGFloat(bitmap.width)
                context.saveGState()
                context.setShadow(
                    offset: CGSize(width: away, height: -max(2, shadowExtent * 0.35)),
                    blur: shadowExtent * 0.65,
                    color: CGColor(gray: 0, alpha: 0.48)
                )
                context.translateBy(x: -away, y: 0)
                context.addPath(path)
                context.setFillColor(CGColor(gray: 0, alpha: 1))
                context.fillPath()
                context.restoreGState()
            }
            context.saveGState()
            context.addPath(path)
            context.clip()
            context.draw(cgImage, in: rect)
            context.restoreGState()
            return context.makeImage().map(CIImage.init(cgImage:))
        }) else { return nil }
        return bitmap.placed(image, renderSize: renderSize)
    }

    /// A video annotation's current frame, drawn like an image (section 6.10): filling its area, with
    /// its corners rounded and an optional soft shadow. Core Image only, as it changes every frame.
    private func videoOverlayImage(_ annotation: StudioResolvedAnnotation, frame: CIImage, renderSize: CGSize) -> CIImage? {
        guard annotation.rect.width > 0, annotation.rect.height > 0,
              frame.extent.width > 0, frame.extent.height > 0 else { return nil }
        let rect = pixelAligned(annotation.rect)
        let radius = min(annotation.radius, min(rect.width, rect.height) / 2)
        let shape: StudioCameraShape = radius > 0 ? .roundedRectangle : .rectangle
        var layer = clearImage(extent: CGRect(origin: .zero, size: renderSize))
        if annotation.shadow {
            let side = min(rect.width, rect.height)
            layer = drawShadow(for: rect, radius: radius,
                               shadow: StudioResolvedShadow(blur: side * 0.04, offsetY: side * 0.012, opacity: 0.5),
                               over: layer, renderSize: renderSize, shape: shape)
        }
        let picture = layerImage(sourceImage: frame, source: StudioRect(x: 0, y: 0, width: 1, height: 1),
                                 destination: rect, renderSize: renderSize, mirrored: false)
        return composite(picture, over: layer, in: rect, radius: radius, shape: shape, renderSize: renderSize)
    }

    private static func annotationRotation(_ annotation: StudioResolvedAnnotation, renderSize: CGSize) -> CGAffineTransform {
        let x = annotation.anchor.x
        let y = Double(renderSize.height) - annotation.anchor.y
        return CGAffineTransform(translationX: x, y: y)
            .rotated(by: -annotation.rotation * .pi / 180)
            .translatedBy(x: -x, y: -y)
    }

    /// The area of a redaction on whole pixels, in Core Image's coordinates, y up.
    private static func redactionRegion(_ rect: StudioRect, renderSize: CGSize) -> CGRect? {
        let ci = StudioRenderGeometry.ciRect(forTopLeftRect: rect, renderSize: renderSize)
        let minX = max(0, ci.minX.rounded())
        let minY = max(0, ci.minY.rounded())
        let maxX = min(renderSize.width, ci.maxX.rounded())
        let maxY = min(renderSize.height, ci.maxY.rounded())
        guard maxX - minX >= 1, maxY - minY >= 1 else { return nil }
        return CGRect(x: minX, y: minY, width: maxX - minX, height: maxY - minY)
    }

    /// `image` with the area of a blur or a pixelate redaction hidden. Only the pixels within the
    /// area are read, its edge pixels standing in for what is past them.
    private func redacted(_ image: CIImage, _ area: StudioResolvedAnnotation, renderSize: CGSize) -> CIImage {
        let originalRegion = StudioRenderGeometry.ciRect(forTopLeftRect: area.rect, renderSize: renderSize)
        let mask = CIImage(color: CIColor(red: 1, green: 1, blue: 1, alpha: 1))
            .cropped(to: originalRegion)
            .transformed(by: Self.annotationRotation(area, renderSize: renderSize))
        let region: CGRect
        if area.rotation == 0 {
            guard let oldRegion = Self.redactionRegion(area.rect, renderSize: renderSize) else { return image }
            region = oldRegion
        } else {
            region = mask.extent.integral.intersection(CGRect(origin: .zero, size: renderSize))
        }
        guard area.redactAmount > 0, !region.isEmpty else { return image }
        let inside = image.cropped(to: region).clampedToExtent()
        let hidden: CIImage
        switch area.redactStyle {
        case .blur:
            hidden = inside.applyingFilter("CIGaussianBlur", parameters: [kCIInputRadiusKey: area.redactAmount])
        case .pixelate:
            // Cells from the area's top left corner, which is its top in Core Image's coordinates.
            hidden = inside.applyingFilter("CIPixellate", parameters: [
                kCIInputCenterKey: CIVector(x: region.minX, y: region.maxY),
                kCIInputScaleKey: area.redactAmount,
            ])
        case .solid:
            return image
        }
        let patch = hidden.cropped(to: region)
        let fadedPatch = area.opacity < 1 ? faded(patch, opacity: area.opacity) : patch
        if area.rotation == 0 {
            return fadedPatch.composited(over: image)
        }
        return fadedPatch.composited(over: image).applyingFilter("CIBlendWithAlphaMask", parameters: [
            kCIInputBackgroundImageKey: image,
            kCIInputMaskImageKey: mask.composited(over: clearImage(extent: image.extent)),
        ])
    }

    /// A rectangle, an ellipse, or another shape, its inside fill under its outline, or a solid redaction.
    private func areaImage(_ area: StudioResolvedAnnotation, renderSize: CGSize) -> CIImage? {
        let isRedaction = area.kind == StudioAnnotationKind.redact
        let shapeKind = StudioAnnotationKind.shapeKind(area.kind)
        let isOpenShape = shapeKind.map { !$0.isClosed } ?? false
        let hasSharpCorners = shapeKind.map { $0 != .rectangle && $0 != .ellipse && $0.isClosed } ?? false
        // A mitered point reaches up to the miter limit's half widths past its corner.
        let reach = isRedaction ? 0 : hasSharpCorners ? area.stroke * 5 : area.stroke / 2
        guard area.rect.width > 0, area.rect.height > 0, let bitmap = AnnotationBitmap(
            minX: area.rect.x - reach,
            minY: area.rect.y - reach,
            maxX: area.rect.maxX + reach,
            maxY: area.rect.maxY + reach,
            renderSize: renderSize,
            annotation: area
        ) else {
            return nil
        }

        let rect = bitmap.rect(area.rect)
        let key = [
            "area", area.kind, area.fill, area.effect?.rawValue ?? "", area.strokeGradient?.cacheKey ?? "",
            area.shapeFill, area.fillGradient?.cacheKey ?? "", bitmap.key(area.shapeFillOpacity),
            "\(Int(bitmap.width))x\(Int(bitmap.height))",
            bitmap.key(Double(rect.minX)), bitmap.key(Double(rect.minY)), bitmap.key(Double(rect.width)), bitmap.key(Double(rect.height)),
            bitmap.key(area.stroke), bitmap.key(area.radius),
            "\(area.starPoints)", bitmap.key(area.starInnerRatio), "\(area.polygonSides)",
        ].joined(separator: "|")
        let image = StudioCompositorImageCache.shared.image(for: key, in: .annotation) {
            guard let context = bitmap.makeContext() else { return nil }
            let color = Self.annotationColor(area.fill)
            if isRedaction {
                context.setFillColor(color)
                context.fill(rect)
                return context.makeImage().map { CIImage(cgImage: $0) }
            }

            let path: CGPath
            if area.kind == StudioAnnotationKind.ellipse {
                path = CGPath(ellipseIn: rect, transform: nil)
            } else if let kind = shapeKind, kind != .rectangle {
                var parameters = ShapeParameters()
                if area.starPoints > 0 { parameters.starPoints = area.starPoints }
                if area.starInnerRatio > 0 { parameters.starInnerRatio = CGFloat(area.starInnerRatio) }
                if area.polygonSides > 0 { parameters.polygonSides = area.polygonSides }
                path = ShapeGeometry.path(for: kind, in: rect, parameters: parameters, flipped: true)
            } else {
                // Core Graphics will not take a corner rounder than half a side.
                let radius = max(0, min(CGFloat(area.radius), rect.width / 2, rect.height / 2))
                path = CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
            }
            if !isOpenShape, !area.shapeFill.isEmpty, area.shapeFillOpacity > 0,
               let inside = Self.annotationColor(area.shapeFill).copy(alpha: CGFloat(area.shapeFillOpacity)) {
                context.addPath(path)
                Self.paintPath(in: context, color: inside, gradient: area.fillGradient,
                               from: CGPoint(x: rect.minX, y: rect.maxY), to: CGPoint(x: rect.maxX, y: rect.minY))
            }
            if area.stroke > 0, area.hasEffect {
                Self.drawInk(area, in: context, path: path, stroke: CGFloat(area.stroke),
                             from: CGPoint(x: rect.minX, y: rect.maxY), to: CGPoint(x: rect.maxX, y: rect.minY))
            } else if area.stroke > 0 {
                context.setStrokeColor(color)
                context.setLineWidth(CGFloat(area.stroke))
                if isOpenShape {
                    context.setLineCap(.round)
                    context.setLineJoin(.round)
                }
                context.addPath(path)
                context.strokePath()
            }
            return context.makeImage().map { CIImage(cgImage: $0) }
        }
        return image.map { bitmap.placed($0, renderSize: renderSize) }
    }

    /// A transparent bitmap for the part of one annotation on the canvas, on whole pixels so that
    /// a still annotation is not resampled. What it draws may reach past its edges.
    private struct AnnotationBitmap {
        let originX: Double
        let originY: Double
        let width: Double
        let height: Double

        init?(minX: Double, minY: Double, maxX: Double, maxY: Double, renderSize: CGSize, annotation: StudioResolvedAnnotation) {
            let minX = minX - annotation.rim, minY = minY - annotation.rim
            let maxX = maxX + annotation.rim, maxY = maxY + annotation.rim
            let bounds: StudioRect
            if annotation.rotation == 0 {
                guard let clipped = StudioAnnotationGeometry.bitmapBounds(
                    minX: minX, minY: minY, maxX: maxX, maxY: maxY,
                    canvasWidth: Double(renderSize.width), canvasHeight: Double(renderSize.height)
                ) else { return nil }
                bounds = clipped
            } else {
                // Clip in local space: art outside the unrotated canvas may rotate into view.
                let corners = [
                    StudioAnnotationPoint(x: 0, y: 0),
                    StudioAnnotationPoint(x: Double(renderSize.width), y: 0),
                    StudioAnnotationPoint(x: Double(renderSize.width), y: Double(renderSize.height)),
                    StudioAnnotationPoint(x: 0, y: Double(renderSize.height)),
                ].map { StudioAnnotationGeometry.rotate($0, around: annotation.anchor, degrees: -annotation.rotation) }
                let left = max((minX - 2).rounded(.down), corners.map(\.x).min()!.rounded(.down) - 2)
                let top = max((minY - 2).rounded(.down), corners.map(\.y).min()!.rounded(.down) - 2)
                let right = min((maxX + 2).rounded(.up), corners.map(\.x).max()!.rounded(.up) + 2)
                let bottom = min((maxY + 2).rounded(.up), corners.map(\.y).max()!.rounded(.up) + 2)
                guard right - left >= 1, bottom - top >= 1 else { return nil }
                bounds = StudioRect(x: left, y: top, width: right - left, height: bottom - top)
            }
            guard bounds.width <= 16384, bounds.height <= 16384 else { return nil }
            originX = bounds.x
            originY = bounds.y
            width = bounds.width
            height = bounds.height
        }

        /// From the canvas, y down, to the bitmap, y up.
        func point(_ x: Double, _ y: Double) -> CGPoint {
            CGPoint(x: x - originX, y: height - (y - originY))
        }

        func point(_ point: StudioAnnotationPoint) -> CGPoint {
            self.point(point.x, point.y)
        }

        func rect(_ rect: StudioRect) -> CGRect {
            CGRect(x: rect.x - originX, y: height - (rect.y - originY) - rect.height, width: rect.width, height: rect.height)
        }

        func makeContext() -> CGContext? {
            CGContext(
                data: nil,
                width: Int(width),
                height: Int(height),
                bitsPerComponent: 8,
                bytesPerRow: 0,
                // The format's colors are sRGB, as annotationColor(_:) makes them, so they stay as written.
                space: CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
            )
        }

        func placed(_ image: CIImage, renderSize: CGSize) -> CIImage {
            image.transformed(by: CGAffineTransform(
                translationX: CGFloat(originX),
                y: CGFloat(Double(renderSize.height) - originY - height)
            ))
        }

        /// What is drawn depends on where it lies within its pixels, and not on which pixels.
        func key(_ value: Double) -> String {
            String(format: "%.2f", value)
        }
    }

    private static func drawInk(_ annotation: StudioResolvedAnnotation, in context: CGContext, path: CGPath,
                                stroke: CGFloat = 0, from start: CGPoint, to end: CGPoint) {
        context.saveGState()
        defer { context.restoreGState() }
        if let rim = annotation.effect?.outline {
            context.setStrokeColor(annotationColor(rim))
            context.setLineWidth(stroke + CGFloat(annotation.rim) * 2)
            context.setLineCap(.round)
            context.setLineJoin(.round)
            context.addPath(path)
            context.strokePath()
        }
        context.addPath(stroke == 0 ? path : path.copy(strokingWithWidth: stroke, lineCap: .round, lineJoin: .round, miterLimit: 10))
        paintPath(in: context, color: annotationColor(annotation.fill), gradient: annotation.inkGradient,
                  from: start, to: end, thickness: StudioAnnotationKind.isStroke(annotation.kind) ? annotation.stroke : 0)
    }

    private static func paintPath(in context: CGContext, color: CGColor, gradient: MarkGradient?,
                                  from start: CGPoint, to end: CGPoint, thickness: CGFloat = 0) {
        if let gradient, start != end, let last = annotationColor(gradient.end).copy(alpha: color.alpha),
           let ramp = CGGradient(colorsSpace: color.colorSpace, colors: [color, last] as CFArray, locations: nil) {
            let (a, b) = gradient.endpoints(from: start, to: end, thickness: thickness, flipped: true)
            context.saveGState()
            context.clip()
            context.drawLinearGradient(ramp, start: a, end: b, options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
            context.restoreGState()
        } else {
            context.setFillColor(color)
            context.fillPath()
        }
    }

    private func arrowImage(_ arrow: StudioResolvedAnnotation, renderSize: CGSize) -> CIImage? {
        let hasOutlinePath = arrow.arrowBend != 0 || arrow.hasEffect
        let bounds = StudioAnnotationGeometry.arrowBounds(tail: arrow.tail, tip: arrow.anchor, bend: arrow.arrowBend)
        let reach = hasOutlinePath ? arrow.stroke * 3.5 : arrow.stroke + arrow.halfWidth
        guard let bitmap = AnnotationBitmap(
            minX: Double(bounds.minX) - reach,
            minY: Double(bounds.minY) - reach,
            maxX: Double(bounds.maxX) + reach,
            maxY: Double(bounds.maxY) + reach,
            renderSize: renderSize,
            annotation: arrow
        ) else {
            return nil
        }

        let tip = bitmap.point(arrow.anchor)
        let tail = bitmap.point(arrow.tail)
        let headBase = bitmap.point(arrow.headBase)
        let key = [
            "arrow", arrow.fill, "\(Int(bitmap.width))x\(Int(bitmap.height))",
            bitmap.key(Double(tip.x)), bitmap.key(Double(tip.y)), bitmap.key(Double(tail.x)), bitmap.key(Double(tail.y)),
            bitmap.key(arrow.stroke), bitmap.key(arrow.halfWidth), bitmap.key(Double(headBase.x)), bitmap.key(Double(headBase.y)),
            "\(arrow.hasShaft)", "\(arrow.arrowBend)", arrow.effect?.rawValue ?? "", arrow.strokeGradient?.cacheKey ?? "",
        ].joined(separator: "|")
        let image = StudioCompositorImageCache.shared.image(for: key, in: .annotation) {
            guard let context = bitmap.makeContext() else { return nil }
            if hasOutlinePath {
                // Bitmap Y is up; reverse the bend. Studio heads scale with the frame, without a pixel minimum.
                let width = CGFloat(arrow.stroke)
                var options = ArrowShapeOptions.classic
                options.bend = CGFloat(-arrow.arrowBend)
                options.headScale = width * ArrowGeometry.headLengthPerWidth / ArrowGeometry.headLength(width: width)
                let outline = ArrowGeometry.build(start: tail, end: tip, width: width, options: options, startCap: .round, join: .round)
                Self.drawInk(arrow, in: context, path: outline.path, from: tail, to: tip)
                return context.makeImage().map { CIImage(cgImage: $0) }
            }
            let color = Self.annotationColor(arrow.fill)
            let alongX = Double(headBase.x - tip.x)
            let alongY = Double(headBase.y - tip.y)
            let head = (alongX * alongX + alongY * alongY).squareRoot()
            guard head > 0 else { return nil }

            // Into the middle of the head, which hides the end of the line.
            if arrow.hasShaft {
                context.setStrokeColor(color)
                context.setLineWidth(CGFloat(arrow.stroke))
                context.setLineCap(.round)
                context.move(to: tail)
                context.addLine(to: CGPoint(x: (tip.x + headBase.x) / 2, y: (tip.y + headBase.y) / 2))
                context.strokePath()
            }

            let acrossX = CGFloat(-alongY / head * arrow.halfWidth)
            let acrossY = CGFloat(alongX / head * arrow.halfWidth)
            context.setFillColor(color)
            context.move(to: tip)
            context.addLine(to: CGPoint(x: headBase.x + acrossX, y: headBase.y + acrossY))
            context.addLine(to: CGPoint(x: headBase.x - acrossX, y: headBase.y - acrossY))
            context.closePath()
            context.fillPath()
            return context.makeImage().map { CIImage(cgImage: $0) }
        }
        return image.map { bitmap.placed($0, renderSize: renderSize) }
    }

    /// A line: a straight stroke from its anchor to its tail, round at both ends.
    private func lineImage(_ line: StudioResolvedAnnotation, renderSize: CGSize) -> CIImage? {
        let reach = line.stroke
        guard let bitmap = AnnotationBitmap(
            minX: min(line.anchor.x, line.tail.x) - reach,
            minY: min(line.anchor.y, line.tail.y) - reach,
            maxX: max(line.anchor.x, line.tail.x) + reach,
            maxY: max(line.anchor.y, line.tail.y) + reach,
            renderSize: renderSize,
            annotation: line
        ) else {
            return nil
        }

        let start = bitmap.point(line.anchor)
        let end = bitmap.point(line.tail)
        let key = [
            "line", line.fill, "\(Int(bitmap.width))x\(Int(bitmap.height))",
            bitmap.key(Double(start.x)), bitmap.key(Double(start.y)), bitmap.key(Double(end.x)), bitmap.key(Double(end.y)),
            bitmap.key(line.stroke), line.effect?.rawValue ?? "", line.strokeGradient?.cacheKey ?? "",
        ].joined(separator: "|")
        let image = StudioCompositorImageCache.shared.image(for: key, in: .annotation) {
            guard let context = bitmap.makeContext() else { return nil }
            if line.hasEffect {
                let path = CGMutablePath()
                path.move(to: start)
                path.addLine(to: end)
                Self.drawInk(line, in: context, path: path, stroke: CGFloat(line.stroke), from: end, to: start)
                return context.makeImage().map { CIImage(cgImage: $0) }
            }
            context.setStrokeColor(Self.annotationColor(line.fill))
            context.setLineWidth(CGFloat(line.stroke))
            context.setLineCap(.round)
            context.move(to: start)
            context.addLine(to: end)
            context.strokePath()
            return context.makeImage().map { CIImage(cgImage: $0) }
        }
        return image.map { bitmap.placed($0, renderSize: renderSize) }
    }

    /// A mouse pointer: its outline filled and then stroked, with its shadow under both as one.
    /// The shadow keeps its direction on the picture whichever way the pointer is turned.
    private func pointerImage(_ pointer: StudioResolvedAnnotation, renderSize: CGSize) -> CIImage? {
        let bounds = StudioAnnotationGeometry.pointerBounds(anchor: pointer.anchor, style: pointer.pointerStyle, side: pointer.pointerSide)
        let width = pointer.stroke
        let reach = pointer.shadow ? width * 6 : width
        guard pointer.pointerSide > 0, let bitmap = AnnotationBitmap(
            minX: bounds.x - reach,
            minY: bounds.y - reach,
            maxX: bounds.maxX + reach,
            maxY: bounds.maxY + reach,
            renderSize: renderSize,
            annotation: pointer
        ) else {
            return nil
        }

        let corners = StudioAnnotationGeometry.pointerOutline(anchor: pointer.anchor, style: pointer.pointerStyle, side: pointer.pointerSide)
            .map { bitmap.point($0) }
        guard let first = corners.first else { return nil }
        let key = [
            "pointer", pointer.fill, pointer.textColor, "\(pointer.shadow)", bitmap.key(pointer.rotation),
            "\(Int(bitmap.width))x\(Int(bitmap.height))", bitmap.key(width),
            corners.map { "\(bitmap.key(Double($0.x))),\(bitmap.key(Double($0.y)))" }.joined(separator: ";"),
        ].joined(separator: "|")
        let image = StudioCompositorImageCache.shared.image(for: key, in: .annotation) {
            guard let context = bitmap.makeContext() else { return nil }
            let path = CGMutablePath()
            path.move(to: first)
            for corner in corners.dropFirst() { path.addLine(to: corner) }
            path.closeSubpath()

            if pointer.shadow {
                // Moved down and right on the picture: the pointer is drawn unturned and turned after.
                let local = StudioAnnotationGeometry.rotate(
                    StudioAnnotationPoint(x: width, y: width),
                    around: StudioAnnotationPoint(x: 0, y: 0),
                    degrees: -pointer.rotation
                )
                context.setShadow(
                    offset: CGSize(width: CGFloat(local.x), height: -CGFloat(local.y)),
                    blur: CGFloat(width * 2),
                    color: CGColor(srgbRed: 0, green: 0, blue: 0, alpha: CGFloat(StudioAnnotationGeometry.pointerShadowOpacity))
                )
                context.beginTransparencyLayer(auxiliaryInfo: nil)
            }
            context.setFillColor(Self.annotationColor(pointer.fill))
            context.addPath(path)
            context.fillPath()
            context.setStrokeColor(Self.annotationColor(pointer.textColor))
            context.setLineWidth(CGFloat(width))
            context.setLineJoin(.round)
            context.addPath(path)
            context.strokePath()
            if pointer.shadow { context.endTransparencyLayer() }
            return context.makeImage().map { CIImage(cgImage: $0) }
        }
        return image.map { bitmap.placed($0, renderSize: renderSize) }
    }

    /// Where the box of a callout or a text goes on the canvas, measured as it is drawn. The preview
    /// asks too, so that what can be taken hold of is what is on the picture.
    static func annotationBoxLayout(_ annotation: StudioResolvedAnnotation, canvasWidth: Double, canvasHeight: Double) -> StudioAnnotationBox {
        let measured = StudioCompositorImageCache.shared.textSize(
            for: "\(annotation.font)|\(annotation.maxTextWidth)|\(annotation.text)"
        ) {
            CTFramesetterSuggestFrameSizeWithConstraints(
                annotationFramesetter(annotation),
                CFRange(location: 0, length: 0),
                nil,
                CGSize(width: annotation.maxTextWidth, height: .greatestFiniteMagnitude),
                nil
            )
        }

        // A pixel of room, so that the frame does not wrap what was measured to fit.
        return StudioAnnotationGeometry.layoutBox(
            annotation,
            textWidth: Double(measured.width).rounded(.up) + 1,
            textHeight: Double(measured.height).rounded(.up) + 1,
            canvasWidth: canvasWidth,
            canvasHeight: canvasHeight
        )
    }

    private func annotationBoxImage(_ annotation: StudioResolvedAnnotation, renderSize: CGSize) -> CIImage? {
        let placed = Self.annotationBoxLayout(annotation, canvasWidth: Double(renderSize.width), canvasHeight: Double(renderSize.height))
        let box = placed.box
        let outline = StudioAnnotationGeometry.calloutOutline(annotation, box: box)
        let hasPointer = placed.pointer != nil || outline != nil
        guard let bitmap = AnnotationBitmap(
            minX: hasPointer ? min(box.x, annotation.anchor.x) : box.x,
            minY: hasPointer ? min(box.y, annotation.anchor.y) : box.y,
            maxX: hasPointer ? max(box.maxX, annotation.anchor.x) : box.maxX,
            maxY: hasPointer ? max(box.maxY, annotation.anchor.y) : box.maxY,
            renderSize: renderSize,
            annotation: annotation
        ) else {
            return nil
        }

        let boxRect = bitmap.rect(box)
        let textRect = bitmap.rect(placed.textRect)
        var key = [
            "box", annotation.fill, annotation.textColor, annotation.text, bitmap.key(annotation.font), bitmap.key(annotation.radius),
            bitmap.key(annotation.fillOpacity), annotation.effect?.rawValue ?? "",
            "\(Int(bitmap.width))x\(Int(bitmap.height))",
            bitmap.key(Double(boxRect.minX)), bitmap.key(Double(boxRect.minY)),
            bitmap.key(Double(boxRect.width)), bitmap.key(Double(boxRect.height)),
        ]
        var triangle: [CGPoint]?
        if let pointer = placed.pointer, outline == nil {
            let tip = bitmap.point(annotation.anchor)
            let a = bitmap.point(pointer.a)
            let b = bitmap.point(pointer.b)

            // A pixel into the box, so that no seam shows between the two.
            let middleX = Double(a.x + b.x) / 2 - Double(tip.x)
            let middleY = Double(a.y + b.y) / 2 - Double(tip.y)
            let length = max(1, (middleX * middleX + middleY * middleY).squareRoot())
            let inX = CGFloat(middleX / length)
            let inY = CGFloat(middleY / length)
            triangle = [tip, CGPoint(x: a.x + inX, y: a.y + inY), CGPoint(x: b.x + inX, y: b.y + inY)]
            key += [tip, a, b].flatMap { [bitmap.key(Double($0.x)), bitmap.key(Double($0.y))] }
        }

        // The outline of an oval or a thought callout is made on the canvas, y down, as the screenshot
        // editor makes it, and turned over to the bitmap's y up.
        var turnedOutline: CGPath?
        if let outline {
            var turnOver = CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: CGFloat(-bitmap.originX), ty: CGFloat(bitmap.height + bitmap.originY))
            turnedOutline = outline.copy(using: &turnOver)
            let tip = bitmap.point(annotation.anchor)
            key += [annotation.calloutShape.rawValue, bitmap.key(Double(tip.x)), bitmap.key(Double(tip.y))]
        }

        let image = StudioCompositorImageCache.shared.image(for: key.joined(separator: "|"), in: .annotation) {
            guard let context = bitmap.makeContext() else { return nil }
            context.setFillColor(Self.annotationColor(annotation.fill))
            if let triangle, let first = triangle.first {
                context.move(to: first)
                triangle.dropFirst().forEach { context.addLine(to: $0) }
                context.closePath()
                context.fillPath()
            }
            // Only a text box can be see-through, and it has no pointer to show through it.
            if annotation.fillOpacity > 0, annotation.effect != nil {
                context.saveGState()
                context.setAlpha(CGFloat(annotation.fillOpacity))
                context.beginTransparencyLayer(auxiliaryInfo: nil)
                Self.drawInk(annotation, in: context, path: turnedOutline ?? cgPath(for: boxRect, radius: annotation.radius, shape: .roundedRectangle),
                             from: CGPoint(x: boxRect.minX, y: boxRect.maxY), to: CGPoint(x: boxRect.maxX, y: boxRect.minY))
                context.endTransparencyLayer()
                context.restoreGState()
            } else if annotation.fillOpacity > 0 {
                let fill = Self.annotationColor(annotation.fill)
                context.setFillColor(annotation.fillOpacity < 1
                    ? fill.copy(alpha: fill.alpha * CGFloat(annotation.fillOpacity)) ?? fill
                    : fill)
                context.addPath(turnedOutline ?? cgPath(for: boxRect, radius: annotation.radius, shape: .roundedRectangle))
                context.fillPath()
            }

            context.textMatrix = .identity
            let frame = CTFramesetterCreateFrame(
                Self.annotationFramesetter(annotation),
                CFRange(location: 0, length: 0),
                CGPath(rect: textRect, transform: nil),
                nil
            )
            CTFrameDraw(frame, context)
            return context.makeImage().map { CIImage(cgImage: $0) }
        }
        return image.map { bitmap.placed($0, renderSize: renderSize) }
    }

    private static func annotationFramesetter(_ annotation: StudioResolvedAnnotation) -> CTFramesetter {
        let size = CGFloat(annotation.font)
        let font = CTFontCreateUIFontForLanguage(.emphasizedSystem, size, nil)
            ?? CTFontCreateWithName("Helvetica-Bold" as CFString, size, nil)
        var alignment = CTTextAlignment.center
        let paragraph = withUnsafeBytes(of: &alignment) { bytes -> CTParagraphStyle in
            var setting = CTParagraphStyleSetting(spec: .alignment, valueSize: bytes.count, value: bytes.baseAddress!)
            return CTParagraphStyleCreate(&setting, 1)
        }
        let attributes: [NSAttributedString.Key: Any] = [
            kCTFontAttributeName as NSAttributedString.Key: font,
            kCTForegroundColorAttributeName as NSAttributedString.Key: annotationColor(annotation.textColor),
            kCTParagraphStyleAttributeName as NSAttributedString.Key: paragraph,
        ]
        return CTFramesetterCreateWithAttributedString(NSAttributedString(string: annotation.text, attributes: attributes))
    }

    /// Where an emoji's text goes on the canvas, measured as it is drawn. The preview asks too.
    static func annotationEmojiLayout(_ annotation: StudioResolvedAnnotation, canvasWidth: Double, canvasHeight: Double) -> StudioRect {
        let measured = StudioCompositorImageCache.shared.textSize(for: "emoji|\(annotation.font)|\(annotation.text)") {
            CTFramesetterSuggestFrameSizeWithConstraints(
                emojiFramesetter(annotation),
                CFRange(location: 0, length: 0),
                nil,
                CGSize(width: CGFloat.greatestFiniteMagnitude, height: .greatestFiniteMagnitude),
                nil
            )
        }
        // A pixel of room, so that the frame does not wrap what was measured to fit.
        return StudioAnnotationGeometry.layoutEmoji(
            annotation,
            textWidth: Double(measured.width).rounded(.up) + 1,
            textHeight: Double(measured.height).rounded(.up) + 1,
            canvasWidth: canvasWidth,
            canvasHeight: canvasHeight
        )
    }

    /// An emoji in the color emoji font, with its soft shadow under it when it has one.
    private func emojiImage(_ annotation: StudioResolvedAnnotation, renderSize: CGSize) -> CIImage? {
        let placed = Self.annotationEmojiLayout(annotation, canvasWidth: Double(renderSize.width), canvasHeight: Double(renderSize.height))
        let offset = annotation.shadow ? StudioAnnotationGeometry.emojiShadowOffset(font: annotation.font) : 0
        let sigma = annotation.shadow ? StudioAnnotationGeometry.emojiShadowSigma(font: annotation.font) : 0
        let reach = sigma * 3
        guard placed.width > 0, placed.height > 0, let bitmap = AnnotationBitmap(
            minX: placed.x - reach,
            minY: placed.y - reach,
            maxX: placed.maxX + reach,
            maxY: placed.maxY + offset + reach,
            renderSize: renderSize,
            annotation: annotation
        ) else {
            return nil
        }

        let textRect = bitmap.rect(placed)
        let key = [
            "emoji", annotation.text, bitmap.key(annotation.font), "\(annotation.shadow)",
            "\(Int(bitmap.width))x\(Int(bitmap.height))",
            bitmap.key(Double(textRect.minX)), bitmap.key(Double(textRect.minY)),
            bitmap.key(Double(textRect.width)), bitmap.key(Double(textRect.height)),
        ].joined(separator: "|")
        let image = StudioCompositorImageCache.shared.image(for: key, in: .annotation) {
            guard let context = bitmap.makeContext() else { return nil }
            if annotation.shadow {
                // Core Graphics blurs a shadow by about twice its standard deviation, and its y is up.
                context.setShadow(
                    offset: CGSize(width: 0, height: -CGFloat(offset)),
                    blur: CGFloat(sigma * 2),
                    color: CGColor(srgbRed: 0, green: 0, blue: 0, alpha: CGFloat(StudioAnnotationGeometry.emojiShadowOpacity))
                )
            }
            context.textMatrix = .identity
            let frame = CTFramesetterCreateFrame(
                Self.emojiFramesetter(annotation),
                CFRange(location: 0, length: 0),
                CGPath(rect: textRect, transform: nil),
                nil
            )
            CTFrameDraw(frame, context)
            return context.makeImage().map { CIImage(cgImage: $0) }
        }
        return image.map { bitmap.placed($0, renderSize: renderSize) }
    }

    private static func emojiFramesetter(_ annotation: StudioResolvedAnnotation) -> CTFramesetter {
        // Apple Color Emoji draws its glyphs in color; what it lacks comes from the system's fallback fonts.
        let font = CTFontCreateWithName("AppleColorEmoji" as CFString, CGFloat(annotation.font), nil)
        var alignment = CTTextAlignment.center
        let paragraph = withUnsafeBytes(of: &alignment) { bytes -> CTParagraphStyle in
            var setting = CTParagraphStyleSetting(spec: .alignment, valueSize: bytes.count, value: bytes.baseAddress!)
            return CTParagraphStyleCreate(&setting, 1)
        }
        let attributes: [NSAttributedString.Key: Any] = [
            kCTFontAttributeName as NSAttributedString.Key: font,
            kCTForegroundColorAttributeName as NSAttributedString.Key: CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1),
            kCTParagraphStyleAttributeName as NSAttributedString.Key: paragraph,
        ]
        return CTFramesetterCreateWithAttributedString(NSAttributedString(string: annotation.text, attributes: attributes))
    }

    // MARK: - Cached Images

    /// The shape mask moved onto `rect`, or nil for a plain rectangle, which needs no mask.
    private func translatedMask(
        for rect: StudioRect,
        radius: Double,
        shape: StudioCameraShape,
        renderSize: CGSize
    ) -> CIImage? {
        guard shape != .rectangle else { return nil }
        let layerSize = roundedSize(for: rect)
        guard let mask = maskAtOrigin(size: layerSize, radius: radius, shape: shape) else { return nil }
        let destination = StudioRenderGeometry.ciRect(forTopLeftRect: rect, renderSize: renderSize)
        return mask.transformed(by: CGAffineTransform(translationX: destination.minX, y: destination.minY))
    }

    /// Masks are built at the origin and moved into place when drawn, so dragging a layer reuses them.
    private func maskAtOrigin(size: CGSize, radius: Double, shape: StudioCameraShape) -> CIImage? {
        let key = "\(shape.rawValue)-\(cacheSizeKey(size))-\(Int(rounded(radius)))"
        return StudioCompositorImageCache.shared.image(for: key, in: .mask) {
            shapeImage(
                size: size,
                radius: radius,
                shape: shape,
                fillColor: CGColor(red: 1, green: 1, blue: 1, alpha: 1),
                strokeColor: nil,
                lineWidth: 0
            )
        }
    }

    private func blurredShadowMask(
        size: CGSize,
        radius: Double,
        shape: StudioCameraShape,
        blur: Double
    ) -> CIImage? {
        guard let mask = maskAtOrigin(size: size, radius: radius, shape: shape) else { return nil }
        let roundedBlur = rounded(blur)
        guard roundedBlur > 0 else { return mask }
        let key = "\(shape.rawValue)-\(cacheSizeKey(size))-\(Int(rounded(radius)))-\(Int(roundedBlur))"
        return StudioCompositorImageCache.shared.image(for: key, in: .shadow) {
            mask.applyingFilter("CIGaussianBlur", parameters: [kCIInputRadiusKey: roundedBlur])
        }
    }

    private func borderImage(
        size: CGSize,
        radius: Double,
        shape: StudioCameraShape,
        width: Double,
        color: String
    ) -> CIImage? {
        let strokeWidth = max(1, rounded(width))
        let key = "\(shape.rawValue)-\(cacheSizeKey(size))-\(Int(rounded(radius)))-\(Int(strokeWidth))-\(color)"
        return StudioCompositorImageCache.shared.image(for: key, in: .border) {
            shapeImage(
                size: size,
                radius: radius,
                shape: shape,
                fillColor: nil,
                strokeColor: cgColor(color, alpha: 1),
                lineWidth: strokeWidth
            )
        }
    }

    /// The same badge normal recordings get, drawn once per render size on a transparent canvas.
    private func brandingLayer(renderSize: CGSize) -> CIImage {
        let extent = CGRect(origin: .zero, size: renderSize)
        let transparent = CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 0)).cropped(to: extent)
        let branded = StudioCompositorImageCache.shared.image(for: cacheSizeKey(renderSize), in: .branding) {
            BrandingOverlayProcessor.applyBranding(to: transparent, renderSize: renderSize).cropped(to: extent)
        }
        return branded ?? transparent
    }

    /// A caption's picture, in its place. A caption shows for many frames, and is drawn once.
    private func captionLayer(_ text: String, overlay: StudioCaptionOverlay, language: String?, renderSize: CGSize) -> CIImage? {
        let key = [
            cacheSizeKey(renderSize),
            overlay.size.rawValue,
            overlay.position.rawValue,
            overlay.appearance.rawValue,
            language ?? "",
            text,
        ].joined(separator: "|")
        return StudioCompositorImageCache.shared.image(for: key, in: .caption) {
            StudioCaptionPainter.picture(
                text: text,
                overlay: overlay,
                language: language,
                canvasWidth: Int(renderSize.width),
                canvasHeight: Int(renderSize.height)
            ).map { picture in
                CIImage(cgImage: picture.image)
                    .transformed(by: CGAffineTransform(translationX: 0, y: CGFloat(picture.originY)))
            }
        }
    }

    /// Decodes the background image once, upright and no larger than a 4K canvas needs. The file's
    /// modification date is part of the key so a replaced image with the same name is picked up.
    private func backgroundImage(at url: URL) -> CIImage? {
        let modified = (try? url.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate
        let key = "\(url.standardizedFileURL.path)|\(modified?.timeIntervalSince1970 ?? 0)"
        return StudioCompositorImageCache.shared.image(for: key, in: .background) {
            let options: [CFString: Any] = [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceThumbnailMaxPixelSize: Self.backgroundImageMaxPixelSize,
                kCGImageSourceShouldCacheImmediately: true,
            ]
            guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
                  let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else {
                return nil
            }
            return CIImage(cgImage: image)
        }
    }

    // MARK: - Image Drawing Helpers

    /// The shapes of one click highlight drawn in `color`, in canvas pixels with y down, as an image
    /// in place on the canvas. Each shape has its own opacity; the color's own alpha is not used.
    private func clickEffectImage(_ effect: StudioRenderClickEffect, color: String, renderSize: CGSize) -> CIImage? {
        guard let reach = effect.reach else { return nil }
        let visible = reach.intersection(CGRect(origin: .zero, size: renderSize))
        guard !visible.isNull, visible.width > 0, visible.height > 0 else { return nil }
        let minX = visible.minX.rounded(.down)
        let minY = visible.minY.rounded(.down)
        let maxX = visible.maxX.rounded(.up)
        let maxY = visible.maxY.rounded(.up)
        let pixelWidth = maxX - minX
        let pixelHeight = maxY - minY
        guard pixelWidth.isFinite, pixelHeight.isFinite, pixelWidth >= 1, pixelHeight >= 1,
              pixelWidth <= 8192, pixelHeight <= 8192 else { return nil }
        guard let context = CGContext(
            data: nil,
            width: Int(pixelWidth),
            height: Int(pixelHeight),
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        ) else {
            return nil
        }
        // Turn the context so shapes are placed in canvas pixels with y down. A positive rotation
        // then turns clockwise on screen.
        context.translateBy(x: 0, y: pixelHeight)
        context.scaleBy(x: 1, y: -1)
        context.translateBy(x: -minX, y: -minY)

        let base = Self.colorComponents(color)
        let red = Double(base?.r ?? 1)
        let green = Double(base?.g ?? 1)
        let blue = Double(base?.b ?? 1)
        func tint(opacity: Double, hue: Double = 0) -> CGColor {
            let shade = StudioRenderGeometry.hueRotated(red: red, green: green, blue: blue, byDegrees: hue)
            return CGColor(red: CGFloat(shade.red), green: CGFloat(shade.green), blue: CGFloat(shade.blue), alpha: CGFloat(opacity))
        }
        func circle(_ center: CGPoint, _ radius: Double) -> CGRect {
            let extent = CGFloat(radius)
            return CGRect(x: center.x - extent, y: center.y - extent, width: extent * 2, height: extent * 2)
        }
        for primitive in effect.primitives {
            switch primitive {
            case .ring(let center, let radius, let strokeWidth, let opacity):
                guard strokeWidth > 0, radius >= 0 else { continue }
                context.setStrokeColor(tint(opacity: opacity))
                context.setLineWidth(CGFloat(strokeWidth))
                context.strokeEllipse(in: circle(center, radius))
            case .disc(let center, let radius, let opacity):
                guard radius > 0 else { continue }
                context.setFillColor(tint(opacity: opacity))
                context.fillEllipse(in: circle(center, radius))
            case .line(let from, let to, let strokeWidth, let opacity):
                guard strokeWidth > 0 else { continue }
                context.setStrokeColor(tint(opacity: opacity))
                context.setLineWidth(CGFloat(strokeWidth))
                context.setLineCap(.round)
                context.move(to: from)
                context.addLine(to: to)
                context.strokePath()
            case .chip(let center, let width, let height, let rotation, let opacity, let hue):
                guard width > 0, height > 0 else { continue }
                let halfWidth = CGFloat(width) / 2
                let halfHeight = CGFloat(height) / 2
                context.saveGState()
                context.translateBy(x: center.x, y: center.y)
                context.rotate(by: CGFloat(rotation))
                context.setFillColor(tint(opacity: opacity, hue: hue))
                context.fill(CGRect(x: -halfWidth, y: -halfHeight, width: halfWidth * 2, height: halfHeight * 2))
                context.restoreGState()
            }
        }
        guard let cgImage = context.makeImage() else { return nil }
        return CIImage(cgImage: cgImage).transformed(by: CGAffineTransform(
            translationX: CGFloat(minX),
            y: renderSize.height - CGFloat(maxY)
        ))
    }

    /// A filled or stroked shape at the origin, white or colored on a transparent background.
    private func shapeImage(
        size: CGSize,
        radius: Double,
        shape: StudioCameraShape,
        fillColor: CGColor?,
        strokeColor: CGColor?,
        lineWidth: Double
    ) -> CIImage? {
        let width = Double(size.width).rounded(.up)
        let height = Double(size.height).rounded(.up)
        guard width.isFinite, height.isFinite, width <= 16384, height <= 16384 else { return nil }
        let pixelWidth = max(1, Int(width))
        let pixelHeight = max(1, Int(height))
        guard let context = CGContext(
            data: nil,
            width: pixelWidth,
            height: pixelHeight,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else {
            return nil
        }

        let inset: Double = strokeColor == nil ? 0 : max(0, lineWidth / 2)
        let rect = CGRect(
            x: inset,
            y: inset,
            width: max(0, Double(pixelWidth) - inset * 2),
            height: max(0, Double(pixelHeight) - inset * 2)
        )
        context.addPath(cgPath(for: rect, radius: max(0, radius - inset), shape: shape))
        if let fillColor {
            context.setFillColor(fillColor)
            context.fillPath()
        } else if let strokeColor {
            context.setStrokeColor(strokeColor)
            context.setLineWidth(CGFloat(lineWidth))
            context.strokePath()
        }
        guard let cgImage = context.makeImage() else { return nil }
        return CIImage(cgImage: cgImage)
    }

    private func cgPath(for rect: CGRect, radius: Double, shape: StudioCameraShape) -> CGPath {
        switch shape {
        case .circle:
            return CGPath(ellipseIn: rect, transform: nil)
        case .roundedRectangle:
            let limit = Double(min(rect.width, rect.height)) / 2
            let clampedRadius = CGFloat(max(0, min(radius, limit)))
            return CGPath(roundedRect: rect, cornerWidth: clampedRadius, cornerHeight: clampedRadius, transform: nil)
        case .squircle:
            let path = CGMutablePath()
            let points = StudioRenderGeometry.squirclePoints(
                in: StudioRect(
                    x: Double(rect.minX),
                    y: Double(rect.minY),
                    width: Double(rect.width),
                    height: Double(rect.height)
                ),
                pointCount: 96
            )
            if let first = points.first {
                path.move(to: first)
                for point in points.dropFirst() {
                    path.addLine(to: point)
                }
                path.closeSubpath()
            }
            return path
        case .rectangle:
            return CGPath(rect: rect, transform: nil)
        }
    }

    private func aspectFill(_ image: CIImage, in extent: CGRect) -> CIImage {
        guard image.extent.width > 0, image.extent.height > 0, extent.width > 0, extent.height > 0 else {
            return CIImage(color: .black).cropped(to: extent)
        }
        let scale = max(extent.width / image.extent.width, extent.height / image.extent.height)
        let scaled = CGSize(width: image.extent.width * scale, height: image.extent.height * scale)
        return image
            .transformed(by: CGAffineTransform(translationX: -image.extent.minX, y: -image.extent.minY))
            .transformed(by: CGAffineTransform(scaleX: scale, y: scale))
            .transformed(by: CGAffineTransform(
                translationX: extent.minX + (extent.width - scaled.width) / 2,
                y: extent.minY + (extent.height - scaled.height) / 2
            ))
            .cropped(to: extent)
    }

    // MARK: - Colors and Sizes

    private func ciColor(_ hex: String, fallback: CIColor) -> CIColor {
        guard let components = Self.colorComponents(hex) else { return fallback }
        return CIColor(red: components.r, green: components.g, blue: components.b, alpha: components.a)
    }

    /// A color of an annotation, which the format says is sRGB. `cgColor(_:alpha:)` makes Generic RGB
    /// colors, which come out shifted: #FF0000 draws as #FF2600.
    private static func annotationColor(_ hex: String) -> CGColor {
        let components = Self.colorComponents(hex)
        return CGColor(
            srgbRed: components?.r ?? 1,
            green: components?.g ?? 1,
            blue: components?.b ?? 1,
            alpha: components?.a ?? 1
        )
    }

    private func cgColor(_ hex: String, alpha: CGFloat) -> CGColor {
        let components = Self.colorComponents(hex)
        return CGColor(
            red: components?.r ?? 1,
            green: components?.g ?? 1,
            blue: components?.b ?? 1,
            alpha: alpha * (components?.a ?? 1)
        )
    }

    /// Parses `#RRGGBB` or `#RRGGBBAA`.
    private static func colorComponents(_ hex: String) -> (r: CGFloat, g: CGFloat, b: CGFloat, a: CGFloat)? {
        var value = hex.trimmingCharacters(in: .whitespacesAndNewlines)
        if value.hasPrefix("#") {
            value.removeFirst()
        }
        guard value.count == 6 || value.count == 8,
              let integer = UInt64(value, radix: 16) else {
            return nil
        }
        if value.count == 8 {
            return (
                r: CGFloat((integer >> 24) & 0xFF) / 255,
                g: CGFloat((integer >> 16) & 0xFF) / 255,
                b: CGFloat((integer >> 8) & 0xFF) / 255,
                a: CGFloat(integer & 0xFF) / 255
            )
        }
        return (
            r: CGFloat((integer >> 16) & 0xFF) / 255,
            g: CGFloat((integer >> 8) & 0xFF) / 255,
            b: CGFloat(integer & 0xFF) / 255,
            a: 1
        )
    }

    /// The rectangle with its edges moved to the nearest whole pixel.
    private func pixelAligned(_ rect: StudioRect) -> StudioRect {
        let minX = rect.x.rounded()
        let minY = rect.y.rounded()
        let maxX = (rect.x + rect.width).rounded()
        let maxY = (rect.y + rect.height).rounded()
        return StudioRect(x: minX, y: minY, width: max(1, maxX - minX), height: max(1, maxY - minY))
    }

    private func roundedSize(for rect: StudioRect) -> CGSize {
        CGSize(width: max(1, rounded(rect.width)), height: max(1, rounded(rect.height)))
    }

    private func rounded(_ value: Double) -> Double {
        value.rounded()
    }

    private func cacheSizeKey(_ size: CGSize) -> String {
        "\(Int(Double(size.width).rounded()))x\(Int(Double(size.height).rounded()))"
    }
}

private extension StudioRenderAffineTransform {
    var cgAffineTransform: CGAffineTransform {
        CGAffineTransform(
            a: CGFloat(a),
            b: CGFloat(b),
            c: CGFloat(c),
            d: CGFloat(d),
            tx: CGFloat(tx),
            ty: CGFloat(ty)
        )
    }
}