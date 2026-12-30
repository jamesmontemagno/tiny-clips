import SwiftUI

/// Settings > Styles: the screenshot styles and the Studio styles. Both lists are built from the
/// pieces below, so a saved style looks and acts the same wherever it is kept: a small preview, its
/// name, what it changes, and the same Edit… and More actions.
struct StylesSettingsSection: View {
    var body: some View {
        ScreenshotStyleSettings(catalog: .shared)
        StudioStyleSettings(catalog: .shared)
    }
}

/// The first row of a style list: its title and how many styles it holds, with the buttons that add one.
struct StyleListHeaderRow<Buttons: View>: View {
    let count: Int
    @ViewBuilder let buttons: () -> Buttons

    var body: some View {
        SettingsActionRow(title: L10n.text("SavedStyleList"), searchID: "SavedStyleList",
                          description: count > 0 ? count.formatted() : nil) {
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 8) { buttons() }
                VStack(alignment: .trailing, spacing: 8) { buttons() }
            }
        }
    }
}

/// What a style list says when it holds nothing yet.
struct StyleListEmptyRow: View {
    let message: String

    var body: some View {
        Text(message)
            .settingsDescription()
            .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// The saved file could not be read: the reason, and a way to try again.
struct StyleListErrorRow: View {
    let message: String
    let reload: () -> Void

    var body: some View {
        LabeledContent {
            Button(L10n.text("SavedStyleReload"), action: reload)
        } label: {
            Text(message).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
        }
    }
}

/// One saved style. The menu always reads Make or Clear default (only lists with a default), Rename…,
/// Duplicate, Export… (only lists that export), then Delete…, whichever kind of style it is.
struct StyleListRow<Preview: View>: View {
    let name: String
    let detail: String
    var isDefault = false
    var isEnabled = true
    let focus: FocusState<String?>.Binding
    let focusID: String
    var onToggleDefault: (() -> Void)?
    var onExport: (() -> Void)?
    let onEdit: () -> Void
    let onRename: () -> Void
    let onDuplicate: () -> Void
    let onDelete: () -> Void
    @ViewBuilder let preview: () -> Preview

    @ViewBuilder private var menuItems: some View {
        if let onToggleDefault {
            Button(isDefault ? L10n.text("SavedStyleClearDefault") : L10n.text("SavedStyleMakeDefault"), action: onToggleDefault)
        }
        Button(L10n.text("StudioLabelRename"), action: onRename)
        Button(L10n.text("StudioLabelDuplicate"), action: onDuplicate)
        if let onExport {
            Button(L10n.text("StudioLabelExport"), action: onExport)
        }
        Divider()
        Button(L10n.text("StudioLabelDeleteMore"), role: .destructive, action: onDelete)
    }

    var body: some View {
        LabeledContent {
            HStack(spacing: 8) {
                Button(L10n.text("SavedStyleEditAction"), action: onEdit)
                    .focused(focus, equals: focusID)
                    .accessibilityLabel(L10n.format("SavedStyleEditName", name))
                    .help(L10n.text("SavedStyleEdit"))
                    .onKeyPress(keys: [.return], phases: [.down]) { press in
                        guard press.modifiers.isEmpty else { return .ignored }
                        onEdit()
                        return .handled
                    }
                    .onDeleteCommand(perform: onDelete)
                Menu(L10n.text("EditorMore")) { menuItems }
                    .menuIndicator(.visible)
                    .accessibilityLabel(L10n.format("SavedStyleMoreName", name))
            }
            .disabled(!isEnabled)
        } label: {
            HStack(spacing: 12) {
                preview()
                    .frame(width: 88, height: 48)
                    .clipShape(RoundedRectangle(cornerRadius: 5))
                    .overlay(RoundedRectangle(cornerRadius: 5).strokeBorder(.separator))
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 6) {
                        Text(name).lineLimit(1).help(name)
                        if isDefault {
                            Text(L10n.text("EditorDefault"))
                                .font(.caption.weight(.semibold))
                                .padding(.horizontal, 6).padding(.vertical, 1)
                                .background(Capsule().fill(Color.secondary.opacity(0.14)))
                        }
                    }
                    Text(detail).settingsDescription().lineLimit(2)
                }
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(isDefault ? L10n.format("SavedStyleDefaultName", name) : name)
            .accessibilityValue(detail)
        }
        .contextMenu { if isEnabled { menuItems } }
    }
}

/// The quiet line under a saved style's name: what the style changes. Windows shows the same words.
enum StyleSummary {
    static func text(for style: ScreenshotLookStyle) -> String {
        let canvas = style.canvas
        var parts: [String]
        switch canvas.backdrop {
        case .none: parts = [L10n.text("SavedStyleNoBackdrop")]
        case .solid: parts = [L10n.text("SavedStyleSolidBackdrop")]
        case .gradient: parts = [L10n.text("SavedStyleGradientBackdrop")]
        case .keep: parts = [L10n.text("SavedStyleKeepBackground")]
        }
        if canvas.layout.frame != .original { parts.append(canvas.layout.frame.label) }
        if let padding = pixels(canvas.padding) { parts.append(L10n.format("SavedStylePadding", padding)) }
        if let corners = pixels(canvas.corners) { parts.append(L10n.format("SavedStyleCorners", corners)) }
        if canvas.shadow > 0 { parts.append(L10n.text("StudioLabelShadow")) }
        return parts.joined(separator: " · ")
    }

