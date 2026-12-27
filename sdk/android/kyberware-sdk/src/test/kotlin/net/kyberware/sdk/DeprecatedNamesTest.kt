package net.kyberware.sdk

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.io.TempDir
import java.io.File

/** The names from before 1.0.0-b1 still do the same as the new ones. */
@Suppress("DEPRECATION")
class DeprecatedNamesTest {
    @TempDir
    lateinit var dir: File

    @Test
    fun trackEvent_isTrack() {
        val app = FakeApp(dir)
        val config = KyberwareConfig.builder("http://127.0.0.1:1", "kybsdk_test")
            .consent(KyberwareConsent.granted()).flushDelayMillis(600_000L).logLevel(KyberwareLogLevel.OFF).build()
        val client = Kyberware.initialize(app, config)

        Kyberware.trackEvent(KyberwareEvent.custom("one"))
        client.trackEvent(KyberwareEvent.custom("two"))
        Kyberware.track(KyberwareEvent.custom("three"))

        val file = dir.walk().single { it.name.endsWith("events.json") }.readText()
        assertEquals(listOf("one", "two", "three"), Regex("\"name\":\"(\\w+)\"").findAll(file).map { it.groupValues[1] }.toList())
        Kyberware.deleteLocalData(app)
    }
}
