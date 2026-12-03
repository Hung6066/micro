FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src
# Project files only (the full ProjectReference closure), so restore stays
# cached until a csproj changes; sources are copied after restore.
COPY ["Services/ManufacturingService/ManufacturingService.Api/ManufacturingService.Api.csproj", "Services/ManufacturingService/ManufacturingService.Api/"]
COPY ["Services/ManufacturingService/ManufacturingService.Application/ManufacturingService.Application.csproj", "Services/ManufacturingService/ManufacturingService.Application/"]
COPY ["Services/ManufacturingService/ManufacturingService.Domain/ManufacturingService.Domain.csproj", "Services/ManufacturingService/ManufacturingService.Domain/"]
COPY ["Services/ManufacturingService/ManufacturingService.Infrastructure/ManufacturingService.Infrastructure.csproj", "Services/ManufacturingService/ManufacturingService.Infrastructure/"]
COPY ["Shared/AspNetCore/His.Hope.AspNetCore/His.Hope.AspNetCore.csproj", "Shared/AspNetCore/His.Hope.AspNetCore/"]
COPY ["Shared/Authorization/His.Hope.Authorization/His.Hope.Authorization.csproj", "Shared/Authorization/His.Hope.Authorization/"]
COPY ["Shared/Configuration/His.Hope.Configuration/His.Hope.Configuration.csproj", "Shared/Configuration/His.Hope.Configuration/"]
COPY ["Shared/Contracts/His.Hope.Contracts/His.Hope.Contracts.csproj", "Shared/Contracts/His.Hope.Contracts/"]
COPY ["Shared/EventBus/Src/His.Hope.EventBus/His.Hope.EventBus.csproj", "Shared/EventBus/Src/His.Hope.EventBus/"]
COPY ["Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/His.Hope.EventBusRabbitMQ.csproj", "Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/"]
COPY ["Shared/Infrastructure/His.Hope.Infrastructure/His.Hope.Infrastructure.csproj", "Shared/Infrastructure/His.Hope.Infrastructure/"]
COPY ["Shared/Messaging/His.Hope.Messaging.Abstractions/His.Hope.Messaging.Abstractions.csproj", "Shared/Messaging/His.Hope.Messaging.Abstractions/"]
COPY ["Shared/Messaging/His.Hope.Messaging.RabbitMq/His.Hope.Messaging.RabbitMq.csproj", "Shared/Messaging/His.Hope.Messaging.RabbitMq/"]
COPY ["Shared/Messaging/His.Hope.Messaging.Redis/His.Hope.Messaging.Redis.csproj", "Shared/Messaging/His.Hope.Messaging.Redis/"]
COPY ["Shared/Messaging/His.Hope.Messaging.Sql/His.Hope.Messaging.Sql.csproj", "Shared/Messaging/His.Hope.Messaging.Sql/"]
COPY ["Shared/Observability/His.Hope.Observability.OpenTelemetry/His.Hope.Observability.OpenTelemetry.csproj", "Shared/Observability/His.Hope.Observability.OpenTelemetry/"]
COPY ["Shared/Observability/His.Hope.Observability/His.Hope.Observability.csproj", "Shared/Observability/His.Hope.Observability/"]
COPY ["Shared/Persistence/His.Hope.Persistence/His.Hope.Persistence.csproj", "Shared/Persistence/His.Hope.Persistence/"]
COPY ["Shared/Resilience/His.Hope.Resilience/His.Hope.Resilience.csproj", "Shared/Resilience/His.Hope.Resilience/"]
COPY ["Shared/Secrets/His.Hope.Secrets/His.Hope.Secrets.csproj", "Shared/Secrets/His.Hope.Secrets/"]
COPY ["Shared/ServiceDefaults/His.Hope.ServiceDefaults/His.Hope.ServiceDefaults.csproj", "Shared/ServiceDefaults/His.Hope.ServiceDefaults/"]
COPY ["Shared/SharedKernel/Src/His.Hope.SharedKernel/His.Hope.SharedKernel.csproj", "Shared/SharedKernel/Src/His.Hope.SharedKernel/"]
COPY ["Shared/Validation/His.Hope.Validation/His.Hope.Validation.csproj", "Shared/Validation/His.Hope.Validation/"]
RUN dotnet restore "Services/ManufacturingService/ManufacturingService.Api/ManufacturingService.Api.csproj"
COPY . .
RUN dotnet publish "Services/ManufacturingService/ManufacturingService.Api/ManufacturingService.Api.csproj" -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c AS final
WORKDIR /app
# Pull OS security fixes published after the base image; build nodes allow only HTTPS egress.
RUN find /etc/apt/sources.list /etc/apt/sources.list.d -type f -exec sed -i 's|http://|https://|g' {} + && apt-get update && apt-get upgrade -y --no-install-recommends && rm -rf /var/lib/apt/lists/*
ENV ASPNETCORE_URLS=http://+:5050
EXPOSE 5050
COPY --from=build /app/publish .
# Recreate this small text manifest in the final layer. The self-hosted Docker
# builder can zero-fill the generated runtimeconfig file while streaming a
# compose build context, which makes the otherwise valid image fail before the
# application starts.
RUN printf '%s\n' '{"runtimeOptions":{"tfm":"net10.0","frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"},{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}]}}' > /app/ManufacturingService.Api.runtimeconfig.json
USER app
ENTRYPOINT ["dotnet", "ManufacturingService.Api.dll"]
