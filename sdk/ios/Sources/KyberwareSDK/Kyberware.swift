import Foundation

#if canImport(UIKit) && !os(watchOS)
import UIKit
#endif

/// The Kyberware SDK.
///
/// ```swift
/// try Kyberware.configure(KyberwareConfig(
///     endpoint: URL(string: "https://links.example.sk")!,
///     sdkKey: "kybsdk_…",
///     linkHosts: ["links.example.sk"]))
///
/// let link = try await Kyberware.shared.resolve()          // once per installation
/// Kyberware.shared.handle(url: url)                          // .onOpenURL → link_open
/// ```
///
/// What it does, and only this:
/// * **Resolve once.** The first call to ``resolve(claimCode:loginKey:)`` after an install
///   posts `POST /v1/resolve` with the installation id, `ios`, the app and OS versions and the
///   consent decision, if there is one; the answer is persisted and every later call returns it
///   without a request.
///   Without ``KyberwareConsent/attribution``, the answer is never a match, and the request has no
///   claim code, no login key and no device signals. Device signals also need
///   ``KyberwareDeferredStrategies/probabilistic``. A member that must not be sent is omitted from the
///   body, not sent empty.
/// * **Report direct opens.** ``handle(_:)`` and ``handle(url:)`` queue a `link_open` for every
///   Universal Link on one of ``KyberwareConfig/linkHosts``, because a direct open reaches no
///   server and is otherwise invisible.
/// * **Batch events.** ``track(_:)`` queues; the queue persists, batches at most 100 events per
///   request, retries with back-off, honours `Retry-After`, and flushes when the app enters the
///   foreground.
///
/// What it never does: read the pasteboard, touch `ASIdentifierManager` or App Tracking
/// Transparency, derive an identifier from the device, or put anything on a custom-scheme URL.
/// The only identifier it creates is a random UUID kept in the Keychain.
///
/// Thread-safety: every method is callable from any thread. The class is a `Sendable` final
/// class rather than an actor because ``handle(_:)`` and ``handle(url:)`` have to return
/// synchronously to UIKit's delegate callbacks; the small amount of mutable state lives behind
/// locks, exactly as in ``EventQueue``.
public final class Kyberware: Sendable {
    /// SDK version, reported in the `User-Agent` header.
    public static let version = "1.0.0-b1-dev"

    private struct Registry {
        /// The newest instance of all.
        var shared: Kyberware?
        /// The newest instance over the files of each storage namespace. An app with two namespaces can hold both.
        var newest: [String: Kyberware] = [:]
    }

    private static let registry = Locked(Registry())

    /// Held while an instance is created or its data is deleted, so the two never work on the same files at once.
    private static let lifecycle = Locked(())

    #if canImport(Security)
    private static let systemKeychain: KeychainStorage = SystemKeychain()
    #else
    private static let systemKeychain: KeychainStorage = InMemoryKeychain()
    #endif

    // MARK: - Configuration

    /// Configures the SDK. Call once, early — from `App.init` or
    /// `application(_:didFinishLaunchingWithOptions:)` — and before anything else.
    ///
    /// Calling it again replaces the previous instance: its queue is shut down (an in-flight
    /// request completes) and its foreground observers are removed. With the same
    /// ``KyberwareConfig/storageNamespace``, the new instance goes on with the installation id, the consent
    /// decision, the stored answer and the waiting events of the previous one. If your app still holds the previous
    /// one, a decision that it passes to ``setConsent(_:)`` there is in force in the new one too.
    ///
    /// iOS can start an app before the first unlock after a restart of the device, for example for a VoIP push. Nobody
    /// can read the Keychain and the stored decision then. Until the unlock, the SDK permits nothing that needs a
    /// consent. Call this function again after the unlock (`applicationProtectedDataDidBecomeAvailable(_:)`). Until then,
    /// ``resolve(claimCode:loginKey:)`` throws ``KyberwareError/installIdUnavailable``, and the events wait.
    ///
    /// - Throws: ``KyberwareError/invalidConfiguration(_:)`` naming the first unusable field.
    /// - Returns: The configured instance, also available as ``shared``.
    @discardableResult
    public static func configure(_ config: KyberwareConfig) throws -> Kyberware {
        // Validate before creating anything on disk; `init` validates again, cheaply.
        let validated = try config.validated()
        return try lifecycle.withLock { _ in
            let previous = registry.current.newest[validated.storageNamespace]
            let instance = try Kyberware(
                config: validated,
                transport: URLSessionTransport(timeout: validated.requestTimeout),
                keychain: systemKeychain,
                storage: KyberwareStorage.standard(namespace: validated.storageNamespace),
                clock: KyberwareSystemClock(),
                random: KyberwareSystemRandomSource(),
                signals: { await MainActor.run { DeviceSignalsCollector.collect() } },
                replacing: previous)
            install(instance)
            return instance
        }
    }

