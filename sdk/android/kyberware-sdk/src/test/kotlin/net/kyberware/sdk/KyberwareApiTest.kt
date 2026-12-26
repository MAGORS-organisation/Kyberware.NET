package net.kyberware.sdk

import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.jupiter.api.AfterEach
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.BeforeEach
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.assertThrows
import net.kyberware.sdk.internal.KyberwareApi
import net.kyberware.sdk.internal.KyberwareJson
import net.kyberware.sdk.internal.EventBatch
import net.kyberware.sdk.internal.ResolveRequest
import net.kyberware.sdk.internal.SignalsWire
import net.kyberware.sdk.internal.TraceContext
import net.kyberware.sdk.internal.toWire

/** The HTTP client against a `MockWebServer` standing in for `kyberware-control`. */
class KyberwareApiTest {
    private lateinit var server: MockWebServer
    private var signalsRequested = 0

    @BeforeEach
    fun start() {
        server = MockWebServer()
        server.start()
        signalsRequested = 0
    }

    @AfterEach
    fun stop() {
        server.shutdown()
    }

    private fun config(probabilisticSignals: Boolean = false, configure: KyberwareConfig.Builder.() -> Unit = {}): KyberwareConfig =
        KyberwareConfig.builder("http://127.0.0.1:${server.port}", "kybsdk_test")
            .probabilisticSignals(probabilisticSignals)
            .logLevel(KyberwareLogLevel.OFF)
            .apply(configure)
            .build()

    private fun api(config: KyberwareConfig = config()): KyberwareApi = KyberwareApi(
        config = config,
        signalsProvider = {
            signalsRequested++
            SignalsWire(language = "sk-SK", screen = "1080x2400", tzOffset = 120)
        },
        log = silentLog(),
    )

    private fun contractRequest(api: KyberwareApi, consent: KyberwareConsent = KyberwareConsent.granted(CONTRACT_MOMENT_MILLIS)): ResolveRequest =
        api.resolveRequest(
            installId = CONTRACT_INSTALL_ID,
            appVersion = "3.4.1",
            osVersion = "15",
            referrer = "dl_cid%3DaB3xK9pQ%26utm_source%3Dfb",
            options = ResolveOptions.NONE,
            consent = consent,
        )

    @Test
    fun resolve_postsTheContractBodyWithTheRequiredHeaders() {
        server.enqueue(json(200, WireModelsTest.RESOLVE_RESPONSE_LITERAL))
        val api = api(config(probabilisticSignals = true))

        val link = runBlocking { api.resolve(contractRequest(api)) }

        val recorded = server.takeRequest()
        assertEquals("POST", recorded.method)
        assertEquals("/v1/resolve", recorded.path)
        assertEquals("Bearer kybsdk_test", recorded.getHeader("Authorization"))
        assertTrue(recorded.getHeader("Content-Type").orEmpty().startsWith("application/json"), "Content-Type: ${recorded.getHeader("Content-Type")}")
        assertTrue(TraceContext.PATTERN.matches(recorded.getHeader("traceparent").orEmpty()), "traceparent must be W3C shaped")
        assertEquals("kyberware-android/" + Kyberware.VERSION, recorded.getHeader("User-Agent"))
        assertEquals(WireModelsTest.RESOLVE_REQUEST_LITERAL, recorded.body.readUtf8())
        assertEquals(MatchType.INSTALL_REFERRER, link.matchType)
        assertEquals("aB3xK9pQ", link.clickId)
        assertTrue(link.isDeterministic)
    }

    @Test
    fun resolve_sendsAFreshTraceparentPerRequest() {
        server.enqueue(json(200, WireModelsTest.RESOLVE_RESPONSE_LITERAL))
        server.enqueue(json(200, WireModelsTest.RESOLVE_RESPONSE_LITERAL))
        val api = api()

        runBlocking {
            api.resolve(contractRequest(api))
            api.resolve(contractRequest(api))
        }

        val first = server.takeRequest().getHeader("traceparent")
        val second = server.takeRequest().getHeader("traceparent")
        assertNotNull(first)
        assertTrue(first != second)
    }

