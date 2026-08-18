# Multi-stage build for Blazor WebApp
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETPLATFORM
ARG BUILDPLATFORM
WORKDIR /src

# Copy solution and project files
COPY ["EvaluatiesConnector.sln", "./"]
COPY ["src/Presentation.AdminPortal/Presentation.AdminPortal.csproj", "src/Presentation.AdminPortal/"]
COPY ["src/Application.Ingestion/Application.Ingestion.csproj", "src/Application.Ingestion/"]
COPY ["src/Application.Query/Application.Query.csproj", "src/Application.Query/"]
COPY ["src/Application.Observability/Application.Observability.csproj", "src/Application.Observability/"]
COPY ["src/Infrastructure.Azure/Infrastructure.Azure.csproj", "src/Infrastructure.Azure/"]
COPY ["src/Infrastructure.Postgres/Infrastructure.Postgres.csproj", "src/Infrastructure.Postgres/"]
COPY ["src/Domain.Models/Domain.Models.csproj", "src/Domain.Models/"]

# Restore dependencies
RUN dotnet restore "src/Presentation.AdminPortal/Presentation.AdminPortal.csproj"

# Copy source code
COPY . .

# Build and publish
WORKDIR "/src/src/Presentation.AdminPortal"
RUN dotnet build "Presentation.AdminPortal.csproj" -c Release -o /app/build
RUN dotnet publish "Presentation.AdminPortal.csproj" -c Release -o /app/publish /p:UseAppHost=false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG TARGETPLATFORM
WORKDIR /app

# Install curl for health checks
RUN apt-get update && apt-get install -y curl && rm -rf /var/lib/apt/lists/*

# Copy published application
COPY --from=build /app/publish .

# Expose port
EXPOSE 8080

# Configure environment
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
ENV ASPNETCORE_ENVIRONMENT=Production

# Health check
HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --retries=3 \
    CMD curl -f http://localhost:8080/health || exit 1

# Start WebApp
ENTRYPOINT ["dotnet", "Presentation.AdminPortal.dll"]
