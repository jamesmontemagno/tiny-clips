import AppKit
import SwiftUI

// MARK: - Entries

/// One searchable place in Settings: a tab, a group on a tab, or one setting in a group.
struct SettingsSearchEntry: Identifiable, Hashable {
    enum Destination: Hashable {
        case tab(SettingsTab)
        /// The Clips Library window's own settings sheet.
        case clipsLibrary
    }

    let destination: Destination
    /// The `SettingsFormSection` title the setting sits under; nil for a whole tab.
    let group: String?
    let title: String
    let detail: String?
    let keywords: [String]
    /// True when the row carries a search anchor (`SettingsToggleRow`, `SettingsSliderRow`,
    /// `SettingsActionRow`, or `.settingsSearchAnchor`). Other rows scroll to their group.
    let anchorsRow: Bool
    var groupID: String?
    var rowID: String?

    var groupAnchor: String? { groupID ?? group }
    var rowAnchor: String { rowID ?? title }

    var id: String {
        "\(destinationName)|\(groupAnchor ?? "")|\(isTab ? destinationName : rowAnchor)"
    }

    var isTab: Bool { group == nil && destination != .clipsLibrary }
    var isGroup: Bool { groupAnchor == rowAnchor }

    var tabTitle: String {
        switch destination {
        case .tab(let tab): return tab.displayTitle
        case .clipsLibrary: return L10n.text("LibraryTitle")
        }
    }

    var iconName: String {
        switch destination {
        case .tab(let tab): return tab.icon
        case .clipsLibrary: return "photo.on.rectangle"
        }
    }

    /// Where the setting is, for example "Video › Audio".
    var location: String {
        if isTab { return L10n.text("SettingsTabLabel") }
        guard let group, !isGroup, group != tabTitle else { return tabTitle }
        return "\(tabTitle) › \(group)"
    }

    private var destinationName: String {
        switch destination {
        case .tab(let tab): return tab.rawValue
        case .clipsLibrary: return "clipsLibrary"
        }
    }
}

struct SettingsSearchResult: Hashable {
    let entry: SettingsSearchEntry
    let score: Int
    /// Set when nothing matched every word, so these are only the closest matches.
    let isClosestMatch: Bool
}

// MARK: - Anchors

/// The scroll identities that Settings search jumps to.
enum SettingsSearchAnchor {
    static func row(group: String?, title: String) -> String {
        "settings-search.row:\(group ?? "")|\(title)"
    }

    static func group(_ title: String) -> String {
        "settings-search.group:\(title)"
    }
}

private struct SettingsSearchGroupKey: EnvironmentKey {
    static let defaultValue: String? = nil
}

private struct SettingsSearchHighlightKey: EnvironmentKey {
    static let defaultValue: String? = nil
}

private struct SettingsSearchRevealGroupKey: EnvironmentKey {
    static let defaultValue: String? = nil
}

extension EnvironmentValues {
    /// The title of the `SettingsFormSection` a row is in.
    var settingsSearchGroup: String? {
        get { self[SettingsSearchGroupKey.self] }
        set { self[SettingsSearchGroupKey.self] = newValue }
    }

    /// The anchor of the row Settings search just jumped to, highlighted briefly.
    var settingsSearchHighlight: String? {
        get { self[SettingsSearchHighlightKey.self] }
        set { self[SettingsSearchHighlightKey.self] = newValue }
    }

    /// A collapsed group that Settings search needs opened.
    var settingsSearchRevealGroup: String? {
        get { self[SettingsSearchRevealGroupKey.self] }
        set { self[SettingsSearchRevealGroupKey.self] = newValue }
    }
}

private struct SettingsSearchAnchorModifier: ViewModifier {
    let title: String
    @Environment(\.settingsSearchGroup) private var group
    @Environment(\.settingsSearchHighlight) private var highlight

    func body(content: Content) -> some View {
        let anchor = SettingsSearchAnchor.row(group: group, title: title)
        content
            .background {
                if highlight == anchor {
                    // The system Find highlight, the color macOS uses for "this is what you found".
                    RoundedRectangle(cornerRadius: 6)
                        .fill(Color(nsColor: .findHighlightColor).opacity(0.45))
                        .padding(-4)
                        .transition(.opacity)
                        .accessibilityHidden(true)
                }
            }
            .animation(.easeOut(duration: 0.35), value: highlight == anchor)
            .id(anchor)
    }
}

