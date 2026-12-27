package consumer

import android.content.Context
import android.content.Intent
import net.kyberware.sdk.AndroidKyberwareLogger
import net.kyberware.sdk.AppLinkOpen
import net.kyberware.sdk.DeepLinkAllowlist
import net.kyberware.sdk.DeferredLink
import net.kyberware.sdk.Kyberware
import net.kyberware.sdk.KyberwareCallback
import net.kyberware.sdk.KyberwareClient
import net.kyberware.sdk.KyberwareConfig
import net.kyberware.sdk.KyberwareConsent
import net.kyberware.sdk.KyberwareEvent
import net.kyberware.sdk.KyberwareEventType
import net.kyberware.sdk.KyberwareException
import net.kyberware.sdk.KyberwareLogLevel
import net.kyberware.sdk.KyberwareLogger
import net.kyberware.sdk.MatchType
import net.kyberware.sdk.ProblemDocument
import net.kyberware.sdk.ResolveOptions
import net.kyberware.sdk.ResolvedLink
import net.kyberware.sdk.SafeDeepLink
import net.kyberware.sdk.kyberwareConfig
import okhttp3.OkHttpClient
import kotlin.reflect.KClass

// The public API of the SDK in Kotlin. Nobody runs this code: it only has to compile.

/** Does not compile when one of the values has a different type. */
private fun <T> expect(vararg values: T): Int = values.size

/** For a parameter that takes null. With a value that is never null, nobody would notice when it does not take null anymore. */
private fun <T> optional(value: T): T? = value

/** The calls with coroutines. */
suspend fun use(context: Context, intent: Intent?) {
    val client: KyberwareClient = Kyberware.initialize(context, configure())
    expect<KyberwareClient>(Kyberware.shared)
    expect<Boolean>(Kyberware.isInitialized)
    expect<String>(Kyberware.VERSION, Kyberware.installId, client.installId)
    expect<String?>(client.appVersion)
    expect<KyberwareConfig>(client.config)
    expect<KyberwareConsent>(client.consent)
    expect<DeferredLink?>(client.cachedLink)

    Kyberware.setConsent(KyberwareConsent.granted())
    client.setConsent(KyberwareConsent(analytics = true, attribution = false, timestampMillis = 1L))

    try {
        expect<DeferredLink>(Kyberware.resolve(), Kyberware.resolve(ResolveOptions.claimCode(code = "ACDEFG")))
        expect<DeferredLink>(client.resolve(), client.resolve(ResolveOptions.loginKey(key = "hash")))
    } catch (error: KyberwareException) {
        read(error)
    }

    val open: AppLinkOpen? = Kyberware.handleIntent(intent) ?: client.handleIntent(intent)
    if (open != null) {
        expect<String>(open.url, open.reportedUrl)
        expect<DeferredLink>(Kyberware.resolveLink(open), client.resolveLink(open))
    }

    Kyberware.track(KyberwareEvent.session())
    client.track(KyberwareEvent.session())
    Kyberware.flush()
    client.flush()
    Kyberware.deleteLocalData(context)
}

/** The shortest form of each call. A parameter that has a default value must not become mandatory. */
suspend fun useTheLeast(context: Context, callback: KyberwareCallback<DeferredLink>) {
    val client = Kyberware.initialize(context, kyberwareConfig("https://go.example.com", "kybsdk_x"))
    expect<DeferredLink>(Kyberware.resolve(), client.resolve())
    client.resolve(callback = callback)
    expect<ResolveOptions>(ResolveOptions(), ResolveOptions(claimCode = "ACDEFG"), ResolveOptions(loginKey = "hash"))
    expect<KyberwareConsent>(
        KyberwareConsent.denied(), KyberwareConsent.granted(), KyberwareConsent.analyticsOnly(),
        KyberwareConsent(analytics = true, attribution = false),
    )
    expect<KyberwareEvent>(
        KyberwareEvent.linkOpen("https://go.example.com/x"), KyberwareEvent.conversion("purchase"), KyberwareEvent.custom("x"),
        KyberwareEvent(KyberwareEventType.SESSION),
    )
    // For the tests and the previews of an app.
    expect<DeferredLink>(DeferredLink(matched = false, matchType = MatchType.NONE, confidence = 0.0))
    expect<ResolvedLink>(ResolvedLink(id = "1"))
    expect<ProblemDocument>(ProblemDocument())
    expect<KyberwareException>(
        KyberwareException.Configuration("x"), KyberwareException.InvalidArgument("x"), KyberwareException.Network("x"),
        KyberwareException.Timeout("x"), KyberwareException.Http(429), KyberwareException.Malformed("x"), KyberwareException.Internal("x"),
    )
}

