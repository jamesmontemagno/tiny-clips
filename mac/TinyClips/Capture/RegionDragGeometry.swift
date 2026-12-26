import Foundation

/// A width:height ratio the region picker can lock a drag to while Shift is held.
struct RegionAspectRatio: Equatable {
    let id: String
    let width: Int
    let height: Int
}

/// One mouse gesture. The pointer can move independently of the fitted corner while moving at a frame edge.
struct RegionDrag {
    private(set) var geometry: RegionMagnifierGeometry
    private var anchor: RegionPixelPoint
    private(set) var pointer: RegionPixelPoint
    private(set) var corner: RegionPixelPoint
    private(set) var region: RegionPixelRect?
    private var shape: (Bool, RegionAspectRatio?) = (false, nil)

    init(at point: CGPoint, geometry: RegionMagnifierGeometry) {
        self.geometry = geometry
        anchor = geometry.selectionPoint(forViewPoint: point)
        pointer = anchor
        corner = anchor
    }

    mutating func update(to point: CGPoint, moving: Bool, fromCenter: Bool, ratio: RegionAspectRatio?) {
        let next = geometry.selectionPoint(forViewPoint: point)
        let dx = next.x - pointer.x, dy = next.y - pointer.y
        let size = geometry.selectionSize
        if moving, let current = region {
            let moved = RegionDragGeometry.translate(
                current, dx: dx, dy: dy, frameWidth: size.width, frameHeight: size.height
            )
            (anchor, corner) = RegionDragGeometry.endpoints(
                of: moved, anchor: anchor, towards: corner, fromCenter: fromCenter
            )
            region = moved
        } else {
            // Space-up, the resulting warp and mouse-up must not fit rounded dimensions again.
            guard region == nil || next != pointer || shape != (fromCenter, ratio) else { return }
            corner = RegionPixelPoint(x: corner.x + dx, y: corner.y + dy)
            region = RegionDragGeometry.region(
                anchor: anchor, pointer: corner, fromCenter: fromCenter, ratio: ratio,
                frameWidth: size.width, frameHeight: size.height
            )
            shape = (fromCenter, ratio)
        }
        pointer = next
    }

    mutating func rebasePointer(to point: CGPoint) {
        pointer = geometry.selectionPoint(forViewPoint: point)
    }

    /// A live sampler can resolve the capture scale after mouse-down. Project all stored edges
    /// together, including the displaced corner, without fitting the rectangle again.
    mutating func resolveGeometry(_ resolved: RegionMagnifierGeometry, at point: CGPoint) {
        let factor = resolved.scale / geometry.scale
        geometry = resolved
        guard factor != 1 else { return }
        func project(_ value: Int) -> Int { Int((CGFloat(value) * factor).rounded()) }
        anchor = RegionPixelPoint(x: project(anchor.x), y: project(anchor.y))
        corner = RegionPixelPoint(x: project(corner.x), y: project(corner.y))
        rebasePointer(to: point)
        if let rect = region {
            let x = project(rect.x), y = project(rect.y)
            region = RegionPixelRect(
                x: x, y: y, width: project(rect.x + rect.width) - x, height: project(rect.y + rect.height) - y
            )
        }
    }
}

/// Pure geometry for a mouse-dragged region in display-local capture-pixel edges (top-left
/// origin, 0 through the display's pixel width and height): an optional locked aspect ratio,
/// drawing out from the centre, and moving the whole region while dragging.
enum RegionDragGeometry {
    static let square = RegionAspectRatio(id: "1:1", width: 1, height: 1)

    /// The ratios number keys 1 to 5 pick, in key order.
    static let aspectRatios: [RegionAspectRatio] = [
        square,
        RegionAspectRatio(id: "16:9", width: 16, height: 9),
        RegionAspectRatio(id: "9:16", width: 9, height: 16),
        RegionAspectRatio(id: "4:3", width: 4, height: 3),
        RegionAspectRatio(id: "3:2", width: 3, height: 2),
    ]

    /// The saved ratio, or a square when nothing or something unknown is saved.
    static func aspectRatio(_ id: String?) -> RegionAspectRatio {
        aspectRatios.first { $0.id == id } ?? square
    }

