using System.Collections.Frozen;

namespace Kyberware.Cli.Rules;

/// <summary>
/// The officially assigned ISO 3166-1 country codes, for the hint that turns an alpha-3 code such
/// as <c>CZE</c>, which never matches a rule, into the alpha-2 code <c>CZ</c> the server compares.
/// </summary>
/// <remarks>
/// The table is built in, rather than read from <c>RegionInfo</c>, so the hint is the same on every
/// machine: the CLI runs with invariant globalization and does not depend on ICU data.
/// </remarks>
internal static class CountryCodes
{
    /// <summary>
    /// Every officially assigned code as alpha-2 followed by alpha-3, five letters per entry, in
    /// alpha-2 order (249 entries).
    /// </summary>
    private static readonly string[] Pairs =
    [
        "ADAND", "AEARE", "AFAFG", "AGATG", "AIAIA", "ALALB", "AMARM", "AOAGO", "AQATA", "ARARG", "ASASM", "ATAUT",
        "AUAUS", "AWABW", "AXALA", "AZAZE",
        "BABIH", "BBBRB", "BDBGD", "BEBEL", "BFBFA", "BGBGR", "BHBHR", "BIBDI", "BJBEN", "BLBLM", "BMBMU", "BNBRN",
        "BOBOL", "BQBES", "BRBRA", "BSBHS", "BTBTN", "BVBVT", "BWBWA", "BYBLR", "BZBLZ",
        "CACAN", "CCCCK", "CDCOD", "CFCAF", "CGCOG", "CHCHE", "CICIV", "CKCOK", "CLCHL", "CMCMR", "CNCHN", "COCOL",
        "CRCRI", "CUCUB", "CVCPV", "CWCUW", "CXCXR", "CYCYP", "CZCZE",
        "DEDEU", "DJDJI", "DKDNK", "DMDMA", "DODOM", "DZDZA",
        "ECECU", "EEEST", "EGEGY", "EHESH", "ERERI", "ESESP", "ETETH",
        "FIFIN", "FJFJI", "FKFLK", "FMFSM", "FOFRO", "FRFRA",
        "GAGAB", "GBGBR", "GDGRD", "GEGEO", "GFGUF", "GGGGY", "GHGHA", "GIGIB", "GLGRL", "GMGMB", "GNGIN", "GPGLP",
        "GQGNQ", "GRGRC", "GSSGS", "GTGTM", "GUGUM", "GWGNB", "GYGUY",
        "HKHKG", "HMHMD", "HNHND", "HRHRV", "HTHTI", "HUHUN",
        "IDIDN", "IEIRL", "ILISR", "IMIMN", "ININD", "IOIOT", "IQIRQ", "IRIRN", "ISISL", "ITITA",
        "JEJEY", "JMJAM", "JOJOR", "JPJPN",
        "KEKEN", "KGKGZ", "KHKHM", "KIKIR", "KMCOM", "KNKNA", "KPPRK", "KRKOR", "KWKWT", "KYCYM", "KZKAZ",
        "LALAO", "LBLBN", "LCLCA", "LILIE", "LKLKA", "LRLBR", "LSLSO", "LTLTU", "LULUX", "LVLVA", "LYLBY",
        "MAMAR", "MCMCO", "MDMDA", "MEMNE", "MFMAF", "MGMDG", "MHMHL", "MKMKD", "MLMLI", "MMMMR", "MNMNG", "MOMAC",
        "MPMNP", "MQMTQ", "MRMRT", "MSMSR", "MTMLT", "MUMUS", "MVMDV", "MWMWI", "MXMEX", "MYMYS", "MZMOZ",
        "NANAM", "NCNCL", "NENER", "NFNFK", "NGNGA", "NINIC", "NLNLD", "NONOR", "NPNPL", "NRNRU", "NUNIU", "NZNZL",
        "OMOMN",
        "PAPAN", "PEPER", "PFPYF", "PGPNG", "PHPHL", "PKPAK", "PLPOL", "PMSPM", "PNPCN", "PRPRI", "PSPSE", "PTPRT",
        "PWPLW", "PYPRY",
        "QAQAT",
        "REREU", "ROROU", "RSSRB", "RURUS", "RWRWA",
        "SASAU", "SBSLB", "SCSYC", "SDSDN", "SESWE", "SGSGP", "SHSHN", "SISVN", "SJSJM", "SKSVK", "SLSLE", "SMSMR",
        "SNSEN", "SOSOM", "SRSUR", "SSSSD", "STSTP", "SVSLV", "SXSXM", "SYSYR", "SZSWZ",
        "TCTCA", "TDTCD", "TFATF", "TGTGO", "THTHA", "TJTJK", "TKTKL", "TLTLS", "TMTKM", "TNTUN", "TOTON", "TRTUR",
        "TTTTO", "TVTUV", "TWTWN", "TZTZA",
        "UAUKR", "UGUGA", "UMUMI", "USUSA", "UYURY", "UZUZB",
        "VAVAT", "VCVCT", "VEVEN", "VGVGB", "VIVIR", "VNVNM", "VUVUT",
        "WFWLF", "WSWSM",
        "YEYEM", "YTMYT",
        "ZAZAF", "ZMZMB", "ZWZWE",
    ];

    /// <summary>Alpha-2 codes by alpha-3 code, both in upper case.</summary>
    private static readonly FrozenDictionary<string, string> ByAlpha3 =
        Pairs.ToFrozenDictionary(pair => pair[2..], pair => pair[..2], StringComparer.Ordinal);

    /// <summary>The number of codes in the table.</summary>
    public static int Count => ByAlpha3.Count;

    /// <summary>Finds the alpha-2 code of an officially assigned alpha-3 code.</summary>
    /// <param name="value">The alpha-3 code, in any case, with or without surrounding white space.</param>
    /// <returns>The alpha-2 code in upper case, for example <c>CZ</c> for <c>cze</c>, or <see langword="null"/>.</returns>
    public static string? FromAlpha3(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string code = value.Trim().ToUpperInvariant();
        return ByAlpha3.TryGetValue(code, out string? alpha2) ? alpha2 : null;
    }
}
