import SwiftUI

struct GifSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    let selectedTab: Binding<SettingsTab?>
    let gifMouseClickToggleBinding: Binding<Bool>

    var body: some View {
        SettingsFormSection(L10n.text("VidPrefGifQuality"), searchID: "VidPrefGifQuality", icon: "photo.on.rectangle.angled") {
            SettingsSliderRow(
                title: L10n.text("VidPrefFrameRate"),
                searchID: "VidPrefFrameRate",
                value: $settings.gifFrameRate,
                range: 5...30,
                step: 1,
                valueText: L10n.format("VidPrefFps", Int(settings.gifFrameRate)),
                help: L10n.text("VidPrefGifFrameRateHelp")
            )
            SettingsSliderRow(
                title: L10n.text("VidPrefMaxWidth"),
                searchID: "VidPrefMaxWidth",
                value: Binding(
                    get: { Double(settings.gifMaxWidth) },
                    set: { settings.gifMaxWidth = Int($0) }
                ),
                range: 320...1920,
                step: 40,
                valueText: L10n.format("VidPrefPixels", settings.gifMaxWidth),
                help: L10n.text("VidPrefMaxWidthHelp")
            )
        }

        SettingsFormSection(L10n.text("VidPrefBefore"), searchID: "VidPrefBefore", icon: "timer") {
            SettingsToggleRow(
                title: L10n.text("VidPrefPickerBefore"),
                searchID: "VidPrefPickerBefore",
                isOn: $settings.showGifCapturePicker,
                help: L10n.text("VidPrefGifPickerHelp")
            )
            .onChange(of: settings.showGifCapturePicker) { _, isEnabled in
                if !isEnabled {
                    settings.showGifCapturePickerAfterCapture = false
                }
            }

            SettingsToggleRow(
                title: L10n.text("VidPrefCountdown"),
                searchID: "VidPrefCountdown",
                isOn: $settings.gifCountdownEnabled,
                help: L10n.text("VidPrefCountdownHelp")
            )
            if settings.gifCountdownEnabled {
                SettingsSliderRow(
                    title: L10n.text("VidPrefCountdownDuration"),
                    searchID: "VidPrefCountdownDuration",
                    value: $settings.gifCountdownDuration.doubleValue,
                    range: 1...10,
                    step: 1,
                    valueText: L10n.format("VidPrefSeconds", settings.gifCountdownDuration),
                    help: L10n.text("VidPrefCountdownDurationHelp")
                )
            }
        }

        SettingsFormSection(L10n.text("VidPrefDuring"), searchID: "VidPrefDuring", icon: "record.circle") {
            SettingsToggleRow(
                title: L10n.text("VidPrefRegion"),
                searchID: "VidPrefRegion",
                isOn: $settings.showRegionIndicator,
                help: L10n.text("VidPrefRegionHelp")
            )
            SettingsToggleRow(
                title: L10n.text("VidPrefAwake"),
                searchID: "VidPrefAwake",
                isOn: $settings.preventDisplaySleepWhileRecording,
                help: L10n.text("VidPrefAwakeHelp"),
                accessibilityHint: L10n.text("VidPrefAwakeHint")
            )
            SettingsToggleRow(
                title: L10n.text("VidPrefClicks"),
                searchID: "VidPrefClicks",
                description: settings.gifMouseClicksUseVideoSettings
                    ? L10n.text("VidPrefGifClicksDetail")
                    : nil,
                isOn: gifMouseClickToggleBinding,
                help: settings.gifMouseClicksUseVideoSettings
                    ? L10n.text("VidPrefGifFollowHelp")
                    : L10n.text("VidPrefGifClicksHelp"),
                accessibilityHint: settings.gifMouseClicksUseVideoSettings
                    ? L10n.text("VidPrefGifFollowHint")
                    : L10n.text("VidPrefGifClicksHint")
            )

            SettingsActionRow(title: L10n.text("VidPrefClickEffect"), searchID: "VidPrefClickEffect") {
                Button(L10n.text("VidPrefCustomize")) {
                    selectedTab.wrappedValue = .mouseClicks
                }
                .accessibilityLabel(L10n.text("VidPrefCustomizeLabel"))
            }
        }

        SettingsFormSection(L10n.text("VidPrefAfter"), searchID: "VidPrefAfter", icon: "arrow.right.square") {
            SettingsToggleRow(
                title: L10n.text("VidPrefPickerAfter"),
                searchID: "VidPrefPickerAfter",
                isOn: $settings.showGifCapturePickerAfterCapture,
                help: L10n.text("VidPrefPickerAfterHelp"),
                disabled: !settings.showGifCapturePicker
            )

            SettingsToggleRow(
                title: L10n.text("VidPrefTrimmer"),
                searchID: "VidPrefTrimmer",
                isOn: $settings.showGifTrimmer,
                help: L10n.text("VidPrefTrimmerHelp")
            )
            .onChange(of: settings.showGifTrimmer) { _, isEnabled in
                if !isEnabled {
                    settings.saveImmediatelyGif = true
                }
            }

            SettingsToggleRow(
                title: L10n.text("VidPrefSave"),
                searchID: "VidPrefSave",
                isOn: $settings.saveImmediatelyGif,
                help: L10n.text("VidPrefSaveHelp"),
                disabled: !settings.showGifTrimmer
            )
            SettingsToggleRow(
                title: L10n.text("VidPrefCopy"),
                searchID: "VidPrefCopy",
                isOn: $settings.copyGifToClipboard,
                help: L10n.text("VidPrefCopyGifHelp")
            )
        }
    }
}
