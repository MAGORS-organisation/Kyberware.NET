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
        expect<DeferredLink>(Kyberware.resolve(), Kyberware.resolve(ResolveOptions.claimCode("ACDEFG")))
        expect<DeferredLink>(client.resolve(), client.resolve(ResolveOptions.loginKey("hash")))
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
        logger(logger)
        appVersion("1.0.0")
        okHttpClient(OkHttpClient())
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
    expect<KyberwareConsent>(KyberwareConsent.granted(timestampMillis = 1L), KyberwareConsent.analyticsOnly(timestampMillis = 1L))
}

fun read(options: ResolveOptions) {
    expect<String?>(options.claimCode, options.loginKey)
    expect<Boolean>(options.hasExplicitEvidence)
    expect<ResolveOptions>(ResolveOptions(claimCode = "ACDEFG", loginKey = "hash"))
}

fun read(answer: DeferredLink) {
    expect<Boolean>(answer.matched, answer.isDeterministic, answer.isFinal)
    expect<Double>(answer.confidence)
    expect<Int>(answer.expiresIn)
    expect<String?>(answer.clickId)
    expect<Map<String, String>>(answer.params)
    expect<DeferredLink>(DeferredLink.none())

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
    expect<String?>(ProblemDocument.codeOf(problem.type))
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
        KyberwareEvent.linkOpen("https://go.example.com/x", timestampMillis = 1L),
        KyberwareEvent.firstOpen(),
        KyberwareEvent.session(),
        KyberwareEvent.conversion("purchase", value = 24.9, currency = "EUR", properties = mapOf("a" to "b")),
        KyberwareEvent.custom("x", properties = mapOf("a" to "b")),
        KyberwareEvent(
            type = KyberwareEventType.CONVERSION, name = "x", url = null, value = 1.0, currency = "EUR", timestampMillis = 1L,
            properties = emptyMap(),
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
    val link: SafeDeepLink = allowlist.parse(url) ?: allowlist.parsePath("/promo/x") ?: return
    expect<String>(link.host, link.path)
    expect<Map<String, String>>(link.params)
    expect<Int>(DeepLinkAllowlist.MAX_URL_LENGTH, DeepLinkAllowlist.DEFAULT_MAX_PARAM_LENGTH)
}
