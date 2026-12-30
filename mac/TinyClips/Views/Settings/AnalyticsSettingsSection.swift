import SwiftUI
import Charts

struct AnalyticsSettingsSection: View {
    @ObservedObject var store: CaptureAnalyticsStore
    @State private var selectedRange = 7
    @State private var hiddenTypes: Set<CaptureType> = []
    @State private var hoveredDate: Date?
    @State private var showResetConfirmation = false
    @StateObject private var copyFeedback = CopyFeedback()

    private var summaries: [CaptureAnalyticsStore.DaySummary] {
        store.summaries(days: selectedRange)
    }

    private var maxDailyTotal: Int {
        let visibleTotal: (CaptureAnalyticsStore.DailyCounts) -> Int = { counts in
            CaptureType.allCases
                .filter { !hiddenTypes.contains($0) }
                .reduce(0) { $0 + counts.count(for: $1) }
        }
        return max(1, summaries.map { visibleTotal($0.counts) }.max() ?? 0)
    }

    private var hoveredSummary: CaptureAnalyticsStore.DaySummary? {
        guard let hoveredDate else { return nil }
        return summaries.min { lhs, rhs in
            abs(lhs.date.timeIntervalSince(hoveredDate)) < abs(rhs.date.timeIntervalSince(hoveredDate))
        }
    }

    var body: some View {
        SettingsFormSection(
            L10n.text("ExtraPrefStats"),
            searchID: "ExtraPrefStats",
            icon: "chart.bar",
            footer: summaries.allSatisfy({ $0.counts.totalCount == 0 })
                ? L10n.text("ExtraPrefStartChart")
                : L10n.text("ExtraPrefStatsFooter")
        ) {
            Picker(L10n.text("ExtraPrefRange"), selection: $selectedRange) {
                Text(L10n.text("LibraryLastWeek")).tag(7)
                Text(L10n.text("LibraryLastMonth")).tag(30)
            }
            .pickerStyle(.segmented)
            .settingsSearchAnchor("ExtraPrefRange")

            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 8) {
                    ForEach(CaptureType.allCases, id: \.self) { type in
                        TypeToggleChip(
                            title: type.statsLabel,
                            color: type.color,
                            isOn: !hiddenTypes.contains(type),
                            action: { toggleType(type) }
                        )
                    }
                }

                hoverDetailText
                    .settingsDescription()
                    .frame(maxWidth: .infinity, alignment: .leading)

                analyticsChart
            }
            .padding(.vertical, 4)
            .settingsSearchAnchor("ExtraPrefChart")

            HStack(spacing: 12) {
                AnalyticsTotalCard(title: L10n.text("LibraryScreenshots"), count: store.totalCount(for: .screenshot, days: selectedRange), color: .blue)
                AnalyticsTotalCard(title: L10n.text("LibraryVideos"), count: store.totalCount(for: .video, days: selectedRange), color: .red)
                AnalyticsTotalCard(title: L10n.text("LibraryGifs"), count: store.totalCount(for: .gif, days: selectedRange), color: .green)
            }
            .padding(.vertical, 4)
            .settingsSearchAnchor("ExtraPrefTotals")

