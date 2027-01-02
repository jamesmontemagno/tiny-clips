import AppKit
import SwiftUI

// MARK: - Palette

/// A color for each highlight, by its place in the list. System colors adapt to light and dark
/// windows and to Increase Contrast. Each band also shows its tag, so color is never the only cue.
enum StudioHighlightPalette {
    static let colors: [NSColor] = [
        .systemBlue, .systemOrange, .systemGreen, .systemPink, .systemTeal, .systemIndigo, .systemBrown, .systemPurple
    ]

    static func color(for item: StudioHighlightItem) -> Color {
        Color(nsColor: colors[((item.order % colors.count) + colors.count) % colors.count])
    }
}

/// Diagonal lines across a rectangle: a cut inside a highlight, or a highlight that needs review.
struct StudioHatch: Shape {
    var spacing: CGFloat = 5

    func path(in rect: CGRect) -> Path {
        var path = Path()
        guard rect.width > 0, rect.height > 0 else { return path }
        var x = rect.minX - rect.height
        while x < rect.maxX {
            path.move(to: CGPoint(x: x, y: rect.maxY))
            path.addLine(to: CGPoint(x: x + rect.height, y: rect.minY))
            x += spacing
        }
        return path
    }
}

/// The tag of a highlight in its color: A, B, C… for the project's, the step number for a step's.
struct StudioHighlightTag: View {
    let item: StudioHighlightItem

    var body: some View {
        Text(item.tag)
            .font(.caption2.weight(.bold).monospacedDigit())
            .foregroundStyle(.white)
            .padding(.horizontal, 4)
            .frame(minWidth: 15, minHeight: 14)
            .background(Capsule().fill(StudioHighlightPalette.color(for: item)))
            .accessibilityHidden(true)
    }
}

private extension StudioLaneText {
    static func highlight(_ item: StudioHighlightItem) -> String {
        let detail = item.needsReview ? L10n.text("LaneUIReview") : seconds(item.duration)
        return item.isStep
            ? L10n.format("LaneUIStepHighlight", item.tag, item.name, detail)
            : L10n.format("LaneUIHighlightDescription", item.tag, item.name, detail)
    }
}

// MARK: - Menus

/// The Highlights lane's + menu: the ways to add a highlight.
struct StudioHighlightAddCommands: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        // The shortcut is shown in the title only: the Studio window handles Shift-I itself, and a
        // menu key equivalent would take the key first and run this command instead.
        Button(L10n.text("LaneUIHighlightAtPlayhead")) { viewModel.addHighlightAtPlayhead() }
            .accessibilityLabel(L10n.text("LaneUIHighlightShortcut"))
            .help(L10n.text("LaneUIHighlightHelp"))
        Button(L10n.text("LaneUIFromTrim")) { viewModel.addHighlightFromTrimRange() }
        let chapters = viewModel.highlightChapters
        Menu(L10n.text("LaneUIFromChapter")) {
            ForEach(chapters, id: \.id) { chapter in
                Button(StudioPlanChapters.publicTitle(chapter.workingTitle) ?? L10n.text("LaneUIUntitledChapter")) {
                    viewModel.addHighlight(fromChapter: chapter)
                }
            }
        }
        .disabled(chapters.isEmpty)
        let moments = viewModel.markedMoments
        Menu(L10n.text("LaneUIAroundMoment")) {
            ForEach(Array(moments.enumerated()), id: \.offset) { index, moment in
                Button(L10n.format("LaneUIMoment", index + 1, VideoTrimRange.formatTime(moment.projectTime))) {
                    viewModel.addHighlight(around: moment)
                }
            }
        }
        .disabled(moments.isEmpty)
    }
}

/// What a highlight's context menu and the highlight bar's ⋯ menu offer.
struct StudioHighlightCommands: View {
    @ObservedObject var viewModel: StudioViewModel
    let item: StudioHighlightItem
    var full = true

