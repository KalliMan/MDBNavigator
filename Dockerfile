# syntax=docker/dockerfile:1

# The whole app in one image: the API serves the built UI, so the browser talks to one origin.
# Build from the repository root:  docker build -t mdbnavigator:local .

# 1. The UI. It and the published API are the same files for every processor, so both are built on the builder's own
# (BUILDPLATFORM), not under emulation, which .NET doesn't support.
FROM --platform=$BUILDPLATFORM node:22-alpine AS ui
WORKDIR /ui
COPY mdb-navigator-ui/package.json mdb-navigator-ui/package-lock.json ./
RUN npm ci
COPY mdb-navigator-ui/ ./
# Bundling Monaco needs more memory than Node's default heap.
ENV NODE_OPTIONS=--max-old-space-size=4096
RUN npm run build

# 2. The API, with the UI in wwwroot
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# The NuGet cache is kept between builds; it is not part of any layer.
# INCLUDE_ORACLE=false builds without Oracle support, so without its driver, which is not open source (compose.demo.yaml).
ARG INCLUDE_ORACLE=true
RUN --mount=type=cache,target=/root/.nuget/packages     dotnet publish src/MDBNavigator.API/MDBNavigator.API.csproj -c Release -o /app/publish /p:UseAppHost=false /p:IncludeOracle=$INCLUDE_ORACLE
COPY --from=ui /ui/dist/ /app/publish/wwwroot/

# 3. What runs
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish/ ./
# Whoever passes the image on passes these on with it.
COPY LICENSE THIRD-PARTY-NOTICES.txt ./
# The app's SQLite database (ConnectionStrings:AppDb, data/mdbnavigator.db). Owned by the user the app runs as,
# so a new volume mounted here is writable.
RUN mkdir /app/data && chown $APP_UID /app/data
VOLUME /app/data
# Certificates of private authorities (a company's own, Amazon RDS) that database servers' certificates come from: mount
# a folder with .crt or .pem files here. Trusted next to the system's public authorities, for all of the app's outgoing TLS.
RUN mkdir /app/ca-certificates
ENV SSL_CERT_DIR=/etc/ssl/certs:/app/ca-certificates
# Not root. Plain HTTP on 8080: TLS belongs to the proxy in front.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "MDBNavigator.API.dll"]
