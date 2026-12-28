import XCTest

/// `PrivacyInfo.xcprivacy` goes into the privacy report of each app, and nothing else in the package reads it.
final class PrivacyManifestTests: XCTestCase {
    func testTheManifestNamesTheDataThatTheServerKeeps() throws {
        let file = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Sources/KyberwareSDK/PrivacyInfo.xcprivacy")
        let manifest = try PropertyListSerialization.propertyList(from: Data(contentsOf: file), format: nil) as? [String: Any]
        let entries = try XCTUnwrap(manifest?["NSPrivacyCollectedDataTypes"] as? [[String: Any]])

        var isLinked: [String: Bool] = [:]
        for entry in entries {
            let type = try XCTUnwrap(entry["NSPrivacyCollectedDataType"] as? String)
            isLinked[type] = try XCTUnwrap(entry["NSPrivacyCollectedDataTypeLinked"] as? Bool, type)
            XCTAssertEqual(entry["NSPrivacyCollectedDataTypeTracking"] as? Bool, false, type)
            XCTAssertEqual((entry["NSPrivacyCollectedDataTypePurposes"] as? [String])?.isEmpty, false, type)
        }

        XCTAssertEqual(isLinked, [
            "NSPrivacyCollectedDataTypeDeviceID": false,
            "NSPrivacyCollectedDataTypeProductInteraction": false,
            "NSPrivacyCollectedDataTypeOtherUsageData": false,
            // The login key. The server keeps a hash of it with the installation.
            "NSPrivacyCollectedDataTypeUserID": true,
        ])
    }
}
