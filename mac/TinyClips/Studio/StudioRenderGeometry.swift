import Foundation

// MARK: - Render Geometry


struct StudioRenderClickRing: Equatable, Sendable {
    var center: CGPoint
    var radius: Double
    var strokeWidth: Double
    var opacity: Double
}

/// One shape of a click highlight, in canvas pixels with y down. The effect is drawn in the click
/// color; `opacity` is how much of it shows.
enum StudioRenderClickPrimitive: Equatable, Sendable {
    /// A stroked circle.
    case ring(center: CGPoint, radius: Double, strokeWidth: Double, opacity: Double)
    /// A filled circle.
    case disc(center: CGPoint, radius: Double, opacity: Double)
    /// A line with round ends.
    case line(from: CGPoint, to: CGPoint, strokeWidth: Double, opacity: Double)
    /// A filled rectangle turned clockwise on screen by `rotation` radians, in the click color with
    /// its hue turned by `hue` degrees.
    case chip(center: CGPoint, width: Double, height: Double, rotation: Double, opacity: Double, hue: Double)

    var opacity: Double {
        switch self {
        case .ring(_, _, _, let opacity): return opacity
        case .disc(_, _, let opacity): return opacity
        case .line(_, _, _, let opacity): return opacity
        case .chip(_, _, _, _, let opacity, _): return opacity
        }
    }

    /// Whether the shape shows: it has some opacity, every number in it is finite and a ring or
    /// line has a stroke.
    var isDrawable: Bool {
        guard opacity > 1e-12 else { return false }
        switch self {
        case .ring(let center, let radius, let strokeWidth, _):
            return center.x.isFinite && center.y.isFinite && radius.isFinite && strokeWidth.isFinite && strokeWidth > 0
        case .disc(let center, let radius, _):
            return center.x.isFinite && center.y.isFinite && radius.isFinite
        case .line(let from, let to, let strokeWidth, _):
            return from.x.isFinite && from.y.isFinite && to.x.isFinite && to.y.isFinite
                && strokeWidth.isFinite && strokeWidth > 0
        case .chip(let center, let width, let height, let rotation, _, let hue):
            return center.x.isFinite && center.y.isFinite && width.isFinite && height.isFinite
                && rotation.isFinite && hue.isFinite
        }
    }

    /// The canvas pixels the shape can touch.
    var reach: CGRect {
        switch self {
        case .ring(let center, let radius, let strokeWidth, _):
            let extent = max(0, radius) + max(0, strokeWidth) / 2
            return Self.square(around: center, extent: extent)
        case .disc(let center, let radius, _):
            return Self.square(around: center, extent: max(0, radius))
        case .line(let from, let to, let strokeWidth, _):
            let half = max(0, strokeWidth) / 2
            let minX = Double(min(from.x, to.x)) - half
            let minY = Double(min(from.y, to.y)) - half
            let maxX = Double(max(from.x, to.x)) + half
            let maxY = Double(max(from.y, to.y)) + half
            return CGRect(x: minX, y: minY, width: maxX - minX, height: maxY - minY)
        case .chip(let center, let width, let height, _, _, _):
            let extent = (max(0, width) * max(0, width) + max(0, height) * max(0, height)).squareRoot() / 2
            return Self.square(around: center, extent: extent)
        }
    }

    private static func square(around center: CGPoint, extent: Double) -> CGRect {
        CGRect(x: Double(center.x) - extent, y: Double(center.y) - extent, width: extent * 2, height: extent * 2)
    }
}

/// A click highlight at one moment: the shapes to draw, in the order to draw them.
struct StudioRenderClickEffect: Equatable, Sendable {
    var style: StudioClickStyle
    var primitives: [StudioRenderClickPrimitive]

    /// The canvas pixels the effect can touch, a pixel wider on every side, or nil when it draws
    /// nothing.
    var reach: CGRect? {
        var combined: CGRect?
        for primitive in primitives {
            let box = primitive.reach
            combined = combined.map { $0.union(box) } ?? box
        }
        return combined?.insetBy(dx: -1, dy: -1)
    }
}

