import AVFoundation
import Sentry
import XCTest
@testable import TinyClips

final class SettingsSearchTests: XCTestCase {
    private let index = SettingsSearchCatalog.shared

    func testDiagnosticReportingIsSearchableUnderAbout() throws {
        let result = try XCTUnwrap(index.search("send diagnostic reports").first)
        XCTAssertEqual(result.entry.destination, .tab(.about))
        XCTAssertEqual(result.entry.title, "Send diagnostic reports")
        XCTAssertEqual(result.entry.location, "About › Privacy")
    }

    func testDiagnosticReportingPreferenceHonorsOptOut() throws {
        let suite = UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        XCTAssertTrue(DiagnosticReporting.isEnabled(in: defaults))

        defaults.set(false, forKey: DiagnosticReporting.preferenceKey)
        XCTAssertFalse(DiagnosticReporting.isEnabled(in: defaults))

        defaults.set("invalid", forKey: DiagnosticReporting.preferenceKey)
        XCTAssertFalse(DiagnosticReporting.isEnabled(in: defaults))
    }

    func testFailureReportsKeepOnlyFixedTags() {
        let tags = DiagnosticReporting.allowedTags([
            "operation": "recording_finish",
            "stage": "writer",
            "error_domain": "AVFoundationErrorDomain",
            "error_code": "-11800",
            "file": "/Users/someone/Movies/clip.mp4",
        ])
        XCTAssertEqual(tags, [
            "operation": "recording_finish",
            "stage": "writer",
            "error_domain": "AVFoundationErrorDomain",
            "error_code": "-11800",
        ])
        XCTAssertNil(DiagnosticReporting.allowedTags([
            "operation": "renamed", "stage": "Someone's export", "error_domain": "a/b", "error_code": "x",
        ]))
        XCTAssertEqual(DiagnosticReporting.reportableDomain("/Users/someone/domain"), "other")
    }

    func testExpectedFailuresAreNotReported() {
        XCTAssertTrue(DiagnosticReporting.isExpectedFailure(CancellationError()))
        XCTAssertTrue(DiagnosticReporting.isExpectedFailure(CaptureError.permissionDenied))
        XCTAssertTrue(DiagnosticReporting.isExpectedFailure(NSError(domain: NSCocoaErrorDomain, code: NSUserCancelledError)))
        XCTAssertTrue(DiagnosticReporting.isExpectedFailure(
            NSError(domain: "com.apple.ScreenCaptureKit.SCStreamErrorDomain", code: -3817)))
        XCTAssertFalse(DiagnosticReporting.isExpectedFailure(NSError(domain: AVFoundationErrorDomain, code: -11800)))
    }

    func testStudioCompletionReportsStorageCauseButNotRejectedInput() throws {
        XCTAssertNil(DiagnosticReporting.reportableFailure(StudioEditorInputError("Invalid selection")))
        XCTAssertNotNil(DiagnosticReporting.reportableFailure(StudioRecordingCompletionError.audioTrackMismatch))

        let cause = NSError(domain: NSPOSIXErrorDomain, code: Int(ENOSPC))
        let report = try XCTUnwrap(DiagnosticReporting.reportableFailure(StudioRecordingCompletionError.pointerEvents(cause)))
        XCTAssertEqual(report.domain, cause.domain)
        XCTAssertEqual(report.code, cause.code)
    }

    @MainActor
    func testSerializedSentryErrorScrubsPrivateDomainsFromNestedExceptions() throws {
        let cache = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: cache, withIntermediateDirectories: true)
        defer {
            SentrySDK.close()
            XCTAssertNoThrow(try FileManager.default.removeItem(at: cache))
        }

        var payload: [String: Any]?
        SentrySDK.start { options in
            options.dsn = "http://public@127.0.0.1:1/1"
            options.cacheDirectoryPath = cache.path
            options.enableCrashHandler = false
            options.enableAppHangTracking = false
            options.enableSwizzling = false
            options.enableAutoSessionTracking = false
            options.sendClientReports = false
            options.beforeSend = { event in
                payload = DiagnosticReporting.scrub(event).serialize()
                return nil
            }
        }

