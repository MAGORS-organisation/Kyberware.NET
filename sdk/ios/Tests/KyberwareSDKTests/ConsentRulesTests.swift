import XCTest
@testable import KyberwareSDK

/// The consent rules of docs/sdk-consent.md. Each SDK has the same cases, with the same numbers. After them come the
/// cases of storage that fails, of a second `configure`, and of `deleteLocalData`.
final class ConsentRulesTests: XCTestCase {
    private let server = FakeServer()
    private let keychain = MemoryKeychain()
    private var storage: KyberwareStorage!

    private static let granted = KyberwareConsent.granted(at: TestDates.moment)
    private static let denied = KyberwareConsent.denied(at: TestDates.moment)
    private static let analyticsOnly = KyberwareConsent.analyticsOnly(at: TestDates.moment)
    private static let attributionOnly = KyberwareConsent(analytics: false, attribution: true, timestamp: TestDates.moment)

    /// 30 days: not final, because the user can still agree.
    private static let noMatch = DeferredLink(matched: false, matchType: .noMatch, confidence: 0, expiresIn: 2_592_000)
    private static let notFinalNoMatch = #"{"matched":false,"match_type":"none","confidence":0,"params":{},"expires_in":2592000}"#
    private static let open = KyberwareEvent.linkOpen(url: URL(string: "https://links.example.test/aB3xK9pQ")!)

    override func setUpWithError() throws {
        storage = try TestSupport.makeStorage()
    }

    /// Starts the SDK. By default the server has a match and gives it to each request.
    private func start(
        consent: KyberwareConsent = denied,
        on disk: KyberwareStorage? = nil,
        gateEvents: Bool = true,
        whileCollecting: @escaping @Sendable () -> Void = {},
        replacing previous: Kyberware? = nil
    ) throws -> Kyberware {
        try TestSupport.makeKyberware(
            transport: server,
            storage: disk ?? storage,
            keychain: keychain,
            consent: consent,
            strategies: [.claimCode, .login, .probabilistic],
            gateEvents: gateEvents,
            whileCollecting: whileCollecting,
            replacing: previous)
    }

    /// What the next process finds.
    private var stored: PersistedState { StateStore(storage: storage).current }

    /// The events that wait in the file.
    private var waiting: String { storage.read(EventQueue.fileName).map { String(decoding: $0, as: UTF8.self) } ?? "" }

    func testRule1WithoutTheAttributionConsentResolveGivesNoMatchAndStoresNone() async throws {
        let kyberware = try start()

        let link = try await kyberware.resolve()

        XCTAssertEqual(link, Self.noMatch)
        XCTAssertEqual(kyberware.deferredLink?.matched, false)
        XCTAssertEqual(stored.deferredLink?.matched, false)
        let again = try await kyberware.resolve()
        XCTAssertEqual(again, Self.noMatch)
        XCTAssertEqual(server.requestCount, 1, "the answer without a match is stored, so a start does not ask again")
    }

    func testRule1TheAnswerIsNotFinalAlsoWhenTheServerSaysThatItIs() async throws {
        server.answer.withLock { $0 = TestSupport.unmatchedResponse }
        let kyberware = try start()

        let link = try await kyberware.resolve()
        let again = try await kyberware.resolve()

        XCTAssertEqual(link, Self.noMatch)
        XCTAssertEqual(again, Self.noMatch)
        XCTAssertEqual(server.requestCount, 1)
    }

    func testRule2WithoutTheAttributionConsentNoEvidenceLeavesTheDevice() async throws {
        _ = try await start().resolve(claimCode: "ACDEFG", loginKey: "hashed")

        let body = try server.lastBody()
        for member in ["claim_code", "login_key", "referrer", "signals"] {
            XCTAssertNil(body[member], member)
        }
    }

