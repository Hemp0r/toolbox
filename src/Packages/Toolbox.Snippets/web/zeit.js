// Zeiten, wie man sie sagt: "vor 2 Min.", "gestern", "noch 6 Tage". Ohne DOM.
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

// Das Ende bestimmt die Uhr des Servers, "jetzt" die des Browsers. Ohne Spielraum wären sieben Tage schon acht, wenn der
// Browser nur eine Sekunde nachgeht.
const TOLERANCE = 5 * MINUTE;

// Der Kalendertag beim Nutzer, denn "gestern" hängt davon ab. In UTC gezählt, damit die Sommerzeit nicht stört.
const dayOf = time => Date.UTC(time.getFullYear(), time.getMonth(), time.getDate()) / DAY;

export function ago(created, now) {
    const age = now - created;
    if (age < MINUTE)
        return 'gerade eben';
    if (age < HOUR)
        return `vor ${Math.floor(age / MINUTE)} Min.`;
    if (age < DAY)
        return `vor ${Math.floor(age / HOUR)} Std.`;
    const days = dayOf(now) - dayOf(created);
    return days > 1 ? `vor ${days} Tagen` : 'gestern';
}

/** Aufgerundet, denn so lange ist es mindestens noch da. */
export function left(expires, now) {
    const rest = expires - now;
    const rounded = rest - TOLERANCE;
    if (rest <= 0)
        return 'abgelaufen';
    if (rounded <= HOUR)
        return `noch ${Math.ceil(rest / MINUTE)} Min.`;
    if (rounded <= DAY)
        return `noch ${Math.ceil(rounded / HOUR)} Std.`;
    return `noch ${Math.ceil(rounded / DAY)} Tage`;
}
