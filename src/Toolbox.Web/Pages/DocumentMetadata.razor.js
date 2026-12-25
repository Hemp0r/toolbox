// Datei und Ergebnis der Seite "Metadaten". Sie bleiben hier im Browser, .NET kennt nur Name und Größe.

import { save, send } from '../send.js';

let file = null;
let result = null;
let running = null;
let stopPicking = () => { };

export function attach(zone, input, button, page) {
    stopPicking = toolbox.pick(zone, input, button, list => {
        if (list.length === 1) {
            // Was noch läuft, gehört zum alten Dokument.
            running?.abort();
            file = list[0];
            result = null;
        }
        page.invokeMethodAsync('OpenAsync', list[0].name, list[0].size, list.length).catch(() => { });
    });
}

// Die Seite wird verlassen: nichts davon bleibt.
export function detach() {
    stopPicking();
    running?.abort();
    file = result = null;
}

export async function read() {
    const { status, detail, blob } = await post('api/dokumente/metadata', 'application/json');
    try {
        return { status, detail, info: blob && JSON.parse(await blob.text()) };
    } catch {
        return { status: -2, detail: null, info: null };
    }
}

export async function remove(type) {
    const { status, detail, blob } = await post(`api/dokumente/metadata/remove?type=${type}`, 'application/');
    if (blob)
        result = blob;
    return { status, detail, info: null };
}

export const download = name => save(result, name);

function post(url, type) {
    running?.abort();
    running = new AbortController();
    return send(url, [file], running.signal, [type]);
}
