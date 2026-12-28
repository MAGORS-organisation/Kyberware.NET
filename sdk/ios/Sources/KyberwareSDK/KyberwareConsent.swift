import Foundation

/// The user's consent state, as the host app collected it.
///
/// The engine is consent-first: the consent signal is an **input to the decision pipeline**,
/// not a post-hoc filter. Concretely, for this SDK:
///
/// * `attribution == false` ⇒ `resolve` gives no match. The SDK omits the device signals, a claim code and a login
///   key from `POST /v1/resolve` entirely, so there is nothing for the server to discard (the code stays unspent),
///   and it keeps no match on the device.
/// * `analytics == false` ⇒ behavioural events (`session`, `conversion`, `custom`) are not
///   queued at all, unless the integrator opts out of that gate in ``KyberwareConfig``.
///
/// The SDK never infers consent. If you do not call ``Kyberware/setConsent(_:)``, the value from
/// ``KyberwareConfig/consent`` is used, and its default is *denied*.
///
/// `resolve` sends the decision to the server. It sends a refusal only when your app gave it to
/// ``Kyberware/setConsent(_:)``: the default in the configuration is not a decision of the user.
public struct KyberwareConsent: Sendable, Hashable, Codable {
    /// The user agreed to measurement of in-app behaviour.
    public var analytics: Bool
    /// The user agreed to linking this install to a prior click.
    public var attribution: Bool
    /// When the decision was recorded. Sent to the server as `consent.ts`.
    public var timestamp: Date

    /// Creates a consent record.
    /// - Parameters:
    ///   - analytics: whether behavioural measurement is allowed.
    ///   - attribution: whether click-to-install linking is allowed.
    ///   - timestamp: when the user made the decision. Defaults to now.
    public init(analytics: Bool, attribution: Bool, timestamp: Date = Date()) {
        self.analytics = analytics
        self.attribution = attribution
        self.timestamp = timestamp
    }

    /// Nothing is allowed. This is the SDK's default.
    public static func denied(at timestamp: Date = Date()) -> KyberwareConsent {
        KyberwareConsent(analytics: false, attribution: false, timestamp: timestamp)
    }

    /// Everything is allowed.
    public static func granted(at timestamp: Date = Date()) -> KyberwareConsent {
        KyberwareConsent(analytics: true, attribution: true, timestamp: timestamp)
    }

    /// Behavioural measurement only; no click-to-install linking and no device signals.
    public static func analyticsOnly(at timestamp: Date = Date()) -> KyberwareConsent {
        KyberwareConsent(analytics: true, attribution: false, timestamp: timestamp)
    }

    /// Whether device signals may be collected and transmitted at all.
    ///
    /// Signals are additionally gated on the probabilistic strategy being switched on in
    /// ``KyberwareConfig/deferredStrategies`` — consent alone does not turn fingerprint-adjacent
    /// collection on.
    public var allowsDeviceSignals: Bool { attribution }

    private enum CodingKeys: String, CodingKey {
        case analytics
        case attribution
        case timestamp = "ts"
    }
}
