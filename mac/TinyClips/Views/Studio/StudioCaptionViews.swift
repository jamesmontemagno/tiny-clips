import AppKit
import CoreGraphics
import SwiftUI

// MARK: - What the Panel Shows

/// A cue as the list in the Captions panel shows it, with its place in the project's list.
struct StudioCaptionRow: Identifiable, Equatable {
    let index: Int
    let cue: StudioCaptionCue

    var id: Int { index }
}

extension StudioCaptionRow: StudioCaptionTimed {
    var start: Double { cue.start }
    var end: Double { cue.end }
}

/// What the Captions panel says about the last thing done to the captions.
struct StudioCaptionNotice: Identifiable, Equatable {
    enum Kind: Equatable {
        /// Something went as asked. It goes after a while.
        case done
        /// Something was stopped as asked. It goes after a while.
        case info
        /// Generating heard nobody speak. It stays, with a way to try another language.
        case noSpeech
        /// Something went wrong. It stays until it is closed.
        case problem
    }

    /// How long one that goes by itself stays.
    static let shownFor: Duration = .seconds(6)

    let id = UUID()
    let kind: Kind
    let title: String?
    let message: String
    let retry: StudioCaptionInput?

    init(_ kind: Kind, _ message: String, title: String? = nil, retry: StudioCaptionInput? = nil) {
        self.kind = kind
        self.message = message
        self.title = title
        self.retry = retry
    }

    /// What VoiceOver says for it.
    var spokenText: String {
        title.map { L10n.format("StudioSpeechNotice", $0, message) } ?? message
    }
}

/// Finding words in captions, as the search box of the Captions panel does: ignoring case,
/// accents, and the width of East Asian letters.
enum StudioCaptionSearch {
    private static let options: String.CompareOptions = [.caseInsensitive, .diacriticInsensitive, .widthInsensitive]

    /// What is searched for: what was typed, without spaces around it.
    static func normalized(_ query: String) -> String {
        query.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    static func matches(_ text: String, query: String) -> Bool {
        !query.isEmpty && text.range(of: query, options: options, locale: .current) != nil
    }

    /// Where `query` is in `text`, from the start, without overlaps.
    static func ranges(of query: String, in text: String) -> [Range<String.Index>] {
        guard !query.isEmpty else { return [] }
        var found: [Range<String.Index>] = []
        var from = text.startIndex
        while from < text.endIndex,
              let range = text.range(of: query, options: options, range: from..<text.endIndex, locale: .current) {
            found.append(range)
            from = range.isEmpty ? text.index(after: range.lowerBound) : range.upperBound
        }
        return found
    }

    /// `text` with what was searched for marked.
    static func highlighted(_ text: String, query: String) -> AttributedString {
        var marked = AttributedString(text)
        for range in ranges(of: query, in: text) {
            guard let lower = AttributedString.Index(range.lowerBound, within: marked),
                  let upper = AttributedString.Index(range.upperBound, within: marked) else { continue }
            marked[lower..<upper].backgroundColor = Color.yellow.opacity(0.45)
            marked[lower..<upper].inlinePresentationIntent = .stronglyEmphasized
        }
        return marked
    }
}

/// What only the Mac's Captions panel says. What both editors say is in `StudioCaptionText`.
enum StudioCaptionPanelText {
    static let noSpeechTitle = L10n.text("StudioSpeechNoSpeech")
    static let tryAnotherLanguage = L10n.text("StudioSpeechTryLanguage")
    static let deletedMessage = L10n.text("StudioSpeechDeleted")
    static let splitMessage = L10n.text("StudioSpeechSplit")
    static let mergedMessage = L10n.text("StudioSpeechMerged")
    static let stale = L10n.text("StudioSpeechStale")
    static let finishedConflict = L10n.text("StudioSpeechConflict")

    static func upgradeMessage(_ project: StudioProject) -> String? {
        guard project.schemaVersion < 4 else { return nil }
        var message = L10n.text("StudioSpeechUpgrade")
        if project.schemaVersion == 1 {
            message += " " + L10n.text("StudioSpeechOneClip")
            if project.sources.screen.external {
                message += " " + L10n.text("StudioSpeechCopyOriginal")
            }
        }
        return message
    }

    /// Said when generating heard nobody speak, in the language it listened for when it is known.
    static func noSpeechMessage(languageName: String?, hasCaptions: Bool, finished: Bool = false) -> String {
        let heard: String
        if let languageName {
            heard = finished ? L10n.format("StudioSpeechNoFinishedLanguage", languageName)
                : L10n.format("StudioSpeechNoRecordingLanguage", languageName)
        } else {
            heard = finished ? L10n.text("StudioSpeechNoFinished") : L10n.text("StudioSpeechNoRecording")
        }
        let message = heard + " " + L10n.text("StudioSpeechTrySpoken")
        return hasCaptions ? message + " " + L10n.text("StudioSpeechUnchanged") : message
    }

    /// The title of the notification sent when generating ends while Studio is behind.
    static func notificationTitle(for notice: StudioCaptionNotice) -> String {
        switch notice.kind {
        case .done: return L10n.text("StudioSpeechReady")
        case .info: return L10n.text("StudioLabelCaptions")
        case .noSpeech: return notice.title ?? noSpeechTitle
        case .problem: return L10n.text("StudioSpeechNotGenerated")
        }
    }

    static func notificationMessage(for notice: StudioCaptionNotice, clipName: String) -> String {
        clipName.isEmpty ? notice.message : L10n.format("StudioSpeechNamedMessage", clipName, notice.message)
    }

    /// What the checks found in one cue.
    static func problemText(_ kind: StudioCaptionFindingKind) -> String {
        switch kind {
        case .invalidTiming: return L10n.text("StudioSpeechInvalidTime")
        case .overlap: return L10n.text("StudioSpeechOverlap")
        case .empty: return L10n.text("StudioSpeechEmpty")
        case .whitespace: return L10n.text("StudioSpeechSpaces")
        case .longLine: return L10n.text("StudioSpeechLongLine")
        case .tooManyLines: return L10n.text("StudioSpeechManyLines")
        case .shortDuration: return L10n.text("StudioSpeechShort")
        case .readingSpeed: return L10n.text("StudioSpeechFast")
        }
    }

    static func problemsText(_ kinds: [StudioCaptionFindingKind]) -> String {
        kinds.map(problemText).formatted(.list(type: .and).locale(L10n.locale))
    }

    // The Agent's StudioCaptionQuality.summary is an invariant part of the automation response.
    static func problemSummary(_ findings: [StudioCaptionFinding]) -> String {
        StudioCaptionFindingKind.allCases.compactMap { kind -> String? in
            let count = findings.filter { $0.kind == kind }.count
            return count > 0 ? L10n.format("StudioSpeechFindingCount", problemText(kind), count) : nil
        }.formatted(.list(type: .and).locale(L10n.locale))
    }

