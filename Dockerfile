# TASK-FEDCUT-001, TEST-MCP-234. One Linux image contains QBrain and the accepted Dolt release.
FROM dolthub/dolt-sql-server@sha256:6a2834e5fefc48faaa67d9a5c2708d1476336a5741189da55ae1c3436cf1edc0 AS dolt
FROM mcr.microsoft.com/dotnet/sdk:10.0.201-noble AS build
WORKDIR /src
COPY Directory.Build.props Directory.Build.targets Directory.Packages.props NuGet.config global.json ./
COPY src/ src/
COPY templates/ templates/
RUN ["dotnet", "publish", "src/QBrainAi.Support.Mcp/QBrainAi.Support.Mcp.csproj", "-c", "Release", "-o", "/publish"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble
WORKDIR /app
RUN ["apt-get", "update"]
RUN ["apt-get", "install", "-y", "--no-install-recommends", "curl", "procps", "libatomic1"]
RUN ["rm", "-rf", "/var/lib/apt/lists"]
COPY --from=dolt /usr/local/bin/dolt /usr/local/bin/dolt
COPY --from=build /usr/share/powershell /usr/share/powershell
RUN ["chmod", "-R", "a+rX", "/usr/share/powershell"]
COPY --from=build /publish/ /app/
COPY infra/qbrain-container/*.ps1 /app/container/

RUN ["install", "-d", "-m", "0750", "-o", "app", "-g", "app", "/data", "/workspace"]
USER $APP_UID
ENV PORT=7147 \
    ASPNETCORE_ENVIRONMENT=Production \
    Mcp__Port=7147 \
    Mcp__DataSource=mcp.db \
    Mcp__DataDirectory=/data \
    Mcp__RepoRoot=/workspace \
    Mcp__TodoFilePath=docs/Project/TODO.yaml \
    Mcp__SessionsPath=docs/sessions \
    VectorIndex__IndexPath=/data/vector.idx \
    Embedding__AutoDownload=true \
    Mcp__Parseable__FallbackLogPath=/data/logs/mcp-.log \
    HOME=/data \
    DOLT_ROOT_PATH=/data/dolt-home

EXPOSE 7147
HEALTHCHECK --interval=30s --timeout=6s --start-period=120s --retries=3 \
    CMD ["/usr/share/powershell/pwsh", "-NoProfile", "-NonInteractive", "-File", "/app/container/Start-QBrainContainer.ps1", "-HealthCheck"]
ENTRYPOINT ["/usr/share/powershell/pwsh", "-NoProfile", "-NonInteractive", "-File", "/app/container/Start-QBrainContainer.ps1"]
