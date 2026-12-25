import Foundation

// MARK: - Pointer Track

/// The events of a recording made without the pointer, ready to draw it at any time (section 6.11
/// of the project format). It is made once for the events. A long recording has a hundred
/// thousand samples, so a frame only looks at the samples and clicks near its time, found by
/// binary search.
struct StudioPointerTrack: Equatable, Sendable {
    /// Samples in time order, samples with the same time in the order they were stored. Points
    /// are not clamped.
    let times: [Double]
    let xs: [Double]
    let ys: [Double]
    /// Index into `shapes` of each sample's image, or -1 when it names none there.
    let shapeIndices: [Int32]
    let hidden: [Bool]
    let shapes: [StudioCursorShape]
    /// Clicks in time order.
    let clickTimes: [Double]
    let clickXs: [Double]
    let clickYs: [Double]
    /// The times of every sample and click, in order: when the pointer is active.
    let activity: [Double]

    /// Nil unless the pointer is drawn by Studio and there is a sample to draw it from.
    static func make(
        capture: StudioCaptureInfo,
        cursor: [StudioCursorSample],
        clicks: [StudioClickEvent],
        shapes: [StudioCursorShape]
    ) -> StudioPointerTrack? {
        guard capture.drawsPointer, !cursor.isEmpty else { return nil }
        return StudioPointerTrack(cursor: cursor, clicks: clicks, shapes: shapes)
    }

    private init(cursor: [StudioCursorSample], clicks: [StudioClickEvent], shapes: [StudioCursorShape]) {
        // A later shape with the same id replaces an earlier one.
        var shapeIndexByID: [String: Int32] = [:]
        for (index, shape) in shapes.enumerated() where !shape.id.isEmpty {
            shapeIndexByID[shape.id] = Int32(index)
        }
        let samples = cursor.enumerated().sorted {
            if $0.element.t == $1.element.t { return $0.offset < $1.offset }
            return $0.element.t < $1.element.t
        }.map(\.element)
        times = samples.map(\.t)
        xs = samples.map(\.x)
        ys = samples.map(\.y)
        shapeIndices = samples.map { sample in sample.shape.flatMap { shapeIndexByID[$0] } ?? -1 }
        hidden = samples.map(\.isHidden)
        self.shapes = shapes

        let orderedClicks = clicks.enumerated().sorted {
            if $0.element.t == $1.element.t { return $0.offset < $1.offset }
            return $0.element.t < $1.element.t
        }.map(\.element)
        clickTimes = orderedClicks.map(\.t)
        clickXs = orderedClicks.map(\.x)
        clickYs = orderedClicks.map(\.y)
        activity = (times + clickTimes).sorted()
    }

    /// The latest sample at or before `time`, or the first when `time` is before all of them.
    func stepIndex(at time: Double) -> Int {
        max(0, firstIndex(in: times) { $0 > time } - 1)
    }

    /// `S(t)` of section 6.11: the step function averaged under a triangle `h` to each side.
    func smoothed(at time: Double, radius h: Double) -> (x: Double, y: Double) {
        guard h > 0 else {
            let index = stepIndex(at: time)
            return (xs[index], ys[index])
        }
        let count = times.count
        // A sample that has ended by t - h weighs exactly 0, so the sum starts at the first one
        // that has not. Its end is the next sample's time; the last sample never ends.
        var index = count - 1
        if count > 1 {
            var low = 0
            var high = count - 1
            while low < high {
                let mid = low + (high - low) / 2
                if (times[mid + 1] - time) / h > -1 {
                    high = mid
                } else {
                    low = mid + 1
                }
            }
            index = low
        }

        var x = 0.0
        var y = 0.0
        while index < count {
            let lo = index == 0 ? 0.0 : Self.triangleCDF((times[index] - time) / h)
            // From here on every sample starts at or after t + h and weighs exactly 0.
            if lo == 1 { break }
            let hi = index == count - 1 ? 1.0 : Self.triangleCDF((times[index + 1] - time) / h)
            let weight = hi - lo
            x += xs[index] * weight
            y += ys[index] * weight
            index += 1
        }
        return (x, y)
    }

    /// `P(t)` of section 6.11: the smoothed pointer, pulled onto each click while it happens.
    func pinned(at time: Double, radius h: Double) -> (x: Double, y: Double) {
        var (x, y) = smoothed(at: time, radius: h)
        guard h > 0, !clickTimes.isEmpty else { return (x, y) }
        // Only a click less than h away can pull. The window is wider so rounding never leaves one out.
        var index = firstIndex(in: clickTimes) { $0 >= time - 2 * h }
        while index < clickTimes.count, clickTimes[index] <= time + 2 * h {
            let tc = clickTimes[index]
            var r = h
            if index > 0 {
                r = min(r, (tc - clickTimes[index - 1]) / 2)
            }
            if index + 1 < clickTimes.count {
                r = min(r, (clickTimes[index + 1] - tc) / 2)
            }
            let d = abs(time - tc)
            if r > 0, d < r {
                let s = smoothed(at: tc, radius: h)
                let w = Self.ease(1 - d / r)
                x += w * (clickXs[index] - s.x)
                y += w * (clickYs[index] - s.y)
            }
            index += 1
        }
        return (x, y)
    }

