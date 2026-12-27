// Was in der Liste steht und in welcher Reihenfolge. Ohne DOM.
const PREVIEW_LENGTH = 200;

/** Wie die Vorschau der API. */
export function preview(text) {
    if (text.length <= PREVIEW_LENGTH)
        return text;
    // Kein halbes Emoji am Ende.
    const last = text.charCodeAt(PREVIEW_LENGTH - 1);
    return text.slice(0, last >= 0xD800 && last <= 0xDBFF ? PREVIEW_LENGTH - 1 : PREVIEW_LENGTH);
}

/**
 * Die neue Liste, neueste zuerst. Zeilen aus "inUse" bleiben an ihrer Stelle, auch wenn es sie anderswo nicht mehr gibt.
 * Kommt beim Lesen mehrerer Seiten ein Snippet dazu, rutscht eines auf die nächste Seite und käme sonst doppelt.
 */
export function merge(old, fresh, inUse) {
    const items = [...new Map(fresh.map(item => [item.id, item])).values()];
    const known = new Set(items.map(item => item.id));
    for (const item of old.filter(({ id }) => inUse.has(id) && !known.has(id))) {
        const older = items.findIndex(({ createdAt }) => Date.parse(createdAt) < Date.parse(item.createdAt));
        items.splice(older < 0 ? items.length : older, 0, item);
    }
    return items;
}

/** Angepinnte oben, sonst bleibt die Reihenfolge. */
export const sorted = items => [...items.filter(item => item.pinned), ...items.filter(item => !item.pinned)];
