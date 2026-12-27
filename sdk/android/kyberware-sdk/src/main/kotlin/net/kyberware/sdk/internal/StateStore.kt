package net.kyberware.sdk.internal

import android.content.SharedPreferences
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import net.kyberware.sdk.DeferredLink
import net.kyberware.sdk.KyberwareConsent
import net.kyberware.sdk.ResolveOptions

/** How the last Install Referrer read ended. Only a terminal status is final. */
internal enum class ReferrerStatus {
    /** The Play Store answered; [ReferrerOutcome.referrer] holds the raw string. */
    OK,

    /** `FEATURE_NOT_SUPPORTED`: the installed Play Store is too old. Terminal. */
    NOT_SUPPORTED,

    /** `DEVELOPER_ERROR`: the connection was misused. Terminal; please report it. */
    DEVELOPER_ERROR,

    /** `PERMISSION_ERROR`: the application may not talk to the Play Store. Terminal. */
    PERMISSION_ERROR,

    /** `SERVICE_UNAVAILABLE` or `SERVICE_DISCONNECTED` kept happening until the deadline. */
    UNAVAILABLE,

    /** The Play Store did not answer inside [net.kyberware.sdk.KyberwareConfig.referrerTimeoutMillis]. */
    TIMEOUT,

    /** The client threw, for example a `RemoteException` while reading the details. */
    ERROR,
    ;

    /** `true` when the outcome will not change on this device, so a retry is pointless. */
    val isTerminal: Boolean
        get() = this == OK || this == NOT_SUPPORTED || this == DEVELOPER_ERROR || this == PERMISSION_ERROR
}

/**
 * The persisted outcome of the Install Referrer read.
 *
 * @property status how the read ended.
 * @property referrer the raw referrer string, only for [ReferrerStatus.OK]. It is sent to the
 * server verbatim (clipped) and parsed locally with [InstallReferrerParser]; the SDK never logs it.
 */
@Serializable
internal data class ReferrerOutcome(
    @SerialName("status") val status: ReferrerStatus,
    @SerialName("referrer") val referrer: String? = null,
) {
    /** The click identifier the engine wrote into the store URL, or `null` for an organic install. */
    val clickId: String?
        get() = if (status == ReferrerStatus.OK) InstallReferrerParser.clickId(referrer) else null
}

/**
 * A resolve answer kept for the life of the installation.
 *
 * @property link the answer.
 * @property resolvedAtMillis when it was received, to age a non final answer.
 */
internal data class CachedResolve(
    val link: DeferredLink,
    val resolvedAtMillis: Long,
) {
    /**
     * Whether a resolve call must go to the server despite this cached answer. Normally it must
     * not. The two exceptions: the answer is not final and has aged past
     * [DeferredLink.expiresIn], or the caller brings new deterministic evidence
     * ([ResolveOptions.hasExplicitEvidence]) while the stored answer is not deterministic itself.
     *
     * @param options the evidence of the call.
     * @param nowMillis the current time.
     */
    fun needsRequest(options: ResolveOptions, nowMillis: Long): Boolean {
        if (options.hasExplicitEvidence && !link.isDeterministic) return true
        if (!link.isFinal && nowMillis >= resolvedAtMillis + link.expiresIn * 1000L) return true
        return false
    }
}

/**
 * Everything the SDK remembers between launches other than the install id and the event queue:
 * whether the resolve happened and what it answered, whether the referrer was read and what it
 * said, whether `first_open` went out, and the recorded consent.
 *
 * `SharedPreferences` backed with JSON values, so a field added later is ignored by an older SDK
 * and defaulted by a newer one. Every write is committed synchronously, except [markAnswerDelivered]:
 * a resolve that ran but was not remembered would run again on the next launch, and a resolve must
 * run only once.
 *
 * @param prefs the backing store, a private file of the SDK.
 * @param json the serializer.
 */
