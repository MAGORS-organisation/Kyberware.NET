import Foundation

/// Why the engine refused a claim code (`reason` member of the `claim-code-invalid` problem).
/// The raw values are the wire values.
public enum KyberwareClaimCodeRejection: String, Sendable, Hashable, CaseIterable {
    /// The code passed its time to live. Ask the user to read a fresh one off the link page.
    case expired
    /// The code was already redeemed once. The attribution it stood for has been made.
    case consumed
    /// Not six characters of the claim-code alphabet. Only reachable if the local check in
    /// ``KyberwareClaimCode/isWellFormed(_:)`` is bypassed.
    case malformed
    /// Claim codes are switched off on this deployment.
    case disabled
    /// No such code was issued for this tenant, or the engine gave no reason.
    case unknown
}

/// An RFC 9457 problem document as the engine sends it, reduced to the members an SDK can
/// branch on. Anything else in the body is ignored.
///
/// Branch on ``code`` — the last path segment of ``type``, such as `rate-limited` — and the
/// values in ``Code``, never on the whole ``type`` URI: the host it is published under may
/// change, the codes never do.
public struct KyberwareProblem: Sendable, Hashable, Decodable {
    /// The stable problem codes an integrator may branch on.
    public enum Code {
        /// The request body failed validation.
        public static let validationFailed = "validation-failed"
        /// The request body is larger than the engine accepts.
        public static let payloadTooLarge = "payload-too-large"
        /// A rate limit was exceeded. Carries `Retry-After`.
        public static let rateLimited = "rate-limited"
        /// The SDK key is missing, malformed, unknown or inactive.
        public static let unauthorized = "unauthorized"
        /// The credential lacks the scope the operation needs.
        public static let forbidden = "forbidden"
        /// The claim code cannot be redeemed. Carries `reason` and `can_reissue`.
        public static let claimCodeInvalid = "claim-code-invalid"
        /// A dependency the engine needs did not answer.
        public static let dependencyUnavailable = "dependency-unavailable"
        /// The engine failed.
        public static let internalError = "internal-error"
    }

    /// The code of a problem type URI: its last path segment, ignoring a query, a fragment and
    /// a trailing slash. `nil` when there is none.
    public static func code(of type: String?) -> String? {
        guard let type else { return nil }
        var path = Substring(type)
        if let cut = path.firstIndex(where: { $0 == "?" || $0 == "#" }) {
            path = path[..<cut]
        }
        while path.hasSuffix("/") {
            path = path.dropLast()
        }
        let code = path.split(separator: "/", omittingEmptySubsequences: false).last.map(String.init) ?? ""
        return code.isEmpty ? nil : code
    }

    /// The problem code, such as `rate-limited`: the stable part of ``type``.
    public var code: String? { Self.code(of: type) }

    /// Problem type URI. Compare ``code`` instead.
    public let type: String?
    /// Short human-readable summary.
    public let title: String?
    /// HTTP status, repeated in the body.
    public let status: Int?
    /// Explanation specific to this occurrence. Never shown to end users verbatim.
    public let detail: String?
    /// The request path.
    public let instance: String?
    /// Extension: machine-readable reason of a claim-code refusal.
    public let reason: String?
    /// Extension: whether obtaining a fresh claim code is a sensible next step.
    public let canReissue: Bool?

    private enum CodingKeys: String, CodingKey {
        case type, title, status, detail, instance, reason
        case canReissue = "can_reissue"
    }

    /// Creates a problem document by hand (tests, custom transports).
    public init(
        type: String? = nil,
        title: String? = nil,
        status: Int? = nil,
        detail: String? = nil,
        instance: String? = nil,
        reason: String? = nil,
        canReissue: Bool? = nil
    ) {
        self.type = type
        self.title = title
        self.status = status
        self.detail = detail
        self.instance = instance
        self.reason = reason
        self.canReissue = canReissue
    }

    /// Decodes leniently: every member is optional and a wrongly typed one is treated as absent.
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        type = (try? c.decodeIfPresent(String.self, forKey: .type)) ?? nil
        title = (try? c.decodeIfPresent(String.self, forKey: .title)) ?? nil
        status = (try? c.decodeIfPresent(Int.self, forKey: .status)) ?? nil
        detail = (try? c.decodeIfPresent(String.self, forKey: .detail)) ?? nil
        instance = (try? c.decodeIfPresent(String.self, forKey: .instance)) ?? nil
        reason = (try? c.decodeIfPresent(String.self, forKey: .reason)) ?? nil
        canReissue = (try? c.decodeIfPresent(Bool.self, forKey: .canReissue)) ?? nil
    }

    /// The claim-code rejection this problem describes, or `nil` when it is not one.
    public var claimCodeRejection: KyberwareClaimCodeRejection? {
        guard code == Code.claimCodeInvalid else { return nil }
        return KyberwareClaimCodeRejection(rawValue: reason ?? "") ?? .unknown
    }
}

