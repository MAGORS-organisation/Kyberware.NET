namespace Kyberware.Cli.Tests.Credentials;

/// <summary>
/// Compares credentials without printing them: a failing <c>Assert.Equal</c> would write both
/// values to the test output.
/// </summary>
internal static class SecretAssert
{
    public static void Same(string expected, string? actual)
    {
        Assert.NotNull(actual);
        bool same = expected.AsSpan().SequenceEqual(actual.AsSpan());
        Assert.True(same, "The credential read back differs from the one stored.");
    }
}