    func testRule2EvidenceThatIsNotSentGivesAWarningAndNoFurtherRequest() async throws {
        let kyberware = try start()
        let log = RecordedLog()
        defer { log.stop() }

        _ = try await kyberware.resolve(claimCode: "ACDEFG")
        _ = try await kyberware.resolve(loginKey: "hashed")

        let lines = log.lines.current
        XCTAssertEqual(lines.filter { $0.contains("no attribution consent") }.count, 2, "\(lines)")
        XCTAssertEqual(server.requestCount, 1, "without the evidence, the stored answer is still the answer")
    }

    func testRule3TheWithdrawalDeletesTheMatchBeforeItReturns() async throws {
        let kyberware = try start()
        kyberware.setConsent(Self.granted)
        let before = try await kyberware.resolve()
        XCTAssertTrue(before.matched)
        let installId = kyberware.installId

        kyberware.setConsent(Self.analyticsOnly)

        XCTAssertNil(kyberware.deferredLink)
        XCTAssertNil(stored.deferredLink)
        XCTAssertEqual(kyberware.installId, installId, "the installation ID does not depend on the consent")
        let after = try await kyberware.resolve()
        XCTAssertEqual(after, Self.noMatch)
    }

    func testRule4AnAnswerIsNeitherStoredNorGivenOutWhenTheConsentWasWithdrawnInTheMeantime() async throws {
        for givenAgain in [false, true] {
            StateStore(storage: storage).reset()
            let kyberware = try start(consent: Self.granted)
            server.whileRunning.withLock {
                $0 = {
                    kyberware.setConsent(Self.denied)
                    if givenAgain { kyberware.setConsent(Self.granted) }
                }
            }

            let link = try await kyberware.resolve()

            XCTAssertEqual(link, Self.noMatch, "given again: \(givenAgain)")
            XCTAssertNil(stored.deferredLink, "given again: \(givenAgain)")
        }
    }

    func testRule4NoRequestLeavesTheDeviceWhenTheConsentWasWithdrawnWhileTheSignalsWereCollected() async throws {
        let started = Locked<Kyberware?>(nil)
        let kyberware = try start(consent: Self.granted, whileCollecting: { started.current?.setConsent(Self.denied) })
        started.withLock { $0 = kyberware }

        let link = try await kyberware.resolve(claimCode: "ACDEFG")

        XCTAssertEqual(link, Self.noMatch)
        XCTAssertEqual(server.requestCount, 0)
    }

    func testRule4AnAnswerWithoutAMatchIsNotKeptWhenTheConsentWasGivenInTheMeantime() async throws {
        let kyberware = try start()
        server.answer.withLock { $0 = TestSupport.unmatchedResponse }
        server.whileRunning.withLock { $0 = { kyberware.setConsent(Self.granted) } }
        let link = try await kyberware.resolve()
        XCTAssertEqual(link, Self.noMatch)
        server.whileRunning.withLock { $0 = {} }
        server.answer.withLock { $0 = TestSupport.matchedClaimCodeResponse }

        let next = try await kyberware.resolve()

        XCTAssertTrue(next.matched, "the next resolve asks the server again")
    }

    func testRule5AStartWithoutTheConsentDeletesWhatAnEarlierStartStored() async throws {
        // This app passes the decision with the configuration and never calls setConsent.
        let earlier = try start(consent: Self.granted)
        _ = try await earlier.resolve()
        earlier.track(.session())
        XCTAssertTrue(waiting.contains("session"))
        earlier.shutdown()

        let next = try start(consent: Self.denied)

        XCTAssertNil(stored.deferredLink)
        XCTAssertEqual(next.pendingEventCount, 0)
        XCTAssertEqual(waiting, "")
    }

    func testRule6AfterTheConsentIsGivenAgainResolveAsksTheServerAndStoresTheMatch() async throws {
        let kyberware = try start(consent: Self.granted)
        _ = try await kyberware.resolve()
        kyberware.setConsent(Self.denied)
        _ = try await kyberware.resolve()
        kyberware.setConsent(Self.granted)

        let link = try await kyberware.resolve()

        XCTAssertTrue(link.matched)
        XCTAssertEqual(server.requestCount, 3)
        XCTAssertEqual(stored.deferredLink, link)
    }

