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

    private var countText: String? {
        guard count > 0 else { return nil }
        return count == 1 ? "1 style" : "\(count) styles"
    }

    var body: some View {
        SettingsActionRow(title: "Saved styles", description: countText) {
            buttons()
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
            Button("Reload styles", action: reload)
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
            Button(isDefault ? "Clear default" : "Make default", action: onToggleDefault)
        }
        Button("Rename…", action: onRename)
        Button("Duplicate", action: onDuplicate)
        if let onExport {
            Button("Export…", action: onExport)
        }
        Divider()
        Button("Delete…", role: .destructive, action: onDelete)
    }

    var body: some View {
        LabeledContent {
            HStack(spacing: 8) {
                Button("Edit…", action: onEdit)
                    .focused(focus, equals: focusID)
                    .accessibilityLabel("Edit \(name)")
                    .help("Edit this style.")
                    .onKeyPress(keys: [.return], phases: [.down]) { press in
                        guard press.modifiers.isEmpty else { return .ignored }
                        onEdit()
                        return .handled
                    }
                    .onDeleteCommand(perform: onDelete)
                Menu("More") { menuItems }
                    .menuIndicator(.visible)
                    .accessibilityLabel("More actions for \(name)")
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
                            Text("Default")
                                .font(.caption.weight(.semibold))
                                .padding(.horizontal, 6).padding(.vertical, 1)
                                .background(Capsule().fill(Color.secondary.opacity(0.14)))
                        }
                    }
                    Text(detail).settingsDescription().lineLimit(2)
                }
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(isDefault ? "\(name), default style" : name)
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
        case .none: parts = ["No backdrop"]
        case .solid: parts = ["Solid backdrop"]
        case .gradient: parts = ["Gradient backdrop"]
        case .keep: parts = ["Keeps your background"]
        }
        if canvas.layout.frame != .original { parts.append(canvas.layout.frame.label) }
        if let padding = pixels(canvas.padding) { parts.append("\(padding) px padding") }
        if let corners = pixels(canvas.corners) { parts.append("\(corners) px corners") }
        if canvas.shadow > 0 { parts.append("Shadow") }
        return parts.joined(separator: " · ")
    }

    static func text(for style: StudioStyle) -> String {
        var parts: [String]
        switch style.canvas.background.style {
        case .none: parts = ["No background"]
        case .solid: parts = ["Solid background"]
        case .gradient: parts = ["Gradient background"]
        case .image: parts = ["Image background"]
        }
        if style.canvas.aspect != .auto { parts.append(StudioEditorModel.aspectName(style.canvas.aspect)) }
        parts.append("\(StudioEditorModel.shapeName(style.camera.shape)) camera")
        if let pointer = pointerText(style.pointer) { parts.append(pointer) }
        return parts.joined(separator: " · ")
    }

    /// Named only when it is not the built-in pointer: "150% pointer", "Bouncing pointer" or
    /// "150% bouncing pointer".
    private static func pointerText(_ pointer: StudioStyle.Pointer) -> String? {
        let resized = pointer.size != StudioStyle.Pointer().size
        guard resized || pointer.clickBounce else { return nil }
        let size = resized ? StudioPointerSizeScale.text(for: pointer.size) + " " : ""
        if pointer.clickBounce { return resized ? size + "bouncing pointer" : "Bouncing pointer" }
        return size + "pointer"
    }

    private static func pixels(_ value: CGFloat) -> Int? {
        guard value.isFinite else { return nil }
        let rounded = Int(value.rounded())
        return rounded > 0 ? rounded : nil
    }
}
