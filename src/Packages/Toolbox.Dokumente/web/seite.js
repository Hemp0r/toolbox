import { navigate, on } from './_toolbox/v1/sdk.js';
import { tabs } from './kit/kit.js';
import { createMetadataPage } from './metadaten.js';
import { createPdfPage } from './pdf.js';
import { t, translatePage } from './texte.js';

translatePage();

const pages = new Map([['', document.getElementById('pdf')], ['metadaten', document.getElementById('metadaten')]]);
createPdfPage(pages.get(''));
createMetadataPage(pages.get('metadaten'));

document.body.prepend(tabs([{ path: '', label: 'PDF' }, { path: 'metadaten', label: t('Metadata') }], { label: t('Tools') }));

// Wer nur die Unterseite wechselt, behält seine Dateien. Beim Verlassen des Moduls schließt die Toolbox die ganze Seite.
on('navigate', path => {
    const page = pages.get(path.replace(/[?#].*$/s, '').replace(/\/+$/, ''));
    if (!page) {
        navigate('', { replace: true }).catch(console.error);
        return;
    }
    for (const section of pages.values())
        section.hidden = section !== page;
});
