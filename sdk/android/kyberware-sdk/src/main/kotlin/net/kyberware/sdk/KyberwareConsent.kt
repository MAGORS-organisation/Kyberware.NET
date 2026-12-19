package net.kyberware.sdk

/**
 * The user's consent state, as the host application collected it.
 *
 * The engine is consent first: consent is an **input to the decision**, not a filter applied
 * afterwards. For this SDK concretely:
 *
 * - `attribution == false` means the `signals` object is **omitted** from `POST /v1/resolve`
 *   entirely (not sent empty), the Install Referrer is neither read nor transmitted, and the
 *   engine links nothing to this installation: it answers `none` with a non-final `expires_in`,
 *   and a claim code or login key is not redeemed. Note that the engine only
 *   sees a recorded decision, one with [timestampMillis].
 * - `analytics == false` means behavioural events (`first_open`, `session`, `conversion`,
 *   `custom`) are dropped at [KyberwareClient.track] time, never buffered. `link_open` is exempt: the
 *   engine treats a direct open as first party measurement of the link itself, and the report must
 *   be sent because a direct open is otherwise invisible to the engine. Set
 *   [KyberwareConfig.Builder.requireAnalyticsConsentForEvents] to `false` to lift the gate when your
 *   legal basis does not need it.
 *
 * The SDK never infers consent. Until [KyberwareClient.setConsent] is called, the value from
 * [KyberwareConfig.consent] applies, and its default is [denied]. A recorded decision is persisted and
 * survives restarts; it carries a timestamp so it stays auditable, and it is sent to the server as
 * the `consent` member of the resolve request.
 *
 * @property analytics the user agreed to measurement of in-app behaviour.
 * @property attribution the user agreed to linking this installation to a prior click.
 * @property timestampMillis when the decision was recorded, in epoch milliseconds. `null` for a
 * default that nobody recorded; such a value is not sent to the server at all, because
 * `{false, false}` would be indistinguishable from an explicit refusal.
 */
public data class KyberwareConsent(
    public val analytics: Boolean,
    public val attribution: Boolean,
    public val timestampMillis: Long? = null,
) {
    /** Whether a person actually recorded this decision (as opposed to the SDK default). */
    public val isRecorded: Boolean
        get() = timestampMillis != null

    /**
     * Whether coarse device signals may be collected and transmitted at all. Signals are
     * additionally gated on [KyberwareConfig.probabilisticSignals]: consent alone does not switch
     * probabilistic matching on.
     */
    public val allowsDeviceSignals: Boolean
        get() = attribution

    public companion object {
        /** Nothing is allowed. The SDK default. */
        @JvmStatic
        public fun denied(): KyberwareConsent = KyberwareConsent(analytics = false, attribution = false)

        /**
         * Everything is allowed.
         *
         * @param timestampMillis when the user decided; `null` lets [KyberwareClient.setConsent] stamp it.
         */
        @JvmStatic
        @JvmOverloads
        public fun granted(timestampMillis: Long? = null): KyberwareConsent =
            KyberwareConsent(analytics = true, attribution = true, timestampMillis = timestampMillis)

        /**
         * Behavioural measurement only: no click-to-install linking and no device signals.
         *
         * @param timestampMillis when the user decided; `null` lets [KyberwareClient.setConsent] stamp it.
         */
        @JvmStatic
        @JvmOverloads
        public fun analyticsOnly(timestampMillis: Long? = null): KyberwareConsent =
            KyberwareConsent(analytics = true, attribution = false, timestampMillis = timestampMillis)
    }
}
