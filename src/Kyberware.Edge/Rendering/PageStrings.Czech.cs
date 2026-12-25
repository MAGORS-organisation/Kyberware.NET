namespace Kyberware.Edge.Rendering;

/// <content>
/// The Czech texts. They address the visitor formally. A no-break space follows each one-letter word and
/// joins a number with its noun, so that no line ends between them.
/// </content>
internal sealed partial record PageStrings
{
    /// <summary>The Czech texts.</summary>
    internal static PageStrings Czech { get; } = new()
    {
        LanguageTag = "cs",
        InterstitialDocumentTitle = "Pokračujte v\u00A0aplikaci",
        InterstitialHeading = "Pokračujte v\u00A0aplikaci",
        InterstitialLede = "Tento prohlížeč neumí otevřít aplikaci sám. Použijte tlačítko níže a\u00A0aplikace se otevře na správné obrazovce.",
        OpenInApp = "Otevřít v\u00A0aplikaci",
        ContinueToAppStore = "Pokračovat do App Store",
        ContinueToGooglePlay = "Pokračovat na Google Play",
        ContinueToStore = "Pokračovat do obchodu s\u00A0aplikacemi",
        ContinueToWebsite = "Pokračovat na webovou stránku",
        DestinationLabel = "Cílová adresa",
        CountdownRunning = "Pokud se nic nestane, stránka vás za chvíli automaticky přesměruje.",
        CountdownStopped = "Automatické přesměrování je zastavené. Chcete-li pokračovat, použijte jedno z\u00A0tlačítek výše.",
        StopAutoRedirect = "Zastavit automatické přesměrování",
        ClaimCodeHeading = "Váš jednorázový kód",
        ClaimCodeLede = "Po instalaci zadejte tento kód v\u00A0aplikaci. Otevře se obrazovka, na kterou vede tento odkaz.",
        ClaimCodeNoteFormat = "Kód platí {0}\u00A0minut a\u00A0lze ho použít jen jednou.",
        ClaimCodeAccessiblePrefix = "Kód",
        ConsentPromptHeading = "Otevření odkazu po instalaci",
        ConsentPromptBody = "Pokud před otevřením obchodu s\u00A0aplikacemi povolíte propojení tohoto kliknutí s\u00A0instalací, aplikace bude moci po nainstalování otevřít obrazovku, na kterou vede tento odkaz.",
        ConsentPromptSubmit = "Povolit propojení tohoto odkazu s\u00A0instalací",
        NotFoundDocumentTitle = "Odkaz není dostupný",
        NotFoundHeading = "Tento odkaz není dostupný",
        NotFoundBody = "Adresa, kterou jste otevřeli, na této doméně nikam nevede.",
        NotFoundHint = "Pokud vám odkaz někdo poslal, požádejte ho, aby vám ho poslal znovu.",
        GoneDocumentTitle = "Odkaz byl odstraněn",
        GoneHeading = "Tento odkaz byl odstraněn",
        GoneBody = "Odkaz byl vyřazen z\u00A0provozu po nahlášení zneužití. Na cílovou adresu už nevede a\u00A0tato stránka vás záměrně nikam nepřesměruje.",
        GoneRetention = "Odkaz i\u00A0nahlášení zůstávají uložené, aby bylo možné rozhodnutí přezkoumat. Nic nebylo potichu smazáno.",
        GoneAppealHeading = "Odvolání proti rozhodnutí",
        GoneAppealBody = "Pokud jste tento odkaz vytvořili a\u00A0jeho odstranění považujete za nesprávné, můžete požádat o\u00A0přezkoumání rozhodnutí. Uveďte celou adresu odkazu, kterého se žádost týká.",
        GoneAppealFormLabel = "Otevřít formulář pro odvolání",
        GoneAppealEmailLabel = "Poslat odvolání e-mailem",
        GoneAppealUnconfigured = "O\u00A0přezkoumání rozhodnutí požádejte provozovatele této služby.",
        GoneLegalNote = "Mechanismus oznamování a\u00A0přijímání opatření podle článku\u00A016 nařízení o\u00A0digitálních službách.",
        BlockedDocumentTitle = "Odkaz není dostupný",
        BlockedHeading = "Tento odkaz zde není dostupný",
        BlockedBody = "Vlastník odkazu omezil, kde nebo kdy ho lze otevřít, a\u00A0váš požadavek tyto podmínky nesplňuje. Cílová adresa se proto nezobrazí a\u00A0tato stránka vás záměrně nikam nepřesměruje.",
        BlockedHint = "Pokud vám odkaz někdo poslal, zeptejte se ho, zda má fungovat i\u00A0u\u00A0vás.",
        TooManyDocumentTitle = "Příliš mnoho požadavků",
        TooManyHeading = "Příliš mnoho požadavků",
        TooManyBody = "Z\u00A0vaší sítě přišlo na tuto adresu během krátké doby příliš mnoho požadavků, proto je přístup dočasně omezený. Samotný odkaz je v\u00A0pořádku.",
        TooManyRetryAfterFormat = "Zkuste to znovu za {0}\u00A0s.",
        TooManyRetryGeneric = "Zkuste to znovu za chvíli.",
        SupportLabel = "Podpora",
        PrivacyLabel = "Ochrana osobních údajů",
    };
}
