// Dateien und Ergebnisse der Seite "Bilder". Sie bleiben hier im Browser: durch .NET müsste jedes Bild
// mehrfach durch den Arbeitsspeicher.
(() => {
    // Je id die gewählte Datei und, sobald fertig, das umgewandelte Bild.
    const files = new Map();
    const results = new Map();
    let nextId = 1;
    let running = null;
    let detach = () => { };

    // Den Klick reicht das Skript selbst weiter: Safari öffnet die Auswahl nur direkt darin.
    function attach(zone, input, button, page) {
        detach();
        const listening = new AbortController();
        const on = (target, type, handler) => target.addEventListener(type, handler, { signal: listening.signal });
        const add = list => {
            const added = [...list].map(file => {
                const id = nextId++;
                files.set(id, file);
                return { id, name: file.name, size: file.size };
            });
            if (added.length)
                page.invokeMethodAsync('AddAsync', added).catch(() => { });
        };
        on(button, 'click', () => input.click());
        on(input, 'change', () => {
            add(input.files);
            // Sonst meldet der Browser dieselbe Datei beim nächsten Mal nicht mehr.
            input.value = '';
        });
        // Auf der ganzen Seite: neben das Feld gezogen, öffnete der Browser sonst das Bild und die Liste wäre weg.
        on(document, 'dragover', event => {
            if (!event.dataTransfer?.types.includes('Files'))
                return;
            event.preventDefault();
            zone.classList.toggle('darueber', zone.contains(event.target));
        });
        on(document, 'dragleave', event => {
            if (!event.relatedTarget)
                zone.classList.remove('darueber');
        });
        on(document, 'drop', event => {
            if (!event.dataTransfer?.types.includes('Files'))
                return;
            event.preventDefault();
            zone.classList.remove('darueber');
            if (zone.contains(event.target))
                add(event.dataTransfer.files);
        });
        detach = () => listening.abort();
    }

    // Status 0: keine Antwort. Status -1: abgebrochen.
    async function convert(id, url) {
        running = new AbortController();
        results.delete(id);
        try {
            const response = await fetch(url, {
                method: 'POST',
                body: files.get(id),
                headers: { 'Content-Type': 'application/octet-stream' },
                // Eine Weiterleitung zum Login ist keine Antwort auf das Bild.
                redirect: 'manual',
                signal: running.signal,
            });
            const type = response.headers.get('Content-Type') ?? '';
            if (response.ok && type.startsWith('image/')) {
                const blob = await response.blob();
                results.set(id, blob);
                return { status: response.status, size: blob.size, detail: null };
            }
            const problem = type.startsWith('application/problem+json')
                ? await response.json().catch(() => null)
                : null;
            return { status: response.ok ? 500 : response.status, size: 0, detail: problem?.detail ?? null };
        } catch {
            return { status: running.signal.aborted ? -1 : 0, size: 0, detail: null };
        }
    }

    const abort = () => running?.abort();

    function remove(id) {
        files.delete(id);
        results.delete(id);
    }

    const forgetResult = id => results.delete(id);

    function clear() {
        abort();
        files.clear();
        results.clear();
    }

    function save(blob, name) {
        const link = document.createElement('a');
        link.href = URL.createObjectURL(blob);
        link.download = name;
        link.click();
        // Safari liest die Adresse erst kurz nach dem Klick.
        setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
    }

    const download = (id, name) => save(results.get(id), name);

    const crcTable = Uint32Array.from({ length: 256 }, (_, value) => {
        for (let bit = 0; bit < 8; bit++)
            value = value & 1 ? 0xEDB88320 ^ (value >>> 1) : value >>> 1;
        return value;
    });

    async function crc32(blob) {
        let crc = 0xFFFFFFFF;
        const reader = blob.stream().getReader();
        for (let part = await reader.read(); !part.done; part = await reader.read())
            for (const byte of part.value)
                crc = crcTable[(crc ^ byte) & 0xFF] ^ (crc >>> 8);
        return (crc ^ 0xFFFFFFFF) >>> 0;
    }

    // Ein ZIP ohne Kompression, denn Bilder sind schon komprimiert. Ergibt false, wenn es über 4 GB groß würde:
    // so weit reicht das einfache Format.
    async function zip(entries, name) {
        const total = entries.reduce((sum, { id }) => sum + results.get(id).size, 0);
        if (total > 0xFFFFFFFF - 1_000_000)
            return false;

        const now = new Date();
        const time = now.getHours() << 11 | now.getMinutes() << 5 | now.getSeconds() >> 1;
        const date = now.getFullYear() - 1980 << 9 | now.getMonth() + 1 << 5 | now.getDate();
        const parts = [];
        const directory = [];
        let offset = 0;
        let directorySize = 0;
        for (const entry of entries) {
            const blob = results.get(entry.id);
            const fileName = new TextEncoder().encode(entry.name);
            // Diese 26 Byte stehen vor dem Bild und noch einmal im Verzeichnis: Version 2.0, Name in UTF-8,
            // unkomprimiert, Zeit, Prüfsumme, zweimal die Größe, Länge des Namens.
            const common = new DataView(new ArrayBuffer(26));
            [[0, 20], [2, 0x0800], [4, 0], [6, time], [8, date], [22, fileName.length], [24, 0]]
                .forEach(([at, value]) => common.setUint16(at, value, true));
            [[10, await crc32(blob)], [14, blob.size], [18, blob.size]]
                .forEach(([at, value]) => common.setUint32(at, value, true));

            parts.push(Uint8Array.of(0x50, 0x4B, 3, 4), common, fileName, blob);
            // Danach im Verzeichnis: Kommentar, Datenträger und Eigenschaften leer, dann die Stelle im ZIP.
            const position = new DataView(new ArrayBuffer(14));
            position.setUint32(10, offset, true);
            directory.push(Uint8Array.of(0x50, 0x4B, 1, 2, 20, 0), common, position, fileName);
            offset += 30 + fileName.length + blob.size;
            directorySize += 46 + fileName.length;
        }
        const end = new DataView(new ArrayBuffer(22));
        end.setUint32(0, 0x06054B50, true);
        end.setUint16(8, entries.length, true);
        end.setUint16(10, entries.length, true);
        end.setUint32(12, directorySize, true);
        end.setUint32(16, offset, true);
        save(new Blob([...parts, ...directory, end], { type: 'application/zip' }), name);
        return true;
    }

    window.toolbox = {
        ...window.toolbox,
        images: { attach, detach: () => detach(), convert, abort, remove, forgetResult, clear, download, zip },
    };
})();
