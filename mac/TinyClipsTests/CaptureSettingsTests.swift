import Carbon.HIToolbox
import AVFoundation
import AppKit
import Combine
import XCTest
@testable import TinyClips

final class CaptureSettingsTests: XCTestCase {
    private var suiteName: String!
    private var defaults: UserDefaults!

    override func setUpWithError() throws {
        suiteName = "TinyClipsTests.\(UUID().uuidString)"
        defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        defaults.removePersistentDomain(forName: suiteName)
    }

    override func tearDownWithError() throws {
        defaults.removePersistentDomain(forName: suiteName)
        defaults = nil
        suiteName = nil
    }

    func testImageFormatFallsBackToJpeg() {
        XCTAssertEqual(CaptureSettings.imageFormat(from: "png"), .png)
        XCTAssertEqual(CaptureSettings.imageFormat(from: "webp"), .webp)
        XCTAssertEqual(ImageFormat.webp.utType.preferredFilenameExtension, "webp")
        XCTAssertEqual(CaptureSettings.imageFormat(from: "invalid"), .jpeg)
    }

    func testScreenshotPreviewFollowsEditorPresentationUnlessOverridden() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertTrue(settings.screenshotPreviewMode.shouldShow(editorOpened: false))
        XCTAssertFalse(settings.screenshotPreviewMode.shouldShow(editorOpened: true))

