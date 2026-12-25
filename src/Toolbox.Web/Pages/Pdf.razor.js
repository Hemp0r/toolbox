// Dateien und Ergebnis der Seite "PDF". Sie bleiben hier im Browser: durch .NET müsste jedes PDF mehrfach durch den
// Arbeitsspeicher.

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
    const own = running = new AbortController();
    const ended = status => ({ status: own.signal.aborted ? -1 : status, size: 0, detail: null });
    result = null;
    const parts = ids.map(id => files.get(id));
    try {
        // Ein Ordner oder eine inzwischen geänderte Datei sähe sonst aus wie ein Fehler im Netz.
        for (const part of parts)
            await part.slice(0, 1).arrayBuffer();
    } catch {
        return ended(-3);
    }

    let response;
    try {
        response = await fetch(url, {
            method: 'POST',
            body: new Blob(parts),
            headers: { 'Content-Type': 'application/octet-stream' },
            // Eine Weiterleitung zum Login ist keine Antwort auf das PDF.
            redirect: 'manual',
            signal: own.signal,
        });
    } catch {
        return ended(0);
    }
    const type = response.headers.get('Content-Type') ?? '';
    if (response.ok && (type.startsWith('application/pdf') || type.startsWith('application/zip'))) {
        try {
            const blob = await response.blob();
            if (own.signal.aborted)
                return ended(-1);
            result = blob;
            return { status: 200, size: blob.size, detail: null };
        } catch {
            return ended(-2);
        }
    }
    const problem = type.startsWith('application/problem+json') ? await response.json().catch(() => null) : null;
    return { status: response.ok ? 500 : response.status, size: 0, detail: problem?.detail ?? null };
}

export function download(name) {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(result);
    link.download = name;
    link.click();
    // Safari liest die Adresse erst kurz nach dem Klick.
    setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
}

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
