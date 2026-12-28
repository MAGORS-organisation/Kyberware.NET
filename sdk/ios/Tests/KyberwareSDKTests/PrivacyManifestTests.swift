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

        // The login key has no entry, because the server compares it and does not store it.
        XCTAssertEqual(isLinked, [
            // The installation id identifies one installation for a long time, and each event has it. Thus both are personal
            // data, and Apple counts personal data as linked to the user.
            "NSPrivacyCollectedDataTypeDeviceID": true,
            "NSPrivacyCollectedDataTypeProductInteraction": true,
            // The device signals. The server does not store their values, but a match keeps which of them agreed.
            "NSPrivacyCollectedDataTypeOtherUsageData": false,
        ])
    }
}
