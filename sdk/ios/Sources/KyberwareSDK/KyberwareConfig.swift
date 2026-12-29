import Foundation

/// What the SDK offers to the engine for a deferred deep link.
///
/// Every strategy is executed by the engine, and only the administrator of Kyberware switches one on or off.
/// `claimCode` and `login` are deterministic and cost nothing until the host app calls
/// ``Kyberware/submitClaimCode(_:)`` or ``Kyberware/reconcileLogin(loginKey:)``. `probabilistic` is the one
/// that matters for privacy: while it is absent — the default — the SDK never collects device
/// signals, whatever the consent state says.
public struct KyberwareDeferredStrategies: OptionSet, Sendable, Hashable {
    /// The underlying bit set.
    public let rawValue: UInt8

    /// Creates a strategy set from its raw bits.
    public init(rawValue: UInt8) {
        self.rawValue = rawValue
    }

    /// S3 — the user types the six-character code shown on the interstitial page.
    /// Deterministic, confidence 1.00.
    public static let claimCode = KyberwareDeferredStrategies(rawValue: 1 << 0)

    /// S2 — an opaque account key reported after sign-in is reconciled with the click that
    /// carried the same key. Deterministic, confidence 1.00.
    public static let login = KyberwareDeferredStrategies(rawValue: 1 << 1)

    /// S4 — the SDK also sends coarse device signals for the statistical match of the engine. Off by
    /// default, and additionally gated on ``KyberwareConsent/attribution`` at call time. Never deterministic.
    /// Only the administrator of Kyberware switches the match itself on or off: without this option, the
    /// engine can still compare the network and the version of iOS.
    public static let probabilistic = KyberwareDeferredStrategies(rawValue: 1 << 2)

    /// The default: the SDK sends no device signals.
    public static let deterministic: KyberwareDeferredStrategies = [.claimCode, .login]

    /// Wire names of the contained strategies, for diagnostics.
    var names: [String] {
        var out: [String] = []
        if contains(.claimCode) { out.append(KyberwareMatchType.claimCode.rawValue) }
        if contains(.login) { out.append(KyberwareMatchType.login.rawValue) }
        if contains(.probabilistic) { out.append(KyberwareMatchType.probabilistic.rawValue) }
        return out
    }
}

/// Static configuration of the SDK, passed once to ``Kyberware/configure(_:)``.
///
/// Everything here is a value; the SDK copies it and never reads it again, so mutating a
/// configuration after `configure` has no effect.
public struct KyberwareConfig: Sendable {
    /// Base URL of the engine's SDK plane — the `kyberware-control` host, for example
    /// `https://links.example.sk`. `/v1/resolve` and `/v1/events` are appended to it.
    /// Must be `https`; plain `http` is accepted only for `localhost` during development.
    public var endpoint: URL

    /// The publishable SDK key, sent as `Authorization: Bearer <sdkKey>`.
    ///
    /// It ships inside the application binary and is therefore an identifier, not a secret:
    /// it binds calls to one tenant and one application and can be revoked. The engine's
    /// per-installation rate limits are what protect the data.
    public var sdkKey: String

    /// Hosts of the short links this app handles, spelled as in the app's
    /// `applinks:` associated-domains entitlement (for example `["links.example.sk"]`).
    ///
    /// This is the allowlist behind ``Kyberware/handle(url:)``: only an `https` URL on one of these
    /// hosts is treated as a Kyberware link and reported as `link_open`. The SDK sends these reports
    /// without a consent, because they measure your own short links. So do not add other hosts, for
    /// example the one of your website.
    /// A pattern starting with `*.` matches one level of subdomain. With an empty list the SDK
    /// reports nothing and logs a warning, because it would otherwise have to send URLs of
    /// arbitrary hosts to the engine.
    public var linkHosts: [String]

