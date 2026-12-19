import SwiftUI

struct ScreenshotStyleSettings: View {
    @ObservedObject var catalog: ScreenshotLookCatalog
    @ObservedObject private var windows = SettingsWindowManager.shared
    @FocusState private var focusedRow: String?

    static func focusTarget(for request: SettingsWindowManager.StyleFocusRequest) -> String {
        ScreenshotLookCatalog.shared.looks.first { $0.id == request.styleID }?.id.uuidString ?? "new-style"
    }

    @State private var draft: ScreenshotStyleDraft?
    @State private var deleting: ScreenshotLook?
    @State private var errorMessage: String?

    var body: some View {
        SettingsFormSection("Styles", icon: "paintpalette",
                            footer: "Choose a style in the screenshot editor to apply it to the canvas and your next mark.") {
            SettingsActionRow(title: catalog.looks.isEmpty ? "Create your first style" : "Saved styles") {
                Button("New style…") { draft = ScreenshotStyleDraft() }
                    .focused($focusedRow, equals: "new-style")
                    .disabled(errorMessage != nil)
            }
            .id("new-style")
            ForEach(catalog.looks) { look in
                LabeledContent {
                    HStack {
                        Button("Edit…") { draft = ScreenshotStyleDraft(look) }
                            .focused($focusedRow, equals: look.id.uuidString)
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
                .id(look.id.uuidString)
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
        .onChange(of: windows.styleFocusRequest, initial: true) { _, request in
            guard let request else { return }
            DispatchQueue.main.async {
                guard windows.styleFocusRequest == request else { return }
                if draft == nil { focusedRow = Self.focusTarget(for: request) }
                windows.styleFocusRequest = nil
            }
        }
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

@MainActor
struct ScreenshotStyleDraft: Identifiable {
    let id = UUID()
    let original: ScreenshotLook?
    let inspector: ScreenshotEditorViewModel
    var name: String
    var style: ScreenshotLookStyle { inspector.lookStyle }

    static let starter = ScreenshotLookStyle(
        marks: .init(ink: .init(rawValue: 0xFF1F51C6), width: 7, fill: .init(rawValue: 0x201F51C6),
                     outline: .init(.white), outlineWidth: 2, numeral: .init(.white)),
        canvas: .init(backdrop: .gradient(.init(rawValue: 0xFFA8DBFF), .init(rawValue: 0xFF9B83ED), 35),
                      padding: 52, corners: 22, shadow: 14)
    )

    init(_ look: ScreenshotLook? = nil) {
        original = look
        name = look?.name ?? ""
        inspector = ScreenshotEditorViewModel(style: look?.style ?? Self.starter)
    }

    func save(to catalog: ScreenshotLookCatalog) throws {
        if let original { try catalog.saveEdit(original, name: name, style: style) }
        else { _ = try catalog.create(name: name, style: style) }
    }
}

private struct ScreenshotStyleEditor: View {
    let catalog: ScreenshotLookCatalog
    @State var draft: ScreenshotStyleDraft
    @State private var errorMessage: String?
    @FocusState private var nameFocused: Bool
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(spacing: 16) {
            HStack {
                Text(draft.original == nil ? "New style" : "Edit style").font(.headline)
                TextField("Style name", text: $draft.name, prompt: Text("e.g. Product docs"))
                    .textFieldStyle(.roundedBorder)
                    .focused($nameFocused)
                    .accessibilityLabel("Style name")
            }
            if let original = draft.original, original.style.tools == nil {
                Text("Saving adds defaults for every tool to this older style.").settingsDescription()
            }
            ScreenshotStyleWorkspace(inspector: draft.inspector)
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
            }
        }
        .padding(20)
        .frame(minWidth: 520, idealWidth: 768, maxWidth: 960, minHeight: 520, idealHeight: 620, maxHeight: 840)
        .onAppear { nameFocused = true }
    }

    private func save() {
        do {
            try draft.save(to: catalog)
            dismiss()
        } catch {
            errorMessage = error.localizedDescription
            AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
        }
    }
}

private struct ScreenshotStyleWorkspace: View {
    @ObservedObject var inspector: ScreenshotEditorViewModel
    @FocusState private var textFocus: Bool
    @State private var emojiFocus = false

    private var title: String {
        if let shape = inspector.inspectorShapeKind { return shape.label }
        if let callout = inspector.inspectorCalloutShape { return "Callout: \(callout.label)" }
        return inspector.selectedTool == .background ? "Canvas" : inspector.selectedTool.label
    }

    var body: some View {
        GeometryReader { geometry in
            let wide = geometry.size.width >= 640
            let layout = wide ? AnyLayout(HStackLayout(alignment: .top, spacing: 20))
                              : AnyLayout(VStackLayout(spacing: 12))
            layout {
                VStack(spacing: 12) {
                    ScreenshotStyleSample(editor: inspector, title: title)
                        .frame(maxWidth: .infinity, maxHeight: wide ? .infinity : 145)
                    if wide {
                        Text("Sample window only. Styles never replace image backgrounds.")
                            .settingsDescription()
                    }
                    toolPicker(wide: wide)
                }
                .frame(maxWidth: .infinity)
                VStack(alignment: .leading, spacing: 10) {
                    Text(title).font(.headline).accessibilityAddTraits(.isHeader)
                    ScrollView {
                        ScreenshotPropertyInspector(viewModel: inspector, selectedTextDraft: .constant(""),
                                                    isEmojiTextEntryFocused: $emojiFocus, textFocus: $textFocus)
                            .padding(6)
                    }
                    .id(inspector.selectedTool.toolbarTool)
                }
                .frame(width: wide ? 300 : nil)
            }
        }
    }

    private func toolPicker(wide: Bool) -> some View {
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 4), count: wide ? 4 : 6), spacing: 4) {
            ForEach(EditTool.toolbarTools.filter { $0 != .move && $0 != .crop }, id: \.self) { tool in
                let selected = inspector.selectedTool.toolbarTool == tool
                Button {
                    if tool == .shape { inspector.selectShapeTool() }
                    else { inspector.selectedTool = tool }
                } label: {
                    ScreenshotToolTile(tool: tool, shape: inspector.toolbarShapeKind, isSelected: selected,
                                       title: tool == .background ? "Canvas" : tool.label)
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Style tools")
    }
}

struct ScreenshotStyleSample: View {
    @ObservedObject var editor: ScreenshotEditorViewModel
    let title: String
    private struct Request: Equatable {
        var style: ScreenshotLookStyle
        var tool: EditTool
        var shape: ShapeKind?
        var callout: CalloutShape?
    }
    @State private var preview: CGImage?

    static let window: NSImage? = {
        let renderer = ImageRenderer(content: Canvas { context, _ in
            context.scaleBy(x: 1.25, y: 1.25)
            drawWindow(in: context)
        }.frame(width: 800, height: 400))
        return renderer.nsImage
    }()

    var body: some View {
        let request = Request(style: editor.lookStyle, tool: editor.selectedTool,
                              shape: editor.inspectorShapeKind, callout: editor.inspectorCalloutShape)
        Group {
            if let preview {
                Image(decorative: preview, scale: 1).resizable().scaledToFit()
                    .accessibilityElement().accessibilityLabel("Live preview: \(title) on a sample window")
            } else {
                Text("Could not preview \(title). Try a different size.").foregroundStyle(.secondary)
            }
        }
        .onChange(of: request, initial: true) { _, value in
            preview = Self.window.flatMap {
                ScreenshotEditorViewModel(style: value.style).renderStyleSample(on: $0, tool: value.tool,
                                                                               shape: value.shape, callout: value.callout)
            }
        }
    }

    private static func drawWindow(in context: GraphicsContext) {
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
}
