import AppKit
import SwiftUI

struct EditorStylesLabel: View {
    let modified: Bool

    var body: some View {
        HStack(spacing: 5) {
            Image(systemName: "paintpalette")
            Text(L10n.text("EditorStyles"))
            if modified {
                Circle().fill(.tint).frame(width: 6, height: 6)
            }
            Image(systemName: "chevron.down")
                .font(.caption2.weight(.semibold))
                .foregroundStyle(.secondary)
        }
        .fixedSize()
        .contentShape(Rectangle())
    }
}

struct ScreenshotLookPreview: View {
    let style: ScreenshotLookStyle

    @ViewBuilder private var backdrop: some View {
        switch style.canvas.backdrop {
        case .none, .keep:
            Color.secondary.opacity(0.15)
        case .solid(let color):
            color.color
        case .gradient(let first, let second, let direction):
            let points = ScreenshotGradientMath.endpoints(degrees: direction, width: 88, height: 48)
            LinearGradient(colors: [first.color, second.color], startPoint: points.start, endPoint: points.end)
        }
    }

    private var arrow: Path {
        Path { path in
            path.move(to: CGPoint(x: 1, y: 14))
            path.addLine(to: CGPoint(x: 13, y: 3))
            path.addLine(to: CGPoint(x: 6, y: 3))
            path.move(to: CGPoint(x: 13, y: 3))
            path.addLine(to: CGPoint(x: 13, y: 10))
        }
    }

    private func ink(_ marks: ScreenshotLookMarks, from start: UnitPoint, to end: UnitPoint) -> AnyShapeStyle {
        guard let gradient = marks.gradient else { return AnyShapeStyle(marks.ink.color) }
        return AnyShapeStyle(gradient.preview(size: CGSize(width: 16, height: 14), opacity: NSColor(marks.ink.color).alphaComponent,
                                              from: start, to: end))
    }

    var body: some View {
        let marks = style.paint(for: .stroke("arrow"))
        let shape = style.paint(for: .stroke("rectangle"))
        let text = style.paint(for: .text("plain"))
        let number = style.paint(for: .number)
        let width = min(4, max(1, marks.width / 3))
        let foreground = text.foreground?.color ?? text.boxFill.map { TextBoxStyle.contrastText(on: $0.color, fontPixels: 10) } ?? text.ink.color
        ZStack {
            backdrop
            RoundedRectangle(cornerRadius: min(7, style.canvas.corners / 4))
                .fill(.white)
                .shadow(color: .black.opacity(style.canvas.shadow > 0 ? 0.35 : 0), radius: min(3, style.canvas.shadow / 3), y: 2)
                .padding(1 + min(6, style.canvas.padding / 10))
            HStack(spacing: 4) {
                RoundedRectangle(cornerRadius: 2)
                    .fill(shape.fillGradient.map { AnyShapeStyle($0.preview(size: CGSize(width: 16, height: 14), opacity: NSColor(shape.fill.color).alphaComponent)) }
                          ?? AnyShapeStyle(shape.fill.color))
                    .overlay { RoundedRectangle(cornerRadius: 2).strokeBorder(ink(shape, from: .topLeading, to: .bottomTrailing), lineWidth: min(4, max(1, shape.width / 3))) }
                    .frame(width: 16, height: 14)
                ZStack {
                    if marks.outlineWidth > 0 {
                        arrow.stroke(marks.outline.color, lineWidth: width + min(3, marks.outlineWidth / 2))
                    }
                    arrow.stroke(ink(marks, from: .bottomLeading, to: .topTrailing), lineWidth: width)
                }
                .frame(width: 14, height: 16)
                Text("Aa")
                    .foregroundStyle(foreground)
                    .padding(1)
                    .background(text.boxFill?.color ?? .clear, in: RoundedRectangle(cornerRadius: 2))
                    .overlay { RoundedRectangle(cornerRadius: 2).stroke(text.boxBorder?.color ?? .clear) }
                Text("1")
                    .foregroundStyle(number.numeral.color)
                    .frame(width: 15, height: 15)
                    .background(number.ink.color, in: Circle())
            }
            .font(.system(size: 10, weight: .bold))
        }
        .frame(width: 88, height: 48)
        .clipShape(RoundedRectangle(cornerRadius: 5))
        .accessibilityHidden(true)
    }
}

