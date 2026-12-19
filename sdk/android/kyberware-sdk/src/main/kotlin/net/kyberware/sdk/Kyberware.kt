package net.kyberware.sdk

import android.app.Activity
import android.app.Application
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineExceptionHandler
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import net.kyberware.sdk.internal.AppLinkHandler
import net.kyberware.sdk.internal.ClaimCode
import net.kyberware.sdk.internal.Clock
import net.kyberware.sdk.internal.KyberwareApi
import net.kyberware.sdk.internal.EventBatch
import net.kyberware.sdk.internal.EventQueue
import net.kyberware.sdk.internal.InstallIdStore
import net.kyberware.sdk.internal.InstallReferrerReader
import net.kyberware.sdk.internal.PLATFORM_ANDROID
import net.kyberware.sdk.internal.ResolveLinkRequest
import net.kyberware.sdk.internal.SdkLog
import net.kyberware.sdk.internal.SignalsWire
import net.kyberware.sdk.internal.StateStore
import java.io.File
import java.io.IOException
import java.util.Locale
import java.util.TimeZone

/**
 * The Kyberware Android SDK.
 *
 * ```
 * // Application.onCreate
 * Kyberware.initialize(this, kyberwareConfig("https://links.example.sk", "kybsdk_…"))
 *
 * // First screen. Every later launch gets the stored answer back, so route on a match once.
 * lifecycleScope.launch {
 *     val delivered = Kyberware.shared.cachedLink?.matched == true
 *     val link = Kyberware.resolve()
 *     if (!delivered && link.isDeterministic) navigateTo(link.link?.deeplinkPath)
 * }
 * ```
 *
 * The process wide entry point. Every call forwards to the [KyberwareClient] created by [initialize];
 * hold on to that client instead when you prefer injecting it. The SDK reads no clipboard, asks
 * for no advertising identifier and computes no fingerprint: its inputs are
 * the Play Install Referrer, App Link opens, and the evidence the application hands it.
 */
public object Kyberware {
    /** Version of this SDK, as reported in the `User-Agent` of every request. */
    public const val VERSION: String = BuildConfig.SDK_VERSION

    @Volatile
    private var client: KyberwareClient? = null

    /**
     * Creates the shared client. Call it once, from `Application.onCreate`. Calling it again
     * returns the existing client and ignores the new configuration.
     *
     * @param context any context; the application context is retained.
     * @param config the configuration, built with [KyberwareConfig.Builder] or [kyberwareConfig].
     * @return the shared client.
     */
    @JvmStatic
    public fun initialize(context: Context, config: KyberwareConfig): KyberwareClient {
        client?.let { existing ->
            existing.log.warn("Kyberware.initialize called twice; the first configuration stays in effect")
            return existing
        }
        synchronized(this) {
            client?.let { return it }
            val created = KyberwareClient.create(context.applicationContext, config)
            client = created
            return created
        }
    }

    /** Whether [initialize] has been called. */
    @JvmStatic
    public val isInitialized: Boolean
        get() = client != null

    /**
     * The shared client.
     *
     * @throws KyberwareException.Configuration before [initialize] was called.
     */
    @JvmStatic
    public val shared: KyberwareClient
        get() = client ?: throw KyberwareException.Configuration("Kyberware.initialize(context, config) must be called first")

    /** See [KyberwareClient.installId]. */
    @JvmStatic
    public val installId: String
        get() = shared.installId

    /** See [KyberwareClient.resolve]. */
    public suspend fun resolve(options: ResolveOptions = ResolveOptions.NONE): DeferredLink = shared.resolve(options)

    /** See [KyberwareClient.resolve]. */
    @JvmStatic
    public fun resolve(options: ResolveOptions, callback: KyberwareCallback<DeferredLink>) {
        shared.resolve(options, callback)
    }

    /** See [KyberwareClient.resolve]. */
    @JvmStatic
    public fun resolve(callback: KyberwareCallback<DeferredLink>) {
        shared.resolve(ResolveOptions.NONE, callback)
    }

    /** See [KyberwareClient.trackEvent]. */
    @JvmStatic
    public fun trackEvent(event: KyberwareEvent) {
        shared.trackEvent(event)
    }

    /** See [KyberwareClient.handleIntent]. */
    @JvmStatic
    public fun handleIntent(intent: Intent?): AppLinkOpen? = shared.handleIntent(intent)

    /** See [KyberwareClient.resolveLink]. */
    public suspend fun resolveLink(open: AppLinkOpen): DeferredLink = shared.resolveLink(open)

