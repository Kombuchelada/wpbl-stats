FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/WpblStats.Web -c Release -o /out/web
RUN dotnet publish src/WpblStats.Capture -c Release -o /out/capture

# The web image is the whole serving stack: it hosts the ingest job in-process, so ingest
# is no longer a deployable of its own (ADR-0003).
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS web
# curl is here for one reason: the container healthcheck. A Docker healthcheck runs
# inside the container, and the aspnet runtime image ships no HTTP client at all — so
# without this, "is the site serving?" could only be asked from outside, which is the one
# place that cannot restart it.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/web .
ENTRYPOINT ["dotnet", "WpblStats.Web.dll"]

# Capture's own image, on the plain runtime — it serves nothing, and publishes no port.
# It is a separate image because it is the irreplaceable half of the pipeline: a web
# deploy must never restart the process holding a live game's websocket open (ADR-0003).
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS capture
WORKDIR /app
COPY --from=build /out/capture .
ENTRYPOINT ["dotnet", "WpblStats.Capture.dll"]
