package net.kyberware.sdk

import android.util.Log

/** Verbosity of the SDK's diagnostic output. */
public enum class KyberwareLogLevel {
    /** No output at all. */
    OFF,

    /** Failures only. */
    ERROR,

    /** Failures and recoverable problems. The default. */
    WARN,

    /** Lifecycle milestones: initialised, resolved, flushed. */
    INFO,

    /** Everything, including per request outcomes. Never enable in a shipping build. */
    DEBUG,
}

/**
 * A destination for SDK log lines. Supply one through [KyberwareConfig.Builder.logger] to bridge into the
 * host application's logging stack; the default writes to `android.util.Log` under the tag `Kyberware`.
 *
 * Hard rules the SDK keeps regardless of the sink: it never logs the SDK key or any
 * `Authorization` value, never a full URL including its query string, never a raw install id
 * (only a short prefix) and never a full Install Referrer. These mirror the server's own logging
 * prohibitions.
 */
public fun interface KyberwareLogger {
    /**
     * Receives one line.
     *
     * @param level severity of the line; already filtered against [KyberwareConfig.logLevel].
     * @param message the text, free of secrets and identifiers.
     * @param throwable an accompanying exception, when there is one.
     */
    public fun log(level: KyberwareLogLevel, message: String, throwable: Throwable?)
}

/** The default sink: `android.util.Log` with tag `Kyberware`. */
public object AndroidKyberwareLogger : KyberwareLogger {
    private const val TAG = "Kyberware"

    override fun log(level: KyberwareLogLevel, message: String, throwable: Throwable?) {
        when (level) {
            KyberwareLogLevel.OFF -> Unit
            KyberwareLogLevel.ERROR -> Log.e(TAG, message, throwable)
            KyberwareLogLevel.WARN -> Log.w(TAG, message, throwable)
            KyberwareLogLevel.INFO -> Log.i(TAG, message, throwable)
            KyberwareLogLevel.DEBUG -> Log.d(TAG, message, throwable)
        }
    }
}
