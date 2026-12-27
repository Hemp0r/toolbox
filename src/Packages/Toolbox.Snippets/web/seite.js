import { announce, api, draft } from './_toolbox/v1/sdk.js';
import { el } from './kit/kit.js';
import { merge, preview, sorted } from './liste.js';
import { t, translatePage } from './texte.js';
import { createRow, failure } from './zeile.js';

translatePage();

const STEP = 50;
// So viele gibt die API höchstens auf einmal her.
const PAGE_SIZE = 200;

const field = document.getElementById('neu');
const problem = document.getElementById('fehler');
const box = document.querySelector('.kasten');
const status = document.getElementById('stand');
const list = document.getElementById('liste');
const more = document.querySelector('.weitere');

const rows = new Map();
let items = null;
let shown = STEP;
let opened = null;
let failed = false;
// Welches Laden das neueste ist, und wie oft sich die Liste hier geändert hat. Beides kann eine Antwort überholen, die noch
// unterwegs ist.
let loads = 0;
let changes = 0;
let saving = false;

// ---- Neues Snippet

let drafts = 0;
let draftRefused = false;

// Vor der ersten Eingabe abgefragt, sonst überschriebe sie den alten Entwurf.
draft.get().then(text => {
    // Wer inzwischen schon tippt, verliert keins von beiden.
    if (text)
        setText(field.value ? `${text}\n\n${field.value}` : text);
}).catch(() => { });
field.addEventListener('input', keepDraft);
document.getElementById('speichern').addEventListener('click', save);

function setText(text) {
    field.value = text;
    keepDraft();
}

async function keepDraft() {
    const mine = ++drafts;
    let error = null;
    await draft.set(field.value).catch(reason => error = reason);
    if (mine !== drafts || !error && !draftRefused || error && draftRefused)
        return;
    draftRefused = error !== null;
    showFailure(error);
}

function showFailure(error) {
    problem.replaceChildren(...error ? [failure(error)] : []);
}

async function save() {
    const text = field.value;
    if (saving || !text.trim())
        return;
    saving = true;
    try {
        const saved = await (await api.post('', text, { headers: { 'Content-Type': 'text/plain' } })).json();
        showFailure(null);
        // Was inzwischen getippt wurde, bleibt.
        if (field.value === text)
            setText('');
        changes++;
        announce(t('Saved'));
        if (items === null) {
            await load();
            return;
        }
        // Ein Laden zwischendurch kann es schon mitgebracht haben.
        items = [{ ...saved, preview: preview(saved.content) }, ...items.filter(({ id }) => id !== saved.id)];
        render();
    } catch (error) {
        showFailure(error);
    } finally {
        saving = false;
    }
}

// ---- Liste

const page = {
    toggle(id) {
        rows.get(opened)?.open(false);
        opened = opened === id ? null : id;
        rows.get(opened)?.open(true);
    },

    changed(item) {
        changes++;
        // Ist die Zeile inzwischen weg, gibt es nichts mehr zu ändern.
        items = items.map(old => old.id === item.id ? item : old);
        render();
    },

    removed(id) {
        // Der Knopf mit dem Fokus ist gleich weg; sonst finge die Tastatur wieder ganz oben an. Wer inzwischen woanders
        // ist, bleibt dort.
        const active = document.activeElement;
        const lost = active === document.body || rows.get(id)?.element.contains(active);
        changes++;
        items = items.filter(item => item.id !== id);
        render();
        announce(t('Deleted'));
        if (lost)
            box.focus({ preventScroll: true });
    },
};

document.getElementById('weitere').addEventListener('click', () => {
    shown += STEP;
    render();
    announce(t('{0} of {1} snippets visible', Math.min(shown, items.length), items.length));
    if (more.hidden)
        box.focus({ preventScroll: true });
});

// Holt still nach, was andere Geräte inzwischen geschickt haben. Fehler meldet erst die nächste Aktion des Nutzers; bis
// dahin bleibt die Liste, wie sie ist.
document.addEventListener('visibilitychange', () => {
    // Beim ersten Mal läuft das Laden noch.
    if (document.visibilityState === 'visible' && (items !== null || failed))
        read().catch(() => { });
});

await load();

async function load() {
    try {
        await read();
    } catch (error) {
        failed = true;
        status.replaceChildren(failure(error));
    }
}

async function read() {
    const mine = ++loads;
    let fresh;
    let before;
    do {
        before = changes;
        try {
            fresh = await readAll();
        } catch (error) {
            if (mine !== loads)
                return;
            throw error;
        }
        if (mine !== loads)
            return;
        // Hier wurde inzwischen gespeichert, geändert oder gelöscht: Die Antwort weiß davon vielleicht nichts.
    } while (before !== changes);

    const inUse = new Set([opened, document.activeElement?.closest('.zeile')?.dataset.id]);
    items = merge(items ?? [], fresh, inUse);
    for (const [index, { id }] of sorted(items).entries())
        if (inUse.has(id))
            shown = Math.max(shown, index + 1);
    failed = false;
    keepPlace(render);
}

// Immer alle, höchstens 1000 Vorschauen: Die API sortiert nur nach Alter, und Angepinnte sind meist die ältesten. "Load
// more" zeigt nur mehr davon.
async function readAll() {
    const all = [];
    let answer;
    let number = 0;
    do {
        answer = await (await api.get(`?page=${++number}&pageSize=${PAGE_SIZE}`)).json();
        all.push(...answer.items);
    } while (number * PAGE_SIZE < answer.total);
    return all;
}

function render() {
    const visible = sorted(items).slice(0, shown).map(item => {
        const row = rows.get(item.id);
        if (row)
            row.update(item);
        else
            rows.set(item.id, createRow(item, page));
        return rows.get(item.id).element;
    });
    const known = new Set(items.map(({ id }) => id));
    for (const id of rows.keys())
        if (!known.has(id))
            rows.delete(id);
    if (!known.has(opened))
        opened = null;
    arrange(visible);
    more.hidden = items.length <= shown;
    status.replaceChildren(...items.length === 0
        ? [el('p', { class: 'leer' }, t('No snippets yet. Paste a text above and save it.'))] : []);
}

// Die Zeile mit dem Fokus bleibt liegen, und die anderen ordnen sich um sie herum: Beim Verschieben verlöre sie ihn.
function arrange(wanted) {
    const keep = new Set(wanted);
    for (const row of [...list.children])
        if (!keep.has(row))
            row.remove();
    const fixed = Math.max(0, wanted.indexOf(document.activeElement?.closest('.zeile')));
    if (wanted.length > 0 && wanted[fixed].parentNode !== list)
        list.prepend(wanted[fixed]);
    for (let i = fixed - 1; i >= 0; i--)
        if (wanted[i].nextSibling !== wanted[i + 1])
            wanted[i + 1].before(wanted[i]);
    for (let i = fixed + 1; i < wanted.length; i++)
        if (wanted[i - 1].nextSibling !== wanted[i])
            wanted[i - 1].after(wanted[i]);
}

// Rückt nach dem Austauschen die oberste noch vorhandene Zeile wieder an ihre Stelle.
function keepPlace(change) {
    const visible = [...document.querySelectorAll('.neu, .zeile')]
        .map(element => ({ element, box: element.getBoundingClientRect() }))
        .filter(({ box }) => box.bottom > 0 && box.top < innerHeight);
    change();
    const anchor = visible.find(({ element }) => element.isConnected);
    if (anchor)
        scrollBy(0, anchor.element.getBoundingClientRect().top - anchor.box.top);
}
