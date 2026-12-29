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
import net.kyberware.sdk.internal.ReferrerOutcome
import net.kyberware.sdk.internal.ReferrerSource
import net.kyberware.sdk.internal.ResolveLinkRequest
import net.kyberware.sdk.internal.SdkLock
import net.kyberware.sdk.internal.SdkLog
import net.kyberware.sdk.internal.SignalsWire
import net.kyberware.sdk.internal.StateStore
import java.io.File
import java.io.IOException
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.atomic.AtomicBoolean

/**
 * The Kyberware Android SDK.
 *
 * ```
 * // Application.onCreate
 * Kyberware.initialize(this, kyberwareConfig("https://links.example.sk", "kybsdk_…") {
 *     linkHosts(setOf("links.example.sk"))
 * })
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

    /** Held while a client is created or its data is deleted, so the two never work on the same files at once. */
    private val lock = SdkLock()

    /** The log of the newest client. It stays after [deleteLocalData], because the application can go on with its calls. */
    @Volatile
    private var log = SdkLog(KyberwareLogLevel.WARN, AndroidKyberwareLogger)

    /**
     * For [handleIntent] while the SDK does not run: it knows the hosts of the newest configuration, and it reports nothing.
     * `null` before the first configuration of this process.
     */
    @Volatile
    internal var linkHandlerWithoutClient: AppLinkHandler? = null
        private set

    private val hasWarned = AtomicBoolean()

    /** The client, or `null` with one warning: for the calls that must not end an application whose user withdrew. */
    private fun clientOrWarning(): KyberwareClient? {
        client?.let { return it }
        if (!hasWarned.getAndSet(true)) {
            log.warn("the SDK does not run: it reports no event and no App Link open until Kyberware.initialize(context, config)")
        }
        return null
    }

    private fun notRunning() = KyberwareException.Configuration("Kyberware.initialize(context, config) must be called first")

    /**
     * Creates the shared client. Call it once, from `Application.onCreate`. Calling it again
     * returns the existing client and ignores the new configuration.
     *
     * In an application with more than one process, call it only in the main process. Each process would have its own copy
     * of the consent decision, and would not see a withdrawal in a different one.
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
        lock.withLock {
            client?.let { return it }
            val created = KyberwareClient.create(context.applicationContext, config)
            client = created
            log = created.log
            linkHandlerWithoutClient = AppLinkHandler(enqueue = { false }, log = created.log, linkHosts = config.linkHosts)
            hasWarned.set(false)
            return created
        }
    }

    /** Whether the SDK runs: after [initialize], until [deleteLocalData]. */
    @JvmStatic
    public val isInitialized: Boolean
        get() = client != null

    /**
     * The shared client.
     *
     * @throws KyberwareException.Configuration before [initialize], and after [deleteLocalData].
     */
    @JvmStatic
    public val shared: KyberwareClient
        get() = client ?: throw notRunning()

    /** See [KyberwareClient.installId]. */
    @JvmStatic
    public val installId: String
        get() = shared.installId

    /** See [KyberwareClient.resolve]. */
    public suspend fun resolve(options: ResolveOptions = ResolveOptions.NONE): DeferredLink = shared.resolve(options)

    /** See [KyberwareClient.resolve]. While the SDK does not run, the callback gets a [KyberwareException.Configuration]. */
    @JvmStatic
    public fun resolve(options: ResolveOptions, callback: KyberwareCallback<DeferredLink>) {
        val running = client ?: return onMain { callback.onFailure(notRunning()) }
        running.resolve(options, callback)
    }

    /** See [KyberwareClient.resolve]. While the SDK does not run, the callback gets a [KyberwareException.Configuration]. */
    @JvmStatic
    public fun resolve(callback: KyberwareCallback<DeferredLink>) {
        resolve(ResolveOptions.NONE, callback)
    }

    /** See [KyberwareClient.track]. While the SDK does not run, it drops the event. */
    @JvmStatic
    public fun track(event: KyberwareEvent) {
        clientOrWarning()?.track(event)
    }

    /** The name of [track] before 1.0.0-b1. */
    @Deprecated("Use track(event), the name in each SDK.", ReplaceWith("track(event)"))
    @JvmStatic
    public fun trackEvent(event: KyberwareEvent) {
        track(event)
    }

    /**
     * See [KyberwareClient.handleIntent]. After [deleteLocalData], it returns the link without a report, so that the
     * application can still open the screen. [KyberwareConfig.linkHosts] of the last configuration stay in force.
     *
     * Before the first [initialize] of a process, it returns `null`, because it does not know these hosts. If your app
     * starts the SDK only after the user agrees, read `intent.data` yourself until then, and check it with a
     * [DeepLinkAllowlist].
     */
    @JvmStatic
    public fun handleIntent(intent: Intent?): AppLinkOpen? {
        val running = clientOrWarning() ?: return linkHandlerWithoutClient?.handle(intent)
        return running.handleIntent(intent)
    }

    /** See [KyberwareClient.resolveLink]. */
    public suspend fun resolveLink(open: AppLinkOpen): DeferredLink = shared.resolveLink(open)

    /** See [KyberwareClient.resolveLink]. While the SDK does not run, the callback gets a [KyberwareException.Configuration]. */
    @JvmStatic
    public fun resolveLink(open: AppLinkOpen, callback: KyberwareCallback<DeferredLink>) {
        val running = client ?: return onMain { callback.onFailure(notRunning()) }
        running.resolveLink(open, callback)
    }

    /**
     * See [KyberwareClient.setConsent].
     *
     * @throws KyberwareException.Configuration while the SDK does not run, because it cannot keep the decision then.
     */
    @JvmStatic
    public fun setConsent(consent: KyberwareConsent) {
        shared.setConsent(consent)
    }

    /** See [KyberwareClient.flush]. While the SDK does not run, it does nothing. */
    @JvmStatic
    public fun flush() {
        clientOrWarning()?.flush()
    }

    /**
     * Stops the SDK and deletes everything that it keeps on this device: the installation ID, the consent
     * decision, the answer of [resolve], the Install Referrer, and the events that are not sent yet.
     *
     * Call it when the user withdraws a consent that your app needs for the installation ID. It also works when
     * [initialize] was not called in this process. It deletes nothing on the server: if your backend erases the
     * data of the installation there, read [installId] first. A [resolve] that runs in the meantime answers
     * without a match.
     *
     * After it, the SDK does not run and [isInitialized] is `false`. [initialize] starts it again as a new
     * installation. Until then:
     * - [track] and [flush] do nothing, and [handleIntent] returns the link without a report, still only for the hosts
     *   in [KyberwareConfig.linkHosts]. They never throw, so your app can go on with these calls.
     * - [resolve], [resolveLink], [setConsent], [installId] and [shared] throw a [KyberwareException.Configuration].
     *   A call with a [KyberwareCallback] gives this exception to the callback.
     *
     * A [KyberwareClient] from before this call stays closed, also after the next [initialize]. Use the client that
     * [initialize] returns then.
     *
     * @param context any context of the application.
     */
    @JvmStatic
    public fun deleteLocalData(context: Context) {
        lock.withLock {
            client?.close()
            client = null
            if (!KyberwareClient.deleteLocalData(context.applicationContext)) {
                log.error("deleteLocalData: some data of the SDK could not be deleted")
            }
        }
    }
}