extension View {
    /// Lets Settings search scroll to and highlight this row. The helper rows add it themselves;
    /// add it to a `Picker`, `Stepper`, or `LabeledContent` row, with the row's visible title.
    func settingsSearchAnchor(_ title: String) -> some View {
        modifier(SettingsSearchAnchorModifier(title: title))
    }
}

// MARK: - Matching

/// Finds settings by keyword. Every word of the query must match a setting's title, group, tab,
/// description, or keywords (or a common synonym such as "trash" for "delete"). Titles rank above
/// groups and groups above descriptions. When nothing matches every word, the closest matches
/// are returned instead, allowing for a typo, and flagged as such.
struct SettingsSearchIndex {
    static let defaultMaxResults = 12

    private static let synonymGroups: [[String]] = [
        ["delete", "remove", "trash", "recycle", "bin", "discard"],
        ["confirm", "ask", "prompt", "warn", "warning", "confirmation"],
        ["hotkey", "hotkeys", "shortcut", "shortcuts", "keyboard", "keybinding"],
        ["mic", "microphone"],
        ["audio", "sound", "voice"],
        ["webcam", "camera", "facecam"],
        ["fps", "framerate", "frame rate"],
        ["folder", "directory", "location", "path"],
        ["startup", "login", "boot", "launch"],
        ["theme", "appearance", "dark mode", "light mode", "night mode"],
        ["cursor", "pointer", "mouse"],
        ["clipboard", "copy", "paste"],
        ["notification", "notifications", "toast", "alert"],
        ["countdown", "timer", "delay"],
        ["quality", "bitrate", "compression"],
        ["ocr", "recognize", "recognition"],
        ["agent", "agents", "mcp", "automation", "cli"],
        ["update", "updates", "upgrade"],
        ["watermark", "branding"],
        ["analytics", "stats", "statistics"],
        ["library", "clips", "manager"],
        ["screenshot", "screenshots", "capture"],
        ["video", "recording", "record"],
        ["finder", "reveal"],
    ]

    private static let synonyms: [String: [String]] = {
        var map: [String: Set<String>] = [:]
        for group in synonymGroups {
            for word in group {
                map[word, default: []].formUnion(group.filter { $0 != word })
            }
        }
        return map.mapValues { Array($0) }
    }()

    private static let phrases: [[String]] = Array(Set(synonymGroups.joined().filter { $0.contains(" ") }))
        .map { $0.split(separator: " ").map(String.init) }

    private struct Indexed {
        let entry: SettingsSearchEntry
        let title: String
        let titleWords: [String]
        let groupWords: [String]
        let groupText: String
        let sectionWords: [String]
        let sectionText: String
        let detailWords: [String]
        let detailText: String
    }

    private let indexed: [Indexed]

    init(entries: [SettingsSearchEntry]) {
        indexed = entries.map { entry in
            let titleWords = Self.tokenize(entry.title)
            let groupWords = Self.tokenize(entry.isGroup ? nil : entry.group)
            let sectionWords = Self.tokenize(entry.tabTitle)
            let detailWords = Self.tokenize([entry.detail, entry.keywords.joined(separator: " ")]
                .compactMap { $0 }
                .joined(separator: " "))
            return Indexed(
                entry: entry,
                title: titleWords.joined(separator: " "),
                titleWords: titleWords,
                groupWords: groupWords,
                groupText: groupWords.joined(separator: " "),
                sectionWords: sectionWords,
                sectionText: sectionWords.joined(separator: " "),
                detailWords: detailWords,
                detailText: detailWords.joined(separator: " ")
            )
        }
    }

    var entries: [SettingsSearchEntry] { indexed.map(\.entry) }

    func search(_ query: String, maxResults: Int = defaultMaxResults) -> [SettingsSearchResult] {
        let tokens = Self.mergePhrases(Self.tokenize(query))
        guard !tokens.isEmpty, maxResults > 0 else { return [] }

        let phrase = tokens.joined(separator: " ")
        var exact: [SettingsSearchResult] = []
        for item in indexed {
            var total = 0
            var matchedAll = true
            for token in tokens {
                let score = Self.scoreToken(item, token)
                if score == 0 {
                    matchedAll = false
                    break
                }
                total += score
            }
            guard matchedAll else { continue }

            if item.title.hasPrefix(phrase) {
                total += 200
            } else if item.title.contains(phrase) {
                total += 80
            }
            exact.append(SettingsSearchResult(entry: item.entry, score: total, isClosestMatch: false))
        }

        if !exact.isEmpty {
            return Self.rank(exact, limit: maxResults)
        }

        var closest: [SettingsSearchResult] = []
        for item in indexed {
            var total = 0
            for token in tokens {
                let score = Self.scoreToken(item, token)
                total += score == 0 ? Self.fuzzyScore(item, token) : score
            }
            if total > 0 {
                closest.append(SettingsSearchResult(entry: item.entry, score: total, isClosestMatch: true))
            }
        }
        return Self.rank(closest, limit: min(maxResults, 5))
    }

