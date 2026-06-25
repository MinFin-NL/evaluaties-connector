namespace EvaluatiesConnector.Domain.Domain;

/// <summary>
///     Ministry budget chapters (Rijksbegroting hoofdstukken)
/// </summary>
public enum Ministry
{
    AlgemeneZaken,
    Koninkrijksrelaties,
    BuitenlandseZaken,
    Justitie,
    BinnenlandseZaken,
    Onderwijs,
    Financien,
    Defensie,
    VolkshuisvestingOudRO,
    Infrastructuur,
    Economie,
    Landbouw,
    SocialeZaken,
    Volksgezondheid,
    BuitenlandseHandel,
    Wonen,
    Asiel,
    VolkshuisvestingNieuwRO,
    Klimaat,
    Groeifonds
}

/// <summary>
///     Extension methods for Ministry enum
/// </summary>
public static class MinistryExtensions
{
    public static string GetDisplayName(this Ministry ministry)
    {
        return ministry switch
        {
            Ministry.AlgemeneZaken => "III Algemene Zaken",
            Ministry.Koninkrijksrelaties => "IV Koninkrijksrelaties",
            Ministry.BuitenlandseZaken => "V Buitenlandse Zaken",
            Ministry.Justitie => "VI Justitie en Veiligheid",
            Ministry.BinnenlandseZaken => "VII Binnenlandse Zaken en Koninkrijksrelaties",
            Ministry.Onderwijs => "VIII Onderwijs, Cultuur en Wetenschap",
            Ministry.Financien => "IX Financiën en Nationale Schuld",
            Ministry.Defensie => "X Defensie",
            Ministry.VolkshuisvestingOudRO => "XI Volkshuisvesting, Ruimtelijke Ordening en Milieubeheer",
            Ministry.Infrastructuur => "XII Infrastructuur en Waterstaat",
            Ministry.Economie => "XIII Economische Zaken",
            Ministry.Landbouw => "XIV Landbouw, Visserij, Voedselzekerheid en Natuur",
            Ministry.SocialeZaken => "XV Sociale Zaken en Werkgelegenheid",
            Ministry.Volksgezondheid => "XVI Volksgezondheid, Welzijn en Sport",
            Ministry.BuitenlandseHandel => "XVII Buitenlandse Handel en Ontwikkeling",
            Ministry.Wonen => "XVIII Wonen en Rijksdienst",
            Ministry.Asiel => "XX Asiel en Migratie",
            Ministry.VolkshuisvestingNieuwRO => "XXII Volkshuisvesting en Ruimtelijke Ordening",
            Ministry.Klimaat => "XXIII Klimaat en Groene Groei",
            Ministry.Groeifonds => "L Nationaal Groeifonds",
            _ => ministry.ToString()
        };
    }

    /// <summary>
    ///     Returns a robust phrase used to match this ministry against the <c>chapter</c>
    ///     (begrotingshoofdstuk) field. It uses the budget-chapter roman numeral plus the
    ///     distinctive part of the ministry name, so it matches:
    ///     <list type="bullet">
    ///       <item>the canonical value, e.g. "IX Financiën en Nationale Schuld";</item>
    ///       <item>shorter variants, e.g. "IX Financiën";</item>
    ///       <item>multi-chapter strings that list several ministries in one field,
    ///             e.g. "IX Financiën en Nationale Schuld, XV Sociale Zaken en Werkgelegenheid".</item>
    ///     </list>
    ///     The roman numeral keeps it specific enough to avoid matching unrelated chapters.
    ///     This is the value to use for contains/phrase matching; <see cref="GetDisplayName"/>
    ///     remains the full human-readable name for display.
    /// </summary>
    public static string GetChapterMatchTerm(this Ministry ministry)
    {
        return ministry switch
        {
            Ministry.AlgemeneZaken => "III Algemene Zaken",
            Ministry.Koninkrijksrelaties => "IV Koninkrijksrelaties",
            Ministry.BuitenlandseZaken => "V Buitenlandse Zaken",
            Ministry.Justitie => "VI Justitie",
            Ministry.BinnenlandseZaken => "VII Binnenlandse Zaken",
            Ministry.Onderwijs => "VIII Onderwijs",
            Ministry.Financien => "IX Financiën",
            Ministry.Defensie => "X Defensie",
            Ministry.VolkshuisvestingOudRO => "XI Volkshuisvesting",
            Ministry.Infrastructuur => "XII Infrastructuur",
            Ministry.Economie => "XIII Economische Zaken",
            Ministry.Landbouw => "XIV Landbouw",
            Ministry.SocialeZaken => "XV Sociale Zaken",
            Ministry.Volksgezondheid => "XVI Volksgezondheid",
            Ministry.BuitenlandseHandel => "XVII Buitenlandse Handel",
            Ministry.Wonen => "XVIII Wonen",
            Ministry.Asiel => "XX Asiel",
            Ministry.VolkshuisvestingNieuwRO => "XXII Volkshuisvesting",
            Ministry.Klimaat => "XXIII Klimaat",
            Ministry.Groeifonds => "L Nationaal Groeifonds",
            _ => ministry.GetDisplayName()
        };
    }
}