/** Runs [block] on the main thread, but never before the call that is running there has returned. */
private fun onMain(block: () -> Unit) {
    val main = try {
        Looper.getMainLooper()
    } catch (_: RuntimeException) {
        null
    }
    if (main == null) block() else Handler(main).post { block() }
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
    installIdStore: InstallIdStore,
    private val state: StateStore,
    private val api: KyberwareApi,
    private val queue: EventQueue,
    private val referrerSource: ReferrerSource,
    /** Where the calls with a [KyberwareCallback] run. The queue has a scope of its own. */
    private val scope: CoroutineScope,
    private val clock: Clock,
) {
    private val appLinkHandler = AppLinkHandler(
        enqueue = { enqueueGated(it) },
        log = log,
        linkHosts = config.linkHosts,
    )
    private val resolveLock = Mutex()

    /** Guards the consent and everything that depends on it: the stored answer, the referrer and the event gate. */
    private val consentLock = SdkLock()

    /** Grows when the attribution consent is given or withdrawn, so a running resolve can see that it is outdated. */
    private var attributionChanges = 0

    @Volatile
    private var closed = false
    private val hasWarned = AtomicBoolean()
    private val openReporter = OpenReporter()

    /**
     * The identifier of this installation: a random UUID minted once, persisted, never derived
     * from the device. It does not depend on the consent, and a withdrawal does not change it. Hand it to your
     * backend when you call the engine's deletion endpoint on a user's behalf.
     */
    public val installId: String = installIdStore.getOrCreate()

    /**
     * The consent in effect: the recorded decision when there is one, otherwise
     * [KyberwareConfig.consent].
     */
    @Volatile
    public var consent: KyberwareConsent = state.consent() ?: stampIfOptedIn(config.consent, clock)
        private set

    /**
     * The cached resolve answer, without any request. `null` until a [resolve] has returned it, and again when the user
     * gave the attribution consent after it, or withdrew this consent and the answer was a match. Also `null` after
     * [Kyberware.deleteLocalData].
     */
    public val cachedLink: DeferredLink?
        // The preferences of a deleted file keep their values in memory.
        get() = if (closed || state.isAnswerNew) null else state.cachedResolve()?.link

    private val osVersion: String? = Build.VERSION.RELEASE?.takeIf { it.isNotBlank() }

    init {
        // An earlier start can have had a different decision: the app passes it with the configuration and never calls
        // setConsent, or the process ended in the middle of a withdrawal.
        state.applyConsent(consent)
        // On a full disk, the file still has what this deleted in memory. A stored decision is worth more: with it, no later
        // start gives a match out, and the next write that works removes the match.
        if (!consent.attribution && !state.isWritten && state.consent() == null) replaceStateFile()
        clearEventsWithoutConsent()
    }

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
     * not already a match before the call. After the user withdraws the attribution consent and agrees again, the same
     * match comes back while [cachedLink] is `null`. If your app must not act two times on one match, keep a note of
     * your own.
     *
     * Without the attribution consent, the answer has no match and is not final, and neither the referrer nor the
     * evidence in [options] is sent. The answer is the same when this consent changes while the request runs: call
     * [resolve] again after the user agrees.
     *
     * @param options extra evidence: a claim code the user typed (S3) or a login key (S2).
     * @return the answer. Check [DeferredLink.isDeterministic] before acting irreversibly.
     * @throws KyberwareException.InvalidArgument for a malformed claim code.
     * @throws KyberwareException.Configuration after [Kyberware.deleteLocalData].
     * @throws KyberwareException on network, timeout, HTTP and malformed body failures. The cached
     * answer, when there is one, stays available through [cachedLink].
     */
    public suspend fun resolve(options: ResolveOptions = ResolveOptions.NONE): DeferredLink {
        val given = normalise(options)
        return resolveLock.withLock {
            val link = withContext(Dispatchers.IO) {
                val start = begin(given)
                val answer = if (start.cached != null) {
                    log.debug("resolve answered from cache: ${start.cached.matchType.wireName}")
                    start.cached
                } else {
                    keep(ask(start), start).also {
                        log.info("resolved: match_type=${it.matchType.wireName} confidence=${it.confidence}")
                    }
                }
                emitFirstOpenOnce()
                answer
            }
            // A caller that was cancelled in the meantime does not get here.
            consentLock.withLock { if (!closed && state.isAnswerNew) state.markAnswerDelivered() }
            link
        }
    }

    /** What a resolve starts with: the consent in force, the evidence that it permits, and an answer that needs no request. */
    private class ResolveStart(
        val consent: KyberwareConsent,
        val changes: Int,
        val evidence: ResolveOptions,
        val cached: DeferredLink?,
    )

    private fun begin(given: ResolveOptions): ResolveStart {
        val start = consentLock.withLock {
            checkOpen()
            // Without attribution consent, a claim code or a login key is no evidence, and it is not sent.
            val evidence = if (consent.attribution) given else ResolveOptions.NONE
            val stored = state.cachedResolve()?.takeUnless { it.needsRequest(evidence, clock.nowMillis()) }
            ResolveStart(consent, attributionChanges, evidence, stored?.let { permitted(it.link, consent) })
        }
        if (given.hasExplicitEvidence && !start.consent.attribution) {
            log.warn("resolve: no attribution consent, so the claim code or the login key is not sent")
        }
        return start
    }

    /**
     * What the application gets for an answer. Without attribution consent it is always the same: no match, because the
     * engine can still have one from before a withdrawal, and not final, because the user can agree later.
     */
    private fun permitted(answer: DeferredLink, consent: KyberwareConsent): DeferredLink =
        if (consent.attribution) answer else NO_MATCH

    private fun checkOpen() {
        if (closed) throw KyberwareException.Configuration("the data of the SDK was deleted; call Kyberware.initialize again")
    }

    /** Sends the request, or returns `null` when the consent changed before it was ready. */
    private suspend fun ask(start: ResolveStart): DeferredLink? {
        // Without attribution consent the engine links nothing, so the referrer is not even read: it is read when a
        // resolve with consent goes out.
        val outcome = if (start.consent.attribution) referrer(start) else null
        if (!isCurrent(start)) return null
        val answer = api.resolve(
            api.resolveRequest(
                installId = installId,
                appVersion = appVersion,
                osVersion = osVersion,
                referrer = outcome?.referrer,
                options = start.evidence,
                consent = start.consent,
            ),
        )
        val worthASecondTry = !answer.matched && answer.isFinal && outcome != null && !outcome.status.isTerminal
        return if (worthASecondTry && !start.evidence.hasExplicitEvidence) {
            answer.copy(expiresIn = TRANSIENT_REFERRER_RETRY_SECONDS)
        } else {
            answer
        }
    }

    private suspend fun referrer(start: ResolveStart): ReferrerOutcome {
        state.referrerOutcome()?.takeIf { it.status.isTerminal }?.let { return it }
        val outcome = referrerSource.read()
        consentLock.withLock { if (start.changes == attributionChanges) state.saveReferrerOutcome(outcome) }
        return outcome
    }

    private fun isCurrent(start: ResolveStart): Boolean = consentLock.withLock { start.changes == attributionChanges }

    /**
     * Stores the answer and returns what the application gets. When the consent changed while the request ran, nothing is
     * stored, so the next resolve asks again under the consent that is then in force.
     */
    private fun keep(answer: DeferredLink?, start: ResolveStart): DeferredLink = consentLock.withLock {
        if (answer == null || start.changes != attributionChanges) return NO_MATCH
        val link = permitted(answer, start.consent)
        // An answer without a match is stored as it came: when the engine says that it is final, no later start asks again.
        state.saveResolve(if (answer.matched) link else answer, clock.nowMillis(), withConsent = start.consent.attribution)
        link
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
     * After [Kyberware.deleteLocalData], each event is dropped. Never throws.
     *
     * @param event the event, built with the factories on [KyberwareEvent].
     */
    public fun track(event: KyberwareEvent) {
        if (closed) warnClosed()
        enqueueGated(event)
    }

    /** The name of [track] before 1.0.0-b1. */
    @Deprecated("Use track(event), the name in each SDK.", ReplaceWith("track(event)"))
    public fun trackEvent(event: KyberwareEvent) {
        track(event)
    }

    /**
     * Reports an App Link open. With [KyberwareConfig.autoReportOpens] the SDK calls this for
     * every resumed activity; call it yourself from `onCreate` and `onNewIntent` otherwise, and
     * in any case call `setIntent(intent)` in `onNewIntent` so the resumed activity carries the
     * new link. Each intent is reported once however often it is handed in.
     *
     * The SDK reports and returns only an `https` link on one of the hosts in [KyberwareConfig.linkHosts]. If your app also
     * opens other links, for example of your website, read `intent.data` for them, and check it with a [DeepLinkAllowlist].
     *
     * The returned [AppLinkOpen.url] is untrusted input even though the operating system
     * delivered it: validate it with a [DeepLinkAllowlist] before navigating.
     *
     * @param intent the activity's intent, or `null`.
     * @return the open, or `null` when the intent does not carry such a link.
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
     * @throws KyberwareException.Configuration after [Kyberware.deleteLocalData].
     * @throws KyberwareException on network, timeout, HTTP and malformed body failures.
     */
    public suspend fun resolveLink(open: AppLinkOpen): DeferredLink = withContext(Dispatchers.IO) {
        consentLock.withLock { checkOpen() }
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
     * Records the user's decision. The decision is persisted, sent with the next resolve request as its `consent`
     * member, and in force when this call returns. It never triggers a resolve on its own.
     *
     * - Without the attribution consent, the SDK deletes a stored match and the Install Referrer. [resolve] then
     *   answers without a match. After the user agrees again, the next [resolve] asks the engine, which can still have
     *   the match.
     * - Without the analytics consent, the SDK deletes the behavioural events that are not sent yet.
     *
     * Nothing is deleted on the server.
     *
     * After [Kyberware.deleteLocalData], this client is closed. It does not record a decision anymore, and the log has an
     * error. Give the decision to the client of the next [Kyberware.initialize].
     *
     * @param consent the decision. A missing [KyberwareConsent.timestampMillis] is stamped with now.
     */
    public fun setConsent(consent: KyberwareConsent) {
        val stamped = if (consent.timestampMillis == null) consent.copy(timestampMillis = clock.nowMillis()) else consent
        consentLock.withLock {
            if (closed) {
                log.error("setConsent: the decision is not recorded, because $CLOSED")
                return
            }
            val previous = this.consent
            this.consent = stamped
            if (previous.attribution != stamped.attribution) attributionChanges++
            state.saveConsent(stamped)
            val isWithdrawal = previous.attribution && !stamped.attribution || previous.analytics && !stamped.analytics
            if (isWithdrawal && !state.isWritten && !replaceStateFile()) {
                log.error("the consent decision could not be stored; the next start uses KyberwareConfig.consent")
            }
            clearEventsWithoutConsent()
        }
        log.info("consent recorded: analytics=${stamped.analytics} attribution=${stamped.attribution}")
        if (stamped.analytics && state.isResolveDone) emitFirstOpenOnce()
    }

    private fun clearEventsWithoutConsent() {
        if (config.requireAnalyticsConsentForEvents && !consent.analytics) queue.clearBehavioural()
    }

    /**
     * When the file cannot be written, for example on a full disk, it still has the old decision and the data that this
     * decision permitted, and the next start would use both. No decision is better than the old one, so the file goes.
     * That can make room for one more try.
     *
     * @return whether the state is in the file.
     */
    private fun replaceStateFile(): Boolean {
        application.deleteSharedPreferences(StateStore.FILE)
        state.rewrite()
        return state.isWritten
    }

    /** Sends every buffered event now instead of waiting for the flush delay. Never throws. */
    public fun flush() {
        if (closed) warnClosed()
        queue.flush()
    }

    /** Once, because an application can track many events. */
    private fun warnClosed() {
        if (!hasWarned.getAndSet(true)) log.warn("this client does nothing, because $CLOSED")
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

    /** Queues `first_open` once per installation; a consent drop leaves it for a later chance. */
    private fun emitFirstOpenOnce(): Unit = consentLock.withLock {
        if (!state.isFirstOpenTracked && enqueueGated(KyberwareEvent.firstOpen())) state.isFirstOpenTracked = true
    }

    /**
     * Applies the consent gate and buffers the event, both under the lock, so that a withdrawal finds either no event or
     * the buffered one. Returns whether it was buffered.
     */
    private fun enqueueGated(event: KyberwareEvent): Boolean = consentLock.withLock {
        if (closed) return false
        if (config.requireAnalyticsConsentForEvents && event.type.requiresAnalyticsConsent && !consent.analytics) {
            log.debug("${event.type.wireName} dropped: no analytics consent")
            return false
        }
        queue.enqueue(event)
        true
    }

    /**
     * Ends the client: from now on it stores, reports and sends nothing. A running resolve gives no match. The scope of the
     * callbacks stays, because each of them must still get its one answer.
     */
    internal fun close() {
        consentLock.withLock {
            closed = true
            attributionChanges++
            queue.close()
            // Android does the write of markAnswerDelivered a moment later. This call waits for it, because it would bring back
            // the file that deleteLocalData deletes.
            state.rewrite()
        }
        (application as? Application)?.unregisterActivityLifecycleCallbacks(openReporter)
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
        private const val PENDING_MARKER = "$INSTALL_MARKER.new"
        private const val TRANSIENT_REFERRER_RETRY_SECONDS = 300
        private const val CLOSED = "Kyberware.deleteLocalData closed it: use the client of the next Kyberware.initialize"

        /** 30 days, the default of the engine for an answer without attribution consent. */
        private const val CONSENT_RETRY_SECONDS = 2_592_000

        private val NO_MATCH = DeferredLink.none().copy(expiresIn = CONSENT_RETRY_SECONDS)

        private fun stampIfOptedIn(consent: KyberwareConsent, clock: Clock): KyberwareConsent =
            if (consent.timestampMillis == null && (consent.analytics || consent.attribution)) {
                consent.copy(timestampMillis = clock.nowMillis())
            } else {
                consent
            }

        /**
         * Wires the client together.
         *
         * @param referrerSource where the Install Referrer comes from. `null`, the default, is the Play Store.
         */
        fun create(application: Context, config: KyberwareConfig, referrerSource: ReferrerSource? = null): KyberwareClient {
            val log = SdkLog(config.logLevel, config.logger ?: AndroidKyberwareLogger)
            val clock = Clock.SYSTEM
            fun newScope() = CoroutineScope(
                SupervisorJob() + Dispatchers.IO + CoroutineExceptionHandler { _, e -> log.error("unhandled SDK failure", e) },
            )
            // Before the stores are open, because they keep in memory what they find.
            deleteDataOfAnotherInstallation(application, log)
            val installIdStore = InstallIdStore.open(application, log)
            val state = StateStore(application.getSharedPreferences(StateStore.FILE, Context.MODE_PRIVATE))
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
                scope = newScope(),
                log = log,
                clock = clock,
            )
            val client = KyberwareClient(
                application, config, appVersion, log, installIdStore, state, api, queue,
                referrerSource ?: InstallReferrerReader(application, config.referrerTimeoutMillis, log),
                newScope(), clock,
            )
            if (config.autoReportOpens) {
                val app = application as? Application
                if (app != null) {
                    app.registerActivityLifecycleCallbacks(client.openReporter)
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
         * devices; nothing is hashed or combined. Invoked by [KyberwareApi] only with
         * [KyberwareConfig.probabilisticSignals] and the attribution consent.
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
         * Deletes what is left of another installation, at the first start of this one. Auto Backup can bring the id, the
         * cached answer and the consent of a different device, and none of them belong here. The same is true for what a
         * deletion left when the process ended in the middle of it.
         *
         * The first start is the one without the install marker. The marker lives in `noBackupFilesDir`, which Auto Backup
         * and device transfer never copy, so it is missing after a fresh install and after a restore. It gets its name
         * only after the deletion: when the process ends before that, the next start deletes the rest. When no marker can
         * be written, nothing is deleted, so a broken disk does not rotate the install id on every launch.
         */
        private fun deleteDataOfAnotherInstallation(application: Context, log: SdkLog) {
            val marker = File(application.noBackupFilesDir, INSTALL_MARKER)
            val pending = File(application.noBackupFilesDir, PENDING_MARKER)
            try {
                if (marker.exists()) return
                // The result does not count: an earlier start or a different process can have made this file.
                pending.createNewFile()
            } catch (e: IOException) {
                log.warn("install marker could not be written", e)
                return
            } catch (e: SecurityException) {
                log.warn("install marker could not be written", e)
                return
            }
            if (deleteData(application)) pending.renameTo(marker)
        }

        /**
         * Deletes every file of the SDK. The client that used them must be closed: its preferences are still in memory, and
         * one more write would bring all of them back. The install marker goes first: when the process ends in the middle,
         * the next start finds no marker and deletes the rest.
         *
         * @return whether everything is gone.
         */
        fun deleteLocalData(application: Context): Boolean {
            var done = true
            for (name in listOf(INSTALL_MARKER, PENDING_MARKER)) {
                val marker = File(application.noBackupFilesDir, name)
                done = (marker.delete() || !marker.exists()) && done
            }
            return deleteData(application) && done
        }

        /** Deletes the files. To empty them is not enough: on a full disk, they keep their content. */
        private fun deleteData(application: Context): Boolean {
            var done = true
            for (name in listOf(StateStore.FILE, InstallIdStore.PLAIN_FILE, InstallIdStore.ENCRYPTED_FILE)) {
                done = application.deleteSharedPreferences(name) && done
            }
            return File(application.noBackupFilesDir, QUEUE_DIRECTORY).deleteRecursively() && done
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
