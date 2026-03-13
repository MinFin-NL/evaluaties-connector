using Azure.Core;
using Azure.Identity;

namespace EvaluatiesConnector.Infrastructure.Azure;

/// <summary>
/// Provides a shared DefaultAzureCredential instance for key-optional authentication.
/// When API keys are configured, services use AzureKeyCredential (local dev without az login).
/// When API keys are absent, services fall back to DefaultAzureCredential (managed identity in Azure).
/// </summary>
public static class AzureCredentialFactory
{
    private static readonly Lazy<TokenCredential> _default = new(() => new DefaultAzureCredential());

    /// <summary>
    /// Gets a shared DefaultAzureCredential instance.
    /// Supports Azure CLI auth (local dev) and managed identity (Azure Container Apps).
    /// </summary>
    public static TokenCredential Default => _default.Value;
}
