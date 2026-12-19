import AppKit
import ImageIO

enum ScreenshotReplacementError: LocalizedError {
    case busy, unsupported, tooLarge, missingDisplay, protectedFile, changedCopy, reviewRequired, renderFailed

    var errorDescription: String? {
        switch self {
        case .busy: return "Finish the current capture before capturing a replacement."
        case .unsupported: return "Choose a readable still PNG, JPEG, or WebP image."
        case .tooLarge: return "Choose an image up to 128 MB, 32 megapixels and 16,384 pixels per side."
        case .changedCopy: return "The saved copy changed. Use Save As to create a new copy."
        case .missingDisplay: return "The selected display is no longer available. Try capturing again."
        case .protectedFile: return "Choose a new filename outside the temporary folder. Neither input can be overwritten."
        case .reviewRequired: return "Finish editing and review the replacement before copying or saving."
        case .renderFailed: return "Could not render the edited screenshot."
        }
    }
}

struct ScreenshotReplacement: Identifiable {
    let id = UUID()
    let image: NSImage
    let fileURL: URL?

    init(image: CGImage, scale: CGFloat, fileURL: URL? = nil) throws {
        try Self.validate(width: image.width, height: image.height)
        let rep = NSBitmapImageRep(cgImage: image)
        rep.size = ImagePixelDensity.logicalSize(pixelWidth: image.width, pixelHeight: image.height, scaleFactor: scale)
        self.image = NSImage(size: rep.size)
        self.image.addRepresentation(rep)
        self.fileURL = fileURL
    }

    private static func validate(width: Int, height: Int) throws {
        guard width > 0, height > 0 else { throw ScreenshotReplacementError.unsupported }
        guard width <= 16_384, height <= 16_384, width * height <= 32_000_000 else {
            throw ScreenshotReplacementError.tooLarge
        }
    }

    static func decode(_ url: URL) throws -> (image: CGImage, scale: CGFloat) {
        let info = try url.resolvingSymlinksInPath().resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey])
        guard info.isRegularFile == true, let size = info.fileSize else { throw ScreenshotReplacementError.unsupported }
        guard size <= 128 * 1024 * 1024 else { throw ScreenshotReplacementError.tooLarge }
        let data = try Data(contentsOf: url, options: .mappedIfSafe)
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int else { throw ScreenshotReplacementError.unsupported }
        try validate(width: width, height: height)
        // ImageIO may fill truncated images with gray pixels even when decoding succeeds.
        guard CGImageSourceGetCount(source) == 1, let type = CGImageSourceGetType(source) as String?,
              StudioBackgroundImageImporter.hasCompleteStructure(data, type: type),
              CGImageSourceGetStatus(source) == .statusComplete,
              CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete else { throw ScreenshotReplacementError.unsupported }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: max(width, height),
            kCGImageSourceShouldCacheImmediately: true
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else {
            throw ScreenshotReplacementError.unsupported
        }
        let dpi = max(properties[kCGImagePropertyDPIWidth] as? Double ?? 0,
                      properties[kCGImagePropertyDPIHeight] as? Double ?? 0)
        return (image, ImagePixelDensity.normalizedScaleFactor(CGFloat(dpi) / ImagePixelDensity.pointsPerInch))
    }
}

enum ScreenshotPlacement: String, CaseIterable {
    case fit = "Scale to fit and center"
    case pixels = "Keep pixel sizes and positions"
}

struct ScreenshotReplacementTransform {
    let target: CGSize
    let scale: CGFloat
    let offset: CGPoint
    private let x: CGFloat
    private let y: CGFloat

    init(from source: CGSize, to target: CGSize, placement: ScreenshotPlacement) {
        self.target = target
        scale = placement == .fit ? min(target.width / source.width, target.height / source.height) : 1
        offset = placement == .fit ? CGPoint(x: (target.width - source.width * scale) / 2,
                                             y: (target.height - source.height * scale) / 2) : .zero
        x = source.width * scale / target.width
        y = source.height * scale / target.height
    }

    func mapCrop(_ crop: CGRect) -> CGRect {
        let left = (crop.minX * scale + offset.x).rounded()
        let top = (crop.minY * scale + offset.y).rounded()
        let right = (crop.maxX * scale + offset.x).rounded()
        let bottom = (crop.maxY * scale + offset.y).rounded()
        return CGRect(x: left, y: top, width: right - left, height: bottom - top)
    }

    func map(_ original: ScreenshotAnnotation) -> ScreenshotAnnotation {
        func point(_ p: CGPoint) -> CGPoint {
            CGPoint(x: p.x * x + offset.x / target.width, y: p.y * y + offset.y / target.height)
        }
        var a = original
        a.rect.origin = point(a.rect.origin)
        a.rect.size.width *= x
        a.rect.size.height *= y
        a.points = a.points.map(point)
        a.lineWidth *= scale
        a.arrowSizeScale *= scale
        a.outlineWidth *= scale
        a.shapeParameters.cornerRadius *= scale
        a.pointer.strokeWidth *= scale
        a.pointer.shadow.blur *= scale
        a.pointer.shadow.offsetX *= scale
        a.pointer.shadow.offsetY *= scale
        // Text metrics use an 800-unit reference width; minimum body height is normalized to height.
        a.fontSize *= x
        a.textBoxStyle.borderWidth *= x
        a.textBoxStyle.cornerRadius *= x
        a.textBoxStyle.padding *= x
        a.calloutPointerWidth *= x
        a.calloutMinimumHeight *= y
        return a
    }
}

extension ScreenshotAnnotation {
    var affectsScreenshotPrivacy: Bool { tool == .blur || tool == .magnify }

    func hasSamePrivacySettings(as other: Self) -> Bool {
        id == other.id && tool == other.tool && rect == other.rect && lens == other.lens
            && redactionStrength == other.redactionStrength && isPixelatedRedaction == other.isPixelatedRedaction
    }
}

/// Inputs stay protected even after Undo. Only a successful Save can establish a writable copy.
struct ScreenshotReplacementSaves {
    private var inputs = Set<URL>()
    private var copy: StudioExportDestination?
    var copyURL: URL? { copy?.url }
    var protectsInputs: Bool { !inputs.isEmpty }

    mutating func protect(_ url: URL) {
        inputs.insert(url.standardizedFileURL)
        inputs.insert(url.resolvingSymlinksInPath().standardizedFileURL)
    }

    mutating func resetDestination() { copy = nil }

    mutating func write(_ data: Data, to url: URL, createNew: Bool) throws {
        let target = url.resolvingSymlinksInPath().standardizedFileURL
        let files = FileManager.default
        guard TinyClipsTemporaryFiles.canSaveScreenshotPermanently(at: target),
              !inputs.contains(where: { $0.resolvingSymlinksInPath().path.caseInsensitiveCompare(target.path) == .orderedSame })
        else { throw ScreenshotReplacementError.protectedFile }
        let destination = try StudioExportDestination(url: url)
        if createNew {
            guard destination.size == nil else { throw ScreenshotReplacementError.protectedFile }
        } else {
            guard destination.size != nil, destination == copy else { throw ScreenshotReplacementError.changedCopy }
        }
        let directory = try files.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: url, create: true)
        defer {
            do { try files.removeItem(at: directory) }
            catch { NSLog("Could not remove screenshot staging directory: %@", error.localizedDescription) }
        }
        let stage = directory.appendingPathComponent("screenshot")
        try data.write(to: stage, options: .withoutOverwriting)
        try destination.commit(staged: stage)
        copy = try StudioExportDestination(url: url)
    }
}
