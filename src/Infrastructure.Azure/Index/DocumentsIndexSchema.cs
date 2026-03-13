using Azure.Search.Documents.Indexes.Models;

namespace EvaluatiesConnector.Infrastructure.Azure.Index;

/// <summary>
///     Defines the Azure AI Search index schema for document chunks with full-text search, vector search, and semantic
///     search.
/// </summary>
public static class DocumentsIndexSchema
{
    /// <summary>
    ///     Creates the schema for the documents index with chunk-level information.
    /// </summary>
    public static SearchIndex Create(string indexName)
    {
        var fields = new List<SearchField>
        {
            new SimpleField("id", SearchFieldDataType.String) { IsKey = true, IsFilterable = true },
            new SimpleField("chunkId", SearchFieldDataType.String) { IsFilterable = true },
            new SearchableField("title") { IsFilterable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SimpleField("evaluationId", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SearchableField("artifactName")
                { IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SimpleField("sourceUrl", SearchFieldDataType.String) { IsFilterable = true },
            new SimpleField("artifactUrl", SearchFieldDataType.String) { IsFilterable = true },
            new SimpleField("chunkIndex", SearchFieldDataType.Int32) { IsFilterable = true, IsSortable = true },
            new SearchableField("contentChunk")
                { IsFilterable = false, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new("contentVector", SearchFieldDataType.Collection(SearchFieldDataType.Single))
            {
                IsSearchable = true,
                VectorSearchDimensions = 3072,
                VectorSearchProfileName = "vector-profile"
            },
            new SimpleField("embeddingModel", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("embeddingDimensions", SearchFieldDataType.Int32) { IsFilterable = true },
            new("pageNumbers", SearchFieldDataType.Collection(SearchFieldDataType.Int32))
            {
                IsFilterable = true,
                IsFacetable = true
            },
            new SearchableField("section")
                { IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SearchableField("heading")
                { IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SimpleField("semanticRole", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new("organizations", SearchFieldDataType.Collection(SearchFieldDataType.String))
            {
                IsSearchable = true,
                IsFilterable = true,
                IsFacetable = true,
                AnalyzerName = LexicalAnalyzerName.NlMicrosoft,
                NormalizerName = LexicalNormalizerName.Lowercase
            },
            new("locations", SearchFieldDataType.Collection(SearchFieldDataType.String))
            {
                IsSearchable = true,
                IsFilterable = true,
                IsFacetable = true,
                AnalyzerName = LexicalAnalyzerName.NlMicrosoft,
                NormalizerName = LexicalNormalizerName.Lowercase
            },
            new("persons", SearchFieldDataType.Collection(SearchFieldDataType.String))
            {
                IsSearchable = true,
                IsFilterable = true,
                IsFacetable = true,
                AnalyzerName = LexicalAnalyzerName.NlMicrosoft,
                NormalizerName = LexicalNormalizerName.Lowercase
            },
            new("dates", SearchFieldDataType.Collection(SearchFieldDataType.String))
            {
                IsSearchable = true,
                IsFilterable = true,
                IsFacetable = true
            },
            new SearchableField("evaluationTitle")
                { IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SimpleField("status", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("researchType", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("completionYear", SearchFieldDataType.Int32)
                { IsFilterable = true, IsFacetable = true, IsSortable = true },
            new SimpleField("departments", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("chapter", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("parsedDocumentUrl", SearchFieldDataType.String) { IsFilterable = true },
            new SimpleField("language", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },

            // Compact semantic elements as string collection for Azure DI structure
            new("semanticElements", SearchFieldDataType.Collection(SearchFieldDataType.String))
            {
                IsSearchable = true,
                IsFilterable = true,
                IsFacetable = true,
                AnalyzerName = LexicalAnalyzerName.NlMicrosoft
            },

            new SimpleField("enrichedAt", SearchFieldDataType.DateTimeOffset)
                { IsFilterable = true, IsSortable = true },
            new SimpleField("indexedAt", SearchFieldDataType.DateTimeOffset) { IsFilterable = true, IsSortable = true }
        };

        var index = new SearchIndex(indexName)
        {
            Fields = fields,
            VectorSearch = new VectorSearch
            {
                Profiles =
                {
                    new VectorSearchProfile("vector-profile", "hnsw-config")
                },
                Algorithms =
                {
                    new HnswAlgorithmConfiguration("hnsw-config")
                    {
                        Parameters = new HnswParameters
                        {
                            M = 4,
                            EfConstruction = 400,
                            EfSearch = 500,
                            Metric = VectorSearchAlgorithmMetric.Cosine
                        }
                    }
                }
            },
            SemanticSearch = new SemanticSearch
            {
                DefaultConfigurationName = "semantic-config",
                Configurations =
                {
                    new SemanticConfiguration("semantic-config", new SemanticPrioritizedFields
                    {
                        TitleField = new SemanticField("title"),
                        ContentFields =
                        {
                            new SemanticField("contentChunk"),
                            new SemanticField("heading"),
                            new SemanticField("section")
                        },
                        KeywordsFields =
                        {
                            // Entity fields get high priority in semantic search
                            // This ensures searches like "PVV" match both content and extracted entities
                            new SemanticField("organizations"),
                            new SemanticField("persons"),
                            new SemanticField("locations"),
                            new SemanticField("evaluationTitle")
                        }
                    })
                }
            }
        };

        return index;
    }
}