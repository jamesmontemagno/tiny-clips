import AppKit
import SwiftUI

@MainActor
class GuideWindow: NSWindow, NSWindowDelegate {
    private var onDismiss: (() -> Void)?
    private var didClose = false
    private let navigation = GuideNavigation()

    var selectedTopic: GuideSection { navigation.selection }

    func selectTopic(_ topic: GuideSection) {
        navigation.select(topic)
    }

    convenience init(onDismiss: @escaping () -> Void) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 780, height: 680),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )

        self.onDismiss = onDismiss
        self.delegate = self
        self.isReleasedWhenClosed = false
        self.title = L10n.text("GuideMacWindowTitle")
        self.contentMinSize = NSSize(width: 700, height: 460)
        self.center()
        self.contentView = NSHostingView(rootView: GuideWindowView(navigation: navigation))
    }

    func windowWillClose(_ notification: Notification) {
        guard !didClose else { return }
        didClose = true
        let callback = onDismiss
        onDismiss = nil
        callback?()
    }
}

enum GuideSection: String, CaseIterable, Identifiable {
    case capture, editor, recording, studio, library, agents, help

    var id: String { rawValue }
    var tabTitle: String {
        switch self {
        case .capture: L10n.text("GuideCaptureTab")
        case .editor: L10n.text("GuideEditorTab")
        case .recording: L10n.text("GuideRecordingTab")
        case .studio: L10n.text("GuideStudioTab")
        case .library: L10n.text("GuideLibraryTab")
        case .agents: L10n.text("GuideAgentsTab")
        case .help: L10n.text("GuideHelpTab")
        }
    }

    var title: String {
        switch self {
        case .capture: L10n.text("GuideCaptureHeading")
        case .editor: L10n.text("GuideEditorHeading")
        case .recording: L10n.text("GuideRecordingHeading")
        case .studio: L10n.text("GuideStudioHeading")
        case .library: L10n.text("GuideLibraryHeading")
        case .agents: L10n.text("GuideAgentsHeading")
        case .help: L10n.text("GuideHelpHeading")
        }
    }

    var introduction: String {
        switch self {
        case .capture: L10n.text("GuideCaptureIntro")
        case .editor: L10n.text("GuideEditorIntro")
        case .recording: L10n.text("GuideRecordingIntro")
        case .studio: L10n.text("GuideStudioIntro")
        case .library: L10n.text("GuideLibraryIntro")
        case .agents: L10n.text("GuideAgentsIntro")
        case .help: L10n.text("GuideHelpIntro")
        }
    }

    var documentationTitle: String {
        switch self {
        case .capture: L10n.text("GuideCaptureMore")
        case .editor: L10n.text("GuideEditorMore")
        case .recording: L10n.text("GuideRecordingMore")
        case .studio: L10n.text("GuideStudioMore")
        case .library: L10n.text("GuideLibraryMore")
        case .agents: L10n.text("GuideAgentsMore")
        case .help: L10n.text("GuideHelpMore")
        }
    }

    var documentationURL: URL {
        let page: String
        switch self {
        case .capture: page = "docs-capture"
        case .editor: page = "docs-editor"
        case .recording: page = "docs-recording"
        case .studio: page = "docs-studio"
        case .library: page = "docs-library"
        case .agents: page = "agents"
        case .help: page = "docs-help"
        }
        return URL(string: "https://tinyclips.app/\(page).html")!
    }
}

@MainActor
final class GuideNavigation: ObservableObject {
    @Published var selection: GuideSection = .capture

    func select(_ topic: GuideSection?) {
        if let topic { selection = topic }
    }
}

