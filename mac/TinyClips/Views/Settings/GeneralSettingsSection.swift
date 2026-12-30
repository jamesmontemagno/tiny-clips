import AppKit
import SwiftUI

struct GeneralSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    @ObservedObject var launchAtLogin: LaunchAtLoginManager
    let resetAllSettings: () -> Void
    let showInDockBinding: Binding<Bool>
    @State private var notificationPermission: NotificationPermissionState?
    @State private var isRequestingNotifications = false
    @AppStorage(L10n.preferenceKey) private var language = ""

    var body: some View {
        SettingsFormSection(L10n.text("GeneralStartup"), searchID: "GeneralStartup", icon: "power") {
            SettingsToggleRow(
                title: L10n.text("GeneralLogin"),
                searchID: "GeneralLogin",
                isOn: Binding(
                    get: { launchAtLogin.isEnabled },
                    set: { launchAtLogin.setEnabled($0) }
                )
            )
        }

        SettingsFormSection(L10n.text("GeneralBehavior"), searchID: "GeneralBehavior", icon: "macwindow") {
            Picker(selection: Binding(get: { L10n.validated(language) }, set: { language = $0 })) {
                Text(L10n.text("GeneralSystem")).tag("")
                ForEach(L10n.languages, id: \.self) { tag in
                    Text(verbatim: L10n.name(tag)).tag(tag)
                }
            } label: {
                Text(L10n.text("GeneralLanguage"))
                if L10n.validated(language) != L10n.launchPreference {
                    Text(L10n.text("GeneralRestart")).settingsDescription()
                }
            }
            .settingsSearchAnchor("GeneralLanguage")
            .onChange(of: language) { _, value in
                if L10n.validated(value) != L10n.launchPreference {
                    AccessibilityAnnouncementService.shared.announce(L10n.text("GeneralRestart"), priority: .medium)
                }
            }
            SettingsToggleRow(
                title: L10n.text("GeneralDock"),
                searchID: "GeneralDock",
                description: L10n.text("GeneralDockDetail"),
                isOn: showInDockBinding,
                help: L10n.text("GeneralDockHelp")
            )
            Stepper(value: $settings.recentCapturesLimit, in: 5...30) {
                Text(L10n.format("GeneralRecentCount", settings.recentCapturesLimit))
            }
            .accessibilityLabel(L10n.text("GeneralRecent"))
            .accessibilityValue("\(settings.recentCapturesLimit)")
            .help(L10n.text("GeneralRecentHelp"))
            .settingsSearchAnchor("GeneralRecent")
            SettingsToggleRow(
                title: L10n.text("GeneralEscape"),
                searchID: "GeneralEscape",
                description: L10n.text("GeneralEscapeDetail"),
                isOn: $settings.confirmEditorEscape,
                help: L10n.text("GeneralEscapeHelp")
            )
        }

        SettingsFormSection(
            L10n.text("GeneralNotifications"),
            searchID: "GeneralNotifications",
            icon: "bell",
            footer: L10n.text("GeneralNotificationFooter")
        ) {
            SettingsActionRow(
                title: L10n.text("GeneralSystemNotifications"),
                searchID: "GeneralSystemNotifications",
                description: notificationPermission?.summary ?? L10n.text("GeneralChecking")
            ) {
                if let notificationPermission {
                    if notificationPermission.canRequest {
                        Button(L10n.text("GeneralEnable")) {
                            isRequestingNotifications = true
                            Task {
                                defer { isRequestingNotifications = false }
                                _ = await PermissionManager.shared.requestNotificationPermission()
                                await refreshNotificationPermission()
                                if self.notificationPermission?.canRequest == true {
                                    SaveService.shared.showError(L10n.text("GeneralPermissionError"))
                                }
                            }
                        }
                        .disabled(isRequestingNotifications)
                        .accessibilityLabel(L10n.text("GeneralEnableNotifications"))
                        .accessibilityHint(L10n.text("GeneralEnableHint"))
                    } else {
                        Button(L10n.text("GeneralOpenSettings")) {
                            guard PermissionManager.shared.openNotificationSettings() else {
                                SaveService.shared.showError(L10n.text("GeneralOpenError"))
                                return
                            }
                        }
                        .accessibilityLabel(L10n.text("GeneralOpenNotifications"))
                        .accessibilityHint(L10n.text("GeneralOpenHint"))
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

        SettingsFormSection(L10n.text("GeneralMaintenance"), searchID: "GeneralMaintenance", icon: "wrench.and.screwdriver") {
            SettingsActionRow(title: L10n.text("GeneralResetAll"), searchID: "GeneralResetAll", description: L10n.text("GeneralResetDetail")) {
                Button(L10n.text("GeneralResetButton")) {
                    resetAllSettings()
                }
                .accessibilityLabel(L10n.text("GeneralResetDefaults"))
            }
        }
    }

    private func refreshNotificationPermission() async {
        notificationPermission = await PermissionManager.shared.notificationPermissionState()
    }
}
