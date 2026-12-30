import SwiftUI

struct ScreenshotSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    @State private var screenshotOutputRejectionCount = 0

    var body: some View {
        SettingsFormSection(L10n.text("ShotPrefFormat"), searchID: "ShotPrefFormat", icon: "photo") {
            Picker(L10n.text("ShotPrefDefaultFormat"), selection: $settings.screenshotFormat) {
                ForEach(ImageFormat.allCases, id: \.rawValue) { format in
                    Text(format.label).tag(format.rawValue)
                }
            }
            .help(L10n.text("ShotPrefDefaultFormatHelp"))
            .settingsSearchAnchor("ShotPrefDefaultFormat")

            if settings.imageFormat == .jpeg || settings.imageFormat == .webp {
                SettingsSliderRow(
                    title: L10n.format("ShotPrefQuality", settings.imageFormat.label),
                    searchID: "ShotPrefQuality",
                    value: $settings.jpegQuality,
                    range: 0.1...1.0,
                    step: 0.05,
                    valueText: settings.jpegQuality.formatted(.percent.precision(.fractionLength(0))),
                    help: L10n.text("ShotPrefQualityHelp")
                )
            }

            Picker(L10n.text("ShotPrefDefaultScale"), selection: $settings.screenshotScale) {
                ForEach([100, 75, 50, 25], id: \.self) { scale in
                    Text((Double(scale) / 100).formatted(.percent)).tag(scale)
                }
            }
            .help(L10n.text("ShotPrefDefaultScaleHelp"))
            .settingsSearchAnchor("ShotPrefDefaultScale")
        }

        SettingsFormSection(L10n.text("ShotPrefBefore"), searchID: "ShotPrefBefore", icon: "camera.aperture") {
            SettingsToggleRow(
                title: L10n.text("ShotPrefPickerBefore"),
                searchID: "ShotPrefPickerBefore",
                isOn: $settings.showScreenshotCapturePicker,
                help: L10n.text("ShotPrefPickerBeforeHelp")
            )
            .onChange(of: settings.showScreenshotCapturePicker) { _, isEnabled in
                if !isEnabled {
                    settings.showScreenshotCapturePickerAfterCapture = false
                }
            }

            SettingsToggleRow(
                title: L10n.text("ShotPrefCountdown"),
                searchID: "ShotPrefCountdown",
                isOn: $settings.screenshotCountdownEnabled,
                help: L10n.text("ShotPrefCountdownHelp")
            )
            SettingsToggleRow(
                title: L10n.text("ShotPrefFreeze"),
                searchID: "ShotPrefFreeze",
                isOn: $settings.screenshotFreezeBeforeSelecting,
                help: L10n.text("ShotPrefFreezeHelp")
            )
            if settings.screenshotCountdownEnabled {
                SettingsSliderRow(
                    title: L10n.text("ShotPrefCountdownDuration"),
                    searchID: "ShotPrefCountdownDuration",
                    value: $settings.screenshotCountdownDuration.doubleValue,
                    range: 1...10,
                    step: 1,
                    valueText: L10n.format("ShotPrefSeconds", settings.screenshotCountdownDuration),
                    help: L10n.text("ShotPrefCountdownDurationHelp")
                )
            }
        }

        SettingsFormSection(
            L10n.text("ShotPrefAfter"),
            searchID: "ShotPrefAfter",
            icon: "arrow.right.square",
            footer: screenshotOutputRejectionCount > 0 ? L10n.text("WelcomeOutputRequired") : nil
        ) {
            SettingsToggleRow(
                title: L10n.text("ShotPrefPickerAfter"),
                searchID: "ShotPrefPickerAfter",
                isOn: $settings.showScreenshotCapturePickerAfterCapture,
                help: L10n.text("ShotPrefPickerAfterHelp"),
                disabled: !settings.showScreenshotCapturePicker
            )

            SettingsToggleRow(
                title: L10n.text("ShotPrefOpenEditor"),
                searchID: "ShotPrefOpenEditor",
                isOn: screenshotOutputBinding(.openEditor),
                help: L10n.text("ShotPrefOpenEditorHelp"),
                accessibilityHint: L10n.text("ShotPrefOpenEditorHint")
            )

            SettingsToggleRow(
                title: L10n.text("ShotPrefSave"),
                searchID: "ShotPrefSave",
                isOn: screenshotOutputBinding(.saveToDisk),
                help: L10n.text("ShotPrefSaveHelp"),
                accessibilityHint: L10n.text("ShotPrefSaveHint")
            )

            Picker(L10n.text("ShotPrefDefaultTool"), selection: Binding(
                get: { settings.screenshotEditorDefaultEditTool.defaultToolChoice },
                set: { settings.screenshotEditorDefaultEditTool = $0 }
            )) {
                ForEach(EditTool.defaultToolChoices, id: \.self) { tool in
                    Text(tool.defaultToolLabel).tag(tool)
                }
            }
            .help(L10n.text("ShotPrefDefaultToolHelp"))
            .settingsSearchAnchor("ShotPrefDefaultTool")

            SettingsToggleRow(
                title: L10n.text("ShotPrefCopy"),
                searchID: "ShotPrefCopy",
                isOn: screenshotOutputBinding(.copyToClipboard),
                help: L10n.text("ShotPrefCopyHelp"),
                accessibilityHint: L10n.text("ShotPrefCopyHint")
            )
        }

        SettingsFormSection(
            L10n.text("ShotPrefPreview"),
            searchID: "ShotPrefPreview",
            icon: "photo.on.rectangle",
            footer: L10n.text("ShotPrefPreviewFooter")
        ) {
            Picker(L10n.text("ShotPrefShowPreview"), selection: $settings.screenshotPreviewMode) {
                Text(L10n.text("ShotPrefWhenNoEditor")).tag(ScreenshotPreviewMode.whenNoEditor)
                Text(L10n.text("ShotPrefAlways")).tag(ScreenshotPreviewMode.always)
                Text(L10n.text("ShotPrefNever")).tag(ScreenshotPreviewMode.never)
            }
            .settingsSearchAnchor("ShotPrefShowPreview")
            .onChange(of: settings.screenshotPreviewMode) { _, mode in
                if mode == .never { ScreenshotPreviewStack.shared.dismissAll() }
            }
            if settings.screenshotPreviewMode != .never {
                SettingsSliderRow(
                    title: L10n.text("ShotPrefDismiss"),
                    searchID: "ShotPrefDismiss",
                    value: $settings.screenshotPreviewTimeout.doubleValue,
                    range: 5...60,
                    step: 1,
                    valueText: L10n.format("ShotPrefSeconds", settings.screenshotPreviewTimeout),
                    help: L10n.text("ShotPrefDismissHelp")
                )
            }
        }

        SettingsFormSection(L10n.text("ShotPrefStyles"), searchID: "ShotPrefStyles", icon: "paintpalette") {
            SettingsActionRow(
                title: L10n.text("ShotPrefScreenshotStyles"),
                searchID: "ShotPrefScreenshotStyles",
                description: L10n.text("ShotPrefScreenshotStylesDetail")
            ) {
                Button(L10n.text("ShotPrefManageStyles")) { SettingsWindowManager.shared.selectedTab = .styles }
                    .accessibilityLabel(L10n.text("ShotPrefManageStylesLabel"))
            }
        }

        SettingsAdvancedSection(startsExpanded: settings.excludeClickLightFromScreenshots) {
            SettingsToggleRow(
                title: L10n.text("ShotPrefExcludeClickLight"),
                searchID: "ShotPrefExcludeClickLight",
                description: L10n.text("ShotPrefExcludeClickLightDetail"),
                isOn: $settings.excludeClickLightFromScreenshots,
                help: L10n.text("ShotPrefExcludeClickLightHelp"),
                accessibilityHint: L10n.text("ShotPrefExcludeClickLightHint")
            )
        }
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
}
