import AppKit
import SwiftUI

struct GeneralSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    @ObservedObject var launchAtLogin: LaunchAtLoginManager
    let resetAllSettings: () -> Void
    let showInDockBinding: Binding<Bool>
    @State private var notificationPermission: NotificationPermissionState?
    @State private var isRequestingNotifications = false

    var body: some View {
        SettingsFormSection("Startup", icon: "power") {
            SettingsToggleRow(
                title: "Launch at login",
                isOn: Binding(
                    get: { launchAtLogin.isEnabled },
                    set: { launchAtLogin.setEnabled($0) }
                )
            )
        }

        SettingsFormSection("App Behavior", icon: "macwindow") {
            SettingsToggleRow(
                title: "Show TinyClips in Dock",
                description: "Also adds TinyClips to the ⌘⇥ app switcher.",
                isOn: showInDockBinding,
                help: "When enabled, TinyClips appears in Command-Tab and can participate in normal app/window switching."
            )
            Stepper(value: $settings.recentCapturesLimit, in: 5...30) {
                Text("Recent captures to show (\(settings.recentCapturesLimit))")
            }
            .accessibilityLabel("Recent captures to show")
            .accessibilityValue("\(settings.recentCapturesLimit)")
            .help("Choose how many saved captures and Studio drafts appear in the menu bar’s Recent Captures popover.")
            .settingsSearchAnchor("Recent captures to show")
            SettingsToggleRow(
                title: "Confirm before closing editors with Esc",
                description: "Ask before Esc closes an editor with unsaved work.",
                isOn: $settings.confirmEditorEscape,
                help: "Ask before Esc closes the screenshot editor, video trimmer, or GIF trimmer. Turn off to close them right away, discarding unsaved edits. An unsaved video recording always asks before it is discarded."
            )
        }

        SettingsFormSection(
            "Notifications",
            icon: "bell",
            footer: "System permission allows notifications for saved captures and background tasks, including Studio captions. macOS controls how they are delivered."
        ) {
            SettingsActionRow(
                title: "System notifications",
                description: notificationPermission?.summary ?? "Checking…"
            ) {
                if let notificationPermission {
                    if notificationPermission.canRequest {
                        Button("Enable…") {
                            isRequestingNotifications = true
                            Task {
                                defer { isRequestingNotifications = false }
                                _ = await PermissionManager.shared.requestNotificationPermission()
                                await refreshNotificationPermission()
                                if self.notificationPermission?.canRequest == true {
                                    SaveService.shared.showError("Could not request notification permission. Please try again or enable TinyClips notifications in macOS System Settings.")
                                }
                            }
                        }
                        .disabled(isRequestingNotifications)
                        .accessibilityLabel("Enable notifications")
                        .accessibilityHint("Requests macOS permission for TinyClips notifications.")
                    } else {
                        Button("Open Settings…") {
                            guard PermissionManager.shared.openNotificationSettings() else {
                                SaveService.shared.showError("Could not open macOS Notification Settings.")
                                return
                            }
                        }
                        .accessibilityLabel("Open notification settings")
                        .accessibilityHint("Opens macOS notification settings to manage TinyClips alerts.")
                    }
                }
            }
        }
        .task {
            await refreshNotificationPermission()
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            Task { await refreshNotificationPermission() }
        }

        SettingsFormSection("Maintenance", icon: "wrench.and.screwdriver") {
            SettingsActionRow(title: "Reset all settings", description: "Return every setting to its default.") {
                Button("Reset…") {
                    resetAllSettings()
                }
                .accessibilityLabel("Reset all settings to defaults")
            }
        }
    }

    private func refreshNotificationPermission() async {
        notificationPermission = await PermissionManager.shared.notificationPermissionState()
    }
}

struct BrandingSettingsSection: View {
    @ObservedObject var settings: CaptureSettings

    var body: some View {
        SettingsFormSection("Branding", icon: "flag") {
            SettingsToggleRow(
                title: "Show 'Captured on Tiny Clips' overlay",
                description: "Adds a small watermark to the bottom-right corner of screenshots, recordings, and GIFs.",
                isOn: $settings.showBrandingOverlay,
                help: "Adds a 'Captured on Tiny Clips' watermark to the bottom-right corner of screenshots, recordings, and GIFs."
            )
        }
    }
}
