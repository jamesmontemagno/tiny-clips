import SwiftUI

/// The full editor for a Studio style. It edits a draft; nothing reaches the catalog until Save style,
/// and nothing here ever touches a project.
struct StudioStyleEditor: View {
    @ObservedObject var catalog: StudioStyleCatalog
    @State var draft: StudioStyleDraft
    var onSaved: ((StudioSavedStyle) -> Void)?
    @State private var errorMessage: String?
    @FocusState private var nameFocused: Bool
    @Environment(\.dismiss) private var dismiss

    private static let fallbackMarks = StudioStyleSampleLayout(style: .builtIn)

    var body: some View {
        VStack(spacing: 16) {
            header
            HStack(alignment: .top, spacing: 20) {
                StudioStyleSample(name: draft.trimmedName, style: draft.resolvedStyle)
                    .frame(width: 340)
                controls
            }
            Divider()
            HStack {
                if let errorMessage {
                    Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button("Save style", action: save)
                    .keyboardShortcut(.defaultAction)
                    .disabled(!draft.canSave)
            }
        }
        .padding(20)
        .frame(minWidth: 780, idealWidth: 860, minHeight: 560, idealHeight: 680)
        .onAppear { nameFocused = true }
    }

    private var header: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(draft.id == nil ? "New Studio style" : "Edit Studio style").font(.headline)
                    .accessibilityAddTraits(.isHeader)
                TextField("Style name", text: $draft.name, prompt: Text("e.g. Product demo"))
                    .textFieldStyle(.roundedBorder)
                    .focused($nameFocused)
                    .accessibilityLabel("Style name")
            }
            TextField("Description (optional)", text: $draft.description)
                .textFieldStyle(.roundedBorder)
                .accessibilityLabel("Style description")
        }
    }

    // MARK: - Controls

    private var controls: some View {
        Form {
            backgroundSection
            frameSection
            screenSection
            cameraSection
            marksSection
            clicksSection
            captionsSection
        }
        .formStyle(.grouped)
    }

    private var background: Binding<StudioStyle.Background> { $draft.style.canvas.background }

    private var backgroundSection: some View {
        SettingsFormSection("Background", icon: "photo") {
            Picker("Backdrop", selection: background.style) {
                Text("None").tag(StudioBackgroundStyle.none)
                Text("Solid").tag(StudioBackgroundStyle.solid)
                Text("Gradient").tag(StudioBackgroundStyle.gradient)
            }
            .pickerStyle(.segmented)
            if draft.style.canvas.background.style != .none {
                colorRow("Color", hex: background.primary)
            }
            if draft.style.canvas.background.style == .gradient {
                colorRow("Second color", hex: Binding(
                    get: { draft.style.canvas.background.secondary ?? draft.style.canvas.background.primary },
                    set: { draft.style.canvas.background.secondary = $0 }
                ))
                SettingsSliderRow(title: "Direction", value: background.gradientDirectionDegrees, range: 0...360, step: 5,
                                  valueText: "\(Int(draft.style.canvas.background.gradientDirectionDegrees))°")
            }
        }
    }

    private var frameSection: some View {
        SettingsFormSection("Frame", icon: "aspectratio") {
            Picker("Aspect", selection: $draft.style.canvas.aspect) {
                ForEach([.auto, .square, .landscape4x3, .landscape16x9, .portrait3x4, .portrait9x16] as [StudioCanvasAspect], id: \.self) { Text(StudioEditorModel.aspectName($0)).tag($0) }
            }
            SettingsSliderRow(title: "Padding", value: $draft.style.canvas.padding, range: 0...StudioStyle.maxPadding, step: 0.01,
                              valueText: percent(draft.style.canvas.padding))
        }
    }

    private var screenSection: some View {
        SettingsFormSection("Screen card", icon: "macwindow") {
            SettingsSliderRow(title: "Corner radius", value: $draft.style.screen.cornerRadius,
                              range: 0...StudioStyle.maxScreenCornerRadius, step: 0.005, valueText: percent(draft.style.screen.cornerRadius))
            SettingsSliderRow(title: "Shadow", value: $draft.style.screen.shadow, range: 0...1, step: 0.05,
                              valueText: percent(draft.style.screen.shadow))
        }
    }

    private var cameraSection: some View {
        SettingsFormSection("Camera", icon: "person.crop.circle") {
            Picker("Shape", selection: $draft.style.camera.shape) {
                ForEach([.circle, .roundedRectangle, .squircle, .rectangle] as [StudioCameraShape], id: \.self) { Text(StudioEditorModel.shapeName($0)).tag($0) }
            }
            if draft.style.camera.shape == .roundedRectangle {
                SettingsSliderRow(title: "Corner radius", value: $draft.style.camera.cornerRadius,
                                  range: 0...StudioStyle.maxCameraCornerRadius, step: 0.01, valueText: percent(draft.style.camera.cornerRadius))
            }
            SettingsToggleRow(title: "Mirror", isOn: $draft.style.camera.mirror)
            SettingsSliderRow(title: "Border width", value: $draft.style.camera.borderWidth,
                              range: 0...StudioStyle.maxCameraBorderWidth, step: 0.001,
                              valueText: String(format: "%.1f%%", draft.style.camera.borderWidth * 100))
            colorRow("Border color", hex: $draft.style.camera.borderColor)
            SettingsSliderRow(title: "Shadow", value: $draft.style.camera.shadow, range: 0...1, step: 0.05,
                              valueText: percent(draft.style.camera.shadow))
            Picker("Background", selection: $draft.style.camera.cutout) {
                ForEach([.none, .blur, .remove] as [StudioCameraCutout], id: \.self) { Text(StudioEditorModel.cutoutName($0)).tag($0) }
            }
            .help("The camera's background is not drawn in the sample. A video uses it.")
            Text("The camera background is not drawn in the sample. A video uses it.").settingsDescription()
        }
    }

    private var marksSection: some View {
        let fallback = Self.fallbackMarks
        let defaults = $draft.style.canvas.markDefaults
        return SettingsFormSection("New marks", icon: "pencil.tip.crop.circle",
                                   footer: "Colors for marks you add from now on. A line with no color of its own takes the arrow's. Marks already in a project stay as they are.") {
            optionalColorRow("Arrow color", hex: defaults.arrow.fill, fallback: fallback.arrow?.resolved.fill)
            optionalColorRow("Line color", hex: defaults.line.fill,
                             fallback: draft.style.canvas.markDefaults.arrow.fill ?? fallback.line?.resolved.fill)
            optionalColorRow("Pointer color", hex: defaults.pointer.fill, fallback: fallback.pointer?.resolved.fill)
            SettingsSliderRow(title: "Pointer opacity",
                              value: Binding(get: { draft.style.canvas.markDefaults.pointer.fillOpacity ?? 1 },
                                             set: { draft.style.canvas.markDefaults.pointer.fillOpacity = $0 }),
                              range: 0...1, step: 0.05,
                              valueText: percent(draft.style.canvas.markDefaults.pointer.fillOpacity ?? 1))
            optionalColorRow("Shape outline", hex: defaults.shape.fill, fallback: fallback.shape?.resolved.fill)
            optionalColorRow("Shape fill", hex: defaults.shape.shapeFill, fallback: fallback.shape?.resolved.fill)
            SettingsSliderRow(title: "Shape fill opacity",
                              value: Binding(get: { draft.style.canvas.markDefaults.shape.shapeFillOpacity ?? StudioAnnotation.defaultShapeFillOpacity },
                                             set: { draft.style.canvas.markDefaults.shape.shapeFillOpacity = $0 }),
                              range: 0...1, step: 0.05,
                              valueText: percent(draft.style.canvas.markDefaults.shape.shapeFillOpacity ?? StudioAnnotation.defaultShapeFillOpacity))
            optionalColorRow("Callout box", hex: defaults.callout.fill, fallback: fallback.callout?.resolved.fill)
            optionalColorRow("Callout text", hex: defaults.callout.textColor, fallback: fallback.callout?.resolved.textColor)
            Picker("Callout shape", selection: Binding(
                get: { draft.style.canvas.markDefaults.callout.calloutShape ?? .rectangle },
                set: { draft.style.canvas.markDefaults.callout.calloutShape = $0 == .rectangle ? nil : $0 }
            )) {
                ForEach(CalloutShape.allCases, id: \.self) { Text($0.label).tag($0) }
            }
            optionalColorRow("Text box", hex: defaults.text.fill, fallback: fallback.text?.resolved.fill)
            optionalColorRow("Text color", hex: defaults.text.textColor, fallback: fallback.text?.resolved.textColor)
            SettingsSliderRow(title: "Text box opacity",
                              value: Binding(get: { draft.style.canvas.markDefaults.text.fillOpacity ?? fallback.text?.resolved.fillOpacity ?? 0 },
                                             set: { draft.style.canvas.markDefaults.text.fillOpacity = $0 }),
                              range: 0...1, step: 0.05,
                              valueText: percent(draft.style.canvas.markDefaults.text.fillOpacity ?? fallback.text?.resolved.fillOpacity ?? 0))
        }
    }

    private var clicksSection: some View {
        SettingsFormSection("Click highlights", icon: "cursorarrow.click") {
            colorRow("Color", hex: $draft.style.clicks.color)
            Picker("Style", selection: $draft.style.clicks.style) {
                ForEach(StudioClickStyle.allCases, id: \.self) { Text(StudioEditorModel.clickStyleName($0)).tag($0) }
            }
            SettingsSliderRow(title: "Size", value: $draft.style.clicks.size, range: StudioStyle.clickSizeRange, step: 1,
                              valueText: "\(Int(draft.style.clicks.size)) px")
            if draft.style.clicks.style.usesStrokeWidth {
                SettingsSliderRow(title: "Stroke", value: $draft.style.clicks.strokeWidth, range: StudioStyle.clickStrokeWidthRange, step: 0.5,
                                  valueText: String(format: "%.1f px", draft.style.clicks.strokeWidth))
            }
            SettingsSliderRow(title: "Opacity", value: $draft.style.clicks.opacity, range: StudioStyle.clickOpacityRange, step: 0.05,
                              valueText: percent(draft.style.clicks.opacity))
            SettingsSliderRow(title: "Duration", value: $draft.style.clicks.duration, range: StudioStyle.clickDurationRange, step: 0.05,
                              valueText: String(format: "%.2f s", draft.style.clicks.duration))
        }
    }

    private var captionsSection: some View {
        SettingsFormSection("Captions", icon: "captions.bubble") {
            Picker("Size", selection: $draft.style.captions.size) {
                ForEach([.small, .medium, .large] as [StudioCaptionSize], id: \.self) { Text($0.rawValue.capitalized).tag($0) }
            }
            Picker("Position", selection: $draft.style.captions.position) {
                ForEach([.bottom, .top] as [StudioCaptionPosition], id: \.self) { Text($0.rawValue.capitalized).tag($0) }
            }
            Picker("Appearance", selection: $draft.style.captions.appearance) {
                ForEach([.classicOutline, .contrastPanel, .boldImpact, .cleanShadow] as [StudioCaptionAppearance], id: \.self) { Text(StudioCaptionPanelText.lookName($0)).tag($0) }
            }
        }
    }

    // MARK: - Rows

    private func percent(_ value: Double) -> String { "\(Int((value * 100).rounded()))%" }

    private func colorRow(_ title: String, hex: Binding<String>) -> some View {
        ColorPicker(title, selection: Binding(
            get: { Color(studioHex: hex.wrappedValue) },
            set: { hex.wrappedValue = StudioViewModel.hexString(for: $0) }
        ), supportsOpacity: false)
    }

    private func optionalColorRow(_ title: String, hex: Binding<String?>, fallback: String?) -> some View {
        LabeledContent(title) {
            HStack(spacing: 8) {
                ColorPicker(title, selection: Binding(
                    get: { Color(studioHex: hex.wrappedValue ?? fallback ?? "#000000") },
                    set: { hex.wrappedValue = StudioViewModel.hexString(for: $0) }
                ), supportsOpacity: false)
                .labelsHidden()
                .accessibilityLabel(title)
                .accessibilityValue(hex.wrappedValue ?? "Default")
                Button("Use default") { hex.wrappedValue = nil }
                    .disabled(hex.wrappedValue == nil)
                    .accessibilityLabel("Use default for \(title)")
            }
        }
    }

    private func save() {
        let style = draft.resolvedStyle
        do {
            let saved: StudioSavedStyle
            if let id = draft.id {
                saved = try catalog.edit(id, name: draft.trimmedName, description: draft.resolvedDescription, style: style)
            } else {
                saved = try catalog.create(name: draft.trimmedName, description: draft.resolvedDescription, style: style)
            }
            onSaved?(saved)
            dismiss()
        } catch {
            errorMessage = error.localizedDescription
            AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
        }
    }
}
