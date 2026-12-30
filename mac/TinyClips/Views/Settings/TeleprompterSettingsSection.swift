import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct TeleprompterSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    @State private var transcriptLoadGeneration = 0

    // Keeps the AppStorage-backed transcript small enough for UserDefaults.
    nonisolated private static let maximumTranscriptByteCount = 1_000_000

    private var fontSize: TeleprompterDisplaySize {
        TeleprompterDisplaySize(rawValue: settings.teleprompterFontSize) ?? .medium
    }

    private var panelHeight: TeleprompterDisplaySize {
        TeleprompterDisplaySize(rawValue: settings.teleprompterPanelHeight) ?? .medium
    }

    var body: some View {
        SettingsFormSection(L10n.text("NavTeleprompter"), searchID: "NavTeleprompter", icon: "captions.bubble") {
            SettingsToggleRow(
                title: L10n.text("PromptEnable"), searchID: "PromptEnable",
                description: L10n.text("PromptEnableDetail"),
                isOn: $settings.teleprompterEnabled,
                help: L10n.text("PromptEnableHelp"),
                accessibilityHint: L10n.text("PromptEnableHint")
            )
        }

        SettingsFormSection(
            L10n.text("PromptTranscript"), searchID: "PromptTranscript",
            icon: "text.alignleft",
            footer: L10n.text("PromptPaste")
        ) {
            TextEditor(text: $settings.teleprompterTranscript)
                .font(.system(size: 13))
                .frame(minHeight: 120, maxHeight: 180)
                .disabled(!settings.teleprompterEnabled)
                .accessibilityLabel(L10n.text("PromptScript"))
                .accessibilityHint(L10n.text("PromptInput"))

            SettingsActionRow(
                title: L10n.text("PromptLoad"), searchID: "PromptLoad",
                description: L10n.text("PromptLoadDetail")
            ) {
                Button(L10n.text("PromptLoadButton")) {
                    loadTranscript()
                }
                .disabled(!settings.teleprompterEnabled)
                .help(L10n.text("PromptLoadHelp"))
                .accessibilityLabel(L10n.text("PromptLoadName"))
            }
        }

        SettingsFormSection(L10n.text("PromptStyle"), searchID: "PromptStyle", icon: "textformat.size") {
            SettingsSliderRow(
                title: L10n.text("PromptSpeed"), searchID: "PromptSpeed",
                value: $settings.teleprompterScrollSpeed,
                range: 0...100,
                step: 1,
                valueText: "\(Int(settings.teleprompterScrollSpeed)) pt/s",
                help: L10n.text("PromptSpeedHelp")
            )
            .disabled(!settings.teleprompterEnabled)
            .onAppear {
                settings.teleprompterScrollSpeed = min(max(settings.teleprompterScrollSpeed, 0), 100)
            }

            Picker(L10n.text("PromptSize"), selection: $settings.teleprompterFontSize) {
                ForEach(TeleprompterDisplaySize.allCases, id: \.rawValue) { size in
                    Text(size.label).tag(size.rawValue)
                }
            }
            .disabled(!settings.teleprompterEnabled)
            .help(L10n.text("PromptSizeHelp"))
            .accessibilityLabel(L10n.text("PromptSizeName"))
            .settingsSearchAnchor("PromptSize")

            Picker(L10n.text("PromptHeight"), selection: $settings.teleprompterPanelHeight) {
                ForEach(TeleprompterDisplaySize.allCases, id: \.rawValue) { size in
                    Text(size.label).tag(size.rawValue)
                }
            }
            .disabled(!settings.teleprompterEnabled)
            .help(L10n.text("PromptHeightHelp"))
            .accessibilityLabel(L10n.text("PromptHeightName"))
            .settingsSearchAnchor("PromptHeight")
        }

        SettingsFormSection(
            L10n.text("StudioLabelPreview"), searchID: "StudioLabelPreview",
            icon: "play.rectangle",
            footer: L10n.text("PromptPreviewDetail")
        ) {
            TeleprompterScrollPreview(
                transcript: settings.teleprompterTranscript,
                scrollSpeed: settings.teleprompterScrollSpeed,
                fontSize: fontSize.fontSize,
                viewportHeight: panelHeight.viewportHeight
            )
        }
    }

    private func loadTranscript() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.plainText]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.title = L10n.text("PromptLoadTitle")
        panel.message = L10n.text("PromptFileHelp")

        guard panel.runModal() == .OK, let url = panel.url else { return }

        transcriptLoadGeneration += 1
        let loadGeneration = transcriptLoadGeneration

        Task { @MainActor in
            do {
                let transcript = try await Task.detached(priority: .userInitiated) {
                    try Self.transcriptContents(from: url)
                }.value
                guard loadGeneration == transcriptLoadGeneration else { return }
                settings.teleprompterTranscript = transcript
            } catch {
                guard loadGeneration == transcriptLoadGeneration else { return }
                NSAlert(error: error).runModal()
            }
        }
    }

    nonisolated private static func transcriptContents(from url: URL) throws -> String {
        let didAccessSecurityScopedResource = url.startAccessingSecurityScopedResource()
        defer {
            if didAccessSecurityScopedResource {
                url.stopAccessingSecurityScopedResource()
            }
        }

        let fileHandle = try FileHandle(forReadingFrom: url)
        defer { try? fileHandle.close() }

        let data = try fileHandle.read(upToCount: maximumTranscriptByteCount + 1) ?? Data()
        guard data.count <= maximumTranscriptByteCount else {
            throw TranscriptLoadError.fileTooLarge
        }

        return String(decoding: data, as: UTF8.self)
    }
}

