import SwiftUI
import UniformTypeIdentifiers

/// What a plan with nothing recorded shows in place of the preview and the timeline.
struct StudioPlanOnlyCanvas: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var isDropping = false

    private var segmentID: String? { viewModel.selectedSegmentID ?? viewModel.planSegments.first?.id }

    var body: some View {
        VStack(spacing: 14) {
            Image(systemName: "list.bullet.rectangle")
                .font(.system(size: 40))
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            if let segmentID, let number = viewModel.segmentNumber(segmentID),
               let segment = viewModel.planSegments.first(where: { $0.id == segmentID }) {
                Text("Record or import Segment \(number)")
                    .font(.title2.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                Text(segment.displayTitle)
                    .foregroundStyle(.secondary)
                HStack(spacing: 10) {
                    Button("Record Segment \(number)…", systemImage: "record.circle") {
                        viewModel.recordSegment(segmentID)
                    }
                    .keyboardShortcut(.defaultAction)
                    Menu("Import") {
                        Button("Video File…", systemImage: "film") { viewModel.importIntoSegment(segmentID, from: .file) }
                        Button("From Clips Library…", systemImage: "photo.on.rectangle") {
                            viewModel.importIntoSegment(segmentID, from: .library)
                        }
                    }
                    .fixedSize()
                    .accessibilityLabel("Import a video for Segment \(number)")
                }
                .disabled(!viewModel.canAssemble)
                Text("Nothing is recorded yet, so there is nothing to preview or export.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            } else {
                Text("Add a segment to the plan")
                    .font(.title2.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                Button("Add Segment", systemImage: "plus") { viewModel.addSegment() }
                    .disabled(!viewModel.canEditPlan)
            }
        }
        .padding(32)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .underPageBackgroundColor))
        .overlay {
            if isDropping, let number = segmentID.flatMap(viewModel.segmentNumber) {
                Label("Use as Segment \(number)", systemImage: "plus")
                    .padding(10)
                    .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 6))
                    .allowsHitTesting(false)
            }
        }
        .onDrop(of: [.fileURL], isTargeted: $isDropping) { providers in
            guard viewModel.canAssemble, let segmentID else { return false }
            return StudioClipDrop.receiveFiles(providers) { viewModel.importIntoSegment(segmentID, from: .dropped($0)) }
        }
    }
}
