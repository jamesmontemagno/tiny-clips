import AppKit
import Darwin
import ImageIO
import SwiftUI

/// Parses `editor.annotate` annotations into the screenshot editor's own annotation model, so
/// the result renders exactly like an edit made in the editor.
enum AutomationAnnotations {
    static let maximumCount = 500
    /// Editor text sizes are relative to an 800-pixel-wide image. Stroke widths are image pixels.
    static let editorTextReferenceWidth: CGFloat = 800
    /// #E5342E, the same default the Windows agent uses.
    static let calloutKeyColor = Color(nsColor: NSColor(srgbRed: 229 / 255, green: 52 / 255, blue: 46 / 255, alpha: 1))

    private static let allowedKeys: Set<String> = [
        "type", "bounds", "points", "text", "color", "textColor", "fillColor",
        "lineWidth", "fontSize", "redactionLevel", "redactionStyle", "emoji",
        "pointerStyle", "opacity", "shadow", "calloutShape", "pointerWidth", "cornerRadius", "padding", "zoom", "glassOptics",
        "starPoints", "starInnerRatio", "polygonSides", "style", "strokeGradient", "fillGradient",
        "spotlightShape", "spotlightColor", "spotlightOpacity", "spotlightIncludeBackground",
    ]
    private static let imageKeys: Set<String> = ["type", "bounds", "imagePath", "rotationDegrees", "opacity", "cornerRadius", "dropShadow"]

    /// Validates every annotation against `imagePixelSize` and returns editor annotations in
    /// normalized coordinates. Agent sizes (`lineWidth`, `fontSize`) are image pixels.
    static func parse(_ value: Any?, imagePixelSize: CGSize) throws -> [ScreenshotAnnotation] {
        guard imagePixelSize.width >= 1, imagePixelSize.height >= 1 else {
            throw AutomationError(.invalidParams, "The image has no pixels.")
        }
        guard let items = value as? [Any], !items.isEmpty else {
            throw AutomationError(.invalidParams, "annotations must be a non-empty array.")
        }
        guard items.count <= maximumCount else {
            throw AutomationError(.invalidParams, "annotations can have at most \(maximumCount) items.")
        }
        var nextNumber = 1
        let annotations: [ScreenshotAnnotation] = try items.enumerated().map { index, item in
            guard let object = item as? [String: Any] else {
                throw AutomationError(.invalidParams, "annotations[\(index)] must be an object.")
            }
            return try parseAnnotation(object, index: index, imagePixelSize: imagePixelSize, nextNumber: &nextNumber)
        }
        if annotations.filter({ $0.tool == .spotlight }).count > 1 {
            throw AutomationError(.invalidParams, "annotations can have at most one spotlight.")
        }
        return annotations
    }

    static func gradient(_ object: [String: Any], _ key: String, in path: String,
                         supported: Bool = true, canClear: Bool = false) throws -> MarkGradient? {
        guard let value = object[key] else { return nil }
        guard supported else { throw AutomationError(.invalidParams, "\(path).\(key) is not supported on this kind of mark.") }
        if canClear, value is NSNull { return nil }
        guard let fields = value as? [String: Any], fields.keys.allSatisfy({ ["start", "end", "angle"].contains($0) }),
              JSONSerialization.isValidJSONObject(fields),
              let paint = try? JSONDecoder().decode(MarkGradient.self, from: JSONSerialization.data(withJSONObject: fields)) else {
            throw AutomationError(.invalidParams, "\(path).\(key) needs start and end colors (#RRGGBB) and an optional angle from 0 to 360 degrees.")
        }
        return paint
    }

