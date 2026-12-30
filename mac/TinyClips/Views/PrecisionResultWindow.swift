import AppKit
import SwiftUI

@MainActor
final class PrecisionResultWindow: NSWindow, NSWindowDelegate {
    enum Result {
        case color(SampledColor)
        case measurement(PrecisionMeasurement)
        case codes([String])

        var title: String {
            switch self {
            case .color: L10n.text("OverlayUISampled")
            case .measurement: L10n.text("OverlayUIMeasurement")
            case .codes: L10n.text("OverlayUICodes")
            }
        }
    }

    private var onClose: ((PrecisionResultWindow) -> Void)?

    convenience init(result: Result, onClose: @escaping (PrecisionResultWindow) -> Void) {
        self.init(contentRect: .zero, styleMask: [.titled, .closable], backing: .buffered, defer: false)
        self.onClose = onClose
        isReleasedWhenClosed = false
        delegate = self
        title = result.title
        let view = NSHostingView(rootView: PrecisionResultView(result: result) { [weak self] in self?.close() })
        contentView = view
        setContentSize(view.fittingSize)
        center()
    }

    func windowWillClose(_ notification: Notification) {
        let callback = onClose
        onClose = nil
        callback?(self)
    }
}

private struct PrecisionResultView: View {
    let result: PrecisionResultWindow.Result
    let dismiss: () -> Void
    @State private var selected: SampledColor?
    @State private var index = 0
    @State private var status = ""
    @State private var confirmingLink = false
    @State private var copiedRow: String?
    @State private var copiedRowToken = 0
    @StateObject private var copyFeedback = CopyFeedback()

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            switch result {
            case .color(let sample):
                colors(sample)
            case .measurement(let measurement):
                measurementContent(measurement)
            case .codes(let values):
                codes(values)
            }
            Divider()
            HStack {
                Text(status).font(.callout).foregroundStyle(.secondary)
                Spacer()
                if case .codes(let values) = result, let url = PrecisionBarcode.webLink(in: values[index]) {
                    Button(L10n.text("OverlayUIOpen")) { confirmingLink = true }
                        .alert(L10n.text("OverlayUIOpenConfirm"), isPresented: $confirmingLink) {
                            Button(L10n.text("GeneralCancel"), role: .cancel) {}
                            Button(L10n.text("LibraryOpenLink")) {
                                if !NSWorkspace.shared.open(url) { report(L10n.text("OverlayUIOpenFailed")) }
                            }
                        } message: {
                            Text(verbatim: url.absoluteString)
                        }
                }
                Button(L10n.text("TrimDone"), action: dismiss).keyboardShortcut(.cancelAction)
                copyAction
            }
        }
        .padding(20)
        .frame(width: 460)
        .fixedSize(horizontal: false, vertical: true)
        .onAppear {
            if case .color(let sample) = result { copy(sample.formatted(.hex), label: "HEX") }
        }
    }

    @ViewBuilder private var copyAction: some View {
        switch result {
        case .color(let sample):
            copyButton(L10n.text("OverlayUICopyAll"), key: "all") {
                copy(PrecisionColorFormat.allCases.map { (selected ?? sample).formatted($0) }.joined(separator: "\n"))
            }
            .keyboardShortcut(.defaultAction)
        case .measurement(let measurement):
            copyButton(L10n.text("OverlayUICopyAll"), key: "all") { copy(measurement.copyAll(), label: L10n.text("OverlayUIValues")) }
            copyButton(L10n.text("OverlayUICopySize"), key: "size") { copy(measurement.size, label: L10n.text("EditorLabelSize")) }
                .keyboardShortcut(.defaultAction)
        case .codes(let values):
            copyButton(L10n.text("MenuCopy"), key: "code") { copy(values[index]) }
                .keyboardShortcut(.defaultAction)
        }
    }

    /// A footer copy button that reads "Copied" after a copy. The status line already announces
    /// the copy, so the button does not announce it again.
    private func copyButton(_ title: String, key: String, perform: @escaping () -> Bool) -> some View {
        Button {
            if perform() { copyFeedback.didCopy(key, announcement: nil) }
        } label: {
            CopyFeedbackText(verbatim: title, isCopied: copyFeedback.isCopied(key))
        }
    }

    private func measurementContent(_ measurement: PrecisionMeasurement) -> some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(alignment: .center, spacing: 16) {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        Text(verbatim: measurement.size)
                            .font(.largeTitle.weight(.semibold))
                            .monospacedDigit()
                            .accessibilityAddTraits(.isHeader)
                        Text(verbatim: "px").font(.title3).foregroundStyle(.secondary)
                    }
                    .lineLimit(1)
                    .minimumScaleFactor(0.6)
                    Text(verbatim: measurement.aspectCaption).foregroundStyle(.secondary)
                    if let scaleCaption = measurement.scaleCaption {
                        Text(verbatim: scaleCaption).font(.callout).foregroundStyle(.secondary)
                    }
                }
                Spacer(minLength: 0)
                MeasurementDiagram(width: measurement.width, height: measurement.height)
            }
            VStack(spacing: 0) {
                ForEach(Array(measurement.groups.enumerated()), id: \.offset) { offset, rows in
                    if offset > 0 { Divider().padding(.vertical, 4) }
                    ForEach(rows) { row in
                        MeasurementRowButton(row: row, isCopied: copiedRow == row.id) { copyRow(row) }
                    }
                }
            }
            .padding(4)
            .background(.quaternary.opacity(0.4), in: RoundedRectangle(cornerRadius: 10))
        }
    }

    private func copyRow(_ row: PrecisionMeasurement.Row) {
        guard copy(row.copyText, label: row.spokenLabel) else { return }
        copiedRow = row.id
        copiedRowToken += 1
        let token = copiedRowToken
        Task { @MainActor in
            try? await Task.sleep(for: .milliseconds(1400))
            if copiedRowToken == token { copiedRow = nil }
        }
    }

    private func colors(_ sample: SampledColor) -> some View {
        let current = selected ?? sample
        return VStack(spacing: 12) {
            HStack(spacing: 4) {
                ForEach(sample.swatches, id: \.self) { color in
                    let hex = color.formatted(.hex)
                    Button {
                        selected = color
                        copy(hex, label: "HEX")
                    } label: {
                        RoundedRectangle(cornerRadius: 7)
                            .fill(Color(.sRGB, red: Double(color.red) / 255,
                                        green: Double(color.green) / 255, blue: Double(color.blue) / 255))
                            .frame(height: 58)
                            .overlay(RoundedRectangle(cornerRadius: 7).strokeBorder(.primary.opacity(0.15)))
                            .overlay {
                                if color == current {
                                    Image(systemName: "checkmark").font(.body.bold())
                                        .padding(5).background(.regularMaterial, in: Circle())
                                }
                            }
                    }
                    .buttonStyle(.plain)
                    .help(color == sample ? L10n.format("OverlayUIOriginalColor", hex) : hex)
                    .accessibilityLabel(color == sample ? L10n.format("OverlayUIOriginalColor", hex) : L10n.format("OverlayUIColor", hex))
                    .accessibilityAddTraits(color == current ? .isSelected : [])
                }
            }
            ForEach(PrecisionColorFormat.allCases, id: \.self) { format in
                let value = current.formatted(format)
                let key = "format.\(format.rawValue)"
                let copyTitle = L10n.format("MenuCopyItem", format.rawValue)
                HStack(spacing: 12) {
                    Text(format.rawValue).font(.headline).frame(width: 44, alignment: .leading)
                    Text(value).monospacedDigit().textSelection(.enabled)
                    Spacer()
                    Button {
                        if copy(value, label: format.rawValue) { copyFeedback.didCopy(key, announcement: nil) }
                    } label: {
                        Label {
                            Text(copyTitle)
                        } icon: {
                            CopyFeedbackIcon(isCopied: copyFeedback.isCopied(key))
                        }
                        .labelStyle(.iconOnly)
                    }
                    .help(copyTitle)
                    .accessibilityLabel(copyTitle)
                }
            }
        }
    }

    private func codes(_ values: [String]) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text(values.count == 1 ? L10n.text("OverlayUIDecoded") : L10n.format("OverlayUICodeIndex", index + 1, values.count)).font(.headline)
                Spacer()
                if values.count > 1 {
                    Button(L10n.text("OverlayUIPreviousCode"), systemImage: "chevron.left") { index -= 1; status = "" }
                        .disabled(index == 0)
                    Button(L10n.text("OverlayUINextCode"), systemImage: "chevron.right") { index += 1; status = "" }
                        .disabled(index == values.count - 1)
                }
            }
            .labelStyle(.iconOnly)
            ScrollView {
                Text(verbatim: values[index])
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(12)
            }
            .id(index)
            .frame(height: 132)
            .background(.background, in: RoundedRectangle(cornerRadius: 8))
        }
    }

    @discardableResult
    private func copy(_ text: String, label: String? = nil) -> Bool {
        guard SaveService.shared.copyTextToClipboard(text, privateCopy: true) else {
            report(L10n.text("OverlayUICopyFailed"))
            return false
        }
        report(label.map { L10n.format("MenuItemCopied", $0) } ?? L10n.text("MenuCopied"))
        return true
    }

    private func report(_ message: String) {
        status = message
        AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
    }
}

