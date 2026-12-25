import SwiftUI

struct CaptureBehaviorSettingsSection: View {
    @ObservedObject var settings: CaptureSettings

    var body: some View {
        SettingsFormSection("Capture Behavior", icon: "camera.viewfinder") {
            Picker("When capturing a display", selection: $settings.multiMonitorCaptureMode) {
                ForEach(MultiMonitorCaptureMode.allCases, id: \.self) { mode in
                    Text(mode.label).tag(mode)
                }
            }
            .help("Choose whether TinyClips asks for a display or captures one automatically when multiple monitors are connected.")
            .settingsSearchAnchor("When capturing a display")

            SettingsToggleRow(
                title: "Show region capture instructions",
                description: "Show keyboard hints, coordinates, and dimensions while selecting a region.",
                isOn: $settings.showRegionCaptureInstructions,
                help: "Turn off to hide instruction and coordinate labels. The crosshair, selection border, and magnifier remain visible."
            )

            SettingsToggleRow(
                title: "Confirm region selection",
                description: "Review the selected region and press Return to capture it.",
                isOn: $settings.confirmRegionSelection,
                help: "When off, finishing a selection with Space, a click, a drag, or snapping captures it immediately."
            )

            SettingsToggleRow(
                title: "Include TinyClips in captures",
                description: "For demos and development. TinyClips windows can appear in captures and in window selection.",
                isOn: $settings.includeTinyClipsInCapture,
                help: "For developer/demo use. When enabled, TinyClips windows can appear in screenshots, recordings, and window selection."
            )

            SettingsToggleRow(
                title: "Show watermark",
                description: "Adds 'Captured on Tiny Clips' to the bottom-right corner of screenshots, recordings, and GIFs.",
                isOn: $settings.showBrandingOverlay,
                help: "Adds a 'Captured on Tiny Clips' watermark to the bottom-right corner of screenshots, recordings, and GIFs."
            )
        }
    }
}
