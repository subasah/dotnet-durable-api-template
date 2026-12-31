# Observed 2026-12-31: mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60
# Observed 2026-12-31: mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props nuget.config .editorconfig ./
COPY src/Directory.Build.props src/Directory.Build.props
COPY src/DurableApi.Domain/DurableApi.Domain.csproj src/DurableApi.Domain/
COPY src/DurableApi.Application/DurableApi.Application.csproj src/DurableApi.Application/
COPY src/DurableApi.Infrastructure/DurableApi.Infrastructure.csproj src/DurableApi.Infrastructure/
COPY src/DurableApi.Worker/DurableApi.Worker.csproj src/DurableApi.Worker/

RUN dotnet restore src/DurableApi.Worker/DurableApi.Worker.csproj

COPY src/DurableApi.Domain/ src/DurableApi.Domain/
COPY src/DurableApi.Application/ src/DurableApi.Application/
COPY src/DurableApi.Infrastructure/ src/DurableApi.Infrastructure/
COPY src/DurableApi.Worker/ src/DurableApi.Worker/

RUN dotnet publish src/DurableApi.Worker/DurableApi.Worker.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS runtime
WORKDIR /app
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8081
EXPOSE 8081
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "DurableApi.Worker.dll"]
