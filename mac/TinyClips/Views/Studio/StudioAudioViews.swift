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
        Button(L10n.text("StudioLabelNarration"), systemImage: StudioSymbol.addNarration) {
            viewModel.pause()
            devices = [MicrophoneDeviceOption(id: "", name: L10n.text("SetupSystemDefault"))] + MicrophoneDeviceCatalog.availableOptions()
            shown = true
        }
        .disabled(!viewModel.canAddNarration)
        .accessibilityLabel(L10n.text("StudioSpeechAddNarration"))
        .help(L10n.text("StudioSpeechNarrationHelp"))
        .popover(isPresented: $shown) {
            VStack(alignment: .leading, spacing: 12) {
                Text(L10n.format("StudioSpeechNarrateFrom", StudioEditorModel.formattedTime(viewModel.projectPlayhead))).font(.headline)
                let chosen = devices.first { $0.id == deviceID }
                Picker(L10n.text("StudioLabelMicrophone"), selection: $deviceID) {
                    if chosen == nil { Text(L10n.text("StudioSpeechUnavailable")).tag(deviceID) }
                    ForEach(devices) { Text($0.name).tag($0.id) }
                }
                Text(L10n.text("StudioSpeechCountdownNote"))
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                Button(L10n.text("StudioLabelRecordMicrophone"), systemImage: "record.circle") {
                    if let chosen { shown = false; viewModel.recordNarration(chosen) }
                }
                .buttonStyle(.borderedProminent)
                .disabled(chosen == nil)
                Divider()
                Button(L10n.text("StudioSpeechImportVoice"), systemImage: "waveform") {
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
                Label(L10n.format("StudioSpeechStartsIn", seconds), systemImage: "timer").font(.headline).monospacedDigit()
            } else {
                Image(systemName: "record.circle.fill").foregroundStyle(.red)
                    .accessibilityLabel(L10n.text("StudioSpeechRecording"))
                ProgressView(value: viewModel.narrationLevel).frame(width: 64)
                    .help(viewModel.narrationInput).accessibilityLabel(L10n.format("StudioSpeechLevel", viewModel.narrationInput))
                Text(StudioEditorModel.formattedTime(viewModel.narrationElapsed)).monospacedDigit()
                Button(L10n.text("StudioLabelStop"), systemImage: "stop.fill") { viewModel.stopNarration() }
                    .labelStyle(.iconOnly).buttonStyle(.borderedProminent).help(L10n.text("StudioSpeechKeep"))
                Button(L10n.text("StudioLabelRetry"), systemImage: "arrow.counterclockwise") { viewModel.retryNarration() }
                    .labelStyle(.iconOnly)
                    .help(L10n.text("StudioSpeechRetryHelp"))
                    .accessibilityHint(L10n.text("StudioSpeechRetryHint"))
            }
            Button(L10n.text("StudioCancel"), systemImage: "xmark") { viewModel.cancelAssembly() }
                .labelStyle(.iconOnly).help(L10n.text("StudioSpeechDiscardRecording"))
        }
        .padding(12).background(.regularMaterial, in: RoundedRectangle(cornerRadius: 8))
    }
}

struct StudioAudioInspector<Original: View>: View {
    @ObservedObject var viewModel: StudioViewModel
    @ViewBuilder let original: () -> Original
    @State private var showsSystemCleanup = false