    static func text(for style: StudioStyle) -> String {
        var parts: [String]
        switch style.canvas.background.style {
        case .none: parts = [L10n.text("SavedStyleNoBackground")]
        case .solid: parts = [L10n.text("SavedStyleSolidBackground")]
        case .gradient: parts = [L10n.text("SavedStyleGradientBackground")]
        case .image: parts = [L10n.text("SavedStyleImageBackground")]
        }
        if style.canvas.aspect != .auto { parts.append(StudioEditorModel.aspectName(style.canvas.aspect)) }
        parts.append(L10n.format("SavedStyleCameraShape", cameraShape(style.camera.shape)))
        if let pointer = pointerText(style.pointer) { parts.append(pointer) }
        return parts.joined(separator: " · ")
    }

    /// Named only when it is not the built-in pointer: "150% pointer", "Bouncing pointer" or
    /// "150% bouncing pointer".
    private static func pointerText(_ pointer: StudioStyle.Pointer) -> String? {
        let resized = pointer.size != StudioStyle.Pointer().size
        guard resized || pointer.clickBounce else { return nil }
        guard resized else { return L10n.text("SavedStyleBounce") }
        let size = pointer.size.formatted(.percent.precision(.fractionLength(0...1)))
        return pointer.clickBounce ? L10n.format("SavedStyleBounceSize", size) : L10n.format("SavedStylePointerSize", size)
    }

    static func cameraShape(_ shape: StudioCameraShape) -> String {
        switch shape {
        case .circle: L10n.text("VidPrefCircle")
        case .roundedRectangle: L10n.text("VidPrefRounded")
        case .squircle: L10n.text("SavedStyleSquircle")
        case .rectangle: L10n.text("VidPrefRectangle")
        }
    }

    static func calloutShape(_ shape: CalloutShape) -> String {
        switch shape {
        case .rectangle: L10n.text("EditorRectangle")
        case .oval: L10n.text("SavedStyleOval")
        case .thought: L10n.text("SavedStyleThought")
        }
    }

    static func aspect(_ aspect: StudioCanvasAspect) -> String {
        aspect == .auto ? L10n.text("StudioAspectAuto") : StudioEditorModel.aspectName(aspect)
    }

    private static func pixels(_ value: CGFloat) -> Int? {
        guard value.isFinite else { return nil }
        let rounded = Int(value.rounded())
        return rounded > 0 ? rounded : nil
    }
}

enum SavedStyleError {
    static func message(_ error: Error) -> String {
        if let catalog = error as? StudioStyleCatalogError {
            return switch catalog {
            case .invalid: L10n.text("SavedStyleInvalidCatalog")
            case .changed: L10n.text("SavedStyleChanged")
            case .name: L10n.text("SavedStyleStudioName")
            case .duplicate: L10n.text("SavedStyleDuplicate")
            case .description: L10n.text("SavedStyleDescriptionLimit")
            }
        }
        if let invalid = error as? StudioStyleInvalid {
            if invalid.isNewerVersion { return L10n.text("SavedStyleNewer") }
            switch invalid.field {
            case "name": return L10n.text("SavedStyleStudioName")
            case "description": return L10n.text("SavedStyleDescriptionLimit")
            case "":
                if invalid.message == "The style file is larger than 1 MB." { return L10n.text("SavedStyleTooLarge") }
                return L10n.text("SavedStyleInvalidFile")
            default: return L10n.format("SavedStyleInvalidField", invalid.field)
            }
        }
        // ScreenshotLookCatalog.Failure is private. Only translate its invariant messages here.
        switch error.localizedDescription {
        case "Saved styles are invalid or from a newer version. The file was not changed.": return L10n.text("SavedStyleInvalidCatalog")
        case "Saved styles have changed. Reopen Styles and try again.": return L10n.text("SavedStyleChanged")
        case "Enter a name on one line.": return L10n.text("SavedStyleOneLine")
        case "That style name is already in use. Choose another name.": return L10n.text("SavedStyleDuplicate")
        default: return error.localizedDescription
        }
    }
}
