# syntax=docker/dockerfile:1

# ============================================================
# BUILD STAGE
# ============================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src

# --- Restore dependencies ---
COPY ["src/Infrastructure/AgentHarness/src/AgentHarness.TemporalWorker/*.csproj", "Infrastructure/AgentHarness/src/AgentHarness.TemporalWorker/"]
COPY ["src/Infrastructure/AgentHarness/src/AgentHarness.Infrastructure/*.csproj", "Infrastructure/AgentHarness/src/AgentHarness.Infrastructure/"]
COPY ["src/Infrastructure/AgentHarness/src/AgentHarness.Core/*.csproj", "Infrastructure/AgentHarness/src/AgentHarness.Core/"]
RUN --mount=type=cache,id=his-hope-agent-harness-temporal-nuget,target=/root/.nuget/packages \
    dotnet restore "Infrastructure/AgentHarness/src/AgentHarness.TemporalWorker/His.Hope.AgentHarness.TemporalWorker.csproj"

# --- Copy source and publish ---
COPY ["src/Infrastructure/AgentHarness/", "Infrastructure/AgentHarness/"]

RUN --mount=type=cache,id=his-hope-agent-harness-temporal-nuget,target=/root/.nuget/packages \
    dotnet restore "Infrastructure/AgentHarness/src/AgentHarness.TemporalWorker/His.Hope.AgentHarness.TemporalWorker.csproj" && \
    dotnet publish "Infrastructure/AgentHarness/src/AgentHarness.TemporalWorker/His.Hope.AgentHarness.TemporalWorker.csproj" \
    -c Release \
    -o /app/publish

# ============================================================
# RUNTIME STAGE
# ============================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c AS runtime
WORKDIR /app
EXPOSE 5270

ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

RUN apt-get update && apt-get install -y --no-install-recommends curl && \
    adduser --disabled-password --gecos '' appuser && \
    chown -R appuser:appuser /app
USER appuser

COPY --from=build /app/publish .

HEALTHCHECK --interval=30s --timeout=10s --start-period=15s --retries=3 \
    CMD ["curl", "-f", "-s", "-o", "/dev/null", "http://localhost:5270/health"]

ENTRYPOINT ["dotnet", "His.Hope.AgentHarness.TemporalWorker.dll"]