private struct GuideWindowView: View {
    @ObservedObject var navigation: GuideNavigation
    @ObservedObject private var settings = CaptureSettings.shared

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("GuideTitle"))
                    .font(.title.bold())
                    .accessibilityAddTraits(.isHeader)
                Text(L10n.text("GuideIntro"))
                    .foregroundStyle(.secondary)
            }
            TabView(selection: $navigation.selection) {
                ForEach(GuideSection.allCases) { section in
                    ScrollView {
                        VStack(alignment: .leading, spacing: 20) {
                            VStack(alignment: .leading, spacing: 8) {
                                Text(section.title)
                                    .font(.title2.bold())
                                    .accessibilityAddTraits(.isHeader)
                                Text(section.introduction)
                                    .foregroundStyle(.secondary)
                            }
                            GuideIllustration(section: section)
                            sectionContent(for: section)
                            Link(section.documentationTitle, destination: section.documentationURL)
                        }
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(20)
                        .frame(maxWidth: 820, alignment: .topLeading)
                        .frame(maxWidth: .infinity, alignment: .top)
                    }
                    .tabItem { Text(section.tabTitle) }
                    .tag(section)
                    .accessibilityIdentifier("Guide\(section.rawValue.capitalized)Tab")
                }
            }
            .accessibilityLabel(L10n.text("GuideTopics"))
        }
        .padding(20)
        .frame(minWidth: 700, maxWidth: .infinity, minHeight: 460, maxHeight: .infinity, alignment: .topLeading)
        .background(.background)
    }

    @ViewBuilder
    private func sectionContent(for section: GuideSection) -> some View {
        switch section {
        case .capture: captureContent
        case .editor: editorContent
        case .recording: recordingContent
        case .studio: studioContent
        case .library: libraryContent
        case .agents:
            sectionCard(title: L10n.text("GuideControl"), icon: "lock.shield") {
                feature(L10n.text("BookAgentsLocalAndOptInHeading"), L10n.text("BookAgentsLocalAndOptInBody"))
                feature(L10n.text("BookAgentsChoosePermissionsHeading"), L10n.text("BookAgentsChoosePermissionsBody"))
                feature(L10n.text("BookAgentsToolsNotAnAiHeading"), L10n.text("BookAgentsToolsNotAnAiBody"))
            }
            sectionCard(title: L10n.text("GuideConnectAgent"), icon: "terminal") {
                AgentControlSetupView()
            }
        case .help: helpContent
        }
    }

    private var captureContent: some View {
        VStack(alignment: .leading, spacing: 20) {
            sectionCard(title: L10n.text("GuideFirstCapture"), icon: "camera") {
                steps([
                    L10n.text("GuideCaptureStart"),
                    L10n.text("GuideCaptureTarget"),
                    L10n.text("GuideCaptureMagnify"),
                    L10n.text("GuideCaptureRecord"),
                    L10n.text("GuideCaptureFinish")
                ])
            }
            sectionCard(title: L10n.text("GuideLongCapture"), icon: "arrow.down.doc") {
                feature(L10n.text("GuideScrollScreenshot"), L10n.text("GuideScrollHow"))
                feature(L10n.text("GuideKeepOverlap"), L10n.text("GuideOverlapHow"))
                Link(L10n.text("GuideScrollingLink"), destination: URL(string: "https://tinyclips.app/docs-scrolling-ocr.html")!)
            }
            sectionCard(title: L10n.text("GuideTextFiles"), icon: "text.viewfinder") {
                feature(L10n.text("GuideOcrShortcut"), L10n.text("GuideCopyTextHow"))
                feature(L10n.text("GuideNextAction"), L10n.text("GuideNextHow"))
            }
        }
    }

    private var editorContent: some View {
        VStack(alignment: .leading, spacing: 20) {
            sectionCard(title: L10n.text("GuideExplain"), icon: "pencil.tip.crop.circle") {
                steps([
                    L10n.text("BookExplainStep1"),
                    L10n.text("BookExplainStep2"),
                    L10n.text("BookExplainStep3"),
                    L10n.text("BookExplainStep4")
                ])
                feature(L10n.text("BookEditorMagnifyADetailHeading"), L10n.text("BookEditorMagnifyADetailBody"))
                feature(L10n.text("BookEditorTextAndCalloutsHeading"), L10n.text("BookEditorTextAndCalloutsBody"))
            }
            sectionCard(title: L10n.text("GuideHideDetails"), icon: "eye.slash") {
                feature(L10n.text("BookEditorSolidMeansCoveredHeading"), L10n.text("BookEditorSolidMeansCoveredBody"))
                feature(L10n.text("BookEditorFindSensitiveTextHeading"), L10n.text("BookEditorFindSensitiveTextBody"))
                feature(L10n.text("BookEditorReviewBeforeSharingHeading"), L10n.text("BookEditorReviewBeforeSharingBody"))
            }
            sectionCard(title: L10n.text("GuideFrameResult"), icon: "photo.on.rectangle") {
                feature(L10n.text("BookEditorBackgroundAndSpacingHeading"), L10n.text("BookEditorBackgroundAndSpacingBody"))
                feature(L10n.text("BookEditorExportFramesHeading"), L10n.text("BookEditorExportFramesBody"))
            }
        }
    }

    private var recordingContent: some View {
        VStack(alignment: .leading, spacing: 20) {
            sectionCard(title: L10n.text("GuideMakeRecording"), icon: "record.circle") {
                steps([
                    L10n.text("BookMakeRecordingStep1"),
                    L10n.text("BookMakeRecordingStep2"),
                    L10n.text("BookMakeRecordingStep3"),
                    L10n.text("BookMakeRecordingStep4")
                ])
            }
            sectionCard(title: L10n.text("GuideSetupDemo"), icon: "mic") {
                feature(L10n.text("BookRecordingAudioAndCameraHeading"), L10n.text("BookRecordingAudioAndCameraBody"))
                feature(L10n.text("BookRecordingAttentionAndTimingHeading"), L10n.text("BookRecordingAttentionAndTimingBody"))
                feature(L10n.text("BookRecordingTeleprompterHeading"), L10n.text("BookRecordingTeleprompterBody"))
            }
            sectionCard(title: L10n.text("GuideTrimFrame"), icon: "scissors") {
                feature(L10n.text("BookRecordingChooseTheRangeHeading"), L10n.text("BookRecordingChooseTheRangeBody"))
                feature(L10n.text("BookRecordingJumpToMarkedMomentsHeading"), L10n.text("BookRecordingJumpToMarkedMomentsBody"))
                feature(L10n.text("BookRecordingUseAFrameOrHeading"), L10n.text("BookRecordingUseAFrameOrBody"))
                feature(L10n.text("BookRecordingSaveAMovieHeading"), L10n.text("BookRecordingSaveAMovieBody"))
                feature(L10n.text("BookRecordingContinueInStudioHeading"), L10n.text("BookRecordingContinueInStudioBody"))
                feature(L10n.text("BookRecordingUnsavedVideosHeading"), L10n.text("BookRecordingUnsavedVideosBody"))
                feature(L10n.text("BookRecordingNeedEditableLayersHeading"), L10n.text("BookRecordingNeedEditableLayersBody"))
            }
            sectionCard(title: L10n.text("GuideEditGif"), icon: "crop") {
                feature(L10n.text("BookRecordingCheckTheLoopHeading"), L10n.text("BookRecordingCheckTheLoopBody"))
                feature(L10n.text("BookRecordingSaveYourEditHeading"), L10n.text("BookRecordingSaveYourEditBody"))
                feature(L10n.text("BookRecordingMeetASizeLimitHeading"), L10n.text("BookRecordingMeetASizeLimitBody"))
                feature(L10n.text("BookRecordingIfTheLoopIsHeading"), L10n.text("BookRecordingIfTheLoopIsBody"))
            }
        }
    }

    private var studioContent: some View {
        VStack(alignment: .leading, spacing: 20) {
            sectionCard(title: L10n.text("GuideLayers"), icon: "square.stack.3d.up") {
                feature(L10n.text("BookStudioStudioHeading"), L10n.text("BookStudioStudioBody"))
                steps([
                    L10n.text("BookLayersStep1"),
                    L10n.text("BookLayersStep2"),
                    L10n.text("BookLayersStep3"),
                    L10n.text("BookLayersStep4"),
                    L10n.text("BookLayersStep5")
                ])
            }
            sectionCard(title: L10n.text("GuideTimeline"), icon: "timeline.selection") {
                feature(L10n.text("BookStudioMakeRoomForTheHeading"), L10n.text("BookStudioMakeRoomForTheBody"))
                feature(L10n.text("BookStudioScenesAndZoomsHeading"), L10n.text("BookStudioScenesAndZoomsBody"))
                feature(L10n.text("BookStudioCutsAndSpeedHeading"), L10n.text("BookStudioCutsAndSpeedBody"))
                feature(L10n.text("BookStudioAnnotationsHeading"), L10n.text("BookStudioAnnotationsBody"))
                feature(L10n.text("BookStudioMagnifyADetailHeading"), L10n.text("BookStudioMagnifyADetailBody"))
            }
            sectionCard(title: L10n.text("GuideCaptionsExports"), icon: "captions.bubble") {
                feature(L10n.text("BookStudioGenerateImportAndReviewHeading"), L10n.text("BookStudioGenerateImportAndReviewBody"))
                feature(L10n.text("BookStudioChooseHowCaptionsAppearHeading"), L10n.text("BookStudioChooseHowCaptionsAppearBody"))
                feature(L10n.text("BookStudioExportMpHeading"), L10n.text("BookStudioExportMpBody"))
            }
            sectionCard(title: L10n.text("GuideKeepEditable"), icon: "folder") {
                feature(L10n.text("BookStudioSaveProjectAndSaveHeading"), L10n.text("BookStudioSaveProjectAndSaveBody"))
                feature(L10n.text("BookStudioReopenAndManageHeading"), L10n.text("BookStudioReopenAndManageBody"))
            }
        }
    }

    private var libraryContent: some View {
        VStack(alignment: .leading, spacing: 20) {
            sectionCard(title: L10n.text("GuideFindCapture"), icon: "photo.stack") {
                steps([
                    L10n.text("BookFindCaptureStep1"),
                    L10n.text("BookFindCaptureStep2"),
                    L10n.text("BookFindCaptureStep3"),
                    L10n.text("BookFindCaptureStep4")
                ])
            }
            sectionCard(title: L10n.text("GuideOrganize"), icon: "tag") {
                feature(L10n.text("BookLibraryFavoritesTagsAndCollectionsHeading"), L10n.text("BookLibraryFavoritesTagsAndCollectionsBody"))
                feature(L10n.text("BookLibraryWorkWithASelectionHeading"), L10n.text("BookLibraryWorkWithASelectionBody"))
                feature(L10n.text("BookLibraryLibraryPreferencesHeading"), L10n.text("BookLibraryLibraryPreferencesBody"))
            }
            sectionCard(title: L10n.text("GuideShareCarefully"), icon: "square.and.arrow.up") {
                feature(L10n.text("BookLibraryLocalSharingHeading"), L10n.text("BookLibraryLocalSharingBody"))
                feature(L10n.text("BookLibraryOlderUploadLinksHeading"), L10n.text("BookLibraryOlderUploadLinksBody"))
                feature(L10n.text("BookLibraryReviewTheOutputHeading"), L10n.text("BookLibraryReviewTheOutputBody"))
            }
        }
    }

    private var helpContent: some View {
        VStack(alignment: .leading, spacing: 20) {
            sectionCard(title: L10n.text("GuideDefaults"), icon: "gearshape") {
                steps([
                    L10n.text("BookDefaultsStep1"),
                    L10n.text("BookDefaultsStep2"),
                    L10n.text("BookDefaultsStep3"),
                    L10n.text("BookDefaultsStep4")
                ])
            }
            sectionCard(title: L10n.text("GuideGlobalShortcuts"), icon: "command") {
                Text(L10n.text("GuideShortcutsIntro"))
                shortcutRow(title: L10n.text("GuideScreenshotShortcut"), action: .screenshot)
                shortcutRow(title: L10n.text("GuideRegionShortcut"), action: .screenshotRegion)
                shortcutRow(title: L10n.text("GuideWindowShortcut"), action: .screenshotWindow)
                shortcutRow(title: L10n.text("GuideScreenShortcut"), action: .screenshotScreen)
                shortcutRow(title: L10n.text("GuideVideoShortcut"), action: .recordVideo)
                shortcutRow(title: L10n.text("GuideStudioShortcut"), action: .studioRecording)
                shortcutRow(title: L10n.text("GuideGifShortcut"), action: .recordGif)
                shortcutRow(title: L10n.text("GuideStopShortcut"), action: .stopRecording)
                shortcutRow(title: L10n.text("GuideOcrShortcut"), action: .copyTextFromRegion)
            }
            sectionCard(title: L10n.text("GuideAppKeys"), icon: "keyboard") {
                feature(L10n.text("BookHelpPickerHeading"), L10n.text("BookHelpPickerBody"))
                feature(L10n.text("BookHelpMenusAndTooltipsHeading"), L10n.text("BookHelpMenusAndTooltipsBody"))
                feature(L10n.text("BookHelpRegionSelectionHeading"), L10n.text("BookHelpRegionSelectionBody"))
                feature(L10n.text("BookHelpEditorsStudioAndLibraryHeading"), L10n.text("BookHelpEditorsStudioAndLibraryBody"))
                feature(L10n.text("BookHelpSettingsAndQuitHeading"), L10n.text("BookHelpSettingsAndQuitBody"))
            }
            sectionCard(title: L10n.text("GuidePreferences"), icon: "slider.horizontal.3") {
                feature(L10n.text("BookHelpAfterCaptureHeading"), L10n.text("BookHelpAfterCaptureBody"))
                feature(L10n.text("BookHelpNothingCapturesHeading"), L10n.text("BookHelpNothingCapturesBody"))
                feature(L10n.text("BookHelpMissingFilesOrWindowsHeading"), L10n.text("BookHelpMissingFilesOrWindowsBody"))
                feature(L10n.text("BookHelpIncludeTinyClipsInHeading"), L10n.text("BookHelpIncludeTinyClipsInBody"))
            }
            sectionCard(title: L10n.text("GuideUpdates"), icon: "questionmark.circle") {
                #if APPSTORE
                feature(L10n.text("BookHelpMacAppStoreHeading"), L10n.text("BookHelpMacAppStoreBody"))
                #else
                feature(L10n.text("BookHelpDirectDownloadHeading"), L10n.text("BookHelpDirectDownloadBody"))
                #endif
                feature(L10n.text("BookHelpAgentConnectionHeading"), L10n.text("BookHelpAgentConnectionBody"))
                Link(L10n.text("GuideAgentLink"), destination: URL(string: "https://github.com/jamesmontemagno/tiny-clips/blob/main/docs/agent-integration.md")!)
            }
        }
    }

    private func sectionCard<Content: View>(title: String, icon: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 14) {
            Label(title, systemImage: icon)
                .font(.headline)
                .accessibilityAddTraits(.isHeader)
            content()
        }
        .padding(16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
    }

    private func feature(_ title: String, _ text: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.subheadline.weight(.semibold))
            Text(text).foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .combine)
    }

    private func steps(_ items: [String]) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            ForEach(Array(items.enumerated()), id: \.offset) { index, text in
                HStack(alignment: .top, spacing: 12) {
                    Text("\(index + 1)")
                        .font(.caption.bold())
                        .frame(width: 24, height: 24)
                        .background(Color.accentColor.opacity(0.12), in: Circle())
                        .accessibilityHidden(true)
                    Text(text).frame(maxWidth: .infinity, alignment: .leading)
                }
                .accessibilityElement(children: .ignore)
                .accessibilityLabel(L10n.format("GuideStep", index + 1, text))
            }
        }
    }

    private func shortcutRow(title: String, action: HotKeyAction) -> some View {
        LabeledContent(title) {
            Text(settings.hotKeyBinding(for: action).displayString)
                .font(.system(.body, design: .monospaced))
                .foregroundStyle(.secondary)
        }
        .padding(.vertical, 2)
    }
}

