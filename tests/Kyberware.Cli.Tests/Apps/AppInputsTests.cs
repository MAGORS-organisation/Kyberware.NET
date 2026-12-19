using Kyberware.Cli.Apps;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Apps;

public sealed class AppInputsTests
{
    [Theory]
    [InlineData("ios", "ios")]
    [InlineData(" iOS ", "ios")]
    [InlineData("ANDROID", "android")]
    [InlineData("Android", "android")]
    public void The_platform_is_read_ignoring_case_and_spaces(string text, string expected)
    {
        Assert.Equal(expected, AppInputs.ParsePlatform(text));
    }

    [Theory]
    [InlineData("web")]
    [InlineData("")]
    [InlineData("ios android")]
    [InlineData("iphone")]
    public void Another_platform_is_refused(string text)
    {
        CliException error = Assert.Throws<CliException>(() => AppInputs.ParsePlatform(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The platform must be ios or android.", error.Message);
    }

    [Theory]
    [InlineData("com.example.shop")]
    [InlineData("com.example.shop-lite")]
    [InlineData("COM.Example.9shop")]
    [InlineData("a.b")]
    [InlineData("com.example.123")]
    public void Ios_bundle_ids_follow_the_ios_grammar(string text)
    {
        Assert.True(AppInputs.IsBundleId(text, "ios"));
        Assert.True(AppInputs.IsBundleId(text, " IOS "));
    }

    [Theory]
    [InlineData("shop")]
    [InlineData("com..shop")]
    [InlineData(".com.shop")]
    [InlineData("com.shop.")]
    [InlineData("com.example_shop")]
    [InlineData("com.example shop")]
    [InlineData(" com.example.shop")]
    [InlineData("com.example.shop\n")]
    [InlineData("com.ex\u00E4mple.shop")]
    [InlineData("")]
    [InlineData(WorkspaceFixtures.InjectionBundle)]
    public void Other_texts_are_not_ios_bundle_ids(string text)
    {
        Assert.False(AppInputs.IsBundleId(text, "ios"));
    }

    [Theory]
    [InlineData("com.example.shop")]
    [InlineData("com.example.shop_lite")]
    [InlineData("Com.Example.Shop2")]
    [InlineData("a.b")]
    public void Android_package_names_follow_the_android_grammar(string text)
    {
        Assert.True(AppInputs.IsBundleId(text, "android"));
    }

    [Theory]
    [InlineData("com.example.shop-lite")]
    [InlineData("com.1example.shop")]
    [InlineData("com._shop")]
    [InlineData("1com.example")]
    [InlineData("shop")]
    [InlineData("com.example.shop\n")]
    [InlineData(WorkspaceFixtures.InjectionBundle)]
    public void Other_texts_are_not_android_package_names(string text)
    {
        Assert.False(AppInputs.IsBundleId(text, "android"));
    }

    [Fact]
    public void A_bundle_id_may_have_255_characters_and_no_more()
    {
        string longest = "a." + new string('b', 253);
        string tooLong = "a." + new string('b', 254);

        Assert.Equal(255, longest.Length);
        Assert.True(AppInputs.IsBundleId(longest, "ios"));
        Assert.True(AppInputs.IsBundleId(longest, "android"));
        Assert.False(AppInputs.IsBundleId(tooLong, "ios"));
        Assert.False(AppInputs.IsBundleId(tooLong, "android"));
    }

    [Fact]
    public void No_text_is_a_bundle_id_of_another_platform()
    {
        Assert.False(AppInputs.IsBundleId("com.example.shop", "web"));
    }

    [Fact]
    public void A_bundle_id_is_trimmed()
    {
        Assert.Equal("com.example.shop", AppInputs.ParseBundleId("  com.example.shop ", "ios"));
        Assert.Equal("com.example.shop", AppInputs.ParseBundleId("com.example.shop\t", "Android"));
    }

    [Fact]
    public void A_wrong_ios_bundle_id_names_the_ios_grammar()
    {
        CliException error = Assert.Throws<CliException>(() => AppInputs.ParseBundleId(" com.example_shop ", "ios"));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"com.example_shop\" is not an iOS bundle id. It looks like com.example.shop: letters, digits and hyphens in parts joined by dots.",
            error.Message);
    }

    [Fact]
    public void A_wrong_android_package_name_names_the_android_grammar()
    {
        CliException error = Assert.Throws<CliException>(() => AppInputs.ParseBundleId("com.example.shop-lite", "android"));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"com.example.shop-lite\" is not an Android package name. It looks like com.example.shop: parts that start with a letter, joined by dots.",
            error.Message);
    }

