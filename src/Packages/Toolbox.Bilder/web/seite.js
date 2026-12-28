import { navigate, on } from './_toolbox/v1/sdk.js';
import { tabs } from './kit/kit.js';
import { createResizePage } from './groesse.js';
import { createMetadataPage } from './metadaten.js';
import { t, translatePage } from './texte.js';
import { createConvertPage } from './umwandeln.js';
import { createRedactPage } from './verpixeln.js';

translatePage();

const pages = new Map([
    ['', { id: 'convert', label: t('Convert'), create: createConvertPage }],
    ['groesse', { id: 'resize', label: t('Size'), create: createResizePage }],
    ['verpixeln', { id: 'redact', label: t('Pixelate'), create: createRedactPage }],
    ['metadaten', { id: 'metadata', label: t('Metadata'), create: createMetadataPage }],
]);
for (const page of pages.values()) {
    page.form = document.getElementById(page.id);
    // Was eine Seite vergisst, wenn der Nutzer sie verlässt. Die Listen bleiben.
    page.forget = page.create(page.form)?.forget ?? (() => { });
}

const nav = tabs([...pages].map(([path, { label }]) => ({ path, label })), { label: t('Tools') });
// Ein Klick auf den aktiven Reiter soll nichts ändern. Sonst sähe er unten aus wie eine Rückkehr.
nav.addEventListener('click', event => event.target.closest('[aria-current]') && event.stopPropagation(), { capture: true });
document.body.prepend(nav);

let shown = null;
on('navigate', path => {
    const page = pages.get(path.replace(/[?#].*$/s, '').replace(/\/+$/, ''));
    if (!page) {
        navigate('', { replace: true }).catch(console.error);
        return;
    }
    // Auch bei derselben: Dann war der Nutzer woanders, und die Seite lief nur wegen einer Liste weiter.
    shown?.forget();
    if (shown)
        shown.form.hidden = true;
    shown = page;
    page.form.hidden = false;
});
