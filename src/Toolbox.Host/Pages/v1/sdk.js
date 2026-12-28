// Das SDK für die Webseite eines Moduls. Zum Vertrag gehört, was hier exportiert wird, siehe sdk.d.ts. Die Nachrichten dahinter
// dürfen sich ändern. Es ist Komfort und kein Schutz: Geprüft wird im Rahmen und im Kern.

const PROTOCOL = 1;

// Dieselbe Regel wie in der Toolbox: die erste Sprache des Browsers, die es gibt, sonst Englisch.
export const language = navigator.languages.map(tag => /^(en|de)(-|$)/i.exec(tag)?.[1].toLowerCase()).find(Boolean) ?? 'en';

export class ToolboxError extends Error {
    constructor({ status, detail, retryAfter }) {
        super(detail);
        this.name = 'ToolboxError';
        this.status = status;
        this.detail = detail;
        if (retryAfter !== undefined)
            this.retryAfter = retryAfter;
    }
}

const calls = new Map();
const handlers = { navigate: new Set(), theme: new Set() };
const last = {};
const registered = new Map();
let nextId = 1;
let nextBusy = 1;

const connected = new Promise((resolve, reject) => {
    if (window.parent === window) {
        reject(new ToolboxError({ status: 0, detail: language === 'de' ? 'Diese Seite geht nur innerhalb der Toolbox.' : 'This page only works inside Toolbox.' }));
        return;
    }
    window.addEventListener('message', function onPort({ source, data, ports }) {
        if (source !== window.parent || data?.toolbox !== 'port' || !ports[0])
            return;
        window.removeEventListener('message', onPort);
        ports[0].onmessage = receive;
        setHidden(data.hidden);
        emit('theme', data.theme);
        emit('navigate', data.path);
        window.addEventListener('pagehide', () => ports[0].postMessage({ id: nextId++, f: 'leaving', args: {} }));
        resolve({ port: ports[0], user: data.user });
    });
    window.parent.postMessage({ toolbox: 'hello', protocol: PROTOCOL }, '*');
});
// Wer das SDK nur lädt, soll keine Fehlermeldung bekommen.
connected.catch(() => { });

function emit(event, value) {
    last[event] = value;
    if (event === 'theme')
        for (const [name, color] of Object.entries(value.colors))
            document.documentElement.style.setProperty(`--toolbox-${name}`, color);
    for (const handler of handlers[event])
        handler(value);
}

function receive({ data }) {
    if (data.event === 'action') {
        runAction(data.value);
    } else if (data.event === 'hidden') {
        setHidden(data.value);
    } else if (data.event) {
        // Ein Ereignis, das eine neuere Toolbox kennt und dieses SDK nicht.
        if (Object.hasOwn(handlers, data.event))
            emit(data.event, data.value);
    } else if (data.progress) {
        calls.get(data.id)?.progress?.(...data.progress);
    } else {
        const call = calls.get(data.id);
        calls.delete(data.id);
        if (data.error)
            call?.reject(new ToolboxError(data.error));
        else
            call?.resolve(data.ok);
    }
}

const focusWindow = window.focus;
let hidden = false;
let focused = null;
// Chromium verlässt das Feld schon, bevor die Seite erfährt, dass sie unsichtbar ist.
window.addEventListener('focusin', ({ target }) => focused = target);

/**
 * Greift eine unsichtbare Seite nach der Tastatur, schließt die Toolbox sie. Damit das einem "focus()" nach dem Hochladen nicht passiert,
 * hat es solange keine Wirkung.
 */
function setHidden(now) {
    if (now === hidden)
        return;
    hidden = now;
    document.documentElement.inert = now;
    window.focus = now ? () => { } : focusWindow;
    // Zurück in das Feld, in dem der Nutzer war. In Chromium kommt die Tastatur etwas später als diese Nachricht.
    window.removeEventListener('focus', focusAgain);
    if (now)
        return;
    if (document.hasFocus())
        focusAgain();
    else
        window.addEventListener('focus', focusAgain, { once: true });
}

function focusAgain() {
    if (focused?.isConnected && document.activeElement === document.body)
        focused.focus({ preventScroll: true });
}

async function runAction({ id, run }) {
    try {
        await registered.get(id)?.();
    } finally {
        await call('done', { run });
    }
}

async function call(f, args = {}, { signal, progress, started } = {}) {
    const { port } = await connected;
    signal?.throwIfAborted();
    const id = nextId++;
    started?.(id);
    return new Promise((resolve, reject) => {
        const stop = () => {
            calls.delete(id);
            port.postMessage({ id: nextId++, f: 'abort', args: { call: id } });
            reject(signal.reason);
        };
        const settle = done => value => {
            signal?.removeEventListener('abort', stop);
            done(value);
        };
        calls.set(id, { resolve: settle(resolve), reject: settle(reject), progress });
        signal?.addEventListener('abort', stop, { once: true });
        try {
            port.postMessage({ id, f, args });
        } catch (error) {
            // Etwas darin lässt sich nicht übertragen, etwa eine Funktion.
            calls.get(id).reject(error);
            calls.delete(id);
        }
    });
}

