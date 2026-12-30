import AppKit
import ImageIO
import UniformTypeIdentifiers

enum ScreenshotImageInput: CaseIterable {
    case file, clipboard, capture

    var label: String {
        switch self {
        case .file: L10n.text("ShotImageChoose")
        case .clipboard: L10n.text("ShotImageClipboard")
        case .capture: L10n.text("ShotImageCapture")
        }
    }

    var symbol: String {
        switch self {
        case .file: "folder"
        case .clipboard: "clipboard"
        case .capture: "camera"
        }
    }

    enum Failure: Error { case emptyClipboard, denied }

    func message(for error: Error) -> String {
        switch error {
        case Failure.emptyClipboard: L10n.text("ShotImageEmpty")
        case ScreenshotReplacementError.tooLarge: L10n.text("ShotRecoveryImageTooLarge")
        case ScreenshotReplacementError.busy: L10n.text("CaptureFeedbackCaptureBusy")
        default: self == .capture ? L10n.text("ShotImageCaptureFailed") : L10n.text("ShotImageFailed")
        }
    }

    @MainActor
    static func clipboardPixels(read: (NSPasteboard.PasteboardType) -> Data?) async throws -> CGImage {
        let types: [NSPasteboard.PasteboardType] = [.png, .tiff, .init(UTType.jpeg.identifier), .init(UTType.webP.identifier)]
        for type in types {
            guard let data = read(type) else { continue }
            return try await Task.detached(priority: .userInitiated) {
                try ScreenshotReplacement.decode(data: data, allowsTIFF: true).image
            }.value
        }
        throw Failure.emptyClipboard
    }
}

enum ScreenshotReplacementError: LocalizedError {
    case busy, unsupported, tooLarge, missingDisplay, protectedFile, changedCopy, reviewRequired, renderFailed

    var errorDescription: String? {
        switch self {
        case .busy: return L10n.text("ShotRecoveryReplacementBusy")
        case .unsupported: return L10n.text("ShotRecoveryUnsupportedImage")
        case .tooLarge: return L10n.text("ShotRecoveryImageTooLarge")
        case .changedCopy: return L10n.text("ShotRecoveryChangedCopy")
        case .missingDisplay: return L10n.text("ShotRecoveryMissingDisplay")
        case .protectedFile: return L10n.text("ShotRecoveryProtectedFile")
        case .reviewRequired: return L10n.text("ShotRecoveryReviewRequired")
        case .renderFailed: return L10n.text("ShotRecoveryRenderFailed")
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

    static func validate(width: Int, height: Int) throws {
        guard width > 0, height > 0 else { throw ScreenshotReplacementError.unsupported }
        guard width <= 16_384, height <= 16_384, width * height <= 32_000_000 else {
            throw ScreenshotReplacementError.tooLarge
        }
    }

    static func decode(_ url: URL) throws -> (image: CGImage, scale: CGFloat) {
        let info = try url.resolvingSymlinksInPath().resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey])
        guard info.isRegularFile == true, let size = info.fileSize else { throw ScreenshotReplacementError.unsupported }
        guard size <= 128 * 1024 * 1024 else { throw ScreenshotReplacementError.tooLarge }
        return try decode(data: Data(contentsOf: url))
    }

    static func decode(data: Data, allowsTIFF: Bool = false) throws -> (image: CGImage, scale: CGFloat) {
        guard data.count <= 128 * 1024 * 1024 else { throw ScreenshotReplacementError.tooLarge }
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int else { throw ScreenshotReplacementError.unsupported }
        try validate(width: width, height: height)
        // ImageIO may fill truncated images with gray pixels even when decoding succeeds.
        guard CGImageSourceGetCount(source) == 1, let type = CGImageSourceGetType(source) as String?,
              (allowsTIFF && type == UTType.tiff.identifier) || StudioBackgroundImageImporter.hasCompleteStructure(data, type: type),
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
        try validate(width: image.width, height: image.height)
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
        if a.tool == .image {
            a.imageAppearance.cornerRadius = min(100, a.imageAppearance.cornerRadius * scale)
            a.imageAppearance.dropShadow.blur = min(100, a.imageAppearance.dropShadow.blur * scale)
            a.imageAppearance.dropShadow.offsetX = min(100, max(-100, a.imageAppearance.dropShadow.offsetX * scale))
            a.imageAppearance.dropShadow.offsetY = min(100, max(-100, a.imageAppearance.dropShadow.offsetY * scale))
        }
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
    var affectsScreenshotPrivacy: Bool { tool == .blur || tool == .magnify || tool == .image }

    func hasSamePrivacySettings(as other: Self) -> Bool {
        id == other.id && tool == other.tool && rect == other.rect && lens == other.lens
            && imagePixels === other.imagePixels && rotation == other.rotation
            && imageAppearance.cornerRadius == other.imageAppearance.cornerRadius
            && imageAppearance.opacity == other.imageAppearance.opacity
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
