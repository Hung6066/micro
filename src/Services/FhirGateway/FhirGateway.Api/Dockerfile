FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src

COPY ["src/Services/FhirGateway/FhirGateway.Api/*.csproj", "Services/FhirGateway/FhirGateway.Api/"]
COPY ["src/Services/FhirGateway/FhirGateway.Application/*.csproj", "Services/FhirGateway/FhirGateway.Application/"]
COPY ["src/Services/FhirGateway/FhirGateway.Domain/*.csproj", "Services/FhirGateway/FhirGateway.Domain/"]
COPY ["src/Shared/", "Shared/"]
RUN dotnet restore "Services/FhirGateway/FhirGateway.Api/FhirGateway.Api.csproj"

COPY ["src/Services/FhirGateway/FhirGateway.Api/", "Services/FhirGateway/FhirGateway.Api/"]
COPY ["src/Services/FhirGateway/FhirGateway.Application/", "Services/FhirGateway/FhirGateway.Application/"]
COPY ["src/Services/FhirGateway/FhirGateway.Domain/", "Services/FhirGateway/FhirGateway.Domain/"]
COPY ["src/Shared/", "Shared/"]
RUN dotnet publish "Services/FhirGateway/FhirGateway.Api/FhirGateway.Api.csproj" -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:34effe1dcde0312696c4d45bcb8782f8b3f8dbc7b05510e4c80b3d7ba23252b6 AS final
WORKDIR /app
EXPOSE 5040
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    DOTNET_gcServer=1
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "FhirGateway.Api.dll"]
