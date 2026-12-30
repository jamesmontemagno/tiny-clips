import SwiftUI

struct ShortcutsSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    @ObservedObject var captureManager: CaptureManager

    @State private var shortcutError: String?

    var body: some View {
        if let error = shortcutError ?? captureManager.hotKeyRegistrationError {
            SettingsFormSection(L10n.text("KeyPrefStatus"), searchID: "KeyPrefStatus", icon: "exclamationmark.triangle") {
                Label(error, systemImage: "exclamationmark.triangle.fill")
                    .foregroundStyle(.red)
                    .accessibilityElement(children: .combine)
                    .accessibilityLabel(L10n.format("WelcomeShortcutError", error))
            }
        }

        SettingsFormSection(
            L10n.text("KeyPrefScreenshots"),
            searchID: "KeyPrefScreenshots",
            icon: "camera",
            footer: L10n.text("KeyPrefScreenshotsFooter")
        ) {
            shortcutRows([.screenshot, .screenshotRegion, .screenshotScreen, .screenshotWindow])
        }

        SettingsFormSection(
            L10n.text("KeyPrefRecording"),
            searchID: "KeyPrefRecording",
            icon: "video",
            footer: L10n.text("KeyPrefRecordingFooter")
        ) {
            shortcutRows([.recordVideo, .studioRecording, .recordGif, .stopRecording])
        }

        SettingsFormSection(
            L10n.text("KeyPrefPrecision"),
            searchID: "KeyPrefPrecision",
            icon: "text.viewfinder",
            footer: L10n.text("KeyPrefPrecisionFooter")
        ) {
            shortcutRows([.copyTextFromRegion, .pickScreenColor])
        }

        SettingsFormSection(
            L10n.text("KeyPrefEditor"),
            searchID: "KeyPrefEditor",
            icon: "pencil",
            footer: L10n.text("KeyPrefEditorFooter")
        ) {
            fixedShortcutRow(label: L10n.text("KeyPrefSave"), iconName: "square.and.arrow.down", keys: "⌘S / ⇧⌘S")
            fixedShortcutRow(label: L10n.text("KeyPrefCopyPan"), iconName: "doc.on.doc", keys: L10n.text("KeyPrefCopyPanKeys"))
            fixedShortcutRow(label: L10n.text("KeyPrefUndo"), iconName: "arrow.uturn.backward", keys: "⌘Z / ⇧⌘Z")
            fixedShortcutRow(label: L10n.text("KeyPrefCallout"), iconName: "text.bubble", keys: "C")
            fixedShortcutRow(label: L10n.text("KeyPrefZoom"), iconName: "magnifyingglass", keys: "⌘+ / ⌘− / ⌘0")
            fixedShortcutRow(label: L10n.text("KeyPrefCrop"), iconName: "crop", keys: L10n.text("KeyPrefCropKeys"))
            fixedShortcutRow(label: L10n.text("KeyPrefApplyCrop"), iconName: "checkmark", keys: "Return / Delete")
        }

        SettingsFormSection(
            L10n.text("KeyPrefPlayback"),
            searchID: "KeyPrefPlayback",
            icon: "square.stack.3d.up",
            footer: L10n.text("KeyPrefPlaybackFooter")
        ) {
            fixedShortcutRow(label: L10n.text("KeyPrefPlay"), iconName: "playpause", keys: "Space")
            fixedShortcutRow(label: L10n.text("KeyPrefStep"), iconName: "forward.frame", keys: "← → / ⇧← ⇧→")
            fixedShortcutRow(label: L10n.text("KeyPrefTrim"), iconName: "scissors", keys: L10n.text("KeyPrefTrimKeys"))
            fixedShortcutRow(label: L10n.text("KeyPrefHighlight"), iconName: "highlighter", keys: "⇧I / ⇧O / L")
        }

        SettingsFormSection(
            L10n.text("KeyPrefProjects"),
            searchID: "KeyPrefProjects",
            icon: "square.stack.3d.up",
            footer: L10n.text("KeyPrefProjectsFooter")
        ) {
            fixedShortcutRow(label: L10n.text("KeyPrefScene"), iconName: "timeline.selection", keys: "S / X / R / Z")
            fixedShortcutRow(label: L10n.text("KeyPrefAnnotations"), iconName: "pencil", keys: "A / C / T / H / E / B / M")
            fixedShortcutRow(label: L10n.text("KeyPrefLayouts"), iconName: "rectangle.3.group", keys: "1 / 2 / 3 / 4")
            fixedShortcutRow(label: L10n.text("KeyPrefProjectFiles"), iconName: "square.and.arrow.up", keys: "⌘O / ⌘S / ⇧⌘S / ⌘E")
            fixedShortcutRow(label: L10n.text("KeyPrefProjectEdits"), iconName: "arrow.uturn.backward", keys: "⌘Z / ⇧⌘Z / ⌘D / Delete")
            fixedShortcutRow(label: L10n.text("KeyPrefCopyAnnotation"), iconName: "doc.on.clipboard", keys: "⌘C / ⌘V")
        }

        SettingsFormSection(
            L10n.text("KeyPrefTrimmers"),
            searchID: "KeyPrefTrimmers",
            icon: "scissors",
            footer: L10n.text("KeyPrefTrimmersFooter")
        ) {
            fixedShortcutRow(label: L10n.text("KeyPrefVideoFrames"), iconName: "forward.frame", keys: "← / →")
            fixedShortcutRow(label: L10n.text("KeyPrefCloseTrimmer"), iconName: "xmark.circle", keys: "Esc")
        }

        SettingsFormSection(
            L10n.text("KeyPrefLibrary"),
            searchID: "KeyPrefLibrary",
            icon: "photo.on.rectangle",
            footer: L10n.text("KeyPrefLibraryFooter")
        ) {
            fixedShortcutRow(label: L10n.text("KeyPrefDetails"), iconName: "info.circle", keys: "⌥⌘I")
            fixedShortcutRow(label: L10n.text("KeyPrefTrash"), iconName: "trash", keys: "⌘⌫")
        }

        SettingsFormSection(
            L10n.text("KeyPrefNavigation"),
            searchID: "KeyPrefNavigation",
            icon: "keyboard",
            footer: L10n.text("KeyPrefNavigationFooter")
        ) {
            fixedShortcutRow(label: L10n.text("KeyPrefPicker"), iconName: "viewfinder", keys: "R / S / W / P")
            fixedShortcutRow(label: L10n.text("KeyPrefMagnify"), iconName: "magnifyingglass", keys: "M")
            fixedShortcutRow(label: L10n.text("KeyPrefMoveRegion"), iconName: "arrow.up.left.and.arrow.down.right", keys: "Arrows / Shift+Arrows")
            fixedShortcutRow(label: L10n.text("KeyPrefSelectRegion"), iconName: "viewfinder", keys: L10n.text("KeyPrefSelectRegionKeys"))
            if settings.confirmRegionSelection {
                fixedShortcutRow(label: L10n.text("KeyPrefConfirmRegion"), iconName: "checkmark.circle", keys: "Return")
            }
            fixedShortcutRow(label: L10n.text("KeyPrefNudge"), iconName: "scope", keys: L10n.text("KeyPrefNudgeKeys"))
            fixedShortcutRow(label: L10n.text("KeyPrefDrag"), iconName: "rectangle.dashed", keys: L10n.text("KeyPrefDragKeys"))
            fixedShortcutRow(label: L10n.text("KeyPrefRatio"), iconName: "aspectratio", keys: "1–5")
            fixedShortcutRow(label: L10n.text("KeyPrefScroll"), iconName: "scroll", keys: "Return / Esc")
            fixedShortcutRow(label: L10n.text("KeyPrefRecordingPanel"), iconName: "record.circle", keys: "P / R / Delete")
            fixedShortcutRow(label: L10n.text("KeyPrefClose"), iconName: "xmark.circle", keys: "Esc")
            fixedShortcutRow(label: L10n.text("KeyPrefSettings"), iconName: "gearshape", keys: "⌘,")
            fixedShortcutRow(label: L10n.text("KeyPrefQuit"), iconName: "power", keys: "⌘Q")
        }
    }

    private func shortcutRows(_ actions: [HotKeyAction]) -> some View {
        ForEach(actions, id: \.self) { action in
            ShortcutRecorderField(
                label: action.displayName,
                iconName: action.iconName,
                binding: settings.hotKeyBinding(for: action),
                defaultBinding: HotKeyBinding.defaultBinding(for: action),
                onBindingRecorded: { apply($0, for: action) }
            )
            .accessibilityLabel(L10n.format("KeyPrefActionLabel", action.displayName))
            .settingsSearchAnchor("KeyPrefAction\(action.rawValue)")
        }
    }

    private func fixedShortcutRow(label: String, iconName: String, keys: String) -> some View {
        HStack {
            Label {
                Text(label)
            } icon: {
                Image(systemName: iconName)
                    .frame(width: ShortcutRecorderField.iconWidth)
            }
            Spacer()
            Text(keys)
                .font(.system(.body, design: .monospaced))
                .multilineTextAlignment(.trailing)
                .padding(.horizontal, 8)
                .padding(.vertical, 4)
                .background(.quaternary, in: RoundedRectangle(cornerRadius: 6))
                .foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .combine)
        .accessibilityLabel(L10n.format("KeyPrefReferenceLabel", label, keys))
    }

    private func apply(_ binding: HotKeyBinding, for action: HotKeyAction) {
        shortcutError = captureManager.applyCaptureHotKey(binding, for: action)
    }
}
