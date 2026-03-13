using Azure;
using Azure.AI.TextAnalytics;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace EvaluatiesConnector.Infrastructure.Azure.AI;

/// <summary>
///     Azure Text Analytics service for entity recognition and key phrase extraction
/// </summary>
public class TextAnalyticsService
{
    /// <summary>
    /// Validates Azure Text Analytics configuration.
    /// </summary>
    public static ValidationResult Validate(IConfiguration config)
    {
        var endpoint = config["Azure:TextAnalytics:Endpoint"];

        if (string.IsNullOrEmpty(endpoint))
            return ValidationResult.Failure("Azure Text Analytics endpoint not configured. Please set Azure:TextAnalytics:Endpoint in appsettings.json");

        // API key is optional – managed identity (DefaultAzureCredential) is used when absent
        return ValidationResult.Success();
    }

    private const double MinConfidenceScore = 0.70; // Production-ready threshold
    private const int MaxEntitiesPerChunk = 50;
    private const int MaxKeyPhrasesPerChunk = 10; // Top 10 most relevant multi-word phrases
    private const string Language = "nl"; // Dutch
    private readonly TextAnalyticsClient _client;
    private readonly ILogger<TextAnalyticsService> _logger;
    private readonly SemaphoreSlim _rateLimiter;
    private readonly ResiliencePipeline _retryPipeline;

    public TextAnalyticsService(string endpoint, string? apiKey, ILogger<TextAnalyticsService> logger, TokenCredential? credential = null)
    {
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(apiKey))
            _client = new TextAnalyticsClient(new Uri(endpoint), new AzureKeyCredential(apiKey));
        else if (credential != null)
            _client = new TextAnalyticsClient(new Uri(endpoint), credential);
        else
            throw new InvalidOperationException("Either apiKey or TokenCredential must be provided.");

        // Rate limiter: Max 100 concurrent requests (Azure TA limit is 100 per 10s)
        // With 5 policies × 20 chunks = 100 concurrent requests, we'll hit the limit and trigger retries
        _rateLimiter = new SemaphoreSlim(100, 100);

