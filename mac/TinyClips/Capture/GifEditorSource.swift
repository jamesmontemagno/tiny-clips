import Foundation
import CoreGraphics
import ImageIO

enum GifEditorError: LocalizedError {
    case invalidVideo, invalidCanvas, badFrame(Int), invalidOutput, invalidLimit

    var errorDescription: String? {
        switch self {
        case .invalidVideo: "The video frames must start at zero and increase up to the selection end."
        case .invalidCanvas: "The GIF canvas is empty or too large."
        case .badFrame(let index): "Could not decode GIF frame \(index + 1) at the expected size."
        case .invalidOutput: "The encoded GIF changed the dimensions, loop or frame timing."
        case .invalidLimit: "Enter a positive size in whole bytes using KB or MB."
        }
    }
}

/// Selection providers run off the main thread and should check Task cancellation during
/// extraction. The lease serializes indexed reads and waits out the last one before cleanup.
private final class GifVideoLease: @unchecked Sendable {
    private let lock = NSLock()
    private let readFrame: @Sendable (Int) throws -> CGImage
    private var onClose: (@Sendable () -> Void)?

    init(readFrame: @escaping @Sendable (Int) throws -> CGImage, onClose: @escaping @Sendable () -> Void) {
        self.readFrame = readFrame
        self.onClose = onClose
    }

    func read(_ index: Int) throws -> CGImage {
        try lock.withLock {
            try Task.checkCancellation()
            guard onClose != nil else { throw CancellationError() }
            let frame = try readFrame(index)
            try Task.checkCancellation()
            return frame
        }
    }

    func close() {
        let release = lock.withLock {
            defer { onClose = nil }
            return onClose
        }
        release?()
    }

    deinit { close() }
}

struct GifEditorSource: Sendable {
    /// Where a video selection came from, for the editor's wording.
    enum Origin: Sendable {
        case video, studio
    }

    let width: Int
    let height: Int
    let maxWidth: CGFloat
    let delays: [Double]
    let suggestedName: String
    let capture: GifCaptureData?
    let file: GifFile?
    let origin: Origin
    private let lease: GifVideoLease?

    var canvas: CGRect { CGRect(x: 0, y: 0, width: width, height: height) }
    var count: Int { delays.count }
    var isVideo: Bool { lease != nil }
    /// What a video selection returns to: "the video", or "Studio".
    var returnDestination: String { origin == .studio ? "Studio" : "the video" }

    init(capture: GifCaptureData, suggestedName: String = "Capture.gif") {
        self.capture = capture
        width = capture.frames[0].width
        height = capture.frames[0].height
        maxWidth = capture.maxWidth
        delays = capture.timing.frameDelays
        self.suggestedName = suggestedName
        file = nil
        origin = .video
        lease = nil
    }

    init(contentsOf url: URL, defaultFrameDelay: Double = 0.1) throws {
        let gif = try GifFile(data: Data(contentsOf: url))
        width = gif.width
        height = gif.height
        maxWidth = CGFloat(width)
        delays = gif.frames.map { frame in
            GifTiming.decodedDelay(unclamped: frame.delay.map { Double($0) / 100 }, fallback: defaultFrameDelay)
        }
        suggestedName = url.lastPathComponent
        capture = nil
        file = gif
        origin = .video
        lease = nil
    }

    /// Upright full-color frames of the already-selected interval. No inherited speed,
    /// audio, source URL or video-trimmer completion crosses this boundary.
    static func video(
        width: Int, height: Int, starts: [TimeInterval], duration: TimeInterval, suggestedName: String,
        origin: Origin = .video,
        readFrame: @escaping @Sendable (Int) throws -> CGImage, onClose: @escaping @Sendable () -> Void
    ) throws -> GifEditorSource {
        guard (1...65535).contains(width), (1...65535).contains(height),
              width * height <= Int(Int32.max) / 4 else { throw GifEditorError.invalidCanvas }
        let name = (suggestedName as NSString).lastPathComponent
        guard starts.first == 0, duration.isFinite, duration > 0, duration < Double(Int.max / 10_000),
              !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              name != ".", name != ".." else { throw GifEditorError.invalidVideo }
        let delays = try starts.indices.map { index -> Double in
            let end = index + 1 == starts.count ? duration : starts[index + 1]
            guard starts[index].isFinite, end > starts[index] else { throw GifEditorError.invalidVideo }
            return end - starts[index]
        }
        return GifEditorSource(width: width, height: height, delays: delays, name: name, origin: origin,
                               lease: GifVideoLease(readFrame: readFrame, onClose: onClose))
    }

