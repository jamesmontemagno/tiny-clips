import CoreGraphics

/// What kind of UI an area in a snap hierarchy is. Mirrors the Windows roles (mapped there from
/// UI Automation control types) plus `area`, which the pixel-based detector uses for regions it
/// finds from visible edges.
enum RegionSnapRole: Equatable {
    case other
    case window
    case titleBar
    case menuBar
    case tab
    case toolBar
    case document
    case pane
    case group
    case list
    case tree
    case table
    case area
}

/// One candidate area in a snap hierarchy, in AppKit global points (origin bottom-left).
struct RegionSnapElement: Equatable {
    var bounds: CGRect
    var role: RegionSnapRole
}

/// The areas the user can snap to at one pointer position, ordered innermost first. The last
/// level is always the whole window.
struct RegionSnapTarget: Equatable {
    var levels: [RegionSnapElement]
    var defaultLevel: Int

    var windowLevel: Int { levels.count - 1 }

    static func window(_ frame: CGRect) -> RegionSnapTarget {
        RegionSnapTarget(levels: [RegionSnapElement(bounds: frame, role: .window)], defaultLevel: 0)
    }
}

/// A snappable on-screen window: its window-server ID, owning process and frame in AppKit
/// global points.
struct RegionSnapWindow: Equatable {
    var windowID: CGWindowID
    var ownerPID: pid_t
    var frame: CGRect

    /// The window-server frame (origin top-left of the primary display) converted to AppKit
    /// global points (origin bottom-left).
    static func appKitFrame(fromWindowServerFrame frame: CGRect, primaryScreenHeight: CGFloat) -> CGRect {
        CGRect(
            x: frame.minX,
            y: primaryScreenHeight - frame.maxY,
            width: frame.width,
            height: frame.height
        )
    }

    /// The topmost window containing `point`; `frontToBack` must be ordered front to back.
    static func topmost(in frontToBack: [RegionSnapWindow], at point: CGPoint) -> RegionSnapWindow? {
        WindowPickerHitTesting.topmostIndex(in: frontToBack.map(\.frame), containing: point)
            .map { frontToBack[$0] }
    }
}

/// Pure logic for snapping region selection to app content, ported from the Windows
/// `RegionSnapGeometry`. Every rectangle is in AppKit global points.
enum RegionSnapGeometry {
    /// Areas smaller than this in either dimension are too small to be worth snapping to.
    static let minimumLevelSize: CGFloat = 24

    /// The default target must be at least this wide so it is not a button or label.
    static let minimumDefaultWidth: CGFloat = 64

    /// The default target must be at least this tall so it is not a button or label.
    static let minimumDefaultHeight: CGFloat = 48

    /// Levels whose edges are all within this distance are treated as the same area.
    static let duplicateTolerance: CGFloat = 2

    /// Builds the snap hierarchy at a point. `innermostFirst` is the element chain under the
    /// pointer from the deepest element outwards. Elements are clipped to the window, dropped
    /// when they no longer contain the point or are too small, and near-duplicates are merged.
    /// Returns nil when the point is outside the window.
    static func resolve(
        innermostFirst: [RegionSnapElement],
        window: CGRect,
        point: CGPoint
    ) -> RegionSnapTarget? {
        guard window.contains(point) else { return nil }

        var levels: [RegionSnapElement] = []
        levels.reserveCapacity(innermostFirst.count + 1)
        for element in innermostFirst {
            let clipped = element.bounds.intersection(window)
            guard !clipped.isNull,
                  clipped.contains(point),
                  clipped.width >= minimumLevelSize,
                  clipped.height >= minimumLevelSize,
                  !nearlyEqual(clipped, window) else {
                continue
            }

            if let last = levels.last, nearlyEqual(last.bounds, clipped) {
                // Keep the inner bounds but the more meaningful role, e.g. a document inside a
                // pane of the same size reads as the document.
                if !isContainer(last.role), isContainer(element.role) {
                    levels[levels.count - 1].role = element.role
                }
                continue
            }

            levels.append(RegionSnapElement(bounds: clipped, role: element.role))
        }

        levels.append(RegionSnapElement(bounds: window, role: .window))
        return RegionSnapTarget(levels: levels, defaultLevel: defaultLevel(levels))
    }

    /// Picks the level highlighted first: the innermost sizeable container (document, pane,
    /// list…). Title bars, menu bars and tab strips act as window chrome, so pointing at them (or
    /// at anything inside them) selects the whole window.
    static func defaultLevel(_ levels: [RegionSnapElement]) -> Int {
        let window = levels.count - 1
        var index = 0
        while index < window {
            let level = levels[index]
            if isChrome(level.role) {
                return window
            }
            if isContainer(level.role),
               level.bounds.width >= minimumDefaultWidth,
               level.bounds.height >= minimumDefaultHeight {
                return index
            }
            index += 1
        }
        return max(0, window)
    }

    /// Keeps the user's level while the pointer stays within the same area: returns the index of
    /// `previous` in the new hierarchy, or the default level when it is not there.
    static func retain(_ target: RegionSnapTarget, previous: CGRect?) -> Int {
        if let previous,
           let index = target.levels.firstIndex(where: { sameBounds($0.bounds, previous) }) {
            return index
        }
        return target.defaultLevel
    }

    /// Moves outwards (positive `delta`) or inwards, clamped to the hierarchy.
    static func step(_ level: Int, delta: Int, count: Int) -> Int {
        count <= 0 ? -1 : min(max(level + delta, 0), count - 1)
    }