    /// Makes `instance` the shared one, retiring the previous one.
    static func install(_ instance: Kyberware) {
        let previous: Kyberware? = registry.withLock { registry in
            defer {
                registry.shared = instance
                registry.newest[instance.config.storageNamespace] = instance
            }
            return registry.shared
        }
        previous?.shutdown()
        KyberwareLog.info("KyberwareSDK \(version) configured (\(instance.config.deferredStrategies.names.joined(separator: ",")))")
    }

    /// The instance created by ``configure(_:)``.
    /// - Throws: ``KyberwareError/notConfigured`` before ``configure(_:)`` has been called.
    public static var shared: Kyberware {
        get throws {
            guard let instance = registry.current.shared else { throw KyberwareError.notConfigured }
            return instance
        }
    }

    /// `true` once ``configure(_:)`` has succeeded.
    public static var isConfigured: Bool {
        registry.current.shared != nil
    }

    /// Stops the SDK and deletes everything that it keeps on this device: the installation id in the Keychain,
    /// the consent decision, the answer of ``resolve(claimCode:loginKey:)``, and the events that are not sent yet.
    ///
    /// Call it when the user withdraws a consent that your app needs for the installation id. It also works when
    /// ``configure(_:)`` was not called in this process. It deletes nothing on the server: if your backend erases the
    /// data of the installation there, read ``installId`` first. After it, ``isConfigured`` is `false`, and
    /// ``configure(_:)`` starts the SDK again as a new installation. A ``resolve(claimCode:loginKey:)`` that runs in
    /// the meantime answers without a match.
    ///
    /// - Parameter storageNamespace: The ``KyberwareConfig/storageNamespace`` of the data.
    public static func deleteLocalData(storageNamespace: String = "default") {
        guard KyberwareConfig.isStorageNamespace(storageNamespace) else {
            KyberwareLog.error("deleteLocalData: this is not the name of a storage namespace")
            return
        }
        lifecycle.withLock { _ in
            let current: Kyberware? = registry.withLock { registry in
                let current = registry.newest.removeValue(forKey: storageNamespace)
                if registry.shared === current { registry.shared = nil }
                return current
            }
            deleteLocalData(
                of: current,
                keychain: systemKeychain,
                storage: KyberwareStorage.location(namespace: storageNamespace),
                storageNamespace: storageNamespace)
        }
    }

    /// The deletion itself, over explicit dependencies.
    static func deleteLocalData(
        of instance: Kyberware?,
        keychain: KeychainStorage,
        storage: KyberwareStorage?,
        storageNamespace: String
    ) {
        instance?.close()
        if let storage, !storage.removeAll() {
            KyberwareLog.error("deleteLocalData: some files of the SDK could not be deleted")
        }
        do {
            try keychain.delete(service: InstallIdStore.service, account: storageNamespace)
        } catch {
            let status = (error as? KeychainError)?.status ?? -1
            KyberwareLog.error("deleteLocalData: the install id could not be deleted from the Keychain (\(status))")
        }
    }

    // MARK: - State

    /// The validated configuration.
    public let config: KyberwareConfig

    let api: KyberwareAPI
    let stateStore: StateStore
    let queue: EventQueue
    let links: UniversalLinkHandler
    let clock: KyberwareClock
    private let installIdLoaded: InstallIdStore.Loaded
    private let consentState: Locked<ConsentState>
    private let collectSignals: @Sendable () async -> DeviceSignalsBody
    private let resolves = ResolveSerializer()
    private let observers = Locked<[any NSObjectProtocol]>([])
    /// The newest instance over the same files. The ones that it replaced share this box.
    private let newest: Locked<WeakInstance>

