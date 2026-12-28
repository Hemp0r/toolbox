// Lesbare Namen und Zeiten für Metadaten von PDF und DOCX.
import { language } from './_toolbox/v1/sdk.js';
import { t } from './texte.js';

const DATE = true;

// In dieser Reihenfolge stehen sie auf der Seite. Vieles steht im PDF doppelt, einmal davon als XMP.
const KNOWN = [
    [t('Title'), ['Title', 'dc:title']],
    [t('Author'), ['Author', 'dc:creator']],
    [t('Last modified by'), ['cp:lastModifiedBy']],
    [t('Company'), ['Company']],
    [t('Manager'), ['Manager']],
    [t('Subject'), ['Subject', 'pdf/dc:description', 'docx/dc:subject']],
    [t('Keywords'), ['Keywords', 'pdf:Keywords', 'cp:keywords', 'pdf/dc:subject']],
    [t('Category'), ['cp:category']],
    [t('Comment'), ['docx/dc:description']],
    [t('Status'), ['cp:contentStatus']],
    [t('Created'), ['CreationDate', 'xmp:CreateDate', 'dcterms:created'], DATE],
    [t('Modified'), ['ModDate', 'xmp:ModifyDate', 'dcterms:modified'], DATE],
    [t('Metadata modified'), ['xmp:MetadataDate'], DATE],
    [t('Last printed'), ['cp:lastPrinted'], DATE],
    [t('Revision'), ['cp:revision']],
    [t('Editing time in minutes'), ['TotalTime']],
    [t('Program'), ['Creator', 'xmp:CreatorTool', 'Application']],
    [t('Program version'), ['AppVersion']],
    [t('PDF created with'), ['Producer', 'pdf:Producer']],
    [t('Template'), ['Template']],
    [t('Preview picture'), ['Thumbnail', 'Thumb']],
    [t('Earlier saved versions'), ['EarlierVersions']],
    [t('Leftovers of deleted content'), ['Leftovers']],
    [t('Data of single programs'), ['PieceInfo']],
    [t('Page or element modified'), ['LastModified', 'M'], DATE],
    [t('Unreadable metadata (XMP)'), ['XMP']],
    [t('Company ID (Microsoft 365)'), ['clbl:siteId']],
    [t('Sensitivity label ID'), ['clbl:id']],
    [t('Files in the DOCX modified'), ['zip:modified'], DATE],
    [t('Comment in the DOCX'), ['zip:comment']],
];

const places = new Map(KNOWN.flatMap(([, names], place) => names.map(name => [name, place])));

/** Erst die bekannten in fester Reihenfolge, dann die übrigen wie im Dokument, Gleiches nur einmal. Ergibt { name, text, known }. */
export function fieldsOf({ type, values }) {
    const seen = new Set();
    return values
        .map(({ name, value }) => ({ name, value, place: places.get(`${type}/${name}`) ?? places.get(name) ?? Infinity }))
        .sort((a, b) => a.place === b.place ? 0 : a.place - b.place)
        .map(({ name, value, place }) => {
            const [title, , isDate] = KNOWN[place] ?? [name];
            return { name: title, text: value === '' ? t('present') : isDate ? dateText(value) : value, known: place !== Infinity };
        })
        .filter(field => {
            const key = JSON.stringify(field);
            return !seen.has(key) && seen.add(key);
        });
}

const FORM = new RegExp(
    '^(?:D:)?([0-9]{4})-?([0-9]{2})-?([0-9]{2})(?:T?([01][0-9]|2[0-3]):?([0-5][0-9])(?::?[0-9]{2}(?:\\.[0-9]+)?)?'
    + "(?:(Z)(?:00'?00)?'?|([+-][0-9]{2})[:']?([0-9]{2})'?)?)?$");

// "de-CH" oder "en-GB" schreiben Tage und Zeiten anders als "de" und "en".
const locale = navigator.languages.find(tag => tag.toLowerCase().split('-')[0] === language) ?? language;
const digits = language === 'de' ? '2-digit' : 'numeric';
const days = new Intl.DateTimeFormat(locale, { timeZone: 'UTC', year: 'numeric', month: digits, day: digits });
const times = new Intl.DateTimeFormat(locale, { timeZone: 'UTC', timeStyle: 'short' });

/**
 * Zeiten aus Dokumenten: "D:20250102030405+01'00'" im PDF, "2025-01-02T03:04:05Z" in XMP und DOCX. Lesbar und so, wie sie im Dokument
 * steht, nicht umgerechnet. Unverständliches bleibt, wie es ist.
 */
export function dateText(value) {
    const [, year, month, day, hour, minute, utc, hours, minutes] = FORM.exec(value) ?? [];
    const date = new Date(0);
    date.setUTCFullYear(year, month - 1, day);
    if (!year || Number(year) === 0 || date.getUTCMonth() !== month - 1 || date.getUTCDate() !== Number(day))
        return value;
    if (!hour)
        return days.format(date);
    date.setUTCHours(hour, minute);
    const text = `${days.format(date)}, ${times.format(date)}`;
    return hours ? `${text} (UTC${hours}:${minutes})` : utc ? `${text} (UTC)` : text;
}

const REST = {
    comments: [t('1 comment'), n => t('{0} comments', n)],
    changes: [t('1 change'), n => t('{0} changes', n)],
    people: [t('1 entry in the list of people'), n => t('{0} entries in the list of people', n)],
    annotations: [t('1 annotation'), n => t('{0} annotations', n)],
    attachments: [t('1 attachment'), n => t('{0} attachments', n)],
    signatures: [t('1 signature'), n => t('{0} signatures', n)],
    variables: [t('1 document variable'), n => t('{0} document variables', n)],
    templates: [t('1 path to the template'), n => t('{0} paths to templates', n)],
    customData: [t('1 additional file (customXml)'), n => t('{0} additional files (customXml)', n)],
    paths: [t('1 path to another file'), n => t('{0} paths to other files', n)],
    mailMerge: [t('1 data source for mail merge'), n => t('{0} data sources for mail merge', n)],
    editors: [t('1 editing permission'), n => t('{0} editing permissions', n)],
    tasks: [t('1 task'), n => t('{0} tasks', n)],
    printers: [t('1 printer setting'), n => t('{0} printer settings', n)],
    // Gefundene Namen, wo das Modul nichts entfernt, und Teile, die es nicht kennt.
    other: [t('1 other place'), n => t('{0} other places', n)],
};

/** "3 Kommentare, 1 Änderung" */
export const remainingText = rest => rest.map(({ kind, count }) => {
    if (!Object.hasOwn(REST, kind))
        return `${count} × ${kind}`;
    const [one, many] = REST[kind];
    return count === 1 ? one : many(count);
}).join(', ');
