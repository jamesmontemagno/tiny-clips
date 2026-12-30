import SwiftUI

struct MouseClicksSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    private let clickLightURL = URL(string: "https://github.com/aurorascharff/ClickLight")!

    var body: some View {
        mouseClicksControls
    }

    @ViewBuilder
    private var mouseClicksControls: some View {
        SettingsFormSection(
            L10n.text("NavVideo"), searchID: "NavVideo",
            icon: "video",
            footer: L10n.text("ClicksFooter")
        ) {
            MouseClickOverlayControls(
                color: videoMouseClickColorBinding,
                size: Binding(
                    get: { settings.videoMouseClickSize },
                    set: { settings.videoMouseClickSize = $0 }
                ),
                strokeWidth: Binding(
                    get: { settings.videoMouseClickStrokeWidth },
                    set: { settings.videoMouseClickStrokeWidth = $0 }
                ),
                opacity: Binding(
                    get: { settings.videoMouseClickOpacity },
                    set: { settings.videoMouseClickOpacity = $0 }
                ),
                duration: Binding(
                    get: { settings.videoMouseClickDuration },
                    set: { settings.videoMouseClickDuration = $0 }
                )
            )
        }

        SettingsFormSection(L10n.text("MenuGif"), searchID: "MenuGif", icon: "photo.on.rectangle.angled") {
            SettingsToggleRow(
                title: L10n.text("ClicksMatch"), searchID: "ClicksMatch",
                description: L10n.text("ClicksMatchDetail"),
                isOn: $settings.gifMouseClicksUseVideoSettings,
                help: L10n.text("ClicksMatchHelp")
            )

            if !settings.gifMouseClicksUseVideoSettings {
                MouseClickOverlayControls(
                    color: gifMouseClickColorBinding,
                    size: Binding(
                        get: { settings.gifMouseClickSize },
                        set: { settings.gifMouseClickSize = $0 }
                    ),
                    strokeWidth: Binding(
                        get: { settings.gifMouseClickStrokeWidth },
                        set: { settings.gifMouseClickStrokeWidth = $0 }
                    ),
                    opacity: Binding(
                        get: { settings.gifMouseClickOpacity },
                        set: { settings.gifMouseClickOpacity = $0 }
                    ),
                    duration: Binding(
                        get: { settings.gifMouseClickDuration },
                        set: { settings.gifMouseClickDuration = $0 }
                    )
                )
            }
        }

        SettingsFormSection(L10n.text("ClicksLive"), searchID: "ClicksLive", icon: "cursorarrow.rays") {
            SettingsActionRow(
                title: L10n.text("ClicksApp"), searchID: "ClicksApp",
                description: L10n.text("ClicksAppDetail")
            ) {
                Link(L10n.text("ClicksGet"), destination: clickLightURL)
                    .help(L10n.text("ClicksLink"))
            }
        }
    }

    private var videoMouseClickColorBinding: Binding<NSColor> {
        Binding(
            get: { settings.videoMouseClickColor },
            set: { settings.videoMouseClickColor = $0 }
        )
    }

    private var gifMouseClickColorBinding: Binding<NSColor> {
        Binding(
            get: { settings.gifMouseClickColor },
            set: { settings.gifMouseClickColor = $0 }
        )
    }
}
