import AppKit
import SwiftUI

struct BackgroundGalleryItem: Decodable, Identifiable {
    let id: String
    let name: String
    let studioFileName: String
    let imageURL: URL
    let thumbnail: NSImage

    var displayName: String {
        switch id {
        case "porcelain-fold": L10n.text("BackdropPorcelain")
        case "cobalt-silk": L10n.text("BackdropCobalt")
        case "apricot-dunes": L10n.text("BackdropApricot")
        case "jade-glass": L10n.text("BackdropJade")
        case "lavender-mist": L10n.text("BackdropLavender")
        case "obsidian-flow": L10n.text("BackdropObsidian")
        case "rose-petal": L10n.text("BackdropRose")
        case "arctic-tide": L10n.text("BackdropArctic")
        case "sage-linen": L10n.text("BackdropSage")
        case "prism-bloom": L10n.text("BackdropPrism")
        case "midnight-aurora": L10n.text("BackdropMidnight")
        default: name
        }
    }

    private enum CodingKeys: String, CodingKey { case id, name, studioFileName }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decode(String.self, forKey: .id)
        name = try values.decode(String.self, forKey: .name)
        studioFileName = try values.decode(String.self, forKey: .studioFileName)
        guard let imageURL = Bundle.main.url(forResource: id, withExtension: "jpg", subdirectory: "backgrounds/images"),
              let thumbnailURL = Bundle.main.url(forResource: id, withExtension: "jpg", subdirectory: "backgrounds/thumbnails"),
              let thumbnail = NSImage(contentsOf: thumbnailURL) else {
            throw CocoaError(.fileReadNoSuchFile)
        }
        self.imageURL = imageURL
        self.thumbnail = thumbnail
    }

    static let catalog: Result<[BackgroundGalleryItem], Error> = Result {
        guard let url = Bundle.main.url(forResource: "catalog", withExtension: "json", subdirectory: "backgrounds") else {
            throw CocoaError(.fileReadNoSuchFile)
        }
        return try JSONDecoder().decode([BackgroundGalleryItem].self, from: Data(contentsOf: url))
    }
}

struct BackgroundGallery: View {
    let selectedFileName: String?
    let onSelect: (BackgroundGalleryItem) -> Void
    let onChooseCustomImage: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(L10n.text("BackdropGallery"))
                .font(.caption)
                .foregroundStyle(.secondary)
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 8), count: 4), spacing: 8) {
                Button(action: onChooseCustomImage) {
                    Image(systemName: "photo.badge.plus")
                        .font(.system(size: 20))
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                        .aspectRatio(1, contentMode: .fit)
                        .overlay {
                            RoundedRectangle(cornerRadius: 6)
                                .strokeBorder(Color.secondary, style: StrokeStyle(lineWidth: 1, dash: [4, 3]))
                        }
                        .contentShape(RoundedRectangle(cornerRadius: 6))
                }
                .buttonStyle(.plain)
                .help(L10n.text("BackdropChoose"))
                .accessibilityLabel(L10n.text("BackdropCustom"))
                if case .success(let items) = BackgroundGalleryItem.catalog {
                    ForEach(items) { item in
                        let selected = selectedFileName == item.imageURL.lastPathComponent || selectedFileName == item.studioFileName
                        Button {
                            onSelect(item)
                        } label: {
                            Image(nsImage: item.thumbnail)
                                .resizable()
                                .aspectRatio(1, contentMode: .fit)
                                .clipShape(RoundedRectangle(cornerRadius: 6))
                                .overlay {
                                    RoundedRectangle(cornerRadius: 6)
                                        .strokeBorder(selected ? Color.accentColor : Color.secondary.opacity(0.3), lineWidth: selected ? 3 : 1)
                                }
                                .overlay(alignment: .topTrailing) {
                                    if selected {
                                        Image(systemName: "checkmark.circle.fill")
                                            .symbolRenderingMode(.palette)
                                            .foregroundStyle(.white, Color.accentColor)
                                            .padding(4)
                                    }
                                }
                                .contentShape(RoundedRectangle(cornerRadius: 6))
                        }
                        .buttonStyle(.plain)
                        .help(item.displayName)
                        .accessibilityLabel(L10n.format("BackdropName", item.displayName))
                        .accessibilityValue(selected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
                    }
                }
            }
            if case .failure(let error) = BackgroundGalleryItem.catalog {
                Text(L10n.format("BackdropFailure", error.localizedDescription))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .textSelection(.enabled)
            }
        }
    }
}
