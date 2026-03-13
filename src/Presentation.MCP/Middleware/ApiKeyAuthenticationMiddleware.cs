namespace EvaluatiesConnector.Presentation.MCP.Middleware;

/// <summary>
/// Simple API key authentication middleware for MCP endpoints.
/// Validates Authorization: Bearer <token> header against configured key.
/// </summary>
public class ApiKeyAuthenticationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ApiKeyAuthenticationMiddleware> _logger;
    private readonly string? _apiKey;
    private readonly bool _authEnabled;

    public ApiKeyAuthenticationMiddleware(
        RequestDelegate next, 
        IConfiguration configuration,
        ILogger<ApiKeyAuthenticationMiddleware> logger)
    {
        _next = next;
        _logger = logger;
        // Support multiple configuration paths for backwards compatibility
        _apiKey = configuration["Authentication:Mcp:ApiKey"];
        _authEnabled = configuration.GetValue<bool>("Authentication:Mcp:Enabled", true);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Skip authentication for health check endpoints
        if (context.Request.Path.StartsWithSegments("/health"))
        {
            await _next(context);
            return;
        }

        // If authentication is disabled or no API key is configured, allow all requests (dev mode)
        if (!_authEnabled || string.IsNullOrEmpty(_apiKey))
        {
            if (!_authEnabled)
            {
                _logger.LogDebug("Authentication disabled via configuration");
            }
            else
            {
                _logger.LogWarning("API key not configured - authentication disabled");
            }
            await _next(context);
            return;
        }

        // Check for Authorization: Bearer header
        if (!context.Request.Headers.TryGetValue("Authorization", out var authHeader))
        {
            _logger.LogWarning("Missing Authorization header from {RemoteIp}", context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "API key required. Provide Authorization: Bearer <token> header." });
            return;
        }

        var authHeaderValue = authHeader.ToString();
        if (!authHeaderValue.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Invalid Authorization header format from {RemoteIp}", context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Authorization header must use Bearer scheme." });
            return;
        }

        var extractedApiKey = authHeaderValue.Substring("Bearer ".Length).Trim();

        _logger.LogDebug("Received API key (length: {ReceivedLength}), Expected length: {ExpectedLength}", 
            extractedApiKey.Length, _apiKey?.Length ?? 0);

        // Validate API key
        if (string.IsNullOrEmpty(_apiKey) || !_apiKey.Equals(extractedApiKey))
        {
            _logger.LogWarning("Invalid API key from {RemoteIp}. Key mismatch.", context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Invalid API key." });
            return;
        }

        _logger.LogDebug("API key validated successfully for {RemoteIp}", context.Connection.RemoteIpAddress);
        _logger.LogInformation("Processing authenticated request to path: {Path}", context.Request.Path);
        await _next(context);
    }
}
