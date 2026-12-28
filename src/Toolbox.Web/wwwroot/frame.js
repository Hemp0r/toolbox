// Der Rahmen um die Webseite eines Moduls. Sie läuft in einem iframe ohne eigene Herkunft, hat also weder die Sitzung noch
// Zugriff hierauf. Was sie braucht, erbittet das SDK über einen eigenen Kanal, und hier wird es ausgeführt, mit der Sitzung des
// Nutzers. Das SDK schützt nichts, denn das Modul kann ihm jede Nachricht unterschieben: Was hier nicht geprüft wird, ist nicht
// geprüft. Dateien und Antworten bleiben in JavaScript, nur Bedienung und Meldungen gehen an Blazor.

const PROTOCOL = 1;
const MAX_BODY = 30_000_000;
const MAX_REQUESTS = 32;
const MAX_STREAMS = 4;
const MAX_DOWNLOADS = 10;
const MAX_STORAGE = 64 * 1024;
const MAX_DRAFT = 1024 * 1024;
const MAX_ACTIONS = 10;
const ACTION_TIME = 30_000;
// Bis die Antwort beginnt, vergehen höchstens 90 Sekunden, dazu kommt das Wecken des Moduls.
const DOWNLOAD_STARTS = 180_000;
// So viele warten höchstens darauf. Beginnt der älteste dann immer noch nicht, bricht ihn Chromium ab.
const MAX_STARTING = 20;
// So lange braucht der Weg zur Anmeldung höchstens. Ist die Seite dann noch da, wollte der Nutzer bleiben.
const LEAVES_WITHIN = 10_000;
// So oft wird nachgesehen, ob eine unsichtbare Seite die Tastatur hat. Niemand tippt schneller.
const GUARD_EVERY = 10;
// So lange nach dem Verschwinden weiß die Seite vielleicht noch nichts davon.
const HIDING = 200;
const FOCUS_EVERY = 20;
const FOCUS_TRIES = 100;
const DRAFTS = 'toolbox-modul-entwuerfe';
const ANSWER_HEADERS = ['Content-Type', 'Content-Disposition', 'Content-Language', 'ETag', 'Last-Modified', 'Retry-After'];

/** Warum eine Nachricht nicht ausgeführt wird. Status 0: keine Verbindung. */
class Refusal extends Error {
    constructor(status, detail, retryAfter) {
        super(detail);
        Object.assign(this, { status, detail, retryAfter });
    }
}

/**
 * Löst einen Pfad auf und gibt ihn nur zurück, wenn er unter "base" bleibt. Geprüft wird das Ergebnis und nicht die Eingabe:
 * Der Browser wirft Zeichen weg, liest "\" als "/" und löst "%2e%2e" auf.
 */
export function resolve(base, path) {
    if (typeof path !== 'string' || path.length > 2000)
        throw new Refusal(400, toolbox.say('The path is not a text or is too long.', 'Der Pfad ist kein Text oder zu lang.'));
    let url;
    try {
        url = new URL(path, location.origin + base);
    } catch {
        throw new Refusal(400, toolbox.say('The path is invalid.', 'Der Pfad ist ungültig.'));
    }
    const outside = new Refusal(400, toolbox.say('The path leads out of the module. It starts without a slash.', 'Der Pfad führt aus dem Modul hinaus. Er beginnt ohne Schrägstrich.'));
    if (url.origin !== location.origin || url.username || url.password || !url.pathname.startsWith(base))
        throw outside;
    // Manche Proxys lösen auch "%2f" auf, manche mehrmals. Dann würde aus "..%2f" doch noch ein Weg hinaus.
    let decoded = url.pathname;
    for (let i = 0; ; i++) {
        if (decoded.split(/[/\\]/).some(part => part === '.' || part === '..'))
            throw outside;
        let next;
        try {
            next = decodeURIComponent(decoded);
        } catch {
            // "100%25" ist nach dem ersten Mal fertig, "%zz" war nie richtig.
            if (i > 0)
                break;
            throw new Refusal(400, toolbox.say('The path is invalid.', 'Der Pfad ist ungültig.'));
        }
        if (next === decoded)
            break;
        if (i === 5)
            throw outside;
        decoded = next;
    }
    return url.pathname + url.search;
}