    func testRule6TheServerIsAskedAlsoWhenTheAnswerBeforeTheWithdrawalWasFinal() async throws {
        server.answer.withLock { $0 = TestSupport.unmatchedResponse }
        let kyberware = try start(consent: Self.granted)
        _ = try await kyberware.resolve()
        kyberware.setConsent(Self.denied)
        let withdrawn = try await kyberware.resolve()
        XCTAssertEqual(withdrawn, Self.noMatch)
        XCTAssertEqual(server.requestCount, 1, "the answer names no click, so it stays, and nothing has to be asked")
        kyberware.setConsent(Self.granted)
        server.answer.withLock { $0 = TestSupport.matchedClaimCodeResponse }

        let link = try await kyberware.resolve()

        XCTAssertTrue(link.matched)
    }

    func testRule6TheServerIsAskedAlsoWhenTheConsentComesOnlyWithTheConfiguration() async throws {
        // The decisions of three starts, and the answer to a request without the consent. It is final when the time for
        // a match is over.
        let cases = [
            ([Self.denied], Self.notFinalNoMatch),
            ([Self.denied], TestSupport.unmatchedResponse),
            ([Self.granted, Self.denied], TestSupport.unmatchedResponse),
        ]
        for (earlier, noMatch) in cases {
            StateStore(storage: storage).reset()
            server.answer.withLock { $0 = noMatch }
            for consent in earlier {
                let kyberware = try start(consent: consent)
                _ = try await kyberware.resolve()
                kyberware.shutdown()
            }
            server.answer.withLock { $0 = TestSupport.matchedClaimCodeResponse }

            let kyberware = try start(consent: Self.granted)

            XCTAssertNil(kyberware.deferredLink, "\(earlier) \(noMatch)")
            let link = try await kyberware.resolve()
            XCTAssertTrue(link.matched, "\(earlier) \(noMatch)")
            kyberware.shutdown()
        }
    }

    func testRule6AnAnswerWithTheConsentStaysSoAStartDoesNotAskAgain() async throws {
        // In the consent mode aggregate_only, each answer is like this one.
        server.answer.withLock { $0 = Self.notFinalNoMatch }
        let earlier = try start(consent: Self.granted)
        _ = try await earlier.resolve()
        earlier.shutdown()

        let link = try await start(consent: Self.granted).resolve()

        XCTAssertFalse(link.matched)
        XCTAssertEqual(server.requestCount, 1)
    }