    /// Lowercases, strips accents and punctuation, and splits into words.
    static func tokenize(_ text: String?) -> [String] {
        guard let text, !text.isEmpty else { return [] }
        let folded = text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()
        return folded
            .split(whereSeparator: { !($0.isLetter || $0.isNumber) })
            .map(String.init)
    }

    private static func rank(_ results: [SettingsSearchResult], limit: Int) -> [SettingsSearchResult] {
        let sorted = results.sorted { lhs, rhs in
            if lhs.score != rhs.score { return lhs.score > rhs.score }
            if lhs.entry.isTab != rhs.entry.isTab { return lhs.entry.isTab }
            if lhs.entry.title.count != rhs.entry.title.count { return lhs.entry.title.count < rhs.entry.title.count }
            return lhs.entry.title.localizedCaseInsensitiveCompare(rhs.entry.title) == .orderedAscending
        }
        return Array(sorted.prefix(limit))
    }

    private static func scoreToken(_ item: Indexed, _ token: String) -> Int {
        var best = scoreWord(item, token)
        for alternative in synonyms[token] ?? [] {
            // A synonym counts, but a little less than the word that was typed.
            best = max(best, scoreWord(item, alternative) * 3 / 4)
        }
        return best
    }

    private static func scoreWord(_ item: Indexed, _ token: String) -> Int {
        if token.contains(" ") {
            if item.title.contains(token) { return 100 }
            if item.groupText.contains(token) { return 40 }
            if item.sectionText.contains(token) { return 30 }
            if item.detailText.contains(token) { return 25 }
            return 0
        }
        return max(
            fieldScore(item.titleWords, token, prefix: 100, contains: 50, strict: false),
            fieldScore(item.groupWords, token, prefix: 40, contains: 20, strict: true),
            fieldScore(item.sectionWords, token, prefix: 30, contains: 15, strict: true),
            fieldScore(item.detailWords, token, prefix: 25, contains: 10, strict: true)
        )
    }

    /// Outside the title, a short word must match a whole word, so "mic" does not find every
    /// description that mentions Microsoft.
    private static func fieldScore(_ words: [String], _ token: String, prefix: Int, contains: Int, strict: Bool) -> Int {
        let unspaced = token.unicodeScalars.contains { scalar in
            (0x3040...0x30FF).contains(scalar.value) || (0x3400...0x9FFF).contains(scalar.value)
                || (0xAC00...0xD7A3).contains(scalar.value)
        }
        let shortToken = strict && token.count < 4 && !unspaced
        var best = 0
        for word in words {
            if shortToken ? word == token : word.hasPrefix(token) {
                return prefix
            }
            if !shortToken, token.count >= 3 || (token.count == 2 && unspaced), word.contains(token) {
                best = contains
            }
        }
        return best
    }

    /// Joins consecutive words that form a known phrase, such as "frame rate".
    private static func mergePhrases(_ tokens: [String]) -> [String] {
        var merged: [String] = []
        var index = 0
        while index < tokens.count {
            if let phrase = phrases.first(where: { words in
                index + words.count <= tokens.count && Array(tokens[index..<(index + words.count)]) == words
            }) {
                merged.append(phrase.joined(separator: " "))
                index += phrase.count
            } else {
                merged.append(tokens[index])
                index += 1
            }
        }
        return merged
    }

    private static func fuzzyScore(_ item: Indexed, _ token: String) -> Int {
        guard token.count >= 4, !token.contains(" ") else { return 0 }
        let allowed = token.count >= 7 ? 2 : 1
        if item.titleWords.contains(where: { isNear($0, token, allowed: allowed) }) {
            return 30
        }
        return (item.groupWords + item.detailWords).contains(where: { isNear($0, token, allowed: allowed) }) ? 10 : 0
    }

    private static func isNear(_ word: String, _ token: String, allowed: Int) -> Bool {
        // Compare against the start of longer words too, so "recyle" finds "recycle".
        let candidate = word.count > token.count + allowed ? String(word.prefix(token.count + allowed)) : word
        return abs(candidate.count - token.count) <= allowed && editDistance(candidate, token) <= allowed
    }

