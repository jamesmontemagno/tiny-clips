import SwiftUI

extension Color {
    /// `#RRGGBB` as an sRGB color. Black for anything else.
    init(studioHex hex: String) {
        let digits = hex.hasPrefix("#") ? String(hex.dropFirst()) : hex
        guard digits.count == 6, let rgb = UInt32(digits, radix: 16) else {
            self = .black
            return
        }
        self.init(.sRGB, red: Double((rgb >> 16) & 0xFF) / 255, green: Double((rgb >> 8) & 0xFF) / 255,
                  blue: Double(rgb & 0xFF) / 255, opacity: 1)
    }
}

/// A picture of a Studio style on sample content. It is an illustration drawn with SwiftUI, not the
/// video renderer: the numbers (rects, radii, shadows, mark boxes, ring and caption sizes) come from
/// `StudioStyleSampleLayout`, which uses the same code a video does.
struct StudioStyleSample: View {
    let name: String
    let style: StudioStyle
    @State private var layout: StudioStyleSampleLayout

    init(name: String, style: StudioStyle) {
        self.name = name
        self.style = style
        _layout = State(initialValue: StudioStyleSampleLayout(style: style))
    }

    static func summary(of style: StudioStyle) -> String {
        let background = style.canvas.background
        let backdrop: String
        switch background.style {
        case .none: backdrop = "black background"
        case .solid: backdrop = "solid background"
        default: backdrop = "gradient background"
        }
        return "\(backdrop), \(StudioEditorModel.aspectName(style.canvas.aspect)) frame, \(StudioEditorModel.shapeName(style.camera.shape).lowercased()) camera, \(style.captions.position.rawValue) captions"
    }

    var body: some View {
        VStack(spacing: 8) {
            Canvas { context, size in
                Self.draw(layout, in: &context, size: size)
            }
            .aspectRatio(max(0.1, layout.size.width / max(1, layout.size.height)), contentMode: .fit)
            .clipShape(RoundedRectangle(cornerRadius: 6))
            .overlay(RoundedRectangle(cornerRadius: 6).stroke(.separator))
            .accessibilityHidden(true)
            Text("An illustration with sample content. Your video uses these exact values.")
                .settingsDescription()
        }
        .onChange(of: style) { _, value in layout = StudioStyleSampleLayout(style: value) }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Sample of \(name.isEmpty ? "this style" : name)")
        .accessibilityValue(Self.summary(of: style))
    }

    // MARK: - Drawing

    static func draw(_ layout: StudioStyleSampleLayout, in context: inout GraphicsContext, size: CGSize) {
        guard layout.canvas.width > 0, layout.canvas.height > 0 else { return }
        let scale = size.width / layout.canvas.width
        context.scaleBy(x: scale, y: scale)
        let canvas = CGRect(x: 0, y: 0, width: layout.canvas.width, height: layout.canvas.height)
        drawBackdrop(layout, canvas: canvas, in: &context)
        if let screen = layout.screen { drawScreen(screen, in: &context) }
        if let camera = layout.camera, camera.visible { drawCamera(camera, layout: layout, in: &context) }
        if let ring = layout.clickRing { drawRing(ring, color: layout.style.clicks.color, in: &context) }
        for mark in [layout.shape, layout.arrow, layout.callout, layout.text].compactMap({ $0 }) {
            drawMark(mark, in: &context)
        }
        drawCaption(layout.caption, canvas: canvas, in: &context)
    }

    private static func rect(_ value: StudioRect) -> CGRect {
        CGRect(x: value.x, y: value.y, width: value.width, height: value.height)
    }

    private static func point(_ value: StudioAnnotationPoint) -> CGPoint { CGPoint(x: value.x, y: value.y) }

    private static func drawBackdrop(_ layout: StudioStyleSampleLayout, canvas: CGRect, in context: inout GraphicsContext) {
        let background = layout.style.canvas.background
        let path = Path(canvas)
        switch background.style {
        case .none:
            context.fill(path, with: .color(.black))
        case .solid:
            context.fill(path, with: .color(Color(studioHex: background.primary)))
        default:
            let ends = StudioRenderGeometry.gradientEndpoints(renderSize: canvas.size, directionDegrees: background.gradientDirectionDegrees)
            // The renderer's y axis points up and this one points down.
            let start = CGPoint(x: ends.start.x, y: canvas.height - ends.start.y)
            let end = CGPoint(x: ends.end.x, y: canvas.height - ends.end.y)
            context.fill(path, with: .linearGradient(
                Gradient(colors: [Color(studioHex: background.primary), Color(studioHex: background.secondary ?? background.primary)]),
                startPoint: start, endPoint: end
            ))
        }
    }

