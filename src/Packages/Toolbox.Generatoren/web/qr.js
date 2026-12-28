// QR-Codes. Das Backend erzeugt sie, dieselbe Stelle wie für KI-Agenten.
import { api, save } from './_toolbox/v1/sdk.js';
import { el, message } from './kit/kit.js';
import { t } from './texte.js';

// So lange nach dem letzten Zeichen, damit nicht jedes eine Anfrage auslöst.
const PAUSE = 250;

const FIELDS = { address: ['address'], wifi: ['network', 'password'], contact: ['name', 'phone', 'email', 'company'], text: ['text'] };

const blank = text => text.trim() === '';

function missingIn({ kind, address, network, password, open, name, text }) {
    switch (kind) {
        case 'address': return blank(address) && t('Enter an address.');
        case 'wifi': return !network ? t('Enter the name of the Wi-Fi.')
            : !open && !password && t('Enter the password. If the Wi-Fi has none, choose “None”.');
        case 'contact': return blank(name) && t('Enter a name.');
        default: return blank(text) && t('Enter a text.');
    }
}

/** Was unter dem Code steht. Das WLAN-Passwort gehört nur in den Code. */
function summaryOf({ kind, network, open, hidden, name, phone, email, company }, content) {
    if (kind === 'contact')
        return [name, phone, email, company].filter(part => !blank(part)).map(part => part.trim()).join(', ');
    if (kind !== 'wifi')
        return content;
    if (open)
        return hidden ? t('Wi-Fi “{0}” without a password, hidden', network) : t('Wi-Fi “{0}” without a password', network);
    return hidden ? t('Wi-Fi “{0}” with a password, hidden', network) : t('Wi-Fi “{0}” with a password', network);
}

export function createQrPage(form) {
    const find = selector => form.querySelector(selector);
    const [result, image, summary, missing, problem, buttons] =
        ['.ergebnis', '.code', '.inhalt', '.hinweis', '.fehler', '.kit-buttons'].map(find);
    const fields = form.elements;
    image.alt = t('Preview of the QR code');

    // Die Eingaben, um die es gerade geht: { request, controller, answer }, null, solange etwas fehlt. "answer" gibt es, sobald gefragt ist.
    let current = null;
    let timer;

    form.addEventListener('input', ({ target }) => change(target.matches('[type=radio], [type=checkbox]') ? 0 : PAUSE));
    find('#png').addEventListener('click', () => saveAs(
        ({ png }) => ['qr-code.png', Uint8Array.from(atob(png), character => character.charCodeAt(0))]));
    find('#svg').addEventListener('click', () => saveAs(({ svg }) => ['qr-code.svg', svg]));

    return { open: () => change(0), close: () => { stop(); show({}); } };

    function read() {
        const kind = fields.kind.value;
        const request = { kind };
        for (const name of FIELDS[kind])
            request[name] = fields[name].value;
        if (kind === 'wifi')
            Object.assign(request, { open: fields.open.value === 'open', hidden: fields.invisible.checked });
        return request;
    }

    function stop() {
        clearTimeout(timer);
        current?.controller.abort();
        current = null;
    }

    function change(pause) {
        stop();
        const request = read();
        for (const group of form.querySelectorAll('.felder'))
            group.hidden = group.dataset.kind !== request.kind;
        fields.password.parentElement.hidden = request.open === true;
        const lacking = missingIn(request);
        if (lacking) {
            show({ lacking });
            return;
        }
        current = { request, controller: new AbortController() };
        missing.hidden = true;
        // Bis zur Antwort steht noch der alte Code da, sonst flackerte die Seite bei jedem Zeichen.
        result.classList.add('veraltet');
        timer = setTimeout(load, pause);
    }

    /** Fragt für die jetzigen Eingaben genau einmal und liefert den Code, sonst null. */
    function load() {
        clearTimeout(timer);
        return current && (current.answer ??= ask(current));
    }

    async function ask(mine) {
        try {
            const code = await (await api.post('qr', mine.request, { signal: mine.controller.signal })).json();
            if (mine !== current)
                return null;
            show({ code, text: summaryOf(mine.request, code.content) });
            return code;
        } catch (error) {
            if (mine === current)
                show({ error: error.detail ?? t('That did not work.'), again: error.status !== 400 });
            return null;
        }
    }

    async function saveAs(fileOf) {
        let mine;
        let code;
        // Wer inzwischen weitertippt, bekommt den Code zu dem, was jetzt dasteht.
        do {
            mine = current;
            code = await load();
        } while (mine !== current);
        if (!code)
            return;
        // Die Meldung vom letzten Versuch gilt nicht mehr. Scheitert auch dieser, liest ein Vorleser sie so noch einmal.
        explain(null);
        try {
            await save(...fileOf(code));
        } catch {
            if (mine === current)
                explain(t('Saving did not work. Reload the page and try again.'));
        }
    }

    function show({ code = null, text = '', lacking = null, error = null, again = false }) {
        // Dieser Knopf mit dem Fokus verschwindet gleich; sonst finge die Tastatur wieder ganz oben an.
        const lost = problem.contains(document.activeElement) || !code && buttons.contains(document.activeElement);
        result.classList.remove('veraltet');
        result.hidden = buttons.hidden = !code;
        if (code)
            image.src = `data:image/svg+xml,${encodeURIComponent(code.svg)}`;
        else
            image.removeAttribute('src');
        summary.textContent = text;
        missing.hidden = !lacking;
        missing.textContent = lacking || '';
        explain(error, again);
        if (lost)
            (problem.querySelector('button') ?? find(code ? '#png' : '.felder:not([hidden]) :is(input, textarea)')).focus();
    }

    function explain(error, again = false) {
        // Beim Weitertippen nicht bei jeder Pause noch einmal vorlesen.
        if (error && !again && problem.textContent === error)
            return;
        problem.replaceChildren(...error ? [message(error, { error: true })] : [],
            ...again ? [el('button', { type: 'button', class: 'kit-button', onclick: () => change(0) }, t('Try again'))] : []);
    }
}
