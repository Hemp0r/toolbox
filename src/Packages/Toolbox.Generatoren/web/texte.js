// Im Code und in index.html steht Englisch, hier die Übersetzung. Was fehlt, erscheint auf Englisch.
import { language } from './_toolbox/v1/sdk.js';

const GERMAN = {
    'Address': 'Adresse',
    'Capitalized words': 'Große Anfangsbuchstaben',
    'Characters': 'Zeichen',
    'Company': 'Firma',
    'Contact': 'Kontakt',
    'Content': 'Inhalt',
    'Copy': 'Kopieren',
    'Created in the browser, nothing is transmitted.': 'Entsteht im Browser, nichts wird übertragen.',
    'Created on the server, nothing is stored there.': 'Entsteht auf dem Server, dort wird nichts gespeichert.',
    'Digits': 'Ziffern',
    'Email': 'E-Mail',
    'Encryption': 'Verschlüsselung',
    'Enter a name.': 'Gib einen Namen ein.',
    'Enter a text.': 'Gib einen Text ein.',
    'Enter an address.': 'Gib eine Adresse ein.',
    'Enter the name of the Wi-Fi.': 'Gib den Namen des WLANs ein.',
    'Enter the password. If the Wi-Fi has none, choose “None”.': 'Gib das Passwort ein. Hat das WLAN keins, wähle „Keine“.',
    'Good for online accounts.': 'Gut für Konten im Internet.',
    'Hyphen (-)': 'Bindestrich (-)',
    'Kind': 'Art',
    'Leave out easily confused characters': 'Verwechselbare Zeichen weglassen',
    'Length': 'Länge',
    'Lowercase letters': 'Kleinbuchstaben',
    'Name of the Wi-Fi': 'Name des WLANs',
    'New': 'Neu',
    'New password': 'Neues Passwort',
    'None': 'Keine',
    'Password': 'Passwort',
    'Period (.)': 'Punkt (.)',
    'Phone': 'Telefon',
    'Preview of the QR code': 'Vorschau des QR-Codes',
    'QR code': 'QR-Code',
    'Save as PNG': 'Als PNG speichern',
    'Save as SVG': 'Als SVG speichern',
    'Saving did not work. Reload the page and try again.': 'Das Speichern hat nicht geklappt. Lade die Seite neu und versuch es noch einmal.',
    'Separator': 'Trennzeichen',
    'Space': 'Leerzeichen',
    'Strong, also for encryption.': 'Stark, auch für Verschlüsselung.',
    'Symbols': 'Sonderzeichen',
    'That did not work.': 'Das hat nicht geklappt.',
    'The Wi-Fi is hidden': 'Das WLAN ist versteckt',
    'Too weak for anything important.': 'Für Wichtiges zu schwach.',
    'toolbox.example.com': 'toolbox.example.com',
    'Tools': 'Werkzeuge',
    'Try again': 'Noch einmal versuchen',
    'Underscore (_)': 'Unterstrich (_)',
    'Uppercase letters': 'Großbuchstaben',
    'Visibility': 'Sichtbarkeit',
    'Wi-Fi': 'WLAN',
    'Wi-Fi “{0}” with a password': 'WLAN „{0}“ mit Passwort',
    'Wi-Fi “{0}” with a password, hidden': 'WLAN „{0}“ mit Passwort, versteckt',
    'Wi-Fi “{0}” without a password': 'WLAN „{0}“ ohne Passwort',
    'Wi-Fi “{0}” without a password, hidden': 'WLAN „{0}“ ohne Passwort, versteckt',
    'With a digit': 'Mit einer Ziffer',
    'Words': 'Wörter',
    '{0} bits.': '{0} Bit.',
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
