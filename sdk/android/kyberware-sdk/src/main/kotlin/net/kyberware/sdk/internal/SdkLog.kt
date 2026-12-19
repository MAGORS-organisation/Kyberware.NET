package net.kyberware.sdk.internal

import net.kyberware.sdk.KyberwareLogLevel
import net.kyberware.sdk.KyberwareLogger

/**
 * Level filtered logger in front of the configured [KyberwareLogger].
 *
 * Nothing that passes through here may contain the SDK key, an `Authorization` value, a full URL
 * with its query string, a raw install id or a raw Install Referrer.
 */
internal class SdkLog(
    private val level: KyberwareLogLevel,
    private val sink: KyberwareLogger,
) {
    fun error(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.ERROR, message, throwable)

    fun warn(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.WARN, message, throwable)

    fun info(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.INFO, message, throwable)

    fun debug(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.DEBUG, message, throwable)

    fun isEnabled(candidate: KyberwareLogLevel): Boolean =
        candidate != KyberwareLogLevel.OFF && level != KyberwareLogLevel.OFF && candidate.ordinal <= level.ordinal

    private fun emit(candidate: KyberwareLogLevel, message: String, throwable: Throwable?) {
        if (!isEnabled(candidate)) return
        try {
            sink.log(candidate, message, throwable)
        } catch (_: RuntimeException) {
            // A logger that throws must not take the SDK down with it.
        }
    }
}

/** Source of the current time, injectable for tests. */
internal fun interface Clock {
    fun nowMillis(): Long

    companion object {
        val SYSTEM: Clock = Clock { System.currentTimeMillis() }
    }
}
