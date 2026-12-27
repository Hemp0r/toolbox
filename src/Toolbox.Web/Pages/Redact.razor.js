// Das eine Bild der Seite "Verpixeln" und das Ziehen darauf. Das Bild bleibt hier im Browser, .NET führt die Liste der
// Stellen und bekommt jede erst, wenn der Finger wieder weg ist.
let file = null;
let covered = null;
let running = new AbortController();
let stop = () => { };
// Bricht ab, was gerade gezogen wird.
let drop = () => { };

// Wie in Redact.razor: Hunderttausendstel von Breite und Höhe.
const whole = 100_000;
const least = 500;
// In Pixeln des Bildschirms: so nah an einer Ecke zählt sie, und so weit muss es gehen, damit es kein Tippen ist.
const reach = 22;
const slack = 6;

function forget() {
    running.abort();
    running = new AbortController();
    file = covered = null;
}

export function attach(zone, input, button, svg, page) {
    const stopPicking = toolbox.pick(zone, input, button, files => {
        forget();
        file = files[0];
        page.invokeMethodAsync('PickAsync', file.name, file.size, files.length).catch(() => { });
    });
    const stopDrawing = draw(svg, page);
    stop = () => {
        stopPicking();
        stopDrawing();
    };
}

export function detach() {
    stop();
    forget();
}

// Zeichnet die Vorschau. Als <img> sperrt die Content Security Policy sie.
export async function show(url, canvas) {
    const { signal } = running;
    const { status, detail, blob } = await toolbox.postImage(file, url, signal);
    if (!blob)
        return { status, size: 0, detail };
    let picture;
    try {
        picture = await createImageBitmap(blob);
    } catch {
        return { status: 500, size: 0, detail: toolbox.say('The browser cannot show the preview.', 'Der Browser kann die Vorschau nicht anzeigen.') };
    }
    // Inzwischen ein anderes gewählt: Dann darf dieses nicht mehr erscheinen.
    if (signal.aborted)
        return { status: -1, size: 0, detail: null };
    const { width, height } = picture;
    Object.assign(canvas, { width, height });
    canvas.getContext('2d').drawImage(picture, 0, 0);
    picture.close();
    return { status, size: blob.size, detail, width, height };
}

export async function redact(url) {
    // Eine Stelle, die noch unter dem Finger ist, kommt nicht mit in die Datei. Dann darf sie auch nicht so aussehen.
    drop();
    const { signal } = running;
    const format = await toolbox.formatOf(file);
    const { status, detail, blob } = await toolbox.postImage(file, url.replace('to=keep', `to=${format}`), signal);
    if (!blob || signal.aborted)
        return { status: signal.aborted ? -1 : status, size: 0, detail };
    covered = blob;
    return { status, size: blob.size, detail, format };
}

export function save(name) {
    toolbox.save(covered, name);
    covered = null;
}

const read = rect => ['x', 'y', 'width', 'height'].map(name => Number(rect.getAttribute(name)));

// Anfang und Länge zwischen zwei Werten, nach außen gerundet, im Bild und nie zu klein.
function span(fixed, moving) {
    moving = Math.min(whole, Math.max(0, moving));
    let from = Math.floor(Math.min(fixed, moving));
    let to = Math.ceil(Math.max(fixed, moving));
    if (to - from < least)
        if (moving < fixed)
            from = Math.max(0, to - least);
        else
            from = Math.min(from, whole - least);
    to = Math.max(to, from + least);
    return [from, to - from];
}

