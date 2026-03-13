namespace EvaluatiesConnector.Presentation.AdminPortal.Services;

/// <summary>
/// Service to monitor and interact with the integrated MCP server.
/// Provides status information and testing capabilities for the UI.
/// </summary>
public class McpServerService
{
    private readonly ILogger<McpServerService> _logger;
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public McpServerService(
        ILogger<McpServerService> logger,
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory)
    {
        _logger = logger;
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
    }

    public bool IsApiKeyConfigured => 
        !string.IsNullOrEmpty(_configuration["Authentication:Mcp:ApiKey"]);

    public bool IsMcpAuthenticationEnabled =>
        _configuration.GetValue<bool>("Authentication:Mcp:Enabled");

    public string ApiKeyStatus => IsApiKeyConfigured ? "Enabled" : "Disabled (Dev Mode)";

    private void AddApiKeyHeader(HttpRequestMessage request)
    {
        if (IsMcpAuthenticationEnabled && IsApiKeyConfigured)
        {
            var apiKey = _configuration["Authentication:Mcp:ApiKey"];
            request.Headers.Add("Authorization", $"Bearer {apiKey}");
            _logger.LogDebug("Adding Authorization header with API key (length: {Length})", apiKey?.Length ?? 0);
        }
        else
        {
            _logger.LogWarning("MCP Authentication not configured. Enabled: {Enabled}, Has Key: {HasKey}", 
                IsMcpAuthenticationEnabled, IsApiKeyConfigured);
        }
    }

    public string[] RegisteredTools => new[] 
    { 
        "search - Search through evaluation documents using semantic search",
        "discover - Discover available evaluations with metadata"
    };