struct TextStyleToggleButton: View {
    let title: String
    let systemImage: String
    @Binding var isOn: Bool

    var body: some View {
        Button {
            isOn.toggle()
        } label: {
            Image(systemName: systemImage)
                .font(.system(size: 13, weight: .semibold))
                .frame(width: 30, height: 28)
                .background(isOn ? Color.accentColor.opacity(0.2) : Color.clear)
                .clipShape(RoundedRectangle(cornerRadius: 6))
                .contentShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .accessibilityLabel(title)
        .accessibilityValue(isOn ? L10n.text("SetupOn") : L10n.text("SetupOff"))
        .help(title)
    }
}

struct EmojiPickerView: View {
    let selectedEmoji: String
    let recentEmoji: [String]
    @Binding var isTextEntryFocused: Bool
    let onSelect: (String) -> Void

    @State private var customEntry = ""
    @FocusState private var isEntryFocused: Bool

    private let columns = Array(repeating: GridItem(.flexible(), spacing: 2), count: 6)

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Text(selectedEmoji)
                    .font(.system(size: 28))
                    .frame(width: 40, height: 40)
                    .background(Color.accentColor.opacity(0.15))
                    .clipShape(RoundedRectangle(cornerRadius: 8))
                    .accessibilityLabel(L10n.format("ShotToolsSelectedEmoji", selectedEmoji))

                TextField(L10n.text("EditorLabelTypeOrPaste"), text: $customEntry)
                    .textFieldStyle(.roundedBorder)
                    .focused($isEntryFocused)
                    .onChange(of: isEntryFocused) { _, isFocused in
                        isTextEntryFocused = isFocused
                    }
                    .onChange(of: customEntry) { _, newValue in
                        guard let emoji = EmojiAnnotationMath.emoji(from: newValue) else { return }
                        onSelect(emoji)
                        customEntry = ""
                    }
                    .accessibilityLabel(L10n.text("EditorLabelCustomEmoji"))
                    .help(L10n.text("ShotToolsEmojiHelp"))

                Button {
                    openSystemEmojiPicker()
                } label: {
                    Image(systemName: "face.smiling")
                        .font(.system(size: 15))
                        .frame(width: 30, height: 28)
                }
                .buttonStyle(.bordered)
                .accessibilityLabel(L10n.text("ShotToolsOpenEmoji"))
                .help(L10n.text("ShotToolsOpenEmojiHelp"))
            }

            if !recentEmoji.isEmpty {
                emojiSection(L10n.text("LibraryRecent"), emoji: recentEmoji)
            }

            emojiSection(L10n.text("ShotToolsCommon"), emoji: EmojiPalette.common)
        }
        .onDisappear {
            isTextEntryFocused = false
        }
    }

    /// The Character Viewer inserts into the first responder, so focus the entry field first
    /// and let `onChange` adopt whatever glyph the user picks.
    private func openSystemEmojiPicker() {
        isEntryFocused = true
        DispatchQueue.main.async {
            NSApp.orderFrontCharacterPalette(nil)
        }
    }

    private func emojiSection(_ title: String, emoji: [String]) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title)
                .font(.caption)
                .foregroundStyle(.secondary)
            LazyVGrid(columns: columns, spacing: 2) {
                ForEach(emoji, id: \.self) { item in
                    Button {
                        onSelect(item)
                    } label: {
                        Text(item)
                            .font(.system(size: 18))
                            .frame(maxWidth: .infinity, minHeight: 28)
                            .background(item == selectedEmoji ? Color.accentColor.opacity(0.2) : Color.clear)
                            .clipShape(RoundedRectangle(cornerRadius: 6))
                            .contentShape(RoundedRectangle(cornerRadius: 6))
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(L10n.format("ShotToolsEmoji", item))
                    .accessibilityValue(item == selectedEmoji ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
                }
            }
        }
    }
}

struct BackgroundPresetSwatch: View {
    let preset: ExportBackgroundPreset
    let isSelected: Bool

