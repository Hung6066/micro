# syntax=docker/dockerfile:1

# ============================================================
# BUILD STAGE
# ============================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src

# --- Restore dependencies (layer cached) ---
COPY ["src/Services/RemediationOperator/*.csproj", "Services/RemediationOperator/"]
RUN --mount=type=cache,id=his-hope-remediation-operator-nuget,target=/root/.nuget/packages \
    dotnet restore "Services/RemediationOperator/RemediationOperator.csproj"

# --- Copy source and publish ---
COPY ["src/Services/RemediationOperator/", "Services/RemediationOperator/"]

RUN --mount=type=cache,id=his-hope-remediation-operator-nuget,target=/root/.nuget/packages \
    dotnet publish "Services/RemediationOperator/RemediationOperator.csproj" \
    -c Release \
    -o /app/publish

# ============================================================
# CURL STAGE (for healthchecks)
# ============================================================
FROM curlimages/curl:8.12.1 AS curl

# ============================================================
# RUNTIME STAGE (distroless chiseled)
# ============================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c AS runtime
WORKDIR /app
EXPOSE 8080
EXPOSE 9090

# Runtime environment defaults
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    DOTNET_gcServer=1

COPY --from=build /app/publish .
COPY --from=curl /usr/bin/curl /usr/bin/curl

# Create app user and log directory
RUN apt-get update && apt-get upgrade -y --no-install-recommends && apt-get install -y --no-install-recommends curl && \
    adduser --disabled-password --gecos '' appuser && \
    mkdir -p /var/log/remediation-operator && \
    chown -R appuser:appuser /app /var/log/remediation-operator
USER appuser

HEALTHCHECK --interval=30s --timeout=10s --start-period=30s --retries=3 \
    CMD ["curl", "-f", "-s", "-o", "/dev/null", "http://localhost:8080/health"]

ENTRYPOINT ["dotnet", "RemediationOperator.dll"]
