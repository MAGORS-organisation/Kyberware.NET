namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>How <c>kyberware login</c> signs in with single sign-on.</summary>
internal enum SignInMethod
{
    /// <summary>A browser opens the sign-in address and answers on the loopback listener (<c>--sso</c>, <c>--port</c>).</summary>
    Browser,

    /// <summary>
    /// The user opens the sign-in address in any browser and pastes the address it ends on (<c>--no-browser</c>); the
    /// loopback listener keeps waiting too.
    /// </summary>
    Paste,

    /// <summary>The user enters a code on another device (<c>--device</c>, RFC 8628).</summary>
    Device,
}