        // Retry pipeline for handling rate limits and transient failures
        // More resilient: 10 attempts, longer delays, handles more error types
        _retryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 10,
                Delay = TimeSpan.FromSeconds(5),
                MaxDelay = TimeSpan.FromMinutes(2),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder().Handle<RequestFailedException>(ex =>
                    ex.Status == 429 ||  // Rate limit
                    ex.Status == 503 ||  // Service unavailable
                    ex.Status == 408 ||  // Request timeout
                    ex.Status >= 500)    // Server errors
                .Handle<TimeoutException>()
                .Handle<HttpRequestException>(),
                OnRetry = args =>
                {
                    var exception = args.Outcome.Exception as RequestFailedException;
                    _logger.LogWarning(
                        "Azure Text Analytics retry {Attempt}/{Max} after {Delay:0.0}s. Status: {Status}, Error: {Message}",
                        args.AttemptNumber + 1, 10, args.RetryDelay.TotalSeconds, 
                        exception?.Status ?? 0, args.Outcome.Exception?.Message ?? "Unknown");
                    return ValueTask.CompletedTask;
                }
            })
            .Build();

        _logger.LogInformation("Initialized Azure Text Analytics client with retry policy for endpoint {Endpoint}",
            endpoint);
    }

    /// <summary>
    ///     Extract entities and key phrases from text
    /// </summary>
    public async Task<EnrichmentResult> ExtractEntitiesAsync(
        string text,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 10) return new EnrichmentResult();

        try
        {
            // Azure Text Analytics has a 5,120 character limit per document
            var truncatedText = text.Length > 5000 ? text.Substring(0, 5000) : text;

            // Execute entity recognition and key phrase extraction in parallel
            var entitiesTask = RecognizeEntitiesAsync(truncatedText, ct);
            var keyPhrasesTask = ExtractKeyPhrasesAsync(truncatedText, ct);

            await Task.WhenAll(entitiesTask, keyPhrasesTask);

            var entities = await entitiesTask;
            var keyPhrases = await keyPhrasesTask;

            return new EnrichmentResult
            {
                Organizations = entities.Where(e => e.Category == "Organization").Select(e => e.Text).Distinct()
                    .ToList(),
                Locations = entities.Where(e => e.Category == "Location").Select(e => e.Text).Distinct().ToList(),
                Persons = entities.Where(e => e.Category == "Person").Select(e => e.Text).Distinct().ToList(),
                Dates = entities.Where(e => e.Category == "DateTime").Select(e => e.Text).Distinct().ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Entity extraction failed");
            return new EnrichmentResult();
        }
    }

    /// <summary>
    ///     Process multiple chunks in a batch (max 25 per batch for Azure limit)
    /// </summary>
    public async Task<List<EnrichmentResult>> ExtractEntitiesBatchAsync(
        List<string> texts,
        CancellationToken ct = default)
    {
        var results = new List<EnrichmentResult>();
        const int batchSize = 25; // Azure Text Analytics limit

        for (var i = 0; i < texts.Count; i += batchSize)
        {
            var batch = texts.Skip(i).Take(batchSize).ToList();

            foreach (var text in batch)
            {
                var result = await ExtractEntitiesAsync(text, ct);
                results.Add(result);
            }

            // Rate limiting: small delay between batches
            if (i + batchSize < texts.Count) await Task.Delay(100, ct);
        }

        return results;
    }

    private async Task<List<EntityInfo>> RecognizeEntitiesAsync(string text, CancellationToken ct)
    {
        try
        {
            await _rateLimiter.WaitAsync(ct);
            Response<CategorizedEntityCollection> response;
            try
            {
                response = await _retryPipeline.ExecuteAsync(
                    async token => { return await _client.RecognizeEntitiesAsync(text, Language, token); }, ct);
            }
            finally
            {
                _rateLimiter.Release();
            }

            return response.Value
                .Where(entity => entity.ConfidenceScore >= MinConfidenceScore)
                .Take(MaxEntitiesPerChunk)
                .Select(entity => new EntityInfo
                {
                    Text = entity.Text,
                    Category = entity.Category.ToString(),
                    Confidence = entity.ConfidenceScore
                })
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Entity recognition failed");
            return new List<EntityInfo>();
        }
    }

    private async Task<List<string>> ExtractKeyPhrasesAsync(string text, CancellationToken ct)
    {
        try
        {
            await _rateLimiter.WaitAsync(ct);
            Response<KeyPhraseCollection> response;
            try
            {
                response = await _retryPipeline.ExecuteAsync(
                    async token => { return await _client.ExtractKeyPhrasesAsync(text, Language, token); }, ct);
            }
            finally
            {
                _rateLimiter.Release();
            }

            return response.Value
                .Where(IsRelevantKeyPhrase) // Smart filtering
                .Take(MaxKeyPhrasesPerChunk)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Key phrase extraction failed");
            return new List<string>();
        }
    }

    private static bool IsRelevantKeyPhrase(string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return false;

        var lowerPhrase = phrase.ToLower();
        var wordCount = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

        // Minimum 2 words (multi-word phrases are more meaningful)
        if (wordCount < 2) return false;

        // Maximum 5 words (avoid long sentence fragments)
        if (wordCount > 5) return false;

        // Minimum length (avoid very short phrases)
        if (phrase.Length < 5) return false;

        // Filter out document structure terms
        var documentTerms = new[]
        {
            "bijlage", "hoofdstuk", "pagina", "inhoud", "tabel",
            "figuur", "box", "samenvatting", "inleiding", "conclusie"
        };
        if (documentTerms.Any(term => lowerPhrase.Contains(term))) return false;

        // Filter out very generic single-concept terms (even if multi-word)
        var genericPhrases = new[]
        {
            "van het", "voor de", "in de", "op de", "met de",
            "door de", "aan de", "bij de", "uit de", "naar de"
        };
        if (genericPhrases.Any(gp => lowerPhrase == gp)) return false;

        return true;
    }
}

public class EntityInfo
{
    public string Text { get; set; } = "";
    public string Category { get; set; } = "";
    public double Confidence { get; set; }
}

public class EnrichmentResult
{
    public List<string> Organizations { get; set; } = new();
    public List<string> Locations { get; set; } = new();
    public List<string> Persons { get; set; } = new();
    public List<string> Dates { get; set; } = new();

    public int TotalEntities => Organizations.Count + Locations.Count + Persons.Count + Dates.Count;
}