    /// Creates an instance over explicit dependencies. ``configure(_:)`` supplies the
    /// production ones; tests supply fakes.
    ///
    /// - Parameters:
    ///   - signals: Collects the device signals of a resolve that may have them.
    ///   - previous: The instance over the same files that this one replaces. They share the state in memory: a request
    ///     of the previous one can still be running, and a second copy of the state could write an old consent decision
    ///     over a new one.
    init(
        config: KyberwareConfig,
        transport: KyberwareTransport,
        keychain: KeychainStorage,
        storage: KyberwareStorage?,
        clock: KyberwareClock,
        random: KyberwareRandomSource,
        signals: @escaping @Sendable () async -> DeviceSignalsBody,
        replacing previous: Kyberware? = nil
    ) throws {
        let validated = try config.validated()
        KyberwareLog.level = validated.logLevel
        self.config = validated
        self.clock = clock
        self.collectSignals = signals

        let stateStore = previous?.stateStore ?? StateStore(storage: storage)
        self.stateStore = stateStore
        let loaded: InstallIdStore.Loaded
        if let previous, previous.installIdLoaded.persisted {
            loaded = previous.installIdLoaded
        } else {
            loaded = InstallIdStore(keychain: keychain, marker: stateStore, account: validated.storageNamespace).load()
        }
        // An installation without the marker has no events yet. A file can be left when the process ended in the middle
        // of a deletion.
        if previous == nil, !stateStore.exists() { storage?.remove(EventQueue.fileName) }
        self.installIdLoaded = loaded

        let api = KyberwareAPI(
            endpoint: validated.endpoint,
            sdkKey: validated.sdkKey,
            transport: transport,
            timeout: validated.requestTimeout,
            clock: clock)
        self.api = api
        self.newest = previous?.newest ?? Locked(WeakInstance())
        // While nobody can read the stored decision, it can be a refusal, so nothing is permitted.
        let consentState = previous?.consentState
            ?? Locked(ConsentState(consent: stateStore.isReadable ? validated.consent : .denied()))
        // An earlier start can have had a different decision, when the app passes it with the configuration and never calls
        // `setConsent`. This is the lock order of `setConsent`, which can run for the previous instance at the same time.
        stateStore.begin { stored in
            consentState.withLock { state in
                state.consent = stored.consent ?? validated.consent
                state.isRecorded = stored.consent != nil
                return state.consent.attribution
            }
        }
        self.consentState = consentState

        // The queue holds events only; the identity is attached here, at send time.
        let installId = loaded.id
        let platform = KyberwarePlatform.wireName
        let appVersion = validated.appVersion
        let isGated = validated.gateEventsOnAnalyticsConsent
        let queue = EventQueue(
            storage: storage,
            // Two queues that write the same file would lose events. This one goes on with the file.
            waiting: previous?.queue.handOver() ?? [],
            // Before the first unlock, the installation id is a temporary one. The events belong to the lasting one.
            isPaused: !loaded.persisted && !stateStore.isReadable,
            // `link_open` is never gated (see `KyberwareConfig.gateEventsOnAnalyticsConsent`).
            permits: { event in !isGated || !event.type.isBehavioural || consentState.current.consent.analytics },
            sender: { events in
                _ = try await api.sendEvents(
                    EventBatchBody(installId: installId, platform: platform, appVersion: appVersion, events: events))
            },
            clock: clock,
            random: random,
            options: EventQueueOptions(
                maxSize: validated.maxQueuedEvents,
                flushDelay: validated.flushDelay,
                maxAge: validated.maxEventAge))
        self.queue = queue

        self.links = UniversalLinkHandler(linkHosts: validated.linkHosts) { event in
            queue.enqueue(event)
        }

        newest.withLock { $0.instance = self }
        // A decision that the previous instance got until now did not reach this queue.
        if previous != nil { queue.applyConsent() }
        emitFirstOpenIfNeeded()
        startForegroundFlushing()
    }

    /// The installation identifier: a random UUID v4 created on first launch and kept in the
    /// Keychain. Survives app updates, not reinstalls. Never derived from the device. It does not depend on the
    /// consent, and a withdrawal does not change it.
    public var installId: String {
        installIdLoaded.id
    }

