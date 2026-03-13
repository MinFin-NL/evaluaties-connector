# EvaluatiesConnector

Applicatie voor het ontsluiten van rijksbeleidsevaluaties die beschikbaar zijn op evaluaties.rijksfinancien.nl via een MCP-interface en een beheerdersportal. In combinatie met SYSTEM_PROMPT.md en een taalmodel biedt dit een krachtige tool voor het doorzoeken van evaluaties op basis van zowel inhoud als metadata. Gebruikers kunnen complexe vragen stellen en relevante passages uit evaluaties terugkrijgen, inclusief bronvermelding. Data wordt regelmatig bijgewerkt via een geautomatiseerd importproces dat nieuwe evaluaties toevoegt of bestaande evaluaties bijwerkt in de zoekindex.

## Onderdelen

- **McpServer** – MCP API-endpoint voor integratie met AI-assistenten
- **AdminPortal** – Webinterface voor beheer, monitoring en documentimport
- **CLI** – Command-line tool voor beheer een development

## Lokaal draaien

Kopieer `.env.example` naar `.env` en vul de waarden in:

```bash
cp .env.example .env
```

Start de applicatie met Docker Compose:

```bash
docker compose up -d
```

- AdminPortal: http://localhost:8082
- MCP Server: http://localhost:8081

## Benodigde Azure services

| Service | Doel |
|---|---|
| Azure AI Search | Document- en evaluatiezoekindex |
| Azure OpenAI | Embeddings |
| Azure Document Intelligence | PDF-analyse |
| Azure Storage | Documentopslag en metadata |

Zie `.env.example` voor een overzicht van alle benodigde configuratiewaarden.