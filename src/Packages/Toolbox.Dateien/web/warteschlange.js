// Lädt Dateien nacheinander in Teilen hoch und macht nach einer Störung dort weiter, wo der Server steht. Ohne DOM.
import { api, busy, ToolboxError } from './_toolbox/v1/sdk.js';
import { t } from './texte.js';

// Passt durch die 32 MB in unserer nginx-Anleitung und durch die 100 MB bei Cloudflare.
const PART_BYTES = 20_000_000;
const MAX_RETRIES = 5;

/** Die Datei ist ein Ordner, wurde geändert oder ist weg. */
class Unreadable extends Error { }

/**
 * Was wartet, hochlädt oder gescheitert ist, steht in "items": { id, name, size, state, error, sent }, "state" ist "waiting", "uploading"
 * oder "failed". "changed" läuft nach jeder Änderung, "completed(item)", sobald eine Datei ganz oben und nicht mehr in "items" ist.
 */
export function createQueue({ changed, completed }) {
    const items = [];
    let nextId = 1;
    let current = null;
    let discarding = 0;
    let release = null;
    return { items, add, retry, remove };

    function add(files) {
        items.push(...files.map(file => ({
            id: nextId++, file, name: file.name, size: file.size, state: 'waiting', error: null, sent: 0,
            // So viele Bytes sind sicher auf dem Server. In "sent" zählt auch der Teil, der gerade unterwegs ist.
            received: 0,
            // Die Id auf dem Server, sobald die Datei dort angemeldet ist.
            fileId: null,
            stop: new AbortController(),
        })));
        run();
    }

    function retry(item) {
        Object.assign(item, { state: 'waiting', error: null });
        run();
    }

    /** Bricht den Upload ab und löscht, was davon schon auf dem Server ist. */
    function remove(item) {
        if (!items.includes(item))
            return;
        items.splice(items.indexOf(item), 1);
        item.stop.abort();
        // Den laufenden räumt "run" auf, sobald die letzte Anfrage beendet ist.
        if (item !== current)
            discard(item);
        update();
    }

    async function run() {
        update();
        if (current)
            return;
        for (let goOn = true; goOn;) {
            current = items.find(({ state }) => state === 'waiting') ?? null;
            if (!current)
                break;
            const item = current;
            item.state = 'uploading';
            update();
            goOn = await upload(item);
            if (item.stop.signal.aborted)
                discard(item);
            update();
        }
        current = null;
        update();
    }

    /** Auch Gescheitertes hält die Seite offen, sonst erführe nach einem Seitenwechsel niemand davon. */
    function update() {
        changed();
        const working = items.length > 0 || current !== null || discarding > 0;
        if (working) {
            release ??= busy();
        } else if (release) {
            const done = release;
            release = null;
            // Zuletzt: Ist die Seite nicht zu sehen, schließt sie damit.
            done();
        }
    }

    /** @returns false, wenn auch die nächste Datei nicht ginge. */
    async function upload(item) {
        const { signal } = item.stop;
        try {
            if (item.fileId === null) {
                // Ohne "signal": Sonst entstünde nach einem Abbruch eine Datei, von der hier niemand weiß.
                const { id } = await (await api.post('', { name: item.name, size: item.size })).json();
                Object.assign(item, { fileId: id, received: 0, sent: 0 });
            } else {
                await synchronize(item);
            }
            for (let failures = 0; item.received < item.size;) {
                signal.throwIfAborted();
                try {
                    await sendPart(item);
                    failures = 0;
                } catch (error) {
                    // 409: Der Teil ist schon da, nur die Antwort ging verloren, oder der Server schreibt noch daran.
                    // 404: Die Datei ist dort weg. Beides klärt die Nachfrage.
                    if (signal.aborted || !isTemporary(error) && error.status !== 404 && error.status !== 409)
                        throw error;
                    failures = await recover(item, error, failures);
                }
            }
        } catch (error) {
            return signal.aborted || fail(item, error);
        }
        // Während der letzten Antwort abgebrochen.
        if (!items.includes(item))
            return true;
        items.splice(items.indexOf(item), 1);
        completed(item);
        return true;
    }

    async function sendPart(item) {
        const { file, received, stop: { signal } } = item;
        const part = file.slice(received, received + PART_BYTES);
        try {
            // Sonst sähe es aus wie ein Fehler im Netz.
            await part.slice(0, 1).arrayBuffer();
        } catch {
            throw new Unreadable();
        }
        signal.throwIfAborted();
        try {
            await api.upload(`${item.fileId}/content?offset=${received}`, part, {
                method: 'PUT', headers: { 'Content-Type': 'application/octet-stream' }, signal,
                onProgress(sent) {
                    // Eine verspätete Meldung darf den Balken nicht zurücksetzen.
                    if (item.received !== received || received + sent <= item.sent)
                        return;
                    item.sent = Math.min(received + sent, item.size);
                    changed();
                },
            });
        } catch (error) {
            // Die Toolbox selbst nimmt größere Teile an, als hier entstehen.
            throw error.status === 413
                ? new ToolboxError({ status: 413, detail: t('The reverse proxy does not let parts of 20 MB through (client_max_body_size).') })
                : error;
        }
        item.received = item.sent = received + part.size;
        changed();
    }

    /** Wartet, bis der Server wieder sagt, wie weit er ist. */
    async function recover(item, error, failures) {
        while (true) {
            if (++failures > MAX_RETRIES)
                throw error;
            await pause(1000 * 2 ** (failures - 1), item.stop.signal);
            try {
                await synchronize(item);
                return failures;
            } catch (again) {
                if (!isTemporary(again))
                    throw again;
            }
        }
    }

    async function synchronize(item) {
        const { received } = await (await api.get(item.fileId, { signal: item.stop.signal })).json();
        item.received = item.sent = received;
        changed();
    }

    async function fail(item, error) {
        let text = explain(error);
        let goOn = true;
        if (error.status === 401) {
            text = t('Your sign-in has expired. Sign in in a new tab, then click “Retry” here. It continues where it stopped.');
            goOn = false;
        } else if (error.status === 409) {
            // So lehnt die Toolbox auch alles ab, sobald sich hier jemand anderes angemeldet hat. Dann ist für alle Schluss.
            goOn = await ask() !== 409;
        } else if (error.status === 404) {
            // Ist das Modul abgeschaltet, liegt dort noch alles. Sonst beginnt ein neuer Versuch von vorn.
            if (await ask() === 200)
                Object.assign(item, { fileId: null, received: 0, sent: 0 });
            else
                text = t('The module “Files” is not available. Once it is back, “Retry” continues.');
        }
        Object.assign(item, { state: 'failed', error: text });
        return goOn;
    }

    async function discard({ fileId }) {
        if (fileId === null)
            return;
        discarding++;
        try {
            await api.delete(fileId);
        } catch {
            // Dann räumt der Server nach 24 Stunden auf.
        }
        discarding--;
        update();
    }
}

/** Ob das Modul gerade antwortet, als Status. */
const ask = () => api.get('').then(({ status }) => status, ({ status }) => status);

// Keine Antwort, oder nginx und Cloudflare erreichen die Toolbox nicht.
const isTemporary = ({ status }) => [0, 408, 429, 502, 503, 504].includes(status) || status >= 520 && status <= 530;

function explain(error) {
    if (error instanceof Unreadable)
        return t('The file cannot be read. Is it a folder, or has it changed in the meantime?');
    if (!(error instanceof ToolboxError)) {
        // Ein Fehler dieser Seite.
        console.error(error);
        return t('That did not work.');
    }
    // Ohne eigenen Text der Toolbox nennt das SDK nur den Status, und der kommt dann vom Proxy davor.
    return isTemporary(error) && error.detail.endsWith(` ${error.status}.`) ? t('Toolbox cannot be reached right now.') : error.detail;
}

const pause = (duration, signal) => new Promise((done, stopped) => {
    const timer = setTimeout(done, duration);
    signal.addEventListener('abort', () => {
        clearTimeout(timer);
        stopped(signal.reason);
    }, { once: true });
});
