import XCTest
@testable import KyberwareSDK

/// Consent is an input to the pipeline, not a filter after the fact: with
/// attribution consent absent the `signals` object is not in the body at all,
/// and with analytics consent absent behavioural events are never queued.
final class ConsentGatingTests: XCTestCase {
    private let moment = TestDates.moment

    func testSignalsRequireBothTheStrategyAndConsent() {
        XCTAssertFalse(Kyberware.shouldAttachSignals(strategies: .deterministic, consent: .denied(at: moment)))
        XCTAssertFalse(Kyberware.shouldAttachSignals(strategies: .deterministic, consent: .granted(at: moment)), "consent alone does not turn collection on")
        XCTAssertFalse(Kyberware.shouldAttachSignals(strategies: [.probabilistic], consent: .denied(at: moment)), "the strategy alone does not either")
        XCTAssertFalse(Kyberware.shouldAttachSignals(strategies: [.probabilistic], consent: .analyticsOnly(at: moment)), "analytics consent is not attribution consent")
        XCTAssertTrue(Kyberware.shouldAttachSignals(strategies: [.probabilistic], consent: .granted(at: moment)))
        XCTAssertTrue(Kyberware.shouldAttachSignals(strategies: [.probabilistic], consent: KyberwareConsent(analytics: false, attribution: true, timestamp: moment)))
    }

    func testResolveOmitsTheSignalsObjectWhenConsentIsDenied() async throws {
        let transport = StubTransport([.init(status: 200, body: TestSupport.unmatchedResponse)])
        let kyberware = try TestSupport.makeKyberware(
            transport: transport, storage: nil,
            consent: .denied(at: moment), strategies: [.claimCode, .login, .probabilistic])
        kyberware.setConsent(.denied(at: moment))

        _ = try await kyberware.resolve()

        let body = try transport.requestBody()
        XCTAssertNil(body["signals"], "omitted entirely, not sent empty")
        XCTAssertEqual(body["install_id"] as? String, kyberware.installId)
        XCTAssertEqual(body["platform"] as? String, KyberwarePlatform.wireName)
        XCTAssertEqual(body["app_version"] as? String, "3.4.1")
        XCTAssertEqual(body["os_version"] as? String, KyberwarePlatform.osVersion())
        XCTAssertNil(body["referrer"])
        XCTAssertNil(body["claim_code"])
        let consent = try XCTUnwrap(body["consent"] as? [String: Any])
        XCTAssertEqual(consent["analytics"] as? Bool, false)
        XCTAssertEqual(consent["attribution"] as? Bool, false)
        XCTAssertEqual(consent["ts"] as? String, "2026-09-03T10:00:00+00:00")
    }

    func testResolveOmitsTheSignalsObjectWhenProbabilisticIsOff() async throws {
        let transport = StubTransport([.init(status: 200, body: TestSupport.unmatchedResponse)])
        let kyberware = try TestSupport.makeKyberware(
            transport: transport, storage: nil, consent: .granted(at: moment), strategies: .deterministic)

        _ = try await kyberware.resolve()

        let body = try transport.requestBody()
        XCTAssertNil(body["signals"])
        XCTAssertEqual((body["consent"] as? [String: Any])?["attribution"] as? Bool, true)
    }

    func testResolveAttachesSignalsOnlyWithStrategyAndConsent() async throws {
        let transport = StubTransport([.init(status: 200, body: TestSupport.unmatchedResponse)])
        let kyberware = try TestSupport.makeKyberware(
            transport: transport, storage: nil, consent: .granted(at: moment), strategies: [.claimCode, .probabilistic])

        _ = try await kyberware.resolve()

        let signals = try XCTUnwrap(try transport.requestBody()["signals"] as? [String: Any])
        XCTAssertNotNil(signals["tz_offset"] as? Int)
        XCTAssertEqual(signals["tz_offset"] as? Int, TimeZone.current.secondsFromGMT() / 60)
        for key in signals.keys {
            XCTAssertTrue(["language", "screen", "tz_offset", "device_model"].contains(key), "unexpected signal \(key)")
        }
    }

    func testConsentChangeAppliesToTheNextResolve() async throws {
        let transport = StubTransport([.init(status: 200, body: TestSupport.unmatchedResponse)])
        let kyberware = try TestSupport.makeKyberware(
            transport: transport, storage: nil, consent: .denied(at: moment), strategies: [.probabilistic, .claimCode])

        kyberware.setConsent(.granted(at: moment))
        _ = try await kyberware.resolve()

        XCTAssertNotNil(try transport.requestBody()["signals"])
    }

    // MARK: - Which decision a resolve sends

    private func assertSent(_ consent: KyberwareConsent, by server: FakeServer, _ message: String) throws {
        let sent = try XCTUnwrap(try server.lastBody()["consent"] as? [String: Any], message)
        XCTAssertEqual(sent["analytics"] as? Bool, consent.analytics, message)
        XCTAssertEqual(sent["attribution"] as? Bool, consent.attribution, message)
        XCTAssertEqual(sent["ts"] as? String, "2026-09-03T10:00:00+00:00", message)
    }

