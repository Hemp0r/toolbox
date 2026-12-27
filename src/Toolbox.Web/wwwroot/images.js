// Dateien und Ergebnisse der Seiten unter "Bilder". Sie bleiben hier im Browser: durch .NET müsste jedes Bild
// mehrfach durch den Arbeitsspeicher. "Konvertieren" und "Größe" teilen sich die Fächer, jede id gibt es nur einmal.
(() => {
    // Je id die gewählte Datei und, sobald fertig, das umgewandelte Bild.
    const files = new Map();
    const results = new Map();
    // Je id, womit sich die laufende Anfrage abbrechen lässt; beide Seiten können gleichzeitig arbeiten.
    const running = new Map();
    let nextId = 1;
    let detach = () => { };

    function attach(zone, input, button, page) {
        detach();
        detach = toolbox.pick(zone, input, button, list => {
            const added = list.map(file => {
                const id = nextId++;
                files.set(id, file);
                return { id, name: file.name, size: file.size };
            });
            page.invokeMethodAsync('AddAsync', added).catch(() => { });
        });
    }

    const isPng = bytes => [0x89, 0x50, 0x4E, 0x47].every((value, at) => bytes[at] === value);
    const isWebp = bytes => String.fromCharCode(...bytes.slice(0, 4), ...bytes.slice(8, 12)) === 'RIFFWEBP';
    const read = async (blob, from, length) => new Uint8Array(await blob.slice(from, from + length).arrayBuffer());

    // Was "Wie bisher" bedeutet: JPEG, PNG und WebP bleiben, alles andere wird JPEG.
    async function formatOf(file) {
        const start = await read(file, 0, 12);
        return isPng(start) ? 'png' : isWebp(start) ? 'webp' : 'jpeg';
    }

    // Breite und Höhe aus dem Kopf des Bildes. Das ganze zu öffnen, dauerte bei großen Fotos Sekunden.
    async function sizeOf(blob) {
        const start = await read(blob, 0, 30);
        const view = new DataView(start.buffer);
        if (isPng(start))
            return { width: view.getUint32(16), height: view.getUint32(20) };
        if (isWebp(start))
            switch (String.fromCharCode(...start.slice(12, 16))) {
                case 'VP8 ':
                    return { width: view.getUint16(26, true) & 0x3FFF, height: view.getUint16(28, true) & 0x3FFF };
                case 'VP8L': {
                    const bits = view.getUint32(21, true);
                    return { width: (bits & 0x3FFF) + 1, height: (bits >>> 14 & 0x3FFF) + 1 };
                }
                default:
                    return {
                        width: (view.getUint32(24, true) & 0xFFFFFF) + 1,
                        height: (view.getUint32(26, true) >>> 8) + 1,
                    };
            }
        // JPEG: von Abschnitt zu Abschnitt, bis einer die Größe nennt (SOF).
        for (let at = 2; at + 9 <= blob.size;) {
            const part = new DataView((await read(blob, at, 9)).buffer);
            const marker = part.getUint8(1);
            if (part.getUint8(0) !== 0xFF || marker === 0xDA)
                break;
            if (marker >= 0xC0 && marker <= 0xCF && ![0xC4, 0xC8, 0xCC].includes(marker))
                return { width: part.getUint16(7), height: part.getUint16(5) };
            at += 2 + part.getUint16(2);
        }
        return { width: 0, height: 0 };
    }

    // Schickt ein Bild und bekommt eines, oder was "expected" sonst nennt. Status 0: keine Antwort. Status -1:
    // abgebrochen.
    async function postImage(file, url, signal, expected = 'image/') {
        try {
            const response = await fetch(url, {
                method: 'POST',
                body: file,
                headers: { 'Accept-Language': toolbox.language, 'Content-Type': 'application/octet-stream' },
                // Eine Weiterleitung zum Login ist keine Antwort auf das Bild.
                redirect: 'manual',
                signal,
            });
            const type = response.headers.get('Content-Type') ?? '';
            if (response.ok && type.startsWith(expected))
                return { status: response.status, detail: null, blob: await response.blob() };
            const problem = type.startsWith('application/problem+json')
                ? await response.json().catch(() => null)
                : null;
            return { status: response.ok ? 500 : response.status, detail: problem?.detail ?? null, blob: null };
        } catch {
            return { status: signal.aborted ? -1 : 0, detail: null, blob: null };
        }
    }

    async function convert(id, url) {
        const abortion = new AbortController();
        running.set(id, abortion);
        results.delete(id);
        try {
            const file = files.get(id);
            if (url.includes('to=keep'))
                url = url.replace('to=keep', `to=${await formatOf(file)}`);
            const { status, detail, blob } = await postImage(file, url, abortion.signal);
            if (!blob)
                return { status, size: 0, detail };
            results.set(id, blob);
            return { status, size: blob.size, detail, format: await formatOf(blob), ...await sizeOf(blob) };
        } finally {
            running.delete(id);
        }
    }

    const abort = ids => ids.forEach(id => running.get(id)?.abort());

    function remove(id) {
        files.delete(id);
        results.delete(id);
    }

    const forgetResult = id => results.delete(id);

    function clear(ids) {
        abort(ids);
        ids.forEach(remove);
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
        formatOf,
        postImage,
        save,
        images: { attach, detach: () => detach(), convert, abort, remove, forgetResult, clear, download, zip },
    };
})();