struct StudioRenderAffineTransform: Equatable, Sendable {
    var a: Double
    var b: Double
    var c: Double
    var d: Double
    var tx: Double
    var ty: Double

    static let identity = StudioRenderAffineTransform(a: 1, b: 0, c: 0, d: 1, tx: 0, ty: 0)

    static func translation(x: Double, y: Double) -> StudioRenderAffineTransform {
        StudioRenderAffineTransform(a: 1, b: 0, c: 0, d: 1, tx: x, ty: y)
    }

    static func scale(x: Double, y: Double) -> StudioRenderAffineTransform {
        StudioRenderAffineTransform(a: x, b: 0, c: 0, d: y, tx: 0, ty: 0)
    }

    func concatenating(_ other: StudioRenderAffineTransform) -> StudioRenderAffineTransform {
        StudioRenderAffineTransform(
            a: a * other.a + b * other.c,
            b: a * other.b + b * other.d,
            c: c * other.a + d * other.c,
            d: c * other.b + d * other.d,
            tx: tx * other.a + ty * other.c + other.tx,
            ty: tx * other.b + ty * other.d + other.ty
        )
    }

    func applying(to point: CGPoint) -> CGPoint {
        CGPoint(
            x: point.x * a + point.y * c + tx,
            y: point.x * b + point.y * d + ty
        )
    }
}