    /// The consent currently in force.
    public var consent: KyberwareConsent {
        currentConsent.consent
    }

    /// The consent in force. The stored decision can be readable only since the last call, see ``StateStore``.
    private var currentConsent: ConsentState {
        _ = stateStore.isReadable
        return consentState.current
    }

    /// The persisted answer of the once-per-installation resolve, or `nil` before it happened. Also `nil` when the user
    /// gave the attribution consent after it, or withdrew this consent and the answer was a match, and after
    /// ``deleteLocalData(storageNamespace:)``.
    public var deferredLink: DeferredLink? {
        stateStore.deferredLink
    }

    /// `true` once a resolve result has been obtained and persisted for this installation.
    public var isResolved: Bool {
        stateStore.deferredLink != nil
    }

    // MARK: - Resolve

    /// Recovers the context of the click that led to this installation.
    ///
    /// * The first call posts `POST /v1/resolve` and persists the answer; later calls return
    ///   the persisted answer without a request, for the life of the installation. There are two
    ///   exceptions: a non-final answer (`expires_in > 0`) may be requested again after it
    ///   has expired, and the next call asks again after the user gave the attribution consent.
    /// * A match comes back on every later call, so route on it only when ``deferredLink`` was not
    ///   already a match before the call. After the user withdraws the attribution consent and agrees
    ///   again, the same match comes back while ``deferredLink`` is `nil`. If your app must not act
    ///   two times on one match, keep a note of your own.
    /// * A `claimCode` or `loginKey` is a deterministic supplement (S3, S2): it is sent even
    ///   after the first resolve, unless the persisted answer is already deterministic. The code
    ///   is normalised with ``KyberwareClaimCode/normalize(_:)`` and checked locally first.
    /// * Without ``KyberwareConsent/attribution``, the answer has no match and is not final, and a claim code or a
    ///   login key is not sent. The answer is the same when this consent changes while the request runs: call this
    ///   again after the user agrees.
    /// * Concurrent calls are serialised; nothing is ever sent twice for the same reason.
    /// * Device signals are attached only under ``KyberwareDeferredStrategies/probabilistic`` **and**
    ///   ``KyberwareConsent/allowsDeviceSignals``; otherwise `signals` is absent from the body.
    ///
    /// Read ``DeferredLink/isDeterministic`` before doing anything irreversible with the result.
    ///
    /// - Parameters:
    ///   - claimCode: The text the user typed from the interstitial page, if any.
    ///   - loginKey: The login key from your server, if the user signed in. See ``reconcileLogin(loginKey:)``.
    /// - Throws: ``KyberwareError/strategyDisabled(_:)``, ``KyberwareError/claimCodeMalformed``,
    ///   ``KyberwareError/claimCodeRejected(reason:canReissue:)``, ``KyberwareError/installIdUnavailable``,
    ///   ``KyberwareError/notConfigured`` after ``deleteLocalData(storageNamespace:)``,
    ///   and the transport and HTTP failures of ``KyberwareError``.
    public func resolve(claimCode: String? = nil, loginKey: String? = nil) async throws -> DeferredLink {
        let code: String? = try claimCode.map { raw in
            guard config.deferredStrategies.contains(.claimCode) else {
                throw KyberwareError.strategyDisabled(.claimCode)
            }
            let normalized = KyberwareClaimCode.normalize(raw)
            guard KyberwareClaimCode.isWellFormed(normalized) else { throw KyberwareError.claimCodeMalformed }
            return normalized
        }
        let key: String? = try loginKey.flatMap { raw in
            let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { return nil }
            guard config.deferredStrategies.contains(.login) else {
                throw KyberwareError.strategyDisabled(.login)
            }
            return trimmed
        }
        return try await resolves.run { [self] in
            try await performResolve(claimCode: code, loginKey: key)
        }
    }

    /// Submits the claim code the user typed (S3). Equivalent to
    /// ``resolve(claimCode:loginKey:)`` with `claimCode` only. The SDK sends the code only
    /// under ``KyberwareConsent/attribution``; without it the answer is unmatched and the code unspent.
    public func submitClaimCode(_ code: String) async throws -> DeferredLink {
        try await resolve(claimCode: code)
    }

