// Die Zeilen der Dateien, die gerade hochladen, warten oder gescheitert sind.
import { announce } from './_toolbox/v1/sdk.js';
import { el, message, progress, size } from './kit/kit.js';
import { t } from './texte.js';
import { createQueue } from './warteschlange.js';

/**
 * "box" ist nur zu sehen, solange es etwas zeigt. "leave" setzt den Fokus, wenn seine Zeile verschwindet, "completed" läuft nach jeder
 * fertigen Datei. Zurück kommt, was neue Dateien annimmt.
 */
export function createUploads(box, { leave, completed }) {
    const list = box.querySelector('ul');
    const rows = new Map();
    const queue = createQueue({
        changed: render,
        completed(item) {
            announce(t('{0} uploaded', item.name));
            completed();
        },
    });
    return queue.add;

    function render() {
        // Ohne den Fokus der Tastatur hier hat ihn vielleicht die Leiste, und die soll ihn behalten.
        // Chromium und WebKit melden dann von selbst kein Element mehr, andere Browser vielleicht schon.
        const focused = document.hasFocus() ? document.activeElement : null;
        for (const [item, row] of rows) {
            if (queue.items.includes(item))
                continue;
            const lost = row.element.contains(focused);
            row.element.remove();
            rows.delete(item);
            if (lost)
                leave();
        }
        for (const item of queue.items) {
            if (!rows.has(item)) {
                rows.set(item, createRow(item));
                list.append(rows.get(item).element);
            }
            rows.get(item).update();
        }
        box.hidden = queue.items.length === 0;
    }

    function createRow(item) {
        const name = `upload-${item.id}`;
        const state = el('div');
        const again = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': name, onclick() {
            // Der Knopf verschwindet gleich.
            stop.focus();
            queue.retry(item);
        } }, t('Retry'));
        const stop = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': name, onclick() {
            queue.remove(item);
            // Safari gibt einem angeklickten Knopf keinen Fokus, dann merkt "render" nicht, dass er weg ist.
            leave();
        } });
        const element = el('li', null,
            el('div', { class: 'kit-text' }, el('strong', { id: name }, el('bdi', null, item.name)), state),
            el('div', { class: 'kit-buttons' }, again, stop));
        let shown = null;
        let note;
        let bar;
        return { element, update };

        function update() {
            if (item.state !== shown) {
                shown = item.state;
                again.hidden = shown !== 'failed';
                stop.textContent = shown === 'failed' ? t('Remove') : t('Cancel');
                note = el('div', { class: 'kit-note' });
                bar = shown === 'uploading' ? progress(item.name) : null;
                state.replaceChildren(...shown === 'failed' ? [message(item.error, { error: true })] : [note, bar?.element].filter(Boolean));
            }
            note.textContent = shown === 'uploading'
                ? t('{0} of {1}, {2}%', size(item.sent), size(item.size), item.size === 0 ? 100 : Math.floor(100 * item.sent / item.size))
                : t('{0}, waiting', size(item.size));
            bar?.set(item.sent, item.size);
        }
    }
}
