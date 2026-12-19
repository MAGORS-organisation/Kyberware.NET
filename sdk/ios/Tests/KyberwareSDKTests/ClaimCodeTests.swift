import XCTest
@testable import KyberwareSDK

/// Mirrors `tests/Kyberware.UnitTests/Attribution/ClaimCodeTests.cs` case for case, so the SDK and
/// the engine agree on what a claim code is.
final class ClaimCodeTests: XCTestCase {
    func testAlphabetAndLengthMatchTheDomain() {
        XCTAssertEqual(KyberwareClaimCode.alphabet, "ACDEFGHJKLMNPQRTUVWXY34679")
        XCTAssertEqual(KyberwareClaimCode.alphabet.count, 26)
        XCTAssertEqual(KyberwareClaimCode.length, 6)
        for homoglyph in "BIOSZ01258" {
            XCTAssertFalse(KyberwareClaimCode.alphabet.contains(homoglyph), "\(homoglyph) must not be in the alphabet")
        }
    }

    func testNormalizeUpperCasesAndStripsSeparators() {
        let cases: [(String, String)] = [
            ("acdefg", "ACDEFG"),
            ("ACD-EFG", "ACDEFG"),
            (" ACD EFG ", "ACDEFG"),
            ("acd-efg", "ACDEFG"),
            ("A C-D E F G", "ACDEFG"),
            ("acd\tefg\n", "ACDEFG"),
            ("acd\u{00A0}efg", "ACDEFG"),
        ]
        for (raw, expected) in cases {
            XCTAssertEqual(KyberwareClaimCode.normalize(raw), expected, "normalize(\(raw.debugDescription))")
        }
    }

    func testNormalizeDoesNotSubstituteCharacters() {
        // O is not rewritten to 0: neither is in the alphabet, and rewriting could turn a typo
        // into a different valid code.
        let normalized = KyberwareClaimCode.normalize("ACDEFO")
        XCTAssertEqual(normalized, "ACDEFO")
        XCTAssertFalse(KyberwareClaimCode.isWellFormed(normalized))
    }

    func testNormalizeOfSeparatorsOnlyIsEmpty() {
        XCTAssertEqual(KyberwareClaimCode.normalize(""), "")
        XCTAssertEqual(KyberwareClaimCode.normalize("   "), "")
        XCTAssertEqual(KyberwareClaimCode.normalize("---"), "")
    }

    func testNormalizeIsIdempotent() {
        let once = KyberwareClaimCode.normalize("acd-efg")
        XCTAssertEqual(once, KyberwareClaimCode.normalize(once))
    }

    func testNormalizeKeepsCharactersWithoutASimpleUpperCase() {
        // `char.ToUpper` maps one UTF-16 unit to one unit; ß has no such mapping and stays.
        XCTAssertEqual(KyberwareClaimCode.normalize("aß"), "Aß")
    }

    func testIsWellFormed() {
        let cases: [(String?, Bool)] = [
            ("ACDEFG", true),
            ("34679A", true),
            ("XYWVUT", true),
            ("ABCDEF", false), // B is not in the alphabet
            ("ACDEF0", false), // zero is not in the alphabet
            ("ACDEF1", false),
            ("ACDEF8", false),
            ("acdefg", false), // must be normalised first
            ("ACDEF", false), // too short
            ("ACDEFGH", false), // too long
            ("", false),
            (nil, false),
            ("ACDÉFG", false),
        ]
        for (code, expected) in cases {
            XCTAssertEqual(KyberwareClaimCode.isWellFormed(code), expected, "isWellFormed(\(String(describing: code)))")
        }
    }

    func testEveryAlphabetCharacterFormsAValidCode() {
        for character in KyberwareClaimCode.alphabet {
            XCTAssertTrue(KyberwareClaimCode.isWellFormed(String(repeating: character, count: 6)))
        }
    }
}