    private static func parseAnnotation(
        _ object: [String: Any],
        index: Int,
        imagePixelSize size: CGSize,
        nextNumber: inout Int
    ) throws -> ScreenshotAnnotation {
        let label = "annotations[\(index)]"
        func fail(_ message: String) -> AutomationError {
            AutomationError(.invalidParams, "\(label).\(message)")
        }
        guard let type = object["type"] as? String else { throw fail("type is required.") }
        let keys = type == "image" ? imageKeys : allowedKeys
        if let unknown = object.keys.sorted().first(where: { !keys.contains($0) }) {
            throw fail("\(unknown) is not a known field.")
        }

        let tool: EditTool
        switch type {
        case "rectangle": tool = .rectangle
        case "ellipse": tool = .circle
        case "arrow": tool = .arrow
        case "line": tool = .line
        case "pen": tool = .pencil
        case "text": tool = .text
        case "callout": tool = .callout
        case "number": tool = .number
        case "emoji": tool = .emoji
        case "image": tool = .image
        case "redact": tool = .blur
        case "pointer": tool = .pointer
        case "magnify": tool = .magnify
        case "spotlight": tool = .spotlight
        case "star", "triangle", "diamond", "polygon", "heart", "checkmark", "xmark": tool = .shape
        default:
            throw fail("type must be rectangle, ellipse, star, triangle, diamond, polygon, heart, checkmark, xmark, arrow, line, pen, text, callout, number, emoji, image, redact, pointer, magnify, or spotlight.")
        }

        let bounds = try parseBounds(object["bounds"], imagePixelSize: size, label: label)
        let isLinear = tool == .arrow || tool == .line || tool == .pencil
        if !isLinear, bounds.width <= 0 || bounds.height <= 0 {
            throw fail("bounds width and height must be greater than 0 for \(type).")
        }

        var points = try parsePoints(object["points"], imagePixelSize: size, label: label)
        switch tool {
        case .callout:
            guard points.count == 1 else { throw fail("points must contain exactly one pointer tip for callout.") }
        case .pencil:
            guard points.count >= 2 else { throw fail("points needs at least 2 points for pen.") }
        case .arrow, .line:
            if points.isEmpty {
                guard bounds.width > 0 || bounds.height > 0 else {
                    throw fail("bounds must have a width or height, or give 2 points, for \(type).")
                }
                points = [bounds.origin, CGPoint(x: bounds.maxX, y: bounds.maxY)]
            } else if points.count != 2 {
                throw fail("points must have exactly 2 points (start, end) for \(type).")
            } else if points[0] == points[1] {
                throw fail("points start and end must differ for \(type).")
            }
        default:
            if object["points"] != nil {
                throw fail("points is only used by pen, arrow, line, and callout.")
            }
        }

        var calloutShape = CalloutShape.rectangle
        if let value = object["calloutShape"] {
            guard tool == .callout else { throw fail("calloutShape is only used by callout.") }
            guard let name = value as? String, let shape = CalloutShape(rawValue: name) else {
                throw fail("calloutShape must be rectangle, oval, or thought.")
            }
            calloutShape = shape
        }
        // Agents have no editor color, so callouts start from one fixed red on both platforms.
        let theme = tool == .callout ? calloutShape.theme(key: calloutKeyColor) : nil
        let color = try parseColor(object["color"], key: "color", label: label) ?? theme?.style.borderColor ?? .red
        let textColor = try parseColor(object["textColor"], key: "textColor", label: label) ?? theme?.textColor ?? .white
        let fillColor = try parseColor(object["fillColor"], key: "fillColor", label: label) ?? theme?.style.backgroundColor ?? .clear

        var lineWidth = theme?.style.borderWidth ?? AnnotationStrokeMath.defaultWidth(forImagePixelWidth: size.width)
        if object["lineWidth"] != nil {
            let maximum = tool == .callout ? 200.0 : 500.0
            guard let pixels = AutomationValue.double(object["lineWidth"]), pixels.isFinite, pixels >= 0, pixels <= maximum else {
                throw fail("lineWidth must be a number from 0 to \(Int(maximum)).")
            }
            lineWidth = CGFloat(pixels)
        }

        var annotation = ScreenshotAnnotation(
            tool: tool,
            rect: CGRect(
                x: bounds.minX / size.width,
                y: bounds.minY / size.height,
                width: bounds.width / size.width,
                height: bounds.height / size.height
            ),
            color: color,
            textColor: textColor,
            fillColor: fillColor,
            lineWidth: lineWidth,
            text: "",
            points: points.map { CGPoint(x: $0.x / size.width, y: $0.y / size.height) }
        )

        if tool == .image {
            guard bounds.size.width > 0, bounds.size.height > 0 else {
                throw fail("bounds must have positive width and height.")
            }
            guard let path = object["imagePath"] as? String,
                  !path.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, !path.utf8.contains(0) else {
                throw fail("imagePath is required for image annotations.")
            }
            if let value = object["rotationDegrees"] {
                guard let degrees = AutomationValue.double(value), (-180...180).contains(degrees) else {
                    throw fail("rotationDegrees must be a number from -180 to 180.")
                }
                annotation.rotation = CGFloat(degrees) * .pi / 180
            }
            annotation.lineWidth = 0
            annotation.imageAppearance = try ScreenshotStylePalette.imageAppearance(object, in: label)
            return annotation
        }

        if let value = object["style"] {
            guard tool.usesGradient else { throw fail("style is only used by shapes, arrows and lines.") }
            guard let name = value as? String, let gradient = StrokeGradient(rawValue: name) else {
                throw fail("style must be lagoon, berry or sunrise.")
            }
            annotation.gradient = gradient.paint
        }
        if tool == .shape, let kind = ShapeKind(rawValue: type) {
            annotation.shapeKind = kind
            // Checkmarks and X marks are open strokes and are never filled.
            if !kind.isClosed { annotation.fillColor = .clear }
        }
        if let paint = try gradient(object, "strokeGradient", in: label, supported: tool.usesGradient) {
            annotation.gradient = paint
        }
        if let paint = try gradient(object, "fillGradient", in: label, supported: annotation.isFillableShape) {
            annotation.fillGradient = paint
            if object["fillColor"] == nil { annotation.fillColor = Color(studioHex: paint.start) }
        }
        func shapeNumber(_ key: String) throws -> Double? {
            guard let value = object[key] else { return nil }
            guard let number = AutomationValue.double(value), number.isFinite else { throw fail("\(key) must be a number.") }
            return number
        }
        if let value = try shapeNumber("starPoints") {
            guard type == "star" else { throw fail("starPoints is only used by star.") }
            annotation.shapeParameters.starPoints = ShapeGeometry.clampedStarPoints(value)
        }
        if let value = try shapeNumber("starInnerRatio") {
            guard type == "star" else { throw fail("starInnerRatio is only used by star.") }
            annotation.shapeParameters.starInnerRatio = ShapeGeometry.clampedStarInnerRatio(value)
        }
        if let value = try shapeNumber("polygonSides") {
            guard type == "polygon" else { throw fail("polygonSides is only used by polygon.") }
            annotation.shapeParameters.polygonSides = ShapeGeometry.clampedPolygonSides(value)
        }
        if tool == .magnify {
            guard bounds.size.width >= 1, bounds.size.width == bounds.size.height else {
                throw fail("bounds must be square and at least one pixel wide for magnify.")
            }
            if let key = object.keys.first(where: { !["type", "bounds", "zoom", "glassOptics"].contains($0) }) {
                throw fail("\(key) is not used by magnify.")
            }
            if let value = object["zoom"] {
                guard let zoom = AutomationValue.double(value), zoom.isFinite, MagnifyLens.zoomRange.contains(CGFloat(zoom)) else {
                    throw fail("zoom must be a number from 1 to 5.")
                }
                annotation.lens.zoom = CGFloat(zoom)
            }
            if let value = object["glassOptics"] {
                guard let enabled = AutomationValue.bool(value) else { throw fail("glassOptics must be true or false.") }
                annotation.lens.glassOptics = enabled
            }
            annotation.lineWidth = 0
        } else if object["zoom"] != nil || object["glassOptics"] != nil {
            throw fail("zoom and glassOptics are only used by magnify.")
        }
        let spotlightKeys = ["spotlightShape", "spotlightColor", "spotlightOpacity", "spotlightIncludeBackground"]
        if tool == .spotlight {
            if let key = object.keys.sorted().first(where: { !(["type", "bounds"] + spotlightKeys).contains($0) }) {
                throw fail("\(key) is not used by spotlight.")
            }
            var style = SpotlightStyle()
            if let value = object["spotlightShape"] {
                guard let name = value as? String, let shape = SpotlightShape(rawValue: name) else {
                    throw fail("spotlightShape must be rectangle or ellipse.")
                }
                style.shape = shape
            }
            if let value = object["spotlightColor"] {
                guard let hex = value as? String, let rgb = SpotlightGeometry.channels(hex) else {
                    throw fail("spotlightColor must be #RRGGBB.")
                }
                style.tint = Color(nsColor: NSColor(srgbRed: CGFloat(rgb[0]) / 255, green: CGFloat(rgb[1]) / 255,
                                                    blue: CGFloat(rgb[2]) / 255, alpha: 1))
            }
            if let value = object["spotlightOpacity"] {
                guard let opacity = AutomationValue.double(value), opacity.isFinite, (0...1).contains(opacity) else {
                    throw fail("spotlightOpacity must be a number from 0 to 1.")
                }
                style.opacity = CGFloat(opacity)
            }
            if let value = object["spotlightIncludeBackground"] {
                guard let enabled = AutomationValue.bool(value) else {
                    throw fail("spotlightIncludeBackground must be true or false.")
                }
                style.includesBackground = enabled
            }
            annotation.spotlight = style
            annotation.color = .clear
            annotation.fillColor = .clear
            annotation.lineWidth = 0
        } else if let key = spotlightKeys.first(where: { object[$0] != nil }) {
            throw fail("\(key) is only used by spotlight.")
        }

        let text = try optionalString(object["text"], key: "text", label: label)
        switch tool {
        case .text, .callout:
            guard let text, !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                throw fail("text is required for text and callout annotations.")
            }
            annotation.text = text
            if object["fontSize"] != nil {
                let maximum = tool == .callout ? 1000.0 : 2000.0
                guard let pixels = AutomationValue.double(object["fontSize"]), pixels.isFinite, pixels >= 1, pixels <= maximum else {
                    throw fail("fontSize must be a number from 1 to \(Int(maximum)).")
                }
                annotation.fontSize = CGFloat(pixels) * editorTextReferenceWidth / size.width
            } else {
                annotation.fontSize = (tool == .callout ? 28 : max(1, bounds.height * 0.7)) * editorTextReferenceWidth / size.width
            }
        case .number:
            if let text {
                guard !text.isEmpty, text.count <= 4 else { throw fail("text must be 1 to 4 characters for number.") }
                annotation.text = text
            } else {
                annotation.text = "\(nextNumber)"
                nextNumber += 1
            }
        case .emoji:
            let value = try optionalString(object["emoji"], key: "emoji", label: label) ?? text
            guard let value, let emoji = EmojiAnnotationMath.emoji(from: value), emoji == value else {
                throw fail("emoji must be a single emoji character.")
            }
            annotation.text = emoji
        default:
            if text != nil { throw fail("text is only used by text and number.") }
        }
        if tool != .emoji, object["emoji"] != nil { throw fail("emoji is only used by emoji.") }
        if tool != .text && tool != .callout, object["fontSize"] != nil { throw fail("fontSize is only used by text and callout.") }