    /// A time as a clock shows it, to a tenth of a second: `1:05.3`.
    static func clockText(_ seconds: Double) -> String {
        // Capped like `formattedTime`: a hand-edited cue time past Int.max would trap.
        let clamped = seconds.isFinite ? min(max(0, seconds), 359_999) : 0
        let tenths = Int((clamped * 10).rounded())
        // Keep Studio timecodes zero-padded and free of regional number grouping.
        return String(format: "%d:%04.1f", tenths / 600, Double(tenths % 600) / 10)
    }

    /// When a cue starts and ends, as a clock shows it: `0:12.0 – 0:16.5`.
    static func clockRangeText(_ cue: StudioCaptionCue) -> String {
        "\(clockText(cue.start)) \u{2013} \(clockText(cue.end))"
    }

    /// How many cues a search found: `3 of 12`.
    static func searchCountText(found: Int, total: Int) -> String {
        L10n.format("StudioSpeechFound", found, total)
    }

    /// Which cue the editor has open, in time order from 1: `Caption 3 of 12`.
    static func positionText(_ position: Int, of total: Int) -> String {
        L10n.format("StudioSpeechPosition", position, total)
    }

    static func noMatchesText(_ query: String) -> String {
        L10n.format("StudioSpeechNoMatches", query)
    }

    static func lookName(_ appearance: StudioCaptionAppearance) -> String {
        switch appearance {
        case .classicOutline: return L10n.text("StudioSpeechOutline")
        case .contrastPanel: return L10n.text("StudioSpeechPanel")
        case .boldImpact: return L10n.text("StudioSpeechBold")
        case .cleanShadow: return L10n.text("StudioSpeechShadow")
        }
    }
}

/// The small pictures of each look in the Captions panel, drawn by the painter that draws captions
/// into the video, so each shows what export makes.
@MainActor
enum StudioCaptionLookTile {
    static let size = CGSize(width: 140, height: 52)
    static let scale = 2.0
    static let sampleText = L10n.text("StudioSpeechSample")

    private static var images: [StudioCaptionAppearance: CGImage] = [:]

    static func image(for appearance: StudioCaptionAppearance) -> CGImage? {
        if let image = images[appearance] { return image }
        guard let image = draw(appearance) else { return nil }
        images[appearance] = image
        return image
    }

    private static func draw(_ appearance: StudioCaptionAppearance) -> CGImage? {
        let width = Int(size.width * scale)
        let height = Int(size.height * scale)
        // A canvas whose short side makes large captions about 13 points tall on the tile.
        let canvas = 312
        guard let picture = StudioCaptionPainter.picture(
            text: sampleText,
            overlay: StudioCaptionOverlay(enabled: true, size: .large, position: .bottom, appearance: appearance),
            language: nil,
            canvasWidth: canvas,
            canvasHeight: canvas
        ), let space = CGColorSpace(name: CGColorSpace.sRGB), let context = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: space,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        ) else {
            return nil
        }
        // A picture of light and dark, as a video has, so outlines and shadows show.
        let colors = [
            CGColor(srgbRed: 0.55, green: 0.63, blue: 0.74, alpha: 1),
            CGColor(srgbRed: 0.24, green: 0.29, blue: 0.38, alpha: 1),
            CGColor(srgbRed: 0.10, green: 0.12, blue: 0.17, alpha: 1),
        ] as CFArray
        if let gradient = CGGradient(colorsSpace: space, colors: colors, locations: [0, 0.55, 1]) {
            context.drawLinearGradient(
                gradient,
                start: CGPoint(x: 0, y: CGFloat(height)),
                end: CGPoint(x: CGFloat(width), y: 0),
                options: []
            )
        }
        let band = picture.image
        context.draw(band, in: CGRect(
            x: (CGFloat(width) - CGFloat(band.width)) / 2,
            y: (CGFloat(height) - CGFloat(band.height)) / 2,
            width: CGFloat(band.width),
            height: CGFloat(band.height)
        ))
        return context.makeImage()
    }
}

// MARK: - Captions Inspector

/// The Captions panel of the inspector. At the top, how many there are, what was last done, and
/// making, importing, and exporting them. Then how they are drawn into the video, every cue in
/// time order with a search, and what the checks find. The cue at the playhead is marked, and the
/// list follows it. Choosing a cue opens it in place to edit its text and timing; its text goes
/// into the project when the box is left, so typing is one undo step.
struct StudioCaptionsInspectorSection: View {
    @ObservedObject var viewModel: StudioViewModel
    @AppStorage(CaptureSettings.studioCaptionLanguageKey) private var languageID = ""
    @State private var isChoosingLanguage = false
    @State private var generationInput = StudioCaptionInput.selectedRecording
    @State private var isLoadingLanguages = false
    @State private var isReturningToClips = false
    @State private var languages: [StudioCaptionLanguage] = []
    @State private var systemLanguage: String?
    @State private var query = ""
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private static let looks: [StudioCaptionAppearance] = [.classicOutline, .contrastPanel, .boldImpact, .cleanShadow]
    private static let lookColumns = [GridItem(.flexible(), spacing: 8), GridItem(.flexible(), spacing: 8)]

    private var language: StudioCaptionLanguage? {
        StudioCaptionLanguages.choose(stored: languageID, systemLanguage: systemLanguage, from: languages)
    }

    private var isLanguageReady: Bool {
        language?.isInstalled ?? true
    }

    private var motion: Animation? {
        reduceMotion ? nil : .easeOut(duration: 0.2)
    }

    private func loadLanguages() async {
        let supported = await StudioAppleSpeech.languages()
        let system = await StudioAppleSpeech.language(equivalentTo: nil)
        guard !Task.isCancelled else { return }
        languages = supported
        systemLanguage = system
        isLoadingLanguages = false
    }

    private func chooseLanguage(for input: StudioCaptionInput) {
        generationInput = viewModel.usesFinishedCaptions ? .finishedVideo : input
        languages = []
        isLoadingLanguages = true
        isChoosingLanguage = true
    }