    @Test
    fun signals_areOmittedEntirelyWithoutAttributionConsent() {
        val api = api(config(probabilisticSignals = true))
        val consent = KyberwareConsent(analytics = true, attribution = false, timestampMillis = CONTRACT_MOMENT_MILLIS)

        val request = contractRequest(api, consent)

        assertNull(request.signals)
        assertNull(request.referrer, "the Install Referrer is not transmitted without attribution consent")
        assertEquals(0, signalsRequested, "signals must not even be collected without consent")
        val body = KyberwareJson.encodeToString(ResolveRequest.serializer(), request)
        assertFalse(body.contains("signals"), "the member is absent, not empty: $body")
        assertFalse(body.contains("referrer"), "the member is absent, not empty: $body")
        assertTrue(body.contains(""""consent":{"analytics":true,"attribution":false,"ts":"2026-09-03T10:00:00+00:00"}"""))
    }

    @Test
    fun evidence_isOmittedEntirelyWithoutAttributionConsent() {
        val request = api().resolveRequest(
            installId = CONTRACT_INSTALL_ID,
            appVersion = null,
            osVersion = null,
            referrer = "dl_cid%3DaB3xK9pQ",
            options = ResolveOptions(claimCode = "ACDEFG", loginKey = "hashed"),
            consent = KyberwareConsent.analyticsOnly(CONTRACT_MOMENT_MILLIS),
        )

        assertNull(request.referrer)
        assertNull(request.claimCode)
        assertNull(request.loginKey)
    }

    @Test
    fun signals_areOmittedWhenTheOperatorDidNotOptInEvenWithConsent() {
        val api = api(config(probabilisticSignals = false))

        val request = contractRequest(api, KyberwareConsent.granted(CONTRACT_MOMENT_MILLIS))

        assertNull(request.signals)
        assertEquals(0, signalsRequested)
    }

    @Test
    fun signals_areOmittedForTheUnrecordedDefaultConsent() {
        val api = api(config(probabilisticSignals = true))

        val request = contractRequest(api, KyberwareConsent.denied())

        assertNull(request.signals)
        assertNull(request.consent, "an unrecorded decision is not sent as an explicit refusal")
    }

    @Test
    fun signals_areAttachedOnlyWhenBothGatesAreOpen() {
        val api = api(config(probabilisticSignals = true))

        val request = contractRequest(api, KyberwareConsent.granted(CONTRACT_MOMENT_MILLIS))

        assertEquals(SignalsWire(language = "sk-SK", screen = "1080x2400", tzOffset = 120), request.signals)
        assertEquals(1, signalsRequested)
    }

    @Test
    fun resolveRequest_carriesTheEvidenceAndClipsTheReferrer() {
        val api = api()
        val longReferrer = "dl_cid=x&pad=" + "a".repeat(2000)

        val request = api.resolveRequest(
            installId = CONTRACT_INSTALL_ID,
            appVersion = null,
            osVersion = null,
            referrer = longReferrer,
            options = ResolveOptions(claimCode = "ACDEFG", loginKey = "hashed"),
            consent = KyberwareConsent.granted(CONTRACT_MOMENT_MILLIS),
        )

        assertEquals("ACDEFG", request.claimCode)
        assertEquals("hashed", request.loginKey)
        assertEquals(1024, request.referrer!!.length)
        assertEquals("android", request.platform)
    }