function draw(svg, page) {
    const listening = new AbortController();
    const on = (type, handler) => svg.addEventListener(type, handler, { signal: listening.signal });
    const ghost = svg.querySelector('.gezogen');
    const areas = () => [...svg.querySelectorAll('rect[tabindex]')];
    // Was gerade gezogen wird; null, wenn nichts.
    let drag = null;

    // Wo der Zeiger im Bild steht, und wie viele Einheiten ein Pixel des Bildschirms ist.
    function locate(event) {
        const box = svg.getBoundingClientRect();
        const unit = [whole / box.width, whole / box.height];
        return { point: [(event.clientX - box.left) * unit[0], (event.clientY - box.top) * unit[1]], unit };
    }

    const contains = ([x, y, width, height], [left, top]) => left >= x && left <= x + width && top >= y && top <= y + height;

    // Ergibt die Funktion, die aus einem Punkt die neue Stelle macht, wenn dort eine Ecke zu fassen ist.
    function grabCorner(area, point, unit) {
        const [x, y, width, height] = area;
        // In einer kleinen Stelle bliebe zwischen den Ecken sonst nichts zum Verschieben.
        const near = contains(area, point) ? Math.min(reach, width / unit[0] / 3, height / unit[1] / 3) : reach;
        for (const [cornerX, fixedX] of [[x, x + width], [x + width, x]])
            for (const [cornerY, fixedY] of [[y, y + height], [y + height, y]]) {
                const [offX, offY] = [point[0] - cornerX, point[1] - cornerY];
                if (Math.hypot(offX / unit[0], offY / unit[1]) > near)
                    continue;
                return to => {
                    const [left, across] = span(fixedX, to[0] - offX);
                    const [top, down] = span(fixedY, to[1] - offY);
                    return [left, top, across, down];
                };
            }
        return null;
    }

    function start(point, unit) {
        const rects = areas();
        const chosen = rects.findIndex(rect => rect.classList.contains('gewaehlt'));
        const corner = chosen < 0 ? null : grabCorner(read(rects[chosen]), point, unit);
        if (corner)
            return { index: chosen, change: corner };
        // Liegen mehrere übereinander, gilt die gewählte, sonst die oberste.
        const index = chosen >= 0 && contains(read(rects[chosen]), point)
            ? chosen
            : rects.findLastIndex(rect => contains(read(rect), point));
        if (index >= 0) {
            const [x, y, width, height] = read(rects[index]);
            const keep = (value, length) => Math.round(Math.min(whole - length, Math.max(0, value)));
            return {
                index,
                change: to => [keep(x + to[0] - point[0], width), keep(y + to[1] - point[1], height), width, height],
            };
        }
        const from = point.map(value => Math.min(whole, Math.max(0, value)));
        return {
            index,
            change: to => {
                const [left, across] = span(from[0], to[0]);
                const [top, down] = span(from[1], to[1]);
                return [left, top, across, down];
            },
        };
    }

    const place = values => ['x', 'y', 'width', 'height'].forEach((name, at) => ghost.setAttribute(name, values[at]));

    function end() {
        drag?.rect?.removeAttribute('data-unterwegs');
        svg.removeAttribute('data-zieht');
        place([0, 0, 0, 0]);
        drag = null;
    }
    drop = end;

    on('pointerdown', event => {
        // Ein zweiter Finger zieht nichts.
        if (drag || !event.isPrimary || event.button !== 0)
            return;
        const { point, unit } = locate(event);
        const { index, change } = start(point, unit);
        const rect = areas()[index];
        drag = { id: event.pointerId, x: event.clientX, y: event.clientY, index, change, rect, area: rect && read(rect), moved: false };
        svg.setPointerCapture(event.pointerId);
    });
    on('pointermove', event => {
        if (event.pointerId !== drag?.id)
            return;
        drag.moved ||= Math.hypot(event.clientX - drag.x, event.clientY - drag.y) >= slack;
        if (!drag.moved)
            return;
        drag.area = drag.change(locate(event).point);
        // Die alte Lage verschwindet so lange, .NET zeichnet sie erst danach neu.
        drag.rect?.setAttribute('data-unterwegs', '');
        svg.setAttribute('data-zieht', '');
        place(drag.area);
    });
    on('pointerup', async event => {
        if (event.pointerId !== drag?.id)
            return;
        const { index, area } = drag;
        // Mit der Maus hat jeder Klick dieselbe Nummer: Der nächste meldete diese Stelle sonst noch einmal.
        drag.id = null;
        // Danach zeigt .NET die Stelle selbst. Bis dahin bleibt die gezogene stehen, sonst flackert es.
        if (area)
            await page.invokeMethodAsync('DrawAsync', index, ...area).catch(() => { });
        end();
    });
    // Etwa ein Anruf: Dann bleibt alles, wie es war.
    on('pointercancel', event => {
        if (event.pointerId === drag?.id)
            end();
    });
    // Sonst rollte die Seite mit, und "Zurück" ginge auf manchen Systemen auch.
    on('keydown', event => {
        const ours = ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Delete', 'Backspace'].includes(event.key);
        if (ours && !event.ctrlKey && !event.altKey && !event.metaKey)
            event.preventDefault();
    });
    return () => listening.abort();
}
