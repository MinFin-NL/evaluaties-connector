namespace EvaluatiesConnector.Application.Ingestion.src.Utilities;

/// <summary>
///     Utility for constructing standardized blob storage paths for evaluation data.
///     All paths follow the pattern: {evaluationId}/{sanitizedArtifactName}/{file}
/// </summary>
public static class EvaluationPathUtility
{
    /// <summary>
    ///     Gets the path for the evaluation state file (tracks pipeline progress).
    /// </summary>
    /// <param name="evaluationId">The unique evaluation identifier</param>
    /// <returns>Path in format: {evaluationId}/state.json</returns>
    /// <example>
    ///     GetStatePath("doorlichting-rijksdienst-voor-ondernemend-nederland-rvo")
    ///     → "doorlichting-rijksdienst-voor-ondernemend-nederland-rvo/state.json"
    /// </example>
    public static string GetStatePath(string evaluationId) => $"{evaluationId}/state.json";

    /// <summary>
    ///     Gets the path for the evaluation discovery metadata (original crawled data).
    /// </summary>
    /// <param name="evaluationId">The unique evaluation identifier</param>
    /// <returns>Path in format: {evaluationId}/discovery.json</returns>
    /// <example>
    ///     GetDiscoveryPath("doorlichting-rijksdienst-voor-ondernemend-nederland-rvo")
    ///     → "doorlichting-rijksdienst-voor-ondernemend-nederland-rvo/discovery.json"
    /// </example>
    public static string GetDiscoveryPath(string evaluationId) => $"{evaluationId}/discovery.json";

    /// <summary>
    ///     Gets the path for the raw PDF artifact.
    /// </summary>
    /// <param name="evaluationId">The unique evaluation identifier</param>
    /// <param name="artifactName">The artifact name (e.g., "Hoofdrapport.pdf")</param>
    /// <returns>Path in format: {evaluationId}/{sanitizedArtifactName}/artifact.pdf</returns>
    /// <example>
    ///     GetArtifactPath("doorlichting-rijksdienst-voor-ondernemend-nederland-rvo", "Hoofdrapport.pdf")
    ///     → "doorlichting-rijksdienst-voor-ondernemend-nederland-rvo/hoofdrapport/artifact.pdf"
    /// </example>
    public static string GetArtifactPath(string evaluationId, string artifactName)
    {
        var folderName = ArtifactIdGenerator.GetFolderName(artifactName);
        return $"{evaluationId}/{folderName}/artifact.pdf";
    }

    /// <summary>
    ///     Gets the path for a parsed document (Document Intelligence analysis).
    /// </summary>
    /// <param name="evaluationId">The unique evaluation identifier</param>
    /// <param name="artifactName">The artifact name (e.g., "Hoofdrapport.pdf")</param>
    /// <returns>Path in format: {evaluationId}/{sanitizedArtifactName}/parsed.json</returns>
    /// <example>
    ///     GetParsedDocumentPath("doorlichting-rijksdienst-voor-ondernemend-nederland-rvo", "Hoofdrapport.pdf")
    ///     → "doorlichting-rijksdienst-voor-ondernemend-nederland-rvo/hoofdrapport/parsed.json"
    /// </example>
    public static string GetParsedDocumentPath(string evaluationId, string artifactName)
    {
        var folderName = ArtifactIdGenerator.GetFolderName(artifactName);
        return $"{evaluationId}/{folderName}/parsed.json";
    }

    /// <summary>
    ///     Gets the path for document chunks (RAG chunks with embeddings).
    /// </summary>
    /// <param name="evaluationId">The unique evaluation identifier</param>
    /// <param name="artifactName">The artifact name (e.g., "Hoofdrapport.pdf")</param>
    /// <returns>Path in format: {evaluationId}/{sanitizedArtifactName}/chunks.json</returns>
    /// <example>
    ///     GetChunksPath("doorlichting-rijksdienst-voor-ondernemend-nederland-rvo", "Hoofdrapport.pdf")
    ///     → "doorlichting-rijksdienst-voor-ondernemend-nederland-rvo/hoofdrapport/chunks.json"
    /// </example>
    public static string GetChunksPath(string evaluationId, string artifactName)
    {
        var folderName = ArtifactIdGenerator.GetFolderName(artifactName);
        return $"{evaluationId}/{folderName}/chunks.json";
    }
}