    private static func drawScreen(_ screen: StudioResolvedScreen, in context: inout GraphicsContext) {
        let frame = rect(screen.rect)
        let card = Path(roundedRect: frame, cornerRadius: screen.cornerRadius, style: .continuous)
        context.drawLayer { layer in
            layer.addFilter(.shadow(color: .black.opacity(screen.shadow.opacity), radius: screen.shadow.blur / 2, x: 0, y: screen.shadow.offsetY))
            layer.fill(card, with: .color(.white))
        }
        context.drawLayer { layer in
            layer.clip(to: card)
            let unit = frame.width / 640
            layer.translateBy(x: frame.minX, y: frame.minY)
            layer.scaleBy(x: unit, y: unit)
            let height = frame.height / unit
            let bar = Color(red: 0.91, green: 0.93, blue: 0.96)
            let muted = Color(red: 0.75, green: 0.79, blue: 0.86)
            let dark = Color(red: 0.16, green: 0.21, blue: 0.31)
            layer.fill(Path(CGRect(x: 0, y: 0, width: 640, height: 40)), with: .color(bar))
            for x: CGFloat in [20, 38, 56] {
                layer.fill(Path(ellipseIn: CGRect(x: x, y: 14, width: 12, height: 12)), with: .color(muted))
            }
            layer.fill(Path(roundedRect: CGRect(x: 160, y: 10, width: 320, height: 20), cornerRadius: 10), with: .color(.white))
            layer.fill(Path(roundedRect: CGRect(x: 40, y: 70, width: 220, height: 24), cornerRadius: 6), with: .color(dark))
            layer.fill(Path(roundedRect: CGRect(x: 40, y: 110, width: 300, height: 10), cornerRadius: 5), with: .color(muted))
            layer.fill(Path(roundedRect: CGRect(x: 40, y: 134, width: 220, height: 10), cornerRadius: 5), with: .color(bar))
            layer.fill(Path(roundedRect: CGRect(x: 40, y: max(160, height - 120), width: 560, height: 70), cornerRadius: 10), with: .color(bar))
        }
    }

    private static func drawCamera(_ camera: StudioResolvedCamera, layout: StudioStyleSampleLayout, in context: inout GraphicsContext) {
        let frame = rect(camera.rect)
        let radius = camera.shape == .squircle ? min(frame.width, frame.height) * 0.4 : camera.cornerRadius
        let shape = Path(roundedRect: frame, cornerRadius: radius, style: .continuous)
        context.drawLayer { layer in
            layer.addFilter(.shadow(color: .black.opacity(camera.shadow.opacity), radius: camera.shadow.blur / 2, x: 0, y: camera.shadow.offsetY))
            layer.fill(shape, with: .color(Color(white: 0.55)))
        }
        context.drawLayer { layer in
            layer.clip(to: shape)
            layer.fill(Path(frame), with: .linearGradient(
                Gradient(colors: [Color(red: 0.62, green: 0.68, blue: 0.78), Color(red: 0.4, green: 0.46, blue: 0.58)]),
                startPoint: CGPoint(x: frame.minX, y: frame.minY), endPoint: CGPoint(x: frame.maxX, y: frame.maxY)
            ))
            let head = frame.width * 0.28
            layer.fill(Path(ellipseIn: CGRect(x: frame.midX - head / 2, y: frame.minY + frame.height * 0.2, width: head, height: head)),
                       with: .color(.white.opacity(0.85)))
            layer.fill(Path(ellipseIn: CGRect(x: frame.midX - frame.width * 0.3, y: frame.minY + frame.height * 0.58,
                                              width: frame.width * 0.6, height: frame.height * 0.6)),
                       with: .color(.white.opacity(0.85)))
        }
        if camera.borderWidth > 0 {
            let inset = camera.borderWidth / 2
            context.stroke(Path(roundedRect: frame.insetBy(dx: inset, dy: inset), cornerRadius: max(0, radius - inset), style: .continuous),
                           with: .color(Color(studioHex: layout.style.camera.borderColor)), lineWidth: camera.borderWidth)
        }
    }

    private static func drawRing(_ ring: StudioRenderClickRing, color: String, in context: inout GraphicsContext) {
        let r = ring.radius
        context.stroke(Path(ellipseIn: CGRect(x: ring.center.x - r, y: ring.center.y - r, width: r * 2, height: r * 2)),
                       with: .color(Color(studioHex: color).opacity(ring.opacity)), lineWidth: ring.strokeWidth)
    }

