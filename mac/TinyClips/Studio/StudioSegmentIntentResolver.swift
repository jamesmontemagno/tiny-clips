import Foundation

/// A segment of a plan that is to be recorded, and where it stands among the plan's segments.
struct StudioSegmentRecordingRequest: Equatable, Sendable {
    var segment: StudioPlanSegment
    var number: Int
    var count: Int

    /// What the setup panel and the recording controls show, such as "Segment 2 of 5 — Demo".
    var cue: String {
        let title = segment.title.trimmingCharacters(in: .whitespacesAndNewlines)
        return "Segment \(number) of \(count) — \(title.isEmpty ? StudioPlanTemplate.untitledSegment : title)"
    }

    /// The script the teleprompter shows instead of the saved transcript, or nil.
    var script: String? {
        guard let script = segment.script, !script.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return nil
        }
        return script
    }
}

/// What a name hint matched: the index of the one candidate, or how many there were.
enum StudioHintMatch: Equatable, Sendable {
    case unspecified
    case matched(Int)
    case noMatch
    case ambiguous(Int)
}

/// A connected display, by every name it can be called, in the order the app lists displays.
struct StudioDisplayCandidate: Equatable, Sendable {
    var names: [String]
    var width: Int
    var height: Int

    static let builtInName = "Built-in Display"

    /// Every name a display answers to, its best known first: its own, "Built-in Display", "Display N".
    static func names(index: Int, localizedName: String?, isBuiltIn: Bool) -> [String] {
        var names: [String] = []
        if let name = localizedName?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty {
            names.append(name)
        }
        if isBuiltIn, !names.contains(where: { $0.caseInsensitiveCompare(builtInName) == .orderedSame }) {
            names.append(builtInName)
        }
        names.append("Display \(index + 1)")
        return names
    }
}

/// A window that can be recorded.
struct StudioWindowCandidate: Equatable, Sendable {
    var title: String
    var appName: String
}

/// A microphone or camera. An empty ID is the system default, which no hint names.
struct StudioDeviceCandidate: Equatable, Sendable {
    var id: String
    var name: String
}

/// What can be recorded and with what, right now, for a segment.
struct StudioSegmentEnvironment: Sendable {
    var displays: [StudioDisplayCandidate]
    var windows: [StudioWindowCandidate] = []
    var microphones: [StudioDeviceCandidate] = []
    var cameras: [StudioDeviceCandidate] = []
}

/// A region in the pixels of a display, from its top left.
struct StudioPixelRect: Equatable, Sendable {
    var x: Int
    var y: Int
    var width: Int
    var height: Int
}

/// A segment's capture and recording intent matched to this Mac. A target that is not set leaves
/// the choice to the user; one that was asked for and cannot be matched to exactly one display or
/// window is said in `notices`, and the user is asked to choose.
struct StudioSegmentResolution: Equatable, Sendable {
    var mode: StudioCaptureMode = .ask
    /// The display to record, or the one a region is on.
    var displayIndex: Int?
    var windowIndex: Int?
    /// The region in pixels of the display at `displayIndex`.
    var region: StudioPixelRect?
    /// True when the intent named a target that is not here: the user chooses, not the app.
    var targetUnavailable = false

    var recordMicrophone: Bool?
    var recordSystemAudio: Bool?
    var webcamEnabled: Bool?
    /// The matched microphone, or nil to keep the saved one.
    var microphoneDeviceID: String?
    /// The matched camera, or nil to keep the saved one.
    var webcamDeviceID: String?

    /// Sentences for the user: what the segment asks for that is not here.
    var notices: [String] = []
    /// The display or window the segment named that is not here, said before the user picks one.
    var targetNotice: String?
    /// The microphone or camera the segment named that is not here, said where devices are chosen.
    var deviceNotices: [String] = []

    /// Whether the target is known without asking. A camera segment has no target to resolve.
    var isTargetResolved: Bool {
        switch mode {
        case .screen: return displayIndex != nil
        case .window: return windowIndex != nil
        case .region: return displayIndex != nil && region != nil
        case .ask, .camera: return false
        }
    }
}

