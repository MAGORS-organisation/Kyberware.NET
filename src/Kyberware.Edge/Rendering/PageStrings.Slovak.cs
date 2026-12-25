namespace Kyberware.Edge.Rendering;

/// <content>
/// The Slovak texts. They address the visitor formally. A no-break space follows each one-letter word and
/// joins a number with its noun, so that no line ends between them.
/// </content>
internal sealed partial record PageStrings
{
    /// <summary>The Slovak texts.</summary>
    internal static PageStrings Slovak { get; } = new()
    {
        LanguageTag = "sk",
        InterstitialDocumentTitle = "Pokračujte v\u00A0aplikácii",
        InterstitialHeading = "Pokračujte v\u00A0aplikácii",
        InterstitialLede = "Tento prehliadač nedokáže otvoriť aplikáciu sám. Použite tlačidlo nižšie a\u00A0aplikácia sa otvorí na správnej obrazovke.",
        OpenInApp = "Otvoriť v\u00A0aplikácii",
        ContinueToAppStore = "Pokračovať do App Store",
        ContinueToGooglePlay = "Pokračovať na Google Play",
        ContinueToStore = "Pokračovať do obchodu s\u00A0aplikáciami",
        ContinueToWebsite = "Pokračovať na webovú stránku",
        DestinationLabel = "Cieľová adresa",
        CountdownRunning = "Ak sa nič nestane, stránka vás o\u00A0chvíľu automaticky presmeruje.",
        CountdownStopped = "Automatické presmerovanie je zastavené. Ak chcete pokračovať, použite jedno z\u00A0tlačidiel vyššie.",
        StopAutoRedirect = "Zastaviť automatické presmerovanie",
        ClaimCodeHeading = "Váš jednorazový kód",
        ClaimCodeLede = "Po inštalácii zadajte tento kód v\u00A0aplikácii. Otvorí sa obrazovka, na ktorú vedie tento odkaz.",
        ClaimCodeNoteFormat = "Kód platí {0}\u00A0minút a\u00A0dá sa použiť iba raz.",
        ClaimCodeAccessiblePrefix = "Kód",
        ConsentPromptHeading = "Otvorenie odkazu po inštalácii",
        ConsentPromptBody = "Ak pred otvorením obchodu s\u00A0aplikáciami povolíte prepojenie tohto kliknutia s\u00A0inštaláciou, aplikácia bude môcť po nainštalovaní otvoriť obrazovku, na ktorú vedie tento odkaz.",
        ConsentPromptSubmit = "Povoliť prepojenie tohto odkazu s\u00A0inštaláciou",
        NotFoundDocumentTitle = "Odkaz nie je dostupný",
        NotFoundHeading = "Tento odkaz nie je dostupný",
        NotFoundBody = "Adresa, ktorú ste otvorili, na tejto doméne nikam nevedie.",
        NotFoundHint = "Ak vám odkaz niekto poslal, požiadajte ho, aby vám ho poslal znova.",
        GoneDocumentTitle = "Odkaz bol odstránený",
        GoneHeading = "Tento odkaz bol odstránený",
        GoneBody = "Odkaz bol vyradený z\u00A0prevádzky po nahlásení zneužitia. Na cieľovú adresu už nevedie a\u00A0táto stránka vás zámerne nikam nepresmeruje.",
        GoneRetention = "Odkaz aj nahlásenie zostávajú uložené, aby sa rozhodnutie dalo preskúmať. Nič sa nevymazalo potichu.",
        GoneAppealHeading = "Odvolanie proti rozhodnutiu",
        GoneAppealBody = "Ak ste tento odkaz vytvorili a\u00A0jeho odstránenie považujete za nesprávne, môžete požiadať o\u00A0preskúmanie rozhodnutia. Uveďte celú adresu odkazu, ktorého sa žiadosť týka.",
        GoneAppealFormLabel = "Otvoriť formulár na odvolanie",
        GoneAppealEmailLabel = "Poslať odvolanie e-mailom",
        GoneAppealUnconfigured = "O\u00A0preskúmanie rozhodnutia požiadajte prevádzkovateľa tejto služby.",
        GoneLegalNote = "Mechanizmus oznamovania a\u00A0prijímania opatrení podľa článku\u00A016 aktu o\u00A0digitálnych službách.",
        BlockedDocumentTitle = "Odkaz nie je dostupný",
        BlockedHeading = "Tento odkaz tu nie je dostupný",
        BlockedBody = "Vlastník odkazu obmedzil, kde alebo kedy sa dá otvoriť, a\u00A0vaša požiadavka tieto podmienky nespĺňa. Cieľová adresa sa preto nezobrazí a\u00A0táto stránka vás zámerne nikam nepresmeruje.",
        BlockedHint = "Ak vám odkaz niekto poslal, opýtajte sa ho, či má fungovať aj u\u00A0vás.",
        TooManyDocumentTitle = "Príliš veľa požiadaviek",
        TooManyHeading = "Príliš veľa požiadaviek",
        TooManyBody = "Z\u00A0vašej siete prišlo na túto adresu za krátky čas príliš veľa požiadaviek, preto je prístup dočasne obmedzený. Samotný odkaz je v\u00A0poriadku.",
        TooManyRetryAfterFormat = "Skúste to znova o\u00A0{0}\u00A0s.",
        TooManyRetryGeneric = "Skúste to znova o\u00A0chvíľu.",
        SupportLabel = "Podpora",
        PrivacyLabel = "Ochrana osobných údajov",
    };
}