internal class StateStore(
    private val prefs: SharedPreferences,
    private val json: Json = KyberwareJson,
) {
    /**
     * Whether the last write reached the file. After a failure, for example on a full disk, the values in memory are
     * the new ones, but the file still has the old ones, and the next process reads the file.
     */
    var isWritten: Boolean = true
        private set

    private fun write(change: SharedPreferences.Editor.() -> Unit) {
        isWritten = prefs.edit().apply(change).commit()
    }

    /** Writes everything that is in memory once more, for a file that could not be written. */
    fun rewrite() = write { }

    // -------------------------------------------------------------------------------------------
    // Resolve
    // -------------------------------------------------------------------------------------------

    /** Whether a resolve has ever completed for this installation. */
    val isResolveDone: Boolean
        get() = prefs.getBoolean(KEY_RESOLVE_DONE, false)

    /** The cached answer, or `null` when no resolve has completed or the cache is unreadable. */
    fun cachedResolve(): CachedResolve? {
        if (!isResolveDone) return null
        val text = prefs.getString(KEY_RESOLVE_LINK, null) ?: return null
        val at = prefs.getLong(KEY_RESOLVE_AT, 0L)
        val link = try {
            json.decodeFromString(ResolveResponse.serializer(), text).toDeferredLink()
        } catch (_: SerializationException) {
            return null
        } catch (_: IllegalArgumentException) {
            return null
        } catch (_: net.kyberware.sdk.KyberwareException) {
            return null
        }
        return CachedResolve(link, at)
    }

    /**
     * Remembers a completed resolve.
     *
     * @param withConsent whether the attribution consent was in force for it, see [applyAttribution].
     */
    fun saveResolve(link: DeferredLink, atMillis: Long, withConsent: Boolean) = write {
        putBoolean(KEY_RESOLVE_DONE, true)
        putString(KEY_RESOLVE_LINK, json.encodeToString(ResolveResponse.serializer(), link.toWire()))
        putLong(KEY_RESOLVE_AT, atMillis)
        putBoolean(KEY_RESOLVE_CONSENT, withConsent)
        putBoolean(KEY_RESOLVE_NEW, true)
    }

    /**
     * Whether no caller has the stored answer yet. While the answer is written, the caller can be cancelled, for example
     * by a rotation, or the process can end. The next caller must then get the answer as a new one.
     */
    val isAnswerNew: Boolean
        get() = prefs.getBoolean(KEY_RESOLVE_NEW, false)

    /** Notes that a caller has the answer. It does not wait for the file, because it runs on the thread of the caller. */
    fun markAnswerDelivered() = prefs.edit().remove(KEY_RESOLVE_NEW).apply()

    /**
     * Removes the answer but not the fact that a resolve happened, so the next resolve asks the engine
     * again while `first_open` stays emitted once.
     */
    private fun SharedPreferences.Editor.removeResolve() {
        remove(KEY_RESOLVE_LINK)
        remove(KEY_RESOLVE_AT)
        remove(KEY_RESOLVE_CONSENT)
        remove(KEY_RESOLVE_NEW)
    }

    // -------------------------------------------------------------------------------------------
    // Install Referrer
    // -------------------------------------------------------------------------------------------

    /** The outcome of the last Install Referrer read, or `null` when it has not been attempted. */
    fun referrerOutcome(): ReferrerOutcome? {
        val text = prefs.getString(KEY_REFERRER, null) ?: return null
        return try {
            json.decodeFromString(ReferrerOutcome.serializer(), text)
        } catch (_: SerializationException) {
            null
        } catch (_: IllegalArgumentException) {
            null
        }
    }

    /** Whether the Install Referrer read has been attempted. */
    val isReferrerAttempted: Boolean
        get() = prefs.contains(KEY_REFERRER)

    /** Remembers the outcome of the Install Referrer read. */
    fun saveReferrerOutcome(outcome: ReferrerOutcome) = write {
        putString(KEY_REFERRER, json.encodeToString(ReferrerOutcome.serializer(), outcome))
    }

    // -------------------------------------------------------------------------------------------
    // first_open
    // -------------------------------------------------------------------------------------------

    /** Whether the `first_open` event has been queued once. */
    var isFirstOpenTracked: Boolean
        get() = prefs.getBoolean(KEY_FIRST_OPEN, false)
        set(value) = write { putBoolean(KEY_FIRST_OPEN, value) }

    // -------------------------------------------------------------------------------------------
    // Consent
    // -------------------------------------------------------------------------------------------

    /** The recorded consent decision, or `null` when nobody recorded one. */
    fun consent(): KyberwareConsent? {
        if (!prefs.contains(KEY_CONSENT_TS)) return null
        return KyberwareConsent(
            analytics = prefs.getBoolean(KEY_CONSENT_ANALYTICS, false),
            attribution = prefs.getBoolean(KEY_CONSENT_ATTRIBUTION, false),
            timestampMillis = prefs.getLong(KEY_CONSENT_TS, 0L),
        )
    }

    /**
     * Remembers a consent decision. It must carry a timestamp; the caller stamps one. The same write deletes
     * what does not agree with the decision, so a process that ends in the middle leaves the old state or the
     * new one.
     */
    fun saveConsent(consent: KyberwareConsent) {
        val ts = consent.timestampMillis ?: return
        write {
            putBoolean(KEY_CONSENT_ANALYTICS, consent.analytics)
            putBoolean(KEY_CONSENT_ATTRIBUTION, consent.attribution)
            putLong(KEY_CONSENT_TS, ts)
            applyAttribution(consent.attribution)
        }
    }

    /**
     * Deletes what does not agree with the consent in force at a start. The application can give a decision only in
     * its configuration, and then nothing else reports the change.
     */
    fun applyConsent(consent: KyberwareConsent) {
        if (prefs.contains(KEY_RESOLVE_LINK) || isReferrerAttempted) write { applyAttribution(consent.attribution) }
    }

    /**
     * - Without the attribution consent, a match and the Install Referrer go. An answer without a match stays, because
     *   it names no click, and without it the next resolve would send one more request.
     * - With it, an answer from a time without it goes: the engine could not link a click then, not because there
     *   was none.
     */
    private fun SharedPreferences.Editor.applyAttribution(isGiven: Boolean) {
        if (isGiven) {
            if (!hasAnswerWithConsent) removeResolve()
            return
        }
        remove(KEY_REFERRER)
        // An answer that this version cannot read can be a match too.
        if (cachedResolve()?.link?.matched != false) removeResolve() else putBoolean(KEY_RESOLVE_CONSENT, false)
    }

    /**
     * Whether the attribution consent has been in force since the request of the stored answer. 1.0.0-a1 to 1.0.0-a3
     * did not note this. A final answer of theirs needs no new question: the engine had the consent, or the time for
     * a match was over.
     */
    private val hasAnswerWithConsent: Boolean
        get() = if (prefs.contains(KEY_RESOLVE_CONSENT)) {
            prefs.getBoolean(KEY_RESOLVE_CONSENT, false)
        } else {
            cachedResolve()?.link?.let { it.matched || it.isFinal } == true
        }

    /** Forgets everything. Used by tests and when a backup restored another installation's state. */
    fun clear() = write { clear() }

    internal companion object {
        const val FILE: String = "net.kyberware.sdk.state"
        const val KEY_RESOLVE_DONE: String = "resolve_done"
        const val KEY_RESOLVE_LINK: String = "resolve_link"
        const val KEY_RESOLVE_AT: String = "resolve_at"
        const val KEY_RESOLVE_CONSENT: String = "resolve_consent"
        const val KEY_RESOLVE_NEW: String = "resolve_new"
        const val KEY_REFERRER: String = "referrer_outcome"
        const val KEY_FIRST_OPEN: String = "first_open_tracked"
        const val KEY_CONSENT_ANALYTICS: String = "consent_analytics"
        const val KEY_CONSENT_ATTRIBUTION: String = "consent_attribution"
        const val KEY_CONSENT_TS: String = "consent_ts"
    }
}
