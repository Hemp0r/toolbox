// Metadaten eines PDF oder DOCX ansehen und entfernen.
import { announce, save } from './_toolbox/v1/sdk.js';
import { dropZone, el, message, size } from './kit/kit.js';
import { explain, fileName, keepOpen, run, waitingIn } from './aufgabe.js';
import { fieldsOf, remainingText } from './felder.js';
import { t } from './texte.js';

const MAX_BYTES = 30_000_000;
/** Mehr nennt das Modul nicht. */
const MAX_VALUES = 300;

export function createMetadataPage(section) {
    const find = selector => section.querySelector(selector);
    const problem = find('.fehler');
    const box = find('.dokument');
    const title = find('h2 > bdi');
    const note = find('#zustand');
    const removeAll = find('#entfernen');
    const cancel = find('#aufhoeren');

    const zone = dropZone({
        label: t('Choose document'),
        hint: t('or drag it here, PDF or DOCX up to 30 MB'),
        accept: '.pdf,.docx,application/pdf,application/vnd.openxmlformats-officedocument.wordprocessingml.document',
        multiple: false,
        onFiles: open,
    });
    const pick = zone.querySelector('button');
    find('.ablage').replaceWith(zone);
    removeAll.addEventListener('click', remove);

    let file = null;
    let found = null;
    // Was gerade läuft: { stop, removing }. Ein neues Dokument löst es ab, auch wenn die Antwort noch aussteht.
    let running = null;

    cancel.addEventListener('click', () => {
        const { stop, removing } = running;
        stop.abort();
        if (removing) {
            removeAll.focus();
            return;
        }
        file = null;
        pick.focus();
        render();
    });

    function showError(text) {
        problem.replaceChildren(...text === null ? [] : [message(text, { error: true })]);
    }

    async function open([first, ...others]) {
        if (others.length > 0) {
            showError(t('Only one document at a time, please.'));
            return;
        }
        running?.stop.abort();
        [file, found] = [first, null];
        find('.ergebnis').hidden = true;
        const tooLarge = file.size > MAX_BYTES;
        showError(tooLarge ? t('More than 30 MB is not possible.') : null);
        render();
        if (tooLarge)
            return;
        const answer = await work('metadata', 'application/json', false, t('Choose the document again.'));
        if (!answer)
            return;
        found = answer;
        const { length } = render();
        announce(length === 0 ? t('{0}: no metadata', file.name) : length === 1 ? t('{0}: 1 entry found', file.name)
            : t('{0}: {1} entries found', file.name, length));
    }

    async function remove() {
        if (running || !found)
            return;
        const { type } = found;
        find('.ergebnis').hidden = true;
        showError(null);
        const cleaned = await work(`metadata/remove?type=${type}`, 'application/', true, t('Click “Remove all” again.'));
        if (!cleaned)
            return;
        // Entscheidend ist der Inhalt, die Endung kann fehlen oder falsch sein.
        const [ending] = /\.[^.]*$/.exec(file.name) ?? [''];
        const fits = ending.toLowerCase() === `.${type}`;
        const name = fileName(fits ? file.name.slice(0, -ending.length) : file.name, t('-cleaned') + (fits ? ending : `.${type}`));
        try {
            await save(name, cleaned);
        } catch {
            showError(t('The browser did not allow the download.'));
            return;
        }
        find('.ergebnis strong').replaceChildren(t('Downloaded:'), ' ', el('bdi', null, name));
        find('.ergebnis').hidden = false;
        announce(t('Done: {0}', name));
    }

    /** Ergibt null, wenn es nicht ging oder nicht mehr zählt. */
    async function work(path, type, removing, again) {
        const mine = running = { stop: new AbortController(), removing };
        const { signal } = mine.stop;
        const done = keepOpen();
        const waiting = waitingIn(find('.wartet'), file.name);
        render();
        try {
            const result = await run(path, [file], { type, signal, onWait: waiting.show, onTurn: waiting.hide });
            return removing ? result : await parse(result);
        } catch (error) {
            if (!signal.aborted)
                showError(explain(error, {
                    incomplete: t('The answer did not arrive completely. {0}', again),
                    unreadable: t('The file can no longer be read. Choose it again.'),
                    unreachable: t('Toolbox cannot be reached right now. {0}', again),
                }));
            return null;
        } finally {
            // Sonst gehört die Anzeige schon dem nächsten Dokument.
            if (running === mine) {
                running = null;
                waiting.hide();
                render();
            }
            done();
        }
    }

    /** @returns Die gezeigten Felder. */
    function render() {
        box.hidden = file === null;
        if (file === null)
            return [];
        const fields = found ? fieldsOf(found) : [];
        const working = running !== null;
        title.textContent = file.name;
        note.textContent = working && !running.removing ? t('{0}, Reading …', size(file.size)) : size(file.size);
        cancel.hidden = !working;
        // Bleibt auch während der Arbeit da: Verschwände der Knopf, finge die Tastatur wieder ganz oben an.
        removeAll.hidden = find('#folgen').hidden = fields.length === 0;
        if (working)
            removeAll.setAttribute('aria-disabled', 'true');
        else
            removeAll.removeAttribute('aria-disabled');
        find('#folgen').textContent = working ? t('Cleaning …')
            : found?.type === 'pdf' ? t('You get a cleaned copy. This makes a digital signature invalid. A PDF/A becomes a normal PDF.')
            : t('You get a cleaned copy. This makes a digital signature invalid.');
        const rest = found?.remaining ?? [];
        find('.uebrig').hidden = rest.length === 0;
        find('.uebrig').textContent = t('Not removed: {0}. They can contain names.', remainingText(rest));
        find('#keine').hidden = !found || fields.length > 0;
        find('#felder').hidden = fields.length === 0;
        const more = fields.filter(({ known }) => !known);
        find('#felder').replaceChildren(table(fields.filter(({ known }) => known)),
            ...more.length > 0 ? [el('h3', null, t('More fields')), table(more)] : [],
            ...found?.values.length >= MAX_VALUES
                ? [el('p', { class: 'kit-note' }, t('Only the first {0} entries are shown. All are removed.', MAX_VALUES))] : []);
        return fields;
    }
}

const table = fields => el('dl', null, fields.map(({ name, text }) =>
    el('div', null, el('dt', null, el('bdi', null, name)), el('dd', null, el('bdi', null, text)))));

async function parse(result) {
    try {
        return JSON.parse(await result.text());
    } catch {
        throw { status: -2 };
    }
}
