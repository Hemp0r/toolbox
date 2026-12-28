// Die gewählten PDFs in ihrer Reihenfolge, mit den Pfeilen und mit der Maus umzusortieren.
import { announce } from './_toolbox/v1/sdk.js';
import { el, size } from './kit/kit.js';
import { t } from './texte.js';

/**
 * @param box Der Kasten um die Liste. Er bekommt den Fokus, wenn eine Zeile verschwindet.
 * @param onChange Nach jeder Änderung durch den Nutzer.
 * @param onEmpty Die letzte Zeile ist weg, der Fokus braucht einen anderen Ort.
 */
export function createList(box, { onChange, onEmpty }) {
    const list = box.querySelector('ul');
    const items = [];
    let nextId = 1;
    let sortable = false;
    let locked = false;
    watchDragging();
    return { items, add, clear, show };

    function add(files) {
        items.push(...files.map(createItem));
        show({});
    }

    function clear() {
        items.length = 0;
        show({});
        onEmpty();
        onChange();
    }

    /** @param order Ob die Reihenfolge zählt. @param running Dann lässt sich nichts ändern. */
    function show({ order = sortable, running = locked }) {
        [sortable, locked] = [order, running];
        box.hidden = items.length === 0;
        const movable = canOrder();
        for (const [index, { row, up, down, buttons }] of items.entries()) {
            row.draggable = movable;
            buttons.hidden = locked;
            up.hidden = down.hidden = !movable;
            up.disabled = index === 0;
            down.disabled = index === items.length - 1;
        }
        // Nur wenn sich etwas geändert hat, sonst verlöre eine Zeile jedes Mal den Fokus.
        if (list.children.length !== items.length || items.some(({ row }, index) => list.children[index] !== row))
            list.replaceChildren(...items.map(({ row }) => row));
    }

    function canOrder() {
        return sortable && items.length > 1 && !locked;
    }

    function createItem(file) {
        const id = `pdf-${nextId++}`;
        const arrow = (icon, label, by) => {
            const button = el('button', {
                type: 'button', class: 'kit-button pfeil', 'aria-label': label, title: label, 'aria-describedby': id, onclick: () => move(item, by),
            });
            button.append(document.getElementById(icon).content.cloneNode(true));
            return button;
        };
        const item = { file, up: arrow('hoch', t('Move up'), -1), down: arrow('runter', t('Move down'), 1) };
        item.buttons = el('div', { class: 'kit-buttons' }, item.up, item.down,
            el('button', { type: 'button', class: 'kit-button', 'aria-describedby': id, onclick: () => remove(item) }, t('Remove')));
        item.row = el('li', null, el('div', { class: 'kit-text' }, el('strong', { id }, el('bdi', null, file.name)),
            el('div', { class: 'kit-note' }, size(file.size))), item.buttons);
        return item;
    }

    function place(item, to) {
        items.splice(items.indexOf(item), 1);
        items.splice(to, 0, item);
        show({});
        announce(t('{0} is now {1} of {2}', item.file.name, to + 1, items.length));
        onChange();
    }

    function move(item, by) {
        const to = items.indexOf(item) + by;
        if (to < 0 || to >= items.length)
            return;
        place(item, to);
        // Verschoben verliert der Knopf den Fokus. Am Rand ist er gesperrt und kann ihn nicht bekommen.
        const up = to === items.length - 1 || by < 0 && to > 0;
        (up ? item.up : item.down).focus({ preventScroll: true });
    }

    function remove(item) {
        items.splice(items.indexOf(item), 1);
        show({});
        // Der Knopf mit dem Fokus ist weg; sonst finge die Tastatur wieder ganz oben an.
        if (items.length > 0)
            box.focus({ preventScroll: true });
        else
            onEmpty();
        onChange();
    }

    function watchDragging() {
        let dragged = null;
        let marked = null;
        const mark = (row, name) => {
            marked?.classList.remove('davor', 'danach');
            marked = row;
            row?.classList.add(name);
        };
        const itemAt = ({ target }) => items.find(({ row }) => row.contains(target));
        const isAfter = (event, { row }) => {
            const { top, height } = row.getBoundingClientRect();
            return event.clientY > top + height / 2;
        };

        list.addEventListener('dragstart', event => {
            dragged = canOrder() ? itemAt(event) : null;
            if (!dragged)
                return;
            event.dataTransfer.effectAllowed = 'move';
            // Firefox zieht nichts, solange keine Daten dabei sind.
            event.dataTransfer.setData('text/plain', '');
            dragged.row.classList.add('gezogen');
        });
        list.addEventListener('dragover', event => {
            const over = dragged && itemAt(event);
            if (!over)
                return;
            event.preventDefault();
            mark(over === dragged ? null : over.row, isAfter(event, over) ? 'danach' : 'davor');
        });
        list.addEventListener('drop', event => {
            const over = dragged && itemAt(event);
            if (!over)
                return;
            event.preventDefault();
            // Inzwischen kann die Liste gesperrt oder die Zeile weg sein.
            if (over === dragged || !canOrder() || !items.includes(dragged))
                return;
            const from = items.indexOf(dragged);
            const target = items.indexOf(over);
            const to = target + (isAfter(event, over) ? 1 : 0) - (from < target ? 1 : 0);
            if (to !== from)
                place(dragged, to);
        });
        list.addEventListener('dragend', () => {
            mark(null);
            dragged?.row.classList.remove('gezogen');
            dragged = null;
        });
    }
}
