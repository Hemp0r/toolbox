# Gebaut wird immer auf der eigenen Architektur, nur das Ergebnis läuft auf der Zielarchitektur.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# "bilder" bringt je System rund 35 MB native Bibliothek mit, ins Image gehört nur die passende.
RUN dotnet publish src/Toolbox.Host -c Release -o /out/app \
 && dotnet publish src/Modules/Toolbox.Snippets -c Release -o /out/app/modules/snippets \
 && dotnet publish src/Modules/Toolbox.Bilder -c Release -a $TARGETARCH --no-self-contained -o /out/app/modules/bilder \
 && dotnet publish src/Modules/Toolbox.Dateien -c Release -o /out/app/modules/dateien

# Das Standard-Image (Ubuntu) statt Alpine, weil spätere Module native Bibliotheken mitbringen können.
FROM mcr.microsoft.com/dotnet/aspnet:11.0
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
# 8081 ist für KI-Agenten und nur offen, wenn Mcp__AllowedNetworks gesetzt ist.
EXPOSE 8080 8081
ENTRYPOINT ["/usr/local/bin/toolbox"]
