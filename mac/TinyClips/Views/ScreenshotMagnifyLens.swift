import CoreGraphics
import Dispatch
import simd

struct MagnifyLens: Codable, Equatable, Sendable {
    static let zoomRange: ClosedRange<CGFloat> = 1...5
    static let sizeRange: ClosedRange<CGFloat> = 5...100
    static let defaultSizePercent: CGFloat = 30

    var zoom: CGFloat = 2
    var glassOptics = true

    static func place(at center: CGPoint, percent: CGFloat, imageSize: CGSize) -> CGRect {
        let percent = min(sizeRange.upperBound, max(sizeRange.lowerBound, percent))
        let side = max(1, min(imageSize.width, imageSize.height) * percent / 100)
        return EmojiAnnotationMath.normalizedRect(centeredAt: center, sidePixels: side, imageSize: imageSize)
    }

    static func moved(_ rect: CGRect, dx: CGFloat, dy: CGFloat) -> CGRect {
        rect.offsetBy(dx: min(1 - rect.midX, max(-rect.midX, dx)), dy: min(1 - rect.midY, max(-rect.midY, dy)))
    }

    static func visualBounds(_ pixelRect: CGRect) -> CGRect {
        let margin = ceil(pixelRect.width * 0.08)
        return pixelRect.insetBy(dx: -margin, dy: -margin)
    }

    func sampling(radius: Float) -> (scale: Float, fringe: Float) {
        let edge = glassOptics ? max(0, min(1, (radius - 0.76) / 0.24)) : 0
        let bend = edge * edge
        return ((1 - 0.095 * bend) / Float(zoom), 0.009 * bend / Float(zoom))
    }
}

struct LensRedaction: Equatable, Sendable {
    let normalizedRect: CGRect
    let preset: RedactionBlurPreset?
    let isPixelated: Bool
}

/// Immutable inputs shared by the preview worker and export. All rects are top-left image pixels.
struct MagnifyRaster: Equatable, Sendable {
    let bounds: CGRect
    let lens: MagnifyLens
    let masks: [LensRedaction]
    let side: Int
    /// Source pixels the lens may read (top-left origin), such as an applied crop. Nil reads the whole image.
    var sourceBounds: CGRect? = nil
    var pixelDensity: CGFloat = 1

    func render(source: CGImage) -> CGImage? {
        // All three channels bend inwards. One extra pixel covers bilinear filtering.
        let reach = bounds.width / (2 * lens.zoom) + 1
        let readable = CGRect(x: 0, y: 0, width: source.width, height: source.height)
            .intersection(sourceBounds?.integral ?? .infinite)
        let sampled = CGRect(x: bounds.midX - reach, y: bounds.midY - reach, width: 2 * reach, height: 2 * reach)
            .integral.intersection(readable)
        // A lens whose samples all fall outside the readable area shows an empty glass instead of failing.
        let isOutside = sampled.isNull || sampled.isEmpty
        guard !isOutside || sourceBounds != nil else { return nil }
        let region = isOutside ? CGRect(x: floor(bounds.midX), y: floor(bounds.midY), width: 1, height: 1) : sampled
        let crop = isOutside ? nil : source.cropping(to: region)
        guard isOutside || crop != nil, let space = CGColorSpace(name: CGColorSpace.sRGB) else { return nil }
        func bitmap(_ width: Int, _ height: Int) -> CGContext? {
            CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                      space: space, bitmapInfo: CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue)
        }
        let width = crop?.width ?? 1, height = crop?.height ?? 1
        guard let input = bitmap(width, height), let output = bitmap(side, side),
              let pixels = input.data?.assumingMemoryBound(to: SIMD4<UInt8>.self),
              let result = output.data?.assumingMemoryBound(to: SIMD4<UInt8>.self) else { return nil }
        input.setBlendMode(.copy)
        input.interpolationQuality = .none
        if let crop {
            input.draw(crop, in: CGRect(origin: .zero, size: region.size))
        } else {
            input.clear(CGRect(x: 0, y: 0, width: 1, height: 1))
        }
        // Draw every redaction as the export shows it before resampling, even one drawn after the lens,
        // so the lens enlarges the blurred, pixelated, or solid pixels and never what they hide.
        input.setFillColor(gray: 0, alpha: 1)
        let imageSize = CGSize(width: source.width, height: source.height)
        let solids = masks.filter { $0.preset == nil }.map {
            ScreenshotRedactionRenderer.pixelBounds($0.normalizedRect, in: imageSize)
        }
        for mask in masks where !isOutside {
            let area = ScreenshotRedactionRenderer.pixelBounds(mask.normalizedRect, in: imageSize).intersection(readable)
            guard !area.intersection(region).isEmpty else { continue }
            let patch = mask.preset.flatMap {
                ScreenshotRedactionRenderer.patch(normalizedRect: mask.normalizedRect, source: source, preset: $0,
                                                 isPixelated: mask.isPixelated, pixelDensity: pixelDensity,
                                                 sourceBounds: sourceBounds, solidCovers: solids)
            }
            let destination = CGRect(x: area.minX - region.minX, y: region.maxY - area.maxY,
                                     width: area.width, height: area.height)
            if let patch {
                input.draw(patch.image, in: destination)
            } else {
                input.fill(destination)
            }
        }