        if let theme {
            func metric(_ key: String, default defaultValue: CGFloat) throws -> CGFloat {
                guard object[key] != nil else { return defaultValue }
                guard let value = AutomationValue.double(object[key]), value.isFinite, value >= 0, value <= 500 else {
                    throw fail("\(key) must be a number from 0 to 500.")
                }
                return CGFloat(value)
            }
            let scale = editorTextReferenceWidth / size.width
            annotation.color = textColor
            annotation.calloutShape = calloutShape
            if object["textColor"] != nil { annotation.textThemeOverrides.insert(.foreground) }
            if ["fillColor", "color", "lineWidth", "padding", "cornerRadius"].contains(where: { object[$0] != nil }) {
                annotation.textThemeOverrides = [.box, .foreground]
            }
            annotation.textBoxStyle = TextBoxStyle(
                preset: annotation.textThemeOverrides.isEmpty ? theme.style.preset : .custom,
                backgroundColor: fillColor,
                borderColor: color,
                borderWidth: lineWidth * scale,
                padding: try metric("padding", default: 8) * scale,
                cornerRadius: try metric("cornerRadius", default: 6) * scale
            )
            annotation.calloutPointerWidth = try metric("pointerWidth", default: 24) * scale
            annotation.calloutMinimumHeight = bounds.height / size.height
            guard let reflowed = CalloutTextLayout.reflow(annotation, imageSize: size) else {
                throw fail("callout text does not fit in the image; increase its width or reduce text, font size, or padding.")
            }
            annotation.rect = reflowed
            let body = RotatableAnnotationGeometry.scaledRect(reflowed, in: size)
            let outline = CalloutGeometry.path(body: body, tip: points[0],
                                               cornerRadius: annotation.textBoxStyle.cornerRadius / scale,
                                               pointerWidth: annotation.calloutPointerWidth / scale, shape: calloutShape).boundingBoxOfPath
                .insetBy(dx: -lineWidth / 2, dy: -lineWidth / 2)
            guard outline.minX >= -0.001, outline.minY >= -0.001,
                  outline.maxX <= size.width + 0.001, outline.maxY <= size.height + 0.001 else {
                throw fail("callout outline must fit inside the image.")
            }
        } else if object["pointerWidth"] != nil || object["padding"] != nil {
            throw fail("pointerWidth and padding are only used by callout.")
        } else if object["cornerRadius"] != nil {
            guard tool == .rectangle else { throw fail("cornerRadius is only used by callout and rectangle.") }
            guard let radius = AutomationValue.double(object["cornerRadius"]), radius.isFinite, radius >= 0, radius <= 500 else {
                throw fail("cornerRadius must be a number from 0 to 500.")
            }
            annotation.shapeParameters.cornerRadius = ShapeGeometry.clampedCornerRadius(CGFloat(radius), in: bounds)
        }