/** The calls with a callback, for code without coroutines. */
fun use(client: KyberwareClient, open: AppLinkOpen, callback: KyberwareCallback<DeferredLink>) {
    Kyberware.resolve(callback)
    Kyberware.resolve(ResolveOptions.NONE, callback)
    Kyberware.resolveLink(open, callback)
    client.resolve(ResolveOptions.NONE, callback)
    client.resolveLink(open, callback)
}

/** The names from before 1.0.0-b1. They work until the next major version. */
@Suppress("DEPRECATION")
fun useDeprecated(client: KyberwareClient, event: KyberwareEvent) {
    Kyberware.trackEvent(event)
    client.trackEvent(event)
}

fun configure(): KyberwareConfig {
    val logger = KyberwareLogger { level: KyberwareLogLevel, message: String, error: Throwable? ->
        AndroidKyberwareLogger.log(level, message, error)
    }
    val config: KyberwareConfig = kyberwareConfig("https://go.example.com", "kybsdk_x") {
        consent(KyberwareConsent.denied())
        autoReportOpens(true)
        probabilisticSignals(false)
        requireAnalyticsConsentForEvents(true)
        connectTimeoutMillis(KyberwareConfig.DEFAULT_CONNECT_TIMEOUT_MILLIS)
        readTimeoutMillis(KyberwareConfig.DEFAULT_READ_TIMEOUT_MILLIS)
        referrerTimeoutMillis(KyberwareConfig.DEFAULT_REFERRER_TIMEOUT_MILLIS)
        flushDelayMillis(KyberwareConfig.DEFAULT_FLUSH_DELAY_MILLIS)
        maxQueueSize(KyberwareConfig.DEFAULT_MAX_QUEUE_SIZE)
        logLevel(KyberwareLogLevel.WARN)
        logger(optional(logger))
        appVersion(optional("1.0.0"))
        okHttpClient(optional(OkHttpClient()))
        linkHosts(setOf("go.example.com"))
    }
    expect<String>(config.endpoint, config.sdkKey)
    expect<KyberwareConsent>(config.consent)
    expect<Boolean>(config.autoReportOpens, config.probabilisticSignals, config.requireAnalyticsConsentForEvents)
    expect<Long>(config.connectTimeoutMillis, config.readTimeoutMillis, config.referrerTimeoutMillis, config.flushDelayMillis)
    expect<Int>(config.maxQueueSize)
    expect<KyberwareLogLevel>(config.logLevel)
    expect<KyberwareLogger?>(config.logger)
    expect<String?>(config.appVersion)
    expect<OkHttpClient?>(config.okHttpClient)
    expect<Set<String>>(config.linkHosts)
    expect<KyberwareLogLevel>(
        KyberwareLogLevel.OFF, KyberwareLogLevel.ERROR, KyberwareLogLevel.WARN, KyberwareLogLevel.INFO, KyberwareLogLevel.DEBUG,
    )
    return config
}

fun read(consent: KyberwareConsent) {
    expect<Boolean>(consent.analytics, consent.attribution, consent.isRecorded, consent.allowsDeviceSignals)
    expect<Long?>(consent.timestampMillis)
    expect<KyberwareConsent>(
        KyberwareConsent.granted(timestampMillis = optional(1L)), KyberwareConsent.analyticsOnly(timestampMillis = optional(1L)),
        KyberwareConsent(analytics = true, attribution = false, timestampMillis = optional(1L)),
    )
}

fun read(options: ResolveOptions) {
    expect<String?>(options.claimCode, options.loginKey)
    expect<Boolean>(options.hasExplicitEvidence)
    expect<ResolveOptions>(ResolveOptions(claimCode = optional("ACDEFG"), loginKey = optional("hash")))
}

fun read(answer: DeferredLink) {
    expect<Boolean>(answer.matched, answer.isDeterministic, answer.isFinal)
    expect<Double>(answer.confidence)
    expect<Int>(answer.expiresIn)
    expect<String?>(answer.clickId)
    expect<Map<String, String>>(answer.params)
    expect<DeferredLink>(
        DeferredLink.none(),
        DeferredLink(
            matched = true, matchType = MatchType.LOGIN, confidence = 1.0, clickId = optional("x"),
            link = optional(ResolvedLink("1", deeplinkPath = optional("/x"), campaign = optional("x"), title = optional("x"))),
            params = emptyMap(), expiresIn = 0,
        ),
    )

    val link: ResolvedLink? = answer.link
    if (link != null) {
        expect<String>(link.id)
        expect<String?>(link.deeplinkPath, link.campaign, link.title)
    }

    val type: MatchType = answer.matchType
    expect<String>(type.wireName)
    expect<Boolean>(type.isDeterministic)
    expect<MatchType?>(MatchType.fromWireName("login"))
    expect<MatchType>(
        MatchType.NONE, MatchType.INSTALL_REFERRER, MatchType.LOGIN, MatchType.CLAIM_CODE, MatchType.PROBABILISTIC, MatchType.DIRECT_OPEN,
    )
}