        for enabled in [false, true] {
            defaults.set(enabled, forKey: "showScreenshotPreview")
            let migrated = CaptureSettings(defaults: defaults)
            XCTAssertEqual(migrated.screenshotPreviewMode.shouldShow(editorOpened: true), enabled)
            XCTAssertEqual(migrated.screenshotPreviewMode.shouldShow(editorOpened: false), enabled)
            migrated.screenshotPreviewMode = .whenNoEditor
            defaults.set(enabled, forKey: "showScreenshotPreview")
            XCTAssertEqual(CaptureSettings(defaults: defaults).screenshotPreviewMode, .whenNoEditor)
            migrated.screenshotPreviewMode = .always
            migrated.resetPreferences()
            XCTAssertEqual(CaptureSettings(defaults: defaults).screenshotPreviewMode, .whenNoEditor)
        }
    }

    func testTeleprompterSpeedDefaultsToTwentyAndPreservesSavedValues() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertEqual(settings.teleprompterScrollSpeed, 20)

        settings.teleprompterScrollSpeed = 37
        XCTAssertEqual(CaptureSettings(defaults: defaults).teleprompterScrollSpeed, 37)

        settings.resetPreferences()
        XCTAssertEqual(settings.teleprompterScrollSpeed, 20)
    }

    func testStudioClickHighlightsFollowVideoUntilSetThenStayIndependent() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertFalse(settings.studioShowClickHighlights)

        settings.showMouseClickVisualsInVideo = true
        XCTAssertTrue(settings.studioShowClickHighlights)

        settings.studioShowClickHighlights = false
        XCTAssertFalse(CaptureSettings(defaults: defaults).studioShowClickHighlights)
        XCTAssertTrue(settings.showMouseClickVisualsInVideo)

        settings.studioShowClickHighlights = true
        settings.showMouseClickVisualsInVideo = false
        XCTAssertTrue(settings.studioShowClickHighlights)

        settings.resetPreferences()
        XCTAssertNil(defaults.object(forKey: CaptureSettings.studioShowClickHighlightsKey))
        XCTAssertFalse(settings.studioShowClickHighlights)
    }

    func testRegionSelectionConfirmationDefaultsOffPersistsAndResets() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertFalse(settings.confirmRegionSelection)

        settings.confirmRegionSelection = true
        XCTAssertTrue(defaults.bool(forKey: "confirmRegionSelectionAfterDragging"))
        XCTAssertTrue(CaptureSettings(defaults: defaults).confirmRegionSelection)

        settings.resetPreferences()
        XCTAssertFalse(settings.confirmRegionSelection)
    }

    func testRegionSlowPointerPercentDefaultsTo12ClampsToFiveToFiftyAndResets() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertEqual(settings.regionSlowPointerPercent, 12)

        settings.regionSlowPointerPercent = 30
        XCTAssertEqual(CaptureSettings(defaults: defaults).regionSlowPointerPercent, 30)
        settings.regionSlowPointerPercent = 1
        XCTAssertEqual(settings.regionSlowPointerPercent, 5)
        defaults.set(400, forKey: "regionSlowPointerPercent")
        XCTAssertEqual(settings.regionSlowPointerPercent, 50)

        settings.resetPreferences()
        XCTAssertEqual(CaptureSettings(defaults: defaults).regionSlowPointerPercent, 12)
    }

    func testRegionAspectRatioDefaultsToSquareFallsBackAndResets() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertEqual(settings.regionAspectRatio, "1:1")

        settings.regionAspectRatio = "16:9"
        XCTAssertEqual(defaults.string(forKey: "regionAspectRatio"), "16:9")
        XCTAssertEqual(CaptureSettings(defaults: defaults).regionAspectRatio, "16:9")
        defaults.set("21:9", forKey: "regionAspectRatio")
        XCTAssertEqual(settings.regionAspectRatio, "1:1")
        settings.regionAspectRatio = "bogus"
        XCTAssertEqual(defaults.string(forKey: "regionAspectRatio"), "1:1")

        settings.regionAspectRatio = "4:3"
        settings.resetPreferences()
        XCTAssertEqual(CaptureSettings(defaults: defaults).regionAspectRatio, "1:1")
        XCTAssertNil(defaults.object(forKey: "regionAspectRatio"))
    }

    func testRegionCaptureInstructionsDefaultOnPersistAndReset() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertTrue(settings.showRegionCaptureInstructions)

        settings.showRegionCaptureInstructions = false
        XCTAssertFalse(CaptureSettings(defaults: defaults).showRegionCaptureInstructions)

        settings.resetPreferences()
        XCTAssertTrue(settings.showRegionCaptureInstructions)
        XCTAssertTrue(CaptureSettings(defaults: defaults).showRegionCaptureInstructions)
    }

    func testScreenshotOutputDefaultsAndPersistenceDoNotChangeRecordingPreferences() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertTrue(settings.saveScreenshotToDisk)
        XCTAssertTrue(settings.copyScreenshotToClipboard)
        XCTAssertTrue(settings.showScreenshotEditor)
        XCTAssertFalse(settings.copyVideoToClipboard)
        XCTAssertFalse(settings.copyGifToClipboard)
        XCTAssertTrue(settings.showTrimmer)
        XCTAssertTrue(settings.showGifTrimmer)
        XCTAssertTrue(settings.saveImmediatelyVideo)
        XCTAssertTrue(settings.saveImmediatelyGif)

        settings.copyVideoToClipboard = true
        settings.copyGifToClipboard = true
        settings.showTrimmer = false
        settings.showGifTrimmer = false
        settings.saveImmediatelyVideo = false
        settings.saveImmediatelyGif = false
        XCTAssertTrue(settings.setScreenshotOutput(.saveToDisk, enabled: false))

        let reopened = CaptureSettings(defaults: defaults)
        XCTAssertFalse(reopened.saveScreenshotToDisk)
        XCTAssertEqual(defaults.object(forKey: CaptureSettings.saveScreenshotToDiskKey) as? Bool, false)
        XCTAssertTrue(reopened.copyScreenshotToClipboard)
        XCTAssertTrue(reopened.showScreenshotEditor)
        XCTAssertTrue(reopened.copyVideoToClipboard)
        XCTAssertTrue(reopened.copyGifToClipboard)
        XCTAssertFalse(reopened.showTrimmer)
        XCTAssertFalse(reopened.showGifTrimmer)
        XCTAssertFalse(reopened.saveImmediatelyVideo)
        XCTAssertFalse(reopened.saveImmediatelyGif)
    }

    func testScreenshotSaveMigrationPreservesLegacyEffectiveBehavior() {
        let cases: [(legacy: Bool?, editor: Bool?, expected: Bool)] = [
            (nil, nil, true),
            (nil, true, true),
            (nil, false, true),
            (true, nil, true),
            (true, true, true),
            (true, false, true),
            (false, nil, false),
            (false, true, false),
            (false, false, true)
        ]

        for scenario in cases {
            defaults.removePersistentDomain(forName: suiteName)
            if let legacy = scenario.legacy {
                defaults.set(legacy, forKey: CaptureSettings.legacySaveImmediatelyScreenshotKey)
            }
            if let editor = scenario.editor {
                defaults.set(editor, forKey: "showScreenshotEditor")
            }
            defaults.set(false, forKey: "copyScreenshotToClipboard")
            defaults.set("mainDisplay", forKey: "multiMonitorCaptureMode")

            let settings = CaptureSettings(defaults: defaults)
            XCTAssertEqual(settings.saveScreenshotToDisk, scenario.expected, "\(scenario)")
            XCTAssertEqual(defaults.object(forKey: CaptureSettings.saveScreenshotToDiskKey) as? Bool, scenario.expected)
            XCTAssertEqual(settings.showScreenshotEditor, scenario.editor ?? true)
            XCTAssertFalse(settings.copyScreenshotToClipboard)
            XCTAssertEqual(
                defaults.object(forKey: CaptureSettings.legacySaveImmediatelyScreenshotKey) as? Bool,
                scenario.legacy
            )
        }
    }

    func testExistingScreenshotSaveValueWinsOnRepeatedInitialization() {
        for newValue in [false, true] {
            defaults.removePersistentDomain(forName: suiteName)
            defaults.set(newValue, forKey: CaptureSettings.saveScreenshotToDiskKey)
            defaults.set(!newValue, forKey: CaptureSettings.legacySaveImmediatelyScreenshotKey)
            defaults.set(newValue, forKey: "showScreenshotEditor")

            XCTAssertEqual(CaptureSettings(defaults: defaults).saveScreenshotToDisk, newValue)
            defaults.set(false, forKey: CaptureSettings.legacySaveImmediatelyScreenshotKey)
            defaults.set(!newValue, forKey: "showScreenshotEditor")
            XCTAssertEqual(CaptureSettings(defaults: defaults).saveScreenshotToDisk, newValue)
            XCTAssertEqual(defaults.object(forKey: CaptureSettings.saveScreenshotToDiskKey) as? Bool, newValue)
        }
    }

    func testScreenshotResetClearsLegacyPreferenceAndDoesNotRemigrateIt() {
        defaults.set(false, forKey: CaptureSettings.legacySaveImmediatelyScreenshotKey)
        defaults.set(true, forKey: "showScreenshotEditor")
        defaults.set(false, forKey: "copyScreenshotToClipboard")
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertFalse(settings.saveScreenshotToDisk)

        settings.resetPreferences()

        XCTAssertNil(defaults.object(forKey: CaptureSettings.saveScreenshotToDiskKey))
        XCTAssertNil(defaults.object(forKey: CaptureSettings.legacySaveImmediatelyScreenshotKey))
        XCTAssertTrue(settings.saveScreenshotToDisk)
        XCTAssertTrue(settings.copyScreenshotToClipboard)
        XCTAssertTrue(settings.showScreenshotEditor)

        let reopened = CaptureSettings(defaults: defaults)
        XCTAssertTrue(reopened.saveScreenshotToDisk)
        XCTAssertTrue(reopened.copyScreenshotToClipboard)
        XCTAssertTrue(reopened.showScreenshotEditor)
        XCTAssertEqual(defaults.object(forKey: CaptureSettings.saveScreenshotToDiskKey) as? Bool, true)
        XCTAssertNil(defaults.object(forKey: CaptureSettings.legacySaveImmediatelyScreenshotKey))
    }

    func testScreenshotOutputTransitionsPreserveOtherChoices() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        settings.saveImmediatelyScreenshot = false
        settings.saveImmediatelyVideo = false
        settings.saveImmediatelyGif = false
        settings.copyVideoToClipboard = true
        settings.copyGifToClipboard = true
        settings.showTrimmer = false
        settings.showGifTrimmer = false
        let outputs: [CaptureSettings.ScreenshotOutput] = [.saveToDisk, .copyToClipboard, .openEditor]
        let keys = [CaptureSettings.saveScreenshotToDiskKey, "copyScreenshotToClipboard", "showScreenshotEditor"]

        for save in [false, true] {
            for copy in [false, true] {
                for editor in [false, true] {
                    let before = [save, copy, editor]
                    for (index, output) in outputs.enumerated() {
                        for requested in [false, true] {
                            for (key, value) in zip(keys, before) {
                                defaults.set(value, forKey: key)
                            }
                            var candidate = before
                            candidate[index] = requested
                            let rejected = before[index] && !requested && !candidate.contains(true)
                            let expected = rejected ? before : candidate
                            let context = "\(before), \(output), \(requested)"

                            XCTAssertEqual(settings.canSetScreenshotOutput(output, enabled: requested), !rejected, context)
                            XCTAssertEqual(settings.setScreenshotOutput(output, enabled: requested), !rejected, context)
                            XCTAssertEqual(outputs.map { settings.screenshotOutputIsEnabled($0) }, expected, context)
                            XCTAssertEqual(keys.map { defaults.bool(forKey: $0) }, expected, context)
                        }
                    }
                }
            }
        }

        XCTAssertFalse(settings.saveImmediatelyScreenshot)
        XCTAssertFalse(settings.saveImmediatelyVideo)
        XCTAssertFalse(settings.saveImmediatelyGif)
        XCTAssertTrue(settings.copyVideoToClipboard)
        XCTAssertTrue(settings.copyGifToClipboard)
        XCTAssertFalse(settings.showTrimmer)
        XCTAssertFalse(settings.showGifTrimmer)
    }

    func testScreenshotOutputBindingIgnoresNoOpsAndExplainsOnlyRejectedTransitions() {
        defaults.set(false, forKey: CaptureSettings.saveScreenshotToDiskKey)
        defaults.set(false, forKey: "copyScreenshotToClipboard")
        defaults.set(false, forKey: "showScreenshotEditor")
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        var changes = 0
        var rejections = 0
        var acceptedChanges = 0
        let subscription = settings.objectWillChange.sink { _ in changes += 1 }
        let binding = settings.screenshotOutputBinding(
            .saveToDisk,
            onRejected: { rejections += 1 },
            onChanged: { acceptedChanges += 1 }
        )

        binding.wrappedValue = false
        XCTAssertEqual(changes, 0)
        XCTAssertEqual(rejections, 0)
        XCTAssertEqual(acceptedChanges, 0)

        binding.wrappedValue = true
        binding.wrappedValue = true
        XCTAssertTrue(binding.wrappedValue)
        XCTAssertEqual(changes, 1)
        XCTAssertEqual(rejections, 0)
        XCTAssertEqual(acceptedChanges, 1)

        binding.wrappedValue = false
        XCTAssertTrue(binding.wrappedValue)
        XCTAssertEqual(changes, 1)
        XCTAssertEqual(rejections, 1)
        XCTAssertEqual(acceptedChanges, 1)
        XCTAssertFalse(settings.copyScreenshotToClipboard)
        XCTAssertFalse(settings.showScreenshotEditor)
        subscription.cancel()
    }

    func testWelcomeCountdownChoiceUpdatesBothWithoutChangingDurationsOrScreenshotCountdown() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        settings.videoCountdownEnabled = true
        settings.gifCountdownEnabled = false
        settings.videoCountdownDuration = 7
        settings.gifCountdownDuration = 5
        settings.screenshotCountdownEnabled = true
        settings.screenshotCountdownDuration = 9

        for enabled in [false, true] {
            settings.setRecordingCountdown(enabled)

            let reopened = CaptureSettings(defaults: defaults, performMigrations: false)
            XCTAssertEqual(reopened.videoCountdownEnabled, enabled)
            XCTAssertEqual(reopened.gifCountdownEnabled, enabled)
            XCTAssertEqual(reopened.videoCountdownDuration, 7)
            XCTAssertEqual(reopened.gifCountdownDuration, 5)
            XCTAssertTrue(reopened.screenshotCountdownEnabled)
            XCTAssertEqual(reopened.screenshotCountdownDuration, 9)
        }
    }

    func testOnlyRegionShortcutFreezesAutomaticallyAndCountdownRespectsPreference() {
        let region = CapturePickerMode.region
        XCTAssertTrue(region.shouldFreezeBeforeSelection(isRegionShortcut: true, hasCountdown: false, freezeAfterCountdown: false))
        XCTAssertFalse(region.shouldFreezeBeforeSelection(isRegionShortcut: false, hasCountdown: false, freezeAfterCountdown: true))
        XCTAssertFalse(region.shouldFreezeBeforeSelection(isRegionShortcut: true, hasCountdown: true, freezeAfterCountdown: false))
        XCTAssertTrue(region.shouldFreezeBeforeSelection(isRegionShortcut: true, hasCountdown: true, freezeAfterCountdown: true))
        for mode in [region, .screen, .windowArea, .window, .scrolling] {
            XCTAssertEqual(
                mode.shouldFreezeBeforeSelection(isRegionShortcut: false, hasCountdown: true, freezeAfterCountdown: true),
                mode != .window && mode != .scrolling
            )
        }
    }

    func testScreenshotFreezeBeforeSelectingDefaultsOffAndPersists() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        XCTAssertFalse(settings.screenshotFreezeBeforeSelecting)

        settings.screenshotFreezeBeforeSelecting = true

        XCTAssertTrue(CaptureSettings(defaults: defaults, performMigrations: false).screenshotFreezeBeforeSelecting)
        settings.resetPreferences()
        XCTAssertFalse(settings.screenshotFreezeBeforeSelecting)
    }

    func testStudioPickerIsDistinctFromVideoButRetainsVideoCaptureRouting() {
        let studio = CapturePickerIntent(captureType: .video, forStudio: true)
        XCTAssertEqual(studio, .studio)
        XCTAssertEqual(studio.label, "Studio")
        XCTAssertEqual(studio.captureType, .video)

        let video = CapturePickerIntent(captureType: .video)
        XCTAssertEqual(video, .video)
        XCTAssertEqual(video.label, "Video")
        XCTAssertEqual(video.captureType, .video)
    }

    func testOtherPickerModesCannotInheritStudioIntent() {
        for type in [CaptureType.screenshot, .gif] {
            let intent = CapturePickerIntent(captureType: type, forStudio: true)
            XCTAssertNotEqual(intent, .studio)
            XCTAssertEqual(intent.label, type.label)
            XCTAssertEqual(intent.captureType, type)
        }
    }

    func testReopenedPickerResolvesCurrentStudioIntentWithoutChangingCaptureTypes() {
        let studio = CapturePickerIntent(captureType: .video, forStudio: true)
        let reopened = CapturePickerIntent(captureType: studio.captureType, forStudio: true)
        XCTAssertEqual(reopened, .studio)

        // Cancel Studio and request ordinary Video.
        let ordinary = CapturePickerIntent(captureType: studio.captureType, forStudio: false)
        XCTAssertEqual(ordinary, .video)
        XCTAssertEqual(ordinary.label, "Video")
        XCTAssertEqual(CaptureType.video.rawValue, "video")
    }

    func testWhatsNewAppearsForExistingUsersUntilDismissed() {
        defaults.set(true, forKey: "hasCompletedOnboarding")
        defaults.set(4, forKey: CaptureSettings.lastSeenWhatsNewRevisionKey)
        XCTAssertTrue(CaptureSettings.shouldShowWhatsNew(in: defaults))

        CaptureSettings.markWhatsNewSeen(in: defaults)

        XCTAssertFalse(CaptureSettings.shouldShowWhatsNew(in: defaults))
        XCTAssertEqual(defaults.integer(forKey: CaptureSettings.lastSeenWhatsNewRevisionKey),
                       CaptureSettings.whatsNewContentRevision)
    }

    func testNewInstallsSeeOnboardingInsteadOfWhatsNew() {
        XCTAssertFalse(CaptureSettings.shouldShowWhatsNew(in: defaults))
        CaptureSettings.markWhatsNewSeen(in: defaults)
        defaults.set(true, forKey: "hasCompletedOnboarding")

        XCTAssertFalse(CaptureSettings.shouldShowWhatsNew(in: defaults))
    }

    func testPreviouslyDisabledStudioPreservesProjectsWithoutRepeatedlyResettingStorageRules() {
        defaults.set(false, forKey: "studioPreviewEnabled")
        defaults.set(14, forKey: "studioSourceRetentionDays")
        defaults.set(5, forKey: "studioStorageCapGigabytes")
        defaults.set(false, forKey: "showTrimmer")

        _ = CaptureSettings(defaults: defaults)

        XCTAssertEqual(defaults.integer(forKey: "studioSourceRetentionDays"), 0)
        XCTAssertEqual(defaults.integer(forKey: "studioStorageCapGigabytes"), 0)
        XCTAssertNil(defaults.object(forKey: "studioPreviewEnabled"))
        XCTAssertFalse(defaults.bool(forKey: "showTrimmer"))

        defaults.set(7, forKey: "studioSourceRetentionDays")
        defaults.set(2, forKey: "studioStorageCapGigabytes")
        _ = CaptureSettings(defaults: defaults)
        XCTAssertEqual(defaults.integer(forKey: "studioSourceRetentionDays"), 7)
        XCTAssertEqual(defaults.integer(forKey: "studioStorageCapGigabytes"), 2)
    }

    func testPreviouslyEnabledStudioKeepsItsStorageRules() {
        defaults.set(true, forKey: "studioPreviewEnabled")
        defaults.set(14, forKey: "studioSourceRetentionDays")
        defaults.set(5, forKey: "studioStorageCapGigabytes")

        _ = CaptureSettings(defaults: defaults)

        XCTAssertEqual(defaults.integer(forKey: "studioSourceRetentionDays"), 14)
        XCTAssertEqual(defaults.integer(forKey: "studioStorageCapGigabytes"), 5)
    }

    func testWhatsNewRevisionCanBeBumpedIndependentlyOfVersion() {
        defaults.set(true, forKey: "hasCompletedOnboarding")
        defaults.set(CaptureSettings.whatsNewContentRevision - 1,
                     forKey: CaptureSettings.lastSeenWhatsNewRevisionKey)
        XCTAssertTrue(CaptureSettings.shouldShowWhatsNew(in: defaults))

        defaults.set(CaptureSettings.whatsNewContentRevision + 1,
                     forKey: CaptureSettings.lastSeenWhatsNewRevisionKey)
        XCTAssertFalse(CaptureSettings.shouldShowWhatsNew(in: defaults))
    }

    func testResettingSettingsDoesNotReplayWhatsNewAndRemovesLegacyStudioFlag() {
        CaptureSettings.markWhatsNewSeen(in: defaults)
        defaults.set(false, forKey: "studioPreviewEnabled")

        CaptureSettings.resetStoredDefaults(defaults)

        defaults.set(true, forKey: "hasCompletedOnboarding")
        XCTAssertFalse(CaptureSettings.shouldShowWhatsNew(in: defaults))
        XCTAssertNil(defaults.object(forKey: "studioPreviewEnabled"))
    }

    func testVideoCodecDefaultsAndFallsBackToH264() {
        XCTAssertEqual(CaptureSettings.videoCodec(from: nil), .h264)
        XCTAssertEqual(CaptureSettings.videoCodec(from: "h264"), .h264)
        XCTAssertEqual(CaptureSettings.videoCodec(from: "hevc"), .hevc)
        XCTAssertEqual(CaptureSettings.videoCodec(from: "invalid"), .h264)
    }

    func testVideoCodecPersistsInDefaults() {
        XCTAssertEqual(CaptureSettings.videoCodec(in: defaults), .h264)

        CaptureSettings.setVideoCodec(.hevc, in: defaults)

        XCTAssertEqual(defaults.string(forKey: CaptureSettings.videoCodecKey), VideoCodec.hevc.rawValue)
        XCTAssertEqual(CaptureSettings.videoCodec(in: defaults), .hevc)
    }

    func testVideoCodecIsResetWithStoredSettings() {
        CaptureSettings.setVideoCodec(.hevc, in: defaults)

        CaptureSettings.resetStoredDefaults(defaults)

        XCTAssertNil(defaults.object(forKey: CaptureSettings.videoCodecKey))
        XCTAssertEqual(CaptureSettings.videoCodec(in: defaults), .h264)
    }

    func testScreenshotEditorNativeSizeIsResetWithStoredSettings() {
        defaults.set(true, forKey: CaptureSettings.screenshotEditorNativeSizeKey)

        CaptureSettings.resetStoredDefaults(defaults)

        XCTAssertNil(defaults.object(forKey: CaptureSettings.screenshotEditorNativeSizeKey))
    }

    func testScreenshotEditorDefaultToolMigratesLegacyMoveToBackground() throws {
        defaults.set(true, forKey: "hasCompletedOnboarding")
        defaults.set(EditTool.move.settingID, forKey: CaptureSettings.screenshotEditorDefaultToolKey)

        CaptureSettings.migrateScreenshotEditorDefaultTool(in: defaults)
        XCTAssertEqual(CaptureSettings(defaults: defaults, performMigrations: false).screenshotEditorDefaultEditTool, .background)

        defaults.set(EditTool.arrow.settingID, forKey: CaptureSettings.screenshotEditorDefaultToolKey)
        CaptureSettings.migrateScreenshotEditorDefaultTool(in: defaults)
        XCTAssertEqual(CaptureSettings(defaults: defaults, performMigrations: false).screenshotEditorDefaultEditTool, .arrow)

        let newInstallSuite = "TinyClipsTests.NewDefault.\(UUID().uuidString)"
        let newInstall = try XCTUnwrap(UserDefaults(suiteName: newInstallSuite))
        defer { newInstall.removePersistentDomain(forName: newInstallSuite) }
        newInstall.removePersistentDomain(forName: newInstallSuite)
        CaptureSettings.migrateScreenshotEditorDefaultTool(in: newInstall)
        XCTAssertEqual(CaptureSettings(defaults: newInstall, performMigrations: false).screenshotEditorDefaultEditTool, .background)
    }

    func testScreenshotEditorDefaultToolStoresSharedNamesAndFallsBackToBackground() {
        // Windows and Agent Control use the same names.
        XCTAssertNil(EditTool(settingID: "image"))
        XCTAssertEqual(EditTool.persistedTools.map(\.settingID), [
            "move", "background", "crop", "rectangle", "ellipse", "shape", "arrow", "line", "pen", "text", "callout", "number", "emoji", "redact", "pointer", "magnify", "spotlight"
        ])
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        settings.screenshotEditorDefaultEditTool = .pencil
        XCTAssertEqual(defaults.string(forKey: CaptureSettings.screenshotEditorDefaultToolKey), "pen")
        settings.screenshotEditorDefaultEditTool = .pointer
        XCTAssertEqual(defaults.string(forKey: CaptureSettings.screenshotEditorDefaultToolKey), "pointer")
        XCTAssertEqual(CaptureSettings(defaults: defaults, performMigrations: false).screenshotEditorDefaultEditTool, .pointer)
        settings.screenshotEditorDefaultEditTool = .callout
        XCTAssertEqual(defaults.string(forKey: CaptureSettings.screenshotEditorDefaultToolKey), "callout")
        XCTAssertEqual(CaptureSettings(defaults: defaults, performMigrations: false).screenshotEditorDefaultEditTool, .callout)

        defaults.set("not-a-tool", forKey: CaptureSettings.screenshotEditorDefaultToolKey)
        XCTAssertEqual(CaptureSettings(defaults: defaults, performMigrations: false).screenshotEditorDefaultEditTool, .background)

        CaptureSettings.resetStoredDefaults(defaults)
        XCTAssertNil(defaults.object(forKey: CaptureSettings.screenshotEditorDefaultToolKey))
    }

    func testClickLightScreenshotExclusionDefaultsOff() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)

        XCTAssertFalse(settings.excludeClickLightFromScreenshots)
        XCTAssertTrue(settings.screenshotExcludedApplicationBundleIdentifiers.isEmpty)
    }

    func testClickLightScreenshotExclusionPersistsAndMatchesOnlyClickLight() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        settings.excludeClickLightFromScreenshots = true

        let restored = CaptureSettings(defaults: defaults, performMigrations: false)
        XCTAssertTrue(defaults.bool(forKey: "excludeClickLightFromScreenshots"))
        XCTAssertTrue(restored.excludeClickLightFromScreenshots)
        XCTAssertEqual(restored.screenshotExcludedApplicationBundleIdentifiers, ["com.aurorascharff.ClickLight"])
    }

    func testDisablingClickLightScreenshotExclusionRemovesApplicationExclusion() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        settings.excludeClickLightFromScreenshots = true
        settings.excludeClickLightFromScreenshots = false

        XCTAssertFalse(defaults.bool(forKey: "excludeClickLightFromScreenshots"))
        XCTAssertTrue(settings.screenshotExcludedApplicationBundleIdentifiers.isEmpty)
    }

    func testClickLightScreenshotExclusionIsResetWithStoredSettings() {
        defaults.set(true, forKey: "excludeClickLightFromScreenshots")

        CaptureSettings.resetStoredDefaults(defaults)

        XCTAssertNil(defaults.object(forKey: "excludeClickLightFromScreenshots"))
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        XCTAssertFalse(settings.excludeClickLightFromScreenshots)
        XCTAssertTrue(settings.screenshotExcludedApplicationBundleIdentifiers.isEmpty)
    }

    func testRecordingVideoCodecResolverDefaultsToH264() {
        let resolved = RecordingVideoCodecResolver.resolved(requested: .h264, hevcAvailable: true)

        XCTAssertEqual(resolved.actual, .h264)
        XCTAssertFalse(resolved.didFallback)
        XCTAssertNil(resolved.fallbackMessage())
    }

    func testRecordingVideoCodecResolverUsesHevcWhenAvailable() {
        let resolved = RecordingVideoCodecResolver.resolved(requested: .hevc, hevcAvailable: true)

        XCTAssertEqual(resolved.actual, .hevc)
        XCTAssertFalse(resolved.didFallback)
        XCTAssertNil(resolved.fallbackMessage())
        XCTAssertEqual(RecordingVideoCodecResolver.exportPreset(for: resolved.actual), AVAssetExportPresetHEVCHighestQuality)
    }

    func testRecordingVideoCodecResolverFallsBackWhenHevcUnavailable() {
        let resolved = RecordingVideoCodecResolver.resolved(requested: .hevc, hevcAvailable: false)

        XCTAssertEqual(resolved.actual, .h264)
        XCTAssertTrue(resolved.didFallback)
        XCTAssertEqual(RecordingVideoCodecResolver.exportPreset(for: resolved.actual), AVAssetExportPresetHighestQuality)
        XCTAssertEqual(
            resolved.fallbackMessage(context: "the webcam overlay"),
            "H.265 / HEVC is not available for the webcam overlay. TinyClips is recording with H.264 instead."
        )
    }

    func testRecordingVideoCodecResolverCreatesH264InputWithoutFallback() throws {
        let outputURL = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension("mp4")
        defer {
            try? FileManager.default.removeItem(at: outputURL)
        }

        let writer = try AVAssetWriter(url: outputURL, fileType: .mp4)
        let result = RecordingVideoCodecResolver.makeVideoInput(
            codec: .h264,
            width: 16,
            height: 16,
            writer: writer
        )

        XCTAssertEqual(result.codec, .h264)
        XCTAssertNil(result.fallback)
        let outputSettings = try XCTUnwrap(result.input.outputSettings)
        XCTAssertEqual(outputSettings[AVVideoCodecKey] as? AVVideoCodecType, .h264)
    }

    func testAudioOffsetIsClampedToSupportedRange() {
        XCTAssertEqual(CaptureSettings.clampedAudioOffsetMs(-501), -500)
        XCTAssertEqual(CaptureSettings.clampedAudioOffsetMs(-500), -500)
        XCTAssertEqual(CaptureSettings.clampedAudioOffsetMs(0), 0)
        XCTAssertEqual(CaptureSettings.clampedAudioOffsetMs(500), 500)
        XCTAssertEqual(CaptureSettings.clampedAudioOffsetMs(501), 500)
    }

    func testAudioOffsetIsResetWithStoredSettings() {
        defaults.set(250, forKey: "audioOffsetMs")

        CaptureSettings.resetStoredDefaults(defaults)

        XCTAssertNil(defaults.object(forKey: "audioOffsetMs"))
    }

    func testEscapeConfirmationDefaultsOnAndResets() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        XCTAssertTrue(settings.confirmEditorEscape)

        defaults.set(false, forKey: CaptureSettings.confirmEditorEscapeKey)
        CaptureSettings.resetStoredDefaults(defaults)

        XCTAssertNil(defaults.object(forKey: CaptureSettings.confirmEditorEscapeKey))
    }

    func testWebPFormatPersists() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        settings.imageFormat = .webp
        XCTAssertEqual(settings.screenshotFormat, "webp")
        XCTAssertEqual(settings.imageFormat, .webp)
    }

    func testActivationPolicyIsRegularWhenDockPreferenceIsEnabled() {
        XCTAssertEqual(
            TinyClipsActivationPolicy.resolve(showInDock: true, hasOpenEditors: false),
            .regular
        )
    }

    func testActivationPolicyIsRegularWhileAnEditorIsOpen() {
        XCTAssertEqual(
            TinyClipsActivationPolicy.resolve(showInDock: false, hasOpenEditors: true),
            .regular
        )
    }

    func testOpeningMoreEditorsDoesNotReregisterTheApplicationInTheDock() {
        var current = NSApplication.ActivationPolicy.accessory
        var changes: [NSApplication.ActivationPolicy] = []
        for count in 1...5 {
            let policy = TinyClipsActivationPolicy.resolve(showInDock: false, hasOpenEditors: count > 0)
            XCTAssertTrue(TinyClipsActivationPolicy.apply(policy, current: current) {
                changes.append($0)
                current = $0
                return true
            })
        }
        XCTAssertEqual(changes, [.regular])
        XCTAssertFalse(TinyClipsActivationPolicy.apply(.accessory, current: current) { _ in false })
    }

    func testActivationPolicyIsAccessoryWithoutDockPreferenceOrOpenEditor() {
        XCTAssertEqual(
            TinyClipsActivationPolicy.resolve(showInDock: false, hasOpenEditors: false),
            .accessory
        )
    }

    func testActivationPolicyIsRegularWhileASettingsOrLibraryWindowIsOpen() {
        XCTAssertEqual(
            TinyClipsActivationPolicy.resolve(
                showInDock: false,
                hasOpenEditors: false,
                hasOpenUserWindows: true
            ),
            .regular
        )
    }

    func testQuitOnlyTerminatesTheAppWhenRequestedByTheMenuBar() {
        XCTAssertEqual(
            TinyClipsTerminationPolicy.resolve(explicitQuitRequested: false),
            .terminateCancel
        )
        XCTAssertEqual(
            TinyClipsTerminationPolicy.resolve(explicitQuitRequested: true),
            .terminateNow
        )
    }

    func testHotKeyDefaultsAndRoundTripUseIsolatedDefaults() {
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)

        for action in HotKeyAction.allCases {
            XCTAssertEqual(
                settings.hotKeyBinding(for: action),
                HotKeyBinding.defaultBinding(for: action)
            )

            let custom = HotKeyBinding(
                keyCode: kVK_ANSI_A + Int(action.rawValue),
                carbonModifiers: Int(cmdKey | shiftKey)
            )
            settings.setHotKeyBinding(custom, for: action)

            XCTAssertEqual(
                settings.hotKeyBinding(for: action),
                custom
            )

            settings.setHotKeyBinding(.unbound, for: action)
            XCTAssertEqual(
                settings.hotKeyBinding(for: action),
                .unbound
            )
        }
    }

    func testUnboundDefaultHotKeysTreatLegacyZeroPairAsUnbound() {
        let legacyZeroActions: [(HotKeyAction, String)] = [
            (.recordVideo, "video"),
            (.studioRecording, "studioRecording"),
            (.recordGif, "gif"),
            (.stopRecording, "stopRecording"),
            (.screenshotScreen, "screenshotScreen"),
            (.screenshotRegion, "screenshotRegion"),
            (.screenshotWindow, "screenshotWindow"),
            (.copyTextFromRegion, "copyTextFromRegion"),
        ]

        for (action, prefix) in legacyZeroActions {
            defaults.set(0, forKey: "\(prefix)HotKeyCode")
            defaults.set(0, forKey: "\(prefix)HotKeyModifiers")

            XCTAssertTrue(
                CaptureSettings.hotKeyBinding(for: action, defaults: defaults).isUnbound,
                "\(action.displayName) should resolve a legacy zero pair as unbound"
            )
        }
    }

    func testSavedRecordingBindingsSurviveNewDefaultsAndResetCanClearThem() {
        let video = HotKeyBinding(keyCode: kVK_ANSI_6, carbonModifiers: HotKeyBinding.defaultCaptureModifiers)
        let studio = HotKeyBinding(keyCode: kVK_ANSI_8, carbonModifiers: HotKeyBinding.defaultCaptureModifiers)
        let gif = HotKeyBinding(keyCode: kVK_ANSI_7, carbonModifiers: HotKeyBinding.defaultCaptureModifiers)
        let stop = HotKeyBinding(keyCode: kVK_ANSI_Period, carbonModifiers: Int(cmdKey))
        for (action, binding) in [(HotKeyAction.recordVideo, video), (.studioRecording, studio), (.recordGif, gif), (.stopRecording, stop)] {
            CaptureSettings.setHotKeyBinding(binding, for: action, defaults: defaults)
        }

        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        XCTAssertEqual(settings.hotKeyBinding(for: .recordVideo), video)
        XCTAssertEqual(settings.hotKeyBinding(for: .studioRecording), studio)
        XCTAssertEqual(settings.hotKeyBinding(for: .recordGif), gif)
        XCTAssertEqual(settings.hotKeyBinding(for: .stopRecording), stop)

        CaptureSettings.resetStoredDefaults(defaults, preservingHotKeys: true)
        XCTAssertEqual(settings.hotKeyBinding(for: .studioRecording), studio)
        XCTAssertEqual(settings.hotKeyBinding(for: .stopRecording), stop)
        CaptureSettings.resetStoredDefaults(defaults)
        XCTAssertFalse(settings.hotKeyBinding(for: .screenshot).isUnbound)
        for action in HotKeyAction.allCases where action != .screenshot {
            XCTAssertTrue(settings.hotKeyBinding(for: action).isUnbound)
        }
    }

    func testStudioProjectFolderDefaultsToStudioInsideTheVideoFolder() {
        let videos = URL(fileURLWithPath: "/Users/someone/Movies/TinyClips", isDirectory: true)

        for configured in ["", "   ", "relative/folder", " /Volumes/Work/Projects"] {
            XCTAssertFalse(StudioProjectSaveLocation.isCustom(configured))
            XCTAssertEqual(StudioProjectSaveLocation.resolve(configured: configured, videoFolder: videos).path, "/Users/someone/Movies/TinyClips/Studio")
        }
        for configured in ["/Volumes/Work/Projects ", "/Volumes/Work/Projects\u{00A0}"] {
            XCTAssertTrue(StudioProjectSaveLocation.isCustom(configured))
            XCTAssertEqual(StudioProjectSaveLocation.resolve(configured: configured, videoFolder: videos).path, configured)
        }
    }

    func testStudioProjectFolderPrepareCreatesTheDefaultAndFallsBack() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("TinyClipsSaveLocation-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let videos = root.appendingPathComponent("Videos", isDirectory: true)
        let chosen = root.appendingPathComponent("Projects", isDirectory: true)

        // A chosen folder that is gone falls back to the default, which is created.
        let prepared = StudioProjectSaveLocation.prepare(configured: chosen.path, videoFolder: videos)
        XCTAssertEqual(prepared.standardizedFileURL.path, videos.appendingPathComponent("Studio").standardizedFileURL.path)
        XCTAssertTrue(FileManager.default.fileExists(atPath: prepared.path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: chosen.path))

        // The App Store build cannot see outside its sandbox, so it trusts the chosen folder.
        XCTAssertEqual(StudioProjectSaveLocation.prepare(configured: chosen.path, videoFolder: videos, trustChosenFolder: true).path, chosen.path)

        try FileManager.default.createDirectory(at: chosen, withIntermediateDirectories: true)
        XCTAssertEqual(StudioProjectSaveLocation.prepare(configured: chosen.path, videoFolder: videos).path, chosen.path)
        XCTAssertEqual(StudioProjectSaveLocation.resolve(configured: chosen.path, videoFolder: videos, useDefaults: true).path, videos.appendingPathComponent("Studio").path)
        XCTAssertEqual(StudioProjectSaveLocation.prepare(configured: chosen.path, videoFolder: videos, useDefaults: true, trustChosenFolder: true).path, videos.appendingPathComponent("Studio").path)
        XCTAssertEqual(StudioProjectSaveLocation.resolve(configured: chosen.path, videoFolder: videos, useDefaults: false).path, chosen.path)

        let chosenWithSpace = root.appendingPathComponent("Projects ", isDirectory: true)
        try FileManager.default.createDirectory(at: chosenWithSpace, withIntermediateDirectories: true)
        XCTAssertEqual(StudioProjectSaveLocation.prepare(configured: chosenWithSpace.path, videoFolder: videos).path, chosenWithSpace.path)

        // When Studio cannot be created, the video folder is used.
        let blocked = root.appendingPathComponent("Blocked", isDirectory: true)
        try FileManager.default.createDirectory(at: blocked, withIntermediateDirectories: true)
        try Data("a file".utf8).write(to: blocked.appendingPathComponent("Studio"))
        XCTAssertEqual(StudioProjectSaveLocation.prepare(configured: "", videoFolder: blocked).path, blocked.path)
    }

    func testResetClearsTheStudioProjectFolder() {
        defaults.set("/Volumes/Work/Projects", forKey: StudioProjectSaveLocation.settingsKey)

        CaptureSettings.resetStoredDefaults(defaults)

        XCTAssertNil(defaults.object(forKey: StudioProjectSaveLocation.settingsKey))
    }

    func testResetRestoresTheLiveSettingsAndSurvivesRelaunch() {
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertFalse(settings.studioRevealAfterFirstSave)
        settings.useDefaultSaveDirectories = false
        settings.screenshotSaveDirectory = "/Work/Pictures"
        settings.videoSaveDirectory = "/Work/Movies"
        settings.gifSaveDirectory = "/Work/GIFs"
        settings.studioProjectFolder = "/Work/Projects"
        settings.studioRevealAfterFirstSave = true
        settings.videoCodec = .hevc
        settings.preventDisplaySleepWhileRecording = false
        XCTAssertTrue(CaptureSettings(defaults: defaults).studioRevealAfterFirstSave)
        XCTAssertEqual(defaults.string(forKey: CaptureSettings.videoCodecKey), VideoCodec.hevc.rawValue)

        settings.resetPreferences()

        for model in [settings, CaptureSettings(defaults: defaults)] {
            XCTAssertTrue(model.useDefaultSaveDirectories)
            for type in [CaptureType.screenshot, .video, .gif] {
                XCTAssertEqual(model.saveDirectoryPath(for: type), CaptureSettings.defaultSaveDirectoryURL(for: type).path)
            }
            XCTAssertEqual(model.studioProjectFolder, "")
            XCTAssertFalse(model.studioRevealAfterFirstSave)
            XCTAssertEqual(model.videoCodec, .h264)
            XCTAssertTrue(model.preventDisplaySleepWhileRecording)
        }
    }

    private func storeDefaultSaveDirectories() {
        for type in [CaptureType.screenshot, .video, .gif] {
            defaults.set(CaptureSettings.defaultSaveDirectoryURL(for: type).path, forKey: "\(type.rawValue)SaveDirectory")
        }
    }

    func testDefaultFoldersStayOnAfterTheirPathsAreSaved() {
        CaptureSettings.migrateSaveDirectorySettings(in: defaults)
        XCTAssertTrue(defaults.bool(forKey: CaptureSettings.useDefaultSaveDirectoriesKey))

        // A fresh install, or a reset, saves the default paths before the next launch reads them.
        defaults.removeObject(forKey: CaptureSettings.useDefaultSaveDirectoriesKey)
        storeDefaultSaveDirectories()
        CaptureSettings.migrateSaveDirectorySettings(in: defaults)
        CaptureSettings.migrateSaveDirectorySettings(in: defaults)

        XCTAssertTrue(defaults.bool(forKey: CaptureSettings.useDefaultSaveDirectoriesKey))
        XCTAssertFalse(CaptureSettings.hasCustomSaveDirectory(in: defaults))
    }

    func testDefaultFoldersTurnedOffByOlderBuildsAreTurnedBackOnOnce() {
        storeDefaultSaveDirectories()
        defaults.set(false, forKey: CaptureSettings.useDefaultSaveDirectoriesKey)

        CaptureSettings.migrateSaveDirectorySettings(in: defaults)
        XCTAssertTrue(defaults.bool(forKey: CaptureSettings.useDefaultSaveDirectoriesKey))

        // Turning it off afterwards is kept, even before a folder is chosen.
        defaults.set(false, forKey: CaptureSettings.useDefaultSaveDirectoriesKey)
        CaptureSettings.migrateSaveDirectorySettings(in: defaults)
        XCTAssertFalse(defaults.bool(forKey: CaptureSettings.useDefaultSaveDirectoriesKey))
    }

    func testChosenFoldersKeepDefaultFoldersOff() {
        storeDefaultSaveDirectories()
        defaults.set("/Volumes/Work/Clips", forKey: "videoSaveDirectory")
        defaults.set(false, forKey: CaptureSettings.useDefaultSaveDirectoriesKey)

        CaptureSettings.migrateSaveDirectorySettings(in: defaults)

        XCTAssertFalse(defaults.bool(forKey: CaptureSettings.useDefaultSaveDirectoriesKey))
        XCTAssertEqual(defaults.string(forKey: "videoSaveDirectory"), "/Volumes/Work/Clips")
    }

    func testLegacySaveFolderTurnsDefaultFoldersOffAndIsCopied() {
        defaults.set("/Users/someone/Desktop", forKey: "saveDirectory")
        defaults.set("/Users/someone/Recordings", forKey: "videoGifSaveDirectory")

        CaptureSettings.migrateSaveDirectorySettings(in: defaults)

        XCTAssertFalse(defaults.bool(forKey: CaptureSettings.useDefaultSaveDirectoriesKey))
        XCTAssertEqual(defaults.string(forKey: "screenshotSaveDirectory"), "/Users/someone/Desktop")
        XCTAssertEqual(defaults.string(forKey: "videoSaveDirectory"), "/Users/someone/Recordings")
        XCTAssertEqual(defaults.string(forKey: "gifSaveDirectory"), "/Users/someone/Recordings")
    }

    func testSaveFolderPathsResolveLinksInTheFoldersThatExist() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("TinyClipsSaveLinks-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let pictures = root.appendingPathComponent("Pictures", isDirectory: true)
        let containerData = root.appendingPathComponent("Containers/Data", isDirectory: true)
        try FileManager.default.createDirectory(at: pictures, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: containerData, withIntermediateDirectories: true)
        try FileManager.default.createSymbolicLink(
            atPath: containerData.appendingPathComponent("Pictures").path,
            withDestinationPath: "../../Pictures"
        )

        // Like the App Store sandbox's Pictures, a link to the real folder that TinyClips is not yet in.
        let linked = containerData.appendingPathComponent("Pictures/TinyClips/Studio", isDirectory: true)
        let real = pictures.resolvingSymlinksInPath().appendingPathComponent("TinyClips/Studio")

        XCTAssertEqual(CaptureSettings.resolvingSymlinksInExistingPath(linked).path, real.path)
        XCTAssertTrue(CaptureSettings.isSameDirectory(linked.path + "/", as: real))
        XCTAssertFalse(CaptureSettings.isSameDirectory(pictures.path, as: real))
    }

    func testLegacyUploadcareCleanupRunsOnceAndRetriesWhenKeychainFails() {
        for key in LegacyUploadcareData.defaultsKeys {
            defaults.set(true, forKey: key)
        }
        defaults.set(true, forKey: "saveDirectory")
        var deletions = 0

        LegacyUploadcareData.remove(defaults: defaults) { deletions += 1; return false }
        XCTAssertEqual(deletions, 1)
        XCTAssertFalse(defaults.bool(forKey: LegacyUploadcareData.removedKey))
        for key in LegacyUploadcareData.defaultsKeys {
            XCTAssertNil(defaults.object(forKey: key), key)
        }

        LegacyUploadcareData.remove(defaults: defaults) { deletions += 1; return true }
        LegacyUploadcareData.remove(defaults: defaults) { deletions += 1; return true }
        XCTAssertEqual(deletions, 2)
        XCTAssertTrue(defaults.bool(forKey: LegacyUploadcareData.removedKey))
        XCTAssertTrue(defaults.bool(forKey: "saveDirectory"))
    }

    func testNightlyChannelKeepsItsFoldersApartFromTheReleaseApp() {
        let release = AppChannel(infoDictionary: ["CFBundleName": "TinyClips"])
        XCTAssertFalse(release.isNightly)
        XCTAssertNil(release.commit)
        XCTAssertEqual(release.displayName, "Tiny Clips")
        XCTAssertEqual(release.folderName, "TinyClips")

        let nightly = AppChannel(infoDictionary: [
            AppChannel.infoKey: AppChannel.nightlyValue,
            AppChannel.commitInfoKey: "0123456789abcdef"
        ])
        XCTAssertTrue(nightly.isNightly)
        XCTAssertEqual(nightly.displayName, "Tiny Clips - Nightly")
        XCTAssertEqual(nightly.folderName, "TinyClips Nightly")
        XCTAssertEqual(nightly.shortCommit, "0123456")

        XCTAssertFalse(AppChannel(infoDictionary: [AppChannel.infoKey: "beta"]).isNightly)
        XCTAssertNil(AppChannel(infoDictionary: [AppChannel.commitInfoKey: "  "]).commit)
        XCTAssertFalse(AppChannel(infoDictionary: nil).isNightly)
    }

    func testTheTestHostIsNotANightly() {
        XCTAssertEqual(AppChannel.current.folderName, "TinyClips")
        XCTAssertEqual(CaptureSettings.defaultSaveDirectoryURL(for: .video).lastPathComponent, "TinyClips")
    }

    func testDontAskAgainTurnsOffConfirmationOnlyWithAConfirmedDelete() {
        XCTAssertEqual(
            ClipDeletePrompt.resolve(confirmed: true, suppress: true),
            ClipDeletePrompt.Outcome(delete: true, confirmDelete: false)
        )
        XCTAssertEqual(
            ClipDeletePrompt.resolve(confirmed: false, suppress: true),
            ClipDeletePrompt.Outcome(delete: false, confirmDelete: true)
        )
        XCTAssertEqual(
            ClipDeletePrompt.resolve(confirmed: true, suppress: false),
            ClipDeletePrompt.Outcome(delete: true, confirmDelete: true)
        )
    }

    func testClipDeletesFollowTheSettingButStudioProjectsAlwaysAsk() {
        XCTAssertTrue(ClipDeletePrompt.shouldAsk(confirmDelete: true))
        XCTAssertFalse(ClipDeletePrompt.shouldAsk(confirmDelete: false))
        XCTAssertTrue(ClipDeletePrompt.shouldAsk(confirmDelete: false, isStudioProject: true))
    }
}