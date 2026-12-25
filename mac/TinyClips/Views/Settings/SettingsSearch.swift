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

    var id: String {
        "\(destinationName)|\(group ?? "")|\(title)"
    }

    var isTab: Bool { group == nil && destination != .clipsLibrary }
    var isGroup: Bool { group == title }

    var tabTitle: String {
        switch destination {
        case .tab(let tab): return tab.rawValue
        case .clipsLibrary: return "Clips Library"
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
        if isTab { return "Settings tab" }
        guard let group, group != title, group != tabTitle else { return tabTitle }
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
            let groupWords = Self.tokenize(entry.group == entry.title ? nil : entry.group)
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
        let shortToken = strict && token.count < 4
        var best = 0
        for word in words {
            if shortToken ? word == token : word.hasPrefix(token) {
                return prefix
            }
            if !shortToken, token.count >= 3, word.contains(token) {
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
            all.append(SettingsSearchEntry(destination: .tab(tab), group: nil, title: tab.rawValue, detail: nil, keywords: tabKeywords(tab), anchorsRow: false))
            all.append(contentsOf: settings(on: tab))
        }
        all.append(contentsOf: clipsLibrary)
        return all
    }

    private static func row(_ tab: SettingsTab, _ group: String, _ title: String, _ detail: String? = nil, keywords: [String] = [], anchored: Bool = true) -> SettingsSearchEntry {
        SettingsSearchEntry(destination: .tab(tab), group: group, title: title, detail: detail, keywords: keywords, anchorsRow: anchored)
    }

    private static func group(_ tab: SettingsTab, _ title: String, _ detail: String? = nil, keywords: [String] = []) -> SettingsSearchEntry {
        SettingsSearchEntry(destination: .tab(tab), group: title, title: title, detail: detail, keywords: keywords, anchorsRow: false)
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

    private static func settings(on tab: SettingsTab) -> [SettingsSearchEntry] {
        switch tab {
        case .general:
            return [
                row(.general, "Startup", "Launch at login", "Start TinyClips when you log in."),
                row(.general, "App Behavior", "Show TinyClips in Dock", "Also adds TinyClips to the ⌘⇥ app switcher.", keywords: ["menu bar", "command tab"]),
                row(.general, "App Behavior", "Recent captures to show", "How many captures appear in the menu bar’s Recent Captures popover."),
                row(.general, "App Behavior", "Confirm before closing editors with Esc", "Ask before Esc closes an editor with unsaved work.", keywords: ["escape", "unsaved"]),
                row(.general, "Notifications", "System notifications", "Allow notifications for saved captures and background tasks."),
                row(.general, "Maintenance", "Reset all settings", "Return every setting to its default.", keywords: ["defaults", "restore"]),
            ]
        case .captureBehavior:
            return [
                row(.captureBehavior, "Capture Behavior", "When capturing a display", "Ask for a display or capture one automatically.", keywords: ["multi-monitor", "monitors", "displays", "screens"]),
                row(.captureBehavior, "Capture Behavior", "Show region capture instructions", "Show keyboard hints, coordinates, and dimensions while selecting a region."),
                row(.captureBehavior, "Capture Behavior", "Confirm region selection", "Review the selected region and press Return to capture it."),
                row(.captureBehavior, "Capture Behavior", "Include TinyClips in captures", "For demos and development. TinyClips windows can appear in captures and in window selection."),
                row(.captureBehavior, "Capture Behavior", "Show watermark", "Adds 'Captured on Tiny Clips' to the bottom-right corner of screenshots, recordings, and GIFs.", keywords: ["branding", "overlay", "logo"]),
            ]
        case .filesAndSaving:
            return [
                row(.filesAndSaving, "Save Location", "Use default folders", "Screenshots go to Pictures/TinyClips. Videos and GIFs go to Movies/TinyClips.", keywords: ["save folder", "output"]),
                row(.filesAndSaving, "Save Location", "Warn when saving to cloud-synced folders", keywords: ["icloud", "onedrive", "dropbox"]),
                group(.filesAndSaving, "File Names", "Choose a file name template.", keywords: ["filename", "naming", "template", "presets"]),
                row(.filesAndSaving, "After Saving", "Show in Finder after save"),
                row(.filesAndSaving, "After Saving", "Show notification after save"),
                row(.filesAndSaving, "Maintenance", "Temporary files", "Open or purge temporary capture files.", keywords: ["purge", "cache", "cleanup"]),
                row(.filesAndSaving, "Maintenance", "Studio projects folder", "Where new Studio projects are saved."),
            ]
        case .analytics:
            return [
                row(.analytics, "Capture Stats", "Time range"),
                row(.analytics, "Capture Stats", "Reset stats", "Clears all local counts, including lifetime totals."),
                group(.analytics, "Lifetime Totals", keywords: ["statistics", "stats", "counts"]),
                group(.analytics, "Insights", keywords: ["statistics", "stats"]),
                row(.analytics, "Share", "Share a summary", "A quick text summary of your capture activity for the selected range."),
            ]
        case .screenshot:
            return [
                row(.screenshot, "Format", "Default format", "The file format for screenshots.", keywords: ["png", "jpeg", "jpg", "webp", "heic", "image"]),
                group(.screenshot, "Format", "Image format, JPEG and WebP quality, and scale.", keywords: ["quality", "compression"]),
                row(.screenshot, "Format", "Default scale", "Resize the saved screenshot relative to captured pixels.", keywords: ["resolution", "retina", "size"]),
                row(.screenshot, "Before Capture", "Show capture picker before screenshot"),
                row(.screenshot, "Before Capture", "Countdown before screenshot"),
                row(.screenshot, "Before Capture", "Freeze before selecting", "Freeze the displays before choosing an area.", keywords: ["menus", "tooltips"]),
                row(.screenshot, "Before Capture", "Countdown duration", "Shown while the countdown is on."),
                row(.screenshot, "After Capture", "Show capture picker after screenshot"),
                row(.screenshot, "After Capture", "Open editor after capture", "Annotate or crop after capture.", keywords: ["annotate", "markup"]),
                row(.screenshot, "After Capture", "Save file to disk"),
                row(.screenshot, "After Capture", "Default editor tool", "The tool selected when the screenshot editor opens."),
                row(.screenshot, "After Capture", "Copy to clipboard", "Copy screenshots to the clipboard as an image."),
                row(.screenshot, "Floating Preview", "Show floating preview", "A thumbnail you can drag to share.", keywords: ["thumbnail"]),
                row(.screenshot, "Floating Preview", "Dismiss after", "Shown while the floating preview is on.", keywords: ["timeout"]),
                row(.screenshot, "Styles", "Screenshot styles", "Create, edit, and delete the styles you choose in the screenshot editor."),
                row(.screenshot, "Advanced", "Exclude ClickLight overlays", "Keeps ClickLight overlays out of screenshots."),
            ]
        case .styles:
            return [
                group(.styles, "Screenshot styles", "Defaults for the canvas and each screenshot editor tool.", keywords: ["background", "padding", "shadow"]),
                group(.styles, "Studio styles", "The look of a Studio project: background, frame, camera, pointer and captions.", keywords: ["background", "padding", "captions"]),
            ]
        case .video:
            return [
                row(.video, "Video Quality", "Frame rate", "24, 30, or 60 fps."),
                row(.video, "Video Quality", "Video codec", "H.264 or H.265 / HEVC.", keywords: ["hevc", "h264", "h265", "encoder"]),
                row(.video, "Audio", "Record output audio", "Records the current system mix.", keywords: ["system audio"]),
                row(.video, "Audio", "Record microphone"),
                row(.video, "Audio", "Microphone input", "Which microphone to record.", keywords: ["device", "input"]),
                row(.video, "Audio", "Limit microphone peaks", "Softens loud peaks before encoding to prevent distortion.", keywords: ["limiter", "clipping"]),
                row(.video, "Audio", "Reduce background and wind noise", "Uses macOS noise removal when the microphone supports it.", keywords: ["noise", "suppression"]),
                row(.video, "Webcam Overlay", "Enable webcam overlay by default", keywords: ["picture in picture", "pip"]),
                row(.video, "Webcam Overlay", "Camera", "Which camera the webcam overlay uses."),
                row(.video, "Webcam Overlay", "Shape", "Webcam overlay shape: circle or rectangle."),
                row(.video, "Webcam Overlay", "Corner", "Where the webcam overlay sits."),
                row(.video, "Webcam Overlay", "Size", "Webcam overlay size."),
                row(.video, "Before Recording", "Show capture picker before recording"),
                row(.video, "Before Recording", "Countdown before recording"),
                row(.video, "Before Recording", "Countdown duration", "Shown while the countdown is on."),
                row(.video, "During Recording", "Show capture region during recording", keywords: ["border", "outline"]),
                row(.video, "During Recording", "Prevent display sleep while recording", keywords: ["screen saver", "awake"]),
                row(.video, "During Recording", "Show mouse clicks in recording", keywords: ["click", "highlight"]),
                row(.video, "During Recording", "Mouse click effect", keywords: ["click", "customize"]),
                row(.video, "After Recording", "Show capture picker after recording"),
                row(.video, "After Recording", "Open trimmer after recording", keywords: ["trim", "cut"]),
                row(.video, "After Recording", "Save immediately"),
                row(.video, "After Recording", "Copy to clipboard", "Copy saved videos to the clipboard."),
                row(.video, "Advanced", "Audio offset", "Delay recorded audio or play it earlier.", keywords: ["sync", "latency", "lip sync"]),
            ]
        case .studio:
            return [
                row(.studio, "Recording", "Ask how to start Studio", "Record now, plan a video, or start from a template.", keywords: ["template", "plan"]),
                row(.studio, "Projects", "Open a saved project", "Opens a project saved with Save Project, from its .tinyclips file."),
                row(.studio, "Projects", "Show project in Finder after first save"),
                row(.studio, "Storage", "Keep exported projects for", "How long a project stays editable after you last opened it.", keywords: ["retention", "cleanup"]),
                row(.studio, "Storage", "Storage limit", "Controls automatic cleanup of Studio projects.", keywords: ["disk", "space", "gb"]),
                row(.studio, "Storage", "Clean up", "Remove old Studio projects now.", keywords: ["disk", "space"]),
                group(.studio, "Drafts", "Recordings kept as drafts.", keywords: ["unsaved"]),
            ]
        case .teleprompter:
            return [
                row(.teleprompter, "Teleprompter", "Enable teleprompter", "Show an auto-scrolling script while recording video.", keywords: ["script", "notes"]),
                row(.teleprompter, "Transcript", "Load from a file", "Replaces the transcript with a plain-text file.", keywords: ["script", "import"]),
                row(.teleprompter, "Scrolling & Text", "Scroll speed"),
                row(.teleprompter, "Scrolling & Text", "Text size", keywords: ["font"]),
                row(.teleprompter, "Scrolling & Text", "Panel height"),
                group(.teleprompter, "Preview"),
            ]
        case .gif:
            return [
                row(.gif, "GIF Quality", "Frame rate", keywords: ["animation"]),
                row(.gif, "GIF Quality", "Max width", keywords: ["size", "resolution"]),
                row(.gif, "Before Recording", "Show capture picker before recording"),
                row(.gif, "Before Recording", "Countdown before recording"),
                row(.gif, "Before Recording", "Countdown duration", "Shown while the countdown is on."),
                row(.gif, "During Recording", "Show capture region during recording", keywords: ["border", "outline"]),
                row(.gif, "During Recording", "Prevent display sleep while recording", keywords: ["screen saver", "awake"]),
                row(.gif, "During Recording", "Show mouse clicks in recording", keywords: ["click", "highlight"]),
                row(.gif, "During Recording", "Mouse click effect", keywords: ["click", "customize"]),
                row(.gif, "After Recording", "Show capture picker after recording"),
                row(.gif, "After Recording", "Open trimmer after recording", keywords: ["trim", "cut"]),
                row(.gif, "After Recording", "Save immediately"),
                row(.gif, "After Recording", "Copy to clipboard", "Copy saved GIFs to the clipboard."),
            ]
        case .mouseClicks:
            return [
                group(.mouseClicks, "Video", "The click effect in video recordings.", keywords: ["click", "highlight", "ring"]),
                row(.mouseClicks, "Video", "Size", "Click effect size."),
                row(.mouseClicks, "Video", "Stroke width", "Click effect ring width."),
                row(.mouseClicks, "Video", "Opacity", "Click effect opacity."),
                row(.mouseClicks, "Video", "Duration", "How long each click effect shows."),
                group(.mouseClicks, "GIF", "The click effect in GIF recordings.", keywords: ["click", "highlight", "ring"]),
                row(.mouseClicks, "GIF", "Use Video click settings", "GIF recordings use the same click effect as Video."),
                row(.mouseClicks, "Live Click Animations", "ClickLight", "For the best live click animations while you record, install ClickLight."),
            ]
        case .shortcuts:
            return shortcutEntries
        case .agentControl:
            return [
                row(.agentControl, "Agent Control", "Allow agents to control Tiny Clips", "Lets AI agents and scripts use Tiny Clips through the Agent Plugin, MCP server, or command-line tool.", keywords: ["mcp", "cli", "ai"]),
                group(.agentControl, "Paired Agents", "Agents that can use Tiny Clips.", keywords: ["revoke", "permissions", "pairing"]),
                row(.agentControl, "Activity", "Audit log", "Every agent request is recorded in a local audit log."),
                group(.agentControl, "Get Started", "Set up the Agent Plugin.", keywords: ["plugin", "install"]),
                group(.agentControl, "Set Up Without a Plugin", "Use the command-line tool or MCP server directly.", keywords: ["cli", "mcp", "endpoint"]),
            ]
        case .pro:
            return [
                row(.pro, "Supporter", "Subscription", "Manage or restore your Tiny Clips Pro purchase.", keywords: ["restore purchases", "pro"]),
            ]
        case .about:
            let resources = [
                row(.about, "Resources", "Feedback", "Report a bug or request a feature.", keywords: ["bug", "issue", "github"]),
            ]
#if APPSTORE
            return resources
#else
            return resources + [
                row(.about, "Updates", "Automatically check for updates", keywords: ["sparkle"]),
                row(.about, "Updates", "Check for updates", keywords: ["version", "upgrade"]),
            ]
#endif
        }
    }

    /// The global shortcuts, grouped as the Keyboard Shortcuts tab shows them, plus its reference groups.
    static let shortcutGroups: [(title: String, actions: [HotKeyAction])] = [
        ("Screenshots", [.screenshot, .screenshotRegion, .screenshotScreen, .screenshotWindow]),
        ("Recording", [.recordVideo, .studioRecording, .recordGif, .stopRecording]),
        ("Precision tools and text recognition", [.copyTextFromRegion, .pickScreenColor]),
    ]

    private static var shortcutEntries: [SettingsSearchEntry] {
        var entries: [SettingsSearchEntry] = []
        for (title, actions) in shortcutGroups {
            entries += actions.map { action in
                row(.shortcuts, title, action.displayName, "Global keyboard shortcut.", keywords: ["hotkey", "shortcut"])
            }
        }
        entries += [
            group(.shortcuts, "Screenshot editor", "Fixed shortcuts in the screenshot editor.", keywords: ["undo", "zoom", "crop"]),
            group(.shortcuts, "Studio playback", "Fixed shortcuts for Studio playback.", keywords: ["play", "pause", "trim"]),
            group(.shortcuts, "Studio editing & projects", "Fixed shortcuts for Studio editing.", keywords: ["annotation", "layouts", "export"]),
            group(.shortcuts, "Video & GIF trimmers", "Fixed shortcuts in the trimmers.", keywords: ["frame"]),
            group(.shortcuts, "Clips Library", "Fixed shortcuts in the Clips Library.", keywords: ["trash", "details"]),
            group(.shortcuts, "Navigation & application", "Fixed shortcuts for pickers, panels, and the app menu.", keywords: ["escape", "quit"]),
        ]
        return entries
    }

    private static func library(_ group: String, _ title: String, _ detail: String? = nil, keywords: [String] = []) -> SettingsSearchEntry {
        SettingsSearchEntry(destination: .clipsLibrary, group: group, title: title, detail: detail, keywords: keywords, anchorsRow: false)
    }

    /// The Clips Library keeps its own settings in a sheet of its window.
    static let clipsLibrary: [SettingsSearchEntry] = [
        library("Display", "Show auto-tags in clips", keywords: ["tags"]),
        library("Display", "Show notes preview in clips", keywords: ["notes"]),
        library("Display", "Show quick action buttons in list view"),
        library("Display", "Use compact list density", keywords: ["compact"]),
        library("Behavior", "Always confirm delete", "Ask before clips are moved to the Trash.", keywords: ["trash", "remove"]),
        library("Behavior", "Row tap selects in selection mode"),
        library("Behavior", "Ignore non-TinyClips files", "Hide files in your save folder that TinyClips did not capture."),
        library("Defaults", "Remember last used manager settings", keywords: ["restore", "state"]),
        library("Defaults", "Default view", "Grid or list.", keywords: ["grid", "list"]),
        library("Defaults", "Default sort"),
        library("Defaults", "Default type filter"),
        library("Defaults", "Default date filter"),
        library("Automation", "Auto-refresh interval", keywords: ["refresh"]),
        library("Automation", "Archive old clips automatically", keywords: ["archive", "cleanup"]),
    ]
}