            SettingsActionRow(
                title: L10n.text("ExtraPrefResetStats"),
                searchID: "ExtraPrefResetStats",
                description: L10n.text("ExtraPrefResetStatsDetail")
            ) {
                Button(L10n.text("GeneralResetButton"), role: .destructive) {
                    showResetConfirmation = true
                }
                .accessibilityLabel(L10n.text("ExtraPrefResetStatsLabel"))
            }
        }
        .confirmationDialog(
            L10n.text("ExtraPrefResetQuestion"),
            isPresented: $showResetConfirmation,
            titleVisibility: .visible
        ) {
            Button(L10n.text("GeneralReset")) {
                store.clear()
            }
            Button(L10n.text("GeneralCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            Text(L10n.text("ExtraPrefResetWarning"))
        }

        SettingsFormSection(
            L10n.text("ExtraPrefLifetime"),
            searchID: "ExtraPrefLifetime",
            icon: "sum",
            footer: L10n.format("ExtraPrefSinceStart", store.lifetimeTotals.totalCount)
        ) {
            HStack(spacing: 12) {
                AnalyticsTotalCard(title: L10n.text("LibraryScreenshots"), count: store.lifetimeTotal(for: .screenshot), color: .blue)
                AnalyticsTotalCard(title: L10n.text("LibraryVideos"), count: store.lifetimeTotal(for: .video), color: .red)
                AnalyticsTotalCard(title: L10n.text("LibraryGifs"), count: store.lifetimeTotal(for: .gif), color: .green)
            }
            .padding(.vertical, 4)
            .settingsSearchAnchor("ExtraPrefLifetimeBreakdown")
        }

        SettingsFormSection(L10n.text("ExtraPrefInsights"), searchID: "ExtraPrefInsights", icon: "sparkles") {
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.format("ExtraPrefBusiestRange", selectedRange))
                    .settingsDescription()
                Text(busiestWeekdayText)
                    .font(.body.weight(.medium))

                Chart(weekdayTotals) { item in
                    BarMark(
                        x: .value(L10n.text("ExtraPrefWeekday"), item.shortSymbol),
                        y: .value(L10n.text("ExtraPrefCaptures"), item.count)
                    )
                    .foregroundStyle(item.weekday == store.busiestWeekday(days: selectedRange)?.weekday ? Color.accentColor : Color.accentColor.opacity(0.35))
                    .accessibilityLabel(item.fullSymbol)
                    .accessibilityValue(L10n.format("ExtraPrefCaptureCount", item.count))
                }
                .frame(height: 100)
                .accessibilityLabel(L10n.text("ExtraPrefWeekChart"))
            }
            .settingsSearchAnchor("ExtraPrefWeekChart")

            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("ExtraPrefActiveHour"))
                    .settingsDescription()
                Text(mostActiveHourText)
                    .font(.body.weight(.medium))

                Chart(hourlyTotals) { item in
                    BarMark(
                        x: .value(L10n.text("ExtraPrefHour"), item.hour),
                        y: .value(L10n.text("ExtraPrefCaptures"), item.count)
                    )
                    .foregroundStyle(item.hour == store.mostActiveHour()?.hour ? Color.accentColor : Color.accentColor.opacity(0.35))
                    .accessibilityLabel(item.label)
                    .accessibilityValue(L10n.format("ExtraPrefCaptureCount", item.count))
                }
                .chartXAxis {
                    AxisMarks(values: .stride(by: 4)) { value in
                        AxisGridLine()
                        AxisTick()
                        AxisValueLabel {
                            if let hour = value.as(Int.self) {
                                Text(HourTotalDisplay.label(for: hour))
                            }
                        }
                    }
                }
                .frame(height: 100)
                .accessibilityLabel(L10n.text("ExtraPrefHourChart"))
            }
            .settingsSearchAnchor("ExtraPrefActiveHour")
        }

        SettingsFormSection(L10n.text("ExtraPrefShare"), searchID: "ExtraPrefShare", icon: "square.and.arrow.up") {
            SettingsActionRow(
                title: L10n.text("ExtraPrefShareSummary"),
                searchID: "ExtraPrefShareSummary",
                description: L10n.text("ExtraPrefShareSummaryDetail")
            ) {
                Button {
                    copySummaryToClipboard()
                } label: {
                    CopyFeedbackLabel("\(L10n.text("ExtraPrefCopySummary"))", isCopied: copyFeedback.isCopied())
                }

                ShareLink(item: summaryText) {
                    Label(L10n.text("LibraryShareAction"), systemImage: "square.and.arrow.up")
                }
            }
        }
    }

    private var analyticsChart: some View {
        Chart(chartEntries) { entry in
            BarMark(
                x: .value(L10n.text("ExtraPrefDay"), entry.date, unit: .day),
                y: .value(L10n.text("ExtraPrefCaptures"), entry.count)
            )
            .foregroundStyle(entry.type.color)
            .accessibilityLabel(L10n.format("ExtraPrefChartLabel", entry.type.statsLabel, entry.date.formatted(date: .abbreviated, time: .omitted)))
            .accessibilityValue(entry.count.formatted())
        }
        .chartXAxis {
            AxisMarks(values: .stride(by: .day, count: selectedRange == 7 ? 1 : 5)) { value in
                AxisGridLine()
                AxisTick()
                AxisValueLabel {
                    if let date = value.as(Date.self) {
                        Text(date, format: selectedRange == 7
                            ? .dateTime.weekday(.narrow)
                            : .dateTime.month(.abbreviated).day())
                    }
                }
            }
        }
        .chartYScale(domain: 0...maxDailyTotal)
        .frame(height: 220)
        .accessibilityLabel(L10n.text("ExtraPrefChart"))
        .chartOverlay { proxy in
            GeometryReader { geometry in
                Rectangle()
                    .fill(.clear)
                    .contentShape(Rectangle())
                    .onContinuousHover { phase in
                        switch phase {
                        case .active(let location):
                            guard let plotFrame = proxy.plotFrame else { return }
                            let frame = geometry[plotFrame]
                            let originX = frame.origin.x
                            if let date: Date = proxy.value(atX: location.x - originX) {
                                hoveredDate = date
                            }
                        case .ended:
                            hoveredDate = nil
                        }
                    }
            }
        }
    }

    // MARK: - Chart data

    private var chartEntries: [AnalyticsChartEntry] {
        summaries.flatMap { summary in
            CaptureType.allCases
                .filter { !hiddenTypes.contains($0) }
                .map { type in
                    AnalyticsChartEntry(date: summary.date, type: type, count: summary.counts.count(for: type))
                }
        }
    }

    private var weekdayTotals: [WeekdayTotalDisplay] {
        store.weekdayTotals(days: selectedRange).map(WeekdayTotalDisplay.init)
    }

    private var hourlyTotals: [HourTotalDisplay] {
        store.hourlyBreakdown().map(HourTotalDisplay.init)
    }

    private var hoverDetailText: Text {
        guard let hoveredSummary else {
            return Text(L10n.text("ExtraPrefHover"))
        }
        let counts = hoveredSummary.counts
        let dateText = hoveredSummary.date.formatted(date: .abbreviated, time: .omitted)
        return Text(L10n.format("ExtraPrefDailyCounts", dateText, counts.screenshotCount, counts.videoCount, counts.gifCount))
    }

    private var busiestWeekdayText: String {
        guard let busiest = store.busiestWeekday(days: selectedRange) else {
            return L10n.text("ExtraPrefNoRange")
        }
        return L10n.format("ExtraPrefPeak", WeekdayTotalDisplay(busiest).fullSymbol, busiest.count)
    }

    private var mostActiveHourText: String {
        guard let busiest = store.mostActiveHour() else {
            return L10n.text("ExtraPrefNoCaptures")
        }
        return L10n.format("ExtraPrefPeak", HourTotalDisplay.label(for: busiest.hour), busiest.count)
    }

    private var summaryText: String {
        let screenshotCount = store.totalCount(for: .screenshot, days: selectedRange)
        let videoCount = store.totalCount(for: .video, days: selectedRange)
        let gifCount = store.totalCount(for: .gif, days: selectedRange)
        var lines = [
            L10n.format("ExtraPrefSummaryTitle", selectedRange),
            L10n.format("ExtraPrefSummaryShots", screenshotCount),
            L10n.format("ExtraPrefSummaryVideos", videoCount),
            L10n.format("ExtraPrefSummaryGifs", gifCount),
        ]

        if let busiestDay = store.busiestWeekday(days: selectedRange) {
            lines.append(L10n.format("ExtraPrefSummaryDay", WeekdayTotalDisplay(busiestDay).fullSymbol, busiestDay.count))
        }
        if let busiestHour = store.mostActiveHour() {
            lines.append(L10n.format("ExtraPrefSummaryHour", HourTotalDisplay.label(for: busiestHour.hour)))
        }
        lines.append(L10n.format("ExtraPrefSummaryTotal", store.lifetimeTotals.totalCount))

        return lines.joined(separator: "\n")
    }

    // MARK: - Actions

    private func toggleType(_ type: CaptureType) {
        if hiddenTypes.contains(type) {
            hiddenTypes.remove(type)
        } else if hiddenTypes.count < CaptureType.allCases.count - 1 {
            // Keep at least one series visible so the chart never goes fully blank.
            hiddenTypes.insert(type)
        }
    }

    private func copySummaryToClipboard() {
        guard SaveService.shared.copyTextToClipboard(summaryText) else {
            SaveService.shared.showError(L10n.text("ExtraPrefSummaryError"))
            return
        }
        copyFeedback.didCopy()
    }
}

