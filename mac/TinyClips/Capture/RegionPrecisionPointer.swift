import Foundation

/// Slows the mouse pointer while the precision modifier is held in the region picker. Each
/// physical move is scaled down and accumulated with sub-pixel precision, and the caller warps
/// the cursor to `next`'s result. Positions are in capture pixels.
struct RegionPrecisionPointer {
    static let defaultFactor = 0.125

    /// How far past the halfway point the slowed position must go before the cursor changes
    /// pixel, so hand tremor near a pixel boundary does not flip it back and forth.
    private static let hysteresis = 0.25

    let factor: Double
    private var position: (x: Double, y: Double)?
    private(set) var lastWarp = RegionPixelPoint(x: 0, y: 0)

    init() {
        factor = Self.defaultFactor
    }

    /// Fails unless `factor` is in (0, 1].
    init?(factor: Double) {
        guard factor.isFinite, factor > 0, factor <= 1 else { return nil }
        self.factor = factor
    }

    var isActive: Bool { position != nil }

    /// Takes where the cursor would be after an unslowed move and returns where it should be,
    /// or nil when it is already there. The first call after `reset` starts at the cursor.
    mutating func next(_ cursor: RegionPixelPoint) -> RegionPixelPoint? {
        guard let current = position else {
            position = (Double(cursor.x), Double(cursor.y))
            lastWarp = cursor
            return nil
        }

        let deltaX = Double(cursor.x - lastWarp.x)
        let deltaY = Double(cursor.y - lastWarp.y)
        let moved = (x: current.x + deltaX * factor, y: current.y + deltaY * factor)
        position = moved
        let target = RegionPixelPoint(
            x: Self.settle(moved.x, current: lastWarp.x),
            y: Self.settle(moved.y, current: lastWarp.y)
        )
        lastWarp = target
        return target == cursor ? nil : target
    }

    /// Re-bases after the cursor was moved deliberately, for example by an arrow nudge.
    mutating func rebase(_ cursor: RegionPixelPoint) {
        guard position != nil else { return }
        position = (Double(cursor.x), Double(cursor.y))
        lastWarp = cursor
    }

    mutating func reset() {
        position = nil
    }

    private static func settle(_ position: Double, current: Int) -> Int {
        abs(position - Double(current)) >= 0.5 + hysteresis
            ? Int(position.rounded(.toNearestOrAwayFromZero))
            : current
    }
}
