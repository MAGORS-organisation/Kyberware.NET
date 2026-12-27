package net.kyberware.sdk.internal

import android.content.Intent
import android.net.Uri
import net.kyberware.sdk.AppLinkOpen
import net.kyberware.sdk.KyberwareEvent

/**
 * Turns an incoming `ACTION_VIEW` intent into a `link_open` report.
 *
 * A verified App Link opens the application straight from the operating system: no request ever
 * reaches the engine, so this report is the only evidence the click happened. Only `http` and
 * `https` data is reported; a custom scheme intent is ignored, because such links carry no
 * engine identifier and the SDK never transports anything over a custom scheme.
 *
 * What is sent is the scheme, host and path. The query string and fragment are stripped on the
 * device: the engine does not use them and they may carry personal data. The full
 * URL is never logged.
 *
 * @param enqueue where the event goes. Returns `false` when the SDK does not run and nothing takes it.
 * @param log the SDK log.
 * @property linkHosts the hosts whose links are reported and returned. Empty: each host.
 */
internal class AppLinkHandler(
    private val enqueue: (KyberwareEvent) -> Boolean,
    private val log: SdkLog,
    internal val linkHosts: Set<String>,
) {
    /**
     * Reports the intent's link when it is an `http(s)` `ACTION_VIEW`.
     *
     * The intent is marked once reported, so the same intent handed back by a configuration
     * change or by both `onCreate` and `onResume` produces one event, not several. An intent the
     * system relaunched from Recents (`FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY`) is the original
     * open delivered again and is not reported either.
     *
     * @param intent the intent, or `null`.
     * @return the open, or `null` when the intent is not a reportable link.
     */
    fun handle(intent: Intent?): AppLinkOpen? {
        if (intent == null) return null
        return try {
            if (intent.action != Intent.ACTION_VIEW) return null
            val data = intent.data ?: return null
            val reported = reportedUrl(data, linkHosts) ?: return null
            val open = AppLinkOpen(url = data.toString(), reportedUrl = reported)
            if (intent.getBooleanExtra(EXTRA_REPORTED, false)) return open
            intent.putExtra(EXTRA_REPORTED, true)
            if (intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return open
            if (enqueue(KyberwareEvent.linkOpen(reported))) {
                log.info("link_open reported for host ${data.host ?: "?"}")
            } else {
                // The SDK does not run. After the next start, the application can hand in the intent again.
                intent.removeExtra(EXTRA_REPORTED)
            }
            open
        } catch (e: RuntimeException) {
            // A hostile intent with an unparcelable extra must not crash the host.
            log.warn("intent could not be inspected", e)
            null
        }
    }

    /**
     * Marks the intent of an activity the system recreated from saved state as reported. Its
     * link was reported when the activity first started; the mark set then lives only in the
     * process, so after process death the restored intent would otherwise be reported again.
     */
    fun markReported(intent: Intent?) {
        try {
            if (intent != null && intent.action == Intent.ACTION_VIEW) intent.putExtra(EXTRA_REPORTED, true)
        } catch (e: RuntimeException) {
            log.warn("intent could not be inspected", e)
        }
    }

    internal companion object {
        /** Extra set on an intent once its link has been reported. */
        const val EXTRA_REPORTED: String = "net.kyberware.sdk.reported"

        /** The longest URL reported; anything longer is not a link a person clicked. */
        const val MAX_URL_LENGTH: Int = 2048

        /**
         * The reportable form of a URI: `scheme://host[:port]/path`, or `null` for a non http(s)
         * scheme, a missing host, an unconfigured host (when [allowedHosts] is non-empty) or an
         * oversized value.
         */
        fun reportedUrl(uri: Uri, allowedHosts: Set<String> = emptySet()): String? {
            val scheme = uri.scheme?.lowercase() ?: return null
            if (allowedHosts.isNotEmpty()) {
                if (scheme != "https") return null
            } else if (scheme != "https" && scheme != "http") {
                return null
            }
            if (!uri.isHierarchical) return null
            val host = uri.host?.lowercase()?.trimEnd('.')?.takeIf { it.isNotEmpty() } ?: return null
            if (allowedHosts.isNotEmpty() && host !in allowedHosts) return null
            val port = uri.port
            val path = uri.encodedPath?.takeIf { it.isNotEmpty() } ?: "/"
            val out = StringBuilder(scheme).append("://").append(host)
            if (port > 0 && port != defaultPort(scheme)) out.append(':').append(port)
            out.append(if (path.startsWith("/")) path else "/$path")
            if (out.length > MAX_URL_LENGTH) return null
            return out.toString()
        }

        private fun defaultPort(scheme: String): Int = if (scheme == "https") 443 else 80
    }
}