    @Test
    fun rateLimit_isReportedWithTheProblemAndRetryAfter() {
        server.enqueue(
            MockResponse()
                .setResponseCode(429)
                .setHeader("Content-Type", "application/problem+json")
                .setHeader("Retry-After", "30")
                .setBody(
                    """{"type":"https://problems.example/problems/rate-limited","title":"Too many requests","status":429,"detail":"Slow down.","instance":"/v1/resolve"}""",
                ),
        )
        val api = api()

        val failure = assertThrows<KyberwareException.Http> { runBlocking { api.resolve(contractRequest(api)) } }

        assertEquals(429, failure.status)
        assertTrue(failure.isRateLimited)
        assertTrue(failure.isRetriable)
        assertEquals(30_000L, failure.retryAfterMillis)
        assertEquals(ProblemDocument.CODE_RATE_LIMITED, failure.problem?.code)
        assertEquals("Too many requests", failure.problem?.title)
        assertEquals(429, failure.problem?.status)
        assertEquals("Slow down.", failure.problem?.detail)
        assertEquals("/v1/resolve", failure.problem?.instance)
        assertEquals("Too many requests", failure.message)
    }

    @Test
    fun claimCodeFailure_exposesReasonAndCanReissue() {
        server.enqueue(
            MockResponse()
                .setResponseCode(400)
                .setHeader("Content-Type", "application/problem+json")
                .setBody(
                    """{"type":"https://problems.example/problems/claim-code-invalid","title":"Claim code invalid","status":400,"reason":"expired","can_reissue":true,"errors":{"claim_code":["expired"]}}""",
                ),
        )
        val api = api()

        val failure = assertThrows<KyberwareException.Http> { runBlocking { api.resolve(contractRequest(api)) } }

        assertEquals(400, failure.status)
        assertTrue(failure.isClaimCodeInvalid)
        assertFalse(failure.isRetriable)
        assertEquals("expired", failure.problem?.reason)
        assertEquals(true, failure.problem?.canReissue)
    }

    @Test
    fun unauthorized_isNotRetriable() {
        server.enqueue(MockResponse().setResponseCode(401).setBody(""))
        val api = api()

        val failure = assertThrows<KyberwareException.Http> { runBlocking { api.resolve(contractRequest(api)) } }

        assertTrue(failure.isUnauthorized)
        assertFalse(failure.isRetriable)
        assertNull(failure.problem)
        assertNull(failure.retryAfterMillis)
        assertEquals("HTTP 401", failure.message)
    }

    @Test
    fun serverError_isRetriable() {
        server.enqueue(MockResponse().setResponseCode(503).setBody("<html>gateway</html>"))
        val api = api()

        val failure = assertThrows<KyberwareException.Http> { runBlocking { api.resolve(contractRequest(api)) } }

        assertEquals(503, failure.status)
        assertTrue(failure.isRetriable)
        assertNull(failure.problem, "an HTML error page is not a problem document")
    }

    @Test
    fun malformedSuccessBody_isRefusedNotGuessed() {
        // match_type is mandatory: without it there is nothing to read, not even "none".
        server.enqueue(json(200, """{"matched":true,"confidence":1.0}"""))
        val api = api()

        assertThrows<KyberwareException.Malformed> { runBlocking { api.resolve(contractRequest(api)) } }
    }

    @Test
    fun unknownMatchType_isReadAsNone_notRefused() {
        server.enqueue(json(200, """{"matched":true,"match_type":"telepathy","confidence":1.0}"""))
        val api = api()

        val link = runBlocking { api.resolve(contractRequest(api)) }

        assertEquals(MatchType.NONE, link.matchType)
        assertFalse(link.isDeterministic)
    }

    @Test
    fun emptySuccessBody_isMalformed() {
        server.enqueue(MockResponse().setResponseCode(200).setBody(""))
        val api = api()

        assertThrows<KyberwareException.Malformed> { runBlocking { api.resolve(contractRequest(api)) } }
    }

