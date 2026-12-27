// Die Uploads der Seite "Dateien". Der Inhalt bleibt hier im Browser, .NET bekommt nur Name, Größe und Fortschritt.
(() => {
    // Je id die gewählte Datei, bis sie ganz oben oder abgebrochen ist.
    const files = new Map();
    let nextId = 1;
    let running = null;
    let detach = () => { };

    function attach(zone, input, button, queue) {
        detach();
        detach = toolbox.pick(zone, input, button, list => {
            const added = list.map(file => {
                const id = nextId++;
                files.set(id, file);
                return { id, name: file.name, size: file.size };
            });
            queue.invokeMethodAsync('AddAsync', added).catch(() => { });
        });
    }

    // Schickt einen Teil der Datei. Status 0: keine Antwort, -1: abgebrochen, -2: Datei nicht lesbar.
    async function send(id, url, offset, length, queue) {
        const part = files.get(id)?.slice(offset, offset + length);
        if (!part)
            return { status: -1, detail: null };
        try {
            // Ein Ordner oder eine inzwischen geänderte Datei sähe sonst aus wie ein Fehler im Netz.
            await part.slice(0, 1).arrayBuffer();
        } catch {
            return { status: -2, detail: null };
        }
        if (!files.has(id))
            return { status: -1, detail: null };

        // Nicht "fetch": das meldet beim Hochladen keinen Fortschritt.
        const request = new XMLHttpRequest();
        running = { id, request };
        let reported = 0;
        return new Promise(resolve => {
            request.upload.onprogress = event => {
                if (event.timeStamp - reported < 200)
                    return;
                reported = event.timeStamp;
                queue.invokeMethodAsync('ProgressAsync', id, offset + event.loaded).catch(() => { });
            };
            request.onabort = () => resolve({ status: -1, detail: null });
            request.onerror = () => resolve({ status: 0, detail: null });
            request.onload = () => {
                let detail = null;
                if (request.getResponseHeader('Content-Type')?.startsWith('application/problem+json'))
                    try {
                        detail = JSON.parse(request.responseText).detail ?? null;
                    } catch {
                        // Dann nur der Status.
                    }
                resolve({ status: request.status, detail });
            };
            request.open('PUT', url);
            request.setRequestHeader('Accept-Language', toolbox.language);
            request.setRequestHeader('Content-Type', 'application/octet-stream');
            request.send(part);
        }).finally(() => { running = null; });
    }

    function remove(id) {
        files.delete(id);
        if (running?.id === id)
            running.request.abort();
    }

    // Mit dem Tab wären auch die Uploads weg.
    addEventListener('beforeunload', event => {
        if (files.size)
            event.preventDefault();
    });

    window.toolbox = { ...window.toolbox, files: { attach, detach: () => detach(), send, remove } };
})();
