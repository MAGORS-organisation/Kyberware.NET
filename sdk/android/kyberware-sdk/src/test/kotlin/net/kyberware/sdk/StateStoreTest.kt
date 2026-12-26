package net.kyberware.sdk

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import net.kyberware.sdk.internal.CachedResolve
import net.kyberware.sdk.internal.ReferrerOutcome
import net.kyberware.sdk.internal.ReferrerStatus
import net.kyberware.sdk.internal.StateStore

/** What the SDK remembers between launches, and the resolve-once rule built on it. */
class StateStoreTest {
    private val prefs = FakeSharedPreferences()
    private val store = StateStore(prefs)

    private val attributed = DeferredLink(
        matched = true,
        matchType = MatchType.INSTALL_REFERRER,
        confidence = 1.0,
        clickId = "aB3xK9pQ",
        link = ResolvedLink(id = "7286414500000000001", deeplinkPath = "/promo/jesen", campaign = "jesen26"),
        params = mapOf("utm_source" to "fb", "promo" to "AUTUMN20"),
    )

    @Test
    fun startsEmpty() {
        assertFalse(store.isResolveDone)
        assertNull(store.cachedResolve())
        assertFalse(store.isReferrerAttempted)
        assertNull(store.referrerOutcome())
        assertFalse(store.isFirstOpenTracked)
        assertNull(store.consent())
    }

    @Test
    fun theAttributionConsent_forgetsTheAnswerButNotThatAResolveHappened() {
        store.saveResolve(DeferredLink.none().copy(expiresIn = 3600), atMillis = CONTRACT_MOMENT_MILLIS, withConsent = false)

        store.saveConsent(KyberwareConsent.granted(CONTRACT_MOMENT_MILLIS))

        assertNull(store.cachedResolve())
        assertTrue(store.isResolveDone)
    }

    @Test
    fun anAnswerWithTheConsent_staysAtEachStart_alsoWhenItIsNotFinal() {
        val hint = DeferredLink.none().copy(expiresIn = 3600)
        store.saveResolve(hint, atMillis = CONTRACT_MOMENT_MILLIS, withConsent = true)

        store.applyConsent(KyberwareConsent.granted())

        assertEquals(hint, store.cachedResolve()?.link)
    }

    @Test
    fun anAnswerOfAnOlderVersion_isAskedForAgain_onlyWhenItIsNotFinal() {
        // 1.0.0-a1 to 1.0.0-a3 did not note whether they had the consent.
        for ((link, stays) in listOf(
            DeferredLink.none().copy(expiresIn = 3600) to false,
            DeferredLink.none() to true,
            attributed to true,
        )) {
            store.saveResolve(link, atMillis = CONTRACT_MOMENT_MILLIS, withConsent = true)
            prefs.edit().remove(StateStore.KEY_RESOLVE_CONSENT).commit()

            store.applyConsent(KyberwareConsent.granted())

            assertEquals(link.takeIf { stays }, store.cachedResolve()?.link)
        }
    }

    @Test
    fun resolve_isRememberedWithItsTime() {
        store.saveResolve(attributed, atMillis = CONTRACT_MOMENT_MILLIS, withConsent = true)

        assertTrue(store.isResolveDone)
        val cached = store.cachedResolve()!!
        assertEquals(attributed, cached.link)
        assertEquals(CONTRACT_MOMENT_MILLIS, cached.resolvedAtMillis)
    }

    @Test
    fun resolve_survivesAReopenOfTheSamePreferences() {
        store.saveResolve(DeferredLink.none(), atMillis = CONTRACT_MOMENT_MILLIS, withConsent = true)

        val reopened = StateStore(prefs)

        assertTrue(reopened.isResolveDone)
        assertEquals(DeferredLink.none(), reopened.cachedResolve()!!.link)
    }

    @Test
    fun resolveOnce_aFinalAnswerIsNeverRequestedAgain() {
        val cached = CachedResolve(DeferredLink.none(), resolvedAtMillis = CONTRACT_MOMENT_MILLIS)

        assertFalse(cached.needsRequest(ResolveOptions.NONE, CONTRACT_MOMENT_MILLIS))
        assertFalse(cached.needsRequest(ResolveOptions.NONE, CONTRACT_MOMENT_MILLIS + 365L * 24 * 3_600_000L))
    }

