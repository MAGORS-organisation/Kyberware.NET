package net.kyberware.sdk

import net.kyberware.sdk.internal.AppLinkHandler
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient

/**
 * Configuration handed to [Kyberware.initialize]. Build it with [Builder] (Java) or [kyberwareConfig]
 * (Kotlin). Every value is validated once, in [Builder.build], so a wrong endpoint fails at start
 * up rather than at the first resolve.
 *
 * @property endpoint base URL of the Kyberware SDK plane (`kyberware-control`, default port 8081), without a
 * trailing slash. `https` is required except for loopback and the emulator host `10.0.2.2`: the
 * SDK key travels as a bearer token and must not cross the network in the clear.
 * @property sdkKey the publishable SDK key, sent as `Authorization: Bearer <sdkKey>`. It ships
 * inside the binary by design and is not a secret; what protects data is the server's
 * authorisation and rate limits. The SDK never logs it.
 * @property consent the consent state that applies until [KyberwareClient.setConsent] is called and no
 * recorded decision exists. Default: [KyberwareConsent.denied].
 * @property autoReportOpens whether the SDK observes activity lifecycle callbacks and reports
 * App Link opens on its own. Default `true`. With `false`, call
 * [KyberwareClient.handleIntent] from `onCreate` and `onNewIntent` yourself.
 * @property probabilisticSignals whether the SDK sends coarse device signals (language, screen size,
 * UTC offset, device model) for the probabilistic match of the engine. Default `false`, and
 * additionally gated on [KyberwareConsent.attribution] at call time. Never a fingerprint hash. Only
 * the administrator of Kyberware switches the match itself on or off: without this option, the
 * engine can still compare the network and the version of Android.
 * @property requireAnalyticsConsentForEvents whether behavioural events are dropped without
 * [KyberwareConsent.analytics]. Default `true`.
 * @property connectTimeoutMillis TCP connect timeout. Default 5000.
 * @property readTimeoutMillis time allowed for the server to answer. Default 10000.
 * @property referrerTimeoutMillis how long a resolve waits for the Play Install Referrer before
 * proceeding without it. Default 8000. A read that timed out or failed transiently is attempted
 * again by the next resolve that goes to the server; a final `none` answer is not re-requested
 * for it. Zero skips the read.
 * @property flushDelayMillis debounce before an automatic event flush. Default 3000; keeps the SDK
 * inside the documented `/v1/events` budget of sixty events a minute.
 * @property maxQueueSize maximum number of buffered events before the oldest are dropped.
 * Default 500.
 * @property logLevel verbosity. Default [KyberwareLogLevel.WARN].
 * @property logger destination for log lines. Default `android.util.Log`.
 * @property appVersion host application version reported as `app_version`. Default: read from
 * the package manager.
 * @property okHttpClient an `OkHttpClient` to share with the host application. The SDK derives its
 * own instance from it with redirects disabled and its timeouts applied. Default: a private
 * client. Certificate pinning is the place to configure here, and it is deliberately optional:
 * pinning without a rotation plan is an outage fixed by an app release.
 * @property linkHosts the hosts of your short links, for example `go.example.com`. An entry that starts with `*.` matches
 * one level of subdomain. The SDK reports only an `https` link on one of these hosts, and [KyberwareClient.handleIntent]
 * returns only such a link. The SDK sends these reports without a consent, because they measure your own short links. So do
 * not add other hosts, for example the one of your website. With an empty set, the default, the SDK reports and returns no
 * link, and the first one gives a warning in the log.
 */
