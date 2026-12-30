import AppKit
import SwiftUI

struct AgentControlSettingsSection: View {
    @ObservedObject private var controller = AutomationController.shared
    @AppStorage(AutomationController.enabledKey) private var automationEnabled = false
    @State private var permissionsClientID: String?

    var body: some View {
        SettingsFormSection(
            L10n.text("AgentPrefControl"),
            searchID: "AgentPrefControl",
            icon: "terminal",
            footer: L10n.text("AgentPrefControlFooter")
        ) {
            SettingsToggleRow(
                title: L10n.text("AgentPrefAllow"),
                searchID: "AgentPrefAllow",
                description: L10n.text("AgentPrefAllowDetail"),
                isOn: $automationEnabled,
                help: L10n.text("AgentPrefAllowHelp")
            )

            if automationEnabled {
                AgentConnectionRows(
                    isRunning: controller.isRunning,
                    lastError: controller.lastError,
                    endpointPath: controller.endpointPath,
                    retry: { controller.retryStart() }
                )
            }
        }

        SettingsFormSection(L10n.text("AgentPrefPaired"), searchID: "AgentPrefPaired", icon: "person.2") {
            if controller.clients.isEmpty {
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.text("AgentPrefEmpty"))
                    Text(L10n.text("AgentPrefEmptyDetail"))
                        .settingsDescription()
                }
                .accessibilityElement(children: .combine)
            } else {
                ForEach(controller.clients) { client in
                    AgentClientRow(
                        client: client,
                        isEditingPermissions: Binding(
                            get: { permissionsClientID == client.id },
                            set: { isEditing in
                                if isEditing {
                                    permissionsClientID = client.id
                                } else if permissionsClientID == client.id {
                                    permissionsClientID = nil
                                }
                            }
                        ),
                        revoke: { controller.revoke(client) }
                    )
                }
            }
        }

        SettingsFormSection(L10n.text("AgentPrefActivity"), searchID: "AgentPrefActivity", icon: "text.page") {
            SettingsActionRow(
                title: L10n.text("AgentPrefAudit"),
                searchID: "AgentPrefAudit",
                description: L10n.text("AgentPrefAuditDetail")
            ) {
                Button(L10n.text("AgentPrefOpenAudit")) {
                    openAuditLog()
                }
                .help(L10n.text("AgentPrefOpenAuditHelp"))
            }
        }

        SettingsFormSection(L10n.text("AgentPrefGetStarted"), searchID: "AgentPrefGetStarted", icon: "sparkles") {
            AgentControlSetupSteps()
        }

        SettingsAdvancedSection(L10n.text("AgentPrefManual"), searchID: "AgentPrefManual", icon: "wrench.and.screwdriver") {
            AgentControlManualSetupSteps()
        }
    }

    private func openAuditLog() {
        let url = controller.auditLog.fileURL
        if FileManager.default.fileExists(atPath: url.path) {
            NSWorkspace.shared.activateFileViewerSelecting([url])
        } else {
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            NSWorkspace.shared.open(url.deletingLastPathComponent())
        }
    }
}

/// The rows under the Agent Control switch while it is on: whether the endpoint is up, and where.
struct AgentConnectionRows: View {
    let isRunning: Bool
    let lastError: String?
    let endpointPath: String
    let retry: () -> Void

    var body: some View {
        if !isRunning, let lastError {
            HStack(alignment: .firstTextBaseline, spacing: 12) {
                Label(lastError, systemImage: "exclamationmark.triangle.fill")
                    .foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityElement(children: .combine)
                    .accessibilityLabel(L10n.format("AgentPrefError", lastError))
                Spacer(minLength: 0)
                Button(L10n.text("AgentPrefRetry"), action: retry)
            }
        } else {
            LabeledContent(L10n.text("AgentPrefStatus")) {
                if isRunning {
                    Label(L10n.text("AgentPrefListening"), systemImage: "dot.radiowaves.left.and.right")
                        .foregroundStyle(.green)
                        .accessibilityElement(children: .combine)
                        .accessibilityLabel(L10n.text("AgentPrefListening"))
                } else {
                    Label(L10n.text("AgentPrefStarting"), systemImage: "hourglass")
                }
            }
        }

        LabeledContent(L10n.text("AgentPrefEndpoint")) {
            HStack(spacing: 8) {
                Text(endpointPath)
                    .font(.callout.monospaced())
                    .textSelection(.enabled)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .frame(maxWidth: 380, alignment: .trailing)
                    .help(endpointPath)
                AgentCopyButton(value: endpointPath, label: L10n.text("AgentPrefCopyEndpoint"))
            }
        }
    }
}