    var body: some View {
        ZStack {
            Circle()
                .fill(fillStyle)
                .overlay {
                    if preset.style == .transparent {
                        Image(systemName: "slash")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(.secondary)
                    }
                }
                .overlay(Circle().stroke(.separator, lineWidth: 1))
                .frame(width: 15, height: 15)

            if isSelected {
                Circle()
                    .stroke(Color.accentColor, lineWidth: 2)
                    .frame(width: 19, height: 19)
            }
        }
        .frame(width: 19, height: 19)
    }

    private var fillStyle: AnyShapeStyle {
        switch preset.style {
        case .transparent:
            return AnyShapeStyle(.regularMaterial)
        case .solid:
            return AnyShapeStyle(preset.primary)
        case .gradient:
            return AnyShapeStyle(
                LinearGradient(
                    colors: [preset.primary, preset.secondary ?? preset.primary],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
            )
        case .wallpaper:
            return AnyShapeStyle(.regularMaterial)
        }
    }
}

struct WallpaperPresetSwatch: View {
    let image: NSImage?
    let isSelected: Bool

    var body: some View {
        ZStack {
            Circle()
                .fill(.regularMaterial)
                .overlay {
                    if let image {
                        Image(nsImage: image)
                            .resizable()
                            .scaledToFill()
                    } else {
                        Image(systemName: "photo")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(.secondary)
                    }
                }
                .clipShape(Circle())
                .overlay(Circle().stroke(.separator, lineWidth: 1))
                .frame(width: 20, height: 20)

            if isSelected {
                Circle()
                    .stroke(Color.accentColor, lineWidth: 3)
                    .frame(width: 26, height: 26)
            }
        }
        .frame(width: 28, height: 28)
    }
}

private func isEffectivelyClear(_ color: Color) -> Bool {
    guard let resolved = NSColor(color).usingColorSpace(.deviceRGB) else {
        return false
    }
    return resolved.alphaComponent < 0.01
}

private struct AnnotationColorSwatch: View {
    let color: Color
    let isSelected: Bool
    var isTransparent: Bool = false

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 5)
                .fill(isTransparent ? AnyShapeStyle(.regularMaterial) : AnyShapeStyle(color))
                .overlay {
                    if isTransparent {
                        Image(systemName: "slash.circle")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundStyle(.secondary)
                    }
                }
                .overlay(RoundedRectangle(cornerRadius: 5).stroke(.separator, lineWidth: 1))
                .frame(width: 18, height: 18)

            if isSelected {
                RoundedRectangle(cornerRadius: 7)
                    .stroke(Color.accentColor, lineWidth: 2)
                    .frame(width: 22, height: 22)
            }
        }
        .frame(width: 22, height: 22)
    }
}

private struct ColorPreviewSwatch: View {
    let color: Color
    var gradient: MarkGradient?
    var isTransparent: Bool = false

    private var paint: AnyShapeStyle {
        if let gradient {
            return AnyShapeStyle(gradient.preview(size: CGSize(width: 22, height: 16), opacity: NSColor(color).alphaComponent))
        }
        return isTransparent ? AnyShapeStyle(.regularMaterial) : AnyShapeStyle(color)
    }

    var body: some View {
        RoundedRectangle(cornerRadius: 4)
            .fill(paint)
            .overlay {
                if isTransparent {
                    Image(systemName: "slash")
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(.secondary)
                }
            }
            .overlay(RoundedRectangle(cornerRadius: 4).stroke(.separator, lineWidth: 1))
            .frame(width: 22, height: 16)
    }
}

/// Native pop-up pickers truncate long selections instead of wrapping them.
struct InspectorMenuPicker<Options: View>: View {
    let label: String
    let selection: Binding<String>
    let value: String
    @ViewBuilder let options: () -> Options

    var body: some View {
        Menu {
            Picker(label, selection: selection, content: options)
                .pickerStyle(.inline)
        } label: {
            HStack {
                Text(value)
                    .lineLimit(nil)
                    .multilineTextAlignment(.leading)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading)
                Image(systemName: "chevron.up.chevron.down").imageScale(.small)
            }
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .accessibilityLabel(label)
        .accessibilityValue(value)
    }
}

