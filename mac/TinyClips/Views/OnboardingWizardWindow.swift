import AppKit
import SwiftUI

@MainActor
class OnboardingWizardWindow: NSWindow, NSWindowDelegate {
    private var onComplete: ((Bool) -> Void)?
    private var didComplete = false

    convenience init(
        applyShortcut: @escaping (HotKeyBinding, HotKeyAction) -> String?,
        onComplete: @escaping (Bool) -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 460, height: 390),
            styleMask: [.titled, .closable, .resizable],
            backing: .buffered,
            defer: false
        )

        self.onComplete = onComplete
        self.delegate = self
        self.isReleasedWhenClosed = false
        self.contentMinSize = NSSize(width: 460, height: 390)
        self.title = L10n.format("WelcomeMacTitle", AppChannel.current.displayName)
        self.center()

        let hostingView = NSHostingView(rootView: OnboardingWizardView(
            applyShortcut: applyShortcut,
            onFinish: { [weak self] in
                self?.finish(completed: true)
            },
            onSkip: { [weak self] in
                self?.finish(completed: true)
            }
        ))
        self.contentView = hostingView
    }

    func windowWillClose(_ notification: Notification) {
        guard !didComplete else { return }
        didComplete = true
        let callback = onComplete
        onComplete = nil
        callback?(false)
    }

    private func finish(completed: Bool) {
        guard !didComplete else { return }
        didComplete = true
        let callback = onComplete
        onComplete = nil
        callback?(completed)
        close()
    }
}

private enum OnboardingStep: Int, CaseIterable {
    case welcome
    case screen
    case optional
    case settings
    case shortcuts
#if !APPSTORE
    case updates
#endif
    case complete

    var title: String {
        switch self {
        case .welcome:
            return L10n.text("WelcomeQuickStart")
        case .screen:
            return L10n.text("WelcomeAllowScreen")
        case .optional:
            return L10n.text("WelcomePermissions")
        case .settings:
            return L10n.text("WelcomeSettings")
        case .shortcuts:
            return L10n.text("WelcomeShortcuts")
#if !APPSTORE
        case .updates:
            return L10n.text("WelcomeUpdates")
#endif
        case .complete:
            return L10n.text("WelcomeReady")
        }
    }
}

private struct OnboardingWizardView: View {
    @ObservedObject private var settings = CaptureSettings.shared
    @ObservedObject private var launchAtLogin = LaunchAtLoginManager.shared
    @AppStorage("copyVideoToClipboard") private var copyVideoToClipboard = false
    @AppStorage("copyGifToClipboard") private var copyGifToClipboard = false
    @AppStorage("showTrimmer") private var showTrimmer = true
    @AppStorage("showGifTrimmer") private var showGifTrimmer = true
    @AppStorage("saveImmediatelyVideo") private var saveImmediatelyVideo = true
    @AppStorage("saveImmediatelyGif") private var saveImmediatelyGif = true
#if !APPSTORE
    @ObservedObject private var sparkleController = SparkleController.shared
#endif
    @State private var step: OnboardingStep = .welcome
    @State private var screenGranted = false
    @State private var microphoneGranted = false
    @State private var notificationsGranted = false
    @State private var showSkipConfirmation = false
    @State private var screenshotOutputRejectionCount = 0
    @State private var shortcutError: String?
    @State private var shortcutRevision = 0

    let applyShortcut: (HotKeyBinding, HotKeyAction) -> String?
    let onFinish: () -> Void
    let onSkip: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(step.title)
                .font(.headline)
                .accessibilityAddTraits(.isHeader)

            ScrollView {
                stepContent
                    .frame(maxWidth: .infinity, alignment: .topLeading)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)

            Divider()

