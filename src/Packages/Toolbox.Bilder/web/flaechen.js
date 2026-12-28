// Die Stellen auf dem Bild: ziehen, verschieben, an den Ecken ändern, alles auch mit der Tastatur. Sie liegen als Rechtecke in einem SVG
// über der Vorschau, in Hunderttausendsteln von Breite und Höhe.
import { announce } from './_toolbox/v1/sdk.js';
import { WHOLE, changeAt, clamped, resized } from './geometrie.js';
import { t } from './texte.js';

const MAX_AREAS = 100;
const STEP = 1_000;
// In Pixeln des Bildschirms: So weit muss es gehen, damit es kein Tippen ist.
const SLACK = 6;
const ARROWS = { ArrowLeft: [-STEP, 0], ArrowRight: [STEP, 0], ArrowUp: [0, -STEP], ArrowDown: [0, STEP] };
const PARTS = ['x', 'y', 'width', 'height'];

const percent = part => t('{0}%', Math.floor((part + 500) / 1_000));
const placeOf = ([x, y]) => t('{0} from the left, {1} from the top', percent(x), percent(y));
const extentOf = ([, , width, height]) => t('{0} wide, {1} high', percent(width), percent(height));

/** "onChange" kommt nach jeder Änderung, "onProblem" mit einem Text oder null. "onEmpty" bekommt den Fokus, wenn die letzte Stelle weg ist. */
export function createAreas(svg, { onChange, onProblem, onEmpty }) {
    const ghost = svg.querySelector('.gezogen');
    // Jede Stelle: { values: [x, y, width, height], rect }
    let areas = [];
    let chosen = null;
    let locked = false;
    // Was gerade gezogen wird; null, wenn nichts.
    let drag = null;

    svg.addEventListener('pointerdown', press);
    svg.addEventListener('pointermove', move);
    svg.addEventListener('pointerup', finish);
    // Etwa ein Anruf: Dann bleibt alles, wie es war.
    svg.addEventListener('pointercancel', event => event.pointerId === drag?.id && drop());

    return {
        add, drop,
        /** Die Nummer der gewählten Stelle, 0 ohne eine. */
        get chosen() { return areas.indexOf(chosen) + 1; },
        get count() { return areas.length; },
        /** So, wie das Backend sie erwartet. */
        get text() { return areas.map(({ values }) => values.join('-')).join('_'); },
        set locked(value) {
            locked = value;
            render();
        },
        removeChosen: () => chosen && remove(chosen),
        clear() {
            drop();
            for (const { rect } of areas)
                rect.remove();
            areas = [];
            chosen = null;
            render();
        },
    };

    function add() {
        if (!locked)
            place(null, [40_000, 40_000, 20_000, 20_000]);
    }

    /** Ohne "area" eine neue. */
    function place(area, values, preventScroll = false) {
        if (!area) {
            if (areas.length === MAX_AREAS) {
                onProblem(t('More than {0} areas are not possible.', MAX_AREAS));
                return;
            }
            area = create();
        }
        area.values = clamped(values);
        chosen = area;
        onProblem(null);
        render();
        area.rect.focus({ preventScroll });
    }

    function create() {
        const rect = document.createElementNS(svg.namespaceURI, 'rect');
        const area = { values: null, rect };
        for (const [name, value] of Object.entries({ tabindex: 0, role: 'application', 'aria-describedby': 'handling' }))
            rect.setAttribute(name, value);
        rect.addEventListener('focus', () => {
            chosen = area;
            render();
        });
        rect.addEventListener('keydown', event => pressKey(area, event));
        areas.push(area);
        // Unter den Griffen, die gehören zur gewählten.
        svg.querySelector('path').before(rect);
        return area;
    }

    function remove(area) {
        if (locked)
            return;
        const index = areas.indexOf(area);
        areas.splice(index, 1);
        chosen = areas[Math.min(index, areas.length - 1)] ?? null;
        // Vorher, denn mit dem Element geht auch der Fokus.
        (chosen?.rect ?? onEmpty).focus();
        area.rect.remove();
        onProblem(null);
        announce(t('Area {0} deleted, {1} left', index + 1, areas.length));
        render();
    }

    function pressKey(area, event) {
        // Mit diesen Tasten meint man den Browser.
        if (event.ctrlKey || event.altKey || event.metaKey)
            return;
        const removes = event.key === 'Delete' || event.key === 'Backspace';
        const [across, down] = ARROWS[event.key] ?? [0, 0];
        if (!removes && across === 0 && down === 0)
            return;
        // Sonst rollte die Seite mit, und "Zurück" ginge auf manchen Systemen auch.
        event.preventDefault();
        if (locked)
            return;
        if (removes) {
            remove(area);
            return;
        }
        const [x, y, width, height] = area.values;
        area.values = event.shiftKey ? resized(area.values, across, down) : clamped([x + across, y + down, width, height]);
        announce(event.shiftKey ? extentOf(area.values) : placeOf(area.values));
        render();
    }

    function render() {
        areas.forEach(({ values, rect }, index) => {
            PARTS.forEach((name, at) => rect.setAttribute(name, values[at]));
            rect.setAttribute('aria-label', t('Area {0}, {1}, {2}', index + 1, placeOf(values), extentOf(values)));
            rect.classList.toggle('gewaehlt', areas[index] === chosen);
        });
        const [x, y, width, height] = chosen?.values ?? [];
        // Für jede Ecke ein Strich ohne Länge, den der Stil als Punkt zeigt: Ein Kreis würde mit dem Bild verzerrt.
        const corners = chosen ? [[x, y], [x + width, y], [x, y + height], [x + width, y + height]].map(([left, top]) => `M${left} ${top}h.01`).join('') : '';
        for (const path of svg.querySelectorAll('path'))
            path.setAttribute('d', corners);
        svg.classList.toggle('gesperrt', locked);
        onChange();
    }

    // Wo der Zeiger im Bild steht, und wie viele Einheiten ein Pixel des Bildschirms ist.
    function locate(event) {
        const box = svg.getBoundingClientRect();
        const unit = [WHOLE / box.width, WHOLE / box.height];
        return { point: [(event.clientX - box.left) * unit[0], (event.clientY - box.top) * unit[1]], unit };
    }

    function press(event) {
        // Ein zweiter Finger zieht nichts.
        if (locked || drag || !event.isPrimary || event.button !== 0)
            return;
        const { point, unit } = locate(event);
        const { index, change } = changeAt(areas.map(({ values }) => values), areas.indexOf(chosen), point, unit);
        const area = areas[index] ?? null;
        drag = { id: event.pointerId, x: event.clientX, y: event.clientY, area, change, values: area?.values, moved: false };
        svg.setPointerCapture(event.pointerId);
    }

    function move(event) {
        if (event.pointerId !== drag?.id)
            return;
        drag.moved ||= Math.hypot(event.clientX - drag.x, event.clientY - drag.y) >= SLACK;
        if (!drag.moved)
            return;
        drag.values = drag.change(locate(event).point);
        // Die alte Lage verschwindet so lange.
        drag.area?.rect.setAttribute('data-unterwegs', '');
        svg.setAttribute('data-zieht', '');
        PARTS.forEach((name, at) => ghost.setAttribute(name, drag.values[at]));
    }

    function finish(event) {
        if (event.pointerId !== drag?.id)
            return;
        const { area, values } = drag;
        drop();
        // Nur getippt und nichts getroffen: dann ist nichts zu tun. Die Stelle ist gerade unter dem Finger, da darf nichts wegrollen.
        if (values)
            place(area, values, true);
    }

    /** Vergisst, was gerade gezogen wird. */
    function drop() {
        drag?.area?.rect.removeAttribute('data-unterwegs');
        svg.removeAttribute('data-zieht');
        PARTS.forEach(name => ghost.setAttribute(name, 0));
        drag = null;
    }
}