/// One paired agent: who it is and what it may do on the left, its actions on the right.
struct AgentClientRow: View {
    let client: AutomationClient
    @Binding var isEditingPermissions: Bool
    let revoke: () -> Void

    var body: some View {
        HStack(alignment: .center, spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(client.name)
                Text(displayedScopes.formatted(.list(type: .and).locale(L10n.locale)))
                    .settingsDescription()
                    .lineLimit(2)
                Text(lastUsedText)
                    .font(.caption)
                    .foregroundStyle(.tertiary)
            }
            .accessibilityElement(children: .combine)

            Spacer(minLength: 0)

            Button(L10n.text("AgentPrefEditPermissions")) {
                isEditingPermissions = true
            }
            .help(L10n.text("AgentPrefPermissionsHelp"))
            .accessibilityLabel(L10n.format("AgentPrefPermissionsName", client.name))
            .popover(isPresented: $isEditingPermissions) {
                AgentPermissionsEditor(clientID: client.id)
            }

            Button(L10n.text("AgentPrefRevoke"), role: .destructive, action: revoke)
                .help(L10n.text("AgentPrefRevokeHelp"))
                .accessibilityLabel(L10n.format("AgentPrefRevokeName", client.name))
        }
    }

    /// Scopes that still grant something; retired ones an older pairing kept are left out.
    private var displayedScopes: [String] {
        let retired = AutomationContract.bundled?.retiredScopes ?? []
        return client.scopes.filter { !retired.contains($0) }
    }

    private var lastUsedText: String {
        guard let lastUsed = client.lastUsedAt else {
            let date = client.createdAt.formatted(Date.FormatStyle(date: .abbreviated, time: .shortened, locale: L10n.locale))
            return L10n.format("AgentPrefNeverUsed", date)
        }
        return L10n.format("AgentPrefLastUsed", lastUsed.formatted(.relative(presentation: .named).locale(L10n.locale)))
    }
}

/// Edits one paired agent's scopes. Changes apply immediately; the last enabled scope is locked
/// because an agent needs at least one (Revoke removes it instead).
private struct AgentPermissionsEditor: View {
    @ObservedObject private var controller = AutomationController.shared
    let clientID: String

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(L10n.text("AgentPrefPermissions"))
                .font(.headline)
                .accessibilityAddTraits(.isHeader)
            Text(L10n.text("AgentPrefPermissionsDetail"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            if let contract = controller.contract, let client = client {
                let activeScopes = client.scopes.filter { contract.scopes[$0] != nil }
                ForEach(contract.displayScopes, id: \.self) { scope in
                    let isOn = activeScopes.contains(scope)
                    let label = contract.isSensitive(scope: scope) ? L10n.format("AgentPrefSensitive", scope) : scope
                    let detail = AutomationScopeSelection.description(for: scope, fallback: contract.scopes[scope] ?? "")
                    Toggle(isOn: Binding(
                        get: { isOn },
                        set: { newValue in
                            var scopes = Set(activeScopes)
                            if newValue { scopes.insert(scope) } else { scopes.remove(scope) }
                            controller.updateScopes(client, scopes: Array(scopes))
                        }
                    )) {
                        VStack(alignment: .leading, spacing: 1) {
                            Text(label)
                            Text(detail)
                                .font(.caption)
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .toggleStyle(.checkbox)
                    .disabled(isOn && activeScopes.count == 1)
                    .accessibilityLabel(L10n.format("AgentPrefScopeName", label, detail))
                }
            }
        }
        .padding(16)
        .frame(width: 340)
    }

    private var client: AutomationClient? {
        controller.clients.first { $0.id == clientID }
    }

}

// MARK: - Setup instructions

/// The setup instructions on their own, for the Guide window. Settings shows the same steps as
/// form rows instead.
struct AgentControlSetupView: View {
    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            AgentControlSetupSteps()

            Divider()

            DisclosureGroup(L10n.text("AgentPrefManualGuide")) {
                VStack(alignment: .leading, spacing: 16) {
                    AgentControlManualSetupSteps()
                }
                .padding(.top, 10)
            }
        }
    }
}

struct AgentSetupCommands {
    static let current = AgentSetupCommands(isNightly: AppChannel.current.isNightly, endpoint: AutomationEndpoint.socketPath)
    let isNightly: Bool
    let endpoint: String

