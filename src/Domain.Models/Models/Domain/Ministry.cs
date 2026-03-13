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
}