    private static func editDistance(_ lhs: String, _ rhs: String) -> Int {
        let a = Array(lhs)
        let b = Array(rhs)
        guard !a.isEmpty else { return b.count }
        guard !b.isEmpty else { return a.count }
        var previous = Array(0...b.count)
        var current = Array(repeating: 0, count: b.count + 1)
        for i in 1...a.count {
            current[0] = i
            for j in 1...b.count {
                let cost = a[i - 1] == b[j - 1] ? 0 : 1
                current[j] = min(current[j - 1] + 1, previous[j] + 1, previous[j - 1] + cost)
            }
            swap(&previous, &current)
        }
        return previous[b.count]
    }
}

// MARK: - Catalog

/// Every setting Settings search can find. Titles and group names match the Settings views
/// exactly, which `SettingsSearchTests` checks against the source, so a renamed setting cannot
/// silently drop out of search.
enum SettingsSearchCatalog {
    static let shared = SettingsSearchIndex(entries: entries)

    static var entries: [SettingsSearchEntry] {
        var all: [SettingsSearchEntry] = []
        for tab in SettingsTab.displayCases {
            all.append(SettingsSearchEntry(destination: .tab(tab), group: nil, title: tab.displayTitle, detail: nil, keywords: tabKeywords(tab) + [tab.rawValue], anchorsRow: false))
            all.append(contentsOf: settings(on: tab))
        }
        all.append(contentsOf: clipsLibrary)
        return all
    }

    private static func tabKeywords(_ tab: SettingsTab) -> [String] {
        switch tab {
        case .shortcuts: return ["hotkeys", "keyboard"]
        case .pro: return ["subscription", "supporter", "pro", "purchase"]
        case .about: return ["version", "feedback", "bug"]
        case .agentControl: return ["mcp", "cli", "automation", "ai"]
        default: return []
        }
    }

    private static func localized(_ tab: SettingsTab, _ group: String, _ key: String, _ detail: String? = nil, keywords: [String] = []) -> SettingsSearchEntry {
        SettingsSearchEntry(destination: .tab(tab), group: L10n.text(group), title: L10n.text(key),
                            detail: detail.map(L10n.text), keywords: keywords, anchorsRow: group != key,
                            groupID: group, rowID: key)
    }

