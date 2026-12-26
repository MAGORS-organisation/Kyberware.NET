import XCTest
@testable import KyberwareSDK

/// The static functions that an app calls, with the real folder and the real Keychain. The other tests use fakes behind
/// these functions. A package test in the Simulator cannot use the Keychain, so no test here needs an installation ID
/// that lasts.
final class StaticFunctionsTests: XCTestCase {
    /// Each test has storage namespaces of its own.
    private let namespace = "tests-\(UUID().uuidString)"
    private lazy var other = namespace + "-other"

    override func tearDown() {
        Kyberware.deleteLocalData(storageNamespace: namespace)
        Kyberware.deleteLocalData(storageNamespace: other)
    }

    private func configure(_ namespace: String) throws -> Kyberware {
        var config = TestSupport.makeConfig()
        config.storageNamespace = namespace
        return try Kyberware.configure(config)
    }

    private func hasFolder(_ namespace: String) throws -> Bool {
        let storage = try XCTUnwrap(KyberwareStorage.location(namespace: namespace))
        return FileManager.default.fileExists(atPath: storage.directory.path)
    }

    func testDeleteLocalDataStopsTheSharedInstanceAndDeletesItsData() async throws {
        let first = try configure(namespace)
        first.setConsent(.granted())
        XCTAssertTrue(try Kyberware.shared === first)
        XCTAssertTrue(try hasFolder(namespace))

        Kyberware.deleteLocalData(storageNamespace: namespace)

        XCTAssertFalse(Kyberware.isConfigured)
        XCTAssertFalse(try hasFolder(namespace))
        do {
            _ = try await first.resolve()
            XCTFail("the instance that the app still holds must be stopped")
        } catch let error as KyberwareError {
            XCTAssertEqual(error, .notConfigured)
        }
        let next = try configure(namespace)
        XCTAssertNotEqual(next.installId, first.installId)
        XCTAssertFalse(next.consent.attribution)
    }

    func testDeleteLocalDataOfADifferentNamespaceKeepsTheSharedInstance() throws {
        _ = try configure(other)
        let shared = try configure(namespace)

        Kyberware.deleteLocalData(storageNamespace: other)

        XCTAssertTrue(try Kyberware.shared === shared)
        XCTAssertTrue(try hasFolder(namespace))
        XCTAssertFalse(try hasFolder(other))
    }

    func testASecondConfigureGoesOnWithTheStateOfTheFirst() throws {
        let first = try configure(namespace)
        let second = try configure(namespace)
        XCTAssertTrue(try Kyberware.shared === second)

        first.setConsent(.granted())

        XCTAssertTrue(second.consent.attribution, "an app can still hold the first instance")
        XCTAssertFalse(try configure(other).consent.attribution, "a different namespace has a state of its own")
    }
}
