# Gebaut wird immer auf der eigenen Architektur, nur das Ergebnis läuft auf der Zielarchitektur.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/Toolbox.Host -c Release -o /out/app
# Alle Module unter src/Modules; die ID ist der Projektname ohne "Toolbox." in Kleinbuchstaben.
# Mit "-a", weil Bibliotheken in C sonst für jedes System mitkämen, bei "bilder" je rund 35 MB.
RUN for project in src/Modules/*/*.csproj; do \
      id=$(basename "$project" .csproj | sed 's/^Toolbox\.//' | tr '[:upper:]' '[:lower:]'); \
      dotnet publish "$project" -c Release -a $TARGETARCH --no-self-contained -o "/out/app/modules/$id" || exit 1; \
    done

# Das Standard-Image (Ubuntu) statt Alpine, weil spätere Module native Bibliotheken mitbringen können.
FROM mcr.microsoft.com/dotnet/aspnet:11.0
# Das Modul "dokumente" bearbeitet damit PDFs.
RUN apt-get update -q \
 && apt-get install -yq --no-install-recommends qpdf \
 && rm -rf /var/lib/apt/lists/* /var/cache/apt /var/log/apt /var/log/dpkg.log
WORKDIR /app
COPY --from=build /out/app ./
RUN printf '#!/bin/sh\nexec dotnet /app/Toolbox.Host.dll "$@"\n' > /usr/local/bin/toolbox \
 && chmod 755 /usr/local/bin/toolbox \
 && mkdir /data /modules \
 && chown app:app /data
# SQLite legt bei Datenbankänderungen Zwischendateien an, so groß wie die Daten. /tmp ist dafür zu klein.
ENV Modules__Paths__0=/app/modules \
    Modules__Paths__1=/modules \
    SQLITE_TMPDIR=/data
USER app
# 8081 ist für KI-Agenten und nur offen, wenn Mcp__AllowedNetworks gesetzt ist, 8082 für öffentliche Links und nur
# offen, wenn Share__Url gesetzt ist.
EXPOSE 8080 8081 8082
ENTRYPOINT ["/usr/local/bin/toolbox"]
