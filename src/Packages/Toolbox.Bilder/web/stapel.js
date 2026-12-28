// Bis zu 50 Bilder, eines nach dem anderen: Auswahl, Durchgang und Ergebnisse von "Konvertieren" und "Größe". Alles bleibt im Browser.
import { announce, busy, save } from './_toolbox/v1/sdk.js';
import { dropZone, el, message, progress } from './kit/kit.js';
import { ACCEPT, MAX_BYTES, formatOf, nameFor, sizeOf } from './bild.js';
import { createRow } from './liste.js';
import { canRetry, explain, send, signedOut, tooLarge } from './senden.js';
import { t } from './texte.js';
import { distinct, zip } from './zip.js';

const MAX_PICTURES = 50;

/**
 * "form" enthält die Einstellungen, dazwischen kommen Ablage, Knöpfe und Liste. "problem" sagt, was an ihnen fehlt, "query" ergibt die
 * Adresse dazu, "keep" steht für "As before". "retryAll": Andere Einstellungen geben auch gescheiterten Bildern einen neuen Versuch.
 */
export function createBatch(form, { working, title, notDone, withSize = false, retryAll = false, problem = () => null, query }) {
    let items = [];
    // Was sich gerade abbrechen lässt; null, wenn nichts läuft.
    let running = null;
    let release = null;

    const button = (text, onclick, kind = '') => el('button', { type: 'button', class: `kit-button ${kind}`, onclick }, text);
    const zone = dropZone({
        label: t('Choose pictures'),
        hint: t('or drag them here. HEIC, JPEG, PNG, WebP, AVIF, TIFF, GIF and BMP, up to 30 MB each'),
        accept: ACCEPT, onFiles: add,
    });
    const problems = el('div', { class: 'meldungen' });
    const state = el('div', { class: 'stand' });
    const cancel = button(t('Cancel'), () => running?.abort());
    const clear = button(t('Clear list'), removeAll);
    const all = button(t('Download all as ZIP'), saveAll);
    const start = button(t('Start'), run, 'primary');
    const list = el('ul', { class: 'kit-list', 'aria-label': t('Chosen pictures'), tabindex: '-1' });

    form.querySelector('h1').after(zone);
    form.append(problems, el('div', { class: 'fuss' }, state, el('div', { class: 'kit-buttons' }, cancel, clear, all, start)), list);
    // Auch die Ablage meldet das, dort ist es aber keine Einstellung.
    form.addEventListener('input', ({ target }) => target.type !== 'file' && forgetResults());
    form.addEventListener('submit', event => event.preventDefault());

    const isOpen = item => item.state === 'ready' || item.state === 'failed' && item.canRetry;
    const count = wanted => items.filter(item => item.state === wanted).length;
    update();

    function add(files) {
        const free = Math.max(0, MAX_PICTURES - items.length);
        for (const file of files.slice(0, free)) {
            const item = { file, name: file.name, size: file.size, state: 'ready', canRetry: false, error: null, result: null, saved: false };
            if (file.size > MAX_BYTES)
                Object.assign(item, { state: 'failed', error: tooLarge(file.size) });
            item.row = createRow(item, { working, withSize, onSave: () => saveOne(item), onRemove: () => remove(item) });
            items.push(item);
            list.append(item.row.element);
        }
        explainAll(files.length > free
            ? t('More than {0} pictures at once are not possible. {1} are left out.', MAX_PICTURES, files.length - free) : null);
        update();
    }

    function remove(item) {
        items = items.filter(other => other !== item);
        item.row.element.remove();
        explainAll(null);
        update();
        // Der Knopf mit dem Fokus ist weg; sonst finge die Tastatur wieder ganz oben an.
        (items.length > 0 ? list : zone.querySelector('button')).focus({ preventScroll: true });
    }

    function removeAll() {
        items = [];
        list.replaceChildren();
        explainAll(null);
        update();
        zone.querySelector('button').focus();
    }

    /** Fertige Bilder hätten sonst noch die alten Einstellungen. */
    function forgetResults() {
        for (const item of items)
            if (item.state === 'done' || retryAll && item.state === 'failed' && item.size <= MAX_BYTES)
                Object.assign(item, { state: 'ready', error: null, result: null });
        explainAll(null);
        update();
    }

    async function run() {
        if (running)
            return;
        const missing = items.length === 0 ? t('Choose at least one picture first.') : problem();
        explainAll(missing);
        if (missing)
            return;
        running = new AbortController();
        const { signal } = running;
        const waiting = items.filter(isOpen);
        for (const item of waiting)
            Object.assign(item, { state: 'waiting', error: null, canRetry: false });
        const bar = progress(title);
        state.replaceChildren(bar.element);
        update();
        cancel.focus({ preventScroll: true });

        for (const [done, item] of waiting.entries()) {
            // Bei einem einzigen stünde sonst bis zum Schluss 0 %.
            bar.set(done, waiting.length > 1 ? waiting.length : null);
            await convert(item, signal, () => bar.wait());
            if (signal.aborted)
                break;
        }
        for (const item of waiting.filter(({ state }) => state === 'waiting' || state === 'working'))
            item.state = 'ready';
        const focused = document.hasFocus() && document.activeElement === cancel;
        running = null;
        update();
        announce(state.textContent);
        // "Cancel" ist jetzt weg.
        if (focused)
            (start.hidden ? all.hidden ? list : all : start).focus({ preventScroll: true });
    }

    async function convert(item, signal, onWait) {
        const show = now => {
            item.state = now;
            item.row.update(true);
        };
        try {
            const answer = await send(`convert?${query(await formatOf(item.file))}`, item.file, {
                signal,
                onWait: () => {
                    onWait();
                    show('waiting');
                },
                onStart: () => show('working'),
            });
            const blob = await answer.blob();
            signal.throwIfAborted();
            Object.assign(item, { state: 'done', saved: false, result: { blob, format: await formatOf(blob), ...await sizeOf(blob) } });
        } catch (error) {
            if (signal.aborted)
                return;
            // Anmeldung abgelaufen, oder jemand anderes ist angemeldet: Dann geht auch das nächste nicht.
            if (error.status === 401 || error.status === 409) {
                explainAll(error.status === 401 ? signedOut(t('Start')) : explain(error, t('Start')));
                running.abort();
                return;
            }
            Object.assign(item, { state: 'failed', canRetry: canRetry(error), error: explain(error, t('Start')) });
        }
        update();
    }

    async function saveOne(item) {
        try {
            await save(nameFor(item.name, item.result.format), item.result.blob);
            item.saved = true;
            update();
        } catch (error) {
            console.error(error);
            explainAll(t('The browser did not allow this.'));
        }
    }

    async function saveAll() {
        // Gesperrt verlöre der Knopf den Fokus.
        if (all.getAttribute('aria-disabled') === 'true')
            return;
        all.setAttribute('aria-disabled', 'true');
        explainAll(null);
        const done = items.filter(item => item.state === 'done');
        const names = distinct(done.map(item => nameFor(item.name, item.result.format)));
        try {
            const file = await zip(done.map((item, at) => ({ name: names[at], blob: item.result.blob })));
            if (file) {
                await save(t('pictures.zip'), file);
                for (const item of done)
                    item.saved = true;
            } else {
                explainAll(t('Together the pictures are too large for a ZIP. Download them one by one.'));
            }
        } catch (error) {
            console.error(error);
            explainAll(t('The ZIP could not be created. Download the pictures one by one.'));
        } finally {
            all.removeAttribute('aria-disabled');
            update();
        }
    }

    function explainAll(text) {
        problems.replaceChildren(...text ? [message(text, { error: true })] : []);
    }

    function update() {
        const canStart = !running && items.some(isOpen);
        for (const item of items)
            item.row.update(running !== null);
        for (const field of form.querySelectorAll('fieldset'))
            field.disabled = running !== null;
        cancel.hidden = !running;
        clear.hidden = running !== null || items.length === 0;
        all.hidden = running !== null || count('done') === 0;
        all.classList.toggle('primary', !canStart);
        start.hidden = running !== null || !canStart && items.length > 0;
        if (!running)
            state.textContent = describe();

        // Bleibt offen, bis alles geladen oder verworfen ist. Die neue Meldung kommt vor dem Ende der alten, sonst schlösse die Toolbox.
        const needed = running !== null || items.some(item => isOpen(item) || item.state === 'done' && !item.saved);
        if (needed) {
            release ??= busy();
        } else {
            release?.();
            release = null;
        }
    }

    function describe() {
        const done = count('done');
        const failed = count('failed');
        if (items.length === 0)
            return t('Toolbox does not store pictures.');
        if (done + failed === 0)
            return items.length === 1 ? t('1 picture chosen') : t('{0} pictures chosen', items.length);
        return failed === 0 ? t('{0} of {1} done', done, items.length) : notDone(done, items.length, failed);
    }
}