    private var environment: [String: String] {
        [
            "TINYCLIPS_AUTOMATION_ENDPOINT": endpoint,
            "TINYCLIPS_AGENT_CONFIG": NSHomeDirectory() + "/.config/tinyclips/agent-nightly.json"
        ]
    }

    func command(_ text: String) -> String {
        guard isNightly else { return text }
        let exports = environment.sorted { $0.key < $1.key }.map { key, value in
            "export \(key)='\(value.replacingOccurrences(of: "'", with: "'\\''"))'"
        }
        return (exports + [text]).joined(separator: "\n")
    }

    func mcpConfiguration() throws -> String {
        var server: [String: Any] = [
            "command": "dotnet",
            "args": ["dnx", "TinyClips", "--verbosity", "quiet", "--yes", "--", "mcp"]
        ]
        if isNightly { server["env"] = environment }
        let data = try JSONSerialization.data(
            withJSONObject: ["mcpServers": ["tinyclips": server]], options: [.sortedKeys, .withoutEscapingSlashes]
        )
        return String(decoding: data, as: UTF8.self)
    }
}

/// The recommended way to connect an agent, one step per view. In a form each step is a row.
struct AgentControlSetupSteps: View {
    private let setup = AgentSetupCommands.current

    var body: some View {
        AgentSetupStep(number: 1, title: L10n.text("AgentPrefBefore")) {
            Link(L10n.text("AgentPrefInstallSDK"), destination: URL(string: "https://dotnet.microsoft.com/download/dotnet/10.0")!)
            AgentSetupNote(L10n.text("AgentPrefBeforeDetail"))
        }

        AgentSetupStep(number: 2, title: L10n.text("AgentPrefInstallPlugin"), badge: L10n.text("AgentPrefRecommended")) {
            AgentSetupNote(L10n.text("AgentPrefChooseMethod"))

            AgentSetupSubheading("VS Code")
            Text(L10n.text("AgentPrefVSCodeSteps"))
                .fixedSize(horizontal: false, vertical: true)
            AgentCommand("https://github.com/jamesmontemagno/tiny-clips.git", label: L10n.text("AgentPrefCopyURL"))

            AgentSetupSubheading("GitHub Copilot CLI")
            AgentCommand("copilot plugin marketplace add jamesmontemagno/tiny-clips", label: L10n.text("AgentPrefCopyMarketplace"))
            AgentCommand("copilot plugin install tinyclips@tinyclips", label: L10n.text("AgentPrefCopyPlugin"))
        }

        AgentSetupStep(number: 3, title: L10n.text("AgentPrefPair")) {
            Text(L10n.text("AgentPrefPairDetail"))
                .fixedSize(horizontal: false, vertical: true)
            if setup.isNightly {
                AgentSetupNote(L10n.text("AgentPrefNightly"))
            }
            AgentCommand(setup.command("dnx TinyClips --yes -- pair --name \"My agent\""), label: L10n.text("AgentPrefCopyPair"))
            AgentSetupNote(L10n.text("AgentPrefPairFromAgent"))

            AgentSetupSubheading(L10n.text("AgentPrefCheck"))
            AgentCommand(setup.command("dnx TinyClips --yes -- status"), label: L10n.text("AgentPrefCopyStatus"))
        }

        AgentSetupStep(number: 4, title: L10n.text("AgentPrefTry")) {
            Text(L10n.text("AgentPrefTryDetail"))
            AgentCommand(
                L10n.text("AgentPrefPrompt"),
                label: L10n.text("AgentPrefCopyPrompt"),
                isCode: false
            )
            Link(
                L10n.text("AgentPrefGuide"),
                destination: URL(string: "https://github.com/jamesmontemagno/tiny-clips/blob/main/docs/agent-integration.md")!
            )
        }
    }
}

/// Ways to connect an agent that cannot install the plugin.
struct AgentControlManualSetupSteps: View {
    private let setup = AgentSetupCommands.current

