# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY MiniBank.sln ./
COPY src/MiniBank.Api/MiniBank.Api.csproj src/MiniBank.Api/
RUN dotnet restore src/MiniBank.Api/MiniBank.Api.csproj

COPY src/MiniBank.Api/ src/MiniBank.Api/
# Commit the image is built from, served by GET /version (CI passes github.sha). Declared here,
# after restore, so a new commit only invalidates the publish layer.
ARG GIT_SHA=""
RUN dotnet publish src/MiniBank.Api/MiniBank.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false \
    "/p:SourceRevisionId=${GIT_SHA}"

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

RUN apt-get update \
    && apt-get upgrade -y --no-install-recommends \
    && rm -rf /var/lib/apt/lists/*

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

COPY --from=build /app/publish ./

USER app

ENTRYPOINT ["dotnet", "MiniBank.Api.dll"]
