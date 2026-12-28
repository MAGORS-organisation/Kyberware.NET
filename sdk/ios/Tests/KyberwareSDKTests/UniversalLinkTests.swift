import XCTest
@testable import KyberwareSDK

/// Direct opens: the URLs iOS hands the app become `link_open` events — only the
/// `https` ones on the configured hosts, and never a custom-scheme URL.
final class UniversalLinkTests: XCTestCase {
    func testHostPatternsAreNormalisedAndMatched() {
        XCTAssertEqual(KyberwareLinkPolicy.normalizeHostPattern(" Links.Example.SK. "), "links.example.sk")
        XCTAssertEqual(KyberwareLinkPolicy.normalizeHostPattern("*.example.sk"), "*.example.sk")
        XCTAssertNil(KyberwareLinkPolicy.normalizeHostPattern("https://links.example.sk"))
        XCTAssertNil(KyberwareLinkPolicy.normalizeHostPattern("links.example.sk/path"))
        XCTAssertNil(KyberwareLinkPolicy.normalizeHostPattern("links.example.sk:443"))
        XCTAssertNil(KyberwareLinkPolicy.normalizeHostPattern(""))
        XCTAssertNil(KyberwareLinkPolicy.normalizeHostPattern("*"))
        XCTAssertNil(KyberwareLinkPolicy.normalizeHostPattern("**.example.sk"))

        let patterns = ["links.example.sk", "*.go.example.sk"]
        XCTAssertTrue(KyberwareLinkPolicy.matches(host: "links.example.sk", patterns: patterns))
        XCTAssertTrue(KyberwareLinkPolicy.matches(host: "LINKS.EXAMPLE.SK", patterns: patterns))
        XCTAssertTrue(KyberwareLinkPolicy.matches(host: "a.go.example.sk", patterns: patterns))
        XCTAssertFalse(KyberwareLinkPolicy.matches(host: "go.example.sk", patterns: patterns), "a wildcard does not match the apex")
        XCTAssertFalse(KyberwareLinkPolicy.matches(host: "a.b.go.example.sk", patterns: patterns), "one level only")
        XCTAssertFalse(KyberwareLinkPolicy.matches(host: "evil-links.example.sk", patterns: patterns))
        XCTAssertFalse(KyberwareLinkPolicy.matches(host: "links.example.sk.evil.test", patterns: patterns))
    }

    func testWebLinkOnAConfiguredHostIsReportedWithoutUserinfoQueryOrFragment() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil)
        let url = URL(string: "https://user:secret@Links.Example.Test:443/aB3xK9pQ?utm_source=fb&token=abc#state")!

        let routed = kyberware.handle(url: url)

        XCTAssertEqual(routed, url, "the host app routes the URL as delivered")
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.linkOpen])
        XCTAssertEqual(kyberware.queue.events.first?.url, "https://links.example.test/aB3xK9pQ")
    }

    func testReportablePreservesNonDefaultPortNormalizesEmptyPathAndRejectsOversizedOrNonWebURLs() {
        XCTAssertEqual(
            KyberwareUniversalLink.reportable(URL(string: "http://links.example.test:8080")!),
            "http://links.example.test:8080/"
        )
        XCTAssertNil(KyberwareUniversalLink.reportable(URL(string: "sampleapp://open?token=1")!))
        let oversized = URL(string: "https://links.example.test/" + String(repeating: "a", count: 2050))!
        XCTAssertNil(KyberwareUniversalLink.reportable(oversized))
    }

    func testCustomSchemeURLIsReturnedButNeverReported() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil)
        let url = URL(string: "sampleapp://open?token=do-not-send")!

        XCTAssertEqual(kyberware.handle(url: url), url)
        XCTAssertEqual(kyberware.pendingEventCount, 0)
    }

    func testForeignHostIsReturnedButNotReported() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil)
        let url = URL(string: "https://other.example/x")!

        XCTAssertEqual(kyberware.handle(url: url), url)
        XCTAssertEqual(kyberware.pendingEventCount, 0)
    }

    func testHttpLinkOnAConfiguredHostIsReturnedButNotReported() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil)
        let url = URL(string: "http://links.example.test/aB3xK9pQ")!

        XCTAssertEqual(kyberware.handle(url: url), url)
        XCTAssertEqual(kyberware.pendingEventCount, 0)
    }

    func testEmptyLinkHostsReportsNothing() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil, linkHosts: [])
        _ = kyberware.handle(url: URL(string: "https://links.example.test/aB3xK9pQ")!)
        XCTAssertEqual(kyberware.pendingEventCount, 0)
    }

    func testBrowsingWebActivityIsHandledAndOthersAreNot() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil)
        let url = URL(string: "https://links.example.test/aB3xK9pQ")!

        let web = NSUserActivity(activityType: KyberwareUniversalLink.browsingWebActivityType)
        web.webpageURL = url
        XCTAssertEqual(kyberware.handle(web), url)
        XCTAssertEqual(kyberware.pendingEventCount, 1)

        let other = NSUserActivity(activityType: "com.example.handoff")
        other.webpageURL = url
        XCTAssertNil(kyberware.handle(other), "not a Universal Link continuation")
        XCTAssertEqual(kyberware.pendingEventCount, 1)

        XCTAssertEqual(kyberware.handle(userActivities: [other, web]), url)
        XCTAssertEqual(kyberware.pendingEventCount, 2)
    }

    func testLinkOpenIsNotGatedOnConsent() throws {
        let kyberware = try TestSupport.makeKyberware(transport: StubTransport(), storage: nil, consent: .denied(at: TestDates.moment))
        kyberware.handle(url: URL(string: "https://links.example.test/aB3xK9pQ")!)
        XCTAssertEqual(kyberware.queue.events.map(\.type), [.linkOpen])
    }
}
