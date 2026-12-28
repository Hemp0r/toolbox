// Schickt Dateien an das Modul. Gerechnet wird über alle Module nur eine Aufgabe zugleich: Ist gerade eine andere dran, wartet die Seite
// und versucht es von selbst weiter.
import { api, busy } from './_toolbox/v1/sdk.js';
import { progress } from './kit/kit.js';
import { t } from './texte.js';

// Wer wartet, bekommt die Absage erst nach 30 Sekunden. Kommt sie so oft hintereinander sofort, liegt es nicht am Warten: Das Modul
// startet nicht, und "eine andere Aufgabe läuft gerade" stimmte nicht.
const AT_ONCE = 10_000;
const MAX_AT_ONCE = 6;

// Auch PDF und Metadaten schicken nicht zugleich.
let last = Promise.resolve();
let open = 0;

/** Warum es nicht ging. status: 0 keine Antwort, -2 das Ergebnis kam nicht ganz an, -3 Datei nicht lesbar. detail: Text des Moduls. */
export class Failure extends Error {
    constructor(status, detail = null) {
        super(detail ?? `Status ${status}`);
        Object.assign(this, { status, detail });
    }
}

/**
 * Schickt die Dateien hintereinander in einem Body, sobald die Seite damit an der Reihe ist.
 * @param type So beginnt der Content-Type des Ergebnisses.
 * @param onWait Wird aufgerufen, sobald feststeht, dass eine andere Aufgabe läuft.
 * @param onTurn Wird aufgerufen, wenn die andere Aufgabe dieser Seite fertig ist.
 */
export async function run(path, files, { type, signal, onWait, onTurn }) {
    const before = last;
    let leave;
    last = Promise.all([before, new Promise(done => leave = done)]);
    try {
        if (open++ > 0) {
            onWait();
            await orAbort(before, signal);
            onTurn();
        }
        return await send(path, files, { type, signal, onWait });
    } finally {
        open--;
        leave();
    }
}

async function send(path, files, { type, signal, onWait }) {
    for (let atOnce = 0; ;) {
        try {
            // Eine inzwischen geänderte oder gelöschte Datei sähe sonst aus wie ein Fehler im Netz.
            for (const file of files)
                await file.slice(0, 1).arrayBuffer();
        } catch {
            signal.throwIfAborted();
            throw new Failure(-3);
        }
        const start = performance.now();
        let sent = false;
        try {
            const response = await api.upload(path, new Blob(files), {
                headers: { 'Content-Type': 'application/octet-stream' }, signal, onProgress: (done, total) => sent = done === total,
            });
            // Eine Anmeldeseite des Proxys ist kein PDF.
            if (!response.headers.get('Content-Type')?.startsWith(type))
                throw new Failure(500);
            return await response.blob();
        } catch (error) {
            signal.throwIfAborted();
            if (error instanceof Failure)
                throw error;
            atOnce = performance.now() - start < AT_ONCE ? atOnce + 1 : 0;
            if (error.status !== 503 || !error.retryAfter || atOnce === MAX_AT_ONCE)
                throw failure(error, sent);
            onWait();
            await orAbort(new Promise(done => setTimeout(done, error.retryAfter * 1000)), signal);
        }
    }
}

function failure({ status = 0, detail }, sent) {
    if (status === 0)
        return new Failure(sent ? -2 : 0);
    // Hat die Antwort keinen Text, etwa die eines Proxys, setzt die Toolbox einen ein, der nur den Status nennt.
    return new Failure(status, /^(The module answers with|Das Modul antwortet mit) \d+\.$/.test(detail) ? null : detail);
}

function orAbort(promise, signal) {
    signal.throwIfAborted();
    return new Promise((done, stop) => {
        signal.addEventListener('abort', () => stop(signal.reason), { once: true });
        promise.then(done, stop);
    });
}

/** Was der Nutzer liest, wenn die Antwort keinen eigenen Text hat. */
export function explain({ status, detail }, { incomplete, unreadable, unreachable }) {
    if (detail)
        return detail;
    switch (status) {
        case -2: return incomplete;
        case -3: return unreadable;
        case 413: return t('The reverse proxy does not let files this large through (client_max_body_size).');
        // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
        case 0: case 502: case 503: case 504: return unreachable;
        default: return status >= 520 && status <= 530 ? unreachable : t('Unexpected answer (status {0}).', status);
    }
}

/**
 * Hält die Seite offen, auch wenn der Nutzer woanders ist. Das Ende gilt erst, wenn die Seite wieder zu sehen ist: Sonst wäre sie mit dem
 * Ergebnis oder dem Fehler schon weg. Unsichtbar zeichnet der Browser sie nicht.
 */
export function keepOpen() {
    const done = busy();
    return () => { requestAnimationFrame(done); };
}

/** Zeigt in "place", dass eine andere Aufgabe läuft. "label" sagt, was wartet. */
export function waitingIn(place, label) {
    let bar = null;
    return {
        show() {
            bar ??= progress(label);
            place.replaceChildren(bar.element);
            bar.wait();
        },
        hide() {
            bar = null;
            place.replaceChildren();
        },
    };
}

/** Lange Namen und Steuerzeichen nimmt die Toolbox beim Speichern nicht an. Die Endung bleibt. */
export function fileName(stem, ending) {
    const plain = [...stem.replace(/[\p{Cc}\u2028\u2029]/gu, ' ')];
    while (plain.join('').length + ending.length > 200)
        plain.pop();
    return plain.join('') + ending;
}