    var body: some View {
        StudioInspectorSection(title: L10n.text("StudioSpeechAdd")) {
            HStack(spacing: 8) {
                StudioAddNarration(viewModel: viewModel)
                Button(L10n.text("StudioLabelMusic"), systemImage: StudioSymbol.addMusic) { viewModel.importMusic() }
                    .disabled(!viewModel.canAddMusic)
                    .help(L10n.text("StudioSpeechMusicHelp"))
            }
        }
        if !viewModel.narration.isEmpty {
            StudioInspectorSection(title: L10n.text("StudioSpeechSelectTrack")) {
                InspectorMenuPicker(label: L10n.text("StudioSpeechSelectTrack"), selection: Binding(
                    get: { viewModel.selectedNarration?.id ?? "" },
                    set: { viewModel.selectSound(narrationID: $0.isEmpty ? nil : $0) }
                ), value: viewModel.selectedNarration.map(narrationLabel) ?? L10n.text("StudioLabelOriginalAudio")) {
                    Text(L10n.text("StudioLabelOriginalAudio")).tag("")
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
            StudioInspectorSection(title: L10n.text("StudioLabelOriginalAudio")) { original() }
            StudioLiveControls(editorState: viewModel.editorState) { originalCleanup }
                .id(viewModel.selectedClipID)
            silenceControls.id(viewModel.selectedClipID)
        }
    }

    private static var cleanupNote: String { L10n.text("StudioSpeechCleanupNote") }

    @ViewBuilder private var originalCleanup: some View {
        if let editor = viewModel.editor, !editor.voiceCleanupTargets.isEmpty {
            let targets = editor.voiceCleanupTargets
            let isMuted = editor.project.audio.muted
            StudioInspectorSection(title: L10n.text("StudioSpeechCleanup")) {
                if targets.contains(.microphone) {
                    cleanupControls(.microphone, editor.voiceCleanup(.microphone), name: L10n.text("StudioLabelMicrophone"))
                        .disabled(isMuted)
                }
                if targets.contains(.system) {
                    let isMixed = !editor.hasSystemSoundTrack
                    let name = isMixed ? L10n.text("StudioSpeechRecordingAudio") : L10n.text("StudioSpeechComputerAudio")
                    let system = editor.voiceCleanup(.system)
                    if targets.contains(.microphone) {
                        DisclosureGroup(isExpanded: Binding(get: { showsSystemCleanup || system.isActive },
                                                            set: { showsSystemCleanup = $0 })) {
                            cleanupControls(.system, system, name: name)
                        } label: {
                            Text(L10n.text("StudioSpeechAlsoClean"))
                        }
                        .disabled(isMuted)
                        .help(L10n.text("StudioSpeechAlsoCleanHelp"))
                    } else {
                        cleanupControls(.system, system, name: name)
                            .disabled(isMuted)
                        Text(L10n.text("StudioSpeechMixedNote"))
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
            StudioInspectorSection(title: L10n.text("StudioSpeechCleanup")) {
                StudioVoiceCleanupControls(
                    name: L10n.text("StudioLabelNarration"), cleanup: cleanup,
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
        var parts = [clip.trackTitle, StudioEditorModel.formattedTime(clip.projectStart)]
        if clip.muted { parts.append(L10n.text("StudioSpeechMuted")) }
        if clip.projectEnd > viewModel.videoDuration { parts.append(L10n.text("StudioSpeechPastEnd")) }
        return parts.joined(separator: " · ")
    }

    private func narrationControls(_ clip: StudioAudioClip) -> some View {
        StudioInspectorSection(title: clip.kindTitle) {
            Toggle(clip.isMusic ? L10n.text("StudioSpeechMuteMusic") : L10n.text("StudioSpeechMuteNarration"),
                   isOn: Binding(get: { clip.muted }, set: { viewModel.editNarration(clip.id, muted: $0) }))
            StudioLiveControls(editorState: viewModel.editorState) {
                let volume = viewModel.narration.first { $0.id == clip.id }?.volume ?? clip.volume
                StudioSliderRow(title: L10n.text("StudioSpeechVolume"),
                                accessibilityTitle: clip.isMusic ? L10n.text("StudioSpeechMusicVolume") : L10n.text("StudioSpeechVoiceVolume"),
                                value: volume, range: 0...1, step: 0.01, valueText: volume.formatted(.percent.precision(.fractionLength(0))),
                                onChange: { viewModel.setAudioClipGain(clip.id, volume: $0) },
                                onEditingChanged: gestureChanged)
            }
            .disabled(clip.muted)
            time(L10n.text("StudioSpeechVideoStart"), clip.projectStart) { viewModel.editNarration(clip.id, projectStart: $0) }
            time(L10n.text("StudioSpeechAudioIn"), clip.sourceStart) { viewModel.editNarration(clip.id, sourceStart: $0) }
            time(L10n.text("StudioSpeechAudioOut"), clip.sourceEnd) { viewModel.editNarration(clip.id, sourceEnd: $0) }
            if let music = clip.music {
                time(L10n.text("StudioSpeechFadeIn"), music.fadeIn, minimum: 0) { viewModel.editMusicFades(clip.id, fadeIn: $0) }
                    .disabled(clip.muted)
                time(L10n.text("StudioSpeechFadeOut"), music.fadeOut, minimum: 0) { viewModel.editMusicFades(clip.id, fadeOut: $0) }
                    .disabled(clip.muted)
            }
            Text(clip.projectEnd > viewModel.videoDuration ? L10n.text("StudioSpeechPastEndNote")
                 : clip.isMusic ? L10n.text("StudioSpeechMusicNote")
                 : L10n.text("StudioSpeechVideoStartNote"))
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if clip.isMusic {
                Button(L10n.text("StudioLabelReplaceMusic"), systemImage: "arrow.triangle.2.circlepath") { viewModel.importMusic(replacing: clip.id) }
                    .disabled(!viewModel.canAddMusic)
                    .help(L10n.text("StudioSpeechReplaceMusicHelp"))
            }
            Button(clip.isMusic ? L10n.text("StudioSpeechRemoveMusic") : L10n.text("StudioSpeechRemoveVoice"), systemImage: "minus.circle") { viewModel.editNarration(clip.id, remove: true) }
                .help(clip.isMusic ? L10n.text("StudioSpeechRemoveMusicHelp") : L10n.text("StudioSpeechRemoveVoiceHelp"))
        }
    }

    private var silenceControls: some View {
        StudioInspectorSection(title: L10n.text("StudioSpeechSilences")) {
            Button(L10n.text("StudioLabelAddSilence"), systemImage: StudioSymbol.addSilence) { viewModel.addSilence() }
                .disabled(!viewModel.canAssemble || viewModel.playhead >= (viewModel.editor?.sourceDuration ?? 0))
            let ranges = viewModel.silences
            if !ranges.isEmpty {
                let index = min(viewModel.selectedSilenceIndex ?? 0, ranges.count - 1)
                Picker(L10n.text("StudioLabelSilence"), selection: Binding(get: { index }, set: { viewModel.selectSound(silence: $0) })) {
                    ForEach(ranges.indices, id: \.self) { i in
                        Text("\(i + 1) · \(StudioEditorModel.formattedTime(ranges[i].start))").tag(i)
                    }
                }
                time(L10n.text("StudioSpeechSilenceStart"), ranges[index].start, tenths: true) { viewModel.editSilence(index, part: .start, to: $0) }
                time(L10n.text("StudioSpeechSilenceEnd"), ranges[index].end, tenths: true) { viewModel.editSilence(index, part: .end, to: $0) }
                Button(L10n.text("StudioLabelRemoveSilence"), systemImage: "minus.circle") { viewModel.removeSilence(index) }
            }
            Text(L10n.text("StudioSpeechSilenceNote"))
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
                .accessibilityLabel(L10n.format("StudioSpeechSeconds", label))
            Text(L10n.text("StudioSpeechUnit")).foregroundStyle(.secondary)
            if tenths {
                Stepper(label, value: binding, step: 0.1).labelsHidden()
                    .accessibilityLabel(L10n.format("StudioSpeechTenths", label))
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
            Toggle(L10n.text("StudioLabelReduceNoise"), isOn: Binding(get: { cleanup.reduceNoise }, set: setReduceNoise))
                .toggleStyle(.checkbox)
                .accessibilityLabel(L10n.format("StudioSpeechReduceNoise", name))
                .help(L10n.text("StudioSpeechNoiseHelp"))
            if cleanup.reduceNoise {
                StudioSliderRow(title: L10n.text("StudioSpeechNoiseStrength"), accessibilityTitle: L10n.format("StudioSpeechNoiseName", name),
                                value: cleanup.noiseStrength, range: 0...1, step: 0.05,
                                valueText: Self.percent(cleanup.noiseStrength),
                                onChange: setNoiseStrength, onEditingChanged: onEditingChanged)
            }
            Toggle(L10n.text("StudioLabelLevelVoice"), isOn: Binding(get: { cleanup.levelVoice }, set: setLevelVoice))
                .toggleStyle(.checkbox)
                .accessibilityLabel(L10n.format("StudioSpeechLevelVoice", name))
                .help(L10n.text("StudioSpeechLevelHelp"))
            if cleanup.levelVoice {
                StudioSliderRow(title: L10n.text("StudioSpeechLevelStrength"), accessibilityTitle: L10n.format("StudioSpeechLevelName", name),
                                value: cleanup.levelStrength, range: 0...1, step: 0.05,
                                valueText: Self.percent(cleanup.levelStrength),
                                onChange: setLevelStrength, onEditingChanged: onEditingChanged)
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.format("StudioSpeechCleanupName", name))
    }

    private static func percent(_ value: Double) -> String { value.formatted(.percent.precision(.fractionLength(0))) }
}

private extension StudioAudioClip {
    var kindTitle: String { isMusic ? L10n.text("StudioSpeechMusic") : L10n.text("StudioLabelNarration") }
    var title: String { name.isEmpty ? kindTitle : name }
    var trackTitle: String { isMusic && !name.isEmpty ? L10n.format("StudioSpeechNamedMusic", name) : title }
}

struct StudioNarrationRow: View {
    @ObservedObject var viewModel: StudioViewModel
    let row: Int
    let recordings: [StudioAudioClip]
    let window: StudioTimeWindow

    private var isMusic: Bool { recordings.first?.isMusic ?? (row >= viewModel.musicRowStart && !viewModel.music.isEmpty) }
    private var title: String {
        isMusic ? L10n.format("StudioSpeechShowMusic", row - viewModel.musicRowStart + 1)
            : L10n.format("StudioSpeechShowVoice", row + 1)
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
            .accessibilityLabel(title)
            .help(title)
            if recordings.isEmpty {
                Text(L10n.text("StudioSpeechBeyondVideo")).font(.caption).foregroundStyle(.secondary)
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
                StudioDragGuideLine(window: window, usable: usable, onProjectClock: recordings != nil).zIndex(3)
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
    @Environment(\.studioDragGuide) private var dragGuide

    private var selected: Bool {
        viewModel.inspectorPanel == .audio && (clip.map { viewModel.selectedNarrationID == $0.id }
            ?? (index == viewModel.selectedSilenceIndex))
    }
    private var source: StudioAudioSource? { viewModel.manifest?.timeline?.audioSources.first { $0.id == clip?.sourceId } }
    private var label: String {
        var parts = [clip?.trackTitle ?? L10n.text("StudioLabelSilence")]
        if clip?.muted == true { parts.append(L10n.text("StudioSpeechMuted")) }
        if let music = clip?.music, music.fadeIn > 0 || music.fadeOut > 0 { parts.append(L10n.text("StudioSpeechFades")) }
        parts.append(L10n.format("StudioSpeechAudioRange", StudioEditorModel.formattedTime(start), StudioEditorModel.formattedTime(end)))
        if end > duration { parts.append(L10n.text("StudioSpeechPastEndNote")) }
        return parts.joined(separator: " · ")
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
                    if width > 90 { Text(clip?.title ?? L10n.text("StudioLabelSilence")).lineLimit(1).frame(maxWidth: width * 0.5, alignment: .leading) }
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
        .help(L10n.format("StudioSpeechDragHelp", label))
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
                    if draft != silenceDraft {
                        silenceDraft = draft
                        dragGuide?.show(at: StudioDragGuide.edge(of: part, start: draft.start, end: draft.end), viewModel: viewModel)
                    }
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
                dragGuide?.show(at: (part == .end ? end : start) + delta, viewModel: viewModel, onProjectClock: true)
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
        if part != nil { dragGuide?.clear() }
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
