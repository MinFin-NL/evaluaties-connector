# BeleidsEvaluaties MCP Server

A unified Model Context Protocol (MCP) server that provides semantic search capabilities for Dutch policy evaluation
documents (IBOs - Interdepartementaal Beleidsonderzoek).

## Features

- **Dual Mode Operation**: Runs as stdio MCP server (default) OR HTTP REST API (with `--http` flag)
- **Azure AI Search Integration**: Uses Azure AI Search with semantic ranking for semantic search
- **MCP Protocol Support**: Compatible with MCP clients like Claude Desktop and Open WebUI
- **REST API**: Simple HTTP endpoints for non-MCP clients like AnythingLLM
- **Swagger UI**: Interactive API documentation at `/swagger`

## Prerequisites

- .NET 8.0 SDK
- Azure AI Search instance with semantic ranking enabled
- Azure OpenAI for embeddings

## Configuration

Create `appsettings.json` with your Azure credentials:

```json
{
  "AzureSearch": {
    "Endpoint": "https://your-search-service.search.windows.net",
    "DocumentsIndexName": "beleidsevaluaties-documents",
    "EvaluatiesIndexName": "beleidsevaluaties-evaluaties"
  }
}
```

Set environment variables for authentication:

```bash
export AZURE_SEARCH_KEY="your-search-key"
# OR use Azure AD authentication
export AZURE_TENANT_ID="your-tenant-id"
export AZURE_CLIENT_ID="your-client-id"
export AZURE_CLIENT_SECRET="your-client-secret"
```

## Usage

### stdio Mode (Default - for MCP clients)

Run as a stdio MCP server for use with Open WebUI, Claude Desktop, or other MCP clients:

```bash
dotnet run
```

The server will read JSON-RPC requests from stdin and write responses to stdout.

**Example MCP request:**

```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "tools/list"
}
```

### HTTP Mode (for REST API clients)

Run as an HTTP REST API server for use with AnythingLLM or direct HTTP access:

```bash
dotnet run -- --http
```

By default, the server listens on `http://localhost:5000`. You can customize the port:

```bash
ASPNETCORE_URLS="http://localhost:5123" dotnet run -- --http
```

## HTTP API Endpoints

When running in HTTP mode:

### Health Checks

- **GET /health** - Basic health check
  ```bash
  curl http://localhost:5000/health
  ```

- **GET /health/ready** - Readiness probe
  ```bash
  curl http://localhost:5000/health/ready
  ```

### MCP Protocol Endpoints

- **GET /mcp/tools/list** - List available MCP tools
  ```bash
  curl http://localhost:5000/mcp/tools/list
  ```

- **POST /mcp/tools/call** - Execute MCP tool (MCP JSON-RPC format)
  ```bash
  curl -X POST http://localhost:5000/mcp/tools/call \
    -H "Content-Type: application/json" \
    -d '{
      "name": "search_policy_documents",
      "arguments": {
        "query": "What is the impact of AI on the labor market?"
      }
    }'
  ```

### REST Endpoints

- **POST /mcp/search** - Simple search endpoint (non-MCP format)
  ```bash
  curl -X POST http://localhost:5000/mcp/search \
    -H "Content-Type: application/json" \
    -d '{
      "query": "What is the impact of AI on the labor market?",
      "top": 5
    }'
  ```

### Swagger UI

Access interactive API documentation:

```
http://localhost:5000/swagger
```

## Response Format

### Search Results

```json
{
  "success": true,
  "results": [
    {
      "title": "IBO Arbeidsmarkt en Opleidingen Zorg",
      "contentChunk": "Text containing relevant information...",
      "pageNumbers": [15, 16],
      "score": 2.891234,
      "metadata": {
        "documentTitle": "IBO Arbeidsmarkt en Opleidingen Zorg",
        "publicationYear": "2024"
      }
    }
  ],
  "totalResults": 8,
  "query": "What is the impact of AI on the labor market?"
}
```

## Deployment

### Docker

Build and run with Docker:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .

# For stdio mode (default)
CMD ["dotnet", "EvaluatiesConnector.MCP.dll"]

# For HTTP mode
# CMD ["dotnet", "EvaluatiesConnector.MCP.dll", "--http"]
```

### Azure Container Apps

Deploy as a container app with flexible mode switching:

```bash
# stdio mode
az containerapp create \
  --name beleidsevaluaties-mcp-stdio \
  --command "dotnet" "EvaluatiesConnector.MCP.dll"

# HTTP mode
az containerapp create \
  --name beleidsevaluaties-mcp-http \
  --command "dotnet" "EvaluatiesConnector.MCP.dll" "--http" \
  --ingress external \
  --target-port 8080
```

## Integration Examples

### Open WebUI (stdio mode)

Add to your Open WebUI MCP configuration:

```json
{
  "mcpServers": {
    "beleidsevaluaties": {
      "command": "dotnet",
      "args": ["run", "--project", "/path/to/EvaluatiesConnector.MCP"],
      "env": {
        "AZURE_SEARCH_KEY": "your-key"
      }
    }
  }
}
```

### AnythingLLM (HTTP mode)

1. Start the server in HTTP mode:
   ```bash
   dotnet run -- --http
   ```

2. Configure AnythingLLM to use the REST endpoints:
    - Endpoint: `http://localhost:5000/mcp/search`
    - Method: POST
    - Headers: `Content-Type: application/json`

### Claude Desktop (stdio mode)

Add to `~/Library/Application Support/Claude/claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "beleidsevaluaties": {
      "command": "dotnet",
      "args": ["run", "--project", "/path/to/EvaluatiesConnector.MCP"]
    }
  }
}
```

## Architecture

```
EvaluatiesConnector.MCP/
├── Program.cs              # Entry point with mode detection
├── Tools/                  # MCP tool implementations
│   ├── DiscoverEvaluaties/ # Metadata search tool
│   └── SearchDocuments/    # Content search tool
├── Controllers/
│   ├── McpController.cs    # HTTP MCP protocol endpoints
│   └── HealthController.cs # Health check endpoints
└── appsettings.json        # Configuration
```

## Development

Build the project:

```bash
dotnet build
```

Run tests:

```bash
dotnet test
```

## Troubleshooting

### stdio mode not responding

Make sure you're sending proper JSON-RPC requests:

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | dotnet run
```

### HTTP mode returns 404

Ensure you're using the `--http` flag:

```bash
dotnet run -- --http  # Note the double dash
```

### Azure authentication fails

Verify your environment variables and Azure credentials:

```bash
echo $AZURE_SEARCH_KEY
# OR for Azure AD
echo $AZURE_TENANT_ID
```

## License

MIT