enum StudioRenderGeometry {
    /// AVFoundation's display transform uses a top-left origin; Core Image uses bottom-left.
    static func sourceOrientationTransform(
        preferred: StudioRenderAffineTransform,
        sourceSize: CGSize
    ) -> StudioRenderAffineTransform {
        let corners = [
            CGPoint.zero, CGPoint(x: sourceSize.width, y: 0),
            CGPoint(x: 0, y: sourceSize.height),
            CGPoint(x: sourceSize.width, y: sourceSize.height),
        ].map { preferred.applying(to: $0) }
        let minX = corners.map(\.x).min() ?? 0
        let maxY = corners.map(\.y).max() ?? 0
        return StudioRenderAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: sourceSize.height)
            .concatenating(preferred)
            .concatenating(StudioRenderAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: -minX, ty: maxY))
    }

    static func ciRect(forTopLeftRect rect: StudioRect, renderSize: CGSize) -> CGRect {
        CGRect(
            x: rect.x,
            y: Double(renderSize.height) - rect.y - rect.height,
            width: rect.width,
            height: rect.height
        )
    }

    static func ciPoint(forTopLeftPoint point: CGPoint, renderSize: CGSize) -> CGPoint {
        CGPoint(x: point.x, y: renderSize.height - point.y)
    }

    static func sourceCropRect(source: StudioRect, naturalSize: CGSize) -> CGRect {
        CGRect(
            x: source.x * naturalSize.width,
            y: (1 - source.y - source.height) * naturalSize.height,
            width: source.width * naturalSize.width,
            height: source.height * naturalSize.height
        )
    }

    static func sourceToDestinationTransform(
        sourceSize: CGSize,
        sourceCrop: StudioRect,
        destinationRect: StudioRect,
        renderSize: CGSize,
        mirrored: Bool
    ) -> StudioRenderAffineTransform {
        let crop = sourceCropRect(source: sourceCrop, naturalSize: sourceSize)
        guard crop.width > 0, crop.height > 0, destinationRect.width > 0, destinationRect.height > 0 else {
            return .identity
        }

        let destination = ciRect(forTopLeftRect: destinationRect, renderSize: renderSize)
        let scaleX = destination.width / crop.width
        let scaleY = destination.height / crop.height

        var transform = StudioRenderAffineTransform.translation(x: -crop.minX, y: -crop.minY)
        if mirrored {
            transform = transform
                .concatenating(.translation(x: -crop.width, y: 0))
                .concatenating(.scale(x: -1, y: 1))
        }
        return transform
            .concatenating(.scale(x: scaleX, y: scaleY))
            .concatenating(.translation(x: destination.minX, y: destination.minY))
    }

    static func squirclePoints(in rect: StudioRect, pointCount: Int = 96) -> [CGPoint] {
        let samples = max(8, pointCount)
        let a = rect.width / 2
        let b = rect.height / 2
        let centerX = rect.x + a
        let centerY = rect.y + b
        guard a > 0, b > 0 else { return [] }

        return (0..<samples).map { index in
            let theta = (Double(index) / Double(samples)) * 2 * Double.pi
            let cosTheta = cos(theta)
            let sinTheta = sin(theta)
            let x = centerX + a * signedPower(cosTheta, 2.0 / 5.0)
            let y = centerY + b * signedPower(sinTheta, 2.0 / 5.0)
            return CGPoint(x: x, y: y)
        }
    }

    static func activeClickRings(
        at sourceTime: Double,
        events: StudioEvents,
        frame: StudioResolvedFrame,
        overlay: StudioClickOverlay,
        screenSourceWidth: Int? = nil
    ) -> [StudioRenderClickRing] {
        guard overlay.enabled, let screen = frame.screen else { return [] }
        return events.clicks.compactMap {
            clickRing(
                for: $0,
                at: sourceTime,
                screen: screen,
                overlay: overlay,
                capture: events.capture,
                screenSourceWidth: screenSourceWidth
            )
        }
    }

    static func clickRing(
        for event: StudioClickEvent,
        at sourceTime: Double,
        screen: StudioResolvedScreen,
        overlay: StudioClickOverlay,
        capture: StudioCaptureInfo = StudioCaptureInfo(),
        screenSourceWidth: Int? = nil
    ) -> StudioRenderClickRing? {
        guard let placement = clickPlacement(
            for: event,
            at: sourceTime,
            screen: screen,
            overlay: overlay,
            capture: capture,
            screenSourceWidth: screenSourceWidth
        ) else { return nil }

        let progress = placement.progress
        let baseSize = max(0, overlay.size) * placement.pointScale
        let radius = (baseSize / 2.0) + (baseSize * 0.58 * progress)
        let opacity = max(0, (1 - progress) * StudioCanvasMath.clamped(overlay.opacity, 0, 1))
        return StudioRenderClickRing(
            center: placement.center,
            radius: radius,
            strokeWidth: max(0, overlay.strokeWidth) * placement.pointScale,
            opacity: opacity
        )
    }

    /// The click highlights on show at `sourceTime`, each as the shapes to draw.
    static func activeClickEffects(
        at sourceTime: Double,
        events: StudioEvents,
        frame: StudioResolvedFrame,
        overlay: StudioClickOverlay,
        screenSourceWidth: Int? = nil
    ) -> [StudioRenderClickEffect] {
        guard overlay.enabled, let screen = frame.screen else { return [] }
        return events.clicks.compactMap { event -> StudioRenderClickEffect? in
            guard let effect = clickEffect(
                for: event,
                at: sourceTime,
                screen: screen,
                overlay: overlay,
                capture: events.capture,
                screenSourceWidth: screenSourceWidth
            ) else { return nil }
            return effect.primitives.isEmpty ? nil : effect
        }
    }

    /// The highlight of one click in the style of `overlay`, or nil when the click is not on show.
    /// The click is on show under the same rules as a ring.
    static func clickEffect(
        for event: StudioClickEvent,
        at sourceTime: Double,
        screen: StudioResolvedScreen,
        overlay: StudioClickOverlay,
        capture: StudioCaptureInfo = StudioCaptureInfo(),
        screenSourceWidth: Int? = nil
    ) -> StudioRenderClickEffect? {
        guard let placement = clickPlacement(
            for: event,
            at: sourceTime,
            screen: screen,
            overlay: overlay,
            capture: capture,
            screenSourceWidth: screenSourceWidth
        ) else { return nil }

        let primitives = clickPrimitives(
            style: overlay.style,
            center: placement.center,
            progress: placement.progress,
            size: max(0, overlay.size) * placement.pointScale,
            strokeWidth: max(0, overlay.strokeWidth) * placement.pointScale,
            opacity: StudioCanvasMath.clamped(overlay.opacity, 0, 1),
            clickTime: event.t
        )
        return StudioRenderClickEffect(style: overlay.style, primitives: primitives)
    }

    /// Where a click is drawn, how far along it is (0 to 1) and `k` of section 6.7, or nil when it
    /// is not on show: it is over, it has not happened, or it is outside the visible source.
    private static func clickPlacement(
        for event: StudioClickEvent,
        at sourceTime: Double,
        screen: StudioResolvedScreen,
        overlay: StudioClickOverlay,
        capture: StudioCaptureInfo,
        screenSourceWidth: Int?
    ) -> (center: CGPoint, progress: Double, pointScale: Double)? {
        let duration = max(0, overlay.duration)
        guard duration > 0 else { return nil }
        let elapsed = sourceTime - event.t
        guard elapsed >= 0, elapsed <= duration else { return nil }

        let progress = elapsed / duration
        let source = screen.source
        guard source.width > 0, source.height > 0 else { return nil }

        let normalizedX = (event.x - source.x) / source.width
        let normalizedY = (event.y - source.y) / source.height
        guard normalizedX >= 0, normalizedX <= 1, normalizedY >= 0, normalizedY <= 1 else {
            return nil
        }

        let center = CGPoint(
            x: screen.rect.x + normalizedX * screen.rect.width,
            y: screen.rect.y + normalizedY * screen.rect.height
        )
        let pointScale = canvasPixelsPerCapturePoint(screen: screen, capture: capture, screenSourceWidth: screenSourceWidth)
        return (center, progress, pointScale)
    }

    /// The number of pieces a confetti click throws.
    static let confettiPieceCount = 14

    /// The shapes of a click highlight at `progress` (0 to 1) of its time (section 6.7).
    /// `size` and `strokeWidth` are in canvas pixels, `opacity` is 0 to 1 and `clickTime` is when
    /// the click happened, which seeds the confetti. A shape that shows nothing is left out.
    static func clickPrimitives(
        style: StudioClickStyle,
        center: CGPoint,
        progress: Double,
        size: Double,
        strokeWidth: Double,
        opacity: Double,
        clickTime: Double
    ) -> [StudioRenderClickPrimitive] {
        let p = progress
        let diameter = size
        let stroke = strokeWidth
        let alpha = opacity
        var made: [StudioRenderClickPrimitive] = []

        switch style {
        case .ring:
            made.append(.ring(
                center: center,
                radius: diameter / 2 + diameter * 0.58 * p,
                strokeWidth: stroke,
                opacity: (1 - p) * alpha
            ))
        case .ripple:
            for index in 0..<3 {
                let q = (p - 0.2 * Double(index)) / 0.6
                guard q >= 0, q <= 1 else { continue }
                made.append(.ring(
                    center: center,
                    radius: diameter * (0.15 + 0.7 * clickEaseOut(q)),
                    strokeWidth: stroke * (1 - 0.5 * q),
                    opacity: (1 - q) * alpha * (1 - 0.25 * Double(index))
                ))
            }
        case .pulse:
            made.append(.disc(
                center: center,
                radius: diameter * 0.5 * (0.4 + 0.8 * clickEaseOut(p)),
                opacity: (1 - p) * alpha * 0.55
            ))
        case .target:
            let radius = diameter * 0.5 * (1.5 - 0.9 * clickEaseOut(p))
            let fade = (1 - p * p) * alpha
            made.append(.ring(center: center, radius: radius, strokeWidth: stroke, opacity: fade))
            for index in 0..<4 {
                made.append(clickSpoke(
                    center: center,
                    angle: Double(index) * Double.pi / 2,
                    from: radius + stroke,
                    to: radius + stroke + diameter * 0.16,
                    strokeWidth: stroke,
                    opacity: fade
                ))
            }
            made.append(.disc(
                center: center,
                radius: max(stroke * 1.25, diameter * 0.05),
                opacity: alpha * min(1, 4 * p) * (1 - p)
            ))
        case .burst:
            let inner = diameter * 0.5 * (0.3 + 0.9 * clickEaseOut(p))
            let outer = inner + diameter * 0.28 * (1 - p)
            for index in 0..<8 {
                made.append(clickSpoke(
                    center: center,
                    angle: Double(index) * Double.pi / 4,
                    from: inner,
                    to: outer,
                    strokeWidth: stroke,
                    opacity: (1 - p) * alpha
                ))
            }
        case .confetti:
            let travel = clickEaseOut(p)
            let seed = confettiSeed(clickTime: clickTime)
            let pieces = Double(confettiPieceCount)
            let originX = Double(center.x)
            let originY = Double(center.y)
            for piece in 0..<confettiPieceCount {
                let angle = 2 * Double.pi * (Double(piece) + confettiRandom(seed: seed, piece: piece, slot: 0)) / pieces
                let distance = diameter * (0.5 + 0.9 * confettiRandom(seed: seed, piece: piece, slot: 1))
                let side = diameter * 0.14 * (0.7 + 0.9 * confettiRandom(seed: seed, piece: piece, slot: 2))
                let turn = 2 * Double.pi * confettiRandom(seed: seed, piece: piece, slot: 3)
                let spin = (confettiRandom(seed: seed, piece: piece, slot: 4) * 2 - 1) * 10
                made.append(.chip(
                    center: CGPoint(
                        x: originX + cos(angle) * distance * travel,
                        y: originY + sin(angle) * distance * travel + diameter * 0.8 * p * p
                    ),
                    width: side,
                    height: side * 0.5,
                    rotation: turn + spin * p,
                    opacity: (1 - p * p) * alpha,
                    hue: Double(piece % 6) * 60
                ))
            }
        }
        return made.filter { $0.isDrawable }
    }

    /// A line along `angle` (screen y points down) from `from` to `to` away from `center`.
    private static func clickSpoke(
        center: CGPoint,
        angle: Double,
        from: Double,
        to: Double,
        strokeWidth: Double,
        opacity: Double
    ) -> StudioRenderClickPrimitive {
        let dx = cos(angle)
        let dy = sin(angle)
        let originX = Double(center.x)
        let originY = Double(center.y)
        return .line(
            from: CGPoint(x: originX + dx * from, y: originY + dy * from),
            to: CGPoint(x: originX + dx * to, y: originY + dy * to),
            strokeWidth: strokeWidth,
            opacity: opacity
        )
    }

    /// `1 - (1 - x)^3`: fast at first, then settling.
    static func clickEaseOut(_ x: Double) -> Double {
        let remaining = 1 - x
        return 1 - remaining * remaining * remaining
    }

    /// The seed of a click's confetti: its time in milliseconds, rounded, from 0 up.
    static func confettiSeed(clickTime: Double) -> UInt32 {
        guard clickTime.isFinite else { return 0 }
        let milliseconds = (max(0, clickTime) * 1000).rounded(.toNearestOrAwayFromZero)
        return UInt32(min(milliseconds, Double(UInt32.max)))
    }

    /// `lowbias32`, a hash of 32 bits.
    static func lowbias32(_ value: UInt32) -> UInt32 {
        var x = value
        x ^= x >> 16
        x = x &* 0x7feb352d
        x ^= x >> 15
        x = x &* 0x846ca68b
        x ^= x >> 16
        return x
    }

    /// A number from 0 up to but not including 1 for one `slot` (0 to 4) of one confetti piece.
    static func confettiRandom(seed: UInt32, piece: Int, slot: Int) -> Double {
        let mix = UInt32(truncatingIfNeeded: piece * 8 + slot + 1) &* 0x9E3779B9
        return Double(lowbias32(seed ^ mix)) / 4_294_967_296
    }

    /// The color with its hue turned by `degrees`. Saturation and value stay, so a grey stays grey.
    static func hueRotated(
        red: Double,
        green: Double,
        blue: Double,
        byDegrees degrees: Double
    ) -> (red: Double, green: Double, blue: Double) {
        let top = max(red, green, blue)
        let delta = top - min(red, green, blue)
        guard delta > 0, degrees.isFinite else { return (red, green, blue) }

        let sextant: Double
        if top == red {
            sextant = ((green - blue) / delta).truncatingRemainder(dividingBy: 6)
        } else if top == green {
            sextant = (blue - red) / delta + 2
        } else {
            sextant = (red - green) / delta + 4
        }
        var hue = sextant * 60
        if hue < 0 { hue += 360 }
        var turned = (hue + degrees).truncatingRemainder(dividingBy: 360)
        if turned < 0 { turned += 360 }

        let position = turned / 60
        let middle = delta * (1 - abs(position.truncatingRemainder(dividingBy: 2) - 1))
        let base = top - delta
        let parts: (Double, Double, Double)
        switch min(5, Int(position)) {
        case 0: parts = (delta, middle, 0)
        case 1: parts = (middle, delta, 0)
        case 2: parts = (0, delta, middle)
        case 3: parts = (0, middle, delta)
        case 4: parts = (middle, 0, delta)
        default: parts = (delta, 0, middle)
        }
        return (parts.0 + base, parts.1 + base, parts.2 + base)
    }

    /// `k` of section 6.7: canvas pixels per point of the captured screen. Click rings and the
    /// pointer (section 6.11) are sized with it.
    static func canvasPixelsPerCapturePoint(
        screen: StudioResolvedScreen,
        capture: StudioCaptureInfo,
        screenSourceWidth: Int? = nil
    ) -> Double {
        let captureWidth = capture.width > 0 ? Double(capture.width) : Double(screenSourceWidth ?? 0)
        let sourceWidth = screenSourceWidth.map { max(1, Double($0)) } ?? max(1, captureWidth)
        let sourcePixelsPerCapturePoint = captureWidth > 0 ? sourceWidth / captureWidth : 1
        let visibleSourcePixels = max(1, sourceWidth * screen.source.width)
        let sourcePixelsPerCanvasPixel = visibleSourcePixels / max(screen.rect.width, 1)
        return max(0.000_001, capture.scale) * sourcePixelsPerCapturePoint / sourcePixelsPerCanvasPixel
    }

    static func clampedGradientDirectionDegrees(_ degrees: Double) -> Double {
        degrees.isFinite ? min(360, max(0, degrees)) : 45
    }

    static func gradientEndpoints(
        renderSize: CGSize,
        directionDegrees: Double = 45
    ) -> (start: CGPoint, end: CGPoint) {
        let width = Double(max(1, renderSize.width))
        let height = Double(max(1, renderSize.height))
        let degrees = clampedGradientDirectionDegrees(directionDegrees)
        let radians = degrees * .pi / 180
        let directionX = cos(radians)
        let directionY = sin(radians)
        let halfLength = (abs(directionX) * width + abs(directionY) * height) / 2
        let offsetX = directionX * halfLength
        let offsetY = directionY * halfLength
        // The stored angle follows the screenshot editor's top-left pixel space; Core Image's y-axis is reversed.
        return (
            start: CGPoint(x: CGFloat(width / 2 - offsetX), y: CGFloat(height / 2 + offsetY)),
            end: CGPoint(x: CGFloat(width / 2 + offsetX), y: CGFloat(height / 2 - offsetY))
        )
    }


    // MARK: - Private

    private static func signedPower(_ value: Double, _ exponent: Double) -> Double {
        let magnitude = pow(abs(value), exponent)
        return value < 0 ? -magnitude : magnitude
    }
}
