FROM node:22-bookworm-slim AS node
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules/ /usr/local/lib/node_modules/
RUN ln -s /usr/local/lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm
WORKDIR /source
COPY . .
RUN dotnet restore src/FigVam.Server/FigVam.Server.csproj --locked-mode
ARG FIGVAM_GIT_COMMIT
ARG FIGVAM_BUILD_TIMESTAMP
RUN dotnet publish src/FigVam.Server/FigVam.Server.csproj -c Release --no-restore -o /app/publish \
    -p:SourceRevisionId="$FIGVAM_GIT_COMMIT" -p:FigVamBuildTimestamp="$FIGVAM_BUILD_TIMESTAMP"

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS dotnet-runtime
FROM mcr.microsoft.com/playwright/dotnet:v1.65.1-noble AS runtime
COPY --from=dotnet-runtime /usr/share/dotnet/ /usr/share/dotnet/
WORKDIR /app
COPY --from=build /app/publish/ ./
RUN chmod 0755 /app/.playwright/node/linux-*/node \
    && mkdir /app/data && chown pwuser:pwuser /app/data
USER pwuser
ENTRYPOINT ["dotnet", "FigVam.Server.dll"]