        let level = try optionalString(object["redactionLevel"], key: "redactionLevel", label: label)
        let style = try optionalString(object["redactionStyle"], key: "redactionStyle", label: label)
        if tool == .blur {
            if let level {
                guard let preset = RedactionBlurPreset(rawValue: level) else {
                    throw fail("redactionLevel must be light, medium, or heavy.")
                }
                annotation.redactionBlurPreset = preset
            }
            switch style {
            case nil, "blur": break
            case "pixelate": annotation.isPixelatedRedaction = true
            case "solid": annotation.isOpaqueRedaction = true
            default: throw fail("redactionStyle must be blur, pixelate, or solid.")
            }
        } else if level != nil || style != nil {
            throw fail("redactionLevel and redactionStyle are only used by redact.")
        }

        if tool == .pointer {
            if object["textColor"] != nil { throw fail("textColor is not used by pointer.") }
            var pointer = PointerAppearance()
            if let name = try optionalString(object["pointerStyle"], key: "pointerStyle", label: label) {
                guard let pointerStyle = PointerAnnotationStyle(rawValue: name) else {
                    throw fail("pointerStyle must be arrow, hand, or text.")
                }
                pointer.style = pointerStyle
            }
            if let fill = try parseColor(object["fillColor"], key: "fillColor", label: label) { pointer.fill = fill }
            if let stroke = try parseColor(object["color"], key: "color", label: label) { pointer.stroke = stroke }
            if object["lineWidth"] != nil { pointer.strokeWidth = lineWidth }
            if object["opacity"] != nil {
                guard let value = AutomationValue.double(object["opacity"]), value.isFinite, value >= 0, value <= 1 else {
                    throw fail("opacity must be a number from 0 to 1.")
                }
                pointer.opacity = CGFloat(value)
            }
            if let shadow = object["shadow"] {
                guard let enabled = shadow as? Bool, CFGetTypeID(shadow as CFTypeRef) == CFBooleanGetTypeID() else {
                    throw fail("shadow must be true or false.")
                }
                pointer.shadow.enabled = enabled
            }
            annotation.color = .white
            annotation.fillColor = .clear
            annotation.lineWidth = 0
            annotation.points = []
            annotation.pointer = pointer
        } else if object["pointerStyle"] != nil || object["opacity"] != nil || object["shadow"] != nil {
            throw fail("pointerStyle and shadow are only used by pointer. Opacity is only used by pointer and image.")
        }
        return annotation
    }

    static func parseBounds(_ value: Any?, imagePixelSize size: CGSize, label: String) throws -> CGRect {
        guard let object = value as? [String: Any] else {
            throw AutomationError(.invalidParams, "\(label).bounds must be an object with x, y, width, and height.")
        }
        let keys: Set<String> = ["x", "y", "width", "height"]
        if let unknown = object.keys.sorted().first(where: { !keys.contains($0) }) {
            throw AutomationError(.invalidParams, "\(label).bounds has unknown field \(unknown).")
        }
        func number(_ key: String) throws -> CGFloat {
            guard let value = AutomationValue.double(object[key]), value.isFinite else {
                throw AutomationError(.invalidParams, "\(label).bounds.\(key) must be a number.")
            }
            return CGFloat(value)
        }
        let rect = CGRect(x: try number("x"), y: try number("y"), width: try number("width"), height: try number("height"))
        guard rect.minX >= 0, rect.minY >= 0, rect.width >= 0, rect.height >= 0,
              rect.maxX <= size.width, rect.maxY <= size.height else {
            throw AutomationError(
                .invalidParams,
                "\(label).bounds must fit inside the image (\(Int(size.width))×\(Int(size.height)) pixels)."
            )
        }
        return rect
    }

    static func parsePoints(_ value: Any?, imagePixelSize size: CGSize, label: String) throws -> [CGPoint] {
        guard let value, !(value is NSNull) else { return [] }
        guard let items = value as? [Any], items.count <= 10_000 else {
            throw AutomationError(.invalidParams, "\(label).points must be an array of at most 10000 {x, y} objects.")
        }
        return try items.enumerated().map { index, item in
            guard let point = item as? [String: Any], Set(point.keys) == ["x", "y"],
                  let x = AutomationValue.double(point["x"]), let y = AutomationValue.double(point["y"]),
                  x.isFinite, y.isFinite else {
                throw AutomationError(.invalidParams, "\(label).points[\(index)] must be {x, y} numbers.")
            }
            guard x >= 0, y >= 0, x <= Double(size.width), y <= Double(size.height) else {
                throw AutomationError(.invalidParams, "\(label).points[\(index)] is outside the image.")
            }
            return CGPoint(x: x, y: y)
        }
    }

    private static func optionalString(_ value: Any?, key: String, label: String) throws -> String? {
        switch value {
        case nil, is NSNull: return nil
        case let string as String: return string
        default: throw AutomationError(.invalidParams, "\(label).\(key) must be a string.")
        }
    }

    private static func parseColor(_ value: Any?, key: String, label: String) throws -> Color? {
        guard let string = try optionalString(value, key: key, label: label) else { return nil }
        guard let components = hexComponents(string) else {
            throw AutomationError(.invalidParams, "\(label).\(key) must be #RRGGBB or #AARRGGBB.")
        }
        return Color(nsColor: NSColor(
            srgbRed: components.red,
            green: components.green,
            blue: components.blue,
            alpha: components.alpha
        ))
    }

    /// Parses `#RRGGBB` or `#AARRGGBB` into 0–1 components.
    static func hexComponents(_ string: String) -> (red: CGFloat, green: CGFloat, blue: CGFloat, alpha: CGFloat)? {
        guard string.hasPrefix("#") else { return nil }
        let hex = string.dropFirst()
        guard hex.count == 6 || hex.count == 8,
              hex.allSatisfy(\.isHexDigit),
              let value = UInt32(hex, radix: 16) else { return nil }
        let alpha = hex.count == 8 ? CGFloat((value >> 24) & 0xFF) / 255 : 1
        return (
            CGFloat((value >> 16) & 0xFF) / 255,
            CGFloat((value >> 8) & 0xFF) / 255,
            CGFloat(value & 0xFF) / 255,
            alpha
        )
    }

    private static func decodeOverlay(_ url: URL, remaining: Int) throws -> CGImage {
        let descriptor = open(url.path, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)
        guard descriptor >= 0 else { throw ScreenshotReplacementError.unsupported }
        let file = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
        defer { try? file.close() }
        var info = stat()
        guard fstat(descriptor, &info) == 0, info.st_mode & mode_t(S_IFMT) == mode_t(S_IFREG),
              info.st_size > 0, info.st_size <= 128 * 1024 * 1024,
              let data = try file.read(upToCount: Int(info.st_size)), data.count == Int(info.st_size) else {
            throw ScreenshotReplacementError.unsupported
        }
        // Check before allocating the next raster; the full decoder independently validates the file.
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let metadata = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = metadata[kCGImagePropertyPixelWidth] as? Int, width > 0,
              let height = metadata[kCGImagePropertyPixelHeight] as? Int, height > 0 else {
            throw ScreenshotReplacementError.unsupported
        }
        guard width <= remaining / height else {
            throw AutomationError(.invalidParams, "Image annotations can use up to 32 megapixels in total.")
        }
        return try ScreenshotReplacement.decode(data: data).image
    }

    /// Renders `annotations` onto `sourceURL` with the screenshot editor's export path and writes
    /// the result to `destinationURL`. The source file is never modified.
    @MainActor
    static func render(
        sourceURL: URL,
        annotationsJSON: Any?,
        resolveImage: @MainActor (String) throws -> URL,
        validateAccess: @MainActor () throws -> Void = { try Task.checkCancellation() },
        destination: (_ fileExtension: String) -> URL
    ) async throws -> (url: URL, count: Int) {
        let viewModel = ScreenshotEditorViewModel(url: sourceURL)
        guard let image = viewModel.originalImage,
              let rep = image.representations.first, rep.pixelsWide > 0, rep.pixelsHigh > 0 else {
            throw AutomationError(.invalidParams, "\(sourceURL.lastPathComponent) is not a readable image.")
        }
        var annotations = try parse(
            annotationsJSON,
            imagePixelSize: CGSize(width: rep.pixelsWide, height: rep.pixelsHigh)
        )
        let items = annotationsJSON as? [[String: Any]]
        var cache: [URL: CGImage] = [:]
        var remaining = 32_000_000
        for index in annotations.indices where annotations[index].tool == .image {
            try validateAccess()
            guard let path = items?[index]["imagePath"] as? String else {
                throw AutomationError(.invalidParams, "annotations[\(index)].imagePath is required.")
            }
            let url = try resolveImage(path)
            if cache[url] == nil {
                let image: CGImage
                do {
                    image = try await Task.detached(priority: .userInitiated) { [remaining] in
                        try decodeOverlay(url, remaining: remaining)
                    }.value
                } catch let error as AutomationError {
                    throw error
                } catch {
                    throw AutomationError(.invalidParams, "annotations[\(index)].imagePath must be a readable still PNG, JPEG or WebP up to 128 MiB and 32 megapixels.")
                }
                remaining -= image.width * image.height
                guard remaining >= 0 else {
                    throw AutomationError(.invalidParams, "Image annotations can use up to 32 megapixels in total.")
                }
                guard try resolveImage(path) == url else { throw AutomationError(.conflict, "The image source changed.") }
                cache[url] = image
            }
            annotations[index].imagePixels = cache[url]
        }
        try validateAccess()
        viewModel.annotations = annotations
        // Rotation and shadows may extend past the source, but must not shift its origin.
        if !cache.isEmpty || annotations.contains(where: { $0.tool == .magnify }) { viewModel.expandsCanvasForAnnotations = false }
        if !cache.isEmpty { viewModel.saveScale = 100 }
        let url = destination(viewModel.saveFormat.rawValue)
        do {
            let target = try StudioExportDestination(url: url)
            guard target.size == nil else { throw ScreenshotReplacementError.protectedFile }
            let stage = url.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString).\(viewModel.saveFormat.rawValue)")
            defer { try? FileManager.default.removeItem(at: stage) }
            guard viewModel.save(to: stage) != nil else { throw ScreenshotReplacementError.renderFailed }
            try target.commit(staged: stage)
        } catch {
            throw AutomationError(.internal, "Could not save the annotated screenshot.")
        }
        return (url, annotations.count)
    }
}