// MARK: - Supporting views

private struct TypeToggleChip: View {
    let title: String
    let color: Color
    let isOn: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Label(title, systemImage: isOn ? "checkmark.circle.fill" : "circle")
                .font(.caption)
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 10)
        .padding(.vertical, 5)
        .background(isOn ? color.opacity(0.18) : Color.gray.opacity(0.12), in: Capsule())
        .foregroundStyle(isOn ? color : .secondary)
        .accessibilityAddTraits(isOn ? [.isSelected] : [])
        .accessibilityHint(isOn ? L10n.format("ExtraPrefHideType", title) : L10n.format("ExtraPrefShowType", title))
    }
}

struct AnalyticsTotalCard: View {
    let title: String
    let count: Int
    let color: Color

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Label(title, systemImage: "circle.fill")
                .font(.caption)
                .foregroundStyle(color)
            Text(count.formatted())
                .font(.title2.weight(.semibold))
                .monospacedDigit()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(12)
        .background(color.opacity(0.12), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue(count.formatted())
    }
}

// MARK: - Chart entry models

private struct AnalyticsChartEntry: Identifiable {
    let date: Date
    let type: CaptureType
    let count: Int

    var id: String {
        "\(date.timeIntervalSinceReferenceDate)-\(type.rawValue)"
    }
}