    static func isContainer(_ role: RegionSnapRole) -> Bool {
        switch role {
        case .document, .pane, .group, .list, .tree, .table, .area:
            return true
        default:
            return false
        }
    }

    static func isChrome(_ role: RegionSnapRole) -> Bool {
        switch role {
        case .titleBar, .menuBar, .tab:
            return true
        default:
            return false
        }
    }

    /// Short spoken and visible name for a level, e.g. "Document".
    static func describe(_ role: RegionSnapRole) -> String {
        switch role {
        case .window: return "Window"
        case .titleBar: return "Title bar"
        case .menuBar: return "Menu bar"
        case .tab: return "Tabs"
        case .toolBar: return "Toolbar"
        case .document: return "Document"
        case .pane: return "Pane"
        case .group: return "Group"
        case .list: return "List"
        case .tree: return "Tree"
        case .table: return "Table"
        case .other, .area: return "Area"
        }
    }

    /// Bounds from one probe compared with the next: equal up to floating-point noise.
    static func sameBounds(_ a: CGRect, _ b: CGRect) -> Bool {
        abs(a.minX - b.minX) < 0.5 && abs(a.minY - b.minY) < 0.5
            && abs(a.maxX - b.maxX) < 0.5 && abs(a.maxY - b.maxY) < 0.5
    }

    private static func nearlyEqual(_ a: CGRect, _ b: CGRect) -> Bool {
        abs(a.minX - b.minX) <= duplicateTolerance
            && abs(a.minY - b.minY) <= duplicateTolerance
            && abs(a.maxX - b.maxX) <= duplicateTolerance
            && abs(a.maxY - b.maxY) <= duplicateTolerance
    }
}

/// What committing the snap selection should do.
enum RegionSnapCommit: Equatable {
    /// Capture this area.
    case capture(RegionSnapElement)
    /// Wait for the lookup at the pointer's latest position; `takePendingCommit` then finishes it.
    case wait
    /// Nothing can be captured under the pointer.
    case nothing
}

/// Tracks the highlighted level while the pointer moves. Stepping with the arrow keys or the
/// scroll wheel pins that area, so it stays selected while the pointer remains inside it.
///
/// Lookups are asynchronous, so each pointer move carries the token of the lookup queued for it.
/// Only that lookup's result is applied, a highlight that no longer covers the pointer is dropped,
/// and a commit made before the lookup returns waits for it, so a click or Return always captures
/// the area found under the pointer rather than one left over from an earlier position.
struct RegionSnapSelection {
    private(set) var target: RegionSnapTarget?
    private(set) var level = -1
    private var manualBounds: CGRect?
    private var requestedToken = 0
    private var resolvedToken = 0
    /// The pointer's latest recorded position, in AppKit global coordinates.
    private(set) var pointer: CGPoint?
    /// Whether a commit is waiting for the lookup at the pointer's latest position.
    private(set) var isCommitPending = false

    var selected: RegionSnapElement? {
        guard let target, level >= 0, level < target.levels.count else { return nil }
        return target.levels[level]
    }

    /// Whether the selection comes from the lookup at the pointer's latest position.
    private var isCurrent: Bool { resolvedToken == requestedToken }

    /// Records that the pointer moved to `point` and the lookup there was queued as `token`.
    mutating func move(to point: CGPoint, token: Int) {
        requestedToken = token
        pointer = point
        if let manualBounds, !manualBounds.contains(point) {
            self.manualBounds = nil
        }
        if let selected, !selected.bounds.contains(point) {
            target = nil
            level = -1
        }
    }

    /// Applies the result of the lookup queued as `token`. Returns false, changing nothing, when a
    /// later pointer move has made it stale.
    @discardableResult
    mutating func update(_ target: RegionSnapTarget?, token: Int) -> Bool {
        guard token == requestedToken else { return false }
        resolvedToken = token
        self.target = target
        guard let target else {
            level = -1
            manualBounds = nil
            return true
        }

        level = RegionSnapGeometry.retain(target, previous: manualBounds)
        if let manualBounds, !RegionSnapGeometry.sameBounds(target.levels[level].bounds, manualBounds) {
            self.manualBounds = nil
        }
        return true
    }

    /// Returns whether the highlighted level changed.
    @discardableResult
    mutating func step(_ delta: Int) -> Bool {
        guard let target, !isCommitPending else { return false }
        let next = RegionSnapGeometry.step(level, delta: delta, count: target.levels.count)
        guard next != level else { return false }
        level = next
        manualBounds = target.levels[next].bounds
        return true
    }

    /// Commits the selection, or waits when the lookup at the pointer's latest position has not
    /// returned yet.
    mutating func commit() -> RegionSnapCommit {
        guard isCurrent else {
            isCommitPending = true
            return .wait
        }
        isCommitPending = false
        return selected.map(RegionSnapCommit.capture) ?? .nothing
    }

    /// Commits the area at `point` (a click or Return). When the pointer was last recorded
    /// elsewhere, as when a click arrives without a preceding move, `request` queues a lookup at
    /// `point` and returns its token, and the commit waits for that lookup.
    mutating func commit(at point: CGPoint, request: () -> Int) -> RegionSnapCommit {
        if pointer != point {
            move(to: point, token: request())
        }
        return commit()
    }

    /// Finishes a waiting commit once the lookup it waited for has been applied; nil otherwise.
    mutating func takePendingCommit() -> RegionSnapCommit? {
        guard isCommitPending, isCurrent else { return nil }
        return commit()
    }

    mutating func reset() {
        target = nil
        level = -1
        manualBounds = nil
        requestedToken = 0
        resolvedToken = 0
        pointer = nil
        isCommitPending = false
    }
}
