import SwiftUI

struct ScreenshotStyleSettings: View {
    @ObservedObject var catalog: ScreenshotLookCatalog
    @State private var draft: ScreenshotStyleDraft?
    @State private var deleting: ScreenshotLook?
    @State private var errorMessage: String?

    var body: some View {
        SettingsFormSection("Styles", icon: "paintpalette",
                            footer: "Choose a style in the screenshot editor to apply it to the canvas and your next mark.") {
            SettingsActionRow(title: catalog.looks.isEmpty ? "Create your first style" : "Saved styles") {
                Button("New style…") { draft = ScreenshotStyleDraft() }
                    .disabled(errorMessage != nil)
            }
            ForEach(catalog.looks) { look in
                LabeledContent {
                    HStack {
                        Button("Edit…") { draft = ScreenshotStyleDraft(look) }
                            .accessibilityLabel("Edit or rename \(look.name)")
                            .help("Edit or rename this style.")
                        Button("Delete…", role: .destructive) { deleting = look }
                            .accessibilityLabel("Delete \(look.name)")
                    }
                    .disabled(errorMessage != nil)
                } label: {
                    HStack {
                        ScreenshotLookPreview(style: look.style)
                        Text(look.name).lineLimit(1).help(look.name)
                    }
                }
            }
            if let errorMessage {
                LabeledContent {
                    Button("Reload styles") { reload() }
                } label: {
                    Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .onAppear { reload() }
        .sheet(item: $draft, onDismiss: reload) { value in
            ScreenshotStyleEditor(catalog: catalog, draft: value)
        }
        .confirmationDialog(
            "Delete “\(deleting?.name ?? "")”?",
            isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
            titleVisibility: .visible, presenting: deleting
        ) { look in
            Button("Delete style", role: .destructive) {
                do { try catalog.delete(look) }
                catch { report(error) }
            }
            Button("Cancel", role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: { _ in
            Text("Open screenshots keep their current style.")
        }
    }

    private func reload() {
        do {
            try catalog.reload()
            errorMessage = nil
        } catch {
            report(error)
        }
    }

    private func report(_ error: Error) {
        errorMessage = error.localizedDescription
        AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
    }
}

/// Keep inactive colors in the draft while switching backdrop types, never in the saved recipe.
struct ScreenshotStyleDraft: Identifiable {
    enum Backdrop: String, CaseIterable {
        case none = "None", solid = "Solid", gradient = "Gradient", keep = "Keep backdrop"
    }

    let id = UUID()
    let original: ScreenshotLook?
    var name = ""
    var marks = ScreenshotLookMarks(
        ink: .init(rawValue: 0xFF1F51C6), width: 7, fill: .init(rawValue: 0x201F51C6),
        outline: .init(rawValue: 0xFFFFFFFF), outlineWidth: 2, numeral: .init(rawValue: 0xFFFFFFFF),
        foreground: nil, boxFill: nil, boxBorder: nil
    )
    var backdrop = Backdrop.gradient
    var first = ScreenshotLookColor(rawValue: 0xFFA8DBFF)
    var second = ScreenshotLookColor(rawValue: 0xFF9B83ED)
    var direction: CGFloat = 35
    var padding: CGFloat = 52
    var corners: CGFloat = 22
    var shadow: CGFloat = 14

    init(_ look: ScreenshotLook? = nil) {
        original = look
        guard let look else { return }
        name = look.name
        marks = look.style.marks
        let canvas = look.style.canvas
        padding = canvas.padding
        corners = canvas.corners
        shadow = canvas.shadow
        switch canvas.backdrop {
        case .none: backdrop = .none
        case .keep: backdrop = .keep
        case .solid(let color):
            backdrop = .solid
            first = color
        case .gradient(let start, let end, let degrees):
            backdrop = .gradient
            first = start
            second = end
            direction = CGFloat(degrees)
        }
    }

    var style: ScreenshotLookStyle {
        let paint: ScreenshotLookCanvas.Backdrop
        switch backdrop {
        case .none: paint = .none
        case .keep: paint = .keep
        case .solid: paint = .solid(first)
        case .gradient: paint = .gradient(first, second, Double(direction))
        }
        return ScreenshotLookStyle(marks: marks, canvas: .init(backdrop: paint, padding: padding, corners: corners, shadow: shadow))
    }

    @MainActor
    func save(to catalog: ScreenshotLookCatalog) throws {
        if let original {
            try catalog.saveEdit(original, name: name, style: style)
        } else {
            _ = try catalog.create(name: name, style: style)
        }
    }
}

private struct ScreenshotStyleEditor: View {
    enum Page: String, CaseIterable { case canvas = "Canvas", marks = "Marks", text = "Text" }

    let catalog: ScreenshotLookCatalog
    @State var draft: ScreenshotStyleDraft
    @State private var page = Page.canvas
    @State private var errorMessage: String?
    @FocusState private var nameFocused: Bool
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(spacing: 0) {
            VStack(spacing: 12) {
                HStack {
                    Text(draft.original == nil ? "New style" : "Edit style").font(.headline)
                    TextField("Style name", text: $draft.name, prompt: Text("e.g. Product docs"))
                        .textFieldStyle(.roundedBorder)
                        .focused($nameFocused)
                        .accessibilityLabel("Style name")
                }
                ScreenshotStyleSample(style: draft.style)
                    .frame(height: 180)
                Text(draft.backdrop == .keep
                     ? "The sample uses a neutral backdrop. Your current background stays in place."
                     : "This sample uses no screenshots. Styles never replace an image background.")
                    .settingsDescription()
                Picker("Style options", selection: $page) {
                    ForEach(Page.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .accessibilityLabel("Style options")
            }
            .padding([.horizontal, .top], 20)
            Form {
                switch page {
                case .canvas: canvasOptions
                case .marks: markOptions
                case .text: textOptions
                }
            }
            .formStyle(.grouped)
            Divider()
            HStack {
                if let errorMessage {
                    Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button("Save style") { save() }
                    .keyboardShortcut(.defaultAction)
            }
            .padding()
        }
        .frame(width: 552, height: 636)
        .onAppear { nameFocused = true }
    }

    @ViewBuilder private var canvasOptions: some View {
        SettingsFormSection {
            Picker("Backdrop", selection: $draft.backdrop) {
                ForEach(ScreenshotStyleDraft.Backdrop.allCases, id: \.self) { Text($0.rawValue).tag($0) }
            }
            if draft.backdrop == .solid || draft.backdrop == .gradient {
                ColorPicker("Backdrop color", selection: $draft.first.swatch)
            }
            if draft.backdrop == .gradient {
                ColorPicker("End color", selection: $draft.second.swatch)
                    .accessibilityLabel("Gradient end color")
                slider("Gradient direction", $draft.direction, 0...360, suffix: "°")
            }
        }
        SettingsFormSection {
            slider("Padding", $draft.padding, 0...160)
            slider("Corner radius", $draft.corners, 0...60)
            slider("Shadow", $draft.shadow, 0...40)
        }
    }

    private var markOptions: some View {
        SettingsFormSection {
            ColorPicker("Ink", selection: $draft.marks.ink.swatch)
            slider("Stroke width", $draft.marks.width, AnnotationStrokeMath.widthRange)
            LabeledContent("Shape fill") {
                HStack {
                    Button("None") { draft.marks.fill = ScreenshotLookColor(.clear) }
                        .disabled(draft.marks.fill.isClear)
                        .accessibilityLabel("Clear shape fill")
                    ColorPicker("Shape fill", selection: $draft.marks.fill.swatch)
                        .labelsHidden()
                        .accessibilityLabel("Shape fill color")
                }
            }
            ColorPicker("Arrow and line outline", selection: $draft.marks.outline.swatch)
            slider("Outline width", $draft.marks.outlineWidth, 0...20)
            ColorPicker("Counter numeral", selection: $draft.marks.numeral.swatch)
        }
    }

    private var textOptions: some View {
        SettingsFormSection("Override automatic colors", icon: "textformat",
                            footer: "Automatic text follows the ink or contrasts with the fill. Box colors apply only to visible fills and borders.") {
            overrideRow("Text", $draft.marks.foreground, initial: TextBoxStyle.ink)
            overrideRow("Box fill", $draft.marks.boxFill, initial: .white)
            overrideRow("Box border", $draft.marks.boxBorder, initial: draft.marks.ink.color)
        }
    }

    private func overrideRow(_ title: String, _ value: Binding<ScreenshotLookColor?>, initial: Color) -> some View {
        LabeledContent(title) {
            HStack {
                if let color = Binding<ScreenshotLookColor>(value) {
                    ColorPicker(title, selection: color.swatch)
                        .labelsHidden()
                        .accessibilityLabel("\(title) color")
                }
                Toggle("Override \(title.lowercased()) color", isOn: Binding(
                    get: { value.wrappedValue != nil },
                    set: { value.wrappedValue = $0 ? ScreenshotLookColor(initial) : nil }
                ))
                .labelsHidden()
                .accessibilityLabel("Override \(title.lowercased()) color")
            }
        }
    }

    private func slider(_ title: String, _ value: Binding<CGFloat>, _ range: ClosedRange<CGFloat>, suffix: String = " px") -> some View {
        SettingsSliderRow(
            title: title, value: Binding(get: { Double(value.wrappedValue) }, set: { value.wrappedValue = CGFloat($0) }),
            range: Double(range.lowerBound)...Double(range.upperBound), step: 1,
            valueText: Double(value.wrappedValue).formatted(.number.precision(.fractionLength(0...2))) + suffix
        )
    }

    private func save() {
        if draft.marks.boxFill?.isClear == true || draft.marks.boxBorder?.isClear == true {
            report("Choose a visible box color or turn off its override in Text.")
            return
        }
        do {
            try draft.save(to: catalog)
            dismiss()
        } catch {
            report(error.localizedDescription)
        }
    }

    private func report(_ message: String) {
        errorMessage = message
        AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
    }
}

private extension Binding where Value == ScreenshotLookColor {
    var swatch: Binding<Color> {
        Binding<Color>(get: { wrappedValue.color }, set: { wrappedValue = ScreenshotLookColor($0) })
    }
}

/// The preview has only a recipe, never a screenshot, wallpaper or live editor.
private struct ScreenshotStyleSample: View {
    let style: ScreenshotLookStyle

    var body: some View {
        let frame = ExportFrameLayout.make(imageSize: CGSize(width: 640, height: 320), padding: style.canvas.padding,
                                           preset: .original, horizontalAlignment: .center, verticalAlignment: .center)
        GeometryReader { proxy in
            let scale = min(proxy.size.width / frame.frameSize.width, proxy.size.height / frame.frameSize.height)
            ZStack {
                backdrop(size: frame.frameSize)
                Canvas { context, _ in
                    drawWindow(in: context)
                    drawMarks(in: context)
                }
                .frame(width: frame.imageRect.width, height: frame.imageRect.height)
                .clipShape(RoundedRectangle(cornerRadius: style.canvas.corners))
                .shadow(color: .black.opacity(0.25), radius: style.canvas.shadow)
            }
            .frame(width: frame.frameSize.width, height: frame.frameSize.height)
            .clipped()
            .scaleEffect(scale)
            .position(x: proxy.size.width / 2, y: proxy.size.height / 2)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Live preview: sample window with a highlight, arrow, text box and counter")
    }

    @ViewBuilder private func backdrop(size: CGSize) -> some View {
        switch style.canvas.backdrop {
        case .none: Color.clear
        case .keep: ScreenshotLookColor(rawValue: 0xFF697790).color
        case .solid(let color): color.color
        case .gradient(let first, let second, let direction):
            let points = ScreenshotGradientMath.endpoints(degrees: direction, width: size.width, height: size.height)
            LinearGradient(colors: [first.color, second.color], startPoint: points.start, endPoint: points.end)
        }
    }

    private func drawWindow(in context: GraphicsContext) {
        let bar = ScreenshotLookColor(rawValue: 0xFFE8EDF6).color
        let muted = ScreenshotLookColor(rawValue: 0xFFC0CADC).color
        let dark = ScreenshotLookColor(rawValue: 0xFF293650).color
        context.fill(Path(CGRect(x: 0, y: 0, width: 640, height: 320)), with: .color(.white))
        context.fill(Path(CGRect(x: 0, y: 0, width: 640, height: 50)), with: .color(bar))
        for x: CGFloat in [25, 48, 71] {
            context.fill(Path(ellipseIn: CGRect(x: x, y: 18, width: 14, height: 14)), with: .color(muted))
        }
        context.fill(Path(roundedRect: CGRect(x: 200, y: 14, width: 240, height: 22), cornerRadius: 11), with: .color(.white))
        context.draw(Text("Project files").font(.system(size: 34, weight: .bold)).foregroundColor(dark),
                     at: CGPoint(x: 44, y: 100), anchor: .leading)
        context.fill(Path(roundedRect: CGRect(x: 44, y: 139, width: 270, height: 10), cornerRadius: 5), with: .color(muted))
        context.fill(Path(roundedRect: CGRect(x: 44, y: 164, width: 192, height: 10), cornerRadius: 5), with: .color(bar))
        context.fill(Path(roundedRect: CGRect(x: 424, y: 96, width: 154, height: 60), cornerRadius: 12), with: .color(dark))
        context.draw(Text("Share").font(.system(size: 29, weight: .semibold)).foregroundColor(.white), at: CGPoint(x: 501, y: 126))
    }

    private func drawMarks(in context: GraphicsContext) {
        let marks = style.marks
        let ink = marks.ink.color
        let shape = Path(roundedRect: CGRect(x: 406, y: 78, width: 190, height: 96), cornerRadius: 20)
        context.fill(shape, with: .color(marks.fill.color))
        context.stroke(shape, with: .color(ink), lineWidth: marks.width)

        let outline = ArrowGeometry.build(start: CGPoint(x: 334, y: 246), end: CGPoint(x: 402, y: 178),
                                          width: marks.width, options: .classic, startCap: .round, join: .round)
        let arrow = Path(outline.path)
        context.fill(arrow, with: .color(ink))
        if marks.outlineWidth > 0 {
            var outside = context
            outside.clip(to: arrow, options: .inverse)
            outside.stroke(arrow, with: .color(marks.outline.color), style: StrokeStyle(lineWidth: marks.outlineWidth * 2, lineJoin: .round))
        }
        context.fill(Path(ellipseIn: CGRect(x: 42, y: 211, width: 70, height: 70)), with: .color(ink))
        let counter = Text("1").font(.system(size: 70 * numberCircleFontRatio, weight: .bold, design: .rounded))
            .foregroundColor(marks.numeral.color)
        context.draw(counter, at: CGPoint(x: 77, y: 246))

        let starter = TextBoxStyle.resolved(.outline, currentTextColor: ink, key: ink, fontSize: 30)
        let paint = marks.textPaint(on: starter.style, shape: nil, overrides: [], fontSize: 30, imageWidth: 800)
        let content = CGRect(x: 148, y: 226, width: 144, height: 40)
        let box = TextBoxStyle.decoratedRect(for: content, scale: 1, style: paint.style)
        let path = Path(roundedRect: box, cornerRadius: paint.style.cornerRadius)
        context.fill(path, with: .color(paint.style.backgroundColor))
        context.stroke(path, with: .color(paint.style.borderColor), lineWidth: paint.style.borderWidth)
        context.draw(Text("Start here").font(.system(size: 30, weight: .bold)).foregroundColor(paint.color),
                     at: CGPoint(x: content.midX, y: content.midY))
    }
}
