using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

/// <summary>The two checklists of the <c>kyberware status</c> example in the part 6 spec (§1.21).</summary>
internal static class ChecklistSamples
{
    /// <summary>The value of the DNS ownership record in the example.</summary>
    public const string TxtValue = "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh";

    /// <summary>The setup items of the example.</summary>
    public static ChecklistItem[] Setup() =>
    [
        new(ChecklistMark.Done, "Domain", "go.example.com, default", []),
        new(
            ChecklistMark.Attention,
            "DNS check",
            "waiting for the TXT record",
            [
                ("name", "_kyberware-verify.go.example.com"),
                ("type", "TXT"),
                ("value", TxtValue),
                ("then", "kyberware domains verify go.example.com"),
            ]),
        new(ChecklistMark.Done, "App", "iOS · com.example.shop", []),
        new(ChecklistMark.Open, "First link", "none yet", [("next", "kyberware links create <url>")]),
        new(
            ChecklistMark.Open,
            "SDK key",
            "optional · needed by the Kyberware SDK in your app",
            [("next", "kyberware apps sdk-keys create com.example.shop")]),
    ];

    /// <summary>The health items of the example.</summary>
    public static ChecklistItem[] Health() =>
    [
        new(ChecklistMark.Open, "Domains", "go.example.com not checked yet", [("next", "kyberware domains verify go.example.com")]),
        new(
            ChecklistMark.Attention,
            "API keys",
            "root-bootstrap is an Owner key without expiry",
            [
                ("next", "kyberware keys create --name <name> --role owner --expires-in 90d"),
                ("then", "kyberware login"),
                ("then", "kyberware keys revoke root-bootstrap"),
            ]),
        new(ChecklistMark.Done, "Webhooks", "no failed deliveries", []),
        new(ChecklistMark.Done, "Abuse", "0 new reports", []),
    ];

    /// <summary>The lines the heading and the two checklists of the example print, colors off.</summary>
    public static string[] ExpectedLines() =>
    [
        "Kyberware CLI 1.0.0-a1  · kyberware.example.com · workspace Default",
        string.Empty,
        "Setup  2 of 5 done",
        "  ✓ Domain       go.example.com, default",
        "  ! DNS check    waiting for the TXT record",
        "                 name   _kyberware-verify.go.example.com",
        "                 type   TXT",
        "                 value  " + TxtValue,
        "                 then   kyberware domains verify go.example.com",
        "  ✓ App          iOS · com.example.shop",
        "  · First link   none yet",
        "                 next   kyberware links create <url>",
        "  · SDK key      optional · needed by the Kyberware SDK in your app",
        "                 next   kyberware apps sdk-keys create com.example.shop",
        string.Empty,
        "Health",
        "  · Domains      go.example.com not checked yet",
        "                 next   kyberware domains verify go.example.com",
        "  ! API keys     root-bootstrap is an Owner key without expiry",
        "                 next   kyberware keys create --name <name> --role owner --expires-in 90d",
        "                 then   kyberware login",
        "                 then   kyberware keys revoke root-bootstrap",
        "  ✓ Webhooks     no failed deliveries",
        "  ✓ Abuse        0 new reports",
    ];
}