    private static func settings(on tab: SettingsTab) -> [SettingsSearchEntry] {
        switch tab {
        case .general:
            return [
                localized(.general, "GeneralStartup", "GeneralLogin", "GeneralLoginDetail"),
                localized(.general, "GeneralBehavior", "GeneralLanguage", "GeneralRestart", keywords: ["language", L10n.text("GeneralSystem")] + L10n.languages.map(L10n.name)),
                localized(.general, "GeneralBehavior", "GeneralDock", "GeneralDockDetail", keywords: ["menu bar", "command tab"]),
                localized(.general, "GeneralBehavior", "GeneralRecent", "GeneralRecentHelp"),
                localized(.general, "GeneralBehavior", "GeneralEscape", "GeneralEscapeDetail", keywords: ["escape", "unsaved"]),
                localized(.general, "GeneralNotifications", "GeneralSystemNotifications", "GeneralNotificationFooter"),
                localized(.general, "GeneralMaintenance", "GeneralResetAll", "GeneralResetDetail", keywords: ["defaults", "restore"]),
            ]
        case .captureBehavior:
            return [
                localized(.captureBehavior, "NavBehavior", "CapDisplay", "CapDisplayHelp", keywords: ["multi-monitor", "monitors", "displays", "screens"]),
                localized(.captureBehavior, "NavBehavior", "CapHints", "CapHintsDetail"),
                localized(.captureBehavior, "NavBehavior", "CapConfirm", "CapConfirmDetail"),
                localized(.captureBehavior, "NavBehavior", "CapSlow", "CapSlowHelp"),
                localized(.captureBehavior, "NavBehavior", "CapInclude", "CapIncludeDetail"),
                localized(.captureBehavior, "NavBehavior", "CapWatermark", "CapWatermarkDetail", keywords: ["branding", "overlay", "logo"]),
            ]
        case .filesAndSaving:
            return [
                localized(.filesAndSaving, "ExtraPrefSaveLocation", "ExtraPrefDefaultFolders", "ExtraPrefDefaultFoldersDetail", keywords: ["save folder", "output"]),
                localized(.filesAndSaving, "ExtraPrefSaveLocation", "ExtraPrefProjectsFolder", "ExtraPrefProjectsDetail"),
                localized(.filesAndSaving, "ExtraPrefSaveLocation", "ExtraPrefCloud", "ExtraPrefCloudHelp", keywords: ["icloud", "onedrive", "dropbox"]),
                localized(.filesAndSaving, "ExtraPrefFileNames", "ExtraPrefFileNames", "ExtraPrefTemplate", keywords: ["filename", "naming", "template", "presets"]),
                localized(.filesAndSaving, "ExtraPrefAfterSave", "ExtraPrefFinder"),
                localized(.filesAndSaving, "ExtraPrefAfterSave", "ExtraPrefSaveNotice", "ExtraPrefSaveNoticeHelp"),
                localized(.filesAndSaving, "ExtraPrefMaintenance", "ExtraPrefTemp", "ExtraPrefTempHelp", keywords: ["purge", "cache", "cleanup"]),
            ]
        case .analytics:
            return [
                localized(.analytics, "ExtraPrefStats", "ExtraPrefRange"),
                localized(.analytics, "ExtraPrefStats", "ExtraPrefResetStats", "ExtraPrefResetStatsDetail"),
                localized(.analytics, "ExtraPrefLifetime", "ExtraPrefLifetime", keywords: ["statistics", "stats", "counts"]),
                localized(.analytics, "ExtraPrefInsights", "ExtraPrefInsights", keywords: ["statistics", "stats"]),
                localized(.analytics, "ExtraPrefShare", "ExtraPrefShareSummary", "ExtraPrefShareSummaryDetail"),
            ]
        case .screenshot:
            return [
                localized(.screenshot, "ShotPrefFormat", "ShotPrefDefaultFormat", "ShotPrefDefaultFormatHelp", keywords: ["png", "jpeg", "jpg", "webp", "heic", "image"]),
                localized(.screenshot, "ShotPrefFormat", "ShotPrefFormat", "ShotPrefQualityHelp", keywords: ["quality", "compression"]),
                localized(.screenshot, "ShotPrefFormat", "ShotPrefDefaultScale", "ShotPrefDefaultScaleHelp", keywords: ["resolution", "retina", "size"]),
                localized(.screenshot, "ShotPrefBefore", "ShotPrefPickerBefore", "ShotPrefPickerBeforeHelp"),
                localized(.screenshot, "ShotPrefBefore", "ShotPrefCountdown", "ShotPrefCountdownHelp"),
                localized(.screenshot, "ShotPrefBefore", "ShotPrefFreeze", "ShotPrefFreezeHelp", keywords: ["menus", "tooltips"]),
                localized(.screenshot, "ShotPrefBefore", "ShotPrefCountdownDuration", "ShotPrefCountdownDurationHelp"),
                localized(.screenshot, "ShotPrefAfter", "ShotPrefPickerAfter", "ShotPrefPickerAfterHelp"),
                localized(.screenshot, "ShotPrefAfter", "ShotPrefOpenEditor", "ShotPrefOpenEditorHelp", keywords: ["annotate", "markup"]),
                localized(.screenshot, "ShotPrefAfter", "ShotPrefSave", "ShotPrefSaveHelp"),
                localized(.screenshot, "ShotPrefAfter", "ShotPrefDefaultTool", "ShotPrefDefaultToolHelp"),
                localized(.screenshot, "ShotPrefAfter", "ShotPrefCopy", "ShotPrefCopyHelp"),
                localized(.screenshot, "ShotPrefPreview", "ShotPrefShowPreview", "ShotPrefPreviewFooter", keywords: ["thumbnail"]),
                localized(.screenshot, "ShotPrefPreview", "ShotPrefDismiss", "ShotPrefDismissHelp", keywords: ["timeout"]),
                localized(.screenshot, "ShotPrefStyles", "ShotPrefScreenshotStyles", "ShotPrefScreenshotStylesDetail"),
                localized(.screenshot, "SettingsAdvanced", "ShotPrefExcludeClickLight", "ShotPrefExcludeClickLightDetail"),
            ]
        case .styles:
            return [
                localized(.styles, "SearchScreenshotStyles", "SearchScreenshotStyles", "SearchScreenshotDetail", keywords: ["background", "padding", "shadow"]),
                localized(.styles, "SearchStudioStyles", "SearchStudioStyles", "SearchStudioDetail", keywords: ["background", "padding", "captions"]),
            ]
        case .video:
            return [
                localized(.video, "VidPrefQuality", "VidPrefFrameRate", "VidPrefFrameRateHelp"),
                localized(.video, "VidPrefQuality", "VidPrefCodec", "VidPrefCodecHelp", keywords: ["hevc", "h264", "h265", "encoder"]),
                localized(.video, "VidPrefAudio", "VidPrefOutputAudio", "VidPrefOutputAudioDetail", keywords: ["system audio"]),
                localized(.video, "VidPrefAudio", "VidPrefRecordMic", "VidPrefRecordMicHelp"),
                localized(.video, "VidPrefAudio", "VidPrefMicInput", "VidPrefMicInputHelp", keywords: ["device", "input"]),
                localized(.video, "VidPrefAudio", "VidPrefMicLimiter", "VidPrefMicLimiterDetail", keywords: ["limiter", "clipping"]),
                localized(.video, "VidPrefAudio", "VidPrefNoise", "VidPrefNoiseDetail", keywords: ["noise", "suppression"]),
                localized(.video, "VidPrefWebcam", "VidPrefEnableWebcam", "VidPrefEnableWebcamHelp", keywords: ["picture in picture", "pip"]),
                localized(.video, "VidPrefWebcam", "VidPrefCamera", "VidPrefCameraHelp"),
                localized(.video, "VidPrefWebcam", "VidPrefShape", "VidPrefShapeHelp"),
                localized(.video, "VidPrefWebcam", "VidPrefCorner", "VidPrefCornerHelp"),
                localized(.video, "VidPrefWebcam", "VidPrefSize", "VidPrefSizeHelp"),
                localized(.video, "VidPrefBefore", "VidPrefPickerBefore", "VidPrefPickerBeforeHelp"),
                localized(.video, "VidPrefBefore", "VidPrefCountdown", "VidPrefCountdownHelp"),
                localized(.video, "VidPrefBefore", "VidPrefCountdownDuration", "VidPrefCountdownDurationHelp"),
                localized(.video, "VidPrefDuring", "VidPrefRegion", "VidPrefRegionHelp", keywords: ["border", "outline"]),
                localized(.video, "VidPrefDuring", "VidPrefAwake", "VidPrefAwakeHelp", keywords: ["screen saver", "awake"]),
                localized(.video, "VidPrefDuring", "VidPrefClicks", "VidPrefClicksHelp", keywords: ["click", "highlight"]),
                localized(.video, "VidPrefDuring", "VidPrefClickEffect", keywords: ["click", "customize"]),
                localized(.video, "VidPrefAfter", "VidPrefPickerAfter", "VidPrefPickerAfterHelp"),
                localized(.video, "VidPrefAfter", "VidPrefTrimmer", "VidPrefTrimmerHelp", keywords: ["trim", "cut"]),
                localized(.video, "VidPrefAfter", "VidPrefSave", "VidPrefSaveHelp"),
                localized(.video, "VidPrefAfter", "VidPrefCopy", "VidPrefCopyVideoHelp"),
                localized(.video, "SettingsAdvanced", "VidPrefOffset", "VidPrefOffsetDetail", keywords: ["sync", "latency", "lip sync"]),
            ]
        case .studio:
            return [
                localized(.studio, "ExtraPrefRecording", "ExtraPrefAskStudio", "ExtraPrefAskStudioHelp", keywords: ["template", "plan"]),
                localized(.studio, "ExtraPrefProjects", "ExtraPrefOpenProject", "ExtraPrefOpenProjectDetail"),
                localized(.studio, "ExtraPrefProjects", "ExtraPrefShowProject"),
                localized(.studio, "ExtraPrefStorage", "ExtraPrefRetention", "ExtraPrefRetentionHelp", keywords: ["retention", "cleanup"]),
                localized(.studio, "ExtraPrefStorage", "ExtraPrefLimit", "ExtraPrefLimitHelp", keywords: ["disk", "space", "gb"]),
                localized(.studio, "ExtraPrefStorage", "ExtraPrefClean", "ExtraPrefCleanDetail", keywords: ["disk", "space"]),
                localized(.studio, "ExtraPrefDrafts", "ExtraPrefDrafts", "ExtraPrefProjectsFooter", keywords: ["unsaved"]),
            ]
        case .teleprompter:
            return [
                localized(.teleprompter, "NavTeleprompter", "PromptEnable", "PromptEnableDetail", keywords: ["script", "notes"]),
                localized(.teleprompter, "PromptTranscript", "PromptLoad", "PromptLoadDetail", keywords: ["script", "import"]),
                localized(.teleprompter, "PromptStyle", "PromptSpeed", "PromptSpeedHelp"),
                localized(.teleprompter, "PromptStyle", "PromptSize", "PromptSizeHelp", keywords: ["font"]),
                localized(.teleprompter, "PromptStyle", "PromptHeight", "PromptHeightHelp"),
                localized(.teleprompter, "StudioLabelPreview", "StudioLabelPreview"),
            ]
        case .gif:
            return [
                localized(.gif, "VidPrefGifQuality", "VidPrefFrameRate", "VidPrefGifFrameRateHelp", keywords: ["animation"]),
                localized(.gif, "VidPrefGifQuality", "VidPrefMaxWidth", "VidPrefMaxWidthHelp", keywords: ["size", "resolution"]),
                localized(.gif, "VidPrefBefore", "VidPrefPickerBefore", "VidPrefGifPickerHelp"),
                localized(.gif, "VidPrefBefore", "VidPrefCountdown", "VidPrefCountdownHelp"),
                localized(.gif, "VidPrefBefore", "VidPrefCountdownDuration", "VidPrefCountdownDurationHelp"),
                localized(.gif, "VidPrefDuring", "VidPrefRegion", "VidPrefRegionHelp", keywords: ["border", "outline"]),
                localized(.gif, "VidPrefDuring", "VidPrefAwake", "VidPrefAwakeHelp", keywords: ["screen saver", "awake"]),
                localized(.gif, "VidPrefDuring", "VidPrefClicks", "VidPrefGifClicksHelp", keywords: ["click", "highlight"]),
                localized(.gif, "VidPrefDuring", "VidPrefClickEffect", keywords: ["click", "customize"]),
                localized(.gif, "VidPrefAfter", "VidPrefPickerAfter", "VidPrefPickerAfterHelp"),
                localized(.gif, "VidPrefAfter", "VidPrefTrimmer", "VidPrefTrimmerHelp", keywords: ["trim", "cut"]),
                localized(.gif, "VidPrefAfter", "VidPrefSave", "VidPrefSaveHelp"),
                localized(.gif, "VidPrefAfter", "VidPrefCopy", "VidPrefCopyGifHelp"),
            ]
        case .mouseClicks:
            return [
                localized(.mouseClicks, "NavVideo", "NavVideo", "ClicksFooter", keywords: ["click", "highlight", "ring"]),
                localized(.mouseClicks, "NavVideo", "SetupSize"),
                localized(.mouseClicks, "NavVideo", "ClicksStroke"),
                localized(.mouseClicks, "NavVideo", "PinOpacity"),
                localized(.mouseClicks, "NavVideo", "StudioLabelDuration"),
                localized(.mouseClicks, "MenuGif", "MenuGif", keywords: ["click", "highlight", "ring"]),
                localized(.mouseClicks, "MenuGif", "ClicksMatch", "ClicksMatchDetail"),
                localized(.mouseClicks, "ClicksLive", "ClicksApp", "ClicksAppDetail"),
            ]
        case .shortcuts:
            return shortcutEntries
        case .agentControl:
            return [
                localized(.agentControl, "AgentPrefControl", "AgentPrefAllow", "AgentPrefAllowDetail", keywords: ["mcp", "cli", "ai"]),
                localized(.agentControl, "AgentPrefPaired", "AgentPrefPaired", "AgentPrefPairedDetail", keywords: ["revoke", "permissions", "pairing"]),
                localized(.agentControl, "AgentPrefActivity", "AgentPrefAudit", "AgentPrefAuditDetail"),
                localized(.agentControl, "AgentPrefGetStarted", "AgentPrefGetStarted", "AgentPrefGetStartedDetail", keywords: ["plugin", "install", "pair"]),
                localized(.agentControl, "AgentPrefManual", "AgentPrefManual", "AgentPrefManualDetail", keywords: ["cli", "mcp", "endpoint", "toolsets", "tools"]),
            ]
        case .pro:
            return [
                localized(.pro, "StoreSupporter", "StoreSubscription", "StoreSubscriptionDetail", keywords: [L10n.text("StoreRestorePurchases"), "pro"]),
            ]
        case .about:
            let resources = [
                localized(.about, "ExtraPrefDiagnostics", "ExtraPrefSendDiagnostics", "ExtraPrefDiagnosticsDetail"),
                localized(.about, "ExtraPrefResources", "ExtraPrefFeedback", "ExtraPrefFeedbackDetail", keywords: ["bug", "issue", "github"]),
            ]
#if APPSTORE
            return resources
#else
            return resources + [
                localized(.about, "ExtraPrefUpdates", "ExtraPrefAutoUpdates", "ExtraPrefAutoUpdatesHelp", keywords: ["sparkle"]),
                localized(.about, "ExtraPrefUpdates", "ExtraPrefCheckUpdates", "ExtraPrefCheckHelp", keywords: ["version", "upgrade"]),
            ]
#endif
        }
    }

