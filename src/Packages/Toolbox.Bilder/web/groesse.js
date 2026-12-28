// Die Unterseite "Größe": eine eigene Liste, die zusätzlich verkleinert.
import { createBatch } from './stapel.js';
import { t } from './texte.js';

const MAX_SIDE = 50_000;

export function createResizePage(form) {
    const { width, height, fit, format, strip } = form.elements;
    const isSide = text => /^\d*$/.test(text) && (text === '' || Number(text) >= 1 && Number(text) <= MAX_SIDE);
    const side = ({ name, value }) => value.trim() === '' ? '' : `&${name}=${value.trim()}`;

    createBatch(form, {
        title: t('Resizing pictures'),
        working: t('Resizing …'),
        notDone: (done, all, failed) => t('{0} of {1} done, {2} not resized', done, all, failed),
        withSize: true,
        // Zu lang für das Zielformat: Das behebt gerade eine andere Größe.
        retryAll: true,
        problem() {
            const sides = [width.value.trim(), height.value.trim()];
            if (fit.value === 'cover' && sides.includes(''))
                return t('Cropping needs a width and a height.');
            if (sides.every(text => text === ''))
                return t('Enter a width or a height.');
            return sides.every(isSide) ? null : t('Width and height must be between 1 and 50,000 pixels.');
        },
        query: kept => `to=${format.value === 'keep' ? kept : format.value}&stripMetadata=${strip.checked}${side(width)}${side(height)}&fit=${fit.value}`,
    });

    const explain = () => {
        for (const note of form.querySelectorAll('[data-fit]'))
            note.hidden = note.dataset.fit !== fit.value;
    };
    form.addEventListener('input', explain);
    explain();
}