    var body: some View {
        let rows = viewModel.captionRows
        VStack(alignment: .leading, spacing: 10) {
            header(count: rows.count)
            if !rows.isEmpty {
                videoVisibility
            }
            if viewModel.finishedCaptionDraft == nil, viewModel.manifest?.timeline?.finishedCaptions != nil {
                trackPicker
            }
            if let notice = viewModel.captionNotice {
                StudioCaptionNoticeBanner(
                    notice: notice,
                    retry: retryAction(for: notice),
                    dismiss: { viewModel.dismissCaptionNotice() }
                )
                .transition(.opacity.combined(with: .move(edge: .top)))
            }
            if viewModel.finishedCaptionsStale {
                staleWarning
            }
            if let draft = viewModel.finishedCaptionDraft {
                StudioFinishedCaptionReview(viewModel: viewModel, draft: draft)
                    .id(draft.job.id)
            } else {
                if viewModel.isGeneratingCaptions {
                    generationProgress
                        .transition(.opacity)
                } else if StudioAppleSpeech.isAvailable {
                    generateButton(isFirst: rows.isEmpty)
                }
                if #available(macOS 26, *) {
                    subtitlesMenu.buttonSizing(.flexible)
                } else {
                    subtitlesMenu.frame(maxWidth: .infinity)
                }
                footnote(viewModel.usesFinishedCaptions
                         ? L10n.text("StudioSpeechWholeVideo")
                         : StudioCaptionText.exportNote)
            }
        }
        .animation(motion, value: viewModel.captionNotice)
        .animation(motion, value: viewModel.isGeneratingCaptions)
        .onChange(of: viewModel.usesFinishedCaptions) { _, _ in query = "" }
        if viewModel.finishedCaptionDraft == nil, !rows.isEmpty {
            if overlay.enabled {
                captionStyle
            }
            checks
            StudioInspectorSection(title: L10n.text("StudioSpeechAll")) {
                transcript(all: rows)
                    .id(viewModel.usesFinishedCaptions)
            }
        }
    }

    // MARK: Header

    private var trackPicker: some View {
        VStack(alignment: .leading, spacing: 6) {
            Picker(L10n.text("StudioSpeechTrack"), selection: Binding(
                get: { viewModel.usesFinishedCaptions },
                set: { finished in
                    if finished {
                        viewModel.setFinishedCaptionsActive(true)
                    } else {
                        isReturningToClips = true
                    }
                }
            )) {
                Text(L10n.text("StudioSpeechClipCaptions")).tag(false)
                Text(L10n.text("StudioLabelFinishedVideo")).tag(true)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .disabled(!viewModel.canAssemble)
            .accessibilityLabel(L10n.text("StudioSpeechTrackName"))
            .alert(L10n.text("StudioSpeechSwitch"), isPresented: $isReturningToClips) {
                Button(L10n.text("StudioCancel"), role: .cancel) {}
                Button(L10n.text("StudioLabelUseClipCaptions")) { viewModel.setFinishedCaptionsActive(false) }
            } message: {
                Text(L10n.text("StudioSpeechSwitchNote"))
            }
            if viewModel.usesFinishedCaptions {
                footnote(L10n.text("StudioSpeechClipHidden"))
            } else {
                footnote(L10n.text("StudioSpeechClipLook"))
            }
        }
    }

    private var staleWarning: some View {
        VStack(alignment: .leading, spacing: 6) {
            Label(StudioCaptionPanelText.stale, systemImage: "exclamationmark.triangle.fill")
                .font(.callout.weight(.semibold))
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityAddTraits(.isHeader)
            if viewModel.finishedCaptionDraft == nil {
                if viewModel.usesFinishedCaptions {
                    footnote(L10n.text("StudioSpeechReviewNote"))
                    Button(L10n.text("StudioLabelMarkReviewed")) { viewModel.markFinishedCaptionsReviewed() }
                        .disabled(!viewModel.canAssemble)
                        .accessibilityHint(L10n.text("StudioSpeechReviewHint"))
                } else {
                    footnote(L10n.text("StudioSpeechChooseFinished"))
                }
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.orange.opacity(0.12), in: StudioCaptionCard.shape)
    }

    private func header(count: Int) -> some View {
        HStack(alignment: .center, spacing: 10) {
            Image(systemName: StudioInspectorPanel.captions.symbolName)
                .font(.title3)
                .foregroundStyle(Color.accentColor)
                .frame(width: 34, height: 34)
                .background(Color.accentColor.opacity(0.14), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(viewModel.usesFinishedCaptions ? L10n.text("StudioLabelFinishedVideo") : L10n.text("StudioSpeechSelectedClip"))
                    .font(.headline)
                Text(StudioCaptionText.countText(count))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                if count == 0, viewModel.finishedCaptionDraft == nil {
                    Text(emptyHint)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                } else if let name = captionLanguageName {
                    Label(name, systemImage: "globe")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .accessibilityLabel(L10n.format("StudioSpeechLanguage", name))
                }
            }
            Spacer(minLength: 0)
        }
        .accessibilityElement(children: .combine)
    }

    private var emptyHint: String {
        guard StudioAppleSpeech.isAvailable else { return L10n.text("StudioSpeechNewerMac") }
        return viewModel.usesFinishedCaptions
            ? L10n.text("StudioSpeechFinishedHint")
            : StudioCaptionText.emptyHint
    }

    private var captionLanguageName: String? {
        viewModel.editor?.editingCaptions.language.flatMap { L10n.locale.localizedString(forIdentifier: $0) }
    }

    // MARK: Generating

    private func retryAction(for notice: StudioCaptionNotice) -> (() -> Void)? {
        guard StudioAppleSpeech.isAvailable, viewModel.canGenerateCaptions, let input = notice.retry else { return nil }
        return { chooseLanguage(for: input) }
    }

    private func generateButton(isFirst: Bool) -> some View {
        Group {
            if viewModel.usesFinishedCaptions {
                generateLabel(title: L10n.text("StudioSpeechFinishedAction"))
                    .buttonStyle(.bordered)
            } else if isFirst {
                generateLabel(title: L10n.text("StudioSpeechGenerateAction"))
                    .buttonStyle(.borderedProminent)
            } else {
                generateLabel(title: L10n.text("StudioSpeechAgainAction"))
                    .buttonStyle(.bordered)
            }
        }
        .controlSize(.large)
        .disabled(!viewModel.canGenerateCaptions)
        .help(L10n.text("StudioSpeechListenHelp"))
        .popover(isPresented: $isChoosingLanguage, arrowEdge: .bottom) {
            languagePopover
        }
    }

    private func generateLabel(title: String) -> some View {
        Button {
            chooseLanguage(for: .selectedRecording)
        } label: {
            Label(title, systemImage: StudioSymbol.generateCaptions)
                .frame(maxWidth: .infinity)
        }
    }

    private var languagePopover: some View {
        VStack(alignment: .leading, spacing: 12) {
            Label(generationInput == .finishedVideo ? L10n.text("StudioSpeechFinishedTitle") : L10n.text("StudioSpeechGenerateTitle"),
                  systemImage: StudioSymbol.generateCaptions)
                .font(.headline)
            if !viewModel.usesFinishedCaptions {
                Picker(L10n.text("StudioLabelListenTo"), selection: $generationInput) {
                    Text(L10n.text("StudioLabelSelectedRecording")).tag(StudioCaptionInput.selectedRecording)
                    Text(L10n.text("StudioLabelFinishedVideo")).tag(StudioCaptionInput.finishedVideo)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .accessibilityLabel(L10n.text("StudioLabelListenTo"))
            }
            if generationInput == .finishedVideo {
                footnote(L10n.text("StudioSpeechFinishedInput"))
            } else {
                footnote(L10n.text("StudioSpeechRecordingInput"))
                if !(viewModel.editor?.editingCaptions.cues.isEmpty ?? true) {
                    footnote(StudioCaptionText.replaceNote)
                }
            }
            if isLoadingLanguages {
                ProgressView(L10n.text("StudioSpeechChecking")).controlSize(.small)
            } else if languages.isEmpty {
                footnote(L10n.text("StudioSpeechNoLanguages"))
            } else {
                Picker(L10n.text("StudioLabelLanguage"), selection: Binding(get: { language?.id ?? "" }, set: { languageID = $0 })) {
                    ForEach(languages) { language in
                        Text(L10n.locale.localizedString(forIdentifier: language.id) ?? language.name).tag(language.id)
                    }
                }
                .help(L10n.text("StudioSpeechLanguageHelp"))
                footnote(StudioCaptionText.languageNote(isInstalled: isLanguageReady))
            }
            footnote(StudioCaptionText.privacyNote)
            HStack {
                Spacer()
                Button(L10n.text("StudioCancel")) {
                    isChoosingLanguage = false
                }
                .keyboardShortcut(.cancelAction)
                Button(StudioCaptionText.generateActionText(isInstalled: isLanguageReady)) {
                    guard let language else { return }
                    isChoosingLanguage = false
                    viewModel.generateCaptions(language: language.id, input: generationInput,
                                               allowLanguageDownload: generationInput == .finishedVideo && !language.isInstalled)
                }
                .keyboardShortcut(.defaultAction)
                .disabled(language == nil || !viewModel.canGenerateCaptions)
            }
        }
        .padding()
        .frame(width: 340)
        .task {
            await loadLanguages()
        }
    }

    private var generationProgress: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(viewModel.captionJob?.input == .finishedVideo ? L10n.text("StudioLabelFinishedVideo") : L10n.text("StudioLabelSelectedRecording"))
                .font(.callout.weight(.semibold))
            HStack(spacing: 8) {
                Image(systemName: StudioSymbol.generateCaptions)
                    .foregroundStyle(Color.accentColor)
                    .symbolEffect(.variableColor.iterative, options: .repeating, isActive: !reduceMotion)
                    .accessibilityHidden(true)
                Text(viewModel.captionProgressText)
                    .font(.callout.monospacedDigit())
                    .lineLimit(2)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 4)
                Button(L10n.text("StudioCancel")) {
                    viewModel.cancelCaptionGeneration()
                }
                .controlSize(.small)
                .disabled(!viewModel.canCancelCaptionGeneration)
                .help(L10n.text("StudioLabelStopGeneratingTheCaptionsStayAsThey"))
                .accessibilityLabel(L10n.text("StudioSpeechCancelGeneration"))
            }
            Group {
                if !viewModel.isStoppingCaptionGeneration, let fraction = viewModel.captionGenerationProgress.fraction {
                    ProgressView(value: fraction)
                } else {
                    ProgressView()
                }
            }
            .progressViewStyle(.linear)
            .accessibilityLabel(L10n.text("StudioLabelGeneratingCaptions"))
        }
        .padding(10)
        .background(StudioCaptionCard.fill, in: StudioCaptionCard.shape)
        .overlay(StudioCaptionCard.shape.strokeBorder(StudioCaptionCard.stroke))
    }

    // MARK: Files

    private var subtitlesMenu: some View {
        Menu {
            Button(L10n.text("StudioLabelImportForFinishedVideo")) {
                viewModel.importFinishedSubtitles()
            }
            .disabled(!viewModel.canGenerateCaptions)
            if !viewModel.usesFinishedCaptions {
                Menu(L10n.text("StudioSpeechImportClip")) {
                    Button(L10n.text("StudioLabelTimedToTheRecording")) { viewModel.importCaptions(timing: .recording) }
                    Button(L10n.text("StudioLabelTimedToTheEditedVideo")) { viewModel.importCaptions(timing: .editedVideo) }
                }
                .disabled(!viewModel.canGenerateCaptions)
            }
            Divider()
            Button(L10n.text("StudioLabelExportSubripSrt")) { viewModel.exportCaptions(.srt) }
                .disabled(!viewModel.canExportCaptions)
            Button(L10n.text("StudioLabelExportWebvttVtt")) { viewModel.exportCaptions(.vtt) }
                .disabled(!viewModel.canExportCaptions)
        } label: {
            Label(L10n.text("StudioLabelSubtitles"), systemImage: StudioSymbol.importCaptions)
                .frame(maxWidth: .infinity)
        }
        .controlSize(.large)
        .disabled(!viewModel.canGenerateCaptions && !viewModel.canExportCaptions)
        .help(viewModel.activeCaptionsStale ? StudioCaptionPanelText.stale : L10n.text("StudioSpeechSubtitlesHelp"))
        .accessibilityHint(viewModel.usesFinishedCaptions ? L10n.text("StudioSpeechScopeFinished") : L10n.text("StudioSpeechScopeClip"))
    }

    // MARK: In the Video

    private var overlay: StudioCaptionOverlay {
        viewModel.editor?.editingCaptionOverlay ?? StudioCaptionOverlay()
    }

    private var videoVisibility: some View {
        let note = viewModel.activeCaptionsStale
            ? L10n.text("StudioSpeechHiddenStale")
            : (overlay.enabled ? StudioCaptionText.drawnNote : L10n.text("StudioSpeechHidden"))
        return VStack(alignment: .leading, spacing: 4) {
            Toggle(L10n.text("StudioLabelShowInVideo"), isOn: Binding(
                get: { overlay.enabled },
                set: { viewModel.setCaptionsDrawn($0) }
            ))
            .toggleStyle(.checkbox)
            .disabled(!viewModel.isEditable || viewModel.finishedCaptionDraft != nil)
            .help(L10n.text("StudioLabelIncludeTheseCaptionsInThePreviewAnd"))
            .accessibilityHint(note)
            footnote(note)
        }
    }

    private var captionStyle: some View {
        DisclosureGroup(L10n.text("StudioSpeechStyle")) {
            VStack(alignment: .leading, spacing: 10) {
                LazyVGrid(columns: Self.lookColumns, spacing: 8) {
                    ForEach(Self.looks, id: \.self) { look in
                        StudioCaptionLookButton(appearance: look, isSelected: overlay.appearance == look) {
                            viewModel.setCaptionAppearance(look)
                        }
                    }
                }
                .disabled(!viewModel.isEditable)
                .accessibilityElement(children: .contain)
                .accessibilityLabel(L10n.text("StudioSpeechLook"))
                VStack(alignment: .leading, spacing: 10) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(L10n.text("StudioLabelSize"))
                            .foregroundStyle(.secondary)
                            .accessibilityHidden(true)
                        Picker(L10n.text("StudioLabelSize"), selection: Binding(
                            get: { overlay.size },
                            set: { viewModel.setCaptionSize($0) }
                        )) {
                            Text(L10n.text("StudioLabelSmall")).tag(StudioCaptionSize.small)
                            Text(L10n.text("StudioLabelMedium")).tag(StudioCaptionSize.medium)
                            Text(L10n.text("StudioLabelLarge")).tag(StudioCaptionSize.large)
                        }
                        .labelsHidden()
                        .pickerStyle(.segmented)
                    }
                    VStack(alignment: .leading, spacing: 4) {
                        Text(L10n.text("StudioLabelPosition"))
                            .foregroundStyle(.secondary)
                            .accessibilityHidden(true)
                        Picker(L10n.text("StudioLabelPosition"), selection: Binding(
                            get: { overlay.position },
                            set: { viewModel.setCaptionPosition($0) }
                        )) {
                            Text(L10n.text("StudioLabelBottom")).tag(StudioCaptionPosition.bottom)
                            Text(L10n.text("StudioLabelTop")).tag(StudioCaptionPosition.top)
                        }
                        .labelsHidden()
                        .pickerStyle(.segmented)
                    }
                }
                .disabled(!viewModel.isEditable)
            }
            .padding(.top, 8)
        }
    }

    // MARK: All Captions

    private func transcript(all: [StudioCaptionRow]) -> some View {
        let search = StudioCaptionSearch.normalized(query)
        let rows = viewModel.captionRows(matching: search)
        let playing = viewModel.captionIndexAtPlayhead
        let selected = viewModel.selectedCaptionIndex
        let position = viewModel.selectedCaptionRowPosition
        return VStack(alignment: .leading, spacing: 8) {
            // The open cue is drawn above the list, not in it. Its text box, steppers, and buttons
            // are AppKit controls, and in a lazy stack inside a second scroll view they stopped
            // taking clicks.
            if let position, all.indices.contains(position) {
                let row = all[position]
                StudioCaptionEditorCard(
                    viewModel: viewModel,
                    row: row,
                    position: position,
                    total: all.count,
                    problems: viewModel.captionProblems(at: row.index),
                    isAtPlayhead: playing == row.index
                )
                // A card of its own for each cue, so what was typed for one is not shown in the next.
                .id(row.index)
                .transition(.opacity)
            }
            searchField(found: rows.count, total: all.count, isSearching: !search.isEmpty)
            if rows.isEmpty {
                Text(StudioCaptionPanelText.noMatchesText(search))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 16)
            } else {
                ScrollViewReader { proxy in
                    ScrollView {
                        LazyVStack(alignment: .leading, spacing: 2) {
                            ForEach(rows) { row in
                                StudioCaptionRowButton(
                                    row: row,
                                    query: search,
                                    problems: viewModel.captionProblems(at: row.index),
                                    isAtPlayhead: playing == row.index,
                                    isSelected: selected == row.index
                                ) {
                                    viewModel.selectCaption(at: row.index)
                                }
                                .equatable()
                                .id(row.index)
                            }
                        }
                        .padding(4)
                    }
                    // Shorter while a cue is open, so the card and the list fit together.
                    .frame(maxHeight: selected == nil ? 420 : 240)
                    .background(StudioCaptionCard.fill, in: StudioCaptionCard.shape)
                    .overlay(StudioCaptionCard.shape.strokeBorder(StudioCaptionCard.stroke))
                    .onChange(of: selected) { _, index in
                        guard let index else { return }
                        withAnimation(motion) { proxy.scrollTo(index) }
                    }
                    .onChange(of: playing) { _, index in
                        // The list follows the video, but not away from a caption being edited.
                        guard let index, selected == nil else { return }
                        withAnimation(motion) { proxy.scrollTo(index) }
                    }
                }
                .accessibilityElement(children: .contain)
                .accessibilityLabel(L10n.text("StudioLabelCaptions"))
            }
        }
        .animation(motion, value: selected)
    }

    private func searchField(found: Int, total: Int, isSearching: Bool) -> some View {
        HStack(spacing: 6) {
            Image(systemName: StudioSymbol.searchCaptions)
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            TextField(L10n.text("StudioLabelSearchCaptions"), text: $query)
                .textFieldStyle(.plain)
                .onExitCommand { query = "" }
                .accessibilityLabel(L10n.text("StudioLabelSearchCaptions"))
            if isSearching {
                Text(StudioCaptionPanelText.searchCountText(found: found, total: total))
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .accessibilityLabel(L10n.format("StudioSpeechSearchResults", found, total))
                Button {
                    query = ""
                } label: {
                    Image(systemName: "xmark.circle.fill")
                }
                .buttonStyle(.plain)
                .foregroundStyle(.tertiary)
                .help(L10n.text("StudioSpeechClearSearch"))
                .accessibilityLabel(L10n.text("StudioSpeechClearSearch"))
            }
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 6)
        .background(StudioCaptionCard.fill, in: StudioCaptionCard.shape)
        .overlay(StudioCaptionCard.shape.strokeBorder(StudioCaptionCard.stroke))
    }

    // MARK: Checks

    private var checks: some View {
        let findings = viewModel.captionFindings
        let isClean = findings.isEmpty
        let fixable = findings.filter(\.canFix).count
        return StudioInspectorSection(title: L10n.text("StudioSpeechChecks")) {
            VStack(alignment: .leading, spacing: 8) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Image(systemName: isClean ? "checkmark.seal.fill" : StudioSymbol.captionProblem)
                        .foregroundStyle(isClean ? Color.green : Color.orange)
                        .accessibilityHidden(true)
                    Text(isClean ? StudioCaptionText.noProblems : StudioCaptionPanelText.problemSummary(findings))
                        .font(.callout)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 0)
                }
                if !isClean {
                    if let note = StudioCaptionText.manualFixNote(fixable: fixable, total: findings.count) {
                        footnote(note)
                    }
                    HStack(spacing: 8) {
                        if fixable > 0 {
                            Button {
                                viewModel.fixCaptions()
                            } label: {
                                Label(L10n.text("StudioLabelAutoFix"), systemImage: StudioSymbol.autoFixCaptions)
                            }
                            .help(L10n.text("StudioSpeechAutoFixHelp"))
                        }
                        Button {
                            viewModel.selectNextCaptionProblem()
                        } label: {
                            Label(L10n.text("StudioLabelNextProblem"), systemImage: StudioSymbol.nextCaptionProblem)
                        }
                        .help(L10n.text("StudioSpeechNextProblemHelp"))
                        .accessibilityHint(L10n.text("StudioSpeechNextProblemHelp"))
                    }
                    .labelStyle(.titleOnly)
                    .disabled(!viewModel.isEditable)
                }
            }
            .padding(10)
            .background(StudioCaptionCard.fill, in: StudioCaptionCard.shape)
            .overlay(StudioCaptionCard.shape.strokeBorder(StudioCaptionCard.stroke))
        }
    }

    private func footnote(_ text: String) -> some View {
        Text(text)
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }
}

