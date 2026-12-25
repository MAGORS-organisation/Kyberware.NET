namespace Kyberware.Edge.Rendering;

/// <summary>
/// The texts of the pages the edge renders for a visitor, one instance for each language.
/// </summary>
/// <remarks>
/// <para>
/// The strings are compiled constants rather than resource lookups. The pages are on the resolve path,
/// and a satellite assembly probe plus a <c>ResourceManager</c> lookup per string is measurable there;
/// more importantly, <c>InvariantGlobalization</c> is on for the whole solution, so culture-driven
/// resource fallback would not behave the way it appears to.
/// </para>
/// <para>
/// Every member is <c>required</c>, so a language without a text does not compile (CS9035). For the same
/// reason a language is always a full initialiser and never a <c>with</c> copy of another one, which
/// would inherit the missing texts in silence. <see cref="PageLanguage"/> selects the language.
/// </para>
/// <para>
/// The copy avoids the second person imperative where the user has no agency ("this link is not
/// available", not "you cannot open this link") and never names the reason a link is missing: the 404
/// text has to read identically whether the slug does not exist or belongs to another tenant.
/// </para>
/// </remarks>
internal sealed partial record PageStrings
{
    /// <summary>
    /// Label of the anchor on the crawler preview page. That page has one language, see
    /// <see cref="OgPreviewResult"/>.
    /// </summary>
    internal const string PreviewContinue = "Continue";

    /// <summary>
    /// Start of the accessible name of a QR image; the URL follows. The image has one language because
    /// shared caches keep it for a day, see <see cref="QrImageResult"/>.
    /// </summary>
    internal const string QrAccessibleNamePrefix = "QR code for ";

    /// <summary>BCP 47 tag written into the <c>lang</c> attribute.</summary>
    internal required string LanguageTag { get; init; }

    /// <summary>Title of the interstitial document.</summary>
    internal required string InterstitialDocumentTitle { get; init; }

    /// <summary>Heading of the interstitial.</summary>
    internal required string InterstitialHeading { get; init; }

    /// <summary>Explanatory sentence under the interstitial heading.</summary>
    internal required string InterstitialLede { get; init; }

    /// <summary>Label of the primary anchor: the one the user has to tap for the app to open.</summary>
    internal required string OpenInApp { get; init; }

    /// <summary>Label of the fallback anchor when it points at the App Store.</summary>
    internal required string ContinueToAppStore { get; init; }

    /// <summary>Label of the fallback anchor when it points at Google Play.</summary>
    internal required string ContinueToGooglePlay { get; init; }

    /// <summary>Label of the fallback anchor when it points at an unidentified store.</summary>
    internal required string ContinueToStore { get; init; }

    /// <summary>Label of the fallback anchor when it points at the web target.</summary>
    internal required string ContinueToWebsite { get; init; }

    /// <summary>Label above the destination the page will send the user to.</summary>
    internal required string DestinationLabel { get; init; }

    /// <summary>Status text while the automatic navigation is pending.</summary>
    internal required string CountdownRunning { get; init; }

    /// <summary>Status text after the user stops the automatic navigation.</summary>
    internal required string CountdownStopped { get; init; }

    /// <summary>Label of the button that stops the automatic navigation (WCAG 2.2 SC 2.2.1).</summary>
    internal required string StopAutoRedirect { get; init; }

    /// <summary>Heading of the claim code block.</summary>
    internal required string ClaimCodeHeading { get; init; }

    /// <summary>Instruction above the claim code.</summary>
    internal required string ClaimCodeLede { get; init; }

    /// <summary>
    /// Note about the claim code's lifetime. Contains one <c>{0}</c> placeholder for the minutes, which
    /// <c>Kyberware:Edge:ClaimCode:TtlMinutes</c> keeps at five or more, so one plural form fits.
    /// </summary>
    internal required string ClaimCodeNoteFormat { get; init; }

    /// <summary>Accessible name prefix read before the claim code's characters.</summary>
    internal required string ClaimCodeAccessiblePrefix { get; init; }

    /// <summary>Heading of the deferred attribution consent block on the interstitial.</summary>
    internal required string ConsentPromptHeading { get; init; }

    /// <summary>Explanation of what granting attribution consent unlocks after app install.</summary>
    internal required string ConsentPromptBody { get; init; }

    /// <summary>
    /// Submit button label for granting single-click attribution consent. The visitor declares this text, so
    /// every language names its limit: this link only.
    /// </summary>
    internal required string ConsentPromptSubmit { get; init; }

    /// <summary>Title of the 404 document.</summary>
    internal required string NotFoundDocumentTitle { get; init; }

    /// <summary>Heading of the 404 page.</summary>
    internal required string NotFoundHeading { get; init; }

    /// <summary>First paragraph of the 404 page.</summary>
    internal required string NotFoundBody { get; init; }

    /// <summary>Second paragraph of the 404 page.</summary>
    internal required string NotFoundHint { get; init; }

    /// <summary>Title of the 410 document.</summary>
    internal required string GoneDocumentTitle { get; init; }

    /// <summary>Heading of the 410 page.</summary>
    internal required string GoneHeading { get; init; }

    /// <summary>What happened to the link.</summary>
    internal required string GoneBody { get; init; }

