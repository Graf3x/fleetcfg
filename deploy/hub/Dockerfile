FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Fleetcfg/SyncWire.cs src/Fleetcfg/
COPY src/Fleetcfg.Hub/ src/Fleetcfg.Hub/
RUN dotnet publish src/Fleetcfg.Hub -c Release -o /out --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0
LABEL org.opencontainers.image.source="https://github.com/Graf3x/fleetcfg"
COPY --from=build /out/ /app/
RUN mkdir -p /data && chown "$APP_UID" /data
USER $APP_UID
WORKDIR /
ENTRYPOINT ["dotnet", "/app/Fleetcfg.Hub.dll"]
