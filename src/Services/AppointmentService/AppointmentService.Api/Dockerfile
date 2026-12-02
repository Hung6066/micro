# ============================================================
# BUILD STAGE
# ============================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src

# --- Restore dependencies (layer cached) ---
# Copy ONLY .csproj files first for layer caching
COPY ["src/Services/AppointmentService/AppointmentService.Api/*.csproj", "Services/AppointmentService/AppointmentService.Api/"]
COPY ["src/Services/AppointmentService/AppointmentService.Application/*.csproj", "Services/AppointmentService/AppointmentService.Application/"]
COPY ["src/Services/AppointmentService/AppointmentService.Domain/*.csproj", "Services/AppointmentService/AppointmentService.Domain/"]
COPY ["src/Services/AppointmentService/AppointmentService.Infrastructure/*.csproj", "Services/AppointmentService/AppointmentService.Infrastructure/"]
COPY ["src/Shared/SharedKernel/Src/His.Hope.SharedKernel/*.csproj", "Shared/SharedKernel/Src/His.Hope.SharedKernel/"]
COPY ["src/Shared/Infrastructure/His.Hope.Infrastructure/*.csproj", "Shared/Infrastructure/His.Hope.Infrastructure/"]
COPY ["src/Shared/EventBus/Src/His.Hope.EventBus/*.csproj", "Shared/EventBus/Src/His.Hope.EventBus/"]
COPY ["src/Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/*.csproj", "Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/"]
COPY ["src/Shared/EventBus/Src/His.Hope.IntegrationEvents/*.csproj", "Shared/EventBus/Src/His.Hope.IntegrationEvents/"]
COPY ["src/Shared/", "Shared/"]
RUN dotnet restore "Services/AppointmentService/AppointmentService.Api/AppointmentService.Api.csproj"

# --- Copy source and publish ---
COPY ["src/Services/AppointmentService/AppointmentService.Api/", "Services/AppointmentService/AppointmentService.Api/"]
COPY ["src/Services/AppointmentService/AppointmentService.Application/", "Services/AppointmentService/AppointmentService.Application/"]
COPY ["src/Services/AppointmentService/AppointmentService.Domain/", "Services/AppointmentService/AppointmentService.Domain/"]
COPY ["src/Services/AppointmentService/AppointmentService.Infrastructure/", "Services/AppointmentService/AppointmentService.Infrastructure/"]
COPY ["src/Shared/SharedKernel/Src/His.Hope.SharedKernel/", "Shared/SharedKernel/Src/His.Hope.SharedKernel/"]
COPY ["src/Shared/Infrastructure/His.Hope.Infrastructure/", "Shared/Infrastructure/His.Hope.Infrastructure/"]
COPY ["src/Shared/EventBus/Src/His.Hope.EventBus/", "Shared/EventBus/Src/His.Hope.EventBus/"]
COPY ["src/Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/", "Shared/EventBus/Src/His.Hope.EventBusRabbitMQ/"]
COPY ["src/Shared/EventBus/Src/His.Hope.IntegrationEvents/", "Shared/EventBus/Src/His.Hope.IntegrationEvents/"]
COPY ["src/Shared/Protos/", "Shared/Protos/"]

RUN dotnet publish "Services/AppointmentService/AppointmentService.Api/AppointmentService.Api.csproj" \
    -c Release \
    -o /app/publish
    

# ============================================================
# RUNTIME STAGE (distroless chiseled)
# ============================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:34effe1dcde0312696c4d45bcb8782f8b3f8dbc7b05510e4c80b3d7ba23252b6 AS final
WORKDIR /app
EXPOSE 8080

# Runtime environment defaults
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    DOTNET_gcServer=1 \
    DOTNET_GCHeapHardLimit=0x40000000 \
    DOTNET_ThreadPool_UnfairSemaphoreSpinCount=0

COPY --from=build /app/publish .
USER app

# K8s probes handle health checks — no Docker HEALTHCHECK needed

ENTRYPOINT ["dotnet", "AppointmentService.Api.dll"]

