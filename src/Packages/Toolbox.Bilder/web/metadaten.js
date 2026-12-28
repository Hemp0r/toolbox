// Die Unterseite "Metadaten": was in einem Bild steht, der Ort zuerst, und dasselbe Bild ohne das alles.
import { announce, language, save } from './_toolbox/v1/sdk.js';
import { copyButton, el } from './kit/kit.js';
import { formatOf, megabytes, nameFor } from './bild.js';
import { createSingle } from './einzeln.js';
import { send } from './senden.js';
import { t } from './texte.js';

export function createMetadataPage(form) {
    const download = form.querySelector('[name=strip]');
    let saving = false;
    let found = [];

    const single = createSingle(form, { loading: t('Reading …'), again: t('Read again'), load: read, reset });
    download.addEventListener('click', strip);
    update();
    return { forget: single.forget };

    async function read(file, options) {
        const answer = await send('metadata', file, options);
        const metadata = await answer.json();
        options.signal.throwIfAborted();

        const location = locationOf(metadata);
        const fields = fieldsOf(metadata);
        const other = metadata.other ?? [];
        const empty = !location && fields.length === 0 && other.length === 0;
        found = [
            (location || fields.length > 0) && el('ul', null, location && locationRow(location), fields.map(fieldRow)),
            other.length > 0 && everythingElse(other),
            empty && el('p', { class: 'leer' }, `${t('This picture contains no metadata')}.`),
        ].filter(Boolean);
        single.box.append(...found);
        single.summary.textContent = `${metadata.format}, ${metadata.width} × ${metadata.height}, ${megabytes(file.size)}`;
        form.querySelector('.fuss > .kit-note').textContent = metadata.onlyFirstStays
            ? t('The picture is saved again. The file contains several pictures; only the first one stays.')
            : t('The picture is saved again.');
        // Ohne Metadaten gibt es nichts zu entfernen.
        form.querySelector('.fuss').classList.toggle('leer', empty);
        return empty ? t('This picture contains no metadata') : t('Metadata read');
    }

    function reset() {
        for (const part of found)
            part.remove();
        found = [];
        saving = false;
        update();
    }

    async function strip() {
        // Richtig gesperrt verlöre der Knopf den Fokus, und die Tastatur finge wieder oben an.
        if (saving)
            return;
        const { file } = single;
        saving = true;
        update();
        const done = await single.work(t('Saving …'), t('Download without metadata'), async options => {
            const format = await formatOf(file);
            const answer = await send(`convert?to=${format}&stripMetadata=true`, file, options);
            const blob = await answer.blob();
            options.signal.throwIfAborted();
            await save(nameFor(file.name, format), blob);
        });
        if (done === null)
            return;
        saving = false;
        update();
        if (done)
            announce(t('Downloaded'));
    }

    function update() {
        download.setAttribute('aria-disabled', saving);
        download.textContent = saving ? t('Saving …') : t('Download without metadata');
    }
}

const locationOf = ({ latitude, longitude }) =>
    typeof latitude === 'number' && typeof longitude === 'number' ? `${latitude.toFixed(5)}, ${longitude.toFixed(5)}` : null;

function locationRow(location) {
    const row = el('li', { class: 'ort' }, el('div', { class: 'kit-text' }, el('strong', null, t('GPS location')), el('div', { id: 'location' }, location)));
    row.append(copyButton(() => location, { describedBy: 'location' }));
    return row;
}

const fieldsOf = ({ taken, camera, lens, exposure, software, artist, description }) => [
    [t('Date taken'), taken && dateOf(taken)], [t('Camera'), camera], [t('Lens'), lens], [t('Exposure'), exposure],
    ['Software', software], [t('Creator'), artist], [t('Description'), description],
].filter(([, value]) => value !== null && value !== undefined);

const fieldRow = ([title, value]) =>
    el('li', null, el('div', { class: 'kit-text' }, el('strong', null, title), el('div', { class: 'kit-note' }, el('bdi', null, value))));

const everythingElse = entries => el('details', null, el('summary', null, t('Everything else ({0})', entries.length)),
    el('dl', null, entries.map(({ name, value }) => el('div', null, el('dt', null, el('bdi', null, name)), el('dd', { class: 'kit-note' }, el('bdi', null, value))))));

/** So, wie es im Bild steht. Auf die Uhr des Browsers umgerechnet, stimmte die Uhrzeit nicht mehr. */
function dateOf(taken) {
    const time = new Date(`${taken.slice(0, 19)}Z`);
    if (Number.isNaN(time.getTime()))
        return taken;
    // Mit der Gegend des Nutzers, denn in London steht der Tag vor dem Monat.
    const place = navigator.languages.find(tag => tag.toLowerCase().startsWith(language)) ?? language;
    const show = options => new Intl.DateTimeFormat(place, { ...options, timeZone: 'UTC' }).format(time);
    const zone = taken.slice(19) === 'Z' ? '+00:00' : taken.slice(19);
    return `${show({ dateStyle: 'medium' })}, ${show({ timeStyle: 'short' })}${zone ? ` (UTC${zone})` : ''}`;
}
