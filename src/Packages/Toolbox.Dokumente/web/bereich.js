// Seiten eines PDFs, wie sie jemand eintippt.

/** Macht aus " 1 - 3 ; 7 " das, was das Modul versteht: "1-3,7". */
export const normalize = text => text.trim().replaceAll(';', ',').replaceAll('–', '-')
    // "1 3" meint zwei Seiten und nicht die Seite 13.
    .replace(/([0-9])\s+(?=[0-9])/g, '$1,').replace(/\s+/g, '');

/** Nur die Schreibweise; wie viele Seiten es gibt, weiß erst das Modul. */
export const isValid = pages => /^[0-9]+(-[0-9]+)?(,[0-9]+(-[0-9]+)?)*$/.test(pages);
