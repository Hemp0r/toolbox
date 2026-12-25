// Das eine Bild der Seite "Metadaten". Es bleibt hier im Browser, .NET bekommt nur, was darin steht.
let file = null;
let stripped = null;
let running = new AbortController();
let stop = () => { };

function forget() {
    running.abort();
    running = new AbortController();
    file = stripped = null;
}

export function attach(zone, input, button, page) {
    stop = toolbox.pick(zone, input, button, files => {
        forget();
        file = files[0];
        page.invokeMethodAsync('PickAsync', file.name, file.size, files.length).catch(() => { });
    });
}

export function detach() {
    stop();
    forget();
}

export async function read(url) {
    const { status, detail, blob } = await toolbox.postImage(file, url, running.signal, 'application/json');
    return { status, detail, metadata: blob && JSON.parse(await blob.text()) };
}

export async function strip(url) {
    const { signal } = running;
    const format = await toolbox.formatOf(file);
    const { status, detail, blob } = await toolbox.postImage(file, url.replace('to=keep', `to=${format}`), signal);
    // Inzwischen ein anderes gewählt: Dann darf dieses nicht unter dessen Namen landen.
    if (!blob || signal.aborted)
        return { status: signal.aborted ? -1 : status, size: 0, detail };
    stripped = blob;
    return { status, size: blob.size, detail, format };
}

export function save(name) {
    toolbox.save(stripped, name);
    stripped = null;
}
