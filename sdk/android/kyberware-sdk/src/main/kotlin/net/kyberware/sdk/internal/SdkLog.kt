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
    /** The lines of a thread that holds an [SdkLock]. They wait until it is free. */
    private val held = ThreadLocal<ArrayList<() -> Unit>>()

    fun error(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.ERROR, message, throwable)

    fun warn(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.WARN, message, throwable)

    fun info(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.INFO, message, throwable)

    fun debug(message: String, throwable: Throwable? = null) = emit(KyberwareLogLevel.DEBUG, message, throwable)

    fun isEnabled(candidate: KyberwareLogLevel): Boolean =
        candidate != KyberwareLogLevel.OFF && level != KyberwareLogLevel.OFF && candidate.ordinal <= level.ordinal

    private fun emit(candidate: KyberwareLogLevel, message: String, throwable: Throwable?) {
        if (!isEnabled(candidate)) return
        val line = {
            try {
                sink.log(candidate, message, throwable)
            } catch (_: RuntimeException) {
                // A logger that throws must not take the SDK down with it.
            }
        }
        val lines = held.get()
        if (lines == null) line() else lines += line
    }

    /** From now on, the lines of this thread wait for [release]. Returns `false` when they already do. */
    fun hold(): Boolean {
        if (held.get() != null) return false
        held.set(ArrayList())
        return true
    }

    /** Writes the lines that came since [hold]. */
    fun release() {
        val lines = held.get() ?: return
        held.remove()
        lines.forEach { it() }
    }
}

/**
 * A lock of the SDK that no thread holds while the logger runs. The logger belongs to the application: it can call the
 * SDK, and it can have a lock of its own. Two threads could then wait for each other forever. So a line that comes under
 * this lock is written after the thread has left the last one.
 *
 * @param log the log of the SDK. All locks of one client share it.
 */
internal class SdkLock(val log: SdkLog) {
    /** Runs [block] under the lock. The same thread can take the lock again. */
    inline fun <R> withLock(block: () -> R): R {
        val isOutermost = log.hold()
        try {
            return synchronized(this, block)
        } finally {
            if (isOutermost) log.release()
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
