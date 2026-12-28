// PDFs zusammenfügen, trennen, drehen und komprimieren.
import { announce, save } from './_toolbox/v1/sdk.js';
import { dropZone, el, message, size } from './kit/kit.js';
import { explain, fileName, keepOpen, run, waitingIn } from './aufgabe.js';
import { isValid, normalize } from './bereich.js';
import { createList } from './liste.js';
import { t } from './texte.js';

const MAX_FILES = 50;
const MAX_BYTES = 30_000_000;

export function createPdfPage(section) {
    const find = selector => section.querySelector(selector);
    const problem = find('.fehler');
    const note = find('.neu-fuss > .kit-note');
    const start = find('#start');
    const cancel = find('#abbrechen');
    const clear = find('#leeren');
    const range = find('[name=range]');
    const outcome = find('.ergebnis');
    const chosen = name => find(`[name=${name}]:checked`).value;

    const zone = dropZone({
        label: t('Choose PDFs'),
        hint: t('or drag them here, up to {0} files and 30 MB in total', MAX_FILES),
        accept: '.pdf,application/pdf',
        onFiles: add,
    });
    const pick = zone.querySelector('button');
    find('.ablage').replaceWith(zone);
    const list = createList(find('.kasten'), { onChange: change, onEmpty: () => pick.focus() });

    let running = null;
    let failed = false;
    // Solange das Ergebnis nicht geholt ist, bleibt die Seite offen, auch wenn der Nutzer woanders ist.
    let release = null;

    section.addEventListener('change', event => event.target.type === 'radio' && change());
    range.addEventListener('input', change);
    start.addEventListener('click', begin);
    cancel.addEventListener('click', () => {
        running?.abort();
        start.focus();
    });
    clear.addEventListener('click', list.clear);
    render();

    /** Jede Änderung macht das Ergebnis alt; sein Name und seine Größe passten nicht mehr dazu. */
    function change() {
        showError(null);
        forget();
        render();
    }

    function add(files) {
        const free = running ? 0 : MAX_FILES - list.items.length;
        if (!running) {
            list.add(files.slice(0, free));
            change();
        }
        if (files.length > free)
            showError(running ? t('Nothing can be added while it is running.')
                : t('More than {0} PDFs at once are not possible. {1} are left out.', MAX_FILES, files.length - free));
        render();
    }

    function forget() {
        outcome.hidden = true;
        outcome.replaceChildren();
        release?.();
        release = null;
    }

    function showError(text) {
        failed = text !== null;
        problem.replaceChildren(...failed ? [message(text, { error: true })] : []);
    }

    async function begin() {
        if (running)
            return;
        const missing = missingNow();
        showError(missing);
        if (missing) {
            render();
            return;
        }
        const mine = running = new AbortController();
        const done = keepOpen();
        forget();
        const job = describe();
        const waiting = waitingIn(find('.wartet'), job.title);
        const wait = () => {
            waiting.show();
            render();
        };
        render();
        try {
            const result = await run(job.path, job.files, {
                type: job.type, signal: mine.signal, onWait: wait,
                onTurn: () => {
                    waiting.hide();
                    render();
                },
            });
            showError(null);
            finish(job, result);
        } catch (error) {
            // Wer selbst abbricht, weiß es schon.
            showError(mine.signal.aborted ? null : explainFor(job, error));
        } finally {
            running = null;
            waiting.hide();
            render();
            done();
        }
    }

    function finish({ task, files: [first], name }, result) {
        let text = size(result.size);
        if (task === 'compress') {
            const before = size(first.size);
            if (result.size >= first.size || text === before) {
                const same = t('The PDF is already as small as possible.');
                outcome.replaceChildren(el('span', null, same));
                outcome.hidden = false;
                announce(same);
                return;
            }
            text = `${before} → ${text}`;
        }
        release = keepOpen();
        outcome.replaceChildren(
            el('div', { class: 'kit-text' }, el('strong', { id: 'ergebnis' }, el('bdi', null, name)), el('div', { class: 'kit-note' }, text)),
            el('button', { type: 'button', class: 'kit-button primary', 'aria-describedby': 'ergebnis', onclick: download }, t('Download')));
        outcome.hidden = false;
        announce(t('Done: {0}, {1}', name, text));

        async function download() {
            try {
                await save(name, result);
                release?.();
                release = null;
            } catch {
                showError(t('The browser did not allow the download.'));
            }
        }
    }

    /** Was vor dem Senden noch fehlt oder nicht passt. */
    function missingNow() {
        const task = chosen('task');
        const { items } = list;
        if (task === 'merge' && items.length < 2)
            return items.length === 0 ? t('Choose at least two PDFs first.') : t('Merging needs one more PDF.');
        if (items.length === 0)
            return t('Choose a PDF first.');
        if (task !== 'merge' && items.length > 1)
            return t('{0} works with one PDF only. Remove the others.', titleOf(task));
        if (total() > MAX_BYTES)
            return t('More than 30 MB at once is not possible.');
        if (!usesPages())
            return null;
        const pages = normalize(range.value);
        if (pages === '')
            return task === 'rotate' ? null : t('Enter the pages, for example 1-3, 7.');
        return isValid(pages) ? null : t('The range is invalid. Example: 1-3, 7');
    }

    /** Was "Start" jetzt tut. Danach zählt nicht mehr, was auf der Seite steht. */
    function describe() {
        const task = chosen('task');
        const files = list.items.map(({ file }) => file);
        const pages = usesPages() ? normalize(range.value) : '';
        const stem = files[0].name.replace(/\.[^.]*$/, '');
        const split = task === 'split' && !pages;
        const path = {
            merge: `merge?sizes=${files.map(file => file.size).join('-')}`,
            split: pages ? `pages?pages=${pages}` : 'split',
            rotate: `rotate?angle=${chosen('angle')}${pages && `&pages=${pages}`}`,
            compress: 'compress',
        }[task];
        const ending = {
            merge: null, split: pages ? t('-pages.pdf') : t('-pages.zip'), rotate: t('-rotated.pdf'), compress: t('-compressed.pdf'),
        }[task];
        return {
            task, files, title: titleOf(task), path: `pdf/${path}`, type: split ? 'application/zip' : 'application/pdf',
            name: ending === null ? t('merged.pdf') : fileName(stem, ending),
        };
    }

    function render() {
        const task = chosen('task');
        const working = running !== null;
        for (const element of section.querySelectorAll('[data-task]'))
            element.hidden = !element.dataset.task.split(' ').includes(task);
        for (const element of section.querySelectorAll('fieldset'))
            element.disabled = working;
        range.parentElement.hidden = !usesPages();
        range.previousElementSibling.textContent = task === 'rotate' ? t('Pages, empty for all') : t('Pages in this order');
        range.disabled = pick.disabled = working;
        cancel.hidden = !working;
        clear.hidden = working || list.items.length < 2;
        // Bleibt auch während der Arbeit da: Verschwände der Knopf, finge die Tastatur wieder ganz oben an.
        if (working)
            start.setAttribute('aria-disabled', 'true');
        else
            start.removeAttribute('aria-disabled');
        list.show({ order: task === 'merge', running: working });
        note.textContent = status(task);
    }

    function status(task) {
        const count = list.items.length;
        if (count === 0)
            return t('Toolbox does not store PDFs.');
        if (running)
            return find('.wartet').hasChildNodes() ? '' : t('Processing …');
        // Nicht zweimal dasselbe.
        const missing = failed ? null : missingNow();
        if (missing)
            return missing;
        const sum = size(total());
        return count === 1 ? t('1 PDF, {0}', sum)
            : task === 'merge' ? t('{0} PDFs, {1}. In the order of the list.', count, sum) : t('{0} PDFs, {1}', count, sum);
    }

    function total() {
        return list.items.reduce((sum, { file }) => sum + file.size, 0);
    }

    function usesPages() {
        return chosen('task') === 'rotate' || chosen('task') === 'split' && chosen('pages') === 'some';
    }

    function titleOf(task) {
        return find(`[name=task][value=${task}]`).parentElement.textContent.trim();
    }
}

function explainFor({ files }, error) {
    // Das Modul kennt nur ihre Nummer: "Das 2. PDF ist geschützt."
    const [start, english, german] = /^(?:(?:PDF|File) ([0-9]+)|(?:Das|Die) ([0-9]+)\. (?:PDF|Datei)) /.exec(error.detail ?? '') ?? [];
    const file = files[Number(english ?? german) - 1];
    if (file)
        return `${file.name} ${error.detail.slice(start.length)}`;
    return explain(error, {
        incomplete: t('The result did not arrive completely. “Start” tries again.'),
        unreadable: t('One of the files can no longer be read. Remove it and choose it again.'),
        unreachable: t('Toolbox cannot be reached right now. “Start” tries again.'),
    });
}
