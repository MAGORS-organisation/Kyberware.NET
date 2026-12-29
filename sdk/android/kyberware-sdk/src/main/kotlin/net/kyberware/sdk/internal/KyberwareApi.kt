package net.kyberware.sdk.internal

import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.serialization.SerializationException
import okhttp3.Call
import okhttp3.Callback
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import net.kyberware.sdk.DeferredLink
import net.kyberware.sdk.KyberwareConfig
import net.kyberware.sdk.KyberwareConsent
import net.kyberware.sdk.KyberwareException
import net.kyberware.sdk.ResolveOptions
import java.io.IOException
import java.io.InterruptedIOException
import java.net.SocketTimeoutException
import java.text.ParseException
import java.text.SimpleDateFormat
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

/**
 * The HTTP client of the SDK plane: `POST /v1/resolve` and `POST /v1/events`.
 *
 * Every request carries `Authorization: Bearer <sdkKey>`, `Content-Type: application/json` and a
 * fresh W3C `traceparent`. Redirects are disabled on the derived [OkHttpClient]: a bearer
 * key must never be replayed to wherever a misconfigured proxy points. Non success answers are
 * turned into [KyberwareException.Http] with the RFC 9457 problem document parsed and `Retry-After`
 * honoured; a 2xx body the SDK cannot use is [KyberwareException.Malformed].
 *
 * Privacy rules enforced here: the `signals` object is attached to a resolve request **only** when
 * the application has the option [KyberwareConfig.probabilisticSignals] **and** the user consented
 * ([KyberwareConsent.allowsDeviceSignals]). The Install Referrer, a claim code and a login key are attached only
 * with [KyberwareConsent.attribution]. Otherwise the member is absent, not empty.
 *
 * @param config the SDK configuration.
 * @param signalsProvider collects the coarse device signals on demand. Invoked only when both
 * gates above are open, so a caller that never consents never has signals computed at all.
 * @param log the SDK log; status codes only, never a body, key or URL query.
 * @param baseClient the client to derive from, see [KyberwareConfig.okHttpClient].
 */