// Entwürfe überstehen einen Seitenwechsel. Der Schlüssel nennt auch den Nutzer.
const drafts = new Map();
try {
    for (const [key, text] of JSON.parse(sessionStorage.getItem(DRAFTS) ?? '[]'))
        drafts.set(key, text);
    sessionStorage.removeItem(DRAFTS);
} catch {
    // Der Browser verbietet das Speichern, dann gibt es auch keine Entwürfe.
}

/** Hebt die Entwürfe über die Anmeldung hinweg auf. false: das ging nicht, also besser hierbleiben. */
export function holdDrafts() {
    if (drafts.size === 0)
        return true;
    try {
        sessionStorage.setItem(DRAFTS, JSON.stringify([...drafts]));
        return true;
    } catch {
        return false;
    }
}

export function clearDrafts() {
    drafts.clear();
    try {
        sessionStorage.removeItem(DRAFTS);
    } catch {
        // Wie oben.
    }
}

// In jedem beginnt gerade ein Download, der älteste zuerst.
let starting = [];

// Alle Seiten mit laufender Arbeit, auch unsichtbare.
const working = new Set();

function keepTab(event) {
    event.preventDefault();
    // Ältere Browser kennen nur das.
    event.returnValue = true;
}

/** Solange irgendwo etwas läuft, fragt der Browser vor dem Schließen des Tabs nach. */
function setWorking(frame, busy) {
    if (busy)
        working.add(frame);
    else
        working.delete(frame);
    if (working.size > 0)
        window.addEventListener('beforeunload', keepTab);
    else
        window.removeEventListener('beforeunload', keepTab);
}

// Unsichtbare Seiten und was geschieht, wenn eine nach der Tastatur greift. Weder "hidden" noch "inert" hindern sie daran, und dann läse
// sie mit, was der Nutzer woanders tippt.
const hiddenFrames = new Map();
// Wer die Tastatur zuletzt zu Recht hatte.
let holder = null;
let guarding = 0;

function guard() {
    const active = document.activeElement;
    const grabbed = hiddenFrames.get(active);
    if (grabbed)
        grabbed();
    // Die Seite selbst zählt nicht: Greift ein Modul nur kurz zu und lässt wieder los, ist die Tastatur danach dort.
    else if (active !== document.body)
        holder = active;
}

/** Zwischen den Rahmen zweier Module gibt es kein Ereignis dafür, deshalb die Uhr. */
function setGuarded(iframe, grabbed) {
    if (grabbed)
        hiddenFrames.set(iframe, grabbed);
    else
        hiddenFrames.delete(iframe);
    clearInterval(guarding);
    window.removeEventListener('blur', guard);
    if (hiddenFrames.size === 0)
        return;
    guarding = setInterval(guard, GUARD_EVERY);
    window.addEventListener('blur', guard);
}

function giveKeyboardBack() {
    window.focus();
    if (!holder?.isConnected || holder.closest('[inert]'))
        return;
    if (holder.tagName === 'IFRAME')
        focusFrame(holder);
    else
        holder.focus({ preventScroll: true });
}

/**
 * Gibt der Seite im iframe die Tastatur. Nicht mit "iframe.focus()": Danach nennt "activeElement" ihn auch dann noch, wenn sich längst
 * ein anderer die Tastatur geholt hat, und "guard" sähe es nicht.
 */
function focusFrame(iframe) {
    iframe.blur();
    iframe.contentWindow.focus();
}

// Kommt die Tastatur anders in einen iframe, etwa über einen Vorleser.
document.addEventListener('focusin', ({ target }) => target.tagName === 'IFRAME' && focusFrame(target));

export function showDialog(dialog) {
    // An ein Element gibt der Browser den Fokus danach selbst zurück, an die Seite in einem iframe nicht.
    const before = document.activeElement;
    if (before?.tagName === 'IFRAME')
        dialog.addEventListener('close', () => before.isConnected && !before.closest('[inert]') && focusFrame(before), { once: true });
    dialog.showModal();
}

export const closeDialog = dialog => dialog.close();