/// One measured value that copies itself, with its label, its value and a brief confirmation.
private struct MeasurementRowButton: View {
    let row: PrecisionMeasurement.Row
    let isCopied: Bool
    let copy: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: copy) {
            HStack(spacing: 8) {
                HStack(spacing: 4) {
                    Text(verbatim: row.spokenLabel)
                    if let hint = row.hint {
                        Text(verbatim: hint).font(.caption).foregroundStyle(.tertiary)
                    }
                }
                .frame(width: 124, alignment: .leading)
                HStack(alignment: .firstTextBaseline, spacing: 4) {
                    Text(verbatim: row.value).monospacedDigit()
                    if let unit = row.unit {
                        Text(verbatim: unit).font(.caption).foregroundStyle(.secondary)
                    }
                }
                Spacer(minLength: 8)
                if isCopied {
                    Text(L10n.text("MenuCopied")).font(.caption).foregroundStyle(.secondary)
                }
                Image(systemName: isCopied ? "checkmark" : "doc.on.doc")
                    .foregroundStyle(isCopied ? Color.accentColor : Color.secondary)
                    .frame(width: 16)
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 5)
            .contentShape(Rectangle())
            .background(isHovered ? Color.primary.opacity(0.07) : Color.clear, in: RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .help(L10n.format("MenuCopyItem", row.spokenLabel))
        .accessibilityLabel(row.accessibilityLabel)
    }
}

/// The measured area drawn to scale, with its width and height beside it.
private struct MeasurementDiagram: View {
    let width: Int
    let height: Int

    private static let bounds = CGSize(width: 104, height: 56)

    private var box: CGSize {
        let scale = min(Self.bounds.width / CGFloat(width), Self.bounds.height / CGFloat(height))
        return CGSize(width: max(8, CGFloat(width) * scale), height: max(8, CGFloat(height) * scale))
    }

    var body: some View {
        HStack(spacing: 6) {
            VStack(spacing: 4) {
                RoundedRectangle(cornerRadius: 2)
                    .fill(Color.accentColor.opacity(0.14))
                    .overlay(RoundedRectangle(cornerRadius: 2).strokeBorder(Color.accentColor, lineWidth: 1.5))
                    .frame(width: box.width, height: box.height)
                Text(verbatim: "\(width)")
            }
            Text(verbatim: "\(height)")
        }
        .font(.caption2)
        .monospacedDigit()
        .foregroundStyle(.secondary)
        .frame(width: 148, height: 80)
        .accessibilityHidden(true)
    }
}