private struct GuideIllustration: View {
    let section: GuideSection

    var body: some View {
        VStack(spacing: 16) {
            drawing
            Text(L10n.format("GuideIllustration", caption))
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .padding(20)
        .frame(maxWidth: .infinity)
        .background(
            LinearGradient(colors: [Color.accentColor.opacity(0.12), Color.accentColor.opacity(0.03)],
                           startPoint: .topLeading, endPoint: .bottomTrailing),
            in: RoundedRectangle(cornerRadius: 16)
        )
        .overlay(RoundedRectangle(cornerRadius: 16).stroke(Color.accentColor.opacity(0.18)))
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(L10n.format("GuideIllustrationLabel", caption))
    }

    private var caption: String {
        switch section {
        case .capture: L10n.text("GuideCaptureCaption")
        case .editor: L10n.text("GuideEditorCaption")
        case .recording: L10n.text("GuideRecordingCaption")
        case .studio: L10n.text("GuideStudioCaption")
        case .library: L10n.text("GuideLibraryCaption")
        case .agents: L10n.text("GuideAgentsCaption")
        case .help: L10n.text("GuideHelpCaption")
        }
    }

    @ViewBuilder
    private var drawing: some View {
        switch section {
        case .capture:
            HStack(spacing: 16) {
                window(title: L10n.text("GuidePicker")) {
                    HStack(spacing: 16) {
                        symbol("selection.pin.in.out", L10n.text("GuideRegion"))
                        symbol("display", L10n.text("GuideScreen"))
                        symbol("macwindow", L10n.text("GuideWindow"))
                    }
                    RoundedRectangle(cornerRadius: 6)
                        .strokeBorder(Color.accentColor, style: StrokeStyle(lineWidth: 2, dash: [5]))
                        .frame(height: 50)
                        .overlay(Text(L10n.text("GuideSelection")).font(.caption))
                }
                arrow
                symbol("photo.badge.checkmark", L10n.text("GuideEditSave"))
            }
        case .editor:
            window(title: L10n.text("BookSketchScreenshotEditor")) {
                HStack(spacing: 12) {
                    Image(systemName: "cursorarrow")
                    Image(systemName: "crop")
                    Image(systemName: "arrow.up.right")
                    Image(systemName: "textformat")
                    Image(systemName: "eye.slash")
                    Spacer()
                    Text(L10n.text("BookSketchCopySave")).font(.caption)
                }
                .foregroundStyle(.secondary)
                HStack(spacing: 20) {
                    VStack(alignment: .leading, spacing: 10) {
                        Text(L10n.text("BookSketchMakeThisClear")).font(.headline)
                        RoundedRectangle(cornerRadius: 3).fill(.primary).frame(width: 120, height: 18)
                        Text(L10n.text("BookSketchPrivateTextCovered")).font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer()
                    Image(systemName: "arrow.up.left").font(.system(size: 36, weight: .bold)).foregroundStyle(Color.accentColor)
                }
                .padding(14)
                .background(Color.accentColor.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
            }
        case .recording:
            HStack(alignment: .top, spacing: 16) {
                window(title: L10n.text("GuideRecordingTab")) {
                    ZStack(alignment: .bottomTrailing) {
                        RoundedRectangle(cornerRadius: 8).fill(Color.accentColor.opacity(0.12))
                            .frame(height: 80)
                            .overlay(Image(systemName: "display").font(.largeTitle))
                        Image(systemName: "person.fill")
                            .frame(width: 38, height: 38)
                            .background(.background, in: Circle())
                            .overlay(Circle().stroke(Color.accentColor, lineWidth: 2))
                            .padding(8)
                    }
                    HStack {
                        Label(L10n.text("GuideLabelAudio"), systemImage: "waveform")
                        Spacer()
                        Label(L10n.text("GuideLabelStop"), systemImage: "stop.circle")
                    }.font(.caption)
                    timeline(L10n.text("BookSketchKeep"), pieces: 3)
                }
                VStack(spacing: 10) {
                    symbol("text.alignleft", L10n.text("BookSketchScript"))
                    Text(L10n.text("BookSketchNotCaptured")).font(.caption).foregroundStyle(.secondary)
                }.padding(.top, 18)
            }
        case .studio:
            VStack(spacing: 14) {
                HStack(spacing: 16) {
                    VStack(spacing: 10) {
                        symbol("display", L10n.text("GuideScreen"))
                        symbol("person.crop.rectangle", L10n.text("BookSketchCamera"))
                    }
                    arrow
                    window(title: L10n.text("BookSketchStudioPreview")) {
                        HStack {
                            RoundedRectangle(cornerRadius: 6).fill(Color.accentColor.opacity(0.15))
                                .overlay(Image(systemName: "display"))
                            Image(systemName: "person.fill")
                                .frame(width: 42, height: 60)
                                .background(Color.accentColor.opacity(0.12), in: RoundedRectangle(cornerRadius: 6))
                        }.frame(height: 70)
                        Text(L10n.text("BookSketchCaptionsAppearHere")).font(.caption)
                    }
                }
                VStack(spacing: 6) {
                    timeline(L10n.text("BookSketchScenes"), pieces: 3)
                    timeline(L10n.text("BookSketchZooms"), pieces: 2)
                    timeline(L10n.text("BookSketchCaptions"), pieces: 4)
                }
            }
        case .library:
            window(title: L10n.text("BookSketchClipsLibrarySearch")) {
                HStack(alignment: .top, spacing: 16) {
                    VStack(alignment: .leading, spacing: 10) {
                        Label(L10n.text("GuideLabelFavorites"), systemImage: "star")
                        Label(L10n.text("GuideLabelCollections"), systemImage: "folder")
                        Label(L10n.text("GuideLabelTags"), systemImage: "tag")
                    }.font(.caption)
                    Divider()
                    VStack(spacing: 8) {
                        ForEach(0..<2) { _ in
                            HStack(spacing: 8) {
                                ForEach(0..<3) { index in
                                    RoundedRectangle(cornerRadius: 5)
                                        .fill(Color.accentColor.opacity(0.1))
                                        .frame(minWidth: 30, maxWidth: .infinity)
                                        .frame(height: 40)
                                        .overlay(Image(systemName: index == 1 ? "play.rectangle" : "photo"))
                                }
                            }
                        }
                    }
                    Divider()
                    VStack(alignment: .leading, spacing: 10) {
                        Text(L10n.text("BookSketchDetails")).font(.caption.bold())
                        Text(L10n.text("BookSketchTagsNotes")).font(.caption)
                        Label(L10n.text("GuideLabelShare"), systemImage: "square.and.arrow.up").font(.caption)
                    }
                }
            }
        case .agents:
            VStack(spacing: 14) {
                HStack(spacing: 16) {
                    symbol("terminal", L10n.text("BookSketchYourAgent"))
                    arrow
                    symbol("point.3.connected.trianglepath.dotted", "CLI / MCP")
                    arrow
                    symbol("camera", "Tiny Clips")
                }
                Label(L10n.text("BookSketchPairingScopesApprovalAudit"), systemImage: "lock.shield")
                    .font(.caption.weight(.medium))
                    .padding(10)
                    .background(.background, in: Capsule())
            }
        case .help:
            VStack(spacing: 16) {
                HStack(spacing: 18) {
                    symbol("camera", L10n.text("GuideCaptureTab"))
                    arrow
                    symbol("wand.and.stars", L10n.text("BookSketchPolish"))
                    arrow
                    symbol("folder", L10n.text("BookSketchSaveFind"))
                }
                HStack(spacing: 24) {
                    Label(L10n.text("BookSketchSettings"), systemImage: "slider.horizontal.3")
                    Label(L10n.text("GuideLabelPermissions"), systemImage: "lock.shield")
                }.font(.caption).foregroundStyle(.secondary)
            }
        }
    }

    private var arrow: some View {
        Image(systemName: "arrow.right").foregroundStyle(Color.accentColor)
    }

    private func symbol(_ icon: String, _ title: String) -> some View {
        VStack(spacing: 8) {
            Image(systemName: icon)
                .font(.system(size: 24))
                .foregroundStyle(Color.accentColor)
                .frame(width: 48, height: 42)
                .background(.background, in: RoundedRectangle(cornerRadius: 10))
            Text(title).font(.caption.weight(.medium))
        }
    }

    private func window<Content: View>(title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 4) {
                ForEach(0..<3) { _ in Circle().fill(.secondary.opacity(0.4)).frame(width: 6, height: 6) }
                Text(title).font(.caption.weight(.medium)).padding(.leading, 6)
                Spacer(minLength: 0)
            }
            Divider()
            content()
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.background, in: RoundedRectangle(cornerRadius: 10))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(.secondary.opacity(0.2)))
    }

    private func timeline(_ title: String, pieces: Int) -> some View {
        HStack(spacing: 6) {
            Text(title).font(.caption).frame(width: 60, alignment: .leading)
            ForEach(0..<pieces, id: \.self) { _ in
                RoundedRectangle(cornerRadius: 3)
                    .fill(Color.accentColor.opacity(0.3))
                    .frame(height: 12)
                    .frame(maxWidth: .infinity)
            }
        }
    }
}