    var body: some View {
        AgentSetupStep(title: L10n.text("AgentPrefCLI")) {
            AgentSetupNote(L10n.text("AgentPrefCLIDetail"))

            AgentSetupSubheading(L10n.text("AgentPrefRunDnx"))
            AgentCommand(setup.command("dnx TinyClips --yes -- pair --name \"My agent\""), label: L10n.text("AgentPrefCopyDnxPair"))
            AgentCommand(setup.command("dnx TinyClips --yes -- status"), label: L10n.text("AgentPrefCopyDnxStatus"))

            AgentSetupSubheading(L10n.text("AgentPrefInstallGlobal"))
            AgentCommand("dotnet tool install -g TinyClips", label: L10n.text("AgentPrefCopyInstall"))
            AgentCommand(setup.command("tinyclips pair --name \"My agent\""), label: L10n.text("AgentPrefCopyGlobalPair"))
            AgentCommand(setup.command("tinyclips status"), label: L10n.text("AgentPrefCopyGlobalStatus"))
        }

        AgentSetupStep(title: L10n.text("AgentPrefMCP")) {
            Text(L10n.text("AgentPrefMCPDetail"))
                .fixedSize(horizontal: false, vertical: true)
            if let configuration = try? setup.mcpConfiguration() {
                AgentCommand(configuration, label: L10n.text("AgentPrefCopyMCP"))
            } else {
                AgentSetupNote(L10n.text("AgentPrefMCPError"))
            }
            AgentSetupNote(L10n.text("AgentPrefMCPGlobal"))
            AgentSetupNote(L10n.text("AgentPrefMCPToolsets"))
        }
    }
}

private struct AgentSetupStep<Content: View>: View {
    var number: Int?
    let title: String
    var badge: String?
    @ViewBuilder let content: () -> Content

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            if let number {
                Text(number.formatted())
                    .font(.caption.weight(.bold))
                    .monospacedDigit()
                    .frame(width: 20, height: 20)
                    .background(.quaternary, in: Circle())
                    .accessibilityHidden(true)
            }

            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 8) {
                    Text(title)
                        .font(.headline)
                        .accessibilityLabel(number.map { L10n.format("AgentPrefStep", $0, title) } ?? title)
                        .accessibilityAddTraits(.isHeader)
                    if let badge {
                        Text(badge)
                            .font(.caption.weight(.medium))
                            .foregroundStyle(.secondary)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(.quaternary, in: Capsule())
                    }
                }
                .frame(minHeight: 20)

                content()
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(.vertical, 4)
    }
}

private struct AgentSetupSubheading: View {
    let title: String

    init(_ title: String) {
        self.title = title
    }

    var body: some View {
        Text(title)
            .font(.subheadline.weight(.semibold))
            .foregroundStyle(.secondary)
            .padding(.top, 4)
    }
}

private struct AgentSetupNote: View {
    let text: String

    init(_ text: String) {
        self.text = text
    }

    var body: some View {
        Text(text)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }
}

/// Text to copy into a terminal or an agent, with its copy button beside it.
private struct AgentCommand: View {
    let value: String
    let label: String
    let isCode: Bool

    init(_ value: String, label: String, isCode: Bool = true) {
        self.value = value
        self.label = label
        self.isCode = isCode
    }

    var body: some View {
        HStack(alignment: .center, spacing: 8) {
            Text(value)
                .font(isCode ? .callout.monospaced() : .callout)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
                .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
            AgentCopyButton(value: value, label: label)
        }
        .padding(.leading, 10)
        .padding(.trailing, 6)
        .padding(.vertical, 6)
        .background(Color(nsColor: .textBackgroundColor).opacity(0.7), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .strokeBorder(.quaternary)
        )
    }
}

/// Copies its value and says so on the button itself, where the click was.
private struct AgentCopyButton: View {
    private enum Outcome {
        case copied
        case failed
    }

    let value: String
    let label: String
    @State private var outcome: Outcome?

    var body: some View {
        Button {
            copy()
        } label: {
            Image(systemName: iconName)
                .frame(width: 14)
        }
        .buttonStyle(.bordered)
        .controlSize(.small)
        .help(outcome == .failed ? failureText : label)
        .accessibilityLabel(label)
    }

    private var iconName: String {
        switch outcome {
        case .copied: "checkmark"
        case .failed: "exclamationmark.triangle"
        case nil: "doc.on.doc"
        }
    }

    private var failureText: String {
        L10n.text("AgentPrefCopyError")
    }

    private func copy() {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        let didCopy = pasteboard.setString(value, forType: .string)
        outcome = didCopy ? .copied : .failed
        AccessibilityNotification.Announcement(didCopy ? L10n.text("AgentPrefCopied") : failureText).post()

        Task { @MainActor in
            try? await Task.sleep(for: .seconds(2))
            outcome = nil
        }
    }
}