/// The two readings follow the same project playhead, but the text editor stays on its chosen
/// proposal while the user listens or scrubs. Only an explicit action carries old text across.
private struct StudioFinishedCaptionReview: View {
    @ObservedObject var viewModel: StudioViewModel
    @ObservedObject var draft: StudioFinishedCaptionDraft
    @FocusState private var editing: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Label(L10n.text("StudioLabelReviewFinishedCaptions"), systemImage: "captions.bubble")
                .font(.headline)
                .accessibilityAddTraits(.isHeader)
            Text(L10n.text("StudioLabelThisDraftIsnTSavedOrExported"))
                .font(.caption)
                .foregroundStyle(.secondary)
            comparison
            proposedEditor(at: draft.selection)
            actions
        }
        .fixedSize(horizontal: false, vertical: true)
        .disabled(!viewModel.isEditable)
    }

    private var comparison: some View {
        let time = viewModel.projectPlayhead
        let previous = StudioCaptionEditing.position(at: time, in: draft.previous)
        let proposed = StudioCaptionEditing.position(at: time, in: draft.cues)
        return VStack(alignment: .leading, spacing: 8) {
            Label(L10n.format("StudioSpeechPlayhead", StudioCaptionPanelText.clockText(time)), systemImage: "clock")
                .font(.callout.monospacedDigit().weight(.semibold))
                .accessibilityLabel(L10n.format("StudioSpeechProjectPlayhead", time.isFinite ? time : 0))
            if !viewModel.usesFinishedCaptions {
                currentText(L10n.text("StudioSpeechClipCaption"), text: viewModel.clipCaptionAtPlayhead, canUse: proposed == draft.selection)
            }
            if draft.isReplacement {
                currentText(L10n.text("StudioSpeechCurrentCaption"), text: previous.map { draft.previous[$0].text },
                            canUse: proposed == draft.selection)
            }
            Divider()
            HStack {
                Text(L10n.text("StudioSpeechProposed")).font(.caption.weight(.semibold))
                Spacer()
                if let proposed, proposed != draft.selection {
                    Button(L10n.text("StudioSpeechEditThis")) { viewModel.selectProposedCaption(at: proposed, in: draft) }
                        .controlSize(.small)
                        .accessibilityLabel(L10n.text("StudioSpeechEditProposed"))
                }
            }
            comparisonText(proposed.map { draft.text(at: $0) })
        }
        .padding(10)
        .background(StudioCaptionCard.fill, in: StudioCaptionCard.shape)
        .overlay(StudioCaptionCard.shape.strokeBorder(StudioCaptionCard.stroke))
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.text("StudioSpeechCompare"))
    }

    private func currentText(_ title: String, text: String?, canUse: Bool) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack {
                Text(title).font(.caption.weight(.semibold))
                Spacer()
                if canUse, let text {
                    Button(L10n.text("StudioSpeechUseText")) {
                        viewModel.pause()
                        draft.setText(text, at: draft.selection)
                    }
                    .controlSize(.small)
                    .help(L10n.text("StudioSpeechUseTextHelp"))
                    .accessibilityLabel(L10n.format("StudioSpeechUseTextName", title))
                }
            }
            comparisonText(text)
        }
    }

    private func comparisonText(_ text: String?) -> some View {
        Text(text ?? L10n.text("StudioSpeechNoCaption"))
            .font(.callout)
            .foregroundStyle(text == nil ? Color.secondary : Color.primary)
            .textSelection(.enabled)
    }

    private func proposedEditor(at index: Int) -> some View {
        let cue = draft.cues[index]
        let position = StudioCaptionPanelText.positionText(index + 1, of: draft.cues.count)
        return VStack(alignment: .leading, spacing: 8) {
            HStack {
                Button {
                    viewModel.selectProposedCaption(at: index - 1, in: draft)
                } label: { Image(systemName: "chevron.left") }
                .disabled(index == 0)
                .keyboardShortcut(.leftArrow, modifiers: [.command, .option])
                .accessibilityLabel(L10n.text("StudioLabelPreviousProposedCaption"))
                .help(L10n.text("StudioSpeechPreviousHelp"))
                Text(position)
                    .font(.callout.weight(.semibold))
                    .frame(maxWidth: .infinity)
                Button {
                    viewModel.selectProposedCaption(at: index + 1, in: draft)
                } label: { Image(systemName: "chevron.right") }
                .disabled(index + 1 >= draft.cues.count)
                .keyboardShortcut(.rightArrow, modifiers: [.command, .option])
                .accessibilityLabel(L10n.text("StudioLabelNextProposedCaption"))
                .help(L10n.text("StudioSpeechNextHelp"))
            }
            HStack {
                Button(StudioCaptionPanelText.clockRangeText(cue)) {
                    viewModel.selectProposedCaption(at: index, in: draft)
                }
                .buttonStyle(.link)
                .font(.caption.monospacedDigit())
                .accessibilityLabel(L10n.format("StudioSpeechGoTo", StudioCaptionText.rangeText(cue)))
                .help(L10n.text("StudioSpeechGoToHelp"))
                Spacer()
                Button(L10n.text("StudioLabelReplay"), systemImage: "gobackward") { viewModel.replayCaption(cue) }
                    .keyboardShortcut("r", modifiers: [.command, .option])
                    .accessibilityLabel(L10n.text("StudioSpeechReplayProposed"))
                    .help(L10n.text("StudioSpeechReplayHelp"))
            }
            TextEditor(text: Binding(
                get: { draft.text(at: index) },
                set: { text in
                    if viewModel.isPlaying { viewModel.pause() }
                    draft.setText(text, at: index)
                }
            ))
            .focused($editing)
            .font(.body)
            .scrollContentBackground(.hidden)
            .padding(4)
            .frame(height: 66)
            .background(Color(nsColor: .textBackgroundColor), in: StudioCaptionCard.shape)
            .overlay(StudioCaptionCard.shape.strokeBorder(editing ? Color.accentColor : StudioCaptionCard.stroke))
            .accessibilityLabel(L10n.format("StudioSpeechProposedText", position))
            .onExitCommand { editing = false }
            .id(index)
        }
        .controlSize(.small)
        .padding(10)
        .background(Color.accentColor.opacity(0.1), in: StudioCaptionCard.shape)
    }

    private var actions: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(draft.isReplacement
                 ? L10n.text("StudioSpeechReplaceNote")
                 : L10n.text("StudioSpeechApplyNote"))
                .font(.caption)
            if let project = viewModel.manifest, let upgrade = StudioCaptionPanelText.upgradeMessage(project) {
                Text(upgrade).font(.caption).foregroundStyle(.secondary)
            }
            Button {
                viewModel.applyFinishedCaptions(draft, confirmUpgrade: confirmUpgrade)
            } label: {
                Text(draft.isReplacement ? L10n.text("StudioSpeechReplaceFinished") : L10n.text("StudioCanvasApply"))
                    .frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent)
            .disabled(!viewModel.canAssemble)
            .help(L10n.text("StudioSpeechApplyHelp"))
            Button {
                viewModel.keepCurrentCaptions(draft)
            } label: {
                Text(L10n.text("StudioLabelKeepCurrent")).frame(maxWidth: .infinity)
            }
            .help(L10n.text("StudioSpeechDiscardHelp"))
            .accessibilityHint(L10n.text("StudioSpeechDiscardHint"))
        }
    }

    private func confirmUpgrade(_ message: String) -> Bool {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = L10n.text("StudioSpeechUpgradeQuestion")
        alert.informativeText = message
        alert.addButton(withTitle: L10n.text("StudioCancel"))
        let copy = viewModel.manifest?.sources.screen.external == true
        alert.addButton(withTitle: copy ? L10n.text("StudioSpeechCopyApply") : L10n.text("StudioSpeechUpgradeApply"))
        return alert.runModal() == .alertSecondButtonReturn
    }
}

