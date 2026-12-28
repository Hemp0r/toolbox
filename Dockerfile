# Gebaut wird immer auf der eigenen Architektur, nur das Ergebnis läuft auf der Zielarchitektur.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/Toolbox.Host -c Release -o /out/app
# Module im Kern gibt es zurzeit keine. Läge eins unter src/Modules, käme es hier dazu; die ID ist der Projektname ohne "Toolbox." in Kleinbuchstaben.
# Mit "-a", weil Bibliotheken in C sonst für jedes System mitkämen, etwa bei Bildbibliotheken je rund 35 MB.
# Der Ordner entsteht auch, wenn es dort nichts gibt.
RUN mkdir -p /out/app/modules && for project in src/Modules/*/*.csproj; do \
      [ -e "$project" ] || continue; \
      id=$(basename "$project" .csproj | sed 's/^Toolbox\.//' | tr '[:upper:]' '[:lower:]'); \
      dotnet publish "$project" -c Release -a $TARGETARCH --no-self-contained -o "/out/app/modules/$id" || exit 1; \
    done
# Alle Module unter src/Packages, gepackt. Die installiert der Kern selbst, siehe FirstInstall.cs.
RUN for project in src/Packages/*/*.csproj; do \
      dotnet publish "$project" -c Release -a $TARGETARCH --no-self-contained -p:ModulePackageDir=/out/packages || exit 1; \
    done

# Schottet Module ab, bevor sie starten. Läuft auf der Zielarchitektur, damit kein Cross-Compiler nötig ist.
FROM alpine:3.23 AS starter
RUN apk add --no-cache gcc musl-dev
COPY src/Toolbox.Starter/starter.c /
RUN gcc -static -Os -Wall -Wextra -Werror -o /module-starter /starter.c

# Das Standard-Image (Ubuntu) statt Alpine, weil spätere Module native Bibliotheken mitbringen können.
FROM mcr.microsoft.com/dotnet/aspnet:11.0
# Das Modul "dokumente" bearbeitet damit PDFs.
RUN apt-get update -q \
 && apt-get install -yq --no-install-recommends qpdf \
 && rm -rf /var/lib/apt/lists/* /var/cache/apt /var/log/apt /var/log/dpkg.log
WORKDIR /app
COPY --from=build /out/app ./
COPY --from=build /out/packages /app/packages
COPY --from=starter /module-starter /usr/local/bin/module-starter
RUN printf '#!/bin/sh\nexec dotnet /app/Toolbox.Host.dll "$@"\n' > /usr/local/bin/toolbox \
 && chmod 755 /usr/local/bin/toolbox \
 && mkdir -p /data /modules \
 && chown app:app /data
# SQLite legt bei Datenbankänderungen Zwischendateien an, so groß wie die Daten. /tmp ist dafür zu klein.
ENV Modules__Paths__0=/app/modules \
    Modules__Paths__1=/modules \
    Modules__Packages=/app/packages \
    Modules__Starter=/usr/local/bin/module-starter \
    SQLITE_TMPDIR=/data
USER app
# 8081 ist für KI-Agenten und nur offen, wenn Mcp__AllowedNetworks gesetzt ist, 8082 für öffentliche Links und nur
# offen, wenn Share__Url gesetzt ist.
EXPOSE 8080 8081 8082
ENTRYPOINT ["/usr/local/bin/toolbox"]