    /// Reconciles this installation with the click that carried the same account key (S2).
    /// Equivalent to ``resolve(claimCode:loginKey:)`` with `loginKey` only.
    ///
    /// The login key is a secret of the account. Only your server makes it, as an HMAC with a secret key that is
    /// in no app and on no page, and gives it only to the person who is signed in. A plain hash of an e-mail
    /// address or of a user number is not sufficient, because each person can calculate it. This person can then
    /// connect an installation of the account with a different link. The control plane cannot check this.
    public func reconcileLogin(loginKey: String) async throws -> DeferredLink {
        try await resolve(loginKey: loginKey)
    }

    private func performResolve(claimCode: String?, loginKey: String?) async throws -> DeferredLink {
        let start = currentConsent
        guard !start.isClosed else { throw KyberwareError.notConfigured }
        // Without attribution consent, a claim code or a login key is no evidence, and it is not sent.
        let isPermitted = start.consent.attribution
        if !isPermitted, claimCode != nil || loginKey != nil {
            KyberwareLog.warning("resolve: no attribution consent, so the claim code or the login key is not sent")
        }
        let claimCode = isPermitted ? claimCode : nil
        let loginKey = isPermitted ? loginKey : nil

        let supplemental = claimCode != nil || loginKey != nil
        let persisted = stateStore.current
        if let existing = persisted.deferredLink {
            if supplemental {
                if existing.isDeterministic {
                    KyberwareLog.debug("resolve: already deterministic, nothing to add")
                    return existing
                }
            } else if existing.isFinal || !Self.hasExpired(existing, resolvedAt: persisted.resolvedAt, now: clock.now) {
                return Self.permitted(existing, by: start.consent)
            }
        }

        guard installIdLoaded.persisted else { throw KyberwareError.installIdUnavailable }

        var signals: DeviceSignalsBody?
        if Self.shouldAttachSignals(strategies: config.deferredStrategies, consent: start.consent) {
            signals = await collectSignals()
        }
        guard consentState.current.attributionChanges == start.attributionChanges else { return .withoutConsent }

        let body = Self.makeResolveBody(
            installId: installIdLoaded.id,
            appVersion: config.appVersion,
            osVersion: KyberwarePlatform.osVersion(),
            claimCode: claimCode,
            loginKey: loginKey,
            signals: signals,
            consent: start.decision)

        let link = keep(try await api.resolve(body), start: start)
        KyberwareLog.info("resolved: matched=\(link.matched) match_type=\(link.matchType.rawValue) confidence=\(link.confidence)")
        return link
    }

    /// What the app gets for an answer. Without attribution consent it is always the same: no match, because the engine
    /// can still have one from before a withdrawal, and not final, because the user can agree later.
    private static func permitted(_ answer: DeferredLink, by consent: KyberwareConsent) -> DeferredLink {
        consent.attribution ? answer : .withoutConsent
    }

    /// Stores the answer and returns what the app gets. When the consent changed while the request ran, nothing is
    /// stored, so the next resolve asks again under the consent that is then in force.
    private func keep(_ answer: DeferredLink, start: ConsentState) -> DeferredLink {
        let link = Self.permitted(answer, by: start.consent)
        let now = clock.now
        var isCurrent = false
        stateStore.update { s in
            isCurrent = consentState.current.attributionChanges == start.attributionChanges
            guard isCurrent else { return }
            // An answer without a match is stored as it came: when the engine says that it is final, no later start
            // asks again.
            s.deferredLink = answer.matched ? link : answer
            s.resolvedAt = now
            s.hadConsent = start.consent.attribution
        }
        return isCurrent ? link : .withoutConsent
    }

    /// `true` when the probabilistic strategy is enabled **and** consent allows device signals.
    /// Both are required; neither alone turns collection on.
    static func shouldAttachSignals(strategies: KyberwareDeferredStrategies, consent: KyberwareConsent) -> Bool {
        strategies.contains(.probabilistic) && consent.allowsDeviceSignals
    }

    /// `true` when a non-final result has outlived its `expires_in`.
    static func hasExpired(_ link: DeferredLink, resolvedAt: Date?, now: Date) -> Bool {
        guard !link.isFinal else { return false }
        guard let resolvedAt else { return true }
        return resolvedAt.addingTimeInterval(TimeInterval(link.expiresIn)) <= now
    }

