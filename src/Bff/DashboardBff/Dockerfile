FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src
COPY . .
RUN dotnet restore "src/Bff/DashboardBff/DashboardBff.csproj"
RUN dotnet publish "src/Bff/DashboardBff/DashboardBff.csproj" -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:34effe1dcde0312696c4d45bcb8782f8b3f8dbc7b05510e4c80b3d7ba23252b6 AS final
WORKDIR /app
EXPOSE 5600
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "DashboardBff.dll"]
