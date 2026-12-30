import SwiftUI

struct VideoSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    let availableMicrophones: [MicrophoneDeviceOption]
    let availableWebcams: [WebcamDeviceOption]
    let selectedTab: Binding<SettingsTab?>

    var body: some View {
        SettingsFormSection(
            L10n.text("VidPrefQuality"),
            searchID: "VidPrefQuality",
            icon: "4k.tv",
            footer: L10n.text("VidPrefQualityFooter")
        ) {
            Picker(L10n.text("VidPrefFrameRate"), selection: $settings.videoFrameRate) {
                Text(L10n.format("VidPrefFps", 24)).tag(24)
                Text(L10n.format("VidPrefFps", 30)).tag(30)
                Text(L10n.format("VidPrefFps", 60)).tag(60)
            }
            .help(L10n.text("VidPrefFrameRateHelp"))
            .settingsSearchAnchor("VidPrefFrameRate")

            Picker(L10n.text("VidPrefCodec"), selection: $settings.videoCodec) {
                ForEach(VideoCodec.allCases, id: \.self) { codec in
                    Text(codec.label).tag(codec)
                }
            }
            .help(L10n.text("VidPrefCodecHelp"))
            .settingsSearchAnchor("VidPrefCodec")
        }

        SettingsFormSection(L10n.text("VidPrefAudio"), searchID: "VidPrefAudio", icon: "waveform") {
            SettingsToggleRow(
                title: L10n.text("VidPrefOutputAudio"),
                searchID: "VidPrefOutputAudio",
                description: L10n.text("VidPrefOutputAudioDetail"),
                isOn: $settings.recordAudio,
                help: L10n.text("VidPrefOutputAudioHelp")
            )

            SettingsToggleRow(
                title: L10n.text("VidPrefRecordMic"),
                searchID: "VidPrefRecordMic",
                isOn: $settings.recordMicrophone,
                help: L10n.text("VidPrefRecordMicHelp")
            )

            Picker(L10n.text("VidPrefMicInput"), selection: $settings.selectedMicrophoneID) {
                Text(L10n.text("VidPrefSystemDefault")).tag("")
                ForEach(availableMicrophones) { device in
                    Text(device.name).tag(device.id)
                }
            }
            .help(L10n.text("VidPrefMicInputHelp"))
            .settingsSearchAnchor("VidPrefMicInput")

            SettingsToggleRow(
                title: L10n.text("VidPrefMicLimiter"),
                searchID: "VidPrefMicLimiter",
                description: L10n.text("VidPrefMicLimiterDetail"),
                isOn: $settings.microphoneLimiterEnabled,
                help: L10n.text("VidPrefMicLimiterHelp")
            )

            SettingsToggleRow(
                title: L10n.text("VidPrefNoise"),
                searchID: "VidPrefNoise",
                description: L10n.text("VidPrefNoiseDetail"),
                isOn: $settings.windNoiseRemovalEnabled,
                help: L10n.text("VidPrefNoiseHelp"),
                accessibilityHint: L10n.text("VidPrefNoiseHint")
            )
        }

        SettingsFormSection(L10n.text("VidPrefWebcam"), searchID: "VidPrefWebcam", icon: "camera") {
            SettingsToggleRow(
                title: L10n.text("VidPrefEnableWebcam"),
                searchID: "VidPrefEnableWebcam",
                isOn: $settings.webcamEnabled,
                help: L10n.text("VidPrefEnableWebcamHelp")
            )
            .onChange(of: settings.webcamEnabled) { _, isEnabled in
                if isEnabled {
                    settings.recordMicrophone = true
                }
            }

            Picker(L10n.text("VidPrefCamera"), selection: $settings.selectedWebcamID) {
                Text(L10n.text("VidPrefSystemDefault")).tag("")
                ForEach(availableWebcams) { device in
                    Text(device.name).tag(device.id)
                }
            }
            .help(L10n.text("VidPrefCameraHelp"))
            .accessibilityLabel(L10n.text("VidPrefCameraLabel"))
            .settingsSearchAnchor("VidPrefCamera")

            Picker(L10n.text("VidPrefShape"), selection: $settings.webcamShape) {
                Text(L10n.text("VidPrefCircle")).tag("circle")
                Text(L10n.text("VidPrefRounded")).tag("rounded")
                Text(L10n.text("VidPrefRectangle")).tag("rectangle")
            }
            .help(L10n.text("VidPrefShapeHelp"))
            .accessibilityLabel(L10n.text("VidPrefShapeLabel"))
            .settingsSearchAnchor("VidPrefShape")

            Picker(L10n.text("VidPrefCorner"), selection: $settings.webcamCorner) {
                Text(L10n.text("VidPrefTopLeft")).tag("topLeft")
                Text(L10n.text("VidPrefTopRight")).tag("topRight")
                Text(L10n.text("VidPrefBottomLeft")).tag("bottomLeft")
                Text(L10n.text("VidPrefBottomRight")).tag("bottomRight")
            }
            .help(L10n.text("VidPrefCornerHelp"))
            .accessibilityLabel(L10n.text("VidPrefCornerLabel"))
            .settingsSearchAnchor("VidPrefCorner")

            Picker(L10n.text("VidPrefSize"), selection: $settings.webcamSize) {
                Text(L10n.text("VidPrefSmall")).tag("small")
                Text(L10n.text("VidPrefMedium")).tag("medium")
                Text(L10n.text("VidPrefLarge")).tag("large")
            }
            .help(L10n.text("VidPrefSizeHelp"))
            .accessibilityLabel(L10n.text("VidPrefSizeLabel"))
            .settingsSearchAnchor("VidPrefSize")
        }

        SettingsFormSection(L10n.text("VidPrefBefore"), searchID: "VidPrefBefore", icon: "timer") {
            SettingsToggleRow(
                title: L10n.text("VidPrefPickerBefore"),
                searchID: "VidPrefPickerBefore",
                isOn: $settings.showVideoCapturePicker,
                help: L10n.text("VidPrefPickerBeforeHelp")
            )
            .onChange(of: settings.showVideoCapturePicker) { _, isEnabled in
                if !isEnabled {
                    settings.showVideoCapturePickerAfterCapture = false
                }
            }

            SettingsToggleRow(
                title: L10n.text("VidPrefCountdown"),
                searchID: "VidPrefCountdown",
                isOn: $settings.videoCountdownEnabled,
                help: L10n.text("VidPrefCountdownHelp")
            )
            if settings.videoCountdownEnabled {
                SettingsSliderRow(
                    title: L10n.text("VidPrefCountdownDuration"),
                    searchID: "VidPrefCountdownDuration",
                    value: $settings.videoCountdownDuration.doubleValue,
                    range: 1...10,
                    step: 1,
                    valueText: L10n.format("VidPrefSeconds", settings.videoCountdownDuration),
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
                isOn: $settings.showMouseClickVisualsInVideo,
                help: L10n.text("VidPrefClicksHelp"),
                accessibilityHint: L10n.text("VidPrefClicksHint")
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
                isOn: $settings.showVideoCapturePickerAfterCapture,
                help: L10n.text("VidPrefPickerAfterHelp"),
                disabled: !settings.showVideoCapturePicker
            )

            SettingsToggleRow(
                title: L10n.text("VidPrefTrimmer"),
                searchID: "VidPrefTrimmer",
                isOn: $settings.showTrimmer,
                help: L10n.text("VidPrefTrimmerHelp")
            )
            .onChange(of: settings.showTrimmer) { _, isEnabled in
                if !isEnabled {
                    settings.saveImmediatelyVideo = true
                }
            }

            SettingsToggleRow(
                title: L10n.text("VidPrefSave"),
                searchID: "VidPrefSave",
                isOn: $settings.saveImmediatelyVideo,
                help: L10n.text("VidPrefSaveHelp"),
                disabled: !settings.showTrimmer
            )
            SettingsToggleRow(
                title: L10n.text("VidPrefCopy"),
                searchID: "VidPrefCopy",
                isOn: $settings.copyVideoToClipboard,
                help: L10n.text("VidPrefCopyVideoHelp")
            )
        }

        SettingsAdvancedSection(startsExpanded: settings.audioOffsetMs != 0) {
            LabeledContent {
                HStack(spacing: 8) {
                    Text(settings.audioOffsetMs > 0
                         ? L10n.format("VidPrefOffsetPositive", settings.audioOffsetMs)
                         : L10n.format("VidPrefOffsetValue", settings.audioOffsetMs))
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)

                    Stepper(
                        L10n.text("VidPrefOffset"),
                        value: $settings.audioOffsetMs,
                        in: CaptureSettings.audioOffsetRangeMs,
                        step: 10
                    )
                    .labelsHidden()
                    .accessibilityLabel(L10n.text("VidPrefOffset"))
                    .accessibilityValue(L10n.format("VidPrefOffsetAccessibility", settings.audioOffsetMs))
                    .help(L10n.text("VidPrefOffsetHelp"))

                    Button(L10n.text("VidPrefReset")) {
                        settings.audioOffsetMs = 0
                    }
                    .disabled(settings.audioOffsetMs == 0)
                    .accessibilityLabel(L10n.text("VidPrefResetLabel"))
                    .help(L10n.text("VidPrefResetHelp"))
                }
            } label: {
                Text(L10n.text("VidPrefOffset"))
                Text(L10n.text("VidPrefOffsetDetail"))
            }
            .settingsSearchAnchor("VidPrefOffset")
        }
    }
}
