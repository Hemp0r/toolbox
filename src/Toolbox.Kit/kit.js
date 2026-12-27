// Baukasten für die Webseite eines Moduls. Das Paket nimmt eine eigene Kopie im Ordner "kit" neben seiner Seite mit, siehe
// docs/modul-vertrag.md. Das SDK ist dieselbe Datei, die auch die Seite selbst lädt.
import * as sdk from '../_toolbox/v1/sdk.js';

const texts = sdk.language === 'de' ? {
    failed: 'Das hat nicht geklappt.', copy: 'Kopieren', copied: 'Kopiert', copyAgain: 'Noch einmal kopieren',
    textToCopy: 'Text zum Kopieren', cancel: 'Abbrechen',
    byte: 'Byte', bytes: 'Byte', percent: value => `${value} %`,
} : {
    failed: 'That did not work.', copy: 'Copy', copied: 'Copied', copyAgain: 'Copy again', textToCopy: 'Text to copy', cancel: 'Cancel',
    byte: 'byte', bytes: 'bytes', percent: value => `${value}%`,
};

/** Baut ein Element. Text bleibt immer Text, "on…" ist eine Funktion, null und false fallen weg. */
export function el(tag, attributes, ...children) {
    const element = document.createElement(tag);
    for (const [name, value] of Object.entries(attributes ?? {})) {
        if (value === null || value === undefined || value === false)
            continue;
        if (/^on/i.test(name)) {
            if (typeof value !== 'function')
                throw new TypeError(`“${name}” needs a function.`);
            element.addEventListener(name.slice(2).toLowerCase(), value);
        } else {
            element.setAttribute(name, value === true ? '' : value);
        }
    }
    element.append(...children.flat(Infinity).filter(child => child !== null && child !== undefined && child !== false));
    return element;
}

/** Eine Meldung zum Einfügen. Vorleser bekommen sie sofort. */
export function message(text, { error = false } = {}) {
    sdk.announce(text);
    return el('p', { class: error ? 'kit-message error' : 'kit-message' }, String(text));
}

const textOf = error => error?.detail ?? texts.failed;

/** Sperrt den Knopf, solange "run" läuft. Gesperrte verlieren den Fokus, danach bekommt er ihn zurück. */
async function whileDisabled(button, run) {
    const focused = document.activeElement === button;
    button.disabled = true;
    try {
        await run();
    } finally {
        button.disabled = false;
        if (focused && document.activeElement === document.body)
            button.focus({ preventScroll: true });
    }
}

/**
 * Kopiert, was "read" liefert. Klappt es nicht, erscheinen der Text und ein zweiter Knopf: Dann ist der Text schon da, und
 * auch strenge Browser erlauben es. "describedBy" ist die id des Textes, der sagt, worum es geht.
 */
export function copyButton(read, { label = texts.copy, copy = sdk.copy, describedBy } = {}) {
    const box = el('span', { class: 'kit-copy' });
    const first = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': describedBy, onclick: start }, label);
    box.append(first);
    return box;

    function start() {
        reset();
        return whileDisabled(first, copyFirst);
    }

    async function copyFirst() {
        const text = Promise.resolve().then(read);
        // Beide warten auf denselben Text; scheitert er, meldet ihn die zweite Stelle.
        text.catch(() => { });
        try {
            // Ohne vorher zu warten, sonst zählt der Klick in Safari nicht mehr.
            await copy(text);
            done(first, label);
        } catch {
            try {
                offer(await text);
            } catch (error) {
                box.append(message(textOf(error), { error: true }));
            }
        }
    }

    function offer(text) {
        const field = el('textarea', { readonly: true, rows: 4 });
        field.value = text;
        const again = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': describedBy, onclick: async () => {
            try {
                await copy(text);
                reset();
                first.focus();
                done(first, label);
            } catch {
                field.focus();
                field.select();
            }
        } }, texts.copyAgain);
        box.classList.add('open');
        box.append(el('label', { class: 'kit-field' }, texts.textToCopy, field), again);
        field.focus();
        field.select();
    }

    function reset() {
        box.classList.remove('open');
        box.replaceChildren(first);
    }
}

function done(button, label) {
    sdk.announce(texts.copied);
    button.textContent = texts.copied;
    setTimeout(() => button.textContent = label, 2000);
}

