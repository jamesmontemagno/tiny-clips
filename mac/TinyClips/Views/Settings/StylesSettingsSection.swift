import SwiftUI

/// Settings > Styles: the screenshot styles and the Studio styles, each in its own list.
struct StylesSettingsSection: View {
    var body: some View {
        ScreenshotStyleSettings(catalog: .shared)
        StudioStyleSettings(catalog: .shared)
    }
}
