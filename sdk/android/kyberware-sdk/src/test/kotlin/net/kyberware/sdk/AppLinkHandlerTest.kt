package net.kyberware.sdk

import net.kyberware.sdk.internal.AppLinkHandler
import net.kyberware.sdk.internal.SdkLog
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.assertThrows
import org.junit.jupiter.params.ParameterizedTest
import org.junit.jupiter.params.provider.CsvSource
import org.junit.jupiter.params.provider.ValueSource
import java.net.URI

/** Which links the SDK reports. The iOS SDK reports the same ones, and it accepts the same [KyberwareConfig.linkHosts]. */
class AppLinkHandlerTest {
    private val logger = RecordingLogger()

    /** The hosts as [KyberwareConfig.Builder.build] gives them to the SDK. */
    private fun configured(vararg linkHosts: String): Set<String> =
        kyberwareConfig("https://go.example.test", "kybsdk_test") { linkHosts(linkHosts.toSet()) }.linkHosts

    private fun handler(vararg linkHosts: String, level: KyberwareLogLevel = KyberwareLogLevel.WARN) =
        AppLinkHandler(enqueue = { true }, log = SdkLog(level, logger), linkHosts = configured(*linkHosts))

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
    fun aLinkHostWithAWildcard_coversOneLevelOfSubdomains() {
        val handler = handler("*.example.test")

        for (host in listOf("go.example.test", "my_app-1.example.test", "xn--lnky-1na.example.test", "línky.example.test")) {
            assertEquals("https://$host/aB3xK9pQ", handler.reportedUrl("https", host.uppercase() + ".", -1, "/aB3xK9pQ"))
        }
        for (host in listOf("example.test", "a.go.example.test", "goexample.test", "go.example.test.evil.test", ".example.test")) {
            assertNull(handler.reportedUrl("https", host, -1, "/aB3xK9pQ"), host)
        }
    }

    /** `Uri` decodes the host, so `https://localhost%2f.example.test/` would give a report with a different host. */
    @Test
    fun aLinkHostWithAWildcard_coversOnlyHostNames() {
        for (label in listOf("localhost/", "localhost?", "localhost#", "localhost\\", "user@localhost", "localhost:1", "a\nb", "a b", "%")) {
            assertNull(handler("*.example.test").reportedUrl("https", "$label.example.test", -1, "/aB3xK9pQ"), label)
        }
    }

    @Test
    fun linkHosts_haveOneForm() {
        assertEquals(
            setOf("links.example.sk", "*.example.sk", "xn--lnky-1na.sk", "línky.sk"),
            configured(" Links.Example.SK. ", "links.example.sk", "*.Example.sk", "xn--lnky-1na.sk", "Línky.sk"),
        )
    }

    /** Such an entry covers no link, and nothing else would say so. */
    @ParameterizedTest
    @ValueSource(
        strings = [
            "https://links.example.sk", "links.example.sk/", "links.example.sk/path", "links.example.sk:443", "links.example.sk?a=1",
            "links example.sk", "links..example.sk", ".example.sk", "-links.example.sk", "*", "*.", "**.example.sk", "links.*.sk", "", " ",
        ],
    )
    fun linkHosts_withAnEntryThatIsNoHostName_stopTheStart(entry: String) {
        val error = assertThrows<KyberwareException.Configuration> { configured("links.example.sk", entry) }
        assertEquals("linkHosts entry '$entry' is not a bare host name", error.message)
    }

    @Test
    fun aLinkThatLinkHostsDoNotCover_isInTheLogOfADeveloper() {
        val handler = handler("go.exmaple.test", level = KyberwareLogLevel.DEBUG)
        for (link in listOf("https://go.example.test/aB3xK9pQ?token=1", "http://go.exmaple.test/aB3xK9pQ")) {
            assertNull(handler.reportedUrl(link), link)
        }

        val line = "DEBUG a link is not reported: it is not an https link on one of KyberwareConfig.linkHosts [go.exmaple.test]"
        assertEquals(listOf(line, line), logger.lines)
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
