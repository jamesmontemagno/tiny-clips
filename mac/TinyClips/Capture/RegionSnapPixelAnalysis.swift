import CoreGraphics

/// Finds nested rectangular areas in a window image from its visible edges. Region snapping uses
/// it where other apps' accessibility trees are unavailable: the Mac App Store sandbox does not
/// allow the Accessibility API.
///
/// The image is reduced to a grid of about one point per cell, and a cell is an edge cell when a
/// color change starts in it. An outline (8-connected edge cells) with a straight run of at least
/// `minimumWallLength` is a wall: a separator, border or background change. Rounded corners
/// belong to the same outline as the sides, so they close it. Text and icons only make short runs,
/// so they never split an area. Areas are the open cells between walls; each area's parent is the
/// smallest wall around it, and each wall's parent is the area outside it, which gives a
/// containment chain like an accessibility tree.
final class RegionSnapPixelAnalysis: Sendable {
    /// Smallest per-channel difference (0–255) between neighbouring pixels that counts as an edge.
    static let edgeThreshold = 6
    /// The straight run, in points, an outline needs to count as a wall.
    static let minimumWallLength: CGFloat = 40
    /// A full-width area at the top of the window no taller than this is its title bar or toolbar.
    static let titleBarMaxHeight: CGFloat = 80
    /// An area whose edges are all this close to the window's is the window's frame or the space
    /// around its rounded corners, so the window itself stands for it.
    static let windowMargin: CGFloat = 4
    /// Longest containment chain returned; real windows nest far less deeply.
    private static let maximumDepth = 64

    struct Box: Equatable {
        var minX: Int
        var minY: Int
        var maxX: Int
        var maxY: Int

        static let empty = Box(minX: .max, minY: .max, maxX: .min, maxY: .min)

        var area: Int { (maxX - minX + 1) * (maxY - minY + 1) }

        func contains(_ other: Box) -> Bool {
            minX <= other.minX && minY <= other.minY && maxX >= other.maxX && maxY >= other.maxY
        }

        mutating func include(x: Int, y: Int) {
            minX = min(minX, x)
            minY = min(minY, y)
            maxX = max(maxX, x)
            maxY = max(maxY, y)
        }
    }

    let gridWidth: Int
    let gridHeight: Int
    /// Size of one grid cell in points.
    let cellPoints: CGFloat
    /// The area or wall each cell belongs to, row by row from the top.
    private let components: [Int32]
    /// Bounding box in cells of each component.
    private let boxes: [Box]
    /// The component around each one; -1 for components that reach the window's edge.
    private let parents: [Int32]

    /// Renders `image` to RGBA and analyzes it. `scale` is the image's pixels per point.
    convenience init?(image: CGImage, scale: CGFloat) {
        let width = image.width
        let height = image.height
        guard width > 0, height > 0, scale > 0 else { return nil }
        var pixels = [UInt8](repeating: 0, count: width * height * 4)
        let drawn = pixels.withUnsafeMutableBytes { buffer -> Bool in
            guard let context = CGContext(
                data: buffer.baseAddress,
                width: width,
                height: height,
                bitsPerComponent: 8,
                bytesPerRow: width * 4,
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
            ) else { return false }
            context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            return true
        }
        guard drawn else { return nil }
        self.init(rgba: pixels, width: width, height: height, scale: scale)
    }

    /// `rgba` holds `width × height` pixels, four bytes each, rows from the top.
    init(rgba: [UInt8], width: Int, height: Int, scale: CGFloat) {
        precondition(width > 0 && height > 0 && rgba.count >= width * height * 4)
        let factor = max(1, Int(scale.rounded()))
        let gridWidth = (width + factor - 1) / factor
        let gridHeight = (height + factor - 1) / factor
        let cellPoints = CGFloat(factor) / max(scale, 0.01)
        self.gridWidth = gridWidth
        self.gridHeight = gridHeight
        self.cellPoints = cellPoints

        let edges = Self.edgeCells(rgba: rgba, width: width, height: height, factor: factor, gridWidth: gridWidth)
        let walls = Self.walls(
            edges: edges, gridWidth: gridWidth, gridHeight: gridHeight,
            minimumRun: max(2, Int((Self.minimumWallLength / cellPoints).rounded(.up)))
        )
        let labeled = Self.label(walls: walls, gridWidth: gridWidth, gridHeight: gridHeight)
        components = labeled.labels
        boxes = labeled.boxes
        parents = Self.nest(
            labels: labeled.labels, boxes: labeled.boxes, gridWidth: gridWidth, gridHeight: gridHeight
        )
    }

