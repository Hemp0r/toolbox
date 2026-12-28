// Die Unterseite "Konvertieren".
import { createBatch } from './stapel.js';
import { t } from './texte.js';

export function createConvertPage(form) {
    createBatch(form, {
        title: t('Converting pictures'),
        working: t('Converting …'),
        notDone: (done, all, failed) => t('{0} of {1} done, {2} not converted', done, all, failed),
        query: () => `to=${form.elements.format.value}&stripMetadata=${form.elements.strip.checked}`,
    });
}
