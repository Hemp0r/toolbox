// Im Code und in index.html steht Englisch, hier die Übersetzung. Was fehlt, erscheint auf Englisch.
import { language } from './_toolbox/v1/sdk.js';

const GERMAN = {
    'Cancel': 'Abbrechen',
    'Choose files': 'Dateien auswählen',
    'Delete': 'Löschen',
    'Deleted': 'Gelöscht',
    'Download': 'Herunterladen',
    'expired': 'abgelaufen',
    'just now': 'gerade eben',
    'Loading …': 'Wird geladen …',
    'No files yet.': 'Noch keine Dateien.',
    'or drag them here.': 'oder hierher ziehen.',
    'Really delete?': 'Wirklich löschen?',
    'Remove': 'Entfernen',
    'Retry': 'Erneut versuchen',
    'Store files': 'Dateien ablegen',
    'Stored files': 'Abgelegte Dateien',
    'That did not work.': 'Das hat nicht geklappt.',
    'The file cannot be read. Is it a folder, or has it changed in the meantime?': 'Die Datei lässt sich nicht lesen. Ist es ein Ordner, oder wurde sie inzwischen geändert?',
    'The module “Files” is not available. Nothing was deleted.': 'Das Modul „Dateien“ ist nicht verfügbar. Gelöscht wurde nichts.',
    'The module “Files” is not available. Once it is back, “Retry” continues.': 'Das Modul „Dateien“ ist nicht verfügbar. Sobald es wieder da ist, geht es mit „Erneut versuchen“ weiter.',
    'The reverse proxy does not let parts of 20 MB through (client_max_body_size).': 'Der Reverse Proxy lässt keine Teile von 20 MB durch (client_max_body_size).',
    'Toolbox cannot be reached right now.': 'Die Toolbox ist gerade nicht erreichbar.',
    'Up to {0} per file, deleted after one day. Used: {1} of {2}.': 'Bis {0} je Datei, nach einem Tag gelöscht. Belegt: {1} von {2}.',
    'Up to {0} per file, deleted after {1} days. Used: {2} of {3}.': 'Bis {0} je Datei, nach {1} Tagen gelöscht. Belegt: {2} von {3}.',
    'Uploads': 'Uploads',
    'yesterday': 'gestern',
    'Your sign-in has expired. Sign in in a new tab, then click “Retry” here. It continues where it stopped.': 'Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier auf „Erneut versuchen“. Es geht an derselben Stelle weiter.',
    '{0} days ago': 'vor {0} Tagen',
    '{0} days left': 'noch {0} Tage',
    '{0} h ago': 'vor {0} Std.',
    '{0} h left': 'noch {0} Std.',
    '{0} min ago': 'vor {0} Min.',
    '{0} min left': 'noch {0} Min.',
    '{0} of {1}, {2}%': '{0} von {1}, {2} %',
    '{0} uploaded': '{0} hochgeladen',
    '{0}, waiting': '{0}, wartet',
};

/** Für {0} usw. stehen danach die Werte. */
export function t(english, ...values) {
    const text = language === 'de' ? GERMAN[english] ?? english : english;
    return text.replace(/\{(\d+)\}/g, (_, index) => values[index]);
}

/** Übersetzt, was in index.html steht, und zeigt die Seite erst dann. */
export function translatePage() {
    document.documentElement.lang = language;
    for (const element of document.querySelectorAll('[data-t]'))
        element.textContent = t(element.textContent);
    for (const element of document.querySelectorAll('[aria-label]'))
        element.setAttribute('aria-label', t(element.getAttribute('aria-label')));
    document.body.hidden = false;
}