/** Fragt an Ort und Stelle nach. Der Fokus springt auf "Cancel", damit zweimal Enter nichts löscht. */
export function confirmButton(label, question, run, { describedBy } = {}) {
    const box = el('span', { class: 'kit-confirm' });
    const button = el('button', { type: 'button', class: 'kit-button danger', 'aria-describedby': describedBy, onclick: ask }, label);
    box.append(button);
    return box;

    function ask() {
        const cancel = el('button', { type: 'button', class: 'kit-button', 'aria-describedby': describedBy, onclick: back }, texts.cancel);
        box.replaceChildren(el('span', {
            class: 'kit-confirm', role: 'group', 'aria-label': question,
            onkeydown: event => event.key === 'Escape' && back(),
        }, el('span', null, question), el('button', {
            type: 'button', class: 'kit-button danger', 'aria-describedby': describedBy, onclick: confirm,
        }, label), cancel));
        cancel.focus();
    }

    function back() {
        box.replaceChildren(button);
        button.focus();
    }

    async function confirm() {
        back();
        await whileDisabled(button, async () => {
            try {
                await run();
            } catch (error) {
                box.append(message(textOf(error), { error: true }));
            }
        });
    }
}

/** 1536 → "1.5 KB", auf Deutsch "1,5 KB". Wie FileSize.cs in der Toolbox. */
export function size(bytes) {
    if (bytes < 1000)
        return `${bytes} ${bytes === 1 ? texts.byte : texts.bytes}`;
    // Die Grenzen liegen so, dass nie "1000 KB" dasteht.
    const [unit, name] = bytes < 999_950 ? [1e3, 'KB'] : bytes < 999_950_000 ? [1e6, 'MB'] : [1e9, 'GB'];
    return `${new Intl.NumberFormat(sdk.language, { maximumFractionDigits: 1, useGrouping: false }).format(bytes / unit)} ${name}`;
}

/**
 * Reiter für die Unterseiten eines Moduls: entries = [{ path, label }]. Der aktive folgt "navigate", auch bei "Zurück" und beim Öffnen.
 * Den Inhalt darunter wechselt die Seite selbst, mit on('navigate', …).
 */
export function tabs(entries, { label }) {
    const plain = path => path.replace(/[?#].*$/s, '').replace(/^\/+|\/+$/g, '');
    // Knöpfe, denn ein Link führte im Rahmen auf eine Datei des Pakets und nicht auf die Unterseite.
    const buttons = entries.map(({ path, label }) => el('button', {
        type: 'button', onclick: () => sdk.navigate(plain(path)).catch(console.error),
    }, label));
    let before = null;
    sdk.on('navigate', now => {
        const active = entries.findIndex(({ path }) => encodeURI(plain(path)) === plain(now));
        buttons.forEach((button, index) => index === active
            ? button.setAttribute('aria-current', 'page') : button.removeAttribute('aria-current'));
        // Der Fokus bleibt auf dem Reiter, also hört man den Wechsel nur so. Beim Öffnen liest der Vorleser ohnehin die Seite.
        if (before !== null && before !== active && active >= 0)
            sdk.announce(entries[active].label);
        before = active;
    });
    return el('nav', { class: 'kit-tabs', 'aria-label': label }, buttons);
}

/**
 * Ein Fortschrittsbalken mit Text. set(done, total) geht auch rückwärts, total null heißt: unbekannt. finish(text) ersetzt den Balken durch
 * den Text, auch nach einem Fehler oder Abbruch. Danach ändert nichts mehr etwas, ein neuer Versuch bekommt einen neuen Balken.
 */
export function progress(label) {
    const number = el('span', null);
    const fill = el('span', null);
    const track = el('div', { role: 'progressbar', 'aria-label': label, 'aria-valuemin': 0, 'aria-valuemax': 100 }, fill);
    const element = el('div', { class: 'kit-progress' }, el('div', null, el('bdi', null, label), number), track);
    let finished = false;
    let announced = 0;
    return { element, set, finish };

    function set(done, total) {
        if (finished)
            return;
        if (total === null || total === undefined) {
            number.textContent = '';
            fill.style.width = '';
            track.removeAttribute('aria-valuenow');
            return;
        }
        // Abgerundet, damit 100 erst dasteht, wenn wirklich alles da ist.
        const percent = total > 0 ? Math.floor(100 * Math.min(1, Math.max(0, done / total))) : 100;
        const text = texts.percent(percent);
        number.textContent = ` ${text}`;
        fill.style.width = `${percent}%`;
        track.setAttribute('aria-valuenow', percent);
        // In Schritten, sonst redet der Vorleser ununterbrochen. Das Ende meldet "finish". Die Zahl zuerst: Lange Namen schneidet die Toolbox ab.
        const step = Math.floor(percent / 25);
        if (step > announced && percent < 100) {
            announced = step;
            sdk.announce(`${text}, ${label}`);
        }
    }

    function finish(text) {
        if (finished)
            return;
        finished = true;
        element.replaceChildren(String(text));
        sdk.announce(text);
    }
}