    /// Overlapping clicks use the strongest pulse, so a double click never compounds the scale.
    /// `amount` is how far the pointer scales, held to the range of the Amount slider.
    func bounce(
        at time: Double,
        style: StudioClickBounceStyle = .pop,
        amount: Double = StudioCursorOverlay.defaultClickBounceAmount
    ) -> Double {
        let strength = StudioPointer.clampedBounceAmount(amount)
        if style == .spring {
            return 1 + strength * springOffset(at: time)
        }
        var index = firstIndex(in: clickTimes) { $0 > time - 0.3 }
        var pulse = 0.0
        while index < clickTimes.count, clickTimes[index] <= time {
            let elapsed = time - clickTimes[index]
            pulse = max(pulse, elapsed < 0.1 ? elapsed / 0.1 : (0.3 - elapsed) / 0.2)
            index += 1
        }
        let eased = Self.ease(pulse)
        return style == .press ? 1 - strength * eased : 1 + strength * eased
    }

    /// The spring of the click that moves the pointer most, from the click on for 0.6 seconds: it
    /// swells over 0.08 seconds, then swings about rest 2.5 times a second while it dies away. An
    /// earlier click wins a tie.
    private func springOffset(at time: Double) -> Double {
        var index = firstIndex(in: clickTimes) { $0 > time - 0.6 }
        var strongest = 0.0
        while index < clickTimes.count, clickTimes[index] <= time {
            let elapsed = time - clickTimes[index]
            index += 1
            guard elapsed < 0.6 else { continue }
            let offset: Double
            if elapsed < 0.08 {
                offset = Self.ease(elapsed / 0.08)
            } else {
                let settled = elapsed - 0.08
                offset = exp(-7 * settled) * cos(2 * Double.pi * 2.5 * settled)
            }
            if abs(offset) > abs(strongest) {
                strongest = offset
            }
        }
        return strongest
    }

    /// How visible a pointer that hides while idle is at `time`, from 0 to 1.
    func idleOpacity(at time: Double, radius h: Double, idleDelay idle: Double) -> Double {
        guard !activity.isEmpty else { return 0 }
        // The first activity whose visible span starts after t. Those before it start at or
        // before t, and the latest of them ends last; the first of those after starts first.
        let split = firstIndex(in: activity) { time < $0 - h }
        var distance = Double.infinity
        for index in max(0, split - 1)...min(activity.count - 1, split) {
            let a = activity[index]
            let lo = a - h
            let hi = a + h + idle
            let gap: Double
            if time < lo {
                gap = lo - time
            } else if time > hi {
                gap = time - hi
            } else {
                gap = 0
            }
            distance = min(distance, gap)
        }
        return 1 - StudioCanvasMath.clamped(distance / StudioPointer.fade, 0, 1)
    }

    /// The first index whose value meets `predicate`, which must be false and then true along
    /// `values`, or `values.count` when none does.
    private func firstIndex(in values: [Double], where predicate: (Double) -> Bool) -> Int {
        var low = 0
        var high = values.count
        while low < high {
            let mid = low + (high - low) / 2
            if predicate(values[mid]) {
                high = mid
            } else {
                low = mid + 1
            }
        }
        return low
    }

    static func triangleCDF(_ u: Double) -> Double {
        if u <= -1 { return 0 }
        if u <= 0 { return (u + 1) * (u + 1) / 2 }
        if u < 1 { return 1 - (1 - u) * (1 - u) / 2 }
        return 1
    }

    static func ease(_ value: Double) -> Double {
        value * value * (3 - 2 * value)
    }
}

// MARK: - Pointer

/// The pointer as drawn at one time.
struct StudioPointerState: Equatable, Sendable {
    /// `P(t)`, in normalized coordinates of the screen frame.
    var x: Double
    var y: Double
    var shape: StudioCursorShape
    var opacity: Double
}

/// The pointer and where it lands on the canvas.
struct StudioPointerDrawing: Equatable, Sendable {
    var state: StudioPointerState
    /// In canvas pixels, top-left origin.
    var rect: StudioRect
}

/// Section 6.11 of the project format: the pointer Studio draws over a recording made without it.
enum StudioPointer {
    static let mostSmoothing = 0.3
    static let fade = 0.25
    static let smallestSize = 0.25
    static let largestSize = 10.0
    static let shortestIdleDelay = 0.5
    static let longestIdleDelay = 10.0
    static let smallestBounceAmount = 0.1
    static let largestBounceAmount = 0.8

    /// How far a click bounce scales the pointer, held to the range of the Amount slider.
    static func clampedBounceAmount(_ amount: Double) -> Double {
        guard amount.isFinite else { return StudioCursorOverlay.defaultClickBounceAmount }
        return StudioCanvasMath.clamped(amount, smallestBounceAmount, largestBounceAmount)
    }

