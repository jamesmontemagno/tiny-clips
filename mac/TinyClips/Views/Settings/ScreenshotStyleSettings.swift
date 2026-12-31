import SwiftUI

struct ScreenshotStyleSettings: View {
    @ObservedObject var catalog: ScreenshotLookCatalog
    @ObservedObject private var windows = SettingsWindowManager.shared
    @FocusState private var focusedRow: String?

    static func focusTarget(for request: SettingsWindowManager.StyleFocusRequest) -> String {
        ScreenshotLookCatalog.shared.looks.first { $0.id == request.styleID }?.id.uuidString ?? "new-style"
    }

    @State private var draft: ScreenshotStyleDraft?
    @State private var renaming: ScreenshotLook?
    @State private var deleting: ScreenshotLook?
    @State private var errorMessage: String?

    var body: some View {
        SettingsFormSection(L10n.text("SearchScreenshotStyles"), searchID: "SearchScreenshotStyles", icon: "camera",
                            footer: L10n.text("SavedStyleScreenshotHelp")) {
            StyleListHeaderRow(count: catalog.looks.count) {
                Button(L10n.text("SavedStyleNewAction")) { draft = ScreenshotStyleDraft() }
                    .accessibilityLabel(L10n.text("SavedStyleNewScreenshot"))
                    .focused($focusedRow, equals: "new-style")
            }
            .disabled(errorMessage != nil)
            .id("new-style")
            if catalog.looks.isEmpty && errorMessage == nil {
                StyleListEmptyRow(message: L10n.text("SavedStyleScreenshotEmpty"))
            }
            ForEach(catalog.looks) { look in
                StyleListRow(
                    name: look.name,
                    detail: StyleSummary.text(for: look.style),
                    isEnabled: errorMessage == nil,
                    focus: $focusedRow,
                    focusID: look.id.uuidString,
                    onEdit: { draft = ScreenshotStyleDraft(look) },
                    onRename: { renaming = look },
                    onDuplicate: { run { _ = try catalog.duplicate(look) } },
                    onDelete: { deleting = look }
                ) {
                    ScreenshotLookPreview(style: look.style)
                }
                .id(look.id.uuidString)
            }
            if let errorMessage {
                StyleListErrorRow(message: errorMessage, reload: reload)
            }
        }
        .onAppear { reload() }
        .onChange(of: windows.styleFocusRequest, initial: true) { _, request in
            guard let request, request.kind == .screenshot else { return }
            DispatchQueue.main.async {
                guard windows.styleFocusRequest == request else { return }
                if draft == nil { focusedRow = Self.focusTarget(for: request) }
                windows.styleFocusRequest = nil
            }
        }
        .sheet(item: $draft, onDismiss: reload) { value in
            ScreenshotStyleEditor(catalog: catalog, draft: value)
        }
        .sheet(item: $renaming) { look in
            StudioStyleNameSheet(title: L10n.text("SavedStyleRenameTitle"), confirmTitle: L10n.text("SavedStyleRename"), name: look.name) { name in
                try catalog.rename(look, to: name)
            }
        }
        .confirmationDialog(
            L10n.format("SavedStyleDeleteQuestion", deleting?.name ?? ""),
            isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
            titleVisibility: .visible, presenting: deleting
        ) { look in
            Button(L10n.text("EditorLabelDeleteStyle"), role: .destructive) {
                run { try catalog.delete(look) }
            }
            Button(L10n.text("EditorCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: { _ in
            Text(L10n.text("SavedStyleScreenshotDeleteHelp"))
        }
    }

    private func run(_ work: () throws -> Void) {
        do { try work() } catch { report(error) }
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
        let message = SavedStyleError.message(error)
        errorMessage = message
        AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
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
        canvas: .init(backdrop: .gradient(.init(rawValue: 0xFFA8DBFF), .init(rawValue: 0xFF9B83ED), 35),
                      padding: 52, corners: 22, shadow: 14, layout: .init()),
        tools: ScreenshotToolStyles(marks: .init(ink: .init(rawValue: 0xFF1F51C6), width: 7,
                     fill: .init(rawValue: 0x201F51C6), outline: .init(.white), outlineWidth: 2, numeral: .init(.white)))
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
                Text(draft.original == nil ? L10n.text("SavedStyleNew") : L10n.text("SavedStyleEdit")).font(.headline)
                TextField(L10n.text("EditorLabelStyleName"), text: $draft.name, prompt: Text(L10n.text("SavedStyleDocsExample")))
                    .textFieldStyle(.roundedBorder)
                    .focused($nameFocused)
                    .accessibilityLabel(L10n.text("EditorLabelStyleName"))
            }
            ScreenshotStyleWorkspace(inspector: draft.inspector)
            Divider()
            HStack {
                if let errorMessage {
                    Text(errorMessage).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
                Spacer()
                Button(L10n.text("EditorCancel"), role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("EditorLabelSaveStyle"), action: save)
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
            let message = SavedStyleError.message(error)
            errorMessage = message
            AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
        }
    }
}

private struct ScreenshotStyleWorkspace: View {
    @ObservedObject var inspector: ScreenshotEditorViewModel
    @FocusState private var textFocus: Bool
    @State private var emojiFocus = false

    private var title: String {
        if let shape = inspector.inspectorShapeKind { return shape.label }
        if let callout = inspector.inspectorCalloutShape { return L10n.format("SavedStyleCalloutName", StyleSummary.calloutShape(callout)) }
        return inspector.selectedTool == .background ? L10n.text("StudioCanvas") : inspector.selectedTool.label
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
                        Text(L10n.text("SavedStyleSampleHelp"))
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
            ForEach(EditTool.toolbarTools.filter { $0 != .move && $0 != .crop && $0 != .spotlight }, id: \.self) { tool in
                let selected = inspector.selectedTool.toolbarTool == tool
                Button {
                    if tool == .shape { inspector.selectShapeTool() }
                    else { inspector.selectedTool = tool }
                } label: {
                    ScreenshotToolTile(tool: tool, shape: inspector.toolbarShapeKind, isSelected: selected,
                                       title: tool == .background ? L10n.text("StudioCanvas") : tool.label)
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.text("SavedStyleTools"))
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

    /// A fixed, opaque sample makes the clip and shadow easy to see without accessing user images.
    static let image: CGImage? = {
        let renderer = ImageRenderer(content: Canvas { context, size in
            let sky = Gradient(colors: [Color(red: 0.26, green: 0.36, blue: 0.75),
                                        Color(red: 0.98, green: 0.68, blue: 0.52)])
            context.fill(Path(CGRect(origin: .zero, size: size)),
                         with: .linearGradient(sky, startPoint: .zero, endPoint: CGPoint(x: 0, y: 170)))
            context.fill(Path(ellipseIn: CGRect(x: 215, y: 48, width: 56, height: 56)), with: .color(.white))
            var hills = Path()
            hills.move(to: CGPoint(x: 0, y: 155))
            hills.addCurve(to: CGPoint(x: 320, y: 104), control1: CGPoint(x: 135, y: 8), control2: CGPoint(x: 170, y: 218))
            hills.addLine(to: CGPoint(x: 320, y: 200))
            hills.addLine(to: CGPoint(x: 0, y: 200))
            hills.closeSubpath()
            context.fill(hills, with: .color(ScreenshotLookColor(rawValue: 0xFF293650).color))
        }.frame(width: 320, height: 200))
        return renderer.cgImage
    }()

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
                    .accessibilityElement().accessibilityLabel(L10n.format("SavedStylePreviewTool", title))
            } else {
                Text(L10n.format("SavedStylePreviewFailed", title)).foregroundStyle(.secondary)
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
        context.draw(Text(L10n.text("SavedStyleProjectFiles")).font(.system(size: 34, weight: .bold)).foregroundColor(dark),
                     at: CGPoint(x: 44, y: 100), anchor: .leading)
        context.fill(Path(roundedRect: CGRect(x: 44, y: 139, width: 270, height: 10), cornerRadius: 5), with: .color(muted))
        context.fill(Path(roundedRect: CGRect(x: 44, y: 164, width: 192, height: 10), cornerRadius: 5), with: .color(bar))
        context.fill(Path(roundedRect: CGRect(x: 424, y: 96, width: 154, height: 60), cornerRadius: 12), with: .color(dark))
        let share = Text(L10n.text("EditorLabelShare")).foregroundColor(.white)
        let width = context.resolve(share.font(.system(size: 29, weight: .semibold))).measure(in: CGSize(width: 640, height: 60)).width
        let shareSize = 29 * min(1, 136 / max(width, 1))
        context.draw(share.font(.system(size: shareSize, weight: .semibold)), at: CGPoint(x: 501, y: 126))
    }
}
