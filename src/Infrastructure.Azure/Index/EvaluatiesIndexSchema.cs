using Azure.Search.Documents.Indexes.Models;

namespace EvaluatiesConnector.Infrastructure.Azure.Index;

/// <summary>
///     Defines the Azure AI Search index schema for policy evaluation metadata with document-level information.
///     Optimized for Azure AI SDK agentic patterns.
/// </summary>
public static class EvaluatiesIndexSchema
{
    /// <summary>
    ///     Creates the schema for the evaluaties index with document-level metadata.
    /// </summary>
    public static SearchIndex Create(string indexName)
    {
        var fields = new List<SearchField>
        {
            // Core metadata fields from metadata.json
            new SimpleField("id", SearchFieldDataType.String) { IsKey = true, IsFilterable = true },
            new SearchableField("title") { IsFilterable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SearchableField("additionalInfo")
                { IsFilterable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SimpleField("sourceUrl", SearchFieldDataType.String) { IsFilterable = true },
            new SimpleField("contentHash", SearchFieldDataType.String) { IsFilterable = true },
            new SimpleField("status", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("researchType", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("completionYear", SearchFieldDataType.Int32)
                { IsFilterable = true, IsFacetable = true, IsSortable = true },
            // Make departments and chapter searchable for fuzzy matching
            new SearchableField("departments")
                { IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SearchableField("chapter")
                { IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.NlMicrosoft },
            new SimpleField("language", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
            new SimpleField("crawledAt", SearchFieldDataType.DateTimeOffset) { IsFilterable = true, IsSortable = true },
            new SimpleField("parsedAt", SearchFieldDataType.DateTimeOffset) { IsFilterable = true, IsSortable = true },
            new("artifacts", SearchFieldDataType.Collection(SearchFieldDataType.String))
            {
                IsFilterable = true,
                IsFacetable = true
            },
            new("parsedDocumentUrls", SearchFieldDataType.Collection(SearchFieldDataType.String))
            {
                IsFilterable = false
            },

            // Vector search for semantic search on title + aanvullendeInformatie
            new("contentVector", SearchFieldDataType.Collection(SearchFieldDataType.Single))
            {
                IsSearchable = true,
                VectorSearchDimensions = 3072,
                VectorSearchProfileName = "vector-profile"
            },
            new SimpleField("embeddingModel", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },

            // Processing timestamps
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
                            new SemanticField("additionalInfo")
                        },
                        KeywordsFields =
                        {
                            new SemanticField("departments"),
                            new SemanticField("researchType")
                        }
                    })
                }
            }
        };

        return index;
    }
}