import AppKit
import ImageIO
import XCTest
@testable import TinyClips

final class GifTrimmerTimingTests: XCTestCase {
    private func makeData(delays: [Double] = [0.1, 0.5, 0.2], maxWidth: CGFloat = 64) throws -> GifCaptureData {
        let frames = try delays.indices.map { index -> CGImage in
            let context = try XCTUnwrap(CGContext(
                data: nil, width: 64, height: 32, bitsPerComponent: 8, bytesPerRow: 0,
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
            ))
            context.setFillColor(CGColor(red: CGFloat(index + 1) / CGFloat(delays.count + 1),
                                         green: 0.2, blue: 0.7, alpha: 1))
            context.fill(CGRect(x: 0, y: 0, width: 64, height: 32))
            return try XCTUnwrap(context.makeImage())
        }
        return try GifCaptureData(frames: frames, frameDelays: delays, maxWidth: maxWidth)
    }

    private func makeFolder() throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        addTeardownBlock { try FileManager.default.removeItem(at: folder) }
        return folder
    }

    private func withFolder(_ body: (URL) throws -> Void) throws {
        try body(makeFolder())
    }

    private func readDelays(_ url: URL) throws -> [Double] {
        let source = try XCTUnwrap(CGImageSourceCreateWithURL(url as CFURL, nil))
        return try (0..<CGImageSourceGetCount(source)).map { index in
            let properties = try XCTUnwrap(CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any])
            let gif = try XCTUnwrap(properties[kCGImagePropertyGIFDictionary] as? [CFString: Any])
            return try XCTUnwrap((gif[kCGImagePropertyGIFUnclampedDelayTime] as? Double)
                                ?? (gif[kCGImagePropertyGIFDelayTime] as? Double))
        }
    }

    private func assertDelays(_ actual: [Double], _ expected: [Double], file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertEqual(actual.count, expected.count, file: file, line: line)
        for (actual, expected) in zip(actual, expected) {
            XCTAssertEqual(actual, expected, accuracy: 0.000001, file: file, line: line)
        }
    }

    func testImportPathsRetainIndependentImageIODelays() throws {
        try withFolder { folder in
            let url = folder.appendingPathComponent("unequal.gif")
            let data = try makeData()
            // Build independently of GifWriter, so an encoder bug cannot hide a decoder bug.
            let destination = try XCTUnwrap(CGImageDestinationCreateWithURL(
                url as CFURL, "com.compuserve.gif" as CFString, data.frames.count, nil
            ))
            for (index, frame) in data.frames.enumerated() {
                CGImageDestinationAddImage(destination, frame, [
                    kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFDelayTime: data.timing.frameDelays[index]],
                ] as CFDictionary)
            }
            XCTAssertTrue(CGImageDestinationFinalize(destination))
            for loaded in [
                try GifCaptureData(contentsOf: url),
                try GifCaptureData(contentsOf: url, defaultFrameDelay: 0.08),
                try MouseClickOverlayProcessor.loadGifCaptureData(from: url),
            ] {
                assertDelays(loaded.timing.frameDelays, [0.1, 0.5, 0.2])
                XCTAssertEqual(loaded.frames.count, 3)
            }
        }
    }

    @MainActor
    func testThirtyFPSAtDoubleSpeedKeepsPreviewFramesAtLeastTwoCentiseconds() throws {
        let model = GifTrimmerViewModel(gifData: try makeData(delays: Array(repeating: 1.0 / 30, count: 30)))
        defer { model.close() }
        model.speed = 2
        XCTAssertEqual(model.edit.samples.count, 30)
        XCTAssertTrue(model.edit.samples.allSatisfy { $0.duration >= 2 })
    }

    @MainActor
    func testExportSelectedFramesAtEverySpeedAndDownscale() async throws {
        let folder = try makeFolder()
        let model = GifTrimmerViewModel(gifData: try makeData(maxWidth: 32))
        defer { model.close() }
        model.trimStartFrame = 1
        model.trimEndFrame = 2
        for speed in [0.5, 1.0, 2.0] {
            model.speed = speed
            let url = try await model.save(to: folder.appendingPathComponent("trim-\(speed).gif"))
            assertDelays(try readDelays(url), [0.5 / speed, 0.2 / speed])
            let loaded = try GifCaptureData(contentsOf: url)
            XCTAssertEqual(loaded.frames.map(\.width), [32, 32])
            XCTAssertEqual(loaded.frames.map(\.height), [16, 16])
            XCTAssertEqual(model.trimmedDurationSeconds, 0.7 / speed, accuracy: 1e-12)
        }
    }

    @MainActor
    func testSingleFrameFullExportAndMinimumDelay() async throws {
        let target = try makeFolder().appendingPathComponent("take.gif")
        let model = GifTrimmerViewModel(gifData: try makeData(delays: [0.01, 0.5, 0.2]))
        defer { model.close() }
        model.trimStartFrame = 1
        model.trimEndFrame = 1
        model.speed = 2
        XCTAssertEqual(model.saveTitle, "Save GIF")
        let single = try await model.save(to: target)
        XCTAssertEqual(single, target)
        assertDelays(try readDelays(single), [0.25])
        let firstBytes = try Data(contentsOf: single)

        model.trimStartFrame = 0
        model.trimEndFrame = 2
        let full = try await model.save(to: target)
        XCTAssertNotEqual(full, single)
        assertDelays(try readDelays(full), [0.02, 0.25, 0.1])
        XCTAssertEqual(try Data(contentsOf: single), firstBytes)
    }

    @MainActor
    func testImmediateLibraryAndRecentSavesKeepOriginalAndEarlierEdits() async throws {
        let original = try makeFolder().appendingPathComponent("loop.gif")
        let capture = try makeData()
        try GifWriter.writeGIF(capture, to: original)
        let originalBytes = try Data(contentsOf: original)

        let immediate = GifTrimmerViewModel(source: GifEditorSource(capture: capture), sourceURL: original)
        defer { immediate.close() }
        XCTAssertEqual(immediate.saveTitle, "Save a Copy")
        immediate.trimEndFrame = 1
        let first = try await immediate.save(to: original)
        let firstBytes = try Data(contentsOf: first)
        assertDelays(try readDelays(first), [0.1, 0.5])

        let library = GifTrimmerViewModel(source: try GifEditorSource(contentsOf: original), sourceURL: original)
        defer { library.close() }
        library.trimStartFrame = 1
        let sibling = GifTrimmerViewModel.trimmedCopyURL(for: original)
        XCTAssertEqual(sibling, first)
        let second = try await library.save(to: sibling)
        let secondBytes = try Data(contentsOf: second)
        assertDelays(try readDelays(second), [0.5, 0.2])

        let recent = GifTrimmerViewModel(source: try GifEditorSource(contentsOf: first), sourceURL: first)
        defer { recent.close() }
        XCTAssertEqual(recent.saveTitle, "Save a Copy")
        recent.speed = 2
        let third = try await recent.save(to: first)
        assertDelays(try readDelays(third), [0.05, 0.25])
        XCTAssertEqual(Set([original, first, second, third]).count, 4)
        XCTAssertEqual(try Data(contentsOf: original), originalBytes)
        XCTAssertEqual(try Data(contentsOf: first), firstBytes)
        XCTAssertEqual(try Data(contentsOf: second), secondBytes)
    }

    func testUniformCaptureAndBrandingPreserveTiming() throws {
        let source = try makeData()
        let uniform = try GifCaptureData(frames: source.frames, frameDelay: 0.1, maxWidth: 64)
        try withFolder { folder in
            let url = folder.appendingPathComponent("capture.gif")
            try GifWriter.writeGIF(uniform, to: url)
            assertDelays(try readDelays(url), [0.1, 0.1, 0.1])
            let branded = try BrandingOverlayProcessor.applyToGifData(source)
            XCTAssertEqual(branded.timing, source.timing)
            try GifWriter.writeGIF(branded, to: url)
            assertDelays(try readDelays(url), [0.1, 0.5, 0.2])
        }
    }

    func testFrameAlignmentAndSelectedImages() throws {
        let source = try makeData()
        XCTAssertThrowsError(try GifCaptureData(frames: source.frames, frameDelays: [0.1], maxWidth: 64))
        XCTAssertThrowsError(try GifCaptureData(frames: [], frameDelay: 0.1, maxWidth: 64))
        XCTAssertThrowsError(try source.replacingFrames(Array(source.frames.prefix(2))))
        let selected = try source.selecting(1...2, speed: 1)
        XCTAssertTrue(selected.frames[0] === source.frames[1])
        XCTAssertTrue(selected.frames[1] === source.frames[2])
        assertDelays(selected.timing.frameDelays, [0.5, 0.2])
    }

    @MainActor
    func testClickOverlayUsesCumulativeFrameTimes() async throws {
        guard let screen = NSScreen.screens.first,
              let displayID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID else {
            throw XCTSkip("A native display is required to map click coordinates.")
        }
        let source = try makeData()
        let region = CaptureRegion(sourceRect: CGRect(x: 0, y: 0, width: 64, height: 32),
                                   displayID: displayID, scaleFactor: 1)
        let point = CGPoint(x: screen.frame.minX + 16, y: screen.frame.maxY - 16)
        let style = MouseClickOverlayStyle(colorHex: "#FF0000", size: 10, strokeWidth: 2, opacity: 1, duration: 0.2)
        let actual = try MouseClickOverlayProcessor.overlayOnGif(
            gifData: source, region: region,
            events: [MouseClickEvent(timeOffset: 0.55, globalLocation: point, button: .left)], style: style
        )
        let baseline = try MouseClickOverlayProcessor.overlayOnGif(
            gifData: source, region: region,
            events: [MouseClickEvent(timeOffset: 100, globalLocation: point, button: .left)], style: style
        )
        XCTAssertEqual(actual.timing, source.timing)
        for index in 0...1 {
            XCTAssertEqual(try pixels(actual.frames[index]), try pixels(baseline.frames[index]))
        }
        // The third frame starts at 0.6s, not twice the average delay (0.533s).
        XCTAssertNotEqual(try pixels(actual.frames[2]), try pixels(baseline.frames[2]))
    }

    func testWindowClickRemainsAlignedInADownscaledGIF() throws {
        let source = try makeData()
        let frame = CGRect(x: -100, y: 100, width: 64, height: 32)
        let region = CaptureRegion(sourceRect: frame, displayID: 1, scaleFactor: 2)
        let click = MouseClickEvent(timeOffset: 0, globalLocation: CGPoint(x: -52, y: 124),
                                    button: .left, windowFrame: frame)
        let style = MouseClickOverlayStyle(colorHex: "#FF0000", size: 16, strokeWidth: 4, opacity: 1, duration: 0.2)
        let gif = try MouseClickOverlayProcessor.overlayOnGif(gifData: source, region: region, events: [click], style: style)
        let ring = CGRect(x: 42, y: 2, width: 12, height: 12)
        let before = try XCTUnwrap(source.frames[0].cropping(to: ring))
        let after = try XCTUnwrap(gif.frames[0].cropping(to: ring))
        XCTAssertNotEqual(try pixels(before), try pixels(after))
    }

    private func pixels(_ image: CGImage) throws -> Data {
        var data = Data(count: image.width * image.height * 4)
        try data.withUnsafeMutableBytes { bytes in
            let context = try XCTUnwrap(CGContext(
                data: bytes.baseAddress, width: image.width, height: image.height,
                bitsPerComponent: 8, bytesPerRow: image.width * 4,
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
            ))
            context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        }
        return data
    }

    func testMalformedInputAndFailedExportAreErrorsWithoutReplacingSource() throws {
        try withFolder { folder in
            let url = folder.appendingPathComponent("original.gif")
            let original = Data("not a GIF".utf8)
            try original.write(to: url)
            XCTAssertThrowsError(try GifEditorSource(contentsOf: url))
            XCTAssertThrowsError(try GifCaptureData(contentsOf: url))
            XCTAssertThrowsError(try GifWriter.writeGIF(makeData(maxWidth: 0), to: url))
            XCTAssertEqual(try Data(contentsOf: url), original)
            XCTAssertThrowsError(try GifWriter.writeGIF(makeData(), to: folder.appendingPathComponent("missing/output.gif")))
            XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.path), ["original.gif"])
        }
    }

    @MainActor
    private final class Clock {
        var delays: [Double] = []
        var actions: [@MainActor () -> Void] = []
        var cancelled: Set<Int> = []

        func schedule(_ delay: Double, _ action: @escaping @MainActor () -> Void) -> () -> Void {
            let index = actions.count
            delays.append(delay)
            actions.append(action)
            return { self.cancelled.insert(index) }
        }
    }

    @MainActor
    func testPlaybackWaitsForDisplayedFrameAndLoopsInclusiveRange() async throws {
        let clock = Clock()
        let model = GifTrimmerViewModel(gifData: try makeData(), schedulePlayback: clock.schedule)
        model.trimStartFrame = 1
        model.trimEndFrame = 2
        model.togglePlayback()
        XCTAssertEqual(model.currentFrameIndex, 1)
        XCTAssertEqual(clock.delays, [0.5])
        clock.actions[0]()
        XCTAssertEqual(model.currentFrameIndex, 2)
        XCTAssertEqual(model.currentDurationSeconds, 0.6, accuracy: 1e-12)
        XCTAssertEqual(clock.delays, [0.5, 0.2])
        clock.actions[1]()
        XCTAssertEqual(model.currentFrameIndex, 1)
        XCTAssertEqual(clock.delays, [0.5, 0.2, 0.5])
        model.stopPlayback()
    }

    @MainActor
    func testSpeedSeekAndStopRejectAlreadyQueuedTicks() async throws {
        let clock = Clock()
        let model = GifTrimmerViewModel(gifData: try makeData(), schedulePlayback: clock.schedule)
        model.togglePlayback()
        model.speed = 2
        clock.actions[0]()
        XCTAssertEqual(model.currentFrameIndex, 0)
        XCTAssertTrue(clock.cancelled.contains(0))
        XCTAssertEqual(clock.delays, [0.1, 0.05])
        model.seekTo(frame: 2)
        clock.actions[1]()
        XCTAssertEqual(model.currentFrameIndex, 2)
        XCTAssertEqual(clock.delays, [0.1, 0.05, 0.1])
        model.stopPlayback()
        clock.actions[2]()
        XCTAssertFalse(model.isPlaying)
        XCTAssertEqual(model.currentFrameIndex, 2)
        XCTAssertEqual(clock.actions.count, 3)
    }

    @MainActor
    func testOneFramePreviewAndFrameStepCancellation() async throws {
        let clock = Clock()
        let model = GifTrimmerViewModel(gifData: try makeData(delays: [0.5]), schedulePlayback: clock.schedule)
        model.togglePlayback()
        clock.actions[0]()
        XCTAssertEqual(model.currentFrameIndex, 0)
        XCTAssertEqual(clock.delays, [0.5, 0.5])
        model.stepFrame(by: 1)
        clock.actions[1]()
        XCTAssertFalse(model.isPlaying)
        XCTAssertEqual(model.currentFrameIndex, 0)
        XCTAssertEqual(clock.actions.count, 2)

        model.finalHold = 100
        model.toggleJoinPreview()
        XCTAssertEqual(clock.delays.last, 1.5)
        clock.actions[2]()
        XCTAssertTrue(model.isPreviewingJoin)
        XCTAssertEqual(clock.delays.last, 0.5)
        clock.actions[3]()
        XCTAssertFalse(model.isPlaying)
        XCTAssertFalse(model.isPreviewingJoin)
        XCTAssertEqual(model.edit.range, 0...0)
    }

    @MainActor
    func testLoopJoinPlaysTheHeldTailIntoTheVariableDelayHeadWithoutChangingTrim() async throws {
        let clock = Clock()
        let model = GifTrimmerViewModel(gifData: try makeData(delays: [0.1, 0.5, 0.2, 2.8, 0.1]),
                                        schedulePlayback: clock.schedule)
        defer { model.close() }
        model.trimStartFrame = 1
        model.trimEndFrame = 3
        model.speed = 2
        XCTAssertEqual(model.trimmedDurationSeconds, 1.75)
        model.finalHold = 100
        XCTAssertEqual(model.trimmedDurationSeconds, 2.75)

        model.toggleJoinPreview()
        XCTAssertTrue(model.isPreviewingJoin)
        XCTAssertEqual(model.instant, 75)
        XCTAssertEqual(model.currentFrameIndex, 3)
        XCTAssertEqual(clock.delays, [2])
        clock.actions[0]()
        XCTAssertEqual(model.currentFrameIndex, 1)
        clock.actions[1]()
        XCTAssertEqual(model.currentFrameIndex, 2)
        clock.actions[2]()
        XCTAssertEqual(model.currentFrameIndex, 3)
        XCTAssertEqual(clock.delays, [2, 0.25, 0.1, 0.65])
        clock.actions[3]()
        XCTAssertFalse(model.isPreviewingJoin)
        XCTAssertFalse(model.isPlaying)
        XCTAssertEqual(clock.actions.count, 4)
        XCTAssertEqual(model.edit.range, 1...3)

        model.toggleJoinPreview()
        model.seekTo(frame: 2)
        clock.actions[4]()
        XCTAssertFalse(model.isPlaying)
        XCTAssertEqual(model.currentFrameIndex, 2)
        XCTAssertEqual(model.edit.range, 1...3)
        let url = try await model.save(to: makeFolder().appendingPathComponent("join.gif"))
        assertDelays(try readDelays(url), [0.25, 0.1, 2.4])
    }

    @MainActor
    func testSingleFrameHoldInvalidatesFitAndSurvivesSavingAndReopening() async throws {
        let folder = try makeFolder()
        let original = folder.appendingPathComponent("one.gif")
        try GifWriter.writeGIF(makeData(delays: [0.2]), to: original)
        let originalBytes = try Data(contentsOf: original)
        let model = GifTrimmerViewModel(source: try GifEditorSource(contentsOf: original), sourceURL: original)
        defer { model.close() }
        model.preset = 1
        await model.measurementTask?.value
        await model.previewTask?.value
        XCTAssertTrue(model.canSave)
        XCTAssertEqual(model.winner?.samples.map(\.duration), [20])

        model.finalHold = 100
        XCTAssertNil(model.winner)
        XCTAssertFalse(model.canSave)
        XCTAssertFalse(model.edit.isOriginal)
        XCTAssertEqual(model.trimmedDurationSeconds, 1.2)
        await model.measurementTask?.value
        await model.previewTask?.value
        XCTAssertTrue(model.canSave)
        let winner = try XCTUnwrap(model.winner)
        XCTAssertEqual(winner.samples.map(\.duration), [120])
        let copy = try await model.save(to: original)
        assertDelays(try readDelays(copy), [1.2])
        XCTAssertEqual(try Data(contentsOf: copy), winner.file.data)
        XCTAssertEqual(try Data(contentsOf: original), originalBytes)
    }

    func testDisposalBeforeSelectionAndTransparentCropRoundTrip() throws {
        // Red canvas, green patch/previous, blue patch/background, green patch. The kept
        // range begins on a patch and its last frame needs a transparent pixel.
        let data = try XCTUnwrap(Data(base64Encoded:
            "R0lGODlhBAABAIEAAAAAAP8AAAD/AAAA/yH/C05FVFNDQVBFMi4wAwEAAAAh+QQFCgAAACwAAAAABAABAAACBAzDMAUAIfkEDTIAAAAsAAAAAAIAAQAAAgIEVQAh+QQJFAAAACwCAAAAAQABAAACAlwBACH5BAUjAAAALAMAAAABAAEAAAICVAEAOw=="))
        try withFolder { folder in
            let url = folder.appendingPathComponent("patches.gif")
            try data.write(to: url)
            let source = try GifEditorSource(contentsOf: url)
            let reader = source.reader()
            let blue = try pixels(reader.read(2))
            XCTAssertGreaterThan(blue[4], 200)
            XCTAssertGreaterThan(blue[10], 200)
            let last = try pixels(reader.read(3))
            XCTAssertEqual(last[11], 0)
            XCTAssertGreaterThan(last[13], 200)
            XCTAssertGreaterThan(try pixels(reader.read(1))[5], 200)

            let crop = CGRect(x: 1, y: 0, width: 3, height: 1)
            let edit = GifEdit(source: source, range: 1...3, speed: 1, crop: crop)
            let output = try GifFitter.trim(edit)
            let saved = try output.saveCopy(to: url)
            XCTAssertNotEqual(saved, url)
            XCTAssertEqual(try Data(contentsOf: url), data)
            let decoded = try GifCaptureData(contentsOf: saved)
            XCTAssertEqual(decoded.frames.map(\.width), [3, 3, 3])
            assertDelays(decoded.timing.frameDelays, [0.5, 0.2, 0.35])
            XCTAssertGreaterThan(try pixels(decoded.frames[0])[1], 200)
            XCTAssertEqual(try pixels(decoded.frames[2])[7], 0)

            let full = GifEdit(source: source, range: 0...3, speed: 1, crop: nil)
            guard case .winner(let reused) = try GifFitter.measure(full, limit: .init(bytes: data.count + 1, priority: .sharpText))
            else { return XCTFail("The untouched loop already fits") }
            XCTAssertEqual(reused.file.data, data)
        }
    }

    func testExactThresholdAndStagedPublicationOfAPreviewedCapture() throws {
        let source = GifEditorSource(capture: try makeData(delays: [0.1], maxWidth: 32))
        let edit = GifEdit(source: source, range: 0...0, speed: 2, crop: CGRect(x: 3, y: 0, width: 1, height: 1), finalHold: 100)
        let bytes = try GifFitter.trim(edit).byteCount
        for cap in [bytes - 1, bytes] {
            let result = try GifFitter.measure(edit, limit: .init(bytes: cap, priority: .smoothMotion))
            guard case .missed(let smallest) = result else { return XCTFail("Must be strictly below the cap") }
            XCTAssertEqual(smallest, bytes)
        }
        let result = try GifFitter.measure(edit, limit: .init(bytes: bytes + 1, priority: .sharpText))
        guard case .winner(let winner) = result else { return XCTFail("Expected a fitting single frame") }
        XCTAssertTrue(winner.file.loops)
        XCTAssertEqual(winner.samples.map(\.duration), [105])
        try withFolder { folder in
            let target = folder.appendingPathComponent("fit.gif")
            let original = Data("keep me".utf8)
            try original.write(to: target)
            XCTAssertThrowsError(try winner.saveCopy(to: folder.appendingPathComponent("missing/new.gif")))
            let copy = try winner.saveCopy(to: target)
            XCTAssertNotEqual(copy, target)
            XCTAssertEqual(try Data(contentsOf: target), original)
            XCTAssertEqual(try Data(contentsOf: copy), winner.file.data)
            XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.path).count, 2)
        }
    }

    @MainActor
    func testFittedSaveRetriesWithMeasuredBytesAndKeepsEarlierCopy() async throws {
        let folder = try makeFolder()
        let original = folder.appendingPathComponent("loop.gif")
        try GifWriter.writeGIF(makeData(), to: original)
        let originalBytes = try Data(contentsOf: original)
        let previous = folder.appendingPathComponent("loop (fitted).gif")
        try originalBytes.write(to: previous)

        let model = GifTrimmerViewModel(source: try GifEditorSource(contentsOf: original), sourceURL: original)
        defer { model.close() }
        model.trimStartFrame = 1
        model.preset = 1
        await model.measurementTask?.value
        await model.previewTask?.value
        XCTAssertEqual(model.saveTitle, "Save Fitted Copy")
        let measured = try XCTUnwrap(model.winner).file.data
        let canceled = Task { try await model.save(to: original) }
        canceled.cancel()
        do {
            _ = try await canceled.value
            XCTFail("A canceled save must not publish the fitted GIF")
        } catch is CancellationError {}
        do {
            _ = try await model.save(to: folder.appendingPathComponent("missing/output.gif"))
            XCTFail("The missing folder should prevent publication")
        } catch is CocoaError {}
        XCTAssertTrue(model.canSave)
        let copy = try await model.save(to: GifTrimmerViewModel.trimmedCopyURL(for: original))
        XCTAssertEqual(copy.lastPathComponent, "loop (fitted) 2.gif")
        XCTAssertEqual(try Data(contentsOf: copy), measured)
        XCTAssertEqual(try Data(contentsOf: previous), originalBytes)
        XCTAssertEqual(try Data(contentsOf: original), originalBytes)
    }

    private final class VideoFrames: @unchecked Sendable {
        private let lock = NSLock()
        private var readCount = 0
        private var releaseCount = 0
        let images: [CGImage]
        var reads: Int { lock.withLock { readCount } }
        var releases: Int { lock.withLock { releaseCount } }

        init(_ images: [CGImage]) { self.images = images }

        func source(starts: [Double], end: Double) throws -> GifEditorSource {
            try GifEditorSource.video(width: 64, height: 32, starts: starts, duration: end, suggestedName: "Demo.gif",
                                      readFrame: { [self] index in
                lock.withLock { readCount += 1 }
                return images[index]
            }, onClose: { [self] in lock.withLock { releaseCount += 1 } })
        }
    }

    @MainActor
    func testVideoSelectionSavesANewGifWhenItsSuggestedNameIsTaken() async throws {
        let video = VideoFrames(try makeData().frames)
        let source = try video.source(starts: [0, 0.1, 0.6], end: 0.8)
        let target = try makeFolder().appendingPathComponent(source.suggestedName)
        let previous = Data("earlier export".utf8)
        try previous.write(to: target)
        let model = GifTrimmerViewModel(source: source, sourceURL: nil)
        XCTAssertEqual(model.saveTitle, "Save GIF")
        let result = try await model.save(to: target)
        await model.close()?.value
        XCTAssertEqual(result.lastPathComponent, "Demo 2.gif")
        assertDelays(try readDelays(result), [0.1, 0.5, 0.2])
        XCTAssertEqual(try Data(contentsOf: target), previous)
        XCTAssertEqual(video.releases, 1)
    }

    @MainActor
    func testFileSizeShowsReadableDecimalUnitsAndKeepsStrictLimitDifferencesVisible() {
        let cap = 1_000_000
        let separator = Locale.current.decimalSeparator ?? "."
        XCTAssertEqual(GifTrimmerViewModel.fileSizeStatus(512, limit: cap), "File size: 512 bytes")
        XCTAssertEqual(GifTrimmerViewModel.fileSizeStatus(214_023, limit: cap), "File size: 214 KB")
        XCTAssertTrue(GifTrimmerViewModel.fileSizeStatus(214_023, limit: cap, includingBytes: true).contains("\(214_023.formatted()) bytes"))
        XCTAssertEqual(GifTrimmerViewModel.fileSizeStatus(1_249_678, limit: 2 * cap), "File size: 1\(separator)25 MB")
        XCTAssertEqual(GifTrimmerViewModel.fileSizeStatus(cap - 1, limit: cap), "File size: 999\(separator)999 KB")
        XCTAssertEqual(GifTrimmerViewModel.fileSizeStatus(cap, limit: cap), "Smallest tried: 1 MB. At the limit; needs 1 byte less.")
        XCTAssertEqual(GifTrimmerViewModel.fileSizeStatus(cap + 1, limit: cap), "Smallest tried: 1\(separator)000001 MB. 1 byte over limit.")
    }

    @MainActor
    func testComparingAndCancelingCropKeepsMeasuredOutputDistinctFromSourceSelection() async throws {
        let images = try makeData().frames
        let input = VideoFrames([images[0], images[0], images[2]])
        let model = GifTrimmerViewModel(source: try input.source(starts: [0, 0.1, 0.6], end: 0.8), sourceURL: nil)
        defer { model.close() }
        model.preset = 1
        await model.measurementTask?.value
        await model.previewTask?.value
        let winner = try XCTUnwrap(model.winner)
        let summary = model.outputSummary
        XCTAssertTrue(summary.contains("64 × 32 · 2 frames"))
        model.seekTo(frame: 1)
        model.selectPreview(fitted: false)
        model.startCrop()
        model.draft = CGRect(x: 0, y: 0, width: 40, height: 20)
        model.finishCrop(apply: false)
        XCTAssertFalse(model.showingFitted)
        XCTAssertEqual(model.currentFrameIndex, 1)
        XCTAssertEqual(model.selectionSummary, "3 of 3 source frames selected")
        XCTAssertEqual(model.outputSummary, summary)
        XCTAssertTrue(model.status.hasPrefix("File size: "))
        XCTAssertTrue(model.statusDetail.contains("\(winner.byteCount.formatted()) bytes"))
        XCTAssertTrue(model.canSave)
        model.trimStartFrame = 1
        XCTAssertNil(model.winner)
        XCTAssertFalse(model.canSave)
        XCTAssertNotEqual(model.outputSummary, summary)
    }

    func testVideoSelectionReplaysRelativeFramesAndBothGridsRetainTheLastState() throws {
        let video = VideoFrames(try makeData().frames)
        XCTAssertThrowsError(try video.source(starts: [0.1], end: 1))
        XCTAssertThrowsError(try video.source(starts: [0, 0], end: 1))
        XCTAssertThrowsError(try video.source(starts: [0, 1], end: 1))
        let source = try video.source(starts: [0, 0.1, 0.6], end: 0.8)
        let edit = GifEdit(source: source, range: 0...2, speed: 2, crop: nil)
        let result = try GifFitter.measure(edit, limit: .init(bytes: 1_000_000, priority: .sharpText))
        guard case .winner(let winner) = result else { return XCTFail("Expected a measured GIF") }
        XCTAssertEqual(winner.samples.map(\.duration), [5, 25, 10])
        XCTAssertEqual(video.reads, 6)
        XCTAssertTrue(try source.reader().read(0) === video.images[0])
        source.close()
        source.close()
        XCTAssertEqual(video.releases, 1)
        XCTAssertThrowsError(try source.reader().read(0))

        let motion = VideoFrames(try makeData(delays: Array(repeating: 0.1, count: 6)).frames)
        let short = try motion.source(starts: [0, 0.03, 0.06, 0.09, 0.59, 0.62], end: 0.625)
        defer { short.close() }
        let clip = GifEdit(source: short, range: 0...5, speed: 1, crop: CGRect(x: 0, y: 0, width: 50, height: 20))
        let sharp = clip.candidates(merged: clip.samples, priority: .sharpText)
        let smooth = clip.candidates(merged: clip.samples, priority: .smoothMotion)
        XCTAssertEqual(sharp[1].size.width, 50)
        XCTAssertLessThan(sharp[1].samples.count, 6)
        XCTAssertEqual(smooth[1].size.width, 40)
        XCTAssertEqual(smooth[1].samples.count, 6)
        XCTAssertLessThanOrEqual(sharp.count, 9)
        for pass in sharp + smooth {
            XCTAssertEqual(pass.samples.first?.sourceIndex, 0)
            XCTAssertEqual(pass.samples.last?.sourceIndex, 5)
            // The 0.5 cs tail is held for the 2 cs minimum, so 3+3+3+50+3+2.
            XCTAssertEqual(pass.samples.last?.duration, 2)
            XCTAssertEqual(pass.samples.map(\.duration).reduce(0, +), 64)
            XCTAssertTrue(pass.samples.contains { $0.sourceIndex == 3 && $0.duration >= 50 })
        }
    }

    func testCanceledVideoReadFinishesBeforeItsLeaseIsReleased() async throws {
        let frame = try makeData().frames[0]
        let reading = expectation(description: "Reading a frame")
        let resume = DispatchSemaphore(value: 0)
        let release = expectation(description: "Released the input once")
        let source = try GifEditorSource.video(width: 64, height: 32, starts: [0], duration: 1, suggestedName: "Test.gif",
                                              readFrame: { _ in
            reading.fulfill()
            guard resume.wait(timeout: .now() + 5) == .success else { throw GifEditorError.badFrame(0) }
            return frame
        }, onClose: { release.fulfill() })
        let read = Task.detached { try source.reader().read(0) }
        await fulfillment(of: [reading], timeout: 5)
        read.cancel()
        let close = Task.detached { source.close() }
        resume.signal()
        do {
            _ = try await read.value
            XCTFail("A canceled reader must not return its frame")
        } catch is CancellationError {}
        await close.value
        source.close()
        await fulfillment(of: [release], timeout: 5)
    }

    @MainActor
    func testChangingCropInvalidatesSaveAndAStaleMeasurementCannotPublish() async throws {
        let model = GifTrimmerViewModel(gifData: try makeData(maxWidth: 32))
        defer { model.close() }
        XCTAssertTrue(model.canSave)
        model.preset = 1
        let first = model.measurementTask
        XCTAssertFalse(model.canSave)
        model.startCrop()
        model.draft = CGRect(x: 2, y: 1, width: 30, height: 16)
        model.finishCrop(apply: true)
        await first?.value
        await model.measurementTask?.value
        let winner = try XCTUnwrap(model.winner)
        await model.previewTask?.value
        XCTAssertTrue(model.canSave)
        XCTAssertTrue(model.showingFitted)
        XCTAssertEqual(winner.file.width, 30)
        XCTAssertEqual(winner.file.height, 16)
        let decoded = try GifFrameReader(file: winner.file).read(0)
        XCTAssertEqual(try pixels(XCTUnwrap(model.currentFrameCGImage)), try pixels(decoded))
        model.seekTo(frame: 2)
        model.selectPreview(fitted: false)
        XCTAssertEqual(model.instant, 60)
        XCTAssertEqual(model.currentFrameIndex, 2)
        model.startCrop()
        model.draft = nil
        model.finishCrop(apply: false)
        XCTAssertEqual(model.edit.crop?.width, 30)
        model.speed = 2
        XCTAssertNil(model.winner)
        XCTAssertFalse(model.canSave)
        model.cancelMeasurement()
        await model.measurementTask?.value
        XCTAssertNil(model.winner)
        model.preset = 0
        XCTAssertTrue(model.canSave)
    }
}
