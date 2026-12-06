# AcidBoy Online server image. Build from the repository root:
#   docker build -f src/server/Dockerfile -t acidboy-server .
#
# The build stage runs on the build machine's own platform and cross-publishes for the target
# (dotnet publish -a), so the Tailwind CLI for the admin styles always runs natively and one
# machine builds both the amd64 and arm64 images without emulation.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
ARG VERSION=0.0.0-dev
WORKDIR /src

# Restore first, so the package layer is reused while only the code changes.
COPY Directory.Build.props ./
COPY src/server/AcidBoy.Online.Contracts/AcidBoy.Online.Contracts.csproj src/server/AcidBoy.Online.Contracts/
COPY src/server/AcidBoy.ServiceDefaults/AcidBoy.ServiceDefaults.csproj src/server/AcidBoy.ServiceDefaults/
COPY src/server/AcidBoy.Server/AcidBoy.Server.csproj src/server/AcidBoy.Server/
RUN dotnet restore src/server/AcidBoy.Server -a $TARGETARCH

COPY src/server/AcidBoy.Online.Contracts/ src/server/AcidBoy.Online.Contracts/
COPY src/server/AcidBoy.ServiceDefaults/ src/server/AcidBoy.ServiceDefaults/
COPY src/server/AcidBoy.Server/ src/server/AcidBoy.Server/
RUN dotnet publish src/server/AcidBoy.Server -c Release -a $TARGETARCH --no-restore --no-self-contained \
        -p:Version=$VERSION -o /app \
    && mkdir -p /data/keys

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
# 1654 is the image's non-root "app" user ($APP_UID). Copying the folder in, instead of creating it
# with RUN, keeps this stage free of commands, so cross-building it needs no emulator.
COPY --from=build --chown=1654:1654 /data /data
USER 1654

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DataProtection__KeysPath=/data/keys
EXPOSE 8080
VOLUME /data
ENTRYPOINT ["dotnet", "AcidBoy.Server.dll"]
