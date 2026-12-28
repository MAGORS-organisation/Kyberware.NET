package net.kyberware.sdk.internal

import android.content.Intent
import net.kyberware.sdk.AppLinkOpen
import net.kyberware.sdk.KyberwareEvent
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Turns an incoming `ACTION_VIEW` intent into a `link_open` report.
 *
 * A verified App Link opens the application straight from the operating system: no request ever
 * reaches the engine, so this report is the only evidence the click happened. Only an `https` link
 * on one of [linkHosts] is reported, because the links of other hosts are not the engine's business.
 * A custom scheme intent is ignored, because such links carry no engine identifier and the SDK never
 * transports anything over a custom scheme.
 *
 * What is sent is the scheme, host and path. The query string and fragment are stripped on the
 * device: the engine does not use them and they may carry personal data. The full
 * URL is never logged.
 *
 * @param enqueue where the event goes. Returns `false` when the SDK does not run and nothing takes it.
 * @param log the SDK log.
 * @property linkHosts the hosts whose links are reported and returned, see [net.kyberware.sdk.KyberwareConfig.linkHosts].
 * When it is empty, no link is, and the first web link gives a warning.
 */
internal class AppLinkHandler(
    private val enqueue: (KyberwareEvent) -> Boolean,
    private val log: SdkLog,
    internal val linkHosts: Set<String>,
) {
    private val hasWarned = AtomicBoolean()

    /**
     * Reports the link of an `ACTION_VIEW` intent when it is a short link of the app, see [reportedUrl].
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
            val data = intent.data?.takeIf { it.isHierarchical } ?: return null
            val reported = reportedUrl(data.scheme, data.host, data.port, data.encodedPath) ?: return null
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
     * The reportable form of a link: `https://host[:port]/path`, or `null` when the link is not an `https` one on [linkHosts],
     * or is oversized. It takes the parts of a `Uri`, so that a test needs no Android class.
     */
    fun reportedUrl(uriScheme: String?, uriHost: String?, port: Int, encodedPath: String?): String? {
        val scheme = uriScheme?.lowercase()
        if (scheme != "https" && scheme != "http") return null
        if (linkHosts.isEmpty()) {
            if (!hasWarned.getAndSet(true)) {
                log.warn(
                    "KyberwareConfig.linkHosts is empty, so the SDK neither reports nor returns an App Link; " +
                        "set it to the hosts of your short links",
                )
            }
            return null
        }
        val host = uriHost?.lowercase()?.trimEnd('.')
        if (scheme != "https" || host == null || !isLinkHost(host)) {
            log.debug("a link is not reported: it is not an https link on one of KyberwareConfig.linkHosts $linkHosts")
            return null
        }
        val path = encodedPath?.takeIf { it.isNotEmpty() } ?: "/"
        val out = StringBuilder("https://").append(host)
        if (port > 0 && port != HTTPS_PORT) out.append(':').append(port)
        out.append(if (path.startsWith("/")) path else "/$path")
        if (out.length > MAX_URL_LENGTH) return null
        return out.toString()
    }

    /**
     * An entry `*.example.com` matches `go.example.com`, but neither `example.com` nor `a.go.example.com`. `Uri` has decoded
     * the host, so its first label can have a `/` or a `#`, and the reported URL would then have a different host.
     */
    private fun isLinkHost(host: String): Boolean {
        if (host in linkHosts) return true
        val label = host.substringBefore('.')
        return "*" + host.removePrefix(label) in linkHosts && LABEL.matches(label)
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

        private const val HTTPS_PORT = 443

        /** A host name, also with letters that are not ASCII, and with `*.` before it for one level of subdomain. */
        private val LINK_HOST = Regex("""(\*\.)?(?!-)[\p{L}\p{M}\p{N}\-]+(\.[\p{L}\p{M}\p{N}\-]+)*""")
        private val LABEL = Regex("""[\p{L}\p{M}\p{N}_\-]+""")

        /**
         * The one form of an entry of [net.kyberware.sdk.KyberwareConfig.linkHosts], or `null` when it is not a host name.
         * `KyberwareLinkPolicy` of the iOS SDK has the same rule.
         */
        fun normaliseLinkHost(raw: String): String? = raw.trim().lowercase().trimEnd('.').takeIf { LINK_HOST.matches(it) }
    }
}
