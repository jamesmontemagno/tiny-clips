import SwiftUI

struct CaptureBehaviorSettingsSection: View {
    @ObservedObject var settings: CaptureSettings

    var body: some View {
        SettingsFormSection(L10n.text("NavBehavior"), searchID: "NavBehavior", icon: "camera.viewfinder") {
            Picker(L10n.text("CapDisplay"), selection: $settings.multiMonitorCaptureMode) {
                ForEach(MultiMonitorCaptureMode.allCases, id: \.self) { mode in
                    Text(mode.label).tag(mode)
                }
            }
            .help(L10n.text("CapDisplayHelp"))
            .settingsSearchAnchor("CapDisplay")

            SettingsToggleRow(
                title: L10n.text("CapHints"), searchID: "CapHints",
                description: L10n.text("CapHintsDetail"),
                isOn: $settings.showRegionCaptureInstructions,
                help: L10n.text("CapHintsHelp")
            )

            SettingsToggleRow(
                title: L10n.text("CapConfirm"), searchID: "CapConfirm",
                description: L10n.text("CapConfirmDetail"),
                isOn: $settings.confirmRegionSelection,
                help: L10n.text("CapConfirmHelp")
            )

            SettingsSliderRow(
                title: L10n.text("CapSlow"), searchID: "CapSlow",
                value: Binding(
                    get: { Double(settings.regionSlowPointerPercent) },
                    set: { settings.regionSlowPointerPercent = Int($0.rounded()) }
                ),
                range: Double(CaptureSettings.regionSlowPointerPercentRange.lowerBound)
                    ... Double(CaptureSettings.regionSlowPointerPercentRange.upperBound),
                step: 1,
                valueText: "\(settings.regionSlowPointerPercent)%",
                help: L10n.text("CapSlowHelp")
            )

            SettingsToggleRow(
                title: L10n.text("CapInclude"), searchID: "CapInclude",
                description: L10n.text("CapIncludeDetail"),
                isOn: $settings.includeTinyClipsInCapture,
                help: L10n.text("CapIncludeHelp")
            )

            SettingsToggleRow(
                title: L10n.text("CapWatermark"), searchID: "CapWatermark",
                description: L10n.text("CapWatermarkDetail"),
                isOn: $settings.showBrandingOverlay,
                help: L10n.text("CapWatermarkHelp")
            )
        }
    }
}
