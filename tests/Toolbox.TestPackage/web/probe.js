import { actions, api, copy, draft, file, navigate, on, openLink, save, storage, user, worker, announce } from './_toolbox/v1/sdk.js';
import { confirmButton, copyButton, el, message } from './kit/kit.js';

const list = document.getElementById('notizen');
const status = document.getElementById('meldung');
const input = document.querySelector('#neu input');

async function load() {
    try {
        const notes = await (await api.get('notes')).json();
        list.replaceChildren(...notes.map(note => el('li', null,
            el('span', { class: 'kit-text' }, note.text),
            copyButton(() => note.text),
            confirmButton('Löschen', 'Diese Notiz löschen?', async () => {
                await api.delete(`notes/${note.id}`);
                await load();
                show('Notiz gelöscht.');
                input.focus();
            }))));
        list.hidden = notes.length === 0;
    } catch (error) {
        show(error.detail, true);
    }
}

function show(text, error = false) {
    status.replaceChildren(message(text, { error }));
}

document.getElementById('neu').addEventListener('submit', async event => {
    event.preventDefault();
    try {
        await api.post('notes', input.value);
        input.value = '';
        await draft.set('');
        await load();
        show('Notiz angelegt.');
    } catch (error) {
        show(error.detail, true);
    }
});
input.addEventListener('input', () => draft.set(input.value));
draft.get().then(text => input.value ||= text);
// Darauf warten die Tests.
window.loaded = load();

// Für jede Funktion ein Knopf mit Ergebnis, zum Ausprobieren in jedem Browser.
let path = '';
on('navigate', value => path = value);
const functions = {
    'Nutzer': async () => (await user).name,
    'Text kopieren': async () => { await copy('Probe'); return 'kopiert'; },
    'Text laden und kopieren': async () => { await copy(api.get('ping').then(answer => answer.text())); return 'kopiert'; },
    'Datei speichern': async () => { await save('probe.txt', 'Probe'); return 'gespeichert'; },
    '20 MB hochladen': async output => {
        const answer = await api.upload('echo/a', new Blob([new Uint8Array(20_000_000)]), {
            onProgress: (sent, total) => output(`${Math.round(100 * sent / total)} %`),
        });
        return `${(await answer.arrayBuffer()).byteLength} Bytes zurück`;
    },
    'Stream': async () => {
        const reader = (await api.stream('stream')).body.getReader();
        const { value } = await reader.read();
        await reader.cancel();
        return new TextDecoder().decode(value).trim();
    },
    'Worker mit WebAssembly': async () => {
        const code = await file('add.wasm');
        const helper = await worker('worker.js');
        const sum = await new Promise((done, fail) => {
            helper.onmessage = event => done(event.data);
            helper.onerror = fail;
            helper.postMessage(code);
        });
        helper.terminate();
        return `2 + 3 = ${sum}`;
    },
    'Einstellung zählen': async () => {
        const count = (await storage.get('zahl') ?? 0) + 1;
        await storage.set('zahl', count);
        return count;
    },
    'Unterseite wechseln': async () => { await navigate(`seite-${Date.now() % 1000}`); return path || 'gewechselt'; },
    'Adresse öffnen': async () => await openLink('https://example.com/') ? 'geöffnet' : 'abgelehnt',
    'Vorlesen': async () => { announce('Hallo'); return 'gemeldet'; },
    'Aktion anbieten': async () => { actions.register('laden', 'Notizen laden', load); return 'steht oben'; },
    'Fehler': () => api.get('reject'),
};
document.getElementById('funktionen').append(...Object.entries(functions).map(([name, run]) => {
    const output = el('output', null);
    return el('li', null, el('button', { type: 'button', class: 'kit-button', onclick: async () => {
        output.textContent = '…';
        try {
            output.textContent = await run(text => output.textContent = text);
        } catch (error) {
            output.textContent = `Fehler ${error.status ?? error.name}: ${error.detail ?? error.message}`;
        }
    } }, name), output);
}));