    @Test
    fun redirects_areNotFollowed() {
        server.enqueue(MockResponse().setResponseCode(307).setHeader("Location", "http://127.0.0.1:${server.port}/elsewhere"))
        val api = api()

        val failure = assertThrows<KyberwareException.Http> { runBlocking { api.resolve(contractRequest(api)) } }

        assertEquals(307, failure.status)
        assertEquals(1, server.requestCount, "the bearer key must not be replayed to a redirect target")
    }

    @Test
    fun connectionFailure_isANetworkException() {
        // A second server, started and stopped here, leaves a port nobody listens on.
        val dead = MockWebServer()
        dead.start()
        val port = dead.port
        dead.shutdown()
        val config = KyberwareConfig.builder("http://127.0.0.1:$port", "kybsdk_test").logLevel(KyberwareLogLevel.OFF).build()
        val api = api(config)

        val failure = assertThrows<KyberwareException> { runBlocking { api.resolve(contractRequest(api)) } }

        assertTrue(failure is KyberwareException.Network || failure is KyberwareException.Timeout)
        assertTrue(failure.isRetriable)
    }

    @Test
    fun sendEvents_postsTheContractBatchAndReadsTheCounters() {
        server.enqueue(MockResponse().setResponseCode(202).setHeader("Content-Type", "application/json").setBody("""{"accepted":2,"rejected":0}"""))
        val api = api()
        val events = listOf(
            KyberwareEvent.linkOpen("https://link.example.sk/aB3xK9pQ", CONTRACT_MOMENT_MILLIS),
            KyberwareEvent(type = KyberwareEventType.CONVERSION, name = "purchase", value = 24.9, currency = "EUR", timestampMillis = CONTRACT_MOMENT_MILLIS + 300_000L),
        )
        val batch = EventBatch(installId = CONTRACT_INSTALL_ID, events = events.map { it.toWire(0L) })

        val accepted = runBlocking { api.sendEvents(batch) }

        val recorded = server.takeRequest()
        assertEquals("/v1/events", recorded.path)
        assertEquals("Bearer kybsdk_test", recorded.getHeader("Authorization"))
        assertEquals(WireModelsTest.EVENT_BATCH_LITERAL, recorded.body.readUtf8())
        assertEquals(2, accepted.accepted)
        assertEquals(0, accepted.rejected)
    }

    @Test
    fun sendEvents_acceptsAnEmpty202Body() {
        server.enqueue(MockResponse().setResponseCode(202).setBody(""))
        val api = api()

        val accepted = runBlocking { api.sendEvents(EventBatch(installId = "a", events = listOf(KyberwareEvent.session().toWire(0L)))) }

        assertEquals(0, accepted.accepted)
    }

    @Test
    fun sendEvents_refusesAnOversizedBatchLocally() {
        val api = api()
        val events = List(101) { KyberwareEvent.session().toWire(0L) }

        assertThrows<KyberwareException.InvalidArgument> { runBlocking { api.sendEvents(EventBatch(installId = "a", events = events)) } }
        assertEquals(0, server.requestCount)
    }

    @Test
    fun retryAfter_parsesSecondsAndHttpDates() {
        assertEquals(30_000L, KyberwareApi.parseRetryAfter("30"))
        assertEquals(0L, KyberwareApi.parseRetryAfter("0"))
        assertEquals(30_000L, KyberwareApi.parseRetryAfter("Thu, 03 Sep 2026 10:00:30 GMT", nowMillis = CONTRACT_MOMENT_MILLIS))
        assertEquals(0L, KyberwareApi.parseRetryAfter("Thu, 03 Sep 2026 09:00:00 GMT", nowMillis = CONTRACT_MOMENT_MILLIS), "a date in the past means now")
        assertNull(KyberwareApi.parseRetryAfter(null))
        assertNull(KyberwareApi.parseRetryAfter(""))
        assertNull(KyberwareApi.parseRetryAfter("soon"))
    }

    private fun json(status: Int, body: String): MockResponse =
        MockResponse().setResponseCode(status).setHeader("Content-Type", "application/json").setBody(body)
}
