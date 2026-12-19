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
            Text("New from screenshot style").font(.headline).accessibilityAddTraits(.isHeader)
            if catalog.looks.isEmpty {
                Text("You have no screenshot styles yet. Create one in Styles, then come back.").settingsDescription()
            } else {
                Picker("Screenshot style", selection: $selection) {
                    Text("Choose a style").tag(UUID?.none)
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
                Button("Cancel", role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button("Continue") {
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
            group("Brought over exactly", report.exact)
            group("Brought over approximately", report.approximate)
            group("Skipped", report.skipped)
            group("Not brought over", report.notBroughtOver,
                  footer: "Studio styles carry colors, shape and caption looks, not these.")
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder
    private func group(_ title: String, _ keys: [StudioStyleFromScreenshot.Key], footer: String? = nil) -> some View {
        if !keys.isEmpty {
            VStack(alignment: .leading, spacing: 3) {
                Text(title).font(.subheadline.weight(.semibold)).accessibilityAddTraits(.isHeader)
                ForEach(keys, id: \.self) { key in
                    Text("• " + StudioStyleReportText.text(key)).settingsDescription()
                }
                if let footer { Text(footer).settingsDescription() }
            }
            .accessibilityElement(children: .combine)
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