/// Matches the intent of a segment (studio-project-format.md section 17) to the displays, windows
/// and devices there are: names case-insensitively and exactly first, then by a unique substring;
/// a display by its zero-based index when its name does not match one. Never substitutes.
enum StudioSegmentIntentResolver {
    static func resolve(_ segment: StudioPlanSegment, in environment: StudioSegmentEnvironment) -> StudioSegmentResolution {
        var notices: [String] = []
        var resolution = resolveCapture(segment.capture, environment: environment, notices: &notices)
        let targetNotice = notices.first

        if let recording = segment.recording {
            resolution.recordMicrophone = recording.microphone
            resolution.recordSystemAudio = recording.systemAudio
            resolution.webcamEnabled = recording.camera
            resolution.microphoneDeviceID = matchDevice(recording.microphoneDevice, in: environment.microphones,
                                                        kind: "microphone", notices: &notices)
            resolution.webcamDeviceID = matchDevice(recording.cameraDevice, in: environment.cameras,
                                                    kind: "camera", notices: &notices)
        }

        resolution.notices = notices
        resolution.targetNotice = targetNotice
        resolution.deviceNotices = Array(notices.dropFirst(targetNotice == nil ? 0 : 1))
        return resolution
    }

    /// The one candidate a hint names: exactly (ignoring case) by any of its names, or when there
    /// is none, by the one whose name contains the hint. More than one exact match is ambiguous.
    static func matchHint<T>(_ hint: String?, in candidates: [T], names: (T) -> [String]) -> StudioHintMatch {
        guard let wanted = hint?.trimmingCharacters(in: .whitespacesAndNewlines), !wanted.isEmpty else {
            return .unspecified
        }
        let exact = matching(candidates, names: names) {
            $0.trimmingCharacters(in: .whitespacesAndNewlines).caseInsensitiveCompare(wanted) == .orderedSame
        }
        if !exact.isEmpty { return single(exact) }
        return single(matching(candidates, names: names) { $0.range(of: wanted, options: .caseInsensitive) != nil })
    }

    /// A normalized region in the pixels of a display, rounded and kept on it. Nil when what is
    /// left of it has no width or height.
    static func pixels(of region: StudioPlanRegion, width: Int, height: Int) -> StudioPixelRect? {
        guard width > 0, height > 0, region.isValid else { return nil }
        func scaled(_ value: Double, _ size: Int) -> Int {
            Int((value * Double(size)).rounded(.toNearestOrEven))
        }
        let x = min(max(scaled(region.x, width), 0), width - 1)
        let y = min(max(scaled(region.y, height), 0), height - 1)
        let right = min(max(scaled(region.x + region.width, width), 0), width)
        let bottom = min(max(scaled(region.y + region.height, height), 0), height)
        guard right > x, bottom > y else { return nil }
        return StudioPixelRect(x: x, y: y, width: right - x, height: bottom - y)
    }

    private static func resolveCapture(
        _ capture: StudioPlanCapture?,
        environment: StudioSegmentEnvironment,
        notices: inout [String]
    ) -> StudioSegmentResolution {
        let mode = capture?.mode ?? .ask
        switch mode {
        case .screen:
            let display = resolveDisplay(capture?.display, in: environment.displays, ask: "Choose a display.", notices: &notices)
            return StudioSegmentResolution(mode: mode, displayIndex: display,
                                           targetUnavailable: display == nil && !notices.isEmpty)
        case .window:
            let window = resolveWindow(capture?.window, in: environment.windows, notices: &notices)
            return StudioSegmentResolution(mode: mode, windowIndex: window,
                                           targetUnavailable: window == nil && !notices.isEmpty)
        case .region:
            let display = resolveDisplay(capture?.display, in: environment.displays,
                                         ask: "Choose the display to record the region on.", notices: &notices)
            var region: StudioPixelRect?
            if let display, let normalized = capture?.region {
                let chosen = environment.displays[display]
                region = pixels(of: normalized, width: chosen.width, height: chosen.height)
            }
            return StudioSegmentResolution(mode: mode, displayIndex: display, region: region,
                                           targetUnavailable: display == nil && !notices.isEmpty)
        case .camera:
            // A display, window or region the plan names is ignored: the camera is the only source.
            return StudioSegmentResolution(mode: .camera)
        case .ask:
            return StudioSegmentResolution()
        }
    }