    /** See [KyberwareClient.resolveLink]. */
    @JvmStatic
    public fun resolveLink(open: AppLinkOpen, callback: KyberwareCallback<DeferredLink>) {
        shared.resolveLink(open, callback)
    }

    /** See [KyberwareClient.setConsent]. */
    @JvmStatic
    public fun setConsent(consent: KyberwareConsent) {
        shared.setConsent(consent)
    }

    /** See [KyberwareClient.flush]. */
    @JvmStatic
    public fun flush() {
        shared.flush()
    }
}

/**
 * The SDK proper. Obtain it from [Kyberware.initialize]; everything on [Kyberware] forwards here.
 *
 * Threading: every method may be called from any thread. Suspending functions do their I/O on
 * [Dispatchers.IO]; [KyberwareCallback] results are delivered on the main thread.
 *
 * @property config the configuration in effect.
 */
public class KyberwareClient internal constructor(
    private val application: Context,
    public val config: KyberwareConfig,
    /** Host application version as sent in `app_version`. */
    public val appVersion: String?,
    internal val log: SdkLog,
    private val installIdStore: InstallIdStore,
    private val state: StateStore,
    private val api: KyberwareApi,
    private val queue: EventQueue,
    private val referrerReader: InstallReferrerReader,
    private val scope: CoroutineScope,
    private val clock: Clock,
) {
    private val appLinkHandler = AppLinkHandler(
        enqueue = { enqueueGated(it) },
        log = log,
        linkHosts = config.linkHosts,
    )
    private val resolveLock = Mutex()
    private val mainHandler: Handler? = try {
        Looper.getMainLooper()?.let { Handler(it) }
    } catch (_: RuntimeException) {
        null
    }

    /**
     * The identifier of this installation: a random UUID minted once, persisted, never derived
     * from the device. Hand it to your backend when you call the engine's deletion endpoint on a
     * user's behalf.
     */
    public val installId: String
        get() = installIdStore.getOrCreate()

    /**
     * The consent in effect: the recorded decision when there is one, otherwise
     * [KyberwareConfig.consent].
     */
    @Volatile
    public var consent: KyberwareConsent = state.consent() ?: stampIfOptedIn(config.consent, clock)
        private set

    /** The cached resolve answer, without any request. `null` until the first resolve completes. */
    public val cachedLink: DeferredLink?
        get() = state.cachedResolve()?.link

    private val osVersion: String? = Build.VERSION.RELEASE?.takeIf { it.isNotBlank() }

    /**
     * Recovers the click that led to this installation (`POST /v1/resolve`).
     *
     * The first call reads the Play Install Referrer once (S1), sends it with the platform,
     * versions, consent and any evidence in [options], and persists the answer. Later calls
     * return that answer without a request, with two exceptions: a non final answer
     * whose [DeferredLink.expiresIn] has elapsed, and a call carrying new evidence
     * ([ResolveOptions.hasExplicitEvidence]) while the stored answer is not deterministic. An
     * organic installation is not a failure: the engine answers [MatchType.NONE].
     * Because a match comes back on every later call, route on it only when [cachedLink] was
     * not already a match before the call.
     *
     * @param options extra evidence: a claim code the user typed (S3) or a login key (S2).
     * @return the answer. Check [DeferredLink.isDeterministic] before acting irreversibly.
     * @throws KyberwareException.InvalidArgument for a malformed claim code.
     * @throws KyberwareException on network, timeout, HTTP and malformed body failures. The cached
     * answer, when there is one, stays available through [cachedLink].
     */
    public suspend fun resolve(options: ResolveOptions = ResolveOptions.NONE): DeferredLink {
        val evidence = normalise(options)
        return resolveLock.withLock {
            val cached = state.cachedResolve()
            if (cached != null && !cached.needsRequest(evidence, clock.nowMillis())) {
                log.debug("resolve answered from cache: ${cached.link.matchType.wireName}")
                afterResolve()
                return@withLock cached.link
            }
            val (link, referrerOutcome) = withContext(Dispatchers.IO) {
                // Without attribution consent the engine links nothing, so the referrer is not
                // even read: it is read when a resolve with consent goes out.
                val outcome = if (consent.attribution) referrerReader.readOnce() else null
                val request = api.resolveRequest(
                    installId = installId,
                    appVersion = appVersion,
                    osVersion = osVersion,
                    referrer = outcome?.referrer,
                    options = evidence,
                    consent = consent,
                )
                api.resolve(request) to outcome
            }
            val toSave = if (
                !link.matched &&
                link.isFinal &&
                referrerOutcome != null &&
                !referrerOutcome.status.isTerminal &&
                !evidence.hasExplicitEvidence
            ) {
                link.copy(expiresIn = TRANSIENT_REFERRER_RETRY_SECONDS)
            } else {
                link
            }
            state.saveResolve(toSave, clock.nowMillis())
            log.info("resolved: match_type=${toSave.matchType.wireName} confidence=${toSave.confidence}")
            afterResolve()
            toSave
        }
    }

    /**
     * Java friendly [resolve]. Exactly one callback method is invoked, on the main thread.
     *
     * @param options extra evidence; [ResolveOptions.NONE] for the plain first launch resolve.
     * @param callback receives the answer or the failure.
     */
    @JvmOverloads
    public fun resolve(options: ResolveOptions = ResolveOptions.NONE, callback: KyberwareCallback<DeferredLink>) {
        scope.launch {
            val outcome = try {
                Result.success(resolve(options))
            } catch (e: KyberwareException) {
                Result.failure(e)
            } catch (e: RuntimeException) {
                Result.failure(KyberwareException.Internal("resolve failed unexpectedly", e))
            }
            onMain {
                outcome.fold(
                    onSuccess = { callback.onSuccess(it) },
                    onFailure = { callback.onFailure(it as KyberwareException) },
                )
            }
        }
    }

    /**
     * Buffers an event for `POST /v1/events`. Events are batched and delivered
     * [KyberwareConfig.flushDelayMillis] later, survive process death and are retried offline.
     *
     * Behavioural events are dropped here, not buffered, while [KyberwareConsent.analytics] is `false`
     * and [KyberwareConfig.requireAnalyticsConsentForEvents] is on. [KyberwareEventType.LINK_OPEN] is exempt.
     * Never throws.
     *
     * @param event the event, built with the factories on [KyberwareEvent].
     */
    public fun trackEvent(event: KyberwareEvent) {
        enqueueGated(event)
    }

    /** Alias of [trackEvent]. */
    public fun track(event: KyberwareEvent) {
        enqueueGated(event)
    }

    /**
     * Reports an App Link open. With [KyberwareConfig.autoReportOpens] the SDK calls this for
     * every resumed activity; call it yourself from `onCreate` and `onNewIntent` otherwise, and
     * in any case call `setIntent(intent)` in `onNewIntent` so the resumed activity carries the
     * new link. Each intent is reported once however often it is handed in.
     *
     * The returned [AppLinkOpen.url] is untrusted input even though the operating system
     * delivered it: validate it with a [DeepLinkAllowlist] before navigating.
     *
     * @param intent the activity's intent, or `null`.
     * @return the open, or `null` when the intent does not carry an `http(s)` link.
     */
    public fun handleIntent(intent: Intent?): AppLinkOpen? = appLinkHandler.handle(intent)

    /**
     * Resolves the screen a short link the app was opened with should lead to
     * (`POST /v1/resolve-link`).
     *
     * A verified App Link opens the app with the short URL itself — `https://go.example.com/AbC12345`
     * — which does not say which screen to show. This asks the engine: the answer has
     * [MatchType.DIRECT_OPEN], confidence 1.0 and the link's [DeferredLink.deeplinkPath] after the
     * link's routing rules were applied for Android. Call it with the [AppLinkOpen] that
     * [handleIntent] returned; [handleIntent] already reported the open, and this call records
     * nothing, so an open is never counted twice.
     *
     * @param open the open returned by [handleIntent].
     * @return the answer; `matched` is `false` when the URL names no link of this app's tenant.
     * @throws KyberwareException on network, timeout, HTTP and malformed body failures.
     */
    public suspend fun resolveLink(open: AppLinkOpen): DeferredLink = withContext(Dispatchers.IO) {
        api.resolveLink(
            ResolveLinkRequest(
                url = open.reportedUrl,
                installId = installId,
                platform = PLATFORM_ANDROID,
                appVersion = appVersion,
            ),
        )
    }

    /**
     * Java friendly [resolveLink]. Exactly one callback method is invoked, on the main thread.
     *
     * @param open the open returned by [handleIntent].
     * @param callback receives the answer or the failure.
     */
    public fun resolveLink(open: AppLinkOpen, callback: KyberwareCallback<DeferredLink>) {
        scope.launch {
            val outcome = try {
                Result.success(resolveLink(open))
            } catch (e: CancellationException) {
                throw e
            } catch (e: KyberwareException) {
                Result.failure(e)
            } catch (e: RuntimeException) {
                Result.failure(KyberwareException.Internal("resolveLink failed unexpectedly", e))
            }
            onMain {
                outcome.fold(
                    onSuccess = { callback.onSuccess(it) },
                    onFailure = { callback.onFailure(it as KyberwareException) },
                )
            }
        }
    }

    /**
     * Records the user's decision. The decision is persisted, sent with the next
     * resolve request as its `consent` member, and gates device signals and behavioural events
     * from now on. It never triggers a new resolve on its own: a final answer stays final.
     *
     * @param consent the decision. A missing [KyberwareConsent.timestampMillis] is stamped with now.
     */
    public fun setConsent(consent: KyberwareConsent) {
        val stamped = if (consent.timestampMillis == null) consent.copy(timestampMillis = clock.nowMillis()) else consent
        val previous = this.consent
        state.saveConsent(stamped)
        this.consent = stamped
        log.info("consent recorded: analytics=${stamped.analytics} attribution=${stamped.attribution}")
        if (config.requireAnalyticsConsentForEvents && previous.analytics && !stamped.analytics) {
            queue.clearBehavioural()
        }
        if (stamped.attribution && (!previous.attribution || !previous.isRecorded)) forgetUnmatchedAnswer()
        if (stamped.analytics && state.isResolveDone) emitFirstOpenOnce()
    }

    /**
     * A resolve made before attribution consent was recorded answers `none` with reason
     * `consent_missing` and a non-final `expires_in`: the engine could not link the click, not
     * because there was none. Once consent arrives that answer is stale, so it is dropped and the
     * next [resolve] - the next launch, in the documented integration - asks again.
     */
    private fun forgetUnmatchedAnswer() {
        val cached = state.cachedResolve() ?: return
        if (cached.link.matched || cached.link.isFinal) return
        state.clearResolve()
        log.info("cached unmatched answer dropped: attribution consent was recorded after it")
    }

    /** Sends every buffered event now instead of waiting for the flush delay. Never throws. */
    public fun flush() {
        queue.flush()
    }

    // -------------------------------------------------------------------------------------------
    // Internals
    // -------------------------------------------------------------------------------------------

    private fun normalise(options: ResolveOptions): ResolveOptions {
        val raw = options.claimCode ?: return options
        val code = ClaimCode.normalize(raw)
        if (!ClaimCode.isWellFormed(code)) {
            throw KyberwareException.InvalidArgument(
                "claim code must be ${ClaimCode.LENGTH} characters from the alphabet ${ClaimCode.ALPHABET}",
            )
        }
        return ResolveOptions(claimCode = code, loginKey = options.loginKey)
    }

    private fun afterResolve() {
        emitFirstOpenOnce()
    }

    /** Queues `first_open` once per installation; a consent drop leaves it for a later chance. */
    private fun emitFirstOpenOnce() {
        if (state.isFirstOpenTracked) return
        if (enqueueGated(KyberwareEvent.firstOpen())) state.isFirstOpenTracked = true
    }

    /** Applies the consent gate and buffers the event. Returns whether it was buffered. */
    private fun enqueueGated(event: KyberwareEvent): Boolean {
        if (config.requireAnalyticsConsentForEvents && event.type.requiresAnalyticsConsent && !consent.analytics) {
            log.debug("${event.type.wireName} dropped: no analytics consent")
            return false
        }
        queue.enqueue(event)
        return true
    }

    private fun onMain(block: () -> Unit) {
        val handler = mainHandler
        if (handler == null || Looper.myLooper() == handler.looper) {
            block()
        } else {
            handler.post { block() }
        }
    }

    /** Observes activities so App Link opens are reported without any call from the host. */
    private inner class OpenReporter : Application.ActivityLifecycleCallbacks {
        override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) {
            if (savedInstanceState == null) {
                handleIntent(activity.intent)
            } else {
                appLinkHandler.markReported(activity.intent)
            }
        }

        override fun onActivityResumed(activity: Activity) {
            handleIntent(activity.intent)
        }

        override fun onActivityStarted(activity: Activity) = Unit

        override fun onActivityPaused(activity: Activity) = Unit

        override fun onActivityStopped(activity: Activity) = Unit

        override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) = Unit

        override fun onActivityDestroyed(activity: Activity) = Unit
    }

    internal companion object {
        private const val MILLIS_PER_MINUTE = 60_000
        private const val QUEUE_DIRECTORY = "net.kyberware.sdk"
        private const val INSTALL_MARKER = "net.kyberware.sdk.installed"
        private const val TRANSIENT_REFERRER_RETRY_SECONDS = 300

        private fun stampIfOptedIn(consent: KyberwareConsent, clock: Clock): KyberwareConsent =
            if (consent.timestampMillis == null && (consent.analytics || consent.attribution)) {
                consent.copy(timestampMillis = clock.nowMillis())
            } else {
                consent
            }

        /** Wires the client together. */
        fun create(application: Context, config: KyberwareConfig): KyberwareClient {
            val log = SdkLog(config.logLevel, config.logger ?: AndroidKyberwareLogger)
            val clock = Clock.SYSTEM
            val scope = CoroutineScope(
                SupervisorJob() + Dispatchers.IO + CoroutineExceptionHandler { _, e -> log.error("unhandled SDK failure", e) },
            )
            val installIdStore = InstallIdStore.open(application, log)
            val state = StateStore(application.getSharedPreferences(StateStore.FILE, Context.MODE_PRIVATE))
            if (claimInstallMarker(application, log)) {
                // First process of this installation on this device. Auto Backup may have restored
                // another installation's id, cached answer and consent; none of them belong here.
                installIdStore.clear()
                state.clear()
            }
            val appVersion = config.appVersion ?: readAppVersion(application)
            val api = KyberwareApi(config, signalsProvider = { collectSignals(application, clock) }, log = log)
            val installId = installIdStore.getOrCreate()
            val queue = EventQueue(
                // Never backed up, so a restore cannot replay another installation's events.
                directory = File(application.noBackupFilesDir, QUEUE_DIRECTORY),
                maxSize = config.maxQueueSize,
                flushDelayMillis = config.flushDelayMillis,
                sender = { batch ->
                    api.sendEvents(
                        EventBatch(installId = installId, platform = PLATFORM_ANDROID, appVersion = appVersion, events = batch),
                    )
                },
                scope = scope,
                log = log,
                clock = clock,
            )
            val referrerReader = InstallReferrerReader(application, state, config.referrerTimeoutMillis, log)
            val client = KyberwareClient(
                application, config, appVersion, log, installIdStore, state, api, queue, referrerReader, scope, clock,
            )
            if (config.autoReportOpens) {
                val app = application as? Application
                if (app != null) {
                    app.registerActivityLifecycleCallbacks(client.OpenReporter())
                } else {
                    log.warn("autoReportOpens needs an Application context; call handleIntent yourself")
                }
            }
            if (queue.size > 0) queue.flush()
            log.info("initialised v${Kyberware.VERSION} against ${config.endpoint}")
            return client
        }

        /**
         * Coarse device signals for `DeviceSignalsDto`: the UI language, the screen size in
         * pixels, the UTC offset in minutes and the model name. Each is shared by millions of
         * devices; nothing is hashed or combined. Invoked by [KyberwareApi] only when the operator and
         * the user both opted in.
         */
        fun collectSignals(application: Context, clock: Clock): SignalsWire {
            val metrics = try {
                application.resources.displayMetrics
            } catch (_: RuntimeException) {
                null
            }
            val offsetMinutes = TimeZone.getDefault().getOffset(clock.nowMillis()) / MILLIS_PER_MINUTE
            return SignalsWire(
                language = Locale.getDefault().toLanguageTag().takeIf { it.isNotBlank() && it != "und" },
                screen = metrics?.let { "${it.widthPixels}x${it.heightPixels}" },
                tzOffset = offsetMinutes,
                deviceModel = Build.MODEL?.takeIf { it.isNotBlank() },
            )
        }

        /**
         * Creates the install marker and returns `true` when it was missing. The marker lives in
         * `noBackupFilesDir`, which Auto Backup and device transfer never copy, so it is missing
         * after a fresh install and after a restore, while the SharedPreferences holding the
         * install id and the state may have been restored. A marker that cannot be written
         * returns `false`, so a broken disk does not rotate the install id on every launch.
         */
        private fun claimInstallMarker(application: Context, log: SdkLog): Boolean = try {
            val marker = File(application.noBackupFilesDir, INSTALL_MARKER)
            !marker.exists() && marker.createNewFile()
        } catch (e: IOException) {
            log.warn("install marker could not be written", e)
            false
        } catch (e: SecurityException) {
            log.warn("install marker could not be written", e)
            false
        }

        private fun readAppVersion(context: Context): String? = try {
            val pm = context.packageManager
            val info = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                pm.getPackageInfo(context.packageName, PackageManager.PackageInfoFlags.of(0))
            } else {
                @Suppress("DEPRECATION")
                pm.getPackageInfo(context.packageName, 0)
            }
            info.versionName?.takeIf { it.isNotBlank() }
        } catch (_: PackageManager.NameNotFoundException) {
            null
        } catch (_: RuntimeException) {
            null
        }
    }
}
