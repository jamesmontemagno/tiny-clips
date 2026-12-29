import SwiftUI

enum StudioNarrationLabelStyle {
    static func opacity(selected: Bool, isNarration: Bool, contrast: ColorSchemeContrast) -> Double {
        selected && isNarration && contrast != .increased ? 0.18 : 1
    }
}

struct StudioAddNarration: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var shown = false
    @State private var devices: [MicrophoneDeviceOption] = []
    @State private var deviceID = CaptureSettings.shared.selectedMicrophoneID

    var body: some View {
        Button("Narration", systemImage: StudioSymbol.addNarration) {
            viewModel.pause()
            devices = [MicrophoneDeviceOption(id: "", name: "System default")] + MicrophoneDeviceCatalog.availableOptions()
            shown = true
        }
        .disabled(!viewModel.canAddNarration)
        .help("Record or import speech at the project playhead. Move before the end of the video to add narration.")
        .popover(isPresented: $shown) {
            VStack(alignment: .leading, spacing: 12) {
                Text("Narrate from \(StudioEditorModel.formattedTime(viewModel.projectPlayhead))").font(.headline)
                let chosen = devices.first { $0.id == deviceID }
                Picker("Microphone", selection: $deviceID) {
                    if chosen == nil { Text("Unavailable").tag(deviceID) }
                    ForEach(devices) { Text($0.name).tag($0.id) }
                }
                Text("After a 3-second countdown, the video plays silently from the playhead while you record. Its original audio stays in the mix unless you mute it.")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                Button("Record Microphone", systemImage: "record.circle") {
                    if let chosen { shown = false; viewModel.recordNarration(chosen) }
                }
                .buttonStyle(.borderedProminent)
                .disabled(chosen == nil)
                Divider()
                Button("Import Spoken Recording…", systemImage: "waveform") {
                    shown = false
                    viewModel.importNarration()
                }
            }
            .padding(16).frame(width: 300)
        }
    }
}

struct StudioNarrationTransport: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        HStack(spacing: 8) {
            if let seconds = viewModel.narrationCountdown {
                Label("Recording starts in \(seconds)", systemImage: "timer").font(.headline).monospacedDigit()
            } else {
                Image(systemName: "record.circle.fill").foregroundStyle(.red)
                    .accessibilityLabel("Recording narration")
                ProgressView(value: viewModel.narrationLevel).frame(width: 64)
                    .help(viewModel.narrationInput).accessibilityLabel("Microphone level, \(viewModel.narrationInput)")
                Text(StudioEditorModel.formattedTime(viewModel.narrationElapsed)).monospacedDigit()
                Button("Stop", systemImage: "stop.fill") { viewModel.stopNarration() }
                    .labelStyle(.iconOnly).buttonStyle(.borderedProminent).help("Keep this recording (Space)")
                Button("Retry", systemImage: "arrow.counterclockwise") { viewModel.retryNarration() }
                    .labelStyle(.iconOnly)
                    .help("Discard this take and record again from the same playhead after the countdown")
                    .accessibilityHint("Discards only this unsaved narration and repeats the countdown.")
            }
            Button("Cancel", systemImage: "xmark") { viewModel.cancelAssembly() }
                .labelStyle(.iconOnly).help("Discard this recording (Escape)")
        }
        .padding(12).background(.regularMaterial, in: RoundedRectangle(cornerRadius: 8))
    }
}

struct StudioAudioInspector<Original: View>: View {
    @ObservedObject var viewModel: StudioViewModel
    @ViewBuilder let original: () -> Original
    @State private var showsSystemCleanup = false

    var body: some View {
        StudioInspectorSection(title: "Add") {
            HStack(spacing: 8) {
                StudioAddNarration(viewModel: viewModel)
                Button("Music…", systemImage: StudioSymbol.addMusic) { viewModel.importMusic() }
                    .disabled(!viewModel.canAddMusic)
                    .help("Import a song to play under the video. It starts after the last music, or at the start of the video.")
            }
        }
        if !viewModel.narration.isEmpty {
            StudioInspectorSection(title: "Select track") {
                InspectorMenuPicker(label: "Select track", selection: Binding(
                    get: { viewModel.selectedNarration?.id ?? "" },
                    set: { viewModel.selectSound(narrationID: $0.isEmpty ? nil : $0) }
                ), value: viewModel.selectedNarration.map(narrationLabel) ?? "Original audio") {
                    Text("Original audio").tag("")
                    ForEach(viewModel.narration.filter { !$0.isMusic } + viewModel.music) { clip in
                        Text(narrationLabel(clip)).tag(clip.id)
                    }
                }
            }
        }
        if let clip = viewModel.selectedNarration {
            narrationControls(clip).id(clip.id)
            if !clip.isMusic {
                StudioLiveControls(editorState: viewModel.editorState) { narrationCleanup(clip.id) }
            }
        } else {
            StudioInspectorSection(title: "Original audio") { original() }
            StudioLiveControls(editorState: viewModel.editorState) { originalCleanup }
                .id(viewModel.selectedClipID)
            silenceControls.id(viewModel.selectedClipID)
        }
    }