/// Snap the value instead of passing `step` to Slider, which draws a tick for every increment.
struct EditorStepSlider<Value: BinaryFloatingPoint>: View where Value.Stride: BinaryFloatingPoint {
    @Binding var value: Value
    let range: ClosedRange<Value>
    let step: Value
    var onEditingChanged: (Bool) -> Void = { _ in }

    var body: some View {
        Slider(value: Binding(get: { value }, set: setValue), in: range, onEditingChanged: onEditingChanged)
            .focusable()
            .onMoveCommand { direction in
                switch direction {
                case .up, .right: setValue(value + step)
                case .down, .left: setValue(value - step)
                @unknown default: break
                }
            }
            .accessibilityAdjustableAction { direction in
                switch direction {
                case .increment: setValue(value + step)
                case .decrement: setValue(value - step)
                @unknown default: break
                }
            }
    }

    private func setValue(_ proposed: Value) {
        let snapped = StudioEditorModel.snapped(Double(proposed), toStep: Double(step))
        value = min(range.upperBound, max(range.lowerBound, Value(snapped)))
    }
}

private extension StrokeGradient {
    var swatchName: String {
        switch self {
        case .lagoon: L10n.text("ShotToolsColorLagoon")
        case .berry: L10n.text("ShotToolsColorBerry")
        case .sunrise: L10n.text("ShotToolsColorSunrise")
        }
    }
}

private extension AnnotationColorPreset {
    var swatchName: String {
        switch id {
        case "black": L10n.text("ShotToolsColorBlack")
        case "white": L10n.text("ShotToolsColorWhite")
        case "gray": L10n.text("ShotToolsColorGray")
        case "red": L10n.text("ShotToolsColorRed")
        case "orange": L10n.text("ShotToolsColorOrange")
        case "yellow": L10n.text("ShotToolsColorYellow")
        case "green": L10n.text("ShotToolsColorGreen")
        case "teal": L10n.text("ShotToolsColorTeal")
        case "blue": L10n.text("ShotToolsColorBlue")
        case "purple": L10n.text("ShotToolsColorPurple")
        case "pink": L10n.text("ShotToolsColorPink")
        case "brown": L10n.text("ShotToolsColorBrown")
        default: name
        }
    }
}

struct SwatchColorPicker: View {
    let label: String
    @Binding var color: Color
    var supportsOpacity: Bool = true
    var gradient: Binding<MarkGradient?>?
    var onGradientEditing: (Bool) -> Void = { _ in }
    var allowsTransparent: Bool = false
    /// What to call the color when the caller knows better than the presets do.
    var colorName: String? = nil
    /// Called when the options close, which is when one choice of a color has been made.
    var onClosed: (() -> Void)? = nil

    @State private var isPresented = false

    private let columns = Array(repeating: GridItem(.fixed(22), spacing: 6), count: 6)

    private var isClear: Bool {
        allowsTransparent && isEffectivelyClear(color)
    }

    private var currentColorName: String {
        if let paint = gradient?.wrappedValue { return paint.preset?.swatchName ?? L10n.text("EditorLabelGradient") }
        if let colorName {
            return colorName
        }
        if isClear {
            return L10n.text("EditorLabelNone")
        }
        if let match = annotationColorPresets.first(where: { annotationColorsEqual($0.color, color) }) {
            return match.swatchName
        }
        return L10n.text("EditorCustom")
    }

