namespace Kyberware.Cli.Abuse;

/// <summary>
/// The <c>&lt;report&gt;</c> argument of <c>kyberware abuse decide</c> as <see cref="AbuseInputs.ParseReport"/>
/// read it: a whole id, or a short form that <see cref="ReportLookup"/> finds among the listed reports.
/// Exactly one of <paramref name="Id"/> and <paramref name="Short"/> is set.
/// </summary>
/// <param name="Id">The whole report id, or <see langword="null"/> for a short form.</param>
/// <param name="Short">The short form (hex digits and hyphens, at least 8 digits), or <see langword="null"/> for a whole id.</param>
/// <param name="Text">The argument, trimmed.</param>
internal sealed record ReportReference(Guid? Id, string? Short, string Text);