    var body: some View {
        if full {
            Button(L10n.text("LaneUIPlay")) { viewModel.playHighlight(item, loop: false) }
                .disabled(item.needsReview)
            Button(L10n.text("StudioLabelLoop")) { viewModel.playHighlight(item, loop: true) }
                .disabled(item.needsReview)
            Divider()
            Button(L10n.text("LaneUIJumpIn")) { viewModel.jumpToHighlight(item, out: false) }
                .disabled(item.needsReview)
            Button(L10n.text("LaneUIJumpOut")) { viewModel.jumpToHighlight(item, out: true) }
                .disabled(item.needsReview)
            Divider()
            Button(L10n.text("StudioLabelRename")) { viewModel.renameHighlight(item) }
                .disabled(!viewModel.canEdit(item))
            if item.needsReview {
                Button(L10n.text("StudioLabelFix")) { viewModel.fixHighlight(item) }
                    .disabled(!viewModel.canEdit(item))
            }
            Divider()
            Button(L10n.text("StudioMakeGif")) {
                viewModel.selectHighlight(item.key)
                viewModel.makeGif(of: item)
            }
            .disabled(!viewModel.canUseFrame || item.needsReview || item.duration > StudioGifRange.longest + 0.000_001)
        }
        Button(L10n.text("StudioExportVideo")) { viewModel.exportHighlightVideo(item) }
            .disabled(!viewModel.canExport || item.needsReview)
        Button(L10n.text("StudioLabelDuplicate")) { viewModel.duplicateHighlight(item) }
            .disabled(!viewModel.canEdit(item))
        Divider()
        Button(L10n.text("StudioLabelRemove"), role: .destructive) { viewModel.removeHighlight(item) }
            .disabled(!viewModel.canEdit(item))
    }
}

/// The collapsed timeline's Highlights button: picks a highlight.
struct StudioHighlightsMenu: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        Menu {
            ForEach(viewModel.highlightItems) { item in
                Button {
                    viewModel.selectHighlight(item.key, revealing: true)
                } label: {
                    Text(menuTitle(item))
                }
            }
        } label: {
            Label(L10n.text("StudioLabelHighlights"), systemImage: "highlighter")
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .buttonStyle(.bordered)
        .fixedSize()
        .help(L10n.text("LaneUISelectHighlight"))
        .accessibilityLabel(L10n.text("StudioLabelHighlights"))
        .accessibilityValue("\(viewModel.highlightItems.count)")
    }

    private func menuTitle(_ item: StudioHighlightItem) -> String {
        let length = item.needsReview ? L10n.text("LaneUIReview") : StudioLaneText.duration(item.duration)
        return L10n.format("LaneUIHighlightMenuTitle", item.tag, item.name, length)
    }
}

// MARK: - Lane

/// The Highlights lane, pinned above the trim bar and drawn in the same time: the selected clip's
/// source time. Each band is the part of a highlight that plays from this clip. Dragging a band's
/// handles or body, or across the empty lane, draws a draft here only; the project is edited once,
/// when the drag is let go.
struct StudioHighlightsLane: View {
    static let height: CGFloat = 26

    @ObservedObject var viewModel: StudioViewModel
    let window: StudioTimeWindow

    @State private var drag: StudioHighlightDrag?
    @State private var draft: Range<Double>?
    /// Where the press began: the band pressed, and its finished time under the pointer.
    @State private var press: Press?
    @State private var snapTargets: [Double] = []
    @GestureState private var holding = false
    @Environment(\.studioDragGuide) private var dragGuide

    private struct Press: Equatable {
        var key: StudioHighlightKey?
        var laneTime: Double
        var projectTime: Double?
        var moved = false
    }

    private static let space = "studioHighlightsLane"
    private let handleWidth = StudioTimelineMetrics.edgeInset

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let height = proxy.size.height
            let usable = max(1, width - handleWidth * 2)
            let bands = viewModel.highlightBands
            let selected = bands.first { $0.item.key == viewModel.selectedHighlightKey }