    @Test
    fun resolveOnce_newEvidenceIsANewQuestionUnlessTheAnswerIsAlreadyDeterministic() {
        val organic = CachedResolve(DeferredLink.none(), resolvedAtMillis = CONTRACT_MOMENT_MILLIS)
        val deterministic = CachedResolve(attributed, resolvedAtMillis = CONTRACT_MOMENT_MILLIS)

        assertTrue(organic.needsRequest(ResolveOptions.claimCode("ACDEFG"), CONTRACT_MOMENT_MILLIS))
        assertTrue(organic.needsRequest(ResolveOptions.loginKey("hashed"), CONTRACT_MOMENT_MILLIS))
        assertFalse(deterministic.needsRequest(ResolveOptions.claimCode("ACDEFG"), CONTRACT_MOMENT_MILLIS))
        assertFalse(organic.needsRequest(ResolveOptions(claimCode = "  "), CONTRACT_MOMENT_MILLIS), "blank evidence is no evidence")
    }

    @Test
    fun resolveOnce_aNonFinalAnswerIsRequestedAgainOnlyAfterItExpired() {
        val hint = DeferredLink(matched = true, matchType = MatchType.PROBABILISTIC, confidence = 0.6, expiresIn = 600)
        val cached = CachedResolve(hint, resolvedAtMillis = CONTRACT_MOMENT_MILLIS)

        assertFalse(cached.needsRequest(ResolveOptions.NONE, CONTRACT_MOMENT_MILLIS + 599_999L))
        assertTrue(cached.needsRequest(ResolveOptions.NONE, CONTRACT_MOMENT_MILLIS + 600_000L))
    }

    @Test
    fun corruptCache_readsAsNoResolveRatherThanCrashing() {
        prefs.edit().putBoolean(StateStore.KEY_RESOLVE_DONE, true).putString(StateStore.KEY_RESOLVE_LINK, "{oops").commit()

        assertNull(store.cachedResolve())
    }

    @Test
    fun cacheWithAnUnknownMatchType_readsAsNone() {
        // Only a cache written by a newer SDK can hold one. Reading it as "not attributed" keeps the
        // once-per-installation answer instead of asking the engine again on every launch.
        prefs.edit()
            .putBoolean(StateStore.KEY_RESOLVE_DONE, true)
            .putString(StateStore.KEY_RESOLVE_LINK, """{"matched":true,"match_type":"telepathy","confidence":1.0}""")
            .commit()

        val cached = store.cachedResolve()

        assertEquals(MatchType.NONE, cached?.link?.matchType)
        assertFalse(cached!!.link.isDeterministic)
    }

    @Test
    fun referrerOutcome_isRememberedOnce() {
        store.saveReferrerOutcome(ReferrerOutcome(ReferrerStatus.OK, "dl_cid%3DaB3xK9pQ%26utm_source%3Dfb"))

        assertTrue(store.isReferrerAttempted)
        val outcome = store.referrerOutcome()!!
        assertEquals(ReferrerStatus.OK, outcome.status)
        assertEquals("aB3xK9pQ", outcome.clickId)
        assertTrue(outcome.status.isTerminal)
    }

    @Test
    fun referrerOutcome_withoutAReferrerIsStillAnAttempt() {
        store.saveReferrerOutcome(ReferrerOutcome(ReferrerStatus.TIMEOUT))

        assertTrue(store.isReferrerAttempted)
        assertNull(store.referrerOutcome()!!.referrer)
        assertNull(store.referrerOutcome()!!.clickId)
        assertFalse(ReferrerStatus.TIMEOUT.isTerminal)
        assertTrue(ReferrerStatus.NOT_SUPPORTED.isTerminal)
        assertTrue(ReferrerStatus.PERMISSION_ERROR.isTerminal)
        assertTrue(ReferrerStatus.DEVELOPER_ERROR.isTerminal)
    }

    @Test
    fun firstOpenFlag_persists() {
        store.isFirstOpenTracked = true

        assertTrue(StateStore(prefs).isFirstOpenTracked)
    }

    @Test
    fun consent_isRememberedWithItsTimestamp() {
        store.saveConsent(KyberwareConsent.analyticsOnly(CONTRACT_MOMENT_MILLIS))

        assertEquals(KyberwareConsent(analytics = true, attribution = false, timestampMillis = CONTRACT_MOMENT_MILLIS), store.consent())
    }

    @Test
    fun consent_withoutATimestampIsNotRecorded() {
        store.saveConsent(KyberwareConsent.granted())

        assertNull(store.consent())
    }

    @Test
    fun clear_forgetsEverything() {
        store.saveResolve(attributed, CONTRACT_MOMENT_MILLIS, withConsent = true)
        store.saveReferrerOutcome(ReferrerOutcome(ReferrerStatus.OK, "dl_cid=x"))
        store.isFirstOpenTracked = true
        store.saveConsent(KyberwareConsent.granted(CONTRACT_MOMENT_MILLIS))

        store.clear()

        assertFalse(store.isResolveDone)
        assertNull(store.referrerOutcome())
        assertFalse(store.isFirstOpenTracked)
        assertNull(store.consent())
    }
}