    /// <summary>Why the record is kept rather than deleted.</summary>
    internal required string GoneRetention { get; init; }

    /// <summary>Heading of the appeal block.</summary>
    internal required string GoneAppealHeading { get; init; }

    /// <summary>How to appeal.</summary>
    internal required string GoneAppealBody { get; init; }

    /// <summary>Label of the appeal form anchor.</summary>
    internal required string GoneAppealFormLabel { get; init; }

    /// <summary>Label of the appeal mailbox anchor.</summary>
    internal required string GoneAppealEmailLabel { get; init; }

    /// <summary>Fallback sentence when the operator configured no appeal channel.</summary>
    internal required string GoneAppealUnconfigured { get; init; }

    /// <summary>Legal basis of the notice and action mechanism.</summary>
    internal required string GoneLegalNote { get; init; }

    /// <summary>Title of the page a blocking routing rule answers with.</summary>
    internal required string BlockedDocumentTitle { get; init; }

    /// <summary>Heading of the page a blocking routing rule answers with.</summary>
    internal required string BlockedHeading { get; init; }

    /// <summary>What a blocking rule means for this request, without naming the rule.</summary>
    internal required string BlockedBody { get; init; }

    /// <summary>What the visitor can do about it.</summary>
    internal required string BlockedHint { get; init; }

    /// <summary>Title of the 429 document.</summary>
    internal required string TooManyDocumentTitle { get; init; }

    /// <summary>Heading of the 429 page.</summary>
    internal required string TooManyHeading { get; init; }

    /// <summary>Body of the 429 page.</summary>
    internal required string TooManyBody { get; init; }

    /// <summary>Retry hint with a concrete number of seconds. Contains one <c>{0}</c> placeholder.</summary>
    internal required string TooManyRetryAfterFormat { get; init; }

    /// <summary>Retry hint without a number.</summary>
    internal required string TooManyRetryGeneric { get; init; }

    /// <summary>Footer label of the support link.</summary>
    internal required string SupportLabel { get; init; }

    /// <summary>Footer label of the privacy link.</summary>
    internal required string PrivacyLabel { get; init; }

    /// <summary>The English texts, which are also the default.</summary>
    internal static PageStrings English { get; } = new()
    {
        LanguageTag = "en",
        InterstitialDocumentTitle = "Continue in the app",
        InterstitialHeading = "Continue in the app",
        InterstitialLede = "This browser cannot open the app on its own. Use the button below and the app will open on the right screen.",
        OpenInApp = "Open in the app",
        ContinueToAppStore = "Continue to the App Store",
        ContinueToGooglePlay = "Continue to Google Play",
        ContinueToStore = "Continue to the store",
        ContinueToWebsite = "Continue to the website",
        DestinationLabel = "Destination",
        CountdownRunning = "If nothing happens, this page continues on its own in a moment.",
        CountdownStopped = "Automatic redirect stopped. Use one of the buttons above to continue.",
        StopAutoRedirect = "Stop the automatic redirect",
        ClaimCodeHeading = "Your one-time code",
        ClaimCodeLede = "After installing, enter this code in the app to open the screen this link points to.",
        ClaimCodeNoteFormat = "The code is valid for {0} minutes and can be used once.",
        ClaimCodeAccessiblePrefix = "Code",
        ConsentPromptHeading = "Open this screen after install",
        ConsentPromptBody = "Allow attribution for this click before opening the store so the app can restore this screen after installation.",
        ConsentPromptSubmit = "Allow attribution for this link",
        NotFoundDocumentTitle = "Link not available",
        NotFoundHeading = "This link is not available",
        NotFoundBody = "The address you opened does not lead anywhere on this domain.",
        NotFoundHint = "If someone sent you this link, ask them to send it again.",
        GoneDocumentTitle = "Link removed",
        GoneHeading = "This link has been removed",
        GoneBody = "It was taken out of service after an abuse report. The destination is no longer served, and this page deliberately does not redirect anywhere.",
        GoneRetention = "The link and the report are kept so that the decision can be reviewed. Nothing was silently deleted.",
        GoneAppealHeading = "Appeal this decision",
        GoneAppealBody = "If you created this link and believe the removal is wrong, you can ask for the decision to be reviewed. Quote the full address you are asking about.",
        GoneAppealFormLabel = "Open the appeal form",
        GoneAppealEmailLabel = "Write to the abuse contact",
        GoneAppealUnconfigured = "Ask the operator of this instance to review the decision.",
        GoneLegalNote = "Notice and action mechanism under Article 16 of the Digital Services Act.",
        BlockedDocumentTitle = "Link not available",
        BlockedHeading = "This link is not available here",
        BlockedBody = "The owner of this link has limited where or when it can be opened, and this request is outside those limits. The destination is not served, and this page deliberately does not redirect anywhere.",
        BlockedHint = "If someone sent you this link, ask them whether it is meant to work for you.",
        TooManyDocumentTitle = "Too many requests",
        TooManyHeading = "Too many requests",
        TooManyBody = "This address received too many requests from your network in a short time and is being rate limited. There is nothing wrong with the link itself.",
        TooManyRetryAfterFormat = "Try again in {0} seconds.",
        TooManyRetryGeneric = "Try again in a moment.",
        SupportLabel = "Support",
        PrivacyLabel = "Privacy",
    };
}