    /// Assembles the `ResolveRequestDto` body. `platform` is always this build's wire name;
    /// `referrer` is never set on Apple platforms, and `consent` is absent when it is `nil`.
    static func makeResolveBody(
        installId: String,
        appVersion: String?,
        osVersion: String?,
        claimCode: String?,
        loginKey: String?,
        signals: DeviceSignalsBody?,
        consent: KyberwareConsent?
    ) -> ResolveRequestBody {
        ResolveRequestBody(
            installId: installId,
            platform: KyberwarePlatform.wireName,
            appVersion: appVersion,
            osVersion: osVersion,
            referrer: nil,
            claimCode: claimCode,
            loginKey: loginKey,
            signals: signals,
            consent: consent.map { ConsentBody($0) })
    }

    // MARK: - Events

    /// Queues an event for `POST /v1/events`.
    ///
    /// Behavioural events (`first_open`, `session`, `conversion`, `custom`) are dropped unless
    /// ``KyberwareConsent/analytics`` is granted, while ``KyberwareConfig/gateEventsOnAnalyticsConsent`` is
    /// on. `link_open` is never gated. Keep `properties` free of personal data.
    public func track(_ event: KyberwareEvent) {
        // The queue asks for the consent in force.
        _ = currentConsent
        if !queue.enqueue(event) {
            KyberwareLog.debug("dropping \(event.type.rawValue) event: analytics consent not granted, or the instance is replaced")
        }
    }

    /// Sends the queued events now. Returns `true` when the queue is empty afterwards.
    @discardableResult
    public func flush() async -> Bool {
        await queue.flush()
    }

    /// Number of events waiting to be sent.
    public var pendingEventCount: Int {
        queue.count
    }

    /// Queues `first_open` once per installation. Called at start-up and whenever consent
    /// changes, so an installation whose user granted analytics consent after the first launch
    /// still reports it — once.
    private func emitFirstOpenIfNeeded() {
        // While nobody can read the file, the event can have been sent already.
        guard stateStore.isReadable, !stateStore.current.firstOpenTracked else { return }
        if config.gateEventsOnAnalyticsConsent, !consent.analytics { return }
        var isFirst = false
        stateStore.update { s in
            isFirst = !s.firstOpenTracked
            s.firstOpenTracked = true
        }
        // The queue refuses the event when the user withdrew the consent a moment ago, or when the instance is replaced.
        // It is then for a later chance.
        if isFirst, !queue.enqueue(KyberwareEvent(type: .firstOpen)) {
            stateStore.update { $0.firstOpenTracked = false }
        }
    }

    // MARK: - Links

    /// Handles a Universal Link continuation from `application(_:continue:restorationHandler:)`
    /// or `scene(_:continue:)`: reports `link_open` as ``handle(url:)`` does, and returns the URL to route.
    ///
    /// - Returns: The web page URL, or `nil` when the activity is not a
    ///   `NSUserActivityTypeBrowsingWeb` continuation (return `false` to UIKit in that case).
    @discardableResult
    public func handle(_ activity: NSUserActivity) -> URL? {
        links.handle(activity)
    }

    /// Handles a URL from SwiftUI's `.onOpenURL`, `scene(_:openURLContexts:)` or
    /// `application(_:open:options:)`: reports `link_open` when it is an `https` URL on one of
    /// ``KyberwareConfig/linkHosts``, and returns the URL to route. A custom-scheme URL is returned
    /// unreported and is never logged in full.
    ///
    /// - Returns: The URL to route; `nil` only for a URL without a scheme.
    @discardableResult
    public func handle(url: URL) -> URL? {
        links.handle(url: url)
    }

