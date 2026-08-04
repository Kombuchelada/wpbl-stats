FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/WpblStats.Web -c Release -o /out/web

# The web image is the whole serving stack: it hosts the ingest job in-process, so ingest
# is no longer a deployable of its own (ADR-0003).
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS web
WORKDIR /app
COPY --from=build /out/web .
ENTRYPOINT ["dotnet", "WpblStats.Web.dll"]
