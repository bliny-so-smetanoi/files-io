# syntax=docker/dockerfile:1.7
# FilesIO API image. Build for the EC2 host (Graviton):
#   docker buildx build --platform linux/arm64 -t <ecr>/files-io-api:<sha> --push FilesIoBackend
#
# The SDK stage runs on the build machine's native platform and produces a portable,
# framework-dependent publish (managed code + native SQLite for all RIDs), so no
# emulated compilation is needed; only the runtime stage is arm64.

ARG DOTNET_VERSION=10.0

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src

# Restore layer: only project files and lock files, so code changes reuse the package cache.
COPY Directory.Build.props Directory.Packages.props .editorconfig ./
COPY FilesIo/FilesIo.csproj FilesIo/packages.lock.json FilesIo/
COPY FilesIo.Application/FilesIo.Application.csproj FilesIo.Application/packages.lock.json FilesIo.Application/
COPY FilesIo.Infrastructure/FilesIo.Infrastructure.csproj FilesIo.Infrastructure/packages.lock.json FilesIo.Infrastructure/
RUN dotnet restore FilesIo/FilesIo.csproj --locked-mode

COPY FilesIo/ FilesIo/
COPY FilesIo.Application/ FilesIo.Application/
COPY FilesIo.Infrastructure/ FilesIo.Infrastructure/
RUN dotnet publish FilesIo/FilesIo.csproj -c Release --no-restore -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0 \
    ASPNETCORE_ENVIRONMENT=Production

COPY --from=build /app ./

# SQLite database location; mount a host directory owned by UID 1654 here.
VOLUME ["/data"]
EXPOSE 8080

# Non-root user (UID 1654) predefined in the official .NET images.
USER $APP_UID

# No HEALTHCHECK: the image has no curl/wget. The deploy script probes /health/ready from the host.
ENTRYPOINT ["dotnet", "FilesIo.dll"]
