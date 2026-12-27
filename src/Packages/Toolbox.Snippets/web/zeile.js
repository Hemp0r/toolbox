import { api, ToolboxError } from './_toolbox/v1/sdk.js';
import { confirmButton, copyButton, el, message } from './kit/kit.js';
import { t } from './texte.js';
import { ago, left } from './zeit.js';

const icon = id => document.getElementById(id).content.cloneNode(true);

/**
 * Eine Zeile der Liste. Sie bleibt dieselbe, solange es das Snippet gibt: Fokus, halb Getipptes und Meldungen stehen im DOM.
 * "page" bekommt: toggle(id), changed(item), removed(id).
 */
export function createRow(first, page) {
    const { id } = first;
    let item = first;
    // Der Titel ist erst gespeichert, wenn beides wieder null ist. Bis dahin bleiben Text und Grund stehen, auch wenn
    // inzwischen etwas anderes klappt oder die Liste neu geladen wird.
    let typed = null;
    let refused = null;
    let queue = Promise.resolve();

    // Danach heißen für Vorleser alle Knöpfe der Zeile: nach dem Titel, ohne ihn nach der Vorschau.
    const name = `name-${id}`;
    const info = el('div', { class: 'zeile-info' });
    const text = el('div', { class: 'vorschau' });
    const more = el('button', {
        type: 'button', class: 'kit-button mehr', 'aria-label': t('More'), 'aria-describedby': name, onclick: () => page.toggle(id),
    }, icon('punkte'));
    const title = el('input', {
        type: 'text', placeholder: t('Untitled'), autocomplete: 'off', oninput: () => typed = title.value, onchange: rename, onblur: forget,
    });
    const reason = el('div', { class: 'grund' });
    const pin = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': name, onclick: togglePin });
    const deleting = el('div');
    const edit = el('div', { class: 'bearbeiten' }, el('label', { class: 'kit-field' }, t('Title'), title), reason, pin, deleting);
    const problem = el('div');
    const element = el('li', { class: 'zeile', 'data-id': id },
        el('div', { class: 'zeile-kopf' },
            el('div', { class: 'zeile-text' }, info, text),
            el('div', { class: 'zeile-knoepfe' }, copyButton(read, { describedBy: name }), more)),
        edit, problem);
    open(false);
    update(first);
    return { element, update, open };

    function update(next) {
        item = next;
        const now = new Date();
        const heading = item.title === null ? null : el('strong', { id: name }, el('bdi', null, item.title));
        info.replaceChildren(...[
            item.pinned && icon('nadel'),
            heading,
            el('span', { class: 'wann' }, item.expiresAt === null ? t('pinned')
                : `${ago(new Date(item.createdAt), now)}, ${left(new Date(item.expiresAt), now)}`),
        ].filter(Boolean));
        text.id = heading ? '' : name;
        text.textContent = item.preview;
        pin.textContent = item.pinned ? t('Unpin') : t('Pin');
        showTitle();
    }

    function open(shown) {
        more.setAttribute('aria-expanded', String(shown));
        edit.hidden = !shown;
        // Eine offene Rückfrage ist damit erledigt.
        deleting.replaceChildren(confirmButton(t('Delete'), t('Really delete?'), remove, { describedBy: name }));
    }

    function showTitle() {
        if (typed === null)
            title.value = item.title ?? '';
    }

    function refuse(error) {
        refused = error;
        title.setAttribute('aria-invalid', String(error !== null));
        reason.replaceChildren(...error ? [failure(error)] : []);
    }

    async function rename() {
        const value = title.value;
        typed = value;
        try {
            await change(() => ({ title: value.trim() }));
        } catch (error) {
            refuse(error);
            return;
        }
        refuse(null);
        // Was inzwischen getippt wurde, bleibt.
        if (typed === value)
            typed = null;
        showTitle();
    }

    // Wer seine Eingabe selbst zurücknimmt, löst kein "change" aus.
    function forget() {
        if (!refused && typed === (item.title ?? ''))
            typed = null;
    }

    async function togglePin() {
        try {
            await change(() => ({ pinned: !item.pinned }));
            problem.replaceChildren();
        } catch (error) {
            problem.replaceChildren(failure(error));
        }
    }

    function change(what) {
        return oneByOne(async () => {
            const { title, expiresAt, pinned } = await (await api.patch(id, what())).json();
            page.changed({ ...item, title, expiresAt, pinned });
        });
    }

    function remove() {
        return oneByOne(async () => {
            try {
                await api.delete(id);
            } catch (error) {
                if (error.status !== 404)
                    throw error;
                // Abgelaufen oder anderswo gelöscht: weg ist weg. Abgeschaltet antwortet das Modul aber genauso.
                await checkAvailable();
            }
            page.removed(id);
        });
    }

    // Nacheinander: Sonst überschreibt eine ältere Antwort den Stand einer neueren.
    function oneByOne(action) {
        const result = queue.then(action);
        queue = result.catch(() => { });
        return result;
    }

    // Nicht "text()": Das verschluckt ein BOM am Anfang.
    async function read() {
        const bytes = await (await api.get(`${id}/raw`)).arrayBuffer();
        return new TextDecoder('utf-8', { ignoreBOM: true }).decode(bytes);
    }
}

/** Die Meldung zu einem Fehler. Was nicht von der API kommt, ist ein Fehler dieser Seite und gehört auch in die Konsole. */
export function failure(error) {
    if (!(error instanceof ToolboxError))
        console.error(error);
    return message(error.detail ?? t('That did not work.'), { error: true });
}

async function checkAvailable() {
    try {
        await api.get('?page=1&pageSize=1');
    } catch (error) {
        throw error.status !== 404 ? error : new ToolboxError({
            status: 404, detail: t('The module “Snippets” is not available. Nothing was deleted.'),
        });
    }
}
