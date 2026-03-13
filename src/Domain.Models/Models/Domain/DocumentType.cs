namespace EvaluatiesConnector.Domain.Domain;

/// <summary>
///     Document types for policy evaluations
/// </summary>
public enum DocumentType
{
    Agentschapsdoorlichting,
    Beleidsdoorlichting,
    Heroverweging,
    IBO,
    PeriodiekeRapportage,
    StudiegroepBegrotingsruimte
}

/// <summary>
///     Extension methods for DocumentType enum
/// </summary>
public static class DocumentTypeExtensions
{
    public static string GetDisplayName(this DocumentType type)
    {
        return type switch
        {
            DocumentType.Agentschapsdoorlichting => "Agentschapsdoorlichting",
            DocumentType.Beleidsdoorlichting => "Beleidsdoorlichting",
            DocumentType.Heroverweging => "Heroverweging",
            DocumentType.IBO => "IBO",
            DocumentType.PeriodiekeRapportage => "Periodieke rapportage",
            DocumentType.StudiegroepBegrotingsruimte => "Studiegroep begrotingsruimte",
            _ => type.ToString()
        };
    }
}
