FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
# BFF JWT validation: uses JWKS from Identity Service (2026-07-23) 
WORKDIR /src
COPY ["src/Bff/SystemDashboard.Bff/SystemDashboard.Bff.csproj", "src/Bff/SystemDashboard.Bff/"]
COPY ["src/Shared/Infrastructure/His.Hope.Infrastructure/His.Hope.Infrastructure.csproj", "src/Shared/Infrastructure/His.Hope.Infrastructure/"]
COPY ["src/Bff/His.Hope.Bff.Core/His.Hope.Bff.Core.csproj", "src/Bff/His.Hope.Bff.Core/"]
COPY ["src/Shared/EventBus/Src/His.Hope.EventBus/His.Hope.EventBus.csproj", "src/Shared/EventBus/Src/His.Hope.EventBus/"]
COPY ["src/Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/His.Hope.EventBusRabbitMQ.csproj", "src/Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/"]
COPY ["src/Shared/EventBus/Src/His.Hope.IntegrationEvents/His.Hope.IntegrationEvents.csproj", "src/Shared/EventBus/Src/His.Hope.IntegrationEvents/"]
COPY ["src/Shared/SharedKernel/Src/His.Hope.SharedKernel/His.Hope.SharedKernel.csproj", "src/Shared/SharedKernel/Src/His.Hope.SharedKernel/"]
RUN dotnet restore "src/Bff/SystemDashboard.Bff/SystemDashboard.Bff.csproj"
COPY . .
WORKDIR "/src/src/Bff/SystemDashboard.Bff"
RUN dotnet publish "SystemDashboard.Bff.csproj" -c Release -o /app/publish 

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:34effe1dcde0312696c4d45bcb8782f8b3f8dbc7b05510e4c80b3d7ba23252b6 AS final
WORKDIR /app
EXPOSE 5700
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "SystemDashboard.Bff.dll"]