    private init(width: Int, height: Int, delays: [Double], name: String, origin: Origin, lease: GifVideoLease) {
        self.width = width
        self.height = height
        self.maxWidth = CGFloat(width)
        self.delays = delays
        self.suggestedName = name
        self.origin = origin
        self.lease = lease
        capture = nil
        file = nil
    }

    func reader() -> GifFrameReader {
        GifFrameReader(file: file) { index in
            guard delays.indices.contains(index) else { throw GifTimingError.invalidRange }
            let image = try capture?.frames[index] ?? lease?.read(index)
            guard let image, image.width == width, image.height == height else { throw GifEditorError.badFrame(index) }
            return image
        }
    }

    func close() { lease?.close() }
}

/// GIF control blocks belong to the next image, not necessarily a complete canvas.
/// Keep compressed ranges, not a decoded copy of every frame. ImageIO handles palette/LZW.
struct GifFile: Sendable {
    struct Frame: Sendable {
        let rect: CGRect
        let delay: Int?
        let disposal: Int
        let transparent: UInt8?
        let palette: Range<Int>
        let interlaced: Bool
        let pixels: Range<Int>
    }

    let data: Data
    let width: Int
    let height: Int
    let loops: Bool
    let background: [CGFloat]?
    let frames: [Frame]

    init(data: Data) throws {
        var offset = data.startIndex
        let corrupt = CocoaError(.fileReadCorruptFile)
        func take(_ count: Int) throws -> Range<Int> {
            guard count <= data.endIndex - offset else { throw corrupt }
            defer { offset += count }
            return offset..<(offset + count)
        }
        func byte() throws -> Int { Int(data[try take(1).lowerBound]) }
        func word() throws -> Int { try byte() + byte() * 256 }
        func palette(_ flags: Int) throws -> Range<Int> {
            try take(flags & 128 == 0 ? 0 : 6 << (flags & 7))
        }
        func skipBlocks() throws {
            while true {
                try Task.checkCancellation()
                let size = try byte()
                if size == 0 { return }
                _ = try take(size)
            }
        }

        let signature = data[try take(6)]
        guard signature.elementsEqual("GIF89a".utf8) || signature.elementsEqual("GIF87a".utf8) else { throw corrupt }
        let width = try word()
        let height = try word()
        guard width > 0, height > 0, width * height <= Int(Int32.max) / 4 else { throw GifEditorError.invalidCanvas }
        let flags = try byte()
        let color = try byte()
        _ = try byte()
        let global = try palette(flags)
        let entry = global.lowerBound + 3 * color
        background = entry + 3 <= global.upperBound ? data[entry..<(entry + 3)].map { CGFloat($0) / 255 } : nil
        var frames: [Frame] = []
        var delay: Int?
        var control = 0
        var transparent: UInt8?
        var loops = false
        blocks: while true {
            try Task.checkCancellation()
            switch try byte() {
            case 0x3b where !frames.isEmpty:
                break blocks
            case 0x21:
                let label = try byte()
                if label == 0xf9 {
                    guard try byte() == 4 else { throw corrupt }
                    control = try byte()
                    delay = try word()
                    let index = try byte()
                    transparent = control & 1 == 1 ? UInt8(index) : nil
                } else if label == 0xff {
                    let name = data[try take(byte())]
                    if name.elementsEqual("NETSCAPE2.0".utf8) || name.elementsEqual("ANIMEXTS1.0".utf8) {
                        loops = data[try take(byte())].elementsEqual([1, 0, 0])
                    }
                }
                try skipBlocks()
            case 0x2c:
                let x = try word(), y = try word(), w = try word(), h = try word()
                guard w > 0, h > 0, x + w <= width, y + h <= height else { throw corrupt }
                let packed = try byte()
                let local = try palette(packed)
                let table = local.isEmpty ? global : local
                guard !table.isEmpty else { throw corrupt }
                let start = offset
                _ = try byte()
                try skipBlocks()
                frames.append(Frame(rect: CGRect(x: x, y: y, width: w, height: h), delay: delay,
                                    disposal: (control >> 2) & 7, transparent: transparent, palette: table,
                                    interlaced: packed & 64 != 0, pixels: start..<offset))
                control = 0
                delay = nil
                transparent = nil
            default:
                throw corrupt
            }
        }
        self.data = data
        self.width = width
        self.height = height
        self.frames = frames
        self.loops = loops
    }

    static func header(width: Int, height: Int, loop: Bool) -> Data {
        var data = Data("GIF89a".utf8)
        data.appendWord(width)
        data.appendWord(height)
        data.append(contentsOf: [0x70, 0, 0]) // Local color tables, no opaque global background.
        if loop {
            data.append(contentsOf: [0x21, 0xff, 11])
            data.append(contentsOf: "NETSCAPE2.0".utf8)
            data.append(contentsOf: [3, 1, 0, 0, 0])
        }
        return data
    }

