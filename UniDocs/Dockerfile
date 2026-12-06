FROM mcr.microsoft.com/dotnet/aspnet:8.0-bookworm-slim AS base
WORKDIR /app
EXPOSE 8080
ENV DocumentStorage__Root=/var/lib/unidocs/documents
ENV DataProtection__KeysPath=/var/lib/unidocs/keys
RUN apt-get update \
    && apt-get install -y --no-install-recommends poppler-utils tesseract-ocr tesseract-ocr-eng tesseract-ocr-vie \
    && pdftoppm -v \
    && tesseract --list-langs | grep -Fx eng \
    && tesseract --list-langs | grep -Fx vie \
    && rm -rf /var/lib/apt/lists/* \
    && install -d -m 0750 -o "$APP_UID" /var/lib/unidocs/documents \
    && install -d -m 0700 -o "$APP_UID" /var/lib/unidocs/keys
USER $APP_UID

FROM mcr.microsoft.com/dotnet/sdk:8.0-bookworm-slim AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY UniDocs/UniDocs.csproj UniDocs/
RUN dotnet restore UniDocs/UniDocs.csproj
COPY UniDocs/ UniDocs/
RUN dotnet publish UniDocs/UniDocs.csproj -c "$BUILD_CONFIGURATION" --no-restore -o /app/publish -p:UseAppHost=false

FROM base AS final
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "UniDocs.dll"]