            HStack {
                Text(L10n.format("WelcomeStep", step.rawValue + 1, OnboardingStep.allCases.count))
                    .font(.caption)
                    .foregroundStyle(.secondary)

                Spacer()

                if step != .welcome {
                    Button(L10n.text("WelcomeBack")) {
                        previousStep()
                    }
                    .help(L10n.text("WelcomeBackHelp"))
                }

                Button(L10n.text("WelcomeSkip")) {
                    showSkipConfirmation = true
                }
                .keyboardShortcut(.cancelAction)
                .help(L10n.text("WelcomeSkipHelp"))

                Button(primaryButtonTitle) {
                    handlePrimaryAction()
                }
                .keyboardShortcut(.defaultAction)
                .help(isLastStep ? L10n.text("WelcomeFinishHelp") : L10n.text("WelcomeNextHelp"))
            }
        }
        .padding(20)
        .onAppear {
            refreshStatus()
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            refreshStatus()
            shortcutRevision += 1
        }
        .alert(L10n.text("WelcomeConfirmSkip"), isPresented: $showSkipConfirmation) {
            Button(L10n.text("WelcomeCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
                .help(L10n.text("WelcomeStayHelp"))
            Button(L10n.text("WelcomeSkipSetup")) {
                onSkip()
            }
            .help(L10n.text("WelcomeSkipSetupHelp"))
        } message: {
            Text(L10n.text("WelcomeSkipMessage"))
        }
    }

    @ViewBuilder
    private var stepContent: some View {
        switch step {
        case .welcome:
            welcomeContent
        case .screen:
            screenPermissionContent
        case .optional:
            optionalPermissionsContent
        case .settings:
            commonSettingsContent
        case .shortcuts:
            shortcutsContent
        case .complete:
            completionContent
#if !APPSTORE
        case .updates:
            updatesContent
#endif
        }
    }

    private var welcomeContent: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 12) {
                if let appIcon = NSImage(named: "AppIcon") {
                    Image(nsImage: appIcon)
                        .resizable()
                        .frame(width: 56, height: 56)
                        .cornerRadius(12)
                }

                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: "TinyClips")
                        .font(.title3.weight(.semibold))
                    Text(L10n.text("WelcomeMenuCaptures"))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
            }

            VStack(alignment: .leading, spacing: 10) {
                Label(L10n.text("WelcomeScreenRequired"), systemImage: "display")
                Label(L10n.text("WelcomeOptional"), systemImage: "slider.horizontal.3")
                Label(L10n.text("WelcomeStudioIntro"), systemImage: "square.stack.3d.up")
                Label(L10n.text("WelcomeMoment"), systemImage: "sparkles")
            }
            .font(.callout)
            .padding(12)
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))

            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("WelcomeCaptureShortcuts"))
                    .font(.subheadline.weight(.semibold))

                shortcutRow(.screenshot)
                shortcutRow(.recordVideo)
                shortcutRow(.studioRecording)
                shortcutRow(.recordGif)

                Text(L10n.text("WelcomeShortcutSettings"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(12)
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
        }
    }

    private func shortcutRow(_ action: HotKeyAction) -> some View {
        HStack {
            Text(action.displayName)
            Spacer()
            Text(settings.hotKeyBinding(for: action).displayString)
                .font(.system(.callout, design: .monospaced))
                .foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .combine)
    }

    private var screenPermissionContent: some View {
        VStack(alignment: .leading, spacing: 12) {
            permissionRow(title: L10n.text("WelcomeScreen"), isGranted: screenGranted)

            permissionActions {
                Button(L10n.text("WelcomeAllowScreen")) {
                    requestScreenPermission()
                }
                .help(L10n.text("WelcomeAllowScreenHelp"))

                Button(L10n.text("WelcomeRecheck")) {
                    recheckScreenPermission()
                }
                .help(L10n.text("WelcomeRecheckScreenHelp"))

                Button(L10n.text("WelcomeOpenSystem")) {
                    PermissionManager.shared.openScreenRecordingSettings()
                }
                .help(L10n.text("WelcomeOpenScreenHelp"))
            }

            HStack(alignment: .top, spacing: 8) {
                Image(systemName: "info.circle")
                    .foregroundStyle(.secondary)

                Text(L10n.text("WelcomeRestart"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(10)
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 8))
        }
    }

    private var optionalPermissionsContent: some View {
        VStack(alignment: .leading, spacing: 12) {
            permissionRow(title: L10n.text("WelcomeMicrophone"), isGranted: microphoneGranted)

            permissionActions {
                Button(microphoneGranted ? L10n.text("WelcomeRecheck") : L10n.text("WelcomeContinue")) {
                    requestMicrophonePermission()
                }
                .help(microphoneGranted ? L10n.text("WelcomeRecheckMicHelp") : L10n.text("WelcomeContinueHelp"))

                Button(L10n.text("WelcomeOpenMic")) {
                    PermissionManager.shared.openMicrophoneSettings()
                }
                .help(L10n.text("WelcomeOpenMicHelp"))
            }

            Divider()

            permissionRow(title: L10n.text("WelcomeNotifications"), isGranted: notificationsGranted)

            permissionActions {
                Button(notificationsGranted ? L10n.text("WelcomeRecheck") : L10n.text("WelcomeAllowNotifications")) {
                    requestNotificationPermission()
                }
                .help(notificationsGranted ? L10n.text("WelcomeRecheckNotificationsHelp") : L10n.text("WelcomeAllowNotificationsHelp"))

                Button(L10n.text("WelcomeOpenNotifications")) {
                    guard PermissionManager.shared.openNotificationSettings() else {
                        SaveService.shared.showError(L10n.text("WelcomeMacNotificationsOpenError"))
                        return
                    }
                }
                .help(L10n.text("WelcomeOpenNotificationsHelp"))
            }
        }
    }

    private var commonSettingsContent: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("WelcomeChanges"))
                .font(.subheadline)
                .foregroundStyle(.secondary)

            preferenceToggleRow(
                title: L10n.text("WelcomeLogin"),
                description: L10n.text("WelcomeLoginDetail"),
                binding: Binding(get: { launchAtLogin.isEnabled }, set: { launchAtLogin.setEnabled($0) })
            )

            capturePreferenceCard(
                title: L10n.text("WelcomeScreenshots"),
                subtitle: L10n.text("WelcomeScreenshotDetail"),
                symbolName: "camera.viewfinder",
                accentColor: .blue,
                openLabel: L10n.text("WelcomeOpenEditor"),
                openBinding: screenshotOutputBinding(.openEditor),
                saveBinding: screenshotOutputBinding(.saveToDisk),
                copyBinding: screenshotOutputBinding(.copyToClipboard),
                openHelp: L10n.text("WelcomeOpenEditorHelp"),
                saveHelp: L10n.text("WelcomeSaveScreenshotHelp"),
                copyHelp: L10n.text("WelcomeCopyScreenshotHelp"),
                saveLabel: L10n.text("WelcomeSaveFile"),
                requiresSaveWithoutEditor: false
            )

            capturePreferenceCard(
                title: L10n.text("WelcomeVideos"),
                subtitle: L10n.text("WelcomeVideosDetail"),
                symbolName: "video",
                accentColor: .red,
                openLabel: L10n.text("WelcomeOpenTrimmer"),
                openBinding: $showTrimmer,
                saveBinding: $saveImmediatelyVideo,
                copyBinding: $copyVideoToClipboard,
                openHelp: L10n.text("WelcomeOpenVideoHelp"),
                saveHelp: L10n.text("WelcomeSaveVideoHelp"),
                copyHelp: L10n.text("WelcomeCopyVideoHelp")
            )

            capturePreferenceCard(
                title: L10n.text("WelcomeGifs"),
                subtitle: L10n.text("WelcomeGifsDetail"),
                symbolName: "sparkles.rectangle.stack",
                accentColor: .orange,
                openLabel: L10n.text("WelcomeOpenTrimmer"),
                openBinding: $showGifTrimmer,
                saveBinding: $saveImmediatelyGif,
                copyBinding: $copyGifToClipboard,
                openHelp: L10n.text("WelcomeOpenGifHelp"),
                saveHelp: L10n.text("WelcomeSaveGifHelp"),
                copyHelp: L10n.text("WelcomeCopyGifHelp")
            )
        }
    }

    private var shortcutsContent: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("WelcomeShortcutIntro"))
                .font(.subheadline)
                .foregroundStyle(.secondary)

            if let shortcutError {
                Label(shortcutError, systemImage: "exclamationmark.triangle.fill")
                    .foregroundStyle(.red)
                    .accessibilityLabel(L10n.format("WelcomeShortcutError", shortcutError))
            }

            ForEach([HotKeyAction.screenshot, .recordVideo, .studioRecording, .recordGif], id: \.self) { action in
                ShortcutRecorderField(
                    label: action.displayName,
                    iconName: action.iconName,
                    binding: settings.hotKeyBinding(for: action),
                    defaultBinding: HotKeyBinding.defaultBinding(for: action),
                    onBindingRecorded: { binding in
                        shortcutError = applyShortcut(binding, action)
                        shortcutRevision += 1
                    }
                )
            }

            Text(L10n.text("WelcomeStopHint"))
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .id(shortcutRevision)
    }

