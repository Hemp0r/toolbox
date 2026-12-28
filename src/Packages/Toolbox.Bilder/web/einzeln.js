// Der gemeinsame Rahmen von "Verpixeln" und "Metadaten": genau ein Bild, laden, warten, Fehler und ein neuer Versuch. Verlässt der Nutzer
// die Unterseite, ist es weg.
import { announce, busy } from './_toolbox/v1/sdk.js';
import { dropZone, el, message, progress } from './kit/kit.js';
import { ACCEPT, MAX_BYTES, megabytes } from './bild.js';
import { canRetry, explain, tooLarge } from './senden.js';
import { t } from './texte.js';

/**
 * "load" bekommt die Datei und, was "send" braucht, und bereitet die Anzeige vor. Klappt es, erscheint alles mit der Klasse "geladen".
 * "loading" ist der Text dabei, "again" der des Knopfes danach. "reset" räumt weg, was zum vorigen Bild gehört.
 */
export function createSingle(form, { loading, again, load, reset }) {
    let file = null;
    let several = false;
    // Lädt oder speichert gerade. Ein neues Bild ersetzt es, und eine späte Antwort gehört dann zu keinem mehr.
    let task = null;

    const zone = dropZone({
        label: t('Choose picture'), hint: t('or drag it here. HEIC, JPEG, PNG, WebP, AVIF, TIFF, GIF and BMP, up to 30 MB'),
        accept: ACCEPT, multiple: false, onFiles: pick,
    });
    const onlyFirst = el('p', { class: 'kit-note', hidden: true }, t('Only one picture at a time works here; the first one is shown.'));
    const nothing = el('p', { class: 'kit-note' }, t('Toolbox does not store pictures.'));
    const name = el('bdi');
    const summary = el('div', { class: 'kit-note' });
    const box = el('section', { class: 'kasten', 'aria-labelledby': `${form.id}-name`, tabindex: '-1', hidden: true },
        el('div', { class: 'kopf' }, el('strong', { id: `${form.id}-name` }, name), summary));
    const cancel = el('button', { type: 'button', class: 'kit-button', onclick: () => task?.abort() }, t('Cancel'));
    const bar = el('div', { class: 'arbeit' });
    const problems = el('div', { class: 'meldungen' });
    const retry = el('div', { class: 'kit-buttons', hidden: true },
        el('button', { type: 'button', class: 'kit-button', onclick: start }, again));
    const loaded = form.querySelectorAll('.geladen');

    form.querySelector('h1').after(zone, onlyFirst, nothing, box);
    form.querySelector('.fuss').before(bar, problems, retry);
    form.addEventListener('submit', event => event.preventDefault());
    return { box, summary, forget, work, explain: explainText, get file() { return file; } };

    function pick(files) {
        forget();
        file = files[0];
        several = files.length > 1;
        onlyFirst.hidden = !several;
        nothing.hidden = true;
        name.textContent = file.name;
        summary.textContent = megabytes(file.size);
        box.hidden = false;
        if (file.size > MAX_BYTES)
            explainText(tooLarge(file.size));
        else
            start();
    }

    function forget() {
        task?.abort();
        task = file = null;
        several = false;
        box.hidden = onlyFirst.hidden = true;
        nothing.hidden = false;
        name.textContent = summary.textContent = '';
        bar.replaceChildren();
        explainText(null);
        show(false);
        reset();
    }

    async function start() {
        // Der Knopf verschwindet gleich; sonst finge die Tastatur wieder ganz oben an.
        if (retry.contains(document.activeElement))
            box.focus({ preventScroll: true });
        let result;
        const done = await work(loading, again, async options => result = await load(file, options));
        if (done === null)
            return;
        show(done);
        if (done)
            announce(several ? `${result}. ${onlyFirst.textContent}` : result);
    }

    /** true, wenn es geklappt hat, false nach einem Fehler oder Abbruch, null, wenn das Bild inzwischen ein anderes ist. */
    async function work(label, button, run) {
        const mine = task = new AbortController();
        const { signal } = mine;
        const progressBar = progress(label);
        progressBar.set(0, null);
        explainText(null);
        bar.replaceChildren(progressBar.element, cancel);
        let error = null;
        // Ist die Anmeldung abgelaufen, fragt der Browser dann, bevor er die Seite samt Bild verlässt.
        const done = busy();
        try {
            await run({ signal, onWait: () => progressBar.wait(), onStart: () => progressBar.set(0, null) });
        } catch (reason) {
            error = reason;
        } finally {
            done();
        }
        if (task !== mine)
            return null;
        if (document.activeElement === cancel)
            box.focus({ preventScroll: true });
        task = null;
        bar.replaceChildren();
        if (signal.aborted) {
            announce(t('Cancelled'));
            retry.hidden = button !== again;
            return false;
        }
        if (error) {
            explainText(explain(error, button));
            retry.hidden = button !== again || error.status !== 401 && !canRetry(error);
        }
        return !error;
    }

    function explainText(text) {
        retry.hidden = true;
        problems.replaceChildren(...text ? [message(text, { error: true })] : []);
    }

    function show(ready) {
        for (const part of loaded)
            part.hidden = !ready;
    }
}