    /// The areas containing `point` (AppKit global points) in a window at `windowFrame`, innermost
    /// first. Empty when the point is outside the window.
    func elements(at point: CGPoint, windowFrame: CGRect) -> [RegionSnapElement] {
        let localX = point.x - windowFrame.minX
        let localY = windowFrame.maxY - point.y
        guard localX >= 0, localY >= 0, localX < windowFrame.width, localY < windowFrame.height else {
            return []
        }
        let cellX = min(Int(localX / cellPoints), gridWidth - 1)
        let cellY = min(Int(localY / cellPoints), gridHeight - 1)

        let grid = CGRect(x: 0, y: 0, width: CGFloat(gridWidth) * cellPoints, height: CGFloat(gridHeight) * cellPoints)
        var result: [RegionSnapElement] = []
        var component = Int(components[cellY * gridWidth + cellX])
        while component >= 0, result.count < Self.maximumDepth {
            let box = boxes[component]
            let local = CGRect(
                x: CGFloat(box.minX) * cellPoints,
                y: CGFloat(box.minY) * cellPoints,
                width: CGFloat(box.maxX - box.minX + 1) * cellPoints,
                height: CGFloat(box.maxY - box.minY + 1) * cellPoints
            )
            if local.minX <= Self.windowMargin, local.minY <= Self.windowMargin,
               local.maxX >= grid.maxX - Self.windowMargin, local.maxY >= grid.maxY - Self.windowMargin {
                break
            }
            result.append(RegionSnapElement(
                bounds: CGRect(
                    x: windowFrame.minX + local.minX,
                    y: windowFrame.maxY - local.maxY,
                    width: local.width,
                    height: local.height
                ),
                role: role(for: local)
            ))
            component = Int(parents[component])
        }
        return result
    }

    /// The window's title bar or toolbar strip counts as chrome, so pointing there snaps to the
    /// whole window as it does on Windows.
    private func role(for local: CGRect) -> RegionSnapRole {
        let windowWidth = CGFloat(gridWidth) * cellPoints
        if local.minY <= 2, local.width >= windowWidth * 0.9, local.height <= Self.titleBarMaxHeight {
            return .titleBar
        }
        return .area
    }

    // MARK: - Analysis

    /// Marks each cell in which a color change to the right or below starts. Pixels are compared
    /// with the one a point away (at least two pixels), so an anti-aliased edge such as a rounded
    /// corner counts its whole change rather than the small steps between its pixels.
    private static func edgeCells(
        rgba: [UInt8], width: Int, height: Int, factor: Int, gridWidth: Int
    ) -> [Bool] {
        let gridHeight = (height + factor - 1) / factor
        var edges = [Bool](repeating: false, count: gridWidth * gridHeight)
        let span = max(2, factor)
        let rowBytes = width * 4
        let threshold = Int32(edgeThreshold)

        rgba.withUnsafeBufferPointer { pixels in
            edges.withUnsafeMutableBufferPointer { edges in
                @inline(__always) func differs(_ a: Int, _ b: Int) -> Bool {
                    abs(Int32(pixels[a]) - Int32(pixels[b])) >= threshold
                        || abs(Int32(pixels[a + 1]) - Int32(pixels[b + 1])) >= threshold
                        || abs(Int32(pixels[a + 2]) - Int32(pixels[b + 2])) >= threshold
                        || abs(Int32(pixels[a + 3]) - Int32(pixels[b + 3])) >= threshold
                }

                for y in 0..<height {
                    let row = y * rowBytes
                    let cellRow = (y / factor) * gridWidth
                    let below = min(span, height - 1 - y) * rowBytes
                    for x in 0..<width {
                        let cell = cellRow + x / factor
                        guard !edges[cell] else { continue }
                        let pixel = row + x * 4
                        let right = min(span, width - 1 - x) * 4
                        if (right > 0 && differs(pixel, pixel + right))
                            || (below > 0 && differs(pixel, pixel + below)) {
                            edges[cell] = true
                        }
                    }
                }
            }
        }
        return edges
    }

    /// Marks the wall cells: every outline (8-connected edge cells) with a horizontal or vertical
    /// run of at least `minimumRun` cells. Runs close one-cell gaps, so a faint border still counts.
    private static func walls(edges: [Bool], gridWidth: Int, gridHeight: Int, minimumRun: Int) -> [Bool] {
        let count = gridWidth * gridHeight
        var runs = [Bool](repeating: false, count: count)
        func scan(lines: Int, length: Int, cell: (Int, Int) -> Int) {
            for line in 0..<lines {
                var start = 0
                while start < length {
                    guard edges[cell(line, start)] else { start += 1; continue }
                    var end = start
                    while end + 1 < length,
                          edges[cell(line, end + 1)] || (end + 2 < length && edges[cell(line, end + 2)]) {
                        end += 1
                    }
                    if end - start + 1 >= minimumRun {
                        for position in start...end { runs[cell(line, position)] = true }
                    }
                    start = end + 1
                }
            }
        }
        scan(lines: gridHeight, length: gridWidth) { y, x in y * gridWidth + x }
        scan(lines: gridWidth, length: gridHeight) { x, y in y * gridWidth + x }

        var walls = [Bool](repeating: false, count: count)
        var visited = [Bool](repeating: false, count: count)
        var stack: [Int] = []
        var outline: [Int] = []
        for start in 0..<count where !visited[start] && (edges[start] || runs[start]) {
            visited[start] = true
            stack.append(start)
            outline.removeAll(keepingCapacity: true)
            var isWall = false
            while let cell = stack.popLast() {
                outline.append(cell)
                isWall = isWall || runs[cell]
                let x = cell % gridWidth
                let y = cell / gridWidth
                for ny in max(0, y - 1)...min(gridHeight - 1, y + 1) {
                    for nx in max(0, x - 1)...min(gridWidth - 1, x + 1) {
                        let neighbor = ny * gridWidth + nx
                        if !visited[neighbor], edges[neighbor] || runs[neighbor] {
                            visited[neighbor] = true
                            stack.append(neighbor)
                        }
                    }
                }
            }
            if isWall {
                for cell in outline { walls[cell] = true }
            }
        }
        return walls
    }

