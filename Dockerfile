FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/WpblStats.Web -c Release -o /out/web
RUN dotnet publish src/WpblStats.Ingest -c Release -o /out/ingest

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS web
WORKDIR /app
COPY --from=build /out/web .
ENTRYPOINT ["dotnet", "WpblStats.Web.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS ingest
WORKDIR /app
COPY --from=build /out/ingest .
ENTRYPOINT ["dotnet", "WpblStats.Ingest.dll"]
