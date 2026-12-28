// Die abgelegten Dateien.
import { announce, api, download, ToolboxError } from './_toolbox/v1/sdk.js';
import { confirmButton, el, message, size } from './kit/kit.js';
import { t } from './texte.js';
import { ago, left } from './zeit.js';

/** "loaded" bekommt jede Antwort der API. Zurück kommt das Laden: laut beim ersten Mal, danach still. */
export function createList(box, { loaded }) {
    const status = box.querySelector('.stand');
    const list = box.querySelector('ul');
    const rows = new Map();
    // Welches Laden das neueste ist: Eine ältere Antwort weiß vielleicht noch nichts vom Löschen.
    let loads = 0;
    let shown = false;
    return load;

    /** Holt nach, was sich inzwischen geändert hat, auch auf anderen Geräten. */
    async function load() {
        const mine = ++loads;
        try {
            const files = await (await api.get('')).json();
            if (mine !== loads)
                return;
            shown = true;
            render(files.items);
            loaded(files);
        } catch (error) {
            // Steht schon eine Liste da, meldet den Fehler erst die nächste Aktion des Nutzers.
            if (mine === loads && !shown)
                status.replaceChildren(failure(error));
        }
    }

    function render(files) {
        const known = new Set(files.map(({ id }) => id));
        for (const [id, row] of rows)
            if (!known.has(id)) {
                row.element.remove();
                rows.delete(id);
            }
        // Die Reihenfolge bleibt immer gleich. So rutscht nur Neues dazwischen, und keine Zeile verliert beim Verschieben den Fokus.
        let next = list.firstElementChild;
        for (const file of files) {
            if (!rows.has(file.id)) {
                rows.set(file.id, createRow(file, removed));
                next ? next.before(rows.get(file.id).element) : list.append(rows.get(file.id).element);
            } else {
                next = rows.get(file.id).element.nextElementSibling;
            }
            rows.get(file.id).update();
        }
        status.replaceChildren(...files.length === 0 ? [el('p', null, t('No files yet.'))] : []);
    }

    async function removed() {
        await load();
        announce(t('Deleted'));
        box.focus({ preventScroll: true });
    }
}

function createRow({ id, name, size: bytes, createdAt, expiresAt }, removed) {
    const title = `datei-${id}`;
    const note = el('div', { class: 'kit-note' });
    const fetching = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': title, onclick: fetchFile }, t('Download'));
    const element = el('li', { 'data-id': id },
        el('div', { class: 'kit-text' }, el('strong', { id: title }, el('bdi', null, name)), note),
        el('div', { class: 'kit-buttons' }, fetching,
            confirmButton(t('Delete'), t('Really delete?'), remove, { describedBy: title })));
    let problem = null;
    return { element, update };

    function update() {
        const now = new Date();
        note.textContent = `${size(bytes)}, ${ago(new Date(createdAt), now)}, ${left(new Date(expiresAt), now)}`;
    }

    async function fetchFile() {
        if (fetching.ariaDisabled)
            return;
        // Nicht "disabled", das nähme den Fokus weg.
        fetching.ariaDisabled = 'true';
        problem?.remove();
        try {
            // Safari speichert sonst die Fehlermeldung unter dem Namen der Datei. Den Namen nennt die Antwort selbst.
            await api.get(id);
            await download(`${id}/content`);
        } catch (error) {
            problem = failure(error);
            element.append(problem);
        } finally {
            fetching.ariaDisabled = null;
        }
    }

    async function remove() {
        try {
            await api.delete(id);
        } catch (error) {
            if (error.status !== 404)
                throw error;
            // Abgelaufen oder anderswo gelöscht: weg ist weg. Abgeschaltet antwortet das Modul aber genauso.
            await checkAvailable();
        }
        await removed();
    }
}

async function checkAvailable() {
    try {
        await api.get('');
    } catch (error) {
        throw error.status !== 404 ? error : new ToolboxError({
            status: 404, detail: t('The module “Files” is not available. Nothing was deleted.'),
        });
    }
}

/** Was nicht von der API kommt, ist ein Fehler dieser Seite und gehört auch in die Konsole. */
function failure(error) {
    if (!(error instanceof ToolboxError))
        console.error(error);
    return message(error.detail ?? t('That did not work.'), { error: true });
}