private struct WeekdayTotalDisplay: Identifiable {
    let weekday: Int
    let count: Int

    init(_ total: CaptureAnalyticsStore.WeekdayTotal) {
        weekday = total.weekday
        count = total.count
    }

    var id: Int { weekday }

    /// `Calendar` weekday is 1-based (1 = Sunday); `shortWeekdaySymbols` is 0-based.
    var shortSymbol: String {
        let symbols = calendar.shortWeekdaySymbols
        let index = weekday - 1
        guard symbols.indices.contains(index) else { return "" }
        return symbols[index]
    }

    var fullSymbol: String {
        let symbols = calendar.weekdaySymbols
        let index = weekday - 1
        guard symbols.indices.contains(index) else { return "" }
        return symbols[index]
    }

    private var calendar: Calendar {
        var result = Calendar.current
        result.locale = L10n.locale
        return result
    }
}

private struct HourTotalDisplay: Identifiable {
    let hour: Int
    let count: Int

    init(_ total: CaptureAnalyticsStore.HourTotal) {
        hour = total.hour
        count = total.count
    }

    var id: Int { hour }

    var label: String {
        Self.label(for: hour)
    }

    static func label(for hour: Int) -> String {
        var components = DateComponents()
        components.hour = hour
        components.minute = 0
        guard let date = Calendar.current.date(from: components) else {
            return "\(hour)"
        }
        return date.formatted(.dateTime.hour())
    }
}

// MARK: - CaptureType display helpers

extension CaptureType: CaseIterable {
    public static var allCases: [CaptureType] { [.screenshot, .video, .gif] }
}

extension CaptureType {
    fileprivate var statsLabel: String {
        switch self {
        case .screenshot: return L10n.text("LibraryScreenshot")
        case .video: return L10n.text("LibraryVideo")
        case .gif: return "GIF"
        }
    }

    var color: Color {
        switch self {
        case .screenshot:
            return .blue
        case .video:
            return .red
        case .gif:
            return .green
        }
    }
}
