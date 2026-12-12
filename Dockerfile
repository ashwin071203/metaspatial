# Single-container image for hosts that run one service (Render's free plan): the API also serves the built web app
# from wwwroot, with the same security headers as the nginx image. Build context: repository root.
#   docker build -t metaspatial-render .   (Render builds this file by default)
FROM node:24-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Metaspatial.Domain/Metaspatial.Domain.csproj src/Metaspatial.Domain/
COPY src/Metaspatial.Contracts/Metaspatial.Contracts.csproj src/Metaspatial.Contracts/
COPY src/Metaspatial.Application/Metaspatial.Application.csproj src/Metaspatial.Application/
COPY src/Metaspatial.Infrastructure/Metaspatial.Infrastructure.csproj src/Metaspatial.Infrastructure/
COPY src/Metaspatial.Api/Metaspatial.Api.csproj src/Metaspatial.Api/
RUN dotnet restore src/Metaspatial.Api/Metaspatial.Api.csproj
COPY src/ src/
RUN dotnet publish src/Metaspatial.Api/Metaspatial.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=api /app .
COPY --from=web /web/dist ./wwwroot
# Render sends traffic to $PORT (default 10000); 8080 is used when PORT is not set.
# Workstation GC keeps memory low on small instances. Key storage is on the container's own disk: sessions end on redeploy.
ENV DataProtection__KeysPath=/var/metaspatial/keys \
    Database__MigrateOnStartup=true \
    ReverseProxy__Enabled=true \
    DOTNET_gcServer=0 \
    DOTNET_GCConserveMemory=5
USER root
RUN mkdir -p /var/metaspatial/keys && chown -R app:app /var/metaspatial
USER app
EXPOSE 8080
ENTRYPOINT ["sh", "-c", "ASPNETCORE_URLS=http://+:${PORT:-8080} exec dotnet Metaspatial.Api.dll"]