    /// Resolves the screen a short link the app was opened with should lead to.
    ///
    /// A verified Universal Link opens the app with the short URL itself — for example
    /// `https://go.example.com/AbC12345` — which does not say which screen to show. This asks the
    /// engine: the answer has `match_type` `direct_open`, confidence 1.0, and the link's
    /// ``DeferredLink/deeplinkPath`` after the link's routing rules were applied for this platform.
    /// Call it after ``handle(url:)`` or ``handle(_:)``, which report the open; this call records
    /// nothing by itself, so an open is never counted twice.
    ///
    /// - Returns: ``DeferredLink/unmatched`` for a URL that is not on ``KyberwareConfig/linkHosts`` or
    ///   does not name a link of this application's tenant.
    /// - Throws: ``KyberwareError/notConfigured`` after ``deleteLocalData(storageNamespace:)``, and the transport and
    ///   HTTP failures of ``KyberwareError``.
    public func resolveLink(_ url: URL) async throws -> DeferredLink {
        guard !consentState.current.isClosed else { throw KyberwareError.notConfigured }
        guard KyberwareLinkPolicy.isReportable(url, hosts: links.linkHosts),
              let reported = KyberwareUniversalLink.reportable(url)
        else {
            return .unmatched
        }
        let body = ResolveLinkRequestBody(
            url: reported,
            installId: installIdLoaded.persisted ? installIdLoaded.id : nil,
            platform: KyberwarePlatform.wireName,
            appVersion: config.appVersion)
        return try await api.resolveLink(body)
    }

    /// Handles the user activities of a cold start (`UIScene.ConnectionOptions.userActivities`).
    /// - Returns: The URL of the first Universal Link continuation among them, or `nil`.
    @discardableResult
    public func handle(userActivities: Set<NSUserActivity>) -> URL? {
        links.handle(userActivities: userActivities)
    }

    #if canImport(UIKit) && !os(watchOS)
    /// Handles the URL contexts of `scene(_:openURLContexts:)` or of a cold start.
    /// - Returns: The URLs to route.
    @MainActor
    @discardableResult
    public func handle(urlContexts: Set<UIOpenURLContext>) -> [URL] {
        links.handle(urlContexts: urlContexts)
    }
    #endif

    // MARK: - Consent

    /// Records the user's decision. It is persisted, sent with the next resolve, and in force when this call returns.
    ///
    /// * Without ``KyberwareConsent/attribution``, the SDK deletes a stored match.
    ///   ``resolve(claimCode:loginKey:)`` then answers without a match. After the user agrees again, the next call asks
    ///   the engine, which can still have the match.
    /// * Without ``KyberwareConsent/analytics``, the SDK deletes the behavioural events that are not sent yet.
    ///
    /// Nothing is deleted on the server.
    ///
    /// After ``deleteLocalData(storageNamespace:)``, this instance is stopped. It does not record a decision anymore, and
    /// the log has an error. Give the decision to the instance of the next ``configure(_:)``.
    public func setConsent(_ consent: KyberwareConsent) {
        guard !consentState.current.isClosed else {
            KyberwareLog.error("setConsent: the decision is not recorded, because deleteLocalData stopped this instance")
            return
        }
        var isWithdrawal = false
        // The lock of the stored state is the outer one here and in `keep`, so the stored answer always agrees with the
        // consent. The decision and what it deletes are one write, so a process that ends in the middle leaves the old
        // state or the new one.
        let isStored = stateStore.update { s in
            let previous = consentState.withLock { state -> KyberwareConsent in
                defer {
                    state.consent = consent
                    state.isRecorded = true
                }
                return state.consent
            }
            s.consent = consent
            s.applyConsent(attribution: consent.attribution)
            isWithdrawal = previous.attribution && !consent.attribution || previous.analytics && !consent.analytics
        }
        // The file still has the old decision and the data that it permitted, and the next start would use both. No
        // decision is better than the old one. Before the first unlock, the file waits for the decision in memory.
        if isWithdrawal, !isStored, stateStore.isReadable, !stateStore.replaceFile() {
            KyberwareLog.error("the consent decision could not be stored; the next start uses KyberwareConfig.consent")
        }
        // The events wait in the queue of the newest instance.
        let running = newest.current.instance ?? self
        running.queue.applyConsent()
        KyberwareLog.info("consent recorded: analytics=\(consent.analytics) attribution=\(consent.attribution)")
        running.emitFirstOpenIfNeeded()
    }

    /// The name of ``setConsent(_:)`` before 1.0.0-b1.
    @available(*, deprecated, renamed: "setConsent(_:)")
    public func updateConsent(_ consent: KyberwareConsent) {
        setConsent(consent)
    }

