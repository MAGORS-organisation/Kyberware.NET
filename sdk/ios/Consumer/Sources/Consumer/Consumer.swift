import Foundation
import KyberwareSDK
#if canImport(UIKit)
import UIKit
#endif

// The public API of the SDK. Nobody runs this code: it only has to compile.

/// Does not compile when one of the values has a different type.
func expect<T>(_ type: T.Type, _ values: T...) {}

func use(url: URL, activity: NSUserActivity) async throws {
    let kyberware: Kyberware = try Kyberware.configure(configure(endpoint: url))
    expect(Kyberware.self, try Kyberware.shared)
    expect(String.self, Kyberware.version, kyberware.installId)
    expect(Bool.self, Kyberware.isConfigured, kyberware.isResolved)
    expect(Int.self, kyberware.pendingEventCount)
    expect(KyberwareConfig.self, kyberware.config)
    expect(KyberwareConsent.self, kyberware.consent)
    expect(DeferredLink?.self, kyberware.deferredLink)

    kyberware.setConsent(.granted())
    do {
        inspect(try await kyberware.resolve())
        inspect(try await kyberware.resolve(claimCode: "ACDEFG", loginKey: nil))
        inspect(try await kyberware.submitClaimCode("ACDEFG"))
        inspect(try await kyberware.reconcileLogin(loginKey: "hash"))
        inspect(try await kyberware.resolveLink(url))
    } catch let error as KyberwareError {
        inspect(error)
    }

    expect(URL?.self, kyberware.handle(activity), kyberware.handle(url: url), kyberware.handle(userActivities: [activity]))
    kyberware.track(.session())
    expect(Bool.self, await kyberware.flush())
    Kyberware.deleteLocalData(storageNamespace: "default")
}

/// The shortest form of each call. An argument that has a default value must not become mandatory.
func useTheLeast(url: URL) async throws {
    let kyberware = try Kyberware.configure(KyberwareConfig(endpoint: url, sdkKey: "kybsdk_x"))
    expect(DeferredLink.self, try await kyberware.resolve())
    expect(DeferredLink.self, try await kyberware.resolve(claimCode: "ACDEFG"), try await kyberware.resolve(loginKey: "hash"))
    expect(
        KyberwareConsent.self, .denied(), .granted(), .analyticsOnly(), KyberwareConsent(analytics: true, attribution: true))
    expect(
        KyberwareEvent.self, .linkOpen(url: url), .session(), .conversion(name: "purchase"), .custom(name: "x"),
        KyberwareEvent(type: .session))
    // For the tests and the previews of an app.
    expect(DeferredLink.self, DeferredLink(matched: false, matchType: .none, confidence: 0))
    expect(DeferredLink.Link.self, DeferredLink.Link(id: "1"))
    expect(KyberwareProblem.self, KyberwareProblem())
    Kyberware.deleteLocalData()
}

#if canImport(UIKit)
/// The cold start of a scene.
@MainActor
func use(contexts: Set<UIOpenURLContext>) throws {
    expect([URL].self, try Kyberware.shared.handle(urlContexts: contexts))
}
#endif

/// The name from before 1.0.0-b1. It works until the next major version.
@available(*, deprecated)
func useDeprecated(kyberware: Kyberware) {
    kyberware.updateConsent(.denied())
}

func configure(endpoint: URL) -> KyberwareConfig {
    let sink: KyberwareLog.Sink = { (level: KyberwareLogLevel, line: String) in print(level, line) }
    KyberwareLog.setSink(sink)
    KyberwareLog.level = .warning
    expect(KyberwareLogLevel.self, KyberwareLog.level, .off, .error, .warning, .info, .debug)
    expect(Bool.self, KyberwareLogLevel.error < KyberwareLogLevel.debug)

    var config = KyberwareConfig(
        endpoint: endpoint,
        sdkKey: "kybsdk_x",
        linkHosts: ["go.example.com"],
        consent: .denied(),
        deferredStrategies: .deterministic,
        requestTimeout: 10,
        appVersion: KyberwareConfig.bundleVersion(),
        maxQueuedEvents: 200,
        flushDelay: 3,
        maxEventAge: 60,
        gateEventsOnAnalyticsConsent: true,
        flushOnForeground: true,
        storageNamespace: "default",
        logLevel: .info)
    config.deferredStrategies = [.claimCode, .login, .probabilistic]
    expect(KyberwareDeferredStrategies.self, config.deferredStrategies, KyberwareDeferredStrategies(rawValue: 1))
    expect(UInt8.self, config.deferredStrategies.rawValue)
    expect(URL.self, config.endpoint)
    expect(String.self, config.sdkKey, config.storageNamespace)
    expect([String].self, config.linkHosts)
    expect(KyberwareConsent.self, config.consent)
    expect(TimeInterval.self, config.requestTimeout, config.flushDelay, config.maxEventAge)
    expect(String?.self, config.appVersion)
    expect(Int.self, config.maxQueuedEvents)
    expect(Bool.self, config.gateEventsOnAnalyticsConsent, config.flushOnForeground)
    expect(KyberwareLogLevel.self, config.logLevel)
    return config
}

