import { on } from './_toolbox/v1/sdk.js';
import { dropZone, el, size } from './kit/kit.js';
import { createList } from './liste.js';
import { t, translatePage } from './texte.js';
import { createUploads } from './uploads.js';

translatePage();

const hint = el('span', null, t('or drag them here.'));
const load = createList(document.getElementById('dateien'), { loaded: showLimits });
const add = createUploads(document.getElementById('uploads'), { leave: () => zone.querySelector('button').focus(), completed: load });
const zone = dropZone({ label: t('Choose files'), hint, onFiles: add });
// Die eine Sache, für die diese Seite da ist.
zone.querySelector('button').classList.add('primary');
document.getElementById('ablage').append(zone);

document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible')
        load();
});
// Kommt sofort, und noch einmal bei der Rückkehr zu einer Seite, die unsichtbar weitergearbeitet hat.
on('navigate', load);

function showLimits({ usedBytes, maxUserBytes, maxFileBytes, days }) {
    const [file, used, all] = [limit(maxFileBytes), size(usedBytes), limit(maxUserBytes)];
    hint.textContent = `${t('or drag them here.')} ${days === 1
        ? t('Up to {0} per file, deleted after one day. Used: {1} of {2}.', file, used, all)
        : t('Up to {0} per file, deleted after {1} days. Used: {2} of {3}.', file, days, used, all)}`;
}

// Die Grenzen zählen in 1024er-Schritten; "1,1 GB" sähe aus wie ein Fehler.
function limit(bytes) {
    return bytes % 2 ** 30 === 0 ? `${bytes / 2 ** 30} GB` : `${Math.floor(bytes / 2 ** 20)} MB`;
}
