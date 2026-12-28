namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>How a <c>&lt;webhook&gt;</c> argument names the webhook (<see cref="WebhookReference.Parse"/>).</summary>
internal enum WebhookReferenceKind
{
    /// <summary>A whole id (a GUID).</summary>
    Id,

    /// <summary>The short form of an id: at least its last 8 hex digits.</summary>
    Short,

    /// <summary>A URL: the text holds <c>://</c>.</summary>
    Url,

    /// <summary>
    /// An address without a scheme, as sentences show it (<c>hooks.example.com/kyberware</c>), or a bare
    /// host (<c>hooks.example.com</c>, <c>hooks.example.com:8443</c>, <c>n8n</c>).
    /// </summary>
    Address,
}