    public async Task<McpServerStatus> GetStatusAsync()
    {
        try
        {
            var client = _httpClientFactory.CreateClient("McpClient");
            var response = await client.GetAsync("/health");
            var isHealthy = response.IsSuccessStatusCode;

            return new McpServerStatus
            {
                IsRunning = true,
                IsHealthy = isHealthy,
                Endpoint = "/mcp",
                ApiKeyRequired = IsApiKeyConfigured,
                ToolCount = RegisteredTools.Length,
                LastChecked = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check MCP server status");
            return new McpServerStatus
            {
                IsRunning = false,
                IsHealthy = false,
                Endpoint = "/mcp",
                ApiKeyRequired = IsApiKeyConfigured,
                ToolCount = 0,
                LastChecked = DateTime.UtcNow,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task<McpTestResult> TestInitializeAsync()
    {
        var startTime = DateTime.UtcNow;
        try
        {
            var client = _httpClientFactory.CreateClient("McpClient");
            var requestBody = new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { },
                    clientInfo = new
                    {
                        name = "WebApp-Test",
                        version = "1.0"
                    }
                }
            };

            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            request.Headers.Add("Accept", "application/json, text/event-stream");
            AddApiKeyHeader(request);
            request.Content = JsonContent.Create(requestBody);
            
            var response = await client.SendAsync(request);
            var responseTime = DateTime.UtcNow - startTime;
            var content = await response.Content.ReadAsStringAsync();

            return new McpTestResult
            {
                Success = response.IsSuccessStatusCode,
                Method = "initialize",
                ResponseTime = responseTime,
                StatusCode = (int)response.StatusCode,
                Response = content,
                Timestamp = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var responseTime = DateTime.UtcNow - startTime;
            _logger.LogError(ex, "MCP initialize test failed");
            return new McpTestResult
            {
                Success = false,
                Method = "initialize",
                ResponseTime = responseTime,
                StatusCode = 0,
                Response = ex.Message,
                Timestamp = DateTime.UtcNow
            };
        }
    }

    public async Task<McpTestResult> TestToolsListAsync()
    {
        var startTime = DateTime.UtcNow;
        try
        {
            var client = _httpClientFactory.CreateClient("McpClient");
            var requestBody = new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/list",
                @params = new { }
            };

            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            request.Headers.Add("Accept", "application/json, text/event-stream");
            AddApiKeyHeader(request);
            request.Content = JsonContent.Create(requestBody);
            
            var response = await client.SendAsync(request);
            var responseTime = DateTime.UtcNow - startTime;
            var content = await response.Content.ReadAsStringAsync();

            return new McpTestResult
            {
                Success = response.IsSuccessStatusCode,
                Method = "tools/list",
                ResponseTime = responseTime,
                StatusCode = (int)response.StatusCode,
                Response = content,
                Timestamp = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var responseTime = DateTime.UtcNow - startTime;
            _logger.LogError(ex, "MCP tools/list test failed");
            return new McpTestResult
            {
                Success = false,
                Method = "tools/list",
                ResponseTime = responseTime,
                StatusCode = 0,
                Response = ex.Message,
                Timestamp = DateTime.UtcNow
            };
        }
    }

    public async Task<McpTestResult> TestSearchToolAsync(string query, int topK = 5, double? minScore = null)
    {
        var startTime = DateTime.UtcNow;
        try
        {
            var client = _httpClientFactory.CreateClient("McpClient");
            
            // Build arguments dynamically
            var arguments = new Dictionary<string, object>
            {
                { "query", query },
                { "topK", topK }
            };
            
            if (minScore.HasValue)
            {
                arguments.Add("minScore", minScore.Value);
            }
            
            var requestBody = new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new
                {
                    name = "search",
                    arguments
                }
            };

            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            request.Headers.Add("Accept", "application/json, text/event-stream");
            AddApiKeyHeader(request);
            request.Content = JsonContent.Create(requestBody);
            
            var response = await client.SendAsync(request);
            var responseTime = DateTime.UtcNow - startTime;
            var content = await response.Content.ReadAsStringAsync();

            return new McpTestResult
            {
                Success = response.IsSuccessStatusCode,
                Method = "search tool",
                ResponseTime = responseTime,
                StatusCode = (int)response.StatusCode,
                Response = content,
                Timestamp = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to test search tool");
            return new McpTestResult
            {
                Success = false,
                Method = "search tool",
                ResponseTime = DateTime.UtcNow - startTime,
                StatusCode = 0,
                Response = ex.Message,
                Timestamp = DateTime.UtcNow
            };
        }
    }

    public async Task<McpTestResult> TestDiscoverToolAsync(int? year = null, string? department = null, int? limit = null)
    {
        var startTime = DateTime.UtcNow;
        try
        {
            var client = _httpClientFactory.CreateClient("McpClient");
            
            // Build arguments dynamically - only include non-null values
            var arguments = new Dictionary<string, object>();
            
            if (year.HasValue)
            {
                arguments.Add("year", year.Value);
            }
            
            if (!string.IsNullOrWhiteSpace(department))
            {
                arguments.Add("department", department);
            }
            
            if (limit.HasValue)
            {
                arguments.Add("limit", limit.Value);
            }
            
            var requestBody = new
            {
                jsonrpc = "2.0",
                id = 4,
                method = "tools/call",
                @params = new
                {
                    name = "discover",
                    arguments
                }
            };

            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            request.Headers.Add("Accept", "application/json, text/event-stream");
            AddApiKeyHeader(request);
            request.Content = JsonContent.Create(requestBody);
            
            var response = await client.SendAsync(request);
            var responseTime = DateTime.UtcNow - startTime;
            var content = await response.Content.ReadAsStringAsync();

            return new McpTestResult
            {
                Success = response.IsSuccessStatusCode,
                Method = "discover tool",
                ResponseTime = responseTime,
                StatusCode = (int)response.StatusCode,
                Response = content,
                Timestamp = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to test discover tool");
            return new McpTestResult
            {
                Success = false,
                Method = "discover tool",
                ResponseTime = DateTime.UtcNow - startTime,
                StatusCode = 0,
                Response = ex.Message,
                Timestamp = DateTime.UtcNow
            };
        }
    }
}

public class McpServerStatus
{
    public bool IsRunning { get; set; }
    public bool IsHealthy { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public bool ApiKeyRequired { get; set; }
    public int ToolCount { get; set; }
    public DateTime LastChecked { get; set; }
    public string? ErrorMessage { get; set; }
}

public class McpTestResult
{
    public bool Success { get; set; }
    public string Method { get; set; } = string.Empty;
    public TimeSpan ResponseTime { get; set; }
    public int StatusCode { get; set; }
    public string Response { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
}