    // MARK: - Lifecycle

    /// Stops the queue and removes the foreground observers. Used when the instance is replaced.
    func shutdown() {
        let tokens = observers.withLock { current -> [any NSObjectProtocol] in
            defer { current = [] }
            return current
        }
        for token in tokens {
            NotificationCenter.default.removeObserver(token)
        }
        queue.shutdown()
    }

    /// Ends the instance before its data is deleted: from now on it stores, reports and sends nothing. A running
    /// resolve gives no match.
    func close() {
        consentState.withLock { $0.close() }
        shutdown()
        queue.discard()
        stateStore.close()
    }

    /// Notifications after which the queue is flushed. Spelled as raw names on purpose: the
    /// typed constants (`UIApplication.willEnterForegroundNotification`) are static members of
    /// main-actor classes and cannot be read from this non-isolated context in every SDK, while
    /// the underlying names are part of the platform ABI and identical. Both the application-
    /// and the scene-level notification are observed; the queue coalesces duplicate flushes.
    static let foregroundNotificationNames: [Notification.Name] = {
        #if canImport(UIKit) && !os(watchOS)
        return [
            Notification.Name("UIApplicationWillEnterForegroundNotification"),
            Notification.Name("UISceneWillEnterForegroundNotification"),
        ]
        #elseif canImport(AppKit)
        return [Notification.Name("NSApplicationWillBecomeActiveNotification")]
        #else
        return []
        #endif
    }()

    private func startForegroundFlushing() {
        guard config.flushOnForeground else { return }
        let tokens = Self.foregroundNotificationNames.map { name in
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: nil) { [weak self] _ in
                self?.queue.requestFlush()
            }
        }
        observers.withLock { $0 = tokens }
    }
}

/// An instance that somebody else keeps alive.
private struct WeakInstance {
    weak var instance: Kyberware?
}

/// The consent in force, and what a running resolve needs to see that it is outdated.
struct ConsentState: Sendable {
    var consent: KyberwareConsent {
        didSet {
            if oldValue.attribution != consent.attribution { attributionChanges += 1 }
        }
    }

    /// `true` when ``consent`` comes from `setConsent`, also from an earlier start.
    var isRecorded = false

    /// The decision that the server gets, or `nil` when nobody made one: a default `{false, false}` would be
    /// indistinguishable from an explicit refusal, so it is not sent at all. A consent in the configuration is a
    /// decision, because an app sets one there only when the user gave it.
    var decision: KyberwareConsent? {
        isRecorded || consent.analytics || consent.attribution ? consent : nil
    }

    /// Grows when the attribution consent is given or withdrawn, and at the end of the instance.
    private(set) var attributionChanges = 0

    /// `true` after ``Kyberware/deleteLocalData(storageNamespace:)``.
    private(set) var isClosed = false

    init(consent: KyberwareConsent) {
        self.consent = consent
    }

    /// Ends the instance. A resolve that runs is outdated then.
    mutating func close() {
        isClosed = true
        attributionChanges += 1
    }
}

/// Serialises resolve calls: a call made while another is in flight waits for it, then runs —
/// so a claim code typed while the first-launch resolve is still on the wire is neither lost
/// nor sent in parallel with it.
actor ResolveSerializer {
    private var tail: Task<Void, Never>?

    /// Runs `body` after every previously submitted body has finished.
    func run<T: Sendable>(_ body: @escaping @Sendable () async throws -> T) async throws -> T {
        let previous = tail
        let task = Task<T, Error> {
            if let previous {
                await previous.value
            }
            return try await body()
        }
        tail = Task<Void, Never> { _ = try? await task.value }
        return try await task.value
    }
}

#if !canImport(Security)
/// Process-lifetime stand-in for the Keychain on platforms without the Security framework.
struct InMemoryKeychain: KeychainStorage {
    private static let items = Locked<[String: String]>([:])

    func read(service: String, account: String) throws -> String? {
        Self.items.current[service + "/" + account]
    }

    func write(_ value: String, service: String, account: String) throws {
        Self.items.withLock { $0[service + "/" + account] = value }
    }

    func delete(service: String, account: String) throws {
        Self.items.withLock { $0[service + "/" + account] = nil }
    }
}
#endif