    /// Splits the grid into components: each wall (8-connected wall cells) and each area
    /// (4-connected open cells, so a diagonal wall still encloses it). An area's box grows by a
    /// cell to take in the wall around it.
    private static func label(
        walls: [Bool], gridWidth: Int, gridHeight: Int
    ) -> (labels: [Int32], boxes: [Box]) {
        let count = gridWidth * gridHeight
        var labels = [Int32](repeating: -1, count: count)
        var boxes: [Box] = []
        var stack: [Int] = []
        for start in 0..<count where labels[start] < 0 {
            let label = Int32(boxes.count)
            let isWall = walls[start]
            var box = Box.empty
            labels[start] = label
            stack.append(start)
            while let cell = stack.popLast() {
                let x = cell % gridWidth
                let y = cell / gridWidth
                box.include(x: x, y: y)
                for ny in max(0, y - 1)...min(gridHeight - 1, y + 1) {
                    for nx in max(0, x - 1)...min(gridWidth - 1, x + 1) {
                        if !isWall, nx != x, ny != y { continue }
                        let neighbor = ny * gridWidth + nx
                        if labels[neighbor] < 0, walls[neighbor] == isWall {
                            labels[neighbor] = label
                            stack.append(neighbor)
                        }
                    }
                }
            }
            if !isWall {
                box = Box(
                    minX: max(0, box.minX - 1), minY: max(0, box.minY - 1),
                    maxX: min(gridWidth - 1, box.maxX + 1), maxY: min(gridHeight - 1, box.maxY + 1)
                )
            }
            boxes.append(box)
        }
        return (labels, boxes)
    }

    /// Finds the component around each one. Components that reach the window's edge are
    /// outermost; every other component's parent is a neighbour one step closer to the edge,
    /// preferring the smallest one whose box contains it.
    private static func nest(labels: [Int32], boxes: [Box], gridWidth: Int, gridHeight: Int) -> [Int32] {
        let componentCount = boxes.count
        var neighbors = [[Int32]](repeating: [], count: componentCount)
        var seenPairs = Set<Int>()
        func connect(_ a: Int32, _ b: Int32) {
            guard a != b else { return }
            let key = Int(min(a, b)) * componentCount + Int(max(a, b))
            if seenPairs.insert(key).inserted {
                neighbors[Int(a)].append(b)
                neighbors[Int(b)].append(a)
            }
        }
        for y in 0..<gridHeight {
            let row = y * gridWidth
            for x in 0..<gridWidth {
                let label = labels[row + x]
                if x + 1 < gridWidth, labels[row + x + 1] != label { connect(label, labels[row + x + 1]) }
                if y + 1 < gridHeight, labels[row + gridWidth + x] != label {
                    connect(label, labels[row + gridWidth + x])
                }
            }
        }

        var depth = [Int32](repeating: -1, count: componentCount)
        var queue: [Int32] = []
        func reachEdge(_ cell: Int) {
            let label = labels[cell]
            if depth[Int(label)] < 0 {
                depth[Int(label)] = 0
                queue.append(label)
            }
        }
        for x in 0..<gridWidth {
            reachEdge(x)
            reachEdge((gridHeight - 1) * gridWidth + x)
        }
        for y in 0..<gridHeight {
            reachEdge(y * gridWidth)
            reachEdge(y * gridWidth + gridWidth - 1)
        }
        var next = 0
        while next < queue.count {
            let component = queue[next]
            next += 1
            for neighbor in neighbors[Int(component)] where depth[Int(neighbor)] < 0 {
                depth[Int(neighbor)] = depth[Int(component)] + 1
                queue.append(neighbor)
            }
        }

        var parents = [Int32](repeating: -1, count: componentCount)
        for component in 0..<componentCount where depth[component] > 0 {
            let box = boxes[component]
            var best: Int32 = -1
            var bestContains = false
            var bestArea = Int.max
            for neighbor in neighbors[component] where depth[Int(neighbor)] == depth[component] - 1 {
                let candidate = boxes[Int(neighbor)]
                let contains = candidate.contains(box)
                if (contains && !bestContains) || (contains == bestContains && candidate.area < bestArea) {
                    best = neighbor
                    bestContains = contains
                    bestArea = candidate.area
                }
            }
            parents[component] = best
        }
        return parents
    }
}