    [Fact]
    public void A_key_typed_as_bundle_id_is_not_repeated()
    {
        CliException error = Assert.Throws<CliException>(() => AppInputs.ParseBundleId(CliHarness.ApiKey, "ios"));

        Assert.StartsWith("\"[redacted]\" is not an iOS bundle id.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bundle_id_of_another_platform_is_a_programming_error()
    {
        Assert.Throws<ArgumentException>(() => AppInputs.ParseBundleId("com.example.shop", "web"));
    }

    [Theory]
    [InlineData("ABCDE12345", "ABCDE12345")]
    [InlineData("abcde12345", "ABCDE12345")]
    [InlineData(" AbCdE12345 ", "ABCDE12345")]
    [InlineData("1234567890", "1234567890")]
    public void A_team_id_is_ten_letters_and_digits_in_upper_case(string text, string expected)
    {
        Assert.Equal(expected, AppInputs.ParseTeamId(text));
    }

    [Theory]
    [InlineData("ABCDE1234", "ABCDE1234")]
    [InlineData("ABCDE123456", "ABCDE123456")]
    [InlineData("ABCDE-1234", "ABCDE-1234")]
    [InlineData("ABCDE 1234", "ABCDE 1234")]
    [InlineData("\u00C4BCDE12345", "\u00C4BCDE12345")]
    [InlineData("", "")]
    public void Another_team_id_is_refused(string text, string shown)
    {
        CliException error = Assert.Throws<CliException>(() => AppInputs.ParseTeamId(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"" + shown + "\" is not an Apple team id. It has 10 letters and digits, for example ABCDE12345; developer.apple.com shows it under Membership.",
            error.Message);
    }

    [Theory]
    [InlineData("123456789", "123456789")]
    [InlineData("id123456789", "123456789")]
    [InlineData(" ID42 ", "42")]
    [InlineData("Id7", "7")]
    public void A_numeric_app_store_id_gives_its_digits(string text, string expected)
    {
        Assert.Equal(expected, AppInputs.NumericAppStoreId(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("id")]
    [InlineData("shop")]
    [InlineData("12a")]
    [InlineData("id 123")]
    [InlineData("-123")]
    [InlineData("\u0661\u0662\u0663")]
    public void Anything_else_is_not_a_numeric_app_store_id(string? text)
    {
        Assert.Null(AppInputs.NumericAppStoreId(text));
    }

    [Theory]
    [InlineData(WorkspaceFixtures.Fingerprint)]
    [InlineData(WorkspaceFixtures.FingerprintHex)]
    [InlineData("146DE983C5730650D8EEB9952F34FC6416A08342E61DBEA88A0496B23FCF44E5")]
    [InlineData("14 6D E9 83 C5 73 06 50 D8 EE B9 95 2F 34 FC 64 16 A0 83 42 E6 1D BE A8 8A 04 96 B2 3F CF 44 E5")]
    [InlineData("14:6d:e9:83:c5:73:06:50:d8:ee:b9:95:2f:34:fc:64:16:a0:83:42:e6:1d:be:a8:8a:04:96:b2:3f:cf:44:e5")]
    [InlineData("\t146de983c5730650d8eeb9952f34fc6416a08342e61dbea88a0496b23fcf44e5\n")]
    public void Fingerprints_are_normalized_as_the_server_does(string text)
    {
        string normalized = AppInputs.NormalizeFingerprint(text);

        Assert.Equal(WorkspaceFixtures.Fingerprint, normalized);
        Assert.Equal(95, normalized.Length);
    }

    [Theory]
    [InlineData("146de983c5730650d8eeb9952f34fc6416a08342e61dbea88a0496b23fcf44e")]
    [InlineData("146de983c5730650d8eeb9952f34fc6416a08342e61dbea88a0496b23fcf44e51")]
    [InlineData("G46de983c5730650d8eeb9952f34fc6416a08342e61dbea88a0496b23fcf44e5")]
    [InlineData("14-6d-e9-83-c5-73-06-50-d8-ee-b9-95-2f-34-fc-64-16-a0-83-42-e6-1d-be-a8-8a-04-96-b2-3f-cf-44-e5")]
    [InlineData("")]
    public void Other_fingerprints_are_refused(string text)
    {
        CliException error = Assert.Throws<CliException>(() => AppInputs.NormalizeFingerprint(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"" + text + "\" is not a SHA-256 fingerprint. It has 64 hexadecimal digits, with or without colons.",
            error.Message);
    }

    [Fact]
    public void Fingerprint_lists_are_split_normalized_and_counted_once()
    {
        IReadOnlyList<string> fingerprints = AppInputs.NormalizeFingerprints(
        [
            WorkspaceFixtures.Fingerprint + ", " + WorkspaceFixtures.OtherFingerprint.ToLowerInvariant(),
            WorkspaceFixtures.FingerprintHex,
            " , ",
        ]);

        Assert.Equal([WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint], fingerprints);
    }

    [Fact]
    public void No_fingerprint_option_gives_an_empty_list()
    {
        Assert.Empty(AppInputs.NormalizeFingerprints(null));
        Assert.Empty(AppInputs.NormalizeFingerprints([]));
    }

    [Fact]
    public void One_wrong_fingerprint_in_a_list_is_refused()
    {
        CliException error = Assert.Throws<CliException>(
            () => AppInputs.NormalizeFingerprints([WorkspaceFixtures.Fingerprint + ",abc"]));

        Assert.Equal("\"abc\" is not a SHA-256 fingerprint. It has 64 hexadecimal digits, with or without colons.", error.Message);
    }
}