internal class KyberwareApi(
    private val config: KyberwareConfig,
    private val signalsProvider: () -> SignalsWire?,
    private val log: SdkLog,
    baseClient: OkHttpClient? = config.okHttpClient,
) {
    private val client: OkHttpClient = (baseClient?.newBuilder() ?: OkHttpClient.Builder())
        .connectTimeout(config.connectTimeoutMillis, TimeUnit.MILLISECONDS)
        .readTimeout(config.readTimeoutMillis, TimeUnit.MILLISECONDS)
        .writeTimeout(config.readTimeoutMillis, TimeUnit.MILLISECONDS)
        .callTimeout(config.connectTimeoutMillis + config.readTimeoutMillis, TimeUnit.MILLISECONDS)
        .followRedirects(false)
        .followSslRedirects(false)
        .retryOnConnectionFailure(false)
        .build()

    /**
     * Builds the `POST /v1/resolve` body. Separate from [resolve] so the consent gate is testable
     * without a server.
     *
     * @param installId the persisted installation identifier.
     * @param appVersion host application version.
     * @param osVersion `Build.VERSION.RELEASE`.
     * @param referrer the raw Install Referrer; `null` when unavailable. Dropped without
     * attribution consent.
     * @param options explicit evidence from the application; the claim code is already normalised. Dropped
     * without attribution consent.
     * @param consent the consent state at call time.
     */
    fun resolveRequest(
        installId: String,
        appVersion: String?,
        osVersion: String?,
        referrer: String?,
        options: ResolveOptions,
        consent: KyberwareConsent,
    ): ResolveRequest {
        val signals = if (config.probabilisticSignals && consent.allowsDeviceSignals) signalsProvider() else null
        return ResolveRequest(
            installId = installId,
            platform = PLATFORM_ANDROID,
            appVersion = appVersion,
            osVersion = osVersion,
            referrer = if (consent.attribution) InstallReferrerParser.clip(referrer) else null,
            claimCode = options.claimCode?.takeIf { consent.attribution && it.isNotBlank() },
            loginKey = options.loginKey?.takeIf { consent.attribution && it.isNotBlank() },
            signals = signals,
            consent = consent.toWire(),
        )
    }

    /**
     * `POST /v1/resolve`.
     *
     * @return the parsed and validated answer.
     * @throws KyberwareException on any failure; see the class documentation for the mapping.
     */
    suspend fun resolve(request: ResolveRequest): DeferredLink {
        val body = KyberwareJson.encodeToString(ResolveRequest.serializer(), request)
        val text = post(RESOLVE_PATH, body)
        val response = try {
            KyberwareJson.decodeFromString(ResolveResponse.serializer(), text)
        } catch (e: SerializationException) {
            throw KyberwareException.Malformed("resolve response is not a ResolveResponseDto", e)
        } catch (e: IllegalArgumentException) {
            throw KyberwareException.Malformed("resolve response is not a ResolveResponseDto", e)
        }
        return response.toDeferredLink(::warnUnknownMatchType)
    }

    /**
     * `POST /v1/resolve-link`. Same response shape as `/v1/resolve`: `matched` with `match_type`
     * `direct_open` and the link's `deeplink_path`, or `matched: false`.
     */
    suspend fun resolveLink(request: ResolveLinkRequest): DeferredLink {
        val body = KyberwareJson.encodeToString(ResolveLinkRequest.serializer(), request)
        val text = post(RESOLVE_LINK_PATH, body)
        val response = try {
            KyberwareJson.decodeFromString(ResolveResponse.serializer(), text)
        } catch (e: SerializationException) {
            throw KyberwareException.Malformed("resolve-link response is not a ResolveResponseDto", e)
        } catch (e: IllegalArgumentException) {
            throw KyberwareException.Malformed("resolve-link response is not a ResolveResponseDto", e)
        }
        return response.toDeferredLink(::warnUnknownMatchType)
    }

    private fun warnUnknownMatchType(raw: String) {
        log.warn("unknown match_type '$raw' from the engine, treated as none; update the SDK")
    }

    /**
     * `POST /v1/events`. The server answers 202 with the accepted and rejected counters.
     *
     * @throws KyberwareException on any failure. [KyberwareException.isRetriable] tells the queue whether to
     * keep the batch.
     */
    suspend fun sendEvents(batch: EventBatch): EventBatchAccepted {
        if (batch.events.isEmpty() || batch.events.size > MAX_EVENTS_PER_BATCH) {
            throw KyberwareException.InvalidArgument("a batch carries 1 to $MAX_EVENTS_PER_BATCH events, not ${batch.events.size}")
        }
        val body = KyberwareJson.encodeToString(EventBatch.serializer(), batch)
        val text = post(EVENTS_PATH, body)
        if (text.isBlank()) return EventBatchAccepted()
        return try {
            KyberwareJson.decodeFromString(EventBatchAccepted.serializer(), text)
        } catch (_: SerializationException) {
            // The batch was accepted; a counter the SDK cannot read changes nothing.
            EventBatchAccepted()
        } catch (_: IllegalArgumentException) {
            EventBatchAccepted()
        }
    }

    /** Sends one request and returns the body of a 2xx answer. */
    private suspend fun post(path: String, json: String): String {
        // Bytes, not a String body: OkHttp appends "; charset=utf-8" to a String body's media type
        // and the wire contract names the type as exactly `application/json`.
        val request = Request.Builder()
            .url(config.endpoint + path)
            .post(json.toByteArray(Charsets.UTF_8).toRequestBody(JSON_MEDIA_TYPE))
            .header("Authorization", "Bearer " + config.sdkKey)
            .header("Content-Type", "application/json")
            .header("Accept", "application/json, application/problem+json")
            .header("traceparent", TraceContext.newTraceparent())
            .header("User-Agent", USER_AGENT)
            .build()
        val response = execute(client.newCall(request))
        response.use { r ->
            val text = try {
                r.body?.string() ?: ""
            } catch (e: IOException) {
                throw KyberwareException.Network("reading the response failed", e)
            }
            log.debug("POST $path -> ${r.code}")
            if (r.isSuccessful) {
                if (text.isBlank() && (path == RESOLVE_PATH || path == RESOLVE_LINK_PATH)) {
                    throw KyberwareException.Malformed("HTTP ${r.code} without a JSON body")
                }
                return text
            }
            throw httpFailure(r, text)
        }
    }

    private fun httpFailure(response: Response, text: String): KyberwareException.Http {
        val problem = parseProblem(text)?.toProblemDocument()
        val retryAfter = parseRetryAfter(response.header("Retry-After"))
        return KyberwareException.Http(status = response.code, problem = problem, retryAfterMillis = retryAfter)
    }

    private suspend fun execute(call: Call): Response = suspendCancellableCoroutine { continuation ->
        continuation.invokeOnCancellation { call.cancel() }
        call.enqueue(
            object : Callback {
                override fun onFailure(call: Call, e: IOException) {
                    if (continuation.isCancelled) return
                    val failure: KyberwareException = when {
                        e is SocketTimeoutException || e is InterruptedIOException && e.message == "timeout" ->
                            KyberwareException.Timeout("request to ${call.request().url.encodedPath} timed out", e)
                        else -> KyberwareException.Network("request to ${call.request().url.encodedPath} failed", e)
                    }
                    continuation.resumeWithException(failure)
                }

                override fun onResponse(call: Call, response: Response) {
                    if (continuation.isCancelled) {
                        response.close()
                        return
                    }
                    continuation.resume(response)
                }
            },
        )
    }

    internal companion object {
        const val RESOLVE_PATH: String = "/v1/resolve"
        const val RESOLVE_LINK_PATH: String = "/v1/resolve-link"
        const val EVENTS_PATH: String = "/v1/events"
        const val USER_AGENT: String = "kyberware-android/" + net.kyberware.sdk.BuildConfig.SDK_VERSION

        private val JSON_MEDIA_TYPE = "application/json".toMediaType()

        /** Parses a problem document body; anything that is not one yields `null`. */
        fun parseProblem(text: String): ProblemWire? {
            if (text.isBlank()) return null
            return try {
                KyberwareJson.decodeFromString(ProblemWire.serializer(), text)
            } catch (_: SerializationException) {
                null
            } catch (_: IllegalArgumentException) {
                null
            }
        }

        /**
         * Parses `Retry-After` (delay-seconds or an HTTP-date) into milliseconds, clamped to
         * [MAX_RETRY_AFTER_MILLIS] so malformed headers cannot overflow `Long` or stall the queue.
         *
         * @param header the raw header value, `null` when absent.
         * @param nowMillis the current time, for the HTTP-date form.
         * @return the delay, or `null` when the header is absent or unreadable.
         */
        fun parseRetryAfter(header: String?, nowMillis: Long = System.currentTimeMillis()): Long? {
            val trimmed = header?.trim().orEmpty()
            if (trimmed.isEmpty()) return null
            if (trimmed.all { it in '0'..'9' }) {
                val seconds = trimmed.toLongOrNull() ?: return MAX_RETRY_AFTER_MILLIS
                return seconds.coerceAtMost(MAX_RETRY_AFTER_MILLIS / 1_000L) * 1_000L
            }
            val format = SimpleDateFormat("EEE, dd MMM yyyy HH:mm:ss zzz", Locale.US)
            format.timeZone = TimeZone.getTimeZone("GMT")
            return try {
                val at = format.parse(trimmed)?.time ?: return null
                (at - nowMillis).coerceIn(0L, MAX_RETRY_AFTER_MILLIS)
            } catch (_: ParseException) {
                null
            }
        }

        const val MAX_RETRY_AFTER_MILLIS: Long = 5 * 60 * 1_000L
    }
}
