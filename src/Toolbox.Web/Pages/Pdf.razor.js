// Dateien und Ergebnis der Seite "PDF". Sie bleiben hier im Browser: durch .NET müsste jedes PDF mehrfach durch den
// Arbeitsspeicher.

import { save, send } from '../send.js';

// Je id die gewählte Datei.
const files = new Map();
let nextId = 1;
let result = null;
let running = null;
let stopPicking = () => { };
let stopDragging = () => { };

export function attach(root, zone, input, button, page) {
    stopPicking = toolbox.pick(zone, input, button, list => {
        const added = list.map(file => {
            const id = nextId++;
            files.set(id, file);
            return { id, name: file.name, size: file.size };
        });
        page.invokeMethodAsync('AddAsync', added).catch(() => { });
    });
    stopDragging = watchDragging(root, page);
}

// Die Seite wird verlassen: nichts davon bleibt.
export function detach() {
    stopPicking();
    stopDragging();
    abort();
    files.clear();
    result = null;
}

export const remove = id => { files.delete(id); };
export const forget = () => { result = null; };
export const abort = () => { running?.abort(); };

// Schickt die Dateien hintereinander in einem Body. Was der Status bedeutet, steht bei PdfResult.
export async function run(ids, url) {
    running = new AbortController();
    result = null;
    const { status, detail, blob } = await send(
        url, ids.map(id => files.get(id)), running.signal, ['application/pdf', 'application/zip']);
    result = blob;
    return { status, size: blob?.size ?? 0, detail };
}

export const download = name => save(result, name);

// Zeilen der Liste mit der Maus verschieben. Die Reihenfolge selbst ändert .NET.
function watchDragging(root, page) {
    const listening = new AbortController();
    const on = (type, handler) => root.addEventListener(type, handler, { signal: listening.signal });
    let dragged = null;
    let marked = null;

    const mark = (row, name) => {
        marked?.classList.remove('davor', 'danach');
        marked = row;
        row?.classList.add(name);
    };
    const rowAt = event => event.target.closest?.('[data-id]');
    const isAfter = (event, row) => {
        const box = row.getBoundingClientRect();
        return event.clientY > box.top + box.height / 2;
    };

    on('dragstart', event => {
        dragged = rowAt(event);
        if (!dragged)
            return;
        event.dataTransfer.effectAllowed = 'move';
        // Firefox zieht nichts, solange keine Daten dabei sind.
        event.dataTransfer.setData('text/plain', '');
        dragged.classList.add('gezogen');
    });
    on('dragover', event => {
        const row = dragged && rowAt(event);
        if (!row)
            return;
        event.preventDefault();
        mark(row === dragged ? null : row, isAfter(event, row) ? 'danach' : 'davor');
    });
    on('drop', event => {
        const row = dragged && rowAt(event);
        if (!row)
            return;
        event.preventDefault();
        page.invokeMethodAsync('DropAsync', Number(dragged.dataset.id), Number(row.dataset.id), isAfter(event, row))
            .catch(() => { });
    });
    on('dragend', () => {
        mark(null);
        dragged?.classList.remove('gezogen');
        dragged = null;
    });
    return () => listening.abort();
}
