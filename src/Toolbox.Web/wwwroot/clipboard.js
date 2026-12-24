// Safari erlaubt das Schreiben nur direkt im Klick. Deshalb bekommt der Browser sofort ein Versprechen
// auf den Text, und geladen wird er erst danach.
async function copy(source) {
    const text = source.invokeMethodAsync('ReadAsync');
    if (navigator.clipboard?.write && window.ClipboardItem) {
        const blob = text.then(value => new Blob([value], { type: 'text/plain' }));
        // Lehnt der Browser schon vorher ab, wartet niemand mehr darauf.
        blob.catch(() => { });
        try {
            await navigator.clipboard.write([new ClipboardItem({ 'text/plain': blob })]);
            return;
        } catch {
            // Manche Browser kennen das, aber nicht mit einem Versprechen.
        }
    }
    await navigator.clipboard.writeText(await text);
}

window.toolbox = { ...window.toolbox, copy };