        let radius = Float(bounds.width / 2)
        let center = SIMD2<Float>(Float(bounds.midX - region.minX), Float(bounds.midY - region.minY))
        let step = Float(MagnifyLens.visualBounds(bounds).width) / Float(side)
        let rimWidth = max(1.25, radius * 0.012)
        // Workers share read-only source pixels and each writes one disjoint row before either context is released.
        withExtendedLifetime(input) {
            DispatchQueue.concurrentPerform(iterations: side) { y in
                for x in 0..<side {
                    let offset = SIMD2<Float>(Float(x) + 0.5 - Float(side) / 2, Float(y) + 0.5 - Float(side) / 2) * step
                    let r = simd_length(offset) / radius
                    let inset = (1 - r) * radius
                    let coverage = min(1, max(0, 0.5 + inset / step))
                    var color = SIMD4<Float>.zero
                    if coverage > 0 {
                        let (scale, fringe) = lens.sampling(radius: r)
                        color = Self.sample(pixels, width: width, height: height, at: center + offset * scale)
                        if fringe > 0 {
                            let red = Self.sample(pixels, width: width, height: height, at: center + offset * (scale + fringe))
                            let blue = Self.sample(pixels, width: width, height: height, at: center + offset * (scale - fringe))
                            color.x = min(color.w, red.x)
                            color.z = min(color.w, blue.z)
                            let light = -(0.6 * offset.x + 0.8 * offset.y) / radius
                            let bevel = (0.24 * light - 0.10) * min(1, max(0, (r - 0.90) / 0.10))
                            let shade = bevel > 0 ? SIMD4<Float>(repeating: 255) : SIMD4<Float>(18, 27, 44, 255)
                            color += (shade - color) * abs(bevel)
                            let glint = max(0, 1 - abs(inset / rimWidth - 0.65)) * (0.42 + 0.4 * abs(light))
                            color += (SIMD4<Float>(245, 250, 255, 255) - color) * glint
                        }
                        color *= coverage
                    }
                    if coverage < 1 {
                        let shadow = min(1, max(0, (1.16 - r) / 0.16))
                        color.w += 255 * (1 - coverage) * (0.28 + 0.12 * offset.y / radius) * shadow * shadow
                    }
                    result[y * side + x] = SIMD4<UInt8>(UInt8(color.x + 0.5), UInt8(color.y + 0.5),
                                                        UInt8(color.z + 0.5), UInt8(color.w + 0.5))
                }
            }
        }
        return output.makeImage()
    }

    private static func sample(_ pixels: UnsafePointer<SIMD4<UInt8>>, width: Int, height: Int,
                               at position: SIMD2<Float>) -> SIMD4<Float> {
        guard position.x >= 0, position.y >= 0, position.x < Float(width), position.y < Float(height) else { return .zero }
        let x = max(0, position.x - 0.5), y = max(0, position.y - 0.5)
        let x0 = Int(x), y0 = Int(y)
        let x1 = min(x0 + 1, width - 1), y1 = min(y0 + 1, height - 1)
        func row(_ index: Int) -> SIMD4<Float> {
            let a = SIMD4<Float>(pixels[index * width + x0])
            let b = SIMD4<Float>(pixels[index * width + x1])
            return a + (b - a) * (x - Float(x0))
        }
        let a = row(y0), b = row(y1)
        return a + (b - a) * (y - Float(y0))
    }
}
