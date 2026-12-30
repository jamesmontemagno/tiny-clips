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
                Button(L10n.text("StudioCancel"), role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("StudioLabelSaveStyle"), action: save)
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
                Text(draft.id == nil ? L10n.text("SavedStyleNewStudio") : L10n.text("SavedStyleEditStudio")).font(.headline)
                    .accessibilityAddTraits(.isHeader)
                TextField(L10n.text("StudioLabelStyleName"), text: $draft.name, prompt: Text(L10n.text("SavedStyleDemoExample")))
                    .textFieldStyle(.roundedBorder)
                    .focused($nameFocused)
                    .accessibilityLabel(L10n.text("StudioLabelStyleName"))
            }
            TextField(L10n.text("SavedStyleDescriptionHint"), text: $draft.description)
                .textFieldStyle(.roundedBorder)
                .accessibilityLabel(L10n.text("SavedStyleDescription"))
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
        SettingsFormSection(L10n.text("StudioLabelBackground"), icon: "photo") {
            Picker(L10n.text("StudioLabelBackgroundStyle"), selection: background.style) {
                Text(L10n.text("StudioLabelNone")).tag(StudioBackgroundStyle.none)
                Text(L10n.text("StudioLabelSolid")).tag(StudioBackgroundStyle.solid)
                Text(L10n.text("StudioLabelGradient")).tag(StudioBackgroundStyle.gradient)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .accessibilityLabel(L10n.text("StudioLabelBackgroundStyle"))
            if draft.style.canvas.background.style != .none {
                colorRow(L10n.text("ClicksColor"), hex: background.primary)
            }
            if draft.style.canvas.background.style == .gradient {
                colorRow(L10n.text("SavedStyleSecondColor"), hex: Binding(
                    get: { draft.style.canvas.background.secondary ?? draft.style.canvas.background.primary },
                    set: { draft.style.canvas.background.secondary = $0 }
                ))
                SettingsSliderRow(title: L10n.text("StudioLabelDirection"), value: background.gradientDirectionDegrees, range: 0...360, step: 5,
                                  valueText: "\(Int(draft.style.canvas.background.gradientDirectionDegrees))°")
            }
        }
    }

    private var frameSection: some View {
        SettingsFormSection(L10n.text("StudioLabelFrame"), icon: "aspectratio") {
            Picker(L10n.text("SavedStyleAspect"), selection: $draft.style.canvas.aspect) {
                ForEach([.auto, .square, .landscape4x3, .landscape16x9, .portrait3x4, .portrait9x16] as [StudioCanvasAspect], id: \.self) { Text(StyleSummary.aspect($0)).tag($0) }
            }
            SettingsSliderRow(title: L10n.text("StudioLabelPadding"), value: $draft.style.canvas.padding, range: 0...StudioStyle.maxPadding, step: 0.01,
                              valueText: percent(draft.style.canvas.padding))
        }
    }

    private var screenSection: some View {
        SettingsFormSection(L10n.text("SavedStyleScreenCard"), icon: "macwindow") {
            SettingsSliderRow(title: L10n.text("StudioLabelCornerRadius"), value: $draft.style.screen.cornerRadius,
                              range: 0...StudioStyle.maxScreenCornerRadius, step: 0.005, valueText: percent(draft.style.screen.cornerRadius))
            SettingsSliderRow(title: L10n.text("StudioLabelShadow"), value: $draft.style.screen.shadow, range: 0...1, step: 0.05,
                              valueText: percent(draft.style.screen.shadow))
        }
    }

    private var cameraSection: some View {
        SettingsFormSection(L10n.text("VidPrefCamera"), icon: "person.crop.circle") {
            Picker(L10n.text("StudioLabelShape"), selection: $draft.style.camera.shape) {
                ForEach([.circle, .roundedRectangle, .squircle, .rectangle] as [StudioCameraShape], id: \.self) { Text(StyleSummary.cameraShape($0)).tag($0) }
            }
            if draft.style.camera.shape == .roundedRectangle {
                SettingsSliderRow(title: L10n.text("StudioLabelCornerRadius"), value: $draft.style.camera.cornerRadius,
                                  range: 0...StudioStyle.maxCameraCornerRadius, step: 0.01, valueText: percent(draft.style.camera.cornerRadius))
            }
            SettingsToggleRow(title: L10n.text("StudioLabelMirror"), isOn: $draft.style.camera.mirror)
            SettingsSliderRow(title: L10n.text("SavedStyleBorderWidth"), value: $draft.style.camera.borderWidth,
                              range: 0...StudioStyle.maxCameraBorderWidth, step: 0.001,
                              valueText: draft.style.camera.borderWidth.formatted(.percent.precision(.fractionLength(1))))
            colorRow(L10n.text("SavedStyleBorderColor"), hex: $draft.style.camera.borderColor)
            SettingsSliderRow(title: L10n.text("StudioLabelShadow"), value: $draft.style.camera.shadow, range: 0...1, step: 0.05,
                              valueText: percent(draft.style.camera.shadow))
            Picker(L10n.text("StudioLabelBackground"), selection: $draft.style.camera.cutout) {
                Text(L10n.text("SavedStyleKeep")).tag(StudioCameraCutout.none)
                Text(L10n.text("StudioLabelBlur")).tag(StudioCameraCutout.blur)
                Text(L10n.text("StudioLabelRemove")).tag(StudioCameraCutout.remove)
            }
            .help(L10n.text("SavedStyleCameraHelp"))
            Text(L10n.text("SavedStyleCameraHelp")).settingsDescription()
        }
    }

    private var marksSection: some View {
        let fallback = Self.fallbackMarks
        let defaults = $draft.style.canvas.markDefaults
        return SettingsFormSection(L10n.text("SavedStyleMarks"), icon: "pencil.tip.crop.circle",
                                   footer: L10n.text("SavedStyleMarksHelp")) {
            inkRow(L10n.text("SavedStyleArrowColor"), hex: defaults.arrow.fill, gradient: defaults.arrow.strokeGradient, preset: defaults.arrow.style, fallback: fallback.arrow?.resolved.fill)
            inkRow(L10n.text("SavedStyleLineColor"), hex: defaults.line.fill, gradient: defaults.line.strokeGradient, preset: defaults.line.style,
                             fallback: defaults.arrow.wrappedValue.fill ?? fallback.line?.resolved.fill,
                   inherited: defaults.arrow.wrappedValue.strokeGradient ?? (defaults.arrow.wrappedValue.fill == nil ? defaults.arrow.wrappedValue.style?.paint : nil))
            optionalColorRow(L10n.text("SavedStylePointerColor"), hex: defaults.pointer.fill, fallback: fallback.pointer?.resolved.fill)
            SettingsSliderRow(title: L10n.text("SavedStylePointerOpacity"),
                              value: Binding(get: { draft.style.canvas.markDefaults.pointer.fillOpacity ?? 1 },
                                             set: { draft.style.canvas.markDefaults.pointer.fillOpacity = $0 }),
                              range: 0...1, step: 0.05,
                              valueText: percent(draft.style.canvas.markDefaults.pointer.fillOpacity ?? 1))
            inkRow(L10n.text("SavedStyleShapeOutline"), hex: defaults.shape.fill, gradient: defaults.shape.strokeGradient, preset: defaults.shape.style, fallback: fallback.shape?.resolved.fill)
            inkRow(L10n.text("SavedStyleShapeFill"), hex: defaults.shape.shapeFill, gradient: defaults.shape.fillGradient, fallback: nil)
            SettingsSliderRow(title: L10n.text("SavedStyleShapeOpacity"),
                              value: Binding(get: { draft.style.canvas.markDefaults.shape.shapeFillOpacity ?? StudioAnnotation.defaultShapeFillOpacity },
                                             set: { draft.style.canvas.markDefaults.shape.shapeFillOpacity = $0 }),
                              range: 0...1, step: 0.05,
                              valueText: percent(draft.style.canvas.markDefaults.shape.shapeFillOpacity ?? StudioAnnotation.defaultShapeFillOpacity))
            optionalColorRow(L10n.text("SavedStyleCalloutBox"), hex: defaults.callout.fill, fallback: fallback.callout?.resolved.fill)
            optionalColorRow(L10n.text("SavedStyleCalloutText"), hex: defaults.callout.textColor, fallback: fallback.callout?.resolved.textColor)
            Picker(L10n.text("SavedStyleCalloutShape"), selection: Binding(
                get: { draft.style.canvas.markDefaults.callout.calloutShape ?? .rectangle },
                set: { draft.style.canvas.markDefaults.callout.calloutShape = $0 == .rectangle ? nil : $0 }
            )) {
                ForEach(CalloutShape.allCases, id: \.self) { Text(StyleSummary.calloutShape($0)).tag($0) }
            }
            optionalColorRow(L10n.text("SavedStyleTextBox"), hex: defaults.text.fill, fallback: fallback.text?.resolved.fill)
            optionalColorRow(L10n.text("SavedStyleTextColor"), hex: defaults.text.textColor, fallback: fallback.text?.resolved.textColor)
            SettingsSliderRow(title: L10n.text("SavedStyleTextOpacity"),
                              value: Binding(get: { draft.style.canvas.markDefaults.text.fillOpacity ?? fallback.text?.resolved.fillOpacity ?? 0 },
                                             set: { draft.style.canvas.markDefaults.text.fillOpacity = $0 }),
                              range: 0...1, step: 0.05,
                              valueText: percent(draft.style.canvas.markDefaults.text.fillOpacity ?? fallback.text?.resolved.fillOpacity ?? 0))
        }
    }

    /// The fades of `canvas.markDefaults`: each a switch and, while it is on, its length.
    private var markFadesSection: some View {
        let marks = draft.style.canvas.markDefaults
        return SettingsFormSection(L10n.text("SavedStyleFades"), icon: "circle.lefthalf.filled",
                                   footer: L10n.text("SavedStyleFadesHelp")) {
            SettingsToggleRow(title: L10n.text("StudioLabelFadeIn"), isOn: fadeSwitch(\.fadeIn), help: L10n.text("SavedStyleFadeInHelp"))
            if let seconds = StudioMarkDefaults.clampedFade(marks.fadeIn) {
                SettingsSliderRow(title: L10n.text("StudioLabelFadeInLength"), value: fadeLength(\.fadeIn),
                                  range: StudioAnnotationFade.minimumSetting...StudioAnnotationFade.maximum,
                                  step: StudioAnnotationFade.step, valueText: L10n.format("SavedStyleSeconds", seconds))
            }
            SettingsToggleRow(title: L10n.text("StudioLabelFadeOut"), isOn: fadeSwitch(\.fadeOut), help: L10n.text("SavedStyleFadeOutHelp"))
            if let seconds = StudioMarkDefaults.clampedFade(marks.fadeOut) {
                SettingsSliderRow(title: L10n.text("StudioLabelFadeOutLength"), value: fadeLength(\.fadeOut),
                                  range: StudioAnnotationFade.minimumSetting...StudioAnnotationFade.maximum,
                                  step: StudioAnnotationFade.step, valueText: L10n.format("SavedStyleSeconds", seconds))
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
        SettingsFormSection(L10n.text("StudioLabelClickHighlights"), icon: "cursorarrow.click") {
            colorRow(L10n.text("ClicksColor"), hex: $draft.style.clicks.color)
            Picker(L10n.text("StudioLabelStyle"), selection: $draft.style.clicks.style) {
                Text(L10n.text("SavedStyleRing")).tag(StudioClickStyle.ring)
                Text(L10n.text("SavedStyleRipple")).tag(StudioClickStyle.ripple)
                Text(L10n.text("SavedStylePulse")).tag(StudioClickStyle.pulse)
                Text(L10n.text("SavedStyleTarget")).tag(StudioClickStyle.target)
                Text(L10n.text("SavedStyleBurst")).tag(StudioClickStyle.burst)
                Text(L10n.text("SavedStyleConfetti")).tag(StudioClickStyle.confetti)
            }
            SettingsSliderRow(title: L10n.text("StudioLabelSize"), value: $draft.style.clicks.size, range: StudioStyle.clickSizeRange, step: 1,
                              valueText: L10n.format("VidPrefPixels", Int(draft.style.clicks.size)))
            if draft.style.clicks.style.usesStrokeWidth {
                SettingsSliderRow(title: L10n.text("StudioLabelStroke"), value: $draft.style.clicks.strokeWidth, range: StudioStyle.clickStrokeWidthRange, step: 0.5,
                                  valueText: L10n.format("SavedStylePixels", draft.style.clicks.strokeWidth))
            }
            SettingsSliderRow(title: L10n.text("StudioLabelOpacity"), value: $draft.style.clicks.opacity, range: StudioStyle.clickOpacityRange, step: 0.05,
                              valueText: percent(draft.style.clicks.opacity))
            SettingsSliderRow(title: L10n.text("StudioLabelDuration"), value: $draft.style.clicks.duration, range: StudioStyle.clickDurationRange, step: 0.05,
                              valueText: L10n.format("SavedStyleDuration", draft.style.clicks.duration))
        }
    }

    private var pointerSection: some View {
        let pointer = draft.style.pointer
        return SettingsFormSection(L10n.text("StudioLabelPointer"), icon: "cursorarrow",
                                   footer: L10n.text("SavedStylePointerHelp")) {
            SettingsSliderRow(title: L10n.text("StudioLabelSize"),
                              value: Binding(get: { StudioPointerSizeScale.position(for: draft.style.pointer.size) },
                                             set: { draft.style.pointer.size = StudioPointerSizeScale.size(at: $0) }),
                              range: 0...Double(StudioPointerSizeScale.lastPosition), step: 1,
                              valueText: pointer.size.formatted(.percent.precision(.fractionLength(0...1))))
            SettingsSliderRow(title: L10n.text("StudioLabelSmoothing"), value: $draft.style.pointer.smoothing, range: 0...1, step: 0.05,
                              valueText: percent(pointer.smoothing))
            SettingsToggleRow(title: L10n.text("StudioLabelHideWhenIdle"), isOn: $draft.style.pointer.hideWhenIdle,
                              help: L10n.text("StudioLabelFadesThePointerOutWhileItRests"))
            if pointer.hideWhenIdle {
                SettingsSliderRow(title: L10n.text("StudioLabelIdleDelay"), value: $draft.style.pointer.idleDelay,
                                  range: StudioPointer.shortestIdleDelay...StudioPointer.longestIdleDelay, step: 0.5,
                                  valueText: L10n.format("SavedStyleSeconds", pointer.idleDelay))
            }
            SettingsToggleRow(title: L10n.text("StudioLabelBounceOnClick"), isOn: $draft.style.pointer.clickBounce,
                              help: L10n.text("SavedStyleBounceHelp"))
            if pointer.clickBounce {
                Picker(L10n.text("StudioLabelBounceStyle"), selection: $draft.style.pointer.clickBounceStyle) {
                    Text(L10n.text("SavedStylePop")).tag(StudioClickBounceStyle.pop)
                    Text(L10n.text("SavedStylePress")).tag(StudioClickBounceStyle.press)
                    Text(L10n.text("SavedStyleSpring")).tag(StudioClickBounceStyle.spring)
                }
                .help(L10n.text("SavedStyleBounceStylesHelp"))
                SettingsSliderRow(title: L10n.text("StudioLabelBounceAmount"), value: $draft.style.pointer.clickBounceAmount,
                                  range: StudioPointer.smallestBounceAmount...StudioPointer.largestBounceAmount, step: 0.01,
                                  valueText: percent(pointer.clickBounceAmount))
            }
        }
    }

    private var captionsSection: some View {
        SettingsFormSection(L10n.text("StudioLabelCaptions"), icon: "captions.bubble") {
            Picker(L10n.text("StudioLabelSize"), selection: $draft.style.captions.size) {
                Text(L10n.text("StudioLabelSmall")).tag(StudioCaptionSize.small)
                Text(L10n.text("StudioLabelMedium")).tag(StudioCaptionSize.medium)
                Text(L10n.text("StudioLabelLarge")).tag(StudioCaptionSize.large)
            }
            Picker(L10n.text("StudioLabelPosition"), selection: $draft.style.captions.position) {
                Text(L10n.text("StudioLabelBottom")).tag(StudioCaptionPosition.bottom)
                Text(L10n.text("StudioLabelTop")).tag(StudioCaptionPosition.top)
            }
            Picker(L10n.text("StudioLabelAppearance"), selection: $draft.style.captions.appearance) {
                ForEach([.classicOutline, .contrastPanel, .boldImpact, .cleanShadow] as [StudioCaptionAppearance], id: \.self) { Text(StudioCaptionPanelText.lookName($0)).tag($0) }
            }
        }
    }

    // MARK: - Rows

    private func percent(_ value: Double) -> String { value.formatted(.percent.precision(.fractionLength(0))) }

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
            Button(L10n.text("ExtraPrefUseDefault")) { paint.wrappedValue = nil }
                .disabled(hex.wrappedValue == nil && gradient.wrappedValue == nil && preset?.wrappedValue == nil)
                .accessibilityLabel(L10n.format("SavedStyleUseDefault", title))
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
                .accessibilityValue(hex.wrappedValue ?? L10n.text("EditorDefault"))
                Button(L10n.text("ExtraPrefUseDefault")) { hex.wrappedValue = nil }
                    .disabled(hex.wrappedValue == nil)
                    .accessibilityLabel(L10n.format("SavedStyleUseDefault", title))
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
            let message = SavedStyleError.message(error)
            errorMessage = message
            AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
        }
    }
}
