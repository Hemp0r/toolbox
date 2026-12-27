// Im Code und in index.html steht Englisch, hier die Übersetzung. Was fehlt, erscheint auf Englisch.
import { language } from './_toolbox/v1/sdk.js';

const GERMAN = {
    'Delete': 'Löschen',
    'Deleted': 'Gelöscht',
    'Deleted after 7 days unless you pin it.': 'Wird nach 7 Tagen gelöscht, außer du pinnst es an.',
    'expired': 'abgelaufen',
    'just now': 'gerade eben',
    'Load more': 'Mehr laden',
    'Loading …': 'Wird geladen …',
    'More': 'Mehr',
    'New snippet': 'Neues Snippet',
    'No snippets yet. Paste a text above and save it.': 'Noch keine Snippets. Füg oben einen Text ein und speichere ihn.',
    'Paste text here': 'Text hier einfügen',
    'Pin': 'Anpinnen',
    'pinned': 'angepinnt',
    'Really delete?': 'Wirklich löschen?',
    'Save': 'Speichern',
    'Saved': 'Gespeichert',
    'Saved snippets': 'Gespeicherte Snippets',
    'That did not work.': 'Das hat nicht geklappt.',
    'The module “Snippets” is not available. Nothing was deleted.': 'Das Modul „Snippets“ ist nicht verfügbar. Gelöscht wurde nichts.',
    'Title': 'Titel',
    'Unpin': 'Lösen',
    'Untitled': 'Ohne Titel',
    'yesterday': 'gestern',
    '{0} days ago': 'vor {0} Tagen',
    '{0} days left': 'noch {0} Tage',
    '{0} h ago': 'vor {0} Std.',
    '{0} h left': 'noch {0} Std.',
    '{0} min ago': 'vor {0} Min.',
    '{0} min left': 'noch {0} Min.',
    '{0} of {1} snippets visible': '{0} von {1} Snippets sichtbar',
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
    for (const name of ['placeholder', 'aria-label'])
        for (const element of document.querySelectorAll(`[${name}]`))
            element.setAttribute(name, t(element.getAttribute(name)));
    document.body.hidden = false;
}
