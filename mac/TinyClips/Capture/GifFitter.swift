import Foundation
import CoreGraphics
import ImageIO

struct GifEdit: Sendable {
    let source: GifEditorSource
    let range: ClosedRange<Int>
    let speed: Double
    let crop: CGRect?
    let samples: [GifSample]

    init(source: GifEditorSource, range: ClosedRange<Int>, speed: Double, crop: CGRect?) {
        self.source = source
        self.range = range
        self.speed = speed
        self.crop = crop
        samples = GifSample.schedule(delays: source.delays, range: range, speed: speed)
    }

    var isOriginal: Bool { range == 0...(source.count - 1) && speed == 1 && crop == nil }
    var bounds: CGRect { crop ?? source.canvas }
    var size: CGSize {
        let width = min(bounds.width, source.maxWidth.rounded(.down))
        return CGSize(width: width, height: max(1, (bounds.height * width / bounds.width).rounded(.down)))
    }
    var duration: Int { samples.last.map { $0.start + $0.duration } ?? 0 }

    func image(at index: Int, reader: GifFrameReader, size: CGSize) throws -> CGImage {
        let image = try reader.read(index)
        let cut: CGImage
        if let crop {
            guard source.canvas.contains(crop), crop == crop.integral,
                  let cropped = image.cropping(to: crop) else { throw GifEditorError.invalidCanvas }
            cut = cropped
        } else {
            cut = image
        }
        if size == CGSize(width: cut.width, height: cut.height) { return cut }
        guard size.width >= 1, size.height >= 1, size.width <= CGFloat(cut.width), size.height <= CGFloat(cut.height),
              let output = GifWriter.downscale(cut, to: size) else { throw GifEditorError.invalidCanvas }
        return output
    }

    func candidates(merged: [GifSample], priority: GifFitPriority) -> [GifCandidate] {
        var sizes: [CGSize] = []
        var schedules: [[GifSample]] = []
        for percent in [100, 80, 60] {
            let output = CGSize(width: max(1, Int(size.width) * percent / 100),
                                height: max(1, Int(size.height) * percent / 100))
            if !sizes.contains(output) { sizes.append(output) }
        }
        for rate in [0, 12, 8] {
            let samples = GifSample.encoded(merged, rate: rate)
            if !schedules.contains(samples) { schedules.append(samples) }
        }
        switch priority {
        case .sharpText:
            return sizes.flatMap { size in schedules.map { GifCandidate(size: size, samples: $0) } }
        case .smoothMotion:
            return schedules.flatMap { samples in sizes.map { GifCandidate(size: $0, samples: samples) } }
        }
    }
}

struct GifCandidate: Sendable {
    let size: CGSize
    let samples: [GifSample]

    func matches(_ file: GifFile) -> Bool {
        file.loops && size == CGSize(width: file.width, height: file.height) &&
            samples.count == file.frames.count &&
            zip(samples, file.frames).allSatisfy { sample, frame in frame.delay == sample.duration }
    }
}

/// The approved bytes are also the preview source. Never re-encode them at publication time.
struct GifExport: Sendable {
    let file: GifFile
    let samples: [GifSample]
    var byteCount: Int { file.data.count }

    func save(to url: URL, asCopy: Bool) throws -> URL {
        try Task.checkCancellation()
        let folder = url.deletingLastPathComponent()
        let stage = folder.appendingPathComponent(".tinyclips-\(UUID().uuidString).tmp")
        let manager = FileManager.default
        defer {
            if manager.fileExists(atPath: stage.path) {
                do { try manager.removeItem(at: stage) }
                catch { NSLog("Could not remove staged GIF: %@", error.localizedDescription) }
            }
        }
        try file.data.write(to: stage, options: .withoutOverwriting)
        try Task.checkCancellation()
        if !asCopy {
            if manager.fileExists(atPath: url.path) {
                _ = try manager.replaceItemAt(url, withItemAt: stage)
            } else {
                try manager.moveItem(at: stage, to: url)
            }
            return url
        }
        while true {
            let target = SaveService.uniqueURL(in: folder, filename: url.lastPathComponent)
            try Task.checkCancellation()
            do {
                try manager.moveItem(at: stage, to: target)
                return target
            } catch let error as CocoaError where error.code == .fileWriteFileExists {
                // A concurrent save took this name. Retry with the same staged file.
                continue
            }
        }
    }
}

enum GifFitResult: Sendable {
    case winner(GifExport)
    case missed(smallest: Int)
}

