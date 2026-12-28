// Die Zeilen der gewählten Bilder unter "Konvertieren" und "Größe". Jede Zeile bleibt dasselbe Element, sonst ginge der Fokus verloren.
import { el } from './kit/kit.js';
import { megabytes } from './bild.js';
import { t } from './texte.js';

const TITLES = { jpeg: 'JPEG', png: 'PNG', webp: 'WebP' };
let nextRow = 1;

/** Ein Bild in der Liste. "working" ist der Text, solange es rechnet, "withSize" zeigt auch Breite und Höhe des Ergebnisses. */
export function createRow(item, { working, withSize, onSave, onRemove }) {
    const id = `picture-${nextRow++}`;
    const state = el('div', { class: 'kit-note' });
    const save = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': id, hidden: true, onclick: onSave }, t('Download'));
    const remove = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': id, onclick: onRemove }, t('Remove'));
    const element = el('li', null, el('div', { class: 'kit-text' }, el('strong', { id }, el('bdi', null, item.name)), state), save, remove);
    return { element, update };

    function update(running) {
        state.textContent = describe();
        state.classList.toggle('error', item.state === 'failed');
        save.hidden = item.state !== 'done';
        remove.hidden = item.state === 'done' || running;
    }

    function describe() {
        if (item.state === 'waiting')
            return t('Waiting');
        if (item.state === 'working')
            return working;
        if (item.state === 'failed')
            return item.error;
        if (item.state !== 'done')
            return megabytes(item.size);
        const { format, width, height, blob } = item.result;
        const size = withSize && width > 0 ? `${width} × ${height}, ` : '';
        return `${megabytes(item.size)} → ${TITLES[format]}, ${size}${megabytes(blob.size)}`;
    }
}