/// Every failure the SDK surfaces.
///
/// ``isRetriable`` is the property the event queue acts on: a retriable failure keeps the
/// events and backs off, a non-retriable one drops the batch, because a body the engine refuses
/// today it will refuse tomorrow.
public enum KyberwareError: Error, Sendable, Hashable {
    /// ``Kyberware/shared`` was used before ``Kyberware/configure(_:)``.
    case notConfigured
    /// ``KyberwareConfig`` is unusable. The message names the field.
    case invalidConfiguration(String)
    /// The method needs a strategy that ``KyberwareConfig/deferredStrategies`` does not contain.
    case strategyDisabled(KyberwareDeferredStrategies)
    /// The typed text is not six characters of the claim-code alphabet after normalisation.
    /// Nothing was sent.
    case claimCodeMalformed
    /// The engine refused the claim code (HTTP 400, `claim-code-invalid`).
    /// `canReissue` says whether showing the user a fresh code would help.
    case claimCodeRejected(reason: KyberwareClaimCodeRejection, canReissue: Bool)
    /// The installation identifier could not be persisted, so a resolve would create an
    /// installation the engine could never match again.
    case installIdUnavailable
    /// The request never reached the engine, or the connection dropped. The text is a
    /// `URLError` code, never a URL.
    case network(String)
    /// The request exceeded ``KyberwareConfig/requestTimeout``.
    case timeout
    /// The engine answered with a non-success status. `problem` is the parsed body when there
    /// was one; `retryAfter` is the server's `Retry-After` in seconds.
    case http(status: Int, problem: KyberwareProblem?, retryAfter: TimeInterval?)
    /// A 2xx body could not be decoded. In particular a resolve response without `match_type`
    /// or `confidence` is refused rather than guessed at.
    case malformedResponse(String)
    /// An event batch outside `1 ... 100` events was requested.
    case invalidBatch(count: Int)

    /// `true` when retrying later can succeed: network failures, timeouts, 408, 429 and 5xx.
    public var isRetriable: Bool {
        switch self {
        case .network, .timeout:
            return true
        case let .http(status, _, _):
            return status == 429 || status == 408 || status >= 500
        case .notConfigured, .invalidConfiguration, .strategyDisabled, .claimCodeMalformed,
             .claimCodeRejected, .installIdUnavailable, .malformedResponse, .invalidBatch:
            return false
        }
    }

    /// The server's suggested wait, when it gave one.
    public var retryAfter: TimeInterval? {
        if case let .http(_, _, retryAfter) = self { return retryAfter }
        return nil
    }

    /// The problem document, when the failure carried one.
    public var problem: KyberwareProblem? {
        if case let .http(_, problem, _) = self { return problem }
        return nil
    }
}

extension KyberwareError: LocalizedError {
    /// A short English description. Contains no key, no URL and no user data.
    public var errorDescription: String? {
        switch self {
        case .notConfigured:
            return "KyberwareSDK is not configured; call Kyberware.configure(_:) first."
        case let .invalidConfiguration(message):
            return "KyberwareSDK configuration is invalid: \(message)."
        case let .strategyDisabled(strategies):
            return "The strategy \(strategies.names.joined(separator: ",")) is not enabled in KyberwareConfig.deferredStrategies."
        case .claimCodeMalformed:
            return "The claim code must be \(KyberwareClaimCode.length) characters of \(KyberwareClaimCode.alphabet)."
        case let .claimCodeRejected(reason, canReissue):
            return "The engine refused the claim code (\(reason.rawValue)); can reissue: \(canReissue)."
        case .installIdUnavailable:
            return "The installation identifier could not be stored in the Keychain."
        case let .network(code):
            return "The request failed before reaching the engine (\(code))."
        case .timeout:
            return "The request timed out."
        case let .http(status, problem, _):
            return "The engine answered HTTP \(status)\(problem?.title.map { ": \($0)" } ?? "")."
        case let .malformedResponse(message):
            return "The engine's response could not be read: \(message)."
        case let .invalidBatch(count):
            return "An event batch carries 1 to \(KyberwareAPI.maxEventsPerBatch) events, not \(count)."
        }
    }
}