enum GifFitter {
    static func trim(_ edit: GifEdit) throws -> GifExport {
        let candidate = GifCandidate(size: edit.size, samples: GifSample.encoded(edit.samples))
        return try verify(encode(edit, candidate: candidate), candidate: candidate)
    }

    static func measure(_ edit: GifEdit, limit: GifFitLimit) throws -> GifFitResult {
        guard limit.bytes > 0 else { throw GifEditorError.invalidLimit }
        var smallest = Int.max
        let original = GifCandidate(size: edit.size, samples: edit.samples)
        if edit.isOriginal, let file = edit.source.file, original.matches(file) {
            smallest = file.data.count
            if smallest < limit.bytes { return .winner(try verify(file, candidate: original)) }
        }

        let merged = try mergeHolds(edit)
        for pass in edit.candidates(merged: merged, priority: limit.priority) {
            try Task.checkCancellation()
            let file = try encode(edit, candidate: pass)
            smallest = min(smallest, file.data.count)
            if file.data.count < limit.bytes { return .winner(try verify(file, candidate: pass)) }
        }
        try Task.checkCancellation()
        return .missed(smallest: smallest)
    }

    private static func mergeHolds(_ edit: GifEdit) throws -> [GifSample] {
        let reader = edit.source.reader()
        var previous: Data?
        var merged: [GifSample] = []
        for sample in edit.samples {
            try Task.checkCancellation()
            let bytes = try autoreleasepool {
                let frame = try edit.image(at: sample.sourceIndex, reader: reader, size: edit.bounds.size)
                var pixels = Data(count: frame.width * frame.height * 4)
                try pixels.withUnsafeMutableBytes { (buffer: UnsafeMutableRawBufferPointer) in
                    guard let context = CGContext(data: buffer.baseAddress, width: frame.width, height: frame.height,
                                                  bitsPerComponent: 8, bytesPerRow: frame.width * 4,
                                                  space: CGColorSpaceCreateDeviceRGB(),
                                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
                        throw GifEditorError.invalidCanvas
                    }
                    context.draw(frame, in: CGRect(x: 0, y: 0, width: frame.width, height: frame.height))
                }
                return pixels
            }
            if bytes == previous {
                merged[merged.count - 1].duration += sample.duration
            } else {
                merged.append(sample)
            }
            previous = bytes
        }
        return merged
    }

    private static func encode(_ edit: GifEdit, candidate: GifCandidate) throws -> GifFile {
        let size = candidate.size
        guard (1...65535).contains(size.width), (1...65535).contains(size.height) else {
            throw GifEditorError.invalidCanvas
        }
        let reader = edit.source.reader()
        var output = GifFile.header(width: Int(size.width), height: Int(size.height), loop: true)
        for sample in candidate.samples {
            try Task.checkCancellation()
            try autoreleasepool {
                let frame = try edit.image(at: sample.sourceIndex, reader: reader, size: size)
                let data = NSMutableData()
                guard let destination = CGImageDestinationCreateWithData(
                    data, "com.compuserve.gif" as CFString, 1, nil
                ) else { throw CaptureError.saveFailed }
                CGImageDestinationAddImage(destination, frame, nil)
                guard CGImageDestinationFinalize(destination) else { throw CaptureError.saveFailed }
                try Task.checkCancellation()
                let encoded = try GifFile(data: data as Data)
                guard encoded.frames.count == 1, encoded.frames[0].rect.size == size else {
                    throw GifEditorError.invalidOutput
                }
                encoded.appendImage(encoded.frames[0], delay: sample.duration, to: &output)
            }
        }
        output.append(0x3b)
        let file = try GifFile(data: output)
        guard candidate.matches(file) else { throw GifEditorError.invalidOutput }
        return file
    }

    private static func verify(_ file: GifFile, candidate: GifCandidate) throws -> GifExport {
        guard candidate.matches(file),
              let decoder = CGImageSourceCreateWithData(file.data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetStatus(decoder) == .statusComplete,
              CGImageSourceGetCount(decoder) == file.frames.count else { throw GifEditorError.invalidOutput }
        for index in file.frames.indices {
            try Task.checkCancellation()
            try autoreleasepool {
                guard let image = CGImageSourceCreateImageAtIndex(
                    decoder, index, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary),
                      image.width == file.width, image.height == file.height,
                      CGImageSourceGetStatusAtIndex(decoder, index) == .statusComplete else {
                    throw GifEditorError.badFrame(index)
                }
            }
        }
        try Task.checkCancellation()
        return GifExport(file: file, samples: candidate.samples)
    }
}