    /// The global shortcuts, grouped as the Keyboard Shortcuts tab shows them, plus its reference groups.
    static let shortcutGroups: [(key: String, actions: [HotKeyAction])] = [
        ("KeyPrefScreenshots", [.screenshot, .screenshotRegion, .screenshotScreen, .screenshotWindow]),
        ("KeyPrefRecording", [.recordVideo, .studioRecording, .recordGif, .stopRecording]),
        ("KeyPrefPrecision", [.copyTextFromRegion, .pickScreenColor]),
    ]

    private static var shortcutEntries: [SettingsSearchEntry] {
        var entries: [SettingsSearchEntry] = []
        for (key, actions) in shortcutGroups {
            entries += actions.map { action in
                SettingsSearchEntry(destination: .tab(.shortcuts), group: L10n.text(key),
                                    title: action.displayName, detail: L10n.text("KeyPrefGlobalShortcut"),
                                    keywords: ["hotkey", "shortcut"], anchorsRow: true, groupID: key,
                                    rowID: "KeyPrefAction\(action.rawValue)")
            }
        }
        entries += [
            localized(.shortcuts, "KeyPrefEditor", "KeyPrefEditor", "KeyPrefEditorFooter", keywords: ["undo", "zoom", "crop"]),
            localized(.shortcuts, "KeyPrefPlayback", "KeyPrefPlayback", "KeyPrefPlaybackFooter", keywords: ["play", "pause", "trim"]),
            localized(.shortcuts, "KeyPrefProjects", "KeyPrefProjects", "KeyPrefProjectsFooter", keywords: ["annotation", "layouts", "export"]),
            localized(.shortcuts, "KeyPrefTrimmers", "KeyPrefTrimmers", "KeyPrefTrimmersFooter", keywords: ["frame"]),
            localized(.shortcuts, "KeyPrefLibrary", "KeyPrefLibrary", "KeyPrefLibraryFooter", keywords: ["trash", "details"]),
            localized(.shortcuts, "KeyPrefNavigation", "KeyPrefNavigation", "KeyPrefNavigationFooter", keywords: ["escape", "quit"]),
        ]
        return entries
    }