    func testRule7WithoutTheAnalyticsConsentNoEventIsKeptAndTheWithdrawalDeletesTheEventsThatWait() throws {
        let kyberware = try start()
        kyberware.track(.session())
        kyberware.setConsent(Self.granted)
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.firstOpen], "the event from before is not kept")
        kyberware.track(.session())
        kyberware.track(Self.open)
        XCTAssertTrue(waiting.contains("session"))

        kyberware.setConsent(Self.attributionOnly)

        XCTAssertEqual(kyberware.queue.events.map(\.type), [.linkOpen], "an open of a link is not behaviour")
        XCTAssertFalse(waiting.contains("session"))
    }

    func testRule7AnAppCanSwitchItOff() throws {
        let kyberware = try start(gateEvents: false)
        kyberware.track(.session())
        kyberware.setConsent(Self.granted)

        kyberware.setConsent(Self.denied)
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.firstOpen, .session], "the withdrawal keeps the event")
        kyberware.shutdown()

        XCTAssertEqual(
            try start(gateEvents: false).queue.events.map(\.type), [.firstOpen, .session],
            "a start without the consent keeps it too")
    }

    func testRule7TheFirstOpenThatAWithdrawalDeletedIsNotSentLater() throws {
        let kyberware = try start(consent: Self.granted)
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.firstOpen])
        kyberware.setConsent(Self.denied)
        XCTAssertEqual(kyberware.pendingEventCount, 0)

        kyberware.setConsent(Self.granted)

        XCTAssertEqual(kyberware.pendingEventCount, 0)
    }

    func testRule8TheWithdrawalOfOneConsentKeepsTheDataOfTheOther() async throws {
        let kyberware = try start(consent: Self.granted)
        _ = try await kyberware.resolve()

        kyberware.setConsent(Self.attributionOnly)
        XCTAssertEqual(kyberware.deferredLink?.matched, true)

        kyberware.setConsent(Self.granted)
        kyberware.track(.session())
        kyberware.setConsent(Self.analyticsOnly)
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.session])
    }

    // MARK: - Storage that fails, and a second configure

    func testAWithdrawalOnAFullDiskIsNotForgottenAtTheNextStart() async throws {
        let isFull = Locked(false)
        let kyberware = try start(on: TestSupport.onADisk(storage, isFull: isFull))
        kyberware.setConsent(Self.granted)
        _ = try await kyberware.resolve()
        kyberware.track(.session())
        kyberware.track(Self.open)
        isFull.withLock { $0 = true }

        kyberware.setConsent(Self.denied)

        XCTAssertNil(kyberware.deferredLink)
        XCTAssertFalse(waiting.contains("session"))
        kyberware.shutdown()
        let next = try start()
        XCTAssertFalse(next.consent.attribution, "the file does not have the old decision anymore")
        XCTAssertFalse(next.consent.analytics)
        XCTAssertNil(next.deferredLink)
        XCTAssertEqual(next.installId, kyberware.installId, "a missing file would look like a new installation")
    }

    func testAStartWithoutTheConsentOnAFullDiskLeavesNoMatchInTheFile() async throws {
        // This app passes the decision with the configuration and never calls setConsent.
        let earlier = try start(consent: Self.granted)
        _ = try await earlier.resolve()
        earlier.shutdown()

        let next = try start(consent: Self.denied, on: TestSupport.onADisk(storage, isFull: Locked(true)))

        XCTAssertNil(stored.deferredLink)
        XCTAssertEqual(next.installId, earlier.installId, "a missing file would look like a new installation")
    }

    func testAStartOnAFullDiskNeverDeletesAStoredDecision() async throws {
        let earlier = try start(consent: Self.granted)
        _ = try await earlier.resolve()
        earlier.shutdown()
        StateStore(storage: storage).update { $0.consent = Self.denied }
        XCTAssertNotNil(stored.deferredLink)

        let next = try start(consent: Self.granted, on: TestSupport.onADisk(storage, isFull: Locked(true)))

        XCTAssertNil(next.deferredLink)
        XCTAssertEqual(stored.consent, Self.denied, "without it, the next start would use the consent of the configuration")
    }

    func testALogSinkCanReadTheStateWhenAWriteFails() throws {
        let isFull = Locked(false)
        let kyberware = try start(on: TestSupport.onADisk(storage, isFull: isFull))
        isFull.withLock { $0 = true }
        let log = RecordedLog(sink: { _ = kyberware.deferredLink })
        defer { log.stop() }

        let isFree = TestSupport.ends { kyberware.setConsent(Self.granted) }

        XCTAssertTrue(isFree, "the lock of the state must be free while the sink runs")
        let lines = log.lines.current
        XCTAssertTrue(lines.contains { $0.contains("could not persist SDK state") }, "\(lines)")
    }

    func testADecisionAndWhatItDeletesAreOneWrite() async throws {
        // So a process that ends in the middle leaves the old state or the new one, and no mixture.
        let writes = Locked<[PersistedState]>([])
        let directory = storage.directory
        let disk = KyberwareStorage(directory: directory) { data, file in
            try data.write(to: file, options: [.atomic])
            guard file.lastPathComponent == StateStore.fileName else { return }
            let state = try KyberwareAPI.makeDecoder().decode(PersistedState.self, from: data)
            writes.withLock { $0.append(state) }
        }
        let kyberware = try start(consent: Self.granted, on: disk)
        _ = try await kyberware.resolve()

        kyberware.setConsent(Self.denied)
        _ = try await kyberware.resolve()
        kyberware.setConsent(Self.granted)

        for state in writes.current where state.consent != nil {
            XCTAssertFalse(state.consent?.attribution == false && state.deferredLink?.matched == true, "a match without the consent")
            XCTAssertFalse(state.consent?.attribution == true && state.deferredLink != nil, "an answer from before the consent")
        }
    }

    func testAWithdrawalAfterASecondConfigureIsNotUndoneByTheFirstInstance() async throws {
        let first = try start(consent: Self.denied)
        first.setConsent(Self.granted)
        let second = Locked<Kyberware?>(nil)
        server.whileRunning.withLock { [server, keychain, storage] in
            $0 = {
                let instance = try? TestSupport.makeKyberware(
                    transport: server, storage: storage, keychain: keychain, replacing: first)
                first.shutdown()
                instance?.setConsent(Self.denied)
                second.withLock { $0 = instance }
            }
        }

        let link = try await first.resolve()

        XCTAssertEqual(link, Self.noMatch)
        XCTAssertEqual(second.current?.installId, first.installId)
        XCTAssertEqual(stored.consent, Self.denied)
        XCTAssertNil(stored.deferredLink)
    }

    func testASecondConfigureKeepsTheEventsAlsoWhenTheFirstHadNoLastingID() throws {
        keychain.isLocked.withLock { $0 = true }
        let first = try start()
        first.track(Self.open)
        keychain.isLocked.withLock { $0 = false }

        let second = try start(replacing: first)
        first.shutdown()

        XCTAssertNotEqual(second.installId, first.installId, "the first ID could not be stored")
        XCTAssertEqual(second.queue.events.map(\.type), [.linkOpen])
    }

    func testADecisionStaysInForceAfterASecondConfigure() async throws {
        for isKeychainLocked in [false, true] {
            StateStore(storage: storage).reset()
            // The second instance can then create the first installation ID.
            try keychain.delete(service: InstallIdStore.service, account: "tests")
            keychain.isLocked.withLock { $0 = isKeychainLocked }
            let first = try start(consent: Self.denied)
            first.setConsent(Self.granted)
            keychain.isLocked.withLock { $0 = false }

            let second = try start(consent: Self.denied, replacing: first)

            XCTAssertEqual(second.consent, Self.granted, "Keychain locked at first: \(isKeychainLocked)")
            XCTAssertEqual(stored.consent, Self.granted, "Keychain locked at first: \(isKeychainLocked)")
        }
    }

    /// An installation with a decision, a match and two waiting events. Then the device restarts, and iOS starts the app
    /// before the first unlock. `keychain.isLocked` stands for the files too.
    private func startBeforeTheFirstUnlock(
        consent: KyberwareConsent, gateEvents: Bool = true
    ) async throws -> (earlier: Kyberware, disk: KyberwareStorage, now: Kyberware) {
        let earlier = try start()
        earlier.setConsent(Self.granted)
        _ = try await earlier.resolve()
        earlier.track(.session())
        earlier.shutdown()
        keychain.isLocked.withLock { $0 = true }
        let disk = TestSupport.onALockedDevice(storage, isLocked: keychain.isLocked)
        return (earlier, disk, try start(consent: consent, on: disk, gateEvents: gateEvents))
    }

    func testBeforeTheFirstUnlockNothingIsPermittedAndNothingIsLost() async throws {
        let (earlier, disk, first) = try await startBeforeTheFirstUnlock(consent: Self.granted)

        XCTAssertFalse(first.consent.attribution, "the stored decision can be a refusal")
        first.track(.session())
        XCTAssertEqual(first.pendingEventCount, 0)
        first.track(Self.open)
        let stillLocked = try start(consent: Self.granted, on: disk, replacing: first)
        keychain.isLocked.withLock { $0 = false }
        let second = try start(consent: Self.denied, on: disk, replacing: stillLocked)

        XCTAssertEqual(second.consent, Self.granted)
        XCTAssertEqual(second.deferredLink?.matched, true)
        XCTAssertEqual(second.installId, earlier.installId)
        XCTAssertEqual(second.queue.events.map(\.type), [.firstOpen, .session, .linkOpen], "first_open is not sent two times")
        second.track(.session())
        XCTAssertEqual(stored.consent, Self.granted)
        XCTAssertEqual(stored.deferredLink?.matched, true)
        let done = await second.flush()
        XCTAssertTrue(done)
        XCTAssertEqual(try server.lastBody()["install_id"] as? String, earlier.installId)
    }

    func testAfterTheFirstUnlockTheStoredDecisionIsInForceAlsoWithoutASecondConfigure() async throws {
        let (earlier, _, kyberware) = try await startBeforeTheFirstUnlock(consent: Self.denied)
        let requests = server.requestCount
        keychain.isLocked.withLock { $0 = false }

        kyberware.track(.session())

        XCTAssertEqual(kyberware.consent, Self.granted)
        XCTAssertEqual(kyberware.deferredLink?.matched, true)
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.firstOpen, .session, .session])
        let done = await kyberware.flush()
        XCTAssertFalse(done)
        XCTAssertEqual(server.requestCount, requests, "the events must not go out with the temporary ID")
        kyberware.shutdown()
        let next = try start()
        XCTAssertEqual(next.installId, earlier.installId)
        XCTAssertEqual(next.pendingEventCount, 3)
    }

    func testAfterTheFirstUnlockTheConsentIsTheStoredOne() async throws {
        let (_, _, kyberware) = try await startBeforeTheFirstUnlock(consent: Self.denied)
        keychain.isLocked.withLock { $0 = false }

        XCTAssertEqual(kyberware.consent, Self.granted, "an app shows it in its settings")
    }

    func testWithoutAUsableKeychainTheEventsAreStillSent() async throws {
        keychain.isLocked.withLock { $0 = true }
        let kyberware = try start()
        kyberware.track(Self.open)

        let done = await kyberware.flush()

        XCTAssertTrue(done)
        XCTAssertEqual(server.requestCount, 1)
    }

    func testAfterTheFirstUnlockResolveGivesTheStoredMatch() async throws {
        let (_, _, kyberware) = try await startBeforeTheFirstUnlock(consent: Self.denied)
        keychain.isLocked.withLock { $0 = false }

        let link = try await kyberware.resolve()

        XCTAssertTrue(link.matched)
        XCTAssertEqual(server.requestCount, 1, "the one of the first start")
    }

    func testBeforeTheFirstUnlockTheFirstOpenIsNotSentAgainAlsoWithoutTheGate() async throws {
        let (_, _, kyberware) = try await startBeforeTheFirstUnlock(consent: Self.denied, gateEvents: false)

        XCTAssertEqual(kyberware.pendingEventCount, 0)
    }

    func testAWithdrawalAfterTheFirstUnlockDeletesTheStoredData() async throws {
        let (_, _, kyberware) = try await startBeforeTheFirstUnlock(consent: Self.denied)
        keychain.isLocked.withLock { $0 = false }

        kyberware.setConsent(Self.denied)

        XCTAssertEqual(stored.consent, Self.denied)
        XCTAssertNil(stored.deferredLink)
        XCTAssertTrue(stored.firstOpenTracked)
        XCTAssertEqual(waiting, "")
    }

    func testADecisionFromBeforeTheFirstUnlockIsNewerThanTheStoredOne() async throws {
        let (_, _, kyberware) = try await startBeforeTheFirstUnlock(consent: Self.denied)

        for event in [[], [Self.open]] {
            kyberware.setConsent(Self.granted)
            for e in [.session()] + event { kyberware.track(e) }
            kyberware.setConsent(Self.denied)
        }
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.linkOpen])
        kyberware.setConsent(Self.analyticsOnly)
        XCTAssertEqual(stored.consent, Self.granted, "nobody can write the files yet, and the SDK does not delete them")
        XCTAssertTrue(waiting.contains("session"))
        keychain.isLocked.withLock { $0 = false }

        XCTAssertEqual(kyberware.consent, Self.analyticsOnly)
        XCTAssertNil(kyberware.deferredLink)
        XCTAssertEqual(stored.consent, Self.analyticsOnly)
        XCTAssertNil(stored.deferredLink)
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.firstOpen, .session, .linkOpen])
    }

    func testAnAppThatGivesTheConsentOnlyWithTheConfigurationKeepsItsMatchAfterTheFirstUnlock() async throws {
        let earlier = try start(consent: Self.granted)
        _ = try await earlier.resolve()
        earlier.shutdown()
        keychain.isLocked.withLock { $0 = true }
        let disk = TestSupport.onALockedDevice(storage, isLocked: keychain.isLocked)
        let first = try start(consent: Self.denied, on: disk)
        keychain.isLocked.withLock { $0 = false }

        let second = try start(consent: Self.granted, on: disk, replacing: first)

        XCTAssertEqual(second.deferredLink?.matched, true)
        XCTAssertEqual(second.pendingEventCount, 1, "only the first_open of the first start")
    }

    func testASecondConfigureWithTheConsentAsksTheServerAgain() async throws {
        // This app configures the SDK again when it knows the decision.
        server.answer.withLock { $0 = Self.notFinalNoMatch }
        let first = try start(consent: Self.denied)
        _ = try await first.resolve()
        server.answer.withLock { $0 = TestSupport.matchedClaimCodeResponse }

        let second = try start(consent: Self.granted, replacing: first)
        first.shutdown()

        let link = try await second.resolve()
        XCTAssertTrue(link.matched)
    }

    func testADecisionReachesTheNewInstanceAlsoThroughTheOldOne() throws {
        let first = try start(consent: Self.denied)
        let second = try start(replacing: first)
        let third = try start(replacing: second)

        first.setConsent(Self.granted)

        XCTAssertEqual(third.consent, Self.granted)
        XCTAssertEqual(third.queue.events.map(\.type), [.firstOpen], "the only queue that runs has the event")
        third.track(.session())
        XCTAssertTrue(waiting.contains("session"))

        first.setConsent(Self.denied)

        XCTAssertEqual(stored.consent, Self.denied)
        XCTAssertEqual(third.pendingEventCount, 0)
        XCTAssertEqual(waiting, "", "the events are deleted when setConsent returns")
        third.track(.session())
        XCTAssertEqual(third.pendingEventCount, 0)
    }

    func testAnInstanceThatIsReplacedDoesNotKeepTheNewOneAlive() throws {
        let first = try start()
        weak var second: Kyberware?
        second = try start(replacing: first)
        XCTAssertNil(second)

        first.setConsent(Self.granted)

        XCTAssertEqual(first.consent, Self.granted)
    }

    func testAReplacedInstanceNeitherStoresNorSendsAnEvent() async throws {
        let first = try start(consent: Self.granted)
        let second = try start(consent: Self.granted, replacing: first)

        first.track(.session())
        _ = await first.flush()

        XCTAssertEqual(server.requestCount, 0, "the events belong to the new instance, and only this one sends them")
        XCTAssertEqual(second.queue.events.map(\.type), [.firstOpen])
        XCTAssertFalse(waiting.contains("session"))
    }

    func testTheFirstOpenStaysForLaterWhenNoQueueTakesIt() throws {
        // An instance of a different storage namespace replaced this one, so no queue of these files runs.
        let kyberware = try start()
        kyberware.shutdown()

        kyberware.setConsent(Self.granted)

        XCTAssertFalse(stored.firstOpenTracked)
        XCTAssertEqual(try start().queue.events.map(\.type), [.firstOpen])
    }

    // MARK: - deleteLocalData

    func testDeleteLocalDataStopsTheInstanceAndLeavesNothing() async throws {
        let kyberware = try start(consent: Self.granted)
        _ = try await kyberware.resolve()
        kyberware.track(.session())
        let installId = kyberware.installId

        Kyberware.deleteLocalData(of: kyberware, keychain: keychain, storage: storage, storageNamespace: "tests")
        kyberware.track(.session())
        kyberware.setConsent(Self.granted)

        let log = RecordedLog()
        kyberware.setConsent(Self.granted)
        log.stop()
        XCTAssertEqual(log.lines.current.filter { $0.contains("the decision is not recorded") }.count, 1)
        XCTAssertNil(try keychain.read(service: InstallIdStore.service, account: "tests"))
        XCTAssertFalse(FileManager.default.fileExists(atPath: storage.directory.path))
        XCTAssertNil(kyberware.deferredLink)
        let url = URL(string: "https://links.example.test/aB3xK9pQ")!
        let calls: [() async throws -> DeferredLink] = [
            { try await kyberware.resolve() },
            { try await kyberware.resolveLink(url) },
        ]
        for call in calls {
            do {
                _ = try await call()
                XCTFail("expected notConfigured")
            } catch let error as KyberwareError {
                XCTAssertEqual(error, .notConfigured)
            }
        }
        try FileManager.default.createDirectory(at: storage.directory, withIntermediateDirectories: true)
        XCTAssertNotEqual(try start().installId, installId)
    }

    func testDeleteLocalDataDuringAResolveGivesNoMatchAndStoresNothing() async throws {
        let kyberware = try start(consent: Self.granted)
        server.whileRunning.withLock { [keychain, storage] in
            $0 = { Kyberware.deleteLocalData(of: kyberware, keychain: keychain, storage: storage, storageNamespace: "tests") }
        }

        let link = try await kyberware.resolve()

        XCTAssertEqual(link, Self.noMatch)
        XCTAssertFalse(FileManager.default.fileExists(atPath: storage.directory.path))
    }

    func testDeleteLocalDataWhileEventsAreOnTheirWayLeavesTheNextInstallationAlone() async throws {
        let kyberware = try start(consent: Self.granted)
        let next = Locked<Kyberware?>(nil)
        server.whileRunning.withLock { [server, keychain, storage] in
            $0 = {
                Kyberware.deleteLocalData(of: kyberware, keychain: keychain, storage: storage, storageNamespace: "tests")
                try? FileManager.default.createDirectory(at: storage!.directory, withIntermediateDirectories: true)
                let instance = try? TestSupport.makeKyberware(transport: server, storage: storage, keychain: keychain)
                instance?.track(Self.open)
                next.withLock { $0 = instance }
            }
        }

        _ = await kyberware.flush()

        XCTAssertEqual(next.current?.pendingEventCount, 1)
        XCTAssertTrue(waiting.contains("link_open"), "the end of the old request deletes nothing of the new installation")
    }

    func testDeleteLocalDataThatEndedInTheMiddleIsCompletedByTheNextStart() throws {
        for isKeychainLocked in [false, true] {
            keychain.isLocked.withLock { $0 = false }
            let kyberware = try start(consent: Self.granted)
            kyberware.track(Self.open)
            kyberware.shutdown()
            // The marker is the first thing that goes, so this is what a deletion leaves when the process ends in it.
            storage.remove(StateStore.fileName)
            keychain.isLocked.withLock { $0 = isKeychainLocked }

            let next = try start()

            XCTAssertNotEqual(next.installId, kyberware.installId)
            XCTAssertEqual(next.pendingEventCount, 0, "an event of the old installation must not go out with a new ID")
            XCTAssertEqual(waiting, "")
            next.shutdown()
        }
    }

    func testDeleteLocalDataTouchesNothingOutsideTheFolderOfTheNamespace() {
        for name in ["", ".", "..", "../..", "a/b"] {
            XCTAssertFalse(KyberwareConfig.isStorageNamespace(name), name)
            var config = TestSupport.makeConfig()
            config.storageNamespace = name
            XCTAssertThrowsError(try config.validated(), name)
        }
        XCTAssertTrue(KyberwareConfig.isStorageNamespace("default"))
        XCTAssertTrue(KyberwareConfig.isStorageNamespace("eu-1.main_2"))
    }
}
