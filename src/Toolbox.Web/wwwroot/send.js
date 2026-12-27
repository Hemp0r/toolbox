// Schickt Dateien an die Toolbox und lädt Ergebnisse herunter, für die Seiten unter "Dokumente".

// Ergibt { status, detail, blob }. Status 0: keine Antwort, -1: abgebrochen, -2: die Antwort endete mittendrin,
// -3: Datei nicht lesbar.
export async function send(url, parts, signal, types) {
    const ended = status => ({ status: signal.aborted ? -1 : status, detail: null, blob: null });
    try {
        // Ein Ordner oder eine inzwischen geänderte Datei sähe sonst aus wie ein Fehler im Netz.
        for (const part of parts)
            await part.slice(0, 1).arrayBuffer();
    } catch {
        return ended(-3);
    }

    let response;
    try {
        response = await fetch(url, {
            method: 'POST',
            body: new Blob(parts),
            headers: { 'Accept-Language': toolbox.language, 'Content-Type': 'application/octet-stream' },
            // Eine Weiterleitung zum Login ist keine Antwort auf die Datei.
            redirect: 'manual',
            signal,
        });
    } catch {
        return ended(0);
    }
    const type = response.headers.get('Content-Type') ?? '';
    if (response.ok && types.some(expected => type.startsWith(expected))) {
        try {
            const blob = await response.blob();
            return signal.aborted ? ended(-1) : { status: 200, detail: null, blob };
        } catch {
            return ended(-2);
        }
    }
    const problem = type.startsWith('application/problem+json') ? await response.json().catch(() => null) : null;
    return { status: response.ok ? 500 : response.status, detail: problem?.detail ?? null, blob: null };
}

export function save(blob, name) {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = name;
    link.click();
    // Safari liest die Adresse erst kurz nach dem Klick.
    setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
}