    private static func library(_ group: String, _ title: String, _ detail: String? = nil, keywords: [String] = []) -> SettingsSearchEntry {
        SettingsSearchEntry(destination: .clipsLibrary, group: L10n.text(group), title: L10n.text(title),
                            detail: detail.map(L10n.text), keywords: keywords, anchorsRow: false, groupID: group, rowID: title)
    }

    /// The Clips Library keeps its own settings in a sheet of its window.
    static let clipsLibrary: [SettingsSearchEntry] = [
        library("LibPrefsDisplay", "LibPrefsTags", keywords: ["tags"]),
        library("LibPrefsDisplay", "LibPrefsNotes", keywords: ["notes"]),
        library("LibPrefsDisplay", "LibPrefsButtons"),
        library("LibPrefsDisplay", "LibPrefsCompact", keywords: ["compact"]),
        library("LibPrefsBehavior", "LibPrefsDelete", "LibPrefsDeleteDetail", keywords: ["trash", "remove"]),
        library("LibPrefsBehavior", "LibPrefsSelect"),
        library("LibPrefsBehavior", "LibPrefsIgnore", "LibPrefsIgnoreDetail"),
        library("LibPrefsDefaults", "LibPrefsRemember", keywords: ["restore", "state"]),
        library("LibPrefsDefaults", "LibPrefsView", "LibPrefsViewDetail", keywords: ["grid", "list"]),
        library("LibPrefsDefaults", "LibPrefsSort"),
        library("LibPrefsDefaults", "LibPrefsType"),
        library("LibPrefsDefaults", "LibPrefsDate"),
        library("LibPrefsAutomation", "LibPrefsInterval", keywords: ["refresh"]),
        library("LibPrefsAutomation", "LibPrefsArchive", keywords: ["archive", "cleanup"]),
    ]
}
