// Zeiten, wie man sie sagt: "2 min ago", "yesterday", "6 days left". Ohne DOM.
import { t } from './texte.js';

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
        return t('just now');
    if (age < HOUR)
        return t('{0} min ago', Math.floor(age / MINUTE));
    if (age < DAY)
        return t('{0} h ago', Math.floor(age / HOUR));
    const days = dayOf(now) - dayOf(created);
    return days > 1 ? t('{0} days ago', days) : t('yesterday');
}

/** Aufgerundet, denn so lange ist es mindestens noch da. */
export function left(expires, now) {
    const rest = expires - now;
    const rounded = rest - TOLERANCE;
    if (rest <= 0)
        return t('expired');
    if (rounded <= HOUR)
        return t('{0} min left', Math.ceil(rest / MINUTE));
    if (rounded <= DAY)
        return t('{0} h left', Math.ceil(rounded / HOUR));
    return t('{0} days left', Math.ceil(rounded / DAY));
}
