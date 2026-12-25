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
            markFadesSection
            clicksSection
            pointerSection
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
            inkRow("Arrow color", hex: defaults.arrow.fill, gradient: defaults.arrow.strokeGradient, preset: defaults.arrow.style, fallback: fallback.arrow?.resolved.fill)
            inkRow("Line color", hex: defaults.line.fill, gradient: defaults.line.strokeGradient, preset: defaults.line.style,
                             fallback: defaults.arrow.wrappedValue.fill ?? fallback.line?.resolved.fill,
                   inherited: defaults.arrow.wrappedValue.strokeGradient ?? (defaults.arrow.wrappedValue.fill == nil ? defaults.arrow.wrappedValue.style?.paint : nil))
            optionalColorRow("Pointer color", hex: defaults.pointer.fill, fallback: fallback.pointer?.resolved.fill)
            SettingsSliderRow(title: "Pointer opacity",
                              value: Binding(get: { draft.style.canvas.markDefaults.pointer.fillOpacity ?? 1 },
                                             set: { draft.style.canvas.markDefaults.pointer.fillOpacity = $0 }),
                              range: 0...1, step: 0.05,
                              valueText: percent(draft.style.canvas.markDefaults.pointer.fillOpacity ?? 1))
            inkRow("Shape outline", hex: defaults.shape.fill, gradient: defaults.shape.strokeGradient, preset: defaults.shape.style, fallback: fallback.shape?.resolved.fill)
            inkRow("Shape fill", hex: defaults.shape.shapeFill, gradient: defaults.shape.fillGradient, fallback: nil)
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

    /// The fades of `canvas.markDefaults`: each a switch and, while it is on, its length.
    private var markFadesSection: some View {
        let marks = draft.style.canvas.markDefaults
        return SettingsFormSection("New mark fades", icon: "circle.lefthalf.filled",
                                   footer: "Marks you add from now on, except redactions, fade in from their start and out to their end. Marks already in a project stay as they are. The sample doesn't fade.") {
            SettingsToggleRow(title: "Fade in", isOn: fadeSwitch(\.fadeIn), help: "New marks fade in from their start")
            if let seconds = StudioMarkDefaults.clampedFade(marks.fadeIn) {
                SettingsSliderRow(title: "Fade in length", value: fadeLength(\.fadeIn),
                                  range: StudioAnnotationFade.minimumSetting...StudioAnnotationFade.maximum,
                                  step: StudioAnnotationFade.step, valueText: StudioAnnotationFade.lengthText(seconds))
            }
            SettingsToggleRow(title: "Fade out", isOn: fadeSwitch(\.fadeOut), help: "New marks fade out to their end")
            if let seconds = StudioMarkDefaults.clampedFade(marks.fadeOut) {
                SettingsSliderRow(title: "Fade out length", value: fadeLength(\.fadeOut),
                                  range: StudioAnnotationFade.minimumSetting...StudioAnnotationFade.maximum,
                                  step: StudioAnnotationFade.step, valueText: StudioAnnotationFade.lengthText(seconds))
            }
        }
    }

    /// On sets the fade to 0.5 seconds unless it has a length; off clears it.
    private func fadeSwitch(_ key: WritableKeyPath<StudioMarkDefaults, Double?>) -> Binding<Bool> {
        Binding(
            get: { StudioMarkDefaults.clampedFade(draft.style.canvas.markDefaults[keyPath: key]) != nil },
            set: { isOn in
                let current = StudioMarkDefaults.clampedFade(draft.style.canvas.markDefaults[keyPath: key])
                draft.style.canvas.markDefaults[keyPath: key] = isOn ? current ?? StudioAnnotationFade.defaultLength : nil
            }
        )
    }

    private func fadeLength(_ key: WritableKeyPath<StudioMarkDefaults, Double?>) -> Binding<Double> {
        Binding(
            get: { StudioMarkDefaults.clampedFade(draft.style.canvas.markDefaults[keyPath: key]) ?? StudioAnnotationFade.defaultLength },
            set: { seconds in
                let snapped = StudioEditorModel.snapped(seconds, toStep: StudioAnnotationFade.step)
                draft.style.canvas.markDefaults[keyPath: key] = StudioMarkDefaults.clampedFade(max(StudioAnnotationFade.minimumSetting, snapped))
            }
        )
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

    private var pointerSection: some View {
        let pointer = draft.style.pointer
        return SettingsFormSection("Pointer", icon: "cursorarrow",
                                   footer: "The pointer Studio draws over a recording made without one. Whether it is shown stays with each project. The sample doesn't draw it.") {
            SettingsSliderRow(title: "Size",
                              value: Binding(get: { StudioPointerSizeScale.position(for: draft.style.pointer.size) },
                                             set: { draft.style.pointer.size = StudioPointerSizeScale.size(at: $0) }),
                              range: 0...Double(StudioPointerSizeScale.lastPosition), step: 1,
                              valueText: StudioPointerSizeScale.text(for: pointer.size))
            SettingsSliderRow(title: "Smoothing", value: $draft.style.pointer.smoothing, range: 0...1, step: 0.05,
                              valueText: percent(pointer.smoothing))
            SettingsToggleRow(title: "Hide when idle", isOn: $draft.style.pointer.hideWhenIdle,
                              help: "Fades the pointer out while it rests")
            if pointer.hideWhenIdle {
                SettingsSliderRow(title: "Idle delay", value: $draft.style.pointer.idleDelay,
                                  range: StudioPointer.shortestIdleDelay...StudioPointer.longestIdleDelay, step: 0.5,
                                  valueText: String(format: "%.1f s", pointer.idleDelay))
            }
            SettingsToggleRow(title: "Bounce on click", isOn: $draft.style.pointer.clickBounce,
                              help: "Briefly changes the pointer's size with each recorded click")
            if pointer.clickBounce {
                Picker("Bounce style", selection: $draft.style.pointer.clickBounceStyle) {
                    ForEach(StudioClickBounceStyle.allCases, id: \.self) { Text(StudioEditorModel.clickBounceStyleName($0)).tag($0) }
                }
                .help("Pop grows the pointer, Press shrinks it, and Spring overshoots and settles")
                SettingsSliderRow(title: "Bounce amount", value: $draft.style.pointer.clickBounceAmount,
                                  range: StudioPointer.smallestBounceAmount...StudioPointer.largestBounceAmount, step: 0.01,
                                  valueText: percent(pointer.clickBounceAmount))
            }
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

    private func inkRow(_ title: String, hex: Binding<String?>, gradient: Binding<MarkGradient?>,
                        preset: Binding<StrokeGradient?>? = nil, fallback: String?, inherited: MarkGradient? = nil) -> some View {
        let paint = Binding<MarkGradient?>(
            get: { gradient.wrappedValue ?? (hex.wrappedValue == nil ? preset?.wrappedValue?.paint ?? inherited : nil) },
            set: { value in
                hex.wrappedValue = nil
                preset?.wrappedValue = value?.preset
                gradient.wrappedValue = preset == nil ? value : value?.custom
            }
        )
        return HStack(spacing: 8) {
            SwatchColorPicker(label: title, color: Binding(
                get: { (paint.wrappedValue?.start ?? hex.wrappedValue ?? fallback).map { Color(studioHex: $0) } ?? .clear },
                set: { color in
                    paint.wrappedValue = nil
                    hex.wrappedValue = color == .clear ? nil : StudioViewModel.hexString(for: color)
                }
            ), supportsOpacity: false, gradient: paint, allowsTransparent: preset == nil)
            Button("Use default") { paint.wrappedValue = nil }
                .disabled(hex.wrappedValue == nil && gradient.wrappedValue == nil && preset?.wrappedValue == nil)
                .accessibilityLabel("Use default for \(title)")
        }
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
