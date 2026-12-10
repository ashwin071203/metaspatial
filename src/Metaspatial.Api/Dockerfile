# Build context: repository root.  docker build -f src/Metaspatial.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    DataProtection__KeysPath=/var/metaspatial/keys
USER root
RUN mkdir -p /var/metaspatial/keys && chown -R app:app /var/metaspatial
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Metaspatial.Api.dll"]
