import SwiftUI
import AppKit
import Carbon.HIToolbox

// MARK: - ShortcutRecorderField

/// A SwiftUI row control that displays a keyboard shortcut and lets the user
/// record a new one by clicking "Record" and pressing any key combo.
struct ShortcutRecorderField: View {
    let label: String
    let iconName: String
    let binding: HotKeyBinding
    let defaultBinding: HotKeyBinding
    let onBindingRecorded: (HotKeyBinding) -> Void

    @State private var isRecording = false
    @State private var eventMonitor: Any?

    /// One width for every shortcut icon, so the names beside them line up.
    static let iconWidth: CGFloat = 22

    private var isCustom: Bool {
        binding != defaultBinding
    }

    var body: some View {
        ViewThatFits(in: .horizontal) {
            HStack {
                actionLabel
                Spacer()
                controls
            }
            VStack(alignment: .leading) {
                actionLabel
                controls
            }
        }
        .onDisappear {
            stopRecording()
        }
    }

    private var actionLabel: some View {
        Label {
            Text(label)
        } icon: {
            Image(systemName: iconName)
                .frame(width: Self.iconWidth)
        }
    }

    private var controls: some View {
        HStack {
            if isRecording {
                Text(L10n.text("WelcomePressShortcut"))
                    .foregroundStyle(.secondary)
                    .frame(minWidth: 110, alignment: .center)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .background(.quaternary, in: RoundedRectangle(cornerRadius: 6))
                    .accessibilityLabel(L10n.text("WelcomeWaiting"))

                Button(L10n.text("WelcomeCancel")) {
                    stopRecording()
                }
                .buttonStyle(.bordered)
                .accessibilityHint(L10n.text("WelcomeCancelHint"))
                .help(L10n.text("WelcomeCancelHelp"))
            } else {
                Text(binding.displayString)
                    .font(.system(.body, design: .monospaced))
                    .frame(minWidth: 80, alignment: .center)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .background(.quaternary, in: RoundedRectangle(cornerRadius: 6))
                    .accessibilityLabel(L10n.format("WelcomeCurrentShortcut", binding.displayString))

                Button(L10n.text("WelcomeRecord")) {
                    startRecording()
                }
                .buttonStyle(.bordered)
                .accessibilityHint(L10n.text("WelcomeRecordHint"))
                .help(L10n.text("WelcomeRecordHelp"))

                Button(L10n.text("WelcomeClear")) {
                    onBindingRecorded(.unbound)
                }
                .buttonStyle(.bordered)
                .accessibilityHint(L10n.text("WelcomeClearHint"))
                .help(L10n.text("WelcomeClearHelp"))
                .disabled(binding.isUnbound)

                if isCustom {
                    Button(L10n.text("WelcomeReset")) {
                        onBindingRecorded(defaultBinding)
                    }
                    .buttonStyle(.bordered)
                    .accessibilityHint(L10n.text("WelcomeResetHint"))
                    .help(L10n.text("WelcomeResetHelp"))
                }
            }
        }
    }

    // MARK: - Recording

    private func startRecording() {
        isRecording = true

        // NOTE: ShortcutRecorderField is a struct (value type) — [self] captures a copy of the
        // view state, which is safe here. The monitor is always removed in stopRecording() which
        // is called both from the closure and from .onDisappear.
        eventMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [self] event in
            let code = Int(event.keyCode)

            // Escape cancels recording
            if code == kVK_Escape {
                stopRecording()
                return nil
            }

            // Ignore presses that are purely modifier keys (Command, Shift, Option, Control,
            // CapsLock, Function, and their right-hand counterparts: keyCodes 54–63).
            let modifierOnlyCodes: Set<Int> = [54, 55, 56, 57, 58, 59, 60, 61, 62, 63]
            guard !modifierOnlyCodes.contains(code) else { return event }

            // Require at least one non-empty modifier combination
            let flags = event.modifierFlags.intersection([.command, .shift, .option, .control])
            guard !flags.isEmpty else {
                NSSound.beep()
                return nil
            }

            onBindingRecorded(
                HotKeyBinding(
                    keyCode: code,
                    carbonModifiers: HotKeyBinding.carbonModifiers(from: flags)
                )
            )
            stopRecording()
            return nil
        }
    }

    private func stopRecording() {
        isRecording = false
        if let monitor = eventMonitor {
            NSEvent.removeMonitor(monitor)
            eventMonitor = nil
        }
    }
}