public class KyberwareConfig private constructor(
    builder: Builder,
    public val endpoint: String,
    public val linkHosts: Set<String>,
) {
    public val sdkKey: String = builder.sdkKey.trim()
    public val consent: KyberwareConsent = builder.consent
    public val autoReportOpens: Boolean = builder.autoReportOpens
    public val probabilisticSignals: Boolean = builder.probabilisticSignals
    public val requireAnalyticsConsentForEvents: Boolean = builder.requireAnalyticsConsentForEvents
    public val connectTimeoutMillis: Long = builder.connectTimeoutMillis
    public val readTimeoutMillis: Long = builder.readTimeoutMillis
    public val referrerTimeoutMillis: Long = builder.referrerTimeoutMillis
    public val flushDelayMillis: Long = builder.flushDelayMillis
    public val maxQueueSize: Int = builder.maxQueueSize
    public val logLevel: KyberwareLogLevel = builder.logLevel
    public val logger: KyberwareLogger? = builder.logger
    public val appVersion: String? = builder.appVersion
    public val okHttpClient: OkHttpClient? = builder.okHttpClient

    override fun toString(): String =
        "KyberwareConfig(endpoint=$endpoint, sdkKey=<redacted>, autoReportOpens=$autoReportOpens, " +
            "probabilisticSignals=$probabilisticSignals, logLevel=$logLevel)"

    /**
     * Fluent builder, usable from Java.
     *
     * @param endpoint see [KyberwareConfig.endpoint].
     * @param sdkKey see [KyberwareConfig.sdkKey].
     */
    public class Builder(
        private val endpoint: String,
        internal val sdkKey: String,
    ) {
        internal var consent: KyberwareConsent = KyberwareConsent.denied()
        internal var autoReportOpens: Boolean = true
        internal var probabilisticSignals: Boolean = false
        internal var requireAnalyticsConsentForEvents: Boolean = true
        internal var connectTimeoutMillis: Long = DEFAULT_CONNECT_TIMEOUT_MILLIS
        internal var readTimeoutMillis: Long = DEFAULT_READ_TIMEOUT_MILLIS
        internal var referrerTimeoutMillis: Long = DEFAULT_REFERRER_TIMEOUT_MILLIS
        internal var flushDelayMillis: Long = DEFAULT_FLUSH_DELAY_MILLIS
        internal var maxQueueSize: Int = DEFAULT_MAX_QUEUE_SIZE
        internal var logLevel: KyberwareLogLevel = KyberwareLogLevel.WARN
        internal var logger: KyberwareLogger? = null
        internal var appVersion: String? = null
        internal var okHttpClient: OkHttpClient? = null
        internal var linkHosts: Set<String> = emptySet()

        /** See [KyberwareConfig.consent]. */
        public fun consent(value: KyberwareConsent): Builder = apply { consent = value }

        /** See [KyberwareConfig.autoReportOpens]. */
        public fun autoReportOpens(value: Boolean): Builder = apply { autoReportOpens = value }

        /** See [KyberwareConfig.probabilisticSignals]. */
        public fun probabilisticSignals(value: Boolean): Builder = apply { probabilisticSignals = value }

        /** See [KyberwareConfig.requireAnalyticsConsentForEvents]. */
        public fun requireAnalyticsConsentForEvents(value: Boolean): Builder =
            apply { requireAnalyticsConsentForEvents = value }

        /** See [KyberwareConfig.connectTimeoutMillis]. */
        public fun connectTimeoutMillis(value: Long): Builder = apply { connectTimeoutMillis = value }

        /** See [KyberwareConfig.readTimeoutMillis]. */
        public fun readTimeoutMillis(value: Long): Builder = apply { readTimeoutMillis = value }

        /** See [KyberwareConfig.referrerTimeoutMillis]. */
        public fun referrerTimeoutMillis(value: Long): Builder = apply { referrerTimeoutMillis = value }

        /** See [KyberwareConfig.flushDelayMillis]. */
        public fun flushDelayMillis(value: Long): Builder = apply { flushDelayMillis = value }

        /** See [KyberwareConfig.maxQueueSize]. */
        public fun maxQueueSize(value: Int): Builder = apply { maxQueueSize = value }

        /** See [KyberwareConfig.logLevel]. */
        public fun logLevel(value: KyberwareLogLevel): Builder = apply { logLevel = value }

        /** See [KyberwareConfig.logger]. */
        public fun logger(value: KyberwareLogger?): Builder = apply { logger = value }

        /** See [KyberwareConfig.appVersion]. */
        public fun appVersion(value: String?): Builder = apply { appVersion = value }

        /** See [KyberwareConfig.okHttpClient]. */
        public fun okHttpClient(value: OkHttpClient?): Builder = apply { okHttpClient = value }

        /** See [KyberwareConfig.linkHosts]. */
        public fun linkHosts(value: Set<String>): Builder = apply { linkHosts = value }

        /**
         * Validates and builds.
         *
         * @throws KyberwareException.Configuration when a value is unusable.
         */
        public fun build(): KyberwareConfig {
            val normalisedEndpoint = normaliseEndpoint(endpoint)
            if (sdkKey.isBlank()) throw KyberwareException.Configuration("sdkKey must not be blank")
            if (sdkKey.any { it == '\r' || it == '\n' }) {
                throw KyberwareException.Configuration("sdkKey must not contain CR or LF characters")
            }
            if (connectTimeoutMillis <= 0 || readTimeoutMillis <= 0) {
                throw KyberwareException.Configuration("timeouts must be positive")
            }
            if (referrerTimeoutMillis < 0) throw KyberwareException.Configuration("referrerTimeoutMillis must not be negative")
            if (flushDelayMillis < 0) throw KyberwareException.Configuration("flushDelayMillis must not be negative")
            if (maxQueueSize < 1) throw KyberwareException.Configuration("maxQueueSize must be at least 1")
            val hosts = linkHosts.map { entry ->
                // Such an entry would match no link, and nothing would say so.
                AppLinkHandler.normaliseLinkHost(entry)
                    ?: throw KyberwareException.Configuration("linkHosts entry '$entry' is not a bare host name")
            }
            return KyberwareConfig(this, normalisedEndpoint, hosts.toSet())
        }

        private fun normaliseEndpoint(raw: String): String {
            val url = raw.trim().toHttpUrlOrNull()
                ?: throw KyberwareException.Configuration("endpoint must be an absolute http(s) URL")
            if (url.scheme != "https" && !isLocalHost(url.host)) {
                throw KyberwareException.Configuration("endpoint must use https (plain http is allowed only for localhost and 10.0.2.2)")
            }
            if (url.username.isNotEmpty() || url.password.isNotEmpty()) {
                throw KyberwareException.Configuration("endpoint must not carry embedded credentials")
            }
            if (!url.query.isNullOrEmpty() || url.fragment != null) {
                throw KyberwareException.Configuration("endpoint must not carry a query string or fragment")
            }
            return url.toString().trimEnd('/')
        }

        private fun isLocalHost(host: String): Boolean =
            host == "localhost" || host == "127.0.0.1" || host == "::1" || host == "10.0.2.2"
    }

    public companion object {
        /** Default [connectTimeoutMillis]. */
        public const val DEFAULT_CONNECT_TIMEOUT_MILLIS: Long = 5_000L

        /** Default [readTimeoutMillis]. */
        public const val DEFAULT_READ_TIMEOUT_MILLIS: Long = 10_000L

        /** Default [referrerTimeoutMillis]. */
        public const val DEFAULT_REFERRER_TIMEOUT_MILLIS: Long = 8_000L

        /** Default [flushDelayMillis]. */
        public const val DEFAULT_FLUSH_DELAY_MILLIS: Long = 3_000L

        /** Default [maxQueueSize]. */
        public const val DEFAULT_MAX_QUEUE_SIZE: Int = 500

        /**
         * Starts a builder.
         *
         * @param endpoint see [KyberwareConfig.endpoint].
         * @param sdkKey see [KyberwareConfig.sdkKey].
         */
        @JvmStatic
        public fun builder(endpoint: String, sdkKey: String): Builder = Builder(endpoint, sdkKey)
    }
}

/**
 * Kotlin shorthand for [KyberwareConfig.Builder].
 *
 * ```
 * Kyberware.initialize(this, kyberwareConfig("https://links.example.sk", "kybsdk_…") {
 *     linkHosts(setOf("links.example.sk"))
 *     consent(KyberwareConsent.denied())
 *     logLevel(KyberwareLogLevel.INFO)
 * })
 * ```
 *
 * @param endpoint see [KyberwareConfig.endpoint].
 * @param sdkKey see [KyberwareConfig.sdkKey].
 * @param configure builder customisation.
 */
public fun kyberwareConfig(
    endpoint: String,
    sdkKey: String,
    configure: KyberwareConfig.Builder.() -> Unit = {},
): KyberwareConfig = KyberwareConfig.Builder(endpoint, sdkKey).apply(configure).build()
