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

    // An app with two namespaces holds its instances itself, because `shared` is only the newest of all.

    func testDeleteLocalDataStopsAnInstanceThatIsNotTheSharedOne() async throws {
        let first = try configure(namespace)
        first.setConsent(.granted())
        let shared = try configure(other)

        Kyberware.deleteLocalData(storageNamespace: namespace)

        XCTAssertTrue(try Kyberware.shared === shared)
        XCTAssertFalse(try hasFolder(namespace))
        do {
            _ = try await first.resolve()
            XCTFail("it would send the deleted installation ID")
        } catch let error as KyberwareError {
            XCTAssertEqual(error, .notConfigured)
        }
        XCTAssertNotEqual(try configure(namespace).installId, first.installId)
    }

    func testASecondConfigureGoesOnWithTheStateOfTheFirstAlsoWhenADifferentNamespaceCameInBetween() throws {
        let first = try configure(namespace)
        first.setConsent(.granted())
        _ = try configure(other)
        let third = try configure(namespace)
        XCTAssertTrue(third.consent.attribution)

        first.setConsent(.denied())

        XCTAssertFalse(third.consent.attribution)
        third.track(.linkOpen(url: URL(string: "https://links.example.test/x")!))
        XCTAssertEqual(StateStore(storage: KyberwareStorage.location(namespace: namespace)).current.consent?.attribution, false)
    }

    func testAWithdrawalDeletesTheEventsAlsoWhenADifferentNamespaceIsTheSharedOne() throws {
        let first = try configure(namespace)
        first.setConsent(.granted())
        first.track(.session())
        _ = try configure(other)
        let storage = try XCTUnwrap(KyberwareStorage.location(namespace: namespace))
        XCTAssertTrue(storage.exists(EventQueue.fileName))

        first.setConsent(.denied())

        XCTAssertFalse(storage.exists(EventQueue.fileName))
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
