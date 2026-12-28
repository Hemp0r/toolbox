// Ein ZIP ohne Kompression, denn Bilder sind schon komprimiert. Ohne DOM.

const TABLE = Uint32Array.from({ length: 256 }, (_, value) => {
    for (let bit = 0; bit < 8; bit++)
        value = value & 1 ? 0xEDB88320 ^ (value >>> 1) : value >>> 1;
    return value;
});

async function crc32(blob) {
    let crc = 0xFFFFFFFF;
    const reader = blob.stream().getReader();
    for (let part = await reader.read(); !part.done; part = await reader.read())
        for (const byte of part.value)
            crc = TABLE[(crc ^ byte) & 0xFF] ^ (crc >>> 8);
    return (crc ^ 0xFFFFFFFF) >>> 0;
}

/** Windows und macOS unterscheiden Groß- und Kleinschreibung nicht, gleiche Namen überschrieben sich beim Auspacken. */
export function distinct(names) {
    const used = new Set();
    return names.map(name => {
        const dot = name.lastIndexOf('.');
        let free = name;
        for (let number = 2; used.has(free.toLowerCase()); number++)
            free = `${name.slice(0, dot)} (${number})${name.slice(dot)}`;
        used.add(free.toLowerCase());
        return free;
    });
}

/** entries = [{ name, blob }]. Ergibt null, wenn es über 4 GB groß würde: So weit reicht das einfache Format. */
export async function zip(entries) {
    if (entries.reduce((sum, { blob }) => sum + blob.size, 0) > 0xFFFFFFFF - 1_000_000)
        return null;

    const now = new Date();
    const time = now.getHours() << 11 | now.getMinutes() << 5 | now.getSeconds() >> 1;
    const date = now.getFullYear() - 1980 << 9 | now.getMonth() + 1 << 5 | now.getDate();
    const parts = [];
    const directory = [];
    let offset = 0;
    let directorySize = 0;
    for (const { name, blob } of entries) {
        const fileName = new TextEncoder().encode(name);
        // Diese 26 Byte stehen vor dem Bild und noch einmal im Verzeichnis: Version 2.0, Name in UTF-8, unkomprimiert, Zeit, Prüfsumme,
        // zweimal die Größe, Länge des Namens.
        const common = new DataView(new ArrayBuffer(26));
        for (const [at, value] of [[0, 20], [2, 0x0800], [4, 0], [6, time], [8, date], [22, fileName.length], [24, 0]])
            common.setUint16(at, value, true);
        for (const [at, value] of [[10, await crc32(blob)], [14, blob.size], [18, blob.size]])
            common.setUint32(at, value, true);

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
    return new Blob([...parts, ...directory, end], { type: 'application/zip' });
}