/// The rounded box the Captions panel puts its groups in.
private enum StudioCaptionCard {
    static let shape = RoundedRectangle(cornerRadius: 8, style: .continuous)
    static let fill = Color.primary.opacity(0.04)
    static let stroke = Color.primary.opacity(0.08)
}

// MARK: - Pieces

/// What was last done to the captions, with a way to close it.
private struct StudioCaptionNoticeBanner: View {
    let notice: StudioCaptionNotice
    let retry: (() -> Void)?
    let dismiss: () -> Void

    var body: some View {
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: symbol)
                .foregroundStyle(tint)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 4) {
                if let title = notice.title {
                    Text(title)
                        .font(.callout.weight(.semibold))
                }
                Text(notice.message)
                    .font(notice.title == nil ? .callout : .caption)
                    .foregroundStyle(notice.title == nil ? .primary : .secondary)
                    .fixedSize(horizontal: false, vertical: true)
                if let retry {
                    Button(notice.kind == .noSpeech ? StudioCaptionPanelText.tryAnotherLanguage : L10n.text("StudioSpeechTryAgain"), action: retry)
                        .controlSize(.small)
                        .padding(.top, 2)
                }
            }
            Spacer(minLength: 0)
            Button(action: dismiss) {
                Image(systemName: "xmark")
                    .font(.caption.weight(.semibold))
            }
            .buttonStyle(.plain)
            .foregroundStyle(.secondary)
            .help(L10n.text("StudioLabelDismiss"))
            .accessibilityLabel(L10n.text("StudioLabelDismissMessage"))
        }
        .padding(10)
        .background(tint.opacity(0.12), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(tint.opacity(0.3)))
        .accessibilityElement(children: .contain)
    }

    private var symbol: String {
        switch notice.kind {
        case .done: return "checkmark.circle.fill"
        case .info: return "info.circle.fill"
        case .noSpeech: return StudioSymbol.noSpeech
        case .problem: return StudioSymbol.captionProblem
        }
    }

    private var tint: Color {
        switch notice.kind {
        case .done: return .green
        case .info: return .accentColor
        case .noSpeech: return .orange
        case .problem: return .red
        }
    }
}

