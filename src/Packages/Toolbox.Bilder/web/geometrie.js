// Rechnen mit den Stellen, ohne DOM. Jede ist [x, y, width, height] in Hunderttausendsteln von Breite und Höhe und bleibt ganz im Bild.
export const WHOLE = 100_000;
const LEAST = 500;
// In Pixeln des Bildschirms: So nah an einer Ecke zählt sie.
const REACH = 22;

const within = (value, least, most) => Math.min(most, Math.max(least, value));

export function clamped([x, y, width, height]) {
    const [across, down] = [within(width, LEAST, WHOLE), within(height, LEAST, WHOLE)];
    return [within(x, 0, WHOLE - across), within(y, 0, WHOLE - down), across, down];
}

/** Links oben bleibt sie, wo sie ist. */
export const resized = ([x, y, width, height], across, down) =>
    [x, y, within(width + across, LEAST, WHOLE - x), within(height + down, LEAST, WHOLE - y)];

/** Anfang und Länge zwischen zwei Werten, nach außen gerundet, im Bild und nie zu klein. */
function span(fixed, moving) {
    moving = within(moving, 0, WHOLE);
    let from = Math.floor(Math.min(fixed, moving));
    let to = Math.ceil(Math.max(fixed, moving));
    if (to - from < LEAST)
        if (moving < fixed)
            from = Math.max(0, to - LEAST);
        else
            from = Math.min(from, WHOLE - LEAST);
    to = Math.max(to, from + LEAST);
    return [from, to - from];
}

const contains = ([x, y, width, height], [left, top]) => left >= x && left <= x + width && top >= y && top <= y + height;

/** Von einer festen Ecke bis zum Zeiger. */
const between = (fixed, [x, y]) => {
    const [left, across] = span(fixed[0], x);
    const [top, down] = span(fixed[1], y);
    return [left, top, across, down];
};

/** Die Funktion, die aus einem Punkt die neue Stelle macht, wenn dort eine Ecke zu fassen ist, sonst null. */
function grabCorner(area, point, unit) {
    const [x, y, width, height] = area;
    // In einer kleinen Stelle bliebe zwischen den Ecken sonst nichts zum Verschieben.
    const near = contains(area, point) ? Math.min(REACH, width / unit[0] / 3, height / unit[1] / 3) : REACH;
    for (const [cornerX, fixedX] of [[x, x + width], [x + width, x]])
        for (const [cornerY, fixedY] of [[y, y + height], [y + height, y]]) {
            const [offX, offY] = [point[0] - cornerX, point[1] - cornerY];
            if (Math.hypot(offX / unit[0], offY / unit[1]) <= near)
                return to => between([fixedX, fixedY], [to[0] - offX, to[1] - offY]);
        }
    return null;
}

/**
 * Was ein Zeiger an dieser Stelle zieht. "index" ist -1 für eine neue Stelle, "change" macht aus einem Punkt, wie sie danach liegt. "unit"
 * sagt, wie viele Einheiten ein Pixel des Bildschirms ist.
 */
export function changeAt(areas, chosen, point, unit) {
    const corner = chosen < 0 ? null : grabCorner(areas[chosen], point, unit);
    if (corner)
        return { index: chosen, change: corner };
    // Liegen mehrere übereinander, gilt die gewählte, sonst die oberste.
    const index = chosen >= 0 && contains(areas[chosen], point) ? chosen : areas.findLastIndex(area => contains(area, point));
    if (index < 0) {
        const from = point.map(value => within(value, 0, WHOLE));
        return { index, change: to => between(from, to) };
    }
    const [x, y, width, height] = areas[index];
    const keep = (value, length) => Math.round(within(value, 0, WHOLE - length));
    return { index, change: to => [keep(x + to[0] - point[0], width), keep(y + to[1] - point[1], height), width, height] };
}