    var body: some View {
        HStack(spacing: 4) {
            Text(label)
                .font(.caption)
                .foregroundStyle(.secondary)

            Spacer(minLength: 0)

            Button {
                isPresented.toggle()
            } label: {
                HStack(spacing: 6) {
                    ColorPreviewSwatch(color: color, gradient: gradient?.wrappedValue, isTransparent: isClear)
                    Text(currentColorName)
                        .font(.caption)
                        .lineLimit(1)
                        .fixedSize(horizontal: gradient != nil, vertical: false)
                    Image(systemName: "chevron.down")
                        .font(.system(size: 9, weight: .semibold))
                        .foregroundStyle(.secondary)
                }
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .accessibilityLabel(label)
            .accessibilityValue(gradient?.wrappedValue?.preset == nil ? currentColorName : L10n.format("ShotToolsGradientName", currentColorName))
            .accessibilityHint(L10n.text("ShotToolsColorHint"))
            .popover(isPresented: $isPresented, arrowEdge: .bottom) {
                popoverContent
            }
            .onChange(of: isPresented) { _, isShowing in
                if !isShowing { onClosed?() }
            }
        }
    }

    private var popoverContent: some View {
        VStack(alignment: .leading, spacing: 10) {
            LazyVGrid(columns: columns, alignment: .leading, spacing: 6) {
                if allowsTransparent {
                    Button {
                        color = .clear
                        isPresented = false
                    } label: {
                        AnnotationColorSwatch(color: .clear, isSelected: isClear, isTransparent: true)
                    }
                    .buttonStyle(.plain)
                    .help(L10n.text("ShotToolsTransparent"))
                    .accessibilityLabel(L10n.format("ShotToolsSwatch", label, L10n.text("ShotToolsTransparent")))
                    .accessibilityValue(isClear ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
                }

                ForEach(annotationColorPresets) { preset in
                    let isSelected = gradient?.wrappedValue == nil && !isClear && annotationColorsEqual(preset.color, color)
                    Button {
                        color = preset.color
                        isPresented = false
                    } label: {
                        AnnotationColorSwatch(color: preset.color, isSelected: isSelected)
                    }
                    .buttonStyle(.plain)
                    .help(preset.swatchName)
                    .accessibilityLabel(L10n.format("ShotToolsSwatch", label, preset.swatchName))
                    .accessibilityValue(isSelected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
                }
            }

            if let gradient {
                Divider()
                HStack(spacing: 6) {
                    ForEach(StrokeGradient.allCases, id: \.self) { preset in
                        let selected = gradient.wrappedValue == preset.paint
                        Button {
                            gradient.wrappedValue = preset.paint
                        } label: {
                            VStack(spacing: 4) {
                                RoundedRectangle(cornerRadius: 5)
                                    .fill(LinearGradient(colors: preset.paint.colors(), startPoint: .leading, endPoint: .trailing))
                                    .frame(height: 20)
                                    .padding(3)
                                    .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(
                                        selected ? Color.accentColor : Color.clear, lineWidth: 2))
                                Text(preset.swatchName)
                                    .font(.caption.weight(selected ? .semibold : .regular))
                            }
                            .frame(maxWidth: .infinity)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .accessibilityLabel(L10n.format("ShotToolsGradientName", preset.swatchName))
                        .accessibilityAddTraits(selected ? [.isSelected] : [])
                    }
                }
                if let paint = MarkGradientEditor.editablePaint(from: gradient) {
                    MarkGradientEditor(label: label, paint: paint, onEditingChanged: onGradientEditing)
                } else {
                    Button(L10n.text("ShotToolsCustomGradient")) {
                        let first = isClear ? MarkGradient.lagoon.start : StudioViewModel.hexString(for: color)
                        gradient.wrappedValue = MarkGradient(start: first, end: MarkGradient.lagoon.end)
                    }
                    .controlSize(.small)
                    .frame(maxWidth: .infinity)
                    .accessibilityLabel(L10n.format("ShotToolsSwatch", label, L10n.text("ShotToolsCustomGradient")))
                }
            }

            Divider()

            HStack {
                Text(gradient == nil ? L10n.text("EditorCustom") : L10n.text("ShotToolsCustomSolid"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                ColorPicker("", selection: $color, supportsOpacity: supportsOpacity && gradient?.wrappedValue == nil)
                    .labelsHidden()
                    .accessibilityLabel(L10n.format("ShotToolsSwatch", label, L10n.text("ShotToolsCustomColor")))
                    .accessibilityHint(L10n.text("ShotToolsFullColorHint"))
            }
        }
        .padding(12)
        .frame(width: 208)
    }
}

struct MarkGradientEditor: View {
    let label: String
    @Binding var paint: MarkGradient
    var onEditingChanged: (Bool) -> Void
    @State private var isDraggingStop = false

    static func editablePaint(from gradient: Binding<MarkGradient?>) -> Binding<MarkGradient>? {
        guard let snapshot = gradient.wrappedValue else { return nil }
        // The angle field can finish editing after the gradient has been cleared.
        return Binding(
            get: { gradient.wrappedValue ?? snapshot },
            set: { paint, transaction in
                guard gradient.wrappedValue != nil else { return }
                gradient.transaction(transaction).wrappedValue = paint
            }
        )
    }

    private var angleText: String {
        paint.angle.map { "\($0.formatted(.number.precision(.fractionLength(0...2))))°" } ?? L10n.text("EditorLabelAuto")
    }

    var body: some View {
        VStack(spacing: 8) {
            HStack {
                stop(L10n.text("ShotToolsFrom"), at: \.start)
                Spacer(minLength: 4)
                Button {
                    paint = MarkGradient(start: paint.end, end: paint.start, angle: paint.angle)
                } label: {
                    Image(systemName: "arrow.left.arrow.right")
                }
                .buttonStyle(.borderless)
                .help(L10n.text("ShotToolsSwap"))
                .accessibilityLabel(L10n.format("ShotToolsSwatch", label, L10n.text("ShotToolsSwap")))
                Spacer(minLength: 4)
                stop(L10n.text("ShotToolsTo"), at: \.end)
            }
            RoundedRectangle(cornerRadius: 4)
                .fill(paint.preview(size: CGSize(width: 184, height: 18)))
                .frame(height: 18)
                .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(.separator))
                .accessibilityHidden(true)
            HStack(spacing: 4) {
                Text(L10n.text("ShotToolsAngle"))
                Spacer()
                TextField(L10n.text("EditorLabelAuto"), value: Binding<Double?>(
                    get: { paint.angle },
                    set: { paint.angle = $0.map { min(360, max(0, $0)) } }
                ), format: .number.precision(.fractionLength(0...2)))
                    .multilineTextAlignment(.trailing)
                    .monospacedDigit()
                    .frame(width: 58)
                    .accessibilityLabel(L10n.format("ShotToolsSwatch", label, L10n.text("ShotToolsGradientDegrees")))
                    .help(L10n.text("ShotToolsAngleHelp"))
                Text("°").accessibilityHidden(true)
                Button { paint.angle = nil } label: { Image(systemName: "arrow.counterclockwise") }
                    .buttonStyle(.borderless)
                    .disabled(paint.angle == nil)
                    .help(L10n.text("ShotToolsAngleAutoHelp"))
                    .accessibilityLabel(L10n.format("ShotToolsSwatch", label, L10n.text("ShotToolsAngleReset")))
            }
            EditorStepSlider(value: Binding(get: { paint.angle ?? 45 }, set: { paint.angle = $0 }),
                             range: 0...360, step: 1, onEditingChanged: onEditingChanged)
                .help(L10n.text("ShotToolsAngleClockwise"))
                .accessibilityLabel(L10n.format("ShotToolsSwatch", label, L10n.text("ShotToolsGradientAngle")))
                .accessibilityValue(angleText)
        }
        .controlSize(.small)
        .font(.caption)
        .task(id: isDraggingStop) {
            guard isDraggingStop else { return }
            // NSColorPanel streams changes but doesn't send the well a final mouse-up.
            repeat {
                try? await Task.sleep(for: .milliseconds(16))
                guard !Task.isCancelled else { return }
            } while NSEvent.pressedMouseButtons & 1 != 0
            endStopDrag()
        }
        .onDisappear(perform: endStopDrag)
    }

    private func endStopDrag() {
        guard isDraggingStop else { return }
        isDraggingStop = false
        onEditingChanged(false)
    }

    private func stop(_ title: String, at key: WritableKeyPath<MarkGradient, String>) -> some View {
        HStack(spacing: 4) {
            Text(title).accessibilityHidden(true)
            ColorPicker(title, selection: Binding(
                get: { Color(studioHex: paint[keyPath: key]) },
                set: { color in
                    let hex = StudioViewModel.hexString(for: color)
                    guard hex != paint[keyPath: key] else { return }
                    let event = NSApp.currentEvent?.type
                    if !isDraggingStop, event == .leftMouseDragged || event == .leftMouseDown {
                        isDraggingStop = true
                        onEditingChanged(true)
                    }
                    paint[keyPath: key] = hex
                }
            ), supportsOpacity: false)
                .labelsHidden()
                .accessibilityLabel(L10n.format("ShotToolsSwatch", label,
                    key == \MarkGradient.start ? L10n.text("ShotToolsGradientStart") : L10n.text("ShotToolsGradientEnd")))
                .accessibilityValue(paint[keyPath: key])
                .help(paint[keyPath: key])
        }
    }
}

struct ScreenshotEditorProgressOverlayView: View {
    let title: String

    var body: some View {
        ZStack {
            Color.black.opacity(0.2)
                .ignoresSafeArea()

            VStack(spacing: 10) {
                ProgressView()
                    .controlSize(.regular)
                Text(title)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(.horizontal, 18)
            .padding(.vertical, 14)
            .background(.ultraThinMaterial)
            .clipShape(RoundedRectangle(cornerRadius: 10))
        }
    }
}

func textPreviewFont(family: String, size: CGFloat, isBold: Bool) -> Font {
    if family == textSystemFontFamily {
        return .system(size: size, weight: isBold ? .bold : .regular)
    }
    return .custom(family, size: size).weight(isBold ? .bold : .regular)
}

struct InlineTextEditor: View {
    @Binding var text: String
    @Binding var fontSize: CGFloat
    let fontFamily: String
    let isBold: Bool
    let isItalic: Bool
    let isUnderlined: Bool
    let color: Color
    let textBoxStyle: TextBoxStyle
    let boxScale: CGFloat
    let onCommit: () -> Void

    @FocusState private var isFocused: Bool

    var body: some View {
        VStack(spacing: 4) {
            TextField(L10n.text("ShotToolsTypeText"), text: $text)
                .textFieldStyle(.plain)
                .font(textPreviewFont(family: fontFamily, size: fontSize, isBold: isBold))
                .italic(isItalic)
                .underline(isUnderlined)
                .foregroundColor(color)
                .padding(max(4, textBoxStyle.padding * boxScale))
                .frame(width: 180)
                .background {
                    RoundedRectangle(cornerRadius: textBoxStyle.cornerRadius * boxScale)
                        .fill(textBoxStyle.backgroundColor)
                }
                .overlay {
                    RoundedRectangle(cornerRadius: textBoxStyle.cornerRadius * boxScale)
                        .strokeBorder(
                            textBoxStyle.borderColor,
                            lineWidth: textBoxStyle.borderWidth * boxScale
                        )
                }
                .focused($isFocused)
                .onAppear { isFocused = true }
                .onSubmit { onCommit() }

            HStack(spacing: 6) {
                Button {
                    fontSize = max(ScreenshotEditorViewModel.textFontSizeRange.lowerBound, fontSize - 2)
                } label: {
                    Image(systemName: "minus")
                        .font(.system(size: 10, weight: .bold))
                        .frame(width: 20, height: 20)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(L10n.text("ShotToolsDecrease"))
                .accessibilityHint(L10n.text("ShotToolsDecreaseHint"))
                .help(L10n.text("ShotToolsDecrease"))

                Text(L10n.format("ShotToolsPointSize", Int(fontSize)))
                    .font(.system(size: 11))
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                    .frame(width: 32)

                Button {
                    fontSize = min(ScreenshotEditorViewModel.textFontSizeRange.upperBound, fontSize + 2)
                } label: {
                    Image(systemName: "plus")
                        .font(.system(size: 10, weight: .bold))
                        .frame(width: 20, height: 20)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(L10n.text("ShotToolsIncrease"))
                .accessibilityHint(L10n.text("ShotToolsIncreaseHint"))
                .help(L10n.text("ShotToolsIncrease"))
            }
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 6)
        .background {
            RoundedRectangle(cornerRadius: 4)
                .fill(.background)
                .shadow(color: .black.opacity(0.3), radius: 3, y: 1)
                .overlay {
                    RoundedRectangle(cornerRadius: 4)
                        .strokeBorder(color.opacity(0.5), lineWidth: 1.5)
                }
        }
    }
}