/// A look for drawn captions, shown as the painter draws it.
private struct StudioCaptionLookButton: View {
    let appearance: StudioCaptionAppearance
    let isSelected: Bool
    let action: () -> Void
    @State private var isHovered = false

    private var name: String { StudioCaptionPanelText.lookName(appearance) }

    var body: some View {
        Button(action: action) {
            VStack(spacing: 5) {
                Group {
                    if let image = StudioCaptionLookTile.image(for: appearance) {
                        Image(decorative: image, scale: StudioCaptionLookTile.scale)
                            .resizable()
                            .interpolation(.high)
                            .aspectRatio(contentMode: .fill)
                    } else {
                        Color.secondary.opacity(0.3)
                    }
                }
                .frame(height: StudioCaptionLookTile.size.height)
                .frame(minWidth: 0, maxWidth: .infinity)
                .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                Text(name)
                    .font(.caption)
                    .foregroundStyle(isSelected ? .primary : .secondary)
                    .lineLimit(1)
            }
            .padding(5)
            .background(
                RoundedRectangle(cornerRadius: 9, style: .continuous)
                    .fill(isSelected ? Color.accentColor.opacity(0.16) : isHovered ? Color.primary.opacity(0.06) : Color.clear)
            )
            .overlay(
                RoundedRectangle(cornerRadius: 9, style: .continuous)
                    .strokeBorder(isSelected ? Color.accentColor : Color.clear, lineWidth: 2)
            )
            .contentShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .help(L10n.format("StudioSpeechLookHelp", name))
        .accessibilityLabel(name)
        .accessibilityValue(isSelected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

/// The mark on a cue the checks found problems in.
private struct StudioCaptionProblemBadge: View {
    let problems: [StudioCaptionFindingKind]

    var body: some View {
        HStack(spacing: 2) {
            Image(systemName: StudioSymbol.captionProblem)
            if problems.count > 1 {
                Text("\(problems.count)")
                    .monospacedDigit()
            }
        }
        .font(.caption)
        .foregroundStyle(.orange)
        .help(StudioCaptionPanelText.problemsText(problems))
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(L10n.format("StudioSpeechProblems", StudioCaptionPanelText.problemsText(problems)))
    }
}

/// A cue in the list of the Captions panel. It is drawn again only when what it shows changes,
/// because the panel is drawn again each time the playhead moves.
private struct StudioCaptionRowButton: View, Equatable {
    let row: StudioCaptionRow
    let query: String
    let problems: [StudioCaptionFindingKind]
    let isAtPlayhead: Bool
    /// Whether the cue is the one open in the card above the list.
    let isSelected: Bool
    let action: () -> Void
    @State private var isHovered = false

    static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.row == rhs.row && lhs.query == rhs.query && lhs.problems == rhs.problems
            && lhs.isAtPlayhead == rhs.isAtPlayhead && lhs.isSelected == rhs.isSelected
    }

    private var fill: Color {
        if isSelected { return Color.accentColor.opacity(0.16) }
        if isAtPlayhead { return Color.accentColor.opacity(0.08) }
        return isHovered ? Color.primary.opacity(0.06) : Color.clear
    }

    var body: some View {
        let text = StudioCaptionText.rowText(row.cue)
        Button(action: action) {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Text(StudioCaptionPanelText.clockRangeText(row.cue))
                        .font(.caption.monospacedDigit())
                        .foregroundStyle(isAtPlayhead ? Color.accentColor : Color.secondary)
                    Spacer(minLength: 0)
                    if !problems.isEmpty {
                        StudioCaptionProblemBadge(problems: problems)
                    }
                }
                Text(StudioCaptionSearch.highlighted(text, query: query))
                    .lineLimit(2)
                    .multilineTextAlignment(.leading)
                    .foregroundStyle(.primary)
            }
            .padding(.vertical, 6)
            .padding(.leading, 10)
            .padding(.trailing, 8)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(fill)
            )
            .overlay(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .strokeBorder(isSelected ? Color.accentColor.opacity(0.55) : Color.clear)
            )
            .overlay(alignment: .leading) {
                if isAtPlayhead {
                    Capsule()
                        .fill(Color.accentColor)
                        .frame(width: 3)
                        .padding(.vertical, 6)
                        .padding(.leading, 2)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(L10n.format("StudioSpeechNamedMessage", StudioCaptionText.rangeText(row.cue), text))
        .accessibilityValue(accessibilityValue)
        .accessibilityAddTraits(isSelected ? [.isButton, .isSelected] : .isButton)
        .accessibilityHint(L10n.text("StudioSpeechEditHint"))
    }

    private var accessibilityValue: String {
        [
            isSelected ? L10n.text("StudioSpeechOpenForEditing") : nil,
            isAtPlayhead ? L10n.text("StudioSpeechAtPlayhead") : nil,
            problems.isEmpty ? nil : L10n.format("StudioSpeechProblems", StudioCaptionPanelText.problemsText(problems)),
        ]
        .compactMap { $0 }
        .formatted(.list(type: .and).locale(L10n.locale))
    }
}

/// The cue open for editing, in a card above the list of the Captions panel: its text, its timing,
/// and splitting, merging, and deleting it, with a way to the cues either side. What is typed
/// stays here and in the view model's pending text until the box is left or another cue is chosen.
private struct StudioCaptionEditorCard: View {
    @ObservedObject var viewModel: StudioViewModel
    let row: StudioCaptionRow
    /// Where the cue is in time order, from 0.
    let position: Int
    let total: Int
    let problems: [StudioCaptionFindingKind]
    let isAtPlayhead: Bool
    @State private var draft = ""
    @FocusState private var isEditing: Bool

    private var title: String {
        StudioCaptionPanelText.positionText(position + 1, of: total)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 6) {
                Button {
                    viewModel.selectCaption(by: -1)
                } label: {
                    Image(systemName: "chevron.left")
                }
                .disabled(!viewModel.canSelectCaption(by: -1))
                .help(L10n.text("StudioSpeechPrevious"))
                .accessibilityLabel(L10n.text("StudioSpeechPrevious"))

                VStack(alignment: .leading, spacing: 1) {
                    Text(title)
                        .font(.callout.weight(.semibold))
                    Text(StudioCaptionPanelText.clockRangeText(row.cue))
                        .font(.caption.monospacedDigit())
                        .foregroundStyle(isAtPlayhead ? Color.accentColor : Color.secondary)
                        .accessibilityLabel(StudioCaptionText.rangeText(row.cue))
                }
                .frame(maxWidth: .infinity, alignment: .leading)

                Button {
                    viewModel.selectCaption(by: 1)
                } label: {
                    Image(systemName: "chevron.right")
                }
                .disabled(!viewModel.canSelectCaption(by: 1))
                .help(L10n.text("StudioSpeechNext"))
                .accessibilityLabel(L10n.text("StudioSpeechNext"))

                Button(L10n.text("StudioLabelDone")) {
                    viewModel.selectCaption(at: nil)
                }
                .buttonStyle(.borderedProminent)
                .help(L10n.text("StudioLabelCloseThisCaptionEsc"))
            }
            .controlSize(.small)

            TextEditor(text: Binding(
                get: { draft },
                set: { text in
                    draft = text
                    viewModel.setPendingCaptionText(text)
                }
            ))
            .focused($isEditing)
            .font(.body)
            .scrollContentBackground(.hidden)
            .padding(4)
            // A fixed height: the panel scrolls, so a box that could grow would be given no limit.
            .frame(height: 64)
            .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .strokeBorder(isEditing ? Color.accentColor : Color(nsColor: .separatorColor), lineWidth: isEditing ? 2 : 1)
            )
            .accessibilityLabel(L10n.text("StudioLabelCaptionText"))

            if !problems.isEmpty {
                Label(StudioCaptionPanelText.problemsText(problems), systemImage: StudioSymbol.captionProblem)
                    .font(.caption)
                    .foregroundStyle(.orange)
                    .fixedSize(horizontal: false, vertical: true)
            }

            VStack(spacing: 6) {
                timeRow(.start)
                timeRow(.end)
            }

            HStack(spacing: 6) {
                if viewModel.usesFinishedCaptions {
                    Button {
                        viewModel.replayCaption(row.cue)
                    } label: { Image(systemName: "gobackward") }
                    .accessibilityLabel(L10n.text("StudioSpeechReplayFinished"))
                    .help(L10n.text("StudioLabelReplayThisPassageOfTheFinishedVideo"))
                }
                Button {
                    viewModel.splitSelectedCaptionAtPlayhead()
                } label: {
                    Label(L10n.text("StudioLabelSplit"), systemImage: StudioSymbol.splitCaption)
                }
                .disabled(!viewModel.canSplitSelectedCaption)
                .help(L10n.text("StudioLabelSplitThisCaptionInTwoAtThe"))
                .accessibilityLabel(L10n.text("StudioLabelSplitCaption"))
                Button {
                    viewModel.mergeSelectedCaptionWithNext()
                } label: {
                    Label(L10n.text("StudioLabelMerge"), systemImage: StudioSymbol.mergeCaption)
                }
                .disabled(!viewModel.canMergeSelectedCaption)
                .help(L10n.text("StudioLabelPutThisCaptionTogetherWithTheOne"))
                .accessibilityLabel(L10n.text("StudioLabelMergeWithNextCaption"))
                Spacer(minLength: 0)
                Button(role: .destructive) {
                    viewModel.removeSelectedCaption()
                } label: {
                    Label(L10n.text("StudioLabelDelete"), systemImage: StudioSymbol.delete)
                        .labelStyle(.iconOnly)
                }
                .help(L10n.text("StudioLabelDeleteCaption"))
                .accessibilityLabel(L10n.text("StudioLabelDeleteCaption"))
            }
            .controlSize(.small)
            .disabled(!viewModel.isEditable)
        }
        .padding(10)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(Color.accentColor.opacity(0.10))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .strokeBorder(Color.accentColor.opacity(0.55), lineWidth: 1)
        )
        .onAppear { draft = row.cue.text }
        .onChange(of: row.cue.text) { _, text in
            draft = text
        }
        .onChange(of: isEditing) { _, editing in
            if !editing { viewModel.commitCaptionText() }
        }
        .onExitCommand {
            viewModel.selectCaption(at: nil)
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.format("StudioSpeechEditing", title))
    }

    private func timeRow(_ edge: StudioCaptionEdge) -> some View {
        let time = edge == .start ? row.cue.start : row.cue.end
        let name = edge == .start ? L10n.text("StudioSpeechStart") : L10n.text("StudioSpeechEnd")
        return HStack(spacing: 6) {
            Text(name)
                .font(.caption)
                .foregroundStyle(.secondary)
                .frame(minWidth: 34, alignment: .leading)
            Text(StudioCaptionPanelText.clockText(time))
                .font(.callout.monospacedDigit())
                .accessibilityHidden(true)
            Spacer(minLength: 4)
            Stepper(
                "",
                onIncrement: { viewModel.nudgeSelectedCaption(edge, by: 0.1) },
                onDecrement: { viewModel.nudgeSelectedCaption(edge, by: -0.1) }
            )
            .labelsHidden()
            .help(edge == .start ? L10n.text("StudioSpeechMoveStart") : L10n.text("StudioSpeechMoveEnd"))
            .accessibilityLabel(edge == .start ? L10n.text("StudioSpeechCaptionStart") : L10n.text("StudioSpeechCaptionEnd"))
            .accessibilityValue(L10n.format("StudioSpeechTimeValue", time.isFinite ? time : 0))
            Button(L10n.text("StudioLabelAtPlayhead")) {
                viewModel.setSelectedCaptionAtPlayhead(edge)
            }
            .controlSize(.small)
            .help(edge == .start ? L10n.text("StudioSpeechStartHere") : L10n.text("StudioSpeechEndHere"))
            .accessibilityLabel(edge == .start ? L10n.text("StudioSpeechStartHere") : L10n.text("StudioSpeechEndHere"))
        }
        .disabled(!viewModel.isEditable)
    }
}