            ZStack(alignment: .topLeading) {
                track(usable: usable)

                if bands.isEmpty, drag == nil, viewModel.highlightItems.isEmpty {
                    emptyState
                        .frame(width: max(0, usable), height: height)
                        .offset(x: handleWidth)
                }

                if let selected, let span = laneSpan(for: selected) {
                    shading(start: span.0, end: span.1, usable: usable, width: width, height: height)
                }

                ForEach(bands) { band in
                    bandView(band, usable: usable, height: height)
                }

                if drag?.key == nil, let draft, let span = laneSpan(draft) {
                    newBand(start: span.0, end: span.1, usable: usable, height: height)
                }

                if let selected, !selected.item.needsReview, let span = laneSpan(for: selected) {
                    if !selected.continuesBefore {
                        handle(selected, isStart: true, laneTime: span.0, usable: usable)
                            .frame(height: height)
                            .offset(x: window.blockX(span.0, usable: usable) - handleWidth)
                    }
                    if !selected.continuesAfter {
                        handle(selected, isStart: false, laneTime: span.1, usable: usable)
                            .frame(height: height)
                            .offset(x: window.blockX(span.1, usable: usable))
                    }
                }

                Rectangle()
                    .fill(Color.primary.opacity(0.8))
                    .frame(width: 1, height: height)
                    .offset(x: window.x(viewModel.playhead, usable: usable))
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)