const isText = max => value => typeof value === 'string' && value.length <= max;
const isName = max => value => typeof value === 'string' && value.trim() !== '' && value.length <= max && !/[\p{Cc}\u2028\u2029]/u.test(value);
const isNumber = value => Number.isSafeInteger(value);
const isBody = value => typeof value === 'string' || value instanceof Blob || value instanceof ArrayBuffer;
const optional = check => value => value === undefined || check(value);
const isHeaders = value => typeof value === 'object' && value !== null
    && Object.entries(value).every(([name, text]) => /^(content-type|accept)$/i.test(name) && isName(500)(text));
const sizeOf = body => typeof body === 'string' ? new Blob([body]).size : body?.size ?? body?.byteLength ?? 0;

/**
 * Beginnt, für diesen iframe zu antworten, und lädt erst dann seine Seite, sonst ginge deren erste Nachricht verloren.
 * @param page Id, Url, UserId, UserName und Roles aus der API, dazu Path: die Unterseite.
 * @returns Damit steuert Blazor den Rahmen.
 */
export function attach(iframe, blazor, page) {
    const api = `/api/${page.id}/`;
    const root = `/m/${page.id}/`;
    const storageKey = `toolbox-modul:${page.userId}:${page.id}`;
    const draftKey = `${page.userId}\n${page.id}`;
    let files = page.url.slice(0, page.url.lastIndexOf('/') + 1);
    let path = page.path;
    let port = null;
    let asking = null;
    let linkOpen = false;
    let hidden = false;
    let hiddenSince = 0;
    const busy = new Set();
    let running = 0;
    let preparing = 0;
    const waiting = [];
    const calls = new Map();
    const streams = new Map();
    const actions = new Map();
    const runs = new Map();
    let nextRun = 1;

    // An diesem Browser hat sich inzwischen jemand anderes angemeldet.
    for (const key of drafts.keys())
        if (!key.startsWith(`${page.userId}\n`))
            drafts.delete(key);

    /** Wartet auf einen freien Platz. */
    async function withSlot(signal, work) {
        if (running >= MAX_REQUESTS)
            await new Promise((free, stop) => {
                waiting.push(free);
                signal.addEventListener('abort', () => {
                    const index = waiting.indexOf(free);
                    if (index >= 0)
                        waiting.splice(index, 1);
                    stop(signal.reason);
                });
            });
        else
            running++;
        try {
            signal.throwIfAborted();
            return await work();
        } finally {
            // Der Platz geht direkt weiter, sonst drängte sich jemand dazwischen.
            const next = waiting.shift();
            if (next)
                next();
            else
                running--;
        }
    }

    /** Auch das Modul selbst kann mit 401 antworten. Zu Ende ist die Sitzung nur, wenn die Toolbox es sagt. */
    async function checkSession() {
        asking ??= (async () => {
            if ((await fetch('/api/me', { cache: 'no-store' })).status !== 401)
                return false;
            const problem = await blazor.invokeMethodAsync('SignInAsync');
            if (problem)
                throw new Refusal(401, problem);
            // Der Browser verlässt die Seite schon. Läuft noch etwas, fragt er vorher, und der Nutzer darf bleiben.
            await new Promise(stayed => working.size > 0 && setTimeout(stayed, LEAVES_WITHIN));
            throw new Refusal(401, toolbox.say('Your sign-in has expired. Sign in in a new tab, then try again here.', 'Deine Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und versuche es hier noch einmal.'));
        })().finally(() => asking = null);
        await asking;
    }

    function prepare(args) {
        if (sizeOf(args.body) > MAX_BODY)
            throw new Refusal(413, toolbox.say('The request is too large, the limit is 30 MB.', 'Die Anfrage ist zu groß, erlaubt sind 30 MB.'));
        return { target: resolve(api, args.path), headers: { 'Accept-Language': toolbox.language, ...args.headers, 'Toolbox-Page': page.userId } };
    }

    async function send(args, signal) {
        const { target, headers } = prepare(args);
        const response = await fetch(target, {
            method: args.method, headers, body: args.body, signal, redirect: 'manual', cache: 'no-store',
        });
        // Der Kern lässt schon keine durch. Hier zählt es doppelt, denn dahinter kämen fremde Daten.
        if (response.type === 'opaqueredirect')
            throw new Refusal(502, toolbox.say('The module wanted to redirect. This is not possible on its website.', 'Das Modul wollte weiterleiten. Auf seiner Webseite geht das nicht.'));
        if (response.status === 401)
            await checkSession();
        if (!response.ok)
            throw failure(response.status, name => response.headers.get(name), await response.text());
        return response;
    }

    function failure(status, header, text) {
        let detail = null;
        if (header('Content-Type')?.startsWith('application/problem+json'))
            try {
                detail = JSON.parse(text).detail;
            } catch {
                // Dann nur der Status.
            }
        const seconds = Number(header('Retry-After') ?? NaN);
        return new Refusal(
            status, typeof detail === 'string' ? detail : toolbox.say(`The module answers with ${status}.`, `Das Modul antwortet mit ${status}.`),
            Number.isFinite(seconds) ? seconds : undefined);
    }

    const answer = (status, header, body) => ({
        status, body,
        headers: ANSWER_HEADERS.map(name => [name, header(name)]).filter(([, value]) => value !== null),
    });

    // Nicht "fetch": das meldet beim Hochladen keinen Fortschritt.
    function upload(args, signal, progress) {
        const { target, headers } = prepare(args);
        return new Promise((done, fail) => {
            const request = new XMLHttpRequest();
            let reported = -Infinity;
            request.upload.onprogress = event => {
                if (event.loaded < event.total && event.timeStamp - reported < 100)
                    return;
                reported = event.timeStamp;
                progress([event.loaded, event.total]);
            };
            // Lehnt der Kern ab, bevor alles oben ist, kommt in WebKit statt seiner Antwort nur ein Abbruch an.
            request.onerror = () => checkSession().then(() => fail(new TypeError('No connection')), fail);
            request.onabort = () => fail(signal.reason);
            request.onload = async () => {
                try {
                    const header = name => request.getResponseHeader(name);
                    if (request.responseURL !== location.origin + target)
                        throw new Refusal(502, toolbox.say('The module wanted to redirect. This is not possible on its website.', 'Das Modul wollte weiterleiten. Auf seiner Webseite geht das nicht.'));
                    if (request.status === 401)
                        await checkSession();
                    if (request.status < 200 || request.status > 299)
                        throw failure(request.status, header, new TextDecoder().decode(request.response));
                    done(answer(request.status, header, request.response));
                } catch (error) {
                    fail(error);
                }
            };
            signal.addEventListener('abort', () => request.abort());
            request.open(args.method ?? 'POST', target);
            request.responseType = 'arraybuffer';
            for (const [name, value] of Object.entries(headers))
                request.setRequestHeader(name, value);
            request.send(args.body);
        });
    }

    async function stream(args, signal, _, id) {
        if (streams.size >= MAX_STREAMS)
            throw new Refusal(429, toolbox.say(`At most ${MAX_STREAMS} streamed answers at the same time.`,
                `Höchstens ${MAX_STREAMS} fortlaufende Antworten zugleich.`));
        streams.set(id, null);
        const end = () => streams.delete(id);
        signal.addEventListener('abort', end);
        try {
            const response = await send({ ...args, method: 'GET' }, signal);
            streams.set(id, response.body.getReader());
            return answer(response.status, name => response.headers.get(name), null);
        } catch (error) {
            end();
            throw error;
        }
    }

    /** Erst auf Nachfrage, sonst sammelte sich hier alles, was das Modul nicht schnell genug liest. */
    async function read({ call }) {
        const reader = streams.get(call);
        if (!reader)
            throw new Refusal(400, toolbox.say('This answer no longer exists.', 'Diese Antwort gibt es nicht mehr.'));
        try {
            const { done, value } = await reader.read();
            if (done)
                finish(call);
            return { done, value };
        } catch {
            finish(call);
            throw new Refusal(0, toolbox.say('The answer broke off.', 'Die Antwort brach ab.'));
        }
    }

    function finish(call) {
        streams.delete(call);
        calls.delete(call);
    }

    async function file(args, signal) {
        for (let again = false; ; again = true) {
            const response = await fetch(resolve(files, args.path), { signal, credentials: 'omit', redirect: 'manual' });
            if (response.ok)
                return response.arrayBuffer();
            // Nach 8 Stunden braucht dieselbe offene Seite ein neues Ticket.
            const renewed = again ? null : await fetch(`/api/modules/${page.id}/page`, { signal, cache: 'no-store' });
            if (renewed?.status === 401)
                await checkSession();
            const now = renewed?.ok ? await renewed.json() : null;
            if (now?.version !== page.version)
                throw new Refusal(404, toolbox.say('This file does not exist in the package.', 'Diese Datei gibt es im Paket nicht.'));
            files = now.url.slice(0, now.url.lastIndexOf('/') + 1);
        }
    }

    const notVisible = () => new Refusal(409, toolbox.say('The page is not visible right now.', 'Die Seite ist gerade nicht zu sehen.'));

    /** Was in die Seite eingreift, auf der der Nutzer gerade ist. */
    const onlyVisible = run => (args, signal) => {
        if (hidden)
            throw notVisible();
        return run(args, signal);
    };

    async function setBusy(change) {
        const before = busy.size > 0;
        change();
        const now = busy.size > 0;
        if (now === before)
            return;
        setWorking(busy, now);
        await blazor.invokeMethodAsync('SetBusy', now);
    }

    async function navigate(args) {
        if (args.path.includes('#'))
            throw new Refusal(400, toolbox.say('A subpage has no “#”.', 'Eine Unterseite hat kein „#“.'));
        const target = resolve(root, args.path);
        const relative = target.slice(root.length);
        // Blazor weiß es etwas früher, wenn der Nutzer gerade wegklickt.
        if (relative !== path && !await blazor.invokeMethodAsync('Navigate', relative, args.replace ?? false))
            throw notVisible();
    }

    async function openLink({ url }) {
        let link;
        try {
            link = new URL(url);
        } catch {
            throw new Refusal(400, toolbox.say('This is not a complete address.', 'Das ist keine vollständige Adresse.'));
        }
        if (link.protocol !== 'https:' && link.protocol !== 'http:' || link.username || link.password || link.href.length > 2000)
            throw new Refusal(400, toolbox.say('Only addresses with http and https are allowed, without a user name.', 'Erlaubt sind nur Adressen mit http und https, ohne Nutzernamen.'));
        if (linkOpen)
            throw new Refusal(409, toolbox.say('An address is already open.', 'Es ist schon eine Adresse offen.'));
        linkOpen = true;
        try {
            // "href" schreibt Umlaute im Namen als "xn--…", so fallen nachgemachte Adressen auf.
            const opened = await blazor.invokeMethodAsync('OpenLinkAsync', link.href);
            if (opened === null)
                throw notVisible();
            return opened;
        } finally {
            linkOpen = false;
        }
    }

    // Jedes Mal neu gelesen, denn ein zweiter Tab ändert sie auch. Als Liste, weil ein Schlüssel auch "__proto__" heißen kann.
    function settings(change) {
        try {
            const all = new Map(JSON.parse(localStorage.getItem(storageKey) ?? '[]'));
            if (!change)
                return all;
            change(all);
            const text = JSON.stringify([...all]);
            if (sizeOf(text) > MAX_STORAGE)
                throw new Refusal(413, toolbox.say('The settings of a module may be at most 64 KB in total.', 'Die Einstellungen eines Moduls dürfen zusammen höchstens 64 KB groß sein.'));
            localStorage.setItem(storageKey, text);
        } catch (error) {
            throw error instanceof Refusal ? error : new Refusal(507, toolbox.say('The browser does not store anything here.', 'Der Browser speichert hier nichts.'));
        }
    }

    async function copy({ text }) {
        try {
            await navigator.clipboard.writeText(text);
        } catch {
            throw new Refusal(403, toolbox.say('The browser did not allow copying.', 'Der Browser hat das Kopieren nicht erlaubt.'));
        }
    }

    function save({ name, data }) {
        const link = document.createElement('a');
        // Nie mit dem Typ des Moduls: Safari bietet auch „Anzeigen“ an, und HTML liefe dann unter der Adresse der Toolbox.
        link.href = URL.createObjectURL(new Blob([data], { type: 'application/octet-stream' }));
        link.download = name;
        link.click();
        setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
    }

    /**
     * Der Browser lädt selbst, so liegt auch 1 GB nie im Speicher. Kopfzeilen kann er dabei nicht mitgeben, deshalb wird hier vorher
     * gefragt, wer angemeldet ist.
     */
    async function download({ path: file, name }, signal) {
        const target = resolve(api, file);
        if (preparing >= MAX_DOWNLOADS)
            throw new Refusal(429, toolbox.say(`At most ${MAX_DOWNLOADS} downloads can start at the same time.`,
                `Höchstens ${MAX_DOWNLOADS} Downloads können zugleich beginnen.`));
        preparing++;
        try {
            await checkUser(signal);
        } finally {
            preparing--;
        }
        if (hidden)
            throw notVisible();
        // Aus einem eigenen iframe: Leitet das Modul zu einer fremden Adresse um, zeigt der Browser sie dort, wo der Link steht. In der
        // Toolbox selbst wäre sie damit verlassen, einem iframe verbietet es die CSP ("frame-src").
        const start = document.createElement('iframe');
        start.hidden = true;
        document.body.append(start);
        starting.push(start);
        if (starting.length > MAX_STARTING)
            starting.shift().remove();
        const link = start.contentDocument.createElement('a');
        link.href = location.origin + target;
        link.download = name ?? '';
        start.contentDocument.body.append(link);
        link.click();
        setTimeout(() => {
            start.remove();
            starting = starting.filter(other => other !== start);
        }, DOWNLOAD_STARTS);
    }

    async function checkUser(signal) {
        const me = await fetch('/api/me', { signal, cache: 'no-store' });
        if (me.status === 401)
            await checkSession();
        if (!me.ok)
            throw failure(me.status, header => me.headers.get(header), await me.text());
        if ((await me.json()).id !== page.userId)
            throw new Refusal(409, toolbox.say('Someone else is signed in to this browser now. Reload the page.', 'In diesem Browser ist jetzt jemand anderes angemeldet. Lade die Seite neu.'));
        signal.throwIfAborted();
    }

    const showActions = () => blazor.invokeMethodAsync('ShowActions', [...actions].map(([id, name]) => ({ id, name })));

    async function register({ id, name }) {
        if (!actions.has(id) && actions.size >= MAX_ACTIONS)
            throw new Refusal(400, toolbox.say(`A module may offer at most ${MAX_ACTIONS} actions.`,
                `Ein Modul darf höchstens ${MAX_ACTIONS} Aktionen anbieten.`));
        actions.set(id, name.trim());
        await showActions();
    }

    const request = {
        method: value => ['GET', 'POST', 'PATCH', 'PUT', 'DELETE'].includes(value),
        path: isText(2000), headers: optional(isHeaders), body: optional(isBody),
    };

    // Nur das gibt es, und jedes Feld wird geprüft. Ein Feld, das hier fehlt, ist ein Fehler.
    const functions = {
        send: [request, (args, signal) => withSlot(signal, async () => {
            const response = await send(args, signal);
            return answer(response.status, name => response.headers.get(name), await response.arrayBuffer());
        })],
        upload: [{ method: optional(value => value === 'POST' || value === 'PUT'), path: isText(2000), headers: optional(isHeaders), body: isBody },
            (args, signal, progress) => withSlot(signal, () => upload(args, signal, progress))],
        stream: [{ path: isText(2000), headers: optional(isHeaders) }, stream],
        read: [{ call: isNumber }, read],
        file: [{ path: isText(2000) }, (args, signal) => withSlot(signal, () => file(args, signal))],
        navigate: [{ path: isText(1000), replace: optional(value => typeof value === 'boolean') }, onlyVisible(navigate)],
        openLink: [{ url: isText(2000) }, onlyVisible(openLink)],
        getSetting: [{ key: isText(200) }, ({ key }) => settings().get(key)],
        setSetting: [{ key: isText(200), value: value => value !== undefined }, ({ key, value }) => settings(all => all.set(key, value))],
        removeSetting: [{ key: isText(200) }, ({ key }) => settings(all => all.delete(key))],
        getDraft: [{}, () => drafts.get(draftKey) ?? ''],
        setDraft: [{ text: value => typeof value === 'string' }, ({ text }) => {
            if (sizeOf(text) > MAX_DRAFT)
                throw new Refusal(413, toolbox.say('A draft may be at most 1 MB.', 'Ein Entwurf darf höchstens 1 MB groß sein.'));
            if (text === '')
                drafts.delete(draftKey);
            else
                drafts.set(draftKey, text);
        }],
        copy: [{ text: value => typeof value === 'string' }, onlyVisible(copy)],
        save: [{ name: isName(200), data: isBody }, save],
        download: [{ path: isText(2000), name: optional(isName(200)) }, onlyVisible(download)],
        announce: [{ text: isName(200) }, ({ text }) => blazor.invokeMethodAsync('Announce', text)],
        register: [{ id: isName(40), name: isName(40) }, register],
        unregister: [{ id: isName(40) }, async ({ id }) => {
            if (actions.delete(id))
                await showActions();
        }],
        busy: [{ token: isNumber }, ({ token }) => setBusy(() => busy.add(token))],
        idle: [{ token: isNumber }, ({ token }) => setBusy(() => busy.delete(token))],
        done: [{ run: isNumber }, ({ run }) => runs.get(run)?.()],
    };

    async function onMessage({ data }) {
        const mine = port;
        const id = data?.id;
        if (!isNumber(id) || typeof data.f !== 'string' || typeof data.args !== 'object' || data.args === null)
            return;
        if (data.f === 'abort') {
            calls.get(data.args.call)?.abort(new DOMException('Aborted', 'AbortError'));
            finish(data.args.call);
            return;
        }
        // Die Seite lädt sich neu oder geht woandershin. Was dann kommt, meldet sich vielleicht nie wieder, also arbeitet hier nichts mehr.
        if (data.f === 'leaving') {
            disconnect();
            return;
        }
        const call = new AbortController();
        const reply = message => mine === port && port.postMessage({ id, ...message });
        try {
            if (!Object.hasOwn(functions, data.f))
                throw new Refusal(501, toolbox.say(`This Toolbox does not know the function “${data.f.slice(0, 40)}”.`, `Die Funktion „${data.f.slice(0, 40)}“ kennt diese Toolbox nicht.`));
            if (calls.has(id))
                throw new Refusal(400, toolbox.say('This number is already taken.', 'Diese Nummer ist schon vergeben.'));
            const [fields, run] = functions[data.f];
            for (const name of new Set([...Object.keys(fields), ...Object.keys(data.args)]))
                if (!Object.hasOwn(fields, name) || !fields[name](data.args[name]))
                    throw new Refusal(400, toolbox.say(`The value “${name.slice(0, 40)}” does not fit “${data.f}”.`, `Die Angabe „${name.slice(0, 40)}“ passt nicht zu „${data.f}“.`));
            calls.set(id, call);
            const ok = await run(data.args, call.signal, progress => reply({ progress }), id);
            reply({ ok });
        } catch (error) {
            if (calls.get(id) === call)
                calls.delete(id);
            const { status, detail, retryAfter } = error instanceof Refusal ? error
                : new Refusal(0, error instanceof TypeError ? toolbox.say('Toolbox cannot be reached right now.', 'Die Toolbox ist gerade nicht erreichbar.') : toolbox.say('This did not work.', 'Das hat nicht geklappt.'));
            reply({ error: { status, detail, retryAfter } });
        } finally {
            // Ein Stream läuft noch, bis er gelesen ist.
            if (calls.get(id) === call && !streams.has(id))
                calls.delete(id);
        }
    }

    function disconnect() {
        port?.close();
        port = null;
        for (const call of calls.values())
            call.abort(new DOMException('Aborted', 'AbortError'));
        calls.clear();
        streams.clear();
        for (const finished of runs.values())
            finished();
        if (actions.size > 0) {
            actions.clear();
            showActions();
        }
        setBusy(() => busy.clear());
    }

    // Nur aus dem eigenen iframe. Lädt er neu, gilt nur noch der neue Kanal.
    function onHello({ source, data }) {
        if (source === null || source !== iframe.contentWindow || data?.toolbox !== 'hello')
            return;
        disconnect();
        if (data.protocol !== PROTOCOL) {
            blazor.invokeMethodAsync('ShowOutdated');
            return;
        }
        const channel = new MessageChannel();
        port = channel.port1;
        port.onmessage = onMessage;
        const style = getComputedStyle(document.documentElement);
        const color = name => style.getPropertyValue(name).trim();
        source.postMessage({
            toolbox: 'port', path, hidden,
            user: { name: page.userName, roles: page.roles },
            theme: {
                mode: 'light',
                colors: {
                    background: color('--grund'), surface: '#FFFFFF', text: color('--text'), muted: color('--nebentext'),
                    accent: color('--akzent'), danger: color('--gefahr'),
                },
            },
        }, '*', [channel.port2]);
    }

    // Wie der Router auf die Überschrift: Wer mit der Tastatur kommt, soll nicht wieder durch die Leiste müssen.
    function takeFocus() {
        const before = document.activeElement;
        if (before === document.body || before?.closest('.leiste'))
            tryFocus(before, FOCUS_TRIES);
    }

    /** WebKit überhört "focus()", bis es den iframe zum ersten Mal gezeichnet hat. Wer inzwischen weitergeht, behält die Tastatur. */
    function tryFocus(before, tries) {
        if (hidden || !iframe.isConnected || document.activeElement !== before)
            return;
        focusFrame(iframe);
        if (document.activeElement !== iframe && tries > 1)
            setTimeout(tryFocus, FOCUS_EVERY, before, tries - 1);
    }

    /** Die unsichtbare Seite hat die Tastatur. Sie nur wegzunehmen genügt nicht, die Seite holte sie sich gleich wieder. */
    function grabbed() {
        if (performance.now() - hiddenSince >= HIDING) {
            iframe.remove();
            close();
            blazor.invokeMethodAsync('Grabbed');
            giveKeyboardBack();
        }
        // Während "blur" bewirkt "window.focus" nichts. Danach nennte "activeElement" das Feld des Nutzers, die Tasten bekäme aber weiter die
        // unsichtbare Seite, und "guard" sähe es nie. In WebKit läuft außerdem ihr Skript noch bis zu seinem Ende und nähme sie sich wieder.
        setTimeout(giveKeyboardBack);
    }

    function close() {
        setGuarded(iframe, null);
        window.removeEventListener('message', onHello);
        document.removeEventListener('visibilitychange', onVisible);
        document.removeEventListener('dragover', stopDrop);
        document.removeEventListener('drop', stopDrop);
        // Blazor hört ab hier nicht mehr zu.
        actions.clear();
        busy.clear();
        setWorking(busy, false);
        disconnect();
    }

    // Die Seite, auf der der Nutzer ist, fragt nicht unbedingt selbst nach.
    function onVisible() {
        if (hidden && document.visibilityState === 'visible')
            blazor.invokeMethodAsync('CheckAsync');
    }

    // Neben dem iframe losgelassen, öffnete der Browser die Datei, Chromium in einem neuen Tab, andere im selben. Unsichtbar mischt sich
    // der Rahmen nicht ein, denn die Seite davor nimmt vielleicht selbst Dateien an.
    function stopDrop(event) {
        if (hidden || !event.dataTransfer?.types.includes('Files'))
            return;
        event.preventDefault();
        event.dataTransfer.dropEffect = 'none';
    }

    iframe.addEventListener('load', takeFocus, { once: true });
    window.addEventListener('message', onHello);
    document.addEventListener('visibilitychange', onVisible);
    document.addEventListener('dragover', stopDrop);
    document.addEventListener('drop', stopDrop);
    iframe.src = page.url;

    return {
        /** Eine andere Unterseite ist offen, oder die Seite ist wieder zu sehen. */
        show(now) {
            path = now;
            port?.postMessage({ event: 'navigate', value: path });
            if (hidden) {
                hidden = false;
                setGuarded(iframe, null);
                takeFocus();
                port?.postMessage({ event: 'hidden', value: false });
            }
        },
        /** Der Nutzer ist woanders, die Seite arbeitet weiter. */
        hide() {
            hidden = true;
            hiddenSince = performance.now();
            port?.postMessage({ event: 'hidden', value: true });
            setGuarded(iframe, grabbed);
            // Nach "Zurück" im Browser war der Nutzer eben noch in dieser Seite.
            if (document.activeElement === iframe)
                window.focus();
        },
        /** Führt eine Aktion des Moduls aus und wartet, bis es fertig ist. */
        async run(id) {
            if (!port || !actions.has(id))
                return;
            const run = nextRun++;
            await new Promise(finished => {
                runs.set(run, finished);
                setTimeout(finished, ACTION_TIME);
                port.postMessage({ event: 'action', value: { id, run } });
            });
            runs.delete(run);
        },
        close,
    };
}
