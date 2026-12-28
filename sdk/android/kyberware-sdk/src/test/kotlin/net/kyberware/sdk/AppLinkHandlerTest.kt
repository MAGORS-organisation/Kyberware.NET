package net.kyberware.sdk

import net.kyberware.sdk.internal.AppLinkHandler
import net.kyberware.sdk.internal.SdkLog
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Test
import org.junit.jupiter.params.ParameterizedTest
import org.junit.jupiter.params.provider.CsvSource
import org.junit.jupiter.params.provider.ValueSource
import java.net.URI

/** Which links count as App Links of the app: the SDK reports these, and gives them to the app. The iOS SDK has the same rule. */
class AppLinkHandlerTest {
    private val logger = RecordingLogger()

    private fun handler(vararg linkHosts: String) =
        AppLinkHandler(enqueue = { true }, log = SdkLog(KyberwareLogLevel.WARN, logger), linkHosts = linkHosts.toSet())

    /** `java.net.URI` stands in for `android.net.Uri`, which has no code in these tests. */
    private fun AppLinkHandler.reportedUrl(link: String): String? =
        URI(link).let { reportedUrl(it.scheme, it.host, it.port, it.rawPath) }

    @ParameterizedTest
    @CsvSource(
        "https://links.example.test/aB3xK9pQ, https://links.example.test/aB3xK9pQ",
        "HTTPS://Links.Example.Test:443/aB3xK9pQ?token=1#x, https://links.example.test/aB3xK9pQ",
        "https://links.example.test./a%2Fb, https://links.example.test/a%2Fb",
        "https://links.example.test:8443, https://links.example.test:8443/",
    )
    fun aLinkOnOneOfTheLinkHosts_isReportedAsSchemeHostAndPath(link: String, reported: String) {
        assertEquals(reported, handler("go.example.test", "links.example.test").reportedUrl(link))
    }

    @ParameterizedTest
    @ValueSource(
        strings = [
            "https://other.example.test/aB3xK9pQ",
            "https://links.example.test.evil.test/aB3xK9pQ",
            "http://links.example.test/aB3xK9pQ",
            "sampleapp://links.example.test/aB3xK9pQ",
            "https:links.example.test",
        ],
    )
    fun eachOtherLink_isNotReported(link: String) {
        assertNull(handler("links.example.test").reportedUrl(link))
        assertEquals(emptyList<String>(), logger.lines, "the app has other links too, so this is no mistake")
    }

    @Test
    fun withoutLinkHosts_noLinkIsReported_andTheLogSaysOneTimeWhatToDo() {
        val handler = handler()
        assertNull(handler.reportedUrl("sampleapp://open"))
        assertEquals(emptyList<String>(), logger.lines, "an app without App Links needs no hosts")

        for (link in listOf("http://links.example.test/aB3xK9pQ", "https://links.example.test/aB3xK9pQ", "https://other.example.test/")) {
            assertNull(handler.reportedUrl(link), link)
            assertEquals(
                listOf(
                    "WARN KyberwareConfig.linkHosts is empty, so the SDK neither reports nor returns an App Link; " +
                        "set it to the hosts of your short links",
                ),
                logger.lines,
                link,
            )
        }
    }
}
