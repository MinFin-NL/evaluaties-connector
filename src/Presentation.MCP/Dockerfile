# Multi-stage build for MCP Server
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETPLATFORM
ARG BUILDPLATFORM
WORKDIR /src

# Copy solution and project files
COPY ["EvaluatiesConnector.sln", "./"]
COPY ["src/Presentation.MCP/Presentation.MCP.csproj", "src/Presentation.MCP/"]
COPY ["src/Application.Query/Application.Query.csproj", "src/Application.Query/"]
COPY ["src/Infrastructure.Azure/Infrastructure.Azure.csproj", "src/Infrastructure.Azure/"]
COPY ["src/Infrastructure.Postgres/Infrastructure.Postgres.csproj", "src/Infrastructure.Postgres/"]
COPY ["src/Domain.Models/Domain.Models.csproj", "src/Domain.Models/"]

# Restore dependencies
RUN dotnet restore "src/Presentation.MCP/Presentation.MCP.csproj"

# Copy source code
COPY . .

# Build and publish
WORKDIR "/src/src/Presentation.MCP"
RUN dotnet build "Presentation.MCP.csproj" -c Release -o /app/build
RUN dotnet publish "Presentation.MCP.csproj" -c Release -o /app/publish /p:UseAppHost=false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG TARGETPLATFORM
WORKDIR /app

# Install curl for health checks
RUN apt-get update && apt-get install -y curl && rm -rf /var/lib/apt/lists/*

# Create non-root user
RUN groupadd -r appuser && useradd -r -g appuser appuser

# Copy published application
COPY --from=build /app/publish .

# Change ownership to non-root user
RUN chown -R appuser:appuser /app

# Switch to non-root user
USER appuser

# Expose port
EXPOSE 8080

# Configure environment - MCP server can use 0.0.0.0 (routing bug doesn't matter for MCP-only endpoints)
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
ENV ASPNETCORE_ENVIRONMENT=Production

# Health check
HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --retries=3 \
    CMD curl -f http://localhost:8080/health || exit 1

# Start MCP Server
ENTRYPOINT ["dotnet", "Presentation.MCP.dll"]
