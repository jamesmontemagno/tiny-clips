import Foundation

/// Resolve once per process. A new panel opened after a Settings change must
/// still speak the same language as the menu bar and any existing editors.
enum L10n {
    static let preferenceKey = "appLanguage"
    static let languages = ["en", "es", "fr", "de", "pt-BR", "it", "ja", "zh-Hans", "ko"]
    static let launchPreference = validated(UserDefaults.standard.string(forKey: preferenceKey))
    static let language = resolve(launchPreference, preferred: Bundle.main.preferredLocalizations)
    static let locale = interfaceLocale(for: launchPreference, current: .current)
    private static let pluralLocale = Locale(identifier: language)

    static func interfaceLocale(for preference: String, current: Locale) -> Locale {
        guard !preference.isEmpty else { return current }
        // Keep both the user's region and their overrides, even for tags such as pt-BR.
        let selected = Locale.Language.Components(identifier: preference)
        var components = Locale.Components(locale: current)
        components.languageComponents.languageCode = selected.languageCode
        components.languageComponents.script = selected.script
        return Locale(components: components)
    }

    static func validated(_ preference: String?) -> String {
        guard let preference, !preference.isEmpty else { return "" }
        guard languages.contains(preference) else {
            NSLog("Unknown Tiny Clips interface language; using system preferences.")
            return ""
        }
        return preference
    }

    static func resolve(_ preference: String, preferred: [String]) -> String {
        let tag = validated(preference)
        if !tag.isEmpty { return tag }
        return Bundle.preferredLocalizations(from: languages, forPreferences: preferred).first ?? "en"
    }

    static func name(_ tag: String) -> String {
        Locale(identifier: tag).localizedString(forIdentifier: tag) ?? tag
    }

    private static func bundle(for tag: String) -> Bundle? {
        guard let url = Bundle.main.url(forResource: tag, withExtension: "lproj") else { return nil }
        return Bundle(url: url)
    }

    private static let english = bundle(for: "en")
    private static let selected = bundle(for: language)

    static func text(_ key: String) -> String {
        if let value = selected?.localizedString(forKey: key, value: nil, table: "AppStrings"),
           value != key, !value.isEmpty {
            return value
        }
        NSLog("Missing Tiny Clips localization: %@ (%@)", key, language)
        return english?.localizedString(forKey: key, value: "Text unavailable", table: "AppStrings")
            ?? "Text unavailable"
    }

    static func format(_ key: String, _ arguments: CVarArg...) -> String {
        String(format: text(key), locale: Locale.current, arguments: arguments)
    }

    static func count(_ key: String, _ number: Int) -> String {
        // String Catalog plural selection follows the interface language, not the region.
        String(format: text(key), locale: pluralLocale, arguments: [number])
    }
}