    /// The region from `anchor` to `pointer`. With `fromCenter` the anchor is the centre and the
    /// pointer one corner. A locked ratio grows to cover the pointer on its longer side and
    /// shrinks, keeping the ratio, where it would leave the frame.
    static func region(
        anchor: RegionPixelPoint, pointer: RegionPixelPoint,
        fromCenter: Bool, ratio: RegionAspectRatio?, frameWidth: Int, frameHeight: Int
    ) -> RegionPixelRect {
        precondition(frameWidth > 0 && frameHeight > 0, "Frame dimensions must be positive.")
        if let ratio {
            precondition(ratio.width > 0 && ratio.height > 0, "Aspect ratio sides must be positive.")
        }

        let anchor = RegionPixelPoint(x: clamp(anchor.x, 0, frameWidth), y: clamp(anchor.y, 0, frameHeight))
        let pointer = RegionPixelPoint(x: clamp(pointer.x, 0, frameWidth), y: clamp(pointer.y, 0, frameHeight))
        let signX = pointer.x < anchor.x ? -1 : 1
        let signY = pointer.y < anchor.y ? -1 : 1
        var width = Double(abs(pointer.x - anchor.x))
        var height = Double(abs(pointer.y - anchor.y))

        // Room from the anchor towards the pointer; from the centre, the room on both sides.
        var roomX = Double(signX > 0 ? frameWidth - anchor.x : anchor.x)
        var roomY = Double(signY > 0 ? frameHeight - anchor.y : anchor.y)
        if fromCenter {
            roomX = Double(min(anchor.x, frameWidth - anchor.x))
            roomY = Double(min(anchor.y, frameHeight - anchor.y))
        }

        if let ratio {
            let target = Double(ratio.width) / Double(ratio.height)
            if height == 0 || width / height >= target {
                height = width / target
            } else {
                width = height * target
            }

            let fit = min(
                width > roomX ? roomX / width : 1,
                height > roomY ? roomY / height : 1
            )
            width *= fit
            height *= fit
        } else {
            width = min(width, roomX)
            height = min(height, roomY)
        }

        let extentX = Int(width.rounded(.toNearestOrEven))
        let extentY = Int(height.rounded(.toNearestOrEven))
        if fromCenter {
            return RegionPixelRect(
                x: anchor.x - extentX, y: anchor.y - extentY, width: extentX * 2, height: extentY * 2
            )
        }

        return RegionPixelRect(
            x: signX > 0 ? anchor.x : anchor.x - extentX,
            y: signY > 0 ? anchor.y : anchor.y - extentY,
            width: extentX,
            height: extentY
        )
    }

    /// Moves the whole region by `dx` and `dy`, stopping where it meets the frame, so it keeps its
    /// size even when a locked ratio or a centre anchor had already fitted it to an edge.
    static func translate(
        _ region: RegionPixelRect, dx: Int, dy: Int, frameWidth: Int, frameHeight: Int
    ) -> RegionPixelRect {
        let moveX = clamp(dx, -region.x, max(-region.x, frameWidth - region.x - region.width))
        let moveY = clamp(dy, -region.y, max(-region.y, frameHeight - region.y - region.height))
        return RegionPixelRect(x: region.x + moveX, y: region.y + moveY, width: region.width, height: region.height)
    }

    /// The anchor and dragged corner that rebuild `region`, with the corner on the side
    /// `towards` points to from `anchor`. From the centre, the anchor is the region's centre.
    static func endpoints(
        of region: RegionPixelRect, anchor: RegionPixelPoint, towards corner: RegionPixelPoint, fromCenter: Bool
    ) -> (anchor: RegionPixelPoint, corner: RegionPixelPoint) {
        let left = region.x, right = region.x + region.width
        let top = region.y, bottom = region.y + region.height
        let towardsRight = corner.x >= anchor.x
        let towardsBottom = corner.y >= anchor.y
        let dragged = RegionPixelPoint(x: towardsRight ? right : left, y: towardsBottom ? bottom : top)
        if fromCenter {
            return (RegionPixelPoint(x: left + region.width / 2, y: top + region.height / 2), dragged)
        }
        return (RegionPixelPoint(x: towardsRight ? left : right, y: towardsBottom ? top : bottom), dragged)
    }

    /// The region corner nearest `edge`. A locked ratio or a frame edge can stop the region short
    /// of the pointer; the magnifier shows this corner, where the region actually ends.
    static func nearestCorner(of region: RegionPixelRect, to edge: RegionPixelPoint) -> RegionPixelPoint {
        let right = region.x + region.width
        let bottom = region.y + region.height
        return RegionPixelPoint(
            x: abs(edge.x - region.x) < abs(edge.x - right) ? region.x : right,
            y: abs(edge.y - region.y) < abs(edge.y - bottom) ? region.y : bottom
        )
    }

    /// The region corner diagonally opposite the pointer, and the capture pixel just inside the
    /// region there, for the second magnifier while the region is moved.
    static func oppositeCorner(
        of region: RegionPixelRect, pointer: RegionPixelPoint
    ) -> (edge: RegionPixelPoint, pixel: RegionPixelPoint) {
        let right = region.x + region.width
        let bottom = region.y + region.height
        let useLeft = abs(pointer.x - region.x) >= abs(pointer.x - right)
        let useTop = abs(pointer.y - region.y) >= abs(pointer.y - bottom)
        let edge = RegionPixelPoint(x: useLeft ? region.x : right, y: useTop ? region.y : bottom)
        let pixel = RegionPixelPoint(
            x: useLeft || region.width == 0 ? region.x : right - 1,
            y: useTop || region.height == 0 ? region.y : bottom - 1
        )
        return (edge, pixel)
    }

    /// The capture pixel inside the region at its corner nearest `edge`, for the magnifier while
    /// dragging. It changes only when the edge does, not with every sub-pixel move of the pointer.
    static func cornerPixel(of region: RegionPixelRect, at edge: RegionPixelPoint) -> RegionPixelPoint {
        RegionPixelPoint(
            x: insidePixel(edge.x, start: region.x, length: region.width),
            y: insidePixel(edge.y, start: region.y, length: region.height)
        )
    }

    private static func insidePixel(_ edge: Int, start: Int, length: Int) -> Int {
        guard length > 0 else { return start }
        return clamp(edge > start ? edge - 1 : edge, start, start + length - 1)
    }

    private static func clamp(_ value: Int, _ lower: Int, _ upper: Int) -> Int {
        min(max(value, lower), upper)
    }
}
