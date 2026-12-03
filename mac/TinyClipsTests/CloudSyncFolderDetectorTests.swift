import XCTest
@testable import TinyClips

final class CloudSyncFolderDetectorTests: XCTestCase {
    private let home = "/Users/alex"

    private func provider(_ path: String) -> CloudStorageProvider? {
        CloudSyncFolderDetector.provider(forPath: path, homeDirectory: home)
    }

    func testCloudStorageFoldersAreDetectedByProvider() {
        XCTAssertEqual(provider("/Users/alex/Library/CloudStorage/OneDrive-Personal"), .oneDrive)
        XCTAssertEqual(provider("/Users/alex/Library/CloudStorage/OneDrive-Contoso/Videos"), .oneDrive)
        XCTAssertEqual(provider("/Users/alex/Library/CloudStorage/Dropbox/Clips"), .dropbox)
        XCTAssertEqual(provider("/Users/alex/Library/CloudStorage/GoogleDrive-alex@example.com/My Drive"), .googleDrive)
        XCTAssertEqual(provider("/Users/alex/Library/CloudStorage/Box-Box"), .box)
        XCTAssertEqual(provider("/Users/alex/Library/CloudStorage/pCloud/Clips"), .other)
    }

    func testICloudDriveMobileDocumentsIsDetected() {
        XCTAssertEqual(
            provider("/Users/alex/Library/Mobile Documents/com~apple~CloudDocs/Recordings"),
            .iCloudDrive
        )
    }

    func testLegacyHomeFoldersAreDetected() {
        XCTAssertEqual(provider("/Users/alex/Dropbox"), .dropbox)
        XCTAssertEqual(provider("/Users/alex/Dropbox (Personal)/Clips"), .dropbox)
        XCTAssertEqual(provider("/Users/alex/Google Drive/Clips"), .googleDrive)
        XCTAssertEqual(provider("/Users/alex/OneDrive - Contoso"), .oneDrive)
        XCTAssertEqual(provider("/Users/alex/Box/Clips"), .box)
        XCTAssertEqual(provider("/Volumes/GoogleDrive/My Drive"), .googleDrive)
    }

    func testNestedSubfolderAndUnstandardizedPathsAreDetected() {
        XCTAssertEqual(provider("/Users/alex/Dropbox/Work/2026/Demos/"), .dropbox)
        XCTAssertEqual(provider("/Users/alex//Library/./CloudStorage/OneDrive-Personal/Clips"), .oneDrive)
        XCTAssertEqual(
            CloudSyncFolderDetector.provider(forPath: "/Users/alex/Dropbox/Clips", homeDirectory: "/Users/alex/"),
            .dropbox
        )
    }

    func testLocalFoldersAreNotDetected() {
        XCTAssertNil(provider("/Users/alex/Movies/TinyClips"))
        XCTAssertNil(provider("/Users/alex/Desktop"))
        XCTAssertNil(provider("/Users/alex/Library/Application Support/TinyClips"))
        XCTAssertNil(provider("/Volumes/External/Clips"))
        XCTAssertNil(provider("/Users/alex"))
    }

    func testSimilarlyNamedFoldersAreNotDetected() {
        XCTAssertNil(provider("/Users/alex/DropboxNotes"))
        XCTAssertNil(provider("/Users/alex/Movies/Dropbox"))
        XCTAssertNil(provider("/Users/alex/OneDriveBackup"))
        XCTAssertNil(provider("/Users/alex/Boxes"))
        XCTAssertNil(provider("/Users/other/Dropbox"))
    }
}
