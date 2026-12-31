import SwiftUI

struct AboutSettingsSection: View {
    @AppStorage(DiagnosticReporting.preferenceKey) private var sendDiagnosticReports = true
    @ObservedObject var sparkleController: SparkleController
    let reportIssueURL: URL
    let onFileBug: () -> Void
    let appVersion: String
    let appBuild: String

    private var applicationsFolderURL: URL {
        FileManager.default.urls(for: .applicationDirectory, in: .localDomainMask).first
            ?? URL(fileURLWithPath: "/Applications", isDirectory: true)
    }

    private var isInstalledInApplicationsFolder: Bool {
        let bundleURL = Bundle.main.bundleURL.resolvingSymlinksInPath().standardizedFileURL
        let applicationDirectories = [
            FileManager.default.urls(for: .applicationDirectory, in: .localDomainMask).first,
            FileManager.default.urls(for: .applicationDirectory, in: .userDomainMask).first
        ]
            .compactMap { $0?.resolvingSymlinksInPath().standardizedFileURL }

        return applicationDirectories.contains { applicationDirectory in
            bundleURL.path == applicationDirectory.path ||
            bundleURL.path.hasPrefix(applicationDirectory.path + "/")
        }
    }

    private var latestReleaseURL: URL {
        if channel.isNightly {
            return URL(string: "https://github.com/jamesmontemagno/tiny-clips/releases/tag/mac-nightly")!
        }
        return URL(string: "https://github.com/jamesmontemagno/tiny-clips/releases?q=-mac&expanded=true")!
    }

    private var channel: AppChannel { .current }

    var body: some View {
        SettingsFormSection(searchID: "ExtraPrefAbout") {
            HStack {
                Spacer()
                VStack(spacing: 8) {
                    if let appIcon = NSImage(named: "AppIcon") {
                        Image(nsImage: appIcon)
                            .resizable()
                            .frame(width: 64, height: 64)
                            .cornerRadius(14)
                    }
                    Text(channel.isNightly ? channel.displayName : "TinyClips")
                        .font(.headline)
                    Text(L10n.format("ExtraPrefVersion", appVersion, appBuild))
                        .settingsDescription()
                    if channel.isNightly {
                        Text(channel.shortCommit.map { L10n.format("ExtraPrefNightlyCommit", $0) } ?? L10n.text("ExtraPrefNightlyBuild"))
                            .settingsDescription()
                    }
                }
                Spacer()
            }
            .padding(.vertical, 8)
            .settingsSearchAnchor("ExtraPrefVersionLabel")
        }

        SettingsFormSection(
            L10n.text("ExtraPrefDiagnostics"),
            searchID: "ExtraPrefDiagnostics",
            icon: "hand.raised",
            footer: L10n.text("ExtraPrefDiagnosticsDetail")
        ) {
            SettingsToggleRow(
                title: L10n.text("ExtraPrefSendDiagnostics"),
                searchID: "ExtraPrefSendDiagnostics",
                isOn: Binding(get: { sendDiagnosticReports }, set: {
                    DiagnosticReporting.setEnabled($0)
                }),
                accessibilityHint: L10n.text("ExtraPrefDiagnosticsDetail")
            )
        }

        SettingsFormSection(L10n.text("ExtraPrefResources"), searchID: "ExtraPrefResources", icon: "link") {
            linkRow(
                L10n.text("ExtraPrefRepo"),
                destination: URL(string: "https://github.com/jamesmontemagno/tiny-clips")!,
                hint: L10n.text("ExtraPrefRepoHint")
            )
            .settingsSearchAnchor("ExtraPrefRepo")

            SettingsActionRow(title: L10n.text("ExtraPrefFeedback"), searchID: "ExtraPrefFeedback", description: L10n.text("ExtraPrefFeedbackDetail")) {
                Button(L10n.text("MenuFeedback"), action: onFileBug)
                    .accessibilityHint(L10n.text("ExtraPrefFeedbackHint"))
            }

            linkRow(
                L10n.text("ExtraPrefIssue"),
                destination: reportIssueURL,
                hint: L10n.text("ExtraPrefIssueHint")
            )
            .settingsSearchAnchor("ExtraPrefIssue")
            if let privacyURL = URL(string: "https://tinyclips.app/privacy.html") {
                linkRow(L10n.text("StorePrivacyPolicy"), destination: privacyURL, hint: L10n.text("StorePrivacyHint"))
                    .settingsSearchAnchor("StorePrivacyPolicy")
            }
            if let termsURL = URL(string: "https://www.apple.com/legal/internet-services/itunes/dev/stdeula/") {
                linkRow(L10n.text("StoreTermsOfUse"), destination: termsURL, hint: L10n.text("StoreTermsHint"))
                    .settingsSearchAnchor("StoreTermsOfUse")
            }
        }

#if !APPSTORE
        SettingsFormSection(L10n.text("ExtraPrefUpdates"), searchID: "ExtraPrefUpdates", icon: "arrow.down.circle") {
            SettingsToggleRow(
                title: L10n.text("ExtraPrefAutoUpdates"),
                searchID: "ExtraPrefAutoUpdates",
                isOn: Binding(
                    get: { sparkleController.automaticallyChecksForUpdates },
                    set: { sparkleController.automaticallyChecksForUpdates = $0 }
                ),
                help: L10n.text("ExtraPrefAutoUpdatesHelp")
            )

            SettingsActionRow(title: L10n.text("ExtraPrefCheckUpdates"), searchID: "ExtraPrefCheckUpdates") {
                Button(L10n.text("ExtraPrefCheckNow")) {
                    sparkleController.checkForUpdates()
                }
                .help(L10n.text("ExtraPrefCheckHelp"))
                .accessibilityLabel(L10n.text("ExtraPrefCheckUpdates"))
            }

            if !isInstalledInApplicationsFolder {
                SettingsActionRow(
                    title: L10n.text("ExtraPrefMove"),
                    searchID: "ExtraPrefMove",
                    description: L10n.text("ExtraPrefMoveDetail")
                ) {
                    Link(L10n.text("ExtraPrefOpenApplications"), destination: applicationsFolderURL)
                        .accessibilityHint(L10n.text("ExtraPrefMoveHint"))
                }
            }

            linkRow(
                channel.isNightly ? L10n.text("ExtraPrefDownloadNightly") : L10n.text("ExtraPrefDownload"),
                destination: latestReleaseURL,
                hint: channel.isNightly
                    ? L10n.text("ExtraPrefNightlyHint")
                    : L10n.text("ExtraPrefDownloadHint")
            )
            .help(L10n.text("ExtraPrefDownloadHelp"))
            .settingsSearchAnchor(channel.isNightly ? "ExtraPrefDownloadNightly" : "ExtraPrefDownload")
        }
#endif
    }

    /// A whole row that opens a page in the browser.
    private func linkRow(_ title: String, destination: URL, hint: String) -> some View {
        Link(destination: destination) {
            HStack {
                Text(title)
                    .foregroundStyle(.primary)
                Spacer()
                Image(systemName: "arrow.up.right")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityHint(hint)
    }
}
