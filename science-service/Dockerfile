# Two images from one file:
#   --target api    /api/v2 only, for the platform behind the gateway (docker-compose.yml); Node is never pulled
#   site (default)  the same service with the built web app in wwwroot (docker-compose.science.yml)

FROM node:22-alpine AS web
WORKDIR /app
COPY web-app/package*.json ./
RUN npm ci
COPY web-app/ .
# scripts/write-guide.mjs turns docs/kilavuz into src/data/guide.json during the build.
COPY docs/kilavuz/ /docs/kilavuz/
COPY science-service/Data/scientific-elements.json /science-service/Data/scientific-elements.json
COPY science-service/Data/scientific-compounds.json /science-service/Data/scientific-compounds.json
ARG VITE_PUBLIC_SITE_URL=http://127.0.0.1:5080
ENV VITE_PUBLIC_SITE_URL=$VITE_PUBLIC_SITE_URL
ENV VITE_API_BASE_URL=/api/v1
ENV VITE_ACCOUNTS_ENABLED=false
RUN npm run build && node scripts/finalize-static.mjs

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY science-service/Element.Science.csproj science-service/
RUN dotnet restore science-service/Element.Science.csproj
# The project links the published contract and serves it at /api/v2/openapi.json.
COPY web-app/public/openapi.json web-app/public/
COPY science-service/ science-service/
RUN dotnet publish science-service/Element.Science.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app/publish .
# Stateless: the snapshots are read at startup and nothing is written to disk.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Element.Science.dll"]

FROM api AS site
COPY --from=web /app/dist wwwroot/
