// Was die Seite über eine Bilddatei wissen muss, ohne sie ganz zu öffnen. Ohne DOM.
import { language } from './_toolbox/v1/sdk.js';

export const MAX_BYTES = 30_000_000;

// Endungen und Typen: Manche Browser kennen nur das eine, manche nur das andere.
export const ACCEPT = ['heic', 'heif', 'jpg', 'jpeg', 'jfif', 'png', 'webp', 'avif', 'tif', 'tiff', 'gif', 'bmp'].map(end => `.${end}`)
    .concat(['heic', 'heif', 'jpeg', 'png', 'webp', 'avif', 'tiff', 'gif', 'bmp'].map(type => `image/${type}`)).join();

const isPng = bytes => [0x89, 0x50, 0x4E, 0x47].every((value, at) => bytes[at] === value);
const isWebp = bytes => String.fromCharCode(...bytes.slice(0, 4), ...bytes.slice(8, 12)) === 'RIFFWEBP';
const read = async (blob, from, length) => new Uint8Array(await blob.slice(from, from + length).arrayBuffer());

/** Was "As before" bedeutet: JPEG, PNG und WebP bleiben, alles andere wird JPEG. Scheitert, wenn sich die Datei nicht lesen lässt. */
export async function formatOf(blob) {
    const start = await read(blob, 0, 12);
    return isPng(start) ? 'png' : isWebp(start) ? 'webp' : 'jpeg';
}

/** Breite und Höhe aus dem Kopf von PNG, WebP oder JPEG, 0 wenn das nicht geht. Das ganze Bild zu öffnen, dauerte bei großen Sekunden. */
export async function sizeOf(blob) {
    const start = await read(blob, 0, 30);
    if (start.length < 30)
        return { width: 0, height: 0 };
    const view = new DataView(start.buffer);
    if (isPng(start))
        return { width: view.getUint32(16), height: view.getUint32(20) };
    if (isWebp(start))
        return sizeOfWebp(String.fromCharCode(...start.slice(12, 16)), view);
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

function sizeOfWebp(kind, view) {
    if (kind === 'VP8 ')
        return { width: view.getUint16(26, true) & 0x3FFF, height: view.getUint16(28, true) & 0x3FFF };
    if (kind === 'VP8L') {
        const bits = view.getUint32(21, true);
        return { width: (bits & 0x3FFF) + 1, height: (bits >>> 14 & 0x3FFF) + 1 };
    }
    return { width: (view.getUint32(24, true) & 0xFFFFFF) + 1, height: (view.getUint32(26, true) >>> 8) + 1 };
}

const ONE_DIGIT = new Intl.NumberFormat(language, { minimumFractionDigits: 1, maximumFractionDigits: 1, useGrouping: false });

/** Immer in MB, damit sich vorher und nachher vergleichen lassen. */
export const megabytes = bytes => `${ONE_DIGIT.format(Math.max(bytes, 50_000) / 1_000_000)} MB`;

/** Der alte Name mit der Endung, die zum neuen Format passt. "suffix" kommt davor. */
export function nameFor(name, format, suffix = '') {
    const end = `${suffix}.${format === 'jpeg' ? 'jpg' : format}`;
    const dot = name.lastIndexOf('.');
    // Die Toolbox speichert höchstens 200 Zeichen und keine Steuerzeichen.
    const base = (dot < 0 ? name : name.slice(0, dot)).replace(/[\u0000-\u001F\u007F-\u009F]/g, ' ');
    return Array.from(base.slice(0, 200 - end.length)).filter(part => !/^[\uD800-\uDFFF]$/.test(part)).join('') + end;
}
