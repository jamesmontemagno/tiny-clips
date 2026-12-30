import SwiftUI

/// Picks a screenshot style and says, in plain words, what a Studio style made from it keeps.
struct StudioStyleFromScreenshotSheet: View {
    @ObservedObject private var catalog = ScreenshotLookCatalog.shared
    let onContinue: (StudioStyleFromScreenshot.Result, String) -> Void
    @State private var selection: UUID?
    @Environment(\.dismiss) private var dismiss

    private var look: ScreenshotLook? { catalog.looks.first { $0.id == selection } }
    private var result: StudioStyleFromScreenshot.Result? { look.map { StudioStyleFromScreenshot.map($0.style) } }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(L10n.text("SavedStyleFromTitle")).font(.headline).accessibilityAddTraits(.isHeader)
            if catalog.looks.isEmpty {
                Text(L10n.text("SavedStyleFromEmpty")).settingsDescription()
            } else {
                Picker(L10n.text("SavedStyleScreenshot"), selection: $selection) {
                    Text(L10n.text("SavedStyleChoose")).tag(UUID?.none)
                    ForEach(catalog.looks) { Text($0.name).tag(UUID?.some($0.id)) }
                }
                if let result {
                    StudioStyleSample(name: look?.name ?? "", style: result.style)
                    ScrollView { StudioStyleReportView(report: result.report) }
                        .frame(maxHeight: 220)
                }
            }
            HStack {
                Spacer()
                Button(L10n.text("StudioCancel"), role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("StudioLabelContinue")) {
                    guard let result, let look else { return }
                    dismiss()
                    onContinue(result, look.name)
                }
                .keyboardShortcut(.defaultAction)
                .disabled(result == nil)
            }
        }
        .padding(20)
        .frame(width: 480)
        .onAppear { selection = selection ?? catalog.looks.first?.id }
    }
}

struct StudioStyleReportView: View {
    let report: StudioStyleFromScreenshot.Report

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            group(L10n.text("SavedStyleReportExact"), report.exact)
            group(L10n.text("SavedStyleReportApproximate"), report.approximate)
            group(L10n.text("SavedStyleReportSkipped"), report.skipped)
            group(L10n.text("SavedStyleReportExcluded"), report.notBroughtOver,
                  footer: L10n.text("SavedStyleReportHelp"))
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder
    private func group(_ title: String, _ keys: [StudioStyleFromScreenshot.Key], footer: String? = nil) -> some View {
        if !keys.isEmpty {
            VStack(alignment: .leading, spacing: 3) {
                Text(title).font(.subheadline.weight(.semibold)).accessibilityAddTraits(.isHeader)
                ForEach(keys, id: \.self) { key in
                    Text("• " + reportText(key)).settingsDescription()
                }
                if let footer { Text(footer).settingsDescription() }
            }
            .accessibilityElement(children: .combine)
        }
    }

    private func reportText(_ key: StudioStyleFromScreenshot.Key) -> String {
        switch key {
        case .background: L10n.text("SavedStyleReportBackground")
        case .aspect: L10n.text("SavedStyleAspect")
        case .arrow: L10n.text("SavedStyleArrowColor")
        case .line: L10n.text("SavedStyleLineColor")
        case .pointer: L10n.text("SavedStyleReportPointer")
        case .shape: L10n.text("SavedStyleReportShape")
        case .callout: L10n.text("SavedStyleReportCallout")
        case .text: L10n.text("SavedStyleReportText")
        case .padding: L10n.text("SavedStyleReportPadding")
        case .corners: L10n.text("SavedStyleReportCorners")
        case .shadow: L10n.text("SavedStyleReportShadow")
        case .backgroundNone: L10n.text("SavedStyleReportNoBackground")
        case .backgroundKeep: L10n.text("SavedStyleReportKeep")
        case .backgroundTranslucent: L10n.text("SavedStyleReportTransparent")
        case .calloutNoBox: L10n.text("SavedStyleReportNoCallout")
        case .textNoBox: L10n.text("SavedStyleReportNoBox")
        case .strokeWidths: L10n.text("SavedStyleReportWidths")
        case .outlines: L10n.text("SavedStyleReportOutlines")
        case .fonts: L10n.text("SavedStyleReportFonts")
        case .counters: L10n.text("SavedStyleReportCounters")
        case .pointers: L10n.text("SavedStyleReportPointers")
        case .pens: L10n.text("SavedStyleReportPens")
        case .lens: L10n.text("SavedStyleReportLens")
        case .emoji: L10n.text("EditorEmoji")
        case .redaction: L10n.text("SavedStyleReportRedaction")
        }
    }
}

/// A name for a style that is not in use yet, from the one it came from.
enum StudioStyleNaming {
    @MainActor
    static func suggestion(from base: String, in catalog: StudioStyleCatalog) -> String {
        let trimmed = base.trimmingCharacters(in: .whitespacesAndNewlines)
        let root = trimmed.isEmpty ? "Studio style" : String(trimmed.prefix(StudioStyleFile.maxNameLength - 6))
        if catalog.style(named: root) == nil { return root }
        for number in 2...99 {
            let name = "\(root) \(number)"
            if catalog.style(named: name) == nil { return name }
        }
        return root
    }
}
