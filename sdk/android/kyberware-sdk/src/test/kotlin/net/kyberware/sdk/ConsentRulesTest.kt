package net.kyberware.sdk

import android.content.Context
import android.content.Intent
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import net.kyberware.sdk.internal.EventQueue
import net.kyberware.sdk.internal.InstallIdStore
import net.kyberware.sdk.internal.ReferrerOutcome
import net.kyberware.sdk.internal.ReferrerSource
import net.kyberware.sdk.internal.ReferrerStatus
import net.kyberware.sdk.internal.StateStore
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.junit.jupiter.api.AfterEach
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotEquals
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.BeforeEach
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.assertThrows
import org.junit.jupiter.api.io.TempDir
import java.io.File
import java.io.IOException
import java.util.concurrent.CopyOnWriteArrayList

/**
 * The consent rules of docs/sdk-consent.md. Each SDK has the same cases, with the same numbers. After them come the
 * cases of storage that fails, of the first start, of the logger, and of [Kyberware.deleteLocalData].
 */
class ConsentRulesTest {
    @TempDir
    lateinit var dir: File

    private lateinit var app: FakeApp
    private val server = MockWebServer()

    /** The bodies that `/v1/resolve` got. */
    private val requests = CopyOnWriteArrayList<String>()

    /** What `/v1/resolve` answers. By default the server has a match and gives it to each request. */
    @Volatile
    private var answer = MATCH

    /** Runs before the server answers: a test changes the consent here, while the request is on its way. */
    @Volatile
    private var whileRunning: () -> Unit = {}

