# syntax=docker/dockerfile:1
# Shared production build for all His.Hope domain BFFs.
# Keeping one build path prevents a shared-foundation fix from being compiled
# into only one BFF image.
ARG PROJECT=PatientBff

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
ARG PROJECT
WORKDIR /src
COPY . .
RUN dotnet restore "src/Bff/${PROJECT}/${PROJECT}.csproj"
RUN dotnet publish "src/Bff/${PROJECT}/${PROJECT}.csproj" -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c AS runtime
ARG PROJECT
ENV APP_PROJECT=${PROJECT}
WORKDIR /app
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["/bin/sh", "-c", "exec dotnet ${APP_PROJECT}.dll"]