    /// Consent to start with. Defaults to ``KyberwareConsent/denied(at:)``; a later
    /// ``Kyberware/setConsent(_:)`` replaces it. The SDK does not send a refusal from here to the server, because it
    /// cannot tell it from the default. Give the refusal of a user to ``Kyberware/setConsent(_:)``.
    public var consent: KyberwareConsent

    /// What the SDK offers to the engine. With the default, ``KyberwareDeferredStrategies/deterministic``, it
    /// sends no device signals. An answer can still have the type ``KyberwareMatchType/probabilistic``, because
    /// only the administrator of Kyberware switches this method on or off.
    public var deferredStrategies: KyberwareDeferredStrategies

    /// Per-request timeout in seconds. Default 10.
    public var requestTimeout: TimeInterval

    /// Host application version reported as `app_version`. Defaults to
    /// `CFBundleShortVersionString` of the main bundle.
    public var appVersion: String?

    /// Upper bound of the offline event queue. The oldest events are dropped beyond it.
    /// Default 200.
    public var maxQueuedEvents: Int

    /// Debounce, in seconds, between an event being queued and the automatic flush. Batching
    /// keeps the SDK inside the engine's budget of 60 events per minute per installation.
    /// Default 3.
    public var flushDelay: TimeInterval

    /// Events older than this, in seconds, are discarded instead of sent: the engine refuses
    /// timestamps more than 30 days in the past (`RecordEvents.PastTolerance`). Default 30 days.
    public var maxEventAge: TimeInterval

    /// When `true` (the default), behavioural events — `first_open`, `session`, `conversion`,
    /// `custom` — are dropped at ``Kyberware/track(_:)`` time unless ``KyberwareConsent/analytics`` is
    /// granted. `link_open` is never gated: it is a first-party observation of a URL the
    /// operating system handed to the app. The engine records it, unless the consent mode of the
    /// tenant or of the domain of the link is `off`.
    public var gateEventsOnAnalyticsConsent: Bool

    /// Flush the queue whenever the application becomes active. Default `true`.
    public var flushOnForeground: Bool

    /// Namespace of the on-device state (Keychain account and storage directory), so two
    /// engines in one app do not share an installation identifier. Default `default`.
    /// If an app extension uses the SDK too, and shares a Keychain group with the app, give the extension a namespace of
    /// its own. With the same one, each of them replaces the installation identifier of the other.
    public var storageNamespace: String

    /// Verbosity of ``KyberwareLog``. Default ``KyberwareLogLevel/warning``.
    public var logLevel: KyberwareLogLevel

    /// Creates a configuration.
    /// - Parameters:
    ///   - endpoint: See ``endpoint``.
    ///   - sdkKey: See ``sdkKey``.
    ///   - linkHosts: See ``linkHosts``.
    ///   - consent: See ``consent``.
    ///   - deferredStrategies: See ``deferredStrategies``.
    ///   - requestTimeout: See ``requestTimeout``.
    ///   - appVersion: See ``appVersion``.
    ///   - maxQueuedEvents: See ``maxQueuedEvents``.
    ///   - flushDelay: See ``flushDelay``.
    ///   - maxEventAge: See ``maxEventAge``.
    ///   - gateEventsOnAnalyticsConsent: See ``gateEventsOnAnalyticsConsent``.
    ///   - flushOnForeground: See ``flushOnForeground``.
    ///   - storageNamespace: See ``storageNamespace``.
    ///   - logLevel: See ``logLevel``.
    public init(
        endpoint: URL,
        sdkKey: String,
        linkHosts: [String] = [],
        consent: KyberwareConsent = .denied(),
        deferredStrategies: KyberwareDeferredStrategies = .deterministic,
        requestTimeout: TimeInterval = 10,
        appVersion: String? = KyberwareConfig.bundleVersion(),
        maxQueuedEvents: Int = 200,
        flushDelay: TimeInterval = 3,
        maxEventAge: TimeInterval = 30 * 24 * 60 * 60,
        gateEventsOnAnalyticsConsent: Bool = true,
        flushOnForeground: Bool = true,
        storageNamespace: String = "default",
        logLevel: KyberwareLogLevel = .warning
    ) {
        self.endpoint = endpoint
        self.sdkKey = sdkKey
        self.linkHosts = linkHosts
        self.consent = consent
        self.deferredStrategies = deferredStrategies
        self.requestTimeout = requestTimeout
        self.appVersion = appVersion
        self.maxQueuedEvents = maxQueuedEvents
        self.flushDelay = flushDelay
        self.maxEventAge = maxEventAge
        self.gateEventsOnAnalyticsConsent = gateEventsOnAnalyticsConsent
        self.flushOnForeground = flushOnForeground
        self.storageNamespace = storageNamespace
        self.logLevel = logLevel
    }