fun read(error: KyberwareException) {
    expect<Boolean>(error.isRetriable)
    expect<KClass<out KyberwareException>>(
        KyberwareException.Configuration::class, KyberwareException.InvalidArgument::class, KyberwareException.Network::class,
        KyberwareException.Timeout::class, KyberwareException.Malformed::class, KyberwareException.Internal::class,
    )
    if (error !is KyberwareException.Http) return
    expect<Int>(error.status)
    expect<Long?>(error.retryAfterMillis)
    expect<Boolean>(error.isRateLimited, error.isUnauthorized, error.isClaimCodeInvalid)

    val problem: ProblemDocument = error.problem ?: return
    expect<String?>(problem.type, problem.title, problem.detail, problem.instance, problem.reason, problem.code)
    expect<Int?>(problem.status)
    expect<Boolean?>(problem.canReissue)
    expect<String?>(ProblemDocument.codeOf(optional("x")))
    val other = ProblemDocument(
        type = optional("x"), title = optional("x"), status = optional(429), detail = optional("x"), instance = optional("x"),
        reason = optional("x"), canReissue = optional(true),
    )
    expect<KyberwareException>(
        KyberwareException.Http(status = 429, problem = optional(other), retryAfterMillis = optional(1L), message = "x"),
        KyberwareException.Network("x", cause = optional(error)), KyberwareException.Timeout("x", cause = optional(error)),
        KyberwareException.Malformed("x", cause = optional(error)), KyberwareException.Internal("x", cause = optional(error)),
    )
    expect<String>(
        ProblemDocument.CODE_VALIDATION_FAILED, ProblemDocument.CODE_PAYLOAD_TOO_LARGE, ProblemDocument.CODE_RATE_LIMITED,
        ProblemDocument.CODE_UNAUTHORIZED, ProblemDocument.CODE_FORBIDDEN, ProblemDocument.CODE_CLAIM_CODE_INVALID,
        ProblemDocument.CODE_DEPENDENCY_UNAVAILABLE, ProblemDocument.CODE_INTERNAL_ERROR,
    )
}

fun read(event: KyberwareEvent) {
    expect<String?>(event.name, event.url, event.currency)
    expect<Double?>(event.value)
    expect<Long?>(event.timestampMillis)
    expect<Map<String, String>?>(event.properties)
    expect<KyberwareEvent>(
        KyberwareEvent.linkOpen(url = "https://go.example.com/x", timestampMillis = optional(1L)),
        KyberwareEvent.firstOpen(),
        KyberwareEvent.session(),
        KyberwareEvent.conversion(
            name = "purchase", value = optional(24.9), currency = optional("EUR"), properties = optional(mapOf("a" to "b")),
        ),
        KyberwareEvent.custom(name = "x", properties = optional(mapOf("a" to "b"))),
        KyberwareEvent(
            type = KyberwareEventType.CONVERSION, name = optional("x"), url = optional("x"), value = optional(1.0),
            currency = optional("EUR"), timestampMillis = optional(1L), properties = optional(emptyMap()),
        ),
    )
    expect<Int>(KyberwareEvent.CURRENCY_LENGTH, KyberwareEvent.MAX_PROPERTIES)
    expect<Double>(KyberwareEvent.MAX_EVENT_VALUE)

    val type: KyberwareEventType = event.type
    expect<String>(type.wireName)
    expect<Boolean>(type.requiresAnalyticsConsent)
    expect<KyberwareEventType?>(KyberwareEventType.fromWireName("session"))
    expect<KyberwareEventType>(
        KyberwareEventType.LINK_OPEN, KyberwareEventType.FIRST_OPEN, KyberwareEventType.SESSION, KyberwareEventType.CONVERSION,
        KyberwareEventType.CUSTOM,
    )
}

fun check(url: String?) {
    val builder: DeepLinkAllowlist.Builder = DeepLinkAllowlist.builder()
    val allowlist: DeepLinkAllowlist = builder.host("go.example.com").pathPrefix("/promo").param("code").maxParamLength(64).build()
    val link: SafeDeepLink = allowlist.parse(url) ?: allowlist.parsePath(optional("/promo/x")) ?: return
    expect<String>(link.host, link.path)
    expect<Map<String, String>>(link.params)
    expect<Int>(DeepLinkAllowlist.MAX_URL_LENGTH, DeepLinkAllowlist.DEFAULT_MAX_PARAM_LENGTH)
}
