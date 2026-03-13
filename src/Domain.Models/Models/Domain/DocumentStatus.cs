namespace EvaluatiesConnector.Domain.Domain;

/// <summary>
///     Status of policy evaluations
/// </summary>
public enum DocumentStatus
{
    Aangekondigd,
    Afgerond,
    Geannuleerd,
    InUitvoering
}

/// <summary>
///     Extension methods for DocumentStatus enum
/// </summary>
public static class DocumentStatusExtensions
{
    public static string GetDisplayName(this DocumentStatus status)
    {
        return status switch
        {
            DocumentStatus.Aangekondigd => "Aangekondigd",
            DocumentStatus.Afgerond => "Afgerond",
            DocumentStatus.Geannuleerd => "Geannuleerd",
            DocumentStatus.InUitvoering => "In uitvoering",
            _ => status.ToString()
        };
    }
}
