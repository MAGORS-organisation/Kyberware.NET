package net.kyberware.sdk

/**
 * Event kinds accepted by `POST /v1/events` (`SdkEventNames`).
 *
 * @property wireName the exact string sent as `type`.
 * @property requiresAnalyticsConsent whether [KyberwareClient.track] drops the event without
 * [KyberwareConsent.analytics]. `link_open` is exempt: the engine records a direct open as first party
 * measurement of the link itself, no identifier crosses a context, and the report is required. The engine
 * does not record it when the consent mode of the tenant or of the domain of the link is `off`.
 */
public enum class KyberwareEventType(
    public val wireName: String,
    public val requiresAnalyticsConsent: Boolean,
) {
    /**
     * The application was opened through one of our links. The most
     * important event there is: a verified App Link opens the application without any request
     * reaching the engine, so this report is the only evidence the click ever happened.
     */
    LINK_OPEN("link_open", requiresAnalyticsConsent = false),

    /** First launch after an installation. Sent automatically once, after the first resolve. */
    FIRST_OPEN("first_open", requiresAnalyticsConsent = true),

    /** A foreground session started. */
    SESSION("session", requiresAnalyticsConsent = true),

    /** A conversion, optionally carrying a monetary value. */
    CONVERSION("conversion", requiresAnalyticsConsent = true),

    /** Anything the host application defines for itself. */
    CUSTOM("custom", requiresAnalyticsConsent = true),
    ;

    public companion object {
        /**
         * Looks a wire value up.
         *
         * @param value the `type` string.
         * @return the type, or `null` when unknown.
         */
        @JvmStatic
        public fun fromWireName(value: String): KyberwareEventType? = entries.firstOrNull { it.wireName == value }
    }
}

/**
 * A single event queued for `POST /v1/events`. Mirrors `EventDto`. Build instances
 * through the factories in the companion object; they enforce what the server would otherwise
 * reject, so constructing an invalid event throws `IllegalArgumentException` (a blank name, a
 * non-finite value, a currency that is not three letters, more than [MAX_PROPERTIES] properties).
 * [KyberwareClient.track] itself never throws; validate computed values before building the event.
 *
 * Keep [properties] free of personal data: the engine stores them as sent, and the deletion
 * endpoint keyed on `install_id` is the only remedy afterwards.
 *
 * @property type the event kind.
 * @property name name of a conversion or custom event, for example `purchase`.
 * @property url URL that opened the application, for a [KyberwareEventType.LINK_OPEN] event.
 * @property value monetary value of a conversion.
 * @property currency ISO 4217 currency code accompanying [value].
 * @property timestampMillis when the event happened on the device, in epoch milliseconds.
 * `null` is stamped at enqueue time.
 * @property properties additional flat string properties.
 */
public data class KyberwareEvent(
    public val type: KyberwareEventType,
    public val name: String? = null,
    public val url: String? = null,
    public val value: Double? = null,
    public val currency: String? = null,
    public val timestampMillis: Long? = null,
    public val properties: Map<String, String>? = null,
) {
    init {
        require(type != KyberwareEventType.CONVERSION && type != KyberwareEventType.CUSTOM || !name.isNullOrBlank()) {
            "a ${type.wireName} event needs a name"
        }
        require(type != KyberwareEventType.LINK_OPEN || !url.isNullOrBlank()) { "a link_open event needs a url" }
        require(value == null || (value.isFinite() && kotlin.math.abs(value) < MAX_EVENT_VALUE)) {
            "value must be a finite number with magnitude below $MAX_EVENT_VALUE"
        }
        require(currency == null || (currency.length == CURRENCY_LENGTH && currency.all { it in 'A'..'Z' || it in 'a'..'z' })) {
            "currency must be an ASCII ISO 4217 code"
        }
        require(properties == null || properties.size <= MAX_PROPERTIES) { "at most $MAX_PROPERTIES properties" }
    }

    override fun toString(): String = "KyberwareEvent(type=${type.wireName}, name=$name)"

    public companion object {
        /** Length of an ISO 4217 currency code. */
        public const val CURRENCY_LENGTH: Int = 3

        /** Mirrors `RecordEvents.MaxEventValue` on the server. */
        public const val MAX_EVENT_VALUE: Double = 1e12

        /**
         * Upper bound on [properties] entries. Keep their texts short: by default, the control plane refuses
         * a batch of more than 1 MiB, and the SDK then drops all events of this batch.
         */
        public const val MAX_PROPERTIES: Int = 32

        /**
         * The application was opened through a link. [KyberwareClient.handleIntent] creates this for
         * you; call it directly only when you route intents yourself.
         *
         * @param url the URL the application was opened with. Send the scheme, host and path;
         * the query string is not needed and may carry personal data.
         * @param timestampMillis when it happened; `null` means now.
         */
        @JvmStatic
        @JvmOverloads
        public fun linkOpen(url: String, timestampMillis: Long? = null): KyberwareEvent =
            KyberwareEvent(type = KyberwareEventType.LINK_OPEN, url = url, timestampMillis = timestampMillis)

        /** First launch after installation. */
        @JvmStatic
        public fun firstOpen(): KyberwareEvent = KyberwareEvent(type = KyberwareEventType.FIRST_OPEN)

        /** A foreground session started. */
        @JvmStatic
        public fun session(): KyberwareEvent = KyberwareEvent(type = KyberwareEventType.SESSION)

        /**
         * A conversion.
         *
         * @param name what converted, for example `purchase`.
         * @param value monetary value, when there is one.
         * @param currency ISO 4217 code such as `EUR`, upper cased for you.
         * @param properties additional flat string properties.
         */
        @JvmStatic
        @JvmOverloads
        public fun conversion(
            name: String,
            value: Double? = null,
            currency: String? = null,
            properties: Map<String, String>? = null,
        ): KyberwareEvent = KyberwareEvent(
            type = KyberwareEventType.CONVERSION,
            name = name.trim(),
            value = value,
            currency = currency?.trim()?.uppercase(),
            properties = properties,
        )

        /**
         * An application defined event.
         *
         * @param name the event name.
         * @param properties additional flat string properties.
         */
        @JvmStatic
        @JvmOverloads
        public fun custom(name: String, properties: Map<String, String>? = null): KyberwareEvent =
            KyberwareEvent(type = KyberwareEventType.CUSTOM, name = name.trim(), properties = properties)
    }
}