                StudioDragGuideLine(window: window, usable: usable)
            }
            .overlay(alignment: .leading) {
                if let drag, let draft, let span = laneSpan(draft) {
                    timing(draft, laneEdge: drag.part == .end ? span.1 : span.0, usable: usable)
                }
            }
            .frame(width: width, height: height, alignment: .topLeading)
            .clipped()
            .contentShape(Rectangle())
            .coordinateSpace(.named(Self.space))
            .onChange(of: holding) { _, active in if !active { finish() } }
            .onDisappear { finish() }
            .onChange(of: draft) { _, range in
                guard let drag, let range, let span = laneSpan(range) else { return }
                dragGuide?.show(at: drag.part == .end ? span.1 : span.0, viewModel: viewModel)
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel(L10n.text("StudioLabelHighlights"))
            .accessibilityHint(bands.isEmpty ? L10n.text("LaneUIEmptyHighlights") : L10n.text("LaneUIHighlightsHint"))
        }
        .frame(height: Self.height)
    }

    // MARK: Pieces

    private func track(usable: CGFloat) -> some View {
        RoundedRectangle(cornerRadius: 5)
            .fill(Color.primary.opacity(0.05))
            .contentShape(Rectangle())
            .gesture(trackGesture(usable: usable))
            .help(L10n.text("LaneUIDragHighlight"))
            .accessibilityHidden(true)
    }

    private var emptyState: some View {
        HStack(spacing: 8) {
            Text(L10n.text("LaneUIEmptyHighlights"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .allowsHitTesting(false)
            Button(L10n.text("LaneUISetIn")) { viewModel.setHighlightInAtPlayhead() }
                .buttonStyle(.link)
                .font(.caption)
                .disabled(!viewModel.canEditHighlights)
                .help(L10n.text("LaneUISetInHelp"))
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 6)
    }

    private func shading(start: Double, end: Double, usable: CGFloat, width: CGFloat, height: CGFloat) -> some View {
        let x0 = window.blockX(start, usable: usable)
        let x1 = window.blockX(end, usable: usable)
        return ZStack(alignment: .topLeading) {
            Rectangle()
                .fill(Color.primary.opacity(0.08))
                .frame(width: max(0, x0 - handleWidth), height: height)
                .offset(x: handleWidth)
            Rectangle()
                .fill(Color.primary.opacity(0.08))
                .frame(width: max(0, width - handleWidth - x1), height: height)
                .offset(x: x1)
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private func bandView(_ band: StudioHighlightBand, usable: CGFloat, height: CGFloat) -> some View {
        let item = band.item
        let isSelected = item.key == viewModel.selectedHighlightKey
        let span = laneSpan(for: band) ?? (band.sourceStart, band.sourceEnd)
        let x0 = window.blockX(span.0, usable: usable)
        let x1 = window.blockX(span.1, usable: usable)
        let bandWidth = max(6, x1 - x0)
        let bandHeight = max(0, height - 6)
        let color = StudioHighlightPalette.color(for: item)
        let foreground: Color = isSelected ? .white : .primary
        let length = item.key == drag?.key ? draft.map { $0.upperBound - $0.lowerBound } ?? item.duration : item.duration

        return Capsule()
            .fill(color.opacity(isSelected ? 0.95 : (item.needsReview ? 0.25 : 0.4)))
            .overlay { cutHatching(start: span.0, end: span.1, x0: x0, usable: usable, color: foreground) }
            .overlay {
                if item.needsReview {
                    StudioHatch().stroke(Color.orange.opacity(0.7), lineWidth: 1).clipShape(Capsule())
                }
            }
            .overlay {
                Capsule().strokeBorder(isSelected ? Color.primary : color, lineWidth: isSelected ? 1.5 : 1)
            }
            .overlay(alignment: .leading) {
                HStack(spacing: 4) {
                    if band.continuesBefore { notch(left: true, color: foreground) }
                    if bandWidth >= 24 { StudioHighlightTag(item: item) }
                    if item.needsReview, bandWidth >= 44 {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .foregroundStyle(.orange)
                    }
                    if bandWidth >= 70 {
                        Text(item.needsReview ? L10n.format("LaneUIHighlightNeedsReview", item.name) : item.name)
                            .lineLimit(1)
                            .truncationMode(.tail)
                            .layoutPriority(-1)
                    }
                    Spacer(minLength: 0)
                    if bandWidth >= 120, !item.needsReview {
                        Text(StudioLaneText.duration(length))
                            .monospacedDigit()
                    }
                    if band.continuesAfter { notch(left: false, color: foreground) }
                }
                .font(.caption2.weight(.semibold))
                .foregroundStyle(foreground)
                .padding(.horizontal, 3)
                .allowsHitTesting(false)
            }
            .frame(width: bandWidth, height: bandHeight)
            .contentShape(Capsule())
            .offset(x: x0, y: 3)
            .zIndex(isSelected ? 1 : 0)
            .gesture(bandGesture(band, usable: usable))
            .contextMenu { StudioHighlightCommands(viewModel: viewModel, item: item) }
            .help(item.needsReview
                  ? L10n.text("LaneUIReviewHelp")
                  : L10n.format("LaneUIMoveHighlight", item.name))
            .accessibilityElement()
            .accessibilityLabel(StudioLaneText.highlight(item))
            .accessibilityAddTraits(isSelected ? [.isButton, .isSelected] : .isButton)
            .accessibilityAction { viewModel.selectHighlight(item.key, revealing: true) }
            .accessibilityAction(named: Text(L10n.text("LaneUIPlay"))) { viewModel.playHighlight(item, loop: false) }
            .accessibilityAction(named: Text(item.needsReview ? L10n.text("StudioLabelFix") : L10n.text("LaneUIMakeGif"))) {
                if item.needsReview { viewModel.fixHighlight(item) } else { viewModel.makeGif(of: item) }
            }
            .accessibilityAction(named: Text(L10n.text("StudioLabelRemove"))) { viewModel.removeHighlight(item) }
    }

    private func newBand(start: Double, end: Double, usable: CGFloat, height: CGFloat) -> some View {
        let x0 = window.blockX(start, usable: usable)
        let x1 = window.blockX(end, usable: usable)
        return Capsule()
            .fill(Color.accentColor.opacity(0.35))
            .overlay { Capsule().strokeBorder(Color.accentColor, style: StrokeStyle(lineWidth: 1, dash: [3, 2])) }
            .frame(width: max(4, x1 - x0), height: max(0, height - 6))
            .offset(x: x0, y: 3)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }

    private func notch(left: Bool, color: Color) -> some View {
        Image(systemName: left ? "arrowtriangle.left.fill" : "arrowtriangle.right.fill")
            .font(.system(size: 6))
            .foregroundStyle(color.opacity(0.8))
            .accessibilityHidden(true)
    }

    /// The cuts inside a band, hatched: what the highlight leaves out of the finished video.
    private func cutHatching(start: Double, end: Double, x0: CGFloat, usable: CGFloat, color: Color) -> some View {
        ZStack(alignment: .topLeading) {
            ForEach(Array(viewModel.cuts.enumerated()), id: \.offset) { _, cut in
                let from = max(cut.start, start)
                let to = min(cut.end, end)
                if to > from {
                    let a = window.blockX(from, usable: usable)
                    let b = window.blockX(to, usable: usable)
                    StudioHatch(spacing: 4)
                        .stroke(color.opacity(0.55), lineWidth: 1)
                        .background(Color(nsColor: .windowBackgroundColor).opacity(0.55))
                        .frame(width: max(0, b - a))
                        .offset(x: a - x0)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .clipShape(Capsule())
        .allowsHitTesting(false)
    }

    private func handle(_ band: StudioHighlightBand, isStart: Bool, laneTime: Double, usable: CGFloat) -> some View {
        let item = band.item
        let color = StudioHighlightPalette.color(for: item)
        return RoundedRectangle(cornerRadius: 3)
            .fill(color)
            .frame(width: handleWidth)
            .overlay {
                Capsule()
                    .fill(Color.white.opacity(0.9))
                    .frame(width: 2, height: 12)
            }
            .contentShape(Rectangle())
            .pointerStyle(.columnResize)
            .gesture(handleGesture(band, isStart: isStart, laneTime: laneTime, usable: usable))
            .help(isStart ? L10n.text("LaneUIHighlightStartHelp") : L10n.text("LaneUIHighlightEndHelp"))
            .accessibilityElement()
            .accessibilityLabel(isStart ? L10n.format("LaneUIHighlightIn", item.name) : L10n.format("LaneUIHighlightOut", item.name))
            .accessibilityValue(item.range.map { StudioLaneText.seconds(isStart ? $0.lowerBound : $0.upperBound) } ?? "")
            .accessibilityAdjustableAction { direction in
                let frame = viewModel.highlightFrame
                switch direction {
                case .increment: nudge(item, isStart: isStart, by: frame)
                case .decrement: nudge(item, isStart: isStart, by: -frame)
                @unknown default: break
                }
            }
    }

    private func timing(_ range: Range<Double>, laneEdge: Double, usable: CGFloat) -> some View {
        let x = min(usable, max(0, CGFloat(window.fraction(laneEdge)) * usable))
        let after = x < usable / 2
        return Text(L10n.format("LaneUIHighlightTiming", range.lowerBound, range.upperBound, StudioLaneText.duration(range.upperBound - range.lowerBound)))
            .font(.caption.monospacedDigit()).foregroundStyle(.primary)
            .padding(.horizontal, 5).padding(.vertical, 1)
            .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 4))
            .fixedSize()
            .frame(width: usable, alignment: after ? .leading : .trailing)
            .offset(x: handleWidth + (after ? x + 12 : x - usable - 12))
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }

    // MARK: Geometry

    /// A finished-time range as the lane draws it on the selected clip.
    private func laneSpan(_ range: Range<Double>) -> (Double, Double)? {
        guard let start = viewModel.highlightLaneTime(forProjectTime: range.lowerBound, isStart: true),
              let end = viewModel.highlightLaneTime(forProjectTime: range.upperBound, isStart: false),
              end >= start else { return nil }
        return (start, end)
    }

    /// Where a band is drawn: its draft while it is dragged.
    private func laneSpan(for band: StudioHighlightBand) -> (Double, Double)? {
        if let drag, drag.key == band.item.key, let draft { return laneSpan(draft) }
        return (band.sourceStart, band.sourceEnd)
    }

    private func snapped(_ laneTime: Double, usable: CGFloat) -> Double {
        guard !NSEvent.modifierFlags.contains(.option), window.span > 0 else { return laneTime }
        return StudioHighlightSnap.snap(laneTime, to: snapTargets, pointsPerSecond: Double(usable) / window.span)
    }

    // MARK: Gestures

    private func trackGesture(usable: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
            .updating($holding) { _, held, _ in held = true }
            .onChanged { value in
                if press == nil {
                    let laneTime = window.time(at: value.startLocation.x, usable: usable)
                    press = Press(key: nil, laneTime: laneTime, projectTime: nil)
                }
                guard var current = press else { return }
                var active = drag
                if !current.moved {
                    guard abs(value.translation.width) >= 3, viewModel.canEditHighlights,
                          let bounds = viewModel.highlightVideoBounds else { return }
                    current.moved = true
                    snapTargets = viewModel.highlightSnapTargets(excluding: nil)
                    let startLane = snapped(current.laneTime, usable: usable)
                    guard let start = viewModel.highlightProjectTime(forLaneTime: startLane) else { return }
                    current.projectTime = start
                    press = current
                    viewModel.beginHighlightDraft()
                    active = StudioHighlightDrag(key: nil, part: .end, start: start, end: start, bounds: bounds)
                    drag = active
                }
                guard let activeDrag = active else { return }
                let lane = snapped(window.time(at: value.location.x, usable: usable), usable: usable)
                if let range = viewModel.draftHighlight(activeDrag, edgeLaneTime: lane) { draft = range }
            }
            .onEnded { _ in
                if let press, !press.moved {
                    // A click on the empty lane lets go of the selected highlight and moves the playhead.
                    viewModel.selectHighlight(nil)
                    if viewModel.canNavigateTimeline { viewModel.scrub(to: press.laneTime) }
                    self.press = nil
                    return
                }
                finish()
            }
    }

    private func bandGesture(_ band: StudioHighlightBand, usable: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
            .updating($holding) { _, held, _ in held = true }
            .onChanged { value in
                let item = band.item
                if press == nil {
                    let laneTime = window.time(at: value.startLocation.x, usable: usable)
                    press = Press(key: item.key, laneTime: laneTime,
                                  projectTime: viewModel.highlightProjectTime(forLaneTime: laneTime))
                    if viewModel.selectedHighlightKey != item.key { viewModel.selectHighlight(item.key) }
                }
                guard var current = press else { return }
                var active = drag
                if !current.moved {
                    guard abs(value.translation.width) >= 3, viewModel.canEdit(item), let range = item.range,
                          let bounds = item.bounds ?? viewModel.highlightVideoBounds else { return }
                    current.moved = true
                    press = current
                    snapTargets = viewModel.highlightSnapTargets(excluding: item.key)
                    viewModel.beginHighlightDraft()
                    active = StudioHighlightDrag(key: item.key, part: .body, start: range.lowerBound, end: range.upperBound, bounds: bounds)
                    drag = active
                }
                guard let drag = active, let grabbed = current.projectTime,
                      let pointer = viewModel.highlightProjectTime(forLaneTime: window.time(at: value.location.x, usable: usable))
                else { return }
                var start = drag.start + (pointer - grabbed)
                let length = drag.end - drag.start
                // Snap whichever end is nearer to something to snap to.
                if let laneIn = viewModel.highlightLaneTime(forProjectTime: start, isStart: true),
                   let laneOut = viewModel.highlightLaneTime(forProjectTime: start + length, isStart: false) {
                    let snappedIn = snapped(laneIn, usable: usable)
                    let snappedOut = snapped(laneOut, usable: usable)
                    let inMoved = snappedIn != laneIn
                    let outMoved = snappedOut != laneOut
                    if inMoved, !outMoved || abs(snappedIn - laneIn) <= abs(snappedOut - laneOut),
                       let time = viewModel.highlightProjectTime(forLaneTime: snappedIn) {
                        start = time
                    } else if outMoved, let time = viewModel.highlightProjectTime(forLaneTime: snappedOut) {
                        start = time - length
                    }
                }
                if let range = viewModel.draftHighlight(drag, time: start) { draft = range }
            }
            .onEnded { _ in
                if let press, !press.moved {
                    self.press = nil
                    return
                }
                finish()
            }
    }

    private func handleGesture(_ band: StudioHighlightBand, isStart: Bool, laneTime: Double, usable: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
            .updating($holding) { _, held, _ in held = true }
            .onChanged { value in
                let item = band.item
                if press == nil {
                    press = Press(key: item.key, laneTime: laneTime, projectTime: nil)
                }
                guard var current = press else { return }
                var active = drag
                if !current.moved {
                    guard viewModel.canEdit(item), let range = item.range,
                          let bounds = item.bounds ?? viewModel.highlightVideoBounds else { return }
                    current.moved = true
                    press = current
                    snapTargets = viewModel.highlightSnapTargets(excluding: item.key)
                    viewModel.beginHighlightDraft()
                    active = StudioHighlightDrag(key: item.key, part: isStart ? .start : .end,
                                                 start: range.lowerBound, end: range.upperBound, bounds: bounds)
                    drag = active
                }
                guard let drag = active else { return }
                let lane = snapped(current.laneTime + Double(value.translation.width / usable) * window.span, usable: usable)
                if let range = viewModel.draftHighlight(drag, edgeLaneTime: lane) { draft = range }
            }
            .onEnded { _ in finish() }
    }

    /// Ends a drag with one edit, the one drawn last.
    private func finish() {
        let ended = drag
        let range = draft
        drag = nil
        draft = nil
        press = nil
        snapTargets = []
        if let ended {
            dragGuide?.clear()
            viewModel.commitHighlightDraft(ended, range: range)
        }
    }

    private func nudge(_ item: StudioHighlightItem, isStart: Bool, by step: Double) {
        guard viewModel.canEdit(item), let range = item.range,
              let bounds = item.bounds ?? viewModel.highlightVideoBounds,
              let timing = StudioEditorModel.highlightTiming(
                start: range.lowerBound, end: range.upperBound, part: isStart ? .start : .end,
                time: (isStart ? range.lowerBound : range.upperBound) + step,
                bounds: bounds, frame: viewModel.highlightFrame
              ), timing.end > timing.start else { return }
        viewModel.setHighlightRange(item.key, timing.start..<timing.end)
    }
}

/// The lane's gutter: the + menu that adds a highlight.
struct StudioHighlightsGutter: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        Menu {
            StudioHighlightAddCommands(viewModel: viewModel)
        } label: {
            Image(systemName: "plus")
                .font(.caption.weight(.semibold))
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .buttonStyle(.borderless)
        .frame(width: StudioTimelineMetrics.iconColumnWidth)
        .disabled(!viewModel.canEditHighlights)
        .help(L10n.text("LaneUIAddHighlightHelp"))
        .accessibilityLabel(L10n.text("LaneUIAddHighlight"))
    }
}

// MARK: - Highlight bar

/// Under the transport while a highlight is selected: its name, In and Out in finished-video
/// seconds, its length, and what can be done with it.
struct StudioHighlightBar: View {
    @ObservedObject var viewModel: StudioViewModel
    let item: StudioHighlightItem

    @State private var name = ""
    @State private var inTime = 0.0
    @State private var outTime = 0.0
    @FocusState private var nameFocused: Bool

    var body: some View {
        HStack(spacing: 8) {
            StudioHighlightTag(item: item)

            TextField(L10n.text("StudioLabelName"), text: $name)
                .textFieldStyle(.roundedBorder)
                .frame(minWidth: 90, idealWidth: 160, maxWidth: 200)
                .focused($nameFocused)
                .disabled(!viewModel.canEdit(item))
                .onSubmit(commitName)
                .onChange(of: nameFocused) { _, focused in if !focused { commitName() } }
                .accessibilityLabel(L10n.text("StudioLabelHighlightName"))

            if item.needsReview {
                Label(L10n.text("LaneUIReview"), systemImage: "exclamationmark.triangle.fill")
                    .foregroundStyle(.orange)
                    .font(.callout)
                    .help(L10n.text("LaneUIReviewHelp"))
                Button(L10n.text("StudioLabelFix")) { viewModel.fixHighlight(item) }
                    .disabled(!viewModel.canEdit(item))
                    .help(L10n.text("LaneUIFixHighlightHelp"))
            } else {
                timeField(L10n.text("TrimIn"), value: $inTime)
                timeField(L10n.text("TrimOut"), value: $outTime)
                Text(StudioLaneText.duration(item.duration))
                    .font(.callout.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .fixedSize()
                    .accessibilityLabel(L10n.text("LaneUILength"))
                    .accessibilityValue(StudioLaneText.seconds(item.duration))
            }

            Button {
                viewModel.playHighlight(item, loop: false)
            } label: {
                Label(L10n.text("LaneUIPlay"), systemImage: "play.fill")
            }
            .disabled(item.needsReview)
            .help(L10n.text("LaneUIPlayHighlight"))

            Toggle(isOn: Binding(
                get: { viewModel.isLoopingHighlight },
                set: { looping in
                    if looping { viewModel.playHighlight(item, loop: true) } else if viewModel.isLoopingHighlight { viewModel.pause() }
                }
            )) {
                Label(L10n.text("StudioLabelLoop"), systemImage: "repeat")
            }
            .toggleStyle(.button)
            .disabled(item.needsReview)
            .help(L10n.text("LaneUILoopHighlight"))

            Button(L10n.text("StudioMakeGif")) { viewModel.makeGif(of: item) }
                .disabled(!viewModel.canUseFrame || viewModel.makeGifReason != nil)
                .help(viewModel.makeGifReason ?? L10n.text("LaneUIGifHelp"))

            Menu {
                StudioHighlightCommands(viewModel: viewModel, item: item, full: false)
            } label: {
                Image(systemName: "ellipsis")
            }
            .menuStyle(.button)
            .menuIndicator(.hidden)
            .fixedSize()
            .accessibilityLabel(L10n.text("LaneUIMoreHighlights"))
            .help(L10n.text("LaneUIMoreHighlightsHelp"))

            Spacer(minLength: 0)

            Button {
                viewModel.selectHighlight(nil)
            } label: {
                Image(systemName: "xmark")
            }
            .buttonStyle(.borderless)
            .accessibilityLabel(L10n.text("LaneUIDeselect"))
            .help(L10n.text("LaneUIDeselectHelp"))
        }
        .controlSize(.small)
        .padding(.horizontal, 8)
        .padding(.vertical, 4)
        .background(StudioHighlightPalette.color(for: item).opacity(0.1), in: RoundedRectangle(cornerRadius: 6))
        .accessibilityElement(children: .contain)
        .accessibilityLabel(StudioLaneText.highlight(item))
        .onAppear(perform: sync)
        .onChange(of: item) { _, _ in sync() }
        .onChange(of: viewModel.highlightRenameRequest) { _, _ in nameFocused = true }
        .onChange(of: inTime) { _, value in apply(start: value, end: nil) }
        .onChange(of: outTime) { _, value in apply(start: nil, end: value) }
    }

    private func timeField(_ title: String, value: Binding<Double>) -> some View {
        HStack(spacing: 3) {
            Text(title)
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            TextField(title, value: value, format: .number.precision(.fractionLength(2)))
                .textFieldStyle(.roundedBorder)
                .multilineTextAlignment(.trailing)
                .frame(width: 58)
                .disabled(!viewModel.canEdit(item))
                .accessibilityLabel(L10n.format("LaneUITimeField", title))
                .help(L10n.format("LaneUITimeFieldHelp", title))
        }
    }

    private func sync() {
        if name != item.name, !nameFocused { name = item.name }
        if let range = item.range {
            if abs(inTime - range.lowerBound) > 0.000_5 { inTime = range.lowerBound }
            if abs(outTime - range.upperBound) > 0.000_5 { outTime = range.upperBound }
        }
    }

    private func commitName() {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty || trimmed == item.name {
            name = item.name
            return
        }
        viewModel.renameHighlight(item.key, to: trimmed)
    }

    /// A typed In or Out, kept inside the video or step and at least a frame from the other end.
    private func apply(start: Double?, end: Double?) {
        guard let range = item.range, viewModel.canEdit(item) else { return }
        let newStart = start ?? range.lowerBound
        let newEnd = end ?? range.upperBound
        guard abs(newStart - range.lowerBound) > 0.000_5 || abs(newEnd - range.upperBound) > 0.000_5 else { return }
        let bounds = item.bounds ?? viewModel.highlightVideoBounds ?? range
        let frame = viewModel.highlightFrame
        let lower = min(max(bounds.lowerBound, newStart), bounds.upperBound - frame)
        let upper = min(bounds.upperBound, max(lower + frame, newEnd))
        if upper <= lower || !viewModel.setHighlightRange(item.key, lower..<upper) {
            sync()
            inTime = range.lowerBound
            outTime = range.upperBound
        }
    }
}