private enum TranscriptLoadError: LocalizedError {
    case fileTooLarge

    var errorDescription: String? {
        switch self {
        case .fileTooLarge:
            L10n.text("PromptTooLarge")
        }
    }

    var recoverySuggestion: String? {
        switch self {
        case .fileTooLarge:
            L10n.text("PromptSelect")
        }
    }
}

private struct TeleprompterScrollPreview: View {
    let transcript: String
    let scrollSpeed: Double
    let fontSize: CGFloat
    let viewportHeight: CGFloat

    @State private var contentHeight: CGFloat = 0
    @State private var isPreviewing = false
    @State private var previewStartedAt: Date?

    private var previewTranscript: String {
        let trimmed = transcript.trimmingCharacters(in: .whitespacesAndNewlines)
        let text = trimmed.isEmpty
            ? L10n.text("PromptSample")
            : String(trimmed.prefix(600))
        return RecordingTeleprompter.displayText(Array(repeating: text, count: 3).joined(separator: "\n\n"))
    }

    private var maximumOffset: CGFloat {
        max(0, contentHeight - viewportHeight)
    }

    private var canScroll: Bool {
        scrollSpeed > 0 && maximumOffset > 0
    }

    private var isScrolling: Bool {
        isPreviewing && canScroll
    }

    private func scrollOffset(at date: Date) -> CGFloat {
        guard isScrolling, let previewStartedAt else { return 0 }
        let elapsed = max(0, date.timeIntervalSince(previewStartedAt))
        return CGFloat(elapsed * scrollSpeed).truncatingRemainder(dividingBy: maximumOffset)
    }

    private func togglePreview() {
        if isPreviewing {
            stopPreview()
        } else {
            guard canScroll else { return }
            previewStartedAt = .now
            isPreviewing = true
        }
    }

    private func stopPreview() {
        isPreviewing = false
        previewStartedAt = nil
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Spacer()
                Button {
                    togglePreview()
                } label: {
                    Label(
                        isPreviewing ? L10n.text("PromptStop") : L10n.text("PromptStart"),
                        systemImage: isPreviewing ? "stop.fill" : "play.fill"
                    )
                }
                .buttonStyle(.borderedProminent)
                .disabled(!isPreviewing && !canScroll)
                .help(isPreviewing ? L10n.text("PromptStopHelp") : L10n.text("PromptStartHelp"))
                .accessibilityHint(
                    isPreviewing
                        ? L10n.text("PromptStopHint")
                        : canScroll
                            ? L10n.text("PromptStartHint")
                            : scrollSpeed <= 0
                                ? L10n.text("PromptZero")
                                : L10n.text("PromptTooShort")
                )
            }

            TimelineView(.animation(minimumInterval: 1.0 / 60.0, paused: !isScrolling)) { context in
                GeometryReader { proxy in
                    Text(previewTranscript)
                        .font(.system(size: fontSize, weight: .medium))
                        .foregroundStyle(.white)
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(.horizontal, 20)
                        .padding(.vertical, 12)
                        .frame(width: proxy.size.width, alignment: .top)
                        .background {
                            GeometryReader { contentProxy in
                                Color.clear.preference(
                                    key: PreviewContentHeightKey.self,
                                    value: contentProxy.size.height
                                )
                            }
                        }
                        .offset(y: -scrollOffset(at: context.date))
                        .allowsHitTesting(false)
                }
                .frame(height: viewportHeight)
                .clipped()
                .background {
                    RoundedRectangle(cornerRadius: 12)
                        .fill(Color.black.opacity(0.7))
                }
                .overlay {
                    RoundedRectangle(cornerRadius: 12)
                        .stroke(Color(nsColor: .separatorColor), lineWidth: 1)
                }
                .accessibilityElement(children: .ignore)
                .accessibilityLabel(L10n.text("PromptPreviewName"))
                .accessibilityValue(
                    isScrolling
                        ? L10n.format("PromptSpeedValue", Int(scrollSpeed))
                        : L10n.text("PromptStopped")
                )
            }
        }
        .onPreferenceChange(PreviewContentHeightKey.self) { contentHeight = $0 }
        .onDisappear { stopPreview() }
    }
}

private struct PreviewContentHeightKey: PreferenceKey {
    static var defaultValue: CGFloat = 0

    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) {
        value = nextValue()
    }
}
