// Die Unterseite "Verpixeln". Das Bild bleibt im Browser und nur, solange die Seite offen ist. Aus der Seite hinaus gehen allein die
// Anfragen und die fertige Datei: kein Entwurf, keine Einstellung, nichts in der Adresse.
import { announce, save } from './_toolbox/v1/sdk.js';
import { formatOf, nameFor } from './bild.js';
import { createSingle } from './einzeln.js';
import { createAreas } from './flaechen.js';
import { send } from './senden.js';
import { t } from './texte.js';

export function createRedactPage(form) {
    const canvas = form.querySelector('canvas');
    const [add, remove, download] = ['add', 'delete', 'download'].map(name => form.querySelector(`[name=${name}]`));
    const { mode } = form.elements;
    const kinds = form.querySelector('fieldset');
    let saving = false;

    const areas = createAreas(form.querySelector('svg'), { onChange: update, onProblem: text => single.explain(text), onEmpty: add });
    const single = createSingle(form, { loading: t('Loading …'), again: t('Load again'), load: show, reset });
    form.addEventListener('input', update);
    add.addEventListener('click', areas.add);
    remove.addEventListener('click', areas.removeChosen);
    download.addEventListener('click', redact);
    update();
    return {
        forget() {
            single.forget();
            form.reset();
            update();
        },
    };

    /** Klein und ohne Metadaten. Der Server liest auch Formate, die der Browser nicht kennt. */
    async function show(file, options) {
        const answer = await send('convert?to=jpeg&stripMetadata=true&width=1600&height=1600&fit=inside', file, options);
        let picture;
        try {
            picture = await createImageBitmap(await answer.blob());
        } catch {
            throw Object.assign(new Error(), { status: 500, detail: t('The browser cannot show the preview.') });
        }
        // Inzwischen ein anderes gewählt: Dann darf dieses nicht mehr erscheinen.
        if (!options.signal.aborted) {
            [canvas.width, canvas.height] = [picture.width, picture.height];
            canvas.getContext('2d').drawImage(picture, 0, 0);
        }
        picture.close();
        options.signal.throwIfAborted();
        return t('Picture loaded');
    }

    function reset() {
        // Ausgeblendet stünde das Bild sonst noch im Speicher der Seite.
        canvas.width = canvas.height = 0;
        saving = false;
        areas.locked = false;
        areas.clear();
    }

    async function redact() {
        // Richtig gesperrt verlöre der Knopf den Fokus, und die Tastatur finge wieder oben an.
        if (saving)
            return;
        // Eine Stelle, die noch unter dem Finger ist, kommt nicht mit in die Datei. Dann darf sie auch nicht so aussehen.
        areas.drop();
        const { file } = single;
        const kind = mode.value;
        // Erst danach zeichnet "locked" alles neu.
        saving = true;
        areas.locked = true;
        const done = await single.work(t('Processing …'), t('Download'), async options => {
            const format = await formatOf(file);
            const answer = await send(`redact?to=${format}&mode=${kind}&areas=${areas.text}`, file, options);
            const blob = await answer.blob();
            options.signal.throwIfAborted();
            await save(nameFor(file.name, format, kind === 'pixelate' ? t('-pixelated') : t('-redacted')), blob);
        });
        if (done === null)
            return;
        saving = false;
        areas.locked = false;
        if (done)
            announce(t('Downloaded'));
    }

    function update() {
        remove.hidden = areas.chosen === 0;
        remove.textContent = t('Delete area {0}', areas.chosen);
        form.querySelector('svg').classList.toggle('verpixeln', mode.value === 'pixelate');
        kinds.disabled = saving;
        download.disabled = areas.count === 0;
        download.setAttribute('aria-disabled', saving);
        download.textContent = saving ? t('Processing …') : t('Download');
    }
}