    @BeforeEach
    fun start() {
        app = FakeApp(dir)
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                val json = MockResponse().setHeader("Content-Type", "application/json")
                if (request.path != "/v1/resolve") return json.setResponseCode(202).setBody("{}")
                requests += request.body.readUtf8()
                whileRunning()
                return json.setBody(answer)
            }
        }
        server.start()
    }

    @AfterEach
    fun stop() = server.shutdown()

    /** Starts the SDK as [Kyberware.initialize] does. */
    private fun client(
        consent: KyberwareConsent = KyberwareConsent.denied(),
        referrer: ReferrerSource = ReferrerSource { ReferrerOutcome(ReferrerStatus.OK, REFERRER) },
        options: KyberwareConfig.Builder.() -> Unit = {},
    ): KyberwareClient = KyberwareClient.create(app, config(consent, options), referrer)

    private fun config(consent: KyberwareConsent, options: KyberwareConfig.Builder.() -> Unit = {}): KyberwareConfig =
        kyberwareConfig("http://127.0.0.1:${server.port}", "kybsdk_test") {
            consent(consent)
            probabilisticSignals(true)
            flushDelayMillis(600_000L)
            logLevel(KyberwareLogLevel.OFF)
            options()
        }

    /** What the next process finds. */
    private val stored: StateStore
        get() = StateStore(app.onDisk(StateStore.FILE))

    /** The events that wait in the file. */
    private val waiting: String
        get() = dir.walk().filter { it.name.startsWith(EventQueue.FILE_NAME) }.joinToString { it.readText() }

    @Test
    fun rule1_withoutTheAttributionConsent_resolveGivesNoMatchAndStoresNone() = runBlocking {
        val client = client()

        assertEquals(NO_MATCH, client.resolve())

        assertFalse(client.cachedLink!!.matched)
        assertFalse(stored.cachedResolve()!!.link.matched)
        assertEquals(NO_MATCH, client.resolve())
        assertEquals(1, requests.size, "the answer without a match is stored, so a start does not ask again")
    }

    @Test
    fun rule1_theAnswerIsNotFinal_alsoWhenTheServerSaysThatItIs() = runBlocking {
        answer = FINAL_NO_MATCH
        val client = client()

        assertEquals(NO_MATCH, client.resolve())

        assertEquals(NO_MATCH, client.resolve())
        assertEquals(1, requests.size)
    }

    @Test
    fun rule2_withoutTheAttributionConsent_noEvidenceLeavesTheDevice() = runBlocking {
        val client = client(referrer = { error("the referrer must not be read") })

        client.resolve(ResolveOptions(claimCode = "ACDEFG", loginKey = "hashed"))

        for (member in listOf("claim_code", "login_key", "referrer", "signals")) {
            assertFalse(requests.single().contains(member), "$member in ${requests.single()}")
        }
    }

    @Test
    fun rule2_evidenceThatIsNotSent_givesAWarning_andNoFurtherRequest() = runBlocking {
        val logger = RecordingLogger()
        val client = client { logger(logger).logLevel(KyberwareLogLevel.WARN) }

        client.resolve(ResolveOptions.claimCode("ACDEFG"))
        client.resolve(ResolveOptions.loginKey("hashed"))

        assertEquals(2, logger.lines.count { it.contains("no attribution consent") }, "${logger.lines}")
        assertEquals(1, requests.size, "without the evidence, the stored answer is still the answer")
    }

    @Test
    fun rule3_theWithdrawalDeletesTheMatchAndTheReferrerBeforeItReturns() = runBlocking {
        val client = client()
        client.setConsent(KyberwareConsent.granted())
        assertTrue(client.resolve().matched)
        assertTrue(stored.isReferrerAttempted)
        val installId = client.installId

        client.setConsent(KyberwareConsent.analyticsOnly())

        assertNull(client.cachedLink)
        assertNull(stored.cachedResolve())
        assertFalse(stored.isReferrerAttempted)
        assertEquals(installId, client.installId, "the installation ID does not depend on the consent")
        assertEquals(NO_MATCH, client.resolve())
    }

    @Test
    fun rule4_anAnswerIsNeitherStoredNorGivenOut_whenTheConsentWasWithdrawnInTheMeantime() = runBlocking {
        for (givenAgain in listOf(false, true)) {
            app = FakeApp(dir)
            val client = client(KyberwareConsent.granted())
            whileRunning = {
                client.setConsent(KyberwareConsent.denied())
                if (givenAgain) client.setConsent(KyberwareConsent.granted())
            }

            assertEquals(NO_MATCH, client.resolve(), "given again: $givenAgain")

            assertNull(stored.cachedResolve(), "given again: $givenAgain")
            assertFalse(stored.isReferrerAttempted, "given again: $givenAgain")
        }
    }

    @Test
    fun rule4_noRequestLeavesTheDevice_whenTheConsentWasWithdrawnWhileTheReferrerWasRead() = runBlocking {
        val isReading = CompletableDeferred<Unit>()
        val read = CompletableDeferred<ReferrerOutcome>()
        val client = client(KyberwareConsent.granted(), referrer = { isReading.complete(Unit).let { read.await() } })
        val running = async(Dispatchers.IO) { client.resolve() }
        isReading.await()

        client.setConsent(KyberwareConsent.denied())
        read.complete(ReferrerOutcome(ReferrerStatus.OK, REFERRER))

        assertEquals(NO_MATCH, running.await())
        assertEquals(0, requests.size)
        assertFalse(stored.isReferrerAttempted)
    }

    @Test
    fun rule4_anAnswerWithoutAMatchIsNotKept_whenTheConsentWasGivenInTheMeantime() = runBlocking {
        val client = client()
        answer = FINAL_NO_MATCH
        whileRunning = { client.setConsent(KyberwareConsent.granted()) }
        assertEquals(NO_MATCH, client.resolve())
        whileRunning = {}
        answer = MATCH

        assertTrue(client.resolve().matched, "the next resolve asks the server again")
    }

    @Test
    fun rule5_aStartWithoutTheConsentDeletesWhatAnEarlierStartStored() = runBlocking {
        // This app passes the decision with the configuration and never calls setConsent.
        val earlier = client(KyberwareConsent.granted())
        earlier.resolve()
        earlier.track(KyberwareEvent.session())
        assertTrue(waiting.contains("session"))
        app.endProcess()

        client(KyberwareConsent.denied())

        assertNull(stored.cachedResolve())
        assertFalse(stored.isReferrerAttempted)
        assertEquals("", waiting)
    }

    @Test
    fun rule5_aStartWithoutTheConsentDeletesTheReferrer_alsoWhenTheRequestFailed() = runBlocking {
        answer = ""
        assertThrows<KyberwareException.Malformed> { runBlocking { client(KyberwareConsent.granted()).resolve() } }
        assertTrue(stored.isReferrerAttempted)
        app.endProcess()

        client(KyberwareConsent.denied())

        assertFalse(stored.isReferrerAttempted)
    }

    @Test
    fun rule6_afterTheConsentIsGivenAgain_resolveAsksTheServerAndStoresTheMatch() = runBlocking {
        val client = client(KyberwareConsent.granted())
        client.resolve()
        client.setConsent(KyberwareConsent.denied())
        client.resolve()
        client.setConsent(KyberwareConsent.granted())

        assertTrue(client.resolve().matched)

        assertEquals(3, requests.size)
        assertTrue(requests[2].contains("referrer"))
        assertTrue(stored.cachedResolve()!!.link.matched)
    }

    @Test
    fun rule6_theServerIsAskedAlso_whenTheAnswerBeforeTheWithdrawalWasFinal() = runBlocking {
        answer = FINAL_NO_MATCH
        val client = client(KyberwareConsent.granted())
        client.resolve()
        client.setConsent(KyberwareConsent.denied())
        assertEquals(NO_MATCH, client.resolve())
        assertEquals(1, requests.size, "the answer names no click, so it stays, and nothing has to be asked")
        client.setConsent(KyberwareConsent.granted())
        answer = MATCH

        assertTrue(client.resolve().matched)
    }

    @Test
    fun rule6_theServerIsAskedAlso_whenTheConsentComesOnlyWithTheConfiguration() = runBlocking {
        // The decisions of three starts, and the answer to a request without the consent. It is final when the time for
        // a match is over.
        val granted = KyberwareConsent.granted()
        val denied = KyberwareConsent.denied()
        for ((earlier, noMatch) in listOf(
            listOf(denied) to NOT_FINAL_NO_MATCH,
            listOf(denied) to FINAL_NO_MATCH,
            listOf(granted, denied) to FINAL_NO_MATCH,
        )) {
            app = FakeApp(dir)
            answer = noMatch
            for (consent in earlier) {
                assertFalse(client(consent).resolve().matched)
                app.endProcess()
            }
            answer = MATCH

            val client = client(granted)

            assertNull(client.cachedLink, "$earlier $noMatch")
            assertTrue(client.resolve().matched, "$earlier $noMatch")
        }
    }

    @Test
    fun rule6_anAnswerWithTheConsentStays_soAStartDoesNotAskAgain() = runBlocking {
        // In the consent mode aggregate_only, each answer is like this one.
        answer = NOT_FINAL_NO_MATCH
        client(KyberwareConsent.granted()).resolve()
        app.endProcess()

        assertFalse(client(KyberwareConsent.granted()).resolve().matched)

        assertEquals(1, requests.size)
    }

    @Test
    fun rule7_withoutTheAnalyticsConsentNoEventIsKept_andTheWithdrawalDeletesTheEventsThatWait() {
        val client = client()
        client.track(KyberwareEvent.session())
        client.setConsent(KyberwareConsent.granted())
        assertEquals("", waiting)
        client.track(KyberwareEvent.session())
        client.track(KyberwareEvent.linkOpen("https://links.example.test/aB3xK9pQ"))
        assertTrue(waiting.contains("session"))

        client.setConsent(KyberwareConsent(analytics = false, attribution = true))

        assertFalse(waiting.contains("session"))
        assertTrue(waiting.contains("link_open"), "an open of a link is not behaviour")
    }

    @Test
    fun rule7_anAppCanSwitchItOff() {
        val client = client { requireAnalyticsConsentForEvents(false) }
        client.track(KyberwareEvent.session())
        client.setConsent(KyberwareConsent.granted())

        client.setConsent(KyberwareConsent.denied())
        assertTrue(waiting.contains("session"), "the withdrawal keeps the event")
        app.endProcess()

        client { requireAnalyticsConsentForEvents(false) }
        assertTrue(waiting.contains("session"), "a start without the consent keeps it too")
    }

    @Test
    fun rule7_theFirstOpenThatAWithdrawalDeleted_isNotSentLater() = runBlocking {
        val client = client(KyberwareConsent.granted())
        client.resolve()
        assertTrue(waiting.contains("first_open"))
        client.setConsent(KyberwareConsent.denied())
        assertEquals("", waiting)

        client.setConsent(KyberwareConsent.granted())
        client.resolve()

        assertFalse(waiting.contains("first_open"))
    }

    @Test
    fun rule8_theWithdrawalOfOneConsentKeepsTheDataOfTheOther() = runBlocking {
        val client = client(KyberwareConsent.granted())
        client.resolve()

        client.setConsent(KyberwareConsent(analytics = false, attribution = true))
        assertTrue(client.cachedLink!!.matched)
        assertTrue(stored.isReferrerAttempted)

        client.setConsent(KyberwareConsent.granted())
        client.track(KyberwareEvent.session())
        client.setConsent(KyberwareConsent.analyticsOnly())
        assertTrue(waiting.contains("session"))
    }

    // ---------------------------------------------------------------------------------------------
    // Storage that fails
    // ---------------------------------------------------------------------------------------------

    @Test
    fun aWithdrawalOnAFullDisk_isNotForgottenAtTheNextStart() = runBlocking {
        val client = client()
        client.setConsent(KyberwareConsent.granted())
        client.resolve()
        client.track(KyberwareEvent.session())
        app.isDiskFull = true

        client.setConsent(KyberwareConsent.denied())
        assertNull(client.cachedLink)
        app.endProcess()

        val next = client()
        assertFalse(next.consent.attribution, "the file with the old decision is gone")
        assertFalse(next.consent.analytics)
        assertNull(next.cachedLink)
        assertFalse(stored.isReferrerAttempted)
    }

    @Test
    fun aStartWithoutTheConsentOnAFullDisk_leavesNoMatchInTheFile() = runBlocking {
        client(KyberwareConsent.granted()).resolve()
        app.endProcess()
        app.isDiskFull = true

        client(KyberwareConsent.denied())

        assertNull(stored.cachedResolve())
        assertFalse(stored.isReferrerAttempted)
    }

    @Test
    fun aStartOnAFullDisk_neverDeletesAStoredDecision() = runBlocking {
        // 1.0.0-a1 to 1.0.0-a3 kept the match after a withdrawal.
        client(KyberwareConsent.granted()).resolve()
        app.getSharedPreferences(StateStore.FILE, Context.MODE_PRIVATE).edit()
            .putBoolean(StateStore.KEY_CONSENT_ANALYTICS, false).putBoolean(StateStore.KEY_CONSENT_ATTRIBUTION, false)
            .putLong(StateStore.KEY_CONSENT_TS, 1L).commit()
        app.endProcess()
        app.isDiskFull = true

        assertNull(client(KyberwareConsent.granted()).cachedLink)
        app.endProcess()

        assertFalse(client(KyberwareConsent.granted()).consent.attribution)
    }

    @Test
    fun aDecisionAndWhatItDeletesAreOneWrite_soAProcessThatEndsInTheMiddleLeavesNoMixture() = runBlocking {
        val client = client(KyberwareConsent.granted())
        client.resolve()
        app.writesLeft = 1

        client.setConsent(KyberwareConsent.denied())

        assertFalse(stored.consent()!!.attribution)
        assertNull(stored.cachedResolve())
        assertFalse(stored.isReferrerAttempted)

        app.writesLeft = Int.MAX_VALUE
        client.resolve()
        assertFalse(stored.cachedResolve()!!.link.matched)

        app.writesLeft = 1
        client.setConsent(KyberwareConsent.granted())

        assertTrue(stored.consent()!!.attribution)
        assertNull(stored.cachedResolve(), "with this answer, the next start would not ask the server")
    }

    @Test
    fun anAnswerThatThisVersionCannotRead_isDeletedAtTheWithdrawalToo() {
        val client = client(KyberwareConsent.granted())
        app.getSharedPreferences(StateStore.FILE, Context.MODE_PRIVATE).edit()
            .putBoolean(StateStore.KEY_RESOLVE_DONE, true)
            .putString(StateStore.KEY_RESOLVE_LINK, """{"click_id":"aB3xK9pQ","of":"a newer version"}""")
            .commit()

        client.setConsent(KyberwareConsent.denied())

        assertNull(app.onDisk(StateStore.FILE).getString(StateStore.KEY_RESOLVE_LINK, null))
    }

    // ---------------------------------------------------------------------------------------------
    // The first start of an installation
    // ---------------------------------------------------------------------------------------------

    @Test
    fun aRestoreOfABackup_bringsNoDataOfTheOldDevice_alsoWhenTheFirstStartFails() {
        // 0: the storage is full. 1 to 4: the process ends at one of the three deletions, or at the first write.
        // 5: the preferences cannot be deleted.
        for (failure in 0..5) {
            app = FakeApp(File(dir, "$failure").apply { mkdirs() })
            val old = client()
            old.setConsent(KyberwareConsent.granted())
            app.endProcess()
            // A backup brings the preferences back, but no file of the folder without a backup.
            app.noBackupFilesDir.listFiles()!!.forEach { it.deleteRecursively() }

            var changes = 0
            val step = { check(++changes != failure) { "the process ends" } }
            app.beforeDelete = step
            app.beforeWrite = step
            app.isDiskFull = failure == 0
            app.canDelete = failure != 5
            val first = runCatching { client() }.getOrNull()
            assertEquals(failure in 1..4, first == null, "failure $failure")
            if (failure == 0) assertNotEquals(old.installId, first!!.installId)
            app.beforeDelete = {}
            app.beforeWrite = {}
            app.isDiskFull = false
            app.canDelete = true
            app.endProcess()

            val next = client()
            assertNotEquals(old.installId, next.installId, "failure $failure")
            assertFalse(next.consent.attribution, "failure $failure")
            app.endProcess()
            assertEquals(next.installId, client().installId, "failure $failure")
        }
    }

    @Test
    fun aDecisionStays_alsoWhenTheDiskWasFullAtTheFirstStart() {
        app.isDiskFull = true
        val client = client(KyberwareConsent.granted())
        app.isDiskFull = false

        client.setConsent(KyberwareConsent.denied())
        app.endProcess()

        assertFalse(client(KyberwareConsent.granted()).consent.attribution)
    }

    @Test
    fun anUpdateOfTheSdkKeepsTheInstallation() {
        // The names in 1.0.0-a1 to 1.0.0-a3. Without this marker, a start deletes everything.
        assertTrue(File(dir, "net.kyberware.sdk.installed").createNewFile())
        app.getSharedPreferences("net.kyberware.sdk.install.plain", Context.MODE_PRIVATE).edit().putString("install_id", "id").commit()

        assertEquals("id", client().installId)
    }

    @Test
    fun theInstallationIdStays_whenNoMarkerCanBeWritten() {
        app = FakeApp(File(dir, "missing"))
        val installId = client().installId
        app.endProcess()

        assertEquals(installId, client().installId)
    }

    // ---------------------------------------------------------------------------------------------
    // The caller of resolve
    // ---------------------------------------------------------------------------------------------

    @Test
    fun resolveWritesNoFileOnTheThreadOfTheCaller() {
        val writers = CopyOnWriteArrayList<Thread>()
        val client = client(KyberwareConsent.granted())
        app.beforeWrite = { if (!isMarkingTheAnswer()) writers += Thread.currentThread() }

        runBlocking { client.resolve() }

        assertEquals(3, writers.size, "the referrer, the answer, and the note about first_open")
        assertFalse(Thread.currentThread() in writers, "an app calls resolve() on its main thread")

        app.beforeWrite = { writers += Thread.currentThread() }
        runBlocking { client.resolve() }
        assertEquals(3, writers.size, "a later call writes nothing")
    }

    /** This one does not wait for the file, see [StateStore.markAnswerDelivered]. */
    private fun isMarkingTheAnswer() = Throwable().stackTrace.any { it.methodName == "markAnswerDelivered" }

    @Test
    fun aMatchIsNotLost_whenTheCallerWasCancelledWhileItWasWritten() = runBlocking {
        for (processEnds in listOf(false, true)) {
            app = FakeApp(File(dir, "$processEnds").apply { mkdirs() })
            requests.clear()
            val client = client(KyberwareConsent.granted())
            val caller = async(Dispatchers.Default, CoroutineStart.LAZY) { client.resolve() }
            // The activity goes away, for example at a rotation. The first write is the one of the referrer.
            var writes = 0
            app.beforeWrite = { if (++writes == 2) caller.cancel() }
            assertThrows<CancellationException> { runBlocking { caller.await() } }
            app.beforeWrite = {}
            assertTrue(stored.cachedResolve()!!.link.matched)
            if (processEnds) app.endProcess()

            val next = if (processEnds) client(KyberwareConsent.granted()) else client

            assertNull(next.cachedLink, "an app acts on a match only when it was not here before the call")
            assertTrue(next.resolve().matched)
            assertTrue(next.cachedLink!!.matched)
            assertEquals(1, requests.size)
            app.endProcess()
            assertTrue(client(KyberwareConsent.granted()).cachedLink!!.matched, "the note about the new answer is gone")
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The logger
    // ---------------------------------------------------------------------------------------------

    @Test
    fun theLoggerCanCallTheSdkFromEachThread() {
        var started: KyberwareClient? = null
        val logger = CallingLogger { started?.track(KyberwareEvent.linkOpen("https://links.example.test/aB3xK9pQ")) }
        val client = client(KyberwareConsent.granted()) { maxQueueSize(1).logLevel(KyberwareLogLevel.DEBUG).logger(logger) }
        started = client
        // A folder in the place of the temporary file makes each write of the events fail.
        assertTrue(File(dir, "net.kyberware.sdk/${EventQueue.FILE_NAME}.tmp/folder").mkdirs())

        client.track(KyberwareEvent.session())
        client.track(KyberwareEvent.session())
        app.isDiskFull = true
        client.setConsent(KyberwareConsent.denied())
        client.track(KyberwareEvent.session())

        for (line in listOf("event buffer could not be persisted", "event buffer full", "could not be stored", "session dropped")) {
            assertTrue(logger.lines.any { it.contains(line) }, "$line in ${logger.lines}")
        }
        assertEquals(emptyList<String>(), logger.stuck)
    }

    @Test
    fun theLoggerCanStartTheSdkFromEachThread() {
        var start = {}
        val logger = CallingLogger { start() }
        val config = config(KyberwareConsent.denied()) { logLevel(KyberwareLogLevel.INFO).logger(logger) }
        start = { Kyberware.initialize(app, config) }

        Kyberware.initialize(app, config)
        app.canDelete = false
        Kyberware.deleteLocalData(app)

        for (line in listOf("initialised", "could not be deleted")) {
            assertTrue(logger.lines.any { it.contains(line) }, "$line in ${logger.lines}")
        }
        assertEquals(emptyList<String>(), logger.stuck)
        app.canDelete = true
        Kyberware.deleteLocalData(app)
    }

    @Test
    fun aLoggerThatThrows_doesNotEndTheApp() {
        // A logger that writes a file. Kotlin does not make it declare the exception.
        val logger = KyberwareLogger { _, _, _ -> throw IOException("no space") }
        val client = client(KyberwareConsent.granted()) { logLevel(KyberwareLogLevel.DEBUG).logger(logger) }
        assertTrue(File(dir, "net.kyberware.sdk/${EventQueue.FILE_NAME}.tmp/folder").mkdirs())
        app.isDiskFull = true

        client.track(KyberwareEvent.session())
        client.setConsent(KyberwareConsent.denied())

        assertFalse(client.consent.attribution)
    }

    // ---------------------------------------------------------------------------------------------
    // deleteLocalData
    // ---------------------------------------------------------------------------------------------

    @Test
    fun deleteLocalData_stopsTheClientAndLeavesNothing() = runBlocking {
        val client = client(KyberwareConsent.granted())
        client.resolve()
        client.track(KyberwareEvent.session())
        val installId = client.installId
        assertEquals(1, app.watchers.size)
        // An app that has androidx.security keeps the installation ID in this file.
        app.getSharedPreferences(InstallIdStore.ENCRYPTED_FILE, Context.MODE_PRIVATE).edit().putString("install_id", installId).commit()

        client.close()
        assertTrue(KyberwareClient.deleteLocalData(app))
        client.track(KyberwareEvent.session())
        client.setConsent(KyberwareConsent.granted())
        client.flush()
        assertThrows<KyberwareException.Configuration> { runBlocking { client.resolve() } }
        assertThrows<KyberwareException.Configuration> { runBlocking { client.resolveLink(OPEN) } }

        assertNull(client.cachedLink, "an app can still hold the client")
        assertEquals(emptyList<String>(), app.leftovers())
        assertEquals(0, app.watchers.size, "the SDK does not report the opens of links anymore")
        assertNotEquals(installId, client().installId)
    }

    @Test
    fun deleteLocalData_aRunningResolveGivesNoMatchAndStoresNothing() = runBlocking {
        val client = client(KyberwareConsent.granted())
        whileRunning = {
            client.close()
            KyberwareClient.deleteLocalData(app)
        }

        assertEquals(NO_MATCH, client.resolve())

        assertEquals(emptyList<String>(), app.leftovers())
    }

    @Test
    fun deleteLocalData_beforeTheCallerHasTheStoredAnswer_bringsNothingBack() = runBlocking {
        var started: KyberwareClient? = null
        val logger = KyberwareLogger { _, message, _ ->
            if (message.startsWith("resolved")) {
                started!!.close()
                KyberwareClient.deleteLocalData(app)
            }
        }
        val client = client(KyberwareConsent.granted()) { logLevel(KyberwareLogLevel.INFO).logger(logger) }
        started = client

        client.resolve()

        assertEquals(emptyList<String>(), app.leftovers())
    }

    @Test
    fun deleteLocalData_eachCallbackStillGetsItsOneAnswer() = runBlocking {
        val client = client(KyberwareConsent.granted())
        whileRunning = { client.close() }

        assertEquals(NO_MATCH, client.answerToCallback().getOrThrow(), "a running call")

        assertTrue(client.answerToCallback().exceptionOrNull() is KyberwareException.Configuration, "a later call")
    }

    @Test
    fun deleteLocalData_thatEndedInTheMiddle_isCompletedByTheNextStart() {
        val client = client(KyberwareConsent.granted())
        client.track(KyberwareEvent.linkOpen("https://links.example.test/aB3xK9pQ"))
        app.endProcess()
        // The marker is the first thing that goes, so this is what a deletion leaves when the process ends in it.
        assertTrue(dir.listFiles()!!.single { it.isFile }.delete())

        val next = client()

        assertNotEquals(client.installId, next.installId)
        assertEquals("", waiting, "an event of the old installation must not go out with the new ID")
    }

    @Test
    fun deleteLocalData_afterAFirstStartThatFailed_leavesNothing() {
        for (isFull in listOf(true, false)) {
            app.isDiskFull = isFull
            app.canDelete = isFull
            client().close()
            app.isDiskFull = false
            app.canDelete = true

            assertTrue(KyberwareClient.deleteLocalData(app))

            assertEquals(emptyList<String>(), app.leftovers(), "full: $isFull")
        }
    }

    @Test
    fun deleteLocalData_worksWithoutInitialize_andTheNextStartIsANewInstallation() {
        val config = config(KyberwareConsent.denied())
        val first = Kyberware.initialize(app, config).installId
        Kyberware.deleteLocalData(app)
        assertFalse(Kyberware.isInitialized)
        assertEquals(emptyList<String>(), app.leftovers())

        // The process has ended in the meantime: nothing is initialised, but there can be data of an earlier start.
        app.getSharedPreferences(StateStore.FILE, Context.MODE_PRIVATE).edit().putBoolean(StateStore.KEY_FIRST_OPEN, true).commit()
        Kyberware.deleteLocalData(app)
        assertEquals(emptyList<String>(), app.leftovers())

        assertNotEquals(first, Kyberware.initialize(app, config).installId)
        Kyberware.deleteLocalData(app)
    }

    @Test
    fun deleteLocalData_theAppCanGoOnWithItsCalls() = runBlocking {
        val logger = RecordingLogger()
        Kyberware.initialize(app, config(KyberwareConsent.granted()) { logLevel(KyberwareLogLevel.WARN).logger(logger) })
        Kyberware.deleteLocalData(app)

        // An app has these calls in many places, for example in onCreate after a rotation.
        repeat(2) {
            Kyberware.track(KyberwareEvent.session())
            Kyberware.flush()
            assertNull(Kyberware.handleIntent(Intent()))
        }

        assertEquals(emptyList<String>(), app.leftovers())
        assertEquals(1, logger.lines.size, "${logger.lines}")
        assertTrue(answerToCallback { Kyberware.resolve(it) }.exceptionOrNull() is KyberwareException.Configuration)
        assertTrue(answerToCallback { Kyberware.resolveLink(OPEN, it) }.exceptionOrNull() is KyberwareException.Configuration)
        assertThrows<KyberwareException.Configuration> { runBlocking { Kyberware.resolve() } }
        assertThrows<KyberwareException.Configuration>("the decision would be lost") { Kyberware.setConsent(KyberwareConsent.granted()) }
        Unit
    }

    /** Without them, [Kyberware.handleIntent] would return no link, and the app would open no screen. */
    @Test
    fun deleteLocalData_theHostsOfTheAppLinksStayInForce() {
        for (hosts in listOf(setOf("links.example.test"), setOf("go.example.test", "links.example.test"), emptySet())) {
            Kyberware.initialize(app, config(KyberwareConsent.denied()) { linkHosts(hosts) })
            Kyberware.deleteLocalData(app)

            assertEquals(hosts, Kyberware.linkHandlerWithoutClient?.linkHosts)
        }
    }

    @Test
    fun deleteLocalData_withoutLinkHosts_noLinkCountsEither() {
        val logger = RecordingLogger()
        Kyberware.initialize(app, config(KyberwareConsent.denied()) { logLevel(KyberwareLogLevel.WARN).logger(logger) })
        Kyberware.deleteLocalData(app)

        repeat(2) { assertNull(Kyberware.linkHandlerWithoutClient?.reportedUrl("https", "links.example.test", -1, "/aB3xK9pQ")) }

        assertEquals(1, logger.lines.count { it.contains("linkHosts is empty") }, "${logger.lines}")
    }

    @Test
    fun beforeTheFirstConfigurationOfAProcess_noLinkCounts() {
        // Each test of this process can have been the first one.
        Kyberware::class.java.getDeclaredField("linkHandlerWithoutClient").apply { isAccessible = true }.set(null, null)

        assertNull(Kyberware.linkHandlerWithoutClient)
        assertNull(Kyberware.handleIntent(Intent()))
    }

    @Test
    fun deleteLocalData_aClientThatTheAppStillHolds_saysThatItLosesTheDecision() {
        val logger = RecordingLogger()
        val config = config(KyberwareConsent.denied()) { logLevel(KyberwareLogLevel.WARN).logger(logger) }
        val old = Kyberware.initialize(app, config)
        Kyberware.deleteLocalData(app)
        val next = Kyberware.initialize(app, config)

        repeat(2) { old.track(KyberwareEvent.session()) }
        old.flush()
        repeat(2) { old.setConsent(KyberwareConsent.granted()) }

        assertFalse(next.consent.attribution)
        assertEquals(1, logger.lines.count { it.startsWith("WARN") }, "${logger.lines}")
        assertEquals(2, logger.lines.count { it.startsWith("ERROR setConsent") }, "${logger.lines}")
        Kyberware.deleteLocalData(app)
    }

    private suspend fun KyberwareClient.answerToCallback() = answerToCallback { resolve(ResolveOptions.NONE, it) }

    /** Calls a variant for Java and waits for its answer. */
    private suspend fun answerToCallback(call: (KyberwareCallback<DeferredLink>) -> Unit): Result<DeferredLink> {
        val result = CompletableDeferred<Result<DeferredLink>>()
        call(
            object : KyberwareCallback<DeferredLink> {
                override fun onSuccess(result: DeferredLink) = check(result(Result.success(result)))

                override fun onFailure(error: KyberwareException) = check(result(Result.failure(error)))

                private fun result(value: Result<DeferredLink>): Boolean = result.complete(value)
            },
        )
        return withTimeout(10_000L) { result.await() }
    }

    private companion object {
        const val REFERRER = "dl_cid%3DaB3xK9pQ%26utm_source%3Dfb"
        const val MATCH = WireModelsTest.RESOLVE_RESPONSE_LITERAL
        const val FINAL_NO_MATCH = """{"matched":false,"match_type":"none","confidence":0,"params":{},"expires_in":0}"""
        const val NOT_FINAL_NO_MATCH = """{"matched":false,"match_type":"none","confidence":0,"params":{},"expires_in":2592000}"""
        val NO_MATCH = DeferredLink(matched = false, matchType = MatchType.NONE, confidence = 0.0, expiresIn = 2_592_000)
        val OPEN = AppLinkOpen(url = "https://links.example.test/aB3xK9pQ", reportedUrl = "https://links.example.test/aB3xK9pQ")
    }
}