func inspect(_ consent: KyberwareConsent) {
    expect(Bool.self, consent.analytics, consent.attribution, consent.allowsDeviceSignals)
    expect(Date.self, consent.timestamp)
    expect(KyberwareConsent.self, .denied(at: Date()), .granted(at: Date()), .analyticsOnly(at: Date()))
    expect(KyberwareConsent.self, KyberwareConsent(analytics: true, attribution: false, timestamp: Date()))
}

func inspect(_ answer: DeferredLink) {
    expect(Bool.self, answer.matched, answer.isDeterministic, answer.isProbabilisticHint, answer.isFinal)
    expect(Double.self, answer.confidence)
    expect(Int.self, answer.expiresIn)
    expect(String?.self, answer.clickId, answer.deeplinkPath)
    expect([String: String].self, answer.params)
    let link = DeferredLink.Link(id: "1", deeplinkPath: "/x", campaign: nil, title: nil)
    expect(DeferredLink.Link?.self, answer.link, link)
    expect(String.self, link.id)
    expect(String?.self, link.deeplinkPath, link.campaign, link.title)
    expect(DeferredLink.self, .unmatched)
    expect(
        DeferredLink.self,
        DeferredLink(matched: true, matchType: .login, confidence: 1, clickId: nil, link: link, params: [:], expiresIn: 0))

    let type: KyberwareMatchType = answer.matchType
    expect(Bool.self, type.isDeterministic)
    expect(KyberwareMatchType.self, .none, .installReferrer, .login, .claimCode, .probabilistic, .directOpen)
}

func inspect(_ error: KyberwareError) {
    expect(Bool.self, error.isRetriable)
    expect(TimeInterval?.self, error.retryAfter)
    expect(String?.self, error.errorDescription)
    expect(
        KyberwareError.self, .notConfigured, .invalidConfiguration("x"), .strategyDisabled(.login), .claimCodeMalformed,
        .claimCodeRejected(reason: .expired, canReissue: true), .installIdUnavailable, .network("x"), .timeout,
        .http(status: 429, problem: error.problem, retryAfter: 1), .malformedResponse("x"), .invalidBatch(count: 0))
    expect(KyberwareClaimCodeRejection.self, .expired, .consumed, .malformed, .disabled, .unknown)

    let problem = error.problem ?? KyberwareProblem(
        type: nil, title: nil, status: nil, detail: nil, instance: nil, reason: nil, canReissue: nil)
    expect(String?.self, problem.type, problem.title, problem.detail, problem.instance, problem.reason, problem.code)
    expect(Int?.self, problem.status)
    expect(Bool?.self, problem.canReissue)
    expect(KyberwareClaimCodeRejection?.self, problem.claimCodeRejection)
    expect(String?.self, KyberwareProblem.code(of: problem.type))
    expect(
        String.self, KyberwareProblem.Code.validationFailed, KyberwareProblem.Code.payloadTooLarge,
        KyberwareProblem.Code.rateLimited, KyberwareProblem.Code.unauthorized, KyberwareProblem.Code.forbidden,
        KyberwareProblem.Code.claimCodeInvalid, KyberwareProblem.Code.dependencyUnavailable, KyberwareProblem.Code.internalError)
}

func inspect(_ event: KyberwareEvent, url: URL) {
    expect(String?.self, event.name, event.url, event.currency)
    expect(Double?.self, event.value)
    expect(Date?.self, event.timestamp)
    expect([String: String]?.self, event.properties)
    expect(
        KyberwareEvent.self,
        .linkOpen(url: url, at: Date()),
        .session(at: Date(), properties: ["a": "b"]),
        .conversion(name: "purchase", value: 24.9, currency: "EUR", at: Date(), properties: ["a": "b"]),
        .custom(name: "x", at: Date(), properties: ["a": "b"]),
        KyberwareEvent(type: .custom, name: "x", url: nil, value: 1, currency: "EUR", timestamp: Date(), properties: nil))

    let type: KyberwareEventType = event.type
    expect(Bool.self, type.isBehavioural)
    expect(KyberwareEventType.self, .linkOpen, .firstOpen, .session, .conversion, .custom)
}

func check(url: URL) {
    let code: String = KyberwareClaimCode.normalize("acd-efg")
    expect(Bool.self, KyberwareClaimCode.isWellFormed(code))
    expect(Int.self, KyberwareClaimCode.length)
    expect(String.self, KyberwareClaimCode.alphabet)

    expect(String?.self, KyberwareLinkPolicy.normalizeHostPattern("*.example.com"))
    expect(Bool.self, KyberwareLinkPolicy.matches(host: "go.example.com", patterns: ["*.example.com"]))
    expect(Bool.self, KyberwareLinkPolicy.isReportable(url, hosts: ["go.example.com"]))
}
