using System.Diagnostics;
using Azure;
using Azure.AI.OpenAI;
using Azure.Core;
using EvaluatiesConnector.Infrastructure.Azure.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.Retry;

namespace EvaluatiesConnector.Infrastructure.Azure.AI;

/// <summary>
///     Azure OpenAI service for generating text embeddings for semantic search
/// </summary>
public class OpenAIEmbeddingService
{
    /// <summary>
    /// Validates Azure OpenAI configuration.
    /// </summary>
    public static ValidationResult Validate(IConfiguration config)
    {
        var endpoint = config["Azure:OpenAI:Endpoint"];
        var embeddingModel = config["Azure:OpenAI:EmbeddingDeploymentName"];

        if (string.IsNullOrEmpty(endpoint))
            return ValidationResult.Failure("Azure OpenAI endpoint not configured. Please set Azure:OpenAI:Endpoint in appsettings.json");

        // API key is optional – managed identity (DefaultAzureCredential) is used when absent

        if (string.IsNullOrEmpty(embeddingModel))
            return ValidationResult.Failure("Azure OpenAI embedding deployment name not configured. Please set Azure:OpenAI:EmbeddingDeploymentName in appsettings.json");

        return ValidationResult.Success();
    }

    private const int MaxDimensions = 3072; // text-embedding-3-large max quality
    private const int BatchSize = 16; // Azure OpenAI limit for batch embeddings
    private readonly OpenAIClient _client;
    private readonly string _deploymentName;
    private readonly ILogger<OpenAIEmbeddingService> _logger;
    private readonly SemaphoreSlim _rateLimiter;
    private readonly ResiliencePipeline _retryPipeline;

    public OpenAIEmbeddingService(string endpoint, string? apiKey, string deploymentName,
        ILogger<OpenAIEmbeddingService>? logger = null, TokenCredential? credential = null)
    {
        _logger = logger ?? NullLogger<OpenAIEmbeddingService>.Instance;
        _logger.LogInformation(
            "Initializing Azure OpenAI Embeddings (model: {DeploymentName}, dimensions: {MaxDimensions})",
            deploymentName, MaxDimensions);

        if (!string.IsNullOrWhiteSpace(apiKey))
            _client = new OpenAIClient(new Uri(endpoint), new AzureKeyCredential(apiKey));
        else if (credential != null)
            _client = new OpenAIClient(new Uri(endpoint), credential);
        else
            throw new InvalidOperationException("Either apiKey or TokenCredential must be provided.");

        _deploymentName = deploymentName;

        // Rate limiter: Max 100 concurrent requests (conservative, Azure OpenAI typically allows 360-720 RPM)
        _rateLimiter = new SemaphoreSlim(100, 100);

        // Retry pipeline for handling rate limits with Retry-After header support
        _retryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 5,
                Delay = TimeSpan.FromSeconds(3),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder().Handle<RequestFailedException>(ex =>
                    ex.Status == 429 || // Rate limit
                    ex.Status == 503 || // Service unavailable
                    ex.Status >= 500), // Server errors
                OnRetry = args =>
                {
                    var exception = args.Outcome.Exception as RequestFailedException;
                    _logger.LogWarning(
                        "Azure OpenAI rate limited or failed. Retry {Attempt} after {Delay}s. Status: {Status}",
                        args.AttemptNumber, args.RetryDelay.TotalSeconds, exception?.Status);
                    return ValueTask.CompletedTask;
                }
            })
            .Build();

        _logger.LogInformation("Initialized Azure OpenAI client with retry policy for endpoint {Endpoint}", endpoint);
    }

    /// <summary>
    ///     Generate embedding for a single text chunk
    /// </summary>
    public async Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            // Return zero vector for empty text
            return new float[MaxDimensions];

        var textLength = text.Length;
        _logger.LogEmbeddingStarted(textLength);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            // Truncate text if too long (Azure OpenAI has 8191 token limit)
            var truncatedText = text.Length > 30000 ? text.Substring(0, 30000) : text;

            var options = new EmbeddingsOptions(_deploymentName, new[] { truncatedText });

            await _rateLimiter.WaitAsync(ct);
            Response<Embeddings> response;
            try
            {
                response = await _retryPipeline.ExecuteAsync(
                    async token => { return await _client.GetEmbeddingsAsync(options, token); }, ct);
            }
            finally
            {
                _rateLimiter.Release();
            }

            var embedding = response.Value.Data[0].Embedding.ToArray();

            // Ensure we got the expected dimensions
            if (embedding.Length != MaxDimensions)
                _logger.LogWarning("Expected {ExpectedDimensions}D vector, got {ActualDimensions}D", MaxDimensions,
                    embedding.Length);

            stopwatch.Stop();
            _logger.LogEmbeddingCompleted(textLength, embedding.Length, stopwatch.ElapsedMilliseconds);

            return embedding;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogEmbeddingFailed(textLength, ex);
            return new float[MaxDimensions]; // Return zero vector on error
        }
    }

    /// <summary>
    ///     Generate embeddings for multiple texts in batches (efficient batch processing)
    /// </summary>
    public async Task<List<float[]>> GenerateBatchEmbeddingsAsync(List<string> texts, CancellationToken ct = default)
    {
        var embeddings = new List<float[]>();

        // Process in batches of 16 (Azure OpenAI limit)
        for (var i = 0; i < texts.Count; i += BatchSize)
        {
            var batch = texts.Skip(i).Take(BatchSize).ToList();

            try
            {
                // Truncate each text to avoid token limits
                var truncatedBatch = batch
                    .Select(text => text.Length > 30000 ? text.Substring(0, 30000) : text)
                    .ToList();

                var options = new EmbeddingsOptions(_deploymentName, truncatedBatch);

                await _rateLimiter.WaitAsync(ct);
                Response<Embeddings> response;
                try
                {
                    response = await _retryPipeline.ExecuteAsync(
                        async token => { return await _client.GetEmbeddingsAsync(options, token); }, ct);
                }
                finally
                {
                    _rateLimiter.Release();
                }

                foreach (var embedding in response.Value.Data) embeddings.Add(embedding.Embedding.ToArray());

                // Progress indicator
                if ((i + BatchSize) % 100 == 0 || i + BatchSize >= texts.Count)
                    _logger.LogDebug("Generated {Current}/{Total} embeddings", Math.Min(i + BatchSize, texts.Count),
                        texts.Count);

                // Rate limiting: small delay between batches to avoid throttling
                if (i + BatchSize < texts.Count) await Task.Delay(100, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Batch embedding failed for batch at index {Index}", i);

                // Add zero vectors for failed batch
                for (var j = 0; j < batch.Count; j++) embeddings.Add(new float[MaxDimensions]);
            }
        }

        return embeddings;
    }

    /// <summary>
    ///     Get the embedding dimensions used by this service
    /// </summary>
    public int GetEmbeddingDimensions()
    {
        return MaxDimensions;
    }

    /// <summary>
    ///     Get the model name
    /// </summary>
    public string GetModelName()
    {
        return _deploymentName;
    }
}