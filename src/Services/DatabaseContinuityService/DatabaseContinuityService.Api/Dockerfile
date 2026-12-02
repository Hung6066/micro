FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src
COPY . .
RUN dotnet restore "src/Services/DatabaseContinuityService/DatabaseContinuityService.Api/DatabaseContinuityService.Api.csproj"
RUN dotnet publish "src/Services/DatabaseContinuityService/DatabaseContinuityService.Api/DatabaseContinuityService.Api.csproj" -c Release -o /app/publish --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c AS final
WORKDIR /app
EXPOSE 8080
USER root
# The continuity executor is intentionally shipped with the service image so
# backup/PITR jobs cannot silently point at a missing host script. Production
# still runs it with least-privilege database credentials and isolated targets.
RUN apt-get update \
    && apt-get upgrade -y --no-install-recommends \
    && apt-get install -y --no-install-recommends bash curl jq postgresql-client \
    && rm -rf /var/lib/apt/lists/*
COPY scripts/database-continuity-executor.sh /opt/his-hope/bin/database-continuity-executor.sh
RUN sed -i 's/\r$//' /opt/his-hope/bin/database-continuity-executor.sh \
    && chmod 0555 /opt/his-hope/bin/database-continuity-executor.sh
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "DatabaseContinuityService.Api.dll"]
