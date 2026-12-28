// Der Weg zum Backend: ein Bild nach dem anderen, geduldig, wenn der Platz zum Rechnen belegt ist, und mit verständlichen Fehlern.
import { api } from './_toolbox/v1/sdk.js';
import { megabytes } from './bild.js';
import { t } from './texte.js';

// Wer wartet, bekommt die Absage erst nach 30 Sekunden. Kommt sie so oft hintereinander sofort, liegt es nicht am Warten: Das Modul
// startet nicht, und "eine andere Aufgabe läuft gerade" stimmte nicht.
const AT_ONCE = 10_000;
const MAX_AT_ONCE = 6;

// Der Kern rechnet ohnehin nur eine Aufgabe auf einmal. Schickte die Seite mehrere, stünde sie sich selbst im Weg.
let last = Promise.resolve();
let open = 0;

/**
 * Schickt eine Datei und ergibt die Antwort. "onWait" meldet, dass gerade eine andere Aufgabe läuft, "onStart", dass diese dran ist. Nach
 * einem 503 mit "retryAfter" bleibt es beim Warten bis zur Antwort: Wann sie dran ist, erfährt die Seite nicht.
 */
export async function send(path, file, { signal, onWait, onStart }) {
    const before = last;
    let finish;
    const mine = new Promise(resolve => finish = resolve);
    last = before.then(() => mine);
    if (open++ > 0)
        onWait();
    try {
        await Promise.race([before, aborted(signal)]);
        onStart();
        // Verschoben oder gelöscht, sähe es sonst aus, als wäre die Toolbox nicht erreichbar.
        await file.slice(0, 1).arrayBuffer();
        return await sendUntilDone(path, file, signal, onWait);
    } finally {
        open--;
        finish();
    }
}

async function sendUntilDone(path, file, signal, onWait) {
    for (let atOnce = 0; ;) {
        const start = performance.now();
        try {
            return await api.post(path, file, { signal, headers: { 'Content-Type': 'application/octet-stream' } });
        } catch (error) {
            atOnce = performance.now() - start < AT_ONCE ? atOnce + 1 : 0;
            if (error.status !== 503 || !error.retryAfter || atOnce === MAX_AT_ONCE)
                throw error;
            onWait();
            await Promise.race([new Promise(resolve => setTimeout(resolve, error.retryAfter * 1000)), aborted(signal)]);
        }
    }
}

const aborted = signal => new Promise((_, reject) => {
    if (signal.aborted)
        reject(signal.reason);
    signal.addEventListener('abort', () => reject(signal.reason), { once: true });
});

/** Ob ein neuer Versuch helfen kann. So antworten auch nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet. */
export const canRetry = ({ status }) => [0, 502, 503, 504].includes(status) || status >= 520 && status <= 530;

export const signedOut = button => t('Your sign-in has expired. Sign in in a new tab, then click “{0}” here again.', button);

export const tooLarge = size => t('Too large: {0}, the limit is 30 MB per picture.', megabytes(size));

/** Was die Toolbox selbst sagt, sonst eine Erklärung zum Status. "button" ist der Knopf für den nächsten Versuch. */
export function explain(error, button) {
    const { status, detail } = error;
    // Kein Fehler der Toolbox, sondern einer des Browsers beim Lesen.
    if (status === undefined)
        return error.name === 'NotReadableError' || error.name === 'NotFoundError'
            ? t('The browser cannot read this file any more. Choose it again.') : t('That did not work.');
    if (status === 401)
        return signedOut(button);
    // Ohne eigenen Text der Toolbox nennt das SDK nur den Status. Dann kam die Antwort von einem Proxy davor.
    if (status !== 0 && !detail.endsWith(` ${status}.`))
        return detail;
    if (canRetry(error))
        return t('Toolbox cannot be reached right now. “{0}” tries again.', button);
    if (status === 403)
        return t('You do not have permission for this.');
    if (status === 413)
        return t('The reverse proxy does not let files this large through (client_max_body_size).');
    return t('Unexpected answer (status {0}).', status);
}
