# RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
# SPDX-License-Identifier: AGPL-3.0-or-later
# See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).
#
# Container image for RestlessMoon. Published as ghcr.io/kazeeternal/restlessmoon.
#   docker run -d --name restlessmoon --restart unless-stopped \
#     -p 53:53/udp -p 53:53/tcp -p 42127:42127 -p 127.0.0.1:8443:8443 \
#     -v restlessmoon-data:/data \
#     ghcr.io/kazeeternal/restlessmoon --advertise-host <server IP the PS3s reach>
# See docs/deploy.md for details.

# Build once on the build machine's own architecture. The output is portable .NET, so it runs on every target.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG VERSION=0.0.0-dev
WORKDIR /src
COPY . .
RUN dotnet publish src/RestlessMoon.Server/RestlessMoon.Server.csproj -c Release -o /out \
        -p:Version=$VERSION -p:DebugType=none -p:UseAppHost=false -nologo \
 && rm -f /out/appsettings.Development.json /out/web.config \
 && mkdir -p /out/logs /data

FROM mcr.microsoft.com/dotnet/aspnet:8.0
ARG VERSION=0.0.0-dev
LABEL org.opencontainers.image.title="RestlessMoon" \
      org.opencontainers.image.description="Replacement Blaze server for Fuse (PS3) online co-op, with built-in DNS" \
      org.opencontainers.image.source="https://github.com/KazeEternal/RestlessMoon" \
      org.opencontainers.image.licenses="AGPL-3.0-or-later" \
      org.opencontainers.image.version="$VERSION"
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
WORKDIR /app
COPY --from=build --chown=$APP_UID /out /app
COPY --from=build --chown=$APP_UID /data /data
# Runs as the image's unprivileged "app" user. Docker's port mapping still lets it serve port 53.
USER $APP_UID
VOLUME /data
# 53 DNS, 42127 Blaze (TLS), 8443 admin site (HTTPS; keep it private), 8077 game HTTP endpoints
EXPOSE 53/udp 53/tcp 42127/tcp 8443/tcp 8077/tcp
ENTRYPOINT ["dotnet", "/app/RestlessMoon.Server.dll", "--data-dir", "/data"]
