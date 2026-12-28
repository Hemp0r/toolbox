import { navigate, on } from './_toolbox/v1/sdk.js';
import { tabs } from './kit/kit.js';
import { createPasswordPage } from './passwort.js';
import { createQrPage } from './qr.js';
import { t, translatePage } from './texte.js';

translatePage();

const pages = new Map([
    ['', { form: document.getElementById('qr'), create: createQrPage }],
    ['passwort', { form: document.getElementById('passwort'), create: createPasswordPage }],
]);
for (const page of pages.values()) {
    page.form.addEventListener('submit', event => event.preventDefault());
    Object.assign(page, page.create(page.form));
}

document.body.prepend(tabs([{ path: '', label: t('QR code') }, { path: 'passwort', label: t('Password') }], { label: t('Tools') }));

let shown = null;
on('navigate', path => {
    const page = pages.get(path.replace(/[?#].*$/s, '').replace(/\/+$/, ''));
    if (!page) {
        navigate('', { replace: true }).catch(console.error);
        return;
    }
    if (page === shown)
        return;
    // Wer die Unterseite verlässt, lässt nichts zurück, auch nicht unsichtbar.
    if (shown) {
        shown.form.hidden = true;
        shown.close();
        shown.form.reset();
    }
    shown = page;
    page.open();
    page.form.hidden = false;
});