/** Macht aus allem, was "fetch" kennt, etwas Übertragbares. Ein gewöhnliches Objekt wird JSON. */
async function encode(body, headers = {}) {
    if (body === undefined || body === null)
        return { headers };
    if (typeof body === 'string' || body instanceof Blob || body instanceof ArrayBuffer)
        return { body, headers };
    const typed = type => Object.keys(headers).some(name => name.toLowerCase() === 'content-type')
        ? headers : { ...headers, 'Content-Type': type };
    if (body instanceof FormData || body instanceof URLSearchParams) {
        const response = new Response(body);
        const type = response.headers.get('Content-Type');
        return { body: await response.arrayBuffer(), headers: typed(type) };
    }
    if (ArrayBuffer.isView(body))
        return { body: new Blob([body]), headers };
    return { body: JSON.stringify(body), headers: typed('application/json') };
}

const respond = ({ status, headers, body }) =>
    new Response([204, 205, 304].includes(status) ? null : body, { status, headers });

async function send(method, path, body, options = {}) {
    return respond(await call(
        'send', { method, path, ...await encode(body, options.headers) }, { signal: options.signal }));
}

export const api = {
    get: (path, options) => send('GET', path, undefined, options),
    delete: (path, options) => send('DELETE', path, undefined, options),
    post: (path, body, options) => send('POST', path, body, options),
    put: (path, body, options) => send('PUT', path, body, options),
    patch: (path, body, options) => send('PATCH', path, body, options),

    async upload(path, file, options = {}) {
        const encoded = await encode(file ?? '', options.headers);
        return respond(await call('upload', { method: options.method, path, ...encoded }, { signal: options.signal, progress: options.onProgress }));
    },

    async stream(path, options = {}) {
        let id;
        const { signal } = options;
        const answer = await call('stream', { path, headers: options.headers }, { signal, started: value => id = value });
        const { port } = await connected;
        const stop = () => port.postMessage({ id: nextId++, f: 'abort', args: { call: id } });
        const body = new ReadableStream({
            start(controller) {
                signal?.addEventListener('abort', () => {
                    stop();
                    controller.error(signal.reason);
                }, { once: true });
            },
            async pull(controller) {
                const { done, value } = await call('read', { call: id });
                if (done)
                    controller.close();
                else
                    controller.enqueue(value);
            },
            cancel: stop,
        }, { highWaterMark: 0 });
        return respond({ ...answer, body });
    },
};

export const file = path => call('file', { path });

export async function worker(path) {
    const url = URL.createObjectURL(new Blob([await file(path)], { type: 'text/javascript' }));
    const result = new Worker(url);
    const terminate = result.terminate.bind(result);
    // Erst jetzt: Früher freigegeben, scheitern in Safari spätere Zugriffe des Workers.
    result.terminate = () => {
        terminate();
        URL.revokeObjectURL(url);
    };
    return result;
}

export const user = connected.then(({ user }) => user);
user.catch(() => { });

export function on(event, handler) {
    if (!Object.hasOwn(handlers, event))
        throw new TypeError(`There is no event “${event}”.`);
    handlers[event].add(handler);
    if (event in last)
        queueMicrotask(() => handlers[event].has(handler) && handler(last[event]));
    return () => handlers[event].delete(handler);
}

export const navigate = (path, { replace = false } = {}) => call('navigate', { path, replace });

export const openLink = url => call('openLink', { url: String(url) });

export const storage = {
    get: key => call('getSetting', { key }),
    set: (key, value) => call('setSetting', { key, value }),
    remove: key => call('removeSetting', { key }),
};

export const draft = {
    get: () => call('getDraft'),
    set: text => call('setDraft', { text }),
};

export async function copy(text) {
    // Safari erlaubt es nur direkt im Klick. Deshalb bekommt der Browser sofort ein Versprechen auf den Text.
    const later = Promise.resolve(text).then(String);
    if (!hidden && navigator.clipboard?.write && window.ClipboardItem) {
        const blob = later.then(value => new Blob([value], { type: 'text/plain' }));
        // Lehnt der Browser schon vorher ab, wartet niemand mehr darauf.
        blob.catch(() => { });
        try {
            await navigator.clipboard.write([new ClipboardItem({ 'text/plain': blob })]);
            return;
        } catch {
            // Manche Browser kennen das, aber nicht mit einem Versprechen.
        }
    }
    await call('copy', { text: await later });
}

export async function save(name, data) {
    await call('save', { name, data: (await encode(data)).body ?? '' });
}

export const download = (path, name) => call('download', { path, name });

export function busy() {
    const token = nextBusy++;
    let over = false;
    call('busy', { token }).catch(() => { });
    return () => {
        if (over)
            return;
        over = true;
        call('idle', { token }).catch(() => { });
    };
}

export function announce(text) {
    const short = String(text).replace(/\s+/g, ' ').trim().slice(0, 200);
    if (short)
        call('announce', { text: short }).catch(() => { });
}

export const actions = {
    register(id, name, run) {
        registered.set(id, run);
        call('register', { id, name }).catch(error => {
            registered.delete(id);
            console.error(error);
        });
        return () => {
            if (registered.get(id) !== run)
                return;
            registered.delete(id);
            call('unregister', { id }).catch(() => { });
        };
    },
};