    /// `CFBundleShortVersionString` of the main bundle, or `nil` outside an app bundle.
    public static func bundleVersion() -> String? {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String
    }

    /// Whether a name can be a ``storageNamespace``: the name of a folder below the one of the SDK. `.` and `..` name
    /// other folders.
    static func isStorageNamespace(_ name: String) -> Bool {
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "._-"))
        return !name.isEmpty && name != "." && name != ".." && name.unicodeScalars.allSatisfy { allowed.contains($0) }
    }

    /// Returns a copy with hosts normalised and every field checked.
    /// - Throws: ``KyberwareError/invalidConfiguration(_:)`` describing the first problem found.
    func validated() throws -> KyberwareConfig {
        var copy = self

        copy.sdkKey = sdkKey.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !copy.sdkKey.isEmpty else {
            throw KyberwareError.invalidConfiguration("sdkKey is empty")
        }
        guard !copy.sdkKey.contains(where: { $0 == "\r" || $0 == "\n" }) else {
            throw KyberwareError.invalidConfiguration("sdkKey must not contain CR or LF characters")
        }

        guard let scheme = endpoint.scheme?.lowercased(), let host = endpoint.host, !host.isEmpty else {
            throw KyberwareError.invalidConfiguration("endpoint must be an absolute https URL")
        }
        guard endpoint.user == nil, endpoint.password == nil else {
            throw KyberwareError.invalidConfiguration("endpoint must not carry embedded credentials")
        }
        let hostLower = host.lowercased()
        let loopback = hostLower == "localhost" || hostLower == "127.0.0.1" || hostLower == "::1"
        guard scheme == "https" || (scheme == "http" && loopback) else {
            throw KyberwareError.invalidConfiguration("endpoint must use https (http is allowed for localhost only)")
        }
        guard endpoint.query == nil, endpoint.fragment == nil else {
            throw KyberwareError.invalidConfiguration("endpoint must not carry a query or fragment")
        }

        guard requestTimeout > 0 else { throw KyberwareError.invalidConfiguration("requestTimeout must be positive") }
        guard maxQueuedEvents >= 1 else { throw KyberwareError.invalidConfiguration("maxQueuedEvents must be at least 1") }
        guard flushDelay >= 0 else { throw KyberwareError.invalidConfiguration("flushDelay must not be negative") }
        guard maxEventAge > 0 else { throw KyberwareError.invalidConfiguration("maxEventAge must be positive") }

        guard Self.isStorageNamespace(storageNamespace) else {
            throw KyberwareError.invalidConfiguration(
                "storageNamespace may contain letters, digits, '.', '_' and '-' only, and must not be '.' or '..'")
        }

        var hosts: [String] = []
        for raw in linkHosts {
            guard let normalized = KyberwareLinkPolicy.normalizeHostPattern(raw) else {
                throw KyberwareError.invalidConfiguration("linkHosts entry '\(raw)' is not a bare host name")
            }
            if !hosts.contains(normalized) { hosts.append(normalized) }
        }
        copy.linkHosts = hosts

        if let version = appVersion?.trimmingCharacters(in: .whitespacesAndNewlines) {
            copy.appVersion = version.isEmpty ? nil : String(version.prefix(64))
        }

        return copy
    }
}