#if !APPSTORE
    private var updatesContent: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(L10n.text("WelcomeUpdatesDetail"))
                .font(.subheadline)
                .foregroundStyle(.secondary)

            Toggle(L10n.text("WelcomeAutoUpdate"), isOn: Binding(
                get: { sparkleController.automaticallyChecksForUpdates },
                set: { sparkleController.automaticallyChecksForUpdates = $0 }
            ))
            .help(L10n.text("WelcomeAutoUpdateHelp"))

            HStack(alignment: .top, spacing: 8) {
                Image(systemName: "info.circle")
                    .foregroundStyle(.secondary)

                Text(L10n.text("WelcomeAutoUpdateHint"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(10)
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 8))
        }
    }
#endif

    private var completionContent: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 16) {
                Image(systemName: "apple.logo")
                Text(AppChannel.current.displayName)
                    .fontWeight(.semibold)
                Spacer()
                IdleMenuBarIcon()
                    .padding(8)
                    .background(Color.accentColor.opacity(0.2), in: RoundedRectangle(cornerRadius: 6))
                    .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.accentColor, lineWidth: 2))
                Image(systemName: "wifi")
                Text(verbatim: "12:00")
            }
            .padding(12)
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(L10n.format("WelcomeMenuIllustration", AppChannel.current.displayName))

            Label(L10n.format("WelcomeMenuLocation", AppChannel.current.displayName), systemImage: "arrow.up")
                .font(.headline)
            Text(L10n.text("WelcomeMenuHint"))
                .foregroundStyle(.secondary)

            Text(L10n.text("WelcomeAlternative"))
                .font(.subheadline.weight(.semibold))
            shortcutRow(.screenshot)
            shortcutRow(.recordVideo)
            shortcutRow(.studioRecording)
            shortcutRow(.recordGif)
            Text(L10n.text("WelcomeChangeLater"))
                .font(.caption)
                .foregroundStyle(.secondary)
        }
    }

    private var isLastStep: Bool {
        step == OnboardingStep.allCases.last
    }

    private var primaryButtonTitle: String {
        switch step {
        case .welcome:
            return L10n.text("WelcomeGetStarted")
        default:
            return isLastStep ? L10n.text("WelcomeFinish") : L10n.text("WelcomeNext")
        }
    }

    private func handlePrimaryAction() {
        if isLastStep {
            onFinish()
        } else if let next = OnboardingStep(rawValue: step.rawValue + 1) {
            step = next
        }
    }

    private func previousStep() {
        guard let previous = OnboardingStep(rawValue: step.rawValue - 1) else { return }
        step = previous
    }

    private func refreshStatus() {
        launchAtLogin.refresh()
        screenGranted = PermissionManager.shared.hasScreenRecordingPermission()
        microphoneGranted = PermissionManager.shared.microphonePermissionGranted()

        Task {
            notificationsGranted = await PermissionManager.shared.notificationPermissionGranted()
        }
    }

    private func requestScreenPermission() {
        Task {
            let granted = await PermissionManager.shared.checkPermission()
            screenGranted = granted || PermissionManager.shared.hasScreenRecordingPermission()
        }
    }

    private func recheckScreenPermission() {
        screenGranted = PermissionManager.shared.hasScreenRecordingPermission()
    }

    private func requestMicrophonePermission() {
        Task {
            microphoneGranted = await PermissionManager.shared.requestMicrophonePermission()
        }
    }

    private func requestNotificationPermission() {
        Task {
            notificationsGranted = await PermissionManager.shared.requestNotificationPermission()
            let notificationPermission = await PermissionManager.shared.notificationPermissionState()
            if notificationPermission.canRequest {
                SaveService.shared.showError(L10n.text("WelcomeNotificationsRequestError"))
            }
        }
    }

    private func permissionActions<Actions: View>(@ViewBuilder actions: () -> Actions) -> some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 10, content: actions)
            VStack(alignment: .leading, spacing: 10, content: actions)
        }
    }

    private func permissionRow(title: String, isGranted: Bool) -> some View {
        let status = isGranted ? L10n.text("WelcomeAllowed") : L10n.text("WelcomeDenied")
        return HStack(spacing: 8) {
            Image(systemName: isGranted ? "checkmark.circle.fill" : "xmark.circle")
                .foregroundStyle(isGranted ? .green : .secondary)

            Text(title)
                .fontWeight(.medium)

            Spacer()

            Text(status)
                .foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue(status)
    }

    private func capturePreferenceCard(
        title: String,
        subtitle: String,
        symbolName: String,
        accentColor: Color,
        openLabel: String,
        openBinding: Binding<Bool>,
        saveBinding: Binding<Bool>,
        copyBinding: Binding<Bool>,
        openHelp: String,
        saveHelp: String,
        copyHelp: String,
        saveLabel: String = L10n.text("WelcomeSaveImmediately"),
        requiresSaveWithoutEditor: Bool = true
    ) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .top, spacing: 12) {
                Image(systemName: symbolName)
                    .font(.title3)
                    .foregroundStyle(accentColor)
                    .frame(width: 28)
                    .accessibilityHidden(true)

                VStack(alignment: .leading, spacing: 3) {
                    Text(title)
                        .font(.headline)

                    Text(subtitle)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
            }

            preferenceToggleRow(
                title: openLabel,
                description: openHelp,
                binding: openBinding
            )
                .onChange(of: openBinding.wrappedValue) { _, isEnabled in
                    if requiresSaveWithoutEditor && !isEnabled {
                        saveBinding.wrappedValue = true
                    }
                }

            preferenceToggleRow(
                title: saveLabel,
                description: saveHelp,
                binding: saveBinding
            )
                .disabled(requiresSaveWithoutEditor && !openBinding.wrappedValue)

            if requiresSaveWithoutEditor && !openBinding.wrappedValue {
                Text(L10n.text("WelcomeSaveRequired"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .padding(.top, -4)
            }

            preferenceToggleRow(
                title: L10n.text("WelcomeCopyClipboard"),
                description: copyHelp,
                binding: copyBinding
            )

            if !requiresSaveWithoutEditor && screenshotOutputRejectionCount > 0 {
                Text(L10n.text("WelcomeOutputRequired"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(14)
        .background(.quaternary.opacity(0.45), in: RoundedRectangle(cornerRadius: 14))
    }

    private func screenshotOutputBinding(_ output: CaptureSettings.ScreenshotOutput) -> Binding<Bool> {
        settings.screenshotOutputBinding(
            output,
            onRejected: {
                screenshotOutputRejectionCount += 1
                AccessibilityAnnouncementService.shared.announce(
                    L10n.text("WelcomeOutputRequired"),
                    priority: .high
                )
            },
            onChanged: {
                if screenshotOutputRejectionCount != 0 {
                    screenshotOutputRejectionCount = 0
                }
            }
        )
    }

    private func preferenceToggleRow(title: String, description: String, binding: Binding<Bool>) -> some View {
        HStack(alignment: .center, spacing: 10) {
            Toggle("", isOn: binding)
                .labelsHidden()
                .accessibilityLabel(title)
                .toggleStyle(.switch)

            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .font(.callout.weight(.medium))

                Text(description)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Spacer(minLength: 0)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .help(description)
    }
}
