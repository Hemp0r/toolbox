// Dateien auswählen oder hineinziehen, für "Bilder" und "Dokumente".
(() => {
    // Den Klick reicht das Skript selbst weiter: Safari öffnet die Auswahl nur direkt darin.
    // Ergibt die Funktion, die alles wieder abmeldet.
    function pick(zone, input, button, onFiles) {
        const listening = new AbortController();
        const on = (target, type, handler) => target.addEventListener(type, handler, { signal: listening.signal });
        const add = list => {
            if (list.length)
                onFiles([...list]);
        };
        on(button, 'click', () => input.click());
        on(input, 'change', () => {
            add(input.files);
            // Sonst meldet der Browser dieselbe Datei beim nächsten Mal nicht mehr.
            input.value = '';
        });
        // Auf der ganzen Seite: neben das Feld gezogen, öffnete der Browser sonst die Datei und die Liste wäre weg.
        on(document, 'dragover', event => {
            if (!event.dataTransfer?.types.includes('Files'))
                return;
            event.preventDefault();
            zone.classList.toggle('darueber', zone.contains(event.target));
        });
        on(document, 'dragleave', event => {
            if (!event.relatedTarget)
                zone.classList.remove('darueber');
        });
        on(document, 'drop', event => {
            if (!event.dataTransfer?.types.includes('Files'))
                return;
            event.preventDefault();
            zone.classList.remove('darueber');
            if (zone.contains(event.target))
                add(event.dataTransfer.files);
        });
        return () => listening.abort();
    }

    window.toolbox = { ...window.toolbox, pick };
})();
