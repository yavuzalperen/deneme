# Multi-target image build for Geçit MFT and its demo/test companions.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Gecit.Server -c Release -o /out/server \
 && dotnet publish src/Gecit.Migrate -c Release -o /out/migrate \
 && dotnet publish tools/Gecit.LegacyCloser -c Release -o /out/closer \
 && dotnet publish tools/Gecit.FakeSandbox -c Release -o /out/sandbox

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS server
WORKDIR /app
COPY --from=build /out/server ./
COPY --from=build /out/migrate /opt/gecit-migrate
COPY samples /opt/samples
ENV ASPNETCORE_URLS=http://0.0.0.0:8080 Gecit__DataRoot=/data
VOLUME /data
EXPOSE 8080 2222
ENTRYPOINT ["dotnet", "Gecit.Server.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS sandbox
WORKDIR /app
COPY --from=build /out/sandbox ./
ENV ASPNETCORE_URLS=http://0.0.0.0:5090
ENTRYPOINT ["dotnet", "Gecit.FakeSandbox.dll"]

# Legacy SFTP system (OpenSSH :2223) + partner SFTP (OpenSSH :2224) + the closure service (:5080), in one container
# because the closer manages the legacy OS accounts and processes.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS legacy
RUN apt-get update && apt-get install -y --no-install-recommends openssh-server procps passwd && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/closer ./
COPY docker/legacy-entrypoint.sh e2e/os-user.sh /usr/local/bin/
RUN chmod +x /usr/local/bin/*.sh
ENV ASPNETCORE_URLS=http://0.0.0.0:5080 Closer__StateFile=/data/closures.json
EXPOSE 2223 2224 5080
ENTRYPOINT ["/usr/local/bin/legacy-entrypoint.sh"]

# Web UI: Next.js + Ant Design (standalone output). GECIT_API_URL points at the gecit service.
FROM node:22-alpine AS web-build
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
ENV NEXT_TELEMETRY_DISABLED=1 GECIT_API_URL=http://gecit:8080
RUN npx next build

FROM node:22-alpine AS web
WORKDIR /app
ENV NODE_ENV=production NEXT_TELEMETRY_DISABLED=1 PORT=3000 HOSTNAME=0.0.0.0
COPY --from=web-build /web/.next/standalone ./
COPY --from=web-build /web/.next/static ./.next/static
EXPOSE 3000
CMD ["node", "server.js"]
