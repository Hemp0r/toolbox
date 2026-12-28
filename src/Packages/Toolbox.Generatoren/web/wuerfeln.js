// Würfelt Passwörter und Passphrasen, ohne Seite und ohne SDK. Der Zufall kommt aus der Web Crypto des Browsers.
export const LIMITS = { length: [8, 128], words: [4, 10] };

const AMBIGUOUS = 'Il1|Oo0';
const GROUPS = {
    lower: 'abcdefghijklmnopqrstuvwxyz',
    upper: 'ABCDEFGHIJKLMNOPQRSTUVWXYZ',
    digits: '0123456789',
    symbols: '!#$%&*+-=?@_.:,;()[]{}|',
};

/** Eine Zahl von 0 bis unter "limit", jede gleich wahrscheinlich. */
function draw(limit) {
    // Darüber zöge "%" die kleinen Zahlen öfter, deshalb noch einmal.
    const end = 2 ** 32 - 2 ** 32 % limit;
    const box = new Uint32Array(1);
    do
        crypto.getRandomValues(box);
    while (box[0] >= end);
    return box[0] % limit;
}

function check(value, [min, max]) {
    if (!Number.isInteger(value) || value < min || value > max)
        throw new RangeError(`Only ${min} to ${max} are possible.`);
}

/** @returns {{ text: string, bits: number }} "bits": wie viele Möglichkeiten es gibt, als Zweierpotenz und abgerundet. */
export function password({ length, groups, avoidAmbiguous = false }) {
    check(length, LIMITS.length);
    if (groups.length === 0 || !groups.every(group => Object.hasOwn(GROUPS, group)))
        throw new RangeError('At least one known group of characters is needed.');
    const chosen = groups.map(group => [...GROUPS[group]].filter(character => !avoidAmbiguous || !AMBIGUOUS.includes(character)));
    const characters = chosen.flat();
    let drawn;
    // Fehlt eine Gruppe, noch einmal ganz von vorn: Einzelne Stellen zu ersetzen, machte manche Passwörter wahrscheinlicher als andere.
    do
        drawn = Array.from({ length }, () => characters[draw(characters.length)]);
    while (!chosen.every(group => drawn.some(character => group.includes(character))));
    return { text: drawn.join(''), bits: Math.floor(length * Math.log2(characters.length)) };
}

/** @param list Die Wörter, aus denen gezogen wird. */
export function passphrase({ list, count, separator, capitalize = false, digit = false }) {
    check(count, LIMITS.words);
    let chosen = Array.from({ length: count }, () => list[draw(list.length)]);
    if (capitalize)
        chosen = chosen.map(word => word[0].toUpperCase() + word.slice(1));
    let bits = count * Math.log2(list.length);
    if (digit) {
        const place = draw(count);
        chosen[place] += draw(10);
        bits += Math.log2(10 * count);
    }
    return { text: chosen.join(separator), bits: Math.floor(bits) };
}

/** Die Wörter aus dem Text der Wortliste. */
export const words = text => text.split(/[\r\n]+/).filter(Boolean);