    /// Rebase a single patch to (0,0), preserving its color table, transparency and interlace.
    /// This also lets one-frame ImageIO encodes share an exact, unclamped loop schedule.
    func appendImage(_ frame: Frame, delay: Int, to output: inout Data) {
        output.append(contentsOf: [0x21, 0xf9, 4, frame.transparent == nil ? 8 : 9])
        output.appendWord(delay)
        output.append(contentsOf: [frame.transparent ?? 0, 0, 0x2c, 0, 0, 0, 0])
        output.appendWord(Int(frame.rect.width))
        output.appendWord(Int(frame.rect.height))
        let tableSize = UInt8((frame.palette.count / 6).trailingZeroBitCount)
        output.append((frame.interlaced ? 0xc0 : 0x80) | tableSize)
        output.append(data[frame.palette])
        output.append(data[frame.pixels])
    }

    func patch(at index: Int) throws -> CGImage {
        let frame = frames[index]
        let width = Int(frame.rect.width), height = Int(frame.rect.height)
        var bytes = Self.header(width: width, height: height, loop: false)
        appendImage(frame, delay: 10, to: &bytes)
        bytes.append(0x3b)
        guard let source = CGImageSourceCreateWithData(bytes as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary),
              image.width == width, image.height == height,
              CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete else { throw GifEditorError.badFrame(index) }
        return image
    }
}

private extension Data {
    mutating func appendWord(_ word: Int) {
        append(UInt8(word & 255))
        append(UInt8(word >> 8))
    }
}

/// A cursor retains at most one post-disposal canvas. A seek can replay from the nearest
/// independent frame. Preview, measurement and export never share cursor position.
final class GifFrameReader: @unchecked Sendable {
    private let lock = NSLock()
    private let file: GifFile?
    private let readFrame: (@Sendable (Int) throws -> CGImage)?
    private var next = 0
    private var canvas: CGImage?

    init(file: GifFile?, readFrame: (@Sendable (Int) throws -> CGImage)? = nil) {
        self.file = file
        self.readFrame = readFrame
    }

    func read(_ index: Int) throws -> CGImage {
        try lock.withLock {
            try Task.checkCancellation()
            guard let file else {
                guard let readFrame else { throw GifEditorError.badFrame(index) }
                return try readFrame(index)
            }
            guard file.frames.indices.contains(index) else { throw GifTimingError.invalidRange }
            let full = CGRect(x: 0, y: 0, width: file.width, height: file.height)
            if index < next {
                next = 0
                canvas = nil
            }
            for i in stride(from: index, to: next, by: -1) {
                let frame = file.frames[i]
                if frame.rect == full, frame.transparent == nil, frame.disposal != 3 {
                    next = i
                    break
                }
            }
            while true {
                try Task.checkCancellation()
                let image = try autoreleasepool { try composite(file, full: full) }
                next += 1
                if next > index { return image }
            }
        }
    }

    private func composite(_ file: GifFile, full: CGRect) throws -> CGImage {
        let frame = file.frames[next]
        let patch = try file.patch(at: next)
        if frame.rect == full, frame.transparent == nil {
            if frame.disposal == 2, file.background == nil { canvas = nil; return patch }
            if frame.disposal != 2 {
                if frame.disposal != 3 { canvas = patch }
                return patch
            }
        }
        guard let context = CGContext(data: nil, width: file.width, height: file.height, bitsPerComponent: 8,
                                      bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            throw GifEditorError.invalidCanvas
        }
        func clear(_ rect: CGRect, transparent: Bool) {
            if !transparent, let rgb = file.background {
                context.setFillColor(red: rgb[0], green: rgb[1], blue: rgb[2], alpha: 1)
                context.fill(rect)
            } else {
                context.clear(rect)
            }
        }
        if let canvas { context.draw(canvas, in: full) }
        else { clear(full, transparent: file.frames[0].transparent != nil) }
        var rect = frame.rect
        rect.origin.y = full.height - rect.maxY
        context.draw(patch, in: rect)
        guard let image = context.makeImage() else { throw GifEditorError.badFrame(next) }
        if frame.disposal == 2 {
            clear(rect, transparent: frame.transparent != nil)
            guard let cleared = context.makeImage() else { throw GifEditorError.badFrame(next) }
            canvas = cleared
        } else if frame.disposal != 3 {
            canvas = image
        }
        return image
    }
}
