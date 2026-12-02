FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
ARG PROJECT
WORKDIR /src
COPY . .
RUN dotnet publish "src/Bff/${PROJECT}/${PROJECT}.csproj" -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c AS final
ARG PROJECT
WORKDIR /app
COPY --from=build /app/publish .
RUN printf '#!/bin/sh\nexec dotnet /app/%s.dll\n' "$PROJECT" > /entrypoint.sh && chmod 0555 /entrypoint.sh
USER app
ENTRYPOINT ["/entrypoint.sh"]