    /// The smoothing radius `h`, in seconds.
    static func smoothingRadius(_ overlay: StudioCursorOverlay) -> Double {
        mostSmoothing * StudioCanvasMath.clamped(overlay.smoothing, 0, 1)
    }

    /// The pointer at source time `time`, or nil when none is drawn.
    static func state(at time: Double, events: StudioEvents, overlay: StudioCursorOverlay) -> StudioPointerState? {
        guard overlay.enabled, let track = events.pointerTrack else { return nil }
        let current = track.stepIndex(at: time)
        let shapeIndex = Int(track.shapeIndices[current])
        guard !track.hidden[current], shapeIndex >= 0 else { return nil }
        let h = smoothingRadius(overlay)
        let point = track.pinned(at: time, radius: h)
        let opacity = overlay.hideWhenIdle
            ? track.idleOpacity(
                at: time,
                radius: h,
                idleDelay: StudioCanvasMath.clamped(overlay.idleDelay, shortestIdleDelay, longestIdleDelay)
            )
            : 1
        guard opacity > 0 else { return nil }
        return StudioPointerState(x: point.x, y: point.y, shape: track.shapes[shapeIndex], opacity: opacity)
    }

    /// The pointer of `project` at source time `time` on a resolved `frame`, or nil when none is
    /// drawn. A frame without a screen, or with a screen that is not drawn, has no pointer.
    static func drawing(
        at time: Double,
        project: StudioProject,
        events: StudioEvents,
        frame: StudioResolvedFrame
    ) -> StudioPointerDrawing? {
        guard let track = events.pointerTrack,
              let screen = frame.screen,
              screen.opacity > 0,
              screen.source.width > 0,
              screen.source.height > 0,
              let state = state(at: time, events: events, overlay: project.overlays.cursor)
        else { return nil }
        let k = StudioRenderGeometry.canvasPixelsPerCapturePoint(
            screen: screen,
            capture: events.capture,
            screenSourceWidth: project.sources.screen.width
        )
        // The shape is in points, as the real pointer was, so 100% is as large on the screen as
        // the pointer was while recording.
        let cursor = project.overlays.cursor
        let bounce = cursor.clickBounce
            ? track.bounce(at: time, style: cursor.clickBounceStyle, amount: cursor.clickBounceAmount)
            : 1
        let s = k * StudioCanvasMath.clamped(cursor.size, smallestSize, largestSize) * bounce
        let r = screen.rect
        let source = screen.source
        let cx = r.x + (state.x - source.x) / source.width * r.width
        let cy = r.y + (state.y - source.y) / source.height * r.height
        let shape = state.shape
        return StudioPointerDrawing(
            state: state,
            rect: StudioRect(x: cx - shape.hotX * s, y: cy - shape.hotY * s, width: shape.width * s, height: shape.height * s)
        )
    }
}

/// The stops of the pointer size slider, as in the Windows app: 25% to 200% in steps of 5%, then up
/// to 1000% in steps of 25%. Fine control where the pointer is usually set and a short way to the
/// huge sizes, with 100% one stop of its own. A project stores any size in range, and the slider
/// shows the nearest stop.
enum StudioPointerSizeScale {
    private static let firstPercent = 25
    private static let fineStepPercent = 5
    private static let fineLastPercent = 200
    private static let coarseStepPercent = 25
    private static let lastPercent = 1000
    private static let fineLastPosition = (fineLastPercent - firstPercent) / fineStepPercent

    /// The position of the last stop. The first is 0.
    static let lastPosition = fineLastPosition + (lastPercent - fineLastPercent) / coarseStepPercent
    /// The position of 100%.
    static let defaultPosition = (100 - firstPercent) / fineStepPercent

    /// The size at a stop, as a multiplier. A position out of range gives the first or last.
    static func size(at position: Double) -> Double {
        let value = position.isFinite ? position : Double(defaultPosition)
        let stop = Int(min(max(value, 0), Double(lastPosition)).rounded())
        let percent = stop <= fineLastPosition
            ? firstPercent + stop * fineStepPercent
            : fineLastPercent + (stop - fineLastPosition) * coarseStepPercent
        return Double(percent) / 100
    }

    /// The stop nearest a size. A size out of range gives the first or last.
    static func position(for size: Double) -> Double {
        let percent = min(max(size.isFinite ? size * 100 : 100, Double(firstPercent)), Double(lastPercent))
        if percent <= Double(fineLastPercent) {
            return ((percent - Double(firstPercent)) / Double(fineStepPercent)).rounded()
        }
        return Double(fineLastPosition) + ((percent - Double(fineLastPercent)) / Double(coarseStepPercent)).rounded()
    }

    /// For example "100%", or "137.5%" for a size no stop has. A size out of range reads clamped,
    /// as it is drawn.
    static func text(for size: Double) -> String {
        let clamped = min(max(size.isFinite ? size : 1, StudioPointer.smallestSize), StudioPointer.largestSize)
        let percent = (clamped * 1000).rounded() / 10
        return percent == percent.rounded() ? "\(Int(percent))%" : String(format: "%.1f%%", percent)
    }
}
