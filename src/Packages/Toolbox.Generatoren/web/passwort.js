// Passwörter und Passphrasen. Nichts davon verlässt diese Seite, außer der Nutzer kopiert es.
import { announce, file } from './_toolbox/v1/sdk.js';
import { copyButton, message } from './kit/kit.js';
import { t } from './texte.js';
import { LIMITS, passphrase, password, words } from './wuerfeln.js';

function ratingOf(bits) {
    return bits < 60 ? t('Too weak for anything important.')
        : bits < 80 ? t('Good for online accounts.')
            : t('Strong, also for encryption.');
}

let list = null;

/** Erst bei der ersten Passphrase geladen. Klappt es nicht, versucht es die nächste noch einmal. */
function loadWords() {
    list ??= file('worte/de-7776-v1.txt').then(data => words(new TextDecoder().decode(data)));
    list.catch(() => list = null);
    return list;
}

/**
 * Eine Zahl, deren Wert immer in den Grenzen liegt. Beim Tippen zählt sie, sobald sie passt; erst beim Verlassen des Feldes wird sie
 * zurechtgerückt, sonst ließe sich keine 30 eingeben.
 */
function numberIn(field, [min, max], changed) {
    [field.min, field.max] = [min, max];
    let value = Number(field.defaultValue);
    const typed = () => field.value === '' ? null : Number(field.value);
    const set = next => {
        const different = next !== value;
        value = next;
        if (different)
            changed();
        return different;
    };
    field.addEventListener('input', () => {
        const now = typed();
        if (now !== null && now >= min && now <= max)
            set(Math.trunc(now));
    });
    field.addEventListener('change', settle);
    return { get value() { return value; }, settle, reset: () => value = Number(field.defaultValue) };

    /** Liefert, ob sich die Zahl dabei geändert hat. */
    function settle() {
        const next = Math.trunc(Math.min(max, Math.max(min, typed() ?? value)));
        field.value = next;
        return set(next);
    }
}

export function createPasswordPage(form) {
    const find = selector => form.querySelector(selector);
    const [place, strength, problem, buttons] = ['.erzeugt', '.staerke', '.fehler', '.kit-buttons'].map(find);
    const fields = form.elements;
    const groups = [...fields.group];
    const length = numberIn(fields.namedItem('length'), LIMITS.length, renew);
    const count = numberIn(fields.words, LIMITS.words, renew);
    let secret = '';
    // Ob der Knopf schon ein Passwort hergegeben hat. Danach gehört er zu diesem: Er zeigt „Kopiert“ oder den Text zum Kopieren.
    let given;
    let copy = newCopyButton();
    // Das wievielte es ist: Das erste Mal wartet eine Passphrase auf die Wörter.
    let number = 0;
    buttons.append(copy);

    // Verließe schon das Drücken das Zahlenfeld, würde das Passwort länger oder kürzer, der Knopf rutschte weg, und das Loslassen
    // träfe ihn nicht mehr. Deshalb zählt die Zahl hier erst mit dem Klick, aber vor dem Knopf selbst.
    buttons.addEventListener('mousedown', event => {
        if (event.target.closest('button') && document.activeElement?.type === 'number')
            event.preventDefault();
    });
    buttons.addEventListener('click', event => {
        if (document.activeElement?.type !== 'number')
            return;
        const old = given && copy.contains(event.target);
        if (!(document.activeElement === fields.words ? count : length).settle() || !old)
            return;
        // Der angeklickte Knopf kopierte noch das alte Passwort. Der Klick gilt dem, was jetzt dasteht.
        event.stopPropagation();
        replaceCopyButton();
        copy.querySelector('button').click();
    }, true);
    find('#neu').addEventListener('click', renew);
    form.addEventListener('change', ({ target }) => {
        if (target.type !== 'number')
            renew();
    });

    return {
        open: generate,
        close() {
            number++;
            length.reset();
            count.reset();
            show(null);
        },
    };

    function newCopyButton() {
        given = false;
        return copyButton(() => {
            given = true;
            return secret;
        }, { label: t('Copy') });
    }

    function replaceCopyButton() {
        const next = newCopyButton();
        copy.replaceWith(next);
        copy = next;
    }

    async function renew() {
        if (await generate())
            announce(t('New password'));
    }

    async function generate() {
        const mine = ++number;
        const kind = fields.art.value;
        for (const group of form.querySelectorAll('.felder'))
            group.hidden = group.dataset.kind !== kind;
        const chosen = groups.filter(({ checked }) => checked);
        // Die letzte bleibt an, sonst gäbe es keine Zeichen mehr.
        for (const group of groups)
            group.disabled = chosen.length === 1 && group.checked;
        try {
            // Nur mit den Wörtern warten: Ein Passwort muss schon dastehen, wenn ein Klick aus dem Feld auf „Kopieren“ geht.
            const made = kind === 'passphrase'
                ? passphrase({
                    list: await loadWords(), count: count.value, separator: fields.separator.value,
                    capitalize: fields.capitalize.checked, digit: fields.digit.checked,
                })
                : password({ length: length.value, groups: chosen.map(({ value }) => value), avoidAmbiguous: fields.avoidAmbiguous.checked });
            if (mine !== number)
                return false;
            show(made);
            return true;
        } catch (error) {
            if (mine === number)
                show(null, error.detail ?? t('That did not work.'));
            return false;
        }
    }

    function show(made, error = null) {
        secret = made?.text ?? '';
        place.textContent = secret;
        strength.textContent = made ? `${t('{0} bits.', made.bits)} ${ratingOf(made.bits)}` : '';
        place.hidden = strength.hidden = !made;
        problem.replaceChildren(...error ? [message(error, { error: true })] : []);
        // Ein unbenutzter Knopf bleibt: Vielleicht wird er gerade angeklickt.
        if (given)
            replaceCopyButton();
        copy.hidden = !made;
    }
}