    private static func drawMark(_ mark: StudioStyleSampleLayout.Mark, in context: inout GraphicsContext) {
        let resolved = mark.resolved
        let fill = Color(studioHex: resolved.fill).opacity(resolved.opacity)
        switch resolved.kind {
        case StudioAnnotationKind.arrow:
            let tail = point(resolved.tail), base = point(resolved.headBase), tip = point(resolved.anchor)
            if resolved.hasShaft {
                var shaft = Path()
                shaft.move(to: tail)
                shaft.addLine(to: base)
                context.stroke(shaft, with: .color(fill), style: StrokeStyle(lineWidth: resolved.stroke, lineCap: .round))
            }
            let dx = tip.x - base.x, dy = tip.y - base.y
            let length = max(0.0001, (dx * dx + dy * dy).squareRoot())
            let nx = -dy / length * resolved.halfWidth, ny = dx / length * resolved.halfWidth
            var head = Path()
            head.move(to: tip)
            head.addLine(to: CGPoint(x: base.x + nx, y: base.y + ny))
            head.addLine(to: CGPoint(x: base.x - nx, y: base.y - ny))
            head.closeSubpath()
            context.fill(head, with: .color(fill))
        case StudioAnnotationKind.callout, StudioAnnotationKind.text:
            guard let layout = mark.box else { return }
            let box = rect(layout.box)
            let boxFill = fill.opacity(resolved.fillOpacity)
            context.fill(Path(roundedRect: box, cornerRadius: resolved.radius), with: .color(boxFill))
            if let pointer = layout.pointer {
                var tail = Path()
                tail.move(to: point(pointer.a))
                tail.addLine(to: point(resolved.anchor))
                tail.addLine(to: point(pointer.b))
                tail.closeSubpath()
                context.fill(tail, with: .color(boxFill))
            }
            context.draw(Text(resolved.text).font(.system(size: resolved.font, weight: .semibold))
                .foregroundColor(Color(studioHex: resolved.textColor)),
                         at: CGPoint(x: layout.textRect.x + layout.textRect.width / 2, y: layout.textRect.y + layout.textRect.height / 2))
        default:
            let frame = rect(resolved.rect)
            let path = resolved.kind == StudioAnnotationKind.ellipse
                ? Path(ellipseIn: frame)
                : Path(roundedRect: frame, cornerRadius: resolved.radius)
            if !resolved.shapeFill.isEmpty {
                context.fill(path, with: .color(Color(studioHex: resolved.shapeFill).opacity(resolved.shapeFillOpacity * resolved.opacity)))
            }
            context.stroke(path, with: .color(fill), lineWidth: resolved.stroke)
        }
    }

    private static func drawCaption(_ caption: StudioStyleSampleLayout.Caption, canvas: CGRect, in context: inout GraphicsContext) {
        let style = caption.style
        func color(_ paint: StudioCaptionPaint) -> Color {
            Color(.sRGB, red: Double(paint.red) / 255, green: Double(paint.green) / 255, blue: Double(paint.blue) / 255, opacity: paint.opacity)
        }
        let font = Font.system(size: style.textHeight, weight: style.isBold ? .heavy : .medium)
        let center = CGPoint(x: canvas.midX, y: caption.top + style.textHeight / 2)
        let label = StudioStyleSampleLayout.captionText
        if style.panel.opacity > 0 {
            let width = min(canvas.width * 0.9, Double(label.count) * style.textHeight * 0.55) + style.panelReach * 2
            let panel = CGRect(x: center.x - width / 2, y: caption.top - style.panelReach,
                               width: width, height: style.textHeight + style.panelReach * 2)
            context.fill(Path(roundedRect: panel, cornerRadius: style.panelReach * 1.5), with: .color(color(style.panel)))
        }
        func text(_ paint: StudioCaptionPaint) -> Text { Text(label).font(font).foregroundColor(color(paint)) }
        if style.shadow.opacity > 0 {
            context.draw(text(style.shadow), at: CGPoint(x: center.x + style.shadowOffset, y: center.y + style.shadowOffset))
        }
        if style.outline.opacity > 0, style.outlineWidth > 0 {
            let w = style.outlineWidth
            for (dx, dy) in [(-w, -w), (w, -w), (-w, w), (w, w), (0, -w), (0, w), (-w, 0), (w, 0)] {
                context.draw(text(style.outline), at: CGPoint(x: center.x + dx, y: center.y + dy))
            }
        }
        context.draw(text(style.text), at: center)
    }
}