    private static var cleanupNote: String { "Cleaned on this Mac in preview and export. Your recordings don’t change." }

    @ViewBuilder private var originalCleanup: some View {
        if let editor = viewModel.editor, !editor.voiceCleanupTargets.isEmpty {
            let targets = editor.voiceCleanupTargets
            let isMuted = editor.project.audio.muted
            StudioInspectorSection(title: "Voice cleanup") {
                if targets.contains(.microphone) {
                    cleanupControls(.microphone, editor.voiceCleanup(.microphone), name: "Microphone")
                        .disabled(isMuted)
                }
                if targets.contains(.system) {
                    let isMixed = !editor.hasSystemSoundTrack
                    let name = isMixed ? "Recording audio" : "Computer audio"
                    let system = editor.voiceCleanup(.system)
                    if targets.contains(.microphone) {
                        DisclosureGroup(isExpanded: Binding(get: { showsSystemCleanup || system.isActive },
                                                            set: { showsSystemCleanup = $0 })) {
                            cleanupControls(.system, system, name: name)
                        } label: {
                            Text("Also clean computer audio")
                        }
                        .disabled(isMuted)
                        .help("Computer audio is left as recorded unless you clean it here")
                    } else {
                        cleanupControls(.system, system, name: name)
                            .disabled(isMuted)
                        Text("This recording keeps the microphone and computer audio in one track, so cleanup applies to both.")
                            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    }
                }
                Text(Self.cleanupNote)
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func cleanupControls(_ target: StudioAudioCleanupTarget, _ cleanup: StudioVoiceCleanup, name: String) -> some View {
        StudioVoiceCleanupControls(
            name: name, cleanup: cleanup,
            setReduceNoise: { viewModel.setVoiceCleanup(target, reduceNoise: $0) },
            setLevelVoice: { viewModel.setVoiceCleanup(target, levelVoice: $0) },
            setNoiseStrength: { viewModel.setVoiceCleanupStrength(target, noise: $0) },
            setLevelStrength: { viewModel.setVoiceCleanupStrength(target, level: $0) },
            onEditingChanged: gestureChanged
        )
    }

    @ViewBuilder private func narrationCleanup(_ id: String) -> some View {
        if let clip = viewModel.narration.first(where: { $0.id == id }) {
            let cleanup = clip.cleanup ?? StudioVoiceCleanup()
            StudioInspectorSection(title: "Voice cleanup") {
                StudioVoiceCleanupControls(
                    name: "Narration", cleanup: cleanup,
                    setReduceNoise: { viewModel.setNarrationCleanup(id, reduceNoise: $0) },
                    setLevelVoice: { viewModel.setNarrationCleanup(id, levelVoice: $0) },
                    setNoiseStrength: { viewModel.setNarrationCleanup(id, noiseStrength: $0) },
                    setLevelStrength: { viewModel.setNarrationCleanup(id, levelStrength: $0) },
                    onEditingChanged: gestureChanged
                )
                .disabled(clip.muted)
                Text(Self.cleanupNote)
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    /// One slider drag is one undo step.
    private func gestureChanged(_ isEditing: Bool) {
        if isEditing { viewModel.beginGesture() } else { viewModel.endGesture() }
    }

    private func narrationLabel(_ clip: StudioAudioClip) -> String {
        "\(clip.isMusic && !clip.name.isEmpty ? "Music: " : "")\(clip.title) · \(StudioEditorModel.formattedTime(clip.projectStart))\(clip.muted ? " · Muted" : "")\(clip.projectEnd > viewModel.videoDuration ? " · Past end" : "")"
    }

    private func narrationControls(_ clip: StudioAudioClip) -> some View {
        let kind = clip.isMusic ? "music" : "narration"
        return StudioInspectorSection(title: clip.isMusic ? "Music" : "Narration") {
            Toggle("Mute \(kind)", isOn: Binding(get: { clip.muted }, set: { viewModel.editNarration(clip.id, muted: $0) }))
            StudioLiveControls(editorState: viewModel.editorState) {
                let volume = viewModel.narration.first { $0.id == clip.id }?.volume ?? clip.volume
                StudioSliderRow(title: "Volume", accessibilityTitle: "\(kind.capitalized) volume", value: volume, range: 0...1,
                                step: 0.01, valueText: "\(Int((volume * 100).rounded()))%",
                                onChange: { viewModel.setAudioClipGain(clip.id, volume: $0) },
                                onEditingChanged: gestureChanged)
            }
            .disabled(clip.muted)
            time("Video start", clip.projectStart) { viewModel.editNarration(clip.id, projectStart: $0) }
            time("Audio in", clip.sourceStart) { viewModel.editNarration(clip.id, sourceStart: $0) }
            time("Audio out", clip.sourceEnd) { viewModel.editNarration(clip.id, sourceEnd: $0) }
            if let music = clip.music {
                time("Fade in", music.fadeIn, minimum: 0) { viewModel.editMusicFades(clip.id, fadeIn: $0) }
                    .disabled(clip.muted)
                time("Fade out", music.fadeOut, minimum: 0) { viewModel.editMusicFades(clip.id, fadeOut: $0) }
                    .disabled(clip.muted)
            }
            Text(clip.projectEnd > viewModel.videoDuration ? "Audio past the end of the video is kept but not played."
                 : clip.isMusic ? "Music keeps its place when you edit the picture. Overlapping music with fades crossfades."
                 : "Video start stays fixed when you edit the picture.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if clip.isMusic {
                Button("Replace Music…", systemImage: "arrow.triangle.2.circlepath") { viewModel.importMusic(replacing: clip.id) }
                    .disabled(!viewModel.canAddMusic)
                    .help("Play another song from the same start, keeping volume and fades")
            }
            Button(clip.isMusic ? "Remove Music" : "Remove Narration", systemImage: "minus.circle") { viewModel.editNarration(clip.id, remove: true) }
                .help("Remove this \(kind) from the mix, not the project files")
        }
    }

    private var silenceControls: some View {
        StudioInspectorSection(title: "Silences") {
            Button("Add Silence", systemImage: StudioSymbol.addSilence) { viewModel.addSilence() }
                .disabled(!viewModel.canAssemble || viewModel.playhead >= (viewModel.editor?.sourceDuration ?? 0))
            let ranges = viewModel.silences
            if !ranges.isEmpty {
                let index = min(viewModel.selectedSilenceIndex ?? 0, ranges.count - 1)
                Picker("Silence", selection: Binding(get: { index }, set: { viewModel.selectSound(silence: $0) })) {
                    ForEach(ranges.indices, id: \.self) { i in
                        Text("\(i + 1) · \(StudioEditorModel.formattedTime(ranges[i].start))").tag(i)
                    }
                }
                time("Silence start", ranges[index].start, tenths: true) { viewModel.editSilence(index, part: .start, to: $0) }
                time("Silence end", ranges[index].end, tenths: true) { viewModel.editSilence(index, part: .end, to: $0) }
                Button("Remove Silence", systemImage: "minus.circle") { viewModel.removeSilence(index) }
            }
            Text("Silences follow this clip’s source time. They don’t mute narration, remove captions, or erase the original recording.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }

    private func time(_ label: String, _ value: Double, tenths: Bool = false, minimum: Double? = nil,
                      set: @escaping (Double) -> Void) -> some View {
        let shown = tenths ? (value * 10).rounded() / 10 : value
        let binding = Binding(get: { shown }, set: { entered in
            let value = minimum.map { max($0, entered) } ?? entered
            if value != shown { set(value) }
        })
        return HStack {
            Text(label)
            Spacer(minLength: 4)
            TextField(label, value: binding, format: .number.precision(.fractionLength(tenths ? 1...1 : 0...5)))
                .multilineTextAlignment(.trailing).monospacedDigit().frame(width: tenths ? 62 : 82)
                .accessibilityLabel("\(label) in seconds")
            Text("s").foregroundStyle(.secondary)
            if tenths {
                Stepper(label, value: binding, step: 0.1).labelsHidden()
                    .accessibilityLabel("Adjust \(label.lowercased()) in tenths of a second")
            }
        }
    }
}

/// Reduce noise and Level voice for one sound, each with its own strength (section 18.1).
struct StudioVoiceCleanupControls: View {
    let name: String
    let cleanup: StudioVoiceCleanup
    let setReduceNoise: (Bool) -> Void
    let setLevelVoice: (Bool) -> Void
    let setNoiseStrength: (Double) -> Void
    let setLevelStrength: (Double) -> Void
    let onEditingChanged: (Bool) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Toggle("Reduce noise", isOn: Binding(get: { cleanup.reduceNoise }, set: setReduceNoise))
                .toggleStyle(.checkbox)
                .accessibilityLabel("Reduce noise in \(name.lowercased())")
                .help("Lowers steady background sound such as a fan, hum, or hiss")
            if cleanup.reduceNoise {
                StudioSliderRow(title: "Noise strength", accessibilityTitle: "\(name) noise reduction strength",
                                value: cleanup.noiseStrength, range: 0...1, step: 0.05,
                                valueText: Self.percent(cleanup.noiseStrength),
                                onChange: setNoiseStrength, onEditingChanged: onEditingChanged)
            }
            Toggle("Level voice", isOn: Binding(get: { cleanup.levelVoice }, set: setLevelVoice))
                .toggleStyle(.checkbox)
                .accessibilityLabel("Level voice in \(name.lowercased())")
                .help("Evens out a voice that is too quiet or too loud, without raising pauses")
            if cleanup.levelVoice {
                StudioSliderRow(title: "Leveling strength", accessibilityTitle: "\(name) leveling strength",
                                value: cleanup.levelStrength, range: 0...1, step: 0.05,
                                valueText: Self.percent(cleanup.levelStrength),
                                onChange: setLevelStrength, onEditingChanged: onEditingChanged)
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("\(name) cleanup")
    }

    private static func percent(_ value: Double) -> String { "\(Int((value * 100).rounded()))%" }
}

private extension StudioAudioClip {
    var title: String { name.isEmpty ? (isMusic ? "Music" : "Narration") : name }
}

struct StudioNarrationRow: View {
    @ObservedObject var viewModel: StudioViewModel
    let row: Int
    let recordings: [StudioAudioClip]
    let window: StudioTimeWindow

    private var isMusic: Bool { recordings.first?.isMusic ?? (row >= viewModel.musicRowStart && !viewModel.music.isEmpty) }
    private var title: String {
        isMusic ? "music row \(row - viewModel.musicRowStart + 1)" : "narration row \(row + 1)"
    }

    var body: some View {
        HStack(spacing: 0) {
            Button {
                viewModel.selectSound(narrationID: recordings.first?.id ?? viewModel.narration.first?.id)
            } label: {
                Image(systemName: isMusic ? StudioSymbol.addMusic : StudioSymbol.addNarration)
                    .font(.body)
                    .frame(width: StudioTimelineMetrics.iconColumnWidth, height: 24)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.link)
            .accessibilityLabel("Show \(title) in Audio")
            .help("Show \(title) in Audio")
            if recordings.isEmpty {
                Text("Narration and music start past the end of the video.").font(.caption).foregroundStyle(.secondary)
                Spacer()
            } else {
                StudioSoundLane(viewModel: viewModel, recordings: recordings, window: window).frame(height: 28)
            }
        }
    }
}

struct StudioSoundLane: View {
    @ObservedObject var viewModel: StudioViewModel
    let recordings: [StudioAudioClip]?
    let window: StudioTimeWindow

    var body: some View {
        GeometryReader { proxy in
            let usable = max(1, proxy.size.width - 2 * StudioTimelineMetrics.edgeInset)
            let playhead = recordings == nil ? viewModel.playhead : viewModel.projectPlayhead
            ZStack(alignment: .leading) {
                RoundedRectangle(cornerRadius: 4).fill(Color.primary.opacity(0.06))
                    .contentShape(Rectangle()).gesture(DragGesture(minimumDistance: 0).onChanged { drag in
                        viewModel.selectNothing()
                        let time = window.time(at: drag.location.x, usable: usable)
                        if recordings == nil { viewModel.scrub(to: time) } else { viewModel.scrubProject(to: time) }
                    }).accessibilityHidden(true)
                if let recordings {
                    ForEach(recordings) { clip in
                        StudioSoundBlock(viewModel: viewModel, clip: clip, index: nil, start: clip.projectStart, end: clip.projectEnd,
                                         window: window, usable: usable, height: proxy.size.height - 4)
                    }
                } else {
                    ForEach(Array(viewModel.silences.enumerated()), id: \.offset) { i, range in
                        StudioSoundBlock(viewModel: viewModel, clip: nil, index: i, start: range.start, end: range.end,
                                         window: window, usable: usable, height: proxy.size.height - 4)
                            .zIndex(viewModel.selectedSilenceIndex == i ? 1 : 0)
                    }
                }
                Rectangle().fill(Color.primary).frame(width: 1.5).offset(x: window.x(playhead, usable: usable))
                    .allowsHitTesting(false).accessibilityHidden(true).zIndex(2)
            }
            .frame(width: proxy.size.width, height: proxy.size.height, alignment: .leading)
            .clipped()
            .contentShape(Rectangle())
            .coordinateSpace(.named("soundLane"))
        }
    }
}

private struct StudioSoundBlock: View {
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorSchemeContrast) private var contrast
    @ObservedObject var viewModel: StudioViewModel
    let clip: StudioAudioClip?
    let index: Int?
    let start: Double
    let end: Double
    let window: StudioTimeWindow
    let usable: CGFloat
    let height: CGFloat
    private var duration: Double { window.duration }
    private var scale: CGFloat { usable / max(0.00001, window.span) }
    @State private var part: StudioLaneBlockPart?
    @State private var delta = 0.0
    @State private var silenceDraft: StudioTimeRange?
    @GestureState private var holdingBlock = false
    @State private var hovering = false

    private var selected: Bool {
        viewModel.inspectorPanel == .audio && (clip.map { viewModel.selectedNarrationID == $0.id }
            ?? (index == viewModel.selectedSilenceIndex))
    }
    private var source: StudioAudioSource? { viewModel.manifest?.timeline?.audioSources.first { $0.id == clip?.sourceId } }
    private var label: String {
        let name = clip.map { clip in
            (clip.isMusic && !clip.name.isEmpty ? "Music, " : "") + clip.title + (clip.muted ? ", muted" : "")
                + ((clip.music.map { music in music.fadeIn > 0 || music.fadeOut > 0 } ?? false) ? ", fades" : "")
        } ?? "Silence"
        return "\(name), \(StudioEditorModel.formattedTime(start)) to \(StudioEditorModel.formattedTime(end))"
            + (end > duration ? ", audio past the end is not played" : "")
    }

    var body: some View {
        let a = silenceDraft?.start ?? (start + (part == .end ? 0 : delta))
        let b = silenceDraft?.end ?? min(duration, end + (part == .start ? 0 : delta))
        let x = window.blockX(a, usable: usable)
        let right = window.blockX(b, usable: usable)
        let width = max(10, right - x)
        let outset = CGFloat(StudioEditorModel.laneHandleOutset(blockWidth: Double(width), isSelected: selected))
        ZStack {
            RoundedRectangle(cornerRadius: 4).fill(Color.accentColor.opacity(selected ? 0.26 : 0.13))
            if right > x, let clip, let source, let peaks = viewModel.narrationPeaks[clip.sourceId] {
                let skipped = max(0, (x - window.x(a, usable: usable)) / scale)
                let offset = clip.sourceStart + (part == .start ? delta : 0) + skipped
                StudioWaveform(peaks: peaks, start: offset / source.duration, length: (right - x) / scale / source.duration)
                    .opacity(clip.muted ? 0.22 : 0.65)
            }
            if width >= 26 {
                HStack(spacing: 3) {
                    Image(systemName: clip?.muted == false ? (clip?.isMusic == true ? StudioSymbol.addMusic : StudioSymbol.addNarration) : StudioSymbol.addSilence)
                    if width > 90 { Text(clip?.title ?? "Silence").lineLimit(1).frame(maxWidth: width * 0.5, alignment: .leading) }
                    if end > duration, width > 62 { Image(systemName: "ellipsis") }
                }.font(.caption2).padding(.horizontal, 3).background(Color(nsColor: .controlBackgroundColor))
                    .opacity(StudioNarrationLabelStyle.opacity(selected: selected, isNarration: clip != nil, contrast: contrast))
                    .animation(reduceMotion ? nil : .easeOut(duration: 0.15), value: selected)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(.leading, 7)
            }
            if selected { RoundedRectangle(cornerRadius: 4).strokeBorder(Color.accentColor, lineWidth: 2) }
            StudioLaneBlockHandles(blockWidth: width, height: height, fill: Color.accentColor, foreground: .primary,
                                   isSelected: selected, isHovering: hovering)
        }
        .frame(width: width, height: height).frame(width: width + 2 * outset).contentShape(Rectangle())
        .onHover { hovering = $0 }.offset(x: x - outset)
        .gesture(gesture(x: x, width: width))
        .overlay(alignment: .leading) {
            if let silenceDraft, let part {
                StudioDragTiming(range: silenceDraft, part: part, window: window, usable: usable)
            }
        }
        .onChange(of: holdingBlock) { _, active in if !active { endDrag() } }
        .onDisappear(perform: endDrag)
        .help(label + ". Drag to move; drag either edge to trim.")
        .accessibilityElement(children: .ignore).accessibilityLabel(label).accessibilityAddTraits(.isButton)
        .accessibilityAddTraits(selected ? .isSelected : []).accessibilityAction { select(at: start) }
    }

    private func select(at time: Double) {
        if clip != nil { viewModel.scrubProject(to: time) } else { viewModel.scrub(to: time) }
        viewModel.selectSound(narrationID: clip?.id, silence: index)
    }

    private func gesture(x: CGFloat, width: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named("soundLane"))
            .updating($holdingBlock) { _, held, _ in held = true }
            .onChanged { drag in
                if part == nil {
                    part = StudioEditorModel.laneBlockPart(x: Double(drag.startLocation.x - x), blockWidth: Double(width), isSelected: selected)
                    select(at: window.time(at: drag.startLocation.x, usable: usable))
                }
                guard let part else { return }
                guard silenceDraft != nil || abs(drag.translation.width) >= 2 else { delta = 0; return }
                let amount = Double(drag.translation.width / scale)
                guard let clip else {
                    if silenceDraft == nil { viewModel.beginGesture() }
                    let time = (part == .end ? end : start) + amount
                    let draft = StudioTimelineSound.silenceTiming(StudioTimeRange(start: start, end: end), part: part, time: time, duration: duration)
                    if draft != silenceDraft { silenceDraft = draft }
                    return
                }
                let minimum = min(0.01, min(duration, end) - start)
                switch part {
                case .body: delta = min(max(amount, -start), duration - (start + minimum))
                case .start: delta = min(max(amount, -min(start, clip.sourceStart)), min(duration, end) - start - minimum)
                case .end:
                    let room = (source?.duration ?? duration) - clip.sourceEnd
                    delta = min(max(amount + min(duration - end, 0), start + minimum - end), room)
                }
            }
            .onEnded { drag in
                if silenceDraft != nil, let index, let part, selected {
                    let time = (part == .end ? end : start) + Double(drag.translation.width / scale)
                    endDrag()
                    viewModel.editSilence(index, part: part, to: time)
                } else {
                    if let clip, delta != 0 {
                        viewModel.editNarration(clip.id, projectStart: start + (part == .end ? 0 : delta),
                                                sourceStart: clip.sourceStart + (part == .start ? delta : 0),
                                                sourceEnd: clip.sourceEnd + (part == .end ? delta : 0))
                    }
                    endDrag()
                }
            }
    }

    private func endDrag() {
        if silenceDraft != nil { viewModel.endGesture() }
        silenceDraft = nil
        part = nil
        delta = 0
    }
}

private struct StudioWaveform: View {
    let peaks: [Float]
    let start: Double
    let length: Double

    var body: some View {
        Canvas { context, size in
            guard !peaks.isEmpty else { return }
            let count = max(1, Int(size.width / 2))
            func slot(_ i: Int) -> Int {
                min(peaks.count - 1, max(0, Int((start + length * Double(i) / Double(count)) * Double(peaks.count))))
            }
            var path = Path()
            for i in 0..<count {
                let peak = peaks[slot(i)...slot(i + 1)].max() ?? 0
                let half = max(0.5, size.height * 0.42 * CGFloat(peak.squareRoot()))
                let x = (CGFloat(i) + 0.5) * size.width / CGFloat(count)
                path.move(to: CGPoint(x: x, y: size.height / 2 - half))
                path.addLine(to: CGPoint(x: x, y: size.height / 2 + half))
            }
            context.stroke(path, with: .color(.primary), lineWidth: 1)
        }
    }
}