        let leaf = NSError(domain: "/Users/diagnostic-canary/private.mov", code: 1)
        let wrapped = NSError(domain: "diagnostic-canary.local", code: 2, userInfo: [NSUnderlyingErrorKey: leaf])
        let root = NSError(domain: AVFoundationErrorDomain, code: -11800, userInfo: [NSUnderlyingErrorKey: wrapped])
        SentrySDK.capture(error: root) { scope in
            scope.setTag(value: wrapped.domain, key: "error_domain")
        }

        let serialized = try XCTUnwrap(payload)
        let exceptions = try XCTUnwrap(serialized["exception"] as? [String: Any])
        let values = try XCTUnwrap(exceptions["values"] as? [[String: Any]])
        XCTAssertEqual(values.compactMap { $0["type"] as? String }, ["other", "other", AVFoundationErrorDomain])
        let json = try JSONSerialization.data(withJSONObject: serialized)
        XCTAssertFalse(String(decoding: json, as: UTF8.self).contains("diagnostic-canary"))
    }

    func testRepeatedFailuresAreThrottled() {
        let key = UUID().uuidString
        let now = Date()
        XCTAssertTrue(DiagnosticReporting.shouldReportFailure(key: key, at: now))
        XCTAssertFalse(DiagnosticReporting.shouldReportFailure(key: key, at: now.addingTimeInterval(60)))
        XCTAssertTrue(DiagnosticReporting.shouldReportFailure(key: key, at: now.addingTimeInterval(11 * 60)))
    }

    func testConfirmDeleteFindsTheClipsLibrarySetting() throws {
        for query in ["confirm delete", "Confirm Delete", "always confirm"] {
            let top = try XCTUnwrap(index.search(query).first, query)
            XCTAssertFalse(top.isClosestMatch, query)
            XCTAssertEqual(top.entry.title, "Always confirm delete", query)
            XCTAssertEqual(top.entry.location, "Clips Library › Behavior", query)
        }
    }

    func testSingleWordsAndSynonymsListConfirmDelete() {
        for query in ["confirm", "delete", "trash"] {
            let titles = index.search(query, maxResults: 6).map(\.entry.title)
            XCTAssertTrue(titles.contains("Always confirm delete"), "\(query): \(titles)")
        }
    }

    func testCommonSynonymsAndPhrases() throws {
        let cases = [
            ("fps", "Frame rate"),
            ("mic", "Microphone input"),
        ]
        for (query, expected) in cases {
            let titles = index.search(query, maxResults: 3).map(\.entry.title)
            XCTAssertTrue(titles.contains(expected), "\(query): \(titles)")
        }
    }

    func testCurrentAndPreviousPageNamesRankThePageFirst() throws {
        let names: [(String, SettingsTab)] = [
            ("keyboard shortcuts", .shortcuts), ("shortcuts", .shortcuts), ("hotkeys", .shortcuts),
            ("capture stats", .analytics), ("analytics", .analytics), ("agent control", .agentControl),
        ]
        for (query, tab) in names {
            let top = try XCTUnwrap(index.search(query).first, query)
            XCTAssertFalse(top.isClosestMatch, query)
            XCTAssertTrue(top.entry.isTab, query)
            XCTAssertEqual(top.entry.destination, .tab(tab), query)
        }
        XCTAssertEqual(index.search("reset analytics").first?.entry.title, "Reset stats")
    }

    func testSidebarGroupsKeepEveryVisiblePageInSearch() {
        var pages: [SettingsTab] = [
            .general, .shortcuts,
            .captureBehavior, .screenshot, .video, .gif,
            .studio, .styles, .teleprompter, .mouseClicks,
            .filesAndSaving, .analytics, .agentControl,
        ]
#if APPSTORE
        pages.append(.pro)
#endif
        pages.append(.about)
        XCTAssertEqual(index.entries.filter(\.isTab).map(\.destination), pages.map { .tab($0) })
    }

    func testBrandingRevealsTheWatermarkInCaptureBehavior() throws {
        for query in ["branding", "watermark", "Show 'Captured on Tiny Clips' overlay"] {
            let top = try XCTUnwrap(index.search(query).first, query)
            XCTAssertEqual(top.entry.destination, .tab(.captureBehavior))
            XCTAssertEqual(top.entry.location, "Capture Behavior")
            XCTAssertFalse(top.isClosestMatch)
            XCTAssertEqual(top.entry.title, "Show watermark")
            XCTAssertTrue(top.entry.anchorsRow)
        }
    }

    func testTypoReturnsClosestMatches() throws {
        let results = index.search("confrim delte")
        XCTAssertFalse(results.isEmpty)
        XCTAssertTrue(results.allSatisfy(\.isClosestMatch))
        XCTAssertEqual(results.first?.entry.title, "Always confirm delete")
    }

    func testNothingToMatchReturnsNoResults() {
        XCTAssertTrue(index.search("").isEmpty)
        XCTAssertTrue(index.search("   ").isEmpty)
        XCTAssertTrue(index.search("zzqxv").isEmpty)
    }

    func testEntryIDsAreUnique() {
        let ids = index.entries.map(\.id)
        XCTAssertEqual(ids.count, Set(ids).count)
    }

    func testLocalizedTitlesCanCoincideWithoutChangingSearchTargets() {
        let entries = ["first", "second"].map { key in
            SettingsSearchEntry(destination: .tab(.general), group: "表示言語設定", title: "表示言語設定",
                                detail: nil, keywords: [], anchorsRow: true, groupID: "display", rowID: key)
        }
        let matches = SettingsSearchIndex(entries: entries).search("言語")
        XCTAssertEqual(Set(matches.map(\.entry.rowAnchor)), Set(["first", "second"]))
        XCTAssertFalse(matches.contains { $0.entry.isGroup })
        XCTAssertEqual(Set(matches.map(\.entry.id)).count, 2)
    }

    func testCompiledLanguageChoicesIncludeSettingsAndPrivacyPrompts() throws {
        for tag in L10n.languages {
            let url = try XCTUnwrap(Bundle.main.url(forResource: tag, withExtension: "lproj"), tag)
            let bundle = try XCTUnwrap(Bundle(url: url), tag)
            let title = bundle.localizedString(forKey: "GeneralLanguage", value: nil, table: "AppStrings")
            XCTAssertFalse(title.isEmpty || title == "GeneralLanguage", tag)
            if tag == "de" { XCTAssertEqual(title, "Sprache") }
            if tag == "ja" { XCTAssertEqual(title, "言語") }
            for key in ["NSCameraUsageDescription", "NSMicrophoneUsageDescription"] {
                let description = bundle.localizedString(forKey: key, value: nil, table: "InfoPlist")
                XCTAssertFalse(description.isEmpty || description == key, "\(tag): \(key)")
            }
        }
    }

    func testInterfaceLanguageKeepsRegionalFormattingPreferences() {
        let british = Locale(identifier: "en-GB-u-fw-sun-hc-h12")
        XCTAssertEqual(L10n.interfaceLocale(for: "", current: british), british)

        let portuguese = L10n.interfaceLocale(for: "pt-BR", current: british)
        XCTAssertEqual(portuguese.language.languageCode, "pt")
        XCTAssertEqual(portuguese.region, british.region)
        XCTAssertEqual(portuguese.firstDayOfWeek, .sunday)
        XCTAssertEqual(portuguese.hourCycle, .oneToTwelve)

        let chinese = L10n.interfaceLocale(for: "zh-Hans", current: Locale(identifier: "zh-Hant-TW"))
        XCTAssertEqual(chinese.language.script, "Hans")
        XCTAssertEqual(chinese.region, "TW")
    }

    func testLanguageUsesStableAnchorsAndResetsIndependentlyOfCaptions() throws {
        let entry = try XCTUnwrap(index.search(L10n.text("GeneralLanguage")).first?.entry)
        XCTAssertEqual(entry.groupAnchor, "GeneralBehavior")
        XCTAssertEqual(entry.rowAnchor, "GeneralLanguage")
        XCTAssertEqual(L10n.resolve("de", preferred: ["ja"]), "de")
        XCTAssertEqual(L10n.resolve("", preferred: ["ja-JP"]), "ja")
        XCTAssertEqual(L10n.resolve("retired", preferred: ["es-MX"]), "es")

        let suite = UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        defaults.set("de", forKey: L10n.preferenceKey)
        // The test scheme's -appLanguage en overrides string(forKey:) even for a named suite.
        let stored = try XCTUnwrap(defaults.persistentDomain(forName: suite))
        XCTAssertEqual(stored[L10n.preferenceKey] as? String, "de")
        XCTAssertNil(stored[CaptureSettings.studioCaptionLanguageKey])
        CaptureSettings.resetStoredDefaults(defaults)
        XCTAssertNil(defaults.persistentDomain(forName: suite)?[L10n.preferenceKey])
    }

    // MARK: - Catalog matches the Settings views

    /// Every title and group in the catalog must appear in the view that shows it, so a renamed
    /// setting cannot silently drop out of search.
    func testCatalogMatchesSettingsSource() throws {
        for entry in index.entries where !entry.isTab {
            let source = try sourceText(for: entry.destination)
            if let group = entry.groupAnchor {
                if group == "SettingsAdvanced" {
                    XCTAssertTrue(source.contains("SettingsAdvancedSection("), "No Advanced group for \(entry.id)")
                } else if entry.destination == .clipsLibrary {
                    XCTAssertTrue(source.contains("Section(L10n.text(\"\(group)\"))"), "Missing group for \(entry.id)")
                } else {
                    XCTAssertTrue(source.contains("\"\(group)\""), "Missing group for \(entry.id)")
                }
            }
            guard !entry.isGroup else { continue }
            if entry.destination == .tab(.shortcuts) {
                XCTAssertTrue(HotKeyAction.allCases.contains { $0.displayName == entry.title }, entry.id)
                continue
            }
            XCTAssertTrue(source.contains("\"\(entry.rowAnchor)\""), "Missing title for \(entry.id)")
        }
    }

    /// A Picker or Stepper row has no anchor of its own; the catalog's rows need one to scroll to.
    func testAnchoredRowsThatAreNotHelpersHaveAnAnchor() throws {
        for entry in index.entries where entry.anchorsRow {
            guard case .tab = entry.destination, entry.destination != .tab(.shortcuts) else { continue }
            let source = try sourceText(for: entry.destination)
            if let key = entry.rowID {
                XCTAssertTrue(source.contains("searchID: \"\(key)\"") || source.contains(".settingsSearchAnchor(\"\(key)\")"), entry.id)
                continue
            }
            let isHelperRow = ["SettingsToggleRow(", "SettingsSliderRow(", "SettingsActionRow("].contains { helper in
                let pattern = NSRegularExpression.escapedPattern(for: helper)
                    + "\\s*title:\\s*\"" + NSRegularExpression.escapedPattern(for: entry.title) + "\""
                return source.range(of: pattern, options: .regularExpression) != nil
            }
            if !isHelperRow {
                XCTAssertTrue(
                    source.contains(".settingsSearchAnchor(\"\(entry.title)\")"),
                    "\(entry.id) needs .settingsSearchAnchor(\"\(entry.title)\") or anchorsRow: false"
                )
            }
        }
    }

    private func sourceText(for destination: SettingsSearchEntry.Destination) throws -> String {
        let appRoot = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .appendingPathComponent("TinyClips")
        let settings = appRoot.appendingPathComponent("Views/Settings")
        let files: [URL]
        switch destination {
        case .clipsLibrary:
            files = [appRoot.appendingPathComponent("Views/ClipsManagerWindow.swift")]
        case .tab(let tab):
            files = Self.sourceFiles(for: tab).map { settings.appendingPathComponent($0) }
        }
        return try files.map { try String(contentsOf: $0, encoding: .utf8) }.joined(separator: "\n")
    }

    private static func sourceFiles(for tab: SettingsTab) -> [String] {
        switch tab {
        case .general: return ["GeneralSettingsSection.swift"]
        case .captureBehavior: return ["CaptureBehaviorSettingsSection.swift"]
        case .filesAndSaving: return ["FilesAndSavingSettingsSection.swift"]
        case .analytics: return ["AnalyticsSettingsSection.swift"]
        case .screenshot: return ["ScreenshotSettingsSection.swift"]
        case .styles: return ["StylesSettingsSection.swift", "ScreenshotStyleSettings.swift", "StudioStyleSettings.swift"]
        case .video: return ["VideoSettingsSection.swift"]
        case .studio: return ["StudioSettingsSection.swift"]
        case .teleprompter: return ["TeleprompterSettingsSection.swift"]
        case .gif: return ["GifSettingsSection.swift"]
        case .mouseClicks: return ["MouseClicksSettingsSection.swift", "MouseClickOverlayControls.swift"]
        case .shortcuts: return ["ShortcutsSettingsSection.swift"]
        case .agentControl: return ["AgentControlSettingsSection.swift"]
        case .pro: return ["ProSettingsSection.swift"]
        case .about: return ["AboutSettingsSection.swift"]
        }
    }
}