    private static func resolveDisplay(
        _ display: StudioPlanDisplay?,
        in displays: [StudioDisplayCandidate],
        ask: String,
        notices: inout [String]
    ) -> Int? {
        let name = display?.name?.trimmingCharacters(in: .whitespacesAndNewlines)
        let index = display?.index
        if (name ?? "").isEmpty, index == nil {
            // Nothing was named: with one display there is nothing to choose.
            return displays.count == 1 ? 0 : nil
        }

        let match = matchHint(name, in: displays, names: \.names)
        if case .matched(let found) = match { return found }
        if let index, displays.indices.contains(index) { return index }

        let missing: String
        switch match {
        case .ambiguous(let count):
            missing = "\(count) displays match “\(name ?? "")”."
        case .noMatch:
            missing = "The display “\(name ?? "")” isn't connected."
        case .unspecified, .matched:
            missing = "Display \((index ?? 0) + 1) isn't connected."
        }
        notices.append("\(missing) \(ask)")
        return nil
    }

    private static func resolveWindow(
        _ window: StudioPlanWindow?,
        in windows: [StudioWindowCandidate],
        notices: inout [String]
    ) -> Int? {
        let appName = window?.appName?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let title = window?.titleContains?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        if appName.isEmpty, title.isEmpty { return nil }

        var candidates = Array(windows.indices)
        if !appName.isEmpty {
            let exact = candidates.filter {
                windows[$0].appName.trimmingCharacters(in: .whitespacesAndNewlines).caseInsensitiveCompare(appName) == .orderedSame
            }
            candidates = !exact.isEmpty
                ? exact
                : candidates.filter { windows[$0].appName.range(of: appName, options: .caseInsensitive) != nil }
        }
        if !title.isEmpty {
            candidates = candidates.filter { windows[$0].title.range(of: title, options: .caseInsensitive) != nil }
        }
        if candidates.count == 1 { return candidates[0] }

        let described: String
        switch (appName.isEmpty, title.isEmpty) {
        case (false, false): described = "“\(appName)” with “\(title)” in its title"
        case (false, true): described = "“\(appName)”"
        default: described = "“\(title)” in its title"
        }
        notices.append(candidates.isEmpty
            ? "No open window matches \(described). Choose a window."
            : "\(candidates.count) windows match \(described). Choose a window.")
        return nil
    }

    private static func matchDevice(
        _ hint: String?,
        in devices: [StudioDeviceCandidate],
        kind: String,
        notices: inout [String]
    ) -> String? {
        let named = devices.filter { !$0.id.isEmpty }
        let wanted = hint?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        switch matchHint(hint, in: named, names: { [$0.name] }) {
        case .matched(let index):
            return named[index].id
        case .noMatch:
            notices.append("No \(kind) matches “\(wanted)”. Choose one before recording.")
            return nil
        case .ambiguous(let count):
            notices.append("\(count) \(kind)s match “\(wanted)”. Choose one before recording.")
            return nil
        case .unspecified:
            return nil
        }
    }

    private static func matching<T>(_ candidates: [T], names: (T) -> [String], where matches: (String) -> Bool) -> [Int] {
        candidates.indices.filter { index in
            names(candidates[index]).contains { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && matches($0) }
        }
    }

    private static func single(_ found: [Int]) -> StudioHintMatch {
        switch found.count {
        case 0: return .noMatch
        case 1: return .matched(found[0])
        default: return .ambiguous(found.count)
        }
    }
}