    func testResolveSendsNoConsentWhenNobodyDecided() async throws {
        let server = FakeServer(answer: TestSupport.unmatchedResponse)

        // The default of `KyberwareConfig`. A refusal that an app gives there looks the same.
        _ = try await TestSupport.makeKyberware(transport: server, storage: nil, consent: .denied(at: moment)).resolve()

        XCTAssertEqual(server.requestCount, 1)
        XCTAssertNil(try server.lastBody()["consent"], "the server would take it for a refusal of the user")
    }

    func testResolveSendsAConsentOfTheConfiguration() async throws {
        let attributionOnly = KyberwareConsent(analytics: false, attribution: true, timestamp: moment)
        for consent in [KyberwareConsent.granted(at: moment), .analyticsOnly(at: moment), attributionOnly] {
            let server = FakeServer(answer: TestSupport.unmatchedResponse)

            _ = try await TestSupport.makeKyberware(transport: server, storage: nil, consent: consent).resolve()

            try assertSent(consent, by: server, "\(consent)")
        }
    }

    func testResolveSendsARefusalOfTheUserAlsoAfterASecondConfigureAndARelaunch() async throws {
        let refusal = KyberwareConsent.denied(at: moment)
        for later in ["the same instance", "a second configure", "a relaunch"] {
            let server = FakeServer(answer: TestSupport.unmatchedResponse)
            let storage = try TestSupport.makeStorage()
            let keychain = MemoryKeychain()
            let first = try TestSupport.makeKyberware(transport: server, storage: storage, keychain: keychain)
            first.setConsent(refusal)
            var kyberware = first
            if later != "the same instance" {
                kyberware = try TestSupport.makeKyberware(
                    transport: server, storage: storage, keychain: keychain, replacing: later == "a second configure" ? first : nil)
                first.shutdown()
            }

            _ = try await kyberware.resolve()

            try assertSent(refusal, by: server, later)
        }
    }

    func testBehaviouralEventsAreGatedOnAnalyticsConsent() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil, consent: .denied(at: moment))
        XCTAssertEqual(kyberware.pendingEventCount, 0, "first_open waits for consent")

        kyberware.track(.custom(name: "tapped"))
        kyberware.track(.session())
        kyberware.track(.conversion(name: "purchase", value: 1, currency: "EUR"))
        XCTAssertEqual(kyberware.pendingEventCount, 0)

        kyberware.track(.linkOpen(url: URL(string: "https://links.example.test/aB3xK9pQ")!))
        XCTAssertEqual(kyberware.pendingEventCount, 1, "link_open is a first-party observation and is never gated")

        kyberware.setConsent(.granted(at: moment))
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.linkOpen, .firstOpen])

        kyberware.track(.custom(name: "tapped"))
        XCTAssertEqual(kyberware.pendingEventCount, 3)
    }

    func testWithdrawingAnalyticsConsentDiscardsQueuedBehaviouralEvents() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil, consent: .granted(at: moment))
        kyberware.track(.custom(name: "tapped"))
        kyberware.track(.linkOpen(url: URL(string: "https://links.example.test/aB3xK9pQ")!))
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.firstOpen, .custom, .linkOpen])

        kyberware.setConsent(.denied(at: moment))

        XCTAssertEqual(kyberware.queue.events.map(\.type), [.linkOpen])
        XCTAssertEqual(kyberware.consent, .denied(at: moment))
    }

    @available(*, deprecated, message: "Calls the old name on purpose.")
    func testUpdateConsentIsSetConsent() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil, consent: .denied(at: moment))

        kyberware.updateConsent(.granted(at: moment))

        XCTAssertEqual(kyberware.consent, .granted(at: moment))
    }

    func testFirstOpenIsEmittedOncePerInstallation() throws {
        let storage = try TestSupport.makeStorage()
        let keychain = MemoryKeychain()
        let first = try TestSupport.makeKyberware(transport: StubTransport(), storage: storage, keychain: keychain, consent: .granted(at: moment))
        XCTAssertEqual(first.queue.events.map(\.type), [.firstOpen])

        first.setConsent(.granted(at: moment))
        XCTAssertEqual(first.queue.events.map(\.type), [.firstOpen], "not repeated on a consent update")
        first.shutdown()

        // A relaunch (same storage, same Keychain) loads the persisted queue and adds nothing.
        let second = try TestSupport.makeKyberware(transport: StubTransport(), storage: storage, keychain: keychain, consent: .granted(at: moment))
        XCTAssertEqual(second.queue.events.map(\.type), [.firstOpen])
        XCTAssertTrue(second.stateStore.current.firstOpenTracked)
    }
}
