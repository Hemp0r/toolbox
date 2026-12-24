// Was die Seite über den Tab, den Fokus und die Scrollposition wissen muss.
(() => {
    let watcher = null;
    let held = null;

    function watch(page) {
        unwatch();
        watcher = () => {
            if (document.visibilityState === 'visible')
                // Fehler zeigt die Seite selbst; hier bleibt nur, dass es sie nicht mehr gibt.
                page.invokeMethodAsync('ReloadAsync').catch(() => { });
        };
        document.addEventListener('visibilitychange', watcher);
    }

    function unwatch() {
        document.removeEventListener('visibilitychange', watcher);
        watcher = null;
    }

    // Merkt sich vor dem Austauschen der Liste, was gerade zu sehen ist.
    // Ergibt die id der Zeile, in der der Fokus steht.
    function hold() {
        held = {
            focused: document.activeElement,
            visible: [...document.querySelectorAll('.neu, .zeile')]
                .map(element => ({ element, box: element.getBoundingClientRect() }))
                .filter(({ box }) => box.bottom > 0 && box.top < innerHeight),
        };
        return document.activeElement?.closest('.zeile')?.id ?? null;
    }

    // Rückt danach die oberste noch vorhandene Zeile wieder an ihre Stelle. Verschiebt Blazor eine Zeile im
    // Dokument, verliert sie außerdem den Fokus.
    function restore() {
        const anchor = held?.visible.find(({ element }) => element.isConnected);
        if (anchor)
            scrollBy(0, anchor.element.getBoundingClientRect().top - anchor.box.top);
        if (held?.focused?.isConnected && document.activeElement === document.body)
            held.focused.focus({ preventScroll: true });
        held = null;
    }

    window.toolbox = { ...window.toolbox, watch, unwatch, hold, restore };
})();
